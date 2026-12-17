using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Block-caret navigation around tables. The block caret is now reached HORIZONTALLY (←/→) or by
// clicking the table's outer border — ↑/↓ walk into the rows instead (HWP), which
// VerticalTableNavigationTests covers. The block caret is private state, read here by reflection.
public class BlockCaretTests
{
    private static void Press(RichEditor ed, Key key, KeyModifiers mods = KeyModifiers.None)
        => ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });

    private static (RichEditor ed, TableBlock tb) EditorWithTable()
    {
        var ed = new RichEditor();
        ed.LoadHtml("<p>before</p><table><tr><td>x</td><td>y</td></tr><tr><td>z</td><td>w</td></tr></table><p>after</p>");
        var tb = ed.Document!.Blocks.OfType<TableBlock>().Single();
        return (ed, tb);
    }

    private static void PlaceCaret(RichEditor ed, Paragraph p, int offset)
    {
        ed._caretPosition = new TextPointer(p, offset);
        ed._selectionStart = new TextPointer(p, offset);
        ed._selectionEnd = new TextPointer(p, offset);
    }

    [AvaloniaFact]
    public void Down_FromLastCell_LeavesToTheParagraphAfter()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[1][1].Para, 1); // inside "w" (last row, last column)

        Press(ed, Key.Down);

        // HWP: out of the last row goes straight to the following paragraph, not onto a block caret.
        Assert.Null(ed._caretBlock);
        Assert.Equal("after", ed._caretPosition.Paragraph!.Text());
    }

    [AvaloniaFact]
    public void Down_FromAfterTableCaret_MovesToNextParagraph()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[1][1].Para, 1);

        Press(ed, Key.Right); // -> after-table block caret (the horizontal route)
        Press(ed, Key.Down);  // -> paragraph after the table

        Assert.Null(ed._caretBlock);
        var caret = ed._caretPosition;
        Assert.Equal("after", caret.Paragraph!.Text());
        Assert.Equal(0, caret.Offset);
    }

    [AvaloniaFact]
    public void Down_FromMergedCellReachingLastRow_LeavesToTheParagraphAfter()
    {
        var (ed, tb) = EditorWithTable();
        tb.MergeCells(0, 1, 1, 1); // vertical merge in the last column: anchor (0,1) spans both rows
        PlaceCaret(ed, tb.Cells[0][1].Para, 0);

        Press(ed, Key.Down);

        // The merged cell already reaches the last row, so ↓ exits the table.
        Assert.Null(ed._caretBlock);
        Assert.Equal("after", ed._caretPosition.Paragraph!.Text());
    }

    [AvaloniaFact]
    public void Right_FromLastCellEnd_EntersAfterTableCaret()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[1][1].Para, 1); // end of "w" (last logical cell)

        Press(ed, Key.Right);

        Assert.Same(tb, ed._caretBlock);
        Assert.True(ed._caretBlockAfter);

        Press(ed, Key.Right); // and out to the following paragraph
        Assert.Null(ed._caretBlock);
        var caret = ed._caretPosition;
        Assert.Equal("after", caret.Paragraph!.Text());
    }

    [AvaloniaFact]
    public void Left_FromFirstCellStart_EntersBeforeTableCaret()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[0][0].Para, 0); // start of "x" (first logical cell)

        Press(ed, Key.Left);

        Assert.Same(tb, ed._caretBlock);
        Assert.False(ed._caretBlockAfter);

        Press(ed, Key.Left); // and out to the preceding paragraph's end
        Assert.Null(ed._caretBlock);
        var caret = ed._caretPosition;
        Assert.Equal("before", caret.Paragraph!.Text());
    }

    [AvaloniaFact]
    public void Right_FromNonLastCellEnd_MovesToNextCell()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[0][0].Para, 1); // end of "x" — not the last cell

        Press(ed, Key.Right);

        Assert.Null(ed._caretBlock); // no block caret: plain move into the next cell
        var caret = ed._caretPosition;
        Assert.Same(tb.Cells[0][1].Para, caret.Paragraph);
    }

    [AvaloniaFact]
    public void Down_FromBeforeTableCaret_EntersTheFirstRow()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[0][0].Para, 0);
        Press(ed, Key.Left); // -> before-table caret (the horizontal route)

        Press(ed, Key.Down);

        // Consistent with ↓ arriving from the paragraph above: it enters, it doesn't skip past.
        Assert.Null(ed._caretBlock);
        var caret = ed._caretPosition;
        Assert.Contains(caret.Paragraph, tb.Cells[0].Select(c => c.Para));
    }

    [AvaloniaFact]
    public void Up_FromAfterTableCaret_EntersTheLastRow()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[1][1].Para, 1);
        Press(ed, Key.Right); // -> after-table caret (the horizontal route)

        Press(ed, Key.Up);

        Assert.Null(ed._caretBlock);
        var caret = ed._caretPosition;
        Assert.Contains(caret.Paragraph, tb.Cells[tb.Rows - 1].Select(c => c.Para));
    }

    [AvaloniaFact]
    public void Right_FromBeforeTableCaret_EntersFirstCell()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[0][0].Para, 0);
        Press(ed, Key.Left);  // -> before-table caret (the horizontal route)

        Press(ed, Key.Right); // horizontal: walk into the cells

        Assert.Null(ed._caretBlock);
        var caret = ed._caretPosition;
        Assert.Same(tb.Cells[0][0].Para, caret.Paragraph);
        Assert.Equal(0, caret.Offset);
    }

    [AvaloniaFact]
    public void Up_FromFirstCell_LeavesToTheParagraphBefore()
    {
        var (ed, tb) = EditorWithTable();
        PlaceCaret(ed, tb.Cells[0][0].Para, 0);

        Press(ed, Key.Up);

        // HWP: out of the first row goes straight to the preceding paragraph.
        Assert.Null(ed._caretBlock);
        Assert.Equal("before", ed._caretPosition.Paragraph!.Text());
    }
}
