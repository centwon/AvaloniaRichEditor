using System;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>What a host's own tab stop dialog or ruler works with (issue #132): <see cref="RichEditor.GetTabStops"/>,
/// <see cref="RichEditor.SetTabStops"/> and <see cref="RichEditor.GetCaretTextExtent"/>.</summary>
public class TabStopApiTests
{
    private static Paragraph P(string text, params TabStop[] stops) => new() { TabStops = stops, Inlines = { new Run { Text = text } } };
    private static TabStop L(double x) => new(x);
    private static RichEditor Editor(params Block[] blocks) => new() { PageSize = RichEditorPageSize.Continuous, Document = TestHelpers.Doc(blocks) };

    private static void Select(RichEditor ed, Paragraph from, int start, Paragraph to, int end)
        => (ed._selectionStart, ed._selectionEnd, ed._caretPosition) = (new TextPointer(from, start), new TextPointer(to, end), new TextPointer(to, end));

    [AvaloniaFact]
    public void SetTabStops_IsForEverySelectedParagraph_AndOneUndoStep()
    {
        var (a, b, c) = (P("a", L(10)), P("b"), P("c", L(30)));
        var ed = Editor(a, b, c);
        Select(ed, a, 0, b, 1);
        string before = ed.ToJson();
        ed.SetTabStops([L(200), new TabStop(100, TabAlignment.Right, TabLeader.Dot), L(-5)]);
        TabStop[] kept = [new TabStop(100, TabAlignment.Right, TabLeader.Dot), L(200)];
        Assert.Equal([kept, kept, [L(30)]], ed.Document!.Blocks.Cast<Paragraph>().Select(p => p.TabStops.ToArray()));
        Assert.Equal(kept, ed.GetTabStops());
        ed.Undo();
        Assert.Equal((before, false), (ed.ToJson(), ed.CanUndo));
    }

    [AvaloniaFact]
    public void SetTabStops_ToWhatIsThere_OrInAReadOnlyEditor_IsNoEdit()
    {
        var p = P("a", L(100), L(200));
        var ed = Editor(p);
        ed.MarkSaved();
        Select(ed, p, 0, p, 0);
        ed.SetTabStops([L(200), L(100)]);
        ed.IsReadOnly = true;
        ed.SetTabStops([]);
        Assert.Equal([L(100), L(200)], ed.GetTabStops());
        Assert.Equal((false, false), (ed.CanUndo, ed.IsModified));
        ed.IsReadOnly = false;
        ed.SetTabStops([]);
        Assert.Equal((0, true), (ed.GetTabStops().Count, ed.CanUndo));
    }

    [AvaloniaFact]
    public void GetTabStops_IsTheCaretsParagraph_AsTheToolbarsAlignmentIs()
    {
        var (a, b) = (P("a", L(10)), P("b", L(20)));
        b.TextAlignment = TextAlignment.Right;
        var ed = Editor(a, b);
        Select(ed, a, 0, b, 1);
        Assert.Equal((L(20), TextAlignment.Right), (Assert.Single(ed.GetTabStops()), ed.GetCaretFormat().Align));
        Select(ed, b, 1, a, 0);
        Assert.Equal((L(10), TextAlignment.Left), (Assert.Single(ed.GetTabStops()), ed.GetCaretFormat().Align));
    }

    // Before the first click SetTabStops works on the first paragraph. Read as having no stops, it would lose those it has
    // when a dialog hands back what it was given.
    [AvaloniaFact]
    public void BeforeTheFirstClick_AllOfThemAreForTheFirstParagraph()
    {
        var a = P("a", L(10));
        a.Indent = 30;
        var ed = Editor(a, P("b"));
        Assert.Null(ed._caretPosition.Paragraph);
        Assert.Equal([L(10)], ed.GetTabStops());
        double left = ed.GetCaretTextExtent()!.Value.Left;
        ed.SetTabStops([L(50)]);
        Assert.Equal([L(50)], a.TabStops);
        Assert.Equal(left, ed.GetCaretTextExtent()!.Value.Left);
        ed.Document = null;
        Assert.Empty(ed.GetTabStops());
        Assert.Null(ed.GetCaretTextExtent());
    }

