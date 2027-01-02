using System;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The place being read stays on screen across another paper and the other kind of view (RichEditor.ReadingPlace.cs). The view
// kept its offset, a number of pixels: in the middle of a long document it then showed another part of it. (Across a zoom and
// a window's width: ViewLeftoversTests.)
public class ReadingPlaceTests
{
    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };

    private static FlowDocument Lines(int n)
    {
        var doc = new FlowDocument();
        for (int i = 0; i < n; i++) doc.Blocks.Add(P($"[{i}] " + string.Join(' ', Enumerable.Range(0, 40).Select(w => $"w{w}"))));
        return doc;
    }

    private static readonly (string Name, Action<RichEditor> Change)[] Changes =
    {
        ("continuous", ed => ed.ViewMode = RichEditorViewMode.Continuous),
        ("no paper", ed => ed.PageSize = RichEditorPageSize.Continuous),
        ("A5", ed => ed.PageSize = RichEditorPageSize.A5),
        ("landscape", ed => ed.PageOrientation = RichEditorPageOrientation.Landscape),
        ("margins", ed => ed.PageMargin = new PageMargins(50, 40, 50, 40)),
        ("no boundaries", ed => ed.ShowPageBoundaries = false),
        ("two at once", ed => { ed.PageSize = RichEditorPageSize.A5; ed.PageOrientation = RichEditorPageOrientation.Landscape; }),
        ("margins the paper cannot have", ed => { ed.PageMargin = new PageMargins(80, 30, 80, 30); ed.PageSize = RichEditorPageSize.A5; }),
    };
    public static TheoryData<string, bool> EachChange()
    {
        var data = new TheoryData<string, bool>();
        foreach (var (name, _) in Changes) { data.Add(name, false); data.Add(name, true); }
        return data;
    }
    private static void Do(string change, RichEditorView view) => Changes.Single(c => c.Name == change).Change(view.Editor);

    private static (RichEditorPageSize, RichEditorPageOrientation, PageMargins, bool, RichEditorViewMode) Setup(RichEditor ed)
        => (ed.PageSize, ed.PageOrientation, ed.PageMargin, ed.ShowPageBoundaries, ed.ViewMode);
    private static void Restore(RichEditor ed, (RichEditorPageSize Size, RichEditorPageOrientation Way, PageMargins Margin, bool Boundaries, RichEditorViewMode View) to)
        => (ed.PageSize, ed.PageOrientation, ed.PageMargin, ed.ShowPageBoundaries, ed.ViewMode) = to;

    private static (InteractionHost host, RichEditorView view) Reading(Func<FlowDocument, TextPointer> caret, bool fit = false)
    {
        var view = new RichEditorView { Document = Lines(300), FitToWidth = fit };
        view.Editor.ViewMode = RichEditorViewMode.Page;
        view.Editor.PageSize = RichEditorPageSize.A4;
        var at = caret(view.Document!);
        view.Editor.NotifyDocumentChanged();
        var host = InteractionHost.CreateWithView(view, 1000, 600);
        view.Editor._caretPosition = view.Editor._selectionStart = view.Editor._selectionEnd = at;
        host.Render();
        host.Pump();
        return (host, view);
    }

    // How often the place on the screen is looked for meanwhile. It lays the document out on the paper before, so it is to be
    // once for a change, and not at all where it is not needed.
    private static int Asked(RichEditorView view, Action change)
    {
        int asked = 0;
        var was = view.Editor.PageSetupChanging;
        view.Editor.PageSetupChanging = () => { asked++; was!(); };
        try { change(); }
        finally { view.Editor.PageSetupChanging = was; }
        return asked;
    }

    // The paragraph at a height of the window.
    private static int ParagraphAt(RichEditorView view, double y)
    {
        double at = (view._scroller.Offset.Y + y - view.Editor.Margin.Top) / view.ZoomFactor;
        return view.Document!.Blocks.IndexOf(view.Editor.GetPositionFromPoint(view.Editor.MapViewToDoc(new Point(200, at))).Paragraph!);
    }

    private static void ScrollTo(InteractionHost host, RichEditorView view, int paragraph)
    {
        ScrollTo(host, view, (Paragraph)view.Document!.Blocks[paragraph]);
        Assert.Equal(paragraph, ParagraphAt(view, 1)); // precondition
    }

    private static void ScrollTo(InteractionHost host, RichEditorView view, Paragraph p)
    {
        double y = view.Editor.YOf(new RichEditor.ReadingPlace(p, 0, 0, 0))!.Value;
        view._scroller.Offset = view._scroller.Offset.WithY(view.Editor.Margin.Top + y * view.ZoomFactor + 4);
        host.Pump();
    }

    [AvaloniaTheory]
    [MemberData(nameof(EachChange))]
    public void AnotherPaperOrView_KeepsThePlaceBeingRead(string change, bool fit)
    {
        var (host, view) = Reading(doc => new TextPointer((Paragraph)doc.Blocks[0], 0), fit);
        using var _ = host;
        var before = Setup(view.Editor);
        ScrollTo(host, view, 200);
        double was = view._scroller.Offset.Y;

        Assert.Equal(change is "two at once" or "margins the paper cannot have" ? 2 : 1, Asked(view, () => Do(change, view))); // with each property set
        host.Pump();
        // The line is where it was; over it may be the top margin of a page.
        Assert.Contains(200, Enumerable.Range(0, 12).Select(i => ParagraphAt(view, 1 + i * 5)));
        Assert.InRange(ParagraphAt(view, 1), 199, 200);
        Assert.True(change == "no boundaries" || Math.Abs(view._scroller.Offset.Y - was) > 300, "precondition: the same offset is another place");

        Restore(view.Editor, before);
        host.Pump();
        Assert.Equal(200, ParagraphAt(view, 1));
        Assert.InRange(view._scroller.Offset.Y, was - 30, was + 30); // and back
    }

    // Where the caret is in the window, as it was drawn.
    private static double CaretOnScreen(InteractionHost host, RichEditorView view)
    {
        host.Render();
        return view.Editor.TranslatePoint(new Point(0, view.Editor._caretBar!.Value.Top), view._scroller)!.Value.Y;
    }

    private static void CaretStays(string change, Func<FlowDocument, TextPointer> caret, double within = 4)
    {
        var (host, view) = Reading(caret);
        using var _ = host;
        for (int i = 0; i < 2; i++) // drawn near it, it may be found elsewhere than from afar
        {
            view._scroller.Offset = view._scroller.Offset.WithY(view._scroller.Offset.Y + CaretOnScreen(host, view) - 250);
            host.Pump();
        }
        double was = CaretOnScreen(host, view);
        Assert.InRange(was, 240, 260); // precondition
        Assert.True(host.EditorHasFocus);

        Do(change, view);
        host.Pump();
        Assert.InRange(CaretOnScreen(host, view), was - within, was + within);
    }

    [AvaloniaTheory]
    [MemberData(nameof(EachChange))]
    public void AnotherPaperOrView_KeepsTheCaretsLineInPlace(string change, bool inACell) => CaretStays(change, doc =>
    {
        if (!inACell) return new TextPointer((Paragraph)doc.Blocks[200], 0);
        var table = Table(120, 2);
        doc.Blocks.Insert(200, table);
        return new TextPointer((Paragraph)table.Cells[60][0].Blocks[0], 0);
    });

    // In a table in the line of a paragraph, and in a table in a cell.
    [AvaloniaTheory]
    [InlineData("A5", false)]
    [InlineData("A5", true)]
    [InlineData("continuous", false)]
    [InlineData("continuous", true)]
    public void AnotherPaperOrView_KeepsACaretInAnInnerTableInPlace(string change, bool inALine) => CaretStays(change, doc =>
    {
        var inner = Table(20, 2);
        var outer = Table(3, 1);
        outer.Cells[1][0].Blocks.Insert(0, P("before"));
        outer.Cells[1][0].Blocks.Insert(1, inALine ? new Paragraph { Inlines = { new Run { Text = "with " }, new InlineTable { Table = inner } } } : inner);
        doc.Blocks.Insert(200, outer);
        return new TextPointer((Paragraph)inner.Cells[1][1].Blocks[0], 0); // what is over it breaks elsewhere
    });

    // In the text beside a table of several pages.
    [AvaloniaTheory]
    [InlineData("A5")]
    [InlineData("continuous")]
    public void AnotherPaperOrView_KeepsACaretBesideATallTableInPlace(string change) => CaretStays(change, doc =>
    {
        var line = new Paragraph { Inlines = { new Run { Text = "with " }, new InlineTable { Table = Table(120, 2) } } };
        doc.Blocks.Insert(200, line);
        return new TextPointer(line, 3);
    });

    // In the bottom margin of a page what is read is the start of the next one.
    [AvaloniaTheory]
    [InlineData("A5")]
    [InlineData("continuous")]
    public void FromTheFootOfAPage_TheNextOneIsWhatIsRead(string change)
    {
        var (host, view) = Reading(doc => new TextPointer((Paragraph)doc.Blocks[0], 0));
        using var _ = host;
        var ed = view.Editor;
        var first = ed.GetPositionFromPoint(new Point(12, ed.EnsurePageBreaks()[5] + 3));
        double Shown() => view.Editor.Margin.Top + ed.YOf(new RichEditor.ReadingPlace(first.Paragraph, first.Offset, 0, 0))!.Value - view._scroller.Offset.Y;
        double down = ed.PagePadTop + RichEditor.PageGap + 10;
        view._scroller.Offset = view._scroller.Offset.WithY(view._scroller.Offset.Y + Shown() - down);
        host.Pump();
        Assert.InRange(Shown(), down - 4, down + 4); // precondition
        Do(change, view);
        host.Pump();
        Assert.InRange(Shown(), down - 4, down + 4);
    }

    // The line of a caret is found again by adding up what is over it in its cell: that is to be where it is drawn.
    [AvaloniaTheory]
    [InlineData("in an inner table")]
    [InlineData("in a table in a line")]
    [InlineData("under a picture")]
    [InlineData("under a rule")]
    [InlineData("in a cell aligned to its foot")]
    public void TheLineOfACaretInACell_IsWhereItIsDrawn(string where)
    {
        var here = P("here");
        var (host, view) = Reading(doc =>
        {
            var (outer, inner) = (Table(3, 2), Table(3, 2));
            var cell = outer.Cells[1][1];
            inner.Cells[1][1].Blocks[0] = here;
            cell.Blocks.Insert(0, where switch
            {
                "in an inner table" => inner,
                "in a table in a line" => new Paragraph { Inlines = { new Run { Text = "with " }, new InlineTable { Table = inner } } },
                "under a picture" => new ImageBlock { Width = 40, Height = 60 },
                "under a rule" => new DividerBlock(),
                _ => here,
            });
            if (where.StartsWith("under")) cell.Blocks.Insert(1, here);
            if (where.EndsWith("foot"))
            {
                cell.VerticalAlignment = CellVerticalAlignment.Bottom;
                for (int i = 0; i < 5; i++) outer.Cells[1][0].Blocks.Add(P("beside"));
            }
            doc.Blocks.Insert(3, outer);
            return new TextPointer(here, 0);
        });
        using var _ = host;
        host.Render();
        Assert.InRange(view.Editor.YOf(new RichEditor.ReadingPlace(here, 0, 0, 0))!.Value - view.Editor._caretBar!.Value.Top, -2, 2);
    }

    private static TableBlock Table(int rows, int columns)
    {
        var table = new TableBlock(rows, columns);
        for (int r = 0; r < rows; r++) table.Cells[r][0].Blocks[0] = P(string.Join(' ', Enumerable.Repeat($"r{r}", 1 + r % 40)));
        return table;
    }

    // With no caret on the screen the row at the top of the window is what is read.
    [AvaloniaTheory]
    [MemberData(nameof(EachChange))]
    public void AnotherPaperOrView_KeepsTheRowBeingRead(string change, bool fit) => RowStays(change, fit, table => table);

    [AvaloniaTheory]
    [InlineData("A5", 1)]
    [InlineData("continuous", 1)]
    [InlineData("margins", 1)]
    [InlineData("A5", 36)] // the words before it in its line are not the same on another paper
    [InlineData("continuous", 36)]
    [InlineData("margins", 36)]
    public void AnotherPaperOrView_KeepsTheRowBeingRead_InALineOfText(string change, int words)
        => RowStays(change, false, table => new Paragraph { Inlines = { new Run { Text = string.Concat(Enumerable.Repeat("with ", words)) }, new InlineTable { Table = table } } });

    // Beside what the nearest line is looked for in: the place is then some way down the line of text, which goes on over the pages.
    [AvaloniaTheory]
    [InlineData("A5")]
    [InlineData("margins")]
    public void AnotherPaperOrView_KeepsTheRowBeingRead_OfANarrowTableInALine(string change) => RowStays(change, false, table =>
    {
        (table.ColumnWidths[0], table.ColumnWidths[1]) = (40, 20);
        foreach (var row in table.Cells) row[0].Blocks[0] = new Paragraph { Inlines = { new Run { Text = "row" } } };
        return new Paragraph { Inlines = { new Run { Text = "with " }, new InlineTable { Table = table } } };
    });

    private static void RowStays(string change, bool fit, Func<TableBlock, Block> put)
    {
        TableBlock table = Table(300, 2);
        var (host, view) = Reading(doc => { doc.Blocks.Insert(1, put(table)); return new TextPointer((Paragraph)doc.Blocks[0], 0); }, fit);
        using var _ = host;
        int RowAt(double y) => Enumerable.Range(8, 36).Max(i => // somewhere the table is, on narrow paper and on wide
        {
            double at = (view._scroller.Offset.Y + y - view.Editor.Margin.Top) / view.ZoomFactor;
            var p = view.Editor.GetPositionFromPoint(view.Editor.MapViewToDoc(new Point(i * 20, at))).Paragraph!;
            return table.Cells.FindIndex(row => row.Any(c => c.Blocks.Contains(p)));
        });
        ScrollTo(host, view, (Paragraph)table.Cells[200][0].Blocks[0]);
        Assert.Equal(200, RowAt(1)); // precondition

        Do(change, view);
        host.Pump();
        Assert.Contains(200, Enumerable.Range(0, 12).Select(i => RowAt(1 + i * 5)));
        Assert.InRange(RowAt(1), 199, 200);
    }

    // Nothing in it is text to go by.
    [AvaloniaTheory]
    [InlineData("A5")]
    [InlineData("continuous")]
    [InlineData("margins")]
    public void AnotherPaperOrView_KeepsThePartOfAPictureBeingRead(string change)
    {
        var picture = new ImageBlock { Width = 300, Height = 400 };
        var (host, view) = Reading(doc => { doc.Blocks.Insert(200, picture); return new TextPointer((Paragraph)doc.Blocks[0], 0); });
        using var _ = host;
        double TopOfIt() => view.Editor.YOf(new RichEditor.ReadingPlace(picture, -1, 0, 0))!.Value; // in the view, as it is on its page
        double PartAtTheTop() => (view._scroller.Offset.Y - view.Editor.Margin.Top - TopOfIt()) / 400;
        view._scroller.Offset = view._scroller.Offset.WithY(view.Editor.Margin.Top + TopOfIt() + 160);
        host.Pump();
        Assert.InRange(PartAtTheTop(), 0.38, 0.42); // precondition
        Do(change, view);
        host.Pump();
        Assert.InRange(PartAtTheTop(), 0.35, 0.45);
    }

    // At the very top nothing is lost; and where no paper is shown, another paper moves nothing.
    [AvaloniaTheory]
    [MemberData(nameof(EachChange))]
    public void AnotherPaperOrView_AtTheTop_StaysThere(string change, bool fit)
    {
        var (host, view) = Reading(doc => new TextPointer((Paragraph)doc.Blocks[1], 0), fit);
        using var _ = host;
        var before = Setup(view.Editor);
        view._scroller.Offset = default; // the caret's line was brought clear of the window's edge
        host.Pump();
        Assert.Equal(0, view._scroller.Offset.Y); // precondition
        Do(change, view);
        host.Pump();
        Assert.Equal(0, view._scroller.Offset.Y);
        Restore(view.Editor, before);
        host.Pump();
        Assert.Equal(0, view._scroller.Offset.Y);

        view.Editor.ViewMode = RichEditorViewMode.Continuous;
        host.Pump();
        ScrollTo(host, view, 200);
        double was = view._scroller.Offset.Y;
        Assert.Equal(0, Asked(view, () => view.Editor.PageSize = RichEditorPageSize.A5));
        host.Pump();
        Assert.Equal(was, view._scroller.Offset.Y);
    }

    // A margin the paper cannot have is refused: nothing changed.
    [AvaloniaFact]
    public void ARefusedMargin_MovesNothing()
    {
        var (host, view) = Reading(doc => new TextPointer((Paragraph)doc.Blocks[0], 0));
        using var _ = host;
        ScrollTo(host, view, 200);
        double was = view._scroller.Offset.Y;
        view.Editor.PageMargin = new PageMargins(300, 300, 300, 300);
        host.Pump();
        Assert.Equal(PageSetup.DefaultMargin, view.Editor.PageMargin);
        Assert.Equal(was, view._scroller.Offset.Y);
    }

    // A file on another paper is no change of paper: it starts at its top.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileOnAnotherPaper_StartsAtItsTop_AlsoRightAfterAChangeOfPaper(bool changedBefore)
    {
        var (host, view) = Reading(doc => new TextPointer((Paragraph)doc.Blocks[0], 0));
        using var _ = host;
        ScrollTo(host, view, 200);
        if (changedBefore) view.Editor.PageOrientation = RichEditorPageOrientation.Landscape;
        var next = Lines(300);
        next.PageSetup = new PageSetup { PageSize = RichEditorPageSize.A5 };
        Assert.Equal(0, Asked(view, () => view.Document = next));
        host.Pump();
        Assert.Equal(RichEditorPageSize.A5, view.Editor.PageSize); // precondition
        Assert.Equal(0, view._scroller.Offset.Y);
    }
}
