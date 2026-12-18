using System;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// A character-format command that changes nothing — "no highlight" on text with none, Clear Formatting on plain
// text, the size the text already has — recorded an undo step all the same: the next Ctrl+Z did nothing, the redo
// history was gone, and an unchanged document reported unsaved changes. The paragraph commands already skip theirs
// (ApplyToSelectedParagraphs); these did not. Found by the command x selection-state matrix (2026-12-18).
public class NoOpFormatUndoTests
{
    private static (RichEditor ed, Paragraph p) Editor()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "plain words " }, new Run { Text = "bold", FontWeight = FontWeight.Bold } } };
        var doc = new FlowDocument();
        doc.Blocks.Add(p);
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        ed.MarkSaved();
        return (ed, p);
    }

    private static void Select(RichEditor ed, Paragraph p, int from, int to)
    {
        ed._selectionStart = new TextPointer(p, from);
        ed._selectionEnd = new TextPointer(p, to);
        ed._caretPosition = new TextPointer(p, to);
    }

    public static TheoryData<string> NoOps => new() { "highlight-none", "foreground-auto", "clear-formatting", "remove-link", "same-size", "tag-none" };

    private static void Run(RichEditor ed, string command)
    {
        switch (command)
        {
            case "highlight-none": ed.SetHighlight(null); break;
            case "foreground-auto": ed.SetForeground(null); break;
            case "clear-formatting": ed.ClearFormatting(); break;
            case "remove-link": ed.SetHyperlink(null); break;
            case "same-size": ed.SetFontSize(ed.GetCaretFormat().FontSize); break;
            case "tag-none": ed.SetRunTag(null); break;
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(NoOps))]
    public void OnASelectionItDoesNotChange_RecordsNothing(string command)
    {
        var (ed, p) = Editor();
        Select(ed, p, 2, 9);

        Run(ed, command);

        Assert.False(ed.CanUndo, "an undo step that undoes nothing");
        Assert.False(ed.IsModified);
        Assert.Equal(2, p.Inlines.Count); // and the runs were not split for it
    }

    [AvaloniaTheory]
    [MemberData(nameof(NoOps))]
    public void OnTheCaretsWord_RecordsNothing(string command)
    {
        var (ed, p) = Editor();
        Select(ed, p, 3, 3);

        Run(ed, command);

        Assert.False(ed.CanUndo, "an undo step that undoes nothing");
        Assert.False(ed.IsModified);
    }

    [AvaloniaTheory]
    [MemberData(nameof(NoOps))]
    public void OnACellBlock_RecordsNothing(string command)
    {
        var tb = new TableBlock(1, 2);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "a" });
        tb.Cells[0][1].Para.Inlines.Add(new Run { Text = "b" });
        var doc = new FlowDocument();
        doc.Blocks.Add(tb);
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        ed.MarkSaved();
        ed._selectionStart = new TextPointer(tb.Cells[0][0].Para, 0);
        ed._selectionEnd = new TextPointer(tb.Cells[0][1].Para, 0);
        ed._caretPosition = new TextPointer(tb.Cells[0][1].Para, 0);
        Assert.NotNull(ed.SelectedCellsBlock()); // the cell-block path, not the linear range

        Run(ed, command);

        Assert.False(ed.CanUndo, "an undo step that undoes nothing");
        Assert.False(ed.IsModified);
    }

    // The other side: a command that does change the text is still one step, and the part of a selection that
    // already has the format does not hide the part that has not.
    [AvaloniaFact]
    public void ACommandThatChangesPartOfTheSelection_IsStillOneUndoStep()
    {
        var (ed, p) = Editor();
        Select(ed, p, 6, 16); // "words " (plain) and "bold"

        ed.ClearFormatting();

        Assert.True(ed.CanUndo);
        Assert.All(ed.Document!.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>(), r => Assert.Equal(FontWeight.Normal, r.FontWeight));
        ed.Undo();
        Assert.False(ed.CanUndo);
        Assert.Contains(ed.Document!.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>(), r => r.FontWeight == FontWeight.Bold);
    }

    [AvaloniaFact]
    public void ClearingAHeadingsOwnLook_RecordsNothing_ButClearingAColourInItDoes()
    {
        var doc = new FlowDocument();
        var h = new Paragraph { Inlines = { new Run { Text = "Title here" } } };
        doc.Blocks.Add(h);
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        ed.PlaceCaretAt(h, 2);
        ed.SetHeading(1);
        h = ed.Document!.Blocks.OfType<Paragraph>().Single();
        while (ed.CanUndo) ed._undoManager.Clear();
        Select(ed, h, 0, 5);

        ed.ClearFormatting(); // a heading's text clears to the heading's preset, which it already has
        Assert.False(ed.CanUndo, "an undo step that undoes nothing");

        ed.SetForeground(Brushes.Red);
        ed._undoManager.Clear();
        Select(ed, ed.Document!.Blocks.OfType<Paragraph>().Single(), 0, 5);
        ed.ClearFormatting();
        Assert.True(ed.CanUndo);
    }
}

// The same for two paragraph-level commands the matrix and the edit fuzz kept hitting (2026-12-18).
public class NoOpParagraphUndoTests
{
    [AvaloniaFact]
    public void RepickingTheHeadingATitleAlreadyHas_RecordsNothing_UnlessItsLookHadChanged()
    {
        var doc = new FlowDocument();
        var p = new Paragraph { Inlines = { new Run { Text = "Title" } } };
        doc.Blocks.Add(p);
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        ed.PlaceCaretAt(p, 2);
        ed.SetHeading(2);
        ed._undoManager.Clear();
        ed.MarkSaved();

        ed.SetHeading(2); // the toolbar's combo, the menu's radio item, Ctrl+Alt+2 — on a title that is one already

        Assert.False(ed.CanUndo, "an undo step that undoes nothing");
        Assert.False(ed.IsModified);

        // Re-applying a level is how a heading's look comes back: when a run has left the preset, it is an edit.
        var title = ed.Document!.Blocks.OfType<Paragraph>().Single();
        title.Inlines.OfType<Run>().First().FontWeight = FontWeight.Normal;
        ed.SetHeading(2);
        Assert.True(ed.CanUndo);
        Assert.Equal(FontWeight.Bold, ed.Document!.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().First().FontWeight);
    }

    [AvaloniaFact]
    public void OutdentingATableThatHasNoIndent_RecordsNothing()
    {
        var doc = new FlowDocument();
        var tb = new TableBlock(1, 1);
        doc.Blocks.Add(tb);
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        tb = ed.Document!.Blocks.OfType<TableBlock>().Single();
        ed.PlaceCaretAt(ed.Document.Blocks.OfType<Paragraph>().First(), 0);
        ed._caretBlock = tb; // the table held by its border
        ed._caretBlockAfter = false;
        ed.MarkSaved();

        ed.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Tab, KeyModifiers = Avalonia.Input.KeyModifiers.Shift });

        Assert.Equal(0, tb.Indent);
        Assert.False(ed.CanUndo, "an undo step that undoes nothing");
        Assert.False(ed.IsModified);

        // and the step is still there when the key does move it
        ed._caretBlock = tb;
        ed.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Tab });
        Assert.Equal(20, tb.Indent);
        Assert.True(ed.CanUndo);
    }
}
