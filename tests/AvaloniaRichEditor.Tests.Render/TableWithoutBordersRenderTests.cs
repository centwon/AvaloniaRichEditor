using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// A table without borders (TableBlock.HasBorders): no line in a viewer or on paper, a pale guide while it is edited.
// The tables are empty, so any mark on the white ground is a line's.
public class TableWithoutBordersRenderTests
{
    public enum Where { Top, Nested, Inline }

    private static TableBlock Empty(int rows, int cols, bool borders) => new(rows, cols) { HasBorders = borders };

    private static RichEditor Editor(Where where, bool borders, Action<TableBlock>? setUp = null)
    {
        var tb = Empty(2, 2, borders);
        setUp?.Invoke(tb);
        var doc = new FlowDocument();
        if (where == Where.Inline)
        {
            var p = new Paragraph();
            p.Inlines.Add(new InlineTable { Table = tb });
            doc.Blocks.Add(p);
        }
        else if (where == Where.Nested)
        {
            var outer = Empty(1, 1, false);
            outer.ColumnWidths[0] = 400;
            outer.Cells[0][0].Blocks.Add(tb);
            doc.Blocks.Add(outer);
        }
        else doc.Blocks.Add(tb);
        return new RichEditor { Document = doc };
    }

    private static byte[] Pixels(Bitmap bmp)
    {
        int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
        var buf = new byte[w * h * 4];
        var pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), pin.AddrOfPinnedObject(), buf.Length, w * 4); }
        finally { pin.Free(); }
        return buf;
    }

    // On white: the bitmap's ground is transparent.
    private static (int Marked, int Darkest) Ink(Bitmap bmp)
    {
        var px = Pixels(bmp);
        int marked = 0, darkest = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            int ink = px[i + 3] - Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
            if (ink > 4) marked++;
            darkest = Math.Max(darkest, ink);
        }
        return (marked, darkest);
    }

    private static (int Marked, int Darkest) OnScreen(RichEditor ed)
    {
        ed.Measure(new Size(600, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 600, 300));
        using var bmp = new RenderTargetBitmap(new PixelSize(600, 300));
        bmp.Render(ed);
        return Ink(bmp);
    }

    [AvaloniaTheory, InlineData(Where.Top), InlineData(Where.Nested), InlineData(Where.Inline)]
    public void AViewerShowsNoLine(Where where)
    {
        var plain = Editor(where, borders: true); plain.IsReadOnly = true;
        Assert.True(OnScreen(plain).Marked > 300);
        var ed = Editor(where, borders: false); ed.IsReadOnly = true;
        Assert.Equal(0, OnScreen(ed).Marked);
    }

    [AvaloniaTheory, InlineData(Where.Top), InlineData(Where.Nested), InlineData(Where.Inline)]
    public void WhileEdited_APaleGuideShows_UntilItIsTurnedOff(Where where)
    {
        var line = OnScreen(Editor(where, borders: true));
        var ed = Editor(where, borders: false);
        var guide = OnScreen(ed);
        Assert.True(guide.Marked > 150, $"{guide}");
        Assert.True(guide.Darkest < line.Darkest * 0.7, $"guide {guide}, line {line}");
        ed.ShowTableGuides = false;
        Assert.Equal(0, OnScreen(ed).Marked);
    }

    [AvaloniaFact]
    public void ATableWithItsLines_HasNoGuide()
    {
        var on = Editor(Where.Top, borders: true);
        var off = Editor(Where.Top, borders: true);
        off.ShowTableGuides = false;
        Assert.Equal(OnScreen(off), OnScreen(on));
    }

    [AvaloniaTheory, InlineData(Where.Top), InlineData(Where.Nested), InlineData(Where.Inline)]
    public void OnPaper_ThereIsNeitherLineNorGuide(Where where)
    {
        (int Marked, int Darkest) Print(bool borders)
        {
            var ed = Editor(where, borders);
            ed.PageSize = RichEditorPageSize.A4;
            ed.Measure(new Size(900, double.PositiveInfinity));
            ed.Arrange(new Rect(0, 0, 900, 1200));
            using var page = ed.RenderPrintPage(0);
            return Ink(page!);
        }
        Assert.True(Print(true).Marked > 300);
        Assert.Equal(0, Print(false).Marked);
    }

    // A merged cell has no guide through it, and every boundary left has one, drawn once.
    [AvaloniaFact]
    public void AGuideGoesAroundAMergedCell_NotThroughIt()
    {
        var all = OnScreen(Editor(Where.Top, borders: false));
        var merged = OnScreen(Editor(Where.Top, borders: false, tb => tb.MergeCells(0, 0, 0, 1)));
        Assert.True(merged.Marked < all.Marked, $"{merged} / {all}");
        Assert.Equal(all.Darkest, merged.Darkest);
    }

    // The background of a cell painted later must not cover half of the guide beside it.
    [AvaloniaFact]
    public void TheGuideLiesOverTheBackgrounds()
    {
        int Marks(bool guides)
        {
            var ed = Editor(Where.Top, borders: false, tb =>
            {
                foreach (var cell in tb.Cells.SelectMany(r => r)) cell.Background = Brushes.Yellow;
            });
            ed.ShowTableGuides = guides;
            ed.Measure(new Size(600, double.PositiveInfinity));
            ed.Arrange(new Rect(0, 0, 600, 300));
            using var bmp = new RenderTargetBitmap(new PixelSize(600, 300));
            bmp.Render(ed);
            var px = Pixels(bmp);
            int n = 0; // yellow is full in two channels; a guide takes some of both away
            for (int i = 0; i < px.Length; i += 4)
                if (px[i + 3] > 250 && Math.Max(px[i], px[i + 2]) < 250) n++;
            return n;
        }
        Assert.Equal(0, Marks(false));
        Assert.True(Marks(true) > 150, $"{Marks(true)}");
    }
}
