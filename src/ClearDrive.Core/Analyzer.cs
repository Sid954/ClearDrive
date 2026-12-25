using System.Diagnostics;

namespace ClearDrive.Core;

public sealed class SpaceItem
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsDir { get; init; }
    public long Allocated { get; set; }
    public long Logical { get; set; }
    public long Files { get; set; }
    public long CloudOnly { get; set; }
}

public sealed class SpaceLevel
{
    public string Path { get; init; } = "";
    public List<SpaceItem> Children { get; } = new();
    public long TotalAllocated { get; set; }
    public long TotalFiles { get; set; }
    public TimeSpan Duration { get; set; }
}

/// <summary>Folder-size breakdown used by the Space map (treemap).</summary>
public static class Analyzer
{
    public static async Task<SpaceLevel> AnalyzeAsync(string dir, IProgress<SpaceItem>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        dir = dir.TrimEnd('\\');
        if (dir.Length == 2 && dir[1] == ':') dir += "\\";
        var level = new SpaceLevel { Path = dir };

        List<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions
            { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false }).ToList();
        }
        catch { return level; }

        var dedupe = new DedupeSet();
        var sync = new object();
        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 5),
            CancellationToken = ct,
        };

        await Parallel.ForEachAsync(entries, opts, (e, token) =>
        {
            var item = new SpaceItem { Name = Path.GetFileName(e), Path = e, IsDir = Directory.Exists(e) };
            if (item.IsDir)
            {
                try
                {
                    var attr = File.GetAttributes(e);
                    if ((attr & FileAttributes.ReparsePoint) != 0) return ValueTask.CompletedTask;
                    if (((uint)attr & Native.ATTR_CLOUD_MASK) != 0) return ValueTask.CompletedTask;
                }
                catch { return ValueTask.CompletedTask; }

                var m = FastMeasure.Measure(e, 0, dedupe, token);
                item.Allocated = m.Allocated; item.Logical = m.Logical; item.Files = m.Files; item.CloudOnly = m.CloudOnly;
            }
            else
            {
                if (!TreeWalker.Probe(e, out var hit)) return ValueTask.CompletedTask;
                item.Allocated = hit.Allocated; item.Logical = hit.Logical; item.Files = 1;
            }

            lock (sync)
            {
                level.Children.Add(item);
                level.TotalAllocated += item.Allocated;
                level.TotalFiles += item.Files;
            }
            progress?.Report(item);
            return ValueTask.CompletedTask;
        });

        level.Children.Sort((a, b) => b.Allocated.CompareTo(a.Allocated));
        sw.Stop();
        level.Duration = sw.Elapsed;
        return level;
    }
}
