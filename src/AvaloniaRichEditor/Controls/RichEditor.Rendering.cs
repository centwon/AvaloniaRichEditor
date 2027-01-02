using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Measure + render pass (content height, MeasureOverride, Render) and the automation-peer hook.
// Part of RichEditor (split out of the main file for readability).
public partial class RichEditor
{
    // Render runs per frame (scrolling, typing, hovering): the fixed accent colors and pens are
    // allocated once instead of per draw call. Immutable variants carry no thread affinity.
    private static readonly Avalonia.Media.Immutable.ImmutableSolidColorBrush AccentBrush = new(Color.FromArgb(255, 0, 120, 215));
    private static readonly Avalonia.Media.Immutable.ImmutableSolidColorBrush AccentFill50 = new(Color.FromArgb(50, 0, 120, 215));
    private static readonly Avalonia.Media.Immutable.ImmutableSolidColorBrush AccentFill60 = new(Color.FromArgb(60, 0, 120, 215));
    private static readonly Avalonia.Media.Immutable.ImmutableSolidColorBrush AccentHandleFill = new(Color.FromArgb(230, 0, 120, 215));
    private static readonly Avalonia.Media.Immutable.ImmutablePen GrayBorderPen = new(Brushes.Gray, 1);
    private static readonly Avalonia.Media.Immutable.ImmutablePen AccentPen2 = new(AccentBrush, 2);
    private static readonly Avalonia.Media.Immutable.ImmutablePen AccentPen15 = new(AccentBrush, 1.5);
    private static readonly Avalonia.Media.Immutable.ImmutablePen AccentBorderPen = new(new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(120, 0, 120, 215)), 1);
    // The guide where a table without borders would have its lines (ShowTableGuides).
    private static readonly Avalonia.Media.Immutable.ImmutablePen TableGuidePen =
        new(new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0x66, 0x7F, 0x9F, 0xCF)), 1,
            new Avalonia.Media.Immutable.ImmutableDashStyle(new double[] { 1, 1 }, 0));
    // Faint dashed marker at page boundaries when a paper size is set but page chrome is off.
    private static readonly Avalonia.Media.Immutable.ImmutablePen PageBreakPen =
        new(new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(110, 0x9E, 0x9E, 0x9E)), 1,
            new Avalonia.Media.Immutable.ImmutableDashStyle(new double[] { 4, 4 }, 0));

    // Total rendered height of the document at the given content width (mirrors the render advancement).
    // Reported via MeasureOverride so the hosting ScrollViewer grows its scrollable extent with content.
    internal double MeasureContentHeight(double width)
    {
        if (Document == null) return 0;
        double yOffset = 0;
        // The block map (see _blockStarts) records the walk the hit-tests make: PLAIN heights, without the
        // composition the extent below adds — so it keeps its own running y.
        int n = Document.Blocks.Count, bi = 0;
        if (_blockStarts == null || _blockStarts.Length != n + 1) { _blockStarts = new double[n + 1]; _blockMapBlocks = new Block[n]; }
        double plainY = 0;
        foreach (var block in Document.Blocks)
        {
            _blockStarts[bi] = plainY;
            _blockMapBlocks![bi++] = block;
            double gap = TopGapOf(block);
            yOffset += gap;
            plainY += gap;
            double h = BlockExtent(block, width, yOffset, out _);
            plainY += h + block.MarginBottom;
            // While the IME composes, the render walk advances by the caret paragraph's height WITH the
            // preedit spliced in, so the extent has to as well — otherwise the scrollable range stays a
            // line short of what is actually drawn and the composition can't be scrolled to at the end
            // of a document. Only the HEIGHT comes from the composition layout: BlockExtent keeps giving
            // the hit-tests and pagination the plain layout, whose indices are logical offsets.
            if (block is Paragraph composing && !string.IsNullOrEmpty(_preeditText)
                && ReferenceEquals(_caretPosition.Paragraph, composing))
                h = PreeditAwareLayout(composing, ParagraphWrapWidth(composing, width)).Height;
            yOffset += h + block.MarginBottom;
        }
        _blockStarts[n] = plainY;
        _blockMapWidth = width;
        _blockMapValid = true;
        return yOffset + 40; // a little breathing room at the bottom
    }

    private double _measuredHeight;

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize)
    {
        base.MeasureOverride(availableSize);
        _blockMapValid = false; // MeasureContentHeight rebuilds it; a measure that does not walk leaves none (see _blockStarts)
        // No edit pending => content is unchanged since the last build, so the layout/table caches can
        // be trusted here too (mirrors Render). This keeps caret-only moves — NotifyStatus funnels every
        // one through InvalidateMeasure — from re-hashing every paragraph via ParagraphSig. An edit runs
        // with the flag off (verified path rebuilds the changed paragraph), and a width change still
        // misses on the width check inside BuildTextLayout and rebuilds correctly.
        _trustLayoutCache = !_textChangedPending;
        try
        {
            bool noWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0;
            if (PagedChrome)
            {
                // Every edit funnels through InvalidateMeasure (NotifyStatus), so recomputing the page
                // breaks here keeps them fresh for render and hit-testing without extra invalidation.
                // Recording the block map here enables O(log N) hover/click hit-testing in page view too.
                _pageBreaks = ComputePageBreaksCore(PaperLayoutWidth, PaperContentHeight, recordBlockMap: true);
                double pw = noWidth ? PaperWidth + 2 * PageGap : Math.Max(availableSize.Width, PaperWidth);
                _measuredHeight = Math.Max(MinHeight, PageGap + _pageBreaks.Count * (PaperHeight + PageGap));
                return new Size(pw, _measuredHeight);
            }
            if (IsPaged)
            {
                // Paged without chrome: a fixed-width column flowing continuously, centered in any extra
                // width, with NoChromePageGap whitespace injected between pages. The control is at least the
                // column wide, so a narrow viewport scrolls horizontally.
                double cw = PaperLayoutWidth;
                _pageBreaks = ComputePageBreaks(cw, PaperContentHeight);
                double contentH = MeasureContentHeight(cw) + (_pageBreaks.Count - 1) * NoChromePageGap + _pageBreaks.OverhangBefore(_pageBreaks.Count - 1);
                _measuredHeight = Math.Max(MinHeight, FiniteExtent(contentH));
                return new Size(noWidth ? cw : Math.Max(availableSize.Width, cw), _measuredHeight);
            }
            double w = noWidth ? A4ContentWidth : availableSize.Width;
            _measuredHeight = Math.Max(MinHeight, FiniteExtent(MeasureContentHeight(w)));
            return new Size(w, _measuredHeight);
        }
        finally { _trustLayoutCache = false; _carriedHeights = null; } // never leak the trusted state past this measure pass
    }

    // Every size and margin a document states is finite — the JSON reader refuses 1e400 — but two of them can add
    // up past double's range, and a font size times its line spacing can on its own. An infinite or NaN desired
    // size is an exception out of Avalonia's layout pass, so a file with two 1e308-high pictures took the host's
    // window down at its first measure (1.3.0 audit, 2026-10-17).
    private static double FiniteExtent(double h) => double.IsNaN(h) ? 0 : Math.Min(h, double.MaxValue);

    // The peer is created lazily (only when assistive tech attaches); kept so state changes
    // (read-only toggle) can be surfaced to it. Null until then.
    private RichEditorAutomationPeer? _automationPeer;

    /// <inheritdoc/>
    protected override Avalonia.Automation.Peers.AutomationPeer OnCreateAutomationPeer()
        => _automationPeer = new RichEditorAutomationPeer(this);

    // Draw-culling redraw contract: blocks outside the viewport are skipped in Render, so scrolling
    // must re-run Render for blocks entering the viewport to appear. Avalonia happens to re-render
    // scrolled content already; subscribing makes that an explicit guarantee instead of an accident.
    private ScrollViewer? _cullScroller;

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _cullScroller = this.FindAncestorOfType<ScrollViewer>();
        if (_cullScroller != null) _cullScroller.ScrollChanged += OnHostScrollChanged;
        // A window has a compositor of its own, so the caret's visual is made anew for each.
        _caretVisual = ElementComposition.GetElementVisual(this)?.Compositor.CreateSolidColorVisual();
        if (_caretVisual == null) return;
        _caretVisual.ClipToBounds = false; // to its bounds it is clipped by whole pixels: a zoomed caret lost its soft left edge
        ElementComposition.SetElementChildVisual(this, _caretVisual);
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ElementComposition.SetElementChildVisual(this, null);
        _caretVisual = null;
        // A running DispatcherTimer is rooted, and roots this editor through its Tick handler: an editor taken off the
        // screen (a closed tab) stayed alive, repainting. Focus restarts the blink when it comes back.
        _caretTimer.Stop();
        _layoutPruneTimer?.Stop();
        CloseOpenContextMenu();
        if (_cullScroller != null)
        {
            _cullScroller.ScrollChanged -= OnHostScrollChanged;
            _cullScroller = null;
        }
    }

    private void OnHostScrollChanged(object? sender, ScrollChangedEventArgs e) => InvalidateVisual();

    // The caret is a visual of its own over the text, so that a blink shows or hides it and nothing else: InvalidateVisual
    // records and paints everything in view again, which it did twice a second for as long as the editor had the focus
    // (2026-12-25). So the blink no longer brings out a change that forgot to ask for a repaint: whatever changes what is
    // drawn has to call InvalidateVisual itself. It is not part of a bitmap a host renders the editor into.
    private CompositionSolidColorVisual? _caretVisual;

    // Where the last Render found the caret (view space): a vertical bar around X. Null with no caret in the document.
    internal (double X, double Top, double Bottom, double Width, IBrush Brush)? _caretBar;

    // How often the content was drawn, for the tests.
    internal int _renders;

    private bool CaretShown => _isCaretVisible && IsFocused && (!IsReadOnly || ShowCaretWhenReadOnly);

    // Puts the caret's visual where the last Render found the caret, shown or hidden. False when it cannot be drawn that
    // way (a CaretBrush that is not one colour); it is then part of the content.
    private bool ShowCaretVisual()
    {
        if (_caretVisual is not { } visual) return false;
        if (_caretBar is not { } bar) { visual.Visible = false; return true; }
        if (bar.Brush is not ISolidColorBrush solid) { visual.Visible = false; return false; }
        visual.Offset = new Vector3D(bar.X - bar.Width / 2, bar.Top, 0);
        visual.Size = new Vector(bar.Width, Math.Max(0, bar.Bottom - bar.Top));
        visual.Color = new Color((byte)Math.Round(solid.Color.A * Math.Clamp(solid.Opacity, 0, 1)), solid.Color.R, solid.Color.G, solid.Color.B);
        visual.Visible = CaretShown;
        return true;
    }

    private void OnCaretTick(object? sender, EventArgs e)
    {
        _isCaretVisible = !_isCaretVisible;
        if (!ShowCaretVisual()) InvalidateVisual();
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        // Was this paint scheduled by a content edit? Read the flag before RaisePendingChangeEvents
        // consumes it. A repaint with no pending edit (a caret move, a scroll) can't have changed any
        // paragraph, so the layout cache may be trusted without re-hashing every paragraph's text.
        bool contentChanged = _textChangedPending;
        _renders++;
        // Flush change events after the edit/caret move that scheduled this paint (off the render stack).
        RaisePendingChangeEvents();
        if (contentChanged) ScheduleLayoutCachePrune(); // an edit may have dropped paragraphs (see there)
        // Transparent fill makes the whole control hit-testable (clicks on empty space below the
        // text must still reach OnPointerPressed). Must cover the full bounds, not a fixed height.
        context.FillRectangle(CanvasBackground ?? Brushes.Transparent, new Rect(Bounds.Size));
        if (Document == null) { _caretBar = null; ShowCaretVisual(); return; }

        _trustLayoutCache = !contentChanged;
        long renderStart = _layoutStamp; // layouts used from here on are this frame's (TrimLayoutCache)
        _imagePixelScale = ScreenPixelScale(); // once per pass: pictures decode for the pixels they cover
        _displayImages.BeginFrame();
        try
        {

        // Recomputed every render so resize handles track the current layout.
        _columnBoundaries.Clear();
        _rowBoundaries.Clear();
        _imageHandles.Clear();
        _cellImageRects.Clear();
        _nestedTableRects.Clear();
        _inlineImageRects.Clear();
        _inlineHandles.Clear();

        // Draw culling (N6-5): blocks fully outside the hosting ScrollViewer's viewport advance
        // yOffset without issuing draw commands, so the scene the render thread rasterizes stays
        // viewport-sized regardless of document length. Layout math, caret geometry, and hit-testing
        // are unaffected (hit-test paths walk the document independently of what was drawn). The
        // block holding the caret or selection anchor always draws so _lastCaretPoint/BringIntoView
        // stay correct even when the caret is scrolled off-screen. No ScrollViewer => no culling.
        double visTop = double.NegativeInfinity, visBottom = double.PositiveInfinity;
        double screenTop = double.NegativeInfinity, screenBottom = double.PositiveInfinity; // without the slack
        if (this.FindAncestorOfType<ScrollViewer>() is { } scroller
            && scroller.TranslatePoint(default, this) is { } vt
            && scroller.TranslatePoint(new Point(0, scroller.Viewport.Height), this) is { } vb)
        {
            // TranslatePoint runs the full transform chain, so zoom (LayoutTransform) is handled.
            double slack = Math.Max(400, vb.Y - vt.Y); // one viewport of slack on each side
            (screenTop, screenBottom) = (vt.Y, vb.Y);
            visTop = vt.Y - slack;
            visBottom = vb.Y + slack;
        }

        Point? caretPoint;
        double caretHeight;
        Rect? blockCaretRect;

        if (!IsPaged)
        {
            // Continuous (Free): one walk at the control width.
            (_viewTop, _viewBottom) = (screenTop, screenBottom);
            (caretPoint, caretHeight, blockCaretRect) = DrawDocumentBlocks(context, Bounds.Width, visTop, visBottom);
            FlushPictureChrome(context);
        }
        else if (!ShowPageBoundaries)
        {
            // Paged without chrome: a centered fixed-width column with NoChromePageGap whitespace
            // injected between pages (a faint dashed line centered in each gap). Replay the block walk
            // once per page under a clip + translation — same gap-injection pattern as the page-stack
            // render, minus the desk/paper/margins. The returned caret stays document-space; MapDocToView
            // adds the centering X and the cumulative gaps.
            var breaks = EnsurePageBreaks();
            caretPoint = null; caretHeight = 20; blockCaretRect = null;
            for (int i = 0; i < breaks.Count; i++)
            {
                double sliceTop = breaks[i];
                double sliceBottom = i + 1 < breaks.Count ? breaks[i + 1] : double.PositiveInfinity;
                double viewTop = PagedContentTopView(i);
                double clipH = i + 1 < breaks.Count ? breaks.EndOf(i) - sliceTop : Math.Max(1, _measuredHeight - viewTop);
                if (viewTop + clipH < visTop || viewTop > visBottom) continue;
                (_viewTop, _viewBottom) = (screenTop - viewTop + sliceTop, screenBottom - viewTop + sliceTop);
                if (i > 0) // dashed separator centered in the gap above this page
                {
                    double sepY = viewTop - NoChromePageGap / 2;
                    context.DrawLine(PageBreakPen, new Point(NoChromeColX, sepY), new Point(NoChromeColX + PaperLayoutWidth, sepY));
                }
                using (context.PushClip(new Rect(NoChromeColX, viewTop, PaperWidth - PagePadLeft + DocContentLeft, clipH)))
                using (context.PushTransform(Matrix.CreateTranslation(NoChromeColX, viewTop - sliceTop)))
                {
                    var (cp, ch, bcr) = DrawDocumentBlocks(context, PaperLayoutWidth, sliceTop, sliceBottom, pageEnd: breaks.EndOf(i));
                    if (cp != null) { caretPoint = cp; caretHeight = ch; }
                    if (bcr != null) blockCaretRect = bcr;
                }
                using (context.PushClip(new Rect(NoChromeColX, viewTop, PaperWidth - PagePadLeft + DocContentLeft, clipH + NoChromePageGap / 2)))
                using (context.PushTransform(Matrix.CreateTranslation(NoChromeColX, viewTop - sliceTop)))
                    FlushPageBottomLines(context);
                // No paper to bound it here: the page's own column, widened into half the gap on each side.
                using (context.PushClip(new Rect(NoChromeColX - 4, viewTop - NoChromePageGap / 2,
                                                 PaperLayoutWidth + 8, clipH + NoChromePageGap)))
                using (context.PushTransform(Matrix.CreateTranslation(NoChromeColX, viewTop - sliceTop)))
                    FlushPictureChrome(context);
            }
            if (caretPoint == null && blockCaretRect == null)
                ResolveOffscreenCaret(context, PaperLayoutWidth, ref caretPoint, ref caretHeight, ref blockCaretRect);
        }
        else
        {
            // Page view (P-milestone Phase 2): paint the grey desk and each visible paper, then
            // replay the (unchanged) block walk once per visible page under a clip + translation —
            // gap injection without per-page reflow. The walk's cull window is the page's document
            // slice, so each replay only issues draw commands for its own page's blocks; a paragraph
            // straddling two pages draws in both replays and the clips split it at the line boundary.
            var breaks = EnsurePageBreaks();
            context.FillRectangle(DeskBrush, new Rect(Bounds.Size));
            caretPoint = null; caretHeight = 20; blockCaretRect = null;
            double dx = PageContentOffsetX;
            for (int i = 0; i < breaks.Count; i++)
            {
                var paper = PageRectView(i);
                if (paper.Bottom < visTop || paper.Y > visBottom) continue;
                context.FillRectangle(Brushes.White, paper);
                context.DrawRectangle(null, GrayBorderPen, paper);
                DrawPageMarginChrome(context, paper, i, breaks.Count);
                var contentBox = new Rect(paper.X + PagePadLeft, paper.Y + PagePadTop,
                    paper.Width - PagePadLeft - PagePadRight, paper.Height - PagePadTop - PagePadBottom);
                double sliceTop = breaks[i];
                double sliceBottom = i + 1 < breaks.Count ? breaks[i + 1] : double.PositiveInfinity;
                // The clip must end where the page's document slice ends, not at the full content
                // box: a page whose slice stops short (next line didn't fit) has leftover room at
                // the bottom, and the next page's first lines would otherwise render into it,
                // sliced mid-glyph at the box edge. (An oversized atom keeps the full box: Min.)
                // To the edge of the paper: a table a little wider than the text, as Word's are, lost its right border at the margin.
                // To the left as far as a quote's bar stands out of the text.
                var clip = new Rect(paper.X + PageClipLeft, contentBox.Y, paper.Width - PageClipLeft,
                    Math.Min(contentBox.Height, breaks.EndOf(i) - sliceTop));
                (_viewTop, _viewBottom) = (screenTop - contentBox.Y + sliceTop, screenBottom - contentBox.Y + sliceTop);
                using (context.PushClip(clip))
                using (context.PushTransform(Matrix.CreateTranslation(dx, contentBox.Y - sliceTop)))
                {
                    var (cp, ch, bcr) = DrawDocumentBlocks(context, PaperLayoutWidth, sliceTop, sliceBottom, pageEnd: breaks.EndOf(i));
                    if (cp != null) { caretPoint = cp; caretHeight = ch; }
                    if (bcr != null) blockCaretRect = bcr;
                }
                using (context.PushClip(new Rect(clip.X, clip.Y, clip.Width, paper.Bottom - clip.Y)))
                using (context.PushTransform(Matrix.CreateTranslation(dx, contentBox.Y - sliceTop)))
                    FlushPageBottomLines(context);
                // The picture chrome (frame, handles) may lie outside the content box, so it is clipped to the paper — but only
                // down to a little past this page's slice: below it is the room a moved object left, or the next page's part
                // of a split table (2026-11-08).
                using (context.PushClip(new Rect(paper.X, paper.Y, paper.Width,
                           Math.Min(paper.Height, clip.Bottom - paper.Y + ChromeOutset))))
                using (context.PushTransform(Matrix.CreateTranslation(dx, contentBox.Y - sliceTop)))
                    FlushPictureChrome(context);
            }
            if (caretPoint == null && blockCaretRect == null)
                ResolveOffscreenCaret(context, PaperLayoutWidth, ref caretPoint, ref caretHeight, ref blockCaretRect);
        }

        PlaceCaretAndBringIntoView(context, caretPoint, caretHeight, blockCaretRect);

        // "Draw table" rubber-band: a dashed rectangle following the cursor (view space, drawn over all
        // content). Only present while a drag is in progress in draw mode.
        if (_tableDrawStart is { } ds && _tableDrawCurrent is { } dc)
        {
            var band = DrawnTableRect(ds, dc);
            context.DrawRectangle(AccentFill50, AccentPen2, band);
            // The picked grid's cell lines and a "rows × cols" label, as the WinUI control draws them: the preview shows
            // the table that will go in, not only its outline (2026-11-09).
            if (_pendingTableDraw is { } pd && band.Width >= 20 && band.Height >= 16)
            {
                for (int col = 1; col < pd.cols; col++)
                {
                    double x = band.X + band.Width * col / pd.cols;
                    context.DrawLine(AccentBorderPen, new Point(x, band.Y), new Point(x, band.Bottom));
                }
                for (int row = 1; row < pd.rows; row++)
                {
                    double y = band.Y + band.Height * row / pd.rows;
                    context.DrawLine(AccentBorderPen, new Point(band.X, y), new Point(band.Right, y));
                }
            }
            if (_pendingTableDraw is { } label)
                context.DrawText(new FormattedText($"{label.rows} × {label.cols}", System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, Typeface.Default, 12, AccentBrush), new Point(dc.X + 8, dc.Y + 4));
        }
        }
        finally
        {
            _trustLayoutCache = false; // never leak the trusted state past this render pass
            // Bound what this frame and the ones before it left behind (see TrimLayoutCache). Nothing holds a
            // layout across a render, and an evicted layout is never disposed, so a reference kept elsewhere
            // stays valid — it is only no longer shared.
            TrimLayoutCache(renderStart);
        }
    }

    private static readonly Avalonia.Media.Immutable.ImmutableSolidColorBrush DeskBrush = new(Color.FromRgb(158, 158, 158));

    // The document block walk: selection highlights, table grids, paragraphs, images, dividers,
    // resize-handle registration and caret geometry, all in continuous document coordinates.
    // A 1px pen is centred on the rect it strokes, so a cell on the table's edge puts half its line OUTSIDE
    // the table's own box. A page break lands exactly on that box, and the page's clip then cut the line in
    // two — part of its weight on one page, the rest on the next (measured 2026-09-20: 67% of a whole line;
    // reported from the demo). Pulling the edges that ARE the table's boundary half a pen inwards keeps all
    // of a table's ink inside the box pagination knows about, and lands those lines on whole pixels, so they
    // also come out crisper. Interior edges are shared by two neighbouring cells and stay centred —
    // insetting those would draw each shared line twice, a pixel apart.
    // The rect to stroke so a pen of this thickness lands just OUTSIDE box, touching none of its pixels.
    // A pen is centred on the rect it strokes, so an outline drawn on a picture's own rect paints over the
    // picture's outermost half-pen on every side — reported from the demo at a high zoom (2026-09-23) as the
    // picture being "cut by a pixel or two". A table's borders go the other way (InsetTableEdges): there the
    // line IS the table's own ink and has to stay inside the box pagination knows about, while a picture's
    // outline is a marker drawn around content that must survive intact.
    private static Rect Around(Rect box, double thickness)
        => box.Inflate(thickness / 2);

    // Picture outlines, selection borders and handles queued by a block walk, in its own coordinates. Drawn
    // after it under a looser clip than the content's, because they lie OUTSIDE the picture — and a picture
    // opening a page sits exactly on the page's content clip, which cut its top border off (2026-09-23).
    private readonly List<Action<DrawingContext>> _pictureChrome = new();
    private const double ChromeOutset = 8; // a selection frame (2 outside) and its handles past the object's edge

    private void FlushPictureChrome(DrawingContext context)
    {
        foreach (var draw in _pictureChrome) draw(context);
        _pictureChrome.Clear();
    }

    // The lines at the foot of the page being drawn whose text reaches below the page's content clip, drawn after the
    // walk under a clip that goes on to the edge of the paper (see DrawParagraphLines). Emptied by every walk.
    private readonly List<Action<DrawingContext>> _pageBottomLines = new();

    private void FlushPageBottomLines(DrawingContext context)
    {
        foreach (var draw in _pageBottomLines) draw(context);
        _pageBottomLines.Clear();
    }

    // A paragraph's text on one page: only the lines of the page's slice. TextLayout.Draw draws them all and leaves the
    // rest to the clip, which is not enough at the edges. A line box lower than its font (spacing under about 133 %) keeps
    // the text at its top and lets it reach below: the last line of the page lost its descenders to the clip, and they
    // turned up at the top of the next page when that page drew the same paragraph. A PDF then carried that line on both
    // pages, and a viewer found and copied it twice.
    // The last line is drawn once too, later and under the paper's clip, rather than again for the part that was cut.
    private void DrawParagraphLines(DrawingContext context, Avalonia.Media.TextFormatting.TextLayout layout, Point origin)
    {
        if (_page is not { } page) { layout.Draw(context, origin); return; }
        double y = origin.Y, clipBottom = page.End;
        foreach (var line in layout.TextLines)
        {
            double bottom = y + line.Height;
            if (ItemOnPage(y, bottom))
            {
                var at = new Point(origin.X, y);
                // An oversized line (taller than the page) stays cut: its box itself does not fit.
                if (bottom <= clipBottom + 0.5 && y + TextBottom(line) > clipBottom)
                    _pageBottomLines.Add(ctx => line.Draw(ctx, at));
                else
                    line.Draw(context, at);
            }
            y = bottom;
        }
    }

    // The page being drawn: the part of the document on it, and how far down its cells go (PageList). Null where the document
    // is drawn in one piece, and in a picture or an inline table whose line fits a page, which is on one page whole.
    private (double Top, double Bottom, double End)? _page;

    // Whether a line, a picture or a rule is on the page being drawn: the one its top is on. One taller than a page shows on
    // each page it reaches.
    private bool ItemOnPage(double top, double bottom)
        => _page is not { } page ? !OutsideDrawn(top, bottom)
            : bottom - top > PaperContentHeight + SliceEdge ? !OutsideDrawn(top, bottom)
            : top >= page.Top - SliceEdge && top < page.Bottom - SliceEdge;

    // What begins this little above the start of a page is on that page: lines of two cells may be that close to each other.
    private const double SliceEdge = 0.5;

    // The box of a cell as far as it is on the page being drawn. The edges at the ends of the page are drawn, inside them: the
    // clip took half of a line right on them, and a cell that goes on over the page had none there.
    private Rect OnPage(Rect box)
    {
        if (_page is not { } page) return box;
        double top = Math.Max(box.Y, page.Top + 0.5), bottom = Math.Min(box.Bottom, page.End - 0.5);
        return new Rect(box.X, top, box.Width, Math.Max(0, bottom - top));
    }

    // Holds the drawing of what belongs to a paragraph's lines (marks, fills, pictures) to those that are on the page being
    // drawn, where only some are.
    private DrawingContext.PushedState ClipToLinesOnPage(DrawingContext context, Avalonia.Media.TextFormatting.TextLayout layout, double top)
    {
        if (_page is not { } page || (top >= page.Top - 0.5 && top + layout.Height <= page.Bottom + 0.5)) return default;
        double from = double.NaN, to = top, y = top;
        foreach (var line in layout.TextLines)
        {
            if (ItemOnPage(y, y + line.Height)) { if (double.IsNaN(from)) from = y; to = y + line.Height; }
            y += line.Height;
        }
        const double wide = 100_000; // sideways the page's own clip holds
        return context.PushClip(double.IsNaN(from) ? default : new Rect(-wide, from, 2 * wide, to - from));
    }

    // How far below its top a line's text can reach (baseline + the deepest descent) — 0 for one holding a picture or a
    // table, which grows to the object and must draw with the walk (an inline table queues its cells as it draws).
    private static double TextBottom(Avalonia.Media.TextFormatting.TextLine line)
    {
        double descent = 0;
        foreach (var run in line.TextRuns)
            if (run is Avalonia.Media.TextFormatting.ShapedTextRun text) descent = Math.Max(descent, text.Size.Height - text.Baseline);
            else if (run is Avalonia.Media.TextFormatting.DrawableTextRun) return 0;
        return line.Baseline + descent;
    }

    // Where the cells of a table without borders are, while it is edited. Two cells share one line, drawn once (it is
    // translucent): each cell draws its left and top side, and the other two only where no cell follows — at the
    // table's edge and where the page ends. After every cell, so a neighbour's background does not cover half of it.
    private void DrawTableGuides(DrawingContext context, TableBlock tb, TableLayout tl, Rect table)
    {
        if (tb.HasBorders || !ShowTableGuides || IsReadOnly) return;
        foreach (var (_, _, rect) in tl.AnchorRects)
        {
            if (OutsideDrawn(rect.Y, rect.Bottom)) continue;
            var cell = InsetTableEdges(rect, table);
            var part = OnPage(cell);
            Across(part.Top);
            Down(part.Left);
            if (cell.Right < rect.Right) Down(part.Right);
            if (part.Bottom < rect.Bottom) Across(part.Bottom);

            // From a whole pixel: dots that start half way into one are smeared into an even line.
            void Across(double y) => context.DrawLine(TableGuidePen, new Point(Math.Round(rect.X), y), new Point(rect.Right, y));
            void Down(double x) => context.DrawLine(TableGuidePen, new Point(x, Math.Round(part.Top)), new Point(x, part.Bottom));
        }
    }

    private static Rect InsetTableEdges(Rect cell, Rect table)
    {
        const double half = 0.5, eps = 0.01;
        double left = cell.X + (Math.Abs(cell.X - table.X) < eps ? half : 0);
        double top = cell.Y + (Math.Abs(cell.Y - table.Y) < eps ? half : 0);
        double right = cell.Right - (Math.Abs(cell.Right - table.Right) < eps ? half : 0);
        double bottom = cell.Bottom - (Math.Abs(cell.Bottom - table.Bottom) < eps ? half : 0);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    // In paged mode, visible pages skip blocks on other pages via _blockStarts. When the caret moves
    // to an off-screen page (Ctrl+End, FindNext, Undo, ...), resolve just that single block under an
    // empty clip so _lastCaretPoint and _bringCaretIntoView stay accurate without walking the whole document.
    private void ResolveOffscreenCaret(DrawingContext context, double maxWidth,
        ref Point? caretPoint, ref double caretHeight, ref Rect? blockCaretRect)
    {
        if (Document == null) return;
        Block? caretTop = _caretBlock
            ?? (_caretPosition?.Paragraph is { } cp ? TextRange.TopLevelBlockOf(Document, cp) : null);
        if (caretTop == null || BlockStartFromMap(caretTop, maxWidth, out int cIdx) == null) return;
        int chromeMark = _pictureChrome.Count;
        var savedMarkers = DrawnListMarkers;
        DrawnListMarkers = null;
        try
        {
            using (context.PushClip(new Rect(0, 0, 0, 0)))
            {
                var (offCp, ch, bcr) = DrawDocumentBlocks(context, maxWidth, double.NegativeInfinity, double.PositiveInfinity,
                    chrome: true, onlyBlockIndex: cIdx);
                if (offCp != null) { caretPoint = offCp; caretHeight = ch; }
                if (bcr != null) blockCaretRect = bcr;
            }
        }
        finally
        {
            DrawnListMarkers = savedMarkers;
            if (_pictureChrome.Count > chromeMark)
                _pictureChrome.RemoveRange(chromeMark, _pictureChrome.Count - chromeMark);
        }
    }

    // The part of the document the current walk draws, for the cells of its tables: a table was drawn whole whenever any of
    // it showed, so each caret blink and scroll step redrew every cell of it — 71 ms a frame at 4,000 cells (round 37). A
    // cell, or a block in one, outside it is stepped over by its height; the ones the caret is in are drawn wherever they
    // are, as top-level blocks are.
    private double _drawTop, _drawBottom;
    private bool OutsideDrawn(double top, double bottom)
        => _page is { } page ? bottom <= page.Top + 0.5 || top >= page.Bottom - 0.5 : bottom < _drawTop - 2 || top > _drawBottom + 2;
    private bool HoldsCaret(Block b) => _caretPosition?.Paragraph is { } p && IsWithin(p, b);

    // The selection's paragraphs, kept from one paint to the next: with a large document all selected, collecting them was
    // most of every caret blink (54 ms and 22 MB at 16,000 paragraphs, round 37). Good as long as the layouts are.
    private Dictionary<Paragraph, (int From, int To)>? _selectedParagraphs;
    private (Paragraph Start, int From, Paragraph End, int To) _selectedParagraphsOf;

    private Dictionary<Paragraph, (int From, int To)> SelectedParagraphs(TextPointer start, TextPointer end)
    {
        var of = (start.Paragraph!, start.Offset, end.Paragraph!, end.Offset);
        if (_trustLayoutCache && _selectedParagraphs != null && _selectedParagraphsOf == of) return _selectedParagraphs;
        var parts = new Dictionary<Paragraph, (int From, int To)>();
        foreach (var c in new TextRange(start, end).Covered())
            if (c.To > c.From) parts[c.Paragraph] = (c.From, c.To);
        _selectedParagraphsOf = of;
        return _selectedParagraphs = parts;
    }

    // Page view replays this once per visible page under a clip+translation, with the page's
    // document slice as the cull window; the continuous mode calls it once with the viewport.
    // chrome=false (print/export rendering) draws content only: no selection highlights, caret
    // geometry, IME preedit, image borders/resize handles, or handle-registry writes.
    private (Point? caretPoint, double caretHeight, Rect? blockCaretRect) DrawDocumentBlocks(
        DrawingContext context, double maxWidth, double visTop, double visBottom, bool chrome = true, int onlyBlockIndex = -1, double pageEnd = double.PositiveInfinity)
    {
        // In page view a table, picture or divider that starts at the slice's end belongs to the next page (it moved there
        // whole), and one that ends at the slice's top to the previous one. Drawn here — selected, or only touching the edge —
        // it left its edge as a 1-px line on this page and its selection frame in the room it left (2026-11-08).
        bool oneOfPages = onlyBlockIndex < 0 && (IsPaged || !chrome); // print paginates a continuous document too
        _pageBottomLines.Clear();
        // With no paper around it a page is as long as what is on it, a picture taller than the paper too.
        _page = oneOfPages ? (visTop, visBottom, chrome && !PagedChrome ? pageEnd : Math.Min(pageEnd, visTop + PaperContentHeight)) : null;
        bool OnOtherPage(double top, double bottom) => oneOfPages && (top >= visBottom - 0.5 || bottom <= visTop + 0.5);
        TextPointer? selStart = null, selEnd = null;
        Dictionary<Paragraph, (int From, int To)>? selectedParagraphs = null;
        int selCmp = _selectionStart.Paragraph != null && _selectionEnd.Paragraph != null
            ? _selectionStart.CompareTo(_selectionEnd) : 0;
        if (chrome && _selectionStart.Paragraph != null && _selectionEnd.Paragraph != null && selCmp != 0)
        {
            if (selCmp < 0) { selStart = _selectionStart; selEnd = _selectionEnd; }
            else { selStart = _selectionEnd; selEnd = _selectionStart; }
            // The part of each paragraph that Delete and Copy take (TextRange.Covered): a host whose inline table holds
            // an endpoint is lit only on the selected side of the table. Lit from the start's paragraph to the end's in
            // document order, the cells and host text a selection into an inline table did not cover were lit too.
            selectedParagraphs = SelectedParagraphs(selStart, selEnd);
        }
        else if (chrome) { _selectedParagraphs = null; _selectedParagraphsOf = default; }
        // A single block walked for its caret (ResolveOffscreenCaret) draws nothing that shows.
        (_drawTop, _drawBottom) = onlyBlockIndex >= 0 ? (double.PositiveInfinity, double.NegativeInfinity) : (visTop, visBottom);

        double yOffset = 0;
        double listIndent = 10;
        Point? caretPoint = null;
        // Caret bar = glyph-sized and bottom-aligned in its line. On tall lines (an inline image
        // treated as a character) the caret keeps the adjacent text's height down at the baseline,
        // instead of a fixed-height bar floating at the line top far above the text.
        double caretHeight = 20;
        Rect? blockCaretRect = null; // when a block caret is active, the image/table it sits in front of
        var numbering = new ListNumbering(); // ordered numbering, one count per list level (#104)

        var blocks = Document!.Blocks;
        int nBlocks = blocks.Count;
        int startIdx = 0, endIdx = nBlocks - 1;
        int extraCaretIdx = -1;
        bool useBlockMap = nBlocks > 0
            && BlockMapUsable(maxWidth)
            && string.IsNullOrEmpty(_preeditText)
            && _blockMapBlocks != null;
        if (onlyBlockIndex >= 0 && onlyBlockIndex < nBlocks && BlockMapUsable(maxWidth))
        {
            useBlockMap = true;
            startIdx = onlyBlockIndex;
            endIdx = onlyBlockIndex;
        }
        else if (useBlockMap)
        {
            var starts = _blockStarts!;
            // Smallest index whose bottom (starts[i + 1]) reaches visTop.
            int lo = 0, hi = nBlocks;
            while (lo < hi) { int mid = (lo + hi) >> 1; if (starts[mid + 1] < visTop) lo = mid + 1; else hi = mid; }
            startIdx = lo;
            // Largest index whose top (starts[i]) does not exceed visBottom.
            int lo2 = startIdx, hi2 = nBlocks;
            while (lo2 < hi2) { int mid = (lo2 + hi2) >> 1; if (starts[mid] <= visBottom) lo2 = mid + 1; else hi2 = mid; }
            endIdx = lo2 - 1;

            // Sanity check that the cached block array still matches Document.Blocks at the slice ends.
            if (startIdx <= endIdx
                && (!ReferenceEquals(_blockMapBlocks![startIdx], blocks[startIdx])
                    || !ReferenceEquals(_blockMapBlocks[endIdx], blocks[endIdx])))
            {
                useBlockMap = false;
                startIdx = 0;
                endIdx = nBlocks - 1;
            }
            else if (chrome && !IsPaged)
            {
                // Preserve _lastCaretPoint / BringIntoView when the caret sits in an off-screen block.
                Block? caretTop = _caretBlock
                    ?? (_caretPosition?.Paragraph is { } cp ? TextRange.TopLevelBlockOf(Document!, cp) : null);
                if (caretTop != null && BlockStartFromMap(caretTop, maxWidth, out int cIdx) != null
                    && (cIdx < startIdx || cIdx > endIdx))
                    extraCaretIdx = cIdx;
            }
        }

        if (useBlockMap && onlyBlockIndex < 0 && startIdx > 0)
        {
            // Replay ordered-list numbering from the start of the enclosing contiguous list run so
            // list markers at startIdx get their exact number (counting hard line breaks per item,
            // matching the culled paragraph loop below) without laying out skipped blocks.
            int listEnd = Math.Min(startIdx, nBlocks);
            int listStart = listEnd;
            while (listStart > 0 && blocks[listStart - 1] is Paragraph { IsListItem: true }) listStart--;
            for (int k = listStart; k < listEnd; k++)
            {
                var lp = (Paragraph)blocks[k];
                for (int h = HardLineBreaks(lp) + 1; h > 0; h--) numbering.Next(lp);
            }
        }

        int passCount = extraCaretIdx >= 0 ? 2 : 1;
        for (int pass = 0; pass < passCount; pass++)
        {
            int from = pass == 0 ? startIdx : extraCaretIdx;
            int to = pass == 0 ? endIdx : extraCaretIdx;
            if (from > to || from < 0 || to >= nBlocks) continue;
            if (useBlockMap) yOffset = _blockStarts![from];
            var savedPassMarkers = pass > 0 ? DrawnListMarkers : null;
            if (pass > 0) DrawnListMarkers = null;
            try
            {
            for (int bi = from; bi <= to; bi++)
            {
                var block = blocks[bi];
            yOffset += TopGapOf(block);
            // G1 P5: source each block's height + layout objects from the single BlockExtent pass — the
            // same one measure/hit-tests/pagination consume — so the render walk can never drift from
            // them on a block's height. Drawing, culling, caret/selection and the per-cell IME-preedit
            // layout below all stay in render; only the geometry source is unified.
            double beHeight = BlockExtent(block, maxWidth, yOffset, out var beTableLayout);
            if (block is TableBlock tb)
            {
                numbering.Reset();
                double startX = 10 + tb.Indent;
                double tableTop = yOffset;
                var tl = beTableLayout!.Value; // == LayoutTable(tb, 10 + tb.Indent, tableTop) from BlockExtent
                if (ReferenceEquals(tb, _caretBlock))
                    blockCaretRect = new Rect(startX, tableTop, tl.TableWidth, tl.TotalHeight);

                // Cull check: skip cell draws + resize-handle registration when fully off-screen
                // (off-screen handles can't be grabbed). Geometry (tl) is still computed above so
                // yOffset advances identically. A table being edited (caret in a cell) always draws.
                bool tbVisible = !OnOtherPage(tableTop, tableTop + tl.TotalHeight)
                    && ((tableTop + tl.TotalHeight >= visTop && tableTop <= visBottom)
                    || IsWithin(_caretPosition?.Paragraph, tb)
                    || ReferenceEquals(tb, _caretBlock) || ReferenceEquals(tb, _selectedBlock));
                if (!tbVisible)
                {
                    yOffset = tableTop + tl.TotalHeight + tb.MarginBottom;
                    continue;
                }

                // When the drag spans multiple cells of this table, highlight the rectangular block fully
                // (Excel/Word style) instead of the linear text run; otherwise fall back to text highlight.
                var cellBlock = chrome ? SelectedCellRange(tb) : null;

                var tableBox = new Rect(startX, tableTop, tl.TableWidth, tl.TotalHeight);

                var caretCell = _caretPosition?.Paragraph is { } caretPara ? CellOf(tb, caretPara) : null;
                foreach (var (r, c, rect) in tl.AnchorRects)
                {
                    bool outside = OutsideDrawn(rect.Y, rect.Bottom);
                    if (outside && !(caretCell is { } at && at.r == r && at.c == c)) continue;
                    // The cell of the caret, on another page: only its caret is looked for here.
                    using var unseen = outside && _page != null ? context.PushClip(default(Rect)) : default;
                    var cell = tb.Cells[r][c];
                    double innerW = Math.Max(10, rect.Width - 10);

                    if (cell.Background != null)
                        context.FillRectangle(cell.Background, rect);
                    if (tb.HasBorders) context.DrawRectangle(null, GrayBorderPen, OnPage(InsetTableEdges(rect, tableBox)));

                    // A cell is in "cell-selection mode" when it's part of a multi-cell drag block, or its
                    // whole content is selected (Tab focus / triple-click). Such cells show a fill and NO
                    // caret. A bare caret (collapsed selection) means "editing text" and shows no fill —
                    // so the caret's presence vs. the fill cleanly distinguishes the two modes.
                    bool inBlock = cellBlock is { } cb && r >= cb.r0 && r <= cb.r1 && c >= cb.c0 && c <= cb.c1;
                    if (inBlock)
                        context.FillRectangle(SelectionBrush, rect);
                    bool cellSelected = inBlock;

                    // Draw the cell's block list top-to-bottom via the recursive primitive (handles
                    // paragraphs, block images, dividers and nested tables — P4-2b). Chrome (highlight,
                    // caret, preedit, inline images) is keyed to the paragraph that holds the caret.
                    DrawCellBlockList(context, cell.Blocks, rect.X + 5, rect.Y + 5 + CellContentOffsetY(cell, rect), innerW, chrome,
                        cellSelected, cellBlock != null, selectedParagraphs, selStart, selEnd,
                        ref caretPoint, ref caretHeight);
                }

                if (chrome) DrawTableGuides(context, tb, tl, tableBox);
                if (chrome) RecordResizeBands(tb, tl);

                yOffset = tableTop + tl.TotalHeight;
                // Selected-table affordance: the accent frame + translucent fill shows when the table
                // is the active block — set by clicking its outer left/top border (_caretBlock) or by
                // the explicit block selection (_selectedBlock). This is what makes "the table is
                // selected" visible (the border MoveCursor signals it's grabbable beforehand).
                if (chrome && (ReferenceEquals(tb, _selectedBlock) || ReferenceEquals(tb, _caretBlock)))
                {
                    var tableRect = new Rect(startX, tableTop, tl.TableWidth, tl.TotalHeight);
                    context.FillRectangle(AccentFill50, tableRect);
                    context.DrawRectangle(null, AccentPen2, tableRect);
                }
                // MarginBottom (default 10) — must match MeasureContentHeight/hit-tests/pagination;
                // this was a hardcoded 10 left over from before the block-margin milestone.
                yOffset += tb.MarginBottom;
            }
            else if (block is Paragraph paragraph)
            {
                // Not the paragraph's text yet: that is a string per paragraph of the WHOLE document on every frame,
                // culled ones included — about 6 MB a frame for 4,000 paragraphs (measured 2026-11-02, the probe
                // for P7). The emptiness test and the culled numbering below read the runs instead.
                bool isEmpty = GetParagraphLength(paragraph) == 0;

                bool hasPreedit = chrome && _caretPosition != null && _caretPosition.Paragraph == paragraph && !string.IsNullOrEmpty(_preeditText);

                double px = ParaLeft(paragraph);

                // Ordered numbering runs on across list items, per level; a paragraph that is no list item resets it.
                if (paragraph.ListType == ListKind.None) numbering.Reset();

                if (isEmpty && !hasPreedit)
                {
                    // An empty line inside a quote (or a shaded run of paragraphs) keeps the bar and the fill —
                    // returning before them broke the quote bar at every blank line.
                    DrawParagraphDecor(context, paragraph, px, yOffset, ParagraphWrapWidth(paragraph, maxWidth), beHeight, MinBarX);
                    if (paragraph.ListType != ListKind.None)
                        DrawListMarker(context, paragraph, numbering.Next(paragraph), px,
                            EmptyItemBaseline(paragraph, ParagraphWrapWidth(paragraph, maxWidth), yOffset));
                    // The caret stands as it will beside the first character (the text branch's rule below).
                    double emptyCaretH = Math.Min(CaretTextHeight(paragraph, 0), beHeight);
                    double emptyCaretY = yOffset + CaretYInLine(paragraph, beHeight, emptyCaretH);
                    if (chrome && _caretPosition != null && _caretPosition.Paragraph == paragraph)
                    {
                        caretPoint = new Point(px, emptyCaretY);
                        caretHeight = emptyCaretH;
                        (_lastCaretPoint, _lastCaretLineTop) = (caretPoint.Value, yOffset);
                    }
                    if (chrome && DropPreviewActive && _dropPreview is { } dp && ReferenceEquals(dp.Paragraph, paragraph))
                        DrawDropCaret(context, px, emptyCaretY, emptyCaretH);
                    yOffset += paragraph.MarginBottom + beHeight; // empty-paragraph height, from BlockExtent
                    continue;
                }

                double pWidth = ParagraphWrapWidth(paragraph, maxWidth);

                // Cull check, on the measured height: an off-screen paragraph issues no draw commands and
                // builds no layout — it advances by its height (BlockExtent). It used to build (and cache) one
                // anyway, so every render kept the whole document's layouts alive. The caret paragraph always
                // draws, and it is the only one an IME composition can make taller than its height.
                bool pVisible = (yOffset + beHeight >= visTop && yOffset <= visBottom)
                    || (_caretPosition != null && (_caretPosition.Paragraph == paragraph || IsWithin(_caretPosition.Paragraph, paragraph)));
                if (!pVisible)
                {
                    // The numbering still advances, one item per hard line, so visible numbering holds — bullets too:
                    // a bullet clears its level's count.
                    if (paragraph.ListType != ListKind.None)
                        for (int n = HardLineBreaks(paragraph) + 1; n > 0; n--) numbering.Next(paragraph);
                    yOffset += beHeight + paragraph.MarginBottom;
                    continue;
                }

                // The IME path rebuilds with the inline composition text, which is transient and never cached.
                var layout = hasPreedit
                    ? BuildTextLayout(paragraph, pWidth, _caretPosition!.Offset, _preeditText)
                    : BuildTextLayout(paragraph, pWidth);

                // One marker per hard line (\n): each line of a list paragraph is an item. Ordered lists
                // number each line; this is what makes "press Enter -> next bullet/number" work given the
                // editor's "Enter inserts \n in a Run" model (lines aren't separate paragraphs).
                // (Culled paragraphs advanced the counter above.)
                if (paragraph.ListType != ListKind.None)
                {
                    // Only here, as the WinUI port has it: the marker walk is the text's only reader.
                    string fullText = BuildPlain(paragraph);
                    int segStart = 0;
                    for (int i = 0; i <= fullText.Length; i++)
                    {
                        if (i == fullText.Length || fullText[i] == '\n')
                        {
                            int marker = numbering.Next(paragraph);
                            DrawListMarker(context, paragraph, marker, px, LineBaseline(layout, Math.Min(segStart, fullText.Length), yOffset));
                            segStart = i + 1;
                        }
                    }
                }

                DrawParagraphDecor(context, paragraph, px, yOffset, pWidth, layout.Height, MinBarX);

                if (selectedParagraphs != null && selectedParagraphs.TryGetValue(paragraph, out var hl))
                    DrawSelectionHighlight(context, layout, hl.From, hl.To, px, yOffset);

                if (chrome) DrawFindHighlights(context, paragraph, layout, px, yOffset);

                if (chrome && _caretPosition != null && _caretPosition.Paragraph == paragraph)
                {
                    int caretDisp = _caretPosition.Offset + (hasPreedit ? _preeditText!.Length : 0);
                    var cr = CaretRectIn(layout, paragraph, caretDisp, _caretPosition.Offset, _caretPosition.AtLineEnd);
                    cr = FixCaretAfterTrailingImage(layout, paragraph, _caretPosition.Offset, caretDisp, cr);
                    double th = CaretTextHeight(paragraph, _caretPosition.Offset);
                    if (cr.Height > 0 && th > cr.Height) th = cr.Height;
                    caretPoint = new Point(px + cr.X, yOffset + cr.Y + CaretYInLine(paragraph, cr.Height, th));
                    caretHeight = th;
                    (_lastCaretPoint, _lastCaretLineTop) = (caretPoint.Value, CaretsLineAt(caretPoint.Value.Y, th, yOffset + cr.Y, cr.Height));
                }
                DrawParagraphLines(context, layout, new Point(px, yOffset));
                FlushInlineTableDraws(context, layout, yOffset, chrome, selectedParagraphs, selStart, selEnd, ref caretPoint, ref caretHeight);
                if (chrome) RegisterInlineImages(context, paragraph, layout, px, yOffset);
                if (chrome) DrawDropPreview(context, paragraph, layout, px, yOffset);
                yOffset += layout.Height + paragraph.MarginBottom;
            }
            else if (block is ImageBlock img)
            {
                numbering.Reset();
                double cullHeight = beHeight; // == img.Height (or 200 fallback), from BlockExtent
                // Cull check before resolving the picture: that decodes it (N6-2), so skipping it means
                // off-screen images are never decoded at all. yOffset advances by the
                // declared size, matching MeasureContentHeight's unconditional advance.
                if (OnOtherPage(yOffset, yOffset + cullHeight)
                    || ((yOffset + cullHeight < visTop || yOffset > visBottom)
                    && !ReferenceEquals(img, _caretBlock) && !ReferenceEquals(img, _selectedBlock)))
                {
                    yOffset += cullHeight + img.MarginBottom;
                    continue;
                }
                double width = img.DrawnSize.Width;
                double height = beHeight; // == img.DrawnSize.Height, shared with measure/hit-tests
                // The caret's and the selected one at once, wherever they are: the caret beside a picture is known from drawing it.
                bool ahead = OutOfView(yOffset, height) && !ReferenceEquals(img, _caretBlock) && !ReferenceEquals(img, _selectedBlock);
                if (PictureToDraw(img, width, height, ahead) is { } picture)
                {
                    double imgX = listIndent + img.Indent;
                    var imgRect = new Rect(imgX, yOffset, width, height);
                    DrawPicture(context, picture, imgRect);
                    if (ReferenceEquals(img, _caretBlock)) blockCaretRect = imgRect;

                    if (chrome)
                    {
                        bool imgSelected = ReferenceEquals(img, _selectedBlock);
                        // Selection: translucent overlay (inside the picture, so the page clip suits it).
                        if (imgSelected) context.FillRectangle(AccentFill60, imgRect);
                        // The outline, selection border and handles lie AROUND the picture, and a picture
                        // that opens a page sits right on the page's clip — which cut off its top border
                        // (reported from the demo, 2026-09-23). They are drawn after the page's content, under
                        // the paper's clip instead (DeferPictureChrome). Only from the replay whose slice holds
                        // the picture: a selected one is drawn by every page's replay, clipped away elsewhere.
                        if (imgRect.Bottom > visTop && imgRect.Top < visBottom)
                        {
                            var handles = imgSelected ? PictureHandles(imgRect, 12).Select(h => h.knob).ToArray() : null;
                            _pictureChrome.Add(ctx =>
                            {
                                if (handles != null) ctx.DrawRectangle(null, AccentPen2, Around(imgRect, 2));
                                // A faint outline marks the picture as an object at all times; the resize
                                // handle appears only once it is SELECTED, the way Word and HWP do it. An
                                // always-on handle put a solid accent square on every picture — in a read-only
                                // viewer that cannot resize anything, and in any screenshot of the document.
                                ctx.DrawRectangle(null, AccentBorderPen, Around(imgRect, 1));
                                if (handles != null)
                                    foreach (var knob in handles) ctx.FillRectangle(AccentHandleFill, knob);
                            });
                        }
                        if (imgSelected)
                        {
                            // Registered with the drawn handles so there is never a grabbable area with
                            // nothing under the pointer to explain it. Slightly larger for easy grabbing.
                            foreach (var (_, grab, grip) in PictureHandles(imgRect, 12))
                                _imageHandles.Add((grab, img, width, height, grip));
                        }
                    }
                }
                // Outside the draw: a picture that does not decode still takes its height, as measure and the
                // hit-tests give it — skipping the advance drew everything after it that much too high.
                yOffset += height + img.MarginBottom;
            }
            else if (block is DividerBlock dv)
            {
                numbering.Reset();
                if (yOffset + beHeight >= visTop && yOffset <= visBottom && !OnOtherPage(yOffset, yOffset + beHeight))
                {
                    double y = yOffset + beHeight / 2; // beHeight == DividerHeight, from BlockExtent
                    context.DrawLine(GrayBorderPen, new Point(listIndent, y), new Point(Math.Max(listIndent + 1, maxWidth - (IsPaged || _onPaper ? 20 : 10)), y));
                }
                yOffset += beHeight + dv.MarginBottom;
            }
            }
            }
            finally { if (pass > 0) DrawnListMarkers = savedPassMarkers; }
        }

        return (caretPoint, caretHeight, blockCaretRect);
    }

    // Recursive primitive: draws a block list top-to-bottom inside the box at (ox,oy) of width innerW
    // (a table cell's content box). Handles paragraphs, block images, dividers and nested tables (the
    // last via DrawNestedTable, which calls back here per nested cell — arbitrary nesting depth). Caret/
    // selection/preedit chrome is keyed to the paragraph that holds the caret; caretPoint/caretHeight are
    // threaded by ref so a caret in a (possibly deeply nested) cell is reported to the render pass.
    // cellSelected = the containing cell is filled as a block (Tab/drag select) -> no caret/highlight;
    // cellRangeActive = a multi-cell drag is in progress on the containing table -> suppress text highlight.
    // The caret rectangle for an offset, honouring line affinity. At a soft-wrap boundary the offset
    // belongs to two visual positions; HitTestTextPosition always answers with the LEADING one, which
    // draws the caret at the start of the next line. With affinity set, the position is taken from the
    // TRAILING edge of the previous glyph instead — the same thing DirectWrite's trailing-side caret
    // gives the WinUI peer. Off a boundary the two edges coincide, so this is harmless there.
    //
    // ⚠ EXCEPT after a hard break. A soft wrap is one position with two appearances; a newline is two
    // genuinely different positions, and the trailing edge of the newline glyph itself sits at the end
    // PREVIOUS line. Measured without this guard: a caret placed just after a Shift+Enter break drew at
    // y=0, x=50 — back on the old line — instead of y=14.5, x=10. (The peer carries the same guard; its
    // note records the same symptom, "after Shift+Enter the caret appeared back on the old line".)
    // The check uses the LOGICAL offset, not the display one: while an IME composition is open the two
    // differ, and it is the model's text that says where the break is.
    private Rect CaretRectIn(Avalonia.Media.TextFormatting.TextLayout layout, Paragraph p,
                             int displayIndex, int logicalOffset, bool atLineEnd)
    {
        if (!atLineEnd || displayIndex <= 0) return layout.HitTestTextPosition(displayIndex);
        if (logicalOffset > 0)
        {
            string plain = BuildPlain(p);
            if (logicalOffset - 1 < plain.Length && plain[logicalOffset - 1] == '\n')
                return layout.HitTestTextPosition(displayIndex);
        }
        var prev = layout.HitTestTextPosition(displayIndex - 1);
        return new Rect(prev.X + prev.Width, prev.Y, 0, prev.Height);
    }

    // A paragraph's background fill and quote bar, shared by the top-level and cell walks. The bar sits 10px left
    // of the text, never left of `minBarX`.
    private static void DrawParagraphDecor(DrawingContext context, Paragraph p, double px, double y, double width, double height, double minBarX)
    {
        if (p.Background != null)
            context.FillRectangle(p.Background, new Rect(px, y, width, height));
        if (p.IsQuote)
            context.FillRectangle(Brushes.Silver, new Rect(Math.Max(minBarX, px - 10), y, 3, height));
    }

    private void DrawCellBlockList(
        DrawingContext context, System.Collections.Generic.IList<Block> blocks,
        double ox, double oy, double innerW, bool chrome,
        bool cellSelected, bool cellRangeActive,
        Dictionary<Paragraph, (int From, int To)>? selectedParagraphs, TextPointer? selStart, TextPointer? selEnd,
        ref Point? caretPoint, ref double caretHeight)
    {
        double by = 0;
        var numbering = new ListNumbering(); // ordered numbering restarts per cell (this block list)
        foreach (var cb2 in blocks)
        {
            double blkY = oy + by;
            if (cb2 is Paragraph para)
            {
                // Same list/indent gutter the cell hit-test/caret/measure walks apply (rule #1).
                double pl = CellParaLeft(para);
                double px = ox + pl;
                double pw = Math.Max(10, innerW - pl);
                double paraH = ParagraphHeight(para, pw);
                if (OutsideDrawn(blkY, blkY + paraH) && !HoldsCaret(para))
                {
                    if (para.ListType == ListKind.None) numbering.Reset();
                    else for (int n = HardLineBreaks(para) + 1; n > 0; n--) numbering.Next(para); // as the top-level walk
                    by += paraH;
                    continue;
                }
                bool blkPreedit = chrome && _caretPosition != null && _caretPosition.Paragraph == para && !string.IsNullOrEmpty(_preeditText);
                var layout = blkPreedit
                    ? BuildTextLayout(para, pw, _caretPosition!.Offset, _preeditText)
                    : BuildTextLayout(para, pw);

                var linesOnPage = ClipToLinesOnPage(context, layout, blkY);
                if (para.ListType == ListKind.None) numbering.Reset();
                // One marker per hard line, exactly as the top-level walk numbers list items.
                if (para.ListType != ListKind.None && !blkPreedit && GetParagraphLength(para) == 0)
                    DrawListMarker(context, para, numbering.Next(para), px, EmptyItemBaseline(para, pw, blkY));
                else if (para.ListType != ListKind.None)
                {
                    string plain = BuildPlain(para);
                    int segStart = 0;
                    for (int i = 0; i <= plain.Length; i++)
                        if (i == plain.Length || plain[i] == '\n')
                        {
                            int marker = numbering.Next(para);
                            DrawListMarker(context, para, marker, px, LineBaseline(layout, Math.Min(segStart, plain.Length), blkY));
                            segStart = i + 1;
                        }
                }

                // A cell paragraph's fill and quote bar: the cell walk drew neither, so 인용 in a cell changed
                // nothing on screen. The bar stays inside the cell's padding (`ox - 4`), clear of its border.
                DrawParagraphDecor(context, para, px, blkY, pw, layout.Height, ox - 4);

                if (!cellSelected && !cellRangeActive && selectedParagraphs != null && selectedParagraphs.TryGetValue(para, out var hl))
                    DrawSelectionHighlight(context, layout, hl.From, hl.To, px, blkY);

                if (chrome) DrawFindHighlights(context, para, layout, px, blkY);

                if (chrome && _caretPosition != null && _caretPosition.Paragraph == para && (!cellSelected || blkPreedit))
                {
                    int caretDisp = _caretPosition.Offset + (blkPreedit ? _preeditText!.Length : 0);
                    var cr = CaretRectIn(layout, para, caretDisp, _caretPosition.Offset, _caretPosition.AtLineEnd);
                    cr = FixCaretAfterTrailingImage(layout, para, _caretPosition.Offset, caretDisp, cr);
                    double th = CaretTextHeight(para, _caretPosition.Offset);
                    if (cr.Height > 0 && th > cr.Height) th = cr.Height;
                    caretPoint = new Point(px + cr.X, blkY + cr.Y + CaretYInLine(para, cr.Height, th));
                    caretHeight = th;
                    (_lastCaretPoint, _lastCaretLineTop) = (caretPoint.Value, CaretsLineAt(caretPoint.Value.Y, th, blkY + cr.Y, cr.Height));
                }
                linesOnPage.Dispose(); // the text goes by its lines: their letters may reach out of the boxes
                DrawParagraphLines(context, layout, new Point(px, blkY));
                using (ClipToLinesOnPage(context, layout, blkY))
                {
                    FlushInlineTableDraws(context, layout, blkY, chrome, selectedParagraphs, selStart, selEnd, ref caretPoint, ref caretHeight);
                    if (chrome) RegisterInlineImages(context, para, layout, px, blkY);
                    if (chrome) DrawDropPreview(context, para, layout, px, blkY);
                }
                by += layout.Height;
            }
            else if (cb2 is ImageBlock cimg)
            {
                numbering.Reset();
                // A block image inside a cell, scaled to fit the cell width. With chrome on, it gets the
                // same selection overlay + resize handle as a top-level block image, registered in
                // document coordinates so the shared resize/hit-test paths work unchanged.
                var (iw, ih) = CellImageSize(cimg, innerW);
                if (ItemOnPage(blkY, blkY + ih) && PictureToDraw(cimg, iw, ih, OutOfView(blkY, ih)) is { } bmp)
                {
                    var ir = new Rect(ox, blkY, iw, ih);
                    DrawPicture(context, bmp, ir);
                    if (chrome)
                    {
                        if (ReferenceEquals(cimg, _selectedBlock))
                        {
                            context.FillRectangle(AccentFill60, ir);
                            context.DrawRectangle(null, AccentPen2, Around(ir, 2));
                        }
                        context.DrawRectangle(null, AccentBorderPen, Around(ir, 1));
                        if (ReferenceEquals(cimg, _selectedBlock))   // handle on selection only
                        {
                            foreach (var (knob, grab, grip) in PictureHandles(ir, 12))
                            {
                                context.FillRectangle(AccentHandleFill, knob);
                                _imageHandles.Add((grab, cimg, iw, ih, grip));
                            }
                        }
                        // NOT gated: this is what click-selection and the context menu look the picture
                        // up in. Gating it on selection would make a cell picture unselectable — nothing
                        // could ever select it, so nothing could ever register it.
                        _cellImageRects.Add((ir, cimg));
                    }
                }
                by += ih;
            }
            else if (cb2 is DividerBlock)
            {
                numbering.Reset();
                double y = blkY + DividerHeight / 2;
                if (ItemOnPage(blkY, blkY + DividerHeight)) context.DrawLine(GrayBorderPen, new Point(ox, y), new Point(ox + innerW, y));
                by += DividerHeight;
            }
            else if (cb2 is TableBlock nt)
            {
                numbering.Reset();
                // P4-2b: a nested table. Draws the grid + recurses into each nested cell, registering
                // row/column resize handles like a top-level table (no selected-table affordance yet).
                double tableH = LayoutTable(nt, ox, blkY).TotalHeight;
                if (!OutsideDrawn(blkY, blkY + tableH) || HoldsCaret(nt))
                    DrawNestedTable(context, nt, ox, blkY, chrome, selectedParagraphs, selStart, selEnd, ref caretPoint, ref caretHeight);
                by += tableH;
            }
        }
    }

    // Inline tables recorded during a paragraph's layout.Draw (their document-space origins are only
    // known then). Flushed immediately after, so the list never spans paragraphs. See the BuildTextLayout
    // inline-table segment and FlushInlineTableDraws.
    private readonly List<(TableBlock table, Point origin)> _inlineTableDraws = new();

    // Draws the inline tables recorded by the just-drawn paragraph layout, then clears the list. Each is
    // drawn via DrawNestedTable so cell contents, selection highlight and a caret inside a cell all
    // render, with the caret threaded back by ref. No-op (and allocation-free) when the list is empty.
    private void FlushInlineTableDraws(
        DrawingContext context, Avalonia.Media.TextFormatting.TextLayout layout, double top, bool chrome,
        Dictionary<Paragraph, (int From, int To)>? selectedParagraphs, TextPointer? selStart, TextPointer? selEnd,
        ref Point? caretPoint, ref double caretHeight)
    {
        if (_inlineTableDraws.Count == 0) return;
        // Snapshot and clear BEFORE drawing: DrawNestedTable -> DrawCellBlockList draws each cell
        // paragraph, which calls back here. Clearing first means a nested cell's own (possibly empty)
        // inline-table list is what the re-entrant call sees, not these same entries again (infinite loop).
        var pending = _inlineTableDraws.ToArray();
        _inlineTableDraws.Clear();
        var drawn = (_page, _drawTop, _drawBottom);
        bool hadCaret = caretPoint != null;
        // The line at y of the layout, and its top in the document.
        (double Top, double Height) LineAt(double y)
        {
            double lineTop = top;
            foreach (var line in layout.TextLines)
            {
                if (lineTop + line.Height > y) return (lineTop, line.Height);
                lineTop += line.Height;
            }
            return (lineTop, 0);
        }
        foreach (var (table, origin) in pending)
        {
            // It is on the page of its line, all of it, though the page may end above its foot (PageList). In one taller than a
            // page it goes on over the pages (TallTable).
            if (_page != null && LineAt(origin.Y).Height <= PaperContentHeight + SliceEdge)
                (_page, _drawTop, _drawBottom) = (null, double.NegativeInfinity, double.PositiveInfinity);
            DrawNestedTable(context, table, origin.X, origin.Y, chrome,
                selectedParagraphs, selStart, selEnd, ref caretPoint, ref caretHeight);
            (_page, _drawTop, _drawBottom) = drawn;
        }
        // So is the caret in one of them, whichever row it is in.
        if (!hadCaret && caretPoint is { } caret && LineAt(caret.Y) is { Height: > 0 } at && at.Height <= PaperContentHeight + SliceEdge) _lastCaretLineTop = at.Top;
    }

    // Draws a nested table's grid at (startX, top) and recurses into each anchor cell via DrawCellBlockList.
    private void DrawNestedTable(
        DrawingContext context, TableBlock tb, double startX, double top, bool chrome,
        Dictionary<Paragraph, (int From, int To)>? selectedParagraphs, TextPointer? selStart, TextPointer? selEnd,
        ref Point? caretPoint, ref double caretHeight)
    {
        var tl = LayoutTable(tb, startX, top);
        // Where this table's grid is — for its border (NestedTableBorderAtPoint). Recorded BEFORE the cells
        // are drawn, so a table nested in one of them lands later in the list and is found first.
        if (chrome) _nestedTableRects.Add((new Rect(startX, top, tl.TableWidth, tl.TotalHeight), tb));
        // A cell block spanning several of THIS table's cells is filled exactly as at the top level —
        // without this a nested (or inline) table never showed the cell-block chrome, so selecting one
        // (by drag, or by staged Ctrl+A) looked like nothing had happened in near-empty cells.
        var cellBlock = chrome ? SelectedCellRange(tb) : null;
        var caretCell = _caretPosition?.Paragraph is { } caretPara ? CellOf(tb, caretPara) : null;
        foreach (var (r, c, rect) in tl.AnchorRects)
        {
            bool outside = OutsideDrawn(rect.Y, rect.Bottom);
            if (outside && !(caretCell is { } at && at.r == r && at.c == c)) continue;
            using var unseen = outside && _page != null ? context.PushClip(default(Rect)) : default; // see the top-level walk
            var cell = tb.Cells[r][c];
            if (cell.Background != null) context.FillRectangle(cell.Background, rect);
            if (tb.HasBorders) context.DrawRectangle(null, GrayBorderPen, rect);
            bool inBlock = cellBlock is { } cb && r >= cb.r0 && r <= cb.r1 && c >= cb.c0 && c <= cb.c1;
            if (inBlock) context.FillRectangle(SelectionBrush, rect);
            DrawCellBlockList(context, cell.Blocks, rect.X + 5, rect.Y + 5 + CellContentOffsetY(cell, rect), Math.Max(10, rect.Width - 10), chrome,
                cellSelected: inBlock, cellRangeActive: cellBlock != null, selectedParagraphs, selStart, selEnd,
                ref caretPoint, ref caretHeight);
        }
        if (chrome) DrawTableGuides(context, tb, tl, new Rect(startX, top, tl.TableWidth, tl.TotalHeight));
        // A nested or inline table selected as an object: the frame a selected top-level table has.
        if (chrome && (ReferenceEquals(tb, _selectedBlock) || ReferenceEquals(_selectedInlineTable?.it.Table, tb)))
        {
            var frame = new Rect(startX, top, tl.TableWidth, tl.TotalHeight);
            context.FillRectangle(AccentFill50, frame);
            context.DrawRectangle(null, AccentPen2, frame);
        }
        // The handlers key off the TableBlock, so nested tables resize as top-level ones do. The outer-right edge adjusts
        // the nested table's total width; the resize handler clamps it to the enclosing cell's content width so it can't
        // overflow. Row handles grow the cell (parent reflows).
        if (chrome) RecordResizeBands(tb, tl);
    }

    // The bands (document coordinates) that take a column's right edge or a row's bottom edge. Internal column edges
    // redistribute width with the next column; the outer-right edge grows the last column. An edge inside a merged cell is
    // not there to drag: the bands ran on through its text, where a click then took an edge nobody saw.
    private void RecordResizeBands(TableBlock tb, in TableLayout tl)
    {
        // Bits: 1 no column edge right of the cell, 2 no row edge under it. Null without merges.
        byte[,]? inside = null;
        if (tl.AnchorRects.Count < tb.Rows * tb.Columns)
        {
            inside = new byte[tb.Rows, tb.Columns];
            foreach (var (r, c, _) in tl.AnchorRects)
            {
                var (cs, rs) = tb.SpanOf(r, c);
                int lastR = Math.Min(r + rs, tb.Rows) - 1, lastC = Math.Min(c + cs, tb.Columns) - 1;
                if (lastR == r && lastC == c) continue;
                for (int i = r; i <= lastR; i++)
                    for (int k = c; k <= lastC; k++)
                        inside[i, k] = (byte)((k < lastC ? 1 : 0) | (i < lastR ? 2 : 0));
            }
        }
        // One band for each run of cells that have the edge.
        for (int r = 0; r < tb.Rows; r++)
        {
            double height = tl.RowY[r + 1] - tl.RowY[r];
            for (int c = 0; c < tb.Columns; c++)
            {
                int from = c;
                while (c < tb.Columns && (inside == null || (inside[r, c] & 2) == 0)) c++;
                if (c > from) _rowBoundaries.Add((new Rect(tl.ColX[from], tl.RowY[r + 1] - 3, tl.ColX[c] - tl.ColX[from], 6), tb, r, height));
            }
        }
        for (int c = 0; c < tb.Columns; c++)
            for (int r = 0; r < tb.Rows; r++)
            {
                int from = r;
                while (r < tb.Rows && (inside == null || (inside[r, c] & 1) == 0)) r++;
                if (r > from) _columnBoundaries.Add((new Rect(tl.ColX[c + 1] - 3, tl.RowY[from], 6, tl.RowY[r] - tl.RowY[from]), tb, c));
            }
    }

    // Caret bar + deferred BringIntoView. Caret geometry arrives in document space; in page view it
    // is mapped to view space here (the walk and _lastCaretPoint stay document-space throughout).
    private void PlaceCaretAndBringIntoView(DrawingContext context, Point? caretPoint, double caretHeight, Rect? blockCaretRect)
    {
        _caretBar = null;
        if (blockCaretRect.HasValue)
        {
            // Blinking bar: "before" = top of the left edge, "after" = bottom of the RIGHT edge —
            // mirroring a text caret before/after a character. (Drawing both on the left read as
            // "in front of the table" even when the caret was logically after it.)
            // The end a table that goes over several pages has is on the last of them.
            var r = blockCaretRect.Value;
            int page = IsPaged ? PageOfDocY(_caretBlockAfter ? r.Bottom - BreakEps : r.Y) : 0;
            double end = Math.Min(20, IsPaged && _caretBlockAfter ? Math.Min(r.Height, r.Bottom - EnsurePageBreaks()[page]) : r.Height);
            var at = _caretBlockAfter ? new Point(r.Right + 3, r.Bottom - end) : new Point(r.X - 3, r.Y);
            if (IsPaged) at = MapDocToView(at, page);
            _caretBar = (at.X, at.Y, at.Y + end, 2, AutoForeground);
        }
        else if (caretPoint.HasValue)
        {
            _lastCaretPoint = caretPoint.Value;
            _lastCaretHeight = caretHeight;
            var cv = MapCaretToView(caretPoint.Value);
            _caretBar = (cv.X, cv.Y, cv.Y + caretHeight, 1.5, DrawnCaretBrush);
        }
        if (!ShowCaretVisual() && CaretShown && _caretBar is { } bar)
            context.DrawLine(new Pen(bar.Brush, bar.Width), new Point(bar.X, bar.Top), new Point(bar.X, bar.Bottom));

        // After the caret position is known, scroll it into view if it moved off-screen. Posted (not
        // called inline) so it runs after this layout/render pass rather than re-entering it.
        // Only with a caret placed THIS frame. A selection that fills cells — a table held whole, which a click on a nested
        // table's border makes — draws no caret, and the scroll then went to wherever the caret had last been drawn:
        // clicking a table in a cell sent the view elsewhere (2026-11-08). What was clicked is on screen.
        if (_bringCaretIntoView && blockCaretRect is null && caretPoint is null)
            _bringCaretIntoView = false;
        if (_bringCaretIntoView)
        {
            _bringCaretIntoView = false;
            // Include some margin above/below the caret so scrolling leaves it comfortably inside the
            // viewport rather than flush against (or just past) an edge.
            const double m = 40;
            // Mapped before the margin is added: the place above the first line of a page is on the page before, and the view
            // went there.
            Rect at = blockCaretRect is { } br ? MapDocToView(br) : new Rect(MapCaretToView(_lastCaretPoint), new Size(2, _lastCaretHeight));
            var target = new Rect(at.X, Math.Max(0, at.Y - m), 2, at.Height + 2 * m);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { try { this.BringIntoView(target); } catch (Exception ex) { RichEditorDiagnostics.Report(ex); } });
        }
    }

    // Registers the on-screen rect of each inline image in `p` (click hit-testing for selection)
    // and, for the selected one, draws the selection border + corner resize handle. The image is
    // baseline-aligned in its line, so its rect hangs from the bottom of the hit-test box.
    private void RegisterInlineImages(DrawingContext context, Paragraph p, TextLayout layout, double ox, double oy)
    {
        int off = 0;
        foreach (var inl in p.Inlines)
        {
            if (inl is InlineImage ii)
            {
                foreach (var r in layout.HitTestTextRange(off, 1))
                {
                    double w = Math.Max(8, ii.Width > 0 ? ii.Width : 16);
                    double h = Math.Max(8, ii.Height > 0 ? ii.Height : 16);
                    var ir = new Rect(ox + r.X, oy + r.Bottom - h, w, h);
                    _inlineImageRects.Add((ir, p, ii));
                    if (_selectedInline is { } sel && ReferenceEquals(sel.img, ii))
                    {
                        context.DrawRectangle(null, AccentPen2, Around(ir, 2));
                        foreach (var (knob, grab, grip) in PictureHandles(ir, 10))
                        {
                            context.FillRectangle(Brushes.White, knob);
                            context.DrawRectangle(null, AccentPen15, knob);
                            _inlineHandles.Add((grab, p, ii, grip));
                        }
                    }
                    break;
                }
            }
            off += InlineLen(inl);
        }
    }
}
