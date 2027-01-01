using System;
using System.Collections.Generic;
using Avalonia;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Hit-testing: point -> document position/block/run mapping, shared table geometry (LayoutTable)
// and the inline-image offset helpers. All consumers (render, caret, selection, context menu)
// derive geometry from the same code here so they can never disagree. Part of RichEditor (split
// out of the main file for readability).
public partial class RichEditor
{
    // Returns the Run directly under the point if the point lands on rendered text, else null.
    // Used for hyperlink hover/click detection.
    // Recursive link hit-test inside a cell's block list (mirror of HitTestBlockList), descending into
    // nested tables (P4-2b). Returns the hyperlink Run under the point, or null.
    private Run? LinkRunInBlockList(System.Collections.Generic.IList<Block> blocks, double ox, double oy, double innerW, Point p)
    {
        double by = 0;
        foreach (var cb in blocks)
        {
            double blkTop = oy + by;
            if (cb is Paragraph bp)
            {
                double pl = CellParaLeft(bp); // list/indent gutter, as every other cell walk applies
                double bw = Math.Max(10, innerW - pl);
                double bh = ParagraphHeight(bp, bw); // the layout only for the paragraph the point is in
                if (p.Y <= blkTop + bh)
                {
                    var bl = BuildTextLayout(bp, bw);
                    if (InlineTableLinkDescent(bp, bl, ox + pl, blkTop, p) is { } inlineLink) return inlineLink;
                    var hit = bl.HitTestPoint(new Point(p.X - ox - pl, p.Y - blkTop));
                    return IsOnText(bl, new Point(p.X - ox - pl, p.Y - blkTop)) ? RunAtOffset(bp, hit.TextPosition) : null;
                }
                by += bh;
            }
            else if (cb is ImageBlock cim) { by += CellImageSize(cim, innerW).h; }
            else if (cb is DividerBlock) { by += DividerHeight; }
            else if (cb is TableBlock nt)
            {
                var tl = LayoutTable(nt, ox, blkTop);
                if (p.Y <= blkTop + tl.TotalHeight)
                {
                    foreach (var (r, c, rect) in tl.AnchorRects)
                        if (rect.Contains(p))
                            return LinkRunInBlockList(nt.Cells[r][c].Blocks, rect.X + 5, rect.Y + 5 + CellContentOffsetY(nt.Cells[r][c], rect), Math.Max(10, rect.Width - 10), p);
                    return null;
                }
                by += tl.TotalHeight;
            }
        }
        return null;
    }

    // ---- block map (P3, 2026-11-02) ---------------------------------------------------------------------
    // Where each top-level block starts: _blockStarts[i] is the walk's y BEFORE block i's top gap (the end of the
    // block above, its bottom margin included), and _blockStarts[Count] the end. The hit-tests below used to walk
    // the document from its first block on every call — a hover twice per mouse move, an arrow key several times —
    // and at 16,000 paragraphs a mouse move cost 10.8 ms and an arrow key 23.6 ms (InteractionCostProbeTests).
    // With the map a point-based walk visits the block whose band holds the point and its two neighbours.
    //
    // Built by the measure walk, which visits every block anyway, and used only while that measure still stands:
    // every measure starts by dropping it (one that does not walk — page view — leaves none), measure still valid
    // (anything that moves a block invalidates it — every edit, a host's NotifyDocumentChanged, a resize drag), no
    // edit pending (the flag every edit raises at its start, before it reaches InvalidateMeasure), the same width
    // and the same blocks. Otherwise the walks go from the top as before. The WinUI port keeps the same map
    // (EnsureBlockLayout), built lazily there.
    internal double[]? _blockStarts;
    private Block[]? _blockMapBlocks;
    private double _blockMapWidth = double.NaN;
    internal bool _blockMapValid;

    internal bool BlockMapUsable(double width)
        => _blockMapValid && IsMeasureValid && !_textChangedPending && _blockMapWidth == width
           && Document != null && _blockStarts != null && _blockStarts.Length == Document.Blocks.Count + 1;

    // The top-level blocks a point at `y` can touch, and the walk's y at the first of them: the block whose band
    // holds y and its neighbours (a band starts at the end of the block above, so a point in a gap or a margin is
    // next to the two blocks around it; over a picture or a divider, to what is above that too, where a page may end between
    // them and it). The whole document, from 0, when the map cannot be used.
    private (int from, int to, double yStart, bool narrowed) BlocksNear(double y, double width)
    {
        int n = Document?.Blocks.Count ?? 0;
        if (n == 0 || double.IsNaN(y) || !BlockMapUsable(width)) return (0, n - 1, 0, false);
        var starts = _blockStarts!;
        int lo = 0, hi = n - 1; // the last block starting at or above y
        while (lo < hi) { int mid = (lo + hi + 1) >> 1; if (starts[mid] <= y) lo = mid; else hi = mid - 1; }
        int from = Math.Max(0, lo - 1), to = Math.Min(n - 1, lo + 1);
        if (from > 0 && Document!.Blocks[from] is ImageBlock or DividerBlock) from--;
        for (int k = from; k <= to; k++)
            if (!ReferenceEquals(_blockMapBlocks![k], Document!.Blocks[k])) return (0, n - 1, 0, false);
        return (from, to, starts[from], true);
    }

    // The top-level blocks from..to, the walk's y at the first of them being `y` (BlocksNear): each with its top and height,
    // and a table's geometry.
    private IEnumerable<(Block Block, double Top, double Height, TableLayout? Table)> WalkBlocks(int from, int to, double y, double maxWidth)
    {
        for (int bi = from; bi <= to; bi++)
        {
            var block = Document!.Blocks[bi];
            double top = y + TopGapOf(block);
            double h = BlockExtent(block, maxWidth, top, out var tl);
            yield return (block, top, h, tl);
            y = top + (h + block.MarginBottom);
        }
    }

    // The walk's y before `block`'s top gap, from the map; null when the map cannot be used or the block is not there.
    private double? BlockStartFromMap(Block block, double width, out int index)
    {
        index = -1;
        if (!BlockMapUsable(width)) return null;
        index = Document!.Blocks.IndexOf(block);
        return index >= 0 && ReferenceEquals(_blockMapBlocks![index], block) ? _blockStarts![index] : null;
    }

