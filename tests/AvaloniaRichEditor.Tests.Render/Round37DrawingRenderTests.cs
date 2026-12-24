using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>Round 37 (2026-12-23): cells and blocks off the screen are no longer drawn, and the selection's paragraphs are
/// kept between paints. Neither may show: each view is compared with one drawn whole.</summary>
public class Round37DrawingRenderTests
{
    private const int W = 700, H = 400;

    private static Paragraph P(string text, ListKind list = ListKind.None) => new() { ListType = list, Inlines = { new Run { Text = text, FontSize = 10 } } };

    private static TableBlock Table(int rows, int cols, string name)
    {
        var t = new TableBlock(rows, cols);
        for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) t.Cells[r][c].Para.Inlines.Add(new Run { Text = $"{name}{r}.{c}", FontSize = 10 });
        return t;
    }

    // Tables with merges, fills and alignment, and cells holding lists, pictures, rules and tables.
    private static FlowDocument Doc()
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(P("first"));
        var big = Table(60, 3, "r");
        for (int r = 0; r < 60; r += 7) big.Cells[r][1].Background = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(200, (byte)(r * 4), 90));
        big.RowSpans[4][0] = 30; big.ColSpans[40][1] = 2;
        big.EnsureSpanConsistency();
        big.Cells[4][0].VerticalAlignment = CellVerticalAlignment.Center;
        doc.Blocks.Add(big);
        doc.Blocks.Add(P("between"));
        var one = new TableBlock(1, 1);
        var cell = one.Cells[0][0].Blocks;
        cell.Clear();
        for (int i = 0; i < 90; i++)
        {
            cell.Add(P($"item {i}{(i % 9 == 4 ? "\nits second line" : "")}", i % 13 == 12 ? ListKind.None : ListKind.Ordered));
            if (i % 20 == 10) cell.Add(new DividerBlock());
            if (i % 30 == 15) { var img = new ImageBlock { Width = 120, Height = 90 }; img.SetImageData(Bmp(), "image/bmp"); cell.Add(img); cell.Add(P("")); }
            if (i % 30 == 20) { var nested = Table(25, 2, "n"); cell.Add(nested); cell.Add(P("after nested")); }
        }
        var host = P("inline "); host.Inlines.Add(new InlineTable { Table = Table(12, 2, "i") }); host.Inlines.Add(new Run { Text = " tail", FontSize = 10 });
        cell.Add(host);
        doc.Blocks.Add(one);
        doc.Blocks.Add(P("last"));
        return doc;
    }

    private static byte[] Bmp()
    {
        const int w = 40, h = 30, stride = 120, size = 54 + stride * h;
        var b = new byte[size];
        for (int i = 54; i < size; i++) b[i] = (byte)(i * 7);
        b[0] = (byte)'B'; b[1] = (byte)'M'; b[26] = 1; b[28] = 24;
        void I(int v, int at) => BitConverter.GetBytes(v).CopyTo(b, at);
        I(size, 2); I(54, 10); I(40, 14); I(w, 18); I(h, 22); I(stride * h, 34);
        return b;
    }

    private static byte[] Pixels(Visual v, int w, int h)
    {
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
        rtb.Render(v);
        var px = new byte[w * h * 4];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { rtb.CopyPixels(new PixelRect(0, 0, w, h), pin.AddrOfPinnedObject(), px.Length, w * 4); } finally { pin.Free(); }
        return px;
    }

    private static RichEditor Editor(FlowDocument doc, RichEditorViewMode mode, bool select)
    {
        var ed = new RichEditor { Document = doc, ViewMode = mode, PageSize = RichEditorPageSize.A4, CanvasBackground = Brushes.White };
        if (select)
        {
            ed.PlaceCaretAt(((TableBlock)doc.Blocks[1]).Cells[50][1].Para, 1);
            ed.SelectAll();
        }
        return ed;
    }

    // An untemplated ScrollViewer has no viewport, so nothing would be left out (see LayoutCacheProbeTests.D).
    private static void Themed(Action test)
    {
        var theme = new Avalonia.Themes.Fluent.FluentTheme();
        Application.Current!.Styles.Add(theme);
        try { test(); }
        finally { Application.Current!.Styles.Remove(theme); }
    }

    [AvaloniaTheory]
    [InlineData(RichEditorViewMode.Continuous, false)]
    [InlineData(RichEditorViewMode.Continuous, true)]
    [InlineData(RichEditorViewMode.Page, false)]
    [InlineData(RichEditorViewMode.Page, true)]
    public void WhatShows_IsAsWhenAllIsDrawn(RichEditorViewMode mode, bool select) => Themed(() =>
    {
        int w = mode == RichEditorViewMode.Page ? 900 : W;
        var whole = Editor(Doc(), mode, select);
        whole.Measure(new Size(w, double.PositiveInfinity));
        int full = (int)Math.Ceiling(whole.DesiredSize.Height);
        whole.Arrange(new Rect(0, 0, w, full));
        var all = Pixels(whole, w, full);

        var ed = Editor(Doc(), mode, select);
        var sv = new ScrollViewer { Content = ed, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden };
        var window = new Window { Width = w, Height = H, Content = sv, Background = Brushes.White };
        window.Show();
        window.UpdateLayout();
        Assert.True(sv.Extent.Height > 4 * H, $"extent {sv.Extent}, {full}");
        // Something is left out, or the comparison says nothing. (The first page takes in most of the first table.)
        Pixels(sv, w, H);
        if (mode == RichEditorViewMode.Continuous) Assert.InRange(ed.LayoutCacheCount, 1, 150);
        for (int y = 0; y + H <= full; y += 370)
        {
            sv.Offset = new Vector(0, y);
            window.UpdateLayout();
            var seen = Pixels(sv, w, H);
            Assert.Equal(y, sv.Offset.Y);
            int differ = 0, firstRow = -1;
            for (int i = 0; i < seen.Length; i += 4)
                if (Math.Abs(seen[i] - all[y * w * 4 + i]) + Math.Abs(seen[i + 1] - all[y * w * 4 + i + 1]) + Math.Abs(seen[i + 2] - all[y * w * 4 + i + 2]) > 6)
                { differ++; if (firstRow < 0) firstRow = i / 4 / w; }
            Assert.True(differ == 0, $"at {y}: {differ} pixels differ, from row {firstRow}");
        }
        window.Content = null;
    });

    // A table that moved whole to the next page left its top line on this one, when the pages were printed from the
    // continuous view — a bare RichEditor's own.
    // Seen when the page ends between two pixels, so at several heights.
    [AvaloniaTheory]
    [InlineData(61.3), InlineData(61.55), InlineData(61.8), InlineData(57.97)]
    public void PrintedFromEitherView_APageIsTheSame(double row)
    {
        FlowDocument Pages()
        {
            var d = new FlowDocument();
            for (int i = 0; i < 30; i++) d.Blocks.Add(P("line " + i));
            for (int i = 0; i < 8; i++) { var t = Table(3, 2, "t" + i); while (t.RowHeights.Count < 3) t.RowHeights.Add(row); d.Blocks.Add(t); d.Blocks.Add(P("after " + i)); }
            return d;
        }
        byte[][] Print(RichEditorViewMode mode)
        {
            var ed = new RichEditor { Document = Pages(), ViewMode = mode, PageSize = RichEditorPageSize.A4 };
            return Enumerable.Range(0, ed.GetPrintPageCount()).Select(i =>
            {
                using var page = ed.RenderPrintPage(i);
                var px = new byte[page.PixelSize.Width * page.PixelSize.Height * 4];
                var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
                try { page.CopyPixels(new PixelRect(page.PixelSize), pin.AddrOfPinnedObject(), px.Length, page.PixelSize.Width * 4); } finally { pin.Free(); }
                return px;
            }).ToArray();
        }
        var a = Print(RichEditorViewMode.Continuous); var b = Print(RichEditorViewMode.Page);
        Assert.True(a.Length > 2 && a.Length == b.Length);
        for (int i = 0; i < a.Length; i++) Assert.True(a[i].AsSpan().SequenceEqual(b[i]), $"page {i + 1}");
    }

    // An HTML picture is decoded small to see that it can be, its size taken from the header: the same pictures come in, at
    // the same size, as when each was decoded whole — a rule one pixel thin too, which has no height left at that width.
    [AvaloniaTheory]
    [InlineData(40, 30), InlineData(1000, 1), InlineData(1, 1000), InlineData(1, 1), InlineData(3000, 2000), InlineData(17, 4000)]
    public void AnHtmlPicture_ComesInAtItsSize(int w, int h)
    {
        using var sk = new SkiaSharp.SKBitmap(w, h);
        sk.Erase(new SkiaSharp.SKColor(200, 40, 40));
        using var image = SkiaSharp.SKImage.FromBitmap(sk);
        foreach (var f in new[] { SkiaSharp.SKEncodedImageFormat.Png, SkiaSharp.SKEncodedImageFormat.Jpeg, SkiaSharp.SKEncodedImageFormat.Webp })
        {
            byte[] bytes = image.Encode(f, 80).ToArray();
            FlowDocument Read(byte[] b) => Formatters.HtmlDocumentFormatter.ParseHtml($"<p>a</p><img data-are-block=\"1\" src=\"data:image/{f};base64,{Convert.ToBase64String(b)}\">");
            var picture = Read(bytes).Blocks.OfType<ImageBlock>().Single();
            using var whole = new Bitmap(new System.IO.MemoryStream(bytes));
            Assert.Equal((whole.Size.Width, whole.Size.Height), (picture.Width, picture.Height));
            Assert.Null(picture.CachedBitmap);
            // Control: one with its header alone is left out, as it was.
            Assert.Empty(Read(bytes[..Math.Min(40, bytes.Length / 2)]).Blocks.OfType<ImageBlock>());
        }
    }

    // The selection's paragraphs are kept from one paint to the next, so a change of the selection or of the text has to be
    // seen: each paint is compared with a new editor's.
    [AvaloniaFact]
    public void TheSelection_FollowsEveryChange()
    {
        FlowDocument Small() { var d = new FlowDocument(); for (int i = 0; i < 12; i++) d.Blocks.Add(P($"line {i} of the text")); return d; }
        RichEditor Laid(FlowDocument d) { var e = new RichEditor { Document = d, CanvasBackground = Brushes.White }; e.Measure(new Size(W, H)); e.Arrange(new Rect(0, 0, W, H)); return e; }
        var ed = Laid(Small());
        void Select(RichEditor e, int a, int ao, int b, int bo)
        {
            e._selectionStart = new TextPointer((Paragraph)e.Document!.Blocks[a], ao);
            e._selectionEnd = e._caretPosition = new TextPointer((Paragraph)e.Document.Blocks[b], bo);
        }
        void Same(string what, int a, int ao, int b, int bo)
        {
            var other = Laid((FlowDocument)ed.Document!.Clone());
            Select(other, a, ao, b, bo);
            ed.InvalidateVisual();
            Assert.True(Pixels(ed, W, H).AsSpan().SequenceEqual(Pixels(other, W, H)), what);
        }
        foreach (var (a, ao, b, bo) in new[] { (1, 2, 5, 3), (1, 2, 6, 3), (0, 0, 11, 5), (3, 1, 3, 4) })
        {
            Select(ed, a, ao, b, bo);
            Same($"selection {a}.{ao}-{b}.{bo}", a, ao, b, bo);
            Same($"again {a}.{ao}-{b}.{bo}", a, ao, b, bo);
        }
        Select(ed, 1, 2, 6, 3);
        Same("before the edit", 1, 2, 6, 3);
        ed.ToggleBold();
        ed.Measure(new Size(W, H)); ed.Arrange(new Rect(0, 0, W, H));
        Same("after bold", 1, 2, 6, 3);
    }

    // All selected, a paint walked the whole document again: 22 MB a caret blink at 16,000 paragraphs.
    [AvaloniaFact]
    public void AllSelected_ASecondPaintIsCheap() => Themed(() =>
    {
        var doc = new FlowDocument();
        for (int i = 0; i < 4000; i++) doc.Blocks.Add(P("line " + i));
        var ed = new RichEditor { Document = doc };
        var window = new Window { Width = W, Height = H, Content = new ScrollViewer { Content = ed } };
        window.Show();
        window.UpdateLayout();
        ed.PlaceCaretAt((Paragraph)doc.Blocks[0], 0);
        ed.SelectAll();
        using var rtb = new RenderTargetBitmap(new PixelSize(W, H));
        window.UpdateLayout();
        rtb.Render(window); rtb.Render(window);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4; i++) rtb.Render(window);
        double kb = (GC.GetAllocatedBytesForCurrentThread() - before) / 4 / 1024.0;
        window.Content = null;
        Assert.True(kb < 600, $"{kb:0} KB a paint"); // 5,600 before
    });
}
