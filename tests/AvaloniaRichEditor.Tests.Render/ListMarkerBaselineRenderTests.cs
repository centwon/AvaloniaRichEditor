using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// Issue #105: a list marker was drawn from the top of its line box, so with the line spacing above the text (HWP-style
// 160%) it stood higher than the text beside it. Each item here types the same glyph as its marker — "•" in a bullet
// item, "1." in an ordered one — and the two copies must have the same top and bottom ink rows (±1 px).
public class ListMarkerBaselineRenderTests
{
    // Dark enough to leave out a table's gray border (Brushes.Gray, 128) and its antialiased edge.
    private static bool Ink(byte b, byte g, byte r, byte a) => a > 128 && r < 90 && g < 90 && b < 90;

    private static (byte[] px, int w, int h) Screen(RichEditor ed, double zoom)
    {
        const int w = 500, h = 400;
        ed.Measure(new Size(w / zoom, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, w / zoom, h / zoom));
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96 * zoom, 96 * zoom));
        rtb.Render(ed);
        var buf = new byte[w * 4 * h];
        var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { rtb.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), buf.Length, w * 4); }
        finally { handle.Free(); }
        return (buf, w, h); // the ink test is the same for BGRA and RGBA
    }

    // Per band of inked rows (one text line), the top and bottom ink rows of the left glyph (the marker) and of the
    // right one (the typed copy) — split at the widest run of empty columns in the band.
    private static List<(int lTop, int lBottom, int rTop, int rBottom)> Bands((byte[] px, int w, int h) s)
    {
        bool At(int x, int y) { int o = (y * s.w + x) * 4; return Ink(s.px[o], s.px[o + 1], s.px[o + 2], s.px[o + 3]); }
        var rows = Enumerable.Range(0, s.h).Where(y => Enumerable.Range(0, s.w).Any(x => At(x, y))).ToList();
        var bands = new List<(int, int)>();
        foreach (var y in rows)
            if (bands.Count > 0 && y - bands[^1].Item2 <= 2) bands[^1] = (bands[^1].Item1, y);
            else bands.Add((y, y));

        var result = new List<(int, int, int, int)>();
        foreach (var (top, bottom) in bands)
        {
            var cols = Enumerable.Range(0, s.w).Where(x => Enumerable.Range(top, bottom - top + 1).Any(y => At(x, y))).ToList();
            int split = cols[0], gap = 0;
            for (int i = 1; i < cols.Count; i++)
                if (cols[i] - cols[i - 1] > gap) { gap = cols[i] - cols[i - 1]; split = cols[i]; }
            (int t, int b) Rows(Func<int, bool> side)
            {
                var ys = Enumerable.Range(top, bottom - top + 1).Where(y => cols.Where(side).Any(x => At(x, y))).ToList();
                return (ys.Min(), ys.Max());
            }
            var l = Rows(x => x < split);
            var r = Rows(x => x >= split);
            result.Add((l.t, l.b, r.t, r.b));
        }
        return result;
    }

    // Whitens every inked run longer than 30 px, across or down — the table's border lines, never a 24 px glyph —
    // so the cell's border neither forms bands of its own nor joins the glyphs' columns.
    private static (byte[] px, int w, int h) WithoutLines((byte[] px, int w, int h) s)
    {
        var px = (byte[])s.px.Clone();
        bool At(int x, int y) { int o = (y * s.w + x) * 4; return Ink(s.px[o], s.px[o + 1], s.px[o + 2], s.px[o + 3]); }
        void Clear(int x, int y) { int o = (y * s.w + x) * 4; px[o] = px[o + 1] = px[o + 2] = px[o + 3] = 255; }
        for (int y = 0; y < s.h; y++)
            for (int x = 0, run = 0; x <= s.w; x++)
            {
                if (x < s.w && At(x, y)) { run++; continue; }
                if (run > 30) for (int k = x - run; k < x; k++) Clear(k, y);
                run = 0;
            }
        for (int x = 0; x < s.w; x++)
            for (int y = 0, run = 0; y <= s.h; y++)
            {
                if (y < s.h && At(x, y)) { run++; continue; }
                if (run > 30) for (int k = y - run; k < y; k++) Clear(x, k);
                run = 0;
            }
        return (px, s.w, s.h);
    }

    private static RichEditor Editor(ListKind kind, string text)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(new Paragraph
        {
            ListType = kind,
            Inlines = { new Run { Text = text, FontSize = 24 } },
        });
        return new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
    }

    [AvaloniaTheory]
    [InlineData(ListKind.Bullet, "•", 1.0)]
    [InlineData(ListKind.Ordered, "1.", 1.0)]
    [InlineData(ListKind.Bullet, "•", 1.25)]
    [InlineData(ListKind.Ordered, "1.", 2.0)]
    public void TheMarker_SitsOnTheBaselineOfTheTextBesideIt(ListKind kind, string text, double zoom)
    {
        var bands = Bands(Screen(Editor(kind, text), zoom));

        var band = Assert.Single(bands);
        Assert.InRange(band.lTop - band.rTop, -1, 1);
        Assert.InRange(band.lBottom - band.rBottom, -1, 1);
    }

    // A list item in a table cell: the cell walk draws its marker by the same rule. (The cell border is mid gray, not ink.)
    [AvaloniaFact]
    public void InATableCell_TheMarkerSitsOnTheBaselineOfTheTextBesideIt()
    {
        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Blocks.Clear();
        tb.Cells[0][0].Blocks.Add(new Paragraph { ListType = ListKind.Bullet, Inlines = { new Run { Text = "•", FontSize = 24 } } });
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
        doc.Blocks.Add(tb);
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });

        var band = Assert.Single(Bands(WithoutLines(Screen(new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous }, 1.0))));
        Assert.InRange(band.lTop - band.rTop, -1, 1);
        Assert.InRange(band.lBottom - band.rBottom, -1, 1);
    }

    // An empty item has no text to compare with: its marker must sit where the same item's marker sits once a
    // character is typed — on the baseline the typed text takes.
    [AvaloniaTheory]
    [InlineData(ListKind.Bullet)]
    [InlineData(ListKind.Ordered)]
    public void AnEmptyItemsMarker_SitsWhereItWillOnceTextIsTyped(ListKind kind)
    {
        var empty = Bands(Screen(Editor(kind, ""), 1.0));
        var typed = Bands(Screen(Editor(kind, "W"), 1.0));

        // The empty item's band holds the marker only: its "left" and "right" halves are parts of the one marker.
        int emptyTop = Math.Min(Assert.Single(empty).lTop, empty[0].rTop);
        int emptyBottom = Math.Max(empty[0].lBottom, empty[0].rBottom);
        var t = Assert.Single(typed);
        Assert.InRange(emptyTop - t.lTop, -1, 1);
        Assert.InRange(emptyBottom - t.lBottom, -1, 1);
    }

    // The same in a table cell: the cell walk measured the empty layout, whose only "line" is at the top, and the marker
    // stood a line's spacing above the paragraph (1.4.0 audit).
    [AvaloniaTheory]
    [InlineData(ListKind.Bullet)]
    [InlineData(ListKind.Ordered)]
    public void AnEmptyItemsMarker_InATableCell_SitsWhereItWillOnceTextIsTyped(ListKind kind)
    {
        RichEditor InCell(string text)
        {
            var tb = new TableBlock(1, 1);
            tb.Cells[0][0].Blocks.Clear();
            tb.Cells[0][0].Blocks.Add(new Paragraph { ListType = kind, Inlines = { new Run { Text = text, FontSize = 24 } } });
            var doc = new FlowDocument();
            doc.Blocks.Clear();
            doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
            doc.Blocks.Add(tb);
            doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
            return new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        }

        var empty = Bands(WithoutLines(Screen(InCell(""), 1.0)));
        var typed = Bands(WithoutLines(Screen(InCell("W"), 1.0)));

        int emptyTop = Math.Min(Assert.Single(empty).lTop, empty[0].rTop);
        int emptyBottom = Math.Max(empty[0].lBottom, empty[0].rBottom);
        var t = Assert.Single(typed);
        Assert.InRange(emptyTop - t.lTop, -1, 1);
        Assert.InRange(emptyBottom - t.lBottom, -1, 1);
    }

    // Each hard line of a list paragraph is an item with its own marker — the second one on its own line's baseline.
    [AvaloniaFact]
    public void TheSecondLinesMarker_SitsOnItsOwnLine()
    {
        var bands = Bands(Screen(Editor(ListKind.Ordered, "1.\n2."), 1.0));

        Assert.Equal(2, bands.Count);
        foreach (var band in bands)
        {
            Assert.InRange(band.lTop - band.rTop, -1, 1);
            Assert.InRange(band.lBottom - band.rBottom, -1, 1);
        }
    }
}