    internal Run? GetLinkRunAtPoint(Point p)
    {
        if (Document == null) return null;
        double maxWidth = ContentLayoutWidth;
        var (from, to, y0, _) = BlocksNear(p.Y, maxWidth);
        foreach (var (block, top, h, tl) in WalkBlocks(from, to, y0, maxWidth))
        {
            if (block is TableBlock tb && tl is { } t)
            {
                foreach (var (r, c, rect) in t.AnchorRects)
                    if (rect.Contains(p))
                        return LinkRunInBlockList(tb.Cells[r][c].Blocks, rect.X + 5, rect.Y + 5 + CellContentOffsetY(tb.Cells[r][c], rect), Math.Max(10, rect.Width - 10), p);
            }
            else if (block is Paragraph paragraph && GetParagraphLength(paragraph) > 0 && p.Y >= top && p.Y <= top + h)
            {
                var ft = ParaLayout(paragraph, maxWidth);
                double plink = ParaLeft(paragraph);
                // Mirrors the caret walk's inline-table descent, so a link inside an inline table is
                // hoverable and clickable rather than reading as plain text.
                if (InlineTableLinkDescent(paragraph, ft, plink, top, p) is { } inlineLink) return inlineLink;
                var local = new Point(p.X - plink, p.Y - top);
                var hit = ft.HitTestPoint(local);
                return IsOnText(ft, local) ? RunAtOffset(paragraph, hit.TextPosition) : null;
            }
        }
        return null;
    }

    // True when the layout-local point lands on a line's text. TextLayout.HitTestPoint's IsInside is true only
    // on the FIRST line — a link that wrapped was a link on that line alone (issue #75) — so the line under the
    // point is found and its own text span checked.
    private static bool IsOnText(Avalonia.Media.TextFormatting.TextLayout layout, Point local)
    {
        if (local.Y < 0) return false;
        double y = 0;
        foreach (var line in layout.TextLines)
        {
            if (local.Y < y + line.Height)
                return local.X >= line.Start && local.X <= line.Start + line.WidthIncludingTrailingWhitespace;
            y += line.Height;
        }
        return false;
    }

    // True when paragraph p lives anywhere inside table tb, at any depth — nested tables and inline tables in a
    // cell's paragraph included. Through the parent chain: the cell walk it replaced skipped inline tables, so
    // ↓ from a table's block caret into a column holding one was judged "not entered" (round 34).
    private static bool IsCellOf(TableBlock tb, Paragraph p) => IsWithin(p, tb);

    // Pixel geometry of one table. Anchor cells get a rect spanning their merged columns/rows;
    // covered cells are absorbed into their anchor and never appear here.
    internal readonly struct TableLayout
    {
        public readonly double[] ColX;       // length Columns+1: left edge of each column + right end
        public readonly double[] RowY;       // length Rows+1: top edge of each row + bottom end
        public readonly double TableWidth;
        public readonly double TotalHeight;
        public readonly List<(int r, int c, Rect rect)> AnchorRects;
        public TableLayout(double[] colX, double[] rowY, double w, double h, List<(int, int, Rect)> anchors)
        { ColX = colX; RowY = rowY; TableWidth = w; TotalHeight = h; AnchorRects = anchors; }
    }

    // P2 primitive: the content height of a cell's block list laid out in `innerWidth`. A cell is a
    // mini block container, so its height is the sum of its blocks' heights — the same shape as the
    // document-level measure walk, scoped to one cell's content box. Through P1/P2 a cell holds exactly
    // one paragraph, so this equals the previous BuildTextLayout(cell.Para, innerWidth).Height; P3/P4
    // add real multi-block cells (and the render side iterates the same list). Cells use their own
    // width convention (innerWidth directly), distinct from the document walk's ParaLeft/MarginRight
    // math, so this stays cell-specific rather than routing through BlockExtent.
    // Extra Y offset placing a cell's content per its vertical alignment: 0 for Top, half or all of the
    // slack (cell inner height − content height) for Center/Bottom.
    //
    // Every walk that positions cell content goes through here — draw, hit-test and link lookup — because
    // they have to agree on where the content sits or the text is drawn in one place and clicked in
    // another. That is rule #1 applied to the cell box, and the eight call sites used to share a
    // hardcoded `rect.Y + 5` precisely because there was nothing to disagree about yet.
    internal double CellContentOffsetY(TableCell cell, Rect rect)
    {
        if (cell.VerticalAlignment == CellVerticalAlignment.Top) return 0;
        double innerW = Math.Max(10, rect.Width - 2 * CellInset);
        double slack = rect.Height - 2 * CellInset - MeasureCellContentHeight(cell, innerW);
        if (slack <= 0) return 0;
        return cell.VerticalAlignment == CellVerticalAlignment.Center ? slack / 2 : slack;
    }

    // The padding between a cell's border and its content, on every side. Was written as a bare 5 at
    // each of the eight places that place cell content.
    internal const double CellInset = 5;

    private double MeasureCellContentHeight(TableCell cell, double innerWidth)
    {
        double h = 0;
        double w = Math.Max(10, innerWidth);
        foreach (var b in cell.Blocks)
        {
            switch (b)
            {
                case Paragraph p:
                    // Wraps at the content width minus the list/indent gutter, as the render walk draws it —
                    // including the IME composition, which the render walk splices in (DrawCellBlockList).
                    // Without it the row is sized for the text without the composition and the composed
                    // glyphs spill past the cell's bottom border on every wrap.
                    h += PreeditAwareHeight(p, Math.Max(10, w - CellParaLeft(p)));
                    break;
                case ImageBlock im:
                    h += CellImageSize(im, w).h;
                    break;
                case DividerBlock:
                    h += DividerHeight;
                    break;
                case TableBlock nt:
                    // P4-2b: a nested table. Its total height is independent of the absolute startX/top
                    // (row heights depend only on column widths, which telescope), so measure at (0,0).
                    // LayoutTable -> MeasureCellContentHeight is already mutually recursive, so this
                    // closes the recursion for arbitrarily deep nesting.
                    h += LayoutTable(nt, 0, 0).TotalHeight;
                    break;
            }
        }
        return h;
    }

