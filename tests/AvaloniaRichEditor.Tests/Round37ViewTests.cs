using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23), the toolbar, the view and small commands. Each failed before its fix; the ones marked
/// "Control" hold what is around it.</summary>
public class Round37ViewTests
{
    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text, FontSize = 10 } } };
    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    private static FlowDocument Doc(params Block[] blocks)
    {
        var doc = new FlowDocument();
        foreach (var b in blocks) doc.Blocks.Add(b);
        return doc;
    }

    // ---- line-spacing box ---------------------------------------------------------------------------------------

    // The strip is built again when the page view, the language or the fonts change. The box that was in it lost the focus
    // then, and its handler read the new box, still at its first "100%": the paragraph went to 100%.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSpacingBox_LeftByARebuild_ChangesNothing(bool newDocument)
    {
        var p = P("text"); p.LineSpacing = 2;
        var (h, tb) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Doc(p) });
        using (h)
        {
            h.Editor.PlaceCaretAt(p, 1);
            tb.Sync();
            h.ClickControl(tb._spacingBox!);
            Assert.True(tb._spacingBox!.IsFocused);
            var q = P("other"); q.LineSpacing = 3;
            if (newDocument) h.Editor.Document = Doc(q);
            h.Editor.PageSize = RichEditorPageSize.A4;
            h.Editor.ViewMode = h.Editor.ViewMode == RichEditorViewMode.Page ? RichEditorViewMode.Continuous : RichEditorViewMode.Page;
            h.Editor.FontFamilyChoices = new[] { "Arial" };
            h.Pump();
            h.Editor.Focus();
            h.Pump();
            Assert.Equal((2.0, 3.0), (p.LineSpacing, q.LineSpacing));
            Assert.False(h.Editor.CanUndo);
        }
    }

    // A value typed for one document is not the next one's.
    [AvaloniaFact]
    public void AValueTypedForOneDocument_IsNotAppliedToTheNext()
    {
        var p = P("text"); var q = P("other"); q.LineSpacing = 3;
        var (h, tb) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Doc(p) });
        using (h)
        {
            h.Editor.PlaceCaretAt(p, 1);
            tb.Sync();
            h.ClickControl(tb._spacingBox!);
            tb._spacingBox!.Text = "250%";
            h.Editor.Document = Doc(q);
            h.Editor.PlaceCaretAt(q, 0);
            h.Editor.Focus();
            h.Pump();
            Assert.Equal(3.0, q.LineSpacing);
            Assert.Equal("300%", tb._spacingBox.Text);
        }
    }

    // ---- export -------------------------------------------------------------------------------------------------

    // The file was opened — emptied — before the document was turned into text, so a document that could not be written
    // left the file it was to replace at 0 bytes. What is changed as it opens is therefore too late to be in it.
    [AvaloniaTheory]
    [InlineData("a.json")]
    [InlineData("a.html")]
    [InlineData("a.rtf")]
    public async Task AnExport_IsReadyBeforeTheFileIsOpened(string name)
    {
        var ed = new RichEditor { Document = Doc(P("ab")) };
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[0], 2);
        var tb = new RichEditorToolbar { Target = ed };
        var ms = new MemoryStream();
        await tb.ExportToAsync(name, () => { ed.InsertText("LATER"); return Task.FromResult<Stream>(ms); });
        string written = System.Text.Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("ab", HangulLineSpacingTests.Uncut(written));
        Assert.DoesNotContain("LATER", written);
        Assert.True(ed.IsModified);
    }

    // Control: what is written is what was written.
    [AvaloniaTheory]
    [InlineData("a.json", "{")]
    [InlineData("a.flow", "PK")]
    [InlineData("a.html", "<")]
    [InlineData("a.rtf", @"{\rtf1")]
    [InlineData("a.pdf", "%PDF")]
    public async Task AnExport_WritesTheFile(string name, string start)
    {
        var ed = new RichEditor { Document = Doc(P("ab")) };
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[0], 2);
        ed.InsertText("c");
        var tb = new RichEditorToolbar { Target = ed };
        var ms = new MemoryStream();
        await tb.ExportToAsync(name, () => Task.FromResult<Stream>(ms));
        Assert.StartsWith(start, System.Text.Encoding.Latin1.GetString(ms.ToArray()));
        Assert.Equal(name == "a.pdf", ed.IsModified);
    }

    // ---- zoom ---------------------------------------------------------------------------------------------------

    // The scroller inside took the wheel first wherever there was something to scroll.
    [AvaloniaFact]
    public void CtrlWheel_OverALongDocument_Zooms()
    {
        var view = new RichEditorView();
        view.Editor.Document = Doc(Enumerable.Range(0, 200).Select(i => (Block)P("line " + i)).ToArray());
        using var h = InteractionHost.CreateWithView(view);
        h.Render();
        view.ZoomFactor = 1;
        h.Pump();
        var scroller = view.Editor.GetVisualAncestors().OfType<ScrollViewer>().First();
        var at = scroller.TranslatePoint(new Point(200, 200), h.Window)!.Value;
        h.Window.MouseWheel(at, new Vector(0, -1), RawInputModifiers.Control);
        h.Pump();
        Assert.Equal(0.9, view.ZoomFactor, 3);
        h.Window.MouseWheel(at, new Vector(0, 1), RawInputModifiers.Control);
        h.Window.MouseWheel(at, new Vector(0, 1), RawInputModifiers.Control);
        h.Window.MouseWheel(at, new Vector(1, 0), RawInputModifiers.Control); // sideways: neither in nor out
        h.Pump();
        Assert.Equal(1.1, view.ZoomFactor, 3);
        double offset = scroller.Offset.Y;
        h.Window.MouseWheel(at, new Vector(0, -1)); // Control: the plain wheel scrolls
        h.Pump();
        Assert.True(scroller.Offset.Y > offset);
        Assert.Equal(1.1, view.ZoomFactor, 3);
    }

    // ---- links --------------------------------------------------------------------------------------------------

    // The dialog opens with "https://" in it: an address pasted after that was "https://https://…", and "www.…" a link
    // that opened nothing.
    [AvaloniaTheory]
    [InlineData("https://https://example.com/a", "https://example.com/a")]
    [InlineData("https://http://example.com", "http://example.com")]
    [InlineData("https://HTTPS://example.com", "HTTPS://example.com")]
    [InlineData("https://mailto:a@example.com", "mailto:a@example.com")]
    [InlineData("www.example.com", "https://www.example.com")]
    [InlineData("https://www.example.com", "https://www.example.com")]
    [InlineData("https://localhost:8080/x", "https://localhost:8080/x")]
    [InlineData("https://web.archive.org/web/2020/https://example.com", "https://web.archive.org/web/2020/https://example.com")]
    [InlineData("docs/page.html", "docs/page.html")]
    [InlineData("https://", null)] // nothing typed
    public void TheLinkDialogsAddress_IsTheOneMeant(string typed, string? link)
    {
        var p = P("hello world");
        var ed = new RichEditor { Document = Doc(p) };
        ed.PlaceCaretAt(p, 2);
        ed.ApplyHyperlinkFromDialog(typed, null);
        Assert.Equal(link, ((Run)p.Inlines[0]).NavigateUri);
        Assert.Equal(link != null, ed.CanUndo);
    }

    // ---- caret after a picture that fills its line ---------------------------------------------------------------

    // The place after such a picture is the start of the next line. The caret was drawn there at the picture's right edge.
    [AvaloniaFact]
    public void TheCaret_AfterAPictureThatFillsItsLine_IsAtTheNextLinesStart()
    {
        var p = new Paragraph { Inlines = { new InlineImage { Width = 760, Height = 20 }, new Run { Text = "next line of text", FontSize = 10 } } };
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(p), PageSize = RichEditorPageSize.Continuous });
        h.Render();
        h.Editor.PlaceCaretAt(p, 1); h.Render();
        var after = h.Editor._lastCaretPoint;
        h.Editor.PlaceCaretAt(p, 2); h.Render();
        var one = h.Editor._lastCaretPoint;
        Assert.True(after.Y > 10, $"the text did not wrap below the picture: {after}");
        Assert.True(after.X < one.X, $"caret at {after}, one character on it is at {one}");
    }

    // Control: with room on the line, after the picture is its right edge.
    [AvaloniaFact]
    public void TheCaret_AfterAPictureAtTheLinesEnd_IsAtItsRightEdge()
    {
        var p = new Paragraph { Inlines = { new InlineImage { Width = 100, Height = 20 } } };
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(p), PageSize = RichEditorPageSize.Continuous });
        h.Render();
        h.Editor.PlaceCaretAt(p, 0); h.Render();
        double before = h.Editor._lastCaretPoint.X;
        h.Editor.PlaceCaretAt(p, 1); h.Render();
        Assert.Equal(before + 100, h.Editor._lastCaretPoint.X, 1);
    }

    // ---- small commands ------------------------------------------------------------------------------------------

    // A selection starting after an inline table counted that table's cells among what is to be bold, never made them so,
    // and so turned bold on every time.
    [AvaloniaFact]
    public void Bold_PastAnInlineTable_TurnsOffAgain()
    {
        var a = new Paragraph { Inlines = { new Run { Text = "a", FontSize = 10 }, new InlineTable { Table = new TableBlock(1, 1) }, new Run { Text = "tail", FontSize = 10 } } };
        ((Run)((InlineTable)a.Inlines[1]).Table.Cells[0][0].Para.Inlines[0]).Text = "cell";
        var b = P("next");
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(a, b) });
        h.Editor._selectionStart = new TextPointer(a, 2);
        h.Editor._selectionEnd = h.Editor._caretPosition = new TextPointer(b, 4);
        FontWeight W(Paragraph p) => ((Run)p.Inlines[^1]).FontWeight;
        h.Editor.ToggleBold();
        Assert.Equal((FontWeight.Bold, FontWeight.Bold), (W(a), W(b)));
        h.Editor.ToggleBold();
        Assert.Equal((FontWeight.Normal, FontWeight.Normal), (W(a), W(b)));
    }

    // A table held whole stayed so when a row was put in it and the caret into that row: Delete took the table.
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AfterARowOrColumnCommand_DeleteIsForTheCell(int command)
    {
        var t = new TableBlock(3, 3);
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(P(""), t, P("")) });
        h.Select(t);
        Assert.True(command switch
        {
            0 => h.Editor.InsertTableRow(t, 1),
            1 => h.Editor.InsertTableColumn(t, 1),
            2 => h.Editor.DeleteTableRow(t, 1),
            _ => h.Editor.DeleteTableColumn(t, 1),
        });
        h.Key(Key.Delete);
        Assert.Contains(t, h.Editor.Document!.Blocks);
    }

    // The mouse's back, forward and wheel buttons are the host's; each moved the caret and dropped the selection.
    [AvaloniaTheory]
    [InlineData(MouseButton.Middle)]
    [InlineData(MouseButton.XButton1)]
    [InlineData(MouseButton.XButton2)]
    public void AnotherMouseButton_LeavesTheSelection(MouseButton button)
    {
        var p = P("hello world");
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(p) });
        h.Render();
        h.Editor.SelectAll();
        h.Click(new Point(30, 8), button);
        Assert.Equal("hello world", h.SelectedText);
    }

    // A size of 0 threw in the next layout.
    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(double.NaN)]
    public void ADefaultFontSizeThatIsNone_IsTheUsualOne(double size)
    {
        var ed = new RichEditor { Document = Doc(new Paragraph { Inlines = { new Run { Text = "a" } } }), DefaultFontSize = size };
        using var h = InteractionHost.Create(ed);
        h.Render();
        Assert.Equal(10, ed.DefaultFontSize);
        ed.DefaultFontSize = 14;
        Assert.Equal(14, ed.DefaultFontSize);
    }

    // "aa" in "aaaa" is found twice by Next and replaced twice; the counter said three.
    [AvaloniaFact]
    public void TheFindCounter_CountsWhatNextFinds()
    {
        var ed = new RichEditor { Document = Doc(P("aaaa b aa")) };
        ed.SetFindHighlight("aa", true);
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[0], 0);
        var seen = new List<(int, int)>();
        for (int i = 0; i < 3; i++) { Assert.True(ed.FindNext("aa", true)); seen.Add(ed.GetFindMatchPosition()); }
        Assert.Equal(new[] { (1, 3), (2, 3), (3, 3) }, seen);
    }

    // Bold turned on, then several lines pasted: only a single line took it.
    [AvaloniaTheory]
    [InlineData("one")]
    [InlineData("one\ntwo")]
    public void AFormatJustTurnedOn_IsThePastedTextsToo(string text)
    {
        var p = P("");
        var ed = new RichEditor { Document = Doc(p) };
        ed.PlaceCaretAt(p, 0);
        ed.ToggleBold();
        ed.InsertPlainText(text);
        var runs = ed.Document!.Blocks.OfType<Paragraph>().SelectMany(q => q.Inlines.OfType<Run>()).Where(r => r.Text!.Length > 0).ToList();
        Assert.Equal(text.Split('\n').Length, runs.Count);
        Assert.All(runs, r => Assert.Equal(FontWeight.Bold, r.FontWeight));
        ed.InsertText("!"); // and once: what is typed next goes on as the text before it
        Assert.Single(ed.Document.Blocks.OfType<Paragraph>().Last().Inlines);
    }
}
