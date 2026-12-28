using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Image commands (context menu / public insert): resize presets, replace/save, and the HWP-style
// block<->inline conversion. Part of RichEditor (split out of the main file for readability).
public partial class RichEditor
{
    // Caps an inserted image's display size to the editor's content width and, on paper, to the page's height (keeping
    // aspect ratio), so an image larger than the document doesn't overflow: past a page's foot it is cut off (round 37).
    // Display size only — the bytes are intact, and the user can still resize it larger by hand.
    private (double w, double h) CapToContentWidth(double w, double h)
    {
        double max = Bounds.Width > 60 ? ContentLayoutWidth - 20 : 0;
        if (max > 0 && w > max) { h = w > 0 ? h * (max / w) : h; w = max; }
        return CapToPage(w, h);
    }

    // `line`: the paragraph a picture stands in as a character. Where that begins a cell the page has to have room for the
    // padding above it too, which cut off the foot of a picture as high as the page.
    private (double w, double h) CapToPage(double w, double h, Paragraph? line = null)
    {
        double page = PaperContentHeight - (line?.Parent is TableCell ? 2 * CellInset : 0);
        return IsPaged && page > 0 && h > page ? (w * page / h, page) : (w, h);
    }

    // ---- drawing pictures at the size they are drawn -------------------------------------------------
    // The renderer used to draw the model's Image, whose getter decodes at SOURCE size and keeps the bitmap on
    // the element (and, through Clone, on undo snapshots). Measured on the WinUI port (2026-09-16): six
    // 4000x3000 photos shown 240 px wide held ~280 MB; decoded to the drawn size, the cost followed the display.
    // So nothing the editor does on its own touches Image any more when bytes exist — drawing goes through
    // ImageDisplayCache, sizes come from the header, and save/copy decode transiently. A host reading Image
    // still gets the full bitmap, as documented.

    internal readonly ImageDisplayCache _displayImages = new();

    // The bitmaps of a print pass, decoded at print resolution and gone with it. Kept in the cache above, one PDF left every
    // picture of the document at print size (21 -> 214 MB), and the undo history, which counts them, with fewer steps
    // (round 37). Null outside a pass.
    internal ImageDisplayCache? _printImages;

    // The pictures a PDF draws in more than one place. They stay to its end: decoded again for a later page, the PDF would
    // hold a second copy of one.
    private readonly HashSet<byte[]> _printedAgain = new();

    // Around the pages of a print that share their pictures (SavePdf); a page printed by itself has its own.
    internal void BeginPrint()
    {
        _printImages = new ImageDisplayCache();
        _printedAgain.Clear();
        var seen = new HashSet<byte[]>();
        if (Document != null)
            foreach (var bytes in DocumentPictures.Bytes(Document.Blocks)) if (!seen.Add(bytes)) _printedAgain.Add(bytes);
    }

    internal void EndPrint()
    {
        _printImages?.Clear();
        _printImages = null;
        _printedAgain.Clear();
    }

    // Device pixels per DIP for the pictures drawn in the current pass. Render sets it from the screen;
    // printing raises it to print resolution for the duration.
    private double _imagePixelScale = 1;

    // Pictures print at up to this resolution (never above the source's own).
    internal const double PrintImageDpi = 300;

