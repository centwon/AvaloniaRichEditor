using System.Linq;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// RTF export (RtfDocumentFormatter.Write) verified by round-tripping through the existing parser:
// Write → Parse must preserve what the parser understands (text, bold/italic/underline/strike, size,
// colour, tables, images, Unicode). Paragraph-level properties the parser doesn't read (alignment,
// lists, headings, font family) are exported for external apps but intentionally not asserted here.
public class RtfRoundTripTests
{
    private static FlowDocument RoundTrip(FlowDocument doc)
        => RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(doc));

    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    [Fact]
    public void Write_ProducesValidRtf()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "hi" }));
        string rtf = RtfDocumentFormatter.Write(doc);
        Assert.StartsWith(@"{\rtf", rtf);
        Assert.True(RtfDocumentFormatter.LooksLikeRtf(rtf));
    }

    // Regression: an astral character (emoji) is written as two \u surrogate halves; the reader must
    // recombine them. ConvertFromUtf32 threw on each lone surrogate and dropped the character before.
    [Fact]
    public void RoundTrip_PreservesAstralUnicode()
    {
        string emoji = "A\U0001F600B"; // grinning face (surrogate pair)
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = emoji }));
        var p = RoundTrip(doc).Blocks.OfType<Paragraph>().First();
        Assert.Equal(emoji, Text(p));
    }

    // Line spacing: LineSpacing is HWP's ratio of the font size, \slmult Word's multiple of the natural
    // line (≈1.2 × the size), so \sl = ratio × 200. An unset paragraph states the default 160% for other
    // readers and carries {\*\arsl} so it comes back unset here. Two cycles, for the accumulating kind.
    [Fact]
    public void RoundTrip_LineSpacing_Ratio_Fixed_AndUnset()
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph { LineSpacing = 1.5, Inlines = { new Run { Text = "ratio" } } });
        doc.Blocks.Add(new Paragraph { LineHeight = 30, Inlines = { new Run { Text = "fixed" } } });
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "unset" } } });

        string rtf = RtfDocumentFormatter.Write(doc);
        Assert.Contains(@"\sl300\slmult1", rtf);        // 1.5 × 200
        Assert.Contains(@"\sl-450\slmult0", rtf);       // 30px × 15 twips, "exactly"
        Assert.Contains(@"\sl320\slmult1 ", rtf);
        Assert.Contains(@"{\*\arsl}\par", rtf);         // after the text: HangulLineSpacingTests.TheMarkForUnset_ComesLast

        var back = RoundTrip(RtfDocumentFormatter.Parse(rtf));
        var ps = back.Blocks.OfType<Paragraph>().ToList();
        Assert.Equal(1.5, ps[0].LineSpacing, 3);
        Assert.True(double.IsNaN(ps[0].LineHeight));
        Assert.Equal(30, ps[1].LineHeight, 1);
        Assert.True(double.IsNaN(ps[1].LineSpacing));
        Assert.True(double.IsNaN(ps[2].LineSpacing));
        Assert.True(double.IsNaN(ps[2].LineHeight));
        Assert.Equal("unset", Text(ps[2]));             // the tag adds no leading space
    }

    [Fact]
    public void RoundTrip_PreservesTextAndCharacterFormatting()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(
            new Run { Text = "plain " },
            new Run { Text = "bold", FontWeight = FontWeight.Bold },
            new Run { Text = "ital", FontStyle = FontStyle.Italic },
            new Run { Text = "big", FontSize = 24 }));

        var p = RoundTrip(doc).Blocks.OfType<Paragraph>().First();
        var runs = p.Inlines.OfType<Run>().ToList();

        Assert.Equal("plain bolditalbig", Text(p));
        Assert.Contains(runs, r => r.Text == "bold" && r.FontWeight == FontWeight.Bold);
        Assert.Contains(runs, r => r.Text == "ital" && r.FontStyle == FontStyle.Italic);
        Assert.Contains(runs, r => r.Text == "big" && r.FontSize == 24);
    }

    [Fact]
    public void RoundTrip_PreservesForegroundColour()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(
            new Run { Text = "red", Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x00, 0x00)) }));

        var p = RoundTrip(doc).Blocks.OfType<Paragraph>().First();
        var run = p.Inlines.OfType<Run>().Single(r => r.Text == "red");
        Assert.Equal(Color.FromRgb(0xFF, 0x00, 0x00), (run.Foreground as ISolidColorBrush)?.Color);
    }

    [Fact]
    public void RoundTrip_PreservesKoreanText()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "한글 텍스트 round-trip" }));
        var p = RoundTrip(doc).Blocks.OfType<Paragraph>().First();
        Assert.Equal("한글 텍스트 round-trip", Text(p));
    }

    [Fact]
    public void RoundTrip_PreservesTableGrid()
    {
        var tb = new TableBlock(2, 2);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "A1";
        ((Run)tb.Cells[0][1].Para.Inlines[0]).Text = "B1";
        ((Run)tb.Cells[1][0].Para.Inlines[0]).Text = "A2";
        var doc = new FlowDocument();
        doc.Blocks.Add(tb);

        var t = RoundTrip(doc).Blocks.OfType<TableBlock>().Single();
        Assert.Equal(2, t.Rows);
        Assert.Equal(2, t.Columns);
        Assert.Equal("A1", Text(t.Cells[0][0].Para));
        Assert.Equal("B1", Text(t.Cells[0][1].Para));
        Assert.Equal("A2", Text(t.Cells[1][0].Para));
    }

    [Fact]
    public void RoundTrip_PreservesImageBytes()
    {
        var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 }; // PNG magic + filler
        var ib = new ImageBlock { Width = 100, Height = 50 }; // >64 so it round-trips as a block image
        ib.SetImageData(bytes, "image/png");
        var doc = new FlowDocument();
        doc.Blocks.Add(ib);

        var img = RoundTrip(doc).Blocks.OfType<ImageBlock>().Single();
        Assert.Equal(bytes, img.RawBytes);
    }

    // A link is drawn underlined whatever its run says, so \ul goes out for the others and came back as the text's own: with the
    // link taken off, it stayed.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RoundTrip_ALinksUnderline_IsItsOwnOrNone(bool underline, bool strike)
    {
        static Run R(string text, bool ul, bool st, string? link) => new() { Text = text, TextDecorations = RunDecorations.Make(ul, st), NavigateUri = link };
        var doc = TestHelpers.Doc(TestHelpers.Para(R("a", true, false, null), R("link", underline, strike, "https://a.example/"), R("b", true, false, null),
            R("other", !underline, false, "https://b.example/")));
        Assert.Contains(@"{\ul" + (strike ? @"\strike" : "") + @"\fs20 link}", RtfDocumentFormatter.Write(doc)); // to other programs as it was
        for (int i = 0; i < 2; i++)
        {
            doc = RoundTrip(doc);
            Assert.Equal($"a:True,link:{underline},b:True,other:{!underline}", string.Join(",", ((Paragraph)doc.Blocks[0]).Inlines.OfType<Run>()
                .Select(r => r.Text + ":" + RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Underline))));
            Assert.Equal(strike, RunDecorations.Has(((Run)((Paragraph)doc.Blocks[0]).Inlines[1]).TextDecorations, TextDecorationLocation.Strikethrough));
        }
    }

    // A twip is a fifteenth of a pixel: a column dragged to 100.7 came back as 100.66666666666667.
    [Fact]
    public void RoundTrip_ColumnWidths_AreExact()
    {
        static TableBlock Table(params double[] widths)
        {
            var t = new TableBlock(2, widths.Length);
            t.ColumnWidths.Clear();
            t.ColumnWidths.AddRange(widths);
            return t;
        }
        double[] outer = { 100.7, 33.333333333333336, 250 }, merged = { 80.123456789, 0.5, 70.01 }, inner = { 41.3, 12.9 }, inline = { 60.45 };
        var top = Table(outer);
        top.Cells[0][0].Blocks.Add(Table(inner));
        top.Cells[1][2].Blocks.Clear();
        top.Cells[1][2].Blocks.Add(Table(inner.Reverse().ToArray()));
        var second = Table(merged);
        second.MergeCells(0, 0, 0, 1);
        second.Indent = 20;
        var doc = TestHelpers.Doc(top, TestHelpers.Para(new Run { Text = "x" }, new InlineTable { Table = Table(inline) }), second);
        for (int i = 0; i < 2; i++)
        {
            doc = RoundTrip(doc);
            var tables = doc.Blocks.OfType<TableBlock>().ToList();
            Assert.Equal(new[] { outer, merged }, tables.Select(t => t.ColumnWidths.ToArray()));
            Assert.Equal(new[] { inner, inner.Reverse().ToArray() }, new[] { tables[0].Cells[0][0], tables[0].Cells[1][2] }.Select(c => c.Blocks.OfType<TableBlock>().Single().ColumnWidths.ToArray()));
            Assert.Equal(inline, doc.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineTable>().Single().Table.ColumnWidths.ToArray());
        }
        Assert.DoesNotContain(@"\arcw", RtfDocumentFormatter.Write(TestHelpers.Doc(Table(100, 2 / 15.0, 33.4)))); // what twips can say
    }

    // The grid is what the file is laid out by: exact widths that are not its own (a column added by another program) are not taken.
    [Theory]
    [InlineData("100.7 50", 100.66666666666667)] // of two columns
    [InlineData("180.7", 100.66666666666667)] // of a table drawn wider
    [InlineData("NaN", 100.66666666666667)]
    [InlineData("1e999", 100.66666666666667)]
    [InlineData("", 100.66666666666667)]
    [InlineData("x", 100.66666666666667)]
    [InlineData("100.7", 100.7)] // control
    public void ExactColumnWidths_ThatAreNotTheGrids_AreNotTaken(string widths, double width)
    {
        var doc = RtfDocumentFormatter.Parse(@"{\rtf1\ansi\trowd\cellx1510\pard\intbl {\*\arcw " + widths + @"}a\cell\row\pard b\par\trowd\cellx1510\pard\intbl c\cell\row}");
        Assert.Equal(new[] { width, 100.66666666666667 }, doc.Blocks.OfType<TableBlock>().Select(t => t.ColumnWidths.Single()));
        Assert.Equal("a", Text(doc.Blocks.OfType<TableBlock>().First().Cells[0][0].Para));
    }
}
