using System.Windows.Media.Animation;
using ClearDrive.App.Services;

namespace ClearDrive.App.Dialogs;

/// <summary>
/// The update prompt. It pops in over the owner window, downloads the release the user
/// accepted, verifies it against the published SHA-256 checksum, then hands off to a
/// hidden helper that installs and reopens ClearDrive.
/// </summary>
public partial class UpdateDialog : Window
{
    private readonly UpdateInfo _info;
    private readonly bool _portable;
    private readonly bool _canAutoInstall;
    private bool _busy;
    private CancellationTokenSource? _cts;

    private UpdateDialog(UpdateInfo info)
    {
        InitializeComponent();
        _info = info;
        _portable = UpdateService.IsPortableCopy;
        _canAutoInstall = info.ChecksumsUrl.Length > 0 && (_portable ? info.HasPortable : info.HasInstaller);

        Title = $"ClearDrive {info.Version} update";
        TitleText.Text = $"ClearDrive {info.Version} is available";
        string notes = CleanNotes(info.Notes);
        NotesText.Text = notes.Length > 0 ? notes : "A newer version of ClearDrive is ready. It includes fixes and improvements.";

        string assetName = _portable ? info.PortableName : info.InstallerName;
        long assetSize = _portable ? info.PortableSize : info.InstallerSize;
        string size = assetSize > 0 ? $" ({Format.Bytes(assetSize)})" : "";
        InfoText.Text = _canAutoInstall
            ? (_portable
                ? $"Portable copy · downloads {assetName}{size}, verifies it against the release's published SHA-256 checksum, replaces ClearDrive.exe in this folder, then reopens by itself."
                : $"Installed copy · downloads {assetName}{size}, verifies it against the release's published SHA-256 checksum, installs quietly with your current shortcut and startup choices, then reopens by itself.")
            : "This release does not publish an automatic update for this copy, so ClearDrive will not download it for you. Open the release page to get it yourself.";

        ShowPrompt();
        Loaded += Window_Loaded;
    }

    public static void Show(Window? owner, UpdateInfo info)
    {
        var d = new UpdateDialog(info);
        if (owner != null) { d.Owner = owner; d.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        d.ShowDialog();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var dur = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, dur) { EasingFunction = ease });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, dur) { EasingFunction = ease });
        CardSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, new Duration(TimeSpan.FromMilliseconds(260))) { EasingFunction = ease });
    }

    // ───────────── states ─────────────

    private void ShowPrompt()
    {
        _busy = false;
        Progress.Value = 0;
        ProgressPanel.Visibility = Visibility.Collapsed;
        ErrorText.Visibility = Visibility.Collapsed;
        ReleaseButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        LaterButton.Content = "Later";
        LaterButton.Visibility = Visibility.Visible;
        InstallButton.Content = _canAutoInstall ? "Install now" : "Open release page";
        InstallButton.Visibility = Visibility.Visible;
        InstallButton.IsEnabled = true;
    }

    private void ShowDownloading()
    {
        Progress.Value = 0;
        ProgressPanel.Visibility = Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
        ReleaseButton.Visibility = Visibility.Collapsed;
        LaterButton.Visibility = Visibility.Collapsed;
        InstallButton.Visibility = Visibility.Collapsed;
        CancelButton.IsEnabled = true;
        CancelButton.Content = "Cancel download";
        CancelButton.Visibility = Visibility.Visible;
    }

    private void ShowError(string message)
    {
        _busy = false;
        ProgressPanel.Visibility = Visibility.Collapsed;
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        ReleaseButton.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Collapsed;
        LaterButton.Content = "Close";
        LaterButton.Visibility = Visibility.Visible;
        InstallButton.Content = "Try again";
        InstallButton.Visibility = Visibility.Visible;
    }

    // ───────────── actions ─────────────

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!_canAutoInstall)
        {
            OpenRelease();
            Close();
            return;
        }
        _ = RunInstallAsync();
    }

    private async Task RunInstallAsync()
    {
        _busy = true;
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        ShowDownloading();

        StatusText.Text = $"Downloading ClearDrive {_info.Version}…";
        ProgressText.Text = "Starting download";
        double expected = _portable ? _info.PortableSize : _info.InstallerSize;
        var progress = new Progress<double>(f =>
        {
            double ratio = Math.Clamp(f, 0, 1);
            Progress.Value = ratio * 100;
            string pct = $"{ratio * 100:0}%";
            ProgressText.Text = expected > 1000 ? $"{pct} · {Format.Bytes((long)(ratio * expected))} of {Format.Bytes((long)expected)}" : pct;
        });

        try
        {
            string file = await UpdateService.PrepareAsync(_info, progress, ct);
            StatusText.Text = "Download verified. Preparing the update…";
            Progress.Value = 100;
            ProgressText.Text = "SHA-256 checksum matched";

            string staged = file;
            if (_portable)
            {
                string zip = file;
                ProgressText.Text = "Extracting update";
                staged = await Task.Run(() => UpdateService.ExtractPortable(zip, _info.Version), ct);
            }

            StatusText.Text = "Installing… ClearDrive will close and reopen by itself.";
            ProgressText.Text = _portable ? "Ready to restart" : "Starting the installer";
            await Task.Delay(500, ct);

            UpdateService.LaunchInstaller(_info, staged);
            _busy = false;
            App.ExitForUpdate();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            ShowPrompt();
        }
        catch (Exception ex)
        {
            ShowError(UpdateService.Describe(ex));
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) return;
        CancelButton.IsEnabled = false;
        CancelButton.Content = "Cancelling…";
        StatusText.Text = "Cancelling the download…";
        _cts?.Cancel();
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Close();
    }

    private void Release_Click(object sender, RoutedEventArgs e) => OpenRelease();

    private void OpenRelease()
    {
        try
        {
            string url = _info.ReleaseUrl.Length > 0 ? _info.ReleaseUrl : Updates.ReleasePage;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { /* the URL is also visible in the release page address */ }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing mid-download would leave the partial file behind with no way to cancel cleanly.
        if (_busy && !App.Exiting)
        {
            e.Cancel = true;
            return;
        }
        _cts?.Cancel();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _cts?.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Turns the short GitHub release markdown into readable plain lines.</summary>
    private static string CleanNotes(string notes)
    {
        if (string.IsNullOrWhiteSpace(notes)) return "";
        var lines = notes.Replace("\r\n", "\n").Split('\n');
        var kept = new List<string>();
        foreach (var raw in lines)
        {
            string line = raw.TrimEnd();
            string trimmed = line.TrimStart();
            if (trimmed == "---" || trimmed.StartsWith("<!--", StringComparison.Ordinal)) continue;
            int hashes = 0;
            while (hashes < trimmed.Length && trimmed[hashes] == '#') hashes++;
            if (hashes > 0 && hashes < trimmed.Length && trimmed[hashes] == ' ') line = trimmed[(hashes + 1)..];
            line = line.Replace("**", "").Replace("`", "");
            kept.Add(line);
        }
        string result = string.Join("\n", kept).Trim();
        while (result.Contains("\n\n\n", StringComparison.Ordinal)) result = result.Replace("\n\n\n", "\n\n");
        return result.Length > 1600 ? result[..1600].TrimEnd() + "…" : result;
    }
}
