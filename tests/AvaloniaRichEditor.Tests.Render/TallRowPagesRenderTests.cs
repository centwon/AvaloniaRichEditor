using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// A table row was one piece whatever its height, so what a page could not hold of a row taller than it was on no page: 52 of
// 100 paragraphs in a one-cell table were missing from the page view, the print and the PDF (1.5.0). Such a row goes on, at a
// line of its cells. Every line here has a color of its own, which has to turn up on one page, whole.
public class TallRowPagesRenderTests
{
    public enum Surface { PageView, PageViewWithoutPaper, Print }

    private sealed class Colors
    {
        public readonly List<(uint Rgb, string What)> All = new();
        public readonly List<uint> Fills = new(); // under several lines: they go on over the pages with them
        private int _last;

        public IBrush Next(string what) => new ImmutableSolidColorBrush(Add(what));

        // Not like the lines' colors, which one of them and a fill mixed at a line's edge would look like.
        public IBrush Fill()
        {
            Fills.Add(0xFF000000u | 251u << 16 | (uint)(7 + Fills.Count / 32) << 8 | (uint)(3 + Fills.Count % 32 * 8));
            return new ImmutableSolidColorBrush(Color.FromUInt32(Fills[^1]));
        }

        public ImageBlock Picture(string what, int height)
        {
            var brush = new ImmutableSolidColorBrush(Add(what));
            using var bmp = new RenderTargetBitmap(new PixelSize(40, height));
            using (var ctx = bmp.CreateDrawingContext()) ctx.FillRectangle(brush, new Rect(0, 0, 40, height));
            using var file = new System.IO.MemoryStream();
            bmp.Save(file, PngBitmapEncoderOptions.Default);
            var picture = new ImageBlock { Width = 40, Height = height };
            picture.SetImageData(file.ToArray(), "image/png");
            return picture;
        }

        private Color Add(string what)
        {
            int i = ++_last;
            if (i % 111 == 0) i = ++_last; // a gray, as borders are
            uint rgb = (uint)(((i / 100 % 10) * 20 + 60) << 16 | ((i / 10 % 10) * 20 + 60) << 8 | ((i % 10) * 20 + 60)) | 0xFF000000u;
            Assert.DoesNotContain(All, c => c.Rgb == rgb);
            All.Add((rgb, what));
            return Color.FromUInt32(rgb);
        }
    }

    // The same font everywhere: the default is the system's, and in one with wide blanks a line leaves too little of a fill to count.
    private static readonly FontFamily Inter = new("avares://Avalonia.Fonts.Inter/Assets#Inter");

    // Lines of blanks: nothing but the color is drawn.
    private static Paragraph Line(Colors colors, string what, double size = 14)
        => new() { Inlines = { new Run { Text = new string('\u00A0', 12), FontSize = size, Background = colors.Next(what) } } };

    private static void Fill(TableCell cell, params Block[] blocks)
    {
        cell.Blocks.Clear();
        foreach (var b in blocks) cell.Blocks.Add(b);
    }

    private static Block[] Lines(Colors colors, string what, int n, double size = 14)
        => Enumerable.Range(0, n).Select(i => (Block)Line(colors, $"{what} {i}", size)).ToArray();

    private static RichEditor Editor(Surface surface, params Block[] blocks)
    {
        var ed = new RichEditor
        {
            ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5,
            ShowPageBoundaries = surface != Surface.PageViewWithoutPaper, DefaultFontFamily = Inter,
        };
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        foreach (var b in blocks) doc.Blocks.Add(b);
        ed.Document = doc;
        ed.Measure(new Size(700, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 700, ed.DesiredSize.Height));
        return ed;
    }

