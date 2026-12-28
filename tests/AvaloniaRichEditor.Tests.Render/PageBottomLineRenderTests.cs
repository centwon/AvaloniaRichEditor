using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// A line whose box is lower than its font (spacing under about 133 %) reaches below the box. The page's clip ends at the
// last line's box, so that line lost its descenders — 12 of a 30 pt "gj"'s rows at 100 % — and when its paragraph went on
// over the break, the cut-off part turned up at the top of the next page (2026-12-22).
public class PageBottomLineRenderTests
{
    public enum Surface { PageView, PageViewWithoutPaper, Print }

    private const int W = 900;

    private static RichEditor Editor(Surface surface, double ratio, int lines, bool oneParagraph)
    {
        var ed = new RichEditor
        {
            ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A4,
            ShowPageBoundaries = surface != Surface.PageViewWithoutPaper,
        };
        Paragraph P(string text) => new() { LineSpacing = ratio, Inlines = { new Run { Text = text, FontSize = 30 } } };
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        if (oneParagraph) doc.Blocks.Add(P(string.Join("\n", Enumerable.Repeat("Hgj", lines))));
        else for (int i = 0; i < lines; i++) doc.Blocks.Add(P("Hgj"));
        ed.Document = doc;
        ed.Measure(new Size(W, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, W, ed.DesiredSize.Height));
        return ed;
    }

