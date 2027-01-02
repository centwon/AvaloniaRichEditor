using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Headless;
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

    private static string Words(Paragraph? p) => string.Concat(p!.Inlines.OfType<Run>().Select(r => r.Text));

    private static Block[] Many(string name, int n, double size = 14)
        => Enumerable.Range(0, n).Select(i => (Block)new Paragraph { Inlines = { new Run { Text = name + " " + i, FontSize = size } } }).ToArray();

    private static TableBlock Table(int rows, int columns, double width)
    {
        var t = new TableBlock(rows, columns);
        for (int c = 0; c < columns; c++) t.ColumnWidths[c] = width;
        return t;
    }

    private static bool Within(TextElement? e, TableBlock t)
    {
        for (; e != null; e = e.Parent as TextElement) if (ReferenceEquals(e, t)) return true;
        return false;
    }

    public static TheoryData<string, string> NearLines()
    {
        var data = new TheoryData<string, string>();
        foreach (string from in new[] { "the text beside it", "its margins", "the caret beside it", "the cell it is in" })
            foreach (string what in new[] { "first column", "second column", "one paragraph", "a merged cell", "beside a taller cell", "left of the table", "right of the table" })
                if (from != "the cell it is in" || what != "left of the table") data.Add(from, what);
        return data;
    }

    // ↓ into a table is on the first line of the cell under the caret, ↑ on the last line of the one above it. It was on the
    // line in the middle of the row, pages on in one taller than a page; from the table's margins at the end of a cell's
    // first paragraph.
    [AvaloniaTheory]
    [MemberData(nameof(NearLines))]
    public void TheArrowsEnterATable_OnTheNearLine(string from, string what)
    {
        var t = Table(what == "a merged cell" ? 40 : 1, 2, 100);
        Fill(t.Cells[0][0], Many("line", 100));
        Fill(t.Cells[0][1], Many("other", 90));
        double x = 40; // the caret's, from where the text begins
        var (first, last) = ("line 0", "line 99");
        switch (what)
        {
            case "one paragraph": Fill(t.Cells[0][0], new[] { P(string.Join(" ", Enumerable.Range(1000, 400))) }); break;
            case "a merged cell":
                for (int r = 0; r < 40; r++) Fill(t.Cells[r][1], new[] { P("row " + r) });
                t.MergeCells(0, 0, 39, 0);
                break;
            case "beside a taller cell":
                Fill(t.Cells[0][1], Many("other", 3));
                t.Cells[0][1].VerticalAlignment = CellVerticalAlignment.Center;
                (x, first, last) = (140, "other 0", "other 2");
                break;
            case "second column": (x, first, last) = (140, "other 0", "other 89"); break;
            case "left of the table": t.Indent = 150; break;
            case "right of the table": (x, first, last) = (240, "other 0", "other 89"); break;
        }
        var (over, under) = (P(new string('x', 30)), P(new string('x', 30)));
        Block[] blocks = { over, t, under };
        if (from == "its margins") (t.MarginTop, t.MarginBottom) = (40, 40);
        if (from == "the cell it is in")
        {
            var outer = Table(1, 1, 500);
            Fill(outer.Cells[0][0], blocks);
            blocks = new Block[] { P("above"), outer, P("below") };
        }
        var ed = Laid(Doc(blocks), RichEditorPageSize.A4);
        Assert.True(ed.EnsurePageBreaks().Count > 3, "vacuous: the row is no higher than a page");
        void Draw() // the keys go by where the caret was drawn
        {
            using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(4, 4));
            rtb.Render(ed);
        }
        void Enter(Paragraph start, Key key, string line)
        {
            double left = double.NaN, at = double.NaN;
            for (int i = 0; !(at >= left + x); i++)
            {
                ed.PlaceCaretAt(start, i);
                Draw();
                at = ed._lastCaretPoint.X;
                if (i == 0) left = at;
            }
            if (from == "the caret beside it") (ed._caretBlock, ed._caretBlockAfter) = (t, key == Key.Up);
            ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            Assert.Null(ed._caretBlock);
            var caret = ed._caretPosition;
            Draw();
            if (what == "one paragraph") // four numbers or fewer to a line
            {
                Assert.Same(t.Cells[0][0].Para, caret.Paragraph);
                Assert.InRange(caret.Offset, key == Key.Down ? 1 : 5 * 400 - 21, key == Key.Down ? 20 : 5 * 400);
            }
            else Assert.Equal(line, Words(caret.Paragraph));
            // In the caret's column, where a press on the line would be.
            var press = ed.GetPositionFromPoint(new Point(at, ed._lastCaretPoint.Y + ed._lastCaretHeight / 2));
            Assert.Equal((press.Paragraph, press.Offset), (caret.Paragraph, caret.Offset));
        }
        Enter(over, Key.Down, first);
        Enter(under, Key.Up, last);
    }

    // Where a merged cell ends is its top and its height, rounded: not always where its last row does. It is found all the same.
    [AvaloniaFact]
    public void TheArrowsEnterATable_WhereverItIs()
    {
        var t = new TableBlock(3, 2);
        t.MergeCells(0, 0, 2, 0);
        Fill(t.Cells[0][0], Many("line", 60));
        for (int r = 0; r < 3; r++) Fill(t.Cells[r][1], Many("row " + r, 5));
        var (over, under) = (P("over"), P("under"));
        var ed = Laid(Doc(over, t, under), RichEditorPageSize.Continuous);
        using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(4, 4));
        int above = 0;
        for (int i = 0; i < 60; i++)
        {
            t.MarginTop = i * 7.37;
            ed.NotifyDocumentChanged();
            ed.Measure(new Size(900, double.PositiveInfinity));
            ed.Arrange(new Rect(0, 0, 900, ed.DesiredSize.Height));
            if (ed.GetTableRect(t)!.Value.tl is var tl && tl.AnchorRects[0].rect.Bottom < tl.RowY[^1]) above++;
            foreach (var (from, key, line) in new[] { (over, Key.Down, "line 0"), (under, Key.Up, "line 59") })
            {
                ed.PlaceCaretAt(from, 1);
                rtb.Render(ed);
                ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                Assert.True(ed._caretBlock == null && Words(ed._caretPosition.Paragraph) == line, $"{key}, a margin of {t.MarginTop}: \"{Words(ed._caretPosition.Paragraph)}\"");
            }
        }
        Assert.True(above > 0, "vacuous: the cell ends where its row does every time " + ed.GetTableRect(t)!.Value.tl.TotalHeight);
    }

    // A press beside a table is on the line at that height in the nearest column, as one in the cell is: at the line's beginning
    // from the left, at its end from the right. From the left it was at the end of the row's first paragraph, pages from there in
    // a row taller than a page; beside a table in a cell, on the text after that table.
    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void APressBesideATable_IsOnTheLineThere(bool paper, bool nested)
    {
        const double indent = 40, width = 110;
        var t = Table(3, 2, width);
        for (int c = 0; c < 2; c++) { Fill(t.Cells[0][c], new[] { P($"over {c}") }); Fill(t.Cells[2][c], new[] { P($"under {c}") }); }
        const string text = "text that takes more lines than one, and the last of them short";
        Fill(t.Cells[1][0], Many("a", 60).Prepend(P(text)));
        Fill(t.Cells[1][1], Many("b", 37, 21).Prepend(P(text)));
        double edge = 10 + indent, end = edge + 2 * width;
        var outer = t;
        if (nested)
        {
            outer = Table(1, 1, 320);
            Fill(outer.Cells[0][0], new Block[] { P("before"), t, P("after") });
            (edge, end) = (edge + 5, end + 5);
        }
        outer.Indent = indent;
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, ShowPageBoundaries = paper, Document = Doc(P("top"), outer, P("end")) };
        ed.Measure(new Size(700, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 700, ed.DesiredSize.Height));
        var breaks = ed.EnsurePageBreaks();
        Assert.True(breaks.Count > 2);
        int seen = 0, goesOn = 0;
        for (int page = 0; page < breaks.Count; page++)
        {
            var corner = ed.MapDocToView(new Point(0, breaks[page] + 0.01));
            double foot = page + 1 < breaks.Count ? breaks[page + 1] - breaks[page] : 0;
            if (foot > 0 && new[] { edge + 60, end - 60 }.Max(x => breaks.GoesOnTo(page, x)) > breaks[page + 1] + 1) goesOn++;
            double beyond = foot == 0 ? 0 : paper ? ed.PaperContentHeight + ed.PagePadBottom - 3 : foot + 8;
            foreach (double y in Enumerable.Range(0, 200).Select(i => i * 7.0 - (paper ? 20 : 0)).Where(y => y < beyond).Append(beyond))
            {
                TextPointer At(double x) => ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(corner.X + x, corner.Y + y)));
                var (first, last) = (At(edge + 6), At(end - 8));
                if (!Within(first.Paragraph, t) || !Within(last.Paragraph, t)) continue; // the text over the table, and under it
                foreach (double x in nested ? new[] { -15, edge - 30, edge - 9 } : new[] { -15, 3, edge - 6 })
                {
                    var hit = At(x);
                    Assert.True(ReferenceEquals(first.Paragraph, hit.Paragraph) && hit.Offset == first.Offset, $"page {page}, {y}: {x} is not on the line at {edge + 6}, but at {hit.Offset} in \"{Words(hit.Paragraph)}\", not {first.Offset} in \"{Words(first.Paragraph)}\"");
                }
                foreach (double x in nested ? new[] { end + 5, end + 60, 345, 400 } : new[] { end + 5, end + 60 })
                {
                    var hit = At(x);
                    // The line's end; the space it broke at may stand under the other point.
                    Assert.True(ReferenceEquals(last.Paragraph, hit.Paragraph) && hit.Offset - last.Offset is 0 or 1 && (hit.AtLineEnd || hit.Offset == Words(hit.Paragraph).Length), $"page {page}, {y}: {x} is not on the line at {end - 8}, but at {hit.Offset} in \"{Words(hit.Paragraph)}\", not {last.Offset} in \"{Words(last.Paragraph)}\"");
                }
                seen++;
            }
        }
        Assert.True(seen > 100 && goesOn > 0, $"vacuous: {seen}, {goesOn}");
    }

    // What goes on below a page's end in a table in a cell is as wide as that cell, and no wider: the cell beside it ends where
    // its own lines do.
    [AvaloniaFact]
    public void APressBelowThePage_IsOnTheLineOfItsOwnCell_BesideATableInACell()
    {
        var t = Table(1, 2, 200);
        var inner = Table(1, 1, 100);
        Fill(inner.Cells[0][0], Many("inner", 60, 26));
        Fill(t.Cells[0][0], new Block[] { P("before"), inner, P("after") });
        Fill(t.Cells[0][1], Many("beside", 80));
        var ed = Laid(Doc(P("top"), t, P("end")), RichEditorPageSize.A5);
        var breaks = ed.EnsurePageBreaks();
        double line = ed.ParagraphHeight((Paragraph)t.Cells[0][1].Blocks[0], 190), first = ed.GetTableRect(t)!.Value.top + 5;
        int below = 0;
        for (int page = 0; page + 1 < breaks.Count; page++)
        {
            int last = (int)Math.Ceiling((breaks[page + 1] - 0.5 - first) / line) - 1; // the last that begins on the page
            if (last >= 80) break;
            if (breaks.GoesOnTo(page, 50) > breaks[page + 1] + 1) below++;
            var corner = ed.MapDocToView(new Point(0, breaks[page] + 0.01));
            var hit = ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(corner.X + 250, corner.Y + ed.PaperContentHeight + 10)));
            Assert.Equal("beside " + last, Words(hit.Paragraph));
        }
        Assert.True(below > 0, "vacuous: no line of the inner table goes on below a page's end");
    }

    // A page's last line in a cell may begin right above the start of the next page and go on below it. A press on the bottom
    // margin is on that line beside the table too.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void APressBelowThePage_BesideATable_IsOnTheLastLineThere(bool nested)
    {
        double[] sizes = { 14, 16, 17, 19, 23 };
        int left = 0, right = 0;
        foreach (var (a, b) in from a in sizes from b in sizes where a != b select (a, b))
        {
            var t = Table(1, 2, 110);
            Fill(t.Cells[0][0], Many("a", 80, a));
            Fill(t.Cells[0][1], Many("b", 80, b));
            var outer = t;
            if (nested) { outer = Table(1, 1, 320); Fill(outer.Cells[0][0], new Block[] { P("before"), t, P("after") }); }
            outer.Indent = 40;
            var ed = Laid(Doc(P("top"), outer, P("end")), RichEditorPageSize.A5);
            var breaks = ed.EnsurePageBreaks();
            for (int page = 0; page + 1 < breaks.Count; page++)
            {
                var corner = ed.MapDocToView(new Point(0, breaks[page] + 0.01));
                string At(double x) => Words(ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(corner.X + x, corner.Y + ed.PaperContentHeight + 10))).Paragraph);
                Assert.Equal((At(100), At(200)), (At(30), At(nested ? 330 : 300)));
                bool BeginsRightAbove(double x, double size) => breaks.GoesOnTo(page, x) - ed.ParagraphHeight((Paragraph)Many("a", 1, size)[0], 100) is var top && top > breaks[page + 1] - 6 && top < breaks[page + 1] - 0.5;
                if (BeginsRightAbove(100, a)) left++;
                if (BeginsRightAbove(200, b)) right++;
            }
        }
        Assert.True(left > 0 && right > 0, $"vacuous: {left}, {right}");
    }

    // Where a line of the page before goes on below the start of a page, the cell is empty to that line's foot: a press there,
    // and on the margin above, is on the cell's first line on the page, and on nothing that stands there.
    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void APressAboveTheFirstLineOfACell_IsOnThatLine(bool paper, bool nested)
    {
        int seen = 0;
        foreach (var (a, b) in new[] { (14.0, 27.0), (27.0, 14.0) })
        {
            var t = Table(1, 2, 110);
            Fill(t.Cells[0][0], Many("a", 80, a));
            Fill(t.Cells[0][1], Many("b", 80, b));
            foreach (var p in t.Cells[0].SelectMany(c => c.Blocks).Cast<Paragraph>()) ((Run)p.Inlines[0]).NavigateUri = "https://example.com/";
            var outer = t;
            if (nested) { outer = Table(1, 1, 320); Fill(outer.Cells[0][0], new Block[] { P("before"), t, P("after") }); }
            outer.Indent = 40;
            var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, ShowPageBoundaries = paper, Document = Doc(P("top"), outer, P("end")) };
            ed.Measure(new Size(700, double.PositiveInfinity));
            ed.Arrange(new Rect(0, 0, 700, ed.DesiredSize.Height));
            var breaks = ed.EnsurePageBreaks();
            for (int page = 1; page < breaks.Count; page++)
                foreach (double x in new[] { 30.0, 65, 180, 340 })
                {
                    var corner = ed.MapDocToView(new Point(x, breaks[page] + 0.01));
                    double empty = breaks.GoesOnTo(page - 1, x) - breaks[page];
                    Paragraph At(double y) => ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(corner.X, corner.Y + y))).Paragraph!;
                    var first = At(empty + 9);
                    if (!Within(first, t)) continue; // the text under the table
                    foreach (double y in new[] { paper ? -20 : 0, 0, empty / 2, empty })
                        Assert.True(ReferenceEquals(first, At(y)), $"page {page}, {x}: {y} is on \"{Words(At(y))}\", not \"{Words(first)}\"");
                    if (empty < 8 || x is < 60 or > 300) continue;
                    seen++;
                    Assert.Null(ed.GetHyperlinkAt(new Point(corner.X, corner.Y + empty - 5)));
                    Assert.NotNull(ed.GetHyperlinkAt(new Point(corner.X, corner.Y + empty + 9)));
                }
        }
        Assert.True(seen > 3, $"vacuous: {seen}");
    }

    // What is under the empty top of a cell is not taken hold of from there, and the edges of the columns, which are drawn
    // there too, are.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEmptyTopOfACell_HoldsTheEdgesOfItsColumnsOnly(bool pictures)
    {
        var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(2, 2));
        var t = Table(1, 2, 160);
        Fill(t.Cells[0][0], pictures ? Enumerable.Range(0, 20).Select(_ => (Block)new ImageBlock { Width = 100, Height = 130, Image = image }).ToArray() : Many("a", 40, 60));
        foreach (var run in t.Cells[0][0].Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Run>()) run.NavigateUri = "https://example.com/";
        Fill(t.Cells[0][1], pictures ? Many("b", 30, 110) : Many("b", 160, 14)); // what begins the page is in it
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, Document = Doc(t) };
        using var host = InteractionHost.Create(ed, 1000, 3600);
        host.Render();
        var breaks = ed.EnsurePageBreaks();
        double edge = ed._columnBoundaries.First(b => b.colIndex == 0).rect.Center.X;
        double Empty(int page) => breaks.GoesOnTo(page - 1, 40) - breaks[page];
        int page = Enumerable.Range(1, breaks.Count - 1).First(p => Empty(p) >= 12);
        double empty = Empty(page);
        Point At(double x, double y) => ed.TranslatePoint(ed.MapDocToView(new Point(x, breaks[page] + 0.01)) + new Point(0, y), host.Window)!.Value;
        string? Over(double x, double y)
        {
            host.Render();
            host.Window.MouseMove(At(x, y));
            host.Pump();
            return ed.Cursor?.ToString();
        }
        bool Selects(double x, double y)
        {
            host.Window.MouseDown(At(x, y), MouseButton.Left);
            host.Window.MouseUp(At(x, y), MouseButton.Left);
            host.Pump();
            return ed._selectedBlock != null;
        }
        Assert.Equal("Ibeam", Over(40, empty / 2));
        Assert.False(Selects(40, empty - 5));
        if (pictures) Assert.True(Selects(40, empty + 30)); // Control: the picture is there
        else Assert.Equal("Hand", Over(40, empty + 30)); // and the link

        Assert.Equal("SizeWestEast", Over(edge - 1, empty / 2));
        double before = t.ColumnWidths[0];
        var from = At(edge - 1, empty / 2);
        host.Window.MouseDown(from, MouseButton.Left);
        foreach (double by in new[] { 4.0, -20 }) host.Window.MouseMove(from + new Point(by, 0));
        host.Window.MouseUp(from + new Point(-20, 0), MouseButton.Left);
        host.Pump();
        Assert.True(t.ColumnWidths[0] < before - 10, $"{before} to {t.ColumnWidths[0]}");
    }

    // A picture taller than a page goes on over the pages, from the start of each: a press there is on what stands at that height.
    [AvaloniaFact]
    public void APressAtTheTopOfAPage_OnAPictureTallerThanAPage()
    {
        int seen = 0;
        foreach (double size in new[] { 40.0, 60, 90, 120 })
        {
            var t = Table(1, 2, 180);
            Fill(t.Cells[0][0], new Block[] { new ImageBlock { Width = 100, Height = 2200 } });
            Fill(t.Cells[0][1], Many("b", 40, size));
            var ed = Laid(Doc(t), RichEditorPageSize.A5);
            var breaks = ed.EnsurePageBreaks();
            for (int page = 1; page < 3; page++)
            {
                if (breaks.GoesOnTo(page - 1, 40) < breaks[page] + 50) continue;
                seen++;
                var at = ed.MapDocToView(new Point(40, breaks[page] + 0.01));
                Assert.Equal(breaks[page] + 5.01, ed.MapViewToDoc(at + new Point(0, 5)).Y, 3);
            }
        }
        Assert.True(seen > 0, "vacuous: no page ends below the start of the next");
    }

    // A table taller than a page in a line goes on with its next row, whatever is beside it.
    [AvaloniaFact]
    public void ATableInALine_TallerThanAPage_GoesOnWithTheNextRow()
    {
        foreach (double size in new[] { 40.0, 60, 90, 120 })
        {
            var tall = Table(80, 1, 90);
            for (int r = 0; r < 80; r++) Fill(tall.Cells[r][0], new[] { P("row " + r) });
            var t = Table(1, 2, 180);
            Fill(t.Cells[0][0], new Block[] { new Paragraph { Inlines = { new InlineTable { Table = tall } } } });
            Fill(t.Cells[0][1], Many("b", 40, size));
            var ed = Laid(Doc(t), RichEditorPageSize.A5);
            var breaks = ed.EnsurePageBreaks();
            int At(int page, double y) => Words(ed.GetPositionFromPoint(ed.MapViewToDoc(ed.MapDocToView(new Point(40, breaks[page] + 0.01)) + new Point(0, y - breaks[page]))).Paragraph!)
                is var words && words.StartsWith("row ") ? int.Parse(words[4..]) : -1; // -1 under the table
            int first = Enumerable.Range(0, breaks.Count).First(i => breaks.GoesOnTo(i, 40) > breaks[i] + 300), seen = 0; // the empty line above has a page
            for (int page = first + 1; page < breaks.Count - 1 && At(page, breaks.GoesOnFrom(page, 40) + 8) is > 0 and < 79 and var row; page++, seen++)
            {
                Assert.Equal(row - 1, At(page - 1, breaks.GoesOnTo(page - 1, 40) - 8));
                Assert.Equal(row + 1, At(page, breaks.GoesOnFrom(page, 40) + 8 + ed.ParagraphHeight(P("row 1"), 80) + 10));
            }
            Assert.True(seen > 1, $"{seen} pages");
        }
    }

    // In the margin over a table and under it a press is on the line next to it, of the table or of the text there, whichever is
    // nearer. It was at the end of the first paragraph of the row's first cell, which began pages before.
    [AvaloniaFact]
    public void APressOverOrUnderATable_IsOnTheLineNextToIt()
    {
        var t = Table(1, 2, 120);
        (t.MarginTop, t.MarginBottom) = (40, 40);
        Fill(t.Cells[0][0], Many("line", 100));
        Fill(t.Cells[0][1], Many("other", 100));
        var ed = Laid(Doc(P("top"), t, P("end")), RichEditorPageSize.A4);
        Assert.True(ed.EnsurePageBreaks().Count > 2);
        double line = ed.ParagraphHeight((Paragraph)t.Cells[0][0].Blocks[0], 110), from = ed.ParagraphHeight(P("top"), 110) + 40, to = from + 10 + 100 * line;
        foreach (var (x, name) in new[] { (-20.0, "line"), (30.0, "line"), (150.0, "other"), (400.0, "other") })
        {
            string[] Seen(double y0, double y1) => Enumerable.Range(0, (int)(y1 - y0)).Select(i => Words(ed.GetPositionFromPoint(new Point(x, y0 + i)).Paragraph)).Distinct().ToArray();
            Assert.Equal(new[] { "top", name + " 0" }, Seen(0, from + line));
            Assert.Equal(new[] { name + " 99", "end" }, Seen(to - 5 - line / 2, to + 40 + line));
            Assert.Equal(name + " 0", Words(ed.GetPositionFromPoint(new Point(x, from - 10)).Paragraph));
            Assert.Equal(name + " 99", Words(ed.GetPositionFromPoint(new Point(x, to + 10)).Paragraph));
        }
    }
}
