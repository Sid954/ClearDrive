using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearDrive.Core;

public static class Catalog
{
    private static IReadOnlyList<Rule>? _cached;

    public static IReadOnlyList<Rule> Load()
    {
        if (_cached != null) return _cached;
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("ClearDrive.Core.catalog.json")
            ?? throw new InvalidOperationException("catalog.json embedded resource missing");
        var rules = JsonSerializer.Deserialize<List<Rule>>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? new List<Rule>();
        _cached = rules.OrderBy(r => r.Tier).ThenBy(r => r.Category, StringComparer.OrdinalIgnoreCase)
                       .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return _cached;
    }
}

public static class Env
{
    public const string AppName = "ClearDrive";
    public const string Version = "1.0.1";

    public static bool IsWindows => OperatingSystem.IsWindows();

    public static bool IsAdmin
    {
        get
        {
            if (!IsWindows) return false;
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Root of the drive Windows is installed on, e.g. "C:\".</summary>
    public static string SystemDriveRoot
    {
        get
        {
            var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            return string.IsNullOrEmpty(root) ? @"C:\" : root;
        }
    }

    public static (long total, long free) DriveSpace(string? root = null)
    {
        root ??= SystemDriveRoot;
        var d = new DriveInfo(root);
        return (d.TotalSize, d.AvailableFreeSpace);
    }

    public static IReadOnlyList<DriveInfo> Drives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.IsReady).ToList(); }
        catch { return Array.Empty<DriveInfo>(); }
    }

    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClearDrive");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string HistoryDir
    {
        get
        {
            var dir = Path.Combine(DataDir, "history");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenFolder(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch { }
    }
}

/// <summary>Expands %VAR% and single-segment * globs in catalog paths.</summary>
public static class PathExpander
{
    public static IEnumerable<string> Expand(string pattern)
    {
        string expanded;
        try { expanded = Environment.ExpandEnvironmentVariables(pattern); }
        catch { yield break; }
        if (!expanded.Contains('*'))
        {
            if (File.Exists(expanded) || Directory.Exists(expanded)) yield return expanded;
            yield break;
        }

        var parts = expanded.Split('\\');
        if (parts.Length < 2) yield break;
        IEnumerable<string> current = new[] { parts[0] + "\\" };
        foreach (var part in parts.Skip(1))
        {
            if (part.Length == 0) continue;
            var next = new List<string>();
            foreach (var baseDir in current)
            {
                if (!Directory.Exists(baseDir)) continue;
                if (part.Contains('*'))
                {
                    try
                    {
                        next.AddRange(Directory.EnumerateFileSystemEntries(baseDir, part,
                            new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false }));
                    }
                    catch { /* inaccessible: skip */ }
                }
                else
                {
                    var p = Path.Combine(baseDir, part);
                    if (Directory.Exists(p) || File.Exists(p) || part.Contains('*')) next.Add(p);
                }
            }
            current = next;
            if (!current.Any()) yield break;
        }
        foreach (var p in current)
            if (File.Exists(p) || Directory.Exists(p)) yield return p;
    }
}

public static class RecycleBin
{
    public static (long bytes, long items) Query()
    {
        if (!Env.IsWindows) return (0, 0);
        try
        {
            var info = new Native.ShQueryRbInfo { cbSize = (uint)Marshal.SizeOf<Native.ShQueryRbInfo>() };
            if (Native.SHQueryRecycleBinW(null, ref info) == 0) return (Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems));
        }
        catch { }
        return (0, 0);
    }

    public static bool Empty() => Env.IsWindows && Native.SHEmptyRecycleBinW(IntPtr.Zero, null, 0x1 | 0x2 | 0x4) == 0;

    /// <summary>Sends one file or folder to the Recycle Bin (undoable). False when Windows refuses.</summary>
    public static bool Send(string path)
    {
        if (!Env.IsWindows || !(File.Exists(path) || Directory.Exists(path))) return false;
        try
        {
            var op = new Native.ShFileOpStruct
            {
                wFunc = 0x0003, // FO_DELETE
                pFrom = path + "\0",
                fFlags = 0x0040 | 0x0010 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | NOERRORUI
            };
            int rc = Native.SHFileOperation(ref op);
            return rc == 0 && !op.fAnyOperationsAborted;
        }
        catch { return false; }
    }
}

