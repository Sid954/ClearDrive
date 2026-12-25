using ClearDrive.App.Services;

namespace ClearDrive.App.Dialogs;

public partial class ConfirmCleanDialog : Window
{
    private readonly List<ScanResult> _items;
    public bool Confirmed { get; private set; }
    public bool CreateRestorePoint => RestorePointCheck.IsChecked == true && RestorePointCheck.Visibility == Visibility.Visible;
    public bool DryRun => DryRunCheck.IsChecked == true;
    public bool UseRecycleBin => RecycleCheck.IsChecked == true;

    public ConfirmCleanDialog(IReadOnlyList<ScanResult> items)
    {
        InitializeComponent();
        _items = items.ToList();
        DryRunCheck.IsChecked = AppState.Settings.DryRun;
        RecycleCheck.IsChecked = AppState.Settings.UseRecycleBin;

        long total = 0;
        foreach (var r in _items.OrderBy(r => r.Rule.Tier).ThenByDescending(r => r.IncludedBytes))
        {
            total += r.IncludedBytes;
            var row = new Grid { Margin = new Thickness(4, 6, 4, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var dot = new Ellipse { Width = 8, Height = 8, Fill = Ui.TierBrush(r.Rule.Tier), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            row.Children.Add(dot);

            string label = r.HasExcludedPaths && r.Matched.Count > 0
                ? $"{r.Rule.Name} ({r.IncludedPathCount} of {r.Matched.Count} locations)"
                : r.Rule.Name;
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);

            var chip = Ui.TierChip(r.Rule.Tier, compact: true);
            chip.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chip, 2);
            row.Children.Add(chip);

            var size = new TextBlock { Text = Format.Bytes(r.IncludedBytes), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 2, 0) };
            Grid.SetColumn(size, 3);
            row.Children.Add(size);

            ItemPanel.Children.Add(row);
        }

        int count = _items.Count;
        TitleText.Text = DryRunCheck.IsChecked == true
            ? $"Dry run {count} categor{(count == 1 ? "y" : "ies")}?"
            : $"Clean {count} categor{(count == 1 ? "y" : "ies")}?";
        TotalText.Text = Format.Bytes(total);
        if (UseRecycleBin) TotalText.Text += " (to Recycle Bin)";

        var extreme = _items.Where(r => r.Rule.Tier == 3).ToList();
        if (extreme.Count > 0)
        {
            ExtremePanel.Visibility = Visibility.Visible;
            RestorePointCheck.Visibility = Visibility.Visible;
            OkButton.Style = (Style)FindResource("DangerButton");
            ExtremeTitle.Text = $"Extreme items included ({extreme.Count})";
            ExtremeText.Text = "These go beyond caches: " + string.Join(", ", extreme.Select(r => r.Rule.Name)) +
                ". Removing them can delete things Windows or your apps rely on to roll back — a restore point is strongly recommended. " +
                "This cannot be undone from ClearDrive.";
        }

        DryRunCheck.Checked += (_, _) => UpdateOkText();
        DryRunCheck.Unchecked += (_, _) => UpdateOkText();
        RecycleCheck.Checked += (_, _) => UpdateOkText();
        RecycleCheck.Unchecked += (_, _) => UpdateOkText();
        UpdateOkText();
    }

    private void UpdateOkText()
    {
        bool dry = DryRunCheck.IsChecked == true;
        bool recycle = RecycleCheck.IsChecked == true;
        int count = _items.Count;
        OkButton.Content = dry ? "Run dry run" : recycle ? $"Move {count} to Recycle Bin" : extreme() ? $"Clean {count} now" : "Clean now";
        bool extreme() => _items.Any(r => r.Rule.Tier == 3);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        DialogResult = false;
    }
}
