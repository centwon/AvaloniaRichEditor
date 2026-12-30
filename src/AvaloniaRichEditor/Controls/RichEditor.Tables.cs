using System;
using System.Collections.Generic;
using System.Linq;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Table interaction: cell lookup, Tab navigation, cell-range selection (merge geometry) and the
// row/column structure commands. Part of RichEditor (split out of the main file for readability).
public partial class RichEditor
{
    // The innermost table + cell holding paragraph p, resolved through the parent chain
    // (Paragraph -> TableCell -> TableBlock, wired by UpdateParents at any nesting depth, inline
    // tables included). Was a full-document scan that recursed into every table and every inline
    // table on each call — and this runs per keystroke, per pointer move and per menu build.
    internal static (TableBlock tb, int r, int c)? FindCell(Paragraph p) => p.Parent is TableCell cell ? FindCell(cell) : null;

    private static (TableBlock tb, int r, int c)? FindCell(TableCell cell)
    {
        if (cell.Parent is not TableBlock tb) return null;
        for (int r = 0; r < tb.Rows; r++)
            for (int c = 0; c < tb.Columns; c++)
                if (ReferenceEquals(tb.Cells[r][c], cell)) return (tb, r, c);
        return null;
    }

    // The cell of `tb` that `p` is in, directly or through a table nested in it. The menu of a table whose cells are
    // selected can open over a table nested in one of them, and took that one's row and column for its own: Delete Row
    // took another row, and a row past its end threw (round 37).
    private static (TableBlock tb, int r, int c)? CellOf(TableBlock tb, Paragraph p)
    {
        for (object? cur = p; cur is TextElement te; cur = te.Parent)
            if (te is TableCell cell && ReferenceEquals(cell.Parent, tb))
                for (int r = 0; r < tb.Rows; r++)
                    for (int c = 0; c < tb.Columns; c++)
                        if (ReferenceEquals(tb.Cells[r][c], cell)) return (tb, r, c);
        return null;
    }

    // The content width a table inside a cell has to fit in, or null if `t` is not in a cell. Used to clamp
    // the table's width on resize so it stays within its cell: a nested table gets the cell's content box, an
    // inline table in a cell's paragraph that box less the paragraph's gutter. The inline case was missing —
    // its last column dragged +300 grew to 420 in a 190px cell, drawn through the neighbour (measured
    // 2026-09-15, found by the WinUI port's table-resize audit).
    private static double? EnclosingCellInnerWidth(TableBlock t)
    {
        double gutter = 0;
        TableCell? cell = t.Parent as TableCell;
        if (t.Parent is InlineTable { Parent: Paragraph { Parent: TableCell hostCell } host })
        {
            cell = hostCell;
            gutter = CellParaLeft(host);
        }
        if (cell == null || cell.Parent is not TableBlock parent) return null;
        for (int r = 0; r < parent.Rows; r++)
            for (int c = 0; c < parent.Columns; c++)
                if (ReferenceEquals(parent.Cells[r][c], cell))
                {
                    var (cs, _) = parent.SpanOf(r, c);
                    double w = 0;
                    for (int k = c; k < c + cs && k < parent.ColumnWidths.Count; k++) w += parent.ColumnWidths[k];
                    return System.Math.Max(10, w - 10 - gutter);
                }
        return null;
    }

    // Drops the cached geometry that a change to `t`'s size invalidates: the table itself, every table
    // enclosing it, and the host paragraph of any inline table along the way.
    //
    // The host paragraph matters because an inline table is laid out INSIDE that paragraph's line box.
    // Both a resize drag and an IME composition mutate size without going through an edit, so the frame
    // runs as a "trusted" pass — which returns the cached layout without re-checking its signature. The
    // table cache alone was evicted, so a resized inline table kept its old line box and the paragraph
    // only reflowed on the next real edit (measured: 80 -> 80 on resize, 80 -> 206 once the host
    // paragraph is evicted too).
    internal void InvalidateTableChain(TableBlock t)
    {
        for (var cur = t; cur != null; cur = EnclosingTableOf(cur))
        {
            _tableLayoutCache.Remove(cur);
            if (cur.Parent is InlineTable it && it.Parent is Paragraph host)
            {
                _layoutCache.Remove(host);
                _heightCache.Remove(host); // a trusted pass reads the height without the signature, too
            }
        }
    }

    // ---- staged Ctrl+A (HWP/Excel) ----------------------------------------

    // One stage of Ctrl+A while the caret is inside a table: the cell's contents -> the whole table
    // -> the enclosing table (one level per press). Returns false when there's no table stage left,
    // and the caller selects the whole document. The stage is read back off the current selection
    // rather than counted, so a click or an arrow key in between resets the sequence by itself.
    private bool TrySelectAllStage()
    {
        var p = _caretPosition.Paragraph;
        if (p == null) return false;

        // A whole table is already selected -> climb to the table that contains it, if any; otherwise
        // let the caller take the last step and select the document.
        if (TableSelectedWhole() is { } cur)
            return EnclosingTableOf(cur) is { } outer && SelectWholeTable(outer);

        if (FindCell(p) is not { } loc) return false;
        var cell = loc.tb.Cells[loc.r][loc.c];
        // Cell contents already fully selected -> the whole table. A single-cell table has no distinct
        // table stage, so climb straight to the table around it (or fall through to the document).
        if (CellEnds(cell) is { } ends && SelectionSpans(ends.first, ends.last))
            return SelectWholeTable(loc.tb)
                || (EnclosingTableOf(loc.tb) is { } up && SelectWholeTable(up));
        return SelectCellContents(cell);
    }

    // The table one level further out: a table nested in a cell, or — for an inline table — the table
    // holding the cell its host paragraph lives in. Null when the table is already top-level, so the
    // climb ends and the next press selects the document.
    private static TableBlock? EnclosingTableOf(TableBlock t)
    {
        if (t.Parent is TableCell c && c.Parent is TableBlock outer) return outer;
        if (t.Parent is InlineTable it && it.Parent is Paragraph host
            && host.Parent is TableCell hc && hc.Parent is TableBlock ht) return ht;
        return null;
    }

    // First and last paragraph of a cell's contents in document order, descending into anything
    // nested inside it (a nested or inline table's own cells count as cell content).
    private static (Paragraph first, Paragraph last)? CellEnds(TableCell cell)
    {
        // The last in POSITION order: not a paragraph of an inline table in the cell, whose cells the document order
        // lists after their host but which sit inside the host's line — the host's text after it comes later. Taken as
        // the end, a selection to it left that text out, and it still read as the whole table (2026-10-18).
        Paragraph? first = null, last = null;
        foreach (var q in ParagraphsInBlocks(cell.Blocks)) { first ??= q; if (!InInlineTableWithin(q, cell)) last = q; }
        return first != null ? (first, last ?? first) : null;
    }

    private static bool InInlineTableWithin(Paragraph p, TableCell cell)
    {
        for (object? cur = p.Parent; cur is TextElement te && !ReferenceEquals(te, cell); cur = te.Parent)
            if (te is InlineTable) return true;
        return false;
    }

