using ClearDrive.App.Dialogs;

namespace ClearDrive.App.Views;

public partial class DuplicatesView : UserControl, INavigable
{
    private static readonly int[] MinMb = { 1, 5, 10, 25, 100, 500 };
    private const string DefaultHint = "ClearDrive ticks every copy except the one suggested to keep (marked on each group), so at least one copy always stays. Check the suggestion before moving anything.";
    private const string ShowHint = "These groups come from installed software or app data. Nothing in them is ticked until you tick it yourself — moving a file a program needs can stop that program working.";

    private readonly List<DupGroupVm> _all = new();
    private readonly ObservableCollection<DupGroupVm> _groups = new();
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _ready;
    private bool _showHidden;
    private bool _searched;
    private string _root = "";
    private string _engine = "";
    private string _engineNote = "";
    private double _seconds;

    public DuplicatesView()
    {
        InitializeComponent();
        GroupList.ItemsSource = _groups;
        RootBox.Text = PickRoot(AppState.Settings.DupRoot);
        int idx = Array.IndexOf(MinMb, AppState.Settings.DuplicatesMinMb);
        MinBox.SelectedIndex = idx >= 0 ? idx : 0;
        _ready = true;
    }

    public void OnNavigated(object? arg) { /* searches are started by the user, never on arrival */ }

