using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ClearDrive.Core;

public enum InstallerStatus
{
    /// <summary>An installed or registered product, or a file Windows Installer points to.</summary>
    InUse,
    /// <summary>Microsoft Office Click-to-Run package cache: Office repairs itself from these.</summary>
    OfficeCache,
    /// <summary>No installed product, no reference in Windows Installer, older than 7 days, not open: a backup candidate.</summary>
    Orphan,
    /// <summary>Would be a candidate but changed in the last 7 days (an install may still be in progress).</summary>
    Recent,
    /// <summary>Currently open by Windows Installer.</summary>
    Locked,
    /// <summary>ClearDrive could not tell what it belongs to (patch, packed cache file, unreadable database): left alone.</summary>
    Unknown,
}

public sealed class InstallerPackage
{
    public string FileName { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime LastWrite { get; init; }
    public string ProductName { get; init; } = "";
    public string ProductCode { get; init; } = "";
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public InstallerStatus Status { get; init; }
    /// <summary>One plain sentence: why this file is kept, or why it is a candidate.</summary>
    public string Reason { get; init; } = "";

    public bool IsCandidate => Status == InstallerStatus.Orphan;
    /// <summary>The product's own name when the package has one, else the cached file name.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(ProductName) ? FileName : ProductName;
    public string SizeText => Format.Bytes(Size);
    public string ModifiedText => LastWrite.ToString("d MMM yyyy");

    public string StatusText => Status switch
    {
        InstallerStatus.InUse => "In use",
        InstallerStatus.OfficeCache => "Office cache",
        InstallerStatus.Orphan => "Unreferenced",
        InstallerStatus.Recent => "Recent",
        InstallerStatus.Locked => "Open now",
        _ => "Unknown",
    };

    public string SubTitle
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Version)) parts.Add("v" + Version);
            if (!string.IsNullOrWhiteSpace(Publisher)) parts.Add(Publisher);
            parts.Add(FileName);
            parts.Add(ModifiedText);
            return string.Join(" · ", parts);
        }
    }
}

public sealed class InstallerScan
{
    public List<InstallerPackage> All { get; init; } = new();
    public List<InstallerPackage> Candidates { get; init; } = new();
    public int TotalFiles => All.Count;
    public long TotalBytes => All.Sum(p => p.Size);
    public long CandidateBytes => Candidates.Sum(p => p.Size);

    public int Count(InstallerStatus s) => All.Count(p => p.Status == s);
    public long Bytes(InstallerStatus s) => All.Where(p => p.Status == s).Sum(p => p.Size);
}

public sealed class InstallerBackupEntry
{
    public string FileName { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public long Size { get; set; }
    public string ProductName { get; set; } = "";
}

public sealed class InstallerBackupSession
{
    public string Dir { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public List<InstallerBackupEntry> Files { get; set; } = new();
    public int Count => Files.Count;
    public long TotalBytes => Files.Sum(f => f.Size);
    public string SizeText => Format.Bytes(TotalBytes);
    public string WhenText => CreatedAt.ToString("d MMM yyyy HH:mm");
    public string Title => Files.Count == 1 ? (string.IsNullOrWhiteSpace(Files[0].ProductName) ? Files[0].FileName : Files[0].ProductName)
                                             : $"{Files.Count} packages";
}

/// <summary>
/// Reads Windows\Installer and tells a real answer from a guess:
///  - every cached package gets its real product name from the MSI database (msi.dll Property table);
///  - a package is only a candidate when its product is not installed (MsiQueryProductState),
///    no registry key points at the file, and its packed product code is unknown to Windows Installer;
///  - Office Click-to-Run packages, patches, packed cache files ClearDrive cannot read, files
///    changed in the last 7 days and files currently open are never candidates.
/// Nothing here deletes anything: candidates are moved to a dated backup folder with a manifest
/// inside ClearDrive's own data folder and can be moved back at any time.
/// </summary>
public static class InstallerCacheTool
{
    private const int RecentDays = 7;

    public static string InstallerDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");

    public static string BackupRoot => Path.Combine(Env.DataDir, "InstallerBackup");

    // ───────────────────────────── Scan ─────────────────────────────