    private static (byte[] px, int w, int h) Pixels(Bitmap bmp)
    {
        int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
        var px = new byte[w * 4 * h];
        var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), px.Length, w * 4); }
        finally { handle.Free(); }
        if (bmp.Format == PixelFormats.Rgba8888) for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return (px, w, h);
    }

    // The rows of each color, page by page (the page view's image is cut where its pages begin).
    private static List<Dictionary<uint, int>> ColorRows(RichEditor ed, Surface surface)
    {
        var pages = new List<Dictionary<uint, int>>();
        int count = ed.EnsurePageBreaks().Count;
        if (surface == Surface.Print)
        {
            for (int i = 0; i < count; i++)
                using (var bmp = ed.RenderPrintPage(i)) pages.Add(Rows(Pixels(bmp), 0, int.MaxValue));
            return pages;
        }
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        rtb.Render(ed);
        var all = Pixels(rtb);
        var tops = Enumerable.Range(0, count).Select(i => (int)Math.Round(ed.MapDocToView(new Point(0, ed.EnsurePageBreaks()[i] + 0.01)).Y) - 1).ToArray();
        for (int i = 0; i < count; i++) pages.Add(Rows(all, tops[i], i + 1 < count ? tops[i + 1] : int.MaxValue));
        return pages;
    }

    private static Dictionary<uint, int> Rows((byte[] px, int w, int h) bmp, int from, int to)
    {
        var found = new Dictionary<uint, int>();
        var row = new Dictionary<uint, int>();
        for (int y = Math.Max(0, from); y < Math.Min(to, bmp.h); y++)
        {
            row.Clear();
            for (int x = 0; x < bmp.w; x++)
            {
                uint c = BitConverter.ToUInt32(bmp.px, (y * bmp.w + x) * 4);
                row[c] = row.GetValueOrDefault(c) + 1;
            }
            foreach (var (c, n) in row) if (n >= 12) found[c] = found.GetValueOrDefault(c) + 1;
        }
        return found;
    }

    private static void EveryLineIsOnOnePageWhole(RichEditor ed, Surface surface, Colors colors)
    {
        var pages = ColorRows(ed, surface);
        var wrong = new List<string>();
        // How high each line's color is with no pages (less where the next line's covers it).
        var whole = new RichEditor { Document = ed.Document, DefaultFontFamily = Inter };
        whole.Measure(new Size(700, double.PositiveInfinity));
        whole.Arrange(new Rect(0, 0, 700, whole.DesiredSize.Height));
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(whole.Bounds.Height)));
        rtb.Render(whole);
        var heights = Rows(Pixels(rtb), 0, int.MaxValue);
        foreach (var (rgb, what) in colors.All)
        {
            int height = heights.GetValueOrDefault(rgb);
            Assert.True(height > 10, $"{what} is {height} px high — vacuous");
            var on = Enumerable.Range(0, pages.Count).Where(i => pages[i].ContainsKey(rgb)).ToArray();
            if (on.Length != 1) wrong.Add($"{what}: on pages [{string.Join(", ", on)}]");
            else if (pages[on[0]][rgb] < height - 2) wrong.Add($"{what}: {pages[on[0]][rgb]} of {height} px on page {on[0]}");
        }
        foreach (uint rgb in colors.Fills)
        {
            int drawn = pages.Sum(p => p.GetValueOrDefault(rgb)), over = pages.Count(p => p.ContainsKey(rgb)), height = heights.GetValueOrDefault(rgb);
            if (Math.Abs(drawn - height) > 4 * over) wrong.Add($"a fill of {height} px: {drawn} on {over} pages");
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {colors.All.Count} lines ({pages.Count} pages):\n" + string.Join("\n", wrong.Take(20)));
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void OneCell(Surface surface)
    {
        var colors = new Colors();
        var t = new TableBlock(1, 1);
        Fill(t.Cells[0][0], Lines(colors, "line", 100));
        EveryLineIsOnOnePageWhole(Editor(surface, Line(colors, "before"), t, Line(colors, "after")), surface, colors);
    }

    // The lines of the cells beside each other end at different heights: a page ends above the first that does not fit, and
    // the lines beside it that began higher are whole on it.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void CellsWithLinesOfDifferentHeights(Surface surface)
    {
        var colors = new Colors();
        var t = new TableBlock(3, 3);
        Fill(t.Cells[0][1], Lines(colors, "short row", 2));
        Fill(t.Cells[1][0], Lines(colors, "a", 60));
        // The same size of letters, the lines apart.
        Fill(t.Cells[1][1], Lines(colors, "b", 37).Select(b => { ((Paragraph)b).LineSpacing = 2.3; return b; }).ToArray());
        Fill(t.Cells[1][2], Lines(colors, "c", 41).Select(b => { ((Paragraph)b).LineSpacing = 1.9; return b; }).ToArray());
        Fill(t.Cells[2][2], Lines(colors, "last row", 3));
        EveryLineIsOnOnePageWhole(Editor(surface, Line(colors, "before"), t, Line(colors, "after")), surface, colors);
    }

    // One paragraph of many lines in a cell, and paragraphs that begin in the middle of the cell's height.
    [AvaloniaTheory]
    [InlineData(CellVerticalAlignment.Top)]
    [InlineData(CellVerticalAlignment.Center)]
    [InlineData(CellVerticalAlignment.Bottom)]
    public void LinesOfOneParagraph_AndAlignedCells(CellVerticalAlignment align)
    {
        var colors = new Colors();
        var t = new TableBlock(1, 2);
        var p = new Paragraph();
        for (int i = 0; i < 70; i++)
            p.Inlines.Add(new Run { Text = new string('\u00A0', 12) + (i < 69 ? "\n" : ""), FontSize = 14, Background = colors.Next($"line {i}") });
        Fill(t.Cells[0][0], p);
        Fill(t.Cells[0][1], Lines(colors, "beside", 33));
        t.Cells[0][1].VerticalAlignment = align;
        EveryLineIsOnOnePageWhole(Editor(Surface.Print, t), Surface.Print, colors);
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void ATableInACell(Surface surface)
    {
        var colors = new Colors();
        var inner = new TableBlock(3, 2);
        Fill(inner.Cells[0][0], Lines(colors, "inner first", 3));
        Fill(inner.Cells[1][0], Lines(colors, "inner tall", 50));
        Fill(inner.Cells[1][1], Lines(colors, "inner beside", 29).Select(b => { ((Paragraph)b).LineSpacing = 2.3; return b; }).ToArray());
        Fill(inner.Cells[2][1], Lines(colors, "inner last", 3));
        var t = new TableBlock(1, 2);
        t.ColumnWidths[0] = 220;
        Fill(t.Cells[0][0], new Block[] { Line(colors, "over"), inner, Line(colors, "under") });
        Fill(t.Cells[0][1], Lines(colors, "outer beside", 45));
        EveryLineIsOnOnePageWhole(Editor(surface, t, Line(colors, "after")), surface, colors);
    }

    // A cell merged down over rows that each fit a page, and higher than a page itself.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void AMergedCell(Surface surface)
    {
        var colors = new Colors();
        var t = new TableBlock(6, 2);
        t.MergeCells(0, 0, 4, 0);
        Fill(t.Cells[0][0], Lines(colors, "merged", 80));
        for (int r = 0; r < 6; r++) Fill(t.Cells[r][1], Lines(colors, $"row {r}", 11));
        EveryLineIsOnOnePageWhole(Editor(surface, Line(colors, "before"), t, Line(colors, "after")), surface, colors);
    }

    // The lines drawn along the page from x to x: where each is from the top of the page's content, and how much of a line one
    // pixel thick in the borders' gray it is (it may lie over two rows of pixels).
    private static (double Y, double Ink)[] Rules((byte[] px, int w, int h) page, double contentTop, double fromX, double toX)
    {
        var rules = new List<(double Y, double Ink)>();
        double ink = 0, at = 0;
        for (int y = 0; y < page.h; y++)
        {
            int lightest = Enumerable.Range((int)fromX, (int)(toX - fromX)).Max(x => (int)page.px[(y * page.w + x) * 4]);
            double here = (255 - lightest) / 127.0;
            ink += here;
            at += here * (y + 0.5 - contentTop);
            if (here < 0.02 && ink > 0) { if (ink > 0.1) rules.Add((at / ink, ink)); (ink, at) = (0, 0); }
        }
        return rules.ToArray();
    }

    // The part of a row on a page is closed, by whole lines: one right at a page's edge lost half of itself to the clip.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCellIsClosedAtThePagesEnds(bool nested)
    {
        var tall = new TableBlock(1, 1);
        Fill(tall.Cells[0][0], Enumerable.Range(0, 100).Select(i => (Block)new Paragraph { Inlines = { new Run { Text = "." } } }).ToArray());
        var t = tall;
        if (nested) { t = new TableBlock(1, 1); t.ColumnWidths[0] = 220; Fill(t.Cells[0][0], tall); }
        var ed = Editor(Surface.Print, t);
        var breaks = ed.EnsurePageBreaks();
        Assert.True(breaks.Count > 2, "one row over three pages or more");
        double x = ed.PagePadLeft + 10 + (nested ? 5 : 0);
        for (int i = 0; i < breaks.Count; i++)
        {
            using var bmp = ed.RenderPrintPage(i);
            var rules = Rules(Pixels(bmp), ed.PagePadTop, x + 20, x + 80);
            Assert.All(rules, r => Assert.InRange(r.Ink, 0.65, 2.1)); // the margin is no whole number of pixels, and cuts a little of it
            if (i > 0) Assert.InRange(rules[0].Y, 0, 1);
            if (i < breaks.Count - 1) Assert.InRange(rules[^1].Y, breaks[i + 1] - breaks[i] - 1, breaks[i + 1] - breaks[i]);
            Assert.Equal(nested && (i == 0 || i == breaks.Count - 1) ? 3 : 2, rules.Length);
        }
    }

    // Rows that move whole meet the page's edges too.
    [AvaloniaFact]
    public void TheEdgeOfARowThatMovedIsAWholeLine_OnBothPages()
    {
        var t = new TableBlock(4, 1);
        t.RowHeights.Clear();
        for (int r = 0; r < 4; r++) t.RowHeights.Add(300);
        var ed = Editor(Surface.Print, t);
        var breaks = ed.EnsurePageBreaks();
        Assert.Equal(2, breaks.Count);
        for (int i = 0; i < 2; i++)
        {
            using var bmp = ed.RenderPrintPage(i);
            var rules = Rules(Pixels(bmp), 0, ed.PagePadLeft + 30, ed.PagePadLeft + 90);
            Assert.Equal(3, rules.Length);
            Assert.All(rules, r => Assert.InRange(r.Ink, 0.65, 2.1));
        }
    }

    // The caret after a table that goes over several pages stood on the page the table begins on, below the paper's edge.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    public void TheCaretAfterATableOverPages_IsAtItsEnd(Surface surface)
    {
        var t = new TableBlock(4, 1);
        t.RowHeights.Clear();
        for (int r = 0; r < 4; r++) t.RowHeights.Add(300);
        var ed = Editor(surface, t);
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        ed._caretBlock = t;
        foreach (bool after in new[] { false, true })
        {
            ed._caretBlockAfter = after;
            rtb.Render(ed);
            var bar = ed._caretBar!.Value;
            var breaks = ed.EnsurePageBreaks();
            Assert.Equal(2, breaks.Count);
            double top = breaks[1] % 300; // the page ends at a row
            if (after) Assert.Equal(ed.MapDocToView(new Point(0, top + 1199)).Y + 1, bar.Bottom, 3);
            else Assert.Equal(ed.MapDocToView(new Point(0, top)).Y, bar.Top, 3);
            Assert.Equal(20, bar.Bottom - bar.Top, 3);
        }
    }

    // A header longer than the page is wide ran off the paper, and a footer over the page's number.
    [AvaloniaFact]
    public void ALongHeaderAndFooter_KeepToTheirPlace()
    {
        var ed = Editor(Surface.Print, new Paragraph());
        ed.ShowPageNumbers = true;
        (int Left, int Right)[] Runs(bool top) // the ink along the margin's middle, by columns with no more than a word's gap
        {
            using var bmp = ed.RenderPrintPage(0);
            var (px, w, h) = Pixels(bmp);
            int from = top ? 0 : h - (int)ed.PagePadBottom, to = top ? (int)ed.PagePadTop : h;
            var found = new List<(int Left, int Right)>();
            for (int x = 0; x < w; x++)
            {
                if (!Enumerable.Range(from, to - from).Any(y => px[(y * w + x) * 4] < 200)) continue;
                if (found.Count > 0 && x - found[^1].Right < 9) found[^1] = (found[^1].Left, x); else found.Add((x, x));
            }
            return found.ToArray();
        }
        var number = Assert.Single(Runs(top: false));
        double right = ed.PagePadLeft + ed.PaperContentWidth;
        ed.PageHeader = ed.PageFooter = string.Join(" ", Enumerable.Repeat("header", 60));
        var header = Assert.Single(Runs(top: true));
        Assert.InRange(header.Right, right - 60, right + 1); // it takes the room there is
        var footer = Runs(top: false);
        Assert.Equal(2, footer.Length);
        Assert.Equal(number, footer[1]);
        Assert.InRange(footer[0].Right, number.Left - 80, number.Left - 9);
        // Short ones are as they were.
        ed.PageHeader = "short";
        Assert.InRange(Assert.Single(Runs(top: true)).Right, ed.PagePadLeft + 15, ed.PagePadLeft + 50);
    }

    // The first page goes on beside a row that moved to the second, in a merged cell with a picture.
    private static (RichEditor Editor, TableBlock Table) ARowThatMoved(Surface surface, Colors colors, params Block[] inTheRow)
    {
        double page = Editor(surface).PaperContentHeight;
        var t = new TableBlock(2, 2);
        t.MergeCells(0, 0, 1, 0);
        Fill(t.Cells[0][0], colors.Picture("up to it", (int)page - 230), colors.Picture("beside the row's top", 110)); // an empty line before each
        Fill(t.Cells[1][1], inTheRow);
        t.RowHeights.Clear();
        t.RowHeights.Add(page - 130);
        t.RowHeights.Add(200);
        return (Editor(surface, new Paragraph { Inlines = { new Run { Text = "top" } } }, t), t);
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    [InlineData(Surface.Print)]
    public void APictureBesideARowThatMoved(Surface surface)
    {
        var colors = new Colors();
        EveryLineIsOnOnePageWhole(ARowThatMoved(surface, colors, Lines(colors, "moved", 3)).Editor, surface, colors);
    }

    // Each page draws the cell of the caret to find it, on the page it is on or not: only the bar may show.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    public void TheCellOfTheCaret_ShowsNothingOnOtherPages(Surface surface)
    {
        var t = new TableBlock(3, 1);
        Paragraph Q(int i) => new() { IsQuote = true, Background = Brushes.LightBlue, Inlines = { new Run { Text = "quote " + i } } };
        Fill(t.Cells[0][0], Enumerable.Range(0, 6).Select(i => (Block)Q(i)).ToArray());
        t.Cells[0][0].Background = Brushes.LightYellow;
        Fill(t.Cells[1][0], Enumerable.Range(0, 100).Select(i => (Block)Q(i)).ToArray());
        Fill(t.Cells[2][0], new Paragraph { ListType = ListKind.Ordered, Inlines = { new Run { Text = "last" } } });
        var ed = Editor(surface, new Paragraph { Inlines = { new Run { Text = "top" } } }, t);
        byte[] Shot()
        {
            using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
            rtb.Render(ed);
            return Pixels(rtb).px;
        }
        void SameWithTheCaretIn(params Paragraph[] places)
        {
            ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[0], 0);
            var plain = Shot();
            foreach (var p in places)
            {
                ed.PlaceCaretAt(p, 0);
                Assert.True(plain.AsSpan().SequenceEqual(Shot()), "drawn otherwise with the caret in it");
            }
        }
        SameWithTheCaretIn(t.Cells[0][0].Para, (Paragraph)t.Cells[1][0].Blocks[50], t.Cells[2][0].Para);

        (ed, t) = ARowThatMoved(surface, new Colors(), Q(0), Q(1));
        var breaks = ed.EnsurePageBreaks();
        Assert.True(breaks.Count == 2 && breaks.EndOf(0) > breaks[1] + RichEditor.NoChromePageGap, "the picture ends on the first page");
        SameWithTheCaretIn(t.Cells[1][1].Para);
    }

    // Any table: rows of any height, merged or not, tables in cells and in their lines. And with the tables in lines that may be
    // taller than a page.
    private static (RichEditor Editor, Colors Colors) RandomDocument(int seed, Surface surface, bool inLines = false)
    {
        Random rnd = new(seed), line = new(seed);
        var colors = new Colors();
        Paragraph Text(string what)
        {
            var p = Line(colors, what);
            p.LineSpacing = new[] { 1.0, 1.6, 2.3 }[rnd.Next(3)];
            if (rnd.Next(6) == 0) p.MarginTop = rnd.Next(30);
            for (int i = rnd.Next(4); i > 0; i--)
            {
                ((Run)p.Inlines[^1]).Text += "\n";
                p.Inlines.Add(new Run { Text = new string('\u00A0', 12), FontSize = 14, Background = colors.Next(what + "+") });
            }
            if (rnd.Next(3) == 0) p.Background = colors.Fill();
            return p;
        }
        Paragraph InLines(string name) // of tables that fit a page
        {
            var p = new Paragraph();
            for (int n = rnd.Next(1, 3); n > 0; n--)
            {
                var small = new TableBlock(rnd.Next(1, 4), 1);
                small.ColumnWidths[0] = 90;
                for (int r = 0; r < small.Rows; r++) Fill(small.Cells[r][0], Text($"{name}~{n}/{r}"));
                p.Inlines.Add(new InlineTable { Table = small });
                if (rnd.Next(2) == 0) p.Inlines.Add(new Run { Text = "\n" });
            }
            return p;
        }
        TableBlock Table(int depth, string name, int budget)
        {
            var t = new TableBlock(rnd.Next(1, 5), rnd.Next(1, depth == 0 ? 4 : 3));
            for (int c = 0; c < t.Columns; c++) t.ColumnWidths[c] = c > 0 || depth == 2 ? 90 : depth == 1 ? 195 : 300; // room for the tables in it
            if (rnd.Next(2) == 0 && t.Rows > 1) { int r = rnd.Next(t.Rows - 1); t.MergeCells(r, 0, rnd.Next(r + 1, t.Rows), 0); }
            for (int r = 0; r < t.Rows; r++)
                for (int c = 0; c < t.Columns; c++)
                {
                    if (t.IsCovered(r, c)) continue;
                    var blocks = new List<Block>();
                    for (int n = rnd.Next(3) == 0 ? rnd.Next(budget) : rnd.Next(1, 4); n >= 0; n--)
                        blocks.Add(depth < 2 && c == 0 && rnd.Next(8) == 0 ? InLines($"{name}{r},{c}#{blocks.Count}")
                            : depth < 2 && c == 0 && rnd.Next(12) == 0 ? In(Table(depth + 1, $"{name}{r},{c}/", budget / 3), 2)
                            : rnd.Next(12) switch { 0 => new DividerBlock(), 1 => colors.Picture("a picture", rnd.Next(20, 250)), _ => Text($"{name}{r},{c}#{blocks.Count}") });
                    Fill(t.Cells[r][c], blocks.ToArray());
                    t.Cells[r][c].VerticalAlignment = (CellVerticalAlignment)rnd.Next(3);
                }
            return t;
        }
        Block In(TableBlock t, int oneIn)
        {
            if (!inLines || line.Next(oneIn) > 0) return t;
            var p = new Paragraph { Inlines = { new InlineTable { Table = t } } };
            if (line.Next(3) == 0) p.Inlines.Insert(0, new Run { Text = "a" });
            if (line.Next(3) != 0) return p;
            p.Inlines.Add(new Run { Text = "b\n" });
            p.Inlines.Add(Line(colors, "under a table").Inlines[0]);
            return p;
        }
        return (Editor(surface, Text("before"), In(Table(0, "", 24), 1), Text("after")), colors);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomTables(int part)
    {
        for (int seed = part * 1000; seed < part * 1000 + 30; seed++)
        {
            var (ed, colors) = RandomDocument(seed, Surface.Print);
            try { EveryLineIsOnOnePageWhole(ed, Surface.Print, colors); }
            catch (Exception e) { throw new Xunit.Sdk.XunitException($"seed {seed}: {e.Message}"); }
        }
    }

    // A table taller than a page in a line of text: what its page did not hold was on none (until 1.5).
    [AvaloniaTheory]
    [InlineData(5, Surface.Print)]
    [InlineData(6, Surface.PageView)]
    [InlineData(7, Surface.PageViewWithoutPaper)]
    public void RandomTablesInLines(int part, Surface surface)
    {
        int over = 0;
        for (int seed = part * 1000; seed < part * 1000 + 20; seed++)
        {
            var (ed, colors) = RandomDocument(seed, surface, inLines: true);
            if (ed.EnsurePageBreaks().Count > 2) over++;
            try { EveryLineIsOnOnePageWhole(ed, surface, colors); }
            catch (Exception e) { throw new Xunit.Sdk.XunitException($"seed {seed}: {e.Message}"); }
        }
        Assert.True(over > 3, $"{over} documents over two pages");
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView, false)]
    [InlineData(Surface.PageViewWithoutPaper, false)]
    [InlineData(Surface.Print, false)]
    [InlineData(Surface.PageView, true)]
    [InlineData(Surface.Print, true)]
    public void ATableInALine_GoesOnOverThePages(Surface surface, bool inACell)
    {
        var colors = new Colors();
        var tall = new TableBlock(12, 2);
        for (int r = 0; r < 12; r++)
        {
            Fill(tall.Cells[r][0], colors.Picture($"picture {r}", 130));
            Fill(tall.Cells[r][1], Lines(colors, $"row {r}", 3));
        }
        var line = new Paragraph { Inlines = { new Run { Text = "a" }, new InlineTable { Table = tall }, new Run { Text = "b" } } };
        Block block = line;
        if (inACell)
        {
            var t = new TableBlock(1, 2);
            t.ColumnWidths[0] = 300;
            Fill(t.Cells[0][0], line);
            Fill(t.Cells[0][1], Lines(colors, "beside", 40));
            block = t;
        }
        var ed = Editor(surface, Line(colors, "before"), block, Line(colors, "after"));
        Assert.True(ed.EnsurePageBreaks().Count >= 3, $"{ed.EnsurePageBreaks().Count} pages");
        EveryLineIsOnOnePageWhole(ed, surface, colors);
    }

    // The line is taller than a page, and the table in it is not: by the room around it, or for a picture beside it. It stands at
    // the foot of the line, and was drawn on each page the line is on, or on none.
    [AvaloniaTheory]
    [InlineData(Surface.PageView, false, false)]
    [InlineData(Surface.PageView, false, true)]
    [InlineData(Surface.PageView, true, false)]
    [InlineData(Surface.PageView, true, true)]
    [InlineData(Surface.PageViewWithoutPaper, false, true)]
    [InlineData(Surface.PageViewWithoutPaper, true, false)]
    [InlineData(Surface.Print, false, true)]
    [InlineData(Surface.Print, true, true)]
    public void ATableThatFitsAPage_InALineThatDoesNot(Surface surface, bool besideAPicture, bool inACell)
    {
        var colors = new Colors();
        double page = Editor(surface).PaperContentHeight;
        var fits = new TableBlock(3, 1);
        fits.ColumnWidths[0] = 120;
        fits.RowHeights.Clear();
        for (int r = 0; r < 3; r++) { fits.RowHeights.Add(besideAPicture ? 60 : (page - 1) / 3); Fill(fits.Cells[r][0], Lines(colors, $"row {r}", besideAPicture ? 1 : 7, 13)); }
        var line = new Paragraph { Inlines = { new InlineTable { Table = fits } } };
        if (besideAPicture) line.Inlines.Insert(0, new InlineImage { Width = 40, Height = page + 300 });
        Block block = line;
        if (inACell)
        {
            var around = new TableBlock(1, 2);
            around.ColumnWidths[0] = around.ColumnWidths[1] = 200;
            Fill(around.Cells[0][0], line);
            Fill(around.Cells[0][1], Lines(colors, "beside", 24, 23)); // one of them goes on below where the page ends for the table
            block = around;
        }
        var ed = Editor(surface, Line(colors, "before"), block, Line(colors, "after"));
        Assert.True(ed.ParagraphHeight(line, 190) is var height && height > page + 0.5 && (besideAPicture || height < page + 4), $"the line is {height} high, the page {page}"); // 4 around the table
        EveryLineIsOnOnePageWhole(ed, surface, colors);
    }

    // Of the tables in a line the tallest sets where the pages end, in whatever line and place it is.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATallTableAfterOthers_InItsParagraph(bool inACell)
    {
        var colors = new Colors();
        TableBlock Small(string name, int rows, int fontSize = 14)
        {
            var t = new TableBlock(rows, 1);
            t.ColumnWidths[0] = 90;
            for (int r = 0; r < rows; r++) Fill(t.Cells[r][0], Line(colors, $"{name} {r}", fontSize));
            return t;
        }
        var line = new Paragraph { Inlines = { new InlineTable { Table = Small("above", 7) }, new Run { Text = "\n" }, new InlineTable { Table = Small("beside", 5, 17) }, new InlineTable { Table = Small("tall", 50) }, new Run { Text = "\n" }, new InlineTable { Table = Small("taller", 70, 15) } } };
        Block block = line;
        if (inACell)
        {
            var around = new TableBlock(1, 2);
            around.ColumnWidths[0] = 260;
            Fill(around.Cells[0][0], line);
            Fill(around.Cells[0][1], Lines(colors, "at the side", 30, 19));
            block = around;
        }
        var ed = Editor(Surface.Print, Line(colors, "before"), block, Line(colors, "after"));
        Assert.True(ed.EnsurePageBreaks().Count > 2);
        EveryLineIsOnOnePageWhole(ed, Surface.Print, colors);
    }

    // Text beside such a table stands at its foot, where the table ends: there it is drawn, once, and there are its caret and
    // its clicks.
    [AvaloniaTheory]
    [InlineData(Surface.PageView, false)]
    [InlineData(Surface.PageView, true)]
    [InlineData(Surface.PageViewWithoutPaper, false)]
    public void TextBesideATallTable_IsAtItsFoot(Surface surface, bool inACell)
    {
        var tall = new TableBlock(60, 1);
        tall.ColumnWidths[0] = 120;
        for (int r = 0; r < 60; r++) Fill(tall.Cells[r][0], new Paragraph { Inlines = { new Run { Text = "row " + r } } });
        var line = new Paragraph { Inlines = { new InlineTable { Table = tall }, new Run { Text = "MMMM", FontSize = 20, Foreground = Brushes.Red } } };
        Block block = line;
        if (inACell) { var around = new TableBlock(1, 1); around.ColumnWidths[0] = 400; Fill(around.Cells[0][0], line); block = around; }
        var ed = Editor(surface, new Paragraph(), block, new Paragraph());
        int n = ed.EnsurePageBreaks().Count;
        Assert.True(n > 2);
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        rtb.Render(ed);
        var (px, w, h) = Pixels(rtb);
        var drawn = Enumerable.Range(0, w * h).Where(i => px[i * 4 + 2] > 200 && px[i * 4] < 60 && px[i * 4 + 1] < 60).Select(i => (X: i % w, Y: i / w)).ToArray();
        int left = drawn.Min(d => d.X), right = drawn.Max(d => d.X), top = drawn.Min(d => d.Y), bottom = drawn.Max(d => d.Y);
        Assert.InRange(bottom - top, 10, 24); // whole, and once
        Assert.True(top > ed.MapDocToView(new Point(0, ed.EnsurePageBreaks()[n - 1] + 0.01)).Y, "not on the last page");

        var hit = ed.GetPositionFromPoint(ed.MapViewToDoc(new Point((left + right) / 2.0, (top + bottom) / 2.0)));
        Assert.Same(line, hit.Paragraph);
        Assert.Equal(3, hit.Offset);
        ed.PlaceCaretAt(line, 3);
        rtb.Render(ed);
        var bar = ed._caretBar!.Value;
        Assert.True(bar.X > left && bar.X < right && bar.Top <= top + 1 && bar.Bottom >= bottom && bar.Bottom - bar.Top < 60, $"the caret is {bar}, the letters from {left}, {top} to {right}, {bottom}");
    }

    // The caret goes to the page it is for the most part on: where the last page has but one row, lower than the text beside
    // the table, the top of the caret is on the page before.
    [AvaloniaFact]
    public void TheCaretBesideALastRow_LowerThanIt()
    {
        for (int rows = 30; ; rows++)
        {
            var tall = new TableBlock(rows, 1);
            tall.ColumnWidths[0] = 120;
            for (int r = 0; r < rows; r++) Fill(tall.Cells[r][0], new Paragraph { Inlines = { new Run { Text = "row " + r, FontSize = 8 } } });
            var line = new Paragraph { Inlines = { new InlineTable { Table = tall }, new Run { Text = "M", FontSize = 20 } } };
            var ed = Editor(Surface.PageView, line);
            var breaks = ed.EnsurePageBreaks();
            double left = ed.ParagraphHeight(line, 300) - breaks[^1];
            if (breaks.Count < 2 || left > 40) { Assert.True(rows < 90); continue; }
            ed.PlaceCaretAt(line, 2);
            using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
            rtb.Render(ed);
            var bar = ed._caretBar!.Value;
            double page = ed.MapDocToView(new Point(0, breaks[^1] + 0.01)).Y;
            Assert.True(bar.Top < page - 1, $"the caret {bar} is no higher than the row at {page}: vacuous");
            Assert.InRange((bar.Top + bar.Bottom) / 2, page, page + 40);
            return;
        }
    }

    // In each column of a table in a line, a press under the last line a page shows there is on that line, and one over the
    // first is on the first: where the columns' lines do not end at one height the page ends at another in each.
    [AvaloniaTheory]
    [InlineData(false, Surface.PageView)]
    [InlineData(true, Surface.PageView)]
    [InlineData(false, Surface.PageViewWithoutPaper)]
    [InlineData(true, Surface.PageViewWithoutPaper)]
    public void AColumnOfATableInALine_EndsWhereItsLinesDo(bool inACell, Surface surface)
    {
        var colors = new Colors();
        var tall = new TableBlock(1, 2);
        tall.ColumnWidths[0] = tall.ColumnWidths[1] = 110;
        Fill(tall.Cells[0][0], Lines(colors, "high", 34, 26));
        Fill(tall.Cells[0][1], Lines(colors, "low", 60));
        var line = new Paragraph { Inlines = { new InlineImage { Width = 70, Height = 10 }, new InlineTable { Table = tall } } };
        Block block = line;
        if (inACell) { var around = new TableBlock(1, 1); around.ColumnWidths[0] = 380; Fill(around.Cells[0][0], line); block = around; }
        else line.Indent = 40;
        var ed = Editor(surface, block);
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        rtb.Render(ed);
        var (px, w, h) = Pixels(rtb);
        var breaks = ed.EnsurePageBreaks();
        Assert.True(breaks.Count > 2 && Enumerable.Range(0, breaks.Count - 1).Any(i => breaks.EndOf(i) > breaks[i + 1] + 8), "the columns end at one height");
        var tops = Enumerable.Range(0, breaks.Count).Select(i => ed.MapDocToView(new Point(0, breaks[i] + 0.01)).Y).Append(h).ToArray();
        int pressed = 0;
        for (int c = 0; c < 2; c++)
        {
            var lines = tall.Cells[0][c].Blocks.Cast<Paragraph>().Select(p => (P: p, Rgb: ((ISolidColorBrush)((Run)p.Inlines[0]).Background!).Color.ToUInt32())).ToDictionary(l => l.Rgb, l => l.P);
            for (int page = 0; page < breaks.Count; page++)
            {
                (Paragraph P, int X, int Y)? first = null, last = null;
                for (int y = (int)tops[page]; y < (int)tops[page + 1]; y++)
                    for (int x = 0; x < w; x++)
                        if (lines.TryGetValue(BitConverter.ToUInt32(px, (y * w + x) * 4), out var p)) { first ??= (p, x + 20, y); last = (p, x + 20, y); break; }
                if (first == null) continue; // the empty line above the table, and under the shorter column
                if (page < breaks.Count - 1) At(last!.Value, 6, 14, 22);
                if (!ReferenceEquals(first.Value.P, tall.Cells[0][c].Blocks[0])) At(first.Value, -5, -9);
                void At((Paragraph P, int X, int Y) at, params int[] off)
                {
                    foreach (int d in off.Where(d => at.Y + d > tops[page] && at.Y + d < tops[page + 1] - 1)) // not between two pages
                    {
                        pressed++;
                        foreach (int right in new[] { 0, 74 }) // the column is 110 wide
                        {
                            var hit = ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(at.X + right, at.Y + d))).Paragraph;
                            Assert.True(ReferenceEquals(hit, at.P), $"column {c}+{right}, page {page}, {d} from its {(d > 0 ? "last" : "first")} line: on {colors.All.FirstOrDefault(k => lines.TryGetValue(k.Rgb, out var q) && ReferenceEquals(q, hit)).What ?? "no line of the column"}");
                        }
                    }
                }
            }
        }
        Assert.True(pressed >= 8, $"{pressed} presses");
    }

    // The composition of an input method takes a place of its own in the layout, not in the document: looked for where the
    // document has it, the table was on the line of the composition.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATableInALine_BehindAComposition(bool inACell)
    {
        var tall = new TableBlock(60, 1);
        tall.ColumnWidths[0] = 120;
        for (int r = 0; r < 60; r++) Fill(tall.Cells[r][0], new Paragraph { Inlines = { new Run { Text = "row " + r } } });
        var line = new Paragraph { Inlines = { new Run { Text = "a\n" }, new InlineTable { Table = tall } } };
        Block block = line;
        if (inACell) { var around = new TableBlock(1, 1); around.ColumnWidths[0] = 400; Fill(around.Cells[0][0], line); block = around; }
        var ed = Editor(Surface.PageView, new Paragraph(), block);
        double[] Pages() => ed.ComputePageBreaks(ed.ContentLayoutWidth, ed.PaperContentHeight).ToArray();
        var before = Pages();
        Assert.True(before.Length > 2);
        ed.PlaceCaretAt(line, 1);
        ed.SetPreedit("xyz");
        Assert.Equal(before, Pages());
    }

    private static IEnumerable<Paragraph> ParagraphsIn(IEnumerable<Block> blocks) => blocks.SelectMany(b =>
        b is TableBlock t ? t.Cells.SelectMany(r => r).SelectMany(c => ParagraphsIn(c.Blocks))
        : b is Paragraph p ? p.Inlines.OfType<InlineTable>().SelectMany(i => ParagraphsIn(new[] { i.Table })).Prepend(p) : Array.Empty<Paragraph>());

    // A click on a line is in it, and its caret stands on it, on every page of the row.
    [AvaloniaTheory]
    [InlineData(Surface.PageView, 1)]
    [InlineData(Surface.PageView, 2)]
    [InlineData(Surface.PageViewWithoutPaper, 3)]
    [InlineData(Surface.PageViewWithoutPaper, 4)]
    [InlineData(Surface.PageView, 5, true)]
    [InlineData(Surface.PageViewWithoutPaper, 6, true)]
    public void ClicksAndTheCaret_AreWhereTheLineIs(Surface surface, int part, bool inLines = false)
    {
        for (int seed = part * 1000; seed < part * 1000 + 8; seed++) ClicksAndTheCaret(RandomDocument(seed, surface, inLines).Editor, seed);
    }

    public enum InTheLine { Picture, Table, TableBesideAPicture, TableInATable }

    // The caret stands at the foot of a line as tall as what is in it: on the page the line is on, though that may be past
    // where the next one begins. A table in the line is there with it, all its rows.
    [AvaloniaTheory]
    [InlineData(Surface.PageView, InTheLine.Picture)]
    [InlineData(Surface.PageViewWithoutPaper, InTheLine.Picture)]
    [InlineData(Surface.PageView, InTheLine.Table)]
    [InlineData(Surface.PageViewWithoutPaper, InTheLine.Table)]
    [InlineData(Surface.PageView, InTheLine.TableBesideAPicture)]
    [InlineData(Surface.PageView, InTheLine.TableInATable)]
    public void TheCaretInATallLine_IsWhereTheLineIs(Surface surface, InTheLine what)
    {
        var colors = new Colors();
        Paragraph Holding(TableBlock t) => new() { Inlines = { new InlineTable { Table = t } } };
        TableBlock Small(string name, int height, int rows = 3)
        {
            var small = new TableBlock(rows, 1);
            small.RowHeights.Clear();
            for (int r = 0; r < rows; r++)
            {
                small.RowHeights.Add(height / rows);
                Fill(small.Cells[r][0], Line(colors, $"{name} row {r}"));
            }
            return small;
        }
        Paragraph Tall(string name, int height)
        {
            switch (what)
            {
                case InTheLine.Table: return Holding(Small(name, height));
                case InTheLine.TableInATable:
                    var outer = Small(name, height, 2);
                    outer.ColumnWidths[0] = 130;
                    Fill(outer.Cells[1][0], Line(colors, name + " over"), Holding(Small(name + " inner", 60, 2)));
                    return Holding(outer);
                default:
                    var p = what == InTheLine.Picture ? Line(colors, name) : Holding(Small(name, 40, 1));
                    p.Inlines.Insert(0, new InlineImage { Width = 10, Height = height });
                    return p;
            }
        }
        var t = new TableBlock(1, 2);
        t.ColumnWidths[0] = t.ColumnWidths[1] = 200;
        foreach (var (c, height) in what == InTheLine.Picture ? new[] { (0, 96), (1, 86) } : new[] { (0, 120), (1, 165) })
            Fill(t.Cells[0][c], Enumerable.Range(0, what == InTheLine.Picture ? 50 : 30).Select(i => (Block)Tall($"{c} {i}", height)).ToArray());
        var ed = Editor(surface, t);
        var breaks = ed.EnsurePageBreaks();
        Assert.True(Enumerable.Range(0, breaks.Count - 1).Max(i => breaks.EndOf(i) - breaks[i + 1]) > 30, "a line stands that far past a page's end");
        ClicksAndTheCaret(ed, 0);
    }

    // Lines of two cells may begin within a hair of each other. What does so above the next page's start is drawn on that page,
    // not on the one it all but ends: its caret stood at the foot of the page before, and a click on that foot was on it.
    [AvaloniaTheory]
    [InlineData(Surface.PageView, false)]
    [InlineData(Surface.PageView, true)]
    [InlineData(Surface.PageViewWithoutPaper, false)]
    [InlineData(Surface.PageViewWithoutPaper, true)]
    public void WhatBeginsAHairAboveTheNextPage_IsOnThatPage(Surface surface, bool aPicture)
    {
        var colors = new Colors();
        Paragraph first = Line(colors, "first"), last = Line(colors, "last of the page"), high = Line(colors, "high", 26);
        ImageBlock over = colors.Picture("over them", 400), beside = colors.Picture("beside", 400);
        var next = new List<Block> { first, over, last };
        if (aPicture) next.Add(colors.Picture("first of the next", 20));
        else { ((Run)last.Inlines[0]).Text += "\n"; last.Inlines.Add(Line(colors, "first of the next").Inlines[0]); }
        var t = new TableBlock(1, 2);
        t.ColumnWidths[0] = t.ColumnWidths[1] = 200;
        Fill(t.Cells[0][0], next.Concat(Lines(colors, "low", 60)).ToArray());
        Fill(t.Cells[0][1], new Block[] { Line(colors, "first beside"), beside, high }.Concat(Lines(colors, "high", 30, 26)).ToArray());
        var ed = Editor(surface, t);
        double low = ed.ParagraphHeight(first, 190), top = FirstLineIn(t, ed) + low;
        double start = ed.PaperContentHeight - (low + ed.ParagraphHeight(high, 190)) / 2; // the low one has room there, the high one has not
        beside.Height = start - top;
        over.Height = start - top - low - 0.2;
        ed = Editor(surface, t);
        Assert.Equal(start, ed.EnsurePageBreaks()[1], 3);
        ClicksAndTheCaret(ed, 0);
        if (!aPicture)
        {
            ed.PlaceCaretAt(last, 14);
            using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
            rtb.Render(ed);
            Assert.InRange(ed._caretBar!.Value.Top, ed.MapDocToView(new Point(0, start + 0.01)).Y - 1, ed.MapDocToView(new Point(0, start + low)).Y);
        }
        foreach (double under in new[] { 4, 30 })
        {
            var at = ed.MapDocToView(new Point(40, start - 0.01));
            var hit = ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(at.X, at.Y + under)));
            Assert.True(ReferenceEquals(last, hit.Paragraph) && hit.Offset <= 12, "a click under the page is on what the next one starts with");
        }
    }

    // A table in a line that is taller than a page goes on over the pages, and the caret with it.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    public void TheCaretInATableInALine_TallerThanAPage(Surface surface)
    {
        var colors = new Colors();
        var tall = new TableBlock(60, 1);
        for (int r = 0; r < 60; r++) Fill(tall.Cells[r][0], Line(colors, "row " + r));
        var t = new TableBlock(1, 2);
        t.ColumnWidths[0] = t.ColumnWidths[1] = 200;
        Fill(t.Cells[0][0], new Paragraph { Inlines = { new InlineTable { Table = tall } } });
        Fill(t.Cells[0][1], Lines(colors, "beside", 80));
        var ed = Editor(surface, t);
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        rtb.Render(ed);
        var (px, w, h) = Pixels(rtb);
        var pages = new HashSet<int>();
        foreach (int r in new[] { 5, 35, 55 })
        {
            uint rgb = colors.All.First(c => c.What == "row " + r).Rgb;
            var rows = Enumerable.Range(0, h).Where(y => Enumerable.Range(0, w).Any(x => BitConverter.ToUInt32(px, (y * w + x) * 4) == rgb)).ToArray();
            Assert.InRange(rows[^1] - rows[0], 10, 30); // on one page
            ed.PlaceCaretAt(tall.Cells[r][0].Para, 1);
            rtb.Render(ed);
            Assert.InRange((ed._caretBar!.Value.Top + ed._caretBar!.Value.Bottom) / 2, rows[0], rows[^1]);
            pages.Add(Enumerable.Range(0, ed.EnsurePageBreaks().Count).Last(i => ed.MapDocToView(new Point(0, ed.EnsurePageBreaks()[i])).Y < rows[0]));
        }
        Assert.Equal(3, pages.Count);
    }

    // The top of the first lines of a table's first row, in the document.
    private static double FirstLineIn(TableBlock t, RichEditor ed)
    {
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        rtb.Render(ed);
        var (edge, _, _, height) = ed._rowBoundaries.First(b => ReferenceEquals(b.tb, t) && b.rowIndex == 0);
        return edge.Y + 3 - height + RichEditor.CellInset;
    }

    // Without paper a page is as high as what it holds. It ended where the paper would have: a line taller than that, with
    // something under it in the same table, was cut there, and the room of the rest was left empty.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutPaper_ALineTallerThanAPageIsWhole(bool aRowUnderIt)
    {
        var colors = new Colors();
        var tall = new InlineImage { Width = 40, Height = 1500 };
        tall.SetImageData(colors.Picture("the picture", 1500).RawBytes!, "image/png");
        var line = new Paragraph { Inlines = { tall } };
        var t = new TableBlock(aRowUnderIt ? 2 : 1, 1);
        if (aRowUnderIt) { Fill(t.Cells[0][0], line); Fill(t.Cells[1][0], Line(colors, "the next row")); }
        else Fill(t.Cells[0][0], line, Line(colors, "under it"));
        var ed = Editor(Surface.PageViewWithoutPaper, Line(colors, "before"), t, Line(colors, "after"));
        var pages = ed.EnsurePageBreaks();
        Assert.True(pages[^1] - pages[^2] > ed.PaperContentHeight * 1.5, string.Join(", ", pages));
        EveryLineIsOnOnePageWhole(ed, Surface.PageViewWithoutPaper, colors);
    }

    // A click on the margin below a page that ends inside the cells is on the last line there, in the cell above the pointer,
    // and on no edge that could be dragged.
    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.PageViewWithoutPaper)]
    public void AClickBelowThePage_IsOnTheLastLineOfTheCellThere(Surface surface)
    {
        var colors = new Colors();
        var t = new TableBlock(1, 4);
        t.ColumnWidths[0] = t.ColumnWidths[1] = t.ColumnWidths[2] = t.ColumnWidths[3] = 110;
        Fill(t.Cells[0][0], Lines(colors, "a", 60));
        Fill(t.Cells[0][1], Lines(colors, "b", 37, 26));
        Fill(t.Cells[0][2], Lines(colors, "c", 60, 17));
        Fill(t.Cells[0][3], Enumerable.Range(0, 20).Select(i =>
        {
            var small = new TableBlock(2, 1);
            small.RowHeights.Clear();
            for (int r = 0; r < 2; r++) { small.RowHeights.Add(50); Fill(small.Cells[r][0], Line(colors, $"d {i} row {r}")); }
            return (Block)new Paragraph { Inlines = { new InlineTable { Table = small } } };
        }).ToArray());
        var ed = Editor(surface, t);
        var breaks = ed.EnsurePageBreaks();
        Assert.True(breaks.Count > 2);
        double first = FirstLineIn(t, ed);
        int below = 0;
        for (int page = 0; page + 1 < breaks.Count; page++)
            for (int c = 0; c < 4; c++)
            {
                double bottom = first;
                Paragraph? last = null;
                foreach (var p in t.Cells[0][c].Blocks.Cast<Paragraph>().TakeWhile(_ => bottom < breaks[page + 1] - 0.5))
                    (last, bottom) = (p, bottom + ed.ParagraphHeight(p, 100));
                if (bottom > breaks[page + 1] + 1) below++;
                if (bottom > breaks[page + 1] - 0.5 && last!.Inlines[0] is InlineTable it) last = it.Table.Cells[1][0].Para;
                var foot = ed.MapDocToView(new Point(10 + c * 110 + 20, breaks[page]));
                foreach (double y in surface == Surface.PageView ? new[] { ed.PaperContentHeight + 8, ed.PaperContentHeight + ed.PagePadBottom - 3 }
                    : new[] { breaks.EndOf(page) - breaks[page] + 8, breaks.EndOf(page) - breaks[page] + RichEditor.NoChromePageGap - 3 })
                {
                    var doc = ed.MapViewToDoc(new Point(foot.X, foot.Y + y));
                    var hit = ed.GetPositionFromPoint(doc).Paragraph!;
                    Assert.True(ReferenceEquals(last, hit), $"page {page}, cell {c}, {y}: not on the last line there but on {colors.All.FirstOrDefault(k => hit.Inlines[0] is Run { Background: ISolidColorBrush b } && k.Rgb == b.Color.ToUInt32()).What}");
                    Assert.DoesNotContain(ed._rowBoundaries, b => b.rect.Contains(doc));
                }
            }
        Assert.True(below > 2, "no line goes on below the next page's start");
    }

    private static void ClicksAndTheCaret(RichEditor ed, int seed)
    {
        using var rtb = new RenderTargetBitmap(new PixelSize(700, (int)Math.Ceiling(ed.Bounds.Height)));
        rtb.Render(ed);
        var plain = Pixels(rtb);
        var (px, w, h) = plain;
        var boxes = new Dictionary<uint, (int Left, int Top, int Right, int Bottom)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint c = BitConverter.ToUInt32(px, (y * w + x) * 4);
                boxes[c] = boxes.TryGetValue(c, out var b) ? (Math.Min(b.Left, x), b.Top, Math.Max(b.Right, x), y) : (x, y, x, y);
            }

        var runs = new List<(Paragraph P, int Offset, uint Rgb)>();
        foreach (var p in ParagraphsIn(ed.Document!.Blocks))
        {
            int at = 0;
            foreach (var inline in p.Inlines)
            {
                if (inline is Run { Background: ISolidColorBrush b }) runs.Add((p, at, b.Color.ToUInt32()));
                at += inline is Run r ? r.Text!.Length : 1;
            }
        }
        var rnd = new Random(seed);
        var asked = new Avalonia.Input.TextInput.TextInputMethodClientRequestedEventArgs { RoutedEvent = Avalonia.Input.InputElement.TextInputMethodClientRequestedEvent };
        ed.RaiseEvent(asked);
        var scrolls = new List<Rect>();
        ed.AddHandler(Avalonia.Controls.Control.RequestBringIntoViewEvent, (object? _, Avalonia.Controls.RequestBringIntoViewEventArgs e) => scrolls.Add(e.TargetRect));
        var pageEnds = ed.EnsurePageBreaks().Skip(1).Select(y => ed.MapDocToView(new Point(0, y - 0.01)).Y).ToArray();
        foreach (var (p, offset, rgb) in runs)
        {
            var box = boxes[rgb];
            // High and low in it: a page may end between the two. (The color of a line reaches over a low line box.)
            foreach (int y in new[] { box.Top + 3, box.Top + 14 })
            {
                var hit = ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(box.Left + 20, y)));
                Assert.True(ReferenceEquals(hit.Paragraph, p) && hit.Offset >= offset && hit.Offset <= offset + 12,
                    $"seed {seed}: a click at {y} in {box} went elsewhere (offset {hit.Offset}, not {offset}..)");
            }
            if (!pageEnds.Any(y => y > box.Top - 100 && y < box.Bottom) && rnd.Next(runs.Count) >= 12) continue; // every line at a page's end
            ed.PlaceCaretAt(p, offset + 2);
            ed.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Right });
            scrolls.Clear();
            rtb.Render(ed);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.True(ed._caretBar is { } bar && (bar.Top + bar.Bottom) / 2 is var middle && middle > box.Top + 5 && middle < box.Bottom - 5 && bar.X > box.Left && bar.X < box.Right,
                $"seed {seed}: the caret {ed._caretBar} is not in {box}");
            Assert.Equal(new Point(ed._caretBar!.Value.X, ed._caretBar!.Value.Top), asked.Client!.CursorRectangle.TopLeft); // where an input method opens its window
            Assert.True(Assert.Single(scrolls) is var to && to.Y <= ed._caretBar!.Value.Top && to.Bottom >= ed._caretBar!.Value.Bottom, $"seed {seed}: the view goes to {scrolls[0]}, not to the caret {ed._caretBar}");
            var now = Pixels(rtb).px; // a bitmap of many pages is not the same to the last bit each time
            Assert.True(px.AsSpan().SequenceEqual(now) || !px.Where((c, i) => Math.Abs(c - now[i]) > 2).Any(), $"seed {seed}: drawn otherwise with the caret in it");
        }
    }
}
