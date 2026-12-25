using System.Windows.Threading;

namespace ClearDrive.App;

/// <summary>
/// Shared file-index cache for the Space map, Large files and Duplicates pages.
///
/// A whole-drive index takes a few seconds with WizTree (much longer with the built-in
/// walker), so a fresh result is reused by every page for a short while, and a folder that
/// sits inside a cached index is answered from that index without walking the disk again.
/// The cache is dropped whenever ClearDrive itself changes files (clean, recycle, restore,
/// tool actions) and when the scan-engine preference changes.
/// </summary>
public static class IndexService
{
    /// <summary>How long a finished index may be reused before a page rebuilds it.</summary>
    private static readonly TimeSpan ReuseWindow = TimeSpan.FromSeconds(90);
    private static readonly object Sync = new();
    private static readonly List<Slot> _slots = new();
    private static bool _hooked;

    private sealed class Slot
    {
        public string Root = "";
        public string Preference = "";
        public IndexResult? Result;
        public Task<IndexResult>? Pending;
    }

    /// <summary>"Auto", "WizTree" or "BuiltIn" — the persisted preference, normalised.</summary>
    public static string Preference =>
        AppState.Settings.ScanEngine is "WizTree" or "BuiltIn" ? AppState.Settings.ScanEngine : "Auto";

    private static IndexEngine EngineFor(string preference) => preference switch
    {
        "WizTree" => IndexEngine.WizTree,
        "BuiltIn" => IndexEngine.BuiltIn,
        _ => IndexEngine.Auto,
    };

    private static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        AppState.DriveChanged += Invalidate;
        AppState.SettingsChanged += OnSettingsChanged;
    }

    private static void OnSettingsChanged()
    {
        // A settings change can arrive from a UI handler; never touch state from a stale view.
        void Drop()
        {
            lock (Sync)
            {
                string pref = Preference;
                _slots.RemoveAll(s => s.Pending == null && s.Preference != pref);
            }
        }
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(Drop);
        else Drop();
    }

    /// <summary>Forgets every cached index (pending builds still finish but are not kept).</summary>
    public static void Invalidate()
    {
        lock (Sync) _slots.Clear();
    }

    /// <summary>
    /// Returns a fresh index that contains <paramref name="root"/>, building one when needed.
    /// A build that is already running for this folder (or a parent folder) is shared.
    /// Pass <paramref name="forceRebuild"/> when the user explicitly asked for a new scan.
    /// </summary>
    public static Task<IndexResult> GetOrBuildAsync(string root, IProgress<IndexProgress>? progress, CancellationToken ct, bool forceRebuild = false)
    {
        Hook();
        root = FileIndex.NormalizeRoot(root);
        string pref = Preference;

        Task<IndexResult> shared;
        bool started = false;
        lock (Sync)
        {
            if (!forceRebuild && TryHitLocked(root, pref, out var hit))
            {
                progress?.Report(new IndexProgress("Using the recent scan", 100, hit!.Index.EngineDetail));
                return Task.FromResult(hit!);
            }

            Task<IndexResult>? pending = null;
            foreach (var s in _slots)
            {
                if (s.Pending != null && s.Preference == pref && ContainsRoot(s.Root, root))
                {
                    pending = s.Pending;
                    break;
                }
            }
            if (pending != null)
            {
                shared = pending;
            }
            else
            {
                var slot = new Slot { Root = root, Preference = pref };
                var task = BuildAsync(slot, progress, ct);
                if (!task.IsCompleted) slot.Pending = task;
                _slots.Add(slot);
                shared = task;
                started = true;
            }
        }

        if (started) return shared.WaitAsync(ct);
        return AwaitSharedAsync(shared, root, progress, ct);
    }

    private static async Task<IndexResult> AwaitSharedAsync(Task<IndexResult> task, string root, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        if (task.IsCompleted) return await task.ConfigureAwait(false);
        progress?.Report(new IndexProgress("Waiting for a scan already running", -1, root));
        return await task.WaitAsync(ct).ConfigureAwait(false);
    }

    private static async Task<IndexResult> BuildAsync(Slot slot, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        try
        {
            var res = await IndexScan.RunAsync(slot.Root, EngineFor(slot.Preference), progress, ct).ConfigureAwait(false);
            lock (Sync)
            {
                slot.Pending = null;
                slot.Result = res;
                if (_slots.Contains(slot)) StoreLocked(slot);
            }
            return res;
        }
        catch
        {
            lock (Sync)
            {
                slot.Pending = null;
                _slots.Remove(slot);
            }
            throw;
        }
    }

    /// <summary>Keeps the fresh slot plus at most one index of a drive root and one of another folder.</summary>
    private static void StoreLocked(Slot slot)
    {
        bool slotIsDrive = IsDriveRoot(slot.Root);
        for (int i = _slots.Count - 1; i >= 0; i--)
        {
            var s = _slots[i];
            if (ReferenceEquals(s, slot)) continue;
            if (s.Result == null) continue; // leave other running builds alone
            bool sIsDrive = IsDriveRoot(s.Root);
            // Same root as the new one, or the same kind (drive vs folder): the newer result wins.
            if (string.Equals(s.Root, slot.Root, StringComparison.OrdinalIgnoreCase) || sIsDrive == slotIsDrive)
                _slots.RemoveAt(i);
        }
    }

    private static bool TryHitLocked(string root, string pref, out IndexResult? hit)
    {
        hit = null;
        var now = DateTime.Now;
        Slot? best = null;
        foreach (var s in _slots)
        {
            if (s.Result == null || s.Preference != pref) continue;
            if (now - s.Result.Index.BuiltAt > ReuseWindow) continue;
            int node = s.Result.Index.Find(root);
            if (node < 0 || !s.Result.Index.IsDir(node)) continue;
            // The most specific index that covers the request wins.
            if (best == null || s.Root.Length > best.Root.Length) best = s;
        }
        if (best == null) return false;
        hit = best.Result;
        return true;
    }

    private static bool IsDriveRoot(string normalized) =>
        normalized.Length == 3 && normalized[1] == ':' && normalized[2] == '\\';

    private static string Key(string normalizedRoot) =>
        normalizedRoot.Length == 3 && normalizedRoot[1] == ':' ? normalizedRoot[..2] : normalizedRoot;

    /// <summary>True when an index of <paramref name="parent"/> also covers <paramref name="child"/>.</summary>
    public static bool ContainsRoot(string parent, string child)
    {
        string pk, ck;
        try
        {
            pk = Key(FileIndex.NormalizeRoot(parent));
            ck = Key(FileIndex.NormalizeRoot(child));
        }
        catch { return false; }
        return ck.Equals(pk, StringComparison.OrdinalIgnoreCase) || ck.StartsWith(pk + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
