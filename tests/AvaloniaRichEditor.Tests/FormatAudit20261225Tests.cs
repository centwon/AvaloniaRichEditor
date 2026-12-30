using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>The file-by-file audit of 2026-12-25, file formats half: RTF and HTML import, and the RTF writer. Most failed
/// on the code before it; the ones marked "Control" guard what was right. The RTF samples follow the specification; none was
/// written by Word or Hangul itself.</summary>
public class FormatAudit20261225Tests
{
    static FormatAudit20261225Tests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static readonly string Png = Convert.ToHexString(Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8Dwn4GBgYGJAQoAHxcCAk+Uzr4AAAAASUVORK5CYII="));

    private static FlowDocument Rtf(string body)
        => RtfDocumentFormatter.Parse(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0 Arial;}{\f1\fcharset129 Batang;}}" + body + "}");
    private static FlowDocument Html(string html) => HtmlDocumentFormatter.ParseHtml(html);

    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i switch
    {
        Run r => r.Text,
        InlineImage g => $"[{g.Width:0}x{g.Height:0}]",
        InlineTable => "[table]",
        _ => "?",
    }));

    private static string Shape(IEnumerable<Block> blocks) => string.Join("|", blocks.Select(b => b switch
    {
        Paragraph p => Text(p),
        ImageBlock g => $"<{g.Width:0}x{g.Height:0}>",
        TableBlock t => "{" + string.Join("/", t.Cells.Select(r => string.Join(",", r.Select(c => Shape(c.Blocks))))) + "}",
        _ => b.GetType().Name,
    }));

    private static string Shape(FlowDocument d) => Shape(d.Blocks);
    private static Paragraph Para(string text, double indent = 0)
    {
        var p = new Paragraph { Indent = indent };
        p.Inlines.Add(new Run { Text = text, FontSize = 10 });
        return p;
    }
    private static FlowDocument Again(FlowDocument d) => RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(d));

    // ---- RTF: page setup --------------------------------------------------------------------------------------

    // Only this writer's own rounding of a paper was recognised: Word's A4 is 11906 x 16838, 7 twips off, and came in as no
    // paper at all.
    [AvaloniaTheory]
    [InlineData(@"\paperw11906\paperh16838", RichEditorPageSize.A4, false)]
    [InlineData(@"\paperw16838\paperh11906\landscape", RichEditorPageSize.A4, true)]
    [InlineData(@"\paperw16838\paperh11906", RichEditorPageSize.A4, true)] // wide, whether or not it says so
    [InlineData(@"\paperw16838\paperh23811", RichEditorPageSize.A3, false)]
    [InlineData(@"\paperw8391\paperh11906", RichEditorPageSize.A5, false)]
    [InlineData(@"\paperw10319\paperh14572", RichEditorPageSize.B5, false)]
    [InlineData(@"\paperw14570\paperh20636", RichEditorPageSize.B4, false)]
    public void WordsOwnPaper_IsRecognised(string words, RichEditorPageSize size, bool landscape)
    {
        var ps = Rtf(words + @"\pard a\par").PageSetup;
        Assert.NotNull(ps);
        Assert.Equal((size, landscape), (ps!.PageSize, ps.Orientation == RichEditorPageOrientation.Landscape));
    }

    // Control: the papers this writer states, and one that is none of them.
    [AvaloniaFact]
    public void PaperControls()
    {
        foreach (var size in Enum.GetValues<RichEditorPageSize>().Where(s => s != RichEditorPageSize.Continuous))
            foreach (var o in Enum.GetValues<RichEditorPageOrientation>())
            {
                var doc = new FlowDocument { PageSetup = new PageSetup { PageSize = size, Orientation = o } };
                doc.Blocks.Add(Para("a"));
                Assert.Equal((size, o), (Again(doc).PageSetup!.PageSize, Again(doc).PageSetup!.Orientation));
            }
        Assert.Null(Rtf(@"\paperw9000\paperh9000\pard a\par").PageSetup);
    }

    // The document has one paper. One landscape page for a wide table, a section of its own at the end, turned them all.
    [AvaloniaFact]
    public void ALaterSectionsPaper_IsNotTheDocuments()
    {
        var ps = Rtf(@"\paperw11906\paperh16838\margl1440\margr1440\margt1440\margb1440\pard a\par\sect\sectd\pgwsxn16838\pghsxn11906\lndscpsxn\marglsxn720\pard b\par").PageSetup!;
        Assert.Equal((RichEditorPageSize.A4, RichEditorPageOrientation.Portrait), (ps.PageSize, ps.Orientation));
        Assert.Equal(25.4, ps.Margin.Left, 1);
        // Control: the first section's is (Hangul states only that one).
        Assert.Equal(RichEditorPageOrientation.Landscape, Rtf(@"\sectd\pgwsxn16838\pghsxn11906\lndscpsxn\pard b\par").PageSetup!.Orientation);
    }

    // ---- RTF: characters --------------------------------------------------------------------------------------

    // A marker in the code page ("가.") was read a byte at a time, as two symbols: a numbered list came in as bullets.
    [AvaloniaTheory]
    [InlineData(@"\f1 \'b0\'a1.", ListKind.Ordered)]
    [InlineData(@"\f1 (\'b0\'a1)", ListKind.Ordered)]
    [InlineData(@"\f1 \'a1\'e1", ListKind.Bullet)] // △
    [InlineData(@"\f0 \'b7", ListKind.Bullet)]     // controls from here: Word's bullets, one byte each
    [InlineData(@"\f1 \'a7", ListKind.Bullet)]
    [InlineData(@"\f0 1.", ListKind.Ordered)]
    public void AListMarkerInTheCodePage(string marker, ListKind kind)
    {
        var p = (Paragraph)Rtf(@"{\listtext" + marker + @"\tab}\pard\ls1\fi-360\li720 item\par").Blocks[0];
        Assert.Equal((kind, "item"), (p.ListType, Text(p)));
    }

    // A writer that leaves the fallback character out: two characters of the control word after it were taken for it.
    [AvaloniaTheory]
    [InlineData(@"\pard\u44032\par b\par", "가|b")]
    [InlineData(@"\pard\u44032{\b b}\par", "가b")]
    [InlineData(@"\pard\u44032\b b\par", "가b")]
    [InlineData(@"\pard\u8217\rquote s\par", "’s")]    // a control word that IS the character is the fallback
    [InlineData(@"\pard\u44032?\u45208\'3f\par", "가나")] // controls
    [InlineData(@"\pard\uc2\u44032\'b0\'a1\u45208??\par", "가나")]
    public void AUnicodeCharacterWithoutItsFallback(string body, string shape) => Assert.Equal(shape, Shape(Rtf(body)));

    // Letters that are not ASCII are text, not part of the word before them.
    [AvaloniaTheory]
    [InlineData(@"\pard a\par한글\par", "a|한글")]
    [InlineData(@"\pard\b0é\par", "é")]
    [InlineData(@"\pard\fs20٣\par", "٣")]
    public void AControlWordEndsWhereItsAsciiLettersDo(string body, string shape) => Assert.Equal(shape, Shape(Rtf(body)));

    [AvaloniaFact]
    public void AHeadersFont_SaysHowItsBytesRead()
        => Assert.Equal("한글", Rtf(@"{\header\pard\f1 \'c7\'d1\'b1\'db\par}\pard a\par").PageSetup!.Header);

    // ---- RTF: links -------------------------------------------------------------------------------------------

    // Word splits a field's instruction over groups; read at the end of each, the address had no keyword left.
    [AvaloniaTheory]
    [InlineData(@"{\*\fldinst {HYPERLINK }{""https://example.org/a""}}")]
    [InlineData(@"{\*\fldinst {\rtlch\fcs1 \ltrch\fcs0 HYPER}{\b LINK ""https://exam}{ple.org/a"" }}")]
    [InlineData(@"{\*\fldinst{HYPERLINK ""https://example.org/a""}{}}")] // Control
    public void ALinkWhoseInstructionIsInPieces_IsALink(string instruction)
    {
        var doc = Rtf(@"\pard see {\field" + instruction + @"{\fldrslt {here}}} now\par");
        Assert.Equal("see here now", Shape(doc));
        Assert.Equal("https://example.org/a", ((Paragraph)doc.Blocks[0]).Inlines.OfType<Run>().Single(r => r.Text == "here").NavigateUri);
    }

    // ---- RTF: tables ------------------------------------------------------------------------------------------

    // A row with no definition of its own is laid out as the one above it. It kept only its last cell.
    [AvaloniaTheory]
    [InlineData(@"\pard\intbl c\cell d\cell\row", "{a,b/c,d}|")]
    [InlineData(@"\pard\intbl c\par c2\cell d\cell\row", "{a,b/c|c2,d}|")]
    [InlineData(@"\pard\intbl{\b c}\cell{\i d}\cell\row", "{a,b/c,d}|")]
    [InlineData(@"\pard\intbl c\cell d\cell\row\pard\intbl e\cell f\cell\row", "{a,b/c,d/e,f}|")]
    public void ARowWithoutADefinition(string row, string shape)
    {
        var doc = Rtf(@"\trowd\cellx3000\cellx4500\pard\intbl a\cell b\cell\row" + row + @"\pard\par");
        Assert.Equal(shape, Shape(doc));
        Assert.Equal(new[] { 200.0, 100 }, ((TableBlock)doc.Blocks[0]).ColumnWidths);
    }

    // A "cell" that never ends is text, and so is all that follows it.
    [AvaloniaFact]
    public void AnUnendedCell_IsText()
    {
        Assert.Equal("{a}|b|c|d", Shape(Rtf(@"\trowd\cellx3000\pard\intbl a\cell\row\pard\intbl b\par\pard c\par d\par")));
        Assert.Equal("{a}|b|c", Shape(Rtf(@"\trowd\cellx3000\pard\intbl a\cell\row\trowd\cellx3000\pard\intbl b\par c")));
    }

    // Formatted text right before a row was thrown away with the paragraph it was in; plain text was not.
    [AvaloniaFact]
    public void TextBeforeARow_IsKept()
        => Assert.Equal("{Name: a}|", Shape(Rtf(@"\pard\intbl {\b Name}: \trowd\cellx3000 a\cell\row\pard\par")));

    // \trleft: where a row begins. Counted from the margin, the first column of a table set in was that much wider, and of
    // one hanging out (Word's own tables start at -108) that much narrower.
    [AvaloniaTheory]
    [InlineData(1440, 4440, 7440)]
    [InlineData(-108, 2892, 5892)]
    [InlineData(0, 3000, 6000)] // Control
    public void ATableSetIn_KeepsItsFirstColumn(int left, int a, int b)
    {
        string def = FormattableString.Invariant($@"\trowd\trleft{left}\cellx{a}\cellx{b}");
        var tb = Rtf(def + @"\pard\intbl a\cell b\cell\row" + def + @"\pard\intbl c\cell d\cell\row\pard\par").Blocks.OfType<TableBlock>().Single();
        Assert.Equal(new[] { 200.0, 200 }, tb.ColumnWidths);
        Assert.Equal((2, 2), (tb.Rows, tb.Columns));
    }

    // A vertical merge wider than the cell under it covered that cell's neighbour as well, and its text was not seen.
    [AvaloniaFact]
    public void AVerticalMerge_DoesNotCoverANeighbour()
    {
        var tb = Rtf(@"\trowd\clvmgf\cellx6000\pard\intbl a\cell\row\trowd\clvmrg\cellx3000\cellx6000\pard\intbl\cell b\cell\row\pard\par").Blocks.OfType<TableBlock>().Single();
        Assert.Equal((1, 1), tb.AnchorOf(1, 1));
        Assert.Equal("b", Shape(tb.Cells[1][1].Blocks));
        // Control: of one width, it merges.
        tb = Rtf(@"\trowd\clvmgf\cellx3000\cellx6000\pard\intbl a\cell b\cell\row\trowd\clvmrg\cellx3000\cellx6000\pard\intbl\cell c\cell\row\pard\par").Blocks.OfType<TableBlock>().Single();
        Assert.Equal((0, 0), tb.AnchorOf(1, 0));
    }

    // Two tables with nothing between them (a host can build that) are one table to every reader.
    [AvaloniaFact]
    public void TwoTablesInARow_StayTwo()
    {
        static TableBlock T(string s) { var t = new TableBlock(1, 1); t.Cells[0][0].Blocks.Clear(); t.Cells[0][0].Blocks.Add(Para(s)); return t; }
        var doc = new FlowDocument();
        doc.Blocks.Add(T("a")); doc.Blocks.Add(T("b"));
        var outer = new TableBlock(1, 1);
        outer.Cells[0][0].Blocks.Clear();
        outer.Cells[0][0].Blocks.Add(T("c")); outer.Cells[0][0].Blocks.Add(T("d"));
        doc.Blocks.Add(outer);
        var once = Again(doc);
        Assert.Equal(3, once.Blocks.OfType<TableBlock>().Count());
        Assert.Equal(2, once.Blocks.OfType<TableBlock>().Last().Cells[0][0].Blocks.OfType<TableBlock>().Count());
        Assert.Equal(Shape(once), Shape(Again(once)));
    }

    // Widths were cut to whole pixels, and a picture's size and an indent lost a twip at every save for some values.
    [AvaloniaFact]
    public void Sizes_ComeBackAsTheyWere()
    {
        var tb = new TableBlock(1, 3);
        tb.ColumnWidths.Clear();
        foreach (double w in new[] { 100.6, 33.4, 150.8 }) tb.ColumnWidths.Add(w);
        var doc = new FlowDocument();
        doc.Blocks.Add(tb);
        var back = Again(doc).Blocks.OfType<TableBlock>().Single().ColumnWidths;
        Assert.Equal(new[] { 100.6, 33.4, 150.8 }, back.Select(w => Math.Round(w, 1)));

        byte[] png = Convert.FromHexString(Png);
        var bad = new List<string>();
        for (int twips = 1000; twips < 1400; twips++)
        {
            var d = new FlowDocument();
            var pic = new ImageBlock { Width = twips / 15.0, Height = twips / 15.0 };
            pic.SetImageData(png, "image/png");
            d.Blocks.Add(Para("a", twips / 15.0));
            d.Blocks.Add(pic);
            string rtf = RtfDocumentFormatter.Write(d);
            if (!rtf.Contains($@"\picwgoal{twips}\")) bad.Add("picture " + twips);
            if (!rtf.Contains($@"\li{twips} ") && !rtf.Contains($@"\li{twips}\")) bad.Add("indent " + twips);
        }
        Assert.Empty(bad);
    }

    // ---- RTF: pictures ----------------------------------------------------------------------------------------

    // \binN: the bytes themselves. Read as RTF, they were no picture, and a '}' among them ended the group.
    [AvaloniaFact]
    public void ABinaryPicture_IsRead()
    {
        string raw = string.Concat(Convert.FromHexString(Png).Select(b => (char)b));
        Assert.Equal("a[20x20]b", Shape(Rtf($@"\pard a{{\pict\pngblip\picwgoal300\pichgoal300\bin{raw.Length} {raw}}}b\par")));
        Assert.Equal("ab", Shape(Rtf(@"\pard a{\*\foo\bin3 }}}}b\par")));
        Assert.Equal("a", Shape(Rtf(@"\pard a\bin99999 }"))); // more than there is
        Assert.Equal("a[20x20]b", Shape(Rtf(@"\pard a{\pict\pngblip\picwgoal300\pichgoal300 " + Png[..20] + "\r\n" + Png[20..] + @"}b\par"))); // Control: hex, over lines
    }

    // ---- HTML -------------------------------------------------------------------------------------------------

    private static string Img(int w, int h) => $"<img src=\"data:image/png;base64,{Convert.ToBase64String(Convert.FromHexString(Png))}\" width=\"{w}\" height=\"{h}\">";

    // A small picture stands in the line of text. At the start of a paragraph it joined the paragraph above, and inside a
    // <span> or a link it broke the line in two.
    [AvaloniaFact]
    public void ASmallPicture_StaysInItsLine()
    {
        Assert.Equal("a|[20x20]b", Shape(Html($"<p>a</p><p>{Img(20, 20)}b</p>")));
        Assert.Equal("a[20x20]b", Shape(Html($"<p>a<span>{Img(20, 20)}</span>b</p>")));
        Assert.Equal("a [20x20] b", Shape(Html($"<p>a <a href=\"https://example.org\">{Img(20, 20)}</a> b</p>")));
        Assert.Equal("a[20x20]b", Shape(Html($"<p>a{Img(20, 20)}b</p>"))); // Control
    }

    // A line end in the source is a space between words and nothing at the edge of a line.
    [AvaloniaFact]
    public void SourceLineEnds_AreNotSpacesAtALinesEdge()
    {
        Assert.Equal("a b\nc", Shape(Html("<p>\na\nb\n<br>\nc\n</p>")));
        Assert.Equal("a b", Shape(Html("<p>a\n<b>b</b>\n</p>")));
        Assert.Equal("a|b", Shape(Html("<div>\n<p>a</p>\n<p>b</p>\n</div>")));
    }

    // Bytes that say they are a picture and are markup made an empty frame.
    [AvaloniaFact]
    public void AVectorPicture_IsNotAnEmptyFrame()
    {
        string svg = Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\"/>"));
        Assert.Equal("a|b", Shape(Html($"<p>a</p><img src=\"data:image/svg+xml;base64,{svg}\" width=\"100\" height=\"100\"><p>b</p>")));
    }

    // font-size in words, in less than one em, or in units the reader has no measure for.
    [AvaloniaTheory]
    [InlineData("font-size:5vw", 10)]
    [InlineData("font-size:calc(1rem + 2px)", 10)]
    [InlineData("font-size:12pt", 12)] // Control
    [InlineData("font-size:16px", 12)] // Control
    public void AFontSize(string css, double points)
        => Assert.Equal(points, ((Run)((Paragraph)Html($"<p><span style=\"{css}\">x</span></p>").Blocks[0]).Inlines[0]).FontSize, 3);

    [AvaloniaFact]
    public void AFontSizeRelativeToItsParent()
    {
        double Size(string css) => ((Run)((Paragraph)Html($"<p style=\"font-size:20pt\"><span style=\"font-size:{css}\">x</span></p>").Blocks[0]).Inlines[0]).FontSize;
        Assert.Equal(18, Size(".9em"), 3);
        Assert.Equal(18, Size("0.9em"), 3); // Control
        Assert.True(Size("small") < 20 && Size("x-large") > Size("small"));
    }

    // The "background" shorthand is how mail and Word's HTML write a fill; "transparent" is no fill, and was black.
    [AvaloniaFact]
    public void Backgrounds()
    {
        Color? Fill(string css) => (((Run)((Paragraph)Html($"<p><span style=\"{css}\">x</span></p>").Blocks[0]).Inlines[0]).Background as ISolidColorBrush)?.Color;
        Assert.Equal((255, 255, 0), Fill("background:yellow") is { } c ? (c.R, c.G, c.B) : default);
        Assert.Equal((255, 255, 0), Fill("background:#ffff00 none repeat scroll 0% 0%") is { } d ? (d.R, d.G, d.B) : default);
        Assert.Null(Fill("background-color:transparent"));
        Assert.Null(Fill("background:transparent"));
        Assert.Null(Fill("background:none"));
    }

    // ---- RTF: found reading the changes of this audit over ------------------------------------------------------------

    // \intbl holds until \pard or the end of its group. Kept past the group, or taken at its word after a finished row, it
    // put the text between two tables in the second one's first cell.
    [AvaloniaTheory]
    [InlineData(@"{\trowd\cellx2000\intbl A\cell\row}Between\par{\trowd\cellx3000\intbl B\cell\row}End\par")]
    [InlineData(@"\trowd\cellx2000\intbl A\cell\row Between\par\trowd\cellx3000\intbl B\cell\row\pard End\par")]
    public void TextBetweenTwoTables_StaysThere(string rtf) => Assert.Equal("{A}|Between|{B}|End", Shape(Rtf(rtf)));

    // A paragraph whose mark is deleted or hidden goes on in the next one, but not in a table.
    [AvaloniaTheory]
    [InlineData(@"\pard Intro{\deleted\par}\trowd\cellx2000\pard\intbl A\cell\row\pard End\par", "Intro|{A}|End")]
    [InlineData(@"\pard Intro{\v\par}\trowd\cellx2000\pard\intbl A\cell\row\pard End\par", "Intro|{A}|End")]
    [InlineData(@"\trowd\cellx2000\pard\intbl A\cell\row\pard{\v\par}\trowd\cellx3000\pard\intbl B\cell\row\pard End\par", "{A}||{B}|End")]
    [InlineData(@"\pard One{\deleted\par}\pard  two\par", "One two")] // Control
    public void ADeletedParagraphMark_BeforeATable_IsStillAnEnd(string rtf, string shape) => Assert.Equal(shape, Shape(Rtf(rtf)));

    // The last item of a list deleted under Track Changes: the paragraph after the list took its marker.
    [AvaloniaTheory]
    [InlineData(@"{\listtext\pard\plain 1.\tab}\pard\li720\ls1 One\par{\listtext\pard\plain 2.\tab}\pard\li720\ls1{\deleted Two\par}\pard After\par More\par", "ONN")]
    [InlineData(@"{\*\pn\pnlvlblt}\pard\li720 One\par{\*\pn\pnlvlblt}\pard\li720{\v Two\par}\pard After\par More\par", "BNN")]
    [InlineData(@"{\listtext\pard\plain 1.\tab}\pard\li720\ls1 One{\deleted\par}{\listtext\pard\plain 2.\tab}\pard\li720\ls1 Two\par\pard After\par", "ON")] // Control: two items made one
    [InlineData(@"{\listtext\pard\plain 1.\tab}\pard\li720\ls1 One{\deleted\par} two\par\pard After\par", "ON")] // Control
    public void ADeletedListItem_LeavesNoMarkerBehind(string rtf, string kinds)
        => Assert.Equal(kinds, string.Concat(Rtf(rtf).Blocks.Cast<Paragraph>().Select(p => p.ListType.ToString()[0])));

    // A row without a \trowd is laid out as the row before it, not as the last table's.
    [AvaloniaFact]
    public void ATableWithNoRowDefinition_IsNotLaidOutAsTheOneBefore()
        => Assert.Equal("{X}|Mid|{A,B,C}|End", Shape(Rtf(@"\trowd\cellx1000\pard\intbl X\cell\row\pard Mid\par\pard\intbl A\cell B\cell C\cell\row\pard End\par")));

    // Column edges counted from the row's own left, or a damaged file: cells at or before that left were dropped.
    [AvaloniaTheory]
    [InlineData(@"\trowd\trleft2000\cellx1000\cellx2000\cellx3000\pard\intbl A\cell B\cell C\cell\row\pard", "{A,B,C}")]
    [InlineData(@"\trowd\trleft100\cellx100\cellx2000\pard\intbl A\cell B\cell\row\pard", "{A,B}")]
    public void ARowsLeft_PastItsColumnEdges_LosesNoCell(string rtf, string shape) => Assert.Equal(shape, Shape(Rtf(rtf)));

    // Row edges a twip apart are one edge, unless one row has both.
    [AvaloniaFact]
    public void AVerticalMerge_HoldsOverEdgesATwipApart()
    {
        var t = Assert.IsType<TableBlock>(Rtf(@"\trowd\clvmgf\cellx2000\cellx5000\pard\intbl A\cell B\cell\row\trowd\clvmrg\cellx2001\cellx5000\pard\intbl\cell C\cell\row\pard").Blocks[0]);
        Assert.Equal((2, (1, 2)), (t.Columns, t.SpanOf(0, 0)));
        var thin = Assert.IsType<TableBlock>(Rtf(@"\trowd\cellx2000\cellx2002\cellx5000\pard\intbl A\cell B\cell C\cell\row\trowd\cellx2001\cellx5000\pard\intbl D\cell E\cell\row\pard").Blocks[0]);
        Assert.Equal("A,B,C", string.Join(",", thin.LogicalCells().Where(x => x.r == 0).Select(x => Text(x.cell.Para))));
        Assert.Equal("D,E", string.Join(",", thin.LogicalCells().Where(x => x.r == 1).Select(x => Text(x.cell.Para)).Where(s => s != "")));
    }

    // The part under a merge may be split in columns of its own.
    [AvaloniaTheory]
    [InlineData(@"\clvmrg\cellx2000\clvmrg\cellx4000\cellx6000", @"\cell\cell C\cell", 2)]
    [InlineData(@"\clvmrg\cellx2000\cellx4000\cellx6000", @"\cell mine\cell C\cell", 1)] // Control: that one is text
    public void AVerticalMerge_OverASplitRow(string row, string cells, int rows)
    {
        var t = Assert.IsType<TableBlock>(Rtf(@"\trowd\clvmgf\cellx4000\cellx6000\pard\intbl A\cell B\cell\row\trowd" + row + @"\pard\intbl" + cells + @"\row\pard").Blocks[0]);
        Assert.Equal((2, rows), t.SpanOf(0, 0));
    }

    // Each of n rows kept a copy of the one definition it had: 1.2 GB for 147 KB.
    [AvaloniaFact]
    public void RowsOfOneDefinition_ShareIt()
    {
        const int n = 4000;
        string rtf = @"{\rtf1\trowd" + string.Concat(Enumerable.Range(1, n).Select(i => @"\cellx" + i * 9)) + @"\pard\intbl" + string.Concat(Enumerable.Repeat(@"\cell\row", n)) + @"\pard\par}";
        long before = GC.GetAllocatedBytesForCurrentThread();
        RtfDocumentFormatter.Parse(rtf);
        Assert.InRange((GC.GetAllocatedBytesForCurrentThread() - before) / 1048576, 0, 300);
    }

    // What stands between the page's number and the count of pages is part of them ("3 of 9") only when it joins them.
    [AvaloniaTheory]
    [InlineData(@"\tab Contoso Ltd\tab ", "Contoso Ltd")]
    [InlineData(" of ", null)] // Control
    [InlineData(" / ", null)] // Control
    [InlineData(@" \u51032?\u51473? ", null)] // Control
    public void TextBetweenThePageNumberAndTheCount(string between, string? footer)
        => Assert.Equal(footer, Rtf(@"{\footer\pard {\field{\*\fldinst PAGE}{\fldrslt 3}}" + between + @"{\field{\*\fldinst NUMPAGES}{\fldrslt 9}}\par}\pard Body\par").PageSetup?.Footer);

    // A picture in a comment is the comment's.
    [AvaloniaFact]
    public void AShapesPicture_InASkippedGroup_IsSkipped()
        => Assert.Equal("Text tail", Shape(Rtf(@"\pard Text{\*\annotation \pard{\shp{\*\shpinst\shpright3000\shpbottom1500{\sp{\sn pib}{\sv {\pict\pngblip " + Png + @"}}}}}} tail\par")));

    // ---- HTML: found reading the changes of this audit over -----------------------------------------------------------

    // Markup with nothing in it but what a browser hides is an empty document, not its own source text.
    [AvaloniaTheory]
    [InlineData("<html><body><div style=\"display:none\">preheader</div></body></html>")]
    [InlineData("<span hidden>x</span>")]
    [InlineData("<html><body></body></html>")]
    [InlineData("<html><body style=\"display:none\"><p>x</p></body></html>")]
    [InlineData("<body><img style=\"display:none\" src=\"https://example.org/p.gif\"></body>")]
    public void OnlyHiddenContent_IsNoText(string html) => Assert.Equal("", Shape(Html(html)));

    // A cell's alignment is for what states none of its own; what is around the text in the cell may state one.
    [AvaloniaTheory]
    [InlineData("<td align=\"center\"><div style=\"text-align:left\"><p>A</p><p>B</p></div></td>", "LL")]
    [InlineData("<td align=\"center\"><div align=\"right\"><p>A</p><p style=\"text-align:left\">B</p></div></td>", "RL")]
    [InlineData("<td align=\"right\"><center>x</center></td>", "C")]
    [InlineData("<td align=\"right\"><center><p>x</p><p>y</p></center></td>", "CC")]
    [InlineData("<td align=\"center\"><p style=\"text-align:start\">x</p></td>", "L")]
    [InlineData("<td align=\"center\"><p style=\"text-align:end\">x</p><p>y</p></td>", "RC")]
    [InlineData("<td align=\"center\"><div><p>A</p><p>B</p></div></td>", "CC")] // Control
    public void AlignmentInACell(string cell, string expected)
    {
        var t = Html("<table><tr>" + cell + "</tr></table>").Blocks.OfType<TableBlock>().Single();
        Assert.Equal(expected, string.Concat(t.Cells[0][0].Blocks.Cast<Paragraph>().Select(p => p.TextAlignment.ToString()[0])));
    }

    // WordPress writes coloured text as a <mark> whose background is transparent.
    [AvaloniaTheory]
    [InlineData("background-color:rgba(0, 0, 0, 0)", false)]
    [InlineData("background-color:transparent", false)]
    [InlineData("background:none", false)]
    [InlineData("color:red", true)] // Control
    [InlineData("background:inherit url(x.png)", true)] // Control: names no colour
    public void AMarkWithoutABackground_IsNoHighlight(string css, bool yellow)
        => Assert.Equal(yellow, ((Run)((Paragraph)Html($"<p><mark style=\"{css}\">x</mark></p>").Blocks[0]).Inlines[0]).Background != null);

    // A <br> between two items, which old pages are full of, is no paragraph between them: the numbers began again.
    [AvaloniaTheory]
    [InlineData("<ol><li>a</li><br><li>b</li><br><br><li>c</li></ol>", "a|b|c")]
    [InlineData("<ol><li>a</li>&nbsp;<li>b</li><p>&nbsp;</p><li>c</li></ol>", "a|b|c")]
    [InlineData("<ul><li>a</li>loose<br>text<li>b</li></ul>", "a|loose\ntext|b")] // Control
    public void BlankBetweenListItems(string html, string shape) => Assert.Equal(shape, Shape(Html(html)));

    // Word writes a double space as &nbsp; and a space, and wraps its source at spaces.
    [AvaloniaTheory]
    [InlineData("<p>End of one.&nbsp;\nNext sentence.</p>", "End of one.  Next sentence.")]
    [InlineData("<p>End of one. \nNext sentence.</p>", "End of one. Next sentence.")] // Control
    [InlineData("<p>Name:&nbsp;\n<b>Kim</b></p>", "Name:  Kim")]
    [InlineData("<p>&nbsp;&nbsp;\n&nbsp;indent</p>", "    indent")]
    [InlineData("<p>a&nbsp;\n</p>", "a ")] // Control
    [InlineData("<p>a \uFDD0 b\uFDD0\uFDD0</p>", "a \uFFFD b\uFFFD\uFFFD")]
    [InlineData("<pre>a&#64976;b</pre>", "a\uFFFDb")]
    public void ALineEndOfTheSource_BesideAFixedSpace(string html, string text) => Assert.Equal(text, Shape(Html(html)));

    // Text of nothing but the character the reader marks a source line end with, and hidden siblings by the thousand: both
    // were quadratic.
    [AvaloniaFact]
    public void HostileMarkup_IsReadInTime()
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        Html("<p>a" + new string('\uFDD0', 300_000) + "</p>");
        Html("<p>a" + string.Concat(Enumerable.Repeat("<b> \n </b>", 6_000)) + "</p>");
        Assert.InRange(time.ElapsedMilliseconds, 0, 4000);
        time.Restart();
        Html("<p>" + string.Concat(Enumerable.Repeat("<b>v</b><i hidden>x</i>", 30_000)) + "</p>");
        Assert.InRange(time.ElapsedMilliseconds, 0, 4000);
    }

    // Word, Hangul and most pages state a table's widths on its cells: with no <col>, every column came in at 100.
    [AvaloniaTheory]
    [InlineData("<tr><td width=401 colspan=2 style='width:300.9pt'>a</td><td width=201>b</td></tr><tr><td width=201>c</td><td width=200>d</td><td width=201>e</td></tr>", 201, 200, 201)] // Word
    [InlineData("<tr><td colspan=2 style='width:120pt'>a</td><td style='width:60.0pt;height:2pt'>b</td></tr><tr><td style='width:60pt'>c</td><td style='width:60pt'>d</td><td>e</td></tr>", 80, 80, 80)] // Hangul
    [InlineData("<tr><td colspan=2 width=300>a</td><td width=50>b</td></tr><tr><td>c</td><td>d</td><td>e</td></tr>", 150, 150, 50)]
    [InlineData("<tr><td colspan=3 width=400>a</td></tr><tr><td width=100>c</td><td>d</td><td width=120>e</td></tr>", 100, 180, 120)]
    [InlineData("<col width=120><col><col style='width:60pt'><tr><td width=50>a</td><td width=130>b</td><td>c</td></tr>", 120, 130, 80)]
    [InlineData("<tr><td width='50%'>a</td><td width=1>b</td><td>c</td></tr>", 100, 100, 100)] // Control: no widths to go by
    public void ColumnWidths_ComeFromTheCells(string rows, double a, double b, double c)
    {
        var t = Html("<table>" + rows + "</table>").Blocks.OfType<TableBlock>().Single();
        Assert.Equal(new[] { a, b, c }, t.ColumnWidths.Select(w => Math.Round(w, 3)));
    }

    // Now that the cells' widths count: a column that states none is as wide as the table in it, as in a browser, and a table
    // is no wider than its cell. Ours name their columns, and keep what they were given.
    [AvaloniaFact]
    public void ATableInATable_FitsItsCell()
    {
        static double[][] Widths(string html)
        {
            var t = Html(html).Blocks.OfType<TableBlock>().Single();
            return [t.ColumnWidths.Select(w => Math.Round(w, 3)).ToArray(), t.Cells[0][0].Blocks.OfType<TableBlock>().Single().ColumnWidths.Select(w => Math.Round(w, 3)).ToArray()];
        }
        Assert.Equal([[600.0], [590]], Widths("<table><tr><td width=600><table><tr><td width=600>a</td></tr></table></td></tr></table>"));
        Assert.Equal([[510.0, 100], [300, 200]], Widths("<table><tr><td><table><tr><td width=300>a</td><td width=200>b</td></tr></table></td><td>c</td></tr></table>"));
        Assert.Equal([[255.0, 255], [500]], Widths("<table><tr><td colspan=2><table><tr><td width=500>a</td></tr></table></td></tr><tr><td>c</td><td>d</td></tr></table>"));
        Assert.Equal([[100.0], [200]], Widths("<table><col width=100><tr><td><table><col width=200><tr><td>a</td></tr></table></td></tr></table>")); // Control
    }

    // A hidden column still is one: its cells are there. The last of two declarations counts.
    [AvaloniaFact]
    public void AHiddenColumn_KeepsItsPlace()
    {
        var t = Html("<table><col width=72><col width=0 style='display:none;mso-width-source:userset'><col width=300><tr><td>a</td><td>b</td><td>c</td></tr></table>").Blocks.OfType<TableBlock>().Single();
        Assert.Equal(new[] { 72.0, 100, 300 }, t.ColumnWidths);
        Assert.Equal("shown", Shape(Html("<p style=\"display:none;display:block\">shown</p>")));
        Assert.Equal("", Shape(Html("<p style=\"display:block;display:none\">hidden</p>"))); // Control
    }

    // What an <li> says of its text is for the paragraphs in it, with a table in the item as without one.
    [AvaloniaFact]
    public void AnItemsStyle_ReachesItsText_BesideATable()
    {
        var p = (Paragraph)Html("<ul><li style=\"font-weight:bold;font-size:14pt\"><p>one</p><table><tr><td>t</td></tr></table></li></ul>").Blocks[0];
        var run = (Run)p.Inlines[0];
        Assert.Equal(("one", 14.0, 700), (run.Text, run.FontSize, (int)run.FontWeight));
    }

    // The line end that only parts text from a picture or a block in a <pre> is no line.
    [AvaloniaTheory]
    [InlineData("<pre>text\n<div>b</div></pre>", "text|b")]
    [InlineData("<pre>one\n\n<div>b</div>\nthree</pre>", "one\n|b|\nthree")]
    [InlineData("<pre>one\n<img width=200 height=100 src='data:image/png;base64,PNG'>\nthree</pre>", "one|<200x100>|three")]
    [InlineData("<pre><img width=200 height=100 src='data:image/png;base64,PNG'>\n</pre>", "<200x100>")]
    [InlineData("<pre>one\ntwo</pre>", "one\ntwo")] // Control
    public void ALineEndBesideABlock_InPre(string html, string shape) => Assert.Equal(shape, Shape(Html(html.Replace("PNG", Convert.ToBase64String(Convert.FromHexString(Png))))));

    // ---- found reading the RTF readers of the two controls again (2026-12-25) ------------------------------------------

    // A cell stood where its own edges put it: one with no edge, or with one not past the cell before, went in over that
    // cell, and its text was gone.
    [AvaloniaTheory]
    [InlineData(@"\trowd\cellx1000\cellx2000\pard\intbl a\cell b\cell\row\trowd\pard\intbl c\cell d\cell\row", "{a,b/c,d}")]
    [InlineData(@"\trowd\cellx1000\cellx2000\cellx3000\pard\intbl x\cell y\cell z\cell\row\trowd\cellx1000\pard\intbl a\cell b\cell c\cell\row", "{x,y,z/a,b,c}")]
    [InlineData(@"\trowd\cellx1000\cellx2000\pard\intbl a\cell b\cell\row\pard\intbl c\cell d\cell e\cell\row", "{a,b,/c,d,e}")]
    [InlineData(@"\trowd\cellx0\cellx1000\pard\intbl a\cell b\cell\row", "{a,b}")]
    [InlineData(@"\trowd\cellx2000\cellx1000\pard\intbl a\cell b\cell\row", "{a,,b}")]
    [InlineData(@"\trowd\cellx5000\pard\intbl\itap2 a\nestcell b\nestcell{\*\nesttableprops\trowd\cellx1000\cellx2000\nestrow}c\nestcell d\nestcell{\*\nesttableprops\trowd\nestrow}\pard\intbl\itap1\cell\row", "{{a,b/c,d}|}")]
    [InlineData(@"\trowd\cellx1000\cellx3000\pard\intbl a\cell b\cell\row\trowd\cellx3000\pard\intbl c\cell\row", "{a,b/c,}")] // Control: a merge
    public void ACellIsNeverPutOverAnother(string rtf, string shape) => Assert.Equal(shape + "|done", Shape(Rtf(rtf + @"\pard done\par")));

    // Edges going back and forth made a merge of each pair at one place, and each looked the whole table through.
    [AvaloniaFact]
    public void EdgesThatGoBackAndForth_DoNotHoldUpTheReader()
    {
        const int pairs = 4000;
        var t = new System.Text.StringBuilder(@"\trowd");
        for (int i = 1; i <= 1000; i++) t.Append(@"\cellx").Append(i * 10);
        t.Append(@"\cell\row").Insert(t.Length, @"\trowd\cell\row", 240).Append(@"\trowd").Insert(t.Length, @"\cellx1000\cellx3000", pairs).Insert(t.Length, @"\cell", pairs * 2).Append(@"\row\pard done\par");
        var time = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("done", Text((Paragraph)Rtf(t.ToString()).Blocks[^1]));
        Assert.True(time.Elapsed.TotalSeconds < 5, $"{time.Elapsed}");
    }

    // Text of a cell read before anything said there is a table: it was dropped, or left in front of the table.
    [AvaloniaTheory]
    [InlineData(@"\pard\intbl Hello\pard\intbl\itap2\trowd\cellx1000\pard\intbl a\cell\row", "{Hello|a}")]
    [InlineData(@"Hello\pard\itap2 World\par", "Hello|World")]
    [InlineData(@"\pard\intbl\itap2 x\nestcell{\*\nesttableprops\trowd\cellx1000\nestrow}\pard after\par", "{x}|after")]
    [InlineData(@"\pard\intbl p1\par p2\cell\trowd\cellx3000\row", "{p1|p2}")] // the row said what it is at its end only
    [InlineData(@"\pard\intbl\itap2 n0\nestcell n1\par n2\nestcell{\*\nesttableprops\trowd\cellx500\cellx1000\nestrow}\pard\intbl\cell\trowd\cellx3000\row", "{{n0,n1|n2}|}")]
    [InlineData(@"w0\nestcell w1\par", "{w0}|w1")] // cut off in a table in a table
    [InlineData(@"\trowd\cellx3000\pard\intbl a\par\itap2 b\nestcell c\par\itap3 d\par e\cell\row", "{a|{b}|c|d|e}")]
    [InlineData(@"\pard\intbl p1\par\pard p2\par", "p1|p2")] // Control: no table comes
    [InlineData(@"\pard\intbl p1\par p2\par", "p1|p2")] // Control
    public void TextBeforeItsTableIsKnown_IsKept(string rtf, string shape) => Assert.Equal(shape + "|done", Shape(Rtf(rtf + @"\pard done\par")));

    // A cell that says it goes on from the one above, with none above it to go on from, lost its own width.
    [AvaloniaTheory]
    [InlineData(@"\trowd\clvmrg\cellx2000\pard\intbl X\cell\row\trowd\cellx1000\cellx2000\pard\intbl a\cell b\cell\row", 0, 0)]
    [InlineData(@"\trowd\cellx1000\cellx3000\pard\intbl a\cell b\cell\row\trowd\cellx500\clvmrg\cellx3000\pard\intbl c\cell X\cell\row", 1, 1)]
    public void AMergeWithNothingAbove_KeepsItsWidth(string rtf, int row, int col)
    {
        var t = Assert.IsType<TableBlock>(Rtf(rtf + @"\pard").Blocks[0]);
        Assert.Equal("X", Text(t.Cells[row][col].Para));
        Assert.Equal((2, 1), t.SpanOf(row, col));
    }

    [AvaloniaFact]
    public void AContentsEntryWithNoPageNumber_IsNotText() => Assert.Equal("ab", Shape(Rtf(@"a{\tcn Chapter 1}b\par")));

    // The space before a link that starts with a picture is not the link's.
    [AvaloniaFact]
    public void TheSpaceBeforeALinkedPicture_IsNoLink()
    {
        var p = Html($"<div><b>a</b> <a href=\"https://example.org\">{Img(20, 20)}</a></div>").Blocks.OfType<Paragraph>().First();
        Assert.Equal("a [20x20]", Text(p));
        Assert.All(p.Inlines.OfType<Run>(), r => Assert.Null(r.NavigateUri));
    }
}