    private static string PickRoot(string? saved) =>
        !string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved) ? saved : Env.SystemDriveRoot;

    private static string Groups(int n) => n == 1 ? "1 group" : $"{n} groups";

    // ───────────────────────── scanning ─────────────────────────

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        if (_busy) return;
        string root = RootBox.Text.Trim().Trim('"');
        var owner = Window.GetWindow(this);
        if (root.Length == 0 || !Directory.Exists(root))
        {
            MessageDialog.Info(owner, "Folder not found", $"\"{root}\" is not a folder ClearDrive can read. Pick a drive or folder and try again.");
            return;
        }

        int mb = MinMb[Math.Max(0, Math.Min(MinMb.Length - 1, MinBox.SelectedIndex))];
        long minBytes = mb * 1024L * 1024L;

        AppState.Settings.DupRoot = root;
        AppState.Settings.DuplicatesMinMb = mb;
        AppState.SaveSettings();

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _busy = true;
        ScanButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        ProgressPanel.Visibility = Visibility.Visible;
        ScanBar.Maximum = 100;
        ScanBar.Value = 0;
        StatusText.Text = "Building the disk index…";
        EmptyState.Visibility = Visibility.Collapsed;
        ClearResults();
        SummaryText.Text = "Searching…";
        SetHint(DefaultHint, warn: false);
        var sw = Stopwatch.StartNew();

        bool cancelled = false;
        try
        {
            var indexProgress = new Progress<IndexProgress>(p =>
            {
                if (ct.IsCancellationRequested) return;
                ScanBar.Value = p.Percent < 0 ? 0 : Math.Clamp(p.Percent, 0, 100);
                StatusText.Text = string.IsNullOrEmpty(p.Phase)
                    ? "Scanning…"
                    : p.Phase + (string.IsNullOrEmpty(p.Detail) ? "…" : " · " + p.Detail);
                SummaryText.Text = $"Searching {root}… {p.Phase}";
            });
            var res = await IndexService.GetOrBuildAsync(root, indexProgress, ct);
            if (ct.IsCancellationRequested) { cancelled = true; return; }

            var index = res.Index;
            int start = index.Find(root);
            if (start < 0 || !index.IsDir(start))
                throw new InvalidOperationException("This folder was not part of the scan result.");

            ScanBar.Maximum = 1;
            ScanBar.Value = 0;
            StatusText.Text = "Comparing files…";
            var progress = new Progress<DuplicateProgress>(p =>
            {
                if (ct.IsCancellationRequested) return;
                if (p.Total <= 0)
                {
                    ScanBar.Maximum = 1;
                    ScanBar.Value = 0;
                    StatusText.Text = $"{p.Stage}…";
                }
                else
                {
                    ScanBar.Maximum = p.Total;
                    ScanBar.Value = p.Done;
                    StatusText.Text = $"{p.Stage}… {Format.Count(p.Done)} of {Format.Count(p.Total)}";
                }
                SummaryText.Text = $"Searching {root}… {p.Stage}";
            });
            var found = await Duplicates.FindInIndexAsync(index, minBytes, progress, ct, start);
            if (ct.IsCancellationRequested) { cancelled = true; return; }

            sw.Stop();
            _root = root;
            _engine = index.EngineDetail;
            _engineNote = res.Note ?? "";
            _seconds = sw.Elapsed.TotalSeconds;
            _searched = true;

            foreach (var g in found)
                _all.Add(new DupGroupVm(g, DupSense.IsHiddenGroup(g.Files), OnRowChanged, OnVeto));
            RebuildVisible();
            UpdateSummary();
            if (_all.Count == 0)
            {
                EmptyTitle.Text = "No duplicates here";
                EmptySub.Text = $"Nothing in {root} has an identical copy of {Format.Bytes(minBytes)} or larger. Try a smaller minimum size or a different folder.";
                EmptyState.Visibility = Visibility.Visible;
            }
            SetHint(_showHidden && _all.Any(g => g.Hidden) ? ShowHint : DefaultHint, warn: false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            SummaryText.Text = "Search failed.";
            MessageDialog.Info(owner, "Could not search this folder", ex.Message);
        }
        finally
        {
            _busy = false;
            ScanButton.IsEnabled = true;
            CancelButton.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Collapsed;
            if (cancelled)
            {
                SummaryText.Text = "Search cancelled — nothing was changed.";
                if (_groups.Count == 0)
                {
                    EmptyTitle.Text = "Search cancelled";
                    EmptySub.Text = "Nothing was changed. Press Find duplicates to search again.";
                    EmptyState.Visibility = Visibility.Visible;
                }
            }
            UpdateTally();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        string cur = RootBox.Text.Trim();
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose a folder to search for duplicates",
            InitialDirectory = Directory.Exists(cur) ? cur : Env.SystemDriveRoot,
        };
        if (dlg.ShowDialog() == true) RootBox.Text = dlg.FolderName;
    }

    // ───────────────────────── showing / hiding groups ─────────────────────────

    private void ClearResults()
    {
        _all.Clear();
        _groups.Clear();
        _showHidden = false;
        _searched = false;
        RefreshHiddenCheck();
        UpdateTally();
    }

    /// <summary>Rebuilds the visible group list from _all according to the hidden-groups toggle.</summary>
    private void RebuildVisible()
    {
        _groups.Clear();
        foreach (var g in _all)
            if (_showHidden || !g.Hidden) _groups.Add(g);
        RefreshHiddenCheck();

        if (!_searched) return;
        if (_all.Count == 0)
        {
            // The scan code and the recycle handler write their own empty-state text.
            return;
        }
        if (_groups.Count == 0)
        {
            int hidden = _all.Count(g => g.Hidden);
            EmptyTitle.Text = "Nothing to show in your own files";
            EmptySub.Text = $"All {Groups(hidden)} found belong to installed software or app data. Tick the box above the list to review them.";
            EmptyState.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyState.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshHiddenCheck()
    {
        int hidden = _all.Count(g => g.Hidden);
        bool wasReady = _ready;
        _ready = false;
        if (hidden == 0)
        {
            HiddenCheck.IsChecked = false;
            HiddenCheck.Visibility = Visibility.Collapsed;
            _showHidden = false;
        }
        else
        {
            HiddenCheck.Visibility = Visibility.Visible;
            HiddenCheck.IsChecked = _showHidden;
            HiddenCheck.Content = _showHidden
                ? $"Hide {Groups(hidden)} from installed software or app data"
                : $"Show {Groups(hidden)} from installed software or app data (hidden — nothing in them is ticked)";
        }
        _ready = wasReady;
    }

    private void Hidden_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool show = HiddenCheck.IsChecked == true;
        if (show == _showHidden) return;
        _showHidden = show;
        if (!show)
        {
            // Hiding a group must never leave ticked copies behind where the user cannot see them.
            foreach (var g in _all)
                if (g.Hidden)
                    foreach (var r in g.Files) r.SetRecycledSilently(false);
        }
        RebuildVisible();
        UpdateSummary();
        UpdateTally();
        bool hiddenShown = _showHidden && _all.Any(g => g.Hidden);
        SetHint(hiddenShown ? ShowHint : DefaultHint, warn: false);
    }

    private void UpdateSummary()
    {
        if (!_searched) return;
        if (_all.Count == 0)
        {
            SummaryText.Text = $"No duplicate files in {_root} · searched in {_seconds:0.0} s · Index: {_engine}" + NoteSuffix();
            return;
        }
        int userGroups = _all.Count(g => !g.Hidden);
        int hiddenGroups = _all.Count(g => g.Hidden);
        long userBytes = _all.Where(g => !g.Hidden).Sum(g => g.WastedBytes);
        long hiddenBytes = _all.Where(g => g.Hidden).Sum(g => g.WastedBytes);

        string text;
        if (userGroups == 0 && !_showHidden)
            text = $"{Groups(hiddenGroups)} only, all from installed software or app data ({Format.Bytes(hiddenBytes)} recoverable, hidden)";
        else
        {
            text = $"{Groups(userGroups)} · {Format.Bytes(userBytes)} recoverable";
            if (hiddenGroups > 0)
                text += _showHidden
                    ? $" · {hiddenGroups} more from installed software or app data ({Format.Bytes(hiddenBytes)}, shown)"
                    : $" · {hiddenGroups} more from installed software or app data (hidden)";
        }
        SummaryText.Text = text + $" · searched in {_seconds:0.0} s · Index: {_engine}" + NoteSuffix();
    }

    private string NoteSuffix() => string.IsNullOrWhiteSpace(_engineNote) ? "" : $" · {_engineNote}";

    // ───────────────────────── tally / hints ─────────────────────────

    private void OnRowChanged()
    {
        UpdateTally();
        if (HintText.Text != DefaultHint) SetHint(DefaultHint, warn: false);
    }

    private void OnVeto()
    {
        SetHint("At least one copy of each file has to stay. Untick another copy in this group first, then tick this one.", warn: true);
    }

    private void SetHint(string text, bool warn)
    {
        HintText.Text = text;
        HintText.Foreground = warn ? Ui.Res("Warn") : Ui.Res("TextMuted");
    }

    private IEnumerable<DupRow> TickedRows() =>
        _groups.SelectMany(g => g.Files).Where(r => r.IsRecycled);

    private void UpdateTally()
    {
        int count = 0;
        long bytes = 0;
        foreach (var g in _groups)
            foreach (var r in g.Files)
                if (r.IsRecycled) { count++; bytes += r.File.Allocated; }

        RecycleButton.Content = count == 0 ? "Move ticked to Recycle Bin" : $"Move {count} to Recycle Bin · {Format.Bytes(bytes)}";
        RecycleButton.IsEnabled = count > 0 && !_busy;
    }

    // ───────────────────────── recycling ─────────────────────────

    private void Recycle_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        // Only copies the user can currently see and ticked in the visible list.
        var picked = _groups.SelectMany(g => g.Files.Where(r => r.IsRecycled)).ToList();
        if (picked.Count == 0) return;
        long bytes = picked.Sum(r => r.File.Allocated);
        var owner = Window.GetWindow(this);
        bool anyHidden = _groups.Any(g => g.Hidden && g.Files.Any(r => r.IsRecycled));

        string body =
            $"This moves {picked.Count} ticked cop{(picked.Count == 1 ? "y" : "ies")} ({Format.Bytes(bytes)}) to the Recycle Bin. " +
            "The unticked copy of each file stays exactly where it is.\n\n" +
            "Space is only freed once you empty the Recycle Bin. ClearDrive verified the contents are identical and suggested which copy to keep, " +
            "but only you know which copy you want — if a file matters, open it before recycling.";
        if (anyHidden)
            body += "\n\nWARNING: some ticked copies belong to installed software or app data. Moving a file a program needs can stop that program working " +
                    "or stop it updating properly. Only move these if you are sure.";

        bool ok = MessageDialog.Confirm(owner,
            $"Move {picked.Count} duplicate{(picked.Count == 1 ? "" : "s")} to the Recycle Bin?",
            body, "Move to Recycle Bin", "Cancel", danger: anyHidden);
        if (!ok) return;

        int moved = 0;
        var failed = new List<string>();
        foreach (var r in picked)
        {
            if (RecycleBin.Send(r.File.Path)) moved++;
            else failed.Add(r.File.Path);
        }
        // A file that could not be moved stays ticked; make sure the tick state matches reality.
        foreach (var r in picked)
            if (File.Exists(r.File.Path)) r.SetRecycledSilently(true);

        // Drop recycled rows from their groups; a group left with fewer than two copies is solved.
        foreach (var g in _all.ToList())
        {
            foreach (var r in g.Files.Where(r => !File.Exists(r.File.Path)).ToList())
                g.Files.Remove(r);
            if (g.Files.Count < 2) _all.Remove(g);
            else g.RefreshTitle();
        }

        RebuildVisible();
        UpdateSummary();
        UpdateTally();

        if (_all.Count == 0)
        {
            SummaryText.Text = moved == 0 ? "Nothing was moved." : "All duplicates handled. Empty the Recycle Bin to actually free the space.";
            EmptyTitle.Text = "All handled";
            EmptySub.Text = moved == 0 ? "No files were moved." : $"{moved} file{(moved == 1 ? "" : "s")} moved to the Recycle Bin. Empty it to free the space.";
            EmptyState.Visibility = Visibility.Visible;
            SetHint(DefaultHint, warn: false);
        }
        else if (failed.Count > 0)
        {
            SetHint($"{moved} moved, {failed.Count} could not be moved (open in another program or blocked by Windows). They stay ticked so you can retry.", warn: true);
        }
        else
        {
            SetHint($"{moved} file{(moved == 1 ? "" : "s")} moved to the Recycle Bin. Empty it to free the space.", warn: false);
        }

        if (moved > 0) AppState.RaiseDriveChanged();
    }
}

