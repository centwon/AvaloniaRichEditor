using System;
using System.Collections.Generic;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Cell chrome helpers shared by render, hit-testing, link lookup and in-cell pagination: a borderless cell
// (BorderWidth = 0) draws no line, a custom BorderWidth/BorderBrush draws its own pen, and HorizontalInset
// overrides the horizontal padding consistently everywhere. With default NaN values every helper returns
// exactly the old constant behaviour.
public partial class RichEditor
{
    readonly Dictionary<(Color Color, double Width), ImmutablePen> _customCellPens = new();

    internal double CellInsetX(TableCell cell) =>
        double.IsNaN(cell.HorizontalInset) ? CellInset : Math.Max(0, cell.HorizontalInset);

    internal ImmutablePen? CellBorderPenFor(TableCell cell)
    {
        double bw = cell.BorderWidth;
        if (double.IsNaN(bw)) return GrayBorderPen;
        if (bw <= 0 || !double.IsFinite(bw)) return null;
        Color color = (cell.BorderBrush as ISolidColorBrush)?.Color ?? Colors.Gray;
        var key = (color, bw);
        if (_customCellPens.TryGetValue(key, out var cached)) return cached;
        var pen = new ImmutablePen(new ImmutableSolidColorBrush(color), bw);
        if (_customCellPens.Count > 512) _customCellPens.Clear();
        _customCellPens[key] = pen;
        return pen;
    }
}
