using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

public class AuditV2FixesTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string TinyPngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";
    private static readonly byte[] TinyPng = Convert.FromBase64String(TinyPngBase64);

    // ---- 1. Paged off-screen caret tracking & BringIntoView (PR #116 regression) ----

    [AvaloniaFact]
    public void PagedView_OffscreenCaret_UpdatesLastCaretPointAndScrollsIntoView()
    {
        var doc = new FlowDocument();
        for (int i = 0; i < 120; i++)
            doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = $"Line {i} — paged offscreen caret tracking test content" } } });

        var view = new RichEditorView();
        view.Editor.Document = doc;
        view.Editor.ViewMode = RichEditorViewMode.Page;
        view.Editor.PageSize = RichEditorPageSize.A4;
        using var host = InteractionHost.CreateWithView(view, 1000, 500);
        host.Render();

        // Caret starts at top (page 1); jump to document end (off-screen page).
        view.Editor.FocusDocumentEnd();
        host.Render();
        host.Pump();

        var lastCaret = (Point)typeof(RichEditor).GetField("_lastCaretPoint", NP)!.GetValue(view.Editor)!;
        Assert.True(lastCaret.Y > 1000, $"Expected off-screen caret Y > 1000, got {lastCaret.Y}");
        var sv = typeof(RichEditorView).GetField("_scroller", NP)!.GetValue(view) as ScrollViewer;
        Assert.NotNull(sv);
        Assert.True(sv!.Offset.Y > 500, $"Expected ScrollViewer to scroll to off-screen page, got Offset.Y={sv.Offset.Y}");
    }

    // ---- 2. SSRF: IPv6 zone IDs, trailing dots, special IPv6 prefixes ----

    [Theory]
    [InlineData("http://[::1%251]/img.png")]
    [InlineData("http://[::%251]/img.png")]
    [InlineData("http://localhost./img.png")]
    [InlineData("http://foo.local./img.png")]
    [InlineData("http://metadata.google.internal./img.png")]
    [InlineData("http://[::127.0.0.1]/img.png")]
    [InlineData("http://[64:ff9b::127.0.0.1]/img.png")]
    [InlineData("http://[2002:7f00:0001::]/img.png")]
    [InlineData("http://[2001:0000:4136:e378:8000:63bf:3fff:fdd2]/img.png")]
    [InlineData("http://[100::1]/img.png")]
    public void IsSafeRemoteUri_BlocksIpv6ZoneIdsSpecialPrefixesAndTrailingDots(string url)
    {
        Assert.False(HtmlDocumentFormatter.IsSafeRemoteUri(new Uri(url)));
    }

    [Fact]
    public void IsPrivateOrRestrictedAddress_RejectsScopedIpv6Loopback()
    {
        var ip = IPAddress.Parse("::1%1");
        Assert.True(HtmlDocumentFormatter.IsPrivateOrRestrictedAddress(ip));
    }

    // Through a proxy, ConnectCallback sees the PROXY's endpoint, not the image host's: a host resolving to a
    // private address went out unchecked, and a proxy on a private address blocked every remote picture.
    [Fact]
    public void RemoteImageHandler_BypassesProxy_SoConnectCallbackSeesTheImageHost()
    {
        Assert.False(HtmlDocumentFormatter.RemoteImageHandler.UseProxy);
        Assert.NotNull(HtmlDocumentFormatter.RemoteImageHandler.ConnectCallback);
    }

    // ---- 3. ImageInfo: JPEG DNL with 0xFF 0x00 stuffing, ICO > 256, ICO DIB ----

    [Fact]
    public void ImageInfo_JpegDnlAfterEntropyByteStuffing_ReadsTrueHeight()
    {
        // SOI + SOF0(h=0, w=20000) + SOS(len=6, payload=4 bytes) + entropy bytes including 0xFF 0x00 stuffing + DNL(h=10000) + EOI
        byte[] jpg =
        [
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x00, 0x4E, 0x20, 0x01, 0x01, 0x11, 0x00,
            0xFF, 0xDA, 0x00, 0x06, 0x01, 0x01, 0x00, 0x00,
            0x12, 0xFF, 0x00, 0x00, 0x01, 0xFF, 0xD0, 0x34,
            0xFF, 0xDC, 0x00, 0x04, 0x27, 0x10,
            0xFF, 0xD9,
        ];

        var (w, h) = ImageInfo.GetPixelSize(jpg);
        Assert.Equal(20000, w);
        Assert.Equal(10000, h);
        Assert.True(ImageInfo.TooLargeToDecode(jpg));
    }

    [Fact]
    public void ImageInfo_IcoWithMoreThan256EntriesAndEmbeddedDib_EnforcesPixelCap()
    {
        // 1) ICO with count=257 wrapping a 20000x20000 PNG must NOT bypass MaxDecodePixels.
        var pngHdr = new byte[24];
        pngHdr[0] = 0x89; pngHdr[1] = 0x50; pngHdr[2] = 0x4E; pngHdr[3] = 0x47;
        pngHdr[18] = 0x4E; pngHdr[19] = 0x20; // 20000
        pngHdr[22] = 0x4E; pngHdr[23] = 0x20; // 20000

        int count = 257;
        int dataOff = 6 + count * 16;
        var ico = new byte[dataOff + pngHdr.Length];
        ico[2] = 1;
        BitConverter.GetBytes((ushort)count).CopyTo(ico, 4);
        BitConverter.GetBytes(pngHdr.Length).CopyTo(ico, 6 + 8);
        BitConverter.GetBytes(dataOff).CopyTo(ico, 6 + 12);
        Buffer.BlockCopy(pngHdr, 0, ico, dataOff, pngHdr.Length);
        Assert.True(ImageInfo.TooLargeToDecode(ico));

        // 2) ICO wrapping a 40-byte DIB (16000 x 32000 -> true height 16000 because of AND mask = 256 MP).
        var dib = new byte[40];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(16000).CopyTo(dib, 4);
        BitConverter.GetBytes(32000).CopyTo(dib, 8);
        var icoDib = new byte[6 + 16 + dib.Length];
        icoDib[2] = 1; icoDib[4] = 1;
        BitConverter.GetBytes(dib.Length).CopyTo(icoDib, 6 + 8);
        BitConverter.GetBytes(22).CopyTo(icoDib, 6 + 12);
        Buffer.BlockCopy(dib, 0, icoDib, 22, dib.Length);
        var (dw, dh) = ImageInfo.GetPixelSize(icoDib);
        Assert.Equal(16000, dw);
        Assert.Equal(16000, dh);
        Assert.True(ImageInfo.TooLargeToDecode(icoDib));
    }

    // ---- 4. HTML: RxUnderline linear time, nested inline wrapper in <h1>, NaN margin ----

    [Fact]
    public void ParseHtml_RxUnderline_DoesNotBacktrackQuadratically()
    {
        string evil = string.Concat(Enumerable.Repeat("text-decoration ", 4000));
        string html = $"<p><span style=\"{evil}\">safe</span></p>";
        var sw = Stopwatch.StartNew();
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 1000, $"Expected fast parse, took {sw.ElapsedMilliseconds}ms");
        Assert.Equal("safe", doc.Blocks.OfType<Paragraph>().First().Text());
    }

    [AvaloniaFact]
    public void ParseHtml_NestedInlineWrapperInMediaHeading_PreservesHeadingStyleAndSpaceStyle()
    {
        string html = $"<h1 style=\"color:#FF0000\"><span><b>Hello</b> <i>World</i><img src=\"data:image/png;base64,{TinyPngBase64}\" width=\"16\" height=\"16\"/></span></h1>";
        var doc = HtmlDocumentFormatter.ParseHtml(html);
        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        var runs = p.Inlines.OfType<Run>().ToList();
        Assert.NotEmpty(runs);
        foreach (var r in runs)
        {
            Assert.Equal(20, r.FontSize);
            var fg = Assert.IsAssignableFrom<ISolidColorBrush>(r.Foreground);
            Assert.Equal(Color.Parse("#FF0000"), fg.Color);
        }
    }

    [Fact]
    public void ToHtml_NanMargins_DoNotEmitLiteralNaN()
    {
        var doc = new FlowDocument();
        var p = new Paragraph { MarginTop = double.NaN, MarginBottom = double.NaN, MarginRight = double.NaN };
        p.Inlines.Add(new Run { Text = "ok" });
        doc.Blocks.Add(p);

        string html = HtmlDocumentFormatter.ToHtml(doc);
        Assert.DoesNotContain("NaN", html);
    }

    // ---- 5. RTF: \par inside Dest.Skip does not split body paragraph ----

    [Fact]
    public void Rtf_ParInsideSkippedGroup_DoesNotSplitBodyParagraph()
    {
        string rtf = @"{\rtf1\ansi Hello{\*\footnote note\par line2\par} World\par}";
        var doc = RtfDocumentFormatter.Parse(rtf);
        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        Assert.Equal("Hello World", p.Text());
    }

    [Fact]
    public void Rtf_HeaderPnAndItap_DoNotCorruptBodyParagraph()
    {
        string rtf = @"{\rtf1\ansi{\header\pard{\*\pn\pnlvlblt}Header\par}\pard Body\par}";
        var doc = RtfDocumentFormatter.Parse(rtf);
        var p = Assert.IsType<Paragraph>(Assert.Single(doc.Blocks));
        Assert.Equal("Body", p.Text());
        Assert.Equal(ListKind.None, p.ListType);
    }

    // ---- 6. Core edge cases: Alt+Click selected link, SelectAll after InlineTable, Preedit, FindNext, AltText ----

    [AvaloniaFact]
    public void AltClick_InsideSelectedHyperlink_DoesNotActivateLink()
    {
        var p = TestHelpers.Para(new Run { Text = "click here", NavigateUri = "https://example.com" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        int clicked = 0;
        ed.HyperlinkClicked += (_, e) => { clicked++; e.Handled = true; };
        using var host = InteractionHost.Create(ed);
        ed.SelectAll();
        host.Render();

        // Alt+Click inside the selected hyperlink must place caret without firing HyperlinkClicked on pointer release.
        host.Click(new Point(20, 8), MouseButton.Left, RawInputModifiers.Alt);
        Assert.Equal(0, clicked);
    }

    [AvaloniaFact]
    public void SelectAll_AndFocusDocumentEnd_IncludeTrailingTextAfterInlineTable()
    {
        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "cell" });
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = "before " });
        p.Inlines.Add(new InlineTable { Table = tb });
        p.Inlines.Add(new Run { Text = " after" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);

        ed.SelectAll();
        Assert.Contains("after", host.SelectedText);

        ed.DeleteSelection();
        Assert.Equal("", ed.GetPlainText().Trim());
    }

    [AvaloniaFact]
    public void Preedit_ClearedOnReadOnlyAndDocumentSwap()
    {
        var ed = new RichEditor { Document = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "abc" })) };
        using var host = InteractionHost.Create(ed);
        ed.SetPreedit("한");
        Assert.Equal("한", typeof(RichEditor).GetField("_preeditText", NP)!.GetValue(ed));

        ed.IsReadOnly = true;
        Assert.Null(typeof(RichEditor).GetField("_preeditText", NP)!.GetValue(ed));

        ed.IsReadOnly = false;
        ed.SetPreedit("글");
        ed.Document = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "new" }));
        Assert.Null(typeof(RichEditor).GetField("_preeditText", NP)!.GetValue(ed));
    }

    [AvaloniaFact]
    public void FindNext_ClearsActiveBlockSelectionAndCaretBlock()
    {
        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "tbl" });
        var p = TestHelpers.Para(new Run { Text = "needle here" });
        var doc = new FlowDocument();
        doc.Blocks.Add(tb);
        doc.Blocks.Add(p);

        var ed = new RichEditor { Document = doc };
        using var host = InteractionHost.Create(ed);
        typeof(RichEditor).GetField("_caretBlock", NP)!.SetValue(ed, tb);

        Assert.True(ed.FindNext("needle", matchCase: false));
        Assert.Null(typeof(RichEditor).GetField("_caretBlock", NP)!.GetValue(ed));
        Assert.Equal("needle", host.SelectedText);
    }

    [AvaloniaFact]
    public void ImageBlockInlineToggle_PreservesAltText()
    {
        var ib = new ImageBlock { Width = 100, Height = 80, AltText = "diagram description" };
        ib.SetImageData(TinyPng, "image/png");
        var p = TestHelpers.Para(new Run { Text = "text" });
        var doc = new FlowDocument();
        doc.Blocks.Add(p);
        doc.Blocks.Add(ib);

        var ed = new RichEditor { Document = doc };
        using var host = InteractionHost.Create(ed);

        ed.ConvertImageBlockToInline(ib);
        var inlineImg = p.Inlines.OfType<InlineImage>().Single();
        Assert.Equal("diagram description", inlineImg.AltText);

        ed.ConvertInlineImageToBlock(p, inlineImg);
        var blockImg = doc.Blocks.OfType<ImageBlock>().Single();
        Assert.Equal("diagram description", blockImg.AltText);
    }

    // ---- 7. Dark Theme ThemeVariantScope & Toolbar Attach Rebuild & FindBar Shortcuts ----

    [AvaloniaFact]
    public void Toolbar_UsesLightThemeVariantScope_AndRebuildsOnAttachAfterLanguageChange()
    {
        string prev = RichEditorLocalization.Language;
        try
        {
            RichEditorLocalization.Language = "en";
            var ed = new RichEditor();
            var (host, tb) = InteractionHost.CreateWithToolbar(ed);
            using (host)
            {
                var scope = Assert.IsType<ThemeVariantScope>(tb.Content);
                Assert.Equal(ThemeVariant.Light, scope.RequestedThemeVariant);

                // Detach toolbar, switch language while detached (unsubscribed), then re-attach.
                var parent = Assert.IsType<DockPanel>(tb.Parent);
                parent.Children.Remove(tb);
                host.Pump();

                RichEditorLocalization.Language = "ko";

                parent.Children.Insert(0, tb);
                host.Pump();

                var boldBtn = typeof(RichEditorToolbar).GetField("_boldBtn", NP)!.GetValue(tb) as Button;
                Assert.NotNull(boldBtn);
                Assert.Contains("굵게", ToolTip.GetTip(boldBtn!)?.ToString());
            }
        }
        finally
        {
            RichEditorLocalization.Language = prev;
        }
    }

    [AvaloniaFact]
    public void FindBar_AltCAndCtrlH_WorkFromFindAndReplaceBoxes()
    {
        var view = new RichEditorView();
        view.Editor.Document = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "Alpha alpha" }));
        using var host = InteractionHost.CreateWithView(view);
        view.ShowFindBar(withReplace: false);
        host.Pump();

        var findBox = typeof(RichEditorView).GetField("_findBox", NP)!.GetValue(view) as TextBox;
        var replaceBox = typeof(RichEditorView).GetField("_replaceBox", NP)!.GetValue(view) as TextBox;
        var replaceRow = typeof(RichEditorView).GetField("_replaceRow", NP)!.GetValue(view) as Control;
        var matchCase = typeof(RichEditorView).GetField("_matchCase", NP)!.GetValue(view) as Avalonia.Controls.Primitives.ToggleButton;
        Assert.NotNull(findBox);
        Assert.NotNull(replaceBox);
        Assert.NotNull(replaceRow);
        Assert.NotNull(matchCase);
        Assert.False(replaceRow!.IsVisible);
        Assert.False(matchCase!.IsChecked == true);

        // Alt+C from findBox toggles MatchCase
        findBox!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Alt });
        Assert.True(matchCase.IsChecked == true);

        // Ctrl+H from findBox opens replace row
        findBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.H, KeyModifiers = KeyModifiers.Control });
        Assert.True(replaceRow.IsVisible);

        // Alt+C from replaceBox toggles MatchCase back off
        replaceBox!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.C, KeyModifiers = KeyModifiers.Alt });
        Assert.False(matchCase.IsChecked == true);
    }

    // ---- 8. Review of #115/#116 (2026-12-16) ----

    // A hex string closing right where the dictionary does (`<ab>>>`) was read as the dictionary's own `>>`, so the
    // stream after it went unrecognized and its glyphs could be dropped from the subset font.
    [Fact]
    public void PdfFontSubsetter_HexStringBeforeDictionaryClose_StillFindsTheStream()
    {
        var pdfObjType = typeof(PdfFontSubsetter).GetNestedType("PdfObject", BindingFlags.NonPublic)!;
        var parseObject = typeof(PdfFontSubsetter).GetMethod("ParseObject", BindingFlags.NonPublic | BindingFlags.Static)!;
        const string pdfText = "7 0 obj\n<< /Length 4 /ID <ab>>>stream\nabcd\nendstream\nendobj\n";
        var obj = Activator.CreateInstance(pdfObjType)!;
        pdfObjType.GetField("Number")!.SetValue(obj, 7);
        pdfObjType.GetField("Start")!.SetValue(obj, 0);
        pdfObjType.GetField("End")!.SetValue(obj, pdfText.Length);

        Assert.True((bool)parseObject.Invoke(null, new object[] { pdfText, obj })!);
        Assert.Equal(4, (int)pdfObjType.GetField("DataLength")!.GetValue(obj)!);
        Assert.Equal(pdfText.IndexOf("abcd", StringComparison.Ordinal), (int)pdfObjType.GetField("DataStart")!.GetValue(obj)!);
    }

    // #115 narrowed the accepted picture types to a list and left the icon type out, so a stated image/x-icon was
    // rewritten as image/png on every save — unlike 1.4.1 and the WinUI port, which keep it.
    [Theory]
    [InlineData("image/x-icon")]
    [InlineData("image/vnd.microsoft.icon")]
    public void ImageMime_Safe_KeepsTheIconType(string mime)
    {
        var ico = new byte[] { 0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 0, 0, 0, 0, 22, 0, 0, 0 };
        Assert.Equal(mime, ImageMime.Safe(mime, ico));
    }
}