    // A block image's drawn size inside a cell of content width `innerWidth`: the declared size, scaled
    // down to fit the cell width (preserving aspect ratio). Shared by the cell measure, render and
    // hit-test walks so they advance by identical per-block heights.
    //
    // The cap is on the DRAWN size only — ImageBlock.Width keeps whatever it was set to (CSS max-width
    // semantics), so a picture that is too big for its cell takes the room back if the column is later
    // widened. A resize drag therefore stops moving once it reaches the cell edge while still growing
    // the stored size; that is intended (decision 2026-07-31), not the handle failing to respond.
    private static (double w, double h) CellImageSize(ImageBlock im, double innerWidth)
    {
        var (w, h) = im.DrawnSize;
        if (w > innerWidth && w > 0) { h *= innerWidth / w; w = innerWidth; }
        return (w, h);
    }

    // Single source of truth for a table's geometry. Render and all three hit-tests consume this so
    // merged-cell rects and skipped (covered) cells stay identical across every consumer.
    private TableLayout LayoutTable(TableBlock tb, double startX, double top)
    {
        int cols = tb.Columns, rows = tb.Rows;

        if (_trustLayoutCache && _tableLayoutCache.TryGetValue(tb, out var ct) && ct.rowH.Length == rows
            && ct.layout.ColX.Length == cols + 1)
        {
            // Exact match (same startX AND top): reuse the cached geometry verbatim — zero allocation,
            // the common case in continuous mode across blink/scroll/hover frames.
            if (ct.startX == startX && ct.top == top) return ct.layout;
            // Moved (every frame in page view: pagination measures at continuous y, render at per-page slice
            // y; an inline table is measured at 0,0 and hit-tested at its run): the column widths and the
            // measured row heights do not depend on where the table sits, so reuse them and only re-place
            // the columns/rows/anchors — skips re-measuring cells. A different startX used to re-measure all.
            var moved = AssembleTableLayout(tb, ct.startX == startX ? ct.layout.ColX : ColumnEdges(tb, startX), ct.rowH, startX, top);
            _tableLayoutCache[tb] = (startX, top, ct.rowH, moved);
            return moved;
        }

        var colX = ColumnEdges(tb, startX);

        var rowH = new double[rows];
        for (int r = 0; r < rows; r++) rowH[r] = 20;

        // Base row heights come from single-row cells (rowSpan == 1) measured at their merged width.
        foreach (var (r, c, cell) in tb.LogicalCells())
        {
            var (cs, rs) = tb.SpanOf(r, c);
            if (rs != 1) continue;
            double w = colX[Math.Min(c + cs, cols)] - colX[c];
            double ch = MeasureCellContentHeight(cell, w - 10);
            if (ch + 10 > rowH[r]) rowH[r] = ch + 10;
        }
        for (int r = 0; r < rows; r++)
            if (r < tb.RowHeights.Count && tb.RowHeights[r] > rowH[r]) rowH[r] = tb.RowHeights[r];

        // Row-spanning cells: if content needs more than the spanned rows provide, grow the last row.
        foreach (var (r, c, cell) in tb.LogicalCells())
        {
            var (cs, rs) = tb.SpanOf(r, c);
            if (rs <= 1) continue;
            double w = colX[Math.Min(c + cs, cols)] - colX[c];
            double need = MeasureCellContentHeight(cell, w - 10) + 10, have = 0;
            for (int rr = r; rr < r + rs && rr < rows; rr++) have += rowH[rr];
            int last = Math.Min(r + rs - 1, rows - 1);
            if (need > have) rowH[last] += need - have;
        }

        var result = AssembleTableLayout(tb, colX, rowH, startX, top);
        // Refresh the cache (even on an untrusted/edit pass) so the next trusted frame can reuse it.
        if (_tableLayoutCache.Count > 2000) _tableLayoutCache.Clear();
        _tableLayoutCache[tb] = (startX, top, rowH, result);
        return result;
    }

    // The column edges from `startX` (length Columns+1) — computed alike for a fresh layout and a moved one, so a
    // re-placed table lands on the very same doubles.
    private static double[] ColumnEdges(TableBlock tb, double startX)
    {
        int cols = tb.Columns;
        var colX = new double[cols + 1];
        colX[0] = startX;
        for (int c = 0; c < cols; c++)
            colX[c + 1] = colX[c] + ((c < tb.ColumnWidths.Count) ? tb.ColumnWidths[c] : 100);
        return colX;
    }

    // Places the rows at `top` and builds the anchor rects from the (position-independent) measured
    // column edges `colX` and row heights `rowH`. Split out so a cached table can be re-placed at a new
    // `top` without re-measuring its cells (the costly part).
    private static TableLayout AssembleTableLayout(TableBlock tb, double[] colX, double[] rowH, double startX, double top)
    {
        int cols = tb.Columns, rows = tb.Rows;
        var rowY = new double[rows + 1];
        rowY[0] = top;
        for (int r = 0; r < rows; r++) rowY[r + 1] = rowY[r] + rowH[r];

        var anchors = new List<(int, int, Rect)>();
        foreach (var (r, c, _) in tb.LogicalCells())
        {
            var (cs, rs) = tb.SpanOf(r, c);
            int cEnd = Math.Min(c + cs, cols), rEnd = Math.Min(r + rs, rows);
            anchors.Add((r, c, new Rect(colX[c], rowY[r], colX[cEnd] - colX[c], rowY[rEnd] - rowY[r])));
        }
        return new TableLayout(colX, rowY, colX[cols] - startX, rowY[rows] - top, anchors);
    }

