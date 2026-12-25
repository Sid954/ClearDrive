using ClearDrive.App.Dialogs;

namespace ClearDrive.App.Views;

public partial class LargeFilesView : UserControl, INavigable
{
    private readonly ObservableCollection<BigFile> _items = new();
    private readonly int[] _minMb = { 50, 100, 250, 500, 1024, 2048 };
    private CancellationTokenSource? _cts;
    private bool _busy;

    public LargeFilesView()
    {
        InitializeComponent();
        List.ItemsSource = _items;
        RootBox.Text = PickRoot(AppState.Settings.LargeRoot);
        int idx = Array.IndexOf(_minMb, AppState.Settings.LargeFilesMinMb);
        MinBox.SelectedIndex = idx >= 0 ? idx : 1;
    }

    public void OnNavigated(object? arg) { /* searches are started by the user, never on arrival */ }

    private static string PickRoot(string? saved)
    {
        if (!string.IsNullOrWhiteSpace(saved) && Directory.Exists(saved)) return saved;
        return Env.SystemDriveRoot;
    }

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

        int mb = _minMb[Math.Max(0, Math.Min(_minMb.Length - 1, MinBox.SelectedIndex))];
        long minBytes = mb * 1024L * 1024L;

        AppState.Settings.LargeRoot = root;
        AppState.Settings.LargeFilesMinMb = mb;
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
        SummaryText.Text = "Scanning…";
        _items.Clear();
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
            });
            var res = await IndexService.GetOrBuildAsync(root, indexProgress, ct);
            if (ct.IsCancellationRequested) { cancelled = true; return; }

            var index = res.Index;
            int start = index.Find(root);
            if (start < 0 || !index.IsDir(start))
                throw new InvalidOperationException("This folder was not part of the scan result.");

            ScanBar.Value = 100;
            StatusText.Text = $"Looking for files of {Format.Bytes(minBytes)} or more…";
            SummaryText.Text = $"Found {Format.Count(0)} files so far…";
            var findProgress = new Progress<BigFileProgress>(p =>
            {
                if (ct.IsCancellationRequested) return;
                StatusText.Text = $"Found {Format.Count(p.FoundCount)} files ≥ {Format.Bytes(minBytes)} so far ({Format.Bytes(p.FoundBytes)})" +
                                  (p.CurrentDir.Length > 0 ? " · " + p.CurrentDir : "");
                SummaryText.Text = $"Found {Format.Count(p.FoundCount)} files so far · {Format.Bytes(p.FoundBytes)}";
            });
            var found = await BigFiles.FindInIndexAsync(index, minBytes, findProgress, ct, start);
            if (ct.IsCancellationRequested) { cancelled = true; return; }

            sw.Stop();
            foreach (var f in found) _items.Add(f);
            long total = found.Sum(f => f.Allocated);
            string engine = $"Index: {index.EngineDetail}";
            if (!string.IsNullOrWhiteSpace(res.Note)) engine += " (" + res.Note + ")";
            SummaryText.Text = found.Count == 0
                ? $"No files of {Format.Bytes(minBytes)} or more in {root}. {engine}"
                : $"{Format.Count(found.Count)} files of {Format.Bytes(minBytes)} or more · {Format.Bytes(total)} in total · searched in {sw.Elapsed.TotalSeconds:0.0} s · {engine}";
            if (found.Count == 0)
            {
                EmptyTitle.Text = "No large files here";
                EmptySub.Text = $"Nothing in {root} is {Format.Bytes(minBytes)} or larger. Try a smaller minimum size or a different folder.";
                EmptyState.Visibility = Visibility.Visible;
            }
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
                if (_items.Count == 0)
                {
                    EmptyTitle.Text = "Search cancelled";
                    EmptySub.Text = "Nothing was changed. Press Find large files to search again.";
                    EmptyState.Visibility = Visibility.Visible;
                }
            }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        string cur = RootBox.Text.Trim();
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose a folder to search",
            InitialDirectory = Directory.Exists(cur) ? cur : Env.SystemDriveRoot,
        };
        if (dlg.ShowDialog() == true) RootBox.Text = dlg.FolderName;
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BigFile f) Env.RevealInExplorer(f.Path);
    }

    private void Recycle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BigFile f) return;
        var owner = Window.GetWindow(this);
        bool ok = MessageDialog.Confirm(owner, "Move this file to the Recycle Bin?",
            $"{f.Path}\n\n{Format.Bytes(f.Allocated)} · last changed {f.ModifiedText}\n\n" +
            "WARNING: a large file is often part of an installed program or of Windows itself. Moving a file that belongs to a program or to Windows " +
            "can stop that program working, block its updates, or break Windows features — only move files you recognise.\n\n" +
            "The file goes to the Recycle Bin, so you can restore it from there if you change your mind. " +
            "Space is only freed once you empty the Recycle Bin.",
            "Move to Recycle Bin", "Cancel", danger: true);
        if (!ok) return;

        if (!RecycleBin.Send(f.Path))
        {
            MessageDialog.Info(owner, "Could not move the file",
                "Windows refused to move this file to the Recycle Bin. It may be open in another program, or too large for the Recycle Bin on this drive.");
            return;
        }

        _items.Remove(f);
        SummaryText.Text = _items.Count == 0
            ? "All listed files were moved to the Recycle Bin. Empty it to actually free the space."
            : $"{_items.Count} files remaining · {Format.Bytes(_items.Sum(x => x.Allocated))} in total";
        AppState.RaiseDriveChanged();
    }
}
