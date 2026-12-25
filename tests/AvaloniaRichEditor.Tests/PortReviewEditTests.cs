using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>Editing defects the WinUI port's file-by-file review found, which this side had too (2026-12-22).</summary>
public class PortReviewEditTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

    private static Paragraph P(string t) => new() { Inlines = { new Run { Text = t } } };
    private static string T(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "\uFFFC"));
    private static string Shape(IEnumerable<Block> bs) => string.Join("|", bs.Select(x => x is Paragraph p ? T(p) : x.GetType().Name));

    private static FlowDocument Doc(params Block[] bs)
    {
        var d = new FlowDocument();
        foreach (var b in bs) d.Blocks.Add(b);
        return d;
    }

    private static void Sel(RichEditor ed, Paragraph a, int ao, Paragraph b, int bo)
    {
        ed._selectionStart = new TextPointer(a, ao);
        ed._selectionEnd = new TextPointer(b, bo);
        ed._caretPosition = new TextPointer(b, bo);
    }

    private static void Caret(RichEditor ed, Paragraph p, int o) => Sel(ed, p, o, p, o);

    // The header of a w x h PNG: enough for the size to be read.
    private static byte[] PngHeader(int w, int h)
    {
        var b = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(b, 0);
        b[18] = (byte)(w >> 8); b[19] = (byte)w; b[22] = (byte)(h >> 8); b[23] = (byte)h;
        return b;
    }

    private static void On(Action<InteractionHost, RichEditor> body, params Block[] bs)
    {
        using var h = InteractionHost.Create(new RichEditor { PageSize = RichEditorPageSize.Continuous });
        h.Editor.LoadDocument(Doc(bs));
        h.Render();
        body(h, h.Editor);
    }

    private static void OnBar(Action<InteractionHost, RichEditor, RichEditorToolbar> body, params Block[] bs)
    {
        var (h, tb) = InteractionHost.CreateWithToolbar(new RichEditor { PageSize = RichEditorPageSize.Continuous });
        using var _ = h;
        h.Editor.LoadDocument(Doc(bs));
        h.Render();
        body(h, h.Editor, tb);
    }

    // ---- links ----

    private static Paragraph LinkInThreeRuns()
    {
        var p = new Paragraph();
        void Add(string t, string? uri, FontWeight w) => p.Inlines.Add(new Run { Text = t, NavigateUri = uri, FontWeight = w });
        Add("a ", null, FontWeight.Normal);
        Add("click ", "https://x.com/", FontWeight.Normal);
        Add("here", "https://x.com/", FontWeight.Bold);
        Add(" now", "https://x.com/", FontWeight.Normal);
        Add(" z", null, FontWeight.Normal);
        Add("other", "https://x.com/", FontWeight.Normal); // the same address, but another link
        return p;
    }

    private static string Links(Paragraph p)
        => string.Join("|", p.Inlines.OfType<Run>().Where(r => r.NavigateUri != null).GroupBy(r => r.NavigateUri)
            .Select(g => string.Concat(g.Select(r => r.Text)) + "=" + g.Key));

    [AvaloniaFact]
    public void Link_FromTheCaret_IsRemovedWhole()
    {
        var p = LinkInThreeRuns();
        On((_, ed) =>
        {
            Caret(ed, p, 9); // in "here"
            ed.SetHyperlink(null);
            Assert.Equal("other=https://x.com/", Links(p));
            ed.Undo();
            Assert.False(ed.CanUndo); // one step
        }, p);
    }

    [AvaloniaFact]
    public void Link_FromTheClickedRun_IsChangedWhole()
    {
        var p = LinkInThreeRuns();
        On((_, ed) =>
        {
            Caret(ed, p, 0);
            ed.SetHyperlink("https://y.com/", (Run)p.Inlines[2]);
            Assert.Equal("click here now=https://y.com/|other=https://x.com/", Links(p));
        }, p);
    }

    [AvaloniaFact]
    public void Link_AtAPoint_IsChangedWhole()
    {
        var p = LinkInThreeRuns();
        On((h, ed) =>
        {
            Assert.True(ed.TrySetHyperlinkAt(new Point(30, 8), null));
            Assert.Equal("other=https://x.com/", Links(p));
        }, p);
    }

    // ---- selections ----

    [AvaloniaFact]
    public void FormatPainter_TakesTheFirstCharacter_OfABackwardSelection()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "BOLD", FontWeight = FontWeight.Bold }, new Run { Text = " plain" } } };
        On((_, ed) =>
        {
            Sel(ed, p, 4, p, 0);
            ed.StartFormatPainter();
            var fmt = ed.GetType().GetField("_painterFmt", NP)!.GetValue(ed)!;
            Assert.Equal(FontWeight.Bold, (FontWeight)fmt.GetType().GetField("Item1")!.GetValue(fmt)!);
        }, p);
    }

    [AvaloniaFact]
    public void Align_LeavesTheCellsOfAnInlineTableBeforeTheSelection()
    {
        var it = new InlineTable { Table = new TableBlock(1, 1) };
        var host = new Paragraph { Inlines = { new Run { Text = "ab" }, it, new Run { Text = "cd" } } };
        var next = P("ef");
        On((_, ed) =>
        {
            Sel(ed, host, 3, next, 1);
            ed.SetTextAlignment(TextAlignment.Center);
            Assert.Equal((TextAlignment.Center, TextAlignment.Center), (host.TextAlignment, next.TextAlignment));
            Assert.Equal(TextAlignment.Left, it.Table.Cells[0][0].Para.TextAlignment);
        }, host, next);
    }

    [AvaloniaFact]
    public void Tab_OverASelectionBeforeAUrl_DoesNotLinkIt()
    {
        var p = P(new string('a', 24) + " http://example.com/page");
        On((h, ed) =>
        {
            ed.AutoLinkOnType = true;
            Sel(ed, p, 0, p, 24);
            h.Key(Key.Tab);
            Assert.Equal("     http://example.com/page", T(p));
            Assert.Equal("", Links(p));
        }, p);
    }

    [AvaloniaFact]
    public void Tab_AfterAUrl_LinksIt()
    {
        var p = P("http://example.com/page");
        On((h, ed) =>
        {
            ed.AutoLinkOnType = true;
            Caret(ed, p, 23);
            h.Key(Key.Tab);
            Assert.StartsWith("http://example.com/page=", Links(p));
        }, p);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplaceNext_DoesNotTakeAPictureBetweenTheLetters(bool backward)
    {
        var picture = new InlineImage { Width = 9, Height = 9 };
        picture.SetImageData(PngHeader(9, 9), "image/png");
        var p = new Paragraph { Inlines = { new Run { Text = "foo" }, picture, new Run { Text = "bar foobar" } } };
        On((_, ed) =>
        {
            if (backward) Sel(ed, p, 7, p, 0); else Sel(ed, p, 0, p, 7);
            ed.ReplaceNext("foobar", "x", true); // not a match: it finds the next one
            Assert.Equal("foo\uFFFCbar foobar", T(p));
            ed.ReplaceNext("foobar", "x", true);
            Assert.Equal("foo\uFFFCbar x", T(p));
        }, p);
    }

    [AvaloniaFact]
    public void DrawnTable_LandsWhereItWasDrawn_WithAPictureSelected()
    {
        var picture = new ImageBlock { Width = 50, Height = 50 };
        picture.SetImageData(PngHeader(50, 50), "image/png");
        var last = P("last");
        On((h, ed) =>
        {
            Caret(ed, last, 0);
            ed._selectedBlock = picture;
            ed.BeginTableDraw(2, 2);
            double y = ed.DesiredSize.Height + 5;
            h.Drag(new Point(150, y), new Point(200, y + 40), new Point(250, y + 80));
            Assert.StartsWith("top|ImageBlock|mid|last|TableBlock", Shape(ed.Document!.Blocks));
        }, P("top"), picture, P("mid"), last);
    }

    // ---- page and pictures ----

    [AvaloniaTheory]
    [InlineData(80, 20, false)]
    [InlineData(20, 110, true)]
    public void APaperTooSmallForTheMargins_TakesTheDefaultOnes(double side, double end, bool turn)
    {
        var ed = new RichEditor { Document = Doc(P("x")), PageSize = RichEditorPageSize.A4 };
        ed.PageMargin = new PageMargins(side, end, side, end);
        if (turn) ed.PageOrientation = RichEditorPageOrientation.Landscape;
        else ed.PageSize = RichEditorPageSize.A5;
        Assert.Equal(PageSetup.DefaultMargin, ed.PageMargin);
    }

    [AvaloniaFact]
    public void ALoadedPageSetup_KeepsItsMargins()
    {
        var wide = new PageMargins(80, 20, 80, 20); // fits A4, not A5
        var a4 = new RichEditor { Document = Doc(P("x")), PageSize = RichEditorPageSize.A4, PageMargin = wide };
        var ed = new RichEditor { Document = Doc(P("y")), PageSize = RichEditorPageSize.A5 };
        ed.LoadJson(a4.ToJson());
        Assert.Equal((RichEditorPageSize.A4, wide), (ed.PageSize, ed.PageMargin));
    }

    [AvaloniaTheory]
    [InlineData(100, 0, 50, 37.5)]
    [InlineData(0, 150, 100, 75)]
    [InlineData(0, 0, 200, 150)]
    [InlineData(100, 100, 50, 50)]
    public void HalfSize_KeepsTheProportions_WhenOneSideIsNotSet(double w, double h, double w2, double h2)
    {
        var block = new ImageBlock { Width = w, Height = h };
        block.SetImageData(PngHeader(400, 300), "image/png");
        var inline = new InlineImage { Width = w, Height = h };
        inline.SetImageData(PngHeader(400, 300), "image/png");
        On((_, ed) =>
        {
            ed.ScaleImageSize(block, 0.5);
            ed.ScaleInlineImageSize(inline, 0.5);
            Assert.Equal((w2, h2), (block.Width, block.Height));
            Assert.Equal((w2, h2), (inline.Width, inline.Height));
        }, new Paragraph { Inlines = { inline } }, block);
    }

    // ---- toolbar ----

    [AvaloniaFact]
    public void SpacingBox_LeftAsItWas_ChangesNothing()
    {
        var a = P("a"); a.LineSpacing = 0.9; // below what the box takes
        var b = P("b"); b.LineSpacing = 1.6;
        OnBar((h, ed, tb) =>
        {
            foreach (var (from, to, shown) in new[] { (a, a, "90%"), (a, b, "160%") })
            {
                Sel(ed, from, 0, to, 1);
                tb.Sync();
                h.ClickControl(tb._spacingBox!);
                Assert.True(tb._spacingBox!.IsFocused);
                Assert.Equal(shown, tb._spacingBox.Text);
                ed.Focus();
                h.Pump();
                Assert.Equal((0.9, 1.6, false), (a.LineSpacing, b.LineSpacing, ed.CanUndo));
            }
        }, a, b);
    }

    [AvaloniaFact]
    public void SpacingBox_Enter_GivesTheShownValueToAMixedSelection()
    {
        var a = P("a"); a.LineSpacing = 2;
        var b = P("b"); b.LineSpacing = 1.6;
        OnBar((h, ed, tb) =>
        {
            Sel(ed, a, 0, b, 1);
            tb.Sync();
            h.ClickControl(tb._spacingBox!);
            h.Key(Key.Enter);
            Assert.Equal((1.6, 1.6), (a.LineSpacing, b.LineSpacing));
        }, a, b);
    }

    [AvaloniaTheory]
    [InlineData("112.5%", 1.12)]
    [InlineData("112,5", 1.12)]
    [InlineData("250", 2.5)]
    public void SpacingBox_ReadsADecimal(string typed, double spacing)
    {
        var a = P("a");
        OnBar((h, ed, tb) =>
        {
            Caret(ed, a, 0);
            tb.Sync();
            h.ClickControl(tb._spacingBox!);
            tb._spacingBox!.Text = typed;
            h.Key(Key.Enter);
            Assert.Equal(spacing, a.LineSpacing, 3);
        }, a);
    }

    [AvaloniaFact]
    public void SpacingBox_Escape_AbandonsTheTypedValue()
    {
        var a = P("a");
        OnBar((h, ed, tb) =>
        {
            Caret(ed, a, 0);
            tb.Sync();
            h.ClickControl(tb._spacingBox!);
            tb._spacingBox!.Text = "300";
            h.Key(Key.Escape);
            h.Pump();
            Assert.True(double.IsNaN(a.LineSpacing) && !ed.CanUndo, $"{a.LineSpacing}");
            Assert.Equal("160%", tb._spacingBox.Text);
        }, a);
    }

    // Opens the drop-down and clicks the item at `index`.
    private static void Pick(InteractionHost h, ComboBox combo, int index)
    {
        combo.IsDropDownOpen = true;
        h.Pump();
        h.Render();
        var item = combo.ContainerFromIndex(index)!;
        var top = TopLevel.GetTopLevel(item)!;
        var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), top)!.Value;
        top.MouseDown(at, MouseButton.Left);
        h.Pump();
        top.MouseUp(at, MouseButton.Left);
        h.Pump();
        Assert.False(combo.IsDropDownOpen);
    }

    [AvaloniaFact]
    public void PickingTheShownSizeOrFont_GivesItToAMixedSelection()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "big", FontSize = 20 }, new Run { Text = "small", FontSize = 10 } } };
        OnBar((h, ed, tb) =>
        {
            Sel(ed, p, 0, p, 8);
            tb.Sync();
            Pick(h, tb._sizeCombo!, tb._sizeCombo!.SelectedIndex);
            Assert.All(p.Inlines.OfType<Run>(), r => Assert.Equal(20, r.FontSize)); // the box shows the selection's first character

            string font = ed.FontFamilyChoices[0];
            Sel(ed, p, 0, p, 3);
            ed.SetFontFamily(font);
            Sel(ed, p, 0, p, 8);
            tb.Sync();
            Assert.Equal(font, tb._fontCombo!.SelectedItem);
            Pick(h, tb._fontCombo, tb._fontCombo.SelectedIndex);
            Assert.All(p.Inlines.OfType<Run>(), r => Assert.Equal(font, r.FontFamily));
        }, p);
    }

    [AvaloniaFact]
    public void PickingAnotherSize_IsOneStep()
    {
        var p = P("text");
        OnBar((h, ed, tb) =>
        {
            Sel(ed, p, 0, p, 4);
            tb.Sync();
            Pick(h, tb._sizeCombo!, tb._sizeCombo!.SelectedIndex + 1);
            Assert.NotEqual(10, ((Run)p.Inlines[0]).FontSize);
            ed.Undo();
            Assert.False(ed.CanUndo);
        }, p);
    }

    [AvaloniaFact]
    public void PickingTheShownHeading_RestoresItsLook()
    {
        var p = P("title");
        OnBar((h, ed, tb) =>
        {
            Sel(ed, p, 0, p, 5);
            ed.SetHeading(1);
            var look = (((Run)p.Inlines[0]).FontSize, ((Run)p.Inlines[0]).FontWeight);
            ed.SetFontSize(8);
            tb.Sync();
            Pick(h, tb._headingCombo!, 1);
            Assert.Equal(look, (((Run)p.Inlines[0]).FontSize, ((Run)p.Inlines[0]).FontWeight));
        }, p);
    }

    // ---- files and assistive technology ----

    [AvaloniaFact]
    public async Task AnEditMadeWhileTheFileIsWritten_StaysUnsaved()
    {
        var p = P("ab");
        var ed = new RichEditor { Document = Doc(p) };
        var tb = new RichEditorToolbar { Target = ed };
        Caret(ed, p, 1);
        using var ms = new MemoryStream();
        var saving = tb.ExportToAsync("a.json", ms);
        ed.InsertText("LATER");
        await saving;
        Assert.DoesNotContain("LATER", System.Text.Encoding.UTF8.GetString(ms.ToArray()));
        Assert.True(ed.IsModified);

        await tb.ExportToAsync("a.json", new MemoryStream());
        Assert.False(ed.IsModified);
    }

    [AvaloniaTheory]
    [InlineData(949, "euc-kr", "한글")]
    [InlineData(949, "ks_c_5601-1987", "똠방")] // only in the CP949 superset
    [InlineData(1252, "iso-8859-1", "café “x”")]
    [InlineData(932, "shift_jis", "日本")]
    [InlineData(65001, "euc-kr", "한글")] // the bytes say otherwise
    public async Task Import_ReadsTheEncodingAnHtmlFileNames(int codePage, string name, string text)
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var ed = new RichEditor();
        var tb = new RichEditorToolbar { Target = ed };
        var ms = new MemoryStream();
        ms.Write(System.Text.Encoding.GetEncoding(codePage).GetBytes($"<html><head><meta charset=\"{name}\"></head><body><p>{text}</p></body></html>"));
        await tb.ImportStreamAsync(ms);
        Assert.Equal(text, ed.GetPlainText().Trim());
    }

    [AvaloniaFact]
    public void AutomationSetValue_IsAnEdit_AndKeepsTheText()
    {
        On((_, ed) =>
        {
            new RichEditorAutomationPeer(ed).SetValue("a  b\tc\n<d>");
            Assert.Equal("a  b\tc|<d>", Shape(ed.Document!.Blocks));
            Assert.True(ed.CanUndo && ed.IsModified);
            ed.Undo();
            Assert.Equal("old", Shape(ed.Document!.Blocks));
        }, P("old"));
    }
}
