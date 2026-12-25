using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ClearDrive.Core;

public enum IntegrationKind
{
    /// <summary>HKCU Run value that launches "ClearDrive.exe --tray" at sign-in.</summary>
    AutoStart,
    DesktopShortcut,
    StartMenuShortcut,
    /// <summary>The folder holding ClearDrive.exe appended to the user's PATH.</summary>
    UserPath,
}

public sealed class IntegrationState
{
    public bool Installed { get; init; }
    public string ExePath { get; init; } = "";
    public string ExeDir { get; init; } = "";
    public bool AutoStart { get; init; }
    public bool DesktopShortcut { get; init; }
    public bool StartMenuShortcut { get; init; }
    public bool UserPath { get; init; }
}

public readonly record struct IntegrationResult(bool Ok, string Message);

/// <summary>
/// Per-user Windows integration shared by the Settings page, the portable copy and the
/// installer/uninstaller (via the --integrate / --unintegrate CLI switches). Everything
/// here writes only to HKCU and the user's own Desktop / Start Menu folders, so it works
/// without administrator rights. Nothing leaves the machine.
/// </summary>
public static class Integration
{
    public const string RunValueName = "ClearDrive";
    public const string MarkerKey = @"Software\ClearDrive";
    public const string AutoStartArguments = "--tray";