    // The gap above a block, which every walker advances by before the block's own box starts.
    //
    // Normally the block's MarginTop. A table whose margin is unset (NaN — TableBlock.AutoMarginTop) gets
    // ONE LINE GAP instead: the white space a line break leaves between two lines of body text. Without it
    // a table butts straight against the paragraph above, because paragraphs carry no bottom margin
    // (HWP-style, round 24) and a table carried no top one, so the two met at zero (reported from the
    // demo, 2026-09-21). An explicit margin, including 0, is used as given.
    //
    // Sized from the DOCUMENT's default typography rather than from the block above: every walker below
    // iterates blocks without tracking a predecessor, and several `continue` past culled ones, so a
    // "previous block" would go stale in exactly the walkers that skip — the drift class G1/G2 cleaned up.
    // The cost is that a table under a big heading gets a body-text gap, not a heading-sized one.
    internal double TopGapOf(Block block)
        => double.IsNaN(block.MarginTop) ? AutoBlockTopGap : block.MarginTop;

    // One line gap of body text: the line box (font size x spacing) minus the text it holds.
    internal double AutoBlockTopGap => Math.Max(0, PtToPx(DefaultFontSize) * (DefaultLineSpacing - 1));

    // G1 — single source of a block's vertical extent (height, EXCLUDING MarginTop/MarginBottom) at the
    // given top, plus the layout objects the walkers reuse (a paragraph's TextLayout / a table's
    // TableLayout; null otherwise). Every read-only document walk — measure, hit-tests, block-at-y —
    // advances through this so they can never disagree on a block's height the way the duplicated
    // per-walker `switch`es used to (the historical hardcoded-10 MarginBottom bug came from exactly that
    // drift). Pagination also advances through this (it adds only the within-block row/line atom split
    // on top). Render still computes its own advance (it needs the draw/cull logic); migrating it is the
    // last G1 phase.
    //
    // A paragraph's HEIGHT, not its layout: every one of these walks advances past almost every block it visits,
    // and handing each one the layout is what made the layout cache hold the whole document (see _layoutCache).
    // A walker that stops at a paragraph builds that one (ParaLayout).
    private double BlockExtent(Block block, double maxWidth, double top, out TableLayout? tableLayout)
    {
        tableLayout = null;
        switch (block)
        {
            case TableBlock tb:
                var tl = LayoutTable(tb, 10 + tb.Indent, top);
                tableLayout = tl;
                return tl.TotalHeight;
            case ImageBlock img:
                return img.DrawnSize.Height;
            case DividerBlock:
                return DividerHeight;
            case Paragraph p:
                if (GetParagraphLength(p) == 0)
                {
                    if (double.IsNaN(p.LineSpacing) && !double.IsNaN(p.LineHeight)) return p.LineHeight;
                    // As tall as its first character will make it (CreateTextLayout measures a cell's the same way).
                    return (double.IsNaN(p.LineSpacing) ? DefaultLineSpacing : p.LineSpacing) * PtToPx(TypedSizeAt(p, 0));
                }
                // Deliberately the PLAIN height even while the IME composes: the caret and link hit-tests
                // index the plain layout (logical offsets), and pagination splits it. The measure walk applies
                // the composition height on top (MeasureContentHeight).
                return ParagraphHeight(p, ParagraphWrapWidth(p, maxWidth));
            default:
                return 0;
        }
    }

    // The layout of a top-level paragraph, at the width BlockExtent measured it at.
    private Avalonia.Media.TextFormatting.TextLayout ParaLayout(Paragraph p, double maxWidth)
        => BuildTextLayout(p, ParagraphWrapWidth(p, maxWidth));

    // The block (image or table) whose rendered rectangle contains the point, or null.
    internal Block? GetBlockAtPoint(Point p)
    {
        if (Document == null) return null;
        double listIndent = 10, maxWidth = ContentLayoutWidth;
        var (from, to, y0, _) = BlocksNear(p.Y, maxWidth);
        foreach (var (block, top, h, tl) in WalkBlocks(from, to, y0, maxWidth))
        {
            if (block is TableBlock tb && tl is { } t)
            {
                if (p.X >= 10 + tb.Indent && p.X <= 10 + tb.Indent + t.TableWidth && p.Y >= top && p.Y <= top + h) return tb;
            }
            else if (block is ImageBlock img)
            {
                double w = img.DrawnSize.Width;
                if (p.X >= listIndent + img.Indent && p.X <= listIndent + img.Indent + w && p.Y >= top && p.Y <= top + h) return img;
            }
        }
        return null;
    }

    // Top y and geometry of a given table, mirroring the block advancement used by the hit-tests.
    internal (double top, TableLayout tl)? GetTableRect(TableBlock target)
    {
        if (Document == null) return null;
        double yOffset = 0, maxWidth = ContentLayoutWidth;
        if (BlockStartFromMap(target, maxWidth, out _) is { } start)
        {
            double mtop = start + TopGapOf(target);
            BlockExtent(target, maxWidth, mtop, out var mtl);
            return mtl is { } mt ? (mtop, mt) : null;
        }
        foreach (var block in Document.Blocks)
        {
            yOffset += TopGapOf(block);
            double top = yOffset;
            double h = BlockExtent(block, maxWidth, top, out var tl);
            if (block == target && tl is { } t) return (top, t);
            yOffset += h + block.MarginBottom;
        }
        return null;
    }

    // The top of a top-level block, as GetTableRect's.
    private double? TopOfBlock(Block target)
    {
        double y = 0, maxWidth = ContentLayoutWidth;
        if (BlockStartFromMap(target, maxWidth, out _) is { } start) return start + TopGapOf(target);
        foreach (var block in Document!.Blocks)
        {
            y += TopGapOf(block);
            if (ReferenceEquals(block, target)) return y;
            y += BlockExtent(block, maxWidth, y, out _) + block.MarginBottom;
        }
        return null;
    }

