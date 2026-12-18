using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>A tab character in a run (pasted, inserted by a host, loaded from JSON or RTF) came back from HTML as a
/// space: HTML collapses it with the other whitespace. It goes out in a <c>white-space:pre</c> span, which a browser
/// renders as a tab, and the reader keeps the text of such a span as it is.</summary>
public class HtmlTabRoundTripTests
{
    private static string Trip(FlowDocument doc, out FlowDocument back)
    {
        string html = HtmlDocumentFormatter.ToHtml(doc);
        back = HtmlDocumentFormatter.ParseHtml(html);
        return html;
    }

    [AvaloniaTheory]
    [InlineData("a\tb")]
    [InlineData("\ta")]
    [InlineData("a\t")]
    [InlineData("\t")]
    [InlineData("a\t\tb")]
    [InlineData("a \tb")]
    [InlineData("a\t b")]
    [InlineData("a\t\nb")]
    [InlineData("a\n\tb")]
    [InlineData("가\t나 다")]
    public void ATab_SurvivesTwoHtmlRoundTrips(string text)
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = text }));
        Trip(doc, out var once);
        Trip(once, out var twice);
        Assert.Equal(text, once.Blocks.OfType<Paragraph>().Single().Text());
        Assert.Equal(text, twice.Blocks.OfType<Paragraph>().Single().Text());
    }

    [AvaloniaFact]
    public void ATab_BetweenRunsOfDifferentFormat_Survives()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(
            new Run { Text = "a", FontSize = 8 }, new Run { Text = "\t" }, new Run { Text = "b", FontFamily = "Arial" }));
        Trip(doc, out var once);
        Trip(once, out var twice);
        Assert.Equal("a\tb", once.Blocks.OfType<Paragraph>().Single().Text());
        Assert.Equal("a\tb", twice.Blocks.OfType<Paragraph>().Single().Text());
    }

    [AvaloniaFact]
    public void ATab_InATableCell_Survives()
    {
        var tb = new TableBlock(1, 1);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "x\ty";
        var doc = TestHelpers.Doc(new Paragraph(), tb, new Paragraph());
        Trip(doc, out var once);
        Assert.Equal("x\ty", once.Blocks.OfType<TableBlock>().Single().Cells[0][0].Para.Text());
    }

    // The bytes are the interchange contract with the WinUI port.
    [AvaloniaFact]
    public void ATab_IsWrittenAsAPreSpan()
    {
        string html = Trip(TestHelpers.Doc(TestHelpers.Para(new Run { Text = "a\tb" })), out _);
        Assert.Contains("a<span style=\"white-space:pre\">&#9;</span>b", html);
    }

    // Text without a tab goes out as before.
    [AvaloniaFact]
    public void TextWithoutATab_HasNoPreSpan()
    {
        string html = Trip(TestHelpers.Doc(TestHelpers.Para(new Run { Text = "a  b \n c" })), out _);
        Assert.DoesNotContain("white-space", html);
    }

    // Outside a pre span a tab is what HTML says it is: collapsible whitespace, a pretty-printer's indentation.
    [AvaloniaTheory]
    [InlineData("<p>a\tb</p>", "a b")]
    [InlineData("<p>a&#9;b</p>", "a b")]
    [InlineData("<p>\n\t\ta\n\t</p>", "a")]
    public void ATabOutsideAPreSpan_StaysCollapsibleWhitespace(string html, string expected)
        => Assert.Equal(expected, HtmlDocumentFormatter.ParseHtml(html).Blocks.OfType<Paragraph>().Single().Text().Trim());

    [AvaloniaTheory]
    [InlineData("<p>a<span style=\"white-space:pre\">\t</span>b</p>")]
    [InlineData("<p>a<span style=\"white-space: pre-wrap\">&#9;</span>b</p>")]
    [InlineData("<p>a<span style='mso-tab-count:1;white-space:pre'>\t</span>b</p>")]
    public void AForeignPreSpan_KeepsItsTab(string html)
        => Assert.Equal("a\tb", HtmlDocumentFormatter.ParseHtml(html).Blocks.OfType<Paragraph>().Single().Text());
}
