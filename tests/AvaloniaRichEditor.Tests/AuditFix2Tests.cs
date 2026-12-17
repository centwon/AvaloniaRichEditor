using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Second audit round: defects only the format layer and the public model API can reach — a soft break
// dropped on HTML export, an image-only cell lost on merge, and TextRange.Delete() leaving a paragraph
// with no inlines at all. The rest of the round is filed where its contract already lives: the oversized
// RTF parameter in DamagedRtfTests, and the two cases needing a REAL decoded bitmap (RTF export of a
// bitmap-only image, HTML import with one axis declared) in AvaloniaRichEditor.Tests.Render.
public class AuditFix2Tests
{
    // Shift+Enter is a `\n` INSIDE a run. HTML collapses a bare newline to a space, so the break was
    // lost on export while import turned `<br>` back into `\n` — the round trip only lost lines.
    [AvaloniaFact]
    public void ExportHtml_SoftBreakInRun_BecomesBr()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "one\ntwo" }));

        string html = HtmlDocumentFormatter.ToHtml(doc);

        Assert.Contains("<br/>", html);
        Assert.DoesNotContain("one\ntwo", html);
    }

    [AvaloniaFact]
    public void HtmlRoundTrip_SoftBreak_Survives()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "one\ntwo" }));

        var back = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(doc));

        Assert.Equal("one\ntwo", back.Blocks.OfType<Paragraph>().Single().Text());
    }

    // The space in front of a soft break is the case PreserveDroppableSpaces exists for: it has to
    // become &nbsp; BEFORE the newline turns into a tag, or HTML throws it away.
    [AvaloniaFact]
    public void HtmlRoundTrip_SpaceBeforeSoftBreak_Survives()
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "one \ntwo" }));

        var back = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(doc));

        Assert.Equal("one \ntwo", back.Blocks.OfType<Paragraph>().Single().Text());
    }

    // ...and the space AFTER one. `"\n "` left a whitespace-only text node right behind the <br/>, where HTML
    // (and this reader, which drops a separator after a line break) throws it away. When the run behind it was
    // a separate " " it went out as &nbsp; and survived the first trip, but the reader coalesced it into
    // `"\n "` and the second trip lost it — the HTML fuzz at 20000 seeds, seeds 14192 and 19657 (2026-12-17).
    // Both shapes are checked: one run (lost on the first trip) and two runs (lost on the second).
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void HtmlRoundTrip_SpaceAfterSoftBreak_Survives(bool splitRuns)
    {
        var para = splitRuns
            ? TestHelpers.Para(new Run { Text = "a", FontSize = 8 }, new Run { Text = "\n" }, new Run { Text = " " }, new Run { Text = "b", FontFamily = "Arial" })
            : TestHelpers.Para(new Run { Text = "a", FontSize = 8 }, new Run { Text = "\n " }, new Run { Text = "b", FontFamily = "Arial" });
        var doc = TestHelpers.Doc(para);

        var once = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(doc));
        var twice = HtmlDocumentFormatter.ParseHtml(HtmlDocumentFormatter.ToHtml(once));

        Assert.Equal("a\n b", once.Blocks.OfType<Paragraph>().Single().Text());
        Assert.Equal("a\n b", twice.Blocks.OfType<Paragraph>().Single().Text());
    }

    // A cell holding only an InlineImage has no non-empty Run, and the merge tested for TEXT: the
    // image stayed in the covered cell, which LogicalCells() skips — gone from render, navigation and
    // extraction, and destroyed outright by the next unmerge.
    [AvaloniaFact]
    public void MergeCells_KeepsInlineOnlyContentOfCoveredCell()
    {
        var tb = new TableBlock(1, 2);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "A" });
        var covered = tb.Cells[0][1].Para;
        covered.Inlines.Clear();
        covered.Inlines.Add(new InlineImage());

        tb.MergeCells(0, 0, 0, 1);

        int visibleImages = tb.LogicalCells()
            .SelectMany(x => x.cell.Blocks.OfType<Paragraph>())
            .SelectMany(p => p.Inlines.OfType<InlineImage>())
            .Count();
        Assert.Equal(1, visibleImages);
        // ...and it was re-parented onto the anchor, not merely left reachable.
        Assert.Same(tb.Cells[0][0].Para, tb.Cells[0][0].Para.Inlines.OfType<InlineImage>().Single().Parent);
    }

    [AvaloniaFact]
    public void MergeCells_KeepsInlineTableOfCoveredCell()
    {
        var tb = new TableBlock(1, 2);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "A" });
        var covered = tb.Cells[0][1].Para;
        covered.Inlines.Clear();
        covered.Inlines.Add(TestHelpers.Tbl("inner"));

        tb.MergeCells(0, 0, 0, 1);

        Assert.Single(tb.Cells[0][0].Para.Inlines.OfType<InlineTable>());
    }

    // The oversized-RTF-parameter case lives in DamagedRtfTests, which owns the "what counts as a
    // damaged file" contract that tolerating it changes.

    // TextRange.Delete() is public API. Called on a range covering a paragraph's entire content it
    // removed every inline, breaking the "a paragraph always holds at least one Run" invariant the
    // offset model is built on. The editor's own delete paths restored it; a library caller's did not.
    [AvaloniaFact]
    public void TextRangeDelete_WholeParagraph_KeepsARun()
    {
        var p = TestHelpers.Para(new Run { Text = "hello" });
        TestHelpers.Doc(p);

        new TextRange(new TextPointer(p, 0), new TextPointer(p, 5)).Delete();

        Assert.Single(p.Inlines);
        Assert.Equal("", p.Text());
    }

    [AvaloniaFact]
    public void TextRangeDelete_ParagraphOfOnlyAnImage_KeepsARun()
    {
        var p = TestHelpers.Para(TestHelpers.Img());
        TestHelpers.Doc(p);

        new TextRange(new TextPointer(p, 0), new TextPointer(p, 1)).Delete();

        Assert.Single(p.Inlines);
        Assert.IsType<Run>(p.Inlines[0]);
    }
}
