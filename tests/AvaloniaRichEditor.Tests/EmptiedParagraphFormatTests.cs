using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Deleting ALL of a paragraph's text keeps the format it had (Word's paragraph mark): the next character typed
// there takes it. Both delete paths refilled the emptied paragraph with a plain new Run, so a bold 26pt line
// Backspaced (or select-deleted) to empty took plain 10pt text. Same defect as WinUIRichEditor issue #92.
public class EmptiedParagraphFormatTests
{
    private static void Press(RichEditor ed, Key key, KeyModifiers mods = KeyModifiers.None)
        => ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });

    private static void Type(RichEditor ed, string text)
        => ed.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });

    private static (RichEditor ed, Paragraph p) Editor(string text)
    {
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = text, FontSize = 26, FontWeight = FontWeight.Bold });
        var doc = new FlowDocument();
        doc.Blocks.Add(p);
        var ed = new RichEditor { Document = doc };
        ed.FocusDocumentEnd();
        return (ed, p);
    }

    private static void AssertTypedTextIsBold26(Paragraph p, string text)
    {
        Assert.Equal(text, p.Text());
        Assert.All(p.Inlines.OfType<Run>().Where(r => !string.IsNullOrEmpty(r.Text)), r =>
        {
            Assert.Equal(26, r.FontSize);
            Assert.Equal(FontWeight.Bold, r.FontWeight);
        });
    }

    [AvaloniaFact]
    public void BackspacingAFormattedLineToEmpty_ThenTyping_KeepsItsFormat()
    {
        var (ed, p) = Editor("ab");
        Press(ed, Key.Back);
        Press(ed, Key.Back);
        Type(ed, "x");
        AssertTypedTextIsBold26(p, "x");
    }

    [AvaloniaFact]
    public void DeletingForwardToEmpty_ThenTyping_KeepsItsFormat()
    {
        var (ed, p) = Editor("ab");
        Press(ed, Key.Home, KeyModifiers.Control);
        Press(ed, Key.Delete);
        Press(ed, Key.Delete);
        Type(ed, "x");
        AssertTypedTextIsBold26(p, "x");
    }

    [AvaloniaFact]
    public void DeletingASelectionOfTheWholeLine_ThenTyping_KeepsItsFormat()
    {
        var (ed, p) = Editor("abc");
        Press(ed, Key.Home, KeyModifiers.Control | KeyModifiers.Shift); // select the whole line, caret at the end
        Press(ed, Key.Back);
        Type(ed, "x");
        AssertTypedTextIsBold26(ed.Document!.Blocks.OfType<Paragraph>().Single(), "x");
    }

    // The same rule from the model: TextRange.Delete over all of a paragraph's text leaves an empty run in its
    // format, without the link (that went with its text).
    [AvaloniaFact]
    public void DeletingAllOfAParagraphsText_LeavesAnEmptyRunInItsFormat()
    {
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = "bold", FontSize = 26, FontWeight = FontWeight.Bold, NavigateUri = "https://example.com" });
        var doc = new FlowDocument();
        doc.Blocks.Add(p);
        new TextRange(new TextPointer(p, 0), new TextPointer(p, 4)).Delete();
        var r = Assert.IsType<Run>(Assert.Single(p.Inlines));
        Assert.Equal("", r.Text);
        Assert.Equal(26, r.FontSize);
        Assert.Equal(FontWeight.Bold, r.FontWeight);
        Assert.Null(r.NavigateUri);
    }
}
