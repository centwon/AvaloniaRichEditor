using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

/// <summary>What the WinUI control's file-by-file audit of 2026-12-25 found in editing, looked for here: keys, pointer,
/// selection, menus, tables and pictures. Most failed on the code before it; the ones marked "Control" guard what was right.</summary>
public class EditingAudit20261225Tests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control, LeftDown = RawInputModifiers.LeftMouseButton;

    private static Paragraph P(string text, double size = 10) => new() { Inlines = { new Run { Text = text, FontSize = size } } };
    private static FlowDocument Doc(params Block[] blocks) { var d = new FlowDocument(); foreach (var b in blocks) d.Blocks.Add(b); return d; }
    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    private static string Shape(InteractionHost h) => string.Join("|", h.Editor.Document!.Blocks.Select(b => b is Paragraph p ? Text(p) : b.GetType().Name));
    private static TableBlock Table(int rows, int cols)
    {
        var t = new TableBlock(rows, cols);
        for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) ((Run)t.Cells[r][c].Para.Inlines[0]).Text = $"c{r}{c}";
        return t;
    }
    private static void Fill(TableCell cell, params Block[] blocks) { cell.Blocks.Clear(); foreach (var b in blocks) cell.Blocks.Add(b); }

    private static InteractionHost Host(params Block[] blocks)
    {
        var h = InteractionHost.Create(new RichEditor { Document = Doc(blocks), PageSize = RichEditorPageSize.Continuous }, 800, 700);
        h.Render();
        return h;
    }
    private static void Select(InteractionHost h, Paragraph a, int ao, Paragraph b, int bo)
    {
        h.Editor._caretBlock = null;
        h.Editor._selectionStart = new TextPointer(a, ao);
        h.Editor._selectionEnd = new TextPointer(b, bo);
        h.Editor._caretPosition = new TextPointer(b, bo);
        h.Render();
    }
    private static void At(InteractionHost h, Paragraph p, int offset) => Select(h, p, offset, p, offset);
    private static void Press(InteractionHost h, Key key, RawInputModifiers m = RawInputModifiers.None) { h.Key(key, m); h.Render(); }
    // On the text at an offset, in document space: where the caret is drawn there. The selection is left as it was.
    private static Point PointOf(InteractionHost h, Paragraph p, int offset)
    {
        var (s, e, c) = (h.Editor._selectionStart, h.Editor._selectionEnd, h.Editor._caretPosition);
        At(h, p, offset);
        var at = h.Editor._lastCaretPoint;
        (h.Editor._selectionStart, h.Editor._selectionEnd, h.Editor._caretPosition) = (s, e, c);
        h.Render();
        return new Point(at.X + 1, at.Y + 5);
    }
    private static object? Call(object o, string name, params object?[] args)
        => o.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(o, args);
    private static double Height(InteractionHost h, TableBlock tb)
    {
        object tl = Call(h.Editor, "LayoutTable", tb, 10.0, 0.0)!;
        return (double)(tl.GetType().GetField("TotalHeight")?.GetValue(tl) ?? tl.GetType().GetProperty("TotalHeight")!.GetValue(tl))!;
    }
    private static Rect Grid(InteractionHost h, TableBlock tb)
    {
        var rows = h.RowHandles.Where(x => x.tb == tb).ToList();
        var cols = h.ColumnHandles.Where(x => x.tb == tb).ToList();
        double top = cols.Min(c => c.rect.Top), bottom = cols.Max(c => c.rect.Bottom), left = rows.Min(r => r.rect.Left), right = rows.Max(r => r.rect.Right);
        return new Rect(left, top, right - left, bottom - top);
    }

    // ---- the caret ------------------------------------------------------------------------------------------

    // The step up or down was a fixed one past the line, whatever stood there: a line of small text was stepped over.
    [AvaloniaFact]
    public void UpAndDown_StopAtALineOfSmallText()
    {
        Paragraph a = P("above"), small = new() { LineSpacing = 0.8, MarginBottom = 0, Inlines = { new Run { Text = "small", FontSize = 5 } } }, b = P("below");
        a.MarginBottom = 0;
        using var h = Host(a, small, b);
        At(h, a, 1); Press(h, Key.Down); Assert.Same(small, h.Caret.Paragraph);
        At(h, b, 1); Press(h, Key.Up); Assert.Same(small, h.Caret.Paragraph);
    }

    // Down into a cell whose first line wraps between two characters: past its end the caret belongs to that line.
    [AvaloniaFact]
    public void DownIntoACell_PastAWrappedLine_StaysOnThatLine()
    {
        var t = new TableBlock(1, 1);
        var p = P(new string('가', 300));
        Fill(t.Cells[0][0], p);
        var above = P(new string('나', 40));
        using var h = Host(above, t, P(""));
        At(h, above, 40);
        Press(h, Key.Down);
        Assert.Same(p, h.Caret.Paragraph);
        Assert.InRange(h.Caret.Offset, 1, 299);
        Assert.True(h.Caret.AtLineEnd);
    }

    // In a cell the step was the caret's height, whatever stood there.
    [AvaloniaTheory]
    [InlineData(false), InlineData(true)]
    public void UpAndDown_StopAtALineOfSmallText_InACell(bool nested)
    {
        var t = Table(2, 1);
        var inner = nested ? new TableBlock(1, 1) : t;
        if (nested) Fill(t.Cells[0][0], P("in"), inner, P(""));
        Paragraph big = P("big", 20), small = P("small", 4), big2 = P("big", 20);
        Fill(inner.Cells[0][0], big, small, big2);
        using var h = Host(P(""), t, P(""));
        At(h, big2, 1);
        Press(h, Key.Up);
        Assert.Same(small, h.Caret.Paragraph);
        Press(h, Key.Up);
        Assert.Same(big, h.Caret.Paragraph);
        Press(h, Key.Down);
        Assert.Same(small, h.Caret.Paragraph);
        Press(h, Key.Down);
        Assert.Same(big2, h.Caret.Paragraph);
    }

    // The arrows go to the same column on the next line, and the end of a wrapped line stays the end of that line.
    [AvaloniaFact]
    public void UpAndDown_KeepTheColumn()
    {
        Paragraph a = P(new string('가', 200)), b = P("0123456789");
        using var h = Host(a, b);
        At(h, b, 6);
        double x = h.Editor._lastCaretPoint.X;
        Press(h, Key.Up);
        Assert.Same(a, h.Caret.Paragraph);
        Assert.InRange(h.Editor._lastCaretPoint.X, x - 10, x + 10);
        Assert.InRange(h.Editor._lastCaretPoint.Y, h.Editor._lastCaretPoint.Y, 700);
        Press(h, Key.Down);
        Assert.Same(b, h.Caret.Paragraph);
        Assert.InRange(h.Caret.Offset, 5, 7);
    }

    // Any height may be stated: eight pixels at a time, a table under a margin of 1e8 was minutes away and one of 1e300 never.
    [AvaloniaTheory]
    [InlineData(1e8), InlineData(1e300)]
    public void DownAndUp_PastAnyMargin_End(double margin)
    {
        var a = P("a"); a.MarginBottom = margin;
        var t = Table(1, 1);
        using var h = Host(a, t, P("b"));
        At(h, a, 0);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Press(h, Key.Down);
        Assert.True(clock.Elapsed.TotalSeconds < 5, $"{clock.Elapsed}");
        if (margin < 1e9) Assert.Same(t.Cells[0][0].Para, h.Caret.Paragraph);
        At(h, t.Cells[0][0].Para, 0);
        clock.Restart();
        Press(h, Key.Up);
        Assert.True(clock.Elapsed.TotalSeconds < 5, $"{clock.Elapsed}");
        Assert.Same(a, h.Caret.Paragraph);
    }

    // The same from below a table, where the way up goes by points and not by the block next to it.
    [AvaloniaTheory]
    [InlineData(1e8), InlineData(1e300)]
    public void Up_PastAnyMargin_UnderATable_Ends(double margin)
    {
        var b = P("b"); b.MarginTop = margin;
        using var h = Host(P("a"), Table(1, 1), b);
        At(h, b, 0);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        h.Key(Key.Up);
        Assert.True(clock.Elapsed.TotalSeconds < 5, $"{clock.Elapsed}");
    }

    // End on an empty line made with Shift+Enter: the caret drew at the end of the line above.
    [AvaloniaFact]
    public void End_OnABlankSoftLine_StaysThere()
    {
        var p = P("a\n\nb");
        using var h = Host(p);
        At(h, p, 2);
        double y = h.Editor._lastCaretPoint.Y;
        Press(h, Key.End);
        Assert.Equal(2, h.Caret.Offset);
        Assert.Equal(y, h.Editor._lastCaretPoint.Y, 1);
    }

    // The nearest line to a point a page down was the caret's own, over and over, with a picture taller than the window next.
    [AvaloniaFact]
    public void PageDownAndUp_GoPastATallPicture()
    {
        Paragraph above = P("above"), below = P("below");
        using var h = Host(above, new ImageBlock { Width = 100, Height = 4000 }, below);
        At(h, above, 1);
        for (int i = 0; i < 9 && h.Caret.Paragraph == above; i++) Press(h, Key.PageDown);
        Assert.Same(below, h.Caret.Paragraph);
        for (int i = 0; i < 9 && h.Caret.Paragraph == below; i++) Press(h, Key.PageUp);
        Assert.Same(above, h.Caret.Paragraph);
    }

    // Where the page has no line further on, the key goes one line on, as the arrow would. Never past the end, into a table
    // that stands in the last line.
    [AvaloniaFact]
    public void PageDown_AtTheEnd_StaysThere()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "a" }, new InlineTable { Table = Table(1, 2) }, new Run { Text = "b" } } };
        using var h = Host(P("x"), p);
        At(h, p, 3);
        Press(h, Key.PageDown);
        Assert.Equal((p, 3), (h.Caret.Paragraph, h.Caret.Offset));
    }

    [AvaloniaFact]
    public void PageDown_BesideATallCell_StaysInItsColumn()
    {
        var t = Table(2, 2);
        Fill(t.Cells[0][1], Enumerable.Range(0, 120).Select(i => (Block)P("line " + i)).ToArray());
        using var h = Host(P(""), t, P("after"));
        At(h, t.Cells[0][0].Para, 1);
        Press(h, Key.PageDown);
        Assert.Same(t.Cells[1][0].Para, h.Caret.Paragraph);
    }

    [AvaloniaFact]
    public void PageUp_FromBesideATallPictureInALine_StopsAtTheLineAbove()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "zero\none" }, new InlineImage { Width = 100, Height = 1500 }, new Run { Text = " two" } } };
        using var h = Host(P("above"), p, P("after"));
        At(h, p, 6);
        Press(h, Key.PageUp);
        Assert.Same(p, h.Caret.Paragraph);
        Assert.InRange(h.Caret.Offset, 0, 4);
    }

    // The looks for the next line got further apart in a long document, and went past one in a table in a table.
    [AvaloniaFact]
    public void Up_InANestedTable_FarDownADocument_StopsAtTheNextLine()
    {
        var t = Table(1, 1);
        var inner = new TableBlock(1, 1);
        Fill(t.Cells[0][0], P("in"), inner, P(""));
        var lines = Enumerable.Range(0, 5).Select(i => new Paragraph { LineSpacing = 1.8, Inlines = { new Run { Text = "line " + i, FontSize = 10 } } }).ToArray();
        Fill(inner.Cells[0][0], lines);
        using var h = Host(P(""), new ImageBlock { Width = 10, Height = 60000 }, P(""), t, P(""));
        At(h, lines[4], 2);
        for (int i = 3; i >= 0; i--) { Press(h, Key.Up); Assert.Same(lines[i], h.Caret.Paragraph); }
    }

    // A size a file states can be anything: a page at a time, 1e8 took 80,000 steps for one key and 1e300 never ended.
    [AvaloniaTheory]
    [InlineData(1e8, false), InlineData(1e8, true), InlineData(1e300, false), InlineData(1e300, true)]
    public void PageDown_PastAnyHeight_Ends(double height, bool margin)
    {
        Paragraph above = P("above"), below = P("below");
        if (margin) below.MarginTop = height;
        using var h = margin ? Host(above, below) : Host(above, new ImageBlock { Width = 100, Height = height }, below);
        At(h, above, 1);
        var time = System.Diagnostics.Stopwatch.StartNew();
        h.Key(Key.PageDown);
        Assert.InRange(time.ElapsedMilliseconds, 0, 1000);
    }

    // A cell draws the blocks in view, and a table in it that is not had no place on record: Down went past it.
    [AvaloniaFact]
    public void UpAndDown_EnterANestedTable_ThatIsNotDrawn()
    {
        var outer = new TableBlock(1, 1);
        outer.ColumnWidths[0] = 400;
        var nested = Table(2, 2);
        Paragraph last = P("last above"), after = P("after");
        Fill(outer.Cells[0][0], Enumerable.Range(0, 200).Select(i => (Block)P("line " + i)).Append(last).Append(nested).Append(after).ToArray());
        using var h = Host(P(""), outer, P(""));
        At(h, last, 2); Press(h, Key.Down); Assert.Same(nested.Cells[0][0].Para, h.Caret.Paragraph);
        At(h, after, 2); Press(h, Key.Up); Assert.Same(nested.Cells[1][0].Para, h.Caret.Paragraph);
        At(h, nested.Cells[0][1].Para, 2); Press(h, Key.Down); Assert.Same(nested.Cells[1][1].Para, h.Caret.Paragraph);
        Assert.Equal(2, h.Caret.Offset);
    }

    // ---- a click in a cell ------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void AClickInACell_BesideItsText_GoesToTheNearestLine()
    {
        var t = new TableBlock(1, 2);
        Paragraph first = P("first"), last = P("last one"), alone = P("alone");
        Fill(t.Cells[0][0], first, P("middle"), last);
        Fill(t.Cells[0][1], alone);
        using var h = Host(P("x"), t, P("y"));
        double x = PointOf(h, first, 0).X;
        var at = h.Editor.GetPositionFromPoint(new Point(x, Grid(h, t).Top + 1)); // the padding above the text
        Assert.Same(first, at.Paragraph);
        Assert.Equal(0, at.Offset);
        var below = h.Editor.GetPositionFromPoint(new Point(PointOf(h, alone, 0).X, PointOf(h, last, 0).Y)); // under the other cell's one line
        Assert.Same(alone, below.Paragraph);
        Assert.Equal(0, below.Offset);
    }

    // ---- typing, deleting, Enter --------------------------------------------------------------------------------

    [AvaloniaFact]
    public void TypingOverASelection_IsOneUndoStep()
    {
        var p = P("hello world");
        using var h = Host(p);
        Select(h, p, 6, p, 11);
        h.Type("a"); h.Type("b");
        Assert.Equal("hello ab", Shape(h));
        h.Editor.Undo();
        Assert.Equal("hello world", Shape(h));
    }

    // Control: what was typed before the selection was made is a step of its own.
    [AvaloniaFact]
    public void TypingOverASelection_LeavesTheTypingBeforeItAlone()
    {
        var p = P("");
        using var h = Host(p);
        At(h, p, 0);
        h.Type("a"); h.Type("b");
        h.Editor._selectionStart = new TextPointer(p, 1);
        h.Type("c");
        Assert.Equal("ac", Shape(h));
        h.Editor.Undo(); Assert.Equal("ab", Shape(h));
        h.Editor.Undo(); Assert.Equal("", Shape(h));
    }

    [AvaloniaFact]
    public void Typing_AfterSteppingOutOfAPicture_IsItsOwnUndoStep()
    {
        var p = P("");
        using var h = Host(p, new ImageBlock { Width = 20, Height = 20 }, P("z"));
        At(h, p, 0);
        h.Type("a");
        Press(h, Key.Right); // onto the picture
        Press(h, Key.Left);  // and back
        Assert.Same(p, h.Caret.Paragraph);
        h.Type("b");
        h.Editor.Undo();
        Assert.Equal("a|ImageBlock|z", Shape(h));
    }

    [AvaloniaTheory]
    [InlineData(false), InlineData(true)]
    public void Enter_OnAnEmptyListItem_LeavesTheList(bool inCell)
    {
        Paragraph one = P("one"), empty = P("");
        one.ListType = empty.ListType = ListKind.Bullet;
        var t = new TableBlock(1, 1);
        if (inCell) Fill(t.Cells[0][0], one, empty);
        using var h = inCell ? Host(P(""), t, P("")) : Host(one, empty);
        At(h, empty, 0);
        Press(h, Key.Enter);
        Assert.Equal(ListKind.None, h.Caret.Paragraph!.ListType);
        Assert.Same(empty, h.Caret.Paragraph);
        Assert.Equal(ListKind.Bullet, one.ListType);
        Press(h, Key.Enter); // now a plain line: a new one
        Assert.NotSame(empty, h.Caret.Paragraph);
    }

    [AvaloniaTheory]
    [InlineData(Key.Back, false), InlineData(Key.Delete, false), InlineData(Key.Back, true), InlineData(Key.Delete, true)]
    public void BackspaceAndDelete_RemoveADivider(Key key, bool inCell)
    {
        Paragraph a = P("a"), b = P("b");
        var line = new DividerBlock();
        var t = new TableBlock(1, 1);
        if (inCell) Fill(t.Cells[0][0], a, line, b);
        using var h = inCell ? Host(P(""), t, P("")) : Host(a, line, b);
        if (key == Key.Back) At(h, b, 0); else At(h, a, 1);
        Press(h, key);
        Assert.Equal(new Block[] { a, b }, inCell ? t.Cells[0][0].Blocks : (IEnumerable<Block>)h.Editor.Document!.Blocks);
        Assert.Same(key == Key.Back ? b : a, h.Caret.Paragraph);
        h.Editor.Undo();
        if (!inCell) Assert.Equal("a|DividerBlock|b", Shape(h));
    }

    // The blank line above a heading goes and the heading stays one: it was read into the blank line and became body text.
    [AvaloniaTheory]
    [InlineData(Key.Back, false), InlineData(Key.Delete, false), InlineData(Key.Back, true), InlineData(Key.Delete, true)]
    public void RemovingTheBlankLineAbove_KeepsWhatFollows(Key key, bool inCell)
    {
        Paragraph blank = P(""), head = P("Title");
        head.HeadingLevel = 1; head.TextAlignment = TextAlignment.Center;
        var t = Table(1, 1);
        if (inCell) Fill(t.Cells[0][0], P("x"), blank, head);
        using var h = inCell ? Host(P(""), t, P("")) : Host(P("x"), blank, head);
        if (key == Key.Back) At(h, head, 0); else At(h, blank, 0);
        Press(h, key);
        var left = (inCell ? t.Cells[0][0].Blocks : (IEnumerable<Block>)h.Editor.Document!.Blocks).Cast<Paragraph>().ToList();
        Assert.Equal("x|Title", string.Join("|", left.Select(Text)));
        var kept = left[1];
        Assert.Equal(1, kept.HeadingLevel);
        Assert.Equal(TextAlignment.Center, kept.TextAlignment);
        Assert.Same(kept, h.Caret.Paragraph);
        Assert.Equal(0, h.Caret.Offset);
    }

    // Control: two lines of text join into the first one's format.
    [AvaloniaFact]
    public void JoiningTwoLinesOfText_KeepsTheFirstOnesFormat()
    {
        Paragraph a = P("a"), b = P("b");
        a.TextAlignment = TextAlignment.Right;
        using var h = Host(a, b);
        At(h, b, 0); Press(h, Key.Back);
        Assert.Equal("ab", Shape(h));
        Assert.Equal(TextAlignment.Right, ((Paragraph)h.Editor.Document!.Blocks[0]).TextAlignment);
    }

    [AvaloniaTheory]
    [InlineData('\u007f'), InlineData('\u0081')]
    public void AControlCharacter_IsNotTyped(char ch)
    {
        var p = P("a");
        using var h = Host(p);
        At(h, p, 1);
        h.Type(ch.ToString());
        Assert.Equal("a", Shape(h));
        Assert.False(h.Editor.CanUndo);
    }

    // ---- the pointer --------------------------------------------------------------------------------------------

    // The right button's release came through the same path, and painted the selection on the way to its menu.
    [AvaloniaFact]
    public void ARightClick_DoesNotUseUpTheFormatPainter()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "bold", FontWeight = FontWeight.Bold }, new Run { Text = " plain", FontSize = 10 } } };
        using var h = Host(p);
        At(h, p, 2);
        h.Editor.StartFormatPainter();
        var at = PointOf(h, p, 7);
        Select(h, p, 5, p, 10);
        h.Click(at, MouseButton.Right);
        h.Editor._openContextMenu?.Close();
        Assert.True(h.Editor.IsFormatPainterActive);
        Assert.False(h.Editor.CanUndo);
    }

    // Esc took the drag back, and letting go of the button then painted the selection with the armed format.
    [AvaloniaFact]
    public void AfterEscape_TheReleaseDoesNotPaint()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "bold", FontWeight = FontWeight.Bold }, new Run { Text = " one two three", FontSize = 10 } } };
        using var h = Host(p);
        At(h, p, 2);
        h.Editor.StartFormatPainter();
        var at = PointOf(h, p, 10);
        Select(h, p, 9, p, 12);
        h.Press(at);
        Press(h, Key.Escape);
        h.Release(at);
        Assert.False(h.Editor.CanUndo);
        Assert.True(h.Editor.IsFormatPainterActive);
    }

    // The band to drag a column edge ran on through a merged cell's text, where there is no edge.
    [AvaloniaFact]
    public void AColumnEdge_HasNoGrabBand_InsideAMergedCell()
    {
        var t = Table(3, 3);
        t.MergeCells(0, 0, 0, 1);
        using var h = Host(P(""), t, P(""));
        var grid = Grid(h, t);
        var bands = h.ColumnHandles.Where(x => x.tb == t && x.colIndex == 0).Select(x => x.rect).ToList();
        double rowH = grid.Height / 3, x = bands[0].Center.X;
        Assert.DoesNotContain(bands, b => b.Contains(new Point(x, grid.Y + rowH / 2)));
        Assert.Contains(bands, b => b.Contains(new Point(x, grid.Y + rowH * 1.5)));
        Assert.Contains(bands, b => b.Contains(new Point(x, grid.Y + rowH * 2.5)));
    }

    // A press on an edge that slips sideways along it, and comes back, resizes nothing: no undo step, not "modified".
    [AvaloniaTheory]
    [InlineData("column"), InlineData("row"), InlineData("picture"), InlineData("inline picture")]
    public void AResizeThatChangesNothing_IsNoEdit(string what)
    {
        var t = Table(2, 2);
        var img = new ImageBlock { Width = 100, Height = 80 };
        img.SetImageData(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="), "image/png"); // its grips come with the drawing
        var icon = new InlineImage { Width = 40, Height = 30 };
        var host = P("b"); host.Inlines.Add(icon);
        using var h = Host(P("a"), t, host, img, P("c"));
        var grid = Grid(h, t);
        var band = h.ColumnHandles.First(x => x.tb == t && x.colIndex == 0).rect;
        Point at = new(band.Center.X, grid.Y + 6), move = new(at.X, at.Y + 5);
        if (what == "row") { at = new(grid.X + 20, h.RowHandles.First(x => x.tb == t && x.rowIndex == 0).rect.Center.Y); move = new(at.X + 7, at.Y); }
        if (what == "picture") { h.Select(img); at = h.ImageHandles.First(x => x.grip == "Right").rect.Center; move = new(at.X, at.Y + 5); }
        if (what == "inline picture") { h.Editor._selectedInline = (host, icon); h.Render(); at = h.InlineImageHandles.First(x => x.grip == "Right").rect.Center; move = new(at.X, at.Y + 5); }
        string before = DocumentSerializer.Serialize(h.Editor.Document!);
        h.Press(at);
        h.Move(move, LeftDown);
        h.Release(move);
        Assert.False(h.Editor.CanUndo);
        Assert.Equal(before, DocumentSerializer.Serialize(h.Editor.Document!));
    }

    // ---- tables -------------------------------------------------------------------------------------------------

    [AvaloniaTheory]
    [InlineData("block picture"), InlineData("inline picture"), InlineData("selection")]
    public void ARow_ShrinksWhenItsContentLeaves(string what)
    {
        var t = Table(1, 2);
        Paragraph above = P("above"), below = P("below");
        var img = new ImageBlock { Width = 50, Height = 200 };
        var inl = new InlineImage { Width = 50, Height = 200 };
        if (what == "block picture") Fill(t.Cells[0][0], P("a"), img, P("b"));
        else if (what == "inline picture") t.Cells[0][0].Para.Inlines.Add(inl);
        else Fill(t.Cells[0][0], P(new string('가', 200)));
        using var h = Host(above, t, below);
        double tall = Height(h, t);
        if (what == "selection") { Select(h, above, 2, t.Cells[0][0].Para, 199); h.Editor.DeleteSelection(); }
        else Assert.True(h.Editor.DropObject(what == "block picture" ? img : inl, new TextPointer(below, 5), false));
        h.Render();
        Assert.True(Height(h, t) < tall - 80, $"{tall} -> {Height(h, t)}");
    }

    [AvaloniaFact]
    public void AnInlineTable_KeepsToTheNestingLimit()
    {
        var outer = new TableBlock(1, 1);
        var deepest = outer;
        for (int i = 1; i < 32; i++) { var n = new TableBlock(1, 1); Fill(deepest.Cells[0][0], P(""), n, P("")); deepest = n; }
        using var h = Host(P(""), outer, P(""));
        At(h, deepest.Cells[0][0].Para, 0);
        h.Editor.InsertInlineTable(1, 1);
        Assert.DoesNotContain(deepest.Cells[0][0].Para.Inlines, i => i is InlineTable);
        Assert.False(h.Editor.CanUndo);
    }

    // Deleting a table from its menu sent the caret to the document's first line, unseen.
    [AvaloniaFact]
    public void DeletingATable_LeavesTheCaretWhereItStood()
    {
        var t = Table(2, 2);
        var after = P("after");
        using var h = Host(P("first"), P("second"), t, after);
        At(h, t.Cells[0][0].Para, 0);
        Call(h.Editor, "DeleteBlock", t);
        Assert.Equal("first|second|after", Shape(h));
        Assert.Same(after, h.Caret.Paragraph);
    }

    // The caret stayed where it had been before the click on the picture: the view went back there, and the typing.
    [AvaloniaTheory]
    [InlineData("Delete"), InlineData("command"), InlineData("cut"), InlineData("menu")]
    public void DeletingAPicture_PutsTheCaretWhereItWas(string how)
    {
        foreach (bool last in new[] { false, true })
        {
            var t = new TableBlock(1, 1);
            var img = new ImageBlock { Width = 20, Height = 20 };
            Paragraph elsewhere = P("elsewhere");
            Fill(t.Cells[0][0], last ? new Block[] { P("a"), P("c"), img } : new Block[] { P("a"), P("c"), img, P("d") });
            using var h = Host(elsewhere, t, P(""));
            At(h, elsewhere, 3);
            h.Select(img);
            if (how == "Delete") Press(h, Key.Delete);
            else if (how == "command") h.Editor.DeleteSelection();
            else if (how == "cut") h.Editor.CutAsync().GetAwaiter().GetResult();
            else Call(h.Editor, "DeleteBlock", img);
            Assert.DoesNotContain(img, t.Cells[0][0].Blocks);
            Assert.Same(t.Cells[0][0].Blocks[2], h.Caret.Paragraph); // "d", or the empty line that follows a picture ending a cell
        }
    }

    // Emptying cells that are empty already left an undo step that undid nothing, cut from the menu or the keyboard.
    [AvaloniaFact]
    public void CuttingEmptyCells_IsNoEdit()
    {
        var t = new TableBlock(2, 2);
        using var h = Host(P(""), t, P(""));
        Assert.True(h.Editor.SelectCellAsBlock(t, t.Cells[0][0]));
        h.Editor.CutAsync().GetAwaiter().GetResult();
        Assert.False(h.Editor.CanUndo);
        Select(h, t.Cells[0][0].Para, 0, t.Cells[0][1].Para, 0); // Control: a whole row goes
        h.Editor.CutAsync().GetAwaiter().GetResult();
        Assert.Equal(1, t.Rows);
        Assert.True(h.Editor.CanUndo);
    }

    // Held whole when a host inserted a row in it, a table went whole with the next Delete.
    [AvaloniaTheory]
    [InlineData(false), InlineData(true)]
    public void AfterARowIsInserted_TheTableIsNoLongerHeld(bool byBorder)
    {
        var t = Table(2, 2);
        using var h = Host(P("a"), t, P("b"));
        At(h, t.Cells[0][0].Para, 0);
        if (byBorder) h.Editor._caretBlock = t; else h.Editor._selectedBlock = t;
        Assert.True(h.Editor.InsertTableRow(t, 1));
        Press(h, Key.Delete);
        Assert.Equal("a|TableBlock|b", Shape(h));
    }

    // Each repaint recorded a nested table's rectangle once more, until the next relayout.
    [AvaloniaFact]
    public void Repainting_KeepsOneRectangleForANestedTable()
    {
        var t = new TableBlock(1, 1);
        Fill(t.Cells[0][0], P("a"), Table(1, 1), P("b"));
        using var h = Host(P(""), t, P(""));
        int once = h.Editor._nestedTableRects.Count;
        for (int i = 0; i < 5; i++) h.Render();
        Assert.Equal(once, h.Editor._nestedTableRects.Count);
    }

    // Emptying cells that are empty already: an undo step that undid nothing.
    [AvaloniaFact]
    public void Delete_OnEmptyCells_IsNoEdit()
    {
        var t = new TableBlock(2, 2);
        using var h = Host(P(""), t, P(""));
        Select(h, t.Cells[0][0].Para, 0, t.Cells[1][1].Para, 0);
        Press(h, Key.Delete);
        Assert.False(h.Editor.CanUndo);
        Assert.Equal(2, t.Rows);
    }

    // ---- lists, menus, find, the toolbar's report -------------------------------------------------------------------

    [AvaloniaFact]
    public void AListMadeOfSoftLines_KeepsTheFormatOfABlankOne()
    {
        var p = P("one\n\nthree\n", 20);
        ((Run)p.Inlines[0]).NavigateUri = "https://e.x/";
        using var h = Host(P("x"), p, P("y"));
        Select(h, p, 0, p, 11);
        h.Editor.ToggleBullet();
        Assert.Equal("x|one||three||y", Shape(h));
        foreach (int blank in new[] { 2, 4 })
        {
            var run = (Run)((Paragraph)h.Editor.Document!.Blocks[blank]).Inlines[0];
            Assert.Equal((20, null), (run.FontSize, run.NavigateUri)); // no text for a link to be on
        }
    }

    // A right-click away from the selection is about where it was made: Paste overwrote the word selected elsewhere.
    [AvaloniaFact]
    public void ARightClick_OffTheSelection_MovesTheCaretThere()
    {
        Paragraph a = P("one two"), b = P("three");
        using var h = Host(a, b);
        var at = PointOf(h, b, 2);
        Select(h, a, 0, a, 3);
        h.Click(at, MouseButton.Right);
        h.Editor._openContextMenu?.Close();
        Assert.Equal("", h.SelectedText);
        Assert.Same(b, h.Caret.Paragraph);
    }

    // A viewer too: its Copy is greyed out where nothing is selected, and takes the selection on it.
    [AvaloniaFact]
    public void ARightClickInAViewer_FollowsTheSameRule()
    {
        Paragraph a = P("one two"), b = P("three");
        using var h = Host(a, b);
        Point off = PointOf(h, b, 2), on = PointOf(h, a, 1);
        h.Editor.IsReadOnly = true;
        bool CopyEnabled() => ((IEnumerable<Control>)h.Editor._openContextMenu!.ItemsSource!).OfType<MenuItem>().First().IsEnabled;
        Select(h, a, 0, a, 3);
        h.Click(on, MouseButton.Right);
        Assert.True(CopyEnabled());
        h.Editor._openContextMenu!.Close();
        Assert.Equal("one", h.SelectedText);
        h.Click(off, MouseButton.Right);
        Assert.False(CopyEnabled());
        h.Editor._openContextMenu!.Close();
        Assert.Equal("", h.SelectedText);
    }

    // A viewer's status bar and a host's buttons went on showing the selection that had ended.
    [AvaloniaFact]
    public void ARightClickInAViewer_ReportsWhatItChanged()
    {
        Paragraph a = P("one two"), b = P("three");
        using var h = Host(a, b);
        var off = PointOf(h, b, 2);
        h.Editor.IsReadOnly = true;
        Select(h, a, 0, a, 3);
        int told = 0;
        h.Editor.StatusChanged += (_, _) => told++;
        h.Click(off, MouseButton.Right);
        h.Editor._openContextMenu!.Close();
        Assert.True(told > 0);
    }

    // Control: on the selection, the menu is the selection's.
    [AvaloniaFact]
    public void ARightClick_OnTheSelection_KeepsIt()
    {
        var a = P("one two");
        using var h = Host(a);
        var at = PointOf(h, a, 2);
        Select(h, a, 7, a, 0);
        h.Click(at, MouseButton.Right);
        h.Editor._openContextMenu?.Close();
        Assert.Equal("one two", h.SelectedText);
    }

    [AvaloniaTheory]
    [InlineData(false, 8), InlineData(true, 0)]
    public void Find_GoesOnFromAMatchSelectedRightToLeft(bool backwards, int expected)
    {
        var p = P("ab x ab ab"); // at 0, 5, 8
        using var h = Host(p);
        Select(h, p, 7, p, 5);
        Assert.True(backwards ? h.Editor.FindPrev("ab", true) : h.Editor.FindNext("ab", true));
        Assert.Equal(expected, h.Editor._selectionStart.Offset);
    }

    // Previous went to a match Next never finds and the counter does not count: one that overlaps.
    [AvaloniaFact]
    public void FindPrev_FindsTheMatchesNextFinds()
    {
        var p = P("aaaaa");
        using var h = Host(p);
        At(h, p, 5);
        Assert.True(h.Editor.FindPrev("aa", true));
        Assert.Equal(2, h.Editor._selectionStart.Offset);
        Assert.True(h.Editor.FindPrev("aa", true));
        Assert.Equal(0, h.Editor._selectionStart.Offset);
    }

    [AvaloniaFact]
    public void F3_WithoutTheFindBar_LeavesNoHighlight()
    {
        var p = P("ab x ab");
        using var h = Host(p);
        At(h, p, 0);
        Assert.True(h.Editor.FindNext("ab", true));
        h.Editor.ClearFindHighlight();
        Assert.True(h.Editor.FindAgain(false));
        Assert.Null(h.Editor.FindHighlightQuery);
    }

    [AvaloniaTheory]
    [InlineData(5, 9), InlineData(9, 5)]
    public void TheToolbar_ShowsTheFormatOfWhatIsSelected(int from, int to)
    {
        var p = new Paragraph { Inlines = { new Run { Text = "plain" }, new Run { Text = "BOLD", FontWeight = FontWeight.Bold } } };
        using var h = Host(p);
        Select(h, p, from, p, to);
        Assert.True(h.Editor.GetCaretFormat().Bold);
    }

    // ---- links ---------------------------------------------------------------------------------------------------

    // A blank line takes the format of a selection it is in, but it has no text a link could be on: the link dialog showed
    // the address there, and could not take it off.
    [AvaloniaFact]
    public void ALinkOverABlankLine_IsNotOnTheBlankLine()
    {
        Paragraph a = P("one"), blank = P(""), b = P("two");
        using var h = Host(a, blank, b);
        Select(h, a, 0, b, 3);
        h.Editor.SetHyperlink("https://example.org/");
        Assert.All(new[] { a, b }, p => Assert.Equal("https://example.org/", ((Run)p.Inlines[0]).NavigateUri));
        Assert.Null(((Run)blank.Inlines[0]).NavigateUri);
        h.Editor.SelectAll(); h.Editor.ToggleBold();
        Assert.Equal(FontWeight.Bold, ((Run)blank.Inlines[0]).FontWeight);
        int steps = h.Editor._undoManager.UndoCount;
        Select(h, a, 3, b, 0); // nothing but the blank line
        h.Editor.SetHyperlink("https://example.org/b");
        Assert.Equal(steps, h.Editor._undoManager.UndoCount);
    }

    // A link with a bold word in it is several runs. Changed by its place, only the run there was.
    [AvaloniaFact]
    public void ALinkOfSeveralRuns_IsChangedWhole()
    {
        const string old = "https://old.example/";
        var p = new Paragraph { Inlines = { new Run { Text = "see " }, new Run { Text = "the ", NavigateUri = old }, new Run { Text = "bold", NavigateUri = old, FontWeight = FontWeight.Bold },
            new Run { Text = " one", NavigateUri = old }, new Run { Text = " and " }, new Run { Text = "another", NavigateUri = old } } };
        using var h = Host(p);
        Assert.True(h.Editor.TrySetHyperlinkAt(h.Editor.MapDocToView(PointOf(h, p, 9)), "https://new.example/")); // inside "bold"
        Assert.Equal(new[] { null, "new", "new", "new", null, "old" },
                     ((Paragraph)h.Editor.Document!.Blocks[0]).Inlines.Cast<Run>().Select(r => r.NavigateUri is { } u ? u.Substring(8, 3) : null));
    }

    // Home and Shift+Down selects a line and reaches the next: a blank one there changed its height with the line above it.
    [AvaloniaFact]
    public void AFormat_LeavesTheBlankLineItsSelectionOnlyReaches()
    {
        Paragraph a = P("one"), blank = P(""), b = P("two"), end = P("");
        using var h = Host(a, blank, b, end);
        double Size(Paragraph p) => ((Run)p.Inlines[0]).FontSize;
        Select(h, a, 0, blank, 0);
        h.Editor.SetFontSize(36);
        Assert.Equal((36, 10), (Size(a), Size(blank)));
        h.Editor.SelectAll(); // Control: the document's last line is selected with it
        h.Editor.SetFontSize(20);
        Assert.All(new[] { a, blank, b, end }, p => Assert.Equal(20, Size(p)));
    }

    // ---- pictures, the view ----------------------------------------------------------------------------------------

    // A PNG header naming a size; nothing here decodes it.
    private static byte[] Png(int w, int h)
    {
        var b = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(b, 0);
        b[18] = (byte)(w >> 8); b[19] = (byte)w; b[22] = (byte)(h >> 8); b[23] = (byte)h;
        return b;
    }

    // The new picture was put in the old one's box, and drawn stretched when it was of another shape.
    [AvaloniaFact]
    public void ReplacingAPicture_KeepsTheNewOnesShape()
    {
        var img = new ImageBlock { Width = 200, Height = 100 }; img.SetImageData(Png(400, 200), "image/png");
        var free = new ImageBlock(); free.SetImageData(Png(40, 20), "image/png");
        var icon = new InlineImage { Width = 40, Height = 20 }; icon.SetImageData(Png(400, 200), "image/png");
        var line = P("b"); line.Inlines.Add(icon);
        using var h = Host(P("a"), img, line, free, P("c"));
        double declared = free.Width;
        h.Editor.ReplacePicture(img, null, Png(300, 600));
        h.Editor.ReplacePicture(null, icon, Png(300, 600));
        h.Editor.ReplacePicture(free, null, Png(300, 600));
        Assert.Equal((200, 400), (img.Width, img.Height));
        Assert.Equal((40, 80), (icon.Width, icon.Height));
        Assert.Equal(declared, free.Width); // Control: no declared size, none made up
    }

    // A picture in a line is never taller than the page either: what is past the page's foot is cut off.
    [AvaloniaFact]
    public void AnInlinePicture_FitsItsPage()
    {
        var icon = new InlineImage { Width = 240, Height = 180 }; icon.SetImageData(Png(400, 300), "image/png");
        Paragraph line = P("b"), other = P("c"); line.Inlines.Add(icon);
        using var h = Host(line, other);
        h.Editor.ViewMode = RichEditorViewMode.Page;
        h.Editor.PageSize = RichEditorPageSize.A4;
        h.Render();
        h.Editor.ReplacePicture(null, icon, Png(300, 3000));
        At(h, other, 0);
        h.Editor.InsertInlineImage(Png(300, 3000), "image/png");
        foreach (var pic in new[] { icon, other.Inlines.OfType<InlineImage>().Single() })
        {
            Assert.InRange(pic.Height, 100, h.Editor.PaperContentHeight);
            Assert.Equal(10, pic.Height / pic.Width, 3);
        }
    }

    // Where it begins a cell the page has to have room for the padding above it too: as high as the page, it lost its foot.
    [AvaloniaFact]
    public void AnInlinePictureThatBeginsACell_FitsItsPage()
    {
        var icon = new InlineImage { Width = 200, Height = 100 }; icon.SetImageData(Png(200, 100), "image/png");
        var table = new TableBlock(1, 1);
        table.Cells[0][0].Para!.Inlines.Add(icon);
        using var h = Host(P("a"), table);
        h.Editor.ViewMode = RichEditorViewMode.Page;
        h.Editor.PageSize = RichEditorPageSize.A5;
        h.Render();
        h.Editor.ReplacePicture(null, icon, Png(200, 2000));
        h.Render();
        double page = h.Editor.PaperContentHeight;
        Assert.Contains(h.Editor.EnsurePageBreaks(), y => Math.Abs(y - (h.Editor.GetTableRect(table)!.Value.top)) < 0.01); // the row begins a page
        Assert.InRange(icon.Height, page - 10.01, page - 5); // and the picture under the padding
    }

    // Chrome's "Copy image" is one <img> beside the picture itself: unreadable, it took the selection away, put in nothing,
    // and what came with it was never tried.
    [AvaloniaTheory]
    [InlineData("HTML Format", "<html><body><!--StartFragment--><img src=\"file:///c:/none.png\"/><!--EndFragment--></body></html>")]
    [InlineData("HTML Format", "<p></p>")]
    [InlineData("Rich Text Format", "{\\rtf1\\pard\\b\\b0\\par}")]
    public void APasteThatReadsAsNothing_GivesWhatCameWithIt(string format, string content)
    {
        var p = P("one two");
        using var h = Host(p);
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, "plain");
        item.Set(DataFormat.CreateBytesPlatformFormat(format), System.Text.Encoding.UTF8.GetBytes(content));
        var data = new DataTransfer(); data.Add(item);
        h.Window.Clipboard!.SetDataAsync(data).GetAwaiter().GetResult();
        Select(h, p, 0, p, 3);
        h.Editor.PasteFromClipboardAsync().GetAwaiter().GetResult();
        Assert.Equal("plain two", Shape(h));
    }

    // A picture file dropped on the text went in at the caret, or after what was held selected.
    [AvaloniaTheory]
    [InlineData(false), InlineData(true)]
    public void ADroppedPicture_GoesWhereItIsDropped(bool held)
    {
        Paragraph a = P("one"), b = P("two");
        var t = Table(1, 1);
        using var h = Host(a, t, b, P("three"));
        var at = PointOf(h, b, 3);
        At(h, a, 0);
        if (held) h.Editor._selectedBlock = t;
        string file = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllBytes(file, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            h.Editor.DropPictures(at, new[] { null, file });
        }
        finally { System.IO.File.Delete(file); }
        Assert.Equal("one|TableBlock|two|ImageBlock|three", Shape(h));
    }

    // Capped to the editor's width, an inline picture stuck out of a narrow cell.
    [AvaloniaFact]
    public void AnInlinePicture_FitsItsCell()
    {
        var tb = new TableBlock(1, 2) { ColumnWidths = { [0] = 90, [1] = 90 } };
        var body = P("body");
        using var h = Host(tb, body);
        var cell = tb.Cells[0][0].Para;
        At(h, cell, 0);
        h.Editor.InsertInlineImage(Png(400, 200), "image/png");
        var pic = cell.Inlines.OfType<InlineImage>().Single();
        Assert.InRange(pic.Width, 40, 90);
        Assert.Equal(2, pic.Width / pic.Height, 2);
        h.Editor.ResetInlineImageSize(pic); // "original size"
        Assert.InRange(pic.Width, 40, 90);
        At(h, cell, 0);
        Call(h.Editor, "InsertInlineImageAtCaret", Png(400, 200), 200.0, 100.0, "image/png"); // pasted, at the size it was copied at
        Assert.All(cell.Inlines.OfType<InlineImage>(), i => Assert.InRange(i.Width, 40, 90));
        At(h, body, 0); // Control: in the body, as before
        h.Editor.InsertInlineImage(Png(400, 200), "image/png");
        Assert.Equal(240, body.Inlines.OfType<InlineImage>().Single().Width);
    }

    // A host's handler may open another document during an undo: saved or just opened, it was marked as edited on the undone
    // one's account.
    [AvaloniaFact]
    public void ADocumentOpenedDuringAnUndo_IsNotEdited()
    {
        var p = P("a");
        using var h = Host(p);
        At(h, p, 1); h.Type("b"); h.Render();
        var other = Doc(P("other"));
        void Open(object? s, EventArgs e) { h.Editor.DocumentChanged -= Open; h.Editor.Document = other; h.Editor.MarkSaved(); }
        h.Editor.DocumentChanged += Open;
        h.Editor.Undo();
        h.Render();
        Assert.Same(other, h.Editor.Document);
        Assert.False(h.Editor.IsModified);
        Assert.False(h.Editor.CanUndo);
    }

    // Every caret move counted the document's words and laid out its pages for a bar nobody saw.
    [AvaloniaFact]
    public void AHiddenStatusBar_IsNotWorkedOut()
    {
        var view = new RichEditorView { ShowStatusBar = false };
        view.Editor.PageSize = RichEditorPageSize.A4;
        using var h = InteractionHost.CreateWithView(view);
        var status = view.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance).Select(f => f.GetValue(view)).OfType<TextBlock>().ToList();
        List<string?> Shown() => status.Select(s => s.Text).ToList();
        var before = Shown();
        view.Editor.Document = Doc(Enumerable.Range(0, 211).Select(i => (Block)P("one two three four five six")).ToArray());
        h.Render();
        Assert.Equal(before, Shown());
        var second = (Paragraph)view.Editor.Document!.Blocks[1];
        view.Editor._caretPosition = view.Editor._selectionStart = view.Editor._selectionEnd = new TextPointer(second, 3);
        h.Key(Key.Right);
        h.Render();
        Assert.Equal(before, Shown());
        view.ShowStatusBar = true; // up to date as soon as it is seen
        Assert.Contains(status, s => s.Text?.Contains("1266") == true || s.Text?.Contains("1,266") == true);
        Assert.Contains(status, s => s.Text?.Contains(view.Editor.GetPrintPageCount().ToString()) == true);
    }

    // The widths of a web table are those of the page it came from; a browser narrows it to its window. Pasted, it ran past
    // the edge of the text, where nothing scrolls to it.
    [AvaloniaFact]
    public void APastedWebTable_FitsTheText()
    {
        const string web = "<p>before</p><table><tr><td width=900>a</td><td width=300>b</td></tr></table><p>after</p>";
        static double[] Widths(TableBlock tb) => tb.ColumnWidths.ToArray();
        var line = P("");
        using (var h = Host(line))
        {
            At(h, line, 0);
            h.Editor.InsertHtml(web);
            var w = Widths(h.Editor.Document!.Blocks.OfType<TableBlock>().Single());
            Assert.InRange(w.Sum(), 600, 780);
            Assert.Equal(3, w[0] / w[1], 3);
        }
        var t = new TableBlock(1, 1);
        t.ColumnWidths[0] = 300;
        using (var h = Host(t))
        {
            At(h, t.Cells[0][0].Para, 0);
            h.Editor.InsertHtml(web);
            Assert.InRange(Widths(t.Cells[0][0].Blocks.OfType<TableBlock>().Single()).Sum(), 250, 290);
        }
        line = P("");
        using (var h = Host(line))
        {
            At(h, line, 0);
            h.Editor.InsertHtml(web.Replace("900", "200")); // Control
            Assert.Equal([200, 300], Widths(h.Editor.Document!.Blocks.OfType<TableBlock>().Single()));
            h.Editor.LoadHtml(web); // Control: a file keeps what it says
            Assert.Equal([900, 300], Widths(h.Editor.Document!.Blocks.OfType<TableBlock>().Single()));
        }
    }
}
