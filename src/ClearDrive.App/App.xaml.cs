using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using ClearDrive.App.Services;

namespace ClearDrive.App;

public partial class App : Application
{
    private TrayService? _tray;
    private MainWindow? _main;
    private Mutex? _trayMutex;

    public static bool TrayMode { get; private set; }
    public static bool Exiting { get; private set; }

    /// <summary>Where unexpected UI errors are written (plain text, stays on this PC).</summary>
    public static string CrashLogPath => Path.Combine(Path.GetTempPath(), "ClearDrive-error.log");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) =>
        {
            try { File.AppendAllText(CrashLogPath, $"{DateTime.Now:O} {ex.Exception}\n\n"); } catch { }
            ex.Handled = true;
            try
            {
                Dialogs.MessageDialog.Info(Current?.MainWindow, "Something went wrong",
                    "ClearDrive hit an unexpected error and stopped that action.\n\n" + ex.Exception.Message);
            }
            catch { }
        };
        AppState.LoadSettings();
        var args = e.Args;

        int integ = Array.IndexOf(args, "--integrate");
        int uninteg = Array.IndexOf(args, "--unintegrate");
        if (integ >= 0 || uninteg >= 0)
        {
            // Used by the installer, the uninstaller and anyone scripting a set-up:
            //   ClearDrive.exe --integrate desktop,startmenu,path,autostart
            //   ClearDrive.exe --unintegrate all
            TryAttachConsole();
            bool on = integ >= 0;
            int at = on ? integ : uninteg;
            string list = at + 1 < args.Length ? args[at + 1] : "";
            var results = Integration.ApplyList(list, on);
            foreach (var r in results) Console.WriteLine(r.Message);
            Shutdown(results.All(r => r.Ok) ? 0 : 1);
            return;
        }

        if (args.Contains("--tray"))
        {
            // One tray watcher per session, however it was started (autostart, the logon
            // task from Tools, or a shortcut). The mutex is owned by the process lifetime.
            _trayMutex = new Mutex(true, @"Local\ClearDrive.Tray", out bool first);
            if (!first) { Shutdown(); return; }
            TrayMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            StartTray();
            return;
        }

        if (args.Contains("--scan") || args.Contains("--clean"))
        {
            // Automation / CLI mode:
            //   ClearDrive.exe --scan [--tier N]
            //   ClearDrive.exe --clean --tier N --yes [--recycle] [--dry-run]
            await RunCliAsync(args);
            Shutdown();
            return;
        }

        ShowMain();
    }

    public void ShowMain()
    {
        if (_main == null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) => _main = null;
        }
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Show();
        _main.Activate();
    }

    private void StartTray()
    {
        _tray = new TrayService(
            openAction: () => Dispatcher.Invoke(ShowMain),
            exitAction: () => Dispatcher.Invoke(() =>
            {
                Exiting = true;
                _tray?.Dispose();
                _main?.Close();
                Shutdown();
            }));
    }

    private static async Task RunCliAsync(string[] args)
    {
        TryAttachConsole();
        int tier = 1;
        int ti = Array.IndexOf(args, "--tier");
        if (ti >= 0 && ti + 1 < args.Length) int.TryParse(args[ti + 1], out tier);
        tier = Math.Clamp(tier, 1, 4);

        string mode = args.Contains("--clean") && args.Contains("--yes") ? "clean" : "scan";
        var rules = Catalog.Load().Where(r => r.Tier <= tier).ToList();
        Console.WriteLine($"ClearDrive {Env.Version} — {mode} (tier {tier}, {rules.Count} rules)");

        var results = await new Scanner().ScanAsync(rules, null, CancellationToken.None);
        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        if (mode == "clean")
        {
            foreach (var r in results) r.Selected = r.Rule.Tier <= tier && r.Rule.Deletable && r.AllocatedBytes > 0;
            var report = await new Cleaner
            {
                UseRecycleBin = args.Contains("--recycle"),
                DryRun = args.Contains("--dry-run"),
            }.CleanAsync(results, null, CancellationToken.None);
            File.WriteAllText(Path.Combine(Env.DataDir, "last-cli-report.json"), JsonSerializer.Serialize(report, jsonOpts));
            Console.WriteLine($"  verified freed : {Format.Bytes(report.FreedVerified)}");
            Console.WriteLine($"  by rules       : {Format.Bytes(report.FreedByRules)} across {report.Outcomes.Count} categories, {report.DeletedCount} files, {report.SkippedCount} skipped");
            if (report.DryRun) Console.WriteLine("  (dry run — nothing was deleted)");
        }
        else
        {
            var flat = results.Select(r => new { r.Rule.Id, r.Rule.Name, r.AllocatedBytes, r.FileCount, Matched = r.Matched.Select(p => new { p.Path, p.AllocatedBytes, p.FileCount }) });
            File.WriteAllText(Path.Combine(Env.DataDir, "last-scan.json"), JsonSerializer.Serialize(flat, jsonOpts));
            Console.WriteLine($"  found          : {Format.Bytes(results.Sum(r => r.AllocatedBytes))} in {results.Count(r => r.AllocatedBytes > 0)} categories");
            foreach (var r in results.Where(r => r.AllocatedBytes > 0).OrderByDescending(r => r.AllocatedBytes).Take(8))
                Console.WriteLine($"  T{r.Rule.Tier} {r.Rule.Name,-34} {r.SizeText,10}");
        }
    }

    private static void TryAttachConsole()
    {
        try
        {
            if (AttachConsole(-1))
            {
                var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
                Console.SetOut(stdout);
                Console.SetError(stdout);
            }
        }
        catch { /* no parent console: the JSON report files are still written */ }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);
}
