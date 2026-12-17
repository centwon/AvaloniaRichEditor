using System.Linq;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// item 5: list marker styles. The bullet glyph / number format is a paragraph property (ListMarker)
// rendered by ListMarkerText; the number formats reuse ToAlpha/ToRoman.
public class ListMarkerTests
{
    [Theory]
    [InlineData(ListMarkerStyle.Default, "•")]
    [InlineData(ListMarkerStyle.Disc, "•")]
    [InlineData(ListMarkerStyle.Circle, "◦")]
    [InlineData(ListMarkerStyle.Square, "▪")]
    [InlineData(ListMarkerStyle.Dash, "–")]
    public void BulletGlyphs(ListMarkerStyle style, string expected)
        => Assert.Equal(expected, RichEditor.ListMarkerText(ListKind.Bullet, style, 1));

    [Theory]
    [InlineData(ListMarkerStyle.Default, 3, "3.")]
    [InlineData(ListMarkerStyle.Decimal, 3, "3.")]
    [InlineData(ListMarkerStyle.DecimalParen, 3, "3)")]
    [InlineData(ListMarkerStyle.LowerAlpha, 3, "c)")]
    [InlineData(ListMarkerStyle.UpperAlpha, 3, "C)")]
    [InlineData(ListMarkerStyle.LowerRoman, 4, "iv)")]
    public void NumberFormats(ListMarkerStyle style, int num, string expected)
        => Assert.Equal(expected, RichEditor.ListMarkerText(ListKind.Ordered, style, num));

    [Theory]
    [InlineData(1, "a")]
    [InlineData(26, "z")]
    [InlineData(27, "aa")]
    public void Alpha(int n, string expected) => Assert.Equal(expected, RichEditor.ToAlpha(n, false));

    [Theory]
    [InlineData(1, "i")]
    [InlineData(9, "ix")]
    [InlineData(14, "xiv")]
    public void Roman(int n, string expected) => Assert.Equal(expected, RichEditor.ToRoman(n));

    [Fact]
    public void RoundTrip_PreservesListMarker()
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph { ListType = ListKind.Ordered, ListMarker = ListMarkerStyle.LowerRoman, Inlines = { new Run { Text = "x" } } });
        doc.Blocks.Add(new Paragraph { ListType = ListKind.Bullet, Inlines = { new Run { Text = "y" } } }); // Default

        var doc2 = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(doc));
        Assert.Equal(ListMarkerStyle.LowerRoman, Assert.IsType<Paragraph>(doc2.Blocks[0]).ListMarker);
        Assert.Equal(ListMarkerStyle.Default, Assert.IsType<Paragraph>(doc2.Blocks[1]).ListMarker);
    }

    [Fact]
    public void Html_RoundTripsBulletAndNumberStyle()
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph { ListType = ListKind.Bullet, ListMarker = ListMarkerStyle.Square, Inlines = { new Run { Text = "b" } } });
        var ordered = new FlowDocument();
        ordered.Blocks.Add(new Paragraph { ListType = ListKind.Ordered, ListMarker = ListMarkerStyle.LowerAlpha, Inlines = { new Run { Text = "n" } } });

        var bulletBack = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(doc));
        var numberBack = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(ordered));

        Assert.Equal(ListMarkerStyle.Square, bulletBack.Blocks.OfType<Paragraph>().First().ListMarker);
        Assert.Equal(ListMarkerStyle.LowerAlpha, numberBack.Blocks.OfType<Paragraph>().First().ListMarker);
    }

    // Two adjacent items at the same level and of the same kind but with DIFFERENT number shapes ("a)" then
    // "1.") went out inside ONE <ol style="list-style-type:lower-alpha">: the writer reopened a list only when
    // the level or the kind changed, so the second item's own shape was never written and it came back as the
    // first one's. Found by the WinUI port's fuzz (seed 13779 at 20000 seeds, 2026-12-17), where a blank
    // paragraph between them hid it on the first trip and the round trip dropped that blank, so the second
    // trip changed the shape. The same writer serves table cells, so both are checked.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Html_AdjacentItemsWithDifferentMarkers_KeepEachMarker(bool inCell)
    {
        var doc = new FlowDocument();
        System.Collections.Generic.IList<Block> blocks = doc.Blocks;
        if (inCell)
        {
            var tb = new TableBlock(1, 1);
            doc.Blocks.Add(tb);
            blocks = tb.Cells[0][0].Blocks;
            blocks.Clear();
        }
        Paragraph Item(string text, ListMarkerStyle marker) =>
            new Paragraph { ListType = ListKind.Ordered, ListLevel = 1, ListMarker = marker, Inlines = { new Run { Text = text } } };
        blocks.Add(Item("a", ListMarkerStyle.LowerAlpha));
        blocks.Add(Item("b", ListMarkerStyle.Default));
        blocks.Add(Item("c", ListMarkerStyle.LowerRoman));

        static System.Collections.Generic.List<ListMarkerStyle> Markers(FlowDocument d) =>
            d.Blocks.OfType<Paragraph>()
             .Concat(d.Blocks.OfType<TableBlock>().SelectMany(t => t.LogicalCells()).SelectMany(x => x.cell.Blocks.OfType<Paragraph>()))
             .Where(p => p.IsListItem).Select(p => p.ListMarker).ToList();

        var once = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(doc));
        var twice = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(once));
        var expected = new System.Collections.Generic.List<ListMarkerStyle> { ListMarkerStyle.LowerAlpha, ListMarkerStyle.Default, ListMarkerStyle.LowerRoman };
        Assert.Equal(expected, Markers(once));
        Assert.Equal(expected, Markers(twice));
    }
}