    private bool SelectionSpans(Paragraph first, Paragraph last)
        => ReferenceEquals(_selectionStart.Paragraph, first) && _selectionStart.Offset == 0
        && ReferenceEquals(_selectionEnd.Paragraph, last) && _selectionEnd.Offset == GetParagraphLength(last);

    private bool WholeTableSelected(TableBlock tb)
        => TableEnds(tb) is { } e && SelectionSpans(e.first, e.last);

    // The table the selection covers exactly and whole — as the staged Ctrl+A or a viewer's right-click
    // (SelectWholeTableForCopy) leaves it — else null. Copy takes that table itself: the top-level block
    // capture copies the OUTERMOST block, so a nested table came out as the table around it, and a one-cell
    // table (whose "whole" is a single-cell block) as bare text.
    internal TableBlock? SelectedWholeTable()
        => MarkedCell() is { } mk ? (mk.whole ? mk.tb : null) // a one-cell table's only cell, selected as the table
         : TableSelectedWhole();

    // The table the selection spans exactly — every cell, first to last — climbing from the start's own table
    // through the tables around it (a cell's content may begin inside a nested table). Null for none.
    private TableBlock? TableSelectedWhole()
    {
        if (_selectionStart.Paragraph is not { } sp || FindCell(sp) is not { } s) return null;
        for (TableBlock? t = s.tb; t != null; t = EnclosingTableOf(t))
            if (WholeTableSelected(t)) return t;
        return null;
    }

    // Selects all of `tb` so Copy takes it: the whole-table stage, or — for a one-cell table, which has no
    // separate table stage — its one cell as a block. False when there is nothing to select.
    private bool SelectWholeTableForCopy(TableBlock tb)
    {
        if (SelectWholeTable(tb)) return true;
        foreach (var (_, _, cell) in tb.LogicalCells())
            return SelectCellAsBlock(tb, cell, wholeTable: true); // the first — and only — logical cell
        return false;
    }

    // Removes a table held as an OBJECT — by the block caret, or selected as one (a nested or inline table's border, a
    // drop) — for Cut's second half and for Delete. A table whose cells are all selected (a staged Ctrl+A) is a cell
    // block: Delete empties its cells, Cut takes the cells (CutCellBlock) — as on the WinUI control (2026-11-09; a table
    // held whole as text went whole for Delete too). False when no table is held as an object. The caller has pushed
    // the undo checkpoint (DeleteBlock would push a second one).
    private bool RemoveSelectedTableObject()
    {
        bool textSelected = _selectionStart.Paragraph != null && _selectionEnd.Paragraph != null
            && _selectionStart.CompareTo(_selectionEnd) != 0;
        var tb = textSelected ? null : _caretBlock as TableBlock ?? _selectedBlock as TableBlock ?? _selectedInlineTable?.it.Table;
        if (Document == null || tb == null) return false;
        RemoveTable(tb);
        return true;
    }

    // Cut's second half for a cell block: the cells go with it — the whole table, whole rows (it spans every column)
    // or whole columns (it spans every row) — as on the WinUI control (2026-11-09). False for any other rectangle, which
    // the caller empties, as Delete does: part of a grid cannot leave without moving other cells into its place. The
    // caller has pushed the undo checkpoint.
    private bool CutCellBlock()
    {
        if (Document == null || CellBlockTable() is not { } tb || SelectedCellRange(tb) is not { } rg) return false;
        bool allRows = rg.r0 == 0 && rg.r1 == tb.Rows - 1, allCols = rg.c0 == 0 && rg.c1 == tb.Columns - 1;
        if (!allRows && !allCols) return false;
        _cellBlockMark = null;
        if (allRows && allCols) { RemoveTable(tb); return true; }
        if (allCols)
        {
            for (int r = rg.r1; r >= rg.r0; r--) tb.DeleteRow(r);
            UpdateParents(Document);
            _caretPosition = new TextPointer(CellCaretTarget(tb, Math.Min(rg.r0, tb.Rows - 1), 0), 0);
        }
        else
        {
            for (int c = rg.c1; c >= rg.c0; c--) tb.DeleteColumn(c);
            UpdateParents(Document);
            _caretPosition = new TextPointer(CellCaretTarget(tb, 0, Math.Min(rg.c0, tb.Columns - 1)), 0);
        }
        CollapseSelectionToCaret();
        DropDetachedObjectSelection();
        InvalidateMeasure();
        ResetCaretBlink();
        InvalidateVisual();
        return true;
    }

    // Takes a table out of the document — an inline one out of its host line — and puts the caret where it was.
    private void RemoveTable(TableBlock tb)
    {
        if (Document == null) return;
        _caretBlock = null; _selectedBlock = null; _selectedInlineTable = null; _cellBlockMark = null;

        if (tb.Parent is InlineTable it && it.Parent is Paragraph host)
        {
            int off = OffsetOfInline(host, it);
            host.Inlines.Remove(it);
            if (host.Inlines.Count == 0) host.Inlines.Add(new Run { Text = "", Parent = host });
            TextRange.CoalesceRuns(host);
            UpdateParents(Document);
            _caretPosition = new TextPointer(host, off);
            CollapseSelectionToCaret();
            InvalidateMeasure();
        }
        else
        {
            RemoveBlockToGap(tb, placeCaretAtGap: true);
        }
        ResetCaretBlink();
        InvalidateVisual();
    }

    // Selects a nested or inline table as an object, leaving the caret where it is — as a click selects a picture.
    // A nested or inline table's border selected the whole table as text (the cell fill of a staged Ctrl+A), so a key
    // typed then emptied its cells (as on the WinUI control, 2026-11-09).
    internal bool SelectTableObject(TableBlock tb)
    {
        _selectedBlock = null;
        _selectedInline = null;
        _selectedInlineTable = null;
        _caretBlock = null;
        if (tb.Parent is InlineTable it)
        {
            if (it.Parent is not Paragraph host) return false;
            _selectedInlineTable = (host, it);
        }
        else _selectedBlock = tb;
        CollapseSelectionToCaret();
        ResetCaretBlinkInPlace();
        InvalidateVisual();
        return true;
    }

    // First and last paragraph of all of `tb`: TableEnds, or for a one-cell table its cell's.
    private static (Paragraph first, Paragraph last)? WholeTableEnds(TableBlock tb)
    {
        if (TableEnds(tb) is { } e) return e;
        foreach (var (_, _, cell) in tb.LogicalCells())
            return CellEnds(cell);
        return null;
    }

    // First/last paragraph of a whole table, taking the first and last LOGICAL (anchor) cells.
    private static (Paragraph first, Paragraph last)? TableEnds(TableBlock tb)
    {
        TableCell? first = null, last = null;
        foreach (var (_, _, cell) in tb.LogicalCells()) { first ??= cell; last = cell; }
        if (first == null || ReferenceEquals(first, last)) return null; // single-cell: same as the cell stage
        return CellEnds(first) is { } f && CellEnds(last!) is { } l ? (f.first, l.last) : null;
    }

