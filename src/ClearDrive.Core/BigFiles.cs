using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace ClearDrive.Core;

public sealed class BigFile
{
    public string Path { get; init; } = "";
    public long Allocated { get; init; }
    public long Logical { get; init; }
    public DateTime LastWrite { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Format.Bytes(Allocated);
    public string ModifiedText => Format.When(LastWrite);
}

public sealed record BigFileProgress(string CurrentDir, long FoundCount, long FoundBytes);

/// <summary>Finds the biggest files on a drive using the fast directory walker.</summary>
public static class BigFiles
{
    public static async Task<List<BigFile>> FindAsync(string root, long minBytes, IProgress<BigFileProgress>? progress, CancellationToken ct)
    {
        var (dirs, files) = TreeWalker.TopLevel(root, minBytes, ct);
        var bag = new ConcurrentBag<FileHit>();
        foreach (var f in files)
            if (f.Allocated >= minBytes) bag.Add(f);

        long count = bag.Count, bytes = bag.Sum(f => f.Allocated);
        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct,
        };

        await Parallel.ForEachAsync(dirs, opts, (dir, token) =>
        {
            TreeWalker.Walk(dir, minBytes, token, hit =>
            {
                if (hit.Allocated < minBytes) return;
                bag.Add(hit);
                long c = Interlocked.Increment(ref count);
                long b = Interlocked.Add(ref bytes, hit.Allocated);
                if ((c & 63) == 0) progress?.Report(new BigFileProgress(dir, c, b));
            });
            return ValueTask.CompletedTask;
        });

