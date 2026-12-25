using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Line spacing between the editor, Hangul and Word. RTF has one word for it, \slN\slmult1, and two readings: to Word
/// (and this writer) it is a multiple of the font's line, about 1.2 times the size; Hangul reads and writes its own percent of
/// the size there. 160 % from Hangul came in as 192 %, and 160 % from here was 133 % in Hangul. The rules in
/// <see cref="Read"/> were measured in Hangul 2024 and Word 16 (2026-12-25).</summary>
public class HangulLineSpacingTests
{
    private static FlowDocument Rtf(string rtf) => RtfDocumentFormatter.Parse(rtf);
    private static string Json(FlowDocument d) => DocumentSerializer.Serialize(d);

    // The written file with each paragraph's text in one piece: its last character is in a group of its own.
    internal static string Uncut(string rtf) => System.Text.RegularExpressions.Regex.Replace(rtf, @"\\plain\{\\sl\d+\\slmult1[^ ]* ", "");

    // Each paragraph with text: its spacing in Hangul (N/240), in Word (N/200) and in this editor up to 1.4.1 (N/200, the last
    // there is, whatever group it is in), in percent of the font size. What a group
    // says of the paragraph ends with it in Word. Hangul keeps it, for text that follows text outside any group; a group with
    // no text says nothing, unless a \cell comes next, and text that comes after with another value counts instead.
    private static List<(string Text, int Hangul, int Word, int Before)> Read(string rtf)
    {
        var found = new List<(string, int, int, int)>();
        var stack = new Stack<(int Sl, bool Skip)>();
        var text = new StringBuilder();
        int sl = 0, kept = 0, last = 0, empty = 0, i = 0; bool skip = false, bare = false;
        void Char(string s)
        {
            if (skip) return;
            text.Append(s);
            empty = 0;
            if (stack.Count == 1) { bare = true; kept = 0; }
            else if (bare) kept = sl;
        }
        while (i < rtf.Length)
        {
            char c = rtf[i++];
            if (c == '{') stack.Push((sl, skip));
            else if (c == '}') (sl, skip) = stack.Pop();
            else if (c is '\r' or '\n') { }
            else if (c != '\\') Char(c.ToString());
            else if (!char.IsAsciiLetter(rtf[i])) { if (rtf[i] == '*') skip = true; else Char(rtf[i].ToString()); i++; }
            else
            {
                int at = i;
                while (char.IsAsciiLetter(rtf[i])) i++;
                string word = rtf[at..i];
                at = i;
                if (rtf[i] == '-') i++;
                while (char.IsAsciiDigit(rtf[i])) i++;
                int n = i > at ? int.Parse(rtf[at..i], CultureInfo.InvariantCulture) : 0;
                if (rtf[i] == ' ') i++;
                switch (word)
                {
                    case "fonttbl" or "colortbl" or "pict" or "nonesttables" or "header" or "footer": skip = true; break;
                    case "sl": last = sl = n; if (!skip && stack.Count > 1) empty = n; break;
                    case "arsl": last = 320; break; // the default
                    case "line": Char("\n"); if (stack.Count == 1) bare = false; break; // it starts over
                    case "tab": Char("\t"); break;
                    case "u": Char(((char)n).ToString()); i++; break;
                    case "par" or "cell" or "nestcell" when !skip:
                        if (word != "par" && empty != 0) kept = empty;
                        if (text.Length > 0) found.Add((text.ToString(), (int)Math.Round((kept != 0 ? kept : sl) / 2.4), (int)Math.Round(sl / 2.0), (int)Math.Round(last / 2.0)));
                        text.Clear(); kept = empty = 0; bare = false;
                        break;
                }
            }
        }
        return found;
    }

