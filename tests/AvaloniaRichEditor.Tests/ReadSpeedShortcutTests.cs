using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using HtmlAgilityPack;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Reading HTML and RTF had become slower than in 1.4.1 (measured 2026-12-26 against that tag: a third more time
/// to twice as much). The readers now leave out work that cannot change what they return: the search for a hidden element
/// where the style has no "none", a format object for a group that opens where the last one did, a call to the stream for
/// every byte of a picture. (Backported from the WinUI port, its PR #120.)
/// <para>Each test here is a case one of those shortcuts must not cut short, and the last two hold the allocation down,
/// which no other test looks at.</para></summary>
public class ReadSpeedShortcutTests
{
    private static FlowDocument Html(string html) => HtmlDocumentFormatter.ParseHtml(html);
    private static List<Paragraph> Paragraphs(FlowDocument d)
    {
        var all = new List<Paragraph>();
        TextRange.CollectParagraphs(d.Blocks, all);
        return all;
    }

    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));
    private static string Shape(FlowDocument d) => string.Join("|", Paragraphs(d).Select(Text));

    // ---- HTML: what a browser does not show ---------------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData("<div><div><p>a<b><i><span style=\"display:none\">x</span></i></b>b</p></div></div>", "ab")] // far down
    [InlineData("<table><tr><td>a</td><td><p>b<span hidden>x</span></p></td></tr></table>", "a|b")]           // in a later cell
    [InlineData("<p>a<span hidden>x</span>b<span style=\"display:none\">y</span>c</p>", "abc")]               // one after another
    [InlineData("<div><p>one</p></div><div><p>two<span hidden>x</span></p></div>", "one|two")]                // in a later branch
    [InlineData("<p>a<span style=\"DISPLAY:NONE\">x</span>b</p>", "ab")]
    [InlineData("<p>a<span style=\"display: None\">x</span>b</p>", "ab")]
    [InlineData("<p>a<span style=\"display:none !important\">x</span>b</p>", "ab")]
    [InlineData("<p>a<span style=\"display:&#110;one\">x</span>b</p>", "ab")]
    [InlineData("<p>a<span class=\"pre\" id=\"q\" style=\"color:red;display:none\">x</span>b</p>", "ab")]
    [InlineData("<p>a<span HIDDEN>x</span>b</p>", "ab")]
    [InlineData("<p>a<span class=\"q\" hidden=\"hidden\">x</span>b</p>", "ab")]
    // Controls: a "none" that is not the display's, and a display that is not none in the end.
    [InlineData("<p>a<span style=\"border:none\">x</span>b</p>", "axb")]
    [InlineData("<p>a<span style=\"display:none;display:inline\">x</span>b</p>", "axb")]
    [InlineData("<p>a<span class=\"none\">x</span>b</p>", "axb")]
    public void AHiddenElement_IsLeftOut_WhereverItIsAndHoweverItSaysSo(string html, string shape)
        => Assert.Equal(shape, Shape(Html(html)));

    // ---- HTML: underline and strikethrough ----------------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData("text-decoration:underline", true, false)]
    [InlineData("TEXT-DECORATION: UNDERLINE", true, false)]
    [InlineData("text-decoration-line:underline", true, false)]
    [InlineData("color:red; text-decoration : line-through", false, true)]
    [InlineData("color:red;text-decoration:underline line-through;font-size:12pt", true, true)]
    [InlineData("color:red", false, false)] // Control
    public void UnderlineAndStrikethrough_AreRead_HoweverTheStyleNamesThem(string css, bool underline, bool strike)
    {
        var run = (Run)((Paragraph)Html($"<p><span style=\"{css}\">x</span></p>").Blocks[0]).Inlines[0];
        bool Has(TextDecorationLocation where) => run.TextDecorations?.Any(d => d.Location == where) == true;
        Assert.Equal((underline, strike), (Has(TextDecorationLocation.Underline), Has(TextDecorationLocation.Strikethrough)));
    }

    // ---- HTML: a style is searched for the properties it names, once for each format around it ------------------------------

    private static string Look(FlowDocument d) => string.Join("|", Paragraphs(d).SelectMany(p => p.Inlines.OfType<Run>()).Select(r =>
        $"{r.Text}:{(r.FontWeight == FontWeight.Bold ? "b" : "")}{(r.FontStyle == FontStyle.Italic ? "i" : "")}{(r.TextDecorations is { Count: > 0 } ? "u" : "")} "
        + $"{r.FontSize:0.#} {r.FontFamily?.ToString() ?? "-"} {(r.Foreground as ISolidColorBrush)?.Color.ToString() ?? "-"} {(r.Background as ISolidColorBrush)?.Color.ToString() ?? "-"}"));

    [AvaloniaFact]
    public void TheSameStyle_AddsToWhateverIsAroundIt_EachTime()
    {
        const string style = "font-size:120%;color:red";
        Assert.Equal("a: 12 - Red -|b:b 12 - Red -|c:i 12 - Red -|d:u 12 - Red -|e: 12 Arial Red -|f: 12 - Red Yellow|g: 24 - Red -|h: 12 - Red -",
            Look(Html(string.Concat(
                $"<p><span style=\"{style}\">a</span></p>", $"<p><b><span style=\"{style}\">b</span></b></p>", $"<p><i><span style=\"{style}\">c</span></i></p>",
                $"<p><u><span style=\"{style}\">d</span></u></p>", $"<p><font face=\"Arial\"><span style=\"{style}\">e</span></font></p>",
                $"<p><mark><span style=\"{style}\">f</span></mark></p>", $"<p><span style=\"font-size:20pt\"><span style=\"{style}\">g</span></span></p>",
                $"<p><span style=\"{style}\">h</span></p>"))));
        // One that leaves a value as it is: the one around it, not the one around the last.
        Assert.Equal("a: 10 - Red -|b: 10 - Blue -|c:b 10 - - -", Look(Html(string.Concat(
            "<p><font color=\"red\"><span style=\"margin:0\">a</span></font></p>", "<p><font color=\"blue\"><span style=\"margin:0\">b</span></font></p>",
            "<p><b><span style=\"margin:0\">c</span></b></p>"))));
    }

    [AvaloniaFact]
    public void ACellsStyle_IsRead_InCapitalsToo()
    {
        var t = (TableBlock)Html("<table><tr><td style=\"WIDTH: 120PX; VERTICAL-ALIGN: MIDDLE; TEXT-ALIGN: RIGHT; BACKGROUND-COLOR: LIME; FONT-WEIGHT: BOLD; FONT-SIZE: 14PT; FONT-FAMILY: Arial; FONT-STYLE: ITALIC; COLOR: RED\">a</td>"
                                 + "<td style=\"WIDTH:90PT\"><p style=\"MARGIN-LEFT:20PX;LINE-HEIGHT:150%\">b</p><p style=\"PADDING-LEFT:12PT\">c</p></td></tr></table>").Blocks.Single(b => b is TableBlock);
        Assert.Equal([120, 120], t.ColumnWidths);
        Assert.Equal(CellVerticalAlignment.Center, t.Cells[0][0].VerticalAlignment);
        Assert.Equal(Colors.Lime, ((ISolidColorBrush)t.Cells[0][0].Background!).Color);
        var a = (Paragraph)t.Cells[0][0].Blocks[0];
        Assert.Equal(TextAlignment.Right, a.TextAlignment);
        Assert.Equal("a:bi 14 Arial Red -", Look(new FlowDocument { Blocks = { a } }));
        var (b, c) = ((Paragraph)t.Cells[0][1].Blocks[0], (Paragraph)t.Cells[0][1].Blocks[1]);
        Assert.Equal((20, 1.5, 16), (b.Indent, b.LineSpacing, c.Indent));
    }

    // ---- HTML: a table's rows and columns are found in one walk ----------------------------------------------------------

    [AvaloniaFact]
    public void ATableInATable_KeepsItsRowsAndColumnsToItself()
    {
        const string inner = "<table><colgroup><col width=\"133\"><col width=\"144\"></colgroup><tr><td>i</td><td>j</td></tr><tr><td>k</td><td>l</td></tr></table>";
        var t = (TableBlock)Html($"<table><thead><tr><th>h</th></tr></thead><tbody><tr><td>{inner}</td></tr></tbody><tfoot><tr><td>f</td></tr></tfoot></table>").Blocks.Single(b => b is TableBlock);
        Assert.Equal((3, 1), (t.Rows, t.Columns));
        var n = t.Cells[1][0].Blocks.OfType<TableBlock>().Single();
        Assert.Equal((2, 2), (n.Rows, n.Columns));
        Assert.Equal([133, 144], n.ColumnWidths);
        Assert.Equal([287], t.ColumnWidths); // as wide as the table in it: the 100 of one that says nothing is too narrow
    }

    [AvaloniaFact]
    public void AColgroupWithoutACol_IsItsColumns_AndOneWithSomeIsNot()
        => Assert.Equal([30, 30, 50, 60], ((TableBlock)Html("<table><colgroup span=\"2\" width=\"30\"></colgroup><colgroup width=\"99\"><col width=\"50\"><col width=\"60\"></colgroup>"
            + "<tr><td>a</td><td>b</td><td>c</td><td>d</td></tr></table>").Blocks.Single(b => b is TableBlock)).ColumnWidths);

    // ---- HTML: text with nothing to fold is left as it is -----------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData("a b", "a b")]
    [InlineData("a  b", "a b")]
    [InlineData("a   b", "a b")]
    [InlineData("a\tb", "a b")]
    [InlineData("a\nb", "a b")]
    [InlineData("a\rb", "a b")]
    [InlineData("a\fb", "a b")]
    [InlineData("a\vb", "a b")]
    [InlineData("a&nbsp;b", "a b")]
    [InlineData("a&nbsp; b", "a  b")]
    public void WhitespaceInText_FoldsToOneSpace_WhateverItIsMadeOf(string text, string read) => Assert.Equal(read, Shape(Html($"<p>{text}</p>")));

    // ---- RTF: a picture's hex -----------------------------------------------------------------------------------------

    private static byte[] Picture(int length, int seed)
    {
        var raw = new byte[length];
        new Random(seed).NextBytes(raw);
        // A PNG's head, saying 40 x 30: one that says it is too big is left out.
        byte[] head = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 40, 0, 0, 0, 30];
        Array.Copy(head, raw, Math.Min(head.Length, length));
        return raw;
    }

    private static byte[] ReadPicture(string hexAsWritten)
    {
        var doc = RtfDocumentFormatter.Parse(@"{\rtf1\ansi\pard a{\pict\pngblip\picwgoal3000\pichgoal3000 " + hexAsWritten + @"}\par}");
        return doc.Blocks.OfType<ImageBlock>().Select(b => b.RawBytes)
            .Concat(Paragraphs(doc).SelectMany(p => p.Inlines.OfType<InlineImage>()).Select(b => b.RawBytes)).Single()!;
    }

    // The bytes go through a buffer of 1,024.
    [AvaloniaTheory]
    [InlineData(8)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(1025)]
    [InlineData(2048)]
    [InlineData(3001)]
    public void APicturesHex_IsItsBytes_AtAnyLength(int length)
    {
        byte[] pic = Picture(length, length);
        Assert.Equal(pic, ReadPicture(Convert.ToHexString(pic)));
        Assert.Equal(pic, ReadPicture(Convert.ToHexStringLower(pic)));
    }

    // A line may end anywhere in it, and a word or a group stand between the two digits of one byte.
    [AvaloniaFact]
    public void APicturesHex_BrokenInTheMiddleOfAByte_GoesOnWhereItWas()
    {
        byte[] pic = Picture(2500, 3);
        string hex = Convert.ToHexStringLower(pic);
        var lines = new StringBuilder();
        for (int i = 0; i < hex.Length; i += 63) lines.Append(hex, i, Math.Min(63, hex.Length - i)).Append("\r\n"); // 63: every other line ends inside a byte
        Assert.Equal(pic, ReadPicture(lines.ToString()));
        Assert.Equal(pic, ReadPicture(hex[..2049] + @"\picscalex100 " + hex[2049..]));
        Assert.Equal(pic, ReadPicture(hex[..7] + @"{\*\blipuid 0011}" + hex[7..]));
    }

    // ---- RTF: the format a group gives back ----------------------------------------------------------------------------

    private const string RtfHead = @"{\rtf1\ansi{\colortbl;\red255\green0\blue0;}{\*\listtable{\list{\listlevel\levelnfc23{\leveltext\'01\u8226 ?;}}"
        + @"{\listlevel\levelnfc0{\leveltext\'02\'01.;}}\listid7}}{\*\listoverridetable{\listoverride\listid7\ls1}}";

    private static FlowDocument Body(string body) => RtfDocumentFormatter.Parse(RtfHead + body + "}");

    private static string Format(FlowDocument d, string text)
    {
        var p = Paragraphs(d).Single(x => Text(x) == text);
        return string.Join(" ", p.TextAlignment, p.Indent, p.Background, p.LineSpacing, p.LineHeight, p.MarginTop, p.MarginBottom, p.MarginRight,
            p.IsQuote, p.HeadingLevel, p.ListType, p.ListMarker, p.ListLevel);
    }

    // A group gives the paragraph's format back as it was where the group opened, and one that opens where nothing has
    // changed since the last one shares that one's record of it. "Nothing" has to be every value: with one of them left
    // out of the comparison, the group here gave "z" the format from before the word.
    [AvaloniaTheory]
    [InlineData(@"\pard\ri15 ", @"\qc ")]
    [InlineData(@"\pard\ri15 ", @"\qj ")]
    [InlineData(@"\pard\ri15 ", @"\li720 ")]
    [InlineData(@"\pard\li15 ", @"\ri300 ")]
    [InlineData(@"\pard\ri15 ", @"\sb240 ")]
    [InlineData(@"\pard\ri15 ", @"\sa120 ")]
    [InlineData(@"\pard\ri15 ", @"\sl360\slmult1 ")]
    [InlineData(@"\pard\ri15 ", @"\sl-300 ")]
    [InlineData(@"\pard\ri15 ", @"\outlinelevel1 ")]
    [InlineData(@"\pard\ri15 ", @"\cbpat1 ")]
    [InlineData(@"\pard\ri15 ", @"\tx1440 ")]
    [InlineData(@"\pard\ri15 ", @"{\*\arquote}")]
    [InlineData(@"\pard\ri15 ", @"{\*\pn\pnlvlblt}")]
    [InlineData(@"\pard\ri15 ", @"\ls1 ")]
    [InlineData(@"\pard\ri15\ls1 ", @"\ilvl1 ")]
    [InlineData(@"\pard\ri15\sa120\contextualspace ", @"\s3 ", @"{y\par}z\par\s0 w\par")] // a style shows where the next has another
    [InlineData(@"\pard\ri15\sa120\s3 ", @"\contextualspace ")]
    public void AGroup_GivesBackTheFormatItOpenedWith_WhicheverValueHadChanged(string before, string word, string rest = @"{y\par}z\par w\par")
    {
        FlowDocument plain = Body(before + rest), direct = Body(before + word + rest), afterAGroup = Body(before + "{}" + word + rest);
        Assert.NotEqual(DocumentSerializer.Serialize(plain), DocumentSerializer.Serialize(direct)); // the word is one this reader takes
        Assert.Equal(DocumentSerializer.Serialize(direct), DocumentSerializer.Serialize(afterAGroup));
        // A word that is a group opens one itself, so "direct" would go wrong the same way. There: as in the group, so after it.
        if (word.StartsWith('{')) Assert.Equal(Format(afterAGroup, "y"), Format(afterAGroup, "z"));
    }

    // ---- what the reads allocate --------------------------------------------------------------------------------------

    private static long Allocated(Action act)
    {
        act(); // once for whatever is only made the first time
        long before = GC.GetAllocatedBytesForCurrentThread();
        act();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // It made an enumerator for every node and ran a search on every element: 200 bytes a node, 8 MB for this page.
    [AvaloniaFact]
    public void TheHiddenPass_AllocatesNextToNothing_OnAPageThatHidesNothing()
    {
        var pass = typeof(HtmlDocumentFormatter).GetMethod("DropHidden", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(pass);
        var doc = new HtmlDocument();
        doc.LoadHtml("<html><body>" + string.Concat(Enumerable.Repeat("<p>some words</p>", 20_000)) + "</body></html>");
        Assert.InRange(Allocated(() => pass!.Invoke(null, [doc.DocumentNode])), 0, 2 * 1024 * 1024);
    }

    // Every property was looked for in every style, and what a style says was read again in every cell that has it: 14.5 and
    // 21.9 MB for these two, now 11.4 and 12.5.
    [AvaloniaTheory]
    [InlineData("mso-height-source:auto;border:1px solid;padding:0", 13)]
    [InlineData("font-size:11.0pt;color:black;font-weight:400;font-style:normal;font-family:Arial", 17)]
    public void TheCellsOfASheet_AreNotSearchedForWhatTheirStyleDoesNotSay_NorTwiceForWhatItDoes(string style, int megabytes)
    {
        string html = "<table>" + string.Concat(Enumerable.Repeat($"<tr>{string.Concat(Enumerable.Repeat($"<td style=\"{style}\">1</td>", 8))}</tr>", 300)) + "</table>";
        Assert.InRange(Allocated(() => Html(html)), 0, megabytes * 1024 * 1024);
    }

    // Each group made a format object to find that it was the last one again: 120 bytes a group, 12 MB for this file. Word
    // puts every run of text in a group of its own.
    [AvaloniaFact]
    public void AGroup_OpenedWhereTheLastOneWas_MakesNoFormatOfItsOwn()
    {
        string rtf = @"{\rtf1\ansi\pard " + string.Concat(Enumerable.Repeat("{}", 100_000)) + @"text\par}";
        Assert.InRange(Allocated(() => RtfDocumentFormatter.Parse(rtf)), 0, 1024 * 1024);
    }
}
