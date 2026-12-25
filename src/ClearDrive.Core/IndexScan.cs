using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ClearDrive.Core;

public enum IndexEngine { Auto = 0, WizTree = 1, BuiltIn = 2 }

/// <summary>One progress report while an index is being built. Percent is 0..100, or -1 when unknown.</summary>
public sealed record IndexProgress(string Phase, double Percent, string Detail);

/// <summary>The finished index plus how it was produced (and any honest note about a fallback).</summary>
public sealed record IndexResult(FileIndex Index, string EngineDetail, string? Note);

/// <summary>
/// Builds a <see cref="FileIndex"/>: WizTree's MFT export when WizTree is installed and allowed
/// (fast, needs admin for a whole drive), otherwise ClearDrive's own single-stream walker.
/// The result is the same shape either way, so every feature works with or without WizTree.
/// </summary>
public static class IndexScan
{
    /// <summary>
    /// Builds an index for <paramref name="root"/>. Never throws for a provider failure:
    /// a WizTree problem falls back to the built-in walker and reports it in <see cref="IndexResult.Note"/>.
    /// Throws <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled.
    /// </summary>
    public static async Task<IndexResult> RunAsync(string root, IndexEngine engine, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("root is required", nameof(root));
        root = FileIndex.NormalizeRoot(root);
        bool isDriveRoot = IsDriveRoot(root);

        if (engine != IndexEngine.BuiltIn)
        {
            var wt = WizTree.Locate();
            if (wt == null)
            {
                if (engine == IndexEngine.WizTree)
                    progress?.Report(new IndexProgress("WizTree is not installed", -1, "Falling back to the built-in scan."));
                // fall through to built-in
                var built = await BuildBuiltInAsync(root, progress, ct).ConfigureAwait(false);
                return engine == IndexEngine.WizTree
                    ? built with { Note = "WizTree was not found on this PC, so the built-in scan was used instead." }
                    : built;
            }

            try
            {
                var index = await WizTree.BuildIndexAsync(wt, root, isDriveRoot, progress, ct).ConfigureAwait(false);
                return new IndexResult(index, index.EngineDetail, null);
            }
            catch (OperationCanceledException) { throw; }
            catch (WizTree.ElevationCancelledException)
            {
                progress?.Report(new IndexProgress("Using the built-in scan", -1, "Administrator approval was cancelled; WizTree was skipped."));
                var built = await BuildBuiltInAsync(root, progress, ct).ConfigureAwait(false);
                return built with { Note = "Administrator approval was cancelled, so ClearDrive used its built-in scan. It is slower but gives the same answers." };
            }
            catch (Exception ex)
            {
                progress?.Report(new IndexProgress("Using the built-in scan", -1, $"WizTree could not be used ({ex.Message})."));
                var built = await BuildBuiltInAsync(root, progress, ct).ConfigureAwait(false);
                return built with { Note = $"WizTree could not be used ({ex.Message}), so ClearDrive used its built-in scan instead." };
            }
        }

        return await BuildBuiltInAsync(root, progress, ct).ConfigureAwait(false);
    }

    private static bool IsDriveRoot(string normalizedRoot) =>
        normalizedRoot.Length == 3 && normalizedRoot[1] == ':' && normalizedRoot[2] == '\\';

    /// <summary>Reads the built-in walker recursively, top-level folders in parallel.</summary>
    private static async Task<IndexResult> BuildBuiltInAsync(string root, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new IndexProgress("Scanning folders", -1, root));
        return await Task.Run(() => BuiltInIndex.Build(root, progress, ct), ct).ConfigureAwait(false);
    }
}

/// <summary>Finds the installed WizTree and runs its command-line export.</summary>
public static class WizTree
{
    /// <summary>Smaller files barely matter for space claims and would make the probe pass slow.</summary>
    private const long HardlinkProbeMinBytes = 8 * 1024;

