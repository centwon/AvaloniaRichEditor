using System;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23), the minor ones: what the HTML and RTF readers lost, an undo's DocumentChanged, a host
/// model's line breaks, the margin menu. Each failed before its fix; the ones marked "Control" hold what is around it.</summary>
public class Round37SmallFixTests
{
    static Round37SmallFixTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static string Shape(FlowDocument d) => string.Join("|", d.Blocks.Select(b => b is Paragraph p ? string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)) : b.GetType().Name));
    private static Run HtmlRun(string html) => ((Paragraph)HtmlDocumentFormatter.ParseHtml(html).Blocks[0]).Inlines.OfType<Run>().First(r => r.Text!.Contains('x'));
    private static FlowDocument Rtf(string body, string head = @"\ansi\ansicpg1252\deff0{\fonttbl{\f0 Arial;}}{\colortbl;\red255\green0\blue0;\red0\green0\blue255;}")
        => RtfDocumentFormatter.Parse(@"{\rtf1" + head + body + "}");
    private static Run RtfRun(string body) => ((Paragraph)Rtf(body).Blocks[0]).Inlines.OfType<Run>().First(r => r.Text!.Contains('x'));
    private static Color? Of(IBrush? b) => (b as ISolidColorBrush)?.Color;

    // ---- HTML ---------------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void Important_IsNoPartOfAValue()
    {
        var r = HtmlRun("<p><span style=\"color:#ff0000 !important;font-weight:700!important;background:#00ff00 ! important;font-family:Arial !important;font-size:20pt !important\">x</span></p>");
        Assert.Equal((Colors.Red, FontWeight.Bold, Colors.Lime, "Arial", 20.0), (Of(r.Foreground), r.FontWeight, Of(r.Background), r.FontFamily, r.FontSize));
    }

    [AvaloniaTheory]
    [InlineData("inherit"), InlineData("Initial"), InlineData("unset")]
    public void AFontThatIsTheOneAround_IsNoFontsName(string value)
        => Assert.Equal("Arial", HtmlRun($"<p style=\"font-family:Arial\"><span style=\"font-family:{value}\">x</span></p>").FontFamily);

    // A mail's preheader, a page's closed menu, a chart's labels.
    [AvaloniaFact]
    public void WhatAPageDoesNotShow_IsLeftOut()
    {
        Assert.Equal("ac|TableBlock|z", Shape(HtmlDocumentFormatter.ParseHtml(
            "<div style=\"color:red; display: none\"><p>pre</p></div><p>a<span hidden>b</span>c</p>" +
            "<table><tr style='display:none'><td>gone</td></tr><tr><td>cell</td></tr></table>" +
            "<svg><text>label</text></svg><select><option>one</option></select><p>z</p>")));
        var t = HtmlDocumentFormatter.ParseHtml("<table><tr style='display:none'><td>gone</td></tr><tr><td>cell</td></tr></table>").Blocks.OfType<TableBlock>().Single();
        Assert.Equal((1, "cell"), (t.Rows, t.Cells[0][0].Para.Text()));
        // Control: other values of display, and the word elsewhere.
        Assert.Equal("shown|too", Shape(HtmlDocumentFormatter.ParseHtml("<p style='display:block'>shown</p><p style='font-family:\"display:none\"'>too</p>")));
    }

    [AvaloniaFact]
    public void OlderElements_AreRead()
    {
        var f = HtmlRun("<p><font color=\"red\" size=\"5\" face=\"'Times New Roman', serif\">x</font></p>");
        Assert.Equal((Colors.Red, 18.0, "Times New Roman"), (Of(f.Foreground), f.FontSize, f.FontFamily));
        Assert.Equal(13.5, HtmlRun("<p><font size=\"+1\">x</font></p>").FontSize);
        Assert.Equal(36, HtmlRun("<p><font size=\"99999999\">x</font></p>").FontSize);
        Assert.Equal(12, HtmlRun("<p><font size=\"5\" style=\"font-size:12pt\">x</font></p>").FontSize); // the style wins
        Assert.Equal(Colors.Yellow, Of(HtmlRun("<p><mark>x</mark></p>").Background));
        Assert.True(HtmlRun("<p><ins>x</ins></p>").Decorated(TextDecorationLocation.Underline));
        Assert.Equal(FontStyle.Italic, HtmlRun("<p><span style=\"font-style:oblique\">x</span></p>").FontStyle);
        Assert.Equal(FontStyle.Normal, HtmlRun("<p><i><span style=\"font-style: normal\">x</span></i></p>").FontStyle);
        // With a block in it, for its own text (what the block holds starts anew, as in <b>).
        Assert.Equal(Colors.Red, Of(HtmlRun("<font color=\"red\">x<p>y</p></font>").Foreground));
        // Control: a link is blue whatever the page says, as before.
        Assert.Equal(Colors.Blue, Of(HtmlRun("<p><a href=\"https://a.b\"><font color=\"red\">x</font></a></p>").Foreground));
    }

    [AvaloniaTheory]
    [InlineData("1.0in", 96), InlineData("2.54cm", 96), InlineData("25.4mm", 96), InlineData("3pc", 48), InlineData("30pt", 40), InlineData(".5in", 48)]
    [InlineData("3em", 40), InlineData("40px", 40), InlineData("40", 40), InlineData("50%", 0)]
    public void AnIndent_IsReadInItsUnit(string css, double px)
        => Assert.Equal(px, ((Paragraph)HtmlDocumentFormatter.ParseHtml($"<p style=\"margin-left:{css}\">x</p>").Blocks[0]).Indent, 3);

    [AvaloniaFact]
    public void APicturesWidth_MaySayPx()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8Dwn4GBgYGJAQoAHxcCAk+Uzr4AAAAASUVORK5CYII=";
        var img = HtmlDocumentFormatter.ParseHtml($"<img width=\"200px\" src=\"data:image/png;base64,{png}\">").Blocks.OfType<ImageBlock>().Single();
        Assert.Equal((200.0, 200.0), (img.Width, img.Height));
    }

    // ---- RTF ----------------------------------------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData("ulw"), InlineData("uldb"), InlineData("uld"), InlineData("uldash"), InlineData("ulth"), InlineData("ulwave"), InlineData("ululdbwave")]
    public void EveryUnderline_IsAnUnderline(string word)
    {
        Assert.True(RtfRun($@"\pard a{{\{word} x}}\par").Decorated(TextDecorationLocation.Underline));
        Assert.False(RtfRun($@"\pard\{word} a\{word}0 x\par").Decorated(TextDecorationLocation.Underline));
        Assert.False(RtfRun($@"\pard\{word} a\ulnone x\par").Decorated(TextDecorationLocation.Underline));
    }

    [AvaloniaFact]
    public void ADoubleStrike_IsAStrike()
        => Assert.True(RtfRun(@"\pard\striked1 x\par").Decorated(TextDecorationLocation.Strikethrough));

    [AvaloniaFact]
    public void ShadedText_KeepsItsShade_AndAHighlightGoesOverIt()
    {
        Assert.Equal(Colors.Red, Of(RtfRun(@"\pard{\chshdng0\chcbpat1 x}\par").Background));
        Assert.Equal(Colors.Blue, Of(RtfRun(@"\pard{\highlight2\chcbpat1 x}\par").Background));
        Assert.Null(RtfRun(@"\pard\chcbpat1 a\plain x\par").Background);
        Assert.Null(RtfRun(@"\pard{\chcbpat0 x}\par").Background); // "auto"
    }

    [AvaloniaTheory]
    [InlineData(@"\pard one\page two\par", "one|two")]
    [InlineData(@"\pard one\par\pard\page\par\pard two\par", "one||two")] // Word's own: a paragraph of its own
    [InlineData(@"\pard one\par\page\pard two\par", "one|two")]
    [InlineData(@"\pard one\~two\par", "one\u00A0two")]
    public void APageBreakAndAFixedSpace_KeepWordsApart(string body, string shape) => Assert.Equal(shape, Shape(Rtf(body)));

    // Text that names no font is in the default one: its name was lost and, where only it said so, its Korean.
    [AvaloniaFact]
    public void TheDefaultFont_IsTheTextsFont()
    {
        var d = Rtf(@"\pard \'c7\'d1\'b1\'db\par", @"\ansi\ansicpg1252\deff0{\fonttbl{\f0\fcharset129 Gulim;}}");
        var r = ((Paragraph)d.Blocks[0]).Inlines.OfType<Run>().Single();
        Assert.Equal(("한글", "Gulim"), (r.Text, r.FontFamily));
        // Control: a Western default font does not take the document's own code page away.
        Assert.Equal("한글", Shape(Rtf(@"\pard \'c7\'d1\'b1\'db\par", @"\ansi\ansicpg949\deff0{\fonttbl{\f0\fcharset0 Arial;}}")));
    }

    [AvaloniaTheory]
    [InlineData(@"\ansi\deff0{\fonttbl{\f0\fnil\fcharset77 Helvetica;}}", @"\f0 configuraci\'97n")]
    [InlineData(@"\ansi\deff0{\fonttbl{\f0\fnil\cpg10000 Helvetica;}}", @"\f0 configuraci\'97n")]
    [InlineData(@"\mac{\fonttbl{\f0 Helvetica;}}", @"configuraci\'97n")]
    public void MacText_KeepsItsAccents(string head, string text) => Assert.Equal("configuración", Shape(Rtf(@"\pard " + text + @"\par", head)));

    [AvaloniaFact]
    public void AHeadersTabs_KeepItsPartsApart()
        => Assert.Equal("Left Center Right", Rtf(@"{\header\pard Left\tab Center\line Right\par}\pard body\par").PageSetup!.Header);

    // ---- the editor ---------------------------------------------------------------------------------------------

    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text, FontSize = 10 } } };
    private static FlowDocument Doc(params Block[] blocks) { var d = new FlowDocument(); foreach (var b in blocks) d.Blocks.Add(b); return d; }

    // The handler found the caret in the document undo had just taken away; what it typed there was lost.
    [AvaloniaFact]
    public void DuringAnUndo_DocumentChanged_SeesTheCaretInTheDocument()
    {
        var ed = new RichEditor { Document = Doc(P("hello"), P("second")) };
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[1], 3);
        ed.InsertText("X");
        bool? inside = null; int offset = -1;
        void Look(object? s, EventArgs e) { inside = ReferenceEquals(ed._caretPosition.Paragraph, ed.Document!.Blocks[1]); offset = ed._caretPosition.Offset; }
        ed.DocumentChanged += Look;
        ed.Undo();
        Assert.Equal((true, 3), (inside, offset));
        ed.Redo();
        Assert.Equal((true, 4), (inside, offset));
        ed.DocumentChanged -= Look;
        ed.Undo();
        Assert.Equal("hello|second", Shape(ed.Document!));
        Assert.Same(ed.Document!.Blocks[1], ed._caretPosition.Paragraph);
    }

    // One that opens another document from there: that is a new document, with a caret and a history of its own.
    [AvaloniaFact]
    public void DuringAnUndo_AHandlersDocument_IsANewOne()
    {
        var ed = new RichEditor { Document = Doc(P("hello"), P("second")) };
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[1], 6);
        ed.InsertText("X");
        var other = Doc(P("a"));
        ed.DocumentChanged += (_, _) => { if (!ReferenceEquals(ed.Document, other)) ed.Document = other; };
        ed.Undo();
        Assert.Same(other, ed.Document);
        Assert.Equal((other.Blocks[0], 0), (ed._caretPosition.Paragraph, ed._caretPosition.Offset));
        Assert.False(ed.CanUndo || ed.CanRedo);
    }

    [AvaloniaFact]
    public void AHostsLineBreaks_AreTheModels()
    {
        var ed = new RichEditor { Document = Doc(P("ab\r\ncd")) };
        Assert.Equal("ab\ncd", Shape(ed.Document!));
        ed.Document!.Blocks.Add(P("e\rf"));
        ed.NotifyDocumentChanged();
        Assert.Equal("ab\ncd|e\nf", Shape(ed.Document));
    }

    // Alignment and indent in the same menu go on every selected paragraph; the margins went on the caret's.
    [AvaloniaFact]
    public void TheMenusMargin_GoesOnEverySelectedParagraph()
    {
        var ed = new RichEditor { Document = Doc(P("one"), P("two"), P("three")) };
        void Pick(string side, string px)
        {
            var side_ = ed.MarginMenu((Paragraph)ed.Document!.Blocks[1]).ItemsSource!.OfType<MenuItem>().First(m => m.Header?.ToString() == RichEditorLocalization.GetString(side));
            side_.ItemsSource!.OfType<MenuItem>().First(m => m.Header?.ToString() == px).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        double[] Bottoms() => ed.Document!.Blocks.Select(b => b.MarginBottom).ToArray();
        ((Paragraph)ed.Document!.Blocks[1]).MarginBottom = 20;
        ed._selectionStart = new TextPointer((Paragraph)ed.Document.Blocks[0], 1);
        ed._selectionEnd = ed._caretPosition = new TextPointer((Paragraph)ed.Document.Blocks[1], 2);
        double third = Bottoms()[2];
        Pick("MarginBottom", "20 px"); // the caret's paragraph has it already, the other does not
        Assert.Equal(new[] { 20.0, 20, third }, Bottoms());
        ed.Undo();
        Assert.False(ed.CanUndo);
        ed.PlaceCaretAt((Paragraph)ed.Document.Blocks[1], 1);
        Pick("MarginBottom", "20 px"); // Control: in force already, no step
        Assert.False(ed.CanUndo);
        Pick("MarginRight", "10 px");
        Assert.Equal(new[] { 0.0, 10, 0 }, ed.Document.Blocks.Select(b => ((Paragraph)b).MarginRight));
    }

    // "Treat as a character" on a picture with only its width set: 640 by 160 at 200 wide became 200 by 160.
    [AvaloniaFact]
    public void APictureWithOneSideSet_KeepsItsProportions()
    {
        var img = new ImageBlock { Width = 200 };
        var bmp = new byte[54 + 640 * 3 * 160];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M'; bmp[26] = 1; bmp[28] = 24;
        foreach (var (v, at) in new[] { (bmp.Length, 2), (54, 10), (40, 14), (640, 18), (160, 22) }) BitConverter.GetBytes(v).CopyTo(bmp, at);
        img.SetImageData(bmp, "image/bmp");
        var ed = new RichEditor { Document = Doc(P("a"), img, P("b")) };
        ed.ConvertImageBlockToInline(img);
        var inline = ((Paragraph)ed.Document!.Blocks[0]).Inlines.OfType<InlineImage>().Single();
        Assert.Equal((200.0, 50.0), (inline.Width, inline.Height));
    }
}

internal static class RunLook
{
    public static bool Decorated(this Run r, TextDecorationLocation at) => r.TextDecorations?.Any(d => d.Location == at) == true;
}
