using System;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>A table of more than 250,000 cells is read whole, whatever it came from (2026-12-27, the WinUI control's rule): the
/// bound is on the cells a file does not hold.</summary>
public class Release15BigTableTests
{
    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    private static FlowDocument Trip(FlowDocument d, string format)
    {
        switch (format)
        {
            case "rtf": return RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(d));
            case "html": return HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d));
            case "json": return DocumentSerializer.DeserializeDocument(DocumentSerializer.Serialize(d));
            default:
                using (var file = new MemoryStream())
                {
                    DocumentPackage.Save(d, file);
                    file.Position = 0;
                    return DocumentPackage.Load(file);
                }
        }
    }

    // 10,000 rows of 26 came back as 25 columns, the last one's text gone, whatever format they were saved in.
    [AvaloniaTheory]
    [InlineData("rtf", 10_000, 26)]
    [InlineData("html", 10_000, 26)]
    [InlineData("json", 10_000, 26)]
    [InlineData("flow", 10_000, 26)]
    [InlineData("rtf", 30_000, 10)]
    [InlineData("json", 260_000, 1)] // the rows as well: the last 10,000 were dropped
    [InlineData("html", 260_000, 1)]
    [InlineData("rtf", 260_000, 1)]
    public void ABigTable_IsReadWhole(string format, int rows, int columns)
    {
        var table = new TableBlock(rows, columns);
        for (int r = 0; r < rows; r += 999) ((Run)table.Cells[r][columns - 1].Para.Inlines[0]).Text = "r" + r;
        ((Run)table.Cells[rows - 1][columns - 1].Para.Inlines[0]).Text = "last";
        var d = new FlowDocument();
        d.Blocks.Add(table);
        var back = Trip(d, format).Blocks.OfType<TableBlock>().Single();
        Assert.Equal((rows, columns), (back.Rows, back.Columns));
        for (int r = 0; r < rows - 1; r += 999) Assert.Equal("r" + r, Text(back.Cells[r][columns - 1].Para));
        Assert.Equal("last", Text(back.Cells[rows - 1][columns - 1].Para));
    }

    // Rows that differ in length, and cells merged over most of the grid, are no reason to cut either.
    [Fact]
    public void Budget_NeverCutsABigTablesOwnCells()
    {
        Assert.Equal(26, new ImportCellBudget().Columns(10_000, 26, 260_000));
        Assert.Equal(26, new ImportCellBudget().Columns(10_000, 26, 80_000));
        Assert.Equal(10, new ImportCellBudget().Columns(30_000, 10, 300_000));
        Assert.Equal(63, new ImportCellBudget().Columns(100_000, 63, 3_200_000));
    }

    // Control: what the file does not hold stays bounded, by one table and by all of them.
    [Theory]
    [InlineData(250, 1000, 250)]
    [InlineData(10_000, 1000, 10_000)]
    [InlineData(250_000, 1000, 251_000)]
    public void Budget_StillBoundsWhatIsMadeUp(int rows, int columns, long own)
    {
        var budget = new ImportCellBudget();
        long made = 0;
        for (int i = 0; i < 5; i++) made += Math.Max(0, (long)rows * budget.Columns(rows, columns, own) - own);
        Assert.InRange(made, 0, TableBlock.MaxImportCells + 5 * own);
        Assert.True(new ImportCellBudget().Columns(1, 100_000, 100_000) <= TableBlock.MaxImportColumns);
    }

    // Control: a row with nothing in it is made a cell all the same.
    [AvaloniaTheory]
    [InlineData("html")]
    [InlineData("json")]
    [InlineData("rtf")]
    public void RowsWithNothingInThem_AreStillBounded(string format)
    {
        string Many(string row) => string.Concat(Enumerable.Repeat(row, 260_000));
        var d = format switch
        {
            "html" => HtmlDocumentFormatter.ParseHtml("<table><tr><td>a</td></tr>" + Many("<tr></tr>") + "</table>"),
            "rtf" => RtfDocumentFormatter.Parse(@"{\rtf1 \trowd\cellx900\intbl a\cell\row" + Many(@"\trowd\cellx900\row") + @"\pard b\par}"),
            _ => DocumentSerializer.DeserializeDocument("{\"Blocks\":[{\"Type\":\"Table\",\"Cells\":[[{}]" + Many(",[]") + "]}]}"),
        };
        Assert.InRange(d.Blocks.OfType<TableBlock>().Single().Rows, 1, TableBlock.MaxImportCells + 1);
    }

    private static RichEditor EditorAt(Paragraph at, params Block[] blocks)
    {
        var d = new FlowDocument();
        foreach (var b in blocks) d.Blocks.Add(b);
        var ed = new RichEditor { Document = d };
        ed._selectionStart = ed._selectionEnd = ed._caretPosition = new TextPointer(at, 0);
        return ed;
    }

    // The same bound cut a paste: 10,000 lines of 26 values were 9,615 rows.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABigGridOfPastedText_GoesInWhole(bool intoATable)
    {
        var (before, table) = (new Paragraph { Inlines = { new Run() } }, new TableBlock(1, 26));
        var ed = EditorAt(intoATable ? table.Cells[0][0].Para : before, before, table, new Paragraph());
        ed.InsertTableFromTsv(string.Join("\n", Enumerable.Repeat(string.Join("\t", Enumerable.Range(0, 26)), 10_000)));
        var made = ed.Document!.Blocks.OfType<TableBlock>().First();
        Assert.Equal((10_000, 26), (made.Rows, made.Columns));
        Assert.Equal("25", Text(made.Cells[9_999][25].Para));
    }

    // Control: one wide line does not make a million cells of many short ones. The wide line gives way, not the lines.
    [AvaloniaFact]
    public void AWideLineOverManyShortOnes_IsStillBounded()
    {
        var p = new Paragraph { Inlines = { new Run() } };
        var ed = EditorAt(p, p);
        ed.InsertTableFromTsv(new StringBuilder(new string('\t', 1999)).Append('\n').AppendJoin('\n', Enumerable.Repeat("a\tb", 5_000)).ToString());
        var made = ed.Document!.Blocks.OfType<TableBlock>().Single();
        Assert.Equal(5_001, made.Rows);
        Assert.InRange((long)made.Rows * made.Columns, 1, TableBlock.MaxImportCells + 2 * (2_000 + 10_000));
        Assert.Equal("b", Text(made.Cells[5_000][1].Para));
    }

    // Rows go in at the bottom all at once. A merge that ends at the last row does not grow into them, the heights stated stay
    // with their rows, and the grids go on fitting the cells.
    [AvaloniaFact]
    public void RowsAddedByAPaste_LeaveTheTableAboveAsItWas()
    {
        var table = new TableBlock(3, 3);
        table.RowHeights.AddRange([40, 0, 60]);
        table.MergeCells(1, 0, 2, 1);
        var ed = EditorAt(table.Cells[2][2].Para, new Paragraph(), table, new Paragraph());
        table.RowSpans[1][0] = 9; // stated past the last row, by a host say
        ed.InsertTableFromTsv("a\nb\nc\nd");
        Assert.Equal((6, 3), (table.Rows, table.Columns));
        Assert.Equal((2, 2), table.SpanOf(1, 0));
        Assert.Equal([40, 0, 60], table.RowHeights);
        Assert.Equal(["a", "b", "c", "d"], table.Cells.Skip(2).Select(row => Text(row[2].Para)));
        Assert.All(table.Cells.Skip(3).SelectMany(row => row), cell => Assert.Same(table, cell.Parent));
        for (int r = 3; r < 6; r++) for (int c = 0; c < 3; c++) Assert.Equal((1, 1), table.SpanOf(r, c));
        table.InsertRow(6); // the grids are as long as the cells
        Assert.Equal(7, table.Cells.Count);
    }
}
