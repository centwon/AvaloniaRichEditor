using System;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

public class AuditV2RenderTests
{
    private const double W = 1400, H = 1400;
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static byte[] SolidBmp(int w, int h, byte r, byte g, byte b)
    {
        int stride = (w * 3 + 3) & ~3, size = 54 + stride * h;
        var bytes = new byte[size];
        bytes[0] = (byte)'B'; bytes[1] = (byte)'M';
        BitConverter.GetBytes(size).CopyTo(bytes, 2);
        BitConverter.GetBytes(54).CopyTo(bytes, 10);
        BitConverter.GetBytes(40).CopyTo(bytes, 14);
        BitConverter.GetBytes(w).CopyTo(bytes, 18);
        BitConverter.GetBytes(h).CopyTo(bytes, 22);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 26);
        BitConverter.GetBytes((short)24).CopyTo(bytes, 28);
        BitConverter.GetBytes(stride * h).CopyTo(bytes, 34);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = 54 + y * stride + x * 3;
                bytes[o] = b; bytes[o + 1] = g; bytes[o + 2] = r;
            }
        return bytes;
    }

    private static Bitmap? CachedDisplayBitmap(RichEditor ed, byte[] raw)
    {
        var cache = typeof(RichEditor).GetField("_displayImages", NP)!.GetValue(ed)!;
        return (Bitmap?)cache.GetType().GetMethod("CachedFor", NP)!.Invoke(cache, [raw]);
    }

    private static void RenderOnce(RichEditor ed)
    {
        ed.Measure(new Size(W, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, W, H));
        using var rtb = new RenderTargetBitmap(new PixelSize((int)W, (int)H));
        rtb.Render(ed);
    }

    [AvaloniaFact]
    public void ImageDisplayCache_SharedBytesAtTwoSizes_DoesNotThrash_AndDowngradesAfterSmallFrames()
    {
        // One 1600x1200 image referenced by TWO ImageBlocks in the same document:
        // one large (1000x750 -> decoded at 1250x938 = 1.17M px > 1M downgrade threshold) and one thumbnail (120x90).
        byte[] photo = SolidBmp(1600, 1200, 30, 120, 220);
        var largeBlock = new ImageBlock { Width = 1000, Height = 750 };
        largeBlock.SetImageData(photo, "image/bmp");
        var smallBlock = new ImageBlock { Width = 120, Height = 90 };
        smallBlock.SetImageData(photo, "image/bmp");

        var doc = new FlowDocument();
        doc.Blocks.Add(largeBlock);
        doc.Blocks.Add(smallBlock);
        var ed = new RichEditor { Document = doc };

        // Frame 1: both drawn in the same frame -> cache keeps the large decode.
        RenderOnce(ed);
        var bmp1 = CachedDisplayBitmap(ed, photo);
        Assert.NotNull(bmp1);
        Assert.True(bmp1!.PixelSize.Width >= 1000, $"Expected >= 1000px wide, got {bmp1.PixelSize.Width}");

        // Frames 2..4: both still drawn every frame -> MUST NOT downgrade or re-decode (same Bitmap instance).
        for (int f = 0; f < 3; f++)
        {
            RenderOnce(ed);
            Assert.Same(bmp1, CachedDisplayBitmap(ed, photo));
        }

        // Remove the large block so only the 120x90 thumbnail remains:
        // after 2+ consecutive small-only frames, cache downgrades to release the oversized decode.
        doc.Blocks.Remove(largeBlock);
        for (int f = 0; f < 4; f++)
            RenderOnce(ed);

        var downgraded = CachedDisplayBitmap(ed, photo);
        Assert.NotNull(downgraded);
        Assert.True(downgraded!.PixelSize.Width < bmp1.PixelSize.Width / 2,
            $"Expected downgraded width < {bmp1.PixelSize.Width / 2}, got {downgraded.PixelSize.Width}");
    }
}
