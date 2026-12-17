using System;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;
using Kind = AvaloniaRichEditor.Controls.PointerGesture.GestureKind;

namespace AvaloniaRichEditor.Tests;

// The editor's one pointer gesture (PointerGesture): a kind together with its target, one at a time, Reset ends any.
public class PointerGestureTests
{
    [AvaloniaFact]
    public void BeginningAGesture_EndsTheOneBefore()
    {
        var g = new PointerGesture();
        var table = new TableBlock(2, 2);
        var img = new ImageBlock { Width = 50, Height = 50 };

        g.BeginResizeColumn(table, undoPending: true);
        Assert.Same(table, g.ResizingColumnTable);
        Assert.True(g.UndoPending);

        g.BeginSelecting();
        Assert.True(g.IsSelecting);
        Assert.Null(g.ResizingColumnTable);
        Assert.False(g.UndoPending); // the column's pending checkpoint did not ride over

        g.BeginDragObject(img);
        g.MarkDragActive();
        Assert.False(g.IsSelecting);
        Assert.Same(img, g.DraggedObject);

        g.BeginDragText();
        Assert.True(g.IsTextDrag);
        Assert.Null(g.DraggedObject);
        Assert.False(g.DragActive); // a new drag starts short of the slop

        g.BeginResizeImage(img, undoPending: false);
        Assert.Same(img, g.ResizingImage);
        Assert.False(g.IsTextDrag);
        Assert.Null(g.ResizingRowTable);
        Assert.Null(g.ResizingInline);
    }

    [AvaloniaFact]
    public void Reset_EndsEveryKind()
    {
        var g = new PointerGesture();
        var table = new TableBlock(1, 1);
        var begins = new Action[]
        {
            g.BeginSelecting,
            () => g.BeginResizeImage(new ImageBlock(), true),
            () => g.BeginResizeInline(new InlineImage(), true),
            () => g.BeginResizeColumn(table, true),
            () => g.BeginResizeRow(table, true),
            () => { g.BeginDragObject(table); g.MarkDragActive(); },
            () => { g.BeginDragText(); g.MarkDragActive(); },
        };
        foreach (var begin in begins)
        {
            begin();
            Assert.False(g.IsNone);
            g.Reset();
            Assert.True(g.IsNone);
            Assert.Equal(Kind.None, g.Kind);
            Assert.False(g.UndoPending);
            Assert.False(g.DragActive);
            Assert.False(g.IsSelecting);
            Assert.False(g.IsTextDrag);
            Assert.Null(g.DraggedObject);
            Assert.Null(g.ResizingImage);
            Assert.Null(g.ResizingInline);
            Assert.Null(g.ResizingColumnTable);
            Assert.Null(g.ResizingRowTable);
        }
    }

    [AvaloniaFact]
    public void NoGestureStartsWithoutItsTarget()
    {
        var g = new PointerGesture();
        Assert.Throws<ArgumentNullException>(() => g.BeginResizeColumn(null!, true));
        Assert.Throws<ArgumentNullException>(() => g.BeginDragObject(null!));
        Assert.True(g.IsNone);
        // Only a drag goes live: a resize or a drag-select has no drop preview.
        g.BeginSelecting();
        Assert.Throws<InvalidOperationException>(g.MarkDragActive);
    }

    // The editor's own cleanups, through the gesture: a document swap ends any gesture; switching to read-only ends a
    // resize (it edits) but lets a drag-select go on (a viewer selects too) — as before the gesture was one value.
    [AvaloniaFact]
    public void EditorCleanups_EndTheGestureTheyAlwaysEnded()
    {
        var ed = new RichEditor { Document = new FlowDocument() };
        var table = new TableBlock(1, 2);

        ed._gesture.BeginResizeColumn(table, undoPending: true);
        ed.Document = new FlowDocument();
        Assert.True(ed._gesture.IsNone);

        ed._gesture.BeginSelecting();
        ed.Document = new FlowDocument();
        Assert.True(ed._gesture.IsNone);

        ed._gesture.BeginResizeRow(table, undoPending: true);
        ed.IsReadOnly = true;
        Assert.True(ed._gesture.IsNone);

        ed.IsReadOnly = false;
        ed._gesture.BeginSelecting();
        ed.IsReadOnly = true;
        Assert.True(ed._gesture.IsSelecting);
    }
}
