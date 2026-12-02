using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The two 1.x controls pasted tab-separated text and merged cells differently (cross-check for 1.4.0). One rule now, the
// WinUI control's or this one's as decided case by case (2026-12-03): the import bounds and the selection that starts
// outside the table as WinUI, merging cells as WinUI (join on one line only when every merged cell is one paragraph).
public class TsvAndMergeParityTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static void Select(RichEditor ed, Paragraph sPara, int sOff, Paragraph ePara, int eOff)
    {
        typeof(RichEditor).GetField("_selectionStart", NP)!.SetValue(ed, new TextPointer(sPara, sOff));
        typeof(RichEditor).GetField("_selectionEnd", NP)!.SetValue(ed, new TextPointer(ePara, eOff));
        typeof(RichEditor).GetField("_caretPosition", NP)!.SetValue(ed, new TextPointer(ePara, eOff));
    }

    private static void PasteTsv(RichEditor ed, string text)
        => typeof(RichEditor).GetMethod("InsertTableFromTsv", NP)!.Invoke(ed, new object[] { text });

    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    private static string Grid(int rows, int cols)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++) { if (c > 0) sb.Append('\t'); sb.Append('x'); }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    // Columns are cut to 1,000 first, then rows to what 250,000 cells leave — the shape the WinUI control and KanuDoc
    // make (this control cut the columns by the row count: 600 x 500 became 600 x 416).
    [AvaloniaFact]
    public void ANewTable_IsCutColumnsFirst_ThenRows()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };
        Select(ed, p, 0, p, 0);

        PasteTsv(ed, Grid(600, 500));

        var tb = Assert.Single(ed.Document!.Blocks.OfType<TableBlock>());
        Assert.Equal(500, tb.Rows);
        Assert.Equal(500, tb.Columns);
    }

    // Filling a table from inside a cell added a row for every line, with no bound.
    [AvaloniaFact]
    public void FillingCells_AddsRowsOnlyWithinTheCellBound()
    {
        var tb = new TableBlock(1, 1000);
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { tb } } };
        var p = tb.Cells[0][0].Para;
        Select(ed, p, 0, p, 0);

        PasteTsv(ed, Grid(300, 2));

        Assert.Equal(250, tb.Rows);
        Assert.Equal(1000, tb.Columns);
    }

    // S14: a selection from the paragraph before a table into one of its cells is replaced, and the grid goes in as a
    // new table — the paste replaces the selection, as every other paste does. It filled the cell and left the
    // selected text before the table.
    [AvaloniaFact]
    public void ASelectionFromBeforeTheTable_IsReplacedByANewTable()
    {
        var before = new Paragraph { Inlines = { new Run { Text = "before" } } };
        var tb = new TableBlock(1, 2);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "x00";
        ((Run)tb.Cells[0][1].Para.Inlines[0]).Text = "x01";
        var after = new Paragraph { Inlines = { new Run { Text = "after" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { before, tb, after } } };
        Select(ed, before, 2, tb.Cells[0][0].Para, 1);

        PasteTsv(ed, "A\tB\nC\tD");

        Assert.Equal("be", Text(before));
        Assert.Equal("00", Text(tb.Cells[0][0].Para));
        Assert.Equal("x01", Text(tb.Cells[0][1].Para));
        var tables = ed.Document!.Blocks.OfType<TableBlock>().ToList();
        Assert.Equal(2, tables.Count);
        var pasted = tables.Single(t => !ReferenceEquals(t, tb));
        Assert.Equal("A", Text(pasted.Cells[0][0].Para));
        Assert.Equal("D", Text(pasted.Cells[1][1].Para));
    }

    // S13 stays: a selection inside the table fills its cells (the cell is replaced whole, so nothing else to delete).
    [AvaloniaFact]
    public void ASelectionInsideACell_StillFillsTheCells()
    {
        var tb = new TableBlock(1, 2);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "x00";
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { tb } } };
        Select(ed, tb.Cells[0][0].Para, 1, tb.Cells[0][0].Para, 3);

        PasteTsv(ed, "A\tB");

        Assert.Single(ed.Document!.Blocks.OfType<TableBlock>());
        Assert.Equal("A", Text(tb.Cells[0][0].Para));
        Assert.Equal("B", Text(tb.Cells[0][1].Para));
    }

    // Two plain cells still merge onto one line.
    [Fact]
    public void MergingOneParagraphCells_JoinsThemOnOneLine()
    {
        var tb = new TableBlock(1, 2);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "A";
        ((Run)tb.Cells[0][1].Para.Inlines[0]).Text = "B";

        tb.MergeCells(0, 0, 0, 1);

        var p = Assert.Single(tb.Cells[0][0].Blocks.OfType<Paragraph>());
        Assert.Equal("A B", Text(p));
    }

    // A merged cell of several paragraphs keeps them as paragraphs: the first was pulled up onto the anchor's line
    // when the anchor was one paragraph ("A B1", then B2, C). Joined only when every merged cell is one paragraph,
    // the WinUI control's rule.
    [Fact]
    public void MergingWithAMultiParagraphCell_KeepsEveryParagraph()
    {
        var tb = new TableBlock(1, 3);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "A";
        var b = tb.Cells[0][1];
        b.Blocks.Clear();
        b.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "B1" } }, Parent = b });
        b.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "B2" } }, Parent = b });
        ((Run)tb.Cells[0][2].Para.Inlines[0]).Text = "C";

        tb.MergeCells(0, 0, 0, 2);

        var texts = tb.Cells[0][0].Blocks.OfType<Paragraph>().Select(Text).ToArray();
        Assert.Equal(new[] { "A", "B1", "B2", "C" }, texts);
    }
}
