using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Controls;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// The places the arrow keys stop at (CharacterClusterTests, in the main project) are the ones a click finds, each at its own x.
public class CharacterClusterRenderTests
{
    [AvaloniaFact]
    public void AClickAndTheArrows_StopAtTheSamePlaces()
    {
        // A family, two flags, a skin tone, a sign made an emoji, a key, accents, a vowel sign; a tab with a leader among them.
        string[] pieces = { "a", "\U0001F469\u200D\U0001F469\u200D\U0001F467", "b", "\U0001F1F0\U0001F1F7", "\U0001F1FA\U0001F1F8", "\t", "\U0001F44D\U0001F3FD",
            "\u2764\uFE0F", "\t", "1\uFE0F\u20E3", "e\u0301", "a\u0308\u0304", "\u0928\u093F", "\uD55C", "z" };
        var p = new Paragraph { TabStops = new[] { new TabStop(200, TabAlignment.Left, TabLeader.Dot) }, Inlines = { new Run { Text = string.Concat(pieces), FontSize = 14 } } };
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(p);
        var ed = new RichEditor { Document = d, PageSize = RichEditorPageSize.Continuous };
        var window = new Window { Width = 800, Height = 300, Content = ed };
        window.Show();
        window.UpdateLayout();
        ed.Focus();

        var places = new List<int> { 0 };
        foreach (var s in pieces) places.Add(places[^1] + s.Length);
        var layout = ed.BuildTextLayout(p, RichEditor.ParagraphWrapWidth(p, ed.ContentLayoutWidth));
        Assert.Single(layout.TextLines);
        var clicked = new SortedSet<int>();
        for (double x = 0; x < 790; x += 0.5) clicked.Add(ed.GetPositionFromPoint(new Point(x, layout.Height / 2)).Offset);
        Assert.Equal(places, clicked);

        ed.PlaceCaretAt(p, 0);
        double last = -1;
        foreach (int at in places)
        {
            Assert.Equal(at, ed._caretPosition.Offset);
            double x = layout.HitTestTextPosition(at).X;
            Assert.True(x > last, $"{at} at {x}, after {last}");
            last = x;
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, "");
        }
        window.Content = null;
    }
}
