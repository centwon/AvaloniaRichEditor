using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Regression tests for the P1 performance, model/formatter correctness, UX, theme, and accessibility improvements.
public class AuditP1FixesTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static void Select(RichEditor ed, Paragraph p, int from, int to)
    {
        typeof(RichEditor).GetField("_selectionStart", NP)!.SetValue(ed, new TextPointer(p, from));
        typeof(RichEditor).GetField("_selectionEnd", NP)!.SetValue(ed, new TextPointer(p, to));
        typeof(RichEditor).GetField("_caretPosition", NP)!.SetValue(ed, new TextPointer(p, to));
    }

    // ---- Batch P1-A: Performance & memory ----

    [AvaloniaFact]
    public void PagedChrome_MeasureOverride_PopulatesBlockMap()
    {
        var doc = new FlowDocument();
        for (int i = 0; i < 30; i++)
            doc.Blocks.Add(TestHelpers.Para(new Run { Text = $"Paragraph {i}" }));
        var ed = new RichEditor
        {
            Document = doc,
            ViewMode = RichEditorViewMode.Page,
            PageSize = RichEditorPageSize.A4,
            ShowPageBoundaries = true,
        };
        using var host = InteractionHost.Create(ed);
        host.Render();

        bool valid = (bool)typeof(RichEditor).GetField("_blockMapValid", NP)!.GetValue(ed)!;
        var starts = (double[]?)typeof(RichEditor).GetField("_blockStarts", NP)!.GetValue(ed);
        Assert.True(valid);
        Assert.NotNull(starts);
        Assert.Equal(ed.Document!.Blocks.Count + 1, starts!.Length);
    }

    [AvaloniaFact]
    public void ReplaceAll_SinglePass_ReplacesAllMatchesInOneUndoStep()
    {
        var p1 = TestHelpers.Para(new Run { Text = "aaa foo foo" });
        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Para.Inlines.Clear();
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "foo in cell" });
        var ed = new RichEditor { Document = TestHelpers.Doc(p1, tb) };
        using var host = InteractionHost.Create(ed);

        int count = ed.ReplaceAll("foo", "bar\r\nbaz", matchCase: true);
        Assert.Equal(3, count);
        Assert.Equal("aaa bar\nbaz bar\nbaz", p1.Text());
        Assert.Equal("bar\nbaz in cell", tb.Cells[0][0].Para.Text());

        // Non-overlapping match rule ("aaa" replacing "aa" -> "b" yields "ba").
        int overlapCount = ed.ReplaceAll("aa", "b", matchCase: true);
        Assert.Equal(1, overlapCount);
        Assert.StartsWith("ba ", p1.Text());

        ed.Undo();
        Assert.StartsWith("aaa ", ed.Document!.Blocks.OfType<Paragraph>().First().Text());
        ed.Undo();
        Assert.Equal("aaa foo foo", ed.Document!.Blocks.OfType<Paragraph>().First().Text());
    }

    [AvaloniaFact]
    public void ParagraphTextSource_ManyStyledRuns_MeasuresAndHitTestsAccurately()
    {
        var p = new Paragraph();
        for (int i = 0; i < 400; i++)
            p.Inlines.Add(new Run { Text = "ab", FontWeight = i % 2 == 0 ? FontWeight.Bold : FontWeight.Normal });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        host.Render();

        Assert.True(ed.DesiredSize.Height > 10);
        Assert.Equal(800, p.Text().Length);

        // Exercise forward and backward hit-tests across the 400-run paragraph to verify ParagraphTextSource cursor/binary search.
        var hitMethod = typeof(RichEditor).GetMethod("GetPositionFromPoint", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var posEnd = (TextPointer)hitMethod.Invoke(ed, [new Point(750, Math.Max(4, ed.DesiredSize.Height - 50))])!;
        var posStart = (TextPointer)hitMethod.Invoke(ed, [new Point(12, 4)])!;
        var posMid = (TextPointer)hitMethod.Invoke(ed, [new Point(200, Math.Max(4, ed.DesiredSize.Height / 2))])!;
        Assert.Same(p, posEnd.Paragraph);
        Assert.Same(p, posStart.Paragraph);
        Assert.Same(p, posMid.Paragraph);
        Assert.True(posStart.Offset < posMid.Offset);
        Assert.True(posMid.Offset < posEnd.Offset);
    }

    [Fact]
    public void RtfWriter_DoesNotEagerlyDecodeRawImageBytes()
    {
        var ib = new ImageBlock { Width = 20, Height = 20 };
        ib.SetImageData(OnePixelPng, "image/png");
        var ii = new InlineImage { Width = 16, Height = 16 };
        ii.SetImageData(OnePixelPng, "image/png");
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "a" }, ii), ib);

        string rtf = RtfDocumentFormatter.Write(doc);

        Assert.Contains(@"\pngblip", rtf);
        Assert.Null(ib.CachedBitmap);
        Assert.Null(ii.CachedBitmap);
    }

    // ---- Batch P1-B: Model & formatter correctness ----

    [Fact]
    public void TextPointer_CompareTo_IsAntisymmetricForDetachedAndCrossDocumentPointers()
    {
        var detached = new Paragraph { Inlines = { new Run { Text = "x" } } };
        var pA = TestHelpers.Para(new Run { Text = "a" });
        var docA = TestHelpers.Doc(pA);
        var pB = TestHelpers.Para(new Run { Text = "b" });
        var docB = TestHelpers.Doc(pB);
        _ = (docA, docB);

        var ptrDetached = new TextPointer(detached, 0);
        var ptrA = new TextPointer(pA, 0);
        var ptrB = new TextPointer(pB, 0);

        Assert.Equal(-ptrA.CompareTo(ptrDetached), ptrDetached.CompareTo(ptrA));
        Assert.Equal(-ptrB.CompareTo(ptrA), ptrA.CompareTo(ptrB));
        Assert.NotEqual(0, ptrA.CompareTo(ptrDetached));
        Assert.NotEqual(0, ptrA.CompareTo(ptrB));
    }

    [Fact]
    public void TextRange_MergeParagraphs_DoesNotCarryZombieEmptyRun_AndGuardsNullAndNegativeOffset()
    {
        var p1 = TestHelpers.Para(new Run { Text = "Hello", FontWeight = FontWeight.Bold, FontSize = 20 });
        var p2 = TestHelpers.Para(new Run { Text = "World", FontWeight = FontWeight.Normal, FontSize = 10 });
        var doc = TestHelpers.Doc(p1, p2);

        // Delete "lo\nWorld" -> empties p2 and merges into p1.
        new TextRange(new TextPointer(p1, 3), new TextPointer(p2, 5)).Delete();
        Assert.Single(doc.Blocks);
        Assert.Equal("Hel", p1.Text());

        // Now delete remaining "Hel" -> emptied p1 must keep Bold 20pt, not p2's Normal 10pt.
        new TextRange(new TextPointer(p1, 0), new TextPointer(p1, 3)).Delete();
        var kept = Assert.Single(p1.Inlines.OfType<Run>());
        Assert.Equal(FontWeight.Bold, kept.FontWeight);
        Assert.Equal(20, kept.FontSize);

        // Null constructor argument throws ArgumentNullException, not delayed NRE.
        Assert.Throws<ArgumentNullException>(() => new TextRange(new TextPointer(p1, 0), null!));
        // Negative offset does not throw ArgumentOutOfRangeException.
        Assert.Equal("", new TextRange(new TextPointer(p1, -5), new TextPointer(p1, 0)).GetText());
    }

    [Fact]
    public void DocumentSerializer_DividerIndentRoundTrips_MajorVersionOverflowRejected_AndDeepTablesFlattened()
    {
        var div = new DividerBlock { Indent = 40 };
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "a" }), div);
        var back = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(doc));
        var backDiv = Assert.Single(back.Blocks.OfType<DividerBlock>());
        Assert.Equal(40, backDiv.Indent);

        // Overflowing major version string must be rejected as newer than SupportedMajorVersion.
        Assert.Throws<JsonException>(() =>
            DocumentSerializer.DeserializeDocument("{\"Version\":\"999999999999999999999.0\",\"Blocks\":[]}"));
        Assert.Throws<JsonException>(() =>
            DocumentSerializer.DeserializeDocument("{\"Version\":3000000000,\"Blocks\":[]}"));

        // Table nested deeper than TableNesting.Max (32) is flattened on FromDto.
        var root = new TableBlock(1, 1);
        var cur = root;
        for (int i = 0; i < TableNesting.Max + 4; i++)
        {
            var inner = new TableBlock(1, 1);
            cur.Cells[0][0].Blocks.Add(inner);
            cur = inner;
        }
        cur.Cells[0][0].Para.Inlines.Add(new Run { Text = "deep" });
        var deepDoc = TestHelpers.Doc(root);
        var loaded = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(deepDoc));
        var loadedRoot = Assert.Single(loaded.Blocks.OfType<TableBlock>());
        Assert.True(TableNesting.Height(loadedRoot) <= TableNesting.Max);
    }

    [AvaloniaFact]
    public void FormattingApis_IgnoreNonFiniteValues_AndClampHeadingLevel()
    {
        var p = TestHelpers.Para(new Run { Text = "hello", FontSize = 12 });
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        using var host = InteractionHost.Create(ed);
        Select(ed, p, 0, 5);

        ed.SetFontSize(double.NaN);
        ed.SetFontSize(double.PositiveInfinity);
        ed.SetFontSize(-4);
        Assert.Equal(12, p.Inlines.OfType<Run>().Single().FontSize);

        ed.Indent(double.NaN);
        ed.Indent(double.PositiveInfinity);
        Assert.Equal(0, p.Indent);

        ed.SetLineHeight(double.PositiveInfinity);
        ed.SetLineHeight(-10);
        Assert.True(double.IsNaN(p.LineHeight));

        ed.SetLineSpacing(double.PositiveInfinity);
        ed.SetLineSpacing(0);
        Assert.True(double.IsNaN(p.LineSpacing));

        ed.SetHeading(99);
        Assert.Equal(6, p.HeadingLevel);
        ed.SetHeading(-3);
        Assert.Equal(0, p.HeadingLevel);

        Assert.Throws<ArgumentOutOfRangeException>(() => ed.RenderPrintPage(0, dpi: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ed.RenderPrintPage(0, dpi: 0));
    }

    // ---- Batch P1-C: UX, theme, accessibility ----

    [AvaloniaFact]
    public void RichEditorAutomationPeer_IgnoresSetValueWhenDisabled()
    {
        var ed = new RichEditor { Document = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "original" })), IsEnabled = false };
        var peer = new RichEditorAutomationPeer(ed);

        peer.SetValue("mutated");

        Assert.Equal("original", ed.GetPlainText());
    }

    [AvaloniaFact]
    public void RichEditorToolbar_SpacingBoxLostFocusUnchanged_OffListFontSize_AndAutomationNames()
    {
        var p = TestHelpers.Para(new Run { Text = "hello", FontSize = 13 }); // 13pt is not in standard FontSizes
        var ed = new RichEditor { Document = TestHelpers.Doc(p) };
        var (host, toolbar) = InteractionHost.CreateWithToolbar(ed);
        using var _ = host;
        ed.MarkSaved();
        Select(ed, p, 1, 1);
        toolbar.GetType().GetMethod("Sync", NP)!.Invoke(toolbar, null);

        // Off-list font size clears _sizeCombo.SelectedItem instead of keeping a stale selection.
        var sizeCombo = (ComboBox)typeof(RichEditorToolbar).GetField("_sizeCombo", NP)!.GetValue(toolbar)!;
        Assert.Null(sizeCombo.SelectedItem);

        // Focusing & leaving _spacingBox on default 160% must not push an undo step or modify the document.
        var spacingBox = (TextBox)typeof(RichEditorToolbar).GetField("_spacingBox", NP)!.GetValue(toolbar)!;
        spacingBox.Focus();
        host.Pump();
        ed.Focus();
        host.Pump();
        Assert.False(ed.CanUndo);
        Assert.False(ed.IsModified);
        Assert.True(double.IsNaN(p.LineSpacing));

        // Tipped toolbar buttons automatically receive AutomationProperties.Name for screen readers.
        var tippedButtons = toolbar.GetVisualDescendants().OfType<Button>()
            .Where(b => ToolTip.GetTip(b) is string s && s.Length > 0)
            .ToList();
        Assert.NotEmpty(tippedButtons);
        Assert.All(tippedButtons, b => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(b))));
    }

    [AvaloniaFact]
    public void RichEditorView_ZoomUpdatesMinHeight_FindBarRelocalizes_AndReadOnlyHidesReplaceRow()
    {
        string saved = RichEditorLocalization.Language;
        try
        {
            RichEditorLocalization.Language = "en";
            var view = new RichEditorView();
            using var host = InteractionHost.CreateWithView(view);

            view.ZoomFactor = 1.0;
            host.Pump();
            double minAt100 = view.Editor.MinHeight;

            view.ZoomFactor = 2.0;
            host.Pump();
            double minAt200 = view.Editor.MinHeight;
            Assert.True(minAt200 < minAt100, $"Expected MinHeight to shrink when zooming in ({minAt100} -> {minAt200})");

            // Open find bar with replace, switch language -> placeholders/tooltips update.
            view.ShowFindBar(withReplace: true);
            host.Pump();
            var findBox = (TextBox)typeof(RichEditorView).GetField("_findBox", NP)!.GetValue(view)!;
            var replaceRow = (StackPanel)typeof(RichEditorView).GetField("_replaceRow", NP)!.GetValue(view)!;
            Assert.Equal(RichEditorLocalization.GetString("Find"), findBox.PlaceholderText);
            Assert.True(replaceRow.IsVisible);

            RichEditorLocalization.Language = "ko";
            host.Pump();
            Assert.Equal(RichEditorLocalization.GetString("Find"), findBox.PlaceholderText);

            // Flipping IsReadOnly = true while FindBar is open hides the replace row.
            view.Editor.IsReadOnly = true;
            host.Pump();
            Assert.False(replaceRow.IsVisible);
        }
        finally
        {
            RichEditorLocalization.Language = saved;
        }
    }
}
