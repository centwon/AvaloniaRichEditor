using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// Text an input method is composing, with a real font: a click beside it, where the input method is told it is, and what
// it is drawn like.
public class CompositionRenderTests
{
    private const double Width = 300;

    private static (RichEditor Editor, Paragraph P) Editor(string text, TextAlignment align = TextAlignment.Left, Paragraph? next = null)
    {
        var p = new Paragraph { TextAlignment = align, Inlines = { new Run { Text = text, FontSize = 16 } } };
        var d = new FlowDocument();
        d.Blocks.Clear();
        d.Blocks.Add(p);
        if (next != null) d.Blocks.Add(next);
        var ed = new RichEditor { Document = d, PageSize = RichEditorPageSize.Continuous };
        ed.Measure(new Size(Width, 600));
        ed.Arrange(new Rect(0, 0, Width, 600));
        return (ed, p);
    }

    // A click beside a line put the caret one character into the line below, for as long as something was being composed in
    // the paragraph. Every line, the composition at every place a caret goes.
    [AvaloniaTheory]
    [InlineData(TextAlignment.Left)]
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.Right)]
    public void AClickBesideALine_StaysOnThatLine_WhileComposing(TextAlignment align)
    {
        const string text = "The quick brown fox jumps over the lazy dog, and\nthe dog sleeps on in the sun until the evening";
        const string composing = "\uD55C\uAE00";
        var (ed, p) = Editor(text, align);
        var wrong = new List<string>();
        for (int at = 0; at <= text.Length; at++)
        {
            ed.SetPreedit(null);
            ed.PlaceCaretAt(p, at);
            ed.SetPreedit(composing);
            var layout = ed.BuildTextLayout(p, RichEditor.ParagraphWrapWidth(p, ed.ContentLayoutWidth), at, composing);
            Assert.True(layout.TextLines.Count >= 4);
            double y = 0;
            for (int i = 0; i < layout.TextLines.Count; y += layout.TextLines[i++].Height)
            {
                bool last = i == layout.TextLines.Count - 1;
                int end = last ? text.Length + composing.Length : layout.TextLines[i + 1].FirstTextSourceIndex;
                bool afterText = end > at && end <= at + composing.Length; // the line ends in the composition, which is no place
                int expected = end <= at ? end : afterText ? at : end - composing.Length;
                bool broken = !last && !afterText && expected > 0 && text[expected - 1] == '\n';
                var hit = ed.GetPositionFromPoint(new Point(Width - 1, y + layout.TextLines[i].Height / 2));
                if (hit.Offset != expected - (broken ? 1 : 0) || hit.AtLineEnd != (!last && !afterText && !broken))
                    wrong.Add($"composing at {at}, line {i}: {hit.Offset} {hit.AtLineEnd} for {expected}");
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count}: {string.Join("; ", wrong.Take(8))}");
    }

    // The candidate window goes where the input method was last told the caret is. It was told as the caret moved, before the
    // frame that knows the new place: always one move behind, and for typed or composed text not at all.
    [AvaloniaFact]
    public void AnInputMethod_IsToldWhereTheCaretIsNow()
    {
        var (ed, p) = Editor("The quick brown fox jumps over the lazy dog");
        var window = new Window { Width = Width, Height = 600, Content = ed };
        window.Show();
        ed.Focus();
        using var bmp = new RenderTargetBitmap(new PixelSize(8, 8));
        void Frame() { window.UpdateLayout(); bmp.Render(ed); Dispatcher.UIThread.RunJobs(); }
        ed.PlaceCaretAt(p, 0);
        Frame();

        var asked = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        ed.RaiseEvent(asked);
        var client = asked.Client!;
        var told = new List<Rect>();
        client.CursorRectangleChanged += (_, _) => told.Add(client.CursorRectangle);
        void Press(Key key) => window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, "");
        foreach (var (what, act) in new (string, Action)[]
                 {
                     ("End", () => Press(Key.End)), ("Down", () => Press(Key.Down)), ("typing", () => window.KeyTextInput("w")),
                     ("composing", () => client.SetPreeditText("\uD55C")), ("composing more", () => client.SetPreeditText("\uD55C\uAE00")),
                     ("composition gone", () => client.SetPreeditText(null)), ("its text", () => window.KeyTextInput("\uD55C\uAE00")),
                     ("Backspace", () => Press(Key.Back)), ("Enter", () => Press(Key.Enter)), ("Undo", ed.Undo), ("a larger font", () => { ed.SelectAll(); ed.SetFontSize(30); }),
                 })
        {
            var before = client.CursorRectangle;
            told.Clear();
            act();
            Frame();
            var now = client.CursorRectangle;
            Assert.True(now != before, $"{what} moved nothing");
            Assert.True(told.Count > 0 && told.TrueForAll(r => r == now), $"{what}: told {string.Join(" | ", told)} for {now}, from {before}");
        }
        window.Content = null;
    }

    // What is composed looks as it will once it is typed, and the line around it is as high: beside a picture, at a link's end,
    // with a format chosen for it, over a selection it was drawn like other text and changed when it was committed.
    [AvaloniaTheory]
    [InlineData("in a word (control)", 2)]
    [InlineData("an empty heading (control)", 0)]
    [InlineData("after a picture", 3)]
    [InlineData("a link's end", 5)]
    [InlineData("a link's start", 0)]
    [InlineData("bold and larger, chosen", 7)]
    [InlineData("struck through", 2)]
    [InlineData("over the last word", 4)]
    [InlineData("over the first word", 0)]
    [InlineData("over all of it", 0)]
    [InlineData("over two paragraphs", 4)]
    public void WhatIsComposed_IsDrawnAsItWillBeTyped(string where, int at)
    {
        const string composed = "\uD55C\uAE00";
        Run Look(string t) => new() { Text = t, FontSize = 14, FontWeight = FontWeight.Bold, Foreground = Brushes.Red, Background = Brushes.Yellow };
        var next = new Paragraph { Inlines = { new Run { Text = "next line" } } };
        var (ed, p) = Editor("", next: next);
        p.Inlines.Clear();
        (Paragraph P, int At)? from = null;
        switch (where)
        {
            case "an empty heading (control)": p.HeadingLevel = 1; p.Inlines.Add(new Run { Text = "", FontSize = 20, FontWeight = FontWeight.Bold }); break;
            case "after a picture": p.Inlines.Add(Look("ab")); p.Inlines.Add(new InlineImage { Width = 10, Height = 10 }); p.Inlines.Add(new Run { Text = "cd" }); break;
            case "a link's end": case "a link's start":
                p.Inlines.Add(new Run { Text = "links", NavigateUri = "https://a.example" }); p.Inlines.Add(Look(" on")); break;
            case "struck through": p.Inlines.Add(new Run { Text = "abcd", TextDecorations = TextDecorations.Strikethrough }); break;
            default: p.Inlines.Add(new Run { Text = "abc " }); p.Inlines.Add(Look("def")); break;
        }
        ed.PlaceCaretAt(p, at);
        switch (where)
        {
            case "bold and larger, chosen": p.Inlines.Add(new Run { Text = " " }); ed.PlaceCaretAt(p, 8); at = 8; ed.ToggleBold(); ed.SetFontSize(24); break;
            case "over the last word": from = (p, 4); ed.PlaceCaretAt(p, 7); break;
            case "over the first word": from = (p, 0); ed.PlaceCaretAt(p, 4); break;
            case "over all of it": from = (p, 7); break;
            case "over two paragraphs": from = (next, 4); break;
        }
        if (from is { } f) ed._selectionStart = new TextPointer(f.P, f.At);

        double Room() => RichEditor.ParagraphWrapWidth(p, ed.ContentLayoutWidth);
        int shownAt = ed._caretPosition.Offset;
        ed.SetPreedit(composed);
        var composing = Drawn(ed.BuildTextLayout(p, Room(), shownAt, composed), shownAt);
        ed.SetPreedit(null);
        ed.Focus();
        ed.InsertText(composed);
        var typed = Drawn(ed.BuildTextLayout(p, Room()), at);
        Assert.Equal(typed.Look, composing.Look);
        if (from == null) Assert.Equal(typed.Height, composing.Height, 3);
    }

    private static (string Look, double Height) Drawn(TextLayout layout, int at)
    {
        int pos = 0;
        foreach (var line in layout.TextLines)
            foreach (var run in line.TextRuns)
            {
                if (at < pos + run.Length)
                {
                    var props = run.Properties!;
                    return ($"{props.Typeface.FontFamily} {props.Typeface.Weight} {props.Typeface.Style} {props.FontRenderingEmSize} {Colour(props.ForegroundBrush)} "
                        + $"{Colour(props.BackgroundBrush)} struck through {props.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Strikethrough) == true}", layout.Height);
                }
                pos += run.Length;
            }
        throw new InvalidOperationException($"nothing at {at}");
        static string Colour(IBrush? b) => (b as ISolidColorBrush)?.Color.ToString() ?? "none";
    }
}
