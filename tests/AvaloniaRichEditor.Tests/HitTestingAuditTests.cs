using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of RichEditor.HitTesting.cs (2026-09-23).
public class HitTestingAuditTests
{
    private static bool Inside(object? e, TableBlock tb)
    {
        for (var cur = e; cur != null; cur = (cur as TextElement)?.Parent)
            if (ReferenceEquals(cur, tb)) return true;
        return false;
    }

    // ↓ into a table checked that the point it resolved lay in that table (IsCellOf). IsCellOf walked cell
    // blocks and nested tables but not an INLINE table in a cell's paragraph, so when the caret's column met
    // one, the table was judged "not entered" and ↓ fell back to the block caret beside it.
    [AvaloniaFact]
    public void Down_IntoARowWhoseCellHoldsAnInlineTable_EntersTheTable()
    {
        var inner = new TableBlock(2, 2);
        inner.ColumnWidths[0] = inner.ColumnWidths[1] = 120;
        var outer = new TableBlock(1, 1) { MarginTop = 0 };
        outer.ColumnWidths[0] = 300;
        outer.Cells[0][0].Para.Inlines.Clear();
        outer.Cells[0][0].Para.Inlines.Add(new InlineTable { Table = inner });
        var above = new Paragraph { Inlines = { new Run { Text = "above it" } } };
        var doc = new FlowDocument();
        doc.Blocks.Add(above);
        doc.Blocks.Add(outer);
        var host = InteractionHost.Create(new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous });
        host.Render();
        host.Click(new Point(5, 8));
        host.Key(Key.End); // the caret x ↓ carries: well inside the inline table's columns
        host.Render();
        // The block caret before the table — the path that asked IsCellOf (TryEnterTableRow). It keeps the
        // text caret's last x.
        host.Editor._caretBlock = outer;
        Assert.Same(outer, host.CaretBlock); // precondition

        host.Key(Key.Down);

        Assert.Null(host.CaretBlock);
        Assert.True(Inside(host.Caret.Paragraph, outer), "↓ did not enter the table");
        Assert.True(Inside(host.Caret.Paragraph, inner), "the landing point missed the inline table — the case is not exercised");
    }

    // On its near row, from the text beside the table and from its margins too.
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(30)]
    public void DownAndUp_IntoACellWithInlineTables_EnterTheirNearRows(double margin)
    {
        static Paragraph P(string text) => new() { Inlines = { new Run { Text = text } } };
        static Paragraph Small(string name)
        {
            var t = new TableBlock(3, 1);
            t.ColumnWidths[0] = 120;
            for (int r = 0; r < 3; r++) t.Cells[r][0].Para.Inlines.Add(new Run { Text = $"{name} {r}" });
            return new Paragraph { Inlines = { new InlineTable { Table = t } } };
        }
        var outer = new TableBlock(1, 1) { MarginTop = margin, MarginBottom = margin };
        outer.ColumnWidths[0] = 300;
        var blocks = outer.Cells[0][0].Blocks;
        blocks.Clear();
        blocks.Add(Small("over"));
        for (int i = 0; i < 20; i++) blocks.Add(P("line"));
        blocks.Add(Small("under"));
        var (above, below) = (P("above it"), P("below it"));
        var doc = new FlowDocument();
        foreach (var b in new Block[] { above, outer, below }) doc.Blocks.Add(b);
        using var host = InteractionHost.Create(new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous }, height: 1200);
        string Go(Paragraph from, Key key)
        {
            host.Editor.PlaceCaretAt(from, 6);
            host.Render();
            host.Key(key);
            return host.Caret.Paragraph!.Text();
        }
        Assert.Equal(("over 0", "under 2"), (Go(above, Key.Down), Go(below, Key.Up)));
    }
}
