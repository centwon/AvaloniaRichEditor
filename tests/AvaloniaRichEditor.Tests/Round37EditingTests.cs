using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Round 37 (2026-12-23), the editing defects: moving, selecting, typing and formatting. Each failed before
/// its fix; the ones marked "Control" hold the behaviour around it.</summary>
public class Round37EditingTests
{
    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    private static string Text(RichEditor ed) => string.Join("|", ed.Document!.Blocks.Select(b => b is Paragraph p ? Text(p) : b.GetType().Name));
    private static Paragraph P(string text, double size = 10) => new() { Inlines = { new Run { Text = text, FontSize = size } } };

    private static FlowDocument Doc(params Block[] blocks)
    {
        var doc = new FlowDocument();
        foreach (var b in blocks) doc.Blocks.Add(b);
        return doc;
    }

    private static TableBlock Table(int rows, int cols)
    {
        var t = new TableBlock(rows, cols);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++) ((Run)t.Cells[r][c].Para.Inlines[0]).Text = $"c{r}{c}";
        return t;
    }

    private static InteractionHost Host(FlowDocument doc, double height = 700)
    {
        var h = InteractionHost.Create(new RichEditor { Document = doc, PageSize = RichEditorPageSize.Continuous }, 800, height);
        h.Render();
        return h;
    }

    private static void At(InteractionHost h, Paragraph p, int offset) { h.Editor.PlaceCaretAt(p, offset); h.Render(); }
    private static void Press(InteractionHost h, Key key, RawInputModifiers m = RawInputModifiers.None) { h.Key(key, m); h.Render(); }
    private static void Select(InteractionHost h, Paragraph a, int ao, Paragraph b, int bo)
    {
        h.Editor._selectionStart = new TextPointer(a, ao);
        h.Editor._selectionEnd = new TextPointer(b, bo);
        h.Editor._caretPosition = new TextPointer(b, bo);
        h.Render();
    }

    // ---- ↑ / ↓ always leave the line ------------------------------------------------------------------------

    public static TheoryData<string> TallPlaces => new() { "margin", "large text", "inline picture", "large text in a cell" };

    // ↑ aimed a fixed 20 px above the caret, ↓ in a cell a few px below it: under a wide space before the paragraph, or in a
    // line taller than that, the aim was still in the caret's own paragraph and the key did nothing, however often pressed.
    [AvaloniaTheory]
    [MemberData(nameof(TallPlaces))]
    public void UpAndDown_LeaveATallLine(string place)
    {
        Paragraph above = P("up"), below = P("low");
        var tall = place switch
        {
            "large text" or "large text in a cell" => new Paragraph { LineSpacing = 3, Inlines = { new Run { Text = "tl", FontSize = 30 } } },
            "inline picture" => new Paragraph { Inlines = { new Run { Text = "a" }, new InlineImage { Width = 60, Height = 60 }, new Run { Text = "b" } } },
            _ => new Paragraph { MarginTop = 60, Inlines = { new Run { Text = "tall" } } },
        };
        FlowDocument doc;
        if (place == "large text in a cell")
        {
            var t = new TableBlock(1, 1);
            t.Cells[0][0].Blocks.Clear();
            t.Cells[0][0].Blocks.Add(above);
            t.Cells[0][0].Blocks.Add(tall);
            t.Cells[0][0].Blocks.Add(below);
            doc = Doc(P("first"), t, P("last"));
        }
        else doc = Doc(above, tall, below);
        using var h = Host(doc);

        At(h, tall, 1);
        Press(h, Key.Up);
        Assert.Same(above, h.Caret.Paragraph);

        At(h, above, 1);
        Press(h, Key.Down);
        Assert.Same(tall, h.Caret.Paragraph);

        At(h, tall, 1);
        Press(h, Key.Down);
        Assert.Same(below, h.Caret.Paragraph);
    }

    // Control: with ordinary lines the caret keeps its column, and at the document's ends it stays.
    [AvaloniaFact]
    public void UpAndDown_KeepTheColumn()
    {
        Paragraph a = P("aaaaaaaaaa"), b = P("aaaaaaaaaa"), c = P("aaaaaaaaaa");
        using var h = Host(Doc(a, b, c));
        At(h, b, 5);
        Press(h, Key.Up);
        Assert.Equal((a, 5), (h.Caret.Paragraph, h.Caret.Offset));
        Press(h, Key.Up);
        Assert.Equal((a, 5), (h.Caret.Paragraph, h.Caret.Offset));
        Press(h, Key.Down); Press(h, Key.Down);
        Assert.Equal((c, 5), (h.Caret.Paragraph, h.Caret.Offset));
        Press(h, Key.Down);
        Assert.Equal((c, 5), (h.Caret.Paragraph, h.Caret.Offset));
    }

    // Extending a selection stopped at a table's last row and at a picture: the aim just past either is nearest to it still.
    [AvaloniaTheory]
    [InlineData("table")]
    [InlineData("picture")]
    public void ShiftUpAndDown_GoPastATableOrPicture(string what)
    {
        Paragraph above = P("above"), below = P("below");
        Block mid = what == "table" ? Table(2, 2) : new ImageBlock { Width = 200, Height = 150, MarginTop = 30, MarginBottom = 30 };
        if (mid is TableBlock) { mid.MarginTop = 30; mid.MarginBottom = 30; }
        using var h = Host(Doc(above, mid, below));

        At(h, above, 1);
        for (int i = 0; i < 3; i++) Press(h, Key.Down, RawInputModifiers.Shift);
        Assert.Same(below, h.Editor._selectionEnd.Paragraph);
        Assert.Same(above, h.Editor._selectionStart.Paragraph);

        At(h, below, 1);
        for (int i = 0; i < 3; i++) Press(h, Key.Up, RawInputModifiers.Shift);
        Assert.Same(above, h.Editor._selectionEnd.Paragraph);
    }

    // ---- an editor with nothing in it yet -------------------------------------------------------------------

    // The README's first example puts the control in a window and sets no document: the caret blinked, every letter was
    // dropped, and the document-less editor called itself modified.
    [AvaloniaFact]
    public void AnEditorWithNoDocument_TakesTyping()
    {
        using var h = InteractionHost.Create(new RichEditor());
        h.Click(new Point(20, 20));
        Assert.False(h.Editor.IsModified);
        h.Type("h"); h.Type("i");
        Assert.NotNull(h.Editor.Document);
        Assert.Equal("hi", Text(h.Editor));
        Assert.True(h.Editor.IsModified);
        h.Editor.Undo();
        Assert.Equal("", Text(h.Editor));
    }

    // Focused with Tab, or given a document while focused, the editor had no caret until a click: the text went nowhere and
    // left an empty undo step.
    [AvaloniaFact]
    public void AFocusedEditorWithNoCaret_TakesTypingAtTheStart()
    {
        using var h = InteractionHost.Create(new RichEditor { Document = Doc(P("text")) });
        h.Type("a");
        Assert.Equal("atext", Text(h.Editor));

        using var h2 = InteractionHost.Create(new RichEditor { Document = Doc(P("text")) });
        h2.Key(Key.Enter);
        Assert.Equal("|text", Text(h2.Editor));
    }

    // Control: a viewer makes no document of its own.
    [AvaloniaFact]
    public void AReadOnlyEditorWithNoDocument_StaysWithout()
    {
        using var h = InteractionHost.Create(new RichEditor { IsReadOnly = true });
        h.Type("a");
        Assert.Null(h.Editor.Document);
        Assert.False(h.Editor.IsModified);
    }

    // ---- replacing keeps the look of what it replaces -------------------------------------------------------

    private static FlowDocument Mixed() => Doc(new Paragraph
    {
        Inlines =
        {
            new Run { Text = "plain " }, new Run { Text = "foo", FontWeight = FontWeight.Bold }, new Run { Text = " and " },
            new Run { Text = "see foo here", NavigateUri = "https://example.com" }, new Run { Text = "." },
        },
    });

    // The match was deleted and the new text typed where it had been, so it took the format of the text BEFORE it: a bold
    // word came back plain, and a word in a link left the link.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Replacing_KeepsTheFormatAndTheLink(bool all)
    {
        using var h = Host(Mixed());
        var ed = h.Editor;
        if (all) Assert.Equal(2, ed.ReplaceAll("foo", "quux", true));
        else { ed.FindNext("foo", true); ed.ReplaceNext("foo", "quux", true); ed.ReplaceNext("foo", "quux", true); }

        var runs = ((Paragraph)ed.Document!.Blocks[0]).Inlines.OfType<Run>().ToList();
        Assert.Equal(new[] { "plain ", "quux", " and ", "see quux here", "." }, runs.Select(r => r.Text));
        Assert.Equal(FontWeight.Bold, runs[1].FontWeight);
        Assert.Equal(FontWeight.Normal, runs[0].FontWeight);
        Assert.Equal("https://example.com", runs[3].NavigateUri);
    }

    // A match across a change of format takes the format it starts in, as in Word; one replaced with nothing just goes.
    [AvaloniaFact]
    public void ReplacingAcrossFormats_TakesTheFirst()
    {
        var doc = Doc(new Paragraph { Inlines = { new Run { Text = "a" }, new Run { Text = "fo", FontWeight = FontWeight.Bold }, new Run { Text = "ob" } } });
        using var h = Host(doc);
        h.Editor.ReplaceAll("foo", "XY", true);
        var runs = ((Paragraph)h.Editor.Document!.Blocks[0]).Inlines.OfType<Run>().ToList();
        Assert.Equal(new[] { ("a", false), ("XY", true), ("b", false) }, runs.Select(r => (r.Text!, r.FontWeight == FontWeight.Bold)));
        h.Editor.ReplaceAll("XY", "", true);
        Assert.Equal("ab", Text(h.Editor));
    }

    // ---- inserting at a table's block caret -----------------------------------------------------------------

    public static TheoryData<string, bool> BlockCaretInserts => new()
    {
        { "text", true }, { "divider", true }, { "table", true }, { "paste", true },
        { "text", false }, { "divider", false }, { "table", false }, { "paste", false },
    };

    // The caret drawn beside a table stands for the paragraph next to it. Typing went there; everything else went where the
    // text caret had been before, inside the table's last cell as a rule.
    [AvaloniaTheory]
    [MemberData(nameof(BlockCaretInserts))]
    public void InsertingAtATablesBlockCaret_LandsBesideTheTable(string what, bool after)
    {
        var t = Table(2, 2);
        using var h = Host(Doc(P("first"), t, P("last")));
        var ed = h.Editor;
        At(h, t.Cells[1][1].Para, 3);
        ed._caretBlock = t;
        ed._caretBlockAfter = after;
        switch (what)
        {
            case "text": ed.InsertText("X"); break;
            case "divider": ed.InsertDivider(); break;
            case "table": ed.InsertTable(1, 1); break;
            case "paste": SetClipboard(h, "X"); h.Key(Key.V, RawInputModifiers.Control); h.Pump(); break;
        }
        Assert.Equal(new[] { "c00", "c01", "c10", "c11" }, t.Cells.SelectMany(r => r).Select(c => string.Join("/", c.Blocks.Select(b => b is Paragraph p ? Text(p) : b.GetType().Name))));
        string all = Text(ed);
        int table = ed.Document!.Blocks.IndexOf(t);
        if (what is "text" or "paste") Assert.Equal(after ? "first|TableBlock|Xlast" : "firstX|TableBlock|last", all);
        else Assert.True(after ? ed.Document.Blocks.Count - table > 2 : table >= 2, all);
        Assert.Null(h.CaretBlock);
    }

    private static void SetClipboard(InteractionHost h, string text)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText(text));
        h.Window.Clipboard!.SetDataAsync(data).GetAwaiter().GetResult();
    }

    // ---- keys -----------------------------------------------------------------------------------------------

    // Esc, the universal way out of a drag, did nothing: the text or table still moved when the button came up.
    [AvaloniaTheory]
    [InlineData("text")]
    [InlineData("table")]
    public void Escape_CancelsADrag(string what)
    {
        var t = Table(1, 1);
        Paragraph a = P("move me"), b = P("target line");
        using var h = Host(Doc(a, t, b, P("end")));
        string before = DocumentSerializer.Serialize(h.Editor.Document!);
        Point from, to = new(60, h.Editor.Bounds.Height * 0 + PointOf(h, b).Y);
        if (what == "text") { Select(h, a, 0, a, 4); from = PointOf(h, a).WithX(26); }
        else { from = new Point(10, PointOf(h, t.Cells[0][0].Para).Y); }
        h.Press(from);
        for (int i = 1; i <= 5; i++) h.Move(new Point(from.X + (to.X - from.X) * i / 5, from.Y + (to.Y - from.Y) * i / 5), RawInputModifiers.LeftMouseButton);
        Assert.True(h.Editor._gesture.DragActive, "the drag never started");
        h.Key(Key.Escape);
        Assert.False(h.Editor._gesture.DragActive);
        h.Release(to);
        Assert.Equal(before, DocumentSerializer.Serialize(h.Editor.Document!));
        Assert.False(h.Editor.CanUndo);
    }

    // The first point on the text of `p`.
    private static Point PointOf(InteractionHost h, Paragraph p)
    {
        for (double y = 2; y < 600; y += 2)
            if (ReferenceEquals(h.Editor.GetPositionFromPoint(new Point(16, y)).Paragraph, p)
                && ReferenceEquals(h.Editor.GetPositionFromPoint(new Point(16, y + 6)).Paragraph, p)) return new Point(16, y + 6);
        throw new InvalidOperationException("not on screen");
    }

    // End trimmed the spaces at the end of every line, not only the one a wrap leaves hanging: "hello " + End + "world" made
    // "helloworld".
    [AvaloniaTheory]
    [InlineData("hello ", 6)]
    [InlineData("hello  \nnext", 7)]
    [InlineData("hello\nnext", 5)]
    public void End_GoesPastTheSpacesTheLineEndsWith(string text, int end)
    {
        var p = P(text);
        using var h = Host(Doc(p));
        At(h, p, 1);
        Press(h, Key.End);
        Assert.Equal(end, h.Caret.Offset);
    }

    // Control: the space a wrap leaves at the end of a line stays out, or the caret would show on the next one.
    [AvaloniaFact]
    public void End_OnAWrappedLine_StaysOnIt()
    {
        var p = P(string.Join(" ", Enumerable.Repeat("word", 80)));
        using var h = Host(Doc(p));
        At(h, p, 1);
        Press(h, Key.End);
        Assert.InRange(h.Caret.Offset, 20, 300);
        Assert.Equal(' ', Text(p)[h.Caret.Offset]);
    }

    // With text selected an arrow goes to that end of the selection, as everywhere else. It moved on from the caret, one
    // character past the end or into the middle.
    [AvaloniaTheory]
    [InlineData(Key.Right, 6, 12, 12)]
    [InlineData(Key.Right, 12, 6, 12)]
    [InlineData(Key.Left, 6, 12, 6)]
    [InlineData(Key.Left, 12, 6, 6)]
    public void AnArrow_GoesToTheEndOfTheSelection(Key key, int from, int to, int expected)
    {
        var p = P("abcdefghijklmnopqrstuvwxyz");
        using var h = Host(Doc(p));
        Select(h, p, from, p, to);
        Press(h, key);
        Assert.Equal(expected, h.Caret.Offset);
        Assert.Equal("", h.SelectedText);
    }

    // ---- formatting -----------------------------------------------------------------------------------------

    // A blank line between two selected paragraphs kept its old size: the gap stayed, and typing there went on in it.
    [AvaloniaFact]
    public void AFormatOnSeveralParagraphs_TakesTheBlankLinesToo()
    {
        Paragraph a = P("one"), blank = P(""), b = P("two");
        using var h = Host(Doc(a, blank, b));
        Select(h, a, 0, b, 3);
        h.Editor.SetFontSize(24);
        Assert.All(new[] { a, blank, b }, p => Assert.Equal(24, ((Run)Assert.Single(p.Inlines)).FontSize));

        // Only blank lines: a change all the same.
        var c = P(""); var d = P("");
        using var h2 = Host(Doc(c, d));
        Select(h2, c, 0, d, 0);
        h2.Editor.SetFontSize(24);
        Assert.Equal(24, ((Run)c.Inlines[0]).FontSize);
        Assert.True(h2.Editor.CanUndo);
    }

    // "Larger" set every size in the selection to the step above the caret's, so 20 pt text shrank to 10.5; and 120 pt text,
    // past the ladder's end, shrank to 96.
    [AvaloniaFact]
    public void LargerAndSmaller_StepEachSizeFromItsOwn()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "big", FontSize = 20 }, new Run { Text = "small", FontSize = 10 }, new Run { Text = "huge", FontSize = 120 }, new Run { Text = "tiny", FontSize = 6 } } };
        using var h = Host(Doc(p));
        Select(h, p, 0, p, 16);
        double[] Sizes() => p.Inlines.OfType<Run>().Select(r => r.FontSize).ToArray();
        h.Editor.IncreaseFontSize();
        Assert.Equal(new double[] { 24, 10.5, 120, 8 }, Sizes());
        h.Editor.DecreaseFontSize();
        Assert.Equal(new double[] { 20, 10, 96, 8 }, Sizes());
        p.Inlines.OfType<Run>().Last().FontSize = 6;
        h.Editor.DecreaseFontSize();
        Assert.Equal(new double[] { 18, 9, 72, 6 }, Sizes());
    }

    // The cell background goes on every selected cell; the vertical alignment beside it in the menu went on one.
    [AvaloniaFact]
    public void TheMenusVerticalAlignment_GoesOnEverySelectedCell()
    {
        var t = Table(3, 2);
        using var h = Host(Doc(P("first"), t, P("last")));
        Select(h, t.Cells[0][0].Para, 0, t.Cells[1][1].Para, 1);
        var items = new List<Control>();
        h.Editor.BuildTableMenu(items, t, t.Cells[0][0].Para, true);
        var sub = items.OfType<MenuItem>().First(m => m.Header?.ToString() == RichEditorLocalization.GetString("CellVerticalAlign"));
        var center = sub.ItemsSource!.OfType<MenuItem>().First(m => m.Header?.ToString() == RichEditorLocalization.GetString("VAlignCenter"));
        center.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(new[] { true, true, true, true, false, false }, t.Cells.SelectMany(r => r).Select(c => c.VerticalAlignment == CellVerticalAlignment.Center));
        h.Editor.Undo();
        Assert.False(h.Editor.CanUndo);
    }

    // Shift+Enter dropped a format just picked, as Enter once did.
    [AvaloniaFact]
    public void ShiftEnter_KeepsAFormatPickedButNotTypedYet()
    {
        var p = P("text ");
        using var h = Host(Doc(p));
        At(h, p, 5);
        h.Editor.ToggleBold();
        h.Key(Key.Enter, RawInputModifiers.Shift);
        h.Type("x");
        var last = ((Paragraph)h.Editor.Document!.Blocks[0]).Inlines.OfType<Run>().Last();
        Assert.EndsWith("x", last.Text);
        Assert.Equal(FontWeight.Bold, last.FontWeight);
    }
}