public sealed record ScanProgress(int Done, int Total, string RuleName, ScanResult? Completed, long FoundBytes, long FoundFiles);

public sealed class Scanner
{
    /// <summary>
    /// Scans rules in parallel with bounded concurrency. Every file is counted once by
    /// file id across the whole scan, so overlapping rules and hardlinks never inflate totals.
    /// </summary>
    public async Task<List<ScanResult>> ScanAsync(IEnumerable<Rule> rules,
        IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var list = rules.ToList();
        var dedupe = new DedupeSet();
        var results = new List<ScanResult>();
        var gate = new object();
        int done = 0;
        long foundBytes = 0, foundFiles = 0;

        // Expand paths up front (cheap) so overlapping rules can be detected before scanning.
        var expanded = new List<string>[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            var r = list[i];
            // Sort so overlapping/glob-expanded paths are attributed the same way every scan
            // (directory enumeration order is not stable) and the path list is reproducible.
            expanded[i] = r.Action is "contents" or "folder"
                ? r.Paths.SelectMany(PathExpander.Expand)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : new List<string>();
        }

        // Rules whose paths overlap share files. They must be measured sequentially in catalog
        // order, otherwise whichever parallel worker finishes first claims the bytes and the
        // per-rule size changes from run to run. Rules that don't overlap still run in parallel.
        var parent = Enumerable.Range(0, list.Count).ToArray();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }
        for (int i = 0; i < list.Count; i++)
            for (int j = i + 1; j < list.Count; j++)
                if (expanded[i].Any(pi => expanded[j].Any(pj => PathsOverlap(pi, pj))))
                    Union(i, j);
        var components = Enumerable.Range(0, list.Count).GroupBy(Find).Select(g => g.OrderBy(i => i).ToList()).ToList();

        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
            CancellationToken = ct,
        };

        ScanResult Measure(int index, CancellationToken token)
        {
            var rule = list[index];
            var sw = Stopwatch.StartNew();
            var res = new ScanResult { Rule = rule };
            progress?.Report(new ScanProgress(Volatile.Read(ref done), list.Count, rule.Name, null, Interlocked.Read(ref foundBytes), Interlocked.Read(ref foundFiles)));

            if (rule.Action == "recyclebin")
            {
                var (bytes, items) = RecycleBin.Query();
                res.AllocatedBytes = bytes;
                res.FileCount = items;
            }
            else if (rule.Action is "contents" or "folder")
            {
                foreach (var path in expanded[index])
                {
                    token.ThrowIfCancellationRequested();
                    var m = FastMeasure.Measure(path, rule.MinAgeDays, dedupe, token);
                    res.Matched.Add(new MatchedPath
                    {
                        Path = path,
                        AllocatedBytes = m.Allocated,
                        FileCount = m.Files,
                        Included = true,
                    });
                    res.AllocatedBytes += m.Allocated;
                    res.LogicalBytes += m.Logical;
                    res.FileCount += m.Files;
                    res.CloudOnlyBytes += m.CloudOnly;
                }
                // Largest first, path as tie-break: the first row is always the same folder on every scan.
                res.Matched.Sort((a, b) =>
                {
                    int c = b.AllocatedBytes.CompareTo(a.AllocatedBytes);
                    if (c == 0) c = b.FileCount.CompareTo(a.FileCount);
                    if (c == 0) c = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
                    return c;
                });
            }
            sw.Stop();
            res.DurationMs = sw.ElapsedMilliseconds;
            res.Selected = rule.Tier == 1 && res.AllocatedBytes > 0;

            lock (gate)
            {
                results.Add(res);
                done++;
                foundBytes += res.AllocatedBytes;
                foundFiles += res.FileCount;
                progress?.Report(new ScanProgress(done, list.Count, rule.Name, res, foundBytes, foundFiles));
            }
            return res;
        }

        await Parallel.ForEachAsync(components, opts, async (component, token) =>
        {
            foreach (var index in component)
            {
                token.ThrowIfCancellationRequested();
                Measure(index, token);
                await Task.CompletedTask;
            }
        });

        return results.OrderByDescending(r => r.AllocatedBytes).ThenBy(r => r.Rule.Name).ToList();
    }

    private static bool PathsOverlap(string a, string b)
    {
        a = Path.TrimEndingDirectorySeparator(a);
        b = Path.TrimEndingDirectorySeparator(b);
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Length < b.Length && b.StartsWith(a, StringComparison.OrdinalIgnoreCase) && b[a.Length] == Path.DirectorySeparatorChar) return true;
        if (b.Length < a.Length && a.StartsWith(b, StringComparison.OrdinalIgnoreCase) && a[b.Length] == Path.DirectorySeparatorChar) return true;
        return false;
    }

    /// <summary>
    /// Fresh measurement of the result's included matched paths (used before/after cleaning).
    /// Excluded paths are measured neither before nor after, so a partially selected rule only
    /// ever reports bytes it was allowed to touch.
    /// </summary>
    public static MeasureResult MeasurePaths(ScanResult res, CancellationToken ct = default)
    {
        var total = new MeasureResult();
        if (res.Rule.Action == "recyclebin")
        {
            var (bytes, items) = RecycleBin.Query();
            total.Allocated = bytes; total.Files = items;
            return total;
        }
        var dedupe = new DedupeSet();
        foreach (var path in res.Matched)
        {
            if (!path.Included) continue;
            var m = FastMeasure.Measure(path.Path, res.Rule.MinAgeDays, dedupe, ct);
            total.Add(m);
        }
        return total;
    }
}

