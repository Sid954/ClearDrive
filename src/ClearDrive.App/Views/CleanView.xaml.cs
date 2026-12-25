using System.Collections;
using System.Windows.Automation;
using ClearDrive.App.Dialogs;

namespace ClearDrive.App.Views;

public partial class CleanView : UserControl, INavigable
{
    private readonly ObservableCollection<ResultRow> _rows = new();
    private readonly ICollectionView _view;
    private bool _ready;
    private bool _busy;
    private bool _pendingScan;
    private int _tierFilter = 1; // Safe is the default view; the XAML checks SegSafe before _ready is set.
    private int _sortIndex;
    private ResultRow? _detailRow;
    private bool _showAllPaths;
    private TextBlock? _metaText;
    private TextBlock? _pathsSummary;
    private readonly List<(MatchedPath Path, CheckBox? Check, TextBlock PathText, TextBlock SizeText)> _matchVisuals = new();
    private const int PathPreviewCount = 5;

    public CleanView()
    {
        InitializeComponent();
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = FilterRow;
        ResultsList.ItemsSource = _view;
        ApplySort();
        GroupCheck.IsChecked = AppState.Settings.GroupByCategory;
        ApplyGrouping();
        ShowDetail(null);

        AppState.ScanProgressed += OnScanProgress;
        AppState.ScanFinished += OnScanFinished;
        AppState.SettingsChanged += OnSettingsChanged;
        Loaded += OnLoaded;
        _ready = true;
    }