/// <summary>One copy inside a duplicate group; IsRecycled = "move this copy to the Recycle Bin".</summary>
public sealed class DupRow : INotifyPropertyChanged
{
    private bool _recycled;
    private readonly DupGroupVm _group;

    public DupRow(DuplicateFile file, DupGroupVm group, bool suggestedKeep)
    {
        File = file;
        _group = group;
        IsSuggestedKeep = suggestedKeep;
    }

    public DuplicateFile File { get; }
    public bool IsSuggestedKeep { get; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Changed;

    public string Name => File.Name;
    public string Folder => File.Folder;
    public string SizeText => Format.Bytes(File.Allocated);
    public string ModifiedText => Format.When(File.LastWrite);
    public Visibility KeepVisibility => IsSuggestedKeep ? Visibility.Visible : Visibility.Collapsed;

    public bool IsRecycled
    {
        get => _recycled;
        set
        {
            if (_recycled == value) return;
            if (value && _group.Files.Count(x => x.IsRecycled) >= _group.Files.Count - 1)
            {
                // Never let a group lose every copy. Snap the checkbox back and tell the user why.
                _group.Reject();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRecycled)));
                return;
            }
            _recycled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRecycled)));
            Changed?.Invoke();
        }
    }

    /// <summary>Sets the tick without the veto check, the tally refresh or the "changed" callback.</summary>
    public void SetRecycledSilently(bool value)
    {
        if (_recycled == value) return;
        _recycled = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRecycled)));
    }
}

