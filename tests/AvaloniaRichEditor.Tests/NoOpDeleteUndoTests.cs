using System;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>A delete key over a selection that holds nothing to delete records no undo step: a block of cells that
/// are already empty, and the selection Shift+arrow makes across a table's edge. The step it used to leave undid
/// nothing — Ctrl+Z seemed dead once, and the document counted as modified.</summary>
public class NoOpDeleteUndoTests
{
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static (InteractionHost host, RichEditor ed, Paragraph above, TableBlock tb, Paragraph below) Make()
    {
        var above = TestHelpers.Para(new Run { Text = "above" });
        var below = TestHelpers.Para(new Run { Text = "below" });
        var tb = new TableBlock(2, 2);
        var ed = new RichEditor { Document = TestHelpers.Doc(above, tb, below), PageSize = RichEditorPageSize.Continuous };
        var host = InteractionHost.Create(ed);
        host.Render();
        return (host, ed, above, tb, below);
    }

    private static void Sel(RichEditor ed, Paragraph p1, int o1, Paragraph p2, int o2)
    {
        ed._selectionStart = new TextPointer(p1, o1);
        ed._selectionEnd = new TextPointer(p2, o2);
        ed._caretPosition = new TextPointer(p2, o2);
    }

    // The key changed nothing, so it must have recorded nothing. (That it changed nothing is asserted too: a test
    // that passes because the key did something else proves nothing.)
    private static void AssertSilentNoOp(InteractionHost host, RichEditor ed, Action keys)
    {
        string before = DocumentSerializer.Serialize(ed.Document!);
        int n0 = ed._undoManager.UndoCount;
        keys(); host.Pump(); host.Render();
        Assert.Equal(before, DocumentSerializer.Serialize(ed.Document!));
        Assert.Equal(0, ed._undoManager.UndoCount - n0);
        Assert.False(ed.IsModified);
    }

    [AvaloniaTheory]
    [InlineData(Key.Delete)]
    [InlineData(Key.Back)]
    public void OverABlockOfEmptyCells_RecordsNothing(Key key)
    {
        var (host, ed, _, tb, _) = Make();
        using (host)
        {
            Sel(ed, tb.Cells[0][0].Para, 0, tb.Cells[1][1].Para, 0);
            Assert.NotNull(ed.SelectedCellsBlock());
            ed.MarkSaved();
            AssertSilentNoOp(host, ed, () => host.Key(key));
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.Delete)]
    [InlineData(Key.Back)]
    public void OverABlockOfCellsWithText_StillRecordsOneStep(Key key)
    {
        var (host, ed, _, tb, _) = Make();
        using (host)
        {
            ((Run)tb.Cells[0][1].Para.Inlines[0]).Text = "x";
            Sel(ed, tb.Cells[0][0].Para, 0, tb.Cells[1][1].Para, 0);
            string before = DocumentSerializer.Serialize(ed.Document!);
            int n0 = ed._undoManager.UndoCount;
            host.Key(key); host.Pump();
            Assert.NotEqual(before, DocumentSerializer.Serialize(ed.Document!));
            Assert.Equal(1, ed._undoManager.UndoCount - n0);
            ed.Undo();
            Assert.Equal(before, DocumentSerializer.Serialize(ed.Document!));
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.Delete)]
    [InlineData(Key.Back)]
    public void AfterShiftLeft_FromRightBehindATable_RecordsNothing(Key key)
    {
        var (host, ed, _, _, below) = Make();
        using (host)
        {
            Sel(ed, below, 0, below, 0);
            ed.MarkSaved();
            AssertSilentNoOp(host, ed, () => { host.Key(Key.Left, Shift); host.Key(key); });
        }
    }

    [AvaloniaTheory]
    [InlineData(Key.Delete)]
    [InlineData(Key.Back)]
    public void AfterShiftRight_FromRightBeforeATable_RecordsNothing(Key key)
    {
        var (host, ed, above, _, _) = Make();
        using (host)
        {
            Sel(ed, above, 5, above, 5);
            ed.MarkSaved();
            AssertSilentNoOp(host, ed, () => { host.Key(Key.Right, Shift); host.Key(key); });
        }
    }
}