    // True when the point sits on the table's outer left or top border (a thin band). The right/bottom
    // borders are reserved for resize handles, so only left/top trigger whole-table selection.
    // The nested table — inline, or inside a table cell — whose outer left/top border the point sits on, else
    // null: the twin of TableLeftOrTopBorderAtPoint (same band) for tables that are not top-level blocks, from
    // the rects the last render drew them at. Walked from the end: a table is recorded before the tables in
    // its cells, so the innermost wins — and callers ask this BEFORE the top-level lookup, so where a nested
    // table's band overlaps its outer table's (a cell's padding apart), click, right-click and viewer agree.
    internal TableBlock? NestedTableBorderAtPoint(Point p)
    {
        const double m = 4;
        for (int i = _nestedTableRects.Count - 1; i >= 0; i--)
        {
            var (r, tb) = _nestedTableRects[i];
            bool inY = p.Y >= r.Top - m && p.Y <= r.Bottom + m;
            bool inX = p.X >= r.Left - m && p.X <= r.Right + m;
            if ((inY && Math.Abs(p.X - r.Left) <= m) || (inX && Math.Abs(p.Y - r.Top) <= m)) return tb;
        }
        return null;
    }

    private bool IsOnTableLeftOrTopBorder(TableBlock tb, Point p)
    {
        if (GetTableRect(tb) is not { } tr) return false;
        double top = tr.top, w = tr.tl.TableWidth, h = tr.tl.TotalHeight, left = 10 + tb.Indent;
        const double m = 4;
        bool inY = p.Y >= top - m && p.Y <= top + h + m;
        bool inX = p.X >= left - m && p.X <= left + w + m;
        return (inY && Math.Abs(p.X - left) <= m) || (inX && Math.Abs(p.Y - top) <= m);
    }

    // The table whose outer left/top border the point sits on, else null — in ONE document walk.
    // The hover path used GetBlockAtPoint + IsOnTableLeftOrTopBorder (which re-walks via GetTableRect),
    // so this folds two of the per-mouse-move walks into one. Geometry matches IsOnTableLeftOrTopBorder.
    internal TableBlock? TableLeftOrTopBorderAtPoint(Point p)
    {
        if (Document == null) return null;
        double maxWidth = ContentLayoutWidth;
        const double m = 4;
        var (from, to, y0, _) = BlocksNear(p.Y, maxWidth);
        foreach (var (block, top, _, tl) in WalkBlocks(from, to, y0, maxWidth))
        {
            if (block is TableBlock tb && tl is { } t)
            {
                double left = 10 + tb.Indent, w = t.TableWidth, hh = t.TotalHeight;
                bool inY = p.Y >= top - m && p.Y <= top + hh + m;
                bool inX = p.X >= left - m && p.X <= left + w + m;
                if ((inY && Math.Abs(p.X - left) <= m) || (inX && Math.Abs(p.Y - top) <= m)) return tb;
            }
        }
        return null;
    }

    private static Run? RunAtOffset(Paragraph p, int offset)
    {
        int idx = 0;
        foreach (var inl in p.Inlines)
        {
            int len = InlineLen(inl);
            if (inl is Run run && offset >= idx && offset < idx + len) return run;
            idx += len;
        }
        return null;
    }

    // The inline image whose logical position ends exactly at `offset` (i.e. the caret sits right
    // after it). Used to correct the caret X next to a trailing image.
    private static InlineImage? InlineImageEndingAt(Paragraph p, int offset)
    {
        int idx = 0;
        foreach (var inl in p.Inlines)
        {
            idx += InlineLen(inl);
            if (inl is InlineImage img && idx == offset) return img;
            if (idx > offset) break;
        }
        return null;
    }

    // Works around an Avalonia hit-test quirk: a DrawableTextRun at the very end of a line is
    // excluded from caret-distance computation, so the position right after a trailing inline object
    // (image OR table) collapses to the object's *left* edge (the caret looked stuck in front of it
    // when there was no text after). When the caret sits right after such an object and the reported X
    // didn't advance past its start, pin it to the object's right edge. The object's run width comes
    // from the model (image) or, for a table, from the layout's own range geometry (its padded box).
    internal static Rect FixCaretAfterTrailingImage(Avalonia.Media.TextFormatting.TextLayout layout,
        Paragraph p, int logicalOffset, int displayIndex, Rect cr)
    {
        if (displayIndex <= 0) return cr;
        double w;
        if (InlineImageEndingAt(p, logicalOffset) is { } img)
            w = Math.Max(8, img.Width > 0 ? img.Width : 16);
        else if (InlineTableEndingAt(p, logicalOffset) is not null)
        {
            w = 0;
            foreach (var rr in layout.HitTestTextRange(displayIndex - 1, 1)) { w = rr.Width; break; }
            if (w <= 0) return cr;
        }
        else return cr;
        var ir = layout.HitTestTextPosition(displayIndex - 1);
        if (cr.Y > ir.Y + 0.5) return cr; // the object filled its line: after it is the start of the next (round 37)
        return cr.X <= ir.X + 0.5 ? cr.WithX(ir.X + w) : cr;
    }

    // The inline image occupying the logical position at `offset`. An image is one position wide, so a
    // click on it can land on either edge — check both the position and the one before it.
    private static InlineImage? InlineImageAt(Paragraph p, int offset)
    {
        int idx = 0;
        foreach (var inl in p.Inlines)
        {
            int len = InlineLen(inl);
            if (inl is InlineImage img && (offset == idx || offset == idx + len)) return img;
            idx += len;
        }
        return null;
    }

    // The logical caret offset for a point inside a paragraph's layout.
    //
    // Past the end of a line Avalonia reports the last position with IsTrailing set, so
    // TextPosition + IsTrailing comes back ONE PAST the paragraph's length — and clicking the empty
    // space to the right of a line is an everyday action. The caret then sat at an offset that does not
    // exist: Backspace deleted nothing (the delete range fell outside every run) and typing appended a
    // fresh unformatted run instead of continuing the run it was clicked after, so text typed there lost
    // the line's bold/colour. Clamping here rather than at the call sites keeps the guarantee in one
    // place — every caret placement, drag selection, link and cell hit-test funnels through this.
    // The trailing flag comes back with the index: clicking the RIGHT half of a glyph puts the caret
    // after it, and at a soft wrap that position is also the next line's start. Carrying the flag is what
    // lets the caret be drawn at the end of the line that was actually clicked. Off a wrap boundary it
    // costs nothing — both edges are the same place — so it is set for any trailing-half click rather
    // than only at boundaries (the WinUI peer does the same).
    // A point below the layout, pulled up onto its last line. Avalonia's HitTestPoint reports any point under the layout
    // with IsTrailing set, whatever its x, and the callers read IsTrailing as "the trailing half of a character" (+1): a
    // click under a paragraph, left of its text, put the caret after the first character (2026-11-08).
    private static Point IntoLayout(Point p, double height) => p.Y < height ? p : new Point(p.X, Math.Max(0, height - 0.5));

