using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// P-milestone Phase 1: pagination core. Computes where pages begin in the editor's continuous
// layout space. Pages never cut through an indivisible atom: one text line of a paragraph
// (paragraphs split at line boundaries via the cached TextLayout's line metrics), or a whole
// image/table/divider block. The walk mirrors MeasureContentHeight's advancement exactly (same
// widths, same per-block heights) so downstream consumers (page-view gap injection, page render
// for print/PDF) slice the very same geometry the editor renders — keeping core invariant 1
// (the single TextLayout is the source of truth) intact.
public partial class RichEditor
{
    // ---- page setup <-> document model ------------------------------------
    // Page setup (paper/orientation/header/footer/page numbers) is a DOCUMENT property persisted in
    // JSON/.flow, but the live source of truth is the control's page properties. These keep the two in
    // sync, guarded against the apply -> property-change -> capture feedback loop.
    private bool _syncingPageSetup;

    // What the HOST asked for, as opposed to what the open document carries. A document with no page setup
    // of its own — and a new one (Clear) — starts from this. It used to adopt whatever the properties held,
    // which after opening an A5-landscape file was THAT file's setup: the next plain document opened as A5
    // landscape with its header, and saving it wrote them in. A page property set by code counts as the
    // host's; values applied from a document do not (_syncingPageSetup), and neither do the toolbar's
    // paper/orientation pickers, which edit the open document (EditDocumentPageSetup). Recorded PER
    // PROPERTY, from OnPropertyChanged. (Backported 2026-09-12 from the WinUI port, where it was a user
    // decision.)
    private readonly PageSetup _hostPageSetup = new(); // starts equal to the property defaults
    private int _documentPageSetupEdit;

    // Runs a page-setup change that edits the OPEN DOCUMENT (the toolbar's pickers), not the host defaults. It is saved
    // with the document, so it counts as a change to it (1.5.0); a page property the host sets does not, nor does a
    // viewer's, which has nothing to save.
    internal void EditDocumentPageSetup(System.Action change)
    {
        var before = (PageSize, PageOrientation, ShowPageBoundaries, PageMargin);
        _documentPageSetupEdit++;
        try { change(); }
        finally { _documentPageSetupEdit--; }
        if (Document != null && !IsReadOnly && before != (PageSize, PageOrientation, ShowPageBoundaries, PageMargin)) SetModified(true);
    }

    private void RecordHostPageSetup(AvaloniaProperty changed)
    {
        if (_syncingPageSetup || _documentPageSetupEdit > 0) return;
        if (changed == PageSizeProperty) _hostPageSetup.PageSize = PageSize;
        else if (changed == PageOrientationProperty) _hostPageSetup.Orientation = PageOrientation;
        else if (changed == ShowPageBoundariesProperty) _hostPageSetup.ShowPageBoundaries = ShowPageBoundaries;
        else if (changed == PageHeaderProperty) _hostPageSetup.Header = PageHeader;
        else if (changed == PageFooterProperty) _hostPageSetup.Footer = PageFooter;
        else if (changed == ShowPageNumbersProperty) _hostPageSetup.ShowPageNumbers = ShowPageNumbers;
        else if (changed == PageMarginProperty) _hostPageSetup.Margin = PageMargin;
    }

    // On Document change: a document that specifies a PageSetup drives the control's page properties
    // (model -> control); a document without one starts from the HOST's setup, which is then captured
    // into it (control -> model) so a later save persists what's shown. With no host setup that is the
    // defaults, and a default setup is omitted, keeping a plain document's bytes unchanged.
    private void SyncPageSetupOnDocumentChanged()
    {
        var doc = Document;
        if (doc == null) return;
        if (doc.PageSetup is { } ps) ApplyPageSetup(ps);
        else
        {
            ApplyPageSetup(_hostPageSetup);
            CapturePageSetupToDocument();
        }
    }

    private void ApplyPageSetup(PageSetup ps)
    {
        _syncingPageSetup = true;
        try
        {
            PageSize = ps.PageSize;
            PageOrientation = ps.Orientation;
            ShowPageBoundaries = ps.ShowPageBoundaries;
            PageHeader = ps.Header;
            PageFooter = ps.Footer;
            ShowPageNumbers = ps.ShowPageNumbers;
            PageMargin = ps.Margin;
        }
        finally { _syncingPageSetup = false; }
    }

