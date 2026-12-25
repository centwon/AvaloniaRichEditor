using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using SkiaSharp;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>A PDF holds the pictures of the pages it is at, not of the whole document (2026-12-25): each was kept at print
/// size until the last page, 780 MB for 40 photos.</summary>
public class PrintedPicturesTests
{
    private static byte[] Photo(int seed)
    {
        using var bmp = new SKBitmap(400, 300);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(new SKColor((byte)(seed * 40), 120, 200));
            using var paint = new SKPaint { Color = new SKColor(255, (byte)(seed * 25), 0) };
            c.DrawRect(40, 40, 100 + seed * 10, 90, paint);
        }
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static ImageBlock Block(byte[] bytes, double width = 560, double height = 700)
    {
        var img = new ImageBlock { Width = width, Height = height };
        img.SetImageData(bytes, "image/png");
        return img;
    }

    // A photo to a page, with the first page's logo on the last page again.
    private static (RichEditor ed, byte[] logo, byte[][] photos) Album(int pages)
    {
        var logo = Photo(9);
        var photos = Enumerable.Range(0, pages).Select(Photo).ToArray();
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(Block(logo, 60, 45));
        foreach (var p in photos) doc.Blocks.Add(Block(p));
        doc.Blocks.Add(Block(logo, 60, 45));
        return (new RichEditor { Document = doc, PageSize = RichEditorPageSize.A4 }, logo, photos);
    }

    // Whether a good part of the page is photo number i's own colour.
    private static bool Shows(IEnumerable<SKColor> page, int i)
        => page.Count(c => Math.Abs(c.Red - i * 40) < 8 && Math.Abs(c.Green - 120) < 8 && Math.Abs(c.Blue - 200) < 8) > 50_000;

    [AvaloniaFact]
    public void APageByItself_HasItsPicture()
    {
        var (ed, _, _) = Album(3);
        using var page = ed.RenderPrintPage(1, 72);
        int stride = page.PixelSize.Width * 4;
        var px = new byte[stride * page.PixelSize.Height];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { page.CopyPixels(new Avalonia.PixelRect(page.PixelSize), handle.AddrOfPinnedObject(), px.Length, stride); }
        finally { handle.Free(); }
        bool rgba = page.Format == Avalonia.Platform.PixelFormat.Rgba8888; // macOS
        var colours = Enumerable.Range(0, px.Length / 4).Select(i => rgba
            ? new SKColor(px[i * 4], px[i * 4 + 1], px[i * 4 + 2]) : new SKColor(px[i * 4 + 2], px[i * 4 + 1], px[i * 4])).ToList();
        Assert.Contains(Enumerable.Range(0, 3), i => Shows(colours, i));
        Assert.Null(ed._printImages);
    }

    [AvaloniaFact]
    public void APrint_HoldsThePicturesOfTwoPagesAtMost_AndTheRepeatedOnes()
    {
        var (ed, logo, photos) = Album(6);
        var breaks = ed.ComputePageBreaks(ed.PaperContentWidth, ed.PaperContentHeight);
        Assert.True(breaks.Count >= 6, $"{breaks.Count} pages"); // Control: a page to a photo

        using var target = new SKBitmap(600, 850);
        using var canvas = new SKCanvas(target);
        var bitmaps = new Dictionary<byte[], Bitmap>();
        var printed = new List<int>();
        ed.BeginPrint();
        for (int page = 0; page < breaks.Count; page++)
        {
            ed.DrawVectorPage(canvas, page, breaks);
            for (int i = 0; i < photos.Length; i++) if (Shows(target.Pixels, i)) printed.Add(i);
            var held = photos.Where(p => ed._printImages!.CachedFor(p) != null).ToList();
            Assert.InRange(held.Count, 1, 2);
            foreach (var p in held) bitmaps[p] = ed._printImages!.CachedFor(p)!;
            if (ed._printImages!.CachedFor(logo) is { } l)
            {
                if (bitmaps.TryGetValue(logo, out var before)) Assert.Same(before, l); // not decoded again
                bitmaps[logo] = l;
            }
            else Assert.Fail($"page {page + 1}: the logo of the last page was let go");
        }
        Assert.Equal(Enumerable.Range(0, 6), printed.Distinct());
        Assert.Equal(7, bitmaps.Count);
        ed.EndPrint();
        Assert.All(bitmaps.Values, b => Assert.Throws<ObjectDisposedException>(() => _ = b.PixelSize)); // and their memory is back
    }

    // A row that runs on over the break draws its picture on both pages: with the first page's let go it was decoded again,
    // and in the file twice.
    [AvaloniaFact]
    public void ThePageBefore_KeepsItsPictures()
    {
        var cache = new ImageDisplayCache();
        var none = new HashSet<byte[]>();
        byte[] photo = Photo(1);
        cache.NextPage(none);
        var bitmap = cache.Get(photo, null, 200, 150);
        cache.NextPage(none);
        Assert.Same(bitmap, cache.CachedFor(photo));
        Assert.Same(bitmap, cache.Get(photo, null, 200, 150)); // drawn on this page too
        cache.NextPage(none);
        Assert.Same(bitmap, cache.CachedFor(photo));
        cache.NextPage(none);
        Assert.Null(cache.CachedFor(photo));

        byte[] broken = [1, 2, 3]; // remembered: a picture that does not decode is not tried again for every page
        Assert.Null(cache.Get(broken, null, 10, 10));
        int decodes = 0;
        void Count(object? s, RichEditorFaultEventArgs e) => decodes++;
        RichEditorDiagnostics.Fault += Count;
        try
        {
            for (int i = 0; i < 4; i++)
            {
                cache.NextPage(none);
                RichEditorDiagnostics.Reset(); // each distinct fault is told once
                Assert.Null(cache.Get(broken, null, 10, 10));
            }
        }
        finally { RichEditorDiagnostics.Fault -= Count; }
        Assert.Equal(0, decodes);
    }

    // The same bytes in two places are one picture in the file, as they were when every bitmap stayed.
    [AvaloniaFact]
    public void ARepeatedPicture_IsInThePdfOnce()
    {
        var (ed, _, _) = Album(5);
        using var ms = new MemoryStream();
        ed.SavePdf(ms);
        string pdf = System.Text.Encoding.Latin1.GetString(ms.ToArray());
        Assert.Equal(6, Regex.Count(pdf, @"/Subtype\s*/Image"));
        Assert.Null(ed._printImages);
    }

    // The pictures of a page printed by itself, and what the screen has, are nobody else's.
    [AvaloniaFact]
    public void ScreenPictures_OutliveAPrint()
    {
        var (ed, _, photos) = Album(3);
        ed.Measure(new Avalonia.Size(800, double.PositiveInfinity));
        ed.Arrange(new Avalonia.Rect(0, 0, 800, ed.DesiredSize.Height));
        using (var rtb = new RenderTargetBitmap(new Avalonia.PixelSize(800, 1000))) rtb.Render(ed);
        var onScreen = photos.Select(p => ed._displayImages.CachedFor(p)).ToList();
        Assert.NotNull(onScreen[0]);

        (ed.RenderPrintPage(0, 300) as IDisposable)?.Dispose();
        using (var ms = new MemoryStream()) ed.SavePdf(ms);

        for (int i = 0; i < photos.Length; i++)
        {
            Assert.Same(onScreen[i], ed._displayImages.CachedFor(photos[i]));
            if (onScreen[i] != null) Assert.True(onScreen[i]!.PixelSize.Width > 0);
        }
    }
}
