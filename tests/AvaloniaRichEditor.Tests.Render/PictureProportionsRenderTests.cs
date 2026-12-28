using System.IO;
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

// A picture with one side set was drawn 200 the other way, whatever its shape: a wide one came out squashed.
public class PictureProportionsRenderTests
{
    [AvaloniaTheory]
    [InlineData(200, double.NaN, false, false, 200, 50)]
    [InlineData(double.NaN, 60, false, false, 240, 60)]
    [InlineData(200, double.NaN, true, false, 200, 50)]
    [InlineData(double.NaN, 60, true, false, 240, 60)]
    [InlineData(200, double.NaN, false, true, 200, 50)]
    [InlineData(200, 80, false, false, 200, 80)]
    [InlineData(double.NaN, double.NaN, false, false, 200, 200)] // as before
    public void ASideNotSet_FollowsThePicture(double width, double height, bool inACell, bool bitmapOnly, int drawnW, int drawnH)
    {
        using var red = new RenderTargetBitmap(new PixelSize(400, 100));
        using (var ctx = red.CreateDrawingContext()) ctx.FillRectangle(Brushes.Red, new Rect(0, 0, 400, 100));
        var file = new MemoryStream();
        red.Save(file, new PngBitmapEncoderOptions());
        var picture = new ImageBlock { Width = width, Height = height };
        if (bitmapOnly) picture.Image = new Bitmap(new MemoryStream(file.ToArray()));
        else picture.SetImageData(file.ToArray(), "image/png");

        var doc = new FlowDocument();
        doc.Blocks.Clear();
        if (inACell)
        {
            var t = new TableBlock(1, 1);
            t.ColumnWidths[0] = 400;
            t.Cells[0][0].Blocks.Add(picture);
            doc.Blocks.Add(t);
        }
        else doc.Blocks.Add(picture);
        var ed = new RichEditor { Document = doc };
        ed.Measure(new Size(600, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 600, ed.DesiredSize.Height));
        using var rtb = new RenderTargetBitmap(new PixelSize(600, 500));
        rtb.Render(ed);
        var px = new byte[600 * 4 * 500];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { rtb.CopyPixels(new PixelRect(0, 0, 600, 500), pin.AddrOfPinnedObject(), px.Length, 600 * 4); }
        finally { pin.Free(); }
        var inked = (from y in Enumerable.Range(0, 500) from x in Enumerable.Range(0, 600)
                     let o = (y * 600 + x) * 4
                     where px[o + 3] > 200 && System.Math.Abs(px[o] - px[o + 2]) > 200 && px[o + 1] < 50 select (x, y)).ToArray();
        Assert.InRange(inked.Max(p => p.x) - inked.Min(p => p.x) + 1, drawnW - 1, drawnW + 1);
        Assert.InRange(inked.Max(p => p.y) - inked.Min(p => p.y) + 1, drawnH - 1, drawnH + 1);
        if (inACell) return;
        double left = inked.Min(p => p.x), top = inked.Min(p => p.y);
        Assert.Same(picture, ed.GetBlockAtPoint(new Point(left + drawnW - 3, top + drawnH - 3)));
        Assert.Null(ed.GetBlockAtPoint(new Point(left + drawnW + 3, top + 3)));
    }
}
