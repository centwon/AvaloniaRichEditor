using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of 2026-12-25: what each test states was wrong when it was written.
// The rows marked "control" were right all along.
// Our own reader undoes our writer's mistakes, so what other programs need is asserted on the bytes.
public class Audit20261225RtfTests
{
    private static FlowDocument Doc(params Block[] blocks)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in blocks) d.Blocks.Add(b);
        return d;
    }

    private static IEnumerable<Paragraph> Paragraphs(string rtf)
        => RtfDocumentFormatter.Parse(rtf).Blocks.OfType<Paragraph>();

    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    // Word 16 reads \uN? in the font table as "바?" and shows the text in the theme's font; RichEdit (WordPad) puts the
    // names into the text. In the bytes of the font's own character set all three of Word, WPF and RichEdit read them.
    [AvaloniaFact]
    public void AHangulFontName_IsWrittenAsWordReadsIt()
    {
        var rtf = RtfDocumentFormatter.Write(Doc(new Paragraph { Inlines = { new Run { Text = "a", FontFamily = "바탕" } } }));
        var fonts = rtf[rtf.IndexOf(@"{\fonttbl")..rtf.IndexOf(@"{\colortbl")];
        Assert.DoesNotContain(@"\u-17388?", fonts);
        Assert.Contains(@"\fcharset129", fonts);
        Assert.Contains(@"\'b9\'d9\'c5\'c1", fonts.ToLowerInvariant());
    }

    [AvaloniaTheory]
    [InlineData("맑은 고딕", true)]
    [InlineData("HY헤드라인M", true)]
    [InlineData("똠방각하 A", true)] // letters whose second byte is an ASCII one
    [InlineData("Malgun Gothic", false)]
    [InlineData("微软雅黑", false)] // no bytes in the Korean set: as before
    [InlineData("바탕 é", false)]
    public void AFontName_SurvivesOurRtf(string family, bool inBytes)
    {
        var rtf = RtfDocumentFormatter.Write(Doc(new Paragraph { Inlines = { new Run { Text = "가a", FontFamily = family } } }));
        Assert.Equal(inBytes, rtf.Contains(@"\fcharset129"));
        var run = Paragraphs(rtf).First().Inlines.OfType<Run>().First();
        Assert.Equal(("가a", family), (run.Text, run.FontFamily?.ToString()));
    }

    // The files written up to 1.4.1.
    [AvaloniaFact]
    public void AFontNameWrittenAsItWas_IsStillRead()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fnil Default;}{\f1\fnil \u-17388?\u-12075?;}}{\colortbl;}\pard {\f1\fs20 a}\par}";
        Assert.Equal("바탕", Paragraphs(rtf).First().Inlines.OfType<Run>().First().FontFamily?.ToString());
    }

    // A backslash is an escape of the field's own inside a field instruction, so it is doubled there and then again for RTF:
    // Word took C:\docs\a.docx for "docsa.docx" beside itself.
    [AvaloniaFact]
    public void AFilePathLink_IsWrittenAsWordReadsIt()
    {
        var run = new Run { Text = "x", NavigateUri = @"C:\docs\a.docx" };
        Assert.Contains(@"HYPERLINK ""C:\\\\docs\\\\a.docx""", RtfDocumentFormatter.Write(Doc(new Paragraph { Inlines = { run } })));
    }

    [AvaloniaFact]
    public void AFilePathLink_IsReadAsRichEditWritesIt()
    {
        const string rtf = @"{\rtf1\ansi{\field{\*\fldinst{HYPERLINK ""C:\\\\docs\\\\a.docx""}}{\fldrslt x}}\par}";
        Assert.Equal(@"C:\docs\a.docx", Paragraphs(rtf).First().Inlines.OfType<Run>().First().NavigateUri);
    }

    [AvaloniaTheory]
    [InlineData(@"""\\\\\\\\server\\\\share\\\\a.docx""", @"\\server\share\a.docx")]
    [InlineData(@"C:\\\\docs\\\\a.docx", @"C:\docs\a.docx")]
    [InlineData(@"""C:\\\\docs\\\\"" \\l ""here""", @"C:\docs\#here")]
    [InlineData(@"""https://x/a""", "https://x/a")]
    // As this writer wrote them up to 1.4.1, with one for each.
    [InlineData(@"""C:\\docs\\a.docx""", @"C:\docs\a.docx")]
    [InlineData(@"""\\\\server\\share\\a.docx""", @"\\server\share\a.docx")]
    [InlineData(@"""\\\\server/share/a.docx""", @"\\server/share/a.docx")]
    [InlineData(@"""\\\\server""", @"\\server")]
    [InlineData(@"""\\foo""", @"\foo")]
    public void AFilePathLink_IsReadAsItsWriterMeantIt(string word, string link)
        => Assert.Equal(link, Paragraphs(@"{\rtf1\ansi{\field{\*\fldinst{HYPERLINK " + word + @"}}{\fldrslt x}}\par}").First().Inlines.OfType<Run>().First().NavigateUri);

    [AvaloniaFact]
    public void AFootnoteOfAHangulFile_HasTheLineSpacingItsBodyHas()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg949\kis94\deff0{\fonttbl{\f0 Arial;}}\pard\sl384\slmult1 body\chftn"
            + @"{\footnote\pard\sl384\slmult1 \chftn  note\par}\par}";
        var ps = Paragraphs(rtf).ToList();
        Assert.Equal(ps.First(p => Text(p).Contains("body")).LineSpacing, ps.First(p => Text(p).Contains("note")).LineSpacing);
    }

    [AvaloniaFact]
    public void ATextBoxWithATable_AnchoredInACell_LeavesTheOuterTableWhole()
    {
        const string rtf = @"{\rtf1\ansi\trowd\cellx3000\cellx6000\pard\intbl a{\shp{\*\shpinst{\shptxt\trowd\cellx900"
            + @"\pard\intbl T\cell\row\pard box\par}}} b\cell c\cell\row\pard x\par}";
        var first = Assert.Single(RtfDocumentFormatter.Parse(rtf).Blocks.OfType<TableBlock>().ToList(), t => t.Columns == 2).Cells[0][0];
        var words = string.Join("|", first.Blocks.OfType<Paragraph>().Select(Text));
        Assert.True(words.Contains('a') && words.Contains('b'), words); // "a" had gone into a table of the box's own
    }

    // Outside a table too, where "a" was in the first cell of the box's table; and what goes on past the box.
    [AvaloniaTheory]
    [InlineData(@"\pard\qc a{BOX} b\par\pard c\par", "a|[T|U]|box| b|c")]
    [InlineData(@"\trowd\cellx3000\pard\intbl r\cell\row\pard{BOX}c\par", "[r]|[T|U]|box|c")]
    [InlineData(@"\trowd\cellx3000\pard\intbl a{BOX}\par b\cell\row\pard c\par", "[a,[T|U],box,,b]|c")]
    [InlineData(@"\pard a\chftn{\footnote\pard\chftn  one\par}{BOX} b\chftn{\footnote\pard\chftn  two\par}\par", "a[1]|[T|U]|box| b[2]|[1] one|[2] two")]
    [InlineData(@"\pard a{\shp{\*\shpinst{\shptxt\pard box\par}}} b\par", "abox| b")] // control: a box of text is read as it was
    public void ATextBoxWithATable_StandsWhereItsAnchorDoes(string body, string shape)
    {
        const string box = @"{\shp{\*\shpinst{\shptxt\trowd\cellx900\cellx1800\pard\intbl T\cell U\cell\row\pard box\par}}}";
        string Shape(IEnumerable<Block> blocks, string between) => string.Join(between, blocks.Select(b => b is TableBlock t
            ? "[" + string.Join("|", t.LogicalCells().Select(c => Shape(c.cell.Blocks, ","))) + "]" : Text((Paragraph)b)));
        var doc = RtfDocumentFormatter.Parse(@"{\rtf1\ansi" + body.Replace("{BOX}", box) + "}");
        Assert.Equal(shape, Shape(doc.Blocks, "|"));
        if (body.Contains(@"\qc")) Assert.Equal(Avalonia.Media.TextAlignment.Center, ((Paragraph)doc.Blocks[3]).TextAlignment); // "b" is the rest of its line
    }

    // A box in the deepest cell the reader keeps has no level left for a table of its own: its text stays.
    [AvaloniaFact]
    public void ATextBoxWithATable_InTheDeepestCell_KeepsItsText()
    {
        var levels = Enumerable.Range(1, TableNesting.Max).ToList();
        string rtf = @"{\rtf1\ansi\trowd\cellx3000" + string.Concat(levels.Select(l => @"\pard\intbl\itap" + l + @" x\par"))
            + @"{\shp{\*\shpinst{\shptxt\trowd\cellx900\pard\intbl T\cell\row}}}"
            + string.Concat(levels.Skip(1).Reverse().Select(l => @"\pard\intbl\itap" + l + @"\nestcell{\*\nesttableprops\trowd\cellx900\nestrow}")) + @"\pard\intbl y\cell\row}";
        var doc = RtfDocumentFormatter.Parse(rtf);
        Assert.Equal(TableNesting.Max, TableNesting.Height(doc.Blocks));
        string All(IEnumerable<Block> blocks) => string.Concat(blocks.Select(b => b is TableBlock t ? string.Concat(t.LogicalCells().Select(c => All(c.cell.Blocks))) : Text((Paragraph)b)));
        Assert.Equal(new string('x', TableNesting.Max) + "Ty", All(doc.Blocks));
    }

    [AvaloniaFact]
    public void TextBoxesInTextBoxes_AreReadInOneGo()
    {
        const int deep = 40_000;
        string rtf = @"{\rtf1\ansi" + string.Concat(Enumerable.Repeat(@"{\shp{\shptxt a", deep)) + new string('}', 2 * deep) + @"\par}";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(deep, Paragraphs(rtf).Sum(p => Text(p).Length));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10); // 18 with each asked for a table of its own
    }

    [AvaloniaFact]
    public void ALinkAddress_IsReadInTheCharacterSetOfItsFont()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}{\f7\fcharset129 Batang;}}"
            + @"{\field{\*\fldinst{HYPERLINK ""https://x/\f7\'c7\'d1""}}{\fldrslt x}}\par}";
        Assert.Equal("https://x/한", Paragraphs(rtf).First().Inlines.OfType<Run>().First().NavigateUri);
    }

    [AvaloniaTheory]
    [InlineData(@"C:\docs\a.docx")]
    [InlineData(@"\\server\share\a.docx")]
    [InlineData(@"\\server")]
    [InlineData(@"\\server/share/a.docx")]
    [InlineData(@"\foo")]
    [InlineData(@"\foo\bar")]
    [InlineData(@"C:\")]
    [InlineData(@"https://x/a\b?q=\\c")]
    [InlineData("https://x/한글?a=1&b={2}")]
    public void ALinkAddress_SurvivesOurRtf(string address)
    {
        var run = new Run { Text = "x", NavigateUri = address };
        Assert.Equal(address, Paragraphs(RtfDocumentFormatter.Write(Doc(new Paragraph { Inlines = { run } }))).First().Inlines.OfType<Run>().First().NavigateUri);
    }

    // The bytes before the font belong to the one before it, and a group's font ends with it.
    [AvaloniaFact]
    public void ALinkAddress_OfTwoFonts()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0 Arial;}{\f7\fcharset129 Batang;}}"
            + @"{\field{\*\fldinst{HYPERLINK ""https://x/\'e9{\f7\'c7\'d1}\'e9""}}{\fldrslt x}}\par}";
        Assert.Equal("https://x/é한é", Paragraphs(rtf).First().Inlines.OfType<Run>().First().NavigateUri);
    }

    [AvaloniaTheory]
    [InlineData("{x} Sans")]
    [InlineData(@"A\B")]
    [InlineData("바탕{체}")] // in bytes
    [InlineData("微软{x}")] // in \uN
    public void AFontNameWithBraces_SurvivesOurRtf(string family)
    {
        var rtf = RtfDocumentFormatter.Write(Doc(new Paragraph { Inlines = { new Run { Text = "a", FontFamily = family } } }));
        Assert.Equal(family, Paragraphs(rtf).First().Inlines.OfType<Run>().First().FontFamily?.ToString());
    }

    // Neither format has a slanted style of its own beside italic, and the text came back upright.
    [AvaloniaFact]
    public void ObliqueText_IsItalicInRtf()
    {
        var run = new Run { Text = "x", FontStyle = Avalonia.Media.FontStyle.Oblique };
        Assert.Equal(Avalonia.Media.FontStyle.Italic, Paragraphs(RtfDocumentFormatter.Write(Doc(new Paragraph { Inlines = { run } }))).First().Inlines.OfType<Run>().First().FontStyle);
    }
}
