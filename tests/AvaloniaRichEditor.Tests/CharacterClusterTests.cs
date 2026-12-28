using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// A character as one sees it is often several in the text: an emoji of a family, a flag, a skin tone, an accent of its own,
// a syllable of jamo. The keys stopped inside it, and Backspace took it apart.
public class CharacterClusterTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private const string Family = "\U0001F469\u200D\U0001F469\u200D\U0001F467", Korea = "\U0001F1F0\U0001F1F7", States = "\U0001F1FA\U0001F1F8",
        Thumb = "\U0001F44D\U0001F3FD", Heart = "\u2764\uFE0F", Key1 = "1\uFE0F\u20E3", Accent = "e\u0301", TwoAccents = "a\u0308\u0304",
        Han = "\u1112\u1161\u11AB", Hindi = "\u0928\u093F", England = "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F";

    private static readonly string[] Pieces =
        { "a", Family, Family, "b", Korea, States, Korea, " ", Thumb, Heart, Key1, "\t", Accent, "t", TwoAccents, Accent, "\n", Han, Han, "\uD55C", Hindi, England, "." };

    private static IReadOnlyList<int> Places(IEnumerable<string> pieces)
    {
        var at = new List<int> { 0 };
        foreach (var s in pieces) at.Add(at[^1] + s.Length);
        return at;
    }

    private static InteractionHost Host(Paragraph p)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(p);
        var h = InteractionHost.Create(new RichEditor { Document = d });
        h.Render();
        return h;
    }

    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text } } };

    private static string Text(InteractionHost h) => string.Concat(((Paragraph)h.Editor.Document!.Blocks[0]).Inlines.Select(i => i is Run r ? r.Text : "\uFFFC"));

    [AvaloniaTheory]
    [InlineData(RawInputModifiers.None)]
    [InlineData(RawInputModifiers.Shift)]
    public void TheArrows_StopOnlyBetweenCharacters(RawInputModifiers shift)
    {
        var places = Places(Pieces);
        var p = P(string.Concat(Pieces));
        using var h = Host(p);
        h.Editor.PlaceCaretAt(p, 0);
        foreach (int at in places.Skip(1)) { h.Key(Key.Right, shift); Assert.Equal(at, h.Caret.Offset); }
        foreach (int at in places.Reverse().Skip(1)) { h.Key(Key.Left, shift); Assert.Equal(at, h.Caret.Offset); }
    }

    [AvaloniaTheory]
    [InlineData(Key.Back)]
    [InlineData(Key.Delete)]
    public void OneKey_DeletesOneCharacter_AndUndoPutsThemBack(Key key)
    {
        var all = string.Concat(Pieces);
        var p = P(all);
        using var h = Host(p);
        h.Editor.PlaceCaretAt(p, key == Key.Back ? all.Length : 0);
        var left = Pieces.ToList();
        while (left.Count > 0)
        {
            left.RemoveAt(key == Key.Back ? left.Count - 1 : 0);
            h.Key(key);
            Assert.Equal(string.Concat(left), Text(h));
        }
        h.Editor.Undo();
        Assert.Equal(all, Text(h));
    }

    // Typed one after another, and one between two others.
    [AvaloniaFact]
    public void Typing_BetweenCharacters_LeavesThemWhole()
    {
        using var h = Host(P(""));
        h.Editor.PlaceCaretAt((Paragraph)h.Editor.Document!.Blocks[0], 0);
        foreach (var s in Pieces.Where(s => s is not ("\t" or "\n"))) h.Type(s);
        h.Key(Key.Back); // "."
        h.Key(Key.Left);
        h.Type(Family);
        h.Key(Key.Left);
        h.Type("x");
        var kept = string.Concat(Pieces.Where(s => s is not ("\t" or "\n" or ".")));
        Assert.Equal(kept[..^England.Length] + "x" + Family + England, Text(h));
        h.Key(Key.Delete);
        h.Key(Key.Back);
        Assert.Equal(kept, Text(h));
    }

    // A picture in the line is a character of its own, whatever joins the ones on its two sides.
    [AvaloniaFact]
    public void APictureBetweenTwoHalves_IsOneCharacter()
    {
        var pic = new InlineImage { Width = 20, Height = 20 };
        pic.SetImageData(Png, "image/png");
        var p = new Paragraph { Inlines = { new Run { Text = "\U0001F469\u200D" }, pic, new Run { Text = "\u200D\U0001F467\u0301" } } };
        using var h = Host(p);
        h.Editor.PlaceCaretAt(p, 0);
        foreach (int at in new[] { 3, 4, 5, 8 }) { h.Key(Key.Right); Assert.Equal(at, h.Caret.Offset); }
        foreach (int at in new[] { 5, 4, 3, 0 }) { h.Key(Key.Left); Assert.Equal(at, h.Caret.Offset); }
        h.Editor.PlaceCaretAt(p, 4);
        h.Key(Key.Back);
        Assert.Equal("\U0001F469\u200D\u200D\U0001F467\u0301", Text(h));
    }

    // Two runs in one character, as another program may write them.
    [AvaloniaFact]
    public void ACharacterInTwoFormats_IsStillOne()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "xe" }, new Run { Text = "\u0301y", FontWeight = FontWeight.Bold } } };
        using var h = Host(p);
        h.Editor.PlaceCaretAt(p, 3);
        h.Key(Key.Left);
        Assert.Equal(1, h.Caret.Offset);
        h.Key(Key.Delete);
        Assert.Equal("xy", Text(h));
    }

    // A double click took the first half of an emoji, and of a word with an accent of its own the letters before that.
    [AvaloniaTheory]
    [InlineData("\u0928\u093F\u0932 x", 1, "\u0928\u093F\u0932")]
    [InlineData("a " + Accent + "t" + Accent + " x", 3, Accent + "t" + Accent)]
    [InlineData("a " + Family + " x", 3, Family)]
    [InlineData("a \U00020BB7\u91CE x", 3, "\U00020BB7\u91CE")]
    public void ADoubleClick_SelectsWholeCharacters(string text, int at, string word)
    {
        var p = P(text);
        using var h = Host(p);
        var box = h.Editor.BuildTextLayout(p, 700).HitTestTextPosition(at);
        h.DoubleClick(new Point(10 + box.X + 2, box.Y + box.Height / 2));
        Assert.Equal(word, h.SelectedText);
    }

    // The caret in a word styles the word: all of it.
    [AvaloniaFact]
    public void Bold_WithTheCaretInAWordWithItsOwnAccents_StylesTheWord()
    {
        var p = P("t" + Accent + "t" + Accent + " x");
        using var h = Host(p);
        h.Editor.PlaceCaretAt(p, 1);
        h.Editor.ToggleBold();
        Assert.Equal("t" + Accent + "t" + Accent, ((Run)p.Inlines[0]).Text);
        Assert.Equal(FontWeight.Bold, ((Run)p.Inlines[0]).FontWeight);
    }

    // The half-width sound marks are letters by their category and marks to what is before them: what follows one is still
    // joined to it.
    [Theory]
    [InlineData("\U0001F469", "\uFF9E", "\u200D\U0001F467")]
    [InlineData("\U0001F469", "\uFF9F", "\u200D\U0001F467")]
    [InlineData("\uFF76", "\uFF9E", "")]
    [InlineData("\U0001F469", "\u0301", "\u200D\U0001F467")] // Control
    public void AHalfWidthSoundMark_IsPartOfWhatItIsOn(string letter, string mark, string joined)
        => Assert.Equal(1, RichEditor.PrevCharBoundary("x" + letter + mark + joined, 1 + (letter + mark + joined).Length));

    // Back from any place is where going forward from the start came from, whatever is put together.
    [Fact]
    public void Back_IsTheReverseOfForward()
    {
        var parts = Pieces.Concat(new[] { "\u200D", "\u0301", "\uFE0F", "\U0001F3FD", "\U0001F1F0", "\u1100", "\u1161", "\u094D", "\u0915", "\u0600", "^", "\uFF9E", "\uD83D" }).ToArray();
        var random = new Random(38);
        for (int round = 0; round < 3000; round++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 14)).Select(_ => parts[random.Next(parts.Length)]));
            var starts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
            for (int i = 0; i < starts.Length; i++)
            {
                int end = i + 1 < starts.Length ? starts[i + 1] : text.Length;
                Assert.True(starts[i] == RichEditor.PrevCharBoundary(text, end), $"{end} of {string.Join(" ", text.Select(c => ((int)c).ToString("X4")))}: {RichEditor.PrevCharBoundary(text, end)} for {starts[i]}");
            }
        }
    }

    // A key costs no more far into a paragraph than near its start, but for a row of flags, which is counted from its start.
    [Fact]
    public void TheEndOfALongParagraph_IsReachedAsFast()
    {
        foreach (var unit in new[] { "\uAC00", "\U0001F600", Accent, Thumb, Hindi, "word " })
        {
            var text = string.Concat(Enumerable.Repeat(unit, 100_000 / unit.Length));
            int at = text.Length;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (at > 0) at = RichEditor.PrevCharBoundary(text, at);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{unit}: {clock.Elapsed}");
        }
        foreach (var row in new[] { string.Concat(Enumerable.Repeat("\U0001F469\u200D", 30_000)), "a" + new string('\u0301', 100_000), string.Concat(Enumerable.Repeat(Korea, 25_000)) })
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RichEditor.PrevCharBoundary(row, row.Length);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{row[..2]}: {clock.Elapsed}");
        }
    }
}