    /// <summary>Scans Windows\Installer. Read-only and needs no administrator rights.</summary>
    public static InstallerScan Scan()
    {
        string dir = InstallerDir;
        var all = new List<InstallerPackage>();
        if (!Directory.Exists(dir)) return new InstallerScan { All = all, Candidates = new List<InstallerPackage>() };

        var facts = RegistryFacts.Collect();
        foreach (var file in EnumeratePackageFiles(dir))
        {
            try { all.Add(Classify(file, facts)); }
            catch { /* an unreadable file is simply not listed as a candidate */ }
        }
        var candidates = all.Where(p => p.Status == InstallerStatus.Orphan)
                            .OrderByDescending(p => p.Size).ThenBy(p => p.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        return new InstallerScan { All = all, Candidates = candidates };
    }

    private static IEnumerable<string> EnumeratePackageFiles(string dir)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 });
        }
        catch { yield break; }
        foreach (var f in files)
        {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            // Cached packages are .msi, .msp, or have no extension at all. "SourceHash{...}" files
            // are Windows Installer's small source-hash notes, not packages: not ours to judge.
            if (ext is not ("" or ".msi" or ".msp")) continue;
            if (Path.GetFileName(f).StartsWith("SourceHash", StringComparison.OrdinalIgnoreCase)) continue;
            yield return f;
        }
    }

    private static InstallerPackage Classify(string path, RegistryFacts facts)
    {
        var fi = new FileInfo(path);
        long size;
        try { if (TreeWalker.Probe(path, out var hit)) size = hit.Allocated; else size = fi.Length; } catch { size = fi.Length; }
        string fileName = fi.Name;
        string ext = fi.Extension.ToLowerInvariant();

        InstallerPackage Make(InstallerStatus status, string reason, MsiProduct? p = null) => new()
        {
            FileName = fileName,
            Path = path,
            Size = size,
            LastWrite = fi.LastWriteTime,
            ProductName = p?.Name ?? "",
            ProductCode = p?.Code ?? "",
            Version = p?.Version ?? "",
            Publisher = p?.Publisher ?? "",
            Status = status,
            Reason = reason,
        };

        // 1. Something in the registry points at this exact cached file.
        if (facts.ReferencedNames.Contains(fileName))
            return Make(InstallerStatus.InUse, "Windows Installer has a registered product or patch that uses this file.");

        // 2. Ask the MSI database who the package is (works for .msi and usually for extensionless caches).
        var product = MsiReader.ReadProduct(path);
        bool isMsi = ext == ".msi";
        bool isPatch = ext == ".msp";

        if (product == null)
        {
            return Make(InstallerStatus.Unknown, isPatch
                ? "A patch file. ClearDrive cannot tell from the file itself whether an installed program still needs it, so it is left alone."
                : "ClearDrive could not read this package, so it is left alone.");
        }

        if (product.Name.Contains("Click-to-Run", StringComparison.OrdinalIgnoreCase))
            return Make(InstallerStatus.OfficeCache, "Part of the Microsoft Office Click-to-Run cache; Office repairs and updates itself from these files.", product);

        // 3. Does Windows Installer know the product or an installed/advertised state for it?
        string packed = PackGuid(product.Code);
        if (packed.Length > 0 && facts.RegisteredPacked.Contains(packed))
            return Make(InstallerStatus.InUse, "Windows Installer has this product registered on this PC.", product);

        if (product.Code.Length > 0)
        {
            int state = MsiReader.QueryProductState(product.Code);
            if (state is 5 or 1) // INSTALLSTATE_DEFAULT (installed) or INSTALLSTATE_ADVERTISED
                return Make(InstallerStatus.InUse, state == 5 ? "The product is installed on this PC." : "The product is advertised (installed on demand) on this PC.", product);
        }

        // 4. Not installed and not referenced. Only plain .msi files may become candidates;
        //    anything else (patches, extensionless packed caches) stays unknown on purpose.
        if (!isMsi)
            return Make(InstallerStatus.Unknown, "The product is not installed, but this is not a plain .msi package, so ClearDrive leaves it alone.", product);

        // 5. Stapled transforms? A package with a transform list may still be needed by a product
        //    that carries the parent id in the database. Unknown is safer than a wrong guess.

        var cutoff = DateTime.UtcNow.AddDays(-RecentDays);
        if (fi.LastWriteTimeUtc > cutoff)
            return Make(InstallerStatus.Recent, $"Changed in the last {RecentDays} days — an install or update may still be using it.", product);

        if (IsLocked(path))
            return Make(InstallerStatus.Locked, "Windows is holding this file open right now.", product);

        return Make(InstallerStatus.Orphan, "The product is not installed and nothing in Windows points to this package.", product);
    }

    private static bool IsLocked(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch { return true; }
    }

    // ───────────────────────────── Backup / restore ─────────────────────────────

    /// <summary>
    /// Moves the chosen packages out of Windows\Installer into a new dated backup folder and
    /// writes manifest.json there. Each package is classified again just before moving, so
    /// anything that became installed or referenced in the meantime stays where it is.
    /// </summary>
    public static (int moved, long bytes, string dir, string message) MoveToBackup(IReadOnlyList<InstallerPackage> packages)
    {
        if (packages.Count == 0) return (0, 0, "", "Nothing selected.");
        string dir = InstallerDir.TrimEnd('\\');
        var facts = RegistryFacts.Collect();

        // Re-check every file right now; only still-orphaned candidates inside Windows\Installer move.
        var chosen = new List<InstallerPackage>();
        foreach (var p in packages)
        {
            if (!string.Equals(Path.GetDirectoryName(p.Path), dir, StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(p.Path)) continue;
            InstallerPackage fresh;
            try { fresh = Classify(p.Path, facts); } catch { continue; }
            if (fresh.Status == InstallerStatus.Orphan) chosen.Add(fresh);
        }
        if (chosen.Count == 0)
            return (0, 0, "", "Nothing was moved: these packages are now in use, referenced, or gone.");

        string dest = NewSessionDir();
        Directory.CreateDirectory(dest);
        string listFile = Path.Combine(Path.GetTempPath(), $"cleardrive-msi-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(listFile, chosen.Select(f => f.Path), Encoding.UTF8);
        string script = $@"
try {{
  New-Item -ItemType Directory -Force -Path '{Q(dest)}' | Out-Null
  $files = Get-Content -LiteralPath '{Q(listFile)}' -Encoding UTF8
  $ok = 0
  foreach ($f in $files) {{
    try {{ Move-Item -LiteralPath $f -Destination '{Q(dest)}' -Force -ErrorAction Stop; $ok++ }}
    catch {{ 'ERR: ' + $_.Exception.Message }}
  }}
  'CLEARDRIVE_MOVED ' + $ok
}} catch {{ 'ERR: ' + $_.Exception.Message }}";
        string output = ProcessRunner.RunPowerShell(script, 300, elevate: true);
        try { File.Delete(listFile); } catch { }

        if (output.Contains("administrator permission was cancelled", StringComparison.OrdinalIgnoreCase))
        {
            TryRemoveEmptyDir(dest);
            return (0, 0, "", "Administrator permission was cancelled.");
        }

        var movedEntries = new List<InstallerBackupEntry>();
        foreach (var f in chosen)
        {
            string target = Path.Combine(dest, f.FileName);
            if (!File.Exists(f.Path) && File.Exists(target))
                movedEntries.Add(new InstallerBackupEntry { FileName = f.FileName, OriginalPath = f.Path, Size = f.Size, ProductName = f.ProductName });
        }
        if (movedEntries.Count == 0)
        {
            TryRemoveEmptyDir(dest);
            string detail = CleanErrors(output);
            return (0, 0, "", "No files were moved." + (detail.Length > 0 ? " " + detail : ""));
        }

        var manifest = new InstallerBackupSession { Dir = dest, CreatedAt = DateTime.Now, Files = movedEntries };
        WriteManifest(manifest);
        long bytes = movedEntries.Sum(e => e.Size);
        return (movedEntries.Count, bytes, dest, $"Moved {movedEntries.Count} of {chosen.Count} packages to {dest}");
    }

    /// <summary>Lists backup sessions, newest first.</summary>
    public static List<InstallerBackupSession> ListBackups()
    {
        var list = new List<InstallerBackupSession>();
        try
        {
            if (!Directory.Exists(BackupRoot)) return list;
            foreach (var dir in Directory.GetDirectories(BackupRoot))
            {
                string manifest = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifest)) continue;
                try
                {
                    var s = JsonSerializer.Deserialize<InstallerBackupSession>(File.ReadAllText(manifest),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (s == null || s.Files.Count == 0) continue;
                    s.Dir = dir;
                    list.Add(s);
                }
                catch { /* a damaged manifest is not a session we can restore */ }
            }
        }
        catch { }
        return list.OrderByDescending(s => s.CreatedAt).ToList();
    }

    /// <summary>Moves the session's files back into Windows\Installer (elevated). Files already present are skipped.</summary>
    public static (int restored, string message) RestoreBackup(InstallerBackupSession session)
    {
        string installerDir = InstallerDir;
        var toRestore = new List<InstallerBackupEntry>();
        foreach (var e in session.Files)
        {
            // Only a bare file name is ever used: restore always lands directly in Windows\Installer.
            string name = Path.GetFileName(e.FileName);
            if (string.IsNullOrWhiteSpace(name) || name != e.FileName) continue;
            string source = Path.Combine(session.Dir, name);
            if (!File.Exists(source)) continue;
            if (File.Exists(Path.Combine(installerDir, name))) continue; // already back
            toRestore.Add(e);
        }
        if (toRestore.Count == 0)
        {
            FinishRestore(session, new List<string>());
            return (0, "Nothing to restore: the files are already back in place or no longer in the backup.");
        }

        var moves = new StringBuilder();
        foreach (var e in toRestore)
        {
            string src = Path.Combine(session.Dir, e.FileName);
            string dst = Path.Combine(installerDir, e.FileName);
            moves.AppendLine($"  try {{ Move-Item -LiteralPath '{Q(src)}' -Destination '{Q(dst)}' -Force -ErrorAction Stop; $ok++ }} catch {{ 'ERR: ' + $_.Exception.Message }}");
        }
        string script = "$ok = 0\n" + moves + "'CLEARDRIVE_RESTORED ' + $ok";
        string output = ProcessRunner.RunPowerShell(script, 300, elevate: true);
        if (output.Contains("administrator permission was cancelled", StringComparison.OrdinalIgnoreCase))
            return (0, "Administrator permission was cancelled.");

        var restored = new List<string>();
        foreach (var e in toRestore)
            if (File.Exists(Path.Combine(installerDir, e.FileName)) && !File.Exists(Path.Combine(session.Dir, e.FileName)))
                restored.Add(e.FileName);

        FinishRestore(session, restored);
        if (restored.Count == 0)
        {
            string detail = CleanErrors(output);
            return (0, "No files were restored." + (detail.Length > 0 ? " " + detail : ""));
        }
        return (restored.Count, $"Restored {restored.Count} of {toRestore.Count} files to {installerDir}.");
    }

    /// <summary>Removes restored entries from the manifest; deletes the manifest and folder when nothing is left.</summary>
    private static void FinishRestore(InstallerBackupSession session, List<string> restoredNames)
    {
        var remaining = session.Files.Where(e => !restoredNames.Contains(e.FileName, StringComparer.OrdinalIgnoreCase)).ToList();
        // Entries whose backup file has vanished are cleaned up too.
        remaining = remaining.Where(e => File.Exists(Path.Combine(session.Dir, Path.GetFileName(e.FileName)))).ToList();
        if (remaining.Count == 0)
        {
            try { File.Delete(Path.Combine(session.Dir, "manifest.json")); } catch { }
            TryRemoveEmptyDir(session.Dir);
            try
            {
                if (Directory.Exists(BackupRoot) && !Directory.EnumerateFileSystemEntries(BackupRoot).Any())
                    Directory.Delete(BackupRoot);
            }
            catch { }
        }
        else
        {
            session.Files = remaining;
            WriteManifest(session);
        }
    }

    private static void WriteManifest(InstallerBackupSession session)
    {
        try
        {
            var opts = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(Path.Combine(session.Dir, "manifest.json"), JsonSerializer.Serialize(session, opts), Encoding.UTF8);
        }
        catch { /* the files are still in the session folder; only the restore list is missing */ }
    }

    private static string NewSessionDir()
    {
        string root = BackupRoot;
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string dir = Path.Combine(root, stamp);
        int n = 2;
        while (Directory.Exists(dir)) dir = Path.Combine(root, $"{stamp}-{n++}");
        return dir;
    }

    private static void TryRemoveEmptyDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch { }
    }

    private static string Q(string s) => s.Replace("'", "''");

    private static string CleanErrors(string output)
    {
        var errs = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("ERR:", StringComparison.OrdinalIgnoreCase))
            .Select(l => l[4..].Trim())
            .Where(l => l.Length > 0)
            .Distinct()
            .Take(2)
            .ToList();
        return errs.Count == 0 ? "" : string.Join(" ", errs);
    }

    // ───────────────────────────── Packed GUID ─────────────────────────────

    /// <summary>Turns "{90110409-6000-11D3-8CFE-0150048383C9}" into the 32-char packed form Windows Installer stores in the registry.</summary>
    public static string PackGuid(string productCode)
    {
        if (string.IsNullOrWhiteSpace(productCode)) return "";
        string g = productCode.Trim().Trim('{', '}').Replace("-", "").ToUpperInvariant();
        if (g.Length != 32) return "";
        foreach (char c in g) if (!Uri.IsHexDigit(c)) return "";
        char[] c2 = g.ToCharArray();
        Array.Reverse(c2, 0, 8);
        Array.Reverse(c2, 8, 4);
        Array.Reverse(c2, 12, 4);
        for (int i = 16; i < 32; i += 2) (c2[i], c2[i + 1]) = (c2[i + 1], c2[i]);
        return new string(c2);
    }

    // ───────────────────────────── Registry facts ─────────────────────────────

    private sealed class RegistryFacts
    {
        /// <summary>Cached file names Windows Installer points to (LocalPackage, PatchPackage).</summary>
        public HashSet<string> ReferencedNames { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Packed product codes Windows Installer has registered (Classes\Installer\Products, UserData\*\Products).</summary>
        public HashSet<string> RegisteredPacked { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static RegistryFacts Collect()
        {
            var f = new RegistryFacts();
            f.CollectReferenced();
            f.CollectRegistered();
            return f;
        }

        private void AddFile(object? value)
        {
            if (value is not string s || s.Length == 0) return;
            try
            {
                string name = Path.GetFileName(s);
                if (!string.IsNullOrEmpty(name)) ReferencedNames.Add(name);
            }
            catch { }
        }

        private static readonly string[] UninstallKeys =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall",
        };

        private static readonly string[] UserDataKeys =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Installer\UserData",
        };

        private static readonly string[] PatchKeys =
        {
            @"SOFTWARE\Classes\Installer\Patches",
            @"SOFTWARE\WOW6432Node\Classes\Installer\Patches",
        };

        private static readonly string[] ProductKeys =
        {
            @"SOFTWARE\Classes\Installer\Products",
            @"SOFTWARE\Microsoft\Installer\Products",
            @"SOFTWARE\WOW6432Node\Classes\Installer\Products",
            @"SOFTWARE\WOW6432Node\Microsoft\Installer\Products",
            @"Software\Classes\Installer\Products",
            @"Software\Microsoft\Installer\Products",
        };

        /// <summary>Opens a subkey under HKLM or HKCU, depending on the path prefix; null when missing.</summary>
        private static RegistryKey? OpenPath(string path)
        {
            try
            {
                if (path.StartsWith("Software\\", StringComparison.OrdinalIgnoreCase))
                    return Registry.CurrentUser.OpenSubKey(path);
                return Registry.LocalMachine.OpenSubKey(path);
            }
            catch { return null; }
        }

        private void CollectReferenced()
        {
            // Uninstall keys: LocalPackage points at the cached .msi.
            foreach (var sub in UninstallKeys)
            {
                try
                {
                    using var root = OpenPath(sub);
                    if (root == null) continue;
                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var k = root.OpenSubKey(name);
                        if (k == null) continue;
                        AddFile(k.GetValue("LocalPackage"));
                    }
                }
                catch { }
            }

            // Per-product installer data (machine-wide, every user SID): LocalPackage under Products / Applications.
            foreach (var basePath in UserDataKeys)
            {
                try
                {
                    using var userData = OpenPath(basePath);
                    if (userData == null) continue;
                    foreach (var sid in userData.GetSubKeyNames())
                    {
                        using var sidKey = userData.OpenSubKey(sid);
                        if (sidKey == null) continue;
                        foreach (var productTree in new[] { "Products", "Applications" })
                        {
                            using var tree = sidKey.OpenSubKey(productTree);
                            if (tree == null) continue;
                            foreach (var prod in tree.GetSubKeyNames())
                            {
                                using var ip = tree.OpenSubKey(prod + @"\InstallProperties");
                                if (ip == null) continue;
                                AddFile(ip.GetValue("LocalPackage"));
                            }
                        }
                    }
                }
                catch { }
            }

            // Patches: ...\Classes\Installer\Patches\<packed>\SourceList\PatchPackage
            foreach (var sub in PatchKeys)
            {
                try
                {
                    using var patches = OpenPath(sub);
                    if (patches == null) continue;
                    foreach (var p in patches.GetSubKeyNames())
                    {
                        using var sl = patches.OpenSubKey(p + @"\SourceList");
                        if (sl == null) continue;
                        AddFile(sl.GetValue("PatchPackage"));
                    }
                }
                catch { }
            }
        }

        private void CollectRegistered()
        {
            foreach (var sub in ProductKeys)
            {
                try
                {
                    using var products = OpenPath(sub);
                    if (products == null) continue;
                    foreach (var name in products.GetSubKeyNames())
                        if (name.Length == 32) RegisteredPacked.Add(name);
                }
                catch { }
            }
            foreach (var basePath in UserDataKeys)
            {
                try
                {
                    using var userData = OpenPath(basePath);
                    if (userData == null) continue;
                    foreach (var sid in userData.GetSubKeyNames())
                    {
                        using var products = userData.OpenSubKey(sid + @"\Products");
                        if (products == null) continue;
                        foreach (var name in products.GetSubKeyNames())
                            if (name.Length == 32) RegisteredPacked.Add(name);
                    }
                }
                catch { }
            }
        }
    }
}

