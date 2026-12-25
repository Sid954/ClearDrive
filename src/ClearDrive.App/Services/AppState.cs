using System.Text.Json;
using ClearDrive.App.Services;

namespace ClearDrive.App;

/// <summary>Shared UI state: settings, theme, the last scan and the one running scan.</summary>
public static class AppState
{
    public static UiSettings Settings { get; private set; } = new();

    public static List<ScanResult> LastResults { get; private set; } = new();
    public static DateTime? LastScanAt { get; private set; }
    public static bool IsScanning { get; private set; }

    public static event Action<ScanProgress>? ScanProgressed;
    public static event Action<List<ScanResult>>? ScanFinished;
    public static event Action? DriveChanged;
    public static event Action? SettingsChanged;

    private static Task<List<ScanResult>>? _scanTask;

    public static void LoadSettings()
    {
        Settings = UiSettings.Load();
        ApplyTheme(Settings.Theme);
    }

    public static void SaveSettings()
    {
        Settings.Save();
        SettingsChanged?.Invoke();
    }

    public static void ApplyTheme(string theme)
    {
        Settings.Theme = theme == "Light" ? "Light" : "Dark";
        var app = Application.Current;
        if (app == null) return;
        var dict = new ResourceDictionary
        {
            Source = new Uri(Settings.Theme == "Light" ? "Themes/Light.xaml" : "Themes/Dark.xaml", UriKind.Relative),
        };
        if (app.Resources.MergedDictionaries.Count > 0)
            app.Resources.MergedDictionaries[0] = dict;
        else
            app.Resources.MergedDictionaries.Add(dict);
        SettingsChanged?.Invoke();
    }

    public static void ToggleTheme() => ApplyTheme(Settings.Theme == "Dark" ? "Light" : "Dark");

    public static (long total, long free) Space() => Env.DriveSpace(Env.SystemDriveRoot);

    public static void RaiseDriveChanged() => DriveChanged?.Invoke();

    /// <summary>Runs the full catalog scan once; callers share the same run.</summary>
    public static Task<List<ScanResult>> RunScanAsync()
    {
        if (_scanTask is { IsCompleted: false }) return _scanTask;
        _scanTask = RunScanCoreAsync();
        return _scanTask;
    }

    private static async Task<List<ScanResult>> RunScanCoreAsync()
    {
        IsScanning = true;
        var progress = new Progress<ScanProgress>(p => ScanProgressed?.Invoke(p));
        try
        {
            var results = await new Scanner().ScanAsync(Catalog.Load(), progress, CancellationToken.None);
            LastResults = results;
            LastScanAt = DateTime.Now;
            try
            {
                var flat = results.Select(r => new
                {
                    r.Rule.Id, r.Rule.Name, r.Rule.Tier, r.Rule.Category,
                    r.AllocatedBytes, r.FileCount, Matched = r.Matched.Select(p => new { p.Path, p.AllocatedBytes, p.FileCount }),
                });
                File.WriteAllText(Path.Combine(Env.DataDir, "last-scan.json"),
                    JsonSerializer.Serialize(flat, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { /* the report file is a convenience */ }
            ScanFinished?.Invoke(results);
            return results;
        }
        finally
        {
            IsScanning = false;
        }
    }
}
