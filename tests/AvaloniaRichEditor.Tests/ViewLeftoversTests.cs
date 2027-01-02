using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// What the audit of 2026-12-23 had put off around the editor: a failed import
// that said nothing, the find bar and the table picker without a mouse, the place being read across a zoom, and the
// toolbar boxes that showed nothing or could hardly be hit.
public class ViewLeftoversTests
{
    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };

    private static FlowDocument Lines(int n, int words = 40)
    {
        var doc = new FlowDocument();
        for (int i = 0; i < n; i++) doc.Blocks.Add(P($"[{i}] " + string.Join(' ', Enumerable.Range(0, words).Select(w => $"w{w}"))));
        return doc;
    }

    // ---- a failed import ----------------------------------------------------------------------------------

    private static async Task<(RichEditorToolbar tb, string text)> Import(InteractionHost host, RichEditorToolbar tb, byte[] file)
    {
        var ms = new MemoryStream();
        ms.Write(file);
        await tb.ImportAsync(() => tb.ImportStreamAsync(ms));
        host.Pump();
        return (tb, string.Concat(host.Editor.Document!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Run>().Select(r => r.Text)));
    }

    [AvaloniaTheory]
    [InlineData("{\"Blocks\":[")]   // JSON cut short
    [InlineData("PK\u0003\u0004nothing")] // a ZIP that is none
    [InlineData("{\\rtf1\\ansi cut sho")]
    [InlineData("plain words")]
    [InlineData("")]
    public async Task AFailedImport_SaysSo_AndLeavesTheDocument(string file)
    {
        var (host, tb) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Lines(1) });
        using var _ = host;
        tb.ToolbarLevel = ToolbarLevel.Maximum;
        host.Pump();
        string before = host.Editor.ToJson();

        await Import(host, tb, Encoding.UTF8.GetBytes(file));

        Assert.True(tb._failed is { IsOpen: true }, "nothing on screen");
        Assert.Equal(RichEditorLocalization.GetString("ImportFailed"), ((TextBlock)tb._failed!.Content!).Text);
        Assert.Equal(before, host.Editor.ToJson());

        tb._failed.Hide();
        host.Pump();
        Assert.True(host.EditorHasFocus);
    }

    // Control: nothing to say about a file that opened.
    [AvaloniaFact]
    public async Task AnImportThatWorks_SaysNothing()
    {
        var (host, tb) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Lines(1) });
        using var _ = host;
        var (_, text) = await Import(host, tb, Encoding.UTF8.GetBytes("<p>new</p>"));
        Assert.Equal("new", text);
        Assert.Null(tb._failed);
    }

    // The diagnostics hear of it as before.
    [AvaloniaFact]
    public async Task AFailedImport_IsStillReported()
    {
        var (host, tb) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Lines(1) });
        using var _ = host;
        int faults = 0;
        void OnFault(object? s, RichEditorFaultEventArgs e) => faults++;
        RichEditorDiagnostics.Reset();
        RichEditorDiagnostics.Fault += OnFault;
        try { await Import(host, tb, Encoding.UTF8.GetBytes("plain words")); }
        finally { RichEditorDiagnostics.Fault -= OnFault; }
        Assert.Equal(1, faults);
    }

    // ---- the find bar with the keyboard ------------------------------------------------------------------

    private static (InteractionHost host, RichEditorView view) FindBar(double width = 1200)
    {
        var view = new RichEditorView { Document = new FlowDocument { Blocks = { P("one two one two one") } } };
        var host = InteractionHost.CreateWithView(view, width);
        view.ShowFindBar(withReplace: true);
        host.Pump();
        view.FindBar._findBox!.Text = "one";
        view.FindBar._replaceBox!.Text = "1";
        host.Pump();
        return (host, view);
    }

    [AvaloniaFact]
    public void TheFindBar_IsWalkedWithTab_AndReplacesAll()
    {
        var (host, view) = FindBar();
        using var _ = host;
        Assert.Same(view.FindBar._findBox, host.FocusedElement);

        host.Key(Key.Tab);
        Assert.Same(view.FindBar._replaceBox, host.FocusedElement); // from one box to the other, as before
        host.Key(Key.Tab);
        Assert.Same(view.FindBar._replaceBtn, host.FocusedElement);
        host.Key(Key.Tab);
        Assert.Same(view.FindBar._replaceAllBtn, host.FocusedElement);
        host.Key(Key.Enter);

        Assert.Equal("1 two 1 two 1", ((Run)((Paragraph)view.Document!.Blocks[0]).Inlines[0]).Text);
        foreach (var next in new Control[] { view.FindBar._prevBtn!, view.FindBar._nextBtn!, view.FindBar._matchCase!, view.FindBar._closeBtn! })
        {
            host.Key(Key.Tab);
            Assert.Same(next, host.FocusedElement);
        }
        host.Key(Key.Enter);
        Assert.False(view.FindBar._findBarHost.IsVisible);
        Assert.True(host.EditorHasFocus);
    }

    // Esc and F3 work from the buttons as from the boxes. (Raised on the control, not pressed.)
    [AvaloniaFact]
    public void FromAFindBarButton_F3Searches_AndEscapeCloses()
    {
        var (host, view) = FindBar();
        using var _ = host;
        view.FindBar._matchCase!.Focus(NavigationMethod.Tab);
        host.Key(Key.F3);
        Assert.Equal("one", host.SelectedText);

        view.FindBar._matchCase.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = view.FindBar._matchCase });
        Assert.False(view.FindBar._findBarHost.IsVisible);
    }

    // A click leaves the focus where it was: with it on the button, the next Enter pressed the button again.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AClickInTheFindBar_LeavesTheFocusInItsBox(bool replaceBox)
    {
        var (host, view) = FindBar();
        using var _ = host;
        var box = replaceBox ? view.FindBar._replaceBox! : view.FindBar._findBox!;
        box.Focus();
        host.ClickControl(view.FindBar._nextBtn!);
        Assert.Same(box, host.FocusedElement);
        Assert.Equal("one", host.SelectedText);
        host.ClickControl(view.FindBar._matchCase!);
        Assert.Same(box, host.FocusedElement);
        Assert.True(view.FindBar._matchCase!.IsChecked);
        host.ClickControl(view.FindBar._replaceAllBtn!);
        Assert.Same(box, host.FocusedElement);
        Assert.StartsWith("1 two", ((Run)((Paragraph)view.Document!.Blocks[0]).Inlines[0]).Text);
    }

    // With the bar closed by a setting, the focus of a box outside it stays.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASettingThatClosesTheFindBar_TakesNoFocusFromElsewhere(bool builtIn)
    {
        var (host, view) = FindBar();
        using var _ = host;
        view.FindBar._findBox!.Focus();
        var elsewhere = view.Toolbar._spacingBox!;
        elsewhere.Focus();
        host.Pump();
        if (builtIn) view.ShowBuiltInFindBar = false; else view.Editor.AllowFindReplace = false;
        host.Pump();
        Assert.False(view.FindBar._findBarHost.IsVisible);
        Assert.Same(elsewhere, host.FocusedElement);
    }

    [AvaloniaTheory]
    [InlineData(300)]
    [InlineData(400)]
    [InlineData(1200)]
    public void TheFindBar_FitsItsWindow(double width)
    {
        var (host, view) = FindBar(width);
        using var _ = host;
        foreach (var c in new Control[] { view.FindBar._findBox!, view.FindBar._closeBtn!, view.FindBar._replaceAllBtn! })
        {
            double right = c.TranslatePoint(new Point(c.Bounds.Width, 0), view)!.Value.X;
            Assert.True(right <= width && c.Bounds.Width > 20, $"{c} ends at {right:0} of {width}, {c.Bounds.Width:0} wide");
        }
        if (width == 1200) Assert.InRange(view.FindBar._findBox!.Bounds.Width, 198, 202); // as wide as it was
    }

    // ---- the table picker --------------------------------------------------------------------------------

    private static (InteractionHost host, StackPanel picker) TablePicker(RichEditor ed)
    {
        var (host, tb) = InteractionHost.CreateWithToolbar(ed);
        var button = tb.GetLogicalDescendants().OfType<Button>().Single(b => (ToolTip.GetTip(b) as string) == RichEditorLocalization.GetString("InsertTable"));
        host.ClickControl(button);
        return (host, (StackPanel)((Flyout)button.Flyout!).Content!);
    }

    [AvaloniaTheory]
    [InlineData(Key.Enter)]
    [InlineData(Key.Space)]
    public void ATableSizePickedWithTheKeyboard_GoesInAtTheCaret(Key pick)
    {
        var ed = new RichEditor { Document = Lines(3, words: 1) };
        var (host, _) = TablePicker(ed);
        using var h = host;
        host.Key(Key.Right);
        host.Key(Key.Right);
        host.Key(Key.Down);
        host.Key(pick);

        var table = Assert.Single(ed.Document!.Blocks.OfType<TableBlock>());
        Assert.Equal((2, 3), (table.Rows, table.Columns));
        Assert.Null(ed._pendingTableDraw);
        Assert.True(host.EditorHasFocus);
        ed.Undo();
        Assert.Empty(ed.Document!.Blocks.OfType<TableBlock>());
    }

    // Control: picked with the pointer it is drawn, as before.
    [AvaloniaFact]
    public void ATableSizePickedWithThePointer_WaitsForTheDrag()
    {
        var ed = new RichEditor { Document = Lines(3, words: 1) };
        var (host, picker) = TablePicker(ed);
        using var h = host;
        var cell = (Control)((Avalonia.Controls.Primitives.UniformGrid)picker.Children[0]).Children[11];
        cell.RaiseEvent(new PointerPressedEventArgs(cell, new Pointer(1, PointerType.Mouse, true), cell, default, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        Assert.Equal((2, 2), ed._pendingTableDraw);
        Assert.Empty(ed.Document!.Blocks.OfType<TableBlock>());
    }

    // Typing on is not drawing: the next click, whenever it came, put the table where it landed.
    [AvaloniaTheory]
    [InlineData("type")]
    [InlineData("enter")]
    [InlineData("backspace")]
    [InlineData("bold")]
    public void AnEdit_EndsAPendingTable(string edit)
    {
        var ed = new RichEditor { Document = Lines(3, words: 1) };
        using var host = InteractionHost.Create(ed);
        host.Render();
        host.Click(new Point(60, 8));
        ed.BeginTableDraw(2, 2);
        switch (edit)
        {
            case "type": host.Type("a"); break;
            case "enter": host.Key(Key.Enter); break;
            case "backspace": host.Key(Key.Back); break;
            default: ed.SelectAll(); ed.ToggleBold(); break;
        }
        Assert.Null(ed._pendingTableDraw);
        host.Click(new Point(60, 8));
        Assert.Empty(ed.Document!.Blocks.OfType<TableBlock>());
    }

    // Control: moving about to find the place is not an edit.
    [AvaloniaFact]
    public void LookingForThePlace_KeepsAPendingTable()
    {
        var ed = new RichEditor { Document = Lines(3, words: 1) };
        using var host = InteractionHost.Create(ed);
        ed.BeginTableDraw(2, 2);
        host.Key(Key.PageDown);
        host.Key(Key.Down);
        Assert.NotNull(ed._pendingTableDraw);
        host.Click(new Point(60, 8));
        Assert.Single(ed.Document!.Blocks.OfType<TableBlock>());
    }

    // ---- the place being read ----------------------------------------------------------------------------

    private static int TopParagraph(RichEditorView view)
    {
        double y = (view._scroller.Offset.Y - view.Editor.Margin.Top) / view.ZoomFactor + 1;
        var at = view.Editor.GetPositionFromPoint(view.Editor.MapViewToDoc(new Point(200, y)));
        return view.Document!.Blocks.IndexOf(at.Paragraph!);
    }

    private static (InteractionHost host, RichEditorView view) Reading(RichEditorViewMode mode, int at)
    {
        var view = new RichEditorView { Document = Lines(300) };
        view.Editor.ViewMode = mode;
        if (mode == RichEditorViewMode.Page) view.Editor.PageSize = RichEditorPageSize.A4;
        var host = InteractionHost.CreateWithView(view, 1000, 600);
        var ed = view.Editor;
        ed._caretPosition = ed._selectionStart = ed._selectionEnd = new TextPointer((Paragraph)view.Document!.Blocks[at], 0);
        host.Render();
        host.Pump();
        return (host, view);
    }

    private static void ScrollTo(InteractionHost host, RichEditorView view, int paragraph)
    {
        double low = 0, high = view._scroller.Extent.Height;
        while (high - low > 1)
        {
            double middle = (low + high) / 2;
            view._scroller.Offset = view._scroller.Offset.WithY(middle);
            host.Pump();
            if (TopParagraph(view) < paragraph) low = middle; else high = middle;
        }
        view._scroller.Offset = view._scroller.Offset.WithY(high + 4); // clear of the paragraph above
        host.Pump();
        Assert.Equal(paragraph, TopParagraph(view)); // precondition
    }

    [AvaloniaTheory]
    [InlineData(RichEditorViewMode.Page, 2.0)]
    [InlineData(RichEditorViewMode.Page, 0.6)]
    [InlineData(RichEditorViewMode.Continuous, 2.0)]
    [InlineData(RichEditorViewMode.Continuous, 0.6)]
    public void Zooming_KeepsThePlaceBeingRead(RichEditorViewMode mode, double zoom)
    {
        var (host, view) = Reading(mode, at: 0);
        using var _ = host;
        ScrollTo(host, view, 200);
        view.ZoomFactor = zoom;
        host.Pump();
        Assert.Equal(200, TopParagraph(view));
        view.ZoomFactor = 1;
        host.Pump();
        Assert.Equal(200, TopParagraph(view));
    }

    [AvaloniaTheory]
    [InlineData(RichEditorViewMode.Page)]
    [InlineData(RichEditorViewMode.Continuous)]
    public void AnotherWindowWidth_KeepsThePlaceBeingRead(RichEditorViewMode mode)
    {
        var (host, view) = Reading(mode, at: 0);
        using var _ = host;
        ScrollTo(host, view, 200);
        foreach (double width in new[] { 600.0, 450, 1400 })
        {
            host.Window.Width = width;
            host.Pump();
            Assert.Equal(width, view.Bounds.Width);
            Assert.Equal(200, TopParagraph(view));
        }
    }

    // The caret's line, when it is on screen, is what is being read: it stays where it was.
    [AvaloniaTheory]
    [InlineData(RichEditorViewMode.Page)]
    [InlineData(RichEditorViewMode.Continuous)]
    public void Zooming_KeepsTheCaretsLineInPlace(RichEditorViewMode mode)
    {
        var (host, view) = Reading(mode, at: 200);
        using var _ = host;
        ScrollTo(host, view, 198);
        double CaretOnScreen()
        {
            host.Render();
            double y = view.Editor.ReadingPlaceIn(double.MinValue, double.MaxValue, inText: !view.Editor.IsPaged).Y; // the caret's: it is somewhere in there
            Assert.Same(view.Document!.Blocks[200], view.Editor.GetPositionFromPoint(view.Editor.MapViewToDoc(new Point(200, y + 2))).Paragraph);
            return view.Editor.TranslatePoint(new Point(0, y), view._scroller)!.Value.Y;
        }
        double before = CaretOnScreen();
        Assert.InRange(before, 0, view._scroller.Viewport.Height); // precondition
        view.ZoomFactor = view.ZoomFactor * 1.7;
        host.Pump();
        double after = CaretOnScreen();
        Assert.True(Math.Abs(after - before) < 3, $"{before} -> {after}");
    }

    // Control: at the top there is nothing above to lose, and a file that is opened starts at its top.
    [AvaloniaFact]
    public void ZoomingAtTheTop_StaysThere_AndAnOpenedFileStartsAtItsTop()
    {
        var (host, view) = Reading(RichEditorViewMode.Page, at: 0);
        using var _ = host;
        view._scroller.Offset = default;
        host.Pump();
        view.ZoomFactor = 2;
        host.Pump();
        Assert.True(view._scroller.Offset.Y < 60, $"{view._scroller.Offset.Y}");

        ScrollTo(host, view, 100);
        view.ZoomFactor = 1;
        view.Document = Lines(300);
        host.Pump();
        Assert.Equal(0, view._scroller.Offset.Y);
    }

    // Opened while a zoom is still being laid out, as from a host's SizeChanged: the place kept is not one in this document.
    [AvaloniaFact]
    public void AFileOpenedDuringAZoom_StartsAtItsTop()
    {
        var (host, view) = Reading(RichEditorViewMode.Page, at: 100);
        using var _ = host;
        bool opened = false;
        ((Control)view._scroller.Content!).SizeChanged += (_, _) =>
        {
            if (opened) return;
            opened = true;
            view.Document = Lines(300);
        };
        view.ZoomFactor = 2;
        host.Pump();
        Assert.True(opened);
        Assert.Equal(0, view._scroller.Offset.Y);
    }

    // On another paper, which fit-to-width zooms to: with the caret of the document before still taken for this one's.
    [AvaloniaFact]
    public void AFileOnAnotherPaper_StartsAtItsTop()
    {
        var (host, view) = Reading(RichEditorViewMode.Page, at: 2);
        using var _ = host;
        double zoom = view.ZoomFactor;
        var next = Lines(300);
        next.PageSetup = new PageSetup { PageSize = RichEditorPageSize.A5 };
        view.Document = next;
        host.Pump();
        Assert.True(view.ZoomFactor > zoom);
        Assert.Equal(0, view._scroller.Offset.Y);
    }

    // ---- toolbar boxes -----------------------------------------------------------------------------------

    [AvaloniaFact]
    public void AZoomTheListDoesNotHave_IsShown()
    {
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        view.ZoomFactor = 1.1;
        Assert.Null(view.Toolbar._zoomCombo!.SelectedItem);
        Assert.Equal("110%", view.Toolbar._zoomCombo.PlaceholderText);
        view.ZoomFactor = 1.5;
        Assert.Equal("150%", ((ComboBoxItem)view.Toolbar._zoomCombo.SelectedItem!).Content);
    }

    [AvaloniaFact]
    public void AFontSizeTheListDoesNotHave_IsShown()
    {
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = "abc", FontSize = 13.5 } } } } } };
        var (host, tb) = InteractionHost.CreateWithToolbar(ed);
        using var _ = host;
        ed.SelectAll();
        Assert.Null(tb._sizeCombo!.SelectedItem);
        Assert.Equal("13.5", tb._sizeCombo.PlaceholderText);
    }

    // ▾ of the line-spacing, list and margin boxes: it was as tall as its glyph, 5 px.
    [AvaloniaFact]
    public void TheDropDownArrows_AreAsTallAsTheirBoxes()
    {
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        var arrows = view.Toolbar.GetLogicalDescendants().OfType<Button>()
            .Where(b => b.Content is Avalonia.Controls.Shapes.Path { Width: 10, Height: 5 }).ToList();
        Assert.Equal(4, arrows.Count);
        foreach (var b in arrows)
        {
            Assert.True(b.Bounds.Height >= 24, $"{b.Bounds.Size}");
            var box = b.GetLogicalAncestors().OfType<Border>().First();
            Assert.Equal(28, box.Bounds.Height); // and the box has not grown
        }
    }
}
