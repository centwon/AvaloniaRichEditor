using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Two host-facing leftovers of the 2026-12-18 audit.
//
// Find/Replace compares UTF-16 units, so a query that is half of a surrogate pair "matched" inside every character
// that has that half: Replace All with a lone high surrogate tore each emoji in two and left the document holding
// unpaired surrogates. A match that splits a pair is no match.
//
// The automation peer's SetValue made one paragraph per '\n' line and cleaned CR only: another line-break
// character stayed inside a line (a soft break, or — U+000B, U+000C — a space once HTML had collapsed it).
public class AuditLeftovers2Tests
{
    private const string Emoji = "\U0001F600"; // D83D DE00

    private static RichEditor Editor(string text)
    {
        var ed = new RichEditor { Document = TestHelpers.Doc(TestHelpers.Para(new Run { Text = text })), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        return ed;
    }

    // By name: an attribute argument cannot hold an unpaired surrogate (metadata is UTF-8, it arrives as U+FFFD).
    private static string Half(string which) => which switch
    {
        "high" => "\uD83D",
        "low" => "\uDE00",
        "a+high" => "a\uD83D",
        _ => "\uDE00b",
    };

    private static string[] Lines(RichEditor ed)
        => ed.Document!.Blocks.OfType<Paragraph>().Select(p => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text))).ToArray();

    [AvaloniaTheory]
    [InlineData("high")]
    [InlineData("low")]
    [InlineData("a+high")]
    [InlineData("low+b")]
    public void ReplaceAll_WithHalfOfAPair_LeavesTheCharacterWhole(string which)
    {
        string query = Half(which);
        var ed = Editor("a" + Emoji + "b " + Emoji);
        Assert.Equal(0, ed.ReplaceAll(query, "x", true));
        Assert.Equal("a" + Emoji + "b " + Emoji, Lines(ed).Single());
        Assert.False(ed.CanUndo);
    }

    [AvaloniaTheory]
    [InlineData("high")]
    [InlineData("low")]
    public void Find_WithHalfOfAPair_FindsNothing(string which)
    {
        string query = Half(which);
        var ed = Editor("a" + Emoji + "b");
        Assert.False(ed.FindNext(query, true));
        Assert.False(ed.FindPrev(query, true));
        ed.SetFindHighlight(query, true);
        Assert.Equal(0, ed.GetFindMatchPosition().total);
        Assert.False(ed.ReplaceNext(query, "x", true));
        Assert.Equal("a" + Emoji + "b", Lines(ed).Single());
    }

    // The whole character is still found, and so is a half that really stands alone in the text.
    [AvaloniaFact]
    public void TheWholeCharacter_AndAHalfStandingAlone_AreStillFound()
    {
        var ed = Editor("a" + Emoji + "b" + Emoji);
        Assert.Equal(2, ed.ReplaceAll(Emoji, "x", true));
        Assert.Equal("axbx", Lines(ed).Single());

        var lone = Editor("a\uD83Db" + Emoji);
        Assert.Equal(1, lone.ReplaceAll("\uD83D", "x", true));
        Assert.Equal("axb" + Emoji, Lines(lone).Single());
    }

    [AvaloniaTheory]
    [InlineData("\v")]
    [InlineData("\f")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\r\n")]
    [InlineData("\n")]
    public void AutomationSetValue_MakesAParagraphPerLine_WhateverBreaksTheLine(string br)
    {
        var ed = Editor("old");
        new RichEditorAutomationPeer(ed).SetValue("a" + br + "b");
        Assert.Equal(new[] { "a", "b" }, Lines(ed));
    }
}