        // Hardlinks are the same file on disk: list each one once.
        var seen = new HashSet<FileKey>();
        var result = new List<BigFile>(bag.Count);
        foreach (var h in bag)
        {
            if (!seen.Add(new FileKey(h.Volume, h.FileId))) continue;
            result.Add(new BigFile
            {
                Path = h.Path, Allocated = h.Allocated, Logical = h.Logical,
                LastWrite = TreeWalker.FromFileTime(h.LastWriteFileTime),
            });
        }
        return result.OrderByDescending(f => f.Allocated).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Lists large files straight from an index (WizTree or built-in). Opening each candidate
    /// for its file id drops extra hardlink names so a file shared by two folders is listed once.
    /// </summary>
    public static async Task<List<BigFile>> FindInIndexAsync(FileIndex index, long minBytes, IProgress<BigFileProgress>? progress, CancellationToken ct, int startNode = 0)
    {
        var nodes = new List<int>();
        foreach (int n in index.DescendantFiles(startNode))
            if (index.AllocatedOf(n) >= minBytes) nodes.Add(n);
        nodes.Sort(); // tree order: the same hardlink name always wins

        int count = nodes.Count;
        var volumes = new uint[count];
        var ids = new ulong[count];
        var ok = new bool[count];
        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct,
        };
        await Parallel.ForEachAsync(Enumerable.Range(0, count), opts, (i, token) =>
        {
            token.ThrowIfCancellationRequested();
            string path = index.PathOf(nodes[i]);
            using var h = Native.CreateFileW(Native.ToExtended(path), Native.FILE_READ_ATTRIBUTES,
                Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
            if (!h.IsInvalid && Native.GetFileInformationByHandle(h, out var bh))
            {
                volumes[i] = bh.VolumeSerialNumber;
                ids[i] = ((ulong)bh.FileIndexHigh << 32) | bh.FileIndexLow;
                ok[i] = true;
            }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var seen = new HashSet<FileKey>();
        var result = new List<BigFile>(count);
        long foundBytes = 0;
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (ok[i] && !seen.Add(new FileKey(volumes[i], ids[i]))) continue; // another name for the same file
            int node = nodes[i];
            var bf = new BigFile
            {
                Path = index.PathOf(node),
                Allocated = index.AllocatedOf(node),
                Logical = index.LogicalOf(node),
                LastWrite = index.ModifiedOf(node),
            };
            result.Add(bf);
            foundBytes += bf.Allocated;
            if ((result.Count & 31) == 0) progress?.Report(new BigFileProgress(bf.Folder, result.Count, foundBytes));
        }
        progress?.Report(new BigFileProgress("", result.Count, foundBytes));
        return result.OrderByDescending(f => f.Allocated).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public sealed class DuplicateFile
{
    public string Path { get; init; } = "";
    public long Allocated { get; init; }
    public long Length { get; init; }
    public DateTime LastWrite { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
}

public sealed class DuplicateGroup
{
    public string Hash { get; init; } = "";
    public long Size { get; set; }
    public List<DuplicateFile> Files { get; set; } = new();
    public long Wasted => Size * Math.Max(0, Files.Count - 1);
    public string WastedText => Format.Bytes(Wasted);
    public string SizeText => Format.Bytes(Size);
    public string Title => $"{Files.Count} copies · {SizeText} each · {WastedText} recoverable";
}

public sealed record DuplicateProgress(string Stage, int Done, int Total);

/// <summary>
/// Hash-verified duplicate finder: exact size → 64 KB head hash → full SHA-256.
/// Program/system folders are skipped so a duplicate can never be a required system file.
/// </summary>
public static class Duplicates
{
    private const int HeadBytes = 64 * 1024;

    public static async Task<List<DuplicateGroup>> FindAsync(string root, long minBytes, IProgress<DuplicateProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new DuplicateProgress("Listing files", 0, 0));
        var (dirs, files) = TreeWalker.TopLevel(root, minBytes, ct);
        var excluded = ExcludedRoots();
        var bag = new ConcurrentBag<FileHit>();

        foreach (var f in files)
            if (f.Logical >= minBytes && (f.Attributes & (uint)FileAttributes.System) == 0) bag.Add(f);

        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct,
        };
        await Parallel.ForEachAsync(dirs.Where(d => !IsExcluded(d, excluded)), opts, (dir, token) =>
        {
            TreeWalker.Walk(dir, minBytes, token, hit =>
            {
                if (hit.Logical >= minBytes && (hit.Attributes & (uint)FileAttributes.System) == 0) bag.Add(hit);
            });
            return ValueTask.CompletedTask;
        });

        // Hardlinks share content by definition — they are not duplicates. Group the rest by exact size.
        var seen = new HashSet<FileKey>();
        var bySize = new Dictionary<long, List<FileHit>>();
        // Sorted so that when two hardlink names share one file, the same name always wins.
        foreach (var h in bag.OrderBy(h => h.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(new FileKey(h.Volume, h.FileId))) continue;
            if (!bySize.TryGetValue(h.Logical, out var l)) bySize[h.Logical] = l = new List<FileHit>();
            l.Add(h);
        }

        var candidates = bySize.Values.Where(l => l.Count >= 2).SelectMany(l => l).ToList();
        if (candidates.Count == 0) return new List<DuplicateGroup>();

        // Stage 2: 64 KB head hash filters out same-size different-content files cheaply.
        var heads = await HashAllAsync(candidates, HeadBytes, "Comparing 64 KB heads", progress, ct);
        var headGroups = heads.GroupBy(x => x.hash).Where(g => g.Count() >= 2)
            .SelectMany(g => g.Select(x => x.hit)).ToList();
        if (headGroups.Count == 0) return new List<DuplicateGroup>();

        // Stage 3: full SHA-256 on what is left.
        var full = await HashAllAsync(headGroups, 0, "Verifying full contents", progress, ct);
        return Finish(full);
    }

    /// <summary>
    /// Same finder, fed by an index (WizTree or built-in) instead of walking the disk.
    /// Excluded system folders are still skipped by path, hardlinks are dropped by file id,
    /// and the same head-then-full SHA-256 verification decides what is truly identical.
    /// Software / app-data matches are returned too; <see cref="DupSense.IsHiddenGroup"/> tells
    /// the UI which ones to keep out of the default view.
    /// </summary>
    public static async Task<List<DuplicateGroup>> FindInIndexAsync(FileIndex index, long minBytes, IProgress<DuplicateProgress>? progress, CancellationToken ct, int startNode = 0)
    {
        progress?.Report(new DuplicateProgress("Listing files", 0, 0));
        var excluded = ExcludedRoots();

        var nodes = new List<int>();
        var paths = new List<string>();
        foreach (int n in index.DescendantFiles(startNode))
        {
            ct.ThrowIfCancellationRequested();
            if (index.LogicalOf(n) < minBytes) continue;
            if ((index.AttributesOf(n) & (uint)FileAttributes.System) != 0) continue;
            string path = index.PathOf(n);
            if (IsExcluded(path, excluded)) continue;
            nodes.Add(n);
            paths.Add(path);
        }

        // Hardlinks share content by definition, so each file id is considered once.
        int count = nodes.Count;
        var volumes = new uint[count];
        var ids = new ulong[count];
        var ok = new bool[count];
        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
            CancellationToken = ct,
        };
        int probed = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, count), opts, (i, token) =>
        {
            token.ThrowIfCancellationRequested();
            using var h = Native.CreateFileW(Native.ToExtended(paths[i]), Native.FILE_READ_ATTRIBUTES,
                Native.SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING, Native.BACKUP_SEMANTICS, IntPtr.Zero);
            if (!h.IsInvalid && Native.GetFileInformationByHandle(h, out var bh))
            {
                volumes[i] = bh.VolumeSerialNumber;
                ids[i] = ((ulong)bh.FileIndexHigh << 32) | bh.FileIndexLow;
                ok[i] = true;
            }
            int d = Interlocked.Increment(ref probed);
            if ((d & 1023) == 0) progress?.Report(new DuplicateProgress("Checking files", d, count));
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var seen = new HashSet<FileKey>();
        var bySize = new Dictionary<long, List<FileHit>>();
        for (int i = 0; i < count; i++)
        {
            if (ok[i] && !seen.Add(new FileKey(volumes[i], ids[i]))) continue;
            int node = nodes[i];
            long logical = index.LogicalOf(node);
            if (!bySize.TryGetValue(logical, out var l)) bySize[logical] = l = new List<FileHit>();
            l.Add(new FileHit
            {
                Path = paths[i],
                Allocated = index.AllocatedOf(node),
                Logical = logical,
                LastWriteFileTime = LocalToFileTime(index.ModifiedOf(node)),
                Attributes = index.AttributesOf(node),
                Volume = ok[i] ? volumes[i] : 0,
                FileId = ok[i] ? ids[i] : 0,
            });
        }

        var candidates = bySize.Values.Where(l => l.Count >= 2).SelectMany(l => l).ToList();
        if (candidates.Count == 0) return new List<DuplicateGroup>();

        var heads = await HashAllAsync(candidates, HeadBytes, "Comparing 64 KB heads", progress, ct);
        var headGroups = heads.GroupBy(x => x.hash).Where(g => g.Count() >= 2)
            .SelectMany(g => g.Select(x => x.hit)).ToList();
        if (headGroups.Count == 0) return new List<DuplicateGroup>();

        var full = await HashAllAsync(headGroups, 0, "Verifying full contents", progress, ct);
        return Finish(full);
    }

    private static long LocalToFileTime(DateTime local)
    {
        if (local.Ticks <= 0) return 0;
        try { return DateTime.SpecifyKind(local, DateTimeKind.Local).ToFileTimeUtc(); }
        catch { return 0; }
    }

    private static List<DuplicateGroup> Finish(ConcurrentBag<(string hash, FileHit hit)> full)
    {
        var result = new List<DuplicateGroup>();
        foreach (var g in full.GroupBy(x => x.hash))
        {
            if (g.Count() < 2) continue;
            var list = g.Select(x => x.hit).ToList();
            var filesList = list.Select(h => new DuplicateFile
            {
                Path = h.Path, Allocated = h.Allocated, Length = h.Logical,
                LastWrite = TreeWalker.FromFileTime(h.LastWriteFileTime),
            }).OrderBy(f => f.LastWrite).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            result.Add(new DuplicateGroup { Hash = g.Key, Size = list[0].Logical, Files = filesList });
        }
        return result.OrderByDescending(g => g.Wasted).ToList();
    }

    private static async Task<ConcurrentBag<(string hash, FileHit hit)>> HashAllAsync(
        List<FileHit> items, int maxBytes, string stage, IProgress<DuplicateProgress>? progress, CancellationToken ct)
    {
        var results = new ConcurrentBag<(string, FileHit)>();
        int done = 0, total = items.Count;
        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4),
            CancellationToken = ct,
        };
        await Parallel.ForEachAsync(items, opts, async (hit, token) =>
        {
            string? hash = await Task.Run(() => HashFile(hit.Path, maxBytes), token).ConfigureAwait(false);
            if (hash != null) results.Add((hash, hit));
            int d = Interlocked.Increment(ref done);
            if ((d & 7) == 0 || d == total) progress?.Report(new DuplicateProgress(stage, d, total));
        });
        return results;
    }

    private static string? HashFile(string path, int maxBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[1 << 16];
            long remaining = maxBytes > 0 ? maxBytes : long.MaxValue;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int read = fs.Read(buffer, 0, toRead);
                if (read <= 0) break;
                sha.AppendData(buffer, 0, read);
                remaining -= read;
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch { return null; }
    }

    private static string[] ExcludedRoots()
    {
        var list = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        };
        foreach (var d in Env.Drives())
        {
            var r = d.RootDirectory.FullName;
            list.Add(Path.Combine(r, "$Recycle.Bin"));
            list.Add(Path.Combine(r, "System Volume Information"));
            list.Add(Path.Combine(r, "Recovery"));
        }
        return list.Where(s => !string.IsNullOrEmpty(s))
                   .Select(s => s.TrimEnd('\\') + "\\")
                   .ToArray();
    }

    private static bool IsExcluded(string dir, string[] excluded)
    {
        string full = dir.TrimEnd('\\') + "\\";
        foreach (var ex in excluded)
            if (full.StartsWith(ex, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
