using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The find bar on its own (RichEditorFindBar): an editor and a toolbar put together by a host had the Find button's place
// and the Ctrl+F key, and nothing to answer either.
public class FindBarControlTests : IDisposable
{
    private readonly List<InteractionHost> _hosts = new();

    public void Dispose() { foreach (var h in _hosts) h.Dispose(); }

    // The editor with the bar above it, as a host puts them, and another editor below for the second target.
    private InteractionHost Show(RichEditor ed, RichEditorFindBar bar, params Control[] more)
    {
        var h = InteractionHost.Create(ed);
        _hosts.Add(h);
        h.Window.Content = null;
        var panel = new StackPanel { Children = { bar, ed } };
        foreach (var c in more) panel.Children.Add(c);
        h.Window.Content = panel;
        h.Window.UpdateLayout();
        ed.Focus();
        return h;
    }

    private static RichEditor Editor(string text = "one two one")
        => new() { Document = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = text } } } } } };

    private static void KeyIn(Control c, Key key, KeyModifiers mods = KeyModifiers.None)
        => c.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = c });

    [AvaloniaFact]
    public void WithABar_TheEditorsKeysAndTheToolbarsButton_OpenIt()
    {
        var ed = Editor();
        var (tb, bar) = (new RichEditorToolbar { Target = ed }, new RichEditorFindBar());
        var host = Show(ed, bar, tb);
        Assert.False(tb._findBtn!.IsVisible); // control: nothing answers it
        host.Key(Key.F, RawInputModifiers.Control);

        bar.Target = ed;
        Assert.True(tb._findBtn!.IsVisible);
        Assert.False(bar.IsOpen);
        host.Key(Key.F, RawInputModifiers.Control);
        Assert.True(bar.IsOpen);
        Assert.False(bar._replaceRow!.IsVisible);
        host.Key(Key.H, RawInputModifiers.Control);
        Assert.True(bar._replaceRow!.IsVisible);

        bar._findBox!.Text = "one";
        KeyIn(bar._findBox, Key.Enter);
        Assert.Equal((1, 2), ed.GetFindMatchPosition());
        bar._replaceBox!.Text = "1";
        KeyIn(bar._replaceBox, Key.Enter);
        Assert.Equal("1 two one", ed.GetPlainText());

        KeyIn(bar._findBox, Key.Escape);
        Assert.False(bar.IsOpen);
        Assert.Null(ed.FindHighlightQuery);
    }

    [AvaloniaFact]
    public void AnotherTarget_ClosesTheBar_AndLetsGoOfTheFirst()
    {
        var (a, b) = (Editor(), Editor());
        var bar = new RichEditorFindBar();
        var host = Show(a, bar, b);
        bar.Open(false); // without an editor there is nothing to search
        bar.Close();
        Assert.False(bar.IsOpen);

        bar.Target = a;
        Assert.True(a.HasFindUi);
        bar.Open(false);
        a.SetFindHighlight("one", false);
        Assert.True(bar.IsOpen);

        bar.Target = b;
        Assert.False(bar.IsOpen);
        Assert.Null(a.FindHighlightQuery);
        Assert.False(a.HasFindUi);
        a.Focus();
        host.Key(Key.F, RawInputModifiers.Control);
        Assert.False(bar.IsOpen);
        b.Focus();
        host.Key(Key.F, RawInputModifiers.Control);
        Assert.True(bar.IsOpen);
        a.AllowFindReplace = false; // the first editor's settings are not this bar's any more
        Assert.True(bar.IsOpen);

        // Off the screen it answers nothing, and back on it knows what changed meanwhile.
        var panel = (StackPanel)host.Window.Content!;
        panel.Children.Remove(bar);
        Assert.False(b.HasFindUi);
        b.AllowFindReplace = false;
        string was = RichEditorLocalization.Language;
        try
        {
            RichEditorLocalization.Language = was == "es" ? "en" : "es";
            panel.Children.Insert(0, bar);
            Assert.Equal(RichEditorLocalization.GetString("Find"), bar._findBox!.PlaceholderText);
        }
        finally { RichEditorLocalization.Language = was; }
        Assert.True(b.HasFindUi);
        Assert.False(bar.IsOpen);
        bar.Open(false);
        Assert.False(bar.IsOpen); // find is switched off
        b.AllowFindReplace = true;
        bar.Open(false);
        Assert.True(bar.IsOpen);
        bar.Target = null;
        Assert.False(bar.IsOpen);
        Assert.False(b.HasFindUi);
    }

    [AvaloniaFact]
    public void AViewer_CanBeSearched_AndNothingInItReplaced()
    {
        var ed = Editor();
        var bar = new RichEditorFindBar { Target = ed };
        Show(ed, bar);
        bar.Open(withReplace: true);
        Assert.True(bar._replaceRow!.IsVisible); // control
        ed.IsReadOnly = true;
        Assert.False(bar._replaceRow!.IsVisible);
        bar.Close();
        bar.Open(withReplace: true);
        Assert.True(bar.IsOpen);
        Assert.False(bar._replaceRow!.IsVisible);
        bar._findBox!.Text = "one";
        bar._replaceBox!.Text = "1";
        KeyIn(bar._replaceBox, Key.Enter);
        Assert.Equal("one two one", ed.GetPlainText());
        ed.AllowFindReplace = false;
        Assert.False(bar.IsOpen);
    }

    // With the view's bar turned off and no other, the button opened nothing.
    [AvaloniaFact]
    public void AViewWithoutItsBar_HasAFindButtonOnlyForTheHosts()
    {
        var view = new RichEditorView();
        var host = InteractionHost.CreateWithView(view); _hosts.Add(host);
        Assert.True(view.Toolbar._findBtn!.IsVisible);
        view.ShowBuiltInFindBar = false;
        Assert.False(view.Toolbar._findBtn!.IsVisible);
        int asked = 0;
        view.Editor.FindRequested += (_, _) => asked++;
        Assert.True(view.Toolbar._findBtn!.IsVisible);
        host.Key(Key.F, RawInputModifiers.Control);
        Assert.Equal(1, asked);
        Assert.False(view.FindBar.IsOpen);
    }
}
