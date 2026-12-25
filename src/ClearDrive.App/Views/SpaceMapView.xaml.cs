using System.Windows.Controls;
using ClearDrive.App.Controls;

namespace ClearDrive.App.Views;

public partial class SpaceMapView : UserControl, INavigable
{
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _busy;
    private int _seq;
    private string _currentPath = "";
    private FileIndex? _index;
    private SpaceLevel? _level;

    public SpaceMapView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_started) return;
            _started = true;
            string root = string.IsNullOrWhiteSpace(AppState.Settings.AnalyzeRoot) ? Env.SystemDriveRoot : AppState.Settings.AnalyzeRoot;
            if (!Directory.Exists(root)) root = Env.SystemDriveRoot;
            _ = AnalyzeAsync(root, forceRebuild: false);
        };
    }

    public void OnNavigated(object? arg)
    {
        if (arg is string path && Directory.Exists(path))
        {
            // The user asked for this folder; do not also auto-analyze the saved root on Loaded.
            _started = true;
            if (TryShowFromIndex(path)) return;
            _ = AnalyzeAsync(path, forceRebuild: false);
        }
    }

    /// <summary>Opens a folder directly from the current index when the index already covers it.</summary>
    private bool TryShowFromIndex(string path)
    {
        if (_busy || _index == null) return false;
        int node = _index.Find(path);
        if (node < 0 || !_index.IsDir(node)) return false;
        ShowNode(node);
        return true;
    }

    // ───────────────────────── building the index ─────────────────────────

    private async Task AnalyzeAsync(string dir, bool forceRebuild)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        int seq = ++_seq;

        _busy = true;
        _index = null;
        _level = null;
        _currentPath = dir;
        AppState.Settings.AnalyzeRoot = dir;
        AppState.SaveSettings();

        BusyOverlay.Visibility = Visibility.Visible;
        BusyTitle.Text = "Scanning…";
        BusyDetail.Text = dir;
        BusyBar.Value = 0;
        BusyPercent.Text = "";
        EngineText.Foreground = Ui.Res("TextMuted");
        EngineText.Text = "Building the disk index for " + dir + "…";
        Map.SetItems(Array.Empty<SpaceItem>(), OnItemClick);
        MapEmpty.Visibility = Visibility.Collapsed;
        BuildCrumbs(dir);
        BuildList(null);

        bool cancelled = false;
        var sw = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<IndexProgress>(p =>
            {
                if (seq != _seq) return;
                if (!string.IsNullOrEmpty(p.Phase)) BusyTitle.Text = p.Phase;
                BusyDetail.Text = string.IsNullOrEmpty(p.Detail) ? dir : p.Detail;
                BusyBar.Value = p.Percent < 0 ? 0 : Math.Clamp(p.Percent, 0, 100);
                BusyPercent.Text = p.Percent < 0 ? "" : $"{p.Percent:0} %";
            });
            var res = await IndexService.GetOrBuildAsync(dir, progress, ct, forceRebuild);
            if (ct.IsCancellationRequested || seq != _seq) return;

            sw.Stop();
            var index = res.Index;
            int node = index.Find(dir);
            if (node < 0 || !index.IsDir(node))
                throw new InvalidOperationException("This folder was not part of the scan result.");

            _index = index;
            bool reused = (DateTime.Now - index.BuiltAt).TotalMilliseconds > 1500;
            ShowEngineLine(res, sw.Elapsed, reused);
            ShowNode(node);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            if (seq != _seq) return;
            BusyOverlay.Visibility = Visibility.Collapsed;
            MapEmpty.Visibility = Visibility.Visible;
            MapEmptyTitle.Text = "Could not analyze this folder";
            MapEmptySub.Text = ex.Message;
            EngineText.Foreground = Ui.Res("Danger");
            EngineText.Text = "Analysis failed: " + ex.Message;
        }
        finally
        {
            if (seq == _seq)
            {
                _busy = false;
                if (!cancelled) BusyOverlay.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowEngineLine(IndexResult res, TimeSpan elapsed, bool reused)
    {
        var idx = res.Index;
        string when = reused
            ? $"using the scan from {(int)Math.Max(1, (DateTime.Now - idx.BuiltAt).TotalSeconds)} s ago"
            : $"scanned in {elapsed.TotalSeconds:0.0} s";
        string text = $"{idx.EngineDetail} · {when} · {Format.Count(idx.FilesOf(0))} files · {Format.Bytes(idx.AllocatedOf(0))}";
        if (!string.IsNullOrWhiteSpace(res.Note))
        {
            text += " · " + res.Note;
            EngineText.Foreground = Ui.Res("Warn");
        }
        else
        {
            EngineText.Foreground = Ui.Res("TextMuted");
        }
        EngineText.Text = text;
    }

    // ───────────────────────── showing a folder ─────────────────────────

    private void ShowNode(int node)
    {
        if (_index == null) return;
        string path = _index.PathOf(node);
        _currentPath = path;
        var level = _index.ToLevel(node);
        _level = level;
        BuildCrumbs(path);

        var children = level.Children.Where(c => c.Allocated > 0).ToList();
        Map.SetItems(children, OnItemClick);
        BuildList(children);
        MapEmpty.Visibility = children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (children.Count == 0)
        {
            MapEmptyTitle.Text = "Nothing to show here";
            MapEmptySub.Text = "This folder has no files (or they are cloud-only placeholders).";
        }
        ListSummary.Text = children.Count == 0
            ? "This folder is empty."
            : $"{children.Count} items · {Format.Bytes(level.TotalAllocated)} in total · {Format.Count(level.TotalFiles)} files";
    }

    private void BuildCrumbs(string dir)
    {
        Crumbs.Children.Clear();
        var parts = new List<(string label, string path)>();
        try
        {
            var full = Path.GetFullPath(dir);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                parts.Add((root.TrimEnd('\\'), root));
                string rest = full[root.Length..].TrimEnd('\\');
                string acc = root;
                foreach (var seg in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                {
                    acc = Path.Combine(acc, seg);
                    parts.Add((seg, acc));
                }
            }
        }
        catch { }

        for (int i = 0; i < parts.Count; i++)
        {
            bool last = i == parts.Count - 1;
            string path = parts[i].path;
            if (last)
            {
                Crumbs.Children.Add(new TextBlock
                {
                    Text = parts[i].label,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 8, 0),
                });
            }
            else
            {
                var b = new Button
                {
                    Style = (Style)FindResource("SmallButton"),
                    Content = parts[i].label,
                    Background = Brushes.Transparent,
                };
                b.Click += (_, _) =>
                {
                    if (TryShowFromIndex(path)) return;
                    _ = AnalyzeAsync(path, forceRebuild: false);
                };
                Crumbs.Children.Add(b);
                Crumbs.Children.Add(new TextBlock { Text = "›", Foreground = Ui.Res("TextFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) });
            }
        }
    }

    private void BuildList(List<SpaceItem>? children)
    {
        ChildList.Children.Clear();
        if (children == null)
        {
            ListSummary.Text = "Scanning…";
            return;
        }
        long total = Math.Max(1, _level?.TotalAllocated ?? children.Sum(c => c.Allocated));
        foreach (var c in children)
        {
            double pct = c.Allocated * 100.0 / total;
            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 7, 9, 7),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                Margin = new Thickness(0, 0, 0, 1),
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new TextBlock
            {
                Text = c.IsDir ? "\uE8B7" : "\uE8A5",
                FontFamily = (FontFamily)FindResource("IconFont"),
                FontSize = 12,
                Foreground = Ui.Res(c.IsDir ? "Accent" : "TextFaint"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0),
            };
            g.Children.Add(glyph);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            mid.Children.Add(new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
            var bar = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Ui.Res("Track"), Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            var fill = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Ui.Res("Accent"), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(2, Math.Min(220, pct * 2.2)) };
            var barGrid = new Grid { Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
            barGrid.Children.Add(bar);
            barGrid.Children.Add(fill);
            mid.Children.Add(barGrid);
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(new TextBlock { Text = Format.Bytes(c.Allocated), FontWeight = FontWeights.SemiBold, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right });
            right.Children.Add(new TextBlock { Text = $"{pct:0.#}%" + (c.IsDir && c.Files > 0 ? $" · {c.Files:N0} files" : ""), FontSize = 11, Foreground = Ui.Res("TextFaint"), HorizontalAlignment = HorizontalAlignment.Right });
            Grid.SetColumn(right, 2);
            g.Children.Add(right);

            border.Child = g;
            var item = c;
            border.ToolTip = $"{c.Path}\n{Format.Bytes(c.Allocated)}  ({pct:0.##}%)" + (c.CloudOnly > 0 ? $"\n{Format.Bytes(c.CloudOnly)} are cloud-only placeholders (not counted)" : "");
            border.MouseEnter += (_, _) => border.Background = Ui.Res("RowHover");
            border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
            border.MouseLeftButtonUp += (_, _) => OnItemClick(item);
            ChildList.Children.Add(border);
        }
    }

    private void OnItemClick(SpaceItem item)
    {
        if (item.Path.Length == 0) return;
        if (!item.IsDir)
        {
            Env.RevealInExplorer(item.Path);
            return;
        }
        if (TryShowFromIndex(item.Path)) return;
        _ = AnalyzeAsync(item.Path, forceRebuild: false);
    }

    private void Analyze_Click(object sender, RoutedEventArgs e) => _ = AnalyzeAsync(Env.SystemDriveRoot, forceRebuild: true);

    private void Choose_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder to map", InitialDirectory = Directory.Exists(_currentPath) ? _currentPath : Env.SystemDriveRoot };
        if (dlg.ShowDialog() != true) return;
        if (TryShowFromIndex(dlg.FolderName)) return;
        _ = AnalyzeAsync(dlg.FolderName, forceRebuild: false);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        _busy = false;
        BusyOverlay.Visibility = Visibility.Collapsed;
        EngineText.Foreground = Ui.Res("TextMuted");
        EngineText.Text = "Analysis cancelled — nothing was changed.";
        MapEmptyTitle.Text = "Analysis cancelled";
        MapEmptySub.Text = "Press Analyze this PC or Choose folder to map space again.";
        MapEmpty.Visibility = Visibility.Visible;
        Map.SetItems(Array.Empty<SpaceItem>(), OnItemClick);
        BuildList(new List<SpaceItem>());
    }
}
