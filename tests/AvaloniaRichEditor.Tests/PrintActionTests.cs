using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Print with a switch of its own (ShowPrintAction): a host that keeps its files itself could not have the one button without
// the other two. Ctrl+P, and F6, which leaves an editor that takes Tab for itself. An export that failed said nothing.
public class PrintActionTests : IDisposable
{
    private readonly List<InteractionHost> _hosts = new();

    public void Dispose() { foreach (var h in _hosts) h.Dispose(); }

    private static FlowDocument Doc(string text = "text") => new() { Blocks = { new Paragraph { Inlines = { new Run { Text = text } } } } };

    private (InteractionHost host, RichEditorToolbar tb) Toolbar(RichEditor ed)
    {
        var (host, tb) = InteractionHost.CreateWithToolbar(ed);
        _hosts.Add(host);
        tb.ToolbarLevel = ToolbarLevel.Maximum;
        ed.Focus();
        return (host, tb);
    }

    private static Button? Button(RichEditorToolbar tb, string tip)
        => tb.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => (ToolTip.GetTip(b) as string)?.StartsWith(RichEditorLocalization.GetString(tip), StringComparison.Ordinal) == true);

    private static bool PrintShows(InteractionHost host, RichEditorToolbar tb) { host.Window.UpdateLayout(); return Button(tb, "Print") is { IsVisible: true }; }

    // Whether the key was left to the host.
    private static bool LeftToTheHost(InteractionHost host, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        bool left = false;
        void OnKey(object? s, KeyEventArgs e) { if (e.Key == key) left |= !e.Handled; }
        host.Window.AddHandler(InputElement.KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        try { host.Key(key, mods); } finally { host.Window.RemoveHandler(InputElement.KeyDownEvent, OnKey); }
        return left;
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // a viewer's toolbar
    public void Print_HasASwitchOfItsOwn(bool viewer)
    {
        var (host, tb) = Toolbar(new RichEditor { Document = Doc(), IsReadOnly = viewer });
        Assert.False(PrintShows(host, tb));
        Assert.True(LeftToTheHost(host, Key.P, RawInputModifiers.Control)); // nothing prints
        int asked = 0;
        tb.PrintRequested += (_, _) => asked++;
        Assert.True(PrintShows(host, tb));

        tb.ShowFileActions = false;
        Assert.True(PrintShows(host, tb));
        Assert.Null(Button(tb, "Export"));
        Assert.False(LeftToTheHost(host, Key.P, RawInputModifiers.Control));
        Assert.Equal(1, asked);

        (tb.ShowFileActions, tb.ShowPrintAction) = (true, false);
        Assert.False(PrintShows(host, tb));
        Assert.NotNull(Button(tb, "Export"));
        Assert.True(LeftToTheHost(host, Key.P, RawInputModifiers.Control));
        Assert.Equal(1, asked);
    }

    // No line stands at the end of the strip with nothing behind it.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLineBeforePrint_ComesAndGoesWithIt(bool viewer)
    {
        var ed = new RichEditor { Document = Doc(), IsReadOnly = viewer };
        ed.FindRequested += (_, _) => { }; // so that the Find button, with a line of its own before it, is there
        var (host, tb) = Toolbar(ed);
        tb.ShowFileActions = false;
        Control Last(int before = 0) { host.Window.UpdateLayout(); return Button(tb, "Find")!.FindAncestorOfType<WrapPanel>()!.Children.Where(c => c.IsVisible).SkipLast(before).Last(); }
        Assert.NotEqual(1, Last().Width);
        EventHandler print = (_, _) => { };
        tb.PrintRequested += print;
        Assert.Same(Button(tb, "Print"), Last());
        Assert.Equal(1, Last(before: 1).Width);
        tb.PrintRequested -= print;
        Assert.NotEqual(1, Last().Width);
        tb.ShowPageControls = false;
        Assert.Same(Button(tb, "Find"), Last());
    }

    // Whatever is switched off, a line stands between two things that show: none at an end, no two side by side.
    [AvaloniaFact]
    public void NoLineStandsAlone()
    {
        for (int on = 0; on < 512; on++)
        {
            bool Is(int bit) => (on >> bit & 1) != 0;
            var ed = new RichEditor { Document = Doc(), IsReadOnly = Is(0), AllowTables = Is(1), AllowImages = Is(1) };
            if (Is(2)) ed.FindRequested += (_, _) => { };
            var tb = new RichEditorToolbar { Target = ed, ToolbarLevel = Is(3) ? ToolbarLevel.Maximum : Is(4) ? ToolbarLevel.Normal : ToolbarLevel.Minimal,
                ShowPageControls = Is(5), ShowFileActions = Is(6) };
            if (Is(7)) { tb.LeadingItems.Add(new TextBlock { Text = "L" }); tb.TrailingItems.Add(new TextBlock { Text = "T" }); }
            if (Is(8)) tb.PrintRequested += (_, _) => { };
            string shown = string.Concat(tb._strip!.Children.Where(c => c.IsVisible).Select(c => c is Border { Width: 1 } ? '|' : '#'));
            Assert.False(shown.StartsWith('|') || shown.EndsWith('|') || shown.Contains("||"), $"{on}: {shown}");
        }
    }

    // Two toolbars on one editor: one print.
    [AvaloniaFact]
    public void OneToolbarAnswers()
    {
        var (host, first) = Toolbar(new RichEditor { Document = Doc() });
        int asked = 0;
        var panel = (Panel)first.Parent!;
        for (int i = 0; i < 2; i++)
        {
            var tb = new RichEditorToolbar { Target = host.Editor };
            tb.PrintRequested += (_, _) => asked++;
            panel.Children.Add(tb);
        }
        host.Window.UpdateLayout();
        host.Editor.Focus();
        Assert.False(LeftToTheHost(host, Key.P, RawInputModifiers.Control));
        Assert.Equal(1, asked);
    }

    [AvaloniaFact]
    public void TheView_HasTheSwitchToo()
    {
        var view = new RichEditorView { Document = Doc(), ShowFileActions = false };
        var host = InteractionHost.CreateWithView(view);
        _hosts.Add(host);
        view.Toolbar.ToolbarLevel = ToolbarLevel.Maximum;
        int asked = 0;
        view.PrintRequested += (_, _) => asked++;
        Assert.True(PrintShows(host, view.Toolbar));
        view.Editor.Focus();
        host.Key(Key.P, RawInputModifiers.Control);
        Assert.Equal(1, asked);
        view.ShowPrintAction = false;
        Assert.False(PrintShows(host, view.Toolbar));
        host.Key(Key.P, RawInputModifiers.Control);
        Assert.Equal(1, asked);
    }

    // What is held selected is still so afterwards: the document has nothing to do with these keys.
    [AvaloniaFact]
    public void AKeyOfTheWindows_LeavesAHeldPictureSelected()
    {
        var picture = new ImageBlock { Width = 20, Height = 20 };
        var doc = Doc();
        doc.Blocks.Add(picture);
        doc.Blocks.Add(new Paragraph());
        var (host, tb) = Toolbar(new RichEditor { Document = doc });
        tb.PrintRequested += (_, _) => { };
        host.Editor._selectedBlock = picture;
        host.Key(Key.P, RawInputModifiers.Control);
        host.Key(Key.F6);
        host.Editor.Focus();
        host.Key(Key.F6, RawInputModifiers.Shift);
        Assert.Same(picture, host.Editor._selectedBlock);
        host.Editor.Focus();
        host.Key(Key.Right); // control
        Assert.Null(host.Editor._selectedBlock);
    }

    [AvaloniaFact]
    public async Task AnExportThatFails_SaysSo()
    {
        var (host, tb) = Toolbar(new RichEditor { Document = Doc() });
        int faults = 0;
        void OnFault(object? s, RichEditorFaultEventArgs e) => faults++;
        RichEditorDiagnostics.Reset();
        RichEditorDiagnostics.Fault += OnFault;
        try
        {
            await tb.ExportAsync(() => tb.ExportToAsync("a.json", new System.IO.MemoryStream()));
            Assert.Null(tb._failed); // control
            await tb.ExportAsync(() => tb.ExportToAsync("a.json", () => throw new UnauthorizedAccessException()));
        }
        finally { RichEditorDiagnostics.Fault -= OnFault; }
        host.Pump();
        Assert.True(tb._failed is { IsOpen: true }, "nothing on screen");
        Assert.Equal(RichEditorLocalization.GetString("ExportFailed"), ((TextBlock)tb._failed!.Content!).Text);
        Assert.Equal(1, faults);
        tb._failed.Hide();
        host.Pump();
        Assert.True(host.EditorHasFocus);
    }

    [Fact]
    public void TheNotice_IsInEveryLanguage()
    {
        string was = RichEditorLocalization.Language;
        try
        {
            var said = new[] { "en", "ko", "es" }.Select(l => { RichEditorLocalization.Language = l; return RichEditorLocalization.GetString("ExportFailed"); }).ToArray();
            Assert.Equal(3, said.Distinct().Count());
            Assert.DoesNotContain("ExportFailed", said);
        }
        finally { RichEditorLocalization.Language = was; }
    }

    // ---- F6 ----

    [AvaloniaFact]
    public void F6_LeavesForTheNextControl_AndShiftF6ForTheOneBefore()
    {
        var ed = new RichEditor { Document = Doc() };
        var host = InteractionHost.Create(ed);
        _hosts.Add(host);
        host.Window.Content = null;
        var (before, after) = (new Button { Content = "before" }, new Button { Content = "after" });
        host.Window.Content = new StackPanel { Children = { before, ed, after } };
        host.Window.UpdateLayout();
        string text = ed.ToJson();

        ed.Focus();
        host.Key(Key.Tab); // control: it stays, and indents
        Assert.True(ed.IsFocused);
        ed.Undo();
        Assert.False(LeftToTheHost(host, Key.F6));
        Assert.Same(after, host.FocusedElement);
        ed.Focus();
        Assert.False(LeftToTheHost(host, Key.F6, RawInputModifiers.Shift));
        Assert.Same(before, host.FocusedElement);
        Assert.Equal(text, ed.ToJson());

        ed.Focus();
        ed.IsReadOnly = true; // Tab leaves a viewer: F6 is the host's there
        Assert.True(LeftToTheHost(host, Key.F6));
        Assert.True(ed.IsFocused);
        host.Key(Key.Tab);
        Assert.Same(after, host.FocusedElement);
    }
}
