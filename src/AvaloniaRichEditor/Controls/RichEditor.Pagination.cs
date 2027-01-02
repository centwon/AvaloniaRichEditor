using System;
using System.Collections.Generic;
using System.Linq;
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
    // with the document, so it counts as a change to it and is an undo step of its own (1.5.0); a page property the host
    // sets is neither, nor is a viewer's, which has nothing to save.
    internal void EditDocumentPageSetup(System.Action change)
    {
        var before = (PageSize, PageOrientation, ShowPageBoundaries, PageMargin);
        var old = Document?.PageSetup;
        _documentPageSetupEdit++;
        try { change(); }
        finally { _documentPageSetupEdit--; }
        if (Document == null || IsReadOnly || before == (PageSize, PageOrientation, ShowPageBoundaries, PageMargin)) return;
        // Checkpointed only now, with the setup of before put back for it: picking what is there already is no step.
        var picked = Document.PageSetup;
        Document.PageSetup = old;
        PushUndo();
        Document.PageSetup = picked;
        NotifyStatus();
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
    internal double PagePadLeft => Margins.LeftDips;
    internal double PagePadRight => Margins.RightDips;
    internal double PagePadTop => Margins.TopDips;
    internal double PagePadBottom => Margins.BottomDips;
    private PageMargins Margins => _shownSetup?.Margin ?? PageMargin;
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
    internal bool IsPaged => (_shownSetup?.View ?? ViewMode) == RichEditorViewMode.Page && (_shownSetup?.Size ?? PageSize) != RichEditorPageSize.Continuous;
    // Paged AND showing chrome -> the gap-injecting page-stack layout. Paged without chrome -> a
    // fixed-width centered column flowing continuously (no desk, no inter-page gaps).
    private bool PagedChrome => IsPaged && (_shownSetup?.Boundaries ?? ShowPageBoundaries);

    // Paper pixel dimensions at 96 DPI (portrait), then swapped for landscape. Continuous falls back
    // to A4 for print/PDF (you can't print an unbounded-width column), but its layout width comes from
    // the control, not these.
    // The table itself lives in Documents.PageSetup so the RTF writer uses the very same numbers.
    private (double w, double h) PaperDims => Documents.PageSetup.PaperDips(_shownSetup?.Size ?? PageSize, _shownSetup?.Orientation ?? PageOrientation);

    internal double PaperWidth => PaperDims.w;
    internal double PaperHeight => PaperDims.h;
    internal double PaperContentWidth => PaperWidth - PagePadLeft - PagePadRight;
    internal double PaperContentHeight => PaperHeight - PagePadTop - PagePadBottom;

    // The layout has room of its own beside the text, which keeps it off the edges of a view without paper: 10 before it
    // (ParaLeft, a table's left edge) and 20 after it (ParagraphWrapWidth). A page has its margins for that, and the two
    // added up (#147): so on paper the layout is that much wider than the room between the margins, and drawn 10 farther
    // left. In document space the text starts at 10 on paper as elsewhere.
    private const double DocContentLeft = 10;
    internal double PaperLayoutWidth => PaperContentWidth + DocContentLeft + 20;
    // What starts at DocContentLeft and is no text — a table, a picture, a divider — goes to the margin on paper too, and 10
    // farther than the text elsewhere.
    internal double BlockRoom => IsPaged ? PaperContentWidth : Bounds.Width - 20;
    // On paper a quote's bar stands 10 out into the page's margin: a page is drawn from there on, from the paper's left edge,
    // and the bar goes no farther than that edge (MinBarX, in document space).
    private double PageClipLeft => Math.Max(0, PagePadLeft - DocContentLeft);
    private double MinBarX => PagedChrome || _onPaper ? DocContentLeft - PagePadLeft : 0;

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
        double room = PaperContentWidth; // of the header and the footer: the footer ends before the page's number
        void DrawSmall(string text, bool top, bool right)
        {
            var ft = new Avalonia.Media.FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
                Avalonia.Media.FlowDirection.LeftToRight, typeface, 11, Avalonia.Media.Brushes.Gray);
            if (!right)
            {
                ft.MaxLineCount = text.Split('\n').Length;
                ft.MaxTextWidth = Math.Max(1, room);
                ft.Trimming = TextTrimming.CharacterEllipsis;
            }
            double band = top ? PagePadTop : PagePadBottom;
            if (ft.Height > band) return;
            if (right) room -= ft.Width + 12;
            double x = right ? paper.X + PagePadLeft + PaperContentWidth - ft.Width : paper.X + PagePadLeft;
            double bandCenter = top ? paper.Y + PagePadTop / 2 : paper.Bottom - PagePadBottom / 2;
            ctx.DrawText(ft, new Point(x, bandCenter - ft.Height / 2));
        }
        if (!string.IsNullOrEmpty(PageHeader)) DrawSmall(PageHeader!, top: true, right: false);
        if (ShowPageNumbers) DrawSmall($"{pageIndex + 1} / {pageCount}", top: false, right: true);
        if (!string.IsNullOrEmpty(PageFooter)) DrawSmall(PageFooter!, top: false, right: false);
    }

    // Page-start positions in continuous document space; recomputed by MeasureOverride (every edit
    // funnels through InvalidateMeasure via NotifyStatus) and lazily on first use.
    private PageList? _pageBreaks;

    internal PageList EnsurePageBreaks()
        => _pageBreaks ??= ComputePageBreaks(PaperLayoutWidth, PaperContentHeight);

    // The wrap width every walker (render, measure, the three hit-tests, BlockAtY) must use, so
    // pagination and geometry can never disagree. A concrete paper fixes it to the paper's layout
    // width (with or without page chrome); Continuous reflows to the control width.
    internal double ContentLayoutWidth => IsPaged ? PaperLayoutWidth : Bounds.Width;

    // Left edge of the fixed-width text column when paged without page chrome: centered in the control.
    private double NoChromeColX => Math.Max(0, (Bounds.Width - PaperLayoutWidth) / 2);

    private double PageDeskX => Math.Max(0, (Bounds.Width - PaperWidth) / 2);
    private double PageContentOffsetX => PageDeskX + PagePadLeft - DocContentLeft;
    private Rect PageRectView(int i) => new(PageDeskX, PageGap + i * (PaperHeight + PageGap), PaperWidth, PaperHeight);
    internal double ContentTopView(int i) => PageGap + i * (PaperHeight + PageGap) + PagePadTop;

    // Bare-column mode (paged, no chrome) injects this much whitespace between pages, with the dashed
    // separator centered in it — so consecutive pages read as separate without the full page chrome.
    internal const double NoChromePageGap = 40;

    // Per-page content origin in view space, for both paged modes (chrome page-stack and bare column).
    private double PagedContentLeftView => PagedChrome ? PageContentOffsetX : NoChromeColX;
    private double PagedContentTopView(int i) => PagedChrome
        ? ContentTopView(i)                              // desk gap + paper stack + top margin
        : EnsurePageBreaks()[i] + i * NoChromePageGap + EnsurePageBreaks().OverhangBefore(i); // bare column: just the injected gaps

    private int PageOfDocY(double docY)
    {
        var br = EnsurePageBreaks();
        int i = br.Count - 1;
        while (i > 0 && docY < br[i] - 0.001) i--; // a line's top is added up in another order than the break that was made at it
        return i;
    }

    // --- Print rendering (P-milestone Phase 3). ---

    /// <summary>Number of pages the document occupies when paginated for print, at the current
    /// <see cref="PageSize"/> (Continuous falls back to A4). Independent of <see cref="ShowPageBoundaries"/> —
    /// printing always paginates, even from the continuous layout.</summary>
    public int GetPrintPageCount()
        => ComputePageBreaks(PaperLayoutWidth, PaperContentHeight).Count;

    /// <summary>Renders one page to a bitmap at the given DPI (96 = screen preview, 300 = print
    /// quality; a 300-DPI A4 page is ≈2480×3508 px / ~35 MB, so render and dispose page by page).
    /// Page dimensions follow <see cref="PageSize"/> (Continuous falls back to A4). Content only — no caret,
    /// selection highlights, or resize handles. Must run on the UI thread.</summary>
    public Avalonia.Media.Imaging.Bitmap RenderPrintPage(int pageIndex, double dpi = 96)
    {
        if (!double.IsFinite(dpi) || dpi <= 0)
            throw new ArgumentOutOfRangeException(nameof(dpi), dpi, "dpi must be a positive finite number.");
        double paperW = PaperWidth, paperH = PaperHeight, contentW = PaperLayoutWidth, contentH = PaperContentHeight;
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
        double paperW = PaperWidth, paperH = PaperHeight, contentW = PaperLayoutWidth, contentH = PaperContentHeight;
        ctx.FillRectangle(Avalonia.Media.Brushes.White, new Rect(0, 0, paperW, paperH));
        if (Document != null)
        {
            double sliceTop = breaks[pageIndex];
            double sliceBottom = pageIndex + 1 < breaks.Count ? breaks[pageIndex + 1] : double.PositiveInfinity;
            double pageEnd = breaks is PageList pages ? pages.EndOf(pageIndex) : sliceBottom;
            // Same slice clip rule as the page-view render: end the clip where the slice ends.
            var clip = new Rect(PageClipLeft, PagePadTop, paperW - PageClipLeft,
                Math.Min(contentH, pageEnd - sliceTop));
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
                using (ctx.PushTransform(Avalonia.Matrix.CreateTranslation(PagePadLeft - DocContentLeft, PagePadTop - sliceTop)))
                    DrawDocumentBlocks(ctx, contentW, sliceTop, sliceBottom, chrome: false, pageEnd: pageEnd);
                using (ctx.PushClip(new Rect(PageClipLeft, PagePadTop, paperW - PageClipLeft, paperH - PagePadTop)))
                using (ctx.PushTransform(Avalonia.Matrix.CreateTranslation(PagePadLeft - DocContentLeft, PagePadTop - sliceTop)))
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
        var breaks = ComputePageBreaks(PaperLayoutWidth, PaperContentHeight);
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
        return MapDocToView(doc, PageOfDocY(doc.Y));
    }

    private Point MapDocToView(Point doc, int page)
        => new(doc.X + PagedContentLeftView, doc.Y + (PagedContentTopView(page) - EnsurePageBreaks()[page]));

    // A place on the caret's line, on the page that line is on: a line of a split row may go on past the start of the next
    // page (PageList), and its caret stands in that part of it.
    private Point MapCaretToView(Point doc) => IsPaged ? MapDocToView(doc, PageOfDocY(Math.Min(doc.Y + _lastCaretHeight / 2, _lastCaretLineTop) + SliceEdge)) : doc;

    // What says the page of a caret: the top of its line, or the caret itself in one that goes on over the pages. Text beside
    // a table taller than a page stands at the foot of it.
    private double CaretsLineAt(double y, double height, double lineTop, double lineHeight)
        => lineHeight > PaperContentHeight + SliceEdge ? y + height / 2 : lineTop;

    // A click below a page's slice — the room a table or picture left when it moved to the next page, the bottom margin, the
    // gap — is that page's last line. Clamped to the slice's very end it landed in the grab zone of the object that moved
    // (its top edge sits at the break): the room acted like the table or picture (2026-11-08). Kept clear of every edge grab
    // zone (±3); AboveRowEdges does so for one that is not at the slice's end.
    private const double BelowSliceInset = 6;

    internal Rect MapDocToView(Rect doc)
        => IsPaged ? new Rect(MapDocToView(doc.TopLeft), doc.Size) : doc;

    internal Point MapViewToDoc(Point view)
    {
        if (!IsPaged) return view;
        var (page, at) = OnPage(view);
        return OnPageInDoc(page, at);
    }

    // The page a place is on or beside, and where it is from the top left of that page's content.
    private (int page, Point at) OnPage(Point view)
    {
        var br = EnsurePageBreaks();
        if (PagedChrome)
        {
            double band = PaperHeight + PageGap;
            int i = Math.Clamp((int)Math.Floor((view.Y - PageGap) / band), 0, br.Count - 1);
            // Clamp into the page's content slice: clicks on the top/bottom paper margin or in the gap
            // resolve to that page's first/last line instead of bleeding into the neighboring page.
            return (i, new Point(view.X - PageContentOffsetX, view.Y - ContentTopView(i)));
        }
        // Bare column: pages are content slices separated by NoChromePageGap (heights vary, so search
        // rather than divide). A click in a gap clamps to the page above's last line.
        int p = 0;
        while (p < br.Count - 1 && view.Y >= PagedContentTopView(p + 1)) p++;
        return (p, new Point(view.X - NoChromeColX, view.Y - PagedContentTopView(p)));
    }

    // Whether a place is above or below what its page shows: on a margin, in the gap between two pages, in the room below a
    // short one. The caret goes to the nearest line from there (MapViewToDoc), but what stands on that line is not under the
    // pointer: a drag on the margin made a row higher or a column wider, or moved the picture or table the page began with.
    // An edge at the page's very top is, to its width. `past`: how far below the page something on it reaches. Over the first
    // line of a cell that begins lower there is nothing but the edges of the columns.
    private bool OffPages(Point view, double past = 0)
    {
        if (!IsPaged) return false;
        var (page, at) = OnPage(view);
        double y = EnsurePageBreaks()[page] + at.Y;
        return at.Y < -EdgeReach || y >= PageFoot(page, at.X) + past
            || y < PageHead(page, at.X) - EdgeReach && OnPageInDoc(page, at) is var p && !_columnBoundaries.Exists(b => b.rect.Contains(p));
    }

    private const double EdgeReach = 3; // of a row's or column's edge (_rowBoundaries), to each side
    private const double HandleReach = 9; // of a picture's handles (PictureHandles)

    // A place given from the top left of a page's content. Above what the page shows there it is on the first line of that, and
    // not right at its top: the last line of the page before ends there, and took it.
    private Point OnPageInDoc(int page, Point at)
    {
        double y = EnsurePageBreaks()[page] + at.Y, foot = PageFoot(page, at.X);
        if (y >= foot) y = AboveRowEdges(at.X, foot - BelowSliceInset);
        return new Point(at.X, Math.Max(y, page == 0 ? 0 : PageHead(page, at.X) + SliceEdge));
    }

    // Where in the document what the page shows at x begins.
    private double PageHead(int page, double x) => page == 0 ? 0 : EnsurePageBreaks().GoesOnFrom(page, x);

    // Where in the document what the page shows at x ends.
    private double PageFoot(int page, double x)
    {
        var br = EnsurePageBreaks();
        double foot = page + 1 < br.Count ? br.GoesOnTo(page, x) : double.PositiveInfinity;
        return PagedChrome ? Math.Min(foot, br[page] + PaperContentHeight) : foot; // the paper shows no more of a line taller than it
    }

    // What the page a place is on shows in the column there, of a place MapViewToDoc gave. What is taller than a page is on
    // several: beside it, what both of them show.
    private (double Top, double End) PagePartAt(Point p)
    {
        int page = PageOfDocY(p.Y);
        double top = PageHead(page, p.X), end = PageFoot(page, p.X);
        if (page == 0 || p.Y >= EnsurePageBreaks().GoesOnTo(page - 1, p.X)) return (top, end);
        return (PageHead(page - 1, p.X), p.Y < top ? top : end); // the page before goes on there
    }

    // `y`, or the nearest place above it that is on no edge of a table's row. The foot of a table in a line is above the line's
    // where text beside it goes lower, and that of a table in its last row above that.
    private double AboveRowEdges(double x, double y)
    {
        while (_rowBoundaries.FindIndex(b => b.rect.Contains(new Point(x, y))) is >= 0 and var i) y = _rowBoundaries[i].rect.Y - 1;
        return y;
    }

    // Document-space y positions where each page's content starts; [0] is always 0. A picture taller than
    // pageContentHeight gets a page of its own and overflows it (v1 contract: no image scaling). The image branch
    // must never touch img.Image — the getter lazily decodes RawBytes (N6-2) and pagination has to stay decode-free.
    internal PageList ComputePageBreaks(double contentWidth, double pageContentHeight)
        => ComputePageBreaksCore(contentWidth, pageContentHeight, recordBlockMap: false);

    // What goes on below the next page's start, from x to x: in a cell, and beside the table too where the cell is at its side —
    // a press there is on the cell's lines. `Again`: taller than a page, and on the next one too (ItemOnPage).
    internal readonly record struct CellOver(double Left, double Right, double Bottom, bool Again);

    // The page starts, and where each page ends. The two differ where a page ends inside the cells of a table: the next page
    // starts at the first line that did not fit, whichever cell it is in, and a line that began above it in the cell beside
    // goes on below that place, on the page it began on. What stands in a cell is on the page its top is on (ItemOnPage).
    internal sealed class PageList : List<double>
    {
        private readonly List<(double End, List<CellOver>? Over, double Overhang)> _ends = new();

        public PageList() => Add(0);

        public void Break(double at) => Break(at, at, null);

        // `over`: what goes on below the next page's start, where there are cells it could be in.
        public void Break(double at, double end, List<CellOver>? over)
        {
            _ends.Add((end, over, OverhangBefore(Count - 1) + Math.Max(0, end - at)));
            Add(at);
        }

        public double EndOf(int page) => page < _ends.Count ? _ends[page].End : double.PositiveInfinity;

        // The page ends inside cells, not at the edge of a row, picture or table.
        public bool CutsCells(int page) => page < _ends.Count && _ends[page].Over != null;

        // How far down the page (not the last one) goes at x: to the foot of the line or picture that goes on there below the
        // next page's start, or to that start.
        public double GoesOnTo(int page, double x) => OverAt(page, x) is { } r ? Math.Min(r.Bottom, _ends[page].End) : this[page + 1];

        // Where the page (not the first one) begins at x: below what is on the page before down to there.
        public double GoesOnFrom(int page, double x) => OverAt(page - 1, x) is { Again: true } ? this[page] : GoesOnTo(page - 1, x);

        private CellOver? OverAt(int page, double x)
        {
            foreach (var r in _ends[page].Over ?? new()) if (x >= r.Left && x < r.Right) return r;
            return null;
        }

        // How much of the pages before this one is drawn below the start of the page after it.
        public double OverhangBefore(int page) => page == 0 ? 0 : _ends[page - 1].Overhang;
    }

    private const double BreakEps = 0.01; // float noise must not split an exactly-full page

    private PageList ComputePageBreaksCore(double contentWidth, double pageContentHeight, bool recordBlockMap)
    {
        var breaks = new PageList();
        if (Document == null || pageContentHeight <= 0) return breaks;

        int n = Document.Blocks.Count, bi = 0;
        if (recordBlockMap && (_blockStarts == null || _blockStarts.Length != n + 1))
        {
            _blockStarts = new double[n + 1];
            _blockMapBlocks = new Block[n];
        }

        double y = 0;         // continuous doc-space offset (mirrors MeasureContentHeight)
        double plainY = 0;    // the same without the composition, for the block map (see MeasureContentHeight)
        double pageStart = 0; // doc-space y where the current page began
        CellBreaker? cells = null;

        void PlaceAtom(double height)
        {
            if (y + height > pageStart + pageContentHeight + BreakEps && y > pageStart)
            {
                breaks.Break(y);
                pageStart = y;
            }
            y += height;
        }

        // A table that ends at `bottom` goes on over as many pages as it takes.
        void GoOn(TableBlock tb, in TableLayout tl, double bottom)
        {
            while (bottom > pageStart + pageContentHeight + BreakEps)
            {
                var (at, end, over) = (cells ??= new CellBreaker(this, pageContentHeight)).NextPage(tb, tl, pageStart);
                // The rest is room with nothing in it, or a picture taller than the page; or so far down (a file may state
                // a height of 1e300) that a page more is the same number.
                if (!(at < bottom - BreakEps && at > pageStart)) break;
                breaks.Break(at, end, over);
                pageStart = at;
            }
        }

        foreach (var block in Document.Blocks)
        {
            if (recordBlockMap) { _blockStarts![bi] = plainY; _blockMapBlocks![bi++] = block; }
            double gap = TopGapOf(block);
            y += gap;
            // Block height + layout objects come from the single source (G1 BlockExtent), so the
            // vertical advance here can never drift from MeasureContentHeight / the hit-tests. Only the
            // *within-block* atom split (table rows, paragraph lines) is pagination-specific and stays.
            double height = BlockExtent(block, contentWidth, y, out var tableLayout);
            plainY += gap + height + block.MarginBottom;
            if (tableLayout is { } tl)
            {
                // Rows are the atoms (Word's default): a table taller than the remaining page
                // continues on the next page at a row boundary — the page-view clip+replay then
                // shows the leading rows on one page and the rest on the next automatically. A row
                // taller than a page goes on at a line of its cells (CellBreaker): it was one atom too,
                // and what did not fit its page was on none (1.5.0).
                y += height;
                GoOn((TableBlock)block, tl, y);
            }
            else if (block is Paragraph para && (GetParagraphLength(para) > 0 || Composing(para)))
            {
                double paraTop = y, width = ParagraphWrapWidth(para, contentWidth);
                // The render walk draws the composition with the text, so the pages have to have room for it: it was drawn over
                // the bottom margin until it was committed.
                if (Composing(para)) height = PreeditAwareHeight(para, width);
                // A paragraph that ends on the current page adds no break whatever its lines are (every line
                // ends at or above its bottom), so only one that crosses the boundary needs them — about one per
                // page. Reading the lines of every paragraph kept a layout for each in the cache.
                if (paraTop + height > pageStart + pageContentHeight + BreakEps)
                {
                    // Line atom boundaries come from the layout's own line-top positions (the same
                    // geometry Render draws at), NOT from summing TextLine.Height — line spacing /
                    // LineHeight overrides make height sums drift from real line tops, which sliced
                    // glyphs in half at page boundaries.
                    double atomTop = 0;
                    foreach (double atomBottom in DrawnLineBottoms(para, width))
                    {
                        if (paraTop + atomBottom > pageStart + pageContentHeight + BreakEps && paraTop + atomTop > pageStart)
                        {
                            breaks.Break(paraTop + atomTop);
                            pageStart = paraTop + atomTop;
                        }
                        if (TallTable(para, width, ParaLeft(para), paraTop, atomTop, atomBottom, pageContentHeight) is var (table, at)) GoOn(table, at, at.RowY[^1]);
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
            _blockStarts![n] = plainY;
            _blockMapWidth = contentWidth;
            _blockMapValid = true;
        }
        return breaks;
    }

    // The table in a line taller than a page, of the paragraph at x, y: it goes on over the pages at its own rows and lines, as
    // one that is a block. It was one piece, and what its page did not hold was on none. Of several, the tallest.
    private (TableBlock Table, TableLayout Layout)? TallTable(Paragraph p, double width, double x, double y, double lineTop, double lineBottom, double pageHeight)
    {
        if (lineBottom - lineTop <= pageHeight + SliceEdge) return null; // as FlushInlineTableDraws has it
        (TableBlock, TableLayout)? tallest = null;
        Avalonia.Media.TextFormatting.TextLayout? layout = null;
        int off = 0;
        foreach (var inline in p.Inlines)
        {
            if (inline is InlineTable it)
            {
                layout ??= PreeditAwareLayout(p, width);
                int drawn = off + (Composing(p) && off >= _caretPosition.Offset ? _preeditText!.Length : 0);
                foreach (var r in layout.HitTestTextRange(drawn, 1))
                {
                    if (r.Bottom <= lineTop + SliceEdge || r.Bottom > lineBottom + SliceEdge) break;
                    double height = LayoutTable(it.Table, 0, 0).TotalHeight;
                    if (height > (tallest?.Item2.TotalHeight ?? 0))
                        tallest = (it.Table, LayoutTable(it.Table, x + r.X + InlineTablePad, y + r.Bottom - height - InlineTablePad));
                    break;
                }
            }
            off += InlineLen(inline);
        }
        return tallest;
    }

    private bool Composing(Paragraph p) => !string.IsNullOrEmpty(_preeditText) && ReferenceEquals(_caretPosition.Paragraph, p);

    // LineBottoms of the paragraph as it is drawn, the composition in it.
    private double[] DrawnLineBottoms(Paragraph p, double width)
    {
        if (!Composing(p)) return LineBottoms(p, width);
        var lines = PreeditAwareLayout(p, width).TextLines;
        var bottoms = new double[lines.Count];
        double y = 0;
        for (int i = 0; i < lines.Count; i++) bottoms[i] = y += lines[i].Height;
        return bottoms;
    }

    // Finds where a page ends in a table. Made for one walk over the pages: it keeps where the blocks of a cell stand, which
    // every page of a cell that takes a hundred of them asks for.
    private sealed class CellBreaker
    {
        private readonly RichEditor _ed;
        private readonly double _pageHeight;
        private readonly Dictionary<TableCell, double[]> _tops = new();
        private readonly Dictionary<TableBlock, List<(int r, int c, Rect rect)>> _spans = new();
        private readonly Dictionary<(Paragraph, int), (TableBlock Table, TableLayout Layout)?> _tall = new();
        private bool _wholeRows = true; // see InTable; false for the answer without that

        public CellBreaker(RichEditor editor, double pageHeight)
        {
            _ed = editor;
            _pageHeight = pageHeight;
        }

        // The end of the page that starts at `pageStart` and that the table goes on past: where the next one starts, where
        // this one's cells end, and what goes on from the one to the other (null when no cell does).
        public (double at, double end, List<CellOver>? over) NextPage(TableBlock tb, in TableLayout tl, double pageStart)
        {
            double limit = pageStart + _pageHeight, at = InTable(tb, tl, limit, pageStart);
            // Kept whole for the sake of its edge, a row beside a merged cell began a page that ended a few pixels on, where what
            // that cell goes on with had no room either: a page with nothing on it. The row is split there one way or the other.
            if (CellsAcross(tb, tl, at).Any())
            {
                _wholeRows = false;
                double split = InTable(tb, tl, limit, pageStart);
                _wholeRows = true;
                if (split > at + BreakEps && split <= limit + BreakEps && InTable(tb, tl, at + _pageHeight, at) <= split + BreakEps) at = split;
            }
            double end = at;
            List<CellOver>? over = null;
            foreach (var (r, c, rect) in CellsAcross(tb, tl, at)) AddOver(tb.Cells[r][c], rect, tl, at, over ??= new(), double.NegativeInfinity, double.PositiveInfinity);
            foreach (var o in over ?? new()) end = Math.Max(end, o.Bottom);
            return (at, Math.Max(at, Math.Min(end, limit)), over); // the next one starts below the limit after a line taller than a page
        }

        // Where a page with room down to `limit` ends in the table, which goes on past it: at a row that fits a page, or at
        // the first thing in the cells that is not above the limit.
        private double InTable(TableBlock tb, in TableLayout tl, double limit, double pageStart)
        {
            int row = RowAt(tl, limit);
            double top = tl.RowY[row], at = tl.RowY[row + 1];
            bool whole = top >= limit - BreakEps || _wholeRows && Fits(tl, row, pageStart);
            if (whole) at = top;
            foreach (var (r, c, rect) in CellsAcross(tb, tl, limit))
                if (!whole || rect.Y < top - BreakEps) // not the cells of a row that moves whole
                    at = Math.Min(at, InCell(tb.Cells[r][c], rect, limit, pageStart));
            // Not between a row's edge and its first line; and a row that fits a page is not split for the sake of a merged
            // cell beside it.
            if (!_wholeRows) return at;
            int cut = RowAt(tl, at);
            top = tl.RowY[cut];
            if (top > pageStart + BreakEps && at > top + BreakEps && (at <= top + CellInset + BreakEps || Fits(tl, cut, pageStart))) at = top;
            return at;
        }

        private bool Fits(in TableLayout tl, int row, double pageStart)
            => tl.RowY[row + 1] - tl.RowY[row] <= _pageHeight + BreakEps && tl.RowY[row] > pageStart + BreakEps;

        // The first row that ends below `y`, or the last one.
        private static int RowAt(in TableLayout tl, double y)
        {
            int lo = 0, hi = tl.RowY.Length - 2;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (tl.RowY[mid + 1] > y + BreakEps) hi = mid; else lo = mid + 1; }
            return lo;
        }

        // The cells that begin above `y` and end below it. (By row, not all of them: a table may have thousands.)
        private IEnumerable<(int r, int c, Rect rect)> CellsAcross(TableBlock tb, TableLayout tl, double y)
        {
            if (!_spans.TryGetValue(tb, out var spans))
                _spans[tb] = spans = tl.AnchorRects.FindAll(a => a.rect.Bottom > tl.RowY[a.r + 1] + BreakEps);
            int row = RowAt(tl, y), at = 0, end = tl.AnchorRects.Count;
            while (at < end) { int mid = (at + end) >> 1; if (tl.AnchorRects[mid].r < row) at = mid + 1; else end = mid; }
            if (tl.RowY[row] < y - BreakEps && tl.RowY[row + 1] > y + BreakEps)
                for (; at < tl.AnchorRects.Count && tl.AnchorRects[at] is var a && a.r == row; at++)
                    if (a.rect.Bottom <= tl.RowY[row + 1] + BreakEps) yield return a;
            foreach (var a in spans)
                if (a.rect.Y < y - BreakEps && a.rect.Bottom > y + BreakEps) yield return a;
        }

        // Where the blocks of a cell begin, and where the last of them ends.
        private double[] Tops(TableCell cell, Rect rect)
        {
            if (_tops.TryGetValue(cell, out var tops)) return tops;
            tops = new double[cell.Blocks.Count + 1];
            tops[0] = rect.Y + CellInset + _ed.CellContentOffsetY(cell, rect);
            double width = Math.Max(10, rect.Width - 2 * CellInset);
            for (int i = 0; i < cell.Blocks.Count; i++)
                tops[i + 1] = tops[i] + cell.Blocks[i] switch
                {
                    Paragraph p => _ed.PreeditAwareHeight(p, Math.Max(10, width - CellParaLeft(p))),
                    ImageBlock im => CellImageSize(im, width).h,
                    DividerBlock => DividerHeight,
                    TableBlock nt => _ed.LayoutTable(nt, 0, 0).TotalHeight,
                    _ => 0,
                };
            return _tops[cell] = tops;
        }

        // The first block that ends below `y`; the count when none does.
        private static int BlockAt(double[] tops, double y)
        {
            int lo = 0, hi = tops.Length - 1;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (tops[mid + 1] > y + BreakEps) hi = mid; else lo = mid + 1; }
            return lo;
        }

        // The table in a line, taller than a page, of a cell's paragraph at `top`.
        private (TableBlock Table, TableLayout Layout)? Tall(Paragraph p, Rect rect, double top, int line, double lineTop, double lineBottom)
        {
            if (!_tall.TryGetValue((p, line), out var tall))
                _tall[(p, line)] = tall = _ed.TallTable(p, LineWidth(p, rect), rect.X + CellInset + CellParaLeft(p), top, lineTop, lineBottom, _pageHeight);
            return tall;
        }

        // The top of the first line, picture, rule or row of the cell that does not end above the limit; infinity when all do.
        // One that began the page and is taller than it has had its page: what comes after it, or after as much of its table.
        private double InCell(TableCell cell, Rect rect, double limit, double pageStart)
        {
            var tops = Tops(cell, rect);
            int i = BlockAt(tops, limit);
            if (i == cell.Blocks.Count) return double.PositiveInfinity;
            double top = tops[i], after = i + 1 < cell.Blocks.Count ? tops[i + 1] : double.PositiveInfinity;
            if (top >= limit - BreakEps) return top;
            // What stands under the padding of a cell that began the page began it too: that page had nothing but the padding.
            if (rect.Y <= pageStart + BreakEps) pageStart = Math.Max(pageStart, rect.Y + CellInset);
            switch (cell.Blocks[i])
            {
                case Paragraph p:
                    double lineTop = 0;
                    int line = 0;
                    foreach (double bottom in DrawnLines(p, rect))
                    {
                        if (top + bottom > limit + BreakEps)
                        {
                            if (top + lineTop > pageStart + BreakEps) return top + lineTop;
                            if (Tall(p, rect, top, line, lineTop, bottom) is var (table, at) && at.RowY[^1] > limit + BreakEps) return InTable(table, at, limit, pageStart);
                        }
                        (lineTop, line) = (bottom, line + 1);
                    }
                    return after;
                case TableBlock nt:
                    return InTable(nt, Nested(nt, rect, top), limit, pageStart);
                default:
                    return top > pageStart + BreakEps ? top : after;
            }
        }

        // What began above `y` in the cell and goes on below it, to where it ends: as wide as the cell, and at a side of its
        // table to `left` or `right`, where the room the table is in ends.
        private void AddOver(TableCell cell, Rect rect, in TableLayout tl, double y, List<CellOver> over, double left, double right)
        {
            if (rect.X > tl.ColX[0] + BreakEps) left = rect.X;
            if (rect.Right < tl.ColX[^1] - BreakEps) right = rect.Right;
            void Add(double top, double bottom) => over.Add(new CellOver(left, right, bottom, bottom - top > _pageHeight + SliceEdge));
            var tops = Tops(cell, rect);
            int i = BlockAt(tops, y);
            if (i == cell.Blocks.Count || tops[i] >= y - SliceEdge) return;
            switch (cell.Blocks[i])
            {
                case Paragraph p:
                    double lineTop = 0;
                    int line = 0;
                    foreach (double bottom in DrawnLines(p, rect))
                    {
                        if (tops[i] + bottom > y + BreakEps)
                        {
                            if (tops[i] + lineTop >= y - SliceEdge) return;
                            if (Tall(p, rect, tops[i], line, lineTop, bottom) is var (tall, at))
                                foreach (var (r, c, inner) in CellsAcross(tall, at, y)) AddOver(tall.Cells[r][c], inner, at, y, over, left, right);
                            else Add(tops[i] + lineTop, tops[i] + bottom);
                            return;
                        }
                        (lineTop, line) = (bottom, line + 1);
                    }
                    return;
                case TableBlock nt:
                    var table = Nested(nt, rect, tops[i]);
                    foreach (var (r, c, inner) in CellsAcross(nt, table, y)) AddOver(nt.Cells[r][c], inner, table, y, over, left, right);
                    return;
                default:
                    Add(tops[i], tops[i + 1]);
                    return;
            }
        }

        private double[] DrawnLines(Paragraph p, Rect rect)
            => _ed.DrawnLineBottoms(p, LineWidth(p, rect));

        private static double LineWidth(Paragraph p, Rect rect)
            => Math.Max(10, Math.Max(10, rect.Width - 2 * CellInset) - CellParaLeft(p));

        private TableLayout Nested(TableBlock nt, Rect cell, double top) => _ed.LayoutTable(nt, cell.X + CellInset, top);
    }
}