    private bool SelectCellContents(TableCell cell)
    {
        if (CellEnds(cell) is not { } e) return false;
        SetSelection(e.first, e.last);
        return true;
    }

    // Selects every cell of `tb`. The endpoints in its first and last cells make that a cell block, which the
    // renderer fills (the same chrome a multi-cell drag produces). False for a single-cell table, where this
    // would repeat the cell stage — the caller then moves on to the next level out.
    internal bool SelectWholeTable(TableBlock tb)
    {
        if (TableEnds(tb) is not { } e) return false;
        SetSelection(e.first, e.last);
        return true;
    }

    private void SetSelection(Paragraph first, Paragraph last)
    {
        _selectedBlock = null;
        _caretBlock = null;
        _selectionStart = new TextPointer(first, 0);
        _selectionEnd = new TextPointer(last, GetParagraphLength(last));
        _caretPosition = new TextPointer(last, GetParagraphLength(last));
        ResetCaretBlink();
        InvalidateVisual();
    }

    // The marked one-cell block, if it is still the selection (see _cellBlockMark).
    private (TableBlock tb, int r, int c, bool whole)? MarkedCell()
    {
        if (_cellBlockMark is not { } m || !ReferenceEquals(_selectionStart, m.s) || !ReferenceEquals(_selectionEnd, m.e)) return null;
        if (m.cell.Parent is not TableBlock tb || CellEnds(m.cell) is not { } ends) return null;
        if (!ReferenceEquals(m.s.Paragraph, ends.first) || m.s.Offset != 0
            || !ReferenceEquals(m.e.Paragraph, ends.last) || m.e.Offset != GetParagraphLength(ends.last)) return null;
        foreach (var (r, c, cell) in tb.LogicalCells())
            if (ReferenceEquals(cell, m.cell)) return (tb, r, c, m.whole);
        return null;
    }

    // A selection to act on: a non-empty text range, or a one-cell block — which spans an EMPTY cell as a zero-length
    // range, so "is anything selected" read as no: a right-click dropped the block (it moved the caret) and Copy
    // copied nothing. Found 2026-09-14 by the WinUI port's right-click test on an empty cell.
    private bool HasTextOrCellSelection
        => (_selectionStart.Paragraph != null && _selectionEnd.Paragraph != null && _selectionStart.CompareTo(_selectionEnd) != 0)
           || MarkedCell() != null;

    private static (int r0, int c0, int r1, int c1) SpanRect(TableBlock tb, int r, int c)
    {
        var (cs, rs) = tb.SpanOf(r, c);
        return (r, c, r + rs - 1, c + cs - 1);
    }

    // The table holding the active cell block — the marked cell's, or the one whose two different cells the
    // selection endpoints are in — else null. The renderer's fill, the commands and the menu all read the block
    // through SelectedCellRange of this table: one source, so the painted block is the operated-on one.
    internal TableBlock? CellBlockTable()
    {
        if (MarkedCell() is { } mk) return mk.tb;
        if (_selectionStart.Paragraph is not { } sp || _selectionEnd.Paragraph is not { } ep) return null;
        if (FindCell(sp) is not { } s || FindCell(ep) is not { } e || s.tb != e.tb) return null;
        return SelectedCellRange(s.tb) != null ? s.tb : null;
    }

    // Whether CutCellBlock would take the cells of the block selected.
    private bool CutTakesTheCells
        => CellBlockTable() is { } tb && SelectedCellRange(tb) is { } rg
           && ((rg.r0 == 0 && rg.r1 == tb.Rows - 1) || (rg.c0 == 0 && rg.c1 == tb.Columns - 1));

    // F5 (HWP): the caret's cell as a one-cell block. False outside a table.
    private bool SelectCellAtCaret()
    {
        if (_caretPosition.Paragraph is not { } p || FindCell(p) is not { } loc) return false;
        var (ar, ac) = loc.tb.AnchorOf(loc.r, loc.c);
        return SelectCellAsBlock(loc.tb, loc.tb.Cells[ar][ac]);
    }

    // Shift+arrow on a cell block (HWP): the anchor corner stays, the active corner — the selection end's cell —
    // steps one cell (dr, dc), past its own span. Back onto the anchor it is a one-cell block again; at the
    // table's edge nothing moves.
    private void ExtendCellBlock(TableBlock tb, int dr, int dc)
    {
        (int r, int c) anchor, active;
        if (MarkedCell() is { } mk) anchor = active = (mk.r, mk.c);
        else if (CellIn(tb, _selectionStart) is { } a && CellIn(tb, _selectionEnd) is { } b) (anchor, active) = (a, b);
        else return;
        var (cs, rs) = tb.SpanOf(active.r, active.c);
        int nr = dr < 0 ? active.r - 1 : dr > 0 ? active.r + rs : active.r;
        int nc = dc < 0 ? active.c - 1 : dc > 0 ? active.c + cs : active.c;
        if (nr < 0 || nc < 0 || nr >= tb.Rows || nc >= tb.Columns) return;
        (int r, int c) next = tb.AnchorOf(nr, nc);
        if (next == anchor) { SelectCellAsBlock(tb, tb.Cells[anchor.r][anchor.c]); return; }
        if (CellEnds(tb.Cells[anchor.r][anchor.c]) is not { } from
            || CellEnds(tb.Cells[next.r][next.c]) is not { } to) return;
        SetSelection(from.first, to.last);
    }

    // The anchor cell of `tb` holding pointer p directly, or null (another table, nested or outside).
    private (int r, int c)? CellIn(TableBlock tb, TextPointer p)
        => p.Paragraph is { } q && FindCell(q) is { } loc && ReferenceEquals(loc.tb, tb) ? tb.AnchorOf(loc.r, loc.c) : null;

    // A cell block as a table of its own — what Copy puts on the clipboard (CopySelectionToClipboard). See
    // TableBlock.Extract.
    internal static TableBlock CellBlockAsTable(TableBlock tb, (int r0, int c0, int r1, int c1) rg)
        => tb.Extract(rg.r0, rg.c0, rg.r1, rg.c1);

    // A table's plain text: a tab between cells, a newline between rows, a cell's paragraphs (a table's inside it too)
    // joined by a space — what Excel and Notepad make of a copied cell block.
    private static string TableText(TableBlock tb)
    {
        var sb = new System.Text.StringBuilder();
        for (int r = 0; r < tb.Rows; r++)
        {
            if (r > 0) sb.Append('\n');
            for (int c = 0; c < tb.Columns; c++)
            {
                if (c > 0) sb.Append('\t');
                sb.Append(string.Join(" ", ParagraphsInBlocks(tb.Cells[r][c].Blocks)
                    .Select(p => string.Concat(p.Inlines.OfType<Run>().Select(x => x.Text)))));
            }
        }
        return sb.ToString();
    }