/// <summary>Product facts read straight from an MSI database and its installation state via msi.dll.</summary>
public sealed class MsiProduct
{
    public string Name { get; init; } = "";
    public string Code { get; init; } = "";
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
}

internal static class MsiReader
{
    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiOpenDatabaseW(string szDatabasePath, IntPtr szPersist, out IntPtr phDatabase);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiDatabaseOpenViewW(IntPtr hDatabase, string szQuery, out IntPtr phView);

    [DllImport("msi.dll")]
    private static extern uint MsiViewExecute(IntPtr hView, IntPtr hRecord);

    [DllImport("msi.dll")]
    private static extern uint MsiViewFetch(IntPtr hView, out IntPtr phRecord);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiRecordGetStringW(IntPtr hRecord, uint iField, StringBuilder szValueBuf, ref uint pcchValueBuf);

    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(IntPtr hAny);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern int MsiQueryProductStateW(string szProduct);

    /// <summary>0 = OK, 234 = ERROR_MORE_DATA in the msi.dll error space.</summary>
    private const uint ERROR_SUCCESS = 0;
    private const uint ERROR_MORE_DATA = 234;

    /// <summary>INSTALLSTATE_DEFAULT (5) means installed, ADVERTISED (1) installed on demand; -1 means unknown.</summary>
    public static int QueryProductState(string productCode)
    {
        if (string.IsNullOrWhiteSpace(productCode)) return -1;
        try { return MsiQueryProductStateW(productCode); }
        catch { return -1; }
    }

