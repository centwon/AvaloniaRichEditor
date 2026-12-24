using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23): the whole source read again, file by file. Each test here failed before its fix.</summary>
public class Round37AuditTests
{
    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));
    private static string Text(RichEditor ed) => string.Join("|", ed.Document!.Blocks.OfType<Paragraph>().Select(Text));

    private static FlowDocument Doc(params string[] lines)
    {
        var doc = new FlowDocument();
        foreach (var l in lines) doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = l } } });
        return doc;
    }

    private static void Fill(TableBlock t, string prefix)
    {
        for (int r = 0; r < t.Rows; r++)
            for (int c = 0; c < t.Columns; c++) ((Run)t.Cells[r][c].Para.Inlines[0]).Text = $"{prefix}{r}{c}";
    }

    private static List<string> FirstColumn(TableBlock t) => t.Cells.Select(r => Text(r[0].Para)).ToList();

    private static MenuItem Item(IEnumerable<object?> items, string key)
    {
        MenuItem? Find(IEnumerable<object?> list)
        {
            foreach (var mi in list.OfType<MenuItem>())
            {
                if (mi.Header?.ToString() == RichEditorLocalization.GetString(key)) return mi;
                if (Find((mi.ItemsSource ?? mi.Items)!.Cast<object?>()) is { } sub) return sub;
            }
            return null;
        }
        return Find(items) ?? throw new InvalidOperationException($"no {key} in the menu");
    }

    private static void ClickItem(MenuItem mi) => mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    // ---- undo: what ends a run of typing --------------------------------------------------------------------

    // Typing coalesces into one step. A letter typed over a selection went into the step of the text it replaced, so
    // undo brought back the document as it was before that text, and redo did not have it either: it was gone.
    [AvaloniaFact]
    public void TypingOverASelection_IsAStepOfItsOwn()
    {
        var ed = new RichEditor { Document = Doc("base") };
        using var h = InteractionHost.Create(ed);
        h.Key(Key.End, RawInputModifiers.Control);
        foreach (var ch in " typed") h.Type(ch.ToString());
        h.Key(Key.A, RawInputModifiers.Control);
        h.Type("x");
        Assert.Equal("x", Text(ed));

        ed.Undo();
        Assert.Equal("base typed", Text(ed));
        ed.Undo();
        Assert.Equal("base", Text(ed));
        ed.Redo();
        ed.Redo();
        Assert.Equal("x", Text(ed));
    }

    public static TheoryData<string> WaysToANewHistory => new() { "LoadJson", "LoadHtml", "Document", "Clear", "ReadOnly" };

    // A new history starts with no run of typing going on: the first text typed in the next document was taken for
    // more of the previous one's run, got no checkpoint, and could not be undone.
    [AvaloniaTheory]
    [MemberData(nameof(WaysToANewHistory))]
    public void TheFirstTypingInANewHistory_CanBeUndone(string way)
    {
        var ed = new RichEditor { Document = Doc("one") };
        using var h = InteractionHost.Create(ed);
        h.Key(Key.End, RawInputModifiers.Control);
        h.Type("a");
        switch (way)
        {
            case "LoadJson": ed.LoadJson(DocumentSerializer.Serialize(Doc("two"))); break;
            case "LoadHtml": ed.LoadHtml("<p>two</p>"); break;
            case "Document": ed.Document = Doc("two"); break;
            case "Clear": ed.Clear(); break;
            case "ReadOnly": ed.IsReadOnly = true; ed.IsReadOnly = false; break;
        }
        h.Pump();
        string before = Text(ed);
        h.Type("b");
        Assert.NotEqual(before, Text(ed));
        Assert.True(ed.CanUndo);
        ed.Undo();
        Assert.Equal(before, Text(ed));
    }

    // ---- the table menu acts on the table it is for ---------------------------------------------------------

    // With cells of the outer table selected, a right-click on a table nested in one of them opens the OUTER table's
    // menu; the row and column were the nested table's. Deleting a row took another row of the outer table, and a
    // nested table larger than the outer one threw while the menu was being built.
    [AvaloniaTheory]
    [InlineData(2)] // row 0 of the nested table: row 0 of the outer one was deleted
    [InlineData(5)] // its row 4: past the outer table's end
    public void TheTableMenu_OverANestedTable_ActsOnTheSelectedTablesRow(int nestedRows)
    {
        var outer = new TableBlock(3, 2);
        Fill(outer, "o");
        var nested = new TableBlock(nestedRows, 2);
        Fill(nested, "n");
        outer.Cells[2][1].Blocks.Add(nested);
        var doc = Doc("before");
        doc.Blocks.Add(outer);
        var ed = new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous };
        using var h = InteractionHost.Create(ed, 800, 900);
        ed._selectionStart = new TextPointer(outer.Cells[2][0].Para, 0); // the row the nested table is in
        ed._selectionEnd = ed._caretPosition = new TextPointer(outer.Cells[2][1].Para, 1);
        h.Render();

        var target = nested.Cells[nestedRows == 2 ? 0 : 4][0].Para;
        h.Click(PointIn(ed, target), MouseButton.Right);
        var menu = ed._openContextMenu;
        Assert.NotNull(menu);
        ClickItem(Item((menu!.ItemsSource ?? menu.Items)!.Cast<object?>(), "DeleteRow"));

        Assert.Equal(new[] { "o00", "o10" }, FirstColumn(outer));
    }

    // A point the editor resolves to `p`, found the way a user would aim: by looking where it is.
    private static Point PointIn(RichEditor ed, Paragraph p)
    {
        for (double y = 2; y < 880; y += 3)
            for (double x = 2; x < 780; x += 6)
                if (ReferenceEquals(ed.GetPositionFromPoint(new Point(x, y)).Paragraph, p)
                    && ReferenceEquals(ed.GetPositionFromPoint(new Point(x + 4, y + 4)).Paragraph, p)) return new Point(x + 4, y + 4);
        throw new InvalidOperationException("the paragraph is nowhere on screen");
    }

    // ---- a viewer keeps only the keys it uses ---------------------------------------------------------------

    // A read-only editor marked every key it has no use for as handled, so a dialog's Cancel button never saw Esc and
    // the host's own F1 or Ctrl+P did nothing while the focus was in the text.
    [AvaloniaTheory]
    [InlineData(Key.Escape, RawInputModifiers.None)]
    [InlineData(Key.F1, RawInputModifiers.None)]
    [InlineData(Key.P, RawInputModifiers.Control)]
    [InlineData(Key.Enter, RawInputModifiers.None)]
    [InlineData(Key.F4, RawInputModifiers.Alt)]
    public void AReadOnlyEditor_LeavesTheHostItsKeys(Key key, RawInputModifiers modifiers)
    {
        var ed = new RichEditor { Document = Doc("text"), IsReadOnly = true };
        using var h = InteractionHost.Create(ed);
        bool reached = false;
        void OnKey(object? s, KeyEventArgs e) => reached |= e.Key == key;
        h.Window.KeyDown += OnKey;
        try { h.Key(key, modifiers); }
        finally { h.Window.KeyDown -= OnKey; }

        Assert.True(reached, $"{modifiers}+{key} never reached the window");
        Assert.Equal("text", Text(ed));
    }

    // Control: the keys that edit still do nothing there.
    [AvaloniaTheory]
    [InlineData(Key.Delete, RawInputModifiers.None)]
    [InlineData(Key.Back, RawInputModifiers.None)]
    [InlineData(Key.Enter, RawInputModifiers.None)]
    [InlineData(Key.B, RawInputModifiers.Control)]
    [InlineData(Key.X, RawInputModifiers.Control)]
    [InlineData(Key.D1, RawInputModifiers.Control | RawInputModifiers.Alt)]
    public void AReadOnlyEditor_StillEditsNothing(Key key, RawInputModifiers modifiers)
    {
        var ed = new RichEditor { Document = Doc("text") };
        using var h = InteractionHost.Create(ed);
        ed.SelectAll();
        ed.IsReadOnly = true;
        string json = DocumentSerializer.Serialize(ed.Document!);
        h.Key(key, modifiers);
        Assert.Equal(json, DocumentSerializer.Serialize(ed.Document!));
    }

    // ---- merging runs ---------------------------------------------------------------------------------------

    // Joining n neighbours one at a time copied the text so far n times: a 5,000-line <br> paragraph took 10 s and
    // 3.9 GB. Counted in bytes allocated, which does not depend on the machine.
    [AvaloniaFact]
    public void MergingManyRuns_CopiesTheirTextOnce()
    {
        var p = new Paragraph();
        for (int i = 0; i < 3000; i++) p.Inlines.Add(new Run { Text = new string((char)('a' + i % 26), 80) });
        string whole = Text(p);

        long before = GC.GetAllocatedBytesForCurrentThread();
        TextRange.CoalesceRuns(p);
        long used = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(whole, ((Run)Assert.Single(p.Inlines)).Text);
        Assert.True(used < 10_000_000, $"{used:N0} bytes for {whole.Length:N0} characters");
    }

    // Control: only neighbours of the same format join, and a picture stays between its neighbours.
    [AvaloniaFact]
    public void MergingRuns_KeepsFormatsAndPicturesApart()
    {
        var img = new InlineImage { Width = 8, Height = 8 };
        Run B(string s) => new() { Text = s, FontWeight = Avalonia.Media.FontWeight.Bold };
        Run N(string? s) => new() { Text = s! };
        var p = new Paragraph { Inlines = { N("a"), N(null), N("b"), B("c"), B("d"), N("e"), img, N("f"), N("g") } };
        TextRange.CoalesceRuns(p);
        Assert.Equal(new[] { "ab", "cd", "e", "#", "fg" }, p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    }
}
