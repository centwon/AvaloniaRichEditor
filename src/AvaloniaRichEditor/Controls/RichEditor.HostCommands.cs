using System;
using System.Threading.Tasks;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Commands a host's own toolbar or menu calls — the editor's keyboard and context-menu commands, under the names and
// signatures the WinUI control has had public since 1.0 (1.4.0). The keys run the same methods (Ctrl+C, Ctrl+X).
public partial class RichEditor
{
    /// <summary>Copies the selection to the clipboard — text, a block of table cells, or a selected picture or table —
    /// as Ctrl+C does. Works in a read-only editor.</summary>
    public Task CopyAsync()
    {
        // No text selected but a picture is (clicked, or the block caret on it): the picture itself.
        if (!HasTextOrCellSelection && CopySelectedImage() is { } image) return image;
        return CopySelectionAsync();
    }

    /// <summary>Cuts the selection — copies it, then removes it — as Ctrl+X does: a picture or a table held as an
    /// object goes whole; a block of cells takes whole rows, columns or the table, and is otherwise emptied. One undo
    /// step. Does nothing in a read-only editor.</summary>
    public Task CutAsync()
    {
        if (Document == null || IsReadOnly) return Task.CompletedTask;
        if (!HasTextOrCellSelection)
        {
            // Cut a selected image as a unit: copy, then remove it.
            if ((_selectedBlock as ImageBlock ?? _caretBlock as ImageBlock) is { } xb)
            {
                var copy = CopyImageToClipboardAsync(xb.RawBytes, xb.RawBytes == null ? xb.Image : null, inline: false, xb.Width, xb.Height);
                PushUndo();
                _selectedBlock = null; _caretBlock = null;
                RemoveBlockAnywhere(xb);
                UpdateParents(Document);
                InvalidateMeasure();
                ResetCaretBlink(); InvalidateVisual();
                return copy;
            }
            if (_selectedInline is { } xi)
            {
                var copy = CopyImageToClipboardAsync(xi.img.RawBytes, xi.img.RawBytes == null ? xi.img.Image : null, inline: true, xi.img.Width, xi.img.Height);
                PushUndo();
                RemoveInlineImageCharacter(xi.p, xi.img); // pulls back a caret that sat after it
                _selectedInline = null;
                InvalidateMeasure();
                ResetCaretBlink(); InvalidateVisual();
                return copy;
            }
            // Nothing to cut: no checkpoint. It used to push one anyway — an undo step that undid nothing, and a
            // freshly loaded document marked modified by a bare Ctrl+X.
            if (_caretBlock is not TableBlock && _selectedBlock == null && _selectedInlineTable == null) return Task.CompletedTask;
        }
        PushUndo();
        var textCopy = CopySelectionAsync(); // takes what it copies before returning, so the delete below is safe
        // A table held as an object goes whole; a cell block takes whole rows, columns or the table, else is emptied.
        if (!RemoveSelectedTableObject() && !CutCellBlock()) DeleteSelectionCore();
        ResetCaretBlink(); // remeasure (page breaks, scroll extent) and report the caret, as Backspace does
        return textCopy;
    }

    /// <summary>Selects all content in the document — or, inside a table, expands the selection one stage at a time
    /// (cell, table, enclosing table, document), as Ctrl+A does. Works in a read-only editor.</summary>
    public void SelectAll()
    {
        if (Document == null) return;
        _selectedBlock = null;
        _selectedInline = null;
        _selectedInlineTable = null;
        _caretBlock = null;
        if (TrySelectAllStage()) return;
        var allParas = GetAllParagraphsInOrder();
        if (allParas.Count == 0) return;
        _selectionStart = new TextPointer(allParas[0], 0);
        var lastPara = LastDocumentParagraph() ?? allParas[allParas.Count - 1];
        _selectionEnd = new TextPointer(lastPara, GetParagraphLength(lastPara));
        _caretPosition = new TextPointer(_selectionEnd.Paragraph, _selectionEnd.Offset);
        InvalidateVisual();
        NotifyStatus();
    }