    public sealed record Install(string ExePath, string Version, string Display)
    {
        public bool Is64 => ExePath.EndsWith("WizTree64.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Thrown when the user cancels the UAC prompt.</summary>
    public sealed class ElevationCancelledException : Exception
    {
        public ElevationCancelledException() : base("Administrator approval was cancelled.") { }
    }

    private static Install? _cached;
    private static bool _probed;

    /// <summary>Locates WizTree on disk, highest version first. Returns null when it is not installed.</summary>
    public static Install? Locate()
    {
        if (_probed) return _cached;
        _probed = true;
        var dirs = new List<string>();
        void AddDir(string? d)
        {
            if (string.IsNullOrWhiteSpace(d)) return;
            d = d.Trim().Trim('"');
            if (d.Length == 0) return;
            if (!dirs.Contains(d, StringComparer.OrdinalIgnoreCase)) dirs.Add(d);
        }

        AddDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WizTree"));
        AddDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WizTree"));
        AddDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WizTree"));

        // Anything the uninstall registration remembers (portable / unusual install folders).
        foreach (var (hive, view) in new[]
                 {
                     (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64),
                     (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32),
                     (Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Default),
                 })
        {
            try
            {
                using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                using var uninst = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninst == null) continue;
                foreach (var name in uninst.GetSubKeyNames())
                {
                    if (!name.Contains("WizTree", StringComparison.OrdinalIgnoreCase)) continue;
                    using var k = uninst.OpenSubKey(name);
                    if (k == null) continue;
                    string? loc = k.GetValue("InstallLocation") as string;
                    if (!string.IsNullOrWhiteSpace(loc)) AddDir(loc);
                    string? icon = k.GetValue("DisplayIcon") as string;
                    if (!string.IsNullOrWhiteSpace(icon))
                    {
                        int comma = icon.LastIndexOf(',');
                        string exe = (comma > 0 ? icon[..comma] : icon).Trim().Trim('"');
                        string? d = Path.GetDirectoryName(exe);
                        if (!string.IsNullOrWhiteSpace(d)) AddDir(d);
                    }
                }
            }
            catch { /* unreadable registry: nothing to add */ }
        }

        Install? best = null;
        foreach (var dir in dirs)
        {
            foreach (var exeName in new[] { "WizTree64.exe", "WizTree.exe" })
            {
                string exe = Path.Combine(dir, exeName);
                if (!File.Exists(exe)) continue;
                string version = "";
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(exe);
                    version = vi.FileVersion ?? vi.ProductVersion ?? "";
                    int sp = version.IndexOf(' ');
                    if (sp > 0) version = version[..sp];
                    version = version.Trim();
                }
                catch { /* version is only for display */ }
                var info = new Install(exe, version, version.Length > 0 ? $"WizTree {version}" : "WizTree");
                // Prefer the 64-bit build, then the higher version.
                if (best == null || (info.Is64 && !best.Is64) ||
                    (info.Is64 == best.Is64 && string.CompareOrdinal(info.Version, best.Version) > 0))
                    best = info;
            }
        }
        _cached = best;
        return best;
    }

    /// <summary>
    /// Runs WizTree's CLI export to a temp CSV, parses it, fixes hardlinks and returns the index.
    /// A drive-root scan needs administrator rights to read the MFT; we ask for them only then.
    /// </summary>
    internal static async Task<FileIndex> BuildIndexAsync(Install wt, string root, bool isDriveRoot, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ClearDrive");
        Directory.CreateDirectory(tempDir);
        string csv = Path.Combine(tempDir, $"wiztree-{Guid.NewGuid():N}.csv");
        try
        {
            bool elevate = isDriveRoot && !Env.IsAdmin;
            progress?.Report(new IndexProgress(elevate ? "Waiting for administrator approval" : "Starting WizTree", -1, wt.Display));

            var builder = await Task.Run(() => RunExport(wt, root, csv, elevate, progress, ct), ct).ConfigureAwait(false);

            if (builder.Count == 0)
                throw new InvalidOperationException("WizTree produced an empty export");

            progress?.Report(new IndexProgress("Checking hard links", 0, "So shared files are counted once"));
            await FixHardlinksAsync(builder, root, progress, ct).ConfigureAwait(false);

            progress?.Report(new IndexProgress("Building map", 95, ""));
            var index = builder.Build("WizTree", wt.Display);
            progress?.Report(new IndexProgress("Done", 100, ""));
            return index;
        }
        finally
        {
            try { if (File.Exists(csv)) File.Delete(csv); } catch { /* temp file, best effort */ }
        }
    }