    // Both programs show the spacing the editor does, whatever the paragraph is made of.
    [Theory]
    [InlineData("<p>unset</p>", 160)]
    [InlineData("<p style=\"line-height:1\">one run</p>", 100)]
    [InlineData("<p style=\"line-height:1.2\"><b>first</b> and last</p>", 120)]
    [InlineData("<p style=\"line-height:1.6\">first <b>middle</b> <i>last</i></p>", 160)]
    [InlineData("<p style=\"line-height:2\">한글</p>", 200)]
    [InlineData("<p style=\"line-height:1.35\">ab</p>", 135)]
    [InlineData("<p style=\"line-height:2\">an emoji \U0001F600</p>", 200)]
    [InlineData("<p style=\"line-height:2\">two<br>lines</p>", 200)]
    [InlineData("<p style=\"line-height:2\">two<br>x</p>", 200)]
    [InlineData("<p style=\"line-height:2\">two<br><br><b>x</b></p>", 200)]
    [InlineData("<p style=\"line-height:2\">two<br><b>x<br>y</b> z</p>", 200)]
    [InlineData("<p style=\"line-height:2\">to a <a href=\"https://example.org\">link</a></p>", 200)]
    [InlineData("<p style=\"line-height:2\"><a href=\"https://example.org\">link</a> and text</p>", 200)]
    [InlineData("<p style=\"line-height:2\"><a href=\"https://example.org\">link</a>, <a href=\"https://example.org/b\">link</a></p>", 200)]
    [InlineData("<ul><li style=\"line-height:2\">item</li><li style=\"line-height:2\">x</li></ul>", 200)]
    [InlineData("<ol><li style=\"line-height:2\"><a href=\"https://example.org\">link</a></li></ol>", 200)]
    [InlineData("<h2 style=\"line-height:2\">heading</h2><blockquote style=\"line-height:2\">quote</blockquote>", 200)]
    [InlineData("<table><tr><td><p style=\"line-height:2\">cell</p><p style=\"line-height:2\">its <b>second</b></p></td><td><p style=\"line-height:2\">other</p></td></tr></table>", 200)]
    public void WhatWeWrite_IsTheSameInHangulAndWord(string html, int percent)
    {
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        string rtf = RtfDocumentFormatter.Write(doc);
        var read = Read(rtf);
        Assert.NotEmpty(read);
        Assert.All(read, p => Assert.Equal((p.Text, percent, percent, percent), p));
        // And here, twice: no run more, no space, the same spacing — unset stays unset.
        var first = Rtf(rtf);
        Assert.Equal(Shape(doc), Shape(first));
        Assert.Equal(Json(first), Json(Rtf(RtfDocumentFormatter.Write(first))));
    }

    // Each paragraph: its spacing, and its runs with their formats.
    private static string Shape(FlowDocument doc)
    {
        string One(Block b) => b switch
        {
            Paragraph p => $"{p.LineSpacing.ToString(CultureInfo.InvariantCulture)}:" + string.Join("+", p.Inlines.OfType<Run>().Select(r => $"{r.Text}/{r.FontWeight}/{r.FontStyle}/{r.FontSize}/{r.NavigateUri}")),
            TableBlock t => "{" + string.Join(",", t.Cells.SelectMany(r => r).Select(c => string.Join("|", c.Blocks.Select(One)))) + "}",
            _ => b.GetType().Name,
        };
        return string.Join("|", doc.Blocks.Where(b => b is not Paragraph { Inlines.Count: 0 }).Select(One));
    }

    // A table on a line of text ends its paragraph for RTF, and what follows it is another: each says its spacing.
    [Fact]
    public void TextOnBothSidesOfAnInlineTable()
    {
        foreach (bool inCell in new[] { false, true })
        {
            var p = new Paragraph { LineSpacing = 2 };
            p.Inlines.Add(new Run { Text = "before" });
            p.Inlines.Add(new InlineTable { Table = new TableBlock(1, 1) });
            p.Inlines.Add(new Run { Text = "after" });
            var doc = new FlowDocument();
            if (inCell)
            {
                var t = new TableBlock(1, 1);
                t.Cells[0][0].Blocks.Clear();
                t.Cells[0][0].Blocks.Add(p);
                doc.Blocks.Add(t);
            }
            else doc.Blocks.Add(p);
            Assert.Equal([("before", 200, 200, 200), ("after", 200, 200, 200)], Read(RtfDocumentFormatter.Write(doc)));
        }
    }

    // The cut is not through a character: an emoji is two \u, and Word shows neither of them on its own.
    [Fact]
    public void ThePairOfAnEmoji_StaysTogether()
        => Assert.Contains(@"\u-10179?\u-8704?", RtfDocumentFormatter.Write(HtmlDocumentFormatter.ParseHtml("<p>smile \U0001F600</p>")));

    // The limit of it: with one character, spaces or a link alone there is no text to put outside the group, and Hangul reads
    // Word's number. Such a paragraph is written as it was, with the one.
    [Theory]
    [InlineData("<p style=\"line-height:2\">x</p>")]
    [InlineData("<p style=\"line-height:2\">\U0001F600</p>")]
    [InlineData("<p style=\"line-height:2\"><a href=\"https://example.org\">link</a></p>")]
    [InlineData("<p style=\"line-height:2\">&nbsp;</p>")]
    public void WithNothingToCut_ThereIsOneNumber(string html)
        => Assert.Single(System.Text.RegularExpressions.Regex.Matches(RtfDocumentFormatter.Write(HtmlDocumentFormatter.ParseHtml(html)), @"\\sl400"));