    // Rectangular cell block (inclusive, span-aware): the marked one-cell block (_cellBlockMark), or the block
    // defined by the two selection *endpoints* — the cell the drag started in and the cell it ended in. Using
    // the endpoints (not every cell the linear text selection passes through) makes a vertical drag select a
    // vertical block, so up/down cells can be merged. Returns null unless `tb` holds the marked cell, or both
    // endpoints are cells of `tb` and they differ.
    internal (int r0, int c0, int r1, int c1)? SelectedCellRange(TableBlock tb)
    {
        if (MarkedCell() is { } mk) return ReferenceEquals(mk.tb, tb) ? SpanRect(tb, mk.r, mk.c) : null;
        if (_selectionStart.Paragraph == null || _selectionEnd.Paragraph == null) return null;
        if (FindCell(_selectionStart.Paragraph) is not { } s || s.tb != tb) return null;
        if (FindCell(_selectionEnd.Paragraph) is not { } e || e.tb != tb) return null;
        // Both endpoints in the same cell = a caret/text selection inside one cell, NOT a cell block (a one-cell
        // block is the marker's, above). (Must compare the cells directly: a merged cell spans rows/cols, so a
        // span-expanded bounding box would otherwise look multi-cell even for a single merged cell.)
        if (s.r == e.r && s.c == e.c) return null;
        var (scs, srs) = tb.SpanOf(s.r, s.c);
        var (ecs, ers) = tb.SpanOf(e.r, e.c);
        int r0 = Math.Min(s.r, e.r), c0 = Math.Min(s.c, e.c);
        int r1 = Math.Max(s.r + srs - 1, e.r + ers - 1), c1 = Math.Max(s.c + scs - 1, e.c + ecs - 1);
        return GrowToMerges(tb, r0, c0, r1, c1);
    }