public sealed record CleanProgress(string RuleName, int Done, int Total);

public sealed class Cleaner
{
    public bool UseRecycleBin { get; set; }
    public bool DryRun { get; set; }
    public string DriveRoot { get; set; } = Env.SystemDriveRoot;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<CleanReport> CleanAsync(IEnumerable<ScanResult> selected,
        IProgress<CleanProgress>? progress, CancellationToken ct)
    {
        // IncludedBytes, not AllocatedBytes: unticking every folder of a rule leaves nothing to do.
        var targets = selected.Where(r => r.Selected && r.Rule.Deletable && r.IncludedBytes > 0).ToList();
        var report = new CleanReport
        {
            FreeBefore = Env.DriveSpace(DriveRoot).free,
            DryRun = DryRun,
            UsedRecycleBin = UseRecycleBin,
        };
        var swTotal = Stopwatch.StartNew();
        int done = 0;

        foreach (var res in targets)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new CleanProgress(res.Rule.Name, done, targets.Count));
            var sw = Stopwatch.StartNew();
            long freed = 0; int deleted = 0, skipped = 0; string? error = null;
            try
            {
                var before = Scanner.MeasurePaths(res, ct);

                if (res.Rule.Action == "recyclebin")
                {
                    if (DryRun) { freed = before.Allocated; }
                    else
                    {
                        bool ok = RecycleBin.Empty();
                        if (!ok) error = "Windows did not confirm emptying the Recycle Bin.";
                        await Task.Delay(400, ct);
                        var after = RecycleBin.Query();
                        freed = Math.Max(0, before.Allocated - after.bytes);
                        deleted = (int)Math.Min(before.Files, int.MaxValue);
                    }
                }
                else
                {
                    var paths = res.Matched.Where(p => p.Included).Select(p => p.Path).ToList();
                    if (DryRun)
                    {
                        freed = before.Allocated;
                    }
                    else
                    {
                        foreach (var path in paths)
                        {
                            ct.ThrowIfCancellationRequested();
                            IEnumerable<string> entries;
                            if (res.Rule.Action == "folder")
                                entries = new[] { path };
                            else if (Directory.Exists(path))
                            {
                                try { entries = Directory.EnumerateFileSystemEntries(path).ToArray(); }
                                catch { skipped++; continue; }
                            }
                            else entries = new[] { path };

                            foreach (var e in entries)
                            {
                                ct.ThrowIfCancellationRequested();
                                try
                                {
                                    int n = CountFiles(e);
                                    DeleteEntry(e);
                                    deleted += Math.Max(1, n);
                                }
                                catch { skipped += Math.Max(1, CountFilesSafe(e)); }
                            }
                        }
                        // The honest number: re-measure what is actually left of this rule.
                        var after = Scanner.MeasurePaths(res, ct);
                        freed = Math.Max(0, before.Allocated - after.Allocated);
                        // Anything moved to the Recycle Bin does not free space yet.
                        if (UseRecycleBin) freed = 0;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { error = ex.Message; }

            sw.Stop();
            report.Outcomes.Add(new CleanOutcome(res.Rule.Id, res.Rule.Name, freed, deleted, skipped, error) { Duration = sw.Elapsed });
            done++;
            progress?.Report(new CleanProgress(res.Rule.Name, done, targets.Count));
        }

        // Give the filesystem a moment to settle before asking Windows for free space.
        await Task.Delay(600, ct);
        report.FreeAfter = Env.DriveSpace(DriveRoot).free;
        report.Finished = DateTimeOffset.Now;
        swTotal.Stop();
        // A no-op clean (nothing selected or only explain-only rules) is not an event worth recording.
        if (!DryRun && report.Outcomes.Count > 0) History.Save(report);
        return report;
    }

    private static int CountFiles(string path)
    {
        try
        {
            if (File.Exists(path)) return 1;
            if (!Directory.Exists(path)) return 0;
            return Directory.EnumerateFiles(path, "*", new EnumerationOptions
            { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }).Count();
        }
        catch { return 0; }
    }

    private static int CountFilesSafe(string path)
    {
        try { return CountFiles(path); } catch { return 0; }
    }

    private void DeleteEntry(string path)
    {
        if (UseRecycleBin)
        {
            var op = new Native.ShFileOpStruct
            {
                wFunc = 0x0003, // FO_DELETE
                pFrom = path + "\0",
                fFlags = 0x0040 | 0x0010 | 0x0400, // ALLOWUNDO | NOCONFIRMATION | NOERRORUI
            };
            int rc = Native.SHFileOperation(ref op);
            if (rc != 0 || op.fAnyOperationsAborted) throw new IOException("Recycle failed: " + path);
            return;
        }

        if (Directory.Exists(path))
        {
            ClearAttributes(path);
            Directory.Delete(path, recursive: true);
        }
        else if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    private static void ClearAttributes(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions
                     { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                try
                {
                    var a = File.GetAttributes(f);
                    if ((a & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                        File.SetAttributes(f, FileAttributes.Normal);
                }
                catch { }
            }
        }
        catch { }
    }

    public static void RunGuided(Rule rule, Action<string>? onError = null)
    {
        try
        {
            if (rule.Action == "settings")
            {
                var uri = rule.Id == "defender-quarantine" ? "windowsdefender://threatsettings" : "ms-settings:";
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return;
            }
            if (rule.Command.Length == 0) return;
            bool elevate = rule.RequiresAdmin && !Env.IsAdmin;
            var psi = new ProcessStartInfo("cmd.exe", "/k " + rule.Command)
            {
                UseShellExecute = true,
                Verb = elevate ? "runas" : "",
            };
            Process.Start(psi);
        }
        catch (Exception ex) { onError?.Invoke(ex.Message); }
    }
}

public static class Automation
{
    public const string WeeklyTaskName = "ClearDrive Weekly";
    public const string WatcherTaskName = "ClearDrive Watcher";

    public static (bool exists, string info) QueryTask(string taskName)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{taskName}\" /FO LIST")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, "");
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(4000);
            if (p.ExitCode != 0) return (false, "");
            string info = "";
            foreach (var line in output.Split('\n'))
            {
                var t = line.Trim();
                if (t.StartsWith("Next Run Time:", StringComparison.OrdinalIgnoreCase)) { info = t; break; }
            }
            return (true, info);
        }
        catch { return (false, ""); }
    }

    public static bool InstallWeekly(string exePath, string day = "SUN", string time = "03:00")
    {
        string args = $"/Create /TN \"{WeeklyTaskName}\" /TR \"\\\"{exePath}\\\" --clean --tier 1 --yes\" " +
                      $"/SC WEEKLY /D {day} /ST {time} /F";
        return RunSchtasks(args);
    }

    public static bool RemoveTask(string taskName) => RunSchtasks($"/Delete /TN \"{taskName}\" /F");

    public static bool InstallWatcher(string exePath)
    {
        string args = $"/Create /TN \"{WatcherTaskName}\" /TR \"\\\"{exePath}\\\" --tray\" /SC ONLOGON /RL LIMITED /F";
        return RunSchtasks(args);
    }

    private static bool RunSchtasks(string args)
    {
        try
        {
            if (!Env.IsAdmin)
            {
                // Elevation goes through the UAC prompt; we can only confirm it launched.
                using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
                {
                    UseShellExecute = true, Verb = "runas",
                });
                return p != null;
            }
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit(15000);
            return proc.ExitCode == 0;
        }
        catch { return false; }
    }
}
