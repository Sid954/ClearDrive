using ClearDrive.App.Dialogs;
using ClearDrive.App.Services;

namespace ClearDrive.App.Views;

public partial class SettingsView : UserControl, INavigable
{
    private static readonly int[] Thresholds = { 5, 10, 15, 20, 25 };
    private static readonly string[] Engines = { "Auto", "WizTree", "BuiltIn" };
    private bool _ready;

    public SettingsView()
    {
        InitializeComponent();
        SyncFromSettings();

        var rules = Catalog.Load();
        AboutTitle.Text = $"ClearDrive {Env.Version}";
        AboutRules.Text =
            $"{rules.Count} cleanup categories ({rules.Count(r => r.Tier == 1)} Safe, {rules.Count(r => r.Tier == 2)} Deep, " +
            $"{rules.Count(r => r.Tier == 3)} Extreme, {rules.Count(r => r.Tier == 4)} Explain-only) · no third-party components · scanning and cleaning work fully offline.";
        DataPathText.Text = Env.DataDir;

        bool admin = Env.IsAdmin;
        AdminNote.Text = admin
            ? "Running as administrator — ClearDrive can measure a few more protected folders and run guided Windows tools without a second prompt."
            : "Running as a standard user. Safe-tier cleaning works without administrator rights; some Deep items (like system logs) and guided Windows tools need elevation, and will ask for it when you use them.";
        AdminButton.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;

        AppState.SettingsChanged += OnSettingsChanged;
    }

    public void OnNavigated(object? arg)
    {
        IntegStatus.Tag = null; // returning to the page shows the hint again, not an old result
        UpdateStatus.Tag = null;
        SyncFromSettings();
    }

    private void OnSettingsChanged()
    {
        if (Dispatcher.CheckAccess()) SyncFromSettings();
        else Dispatcher.Invoke(SyncFromSettings);
    }

    private void SyncFromSettings()
    {
        _ready = false;
        bool dark = AppState.Settings.Theme != "Light";
        DarkRadio.IsChecked = dark;
        LightRadio.IsChecked = !dark;
        int ti = Array.IndexOf(Thresholds, AppState.Settings.TrayThresholdPercent);
        ThresholdBox.SelectedIndex = ti >= 0 ? ti : 1;
        int ei = Array.IndexOf(Engines, IndexService.Preference);
        EngineBox.SelectedIndex = ei >= 0 ? ei : 0;
        var wt = WizTree.Locate();
        EngineInfo.Text = wt == null
            ? "WizTree was not found on this PC, so ClearDrive will use its built-in scan. Install WizTree and restart ClearDrive to use it."
            : $"Found on this PC: {wt.Display} ({wt.ExePath}). " +
              (Env.IsAdmin ? "ClearDrive is running as administrator, so drive scans go straight to WizTree." : "ClearDrive is running as a standard user, so a whole-drive scan will ask Windows for administrator permission once; cancelling it uses the built-in scan instead.");
        SyncIntegration();
        UpdatesAutoCheck.IsChecked = AppState.Settings.CheckForUpdates;
        if ((UpdateStatus.Tag as string) != "result")
        {
            UpdateStatus.Foreground = Ui.Res("TextFaint");
            UpdateStatus.Text = $"You are running ClearDrive {Env.Version}.";
        }
        _ready = true;
    }

    // ───────────── updates card ─────────────

