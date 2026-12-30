using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>What was decided for 1.5.0 on 2026-12-25, the same in the WinUI control: the older clipboard keys, commands while a
/// picture is held selected, the paragraph a selection only ends in front of, and what RTF carries.</summary>
public class Release15DecisionTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private static Paragraph P(string text) => new() { Inlines = { new Run { Text = text } } };
    private static FlowDocument Doc(params Block[] blocks) { var d = new FlowDocument(); foreach (var b in blocks) d.Blocks.Add(b); return d; }
    private static string Text(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    private static string Shape(InteractionHost h) => string.Join("|", h.Editor.Document!.Blocks.Select(b => b is Paragraph p ? Text(p) : b.GetType().Name));
    private static string Json(params Block[] blocks) => DocumentSerializer.Serialize(Doc(blocks.Select(b => (Block)b.Clone()).ToArray()));
    private static bool Bold(Paragraph p) => p.Inlines.OfType<Run>().Any(r => (int)r.FontWeight >= 600);
    private static ImageBlock Picture() { var i = new ImageBlock { Width = 100, Height = 100 }; i.SetImageData(Convert.FromBase64String(Png), "image/png"); return i; }
    private static InlineImage Icon() { var i = new InlineImage { Width = 16, Height = 16 }; i.SetImageData(Convert.FromBase64String(Png), "image/png"); return i; }

    private static InteractionHost Host(params Block[] blocks)
    {
        var h = InteractionHost.Create(new RichEditor { Document = Doc(blocks), PageSize = RichEditorPageSize.Continuous }, 800, 700);
        h.Render();
        return h;
    }
    private static void At(InteractionHost h, Paragraph p, int offset) => Select(h, p, offset, p, offset);
    private static void Select(InteractionHost h, Paragraph a, int ao, Paragraph b, int bo)
    {
        h.Editor._caretBlock = null;
        h.Editor._selectionStart = new TextPointer(a, ao);
        h.Editor._selectionEnd = new TextPointer(b, bo);
        h.Editor._caretPosition = new TextPointer(b, bo);
        h.Render();
    }
    private static void Press(InteractionHost h, Key key, RawInputModifiers m = RawInputModifiers.None) { h.Key(key, m); h.Render(); }
    private static readonly System.Reflection.FieldInfo CopiedText = typeof(RichEditor).GetField("_internalClipboardText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    private const RawInputModifiers Ctrl = RawInputModifiers.Control, Shift = RawInputModifiers.Shift;

    // ---- composed text and Undo ------------------------------------------------------------------------------

    // A syllable comes in when it is finished, as typed text does.
    [AvaloniaFact]
    public void HangulTypedInOnePlace_IsOneUndoStep()
    {
        var p = P("");
        using var h = Host(p);
        At(h, p, 0);
        foreach (var s in new[] { "안", "녕", " ", "하", "a", "b" }) h.Type(s);
        Assert.Equal("안녕 하ab", Shape(h));
        h.Editor.Undo(); Assert.Equal("", Shape(h));
        h.Editor.Redo(); Assert.Equal("안녕 하ab", Shape(h));
        Press(h, Key.Left); Press(h, Key.Right); h.Type("나");
        h.Editor.Undo(); Assert.Equal("안녕 하ab", Shape(h));
    }

    // ---- the keys --------------------------------------------------------------------------------------------

    [AvaloniaFact]
    public void ShiftDelete_Cuts()
    {
        var p = P("one two");
        using var h = Host(p);
        CopiedText.SetValue(null, null);
        Select(h, p, 0, p, 4);
        Press(h, Key.Delete, Shift);
        Assert.Equal("two", Shape(h));
        Assert.Equal("one ", (string?)CopiedText.GetValue(null));
        // Control: with nothing selected it deletes ahead, as it did, and copies nothing.
        Press(h, Key.Delete, Shift);
        Assert.Equal("wo", Shape(h));
        Assert.Equal("one ", (string?)CopiedText.GetValue(null));
    }

    // Held by its border (the block caret) or as an object, as Ctrl+X takes it.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShiftDelete_CutsAHeldTable(bool blockCaret)
    {
        var t = new TableBlock(1, 1);
        ((Run)t.Cells[0][0].Para.Inlines[0]).Text = "cell";
        var a = P("a");
        using var h = Host(a, t, P("b"));
        CopiedText.SetValue(null, null);
        At(h, a, 0);
        if (blockCaret) h.Editor._caretBlock = t; else h.Editor._selectedBlock = t;
        Press(h, Key.Delete, Shift);
        Assert.DoesNotContain("TableBlock", Shape(h));
        Assert.Contains("cell", (string?)CopiedText.GetValue(null));
    }

    [AvaloniaFact]
    public void CtrlInsert_Copies_AndShiftInsert_Pastes()
    {
        var p = P("one two");
        using var h = Host(p);
        CopiedText.SetValue(null, null);
        Select(h, p, 0, p, 3);
        Press(h, Key.Insert, Ctrl);
        Assert.Equal("one two", Shape(h));
        Assert.Equal("one", (string?)CopiedText.GetValue(null));
        At(h, p, 7);
        Press(h, Key.Insert, Shift);
        Assert.Equal("one twoone", Shape(h));

        CopiedText.SetValue(null, null);
        h.Editor.IsReadOnly = true;
        p = (Paragraph)h.Editor.Document!.Blocks[0];
        Select(h, p, 4, p, 7);
        bool taken = false;
        h.Editor.AddHandler(InputElement.KeyDownEvent, (_, e) => taken = e.Handled, handledEventsToo: true);
        Press(h, Key.Insert, Shift); Assert.False(taken); // a host's to use
        Press(h, Key.Insert, Ctrl); Assert.True(taken);
        Assert.Equal("one twoone", Shape(h));
        Assert.Equal("two", (string?)CopiedText.GetValue(null));

        Assert.Equal("Ctrl+V", RichEditorShortcuts.Display(RichEditorShortcutId.Paste));
        Assert.Equal(new KeyGesture(Key.X, KeyModifiers.Control), RichEditorShortcuts.Gesture(RichEditorShortcutId.Cut));
    }

    [AvaloniaFact]
    public void CtrlTab_PutsATabInACell()
    {
        var t = new TableBlock(1, 2);
        using var h = Host(t, P("body"));
        TableBlock Table() => h.Editor.Document!.Blocks.OfType<TableBlock>().Single();
        At(h, t.Cells[0][0].Para, 0);
        h.Type("a"); Press(h, Key.Tab, Ctrl); h.Type("b");
        Assert.Equal("a\tb", Text(t.Cells[0][0].Para));
        h.Editor.Undo(); Assert.Equal("", Text(Table().Cells[0][0].Para)); // typed with the rest
        // Control: Tab still goes on to the next cell.
        At(h, Table().Cells[0][0].Para, 0); Press(h, Key.Tab);
        Assert.Same(Table().Cells[0][1].Para, h.Caret.Paragraph);
    }

    // ---- with a picture held selected ------------------------------------------------------------------------

    private static readonly (string Name, Action<RichEditor> Run)[] TextCommands =
    {
        ("bold", e => e.ToggleBold()), ("underline", e => e.ToggleUnderline()), ("size", e => e.SetFontSize(30)), ("larger", e => e.IncreaseFontSize()),
        ("colour", e => e.SetForeground(Brushes.Red)), ("highlight", e => e.SetHighlight(Brushes.Yellow)), ("font", e => e.SetFontFamily("Arial")),
        ("clear", e => e.ClearFormatting()), ("link", e => e.SetHyperlink("https://e.x/")), ("tag", e => e.SetRunTag("t")),
    };
    private static readonly (string Name, Action<RichEditor> Run)[] ParagraphCommands =
    {
        ("align", e => e.SetTextAlignment(TextAlignment.Center)), ("heading", e => e.SetHeading(1)), ("spacing", e => e.SetLineSpacing(2)), ("height", e => e.SetLineHeight(50)),
        ("quote", e => e.ToggleQuote()), ("indent", e => e.Indent(20)), ("bullet", e => e.ToggleBullet()), ("numbers", e => e.ToggleNumbering()),
        ("style", e => e.SetListStyle(ListMarkerStyle.DecimalParen)), ("no list", e => e.RemoveList()),
    };

    // A picture or a table; the block caret on one too, which is how a click on a table's border holds it here.
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void WithABlockHeldSelected_NoCommandChangesTextElsewhere(bool table, bool blockCaret)
    {
        Block held = table ? new TableBlock(1, 1) : Picture();
        var p = new Paragraph { ListType = ListKind.Bullet, Inlines = { new Run { Text = "word", FontStyle = FontStyle.Italic } } };
        using var h = Host(p, held, P(""));
        var ed = h.Editor;
        foreach (var (name, run) in TextCommands.Concat(ParagraphCommands))
        {
            At(h, p, 2);
            if (blockCaret) ed._caretBlock = held; else ed._selectedBlock = held;
            string before = DocumentSerializer.Serialize(ed.Document!);
            bool undo = ed.CanUndo;
            // The box or button the command came from shows it before the editor hears of it: the toolbar has to be told.
            int told = 0;
            void Told(object? s, EventArgs e) => told++;
            ed.StatusChanged += Told;
            run(ed);
            ed.StatusChanged -= Told;
            Assert.True(before == DocumentSerializer.Serialize(ed.Document!), name);
            Assert.True(undo == ed.CanUndo, name + " left an undo step");
            Assert.True(ReferenceEquals(held, blockCaret ? ed._caretBlock : ed._selectedBlock), name + " let go of it");
            Assert.True(told > 0, name + " did not tell the toolbar");
        }
        // Nothing waits for the next letter typed either.
        ed._caretBlock = null; ed._selectedBlock = null;
        At(h, p, 4); h.Type("x");
        Assert.Equal("wordx", ((Run)Assert.Single(p.Inlines)).Text);
    }

    [AvaloniaFact]
    public void WithAnInlineObjectHeldSelected_AParagraphCommandIsForItsParagraph()
    {
        foreach (bool table in new[] { false, true })
            foreach (var (name, run) in ParagraphCommands)
            {
                Inline obj = table ? new InlineTable { Table = new TableBlock(1, 1) } : Icon();
                Paragraph caret = P("elsewhere"), host = new() { Inlines = { new Run { Text = "a" }, obj } };
                if (name == "no list") { caret.ListType = ListKind.Bullet; host.ListType = ListKind.Bullet; }
                using var h = Host(caret, host);
                At(h, caret, 2);
                if (obj is InlineTable it) h.Editor._selectedInlineTable = (host, it); else h.Editor._selectedInline = (host, (InlineImage)obj);
                string elsewhere = Json(caret), here = Json(host);
                run(h.Editor);
                Assert.True(elsewhere == Json(caret), name);
                Assert.True(here != Json(host), name + " did nothing");
                string after = Json(host);
                foreach (var (text, act) in TextCommands) { act(h.Editor); Assert.True(after == Json(host) && elsewhere == Json(caret), text); }
            }
    }

    // The key used to let go of the picture first, and then went to the text at the caret all the same.
    [AvaloniaFact]
    public void AFormattingKey_KeepsThePictureSelected()
    {
        var pic = Picture();
        var p = P("word");
        using var h = Host(p, pic, P(""));
        At(h, p, 2); h.Editor._selectedBlock = pic;
        Press(h, Key.B, Ctrl); Press(h, Key.E, Ctrl); Press(h, Key.K, Ctrl); Press(h, Key.D1, Ctrl);
        Assert.False(Bold(p)); Assert.Equal(TextAlignment.Left, p.TextAlignment); Assert.True(double.IsNaN(p.LineSpacing));
        Assert.Same(pic, h.SelectedBlock);
        Assert.IsNotType<TextBox>(h.FocusedElement); // no link dialog for the word at the caret
        // Control: let go of, the same key is for the text again.
        Press(h, Key.Down); At(h, p, 2); Press(h, Key.B, Ctrl);
        Assert.True(Bold(p));
    }

    [AvaloniaFact]
    public void WhatTheToolbarShows_IsThePicturesParagraph()
    {
        var img = Icon();
        Paragraph caret = P("elsewhere"), host = new() { TextAlignment = TextAlignment.Right, Inlines = { img } };
        using var h = Host(caret, host);
        At(h, caret, 2);
        Assert.Equal(TextAlignment.Left, h.Editor.GetCaretFormat().Align);
        h.Editor._selectedInline = (host, img);
        Assert.Equal(TextAlignment.Right, h.Editor.GetCaretFormat().Align);
    }

    // The real boxes: what was picked, and went nowhere, does not stay in them.
    [AvaloniaFact]
    public void APickThePictureTakesNothingOf_IsNotLeftInTheToolbar()
    {
        var pic = Picture();
        var p = P("word");
        var (h, toolbar) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Doc(p, pic, P("")), PageSize = RichEditorPageSize.Continuous });
        using var _ = h;
        At(h, p, 2); h.Editor._selectedBlock = pic; h.Render();
        var spacing = toolbar._spacingBox!;
        string shown = spacing.Text!;
        spacing.Focus(); h.Pump();
        spacing.Text = "250%";
        h.Editor.Focus(); h.Pump();
        Assert.True(double.IsNaN(p.LineSpacing));
        Assert.Equal(shown, spacing.Text);
        spacing.Focus(); h.Pump();
        spacing.Text = "250%";
        h.Key(Key.Enter);
        Assert.Equal(shown, spacing.Text);
        Assert.Same(pic, h.SelectedBlock);
        var heading = toolbar._headingCombo!;
        heading.SelectedIndex = 2; h.Pump();
        Assert.Equal((0, 0), (heading.SelectedIndex, p.HeadingLevel));
        // Control: with the picture let go of, both are the paragraph's.
        h.Editor._selectedBlock = null;
        spacing.Focus(); h.Pump(); spacing.Text = "250%"; h.Editor.Focus(); h.Pump();
        Assert.Equal((2.5, "250%"), (p.LineSpacing, spacing.Text));
    }

    // The colour button too: a pick shown after the editor had put it back stayed there.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AColourThePictureTakesNothingOf_IsNotLeftOnItsButton(bool held)
    {
        var pic = Picture();
        var p = P("word");
        var (h, toolbar) = InteractionHost.CreateWithToolbar(new RichEditor { Document = Doc(p, pic, P("")), PageSize = RichEditorPageSize.Continuous });
        using var _ = h;
        Select(h, p, 0, p, 4); h.Render();
        if (held) { At(h, p, 2); h.Editor._selectedBlock = pic; }
        foreach (var name in new[] { "TextColor", "Highlight" })
        {
            string Shown() => string.Concat(new[] { "_colorSwatch", "_colorIconHost", "_highlightSwatch", "_highlightIconHost" }
                .Select(f => typeof(RichEditorToolbar).GetField(f, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(toolbar))
                .Select(c => c switch { Border b => b.Background, ContentControl t => t.Foreground, _ => null } + ";"));
            string before = Shown();
            var btn = toolbar.GetVisualDescendants().OfType<Button>().Single(b => ToolTip.GetTip(b) is string s && s == RichEditorLocalization.GetString(name));
            btn.Flyout!.ShowAt(btn); h.Pump();
            var sw = ((Panel)((Flyout)btn.Flyout).Content!).GetLogicalDescendants().OfType<Button>().First(b => (AutomationProperties.GetName(b) ?? "").Contains("FF", StringComparison.OrdinalIgnoreCase));
            sw.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); h.Pump();
            Assert.Equal(held, before == Shown());
        }
    }

    // Held on to, the inline table took what the menu on another line was asked for.
    [AvaloniaFact]
    public void ARightClickOnText_LetsGoOfTheInlineTable()
    {
        var it = new InlineTable { Table = new TableBlock(1, 1) };
        Paragraph p = P("some words"), host = new() { Inlines = { new Run { Text = "a" }, it } };
        using var h = Host(p, host);
        h.Editor._selectedInlineTable = (host, it);
        h.Click(new Point(20, 10), MouseButton.Right);
        Assert.False(h.Editor.HasBlockSelection);
        h.Editor.ToggleBold();
        Assert.True(Bold(p));
    }

    // The object picked last is the one a command is for: the inline picture clicked before it was still held.
    [AvaloniaFact]
    public void ARightClickOnATablesBorder_LetsGoOfTheInlinePicture()
    {
        var icon = Icon();
        var p = new Paragraph { Inlines = { new Run { Text = "a" }, icon } };
        var t = new TableBlock(1, 1);
        using var h = Host(p, t, P(""));
        h.Editor._selectedInline = (p, icon);
        double y = Enumerable.Range(0, 300).First(v => ReferenceEquals(t, h.Editor.TableLeftOrTopBorderAtPoint(new Point(10, v)))) + 12;
        h.Click(new Point(10, y), MouseButton.Right);
        Assert.Same(t, h.Editor._caretBlock);
        h.Editor.SetTextAlignment(TextAlignment.Center);
        Assert.NotEqual(TextAlignment.Center, p.TextAlignment);
    }

    // Moved away from with Ctrl, the block caret was still there: the text selected took no command.
    [AvaloniaTheory]
    [InlineData(Key.End, "tail")]
    [InlineData(Key.Right, "tail")]
    [InlineData(Key.Home, "word")]
    [InlineData(Key.Left, "word")]
    public void CtrlArrowsHomeAndEnd_LetGoOfTheBlockCaret(Key key, string bold)
    {
        bool after = bold == "tail";
        Paragraph p = P("word"), tail = P("tail");
        var t = new TableBlock(1, 1);
        using var h = Host(p, t, tail);
        At(h, t.Cells[0][0].Para, 0);
        h.Editor._caretBlock = t; h.Editor._caretBlockAfter = after;
        Press(h, key, Ctrl | Shift);
        Assert.Null(h.Editor._caretBlock);
        h.Editor.ToggleBold();
        Assert.Equal((bold == "word", bold == "tail"), (Bold(p), Bold(tail)));
        // Selected with a click it was let go of already.
        At(h, after ? tail : p, 2);
        h.Editor._selectedBlock = t;
        Press(h, key, Ctrl | Shift);
        Assert.False(h.Editor.HasBlockSelection);
    }

    [AvaloniaFact]
    public void FocusDocumentEnd_LetsGoOfWhatIsHeld()
    {
        var pic = Picture();
        Paragraph p = P("one"), end = P("end");
        using var h = Host(p, pic, end);
        foreach (bool caret in new[] { false, true })
        {
            At(h, p, 0);
            if (caret) h.Editor._caretBlock = pic; else h.Editor._selectedBlock = pic;
            h.Editor.FocusDocumentEnd();
            h.Editor.SetTextAlignment(caret ? TextAlignment.Right : TextAlignment.Center);
            Assert.Equal(caret ? TextAlignment.Right : TextAlignment.Center, end.TextAlignment);
        }
    }

    // A picture or table in the line went with the word against it. By a key of its own it goes alone, as with the plain key.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void CtrlBackspaceAndDelete_StopAtAnObjectInTheLine(bool table)
    {
        Paragraph Line(string text)
        {
            var p = new Paragraph();
            foreach (var part in text.Split('#').SelectMany((s, i) => i == 0 ? new[] { s } : new[] { "#", s }))
                p.Inlines.Add(part != "#" ? new Run { Text = part } : table ? new InlineTable { Table = new TableBlock(1, 1) } : Icon());
            return p;
        }
        foreach (var (line, at, key, left) in new[]
        {
            ("one two#three", 13, Key.Back, "one two#"), ("one two#", 8, Key.Back, "one two"), ("one two#three", 8, Key.Back, "one twothree"),
            ("one #two", 8, Key.Back, "one #"), ("a#  b", 4, Key.Back, "a#b"), ("a##b", 3, Key.Back, "a#b"),
            ("one#two", 0, Key.Delete, "#two"), ("one #two", 0, Key.Delete, "#two"), ("one#two", 3, Key.Delete, "onetwo"),
            ("one# two", 3, Key.Delete, "one two"), ("a##b", 1, Key.Delete, "a#b"),
        })
        {
            var p = Line(line);
            using var h = Host(p, P(""));
            At(h, p, at);
            Press(h, key, Ctrl);
            Assert.Equal(left, Text(p));
            Assert.Equal(key == Key.Back ? at - (line.Length - left.Length) : at, h.Editor._caretPosition.Offset);
            h.Editor.Undo();
            Assert.Equal(line, Text((Paragraph)h.Editor.Document!.Blocks[0]));
        }
        // What Ctrl+Shift+arrow selects is what those keys delete.
        var q = Line("one two#three");
        using var g = Host(q);
        At(g, q, 0);
        var stops = new List<int>();
        for (int i = 0; i < 4; i++) { Press(g, Key.Right, Ctrl); stops.Add(g.Editor._caretPosition.Offset); }
        for (int i = 0; i < 4; i++) { Press(g, Key.Left, Ctrl); stops.Add(g.Editor._caretPosition.Offset); }
        Assert.Equal(new[] { 4, 7, 8, 13, 8, 7, 4, 0 }, stops);
    }

    // The visible caret stands in front of the table, not in its cell.
    [AvaloniaFact]
    public void CtrlTab_WithTheBlockCaret_LeavesTheCellAlone()
    {
        var t = new TableBlock(1, 2);
        using var h = Host(P("before"), t, P(""));
        At(h, t.Cells[0][0].Para, 0);
        h.Editor._caretBlock = t; h.Editor._caretBlockAfter = false;
        Press(h, Key.Tab, Ctrl);
        Assert.Equal("", Text(t.Cells[0][0].Para));
        Assert.Null(h.Editor._caretBlock);
    }

    // Shift with an arrow moved the caret drawn beside a table or picture on and selected nothing. It selects from the text
    // that caret stands for, as it does with the text caret there.
    [AvaloniaTheory]
    [InlineData(Key.Left, false)]
    [InlineData(Key.Right, false)]
    [InlineData(Key.Up, false)]
    [InlineData(Key.Down, false)]
    [InlineData(Key.Left, true)]
    [InlineData(Key.Right, true)]
    [InlineData(Key.Up, true)]
    [InlineData(Key.Down, true)]
    public void ShiftArrows_BesideATableOrPicture_Select(Key key, bool after)
    {
        foreach (bool picture in new[] { false, true })
        {
            var t = new TableBlock(3, 2);
            foreach (var c in t.Cells.SelectMany(r => r)) ((Run)c.Para.Inlines[0]).Text = "cell";
            Block held = picture ? Picture() : t;
            Paragraph p = P("word"), tail = P("tail");
            using var h = Host(P("first"), p, held, tail, P("last"));
            At(h, after ? tail : p, after ? 0 : 4);
            Press(h, key, Shift);
            var (from, to) = (h.Editor._selectionStart, h.Editor._selectionEnd);
            Assert.NotEqual(0, from.CompareTo(to));

            // The text caret was somewhere else before, in the last cell as a rule.
            At(h, picture ? P("first") : t.Cells[2][1].Para, picture ? 0 : 4);
            h.Editor._caretBlock = held; h.Editor._caretBlockAfter = after;
            h.Render();
            Press(h, key, Shift);
            Assert.Null(h.Editor._caretBlock);
            Assert.Equal((0, 0), (from.CompareTo(h.Editor._selectionStart), to.CompareTo(h.Editor._selectionEnd)));

            // Without Shift it goes on around the table as it did.
            At(h, after ? tail : p, 0);
            h.Editor._caretBlock = held; h.Editor._caretBlockAfter = after;
            Press(h, key);
            Assert.Equal(0, h.Editor._selectionStart.CompareTo(h.Editor._selectionEnd));
        }
    }

    // It took the contents of the cell the text caret had been in, which has nothing to do with where the caret is drawn.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectAll_BesideATable_IsTheWholeDocument(bool after)
    {
        var t = new TableBlock(1, 2);
        Paragraph p = P("word"), tail = P("tail");
        using var h = Host(p, t, tail);
        At(h, t.Cells[0][1].Para, 0);
        h.Editor._caretBlock = t; h.Editor._caretBlockAfter = after;
        Press(h, Key.A, Ctrl);
        Assert.Equal((p, 0, tail, 4), (h.Editor._selectionStart.Paragraph, h.Editor._selectionStart.Offset, h.Editor._selectionEnd.Paragraph, h.Editor._selectionEnd.Offset));
        Assert.Null(h.Editor._caretBlock);
        // In a cell it still goes by stages.
        ((Run)t.Cells[0][1].Para.Inlines[0]).Text = "cell";
        At(h, t.Cells[0][1].Para, 0);
        Press(h, Key.A, Ctrl);
        Assert.Same(t.Cells[0][1].Para, h.Editor._selectionStart.Paragraph);
    }

    // ---- a paragraph the selection only ends in front of -----------------------------------------------------

    [AvaloniaFact]
    public void ShiftDownFromALinesStart_IsOneParagraph()
    {
        foreach (var (name, run) in ParagraphCommands)
        {
            Paragraph a = P("one"), b = P("two");
            if (name == "no list") a.ListType = b.ListType = ListKind.Bullet;
            using var h = Host(a, b);
            At(h, a, 0);
            Press(h, Key.Down, Shift);
            Assert.Equal((b, 0), (h.Caret.Paragraph!, h.Caret.Offset));
            string first = Json(a), second = Json(b);
            run(h.Editor);
            Assert.True(first != Json(a), name + " did nothing");
            Assert.True(second == Json(b), name);
        }
    }

    // What the toolbar and the menu show after it is what the command did.
    [AvaloniaFact]
    public void TheToolbar_ShowsTheParagraphThatIsSelected()
    {
        Paragraph a = P("one"), b = P("two");
        a.MarginTop = 20;
        using var h = Host(a, b);
        Select(h, a, 0, b, 0);
        h.Editor.SetTextAlignment(TextAlignment.Center);
        Assert.Equal(TextAlignment.Center, h.Editor.GetCaretFormat().Align);
        Assert.Equal((TextAlignment.Center, TextAlignment.Left), (a.TextAlignment, b.TextAlignment));
    }

    // Selected backwards too, and Tab still steps the paragraph in: it is not text to type over.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tab_OverAWholeParagraph_StepsItIn(bool backwards)
    {
        Paragraph a = P("one"), b = P("two");
        using var h = Host(a, b);
        if (backwards) Select(h, b, 0, a, 0); else Select(h, a, 0, b, 0);
        Press(h, Key.Tab);
        Assert.Equal("one|two", Shape(h));
        Assert.True(a.Indent > 0); Assert.Equal(0, b.Indent);
    }

    // The blank last line of a cell, or a table's empty last cell, that Select All ends at: left out, "centre" left it where it was.
    [AvaloniaFact]
    public void SelectAllInATable_TakesItsBlankLastLine()
    {
        foreach (int presses in new[] { 1, 2 })
        {
            Paragraph a = P("text"), blank = P("");
            var table = new TableBlock(1, 2);
            table.Cells[0][0].Blocks.Clear(); table.Cells[0][0].Blocks.Add(a);
            if (presses == 1) table.Cells[0][0].Blocks.Add(blank);
            else { table.Cells[0][1].Blocks.Clear(); table.Cells[0][1].Blocks.Add(blank); }
            using var h = Host(P("above"), table, P("below"));
            At(h, a, 0);
            for (int i = 0; i < presses; i++) h.Editor.SelectAll();
            h.Editor.SetTextAlignment(TextAlignment.Center);
            Assert.Equal((TextAlignment.Center, TextAlignment.Center), (a.TextAlignment, blank.TextAlignment));
            Assert.All(h.Editor.Document!.Blocks.OfType<Paragraph>(), p => Assert.Equal(TextAlignment.Left, p.TextAlignment));
        }
    }

    // Control: one letter into it, the document's blank last line, and a selection from a line's end are all of them.
    [AvaloniaFact]
    public void AParagraphTheSelectionIsIn_IsStillOneOfThem()
    {
        Paragraph a = P("one"), b = P("two"), blank = P("");
        using var h = Host(a, b, blank);
        Select(h, a, 3, b, 1); h.Editor.SetTextAlignment(TextAlignment.Center);
        Assert.Equal((TextAlignment.Center, TextAlignment.Center), (a.TextAlignment, b.TextAlignment));
        Select(h, a, 0, blank, 0); h.Editor.SetTextAlignment(TextAlignment.Right);
        Assert.All(new[] { a, b, blank }, p => Assert.Equal(TextAlignment.Right, p.TextAlignment));
    }

    // A blank line between two of text, reached and no more: neither a paragraph command nor a character format is for it.
    [AvaloniaFact]
    public void ABlankLineOnlyReached_IsLeftAsItWas()
    {
        Paragraph a = P("one"), blank = P(""), c = P("three");
        using var h = Host(a, blank, c);
        Select(h, a, 0, blank, 0);
        h.Editor.SetTextAlignment(TextAlignment.Center); h.Editor.ToggleBold();
        Assert.Equal((TextAlignment.Center, TextAlignment.Left), (a.TextAlignment, blank.TextAlignment));
        Assert.Equal((true, false), (Bold(a), Bold(blank)));
        // Control: selected past it, it is one of them.
        Select(h, a, 0, c, 2);
        h.Editor.SetTextAlignment(TextAlignment.Right); h.Editor.ToggleItalic();
        Assert.Equal((TextAlignment.Right, FontStyle.Italic), (blank.TextAlignment, ((Run)blank.Inlines[0]).FontStyle));
    }

    // ---- the space no line ends at (RTF \~) ------------------------------------------------------------------

    private static FlowDocument Rtf(string body) => RtfDocumentFormatter.Parse(@"{\rtf1\ansi " + body + "}");
    private static FlowDocument Again(FlowDocument d) => RtfDocumentFormatter.Parse(RtfDocumentFormatter.Write(d));
    private static List<Paragraph> Paragraphs(FlowDocument d) { var all = new List<Paragraph>(); TextRange.CollectParagraphs(d.Blocks, all); return all; }
    private static string Lines(FlowDocument d) => string.Join("|", Paragraphs(d).Select(Text));

    [AvaloniaFact]
    public void AFixedSpaceInRtf_StaysOne()
    {
        var doc = Rtf(@"\pard 10\~000 \u160?a\'a0b\par");
        Assert.Equal("10\u00A0000 \u00A0a\u00A0b", Lines(doc));
        Assert.Equal(Lines(doc), Lines(Again(Again(doc))));
        Assert.Equal("a\u00A0b", Rtf(@"{\header a\~b\par}\pard x\par").PageSetup!.Header!.Replace(' ', '\u00A0'));
        // In a list's marker it is no text of the item.
        var item = (Paragraph)Rtf(@"{\listtext 1.\~}\pard\ls1 one\par").Blocks[0];
        Assert.Equal((ListKind.Ordered, "one"), (item.ListType, Text(item)));
        Assert.Equal("one", Lines(Rtf(@"\pard {\*\armkn5}1.\~\tab one\par")));
    }

    [AvaloniaFact]
    public void Find_TakesAFixedSpaceForASpace()
    {
        Paragraph a = P("10\u00A0000 won"), b = P("10 000 won");
        using var h = Host(a, b);
        var ed = h.Editor;
        {
            At(h, a, 0);
            Assert.True(ed.FindNext("0 0", false)); Assert.Same(a, ed._selectionStart.Paragraph);
            Assert.Equal((1, 2), ed.GetFindMatchPosition());
            Assert.True(ed.FindNext("0 0", false)); Assert.Same(b, ed._selectionStart.Paragraph);
            Assert.True(ed.FindPrev("0 0", true)); Assert.Same(a, ed._selectionStart.Paragraph);
            // One copied from the text finds both as well.
            Assert.True(ed.FindNext("0\u00A00", false)); Assert.Same(b, ed._selectionStart.Paragraph);
            Assert.True(ed.FindNext("0\u00A00", false)); // wraps
            Assert.Equal((1, 2), ed.GetFindMatchPosition());
            Assert.True(ed.ReplaceNext("0 0", "0-0", false));
            Assert.Equal("10-000 won|10 000 won", Shape(h));
            ed.Undo();
            Assert.Equal(2, ed.ReplaceAll("10 000", "10 000", false)); // the plain one already reads so; the fixed one does not
            Assert.Equal("10 000 won|10 000 won", Shape(h));
            ed.Undo();
            Assert.Equal("10\u00A0000 won|10 000 won", Shape(h));
            Assert.Equal(2, ed.ReplaceAll("0\u00A00", "0.0", false));
            Assert.Equal("10.000 won|10.000 won", Shape(h));
        }
    }

    // ---- what RTF did not carry ------------------------------------------------------------------------------

    private static string Format(Paragraph p)
        => FormattableString.Invariant($"{Text(p)} h{p.HeadingLevel} q{(p.IsQuote ? 1 : 0)} t{p.MarginTop} b{p.MarginBottom} r{p.MarginRight} i{p.Indent} {p.ListType} {p.TextAlignment}");
    private static string Formats(FlowDocument d) => string.Join("\n", Paragraphs(d).Select(Format));

    [AvaloniaFact]
    public void Rtf_KeepsMarginsQuotesAndHeadings()
    {
        var t = new TableBlock(1, 2);
        t.Cells[0][0].Blocks.Clear();
        foreach (var p in new[]
        {
            new Paragraph { IsQuote = true, MarginTop = 7, MarginBottom = 2, MarginRight = 5, Inlines = { new Run { Text = "in a cell" } } },
            new Paragraph { HeadingLevel = 3, Inlines = { new Run { Text = "heading in it" } } }, P("plain in it"),
        }) { p.Parent = t.Cells[0][0]; t.Cells[0][0].Blocks.Add(p); }
        ((Run)t.Cells[0][1].Para.Inlines[0]).Text = "next";
        var doc = Doc(
            new Paragraph { HeadingLevel = 1, MarginTop = 24, MarginBottom = 12.4, Inlines = { new Run { Text = "heading" } } },
            P("plain"),
            new Paragraph { IsQuote = true, MarginRight = 30, Indent = 40, Inlines = { new Run { Text = "quote" } } },
            new Paragraph { IsQuote = true, HeadingLevel = 6, ListType = ListKind.Bullet, ListLevel = 1, Indent = 20, Inlines = { new Run { Text = "all of it" } } },
            P("plain again"), t, P("last"));
        var once = Again(doc);
        Assert.Equal(Formats(doc), Formats(once));
        Assert.Equal(Formats(doc), Formats(Again(once)));
    }

    // In a cell a table on a line of text is a table of its own in the file. What stands after it on the line ran together
    // with the cell's next paragraph, and two on one line were one table (found by RandomDocuments_KeepWhatRtfCarries).
    [AvaloniaFact]
    public void Rtf_ACellsTextAfterAnInlineTable_IsNotTheNextParagraphs()
    {
        static InlineTable Inner(string text) { var i = new TableBlock(1, 1); ((Run)i.Cells[0][0].Para.Inlines[0]).Text = text; return new InlineTable { Table = i }; }
        var t = new TableBlock(1, 1);
        var line = t.Cells[0][0].Para;
        line.Inlines.Clear();
        foreach (var i in new Inline[] { Inner("x"), Inner("y"), new Run { Text = "after" } }) line.Inlines.Add(i);
        t.Cells[0][0].Blocks.Add(P("next"));
        t.Cells[0][0].Blocks.Add(new Paragraph { Inlines = { Inner("z") } });
        t.Cells[0][0].Blocks.Add(new TableBlock(1, 1));
        t.Cells[0][0].Blocks.Add(P("last"));
        var doc = Doc(t);
        for (int i = 0; i < 2; i++)
        {
            doc = Again(doc);
            var blocks = doc.Blocks.OfType<TableBlock>().Single().Cells[0][0].Blocks;
            Assert.Equal(4, blocks.OfType<TableBlock>().Count());
            Assert.Equal("after,next,last", string.Join(",", blocks.OfType<Paragraph>().Select(Text).Where(s => s.Length > 0)));
        }
    }

    // The line a table ends keeps its properties to itself: the cell's next paragraph is in the same RTF paragraph.
    [AvaloniaFact]
    public void Rtf_AfterALineATableEnds_TheCellsNextParagraphHasItsOwnFormat()
    {
        var t = new TableBlock(1, 1);
        var line = new Paragraph { HeadingLevel = 2, IsQuote = true, ListType = ListKind.Bullet, Background = Brushes.Yellow, Inlines = { new Run { Text = "a" } } };
        line.Inlines.Add(new InlineTable { Table = new TableBlock(1, 1) });
        t.Cells[0][0].Blocks.Clear();
        t.Cells[0][0].Blocks.Add(line);
        t.Cells[0][0].Blocks.Add(P("next"));
        var cell = Again(Doc(t)).Blocks.OfType<TableBlock>().Single().Cells[0][0];
        var next = cell.Blocks.OfType<Paragraph>().Single(p => Text(p) == "next");
        Assert.Equal("next h0 q0 t0 b0 r0 i0 None Left", Format(next));
        Assert.Null(next.Background);
    }

    // A quote in a cell stands its bar in the cell's margin: farther out Word shows none.
    [AvaloniaFact]
    public void Rtf_AQuotesBar_IsInsideItsCell()
    {
        var t = new TableBlock(1, 1);
        t.Cells[0][0].Para.IsQuote = true;
        string rtf = RtfDocumentFormatter.Write(Doc(new Paragraph { IsQuote = true, Inlines = { new Run { Text = "q" } } }, t));
        Assert.Contains(@"\brdrw45\brsp105\brdrcf", rtf);
        Assert.Contains(@"\brdrw45\brsp40\brdrcf", rtf);
        Assert.Contains(@"\red192\green192\blue192;", rtf);
        Assert.Contains(@"\trgaph108", rtf); // that margin: Word makes none by itself
    }

    // An inline table splits its paragraph in the file; its properties are the whole paragraph's when it is put back.
    [AvaloniaFact]
    public void Rtf_KeepsThemRoundAnInlineTable()
    {
        var host = new Paragraph { IsQuote = true, HeadingLevel = 2, MarginTop = 9, MarginBottom = 3, MarginRight = 6, Inlines = { new Run { Text = "a" } } };
        host.Inlines.Add(new InlineTable { Table = new TableBlock(1, 1), Parent = host });
        host.Inlines.Add(new Run { Text = "b" });
        var doc = Doc(host, P("after"));
        Assert.Equal(Formats(doc), Formats(Again(doc)));
        Assert.Equal(Formats(doc), Formats(Again(Again(doc))));
        Assert.Equal(3, RtfDocumentFormatter.Write(doc).Split(@"\outlinelevel1").Length); // said on both sides of it, for other readers
    }

    [AvaloniaFact]
    public void Rtf_KeepsRowHeightsAndTheTablesIndent()
    {
        var inner = new TableBlock(2, 1) { Indent = 12, RowHeights = { 0, 44 } };
        var t = new TableBlock(3, 2) { Indent = 40, RowHeights = { 60, 0, 33.4 }, ColumnWidths = { [0] = 150, [1] = 90 } };
        inner.Parent = t.Cells[1][1];
        t.Cells[1][1].Blocks.Add(inner);
        t.SetSpan(0, 0, 2, 1); t.SetSpan(1, 0, 1, 2);
        var doc = Doc(t, P(""), new TableBlock(1, 1));
        for (int i = 0; i < 2; i++)
        {
            doc = Again(doc);
            var tables = doc.Blocks.OfType<TableBlock>().ToList();
            Assert.Equal((40.0, "150,90"), (tables[0].Indent, string.Join(",", tables[0].ColumnWidths)));
            Assert.Equal(new[] { 60, 0, 33.4 }, tables[0].RowHeights);
            Assert.Equal((2, 2), (tables[0].ColSpans[0][0], tables[0].RowSpans[1][0]));
            var nested = tables[0].Cells[1][1].Blocks.OfType<TableBlock>().Single();
            Assert.Equal((12.0, "0,44"), (nested.Indent, string.Join(",", nested.RowHeights)));
            Assert.Equal((0.0, 0), (tables[1].Indent, tables[1].RowHeights.Count)); // Control: what has neither gains neither
        }
    }

    // As Word writes them: said once and holding until \pard, a heading by its outline level, a row that begins left of the
    // text, "exactly" as a negative height, and a border that is no quote.
    [AvaloniaFact]
    public void Rtf_ReadsWordsOwn()
    {
        var doc = Rtf(@"{\stylesheet{\ql\sa160 Normal;}{\s1\outlinelevel0 heading 1;}}"
            + @"\pard\plain \s1\ql \li0\ri0\sb240\sa0\outlinelevel0 {\fs32 Title\par}\pard\plain \ql\sa160 one\par two\par"
            + @"\pard \brdrl\brdrs\brdrw15\brsp80 \ri-720\sb-20 bordered\par \pard\outlinelevel9 body\par \pard\outlinelevel7 deep\par"
            + @"\trowd\trgaph108\trrh-600\trleft-108\cellx2000\pard\intbl a\cell\row \trowd\trrh300\trleft-108\cellx2000\pard\intbl b\cell\row \trowd\trleft-108\cellx2000\pard\intbl c\cell\row \pard end\par");
        Assert.Equal(@"Title h1 q0 t16 b0 r0 i0 None Left
one h0 q0 t0 b10.666666666666666 r0 i0 None Left
two h0 q0 t0 b10.666666666666666 r0 i0 None Left
bordered h0 q0 t0 b0 r0 i0 None Left
body h0 q0 t0 b0 r0 i0 None Left
deep h0 q0 t0 b0 r0 i0 None Left".ReplaceLineEndings("\n"), string.Join("\n", doc.Blocks.OfType<Paragraph>().Take(6).Select(Format)));
        var t = doc.Blocks.OfType<TableBlock>().Single();
        Assert.Equal((0.0, "40,20,0", 2108 / 15.0), (t.Indent, string.Join(",", t.RowHeights), t.ColumnWidths[0])); // as wide as from its own left edge
        Assert.Equal(16, doc.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().Single().FontSize);
    }

    // Word gives a paragraph's formatting up with the group it was given in (asked of Word itself, 2026-12-25). It held on
    // until \pard: the text after a heading in a group of its own was a heading.
    [AvaloniaFact]
    public void Rtf_AGroupsParagraphFormat_EndsWithIt()
    {
        Assert.Equal(@"Title h1 q0 t16 b0 r0 i0 None Center
Body h0 q0 t0 b0 r0 i0 None Left".ReplaceLineEndings("\n"), Formats(Rtf(@"{\pard\qc\outlinelevel0\sb240 Title\par}Body\par")));
        Assert.Equal(@"one h0 q0 t0 b8 r0 i0 None Center
two h0 q0 t0 b0 r0 i0 None Right
three h0 q0 t0 b8 r0 i0 None Center".ReplaceLineEndings("\n"), Formats(Rtf(@"\pard\qc\sa120 one\par{\pard\qr two\par}three\par")));
        Assert.Equal(@"item h0 q0 t0 b0 r0 i0 Bullet Left
Body h0 q0 t0 b0 r0 i0 None Left".ReplaceLineEndings("\n"), Formats(Rtf(@"{\pard{\*\pn\pnlvlblt{\pntxtb\'b7}}item\par}Body\par")));
        // Control: a group with no paragraph's end in it leaves the paragraph what it said, and so does one it only runs through.
        Assert.Equal("one two h0 q0 t0 b0 r0 i0 None Center", Formats(Rtf(@"\pard{\qc one} two\par")));
        Assert.Equal(@"one h0 q0 t8 b0 r0 i0 None Center
two h0 q0 t8 b0 r0 i0 None Center".ReplaceLineEndings("\n"), Formats(Rtf(@"\pard\qc\sb120 {\b one\par two}\par")));
    }

    // Word's "List Paragraph": every item has the space after it, and the words that take it away between two of them.
    // Read without those, a list pasted from Word stood apart, and was saved so.
    [AvaloniaFact]
    public void Rtf_WordsListItems_StandCloseTogether()
    {
        const string Item = @"\pard\plain \ltrpar\s30\ql \fi-440\li1160\ri0\sa160\nowidctlpar\wrapdefault\faauto\ls2\adjustright\rin0\lin1160\itap0\contextualspace ";
        const string Body = @"\pard\plain \ltrpar\ql \li0\ri0\sa160 ";
        string Gaps(string body) => string.Join(" ", Paragraphs(Rtf(body)).Select(p => FormattableString.Invariant($"{Text(p)}:{p.MarginTop:0.#}/{p.MarginBottom:0.#}")));
        Assert.Equal("n:0/10.7 1:0/0 2:0/0 3:0/10.7 after:0/10.7", Gaps($@"{Body}n\par {Item}1\par 2\par {Item}3\par {Body}after\par"));
        // Of one style only, and only the side that says so.
        Assert.Equal("a:0/10.7 b:0/10.7", Gaps(@"\pard\s30\sa160\contextualspace a\par \pard\s31\sa160\contextualspace b\par"));
        Assert.Equal("a:0/10.7 b:0/10.7", Gaps(@"\pard\sa160 a\par \pard\sb80\sa160\contextualspace b\par"));
        Assert.Equal("a:0/10.7 b:5.3/10.7", Gaps(@"\pard\sa160 a\par \pard\sb80\sa160\contextualspace0 b\par"));
        // In a cell too, and not across a table.
        Assert.Equal("1:0/0 2:0/10.7 3:0/10.7", Gaps($@"\trowd\cellx3000{Item}\intbl 1\par 2\cell\row {Item}3\par"));
    }

    // A header's or a skipped group's are not the body's.
    [AvaloniaFact]
    public void Rtf_AHeadersMargins_AreNotTheBodys()
    {
        var doc = Rtf(@"\pard {\header\pard\ri300\sb300\sa300\outlinelevel0{\*\arquote} top\par}one{\*\foo\ri300\sb300\sa300\outlinelevel0} two\par");
        Assert.Equal("one two h0 q0 t0 b0 r0 i0 None Left", Formats(doc));
    }

    // Opened in the editor, a heading looks as the file says: the text its author un-bolded was made bold again.
    [AvaloniaFact]
    public void AHeadingFromRtf_IsNotMadeOver()
    {
        var doc = Doc(new Paragraph { HeadingLevel = 1, Inlines = { new Run { Text = "thin", FontSize = 10 } } }, new Paragraph { HeadingLevel = 2, Inlines = { HeadingStyle.EmptyRun(2) } });
        doc.HeadingFormatsApplied = true;
        using var h = InteractionHost.Create(new RichEditor { Document = Again(doc) }, 800, 700);
        var ed = h.Editor;
        {
            var p = (Paragraph)ed.Document!.Blocks[0];
            Assert.Equal((1, 10.0, false), (p.HeadingLevel, ((Run)p.Inlines[0]).FontSize, Bold(p)));
            var blank = (Paragraph)ed.Document.Blocks[1];
            Assert.Equal((2, 16.0, true), (blank.HeadingLevel, ((Run)blank.Inlines[0]).FontSize, Bold(blank))); // what is typed there is a heading's
        }
    }

    // A host's model need not hold a number, nor a sensible one.
    [AvaloniaTheory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-50.0)]
    [InlineData(1e300)]
    public void Rtf_WritesNoLengthThatIsNone(double v)
    {
        var t = new TableBlock(1, 1) { Indent = v, RowHeights = { v } };
        var doc = Doc(new Paragraph { MarginTop = v, MarginBottom = v, MarginRight = v, Indent = v, Inlines = { new Run { Text = "x" } } }, t, P("end"));
        string rtf = RtfDocumentFormatter.Write(doc);
        Assert.DoesNotContain("-2147483648", rtf); Assert.DoesNotContain("NaN", rtf);
        var back = RtfDocumentFormatter.Parse(rtf);
        var p = (Paragraph)back.Blocks[0];
        Assert.All(new[] { p.MarginTop, p.MarginBottom, p.MarginRight, p.Indent, back.Blocks.OfType<TableBlock>().Single().Indent }, x => Assert.True(v > 0 ? x > 1e6 : x == 0));
        Assert.Equal("x|end", string.Join("|", back.Blocks.OfType<Paragraph>().Select(Text)));
        Assert.Equal(100, back.Blocks.OfType<TableBlock>().Single().ColumnWidths[0]);
    }

    // As the WinUI control writes it: a table that opens its line, and two side by side. It went to the paragraph before.
    [AvaloniaFact]
    public void Rtf_ATableThatOpensItsLine_StaysOnIt()
    {
        const string T = @"\pard\trowd\cellx1500\pard\intbl\itap1\ql c\cell\trowd\cellx1500\row \pard\plain ";
        string Shape(string body) => string.Join("|", Rtf(body).Blocks.Select(b => b is Paragraph p ? Text(p) + (p.TextAlignment == TextAlignment.Center ? "^" : "") : b.GetType().Name));
        Assert.Equal("one|#two^|end", Shape(@"\pard one\par \pard\qc{\*\arinline1}" + T + @"\pard\qc two\par\pard end\par"));
        Assert.Equal("one|##two^|end", Shape(@"\pard one\par \pard\qc{\*\arinline1}" + T + @"\pard\qc{\*\arinline1}" + T + @"\pard\qc two\par\pard end\par"));
        Assert.Equal("one##two|end", Shape(@"\pard one\par {\*\arinline0}" + T + @"\pard{\*\arinline1}" + T + @"\pard two\par\pard end\par"));
        Assert.Equal("TableBlock|#", Shape(T + @"\pard{\*\arinline1}" + T + @"\pard\par").Replace("Paragraph", ""));
    }

    // The blank last line of a cell too: what is typed there is a heading's.
    [AvaloniaFact]
    public void Rtf_ACellsBlankHeading_KeepsItsLook()
    {
        var t = new TableBlock(1, 1);
        t.Cells[0][0].Blocks.Clear();
        t.Cells[0][0].Blocks.Add(new Paragraph { HeadingLevel = 2, Inlines = { HeadingStyle.EmptyRun(2) } });
        using var h = InteractionHost.Create(new RichEditor { Document = Again(Doc(t, P("x"))) }, 800, 700);
        var p = h.Editor.Document!.Blocks.OfType<TableBlock>().Single().Cells[0][0].Para;
        At(h, p, 0);
        h.Type("a");
        Assert.Equal((2, 16.0, true), (p.HeadingLevel, ((Run)p.Inlines[0]).FontSize, Bold(p)));
    }

    // A file or a clipboard fragment may end inside its last paragraph: the document's own group closing is not the end of
    // that paragraph's format.
    [AvaloniaFact]
    public void Rtf_TheLastParagraphWithoutItsMark_KeepsItsFormat()
    {
        var last = (Paragraph)RtfDocumentFormatter.Parse(@"{\rtf1\ansi\pard\ql A\par\pard\qc\li720\sb300\outlinelevel0 B}").Blocks[^1];
        Assert.Equal(("B", TextAlignment.Center, 48.0, 20.0, 1), (Text(last), last.TextAlignment, last.Indent, last.MarginTop, last.HeadingLevel));
        // Its own group's is: what goes on after it is as it was before.
        var own = (Paragraph)RtfDocumentFormatter.Parse(@"{\rtf1\ansi\pard{\pard\qc A\par}B}").Blocks[^1];
        Assert.Equal(("B", false), (Text(own), own.TextAlignment == TextAlignment.Center));
    }

    // A note is read by itself: its last paragraph took the format of the body's where the note's group closed.
    [AvaloniaFact]
    public void Rtf_ANotesFormat_IsItsOwn()
    {
        var doc = Rtf(@"\pard one\par\pard\qc\sb300 two{\footnote\pard\qr\sa120 note} more\par");
        Assert.Equal("one h0 q0 t0 b0 r0 i0 None Left\ntwo more h0 q0 t20 b0 r0 i0 None Center\nnote h0 q0 t0 b8 r0 i0 None Right", Formats(doc));
    }
}
