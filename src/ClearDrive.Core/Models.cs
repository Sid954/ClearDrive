using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

namespace ClearDrive.Core;

public enum Tier { Safe = 1, Deep = 2, Extreme = 3, ExplainOnly = 4 }

public sealed class Rule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public int Tier { get; set; }
    public List<string> Paths { get; set; } = new();
    public string What { get; set; } = "";
    public string Why { get; set; } = "";
    public string After { get; set; } = "";
    public string Action { get; set; } = "contents"; // contents|folder|recyclebin|command|settings|explain
    public bool RequiresAdmin { get; set; }
    public int MinAgeDays { get; set; }
    public string Command { get; set; } = "";
    public string Risk { get; set; } = "Low";

    public Tier TierEnum => (Tier)Tier;

    /// <summary>Only tier 1-3 rules with a file action can ever be deleted. Tier 4 has no delete path.</summary>
    public bool Deletable => Tier < 4 && Action is "contents" or "folder" or "recyclebin";

    /// <summary>Rules that offer a guided Windows action (DISM, powercfg, Defender settings...).</summary>
    public bool HasGuidedAction => Action is "command" or "settings";

    public string TierName => Tier switch
    {
        1 => "Safe",
        2 => "Deep",
        3 => "Extreme",
        _ => "Explain-only",
    };
}

/// <summary>One concrete path (folder or file) a rule matched, with its own measured size.</summary>
public sealed class MatchedPath
{
    public string Path { get; set; } = "";
    public long AllocatedBytes { get; set; }
    public long FileCount { get; set; }

    /// <summary>False when the user unticked this folder; only included paths are cleaned and totalled.</summary>
    public bool Included { get; set; } = true;

    public string SizeText => Format.Bytes(AllocatedBytes);
}

public sealed class ScanResult
{
    public required Rule Rule { get; init; }

    /// <summary>Concrete paths matched by the rule, largest first (ties broken by path), so UI is deterministic.</summary>
    public List<MatchedPath> Matched { get; } = new();

    public long AllocatedBytes { get; set; }
    public long LogicalBytes { get; set; }
    public long FileCount { get; set; }
    public long CloudOnlyBytes { get; set; }
    public long DurationMs { get; set; }
    public bool Selected { get; set; }

    /// <summary>Bytes that will actually be acted on: the sum of included matched paths (all bytes when there are none, e.g. Recycle Bin).</summary>
    public long IncludedBytes => Matched.Count == 0 ? AllocatedBytes : Matched.Where(p => p.Included).Sum(p => p.AllocatedBytes);
    public long IncludedFiles => Matched.Count == 0 ? FileCount : Matched.Where(p => p.Included).Sum(p => p.FileCount);
    public int IncludedPathCount => Matched.Count(p => p.Included);
    public bool HasExcludedPaths => Matched.Any(p => !p.Included);

    public void IncludeAll()
    {
        foreach (var p in Matched) p.Included = true;
    }

    /// <summary>The path the Explorer button should open: largest included folder, else largest matched one.</summary>
    public MatchedPath? PrimaryPath =>
        Matched.Where(p => p.Included).OrderByDescending(p => p.AllocatedBytes).ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
        ?? Matched.OrderByDescending(p => p.AllocatedBytes).ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    public string SizeText => Format.Bytes(AllocatedBytes);
    public string TierText => Rule.TierName;
    public bool HasSize => AllocatedBytes > 0;
}

public sealed record CleanOutcome(string RuleId, string Name, long FreedBytes, int Deleted, int Skipped, string? Error)
{
    public TimeSpan Duration { get; init; }
}

public sealed class CleanReport
{
    public DateTimeOffset Started { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset Finished { get; set; }
    public long FreeBefore { get; set; }
    public long FreeAfter { get; set; }
    public bool DryRun { get; set; }
    public bool UsedRecycleBin { get; set; }
    public List<CleanOutcome> Outcomes { get; set; } = new();
    public long FreedVerified => Math.Max(0, FreeAfter - FreeBefore);
    public long FreedByRules => Outcomes.Sum(o => o.FreedBytes);
    public int DeletedCount => Outcomes.Sum(o => o.Deleted);
    public int SkippedCount => Outcomes.Sum(o => o.Skipped);
}

public static class Format
{
    public static string Bytes(long b)
    {
        if (b < 0) b = 0;
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.##} {u[i]}";
    }

    public static string BytesShort(long b)
    {
        if (b < 0) b = 0;
        if (b < 1024) return $"{b} B";
        string[] u = { "", "K", "M", "G", "T" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return v >= 100 ? $"{v:0} {u[i]}B" : $"{v:0.#} {u[i]}B";
    }

    public static string Count(long n) => n.ToString("N0");

    public static string When(DateTime t)
    {
        var local = t.ToLocalTime();
        var span = DateTime.Now - local;
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} min ago";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} h ago";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} d ago";
        return local.ToString("d MMM yyyy");
    }
}