    private (int Index, bool AtLineEnd) HitTestIndex(Avalonia.Media.TextFormatting.TextLayout layout, Point localPoint, Paragraph p)
    {
        var hit = CaretHit(layout, IntoLayout(localPoint, layout.Height), p);
        int idx = hit.TextPosition + (hit.IsTrailing ? 1 : 0);
        // Affinity is set ONLY by the clamp below, not by every trailing-half click. Measured: zeroing a
        // trailing-click flag changed no test, because the only click that reaches a wrap boundary is one
        // the clamp handles — and a flag nothing can observe is a liability, not a feature (it is what
        // makes a caret placed after a hard break need a guard at all).
        bool atLineEnd = false;

        // A click PAST a wrapped line's right edge answers with the next line's first offset — the same
        // boundary ambiguity vertical movement meets, and the reason clicking to the right of a wrapped
        // line put the caret one character into the line below (measured: off=379 where the line ends at
        // 378). Clamp into the line that was actually clicked and mark the affinity, so the caret is
        // drawn at that line's end.
        if (NextLineStart(layout, localPoint.Y) is { } nextStart && idx >= nextStart) (idx, atLineEnd) = EndOfLineBefore(p, nextStart);
        return (Math.Clamp(idx, 0, GetParagraphLength(p)), atLineEnd);
    }

    // Where the line after the one at y starts; null on the last.
    private static int? NextLineStart(Avalonia.Media.TextFormatting.TextLayout layout, double y)
    {
        var lines = layout.TextLines;
        for (int i = 0; i + 1 < lines.Count; i++)
        {
            if (y < lines[i].Height) return lines[i + 1].FirstTextSourceIndex;
            y -= lines[i].Height;
        }
        return null;
    }

    // The caret offset at the end of the line before the one that starts at `nextStart`: the same offset, drawn on the line
    // above, where the line wrapped; the one before the '\n' where Shift+Enter ended it. Avalonia answers past the '\n' for
    // the right half of the last letter of a centred or right-aligned line, and the caret went to the line below.
    private (int Index, bool AtLineEnd) EndOfLineBefore(Paragraph p, int nextStart)
        => BuildPlain(p) is var plain && nextStart > 0 && nextStart <= plain.Length && plain[nextStart - 1] == '\n'
            ? (nextStart - 1, false) : (nextStart, true);

    // The height a paragraph is DRAWN at: its layout height, plus whatever an active IME composition
    // adds. Hit-test walks must advance by this or they drift below the composing paragraph — the cell
    // rect already grows with the composition, so only the walk inside it was left behind.
    private double DrawnHeight(Paragraph p, double width, double plainHeight)
        => !string.IsNullOrEmpty(_preeditText) && ReferenceEquals(_caretPosition.Paragraph, p)
            ? BuildTextLayout(p, width, _caretPosition.Offset, _preeditText).Height
            : plainHeight;

    // PreeditAwareLayout's height, without keeping a layout for the paragraphs no composition is in.
    private double PreeditAwareHeight(Paragraph p, double width)
        => !string.IsNullOrEmpty(_preeditText) && ReferenceEquals(_caretPosition.Paragraph, p)
            ? BuildTextLayout(p, width, _caretPosition.Offset, _preeditText).Height
            : ParagraphHeight(p, width);

    // A point inside a paragraph -> a LOGICAL caret offset, with an IME composition accounted for.
    //
    // While composing, the glyphs on screen include the preedit, so the plain layout's geometry no
    // longer matches what was clicked — a click landed at the offset it would have had if the
    // composition weren't there, drifting further the longer the composition got. Hit-test the composed
    // layout instead and convert its DISPLAY index back: before the composition maps straight through,
    // after it shifts back by its length, and inside it resolves to its start (it is one pending unit,
    // not addressable positions).
    private (int Index, bool AtLineEnd) HitTestLogicalIndex(Paragraph p, double width,
        Avalonia.Media.TextFormatting.TextLayout plain, Point localPoint)
    {
        if (string.IsNullOrEmpty(_preeditText) || !ReferenceEquals(_caretPosition.Paragraph, p))
            return HitTestIndex(plain, localPoint, p);

        int at = _caretPosition.Offset, len = _preeditText!.Length;
        var composed = BuildTextLayout(p, width, at, _preeditText);
        var hit = CaretHit(composed, IntoLayout(localPoint, composed.Height), p, at, _preeditText);
        int display = hit.TextPosition + (hit.IsTrailing ? 1 : 0);
        // The end of the line clicked, as in HitTestIndex. One that ends in the composition has no place of its own there.
        if (NextLineStart(composed, localPoint.Y) is { } nextStart && display >= nextStart)
        {
            if (nextStart <= at) return EndOfLineBefore(p, nextStart);
            if (nextStart > at + len) return EndOfLineBefore(p, nextStart - len);
            return (at, false);
        }
        int logical = display <= at ? display
                    : display >= at + len ? display - len
                    : at;
        return (Math.Clamp(logical, 0, GetParagraphLength(p)), false);
    }

    // The cell of a table nearest a point: at its height, or in the row next to it over and under the table; in the column at
    // it, or the nearest one beside the table.
    private static (int r, int c, Rect rect) CellAt(in TableLayout tl, Point p)
    {
        double y = Math.Clamp(p.Y, tl.RowY[0], tl.RowY[^1]), off = double.PositiveInfinity;
        var near = tl.AnchorRects[0];
        foreach (var at in tl.AnchorRects)
        {
            if (y < at.rect.Y - BreakEps || y > at.rect.Bottom + BreakEps) continue; // a merged cell's bottom is rounded, and may not be its last row's
            double d = Math.Max(0, Math.Max(at.rect.X - p.X, p.X - at.rect.Right));
            if (d < off) (near, off) = (at, d);
        }
        return near;
    }

