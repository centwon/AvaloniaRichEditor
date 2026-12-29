using System;
using System.Collections.Generic;
using System.Linq;

namespace AvaloniaRichEditor.Documents;

/// <summary>How the text after a tab lines up at a <see cref="TabStop"/>.</summary>
public enum TabAlignment
{
    /// <summary>The text after the tab starts at the stop.</summary>
    Left,
    /// <summary>The text after the tab (up to the next tab or line break) is centred on the stop.</summary>
    Center,
    /// <summary>The text after the tab ends at the stop.</summary>
    Right,
    /// <summary>The first number after the tab has its decimal separator, or its end when it has none, at the stop. With
    /// neither number nor separator: as <see cref="Right"/>.</summary>
    Decimal
}

/// <summary>What fills the space a tab spans.</summary>
public enum TabLeader
{
    /// <summary>Blank.</summary>
    None,
    /// <summary>Dots, as in a table of contents.</summary>
    Dot,
    /// <summary>Hyphens.</summary>
    Hyphen,
    /// <summary>A line, as in a form's "Name: ______".</summary>
    Underline
}

/// <summary>A tab position of a <see cref="Paragraph"/> (<see cref="Paragraph.TabStops"/>).</summary>
/// <param name="Position">Distance from where the paragraph's text starts (its <see cref="Block.Indent"/> and list marker
/// included), in device-independent pixels.</param>
/// <param name="Alignment">How the text after the tab lines up at the stop.</param>
/// <param name="Leader">What fills the space the tab spans.</param>
public readonly record struct TabStop(double Position, TabAlignment Alignment = TabAlignment.Left, TabLeader Leader = TabLeader.None)
{
    // As many as Word keeps. A file states a stop in a few bytes and every paragraph after it has them all.
    internal const int MaxPerParagraph = 64;

    // The stops as a paragraph keeps them: by position, each position once (the first one given wins), none before the
    // text start or at no position at all, at most MaxPerParagraph.
    internal static TabStop[] Normalize(IEnumerable<TabStop> stops)
        => stops.Where(t => double.IsFinite(t.Position) && t.Position >= 0)
                .OrderBy(t => t.Position) // stable: of two at one position the first one given comes first
                .DistinctBy(t => t.Position)
                .Take(MaxPerParagraph)
                .ToArray();
}