    private void UpdatesAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not CheckBox cb) return;
        AppState.Settings.CheckForUpdates = cb.IsChecked == true;
        AppState.SaveSettings();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || !UpdatesCheckBtn.IsEnabled) return;
        UpdatesCheckBtn.IsEnabled = false;
        UpdateStatus.Tag = "result";
        UpdateStatus.Foreground = Ui.Res("TextMuted");
        UpdateStatus.Text = "Checking GitHub for the latest release…";

        var (info, error) = await UpdateService.CheckAsync();

        if (error != null)
        {
            UpdateStatus.Foreground = Ui.Res("Danger");
            UpdateStatus.Text = "Could not check for updates. " + error;
        }
        else if (info == null)
        {
            UpdateStatus.Foreground = Ui.Res("Success");
            UpdateStatus.Text = $"ClearDrive {Env.Version} is up to date.";
        }
        else
        {
            UpdateStatus.Foreground = Ui.Res("Text");
            UpdateStatus.Text = $"ClearDrive {info.Version} is available.";
            var owner = Window.GetWindow(this);
            UpdateDialog.Show(owner, info);
            if (App.Exiting) return; // the update helper is about to restart ClearDrive
            UpdateStatus.Tag = null;
            SyncFromSettings();
        }
        UpdatesCheckBtn.IsEnabled = true;
    }

    // ───────────── Windows integration card (works the same for installed and portable copies) ─────────────

    private void SyncIntegration()
    {
        var st = Integration.Detect();
        IntegAutoStart.IsChecked = st.AutoStart;
        IntegDesktop.IsChecked = st.DesktopShortcut;
        IntegStartMenu.IsChecked = st.StartMenuShortcut;
        IntegPath.IsChecked = st.UserPath;
        IntegMode.Text = st.Installed
            ? $"Installed copy in {st.ExeDir}. The installer turned on the options you chose; you can change any of them here — no administrator rights needed."
            : $"Portable copy in {st.ExeDir}. Nothing is added to Windows unless you turn it on here — no administrator rights needed, and everything stays on this PC. To remove the app later, untick everything here and delete the folder.";
        if ((IntegStatus.Tag as string) != "result")
        {
            IntegStatus.Foreground = Ui.Res("TextFaint");
            IntegStatus.Text = st.UserPath
                ? "Terminal: open a new terminal and type ClearDrive --scan (already-open terminals must be restarted)."
                : "Tick what you want — changes apply immediately. A shortcut already present for another copy is updated to point at this one.";
        }
    }

    private void Integ_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not CheckBox cb) return;
        IntegrationKind kind = ReferenceEquals(cb, IntegAutoStart) ? IntegrationKind.AutoStart
            : ReferenceEquals(cb, IntegDesktop) ? IntegrationKind.DesktopShortcut
            : ReferenceEquals(cb, IntegStartMenu) ? IntegrationKind.StartMenuShortcut
            : IntegrationKind.UserPath;
        var res = Integration.Apply(kind, cb.IsChecked == true);
        IntegStatus.Tag = "result";
        IntegStatus.Text = res.Message;
        IntegStatus.Foreground = Ui.Res(res.Ok ? "Success" : "Danger");
        SyncIntegration(); // show what Windows actually has now, not just what was clicked
    }

    private void Engine_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        int idx = EngineBox.SelectedIndex;
        if (idx < 0 || idx >= Engines.Length) return;
        if (IndexService.Preference == Engines[idx]) return;
        AppState.Settings.ScanEngine = Engines[idx];
        AppState.SaveSettings();
    }

    private void Theme_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender is not RadioButton rb || rb.IsChecked != true) return;
        string theme = ReferenceEquals(rb, LightRadio) ? "Light" : "Dark";
        if (AppState.Settings.Theme == theme) return;
        AppState.ApplyTheme(theme); // raises SettingsChanged → SyncFromSettings
        AppState.SaveSettings();
    }

    private void Threshold_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        int idx = ThresholdBox.SelectedIndex;
        if (idx < 0 || idx >= Thresholds.Length) return;
        if (AppState.Settings.TrayThresholdPercent == Thresholds[idx]) return;
        AppState.Settings.TrayThresholdPercent = Thresholds[idx];
        AppState.SaveSettings();
    }

    private void OpenData_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(Env.DataDir); } catch { }
        Env.OpenFolder(Env.DataDir);
    }

    private void OpenHistory_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(Env.HistoryDir); } catch { }
        Env.OpenFolder(Env.HistoryDir);
    }

    private void Admin_Click(object sender, RoutedEventArgs e)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            MessageDialog.Info(Window.GetWindow(this), "Could not restart", "ClearDrive could not determine its own executable path.");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            // The user dismissed the UAC prompt: stay open as a standard user.
        }
        catch (Exception ex)
        {
            MessageDialog.Info(Window.GetWindow(this), "Could not restart", ex.Message);
        }
    }
}
