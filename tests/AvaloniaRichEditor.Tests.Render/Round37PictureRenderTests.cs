using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>Round 37 (2026-12-23): pictures on paper. Real codecs are needed, hence this project.</summary>
public class Round37PictureRenderTests
{
    // A solid-colour, bottom-up 24-bit BMP.
    private static byte[] Bmp(int w, int h)
    {
        int stride = (w * 3 + 3) & ~3, size = 54 + stride * h;
        var b = new byte[size];
        Array.Fill(b, (byte)90, 54, stride * h);
        b[0] = (byte)'B'; b[1] = (byte)'M';
        void I(int v, int at) => BitConverter.GetBytes(v).CopyTo(b, at);
        I(size, 2); I(54, 10); I(40, 14); I(w, 18); I(h, 22); I(stride * h, 34);
        b[26] = 1; b[28] = 24;
        return b;
    }

    private static RichEditor Laid(RichEditor ed, double w, double h)
    {
        ed.Measure(new Size(w, h));
        ed.Arrange(new Rect(0, 0, w, h));
        return ed;
    }

    // Only the width was held to the page: a portrait photo on landscape paper was taller than the sheet, and what went
    // past its foot was cut off on screen, in print and in the PDF.
    [AvaloniaTheory]
    [InlineData(RichEditorPageOrientation.Landscape, 900, 1200)]
    [InlineData(RichEditorPageOrientation.Portrait, 300, 1500)]
    public void APictureTallerThanThePage_IsFittedToIt(RichEditorPageOrientation orientation, int w, int h)
    {
        var ed = Laid(new RichEditor { Document = new FlowDocument(), ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A4, PageOrientation = orientation }, 1200, 900);
        ed.PlaceCaretAt(ed.Document!.Blocks.OfType<Paragraph>().First(), 0);
        ed.InsertImageBytes(Bmp(w, h));
        var img = ed.Document.Blocks.OfType<ImageBlock>().Single();
        Assert.True(img.Height <= ed.PaperContentHeight, $"{img.Height} on a page of {ed.PaperContentHeight}");
        Assert.True(img.Height > ed.PaperContentHeight * 0.9, $"{img.Height} of {ed.PaperContentHeight}");
        Assert.Equal((double)w / h, img.Width / img.Height, 3);
    }

    // Control: one that fits keeps its size, and a document without pages has no page to fit.
    [AvaloniaTheory]
    [InlineData(RichEditorPageSize.A4, 300, 400)]
    [InlineData(RichEditorPageSize.Continuous, 250, 1000)]
    public void APictureThatFits_KeepsItsSize(RichEditorPageSize size, int w, int h)
    {
        var ed = Laid(new RichEditor { Document = new FlowDocument(), ViewMode = RichEditorViewMode.Page, PageSize = size, PageOrientation = RichEditorPageOrientation.Landscape }, 1200, 900);
        ed.PlaceCaretAt(ed.Document!.Blocks.OfType<Paragraph>().First(), 0);
        ed.InsertImageBytes(Bmp(w, h));
        var img = ed.Document.Blocks.OfType<ImageBlock>().Single();
        Assert.Equal((w, h), ((int)img.Width, (int)img.Height));
    }

    // A PDF draws each picture at print resolution. Those bitmaps went into the cache the screen draws from, so after one
    // save every picture of the document was held at print size (21 -> 214 MB), and the undo history, which counts them,
    // kept fewer steps.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SavingAPdf_LeavesNoPrintSizedPictures(bool page)
    {
        var img = new ImageBlock { Width = 200, Height = 150 };
        img.SetImageData(Bmp(1600, 1200), "image/bmp");
        var doc = new FlowDocument();
        doc.Blocks.Add(img);
        var ed = Laid(new RichEditor { Document = doc }, 600, 800);
        using (var rtb = new RenderTargetBitmap(new PixelSize(600, 800))) rtb.Render(ed);
        var before = ed._displayImages.CachedFor(img.RawBytes!)?.PixelSize;
        Assert.InRange(before!.Value.Width, 200, 300);

        if (page) (ed.RenderPrintPage(0, 300) as IDisposable)?.Dispose();
        else { using var ms = new MemoryStream(); ed.SavePdf(ms); }

        Assert.Equal(before, ed._displayImages.CachedFor(img.RawBytes!)?.PixelSize);
    }
}
