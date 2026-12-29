using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of 2026-12-25: what each test states was wrong when it was written.
// The rows marked "control" were right all along.
public class Audit20261225HtmlTests
{
    private const string Img = "<img width=20 height=20 src=\"data:image/png;base64,"
        + "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==\">";

    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i switch
    {
        Run r => r.Text,
        InlineTable => "[table]",
        _ => "[picture]",
    }));

    private static string Shape(FlowDocument d) => string.Join("|", d.Blocks.Select(b => b is Paragraph p
        ? $"{Text(p)}({p.TextAlignment},{p.Indent})".Replace("\n", "\\n") : b.GetType().Name));

    private static string Texts(string html)
        => string.Join("|", HtmlDocumentFormatter.ParseHtml(html).Blocks.OfType<Paragraph>().Select(Text));

    private static Paragraph P(params object[] parts)
    {
        var p = new Paragraph();
        foreach (var x in parts) p.Inlines.Add(x is string s ? new Run { Text = s } : (Inline)x);
        return p;
    }

    private static InlineTable Table() => new() { Table = new TableBlock(1, 1) };

    private static void Survives(Paragraph p)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(p);
        Assert.Equal(Shape(d), Shape(HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d))));
    }

    // A web menu: the list under an item is wrapped in a <div> or a <span>, and all of it was dropped.
    [AvaloniaTheory]
    [InlineData("<ul><li><p>text</p><ul><li>nested</li></ul></li></ul>")] // control
    [InlineData("<ul><li><div>text<ul><li>nested</li></ul></div></li></ul>")]
    [InlineData("<ul><li><span>text</span><div><ul><li>nested</li></ul></div></li></ul>")]
    [InlineData("<ul><li><span>text<ul><li>nested</li></ul></span></li></ul>")]
    public void AListInsideAnElementOfAnItem_IsRead(string html)
    {
        var items = HtmlDocumentFormatter.ParseHtml(html).Blocks.OfType<Paragraph>().Select(p => (Text(p), p.ListType, p.ListLevel));
        Assert.Equal([("text", ListKind.Bullet, 0), ("nested", ListKind.Bullet, 1)], items);
    }

    // New in 1.5.0: green in 1.4.1.
    [AvaloniaFact]
    public void ABreakBeforeAnInlineTable_SurvivesOurHtml()
    {
        Survives(P("a\n", Table(), "b"));
        Survives(P("\n", Table()));
        Survives(P("a", Table(), "\n", Table(), "b"));
        var picture = new InlineImage { Width = 20, Height = 20 };
        picture.SetImageData(System.Convert.FromBase64String(Img.Split(',')[1].Split('"')[0]), "image/png");
        Survives(P("a", picture, "b\n", Table(), "c"));
    }

    // What the <br> before a table closes when the table is a paragraph of its own is still that line's end.
    [AvaloniaFact]
    public void ABreakBeforeTheParagraphOfAnInlineTable_IsRead()
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(P("a\n"));
        d.Blocks.Add(P(Table(), "b"));
        Assert.Equal("a\n|[table]b", Texts(HtmlDocumentFormatter.ToHtml(d)));
        Assert.Equal("a", Texts("<p>a<br></p><table><tr><td>x</td></tr></table>"));
    }

    // New in 1.5.0: green in 1.4.1.
    [AvaloniaFact]
    public void TheClosingBreakOfAListItemWithAnInlineTable_SurvivesOurHtml()
    {
        var p = P("a", Table(), "\n");
        p.ListType = ListKind.Bullet;
        Survives(p);
        p.Inlines.Add(new Run { Text = "b" });
        Survives(p);
        Assert.Equal("a", Texts("<ul><li>a<br></li></ul>")); // control
    }

    [AvaloniaTheory]
    [InlineData("x")] // control
    [InlineData("")]
    public void TheFormatOfAParagraphThatBeginsWithAnInlineTable_SurvivesOurHtml(string before)
    {
        var p = before.Length > 0 ? P(before, Table()) : P(Table());
        p.TextAlignment = TextAlignment.Center;
        p.Indent = 20;
        Survives(p);
    }

    // The parser closes the <p> at the table that opens it; what came before that <p> is no part of it.
    [AvaloniaFact]
    public void AParagraphThatBeginsWithAnInlineTable_IsItself_BetweenOthers()
    {
        var made = P(Table(), "b");
        (made.HeadingLevel, made.TextAlignment, made.Background) = (0, TextAlignment.Right, Brushes.Yellow);
        var bold = P(new Run { Text = "", FontWeight = FontWeight.Bold }, Table());
        bold.Indent = 40;
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in new Block[] { P("one"), made, P(""), bold, P("two"), P(Table()) }) d.Blocks.Add(b);
        var cell = new TableBlock(1, 1);
        cell.Cells[0][0].Blocks.Clear();
        cell.Cells[0][0].Blocks.Add(new Paragraph { TextAlignment = TextAlignment.Center, Inlines = { Table() } });
        cell.Cells[0][0].Blocks.Add(P("under"));
        d.Blocks.Add(cell);
        var back = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d));
        Assert.Equal("one(Left,0)|[table]b(Right,0)|(Left,0)|[table](Left,40)|two(Left,0)|[table](Left,0)|TableBlock", Shape(back));
        Assert.Equal(Colors.Yellow, ((ISolidColorBrush)((Paragraph)back.Blocks[1]).Background!).Color);
        Assert.Equal([TextAlignment.Center, TextAlignment.Left],
            ((TableBlock)back.Blocks[^1]).Cells[0][0].Blocks.Cast<Paragraph>().Select(x => x.TextAlignment));
    }

    [AvaloniaTheory]
    [InlineData("<div><p>one</p><p>" + Img + " two</p></div>")] // control
    [InlineData("<div><p>one</p>" + Img + " two</div>")]
    [InlineData("<div><h2>one</h2>" + Img + " two</div>")]
    public void ASmallPictureAfterAParagraph_DoesNotJoinIt(string html)
        => Assert.Equal("one|[picture] two", Texts(html));

    [AvaloniaFact]
    public void ObliqueText_IsItalicInOurHtml()
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(P("a", new Run { Text = "x", FontStyle = FontStyle.Oblique }));
        Assert.Equal([FontStyle.Normal, FontStyle.Italic], ((Paragraph)HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d)).Blocks[0]).Inlines.Cast<Run>().Select(r => r.FontStyle));
    }

    // One that says it is a character of a line goes on with the line above, as ever.
    [AvaloniaFact]
    public void APictureMarkedAsACharacter_StillJoins()
        => Assert.Equal("one[picture]|two", Texts("<div><p>one</p>" + Img.Replace("<img", "<img data-are-inline=1") + "<p>two</p></div>"));

    [AvaloniaFact]
    public void TheMarkerGoogleDocsPutsLast_IsNotABlankLine()
    {
        const string html = "<b style=\"font-weight:normal;\"><p><span>one</span></p><p><span>two</span></p></b>";
        Assert.Equal(Texts(html), Texts(html + "<br class=\"Apple-interchange-newline\">"));
        Assert.Equal("a", Texts("<span>a</span><br class=\"Apple-interchange-newline\">"));
        Assert.Equal("a\nb", Texts("<p>a<br class=\"x\">b</p>")); // control
    }

    // It is the last thing in what was copied, whatever it stands in and whatever else its class says. In front of the text it
    // is the end of the paragraph before, which was copied with it: a break, and it was dropped. (The WinUI control's rule.)
    [AvaloniaTheory]
    [InlineData("<!--StartFragment--><p>one</p><p>two</p><br class=\"x Apple-interchange-newline\">\r\n<!--EndFragment-->", "one|two")]
    [InlineData("<div><p>one</p><br class=\"Apple-interchange-newline\"></div>\n", "one")]
    [InlineData("<p>one<br><br class=\"Apple-interchange-newline\"></p>", "one")]
    [InlineData("<p>one<br><b><br class=\"Apple-interchange-newline\"></b></p>", "one")]
    [InlineData("<ul><li>one<br class=\"Apple-interchange-newline\"></li></ul>", "one")]
    [InlineData("<p>one</p><br>", "one|")] // control: a blank line somebody made
    [InlineData("<br class=\"Apple-interchange-newline\"><p>two</p>", "|two")]
    [InlineData("<!--StartFragment--><br class=\"Apple-interchange-newline\"><p>two</p><p>three</p><!--EndFragment-->", "|two|three")]
    [InlineData("<br class=\"Apple-interchange-newline\"><p>two</p><br class=\"Apple-interchange-newline\">", "|two")]
    [InlineData("<p>one</p><br class=\"Apple-interchange-newline\"><p>two</p>", "one||two")] // a line in a browser too
    [InlineData("<p><b>one<br class=\"Apple-interchange-newline\"></b>two</p>", "one\ntwo")]
    public void TheMarkerOfACopiedParagraphsEnd_IsABreakOnlyInFrontOfText(string html, string want) => Assert.Equal(want, Texts(html));

    // Copied from the end of one line to the end of the next, and pasted after a word: the line break came too, and was lost.
    [AvaloniaFact]
    public void ACopiedLineBreak_IsPastedInFrontOfItsText()
    {
        var p = P("x");
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };
        ed._selectionStart = ed._selectionEnd = ed._caretPosition = new TextPointer(p, 1);
        ed.InsertHtml("<br class=\"Apple-interchange-newline\"><p>two</p>");
        Assert.Equal("x|two", string.Join("|", ed.Document!.Blocks.OfType<Paragraph>().Select(Text)));
    }

    [AvaloniaTheory]
    [InlineData("<ul><li>text<ul><li>n</li></ul>after</li></ul>", "textafter")]
    [InlineData("<ul><li>text<hr>after</li></ul>", "textafter")]
    public void WordsEitherSideOfAListOrARuleInAnItem_AreNotJoined(string html, string joined)
        => Assert.DoesNotContain(joined, Texts(html));

    [AvaloniaTheory]
    [InlineData("<ul><li>text<ul><li>n</li></ul>after</li><li>next</li></ul>", "text\nafter|n|next")]
    [InlineData("<ul><li><div>text<ul><li>n</li></ul> <b>after</b></div></li></ul>", "text\nafter|n")]
    [InlineData("<ul><li>text<hr>after</li></ul>", "text\nafter")]
    [InlineData("<ul><li>text<br><ul><li>n</li></ul>after</li></ul>", "text\nafter|n")]
    [InlineData("<ul><li>text<ul><li>n</li></ul>after<table><tr><td>c</td></tr></table></li></ul>", "text\nafter|n")]
    [InlineData("<ul><li><ul><li>n</li></ul>after</li></ul>", "after|n")] // no line before it to end
    [InlineData("<ul><li>text<ul><li>n</li></ul>\n</li></ul>", "text|n")]
    [InlineData("<ul><li>text<hr></li></ul>", "text")]
    [InlineData("<ul><li>text<div><hr>after</div></li></ul>", "text\nafter")]
    [InlineData("<ul><li>text<div><div>after</div></div></li></ul>", "text\nafter")]
    [InlineData("<ul><li>text<div><p><span>after</span></p><p>end</p></div></li></ul>", "text\nafter\nend")]
    [InlineData("<ul><li>text<div><br><div>after</div></div></li></ul>", "text\n\nafter")] // control: a blank line somebody made
    [InlineData("<ul><li>text<div><br></div><div>after</div></li></ul>", "text\n\nafter")] // control
    [InlineData("<ul><li>text<div>one</div><br></li></ul>", "text\none\n")] // control
    // A list, a rule or an empty block further in ends the line as well.
    [InlineData("<ul><li>text<div><ul><li>n</li></ul></div>after</li></ul>", "text\nafter|n")]
    [InlineData("<ul><li>text<span><hr></span>after</li></ul>", "text\nafter")]
    [InlineData("<ul><li>text<div></div>after</li></ul>", "text\nafter")]
    [InlineData("<ul><li>text<div><div></div>after</div></li></ul>", "text\nafter")]
    [InlineData("<ul><li>text<div></div><br>after</li></ul>", "text\n\nafter")]
    [InlineData("<ul><li>text<div></div></li></ul>", "text")] // control
    [InlineData("<ul><li>text<div><div></div></div><ul><li>n</li></ul></li></ul>", "text|n")] // control
    [InlineData("<ul><li>text<b></b>after</li></ul>", "textafter")] // control
    // The <br> under the list that ends the item: the list comes after the item's text, and the line would be above it.
    [InlineData("<ul><li>text<ul><li>n</li></ul><br></li><li>next</li></ul>", "text|n|next")]
    [InlineData("<ul><li>text<div><ul><li>n</li></ul></div><br></li><li>next</li></ul>", "text|n|next")]
    [InlineData("<ul><li>text<div><ul><li>n</li></ul><br></div></li><li>next</li></ul>", "text|n|next")]
    [InlineData("<ul><li>text<ul><li>n</li></ul><br>after</li></ul>", "text\n\nafter|n")]
    [InlineData("<ul><li>text<hr><br></li></ul>", "text\n")] // a blank line under what is not there
    public void WordsAfterAListOrARuleInAnItem_StartALine(string html, string texts)
        => Assert.Equal(texts, Texts(html));

    [AvaloniaFact]
    public void TheLastOfTwoDeclarationsOfOneCssProperty_Wins()
    {
        var run = HtmlDocumentFormatter.ParseHtml("<p><span style=\"font-size:10pt;color:red;font-size:14pt;color:blue\">x</span></p>")
            .Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First();
        Assert.Equal((14.0, Colors.Blue), (run.FontSize, ((ISolidColorBrush)run.Foreground!).Color));
    }

    [AvaloniaTheory]
    [InlineData("font-weight:bold;font-weight:normal", "font-weight:normal")]
    [InlineData("font-weight:normal;font-weight:700", "font-weight:700")]
    [InlineData("font-style:italic;font-style:normal", "")]
    [InlineData("font-family:Arial;font-family:Georgia", "font-family:Georgia")]
    [InlineData("background:red;background-color:yellow", "background:yellow")]
    [InlineData("background:none;background-color:yellow", "background:yellow")]
    [InlineData("background:yellow;background:transparent", "")]
    [InlineData("text-decoration:underline;text-decoration:none", "")]
    [InlineData("text-decoration-line:underline;text-decoration:line-through", "text-decoration:line-through")]
    [InlineData("text-decoration:underline;text-decoration-color:red;text-decoration-style:wavy", "text-decoration:underline")]
    [InlineData("text-decoration:underline;text-decoration:var(--d)", "text-decoration:underline")]
    [InlineData("font-size:12pt;font-size:2em", "font-size:20pt")] // of the size around it, not of the first
    // One this reader cannot take is as good as not there, as in a browser that does not know it.
    [InlineData("color:red;color:var(--ink)", "color:red")]
    [InlineData("font-size:14pt;font-size:calc(1em + 1vw)", "font-size:14pt")]
    [InlineData("font-family:Arial;font-family:inherit", "")] // the family around it
    [InlineData("color:red;color:nosuchcolour", "color:red")]
    [InlineData("color:red;color:oklch(0.5 0.1 100)", "color:red")]
    [InlineData("color:red;color:transparent", "color:red")] // text painted by its background
    [InlineData("color:red;color:inherit", "")]
    [InlineData("font-size:16px;font-size:2vw", "font-size:16px")]
    [InlineData("font-size:16px;font-size:1.2ch", "font-size:16px")]
    [InlineData("font-size:16px;font-size:large", "font-size:large")]
    [InlineData("background:yellow;background:linear-gradient(rgb(1,2,3), rgb(4,5,6))", "background:yellow")]
    [InlineData("background:red;background:rgb(255, 255, 0)", "background:yellow")]
    [InlineData("background-color:yellow;background:url(x.png)", "")] // the shorthand takes the colour off
    // One that says !important counts over those after it.
    [InlineData("color:red !important;color:blue", "color:red")]
    [InlineData("color:blue;color:red!important;color:lime", "color:red")]
    [InlineData("color:red !important;color:blue !important", "color:blue")]
    [InlineData("color:blue;color:red ! IMPORTANT", "color:red")]
    [InlineData("color:var(--ink) !important;color:red", "color:red")]
    [InlineData("font-size:14pt !important;font-size:10pt", "font-size:14pt")]
    [InlineData("font-weight:bold !important;font-weight:normal", "font-weight:bold")]
    [InlineData("font-style:italic !important;font-style:normal", "font-style:italic")]
    [InlineData("font-family:Georgia !important;font-family:Arial", "font-family:Georgia")]
    [InlineData("background-color:yellow !important;background:none", "background:yellow")]
    [InlineData("text-decoration:underline !important;text-decoration:none", "text-decoration:underline")]
    [InlineData("color:red;font-size:14pt !important", "color:red;font-size:14pt")] // control
    public void OfTwoDeclarations_TheLastThatCanBeRead_Counts(string both, string one)
        => Assert.Equal(DocumentSerializer.Serialize(HtmlDocumentFormatter.ParseHtml($"<p><span style=\"{one}\">x</span></p>")),
            DocumentSerializer.Serialize(HtmlDocumentFormatter.ParseHtml($"<p><span style=\"{both}\">x</span></p>")));

    [AvaloniaTheory]
    [InlineData("<p style=\"text-align:right;text-align:center\">x</p>", "<p style=\"text-align:center\">x</p>")]
    [InlineData("<p style=\"margin-left:10px;margin-left:40px\">x</p>", "<p style=\"margin-left:40px\">x</p>")]
    [InlineData("<p style=\"line-height:120%;line-height:200%\">x</p>", "<p style=\"line-height:200%\">x</p>")]
    [InlineData("<p style=\"background:red;background:yellow\">x</p>", "<p style=\"background:yellow\">x</p>")]
    [InlineData("<ul style=\"list-style-type:square;list-style-type:circle\"><li>x</li></ul>", "<ul style=\"list-style-type:circle\"><li>x</li></ul>")]
    [InlineData("<table><tr><td style=\"width:50px;width:90px\">x</td></tr></table>", "<table><tr><td style=\"width:90px\">x</td></tr></table>")]
    [InlineData("<table><tr><td style=\"width:50pt;width:calc(100% - 1px)\">x</td></tr></table>", "<table><tr><td style=\"width:50pt\">x</td></tr></table>")]
    [InlineData("<table><tr><td style=\"width:150pt;width:50%\">x</td></tr></table>", "<table><tr><td style=\"width:150pt\">x</td></tr></table>")]
    [InlineData("<table><tr><td style=\"width:20px;width:150pt\">x</td></tr></table>", "<table><tr><td style=\"width:150pt\">x</td></tr></table>")]
    [InlineData("<table><tr><td style=\"width:200px;width:fit-content\">x</td></tr></table>", "<table><tr><td style=\"width:200px\">x</td></tr></table>")]
    [InlineData("<table><tr><td style=\"vertical-align:middle !important;vertical-align:top\">x</td></tr></table>", "<table><tr><td style=\"vertical-align:middle\">x</td></tr></table>")]
    [InlineData("<p style=\"text-align:center !important;text-align:left\">x</p>", "<p style=\"text-align:center\">x</p>")]
    [InlineData("<p style=\"text-align:center;text-align:-webkit-center\">x</p>", "<p style=\"text-align:center\">x</p>")]
    [InlineData("<p style=\"line-height:1.5;line-height:20pt\">x</p>", "<p style=\"line-height:1.5\">x</p>")]
    [InlineData("<p style=\"line-height:1.5;line-height:normal\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"margin-left:40px;margin-left:5%\">x</p>", "<p style=\"margin-left:40px\">x</p>")]
    [InlineData("<p style=\"margin-left:40px;margin-left:5vw\">x</p>", "<p style=\"margin-left:40px\">x</p>")]
    [InlineData("<p style=\"margin-left:40px;margin-left:auto\">x</p>", "<p>x</p>")]
    [InlineData("<p style=\"margin-left:4px;margin-left:30pt\">x</p>", "<p style=\"margin-left:40px\">x</p>")] // control
    [InlineData("<p style=\"white-space:pre !important;white-space:normal\">a  b</p>", "<p style=\"white-space:pre\">a  b</p>")]
    [InlineData("<div>a</div><div style=\"display:none !important;display:block\">b</div>", "<div>a</div>")]
    [InlineData("<div>a</div><div style=\"display:none;display:var(--d)\">b</div>", "<div>a</div><div>b</div>")]
    [InlineData("<div>a</div><div style=\"display:none;display:-webkit-box\">b</div>", "<div>a</div><div>b</div>")]
    public void OfTwoDeclarationsOnABlock_TheLastThatCanBeRead_Counts(string both, string one)
        => Assert.Equal(DocumentSerializer.Serialize(HtmlDocumentFormatter.ParseHtml(one)), DocumentSerializer.Serialize(HtmlDocumentFormatter.ParseHtml(both)));

    [AvaloniaTheory]
    [InlineData("color:red;font-family:'a;color:blue'")] // the second is in a name
    [InlineData("color:red;border-color:blue;--color:blue")]
    [InlineData("color:blue;background:url(data:image/png;base64,iVBO);color:red")]
    [InlineData("color:blue;font-family:&quot;a;b&quot;;color:red")]
    public void ASemicolonInAValue_EndsNoDeclaration(string style)
        => Assert.Equal(Colors.Red, ((ISolidColorBrush)HtmlDocumentFormatter.ParseHtml($"<p><span style=\"{style}\">x</span></p>")
            .Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First().Foreground!).Color);

    // Decision C of the audit: white-space is inherited, and an editor states it once around all the code it copies.
    [AvaloniaTheory]
    [InlineData("<div style=\"font-family:Consolas;white-space: pre;\"><div><span>if (a)</span></div><div><span>    b</span><span>(1);</span></div><div><span>  </span><span>c</span></div><div>\td</div></div>",
        "if (a)|    b(1);|  c|\td")]
    [InlineData("<div style=\"white-space:pre-wrap\">\n  <p>a</p>\n  <p>  b</p>\n</div>", "a|  b")] // between the blocks it is layout
    [InlineData("<div style=\"white-space:pre-wrap\">  a<p>b</p>\n  c</div>", "  a|b|\n  c")]
    [InlineData("<div style=\"white-space:pre-wrap\">a\n  b</div>", "a\n  b")]
    [InlineData("<div style=\"white-space:break-spaces\"><b>  a</b>  <i>b</i></div>", "  a  b")]
    [InlineData("<ul style=\"white-space:pre\">\n<li>  a</li>\n<li>b</li>\n</ul>", "  a|b")]
    [InlineData("<div style=\"white-space:pre\"><span>  a</span>  <span>b</span>\n<p>c</p> <p>d</p></div>", "  a  b|c|d")]
    [InlineData("<div style=\"white-space:pre-wrap\"><div>  a\n</div><div>b</div>\n</div>", "  a|b")] // the last line end makes no line
    [InlineData("<div style=\"white-space:pre\"><a href=\"http://x/\"><div>a</div></a>\n<b><p>b</p></b></div>", "a|b")]
    [InlineData("<div style=\"white-space:pre\"><b>a</b>  " + Img + "</div>", "a  [picture]")]
    // VS Code on Windows writes every other space of the code it copies as &#160;: kept as that character, no compiler reads it
    [InlineData("<div style=\"white-space: pre;\"><div><span>if</span></div><div><span> &#160; &#160;</span><span>b</span><span> &#160;1</span></div><div> &#160;</div></div>", "if|    b  1|  ")]
    [InlineData("<pre>a &nbsp; b&nbsp;c</pre>", "a   b c")]
    [InlineData("<p><span style=\"white-space:pre\">a&nbsp;</span><b>&nbsp;b</b></p>", "a  b")]
    [InlineData("<pre><div>  a</div><div>b</div></pre>", "  a|b")]
    [InlineData("<div style=\"white-space:pre;white-space:var(--w)\"><p>  a</p></div>", "  a")]
    [InlineData("<div style=\"white-space:pre\"><p style=\"white-space:normal\">  a  b</p><p style=\"white-space:inherit\">  c</p></div>", " a b|  c")]
    [InlineData("<div style=\"white-space:pre\"><p style=\"white-space:nowrap\">a <span>  b</span></p></div>", "a  b")] // control: folded, as elsewhere
    [InlineData("<div style=\"white-space:pre-line\"><p>a  b</p></div>", "a b")] // control
    [InlineData("<div style=\"white-space:pre;white-space:normal\"><p>a  b</p></div>", "a b")]
    [InlineData("<div><p>a  b</p>\n<p>c</p></div>", "a b|c")] // control
    public void SpacesInAnElementThatKeepsThem_AreKept_HoweverFarIn(string html, string texts)
        => Assert.Equal(texts, Texts(html));

    [AvaloniaTheory]
    [InlineData("  a")]
    [InlineData(" &nbsp;a")]
    public void SpacesInACellOfATableThatKeepsThem_AreKept(string cell)
        => Assert.Equal("  a", Text((Paragraph)((TableBlock)HtmlDocumentFormatter.ParseHtml($"<div style=\"white-space:pre\"><table>\n<tr>\n<td>{cell}</td>\n</tr>\n</table></div>")
            .Blocks.Single(b => b is TableBlock)).Cells[0][0].Blocks.Single()));

    // ---- What the audit of 2026-12-23 had left: HTML that says it with an element or an attribute, not a style ----------

    [AvaloniaTheory]
    [InlineData("<p>a <code>b</code> c</p>", "a :-|b:Courier New| c:-")]
    [InlineData("<p><kbd>a</kbd><b><samp>b</samp></b><i><tt>c</tt></i></p>", "a:Courier New|b:Courier New|c:Courier New")]
    [InlineData("<pre><code>if (a)\n  b</code></pre>", "if (a)\n  b:Courier New")]
    [InlineData("<p><code>a " + Img + "</code></p>", "a :Courier New|[picture]")]
    [InlineData("<p><code style=\"font-family:Consolas\">a</code><code><span style=\"font-family:Arial\">b</span></code></p>", "a:Consolas|b:Arial")]
    [InlineData("<pre>if (a)\n  b</pre>", "if (a)\n  b:Courier New")]
    [InlineData("<pre style=\"font-family:Consolas\">a<code>b</code></pre>", "a:Consolas|b:Courier New")]
    [InlineData("<pre><span style=\"font-family:Arial\">a</span>b<br>c</pre>", "a:Arial|b\nc:Courier New")]
    [InlineData("<ul style=\"font-family:Arial\"><li style=\"font-family:Arial\"><pre>a</pre></li></ul>", "a:Courier New")]
    [InlineData("<div style=\"font-family:Arial;white-space:pre\">a</div>", "a:Arial")] // control: not an element for code
    public void Code_IsInAFontOfOneWidth(string html, string runs)
        => Assert.Equal(runs, string.Join("|", ((Paragraph)HtmlDocumentFormatter.ParseHtml(html).Blocks.Single()).Inlines
            .Select(i => i is Run r ? $"{r.Text}:{r.FontFamily?.ToString() ?? "-"}" : "[picture]")));

    [AvaloniaTheory]
    [InlineData("<pre>", "Courier New")]
    [InlineData("<pre style=\"font-family:Consolas\">", "Consolas")]
    public void TextOfAPreBesideABlock_IsInThatFontToo(string pre, string font)
        => Assert.Equal(font, ((Run)((Paragraph)HtmlDocumentFormatter.ParseHtml(pre + "a<div>b</div></pre>").Blocks[0]).Inlines[0]).FontFamily?.ToString());

    [AvaloniaFact]
    public void ASpaceThatBeginsTheTextUnderANestedTable_ComesBack()
    {
        var outer = new TableBlock(1, 1);
        outer.Cells[0][0].Blocks.Clear();
        outer.Cells[0][0].Blocks.Add(new TableBlock(1, 1));
        outer.Cells[0][0].Blocks.Add(new Paragraph { Inlines = { new Run { Text = " a" } } });
        var back = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(new FlowDocument { Blocks = { outer } }));
        var cell = back.Blocks.OfType<TableBlock>().Single().Cells[0][0];
        Assert.Equal(2, cell.Blocks.Count);
        Assert.Equal(" a", Text((Paragraph)cell.Blocks[1]));
    }

    [AvaloniaTheory]
    [InlineData("<ol type=\"a\">", ListMarkerStyle.LowerAlpha)]
    [InlineData("<ol type=\"A\">", ListMarkerStyle.UpperAlpha)]
    [InlineData("<ol type=i>", ListMarkerStyle.LowerRoman)]
    [InlineData("<ol type=\"1\">", ListMarkerStyle.Default)]
    [InlineData("<ol type=\"a\" style=\"list-style-type:lower-roman\">", ListMarkerStyle.LowerRoman)] // the style counts
    [InlineData("<ul type=\"square\">", ListMarkerStyle.Square)]
    [InlineData("<ul type=\"disc\">", ListMarkerStyle.Default)]
    public void AListsTypeAttribute_IsItsMarker(string list, ListMarkerStyle marker)
        => Assert.Equal(marker, ((Paragraph)HtmlDocumentFormatter.ParseHtml(list + "<li>x</li>" + "</" + list.Substring(1, 2) + ">").Blocks.Single(b => b is Paragraph { ListType: not ListKind.None })).ListMarker);

    [AvaloniaTheory]
    [InlineData("x y")] // control
    [InlineData("x " + Img + " y")]
    public void ATaggedSpan_TagsItsText_WithAPictureInItToo(string inside)
    {
        var d = HtmlDocumentFormatter.ParseHtml($"<p><span data-are-tag=\"k\">{inside}</span></p>");
        Assert.All(((Paragraph)d.Blocks[0]).Inlines.OfType<Run>(), r => Assert.Equal("k", r.Tag));
    }

    [AvaloniaFact]
    public void ATaggedSpanWithAPicture_TagsAllOfItsText_AndNoOther()
    {
        var d = HtmlDocumentFormatter.ParseHtml($"<p>a <span data-are-tag=\"k\">b <i>c</i><br>d {Img}<span data-are-tag=\"m\">e</span> <b>f</b></span> g</p>");
        Assert.Equal("a /-|b /k|c/k|\nd /k|[picture]|e/m| /k|f/k| g/-", string.Join("|", d.Blocks.OfType<Paragraph>().Single().Inlines
            .Select(i => i is Run r ? $"{r.Text}/{r.Tag ?? "-"}" : "[picture]")));
    }

    // Every text of up to four letters, spaces, line breaks and tabs, cut in two everywhere, with an empty run at the cut.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextInTwoRuns_SurvivesOurHtml_WhereverItIsCut(bool bold)
    {
        static IEnumerable<string> All(int length) => length == 0 ? [""] : All(length - 1).SelectMany(s => " a\n\t".Select(c => s + c));
        var lost = new List<string>();
        foreach (string text in Enumerable.Range(2, 3).SelectMany(All))
            for (int cut = 1; cut < text.Length; cut++)
            {
                Inline[] Runs() => [new Run { Text = text[..cut] }, new Run { Text = "" }, new Run { Text = text[cut..], FontWeight = bold ? FontWeight.Bold : FontWeight.Normal }];
                var d = new FlowDocument();
                d.Blocks.Clear();
                d.Blocks.Add(P(Runs()));
                var table = new TableBlock(1, 1);
                foreach (var run in Runs()) ((Paragraph)table.Cells[0][0].Blocks[0]).Inlines.Add(run);
                d.Blocks.Add(table);
                var read = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d)).Blocks;
                if (Text((Paragraph)read[0]) != text || Text((Paragraph)read.OfType<TableBlock>().Single().Cells[0][0].Blocks.Single()) != text) lost.Add($"{text[..cut]}|{text[cut..]}");
            }
        Assert.Empty(lost);
    }

    // One space at the edge stays one that a line can break at.
    [AvaloniaFact]
    public void OneSpaceBetweenTwoRuns_IsWrittenPlain()
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(P("a ", new Run { Text = "b", FontWeight = FontWeight.Bold }, " c"));
        Assert.DoesNotContain("&nbsp;", HtmlDocumentFormatter.ToHtml(d));
    }

    [AvaloniaFact]
    public void TwoSpacesSplitOverTwoRuns_SurviveOurHtml()
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(P("a ", " b"));
        Assert.Equal("a  b", Texts(HtmlDocumentFormatter.ToHtml(d)).Replace('\u00A0', ' '));
    }

    [AvaloniaFact]
    public void ObliqueText_SurvivesJson()
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "x", FontStyle = FontStyle.Oblique } } });
        var back = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(d));
        Assert.NotEqual(FontStyle.Normal, ((Run)((Paragraph)back.Blocks[0]).Inlines[0]).FontStyle);
    }
}
