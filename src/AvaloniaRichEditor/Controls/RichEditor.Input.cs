using System;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

using System.Collections.Generic;

// User input: pointer (caret placement, drag selection, resize handles, link clicks, block
// selection), keyboard (shortcuts, arrows, editing keys), IME composition, and caret navigation
// across blocks. Part of RichEditor (split out of the main file for readability).
public partial class RichEditor
{
    // Cursors are native resources; OnPointerMoved fires per mouse move, so allocate each shape once.
    // Cursors are created lazily on first use (the UI thread, platform up), not in the static
    // constructor — `new Cursor(...)` needs ICursorFactory, which isn't available if the type is
    // first touched before the (headless) platform initializes, and that would fault the whole type.
    internal static readonly System.Collections.Generic.Dictionary<StandardCursorType, Cursor> _cursorCache = new();
    private static Cursor Cur(StandardCursorType t)
        => _cursorCache.TryGetValue(t, out var c) ? c : _cursorCache[t] = new Cursor(t);
    private static Cursor IbeamCursor => Cur(StandardCursorType.Ibeam);
    private static Cursor HandCursor => Cur(StandardCursorType.Hand);
    private static Cursor ArrowCursor => Cur(StandardCursorType.Arrow);
    private static Cursor CrossCursor => Cur(StandardCursorType.Cross);
    private static Cursor ColResizeCursor => Cur(StandardCursorType.SizeWestEast);
    private static Cursor RowResizeCursor => Cur(StandardCursorType.SizeNorthSouth);
    private static Cursor CornerResizeCursor => Cur(StandardCursorType.BottomRightCorner);
    private static Cursor GripCursor(ResizeGrip grip) => grip switch
    {
        ResizeGrip.Right => ColResizeCursor,
        ResizeGrip.Bottom => RowResizeCursor,
        _ => CornerResizeCursor,
    };

    // A picture this tall is well past any page; the cap only stops a runaway drag.
    private const double MaxImageHeight = 10000;

    // The size a picture resize drag has reached at `point`. The corner keeps the proportions the picture had
    // when the drag began, driven by the horizontal movement (as it always was); an edge handle changes one
    // side and keeps the other at its size as drawn — inside a cell that is the scaled-down size, so the edge
    // follows the pointer instead of being scaled down again from the declared size.
    private (double w, double h, bool moved) ResizedImageSize(Point point, double min)
    {
        double dx = point.X - _initialImageMouseX, dy = point.Y - _initialImageMouseY;
        double w = _initialImageWidth, h = _initialImageHeight;
        switch (_resizeGrip)
        {
            case ResizeGrip.Right:
                w = Math.Max(min, _initialImageWidth + dx);
                return (w, h, dx != 0);
            case ResizeGrip.Bottom:
                h = Math.Clamp(_initialImageHeight + dy, min, MaxImageHeight);
                return (w, h, dy != 0);
            default:
                w = Math.Max(min, _initialImageWidth + dx);
                return (w, _imageAspect > 0 ? w / _imageAspect : h, dx != 0);
        }
    }
    internal static Cursor MoveCursor => Cur(StandardCursorType.SizeAll);

    // "Draw table" mode: the grid picker chose rows×cols, and the next drag on the control sets the
    // table's physical size. _tableDrawStart/_tableDrawCurrent are view-space (the rubber-band follows
    // the cursor regardless of page-view transforms); the start maps to document space for caret placement.
    internal (int rows, int cols)? _pendingTableDraw;
    internal Point? _tableDrawStart;
    internal Point? _tableDrawCurrent;

    // Arms "draw table" mode: the next press-drag-release draws an rows×cols table at the dragged size.
    // A press with no real drag falls back to the default-sized insert. Called by the insert-table grid.
    internal void BeginTableDraw(int rows, int cols)
    {
        if (IsReadOnly || !AllowTables) return;
        _pendingTableDraw = (rows, cols);
        _tableDrawStart = null;
        _tableDrawCurrent = null;
        Cursor = CrossCursor;
    }

    // Clamps a view-space point to the editor's drawable bounds, so the draw-table rubber-band stays
    // fully visible (the control clips rendering to its bounds) and the table sized from it matches
    // exactly what was previewed — even when the document is short and the drag strays into empty space.
    private Point ClampToEditorBounds(Point p)
        => new(Math.Clamp(p.X, 0, Math.Max(0, Bounds.Width)), Math.Clamp(p.Y, 0, Math.Max(0, Bounds.Height)));

    // Where a table drag starts: pressed below the last line, the table goes after it (the caret lands there), so the
    // rubber band starts at the content's bottom — what it previews is where the table goes. It started under the pointer
    // and the table went in above it (2026-11-08: the preview follows the result, as on the WinUI control).
    private Point TableDrawAnchor(Point view)
    {
        var p = ClampToEditorBounds(view);
        var doc = MapViewToDoc(p);
        double bottom = MeasureContentHeight(ContentLayoutWidth);
        return doc.Y <= bottom ? p : MapDocToView(new Point(doc.X, bottom));
    }

    // Also run when the document is replaced (a file opened, an undo/redo swap — the pick belonged to the
    // document being left, and the first click in the new one inserted a table into a file just opened) and
    // when the pointer capture is lost mid-drag (a lost capture is not a release). From the WinUI port's audit
    // (2026-09-19); measured here too.
    private void CancelTableDraw()
    {
        if (_pendingTableDraw == null) return;
        _pendingTableDraw = null;
        _tableDrawStart = null;
        _tableDrawCurrent = null;
        Cursor = Avalonia.Input.Cursor.Default;
        InvalidateVisual();
    }

    // Inserts a block table sized to a drawn rectangle: equal columns across totalWidth, equal minimum
    // row heights across totalHeight. Mirrors InsertTable but with explicit dimensions.
    // The widest table the container at `startView` can hold: the content box of the cell there, at any depth,
    // else the whole editor (the drag is already clamped to it). Only the editor clamp existed, so a table drawn
    // in a 200px cell came out as wide as the drag — 500px, over its neighbours (measured 2026-09-19). The column
    // drag had the same defect (EnclosingCellInnerWidth).
    internal double TableDrawRoom(Point startView) => TableRoom(GetPositionFromPoint(MapViewToDoc(startView)).Paragraph);

    private double TableRoom(Paragraph? at)
    {
        if (at is { } p && FindCell(p) is { } loc)
        {
            var (ar, ac) = loc.tb.AnchorOf(loc.r, loc.c);
            var (cs, _) = loc.tb.SpanOf(ar, ac);
            double w = 0;
            for (int k = ac; k < ac + cs && k < loc.tb.ColumnWidths.Count; k++) w += loc.tb.ColumnWidths[k];
            return Math.Max(20, w - 10);
        }
        return Bounds.Width > 60 || IsPaged ? Math.Max(20, BlockRoom) : double.PositiveInfinity;
    }

    // The widths of a web table are those of the page it came from, and a browser narrows it to its window: pasted as it was, it
    // ran past the edge of the text, where nothing scrolls to it. A file that is opened keeps what it says, and so does RTF.
    private FlowDocument FitWebTables(FlowDocument pasted)
    {
        TableBlock.Fit(pasted.Blocks, TableRoom(_caretPosition.Paragraph));
        return pasted;
    }

    // The rectangle a drag has drawn, no wider than the table can be — what the preview shows is what inserts.
    private Rect DrawnTableRect(Point start, Point end)
    {
        double width = Math.Min(Math.Abs(end.X - start.X), TableDrawRoom(start));
        double left = end.X < start.X ? start.X - width : start.X;
        return new Rect(left, Math.Min(start.Y, end.Y), width, Math.Abs(end.Y - start.Y));
    }

    internal void InsertTableDrawn(int rows, int cols, double totalWidth, double totalHeight)
    {
        if (Document == null || IsReadOnly || !AllowTables || rows < 1 || cols < 1) return; // see InsertTable
        if (!TableNesting.CanInsertAt(_caretPosition.Paragraph)) return;
        PushUndo();
        var tb = new TableBlock(rows, cols);
        double w = Math.Max(20, totalWidth / cols);
        for (int c = 0; c < tb.ColumnWidths.Count; c++) tb.ColumnWidths[c] = w;
        double rh = Math.Max(16, totalHeight / rows);
        tb.RowHeights.Clear();
        for (int r = 0; r < rows; r++) tb.RowHeights.Add(rh); // user-specified minimum row heights
        InsertBlockAtCaret(tb);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        // Page view: all downstream geometry (hit-tests, resize handles, caret placement) lives in
        // document space, so the pointer position is mapped once here. Identity when page view is off.
        var point = MapViewToDoc(e.GetPosition(this));
        // Resize drags measure the pointer's travel in VIEW space: in page view a row or picture that grows past the page
        // moves to the next one, the page breaks move with it, and the same screen point maps to another document Y — the
        // travel measured in document space shrank, the row fitted again and came back, and the next move pushed it over:
        // the page flickered while dragging (2026-11-08).
        var surface = e.GetPosition(this);

        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            CancelTableDraw(); // a right-click abandons an armed table-draw
            ShowContextMenu(point);
            e.Handled = true;
            return;
        }

        // The wheel button and the back and forward ones are not the editor's: each moved the caret and dropped the selection.
        if (e.GetCurrentPoint(this).Properties.PointerUpdateKind is PointerUpdateKind.MiddleButtonPressed
            or PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed) return;

        // "Draw table" mode: start the rubber-band instead of normal caret/selection handling. Clamp to
        // the editor's bounds so the rubber-band (and the table sized from it) never extend past the
        // visible content area — otherwise the preview is clipped while the released size isn't (mismatch).
        if (_pendingTableDraw != null)
        {
            _tableDrawStart = TableDrawAnchor(e.GetPosition(this));
            _tableDrawCurrent = _tableDrawStart;
            e.Pointer.Capture(this);
            InvalidateVisual(); // the band's first corner, before the pointer moves
            e.Handled = true;
            return;
        }

        _caretBlock = null; // any press clears the block caret unless an image/table sets it below
        // The caret or the frame a press takes away goes at once: a press on a table's boundary or on a link changes nothing
        // else, and the old one stayed until the next blink.
        InvalidateVisual();

        bool offPages = OffPages(surface); // then the press puts the caret there, and takes hold of nothing
        bool handles = !IsReadOnly && !OffPages(surface, HandleReach);
        if (handles)
            foreach (var h in _imageHandles)
            {
                if (h.rect.Contains(point))
                {
                    _gesture.BeginResizeImage(h.img, undoPending: Document != null); // checkpoint on the first real move, not on the click
                    // Start from the size the image was DRAWN at (the handle sits on that edge), not its
                    // declared size: inside a cell those differ whenever the picture is wider than the
                    // cell, and starting from the declared one made the drag do nothing visible.
                    _initialImageWidth = h.drawnW > 0 ? h.drawnW : (h.img.Width > 0 ? h.img.Width : 200);
                    _initialImageHeight = h.drawnH > 0 ? h.drawnH : (h.img.Height > 0 ? h.img.Height : 200);
                    _imageAspect = _initialImageHeight > 0 ? _initialImageWidth / _initialImageHeight : 1;
                    _initialImageMouseX = surface.X;
                    _initialImageMouseY = surface.Y;
                    _resizeGrip = h.grip;
                    e.Pointer.Capture(this);
                    return;
                }
            }

        if (handles)
            foreach (var h in _inlineHandles)
            {
                if (h.rect.Contains(point))
                {
                    _gesture.BeginResizeInline(h.img, undoPending: Document != null);
                    _selectedInline = (h.p, h.img); // keep the selection chrome through the drag
                    _initialImageWidth = h.img.Width > 0 ? h.img.Width : 16;
                    _initialImageHeight = h.img.Height > 0 ? h.img.Height : 16;
                    _imageAspect = _initialImageHeight > 0 ? _initialImageWidth / _initialImageHeight : 1;
                    _initialImageMouseX = surface.X;
                    _initialImageMouseY = surface.Y;
                    _resizeGrip = h.grip;
                    e.Pointer.Capture(this);
                    return;
                }
            }

        _selectedInline = null; // any other press clears the inline-image selection (may re-set below)
        _selectedInlineTable = null;

        if (!IsReadOnly && !offPages)
            foreach (var b in _columnBoundaries)
            {
                if (b.rect.Contains(point))
                {
                    _gesture.BeginResizeColumn(b.tb, undoPending: Document != null);
                    _resizingColumnIndex = b.colIndex;
                    _resizingLastColumn = b.colIndex >= b.tb.Columns - 1;
                    _initialMouseX = point.X;
                    _initialColumnWidth = (b.colIndex < b.tb.ColumnWidths.Count) ? b.tb.ColumnWidths[b.colIndex] : 100;
                    _initialNextColumnWidth = (b.colIndex + 1 < b.tb.ColumnWidths.Count) ? b.tb.ColumnWidths[b.colIndex + 1] : 100;
                    e.Pointer.Capture(this);
                    return;
                }
            }

        if (!IsReadOnly && !offPages)
            foreach (var b in _rowBoundaries)
            {
                if (b.rect.Contains(point))
                {
                    _gesture.BeginResizeRow(b.tb, undoPending: Document != null);
                    _resizingRowIndex = b.rowIndex;
                    _initialMouseY = surface.Y;
                    _initialRowHeight = b.height; // current rendered row height (content- or user-driven)
                    e.Pointer.Capture(this);
                    return;
                }
            }

        // Clicking a block image inside a table cell (P4-2b) selects it (blue border + resize handle),
        // mirroring top-level block images — which GetBlockAtPoint can't reach inside a cell.
        foreach (var ci in _cellImageRects)
            if (!offPages && ci.rect.Contains(point))
            {
                _selectedBlock = ci.img;
                _caretBlock = null;
                CollapseSelectionToCaret();
                ResetCaretBlinkInPlace();
                InvalidateVisual();
                ArmObjectDrag(ci.img, point, e); // and dragging it (RichEditor.DragBlock.cs)
                return;
            }

        // A nested table's left/top border — an inline table's, or one in a table cell — selects the table as an
        // object (SelectTableObject), as a click selects a picture: Delete removes it, Ctrl+C copies it. A top-level
        // table's border places the block caret instead; a nested table has none (the block caret is top-level only).
        // The move cursor over the border announces it (OnPointerMoved).
        if (!offPages && NestedTableBorderAtPoint(point) is { } inlineEdge && SelectTableObject(inlineEdge))
        {
            // The border also grabs it: an inline table moves as the inline it is, a nested one as a block.
            ArmObjectDrag(inlineEdge.Parent as InlineTable ?? (object)inlineEdge, point, e);
            return;
        }