    /// <summary>Deletes the current selection — text, a block of table cells (emptying the cells), or a selected
    /// picture or table — as the Delete key and context menu's Delete do. One undo step; does nothing when nothing
    /// is selected or the editor is read-only.</summary>
    public void DeleteSelection()
    {
        if (Document == null || IsReadOnly) return;
        if (!HasTextOrCellSelection)
        {
            if (_selectedInline is { } selInl)
            {
                PushUndo();
                RemoveInlineImageCharacter(selInl.p, selInl.img);
                _selectedInline = null;
                InvalidateMeasure();
                ResetCaretBlink();
                return;
            }
            if (_caretBlock is TableBlock || _selectedBlock is TableBlock || _selectedInlineTable != null)
            {
                PushUndo();
                RemoveSelectedTableObject();
                ResetCaretBlink();
                return;
            }
            if (_selectedBlock is { } blk)
            {
                PushUndo();
                bool caretInside = IsWithin(_caretPosition.Paragraph, blk)
                    || IsWithin(_selectionStart.Paragraph, blk) || IsWithin(_selectionEnd.Paragraph, blk);
                RemoveBlockToGap(blk, placeCaretAtGap: caretInside);
                ResetCaretBlink();
                return;
            }
            if (_caretBlock is { } cb)
            {
                PushUndo();
                _caretBlock = null;
                MoveCaretToBlockNeighbor(cb, before: true);
                RemoveBlockToGap(cb, placeCaretAtGap: false);
                CollapseSelectionToCaret();
                ResetCaretBlink();
                return;
            }
            return;
        }
        if (!SelectionDeleteIsNoOp()) PushUndo();
        DeleteSelectionCore();
        ResetCaretBlink();
    }

    /// <summary>Pastes the clipboard at the caret, replacing the selection, as Ctrl+V does — or, with
    /// <paramref name="plainOnly"/>, its plain text only, as Ctrl+Shift+V does. Does nothing in a read-only editor.</summary>
    public Task PasteAsync(bool plainOnly = false) => plainOnly ? PastePlainTextAsync() : PasteFromClipboardAsync();

    /// <summary>Opens the link dialog, as Ctrl+K does: on the address of the link the caret is in, else on
    /// "https://"; OK applies it to the selection, or to that link or the caret's word. Needs the editor to be in a
    /// <see cref="Avalonia.Controls.Window"/>. Does nothing in a read-only editor.</summary>
    public Task EditHyperlinkAsync() => IsReadOnly || HoldsObject ? Task.CompletedTask // a picture held selected is no text to link
        : EditHyperlinkAsync(CaretLinkUri(), null);

    /// <summary>The address of the link the caret is in — the character before the caret, else the first one — or
    /// <see langword="null"/> when the caret is not in a link.</summary>
    public string? CurrentLinkUri() => CaretLinkUri();

    /// <summary>Opens the link the caret is in. Raises <see cref="HyperlinkClicked"/> first; unless handled by the
    /// host, <c>http</c> and <c>https</c> addresses are opened with the system's browser.</summary>
    public Task OpenLinkAtCaretAsync()
    {
        if (CaretLinkUri() is { } url) ActivateLink(url);
        return Task.CompletedTask;
    }

    /// <summary>Gives the editor keyboard focus. Returns whether it took it.</summary>
    public bool FocusEditor() => Focus();

    /// <summary><see langword="true"/> while a picture, an inline picture or a table is selected as an object (clicked,
    /// with the blue frame) — the selection <see cref="HasSelection"/> does not count.</summary>
    public bool HasBlockSelection => _selectedBlock != null || _selectedInline != null || _selectedInlineTable != null;

    /// <summary>Inserts an image inline at the caret, as one character in the line, from its encoded bytes. Its size is
    /// the image's own, made smaller to fit the line and 240 wide at most; the MIME type is read from the bytes when not
    /// given. With text or an object selected it goes after the selection, which is kept. Does nothing in a read-only
    /// editor or with <see cref="AllowImages"/> off.</summary>
    public void InsertInlineImage(byte[] bytes, string? mimeType = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (Document == null || IsReadOnly || !AllowImages || bytes.Length == 0 || _caretPosition.Paragraph == null) return;
        PushUndo();
        MoveCaretToInsertionPoint();
        if (_caretPosition.Paragraph is not { } p) return;
        var (w, h) = ImageInfo.GetPixelSize(bytes);
        if (w <= 0 || h <= 0) (w, h) = (80, 80);
        // Capped to the line it joins, as "treat as character" caps a picture (ConvertImageBlockToInline).
        double avail = FindCell(p) is { } loc ? CellContentWidth(loc.tb, loc.r, loc.c) - CellParaLeft(p)
            : Bounds.Width > 60 ? ContentLayoutWidth - 40 : 600;
        double maxW = Math.Max(40, Math.Min(avail, 240));
        if (w > maxW) { h *= maxW / w; w = maxW; }
        InsertInlineImageAtCaret(bytes, w, h, mimeType);
        ResetCaretBlink();
    }
}