    public static string CurrentExe(string? exePath = null)
    {
        string p = exePath ?? Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(p)) p = Path.Combine(AppContext.BaseDirectory, "ClearDrive.exe");
        return Path.GetFullPath(p);
    }

    public static string DesktopShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ClearDrive.lnk");

    /// <summary>Same folder layout the installer's Start Menu group creates: Programs\ClearDrive\ClearDrive.lnk.</summary>
    public static string StartMenuShortcutPath
    {
        get
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            return Path.Combine(programs, "ClearDrive", "ClearDrive.lnk");
        }
    }

    private static string NormDir(string dir)
    {
        try { return Path.GetFullPath(dir).TrimEnd('\\', '/'); }
        catch { return dir.Trim().TrimEnd('\\', '/'); }
    }

    private static bool SameDir(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(NormDir(a), NormDir(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Install folder written by the installer (HKCU\Software\ClearDrive\InstallLocation).</summary>
    public static string? InstalledLocation()
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var k = hive.OpenSubKey(MarkerKey);
                if (k?.GetValue("InstallLocation") is string s && s.Trim().Length > 0) return s;
            }
            catch { /* missing or unreadable: treat as not installed */ }
        }
        return null;
    }

    /// <summary>True when the running exe lives in the folder the installer registered.</summary>
    public static bool IsInstalledCopy(string? exePath = null)
    {
        string dir = Path.GetDirectoryName(CurrentExe(exePath)) ?? "";
        return SameDir(dir, InstalledLocation());
    }

    public static IntegrationState Detect(string? exePath = null)
    {
        string exe = CurrentExe(exePath);
        string dir = Path.GetDirectoryName(exe) ?? "";
        string? installed = InstalledLocation();
        return new IntegrationState
        {
            Installed = SameDir(dir, installed),
            ExePath = exe,
            ExeDir = dir,
            AutoStart = AutoStartMatches(exe),
            DesktopShortcut = ShortcutMatches(DesktopShortcutPath, exe),
            StartMenuShortcut = ShortcutMatches(StartMenuShortcutPath, exe),
            UserPath = PathHasDir(dir),
        };
    }

    public static IntegrationResult Apply(IntegrationKind kind, bool on, string? exePath = null)
    {
        string exe = CurrentExe(exePath);
        try
        {
            return kind switch
            {
                IntegrationKind.AutoStart => SetAutoStart(on, exe),
                IntegrationKind.DesktopShortcut => SetShortcut(DesktopShortcutPath, exe, on,
                    on ? "Desktop shortcut created." : "Desktop shortcut removed.",
                    deleteParentIfEmpty: false),
                IntegrationKind.StartMenuShortcut => SetShortcut(StartMenuShortcutPath, exe, on,
                    on ? "Start menu shortcut created." : "Start menu shortcut removed.",
                    deleteParentIfEmpty: true),
                IntegrationKind.UserPath => SetUserPath(Path.GetDirectoryName(exe) ?? "", on),
                _ => new IntegrationResult(false, "Unknown integration."),
            };
        }
        catch (Exception ex)
        {
            return new IntegrationResult(false, $"Could not change that option: {ex.Message}");
        }
    }

    public static IReadOnlyList<IntegrationResult> ApplyList(string list, bool on, string? exePath = null)
    {
        var kinds = ParseKinds(list);
        var results = new List<IntegrationResult>();
        if (kinds.Count == 0)
        {
            results.Add(new IntegrationResult(false, $"Unknown integration name \"{list}\". Use desktop, startmenu, path, autostart or all."));
            return results;
        }
        foreach (var k in kinds) results.Add(Apply(k, on, exePath));
        return results;
    }

    public static List<IntegrationKind> ParseKinds(string list)
    {
        var kinds = new List<IntegrationKind>();
        foreach (var raw in (list ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "all":
                    foreach (var k in Enum.GetValues<IntegrationKind>()) if (!kinds.Contains(k)) kinds.Add(k);
                    break;
                case "autostart":
                case "startup":
                    if (!kinds.Contains(IntegrationKind.AutoStart)) kinds.Add(IntegrationKind.AutoStart);
                    break;
                case "desktop":
                    if (!kinds.Contains(IntegrationKind.DesktopShortcut)) kinds.Add(IntegrationKind.DesktopShortcut);
                    break;
                case "startmenu":
                    if (!kinds.Contains(IntegrationKind.StartMenuShortcut)) kinds.Add(IntegrationKind.StartMenuShortcut);
                    break;
                case "path":
                    if (!kinds.Contains(IntegrationKind.UserPath)) kinds.Add(IntegrationKind.UserPath);
                    break;
                default:
                    return new List<IntegrationKind>(); // one bad name rejects the whole list
            }
        }
        return kinds;
    }

    // ───────────────────────────── Auto start (HKCU Run) ─────────────────────────────

    private static string AutoStartCommand(string exe) => $"\"{exe}\" {AutoStartArguments}";

    private static bool AutoStartMatches(string exe)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return k?.GetValue(RunValueName) is string s &&
                   string.Equals(s.Trim(), AutoStartCommand(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static IntegrationResult SetAutoStart(bool on, string exe)
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (on)
        {
            k.SetValue(RunValueName, AutoStartCommand(exe), RegistryValueKind.String);
            return new IntegrationResult(true, "ClearDrive will start in the tray when you sign in.");
        }
        if (k.GetValue(RunValueName) != null)
        {
            k.DeleteValue(RunValueName, throwOnMissingValue: false);
            return new IntegrationResult(true, "ClearDrive will no longer start with Windows.");
        }
        return new IntegrationResult(true, "ClearDrive does not start with Windows.");
    }

    // ───────────────────────────── Shortcuts (.lnk via WScript.Shell) ─────────────────────────────

    private static bool ShortcutMatches(string lnkPath, string exe)
    {
        if (!File.Exists(lnkPath)) return false;
        try
        {
            Type? t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return false;
            dynamic shell = Activator.CreateInstance(t)!;
            dynamic sc = shell.CreateShortcut(lnkPath);
            string? target = sc.TargetPath as string;
            string args = (sc.Arguments as string ?? "").Trim();
            return SameDir(Path.GetDirectoryName(target ?? ""), Path.GetDirectoryName(exe)) &&
                   string.Equals(Path.GetFileName(target ?? ""), Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase) &&
                   args.Length == 0;
        }
        catch { return false; }
    }

    private static IntegrationResult SetShortcut(string lnkPath, string exe, bool on, string okMessage, bool deleteParentIfEmpty)
    {
        if (!on)
        {
            if (!File.Exists(lnkPath)) return new IntegrationResult(true, "Already off.");
            File.Delete(lnkPath);
            if (deleteParentIfEmpty)
            {
                try
                {
                    string? parent = Path.GetDirectoryName(lnkPath);
                    if (parent != null && Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
                        Directory.Delete(parent);
                }
                catch { /* a leftover empty folder is harmless */ }
            }
            return new IntegrationResult(true, okMessage);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
        Type? t = Type.GetTypeFromProgID("WScript.Shell")
                  ?? throw new InvalidOperationException("Windows Script Host (WScript.Shell) is not available.");
        dynamic shell = Activator.CreateInstance(t)!;
        dynamic sc = shell.CreateShortcut(lnkPath);
        sc.TargetPath = exe;
        sc.Arguments = "";
        sc.WorkingDirectory = Path.GetDirectoryName(exe) ?? "";
        sc.Description = "ClearDrive";
        sc.IconLocation = exe + ",0";
        sc.Save();
        return new IntegrationResult(true, okMessage);
    }

    // ───────────────────────────── User PATH (HKCU\Environment) ─────────────────────────────

    public static string? ReadUserPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey("Environment");
            return k?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch { return null; }
    }

    public static bool PathHasDir(string dir)
    {
        string? raw = ReadUserPath();
        if (string.IsNullOrEmpty(raw) || string.IsNullOrWhiteSpace(dir)) return false;
        foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (SameDir(Environment.ExpandEnvironmentVariables(part.Trim('"')), dir)) return true;
        return false;
    }

    private static IntegrationResult SetUserPath(string dir, bool on)
    {
        if (string.IsNullOrWhiteSpace(dir)) return new IntegrationResult(false, "ClearDrive could not determine its own folder.");
        dir = NormDir(dir);

        using var k = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
                      ?? Registry.CurrentUser.CreateSubKey("Environment");
        string? current = k.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;

        if (on)
        {
            if (PathHasDir(dir))
                return new IntegrationResult(true, "Already in PATH — open a new terminal and run ClearDrive --scan.");
            string updated = string.IsNullOrEmpty(current) ? dir
                : current.EndsWith(';') ? current + dir
                : current + ";" + dir;
            k.SetValue("Path", updated, RegistryValueKind.ExpandString);
            BroadcastEnvironmentChange();
            return new IntegrationResult(true, "Added to PATH — open a new terminal and run ClearDrive --scan.");
        }

        if (string.IsNullOrEmpty(current) || !PathHasDir(dir))
            return new IntegrationResult(true, "ClearDrive is not in PATH.");

        var kept = new List<string>();
        foreach (var part in current.Split(';'))
        {
            if (part.Trim().Length == 0) continue;
            string expanded;
            try { expanded = Environment.ExpandEnvironmentVariables(part.Trim('"')); } catch { expanded = part; }
            if (SameDir(expanded, dir)) continue;
            kept.Add(part.Trim());
        }
        k.SetValue("Path", string.Join(';', kept), RegistryValueKind.ExpandString);
        BroadcastEnvironmentChange();
        return new IntegrationResult(true, "Removed from PATH.");
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            // Let Explorer and newly started shells pick up the new PATH without a sign-out.
            SendMessageTimeoutW(new IntPtr(0xFFFF), 0x001A /* WM_SETTINGCHANGE */, UIntPtr.Zero,
                "Environment", 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out _);
        }
        catch { /* broadcast is best-effort */ }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, UIntPtr wParam, string lParam,
        uint flags, uint timeout, out UIntPtr result);
}
