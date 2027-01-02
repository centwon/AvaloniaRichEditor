using Avalonia;

namespace AvaloniaRichEditor.Controls;

// The view's find bar: a RichEditorFindBar above its editor. A host with its own find UI subscribes to
// RichEditor.FindRequested itself and sets ShowBuiltInFindBar = false.
public partial class RichEditorView
{
    internal RichEditorFindBar FindBar { get; } = new();

    /// <inheritdoc cref="ShowBuiltInFindBar"/>
    public static readonly StyledProperty<bool> ShowBuiltInFindBarProperty =
        AvaloniaProperty.Register<RichEditorView, bool>(nameof(ShowBuiltInFindBar), true);

    /// <summary>When false, Ctrl+F/Ctrl+H do not open the built-in bar (for hosts with their own find UI subscribed
    /// to <see cref="RichEditor.FindRequested"/>). Default true.</summary>
    public bool ShowBuiltInFindBar
    {
        get => GetValue(ShowBuiltInFindBarProperty);
        set => SetValue(ShowBuiltInFindBarProperty, value);
    }

    /// <summary>Opens the find bar (with the replace row when <paramref name="withReplace"/> and the editor is
    /// editable) and focuses the query box, pre-filled with the last query.</summary>
    public void ShowFindBar(bool withReplace) => FindBar.Open(withReplace);

    /// <summary>Hides the find bar and returns focus to the editor.</summary>
    public void HideFindBar() => FindBar.Close();
}
