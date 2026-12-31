using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// TableCell.BorderWidth / BorderBrush / HorizontalInset in real Skia rendering. A lime canvas makes the check
// independent of BGRA vs RGBA pixel layout, and empty cells mean only table chrome can paint non-lime pixels.
public class TableCellBorderRenderTests
{
    private static bool Limeish(byte b, byte g, byte r, byte a) => a > 200 && g > 180 && r < 80 && b < 80;
    private static bool Fuchsiaish(byte b, byte g, byte r, byte a) => a > 200 && r > 180 && b > 180 && g < 80;

    private static int Count(byte[] px, Func<byte, byte, byte, byte, bool> test)
    {
        int n = 0;
        for (int o = 0; o + 3 < px.Length; o += 4) if (test(px[o], px[o + 1], px[o + 2], px[o + 3])) n++;
        return n;
    }

    private static RichEditor TableEditor(double borderWidth, IBrush? borderBrush)
    {
        var doc = new FlowDocument();
        var tb = new TableBlock(2, 2);
        for (int c = 0; c < tb.Columns; c++) tb.ColumnWidths[c] = 120;
        foreach (var row in tb.Cells)
            foreach (var cell in row)
            {
                cell.BorderWidth = borderWidth;
                cell.BorderBrush = borderBrush;
            }
        doc.Blocks.Add(tb);
        return new RichEditor
        {
            Document = doc,
            ViewMode = RichEditorViewMode.Continuous,
            CanvasBackground = new ImmutableSolidColorBrush(Colors.Lime)
        };
    }

    private static byte[] Screen(RichEditor ed, int w = 500, int h = 400)
    {
        ed.Measure(new Size(w, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, w, h));
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
        rtb.Render(ed);
        var buf = new byte[w * 4 * h];
        var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { rtb.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), buf.Length, w * 4); }
        finally { handle.Free(); }
        return buf;
    }

    [AvaloniaFact]
    public void DefaultUnsetBorder_DrawsTheStandardGridAsBefore()
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new TableBlock(2, 2));
        var px = Screen(new RichEditor
        {
            Document = doc,
            ViewMode = RichEditorViewMode.Continuous,
            CanvasBackground = new ImmutableSolidColorBrush(Colors.Lime)
        });
        int nonLime = Count(px, (b, g, r, a) => !Limeish(b, g, r, a));
        Assert.True(nonLime > 100, $"expected standard grid lines on the default settings, found {nonLime} non-lime pixels");
    }

    [AvaloniaFact]
    public void ZeroBorderWidth_DrawsNoTableLinesAtAll()
    {
        var px = Screen(TableEditor(0, null));
        int nonLime = Count(px, (b, g, r, a) => !Limeish(b, g, r, a));
        Assert.Equal(0, nonLime);
    }

    [AvaloniaFact]
    public void CustomBorderWidthAndBrush_DrawWithTheRequestedColour()
    {
        var px = Screen(TableEditor(4, new ImmutableSolidColorBrush(Colors.Fuchsia)));
        int fuchsia = Count(px, Fuchsiaish);
        Assert.True(fuchsia > 500, $"expected custom border in Fuchsia, found {fuchsia} fuchsia pixels");
    }
}