    // The place at a point in or beside a table laid out at `tl`: on the line at its height in the nearest cell, recursing
    // through the tables in that (P4-2b).
    private TextPointer HitTestCells(TableBlock tb, in TableLayout tl, Point p)
    {
        var (r, c, rect) = CellAt(tl, p);
        var cell = tb.Cells[r][c];
        return HitTestBlockList(cell.Blocks, rect.X + CellInset, rect.Y + CellInset + CellContentOffsetY(cell, rect), Math.Max(10, rect.Width - 2 * CellInset), p)
            ?? new TextPointer(cell.Para, 0);
    }

    // Recursive hit-test of a block list laid out at (ox,oy) of width innerW (a cell content box, mirror
    // of DrawCellBlockList's advance). Returns the caret position the point lands in; a point below all
    // blocks snaps to the last paragraph. Descends into nested tables (P4-2b). Null only when the list
    // holds no paragraph anywhere (caller falls back).
    private TextPointer? HitTestBlockList(System.Collections.Generic.IList<Block> blocks, double ox, double oy, double innerW, Point p)
    {
        double by = 0;
        Paragraph? lastPara = null;
        bool lastOnPage = false;
        double lastTop = 0, lastLeft = ox, lastWidth = innerW;
        foreach (var cb in blocks)
        {
            double blkTop = oy + by;
            if (cb is Paragraph bp)
            {
                double pl = CellParaLeft(bp); // list/indent gutter, as every other cell walk applies
                double bw = Math.Max(10, innerW - pl);
                double bh = DrawnHeight(bp, bw, ParagraphHeight(bp, bw)); // the composition grows what's painted here
                bool onPage = OnPagePart(blkTop, blkTop + bh);
                if (lastOnPage && !onPage) break; // the page ends before it
                lastPara = bp; lastOnPage = onPage; lastTop = blkTop; lastLeft = ox + pl; lastWidth = bw;
                if (p.Y <= blkTop + bh)
                {
                    var bl = BuildTextLayout(bp, bw); // only the paragraph the point is in
                    // A cell paragraph can host an inline table too (paste a paragraph containing one into
                    // a cell). The top-level paragraph walk descended into it; this one didn't, so the
                    // click stopped at the host paragraph's ObjChar — the table rendered but its cells
                    // could not be entered or drag-selected.
                    if (InlineTableHitDescent(bp, bl, ox + pl, blkTop, p) is { } descended) return descended;
                    var cellHit = HitTestLogicalIndex(bp, bw, bl, new Point(p.X - ox - pl, p.Y - blkTop));
                    return new TextPointer(bp, cellHit.Index) { AtLineEnd = cellHit.AtLineEnd };
                }
                by += bh;
            }
            else if (cb is ImageBlock cim) { by += CellImageSize(cim, innerW).h; }
            else if (cb is DividerBlock) { by += DividerHeight; }
            else if (cb is TableBlock nt)
            {
                var tl = LayoutTable(nt, ox, blkTop);
                // Where the page before ended between its rows, the padding of the one above goes on below that.
                double y = Math.Max(p.Y, _pagePart.Top + CellInset + SliceEdge);
                if (y <= blkTop + tl.TotalHeight) return HitTestCells(nt, tl, p.WithY(y));
                by += tl.TotalHeight;
            }
        }
        // Below all blocks, or all of the page's: snap to the last paragraph seen.
        if (lastPara == null) return null;
        var snapped = HitTestLogicalIndex(lastPara, lastWidth, BuildTextLayout(lastPara, lastWidth), new Point(p.X - lastLeft, p.Y - lastTop));
        return new TextPointer(lastPara, snapped.Index) { AtLineEnd = snapped.AtLineEnd };
    }

    // Milestone B P3: a point landing on an inline table's drawn box descends into its cells (mirror of
    // the block-table descent). The table's document-space top-left is bottom-aligned in its line, exactly
    // as RegisterInlineImages places inline images (and as TableTextRun.Draw receives its origin), so the
    // geometry agrees with what was painted. Returns null so the caller falls back to the host paragraph's
    // text hit-test when the point misses every inline table.
    private TextPointer? InlineTableHitDescent(Paragraph host, Avalonia.Media.TextFormatting.TextLayout ft,
        double px, double top, Point p)
    {
        if (InlineTableBoxAtPoint(host, ft, px, top, p) is not { } found) return null;
        foreach (var (rr, cc, rect) in found.box.AnchorRects)
            if (rect.Contains(p) &&
                HitTestBlockList(found.it.Table.Cells[rr][cc].Blocks, rect.X + 5, rect.Y + 5 + CellContentOffsetY(found.it.Table.Cells[rr][cc], rect), Math.Max(10, rect.Width - 10), p) is { } hit)
                return hit;
        // Inside the box but in a border gap: snap to the first cell's first paragraph.
        return new TextPointer(found.it.Table.Cells[0][0].Para, 0);
    }

    // The hyperlink Run inside an inline table under the point — the link walk's counterpart to
    // InlineTableHitDescent, sharing the same box geometry so hover/click agree with the caret.
    private Run? InlineTableLinkDescent(Paragraph host, Avalonia.Media.TextFormatting.TextLayout ft,
        double px, double top, Point p)
    {
        if (InlineTableBoxAtPoint(host, ft, px, top, p) is not { } found) return null;
        foreach (var (rr, cc, rect) in found.box.AnchorRects)
            if (rect.Contains(p))
                return LinkRunInBlockList(found.it.Table.Cells[rr][cc].Blocks, rect.X + 5, rect.Y + 5 + CellContentOffsetY(found.it.Table.Cells[rr][cc], rect), Math.Max(10, rect.Width - 10), p);
        return null;
    }

