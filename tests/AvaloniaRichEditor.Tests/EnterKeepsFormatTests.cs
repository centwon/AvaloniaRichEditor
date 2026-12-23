using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Enter at the end of formatted text went on in plain 10 pt text: the new paragraph's empty run was made from
/// nothing. It carries the format the text typed at the caret would have had, as Word and HWP do.</summary>
public class EnterKeepsFormatTests
{
    private static void Enter(RichEditor ed)
        => ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });

    private static void At(RichEditor ed, Paragraph p, int offset) => ed.PlaceCaretAt(p, offset);

    private static Run Styled(string text) => new() { Text = text, FontSize = 28, FontWeight = FontWeight.Bold, FontStyle = FontStyle.Italic, FontFamily = "Arial", Foreground = Brushes.Red, Background = Brushes.Yellow };

    private static void IsStyled(Run r)
        => Assert.Equal((28d, FontWeight.Bold, FontStyle.Italic, "Arial", (IBrush?)Brushes.Red, (IBrush?)Brushes.Yellow), (r.FontSize, r.FontWeight, r.FontStyle, r.FontFamily, r.Foreground, r.Background));

    private static (RichEditor, Paragraph) Editor(Run run)
    {
        var p = new Paragraph { Inlines = { run } };
        return (new RichEditor { Document = new FlowDocument { Blocks = { p } } }, p);
    }

    private static List<Paragraph> Paras(RichEditor ed) => ed.Document!.Blocks.OfType<Paragraph>().ToList();
    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    [AvaloniaFact]
    public void Enter_AtTheEnd_GoesOnInTheSameFormat()
    {
        var (ed, p) = Editor(Styled("text"));
        At(ed, p, 4);
        Enter(ed);
        Enter(ed);
        ed.InsertText("next");
        var ps = Paras(ed);
        Assert.Equal(new[] { "text", "", "next" }, ps.Select(Text));
        Assert.All(ps.SelectMany(q => q.Inlines.OfType<Run>()), IsStyled);
    }

    // At the start the text moves down, and the blank line it leaves above is of the same format.
    [AvaloniaFact]
    public void Enter_AtTheStart_LeavesABlankLineOfTheSameFormat()
    {
        var (ed, p) = Editor(Styled("text"));
        At(ed, p, 0);
        Enter(ed);
        var ps = Paras(ed);
        Assert.Equal(new[] { "", "text" }, ps.Select(Text));
        Assert.All(ps.SelectMany(q => q.Inlines.OfType<Run>()), IsStyled);
    }

    // Bold turned on with nothing typed yet belongs to what is typed next, on whichever line.
    [AvaloniaFact]
    public void Enter_CarriesAFormatPickedButNotTypedYet()
    {
        var (ed, p) = Editor(new Run { Text = "text " });
        At(ed, p, 5);
        ed.ToggleBold();
        Enter(ed);
        ed.InsertText("next");
        Assert.Equal(FontWeight.Bold, Paras(ed)[1].Inlines.OfType<Run>().Single().FontWeight);
        Assert.Equal(FontWeight.Normal, Paras(ed)[0].Inlines.OfType<Run>().Single().FontWeight);
    }

    // The link ends with its text, and so does its colour (HTML import writes the blue on the run).
    [AvaloniaFact]
    public void Enter_AfterALink_StartsPlainText()
    {
        var (ed, p) = Editor(new Run { Text = "link", FontSize = 28, NavigateUri = "https://example.com/", Foreground = Brushes.Blue });
        At(ed, p, 4);
        Enter(ed);
        ed.InsertText("next");
        var r = Paras(ed)[1].Inlines.OfType<Run>().Single();
        Assert.Equal(("next", 28d, null, null), (r.Text, r.FontSize, r.NavigateUri, (object?)r.Foreground));
    }

    // A heading's next line is body text (core rule), whatever the heading looks like.
    [AvaloniaFact]
    public void Enter_AtTheEndOfAHeading_StillStartsBodyText()
    {
        var (ed, p) = Editor(Styled("head"));
        p.HeadingLevel = 1;
        At(ed, p, 4);
        Enter(ed);
        ed.InsertText("body");
        var q = Paras(ed)[1];
        var r = q.Inlines.OfType<Run>().Single();
        Assert.Equal((0, "body", 10d, FontWeight.Normal), (q.HeadingLevel, r.Text, r.FontSize, r.FontWeight));
        Assert.Null(r.Foreground);
    }

    [AvaloniaFact]
    public void Undo_TakesTheNewLineBack()
    {
        var (ed, p) = Editor(Styled("text"));
        At(ed, p, 4);
        Enter(ed);
        ed.Undo();
        Assert.Equal("text", Text(Assert.Single(Paras(ed))));
    }
}
