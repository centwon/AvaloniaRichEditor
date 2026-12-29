using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of 2026-12-25: what a file may cost stays in proportion to its size. In a file of their own because the inputs say
// how it did not. The limits are far over what the reader takes now and far under what it took.
public class Audit20261225LimitsTests
{
    private static string Repeat(string s, int times) => new StringBuilder(s.Length * times).Insert(0, s, times).ToString();

    private static T Within<T>(double seconds, Func<T> read)
    {
        var watch = Stopwatch.StartNew();
        var result = read();
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, seconds);
        return result;
    }

    private static Run FirstRun(string html) => HtmlDocumentFormatter.ParseHtml(html).Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First();

    [AvaloniaFact]
    public void ALongStyle_IsReadInOneGo()
    {
        string style = Repeat("text-decoration", 300_000);
        var run = Within(8, () => FirstRun($"<p><span style=\"{style};font-style:italic\">x</span></p>"));
        Assert.Equal(("x", Avalonia.Media.FontStyle.Italic), (run.Text, run.FontStyle));
        Assert.False(RunDecorations.Has(run.TextDecorations, Avalonia.Media.TextDecorationLocation.Underline));
    }

    // Which declarations name a line, as before.
    [AvaloniaTheory]
    [InlineData("text-decoration:underline", true, false)]
    [InlineData("color:red; text-decoration : line-through ;x:y", false, true)]
    [InlineData("TEXT-DECORATION-LINE:Underline Line-Through", true, true)]
    [InlineData("text-decoration:none;text-decoration:underline", true, false)]
    [InlineData("text-decoration:none;x:underline", false, false)]
    [InlineData("mso-text-decoration:underline", false, false)]
    [InlineData("text-underline:single", false, false)]
    public void ATextDecoration_IsRead(string style, bool underline, bool strike)
    {
        var run = FirstRun($"<p><span style=\"{style}\">x</span></p>");
        Assert.Equal((underline, strike), (RunDecorations.Has(run.TextDecorations, Avalonia.Media.TextDecorationLocation.Underline),
            RunDecorations.Has(run.TextDecorations, Avalonia.Media.TextDecorationLocation.Strikethrough)));
    }

    // One element's style, and many things in the element.
    [AvaloniaTheory]
    [InlineData("a paragraph")]
    [InlineData("a span")]
    [InlineData("a row")]
    public void ALongStyle_IsReadOnce(string of)
    {
        string style = Repeat(of == "a span" ? "white-space;" : "a:b;", of == "a span" ? 25_000 : 150_000);
        const string picture = "a<img data-are-block=1 width=99 height=99 src='data:image/png;base64,"
            + "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=='>";
        string html = of switch
        {
            "a paragraph" => $"<p style=\"{style}text-align:center\">{Repeat(picture, 4_000)}</p>",
            "a span" => $"<p><span style=\"{style}white-space:pre\">{Repeat("a  b<b>c</b>", 20_000)}</span></p>",
            _ => $"<table>{Repeat($"<tr style=\"{style}text-align:center\">{Repeat("<td>a</td>", 1_000)}</tr>", 2)}</table>",
        };
        var doc = Within(12, () => HtmlDocumentFormatter.ParseHtml(html));
        if (of == "a paragraph")
            Assert.All(doc.Blocks.OfType<Paragraph>(), p => Assert.Equal(Avalonia.Media.TextAlignment.Center, p.TextAlignment));
        else if (of == "a span") Assert.StartsWith("a  b", ((Run)((Paragraph)doc.Blocks[0]).Inlines[0]).Text);
        else Assert.Equal(Avalonia.Media.TextAlignment.Center, doc.Blocks.OfType<TableBlock>().Single().Cells[1][999].Para.TextAlignment);
    }

    [AvaloniaFact]
    public void MergesOverMerges_ArePlacedInOneGo()
    {
        var html = new StringBuilder("<table>");
        for (int r = 0; r < 990; r++) html.Append($"<tr><td colspan={998 - r}><td colspan=1000 rowspan=100000>");
        Within(20, () => HtmlDocumentFormatter.ParseHtml(html.Append(Repeat("<tr>", 12_000)).Append("</table>").ToString()));
    }

    // Where the cells of overlapping merges stand, as before.
    [AvaloniaFact]
    public void MergedCells_StandWhereTheyDid()
    {
        const string html = "<table><tr><td rowspan=3>a<td colspan=2>b<td>c<tr><td>d<td rowspan=2 colspan=2>e<tr><td>f<tr><td colspan=3>g<td>h</table>";
        var table = HtmlDocumentFormatter.ParseHtml(html).Blocks.OfType<TableBlock>().Single();
        Assert.Equal("a0,0 1x3|b0,1 2x1|c0,3 1x1|d1,1 1x1|e1,2 2x2|f2,1 1x1|g3,0 3x1|h3,3 1x1", string.Join("|", table.LogicalCells().Select(x =>
            $"{((Run)x.cell.Para.Inlines[0]).Text}{x.r},{x.c} {table.SpanOf(x.r, x.c).cs}x{table.SpanOf(x.r, x.c).rs}")));
    }

    [AvaloniaFact]
    public void AFooterOfManyPageCounts_IsReadInOneGo()
    {
        string rtf = @"{\rtf1\ansi{\footer\pard {\field{\*\fldinst PAGE}{\fldrslt 1}}"
            + Repeat(@"abcd{\field{\*\fldinst NUMPAGES}{\fldrslt 1}}", 60_000) + @"\par}\pard a\par}";
        Assert.StartsWith("abcdabcd", Within(8, () => RtfDocumentFormatter.Parse(rtf)).PageSetup!.Footer);
    }

    [AvaloniaFact]
    public void ALineOfManyRunsAfterAnInlineTable_IsReadInOneGo()
    {
        string rtf = @"{\rtf1\ansi\pard a\par{\*\arinline}\trowd\cellx3000\pard\intbl a\cell\row\pard\plain\pard "
            + Repeat(@"{\b a}{\i b}", 250_000) + @"\par}";
        var line = Within(12, () => RtfDocumentFormatter.Parse(rtf)).Blocks.OfType<Paragraph>().First();
        Assert.Equal(500_002, line.Inlines.Count);
        Assert.IsType<InlineTable>(line.Inlines[1]);
        Assert.All(line.Inlines.Skip(1), i => Assert.Same(line, i.Parent));
    }

    // The limit on a picture's pixels is on what decoding it takes, whatever its header is or says.
    [AvaloniaTheory]
    [InlineData("wbmp", 16, false)]
    [InlineData("wbmp", 12_000, true)]
    [InlineData("gif", 16, false)]
    [InlineData("gif", 12_000, true)]
    public void APicturesLimit_IsOnWhatIsDecoded(string format, int side, bool tooLarge)
    {
        byte[] bytes = format == "gif" ? Gif(side) : [0, 0, .. Varint(side), .. Varint(side), .. new byte[8]];
        Assert.Equal(tooLarge, ImageInfo.TooLargeToDecode(bytes));
        Assert.Equal(tooLarge, new ImageDisplayCache().Get(bytes, null, 20, 20) == null); // what the screen draws it from
        if (!tooLarge) return;
        var picture = new ImageBlock { Width = 50, Height = 40 };
        picture.SetImageData(bytes, "image/png");
        var ed = new RichEditor { Document = new FlowDocument() };
        ed.Document.Blocks.Add(picture);
        if (format == "wbmp") // the header of the other states a size, and that is the natural one
        {
            ed.ResetImageSize(picture);
            Assert.Equal((50.0, 40.0), (picture.Width, picture.Height));
        }
        Assert.ThrowsAny<Exception>(() => ImageInfo.Decode(bytes));
        string html = $"<p><img src=\"data:image/png;base64,{Convert.ToBase64String(bytes)}\"></p>";
        Assert.DoesNotContain(HtmlDocumentFormatter.ParseHtml(html).Blocks, b => b is ImageBlock || b is Paragraph { Inlines: var i } && i.Any(x => x is InlineImage));
    }

    // The parser's own time and stack went by how deep the page nests: every node it adds is announced to every element around
    // it, and closing the outermost one goes down through all of them.
    [AvaloniaTheory]
    [InlineData("<ul><li>", 20_000, "x")]
    [InlineData("<p><b>x", 10_000, "")]
    [InlineData("<table><tr><td>", 20_000, "x")]
    [InlineData("<div>", 20_000, "x</td></tr></table>", "<table><tr><td>")]
    [InlineData("<div>", 200_000, "x")]
    public void APageThatOnlyNests_IsReadByItsLength(string tags, int times, string end, string start = "")
    {
        string html = start + Repeat(tags, times) + end;
        var all = new List<Paragraph>();
        TextRange.CollectParagraphs(Within(5, () => HtmlDocumentFormatter.ParseHtml(html)).Blocks, all);
        int inTags = tags.EndsWith('x') ? times : 0, last = end.StartsWith('x') ? 1 : 0;
        Assert.Equal(inTags + last, all.SelectMany(p => p.Inlines.OfType<Run>()).Sum(r => r.Text!.Count(ch => ch == 'x')));
    }

    // Past the depth the parser goes to, the source still gives all of its text and nothing that is none.
    [AvaloniaTheory]
    [InlineData("<b>one</b> two", "one two")]
    [InlineData("one<!-- a > b <i>c</i> --> two", "one two")]
    [InlineData("one<script>if (a > b) x('<b>');</script><STYLE>p > b {}</STYLE> two", "one two")]
    [InlineData("one<select><option>x</select><title>y</title> two", "one two")]
    [InlineData("1 < 2 &amp; 3", "1 < 2 & 3")]
    [InlineData("one<br/>two<img src=\"a.png\"><meta name=x> three", "onetwo three")]
    [InlineData("one<", "one<")]
    [InlineData("one<script>x", "one")]
    [InlineData("one<!-- x", "one")]
    [InlineData("one<b", "one")]
    public void PastTheDepthTheParserGoesTo_TheTextIsKept(string rest, string text)
    {
        foreach (int depth in new[] { HtmlDocumentFormatter.MaxParseDepth - 1, HtmlDocumentFormatter.MaxParseDepth, HtmlDocumentFormatter.MaxParseDepth + 5 })
        {
            var p = Assert.IsType<Paragraph>(Assert.Single(HtmlDocumentFormatter.ParseHtml("<div>" + Repeat("<span>", depth - 1) + rest).Blocks));
            Assert.Equal(text, string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)));
        }
    }

    // And a page as long that does not nest is read as before, however many of its tags are left open.
    [AvaloniaTheory]
    [InlineData("<p>x")]
    [InlineData("<ul><li>x</ul>")]
    [InlineData("<div><b>x</div>")]
    public void APageAsLongThatDoesNotNest_KeepsItsParagraphs(string item)
        => Assert.Equal(3 * HtmlDocumentFormatter.MaxParseDepth, HtmlDocumentFormatter.ParseHtml(Repeat(item, 3 * HtmlDocumentFormatter.MaxParseDepth)).Blocks.OfType<Paragraph>().Count());

    // Tags that close in the wrong order: the parser looked through every one still open for each it closed.
    [AvaloniaTheory]
    [InlineData("<b><i>x</b></i>")]
    [InlineData("<p><b>x</p>")]
    public void TagsClosedInTheWrongOrder_AreReadByTheirNumber(string item)
        => Assert.NotEmpty(Within(6, () => HtmlDocumentFormatter.ParseHtml(Repeat(item, 50_000))).Blocks);

    private static IEnumerable<byte> Varint(int v) => v < 128 ? [(byte)v] : [(byte)(0x80 | v >> 7), (byte)(v & 0x7F)];

    // A screen of one pixel, and a frame of `side` by `side` on it.
    private static byte[] Gif(int side) =>
    [
        .. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255,
        0x2C, 0, 0, 0, 0, (byte)side, (byte)(side >> 8), (byte)side, (byte)(side >> 8), 0, 2, 2, 0x4C, 0x01, 0, 0x3B,
    ];
}