    // The inked rows of one page, 0 = the top of its content, from there down to `depth`.
    private static int[] InkRows(RichEditor ed, Surface surface, int page, int depth, int from = 0)
    {
        Bitmap bmp;
        int left, top;
        if (surface == Surface.Print)
        {
            bmp = ed.RenderPrintPage(page);
            (left, top) = ((int)ed.PagePadLeft + 10, (int)Math.Round(ed.PagePadTop));
        }
        else
        {
            var origin = ed.MapDocToView(new Point(10, ed.EnsurePageBreaks()[page] + 0.01));
            (left, top) = ((int)origin.X, (int)Math.Round(origin.Y));
            var rtb = new RenderTargetBitmap(new PixelSize(W, top + depth));
            rtb.Render(ed);
            bmp = rtb;
        }
        using (bmp)
        {
            int w = bmp.PixelSize.Width, h = Math.Min(bmp.PixelSize.Height, top + depth);
            var px = new byte[w * 4 * h];
            var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), px.Length, w * 4); }
            finally { handle.Free(); }
            bool Ink(int x, int y) { int o = (y * w + x) * 4; return px[o + 3] > 128 && px[o] < 100; }
            return Enumerable.Range(top, h - top).Where(y => Enumerable.Range(left + from, 120).Any(x => Ink(x, y))).Select(y => y - top).ToArray();
        }
    }

    // A table of Word's hangs out of the text a little on both sides (\trleft-108), and a page ended at the margin: its right
    // border was not on the screen, in the PDF or on paper (2026-12-25).
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void ATableWiderThanTheText_KeepsItsRightEdge(Surface surface)
    {
        var ed = Editor(surface, 1.6, 1, false);
        var t = new TableBlock(1, 1);
        t.RowHeights.Add(60);
        t.ColumnWidths[0] = ed.PaperContentWidth + 20;
        ed.Document!.Blocks.Add(t);
        ed.Document = ed.Document.Clone() as FlowDocument;
        ed.Measure(new Size(W, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, W, ed.DesiredSize.Height));
        Bitmap bmp;
        if (surface == Surface.Print) bmp = ed.RenderPrintPage(0);
        else { var rtb = new RenderTargetBitmap(new PixelSize(W, 400)); rtb.Render(ed); bmp = rtb; }
        using (bmp)
        {
            int w = bmp.PixelSize.Width, h = Math.Min(400, bmp.PixelSize.Height);
            double left = surface == Surface.Print ? ed.PagePadLeft : ed.MapDocToView(new Point(0, 1)).X;
            var px = new byte[w * 4 * h];
            var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), px.Length, w * 4); }
            finally { handle.Free(); }
            // How far down a dark line runs in the right margin.
            int edge = Enumerable.Range((int)(left + ed.PaperContentWidth) + 4, 40).Max(x => Enumerable.Range(0, h).Count(y => px[(y * w + x) * 4 + 3] > 128 && px[(y * w + x) * 4] < 170));
            Assert.InRange(edge, 55, 75);
        }
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView, 1.0, false)]
    [InlineData(Surface.PageView, 1.0, true)]
    [InlineData(Surface.PageView, 1.2, false)]
    [InlineData(Surface.PageView, 0.8, true)]
    [InlineData(Surface.PageView, 1.6, true)] // as before: nothing reaches below the box
    [InlineData(Surface.PageViewWithoutPaper, 1.0, false)]
    [InlineData(Surface.PageViewWithoutPaper, 1.0, true)]
    [InlineData(Surface.Print, 1.0, false)]
    [InlineData(Surface.Print, 1.0, true)]
    [InlineData(Surface.Print, 1.6, false)]
    public void TheLastLineOfAPage_IsWhole_AndTheNextPageStartsWithItsOwn(Surface surface, double ratio, bool oneParagraph)
    {
        double lineH = 40 * ratio;
        var alone = InkRows(Editor(surface, ratio, 1, oneParagraph), surface, 0, 100); // one line, nothing cuts it
        Assert.InRange(alone.Length, 37, 41);

        var ed = Editor(surface, ratio, 70, oneParagraph);
        int onPage = (int)((ed.PaperContentHeight + 0.01) / lineH);
        Assert.True(onPage < 70, "one page only");
        double lastTop = (onPage - 1) * lineH;

        var first = InkRows(ed, surface, 0, (int)(lastTop + alone[^1] + 15));
        Assert.InRange(first[^1], lastTop + alone[^1] - 1, lastTop + alone[^1] + 1); // whole, and no line after it

        var second = InkRows(ed, surface, 1, 30);
        Assert.InRange(second[0], alone[0] - 1, alone[0] + 1);
    }

    // A page may end in a cell, whose last line on it was cut as those of the text were.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void TheLastLineOfAPage_IsWholeInACell(Surface surface)
    {
        var alone = InkRows(Editor(surface, 1.0, 1, false), surface, 0, 100);
        var ed = Editor(surface, 1.0, 1, false);
        var t = new TableBlock(1, 1);
        t.ColumnWidths[0] = 300; // its right border is not among the letters' columns
        t.Cells[0][0].Blocks.Clear();
        foreach (var p in Editor(surface, 1.0, 70, false).Document!.Blocks) t.Cells[0][0].Blocks.Add(p);
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(t);
        ed.Document = doc;
        ed.Measure(new Size(W, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, W, ed.DesiredSize.Height));
        double lastTop = ed.EnsurePageBreaks()[1] - 40;
        var first = InkRows(ed, surface, 0, (int)(lastTop + alone[^1] + 15));
        Assert.InRange(first[^1], lastTop + alone[^1] - 1, lastTop + alone[^1] + 1);
        Assert.InRange(InkRows(ed, surface, 1, 30, from: 4).First(y => y > 1), alone[0] - 1, alone[0] + 1); // clear of the cell's border
    }

    // The last page has no break after it: a full one is cut by its content box.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.Print)]
    public void TheLastLineOfAFullLastPage_IsWhole(Surface surface)
    {
        var alone = InkRows(Editor(surface, 1.0, 1, false), surface, 0, 100);
        int onPage = (int)(Editor(surface, 1.0, 1, false).PaperContentHeight / 40);
        var ed = Editor(surface, 1.0, onPage, false);
        Assert.Equal(1, ed.GetPrintPageCount());
        var rows = InkRows(ed, surface, 0, onPage * 40 + 30);
        Assert.InRange(rows[^1], (onPage - 1) * 40 + alone[^1] - 1, (onPage - 1) * 40 + alone[^1] + 1);
    }
}
