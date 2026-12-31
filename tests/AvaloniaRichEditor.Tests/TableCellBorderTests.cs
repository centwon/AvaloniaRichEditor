using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Host-facing cell chrome (TableCell.BorderWidth, BorderBrush, HorizontalInset): default NaN values leave the
// editor's geometry untouched, Clone carries them through snapshots, and HorizontalInset moves cell text extent
// and hit-testing together. The properties are render-time settings and stay out of the file writers.
public class TableCellBorderTests
{
    private static (RichEditor Editor, TableCell Cell, Paragraph Para) EditorWithInset(double inset)
    {
        var doc = new FlowDocument();
        var tb = new TableBlock(1, 1);
        tb.ColumnWidths[0] = 200;
        var cell = tb.Cells[0][0];
        cell.HorizontalInset = inset;
        var para = cell.Para;
        para.Inlines.Clear();
        para.Inlines.Add(new Run { Text = "abcdef" });
        doc.Blocks.Add(tb);
        var ed = new RichEditor { Document = doc };
        ed.Measure(new Size(600, 400));
        ed.Arrange(new Rect(0, 0, 600, 400));
        return (ed, cell, para);
    }

    [AvaloniaFact]
    public void Defaults_AreUnset_AndMatchExplicitFivePixelInsetGeometry()
    {
        var cell = new TableCell();
        Assert.True(double.IsNaN(cell.BorderWidth));
        Assert.Null(cell.BorderBrush);
        Assert.True(double.IsNaN(cell.HorizontalInset));

        var (nanEd, _, nanPara) = EditorWithInset(double.NaN);
        var (fiveEd, _, fivePara) = EditorWithInset(5);
        nanEd._caretPosition = new TextPointer(nanPara, 0);
        fiveEd._caretPosition = new TextPointer(fivePara, 0);

        var nanExtent = nanEd.GetCaretTextExtent()!.Value;
        var fiveExtent = fiveEd.GetCaretTextExtent()!.Value;
        Assert.Equal(fiveExtent.Left, nanExtent.Left, precision: 6);
        Assert.Equal(fiveExtent.Width, nanExtent.Width, precision: 6);
    }

    [AvaloniaFact]
    public void Clone_PreservesCellChromeSettings()
    {
        var brush = Brushes.Red;
        var cell = new TableCell { BorderWidth = 0, BorderBrush = brush, HorizontalInset = 17 };
        var copy = (TableCell)cell.Clone();
        Assert.Equal(0, copy.BorderWidth);
        Assert.Same(brush, copy.BorderBrush);
        Assert.Equal(17, copy.HorizontalInset);
    }

    [AvaloniaFact]
    public void HorizontalInset_MovesTextExtent_AndHitTestingTogether()
    {
        var (ed, cell, para) = EditorWithInset(5);
        ed._caretPosition = new TextPointer(para, 0);
        var inset5 = ed.GetCaretTextExtent()!.Value;

        cell.HorizontalInset = 25;
        var inset25 = ed.GetCaretTextExtent()!.Value;

        Assert.Equal(inset5.Left + 20, inset25.Left, precision: 6);
        Assert.Equal(inset5.Width - 40, inset25.Width, precision: 6);

        // Hit-testing shifts with the painted text by the exact inset delta along the text row.
        cell.HorizontalInset = 5;
        var y = FindRowOfParagraph(ed, para);
        var row5 = new int[70];
        for (int x = 0; x < row5.Length; x++) row5[x] = OffsetOnRow(ed, new Point(x, y), para);

        cell.HorizontalInset = 25;
        var row25 = new int[90];
        for (int x = 0; x < row25.Length; x++) row25[x] = OffsetOnRow(ed, new Point(x, y), para);

        for (int x = 20; x < row5.Length; x++)
            Assert.Equal(row5[x], row25[x + 20]);
    }

    private static int FindRowOfParagraph(RichEditor ed, Paragraph para)
    {
        for (int y = 0; y < 200; y += 2)
            if (ReferenceEquals(ed.GetPositionFromPoint(new Point(20, y)).Paragraph, para))
                return y;
        throw new Xunit.Sdk.XunitException("Row of the cell paragraph was not found.");
    }

    private static int OffsetOnRow(RichEditor ed, Point p, Paragraph para)
    {
        var tp = ed.GetPositionFromPoint(p);
        return ReferenceEquals(tp.Paragraph, para) ? tp.Offset : -1;
    }

    [AvaloniaFact]
    public void Writers_DoNotEmitRenderOnlyProperties_AndLoadCleanly()
    {
        var doc = new FlowDocument();
        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].BorderWidth = 0;
        tb.Cells[0][0].HorizontalInset = 30;
        doc.Blocks.Add(tb);

        string json = DocumentSerializer.Serialize(doc);
        Assert.DoesNotContain("BorderWidth", json);
        Assert.DoesNotContain("HorizontalInset", json);
        var loaded = DocumentSerializer.Deserialize(json);
        Assert.Single(loaded.Blocks);
    }
}
