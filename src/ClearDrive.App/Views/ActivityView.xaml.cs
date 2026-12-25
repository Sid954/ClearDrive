namespace ClearDrive.App.Views;

public partial class ActivityView : UserControl, INavigable
{
    public ActivityView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    public void OnNavigated(object? arg) => Refresh();

    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(Env.HistoryDir); } catch { }
        Env.OpenFolder(Env.HistoryDir);
    }

    private void Refresh()
    {
        ListPanel.Children.Clear();
        var reports = History.List(50);

        EmptyState.Visibility = reports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (reports.Count == 0)
        {
            SummaryText.Text = "No cleanup has been recorded yet.";
            return;
        }

        long totalFreed = reports.Sum(r => r.FreedVerified);
        int totalDeleted = reports.Sum(r => r.DeletedCount);
        SummaryText.Text = $"{reports.Count} cleanup{(reports.Count == 1 ? "" : "s")} recorded · {Format.Bytes(totalFreed)} freed in total (verified) · {Format.Count(totalDeleted)} files removed · saved in {Env.HistoryDir}";

        foreach (var r in reports) ListPanel.Children.Add(ReportCard(r));
    }

    private Border ReportCard(CleanReport r)
    {
        var card = new Border
        {
            Style = (Style)FindResource("Card"),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 0, 10),
        };
        var stack = new StackPanel();

        // ── top row: title + chips on the left, headline number on the right
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = r.UsedRecycleBin ? "Moved to Recycle Bin" : "Cleaned up",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (r.UsedRecycleBin)
        {
            var tag = Pill("Recycle Bin", Ui.Res("Accent"), Ui.Res("AccentSoft"));
            tag.Margin = new Thickness(8, 0, 0, 0);
            titleRow.Children.Add(tag);
        }
        if (r.SkippedCount > 0)
        {
            var tag = Pill($"{r.SkippedCount} skipped", Ui.Res("Warn"), Ui.Res("WarnSoft"));
            tag.Margin = new Thickness(8, 0, 0, 0);
            titleRow.Children.Add(tag);
        }
        if (r.Outcomes.Any(o => !string.IsNullOrEmpty(o.Error)))
        {
            var tag = Pill("had errors", Ui.Res("Danger"), Ui.Res("DangerSoft"));
            tag.Margin = new Thickness(8, 0, 0, 0);
            titleRow.Children.Add(tag);
        }
        left.Children.Add(titleRow);

        left.Children.Add(new TextBlock
        {
            Text = r.Started.LocalDateTime.ToString("dddd d MMM yyyy · HH:mm"),
            FontSize = 12,
            Foreground = Ui.Res("TextMuted"),
            Margin = new Thickness(0, 4, 0, 0),
        });
        top.Children.Add(left);

        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 0, 0, 0) };
        right.Children.Add(new TextBlock
        {
            Text = Format.Bytes(r.FreedVerified),
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = r.UsedRecycleBin ? Ui.Res("TextMuted") : r.FreedVerified > 0 ? Ui.Res("Success") : Ui.Res("TextMuted"),
        });
        right.Children.Add(new TextBlock
        {
            Text = "verified free-space gain",
            FontSize = 11,
            Foreground = Ui.Res("TextFaint"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 1, 0, 0),
        });
        if (r.UsedRecycleBin)
        {
            right.Children.Add(new TextBlock
            {
                Text = $"{Format.Bytes(r.FreedByRules)} sits in the Recycle Bin",
                FontSize = 11,
                Foreground = Ui.Res("TextMuted"),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }
        Grid.SetColumn(right, 1);
        top.Children.Add(right);
        stack.Children.Add(top);

        // ── notes
        var notes = new List<string>();
        if (!r.UsedRecycleBin && r.FreedByRules > 0 && r.FreedVerified + 8 * 1024 * 1024 < r.FreedByRules)
            notes.Add($"Measured per category: {Format.Bytes(r.FreedByRules)}; Windows reported {Format.Bytes(r.FreedVerified)} net gain — other programs wrote data while the cleanup ran.");
        if (r.UsedRecycleBin && r.FreedByRules > 0)
            notes.Add("Space only frees up once you empty the Recycle Bin.");
        if (r.SkippedCount > 0)
            notes.Add($"{r.SkippedCount} file{(r.SkippedCount == 1 ? " was" : "s were")} open in another program, skipped and left alone.");

        stack.Children.Add(new Border { Style = (Style)FindResource("Divider"), Margin = new Thickness(0, 12, 0, 8) });

        // ── outcomes
        if (r.Outcomes.Count == 0)
        {
            stack.Children.Add(new TextBlock { Text = "No categories were acted on.", FontSize = 12, Foreground = Ui.Res("TextMuted") });
        }
        else
        {
            foreach (var o in r.Outcomes.OrderByDescending(o => o.FreedBytes))
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                row.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Ui.Res("TextFaint"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });

                var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                mid.Children.Add(new TextBlock { Text = o.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
                string detail = $"{Format.Count(o.Deleted)} file{(o.Deleted == 1 ? "" : "s")} removed";
                if (o.Skipped > 0) detail += $" · {o.Skipped} skipped";
                if (!string.IsNullOrEmpty(o.Error)) detail += " · " + o.Error;
                if (o.Duration.TotalSeconds >= 1) detail += $" · {o.Duration.TotalSeconds:0.0} s";
                mid.Children.Add(new TextBlock { Text = detail, FontSize = 11.5, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 1, 0, 0), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(mid, 1);
                row.Children.Add(mid);

                var val = new TextBlock
                {
                    Text = r.UsedRecycleBin ? "in Recycle Bin" : Format.Bytes(o.FreedBytes),
                    FontSize = r.UsedRecycleBin ? 12 : 13,
                    FontWeight = r.UsedRecycleBin ? FontWeights.Normal : FontWeights.SemiBold,
                    Foreground = Ui.Res(r.UsedRecycleBin ? "TextMuted" : "Text"),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(val, 2);
                row.Children.Add(val);
                stack.Children.Add(row);
            }
        }

        if (notes.Count > 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = string.Join(" ", notes),
                FontSize = 12,
                Foreground = Ui.Res("TextMuted"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                Margin = new Thickness(0, 10, 0, 0),
            });
        }

        card.Child = stack;
        return card;
    }

    private static Border Pill(string text, Brush fg, Brush bg) => new()
    {
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(6, 1, 6, 1),
        Background = bg,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = fg },
    };
}
