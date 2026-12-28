using System.Linq;
using Avalonia.Controls;
using AvaloniaRichEditor.Documents;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// RichEditorView (roadmap N3.6 layer ③): the bundled drop-in must come pre-wired — toolbar
// targeting the editor, the editor inside the view-owned scroller, and ReadOnly flowing through.
public class RichEditorViewTests
{
    [AvaloniaFact]
    public void Toolbar_IsWiredToEditor()
    {
        var view = new RichEditorView();
        Assert.Same(view.Editor, view.Toolbar.Target);
        Assert.True(view.Toolbar.IsVisible);
    }

    [AvaloniaFact]
    public void Editor_LivesInsideTheViewOwnedScroller()
    {
        var view = new RichEditorView();
        var dock = Assert.IsType<DockPanel>(view.Content);
        var scroller = Assert.Single(dock.Children.OfType<ScrollViewer>());
        // The editor sits inside a zoom host (LayoutTransformControl) inside the scroller.
        var zoomHost = Assert.IsAssignableFrom<LayoutTransformControl>(scroller.Content);
        Assert.Same(view.Editor, zoomHost.Child);
    }

    [AvaloniaFact]
    public void ZoomFactor_DefaultsToOne_AndClamps()
    {
        var view = new RichEditorView();
        Assert.Equal(1.0, view.ZoomFactor);

        view.ZoomFactor = 2.0;
        Assert.Equal(2.0, view.ZoomFactor);

        view.ZoomFactor = 100;          // above the 5.0 ceiling
        Assert.Equal(5.0, view.ZoomFactor);

        view.ZoomFactor = -1;           // below the 0.2 floor
        Assert.Equal(0.2, view.ZoomFactor);

        view.ZoomFactor = double.NaN;   // non-finite falls back to 1.0
        Assert.Equal(1.0, view.ZoomFactor);
    }

    [AvaloniaFact]
    public void Zoomed_LaysOutWithoutThrowing()
    {
        var view = new RichEditorView();
        view.Editor.LoadHtml("<p>hello world</p>");
        foreach (var z in new[] { 1.0, 1.5, 2.0, 0.5 })
        {
            view.ZoomFactor = z;
            view.Measure(new Avalonia.Size(800, 600));
            view.Arrange(new Avalonia.Rect(0, 0, 800, 600));
        }
    }

    // Regression: laying the bundle out across a wide-to-tiny range of widths (which wraps the
    // toolbar and reflows the editor) must not throw.
    [AvaloniaFact]
    public void ShrinkingWidths_DoNotThrow()
    {
        var view = new RichEditorView();
        view.Editor.LoadHtml("<p>The quick brown fox jumps over the lazy dog, several times in a row.</p>");
        foreach (var w in new double[] { 1000, 800, 600, 400, 300, 200, 150, 120, 90, 60, 40, 20, 10, 200, 1000 })
        {
            view.Measure(new Avalonia.Size(w, 400));
            view.Arrange(new Avalonia.Rect(0, 0, w, 400));
        }
    }

    [AvaloniaFact]
    public void ReadOnlyEditor_ShowsViewToolbar()
    {
        // A read-only editor now shows the view toolbar (page/zoom + Export/Print) rather than hiding the
        // strip entirely (ToolbarLevel change ported from WinUIRichEditor).
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        view.Editor.IsReadOnly = true;
        Assert.True(view.Toolbar.IsVisible);
        view.Editor.IsReadOnly = false;
        Assert.True(view.Toolbar.IsVisible);
    }

    [AvaloniaFact]
    public void Editor_AcceptsContentThroughTheBundle()
    {
        var view = new RichEditorView();
        view.Editor.LoadHtml("<p>hello</p>");
        Assert.NotNull(view.Editor.Document);
        Assert.Contains("hello", view.Editor.ToHtml());
    }

    // The editor was made as tall as the viewport, its 12 + 12 px margin on top: a document shorter than the window
    // still scrolled by 24 px, and opening one after scrolling down left it there, the first line cut off at the top
    // (seen 2026-12-18).
    [AvaloniaFact]
    public void ShortDocument_DoesNotScroll_EvenAfterTheLongOneWasScrolledDown()
    {
        var view = new RichEditorView();
        view.Editor.ViewMode = RichEditorViewMode.Continuous;
        var longDoc = new FlowDocument();
        for (int i = 0; i < 120; i++)
            longDoc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = $"line {i}" } } });
        view.Editor.Document = longDoc;
        using var host = InteractionHost.CreateWithView(view, 1000, 500);
        host.Render();
        view._scroller.Offset = new Avalonia.Vector(0, 100_000);
        host.Render();
        Assert.True(view._scroller.Offset.Y > 500, $"setup: scrolled down, got {view._scroller.Offset.Y}");

        view.Editor.Document = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = "short" } } } } };
        host.Render();
        host.Pump();

        var sv = view._scroller;
        Assert.True(sv.Extent.Height <= sv.Viewport.Height, $"extent {sv.Extent.Height} > viewport {sv.Viewport.Height}");
        Assert.Equal(0, sv.Offset.Y);
    }
}
