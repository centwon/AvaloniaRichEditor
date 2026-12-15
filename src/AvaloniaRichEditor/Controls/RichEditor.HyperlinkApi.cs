using System;
using Avalonia;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

/// <summary>Event data for <see cref="RichEditor.HyperlinkClicked"/>.</summary>
public sealed class HyperlinkClickedEventArgs : EventArgs
{
    /// <summary>Creates event data for the clicked link address.</summary>
    public HyperlinkClickedEventArgs(string uri) => Uri = uri ?? throw new ArgumentNullException(nameof(uri));

    /// <summary>The link address (<see cref="Run.NavigateUri"/>) that was activated.</summary>
    public string Uri { get; }

    /// <summary>Set to <see langword="true"/> to stop the editor from opening the address with the system shell.</summary>
    public bool Handled { get; set; }
}

/// <summary>
///     Public hyperlink / selection helpers, so a host can build its own link UI (a toolbar button, a menu on
///     a clicked link) instead of relying on the built-in context menu.
/// </summary>
public partial class RichEditor
{
    /// <summary>Raised when a hyperlink is clicked or opened (via click, context menu, or
    /// <see cref="OpenLinkAtCaretAsync"/>), before the editor launches it with the system shell. Set
    /// <see cref="HyperlinkClickedEventArgs.Handled"/> to <see langword="true"/> to handle custom schemes or override
    /// the default browser launch.</summary>
    public event EventHandler<HyperlinkClickedEventArgs>? HyperlinkClicked;

    internal bool CanActivateLink(string? url) => !string.IsNullOrEmpty(url) && (IsOpenableUrl(url) || HyperlinkClicked != null);

    private void ActivateLink(string url)
    {
        var handler = HyperlinkClicked;
        if (handler != null)
        {
            var args = new HyperlinkClickedEventArgs(url);
            handler(this, args);
            if (args.Handled) return;
        }
        OpenUrl(url);
    }
    /// <summary>
    ///     <see langword="true" /> when text, or a block of table cells, is selected.
    ///     A caret with no selection is <see langword="false" />.
    /// </summary>
    public bool HasSelection => HasTextOrCellSelection;

    /// <summary>
    ///     Returns the target of the link under <paramref name="point" />, or <see langword="null" /> when there is
    ///     no link there. The point is relative to this editor, as <c>e.GetPosition(editor)</c> gives it.
    /// </summary>
    public string? GetHyperlinkAt(Point point)
    {
        var uri = GetLinkRunAtPoint(MapViewToDoc(point))?.NavigateUri;
        return string.IsNullOrEmpty(uri) ? null : uri;
    }

    /// <summary>
    ///     Links the selection to <paramref name="url" /> — or, with no selection, the word at the caret, like the
    ///     other formatting commands. The address is trimmed; <see langword="null" />, empty or blank removes the
    ///     link. Does nothing when the editor is read-only.
    /// </summary>
    public void SetHyperlink(string? url) => SetHyperlink(NormalizeLinkUrl(url), null);

    /// <summary>
    ///     Changes the target of the link under <paramref name="point" /> to <paramref name="url" />, or removes the
    ///     link when it is <see langword="null" />, empty or blank (the address is trimmed). The selection is left
    ///     as it is. The point is relative to this editor, as <c>e.GetPosition(editor)</c> gives it.
    /// </summary>
    /// <returns><see langword="false" /> when there is no link at that point or the editor is read-only.</returns>
    public bool TrySetHyperlinkAt(Point point, string? url)
    {
        if (Document == null || IsReadOnly) return false;
        if (GetLinkRunAtPoint(MapViewToDoc(point)) is not { NavigateUri.Length: > 0 } run) return false;
        url = NormalizeLinkUrl(url);
        if (run.NavigateUri == url) return true; // unchanged: no empty undo step
        PushUndo();
        run.NavigateUri = url;
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    // Same rule as the WinUI port: a blank address removes the link, any other is trimmed.
    private static string? NormalizeLinkUrl(string? url) => string.IsNullOrWhiteSpace(url) ? null : url.Trim();
}
