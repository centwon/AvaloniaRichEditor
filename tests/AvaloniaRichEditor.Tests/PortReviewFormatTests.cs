using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>File-format defects the WinUI port's file-by-file review found, which this side had too (2026-12-22).</summary>
public class PortReviewFormatTests
{
    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };
    private static string T(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "\uFFFC"));
    private static string Shape(IEnumerable<Block> bs) => string.Join("|", bs.Select(x => x is Paragraph p ? T(p) : x.GetType().Name));
    private static FlowDocument Doc(params Block[] bs) { var d = new FlowDocument(); d.Blocks.AddRange(bs); return d; }
    private static FlowDocument Trip(FlowDocument d) => HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d));

    // ---- A blank line made in the editor holds an empty run ----

    [AvaloniaFact]
    public void Html_KeepsBlankLines_TwoCycles()
    {
        var once = Trip(Doc(P("a"), P(""), P(""), P("b")));
        Assert.Equal("a|||b", Shape(once.Blocks));
        Assert.Equal("a|||b", Shape(Trip(once).Blocks));
    }

    [AvaloniaFact]
    public void Html_KeepsABlankListItem()
    {
        var d = Doc(P("a"), P(""), P("b"));
        foreach (var p in d.Blocks.Cast<Paragraph>()) p.ListType = ListKind.Ordered;
        var back = Trip(Trip(d));
        Assert.Equal("a||b", Shape(back.Blocks));
        Assert.All(back.Blocks.Cast<Paragraph>(), p => Assert.Equal(ListKind.Ordered, p.ListType));
    }

    [AvaloniaFact]
    public void Html_KeepsBlankLinesInACell()
    {
        var tb = new TableBlock(1, 2);
        void Fill(int c, params Block[] bs) { tb.Cells[0][c].Blocks.Clear(); foreach (var b in bs) tb.Cells[0][c].Blocks.Add(b); }
        Fill(0, P("a"), P(""), P("b"));
        Fill(1, P(""), new TableBlock(1, 1)); // one paragraph only, so it goes out bare unless it is blank
        var back = Trip(Trip(Doc(P("x"), tb, P("y")))).Blocks.OfType<TableBlock>().Single();
        Assert.Equal("a||b", Shape(back.Cells[0][0].Blocks));
        Assert.Equal("|TableBlock", Shape(back.Cells[0][1].Blocks));
    }

    [AvaloniaFact]
    public void Html_ABlankLineIsWrittenTheSame_WithAndWithoutAnEmptyRun()
        => Assert.Equal(HtmlDocumentFormatter.ToHtml(Doc(new Paragraph())), HtmlDocumentFormatter.ToHtml(Doc(P(""))));

    // ---- The import bounds are per table; the document had none ----

    private static long Cells(FlowDocument d) => d.Blocks.OfType<TableBlock>().Sum(t => (long)t.Rows * t.Columns);

    [AvaloniaFact]
    public void Json_ManyPaddedTables_ShareOneBudget()
    {
        string one = "{\"Type\":\"Table\",\"Columns\":1000,\"Cells\":[" + string.Join(",", Enumerable.Repeat("[]", 250)) + "]}";
        var d = DocumentSerializer.DeserializeDocument("{\"Blocks\":[" + string.Join(",", Enumerable.Repeat(one, 20)) + "]}");
        Assert.Equal(20, d.Blocks.OfType<TableBlock>().Count());
        Assert.InRange(Cells(d), 1, TableBlock.MaxImportCells + 20 * 250);
    }

    [AvaloniaFact]
    public void Html_ManyPaddedTables_ShareOneBudget()
    {
        string one = "<table><tr><td colspan=1000>a</td></tr>" + string.Concat(Enumerable.Repeat("<tr><td>b</td></tr>", 249)) + "</table>";
        var d = HtmlDocumentFormatter.ParseHtml(string.Concat(Enumerable.Repeat(one, 5)));
        Assert.InRange(Cells(d), 1, TableBlock.MaxImportCells + 2 * 5 * 250);
    }

    [AvaloniaFact]
    public void Rtf_ManyPaddedTables_ShareOneBudget()
    {
        string one = "\\trowd" + string.Concat(Enumerable.Range(1, 1000).Select(i => "\\cellx" + i * 300)) + "\\intbl a\\cell\\row"
                   + string.Concat(Enumerable.Repeat("\\trowd\\cellx300\\intbl b\\cell\\row", 249)) + "\\pard x\\par";
        Assert.True(RtfDocumentFormatter.TryParse("{\\rtf1 " + string.Concat(Enumerable.Repeat(one, 5)) + "}", out var d, out _));
        Assert.Equal(5, d!.Blocks.OfType<TableBlock>().Count());
        Assert.InRange(Cells(d), 1, TableBlock.MaxImportCells + 2 * 5 * 250);
    }

    [Fact]
    public void Budget_NeverCutsRealCells()
    {
        var b = new ImportCellBudget();
        for (int i = 0; i < 100; i++) Assert.Equal(50, b.Columns(1000, 50, 50_000)); // 5 million real cells
        for (int i = 0; i < 20; i++) Assert.Equal(50, b.Columns(1000, 50, 25_000));  // half of each covered by merges
        b = new ImportCellBudget();
        Assert.Equal(1000, b.Columns(250, 1000, 0)); // a single table keeps the bounds it had
        Assert.Equal(1, b.Columns(250, 1000, 0));    // the allowance is gone
        Assert.Equal(4, b.Columns(250, 4, 1000));    // a full table after that is still whole
    }
}

