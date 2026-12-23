using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>HTML's line break took no part of the formatting around it: a plain 10 pt run between the 30 pt lines. The caret
/// at the start of the line below read — and typed — at that size, and the text was cut into three runs.</summary>
public class LineBreakFormatTests
{
    private static List<Run> Runs(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
    {
        Paragraph p => p.Inlines.OfType<Run>(),
        TableBlock t => t.Cells.SelectMany(r => r).SelectMany(c => Runs(c.Blocks)),
        _ => Enumerable.Empty<Run>(),
    }).ToList();

    [AvaloniaTheory]
    [InlineData("<p style=\"font-size:30pt\"><b>one<br>two</b></p>")]
    [InlineData("<p style=\"font-size:30pt;font-weight:bold\">one<br>two</p>")]
    [InlineData("<p style=\"font-size:30pt\"><a href=\"https://example.com/\"><b>one<br>two</b></a></p>")]
    [InlineData("<p style=\"font-size:30pt;font-weight:bold\">one<br>two<img src=\"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==\"></p>")]
    [InlineData("<p style=\"font-size:30pt;font-weight:bold\"><br></p>")]
    [InlineData("<ul><li><b style=\"font-size:30pt\"><div>one</div><div>two</div></b></li></ul>")]
    [InlineData("<table><tr><td><b style=\"font-size:30pt\">one<br>two</b></td></tr></table>")]
    public void ALineBreak_CarriesTheFormatAroundIt(string html)
    {
        var runs = Runs(HtmlDocumentFormatter.ParseHtml(html).Blocks).ToList();
        Assert.NotEmpty(runs);
        Assert.All(runs, r => Assert.Equal((30d, FontWeight.Bold), (r.FontSize, r.FontWeight)));
        Assert.Single(runs.Select(r => r.NavigateUri).Distinct());
    }

    // Opening a file told nobody: the toolbar went on showing the size and spacing of the document before it until the caret
    // moved, and the view stayed where that one had been scrolled to.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADocumentJustOpened_IsWhatTheToolbarShows_FromItsTop(bool load)
    {
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        view.Editor.LoadHtml(string.Concat(Enumerable.Repeat("<p>x</p>", 200)));
        host.Render(); host.Pump();
        view._scroller.Offset = new Avalonia.Vector(0, 2000);
        host.Render(); host.Pump();
        Assert.True(view._scroller.Offset.Y > 1000); // precondition

        string html = "<p style=\"font-size:28pt;line-height:80%\">big</p>" + string.Concat(Enumerable.Repeat("<p>y</p>", 200));
        if (load) view.Editor.LoadHtml(html); else view.Editor.Document = HtmlDocumentFormatter.ParseHtml(html);
        host.Render(); host.Pump();

        Assert.Equal("80%", view.Toolbar._spacingBox!.Text);
        Assert.Equal("28", (view.Toolbar._sizeCombo!.SelectedItem as Avalonia.Controls.ComboBoxItem)?.Content);
        Assert.Equal(0, view._scroller.Offset.Y);
    }

    // The same for the first document of an editor that had no caret yet.
    [AvaloniaFact]
    public void TheFirstDocument_IsWhatTheToolbarShows()
    {
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        Assert.Null(view.Editor._caretPosition.Paragraph); // precondition
        view.Editor.LoadHtml("<p style=\"font-size:28pt;line-height:80%\">big</p>");
        Assert.Equal("80%", view.Toolbar._spacingBox!.Text);
    }

    // Undo swaps the document as well, and must leave the view where the reader is.
    [AvaloniaFact]
    public void Undo_DoesNotGoToTheTop()
    {
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        view.Editor.LoadHtml(string.Concat(Enumerable.Repeat("<p>x</p>", 200)));
        view.Editor.FocusDocumentEnd();
        view.Editor.InsertText("typed");
        host.Render(); host.Pump(); host.Render(); host.Pump();
        view._scroller.Offset = new Avalonia.Vector(0, 2000);
        host.Render(); host.Pump();
        view.Editor.Undo(); // read at once: the caret is brought into view later, which would hide a jump
        Assert.True(view._scroller.Offset.Y > 1000, $"{view._scroller.Offset.Y}");
    }
}
