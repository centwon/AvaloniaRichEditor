using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;

namespace AvaloniaRichEditor.Controls;

// Clipboard paste + external-content ingestion (HTML/CF_HTML, image, Excel/TSV->table) and drag-drop.
// Part of RichEditor (split out of the main file for readability).
public partial class RichEditor  // doc comment lives on the primary declaration in RichEditor.cs
{
    private int _pasteGeneration;

    // Where a paste goes, whoever asks for it: the menu's and a host's left a picture or inline table held selected, as the
    // keys do not, and the next Backspace took that instead of the pasted text.
    private void PrepareToPaste()
    {
        DismissBlockCaret();
        EnsureCaret();
        if (!HasBlockSelection) return;
        _selectedBlock = null;
        _selectedInline = null;
        _selectedInlineTable = null;
        InvalidateVisual();
    }

    /// <summary>Pastes from the system clipboard. Priority: what was copied in this editor → RTF → HTML → a picture →
    /// text in tab-separated columns, as a table → plain text.</summary>
    public async Task PasteFromClipboardAsync()
    {
        if (Document == null || IsReadOnly) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        PrepareToPaste();
        // Every await below can outlast a change of document, read-only switch, or a newer paste (a pasted
        // page's pictures download for up to 5 s); stale pastes must not mutate the document out of order.
        var pasteInto = Document;
        int pasteGen = ++_pasteGeneration;
        bool Stale() => !ReferenceEquals(Document, pasteInto) || IsReadOnly || pasteGen != _pasteGeneration;
        string? text = null;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
        if (Stale()) return;

        // 1. Internal rich clipboard: if the system text still matches what we last copied
        //    in-app, paste the formatted version (blocks/tables when available, else runs).
        //    Skipped when rich paste is disabled (Basic mode) — falls through to plain text below.
        if (AllowRichPaste && _internalClipboardText != null && text == _internalClipboardText &&
            (_internalClipboardBlocks != null || _internalClipboard != null))
        {
            // Adapted to AllowImages/AllowTables (see AdaptToCapabilities) on a COPY — the retained
            // clipboard lists stay exactly as they were copied.
            var incoming = new FlowDocument();
            if (_internalClipboardBlocks != null)
                foreach (var b in _internalClipboardBlocks) incoming.Blocks.Add((Block)b.Clone());
            else
            {
                var line = new Paragraph();
                foreach (var inl in _internalClipboard!) line.Inlines.Add((Inline)inl.Clone());
                incoming.Blocks.Add(line);
            }
            incoming = AdaptToCapabilities(incoming, out bool emptied);
            if (emptied) return; // everything it held is disallowed here: nothing to paste
            PushUndo();
            if (_internalClipboardBlocks != null)
                InsertBlocks(new System.Collections.Generic.List<Block>(incoming.Blocks));
            else
            {
                var pasted = (Paragraph)incoming.Blocks[0];
                InsertInlines(pasted.Inlines);
                // Part of a line brings no paragraph format along, but its tabs are nothing without their stops: a line that
                // was empty takes them, unless it has its own.
                if (_internalClipboardTabStops is { Count: > 0 } stops && BuildPlain(pasted).Contains('\t')
                    && _caretPosition.Paragraph is { TabStops.Count: 0 } into && GetParagraphLength(into) == GetParagraphLength(pasted))
                    into.TabStops = stops;
            }
            ResetCaretBlink(); // caret sits at the end of the pasted content — scroll it into view
            return;
        }

        // 2. External RTF (Word/HWP): tried before CF_HTML because RTF embeds image bytes, whereas
        //    Word's CF_HTML only references temp files that may already be gone. Browsers don't put
        //    RTF on the clipboard, so their HTML path (below) is unaffected.
        string? rtf = AllowRichPaste ? await TryGetRtfAsync(clipboard) : null;
        if (Stale()) return;
        if (!string.IsNullOrEmpty(rtf) && Formatters.RtfDocumentFormatter.LooksLikeRtf(rtf))
        {
            try
            {
                var parsedRtf = Formatters.RtfDocumentFormatter.Parse(rtf!);
                if (!IsEmptyContent(parsedRtf))
                {
                    // HWP and Word often embed pictures as WMF/EMF, which this reader cannot decode, so the pictures
                    // were lost although the HTML flavour beside it carried them. When the RTF clearly had pictures
                    // and none came through, the HTML is taken if IT yields one; otherwise the RTF stays (its tables
                    // are better). From the WinUI port. (Code review 2026-11-01.)
                    if (AllowImages && !HasAnyImage(parsedRtf) && rtf!.Contains(@"\pict", StringComparison.Ordinal))
                    {
                        try
                        {
                            string? html0 = await TryGetHtmlAsync(clipboard);
                            if (Stale()) return;
                            if (!string.IsNullOrWhiteSpace(html0))
                            {
                                var hd = await Formatters.HtmlDocumentFormatter.ParseHtmlAsync(ExtractHtmlFragment(html0!), AllowImages && AllowLocalFileImages, AllowImages && AllowRemoteImagesOnPaste);
                                if (Stale()) return;
                                if (HasAnyImage(hd)) parsedRtf = FitWebTables(hd);
                            }
                        }
                        catch (Exception ex) { RichEditorDiagnostics.Report(ex); } // keep the RTF result
                    }
                    parsedRtf = AdaptToCapabilities(parsedRtf, out bool emptiedRtf);
                    if (emptiedRtf) return;
                    PushUndo();
                    InsertParsedDocument(parsedRtf);
                    ResetCaretBlink();
                    return;
                }
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); } // fall through to HTML/plain
        }

