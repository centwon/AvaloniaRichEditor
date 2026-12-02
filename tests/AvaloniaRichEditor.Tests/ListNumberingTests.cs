using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Issue #104: nested ordered lists shared one counter — the first child of "1." drew as "b)" and the next parent
// as "3.", on screen and in RTF. Each level counts on its own now: an ordered item steps its level and clears the
// deeper ones, a bullet clears its level and the deeper ones, anything that is not a list item starts over. The
// render (top level and cells) and the RTF writer use the same rule; a table cell starts its own count.
public class ListNumberingTests
{
    private static Paragraph Item(int level, string text, ListKind kind = ListKind.Ordered) => new()
    {
        ListType = kind,
        ListLevel = level,
        ListMarker = kind == ListKind.Bullet ? ListMarkerStyle.Default
            : level == 0 ? ListMarkerStyle.Default : level == 1 ? ListMarkerStyle.LowerAlpha : ListMarkerStyle.LowerRoman,
        Inlines = { new Run { Text = text } },
    };

    private static FlowDocument Doc(params Block[] blocks)
    {
        var doc = new FlowDocument();
        foreach (var b in blocks) doc.Blocks.Add(b);
        return doc;
    }

    // Levels 0, 1, 2, 1, 0, 1, 0 — the issue's sequence, with an empty first child (as right after indenting).
    private static FlowDocument Nested() => Doc(
        Item(0, "p1"), Item(1, ""), Item(2, "g"), Item(1, "c2"), Item(0, "p2"), Item(1, "c"), Item(0, "p3"));

    private static readonly string[] NestedMarkers = { "1.", "a)", "i)", "b)", "2.", "a)", "3." };

    private static List<string> Drawn(FlowDocument doc)
    {
        using var host = InteractionHost.Create(new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous });
        host.Editor.DrawnListMarkers = new();
        host.Render();
        return host.Editor.DrawnListMarkers.Select(d => RichEditor.ListMarkerText(d.p.ListType, d.p.ListMarker, d.num)).ToList();
    }

    // The text the RTF writer puts before each item's \tab (after our marker tag).
    private static List<string> RtfMarkers(FlowDocument doc)
        => Regex.Matches(RtfDocumentFormatter.Write(doc), @"\{\\\*\\armk[bn]\d*\}([^\\]*)\\tab").Select(m => m.Groups[1].Value).ToList();

    [AvaloniaFact]
    public void Render_NumbersEachLevelOnItsOwn()
        => Assert.Equal(NestedMarkers, Drawn(Nested()));

    [AvaloniaFact]
    public void Rtf_NumbersEachLevelOnItsOwn()
        => Assert.Equal(NestedMarkers, RtfMarkers(Nested()));

    [AvaloniaFact]
    public void ABulletInside_KeepsTheOuterCount_AndAPlainParagraph_StartsOver()
    {
        var doc = Doc(Item(0, "a"), Item(1, "x", ListKind.Bullet), Item(0, "b"),
                      new Paragraph { Inlines = { new Run { Text = "plain" } } }, Item(0, "c"));
        var expected = new[] { "1.", "•", "2.", "1." };
        Assert.Equal(expected, Drawn(doc));
        // RTF writes the bullet escaped (\uN), which the marker pattern does not read: compare the numbers.
        Assert.Equal(expected.Where(m => m != "•"), RtfMarkers(doc));
    }

    [AvaloniaFact]
    public void InATableCell_EachLevelCountsOnItsOwn_OnScreenAndInRtf()
    {
        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Blocks.Clear();
        foreach (var p in new[] { Item(0, "p1"), Item(1, "c1"), Item(0, "p2") }) tb.Cells[0][0].Blocks.Add(p);
        var doc = Doc(new Paragraph { Inlines = { new Run { Text = "" } } }, tb, new Paragraph { Inlines = { new Run { Text = "" } } });
        var expected = new[] { "1.", "a)", "2." };

        Assert.Equal(expected, Drawn(doc));
        Assert.Equal(expected, RtfMarkers(doc)); // the cell writer numbered every item 1
    }
}