    public void OnNavigated(object? arg)
    {
        if (arg as string == "scan") _pendingScan = true;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_pendingScan)
        {
            _pendingScan = false;
            _ = ScanAsync();
        }
        else if (_rows.Count == 0 && AppState.LastResults.Count > 0)
        {
            Populate(AppState.LastResults);
        }
        else if (_rows.Count == 0 && !AppState.IsScanning)
        {
            _ = ScanAsync();
        }
        if (AppState.IsScanning)
        {
            ProgressPanel.Visibility = Visibility.Visible;
            ScanButton.IsEnabled = false;
        }
    }

    private void OnSettingsChanged()
    {
        if (!_ready) return;
        bool want = AppState.Settings.GroupByCategory;
        if (GroupCheck.IsChecked != want)
        {
            GroupCheck.IsChecked = want; // triggers Group_Changed → ApplyGrouping
        }
    }

    // ───────────────────────── scanning ─────────────────────────

    private async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        ScanButton.IsEnabled = false;
        CleanButton.IsEnabled = false;
        _rows.Clear();
        UpdateFooter();
        ScanProgressBar.Value = 0;
        ScanProgressBar.Maximum = 1;
        ScanStatus.Text = "Starting scan…";
        ProgressPanel.Visibility = Visibility.Visible;
        SubText.Text = "Scanning… every file is counted once, even when categories overlap.";
        try
        {
            await AppState.RunScanAsync();
        }
        catch (Exception ex)
        {
            ScanStatus.Text = "Scan failed: " + ex.Message;
        }
        finally
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            ScanButton.IsEnabled = true;
            _busy = false;
            UpdateFooter();
        }
    }

    private void OnScanProgress(ScanProgress p)
    {
        ScanProgressBar.Maximum = Math.Max(1, p.Total);
        ScanProgressBar.Value = p.Done;
        ScanStatus.Text = p.Completed != null
            ? $"Checked {p.RuleName} — {Format.Bytes(p.FoundBytes)} found so far ({p.Done} of {p.Total})"
            : $"Scanning {p.RuleName}…";
    }

    private void OnScanFinished(List<ScanResult> results)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        Populate(results);
    }

    private void Populate(List<ScanResult> results)
    {
        foreach (var row in _rows) { row.Changed -= Row_Changed; row.SubsetReset -= Row_SubsetReset; }
        _rows.Clear();

        // Explain-only and guided rules are never size-measured by the scanner (no scan path),
        // so they must be included explicitly or they would vanish from the list entirely.
        foreach (var r in results.Where(r => r.AllocatedBytes > 0 || r.Rule.HasGuidedAction || r.Rule.Action == "explain"))
        {
            var row = new ResultRow(r);
            row.Changed += Row_Changed;
            row.SubsetReset += Row_SubsetReset;
            _rows.Add(row);
        }

        _view.Refresh();
        UpdateFooter();
        UpdateEmpty();

        long found = results.Sum(r => r.AllocatedBytes);
        int count = results.Count(r => r.AllocatedBytes > 0);
        SubText.Text = $"Scanned {results.Count} categories · {Format.Bytes(found)} found in {count}. Safe-tier items are pre-selected; nothing happens until you press Clean.";
        ScanProgressBar.Value = 0;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    // ───────────────────────── filtering / sorting / grouping ─────────────────────────

    private bool FilterRow(object o)
    {
        if (o is not ResultRow row) return false;
        if (_tierFilter > 0 && row.Tier != _tierFilter) return false;
        string q = SearchBox.Text.Trim();
        if (q.Length == 0) return true;
        foreach (var token in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            bool hit =
                row.Name.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                row.Category.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                row.Result.Rule.Id.Contains(token, StringComparison.OrdinalIgnoreCase);
            if (!hit) return false;
        }
        return true;
    }

    private void ApplySort()
    {
        if (_view is ListCollectionView lcv) lcv.CustomSort = new RowComparer(_sortIndex);
    }

    private void ApplyGrouping()
    {
        _view.GroupDescriptions.Clear();
        if (AppState.Settings.GroupByCategory)
            _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ResultRow.Category)));
    }

    private void Tier_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender is RadioButton rb && int.TryParse(rb.Tag as string, out int tier)) _tierFilter = tier;
        _view.Refresh();
        UpdateEmpty();
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        _view.Refresh();
        UpdateEmpty();
    }

    private void Sort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        _sortIndex = Math.Max(0, SortBox.SelectedIndex);
        ApplySort();
        _view.Refresh();
    }

    private void Group_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool on = GroupCheck.IsChecked == true;
        if (AppState.Settings.GroupByCategory != on)
        {
            AppState.Settings.GroupByCategory = on;
            AppState.SaveSettings();
        }
        ApplyGrouping();
        UpdateEmpty();
    }

    private void UpdateEmpty()
    {
        bool empty = _view.IsEmpty;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty && _rows.Count > 0)
            EmptySub.Text = _tierFilter > 0 || SearchBox.Text.Trim().Length > 0
                ? "No category matches this filter."
                : "Nothing here.";
        else if (empty && !_busy && !AppState.IsScanning)
            EmptySub.Text = "No results yet — press Scan again.";
    }

    private void Row_Changed(object? sender, EventArgs e) => UpdateFooter();

    private void Row_SubsetReset(object? sender, EventArgs e)
    {
        // The list checkbox re-included every folder — redraw the detail panel so its tick boxes match.
        if (sender is ResultRow row && ReferenceEquals(row, _detailRow)) ShowDetail(row, force: true);
    }

    private List<ScanResult> SelectedItems() =>
        _rows.Where(r => r.Selected && r.Result.Rule.Deletable && r.Result.IncludedBytes > 0).Select(r => r.Result).ToList();

    private void UpdateFooter()
    {
        var selected = SelectedItems();
        long total = selected.Sum(s => s.IncludedBytes);
        CleanButton.IsEnabled = selected.Count > 0 && !_busy;
        CleanButton.Content = selected.Count == 0
            ? "Clean selected"
            : $"Clean {selected.Count} selected · {Format.Bytes(total)}";
        CleanButton.ToolTip = "Only the categories you ticked are touched, after you confirm the list.";
    }

    // ───────────────────────── detail panel ─────────────────────────

    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowDetail(ResultsList.SelectedItem as ResultRow);
    }

    private void ShowDetail(ResultRow? row, bool force = false)
    {
        if (!force && ReferenceEquals(row, _detailRow) && row != null) return;
        if (!ReferenceEquals(row, _detailRow)) _showAllPaths = false;
        _detailRow = row;
        DetailPanel.Children.Clear();
        _matchVisuals.Clear();
        _metaText = null;
        _pathsSummary = null;

        if (row == null)
        {
            DetailPanel.Children.Add(new TextBlock
            {
                Text = "Pick a category",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Res("Text"),
            });
            DetailPanel.Children.Add(new TextBlock
            {
                Text = "Select a row to read what it is, why it is safe to remove (or what the catch is), and what happens after cleaning.",
                Style = (Style)FindResource("BodyMuted"),
                Margin = new Thickness(0, 8, 0, 0),
            });
            DetailPanel.Children.Add(new Border { Style = (Style)FindResource("Divider") });
            DetailPanel.Children.Add(new TextBlock
            {
                Text = "Every size shown is disk space actually allocated, counting each file once — hard links and overlapping categories are never double-counted.",
                Style = (Style)FindResource("BodyMuted"),
            });
            return;
        }

        var rule = row.Result.Rule;

        // Tier + risk chips
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var tierChip = Ui.TierChip(rule.Tier);
        tierChip.Margin = new Thickness(0, 0, 6, 0);
        chips.Children.Add(tierChip);
        chips.Children.Add(RiskChip(rule.Risk));
        DetailPanel.Children.Add(chips);

        DetailPanel.Children.Add(new TextBlock
        {
            Text = rule.Name,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ui.Res("Text"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4),
        });
        _metaText = new TextBlock
        {
            FontSize = 12,
            Foreground = Ui.Res("TextMuted"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
        };
        DetailPanel.Children.Add(_metaText);
        UpdateMeta(row);

        AddSection("WHAT IT IS", rule.What);
        AddSection("WHY IT'S SAFE — OR THE CATCH", rule.Why);
        AddSection("AFTER CLEANING", rule.After);

        if (row.Result.Matched.Count > 0)
        {
            DetailPanel.Children.Add(SectionLabel("ON THIS PC"));
            BuildPathList(row);
        }

        // Each folder row in ON THIS PC has its own open-in-Explorer button, so there is no
        // separate "show largest" button here.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        if (rule.HasGuidedAction)
        {
            bool settings = rule.Action == "settings";
            var run = new Button
            {
                Style = (Style)FindResource("AccentSubtleButton"),
                Content = settings ? "Open Windows settings" : "Run the Windows tool",
            };
            run.Click += (_, _) => RunGuided(rule);
            actions.Children.Add(run);
        }
        if (actions.Children.Count > 0) DetailPanel.Children.Add(actions);

        if (rule.Tier == 4 || !rule.Deletable)
        {
            var noteText = rule.Tier == 4
                ? "Explain-only: ClearDrive has no delete code for this. You can read about it here and decide in Windows yourself."
                : rule.Action == "command"
                    ? "Guided action: Windows performs this with its own supported tool — ClearDrive does not delete these files directly."
                    : "Windows manages this from its own settings.";
            DetailPanel.Children.Add(new Border
            {
                Background = Ui.Res("Surface2"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 14, 0, 0),
                Child = new TextBlock { Text = noteText, Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap, LineHeight = 17 },
            });
        }
    }

    private void UpdateMeta(ResultRow row)
    {
        if (_metaText == null) return;
        var res = row.Result;
        var rule = res.Rule;
        string size;
        if (res.AllocatedBytes <= 0) size = rule.Deletable ? "nothing measured right now" : "size not measured";
        else if (res.HasExcludedPaths)
            size = $"{Format.Bytes(res.IncludedBytes)} selected of {Format.Bytes(res.AllocatedBytes)}";
        else
            size = $"{Format.Bytes(res.AllocatedBytes)} · {Format.Count(res.FileCount)} files";
        _metaText.Text = $"{size} · {rule.Category}";
    }

    /// <summary>
    /// The "ON THIS PC" folder list. Every matched folder is listed (largest first) with its own
    /// size; deletable rules get a tick box per folder so the user can choose exactly which ones
    /// are cleaned. Long lists show the top few and expand on demand.
    /// </summary>
    private void BuildPathList(ResultRow row)
    {
        var res = row.Result;
        var rule = res.Rule;
        bool selectable = rule.Deletable && res.AllocatedBytes > 0;
        var items = res.Matched;
        bool collapsible = items.Count > PathPreviewCount;

        _pathsSummary = new TextBlock
        {
            Style = (Style)FindResource("Caption"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        DetailPanel.Children.Add(_pathsSummary);

        if (selectable && items.Count > 1)
        {
            // Bulk actions for long lists — otherwise ticking 60 folders one by one is busywork.
            var bulk = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var all = new Button { Style = (Style)FindResource("SmallButton"), Content = "Tick all", Margin = new Thickness(0, 0, 6, 0), FontSize = 11 };
            all.Click += (_, _) => SetAllPaths(row, true);
            var none = new Button { Style = (Style)FindResource("SmallButton"), Content = "Untick all", FontSize = 11 };
            none.Click += (_, _) => SetAllPaths(row, false);
            bulk.Children.Add(all);
            bulk.Children.Add(none);
            DetailPanel.Children.Add(bulk);
        }

        var list = new StackPanel();
        DetailPanel.Children.Add(list);
        int index = 0;
        foreach (var p in items)
        {
            bool inPreview = !collapsible || index < PathPreviewCount;
            index++;
            var line = new Grid { Margin = new Thickness(0, 0, 0, 2), ToolTip = p.Path };
            if (selectable) line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

            CheckBox? check = null;
            int col = 0;
            if (selectable)
            {
                check = new CheckBox
                {
                    Style = (Style)FindResource("Check"),
                    IsChecked = p.Included,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    ToolTip = "Tick to include this folder when cleaning",
                };
                AutomationProperties.SetName(check, "Include " + p.Path);
                // Capture this row's folder; the handler below flips its Included flag.
                var captured = p;
                check.Checked += (_, _) => PathToggled(row, captured, true);
                check.Unchecked += (_, _) => PathToggled(row, captured, false);
                line.Children.Add(check);
                col = 1;
            }

            var pathText = new TextBlock
            {
                Text = CompactPath(p.Path),
                FontSize = 11.5,
                FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                Foreground = Ui.Res("TextMuted"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(pathText, col);
            line.Children.Add(pathText);

            var sizeText = new TextBlock
            {
                Text = Format.Bytes(p.AllocatedBytes),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Res("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(8, 0, 2, 0),
                ToolTip = p.AllocatedBytes > 0
                    ? $"{Format.Bytes(p.AllocatedBytes)} · {Format.Count(p.FileCount)} files"
                    : "Already counted under another folder (same files, never double-counted)",
            };
            if (p.AllocatedBytes == 0 && res.Matched.Any(o => o != p && o.AllocatedBytes > 0))
                sizeText.Foreground = Ui.Res("TextFaint");
            Grid.SetColumn(sizeText, col + 1);
            line.Children.Add(sizeText);

            var open = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Width = 24,
                Height = 22,
                FontSize = 11,
                Content = "\uE838",
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Open this folder in File Explorer (read-only)",
            };
            AutomationProperties.SetName(open, "Open in Explorer: " + p.Path);
            var capturedPath = p.Path;
            open.Click += (_, _) => Env.RevealInExplorer(capturedPath);
            Grid.SetColumn(open, col + 2);
            line.Children.Add(open);

            if (!inPreview) line.Visibility = Visibility.Collapsed;
            list.Children.Add(line);
            _matchVisuals.Add((p, check, pathText, sizeText));
            ApplyExcludedVisual(pathText, sizeText, p.Included);
        }

        if (collapsible)
        {
            var toggle = new Button
            {
                Style = (Style)FindResource("SmallButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
            };
            toggle.Click += (_, _) =>
            {
                _showAllPaths = !_showAllPaths;
                int i = 0;
                foreach (var v in _matchVisuals)
                {
                    bool show = _showAllPaths || i < PathPreviewCount;
                    SetRowVisible(list, i, show);
                    i++;
                }
                UpdatePathToggle(toggle, items.Count);
            };
            DetailPanel.Children.Add(toggle);
            UpdatePathToggle(toggle, items.Count);
        }

        UpdatePathsSummary(row);
    }

    // Fits the ~250 px path column at the default detail width (440 px) and at the
    // 380 px minimum; TextTrimming is only a safety net beyond that.
    private const int CompactPathMaxChars = 34;

    /// <summary>
    /// Path shown in the folder rows. Drops the user-profile prefix ("C:\Users\you" → "~")
    /// and, when it still would not fit, chops from the front at a folder boundary so the
    /// folder name at the end stays visible. The full path is always the row tooltip.
    /// </summary>
    private static string CompactPath(string full)
    {
        if (string.IsNullOrEmpty(full)) return full;
        var text = full;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0 && text.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase))
            text = "~" + text.Substring(profile.Length);
        if (text.Length <= CompactPathMaxChars) return text;

        int cut = text.Length - CompactPathMaxChars + 2;
        int slash = text.IndexOf('\\', cut);
        if (slash < 0 || slash >= text.Length - 1) return "…" + text.Substring(cut);
        return "…" + text.Substring(slash);
    }

    private static void SetRowVisible(StackPanel list, int index, bool visible)
    {
        if (index >= 0 && index < list.Children.Count && list.Children[index] is FrameworkElement fe)
            fe.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePathToggle(Button toggle, int total)
    {
        toggle.Content = _showAllPaths ? "Show fewer" : $"Show all {total} folders";
        AutomationProperties.SetName(toggle, _showAllPaths ? "Show fewer folders" : $"Show all {total} folders");
    }

    private void UpdatePathsSummary(ResultRow row)
    {
        if (_pathsSummary == null) return;
        var res = row.Result;
        int total = res.Matched.Count;
        int included = res.IncludedPathCount;
        bool selectable = res.Rule.Deletable && res.AllocatedBytes > 0;
        string noun = total == 1 ? "location" : "locations";
        _pathsSummary.Text = selectable && total > 1
            ? $"{total} {noun} matched · {included} ticked · {Format.Bytes(res.IncludedBytes)} will be cleaned"
            : $"{total} {noun} matched · {Format.Bytes(res.AllocatedBytes)}";
    }

    private void ApplyExcludedVisual(TextBlock pathText, TextBlock sizeText, bool included)
    {
        pathText.Opacity = included ? 1.0 : 0.45;
        sizeText.Opacity = included ? 1.0 : 0.45;
        pathText.TextDecorations = included ? null : TextDecorations.Strikethrough;
    }

    private void PathToggled(ResultRow row, MatchedPath path, bool included)
    {
        if (path.Included == included) return;
        path.Included = included;
        foreach (var v in _matchVisuals)
        {
            if (!ReferenceEquals(v.Path, path)) continue;
            ApplyExcludedVisual(v.PathText, v.SizeText, included);
            break;
        }
        // Ticking a folder in a category that was not selected selects the category too.
        if (included && !row.Selected && row.CanSelect) row.Selected = true;
        row.NotifySubsetChanged();
        UpdateMeta(row);
        UpdatePathsSummary(row);
        // Unticking the last folder unticks the category; ticking one back ticks the category but
        // must not silently re-include the folders the user just excluded.
        foreach (var v in _matchVisuals)
        {
            if (v.Check == null) continue;
            bool want = v.Path.Included;
            if (v.Check.IsChecked != want) v.Check.IsChecked = want;
            ApplyExcludedVisual(v.PathText, v.SizeText, want);
        }
    }

    private void SetAllPaths(ResultRow row, bool include)
    {
        foreach (var p in row.Result.Matched) p.Included = include;
        if (include && !row.Selected && row.CanSelect) row.Selected = true;
        row.NotifySubsetChanged();
        UpdateMeta(row);
        UpdatePathsSummary(row);
        foreach (var v in _matchVisuals)
        {
            if (v.Check != null && v.Check.IsChecked != include)
            {
                // Updating IsChecked fires the handlers, which are no-ops now that Included matches.
                v.Check.IsChecked = include;
            }
            ApplyExcludedVisual(v.PathText, v.SizeText, include);
        }
    }

    private void AddSection(string label, string text)
    {
        DetailPanel.Children.Add(SectionLabel(label));
        DetailPanel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 13,
            Foreground = Ui.Res("Text"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Margin = new Thickness(0, 0, 0, 14),
        });
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        FontSize = 10.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = Ui.Res("TextFaint"),
        Margin = new Thickness(0, 0, 0, 5),
    };

    private Border RiskChip(string risk)
    {
        string text = risk + " risk";
        Brush fg, bg;
        if (risk.Equals("High", StringComparison.OrdinalIgnoreCase)) { fg = Ui.Res("Danger"); bg = Ui.Res("DangerSoft"); }
        else if (risk.Equals("Medium", StringComparison.OrdinalIgnoreCase)) { fg = Ui.Res("Warn"); bg = Ui.Res("WarnSoft"); }
        else { fg = Ui.Res("TextMuted"); bg = Ui.Res("Surface3"); }
        return new Border
        {
            Style = (Style)FindResource("Chip"),
            Background = bg,
            Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = fg },
        };
    }

    private void RunGuided(Rule rule)
    {
        var owner = Window.GetWindow(this);
        bool settings = rule.Action == "settings";
        string body = settings
            ? $"This opens the Windows Settings page that controls \"{rule.Name}\". ClearDrive does not delete anything itself — you review and change it there."
            : $"ClearDrive will open a Windows terminal window and run:\n\n{rule.Command}\n\n{(rule.RequiresAdmin && !Env.IsAdmin ? "Windows will ask for administrator permission. " : "")}The result stays on screen so you can read it. ClearDrive does not delete these files directly.";
        if (!MessageDialog.Confirm(owner, settings ? "Open Windows settings?" : "Run this Windows tool?", body, settings ? "Open settings" : "Run tool", "Cancel")) return;
        Cleaner.RunGuided(rule, err => MessageDialog.Info(owner, rule.Name, "Windows could not start this action:\n" + err));
    }

    // ───────────────────────── cleaning ─────────────────────────

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = SelectedItems();
        if (selected.Count == 0) return;
        var owner = Window.GetWindow(this);

        var confirm = new ConfirmCleanDialog(selected) { Owner = owner };
        if (confirm.ShowDialog() != true) return;

        AppState.Settings.DryRun = confirm.DryRun;
        AppState.Settings.UseRecycleBin = confirm.UseRecycleBin;
        AppState.SaveSettings();

        bool dry = confirm.DryRun;
        bool recycle = confirm.UseRecycleBin;

        if (!dry && confirm.CreateRestorePoint)
        {
            SetBusy(true, "Creating a restore point…", indeterminate: true);
            var (ok, message) = await Task.Run(() => RestorePointTool.Create("ClearDrive: before Extreme cleanup"));
            SetBusy(false, "");
            if (!ok)
            {
                bool proceed = MessageDialog.Confirm(owner, "Restore point was not created",
                    $"Windows could not create a restore point: {message}\n\nCleaning can still run, but if an Extreme item breaks something you will not be able to roll back. Continue without a restore point?",
                    "Continue anyway", "Cancel", danger: true);
                if (!proceed) return;
            }
        }

        bool extreme = selected.Any(s => s.Rule.Tier == 3);
        SetBusy(true, dry ? "Dry run…" : extreme ? "Cleaning (including Extreme items)…" : "Cleaning…", indeterminate: false, max: selected.Count);

        CleanReport report;
        try
        {
            var progress = new Progress<CleanProgress>(p =>
            {
                ScanProgressBar.Maximum = Math.Max(1, p.Total);
                ScanProgressBar.Value = p.Done;
                ScanStatus.Text = $"{(dry ? "Checking" : "Cleaning")} {p.RuleName}… ({p.Done} of {p.Total})";
            });
            report = await new Cleaner { DryRun = dry, UseRecycleBin = recycle }.CleanAsync(selected, progress, CancellationToken.None);
        }
        catch (Exception ex)
        {
            SetBusy(false, "");
            MessageDialog.Info(owner, "Cleanup stopped", "ClearDrive stopped before finishing:\n" + ex.Message);
            AppState.RaiseDriveChanged();
            return;
        }

        SetBusy(false, "");
        AppState.RaiseDriveChanged();

        var result = new ResultDialog(report) { Owner = owner };
        result.ShowDialog();

        // Fresh, honest sizes after the clean.
        await ScanAsync();
    }

    private void SetBusy(bool busy, string status, bool indeterminate = false, int max = 1)
    {
        _busy = busy;
        ScanButton.IsEnabled = !busy;
        CleanButton.IsEnabled = !busy && SelectedItems().Count > 0;
        if (busy)
        {
            ProgressPanel.Visibility = Visibility.Visible;
            ScanStatus.Text = status;
            if (indeterminate) { ScanProgressBar.Maximum = 1; ScanProgressBar.Value = 0.35; }
            else { ScanProgressBar.Maximum = Math.Max(1, max); ScanProgressBar.Value = 0; }
        }
        else
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private sealed class RowComparer(int mode) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var a = (ResultRow)x!;
            var b = (ResultRow)y!;
            int c = mode switch
            {
                1 => a.AllocatedBytes.CompareTo(b.AllocatedBytes),
                2 => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
                3 => string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase),
                4 => a.Tier.CompareTo(b.Tier),
                _ => b.AllocatedBytes.CompareTo(a.AllocatedBytes),
            };
            if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return c;
        }
    }
}
