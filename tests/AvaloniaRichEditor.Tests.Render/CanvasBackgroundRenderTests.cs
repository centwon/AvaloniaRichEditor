using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// RichEditor.CanvasBackground (1.4.0, as the WinUI control): the continuous canvas is filled with it; unset, it stays
// transparent so the host's background shows through. Page view draws its desk and paper over it.
public class CanvasBackgroundRenderTests
{
    private static bool Limeish(byte b, byte g, byte r, byte a) => a > 200 && g > 180 && r < 80 && b < 80;

    private static int Count(byte[] px, Func<byte, byte, byte, byte, bool> test)
    {
        int n = 0;
        for (int o = 0; o + 3 < px.Length; o += 4) if (test(px[o], px[o + 1], px[o + 2], px[o + 3])) n++;
        return n;
    }

    private static byte[] Screen(RichEditor ed, int w = 400, int h = 200)
    {
        ed.Measure(new Size(w, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, w, h));
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
        rtb.Render(ed);
        var buf = new byte[w * 4 * h];
        var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { rtb.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), buf.Length, w * 4); }
        finally { handle.Free(); }
        // Lime reads the same in BGRA and RGBA, so no channel swap is needed here.
        return buf;
    }

    private static RichEditor Editor(RichEditorViewMode mode, IBrush? canvas)
    {
        var doc = new FlowDocument { PageSetup = new PageSetup { PageSize = RichEditorPageSize.A4 } };
        doc.Blocks.Clear();
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "x" } } });
        return new RichEditor { Document = doc, ViewMode = mode, CanvasBackground = canvas };
    }

    [AvaloniaFact]
    public void TheContinuousCanvas_IsFilledWithIt_AndTransparentWithout()
    {
        var lime = new ImmutableSolidColorBrush(Colors.Lime);

        var filled = Screen(Editor(RichEditorViewMode.Continuous, lime));
        Assert.True(Count(filled, Limeish) > 400 * 200 * 9 / 10);

        var bare = Screen(Editor(RichEditorViewMode.Continuous, null));
        Assert.Equal(0, Count(bare, Limeish));
    }
}
