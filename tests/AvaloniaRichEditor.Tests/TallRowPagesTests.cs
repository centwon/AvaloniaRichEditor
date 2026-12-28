using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Rows taller than a page in the page view: moving through them, and where the pages end. What the pages show is in the
// render tests (TallRowPagesRenderTests).
public class TallRowPagesTests
{
    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text } } };

    private static void Fill(TableCell cell, IEnumerable<Block> blocks)
    {
        cell.Blocks.Clear();
        foreach (var b in blocks) cell.Blocks.Add(b);
    }

    private static FlowDocument Doc(params Block[] blocks)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in blocks) d.Blocks.Add(b);
        return d;
    }

    private static RichEditor Laid(FlowDocument doc, RichEditorPageSize size)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = size, Document = doc };
        ed.Measure(new Size(900, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 900, ed.DesiredSize.Height));
        return ed;
    }

    // ↓ and PageDown looked no further than the height of the control, which pages of one picture each, taller than the
    // paper, are less high than: under them the keys went back to where they were.
    [AvaloniaTheory]
    [InlineData(Key.Down)]
    [InlineData(Key.PageDown)]
    public void TheCaretGoesDown_InADocumentHigherThanItsPages(Key key)
    {
        string Walk(RichEditorPageSize size)
        {
            var nested = new TableBlock(2, 2);
            Fill(nested.Cells[0][0], new[] { P("short") });
            Fill(nested.Cells[0][1], Enumerable.Range(0, 6).Select(i => P("tall " + i)));
            Fill(nested.Cells[1][0], new[] { P("second row") });
            Fill(nested.Cells[1][1], new[] { P("beside it") });
            var t = new TableBlock(1, 1);
            Fill(t.Cells[0][0], new Block[] { P("over"), nested, P("under") });
            var doc = Doc(P("top"), new ImageBlock { Width = 100, Height = 5000 }, new ImageBlock { Width = 100, Height = 5000 }, t, P("end"));
            var view = new RichEditorView();
            view.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
            var ed = view.Editor;
            ed.Document = doc;
            ed.PageSize = size;
            using var host = InteractionHost.CreateWithView(view, 900, 600);
            void Draw() // the keys go by where the caret was drawn
            {
                host.Pump();
                using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(4, 4));
                rtb.Render(ed);
            }
            ed.PlaceCaretAt(nested.Cells[0][0].Para, 0);
            Draw();
            var seen = new List<string>();
            for (int i = 0; i < 5; i++)
            {
                host.Key(key);
                Draw();
                seen.Add(string.Concat(ed._caretPosition.Paragraph!.Inlines.OfType<Run>().Select(r => r.Text)));
            }
            return string.Join(" > ", seen);
        }
        string continuous = Walk(RichEditorPageSize.Continuous);
        Assert.EndsWith("end", continuous);
        Assert.Equal(continuous, Walk(RichEditorPageSize.A4));
    }

    // The pages were made without the letter being composed, which the walk draws: one that wrapped onto a line of its own at a
    // page's foot was drawn in the bottom margin until it was committed.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AComposedLetterMakesTheRoomItWillTake(bool inACell)
    {
        var p = P("가");
        var run = (Run)p.Inlines[0];
        var t = new TableBlock(1, 1);
        Fill(t.Cells[0][0], new[] { p });
        var ed = Laid(Doc(inACell ? t : p), RichEditorPageSize.A5);
        void Layout()
        {
            ed.InvalidateMeasure();
            ed.Measure(new Size(900, double.PositiveInfinity));
            ed.Arrange(new Rect(0, 0, 900, ed.DesiredSize.Height));
        }
        // The longest text of so many pages, by halves: one more letter makes another, in the cell too (not the line after
        // the table). From a row that is over one already: one that is not moves whole.
        int fits = 2000, over = 20000;
        int Cuts() => ed.EnsurePageBreaks() is var b && inACell ? Enumerable.Range(0, b.Count).Count(b.CutsCells) : b.Count;
        int CutsWith(int n) { run.Text = new string('가', n); ed.NotifyDocumentChanged(); Layout(); return Cuts(); }
        int few = CutsWith(fits);
        Assert.True(few > 1, "the row is over a page already");
        bool GoesOn() => Cuts() > few;
        bool GoesOnWith(int n) => CutsWith(n) > few;
        while (over - fits > 1) { int mid = (fits + over) / 2; if (GoesOnWith(mid)) over = mid; else fits = mid; }
        Assert.True(GoesOnWith(over));
        Assert.False(GoesOnWith(fits));

        ed.PlaceCaretAt(p, fits);
        ed.SetPreedit("가");
        Layout();
        Assert.True(GoesOn());
        var composing = ed.EnsurePageBreaks().ToArray();
        ed.SetPreedit(null);
        ed.InsertText("가");
        Layout();
        Assert.Equal(ed.EnsurePageBreaks().ToArray(), composing);
    }

    // The pages of a tall row are full: each ends at the last line that has room.
    [AvaloniaFact]
    public void ATallRow_LeavesNoRoomForALine()
    {
        var t = new TableBlock(1, 2);
        Fill(t.Cells[0][0], Enumerable.Range(0, 200).Select(i => P("line " + i)));
        Fill(t.Cells[0][1], new[] { P("beside") });
        var ed = Laid(Doc(P("top"), t), RichEditorPageSize.A4);
        var breaks = ed.EnsurePageBreaks();
        double line = ed.ParagraphHeight(P("line 1"), 80);
        Assert.InRange(breaks.Count, 4, 20);
        for (int i = 1; i < breaks.Count; i++)
        {
            Assert.InRange(breaks[i] - breaks[i - 1], ed.PaperContentHeight - line, ed.PaperContentHeight + 0.02);
            Assert.True(breaks.CutsCells(i - 1));
        }
    }

    // A page that begins with a row whose first line takes all of it holds that line. It held the padding above the line only:
    // an almost empty page before the picture or table.
    [AvaloniaTheory]
    [InlineData("picture", "alone")]
    [InlineData("picture", "in the second row")]
    [InlineData("picture", "in a table under a line")]
    [InlineData("picture", "in a table beside a line")]
    [InlineData("picture", "over two rows")]
    [InlineData("fitted", "alone")]
    [InlineData("table", "alone")]
    [InlineData("table", "in the second row")]
    [InlineData("table", "in a table under a line")]
    public void ALineThatTakesAPage_IsOnThePageOfItsRow(string what, string where)
    {
        // "fitted" is a hair less high than a page, but not with the padding of the cell.
        double page = Laid(Doc(P("a")), RichEditorPageSize.A5).PaperContentHeight;
        Inline big = new InlineImage { Width = 100, Height = what == "fitted" ? page - 8 : 900 };
        if (what == "table")
        {
            var tall = new TableBlock(80, 1);
            for (int r = 0; r < 80; r++) Fill(tall.Cells[r][0], new[] { P("row " + r) });
            big = new InlineTable { Table = tall };
        }
        var line = new Paragraph { Inlines = { big } };
        var t = new TableBlock(where is "in the second row" or "over two rows" ? 2 : 1, 2);
        t.ColumnWidths[0] = t.ColumnWidths[1] = 180;
        foreach (var cell in t.Cells.SelectMany(r => r)) Fill(cell, new[] { P("beside") });
        if (where == "over two rows")
        {
            t.MergeCells(0, 0, 1, 0);
            Fill(t.Cells[1][1], Enumerable.Range(0, 20).Select(i => P("beside " + i)));
        }
        if (where.StartsWith("in a table"))
        {
            var inner = new TableBlock(1, 1);
            Fill(inner.Cells[0][0], new[] { line });
            Fill(t.Cells[0][0], where.EndsWith("under a line") ? new Block[] { P("above it"), inner } : new Block[] { inner });
        }
        else Fill(t.Cells[where == "in the second row" ? 1 : 0][0], new[] { line });
        var ed = Laid(Doc(P("above"), t, P("below")), RichEditorPageSize.A5);
        var pages = ed.EnsurePageBreaks();
        string all = string.Join(", ", pages);
        Assert.True(pages.Count > 2, all);
        Assert.All(Enumerable.Range(0, pages.Count - 1), i => Assert.True(pages[i + 1] - pages[i] > 15, $"page {i} holds nothing: {all}"));
    }

    // A row beside a merged cell was kept whole for its edge, and the page that began there ended a few pixels on, where the
    // tall line of the merged cell had no room either.
    [AvaloniaTheory]
    [InlineData(3.5, 1)]
    [InlineData(6.5, 1)]
    [InlineData(12, 1)]
    [InlineData(3.5, 20)]
    [InlineData(6.5, 20)]
    [InlineData(3.5, 30)] // fits a page, but not under the row above
    [InlineData(6.5, 30)]
    [InlineData(3.5, 60)]
    [InlineData(6.5, 60)]
    public void ATallLineOfAMergedCell_IsOnThePageOfTheRowBesideIt(double above, int linesBeside)
    {
        var t = new TableBlock(3, 2);
        t.ColumnWidths[0] = t.ColumnWidths[1] = 180;
        t.MergeCells(0, 0, 2, 0);
        var first = new Paragraph { Inlines = { new Run { Text = "first", FontSize = 24 } } };
        Fill(t.Cells[0][0], new[] { first, new Paragraph { Inlines = { new InlineImage { Width = 100, Height = 900 } } } });
        Fill(t.Cells[1][1], Enumerable.Range(0, linesBeside).Select(i => P("beside " + i)));
        double line = Laid(Doc(P("above")), RichEditorPageSize.A5).ParagraphHeight(first, 170);
        t.RowHeights.Clear(); t.RowHeights.AddRange(new[] { 5 + line - above, 0, 0 }); // the edge of the second row, this much above the tall line
        var ed = Laid(Doc(P("above"), t, P("below")), RichEditorPageSize.A5);
        var pages = ed.EnsurePageBreaks();
        string all = string.Join(", ", pages);
        Assert.True(pages.Count > 2, all);
        Assert.All(Enumerable.Range(0, pages.Count - 1), i => Assert.True(pages[i + 1] - pages[i] > 15, $"page {i} holds nothing: {all}"));
    }

    // Rows that fit a page go on moving to the next one whole, so documents without a taller one have the pages they had.
    [AvaloniaFact]
    public void ARowThatFitsAPage_StaysWhole()
    {
        var t = new TableBlock(3, 1);
        for (int r = 0; r < 3; r++) Fill(t.Cells[r][0], Enumerable.Range(0, 25).Select(i => P("line " + i)));
        var ed = Laid(Doc(P("top"), t), RichEditorPageSize.A4);
        var breaks = ed.EnsurePageBreaks();
        Assert.Equal(3, breaks.Count);
        double row = breaks[2] - breaks[1];
        Assert.InRange(row, ed.PaperContentHeight / 2, ed.PaperContentHeight - 3 * ed.ParagraphHeight(P("line 1"), 80)); // lines of the next would have had room
        Assert.False(breaks.CutsCells(0) || breaks.CutsCells(1));
    }
}
