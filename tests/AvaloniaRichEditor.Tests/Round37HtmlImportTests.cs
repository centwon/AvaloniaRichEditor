using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23): what a web page or a mail carries and the HTML reader dropped. Each failed before its
/// fix; the ones marked "Control" hold what is around it.</summary>
public class Round37HtmlImportTests
{
    private static FlowDocument Parse(string html) => HtmlDocumentFormatter.ParseHtml(html);
    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    private static string Shape(FlowDocument d) => string.Join("|", d.Blocks.Select(b => b switch
    {
        Paragraph p => (p.ListType == ListKind.None ? "" : new string('>', p.ListLevel) + (p.ListType == ListKind.Bullet ? "* " : "1 ")) + Text(p),
        TableBlock t => "{" + string.Join("/", t.Cells.Select(r => string.Join(",", r.Select(c => string.Join("+", c.Blocks.OfType<Paragraph>().Select(Text)))))) + "}",
        _ => b.GetType().Name,
    }));
    private static TableCell Cell(FlowDocument d, int r, int c) => d.Blocks.OfType<TableBlock>().First().Cells[r][c];

    // ---- <pre> ----------------------------------------------------------------------------------------------

    // Code came in as one line, its indentation folded: <pre> is the element whose spaces and line ends are the content.
    [AvaloniaTheory]
    [InlineData("<pre>if (x)\n    go();\n\n\tdone</pre>")]
    [InlineData("<pre>\nif (x)\n    go();\n\n\tdone\n</pre>")] // the line ends next to the tags are not lines
    [InlineData("<pre><code class=\"cs\">if (x)\n    <span style=\"color:#ff0000\">go();</span>\n\n\tdone\n</code></pre>")]
    [InlineData("<pre>if (x)\r\n    go();\r\n\r\n\tdone</pre>")]
    public void Pre_KeepsItsLinesAndSpaces(string html)
    {
        var doc = Parse("<p>before</p>" + html + "<p>after  text</p>");
        Assert.Equal("before|if (x)\n    go();\n\n\tdone|after text", Shape(doc));
        // And through our own HTML again.
        Assert.Equal(Shape(doc), Shape(Parse(HtmlDocumentFormatter.ToHtml(doc))));
    }

    [AvaloniaFact]
    public void Pre_InACellOrAListItem_KeepsItsLines()
    {
        Assert.Equal("{a\n  b}", Shape(Parse("<table><tr><td><pre>a\n  b\n</pre></td></tr></table>")));
        Assert.Equal("* see\na\n  b", Shape(Parse("<ul><li>see<pre>\na\n  b\n</pre></li></ul>")));
    }

    // ---- table cells ----------------------------------------------------------------------------------------

    // A cell's alignment, a row's fill and a header's bold are how the web and mail write a table; only what a <p> inside
    // the cell said was read.
    [AvaloniaFact]
    public void ACell_TakesItsAlignment()
    {
        var doc = Parse("<table><tr align=\"center\"><td>row</td><td align=\"right\">own</td><td style=\"text-align:justify\">css</td></tr>" +
                        "<tr><td style=\"text-align:center\"><p>one</p><p style=\"text-align:left\">two</p><div><p>three</p></div></td><td>plain</td><td align=\"left\">left</td></tr></table>");
        TextAlignment A(int r, int c, int block = 0) => ((Paragraph)Cell(doc, r, c).Blocks[block]).TextAlignment;
        Assert.Equal(TextAlignment.Center, A(0, 0));
        Assert.Equal(TextAlignment.Right, A(0, 1));
        Assert.Equal(TextAlignment.Justify, A(0, 2));
        Assert.Equal(TextAlignment.Center, A(1, 0, 0));
        Assert.Equal(TextAlignment.Left, A(1, 0, 1)); // it says so itself
        Assert.Equal(TextAlignment.Center, A(1, 0, 2));
        Assert.Equal(TextAlignment.Left, A(1, 1));
        Assert.Equal(TextAlignment.Left, A(1, 2));
    }

