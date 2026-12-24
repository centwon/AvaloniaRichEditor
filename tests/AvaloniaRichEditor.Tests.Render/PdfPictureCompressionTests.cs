using System;
using System.IO;
using System.Text;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using SkiaSharp;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>Pictures in a PDF (1.5.0): a photo was stored without loss, five times its own file's size and more.</summary>
public class PdfPictureCompressionTests
{
    // Smooth colour with a little noise, as a camera makes: what lossless compression does badly with.
    private static byte[] Photo(bool transparent)
    {
        using var bmp = new SKBitmap(new SKImageInfo(1000, 750, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var rnd = new Random(1);
        for (int y = 0; y < 750; y++)
            for (int x = 0; x < 1000; x++)
            {
                int n = rnd.Next(-6, 7);
                byte C(double v) => (byte)Math.Clamp(v + n, 0, 255);
                bmp.SetPixel(x, y, new SKColor(C(x * .2 + 20), C(y * .25 + 30), C(200 - x * .1), (byte)(transparent && x < 500 ? 0 : 255)));
            }
        using var data = bmp.Encode(transparent ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 92);
        return data.ToArray();
    }

    private static byte[] Pdf(byte[] picture)
    {
        var im = new ImageBlock { Width = 480, Height = 360 };
        im.SetImageData(picture, null);
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { im } } };
        using var ms = new MemoryStream();
        ed.SavePdf(ms);
        return ms.ToArray();
    }

    [AvaloniaFact]
    public void APhoto_IsStoredAsJpeg_NotManyTimesItsSize()
    {
        var photo = Photo(false);
        var pdf = Pdf(photo);
        Assert.Contains("/DCTDecode", Encoding.Latin1.GetString(pdf));
        Assert.True(pdf.Length < photo.Length * 3, $"{photo.Length} -> {pdf.Length}");
    }

    // Control: what is see-through stays so.
    [AvaloniaFact]
    public void ATransparentPicture_KeepsItsMask() => Assert.Contains("/SMask", Encoding.Latin1.GetString(Pdf(Photo(true))));
}