/// <summary>A group of identical files with a title that follows its remaining copies.</summary>
public sealed class DupGroupVm : INotifyPropertyChanged
{
    private readonly Action _onChanged;
    private readonly Action _onVeto;

    public long Size { get; }
    public bool Hidden { get; }
    public ObservableCollection<DupRow> Files { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    public DupGroupVm(DuplicateGroup g, bool hidden, Action onChanged, Action onVeto)
    {
        _onChanged = onChanged;
        _onVeto = onVeto;
        Hidden = hidden;
        Size = g.Size;

        int keepIdx = DupSense.SuggestedKeep(g.Files);
        DateTime newest = DateTime.MinValue;
        foreach (var f in g.Files) if (f.LastWrite > newest) newest = f.LastWrite;

        var rows = new List<DupRow>();
        for (int i = 0; i < g.Files.Count; i++)
        {
            var r = new DupRow(g.Files[i], this, i == keepIdx);
            r.Changed += () => _onChanged();
            rows.Add(r);
            Files.Add(r);
        }

        if (keepIdx >= 0)
        {
            var keep = g.Files[keepIdx];
            var reasons = DupSense.Explain(keep.Path, keep.LastWrite, newest);
            WhyText = "Suggested to keep because it is " + (reasons.Count > 0 ? string.Join(", ", reasons) : "the shortest path") + ".";
        }
        else
        {
            WhyText = "Suggested to keep because it is the shortest path.";
        }

        // User content: tick every copy except the suggested one. Software / app-data groups
        // start completely unticked — those only move when the user chooses to show and tick them.
        if (!hidden)
            foreach (var r in rows)
                if (!r.IsSuggestedKeep) r.SetRecycledSilently(true);
    }

    public Visibility HiddenVisibility => Hidden ? Visibility.Visible : Visibility.Collapsed;
    public string WhyText { get; }

    public long WastedBytes => Size * Math.Max(0, Files.Count - 1);

    public string Title =>
        $"{Files.Count} {(Files.Count == 1 ? "copy" : "copies")} · {Format.Bytes(Size)} each · {Format.Bytes(WastedBytes)} recoverable";

    public void Reject() => _onVeto();

    public void RefreshTitle() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
}
