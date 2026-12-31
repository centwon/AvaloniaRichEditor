using System;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using SkiaSharp;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>A paint draws one viewport more on each side than the screen shows, and a picture was decoded inside the paint
/// that drew it first: each 12-megapixel photo a scroll came near held it up by 53 ms, four frames (measured 2026-12-31).
/// Now the paint decodes only what is in view, and the rest is decoded on another thread before it gets there.</summary>
public class PicturesDecodedAheadTests
{
    public enum Kind { Block, InCell, Inline }
    public enum View { Continuous, Pages, PagesWithoutPaper }

    private const int W = 900, H = 400;

    private static byte[] Red(int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        bmp.Erase(new SKColor(230, 20, 20));
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static Block Picture(Kind kind, byte[] bytes)
    {
        if (kind == Kind.Inline)
        {
            var inline = new InlineImage { Width = 200, Height = 150 };
            inline.SetImageData(bytes, "image/png");
            var p = new Paragraph();
            p.Inlines.Add(inline);
            return p;
        }
        var block = new ImageBlock { Width = 200, Height = 150 };
        block.SetImageData(bytes, "image/png");
        if (kind == Kind.Block) return block;
        var table = new TableBlock(1, 1);
        table.Cells[0][0].Blocks.Insert(0, block);
        return table;
    }

    // Lines of text, the picture about 500 px down — out of the 400 px in view, and within the viewport drawn beyond it —
    // and enough text after it to scroll.
    private static Hosted Show(Kind kind, View view, byte[] bytes, int linesBefore = 21, params byte[][] more)
    {
        var doc = new FlowDocument();
        void Lines(int n) { for (int i = 0; i < n; i++) { var p = new Paragraph(); p.Inlines.Add(new Run { Text = "line " + i }); doc.Blocks.Add(p); } }
        Lines(linesBefore);
        doc.Blocks.Add(Picture(kind, bytes));
        foreach (var b in more) doc.Blocks.Add(Picture(kind, b));
        Lines(60);
        var ed = new RichEditor
        {
            Document = doc,
            ViewMode = view == View.Continuous ? RichEditorViewMode.Continuous : RichEditorViewMode.Page,
            PageSize = RichEditorPageSize.A4,
            ShowPageBoundaries = view == View.Pages,
        };
        Assert.Equal(view != View.Continuous, ed.IsPaged);
        var scroller = new ScrollViewer { Content = ed };
        return new Hosted(ed, scroller, bytes);
    }

    private sealed class Hosted : IDisposable
    {
        private readonly Avalonia.Themes.Fluent.FluentTheme _theme = new(); // an untemplated ScrollViewer has no viewport
        public readonly RichEditor Editor;
        public readonly ScrollViewer Scroller;
        public readonly Window Window;
        public readonly byte[] Bytes;

        public Hosted(RichEditor ed, ScrollViewer scroller, byte[] bytes)
        {
            (Editor, Scroller, Bytes) = (ed, scroller, bytes);
            Application.Current!.Styles.Add(_theme);
            Window = new Window { Width = W, Height = H, Content = scroller };
            Window.Show();
            Window.UpdateLayout();
        }

        public Bitmap? Decoded => Editor._displayImages.CachedFor(Bytes);

        public void ScrollTo(double y) { Scroller.Offset = new Vector(0, y); Window.UpdateLayout(); }

        public void Dispose() // never Close: see InteractionHost
        {
            Window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Application.Current!.Styles.Remove(_theme);
        }
    }

    private static int RedPixels(Visual v)
    {
        using var rtb = new RenderTargetBitmap(new PixelSize(W, H));
        rtb.Render(v);
        return Reds(rtb);
    }

    private static int Reds(Bitmap bmp)
    {
        int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
        var px = new byte[w * 4 * h];
        var pin = System.Runtime.InteropServices.GCHandle.Alloc(px, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), pin.AddrOfPinnedObject(), px.Length, w * 4); }
        finally { pin.Free(); }
        // Red comes first or third by platform; the picture has no blue.
        return Enumerable.Range(0, w * h).Count(i => Math.Max(px[i * 4], px[i * 4 + 2]) > 200 && Math.Min(px[i * 4], px[i * 4 + 2]) < 60 && px[i * 4 + 1] < 60);
    }

    private static bool Until(Func<bool> done, int ms = 5000)
    {
        for (int i = 0; i < ms / 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    public static TheoryData<Kind, View> All()
    {
        var all = new TheoryData<Kind, View>();
        foreach (var k in Enum.GetValues<Kind>()) foreach (var v in Enum.GetValues<View>()) all.Add(k, v);
        return all;
    }

    [AvaloniaTheory, MemberData(nameof(All))]
    public void APictureOutOfView_IsDecodedOffThePaint_AndIsThereWhenItComesIntoView(Kind kind, View view)
    {
        using var h = Show(kind, view, Red(1000, 750));
        Assert.Equal(H, h.Scroller.Viewport.Height); // Control: culled to a viewport
        Assert.Equal(0, RedPixels(h.Scroller)); // Control: painted, and the picture is not in view
        Assert.Null(h.Decoded); // the paint did not wait for it

        Assert.True(Until(() => h.Decoded != null), "never decoded");
        var ready = h.Decoded!;
        Assert.InRange(ready.PixelSize.Width, 100, 251); // for the size it is drawn at, as ever (a cell makes it smaller)

        h.ScrollTo(400);
        Assert.True(RedPixels(h.Scroller) > 5_000, "not drawn");
        Assert.Same(ready, h.Decoded); // and not decoded again
    }

    // A jump, or a scroll faster than the decoding: the picture is in the first paint that shows its place.
    [AvaloniaTheory, MemberData(nameof(All))]
    public void APictureInView_IsInThatVeryPaint(Kind kind, View view)
    {
        using var h = Show(kind, view, Red(1002, 750));
        h.ScrollTo(400);
        Assert.True(RedPixels(h.Scroller) > 5_000, "not drawn");
        Assert.NotNull(h.Decoded);
    }

    // Pages stand apart in the view, so what the screen shows of the document has to be told page by page. Several pages down,
    // with only the foot of the picture left at the top of the screen, a little off is out of view.
    [AvaloniaTheory, MemberData(nameof(All))]
    public void APictureFarDown_IsInThePaintOfAJumpToIt(Kind kind, View view)
    {
        const int lines = 300, some = 2_000;
        double y = 5000;
        using (var looked = Show(kind, view, Red(1006, 750), lines))
        {
            bool Seen(double at) { looked.ScrollTo(at); return RedPixels(looked.Scroller) > some; }
            while (!Seen(y)) Assert.True((y += 200) < 15_000, "not found");
            while (Seen(y + 10)) y += 10;
        }

        using var h = Show(kind, view, Red(1008, 750), lines);
        RedPixels(h.Scroller);
        Assert.False(Until(() => h.Decoded != null, 50)); // Control: too far down to be decoded ahead
        h.ScrollTo(y);
        Assert.True(RedPixels(h.Scroller) > some, "not drawn");
    }

    // The scroll gets there before the decoding is done.
    [AvaloniaFact]
    public void APictureBeingDecoded_IsWaitedFor_AndKeptOnce()
    {
        using var h = Show(Kind.Block, View.Continuous, Red(4000, 3000));
        RedPixels(h.Scroller); // begins it
        Assert.Null(h.Decoded);
        h.ScrollTo(400);
        Assert.True(RedPixels(h.Scroller) > 5_000, "not drawn");
        var drawn = h.Decoded;
        Assert.NotNull(drawn);
        Assert.False(Until(() => !ReferenceEquals(drawn, h.Decoded), 100)); // what was decoded beside does not replace it
    }

    // Where the caret beside a picture is comes from drawing the picture: left to be decoded, the view did not follow it.
    [AvaloniaTheory, InlineData(View.Continuous), InlineData(View.Pages), InlineData(View.PagesWithoutPaper)]
    public void TheCaretGoingToAPictureOutOfView_BringsItIntoView(View view)
    {
        using var h = Show(Kind.Block, view, Red(1016, 750));
        var blocks = h.Editor.Document!.Blocks;
        var picture = blocks.OfType<ImageBlock>().Single();
        var before = (Paragraph)blocks[blocks.IndexOf(picture) - 1];
        h.Editor._caretPosition = h.Editor._selectionStart = h.Editor._selectionEnd = new TextPointer(before, "line 20".Length);
        h.Editor.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Right });
        Assert.Same(picture, h.Editor._caretBlock); // Control: that is where the key goes
        RedPixels(h.Scroller);
        Until(() => false, 200);
        Assert.True(RedPixels(h.Scroller) > 28_000, "the picture is not all in view");
    }

    [AvaloniaFact]
    public void EveryPictureOutOfView_IsDecoded_WithoutAPaintOfItsOwn()
    {
        byte[][] all = [Red(1014, 750), Red(1010, 750), Red(1012, 750)];
        using var h = Show(Kind.Inline, View.Continuous, all[0], 60, all[1], all[2]);
        RedInFrame(h.Window);
        bool Ready() => all.All(b => h.Editor._displayImages.CachedFor(b) != null);

        int PaintsOfAScrollNear()
        {
            h.ScrollTo(0);
            RedInFrame(h.Window);
            int before = h.Editor._renders;
            h.ScrollTo(840);
            Assert.True(Until(() => { Assert.Equal(0, RedInFrame(h.Window)); return Ready(); }), "never decoded");
            Until(() => { RedInFrame(h.Window); return false; }, 50);
            return h.Editor._renders - before;
        }

        Assert.False(Ready()); // Control: too far down as yet
        int decoding = PaintsOfAScrollNear(), decoded = PaintsOfAScrollNear();
        Assert.Equal(decoded, decoding); // one of its own held a scroll up for a frame
    }

    // No paint follows the decoding, so whatever brings a picture into view has to bring one. Real frames, through the
    // compositor: a RenderTargetBitmap paints whether or not anything asked for it.
    [AvaloniaTheory, InlineData("scroll"), InlineData("taller window"), InlineData("zoom out")]
    public void WhateverBringsAPictureIntoView_PaintsIt(string by)
    {
        using var h = Show(Kind.Block, View.Continuous, Red(1018, 750));
        var zoom = new LayoutTransformControl { LayoutTransform = new Avalonia.Media.ScaleTransform(1, 1) }; // as RichEditorView zooms
        h.Scroller.Content = null;
        zoom.Child = h.Editor;
        h.Scroller.Content = zoom;

        Assert.Equal(0, RedInFrame(h.Window)); // Control
        Assert.True(Until(() => h.Decoded != null), "never decoded");
        if (by == "scroll") h.Scroller.Offset = new Vector(0, 400);
        else if (by == "taller window") h.Window.Height = 800;
        else zoom.LayoutTransform = new Avalonia.Media.ScaleTransform(0.5, 0.5);
        Assert.True(RedInFrame(h.Window) > 5_000, "not drawn");
    }

    private static int RedInFrame(Window window)
    {
        for (int i = 0; i < 3; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        using var frame = Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)!;
        return Reds(frame);
    }

    [AvaloniaFact]
    public void APictureThatDoesNotDecode_IsTriedOnce()
    {
        int faults = 0;
        void Count(object? s, RichEditorFaultEventArgs e) { Interlocked.Increment(ref faults); RichEditorDiagnostics.Reset(); }
        RichEditorDiagnostics.Reset();
        RichEditorDiagnostics.Fault += Count;
        try
        {
            using var h = Show(Kind.Block, View.Continuous, Red(1004, 750)[..30]);
            RedPixels(h.Scroller);
            Assert.True(Until(() => Volatile.Read(ref faults) > 0), "never tried");
            Dispatcher.UIThread.RunJobs();
            int after = faults;
            for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); RedPixels(h.Scroller); Thread.Sleep(20); }
            Assert.Equal(after, faults);
        }
        finally { RichEditorDiagnostics.Fault -= Count; }
    }
}
