using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Paragraph tab stops (issue #132): the model, JSON and RTF, where a tab goes on a line, and editing around one.
/// The layout rules are Word's; TabStopWordTests (render project) compares whole lines with what Word does.</summary>
public class TabStopTests
{
    private static Paragraph P(string text, params TabStop[] stops) => new() { TabStops = stops, Inlines = { new Run { Text = text } } };
    private static TabStop L(double x) => new(x);
    private static TabStop R(double x) => new(x, TabAlignment.Right);
    private static TabStop C(double x) => new(x, TabAlignment.Center);
    private static TabStop D(double x) => new(x, TabAlignment.Decimal);
    private static RichEditor Editor(params Block[] blocks) => new() { PageSize = RichEditorPageSize.Continuous, Document = TestHelpers.Doc(blocks) };

    // ---- the model ----------------------------------------------------------

    [Fact]
    public void Stops_AreKeptInOrder_EachPositionOnce_NoneThatCannotBe()
    {
        var p = new Paragraph { TabStops = [R(300), L(100), C(100), L(-1), L(double.NaN), L(double.PositiveInfinity), L(0)] };
        Assert.Equal([L(0), L(100), R(300)], p.TabStops);
    }

    [Fact]
    public void AParagraph_KeepsNoMoreStopsThanWord()
    {
        var p = new Paragraph { TabStops = Enumerable.Range(1, 1000).Select(i => L(i)).ToArray() };
        Assert.Equal(64, p.TabStops.Count);
        Assert.Equal(64, p.TabStops[^1].Position);
    }

    [Fact]
    public void TheListGiven_IsCopied()
    {
        var list = new List<TabStop> { L(100) };
        var p = new Paragraph { TabStops = list };
        list.Add(L(200));
        Assert.Equal([L(100)], p.TabStops);
    }

    [AvaloniaFact]
    public void Enter_AndUndo_KeepTheStops()
    {
        var p = P("a\tb", L(100), R(300));
        var ed = Editor(p);
        ed.Document!.DefaultTabStop = 60;
        Caret(ed, p, 3);
        Press(ed, Key.Enter);
        Assert.All(ed.Document.Blocks.OfType<Paragraph>().Take(2), q => Assert.Equal([L(100), R(300)], q.TabStops));
        ed.Undo();
        Assert.Equal([L(100), R(300)], Assert.IsType<Paragraph>(ed.Document.Blocks[0]).TabStops);
        Assert.Equal(60, ed.Document.DefaultTabStop);
    }

    // ---- JSON ---------------------------------------------------------------

    private static JsonElement FirstBlock(FlowDocument d) => JsonDocument.Parse(DocumentSerializer.Serialize(d)).RootElement.GetProperty("Blocks")[0];
    private static Paragraph Read(string tabStops)
        => (Paragraph)DocumentSerializer.Deserialize("""{"Version":"1.0","Blocks":[{"Inlines":[],"TabStops":""" + tabStops + "}]}").Blocks[0];

    [Fact]
    public void Json_WritesWhatIsNotTheDefault()
    {
        var d = TestHelpers.Doc(P("a", L(96), new TabStop(240.5, TabAlignment.Right, TabLeader.Dot), D(300)));
        d.DefaultTabStop = 72;
        Assert.Equal("""[{"Position":96},{"Position":240.5,"Align":"Right","Leader":"Dot"},{"Position":300,"Align":"Decimal"}]""",
            FirstBlock(d).GetProperty("TabStops").GetRawText());
        var back = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(d));
        Assert.Equal(((Paragraph)d.Blocks[0]).TabStops, ((Paragraph)back.Blocks[0]).TabStops);
        Assert.Equal(72, back.DefaultTabStop);
    }

    [Fact]
    public void Json_OfADocumentWithoutStops_IsWhatItWas()
    {
        string json = DocumentSerializer.Serialize(TestHelpers.Doc(P("a")));
        Assert.DoesNotContain("Tab", json);
        var back = DocumentSerializer.Deserialize(json);
        Assert.Empty(((Paragraph)back.Blocks[0]).TabStops);
        Assert.True(double.IsNaN(back.DefaultTabStop));
    }

    [Theory]
    [InlineData("""[null,{"Position":200},{"Position":-5},{"Position":100,"Align":"Start","Leader":"Wave"},{"Position":100,"Align":"Right"},{}]""", "0 100 200")]
    [InlineData("[]", "")]
    [InlineData("null", "")]
    public void Json_StopsThatMakeNoSense_AreLeftOutOrRead_AsPlainOnes(string json, string positions)
        => Assert.Equal(positions.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => L(double.Parse(x))), Read(json).TabStops);

    [Theory]
    [InlineData("0")]
    [InlineData("-48")]
    public void Json_ADefaultStopThatIsNoDistance_IsNone(string value)
        => Assert.True(double.IsNaN(DocumentSerializer.Deserialize("""{"Version":"1.0","Blocks":[],"DefaultTabStop":""" + value + "}").DefaultTabStop));

    // ---- RTF ----------------------------------------------------------------

    private static FlowDocument Rtf(string body) => RtfDocumentFormatter.Parse(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}" + body + "}");
    private static Paragraph[] Paragraphs(FlowDocument d) => d.Blocks.OfType<Paragraph>().ToArray();

    [AvaloniaFact]
    public void Rtf_StopsOfEveryKind()
    {
        var p = Paragraphs(Rtf(@"\deftab720\pard\tqr\tldot\tx9000\tx1500\tqc\tlhyph\tx3000\tqdec\tlul\tx4500 a\par"))[0];
        Assert.Equal([L(100), new TabStop(200, TabAlignment.Center, TabLeader.Hyphen), new TabStop(300, TabAlignment.Decimal, TabLeader.Underline),
            new TabStop(600, TabAlignment.Right, TabLeader.Dot)], p.TabStops);
        Assert.Equal(48, Rtf(@"\deftab720 a").DefaultTabStop);
    }

    // \tx counts from the margin; the model, like the text it is for, from where the paragraph's text starts. What lies left
    // of that no tab can reach.
    [AvaloniaTheory]
    [InlineData(@"\li600\tx300\tx600\tx1500")]
    [InlineData(@"\tx300\tx600\tx1500\li600")]
    public void Rtf_AnIndentedParagraph_HasItsStopsFromTheText(string format)
        => Assert.Equal([L(0), L(60)], Paragraphs(Rtf(@"\pard" + format + @" a\par"))[0].TabStops);

    [AvaloniaFact]
    public void Rtf_StopsHoldUntilPard_AndEndWithTheirGroup()
    {
        var p = Paragraphs(Rtf(@"\pard\tx1500 a\par b\par{\pard\tx3000 c\par}d\par\pard e\par"));
        Assert.Equal(["a", "b", "c", "d", "e"], p.Select(x => x.Text()));
        Assert.Equal([100, 100, 200, 100, null], p.Select(x => x.TabStops.Count == 0 ? (double?)null : x.TabStops.Single().Position));
    }

    // A file may end inside its last paragraph while that is still in the group that gave it its stops (files WPTools wrote,
    // issue #132): the braces that close the file are not the end of the paragraph's format. Word takes them for it and
    // shows that line without its stops, its alignment and its indent (Word 16, 2026-12-30).
    [AvaloniaFact]
    public void Rtf_TheLastParagraph_ClosedOnlyByTheFilesBraces_KeepsItsStops()
    {
        static string Read(string rtf) => string.Join(" | ", Paragraphs(RtfDocumentFormatter.Parse(rtf)).Select(p =>
            $"{p.Text().Replace('\t', '>')} {p.TextAlignment} {p.Indent} [{string.Join(",", p.TabStops.Select(s => s.Position))}]"));
        Assert.Equal("a>b Left 0 [96] | c>d Left 0 [96]", Read(@"{\rtf1\ansi{\pard\tx1440 a\tab b\par c\tab d}}"));
        Assert.Equal("a>b Center 48 [48] | c>d Center 48 [48]", Read("{\\rtf1\\ansi{{\\pard\\qc\\li720\\tx1440 a\\tab b\\par {\\b c\\tab d}}\r\n}\r\n}\r\n\0"));
        Assert.Equal("x Right 0 [192] | a Center 0 [96] | c Center 0 [96]", Read(@"{\rtf1\ansi\pard\qr\tx2880 x\par{\pard\qc\tx1440 a\par c}}"));
        Assert.Equal("a Center 0 [96] | c Center 0 [96]", Read(@"{\rtf1\ansi{\pard\qc\tx1440 a\par c}")); // cut short
        // Controls: a mark, text or a group after the paragraph's own group is where its format ended, as in Word.
        Assert.Equal("a Center 0 [96] | c Left 0 []", Read(@"{\rtf1\ansi{\pard\qc\tx1440 a\par c}\par}"));
        Assert.Equal("a Center 0 [96] | c e Left 0 []", Read(@"{\rtf1\ansi{\pard\qc\tx1440 a\par c} e}"));
        Assert.Equal("a Center 0 [96] | c e Left 0 []", Read(@"{\rtf1\ansi{\pard\qc\tx1440 a\par c}{ e}}"));
        Assert.Equal("A Center 0 [96] | B Left 0 []", Read(@"{\rtf1\ansi\pard{\pard\qc\tx1440 A\par}B}"));
    }

    [AvaloniaFact]
    public void Rtf_InACell_AndNotFromAHeader()
    {
        var d = Rtf(@"{\header\pard\tx3000 h\par}\trowd\cellx4000\pard\intbl\tx1500 a\par b\cell\row\pard c\par");
        var cell = d.Blocks.OfType<TableBlock>().Single().Cells[0][0];
        Assert.All(cell.Blocks.OfType<Paragraph>(), p => Assert.Equal([L(100)], p.TabStops));
        Assert.All(Paragraphs(d), p => Assert.Empty(p.TabStops));
    }

    // Where the text starts can change while the stops stay, and the other way round.
    [AvaloniaFact]
    public void Rtf_AnIndentThatChanges_MovesTheStopsWithIt()
    {
        static double[] At(string body) => Paragraphs(Rtf(body)).Select(p => p.TabStops.Single().Position).ToArray();
        Assert.Equal(new[] { 100.0, 60 }, At(@"\pard\tx1500 a\par\li600 b\par"));
        Assert.Equal(new[] { 60.0, 100 }, At(@"\pard\li600\tx1500 a\par\pard\tx1500 b\par"));
        Assert.Equal(new[] { 80.0, 60, 80 }, At(@"\pard\li300\tx1500 a\par{\li600 b\par}c\par"));
        // A list item's own \li holds the marker's gutter too, so the indent can stay while the \li it came from changes:
        // the group that opens after it must not take the last one's.
        Assert.Equal(new[] { 180.0, 180 }, At(@"\pard{\*\arlvl0}\li1020\tx3000{\*\armkb0}\tab {}\li300 {y\par}z\par"));
    }

    [AvaloniaFact]
    public void Rtf_AHeadersStops_AreNotTheBodys()
        => Assert.Equal(new[] { L(100) }, Paragraphs(Rtf(@"{\header\tqr\tx3000\tqr\tldot h\par}\tx1500 a\par"))[0].TabStops);

    // Each stop read makes a new list; past what a paragraph keeps there is nothing to make one for.
    [AvaloniaFact]
    public void Rtf_StopsPastTheLast_CostNothing()
    {
        string rtf = @"{\rtf1\pard" + string.Concat(Enumerable.Range(1, 5000).Select(i => $@"\tx{i}")) + @" a\par}";
        RtfDocumentFormatter.Parse(rtf);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(64, Paragraphs(RtfDocumentFormatter.Parse(rtf))[0].TabStops.Count);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 1, 5_000_000);
    }

    // The tab after a list's marker has a stop of its own in the file, ours and Word's: nobody gave the item one.
    [AvaloniaTheory]
    [InlineData(ListKind.Bullet, 0)]
    [InlineData(ListKind.Ordered, 3)]
    public void Rtf_AListItem_ComesBackWithTheStopsItHad(ListKind kind, int level)
    {
        foreach (TabStop[] stops in new TabStop[][] { [], [L(100), R(300)] })
        {
            var p = P("a\tb", stops);
            (p.ListType, p.ListLevel, p.Indent) = (kind, level, 20);
            var back = Paragraphs(RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(TestHelpers.Doc(p))))[0];
            Assert.Equal(stops, back.TabStops);
            Assert.Equal((kind, level, 20, "a\tb"), (back.ListType, back.ListLevel, back.Indent, back.Text()));
        }
    }

    [AvaloniaFact]
    public void Rtf_AWordListItem_HasNoStop()
    {
        var p = Paragraphs(Rtf(@"{\listtext\pard\plain\f0 1.\tab}\pard\fi-360\li720\tx720\ls1 one\par"))[0];
        Assert.Equal(ListKind.Ordered, p.ListType);
        Assert.Empty(p.TabStops);
    }

    [AvaloniaFact]
    public void Rtf_RoundTrip_IsTheSame_AndStaysTheSame()
    {
        var p = P("a\tb\tc", L(0), new TabStop(33.4, TabAlignment.Decimal, TabLeader.Underline), new TabStop(250, TabAlignment.Right, TabLeader.Dot), C(400));
        p.Indent = 40;
        var d = TestHelpers.Doc(p, P("plain"));
        d.DefaultTabStop = 60;
        string rtf = RtfDocumentFormatter.Write(d);
        var back = RtfDocumentFormatter.Parse(rtf);
        Assert.Equal(p.TabStops, Paragraphs(back)[0].TabStops);
        Assert.Empty(Paragraphs(back)[1].TabStops);
        Assert.Equal(60, back.DefaultTabStop);
        Assert.Equal(rtf, RtfDocumentFormatter.Write(back));
    }

    [AvaloniaFact]
    public void Rtf_OfADocumentWithoutStops_SaysNothingAboutThem()
    {
        string rtf = RtfDocumentFormatter.Write(TestHelpers.Doc(P("a\tb")));
        Assert.DoesNotContain(@"\tx", rtf);
        Assert.DoesNotContain(@"\deftab", rtf);
    }

    // ---- where a tab goes ---------------------------------------------------
    // The headless platform has one font, in which every character is as wide as it is high.

    private const double W = 10 * 4 / 3.0;

    private static TextLayout Lay(Paragraph p, double width, double defaultStop = double.NaN)
    {
        var ed = Editor(p);
        ed.Document!.DefaultTabStop = defaultStop;
        return ed.BuildTextLayout(p, width);
    }

    // "line:x" of every character that is not a tab, a space or a line break.
    private static string Places(TextLayout l, Paragraph p)
    {
        string text = p.Text();
        return string.Join(" ", l.TextLines.SelectMany((line, n) => Enumerable.Range(line.FirstTextSourceIndex, line.Length)
            .Where(i => !char.IsWhiteSpace(text[i]))
            .Select(i => $"{n}:{Math.Round(line.GetDistanceFromCharacterHit(new CharacterHit(i)), 1).ToString(CultureInfo.InvariantCulture)}")));
    }

    private static void AssertPlaces(string expected, Paragraph p, double width, double defaultStop = double.NaN)
    {
        using var l = Lay(p, width, defaultStop);
        Assert.Equal(expected, Places(l, p));
    }

    [AvaloniaFact]
    public void TheHeadlessFont_IsAsWideAsTheTestsThink() => AssertPlaces("0:0 0:13.3 0:26.7", P("abc"), 500);

    [AvaloniaTheory]
    [InlineData("a\tb", "0:0 0:100")]
    [InlineData("aaaaaaaa\tb", "0:0 0:13.3 0:26.7 0:40 0:53.3 0:66.7 0:80 0:93.3 0:200")] // past the first stop
    [InlineData("a\tb\tc", "0:0 0:100 0:200")]
    [InlineData("a\tb\nc\td", "0:0 0:100 1:0 1:100")]
    [InlineData("\t\ta", "0:200")]
    public void ALeftStop_IsWhereTheTextStarts(string text, string expected) => AssertPlaces(expected, P(text, L(100), L(200)), 500);

    [AvaloniaTheory]
    [InlineData(TabAlignment.Right, "a\tbbb", "0:0 0:260 0:273.3 0:286.7")]
    [InlineData(TabAlignment.Center, "a\tbb", "0:0 0:286.7 0:300")]
    [InlineData(TabAlignment.Decimal, "a\t1.5", "0:0 0:286.7 0:300 0:313.3")]
    [InlineData(TabAlignment.Decimal, "a\t1,5", "0:0 0:260 0:273.3 0:286.7")] // a thousands separator is part of the number
    [InlineData(TabAlignment.Decimal, "a\t(2) k", "0:0 0:273.3 0:286.7 0:300 0:326.7")]
    [InlineData(TabAlignment.Decimal, "a\tbb", "0:0 0:273.3 0:286.7")]
    [InlineData(TabAlignment.Decimal, "a\t.5", "0:0 0:300 0:313.3")]
    [InlineData(TabAlignment.Right, "a\tbbb\nc", "0:0 0:260 0:273.3 0:286.7 1:0")] // the line break is not part of what is aligned
    [InlineData(TabAlignment.Right, "a\tbbb  \nc", "0:0 0:260 0:273.3 0:286.7 1:0")] // nor the spaces in front of it
    public void OtherStops_AlignTheTextAfterTheTab(TabAlignment alignment, string text, string expected)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            AssertPlaces(expected, P(text, new TabStop(300, alignment)), 500);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [AvaloniaTheory]
    [InlineData(80)]  // it would lie over what is before the tab
    [InlineData(100)]
    public void ARightStop_NeverPushesTextOverTheTextBefore(double stop)
        => AssertPlaces("0:0 0:13.3 0:26.7 0:40 0:53.3 0:66.7 0:80 0:93.3", P("aaa\tbbbbb", R(stop)), 500);

    [AvaloniaFact]
    public void AStopPastTheLine_IsAtItsEnd()
        => AssertPlaces("0:0 0:473.3 0:486.6", P("a\tbb", R(530)), 500);

    [AvaloniaFact]
    public void PastTheLastStop_TheDefaultOnesCount_FromTheColumnsEdge()
    {
        AssertPlaces("0:0 0:100 0:144", P("a\tb\tc", L(100)), 500);
        AssertPlaces("0:0 0:100 0:120", P("a\tb\tc", L(100)), 500, defaultStop: 60);
        var indented = P("a\tb\tc", L(100));
        indented.Indent = 30; // 48, 96, 144, 192 on the page are 18, 66, 114, 162 here
        AssertPlaces("0:0 0:100 0:114", indented, 500);
    }

    // Defects 4 and 5 of the review: a word that does not fit after its tab takes the tab along to the next line, to the first
    // stop there, and is not cut; what is before the tab stays.
    [AvaloniaFact]
    public void AWordThatDoesNotFit_GoesToTheFirstStopOfTheNextLine()
    {
        AssertPlaces("0:133.3 0:146.7 1:100 1:113.3 1:126.7 1:140", P("          aa\tbbbb", L(100), L(460)), 500);
        AssertPlaces("0:0 0:100 0:126.7 1:100 1:113.3 1:126.7", P("a\tb c\tddd", L(100), L(470)), 500);
    }

    [AvaloniaFact]
    public void AWordWiderThanItsPlaceOnAnyLine_IsCut_AsWordDoes()
        => AssertPlaces("0:0 1:60 1:73.3 1:86.7 2:0", P("a\tbbbb", L(60)), 100);

    [AvaloniaFact] // Word leaves a line with nothing but the tab here
    public void WithNoRoomAfterTheTab_TheTextStartsTheNextLine_AndNoLineIsBlank()
        => AssertPlaces("0:0 1:0 1:13.3", P("a\tbb", L(560)), 500);

    // The runs of a line come in the order they are SEEN in: here the last word before the second tab's first.
    [AvaloniaFact]
    public void OfHebrewText_TheFirstWordAfterTheTabCounts()
    {
        var p = P("\t\u05E2\u05D1\u05E8\u05D9\u05EA\t\u05D0\u05D1 12 \u05D0\u05D1", L(110));
        using var l = Lay(p, 235);
        Assert.Equal([0, 10], l.TextLines.Select(x => x.FirstTextSourceIndex));
        Assert.Equal([110, 192], new[] { 0, 6 }.Select(i => Math.Round(l.HitTestTextRange(i, 1).Single().Right, 3)));
    }

    // TextLayout ends this line at the space where the plan does not expect it to; the tab behind it is then planned again.
    [AvaloniaFact]
    public void WhereTextLayoutBreaksElsewhere_TheTabIsStillAtItsStop()
    {
        using var l = Lay(P("\t \ta", L(350)), 260);
        Assert.Equal(1, RichEditor.LastTabRounds);
        Assert.Equal([260, 260], new[] { 0, 2 }.Select(i => Math.Round(l.HitTestTextRange(i, 1).Single().Right)));
    }

    [AvaloniaTheory] // laid out as if left-aligned; then the line moves as one
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.Right)]
    public void AnAlignedParagraph_KeepsItsColumns(TextAlignment alignment)
    {
        var p = P("a\tb", L(300));
        p.TextAlignment = alignment;
        double start = (500 - 300 - W) / (alignment == TextAlignment.Center ? 2 : 1);
        AssertPlaces(FormattableString.Invariant($"0:{Math.Round(start, 1)} 0:{Math.Round(start + 300, 1)}"), p, 500);
    }

    [AvaloniaFact] // it is a line's width, not white space at its end: a leader would stick out
    public void ATabAtTheEndOfACentredLine_CountsAsWidth()
    {
        var p = P("a\t", new TabStop(300, TabAlignment.Left, TabLeader.Underline));
        p.TextAlignment = TextAlignment.Center;
        AssertPlaces("0:100", p, 500);
    }

    [AvaloniaFact]
    public void AJustifiedLine_StretchesOnlyAfterItsLastTab()
    {
        var p = P("a a\tb b bbbbb\nc c c c ccccccc c", L(100));
        p.TextAlignment = TextAlignment.Justify;
        AssertPlaces("0:0 0:26.7 0:100 0:136.7 1:0 1:13.3 1:26.7 1:40 1:53.3 2:0 2:45.6 2:91.1 2:136.7 3:0 3:13.3 3:26.7 3:40 3:53.3 3:66.7 3:80 3:106.7", p, 150);
    }

    [AvaloniaFact]
    public void AJustifiedParagraph_WithATabSomewhere_StretchesItsOtherLinesLikeAnyOther()
    {
        const string text = "aa aa aa bbbbb cc dd ddddd ee ee ee eee ff";
        var with = P("a\n" + text + "\nb\tc", L(50));
        var without = P("a\n" + text + "\nb c");
        with.TextAlignment = without.TextAlignment = TextAlignment.Justify;
        using var l = Lay(with, 160);
        using var plain = Lay(without, 160);
        Assert.Equal(Places(plain, without).Split(' ').SkipLast(2), Places(l, with).Split(' ').SkipLast(2));
    }

    [AvaloniaTheory] // the paragraphs of every document until now
    [InlineData("a\tb c\td")]
    [InlineData("\t\t")]
    [InlineData("a b c")]
    public void WithoutAStopThatCanBeReached_NothingChanges(string text)
    {
        foreach (TabStop[] stops in new TabStop[][] { [], [L(0)] })
        {
            var p = P(text, stops);
            using var l = Lay(p, 200);
            using var plain = new TextLayout(text, new Typeface(FontFamily.Default), 10 * 4 / 3.0, Brushes.Black, TextAlignment.Left, TextWrapping.Wrap, maxWidth: 200);
            for (int i = 0; i <= text.Length; i++) Assert.Equal(plain.HitTestTextPosition(i).X, l.HitTestTextPosition(i).X, 6);
        }
    }

    [AvaloniaFact]
    public void AStopOrDefaultStopChanged_IsLaidOutAnew()
    {
        var p = P("a\tb\tc", L(100));
        var ed = Editor(p);
        double X(int i) => Math.Round(ed.BuildTextLayout(p, 500).HitTestTextPosition(i).X, 6);
        Assert.Equal((100, 144), (X(2), X(4)));
        p.TabStops = [L(200)];
        Assert.Equal((200, 240), (X(2), X(4)));
        ed.Document!.DefaultTabStop = 70;
        Assert.Equal((200, 280), (X(2), X(4)));
        p.TabStops = [new TabStop(200, TabAlignment.Right)];
        Assert.Equal(200 - W, X(2), 3);
    }

    // ---- editing ------------------------------------------------------------

    private static void Press(RichEditor ed, Key k, KeyModifiers m = KeyModifiers.None)
        => ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = k, KeyModifiers = m });

    private static void Caret(RichEditor ed, Paragraph p, int offset)
        => (ed._caretPosition, ed._selectionStart, ed._selectionEnd) = (new TextPointer(p, offset), new TextPointer(p, offset), new TextPointer(p, offset));

    [AvaloniaFact]
    public void TheTabKey_TypesATabWhereThereAreStops_AndShiftTabTakesItBack()
    {
        var p = P("ab", L(100));
        var ed = Editor(p);
        Caret(ed, p, 1);
        Press(ed, Key.Tab);
        Assert.Equal(("a\tb", 2), (p.Text(), ed._caretPosition.Offset));
        Press(ed, Key.Tab, KeyModifiers.Shift);
        Assert.Equal(("ab", 1), (p.Text(), ed._caretPosition.Offset));
        ed.Undo();
        ed.Undo();
        Assert.Equal("ab", ((Paragraph)ed.Document!.Blocks[0]).Text());
    }

    [AvaloniaFact]
    public void TheTabKey_LinksTheAddressBeforeIt_AsASpaceDoes()
    {
        var p = P("https://example.com", L(100));
        var ed = Editor(p);
        Caret(ed, p, p.Text().Length);
        Press(ed, Key.Tab);
        Assert.Equal("https://example.com\t", p.Text());
        Assert.Equal("https://example.com", ((Run)p.Inlines[0]).NavigateUri?.TrimEnd('/'));
        Assert.Null(((Run)p.Inlines[^1]).NavigateUri);
    }

    [AvaloniaFact]
    public void ACaretStep_IsATab_AndAClickInItGoesToTheNearerSide()
    {
        using var l = Lay(P("a\tb", new TabStop(300, TabAlignment.Left, TabLeader.Dot)), 500);
        Assert.Equal([0, Math.Round(W, 3), 300, Math.Round(300 + W, 3)], Enumerable.Range(0, 4).Select(i => Math.Round(l.HitTestTextPosition(i).X, 3)));
        int Click(double x) { var hit = l.HitTestPoint(new Avalonia.Point(x, 5)); return hit.TextPosition; }
        Assert.Equal((1, 1, 2, 2), (Click(20), Click(150), Click(165), Click(299)));
        var box = Assert.Single(l.HitTestTextRange(1, 1));
        Assert.Equal((Math.Round(W, 3), 300), (Math.Round(box.Left, 3), Math.Round(box.Right, 3)));
    }

    // "ddd" goes to the next line together with its tab: the first line ends with no character that would end it.
    [AvaloniaFact]
    public void ALineThatEndsInFrontOfATab_IsWalkedLikeAnyOther()
    {
        var p = P("a\tb c\tddd", L(100), L(470));
        using var h = InteractionHost.Create(Editor(p), width: 520);
        (int, bool, int) At()
        {
            h.Render();
            return (h.Caret.Offset, h.Caret.AtLineEnd, h.Editor._lastCaretPoint.Y > 15 ? 1 : 0);
        }
        Caret(h.Editor, p, 2);
        Assert.Equal((2, false, 0), At());
        h.Key(Key.Down);
        Assert.Equal((6, false, 1), At());
        h.Key(Key.Home);
        Assert.Equal((5, false, 1), At());
        h.Key(Key.Up);
        h.Key(Key.End);
        Assert.Equal((5, true, 0), At());
        h.Key(Key.Home);
        Assert.Equal((0, false, 0), At());
        h.Click(new Avalonia.Point(400, 5)); // right of the first line
        Assert.Equal((5, true, 0), At());
        h.Type("x");
        Assert.Equal("a\tb cx\tddd", p.Text());
        h.Click(new Avalonia.Point(30, 25)); // in the tab the second line starts with
        Assert.Equal((6, false, 1), At());
        h.Click(new Avalonia.Point(95, 25));
        Assert.Equal((7, false, 1), At());
    }

    [AvaloniaFact]
    public void WhileComposing_TheTabsAreWhereTheyWillBe()
    {
        var p = P("a\tb\tc", R(200), C(300));
        var ed = Editor(p);
        var typed = P("a\t\uD55Cb\tc", R(200), C(300));
        using var composing = ed.BuildTextLayout(p, 500, 2, "\uD55C");
        using var after = Lay(typed, 500);
        Assert.Equal(Places(after, typed), Places(composing, typed));
        Assert.Contains("0:173.3 0:186.7", Places(composing, typed));
    }

    [AvaloniaFact]
    public async Task PartOfALine_PastedIntoAnEmptyOne_BringsTheStopsItsTabsNeed()
    {
        foreach (var (into, copyTab, expected) in new (Paragraph, bool, TabStop[])[]
            { (P(""), true, [L(100)]), (P(""), false, []), (P("x"), true, []), (P("", R(50)), true, [R(50)]) })
        {
            var from = P("a\tb c", L(100));
            using var h = InteractionHost.Create(Editor(from, into));
            var ed = h.Editor;
            (ed._selectionStart, ed._selectionEnd) = (new TextPointer(from, copyTab ? 0 : 2), new TextPointer(from, copyTab ? 3 : 5));
            ed._caretPosition = ed._selectionEnd;
            await ed.CopyAsync();
            Caret(ed, into, 0);
            await ed.PasteAsync();
            Assert.StartsWith(copyTab ? "a\tb" : "b c", into.Text());
            Assert.Equal(expected, into.TabStops);
        }
    }
}
