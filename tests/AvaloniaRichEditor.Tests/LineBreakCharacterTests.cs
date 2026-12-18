using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The model's line break is '\n'. Text coming in was cleaned of CR and CRLF only, but the layout breaks a line at
// every Unicode line-break character: Word's manual line break arrives in plain text as U+000B, its page break as
// U+000C, and web text carries U+2028/U+2029. Left in the run they looked like line breaks and were not — the HTML
// writer put them out as a space (the break was gone after a save), and a click at the end of a line broken by
// U+2028 put the caret on the next line (measured on real Skia, 2026-12-18).
public class LineBreakCharacterTests
{
    public static TheoryData<string> Breaks => new() { "\v", "\f", "\u0085", "\u2028", "\u2029", "\r", "\r\n" };

    private static RichEditor Editor(string text = "")
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = text } } });
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        return ed;
    }

    private static string[] Lines(RichEditor ed)
        => ed.Document!.Blocks.OfType<Paragraph>().Select(p => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text))).ToArray();

    [AvaloniaTheory]
    [MemberData(nameof(Breaks))]
    public void InsertedText_KeepsItAsTheModelsLineBreak(string br)
    {
        var ed = Editor();

        ed.InsertText("ab" + br + "cd");

        Assert.Equal(new[] { "ab\ncd" }, Lines(ed));
        // …so the break is still there after a save as HTML
        var back = HtmlDocumentFormatter.ParseHtml(ed.ToHtml());
        Assert.Equal("ab\ncd", string.Concat(back.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().Select(r => r.Text)));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Breaks))]
    public void PastedPlainText_BecomesOneParagraphPerLine(string br)
    {
        var ed = Editor();

        ed.InsertPlainText("ab" + br + "cd");

        Assert.Equal(new[] { "ab", "cd" }, Lines(ed));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Breaks))]
    public void AReplacement_KeepsItAsTheModelsLineBreak(string br)
    {
        var ed = Editor("x and x");

        Assert.Equal(2, ed.ReplaceAll("x", "a" + br + "b", true));
        Assert.Equal(new[] { "a\nb and a\nb" }, Lines(ed));

        var one = Editor("x");
        Assert.True(one.FindNext("x", true));
        one.ReplaceNext("x", "a" + br + "b", true);
        Assert.Equal(new[] { "a\nb" }, Lines(one));
    }
}
