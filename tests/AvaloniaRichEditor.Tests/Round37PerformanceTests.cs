using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23): work done again for nothing, told by counting paragraphs shaped and layouts kept rather
/// than by the clock. What is drawn is compared pixel by pixel in Tests.Render (Round37DrawingRenderTests).</summary>
public class Round37PerformanceTests
{
    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text, FontSize = 10 } } };

    private static FlowDocument Many(int n)
    {
        var doc = new FlowDocument();
        for (int i = 0; i < n; i++) doc.Blocks.Add(P($"paragraph {i}, with enough text in it to take more than the one line at this width, as most do"));
        var t = new TableBlock(20, 3);
        for (int r = 0; r < 20; r++) for (int c = 0; c < 3; c++) ((Run)t.Cells[r][c].Para.Inlines[0]).Text = $"cell {r} {c} with some text that wraps in it";
        doc.Blocks.Insert(n / 2, t);
        var host = P("before "); host.Inlines.Add(new InlineTable { Table = new TableBlock(2, 2) }); host.Inlines.Add(new Run { Text = " after", FontSize = 10 });
        doc.Blocks.Insert(n / 3, host);
        return doc;
    }

    private static void Lay(RichEditor ed) { ed.InvalidateMeasure(); ed.Measure(new Size(400, double.PositiveInfinity)); ed.Arrange(new Rect(ed.DesiredSize)); }

    // Undo puts a copy of the document in, and every paragraph of it was shaped again: 1.1 s for one letter in 8,000.
    [AvaloniaTheory]
    [InlineData(RichEditorViewMode.Continuous)]
    [InlineData(RichEditorViewMode.Page)]
    public void UndoingALetter_ShapesAFewParagraphs_AndMeasuresTheSame(RichEditorViewMode mode)
    {
        var ed = new RichEditor { Document = Many(1000), ViewMode = mode, PageSize = RichEditorPageSize.A4 };
        Lay(ed);
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[500], 3);
        ed.InsertText("typed words that make this paragraph a line longer than it was before they were typed into it");
        Lay(ed);
        // The last goes back and forth with no measure between: the heights are carried through all three.
        foreach (var step in new Action[] { ed.Undo, ed.Redo, () => { ed.Undo(); ed.Redo(); ed.Undo(); } })
        {
            int before = ed.LayoutsBuilt;
            step();
            Lay(ed);
            int built = ed.LayoutsBuilt - before;
            var fresh = new RichEditor { Document = (FlowDocument)ed.Document!.Clone(), ViewMode = mode, PageSize = RichEditorPageSize.A4 };
            Lay(fresh);
            Assert.Equal(fresh.DesiredSize.Height, ed.DesiredSize.Height, 6);
            // Not in the continuous view: counting pages there measures at the paper's width, in place of the view's.
            if (mode == RichEditorViewMode.Page) Assert.Equal(fresh.GetPrintPageCount(), ed.GetPrintPageCount());
            Assert.True(built < 100, $"{built} paragraphs shaped");
        }
    }

    // A log or a chat adds a line and says so; each time the whole document was shaped again.
    [AvaloniaFact]
    public void AHostsAddition_ShapesAFewParagraphs()
    {
        var ed = new RichEditor { Document = Many(1000) };
        Lay(ed);
        int before = ed.LayoutsBuilt;
        ed.Document!.Blocks.Add(P("one more"));
        ((Run)((Paragraph)ed.Document.Blocks[3]).Inlines[0]).Text = "short";
        ((Run)((Paragraph)ed.Document.Blocks[4]).Inlines[0]).FontSize = 40;
        ed.NotifyDocumentChanged();
        Lay(ed);
        int built = ed.LayoutsBuilt - before;
        var fresh = new RichEditor { Document = (FlowDocument)ed.Document.Clone() };
        Lay(fresh);
        Assert.Equal(fresh.DesiredSize.Height, ed.DesiredSize.Height, 6);
        Assert.True(built < 100, $"{built} paragraphs shaped");
    }

    // Control: a brush recoloured in place shows in no signature, so what is drawn is still built again.
    [AvaloniaFact]
    public void AHostsChangeOfABrush_IsDrawn()
    {
        var ed = new RichEditor { Document = Many(10) };
        Lay(ed);
        ed.BuildTextLayout((Paragraph)ed.Document!.Blocks[0], 300);
        Assert.NotEqual(0, ed.LayoutCacheCount);
        ed.NotifyDocumentChanged();
        Assert.Equal(0, ed.LayoutCacheCount);
    }

    private static (InteractionHost, ScrollViewer) Scrolled(FlowDocument doc)
    {
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        var h = InteractionHost.Create(ed);
        var sv = new ScrollViewer();
        h.Window.Content = null;
        sv.Content = ed;
        h.Window.Content = sv;
        h.Pump();
        ed.Focus();
        h.Render();
        return (h, sv);
    }

    // Every cell of a table was drawn, and its layout kept, whenever any of it showed.
    [AvaloniaFact]
    public void ALongTable_IsDrawnWhereItShows()
    {
        var t = new TableBlock(1000, 4);
        for (int r = 0; r < 1000; r++) for (int c = 0; c < 4; c++) ((Run)t.Cells[r][c].Para.Inlines[0]).Text = $"{r}:{c}";
        var doc = new FlowDocument(); doc.Blocks.Add(P("")); doc.Blocks.Add(t); doc.Blocks.Add(P(""));
        var (h, sv) = Scrolled(doc);
        using var _ = h;
        Assert.InRange(h.Editor.LayoutCacheCount, 40, 800);
        // The caret's cell is drawn wherever it is: the view is brought to it from there.
        h.Editor.PlaceCaretAt(t.Cells[900][2].Para, 1);
        h.Key(Avalonia.Input.Key.Right);
        h.Render(); h.Pump(); h.Render();
        double bottom = h.Editor._rowBoundaries.First(b => b.rowIndex == 900).rect.Center.Y;
        Assert.InRange(h.Editor._lastCaretPoint.Y, bottom - 40, bottom);
        Assert.InRange(sv.Offset.Y, bottom - 700, bottom);
    }

    // A page or a mail wrapped in a table of one cell is this shape. A list in it is numbered as ever.
    [AvaloniaFact]
    public void ALongCell_IsDrawnWhereItShows_AndItsListKeepsItsNumbers()
    {
        var t = new TableBlock(1, 1);
        t.Cells[0][0].Blocks.Clear();
        for (int i = 0; i < 1000; i++) t.Cells[0][0].Blocks.Add(new Paragraph { ListType = ListKind.Ordered, Inlines = { new Run { Text = i % 10 == 0 ? "two\nlines" : $"item {i}", FontSize = 10 } } });
        var doc = new FlowDocument(); doc.Blocks.Add(P("")); doc.Blocks.Add(t); doc.Blocks.Add(P(""));
        var (h, sv) = Scrolled(doc);
        using var _ = h;
        Assert.InRange(h.Editor.LayoutCacheCount, 20, 500);
        sv.Offset = new Vector(0, 5000);
        h.Editor.DrawnListMarkers = new();
        h.Render();
        var markers = h.Editor.DrawnListMarkers;
        Assert.InRange(markers!.Count, 20, 400);
        foreach (var (p, num) in markers.Where(m => m.p.Text() != "two\nlines"))
        {
            int i = t.Cells[0][0].Blocks.IndexOf(p);
            Assert.Equal(i + 1 + (i + 9) / 10, num); // one more for each two-line item before it
        }
    }

    // A picture from a page is decoded when it is drawn, at the size it is drawn; all of them were kept decoded whole.
    [AvaloniaFact]
    public void AnHtmlPicture_IsNotKeptDecoded()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8z8Dwn4GBgYGJAQoAHxcCAk+Uzr4AAAAASUVORK5CYII=";
        var doc = Formatters.HtmlDocumentFormatter.ParseHtml($"<p>a<img src=\"data:image/png;base64,{png}\"></p><img width=\"200\" src=\"data:image/png;base64,{png}\"><img src=\"data:image/png;base64,AAAA\">");
        var inline = ((Paragraph)doc.Blocks[0]).Inlines.OfType<InlineImage>().Single();
        var block = doc.Blocks.OfType<ImageBlock>().Single(); // the third cannot be read and is left out
        Assert.Equal((2.0, 2.0, 200.0, 200.0), (inline.Width, inline.Height, block.Width, block.Height));
        Assert.Null(inline.CachedBitmap);
        Assert.Null(block.CachedBitmap);
    }
}