    // The inline table in `host` whose painted box contains `p`, with that box laid out at its
    // document-space origin. Single source for the inline-table geometry (rule #1) so every walk
    // descends into exactly the box that was drawn.
    private (InlineTable it, TableLayout box)? InlineTableBoxAtPoint(Paragraph host,
        Avalonia.Media.TextFormatting.TextLayout ft, double px, double top, Point p)
    {
        int off = 0;
        foreach (var inline in host.Inlines)
        {
            if (inline is InlineTable it)
            {
                double th = LayoutTable(it.Table, 0, 0).TotalHeight;
                foreach (var r in ft.HitTestTextRange(off, 1))
                {
                    // The table is painted inset by InlineTablePad inside its (padded) run box; match that
                    // so the clickable cells line up with what was drawn.
                    double docX = px + r.X + InlineTablePad, docY = top + r.Bottom - th - InlineTablePad;
                    var box = LayoutTable(it.Table, docX, docY);
                    if (new Rect(docX, docY, box.TableWidth, box.TotalHeight).Contains(p)) return (it, box);
                    break;
                }
            }
            off += InlineLen(inline);
        }
        return null;
    }

    // The place for a point of the pointer (MapViewToDoc): on the nearest line of the page it is on, where that has one in the
    // column there. Under the last line of a page that ended in a wide gap the next page's first line was nearer, and over a
    // picture that began one the last line of the page before. A key goes on over a page's end (NearestPosition).
    internal TextPointer GetPositionFromPoint(Point p)
    {
        if (!IsPaged) return NearestPosition(p);
        _pagePart = PagePartAt(p);
        try { return NearestPosition(p); }
        finally { _pagePart = AnyPage; }
    }

    private static readonly (double Top, double End) AnyPage = (double.NegativeInfinity, double.PositiveInfinity);
    private (double Top, double End) _pagePart = AnyPage; // while GetPositionFromPoint looks: a line on it goes before a nearer one that is not

    private bool OnPagePart(double top, double bottom) => top < _pagePart.End - SliceEdge && bottom > _pagePart.Top + SliceEdge;

    private TextPointer NearestPosition(Point p)
    {
        if (Document == null || Document.Blocks.Count == 0)
            return new TextPointer(null, 0);
        // Near the point first (the block map); the whole document when the map is out of date or — which the
        // block layout rules out, but a wrong answer here is a caret in the wrong place — no candidate was near.
        var (from, to, y0, narrowed) = BlocksNear(p.Y, ContentLayoutWidth);
        return (narrowed ? PositionFromPointIn(p, from, to, y0) : null)
            ?? PositionFromPointIn(p, 0, Document.Blocks.Count - 1, 0)
            ?? new TextPointer(Document.Blocks[0] as Paragraph, 0);
    }

    // The walk of NearestPosition over blocks from..to, the first starting at y0; null when none of them holds a
    // candidate.
    private TextPointer? PositionFromPointIn(Point p, int from, int to, double y0)
    {
        double maxWidth = ContentLayoutWidth;
        double bestDistY = double.MaxValue;
        bool bestOnPage = false;
        Paragraph? bestPara = null;
        int bestLocalIndex = 0;
        bool bestAtLineEnd = false; // affinity of the winning candidate; reset with it below
        // The winning text paragraph is hit-tested once, after the walk: each nearer paragraph used to be
        // hit-tested as it took the lead, which for a point low in the document meant building the layout of
        // every paragraph above it (see _layoutCache). Only the last winner's result was ever returned.
        double bestTop = 0;
        bool bestNeedsHit = false;
        (TableBlock tb, TableLayout tl)? bestTable = null; // the nearest block, when bestPara is null

        // Whether what stands from `top` to `bottom`, `dist` from the point, goes before the best so far: then it is the best.
        bool Better(double dist, double top, double bottom)
        {
            bool onPage = OnPagePart(top, bottom);
            if (onPage == bestOnPage ? dist >= bestDistY : bestOnPage) return false;
            (bestDistY, bestOnPage) = (dist, onPage);
            return true;
        }

        foreach (var (block, top, h, tl) in WalkBlocks(from, to, y0, maxWidth))
        {
            if (block is TableBlock tb && tl is { } t)
            {
                if (p.Y >= top && p.Y <= top + h) return HitTestCells(tb, t, p);
                double distY = p.Y < top ? top - p.Y : p.Y - (top + h);
                if (Better(distY, top, top + h)) (bestTable, bestPara) = ((tb, t), null);
            }
            else if (block is Paragraph paragraph)
            {
                if (GetParagraphLength(paragraph) == 0) // empty paragraph: extent is a single line height
                {
                    double dY = p.Y < top ? top - p.Y : (p.Y > top + h ? p.Y - (top + h) : 0);
                    if (Better(dY, top, top + h)) { bestPara = paragraph; bestLocalIndex = 0; bestAtLineEnd = false; bestNeedsHit = false; }
                }
                else
                {
                    // A point on an inline table descends into its cells (returns immediately).
                    if (p.Y >= top && p.Y <= top + h &&
                        InlineTableHitDescent(paragraph, ParaLayout(paragraph, maxWidth), ParaLeft(paragraph), top, p) is { } descended)
                        return descended;
                    double distY2 = p.Y < top ? top - p.Y : (p.Y > top + h ? p.Y - (top + h) : 0);
                    if (Better(distY2, top, top + h))
                    {
                        bestPara = paragraph;
                        bestTop = top;
                        bestNeedsHit = true;
                    }
                }
            }
        }
        // In the margin over a table or under it: on its line next to that. (It was at the end of the first paragraph of the
        // row there, pages away in one taller than a page.)
        if (bestPara == null && bestTable is var (near, box)) return HitTestCells(near, box, p);
        if (bestNeedsHit && bestPara != null)
        {
            double ppos = ParaLeft(bestPara);
            (bestLocalIndex, bestAtLineEnd) = HitTestLogicalIndex(bestPara, ParagraphWrapWidth(bestPara, maxWidth),
                ParaLayout(bestPara, maxWidth), new Point(p.X - ppos, p.Y - bestTop));
        }
        return bestPara != null ? new TextPointer(bestPara, bestLocalIndex) { AtLineEnd = bestAtLineEnd } : null;
    }
}
