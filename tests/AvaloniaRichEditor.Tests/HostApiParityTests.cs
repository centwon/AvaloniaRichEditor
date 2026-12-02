using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The members the WinUI control has had public since 1.0, added here under the same names (1.4.0): the commands a host's
// own toolbar calls, the viewer caret, the view's forwarders, the toolbar's bindable properties and two model helpers.
public class HostApiParityTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static void Select(RichEditor ed, Paragraph p, int s, int e)
    {
        typeof(RichEditor).GetField("_selectionStart", NP)!.SetValue(ed, new TextPointer(p, s));
        typeof(RichEditor).GetField("_selectionEnd", NP)!.SetValue(ed, new TextPointer(p, e));
        typeof(RichEditor).GetField("_caretPosition", NP)!.SetValue(ed, new TextPointer(p, e));
    }

    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    // A PNG header (the size is all InsertInlineImage reads) — no pixels needed.
    private static byte[] PngOfSize(int w, int h)
    {
        var b = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(b, 0);
        b[16] = (byte)(w >> 24); b[17] = (byte)(w >> 16); b[18] = (byte)(w >> 8); b[19] = (byte)w;
        b[20] = (byte)(h >> 24); b[21] = (byte)(h >> 16); b[22] = (byte)(h >> 8); b[23] = (byte)h;
        b[24] = 8;
        return b;
    }

    [AvaloniaFact]
    public async Task CutAsync_RemovesTheSelection_InOneUndoStep()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "hello world" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 0, 6);

        await ed.CutAsync();

        Assert.Equal("world", ed.GetPlainText());
        ed.Undo();
        Assert.Equal("hello world", ed.GetPlainText());
    }

    [AvaloniaFact]
    public async Task CutAsync_InAViewer_ChangesNothing()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "hello world" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } }, IsReadOnly = true };
        Select(ed, p, 0, 6);

        await ed.CutAsync();

        Assert.Equal("hello world", ed.GetPlainText());
    }

    [AvaloniaFact]
    public async Task PasteAsync_InAViewer_ChangesNothing()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "x" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } }, IsReadOnly = true };

        await ed.PasteAsync();
        await ed.PasteAsync(plainOnly: true);

        Assert.Equal("x", ed.GetPlainText());
    }

    [AvaloniaFact]
    public void CurrentLinkUri_IsTheLinkTheCaretIsIn()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "see " }, new Run { Text = "here", NavigateUri = "https://example.com/" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };

        Select(ed, p, 6, 6);
        Assert.Equal("https://example.com/", ed.CurrentLinkUri());
        Select(ed, p, 2, 2);
        Assert.Null(ed.CurrentLinkUri());
    }

    [AvaloniaFact]
    public void HasBlockSelection_IsAnObjectSelection_NotText()
    {
        var img = new ImageBlock { Width = 50, Height = 50 };
        var p = new Paragraph { Inlines = { new Run { Text = "abc" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p, img } } };

        Select(ed, p, 0, 3);
        Assert.False(ed.HasBlockSelection);
        typeof(RichEditor).GetField("_selectedBlock", NP)!.SetValue(ed, img);
        Assert.True(ed.HasBlockSelection);
    }

    [AvaloniaFact]
    public void InsertInlineImage_GoesInAsOneCharacter_CappedTo240_InOneUndoStep()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "ab" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };
        Select(ed, p, 1, 1);

        ed.InsertInlineImage(PngOfSize(600, 300), "image/png");

        var im = Assert.Single(p.Inlines.OfType<InlineImage>());
        Assert.Equal(240, im.Width);
        Assert.Equal(120, im.Height);
        Assert.Equal("image/png", im.MimeType);
        Assert.Same(im, p.Inlines[1]);
        ed.Undo();
        Assert.Empty(ed.Document!.Blocks.OfType<Paragraph>().SelectMany(q => q.Inlines).OfType<InlineImage>());
    }

    [AvaloniaFact]
    public void InsertInlineImage_WithImagesOff_OrReadOnly_DoesNothing()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "ab" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } }, AllowImages = false };
        ed.InsertInlineImage(PngOfSize(20, 20));
        Assert.Empty(p.Inlines.OfType<InlineImage>());

        ed.AllowImages = true;
        ed.IsReadOnly = true;
        ed.InsertInlineImage(PngOfSize(20, 20));
        Assert.Empty(p.Inlines.OfType<InlineImage>());
    }

    [AvaloniaFact]
    public void ShowCaretWhenReadOnly_KeepsTheCaretOn_InAViewer()
    {
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = "x" } } } } } };
        var visible = typeof(RichEditor).GetField("_isCaretVisible", NP)!;

        ed.IsReadOnly = true;
        Assert.False((bool)visible.GetValue(ed)!);
        ed.ShowCaretWhenReadOnly = true;
        Assert.True((bool)visible.GetValue(ed)!);

        ed.IsReadOnly = false;
        ed.IsReadOnly = true; // made a viewer again with the caret asked for
        Assert.True((bool)visible.GetValue(ed)!);
    }

    [AvaloniaFact]
    public void TheView_ForwardsDocumentReadOnlyAndCaret_ToItsEditor()
    {
        var view = new RichEditorView();
        var doc = new FlowDocument();

        view.Document = doc;
        view.IsReadOnly = true;
        view.ShowCaretWhenReadOnly = true;

        Assert.Same(doc, view.Editor.Document);
        Assert.True(view.Editor.IsReadOnly);
        Assert.True(view.Editor.ShowCaretWhenReadOnly);
        Assert.Same(doc, view.Document);
    }

    // Styled now, so XAML can bind them; a change through the property system rebuilds the toolbar as the setter did.
    [AvaloniaFact]
    public void ToolbarLevel_SetThroughThePropertySystem_RebuildsTheToolbar()
    {
        var ed = new RichEditor { Document = new FlowDocument() };
        var (host, toolbar) = InteractionHost.CreateWithToolbar(ed);
        using (host)
        {
            toolbar.SetValue(RichEditorToolbar.ToolbarLevelProperty, ToolbarLevel.Minimal);
            host.Render();
            int minimal = toolbar.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Count();
            toolbar.SetValue(RichEditorToolbar.ToolbarLevelProperty, ToolbarLevel.Maximum);
            host.Render();
            int maximum = toolbar.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Count();

            Assert.Equal(ToolbarLevel.Maximum, toolbar.ToolbarLevel);
            Assert.True(maximum > minimal, $"Minimal {minimal}, Maximum {maximum}");
        }
    }

    [Fact]
    public void Extract_ClampsAndOrdersTheCorners_AndLeavesTheTableAlone()
    {
        var tb = new TableBlock(3, 3);
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                ((Run)tb.Cells[r][c].Para.Inlines[0]).Text = $"{r}{c}";
        tb.MergeCells(0, 0, 0, 1);

        var sub = tb.Extract(5, 5, 1, 1); // past the grid, and backwards

        Assert.Equal(2, sub.Rows);
        Assert.Equal(2, sub.Columns);
        Assert.Equal("11", Text(sub.Cells[0][0].Para));
        Assert.Equal("22", Text(sub.Cells[1][1].Para));
        var whole = tb.Extract(0, 0, 0, 2);
        Assert.Equal((2, 1), whole.SpanOf(0, 0)); // the merge inside is kept
        Assert.Equal((2, 1), tb.SpanOf(0, 0));
        Assert.Equal(0, new TableBlock(0, 0).Extract(0, 0, 1, 1).Rows);
    }

    [Fact]
    public void CloneFormat_IsAnEmptyParagraphWithTheSameFormat()
    {
        var p = new Paragraph
        {
            TextAlignment = TextAlignment.Center, ListType = ListKind.Bullet, ListLevel = 2, IsQuote = true, Indent = 30,
            Inlines = { new Run { Text = "x" } },
        };

        var c = p.CloneFormat();

        Assert.Empty(c.Inlines);
        Assert.Equal(TextAlignment.Center, c.TextAlignment);
        Assert.Equal(ListKind.Bullet, c.ListType);
        Assert.Equal(2, c.ListLevel);
        Assert.True(c.IsQuote);
        Assert.Equal(30, c.Indent);
    }
}
