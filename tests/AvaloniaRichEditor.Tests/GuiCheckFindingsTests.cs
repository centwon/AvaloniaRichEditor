using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Found in the live GUI check of the command-matrix audit's fixes (2026-12-19).
//   * A column, row or picture resize left the toolbar's Undo button greyed out: the drag pushed its undo step but
//     never raised StatusChanged, so the toolbar only caught up on the next caret move. Ctrl+Z worked all along.
//   * RTF put on the clipboard by .NET (WinForms DataObject) ends in a NUL after the root group's closing brace. The
//     parser read it as text, and a paste gained a trailing paragraph holding one invisible U+0000 character.
public class GuiCheckFindingsTests
{
    private static (InteractionHost host, RichEditorToolbar toolbar, TableBlock table) TableUnderToolbar()
    {
        var table = new TableBlock(2, 2);
        table.ColumnWidths[0] = table.ColumnWidths[1] = 150;
        var doc = new FlowDocument();
        doc.Blocks.Add(table);
        doc.Blocks.Add(new Paragraph());
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        var (host, toolbar) = InteractionHost.CreateWithToolbar(ed);
        host.Render(); // handles are recorded while painting
        return (host, toolbar, table);
    }

    [AvaloniaFact]
    public void AColumnResize_EnablesTheToolbarsUndoButton()
    {
        var (host, toolbar, table) = TableUnderToolbar();
        using var _ = host;
        Assert.False(toolbar._undoBtn!.IsEnabled);

        var h = host.ColumnHandles.First(x => ReferenceEquals(x.tb, table) && x.colIndex == 0).rect.Center;
        host.Drag(h, h + new Point(40, 0));

        Assert.True(host.Editor.CanUndo);
        Assert.True(toolbar._undoBtn!.IsEnabled);
    }

    [AvaloniaFact]
    public void ARowResize_EnablesTheToolbarsUndoButton()
    {
        var (host, toolbar, table) = TableUnderToolbar();
        using var _ = host;

        var row = host.RowHandles.First(x => ReferenceEquals(x.tb, table) && x.rowIndex == 0).rect;
        var h = new Point(row.Left + 10, row.Center.Y); // off the column boundary its middle crosses
        host.Drag(h, h + new Point(0, 40));

        Assert.True(host.Editor.CanUndo);
        Assert.True(toolbar._undoBtn!.IsEnabled);
    }

    [Fact]
    public void RtfWithANulAfterTheRootGroup_ParsesAsTheGroupAlone()
    {
        var doc = RtfDocumentFormatter.Parse("{\\rtf1\\ansi tab1\\tab x  y\\par}\0");

        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        Assert.Equal("tab1\tx  y", string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)));
    }

    [Fact]
    public void TryParse_IgnoresAnythingAfterTheRootGroup()
    {
        Assert.True(RtfDocumentFormatter.TryParse("{\\rtf1\\ansi hello\\par}\r\n\0trailing", out var doc, out _));

        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        Assert.Equal("hello", string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text)));
    }
}