    // Writes the control's current page properties into Document.PageSetup (control -> model) when the
    // user changes a page setting, so serialization captures it. Stores null when everything is at the
    // default, keeping plain documents' format unchanged.
    private void CapturePageSetupToDocument()
    {
        if (_syncingPageSetup) return;
        var doc = Document;
        if (doc == null) return;
        var ps = new PageSetup
        {
            PageSize = PageSize,
            Orientation = PageOrientation,
            ShowPageBoundaries = ShowPageBoundaries,
            Header = PageHeader,
            Footer = PageFooter,
            ShowPageNumbers = ShowPageNumbers,
            Margin = PageMargin,
        };
        // Null — "no setup", read back as the HOST's — only when the host's defaults are plain too. Under a host
        // that defaults to A4, a document switched to Continuous stored null, saved without a setup and reopened as
        // A4 (measured in the WinUI port 2026-09-14, same code). A default host keeps plain documents byte-identical.
        doc.PageSetup = ps.IsDefault && _hostPageSetup.IsDefault ? null : ps;
    }

    // A4 at 96 DPI — the default paper and the print fallback for the Continuous mode.
    internal const double A4PageWidth = 794;
    internal const double A4PageHeight = 1123;

    // Paper margins (content box inset) and the grey-desk gap between consecutive pages — uniform
    // across paper sizes.
    // Aliases of the shared page geometry (Documents.PageSetup): the RTF writer needs the same numbers
    // for its footer tab stop and cannot read them off a control type without dragging the control in.
    /// <summary>The page margins in MILLIMETRES — the band between the paper's edge and the text, where
    /// the header, footer and page number are drawn. Four sides, as Word, HWP and RTF have them; it is part
    /// of the document's <see cref="Documents.PageSetup"/>, so it is saved with the document and applied on
    /// load. Only meaningful for a concrete paper size (Continuous reflows to the control's width).</summary>
    public static readonly StyledProperty<PageMargins> PageMarginProperty =
        AvaloniaProperty.Register<RichEditor, PageMargins>(nameof(PageMargin), Documents.PageSetup.DefaultMargin,
            coerce: CoercePageMargin);

    /// <summary>Gets or sets the page margins (millimetres, four sides). Defaults to
    /// <see cref="Documents.PageSetup.DefaultMargin"/>, and returns to it when the paper changes to one the margins
    /// do not fit.</summary>
    public PageMargins PageMargin
    {
        get => GetValue(PageMarginProperty);
        set => SetValue(PageMarginProperty, value);
    }

    // A margin that leaves no content box (negative, NaN, or two sides swallowing the paper) would make
    // the layout width zero or negative, and every page-view measurement divides by it. A styled property
    // is reachable from XAML and from a binding, so the value is refused HERE rather than guarded at each
    // of the dozen places that read it; the editor keeps the last usable margins.
    private static PageMargins CoercePageMargin(AvaloniaObject o, PageMargins value)
    {
        var ed = (RichEditor)o;
        var (w, h) = Documents.PageSetup.PaperMillimetres(ed.PageSize, ed.PageOrientation);
        return Documents.PageSetup.IsUsableMargin(value, w, h) ? value : ed.PageMargin;
    }

    // Layout is in DIPs; the page setting is in millimetres. Every reader of the margins goes through
    // these four, so the conversion lives in one place.
    internal double PagePadLeft => PageMargin.LeftDips;
    internal double PagePadRight => PageMargin.RightDips;
    internal double PagePadTop => PageMargin.TopDips;
    internal double PagePadBottom => PageMargin.BottomDips;
    // Grey-desk gap above the first page and between consecutive pages in page-outline view. Kept thin
    // (~2 pt) so pages sit close together with just a sliver of desk between them, rather than a wide
    // grey band. The whole page-stack layout (MeasureOverride height, PageRectView, MapViewToDoc) is
    // derived from this one constant, so changing it stays consistent.
    internal const double PageGap = 3;
    // Instance properties since the margins became a document setting: 698 x 1043 at the default margins.
    internal double A4ContentWidth => A4PageWidth - PagePadLeft - PagePadRight;
    internal double A4ContentHeight => A4PageHeight - PagePadTop - PagePadBottom;

    /// <summary>Paper size for the document. <see cref="RichEditorPageSize.Continuous"/> (the default, no
    /// fixed paper) reflows the text column to the control width; any concrete size fixes the column to that
    /// paper's content width. Default <see cref="RichEditorPageSize.Continuous"/>.</summary>
    public static readonly StyledProperty<RichEditorPageSize> PageSizeProperty =
        AvaloniaProperty.Register<RichEditor, RichEditorPageSize>(nameof(PageSize), RichEditorPageSize.Continuous);

