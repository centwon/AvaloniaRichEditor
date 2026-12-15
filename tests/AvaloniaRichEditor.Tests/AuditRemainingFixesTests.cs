using System;
using System.IO;
using System.Linq;
using System.Net;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

public class AuditRemainingFixesTests
{
    private const string TinyPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    private static readonly byte[] TinyPng = Convert.FromBase64String(TinyPngBase64);

    // ---- 1. HTML SSRF & %TEMP% containment ----------------------------------

    [Theory]
    [InlineData("http://127.0.0.1/a.png")]
    [InlineData("http://localhost/a.png")]
    [InlineData("http://sub.localhost/a.png")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://10.0.0.1/img.png")]
    [InlineData("http://172.16.5.4/img.png")]
    [InlineData("http://192.168.1.10/img.png")]
    [InlineData("http://100.64.0.1/img.png")]
    [InlineData("http://[::1]/img.png")]
    [InlineData("http://[::ffff:127.0.0.1]/img.png")]
    [InlineData("http://[fe80::1]/img.png")]
    [InlineData("http://[fc00::1]/img.png")]
    [InlineData("http://user:pass@example.com/img.png")]
    [InlineData("ftp://example.com/img.png")]
    public void IsSafeRemoteUri_RejectsPrivateLocalAndNonHttp(string url)
    {
        Assert.False(HtmlDocumentFormatter.IsSafeRemoteUri(new Uri(url)));
    }

    [Theory]
    [InlineData("https://8.8.8.8/img.png")]
    [InlineData("https://example.com/img.png")]
    [InlineData("http://1.1.1.1/img.png")]
    public void IsSafeRemoteUri_AllowsPublicHttpAndHttps(string url)
    {
        Assert.True(HtmlDocumentFormatter.IsSafeRemoteUri(new Uri(url)));
    }

    [Fact]
    public void IsTempPath_AcceptsInsideTemp_RejectsTraversalAndOutside()
    {
        string tempDir = Path.GetTempPath();
        string inside = Path.Combine(tempDir, "are-test-probe-" + Guid.NewGuid().ToString("N") + ".png");
        Assert.True(HtmlDocumentFormatter.IsTempPath(inside));

        string traversal = Path.Combine(tempDir, "..", "outside.png");
        Assert.False(HtmlDocumentFormatter.IsTempPath(traversal));

        string outside = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "not-temp.png"));
        if (!outside.StartsWith(Path.GetFullPath(tempDir), StringComparison.OrdinalIgnoreCase))
            Assert.False(HtmlDocumentFormatter.IsTempPath(outside));
    }

    // ---- 2. ImageInfo: OS/2 BMP, JPEG DNL, ICO embedded PNG ----------------

    [Fact]
    public void ImageInfo_ReadsOs2BitmapCoreHeader()
    {
        // 14-byte BITMAPFILEHEADER + 12-byte BITMAPCOREHEADER (width=320, height=240 as 16-bit LE)
        var bmp = new byte[26];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(12).CopyTo(bmp, 14);
        BitConverter.GetBytes((ushort)320).CopyTo(bmp, 18);
        BitConverter.GetBytes((ushort)240).CopyTo(bmp, 20);

        var (w, h) = ImageInfo.GetPixelSize(bmp);
        Assert.Equal(320, w);
        Assert.Equal(240, h);
    }

    [Fact]
    public void ImageInfo_ReadsJpegDnlHeightWhenSofHeightIsZero()
    {
        // SOI (FF D8) + SOF0 (FF C0, len=11, prec=8, h=0, w=20000, comp=1) + DNL (FF DC, len=4, h=10000) + EOI
        byte[] jpg =
        [
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x00, 0x4E, 0x20, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xDC, 0x00, 0x04, 0x27, 0x10,
            0xFF, 0xD9,
        ];

        var (w, h) = ImageInfo.GetPixelSize(jpg);
        Assert.Equal(20000, w);
        Assert.Equal(10000, h);
        Assert.True(ImageInfo.TooLargeToDecode(jpg));
    }

    [Fact]
    public void ImageInfo_DetectsOversizedPngInsideIcoContainer()
    {
        // Fake 24-byte PNG header declaring 20000x20000 inside an ICO container (6-byte header + 16-byte entry + 24-byte PNG)
        var pngHdr = new byte[24];
        pngHdr[0] = 0x89; pngHdr[1] = 0x50; pngHdr[2] = 0x4E; pngHdr[3] = 0x47;
        pngHdr[16] = 0x00; pngHdr[17] = 0x00; pngHdr[18] = 0x4E; pngHdr[19] = 0x20; // 20000
        pngHdr[20] = 0x00; pngHdr[21] = 0x00; pngHdr[22] = 0x4E; pngHdr[23] = 0x20; // 20000

        var ico = new byte[6 + 16 + pngHdr.Length];
        ico[2] = 1; // ICO
        ico[4] = 1; // 1 entry
        ico[6] = 16; ico[7] = 16; // entry claims tiny 16x16
        BitConverter.GetBytes(pngHdr.Length).CopyTo(ico, 6 + 8);
        BitConverter.GetBytes(6 + 16).CopyTo(ico, 6 + 12);
        Buffer.BlockCopy(pngHdr, 0, ico, 6 + 16, pngHdr.Length);

        var (w, h) = ImageInfo.GetPixelSize(ico);
        Assert.Equal(20000, w);
        Assert.Equal(20000, h);
        Assert.True(ImageInfo.TooLargeToDecode(ico));
    }

    // ---- 3. HTML: BlockLeaf inline styles, media headings, overlapping spans --

    [Fact]
    public void ParseHtml_BlockLeafInheritsInlineTextStyle_WithoutDuplicatingParagraphBackground()
    {
        const string html = "<p style=\"color:#FF0000;font-size:18pt;font-weight:bold;background-color:#FFFF00\">Hello</p>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        var pbg = Assert.IsAssignableFrom<ISolidColorBrush>(p.Background);
        Assert.Equal(Color.Parse("#FFFF00"), pbg.Color);

        var run = Assert.IsType<Run>(Assert.Single(p.Inlines));
        Assert.Equal("Hello", run.Text);
        Assert.Equal(18, run.FontSize);
        Assert.Equal(FontWeight.Bold, run.FontWeight);
        var fg = Assert.IsAssignableFrom<ISolidColorBrush>(run.Foreground);
        Assert.Equal(Color.Parse("#FF0000"), fg.Color);
        Assert.Null(run.Background);
    }

    [Fact]
    public void ParseHtml_ListItemInheritsOwnInlineTextStyle()
    {
        const string html = "<ul><li style=\"color:#0000FF;font-style:italic\">Item</li></ul>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        Assert.Equal(ListKind.Bullet, p.ListType);
        var run = Assert.IsType<Run>(Assert.Single(p.Inlines));
        Assert.Equal(FontStyle.Italic, run.FontStyle);
        var fg = Assert.IsAssignableFrom<ISolidColorBrush>(run.Foreground);
        Assert.Equal(Color.Parse("#0000FF"), fg.Color);
    }

    [AvaloniaFact]
    public void ParseHtml_HeadingWithMedia_PreservesHeadingFontSizeAndBold()
    {
        string html = $"<h1>Title <img src=\"data:image/png;base64,{TinyPngBase64}\" width=\"16\" height=\"16\"/></h1>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        Assert.Equal(1, p.HeadingLevel);
        var run = p.Inlines.OfType<Run>().First();
        Assert.Equal(20, run.FontSize);
        Assert.Equal(FontWeight.Bold, run.FontWeight);
    }

    [Fact]
    public void ParseHtml_OverlappingTableSpans_EnsuresSpanConsistency()
    {
        const string html = "<table><tr><td rowspan=\"2\">A</td><td>B</td></tr><tr><td colspan=\"2\">C</td></tr></table>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        var tb = Assert.IsType<TableBlock>(Assert.Single(doc.Blocks));
        // Must not throw and every covered cell must resolve to a valid anchor.
        for (int r = 0; r < tb.Rows; r++)
            for (int c = 0; c < tb.Columns; c++)
            {
                var (ar, ac) = tb.AnchorOf(r, c);
                Assert.InRange(ar, 0, tb.Rows - 1);
                Assert.InRange(ac, 0, tb.Columns - 1);
            }
    }

    // ---- 4. RTF: DIB overflow, paragraph \cbpat, black cell bg, cell \pard\intbl

    [Fact]
    public void Rtf_MalformedDibPaletteOverflow_DoesNotThrow()
    {
        // 40-byte DIB header with bitCount=8 and clrUsed=0x7FFFFFFF (previously overflowed int palette * 4)
        var dib = new byte[40];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes((ushort)8).CopyTo(dib, 14);
        BitConverter.GetBytes(0x7FFFFFFF).CopyTo(dib, 32);
        string hex = Convert.ToHexStringLower(dib);
        string rtf = @"{\rtf1\ansi {\pict\dibitmap " + hex + @"}ok\par}";

        var doc = RtfDocumentFormatter.Parse(rtf);
        Assert.Contains("ok", doc.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().First().Text);
    }

    [Fact]
    public void Rtf_ParagraphBackgroundAndBlackCellBackground_RoundTrip()
    {
        var doc = new FlowDocument();
        var p = new Paragraph { Background = new ImmutableSolidColorBrush(Color.FromRgb(0xFF, 0xEE, 0xAA)) };
        p.Inlines.Add(new Run { Text = "shaded" });
        doc.Blocks.Add(p);

        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Background = new ImmutableSolidColorBrush(Colors.Black);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "dark" });
        doc.Blocks.Add(tb);

        string rtf = RtfDocumentFormatter.Write(doc);
        Assert.Contains(@"\cbpat", rtf);
        Assert.Contains(@"\clcbpat", rtf);

        var back = RtfDocumentFormatter.Parse(rtf);
        var bp = Assert.IsType<Paragraph>(back.Blocks[0]);
        var pbg = Assert.IsAssignableFrom<ISolidColorBrush>(bp.Background);
        Assert.Equal(Color.FromRgb(0xFF, 0xEE, 0xAA), pbg.Color);

        var btb = Assert.IsType<TableBlock>(back.Blocks[1]);
        var cbg = Assert.IsAssignableFrom<ISolidColorBrush>(btb.Cells[0][0].Background);
        Assert.Equal(Colors.Black, cbg.Color);
    }

    [Fact]
    public void Rtf_MultiParagraphCell_ResetsParagraphPropsBetweenParagraphs()
    {
        var doc = new FlowDocument();
        var tb = new TableBlock(1, 1);
        var cell = tb.Cells[0][0];
        cell.Blocks.Clear();
        var p1 = new Paragraph { ListType = ListKind.Bullet, Indent = 20 };
        p1.Inlines.Add(new Run { Text = "first" });
        var p2 = new Paragraph();
        p2.Inlines.Add(new Run { Text = "second" });
        cell.Blocks.Add(p1);
        cell.Blocks.Add(p2);
        doc.Blocks.Add(tb);

        string rtf = RtfDocumentFormatter.Write(doc);
        Assert.Contains(@"\par \pard\intbl", rtf);

        var back = RtfDocumentFormatter.Parse(rtf);
        var btb = Assert.IsType<TableBlock>(Assert.Single(back.Blocks));
        Assert.Equal(2, btb.Cells[0][0].Blocks.Count);
        var second = Assert.IsType<Paragraph>(btb.Cells[0][0].Blocks[1]);
        Assert.Equal(0, second.Indent);
    }

    // ---- 5. TextRange.CoalesceRuns: Opacity & Overline ----------------------

    [Fact]
    public void CoalesceRuns_DoesNotMergeDifferentBrushOpacityOrOverline()
    {
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = "a", Foreground = new SolidColorBrush(Colors.Red, 1.0) });
        p.Inlines.Add(new Run { Text = "b", Foreground = new SolidColorBrush(Colors.Red, 0.5) });
        TextRange.CoalesceRuns(p);
        Assert.Equal(2, p.Inlines.Count);

        var p2 = new Paragraph();
        p2.Inlines.Add(new Run { Text = "c", TextDecorations = new TextDecorationCollection { new TextDecoration { Location = TextDecorationLocation.Overline } } });
        p2.Inlines.Add(new Run { Text = "d" });
        TextRange.CoalesceRuns(p2);
        Assert.Equal(2, p2.Inlines.Count);
    }

    // ---- 6. SetListType in-place + NotifyStatus on list & table commands ----

    [AvaloniaFact]
    public void SetListType_SingleLineParagraphs_UpdatesInPlaceAndRaisesStatusChanged()
    {
        var doc = new FlowDocument();
        var p1 = new Paragraph(); p1.Inlines.Add(new Run { Text = "one" });
        var p2 = new Paragraph(); p2.Inlines.Add(new Run { Text = "two" });
        doc.Blocks.Add(p1);
        doc.Blocks.Add(p2);

        using var host = InteractionHost.Create(new RichEditor { Document = doc });
        host.Editor.SelectAll();
        int statusCount = 0;
        host.Editor.StatusChanged += (_, _) => statusCount++;

        host.Editor.ToggleBullet();
        Assert.Same(p1, host.Editor.Document!.Blocks[0]);
        Assert.Same(p2, host.Editor.Document!.Blocks[1]);
        Assert.Equal(ListKind.Bullet, p1.ListType);
        Assert.Equal(ListKind.Bullet, p2.ListType);
        Assert.True(statusCount > 0);
    }

    [AvaloniaFact]
    public void TableRowAndColumnCommands_RaiseStatusChanged()
    {
        var doc = new FlowDocument();
        var tb = new TableBlock(2, 2);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "a" });
        doc.Blocks.Add(tb);

        using var host = InteractionHost.Create(new RichEditor { Document = doc });
        int statusCount = 0;
        host.Editor.StatusChanged += (_, _) => statusCount++;

        Assert.True(host.Editor.InsertTableRow(tb, 1));
        Assert.True(statusCount >= 1);
        int afterRow = statusCount;
        Assert.True(host.Editor.InsertTableColumn(tb, 1));
        Assert.True(statusCount > afterRow);
    }

    // ---- 7. UndoManager combined budget & display bitmap lookup -------------

    [AvaloniaFact]
    public void UndoManager_ChargesDisplayCacheBitmapAndCombinedRedoBudget()
    {
        const int Mb = 1024 * 1024;
        var plain = new FlowDocument();
        plain.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "plain" } } });
        static TextPointer CaretOf(FlowDocument d) => new TextPointer(d.Blocks.OfType<Paragraph>().First(), 0);

        // 1) Display cache bitmap lookup charges decoded display pixels against budget:
        //    five 1 KB raw images each backed by a 4 MB display bitmap under a 2 MB budget -> trimmed to MinSteps (3).
        var rawKeys = Enumerable.Range(0, 5).Select(_ => new byte[1024]).ToArray();
        var bigBmps = Enumerable.Range(0, 5)
            .Select(_ => new WriteableBitmap(new PixelSize(1024, 1024), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul))
            .ToArray();
        try
        {
            var undo1 = new UndoManager(maxBytes: 2 * Mb, displayBitmapLookup: b =>
            {
                int idx = Array.IndexOf(rawKeys, b);
                return idx >= 0 ? bigBmps[idx] : null;
            });
            for (int i = 0; i < rawKeys.Length; i++)
            {
                var d = new FlowDocument();
                var ib = new ImageBlock { Width = 100, Height = 100 };
                ib.SetImageData(rawKeys[i], "image/png");
                d.Blocks.Add(ib);
                d.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "x" } } });
                undo1.PushState(d, CaretOf(d));
            }
            undo1.PushState(plain, CaretOf(plain));

            int depth1 = 0;
            while (undo1.Undo(plain, CaretOf(plain)) != null) depth1++;
            Assert.Equal(3, depth1); // MinSteps = 3 because each snapshot's 4 MB display bitmap exceeds 2 MB budget
        }
        finally
        {
            foreach (var b in bigBmps) b.Dispose();
        }

        // 2) Combined Undo + Redo budget: 4 MB total budget; Undo stack holds 3 unshared 1 MB pictures (3 MB),
        //    so Redo stack can only keep MinSteps (3) instead of growing to 4 snapshots when each Undo pushes a 1 MB picture.
        var undo2 = new UndoManager(maxBytes: 4 * Mb);
        for (int i = 0; i < 6; i++)
        {
            var d = new FlowDocument();
            var ib = new ImageBlock { Width = 100, Height = 100 };
            ib.SetImageData(new byte[Mb], "image/png");
            d.Blocks.Add(ib);
            d.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "u" } } });
            undo2.PushState(d, CaretOf(d));
        }
        // Undo 4 times, pushing 4 distinct 1 MB pictures onto Redo while Undo still retains unshared pictures.
        for (int i = 0; i < 4; i++)
        {
            var cur = new FlowDocument();
            var ib = new ImageBlock { Width = 100, Height = 100 };
            ib.SetImageData(new byte[Mb], "image/png");
            cur.Blocks.Add(ib);
            cur.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "r" } } });
            Assert.NotNull(undo2.Undo(cur, CaretOf(cur)));
        }
        int redoDepth = 0;
        while (undo2.Redo(plain, CaretOf(plain)) != null) redoDepth++;
        Assert.Equal(3, redoDepth); // capped to MinSteps (3) by combined Undo+Redo budget (without combined budget, 4 would fit in 4 MB)
    }

    // ---- 8. ImageDisplayCache overflow clamp --------------------------------

    [AvaloniaFact]
    public void ImageDisplayCache_ClampsHugePixelDimensionsWithoutOverflow()
    {
        var cache = new ImageDisplayCache();
        var bmp = cache.Get(TinyPng, null, int.MaxValue, int.MaxValue);
        Assert.NotNull(bmp);
    }

    // ---- 9. Localization: AutomationPeer & ImportFileTypes ------------------

    [AvaloniaFact]
    public void Localization_AutomationPeerAndImportFileTypes_FollowActiveLanguage()
    {
        // All 3 built-in language tables must have matching key sets.
        var enKeys = RichEditorLocalization.Tables["en"].Keys.OrderBy(k => k).ToArray();
        Assert.Equal(enKeys, RichEditorLocalization.Tables["ko"].Keys.OrderBy(k => k).ToArray());
        Assert.Equal(enKeys, RichEditorLocalization.Tables["es"].Keys.OrderBy(k => k).ToArray());

        string prev = RichEditorLocalization.Language;
        try
        {
            var ed = new RichEditor();
            var peer = ControlAutomationPeer.CreatePeerForElement(ed);

            RichEditorLocalization.Language = "en";
            Assert.Equal("Rich text editor", peer.GetName());
            Assert.Equal("Documents", RichEditorToolbar.ImportFileTypes[0].Name);

            RichEditorLocalization.Language = "ko";
            Assert.Equal("서식 있는 텍스트 편집기", peer.GetName());
            Assert.Equal("문서", RichEditorToolbar.ImportFileTypes[0].Name);

            RichEditorLocalization.Language = "es";
            Assert.Equal("Editor de texto enriquecido", peer.GetName());
            Assert.Equal("Documentos", RichEditorToolbar.ImportFileTypes[0].Name);
        }
        finally
        {
            RichEditorLocalization.Language = prev;
        }
    }
}
