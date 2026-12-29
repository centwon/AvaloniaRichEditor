using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of 2026-12-25, editing commands: what each test states was wrong when it was written.
// The rows marked "control" were right all along.
public class Audit20261225EditTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };

    private static TableBlock Table(int rows, int columns, params string[] cells)
    {
        var t = new TableBlock(rows, columns);
        for (int i = 0; i < cells.Length; i++) ((Run)t.Cells[i / columns][i % columns].Para.Inlines[0]).Text = cells[i];
        return t;
    }

    private static InteractionHost Host(params Block[] blocks)
    {
        RichEditorLocalization.Language = "en";
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in blocks) d.Blocks.Add(b);
        var h = InteractionHost.Create(new RichEditor { Document = d });
        h.Render();
        return h;
    }

    private static void CaretAt(InteractionHost h, Paragraph p, int offset) => Select(h, p, offset, p, offset);

    private static void Select(InteractionHost h, Paragraph from, int start, Paragraph to, int end)
    {
        h.Editor._selectionStart = new TextPointer(from, start);
        h.Editor._selectionEnd = h.Editor._caretPosition = new TextPointer(to, end);
        h.Render();
    }

    private static string Text(Paragraph p)
        => string.Concat(p.Inlines.Select(i => i switch { Run r => r.Text, InlineTable => "[table]", _ => "[picture]" }));

    private static string Words(InteractionHost h)
        => string.Join(" / ", h.Editor.Document!.Blocks.Select(b => b is Paragraph p ? Text(p) : b.GetType().Name));

    private static Point BorderOf(InteractionHost h, TableBlock t)
    {
        for (double y = 0; y < 300; y++)
            for (double x = 0; x < 400; x++)
                if (h.Editor.NestedTableBorderAtPoint(new Point(x, y)) == t) return new Point(x, y);
        throw new InvalidOperationException("no border");
    }

    private static void ChooseOnTheBorder(InteractionHost h, TableBlock t, string item)
    {
        h.Click(BorderOf(h, t), MouseButton.Right);
        var menu = h.Editor._openContextMenu!;
        var header = RichEditorLocalization.GetString(item);
        ((System.Collections.IEnumerable)menu.ItemsSource!).OfType<MenuItem>().First(m => m.Header as string == header)
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        h.Pump();
    }

    // The menu's Delete left the table it had removed selected, and a character format does nothing on a selected object.
    [AvaloniaFact]
    public void AfterDeletingAnInlineTableFromItsMenu_BoldWorks()
    {
        var it = new InlineTable { Table = Table(1, 2, "one", "two") };
        using var h = Host(new Paragraph { Inlines = { new Run { Text = "pre" }, it, new Run { Text = "post" } } }, P("z"));
        ChooseOnTheBorder(h, it.Table, "DeleteTable");
        Assert.DoesNotContain("[table]", Words(h));
        h.Editor.ToggleBold();
        h.Editor.InsertText("X");
        var typed = h.Editor.Document!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Run>().First(r => r.Text!.Contains('X'));
        Assert.Equal(FontWeight.Bold, typed.FontWeight);
    }

    // Unticking "treat as character" left the same thing behind. Undo puts back the document, not what was held.
    [AvaloniaFact]
    public void UntickingTreatAsCharacter_HoldsTheTableThatIsInTheDocument()
    {
        var it = new InlineTable { Table = Table(1, 2, "one", "two") };
        using var h = Host(new Paragraph { Inlines = { new Run { Text = "pre" }, it } }, P("z"));
        ChooseOnTheBorder(h, it.Table, "InlineWithText");
        Assert.Null(h.Editor._selectedInlineTable);
        Assert.Contains(h.Editor._selectedBlock!, h.Editor.Document!.Blocks);
    }

    [AvaloniaFact]
    public void UntickingTreatAsCharacter_LeavesTheCaretWhereItWas()
    {
        var it = new InlineTable { Table = Table(1, 2, "one", "two") };
        var host = new Paragraph { Inlines = { new Run { Text = "pre" }, it } };
        using var h = Host(host, P("z"));
        CaretAt(h, host, 4); // right after the table
        ChooseOnTheBorder(h, it.Table, "InlineWithText");
        Assert.Equal((host, 3), (h.Caret.Paragraph, h.Caret.Offset));
        h.Editor.InsertText("X");
        Assert.DoesNotContain("Xpre", Words(h));
    }

    // Shift+Down from the start of a line is how one takes a line; nothing of its paragraph is left, yet the paragraph
    // below took its format. (Two lines that both keep text keep the first one's: that is decided.)
    [AvaloniaTheory]
    [InlineData("heading", false)]
    [InlineData("heading", true)]
    [InlineData("list", false)]
    [InlineData("centered", false)]
    public void DeletingTheWholeLineAbove_KeepsTheFormatBelow(string kind, bool blank)
    {
        var next = P("Title");
        if (kind == "heading") next.HeadingLevel = 1;
        else if (kind == "list") next.ListType = ListKind.Bullet;
        else next.TextAlignment = TextAlignment.Center;
        var line = P(blank ? "" : "line");
        using var h = Host(P("a"), line, next, P("z"));
        CaretAt(h, line, 0);
        h.Key(Key.Down, RawInputModifiers.Shift);
        Assert.Same(next, h.Caret.Paragraph);
        h.Key(Key.Delete);
        var kept = h.Editor.Document!.Blocks.OfType<Paragraph>().Single(p => Text(p) == "Title");
        Assert.Equal((next.HeadingLevel, next.ListType, next.TextAlignment), (kept.HeadingLevel, kept.ListType, kept.TextAlignment));
        Assert.Equal(kind switch { "heading" => (1, ListKind.None, TextAlignment.Left), "list" => (0, ListKind.Bullet, TextAlignment.Left),
            _ => (0, ListKind.None, TextAlignment.Center) }, (kept.HeadingLevel, kept.ListType, kept.TextAlignment));
    }

    [AvaloniaTheory]
    [InlineData("InsertText (control)")]
    [InlineData("InsertHtml")]
    [InlineData("Ctrl+Enter")]
    [InlineData("text with no key press")]
    public void BesideATable_NothingGoesIntoItsCells(string how)
    {
        var t = Table(1, 2, "one two", "three four");
        using var h = Host(P("aa bb"), t, P("yy zz"));
        CaretAt(h, t.Cells[0][1].Para, 10);
        h.Key(Key.Right);
        Assert.Same(t, h.CaretBlock); // the caret beside the table
        switch (how)
        {
            case "InsertHtml": h.Editor.InsertHtml("<p>X</p>"); break;
            case "Ctrl+Enter": h.Key(Key.Enter, RawInputModifiers.Control); break;
            case "text with no key press": h.Type("X"); break;
            default: h.Editor.InsertText("X"); break;
        }
        var cell = t.Cells[0][1];
        Assert.Equal((1, "three four"), (cell.Blocks.Count, Text(cell.Para)));
    }

    // A table held in the line is let go of too, and what is put in goes right after it, as a letter typed with a key does.
    [AvaloniaTheory]
    [InlineData("InsertHtml")]
    [InlineData("text with no key press")]
    public void WithAnInlineTableHeld_WhatIsPutInGoesAfterIt(string how)
    {
        var it = new InlineTable { Table = Table(1, 2, "one", "two") };
        var p = new Paragraph { Inlines = { new Run { Text = "pre" }, it, new Run { Text = "post" } } };
        using var h = Host(p, P("z"));
        CaretAt(h, p, 1);
        h.Editor._selectedInlineTable = (p, it);
        if (how == "InsertHtml") h.Editor.InsertHtml("<b>X</b>"); else h.Type("X");
        Assert.Equal("pre[table]Xpost / z", Words(h));
        Assert.False(h.Editor.HasBlockSelection);
        h.Key(Key.Back);
        Assert.Equal("pre[table]post / z", Words(h));
    }

    // Dropped further along the paragraph the selection's table is in: the text went three letters too far, or stayed.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextWithAnEndInAnInlineTable_IsDroppedWhereItIsLetGo(bool startsInTheCell)
    {
        var it = new InlineTable { Table = Table(1, 2, "one", "two") };
        var above = P("alpha");
        var host = new Paragraph { Inlines = { new Run { Text = "pre" }, it, new Run { Text = "0123456789" } } };
        using var h = Host(above, host, P("z"));
        var cell = it.Table.Cells[0][1].Para;
        if (startsInTheCell) Select(h, cell, 1, host, 7); // "wo" of the cell, then "012"
        else Select(h, above, 2, cell, 1);                // "pha", "pre", then the table's first cell
        h.Editor.DropTextSelection(new TextPointer(host, startsInTheCell ? 11 : 9), copy: false); // before 7, before 5
        Assert.Contains(startsInTheCell ? "3456" : "01234", Words(h));
        Assert.DoesNotContain(startsInTheCell ? "34567" : "012345", Words(h).Replace("[table]", ""));
    }

    // Where the tables are nested as deep as they go: what a drag carries that far down was left out of what arrived, and gone
    // from where it had been.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATableThatWouldNestTooDeep_IsNotLostInADrag(bool twoParagraphs)
    {
        var outer = Table(1, 1, "x");
        var deepest = outer;
        for (int i = 1; i < TableNesting.Max; i++)
        {
            var inner = Table(1, 1, "x");
            deepest.Cells[0][0].Blocks.Add(inner);
            deepest = inner;
        }
        var a = new Paragraph { Inlines = { new Run { Text = "ab" }, new InlineTable { Table = Table(1, 1, "kept") }, new Run { Text = "cd" } } };
        var b = P("second");
        using var h = Host(a, b, outer, P("z"));
        if (twoParagraphs) Select(h, a, 1, b, 3);
        else Select(h, a, 1, a, 4);
        var before = h.Editor.ToJson();
        Assert.False(h.Editor.DropTextSelection(new TextPointer(deepest.Cells[0][0].Para, 0), copy: false));
        Assert.Equal(before, h.Editor.ToJson());
        Assert.False(h.Editor.CanUndo);
    }

    [AvaloniaFact]
    public void MergingACellThatIsMergedAlready_IsNotOffered()
    {
        var t = Table(2, 2, "a", "b", "c", "d");
        t.MergeCells(0, 0, 1, 1);
        using var h = Host(P("p"), t, P("z"));
        CaretAt(h, t.Cells[0][0].Para, 1);
        h.Key(Key.F5);
        var items = new List<Control>();
        h.Editor.BuildTableMenu(items, t, t.Cells[0][0].Para, hasSelection: true);
        Assert.False(items.OfType<MenuItem>().Single(m => m.Header as string == RichEditorLocalization.GetString("MergeCells")).IsEnabled);
    }

    [AvaloniaFact]
    public void PicturesDroppedTogether_AreOneUndoStep()
    {
        var files = Enumerable.Range(0, 3).Select(i => Path.Combine(AppContext.BaseDirectory, $"audit-drop-{i}.png")).ToArray();
        foreach (var f in files) File.WriteAllBytes(f, Png);
        try
        {
            using var h = Host(P("aa bb"), P("yy zz"));
            var before = h.Editor.ToJson();
            h.Editor.DropPictures(new Point(30, 10), files);
            Assert.NotEqual(before, h.Editor.ToJson());
            h.Editor.Undo();
            Assert.Equal(before, h.Editor.ToJson());
        }
        finally { foreach (var f in files) File.Delete(f); }
    }

    [AvaloniaTheory]
    [InlineData(false)] // control
    [InlineData(true)]
    public void PicturesAndTablesTurnedOff_AreNotCopiedByDragging(bool twoParagraphs)
    {
        var pic = new InlineImage { Width = 20, Height = 20 };
        pic.SetImageData(Png, "image/png");
        var a = new Paragraph { Inlines = { new Run { Text = "ab" }, pic, new Run { Text = "cd" } } };
        a.Inlines.Add(new InlineTable { Table = Table(1, 1, "t") });
        a.Inlines.Add(new Run { Text = "ef" });
        var b = P("second");
        var z = P("zz");
        using var h = Host(a, b, z);
        h.Editor.AllowImages = h.Editor.AllowTables = false;
        if (twoParagraphs) Select(h, a, 0, b, 3);
        else Select(h, a, 0, a, 8);
        h.Editor.DropTextSelection(new TextPointer(z, 1), copy: true);
        Assert.Equal(1, h.Editor.ToHtml().Split("<img").Length - 1);
        Assert.Equal(1, h.Editor.ToHtml().Split("<table").Length - 1);
    }
}
