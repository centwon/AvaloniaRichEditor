using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>A blink shows or hides the caret and draws nothing else (2026-12-25). It repainted everything in view, twice a
/// second for as long as the editor had the focus. Real frames, through the compositor: a RenderTargetBitmap calls Render
/// itself and would not show the difference.</summary>
public class CaretBlinkRenderTests
{
    private const int W = 500, H = 400;

    private sealed class Shown : IDisposable
    {
        private readonly Avalonia.Themes.Fluent.FluentTheme _theme = new(); // an untemplated ScrollViewer has no viewport
        public readonly RichEditor Editor;
        public readonly Window Window;

        public Shown(RichEditor ed, double zoom = 1)
        {
            Application.Current!.Styles.Add(_theme);
            Editor = ed;
            Control content = zoom == 1 ? ed : new LayoutTransformControl { Child = ed, LayoutTransform = new ScaleTransform(zoom, zoom) };
            Window = new Window { Width = W, Height = H, Content = new ScrollViewer { Content = content }, Background = Brushes.White };
            Window.Show();
            Frame();
            ed.Focus();
            Frame();
        }

        public byte[] Frame()
        {
            for (int i = 0; i < 3; i++)
            {
                Window.UpdateLayout();
                Editor._caretTimer.Stop(); // a blink comes from Blink alone, however slow the machine
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
            using var bmp = Window.CaptureRenderedFrame()!;
            var buf = new byte[W * 4 * H];
            var pin = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try { bmp.CopyPixels(new PixelRect(0, 0, W, H), pin.AddrOfPinnedObject(), buf.Length, W * 4); }
            finally { pin.Free(); }
            return buf;
        }

        public void Blink() => ((EventHandler)typeof(DispatcherTimer).GetField("Tick", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(Editor._caretTimer)!)(Editor._caretTimer, EventArgs.Empty);

        public void Dispose()
        {
            ((ScrollViewer)Window.Content!).Content = null; // the editor may go to another window
            Window.Content = null; // never Close(): the last headless top-level takes the dispatcher with it
            Dispatcher.UIThread.RunJobs();
            Application.Current!.Styles.Remove(_theme);
        }
    }

    // Where two frames differ; null when nowhere.
    private static Rect? Changed(byte[] a, byte[] b, int tolerance = 0)
    {
        int l = W, t = H, r = -1, u = -1;
        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) <= tolerance) continue;
            int x = i / 4 % W, y = i / 4 / W;
            (l, t, r, u) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x), Math.Max(u, y));
        }
        return r < 0 ? null : new Rect(l, t, r - l + 1, u - t + 1);
    }

    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text, FontSize = 12 } } };

    private static FlowDocument Text(int paragraphs)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        for (int i = 0; i < paragraphs; i++) doc.Blocks.Add(P($"Paragraph {i} of a document"));
        return doc;
    }

    private static void Put(RichEditor ed, Paragraph p, int offset)
    {
        ed.PlaceCaretAt(p, offset);
        ed._isCaretVisible = true;
        ed.InvalidateVisual();
    }

    // The places a caret stands in, each with its document.
    private static RichEditor At(string where)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        doc.Blocks.Add(P("above"));
        var ed = new RichEditor { Document = doc };
        var tb = new TableBlock(2, 3);
        Paragraph at = P("text here");
        int offset = 2;
        switch (where)
        {
            case "text": doc.Blocks.Add(at); break;
            case "big": at.Inlines.OfType<Run>().Single().FontSize = 40; doc.Blocks.Add(at); break;
            case "empty": doc.Blocks.Add(at = new Paragraph()); offset = 0; break;
            case "cell":
                doc.Blocks.Add(tb);
                ((Paragraph)tb.Cells[1][1].Blocks[0]).Inlines.Add(new Run { Text = "cell" });
                at = (Paragraph)tb.Cells[1][1].Blocks[0];
                break;
            case "page 2":
                ed.PageSize = RichEditorPageSize.A5;
                ed.ViewMode = RichEditorViewMode.Page;
                for (int i = 0; i < 60; i++) doc.Blocks.Add(P("line " + i));
                break;
            default: doc.Blocks.Add(tb); doc.Blocks.Add(at); break;
        }
        ed.PlaceCaretAt(at, where == "page 2" ? 0 : offset);
        if (where is "before a table" or "after a table") { ed._caretBlock = tb; ed._caretBlockAfter = where == "after a table"; }
        return ed;
    }

    [AvaloniaTheory]
    [InlineData("text", 1)]
    [InlineData("text", 1.25)]
    [InlineData("big", 1)]
    [InlineData("empty", 1)]
    [InlineData("cell", 1)]
    [InlineData("cell", 1.5)]
    [InlineData("before a table", 1)]
    [InlineData("after a table", 1)]
    public void ABlink_DrawsOnlyTheCaret(string where, double zoom)
    {
        using var h = new Shown(At(where), zoom);
        var lit = h.Frame();
        int drawn = h.Editor._renders;

        h.Blink();
        var dark = h.Frame();
        h.Blink();
        var again = h.Frame();

        Assert.Equal(drawn, h.Editor._renders);
        var caret = Changed(lit, dark);
        Assert.NotNull(caret);
        Assert.InRange(caret.Value.Width, 1, 4 * zoom);
        Assert.InRange(caret.Value.Height, 10 * zoom, (where == "big" ? 80 : 32) * zoom);
        Assert.Null(Changed(lit, again));
    }

    // Its own visual and a line in the content are one caret to the eye: same place, same size, same colour.
    [AvaloniaTheory]
    [InlineData("text", 1)]
    [InlineData("text", 1.25)]
    [InlineData("text", 0.8)]
    [InlineData("big", 1.5)]
    [InlineData("empty", 1)]
    [InlineData("cell", 1.25)]
    [InlineData("before a table", 1)]
    [InlineData("after a table", 1.25)]
    public void TheCaretsVisual_IsTheLineItWas(string where, double zoom)
    {
        using var h = new Shown(At(where), zoom);
        h.Editor.CaretBrush = new SolidColorBrush(Color.FromRgb(200, 30, 60), 0.7);
        var visual = h.Frame();

        // A brush of two stops of one colour is no solid one: the caret is drawn in the content.
        h.Editor.CaretBrush = new LinearGradientBrush
        {
            Opacity = 0.7,
            GradientStops = { new GradientStop(Color.FromRgb(200, 30, 60), 0), new GradientStop(Color.FromRgb(200, 30, 60), 1) },
        };
        var line = h.Frame();
        Assert.False(Child(h.Editor)!.Visible && !where.EndsWith("a table")); // a caret beside a block is black, whatever the brush

        // Skia rounds a barely covered edge pixel of a line and of a rectangle differently (some 25 of 255); an edge cut
        // off, as clipping the visual to its bounds did when zoomed, is 90.
        Assert.Null(Changed(visual, line, tolerance: 30));
        h.Blink();
        Assert.NotNull(Changed(line, h.Frame())); // Control: there was a caret to compare
    }

    private static CompositionVisual? Child(Visual v)
        => ElementComposition.GetElementChildVisual(v);

    // On a dark canvas the caret was black, and not to be seen, until the host set a brush for it as well; one set for it was
    // then as hard to see on the white paper. With none of its own it is the colour of the text typed there.
    [AvaloniaTheory]
    [InlineData("text", RichEditorViewMode.Continuous)]
    [InlineData("text", RichEditorViewMode.Page)]
    [InlineData("before a table", RichEditorViewMode.Continuous)]
    [InlineData("before a table", RichEditorViewMode.Page)]
    public void WithNoBrushOfItsOwn_TheCaretIsTheColourOfTheText(string where, RichEditorViewMode mode)
    {
        var ed = At(where);
        ed.ViewMode = mode;
        ed.PageSize = RichEditorPageSize.A5;
        using var h = new Shown(ed);
        Color Caret() { h.Frame(); return ((CompositionSolidColorVisual)Child(ed)!).Color; }
        Assert.Equal(Colors.Black, Caret());
        ed.DefaultForeground = Brushes.Lime;
        Assert.Equal(mode == RichEditorViewMode.Page ? Colors.Black : Colors.Lime, Caret());
        if (where != "text") return; // beside a block it is that of the text, whatever the brush
        var style = new Style(x => x.OfType<RichEditor>()) { Setters = { new Setter(RichEditor.CaretBrushProperty, Brushes.Red) } };
        ed.Styles.Add(style);
        Assert.Equal(Colors.Red, Caret());
        ed.CaretBrush = Brushes.Black;
        Assert.Equal(Colors.Black, Caret());
        ed.ClearValue(RichEditor.CaretBrushProperty);
        ed.Styles.Remove(style);
        Assert.Equal(mode == RichEditorViewMode.Page ? Colors.Black : Colors.Lime, Caret());
    }

    // A brush that is not one colour cannot be the visual's: it is drawn as before, and still blinks.
    [AvaloniaFact]
    public void AGradientCaret_StillBlinks()
    {
        var ed = At("text");
        ed.CaretBrush = new LinearGradientBrush { GradientStops = { new GradientStop(Colors.Red, 0), new GradientStop(Colors.Blue, 1) } };
        using var h = new Shown(ed);
        var lit = h.Frame();
        h.Blink();
        var dark = h.Frame();
        h.Blink();
        Assert.InRange(Changed(lit, dark)!.Value.Height, 10, 32);
        Assert.Null(Changed(lit, h.Frame()));
    }

    // The brush can change without a new one being set, which nothing tells the editor: the next blink takes it.
    [AvaloniaFact]
    public void ABrushThatChangesItsColour_IsFollowed()
    {
        var brush = new SolidColorBrush(Colors.Red);
        var ed = At("text");
        ed.CaretBrush = brush;
        using var h = new Shown(ed);
        var red = h.Frame();
        brush.Color = Colors.Blue;
        h.Blink();
        h.Blink();
        Assert.NotNull(Changed(red, h.Frame()));
    }

    [AvaloniaFact]
    public void TheCaret_GoesWithTheFocus_AndStaysInAViewerThatAsksForIt()
    {
        using var h = new Shown(At("text"));
        var lit = h.Frame();
        h.Editor.IsReadOnly = true;
        var viewer = h.Frame();
        Assert.InRange(Changed(lit, viewer)!.Value.Width, 1, 4);
        h.Editor.ShowCaretWhenReadOnly = true;
        Assert.Null(Changed(lit, h.Frame()));
        h.Editor.IsReadOnly = false;
        Assert.Null(Changed(lit, h.Frame()));
        h.Window.FocusManager!.Focus(null);
        Assert.False(h.Editor.IsFocused);
        Assert.Null(Changed(viewer, h.Frame()));
        h.Editor.Focus();
        Assert.Null(Changed(lit, h.Frame()));
        h.Editor.Document = null;
        h.Editor.ShowCaretWhenReadOnly = false;
        Assert.False(Child(h.Editor)!.Visible & h.Frame().Length == 0);
        Assert.False(Child(h.Editor)!.Visible);
    }

    // Taken out of one window and put into another, as a tab dragged off is.
    [AvaloniaFact]
    public void AnEditorMovedToAnotherWindow_TakesItsCaretAlong()
    {
        var ed = At("text");
        byte[] first;
        using (var h = new Shown(ed)) { first = h.Frame(); Assert.NotNull(Child(ed)); }
        Assert.Null(Child(ed));
        using var other = new Shown(ed);
        Assert.Null(Changed(first, other.Frame()));
        other.Blink();
        Assert.NotNull(Changed(first, other.Frame()));
    }

    // It lies over the text and takes no pointer from it.
    [AvaloniaFact]
    public void APressOnTheCaret_ReachesTheEditor()
    {
        using var h = new Shown(At("text"));
        h.Frame();
        Point at = h.Editor.TranslatePoint(h.Editor._lastCaretPoint + new Point(0, 5), h.Window)!.Value;
        int presses = 0;
        h.Editor.AddHandler(InputElement.PointerPressedEvent, (_, _) => presses++, handledEventsToo: true);
        h.Window.MouseDown(at, MouseButton.Left);
        h.Window.MouseUp(at, MouseButton.Left);
        Assert.Equal(1, presses);
    }

    // The blink drew everything again, so a change that forgot to ask for a repaint showed half a second later by itself.
    // It does not any more: what a command, a key, the pointer or a property changes on the screen has to be asked for. Each
    // command and property first, from a state where it shows; then all of them, keys and the pointer in random order.
    [AvaloniaFact]
    public void EachCommandAndProperty_AsksForItsRepaint()
    {
        var wrong = new List<string>();
        foreach (var (name, run) in Commands)
        {
            using var h = Sample(pages: true, zoom: 0.45);
            var ed = h.Editor;
            var first = (Paragraph)ed.Document!.Blocks[0];
            bool inTable = name is "InsertRowBelow" or "DeleteColumn";
            if (inTable) Put(ed, (Paragraph)((TableBlock)ed.Document.Blocks[1]).Cells[1][1].Blocks[0], 0);
            else { Put(ed, first, 2); ed._selectionEnd = ed._caretPosition = new TextPointer(first, 9); }
            if (name == "ClearFindHighlight") ed.SetFindHighlight("a", false);
            if (name == "ShowCaretWhenReadOnly") ed.IsReadOnly = true;
            if (name == "undo") ed.ToggleQuote();
            if (name == "redo") { ed.ToggleQuote(); ed.Undo(); }
            if (name == "scroll") { ((LayoutTransformControl)ed.Parent!).LayoutTransform = new ScaleTransform(1.5, 1.5); }
            var before = h.Frame();
            run(h, new Random(1));
            if (Stale(h, out var fresh) is { } stale) wrong.Add($"{name}: {stale}");
            if (Changed(before, fresh) == null) wrong.Add($"{name}: changed nothing, so nothing was tested");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    // Found by the search below: a press on a boundary took the block caret, or a picture's selection, and left it on the
    // screen until the next blink.
    [AvaloniaTheory]
    [InlineData("caret before a table")]
    [InlineData("picture in the line")]
    public void APressOnATableBoundary_TakesTheOldCaretOffTheScreen(string what)
    {
        using var h = Sample(pages: false, zoom: 1);
        var ed = h.Editor;
        var first = (Paragraph)ed.Document!.Blocks[0];
        if (what == "caret before a table") ed._caretBlock = ed.Document.Blocks[1];
        else
        {
            Put(ed, first, 3);
            ed.InsertInlineImage(Picture);
            h.Frame();
            ed._selectedInline = (first, first.Inlines.OfType<InlineImage>().Single());
        }
        ed.InvalidateVisual();
        h.Frame();
        Assert.NotEmpty(ed._columnBoundaries);
        h.Window.MouseDown(ed.TranslatePoint(ed._columnBoundaries[0].rect.Center, h.Window)!.Value, MouseButton.Left);
        Assert.True(ed._caretBlock == null && ed._selectedInline == null);
        Assert.Null(Stale(h, out _));
    }

    [AvaloniaFact]
    public void WhateverChangesTheView_AsksForARepaint()
    {
        int seeds = int.TryParse(Environment.GetEnvironmentVariable("RICHEDITOR_REPAINT_SEEDS"), out int s) && s > 0 ? s : 5;
        int from = int.TryParse(Environment.GetEnvironmentVariable("RICHEDITOR_REPAINT_FROM"), out int f) ? f : 0;
        var wrong = new List<string>();
        int changed = 0;
        for (int seed = from; seed < from + seeds; seed++)
        {
            var rng = new Random(seed);
            using var h = Sample(pages: seed % 2 == 0, zoom: seed % 2 == 0 ? 0.45 : seed % 3 == 0 ? 1.25 : 1);
            var before = h.Frame();
            bool down = false;
            var at = new Point(60, 20);
            for (int i = 0; i < 100; i++)
            {
                string op;
                if (!down && rng.Next(3) == 0) { var (name, run) = Commands[rng.Next(Commands.Length)]; run(h, rng); op = name; }
                else op = KeyOrPointer(h, rng, ref down, ref at);
                if (Stale(h, out var fresh) is { } stale) wrong.Add($"seed {seed}, step {i}, {op}: {stale}");
                if (Changed(before, fresh) != null) changed++;
                before = fresh;
            }
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.True(changed > seeds * 25, $"only {changed} steps changed the view");
    }

    private static Shown Sample(bool pages, double zoom)
    {
        var doc = Text(3);
        doc.Blocks.Insert(1, new TableBlock(3, 3));
        var picture = new ImageBlock { Width = 60, Height = 40 };
        picture.SetImageData(Picture, "image/png");
        doc.Blocks.Add(picture);
        doc.Blocks.Add(P("the last line of all"));
        var ed = new RichEditor { Document = doc, PageSize = pages ? RichEditorPageSize.A5 : RichEditorPageSize.Continuous };
        if (pages) ed.ViewMode = RichEditorViewMode.Page;
        var h = new Shown(ed, zoom);
        Put(ed, (Paragraph)doc.Blocks[0], 3);
        return h;
    }

    // What is on the screen, against the same content drawn again: null when they are one. The change events go out with
    // the paint, so one still waiting is a repaint nobody asked for as well.
    private static string? Stale(Shown h, out byte[] fresh)
    {
        var shown = h.Frame();
        bool waiting = h.Editor._textChangedPending;
        h.Editor.InvalidateVisual();
        fresh = h.Frame();
        return Changed(shown, fresh) is { } stale ? $"not painted at {stale}" : waiting ? "TextChanged not raised" : null;
    }

    private static readonly byte[] Picture = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static SolidColorBrush AnyColor(Random r) => new(Color.FromRgb((byte)r.Next(200), (byte)r.Next(256), (byte)r.Next(256)));

    private static readonly (string name, Action<Shown, Random> run)[] Commands =
    [
        // On paper automatic text is black, and the desk is the page view's own.
        ("DefaultForeground", (h, r) => { h.Editor.ViewMode = RichEditorViewMode.Continuous; h.Editor.DefaultForeground = AnyColor(r); }),
        ("CaretBrush", (h, r) => h.Editor.CaretBrush = AnyColor(r)),
        ("SelectionBrush", (h, r) => h.Editor.SelectionBrush = AnyColor(r)),
        ("CanvasBackground", (h, r) => { h.Editor.ViewMode = RichEditorViewMode.Continuous; h.Editor.CanvasBackground = AnyColor(r); }),
        ("PageHeader", (h, r) => h.Editor.PageHeader = "H" + r.Next(9)),
        ("PageFooter", (h, r) => h.Editor.PageFooter = "F" + r.Next(9)),
        ("ShowPageNumbers", (h, _) => h.Editor.ShowPageNumbers = !h.Editor.ShowPageNumbers),
        ("PageMargin", (h, r) => h.Editor.PageMargin = new PageMargins(r.Next(16, 30))),
        ("PageOrientation", (h, _) => h.Editor.PageOrientation = 1 - h.Editor.PageOrientation),
        ("PageSize", (h, _) => h.Editor.PageSize = h.Editor.PageSize == RichEditorPageSize.A5 ? RichEditorPageSize.B5 : RichEditorPageSize.A5),
        ("ViewMode", (h, _) => h.Editor.ViewMode = 1 - h.Editor.ViewMode),
        ("IsReadOnly", (h, _) => h.Editor.IsReadOnly = !h.Editor.IsReadOnly),
        ("ShowCaretWhenReadOnly", (h, _) => h.Editor.ShowCaretWhenReadOnly = !h.Editor.ShowCaretWhenReadOnly),
        ("SetFindHighlight", (h, r) => h.Editor.SetFindHighlight("a", r.Next(2) == 0)),
        ("ClearFindHighlight", (h, _) => h.Editor.ClearFindHighlight()),
        ("DefaultFontSize", (h, r) => h.Editor.DefaultFontSize = r.Next(20, 30)),
        ("SetPreedit", (h, r) => h.Editor.SetPreedit("abc"[..r.Next(1, 4)])),
        ("undo", (h, _) => h.Editor.Undo()),
        ("redo", (h, _) => h.Editor.Redo()),
        ("focus", (h, _) => { if (h.Editor.IsFocused) h.Window.FocusManager!.Focus(null); else h.Editor.Focus(); }),
        ("scroll", (h, r) => ((ScrollViewer)h.Window.Content!).Offset = new Vector(0, r.Next(50, 200))),
        ("zoom", (h, r) => { if (h.Editor.Parent is LayoutTransformControl z) { double f = new[] { 0.6, 1.5, 0.45 }[r.Next(3)]; z.LayoutTransform = new ScaleTransform(f, f); } }),
        ("SelectAll", (h, _) => h.Editor.SelectAll()),
        ("ToggleBold", (h, _) => h.Editor.ToggleBold()),
        ("SetFontSize", (h, r) => h.Editor.SetFontSize(r.Next(14, 30))),
        ("SetForeground", (h, r) => h.Editor.SetForeground(AnyColor(r))),
        ("SetHighlight", (h, r) => h.Editor.SetHighlight(AnyColor(r))),
        ("SetHeading", (h, r) => h.Editor.SetHeading(r.Next(1, 4))),
        ("SetTextAlignment", (h, r) => h.Editor.SetTextAlignment(r.Next(2) == 0 ? TextAlignment.Center : TextAlignment.Right)),
        ("SetLineSpacing", (h, r) => h.Editor.SetLineSpacing(1.5 + r.NextDouble())),
        ("ToggleBullet", (h, _) => h.Editor.ToggleBullet()),
        ("ToggleQuote", (h, _) => h.Editor.ToggleQuote()),
        ("InsertTable", (h, _) => h.Editor.InsertTable(2, 2)),
        ("InsertRowBelow", (h, _) => h.Editor.InsertRowBelow()),
        ("DeleteColumn", (h, _) => h.Editor.DeleteColumn()),
        ("InsertImageBytes", (h, _) => h.Editor.InsertImageBytes(Picture)),
        ("InsertHtml", (h, _) => h.Editor.InsertHtml("<p>pasted <b>text</b></p>")),
        ("FindNext", (h, _) => h.Editor.FindNext("a", false)),
    ];

    // The box of a table being drawn is there from the press: nothing asked for the repaint, and the blink that used to bring
    // it no longer repaints the page.
    [AvaloniaFact]
    public void APressInTableDrawMode_ShowsItsBoxAtOnce()
    {
        using var h = new Shown(new RichEditor { Document = Text(3) });
        h.Editor.BeginTableDraw(2, 2);
        var before = h.Frame();
        h.Window.MouseDown(new Point(200, 200), MouseButton.Left);
        var pressed = h.Frame();
        Assert.NotNull(Changed(before, pressed));
        h.Editor.InvalidateVisual();
        Assert.Null(Changed(pressed, h.Frame())); // the whole of it
        h.Window.MouseUp(new Point(200, 200), MouseButton.Left);
    }

    private static string KeyOrPointer(Shown h, Random rng, ref bool down, ref Point at)
    {
        var (ed, w) = (h.Editor, h.Window);
        void Press(Key k, RawInputModifiers m = 0) { w.KeyPress(k, m, PhysicalKey.None, ""); w.KeyRelease(k, m, PhysicalKey.None, ""); }
        switch (rng.Next(down ? 5 : 12))
        {
            case 0: case 1: case 2:
                at = rng.Next(3) == 0 ? new Point(rng.Next(W), rng.Next(H)) : at + new Point(rng.Next(-30, 30), rng.Next(-20, 20));
                w.MouseMove(at, down ? RawInputModifiers.LeftMouseButton : 0);
                return down ? "drag" : "hover";
            case 3: case 4: case 5: case 6:
                if (down) { w.MouseUp(at, MouseButton.Left); down = false; return "release"; }
                var grips = ed._imageHandles.Select(x => x.rect).Concat(ed._columnBoundaries.Select(x => x.rect)).Concat(ed._rowBoundaries.Select(x => x.rect)).ToList();
                at = grips.Count > 0 && rng.Next(2) == 0 ? ed.TranslatePoint(ed.MapDocToView(grips[rng.Next(grips.Count)].Center), w)!.Value : new Point(rng.Next(W), rng.Next(H / 2));
                w.MouseMove(at);
                w.MouseDown(at, MouseButton.Left);
                down = true;
                return "press";
            case 7: case 8: w.KeyTextInput(rng.Next(3) == 0 ? " " : "a"); return "type";
            case 9: case 10:
                Press(new[] { Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.Escape, Key.F5 }[rng.Next(8)], rng.Next(2) == 0 ? RawInputModifiers.Shift : 0);
                return "move key";
            default: Press(new[] { Key.Enter, Key.Back, Key.Delete, Key.Tab }[rng.Next(4)]); return "edit key";
        }
    }
}
