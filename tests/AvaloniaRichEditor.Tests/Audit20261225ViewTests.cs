using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of 2026-12-25, the parts around the editor: toolbar, view, find bar, menu, clipboard.
// What each test states was wrong when it was written.
// The rows marked "control" were right all along.
// The clipboard here is the headless platform's own, not the machine's.
public class Audit20261225ViewTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };

    private static FlowDocument Doc(params Block[] blocks)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in blocks) d.Blocks.Add(b);
        return d;
    }

    private static ImageBlock Picture()
    {
        var img = new ImageBlock { Width = 100, Height = 80 };
        img.SetImageData(Png, "image/png");
        return img;
    }

    private static void Frames(InteractionHost h)
    {
        for (int i = 0; i < 4; i++)
        {
            h.Pump();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static Point InTheFirstCell(RichEditor ed, TableBlock t)
    {
        for (double y = 2; y < 300; y += 3)
            if (ed.GetBlockAtPoint(new Point(30, y)) == t) return new Point(30, y + 10);
        throw new InvalidOperationException("no table");
    }

    private static MenuItem Item(ContextMenu menu, params string[] path)
    {
        var items = ((System.Collections.IEnumerable)menu.ItemsSource!).Cast<object?>();
        MenuItem? found = null;
        foreach (var name in path)
        {
            found = items.OfType<MenuItem>().First(x => x.Header!.ToString() == name);
            items = ((System.Collections.IEnumerable)(found.ItemsSource ?? found.Items)).Cast<object?>();
        }
        return found!;
    }

    // The whole table (Ctrl+A in a cell, its border, a viewer's right-click) went out as plain text one cell per line; the
    // same cells dragged over go out with tabs.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATableCopiedWhole_KeepsItsRowsInPlainText(bool viewer)
    {
        var t = new TableBlock(2, 3);
        for (int r = 0; r < 2; r++)
            for (int c = 0; c < 3; c++) ((Run)t.Cells[r][c].Para.Inlines[0]).Text = $"{r}{c}";
        var ed = new RichEditor { Document = Doc(P("a"), t, P("b")), IsReadOnly = viewer };
        using var h = InteractionHost.Create(ed);
        Frames(h);
        var at = InTheFirstCell(ed, t);
        if (viewer) h.Click(at, MouseButton.Right);
        else
        {
            h.Click(at);
            h.Key(Key.A, RawInputModifiers.Control); // the cell
            h.Key(Key.A, RawInputModifiers.Control); // the table
        }
        Frames(h);
        await ed.CopyAsync();
        var text = (await h.Window.Clipboard!.TryGetTextAsync())!.Replace("\r\n", "\n");
        Assert.Equal("00\t01\t02\n10\t11\t12", text);
    }

    // A table inside a cell keeps its words there too.
    [AvaloniaFact]
    public async Task ATableCopiedWhole_KeepsTheWordsOfATableInACell()
    {
        var t = new TableBlock(1, 2);
        ((Run)t.Cells[0][0].Para.Inlines[0]).Text = "out";
        var inner = new TableBlock(1, 1);
        ((Run)inner.Cells[0][0].Para.Inlines[0]).Text = "in";
        t.Cells[0][0].Blocks.Add(inner);
        ((Run)t.Cells[0][1].Para.Inlines[0]).Text = "next";
        var ed = new RichEditor { Document = Doc(P("a"), t, P("b")) };
        using var h = InteractionHost.Create(ed);
        Frames(h);
        h.Editor._selectedBlock = t;
        await ed.CopyAsync();
        Assert.Matches("^out in ?\tnext$", await h.Window.Clipboard!.TryGetTextAsync()); // the blank line under the inner table
    }

    [AvaloniaTheory]
    [InlineData(true)] // control: Ctrl+V lets go of the picture
    [InlineData(false)]
    public async Task APasteWithAPictureSelected_LetsGoOfThePicture(bool byKey)
    {
        var pic = Picture();
        var ed = new RichEditor { Document = Doc(P("a"), pic, P("b")) };
        using var h = InteractionHost.Create(ed);
        ed.FocusDocumentEnd(); // a caret there: with none, nothing is pasted at all (below)
        Frames(h);
        await h.Window.Clipboard!.SetTextAsync("NEW");
        h.Click(new Point(40, 60));
        Assert.Same(pic, h.SelectedBlock);
        if (byKey) h.Key(Key.V, RawInputModifiers.Control);
        else await ed.PasteAsync(); // as the menu's Paste does
        for (int i = 0; i < 5; i++) { await Task.Yield(); Frames(h); }
        Assert.Contains("NEW", ed.ToJson());
        ed.Focus();
        h.Key(Key.Back);
        Assert.Contains(pic, ed.Document!.Blocks);
    }

    // Cells pasted over the cell the held picture is in: the picture went, and stayed held.
    [AvaloniaFact]
    public async Task CellsPastedWithAPictureInACellSelected_LetGoOfThePicture()
    {
        var pic = Picture();
        var t = new TableBlock(2, 2);
        t.Cells[0][0].Blocks.Add(pic);
        t.Cells[0][0].Blocks.Add(P(""));
        var ed = new RichEditor { Document = Doc(P("a"), t, P("b")) };
        using var h = InteractionHost.Create(ed);
        Frames(h);
        await h.Window.Clipboard!.SetTextAsync("1\t2\n3\t4");
        ed.PlaceCaretAt(t.Cells[0][0].Para, 0);
        ed._selectedBlock = pic;
        await ed.PasteAsync();
        Assert.DoesNotContain(pic, t.Cells[0][0].Blocks);
        Assert.False(ed.HasBlockSelection);
    }

    // A caret nobody has placed yet: the paste put nothing in and left an undo step and IsModified.
    [AvaloniaFact]
    public async Task PastingIntoAnEditorNobodyClicked_PastesOrLeavesNoTrace()
    {
        var ed = new RichEditor { Document = Doc(P("hello")) };
        using var h = InteractionHost.Create(ed);
        await h.Window.Clipboard!.SetTextAsync("NEW");
        var before = ed.ToJson();
        await ed.PasteAsync();
        Frames(h);
        bool changed = ed.ToJson() != before;
        Assert.Equal((changed, changed), (ed.CanUndo, ed.IsModified));
    }

    [AvaloniaFact]
    public void CommandsOnAnEditorNobodyClicked_DoSomething()
    {
        var idle = new List<string>();
        foreach (var (name, act) in new (string, Action<RichEditor>)[]
                 {
                     ("InsertHtml (control)", e => e.InsertHtml("<p>q</p>")), ("SetHeading", e => e.SetHeading(1)),
                     ("ToggleBullet", e => e.ToggleBullet()), ("ToggleQuote", e => e.ToggleQuote()),
                     ("SetTextAlignment", e => e.SetTextAlignment(TextAlignment.Center)), ("SetLineSpacing", e => e.SetLineSpacing(2)),
                     ("Indent", e => e.Indent(20)), ("SetListStyle", e => e.SetListStyle(ListMarkerStyle.Decimal)), // with a caret at the very start:
                     ("ToggleBold", e => { e.ToggleBold(); e.InsertText("x"); if (!e.ToHtml().Contains("bold")) e.Undo(); }), // the text typed next
                     ("the link dialog", e => e.ApplyHyperlinkFromDialog("https://a.b/", null)),
                 })
        {
            var ed = new RichEditor { Document = Doc(P("hello world")) };
            var before = ed.ToJson();
            act(ed);
            if (ed.ToJson() == before) idle.Add(name);
        }
        Assert.Empty(idle);
    }

    // The start of the document is where they work, so what stands there counts as it does for a caret put there.
    [AvaloniaFact]
    public void CommandsOnAnEditorNobodyClicked_GoByWhatStandsAtTheStart()
    {
        static Run First(RichEditor e) => ((Paragraph)e.Document!.Blocks[0]).Inlines.OfType<Run>().First();
        static RichEditor With(params Run[] runs)
        {
            var p = new Paragraph();
            foreach (var r in runs) p.Inlines.Add(r);
            return new RichEditor { Document = Doc(p) };
        }

        var size = With(new Run { Text = "hello world" });
        size.SetFontSize(33);
        Assert.Equal((33.0, "hello"), (First(size).FontSize, First(size).Text));

        var bold = With(new Run { Text = "hello", FontWeight = FontWeight.Bold });
        bold.ToggleBold();
        Assert.Equal(FontWeight.Normal, First(bold).FontWeight);

        const string uri = "https://a.b/";
        var link = With(new Run { Text = "hello ", NavigateUri = uri }, new Run { Text = "world", NavigateUri = uri, FontWeight = FontWeight.Bold });
        link.SetHyperlink(null); // the whole link, not the word
        Assert.All(((Paragraph)link.Document!.Blocks[0]).Inlines.OfType<Run>(), r => Assert.Null(r.NavigateUri));

        var blank = With(new Run { Text = "" });
        blank.ApplyHyperlinkFromDialog(uri, null); // the address is the link's text
        Assert.Contains(((Paragraph)blank.Document!.Blocks[0]).Inlines.OfType<Run>(), r => r is { Text: uri, NavigateUri: uri });
    }

    [AvaloniaTheory]
    [InlineData("size")]
    [InlineData("cell alignment")]
    public void AnEditFromTheRightClickMenu_TurnsTheToolbarsUndoOn(string what)
    {
        RichEditorLocalization.Language = "en";
        var t = new TableBlock(2, 2);
        var ed = new RichEditor { Document = Doc(P("a"), what == "size" ? Picture() : t, P("b")) };
        var (h, toolbar) = InteractionHost.CreateWithToolbar(ed);
        using (h)
        {
            Frames(h);
            h.Click(what == "size" ? new Point(40, 60) : InTheFirstCell(ed, t), MouseButton.Right);
            Frames(h);
            var item = what == "size" ? Item(ed._openContextMenu!, "Size", "1/2 Size")
                : Item(ed._openContextMenu!, "Table", "Cell Vertical Alignment", "Middle");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Frames(h);
            Assert.True(ed.CanUndo);
            Assert.True(toolbar._undoBtn!.IsEnabled);
        }
    }

    // The rest of that menu, by the methods its items call.
    [AvaloniaTheory]
    [InlineData("original size")]
    [InlineData("another picture")]
    [InlineData("inline size")]
    [InlineData("inline original size")]
    [InlineData("cell background")]
    public void TheOtherEditsOfTheRightClickMenu_TurnTheToolbarsUndoOn(string what)
    {
        var t = new TableBlock(2, 2);
        var picture = Picture();
        var icon = new InlineImage { Width = 20, Height = 20 };
        icon.SetImageData(Png, "image/png");
        var ed = new RichEditor { Document = Doc(new Paragraph { Inlines = { new Run { Text = "a" }, icon } }, picture, t, P("b")) };
        var (h, toolbar) = InteractionHost.CreateWithToolbar(ed);
        using (h)
        {
            Frames(h);
            Assert.False(toolbar._undoBtn!.IsEnabled);
            switch (what)
            {
                case "original size": ed.ResetImageSize(picture); break;
                case "another picture": ed.ReplacePicture(picture, null, Png); break;
                case "inline size": ed.ScaleInlineImageSize(icon, 2); break;
                case "inline original size": ed.ResetInlineImageSize(icon); break;
                default:
                    t.Cells[0][0].Background = Brushes.Red;
                    var panel = (StackPanel)((Control[])ed.BuildCellBackgroundSub(t, 0, 0).ItemsSource!)[0];
                    panel.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    break;
            }
            Frames(h);
            Assert.True(ed.CanUndo);
            Assert.True(toolbar._undoBtn!.IsEnabled);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)] // control: F3 in the find box
    [InlineData(true)]
    public void TheFindBarsCounter_FollowsF3(bool inTheEditor)
    {
        var view = new RichEditorView();
        using var h = InteractionHost.CreateWithView(view);
        view.Editor.Document = Doc(P("aa bb aa"), P("cc aa"));
        Frames(h);
        view.Editor.Focus();
        h.Key(Key.Home, RawInputModifiers.Control);
        view.ShowFindBar(false);
        Frames(h);
        view.FindBar._findBox!.Text = "aa";
        Frames(h);
        view.FindBar._findBox.Focus();
        h.Key(Key.Enter);
        Frames(h);
        if (inTheEditor) view.Editor.Focus();
        h.Key(Key.F3);
        Frames(h);
        Assert.Equal((2, 3), view.Editor.GetFindMatchPosition());
        Assert.Contains(view.FindBar._findBarHost.GetVisualDescendantsOfText(), s => s == "2/3");
    }

    [AvaloniaFact]
    public void TurningTheBuiltInFindBarOff_ClosesIt()
    {
        var view = new RichEditorView();
        using var h = InteractionHost.CreateWithView(view);
        view.ShowFindBar(false);
        Frames(h);
        Assert.True(view.FindBar._findBarHost.IsVisible);
        view.ShowBuiltInFindBar = false;
        Frames(h);
        Assert.False(view.FindBar._findBarHost.IsVisible);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ToolbarNeverShown(RichEditor ed) => new(new RichEditorToolbar { Target = ed });

    [AvaloniaFact]
    public void AToolbarNeverShown_IsLetGoOf()
    {
        var ed = new RichEditor { Document = Doc(P("a")) };
        var toolbar = ToolbarNeverShown(ed);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Dispatcher.UIThread.RunJobs();
        }
        Assert.False(toolbar.IsAlive);
        GC.KeepAlive(ed);
    }

    [AvaloniaFact]
    public void InsertingEmptyHtml_IsNotAnEdit()
    {
        var ed = new RichEditor { Document = Doc(P("a")) };
        using var h = InteractionHost.Create(ed);
        ed.FocusDocumentEnd();
        ed.MarkSaved(); // a document given to the editor counts as modified
        var before = ed.ToJson();
        ed.InsertHtml("<p></p>");
        Assert.Equal(before, ed.ToJson());
        Assert.False(ed.CanUndo || ed.IsModified);
    }

    [AvaloniaFact]
    public void ANewDefaultFontSize_ReachesTheToolbar()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "a", FontSize = 0 } } }; // no size of its own
        var ed = new RichEditor { Document = Doc(p), DefaultFontSize = 11 };
        var (h, toolbar) = InteractionHost.CreateWithToolbar(ed);
        using (h)
        {
            ed.FocusDocumentEnd();
            Frames(h);
            string Box() => (toolbar._sizeCombo!.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? $"{toolbar._sizeCombo.SelectedItem}";
            ed.DefaultFontSize = 18;
            Frames(h);
            var atOnce = Box();
            h.Key(Key.Home); // any caret move reports
            Frames(h);
            Assert.Equal(Box(), atOnce);
        }
    }

    [AvaloniaTheory]
    [InlineData(10)]
    [InlineData(0)] // no limit
    public void ARaisedPictureLimit_ClearsTheWarningAtOnce(int limit)
    {
        var view = new RichEditorView();
        using var h = InteractionHost.CreateWithView(view);
        view.Editor.MaxRecommendedImages = 1;
        view.Editor.InsertHtml("<p>q</p>");
        view.Editor.InsertImageBytes(Png);
        view.Editor.InsertImageBytes(Png);
        Frames(h);
        string Warning() => ((TextBlock)typeof(RichEditorView).GetField("_limitInfo",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!).Text ?? "";
        Assert.NotEqual("", Warning());
        view.Editor.MaxRecommendedImages = limit;
        Frames(h);
        Assert.Equal("", Warning());
    }
}

file static class VisualText
{
    public static IEnumerable<string> GetVisualDescendantsOfText(this Avalonia.Visual v)
        => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v).OfType<TextBlock>().Select(t => t.Text ?? "");
}
