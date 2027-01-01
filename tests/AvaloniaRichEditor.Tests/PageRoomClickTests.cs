using System;
using System.Linq;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Page view: the room a table or picture left at the bottom of a page when it moved whole to the next page is that page's
// last line. Mapped to the slice's very end, a pointer there sat in the moved object's top-edge grab zone — hovering showed
// the "move" cursor as if the room were the table — and a selected picture's frame was drawn across the room (2026-11-08).
public class PageRoomClickTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AClickInTheRoom_DoesNotReachTheMovedObject(bool picture, bool selected)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A4 };
        var filler = new TableBlock(1, 1);
        filler.RowHeights.Clear(); filler.RowHeights.Add(ed.PaperContentHeight - 200);
        Block moved;
        if (picture) moved = new ImageBlock { Width = 300, Height = 300 };
        else
        {
            var tb = new TableBlock(1, 2);
            tb.RowHeights.Clear(); tb.RowHeights.Add(300);
            moved = tb;
        }
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(filler);
        doc.Blocks.Add(moved);
        ed.Document = doc;
        var host = InteractionHost.Create(ed, 1000, 2600);
        try
        {
            if (selected) { ed._selectedBlock = moved; ed.InvalidateVisual(); }
            host.Render();
            var breaks = ed.EnsurePageBreaks();
            Assert.True(breaks.Count >= 2, "the second block should start a second page");
            var sliceEnd = ed.MapDocToView(new Point(40, breaks[1] - 0.01));
            var room = ed.TranslatePoint(new Point(sliceEnd.X, sliceEnd.Y + 40), host.Window)!.Value;

            host.Window.MouseMove(room);
            host.Pump();
            var move = RichEditor.MoveCursor;
            Assert.NotSame(move, ed.Cursor);

            host.Window.MouseDown(room, MouseButton.Left);
            host.Pump();
            host.Window.MouseUp(room, MouseButton.Left);
            host.Pump();

            Assert.Null(ed._gesture.ResizingImage); // the click started no picture resize
            Assert.Null(ed._selectedBlock);
            Assert.Null(ed._caretBlock);
        }
        finally { host.Dispose(); }
    }

    // The foot of a table in a line is above the line's, by the descent of the text beside it: right where a click below the
    // page went, which took hold of the table's last row and made it higher.
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(16)]
    [InlineData(18)]
    [InlineData(24)]
    [InlineData(32)]
    public void ADragBelowThePage_DoesNotResizeTheTableInItsLastLine(double textBeside)
        => DragBelowThePages(Enumerable.Range(0, 14).Select(i =>
        {
            var p = new Paragraph { Inlines = { new InlineTable { Table = Rows(3) } } };
            if (textBeside > 0) p.Inlines.Add(new Run { Text = "gy", FontSize = textBeside });
            return p;
        }).ToArray());

    // The page shows as much of a line taller than it as fits the paper. A click on the margin below was on the rows that
    // would have been there, which nothing shows, and on the edges between them.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADragBelowATableTallerThanThePage_IsOnARowThatIsShown(bool onTheLastPage)
    {
        var line = new Paragraph { Inlines = { new InlineTable { Table = Rows(80) } } };
        DragBelowThePages(onTheLastPage ? new Block[] { line } : new Block[] { line, new Paragraph { Inlines = { new Run { Text = "below" } } } });
    }

    // Nor is anything else on the line beside a margin under the pointer there: a drag on the margin made a column wider or a
    // row of the page before higher, or moved the picture or table the page began with, and a click opened the link.
    [AvaloniaTheory]
    [InlineData("column", true)]
    [InlineData("column", false)]
    [InlineData("row", true)]
    [InlineData("row", false)]
    [InlineData("table", true)]
    [InlineData("table", false)]
    [InlineData("picture", true)]
    [InlineData("picture", false)]
    [InlineData("picture in a cell", true)]
    [InlineData("picture in a line", true)]
    [InlineData("picture in a line", false)]
    [InlineData("table in a cell", true)]
    [InlineData("selected text", true)]
    [InlineData("selected text", false)]
    [InlineData("link", true)]
    [InlineData("link", false)]
    public void AMargin_IsNotWhatStandsBesideIt(string what, bool paper)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, ShowPageBoundaries = paper };
        Paragraph Text(string text, string? link = null) => new() { Inlines = { new Run { Text = text, NavigateUri = link } } };
        var table = Rows(what is "column" or "row" ? 60 : 1);
        // With something to draw: one in a cell is where it was drawn.
        var picture = new ImageBlock { Width = 100, Height = 300, Image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(2, 2)) };
        var inLine = new InlineImage { Width = 100, Height = 300, Image = picture.Image };
        var inner = Rows(1);
        inner.RowHeights.Clear(); inner.RowHeights.Add(300);
        Block[] blocks = what switch
        {
            "selected text" => Enumerable.Range(0, 80).Select(i => Text("a line of some length " + i)).ToArray(),
            "picture in a line" => new Block[] { new ImageBlock { Width = 100, Height = 400 }, new Paragraph { Inlines = { inLine } }, new Paragraph { Inlines = { new InlineImage { Width = 100, Height = 300, Image = picture.Image } } } },
            "link" => Enumerable.Range(0, 80).Select(_ => Text("a link of some length", "https://example.com/")).ToArray(),
            "column" or "row" => new Block[] { table },
            "picture in a cell" or "table in a cell" => new Block[] { table }, // the row goes on at the last of them
            _ => new Block[] { new ImageBlock { Width = 100, Height = 500 }, Text("between"), what == "table" ? table : picture }, // moves whole
        };
        if (what == "table") { table.RowHeights.Clear(); table.RowHeights.Add(300); }
        var cell = table.Cells[0][0].Blocks;
        if (what.EndsWith("in a cell"))
            foreach (var b in new Block[] { new ImageBlock { Width = 100, Height = 500 }, Text("between"), what.StartsWith("table") ? inner : picture }) cell.Add(b);
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        foreach (var b in blocks) doc.Blocks.Add(b);
        ed.Document = doc;
        string? opened = null;
        ed.HyperlinkClicked += (_, e) => { opened = e.Uri; e.Handled = true; };
        var host = InteractionHost.Create(ed, 1000, 2600);
        try
        {
            host.Render();
            var pages = ed.EnsurePageBreaks();
            double x = what == "column" ? 10 + 120 : 60;
            var top = ed.MapDocToView(new Point(x, pages[1] + 0.01));
            var foot = ed.MapDocToView(new Point(x, pages[1] - 0.01));
            string Plain() => string.Join("|", ed.Document!.Blocks.OfType<Paragraph>().Select(p => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text))));
            string Shape() => string.Join(" ", table.ColumnWidths.Concat(table.RowHeights)) + "/"
                + string.Join(" ", ed.Document!.Blocks.Concat(cell).Select(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode));
            string before = Shape() + Plain();
            foreach (double off in new[] { 5.0, 12, 19 })
                foreach (var at in new[] { new Point(top.X, top.Y - off), new Point(foot.X, foot.Y + off) })
                {
                    host.Render(); // what is drawn is what can be taken hold of
                    if (what == "selected text") ed.SelectAll();
                    var from = ed.TranslatePoint(at, host.Window)!.Value;
                    host.Window.MouseMove(from);
                    host.Pump();
                    Assert.Equal("Ibeam", ed.Cursor?.ToString());
                    Assert.Null(ed.GetHyperlinkAt(at));
                    host.Window.MouseDown(from, MouseButton.Left);
                    host.Pump();
                    Assert.True(ed._selectedBlock == null && ed._caretBlock == null && ed._selectedInline == null, $"{at.Y - top.Y} from the page's top");
                    Assert.False(ed._gesture.IsTextDrag);
                    for (int i = 1; i <= 5; i++)
                    {
                        host.Window.MouseMove(from + new Point(5 * i, -40 * i));
                        host.Pump();
                    }
                    host.Window.MouseUp(from + new Point(25, -200), MouseButton.Left);
                    host.Pump();
                    Assert.Null(opened);
                    Assert.Equal(before, Shape() + Plain());
                }

            // Control: they are there on the page.
            host.Render();
            var on = ed.TranslatePoint(new Point(top.X, top.Y + (what == "row" || what.StartsWith("table") ? 1 : 9)), host.Window)!.Value;
            host.Window.MouseMove(on);
            host.Pump();
            string over = what switch { "column" => "SizeWestEast", "row" => "SizeNorthSouth", "table" or "table in a cell" => "SizeAll", "link" => "Hand", _ => "Ibeam" };
            Assert.Equal(over, ed.Cursor?.ToString());
            if (what == "row" && paper)
            {
                host.Window.MouseMove(on - new Point(0, 3)); // the edge is as wide above its line
                host.Pump();
                Assert.Equal(over, ed.Cursor?.ToString());
            }
            if (over != "Ibeam") return;
            if (what == "selected text") ed.SelectAll();
            host.Window.MouseDown(on, MouseButton.Left);
            host.Pump();
            Assert.True(what switch { "selected text" => ed._gesture.IsTextDrag, "picture in a line" => ed._selectedInline?.img == inLine, _ => ed._selectedBlock == picture });
            host.Window.MouseUp(on, MouseButton.Left);
        }
        finally { host.Dispose(); }
    }

    // The picture a page ends with is above the margin too, and so is the handle at its foot once it is selected: to its own
    // size, not down the whole margin.
    [AvaloniaTheory]
    [InlineData("alone")]
    [InlineData("in a cell")]
    [InlineData("in a line")]
    public void AMarginBelowAPicture_DoesNotTakeHoldOfIt(string where)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5 };
        var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(2, 2));
        var picture = new ImageBlock { Width = 100, Height = 600, Image = image };
        var table = new TableBlock(1, 1);
        table.ColumnWidths[0] = 200;
        var below = new System.Collections.Generic.List<Block>();
        table.Cells[0][0].Blocks.Add(picture);
        foreach (var blocks in new[] { table.Cells[0][0].Blocks, below }) for (int i = 0; i < 9; i++) blocks.Add(new Paragraph { Inlines = { new Run { Text = "below", FontSize = 60 } } });
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(where switch
        {
            "in a cell" => table,
            "in a line" => new Paragraph { Inlines = { new InlineImage { Width = 100, Height = 600, Image = image } } },
            _ => picture,
        });
        foreach (var b in below) doc.Blocks.Add(b);
        ed.Document = doc;
        var host = InteractionHost.Create(ed, 1000, 2600);
        try
        {
            host.Render();
            double end = ed.EnsurePageBreaks()[1];
            var at = ed.TranslatePoint(ed.MapDocToView(new Point(60, end - 0.01)) + new Point(0, 12), host.Window)!.Value;
            foreach (bool onMargin in new[] { false, true }) // Control first: on the picture
            {
                var press = at - new Point(0, onMargin ? 0 : 60);
                host.Window.MouseDown(press, MouseButton.Left);
                host.Pump();
                Assert.Equal(!onMargin, ed._selectedBlock != null || ed._selectedInline != null);
                host.Window.MouseUp(press, MouseButton.Left);
                host.Render();
                if (onMargin) continue;
                foreach (var (down, cursor) in new[] { (-10.0, "SizeNorthSouth"), (12, "Ibeam"), (40, "Ibeam") })
                {
                    host.Window.MouseMove(at + new Point(0, down));
                    host.Pump();
                    Assert.Equal(cursor, ed.Cursor?.ToString());
                }
            }
        }
        finally { host.Dispose(); }
    }

    // The margin above a page is that page's first line. It was the last line of the page before, which ends right where this
    // one starts.
    [AvaloniaTheory]
    [InlineData("paragraphs", true)]
    [InlineData("paragraphs", false)]
    [InlineData("one paragraph", true)]
    [InlineData("one paragraph", false)]
    [InlineData("rows", true)]
    [InlineData("rows", false)]
    [InlineData("pictures in a line", true)]
    public void APressAboveAPage_IsOnItsFirstLine(string what, bool paper)
    {
        static Paragraph Text(string text) => new() { Inlines = { new Run { Text = text } } };
        Block[] blocks = what switch
        {
            "one paragraph" => new Block[] { Text(string.Join(" ", Enumerable.Range(10000, 3000))) },
            "rows" => new Block[] { Rows(100) },
            "pictures in a line" => Enumerable.Range(0, 20).Select(i => (Block)new Paragraph { Inlines = { new Run { Text = i + " " }, new InlineImage { Width = 100, Height = 200 } } }).ToArray(),
            _ => Enumerable.Range(0, 200).Select(i => (Block)Text("line " + i)).ToArray(),
        };
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        foreach (var b in blocks) doc.Blocks.Add(b);
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, ShowPageBoundaries = paper, Document = doc };
        ed.Measure(new Size(700, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 700, ed.DesiredSize.Height));
        var pages = ed.EnsurePageBreaks();
        Assert.True(pages.Count > 2);
        for (int page = 1; page < pages.Count; page++)
        {
            double top = ed.MapDocToView(new Point(0, pages[page] + 0.01)).Y - 0.01;
            foreach (double x in new[] { -15.0, 40, 60, 400 })
            {
                (Paragraph?, int, bool) At(double y) => ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(ed.MapDocToView(new Point(x, 0)).X, top + y))) is var at ? (at.Paragraph, at.Offset, at.AtLineEnd) : default;
                var first = At(9);
                Assert.NotEqual(first, At(-0.01 - (paper ? ed.PagePadBottom + RichEditor.PageGap + ed.PagePadTop : 0))); // the page before
                foreach (double y in paper ? new[] { 1 - ed.PagePadTop, -20, -3, -0.5, 0, 0.3 } : new[] { 0, 0.3 })
                    Assert.True(first == At(y), $"page {page}, {x}: {y} from its top is not on its first line");
            }
        }
    }

    // The margin under a page is its last line and the one over the next page that one's first, whatever is between the two: one
    // of the two was nearer to both margins, and a click on the other page's went over to it.
    [AvaloniaTheory]
    [InlineData("gap")]
    [InlineData("divider")]
    [InlineData("picture")]
    public void AClickOnAMargin_IsOnTheLineNextToItOnThatPage(string between)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        for (int i = 0; i < 40; i++)
        {
            doc.Blocks.Add(new Paragraph { MarginBottom = between == "gap" ? 30 : 0, Inlines = { new Run { Text = "line " + i } } });
            if (between == "divider") doc.Blocks.Add(new DividerBlock());
            if (between == "picture") doc.Blocks.Add(new ImageBlock { Width = 100, Height = 150 + i * 7 });
        }
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, Document = doc };
        using var host = InteractionHost.Create(ed, 1000, 2600);
        host.Render();
        var breaks = ed.EnsurePageBreaks();
        (int line, double y) Click(double x, double below)
        {
            var at = ed.TranslatePoint(ed.MapDocToView(new Point(x, 0.01)) + new Point(0, ed.PaperContentHeight + below), host.Window)!.Value;
            host.Window.MouseDown(at, MouseButton.Left);
            host.Window.MouseUp(at, MouseButton.Left);
            host.Render();
            return (ed.Document!.Blocks.OfType<Paragraph>().ToList().IndexOf(ed._caretPosition.Paragraph!), ed._lastCaretPoint.Y);
        }
        var under = Click(20, 30);
        var over = Click(60, ed.PagePadBottom + RichEditor.PageGap + 30);
        Assert.True(under.y < breaks[1] && over.y >= breaks[1], $"{under}, {over}, the page ends at {breaks[1]}");
        Assert.Equal(under.line + 1, over.line);
    }

    // The keys go by what is nearest, over the end of a page too: kept to the page, ↑ from the first line of one went past the
    // picture that ends the page before, and PageDown to a line less far.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheKeys_GoToWhatIsNearest_OverTheEndOfAPage(bool pictures)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        for (int i = 0; i < 40; i++)
        {
            doc.Blocks.Add(new Paragraph { MarginTop = 60, Inlines = { new Run { Text = "line " + i } } });
            if (pictures) doc.Blocks.Add(new ImageBlock { Width = 100, Height = 100 + i * 7 });
        }
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, Document = doc };
        using var host = InteractionHost.Create(ed, 1000, 500);
        host.Render();
        var lines = doc.Blocks.OfType<Paragraph>().ToList();
        void At(int i) { ed._caretBlock = null; ed._caretPosition = new TextPointer(lines[i], 0); host.Render(); }
        var tops = new double[lines.Count];
        for (int i = 0; i < lines.Count; i++) { At(i); tops[i] = ed._lastCaretPoint.Y; }
        double height = ed._lastCaretHeight;
        var breaks = ed.EnsurePageBreaks();
        int Page(double y) => Enumerable.Range(0, breaks.Count).Last(p => breaks[p] <= y);
        int first = 0; // lines a page begins with
        for (int i = 1; i < lines.Count; i++)
        {
            if (Page(tops[i]) > Page(pictures ? tops[i] - 75 : tops[i - 1])) first++;
            At(i);
            host.Key(pictures ? Key.Up : Key.PageDown);
            if (pictures) { Assert.Same(doc.Blocks[i * 2 - 1], ed._caretBlock); continue; }
            double to = tops[i] + 460; // a page is 500 where nothing scrolls, 40 of them seen before
            double Far(double top) => Math.Max(0, Math.Max(top - to, to - top - height));
            if (to < tops[^1]) Assert.InRange(Far(tops[lines.IndexOf(ed._caretPosition.Paragraph!)]), 0, tops.Min(Far) + 4);
        }
        Assert.True(first > 1, "no page begins with a line");
    }

    private static TableBlock Rows(int n)
    {
        var t = new TableBlock(n, 1);
        t.ColumnWidths[0] = 120;
        for (int r = 0; r < n; r++) t.Cells[r][0].Para!.Inlines.Add(new Run { Text = "row " + r });
        return t;
    }

    private static void DragBelowThePages(Block[] blocks)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5 };
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        foreach (var b in blocks) doc.Blocks.Add(b);
        ed.Document = doc;
        var host = InteractionHost.Create(ed, 1000, 2600);
        try
        {
            host.Render();
            var pages = ed.EnsurePageBreaks();
            var start = ed.MapDocToView(new Point(60, 0.01));
            double end = Math.Min(ed.PaperContentHeight, pages.Count > 1 ? pages[1] : double.PositiveInfinity);
            // The whole margin, from the content's end to the paper's.
            for (double y = ed.PaperContentHeight + 0.5; y < ed.PaperContentHeight + ed.PagePadBottom; y += 1.5)
            {
                var at = ed.MapViewToDoc(new Point(start.X, start.Y + y));
                Assert.True(at.Y < end && at.Y > end - 30, $"{y} down the page is {at.Y}, not above its end {end}");
                Assert.DoesNotContain(ed._rowBoundaries, b => b.rect.Contains(at));
            }

            var room = ed.TranslatePoint(new Point(start.X, start.Y + ed.PaperContentHeight + 20), host.Window)!.Value;
            host.Window.MouseMove(room);
            host.Pump();
            Assert.NotEqual("SizeNorthSouth", ed.Cursor?.ToString());
            host.Window.MouseDown(room, MouseButton.Left);
            host.Pump();
            host.Window.MouseMove(room + new Point(0, 40));
            host.Pump();
            host.Window.MouseUp(room + new Point(0, 40), MouseButton.Left);
            host.Pump();
            Assert.DoesNotContain(blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineTable>(), t => t.Table.RowHeights.Any(h => h > 0));
        }
        finally { host.Dispose(); }
    }
}
