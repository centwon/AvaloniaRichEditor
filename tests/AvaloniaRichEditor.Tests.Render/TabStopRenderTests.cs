using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>Tab stops with real fonts: whole lines against Word's, what is drawn in a tab, and text the plan has to take
/// apart the way TextLayout does (fonts, directions, pictures). The rules one by one are TabStopTests, in the main project.</summary>
public class TabStopRenderTests
{
    private static readonly FontFamily Inter = new("avares://Avalonia.Fonts.Inter/Assets#Inter");

    private static TextLayout Lay(Paragraph p, double width, FontFamily? font = null, double defaultStop = double.NaN)
        => new RichEditor { PageSize = RichEditorPageSize.Continuous, DefaultFontFamily = font ?? Inter, Document = new FlowDocument { DefaultTabStop = defaultStop } }
            .BuildTextLayout(p, width);

    private static Paragraph P(string text, params TabStop[] stops) => new() { TabStops = stops, Inlines = { new Run { Text = text, FontSize = 10 } } };

    // Fixtures/word-tab-stops.txt: paragraphs set in Word 16 (compatibility mode 15, Arial 10 pt, default stops 709 twips) and
    // read back from its PDF. "column width;stops;alignment;text (| = tab, ^ = line break);line:character:x …", an entry for
    // every piece of text Word placed. Lines on which Word does something this editor does not do for any paragraph are not in
    // it: it squeezes the spaces of a justified line to get one more word in, and leaves the space at the end of a
    // right-aligned one out of its width.
    [AvaloniaFact]
    public void Lines_BreakAndStand_WhereWordHasThem()
    {
        var arial = new FontFamily("Arial");
        if (!FontManager.Current.TryGetGlyphTypeface(new Typeface(arial), out var face) || face.FamilyName != "Arial") return; // not on this system
        var wrong = new List<string>();
        int rows = 0;
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture; // a decimal stop goes by the system's decimal point; Word's here was "."
            foreach (string row in File.ReadLines(Fixture()))
            {
                var f = row.Split(';');
                string text = f[3].Replace('|', '\t').Replace('^', '\n');
                var p = P(text, f[1].Split(',').Select(Stop).ToArray());
                p.TextAlignment = f[2] switch { "c" => TextAlignment.Center, "r" => TextAlignment.Right, "j" => TextAlignment.Justify, _ => TextAlignment.Left };
                using var l = Lay(p, double.Parse(f[0], CultureInfo.InvariantCulture), arial, 709 / 15.0);
                var lines = l.TextLines.Where(x => text.Substring(x.FirstTextSourceIndex, x.Length).Any(c => !char.IsWhiteSpace(c))).ToList(); // Word's blank ones left no trace
                foreach (string piece in f[4].Split(' '))
                {
                    var at = piece.Split(':').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                    int line = lines.FindIndex(x => x.FirstTextSourceIndex <= at[1] && at[1] < x.FirstTextSourceIndex + x.Length);
                    double x = lines[line].GetDistanceFromCharacterHit(new CharacterHit((int)at[1]));
                    if (line != (int)at[0] || Math.Abs(x - at[2]) > 3.6) { wrong.Add($"{row}\n   character {at[1]}: line {line} at {x:0.0}"); break; }
                }
                rows++;
            }
        }
        finally { CultureInfo.CurrentCulture = before; }
        Assert.True(rows > 400);
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {rows}:\n" + string.Join("\n", wrong.Take(10)));
    }

    private static TabStop Stop(string s) => char.IsLetter(s[^1])
        ? new TabStop(double.Parse(s[..^1], CultureInfo.InvariantCulture),
            s[^1] switch { 'R' => TabAlignment.Right, 'C' => TabAlignment.Center, 'D' => TabAlignment.Decimal, _ => TabAlignment.Left })
        : new TabStop(double.Parse(s, CultureInfo.InvariantCulture));

    private static string Fixture()
    {
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
            if (Path.Combine(dir, "tests", "AvaloniaRichEditor.Tests.Render", "Fixtures", "word-tab-stops.txt") is var file && File.Exists(file)) return file;
        throw new FileNotFoundException("word-tab-stops.txt");
    }

    // ---- drawing ------------------------------------------------------------

    // For every column of pixels, whether anything is drawn in it.
    private static bool[] Ink(TextLayout l, int width)
    {
        int h = (int)Math.Ceiling(l.Height) + 4, stride = width * 4;
        using var bmp = new RenderTargetBitmap(new PixelSize(width, h));
        using (var dc = bmp.CreateDrawingContext()) l.Draw(dc, default);
        var px = new byte[stride * h];
        var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, width, h), pin.AddrOfPinnedObject(), px.Length, stride); }
        finally { pin.Free(); }
        return Enumerable.Range(0, width).Select(x => Enumerable.Range(0, h).Any(y => px[y * stride + x * 4 + 3] > 40)).ToArray();
    }

    [AvaloniaTheory]
    [InlineData(TabLeader.None, 0, 0)]
    [InlineData(TabLeader.Dot, 0.2, 0.95)]
    [InlineData(TabLeader.Hyphen, 0.3, 0.98)]
    [InlineData(TabLeader.Underline, 1, 1)] // without a gap, from the text to the stop
    public void ALeader_FillsTheTab(TabLeader leader, double from, double to)
    {
        using var l = Lay(P("A\tB", new TabStop(300, TabAlignment.Left, leader)), 500);
        var tab = Ink(l, 500)[(int)(l.HitTestTextPosition(1).X + 1)..299];
        double part = tab.Count(x => x) / (double)tab.Length;
        Assert.True(part >= from && part <= to, $"{part}");
    }

    [AvaloniaFact] // as in a table of contents
    public void TheDotsOfLinesBelowEachOther_AreToo()
    {
        bool[] Dots(string text) { using var l = Lay(P(text, new TabStop(300, TabAlignment.Right, TabLeader.Dot)), 500); return Ink(l, 500)[150..270]; }
        Assert.Equal(Dots("One\t7"), Dots("A longer title\t123"));
        Assert.Contains(true, Dots("One\t7"));
    }

    [AvaloniaTheory] // the tab is part of the run it is typed in
    [InlineData("underline")]
    [InlineData("highlight")]
    public void ATab_IsDrawnInItsRunsFormat(string format)
    {
        var p = P("A\tB", new TabStop(300));
        var run = (Run)p.Inlines[0];
        if (format == "underline") run.TextDecorations = TextDecorations.Underline; else run.Background = Brushes.Yellow;
        using var l = Lay(p, 500);
        Assert.DoesNotContain(false, Ink(l, 500)[2..305]);
    }

    // ---- text that TextLayout takes apart ----------------------------------

    private const string Hebrew = "\u05E2\u05D1\u05E8\u05D9\u05EA";

    [AvaloniaTheory] // runs of a line come in the order they are SEEN in, not the text's
    [InlineData("abc " + Hebrew + " 12 de\tbbb")]
    [InlineData(Hebrew + "\tbbb")]
    [InlineData("한글 abc\tbbb")]
    public void TheTextBeforeATab_IsMeasuredRight(string text)
    {
        using var l = Lay(P(text, new TabStop(300, TabAlignment.Right)), 500);
        Assert.Single(l.TextLines);
        Assert.Equal(300, l.TextLines[0].Width, 1);
        int tab = text.IndexOf('\t');
        Assert.Equal(300, l.HitTestTextPosition(text.Length).X, 1);
        Assert.InRange(l.HitTestTextPosition(tab + 1).X, 260, 299);
    }

    [AvaloniaTheory] // the first character of the text behind a tab was drawn at the wrong end of its word
    [InlineData("abc\t" + Hebrew + "\td", 4, 5)]
    [InlineData(Hebrew + "\t" + Hebrew, 6, 5)]
    [InlineData(Hebrew + "\t123", 6, 0)]
    public void TextBehindATab_KeepsItsDirection(string text, int from, int rightToLeft)
    {
        using var l = Lay(P(text, new TabStop(100), new TabStop(200)), 500);
        var x = Enumerable.Range(from, 3).Select(i => l.HitTestTextRange(i, 1).Single().Left).ToArray();
        Assert.Equal(rightToLeft > 0 ? x.OrderDescending() : x.Order(), x);
        Assert.Equal(100, rightToLeft > 0 ? l.HitTestTextRange(from + rightToLeft - 1, 1).Single().Left : x[0], 1);
    }

    // A character its run's font lacks comes from the font before it on the line, where that has it. Behind a tab that went to
    // a new line it is alone, may come from another one, and is not as wide as it was measured: the next tab missed its stop.
    [AvaloniaFact]
    public void ATabBehindTextThatChangedItsFontOnANewLine_EndsAtItsStop()
    {
        const string brackets = "\u300C\u300C\u300C\u300C";
        static Run In(string? font, string text) => new() { Text = text, FontSize = 10, FontFamily = font };
        double Width(string? font)
        {
            using var l = Lay(new Paragraph { Inlines = { In(font, font != null ? "\uAC00" : ""), In(null, brackets) } }, 500);
            return l.HitTestTextRange(font != null ? 1 : 0, 4).Sum(r => r.Width);
        }
        // Installed ones, all used once before one is chosen: a character of no font at hand comes from one used before.
        var fonts = new[] { "Malgun Gothic", "Yu Gothic", "MS Gothic", "Batang", "Apple SD Gothic Neo", "Hiragino Sans", "Noto Sans CJK KR", "Noto Serif CJK KR" }
            .Where(f => FontManager.Current.TryGetGlyphTypeface(new Typeface(f), out var face) && face.FamilyName == f && Width(f) > 0).ToArray();
        string? other = fonts.FirstOrDefault(f => Math.Abs(Width(f) - Width(null)) > 1);
        if (other == null) return; // no two fonts here that have the bracket in two widths
        var p = new Paragraph { TabStops = [new TabStop(100), new TabStop(200)], Inlines = { In(other, new string('\uAC00', 12)), In(null, "\t" + brackets + "a\ti") } };
        using var l = Lay(p, 210);
        Assert.Equal([0, 12], l.TextLines.Select(x => x.FirstTextSourceIndex)); // the first tab is on the second line
        Assert.Equal(200, l.HitTestTextPosition(19).X, 1);
    }

    // Any text, stops and width: nothing is lost or sticks out, and every tab of a left-aligned line with left stops ends at one
    // of them, a default one, or the line's end.
    [AvaloniaFact]
    public void WhateverTheText_EveryTabEndsAtAStop()
    {
        string[] words = ["Name", "한글로", "글은어디에서", "a", "International", "1,234.56", "(125)", "well-known", "supercalifragilisticexpialidocious", "e\u0301te\u0301", "\U0001F600", "日本語。", "abc-한글", "http://x.y/z?q=1", "「한글」", Hebrew];
        int tabs = 0;
        for (int seed = 0; seed < 1500; seed++)
        {
            var r = new Random(seed);
            bool plain = seed % 2 == 0; // what the last check is for
            var p = new Paragraph
            {
                Indent = r.Next(3) * 13,
                TextAlignment = plain ? TextAlignment.Left : new[] { TextAlignment.Center, TextAlignment.Right, TextAlignment.Justify }[r.Next(3)],
                TabStops = Enumerable.Range(0, r.Next(1, 5)).Select(_ => new TabStop(r.Next(1, 60) * 10, plain ? TabAlignment.Left : (TabAlignment)r.Next(4), (TabLeader)r.Next(4))).ToArray(),
            };
            string all = "";
            for (int n = r.Next(1, 6); n > 0; n--)
            {
                string text = string.Concat(Enumerable.Range(0, r.Next(1, 12)).Select(_ => r.Next(8) switch
                    { 0 or 1 => "\t", 2 => r.Next(3) == 0 ? "\n" : "  ", 3 => " ", _ => words[r.Next(words.Length - (plain ? 1 : 0))] + (r.Next(3) > 0 ? " " : "") }));
                p.Inlines.Add(new Run { Text = text, FontSize = r.Next(4) == 0 ? r.Next(6, 30) : 10, FontWeight = r.Next(3) == 0 ? FontWeight.Bold : FontWeight.Normal });
                all += text;
                if (r.Next(6) == 0) { p.Inlines.Add(new InlineImage { Width = r.Next(5, 30), Height = 20 }); all += '\uFFFC'; }
            }
            double width = r.Next(60, 700);
            using var l = Lay(p, width);
            string where = $"seed {seed}: {all.Replace('\t', '|')}";
            Assert.True(all.Length == l.TextLines.Sum(x => x.Length), where);
            Assert.True(l.TextLines.All(x => x.Start + x.Width <= width + 0.1), where);
            if (!plain) continue;
            foreach (var line in l.TextLines)
                for (int i = line.FirstTextSourceIndex; i < line.FirstTextSourceIndex + line.Length; i++)
                {
                    if (all[i] != '\t') continue;
                    tabs++;
                    double from = line.GetDistanceFromCharacterHit(new CharacterHit(i)), to = line.GetDistanceFromCharacterHit(new CharacterHit(i, 1));
                    double grid = (to + p.Indent) / 48;
                    Assert.True(to >= from - 0.01 && (to - from < 0.02 || to > width - 0.1 || p.TabStops.Any(t => Math.Abs(t.Position - to) < 0.02)
                                                      || Math.Abs(grid - Math.Round(grid)) < 0.001), $"{where} at {i}: {from}..{to}");
                }
        }
        Assert.True(tabs > 1000, $"{tabs}");
    }

    // ---- where a point is -------------------------------------------------------

    // Here and not in the main project: the headless font answers these right whatever the editor does.
    private static void InWindow(double width, Paragraph[] paragraphs, Action<RichEditor, Window> test)
    {
        var doc = new FlowDocument();
        doc.Blocks.AddRange(paragraphs);
        var ed = new RichEditor { PageSize = RichEditorPageSize.Continuous, DefaultFontFamily = Inter, Document = doc };
        var w = new Window { Width = width, Height = 300, Content = ed };
        w.Show();
        ed.Focus();
        Settle(w);
        try { test(ed, w); }
        finally { w.Content = null; Dispatcher.UIThread.RunJobs(); } // never Close(): see CaretBlinkRenderTests
    }

    private static void Settle(Window w) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

    // Where the character at an offset is, from the paragraph's corner.
    private static Rect Box(RichEditor ed, Paragraph p, int offset)
    {
        using var l = ed.BuildTextLayout(p, ed.ContentLayoutWidth);
        return l.HitTestTextRange(offset, 1).Single();
    }

    private static Point In(Rect box, double part) => new(ParagraphLeft + box.X + part * box.Width, box.Center.Y);

    private const double ParagraphLeft = 10;

    [AvaloniaTheory]
    [InlineData(TabLeader.None)]
    [InlineData(TabLeader.Dot)]
    [InlineData(TabLeader.Hyphen)]
    [InlineData(TabLeader.Underline)]
    public void APointInATab_IsAtItsNearerSide(TabLeader leader)
    {
        foreach (var alignment in Enum.GetValues<TabAlignment>())
        {
            var p = P("ab\tcd\t\te", new TabStop(200, alignment, leader), new TabStop(350, alignment, leader), new TabStop(500, alignment, leader));
            InWindow(640, [p], (ed, w) =>
            {
                foreach (int tab in new[] { 2, 5, 6 })
                    foreach (double part in new[] { 0.02, 0.3, 0.48, 0.52, 0.7, 0.98 })
                    {
                        var at = ed.GetPositionFromPoint(In(Box(ed, p, tab), part));
                        Assert.True(at.Offset == (part < 0.5 ? tab : tab + 1) && !at.AtLineEnd, $"{alignment}, tab {tab} at {part}: {at.Offset}");
                    }
                // The text around the tabs is as it was.
                foreach (int letter in new[] { 0, 1, 3, 4, 7 })
                    Assert.Equal((letter, letter + 1), (ed.GetPositionFromPoint(In(Box(ed, p, letter), 0.2)).Offset, ed.GetPositionFromPoint(In(Box(ed, p, letter), 0.8)).Offset));
            });
        }
    }

    // Letters that run to the left have their front on the right.
    [AvaloniaFact]
    public void AHebrewWordBehindALeader_IsReadFromTheRight()
    {
        TabStop[] stops = [new(200, TabAlignment.Left, TabLeader.Dot)];
        var p = P("a\t\u05D0\u05D1\u05D2", stops);
        InWindow(640, [p], (ed, w) =>
        {
            foreach (int letter in new[] { 2, 3, 4 })
                Assert.Equal((letter + 1, letter), (ed.GetPositionFromPoint(In(Box(ed, p, letter), 0.2)).Offset, ed.GetPositionFromPoint(In(Box(ed, p, letter), 0.8)).Offset));
            Assert.Equal((1, 2), (ed.GetPositionFromPoint(In(Box(ed, p, 1), 0.3)).Offset, ed.GetPositionFromPoint(In(Box(ed, p, 1), 0.7)).Offset));
        });
    }

    [AvaloniaFact]
    public void ADragThatEndsInALeader_TakesTheTabFromItsMiddleOn()
    {
        var p = P("Chapter\t1", new TabStop(400, TabAlignment.Right, TabLeader.Dot));
        InWindow(640, [p], (ed, w) =>
        {
            var tab = Box(ed, p, 7);
            Point Screen(Point at) => ed.TranslatePoint(at, w)!.Value;
            w.MouseDown(Screen(In(Box(ed, p, 0), 0.1)), MouseButton.Left);
            foreach (var (part, end) in new[] { (0.3, 7), (0.7, 8), (0.4, 7), (0.9, 8) })
            {
                w.MouseMove(Screen(In(tab, part)), RawInputModifiers.LeftMouseButton);
                Settle(w);
                Assert.Equal((0, end), (ed._selectionStart.Offset, ed._selectionEnd.Offset));
            }
            w.MouseUp(Screen(In(tab, 0.9)), MouseButton.Left);
        });
    }

    // Up and down look for the caret's x in the next line, and land in its tab.
    [AvaloniaFact]
    public void AnArrowKey_IntoALeader_GoesToTheNearerSide()
    {
        // The same three lines in one paragraph and in three: two ways through the code.
        TabStop[] stops = [new(400, TabAlignment.Left, TabLeader.Dot)];
        string wide = new('n', 20), wider = new('n', 50);
        foreach (bool one in new[] { true, false })
        {
            Paragraph[] paragraphs = one ? [P($"{wide}\na\tb\n{wider}", stops)] : [P(wide), P("a\tb", stops), P(wider)];
            InWindow(640, paragraphs, (ed, w) =>
            {
                int middle = one ? 21 : 0, last = one ? 25 : 0;
                void Go(Paragraph from, int offset, Key key, int expected)
                {
                    ed.PlaceCaretAt(from, offset);
                    ed.InvalidateVisual();
                    Settle(w);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    w.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, "");
                    Settle(w);
                    Assert.True(ReferenceEquals(one ? paragraphs[0] : paragraphs[1], ed._caretPosition.Paragraph) && ed._caretPosition.Offset == middle + expected,
                        $"{(one ? "one paragraph" : "three")}, {key} from {offset}: {ed._caretPosition.Offset}");
                }
                Go(paragraphs[0], 15, Key.Down, 1);
                Go(paragraphs[^1], last + 10, Key.Up, 1);
                Go(paragraphs[^1], last + 45, Key.Up, 2);
            });
        }
    }

    [AvaloniaFact]
    public void WhileComposing_APointInALeader_IsAtItsNearerSide()
    {
        var p = P("a\tb", new TabStop(400, TabAlignment.Left, TabLeader.Dot));
        InWindow(640, [p], (ed, w) =>
        {
            var tab = Box(ed, p, 1);
            foreach (int caret in new[] { 0, 1, 2, 3 })
            {
                ed.PlaceCaretAt(p, caret);
                ed.SetPreedit("\uD55C");
                Settle(w);
                // The composition is part of the line: in front of the tab it leaves less of it.
                Assert.Equal((1, 2), (ed.GetPositionFromPoint(In(tab, 0.3)).Offset, ed.GetPositionFromPoint(In(tab, 0.8)).Offset));
                ed.SetPreedit(null);
            }
        });
    }

    // The second line starts with a tab, and right of the first one's end is right of the middle of it.
    [AvaloniaFact]
    public void RightOfALineBeforeATab_IsTheEndOfThatLine()
    {
        var p = P("a\tbbbb\tccccccc", new TabStop(100, TabAlignment.Left, TabLeader.Dot), new TabStop(270, TabAlignment.Left, TabLeader.Dot));
        InWindow(300, [p], (ed, w) =>
        {
            using (var l = ed.BuildTextLayout(p, ed.ContentLayoutWidth)) Assert.Equal([0, 6], l.TextLines.Select(x => x.FirstTextSourceIndex));
            double y = Box(ed, p, 0).Center.Y;
            var at = ed.GetPositionFromPoint(new Point(260, y));
            Assert.Equal((6, true), (at.Offset, at.AtLineEnd));
        });
    }
}
