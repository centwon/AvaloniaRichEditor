using Avalonia;
using Avalonia.Collections;

namespace AvaloniaRichEditor.Documents;

/// <summary>The root document model: an ordered list of block-level elements
/// (<see cref="Paragraph"/>, <see cref="TableBlock"/>, <see cref="ImageBlock"/>, <see cref="DividerBlock"/>).</summary>
public class FlowDocument : AvaloniaObject
{
    /// <summary>The ordered list of top-level block elements.</summary>
    public AvaloniaList<Block> Blocks { get; } = new AvaloniaList<Block>();

    /// <summary>Optional per-document page setup (paper size, orientation, header/footer, page numbers).
    /// Null for plain (Continuous) documents, keeping their serialized bytes unchanged. Applied to the
    /// editor on load and captured back from the control's page properties on change.</summary>
    public PageSetup? PageSetup { get; set; }

    /// <summary>Distance between the default tab positions, in device-independent pixels, counted from the left edge of the
    /// text column: where a tab goes in a paragraph with <see cref="Paragraph.TabStops"/> when none is right of it.
    /// <see cref="double.NaN"/> (the default) = 48, Word's half inch.</summary>
    public double DefaultTabStop { get; set; } = double.NaN;

    // True once headings carry their format on their runs (HeadingStyle.Materialize). A document built
    // before that has it false and is converted once when the editor receives it.
    internal bool HeadingFormatsApplied { get; set; }

    /// <summary>Creates a deep clone of this document (all blocks and their children are cloned recursively).
    /// Image bytes are reference-shared (not copied) for efficiency.</summary>
    public FlowDocument Clone()
    {
        var doc = new FlowDocument
        {
            PageSetup = PageSetup?.Clone(), DefaultTabStop = DefaultTabStop, HeadingFormatsApplied = HeadingFormatsApplied
        };
        foreach (var block in Blocks)
        {
            var clone = block.Clone() as Block;
            if (clone != null)
            {
                clone.Parent = doc;
                doc.Blocks.Add(clone);
            }
        }
        return doc;
    }
}