    private static FileIndexBuilder RunExport(Install wt, string root, string csv, bool elevate, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        string args = $"\"{root}\" /export=\"{csv}\" /quiet /nosave";
        if (Env.IsAdmin) args += " /admin=1";

        var psi = new ProcessStartInfo
        {
            FileName = wt.ExePath,
            Arguments = args,
            UseShellExecute = elevate,
            CreateNoWindow = !elevate,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        if (elevate) psi.Verb = "runas";

        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new ElevationCancelledException();
        }
        if (p == null) throw new InvalidOperationException("WizTree did not start");

        using (p)
        {
            progress?.Report(new IndexProgress(elevate ? "WizTree is scanning (administrator window)" : "WizTree is scanning", -1, root));
            // WizTree exits right after writing the CSV. Wait in short slices so cancel is quick.
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (ct.IsCancellationRequested)
                {
                    try { if (!p.HasExited) p.Kill(true); } catch { }
                    throw new OperationCanceledException(ct);
                }
                if (p.WaitForExit(150)) break;
                if (sw.Elapsed > TimeSpan.FromMinutes(15))
                {
                    try { if (!p.HasExited) p.Kill(true); } catch { }
                    throw new TimeoutException("WizTree did not finish within 15 minutes");
                }
            }
            ct.ThrowIfCancellationRequested();
            int code = 0;
            try { code = p.ExitCode; } catch { }
            if (!File.Exists(csv) || new FileInfo(csv).Length == 0)
                throw new InvalidOperationException($"WizTree wrote no export (exit code {code})");

            progress?.Report(new IndexProgress("Reading WizTree results", 0, ""));
            return CsvParser.Parse(csv, root, progress, ct);
        }
    }

    /// <summary>
    /// WizTree's export counts every hardlink name as its own file, so WinSxS/System32 look double
    /// their real size. For every file ≥ 8 KB we ask Windows for its file id and number of names;
    /// a second name that points at an id already counted gets its bytes set to zero. Sizes that
    /// are the same file on disk are then counted exactly once, like the rest of ClearDrive.
    /// </summary>
    private static async Task FixHardlinksAsync(FileIndexBuilder builder, string root, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        int count = builder.Count;
        var candidates = new List<int>();
        for (int i = 1; i < count; i++)
        {
            if ((builder.AttributesOf(i) & Native.ATTR_DIRECTORY) != 0) continue;
            if (builder.AllocatedOf(i) < HardlinkProbeMinBytes) continue;
            candidates.Add(i);
        }
        if (candidates.Count == 0) return;

        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct,
        };

        // Probe in parallel, then decide in tree order (parents before children, siblings
        // alphabetical) so the same name always keeps the bytes from run to run.
        int n = candidates.Count;
        var volumes = new uint[n];
        var ids = new ulong[n];
        var links = new uint[n];
        var ok = new bool[n];
        int done = 0;
        var lastReport = 0;

        await Parallel.ForEachAsync(Enumerable.Range(0, n), opts, (i, token) =>
        {
            token.ThrowIfCancellationRequested();
            string path = builder.PathOf(candidates[i]);
            ok[i] = ProbeLinks(path, out volumes[i], out ids[i], out links[i]);
            int d = Interlocked.Increment(ref done);
            if ((d & 255) == 0 || d == n)
            {
                int p = (int)(d * 100L / n);
                if (p != Volatile.Read(ref lastReport) || d == n)
                {
                    Volatile.Write(ref lastReport, p);
                    progress?.Report(new IndexProgress("Checking hard links", p, $"{Format.Count(d)} of {Format.Count(n)} files"));
                }
            }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var seen = new HashSet<FileKey>();
        for (int i = 0; i < n; i++)
        {
            if (!ok[i]) continue; // could not ask Windows: keep the size WizTree reported, never guess
            var key = new FileKey(volumes[i], ids[i]);
            if (!seen.Add(key) && links[i] > 1)
            {
                // Another name for a file on disk that is already counted: these bytes are shared.
                builder.SetAllocated(candidates[i], 0);
            }
        }
    }

    private static bool ProbeLinks(string path, out uint volume, out ulong id, out uint links)
    {
        volume = 0; id = 0; links = 0;
        using var h = Native.CreateFileW(Native.ToExtended(path), Native.FILE_READ_ATTRIBUTES,
            Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
        if (h.IsInvalid) return false;
        if (!Native.GetFileInformationByHandle(h, out var bh)) return false;
        volume = bh.VolumeSerialNumber;
        id = ((ulong)bh.FileIndexHigh << 32) | bh.FileIndexLow;
        links = bh.NumberOfLinks;
        return true;
    }

    /// <summary>Parses WizTree's CSV export (strict DFS pre-order, quoted full paths) into a builder.</summary>
    internal static class CsvParser
    {
        public static FileIndexBuilder Parse(string csvPath, string root, IProgress<IndexProgress>? progress, CancellationToken ct)
        {
            root = FileIndex.NormalizeRoot(root);
            int baseDepth = Depth(root);
            var b = new FileIndexBuilder();
            bool rootAdded = false;
            int lineNo = 0, anomalies = 0;
            var stack = new List<int>(64); // stack[d] = node id of the directory at depth d (or -1 when skipped)

            using var fs = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
            long total = fs.Length;
            using var sr = new StreamReader(fs, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 20);
            int lastPosPct = -1;
            long lastReportPos = 0;
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                lineNo++;
                if (line.Length < 3 || line[0] != '"') continue; // banner ("Generated by…") and header
                ct.ThrowIfCancellationRequested();

                int close = line.IndexOf('"', 1);
                if (close < 0) { anomalies++; continue; }
                ReadOnlySpan<char> path = line.AsSpan(1, close - 1);
                if (path.Length == 0) continue;

                bool trailingSep = path[^1] == '\\';
                ReadOnlySpan<char> trimmed = trailingSep ? path[..^1] : path;
                int depth = CountBackslashes(trimmed) - baseDepth;
                if (depth < 0) { anomalies++; continue; }

                var rest = line.AsSpan(close + 1);
                if (rest.Length > 0 && rest[0] == ',') rest = rest[1..];
                // Size, Allocated, Modified, Attributes
                if (!NextField(ref rest, out var fSize) || !NextField(ref rest, out var fAlloc) ||
                    !NextField(ref rest, out var fMod) || !NextField(ref rest, out var fAttr))
                { anomalies++; continue; }

                if (!long.TryParse(fSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out long logical)) logical = 0;
                if (!long.TryParse(fAlloc, NumberStyles.Integer, CultureInfo.InvariantCulture, out long alloc)) alloc = 0;
                uint attrs = 0;
                if (long.TryParse(fAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long a)) attrs = (uint)a;
                long ticks = ParseModified(fMod);
                bool isDir = trailingSep || (attrs & Native.ATTR_DIRECTORY) != 0;

                if (depth == 0)
                {
                    if (!rootAdded)
                    {
                        b.AddRoot(root, new DateTime(ticks == 0 ? DateTime.Now.Ticks : ticks));
                        rootAdded = true;
                    }
                    stack.Clear();
                    stack.Add(0);
                    continue;
                }
                if (!rootAdded)
                {
                    // A CSV without a root row: treat as missing.
                    throw new InvalidDataException("WizTree export has no root row");
                }

                // Parent is the directory at depth-1 on the current DFS stack.
                int parent;
                if (depth - 1 < stack.Count) parent = stack[depth - 1];
                else
                {
                    // Unexpected jump: attach to the deepest known directory and note it.
                    anomalies++;
                    parent = stack.Count > 0 ? stack[^1] : -1;
                }
                while (stack.Count < depth) stack.Add(parent);

                ReadOnlySpan<char> nameSpan = NameSpan(trimmed);
                if (nameSpan.Length == 0) { anomalies++; continue; }
                string name = nameSpan.ToString();
                int childId = -1;

                if (isDir)
                {
                    bool skip = (attrs & (Native.ATTR_REPARSE_POINT | Native.ATTR_CLOUD_MASK)) != 0 || parent < 0;
                    if (!skip)
                        childId = b.AddChild(parent, name, true, 0, 0, ticks, attrs | Native.ATTR_DIRECTORY);
                    if (stack.Count > depth) stack.RemoveRange(depth, stack.Count - depth);
                    stack.Add(skip ? -1 : childId);
                }
                else
                {
                    if (parent >= 0 && (attrs & Native.ATTR_REPARSE_POINT) == 0)
                    {
                        if ((attrs & Native.ATTR_CLOUD_MASK) != 0)
                        {
                            // Placeholder whose bytes are not on this disk: counted as cloud-only, not allocated.
                            b.AddCloudBytes(parent, logical);
                        }
                        else
                        {
                            b.AddChild(parent, name, false, Math.Max(0, alloc), Math.Max(0, logical), ticks, attrs);
                        }
                    }
                }

                if (anomalies > 2000)
                    throw new InvalidDataException("WizTree export could not be read reliably");

                if (progress != null && (lineNo & 4095) == 0)
                {
                    long pos = fs.Position;
                    if (pos - lastReportPos > 256 * 1024)
                    {
                        lastReportPos = pos;
                        double pct = total > 0 ? Math.Clamp(pos * 100.0 / total, 0, 100) : 0;
                        int rounded = (int)pct;
                        if (rounded != lastPosPct)
                        {
                            lastPosPct = rounded;
                            progress.Report(new IndexProgress("Reading WizTree results", pct, ""));
                        }
                    }
                }
            }

            if (!rootAdded || b.Count == 0) throw new InvalidDataException("WizTree export is empty");
            return b;
        }

        private static int CountBackslashes(ReadOnlySpan<char> s)
        {
            int n = 0;
            for (int i = 0; i < s.Length; i++) if (s[i] == '\\') n++;
            return n;
        }

        private static int Depth(string path) => CountBackslashes(path.AsSpan().TrimEnd('\\'));

        private static ReadOnlySpan<char> NameSpan(ReadOnlySpan<char> trimmedPath)
        {
            int i = trimmedPath.LastIndexOf('\\');
            return i < 0 ? trimmedPath : trimmedPath[(i + 1)..];
        }

        private static bool NextField(ref ReadOnlySpan<char> rest, out ReadOnlySpan<char> field)
        {
            if (rest.Length == 0) { field = default; return false; }
            int comma = rest.IndexOf(',');
            if (comma < 0)
            {
                field = rest;
                rest = default;
                return true;
            }
            field = rest[..comma];
            rest = rest[(comma + 1)..];
            return true;
        }

        /// <summary>WizTree writes local time as yyyy/MM/dd HH:mm:ss.</summary>
        internal static long ParseModified(ReadOnlySpan<char> s)
        {
            // yyyy/MM/dd HH:mm:ss
            if (s.Length < 19) return 0;
            if (!TryDigits(s, 0, 4, out int y) || !TryDigits(s, 5, 2, out int mo) || !TryDigits(s, 8, 2, out int d) ||
                !TryDigits(s, 11, 2, out int h) || !TryDigits(s, 14, 2, out int mi) || !TryDigits(s, 17, 2, out int sec))
                return 0;
            try { return new DateTime(y, mo, d, h, mi, sec, DateTimeKind.Unspecified).Ticks; }
            catch { return 0; }
        }

        private static bool TryDigits(ReadOnlySpan<char> s, int start, int len, out int value)
        {
            value = 0;
            if (s.Length < start + len) return false;
            for (int i = 0; i < len; i++)
            {
                char c = s[start + i];
                if (c < '0' || c > '9') return false;
                value = value * 10 + (c - '0');
            }
            return true;
        }
    }
}

