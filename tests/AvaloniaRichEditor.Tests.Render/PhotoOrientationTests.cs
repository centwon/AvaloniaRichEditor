using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// A camera held upright writes the picture lying and says how to turn it (EXIF). Nothing here read that, so a phone's upright
// photos went in on their side, where a browser, Word and Hangul show them upright.
public class PhotoOrientationTests
{
    // 400 x 300 upright, or 300 x 400: red with a blue corner at the top left once it is turned as `orientation` says.
    private static byte[] Photo(int orientation)
    {
        // The corner of the stored picture that ends at the top left, for orientations 1 to 8.
        var (right, bottom) = orientation switch { 2 => (true, false), 3 => (true, true), 4 => (false, true), 6 => (false, true), 7 => (true, true), 8 => (true, false), _ => (false, false) };
        using var bmp = new RenderTargetBitmap(new PixelSize(400, 300));
        using (var ctx = bmp.CreateDrawingContext())
        {
            ctx.FillRectangle(Brushes.Red, new Rect(0, 0, 400, 300));
            ctx.FillRectangle(Brushes.Blue, new Rect(right ? 300 : 0, bottom ? 225 : 0, 100, 75));
        }
        var file = new MemoryStream();
        bmp.Save(file, new JpegBitmapEncoderOptions());
        byte[] jpeg = file.ToArray();
        byte[] exif = { 0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0 };
        return jpeg.Take(2).Concat(exif).Concat(jpeg.Skip(2)).ToArray();
    }

    private static void IsUpright(byte[]? bytes, int orientation)
    {
        using var bmp = new Bitmap(new MemoryStream(bytes!));
        bool turned = orientation >= 5;
        Assert.Equal(turned ? new PixelSize(300, 400) : new PixelSize(400, 300), bmp.PixelSize);
        int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
        var px = new byte[w * 4 * h];
        var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), px.Length, w * 4); }
        finally { handle.Free(); }
        int blueAt = bmp.Format == PixelFormats.Rgba8888 ? 2 : 0;
        bool Blue(int x, int y) => px[(y * w + x) * 4 + blueAt] > 128;
        Assert.True(Blue(30, 30) && !Blue(w - 30, 30) && !Blue(30, h - 30) && !Blue(w - 30, h - 30), $"orientation {orientation} is not upright");
    }

    private static RichEditor Editor()
    {
        var ed = new RichEditor { Document = new FlowDocument() };
        ed.Measure(new Size(900, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 900, 700));
        return ed;
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void APhotoGoesInUpright(int orientation)
    {
        var photo = Photo(orientation);
        var ed = Editor();
        ed.InsertImageBlock(photo, "image/jpeg");
        var block = Assert.Single(ed.Document!.Blocks.OfType<ImageBlock>());
        IsUpright(block.RawBytes, orientation);
        Assert.Equal(orientation >= 5 ? (300, 400) : (400, 300), (block.Width, block.Height));
        Assert.Equal("image/jpeg", block.MimeType);

        ed = Editor();
        ed.InsertInlineImage(photo);
        var inline = Assert.Single(ed.Document!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineImage>());
        IsUpright(inline.RawBytes, orientation);
        Assert.Equal(orientation >= 5, inline.Height > inline.Width);

        ed = Editor();
        ed.InsertImageBlock(Photo(1));
        block = ed.Document!.Blocks.OfType<ImageBlock>().Single();
        ed.ReplacePicture(block, null, photo);
        IsUpright(block.RawBytes, orientation);
        Assert.Equal(orientation >= 5, block.Height > block.Width);

        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".jpg");
        File.WriteAllBytes(file, photo);
        try
        {
            ed = Editor();
            ed.DropPictures(new Point(20, 10), new[] { file });
            IsUpright(ed.Document!.Blocks.OfType<ImageBlock>().Single().RawBytes, orientation);
        }
        finally { File.Delete(file); }

        block = FromHtml(photo, "");
        IsUpright(block.RawBytes, orientation);
        Assert.Equal(orientation >= 5 ? (300, 400) : (400, 300), (block.Width, block.Height));
        block = FromHtml(photo, "width=\"200\"");
        Assert.Equal((200, orientation >= 5 ? 267 : 150), (block.Width, Math.Round(block.Height)));
    }

    private static ImageBlock FromHtml(byte[] photo, string size)
    {
        var ed = Editor();
        ed.LoadHtml($"<p>a</p><img {size} src=\"data:image/jpeg;base64,{Convert.ToBase64String(photo)}\">");
        return ed.Document!.Blocks.OfType<ImageBlock>().Single();
    }

    // Ours, saved while photos lay on their side: the size with it is the lying one's, and turned it would be squashed into it.
    [AvaloniaFact]
    public void AnHtmlPhotoStatedLying_IsLeftSo()
    {
        var photo = Photo(6);
        Assert.Equal(photo, FromHtml(photo, "width=\"400\" height=\"300\"").RawBytes);
        IsUpright(FromHtml(photo, "width=\"300\" height=\"400\"").RawBytes, 6);
    }

    // The bytes of any other picture are kept as they are.
    [AvaloniaFact]
    public void APictureThatNeedsNoTurning_KeepsItsBytes()
    {
        var photo = Photo(1);
        var ed = Editor();
        ed.InsertImageBytes(photo);
        Assert.Same(photo, ed.Document!.Blocks.OfType<ImageBlock>().Single().RawBytes);
    }
}
