using System.Windows.Controls;

namespace ClearDrive.App.Controls;

/// <summary>
/// Squarified treemap. Each rectangle is a Border whose area is proportional to the
/// item's allocated size. Clicking a folder rectangle drills into it.
/// </summary>
public sealed class Treemap : Canvas
{
    private static readonly string[] Palette =
    {
        "#3B82F6", "#8B5CF6", "#EC4899", "#10B981", "#06B6D4", "#6366F1", "#D97706", "#EA580C",
    };

    private IReadOnlyList<SpaceItem> _items = Array.Empty<SpaceItem>();
    private Action<SpaceItem>? _onClick;

    public Treemap()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
    }

    public void SetItems(IReadOnlyList<SpaceItem> items, Action<SpaceItem>? onClick)
    {
        _items = items;
        _onClick = onClick;
        Rebuild();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Rebuild();
    }

    private sealed class Cell
    {
        public required SpaceItem Item;
        public double Area;
        public Rect Rect;
    }

    private void Rebuild()
    {
        Children.Clear();
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20 || _items.Count == 0) return;

        long total = _items.Sum(i => i.Allocated);
        if (total <= 0) return;

        // Top items keep their identity; the long tail is aggregated so it stays visible but tiny.
        const int maxCells = 48;
        var cells = new List<Cell>();
        var shown = _items.Take(maxCells).Where(i => i.Allocated > 0).ToList();
        long tail = _items.Skip(maxCells).Sum(i => i.Allocated);
        double fullArea = w * h;
        foreach (var it in shown)
            cells.Add(new Cell { Item = it, Area = fullArea * it.Allocated / (double)total });
        if (tail > 0)
            cells.Add(new Cell
            {
                Item = new SpaceItem { Name = $"Other ({_items.Count - shown.Count} items)", Path = "", IsDir = false, Allocated = tail },
                Area = fullArea * tail / (double)total,
            });

        const double gap = 3;
        Squarify(cells, new Rect(gap, gap, Math.Max(0, w - 2 * gap), Math.Max(0, h - 2 * gap)), 0, cells.Count);

        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            double rw = Math.Max(0, c.Rect.Width - gap), rh = Math.Max(0, c.Rect.Height - gap);
            if (rw < 1.5 || rh < 1.5) continue;

            bool other = c.Item.Path.Length == 0;
            var border = new Border
            {
                Width = rw,
                Height = rh,
                CornerRadius = new CornerRadius(Math.Min(9, Math.Min(rw, rh) / 4)),
                Background = other ? new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)) : CellBrush(i),
                ClipToBounds = true,
                Cursor = c.Item.IsDir && !other ? Cursors.Hand : Cursors.Arrow,
                Tag = c.Item,
            };

            if (rw > 66 && rh > 36)
            {
                var panel = new StackPanel { Margin = new Thickness(10, 7, 8, 4) };
                panel.Children.Add(new TextBlock
                {
                    Text = c.Item.Name,
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = rw > 130 ? 12.5 : 11,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (rh > 50)
                    panel.Children.Add(new TextBlock
                    {
                        Text = Format.Bytes(c.Item.Allocated) + $" · {c.Item.Allocated * 100.0 / total:0.#}%",
                        Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 255, 255, 255)),
                        FontSize = 11,
                        Margin = new Thickness(0, 1, 0, 0),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                border.Child = panel;
            }

            string tip = c.Item.Path.Length > 0
                ? $"{c.Item.Name}\n{Format.Bytes(c.Item.Allocated)}  ({c.Item.Allocated * 100.0 / total:0.##}%)\n{c.Item.Path}"
                : $"{Format.Bytes(c.Item.Allocated)}  ({c.Item.Allocated * 100.0 / total:0.##}%)";
            border.ToolTip = tip;

            if (!other)
            {
                var item = c.Item;
                border.MouseLeftButtonUp += (_, _) => _onClick?.Invoke(item);
                border.MouseEnter += (_, _) => border.Opacity = 0.86;
                border.MouseLeave += (_, _) => border.Opacity = 1.0;
            }
            else
            {
                border.ToolTip = $"{c.Item.Name}\n{Format.Bytes(c.Item.Allocated)}  ({c.Item.Allocated * 100.0 / total:0.##}%)";
            }

            SetLeft(border, c.Rect.X);
            SetTop(border, c.Rect.Y);
            Children.Add(border);
        }
    }

    private static SolidColorBrush CellBrush(int i) => Hex(Palette[i % Palette.Length]);

    private static SolidColorBrush Hex(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    /// <summary>
    /// Squarified layout of cells[start..end) inside rect (Bruls et al.). Each row of cells is
    /// laid along the shorter side of the remaining rectangle so cells stay as square as possible.
    /// </summary>
    private static void Squarify(List<Cell> cells, Rect rect, int start, int end)
    {
        if (start >= end || rect.Width <= 0.1 || rect.Height <= 0.1) return;

        // Wide rect: the row is a vertical strip on the left (laid along the short side = height).
        bool stripVertical = rect.Width >= rect.Height;
        double shortSide = Math.Min(rect.Width, rect.Height);
        int i = start;
        double rowSum = 0;
        double worst = double.PositiveInfinity;
        int rowEnd = start;

        // Grow the row while the worst aspect ratio improves.
        while (i < end)
        {
            double area = cells[i].Area;
            if (area <= 0) { i++; rowEnd = i; continue; }
            double newSum = rowSum + area;
            double newWorst = Worst(cells, start, i + 1, newSum, shortSide);
            if (i > start && newWorst > worst) break;
            rowSum = newSum;
            worst = newWorst;
            i++;
            rowEnd = i;
        }
        rowEnd = Math.Max(rowEnd, start + 1);

        double frac = rect.Width * rect.Height <= 0 ? 0 : rowSum / (rect.Width * rect.Height);
        frac = Math.Clamp(frac, 0, 1);
        Rect row, rest;
        if (stripVertical)
        {
            double rowWidth = rect.Width * frac;
            row = new Rect(rect.X, rect.Y, rowWidth, rect.Height);
            rest = new Rect(rect.X + rowWidth, rect.Y, Math.Max(0, rect.Width - rowWidth), rect.Height);
        }
        else
        {
            double rowHeight = rect.Height * frac;
            row = new Rect(rect.X, rect.Y, rect.Width, rowHeight);
            rest = new Rect(rect.X, rect.Y + rowHeight, rect.Width, Math.Max(0, rect.Height - rowHeight));
        }

        // Cells of this row are stacked along the strip's long edge.
        double pos = stripVertical ? row.Y : row.X;
        double rowSumSafe = rowSum <= 0 ? 1 : rowSum;
        for (int k = start; k < rowEnd; k++)
        {
            var c = cells[k];
            double len = (stripVertical ? row.Height : row.Width) * (c.Area / rowSumSafe);
            c.Rect = stripVertical
                ? new Rect(row.X, pos, row.Width, len)
                : new Rect(pos, row.Y, len, row.Height);
            pos += len;
        }

        Squarify(cells, rest, rowEnd, end);
    }

    private static double Worst(List<Cell> cells, int start, int end, double sum, double side)
    {
        if (sum <= 0 || side <= 0) return double.PositiveInfinity;
        double max = 0, min = double.MaxValue;
        for (int i = start; i < end; i++)
        {
            max = Math.Max(max, cells[i].Area);
            min = Math.Min(min, cells[i].Area);
        }
        if (min <= 0) return double.PositiveInfinity;
        double s2 = sum * sum, side2 = side * side;
        return Math.Max(side2 * max / s2, s2 / (side2 * min));
    }
}