    /// <summary>Reads ProductName / ProductCode / ProductVersion / Manufacturer; null when the file is not a readable MSI database.</summary>
    public static MsiProduct? ReadProduct(string path)
    {
        IntPtr db = IntPtr.Zero;
        try
        {
            uint rc = MsiOpenDatabaseW(path, IntPtr.Zero, out db); // 0 = MSIDBOPEN_READONLY
            if (rc != ERROR_SUCCESS || db == IntPtr.Zero) return null;

            rc = MsiDatabaseOpenViewW(db, "SELECT `Property`, `Value` FROM `Property`", out IntPtr view);
            if (rc != ERROR_SUCCESS) return null;
            try
            {
                rc = MsiViewExecute(view, IntPtr.Zero);
                if (rc != ERROR_SUCCESS) return null;
                var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (MsiViewFetch(view, out IntPtr record) == ERROR_SUCCESS)
                {
                    try
                    {
                        string key = GetString(record, 1);
                        if (key.Length > 0) props[key] = GetString(record, 2);
                    }
                    finally { MsiCloseHandle(record); }
                }
                props.TryGetValue("ProductName", out var name);
                props.TryGetValue("ProductCode", out var code);
                props.TryGetValue("ProductVersion", out var version);
                props.TryGetValue("Manufacturer", out var pub);
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(code)) return null;
                return new MsiProduct
                {
                    Name = (name ?? "").Trim(), Code = (code ?? "").Trim(),
                    Version = (version ?? "").Trim(), Publisher = (pub ?? "").Trim(),
                };
            }
            finally { MsiCloseHandle(view); }
        }
        catch { return null; }
        finally
        {
            if (db != IntPtr.Zero) MsiCloseHandle(db);
        }
    }

    private static string GetString(IntPtr record, uint field)
    {
        uint len = 256;
        var sb = new StringBuilder((int)len);
        uint rc = MsiRecordGetStringW(record, field, sb, ref len);
        if (rc == ERROR_MORE_DATA)
        {
            sb = new StringBuilder((int)len + 1);
            len += 1;
            rc = MsiRecordGetStringW(record, field, sb, ref len);
        }
        return rc == ERROR_SUCCESS ? sb.ToString() : "";
    }
}