    [AvaloniaFact]
    public void AHeaderCell_IsBoldAndCentred_UnlessItSaysOtherwise()
    {
        var doc = Parse("<table><tr><th>head</th><th style=\"font-weight:normal;text-align:left\">plain</th><td>cell</td></tr></table>");
        (FontWeight, TextAlignment) F(int c) { var p = Cell(doc, 0, c).Para; return (((Run)p.Inlines[0]).FontWeight, p.TextAlignment); }
        Assert.Equal((FontWeight.Bold, TextAlignment.Center), F(0));
        Assert.Equal((FontWeight.Normal, TextAlignment.Left), F(1));
        Assert.Equal((FontWeight.Normal, TextAlignment.Left), F(2));
    }

    [AvaloniaFact]
    public void ARowsBackground_IsItsCells()
    {
        var doc = Parse("<table><tr bgcolor=\"#ff0000\"><td>a</td><td style=\"background-color:#00ff00\">b</td></tr><tr style=\"background:#0000ff\"><td>c</td><td>d</td></tr></table>");
        Color? B(int r, int c) => (Cell(doc, r, c).Background as ISolidColorBrush)?.Color;
        Assert.Equal(new Color?[] { Colors.Red, Colors.Lime, Colors.Blue, Colors.Blue }, new[] { B(0, 0), B(0, 1), B(1, 0), B(1, 1) });
    }

    // ---- quotes ---------------------------------------------------------------------------------------------

    // Every mail program and blog writes a quote as <blockquote><p>…</p></blockquote>; only one with bare text was one.
    [AvaloniaFact]
    public void AQuoteOfParagraphs_IsAQuote()
    {
        var doc = Parse("<p>a</p><blockquote><p>q1</p><div><p>q2</p></div></blockquote><p>b</p>");
        Assert.Equal(new[] { ("a", false), ("q1", true), ("q2", true), ("b", false) }, doc.Blocks.Cast<Paragraph>().Select(p => (Text(p), p.IsQuote)));
    }

    // ---- lists ----------------------------------------------------------------------------------------------

    // A table in a list item was read as a line of text, its cells run together.
    [AvaloniaTheory]
    [InlineData("<ul><li>see<table><tr><td>a</td><td>b</td></tr></table>then</li><li>next</li></ul>", "* see|{a,b}|then|* next")]
    [InlineData("<ul><li><p>one</p><p>two</p><div><table><tr><td>a</td></tr></table></div><ul><li>sub</li></ul></li></ul>", "* one\ntwo|{a}|>* sub")]
    [InlineData("<ol><li><table><tr><td>a</td></tr></table></li></ol>", "{a}")]
    public void ATableInAListItem_IsATable(string html, string shape) => Assert.Equal(shape, Shape(Parse(html)));

    // What stands in a list outside its items — text, or items a <div> wraps — was not read at all.
    [AvaloniaTheory]
    [InlineData("<ul>loose <b>text</b> here<li>a</li>\n  <li>b</li></ul>", "loose text here|* a|* b")]
    [InlineData("<ul><div><li>a</li><li>b</li></div><li>c</li></ul>", "* a|* b|* c")]
    [InlineData("<ol><li>a</li><p>between</p><li>b</li></ol>", "1 a|between|1 b")]
    public void WhatIsInAListOutsideItsItems_IsKept(string html, string shape) => Assert.Equal(shape, Shape(Parse(html)));

    // Control: the shapes already read, unchanged.
    [AvaloniaTheory]
    [InlineData("<ul>\n<li>a</li>\n<ul><li>b</li></ul>\n<!-- note --><li>c<ol><li>d</li></ol></li>\n</ul>", "* a|>* b|* c|>1 d")]
    [InlineData("<ul><li><p>first</p><p>second</p></li></ul>", "* first\nsecond")]
    [InlineData("<table><tr><td>a</td><td>b</td></tr></table>", "{a,b}")]
    public void TheUsualShapes_AreUnchanged(string html, string shape) => Assert.Equal(shape, Shape(Parse(html)));
}