public class PortReviewHtmlTests
{
    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };
    private static string T(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));
    private static string Shape(FlowDocument d) => string.Join("|", d.Blocks.Select(x => x is Paragraph p ? T(p) : x.GetType().Name));
    private static FlowDocument Doc(params Block[] bs) { var d = new FlowDocument(); d.Blocks.AddRange(bs); return d; }
    private static FlowDocument Trip(FlowDocument d) => HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(d));

    [AvaloniaFact]
    public void EditorBlankLine_SurvivesHtml() => Assert.Equal("a||b", Shape(Trip(Doc(P("a"), P(""), P("b")))));

    [AvaloniaFact]
    public void BlankListItem_SurvivesHtml()
    {
        var d = Doc(P("a"), P(""), P("b"));
        foreach (var p in d.Blocks.Cast<Paragraph>()) p.ListType = ListKind.Ordered;
        Assert.Equal("a||b", Shape(Trip(d)));
    }

    [AvaloniaFact]
    public void CaptionText_IsKept()
        => Assert.Contains("Title", HtmlDocumentFormatter.ToHtml(HtmlDocumentFormatter.ParseHtml("<table><caption>Title</caption><tr><td>x</td></tr></table>")));

    [AvaloniaFact]
    public void TwoParagraphsInOneListItem_AreNotJoined()
        => Assert.DoesNotContain("firstsecond", Shape(HtmlDocumentFormatter.ParseHtml("<ul><li><p>first</p><p>second</p></li></ul>")));

    [AvaloniaFact]
    public void ColSpan_WidensTheRightColumns()
    {
        var tb = HtmlDocumentFormatter.ParseHtml("<table><col width=200><col width=64 span=2><col width=150><tr><td>a<td>b<td>c<td>d</tr></table>").Blocks.OfType<TableBlock>().Single();
        Assert.Equal("200,64,64,150", string.Join(",", tb.ColumnWidths));
    }

    [AvaloniaFact]
    public void MsoBidiFontSize_IsNotTheFontSize()
    {
        var r = HtmlDocumentFormatter.ParseHtml("<p><span style='mso-bidi-font-size:16.0pt'>x</span></p>").Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First();
        Assert.Equal(10, r.FontSize);
    }

    [AvaloniaFact]
    public void CellStyle_BoldIsInherited()
    {
        var tb = HtmlDocumentFormatter.ParseHtml("<table><tr><td style=\"font-weight:bold\">x</td></tr></table>").Blocks.OfType<TableBlock>().Single();
        Assert.True(tb.Cells[0][0].Para.Inlines.OfType<Run>().First().FontWeight >= FontWeight.SemiBold);
    }

    [AvaloniaFact]
    public void DtDd_AreNotJoined()
        => Assert.DoesNotContain("TermDef", Shape(HtmlDocumentFormatter.ParseHtml("<dl><dt>Term</dt><dd>Def</dd></dl>")));

    [AvaloniaFact]
    public void DivBr_IsOneBlankLine()
        => Assert.Equal("a||b", Shape(HtmlDocumentFormatter.ParseHtml("<div>a</div><div><br></div><div>b</div>")));

    [AvaloniaFact]
    public void TrailingBr_AddsNoLine()
        => Assert.Equal("text", Shape(HtmlDocumentFormatter.ParseHtml("<p>text<br></p>")));

    // Twice: what a cycle adds or drops shows on the second.
    [AvaloniaTheory]
    [InlineData("text\n")] [InlineData("a\nb\n")] [InlineData("a\n\n")] [InlineData("\n")] [InlineData("\n\n")]
    public void ASoftBreakAtTheEnd_IsKept_TwoCycles(string text)
    {
        var tb = new TableBlock(1, 1); tb.Cells[0][0].Blocks.Clear(); tb.Cells[0][0].Blocks.Add(P(text));
        var li = P(text); li.ListType = ListKind.Bullet;
        var d = Trip(Trip(Doc(P(text), li, tb, P("end"))));
        Assert.Equal(text + "|" + text + "|TableBlock|end", Shape(d));
        Assert.Equal(text, string.Concat(d.Blocks.OfType<TableBlock>().Single().Cells[0][0].Blocks.OfType<Paragraph>().Select(T)));
    }

    [AvaloniaFact]
    public void ListItemWithTwoParagraphs_IsOneItemOnTwoLines()
    {
        var d = HtmlDocumentFormatter.ParseHtml("<ol><li><p>first</p> <p>second</p></li><li>third</li></ol>");
        Assert.Equal("first\nsecond|third", Shape(d));
        Assert.Equal("first\nsecond|third", Shape(Trip(Trip(d))));
    }

    [AvaloniaFact]
    public void Caption_GoesAbove_OrBelowWhenItSaysSo()
    {
        Assert.Equal("Title|TableBlock", Shape(HtmlDocumentFormatter.ParseHtml("<p>x</p><table><caption>Title</caption><tr><td>x</td></tr></table><p>y</p>")).Replace("x|", "").Replace("|y", ""));
        Assert.Equal("TableBlock|Title", Shape(HtmlDocumentFormatter.ParseHtml("<p>x</p><table><caption style='caption-side:bottom'>Title</caption><tr><td>x</td></tr></table><p>y</p>")).Replace("x|", "").Replace("|y", ""));
    }

    [AvaloniaFact]
    public void Center_IsCentred()
        => Assert.Equal(Avalonia.Media.TextAlignment.Center, HtmlDocumentFormatter.ParseHtml("<center>x</center>").Blocks.OfType<Paragraph>().First(p => T(p) == "x").TextAlignment);

    [AvaloniaFact]
    public void ColgroupSpan_SetsEachWidth()
    {
        var tb = HtmlDocumentFormatter.ParseHtml("<table><colgroup span=2 width=90></colgroup><colgroup width=150></colgroup><tr><td>a<td>b<td>c</tr></table>").Blocks.OfType<TableBlock>().Single();
        Assert.Equal("90,90,150", string.Join(",", tb.ColumnWidths));
    }
}

