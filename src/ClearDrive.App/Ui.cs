using System.Windows.Media;

namespace ClearDrive.App;

public static class Ui
{
    public static Brush Res(string key) => (Brush)Application.Current.FindResource(key);
    public static Brush TierBrush(int tier) => Res("Tier" + Math.Clamp(tier, 1, 4));
    public static Brush TierSoftBrush(int tier) => Res("Tier" + Math.Clamp(tier, 1, 4) + "Soft");

    public static string TierName(int tier) => tier switch { 1 => "Safe", 2 => "Deep", 3 => "Extreme", _ => "Explain-only" };

    /// <summary>Small coloured tier chip used in lists and dialogs.</summary>
    public static Border TierChip(int tier, bool compact = false)
    {
        return new Border
        {
            Style = (Style)Application.Current.FindResource("Chip"),
            Background = TierSoftBrush(tier),
            Padding = compact ? new Thickness(6, 1, 6, 1) : new Thickness(7, 2, 7, 2),
            Child = new TextBlock
            {
                Text = TierName(tier),
                FontSize = compact ? 10.5 : 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = TierBrush(tier),
            },
        };
    }

    public static Brush CategoryBrush(string category) => Res("Accent");
}