    /// <summary>Gets or sets the paper size. Default <see cref="RichEditorPageSize.Continuous"/>.</summary>
    public RichEditorPageSize PageSize
    {
        get => GetValue(PageSizeProperty);
        set => SetValue(PageSizeProperty, value);
    }

    /// <summary>For a concrete <see cref="PageSize"/>, whether to draw discrete pages on a grey desk
    /// (Word-style print layout). Off keeps the fixed-width column flowing continuously with no page
    /// chrome. Ignored when <see cref="PageSize"/> is <see cref="RichEditorPageSize.Continuous"/>. Default true.</summary>
    public static readonly StyledProperty<bool> ShowPageBoundariesProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(ShowPageBoundaries), true);

    /// <summary>Gets or sets whether page boundaries (desk, paper, inter-page gaps) are drawn for a
    /// concrete <see cref="PageSize"/>. Default true.</summary>
    public bool ShowPageBoundaries
    {
        get => GetValue(ShowPageBoundariesProperty);
        set => SetValue(ShowPageBoundariesProperty, value);
    }

    /// <summary>Page orientation. <see cref="RichEditorPageOrientation.Landscape"/> swaps the paper's
    /// width and height (editor view and print/PDF). No effect for <see cref="RichEditorPageSize.Continuous"/>
    /// on screen, but still rotates the A4 print fallback. Default
    /// <see cref="RichEditorPageOrientation.Portrait"/>.</summary>
    public static readonly StyledProperty<RichEditorPageOrientation> PageOrientationProperty =
        AvaloniaProperty.Register<RichEditor, RichEditorPageOrientation>(nameof(PageOrientation));

    /// <summary>Gets or sets the page orientation. Default <see cref="RichEditorPageOrientation.Portrait"/>.</summary>
    public RichEditorPageOrientation PageOrientation
    {
        get => GetValue(PageOrientationProperty);
        set => SetValue(PageOrientationProperty, value);
    }

    /// <inheritdoc cref="ViewMode"/>
    public static readonly StyledProperty<RichEditorViewMode> ViewModeProperty =
        AvaloniaProperty.Register<RichEditor, RichEditorViewMode>(nameof(ViewMode));

    /// <summary>How the document shows on screen: <see cref="RichEditorViewMode.Continuous"/> (the default) reflows the
    /// text to the control's width whatever paper the document names; <see cref="RichEditorViewMode.Page"/> draws pages at
    /// <see cref="PageSize"/> (<see cref="RichEditorView"/> opens in it). Not part of the document: the page setup is kept,
    /// saved and printed either way.</summary>
    public RichEditorViewMode ViewMode
    {
        get => GetValue(ViewModeProperty);
        set => SetValue(ViewModeProperty, value);
    }

    // Pages are drawn only in page view, at a concrete paper size; otherwise the text reflows to the control width.
    internal bool IsPaged => ViewMode == RichEditorViewMode.Page && PageSize != RichEditorPageSize.Continuous;
    // Paged AND showing chrome -> the gap-injecting page-stack layout. Paged without chrome -> a
    // fixed-width centered column flowing continuously (no desk, no inter-page gaps).
    private bool PagedChrome => IsPaged && ShowPageBoundaries;

    // Paper pixel dimensions at 96 DPI (portrait), then swapped for landscape. Continuous falls back
    // to A4 for print/PDF (you can't print an unbounded-width column), but its layout width comes from
    // the control, not these.
    // The table itself lives in Documents.PageSetup so the RTF writer uses the very same numbers.
    private (double w, double h) PaperDims => Documents.PageSetup.PaperDips(PageSize, PageOrientation);

    internal double PaperWidth => PaperDims.w;
    internal double PaperHeight => PaperDims.h;
    internal double PaperContentWidth => PaperWidth - PagePadLeft - PagePadRight;
    internal double PaperContentHeight => PaperHeight - PagePadTop - PagePadBottom;

    /// <summary>The current paper's pixel size at 96 DPI (width × height), accounting for
    /// <see cref="PageOrientation"/>. <see cref="RichEditorPageSize.Continuous"/> reports its A4 print
    /// fallback. Useful for host fit-to-width and print math.</summary>
    public Size GetPaperPixelSize() => new(PaperWidth, PaperHeight);

    /// <summary>Header text drawn in each page's top margin (page view and print/PDF output).
    /// Null or empty = no header. Does not affect pagination — the margin band hosts it.</summary>
    public static readonly StyledProperty<string?> PageHeaderProperty =
        AvaloniaProperty.Register<RichEditor, string?>(nameof(PageHeader));

    /// <summary>Gets or sets the page header text (top margin, page view and print).</summary>
    public string? PageHeader
    {
        get => GetValue(PageHeaderProperty);
        set => SetValue(PageHeaderProperty, value);
    }

    /// <summary>Footer text drawn in each page's bottom margin (page view and print/PDF output).
    /// Null or empty = no footer.</summary>
    public static readonly StyledProperty<string?> PageFooterProperty =
        AvaloniaProperty.Register<RichEditor, string?>(nameof(PageFooter));

    /// <summary>Gets or sets the page footer text (bottom margin, page view and print).</summary>
    public string? PageFooter
    {
        get => GetValue(PageFooterProperty);
        set => SetValue(PageFooterProperty, value);
    }

    /// <summary>Draws "page / total" in each page's bottom-right margin (page view and print/PDF
    /// output). Default false.</summary>
    public static readonly StyledProperty<bool> ShowPageNumbersProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(ShowPageNumbers));

    /// <summary>Gets or sets whether page numbers are drawn (bottom margin, page view and print).</summary>
    public bool ShowPageNumbers
    {
        get => GetValue(ShowPageNumbersProperty);
        set => SetValue(ShowPageNumbersProperty, value);
    }

    // Header/footer/page number, drawn inside the paper's margin bands (never the content box, so
    // pagination is unaffected). `paper` is the page rect in the caller's coordinate space — the
    // page-view loop passes view coordinates, RenderPrintPage passes the page at the origin.
    //
    // A band too thin to hold the line is left empty (user decision, 2026-09-20). The band was a constant
    // 40 until the margins became a document setting, so the line always fitted; at a 12 DIP band an 11pt
    // line is centred from -1 to 13 — drawn off the paper onto the desk at one end and over the body text
    // at the other (seen in the demo). Skipping keeps the margins EXACTLY what was asked for, which
    // pushing the body down (Word's answer) would not, and a header that is not there is visible enough to
    // undo; centring inside a band that fits also keeps the line on the paper by construction.
    private void DrawPageMarginChrome(DrawingContext ctx, Rect paper, int pageIndex, int pageCount)
    {
        var typeface = new Avalonia.Media.Typeface(DefaultFontFamily);
        void DrawSmall(string text, bool top, bool right)
        {
            var ft = new Avalonia.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
                Avalonia.Media.FlowDirection.LeftToRight, typeface, 11, Avalonia.Media.Brushes.Gray);
            double band = top ? PagePadTop : PagePadBottom;
            if (ft.Height > band) return;
            double x = right ? paper.X + PagePadLeft + PaperContentWidth - ft.Width : paper.X + PagePadLeft;
            double bandCenter = top ? paper.Y + PagePadTop / 2 : paper.Bottom - PagePadBottom / 2;
            ctx.DrawText(ft, new Point(x, bandCenter - ft.Height / 2));
        }
        if (!string.IsNullOrEmpty(PageHeader)) DrawSmall(PageHeader!, top: true, right: false);
        if (!string.IsNullOrEmpty(PageFooter)) DrawSmall(PageFooter!, top: false, right: false);
        if (ShowPageNumbers) DrawSmall($"{pageIndex + 1} / {pageCount}", top: false, right: true);
    }

    // Page-start positions in continuous document space; recomputed by MeasureOverride (every edit
    // funnels through InvalidateMeasure via NotifyStatus) and lazily on first use.
    private List<double>? _pageBreaks;

    internal List<double> EnsurePageBreaks()
        => _pageBreaks ??= ComputePageBreaks(PaperContentWidth, PaperContentHeight);

    // The wrap width every walker (render, measure, the three hit-tests, BlockAtY) must use, so
    // pagination and geometry can never disagree. A concrete paper fixes it to the paper's content
    // width (with or without page chrome); Continuous reflows to the control width.
    internal double ContentLayoutWidth => IsPaged ? PaperContentWidth : Bounds.Width;

    // Left edge of the fixed-width text column when paged without page chrome: centered in the control.
    private double NoChromeColX => Math.Max(0, (Bounds.Width - PaperContentWidth) / 2);

    private double PageDeskX => Math.Max(0, (Bounds.Width - PaperWidth) / 2);
    private double PageContentOffsetX => PageDeskX + PagePadLeft;
    private Rect PageRectView(int i) => new(PageDeskX, PageGap + i * (PaperHeight + PageGap), PaperWidth, PaperHeight);
    internal double ContentTopView(int i) => PageGap + i * (PaperHeight + PageGap) + PagePadTop;

    // Bare-column mode (paged, no chrome) injects this much whitespace between pages, with the dashed
    // separator centered in it — so consecutive pages read as separate without the full page chrome.
    internal const double NoChromePageGap = 40;

    // Per-page content origin in view space, for both paged modes (chrome page-stack and bare column).
    private double PagedContentLeftView => PagedChrome ? PageContentOffsetX : NoChromeColX;
    private double PagedContentTopView(int i) => PagedChrome
        ? ContentTopView(i)                              // desk gap + paper stack + top margin
        : EnsurePageBreaks()[i] + i * NoChromePageGap;   // bare column: just the injected gaps

    private int PageOfDocY(double docY)
    {
        var br = EnsurePageBreaks();
        int i = br.Count - 1;
        while (i > 0 && docY < br[i]) i--;
        return i;
    }

    // --- Print rendering (P-milestone Phase 3). ---

    /// <summary>Number of pages the document occupies when paginated for print, at the current
    /// <see cref="PageSize"/> (Continuous falls back to A4). Independent of <see cref="ShowPageBoundaries"/> —
    /// printing always paginates, even from the continuous layout.</summary>
    public int GetPrintPageCount()
        => ComputePageBreaks(PaperContentWidth, PaperContentHeight).Count;

    /// <summary>Renders one page to a bitmap at the given DPI (96 = screen preview, 300 = print
    /// quality; a 300-DPI A4 page is ≈2480×3508 px / ~35 MB, so render and dispose page by page).
    /// Page dimensions follow <see cref="PageSize"/> (Continuous falls back to A4). Content only — no caret,
    /// selection highlights, or resize handles. Must run on the UI thread.</summary>
    public Avalonia.Media.Imaging.Bitmap RenderPrintPage(int pageIndex, double dpi = 96)
    {
        if (!double.IsFinite(dpi) || dpi <= 0)
            throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "dpi must be a positive finite number.");
        double paperW = PaperWidth, paperH = PaperHeight, contentW = PaperContentWidth, contentH = PaperContentHeight;
        var breaks = ComputePageBreaks(contentW, contentH);
        if (pageIndex < 0 || pageIndex >= breaks.Count)
            throw new ArgumentOutOfRangeException(nameof(pageIndex), pageIndex, $"document has {breaks.Count} page(s)");

        double scale = dpi / 96.0;
        var pixels = new Avalonia.PixelSize(
            Math.Max(1, (int)Math.Round(paperW * scale)), Math.Max(1, (int)Math.Round(paperH * scale)));
        var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(pixels, new Vector(dpi, dpi));
        try
        {
            using (var ctx = rtb.CreateDrawingContext())
                DrawPrintPage(ctx, pageIndex, breaks);
        }
        finally { TrimLayoutCache(_layoutStamp); }
        return rtb;
    }

    // One page of the print layout in paper DIPs. The bitmap page (RenderPrintPage, the raster PDF) and the
    // vector PDF page (PrintPageVisual) draw exactly this.
    internal void DrawPrintPage(Avalonia.Media.DrawingContext ctx, int pageIndex, IReadOnlyList<double> breaks)
    {
        double paperW = PaperWidth, paperH = PaperHeight, contentW = PaperContentWidth, contentH = PaperContentHeight;
        ctx.FillRectangle(Avalonia.Media.Brushes.White, new Rect(0, 0, paperW, paperH));
        if (Document != null)
        {
            double sliceTop = breaks[pageIndex];
            double sliceBottom = pageIndex + 1 < breaks.Count ? breaks[pageIndex + 1] : double.PositiveInfinity;
            // Same slice clip rule as the page-view render: end the clip where the slice ends.
            var clip = new Rect(PagePadLeft, PagePadTop, paperW - PagePadLeft,
                Math.Min(contentH, sliceBottom - sliceTop));
            // Print resolution for pictures on the page (the bitmap page, the vector PDF, the print dialog) —
            // the screen's scale would print them at screen sharpness.
            double screenScale = _imagePixelScale;
            bool ownImages = _printImages == null; // a single page; SavePdf keeps one cache for all of its pages
            _printImages ??= new ImageDisplayCache();
            _printImages.NextPage(_printedAgain); // the pages before this one are finished
            _imagePixelScale = Math.Max(screenScale, PrintImageDpi / 96.0);
            _onPaper = true; // automatic text is black on the paper (see AutoForeground)
            try
            {
                using (ctx.PushClip(clip))
                using (ctx.PushTransform(Avalonia.Matrix.CreateTranslation(PagePadLeft, PagePadTop - sliceTop)))
                    DrawDocumentBlocks(ctx, contentW, sliceTop, sliceBottom, chrome: false);
                using (ctx.PushClip(new Rect(PagePadLeft, PagePadTop, paperW - PagePadLeft, paperH - PagePadTop)))
                using (ctx.PushTransform(Avalonia.Matrix.CreateTranslation(PagePadLeft, PagePadTop - sliceTop)))
                    FlushPageBottomLines(ctx);
            }
            finally { _imagePixelScale = screenScale; _onPaper = false; if (ownImages) EndPrint(); }
        }
        DrawPageMarginChrome(ctx, new Rect(0, 0, paperW, paperH), pageIndex, breaks.Count);
    }

    /// <summary>Writes the document as a PDF, one page per <see cref="PageSize"/> sheet (Continuous falls
    /// back to A4). Pages are VECTOR: drawn by the editor's own renderer into Skia's PDF backend, so text
    /// stays text — selectable, searchable, sharp at any zoom — with only the glyphs used embedded. Where
    /// that path is unavailable (no Skia rendering backend) each page is instead one FlateDecode RGB image
    /// at <paramref name="dpi"/> (300 default = print quality), as before 2026-09. Must run on the UI thread.</summary>
    public void SavePdf(System.IO.Stream stream, double dpi = 300)
    {
        if (!double.IsFinite(dpi) || dpi <= 0)
            throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "dpi must be a positive finite number.");
        BeginPrint();
        try { SavePdfPages(stream, dpi); }
        finally { EndPrint(); }
    }

    private void SavePdfPages(System.IO.Stream stream, double dpi)
    {
        byte[]? vector = null;
        try { vector = RenderVectorPdf(); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
        finally { TrimLayoutCache(_layoutStamp); }
        if (vector != null)
        {
            var bytes = Formatters.PdfFontSubsetter.Subset(vector);
            stream.Write(bytes, 0, bytes.Length);
            return;
        }

        int pages = GetPrintPageCount();
        const double ptPerPx = 72.0 / 96.0;
        Formatters.PdfWriter.Write(stream, PaperWidth * ptPerPx, PaperHeight * ptPerPx, pages, i =>
        {
            var bmp = RenderPrintPage(i, dpi);
            try { return BitmapToRgb24(bmp); }
            finally { (bmp as IDisposable)?.Dispose(); }
        });
    }

    // The vector path: each page drawn by DrawPrintPage onto a Skia PDF page, in points.
    internal byte[] RenderVectorPdf()
    {
        var breaks = ComputePageBreaks(PaperContentWidth, PaperContentHeight);
        using var ms = new System.IO.MemoryStream();
        // Opaque pictures as JPEG: Skia's default keeps them without loss, and six photos of 12 MB made a PDF of 65 MB.
        var options = SkiaSharp.SKDocumentPdfMetadata.Default;
        options.EncodingQuality = 95;
        using (var pdf = SkiaSharp.SKDocument.CreatePdf(ms, options)
            ?? throw new InvalidOperationException("This SkiaSharp build has no PDF backend."))
        {
            for (int i = 0; i < breaks.Count; i++)
            {
                var canvas = pdf.BeginPage((float)(PaperWidth * 72.0 / 96.0), (float)(PaperHeight * 72.0 / 96.0));
                DrawVectorPage(canvas, i, breaks);
                pdf.EndPage();
            }
            pdf.Close();
        }
        return ms.ToArray();
    }

    // One print page onto a Skia canvas whose units are points (a PDF page, or a raster surface a test
    // measures), through Avalonia's Skia bridge. The DIP → point scale is the visual's own transform: the
    // bridge's dpi argument does not scale the drawing — passing 72 left every page drawn at 96 DIPs per
    // inch on a 72-point page, a third past the right edge (seen in a saved PDF). RenderAsync renders
    // synchronously today; blocking the UI thread on one that did not could deadlock, so that counts as
    // "unavailable" and SavePdf falls back to the raster pages.
    internal void DrawVectorPage(SkiaSharp.SKCanvas canvas, int pageIndex, IReadOnlyList<double> breaks)
    {
        double paperW = PaperWidth, paperH = PaperHeight;
        var page = new PrintPageVisual(this, breaks) { PageIndex = pageIndex, Scale = 72.0 / 96.0, Width = paperW, Height = paperH };
        page.Measure(new Size(paperW, paperH));
        page.Arrange(new Rect(0, 0, paperW, paperH));
        var render = Avalonia.Skia.Helpers.DrawingContextHelper.RenderAsync(
            canvas, page, new Rect(0, 0, paperW, paperH), new Vector(96, 96));
        if (!render.IsCompleted)
            throw new InvalidOperationException("Avalonia's Skia bridge did not render synchronously.");
        render.GetAwaiter().GetResult();
    }

    // BGRA8888 or RGBA8888 -> packed top-down RGB24. Alpha is always 255 here: print pages start from an
    // opaque white fill. The order is the bitmap's own: Skia renders RGBA on macOS, and reading that as BGRA
    // swapped red and blue in every raster page.
    internal static (int width, int height, byte[] rgb) BitmapToRgb24(Avalonia.Media.Imaging.Bitmap bmp)
    {
        bool rgbaOrder = bmp.Format == Avalonia.Platform.PixelFormat.Rgba8888;
        var ps = bmp.PixelSize;
        int stride = ps.Width * 4;
        var bgra = new byte[stride * ps.Height];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            bmp.CopyPixels(new PixelRect(ps), handle.AddrOfPinnedObject(), bgra.Length, stride);
        }
        finally { handle.Free(); }

        var rgb = new byte[ps.Width * ps.Height * 3];
        int r = rgbaOrder ? 0 : 2, b = rgbaOrder ? 2 : 0;
        for (int i = 0, j = 0; i < bgra.Length; i += 4, j += 3)
        {
            rgb[j] = bgra[i + r];
            rgb[j + 1] = bgra[i + 1];
            rgb[j + 2] = bgra[i + b];
        }
        return (ps.Width, ps.Height, rgb);
    }

    // --- The single doc<->view coordinate choke point (P-milestone Phase 2). ---
    // Document space = the continuous layout every walker computes in. View space = control
    // coordinates with page chrome (desk centering, paper margins, inter-page gaps) injected.
    // Render, caret/IME geometry and BringIntoView map doc->view; pointer input maps view->doc
    // once at entry. Both are identity when page view is off.

    internal Point MapDocToView(Point doc)
    {
        if (!IsPaged) return doc;
        int i = PageOfDocY(doc.Y);
        return new Point(doc.X + PagedContentLeftView, doc.Y + (PagedContentTopView(i) - EnsurePageBreaks()[i]));
    }

    // A click below a page's slice — the room a table or picture left when it moved to the next page, the bottom margin, the
    // gap — is that page's last line. Clamped to the slice's very end it landed in the grab zone of the object that moved
    // (its top edge sits at the break): the room acted like the table or picture (2026-11-08). Kept clear of every edge grab
    // zone (±3).
    private const double BelowSliceInset = 6;

    internal Rect MapDocToView(Rect doc)
        => IsPaged ? new Rect(MapDocToView(doc.TopLeft), doc.Size) : doc;

    internal Point MapViewToDoc(Point view)
    {
        if (!IsPaged) return view;
        var br = EnsurePageBreaks();
        if (PagedChrome)
        {
            double band = PaperHeight + PageGap;
            int i = Math.Clamp((int)Math.Floor((view.Y - PageGap) / band), 0, br.Count - 1);
            // Clamp into the page's content slice: clicks on the top/bottom paper margin or in the gap
            // resolve to that page's first/last line instead of bleeding into the neighboring page.
            double sliceLen = i + 1 < br.Count ? Math.Max(0, br[i + 1] - br[i] - 0.01) : double.MaxValue;
            double local = Math.Clamp(view.Y - ContentTopView(i), 0, sliceLen);
            if (view.Y - ContentTopView(i) > sliceLen) local = Math.Max(0, sliceLen - BelowSliceInset);
            return new Point(view.X - PageContentOffsetX, br[i] + local);
        }
        // Bare column: pages are content slices separated by NoChromePageGap (heights vary, so search
        // rather than divide). A click in a gap clamps to the page above's last line.
        int p = 0;
        while (p < br.Count - 1 && view.Y >= PagedContentTopView(p + 1)) p++;
        double len = p + 1 < br.Count ? Math.Max(0, br[p + 1] - br[p] - 0.01) : double.MaxValue;
        double loc = Math.Clamp(view.Y - PagedContentTopView(p), 0, len);
        if (view.Y - PagedContentTopView(p) > len) loc = Math.Max(0, len - BelowSliceInset);
        return new Point(view.X - NoChromeColX, br[p] + loc);
    }

    // Document-space y positions where each page's content starts; [0] is always 0. An atom taller
    // than pageContentHeight (huge image/table) gets a page of its own and overflows it (v1 contract:
    // no intra-row table splits, no image scaling). The image branch must never touch img.Image —
    // the getter lazily decodes RawBytes (N6-2) and pagination has to stay decode-free.
    internal List<double> ComputePageBreaks(double contentWidth, double pageContentHeight)
        => ComputePageBreaksCore(contentWidth, pageContentHeight, recordBlockMap: false);

    private List<double> ComputePageBreaksCore(double contentWidth, double pageContentHeight, bool recordBlockMap)
    {
        var breaks = new List<double> { 0 };
        if (Document == null || pageContentHeight <= 0) return breaks;

        int n = Document.Blocks.Count, bi = 0;
        if (recordBlockMap && (_blockStarts == null || _blockStarts.Length != n + 1))
        {
            _blockStarts = new double[n + 1];
            _blockMapBlocks = new Block[n];
        }

        double y = 0;         // continuous doc-space offset (mirrors MeasureContentHeight)
        double pageStart = 0; // doc-space y where the current page began
        const double eps = 0.01; // float noise must not split an exactly-full page

        void PlaceAtom(double height)
        {
            if (y + height > pageStart + pageContentHeight + eps && y > pageStart)
            {
                breaks.Add(y);
                pageStart = y;
            }
            y += height;
        }

        foreach (var block in Document.Blocks)
        {
            if (recordBlockMap) { _blockStarts![bi] = y; _blockMapBlocks![bi++] = block; }
            y += TopGapOf(block);
            // Block height + layout objects come from the single source (G1 BlockExtent), so the
            // vertical advance here can never drift from MeasureContentHeight / the hit-tests. Only the
            // *within-block* atom split (table rows, paragraph lines) is pagination-specific and stays.
            double height = BlockExtent(block, contentWidth, y, out var tableLayout);
            if (tableLayout is { } tl)
            {
                // Rows are the atoms (Word's default): a table taller than the remaining page
                // continues on the next page at a row boundary — the page-view clip+replay then
                // shows the leading rows on one page and the rest on the next automatically.
                // (Cells spanning rows across a break are split visually, like Word.) The row heights
                // sum to BlockExtent's TotalHeight, so PlaceAtom advances y by the same amount.
                for (int r = 0; r < ((TableBlock)block).Rows; r++)
                    PlaceAtom(tl.RowY[r + 1] - tl.RowY[r]);
            }
            else if (block is Paragraph para && GetParagraphLength(para) > 0)
            {
                double paraTop = y;
                // A paragraph that ends on the current page adds no break whatever its lines are (every line
                // ends at or above its bottom), so only one that crosses the boundary needs them — about one per
                // page. Reading the lines of every paragraph kept a layout for each in the cache.
                if (paraTop + height > pageStart + pageContentHeight + eps)
                {
                    // Line atom boundaries come from the layout's own line-top positions (the same
                    // geometry Render draws at), NOT from summing TextLine.Height — line spacing /
                    // LineHeight overrides make height sums drift from real line tops, which sliced
                    // glyphs in half at page boundaries.
                    var bottoms = LineBottoms(para, ParagraphWrapWidth(para, contentWidth));
                    double atomTop = 0;
                    foreach (double atomBottom in bottoms)
                    {
                        if (paraTop + atomBottom > pageStart + pageContentHeight + eps && paraTop + atomTop > pageStart)
                        {
                            breaks.Add(paraTop + atomTop);
                            pageStart = paraTop + atomTop;
                        }
                        atomTop = atomBottom;
                    }
                }
                y = paraTop + height;
            }
            else
            {
                // Indivisible single-atom block: image, divider, or an empty paragraph.
                PlaceAtom(height);
            }
            y += block.MarginBottom;
        }
        if (recordBlockMap)
        {
            _blockStarts![n] = y;
            _blockMapWidth = contentWidth;
            _blockMapValid = true;
        }
        return breaks;
    }
}