public class PortReviewRtfTests
{
    [AvaloniaFact]
    public void ACutOffNestedTable_DoesNotGetIntoTheNextTable()
    {
        const string cut = @"{\rtf1 \trowd\cellx3000\intbl a\cell\row\pard\intbl\itap2 LOST\nestcell{\*\nesttableprops\trowd\cellx2000\nestrow}\pard between\par"
                         + @"\trowd\cellx3000\intbl b\cell\row\pard end\par}";
        Assert.True(RtfDocumentFormatter.TryParse(cut, out var d, out _));
        var tables = d!.Blocks.OfType<TableBlock>().ToList();
        // On its own, where it stood: its text was thrown away.
        Assert.Equal(new[] { "a", "LOST", "b" }, tables.Select(t => string.Concat(t.Cells[0][0].Para.Inlines.OfType<Run>().Select(r => r.Text))));
        Assert.All(tables, t => Assert.DoesNotContain(t.Cells[0][0].Blocks, b => b is TableBlock));
    }

    [AvaloniaFact]
    public void TextAfterAnInlineTableInACell_KeepsItsAlignment_TwoCycles()
    {
        var tb = new TableBlock(1, 1);
        var host = tb.Cells[0][0].Para;
        host.TextAlignment = TextAlignment.Center;
        host.Inlines.Clear();
        host.Inlines.Add(new Run { Text = "head" });
        host.Inlines.Add(new InlineTable { Table = new TableBlock(1, 1) });
        host.Inlines.Add(new Run { Text = "tail" });
        var d = new FlowDocument();
        d.Blocks.Add(tb);
        for (int i = 0; i < 2; i++)
        {
            Assert.True(RtfDocumentFormatter.TryParse(RtfDocumentFormatter.Write(d), out var back, out _));
            d = back!;
            var texts = d.Blocks.OfType<TableBlock>().Single().Cells[0][0].Blocks.OfType<Paragraph>()
                .Select(p => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)) + ":" + p.TextAlignment);
            Assert.Equal("head:Center|tail:Center", string.Join("|", texts));
        }
    }

    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };
    private static string T(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "\uFFFC"));
    private static string Shape(System.Collections.Generic.IEnumerable<Block> bs) => string.Join("|", bs.Select(x => x is Paragraph p ? T(p) : x.GetType().Name));
    private static FlowDocument Doc(params Block[] bs) { var d = new FlowDocument(); d.Blocks.AddRange(bs); return d; }
    private static FlowDocument Trip(FlowDocument d) => Read(RtfDocumentFormatter.Write(d));
    private static FlowDocument Read(string s) { Assert.True(RtfDocumentFormatter.TryParse(s, out var d, out var e), e?.ToString()); return d!; }
    private static TableBlock Cell(params Block[] bs) { var t = new TableBlock(1, 1); t.Cells[0][0].Blocks.Clear(); t.Cells[0][0].Blocks.AddRange(bs); return t; }

    [AvaloniaFact]
    public void PardEach() => Assert.Equal("one|two", Shape(Read(@"{\rtf1\ansi\pard\qc one\par\pard two\par}").Blocks));
    [AvaloniaFact]
    public void AlignmentCarriesAcrossPar() => Assert.Equal(TextAlignment.Center, ((Paragraph)Read(@"{\rtf1\ansi\pard\qc one\par two\par}").Blocks[1]).TextAlignment);
    [AvaloniaFact]
    public void Listtext_IsNotBodyText() => Assert.Equal("item", Shape(Read(@"{\rtf1\ansi\pard{\listtext\'b7\tab}item\par}").Blocks));
    [AvaloniaFact]
    public void BackslashNewline_IsAParagraph() => Assert.Equal("one|two", Shape(Read("{\\rtf1\\ansi one\\\ntwo\\par}").Blocks));
    [AvaloniaFact]
    public void TwoNestedTablesInACell()
    {
        var a = new TableBlock(1, 1); a.Cells[0][0].Para.Inlines.Add(new Run { Text = "A" }); var b = new TableBlock(1, 1); b.Cells[0][0].Para.Inlines.Add(new Run { Text = "B" });
        var t = Trip(Doc(P("x"), Cell(P("p1"), a, P("p2"), b, P("p3")))).Blocks.OfType<TableBlock>().Single();
        Assert.Equal("p1|TableBlock|p2|TableBlock|p3", Shape(t.Cells[0][0].Blocks));
    }
    [AvaloniaFact]
    public void NestedTable_KeepsCellShading()
    {
        var a = new TableBlock(1, 1); a.Cells[0][0].Para.Inlines.Add(new Run { Text = "A" }); a.Cells[0][0].Background = new SolidColorBrush(Color.FromArgb(255, 255, 0, 0));
        var t = Trip(Doc(P("x"), Cell(P("p1"), a, P("p2")))).Blocks.OfType<TableBlock>().Single();
        Assert.NotNull(t.Cells[0][0].Blocks.OfType<TableBlock>().Single().Cells[0][0].Background);
    }
    [AvaloniaTheory] [InlineData(true)] [InlineData(false)] public void BlankParagraphInACell(bool withRun)
    {
        var t = Trip(Doc(P("x"), Cell(P("a"), withRun ? P("") : new Paragraph(), P("b")))).Blocks.OfType<TableBlock>().Single();
        Assert.Equal("a||b", Shape(t.Cells[0][0].Blocks));
    }
    [AvaloniaFact]
    public void TwoAdjacentInlineTables()
    {
        var p = P("x"); foreach (var s in "AB") { var it = new InlineTable { Table = new TableBlock(1, 1) }; it.Table.Cells[0][0].Para.Inlines.Add(new Run { Text = s.ToString() }); p.Inlines.Add(it); }
        Assert.Equal(2, Trip(Doc(p)).Blocks.OfType<Paragraph>().SelectMany(q => q.Inlines).OfType<InlineTable>().Count());
    }
    [AvaloniaFact]
    public void InlineTableLine_KeepsAlignment()
    {
        var p = new Paragraph { TextAlignment = TextAlignment.Center }; p.Inlines.Add(new InlineTable { Table = new TableBlock(1, 1) });
        Assert.Equal(TextAlignment.Center, Trip(Doc(p)).Blocks.OfType<Paragraph>().First(q => q.Inlines.OfType<InlineTable>().Any()).TextAlignment);
    }
    [AvaloniaFact]
    public void CentredHeader_DoesNotCentreTheBody() => Assert.Equal(TextAlignment.Left, ((Paragraph)Read(@"{\rtf1\ansi{\header \qc Title\par}body\par}").Blocks[0]).TextAlignment);
    [AvaloniaFact]
    public void InternalLink() => Assert.DoesNotContain(Read(@"{\rtf1\ansi{\field{\*\fldinst HYPERLINK \\l ""bm""}{\fldrslt x}}\par}").Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Run>(), r => r.NavigateUri == "\\l");

    [AvaloniaFact]
    public void Pard_EndsWhatAParagraphPassedOn()
    {
        var b = Read(@"{\rtf1\ansi\pard\qc\li600 one\par two\par\pard three\par}").Blocks.Cast<Paragraph>().ToList();
        Assert.Equal((TextAlignment.Center, 40.0), (b[1].TextAlignment, b[1].Indent));
        Assert.Equal((TextAlignment.Left, 0.0), (b[2].TextAlignment, b[2].Indent));
    }

    [AvaloniaTheory]
    [InlineData(@"\'b7", 0, ListKind.Bullet, ListMarkerStyle.Default)]
    [InlineData("o", 1, ListKind.Bullet, ListMarkerStyle.Circle)]
    [InlineData("1.", 0, ListKind.Ordered, ListMarkerStyle.Default)]
    [InlineData("2)", 0, ListKind.Ordered, ListMarkerStyle.DecimalParen)]
    [InlineData("a.", 1, ListKind.Ordered, ListMarkerStyle.LowerAlpha)]
    [InlineData("iv.", 2, ListKind.Ordered, ListMarkerStyle.LowerRoman)]
    public void WordList_ComesInAsAList(string marker, int level, ListKind kind, ListMarkerStyle style)
    {
        var p = (Paragraph)Read($@"{{\rtf1\ansi{{\listtext\pard\plain {marker}\tab}}\pard\ls1\ilvl{level}\fi-360\li{720 * (level + 1)} item\par\pard after\par}}").Blocks[0];
        Assert.Equal(("item", kind, level, style, 0.0), (T(p), p.ListType, p.ListLevel, p.ListMarker, p.Indent));
    }

    // WordPad states the list once and repeats only the marker text; Word's compatible lists state both every time.
    [AvaloniaTheory]
    [InlineData(@"\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent0{\pntxtb\'B7}}\fi-360\li720 one\par{\pntext\f1\'B7\tab}two\par\pard after\par", "Bullet")]
    [InlineData(@"{\pntext\pard 1.\tab}\pard\fi-440\li720{\*\pn\pnlvlbody\ilvl0\ls2{\pntxta .}}\ls2 one\par{\pntext\pard 2.\tab}\pard\fi-440\li720{\*\pn\pnlvlbody\ilvl0\ls2{\pntxta .}}\ls2 two\par\pard after\par", "Ordered")]
    public void OlderList_HangsInTheListsOwnGutter(string body, string kind)
    {
        var b = Read(@"{\rtf1\ansi" + body + "}").Blocks.Cast<Paragraph>().ToList();
        Assert.Equal($"one:{kind}:0|two:{kind}:0|after:None:0", string.Join("|", b.Select(p => $"{T(p)}:{p.ListType}:{p.Indent}")));
    }

    // What Hangul 2022 puts on the clipboard for a list: no marker text, only \lsN and the list tables.
    private const string HangulLists = @"{\*\listtable{\list\listhybrid{\listlevel\levelnfc23\levelnfcn23\levelstartat1{\leveltext\leveltemplateid10000\'01{\uc0\u108 ?};}{\levelnumbers;}\hich\af4 }\listid1}"
        + @"{\list{\listlevel\levelnfc0\levelnfcn0{\leveltext\leveltemplateid10001\'02\'00.;}{\levelnumbers\'01;}}{\listlevel\levelnfc24\levelnfcn24{\leveltext\'02\'01.;}{\levelnumbers\'01;}}"
        + @"{\listlevel\levelnfc0{\leveltext\'02\'02);}{\levelnumbers\'01;}}{\listlevel\levelnfc4{\leveltext\'02\'03.;}}{\listlevel\levelnfc0{\leveltext\'00;}{\levelnumbers;}}\listid2}{\*\listpicture}}"
        + @"{\*\listoverridetable {\listoverride\listoverridecount0\listid1\ls1}{\listoverride\listoverridecount0\listid2\ls2}}";

    [AvaloniaTheory]
    [InlineData(@"\ls1\ilvl0\fi-240\li240", "item:Bullet:Default:0:0")]
    [InlineData(@"\ls1\ilvl2\fi-240\li2400", "item:Bullet:Default:2:16")] // one level defined, used deeper
    [InlineData(@"\ls2\ilvl0\li240", "item:Ordered:Default:0:0")]
    [InlineData(@"\ls2\ilvl1\li240", "item:Ordered:Default:1:0")]
    [InlineData(@"\ls2\ilvl2\li240", "item:Ordered:DecimalParen:2:0")]
    [InlineData(@"\ls2\ilvl3\li240", "item:Ordered:LowerAlpha:3:0")]
    [InlineData(@"\ls2\ilvl4\li240", "item:None:Default:0:16")]             // a level that shows nothing
    [InlineData(@"\ls9\ilvl0\li240", "item:None:Default:0:16")]             // no such list
    [InlineData(@"\li240", "item:None:Default:0:16")]
    public void ListTables_SayWhatAListIs_WhenNoMarkerTextDoes(string props, string expected)
    {
        var b = Read(@"{\rtf1\ansi" + HangulLists + @"\pard before\par\pard" + props + @" item\par\pard after\par}").Blocks.Cast<Paragraph>().ToList();
        Assert.Equal("before|" + expected + "|after", $"{T(b[0])}|{T(b[1])}:{b[1].ListType}:{b[1].ListMarker}:{b[1].ListLevel}:{b[1].Indent}|{T(b[2])}");
        Assert.Equal((ListKind.None, ListKind.None, 3), (b[0].ListType, b[2].ListType, b.Count));
    }

    [AvaloniaFact]
    public void MarkerText_WinsOverTheListTables()
    {
        var p = (Paragraph)Read(@"{\rtf1\ansi" + HangulLists + @"{\listtext a)\tab}\pard\ls1\ilvl0\li720 item\par}").Blocks[0];
        Assert.Equal(("item", ListKind.Ordered, ListMarkerStyle.LowerAlpha, 0.0), (T(p), p.ListType, p.ListMarker, p.Indent));
    }

    [AvaloniaFact]
    public void ListTable_HoldsWithoutPard_AndSurvivesTwoCycles()
    {
        var d = Read(@"{\rtf1\ansi" + HangulLists + @"\pard\ls2\ilvl0\li720 one\par two\par\pard after\par}");
        for (int cycle = 0; cycle < 3; cycle++, d = Trip(d))
            Assert.Equal("one:Ordered:0|two:Ordered:0|after:None:0", string.Join("|", d.Blocks.Cast<Paragraph>().Select(p => $"{T(p)}:{p.ListType}:{p.Indent}")));
    }

    [AvaloniaFact]
    public void WordList_DoesNotRunOnIntoTheNextParagraph()
    {
        var b = Read(@"{\rtf1\ansi{\listtext 1.\tab}\pard\ls1\li720 one\par{\listtext 2.\tab}\pard\ls1\li720 two\par\pard after\par}").Blocks.Cast<Paragraph>().ToList();
        Assert.Equal("Ordered,Ordered,None", string.Join(",", b.Select(p => p.ListType)));
        Assert.Equal("one|two|after", Shape(b));
    }

    [AvaloniaTheory]
    [InlineData(@"HYPERLINK ""https://x.com/a"" \\l ""bm""", "https://x.com/a#bm")]
    [InlineData(@"HYPERLINK \\o ""a tip"" ""https://x.com/a""", "https://x.com/a")]
    [InlineData(@"HYPERLINK ""https://x.com/a""", "https://x.com/a")]
    [InlineData(@"HYPERLINK \\l ""bm""", null)]
    public void FieldSwitches_AreNotTheAddress(string inst, string? url)
        => Assert.Equal(url, Read(@"{\rtf1\ansi{\field{\*\fldinst " + inst + @"}{\fldrslt x}}\par}").Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First().NavigateUri);

    [AvaloniaFact]
    public void NestedTable_KeepsItsWidthsAndMerges_TwoCycles()
    {
        var a = new TableBlock(2, 2); a.ColumnWidths[0] = 60; a.ColumnWidths[1] = 140; a.MergeCells(0, 0, 0, 1); a.Cells[1][1].Para.Inlines.Add(new Run { Text = "A" });
        var t = Trip(Trip(Doc(P("x"), Cell(P("p1"), a, P("p2"))))).Blocks.OfType<TableBlock>().Single().Cells[0][0].Blocks.OfType<TableBlock>().Single();
        Assert.Equal("60,140", string.Join(",", t.ColumnWidths.Select(w => System.Math.Round(w))));
        Assert.Equal((2, "A"), (t.SpanOf(0, 0).cs, T(t.Cells[1][1].Para)));
    }

    [AvaloniaFact]
    public void PictureInACell_DoesNotTakeTheAlignmentBefore()
    {
        var c = P("centred"); c.TextAlignment = TextAlignment.Center;
        var t = Trip(Trip(Doc(P("x"), Cell(c, new DividerBlock(), P("left"))))).Blocks.OfType<TableBlock>().Single();
        Assert.Equal("Center,Left", string.Join(",", t.Cells[0][0].Blocks.OfType<Paragraph>().Where(p => T(p).Length > 1).Select(p => p.TextAlignment)));
    }

    // A paragraph's format now runs on until \pard, so everything the writer puts after a list or a centred line has to end it.
    [AvaloniaFact]
    public void OwnListsAndAlignment_EndWhereTheyShould_TwoCycles()
    {
        static string One(Block b) => b switch
        {
            Paragraph p => $"{string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "*"))}:{p.TextAlignment}:{p.ListType}{p.ListLevel}",
            TableBlock t => "(" + string.Join(" ", t.Cells[0][0].Blocks.Select(One)) + ")",
            _ => b.GetType().Name,
        };
        Paragraph Item() { var p = P("li"); p.ListType = ListKind.Bullet; p.ListLevel = 1; return p; }
        Paragraph Centred() { var p = P("cc"); p.TextAlignment = TextAlignment.Center; return p; }
        var img = new ImageBlock { Width = 20, Height = 20 };
        img.SetImageData(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="), "image/png");
        var d = Doc(Item(), P("plain"), Cell(Centred(), img, P("after"), Item(), P("z")), P("end"));
        const string expected = "li:Left:Bullet1|plain:Left:None0|(cc:Center:None0 *:Left:None0 after:Left:None0 li:Left:Bullet1 z:Left:None0)|end:Left:None0";
        for (int cycle = 0; cycle < 2; cycle++) { d = Trip(d); Assert.Equal(expected, string.Join("|", d.Blocks.Select(One))); }
    }
}