        // 3. External HTML (from browsers, Word, etc.): parse and insert with formatting.
        string? html = AllowRichPaste ? await TryGetHtmlAsync(clipboard) : null;
        if (Stale()) return;
        if (!string.IsNullOrEmpty(html))
        {
            // Malformed/exotic HTML can make the parser throw; fall through to the plain-text
            // fallback below instead of letting the exception escape this fire-and-forget task.
            try
            {
                string fragment = ExtractHtmlFragment(html!);
                // Async: remote images download off the UI thread so a slow network can't freeze
                // the paste (model build stays on the UI thread inside ParseHtmlAsync).
                var parsed = await Formatters.HtmlDocumentFormatter.ParseHtmlAsync(fragment, AllowImages && AllowLocalFileImages, AllowImages && AllowRemoteImagesOnPaste);
                if (Stale()) return;
                // One that gives nothing (a picture that could not be read: Chrome's "Copy image" is one <img> beside the
                // bitmap) deleted the selection, put in nothing, and the bitmap was never tried.
                if (!IsEmptyContent(parsed))
                {
                    parsed = AdaptToCapabilities(parsed, out bool emptiedHtml);
                    if (emptiedHtml) return;
                    PushUndo();
                    InsertParsedDocument(FitWebTables(parsed));
                    ResetCaretBlink(); // caret sits at the end of the pasted content — scroll it into view
                    return;
                }
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); } // fall back to plain text
        }

        // 4. Bitmap image on the clipboard (e.g. a screenshot or copied picture). Images copied
        //    in-app carry a meta string restoring inline-ness and display size.
        // 4 and 5 are rich pastes too: with AllowRichPaste off, a picture and spreadsheet cells went in as a picture and
        // a table (1.4.0 audit; the WinUI control's rule).
        var (clipImage, clipBytes, clipMeta) = AllowRichPaste && AllowImages
            ? await TryGetImageAsync(clipboard)
            : ((Avalonia.Media.Imaging.Bitmap?)null, (byte[]?)null, (string?)null);
        if (Stale()) { clipImage?.Dispose(); return; }
        // Like every other paste, 4 and 5 REPLACE a selection — in the same undo step as the insert. They went in
        // beside it and the selected text stayed (round 34).
        if (clipImage != null)
        {
            var meta = ParseImageMeta(clipMeta);
            PushUndo();
            if (_selectionStart != _selectionEnd) DeleteSelectionCore();
            if (meta is { Inline: true } im && clipBytes != null)
            {
                clipImage.Dispose();
                InsertInlineImageAtCaret(clipBytes, im.W, im.H);
            }
            else if (clipBytes != null)
            {
                clipImage.Dispose();
                // Our own picture (it has the meta) goes back as it was; one from elsewhere comes in.
                InsertImageBytes(meta == null ? ImageInfo.Upright(clipBytes) : clipBytes, meta?.W ?? 0, meta?.H ?? 0, pushUndo: false); // keep the original encoding
            }
            else
            {
                var scaled = Downscale(clipImage);
                if (!ReferenceEquals(scaled, clipImage)) clipImage.Dispose();
                InsertBitmapBlock(scaled, pushUndo: false); // raw Bitmap object: no bytes to keep
            }
            ResetCaretBlink(); // image lands just after the caret block — scroll there
            return;
        }

        // 5. Tab-separated text (e.g. Excel/HWP cells copied without HTML) -> fill cells when inside a table, else rebuild as a table.
        if (AllowRichPaste && AllowTables && !string.IsNullOrEmpty(text) && LooksTabular(text))
        {
            PushUndo();
            InsertTableFromTsv(text);
            ResetCaretBlink(); // table lands just after the caret block — scroll there
            return;
        }

        // 6. Plain text fallback.
        if (!string.IsNullOrEmpty(text))
        {
            PushUndo();
            InsertPlainText(text);
            ResetCaretBlink(); // caret sits at the end of the pasted text — scroll it into view
        }
    }

    // Plain text from the clipboard: one line goes in as typed text; several become paragraphs, one per line, with the
    // caret paragraph's format and the caret's character format (PlainLineParagraphs, then the paste splice) — so lines
    // pasted into a list item are list items. They went into one paragraph with line breaks, where the WinUI control
    // made paragraphs (2026-11-09). The caller pushed the undo step.
    internal void InsertPlainText(string text)
    {
        text = NormalizeLineBreaks(text);
        if (!text.Contains('\n') || Document == null || IsReadOnly) { TypeText(text); return; }
        if (_selectionStart != _selectionEnd) DeleteSelectionCore();
        if (_caretPosition.Paragraph is not { } p) return;
        var lines = PlainLineParagraphs(text, p, _caretPosition.Offset);
        // A format turned on at the caret is for the text put in next, as when one line is (TypeText).
        if (_pendingCaretStyles is { } pend)
        {
            _pendingCaretStyles = null;
            foreach (var line in lines)
                foreach (var inline in ((Paragraph)line).Inlines)
                    foreach (var a in pend) a((Run)inline);
        }
        InsertBlocksAtCaret(lines);
    }

    // Plain text of several lines as paragraphs to splice in at the caret: one per line, each with the format of the
    // paragraph the caret is in and the character format typing there would use (TypingSource; an empty heading's
    // preset) — so lines pasted into a list item are list items, as in Word. A link at the caret does not carry over.
    // One rule for both controls (2026-11-09).
    private static List<Block> PlainLineParagraphs(string text, Paragraph caretParagraph, int offset)
    {
        var (src, _, _, _) = TypingSource(caretParagraph, offset);
        var blocks = new List<Block>();
        foreach (var line in text.Split('\n'))
        {
            var p = new Paragraph();
            p.CopyFormatFrom(caretParagraph);
            var run = src != null ? (Run)src.Clone() : new Run();
            if (src == null && HeadingStyle.IsHeading(caretParagraph.HeadingLevel)) HeadingStyle.ApplyPreset(run, caretParagraph.HeadingLevel);
            run.Text = line;
            run.NavigateUri = null;
            run.Parent = p;
            p.Inlines.Add(run);
            blocks.Add(p);
        }
        return blocks;
    }

    // Ctrl+Shift+V: pastes the clipboard's plain text only, ignoring rich/HTML/image formats
    // (and the TSV-to-table heuristic — "paste as plain text" must never build structure).
    private async Task PastePlainTextAsync()
    {
        if (Document == null || IsReadOnly) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;
        PrepareToPaste();
        var pasteInto = Document;
        int pasteGen = ++_pasteGeneration;
        string? text = null;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
        if (string.IsNullOrEmpty(text)) return;
        // As PasteFromClipboardAsync: the await can outlast a document swap, read-only switch, or newer paste.
        if (!ReferenceEquals(Document, pasteInto) || IsReadOnly || pasteGen != _pasteGeneration) return;
        PushUndo();
        InsertPlainText(text);
        ResetCaretBlink();
    }

    // Heuristic for "this plain text is a copied spreadsheet grid". Every non-empty line must
    // contain a tab (a grid has uniform columns) and at least one line must have 2+ non-empty
    // cells — otherwise tab-indented prose/code ("\tfoo" splits into ["", "foo"]) would paste
    // as a bogus table. (internal for test coverage.)
    internal static bool LooksTabular(string text)
    {
        bool anyMultiCell = false;
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (line.Length == 0) continue;
            if (!line.Contains('\t')) return false;
            int nonEmpty = 0;
            foreach (var f in line.Split('\t')) if (!string.IsNullOrWhiteSpace(f)) nonEmpty++;
            if (nonEmpty >= 2) anyMultiCell = true;
        }
        return anyMultiCell;
    }

    internal void InsertTableFromTsv(string text)
    {
        if (Document == null) return;
        var lines = new List<string>(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
        lines.RemoveAll(l => l.Length == 0);
        if (lines.Count == 0) return;
        // The rows are the lines; another break character inside a field is a line break in that cell.
        for (int i = 0; i < lines.Count; i++) lines[i] = NormalizeLineBreaks(lines[i]);

        // When pasting inside a table (either with a cell block selected or the caret in a cell), fill the
        // existing table's cells starting at the target anchor cell (growing rows at the bottom if needed)
        // rather than nesting a new table inside the cell.
        if (CellBlockTable() is { } blockTb && SelectedCellRange(blockTb) is { } rg)
        {
            FillTableCellsFromTsv(blockTb, rg.r0, rg.c0, lines);
            return;
        }
        // A selection that reaches into the table from outside it is replaced, as any paste replaces the selection,
        // and the grid goes in as a new table (the WinUI control's rule, 2026-12-03). A selection inside the table
        // is not deleted: filling replaces the caret cell whole.
        // Either way across the table's edge: a selection from a cell to past the table left the caret in the cell once
        // deleted, and filling that cell took its unselected text too (1.4.0 audit).
        bool acrossTheTable = _selectionStart != _selectionEnd
            && !ReferenceEquals(_selectionStart.Paragraph is { } sp ? FindCell(sp)?.tb : null,
                                _selectionEnd.Paragraph is { } ep ? FindCell(ep)?.tb : null);
        if (acrossTheTable) DeleteSelectionCore();
        if (!acrossTheTable && _caretPosition.Paragraph is { } cp && FindCell(cp) is { } loc)
        {
            FillTableCellsFromTsv(loc.tb, loc.r, loc.c, lines);
            return;
        }

        if (_selectionStart != _selectionEnd) DeleteSelectionCore();
        if (!TableNesting.CanInsertAt(_caretPosition.Paragraph))
        {
            InsertPlainText(text);
            return;
        }

        // The constructor builds Cells/ColumnWidths/span grids consistently; just fill the cells'
        // text in place (rebuilding Cells alone would desync the span grids). Within the bounds every other importer applies.
        int cols = new ImportCellBudget().Columns(lines.Count, lines.Max(ValuesIn), lines.Sum(l => (long)ValuesIn(l)));
        var tb = new TableBlock(lines.Count, cols);
        for (int r = 0; r < lines.Count; r++)
        {
            var parts = lines[r].Split('\t');
            for (int c = 0; c < cols; c++)
                ((Run)tb.Cells[r][c].Para.Inlines[0]).Text = c < parts.Length ? parts[c] : "";
        }
        InsertBlockAtCaret(tb);
    }

    private static int ValuesIn(string line) => line.Count(c => c == '\t') + 1;

    private void FillTableCellsFromTsv(TableBlock tb, int startRow, int startCol, List<string> lines)
    {
        var (r0, c0) = tb.AnchorOf(startRow, startCol);
        Paragraph? lastPara = null;
        int r = r0;
        // As many rows as the lines take; short lines to a wide table within the bound of ImportCellBudget, and the lines
        // past it are dropped (as the WinUI control).
        long room = (TableBlock.MaxImportCells + 2 * lines.Sum(l => (long)ValuesIn(l))) / Math.Max(1, tb.Columns);
        tb.AppendRows((int)Math.Min(room, r0 + lines.Count - tb.Rows));
        for (int li = 0; li < lines.Count && r < tb.Rows; li++)
        {
            var parts = lines[li].Split('\t');
            int c = c0;
            for (int pi = 0; pi < parts.Length && c < tb.Columns; pi++)
            {
                var (ar, ac) = tb.AnchorOf(r, c);
                var (cs, _) = tb.SpanOf(ar, ac);
                if (ar == r)
                {
                    var cell = tb.Cells[ar][ac];
                    SetCellTextPreservingFormat(cell, parts[pi]);
                    lastPara = cell.Para;
                }
                c = ac + Math.Max(1, cs);
            }
            r++;
        }
        _cellBlockMark = null;
        UpdateParents(Document!);
        InvalidateTableChain(tb);
        InvalidateMeasure();
        InvalidateVisual();
        if (lastPara != null)
        {
            int len = GetParagraphLength(lastPara);
            _caretPosition = new TextPointer(lastPara, len);
            CollapseSelectionToCaret();
            MarkTextChanged();
            NotifyStatus();
        }
    }

    private static void SetCellTextPreservingFormat(TableCell cell, string val)
    {
        Paragraph? firstPara = null;
        foreach (var b in cell.Blocks) if (b is Paragraph fp) { firstPara = fp; break; }
        var (srcRun, _, _, _) = firstPara != null ? TypingSource(firstPara, 0) : (null, -1, 0, false);
        var p = new Paragraph { Parent = cell };
        if (firstPara != null) p.CopyFormatFrom(firstPara);
        var run = srcRun != null ? (Run)srcRun.Clone() : new Run();
        if (srcRun == null && HeadingStyle.IsHeading(p.HeadingLevel))
            HeadingStyle.ApplyPreset(run, p.HeadingLevel);
        run.Text = val;
        run.NavigateUri = null;
        run.Parent = p;
        p.Inlines.Add(run);
        cell.Blocks.Clear();
        cell.Blocks.Add(p);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = (!IsReadOnly && AllowImages && e.DataTransfer.Contains(DataFormat.File)) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (IsReadOnly || !AllowImages) return;
        if (e.DataTransfer.TryGetFiles() is not { } files) return;
        DropPictures(MapViewToDoc(e.GetPosition(this)), files.Select(f => f.Path?.LocalPath));
    }

    // Picture files dropped at `point` (document space) go in there. They went in at the caret, wherever that had been before
    // the drag, or after a picture or table held selected.
    internal void DropPictures(Point point, IEnumerable<string?> paths)
    {
        if (Document == null || IsReadOnly || !AllowImages) return;
        if (GetPositionFromPoint(point) is { Paragraph: not null } at)
        {
            _selectedBlock = null;
            _caretBlock = null;
            _selectedInline = null;
            _selectedInlineTable = null;
            _editRun = EditRunKind.None;
            _caretPosition = at;
            CollapseSelectionToCaret();
        }
        bool first = true; // one drop, one undo step
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path)) continue;
            try
            {
                // Bounded as a package's pictures are: a dropped multi-gigabyte file was read whole before the
                // decoder could refuse it.
                if (new System.IO.FileInfo(path).Length > DocumentPackage.MaxPictureBytes) continue;
                if (InsertImageBytes(ImageInfo.Upright(System.IO.File.ReadAllBytes(path)), 0, 0, pushUndo: first)) first = false;
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
        }
    }

    /// <summary>Inserts an image from its original encoded bytes (JPEG/PNG/...), keeping them as
    /// the document's data (<see cref="ImageBlock.RawBytes"/>) so saving never re-encodes. Prefer
    /// this over <see cref="InsertImage"/> when the encoded bytes are available. Oversized images
    /// are downscaled once here (PNG); later drag-handle resizes only change Width/Height. A photograph its
    /// camera says to turn (EXIF) is turned here, and encoded again.</summary>
    public void InsertImageBytes(byte[] bytes) => InsertImageBytes(ImageInfo.Upright(bytes), 0, 0);

    /// <summary>Inserts an image as its own block at the caret, from its encoded bytes; the same as
    /// <see cref="InsertImageBytes(byte[])"/>, with the image's MIME type when the host knows it (else it is read from
    /// the bytes). The name and signature the WinUI control has.</summary>
    public void InsertImageBlock(byte[] bytes, string? mimeType = null) => InsertImageBytes(ImageInfo.Upright(bytes), 0, 0, mimeType: mimeType);

    // Core insert with an optional display size (used by paste to restore the copied image's size;
    // 0 = natural size). `pushUndo` false: the caller has taken the checkpoint (paste, which deletes the
    // selection in the same step). False when nothing went in, and no checkpoint was taken.
    private bool InsertImageBytes(byte[] bytes, double displayW, double displayH, bool pushUndo = true, string? mimeType = null)
    {
        if (Document == null || IsReadOnly || !AllowImages) return false;
        Avalonia.Media.Imaging.Bitmap bmp;
        try { bmp = ImageInfo.Decode(bytes); } // bounded: see ImageInfo.MaxDecodePixels
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return false; }

        Avalonia.Media.Imaging.Bitmap? scaled = null;
        ImageBlock ib;
        try
        {
            scaled = Downscale(bmp);
            var (w, h) = CapToContentWidth(
                displayW > 0 ? displayW : scaled.Size.Width,
                displayH > 0 ? displayH : scaled.Size.Height);
            ib = new ImageBlock { Width = w, Height = h };
            if (!ReferenceEquals(scaled, bmp))
            {
                using var ms = new System.IO.MemoryStream();
                scaled.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                ib.SetImageData(ms.ToArray(), "image/png"); // not seeded: drawn from ImageDisplayCache
            }
            else
            {
                ib.SetImageData(bytes, mimeType ?? ImageMime.Detect(bytes));
            }
        }
        finally
        {
            if (scaled != null && !ReferenceEquals(scaled, bmp)) scaled.Dispose();
            bmp.Dispose();
        }

        if (pushUndo) PushUndo();
        InsertBlockAtCaret(ib);
        InvalidateVisual();
        return true;
    }

    // Scales an image down to fit within maxW x maxH (keeping aspect ratio).
    private static Avalonia.Media.Imaging.Bitmap Downscale(Avalonia.Media.Imaging.Bitmap bmp, int maxW = 1920, int maxH = 1080)
    {
        var ps = bmp.PixelSize;
        if (ps.Width <= maxW && ps.Height <= maxH) return bmp;
        double ratio = Math.Min((double)maxW / ps.Width, (double)maxH / ps.Height);
        var size = new PixelSize(Math.Max(1, (int)(ps.Width * ratio)), Math.Max(1, (int)(ps.Height * ratio)));
        try { return bmp.CreateScaledBitmap(size, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return bmp; }
    }

    // Application-private clipboard formats: the image's original encoded bytes (so an in-editor
    // copy/paste round-trips without re-encoding) plus a small meta string "inline;width;height"
    // (so an inline image pastes back as inline, keeping its display size). A decoded Bitmap is
    // written alongside them for other applications.
    private static readonly DataFormat<byte[]> AreImageFormat =
        DataFormat.CreateBytesApplicationFormat("AvaloniaRichEditor.Image");
    private static readonly DataFormat<string> AreImageMetaFormat =
        DataFormat.CreateStringApplicationFormat("AvaloniaRichEditor.ImageMeta");

    // The Windows native "HTML Format" (CF_HTML) clipboard format: a platform (system-named) format, so
    // other apps (Word, browsers) receive the copied selection as rich text, not just plain text. A
    // bytes format is used so we control the exact UTF-8 payload (the CF_HTML byte offsets must match).
    private static readonly DataFormat<byte[]> CfHtmlFormat = DataFormat.CreateBytesPlatformFormat("HTML Format");

    // Puts the selection on the system clipboard as plain text and (on Windows) CF_HTML rich text, in one
    // DataTransfer item. Either may be empty (e.g. an inline-image-only selection has HTML but no text);
    // the item carries whichever formats are present. Mirrors the read side, which understands HTML.
    private static async Task SetClipboardTextAndHtmlAsync(IClipboard clipboard, string text, string? html)
    {
        var item = new DataTransferItem();
        if (!string.IsNullOrEmpty(text)) item.SetText(text);
        if (!string.IsNullOrEmpty(html) && OperatingSystem.IsWindows())
            item.Set(CfHtmlFormat, BuildCfHtmlBytes(html!));
        var dt = new DataTransfer();
        dt.Add(item);
        await clipboard.SetDataAsync(dt);
    }

    // Renders a trimmed selection sub-document (paragraph properties + inline images preserved — see
    // BuildSelectionDocument) to HTML, wrapped so the editor's base font/size is inherited: ToHtml omits
    // the default 10pt and an empty font-family, which would otherwise fall back to the consumer's own
    // defaults (Word → Calibri 11 pt) and look like the font/size was lost. Runs with explicit
    // font/size still emit overriding spans. Null when there is nothing to emit.
    internal string? BuildSelectionHtml(FlowDocument? doc)
    {
        if (doc == null || doc.Blocks.Count == 0) return null;

        // Double-quoted attribute + single-quoted (and thus valid for multi-word/CJK names) font-family,
        // matching ToHtml — a single-quoted style attribute or an unquoted family name is dropped by
        // Word/HWP on paste.
        string family = (DefaultFontFamily.Name ?? "").Replace("'", "").Replace("\"", "");
        // pt, not px (Word/HWP ignore px font-size on paste); the 10pt body default matches ToHtml's
        // skipped default so unstyled runs inherit the right base size.
        // Written into one pre-sized builder: formatting the HTML to a string and then interpolating it into the
        // <div> copied a picture's whole base64 payload once more (see HtmlDocumentFormatter.EstimateCapacity).
        string open = $"<div style=\"font-family:'{family}';font-size:10pt\">";
        var sb = new System.Text.StringBuilder(HtmlDocumentFormatter.EstimateCapacity(doc) + open.Length + 6);
        sb.Append(open);
        HtmlDocumentFormatter.AppendHtml(sb, doc);
        if (sb.Length == open.Length) return null; // nothing to put in it
        return sb.Append("</div>").ToString();
    }

    // A trimmed FlowDocument for the current selection that, unlike GetRichRuns (runs only), preserves
    // each paragraph's list/heading/alignment/indent/background AND inline images — so HTML export keeps
    // bullets/numbers, headings, and pasted-back pictures. Table cells / block images flatten to
    // paragraphs (same as the plain-text path). Null when the selection is empty.
    internal FlowDocument? BuildSelectionDocument()
    {
        if (_selectionStart.Paragraph == null || _selectionEnd.Paragraph == null) return null;
        int cmp = _selectionStart.CompareTo(_selectionEnd);
        if (cmp == 0) return null;
        var s = cmp < 0 ? _selectionStart : _selectionEnd;
        var e = cmp < 0 ? _selectionEnd : _selectionStart;

        // The covered paragraphs (TextRange.Covered), in position order: a paragraph holding an inline table an endpoint
        // lies in is taken only on the selected side of it, and an inline table the selection takes whole comes inside
        // its paragraph, not cell by cell (WinUI port's pre-publish audit, 2026-10-18).
        var parts = new TextRange(s, e).CoveredInPositionOrder(skipCoveredObjects: true);
        if (parts.Count == 0) return null;

        var doc = new FlowDocument();
        foreach (var c in parts) doc.Blocks.Add(CloneParagraphRange(c.Paragraph, c.From, c.To));
        return doc;
    }

    // Clones paragraph-level formatting plus the inlines (text runs trimmed to [from,to); inline images
    // whose single position falls inside the range) of one paragraph.
    private static Paragraph CloneParagraphRange(Paragraph p, int from, int to)
    {
        // The one list of paragraph fields: a hand-picked copy here missed the top/bottom margins, which the HTML
        // writer emits — a spaced paragraph pasted into Word lost its spacing.
        var np = new Paragraph();
        np.CopyFormatFrom(p);
        int idx = 0;
        foreach (var inl in p.Inlines)
        {
            int len = InlineLen(inl);
            int segStart = idx, segEnd = idx + len;
            idx = segEnd;
            if (len == 0 || segEnd <= from || segStart >= to) continue;
            if (inl is Run r && r.Text != null)
            {
                int a = Math.Max(from, segStart) - segStart;
                int b = Math.Min(to, segEnd) - segStart;
                if (b > a) { var c = (Run)r.Clone(); c.Text = r.Text.Substring(a, b - a); c.Parent = np; np.Inlines.Add(c); }
            }
            else if (inl is not Run && segStart >= from && segEnd <= to)
            {
                // Atomic object inline (image or table) fully inside the range — clone it whole so HTML
                // export keeps pasted-back pictures and inline tables.
                var c = (Inline)inl.Clone(); c.Parent = np; np.Inlines.Add(c);
            }
        }
        if (np.Inlines.Count == 0) np.Inlines.Add(new Run { Text = "" });
        return np;
    }

    // Wraps an HTML fragment in the Windows CF_HTML envelope: a header whose StartHTML/EndHTML/
    // StartFragment/EndFragment are byte offsets (UTF-8) into the payload, plus the fragment markers.
    // The offsets are fixed-width (10 digits), so the header length is the same with placeholder zeros
    // and with the real values — one measuring pass suffices. (internal for unit-test coverage.)
    internal static string BuildCfHtml(string fragmentHtml) => System.Text.Encoding.UTF8.GetString(BuildCfHtmlBytes(fragmentHtml));

    // Built straight as the UTF-8 bytes the clipboard takes. Making the envelope a string first and then encoding it
    // allocated the whole payload twice more for a copy with a picture in it (the fragment is base64).
    internal static byte[] BuildCfHtmlBytes(string fragmentHtml)
    {
        const string headerFmt =
            "Version:0.9\r\nStartHTML:{0:0000000000}\r\nEndHTML:{1:0000000000}\r\n" +
            "StartFragment:{2:0000000000}\r\nEndFragment:{3:0000000000}\r\n";
        const string pre = "<html><body>\r\n<!--StartFragment-->";
        const string post = "<!--EndFragment-->\r\n</body></html>";
        var enc = System.Text.Encoding.UTF8;
        int headerLen = enc.GetByteCount(string.Format(System.Globalization.CultureInfo.InvariantCulture, headerFmt, 0, 0, 0, 0));
        int startFragment = headerLen + enc.GetByteCount(pre);
        int endFragment = startFragment + enc.GetByteCount(fragmentHtml);
        int endHtml = endFragment + enc.GetByteCount(post);
        string header = string.Format(System.Globalization.CultureInfo.InvariantCulture, headerFmt,
            headerLen, endHtml, startFragment, endFragment);
        var bytes = new byte[endHtml];
        int at = enc.GetBytes(header, bytes);
        at += enc.GetBytes(pre, bytes.AsSpan(at));
        at += enc.GetBytes(fragmentHtml, bytes.AsSpan(at));
        enc.GetBytes(post, bytes.AsSpan(at));
        return bytes;
    }

    // Copies an image (block or inline) to the OS clipboard. Paste re-enters through the image
    // branch of PasteFromClipboardAsync, which prefers the original-bytes format.
    private async Task CopyImageToClipboardAsync(byte[]? rawBytes, Bitmap? bmp, bool inline, double width, double height)
    {
        byte[]? bytes = rawBytes;
        if (bytes == null && bmp != null)
        {
            try
            {
                using var ms = new System.IO.MemoryStream();
                bmp.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                bytes = ms.ToArray();
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return; }
        }
        if (bytes == null) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;

        // The text-based internal slots are stale now; they must not hijack the next paste.
        _internalClipboard = null;
        _internalClipboardText = null;
        _internalClipboardBlocks = null;

        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var item = DataTransferItem.Create(AreImageFormat, bytes);
            item.Set(AreImageMetaFormat, $"{(inline ? 1 : 0)};{width.ToString(inv)};{height.ToString(inv)}");
            // The Bitmap representation is best-effort (for other apps); never let it break the copy.
            try
            {
                bmp ??= ImageInfo.Decode(bytes);
                item.Set(DataFormat.Bitmap, bmp);
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
            var dt = new DataTransfer();
            dt.Add(item);
            await clipboard.SetDataAsync(dt);
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    // Parses the meta string written by CopyImageToClipboardAsync. Null on any mismatch.
    private static (bool Inline, double W, double H)? ParseImageMeta(string? meta)
    {
        if (string.IsNullOrEmpty(meta)) return null;
        var parts = meta.Split(';');
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length != 3
            || !int.TryParse(parts[0], out int inl)
            || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out double w)
            || !double.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out double h)
            || !double.IsFinite(w) || !double.IsFinite(h) || w < 0 || h < 0)
            return null;
        return (inl == 1, w, h);
    }

    // Returns the decoded bitmap plus, when the clipboard handed us encoded bytes, those original
    // bytes (so the document can keep them without re-encoding), plus the editor's own meta string
    // when the image was copied in-app. Bytes are null when the clipboard produced a Bitmap object.
    private static async Task<(Avalonia.Media.Imaging.Bitmap?, byte[]?, string?)> TryGetImageAsync(IClipboard clipboard)
    {
        Avalonia.Input.IAsyncDataTransfer? dt;
        try { dt = await clipboard.TryGetDataAsync(); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return (null, null, null); }
        if (dt == null) return (null, null, null);

        try
        {
            // First pass: our own format — original encoded bytes, no generation loss.
            foreach (var item in dt.Items)
            {
                byte[]? own = null;
                string? meta = null;
                foreach (var fmt in item.Formats)
                {
                    object? raw;
                    if (fmt.Identifier == AreImageFormat.Identifier)
                    {
                        try { raw = await item.TryGetRawAsync(fmt); }
                        catch (Exception ex) { RichEditorDiagnostics.Report(ex); continue; }
                        if (raw is byte[] { Length: > 0 } ob) own = ob;
                    }
                    else if (fmt.Identifier == AreImageMetaFormat.Identifier)
                    {
                        try { raw = await item.TryGetRawAsync(fmt); }
                        catch (Exception ex) { RichEditorDiagnostics.Report(ex); continue; }
                        if (raw is string ms) meta = ms;
                        else if (raw is byte[] mb) meta = System.Text.Encoding.UTF8.GetString(mb);
                    }
                }
                if (own != null)
                {
                    try { return (ImageInfo.Decode(own), own, meta); }
                    catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
                }
            }

            foreach (var item in dt.Items)
            {
                foreach (var fmt in item.Formats)
                {
                    var id = fmt.Identifier ?? fmt.ToString() ?? "";
                    bool looksImage = id.IndexOf("png", StringComparison.OrdinalIgnoreCase) >= 0
                        || id.IndexOf("image", StringComparison.OrdinalIgnoreCase) >= 0
                        || id.IndexOf("bitmap", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!looksImage) continue;

                    object? raw;
                    try { raw = await item.TryGetRawAsync(fmt); }
                    catch (Exception ex) { RichEditorDiagnostics.Report(ex); continue; }

                    if (raw is Avalonia.Media.Imaging.Bitmap bm) return (bm, null, null);
                    byte[]? bytes = raw as byte[];
                    if (bytes == null && raw is System.IO.Stream s)
                    {
                        using var ms = new System.IO.MemoryStream();
                        s.CopyTo(ms);
                        bytes = ms.ToArray();
                    }
                    if (bytes is { Length: > 0 })
                    {
                        try { return (ImageInfo.Decode(bytes), bytes, null); }
                        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
                    }
                }
            }
        }
        finally { (dt as IDisposable)?.Dispose(); }
        return (null, null, null);
    }

    private static async Task<string?> TryGetHtmlAsync(IClipboard clipboard)
        => await TryGetTextFormatAsync(clipboard, "html", System.Text.Encoding.UTF8);

    // Word/HWP put "Rich Text Format" (RTF) on the clipboard alongside CF_HTML; unlike CF_HTML, RTF
    // embeds image bytes, so it survives Word's temp-file image references. RTF is ASCII (escapes for
    // the rest), so decode the raw bytes as Latin-1.
    private static async Task<string?> TryGetRtfAsync(IClipboard clipboard)
        => await TryGetTextFormatAsync(clipboard, "rtf", "rich text", System.Text.Encoding.Latin1);

    private static Task<string?> TryGetTextFormatAsync(IClipboard clipboard, string idSubstring, System.Text.Encoding enc)
        => TryGetTextFormatAsync(clipboard, idSubstring, idSubstring, enc);

    private static async Task<string?> TryGetTextFormatAsync(IClipboard clipboard, string idA, string idB, System.Text.Encoding enc)
    {
        Avalonia.Input.IAsyncDataTransfer? dt;
        try { dt = await clipboard.TryGetDataAsync(); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return null; }
        if (dt == null) return null;

        try
        {
            foreach (var item in dt.Items)
            {
                foreach (var fmt in item.Formats)
                {
                    var id = fmt.Identifier ?? fmt.ToString() ?? "";
                    if (id.IndexOf(idA, StringComparison.OrdinalIgnoreCase) < 0
                        && id.IndexOf(idB, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    object? raw;
                    try { raw = await item.TryGetRawAsync(fmt); }
                    catch (Exception ex) { RichEditorDiagnostics.Report(ex); continue; }
                    if (raw is string s && !string.IsNullOrWhiteSpace(s)) return s;
                    if (raw is byte[] b) return enc.GetString(b);
                }
            }
        }
        finally
        {
            (dt as IDisposable)?.Dispose();
        }
        return null;
    }

    // Whether the document holds a picture anywhere — cells and inline tables included. From the WinUI port.
    private static bool HasAnyImage(FlowDocument d)
    {
        static bool InBlocks(System.Collections.Generic.IEnumerable<Block> blocks)
        {
            foreach (var b in blocks)
            {
                switch (b)
                {
                    case ImageBlock: return true;
                    case Paragraph p:
                        foreach (var inl in p.Inlines)
                        {
                            if (inl is InlineImage) return true;
                            if (inl is InlineTable it)
                                foreach (var row in it.Table.Cells)
                                    foreach (var cell in row)
                                        if (InBlocks(cell.Blocks)) return true;
                        }
                        break;
                    case TableBlock tb:
                        foreach (var row in tb.Cells)
                            foreach (var cell in row)
                                if (InBlocks(cell.Blocks)) return true;
                        break;
                }
            }
            return false;
        }
        return InBlocks(d.Blocks);
    }

    // The copied part of Windows' CF_HTML ("HTML Format"): between its two comments, or where the header says.
    // (internal for test coverage — CF_HTML stripping is a documented Windows-specific pitfall.) The same as the WinUI control.
    internal static string ExtractHtmlFragment(string raw)
    {
        const string startMark = "<!--StartFragment-->", endMark = "<!--EndFragment-->";
        raw = raw.TrimEnd('\0');
        // The first and the LAST: a page keeps the comments of what was once pasted into it.
        int from = raw.IndexOf(startMark, StringComparison.OrdinalIgnoreCase), to = raw.LastIndexOf(endMark, StringComparison.OrdinalIgnoreCase);
        bool marked = from >= 0 && to >= from + startMark.Length;
        if (marked) from += startMark.Length;

        if (!raw.StartsWith("Version:", StringComparison.OrdinalIgnoreCase)) return marked ? raw[from..to] : raw;
        int markup = raw.IndexOf('<');
        if (markup < 0) return ""; // a header and nothing else

        // The header wins when what it states holds the comments (which are then the page's own); the comments when it does not:
        // programs that count letters for bytes state a place inside or before the text.
        int start = CharAt(raw, HeaderNumber(raw.AsSpan(0, markup), "StartFragment:")), end = CharAt(raw, HeaderNumber(raw.AsSpan(0, markup), "EndFragment:"));
        if (start >= markup && end >= start && (!marked || (start <= from && end >= to))) return raw[start..end];
        return marked ? raw[from..to] : raw[markup..];
    }

    private static long HeaderNumber(ReadOnlySpan<char> header, string name)
    {
        int at = header.IndexOf(name, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return -1;
        var rest = header[(at + name.Length)..];
        int line = rest.IndexOfAny('\r', '\n');
        return long.TryParse(line < 0 ? rest : rest[..line], System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite,
            System.Globalization.CultureInfo.InvariantCulture, out long n) ? n : -1;
    }

    // Where in the string a place counted in UTF-8 bytes is, or -1 when it is outside or inside a character.
    private static int CharAt(string s, long bytes)
    {
        int i = 0;
        for (; bytes > 0 && i < s.Length; i++) bytes -= s[i] < 0x80 ? 1 : s[i] < 0x800 || char.IsSurrogate(s[i]) ? 2 : 3;
        return bytes == 0 ? i : -1;
    }
}