    private double ScreenPixelScale()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return 1;
        double s = top.RenderScaling;
        // Zoom is a LayoutTransform the HOST puts around the editor (RichEditorView does); whatever transforms
        // sit between here and the window multiply what a DIP covers on screen.
        if (this.TransformToVisual(top) is { } m)
            s *= Math.Max(Math.Sqrt(m.M11 * m.M11 + m.M12 * m.M12), Math.Sqrt(m.M21 * m.M21 + m.M22 * m.M22));
        return s > 0 && double.IsFinite(s) ? s : 1;
    }

    // Every picture draw. The display bitmap COVERS its rect with the source's aspect (ImageDisplayCache), so a
    // picture squashed out of its proportions still shrinks its short axis several times when drawn — and
    // sampling that skips source rows turns fine lines into noise (measured: 1px stripes shrunk ~17:1 came out
    // with rows anywhere from green 0 to 239). HighQuality filters the downscale. From the WinUI port
    // (2026-09-19), where the same defect drew "SHARP" as "SHAKI'".
    private static void DrawPicture(Avalonia.Media.DrawingContext context, Avalonia.Media.Imaging.Bitmap bmp, Rect rect)
    {
        using (context.PushRenderOptions(new Avalonia.Media.RenderOptions { BitmapInterpolationMode = Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality }))
            context.DrawImage(bmp, rect);
    }

    internal Avalonia.Media.Imaging.Bitmap? PictureToDraw(ImageBlock img, double w, double h)
        => PictureToDraw(img.RawBytes, img.CachedBitmap, () => img.Image, w, h);

    internal Avalonia.Media.Imaging.Bitmap? PictureToDraw(InlineImage img, double w, double h)
        => PictureToDraw(img.RawBytes, img.CachedBitmap, () => img.Image, w, h);

    private Avalonia.Media.Imaging.Bitmap? PictureToDraw(byte[]? rawBytes, Avalonia.Media.Imaging.Bitmap? cached,
        Func<Avalonia.Media.Imaging.Bitmap?> image, double w, double h)
    {
        if (rawBytes == null) return image(); // a bitmap set directly: there is nothing to decode
        double scale = double.IsFinite(_imagePixelScale) && _imagePixelScale > 0 ? _imagePixelScale : 1;
        double rw = double.IsFinite(w) && w > 0 ? w : 1;
        double rh = double.IsFinite(h) && h > 0 ? h : 1;
        int pw = (int)Math.Clamp(Math.Ceiling(rw * scale), 1, ImageDisplayCache.MaxDisplayDim);
        int ph = (int)Math.Clamp(Math.Ceiling(rh * scale), 1, ImageDisplayCache.MaxDisplayDim);
        return _printImages != null
            ? _printImages.Get(rawBytes, _displayImages.CachedFor(rawBytes) ?? cached, pw, ph)
            : _displayImages.Get(rawBytes, cached, pw, ph);
    }

    // The picture's natural size in DIPs: from the header when the format is one ImageInfo reads, else from a
    // decode — the element's own bitmap if it has one, or a transient decode that isn't kept.
    private static Size? NaturalSize(byte[]? rawBytes, Avalonia.Media.Imaging.Bitmap? cached, Func<Avalonia.Media.Imaging.Bitmap?> image)
    {
        if (rawBytes != null)
        {
            var (w, h) = ImageInfo.GetPixelSize(rawBytes);
            if (w > 0 && h > 0) return new Size(w, h);
        }
        if (cached != null) return cached.Size;
        if (rawBytes == null) return image()?.Size;
        try
        {
            using var bmp = ImageInfo.Decode(rawBytes); // bounded: see ImageInfo.MaxDecodePixels
            return bmp.Size;
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return null; }
    }

    private static Size? NaturalSize(ImageBlock img) => NaturalSize(img.RawBytes, img.CachedBitmap, () => img.Image);
    private static Size? NaturalSize(InlineImage img) => NaturalSize(img.RawBytes, img.CachedBitmap, () => img.Image);

    // Whether the element has a picture at all — what the image menu items used to ask by decoding it.
    private static bool HasPicture(ImageBlock img) => img.RawBytes != null || img.Image != null;
    private static bool HasPicture(InlineImage img) => img.RawBytes != null || img.Image != null;

    internal void ResetImageSize(ImageBlock img)
    {
        if (Document == null || NaturalSize(img) is not { } natural) return;
        if (img.Width == natural.Width && img.Height == natural.Height) return; // already: no undo step that undoes nothing
        PushUndo();
        img.Width = natural.Width;
        img.Height = natural.Height;
        // A size preset changes the block's height, so the document's total height changed. The presets
        // reach neither ResetCaretBlink nor any other re-measuring path (the resize DRAG does — see
        // OnPointerReleased), so the ScrollViewer kept the old extent: a picture reset to natural size
        // could grow past the bottom of the scrollable range.
        InvalidateVisual();
        NotifyStatus(); // remeasures, and the toolbar's Undo comes on
    }

    // The size a preset scales from: the declared one, a side not declared following the picture's proportions — taken
    // from the natural size, it stretched a picture that has only a width.
    private static (double W, double H) ScaleBase(double w, double h, Func<Size?> naturalSize)
    {
        if (w > 0 && h > 0) return (w, h);
        if (naturalSize() is not { Width: > 0, Height: > 0 } n) return (0, 0);
        return w > 0 ? (w, w * n.Height / n.Width) : h > 0 ? (h * n.Width / n.Height, h) : (n.Width, n.Height);
    }

    // Scales the display size by a factor relative to the CURRENT size (so presets compound),
    // falling back to natural size when no explicit size is set. Display size only — bytes untouched.
    internal void ScaleImageSize(ImageBlock img, double factor)
    {
        if (Document == null || !HasPicture(img)) return;
        var (baseW, baseH) = ScaleBase(img.Width, img.Height, () => NaturalSize(img));
        if (baseW <= 0 || baseH <= 0) return; // no size set and none readable: nothing to scale from
        PushUndo();
        img.Width = Math.Max(1, baseW * factor);
        img.Height = Math.Max(1, baseH * factor);
        InvalidateVisual();
        NotifyStatus(); // see ResetImageSize
    }

    // Edits a picture's accessibility description (HTML `alt`). Backported from the WinUI peer, where
    // it was the only half of image accessibility that existed — the description round-trips through
    // JSON/.flow and HTML, so a document that carries it keeps carrying it.
    //
    // Exactly one of the two is non-null: the caller is a menu built for a block image or for an inline
    // one. AltText affects neither layout nor rendering, so nothing is repainted here.
    private async Task EditImageAltTextAsync(ImageBlock? block, InlineImage? inline)
    {
        if (IsReadOnly || (block == null && inline == null)) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;

        string current = block?.AltText ?? inline?.AltText ?? "";
        var doc = Document;
        // Null means "cancelled", and an empty string means "decorative" — the model spells that null
        // too, which is why the two are distinguished here rather than in the dialog.
        string? entered = await InputDialog.ShowAsync(owner, Loc("AltText").TrimEnd('…', '.'), current);
        if (entered == null) return;
        if (!ReferenceEquals(Document, doc) || IsReadOnly) return; // changed while the dialog was open

        string? alt = string.IsNullOrWhiteSpace(entered) ? null : entered.Trim();
        // OK on the unchanged text is not an edit: no undo step, and the document stays unmodified.
        if (alt == (block?.AltText ?? inline?.AltText)) return;
        PushUndo();
        if (block != null) block.AltText = alt;
        else inline!.AltText = alt;
        NotifyStatus(); // the toolbar's Undo
    }

    // "그림 바꾸기" once the file is read. The new picture goes in at the width of the old one and in its own shape: in a box
    // with the old height too, one of another shape was drawn stretched. A side not declared follows the picture as ever.
    internal void ReplacePicture(ImageBlock? block, InlineImage? inline, byte[] bytes)
    {
        bytes = ImageInfo.Upright(bytes);
        var (nw, nh) = ImageInfo.GetPixelSize(bytes);
        double Height(double w, double h) => w > 0 && h > 0 && nw > 0 && nh > 0 ? Math.Max(1, w * nh / nw) : h;
        PushUndo();
        if (block != null)
        {
            block.SetImageData(bytes, ImageMime.Detect(bytes));
            if (block.Width > 0 && block.Height > 0)
                (block.Width, block.Height) = CapToPage(block.Width, Height(block.Width, block.Height));
        }
        else if (inline != null)
        {
            inline.SetImageData(bytes, ImageMime.Detect(bytes));
            if (inline.Width > 0 && inline.Height > 0)
                (inline.Width, inline.Height) = CapToPage(inline.Width, Height(inline.Width, inline.Height), inline.Parent as Paragraph);
        }
        // A picture shown at its natural size (no Width/Height) takes the new one's: the layout height changes.
        InvalidateVisual();
        NotifyStatus(); // see ResetImageSize
    }

    private async Task ReplaceImageAsync(ImageBlock img)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null || IsReadOnly) return;
        var doc = Document;
        var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = Loc("SelectImage"),
            AllowMultiple = false,
            FileTypeFilter = new[] { Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll }
        });
        if (files.Count == 0) return;
        try
        {
            await using var s = await files[0].OpenReadAsync();
            using var ms = new System.IO.MemoryStream();
            await s.CopyToAsync(ms);
            var bytes = ms.ToArray();
            using (ImageInfo.Decode(bytes)) { } // validate before committing — not kept (drawn from ImageDisplayCache)
            // The picker and the read can outlast a document swap or a switch to read-only.
            if (Document == null || !ReferenceEquals(Document, doc) || IsReadOnly) return;
            ReplacePicture(img, null, bytes);
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    private Task SaveImageAsync(ImageBlock img) => SaveBitmapAsync(img.RawBytes, img.RawBytes == null ? img.Image : null);

    // Saves as PNG. With bytes, the full-size bitmap is decoded for the save and dropped after it — reading the
    // model's Image instead would decode it at source size and keep it on the element.
    private async Task SaveBitmapAsync(byte[]? rawBytes, Avalonia.Media.Imaging.Bitmap? bmp)
    {
        if (rawBytes == null && bmp == null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = Loc("SaveImage"),
            DefaultExtension = "png",
            SuggestedFileName = "image.png"
        });
        if (file == null) return;
        try
        {
            await using var s = await file.OpenWriteAsync();
            if (bmp != null) { bmp.Save(s, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); return; }
            using var decoded = ImageInfo.Decode(rawBytes!);
            decoded.Save(s, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    // An inline picture's size, no wider than the line of `p` it stands in — a cell's content width inside a table — and 240:
    // capped to the editor's width, or not at all, it stuck out of a narrow cell. In page view no taller than the page.
    private (double w, double h) CapToLine(double w, double h, Paragraph? p)
    {
        double avail = p != null && FindCell(p) is { } loc ? CellContentWidth(loc.tb, loc.r, loc.c) - CellParaLeft(p)
            : Bounds.Width > 60 ? ContentLayoutWidth - 40 : 600; // not laid out yet: the same fallback the table sizing uses
        double maxW = Math.Max(40, Math.Min(avail, 240));
        return w > maxW ? CapToPage(maxW, h * maxW / w, p) : CapToPage(w, h, p);
    }

    // HWP-style "글자처럼 취급" (treat as character): demote a block image into an InlineImage in the paragraph next to
    // it in its OWN list — the document's or a cell's (it used to be top-level only) — so it flows with the text as one
    // character. Capped to the line it joins, as the WinUI control does: a cell's content width inside a table, and 240.
    internal void ConvertImageBlockToInline(ImageBlock ib)
    {
        if (Document == null || BlockListOf(ib) is not { } list) return;
        int idx = list.IndexOf(ib);
        if (idx < 0) return;
        Paragraph? anchor = null;
        bool atEnd = true;
        if (idx > 0 && list[idx - 1] is Paragraph prev) anchor = prev;
        else
            for (int i = idx + 1; i < list.Count && anchor == null; i++)
                if (list[i] is Paragraph next) { anchor = next; atEnd = false; }
        if (anchor == null) return;

        PushUndo();
        var (w, h) = ScaleBase(ib.Width, ib.Height, () => NaturalSize(ib)); // a side not set follows the other
        if (w <= 0 || h <= 0) (w, h) = (ib.Width > 0 ? ib.Width : 16, ib.Height > 0 ? ib.Height : 16);
        (w, h) = CapToLine(w, h, anchor);
        var im = new InlineImage { Width = w, Height = h, AltText = ib.AltText };
        if (ib.RawBytes != null) im.SetImageData(ib.RawBytes, ib.MimeType, ib.CachedBitmap);
        else im.Image = ib.Image;
        list.Remove(ib);
        if (atEnd) anchor.Inlines.Add(im);
        else anchor.Inlines.Insert(0, im);
        if (_selectedBlock == ib) _selectedBlock = null;
        _selectedInline = (anchor, im); // show the inline selection chrome right away
        UpdateParents(Document);

        // Caret right after the image character so typing continues next to it.
        int off = 0;
        foreach (var inl in anchor.Inlines) { off += InlineLen(inl); if (ReferenceEquals(inl, im)) break; }
        _caretPosition = new TextPointer(anchor, off);
        CollapseSelectionToCaret();
        ResetCaretBlink();
        InvalidateMeasure(); // a cell's row height follows the picture
        InvalidateVisual();
    }

    // The content width of a cell (its column span less its padding).
    private static double CellContentWidth(TableBlock tb, int r, int c)
    {
        var (cs, _) = tb.SpanOf(r, c);
        double w = 0;
        for (int k = c; k < c + cs && k < tb.ColumnWidths.Count; k++) w += tb.ColumnWidths[k];
        return Math.Max(10, w - 10);
    }

    // Reverse of ConvertImageBlockToInline: promote an inline image to a block image right after its paragraph, in the
    // paragraph's own list — a cell's too, since cells hold blocks (it used to be offered at the top level only).
    internal void ConvertInlineImageToBlock(Paragraph p, InlineImage im)
    {
        if (Document == null || BlockListOf(p) is not { } list) return;
        int idx = list.IndexOf(p);
        if (idx < 0) return;

        PushUndo();
        var ib = new ImageBlock { Width = im.Width, Height = im.Height, AltText = im.AltText };
        if (im.RawBytes != null) ib.SetImageData(im.RawBytes, im.MimeType, im.CachedBitmap);
        else ib.Image = im.Image;
        RemoveInlineCharacter(p, im);
        list.Insert(idx + 1, ib);
        UpdateParents(Document);
        _selectedInline = null;
        _selectedBlock = ib;
        ResetCaretBlink();
        InvalidateVisual();
    }

    internal void DeleteInlineImage(Paragraph p, InlineImage img)
    {
        if (Document == null) return;
        int off = OffsetOfInline(p, img);
        PushUndo();
        RemoveInlineCharacter(p, img);
        if (_selectedInline is { } s && ReferenceEquals(s.img, img)) _selectedInline = null;
        UpdateParents(Document);
        _caretPosition = new TextPointer(p, off);
        CollapseSelectionToCaret();
        InvalidateMeasure(); // the line box loses the picture's height
        ResetCaretBlink();
        InvalidateVisual();
    }

    // Takes the one character of a picture or an inline table out of its paragraph, pulling back the caret and selection
    // ends that were past it. They kept their offsets, so the caret after a trailing picture sat one past the paragraph's
    // end and the next keys went nowhere, or to the paragraph's start.
    internal void RemoveInlineCharacter(Paragraph p, Inline obj)
    {
        int off = OffsetOfInline(p, obj);
        p.Inlines.Remove(obj);
        if (p.Inlines.Count == 0) p.Inlines.Add(new Run { Text = "", Parent = p });
        TextRange.CoalesceRuns(p);
        TextPointer Back(TextPointer t) => ReferenceEquals(t.Paragraph, p) && t.Offset > off ? new TextPointer(p, t.Offset - 1) : t;
        _caretPosition = Back(_caretPosition);
        _selectionStart = Back(_selectionStart);
        _selectionEnd = Back(_selectionEnd);
    }

    internal void ResetInlineImageSize(InlineImage img)
    {
        if (Document == null || NaturalSize(img) is not { } natural) return;
        var (w, h) = CapToLine(natural.Width, natural.Height, img.Parent as Paragraph);
        if (img.Width == w && img.Height == h) return; // see ResetImageSize
        PushUndo();
        img.Width = w;
        img.Height = h;
        InvalidateVisual();
        NotifyStatus(); // see ResetImageSize — a taller inline image grows its line box
    }

    // Scales the display size by a factor relative to the CURRENT size (so presets compound),
    // mirroring the block-image presets. Display size only — the encoded bytes are untouched.
    internal void ScaleInlineImageSize(InlineImage img, double factor)
    {
        if (Document == null || !HasPicture(img)) return;
        var (baseW, baseH) = ScaleBase(img.Width, img.Height, () => NaturalSize(img));
        if (baseW <= 0 || baseH <= 0) return; // no size set and none readable: nothing to scale from
        PushUndo();
        img.Width = Math.Max(1, baseW * factor);
        img.Height = Math.Max(1, baseH * factor);
        InvalidateVisual();
        NotifyStatus(); // see ResetImageSize
    }

    private async Task ReplaceInlineImageAsync(InlineImage img)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null || IsReadOnly) return;
        var doc = Document;
        var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = Loc("SelectImage"),
            AllowMultiple = false,
            FileTypeFilter = new[] { Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll }
        });
        if (files.Count == 0) return;
        try
        {
            await using var s = await files[0].OpenReadAsync();
            using var ms = new System.IO.MemoryStream();
            await s.CopyToAsync(ms);
            var bytes = ms.ToArray();
            using (ImageInfo.Decode(bytes)) { } // validate before committing — not kept (drawn from ImageDisplayCache)
            // The picker and the read can outlast a document swap or a switch to read-only.
            if (Document == null || !ReferenceEquals(Document, doc) || IsReadOnly) return;
            ReplacePicture(null, img, bytes);
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    /// <summary>Opens a file picker and inserts the chosen image at the caret.</summary>
    public async Task InsertImageFromFileAsync()
    {
        if (Document == null || IsReadOnly || !AllowImages) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var doc = Document;
        var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = Loc("SelectImage"),
            AllowMultiple = false,
            FileTypeFilter = new[] { Avalonia.Platform.Storage.FilePickerFileTypes.ImageAll }
        });
        if (files.Count == 0 || !ReferenceEquals(Document, doc) || IsReadOnly || !AllowImages) return;
        try
        {
            await using var s = await files[0].OpenReadAsync();
            using var ms = new System.IO.MemoryStream();
            await s.CopyToAsync(ms);
            if (!ReferenceEquals(Document, doc) || IsReadOnly || !AllowImages) return;
            InsertImageBytes(ms.ToArray()); // keep the file's original encoding (no PNG re-encode on save)
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }
}