/// <summary>
/// ClearDrive's own index builder: the same single-stream FileIdBothDirectoryInfo walk the cleaner
/// uses. Top-level folders are walked in parallel and merged, hardlinks are dropped by
/// (volume, file id) while walking, and cloud-only placeholders become CloudOnly bytes.
/// </summary>
public static class BuiltInIndex
{
    public static IndexResult Build(string root, IProgress<IndexProgress>? progress, CancellationToken ct)
    {
        root = FileIndex.NormalizeRoot(root);
        var sw = Stopwatch.StartNew();

        // Enumerate the root's direct children first.
        var (dirs, files) = TreeWalker.TopLevel(root, 0, ct);
        // Also read the root's own timestamp and cloud/root-level files.
        var builder = new FileIndexBuilder();
        DateTime rootTime = DateTime.Now;
        try { rootTime = Directory.GetLastWriteTime(root); } catch { }

        // Direct files need file ids, which TopLevel already gives us. Sort so the tree is stable.
        builder.AddRoot(root, rootTime);

        var dedupe = new DedupeSet();
        var fileList = files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var f in fileList)
        {
            ct.ThrowIfCancellationRequested();
            if (!dedupe.TryAdd(f.Volume, f.FileId)) continue; // hardlink already counted under another name in this folder
            long alloc = f.Allocated;
            builder.AddChild(0, Path.GetFileName(f.Path), false, alloc, f.Logical, ToLocalTicks(f.LastWriteFileTime), f.Attributes);
        }