    // Control: a line height in points is the same to all of them, and is said once.
    [Fact]
    public void AnExactLineHeight_IsSaidOnce()
    {
        string rtf = RtfDocumentFormatter.Write(HtmlDocumentFormatter.ParseHtml("<p style=\"line-height:30px\">some <b>text</b></p>"));
        Assert.Equal(2, rtf.Split(@"\sl").Length - 1); // \sl-450\slmult0
        Assert.Contains(@"\sl-450\slmult0", rtf);
    }

    // After a table \pard alone is not enough for Hangul: the next paragraph had the spacing of the one above the table, exact
    // or not.
    [Fact]
    public void AfterATable_TheParagraphStartsOver()
    {
        string rtf = RtfDocumentFormatter.Write(HtmlDocumentFormatter.ParseHtml(
            "<p style=\"line-height:2\">above</p><table><tr><td>cell</td></tr></table><p style=\"line-height:30px\">below</p>"));
        Assert.Matches(@"\\row\s*\\pard\\plain\s", rtf);
    }

    // A table that is all there is, or comes first (a table copied by itself): without \pard before its row Hangul made it lines
    // of text.
    [Fact]
    public void ATableThatComesFirst_OpensWithPard()
    {
        var doc = new FlowDocument();
        doc.Blocks.Add(new TableBlock(2, 1));
        string rtf = RtfDocumentFormatter.Write(doc);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(rtf, @"\\pard\\trowd").Count); // each row's first of two
    }

    // Hangul's own file says so in its first words, and its numbers are its percent.
    [Theory]
    [InlineData(384, 1.6)]
    [InlineData(240, 1.0)]
    [InlineData(319, 1.33)]
    [InlineData(432, 1.8)]
    public void HangulsRtf_IsReadInItsPercent(int sl, double spacing)
    {
        string body = @"\ansicpg949{\fonttbl{\f0\fnil Batang;}}\pard\plain\sl" + sl + @"\slmult1{\f0\fs20 text}\par}";
        Assert.Equal(spacing, ((Paragraph)Rtf(@"{\rtf1\ansi\kis94\deff0" + body).Blocks[0]).LineSpacing, 6);
        // Control: anyone else's is Word's.
        Assert.Equal(sl / 200.0, ((Paragraph)Rtf(@"{\rtf1\ansi\deff0" + body).Blocks[0]).LineSpacing, 6);
    }

    // The spacing given in a group is not the paragraph's when that goes on past it, as Word reads it.
    [Theory]
    [InlineData(@"\pard\sl320\slmult1 some {\sl384\slmult1 text}\par", 1.6)]
    [InlineData(@"\pard\sl320\slmult1 some {\sl-400\slmult0 text}\par", 1.6)]
    [InlineData(@"\pard some {\b\sl384\slmult1 text}\par", double.NaN)]
    [InlineData(@"\pard\sl320\slmult1 some {\sl384\slmult1 text\par}", 1.92)]  // controls: it ends in the group
    [InlineData(@"{\pard\sl320\slmult1 some text\par}", 1.6)]
    [InlineData(@"\pard\sl320\slmult1{\*\arsl} some {\b text}\par", double.NaN)]
    public void SpacingGivenInAGroup_EndsWithIt(string body, double spacing)
    {
        var p = (Paragraph)Rtf(@"{\rtf1\ansi" + body + "}").Blocks[0];
        Assert.Equal("some text", string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)).Trim());
        Assert.Equal(spacing, p.LineSpacing);
    }

    // 1.4.1 and older read the group's value as the paragraph's. The mark for "unset" comes after it, so that they draw their
    // default; a spacing that is set is said once more, in a group to skip: Hangul takes a plain one for the paragraph's at \cell.
    [Fact]
    public void TheMarkForUnset_ComesLast()
    {
        string rtf = RtfDocumentFormatter.Write(HtmlDocumentFormatter.ParseHtml("<p>some text</p>"));
        Assert.True(rtf.LastIndexOf(@"{\*\arsl}", StringComparison.Ordinal) > rtf.LastIndexOf(@"\sl384", StringComparison.Ordinal));
        Assert.Contains(@"\sl384", rtf);
    }
}
