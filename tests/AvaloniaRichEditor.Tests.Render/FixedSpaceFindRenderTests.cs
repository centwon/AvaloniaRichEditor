using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// Find takes the space no line ends at (U+00A0) for a space, and the tint on every match goes by the same rule: what Next
// goes to and the counter counts is what is marked (2026-12-25, as the WinUI control).
public class FixedSpaceFindRenderTests
{
    [AvaloniaFact]
    public void TheTint_IsOnAFixedSpaceToo()
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "10\u00A0000", FontSize = 20 } } });
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "other", FontSize = 20 } } });
        var ed = new RichEditor { Document = doc };

        int Tinted(string? query)
        {
            ed.SetFindHighlight(query, false);
            ed.Measure(new Size(400, double.PositiveInfinity));
            ed.Arrange(new Rect(0, 0, 400, 200));
            using var rtb = new RenderTargetBitmap(new PixelSize(400, 200));
            rtb.Render(ed);
            var px = new byte[400 * 200 * 4];
            var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { rtb.CopyPixels(new PixelRect(0, 0, 400, 200), handle.AddrOfPinnedObject(), px.Length, 400 * 4); }
            finally { handle.Free(); }
            // Amber on nothing: red (or blue, by the platform's channel order) well above the other end. The text is black, and
            // its edges are no help: they are solid on Windows and Linux and not on macOS.
            int n = 0;
            for (int o = 0; o + 3 < px.Length; o += 4) if (System.Math.Abs(px[o] - px[o + 2]) > 40) n++;
            return n;
        }
        Assert.Equal(0, Tinted("nowhere")); // Control
        Assert.True(Tinted("0 0") > 500); // three characters of 20 pt
        Assert.Equal(Tinted("0 0"), Tinted("0\u00A00"));
        // The matches Next goes to, not one that overlaps another: "aa" is in "aaaaa" twice, and the last letter is in neither.
        var a = new FlowDocument();
        a.Blocks.Clear();
        a.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "aaaaa", FontSize = 20 } } });
        ed.Document = a;
        Assert.InRange(Tinted("aa"), Tinted("aaaaa") * 0.75, Tinted("aaaaa") * 0.85);
    }
}