    // Every place a paragraph can be in. The caret, as drawn, is the measure: in front of the first character it stands at
    // the left end, and behind the last one of a right-aligned line at the right end.
    [AvaloniaTheory]
    [InlineData("plain")]
    [InlineData("indented")]
    [InlineData("list")]
    [InlineData("cell")]
    [InlineData("merged")]
    [InlineData("nested")]
    [InlineData("inline")]
    [InlineData("inline in cell")]
    public void GetCaretTextExtent_IsWhereTheCaretShowsTheLineToBe(string place)
    {
        foreach (string view in new[] { "continuous", "paper", "pages" })
        {
            var p = P("ab");
            var ed = EditorWith(p, place, view);
            using var h = InteractionHost.Create(ed, width: 1000);

            Select(ed, p, 0, p, 0);
            h.Render();
            double left = ed.MapDocToView(ed._lastCaretPoint).X;
            p.TextAlignment = TextAlignment.Right;
            ed.NotifyDocumentChanged();
            Select(ed, p, 2, p, 2);
            h.Render();
            double right = ed.MapDocToView(ed._lastCaretPoint).X;

            var extent = ed.GetCaretTextExtent()!.Value;
            Assert.Equal((view, Math.Round(left, 2), Math.Round(right, 2)), (view, Math.Round(extent.Left, 2), Math.Round(extent.Left + extent.Width, 2)));
        }
    }

    // The default stops are drawn from the column's edge on: from Left they would be off by the indent.
    [AvaloniaTheory]
    [InlineData("plain")]
    [InlineData("indented")]
    [InlineData("list")]
    [InlineData("cell")]
    [InlineData("merged")]
    [InlineData("nested")]
    [InlineData("inline")]
    [InlineData("inline in cell")]
    public void GetCaretTextExtent_ColumnLeft_IsWhereTheDefaultStopsCountFrom(string place)
    {
        foreach (string view in new[] { "continuous", "paper", "pages" })
        {
            var p = P("ab\tc", L(5)); // a stop already passed: the tab goes to a default one
            var ed = EditorWith(p, place, view);
            ed.Document!.DefaultTabStop = 70;
            using var h = InteractionHost.Create(ed, width: 1000);
            double CaretAt(int offset)
            {
                Select(ed, p, offset, p, offset);
                h.Render();
                return ed.MapDocToView(ed._lastCaretPoint).X;
            }

            double tab = CaretAt(2), column = ed.GetCaretTextExtent()!.Value.ColumnLeft;
            Assert.Equal((view, Math.Round(column + 70 * (Math.Floor((tab - column) / 70) + 1), 2)), (view, Math.Round(CaretAt(3), 2)));
        }
    }

    private static RichEditor EditorWith(Paragraph p, string place, string view)
    {
        var ed = Editor(place switch
        {
            "plain" or "indented" or "list" => [p],
            "inline" => [Host(p)],
            _ => [P(""), Table(place, p), P("")],
        });
        if (place != "plain") p.Indent = 30;
        if (place == "indented") p.MarginRight = 40;
        if (place is "list" or "nested") (p.ListType, p.ListLevel) = (ListKind.Bullet, 1);
        if (view != "continuous") ed.PageSize = RichEditorPageSize.A4;
        if (view != "continuous") ed.ViewMode = RichEditorViewMode.Page;
        ed.ShowPageBoundaries = view == "pages";
        return ed;
    }

    private static Paragraph Host(Paragraph inside)
    {
        var it = new InlineTable { Table = Table("cell", inside) };
        return new Paragraph { Indent = 20, TextAlignment = TextAlignment.Center, Inlines = { new Run { Text = "xyz" }, it, new Run { Text = "w" } } };
    }

    private static TableBlock Table(string place, Paragraph p)
    {
        var tb = new TableBlock(2, 3) { Indent = place == "merged" ? 15 : 0 };
        for (int i = 0; i < 3; i++) tb.ColumnWidths[i] = 160 + 20 * i;
        if (place == "merged") tb.MergeCells(1, 1, 1, 2);
        tb.Cells[1][1].Blocks = [place switch { "nested" => Table("cell", p), "inline in cell" => Host(p), _ => p }];
        if (place == "nested") { tb.ColumnWidths[1] = 600; tb.Cells[1][1].Blocks.Add(P("")); }
        if (place == "inline in cell") tb.ColumnWidths[1] = 640;
        return tb;
    }

    // What the two are for: a stop set at a place on the ruler is where the text after the tab starts on the screen.
    [AvaloniaFact]
    public void AStopThatIsSet_IsWhereTheTextGoes()
    {
        var p = P("a\tb");
        p.Indent = 30;
        using var h = InteractionHost.Create(Editor(p));
        Select(h.Editor, p, 2, p, 2);
        h.Editor.SetTabStops([L(150)]);
        h.Render();
        Assert.Equal(h.Editor.GetCaretTextExtent()!.Value.Left + 150, h.Editor._lastCaretPoint.X, 2);
    }
}
