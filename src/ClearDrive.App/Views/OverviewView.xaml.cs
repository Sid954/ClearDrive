using System.Windows.Media;
using System.Windows.Threading;

namespace ClearDrive.App.Views;

public partial class OverviewView : UserControl, INavigable
{
    private bool _loaded;
    private readonly DispatcherTimer _timer;

    public OverviewView()
    {
        InitializeComponent();
        Loaded += (_, _) => { _loaded = true; Refresh(); RefreshAutomation(); };
        Unloaded += (_, _) => _loaded = false;
        AppState.DriveChanged += OnDriveChanged;
        AppState.ScanFinished += _ => Dispatcher.Invoke(Refresh);
        AppState.SettingsChanged += () => Dispatcher.Invoke(Refresh);

        // Keep free space live while the window sits open on this page.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) => { if (_loaded && IsVisible) Refresh(); };
        _timer.Start();
    }

    public void OnNavigated(object? arg) => Refresh();

    private void OnDriveChanged()
    {
        if (!IsDisposed) Dispatcher.Invoke(Refresh);
    }

    private bool IsDisposed => !IsLoaded && !_loaded;

    public void Refresh()
    {
        var root = Env.SystemDriveRoot;
        var (total, free) = AppState.Space();
        long used = Math.Max(0, total - free);
        double freeFrac = total > 0 ? free / (double)total : 0;
        double freePct = freeFrac * 100;

        string letter = root.TrimEnd('\\');
        string label = "";
        try { label = new DriveInfo(root).VolumeLabel; } catch { }
        DriveTitle.Text = $"{(string.IsNullOrWhiteSpace(label) ? "Local Disk" : label)} ({letter})";

        Brush status = freePct < 10 ? Ui.Res("Danger") : freePct < 20 ? Ui.Res("Warn") : Ui.Res("Success");
        Ring.Value = freeFrac;
        Ring.RingBrush = status;
        Ring.TrackBrush = Ui.Res("RingTrack");
        FreePctText.Text = total > 0 ? $"{freePct:0}%" : "—";

        FreeText.Text = Format.Bytes(free);
        FreeText.Foreground = status;
        FreeSubText.Text = freePct < 10 ? "Critically low" : freePct < 20 ? "Getting low" : "Healthy headroom";
        UsedText.Text = Format.Bytes(used);
        UsedSubText.Text = total > 0 ? $"{used * 100.0 / total:0}% of the drive" : "";
        TotalText.Text = Format.Bytes(total);
        TotalSubText.Text = "Allocated by Windows";

        RefreshScanInfo();
        RefreshLastClean();
    }

    private void RefreshScanInfo()
    {
        if (AppState.LastResults.Count == 0)
        {
            LastScanText.Text = AppState.IsScanning
                ? "Scanning… results will appear here when it finishes."
                : "No scan in this session yet — press Scan now to see what can be freed.";
            ScanBreakdown.Children.Clear();
            ScanBreakdown.Children.Add(new TextBlock { Text = "Run a scan to see how much each tier could free.", Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap });
            return;
        }

        var results = AppState.LastResults;
        LastScanText.Text = AppState.LastScanAt is { } at
            ? $"Last scan {Format.When(at)} · {results.Count} categories checked · {Format.Bytes(results.Sum(r => r.AllocatedBytes))} found in total."
            : $"Last scan found {Format.Bytes(results.Sum(r => r.AllocatedBytes))}.";

        ScanBreakdown.Children.Clear();
        long Sum(int tier) => results.Where(r => r.Rule.Tier == tier && r.Rule.Deletable).Sum(r => r.AllocatedBytes);
        ScanBreakdown.Children.Add(TierRow(1, "Safe · pre-selected", Sum(1)));
        ScanBreakdown.Children.Add(TierRow(2, "Deep · your call", Sum(2)));
        ScanBreakdown.Children.Add(TierRow(3, "Extreme · read warnings", Sum(3)));
    }

    private static Grid TierRow(int tier, string label, long bytes)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse { Width = 8, Height = 8, Fill = Ui.TierBrush(tier), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
        g.Children.Add(dot);
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var val = new TextBlock { Text = Format.Bytes(bytes), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(val, 2);
        g.Children.Add(val);
        return g;
    }

    private void RefreshLastClean()
    {
        var last = History.List(1).FirstOrDefault();
        if (last == null)
        {
            LastCleanFreed.Text = "—";
            LastCleanSub.Text = "No cleanups recorded yet.";
            LastCleanNote.Text = "Cleanups you run are logged on this PC only, so you can always see what was removed.";
            return;
        }

        LastCleanFreed.Text = last.DryRun ? "Dry run" : Format.Bytes(last.FreedVerified);
        LastCleanSub.Text = $"{Format.When(last.Started.LocalDateTime)} · {last.Outcomes.Count} categor{(last.Outcomes.Count == 1 ? "y" : "ies")} · {Format.Count(last.DeletedCount)} {(last.DeletedCount == 1 ? "file" : "files")} removed";
        var notes = new List<string>();
        if (last.DryRun) notes.Add("This was a dry run — nothing was deleted.");
        if (last.UsedRecycleBin) notes.Add("Items went to the Recycle Bin; space frees when it is emptied.");
        if (last.SkippedCount > 0) notes.Add($"{last.SkippedCount} files were in use and skipped.");
        if (last.DryRun == false && last.FreedByRules > 0)
            notes.Add($"Measured per category: {Format.Bytes(last.FreedByRules)}. Verified free-space gain: {Format.Bytes(last.FreedVerified)}.");
        LastCleanNote.Text = string.Join(" ", notes);
    }

    private async void RefreshAutomation()
    {
        bool admin = Env.IsAdmin;
        AdminDot.Background = admin ? Ui.Res("Success") : Ui.Res("TextFaint");
        AdminText.Text = admin ? "Running as administrator" : "Running as a standard user";

        var (weekly, weeklyInfo) = await Task.Run(() => Automation.QueryTask(Automation.WeeklyTaskName));
        var (watcher, _) = await Task.Run(() => Automation.QueryTask(Automation.WatcherTaskName));

        WeeklyDot.Background = weekly ? Ui.Res("Success") : Ui.Res("TextFaint");
        WeeklyText.Text = weekly
            ? "Weekly Safe cleanup: on" + (weeklyInfo.Replace("Next Run Time:", "").Trim() is { Length: > 0 } next ? $" · next {next}" : "")
            : "Weekly Safe cleanup: off";

        WatcherDot.Background = watcher ? Ui.Res("Success") : Ui.Res("TextFaint");
        WatcherText.Text = watcher ? "Low-space watcher: on at sign-in" : "Low-space watcher: off";
    }

    private void ScanNow_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("clean", "scan");
    private void GoMap_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("map");
    private void GoLarge_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("large");
    private void GoClean_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("clean");
    private void GoActivity_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("activity");
    private void GoTools_Click(object sender, RoutedEventArgs e) => MainWindow.Current?.Navigate("tools");
}
