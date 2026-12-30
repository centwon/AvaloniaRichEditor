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

// On a page the text fills the room between the page's margins. The 10 before it and the 20 after it that keep it off the
// edges of a view without paper came on top of them: with 25 mm asked for, the lines had 27.6 on the left and 30.3 on the
// right, and a file from Word broke its lines earlier than it was written (#147).
public class PageMarginRenderTests
{
    private const int W = 1000, H = 420;
    private static readonly PageMargins Margins = new(30, 15, 20, 15); // mm, the sides apart to tell them from each other

    public enum Surface { PageView, Print, PrintFromContinuous }

    private static RichEditor Editor(Surface surface, params Block[] blocks)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        foreach (var b in blocks) doc.Blocks.Add(b);
        var ed = new RichEditor
        {
            Document = doc, ViewMode = RichEditorViewMode.Page, PageMargin = Margins,
            PageSize = surface == Surface.PrintFromContinuous ? RichEditorPageSize.Continuous : RichEditorPageSize.A4,
        };
        Layout(ed);
        return ed;
    }

    private static void Layout(RichEditor ed)
    {
        ed.Measure(new Size(W, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, W, Math.Max(H, ed.DesiredSize.Height)));
    }

    // The first and the last column with anything drawn, from the paper's left edge, over the first page's top.
    private static (int From, int To) Drawn(RichEditor ed, Surface surface)
    {
        Bitmap bmp;
        double paper = 0;
        if (surface == Surface.PageView)
        {
            var rtb = new RenderTargetBitmap(new PixelSize(W, H));
            rtb.Render(ed);
            bmp = rtb;
            paper = (W - ed.PaperWidth) / 2;
        }
        else bmp = ed.RenderPrintPage(0);
        using (bmp)
        {
            int w = bmp.PixelSize.Width, h = Math.Min(H, bmp.PixelSize.Height), x0 = (int)paper + 2, x1 = (int)(paper + ed.PaperWidth) - 2;
            var px = new byte[w * 4 * h];
            var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), px.Length, w * 4); }
            finally { handle.Free(); }
            var columns = Enumerable.Range(x0, x1 - x0).Where(x => Enumerable.Range(10, h - 10).Any(y => px[(y * w + x) * 4] < 225)).ToArray();
            Assert.True(columns.Length > 0, "nothing drawn");
            return ((int)Math.Round(columns[0] - paper), (int)Math.Round(columns[^1] + 1 - paper));
        }
    }

    private static void AssertBetweenTheMargins(RichEditor ed, (int From, int To) drawn)
    {
        Assert.InRange(drawn.From, ed.PagePadLeft - 1.5, ed.PagePadLeft + 1.5);
        Assert.InRange(drawn.To, ed.PaperWidth - ed.PagePadRight - 1.5, ed.PaperWidth - ed.PagePadRight + 1.5);
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.Print)]
    [InlineData(Surface.PrintFromContinuous)]
    public void TheLinesAndADivider_GoFromMarginToMargin(Surface surface)
    {
        // A paragraph's fill is as wide as its lines.
        foreach (Block block in new Block[] { new Paragraph { Background = Brushes.Navy, Inlines = { new Run { Text = "a" } } }, new DividerBlock() })
        {
            var ed = Editor(surface, new Paragraph(), block, new Paragraph());
            AssertBetweenTheMargins(ed, Drawn(ed, surface));
        }
    }

    [AvaloniaTheory]
    [InlineData(Surface.PageView)]
    [InlineData(Surface.Print)]
    public void ANewTable_GoesFromMarginToMargin(Surface surface)
    {
        var ed = Editor(surface, new Paragraph());
        ed.InsertTable(2, 3);
        Layout(ed);
        AssertBetweenTheMargins(ed, Drawn(ed, surface));
    }

    // It stands beside the text, so on paper it is in the margin; one too narrow for it has it at the paper's edge.
    [AvaloniaTheory]
    [InlineData(Surface.PageView, 30)]
    [InlineData(Surface.Print, 30)]
    [InlineData(Surface.PrintFromContinuous, 30)]
    [InlineData(Surface.PageView, 1)]
    [InlineData(Surface.Print, 1)]
    public void AQuotesBar_IsNotCutOff(Surface surface, double left)
    {
        var ed = Editor(surface, new Paragraph(), new Paragraph { IsQuote = true }, new Paragraph());
        ed.PageMargin = Margins with { Left = left };
        Layout(ed);
        var (from, to) = Drawn(ed, surface);
        double at = Math.Max(0, ed.PagePadLeft - 10);
        Assert.InRange(from, at - 1.5, Math.Max(at, 2) + 1.5); // the paper's own outline is not looked at
        Assert.InRange(to, at + 3 - 1.5, at + 3 + 1.5);
    }
}