        var sortedDirs = dirs.OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList();
        // Keep the parallel result in deterministic order: one builder per directory, then merge in sorted order.
        var subBuilders = new FileIndexBuilder?[sortedDirs.Count];
        int doneDirs = 0;
        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct,
        };
        var lastPct = -1;

        Parallel.For(0, sortedDirs.Count, opts, i =>
        {
            ct.ThrowIfCancellationRequested();
            string dirPath = sortedDirs[i];
            var sb = new FileIndexBuilder();
            DateTime dt = DateTime.Now;
            try { dt = Directory.GetLastWriteTime(dirPath); } catch { }
            sb.AddRoot(Path.GetFileName(dirPath), dt);
            WalkInto(sb, 0, dirPath, dedupe, ct);
            subBuilders[i] = sb;
            int d = Interlocked.Increment(ref doneDirs);
            int pct = sortedDirs.Count > 0 ? Math.Min(99, d * 100 / (sortedDirs.Count + 1)) : 100;
            if (pct != Volatile.Read(ref lastPct))
            {
                Volatile.Write(ref lastPct, pct);
                progress?.Report(new IndexProgress("Scanning folders", pct, dirPath));
            }
        });

        for (int i = 0; i < sortedDirs.Count; i++)
        {
            var sb = subBuilders[i];
            if (sb == null) continue;
            // Add the top-level folder itself, then everything below it.
            int folderId = builder.AddChild(0, Path.GetFileName(sortedDirs[i]), true, 0, 0, sb.ModifiedTicksOf(0), Native.ATTR_DIRECTORY);
            builder.MergeSubtree(folderId, sb);
        }

        progress?.Report(new IndexProgress("Building map", 99, ""));
        var index = builder.Build("Built-in", "ClearDrive built-in scan");
        progress?.Report(new IndexProgress("Done", 100, ""));
        return new IndexResult(index, "ClearDrive built-in scan", null);
    }

    private static long ToLocalTicks(long fileTimeUtc)
    {
        if (fileTimeUtc <= 0) return 0;
        try { return DateTime.FromFileTimeUtc(fileTimeUtc).ToLocalTime().Ticks; }
        catch { return 0; }
    }

    /// <summary>Walks one directory subtree, adding every entry under <paramref name="attachTo"/>.</summary>
    private static void WalkInto(FileIndexBuilder b, int attachTo, string dirPath, DedupeSet dedupe, CancellationToken ct)
    {
        // Iterative: each frame is (builder folder id, filesystem folder path).
        var stack = new Stack<(int node, string path)>();
        stack.Push((attachTo, dirPath));
        IntPtr buf = Marshal.AllocHGlobal(Native.BufferSize);
        try
        {
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (folderNode, folderPath) = stack.Pop();
                using var h = Native.CreateFileW(Native.ToExtended(folderPath), Native.FILE_LIST_DIRECTORY,
                    Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
                if (h.IsInvalid) continue;
                if (!Native.GetFileInformationByHandle(h, out var bh)) continue;
                uint vol = bh.VolumeSerialNumber;

                // Collect children to keep the builder's sibling order deterministic.
                var childDirs = new List<(string name, string path, long time, uint attrs)>();
                var childFiles = new List<(string name, long alloc, long logical, long time, uint attrs, ulong id)>();
                while (Native.GetFileInformationByHandleEx(h, Native.FileIdBothDirectoryInfo, buf, Native.BufferSize))
                {
                    int off = 0;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int next = Marshal.ReadInt32(buf, off);
                        int nameLen = Marshal.ReadInt32(buf, off + 60);
                        long alloc = Marshal.ReadInt64(buf, off + 48);
                        long eof = Marshal.ReadInt64(buf, off + 40);
                        uint attrs = (uint)Marshal.ReadInt32(buf, off + 56);

                        if (nameLen > 0 && nameLen <= 1024)
                        {
                            string name = Marshal.PtrToStringUni(buf + off + 104, nameLen / 2) ?? "";
                            if (name != "." && name != "..")
                            {
                                bool isDir = (attrs & Native.ATTR_DIRECTORY) != 0;
                                bool link = (attrs & Native.ATTR_REPARSE_POINT) != 0;
                                bool cloud = (attrs & Native.ATTR_CLOUD_MASK) != 0;
                                long lw = Marshal.ReadInt64(buf, off + 24);
                                if (isDir)
                                {
                                    if (!link && !cloud)
                                        childDirs.Add((name, Path.Combine(folderPath, name), lw, attrs));
                                }
                                else if (!link)
                                {
                                    if (cloud)
                                    {
                                        // Placeholder: bytes live in the cloud, not on this disk.
                                        b.AddCloudBytes(folderNode, eof);
                                    }
                                    else
                                    {
                                        ulong id = (ulong)Marshal.ReadInt64(buf, off + 96);
                                        childFiles.Add((name, alloc, eof, lw, attrs, id));
                                    }
                                }
                            }
                        }
                        if (next == 0) break;
                        off += next;
                    }
                }

                foreach (var f in childFiles.OrderBy(f => f.name, StringComparer.OrdinalIgnoreCase))
                {
                    if (!dedupe.TryAdd(vol, f.id)) continue; // second name for a file already counted
                    b.AddChild(folderNode, f.name, false, f.alloc, f.logical, ToLocalTicks(f.time), f.attrs);
                }
                // Push folders in reverse sorted order so the first (alphabetically) is popped first.
                var sortedDirs = childDirs.OrderByDescending(d => d.name, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var d in sortedDirs)
                {
                    int id = b.AddChild(folderNode, d.name, true, 0, 0, ToLocalTicks(d.time), d.attrs | Native.ATTR_DIRECTORY);
                    stack.Push((id, d.path));
                }
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
    }
}
