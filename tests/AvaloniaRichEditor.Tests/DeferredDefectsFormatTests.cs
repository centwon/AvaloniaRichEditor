using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The defects in reading and writing files that 1.5.0 had put off (2027-01-02).
public class DeferredDefectsFormatTests
{
    private static string Text(Block b) => b switch
    {
        Paragraph p => string.Concat(p.Inlines.Select(i => i switch { Run r => r.Text, InlineTable t => "{" + Text(t.Table) + "}", _ => "[picture]" })),
        TableBlock t => "(" + string.Join(",", t.LogicalCells().Select(c => string.Join("/", c.cell.Blocks.Select(Text)))) + ")",
        ImageBlock => "[picture]",
        _ => "-",
    };

    private static string Text(FlowDocument d) => string.Join("|", d.Blocks.Select(Text).Where(t => t.Length > 0));
    private static string Rtf(string body) => Text(RtfDocumentFormatter.Parse(@"{\rtf1\ansi" + body + "}"));
    private static string Html(string html) => Text(HtmlDocumentFormatter.ParseHtml(html));

    private static IEnumerable<Run> Runs(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph p => p.Inlines.SelectMany(i => i is InlineTable t ? Runs(new Block[] { t.Table }) : i is Run r ? [r] : Array.Empty<Run>()),
        TableBlock t => t.LogicalCells().SelectMany(c => Runs(c.cell.Blocks)),
        _ => [],
    });

    // ---- RTF: a shape's fallback ---------------------------------------------------------------------------

    private const string Png = @"{\pict\pngblip\picwgoal1500\pichgoal1500 89504e470d0a1a0a0000000d4948445200000001000000010806000000"
        + "1f15c4890000000d49444154789c6360606060000000050001a5f645400000000049454e44ae426082}";

    // Every text box of Word's is in the file twice: as a shape, and in {\shprslt{\*\do …}} for a reader that knows none. A
    // shape inside that one was read again.
    [AvaloniaTheory]
    [InlineData(@"\pard a{\shp{\*\shpinst{\shptxt\pard outer{\shp{\*\shpinst{\shptxt\pard inner\par}}{\shprslt{\*\do{\dptxbxtext\pard inner\par}}}}\par}}"
        + @"{\shprslt{\*\do{\dptxbxtext\pard outer{\shp{\*\shpinst{\shptxt\pard inner\par}}{\shprslt{\*\do{\dptxbxtext\pard inner\par}}}}\par}}}} b\par", "aouterinner| b")]
    [InlineData(@"\pard a{\shp{\*\shpinst{\shptxt\pard box\par}}{\shprslt\pard box\par}} b\par", "abox| b")] // plain text in it, not skipped by a \*
    [InlineData(@"\pard a{\shpgrp{\*\shpinst{\shp{\*\shpinst{\shptxt\pard one\par}}}{\shp{\*\shpinst{\sp{\sn shapeType}{\sv 1}}}}}{\shprslt one\par}} b\par", "aone| b")] // the group's, whatever its last shape is
    [InlineData(@"\pard a{\shp{\*\shpinst{\shptxt\trowd\cellx900\pard\intbl T\cell\row\pard box\par}}{\shprslt\pard box\par}} b\par", "a|(T)|box| b")]
    [InlineData(@"\pard a{\shp{\*\shpinst{\shptxt\pard " + Png + @"\par}}{\shprslt\pard " + Png + @"\par}} b\par", "a|[picture]| b")]
    [InlineData(@"\pard a{\shp{\*\shpinst{\sp{\sn shapeType}{\sv 1}}}{\shprslt instead\par}} b\par", "ainstead| b")] // control: nothing came of the shape
    [InlineData(@"\pard {\shp{\*\shpinst{\shptxt\pard one\par}}}{\shp{\*\shpinst{\sp{\sn shapeType}{\sv 1}}}{\shprslt two\par}}\par", "one|two")] // control: each for itself
    [InlineData(@"\pard {\shp{\*\shpinst{\shptxt\pard one\par}}}{\shpgrp{\*\shpinst{\sp{\sn shapeType}{\sv 1}}}{\shprslt two\par}}\par", "one|two")] // and a group
    public void AShapesFallback_IsReadOnlyWhenTheShapeGaveNothing(string body, string want) => Assert.Equal(want, Rtf(body));

    // ---- RTF: a field in a link ----------------------------------------------------------------------------

    private static string Links(string body) => string.Concat(Runs(RtfDocumentFormatter.Parse(@"{\rtf1\ansi" + body + "}").Blocks)
        .Select(r => $"[{r.Text}{(r.NavigateUri is { } u ? "@" + u : "")}{((r.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) == true) ? "_" : "")}]"));

    private static string Link(string address, string result) => @"{\field{\*\fldinst{HYPERLINK """ + address + @"""}}{\fldrslt " + result + "}}";

    [AvaloniaTheory]
    [InlineData(@"{\field{\*\fldinst DATE}{\fldrslt {\b today}}}", "[a@http://x/][today@http://x/][c@http://x/][d]")]
    [InlineData(@"{\field{\*\fldinst{REF \\h bm}}{\fldrslt {\b b}{\field{\*\fldinst PAGE}{\fldrslt {\i 3}}}}}", "[a@http://x/][b@http://x/][3@http://x/][c@http://x/][d]")]
    [InlineData(@"{\field{\*\fldinst{HYPERLINK ""http://y/""}}{\fldrslt {\b b}}}", "[a@http://x/][b@http://y/][c@http://x/][d]")] // control: a link of its own
    [InlineData(@"{\field{\*\fldinst SYMBOL 169}{\fldrslt {\b }}}", "[a@http://x/][©@http://x/][c@http://x/][d]")]
    public void AFieldInALink_IsPartOfTheLink(string inner, string want)
        => Assert.Equal(want, Links(@"\pard " + Link("http://x/", "{a}" + inner + "{c}") + @"{d}\par"));

    [AvaloniaFact]
    public void ALinkWithoutAnUnderline_KeepsThatPastAFieldInIt()
    {
        string mark = @"{\*\arnoul}", date = @"{\field{\*\fldinst DATE}{\fldrslt {\ul\b b}}}";
        Assert.Equal("[a@http://x/][b@http://x/][c@http://x/][d_]", Links(@"\pard " + Link("http://x/", mark + @"{\ul a}" + date + @"{\ul c}") + @"{\ul d}\par"));
        Assert.Equal("[a@http://x/_][b@http://y/][c@http://x/_]", Links(@"\pard " + Link("http://x/", @"{\ul a}" + Link("http://y/", mark + @"{\ul b}") + @"{\ul c}") + @"\par")); // each link's own
        Assert.Equal("[a@http://x/][b@http://x/_]", Links(@"\pard " + Link("http://x/", mark + @"{\ul a}") + Link("http://x/", @"{\ul b}") + @"\par"));
    }

    // ---- RTF: column widths --------------------------------------------------------------------------------

    private static TableBlock Table(params double[] widths)
    {
        var t = new TableBlock(2, widths.Length);
        t.ColumnWidths.Clear();
        t.ColumnWidths.AddRange(widths);
        return t;
    }

    private static FlowDocument Doc(params Block[] blocks)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in blocks) { b.Parent = d; d.Blocks.Add(b); }
        return d;
    }

    // The widths went out rounded to a twip, each edge from the sum of them. The same mark as AvaloniaRichEditor's.
    [AvaloniaFact]
    public void ColumnWidths_ComeBackAsTheyWere()
    {
        double[] outer = [100.7, 33.333333333333336, 250], merged = [80.123456789, 0.5, 70.01], inner = [41.3, 12.9], turned = [12.9, 41.3], inline = [60.45];
        var top = Table(outer);
        top.Cells[0][0].Blocks.Add(Table(inner));
        top.Cells[1][2].Blocks.Clear();
        top.Cells[1][2].Blocks.Add(Table(turned));
        var second = Table(merged);
        second.MergeCells(0, 0, 0, 1);
        second.Indent = 20;
        var line = new Paragraph();
        line.Inlines.Add(new Run { Text = "x" });
        line.Inlines.Add(new InlineTable { Table = Table(inline) });
        var doc = Doc(top, line, second);
        for (int i = 0; i < 2; i++)
        {
            doc = RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(doc));
            var tables = doc.Blocks.OfType<TableBlock>().ToList();
            Assert.Equal(new[] { outer, merged }, tables.Select(t => t.ColumnWidths.ToArray()));
            Assert.Equal(new[] { inner, turned }, new[] { tables[0].Cells[0][0], tables[0].Cells[1][2] }.Select(c => c.Blocks.OfType<TableBlock>().Single().ColumnWidths.ToArray()));
            Assert.Equal(inline, doc.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineTable>().Single().Table.ColumnWidths.ToArray());
        }
        Assert.DoesNotContain(@"\arcw", RtfDocumentFormatter.Write(Doc(Table(100, 2 / 15.0, 33.4)))); // what twips can say
    }

    // The grid is what the file is laid out by: widths that are not its own (a column another program added) are not taken.
    [AvaloniaTheory]
    [InlineData("100.7 50", 100.66666666666667)] // of two columns
    [InlineData("180.7", 100.66666666666667)] // of a table drawn wider
    [InlineData("NaN", 100.66666666666667), InlineData("1e999", 100.66666666666667), InlineData("", 100.66666666666667), InlineData("x", 100.66666666666667)]
    [InlineData("100.7", 100.7)] // control
    public void ExactWidths_ThatAreNotTheGrids_AreNotTaken(string widths, double width)
    {
        var doc = RtfDocumentFormatter.Parse(@"{\rtf1\ansi\trowd\cellx1510\pard\intbl {\*\arcw " + widths + @"}a\cell\row\pard b\par\trowd\cellx1510\pard\intbl c\cell\row}");
        Assert.Equal(new[] { width, 100.66666666666667 }, doc.Blocks.OfType<TableBlock>().Select(t => t.ColumnWidths.Single()).ToArray());
        Assert.Equal("(a)|b|(c)", Text(doc));
    }

    // ---- HTML: rows and text where a table has no place for them -------------------------------------------

    [AvaloniaTheory]
    [InlineData("<table><tr><td>a<div><tr><td>b</td></tr></div>c</td></tr></table>", "(a/c,b)")]
    [InlineData("<tr><td>a<div><tr><td>b</td></tr></div>c</td></tr>", "(a/c,b)")]
    [InlineData("<tr><td><b><tr><td>a<p><tr><td>b</td></tr></p></td></tr></b></td></tr>", "(,a,b)")] // in order, however deep
    [InlineData("<table><caption>over<div><tr><td>a</td></tr></div></caption><tr><td>b</td></tr></table>", "over|(a,b)")]
    [InlineData("<table><tr><td>a<table><tr><td>b</td></tr></table></td></tr></table>", "(a/(b))")] // control: a table of its own
    [InlineData("<table><tr><td>a</td></tr>note</table>", "note|(a)")] // where a browser shows it
    [InlineData("<table><tr>x<td>a</td><p>y</p></tr><tbody>z</tbody></table>", "x|y|z|(a)")]
    [InlineData("<table>alone</table>", "alone")]
    [InlineData("<table><td>a</td><td>b</td></table>", "a|b")]
    [InlineData("<table><tr><td>a</td></tr><div>in<table>x<tr><td>b</td></tr></table></div></table>", "inx|(b)|(a)")]
    [InlineData("<table><caption>c</caption><caption>d</caption><tr><td>a</td></tr></table>", "d|c|(a)")]
    [InlineData("<table>\n<form>\n<tr><td>a</td></tr>\n</form>\n<script>var x;</script></table>", "(a)")] // control: nothing to show
    [InlineData("<table><caption>c</caption><colgroup><col width=\"50\"></colgroup><thead><tr><th>h</th></tr></thead><tbody><tr><td>a</td></tr></tbody></table>", "c|(h,a)")]
    [InlineData("<table><tr style=\"display:none\">x<td>a</td></tr><tr><td>b</td></tr></table>", "(b)")] // hidden there is hidden
    public void TextOfATable_IsReadOnce(string html, string want) => Assert.Equal(want, Html(html));

    // Every word of any markup, however wrong, comes in, and comes in once.
    [AvaloniaFact]
    public void EveryWordOfTangledTables_ComesInOnce()
    {
        string[] around = ["div", "p", "span", "b", "li", "ul", "blockquote", "td", "th", "table", "tbody", "font", "center", "pre", "h2", "section", "a", "caption"];
        for (int seed = 0; seed < 1500; seed++)
        {
            var random = new Random(seed);
            int words = 0;
            var sb = new StringBuilder();
            void Fill(int depth)
            {
                for (int n = random.Next(1, 4); n > 0; n--)
                {
                    double r = random.NextDouble();
                    if (depth > 7 || r < .3) sb.Append(" w").Append(++words).Append("x ");
                    else if (r < .6) { sb.Append("<tr><td>"); Fill(depth + 1); sb.Append("</td></tr>"); }
                    else
                    {
                        string tag = around[random.Next(around.Length)];
                        sb.Append('<').Append(tag).Append('>');
                        Fill(depth + 1);
                        if (random.Next(8) > 0) sb.Append("</").Append(tag).Append('>');
                    }
                }
            }
            Fill(0);
            string text = Html(sb.ToString());
            for (int w = 1; w <= words; w++)
            {
                int at = text.IndexOf($"w{w}x", StringComparison.Ordinal);
                Assert.True(at >= 0, $"seed {seed}: w{w}x is gone from {sb}");
                Assert.True(text.IndexOf($"w{w}x", at + 1, StringComparison.Ordinal) < 0, $"seed {seed}: w{w}x came twice from {sb}");
            }
        }
    }

    // ---- HTML: what an outer block says of its text ---------------------------------------------------------

    private static string Look(string html) => string.Join(" ", Runs(HtmlDocumentFormatter.ParseHtml(html).Blocks).Where(r => !string.IsNullOrWhiteSpace(r.Text))
        .Select(r => $"{r.Text!.Trim()}:{r.FontFamily}/{r.FontSize}/{((r.Foreground as ISolidColorBrush)?.Color is { } c ? $"{c.R:x2}{c.G:x2}{c.B:x2}" : "")}{((int)r.FontWeight >= 600 ? "/b" : "")}"));

    private const string Outer = "<div style=\"font-family:Georgia;font-size:20px;color:#ff0000\">";

    [AvaloniaTheory]
    [InlineData("<p>a</p>", "a:Georgia/15/ff0000"), InlineData("<div>a</div>", "a:Georgia/15/ff0000"), InlineData("<p>a</p>b", "a:Georgia/15/ff0000 b:Georgia/15/ff0000")]
    [InlineData("<section><article><p>a</p></article></section>", "a:Georgia/15/ff0000")] // however far in
    [InlineData("<ul><li>a<ol><li>b</li></ol></li><li><p>c</p><table><tr><td>d</td></tr></table></li></ul>", "a:Georgia/15/ff0000 b:Georgia/15/ff0000 c:Georgia/15/ff0000 d:Georgia/15/ff0000")]
    [InlineData("<table><tr><th>a</th><td><p>b</p></td></tr></table>", "a:Georgia/15/ff0000/b b:Georgia/15/ff0000")]
    [InlineData("<blockquote><p>a</p></blockquote>", "a:Georgia/15/ff0000"), InlineData("<h1>a</h1>", "a:Georgia/20/ff0000/b")] // a heading has a size of its own
    [InlineData("<pre><div>a</div></pre>", "a:Courier New/15/ff0000")]
    [InlineData("<p style=\"font-family:Arial;font-size:12px;color:#0000ff\">a</p><p>b</p>", "a:Arial/9/0000ff b:Georgia/15/ff0000")] // its own first
    [InlineData("<div style=\"font-size:50%\"><p>a</p></div>", "a:Georgia/7.5/ff0000")] // of the size around it
    [InlineData("<div style=\"font-weight:bold\"><p>a</p><p style=\"font-weight:normal\">b</p></div>", "a:Georgia/15/ff0000/b b:Georgia/15/ff0000")]
    public void AnOuterBlocksFont_IsThatOfTheBlocksInIt(string inside, string want)
    {
        Assert.Equal(want, Look(Outer + inside + "</div>"));
        Assert.Equal(want + " z:/10/", Look(Outer + inside + "</div><p>z</p>")); // and of no others
    }

    [AvaloniaTheory]
    [InlineData("<table style=\"color:#ff0000\"><tbody style=\"font-size:20px\"><tr style=\"font-family:Georgia\"><td>a</td></tr></tbody><tr><td>b</td></tr></table>", "a:Georgia/15/ff0000 b:/10/ff0000")]
    [InlineData("<html><body style=\"font-family:Georgia\"><p>a</p></body></html>", "a:Georgia/10/")]
    [InlineData("<ul style=\"color:#ff0000\"><li>a<ul style=\"font-size:20px\"><li>b</li></ul></li></ul>", "a:/10/ff0000 b:/15/ff0000")]
    [InlineData("<ul><li style=\"color:#ff0000\">a<ul><li>b</li></ul></li><li>c</li></ul>", "a:/10/ff0000 b:/10/ff0000 c:/10/")]
    [InlineData("<ul style=\"color:#ff0000\">a<li>b</li></ul>", "a:/10/ff0000 b:/10/ff0000")]
    [InlineData("<ul><b><li>a</li></b><li>b</li></ul>", "a:/10//b b:/10/")]
    [InlineData("<table style=\"color:#ff0000\"><caption>a</caption><tr><td>b</td></tr></table>", "a:/10/ff0000 b:/10/ff0000")]
    [InlineData("<div data-are-base=\"1\" style=\"font-family:'Georgia';font-size:12pt\"><p>a</p></div>", "a:/10/")] // ours, and for other programs
    public void TablesListsAndThePage_HandTheirsDownToo(string html, string want) => Assert.Equal(want, Look(html));

    // The caption of a table in an aligned cell is aligned with the cell.
    [AvaloniaTheory]
    [InlineData("<table><tr><td style=\"text-align:right\"><table><caption>c</caption><tr><td>a</td></tr></table></td></tr></table>", TextAlignment.Right)]
    [InlineData("<table><caption>c</caption><tr><td>a</td></tr></table>", TextAlignment.Left)]
    public void ACaption_IsAlignedAsTheCellItsTableIsIn(string html, TextAlignment want)
    {
        IEnumerable<Paragraph> In(IEnumerable<Block> blocks) => blocks.SelectMany(b => b is TableBlock t ? t.LogicalCells().SelectMany(c => In(c.cell.Blocks)) : b is Paragraph p ? [p] : Array.Empty<Paragraph>());
        Assert.Equal(want, In(HtmlDocumentFormatter.ParseHtml(html).Blocks).Single(p => p.Inlines is [Run { Text: "c" }]).TextAlignment);
    }

    // VS Code names the font once, around all the lines, and the colours on each piece.
    [AvaloniaFact]
    public void CodeFromVsCode_ComesInWithItsFontAndBackground()
    {
        const string html = "<html><body><!--StartFragment--><div style=\"color: #cccccc;background-color: #1f1f1f;font-family: Consolas, 'Courier New', monospace;font-weight: normal;font-size: 14px;line-height: 19px;white-space: pre;\">"
            + "<div><span style=\"color: #569cd6;\">const</span><span style=\"color: #cccccc;\"> x</span></div><br><div>y</div></div><!--EndFragment--></body></html>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        Assert.Equal("const:Consolas/10.5/569cd6 x:Consolas/10.5/cccccc y:Consolas/10.5/cccccc", Look(html));
        Assert.Equal(3, doc.Blocks.Count);
        Assert.All(doc.Blocks.Cast<Paragraph>(), p => Assert.Equal(0x1f, ((ISolidColorBrush)p.Background!).Color.R));
    }

    private static string Fills(string html) => string.Join(" ", HtmlDocumentFormatter.ParseHtml(html).Blocks.Select(b => b switch
    {
        Paragraph p => Text(p) + ":" + Hex(p.Background),
        TableBlock t => "(" + string.Join(",", t.LogicalCells().Select(c => Hex(c.cell.Background) + ":" + string.Join("/", c.cell.Blocks.OfType<Paragraph>().Select(p => Text(p) + ":" + Hex(p.Background))))) + ")",
        _ => "",
    }));
    private static string Hex(IBrush? c) => (c as ISolidColorBrush)?.Color is { } v ? $"{v.R:x2}{v.G:x2}{v.B:x2}" : "";

    // White text on a dark box: one without the other could not be read.
    [AvaloniaTheory]
    [InlineData("<div style=\"color:#fff;background:#102030\"><p>a</p><p style=\"background:#405060\">b</p><ul><li>c</li></ul>d</div><p>e</p>", "a:102030 b:405060 c:102030 d:102030 e:")]
    [InlineData("<div style=\"background:#102030\"><p style=\"color:#fff\">a</p><p>b</p></div>", "a:102030 b:")] // the box alone: its text's colour is not known here
    [InlineData("<table style=\"color:#fff;background:#102030\"><tr><td>a</td><td style=\"background:#405060\"><p>b</p></td></tr><tr style=\"background:#708090\"><td>c</td></tr></table>", "(102030:a:,405060:b:,708090:c:,::)")]
    [InlineData("<div style=\"color:#fff;background:#102030\"><table><tr><td><p>a</p></td></tr></table></div>", "(102030:a:)")]
    [InlineData("<div style=\"color:#fff;background:transparent\"><p>a</p></div>", "a:")]
    public void TheBoxAroundColouredText_ComesWithIt(string html, string want) => Assert.Equal(want, Fills(html));

    // An empty run stands in front of a table that begins its line, once it has been through RTF. It holds no character, and
    // there is never more than the one: left so.
    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("after")]
    public void TheEmptyRunBeforeATableInALine_DoesNotAddUp(string after)
    {
        var table = new TableBlock(1, 2);
        ((Run)table.Cells[0][0].Para.Inlines[0]).Text = "x";
        var p = new Paragraph { Inlines = { new InlineTable { Table = table } } };
        if (after != "") p.Inlines.Add(new Run { Text = after });
        var doc = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = "a" } } }, p, new Paragraph { Inlines = { new Run { Text = "b" } } } } };
        for (int trip = 0; trip < 4; trip++)
        {
            doc = RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(doc));
            Assert.Equal(3, doc.Blocks.Count);
            var line = (Paragraph)doc.Blocks[1];
            Assert.Single(line.Inlines.OfType<InlineTable>());
            Assert.InRange(line.Inlines.OfType<Run>().Count(r => string.IsNullOrEmpty(r.Text)), 0, 1);
            Assert.Equal(after, string.Concat(line.Inlines.OfType<Run>().Select(r => r.Text)));
        }
    }
}
