using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// A host that opens a document by assigning Document (a binding does exactly that) left the caret and the
// selection in the document it replaced: the next keys were typed into that one — nothing appeared, and nothing
// was saved — and Ctrl+C copied text of the document no longer shown. Load* and Clear() placed the caret; the
// property did not.
public class DocumentSwapCaretTests
{
    private static string Text(FlowDocument d)
        => string.Concat(d.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<Run>()).Select(r => r.Text));

    private static (InteractionHost host, RichEditor ed, FlowDocument old, Paragraph oldPara) EditorWithCaretInText()
    {
        var old = new FlowDocument();
        var p = new Paragraph { Inlines = { new Run { Text = "hello" } } };
        old.Blocks.Add(p);
        var ed = new RichEditor { Document = old, PageSize = RichEditorPageSize.Continuous };
        var host = InteractionHost.Create(ed);
        host.Render();
        ed.PlaceCaretAt(p, 2);
        return (host, ed, old, p);
    }

    [AvaloniaFact]
    public void TypingAfterAssigningADocument_GoesIntoThatDocument()
    {
        var (host, ed, old, _) = EditorWithCaretInText();
        using var _h = host;

        var next = new FlowDocument();
        next.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "new" } } });
        ed.Document = next;
        host.Type("X");

        Assert.Equal("hello", Text(old));   // the replaced document is not written to
        Assert.Equal("Xnew", Text(next));   // the caret starts the new one, as after LoadJson
    }

    [AvaloniaFact]
    public void ASelectionDoesNotOutliveItsDocument()
    {
        var (host, ed, old, p) = EditorWithCaretInText();
        using var _h = host;
        ed._selectionStart = new TextPointer(p, 0);
        ed._selectionEnd = new TextPointer(p, 5);

        ed.Document = new FlowDocument();

        Assert.Equal("", host.SelectedText); // Ctrl+C took "hello" out of the document no longer shown
        host.Key(Key.Delete);
        Assert.Equal("hello", Text(old));
    }

    [AvaloniaFact]
    public void AssigningNoDocument_LeavesNoCaretInTheOldOne()
    {
        var (host, ed, old, _) = EditorWithCaretInText();
        using var _h = host;

        ed.Document = null;
        host.Type("X");

        Assert.Null(ed._caretPosition.Paragraph);
        Assert.Equal("hello", Text(old));
    }
}
