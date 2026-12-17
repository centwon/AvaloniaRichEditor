using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// A column drag keeps the table selection, and Delete still reaches the editor while the button is held. Deleting
// the selected table mid-drag left the gesture on: the next move pushed the drag's undo checkpoint (an empty step,
// the document already without the table) and kept writing widths into the table that was no longer there.
public class ResizeThenDeleteTableTests
{
    private static TableBlock Table()
    {
        var tb = new TableBlock(1, 2);
        tb.ColumnWidths.Clear();
        tb.ColumnWidths.Add(150);
        tb.ColumnWidths.Add(150);
        return tb;
    }

    private static InteractionHost Host(FlowDocument doc)
    {
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        ed.MarkSaved();
        var host = InteractionHost.Create(ed);
        host.Render();
        return host;
    }

    private static void DragDeleteRelease(InteractionHost host, TableBlock target)
    {
        host.Select(target);
        host.Render();
        var handle = host.ColumnHandles.First(h => ReferenceEquals(h.tb, target) && h.colIndex == 0);
        var grab = handle.rect.Center;
        host.Press(grab);
        host.Key(Key.Delete);
        host.Move(grab + new Point(40, 0));
        host.Release(grab + new Point(40, 0));
        host.Render();
    }

    [AvaloniaFact]
    public void DeletingTheTableMidColumnDrag_OneUndoBringsItBack()
    {
        var tb = Table();
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "before" } } });
        doc.Blocks.Add(tb);
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "after" } } });
        using var host = Host(doc);

        DragDeleteRelease(host, tb);
        Assert.DoesNotContain(host.Editor.Document!.Blocks, b => b is TableBlock);
        Assert.Equal(150, tb.ColumnWidths[0]); // the removed table is not resized

        host.Editor.Undo();
        Assert.Contains(host.Editor.Document!.Blocks, b => b is TableBlock);
    }

    [AvaloniaFact]
    public void DeletingANestedTableMidColumnDrag_OneUndoBringsItBack()
    {
        var inner = Table();
        var outer = new TableBlock(1, 1);
        outer.ColumnWidths.Clear();
        outer.ColumnWidths.Add(500);
        outer.Cells[0][0].Blocks.Add(inner);
        outer.Cells[0][0].Blocks.Add(new Paragraph { Inlines = { new Run { Text = "tail" } } });
        var doc = new FlowDocument();
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "before" } } });
        doc.Blocks.Add(outer);
        doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "after" } } });
        using var host = Host(doc);

        DragDeleteRelease(host, inner);
        Assert.DoesNotContain(outer.Cells[0][0].Blocks, b => b is TableBlock);
        Assert.Equal(150, inner.ColumnWidths[0]);

        host.Editor.Undo();
        var cell = ((TableBlock)host.Editor.Document!.Blocks.First(b => b is TableBlock)).Cells[0][0];
        Assert.Contains(cell.Blocks, b => b is TableBlock);
    }
}
