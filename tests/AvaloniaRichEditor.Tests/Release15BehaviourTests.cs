using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>The behaviour changes of 1.5.0. Each failed before its change; the ones
/// marked "Control" hold what was to stay as it was.</summary>
public class Release15BehaviourTests
{
    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };
    private static FlowDocument Doc(params Block[] blocks) { var d = new FlowDocument(); foreach (var b in blocks) d.Blocks.Add(b); return d; }
    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    private static TableBlock Table(int rows, int cols)
    {
        var tb = new TableBlock(rows, cols);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++) ((Run)tb.Cells[r][c].Para.Inlines[0]).Text = $"{r}{c}";
        return tb;
    }
    private static string Grid(TableBlock tb) => string.Join("|", tb.Cells.Select(row => string.Join(",", row.Select(c => Text(c.Para)))));

    // ---- a new editor has an empty document -----------------------------------------------------------------

    [AvaloniaFact]
    public void ANewEditor_HoldsAnEmptyUnmodifiedDocument()
    {
        var ed = new RichEditor();
        int raised = 0;
        ed.IsModifiedChanged += (_, _) => raised++;
        Assert.NotNull(ed.Document);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(ed.IsDocumentEmpty);
        Assert.False(ed.IsModified);
        Assert.False(ed.CanUndo);
        Assert.Equal(0, raised);
    }

    // Control: the page setup a host asks for in the initializer is still the host's, for every document it opens.
    [AvaloniaFact]
    public void TheHostsPageSetup_StillReachesTheNextDocument()
    {
        var ed = new RichEditor { PageSize = RichEditorPageSize.A5 };
        Assert.False(ed.IsModified);
        ed.LoadHtml("<p>x</p>");
        Assert.Equal(RichEditorPageSize.A5, ed.PageSize);
    }

    // Control: a bound document wins over the one the editor starts with, and a style or binding can still set it.
    [AvaloniaFact]
    public void ABoundDocument_ReplacesTheFirstOne()
    {
        var doc = Doc(P("bound"));
        var ed = new RichEditor();
        ed.Bind(RichEditor.DocumentProperty, new Avalonia.Data.Binding { Source = doc });
        Assert.Same(doc, ed.Document);
    }

    // ---- deleting rows and columns from the menu ------------------------------------------------------------

    private static void Menu(RichEditor ed, TableBlock tb, int r, int c, string key)
    {
        var items = new List<Control>();
        ed.AddTableStructureItems(items, tb, tb.Cells[r][c].Para, true);
        var mi = items.OfType<MenuItem>().Single(m => (m.Header as string) == RichEditorLocalization.GetString(key));
        Assert.True(mi.IsEnabled);
        mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static (InteractionHost h, TableBlock tb) Selected(int r0, int c0, int r1, int c1, int rows = 4, int cols = 3)
    {
        var tb = Table(rows, cols);
        var h = InteractionHost.Create(new RichEditor { Document = Doc(P("above"), tb, P("below")) });
        h.Editor._selectionStart = new TextPointer(tb.Cells[r0][c0].Para, 0);
        h.Editor._selectionEnd = h.Editor._caretPosition = new TextPointer(tb.Cells[r1][c1].Para, 2);
        return (h, tb);
    }

    [AvaloniaFact]
    public void DeleteRow_FromTheMenu_TakesEverySelectedRow_InOneUndoStep()
    {
        var (h, tb) = Selected(1, 0, 2, 1);
        using var _ = h;
        Menu(h.Editor, tb, 2, 0, "DeleteRow");
        Assert.Equal("00,01,02|30,31,32", Grid(tb));
        Assert.Same(tb.Cells[1][0].Para, h.Editor._caretPosition.Paragraph);
        h.Editor.Undo();
        Assert.Equal(4, h.Editor.Document!.Blocks.OfType<TableBlock>().Single().Rows);
    }

    [AvaloniaFact]
    public void DeleteColumn_FromTheMenu_TakesEverySelectedColumn()
    {
        var (h, tb) = Selected(0, 1, 1, 2);
        using var _ = h;
        Menu(h.Editor, tb, 0, 1, "DeleteColumn");
        Assert.Equal("00|10|20|30", Grid(tb));
    }

    // With every row selected the table goes, as cutting them does: rows cannot be left when all are deleted.
    [AvaloniaTheory]
    [InlineData("DeleteRow")]
    [InlineData("DeleteColumn")]
    public void DeletingEveryRowOrColumn_FromTheMenu_TakesTheTable(string key)
    {
        var (h, tb) = Selected(0, 0, 3, 2);
        using var _ = h;
        Menu(h.Editor, tb, 0, 0, key);
        Assert.Empty(h.Editor.Document!.Blocks.OfType<TableBlock>());
        h.Editor.Undo();
        Assert.Single(h.Editor.Document!.Blocks.OfType<TableBlock>());
    }

    // Control: a cell outside the selected ones is that cell's row, and the public command keeps its one row.
    [AvaloniaFact]
    public void OneRow_IsStillOneRow()
    {
        var (h, tb) = Selected(0, 0, 1, 1);
        using (h) { Menu(h.Editor, tb, 3, 0, "DeleteRow"); Assert.Equal("00,01,02|10,11,12|20,21,22", Grid(tb)); }
        var (h2, tb2) = Selected(0, 0, 1, 1);
        using (h2) { h2.Editor.DeleteRow(); Assert.Equal(3, tb2.Rows); }
    }

    // ---- a column added to a table that fills the page ------------------------------------------------------

    [AvaloniaFact]
    public void AddingAColumn_ToATableAsWideAsTheText_ShrinksTheColumnsInProportion()
    {
        var tb = Table(2, 3);
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(P("above"), tb, P("below")) });
        double room = h.Editor.ContentLayoutWidth - 20;
        tb.ColumnWidths[0] = room / 2; tb.ColumnWidths[1] = tb.ColumnWidths[2] = room / 4;
        h.Render();
        Assert.True(h.Editor.InsertTableColumn(tb, 3));
        Assert.Equal(room, tb.ColumnWidths.Sum(), 3);
        Assert.Equal(2, tb.ColumnWidths[0] / tb.ColumnWidths[1], 6);
        h.Render(); // the drawn grid follows
        Assert.Equal(room, h.RowHandles.First(r => ReferenceEquals(r.tb, tb)).rect.Width, 0);
    }

    [AvaloniaFact]
    public void AddingAColumn_ToATableInACell_KeepsItInTheCell()
    {
        var outer = Table(1, 2);
        outer.ColumnWidths[0] = 210;
        var inner = Table(1, 2);
        outer.Cells[0][0].Blocks.Add(inner);
        outer.Cells[0][0].Blocks.Add(P("tail"));
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(outer, P("below")) });
        Assert.True(h.Editor.InsertTableColumn(inner, 1));
        Assert.Equal(200, inner.ColumnWidths.Sum(), 3);
    }

    // They narrowed without end: after some fifty columns none could be seen or clicked. 20 px is as far as dragging goes.
    [AvaloniaFact]
    public void AddingColumns_NarrowsNoneBelow20()
    {
        var tb = Table(1, 2);
        var thin = Table(1, 2);
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(tb, P("mid"), thin, P("below")) });
        double room = h.Editor.ContentLayoutWidth - 20;
        tb.ColumnWidths[0] = room - 30; tb.ColumnWidths[1] = 30;
        for (int i = 0; i < 60; i++)
        {
            h.Editor.InsertTableColumn(tb, 2);
            Assert.All(tb.ColumnWidths, w => Assert.InRange(w, 20 - 1e-9, room));
            Assert.Equal(Math.Max(room, 20 * tb.Columns), tb.ColumnWidths.Sum(), 3); // the wider ones make the room while there is any
        }
        // One narrower already, as a file may say, stays as it is.
        thin.ColumnWidths[0] = room - 5; thin.ColumnWidths[1] = 5;
        h.Editor.InsertTableColumn(thin, 2);
        Assert.Equal((5.0, room), (thin.ColumnWidths[1], Math.Round(thin.ColumnWidths.Sum(), 6)));
    }

    // Control: a table with room grows by its new column, and one already wider than the text is not pulled in further than
    // it was.
    [AvaloniaFact]
    public void AddingAColumn_WithRoom_OrPastTheEdgeAlready_KeepsTheRest()
    {
        var small = Table(1, 2);
        var wide = Table(1, 2);
        wide.ColumnWidths[0] = 900; wide.ColumnWidths[1] = 100;
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(small, P("mid"), wide, P("below")) });
        h.Editor.InsertTableColumn(small, 1);
        Assert.Equal(new[] { 100.0, 100, 100 }, small.ColumnWidths);
        h.Editor.InsertTableColumn(wide, 2);
        Assert.Equal(1000, wide.ColumnWidths.Sum(), 3);
    }

    // ---- footnotes ------------------------------------------------------------------------------------------

    private static FlowDocument Rtf(string body) => RtfDocumentFormatter.Parse(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Arial;}}" + body + "}");
    private static string Shape(FlowDocument d) => string.Join("|", d.Blocks.Select(b => b is Paragraph p ? Text(p) : b.GetType().Name));

    [AvaloniaTheory]
    // Word: the mark, then the note with the mark again.
    [InlineData(@"\pard one{\super\chftn}{\footnote\pard\plain\s1 {\super\chftn} First note.} two\par\pard three\par", "one[1] two|three|[1] First note.")]
    [InlineData(@"\pard one{\super\chftn{\footnote\pard\plain {\super\chftn} First.}} two{\super\chftn{\footnote\ftnalt\pard\plain {\super\chftn} End.}}\par", "one[1] two[2]|[1] First.|[2] End.")]
    // LibreOffice marks the group as optional.
    [InlineData(@"\pard one{\super\chftn}{\*\footnote\pard\plain {\super\chftn} Note.} two\par", "one[1] two|[1] Note.")]
    // A mark of the author's own.
    [InlineData(@"\pard one{\super *}{\footnote\pard\plain * Own.} two{\super\chftn}{\footnote {\super\chftn} Next.}\par", "one* two[1]|* Own.|[1] Next.")]
    [InlineData(@"\pard one{\super\chftn}{\footnote\pard {\super\chftn} A\par\pard B\par} two\par", "one[1] two|[1] A|B")]
    // What the author deleted, with its note.
    [InlineData(@"\pard one{\deleted x{\super\chftn}{\footnote\pard {\super\chftn} Gone.}} two{\super\chftn}{\footnote {\super\chftn} Kept.}\par", "one two[1]|[1] Kept.")]
    public void AFootnote_GoesToTheEndOfTheDocument(string body, string shape) => Assert.Equal(shape, Shape(Rtf(body)));

    // The note's own \pard and \qr were taken by the paragraph it hangs from, and in a cell its \par split the cell.
    [AvaloniaFact]
    public void AFootnote_LeavesItsParagraphAndItsCellAlone()
    {
        var doc = Rtf(@"\pard\qc\li300 title{\super\chftn}{\footnote\pard\plain\qr {\b\chftn} note} end\par"
            + @"\trowd\cellx3000\cellx6000\pard\intbl a{\super\chftn}{\footnote\pard\plain {\super\chftn} in\par cell} b\cell c\cell\row\pard\par");
        var title = (Paragraph)doc.Blocks[0];
        Assert.Equal((Avalonia.Media.TextAlignment.Center, 20.0), (title.TextAlignment, title.Indent));
        var tb = doc.Blocks.OfType<TableBlock>().Single();
        Assert.Equal("a[2] b", Text(Assert.IsType<Paragraph>(Assert.Single(tb.Cells[0][0].Blocks))));
        Assert.Equal("c", Text(tb.Cells[0][1].Para));
        var tail = doc.Blocks.OfType<Paragraph>().Select(Text).ToList();
        Assert.Equal(new[] { "[1] note", "[2] in", "cell" }, tail.TakeLast(3));
        var note = doc.Blocks.OfType<Paragraph>().First(p => Text(p) == "[1] note");
        Assert.Equal(Avalonia.Media.TextAlignment.Right, note.TextAlignment);
    }

    // A file cut off inside a note is still a damaged file, and notes in notes do not take the stack.
    [AvaloniaFact]
    public void ADamagedFootnote_IsReported_AndDeepOnesAreSafe()
    {
        Assert.False(RtfDocumentFormatter.TryParse(@"{\rtf1\pard one{\footnote note", out _, out _));
        var deep = @"{\rtf1\pard one" + string.Concat(Enumerable.Repeat(@"{\footnote ", 100_000)) + "x" + new string('}', 100_000) + @"\par}";
        Assert.True(RtfDocumentFormatter.TryParse(deep, out var doc, out _));
        Assert.Equal("one|x", Shape(doc));
    }

    // ---- the paper, picked from the toolbar -----------------------------------------------------------------

    private static ComboBox Paper(RichEditorToolbar tb) => Combo(tb, RichEditorPageSize.A4);
    private static ComboBox Combo(RichEditorToolbar tb, object tag)
        => Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(tb).OfType<ComboBox>()
            .First(c => c.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Tag, tag)));
    private static void Pick(ComboBox c, object tag) => c.SelectedItem = c.Items.OfType<ComboBoxItem>().First(i => Equals(i.Tag, tag));

    private static (InteractionHost h, RichEditorToolbar tb) WithToolbar(bool readOnly = false)
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A4 };
        ed.LoadDocument(Doc(P("text")));
        ed.IsReadOnly = readOnly;
        var r = InteractionHost.CreateWithToolbar(ed, 2000);
        r.toolbar.ToolbarLevel = ToolbarLevel.Maximum; // the page controls live there
        r.host.Pump();
        Assert.False(ed.IsModified);
        return r;
    }

    [AvaloniaFact]
    public void PickingAPaperOrOrientation_IsAChangeToSave()
    {
        var (h, tb) = WithToolbar();
        using var _ = h;
        Pick(Paper(tb), RichEditorPageSize.A5);
        Assert.Equal(RichEditorPageSize.A5, h.Editor.PageSize);
        Assert.True(h.Editor.IsModified);

        h.Editor.MarkSaved();
        Pick(Combo(tb, RichEditorPageOrientation.Landscape), RichEditorPageOrientation.Landscape);
        Assert.True(h.Editor.IsModified);
    }

    // Control: the host's own setting is not the reader's change, nor is picking what is there already; a viewer changes
    // nothing it could save.
    [AvaloniaFact]
    public void AHostsPaper_OrTheSameOne_IsNot()
    {
        var (h, _) = WithToolbar();
        using (h)
        {
            h.Editor.PageSize = RichEditorPageSize.A5;
            h.Editor.PageMargin = new PageMargins(10);
            h.Editor.EditDocumentPageSetup(() => h.Editor.PageSize = RichEditorPageSize.A5);
            Assert.False(h.Editor.IsModified);
        }
        var (h2, _) = WithToolbar(readOnly: true);
        using (h2)
        {
            h2.Editor.EditDocumentPageSetup(() => h2.Editor.PageSize = RichEditorPageSize.A5);
            Assert.False(h2.Editor.IsModified);
        }
    }
}