        // Click on a hyperlink opens it instead of placing the caret — unless Shift (extend selection)
        // or Alt (place caret inside the link text to edit it) is held, or the scheme cannot be activated.
        bool bypassLink = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var linkRun = bypassLink || offPages ? null : GetLinkRunAtPoint(point);
        if (linkRun != null && CanActivateLink(linkRun.NavigateUri))
        {
            ActivateLink(linkRun.NavigateUri!);
            return;
        }

        // Clicking a block image/table selects it (so it can be deleted with Delete/Backspace).
        // Images: single click selects. Tables: single click selects, double-click (or a click
        // while already editing that table) enters cell editing.
        var clickedBlock = offPages ? null : GetBlockAtPoint(point);
        if (clickedBlock is ImageBlock clickedImage)
        {
            // Select the image (blue border), mirroring right-click and inline-image selection, so it
            // can be deleted with Del/Backspace. Keyboard arrows still place a block caret around it.
            _selectedBlock = clickedImage;
            _caretBlock = null;
            CollapseSelectionToCaret();
            ResetCaretBlinkInPlace();
            InvalidateVisual();
            ArmObjectDrag(clickedImage, point, e);
            return;
        }
        if (clickedBlock is TableBlock table)
        {
            // Outer left/top border -> select the whole table (right/bottom edges are resize handles,
            // already consumed above). Lets the table be deleted as a unit.
            if (IsOnTableLeftOrTopBorder(table, point))
            {
                // A viewer has no use for the block caret (nothing to indent or delete): the border selects
                // the whole table instead, which Ctrl+C then copies — as the read-only context menu does.
                if (IsReadOnly && SelectWholeTableForCopy(table)) return;
                // Block caret in front of the table (Space indents the whole table; Del deletes it).
                _caretBlock = table; _caretBlockAfter = false;
                _selectedBlock = null;
                _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
                _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
                ResetCaretBlink();
                InvalidateVisual();
                ArmObjectDrag(table, point, e); // the border is also where the table is grabbed to move it
                return;
            }
            // Otherwise the click places a caret in the cell (below) — right after a cross-cell drag too: the
            // cell-selection mode that made such a click select a cell (and a double-click edit) is gone
            // (unified with the WinUI port, 2026-09-13).
        }
        _selectedBlock = null;

        if (!offPages && CanArmTextDragAt(point, e.ClickCount, bypassLink))
        {
            _selectedInline = null;
            _selectedInlineTable = null;
            _caretBlock = null;
            ArmTextDragAt(point);
            e.Pointer.Capture(this);
            return;
        }

