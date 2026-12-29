using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// A paper, an orientation or a margin picked in the toolbar is an undo step of its own. It was none: Ctrl+Z after a pick took
// back the typing before it, and the paper along with it.
public class PagePickUndoTests
{
    private static (InteractionHost host, RichEditor ed, RichEditorToolbar tb) Shown(RichEditorPageSize paper = RichEditorPageSize.A4)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = paper, Document = new FlowDocument { Blocks = { new Paragraph() } } };
        var (host, tb) = InteractionHost.CreateWithToolbar(ed);
        tb.ToolbarLevel = ToolbarLevel.Maximum;
        host.Pump();
        return (host, ed, tb);
    }

    private static string Text(RichEditor ed)
        => string.Concat(((Paragraph)ed.Document!.Blocks[0]).Inlines.OfType<Run>().Select(r => r.Text));

    private static void Pick(InteractionHost host, RichEditorToolbar tb, string what)
    {
        switch (what)
        {
            case "paper": tb._paperCombo!.SelectedItem = tb._paperCombo.Items.OfType<ComboBoxItem>().First(i => i.Tag is RichEditorPageSize.A5); break;
            case "orientation": tb._orientCombo!.SelectedIndex = 1; break;
            default: tb._marginItems[4].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); break;
        }
        host.Pump();
    }

    private static object Page(RichEditor ed, RichEditorToolbar tb)
    {
        var setup = ed.Document!.PageSetup;
        var shown = (ed.PageSize, ed.PageOrientation, ed.PageMargin, ed.ShowPageBoundaries);
        Assert.Equal(shown, (setup?.PageSize ?? default, setup?.Orientation ?? default, setup?.Margin ?? PageSetup.DefaultMargin, setup?.ShowPageBoundaries ?? ed.ShowPageBoundaries));
        Assert.Equal(ed.PageSize, ((ComboBoxItem)tb._paperCombo!.SelectedItem!).Tag); // the toolbar follows
        Assert.Equal(ed.PageOrientation, ((ComboBoxItem)tb._orientCombo!.SelectedItem!).Tag);
        return (shown, tb._marginLabel!.Text);
    }

    [AvaloniaTheory]
    [InlineData("paper")]
    [InlineData("orientation")]
    [InlineData("margin")]
    public void APagePick_IsUndoneByItself(string what)
    {
        var (host, ed, tb) = Shown();
        using var _ = host;
        host.Type("abc");
        var before = Page(ed, tb);
        Pick(host, tb, what);
        var after = Page(ed, tb);
        Assert.NotEqual(before, after); // precondition
        host.Type("d");

        ed.Undo();
        host.Pump();
        Assert.Equal(("abc", after), (Text(ed), Page(ed, tb))); // what was typed after the pick is a step of its own
        ed.Undo();
        host.Pump();
        Assert.Equal(("abc", before), (Text(ed), Page(ed, tb)));
        ed.Redo();
        host.Pump();
        Assert.Equal(("abc", after), (Text(ed), Page(ed, tb)));
        ed.Undo();
        ed.Undo();
        host.Pump();
        Assert.Equal(("", before), (Text(ed), Page(ed, tb)));
        Assert.False(ed.CanUndo);
    }

    // With no setup in the document at all, as in a plain one under a plain host: back to none.
    [AvaloniaFact]
    public void UndoingTheFirstPaper_LeavesTheDocumentAsItWas()
    {
        var (host, ed, tb) = Shown(RichEditorPageSize.Continuous);
        using var _ = host;
        string json = ed.ToJson();
        Pick(host, tb, "paper");
        Assert.True(tb._undoBtn!.IsEnabled);
        ed.Undo();
        host.Pump();
        Assert.Equal(json, ed.ToJson());
        Assert.Equal(RichEditorPageSize.Continuous, ed.PageSize);
    }

    [AvaloniaFact]
    public void APickThatChangesNothing_AndAViewersPick_AreNoStep()
    {
        var (host, ed, tb) = Shown();
        using var _ = host;
        ed.MarkSaved();
        tb._marginItems[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // the margin it has
        Assert.False(ed.CanUndo);

        ed.IsReadOnly = true;
        host.Pump();
        Pick(host, tb, "paper");
        Assert.Equal(RichEditorPageSize.A5, ed.PageSize);
        Assert.False(ed.CanUndo);
        Assert.False(ed.IsModified);
    }
}
