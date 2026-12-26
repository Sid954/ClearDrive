using System.Text.Json;

namespace ClearDrive.App.Services;

/// <summary>Small persisted UI preferences (never anything sensitive, never leaves the machine).</summary>
public sealed class UiSettings
{
    public string Theme { get; set; } = "Dark";                 // Dark | Light
    public int TrayThresholdPercent { get; set; } = 10;         // watcher warns when free space drops below this
    public bool TrayWarnedToday { get; set; }
    public string TrayWarnedDate { get; set; } = "";
    public int LargeFilesMinMb { get; set; } = 100;
    public int DuplicatesMinMb { get; set; } = 1;
    public string AnalyzeRoot { get; set; } = "";
    public string LargeRoot { get; set; } = "";
    public string DupRoot { get; set; } = "";
    public bool GroupByCategory { get; set; } = true;
    public bool DryRun { get; set; }
    public bool UseRecycleBin { get; set; }
    /// <summary>"Auto" (WizTree when installed), "WizTree" (only), or "BuiltIn" (ClearDrive's own walker).</summary>
    public string ScanEngine { get; set; } = "Auto";
    /// <summary>The only network use: ask GitHub for a newer release when the window opens.</summary>
    public bool CheckForUpdates { get; set; } = true;

    private static string FilePath => Path.Combine(Env.DataDir, "ui-settings.json");
    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static UiSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(FilePath), Opts) ?? new UiSettings();
        }
        catch { /* fall back to defaults */ }
        return new UiSettings();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Opts)); }
        catch { /* preferences are best-effort */ }
    }
}
