using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Regression tests for the P0 security, native-safety, correctness, lifecycle, and thread-safety fixes.
public class AuditP0FixesTests
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static void Select(RichEditor ed, Paragraph p, int from, int to)
    {
        ed._selectionStart = new TextPointer(p, from);
        ed._selectionEnd = new TextPointer(p, to);
        ed._caretPosition = new TextPointer(p, to);
    }

    // ---- Batch 1: Native safety & security ----

    // The pattern itself has no time limit, so one that backtracks would not end: waited for from outside, it is a failure
    // and not a suite that hangs.
    private static async Task<Avalonia.Media.Color?> ReadColour(string value, int withinSeconds)
        => await Task.Run(() => ColorUtil.Parse(value)).WaitAsync(TimeSpan.FromSeconds(withinSeconds));

    [Fact]
    public async Task ColorUtil_RedosInput_ReturnsQuickly_GradientRejected_AndLargeChannelsClampTo255()
    {
        // Previously O(m^4) polynomial backtracking on overlapping [0-9]*\.?[0-9]+ across 4 channels.
        string digits = new string('1', 250);
        Assert.Null(await ReadColour($"rgb({digits},{digits},{digits},{digits}!", withinSeconds: 5)); // 0.04 ms, and compiling it

        // Anchored: an embedded rgb(...) inside a CSS gradient must not parse as a solid color.
        Assert.Null(ColorUtil.Parse("linear-gradient(rgb(255,0,0), rgb(0,0,255))"));

        // Values past int.MaxValue must clamp to 255 rather than overflowing (int) to int.MinValue -> 0.
        var clamped = ColorUtil.Parse("rgba(3000000000, 0, 0, 10000000000)");
        Assert.NotNull(clamped);
        Assert.Equal(255, clamped!.Value.R);
        Assert.Equal(255, clamped!.Value.A);
    }

    // The pattern had a limit of 100 ms of wall-clock time. The first match of a process, compiling included, could go past
    // it on a slow machine, and the exception came out of whatever was reading the document. A value long enough to take
    // longer than that stands in for the slow machine here.
    [Fact]
    public async Task AColourThatTakesLongToRead_IsNoColour_NotAnException()
    {
        string digits = new string('1', 4_000_000);
        Assert.Null(await ReadColour($"rgb({digits},{digits},{digits},{digits}!", withinSeconds: 60));
    }

    [Fact]
    public void PdfFontSubsetter_HarfBuzzDllImports_AllSpecifyCdecl()
    {
        var imports = typeof(PdfFontSubsetter.HarfBuzz).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Select(m => (Method: m.Name, Attr: m.GetCustomAttribute<DllImportAttribute>()))
            .Where(x => x.Attr != null)
            .ToList();

        Assert.NotEmpty(imports);
        Assert.All(imports, x =>
            Assert.Equal(CallingConvention.Cdecl, x.Attr!.CallingConvention));
    }

    [Fact]
    public void PdfFontSubsetter_DictionaryContainingStreamInFontName_IsNotMisclassifiedAsStream()
    {
        // A non-stream font descriptor whose /FontName contains the substring "stream" (e.g. BitstreamVeraSans).
        const string pdfText = "5 0 obj\n<< /Type /FontDescriptor /FontName /ABCDEF+BitstreamVeraSans /Flags 32 >>\nendobj\n";
        var obj = new PdfFontSubsetter.PdfObject { Number = 5, Start = 0, End = pdfText.Length };

        bool ok = PdfFontSubsetter.ParseObject(pdfText, obj);
        Assert.True(ok);
        Assert.Equal(-1, obj.DataLength);
        Assert.Contains("BitstreamVeraSans", obj.Dict);
    }

    [Fact]
    public void TableBlock_ImportRows_CapsTheRowsWithNothingInThem()
    {
        Assert.Equal(TableBlock.MaxImportCells, TableBlock.ImportRows(1_000_000, 0));
        Assert.Equal(TableBlock.MaxImportCells + 5, TableBlock.ImportRows(1_000_000, 5));
        Assert.Equal(1_000_000, TableBlock.ImportRows(1_000_000, 1_000_000)); // a cell in every one
        Assert.Equal(1, new ImportCellBudget().Columns(TableBlock.MaxImportCells, 1, 0));
    }

    [Fact]
    public void HtmlDocumentFormatter_FontFamilyEntities_FontSizeInfinity_SafeHref_AndSvgMime()
    {
        // 1) FontFamily with '&' keeps valid &amp; entity and strips CSS-breaking ', ;, \ before AttrEscape.
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "hi", FontFamily = "Foo & Bar\\';color:red" }));
        string html = HtmlDocumentFormatter.ToHtml(doc);
        Assert.Contains("font-family:'Foo &amp; Barcolor:red'", html);
        Assert.DoesNotContain("&amp ", html);

        // 2) Non-finite font-size (400-digit number -> Infinity) is rejected and does not poison JSON serialization.
        string hugeDigits = new string('9', 400);
        var infDoc = HtmlDocumentFormatter.ParseHtml($"<p><span style=\"font-size:{hugeDigits}pt\">hi</span></p>");
        var run = infDoc.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().Single();
        Assert.True(double.IsFinite(run.FontSize));
        Assert.Equal(10, run.FontSize);
        _ = DocumentSerializer.Serialize(infDoc); // must not throw on non-finite number

        // 3) SafeHref: relative URLs without ':' are kept; ms-msdt:/shell: dropped; custom entry: kept; dropped link not forced blue.
        Assert.Equal("data", HtmlDocumentFormatter.SafeHref("data"));
        Assert.Equal("javascript", HtmlDocumentFormatter.SafeHref("javascript"));
        Assert.Null(HtmlDocumentFormatter.SafeHref("ms-msdt:/id"));
        Assert.Null(HtmlDocumentFormatter.SafeHref("shell:AppsFolder"));
        Assert.Equal("entry:Some%20Name", HtmlDocumentFormatter.SafeHref("entry:Some%20Name"));

        var droppedLinkDoc = HtmlDocumentFormatter.ParseHtml("<p><a href=\"javascript:alert(1)\">click</a></p>");
        var droppedRun = droppedLinkDoc.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().Single();
        Assert.Null(droppedRun.NavigateUri);
        Assert.Null(droppedRun.Foreground);

        // 4) ImageMime blocks image/svg+xml smuggling.
        Assert.Equal("image/png", ImageMime.Safe("image/svg+xml", OnePixelPng));
        Assert.Equal("image/png", ImageMime.Safe(null, null));
    }

    [Fact]
    public void DocumentPackage_DuplicateEntries_Skipped_AndTotalCapEnforced()
    {
        // 1) Duplicate images/K1 entries in the same ZIP: first entry wins, duplicates are skipped
        //    instead of overwriting or inflating total bytes.
        using (var dupStream = new MemoryStream())
        {
            using (var zip = new ZipArchive(dupStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var docEntry = zip.CreateEntry("document.json");
                using (var w = new StreamWriter(docEntry.Open(), Encoding.UTF8))
                    w.Write("{\"Version\":\"1.0\",\"Blocks\":[{\"Type\":\"Image\",\"ImageRef\":\"K1\"}],\"Images\":{\"K1\":{\"MimeType\":\"image/png\"}}}");

                var e1 = zip.CreateEntry("images/K1");
                using (var s = e1.Open()) s.Write(OnePixelPng);
                // Second duplicate entry with different payload must be skipped.
                var e2 = zip.CreateEntry("images/K1");
                using (var s = e2.Open()) s.Write(new byte[800]);
            }
            dupStream.Position = 0;
            var (_, pool) = DocumentPackage.ReadPackage(dupStream, maxPictureTotal: 500);
            Assert.True(pool.TryGetValue("K1", out var entry));
            Assert.Equal(OnePixelPng, entry.Bytes);
        }

        // 2) Total picture byte cap across distinct entries throws InvalidDataException.
        using var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var docEntry = zip.CreateEntry("document.json");
            using (var w = new StreamWriter(docEntry.Open(), Encoding.UTF8))
                w.Write("{\"Version\":\"1.0\",\"Blocks\":[{\"Type\":\"Image\",\"ImageRef\":\"K1\"},{\"Type\":\"Image\",\"ImageRef\":\"K2\"}],\"Images\":{\"K1\":{\"MimeType\":\"image/png\"},\"K2\":{\"MimeType\":\"image/png\"}}}");

            var e1 = zip.CreateEntry("images/K1");
            using (var s = e1.Open()) s.Write(new byte[600]);
            var e2 = zip.CreateEntry("images/K2");
            using (var s = e2.Open()) s.Write(new byte[600]);
        }
        zipStream.Position = 0;

        Assert.Throws<InvalidDataException>(() => DocumentPackage.ReadPackage(zipStream, maxPictureTotal: 1000));
    }

    // ---- Batch 2: Core editor correctness & lifecycle ----

    [AvaloniaFact]
    public void InlineImageResizeDrag_SecondMoveUpdatesLayoutCacheAndRenderedRect()
    {
        var img = new InlineImage { Width = 40, Height = 40 };
        img.SetImageData(OnePixelPng, "image/png");
        var p = TestHelpers.Para(new Run { Text = "a" }, img, new Run { Text = "b" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        host.Render();

        // Select the inline image and paint its resize handles.
        ed._selectedInline = (p, img);
        host.Render();
        var handle = host.InlineImageHandles.First(h => h.grip == "Corner").rect.Center;

        // First move consumes the undo checkpoint; Render() populates _layoutCache with Move #1's layout.
        host.Press(handle);
        host.Move(new Point(handle.X + 20, handle.Y + 20), RawInputModifiers.LeftMouseButton);
        host.Render();
        double heightAfterMove1 = ed.DesiredSize.Height;

        // Second move runs with _textChangedPending == false (_trustLayoutCache == true).
        // Without evicting `p` from _layoutCache/_heightCache, layout froze at Move #1's height.
        host.Move(new Point(handle.X + 80, handle.Y + 80), RawInputModifiers.LeftMouseButton);
        host.Render();
        double heightAfterMove2 = ed.DesiredSize.Height;
        host.Release(new Point(handle.X + 80, handle.Y + 80));

        Assert.True(heightAfterMove2 > heightAfterMove1 + 30,
            $"Expected second resize move to grow layout height ({heightAfterMove1} -> {heightAfterMove2})");
    }

    [AvaloniaFact]
    public async Task InlineTable_CloneAndInAppPaste_KeepTableParentWired()
    {
        var it = TestHelpers.Tbl("cell");
        var cloned = (InlineTable)it.Clone();
        Assert.Same(cloned, cloned.Table.Parent);

        var p = TestHelpers.Para(new Run { Text = "a" }, it, new Run { Text = "b" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);

        // Select just the inline table (offset 1..2) -> Copy -> Paste at end of paragraph.
        Select(ed, p, 1, 2);
        await ed.CopyAsync();
        Select(ed, p, 3, 3);
        await ed.PasteAsync();

        var tables = p.Inlines.OfType<InlineTable>().ToList();
        Assert.Equal(2, tables.Count);
        Assert.All(tables, t =>
        {
            Assert.Same(p, t.Parent);
            Assert.Same(t, t.Table.Parent);
        });
    }

    [AvaloniaFact]
    public void ReadOnly_ArrowKeysNextToImage_DoNotTrapOnCaretBlock()
    {
        var p1 = TestHelpers.Para(new Run { Text = "ab" });
        var img = new ImageBlock { Width = 40, Height = 40 };
        var p2 = TestHelpers.Para(new Run { Text = "cd" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p1, img, p2), IsReadOnly = true, ShowCaretWhenReadOnly = true };
        using var host = InteractionHost.Create(ed);
        Select(ed, p1, 2, 2);

        host.Key(Key.Right);
        Assert.Null(host.CaretBlock);
        Assert.Same(p2, host.Caret.Paragraph);

        host.Key(Key.Left);
        Assert.Null(host.CaretBlock);
        Assert.Same(p1, host.Caret.Paragraph);
    }

    [AvaloniaFact]
    public void InsertBlocksAtCaret_SingleParagraphBlockList_KeepsCaretAtInsertionPoint()
    {
        var p1 = TestHelpers.Para(new Run { Text = "first" });
        var p2 = TestHelpers.Para(new Run { Text = "second" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p1, p2) };
        using var host = InteractionHost.Create(ed);

        // 1) Paste at end of second paragraph: caret must stay at end of p2, not jump to (p1, 0).
        Select(ed, p2, 6, 6);
        ed.InsertBlocksAtCaret(new List<Block> { TestHelpers.Para(new Run { Text = "!" }) });
        Assert.Same(p2, host.Caret.Paragraph);
        Assert.Equal(7, host.Caret.Offset);
        Assert.Equal("second!", p2.Text());

        // 2) Paste in the middle of second paragraph: splices inline without splitting p2.
        Select(ed, p2, 3, 3);
        ed.InsertBlocksAtCaret(new List<Block> { TestHelpers.Para(new Run { Text = "XX" }) });
        Assert.Same(p2, host.Caret.Paragraph);
        Assert.Equal(5, host.Caret.Offset);
        Assert.Equal("secXXond!", p2.Text());
        Assert.Equal(2, ed.Document!.Blocks.Count);
    }

    [AvaloniaFact]
    public void ReadOnlySwitch_ClosesContextMenu_AndCancelsFormatPainterAndDrawTable()
    {
        var p = TestHelpers.Para(new Run { Text = "hello" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 1, 1);

        ed.StartFormatPainter();
        Assert.True(ed.IsFormatPainterActive);
        ed.BeginTableDraw(2, 3);
        Assert.NotNull(ed._pendingTableDraw);
        host.Click(new Point(4, 4), MouseButton.Right);
        Assert.NotNull(ed._openContextMenu);

        ed.IsReadOnly = true;

        Assert.False(ed.IsFormatPainterActive);
        Assert.Null(ed._pendingTableDraw);
        Assert.Null(ed._openContextMenu);
    }

    // ---- Batch 3: Thread safety, Toolbar lifecycle, AltGr, RTF ----

    [AvaloniaFact]
    public void RichEditorView_OffThreadLanguageChange_DoesNotThrow()
    {
        string saved = RichEditorLocalization.Language;
        try
        {
            RichEditorLocalization.Language = "en";
            var view = new RichEditorView();
            using var host = InteractionHost.CreateWithView(view);

            // Previously RichEditorView.OnLanguageChanged mutated TextBlock.Text on the background thread.
            Task.Run(() => RichEditorLocalization.Language = "ko").GetAwaiter().GetResult();
            host.Pump();

            Assert.Equal("ko", RichEditorLocalization.Language);
        }
        finally
        {
            RichEditorLocalization.Language = saved;
        }
    }

    [AvaloniaFact]
    public void RichEditorView_AltGrPlusZero_IsNotSwallowedAsFitToWidth()
    {
        var view = new RichEditorView();
        using var host = InteractionHost.CreateWithView(view);
        view.FitToWidth = false;

        // AltGr+0 arrives on Windows as Ctrl+Alt+D0 (e.g. '}' on German/Nordic layouts).
        host.Key(Key.D0, RawInputModifiers.Control | RawInputModifiers.Alt, "}");

        Assert.False(view.FitToWidth);
    }

    [AvaloniaFact]
    public void RichEditorToolbar_PageMarginPropertySyncsAutomatically_AndDetachUnsubscribesTarget()
    {
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A4 };
        var (host, toolbar) = InteractionHost.CreateWithToolbar(ed);
        using (host)
        {
            toolbar.ToolbarLevel = ToolbarLevel.Maximum;
            toolbar.ShowPageControls = true;
            host.Pump();

            // Programmatic PageMargin change must update _marginLabel without manually calling RefreshPageControls().
            ed.PageMargin = new PageMargins(20);
            var marginLabel = toolbar._marginLabel;
            Assert.NotNull(marginLabel);
            Assert.Equal(RichEditorLocalization.GetString("MarginWide"), marginLabel!.Text);
        }
        // Detaching the toolbar from the visual tree must unsubscribe from Target so Target does not root it.
        Assert.Null(toolbar._subscribedTarget);
    }

    [Fact]
    public void RtfParser_NonShpPictAndHeaderPict_DoNotLeakIntoBody_AndCombinedHVMergeRoundTrips()
    {
        string hex = Convert.ToHexString(OnePixelPng).ToLowerInvariant();
        string rtfWithSkippedPicts =
            "{\\rtf1\\ansi" +
            "{\\header{\\pict\\pngblip\\picwgoal150\\pichgoal150 " + hex + "}}" +
            "{\\nonshppict{\\pict\\pngblip\\picwgoal150\\pichgoal150 " + hex + "}}" +
            "hello\\par}";
        var doc = RtfDocumentFormatter.Parse(rtfWithSkippedPicts);
        Assert.Empty(doc.Blocks.OfType<ImageBlock>());
        Assert.Empty(doc.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineImage>());

        // Combined horizontal merge (row 0, cols 0..1) + vertical merge (rows 0..1, col 2) in a 3x3 table.
        var tb = new TableBlock(3, 3);
        tb.MergeCells(0, 0, 0, 1); // row 0 now emits 2 \cellx entries instead of 3
        tb.MergeCells(0, 2, 1, 2); // vertical merge sits at union-grid col 2 (index 1 in row 0, index 2 in row 1)
        var tableDoc = TestHelpers.Doc(tb);

        string exported = RtfDocumentFormatter.Write(tableDoc);
        var back = RtfDocumentFormatter.Parse(exported);
        var backTb = Assert.Single(back.Blocks.OfType<TableBlock>());

        Assert.Equal((2, 1), backTb.SpanOf(0, 0));
        Assert.Equal((1, 2), backTb.SpanOf(0, 2));
        Assert.True(backTb.IsCovered(0, 1));
        Assert.True(backTb.IsCovered(1, 2));
    }
}