    // The cell block's box grown until no merged cell sticks out of it — the box of the two corner cells, grown by
    // every merge reaching into it, again and again. Growing only by the corner cells' spans let a merge anchored outside
    // reach in, and the two controls painted, cleared and formatted different cells there (2026-11-09: one rule).
    private static (int r0, int c0, int r1, int c1) GrowToMerges(TableBlock tb, int r0, int c0, int r1, int c1)
    {
        r0 = Math.Max(0, r0); c0 = Math.Max(0, c0);
        r1 = Math.Min(tb.Rows - 1, r1); c1 = Math.Min(tb.Columns - 1, c1);
        for (bool grew = true; grew;)
        {
            grew = false;
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    var (ar, ac) = tb.AnchorOf(r, c);
                    var (cs, rs) = tb.SpanOf(ar, ac);
                    int nr0 = Math.Min(r0, ar), nc0 = Math.Min(c0, ac);
                    int nr1 = Math.Min(tb.Rows - 1, Math.Max(r1, ar + rs - 1)), nc1 = Math.Min(tb.Columns - 1, Math.Max(c1, ac + cs - 1));
                    if (nr0 != r0 || nc0 != c0 || nr1 != r1 || nc1 != c1) { (r0, c0, r1, c1) = (nr0, nc0, nr1, nc1); grew = true; }
                }
        }
        return (r0, c0, r1, c1);
    }

    // The cells the active cell block covers (row-major, anchors only, span-aware) — exactly the
    // rectangle the renderer fills. Null when no cell block is active, so callers fall back to the
    // linear text selection.
    //
    // This is what makes the painted selection and the operated-on range the same thing. The cell block
    // used to be render-only chrome (SelectedCellRange fed the renderer and the context menu, nothing
    // else), while every edit/format command walked the linear _selectionStart.._selectionEnd run. The
    // two disagree in both directions: the linear run starts at the drag's offset inside the first cell
    // (so the text before it survived a Delete), and document order between two corners sweeps in cells
    // that lie OUTSIDE the rectangle (a vertical block in a 3-column table also caught the cells to its
    // right). Every command now consults this first.
    internal List<TableCell>? SelectedCellsBlock()
    {
        if (CellBlockTable() is not { } tb) return null;
        if (SelectedCellRange(tb) is not { } rg) return null;
        var cells = new List<TableCell>();
        var seen = new HashSet<TableCell>();
        for (int r = Math.Max(0, rg.r0); r <= rg.r1 && r < tb.Rows; r++)
            for (int c = Math.Max(0, rg.c0); c <= rg.c1 && c < tb.Columns; c++)
            {
                var (ar, ac) = tb.AnchorOf(r, c);
                var cell = tb.Cells[ar][ac];
                if (seen.Add(cell)) cells.Add(cell); // a merged cell is reached from each covered slot
            }
        return cells.Count > 0 ? cells : null;
    }

    // Every paragraph inside the active cell block, at any depth (nested and inline tables included).
    private List<Paragraph> CellBlockParagraphs(List<TableCell> cells)
    {
        var result = new List<Paragraph>();
        foreach (var cell in cells) result.AddRange(ParagraphsInBlocks(cell.Blocks));
        return result;
    }

    // Selects exactly one cell as a block (_cellBlockMark): Delete clears it, formatting takes all of it, Copy
    // takes it as a 1×1 table, Shift+arrow grows it by cells; any caret move ends it. SelectCellContents is the
    // text counterpart (staged Ctrl+A) — the same range, as text. `wholeTable`: the cell is a one-cell table
    // selected whole (SelectWholeTableForCopy), so Copy/Cut/Delete take the table itself (SelectedWholeTable).
    internal bool SelectCellAsBlock(TableBlock tb, TableCell cell, bool wholeTable = false)
    {
        if (CellEnds(cell) is not { } e) return false;
        SetSelection(e.first, e.last);
        _cellBlockMark = (cell, _selectionStart, _selectionEnd, wholeTable);
        return true;
    }

    // Clears the contents of the selected cells, leaving the grid and their format intact (Excel/HWP: Delete on a cell
    // block empties the cells; removing rows/columns stays an explicit menu action, never a side effect
    // of one key press). The caret lands in the first cleared cell and the block selection is consumed,
    // so typing straight after a Delete goes somewhere predictable.
    private void ClearSelectedCells(List<TableCell> cells)
    {
        foreach (var cell in cells) SetCellTextPreservingFormat(cell, "");
        if (Document != null) UpdateParents(Document);
        _caretPosition = new TextPointer(cells[0].Para, 0);
        CollapseSelectionToCaret();
        MarkTextChanged();
        InvalidateMeasure(); // the rows shrink back to their empty height
    }

    // True when the box is a mergeable rectangle: spans more than one cell — one merged already is one — and no
    // anchor inside it reaches outside the box (no partial overlap with an existing merge).
    internal static bool IsCleanRect(TableBlock tb, int r0, int c0, int r1, int c1)
    {
        if (r0 < 0 || c0 < 0 || r1 >= tb.Rows || c1 >= tb.Columns) return false;
        if (tb.AnchorOf(r0, c0) == tb.AnchorOf(r1, c1)) return false;
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
            {
                var (ar, ac) = tb.AnchorOf(r, c);
                if (ar < r0 || ac < c0) return false;
                var (cs, rs) = tb.SpanOf(ar, ac);
                if (ar + rs - 1 > r1 || ac + cs - 1 > c1) return false;
            }
        return true;
    }

    // Tab moves to the next table cell (Shift+Tab to the previous); Tab in the last cell appends a
    // new row. Outside a table it inserts spaces so focus doesn't leave the editor.
    private void HandleTab(bool shift)
    {
        var loc = _caretPosition.Paragraph != null ? FindCell(_caretPosition.Paragraph) : null;
        if (loc == null)
        {
            // Several selected paragraphs: every one of them steps in (out) — a list item a level, any other an indent
            // step — and nothing is deleted. A list item alone steps its level. The key used to type four spaces over
            // the selection, so selecting a list and pressing Tab deleted it (as on the WinUI control, 2026-11-09).
            // By the paragraphs the selection touches: one selected with its end (Shift+Down) is one paragraph, and still
            // not text for the key to type over.
            if (SelectedParagraphsInOrder().Count > 1 || !ReferenceEquals(_selectionStart.Paragraph, _selectionEnd.Paragraph)
                || _caretPosition.Paragraph is { IsListItem: true })
            {
                ApplyToSelectedParagraphs(p => StepIndent(p, shift), p => !StepIndentChanges(p, shift));
                InvalidateMeasure(); // the indent moves the wrap width, and so the height
                return;
            }
            if (shift) { ShiftTabOutsideTable(); return; }
            if (Document != null) PushUndo();
            // With tab stops there is somewhere for a tab to go.
            if (_caretPosition.Paragraph is { } withStops && HasTabStops(withStops)) { TypeText("\t"); return; }
            // Tab completes the token before it the way a typed space does — auto-link names space, tab
            // and Enter. The key inserts four spaces and TypeText auto-links only a single typed
            // whitespace, so Tab never linked. (Backported 2026-09-12 from the WinUI port.)
            const string spaces = "    ";
            TypeText(spaces);
            if (AutoLinkOnType && _caretPosition.Paragraph is { } tabPara)
            {
                // Where the spaces went in, asked afterwards: before a selection they replaced, the caret was further on.
                TryAutoLink(tabPara, _caretPosition.Offset - spaces.Length);
                InvalidateVisual(); // the link changes the paragraph's look (underline, colour)
            }
            return;
        }

        var (tb, r, c) = loc.Value;
        var (ar, ac) = tb.AnchorOf(r, c);
        var current = tb.Cells[ar][ac];
        // Document-order anchor cells across ALL tables, descending into nested tables (P4-2b) so Tab/
        // Shift+Tab traverse the whole structure — entering a nested table and stepping back out at its
        // edges. Covered (merged) cells are excluded (LogicalCells yields anchors only).
        var all = AllCellsInOrder();
        int idx = all.IndexOf(current);
        if (idx < 0) return;

        // The outermost table around the caret (through nested and in-cell inline tables); nested tables don't grow
        // via Tab — use the right-click menu.
        var top = tb;
        while (EnclosingTableOf(top) is { } up) top = up;

        if (shift)
        {
            if (idx > 0) FocusCell(all[idx - 1].Para); // else: first cell of the document -> no-op
        }
        else if (idx + 1 < all.Count && IsWithin(all[idx + 1], top))
        {
            FocusCell(all[idx + 1].Para);
        }
        else
        {
            // Past this table's last cell: add a row to it (Word/HWP). Only the document's last table used to grow —
            // from any other, Tab jumped into the next table below (user decision, 2026-09-23).
            if (Document != null) PushUndo();
            top.InsertRow(top.Rows);
            if (Document != null) UpdateParents(Document);
            FocusCell(top.Cells[top.Rows - 1][0].Para);
        }
    }

    // One Tab step over a whole paragraph: a list item one level deeper (shallower, 0–8), any other paragraph one indent
    // step (20, 0–400) further in (out).
    private static int SteppedListLevel(Paragraph p, bool outdent) => System.Math.Clamp(p.ListLevel + (outdent ? -1 : 1), 0, 8);
    private static double SteppedIndent(Paragraph p, bool outdent) => System.Math.Clamp(p.Indent + (outdent ? -20 : 20), 0, 400);
    private static bool StepIndentChanges(Paragraph p, bool outdent)
        => p.IsListItem ? SteppedListLevel(p, outdent) != p.ListLevel : SteppedIndent(p, outdent) != p.Indent;
    private static void StepIndent(Paragraph p, bool outdent)
    {
        if (p.IsListItem) p.ListLevel = SteppedListLevel(p, outdent);
        else p.Indent = SteppedIndent(p, outdent);
    }

    // Shift+Tab outside a table has to undo what Tab did there. Tab types four spaces (in a paragraph with tab stops a
    // tab), so this removes the tab, or up to four spaces, immediately before the caret; only when there are none — the paragraph was
    // indented from the toolbar or the shortcut instead — does it fall back to outdenting the paragraph.
    // Outdenting alone looked like the key did nothing after a Tab, because the two act on different
    // things: literal spaces in the text versus the paragraph's Indent.
    private void ShiftTabOutsideTable()
    {
        var p = _caretPosition.Paragraph;
        if (p != null && _selectionStart == _selectionEnd)
        {
            string plain = BuildPlain(p);
            int off = System.Math.Clamp(_caretPosition.Offset, 0, plain.Length);
            int start = off;
            if (off > 0 && plain[off - 1] == '\t' && HasTabStops(p)) start--;
            else while (start > 0 && off - start < 4 && plain[start - 1] == ' ') start--;
            if (start < off)
            {
                if (Document != null) PushUndo();
                DeleteLocalText(p, start, off - start);
                _caretPosition.Offset = start;
                CollapseSelectionToCaret();
                MarkTextChanged();
                InvalidateVisual();
                NotifyStatus();
                return;
            }
        }
        Indent(-20);
    }

    // All anchor cells in document order, descending into nested tables: each cell is followed by the
    // cells of any tables nested inside it, so Tab traversal enters a nested table right after its host
    // cell and resumes at the host's sibling once the nested cells are exhausted.
    private System.Collections.Generic.List<TableCell> AllCellsInOrder()
    {
        var result = new System.Collections.Generic.List<TableCell>();
        if (Document != null) CollectCells(Document.Blocks, result);
        return result;
    }

    private static void CollectCells(System.Collections.Generic.IEnumerable<Block> blocks, System.Collections.Generic.List<TableCell> outList)
    {
        foreach (var b in blocks)
        {
            if (b is TableBlock tb)
                foreach (var (_, _, cell) in tb.LogicalCells())
                {
                    outList.Add(cell);
                    CollectCells(cell.Blocks, outList);
                }
            // Inline-table cells join the Tab order right after their host paragraph (milestone B).
            else if (b is Paragraph para)
                foreach (var inl in para.Inlines)
                    if (inl is InlineTable it)
                        foreach (var (_, _, cell) in it.Table.LogicalCells())
                        {
                            outList.Add(cell);
                            CollectCells(cell.Blocks, outList);
                        }
        }
    }

    // ---- Milestone B P4: insert / treat-as-character ----------------------

    /// <summary>Inserts a <paramref name="rows"/>×<paramref name="cols"/> table inline at the caret,
    /// treated as a single character (HWP-style "treat as character"). The caret lands just after it.
    /// For a block-level grid use <see cref="InsertTable"/> instead.</summary>
    public void InsertInlineTable(int rows, int cols)
    {
        if (Document == null || IsReadOnly || !AllowTables) return;
        EnsureCaret();
        MoveCaretToInsertionPoint(); // after a selection, which stays
        if (_caretPosition.Paragraph is not { } p) return;
        if (!TableNesting.CanInsertAt(p)) return;
        if (rows < 1) rows = 1;
        if (cols < 1) cols = 1;
        PushUndo();
        var it = new InlineTable { Table = new TableBlock(rows, cols) };
        int at = SplitInlinesAt(p, _caretPosition.Offset);
        p.Inlines.Insert(at, it);
        UpdateParents(Document);
        _caretPosition = new TextPointer(p, _caretPosition.Offset + 1); // after the table's ObjChar
        CollapseSelectionToCaret();
        ResetCaretBlink();
        InvalidateMeasure();
        InvalidateVisual();
    }

    // HWP-style toggle: demote a block table to an inline table anchored on the paragraph next to it in its OWN list —
    // the document's, or a cell's for a table nested in a cell (it used to be top-level only; mirror of
    // ConvertImageBlockToInline).
    internal void ConvertTableBlockToInline(TableBlock tb)
    {
        if (Document == null || BlockListOf(tb) is not { } list) return;
        int idx = list.IndexOf(tb);
        if (idx < 0) return;
        Paragraph? anchor = null;
        bool atEnd = true;
        if (idx > 0 && list[idx - 1] is Paragraph prev) anchor = prev;
        else
            for (int i = idx + 1; i < list.Count && anchor == null; i++)
                if (list[i] is Paragraph next) { anchor = next; atEnd = false; }
        if (anchor == null || !TableNesting.Fits(anchor, tb)) return;

        PushUndo();
        var it = new InlineTable { Table = (TableBlock)tb.Clone() };
        list.Remove(tb);
        if (atEnd) anchor.Inlines.Add(it);
        else anchor.Inlines.Insert(0, it);
        if (ReferenceEquals(_selectedBlock, tb)) _selectedBlock = null;
        if (ReferenceEquals(_caretBlock, tb)) _caretBlock = null; // held by its border: the block caret named the removed table
        UpdateParents(Document);

        int off = 0;
        foreach (var inl in anchor.Inlines) { off += InlineLen(inl); if (ReferenceEquals(inl, it)) break; }
        _caretPosition = new TextPointer(anchor, off);
        CollapseSelectionToCaret();
        ResetCaretBlink();
        InvalidateMeasure();
        InvalidateVisual();
    }

    // Reverse of ConvertTableBlockToInline: promote an inline table to a block table right after its host paragraph, in
    // the host's own list — a cell's too.
    internal void ConvertInlineTableToBlock(Paragraph host, InlineTable it)
    {
        if (Document == null || BlockListOf(host) is not { } list) return;
        int idx = list.IndexOf(host);
        if (idx < 0) return;

        PushUndo();
        var tb = (TableBlock)it.Table.Clone();
        // The caret (and a whole-table selection) may be in the inline original's cells, which leave the document
        // with it — typing went nowhere. It goes where the table was, as DeleteInlineTable puts it.
        bool caretInside = IsWithin(_caretPosition.Paragraph, it.Table)
            || IsWithin(_selectionStart.Paragraph, it.Table) || IsWithin(_selectionEnd.Paragraph, it.Table);
        int off = OffsetOfInline(host, it);
        RemoveInlineCharacter(host, it);
        list.Insert(idx + 1, tb);
        UpdateParents(Document);
        if (caretInside)
        {
            _caretPosition = new TextPointer(host, off);
            CollapseSelectionToCaret();
        }
        _selectedInlineTable = null; // the inline original, gone from the document
        _selectedBlock = tb;
        ResetCaretBlink();
        InvalidateMeasure();
        InvalidateVisual();
    }

    // Removes an inline table from its host paragraph (the menu's "Delete table" for an inline table —
    // RemoveBlockAnywhere only walks block lists, where an inline table never lives). The caret lands
    // where the table was.
    internal void DeleteInlineTable(Paragraph host, InlineTable it)
    {
        if (Document == null) return;
        int off = OffsetOfInline(host, it);
        PushUndo();
        host.Inlines.Remove(it);
        if (host.Inlines.Count == 0) host.Inlines.Add(new Run { Text = "", Parent = host });
        TextRange.CoalesceRuns(host);
        if (ReferenceEquals(_selectedBlock, it.Table)) _selectedBlock = null;
        // Still held, it took the next character format for itself: the toolbar's bold did nothing until a key or a click.
        if (ReferenceEquals(_selectedInlineTable?.it, it)) _selectedInlineTable = null;
        UpdateParents(Document);
        _caretPosition = new TextPointer(host, off);
        CollapseSelectionToCaret();
        InvalidateMeasure();
        ResetCaretBlink();
        InvalidateVisual();
    }

    internal void FocusCell(Paragraph cell)
    {
        // If handed a covered cell, redirect the caret to its merge anchor.
        if (FindCell(cell) is { } loc && loc.tb.IsCovered(loc.r, loc.c))
        {
            var (ar, ac) = loc.tb.AnchorOf(loc.r, loc.c);
            cell = loc.tb.Cells[ar][ac].Para;
        }
        // Tab navigation lands on the cell's own primary paragraph and highlights it. Selecting the cell
        // as a *unit* is a different operation (SelectCellAsBlock) — routing Tab through it would drag
        // the caret into whatever a nested table inside the cell ends with.
        int len = GetParagraphLength(cell);
        _caretPosition = new TextPointer(cell, len);
        _selectionStart = new TextPointer(cell, 0);
        _selectionEnd = new TextPointer(cell, len);
        ResetCaretBlink();
        InvalidateVisual();
    }

    // Where the caret may land in cell (r,c). A covered cell is not in LogicalCells(), so nothing renders
    // it, no click can reach it and no formatter walks it — a caret parked there types into a paragraph
    // the document cannot show. FocusCell does this redirect for the navigation paths; the four row/column
    // operations below set the caret directly and need it too, because inserting or deleting a row shifts
    // the grid under an existing merge and column 0 of the "new" row is routinely a covered slot.
    internal static Paragraph CellCaretTarget(TableBlock tb, int r, int c)
    {
        if (!tb.IsCovered(r, c)) return tb.Cells[r][c].Para;
        var (ar, ac) = tb.AnchorOf(r, c);
        return tb.Cells[ar][ac].Para;
    }

    // The caret has gone into a cell of tb, so tb itself is no longer what Delete is for: held whole when a host inserted a
    // row in it, it went whole with the next Delete (round 37).
    private void ReleaseTable(TableBlock tb)
    {
        if (ReferenceEquals(_caretBlock, tb)) _caretBlock = null;
        if (ReferenceEquals(_selectedBlock, tb)) _selectedBlock = null;
        if (ReferenceEquals(_selectedInlineTable?.it.Table, tb)) _selectedInlineTable = null;
    }

    internal bool TableInsertRow(TableBlock tb, int at)
    {
        if (Document == null || at < 0) return false;
        PushUndo();
        tb.InsertRow(at);
        UpdateParents(Document);
        int ar = Math.Clamp(at, 0, tb.Rows - 1);
        _caretPosition = new TextPointer(CellCaretTarget(tb, ar, 0), 0);
        CollapseSelectionToCaret();
        ReleaseTable(tb);
        DropDetachedObjectSelection();
        // A row/column changes the table's own height, so the document is taller/shorter than the last
        // measure said. These four take neither ResetCaretBlink nor any other path that re-measures
        // (unlike every other structural edit), so the ScrollViewer kept the pre-edit extent until some
        // later, unrelated edit happened to invalidate it.
        InvalidateMeasure();
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    internal bool TableDeleteRow(TableBlock tb, int at) => TableDeleteRows(tb, at, at);

    // Rows r0..r1 in one undo step. Every row of several takes the table with it, as cutting them does (CutCellBlock).
    internal bool TableDeleteRows(TableBlock tb, int r0, int r1)
    {
        if (Document == null || tb.Rows <= 1 || r0 < 0) return false;
        PushUndo();
        if (r0 == 0 && r1 >= tb.Rows - 1) { RemoveTable(tb); NotifyStatus(); return true; }
        for (int r = r1; r >= r0; r--) tb.DeleteRow(r);
        UpdateParents(Document);
        int nr = Math.Clamp(r0, 0, tb.Rows - 1);
        _caretPosition = new TextPointer(CellCaretTarget(tb, nr, 0), 0);
        CollapseSelectionToCaret();
        ReleaseTable(tb);
        DropDetachedObjectSelection();
        InvalidateMeasure(); // see TableInsertRow
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    private static double TableWidth(TableBlock tb)
    {
        double w = 0;
        for (int c = 0; c < tb.Columns; c++) w += c < tb.ColumnWidths.Count ? tb.ColumnWidths[c] : 100;
        return w;
    }

    // A column added to a table that fills the text or its cell went past the edge, off the paper in a print (1.5.0): the
    // columns narrow in proportion to fit, none below 20 px, as dragging one: once all are there the table does go past the
    // edge. A table that was wider already keeps the width it had.
    private void FitColumns(TableBlock tb, double before)
    {
        double room = EnclosingCellInnerWidth(tb)
            ?? (Bounds.Width <= 60 && !IsPaged ? double.PositiveInfinity // not laid out yet
                : tb.Parent is InlineTable { Parent: Paragraph host } ? ContentLayoutWidth - 20 - ParaLeft(host) - host.MarginRight
                : ContentLayoutWidth - 20 - tb.Indent);
        double now = TableWidth(tb), limit = Math.Max(room, before);
        if (now <= limit) return;
        while (tb.ColumnWidths.Count < tb.Columns) tb.ColumnWidths.Add(100);
        double scale = limit / now;
        static double Least(double w) => Math.Min(20, w);
        for (;;)
        {
            double kept = 0, rest = 0; // the rest make up for those that stop at the least
            foreach (double w in tb.ColumnWidths.Take(tb.Columns)) if (w * scale < Least(w)) kept += Least(w); else rest += w;
            double next = rest > 0 ? Math.Max(0, (limit - kept) / rest) : 0;
            if (next >= scale) break;
            scale = next;
        }
        for (int c = 0; c < tb.Columns; c++) tb.ColumnWidths[c] = Math.Max(Least(tb.ColumnWidths[c]), tb.ColumnWidths[c] * scale);
        InvalidateTableChain(tb); // the geometry cache does not look at widths
    }

    internal bool TableInsertColumn(TableBlock tb, int at)
    {
        if (Document == null || at < 0) return false;
        PushUndo();
        double before = TableWidth(tb);
        tb.InsertColumn(at);
        UpdateParents(Document);
        FitColumns(tb, before);
        int ac = Math.Clamp(at, 0, tb.Columns - 1);
        _caretPosition = new TextPointer(CellCaretTarget(tb, 0, ac), 0);
        CollapseSelectionToCaret();
        ReleaseTable(tb);
        DropDetachedObjectSelection();
        // See TableInsertRow. A column keeps its own width, so this one usually leaves the height alone
        // (measure reports the AVAILABLE width, not the content's) — but paged mode recomputes the page
        // breaks inside MeasureOverride, so it still has to run.
        InvalidateMeasure();
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    internal bool TableDeleteColumn(TableBlock tb, int at) => TableDeleteColumns(tb, at, at);

    internal bool TableDeleteColumns(TableBlock tb, int c0, int c1) // see TableDeleteRows
    {
        if (Document == null || tb.Columns <= 1 || c0 < 0) return false;
        PushUndo();
        if (c0 == 0 && c1 >= tb.Columns - 1) { RemoveTable(tb); NotifyStatus(); return true; }
        for (int c = c1; c >= c0; c--) tb.DeleteColumn(c);
        UpdateParents(Document);
        int nc = Math.Clamp(c0, 0, tb.Columns - 1);
        _caretPosition = new TextPointer(CellCaretTarget(tb, 0, nc), 0);
        CollapseSelectionToCaret();
        ReleaseTable(tb);
        DropDetachedObjectSelection();
        InvalidateMeasure(); // see TableInsertRow
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    // "Below"/"right" of a cell means past its whole merged area: at r+1 a new row would fall INSIDE a
    // vertical merge, which then just grows over it while only the other columns gain a row. Shared by the
    // context menu and the public caret commands so the two cannot drift apart.
    private static (int below, int right) PastMerge(TableBlock tb, int r, int c)
    {
        if (r < 0 || c < 0) return (r + 1, c + 1);
        var (ar, ac) = tb.AnchorOf(r, c);
        var (cs, rs) = tb.SpanOf(ar, ac);
        return (ar + Math.Max(1, rs), ac + Math.Max(1, cs));
    }

    // ---- public structure commands ---------------------------------------------------------------------
    // The four commands above were reachable only from the context menu, so a host that builds its own
    // toolbar - or generates a document by script - had to edit TableBlock itself, which skips the undo
    // checkpoint, the parent wiring and the layout invalidation they do (backlog item, 2026-09-20).
    //
    // Two shapes over one body: the Table* pair names the table and the index (scripting), the caret pair
    // acts where the caret is (a toolbar button). Both return false when nothing changed, and both stop on
    // a read-only editor, like every other editing command. AllowTables is NOT consulted: it gates CREATING
    // tables (the insert menu, incoming content), and the context menu's row/column items are not gated by
    // it either - editing a table the document already has is the same act as typing in it.

    // A caller's table is not trusted: one from another document would push an undo checkpoint for, and
    // edit, a tree this editor does not show. Every table that IS in the document owns at least one cell
    // paragraph, and FindCell resolves a paragraph's innermost table through the parent chain - so this
    // reuses the existing walkers instead of adding a table walker that could drift from them.
    private bool TableIsInDocument(TableBlock table)
    {
        foreach (var p in GetAllParagraphsInOrder())
            if (p.Parent is TableCell cell && ReferenceEquals(cell.Parent, table)) return true;
        return false;
    }

    // Lets go of a selected object that the edit took out of the document. Pointer, key and menu paths clear the
    // selection before they edit, but a host call does not: DeleteTableRow around a selected nested table or
    // picture left it selected, and Delete then pushed an undo step for an edit of the detached row, so the next
    // Undo did nothing visible (port audit, 2026-09-24). Checked by walking DOWN from the document: a deleted
    // row's cells still name the table as their parent, so a parent chain would call them inside.
    private void DropDetachedObjectSelection()
    {
        if (_selectedBlock == null && _selectedInline == null && _selectedInlineTable == null) return;
        var paras = GetAllParagraphsInOrder();
        if (_selectedBlock is { } blk && !BlockIsIn(blk)) _selectedBlock = null;
        if (_selectedInline is { } si && !(paras.Contains(si.p) && si.p.Inlines.Contains(si.img))) _selectedInline = null;
        if (_selectedInlineTable is { } st && !(paras.Contains(st.host) && st.host.Inlines.Contains(st.it))) _selectedInlineTable = null;

        // A table owns a cell paragraph (TableIsInDocument); any other block lives in the document's list or in
        // a cell, and every cell that is in the document holds a paragraph that is too.
        bool BlockIsIn(Block b)
        {
            if (b is TableBlock t) return TableIsInDocument(t);
            if (Document!.Blocks.Contains(b)) return true;
            foreach (var p in paras)
                if (p.Parent is TableCell cell && cell.Blocks.Contains(b)) return true;
            return false;
        }
    }

    // Insertion accepts one past the end (append); deletion does not.
    private bool EditableTable(TableBlock? table, int at, int count, bool insert)
        => table != null && Document != null && !IsReadOnly
           && at >= 0 && at <= (insert ? count : count - 1)
           && TableIsInDocument(table);

    /// <summary>Inserts an empty row into <paramref name="table"/> before row <paramref name="at"/>
    /// (<paramref name="at"/> == <see cref="TableBlock.Rows"/> appends). A cell crossing that boundary as
    /// part of a vertical merge grows over the new row. One undo step; the caret lands in the new row.</summary>
    /// <returns><see langword="false"/> when the editor is read-only or has no document, the table is not
    /// in that document, or <paramref name="at"/> is out of range - nothing changes in those cases.</returns>
    public bool InsertTableRow(TableBlock table, int at)
        => EditableTable(table, at, table?.Rows ?? 0, insert: true) && TableInsertRow(table!, at);

    /// <summary>Deletes row <paramref name="at"/> of <paramref name="table"/> with the cells in it.
    /// One undo step; the caret lands in the row that takes its place.</summary>
    /// <returns><see langword="false"/> under the same conditions as <see cref="InsertTableRow"/>, plus a
    /// table of a single row, which always keeps it.</returns>
    public bool DeleteTableRow(TableBlock table, int at)
        => EditableTable(table, at, table?.Rows ?? 0, insert: false) && TableDeleteRow(table!, at);

    /// <summary>Inserts an empty column into <paramref name="table"/> before column <paramref name="at"/>
    /// (<paramref name="at"/> == <see cref="TableBlock.Columns"/> appends), at the default width.
    /// One undo step; the caret lands in the new column.</summary>
    /// <returns><see langword="false"/> under the same conditions as <see cref="InsertTableRow"/>.</returns>
    public bool InsertTableColumn(TableBlock table, int at)
        => EditableTable(table, at, table?.Columns ?? 0, insert: true) && TableInsertColumn(table!, at);

    /// <summary>Deletes column <paramref name="at"/> of <paramref name="table"/> with the cells in it.
    /// One undo step; the caret lands in the column that takes its place.</summary>
    /// <returns><see langword="false"/> under the same conditions as <see cref="InsertTableRow"/>, plus a
    /// table of a single column, which always keeps it.</returns>
    public bool DeleteTableColumn(TableBlock table, int at)
        => EditableTable(table, at, table?.Columns ?? 0, insert: false) && TableDeleteColumn(table!, at);

    // The caret's cell, or null when the caret is not in a table (including a table held whole by its
    // border, which names no cell - the context menu greys its cell items in exactly that state).
    private (TableBlock tb, int r, int c)? CaretCell()
        => _caretPosition.Paragraph is { } p ? FindCell(p) : null;

    /// <summary>Inserts a row above the caret's row. Nothing happens when the caret is not in a table.</summary>
    /// <returns>Whether a row was inserted.</returns>
    public bool InsertRowAbove()
        => CaretCell() is { } at && InsertTableRow(at.tb, at.r);

    /// <summary>Inserts a row below the caret's row - below the whole merged area when the caret's cell
    /// spans several rows. Nothing happens when the caret is not in a table.</summary>
    /// <returns>Whether a row was inserted.</returns>
    public bool InsertRowBelow()
        => CaretCell() is { } at && InsertTableRow(at.tb, PastMerge(at.tb, at.r, at.c).below);

    /// <summary>Deletes the caret's row. Nothing happens when the caret is not in a table, or when the
    /// table has a single row.</summary>
    /// <returns>Whether the row was deleted.</returns>
    public bool DeleteRow()
        => CaretCell() is { } at && DeleteTableRow(at.tb, at.r);

    /// <summary>Inserts a column to the left of the caret's column. Nothing happens when the caret is not
    /// in a table.</summary>
    /// <returns>Whether a column was inserted.</returns>
    public bool InsertColumnLeft()
        => CaretCell() is { } at && InsertTableColumn(at.tb, at.c);

    /// <summary>Inserts a column to the right of the caret's column - right of the whole merged area when
    /// the caret's cell spans several columns. Nothing happens when the caret is not in a table.</summary>
    /// <returns>Whether a column was inserted.</returns>
    public bool InsertColumnRight()
        => CaretCell() is { } at && InsertTableColumn(at.tb, PastMerge(at.tb, at.r, at.c).right);

    /// <summary>Deletes the caret's column. Nothing happens when the caret is not in a table, or when the
    /// table has a single column.</summary>
    /// <returns>Whether the column was deleted.</returns>
    public bool DeleteColumn()
        => CaretCell() is { } at && DeleteTableColumn(at.tb, at.c);
}
