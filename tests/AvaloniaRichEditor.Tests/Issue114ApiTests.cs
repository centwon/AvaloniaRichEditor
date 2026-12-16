using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Issue #114: public SelectAll / DeleteSelection, HyperlinkClicked + Alt/Shift click into links,
// Run.Tag host marker, and ParseInline preserving surrounding formatting on separator spaces.
public class Issue114ApiTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static Paragraph Para(string text) => TestHelpers.Para(new Run { Text = text });

    private static void Select(RichEditor ed, Paragraph p, int from, int to)
    {
        typeof(RichEditor).GetField("_selectionStart", NP)!.SetValue(ed, new TextPointer(p, from));
        typeof(RichEditor).GetField("_selectionEnd", NP)!.SetValue(ed, new TextPointer(p, to));
        typeof(RichEditor).GetField("_caretPosition", NP)!.SetValue(ed, new TextPointer(p, to));
    }

    private static Point DocPointOnLink(RichEditor ed)
    {
        for (double y = 0; y < 300; y += 2)
            for (double x = 0; x < 400; x += 2)
                if (ed.GetHyperlinkAt(ed.MapDocToView(new Point(x, y))) != null)
                    return new Point(x + 4, y + 4);
        throw new Xunit.Sdk.XunitException("no link found");
    }

    // ---- 1. Public SelectAll() and DeleteSelection() ----

    [AvaloniaFact]
    public void SelectAll_SelectsWholeDocument_NotifiesSelectionChanged_AndWorksInReadOnly()
    {
        var p1 = Para("first line");
        var p2 = Para("second line");
        var ed = new RichEditor { Document = TestHelpers.Doc(p1, p2), IsReadOnly = true };
        using var host = InteractionHost.Create(ed);

        int selectionEvents = 0;
        ed.SelectionChanged += (_, _) => selectionEvents++;
        Select(ed, p1, 0, 0);

        ed.SelectAll();
        host.Render();
        host.Pump();

        Assert.True(ed.HasSelection);
        Assert.Equal("first line\nsecond line", host.SelectedText);
        Assert.True(selectionEvents > 0);
    }

    [AvaloniaFact]
    public void SelectAll_InsideTable_ExpandsInStages_LikeCtrlA()
    {
        var tb = new TableBlock(1, 2);
        tb.Cells[0][0].Para.Inlines.Clear();
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "A" });
        tb.Cells[0][1].Para.Inlines.Clear();
        tb.Cells[0][1].Para.Inlines.Add(new Run { Text = "B" });
        var pBefore = Para("top");
        var ed = new RichEditor { Document = TestHelpers.Doc(pBefore, tb) };
        using var host = InteractionHost.Create(ed);

        Select(ed, tb.Cells[0][0].Para, 0, 0);

        ed.SelectAll(); // stage 1: cell
        Assert.Equal("A", host.SelectedText);

        ed.SelectAll(); // stage 2: whole table
        Assert.Equal("A\nB", host.SelectedText);

        ed.SelectAll(); // stage 3: whole document
        Assert.Contains("top", host.SelectedText);
        Assert.Contains("A", host.SelectedText);
        Assert.Contains("B", host.SelectedText);
    }

    [AvaloniaFact]
    public void SelectAll_ClearsObjectSelection()
    {
        var img = new ImageBlock { Width = 40, Height = 40 };
        var p = Para("hello");
        var ed = new RichEditor { Document = TestHelpers.Doc(p, img) };
        using var host = InteractionHost.Create(ed);
        host.Select(img);
        Assert.True(ed.HasBlockSelection);

        ed.SelectAll();

        Assert.False(ed.HasBlockSelection);
        Assert.True(ed.HasSelection);
        Assert.Equal("hello\n", host.SelectedText);
    }

    [AvaloniaFact]
    public void DeleteSelection_RemovesSelectedText_InOneUndoStep()
    {
        var p = Para("hello world");
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 5, 11);

        ed.DeleteSelection();

        Assert.Equal("hello", ed.GetPlainText());
        Assert.False(ed.HasSelection);
        Assert.True(ed.CanUndo);

        ed.Undo();
        Assert.Equal("hello world", ed.GetPlainText());
    }

    [AvaloniaFact]
    public void DeleteSelection_WithNoSelection_DoesNothing_AndPushesNoUndo()
    {
        var p = Para("keep me");
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        ed.MarkSaved();
        Select(ed, p, 2, 2);

        ed.DeleteSelection();

        Assert.Equal("keep me", ed.GetPlainText());
        Assert.False(ed.CanUndo);
        Assert.False(ed.IsModified);
    }

    [AvaloniaFact]
    public void DeleteSelection_WhenReadOnly_DoesNothing()
    {
        var p = Para("readonly text");
        var ed = new RichEditor { Document = TestHelpers.Doc(p), IsReadOnly = true };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 0, 8);

        ed.DeleteSelection();

        Assert.Equal("readonly text", ed.GetPlainText());
    }

    [AvaloniaFact]
    public void DeleteSelection_RemovesSelectedBlockImage_InlineImage_AndTableObject()
    {
        var img = new ImageBlock { Width = 40, Height = 40 };
        var inlineImg = new InlineImage { Width = 20, Height = 20 };
        var tb = new TableBlock(1, 2);
        var p = TestHelpers.Para(new Run { Text = "a" }, inlineImg, new Run { Text = "b" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p, img, tb) };
        using var host = InteractionHost.Create(ed);

        // Selected block image
        host.Select(img);
        ed.DeleteSelection();
        Assert.DoesNotContain(img, ed.Document!.Blocks);
        Assert.False(ed.HasBlockSelection);
        ed.Undo();
        Assert.Contains(ed.Document!.Blocks, b => b is ImageBlock);

        // Selected inline image
        var curPara = ed.Document!.Blocks.OfType<Paragraph>().First();
        var curInlineImg = curPara.Inlines.OfType<InlineImage>().Single();
        typeof(RichEditor).GetField("_selectedInline", NP)!.SetValue(ed, (curPara, curInlineImg));
        ed.DeleteSelection();
        Assert.Empty(curPara.Inlines.OfType<InlineImage>());
        ed.Undo();
        Assert.Single(ed.Document!.Blocks.OfType<Paragraph>().First().Inlines.OfType<InlineImage>());

        // Selected table object
        var curTb = ed.Document!.Blocks.OfType<TableBlock>().Single();
        host.Select(curTb);
        ed.DeleteSelection();
        Assert.Empty(ed.Document!.Blocks.OfType<TableBlock>());
    }

    [AvaloniaFact]
    public void DeleteSelection_OnCellBlock_EmptiesCells_LeavingTableIntact()
    {
        var tb = new TableBlock(1, 2);
        tb.Cells[0][0].Para.Inlines.Clear();
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "one" });
        tb.Cells[0][1].Para.Inlines.Clear();
        tb.Cells[0][1].Para.Inlines.Add(new Run { Text = "two" });
        var ed = new RichEditor { Document = TestHelpers.Doc(tb) };
        using var host = InteractionHost.Create(ed);

        typeof(RichEditor).GetField("_selectionStart", NP)!.SetValue(ed, new TextPointer(tb.Cells[0][0].Para, 0));
        typeof(RichEditor).GetField("_selectionEnd", NP)!.SetValue(ed, new TextPointer(tb.Cells[0][1].Para, 3));
        typeof(RichEditor).GetField("_caretPosition", NP)!.SetValue(ed, new TextPointer(tb.Cells[0][1].Para, 3));

        ed.DeleteSelection();

        Assert.Single(ed.Document!.Blocks.OfType<TableBlock>());
        Assert.Equal("", string.Concat(tb.Cells[0][0].Para.Inlines.OfType<Run>().Select(r => r.Text)));
        Assert.Equal("", string.Concat(tb.Cells[0][1].Para.Inlines.OfType<Run>().Select(r => r.Text)));
    }

    // ---- 2. HyperlinkClicked + Alt/Shift click to place caret inside link ----

    [AvaloniaFact]
    public void HyperlinkClicked_FiresOnLeftClick_WithCustomScheme_WithoutMovingCaret()
    {
        const string customUri = "entry:Some%20Name";
        var p = TestHelpers.Para(
            new Run { Text = "See " },
            new Run { Text = "Goblin", NavigateUri = customUri },
            new Run { Text = " notes" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 0, 0);

        var clicked = new List<string>();
        ed.HyperlinkClicked += (_, e) =>
        {
            clicked.Add(e.Uri);
            e.Handled = true;
        };

        var pt = DocPointOnLink(ed);
        host.Click(pt);

        Assert.Equal(new[] { customUri }, clicked);
        Assert.Equal(0, host.Caret.Offset); // link click did not move the caret
    }

    [AvaloniaFact]
    public async Task HyperlinkClicked_FiresFromOpenLinkAtCaretAsync_AndEnablesContextMenuForCustomScheme()
    {
        const string customUri = "entry:Dragon%20Lair";
        var p = TestHelpers.Para(new Run { Text = "Lair", NavigateUri = customUri });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 2, 2);

        // Without a host handler, a custom scheme cannot be opened by the shell.
        Assert.False(ed.CanActivateLink(customUri));

        var received = new List<string>();
        ed.HyperlinkClicked += (_, e) =>
        {
            received.Add(e.Uri);
            e.Handled = true;
        };

        // With a host handler, custom schemes become activatable (enabling the context menu item too).
        Assert.True(ed.CanActivateLink(customUri));

        await ed.OpenLinkAtCaretAsync();
        Assert.Equal(new[] { customUri }, received);

        // Context menu "Open Link" is enabled and invokes the same HyperlinkClicked event.
        var pt = DocPointOnLink(ed);
        host.Click(pt, MouseButton.Right);
        var menu = typeof(RichEditor).GetField("_openContextMenu", NP)!.GetValue(ed) as ContextMenu;
        Assert.NotNull(menu);
        var openItem = menu!.Items.OfType<MenuItem>().First(m => (string?)m.Header == RichEditorLocalization.GetString("OpenLink"));
        Assert.True(openItem.IsEnabled);
        openItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();

        Assert.Equal(new[] { customUri, customUri }, received);
    }

    [AvaloniaFact]
    public void AltClick_OnHyperlink_PlacesCaretInsideLink_WithoutRaisingEvent()
    {
        var p = TestHelpers.Para(
            new Run { Text = "Before " },
            new Run { Text = "ClickTarget", NavigateUri = "entry:Target" },
            new Run { Text = " after" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 0, 0);

        bool raised = false;
        ed.HyperlinkClicked += (_, e) => { raised = true; e.Handled = true; };

        var pt = DocPointOnLink(ed);
        host.Click(pt, MouseButton.Left, RawInputModifiers.Alt);

        Assert.False(raised);
        Assert.Same(p, host.Caret.Paragraph);
        Assert.InRange(host.Caret.Offset, 7, 18); // inside "ClickTarget"
        Assert.False(ed.HasSelection);
    }

    [AvaloniaFact]
    public void ShiftClick_OnHyperlink_ExtendsSelection_WithoutRaisingEvent()
    {
        var p = TestHelpers.Para(
            new Run { Text = "Before " },
            new Run { Text = "ClickTarget", NavigateUri = "entry:Target" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 0, 0);

        bool raised = false;
        ed.HyperlinkClicked += (_, e) => { raised = true; e.Handled = true; };

        var pt = DocPointOnLink(ed);
        host.Click(pt, MouseButton.Left, RawInputModifiers.Shift);

        Assert.False(raised);
        Assert.True(ed.HasSelection);
        Assert.StartsWith("Before ", host.SelectedText);
    }

    // ---- 3B. ParseInline whitespace-only text node keeps surrounding formatting ----

    [AvaloniaFact]
    public void HtmlParseInline_WhitespaceBetweenInlineElements_KeepsSurroundingBackgroundAndLink()
    {
        const string html = "<p><span style=\"background-color:#ffff00\"><b>a</b> <i>b</i></span></p>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        var p = Assert.Single(doc.Blocks.OfType<Paragraph>());
        var runs = p.Inlines.OfType<Run>().ToList();

        Assert.Equal("a b", string.Concat(runs.Select(r => r.Text)));
        Assert.Equal(3, runs.Count);
        Assert.Equal(" ", runs[1].Text);
        // Every run — including the separator space — keeps the enclosing span's yellow background.
        Assert.All(runs, r =>
        {
            var bg = Assert.IsAssignableFrom<ISolidColorBrush>(r.Background);
            Assert.Equal(Color.Parse("#ffff00"), bg.Color);
        });

        // Same for a hyperlink wrapping two formatted inline elements.
        const string linkHtml = "<p><a href=\"entry:Foo\"><b>hello</b> <i>world</i></a></p>";
        var linkDoc = HtmlDocumentFormatter.ParseHtml(linkHtml);
        var lp = Assert.Single(linkDoc.Blocks.OfType<Paragraph>());
        var linkRuns = lp.Inlines.OfType<Run>().ToList();
        Assert.Equal("hello world", string.Concat(linkRuns.Select(r => r.Text)));
        Assert.All(linkRuns, r => Assert.Equal("entry:Foo", r.NavigateUri));
    }

    // ---- 3A. Run.Tag host marker ----

    [AvaloniaFact]
    public void RunTag_PreservedAcrossSplit_Highlight_Coalesce_ClearFormatting_AndFormatPainter()
    {
        var p = TestHelpers.Para(
            new Run { Text = "secret text", Tag = "gm-only" },
            new Run { Text = " public" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);

        // 1) Highlighting a sub-range splits the run; all pieces of the marked range keep Tag,
        // and the unmarked neighbor never merges with it.
        Select(ed, p, 0, 6); // "secret"
        ed.SetHighlight(Brushes.Yellow);

        var runs = p.Inlines.OfType<Run>().ToList();
        Assert.Equal("secret", runs[0].Text);
        Assert.Equal("gm-only", runs[0].Tag);
        Assert.Equal(" text", runs[1].Text);
        Assert.Equal("gm-only", runs[1].Tag);
        Assert.Equal(" public", runs[2].Text);
        Assert.Null(runs[2].Tag);

        // 2) Removing the highlight coalesces the two "gm-only" runs back into one,
        // while keeping " public" (Tag = null) separate.
        Select(ed, p, 0, 6);
        ed.SetHighlight(null);
        runs = p.Inlines.OfType<Run>().ToList();
        Assert.Equal(2, runs.Count);
        Assert.Equal("secret text", runs[0].Text);
        Assert.Equal("gm-only", runs[0].Tag);
        Assert.Equal(" public", runs[1].Text);
        Assert.Null(runs[1].Tag);

        // 3) ClearFormatting clears visual styling but preserves host Tag.
        Select(ed, p, 0, 6);
        ed.ToggleBold();
        ed.SetHighlight(Brushes.LightBlue);
        Select(ed, p, 0, 11);
        ed.ClearFormatting();
        runs = p.Inlines.OfType<Run>().ToList();
        Assert.Equal("secret text", runs[0].Text);
        Assert.Equal(FontWeight.Normal, runs[0].FontWeight);
        Assert.Null(runs[0].Background);
        Assert.Equal("gm-only", runs[0].Tag);

        // 4) Format Painter copies visual formatting without copying or erasing Tag.
        Select(ed, p, 0, 6);
        ed.ToggleBold(); // "secret" is bold + gm-only
        Select(ed, p, 1, 1);
        ed.StartFormatPainter();
        Select(ed, p, 12, 18); // "public" (Tag == null)
        typeof(RichEditor).GetMethod("ApplyFormatPainterToSelection", NP)!.Invoke(ed, null);
        var publicRun = p.Inlines.OfType<Run>().First(r => r.Text!.Contains("public"));
        Assert.Equal(FontWeight.Bold, publicRun.FontWeight);
        Assert.Null(publicRun.Tag);

        // Reverse direction: untagged italic source -> tagged target must NOT erase target's Tag.
        Select(ed, p, 12, 18); // "public" (Tag == null)
        ed.ToggleItalic();
        Select(ed, p, 14, 14);
        ed.StartFormatPainter();
        Select(ed, p, 0, 6); // "secret" (Tag == "gm-only")
        typeof(RichEditor).GetMethod("ApplyFormatPainterToSelection", NP)!.Invoke(ed, null);
        var secretRun = p.Inlines.OfType<Run>().First(r => r.Text!.Contains("secret"));
        Assert.Equal(FontStyle.Italic, secretRun.FontStyle);
        Assert.Equal("gm-only", secretRun.Tag);
    }

    [AvaloniaFact]
    public async Task RunTag_PreservedAcrossTyping_UndoRedo_AndInAppCopyPaste()
    {
        var p = TestHelpers.Para(new Run { Text = "secret", Tag = "gm" }, new Run { Text = " end" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);

        // Typing inside a tagged run keeps Tag
        Select(ed, p, 3, 3);
        host.Type("X");
        Assert.Equal("secXret", p.Inlines.OfType<Run>().First().Text);
        Assert.Equal("gm", p.Inlines.OfType<Run>().First().Tag);

        // Undo / Redo keeps Tag
        ed.Undo();
        var afterUndo = ed.Document!.Blocks.OfType<Paragraph>().First();
        Assert.Equal("secret", afterUndo.Inlines.OfType<Run>().First().Text);
        Assert.Equal("gm", afterUndo.Inlines.OfType<Run>().First().Tag);
        ed.Redo();
        var afterRedo = ed.Document!.Blocks.OfType<Paragraph>().First();
        Assert.Equal("secXret", afterRedo.Inlines.OfType<Run>().First().Text);
        Assert.Equal("gm", afterRedo.Inlines.OfType<Run>().First().Tag);

        // In-app copy & paste preserves Tag
        Select(ed, afterRedo, 0, 7); // "secXret"
        await ed.CopyAsync();
        Select(ed, afterRedo, 11, 11); // end of "secXret end"
        await ed.PasteAsync();

        var pastedRuns = ed.Document!.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().ToList();
        Assert.Equal("secXret endsecXret", string.Concat(pastedRuns.Select(r => r.Text)));
        Assert.Equal("gm", pastedRuns.First().Tag);
        Assert.Null(pastedRuns[1].Tag);
        Assert.Equal("gm", pastedRuns.Last().Tag);
    }

    // Tag is runtime host data, like WPF's FrameworkElement.Tag: the editor's own formats (JSON, .flow, its HTML output)
    // stay byte-identical with and without it, so the shared format does not change (2026-12-16). HTML the HOST writes
    // can carry data-are-tag, and reading it back restores the mark.
    [Fact]
    public void RunTag_IsNotWrittenToTheEditorsFormats_ButHostHtmlRestoresIt()
    {
        FlowDocument Make(bool tagged) => TestHelpers.Doc(TestHelpers.Para(
            new Run { Text = "plain" },
            new Run { Text = "gm only", Tag = tagged ? "gm:secret&\"1\"" : null },
            new Run { Text = "bold gm", FontWeight = FontWeight.Bold, Tag = tagged ? "gm" : null }));
        var doc = Make(true);

        // 1) JSON: same bytes as the untagged document; a "Tag" member in input is ignored.
        string json = DocumentSerializer.Serialize(doc);
        Assert.Equal(DocumentSerializer.Serialize(Make(false)), json);
        Assert.DoesNotContain("\"Tag\"", json);
        string withTag = json.Replace("\"Text\":\"bold gm\"", "\"Text\":\"bold gm\",\"Tag\":\"gm\"");
        Assert.NotEqual(json, withTag);
        Assert.All(DocumentSerializer.Deserialize(withTag).Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>(),
            r => Assert.Null(r.Tag));

        // 2) .flow package: nothing to carry it back.
        using var ms = new MemoryStream();
        DocumentPackage.Save(doc, ms);
        ms.Position = 0;
        Assert.All(DocumentPackage.Load(ms).Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>(), r => Assert.Null(r.Tag));

        // 3) The editor's HTML output: same bytes as the untagged document.
        string html = HtmlDocumentFormatter.ToHtml(doc);
        Assert.Equal(HtmlDocumentFormatter.ToHtml(Make(false)), html);
        Assert.DoesNotContain("data-are-tag", html);

        // 4) Host-written HTML: data-are-tag is read (entities decoded), the separator space between two inline
        //    elements included.
        var fromHost = HtmlDocumentFormatter.ParseHtml(
            "<p>plain<span data-are-tag=\"gm:secret&amp;&quot;1&quot;\">gm only</span></p>");
        var hRuns = fromHost.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().ToList();
        Assert.Null(hRuns[0].Tag);
        Assert.Equal("gm:secret&\"1\"", hRuns[1].Tag);
        var taggedSpaceDoc = HtmlDocumentFormatter.ParseHtml("<p><span data-are-tag=\"gm\"><b>a</b> <i>b</i></span></p>");
        var tsRuns = taggedSpaceDoc.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().ToList();
        Assert.Equal("a b", string.Concat(tsRuns.Select(r => r.Text)));
        Assert.All(tsRuns, r => Assert.Equal("gm", r.Tag));
    }

    // ---- 3C. SetRunTag: the host marks the user's selection ----

    [AvaloniaFact]
    public void SetRunTag_TagsTheSelection_SplittingRuns_InOneUndoStep()
    {
        var p = Para("secret text");
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        Select(ed, p, 0, 6);

        ed.SetRunTag("gm");
        var runs = p.Inlines.OfType<Run>().ToList();
        Assert.Equal(new[] { "secret", " text" }, runs.Select(r => r.Text));
        Assert.Equal("gm", runs[0].Tag);
        Assert.Null(runs[1].Tag);

        ed.Undo();
        Assert.All(ed.Document!.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>(), r => Assert.Null(r.Tag));
    }

    [AvaloniaFact]
    public void SetRunTag_EmptyClears_CaretWordIsTagged_AndReadOnlyDoesNothing()
    {
        var p = TestHelpers.Para(new Run { Text = "secret", Tag = "gm" }, new Run { Text = " text" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        Select(ed, p, 0, 6);
        ed.SetRunTag("");
        Assert.All(p.Inlines.OfType<Run>(), r => Assert.Null(r.Tag));

        Select(ed, p, 9, 9); // caret inside "text", no selection
        ed.SetRunTag("gm");
        Assert.Equal("gm", p.Inlines.OfType<Run>().Single(r => r.Text == "text").Tag);

        ed.IsReadOnly = true;
        Select(ed, p, 0, 6);
        ed.SetRunTag("other");
        Assert.DoesNotContain(p.Inlines.OfType<Run>(), r => r.Tag == "other");
    }
}
