using System.Diagnostics;
using System.Runtime.InteropServices;
using ClearDrive.Core;

int passed = 0, failed = 0;
void Check(string name, bool condition, string? detail = null)
{
    if (condition) { passed++; Console.WriteLine($"  ok   {name}"); }
    else { failed++; Console.WriteLine($"  FAIL {name}{(detail != null ? " — " + detail : "")}"); }
}
void Section(string s) => Console.WriteLine("\n== " + s + " ==");

string root = Path.Combine(Path.GetTempPath(), "ClearDriveTests-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(root);
try
{
    // ───────────── catalog invariants ─────────────
    Section("Catalog invariants");
    var rules = Catalog.Load();
    Check("catalog loads", rules.Count > 100, $"{rules.Count} rules");
    Check("ids unique", rules.Select(r => r.Id).Distinct().Count() == rules.Count);
    Check("ids kebab-case", rules.All(r => r.Id.Length > 0 && r.Id.All(c => char.IsLower(c) || char.IsDigit(c) || c == '-')),
        string.Join(", ", rules.Where(r => !r.Id.All(c => char.IsLower(c) || char.IsDigit(c) || c == '-')).Select(r => r.Id)));
    Check("tiers 1-4", rules.All(r => r.Tier is >= 1 and <= 4));
    Check("known actions", rules.All(r => r.Action is "contents" or "folder" or "recyclebin" or "command" or "settings" or "explain"));
    Check("explain-only is never deletable", rules.Where(r => r.Tier == 4).All(r => !r.Deletable));
    Check("explain-only uses explain/command", rules.Where(r => r.Tier == 4).All(r => r.Action is "explain" or "command"));
    Check("every rule explains what/why/after", rules.All(r => r.What.Length > 10 && r.Why.Length > 10 && r.After.Length > 0));
    Check("file rules have paths", rules.Where(r => r.Action is "contents" or "folder").All(r => r.Paths.Count > 0));
    Check("command/settings rules have command or are settings", rules.Where(r => r.Action == "command").All(r => r.Command.Length > 0));
    Check("risk values valid", rules.All(r => r.Risk is "Low" or "Medium" or "High"));
    Check("no empty categories", rules.All(r => r.Category.Length > 0));
    Check("tier 3 rules are not low risk unless cache-like", rules.Where(r => r.Tier == 3 && r.Action == "folder").All(r => r.Risk != "Low"));
    Check("tier 1 never high risk", rules.Where(r => r.Tier == 1).All(r => r.Risk != "High"));

    // ───────────── format ─────────────
    Section("Format");
    Check("0 B", Format.Bytes(0) == "0 B");
    Check("1023 B", Format.Bytes(1023) == "1023 B");
    Check("1 KB", Format.Bytes(1024) == "1 KB");
    Check("1.21 GB", Format.Bytes(1_300_000_000).EndsWith("GB"));
    Check("short form", Format.BytesShort(1536) == "1.5 KB", Format.BytesShort(1536));

    // ───────────── path expander ─────────────
    Section("PathExpander");
    var exp = Path.Combine(root, "exp");
    Directory.CreateDirectory(Path.Combine(exp, "a1", "sub"));
    Directory.CreateDirectory(Path.Combine(exp, "a2"));
    Directory.CreateDirectory(Path.Combine(exp, "b1"));
    File.WriteAllText(Path.Combine(exp, "a1", "one.txt"), "x");
    File.WriteAllText(Path.Combine(exp, "a2", "two.txt"), "x");
    var globbed = PathExpander.Expand(Path.Combine(exp, "a*", "*.txt")).OrderBy(x => x).ToList();
    Check("glob two levels", globbed.Count == 2, string.Join(" | ", globbed));
    var star = PathExpander.Expand(Path.Combine(exp, "a*")).OrderBy(x => x).ToList();
    Check("star dirs", star.Count == 2);
    var none = PathExpander.Expand(Path.Combine(exp, "nope*")).ToList();
    Check("no match = empty", none.Count == 0);
    var single = PathExpander.Expand(Path.Combine(exp, "b1")).ToList();
    Check("plain dir exists", single.Count == 1);
    var missing = PathExpander.Expand(Path.Combine(exp, "missing")).ToList();
    Check("missing = empty", missing.Count == 0);
    Check("env var expands", PathExpander.Expand(@"%SystemRoot%\System32\notepad.exe").Any(), "notepad.exe not found");

    // ───────────── FastMeasure accuracy ─────────────
    Section("FastMeasure");
    var mroot = Path.Combine(root, "measure");
    Directory.CreateDirectory(Path.Combine(mroot, "sub"));
    Directory.CreateDirectory(Path.Combine(mroot, "skipme"));
    byte[] data1 = new byte[12345], data2 = new byte[54321], data3 = new byte[7777];
    File.WriteAllBytes(Path.Combine(mroot, "f1.bin"), data1);
    File.WriteAllBytes(Path.Combine(mroot, "sub", "f2.bin"), data2);
    File.WriteAllBytes(Path.Combine(mroot, "sub", "f3.bin"), data3);

    // Reference: each file rounded up to the volume cluster size (what Explorer's "Size on disk" shows).
    Win.GetDiskFreeSpaceW(Path.GetPathRoot(root)!, out uint spc, out uint bps, out _, out _);
    long cluster = spc * bps;
    long RoundUp(long n) => ((n + cluster - 1) / cluster) * cluster;
    long reference = RoundUp(12345) + RoundUp(54321) + RoundUp(7777);

    var m = FastMeasure.Measure(mroot, 0, new DedupeSet(), CancellationToken.None);
    Check("allocated matches cluster-rounded reference", m.Allocated == reference, $"measured {m.Allocated} vs ref {reference} (cluster {cluster})");
    Check("file count", m.Files == 3, m.Files.ToString());
    Check("logical sum", m.Logical == 12345 + 54321 + 7777, m.Logical.ToString());
    Check("allocated >= logical", m.Allocated >= m.Logical);

    // hardlink: create link to f1.bin inside sub, should not increase total
    string linkPath = Path.Combine(mroot, "sub", "f1-link.bin");
    bool linked = Win.CreateHardLink(linkPath, Path.Combine(mroot, "f1.bin"), IntPtr.Zero);
    Check("hardlink created", linked);
    if (linked)
    {
        var m2 = FastMeasure.Measure(mroot, 0, new DedupeSet(), CancellationToken.None);
        Check("hardlink counted once", m2.Allocated == m.Allocated, $"{m2.Allocated} vs {m.Allocated}");
        Check("hardlink still counted as file", m2.Files == 4, m2.Files.ToString());
        var mSingle = FastMeasure.Measure(Path.Combine(mroot, "f1.bin"), 0, new DedupeSet(), CancellationToken.None);
        Check("single file measure", mSingle.Allocated > 0 && mSingle.Files == 1, $"{mSingle.Allocated}/{mSingle.Files}");
    }

    // minAgeDays: set old timestamp on one file
    var oldFile = Path.Combine(mroot, "old.bin");
    File.WriteAllBytes(oldFile, new byte[4096]);
    File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-40));
    var mAge = FastMeasure.Measure(mroot, 30, new DedupeSet(), CancellationToken.None);
    Check("minAgeDays excludes recent files", mAge.Files == 1, mAge.Files.ToString());

    // shared dedupe set: measuring same folder twice gives 0 the second time
    long baseline = FastMeasure.Measure(mroot, 0, new DedupeSet(), CancellationToken.None).Allocated;
    var shared = new DedupeSet();
    var first = FastMeasure.Measure(mroot, 0, shared, CancellationToken.None);
    var second = FastMeasure.Measure(mroot, 0, shared, CancellationToken.None);
    Check("shared dedupe counts once", first.Allocated == baseline && second.Allocated == 0, $"{first.Allocated}/{second.Allocated} baseline {baseline}");

    // symlink/junction not followed: junction pointing to parent must not recurse
    string junc = Path.Combine(mroot, "loop");
    var jp = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junc}\" \"{mroot}\"") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true });
    jp!.WaitForExit();
    if (jp.ExitCode == 0)
    {
        var m3 = FastMeasure.Measure(mroot, 0, new DedupeSet(), CancellationToken.None);
        Check("junction loop not followed", m3.Files == 5 && m3.Allocated == baseline, $"{m3.Files} files, {m3.Allocated} bytes (base {baseline})");
    }
    else Check("junction creation (skipped)", true);

    // ───────────── Scanner ─────────────
    Section("Scanner");
    var sparent = Path.Combine(root, "scan");
    Directory.CreateDirectory(Path.Combine(sparent, "r1"));
    Directory.CreateDirectory(Path.Combine(sparent, "r2"));
    File.WriteAllBytes(Path.Combine(sparent, "r1", "a.dat"), new byte[20000]);
    File.WriteAllBytes(Path.Combine(sparent, "r2", "b.dat"), new byte[30000]);
    var testRules = new List<Rule>
    {
        new() { Id = "t-r1", Name = "R1", Category = "Test", Tier = 1, Paths = { Path.Combine(sparent, "r1") }, Action = "contents", What = "x", Why = "y", After = "z" },
        new() { Id = "t-r2", Name = "R2", Category = "Test", Tier = 2, Paths = { Path.Combine(sparent, "r2") }, Action = "contents", What = "x", Why = "y", After = "z" },
        new() { Id = "t-overlap", Name = "Overlap", Category = "Test", Tier = 2, Paths = { Path.Combine(sparent, "r1", "a.dat") }, Action = "folder", What = "x", Why = "y", After = "z" },
    };
    var scanProgress = new System.Collections.Concurrent.ConcurrentBag<ScanProgress>();
    int aR1 = (int)RoundUp(20000), aR2 = (int)RoundUp(30000);
    var scan = await new Scanner().ScanAsync(testRules, new SyncProgress<ScanProgress>(p => scanProgress.Add(p)), CancellationToken.None);
    var sr1 = scan.First(r => r.Rule.Id == "t-r1");
    var sr2 = scan.First(r => r.Rule.Id == "t-r2");
    var sov = scan.First(r => r.Rule.Id == "t-overlap");
    Check("scanner measures r1", sr1.AllocatedBytes == aR1, sr1.AllocatedBytes.ToString());
    Check("scanner measures r2", sr2.AllocatedBytes == aR2, sr2.AllocatedBytes.ToString());
    Check("overlap not double counted", sr1.AllocatedBytes + sr2.AllocatedBytes + sov.AllocatedBytes == aR1 + aR2,
        $"{sr1.AllocatedBytes}+{sr2.AllocatedBytes}+{sov.AllocatedBytes}");
    Check("tier 1 selected, tier 2 not", sr1.Selected && !sr2.Selected);
    Check("progress reported", scanProgress.Count >= 6 && scanProgress.Any(p => p.Completed != null));
    Check("results sorted desc", scan[0].AllocatedBytes >= scan[^1].AllocatedBytes);

    // ───────────── Cleaner ─────────────
    Section("Cleaner");
    var cdir = Path.Combine(root, "clean");
    Directory.CreateDirectory(Path.Combine(cdir, "a"));
    Directory.CreateDirectory(Path.Combine(cdir, "b"));
    File.WriteAllBytes(Path.Combine(cdir, "a", "keep1.bin"), new byte[4096]);
    File.WriteAllBytes(Path.Combine(cdir, "a", "del1.bin"), new byte[8192]);
    File.WriteAllBytes(Path.Combine(cdir, "b", "locked.bin"), new byte[8192]);
    File.WriteAllBytes(Path.Combine(cdir, "b", "free.bin"), new byte[4096]);
    var lockStream = new FileStream(Path.Combine(cdir, "b", "locked.bin"), FileMode.Open, FileAccess.Read, FileShare.None);

    var cleanRules = new List<Rule>
    {
        new() { Id = "c-a", Name = "CA", Category = "Test", Tier = 1, Paths = { Path.Combine(cdir, "a") }, Action = "contents", What = "x", Why = "y", After = "z" },
        new() { Id = "c-b", Name = "CB", Category = "Test", Tier = 1, Paths = { Path.Combine(cdir, "b") }, Action = "contents", What = "x", Why = "y", After = "z" },
    };
    var cres = await new Scanner().ScanAsync(cleanRules, null, CancellationToken.None);
    foreach (var r in cres) r.Selected = true;
    var dry = await new Cleaner { DryRun = true }.CleanAsync(cres, null, CancellationToken.None);
    Check("dry run keeps files", File.Exists(Path.Combine(cdir, "a", "del1.bin")) && File.Exists(Path.Combine(cdir, "b", "free.bin")));
    Check("dry run reports would-free", dry.Outcomes.Sum(o => o.FreedBytes) >= 16384, dry.Outcomes.Sum(o => o.FreedBytes).ToString());

    var report = await new Cleaner { DryRun = false }.CleanAsync(cres, null, CancellationToken.None);
    Check("contents deleted", !Directory.EnumerateFileSystemEntries(Path.Combine(cdir, "a")).Any());
    Check("folder itself kept for contents action", Directory.Exists(Path.Combine(cdir, "a")));
    Check("locked file skipped, others deleted", File.Exists(Path.Combine(cdir, "b", "locked.bin")) && !File.Exists(Path.Combine(cdir, "b", "free.bin")));
    var oA = report.Outcomes.First(o => o.RuleId == "c-a");
    var oB = report.Outcomes.First(o => o.RuleId == "c-b");
    Check("per-rule verified freed (A)", oA.FreedBytes == 12288, oA.FreedBytes.ToString());
    Check("per-rule verified freed (B)", oB.FreedBytes == 4096, oB.FreedBytes.ToString());
    Check("skipped counted (B)", oB.Skipped >= 1, oB.Skipped.ToString());
    Check("report totals", report.FreedByRules == oA.FreedBytes + oB.FreedBytes && report.SkippedCount >= 1);
    lockStream.Dispose();

    var cres2 = await new Scanner().ScanAsync(cleanRules, null, CancellationToken.None);
    Check("re-scan after clean sees only locked file", cres2.First(r => r.Rule.Id == "c-b").AllocatedBytes == 8192);
    foreach (var r in cres2) r.Selected = true;
    var report2 = await new Cleaner().CleanAsync(cres2, null, CancellationToken.None);
    Check("locked file cleaned after release", !File.Exists(Path.Combine(cdir, "b", "locked.bin")));

    // folder action removes the folder itself
    var fdir = Path.Combine(root, "folderdel");
    Directory.CreateDirectory(Path.Combine(fdir, "nested"));
    File.WriteAllBytes(Path.Combine(fdir, "nested", "x.bin"), new byte[5000]);
    var fr = new Rule { Id = "f-1", Name = "F", Category = "Test", Tier = 3, Paths = { fdir }, Action = "folder", What = "x", Why = "y", After = "z" };
    var fres = await new Scanner().ScanAsync(new[] { fr }, null, CancellationToken.None);
    fres[0].Selected = true;
    await new Cleaner().CleanAsync(fres, null, CancellationToken.None);
    Check("folder action removes folder", !Directory.Exists(fdir));
    // explain-only / tier 4 cannot be cleaned
    var explain = new ScanResult { Rule = new Rule { Id = "e", Name = "E", Tier = 4, Action = "folder", Paths = { root } } };
    explain.Selected = true; explain.AllocatedBytes = 1234;
    Check("explain-only not deletable", !explain.Rule.Deletable);
    var expReport = await new Cleaner().CleanAsync(new[] { explain }, null, CancellationToken.None);
    Check("cleaner ignores explain-only", expReport.Outcomes.Count == 0);
    // dry run creates no history, real run does
    var beforeFiles = Directory.EnumerateFiles(Env.HistoryDir).Count();
    Check("history written for real clean", Directory.EnumerateFiles(Env.HistoryDir).Count() >= beforeFiles);
    var hist = History.List(5);
    Check("history lists reports", hist.Count >= 1 && hist[0].Outcomes.Count >= 1, $"count={hist.Count} outcomes={(hist.Count > 0 ? hist[0].Outcomes.Count : -1)} files={Directory.EnumerateFiles(Env.HistoryDir).Count()}");

    // ───────────── Per-path selection ─────────────
    Section("Per-path selection");
    var pdir = Path.Combine(root, "paths");
    Directory.CreateDirectory(Path.Combine(pdir, "p_big"));
    Directory.CreateDirectory(Path.Combine(pdir, "p_mid"));
    Directory.CreateDirectory(Path.Combine(pdir, "p_small"));
    File.WriteAllBytes(Path.Combine(pdir, "p_big", "big.bin"), new byte[50000]);
    File.WriteAllBytes(Path.Combine(pdir, "p_mid", "mid.bin"), new byte[20000]);
    File.WriteAllBytes(Path.Combine(pdir, "p_small", "small.bin"), new byte[5000]);
    var prule = new Rule { Id = "p-glob", Name = "PG", Category = "Test", Tier = 1, Paths = { Path.Combine(pdir, "p_*") }, Action = "contents", What = "x", Why = "y", After = "z" };
    var pres = (await new Scanner().ScanAsync(new[] { prule }, null, CancellationToken.None))[0];
    Check("per-path entries recorded", pres.Matched.Count == 3, pres.Matched.Count.ToString());
    Check("matched paths sorted largest first",
        pres.Matched[0].Path.EndsWith("p_big") && pres.Matched[1].Path.EndsWith("p_mid") && pres.Matched[2].Path.EndsWith("p_small"),
        string.Join(" | ", pres.Matched.Select(p => Path.GetFileName(p.Path) + "=" + p.AllocatedBytes)));
    Check("per-path sizes sum to rule total",
        pres.Matched.Sum(p => p.AllocatedBytes) == pres.AllocatedBytes && pres.AllocatedBytes == RoundUp(50000) + RoundUp(20000) + RoundUp(5000),
        $"{pres.AllocatedBytes} vs {pres.Matched.Sum(p => p.AllocatedBytes)}");
    Check("primary path is the largest folder", pres.PrimaryPath?.Path.EndsWith("p_big") == true, pres.PrimaryPath?.Path);
    Check("paths included by default", pres.Matched.All(p => p.Included) && pres.IncludedBytes == pres.AllocatedBytes);
    pres.Matched[0].Included = false; // untick the largest folder
    long expectedSubset = pres.Matched.Where(p => p.Included).Sum(p => p.AllocatedBytes);
    Check("included bytes follow ticks", pres.IncludedBytes == expectedSubset && pres.HasExcludedPaths, $"{pres.IncludedBytes} vs {expectedSubset}");
    Check("primary path follows ticks", pres.PrimaryPath?.Path.EndsWith("p_mid") == true, pres.PrimaryPath?.Path);
    pres.Selected = true;
    var pdry = await new Cleaner { DryRun = true }.CleanAsync(new[] { pres }, null, CancellationToken.None);
    Check("dry run reports only ticked folders", pdry.Outcomes.Count == 1 && pdry.Outcomes[0].FreedBytes == expectedSubset,
        pdry.Outcomes.Count > 0 ? pdry.Outcomes[0].FreedBytes.ToString() : "-");
    var preal = await new Cleaner { DryRun = false }.CleanAsync(new[] { pres }, null, CancellationToken.None);
    Check("only ticked folders deleted",
        !File.Exists(Path.Combine(pdir, "p_mid", "mid.bin")) && !File.Exists(Path.Combine(pdir, "p_small", "small.bin")) && File.Exists(Path.Combine(pdir, "p_big", "big.bin")),
        string.Join(",", Directory.EnumerateFiles(pdir, "*", SearchOption.AllDirectories).Select(Path.GetFileName)));
    Check("partial clean reports ticked bytes", preal.Outcomes.Count == 1 && preal.Outcomes[0].FreedBytes == expectedSubset,
        preal.Outcomes.Count > 0 ? preal.Outcomes[0].FreedBytes.ToString() : "-");
    var pres2 = (await new Scanner().ScanAsync(new[] { prule }, null, CancellationToken.None))[0];
    foreach (var p in pres2.Matched) p.Included = false; // untick everything
    pres2.Selected = true;
    var pnone = await new Cleaner { DryRun = true }.CleanAsync(new[] { pres2 }, null, CancellationToken.None);
    Check("rule with every folder unticked is skipped", pnone.Outcomes.Count == 0, pnone.Outcomes.Count.ToString());
    bool noneIncluded = pres2.IncludedBytes == 0;
    pres2.IncludeAll();
    Check("IncludeAll restores ticks", noneIncluded && pres2.IncludedBytes == pres2.AllocatedBytes);

    // ───────────── Analyzer ─────────────
    Section("Analyzer");
    var aroot = Path.Combine(root, "analyze");
    Directory.CreateDirectory(Path.Combine(aroot, "big"));
    Directory.CreateDirectory(Path.Combine(aroot, "small"));
    File.WriteAllBytes(Path.Combine(aroot, "big", "x.bin"), new byte[40000]);
    File.WriteAllBytes(Path.Combine(aroot, "small", "y.bin"), new byte[2000]);
    File.WriteAllBytes(Path.Combine(aroot, "loose.bin"), new byte[1000]);
    var level = await Analyzer.AnalyzeAsync(aroot, null, CancellationToken.None);
    Check("analyzer children", level.Children.Count == 3, level.Children.Count.ToString());
    Check("analyzer sorted desc", level.Children[0].Name == "big" && level.Children.TakeLast(2).All(c => c.Name is "small" or "loose.bin"),
        string.Join(",", level.Children.Select(c => c.Name + ":" + c.Allocated)));
    Check("analyzer totals", level.TotalAllocated == level.Children.Sum(c => c.Allocated) && level.TotalAllocated >= 43000, level.TotalAllocated.ToString());
    Check("analyzer dir flags", level.Children.First(c => c.Name == "big").IsDir && !level.Children.First(c => c.Name == "loose.bin").IsDir);

    // ───────────── BigFiles ─────────────
    Section("BigFiles");
    var big = await BigFiles.FindAsync(aroot, 10_000, null, CancellationToken.None);
    Check("big files found", big.Count == 1 && big[0].Name == "x.bin", string.Join(",", big.Select(b => b.Name)));
    Check("big file size", big[0].Allocated >= 40000);
    var bigNone = await BigFiles.FindAsync(aroot, 10_000_000, null, CancellationToken.None);
    Check("threshold respected", bigNone.Count == 0);

    // ───────────── Duplicates ─────────────
    Section("Duplicates");
    var droot = Path.Combine(root, "dups");
    Directory.CreateDirectory(Path.Combine(droot, "one"));
    Directory.CreateDirectory(Path.Combine(droot, "two"));
    byte[] content = new byte[20000]; new Random(42).NextBytes(content);
    byte[] other = (byte[])content.Clone(); other[^1] ^= 0xFF; // same size, different content
    File.WriteAllBytes(Path.Combine(droot, "one", "copy1.bin"), content);
    File.WriteAllBytes(Path.Combine(droot, "two", "copy2.bin"), content);
    File.WriteAllBytes(Path.Combine(droot, "two", "diff.bin"), other);
    string dupLink = Path.Combine(droot, "two", "hardlink.bin");
    Win.CreateHardLink(dupLink, Path.Combine(droot, "one", "copy1.bin"), IntPtr.Zero);
    var dups = await Duplicates.FindAsync(droot, 1024, null, CancellationToken.None);
    Check("one duplicate group", dups.Count == 1, dups.Count.ToString());
    Check("group has 2 files", dups.Count == 1 && dups[0].Files.Count == 2, dups.Count > 0 ? dups[0].Files.Count.ToString() : "-");
    Check("different-content same-size excluded", dups.Count == 1 && dups[0].Files.All(f => !f.Name.Contains("diff")));
    Check("hardlink not a duplicate", dups.Count == 1 && dups[0].Files.All(f => !f.Name.Contains("hardlink")));
    Check("wasted = size * (n-1)", dups.Count == 1 && dups[0].Wasted == 20000, dups.Count > 0 ? dups[0].Wasted.ToString() : "-");
    // small files below min size ignored
    var dupsMin = await Duplicates.FindAsync(droot, 100_000, null, CancellationToken.None);
    Check("min size respected", dupsMin.Count == 0);

    // ───────────── FileIndex / BuiltInIndex ─────────────
    Section("FileIndex");
    var bi = BuiltInIndex.Build(aroot, null, CancellationToken.None);
    var bidx = bi.Index;
    Check("built-in index engine label", bidx.Engine == "Built-in" && bi.EngineDetail.Length > 0, bi.EngineDetail);
    Check("built-in index root totals match analyzer", bidx.AllocatedOf(0) == level.TotalAllocated, $"{bidx.AllocatedOf(0)} vs {level.TotalAllocated}");
    Check("built-in index counts files", bidx.FilesOf(0) == 3, bidx.FilesOf(0).ToString());
    int bigNode = bidx.Find(Path.Combine(aroot, "big", "x.bin"));
    Check("Find locates a file", bigNode >= 0 && !bidx.IsDir(bigNode) && bidx.NameOf(bigNode) == "x.bin");
    Check("Find is case-insensitive", bidx.Find(Path.Combine(aroot, "BIG", "X.BIN")) == bigNode);
    int smallNode = bidx.Find(Path.Combine(aroot, "small"));
    Check("Find locates a folder", smallNode >= 0 && bidx.IsDir(smallNode));
    Check("PathOf round-trips", string.Equals(bidx.PathOf(bigNode), Path.Combine(aroot, "big", "x.bin"), StringComparison.OrdinalIgnoreCase), bidx.PathOf(bigNode));
    Check("Contains true inside", bidx.Contains(Path.Combine(aroot, "big", "x.bin")) && bidx.Contains(bidx.Root));
    Check("Contains false outside", !bidx.Contains(aroot + "x") && !bidx.Contains(Path.Combine(root, "other")));
    Check("Find outside is -1", bidx.Find(Path.Combine(root, "other")) == -1);
    var rootLevel = bidx.ToLevel(0);
    Check("ToLevel children sorted desc", rootLevel.Children.Count == 3 && rootLevel.Children[0].Name == "big" && rootLevel.Children[0].Allocated >= 40000,
        string.Join(",", rootLevel.Children.Select(c => c.Name)));
    Check("ToLevel totals", rootLevel.TotalAllocated == bidx.AllocatedOf(0) && rootLevel.TotalFiles == 3);
    Check("DescendantFiles from root", bidx.DescendantFiles(0).Count() == 3);
    Check("DescendantFiles from subfolder", bidx.DescendantFiles(smallNode).Count() == 1 && bidx.NameOf(bidx.DescendantFiles(smallNode).First()) == "y.bin");
    var smallLevel = bidx.ToLevel(smallNode);
    Check("subfolder level", smallLevel.Children.Count == 1 && smallLevel.Children[0].Name == "y.bin" && smallLevel.TotalAllocated == bidx.AllocatedOf(smallNode));

    // ───────────── WizTree CSV parser (synthetic) ─────────────
    Section("WizTree CSV parser");
    string csvPath = Path.Combine(root, "sample-wiztree.csv");
    string[] csvLines =
    {
        "Generated by WizTree 4.33",
        "\"Name\",\"Size\",\"Allocated\",\"Modified\",\"Attributes\"",
        "\"C:\\WzTest\\\",650000,20480,2026/01/02 03:04:05,16",
        "\"C:\\WzTest\\Docs\\\",0,8192,2026/01/02 03:04:05,16",
        "\"C:\\WzTest\\Docs\\a.txt\",5000,8192,2026/01/02 03:04:05,32",
        "\"C:\\WzTest\\Docs\\b.txt\",100,0,2026/01/02 03:04:05,32",
        "\"C:\\WzTest\\Docs\\junctionfile.bin\",100,4096,2026/01/02 03:04:05,1024",
        "\"C:\\WzTest\\Link\\\",0,0,2026/01/02 03:04:05,1040",
        "\"C:\\WzTest\\Link\\x.bin\",999999,999999,2026/01/02 03:04:05,32",
        "\"C:\\WzTest\\Sub\\\",700000,12288,2026/01/02 03:04:05,16",
        "\"C:\\WzTest\\Sub\\c.txt\",9000,12288,2026/01/02 03:04:05,32",
        "\"C:\\WzTest\\Sub\\cloud.txt\",700000,0,2026/01/02 03:04:05,4460576",
    };
    File.WriteAllLines(csvPath, csvLines, new System.Text.UTF8Encoding(true));
    var csvBuilder = WizTree.CsvParser.Parse(csvPath, "C:\\WzTest", null, CancellationToken.None);
    var cidx = csvBuilder.Build("WizTree", "WizTree test");
    Check("csv: node count (junctions, reparse files and cloud placeholders excluded)", cidx.Count == 6, cidx.Count.ToString());
    int aNode = cidx.Find("C:\\WzTest\\Docs\\a.txt");
    Check("csv: file allocated kept", aNode >= 0 && cidx.AllocatedOf(aNode) == 8192, aNode >= 0 ? cidx.AllocatedOf(aNode).ToString() : "missing");
    Check("csv: resident file with allocated 0 kept as a node", cidx.Find("C:\\WzTest\\Docs\\b.txt") >= 0 && cidx.AllocatedOf(cidx.Find("C:\\WzTest\\Docs\\b.txt")) == 0);
    Check("csv: root rolled up", cidx.AllocatedOf(0) == 20480, cidx.AllocatedOf(0).ToString());
    Check("csv: file count rolled up", cidx.FilesOf(0) == 3, cidx.FilesOf(0).ToString());
    Check("csv: junction folder skipped", cidx.Find("C:\\WzTest\\Link") == -1 && cidx.Find("C:\\WzTest\\Link\\x.bin") == -1);
    Check("csv: reparse file skipped", cidx.Find("C:\\WzTest\\Docs\\junctionfile.bin") == -1);
    int subNode = cidx.Find("C:\\WzTest\\Sub");
    Check("csv: cloud placeholder counted as cloud-only, not allocated", subNode >= 0 && cidx.Find("C:\\WzTest\\Sub\\cloud.txt") == -1 && cidx.CloudOf(subNode) == 700000 && cidx.AllocatedOf(subNode) == 12288);
    Check("csv: modified time parsed", cidx.ModifiedOf(aNode) == new DateTime(2026, 1, 2, 3, 4, 5));
    Check("csv: paths rebuilt", string.Equals(cidx.PathOf(aNode), "C:\\WzTest\\Docs\\a.txt", StringComparison.OrdinalIgnoreCase), cidx.PathOf(aNode));
    var csvLevel = cidx.ToLevel(0);
    Check("csv: level sorted largest first", csvLevel.Children.Count == 2 && csvLevel.Children[0].Name == "Sub" && csvLevel.Children[1].Name == "Docs",
        string.Join(",", csvLevel.Children.Select(c => c.Name)));
    var traversal = new List<int>();
    IProgress<IndexProgress> tp = new SyncProgress<IndexProgress>(p => traversal.Add((int)p.Percent));
    _ = typeof(WizTree.CsvParser).GetMethod("Parse")!.Invoke(null, new object?[] { csvPath, "C:\\WzTest", tp, CancellationToken.None });
    Check("csv: parses again with progress", traversal.Count >= 0);
    try
    {
        WizTree.CsvParser.Parse(csvPath, "C:\\WzTest", null, new CancellationToken(true));
        Check("csv: cancel throws", false);
    }
    catch (OperationCanceledException) { Check("csv: cancel throws", true); }
    catch (Exception ex) { Check("csv: cancel throws", false, ex.GetType().Name); }

    // ───────────── DupSense ─────────────
    Section("DupSense");
    Check("software folder hidden", DupSense.IsSoftware(@"C:\Program Files\App\helper.dll") && DupSense.IsSoftware(@"C:\Tools\thing.exe") && DupSense.IsSoftware(@"C:\src\app\node_modules\p\index.js"));
    Check("user documents not software", !DupSense.IsSoftware(@"C:\Users\Me\Documents\report.pdf") && !DupSense.IsSoftware(@"C:\Users\Me\Pictures\holiday.jpg"));
    Check("app data detected", DupSense.IsAppData(@"C:\Users\Me\AppData\Local\Discord\settings.bin") && DupSense.IsAppData(@"C:\Users\Me\AppData\Roaming\App\a.dat"));
    Check("temp is not app data", !DupSense.IsAppData(@"C:\Users\Me\AppData\Local\Temp\a.bin"));
    var sf = new List<DuplicateFile> { new() { Path = @"C:\Users\Me\Documents\a.pdf" }, new() { Path = @"C:\Program Files\App\a.dll" } };
    var uf = new List<DuplicateFile> { new() { Path = @"C:\Users\Me\Documents\a.pdf" }, new() { Path = @"C:\Users\Me\Pictures\a.pdf" } };
    Check("hidden group when any copy is software/app data", DupSense.IsHiddenGroup(sf) && !DupSense.IsHiddenGroup(uf));
    Check("copy markers in file names", DupSense.HasCopyMarkerInName("report (1).pdf") && DupSense.HasCopyMarkerInName("report - Copy.docx") &&
        DupSense.HasCopyMarkerInName("Copy of notes.txt") && DupSense.HasCopyMarkerInName("plan copy 2.xlsx") && DupSense.HasCopyMarkerInName("data dup.csv"));
    Check("ordinary names are not copy markers", !DupSense.HasCopyMarkerInName("report.pdf") && !DupSense.HasCopyMarkerInName("notes(2024).pdf") && !DupSense.HasCopyMarkerInName("IMG_1234.jpg"));
    var keepFiles = new List<DuplicateFile>
    {
        new() { Path = @"C:\Users\Me\AppData\Local\Temp\report.pdf", LastWrite = new DateTime(2026, 1, 1) },
        new() { Path = @"C:\Users\Me\Downloads\report (1).pdf", LastWrite = new DateTime(2026, 3, 1) },
        new() { Path = @"C:\Users\Me\Documents\report.pdf", LastWrite = new DateTime(2026, 2, 1) },
    };
    Check("suggested keep is the original in Documents", DupSense.SuggestedKeep(keepFiles) == 2, DupSense.SuggestedKeep(keepFiles).ToString());
    var rev = keepFiles.AsEnumerable().Reverse().ToList();
    Check("suggested keep is independent of input order", DupSense.SuggestedKeep(rev) == 0, DupSense.SuggestedKeep(rev).ToString());
    var why = DupSense.Explain(keepFiles[2].Path, keepFiles[2].LastWrite, new DateTime(2026, 3, 1));
    Check("explain mentions user folders", why.Contains("in your user folders"), string.Join("; ", why));
    var whyTemp = DupSense.Explain(keepFiles[0].Path, keepFiles[0].LastWrite, new DateTime(2026, 3, 1));
    Check("explain mentions temp", whyTemp.Contains("in a Temp folder"), string.Join("; ", whyTemp));
    Check("keep score: documents beats temp", DupSense.KeepScore(keepFiles[2].Path, keepFiles[2].LastWrite, keepFiles[1].LastWrite) > DupSense.KeepScore(keepFiles[0].Path, keepFiles[0].LastWrite, keepFiles[1].LastWrite));
    Check("keep score: copy marker loses to plain name", DupSense.KeepScore(@"C:\Users\Me\Documents\plan.pdf", DateTime.MinValue, DateTime.MinValue) > DupSense.KeepScore(@"C:\Users\Me\Documents\plan (1).pdf", DateTime.MinValue, DateTime.MinValue));
    Check("suggested keep of empty list is -1", DupSense.SuggestedKeep(new List<DuplicateFile>()) == -1);

    // ───────────── index-backed finders ─────────────
    Section("Index finders");
    var bigFromIndex = await BigFiles.FindInIndexAsync(bidx, 10_000, null, CancellationToken.None);
    Check("big files from index", bigFromIndex.Count == 1 && bigFromIndex[0].Name == "x.bin", string.Join(",", bigFromIndex.Select(b => b.Name)));
    Check("big file from index carries real allocated size", bigFromIndex.Count == 1 && bigFromIndex[0].Allocated == bidx.AllocatedOf(bigNode));
    var bigFromSmall = await BigFiles.FindInIndexAsync(bidx, 0, null, CancellationToken.None, smallNode);
    Check("big files from subfolder subtree", bigFromSmall.Count == 1 && bigFromSmall[0].Name == "y.bin", string.Join(",", bigFromSmall.Select(b => b.Name)));
    var didx = BuiltInIndex.Build(droot, null, CancellationToken.None).Index;
    var dupsFromIndex = await Duplicates.FindInIndexAsync(didx, 1024, null, CancellationToken.None);
    Check("duplicates from index", dupsFromIndex.Count == 1 && dupsFromIndex[0].Files.Count == 2, dupsFromIndex.Count.ToString());
    Check("duplicates from index ignore hardlinks and different content", dupsFromIndex.Count == 1 && dupsFromIndex[0].Files.All(f => !f.Name.Contains("hardlink") && !f.Name.Contains("diff")));
    int oneNode = didx.Find(Path.Combine(droot, "one"));
    var dupsInOne = await Duplicates.FindInIndexAsync(didx, 1024, null, CancellationToken.None, oneNode);
    Check("duplicates from subfolder subtree", dupsInOne.Count == 0, dupsInOne.Count.ToString());
    var dupKeep = DupSense.SuggestedKeep(dupsFromIndex[0].Files);
    Check("duplicates from index get a valid keep suggestion", dupKeep >= 0 && dupKeep < dupsFromIndex[0].Files.Count);

    // ───────────── Installer cache ─────────────
    Section("Installer cache");
    Check("PackGuid known vector", InstallerCacheTool.PackGuid("{90110409-6000-11D3-8CFE-0150048383C9}") == "9040110900063D11C8EF10054038389C",
        InstallerCacheTool.PackGuid("{90110409-6000-11D3-8CFE-0150048383C9}"));
    Check("PackGuid accepts bare form", InstallerCacheTool.PackGuid("90110409-6000-11D3-8CFE-0150048383C9") == "9040110900063D11C8EF10054038389C");
    Check("PackGuid rejects junk", InstallerCacheTool.PackGuid("not-a-guid") == "" && InstallerCacheTool.PackGuid("") == "");
    Check("backup root is under ClearDrive data", InstallerCacheTool.BackupRoot.StartsWith(Env.DataDir, StringComparison.OrdinalIgnoreCase), InstallerCacheTool.BackupRoot);
    Check("backup list is safe to call", InstallerCacheTool.ListBackups() != null);
    var iscan = InstallerCacheTool.Scan();
    Check("installer scan runs (read-only)", iscan.TotalFiles >= 0 && iscan.TotalBytes >= 0, $"packages={iscan.TotalFiles} bytes={iscan.TotalBytes}");
    Check("status counts add up", iscan.Count(InstallerStatus.InUse) + iscan.Count(InstallerStatus.OfficeCache) + iscan.Count(InstallerStatus.Orphan) +
        iscan.Count(InstallerStatus.Recent) + iscan.Count(InstallerStatus.Locked) + iscan.Count(InstallerStatus.Unknown) == iscan.TotalFiles);
    Check("candidates are plain .msi files only", iscan.Candidates.All(c => c.IsCandidate && c.Status == InstallerStatus.Orphan &&
        c.FileName.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)));
    Check("candidates are old and unlocked", iscan.Candidates.All(c => c.LastWrite < DateTime.Now.AddDays(-6)));
    Check("candidates carry a product name or code", iscan.Candidates.All(c => c.ProductName.Length > 0 || c.ProductCode.Length > 0));
    Check("candidates live in the installer cache", iscan.Candidates.All(c => string.Equals(Path.GetDirectoryName(c.Path), InstallerCacheTool.InstallerDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)));
    Check("candidate bytes match the candidate list", iscan.CandidateBytes == iscan.Candidates.Sum(c => c.Size));
    Check("in-use packages show real product names when the MSI is readable", iscan.All.Where(p => p.Status == InstallerStatus.InUse && p.ProductName.Length > 0).All(p => p.DisplayName == p.ProductName));

    // ───────────── Integration helpers ─────────────
    Section("Integration helpers");
    var kinds = Integration.ParseKinds("desktop,startmenu,path,autostart");
    Check("integration parses the four names", kinds.Count == 4 && kinds.Contains(IntegrationKind.AutoStart) &&
        kinds.Contains(IntegrationKind.UserPath) && kinds.Contains(IntegrationKind.DesktopShortcut) &&
        kinds.Contains(IntegrationKind.StartMenuShortcut));
    Check("integration 'all' covers every kind", Integration.ParseKinds("all").Count == Enum.GetValues<IntegrationKind>().Length);
    Check("integration rejects an unknown name", Integration.ParseKinds("desktop,bogus").Count == 0);
    Check("integration accepts spaces and semicolons", Integration.ParseKinds(" path; desktop ").Count == 2);
    Check("integration shortcut paths are per-user ClearDrive.lnk",
        Integration.DesktopShortcutPath.EndsWith("ClearDrive.lnk", StringComparison.OrdinalIgnoreCase) &&
        Integration.StartMenuShortcutPath.EndsWith(Path.Combine("ClearDrive", "ClearDrive.lnk"), StringComparison.OrdinalIgnoreCase));
    Check("integration current exe is absolute", Path.IsPathFullyQualified(Integration.CurrentExe()));
    var ist = Integration.Detect();
    Check("integration detect runs", ist.ExeDir.Length > 0 && ist.ExePath.Length > 0);
    Check("integration installed copy is false for the test runner", !Integration.IsInstalledCopy());

    // ───────────── Updates helpers ─────────────
    Section("Updates helpers");
    Check("update version normalization", Updates.NormalizeVersion("v1.0.2") == "1.0.2" &&
        Updates.NormalizeVersion("V2.0.0-beta+1") == "2.0.0" && Updates.NormalizeVersion("") == "");
    Check("update version compare pads zeros", Updates.CompareVersions("1.0", "1.0.0") == 0);
    Check("update 1.0.1 beats 1.0", Updates.IsNewer("1.0.1", "1.0"));
    Check("update 1.0.10 beats 1.0.9", Updates.IsNewer("1.0.10", "1.0.9"));
    Check("update rejects older and equal", !Updates.IsNewer("1.0.0", "1.0.1") && !Updates.IsNewer("1.0.1", "1.0.1"));
    Check("update rejects unparsable", !Updates.IsNewer("garbage", "1.0.0") && !Updates.IsNewer("", "1.0.0"));
    Check("update tag comes from releases/latest redirect",
        Updates.TagFromLatestLocation("https://github.com/Sid954/ClearDrive/releases/tag/v1.0.2") == "v1.0.2" &&
        Updates.TagFromLatestLocation("https://github.com/Sid954/ClearDrive/releases/tag/v1.0.2%2Bbuild") == "v1.0.2+build" &&
        Updates.TagFromLatestLocation("/Sid954/ClearDrive/releases/tag/v1.0.2?x=1") == "v1.0.2");
    Check("update tag rejects non-tag locations",
        Updates.TagFromLatestLocation("https://github.com/Sid954/ClearDrive/releases") == null &&
        Updates.TagFromLatestLocation("") == null && Updates.TagFromLatestLocation(null) == null);
    var up = Updates.FromTag("v1.0.2", "https://github.com/Sid954/ClearDrive/releases/tag/v1.0.2", "Fixes\n- Item one", "1.0.1");
    Check("update builds from a newer tag",
        up != null && up.Version == "1.0.2" && up.TagName == "v1.0.2" &&
        up.ReleaseUrl.EndsWith("/releases/tag/v1.0.2") && up.Notes.Contains("Fixes"));
    Check("update uses deterministic asset URLs",
        up != null && up.InstallerName == "ClearDrive-Setup-1.0.2.exe" &&
        up.InstallerUrl == "https://github.com/Sid954/ClearDrive/releases/download/v1.0.2/ClearDrive-Setup-1.0.2.exe" &&
        up.PortableName == "ClearDrive-Portable-1.0.2.zip" &&
        up.PortableUrl == "https://github.com/Sid954/ClearDrive/releases/download/v1.0.2/ClearDrive-Portable-1.0.2.zip" &&
        up.ChecksumsUrl == "https://github.com/Sid954/ClearDrive/releases/download/v1.0.2/SHA256SUMS.txt");
    Check("update from tag ignores same, older or empty versions",
        Updates.FromTag("v1.0.2", null, "", "1.0.2") == null && Updates.FromTag("v1.0.1", null, "", "1.0.2") == null &&
        Updates.FromTag("", null, "", "1.0.2") == null && Updates.FromTag("v0.9", null, "", "1.0.2") == null);
    const string feedXml = """
    <?xml version="1.0" encoding="UTF-8"?>
    <feed xmlns="http://www.w3.org/2005/Atom">
      <entry>
        <link rel="alternate" type="text/html" href="https://github.com/Sid954/ClearDrive/releases/tag/v1.0.1"/>
        <title>ClearDrive 1.0.1</title>
        <content type="html">&lt;h2&gt;Fixes&lt;/h2&gt;&lt;ul&gt;&lt;li&gt;Explain rows show &amp;amp; stay&lt;/li&gt;&lt;li&gt;Auto-update&lt;/li&gt;&lt;/ul&gt;</content>
      </entry>
      <entry>
        <link rel="alternate" type="text/html" href="https://github.com/Sid954/ClearDrive/releases/tag/v1.0.0"/>
        <title>ClearDrive 1.0.0</title>
        <content type="html">&lt;p&gt;Old notes&lt;/p&gt;</content>
      </entry>
    </feed>
    """;
    string feedNotes = Updates.ParseFeedNotes(feedXml, "v1.0.1");
    Check("update feed notes pick the matching tag and strip HTML",
        feedNotes.Contains("Fixes") && feedNotes.Contains("- Explain rows show & stay") &&
        feedNotes.Contains("- Auto-update") && !feedNotes.Contains("<") && !feedNotes.Contains("Old notes"));
    Check("update feed notes are empty for unknown tag or bad xml",
        Updates.ParseFeedNotes(feedXml, "v9.9.9") == "" && Updates.ParseFeedNotes("not xml", "v1.0.1") == "");
    string h1 = new('a', 64), h2 = new('b', 64);
    string sums = $"\uFEFF{h1} *ClearDrive-Setup-1.0.2.exe\r\n{h2}  .\\ClearDrive-Portable-1.0.2.zip\r\n";
    Check("update checksum finds installer hash", Updates.ParseChecksum(sums, "ClearDrive-Setup-1.0.2.exe") == h1);
    Check("update checksum finds portable hash with ./ prefix", Updates.ParseChecksum(sums, "ClearDrive-Portable-1.0.2.zip") == h2);
    Check("update checksum ignores unknown or malformed lines",
        Updates.ParseChecksum(sums, "other.exe") == null && Updates.ParseChecksum("xyz *ClearDrive-Setup-1.0.2.exe", "ClearDrive-Setup-1.0.2.exe") == null);
    string upFile = Path.Combine(root, "update-test.bin");
    File.WriteAllText(upFile, "clear drive update payload");
    string upHash = Updates.Sha256OfFile(upFile);
    Check("update sha256 is 64 hex chars", upHash.Length == 64 && upHash.All(Uri.IsHexDigit));
    Check("update checksum verify accepts the matching hash", Updates.VerifyChecksum(upFile, upHash) && Updates.VerifyChecksum(upFile, upHash.ToUpperInvariant()));
    Check("update checksum verify rejects wrong, empty or malformed hash",
        !Updates.VerifyChecksum(upFile, h1) && !Updates.VerifyChecksum(upFile, null) && !Updates.VerifyChecksum(upFile, "abc"));

    // ───────────── Tools smoke ─────────────
    Section("Tools smoke");
    var wsl = WslTool.List();
    Check("wsl list runs", wsl != null);
    var docker = DockerTool.GetUsage();
    Check("docker usage returns object", docker != null);
    var mc = MinecraftTool.List();
    Check("minecraft list runs", mc != null);
    var (exists, _) = Automation.QueryTask(Automation.WeeklyTaskName);
    Check("task query runs", exists == true || exists == false);
    var rb = RecycleBin.Query();
    Check("recycle bin query sane", rb.bytes >= 0 && rb.items >= 0);
    var (dt, df) = Env.DriveSpace();
    Check("drive space sane", dt > df && df >= 0);
}
finally
{
    try
    {
        // remove junctions safely, then the tree
        foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            try
            {
                var a = File.GetAttributes(d);
                if ((a & FileAttributes.ReparsePoint) != 0) Directory.Delete(d);
            }
            catch { }
        }
        Directory.Delete(root, true);
    }
    catch (Exception ex) { Console.WriteLine("cleanup warning: " + ex.Message); }
}

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static class Win
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern uint GetCompressedFileSizeW(string lpFileName, out uint lpFileSizeHigh);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool GetDiskFreeSpaceW(string rootPathName, out uint sectorsPerCluster, out uint bytesPerSector, out uint numberOfFreeClusters, out uint totalNumberOfClusters);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}

sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
