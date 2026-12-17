using System;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

/// <summary>The one pointer gesture a press started and its release (or a lost capture) ends: a drag-selection, a
/// picture/inline-picture/column/row resize, or a drag of an object or of selected text. They were a bool and a target
/// field each, cleared by hand at every place that ends a gesture, and nothing kept two from being on at once. Here a
/// gesture is a kind together with its target — none can be on without one — beginning one ends the one before, and
/// <see cref="Reset"/> ends any of them.
/// <para>Modes that outlive a press stay apart, because they live alongside a gesture: the armed table-draw tool and
/// the format painter (applied when a drag-selection ends), the IME composition, the next-character formats and the
/// open context menu. So does the object selection, which a column or row resize keeps.</para></summary>
internal sealed class PointerGesture
{
    internal enum GestureKind { None, Selecting, ResizeImage, ResizeInline, ResizeColumn, ResizeRow, DragObject, DragText }

    public GestureKind Kind { get; private set; }
    private object? _target;

    /// <summary>A resize armed its undo checkpoint for the first real move (a click that changes nothing pushes none).</summary>
    public bool UndoPending { get; set; }

    /// <summary>An object or text drag went past the slop: the drop preview is live.</summary>
    public bool DragActive { get; private set; }

    public bool IsNone => Kind == GestureKind.None;
    public bool IsSelecting => Kind == GestureKind.Selecting;
    public ImageBlock? ResizingImage => Kind == GestureKind.ResizeImage ? (ImageBlock)_target! : null;
    public InlineImage? ResizingInline => Kind == GestureKind.ResizeInline ? (InlineImage)_target! : null;
    public TableBlock? ResizingColumnTable => Kind == GestureKind.ResizeColumn ? (TableBlock)_target! : null;
    public TableBlock? ResizingRowTable => Kind == GestureKind.ResizeRow ? (TableBlock)_target! : null;
    /// <summary>The ImageBlock / TableBlock / InlineImage / InlineTable an object drag carries.</summary>
    public object? DraggedObject => Kind == GestureKind.DragObject ? _target : null;
    public bool IsTextDrag => Kind == GestureKind.DragText;

    public void BeginSelecting() => Begin(GestureKind.Selecting, this, false);
    public void BeginResizeImage(ImageBlock img, bool undoPending) => Begin(GestureKind.ResizeImage, img, undoPending);
    public void BeginResizeInline(InlineImage img, bool undoPending) => Begin(GestureKind.ResizeInline, img, undoPending);
    public void BeginResizeColumn(TableBlock table, bool undoPending) => Begin(GestureKind.ResizeColumn, table, undoPending);
    public void BeginResizeRow(TableBlock table, bool undoPending) => Begin(GestureKind.ResizeRow, table, undoPending);
    public void BeginDragObject(object obj) => Begin(GestureKind.DragObject, obj, false);
    public void BeginDragText() => Begin(GestureKind.DragText, this, false);

    /// <summary>The armed object or text drag went past the slop.</summary>
    public void MarkDragActive()
    {
        if (Kind is not (GestureKind.DragObject or GestureKind.DragText))
            throw new InvalidOperationException("Only an object or text drag goes live.");
        DragActive = true;
    }

    /// <summary>Ends whatever gesture is on.</summary>
    public void Reset()
    {
        Kind = GestureKind.None;
        _target = null;
        UndoPending = false;
        DragActive = false;
    }

    private void Begin(GestureKind kind, object target, bool undoPending)
    {
        ArgumentNullException.ThrowIfNull(target);
        Reset();
        Kind = kind;
        _target = target;
        UndoPending = undoPending;
    }
}
