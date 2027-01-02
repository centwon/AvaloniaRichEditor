using System;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23): what Word writes and the RTF reader took wrongly or dropped. Each failed before its
/// fix; the ones marked "Control" hold what is around it. The samples follow the RTF specification — none was written by
/// Word itself.</summary>
public class Round37RtfImportTests
{
    static Round37RtfImportTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // A 2x2 PNG.
    private static readonly string Png = Convert.ToHexString(Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8Dwn4GBgYGJAQoAHxcCAk+Uzr4AAAAASUVORK5CYII="));

    private static FlowDocument Parse(string body) => RtfDocumentFormatter.Parse(@"{\rtf1\ansi\ansicpg949\deff0{\fonttbl{\f0 Arial;}}" + body + "}");
    private static string Shape(FlowDocument d) => string.Join("|", d.Blocks.Select(b => b switch
    {
        Paragraph p => string.Concat(p.Inlines.Select(i => i switch { Run r => r.Text, InlineImage g => $"[{g.Width:0}x{g.Height:0}]", _ => "?" })),
        ImageBlock g => $"<{g.Width:0}x{g.Height:0}>",
        _ => b.GetType().Name,
    }));

    // ---- what Word does not show ------------------------------------------------------------------------------

    // Hidden text, text deleted under Track Changes and index entries came in as body text — a deletion the author had
    // made was back in the document, in a paste as well.
    [AvaloniaTheory]
    [InlineData(@"\pard a{\v hidden}b\par", "ab")]
    [InlineData(@"\pard a\v hidden\v0 b\par", "ab")]
    [InlineData(@"\pard a\v hidden\plain b\par", "ab")]
    [InlineData(@"\pard price {\deleted\revauthdel1 100}{\revised\revauth1 200}\par", "price 200")]
    [InlineData(@"\pard one{\deleted\par two\par }\pard three\par four\par", "onethree|four")] // the paragraph marks as well
    [InlineData(@"\pard term{\xe {\v term}} next\par", "term next")]
    [InlineData(@"\pard term{\xe term} next{\tc chapter} end\par", "term next end")]
    [InlineData(@"\pard a{\v x\tab\u54620?\'c7\'d1\line {\b y}}b\par", "ab")]
    [InlineData(@"\pard a{\v {\pict\pngblip\picwgoal300\pichgoal300 PNG}}b\par", "ab")]
    public void WhatTheAuthorHidOrDeleted_IsNotText(string body, string shape) => Assert.Equal(shape, Shape(Parse(body.Replace("PNG", Png))));

    // ---- SYMBOL fields ----------------------------------------------------------------------------------------

    // Word's Insert Symbol is a field whose result has only a format: the character is in its instruction. It was lost.
    [AvaloniaTheory]
    [InlineData(@"a{\field{\*\fldinst SYMBOL 183 \\f ""Symbol"" \\s 10}{\fldrslt\f1\fs20}}b", "a\uF0B7b", "Symbol", 10)] // as the RTF specification has it
    [InlineData(@"a{\field{\*\fldinst {SYMBOL 74 \\f ""Wingdings"" \\s 24 \\h}}{\fldrslt {\f2\fs48\b}}}b", "a\uF04Ab", "Wingdings", 24)]
    [InlineData(@"a{\field{\*\fldinst SYMBOL 0x4A}{\fldrslt\f2\fs28}}b", "a\uF04Ab", "Wingdings", 14)] // the result says the rest
    [InlineData(@"a{\field{\*\fldinst SYMBOL 8364 \\u \\f Arial}{\fldrslt {}}}b", "a€b", "Arial", 10)]
    [InlineData(@"a{\field{\*\fldinst SYMBOL 128}{\fldrslt }}b", "a€b", "Arial", 10)] // Windows-1252
    [InlineData(@"a{\field{\*\fldinst SYMBOL 74 \\f ""Wingdings""}}b", "a\uF04Ab", "Wingdings", 10)] // no result at all
    [InlineData(@"a{\field{\*\fldinst SYMBOL 74 \\f ""Wingdings""}{\fldrslt {\f2 \u-4022?}}}b", "a\uF04Ab", "Wingdings", 10)] // control: a result that has it
    [InlineData(@"a{\field{\*\fldinst SYMBOL 74}{\fldrslt x{\b y}}}b", "axyb", null, 10)] // and one of its own text
    [InlineData(@"a{\v {\field{\*\fldinst SYMBOL 74}{\fldrslt }}}b", "ab", null, 10)] // hidden
    [InlineData(@"a{\field{\*\fldinst SYMBOL 99999999999 \\u}{\fldrslt }}{\field{\*\fldinst SYMBOL}{\fldrslt }}{\field{\*\fldinst SYMBOL 55357 \\u}{\fldrslt }}b", "ab", null, 10)]
    [InlineData(@"a{\*\unknown {\field{\*\fldinst SYMBOL 74}{\fldrslt }}}{\b b}", "ab", null, 10)] // in what is not read
    [InlineData(@"a{\*\unknown {\field{\*\fldinst SYMBOL 74}{\fldrslt }}}{\b}b", "ab", null, 10)]
    [InlineData(@"a{\*\annotation {\field{\*\fldinst SYMBOL 74}{\fldrslt }}}{\b}b", "ab", null, 10)]
    [InlineData(@"a{\*\unknown {\field{\*\fldinst SYMBOL 74}{\fldrslt }}}b", "ab", null, 10)]
    public void ASymbolField_IsItsCharacter(string body, string text, string? font, double size)
    {
        var doc = RtfDocumentFormatter.Parse(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}{\f1\fcharset2 Symbol;}{\f2\fcharset2 Wingdings;}}\pard " + body + @"\par}");
        var all = ((Paragraph)doc.Blocks[0]).Inlines.OfType<Run>().ToList();
        Assert.Equal(text, string.Concat(all.Select(r => r.Text)));
        if (font == null) return;
        var symbol = all.Single(r => r.Text!.Contains(text[1]));
        Assert.Equal((font, size), (symbol.FontFamily, symbol.FontSize));
    }

    // A header is plain text: the sign that is a letter in any font is put in it, one of a symbol font has no meaning there.
    // Either went to the body.
    [AvaloniaTheory]
    [InlineData(@"SYMBOL 169 \\f Arial", "", "\u00A9 2026")]
    [InlineData(@"SYMBOL 169 \\f Arial", @"\'a9", "\u00A9 2026")] // a result that has it: once
    [InlineData(@"SYMBOL 74 \\f Wingdings", "", "2026")]
    public void ASymbolInAHeader_StaysThere(string instruction, string result, string want)
    {
        var d = RtfDocumentFormatter.Parse(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Arial;}}{\header\pard {\field{\*\fldinst " + instruction
            + @"}{\fldrslt " + result + @"}} 2026\par}\pard {\b}body\par}");
        Assert.Equal((want, "body"), (d.PageSetup?.Header, Shape(d)));
    }

    // ---- table columns ----------------------------------------------------------------------------------------

    // Rows whose edges are a few twips apart (dragged by hand in Word) make a narrow column between them. It was given
    // 100px, so the table grew by one empty-looking column for each.
    [AvaloniaFact]
    public void RowsWithSlightlyDifferentEdges_KeepTheTablesWidth()
    {
        var doc = Parse(@"\trowd\cellx3000\cellx6000\pard\intbl a\cell b\cell\row\trowd\cellx3030\cellx6000\pard\intbl c\cell d\cell\row\pard\par");
        var tb = doc.Blocks.OfType<TableBlock>().Single();
        Assert.Equal(new[] { 200.0, 2, 198 }, tb.ColumnWidths);
        Assert.Equal((2, 2), (tb.ColSpans[0][1], tb.ColSpans[1][0]));
    }

    // ---- header and footer ------------------------------------------------------------------------------------

    // Word writes the page number as a PAGE field, not \chpgn: the number of one page became every page's footer text, and
    // page numbers stayed off.
    [AvaloniaTheory]
    [InlineData(@"{\footer\pard\qc {\field{\*\fldinst { PAGE   \\* MERGEFORMAT }}{\fldrslt {3}}}\par}", null)]
    [InlineData(@"{\footer\pard Page {\field{\*\fldinst PAGE}{\fldrslt 3}}\par}", "Page")]
    [InlineData(@"{\footer\pard Page {\field{\*\fldinst PAGE}{\fldrslt 3}} of {\field{\*\fldinst NUMPAGES}{\fldrslt 9}}\par}", "Page")]
    [InlineData(@"{\footer\pard {\field{\*\fldinst PAGE}{\fldrslt 3}} / {\field{\*\fldinst NUMPAGES}{\fldrslt 9}}  Acme\par}", "Acme")]
    [InlineData(@"{\footer\pard {\field{\*\fldinst PAGE}{\fldrslt 3}} Acme\par}", "Acme")]
    public void AFootersPageField_IsThePageNumber(string footer, string? text)
    {
        var ps = Parse(footer + @"\pard body\par").PageSetup;
        Assert.NotNull(ps);
        Assert.True(ps!.ShowPageNumbers);
        Assert.Equal(text ?? "", ps.Footer ?? "");
    }

    [AvaloniaFact]
    public void AHeadersPageField_IsNotThatPagesNumber()
        => Assert.Equal("Report", Parse(@"{\header\pard Report {\field{\*\fldinst PAGE}{\fldrslt 3}}\par}\pard body\par").PageSetup!.Header);

    // A skipped group in a header took the text before it along.
    [AvaloniaFact]
    public void ABookmarkInAHeader_KeepsTheTextBeforeIt()
        => Assert.Equal("Report 2026", Parse(@"{\header\pard Report {\*\bkmkstart m}2026{\*\bkmkend m}\par}\pard body\par").PageSetup!.Header);

    // Control: other fields in a band are its text, and a page number in the BODY is the text it shows.
    [AvaloniaFact]
    public void OtherFields_KeepTheirText()
    {
        var doc = Parse(@"{\footer\pard {\field{\*\fldinst DATE}{\fldrslt 2026-12-23}}\par}\pard see {\field{\*\fldinst PAGE}{\fldrslt 7}}\par");
        Assert.Equal("2026-12-23", doc.PageSetup!.Footer);
        Assert.False(doc.PageSetup.ShowPageNumbers);
        Assert.Equal("see 7", Shape(doc));
    }

    // ---- links ------------------------------------------------------------------------------------------------

    // An address written in the code page (\'hh) lost those characters, so the link led elsewhere.
    [AvaloniaTheory]
    [InlineData(@"\'c7\'d1\'b1\'db")]
    [InlineData(@"\u54620?\u44544?")]
    [InlineData(@"\u54620\'c7\'d1\u44544\'b1\'db")]
    public void ALinksKoreanAddress_IsKept(string address)
    {
        bool twoByteFallback = address.StartsWith(@"\u54620\'", StringComparison.Ordinal);
        var doc = Parse((twoByteFallback ? @"\uc2" : "") + @"\pard {\field{\*\fldinst {HYPERLINK ""https://ko.example.org/" + address + @"/a""}}{\fldrslt link}}\par");
        Assert.Equal("https://ko.example.org/한글/a", ((Run)((Paragraph)doc.Blocks[0]).Inlines[0]).NavigateUri);
    }

    // ---- pictures ---------------------------------------------------------------------------------------------

    // \picwgoal is the picture's own size; \picscalex/y say how large it stands in the text. A photo shrunk in Word came
    // in at full size.
    [AvaloniaFact]
    public void AScaledPicture_KeepsItsSize()
    {
        Assert.Equal("a|<100x50>|b", Shape(Parse(@"\pard a{\pict\pngblip\picscalex50\picscaley25\picwgoal3000\pichgoal3000 " + Png + @"}\par b\par").WithoutEmpty()));
        Assert.Equal("a|<200x200>|b", Shape(Parse(@"\pard a{\pict\pngblip\picscalex0\picwgoal3000\pichgoal3000 " + Png + @"}\par b\par").WithoutEmpty())); // damaged
        // The next picture's scale is its own.
        Assert.Equal("[20x20][40x40]", Shape(Parse(@"\pard {\pict\pngblip\picscalex50\picscaley50\picwgoal600\pichgoal600 " + Png + @"}{\pict\pngblip\picwgoal600\pichgoal600 " + Png + @"}\par")));
    }

    private const string Floating = @"{\shp{\*\shpinst\shpleft1000\shptop200\shpright4000\shpbottom2000\shpwr2{\sp{\sn shapeType}{\sv 75}}" +
        @"{\sp{\sn pib}{\sv {\pict\picscalex100\picscaley100\picwgoal6000\pichgoal3600\pngblip PNG}}}{\sp{\sn pibName}{\sv C:\\a.png}}}" +
        @"{\shprslt\par\pard {\pict\wmetafile8\picwgoal3000\pichgoal1800 0100090000}\par}}";

    // A picture with text wrapping is a shape whose "pib" property is the picture. Only pictures "in line with text" were
    // read; one the text flows around was gone.
    [AvaloniaFact]
    public void AFloatingPicture_IsRead()
    {
        Assert.Equal("before|<200x120>|after", Shape(Parse(@"\pard before" + Floating.Replace("PNG", Png) + @"\par after\par").WithoutEmpty()));
    }

    // Control: a shape's fill picture is not a picture of the document, nor is one in a header; a text box is its text.
    [AvaloniaFact]
    public void AShapesOtherPictures_AreNot()
    {
        Assert.Equal("a|b", Shape(Parse(@"\pard a" + Floating.Replace("PNG", Png).Replace(@"\sn pib}", @"\sn fillBlip}") + @"\par b\par").WithoutEmpty()));
        Assert.Equal("a|b", Shape(Parse(@"{\header\pard " + Floating.Replace("PNG", Png) + @"\par}\pard a\par b\par").WithoutEmpty()));
        Assert.Equal("a|box|b", Shape(Parse(@"\pard a\par{\shp{\*\shpinst\shpleft0\shptop0\shpright900\shpbottom900{\sp{\sn shapeType}{\sv 202}}{\shptxt \pard box\par}}}\pard b\par").WithoutEmpty()));
    }
}

internal static class Round37RtfHelpers
{
    // Word's own empty paragraphs around a shape are not what is asked about.
    public static FlowDocument WithoutEmpty(this FlowDocument d)
    {
        foreach (var p in d.Blocks.OfType<Paragraph>().Where(p => p.Inlines.All(i => i is Run { Text: "" })).ToList()) d.Blocks.Remove(p);
        return d;
    }
}