        _caretPosition = GetPositionFromPoint(point);
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) || _selectionStart.Paragraph == null)
            _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);

        // A single click on an inline image selects it (border + corner resize handle), mirroring
        // block images. The caret was already placed at the image edge above.
        if (e.ClickCount == 1 && !offPages)
            foreach (var ir in _inlineImageRects)
                if (ir.rect.Contains(point))
                {
                    _selectedInline = (ir.p, ir.img);
                    ResetCaretBlink();
                    InvalidateVisual();
                    ArmObjectDrag(ir.img, point, e); // a drag from here moves the picture instead
                    return; // no drag-selection from this press
                }

        // Double-click selects the word under the caret; triple-click selects the whole paragraph.
        if (e.ClickCount >= 2 && _caretPosition.Paragraph != null)
        {
            if (e.ClickCount >= 3)
            {
                int len = GetParagraphLength(_caretPosition.Paragraph);
                _selectionStart = new TextPointer(_caretPosition.Paragraph, 0);
                _selectionEnd = new TextPointer(_caretPosition.Paragraph, len);
                _caretPosition = new TextPointer(_caretPosition.Paragraph, len);
            }
            else
            {
                var (ws, we) = WordBoundsAt(BuildPlain(_caretPosition.Paragraph), _caretPosition.Offset);
                _selectionStart = new TextPointer(_caretPosition.Paragraph, ws);
                _selectionEnd = new TextPointer(_caretPosition.Paragraph, we);
                _caretPosition = new TextPointer(_caretPosition.Paragraph, we);
            }
            ResetCaretBlink();
            InvalidateVisual();
            e.Pointer.Capture(this);
            return; // no drag-select; keep the word/paragraph selection intact
        }

        ResetCaretBlink();
        e.Pointer.Capture(this);
        _gesture.BeginSelecting();
    }

    // Word span [start,end) around `offset` in plain text. A "word" is a run of letters/digits/_
    // (Hangul syllables count as letters). On whitespace/punctuation, selects that single character.
    private static (int start, int end) WordBoundsAt(string text, int offset)
    {
        if (text.Length == 0) return (0, 0);
        int i = Math.Clamp(offset, 0, text.Length);
        int probe = WordCharAt(text, i);
        if (probe < 0)
            return i < text.Length ? (i, NextCharBoundary(text, i)) : (PrevCharBoundary(text, i), i);
        int start = probe, end = probe;
        while (start > 0 && PrevCharBoundary(text, start) is var before && IsWordChar(text, before)) start = before;
        while (end < text.Length && IsWordChar(text, end)) end = NextCharBoundary(text, end);
        return (start, end);
    }

    // The word character the caret is at: the one after it, or on a boundary the one before; -1 for neither.
    private static int WordCharAt(string text, int i)
        => i < text.Length && IsWordChar(text, i) ? i
            : i > 0 && PrevCharBoundary(text, i) is var before && IsWordChar(text, before) ? before : -1;

    // By the character's own letter: the marks on it are part of it.
    private static bool IsWordChar(string text, int i)
        => text[i] == '_' || Rune.TryGetRuneAt(text, i, out var letter) && Rune.IsLetterOrDigit(letter);

    // Word boundaries on plain text: a word is a run of non-whitespace (so Korean eojeol = one word). An object in the line
    // is none of it, but a stop of its own: Ctrl+Backspace after a word took the table before it too.
    private static int PrevWord(string text, int offset)
    {
        int i = Math.Clamp(offset, 0, text.Length);
        if (i > 0 && text[i - 1] == ObjChar) return i - 1;
        while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
        while (i > 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] != ObjChar) i--;
        return i;
    }
    private static int NextWord(string text, int offset)
    {
        int i = Math.Clamp(offset, 0, text.Length);
        if (i < text.Length && text[i] == ObjChar) return i + 1;
        while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != ObjChar) i++;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        return i;
    }

    // Cell-block keys (unified with the WinUI port, 2026-09-13). F5 (HWP) selects the caret's cell as a one-cell
    // block. Shift+arrow on a cell block grows or shrinks it by whole cells (ExtendCellBlock). A plain arrow is
    // not handled here: it ends the block like any caret move.
    private bool TryCellBlockKey(Key key, bool shift, bool ctrl, bool alt)
    {
        if (ctrl || alt) return false;
        if (key == Key.F5) return !shift && SelectCellAtCaret();
        if (!shift || CellBlockTable() is not { } tb) return false;
        switch (key)
        {
            case Key.Left: ExtendCellBlock(tb, 0, -1); return true;
            case Key.Right: ExtendCellBlock(tb, 0, 1); return true;
            case Key.Up: ExtendCellBlock(tb, -1, 0); return true;
            case Key.Down: ExtendCellBlock(tb, 1, 0); return true;
            default: return false;
        }
    }

    private void ApplyCaretSelection(bool shift)
    {
        // The new pointers below end a one-cell block by themselves (_cellBlockMark). A block of several cells is
        // whatever the two endpoints make it: Shift+arrow across a cell boundary makes one, and the commands act on
        // it just as the renderer fills it. This used to turn a cell-selection mode OFF here while the renderer
        // still filled the block, so Delete removed characters under a painted cell block (measured 2026-09-13).
        if (!shift) _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        ResetCaretBlink();
    }

    private void WordMove(bool forward, bool shift)
    {
        var p = _caretPosition.Paragraph;
        if (p != null)
        {
            int off = _caretPosition.Offset;
            if (forward && off < GetParagraphLength(p)) _caretPosition = new TextPointer(p, NextWord(BuildPlain(p), off));
            else if (!forward && off > 0) _caretPosition = new TextPointer(p, PrevWord(BuildPlain(p), off));
            else if (forward) MoveCaretRight();
            else MoveCaretLeft();
        }
        ApplyCaretSelection(shift);
    }

    private void WordDelete(bool forward)
    {
        // Push the undo checkpoint only when an edit will actually happen — at a paragraph boundary in
        // the delete direction (WordDelete never crosses paragraphs) there's nothing to delete, and an
        // unconditional PushUndo left a stray no-op step on the undo stack.
        if (_selectionStart != _selectionEnd)
        {
            if (Document != null && !SelectionDeleteIsNoOp()) PushUndo();
            DeleteSelectionCore(); InvalidateVisual(); ResetCaretBlink(); return;
        }
        var p = _caretPosition.Paragraph;
        if (p != null)
        {
            int off = _caretPosition.Offset;
            if (forward && off < GetParagraphLength(p))
            {
                if (Document != null) PushUndo();
                int no = NextWord(BuildPlain(p), off);
                new TextRange(new TextPointer(p, off), new TextPointer(p, no)).Delete();
            }
            else if (!forward && off > 0)
            {
                if (Document != null) PushUndo();
                int no = PrevWord(BuildPlain(p), off);
                new TextRange(new TextPointer(p, no), new TextPointer(p, off)).Delete();
                _caretPosition = new TextPointer(p, no);
            }
        }
        _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        InvalidateVisual();
        ResetCaretBlink();
    }

    // Viewport height in document (unscaled) pixels, for PageUp/Down. Accounts for the fit-to-width zoom.
    private double PageStep()
    {
        var sv = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Avalonia.Controls.ScrollViewer>(this);
        double h = sv?.Viewport.Height ?? 500;
        var lt = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Avalonia.Controls.LayoutTransformControl>(this);
        double scale = (lt?.LayoutTransform as ScaleTransform)?.ScaleY ?? 1;
        if (scale > 0.01) h /= scale;
        return Math.Max(100, h - 40); // keep a little overlap between pages
    }

    // The paragraph whose end is the true end of the document in PositionOrder.
    // GetAllParagraphsInOrder() emits an InlineTable's cells AFTER its host paragraph, so allParas[^1]
    // would be an inline-table cell rather than the host paragraph's trailing text after the table.
    internal Paragraph? LastDocumentParagraph()
    {
        if (Document == null) return null;
        static Paragraph? LastInBlocks(IList<Block> blocks)
        {
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                if (blocks[i] is Paragraph p) return p;
                if (blocks[i] is TableBlock tb)
                {
                    Paragraph? lastCellPara = null;
                    foreach (var (_, _, cell) in tb.LogicalCells())
                        if (LastInBlocks(cell.Blocks) is { } cp) lastCellPara = cp;
                    if (lastCellPara != null) return lastCellPara;
                }
            }
            return null;
        }
        return LastInBlocks(Document.Blocks);
    }

    /// <summary>Focuses the editor and moves the caret to the end of the last paragraph.</summary>
    public void FocusDocumentEnd()
    {
        if (LastDocumentParagraph() is { } last)
        {
            _caretBlock = null; _selectedBlock = null; _selectedInline = null; _selectedInlineTable = null; _cellBlockMark = null;
            int off = GetParagraphLength(last);
            _caretPosition = new TextPointer(last, off);
            _selectionStart = new TextPointer(last, off);
            _selectionEnd = new TextPointer(last, off);
        }
        Focus();
        ResetCaretBlink();
    }

    private void GoToDocEdge(bool start, bool shift)
    {
        var paras = GetAllParagraphsInOrder();
        if (paras.Count == 0) return;
        var target = start ? paras[0] : (LastDocumentParagraph() ?? paras[^1]);
        _caretPosition = new TextPointer(target, start ? 0 : GetParagraphLength(target));
        ApplyCaretSelection(shift);
    }

    // Only web links are launched: a document's links come from pasted pages and received files, and the shell
    // hands any scheme to its handler (file:, ms-msdt:, …). The menu's "Open Link" is disabled for the rest
    // rather than silently doing nothing (converged with the WinUI port, 2026-09-13).
    internal static bool IsOpenableUrl(string? url)
        => url != null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    internal static void OpenUrl(string url)
    {
        if (!IsOpenableUrl(url)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    // Repaint + re-measure after an image resize drag. A resize mutates size WITHOUT going through an
    // edit, so the next frame runs as a "trusted" pass that hands back cached geometry unmodified — the
    // same reason the column/row drags and the IME composition evict their enclosing chain. Without it
    // an image inside a table cell grew in the model while the row it sits in kept its old height, at
    // any depth, so the drag looked like it did nothing at all.
    private void InvalidateResizedImageGeometry(object? owner)
    {
        // An inline image resize mutates InlineImage.Width/Height without going through an edit, so
        // _trustLayoutCache is true on move #2..N; evict the host paragraph's layout & height entries too.
        if (owner is Paragraph hostPara)
        {
            _layoutCache.Remove(hostPara);
            _heightCache.Remove(hostPara);
        }
        var tb = owner switch
        {
            TableCell tc => tc.Parent as TableBlock,          // block image: parent is the cell
            Paragraph p => FindCell(p)?.tb,                   // inline image: via its paragraph's cell
            _ => null
        };
        if (tb != null) InvalidateTableChain(tb);
        InvalidateMeasure(); // a taller image grows the row (or the document) -> scroll extent follows
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        // "Draw table" mode: extend the rubber-band (or keep the cross cursor while armed but not dragging).
        if (_pendingTableDraw != null)
        {
            if (_tableDrawStart != null) { _tableDrawCurrent = ClampToEditorBounds(e.GetPosition(this)); InvalidateVisual(); }
            else Cursor = CrossCursor; // cached: this runs per mouse move, and a Cursor is a native handle
            return;
        }

        var point = MapViewToDoc(e.GetPosition(this)); // document space, same as OnPointerPressed
        var surface = e.GetPosition(this); // resize drags: travel in view space (see OnPointerPressed)

        if (_gesture.ResizingInline is { } resizingInline)
        {
            var (w, h, moved) = ResizedImageSize(surface, 8);
            // Not a size until the drag moves one: the press alone, or a slip along the edge, wrote the size as DRAWN over
            // the declared one with no undo step (a picture of no declared size, or one scaled down by its cell).
            if (!moved && _gesture.UndoPending) return;
            PushDragUndoOnce(); // the drag really moved -> now it's an edit
            resizingInline.Width = w;
            resizingInline.Height = h;
            InvalidateResizedImageGeometry(resizingInline.Parent as Paragraph);
            return;
        }

        if (_gesture.ResizingImage is { } resizingImage)
        {
            var (w, h, moved) = ResizedImageSize(surface, 20);
            if (!moved && _gesture.UndoPending) return; // see the inline picture above
            PushDragUndoOnce();
            resizingImage.Width = w;
            resizingImage.Height = h;
            // A block image in a cell sizes that cell, and so the row: the image's parent IS the cell.
            InvalidateResizedImageGeometry(resizingImage.Parent as TableCell);
            return;
        }

        if (_gesture.ResizingColumnTable is { } resizingTable)
        {
            const double minW = 20;
            double diff = point.X - _initialMouseX;
            if (diff == 0 && _gesture.UndoPending) return; // along the edge: nothing resized yet
            PushDragUndoOnce();

            if (_resizingLastColumn)
            {
                // Outer-right edge: grow/shrink this column, changing the table's total width.
                while (resizingTable.ColumnWidths.Count <= _resizingColumnIndex)
                    resizingTable.ColumnWidths.Add(100);
                double newLast = Math.Max(minW, _initialColumnWidth + diff);
                // A table in a cell is bound to it: cap the total width at the cell's content width so
                // growing the last column can't overflow (shrinking stays free, down to minW). The cap never
                // falls below the width the drag started from: a table that already overflows (a file says so)
                // snapped its last column to the room left — the floor, 40 of 150 — on the first pixel of
                // movement (measured 2026-09-15).
                if (EnclosingCellInnerWidth(resizingTable) is { } innerW)
                {
                    double otherSum = 0;
                    for (int k = 0; k < resizingTable.ColumnWidths.Count; k++)
                        if (k != _resizingColumnIndex) otherSum += resizingTable.ColumnWidths[k];
                    newLast = Math.Min(newLast, Math.Max(_initialColumnWidth, innerW - otherSum));
                }
                resizingTable.ColumnWidths[_resizingColumnIndex] = newLast;
            }
            else
            {
                // Internal edge: redistribute between the two adjacent columns, total fixed.
                while (resizingTable.ColumnWidths.Count <= _resizingColumnIndex + 1)
                    resizingTable.ColumnWidths.Add(100);
                diff = ClampColumnDelta(diff, _initialColumnWidth, _initialNextColumnWidth, minW);
                resizingTable.ColumnWidths[_resizingColumnIndex] = _initialColumnWidth + diff;
                resizingTable.ColumnWidths[_resizingColumnIndex + 1] = _initialNextColumnWidth - diff;
            }

            // The table-geometry cache keys on startX/row-count, NOT on column widths, and a drag runs as
            // a "trusted" (no-edit) layout pass after the first move — so without this the cache would
            // serve the pre-drag widths and the table would only snap to the new size once the drag ended.
            // Evicting the entry forces LayoutTable to re-measure with the new widths every move (smooth).
            InvalidateTableChain(resizingTable);
            InvalidateMeasure(); // narrower columns reflow cell text taller -> total height changes
            InvalidateVisual();
            return;
        }

        if (_gesture.ResizingRowTable is { } resizingRowTable)
        {
            double diff = surface.Y - _initialMouseY;
            if (diff == 0 && _gesture.UndoPending) return; // it gave the row its drawn height as a stated one
            PushDragUndoOnce();
            while (resizingRowTable.RowHeights.Count <= _resizingRowIndex)
                resizingRowTable.RowHeights.Add(0);
            // Renderer clamps up to content height, so 20 is just a hard floor for the stored value.
            resizingRowTable.RowHeights[_resizingRowIndex] = Math.Max(20, _initialRowHeight + diff);
            InvalidateTableChain(resizingRowTable); // see the column branch — keep the drag live, not snapped
            InvalidateMeasure(); // the table's total height changed -> grow the scroll extent now,
            InvalidateVisual();  // not only on the next click (otherwise the resize hitches mid-drag)
            return;
        }

        if (_gesture.DraggedObject != null) { DragObjectMoved(point, e.KeyModifiers.HasFlag(KeyModifiers.Control)); return; }
        if (_gesture.IsTextDrag) { DragTextMoved(point, e.KeyModifiers.HasFlag(KeyModifiers.Control)); return; }

        if (_gesture.IsSelecting)
        {
            // Drag-select hit-testing walks the document but never mutates it, so the layout cache
            // can be trusted — skips re-hashing every paragraph on every mouse move (mirrors the
            // hover path below).
            _trustLayoutCache = true;
            try { _selectionEnd = GetPositionFromPoint(point); }
            finally { _trustLayoutCache = false; }
            _caretPosition = new TextPointer(_selectionEnd.Paragraph, _selectionEnd.Offset);
            // A drag spanning two cells of one table is a cell block by its endpoints alone (SelectedCellRange).
            InvalidateVisual();
            return;
        }

        // Nothing on a margin to take hold of (OnPointerPressed).
        if (OffPages(surface, HandleReach)) { Cursor = IbeamCursor; return; }

        foreach (var h in _imageHandles)
        {
            if (h.rect.Contains(point))
            {
                Cursor = GripCursor(h.grip);
                return;
            }
        }

        foreach (var h in _inlineHandles)
        {
            if (h.rect.Contains(point))
            {
                Cursor = GripCursor(h.grip);
                return;
            }
        }

        if (OffPages(surface)) { Cursor = IbeamCursor; return; }

        foreach (var b in _columnBoundaries)
        {
            if (b.rect.Contains(point))
            {
                Cursor = ColResizeCursor;
                return;
            }
        }

        foreach (var b in _rowBoundaries)
        {
            if (b.rect.Contains(point))
            {
                Cursor = RowResizeCursor;
                return;
            }
        }

        // Hover hit-testing walks the document but never mutates it (runs synchronously here), so the
        // layout cache can be trusted — skips re-hashing every paragraph on every mouse move.
        _trustLayoutCache = true;
        try
        {
            // Outer left/top table border selects the whole table on click -> a move cursor signals that
            // the border is grabbable (vs the I-beam over cell text). One walk (was GetBlockAtPoint +
            // IsOnTableLeftOrTopBorder, which re-walked the document).
            // A nested table's border too — inline, or in a cell: a click there selects the whole table.
            if (TableLeftOrTopBorderAtPoint(point) != null || NestedTableBorderAtPoint(point) != null)
            {
                Cursor = MoveCursor;
                return;
            }

            var hoverLink = (e.KeyModifiers.HasFlag(KeyModifiers.Alt) || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                ? null : GetLinkRunAtPoint(point);
            Cursor = (hoverLink != null && CanActivateLink(hoverLink.NavigateUri))
                ? HandCursor
                : IbeamCursor;
        }
        finally { _trustLayoutCache = false; }
    }

    // How far an internal column boundary may move, given the two adjacent columns' start widths. Normally
    // each side keeps `minW`. When the two together are narrower than 2*minW the naive bounds INVERT
    // (min > max) and Math.Clamp throws ArgumentException — the drag crashed (measured 2026-09-15 on 15+15px
    // columns; the WinUI port fixed the same line after an external audit). Sub-minimum widths are ordinary:
    // HTML keeps any positive <td width>, a nested InsertTable floors at 15. Then keep the pair's total and
    // both sides non-negative.
    internal static double ClampColumnDelta(double diff, double initColW, double initNextColW, double minW)
    {
        double minDiff = -(initColW - minW);
        double maxDiff = initNextColW - minW;
        if (minDiff > maxDiff) { minDiff = -initColW; maxDiff = initNextColW; }
        return Math.Clamp(diff, minDiff, maxDiff);
    }

    // Capture can end without a release reaching the editor (the window deactivated mid-drag, another element
    // took the pointer). Nothing else cleared a drag, so it outlived the button: the next plain hover went on
    // resizing the column or row under the pointer, or extending the selection (measured 2026-09-15). End
    // whatever is live. Every release path clears its own drag before it releases the capture, so arriving
    // here after a release finds nothing.
    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelObjectDrag(); // cancelled, not dropped: a lost capture is not a release
        CancelTextDrag();
        _gesture.Reset(); // a resize or a drag-select
        if (_tableDrawStart != null) CancelTableDraw(); // likewise: abandoned, not inserted
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        // "Draw table" mode: insert the table sized to the drag (or default-sized on a click with no drag).
        if (_pendingTableDraw is { } pd && _tableDrawStart is { } startView)
        {
            var endView = ClampToEditorBounds(e.GetPosition(this));
            var rectView = DrawnTableRect(startView, endView);
            // Place the caret where the drag began so the table inserts there — not after a picture or table still selected.
            _caretBlock = null; _selectedBlock = null; _selectedInline = null; _selectedInlineTable = null; _cellBlockMark = null;
            _caretPosition = GetPositionFromPoint(MapViewToDoc(startView));
            CollapseSelectionToCaret();
            if (rectView.Width >= 20 && rectView.Height >= 16)
                InsertTableDrawn(pd.rows, pd.cols, rectView.Width, rectView.Height);
            else
                InsertTable(pd.rows, pd.cols); // click without a real drag -> default size
            _pendingTableDraw = null;
            _tableDrawStart = null;
            _tableDrawCurrent = null;
            Cursor = Avalonia.Input.Cursor.Default;
            // Released last, like every other release path. Releasing raises OnPointerCaptureLost, which now
            // abandons a draw in progress; here that was harmless even released first (pd/startView are copied
            // into locals above — measured: releasing first still inserts), but the port re-read its fields and
            // shipped "no draw ever inserts" for one commit (found live, 2026-09-19). Keep the order anyway.
            e.Pointer.Capture(null);
            ResetCaretBlink();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_gesture.DraggedObject != null)
        {
            FinishObjectDrag(e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Pointer.Capture(null); // after the drag is cleared, so OnPointerCaptureLost finds nothing live
            return;
        }

        if (_gesture.IsTextDrag)
        {
            FinishTextDrag(MapViewToDoc(e.GetPosition(this)), e.KeyModifiers.HasFlag(KeyModifiers.Control));
            e.Pointer.Capture(null);
            return;
        }

        // A picture, inline picture, column or row resize. The pre-resize state was pushed on the drag's first move,
        // so undo restores the original size in one step; don't push the post-resize state here. A click that never
        // moved leaves the arm pending — Reset drops it (nothing changed).
        if (_gesture.Kind is PointerGesture.GestureKind.ResizeImage or PointerGesture.GestureKind.ResizeInline
            or PointerGesture.GestureKind.ResizeColumn or PointerGesture.GestureKind.ResizeRow)
        {
            _gesture.Reset();
            e.Pointer.Capture(null);
            return;
        }

        if (_gesture.IsSelecting)
        {
            _gesture.Reset();
            e.Pointer.Capture(null);
            // Format painter: a just-completed selection receives the captured formatting, then disarms.
            ApplyFormatPainterToSelection();
            // The toolbar showed the format where the button went down.
            if (_selectionStart != _selectionEnd) NotifyStatus();
        }
    }

    /// <inheritdoc/>
    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (IsReadOnly) return;
        if (string.IsNullOrEmpty(e.Text)) return;
        if (e.Text is [var one] && char.IsControl(one) && one != '\t') return; // Ctrl+Backspace is U+007F: a key's, not a letter
        EnsureCaret();
        if (Document == null) return; // nothing to type into, and nothing modified
        // The key has done this already, where there was one: the emoji panel and some input methods send only the text.
        DismissBlockCaret();
        LetGoOfHeldObject();
        PushUndoTyping(); // coalesce consecutive keystrokes into one undo checkpoint
        TypeText(e.Text);
        e.Handled = true;
    }

    // What is typed needs a caret, and so does a command. An editor focused with Tab and never clicked dropped every letter
    // and called itself modified (round 37); a host's InsertText or SetHeading before the first click did nothing.
    private void EnsureCaret()
    {
        if (IsReadOnly) return;
        if (Document != null && _caretPosition.Paragraph == null && GetAllParagraphsInOrder().FirstOrDefault() is { } first)
            SetCaretCollapsed(first, 0);
    }

    // For a command that has nowhere to go without one.
    private bool NoCaret()
    {
        EnsureCaret();
        return _caretPosition.Paragraph == null;
    }

    // Runs a matched command shortcut from the central table. Copy/Cut/Paste/SelectAll/Undo are
    // intercepted earlier in OnKeyDown (they inspect object selection / plain-paste), so they don't reach
    // here; everything routed through this method is editing and is gated by IsReadOnly.
    private void RunShortcut(RichEditorShortcutId id)
    {
        // Find reads, so it works in a viewer too; Find + Replace edits.
        if (id == RichEditorShortcutId.Find) { if (AllowFindReplace) RaiseFindRequested(false); return; }
        if (IsReadOnly) return;
        switch (id)
        {
            case RichEditorShortcutId.FindReplace: if (AllowFindReplace) RaiseFindRequested(true); break;
            case RichEditorShortcutId.Redo: DoRedo(); break;
            case RichEditorShortcutId.Bold: ToggleBold(); break;
            case RichEditorShortcutId.Italic: ToggleItalic(); break;
            case RichEditorShortcutId.Underline: ToggleUnderline(); break;
            case RichEditorShortcutId.Strikethrough: ToggleStrikethrough(); break;
            case RichEditorShortcutId.FontLarger: IncreaseFontSize(); break;
            case RichEditorShortcutId.FontSmaller: DecreaseFontSize(); break;
            case RichEditorShortcutId.IndentIncrease: Indent(20); break;
            case RichEditorShortcutId.IndentDecrease: Indent(-20); break;
            case RichEditorShortcutId.AlignLeft: SetTextAlignment(Avalonia.Media.TextAlignment.Left); break;
            case RichEditorShortcutId.AlignCenter: SetTextAlignment(Avalonia.Media.TextAlignment.Center); break;
            case RichEditorShortcutId.AlignRight: SetTextAlignment(Avalonia.Media.TextAlignment.Right); break;
            case RichEditorShortcutId.AlignJustify: SetTextAlignment(Avalonia.Media.TextAlignment.Justify); break;
            case RichEditorShortcutId.Heading1: SetHeading(1); break;
            case RichEditorShortcutId.Heading2: SetHeading(2); break;
            case RichEditorShortcutId.Heading3: SetHeading(3); break;
            case RichEditorShortcutId.Heading4: SetHeading(4); break;
            case RichEditorShortcutId.Heading5: SetHeading(5); break;
            case RichEditorShortcutId.Heading6: SetHeading(6); break;
            case RichEditorShortcutId.BodyText: SetHeading(0); break;
            case RichEditorShortcutId.BulletList: ToggleBullet(); break;
            case RichEditorShortcutId.NumberedList: ToggleNumbering(); break;
            case RichEditorShortcutId.LineSpacingSingle: SetLineSpacing(1.0); break;
            case RichEditorShortcutId.LineSpacingOneHalf: SetLineSpacing(1.5); break;
            case RichEditorShortcutId.LineSpacingDouble: SetLineSpacing(2.0); break;
            // The dialog opens on the link the caret is in (its address prefilled), else on "https://"; OK applies to
            // the selection or the caret's word, as the menu's Insert Link does.
            case RichEditorShortcutId.InsertLink: _ = EditHyperlinkAsync(); break;
        }
    }

    // A Ctrl+Alt chord whose key symbol is a printable character is AltGr typing, not a shortcut.
    internal static bool IsAltGrTyping(bool ctrl, bool alt, string? keySymbol)
        => ctrl && alt && keySymbol is { Length: > 0 } s && !char.IsControl(s[0]);

    // A key about the window and not about the document, where nothing changes by it: a picture held selected stays so. Null
    // when it is none; false when the host is to have it.
    private bool? WindowKey(Key key, bool shift, bool ctrl, bool alt)
    {
        if (!RichEditorShortcuts.TryMatch(ctrl, shift, alt, key, out var id)) return null;
        switch (id)
        {
            case RichEditorShortcutId.Print:
                var asked = new System.ComponentModel.HandledEventArgs();
                PrintAsked?.Invoke(this, asked);
                return asked.Handled;
            // Tab and Ctrl+Tab are taken in here (an indent, the next cell, a tab character), so nothing on the keyboard led
            // out. Tab leaves a viewer.
            case RichEditorShortcutId.FocusNext or RichEditorShortcutId.FocusPrevious:
                return !IsReadOnly && Avalonia.Controls.TopLevel.GetTopLevel(this)?.FocusManager?.TryMoveFocus(
                    id == RichEditorShortcutId.FocusNext ? NavigationDirection.Next : NavigationDirection.Previous) == true;
            default: return null;
        }
    }

    // Ctrl+P: the toolbars answer, and the one that has something to print with takes it.
    internal event EventHandler<System.ComponentModel.HandledEventArgs>? PrintAsked;

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        // Ctrl pressed mid-drag makes the drop a copy: the "+" appears now, not at the next pointer move.
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && DropPreviewActive) OnDragModifierChanged(true);

        // A bare modifier press is the first half of a chord (Shift+Tab, Ctrl+B) — nothing below acts on
        // one, and letting it fall through counted it as "some other key": it dismissed the block caret
        // (moving the caret out from under the shortcut still being typed) and cancelled an image
        // selection before its Ctrl+C arrived. Not marked handled, so the platform still tracks it.
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
            or Key.CapsLock or Key.NumLock or Key.Scroll)
            return;

        // AltGr arrives as Ctrl+Alt. When the layout makes a character of the chord (German AltGr+2 = ², Polish
        // AltGr+C = ć), that is typing: leave the key unhandled so TextInput inserts it, rather than running a
        // Ctrl+Alt shortcut (the heading keys Ctrl+Alt+1..6 took ² and ³). KeySymbol is the layout's own answer.
        // From the WinUI port (2026-09-19), which has to ask the OS layout for it.
        if (IsAltGrTyping(ctrl, alt, e.KeySymbol)) return;

        // A key pressed mid-resize ends the resize where it stands, as a release would, before the key acts. A column
        // drag keeps the table selected, so Delete removed the table under the drag; the next move then pushed the
        // drag's undo checkpoint (an empty step — one Undo no longer brought the table back) and kept writing widths
        // into the removed table.
        if (_gesture.Kind is PointerGesture.GestureKind.ResizeImage or PointerGesture.GestureKind.ResizeInline
            or PointerGesture.GestureKind.ResizeColumn or PointerGesture.GestureKind.ResizeRow)
            _gesture.Reset();

        if (WindowKey(e.Key, shift, ctrl, alt) is { } used) { e.Handled = used; return; }

        // Not for a key that deletes: with no caret to be seen there is nothing it was aimed at.
        if (e.Key is not (Key.Delete or Key.Back)) EnsureCaret();

        // Escape ends a drag of text, a picture or a table with nothing moved, as everywhere; the button coming up then
        // drops nothing (round 37).
        if (e.Key == Key.Escape && (_gesture.DraggedObject != null || _gesture.IsTextDrag))
        {
            CancelObjectDrag();
            CancelTextDrag();
            e.Handled = true;
            return;
        }

        // Escape abandons an armed/in-progress "draw table" mode.
        if (e.Key == Key.Escape && _pendingTableDraw != null) { CancelTableDraw(); e.Handled = true; return; }

        if (IsReadOnly)
        {
            // Tab has to reach the focus manager. An editable editor keeps it for itself (indent, and
            // moving between table cells, as Word does), but a viewer has no use for it — swallowing it
            // made a read-only editor a keyboard trap: focus went in and could never Tab back out.
            // Returned unhandled, so the default focus navigation runs.
            if (e.Key == Key.Tab) return;
            // Allow caret movement and copy/select-all; block everything that edits.
            bool nav = e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
            bool copyOrAll = ctrl && (e.Key == Key.C || e.Key == Key.A || e.Key == Key.F || (e.Key == Key.Insert && !shift)); // + Find: it only reads
            if (e.Key == Key.F3) { if (AllowFindReplace && FindAgain(shift)) e.Handled = true; return; }
            bool cellBlock = e.Key == Key.F5; // selects a cell, which Ctrl+C then copies as a 1×1 table
            // Any other key is the host's: marked handled, a dialog's Cancel never saw Esc, nor the window its F1 or
            // Ctrl+P, while the focus was in the text (round 37).
            if (!nav && !copyOrAll && !cellBlock) return;
        }

        // Shift+Delete, Ctrl+Insert and Shift+Insert: the older keys for Ctrl+X, C and V, whatever is selected. Shift+Delete
        // with nothing to cut deletes ahead, as it always has.
        if (e.Key is Key.Insert or Key.Delete && RichEditorShortcuts.TryMatch(ctrl, shift, alt, e.Key, out var older)
            && (older != RichEditorShortcutId.Cut || HasTextOrCellSelection || HoldsObject))
        {
            if (older == RichEditorShortcutId.Paste) { _selectedBlock = null; _selectedInline = null; _selectedInlineTable = null; } // as below
            _ = older switch
            {
                RichEditorShortcutId.Cut => CutAsync(),
                RichEditorShortcutId.Copy => CopyAsync(),
                _ => PasteFromClipboardAsync(),
            };
            e.Handled = true;
            return;
        }

        // A formatting key, or the link key, is for the picture or table held selected, which stays so (NotForTheHeldObject).
        bool formats = RichEditorShortcuts.TryMatch(ctrl, shift, alt, e.Key, out var fid)
            && fid is (>= RichEditorShortcutId.Bold and <= RichEditorShortcutId.LineSpacingDouble) or RichEditorShortcutId.InsertLink;

        // Any other Ctrl chord with an object selected — a picture or an inline or nested table — lets go of it, as on the WinUI
        // control (2026-11-09): Ctrl+C/X take the object (below); Ctrl+Delete/Backspace delete it, as Delete does;
        // Ctrl+←/→ go on by a word from right after an inline object; any other chord runs with nothing selected. The
        // object stayed selected through them: Ctrl+A then Delete removed only the object, and Ctrl+Delete deleted a word
        // at the caret, which may have been far away.
        if (ctrl && (_selectedBlock != null || _selectedInline != null || _selectedInlineTable != null)
            && e.Key != Key.C && !(e.Key == Key.X && !shift) && !formats)
        {
            if (e.Key is Key.Back or Key.Delete) ctrl = false; // the object goes below, as with the plain key
            else
            {
                if (e.Key is Key.Left or Key.Right)
                {
                    if (_selectedInline is { } ci && ci.p.Inlines.Contains(ci.img))
                        _caretPosition = new TextPointer(ci.p, OffsetOfInline(ci.p, ci.img) + 1);
                    else if (_selectedInlineTable is { } ct && ct.host.Inlines.Contains(ct.it))
                        _caretPosition = new TextPointer(ct.host, OffsetOfInline(ct.host, ct.it) + 1);
                    CollapseSelectionToCaret();
                }
                _selectedBlock = null;
                _selectedInline = null;
                _selectedInlineTable = null;
                InvalidateVisual();
            }
        }

        // Block caret in front of an image/table.
        if (_caretBlock != null && !ctrl && !IsReadOnly)
        {
            // Indent/outdent is the "space BEFORE a block" feature, so it belongs to the caret on the
            // block's LEADING side only. From the trailing side the gap opened on the block's far side —
            // press Space to the right of a table and the whitespace appeared in front of it, nowhere
            // near the caret. The trailing side falls through to the dismissal below and types normally.
            if (!_caretBlockAfter)
            {
                // At either end of the range the key changes nothing: no undo step that undoes nothing.
                if (e.Key == Key.Space || (e.Key == Key.Tab && !shift))
                {
                    if (Document != null && _caretBlock.Indent < 600) PushUndo();
                    _caretBlock.Indent = Math.Min(_caretBlock.Indent + 20, 600);
                    ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
                }
                if ((e.Key == Key.Tab && shift) || (e.Key == Key.Back && _caretBlock.Indent > 0))
                {
                    if (Document != null && _caretBlock.Indent > 0) PushUndo();
                    _caretBlock.Indent = Math.Max(0, _caretBlock.Indent - 20);
                    ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
                }
            }
            if ((e.Key == Key.Back || e.Key == Key.Delete) && Document != null)
            {
                PushUndo();
                var blk = _caretBlock; _caretBlock = null;
                MoveCaretToBlockNeighbor(blk, before: true);
                RemoveBlockToGap(blk, placeCaretAtGap: false);
                CollapseSelectionToCaret();
                ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
            }
            if (!shift && e.Key is Key.Left or Key.Up or Key.Right or Key.Down)
            {
                HandleBlockCaretArrow(forward: e.Key is Key.Right or Key.Down,
                                      vertical: e.Key is Key.Up or Key.Down);
                ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
            }
            // Any other key dismisses the block caret and continues normally — landing the text caret at
            // the position the block caret stood for (the end of the paragraph before the block, or the
            // start of the one after it). Without this the caret kept whatever position it held when the
            // block caret was set, so a letter typed with the caret sitting after a table went back into
            // the table's last cell.
            DismissBlockCaret();
        }

        // Any key other than the deletion keys lets go of a picture or table held selected — except Ctrl
        // combos: Ctrl+C/X must still see the selection to copy/cut it.
        if (_selectedInlineTable != null) DropDetachedObjectSelection(); // an edit may have taken it out of the document
        if (e.Key != Key.Back && e.Key != Key.Delete && !ctrl) LetGoOfHeldObject();

        if (TryCellBlockKey(e.Key, shift, ctrl, alt)) { e.Handled = true; return; }

        if (e.Key == Key.Z && ctrl && !shift)
        {
            DoUndo();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Y && ctrl)
        {
            DoRedo();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.A && ctrl)
        {
            SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.C && ctrl)
        {
            _ = CopyAsync();
            e.Handled = true;
            return;
        }

        // !shift so Ctrl+Shift+X reaches the shortcut table (strikethrough) instead of cutting —
        // the Ctrl+Z branch above guards the same way for Ctrl+Shift+Z.
        if (e.Key == Key.X && ctrl && !shift)
        {
            _ = CutAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.V && ctrl)
        {
            // Ctrl+Shift+V: paste as plain text, skipping the rich/HTML/image formats.
            _ = shift ? PastePlainTextAsync() : PasteFromClipboardAsync();
            e.Handled = true;
            return;
        }

        // Command shortcuts (Word-standard) via the central table — a single source shared with the
        // context menu and toolbar hints. Copy/Cut/Paste/SelectAll/Undo are handled above (they need
        // object-selection / plain-paste nuances); this covers formatting + Redo(Ctrl+Shift+Z/Ctrl+Y).
        // Ctrl + arrows/Home/End/Back/Delete (word/doc nav) aren't in the table and fall through below.
        // F3 / Shift+F3: the last search again, forwards / backwards (the find bar need not be open).
        if (e.Key == Key.F3 && !ctrl && !alt) { if (AllowFindReplace && FindAgain(shift)) e.Handled = true; return; }

        if (ctrl && RichEditorShortcuts.TryMatch(ctrl, shift, alt, e.Key, out var sid))
        {
            RunShortcut(sid);
            e.Handled = true;
            return;
        }

        // The keys below go from where the block caret stands, as the plain ones above do. Still set after the caret had moved
        // on, it took the text just selected for the object: no formatting command did anything to it.
        if (ctrl && e.Key is Key.Home or Key.End or Key.Left or Key.Right or Key.Up or Key.Down or Key.PageUp or Key.PageDown
            or Key.Back or Key.Delete or Key.Tab or Key.Enter) DismissBlockCaret();

        // Word-level navigation/deletion and document start/end (Ctrl + arrows/Home/End/Back/Delete).
        if (ctrl && e.Key == Key.Home) { GoToDocEdge(start: true, shift); e.Handled = true; return; }
        if (ctrl && e.Key == Key.End) { GoToDocEdge(start: false, shift); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Left) { WordMove(forward: false, shift); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Right) { WordMove(forward: true, shift); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Back && !IsReadOnly) { WordDelete(forward: false); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Delete && !IsReadOnly) { WordDelete(forward: true); e.Handled = true; return; }

        // PageUp/Down move the caret by ~a viewport height (and the auto-scroll follows). We handle them
        // so the caret moves with the view instead of the ScrollViewer scrolling the caret off-screen.
        if (e.Key == Key.PageUp || e.Key == Key.PageDown)
        {
            MovePage(down: e.Key == Key.PageDown, shift); e.Handled = true; return;
        }

        if (e.Key == Key.Tab)
        {
            // Ctrl+Tab is the tab character in a cell, where Tab goes to the next one (as Word).
            if (ctrl && !shift && _caretPosition.Paragraph is { } cp && FindCell(cp) != null) { PushUndoTyping(); TypeText("\t"); }
            else HandleTab(shift);
            e.Handled = true;
            return;
        }

        // Push state before destructive keys. A plain single-character Backspace/Delete coalesces
        // into one checkpoint per run of the same key (like typing); structural cases — selection
        // delete, paragraph merge, selected block/inline image, Enter — stay one checkpoint each.
        // Backspace at a paragraph's start / Delete at its end, next to a picture or a table: the first press SELECTS it
        // (the blue border), the next one deletes it, as Word and HWP do — one key used to delete a whole table at once
        // (user decision, 2026-11-01). Before the checkpoint below: selecting is not an edit.
        if ((e.Key == Key.Back || e.Key == Key.Delete) && !IsReadOnly && Document != null
            && _selectedBlock == null && _selectedInline == null && _selectedInlineTable == null && _selectionStart == _selectionEnd
            && AdjacentPictureOrTable(e.Key == Key.Back) is { } toSelect)
        {
            _selectedBlock = toSelect;
            _caretBlock = null;
            ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
        }
        if (e.Key == Key.Back || e.Key == Key.Delete || e.Key == Key.Enter)
        {
            if (Document != null)
            {
                // Structural = a selection delete, a selected block/inline image, or Enter: always one
                // checkpoint of its own.
                bool structural = e.Key == Key.Enter
                    || _selectionStart != _selectionEnd
                    || _selectedBlock != null || _selectedInline != null || _selectedInlineTable != null;
                bool plainCharDelete = !structural
                    && _caretPosition.Paragraph != null
                    && (e.Key == Key.Back
                        ? _caretPosition.Offset > 0
                        : _caretPosition.Offset < GetParagraphLength(_caretPosition.Paragraph));
                if (plainCharDelete) PushUndoDeleting(e.Key == Key.Back);
                // Otherwise the caret is at a paragraph edge: only checkpoint when there is actually an
                // adjacent block to merge or remove. Backspace at the very start of the document (or
                // Delete at its end) does nothing, and pushing anyway left a no-op step on the undo
                // stack and flipped IsModified — a freshly loaded document then reported unsaved
                // changes after one stray key press. (WordDelete already guards the same way.)
                // A selection that holds nothing to delete is the same case (SelectionDeleteIsNoOp).
                else if (structural
                    ? !(e.Key != Key.Enter && _selectedBlock == null && _selectedInline == null && _selectedInlineTable == null
                        && SelectionDeleteIsNoOp())
                    : !DeleteAtEdgeIsNoOp(e.Key == Key.Back)) PushUndo();
            }
        }

        // An arrow leaves a selection at that end of it, as everywhere else. It moved on from the caret: past the end, or
        // into the middle of what was selected (round 37).
        if (e.Key is Key.Left or Key.Right && !shift
            && _selectionStart.Paragraph != null && _selectionEnd.Paragraph != null && _selectionStart.CompareTo(_selectionEnd) != 0)
        {
            var edge = (_selectionStart.CompareTo(_selectionEnd) < 0) == (e.Key == Key.Left) ? _selectionStart : _selectionEnd;
            _caretPosition = new TextPointer(edge.Paragraph, edge.Offset) { AtLineEnd = edge.AtLineEnd };
            ApplyCaretSelection(shift: false);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Left)
        {
            // At a paragraph start, step onto an adjacent image/table as a block caret (from its right = "after").
            // Read-only viewers skip the block caret (its handler above is !IsReadOnly) so arrows never trap on it.
            if (!IsReadOnly && !shift && _caretPosition.Offset == 0 && AdjacentBlock(before: true) is { } lb)
            {
                _caretBlock = lb; _caretBlockAfter = true;
                ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
            }
            // Inside a top-level table: ← at the very start of the first cell steps onto the table's
            // "before" caret (symmetric with → entering the first cell from that caret). For a nested
            // table (Parent is a cell, not the document) the block caret doesn't apply, so fall through
            // to MoveCaretLeft, which crosses out via the recursive paragraph order.
            if (!IsReadOnly && !shift && _caretPosition.Offset == 0 && _caretPosition.Paragraph != null
                && FindCell(_caretPosition.Paragraph) is { } lc && lc.tb.Parent is FlowDocument
                && ReferenceEquals(lc.tb.LogicalCells().First().cell.Para, _caretPosition.Paragraph))
            {
                _caretBlock = lc.tb; _caretBlockAfter = false;
                ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
            }
            MoveCaretLeft();
            ApplyCaretSelection(shift);
            e.Handled = true;
            return;
        }
        else if (e.Key == Key.Right)
        {
            if (!IsReadOnly && !shift && _caretPosition.Offset >= GetParagraphLength(_caretPosition.Paragraph) && AdjacentBlock(before: false) is { } rb)
            {
                _caretBlock = rb; _caretBlockAfter = false;
                ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
            }
            // Inside a top-level table: → at the very end of the last cell steps onto the table's "after"
            // caret. A nested table falls through to MoveCaretRight (crosses out via paragraph order).
            if (!IsReadOnly && !shift && _caretPosition.Paragraph != null
                && _caretPosition.Offset >= GetParagraphLength(_caretPosition.Paragraph)
                && FindCell(_caretPosition.Paragraph) is { } rc && rc.tb.Parent is FlowDocument
                && ReferenceEquals(LastParaOf(rc.tb.LogicalCells().Last().cell), _caretPosition.Paragraph))
            {
                _caretBlock = rc.tb; _caretBlockAfter = true;
                ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
            }
            MoveCaretRight();
            ApplyCaretSelection(shift);
            e.Handled = true;
            return;
        }
        else if (e.Key is Key.Up or Key.Down)
        {
            MoveByLine(down: e.Key == Key.Down, shift);
            e.Handled = true;
            return;
        }
        else if ((e.Key == Key.Back || e.Key == Key.Delete) && _selectedInline is { } selInl && Document != null)
        {
            // A selected inline image deletes as a unit (state was pushed above), pulling back a caret after it.
            RemoveInlineCharacter(selInl.p, selInl.img);
            _selectedInline = null;
            InvalidateMeasure();
            ResetCaretBlink(); e.Handled = true;
            return;
        }
        else if ((e.Key == Key.Back || e.Key == Key.Delete) && (_selectedInlineTable != null || _selectedBlock is TableBlock)
                 && Document != null && RemoveSelectedTableObject())
        {
            // A table selected as an object deletes as a unit (state was pushed above); the caret goes where it was.
            e.Handled = true;
            return;
        }
        else if ((e.Key == Key.Back || e.Key == Key.Delete) && _selectedBlock != null && Document != null)
        {
            // A block image/table is selected -> delete it (from the document or its enclosing cell).
            RemoveBlockToGap(_selectedBlock);
            ResetCaretBlink(); e.Handled = true;
            return;
        }
        else if (e.Key == Key.Back)
        {
            if (_selectionStart != _selectionEnd) DeleteSelectionCore(); // a cell block, all of a table's too, is emptied (HWP)
            else if (_caretPosition.Offset > 0 && _caretPosition.Paragraph is { } bp)
            {
                int nb = PrevCharBoundary(BuildPlain(bp), _caretPosition.Offset);
                DeleteLocalText(bp, nb, _caretPosition.Offset - nb);
                _caretPosition.Offset = nb;
            }
            else if (_caretPosition.Paragraph?.Parent is FlowDocument && Document != null)
            {
                int idx = Document.Blocks.IndexOf(_caretPosition.Paragraph);
                var prevBlock = idx > 0 ? Document.Blocks[idx - 1] : null;
                if (prevBlock is DividerBlock) // a picture or table is selected first (AdjacentPictureOrTable)
                {
                    // Caret at start of paragraph, previous block is an image/table/divider -> delete it.
                    Document.Blocks.RemoveAt(idx - 1);
                }
                // A blank line above goes whole. Read into it, a heading, a list item or a centred line became a plain one.
                else if (prevBlock is Paragraph blank && GetParagraphLength(blank) == 0 && GetParagraphLength(_caretPosition.Paragraph) > 0)
                    Document.Blocks.RemoveAt(idx - 1);
                else if (prevBlock is Paragraph prev)
                {
                    int prevLen = GetParagraphLength(prev);
                    foreach (var inline in _caretPosition.Paragraph.Inlines)
                    {
                        inline.Parent = prev;
                        prev.Inlines.Add(inline);
                    }
                    Document.Blocks.Remove(_caretPosition.Paragraph);
                    _caretPosition.Paragraph = prev;
                    _caretPosition.Offset = prevLen;
                    TextRange.CoalesceRuns(prev); // the joined boundary runs may share formatting
                }
            }
            else if (_caretPosition.Paragraph?.Parent is TableCell btc && Document != null)
            {
                // P3: Backspace at the start of a cell's non-first paragraph merges it into the previous
                // paragraph within the same cell (cells host sibling paragraphs now). If the block above is
                // an image/table/divider, delete that block instead (mirrors the top-level branch — and is
                // the way to remove a nested table). The first paragraph of a cell is a no-op (← leaves it).
                int bi = btc.Blocks.IndexOf(_caretPosition.Paragraph);
                if (bi > 0 && btc.Blocks[bi - 1] is Paragraph cblank && GetParagraphLength(cblank) == 0 && GetParagraphLength(_caretPosition.Paragraph) > 0)
                {
                    btc.Blocks.RemoveAt(bi - 1); // as in the body
                    InvalidateMeasure();
                }
                else if (bi > 0 && btc.Blocks[bi - 1] is Paragraph cprev)
                {
                    int prevLen = GetParagraphLength(cprev);
                    foreach (var inline in _caretPosition.Paragraph.Inlines) { inline.Parent = cprev; cprev.Inlines.Add(inline); }
                    btc.Blocks.Remove(_caretPosition.Paragraph);
                    _caretPosition.Paragraph = cprev;
                    _caretPosition.Offset = prevLen;
                    TextRange.CoalesceRuns(cprev);
                    InvalidateMeasure(); // the cell shrank a paragraph -> row height reflows
                }
                else if (bi > 0 && btc.Blocks[bi - 1] is DividerBlock)
                {
                    btc.Blocks.RemoveAt(bi - 1);
                    UpdateParents(Document);
                    InvalidateMeasure();
                }
            }
            _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
            _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
            ResetCaretBlink(); e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            if (_selectionStart != _selectionEnd) DeleteSelectionCore(); // a cell block, all of a table's too, is emptied (HWP)
            else if (_caretPosition.Paragraph is { } dp && _caretPosition.Offset < GetParagraphLength(dp))
                DeleteLocalText(dp, _caretPosition.Offset,
                    NextCharBoundary(BuildPlain(dp), _caretPosition.Offset) - _caretPosition.Offset);
            else if (_caretPosition.Paragraph?.Parent is FlowDocument && Document != null)
            {
                int idx = Document.Blocks.IndexOf(_caretPosition.Paragraph);
                var nextBlock = (idx >= 0 && idx + 1 < Document.Blocks.Count) ? Document.Blocks[idx + 1] : null;
                if (nextBlock is DividerBlock)
                {
                    // Caret at end of paragraph, next block is an image/table/divider -> delete it.
                    Document.Blocks.RemoveAt(idx + 1);
                }
                else if (nextBlock is Paragraph below && GetParagraphLength(_caretPosition.Paragraph) == 0 && GetParagraphLength(below) > 0)
                {
                    Document.Blocks.RemoveAt(idx); // the blank line goes, as with Backspace
                    _caretPosition = new TextPointer(below, 0);
                }
                else if (nextBlock is Paragraph next)
                {
                    foreach (var inline in next.Inlines)
                    {
                        inline.Parent = _caretPosition.Paragraph;
                        _caretPosition.Paragraph.Inlines.Add(inline);
                    }
                    Document.Blocks.Remove(next);
                    TextRange.CoalesceRuns(_caretPosition.Paragraph); // joined boundary runs may share formatting
                }
            }
            else if (_caretPosition.Paragraph?.Parent is TableCell dtc && Document != null)
            {
                // P3: Delete at the end of a cell's non-last paragraph merges the next paragraph (within
                // the same cell) into it. If the block below is an image/table/divider, delete that block
                // instead (mirrors the top-level branch). The last paragraph of a cell is a no-op.
                int di = dtc.Blocks.IndexOf(_caretPosition.Paragraph);
                if (di >= 0 && di + 1 < dtc.Blocks.Count && dtc.Blocks[di + 1] is Paragraph cbelow
                    && GetParagraphLength(_caretPosition.Paragraph) == 0 && GetParagraphLength(cbelow) > 0)
                {
                    dtc.Blocks.RemoveAt(di); // as in the body
                    _caretPosition = new TextPointer(cbelow, 0);
                    InvalidateMeasure();
                }
                else if (di >= 0 && di + 1 < dtc.Blocks.Count && dtc.Blocks[di + 1] is Paragraph cnext)
                {
                    foreach (var inline in cnext.Inlines) { inline.Parent = _caretPosition.Paragraph; _caretPosition.Paragraph.Inlines.Add(inline); }
                    dtc.Blocks.Remove(cnext);
                    TextRange.CoalesceRuns(_caretPosition.Paragraph);
                    InvalidateMeasure();
                }
                else if (di >= 0 && di + 1 < dtc.Blocks.Count && dtc.Blocks[di + 1] is DividerBlock)
                {
                    dtc.Blocks.RemoveAt(di + 1);
                    UpdateParents(Document);
                    InvalidateMeasure();
                }
            }
            _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
            _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
            ResetCaretBlink(); e.Handled = true;
        }
        else if (e.Key == Key.Home)
        {
            MoveToVisualLineEdge(toEnd: false, shift);
            e.Handled = true; return;
        }
        else if (e.Key == Key.End)
        {
            MoveToVisualLineEdge(toEnd: true, shift);
            e.Handled = true; return;
        }
        else if (e.Key == Key.Enter)
        {
            if (_caretPosition.Paragraph != null)
            {
                // Shift+Enter: soft line break — a \n inside the paragraph (the model already
                // renders multi-line paragraphs) instead of a paragraph split.
                if (shift)
                {
                    TypeText("\n"); // typed like any character: it takes a format picked and not typed yet
                    ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
                }
                var p = _caretPosition.Paragraph;
                // Enter splits the paragraph at the caret into a new paragraph. On an empty list item it
                // exits the list instead. A table cell now hosts sibling paragraphs (P3), so a cell
                // paragraph splits within the cell's block list — the table grows to fit (InvalidateMeasure).
                bool topLevel = p?.Parent is FlowDocument;
                bool inCell = p?.Parent is TableCell;
                if (Document != null && (topLevel || inCell))
                {
                    // The checkpoint was already taken above (Enter is always "structural"). Pushing a
                    // second one here cloned the same unchanged document twice, so one Enter cost two
                    // undo steps — the first Ctrl+Z appeared to do nothing.
                    if (_selectionStart != _selectionEnd) DeleteSelectionCore();
                    p = _caretPosition.Paragraph!;
                    // Auto-link a trailing URL token before the split, so the link lands in the left paragraph.
                    if (AutoLinkOnType) TryAutoLink(p, _caretPosition.Offset);
                    if (p.ListType != ListKind.None && GetParagraphLength(p) == 0)
                        p.ListType = ListKind.None; // empty list item -> leave the list, stay put
                    else
                        SplitParagraphAtCaret();
                    UpdateParents(Document);
                    if (inCell) InvalidateMeasure(); // a taller cell reflows the table's row height
                    ResetCaretBlink(); InvalidateVisual(); e.Handled = true; return;
                }
                TryInsertTextCore(_caretPosition.Paragraph, "\n", _caretPosition.Offset);
                _caretPosition.Offset++;
                _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
                _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
                ResetCaretBlink(); e.Handled = true; return;
            }
        }
    }

    private void OnTextInputMethodClientRequested(object? sender, Avalonia.Input.TextInput.TextInputMethodClientRequestedEventArgs e)
    {
        // Don't advertise an input-method client in ReadOnly mode — a viewer never composes text.
        e.Client = IsReadOnly ? null : _imClient;
    }

    // Caret position in this control's coordinate space, used to place the IME candidate window.
    // _lastCaretPoint is document-space; the IME needs view (control) coordinates, so map here.
    private Rect GetCaretRectangle()
    {
        var p = MapCaretToView(_lastCaretPoint);
        return new Rect(p.X, p.Y, 1, _lastCaretHeight);
    }

    private Rect _toldCaret;

    // After each frame, which is what finds the caret's place: told as the caret moved, the input method read the place before.
    private void TellInputMethod()
    {
        if (GetCaretRectangle() is var at && at == _toldCaret) return;
        _toldCaret = at;
        _imClient.NotifyCaretChanged();
    }

    // Caret bar height from the font size at the caret (not the line height), so the caret stays
    // glyph-sized and baseline-anchored next to tall inline content. 1.4 ≈ line height per em.
    // The size is the one the text is DRAWN at (DrawnRunSize) — a heading's is on its runs (HeadingStyle); with
    // no run, the preset the first typed character will get.
    private double CaretTextHeight(Paragraph p, int offset) => Math.Ceiling(PtToPx(TypedSizeAt(p, offset)) * 1.4);

    // The size (pt) text typed at an offset is drawn at.
    private double TypedSizeAt(Paragraph p, int offset)
    {
        bool heading = p.HeadingLevel is >= 1 and <= 6;
        double headingSize = heading ? HeadingFontSize(p.HeadingLevel) : 0;
        // The run the text typed here takes its format from (TypingSource) — beside an image the raw lookup
        // found no run and fell back to the default size.
        var run = TypingSource(p, offset).Run;
        return run != null ? DrawnRunSize(run, DefaultFontSize)
                           : heading ? headingSize : DefaultFontSize;
    }

    // Vertical offset of the glyph-sized caret within its (possibly taller) line box. An atomic object
    // inline (inline image or inline table) makes the line tall with the smaller text run sitting on the
    // baseline near the bottom, so the caret bottom-aligns there. Otherwise Avalonia centers the text in a
    // line box expanded by a line-spacing/height override (extra leading split half above / half below),
    // so the caret centers too.
    internal static double CaretYInLine(Paragraph p, double lineHeight, double caretHeight)
    {
        double extra = Math.Max(0, lineHeight - caretHeight);
        foreach (var inl in p.Inlines) if (inl is not Run) return extra;
        return extra / 2;
    }

    internal void PlaceCaretAt(Paragraph p, int offset)
    {
        int clamped = Math.Clamp(offset, 0, GetParagraphLength(p));
        _caretPosition = new TextPointer(p, clamped);
        _selectionStart = new TextPointer(p, clamped);
        _selectionEnd = new TextPointer(p, clamped);
    }

    internal void SetPreedit(string? text)
    {
        bool had = !string.IsNullOrEmpty(_preeditText);
        _preeditText = text;
        if (had || !string.IsNullOrEmpty(text))
        {
            // Composition changes the caret paragraph's height but never its model content, so nothing
            // else invalidates the geometry cached around it: the table layout is keyed on the table and
            // reused whole on a "trusted" pass, and a host paragraph's signature can't see the preedit.
            // Evict the enclosing chain so the row re-measures — a nested cell has to push its host row
            // too, and an inline table has to re-shape the paragraph line it sits in.
            if (_caretPosition.Paragraph is { } cp && FindCell(cp)?.tb is { } t) InvalidateTableChain(t);
            InvalidateMeasure(); // the row grew/shrank -> the scroll extent follows
        }
        InvalidateVisual();
    }

    private sealed class RtbInputMethodClient : Avalonia.Input.TextInput.TextInputMethodClient
    {
        private readonly RichEditor _owner;
        public RtbInputMethodClient(RichEditor owner) => _owner = owner;

        public override Visual TextViewVisual => _owner;
        public override bool SupportsPreedit => true;
        public override bool SupportsSurroundingText => false;
        public override string SurroundingText => string.Empty;
        public override Rect CursorRectangle => _owner.GetCaretRectangle();
        public override Avalonia.Input.TextInput.TextSelection Selection { get; set; }

        public override void SetPreeditText(string? preeditText) => _owner.SetPreedit(preeditText);

        public void NotifyCaretChanged()
        {
            RaiseCursorRectangleChanged();
        }
    }

    // Places the text caret at the end of the paragraph before `blk` (before=true) or the start of the
    // paragraph after it (before=false), skipping non-paragraph blocks. Used when leaving a block caret.
    private void MoveCaretToBlockNeighbor(Block blk, bool before)
    {
        if (Document == null) return;
        int idx = Document.Blocks.IndexOf(blk);
        if (idx < 0) return;
        Paragraph? target = null;
        if (before) { for (int i = idx - 1; i >= 0 && target == null; i--) target = Document.Blocks[i] as Paragraph; }
        else { for (int i = idx + 1; i < Document.Blocks.Count && target == null; i++) target = Document.Blocks[i] as Paragraph; }
        if (target == null) foreach (var b in Document.Blocks) { if (b is Paragraph pp) { target = pp; break; } }
        if (target == null) return;
        int off = before ? GetParagraphLength(target) : 0;
        _caretPosition = new TextPointer(target, off);
        _selectionStart = new TextPointer(target, off);
        _selectionEnd = new TextPointer(target, off);
    }

    // The block caret stands for the end of the paragraph before the block, or the start of the one after it: whatever is
    // typed, pasted or inserted goes there. Only typing did; the rest went where the text caret had been before — in the
    // table's last cell, as a rule (round 37).
    private void DismissBlockCaret()
    {
        if (_caretBlock is not { } dismissed) return;
        _caretBlock = null;
        MoveCaretToBlockNeighbor(dismissed, before: !_caretBlockAfter);
        // No frame has drawn the text caret there yet, and ↑ and ↓ go from where it was drawn last.
        if (_caretPosition.Paragraph is { } p && TopOfBlock(p) is { } top)
        {
            var at = CaretLineLayout(p).HitTestTextPosition(_caretPosition.Offset);
            _lastCaretPoint = new Point(ParaLeft(p) + at.X, top + at.Y);
        }
        InvalidateVisual();
    }

    // The picture or table held selected is let go of, for what works on the text. A picture leaves the caret where it is;
    // right after an inline table is where the caret goes, as on the WinUI control (a letter is typed after it).
    private void LetGoOfHeldObject()
    {
        if (!HasBlockSelection) return;
        DropDetachedObjectSelection();
        if (_selectedInlineTable is { } held)
        {
            _caretPosition = new TextPointer(held.host, OffsetOfInline(held.host, held.it) + 1);
            CollapseSelectionToCaret();
        }
        _selectedBlock = null;
        _selectedInline = null;
        _selectedInlineTable = null;
        InvalidateVisual();
    }

    private void SetCaretCollapsed(Paragraph p, int off)
    {
        _caretPosition = new TextPointer(p, off);
        _selectionStart = new TextPointer(p, off);
        _selectionEnd = new TextPointer(p, off);
    }

    // Steps a block caret. Horizontal (←/→) walks through the block: before -> (table cells |
    // image after) -> after -> next text, and the reverse. Vertical (↑/↓) enters a TABLE's nearest row,
    // matching ↑/↓ arriving from an adjacent paragraph — otherwise ↓ would enter the table from the
    // paragraph above but skip it from the caret sitting right against it. An IMAGE has no text to
    // enter, so vertical still treats it as one opaque unit and steps to the neighbouring paragraph.
    private void HandleBlockCaretArrow(bool forward, bool vertical = false)
    {
        var blk = _caretBlock!;
        // ↓ from the "before" side / ↑ from the "after" side steps into the table's near row.
        if (vertical && blk is TableBlock vtb && forward != _caretBlockAfter
            && TryEnterTableRow(vtb, firstRow: forward))
            return;
        if (forward)
        {
            if (!_caretBlockAfter && !vertical)
            {
                if (blk is TableBlock tb && tb.LogicalCells().Any())
                { _caretBlock = null; var c = tb.LogicalCells().First().cell.Para; SetCaretCollapsed(c, 0); }
                else _caretBlockAfter = true; // image: before -> after
            }
            else { _caretBlock = null; MoveCaretToBlockNeighbor(blk, before: false); }
        }
        else
        {
            if (_caretBlockAfter && !vertical)
            {
                if (blk is TableBlock tb && tb.LogicalCells().Any())
                { _caretBlock = null; var c = LastParaOf(tb.LogicalCells().Last().cell); SetCaretCollapsed(c, GetParagraphLength(c)); }
                else _caretBlockAfter = false; // image: after -> before
            }
            else { _caretBlock = null; MoveCaretToBlockNeighbor(blk, before: true); }
        }
    }

    // True when the text caret currently sits inside a cell of the given block (a table).
    private bool CaretInBlock(Block b) => b is TableBlock tb && _caretPosition.Paragraph != null && IsCellOf(tb, _caretPosition.Paragraph);

    // True when a plain Backspace/Delete at the caret would change nothing: the caret sits at the
    // paragraph edge (offset 0 for Backspace, end for Delete) and the paragraph is the first/last block
    // of its own container, so there is no neighbour to merge with or remove. Both edit branches work
    // within the paragraph's container (the document's blocks, or the enclosing cell's), so the same
    // test covers a caret in a cell.
    // The picture or table right before the caret (Backspace at a paragraph's start) or after it (Delete at its end), in
    // the caret paragraph's own block list — the document or a cell. Null anywhere else.
    private Block? AdjacentPictureOrTable(bool backspace)
    {
        var p = _caretPosition.Paragraph;
        if (p == null) return null;
        if (backspace ? _caretPosition.Offset != 0 : _caretPosition.Offset < GetParagraphLength(p)) return null;
        System.Collections.Generic.IList<Block>? container = p.Parent switch
        {
            FlowDocument d => d.Blocks,
            TableCell tc => tc.Blocks,
            _ => null
        };
        if (container == null) return null;
        int i = container.IndexOf(p) + (backspace ? -1 : 1);
        return i >= 0 && i < container.Count && container[i] is ImageBlock or TableBlock ? container[i] : null;
    }

    private bool DeleteAtEdgeIsNoOp(bool backspace)
    {
        var p = _caretPosition.Paragraph;
        if (p == null) return true;
        System.Collections.Generic.IList<Block>? container = p.Parent switch
        {
            FlowDocument d => d.Blocks,
            TableCell tc => tc.Blocks,
            _ => null
        };
        if (container == null) return true;
        int i = container.IndexOf(p);
        if (i < 0) return true;
        return backspace ? i == 0 : i == container.Count - 1;
    }

    // The image/table block immediately before/after the caret's top-level paragraph, or null.
    private Block? AdjacentBlock(bool before)
    {
        if (Document == null || _caretPosition.Paragraph == null) return null;
        int idx = Document.Blocks.IndexOf(_caretPosition.Paragraph);
        if (idx < 0) return null;
        int j = before ? idx - 1 : idx + 1;
        if (j < 0 || j >= Document.Blocks.Count) return null;
        var b = Document.Blocks[j];
        return (b is ImageBlock || b is TableBlock) ? b : null;
    }

    // The caret paragraph's TextLayout at the SAME wrap width the renderer uses — cell-aware (a cell wraps
    // at its column width minus padding, a top-level paragraph at the content width minus indents).
    private Avalonia.Media.TextFormatting.TextLayout CaretLineLayout(Paragraph p)
    {
        if (FindCell(p) is { } loc)
        {
            var tb = loc.tb;
            var tl = LayoutTable(tb, 10 + tb.Indent, 0); // width (ColX) is top-independent
            var (cs, _) = tb.SpanOf(loc.r, loc.c);
            double cellWidth = tl.ColX[Math.Min(loc.c + cs, tb.Columns)] - tl.ColX[loc.c];
            // Minus the list/indent gutter too — the cell render/hit-test walks wrap at this width.
            return BuildTextLayout(p, Math.Max(10, cellWidth - 10 - CellParaLeft(p)));
        }
        return BuildTextLayout(p, Math.Max(10, ContentLayoutWidth - 20 - ParaLeft(p) - p.MarginRight));
    }

    // Home/End: move to the start/end of the caret's current VISUAL (wrapped) line, found from the
    // layout's line metrics rather than a far-right hit-test — which on a wrapped line returns the NEXT
    // line's leading position (trailing), overshooting onto the following line. For End the trailing
    // whitespace that caused the wrap is trimmed so the caret stays at the visible end of THIS line.
    private void MoveToVisualLineEdge(bool toEnd, bool shift)
    {
        var p = _caretPosition.Paragraph;
        if (p != null)
        {
            var layout = CaretLineLayout(p);
            string plain = BuildPlain(p);
            int len = plain.Length;
            int off = Math.Clamp(_caretPosition.Offset, 0, len);
            bool atEnd = false;
            // Which visual line the caret is ON. At a wrap boundary that depends on affinity: with it
            // set the caret is at the END of the earlier line, and asking about `off` would answer with
            // the next one — so End would jump a line down instead of staying put.
            double caretY = CaretRectIn(layout, p, off, off, _caretPosition.AtLineEnd).Y;
            int target = toEnd ? len : 0;
            var lines = layout.TextLines;
            for (int i = 0; i < lines.Count; i++)
            {
                int s = lines[i].FirstTextSourceIndex;
                double nextY = i + 1 < lines.Count
                    ? layout.HitTestTextPosition(lines[i + 1].FirstTextSourceIndex).Y
                    : double.PositiveInfinity;
                if (caretY + 0.5 < nextY) // caretY belongs to line i
                {
                    if (!toEnd) target = s;
                    else
                    {
                        int e = Math.Min(s + lines[i].Length, len);
                        // Only a WRAP leaves its spaces hanging past the line. Trimmed from a line that ends of itself, End
                        // stopped before a space just typed, and the next word was typed against the last (round 37).
                        if (e > s && plain[e - 1] == '\n') e--;
                        else if (i + 1 < lines.Count) while (e > s && char.IsWhiteSpace(plain[e - 1])) e--;
                        target = e;
                        // A line that wraps with no whitespace to trim (a long unbroken word) ends ON the
                        // boundary offset, which is also the next line's first offset. Without affinity the
                        // caret is then drawn at the START OF THE NEXT LINE — measured: pressing End moved
                        // it from y=116 to y=131 and back to x=10, the left margin.
                        atEnd = i + 1 < lines.Count && target == lines[i + 1].FirstTextSourceIndex;
                    }
                    break;
                }
            }
            _caretPosition = new TextPointer(p, Math.Clamp(target, 0, len)) { AtLineEnd = atEnd };
        }
        ApplyCaretSelection(shift);
    }

    // Tries to move the caret up/down by ONE visual (wrapped) line within its current paragraph (a cell
    // or a top-level paragraph), keeping the caret's current X. Returns false when the caret is already
    // on the paragraph's first (up) / last (down) visual line — the caller then crosses to an adjacent
    // cell / paragraph or leaves the table. This makes ↑/↓ navigate a multi-line cell's own lines first
    // (the old fixed ±20/30 px step skipped lines shorter than the step and jumped straight to another
    // cell), matching Word/Excel.
    private bool TryMoveCaretByLineWithinParagraph(bool down)
    {
        var p = _caretPosition.Paragraph;
        if (p == null) return false;
        var layout = CaretLineLayout(p);
        var lines = layout.TextLines;
        if (lines.Count <= 1) return false; // single visual line: nothing to move within
        int len = BuildPlain(p).Length;
        int off = Math.Clamp(_caretPosition.Offset, 0, len);
        var cur = CaretRectIn(layout, p, off, off, _caretPosition.AtLineEnd);
        // The caret's current visual line = first line whose following line starts below the caret.
        int li = lines.Count - 1;
        for (int i = 0; i < lines.Count; i++)
        {
            double nextY = i + 1 < lines.Count
                ? layout.HitTestTextPosition(lines[i + 1].FirstTextSourceIndex).Y
                : double.PositiveInfinity;
            if (cur.Y + 0.5 < nextY) { li = i; break; }
        }
        int targetLine = down ? li + 1 : li - 1;
        if (targetLine < 0 || targetLine >= lines.Count) return false; // already on the first/last line
        double targetY = layout.HitTestTextPosition(lines[targetLine].FirstTextSourceIndex).Y;
        var hit = CaretHit(layout, new Point(cur.X, targetY + 1), p); // same X, one line over
        int idx = hit.TextPosition + (hit.IsTrailing ? 1 : 0);
        // Hit-testing at (or past) the right edge of a wrapped line answers with the NEXT line's first
        // offset — the same boundary ambiguity the End key meets, arriving from the hit-test side. Moving
        // up from the end of a mid-word wrap therefore landed one character INTO the line it started on
        // and drew the caret exactly where it already was (measured: idx 337, y 116.3 -> 116.3).
        // Clamp into the line actually moved to, and mark the affinity so it is drawn at that line's end.
        int nextStart = targetLine + 1 < lines.Count ? lines[targetLine + 1].FirstTextSourceIndex : int.MaxValue;
        bool landedAtLineEnd = idx >= nextStart;
        if (landedAtLineEnd) (idx, landedAtLineEnd) = EndOfLineBefore(p, nextStart);
        _caretPosition = new TextPointer(p, Math.Clamp(idx, 0, len)) { AtLineEnd = landedAtLineEnd };
        return true;
    }

    // ↑ and ↓: one line, in the caret's paragraph or out of it.
    private void MoveByLine(bool down, bool shift)
    {
        if (down) LineDown(shift); else LineUp(shift);
    }

    private void LineUp(bool shift)
    {
        // First navigate the current paragraph/cell's own visual lines; only cross out when already
        // on its top line.
        if (TryMoveCaretByLineWithinParagraph(down: false))
        {
            ApplyCaretSelection(shift); return;
        }
        // P3: in a multi-paragraph cell, ↑ from a non-first paragraph steps into the paragraph above
        // within the same cell (block-aware hit-test lands there) before any "leave the cell" logic.
        if (_caretPosition.Paragraph?.Parent is TableCell ucell && !ReferenceEquals(ucell.Para, _caretPosition.Paragraph))
        {
            double tyc = Math.Max(0, _lastCaretPoint.Y - 2); // a caret's height up went past a line of smaller text
            CrossVertically(tyc, down: false, shift);
            ApplyCaretSelection(shift); return;
        }
        // HWP: ↑ out of the first row lands in the paragraph BEFORE the table, not on a block caret
        // beside it. (The block caret is still reachable with ←/→ and by clicking the outer border.)
        // A nested table's first row falls through to a geometric step into the row/cell above.
        if (!shift && _caretPosition.Paragraph != null && FindCell(_caretPosition.Paragraph) is { } fc && fc.r == 0
            && fc.tb.Parent is FlowDocument)
        {
            _caretBlock = null;
            MoveCaretToBlockNeighbor(fc.tb, before: true);
            ApplyCaretSelection(shift); InvalidateVisual(); return;
        }
        // In a (possibly tall) cell, step just above the cell's top edge so the move always clears
        // it into the row above; outside a cell, a small fixed step is enough.
        double ty = CaretCellRect() is { } upCell ? upCell.Top - 2 : Math.Max(0, _lastCaretPoint.Y - 20);
        if (CrossVertically(ty, down: false, shift)) ApplyCaretSelection(shift);
        else ResetCaretBlink();
        InvalidateVisual();
    }

    private void LineDown(bool shift)
    {
        // First navigate the current paragraph/cell's own visual lines; only cross out when already
        // on its bottom line.
        if (TryMoveCaretByLineWithinParagraph(down: true))
        {
            ApplyCaretSelection(shift); return;
        }
        // P3: in a multi-paragraph cell, ↓ from a non-last paragraph steps into the paragraph below
        // within the same cell before any "leave the cell" logic.
        if (_caretPosition.Paragraph?.Parent is TableCell dcell && !ReferenceEquals(LastParaOf(dcell), _caretPosition.Paragraph))
        {
            double tyc = _lastCaretPoint.Y + Math.Max(8, _lastCaretHeight) + 2;
            CrossVertically(tyc, down: true, shift);
            ApplyCaretSelection(shift); return;
        }
        // HWP: ↓ out of the last row lands in the paragraph AFTER the table, not on a block caret
        // beside it. A nested table's last row falls through to a geometric step into the row below.
        if (!shift && _caretPosition.Paragraph != null && FindCell(_caretPosition.Paragraph) is { } fc
            && fc.tb.Parent is FlowDocument
            && fc.r + fc.tb.SpanOf(fc.r, fc.c).rs - 1 >= fc.tb.Rows - 1)
        {
            _caretBlock = null;
            MoveCaretToBlockNeighbor(fc.tb, before: false);
            ApplyCaretSelection(shift); InvalidateVisual(); return;
        }
        // In a (possibly tall) cell, step just below the cell's bottom edge so the move always
        // clears it into the row below; outside a cell, just inside the next block's top (a fixed
        // step fell short once line spacing made the bottom line taller).
        double ty = CaretCellRect() is { } dnCell ? dnCell.Bottom + 2
            : _caretPosition.Paragraph is { } dnPara && NextBlockTop(dnPara) is { } nextTop ? nextTop + 2
            : _lastCaretPoint.Y + 30;
        if (CrossVertically(ty, down: true, shift)) ApplyCaretSelection(shift);
        else ResetCaretBlink();
        InvalidateVisual();
    }

    // ↑/↓ out of the caret's paragraph, keeping its x: to the first place above or below it, looking from `y` on. One
    // look was not enough: under a wide space, in a line taller than the step, or (extending a selection) just past a
    // table or picture, the paragraph nearest to `y` is still the caret's own, and the key did nothing (round 37).
    // False when the caret became a block caret, which moves no text caret. At the document's end the caret stays on
    // its line.
    private bool CrossVertically(double y, bool down, bool shift)
    {
        var from = _caretPosition;
        // Down to the end of the document: pages of a picture taller than the paper are less high than it.
        double x = _lastCaretPoint.X, last = down ? Math.Max(y, BlockMapUsable(ContentLayoutWidth) ? _blockStarts![^1] : Bounds.Height) : 0;
        // The line next to it, whatever its height: a fixed step up went past a line of small text.
        if (LineBeside(from.Paragraph, down, past: b => b is DividerBlock || (b is ImageBlock && (shift || IsReadOnly || b.Parent is TableCell))) is { } beside)
        {
            _caretPosition = beside;
            return true;
        }
        // A file may state any height: 8 px at a time, a margin of 1e8 took a minute and one of 1e300 never ended. Only past
        // what a line may take: from the first look on, in a long document, they went past lines.
        double far = Math.Max(8, Math.Abs(last - y) / 2000);
        int looks = 0;
        for (double at = y; ; at += (down ? 1 : -1) * (++looks < 250 ? 8 : far))
        {
            if (!shift && BlockAtY(at) is { } b && !CaretInBlock(b))
            {
                // HWP: arriving at a table steps INTO its nearest row (the column under the caret's x) rather than parking
                // on the block caret beside it — from which a second ↓ then skipped the whole table. An image has no text
                // to enter, so it keeps the block caret (editable mode only).
                if (b is TableBlock tb && TryEnterTableRow(tb, firstRow: down)) return true;
                if (!IsReadOnly) { _caretBlock = b; _caretBlockAfter = !down; return false; }
            }
            var hit = NearestPosition(new Point(x, at));
            if (hit.Paragraph != null && !ReferenceEquals(hit.Paragraph, from.Paragraph)
                && (down ? hit.CompareTo(from) > 0 : hit.CompareTo(from) < 0))
            {
                // The nearest line to the margin over a table, or under it, is the table's: stepped into just the same.
                if (shift || FindTopLevelBlock(hit.Paragraph) is not TableBlock near || CaretInBlock(near) || !TryEnterTableRow(near, firstRow: down)) _caretPosition = hit;
                return true;
            }
            if (down ? at >= last : at <= last) break;
        }
        _caretPosition = NearestPosition(new Point(x, y));
        return true;
    }

    // The caret's column on the near line of the paragraph next to `p` in its own block list — past the blocks `past` says
    // hold no caret. Null when something else is next, or nothing, and for a paragraph with an inline table, whose cells
    // the point decides between.
    private TextPointer? LineBeside(Paragraph? p, bool down, Func<Block, bool> past)
    {
        if (p == null || BlockListOf(p) is not { } blocks) return null;
        int i = blocks.IndexOf(p);
        if (i < 0) return null;
        for (i += down ? 1 : -1; i >= 0 && i < blocks.Count && past(blocks[i]); i += down ? 1 : -1) { }
        return i >= 0 && i < blocks.Count && blocks[i] is Paragraph q && !q.Inlines.Any(x => x is InlineTable) ? AtCaretColumn(q, firstLine: down) : null;
    }

    // The place on `q`'s first or last visual line nearest the caret's column.
    private TextPointer? AtCaretColumn(Paragraph q, bool firstLine)
    {
        if (q.Parent is not TableCell) return AtCaretColumn(q, ParaLeft(q), ParagraphWrapWidth(q, ContentLayoutWidth), firstLine);
        return ReferenceEquals(q.Parent, _caretPosition.Paragraph?.Parent) && CaretCellRect() is { } cell ? AtCaretColumn(q, cell, firstLine) : null;
    }

    // In a cell: a table in that line, at the caret's column, is stepped into.
    private TextPointer AtCaretColumn(Paragraph q, Rect cell, bool firstLine)
    {
        double left = cell.X + CellInset + CellParaLeft(q), width = Math.Max(10, cell.Width - 2 * CellInset - CellParaLeft(q));
        var layout = BuildTextLayout(q, width);
        return InlineTableBoxAtPoint(q, layout, left, 0, new Point(_lastCaretPoint.X, MiddleOfLine(layout, firstLine))) is var (inline, box)
            ? NearLineOf(inline.Table, box, firstLine) : AtCaretColumn(q, left, width, firstLine);
    }

    private TextPointer AtCaretColumn(Paragraph q, double left, double width, bool firstLine)
    {
        var layout = BuildTextLayout(q, width);
        var (index, atEnd) = HitTestLogicalIndex(q, width, layout, new Point(_lastCaretPoint.X - left, MiddleOfLine(layout, firstLine)));
        return new TextPointer(q, index) { AtLineEnd = atEnd };
    }

    // The height of the middle of a layout's first line, or of its last.
    private static double MiddleOfLine(Avalonia.Media.TextFormatting.TextLayout layout, bool first)
    {
        var lines = layout.TextLines;
        double y = 0;
        if (!first) for (int i = 0; i < lines.Count - 1; i++) y += lines[i].Height;
        return lines.Count > 0 ? y + lines[first ? 0 : ^1].Height / 2 : y;
    }

    // The caret's column on the line of a table that ↓ or ↑ comes to first: the first line of the cell there in its first
    // row, the last line of the one in its last. (It was the line in the middle of the row, pages on in one taller than a page.)
    private TextPointer NearLineOf(TableBlock tb, in TableLayout tl, bool down)
    {
        var (r, c, rect) = CellAt(tl, new Point(_lastCaretPoint.X, down ? tl.RowY[0] : tl.RowY[^1]));
        return AtCaretColumn(down ? tb.Cells[r][c].Para : LastParaOf(tb.Cells[r][c]), rect, firstLine: down);
    }

    // PageUp and PageDown. Beside a picture taller than the window the nearest line to a point a page on was the caret's own,
    // and the key did nothing however often it was pressed: a line on then, as the arrow goes. (Not a page at a time: a file
    // may state any height, and 1e300 has no last page.)
    private void MovePage(bool down, bool shift)
    {
        double y = _lastCaretPoint.Y + (down ? PageStep() : -PageStep());
        var hit = NearestPosition(new Point(_lastCaretPoint.X, Math.Max(0, y)));
        double end = BlockMapUsable(ContentLayoutWidth) ? _blockStarts![^1] : 0;
        if (hit.Paragraph != null && _caretPosition.Paragraph != null && y > 0 && y < end
            && (down ? hit.CompareTo(_caretPosition) <= 0 : hit.CompareTo(_caretPosition) >= 0))
        {
            MoveByLine(down, shift);
            // Past the picture, though: the arrow stops beside one, and the next page would have come back to it.
            if (_caretBlock is not { } stop) return;
            _caretBlock = null;
            MoveCaretToBlockNeighbor(stop, before: !down);
            hit = AtCaretColumn(_caretPosition.Paragraph, firstLine: down) ?? _caretPosition;
        }
        _caretPosition = hit;
        ApplyCaretSelection(shift);
    }

    // The caret cell's rectangle in document space, or null when the caret isn't in a table cell. Used
    // by ↑/↓ to step just past the cell's top/bottom edge when crossing to an adjacent row — a fixed
    // pixel step doesn't clear a tall row (e.g. an empty cell beside a multi-line one), so the caret
    // stayed put ("no response").
    private Avalonia.Rect? CaretCellRect()
    {
        var p = _caretPosition.Paragraph;
        if (p == null || FindCell(p) is not { } fc || GetTableRect(fc.tb) is not { } tr) return null;
        var (ar, ac) = fc.tb.AnchorOf(fc.r, fc.c);
        foreach (var (r, c, rect) in tr.tl.AnchorRects)
            if (r == ar && c == ac) return rect;
        return null;
    }

    // Places the caret inside `tb`'s first (or last) row, in the column under the caret's current x —
    // HWP behaviour for ↑/↓ arriving at a table: you step into the row, not onto a marker beside it.
    // False when the geometry isn't available, so the caller can fall back to the block caret.
    private bool TryEnterTableRow(TableBlock tb, bool firstRow)
    {
        if (GetTableRect(tb) is not { } tr) return false;
        _caretBlock = null;
        _caretPosition = NearLineOf(tb, tr.tl, firstRow);
        return true;
    }

    // The image/table block whose rendered vertical span contains y, or null (used for Up/Down into a block).
    // Top of the block after top-level paragraph `p`, in BlockAtY's coordinates; null when `p` is the last
    // block or not top-level. Lets ↓ step exactly past `p`'s bottom however tall its lines/margins are.
    internal double? NextBlockTop(Paragraph p)
    {
        if (Document == null) return null;
        double yOffset = 0, maxWidth = ContentLayoutWidth;
        if (BlockStartFromMap(p, maxWidth, out int at) is not null) // the block map (P3): the next block's start
            return at + 1 < Document.Blocks.Count ? _blockStarts![at + 1] + TopGapOf(Document.Blocks[at + 1]) : null;
        bool found = false;
        foreach (var block in Document.Blocks)
        {
            yOffset += TopGapOf(block);
            if (found) return yOffset;
            double h = BlockExtent(block, maxWidth, yOffset, out _);
            found = ReferenceEquals(block, p);
            yOffset += h + block.MarginBottom;
        }
        return null;
    }

    internal Block? BlockAtY(double y)
    {
        if (Document == null) return null;
        double maxWidth = ContentLayoutWidth;
        var (from, to, y0, _) = BlocksNear(y, maxWidth); // the block map (P3)
        foreach (var (block, top, h, _) in WalkBlocks(from, to, y0, maxWidth))
            // Only image/table blocks are "entered" by Up/Down arrow navigation.
            if ((block is TableBlock || block is ImageBlock) && y >= top && y <= top + h) return block;
        return null;
    }

    // One caret/delete step is one character as it is seen (a grapheme cluster): an emoji with what is joined to it, a
    // flag, a letter with its accents. Part of one leaves a broken glyph behind. An object in the line is always one.
    internal static int PrevCharBoundary(string text, int offset)
    {
        if (offset <= 0 || offset > text.Length) return offset - 1;
        // Forward from the nearest place that is a boundary whatever stands further back, not from the paragraph's start:
        // where the letter before it ends, with its marks. Only of half a flag that cannot be told.
        int at = LetterBefore(text, offset);
        for (int before; at > 0 && text[at] != ObjChar && text[at - 1] != ObjChar; at = before)
        {
            before = LetterBefore(text, at);
            if (!IsHalfAFlag(text, before)
                && StringInfo.GetNextTextElementLength(text.AsSpan(before, Math.Min(at + 2, text.Length) - before)) == at - before) break;
        }
        for (int next; (next = NextCharBoundary(text, at)) < offset;) at = next;
        return at;
    }

    private static int NextCharBoundary(string text, int offset)
    {
        if (offset < 0 || offset >= text.Length || text[offset] == ObjChar) return offset + 1;
        int len = StringInfo.GetNextTextElementLength(text, offset);
        int obj = text.IndexOf(ObjChar, offset, len);
        return obj < 0 ? offset + len : obj;
    }

    // The last one before i that is no mark, skin tone or joiner to what is before it.
    private static int LetterBefore(string text, int i)
    {
        do i--;
        while (i > 0 && (char.IsLowSurrogate(text[i]) && char.IsHighSurrogate(text[i - 1])
            || text[i] is '\uFF9E' or '\uFF9F' // the half-width sound marks: letters by their category
            || CharUnicodeInfo.GetUnicodeCategory(text, i) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.ModifierSymbol or UnicodeCategory.Format));
        return i;
    }

    private static bool IsHalfAFlag(string text, int i)
        => Rune.TryGetRuneAt(text, i, out var r) && r.Value is >= 0x1F1E6 and <= 0x1F1FF;

    private void MoveCaretRight()
    {
        if (_caretPosition.Paragraph == null) return;
        int pLen = GetParagraphLength(_caretPosition.Paragraph);
        if (_caretPosition.Offset < pLen)
        {
            // Entering an inline table: descend into its first cell instead of stepping over the ObjChar.
            if (InlineTableStartingAt(_caretPosition.Paragraph, _caretPosition.Offset) is { } it)
            {
                _caretPosition.Paragraph = FirstLogicalCell(it.Table).Para;
                _caretPosition.Offset = 0;
                return;
            }
            _caretPosition.Offset = NextCharBoundary(BuildPlain(_caretPosition.Paragraph), _caretPosition.Offset);
        }
        else
        {
            // Inside an inline table: step to the next paragraph/cell within the table; from its last
            // paragraph, exit to the host just after the table's ObjChar. (GetNextParagraph is NOT used
            // for the cells — they're not in the linear nav order.)
            if (EnclosingInlineTable(_caretPosition.Paragraph) is { } enc)
            {
                var inTable = ParasInInlineTable(enc.it);
                int i = inTable.IndexOf(_caretPosition.Paragraph);
                if (i >= 0 && i + 1 < inTable.Count)
                {
                    _caretPosition.Paragraph = inTable[i + 1];
                    _caretPosition.Offset = 0;
                }
                else
                {
                    _caretPosition.Paragraph = enc.host;
                    _caretPosition.Offset = enc.objOffset + 1;
                }
                return;
            }
            Paragraph? next = GetNextParagraph(_caretPosition.Paragraph);
            if (next != null)
            {
                _caretPosition.Paragraph = next;
                _caretPosition.Offset = 0;
            }
        }
    }

    private void MoveCaretLeft()
    {
        if (_caretPosition.Paragraph == null) return;
        if (_caretPosition.Offset > 0)
        {
            // Entering an inline table from its right: descend into its last cell's end.
            if (InlineTableEndingAt(_caretPosition.Paragraph, _caretPosition.Offset) is { } it)
            {
                var lp = LastParaOf(LastLogicalCell(it.Table));
                _caretPosition.Paragraph = lp;
                _caretPosition.Offset = GetParagraphLength(lp);
                return;
            }
            _caretPosition.Offset = PrevCharBoundary(BuildPlain(_caretPosition.Paragraph), _caretPosition.Offset);
        }
        else
        {
            // Inside an inline table: step to the previous paragraph/cell within the table; from its
            // first paragraph, exit to the host just before the table's ObjChar.
            if (EnclosingInlineTable(_caretPosition.Paragraph) is { } enc)
            {
                var inTable = ParasInInlineTable(enc.it);
                int i = inTable.IndexOf(_caretPosition.Paragraph);
                if (i > 0)
                {
                    _caretPosition.Paragraph = inTable[i - 1];
                    _caretPosition.Offset = GetParagraphLength(inTable[i - 1]);
                }
                else
                {
                    _caretPosition.Paragraph = enc.host;
                    _caretPosition.Offset = enc.objOffset;
                }
                return;
            }
            Paragraph? prev = GetPreviousParagraph(_caretPosition.Paragraph);
            if (prev != null)
            {
                _caretPosition.Paragraph = prev;
                _caretPosition.Offset = GetParagraphLength(prev);
            }
        }
    }

    // A cell's last paragraph (P3: the "end" of a multi-paragraph cell, where the after-table caret
    // and ← from the following paragraph land). Falls back to .Para if the last block isn't a paragraph.
    private static Paragraph LastParaOf(TableCell cell)
        => cell.Blocks.OfType<Paragraph>().LastOrDefault() ?? cell.Para;

    // ---- Milestone B P3b: caret routing into/out of inline tables ----------
    // An inline table sits at one ObjChar offset inside its host paragraph, so ←/→ must descend at that
    // boundary (the enumeration alone would skip it). These small lookups drive the entry/exit in
    // MoveCaretRight/Left; exits return to the host at the table's ObjChar offset.

    // The ObjChar offset of an inline within its paragraph (sum of InlineLen before it).
    private static int OffsetOfInline(Paragraph host, Inline target)
    {
        int off = 0;
        foreach (var inl in host.Inlines)
        {
            if (ReferenceEquals(inl, target)) return off;
            off += InlineLen(inl);
        }
        return off;
    }

    // The inline table whose ObjChar starts exactly at `offset` (the next thing → would cross), or null.
    private static InlineTable? InlineTableStartingAt(Paragraph p, int offset)
    {
        int off = 0;
        foreach (var inl in p.Inlines)
        {
            if (off == offset && inl is InlineTable it) return it;
            off += InlineLen(inl);
        }
        return null;
    }

    // The inline table whose ObjChar ends exactly at `offset` (the thing ← would cross), or null.
    private static InlineTable? InlineTableEndingAt(Paragraph p, int offset)
    {
        int off = 0;
        foreach (var inl in p.Inlines)
        {
            off += InlineLen(inl);
            if (off == offset && inl is InlineTable it) return it;
        }
        return null;
    }

    // The nearest inline table cellPara lies in — directly in one of its cells, or in a block table nested in one —
    // as (wrapper, host paragraph, the table's ObjChar offset in the host); null outside every inline table, where
    // the document's navigation order applies. Only the DIRECT case was recognised, and a paragraph of a table
    // nested in an inline table's cell is in neither order (ParagraphsInBlocksNav leaves inline tables out), so
    // ←/→ stopped dead at its edge (1.3.0 audit). ParasInInlineTable already lists such paragraphs.
    private static (InlineTable it, Paragraph host, int objOffset)? EnclosingInlineTable(Paragraph cellPara)
    {
        for (object? cur = cellPara.Parent; cur is TextElement te; cur = te.Parent)
            if (te is InlineTable it)
                return it.Parent is Paragraph host ? (it, host, OffsetOfInline(host, it)) : null;
        return null;
    }

    private static TableCell FirstLogicalCell(TableBlock tb) => tb.LogicalCells().First().cell;
    private static TableCell LastLogicalCell(TableBlock tb) => tb.LogicalCells().Last().cell;

    // Document paragraph order for linear caret traversal (←/→ across paragraph boundaries): top-level
    // paragraphs and, for each block table, every cell paragraph — but NOT inline-table cells (those are
    // inside a host paragraph; MoveCaretRight/Left enter/exit them explicitly so the host's own text
    // before/after the table isn't skipped).
    private System.Collections.Generic.IEnumerable<Paragraph> ParagraphsInOrder()
        => Document == null ? System.Linq.Enumerable.Empty<Paragraph>() : ParagraphsInBlocksNav(Document.Blocks);

    // Document-order paragraphs inside one inline table (all cells, descending into nested content),
    // for inter-cell ←/→ within the table.
    private static List<Paragraph> ParasInInlineTable(InlineTable it)
    {
        var list = new List<Paragraph>();
        foreach (var (_, _, cell) in it.Table.LogicalCells())
            list.AddRange(ParagraphsInBlocks(cell.Blocks));
        return list;
    }

    private Paragraph? GetNextParagraph(Paragraph current)
    {
        bool found = false;
        foreach (var p in ParagraphsInOrder())
        {
            if (found) return p;
            if (p == current) found = true;
        }
        return null;
    }

    private Paragraph? GetPreviousParagraph(Paragraph current)
    {
        Paragraph? prev = null;
        foreach (var p in ParagraphsInOrder())
        {
            if (p == current) return prev;
            prev = p;
        }
        return null;
    }
}
