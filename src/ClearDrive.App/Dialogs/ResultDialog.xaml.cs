namespace ClearDrive.App.Dialogs;

public partial class ResultDialog : Window
{
    public ResultDialog(CleanReport report)
    {
        InitializeComponent();

        if (report.DryRun)
        {
            TitleText.Text = "Dry run complete";
            SubText.Text = "Nothing was deleted. These are the categories a real run would act on.";
            FreedText.Text = Big(report.FreedByRules);
            FreedText.ToolTip = Format.Bytes(report.FreedByRules) + " — estimated space the selected categories would free";
            FreedCaption.Text = "Would free (estimate)";
            DeletedText.Text = "—";
            SkippedText.Text = "—";
        }
        else
        {
            TitleText.Text = "Cleanup complete";
            FreedText.Text = Big(report.FreedVerified);
            FreedText.ToolTip = Format.Bytes(report.FreedVerified) + " — Windows free space after minus before the cleanup";
            DeletedText.Text = Format.Count(report.DeletedCount);
            SkippedText.Text = Format.Count(report.SkippedCount);
        }

        var notes = new List<string>();
        if (report.DryRun)
            notes.Add("Dry run: no files were deleted and nothing was recorded in Activity.");
        else if (report.UsedRecycleBin)
            notes.Add("Items were moved to the Recycle Bin. Space is only freed once you empty it there.");
        if (!report.DryRun && report.FreedByRules > 0 && report.FreedVerified + 8 * 1024 * 1024 < report.FreedByRules)
            notes.Add($"Windows reports {Format.Bytes(report.FreedVerified)} actually freed against {Format.Bytes(report.FreedByRules)} measured by category — other programs may have written data at the same time.");
        if (report.SkippedCount > 0)
            notes.Add("Files that were open in another program were skipped and left alone. Close the program and scan again to clean them.");
        if (notes.Count > 0)
        {
            NoteText.Text = string.Join("  ", notes);
            NoteText.Visibility = Visibility.Visible;
        }

        foreach (var o in report.Outcomes.OrderByDescending(o => o.FreedBytes))
        {
            var row = new Grid { Margin = new Thickness(4, 6, 4, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            left.Children.Add(new TextBlock { Text = o.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            string detail = report.DryRun
                ? "would be removed (dry run)"
                : $"{Format.Count(o.Deleted)} {(o.Deleted == 1 ? "file" : "files")} removed";
            if (o.Skipped > 0) detail += $" · {o.Skipped} skipped";
            if (!string.IsNullOrEmpty(o.Error)) detail += $" · {o.Error}";
            left.Children.Add(new TextBlock { Text = detail, FontSize = 11.5, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 1, 0, 0), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(left);

            string size = report.DryRun ? Format.Bytes(o.FreedBytes) : (report.UsedRecycleBin ? "in Recycle Bin" : Format.Bytes(o.FreedBytes));
            var right = new TextBlock { Text = size, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            if (report.UsedRecycleBin) { right.FontSize = 12; right.Foreground = Ui.Res("TextMuted"); right.FontWeight = FontWeights.Normal; }
            Grid.SetColumn(right, 1);
            row.Children.Add(right);
            OutcomePanel.Children.Add(row);
        }
    }

    /// <summary>Short headline form so a big number never collides with the neighbouring column.</summary>
    private static string Big(long bytes)
    {
        const double kb = 1024, mb = kb * 1024, gb = mb * 1024;
        if (bytes >= gb) return $"{bytes / gb:0.##} GB";
        if (bytes >= mb) return $"{bytes / mb:0.#} MB";
        if (bytes >= kb) return $"{bytes / kb:0.#} KB";
        return $"{bytes} B";
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
