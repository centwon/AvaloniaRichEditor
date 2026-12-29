using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AvaloniaRichEditor.Controls;

// Built-in find/replace bar for RichEditorView, from the WinUI port (2026-09-19): the library had the search engine
// (FindNext/FindPrev/ReplaceNext/ReplaceAll, highlight-all, the "n/m" position) but no way to reach it. Opened by the
// editor's Ctrl+F (find) / Ctrl+H (find + replace) through RichEditor.FindRequested; Enter = next, Shift+Enter =
// previous, Esc = close. Built lazily in code so a host that never searches pays nothing. A host with its own find
// UI subscribes to RichEditor.FindRequested itself and sets ShowBuiltInFindBar = false.
public partial class RichEditorView
{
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

    internal readonly Border _findBarHost = new() { IsVisible = false, BorderThickness = new Thickness(0, 0, 0, 1) };
    private StackPanel? _findBar;
    internal TextBox? _findBox, _replaceBox;
    internal ToggleButton? _matchCase, _expandReplace;
    internal Grid? _replaceRow;
    private TextBlock? _matchLabel;

    internal Button? _prevBtn, _nextBtn, _closeBtn, _replaceBtn, _replaceAllBtn;

    private static string L(string key) => RichEditorLocalization.GetString(key);

    private void SyncFindBarState()
    {
        if (!_findBarHost.IsVisible) return;
        if (!Editor.AllowFindReplace || !ShowBuiltInFindBar) { CloseFindBar(focusEditor: _findBarHost.IsKeyboardFocusWithin); return; }
        if (_expandReplace != null) _expandReplace.IsVisible = !Editor.IsReadOnly;
        if (Editor.IsReadOnly && _replaceRow != null) SetReplaceVisible(false);
    }

    private void RelocalizeFindBar()
    {
        if (_findBar == null) return;
        if (_findBox != null) { _findBox.PlaceholderText = L("Find"); AutomationProperties.SetName(_findBox, L("Find")); }
        if (_replaceBox != null) { _replaceBox.PlaceholderText = L("Replace"); AutomationProperties.SetName(_replaceBox, L("Replace")); }
        if (_matchCase != null) { ToolTip.SetTip(_matchCase, L("MatchCase")); AutomationProperties.SetName(_matchCase, L("MatchCase")); }
        if (_expandReplace != null) { var t = L("ToggleReplace") + " (Ctrl+H)"; ToolTip.SetTip(_expandReplace, t); AutomationProperties.SetName(_expandReplace, L("ToggleReplace")); }
        if (_prevBtn != null) { ToolTip.SetTip(_prevBtn, L("FindPrevious")); AutomationProperties.SetName(_prevBtn, L("FindPrevious")); }
        if (_nextBtn != null) { ToolTip.SetTip(_nextBtn, L("FindNext") + " (F3)"); AutomationProperties.SetName(_nextBtn, L("FindNext")); }
        if (_closeBtn != null) { ToolTip.SetTip(_closeBtn, L("Cancel")); AutomationProperties.SetName(_closeBtn, L("Cancel")); }
        if (_replaceBtn != null) { _replaceBtn.Content = L("Replace"); ToolTip.SetTip(_replaceBtn, L("Replace")); AutomationProperties.SetName(_replaceBtn, L("Replace")); }
        if (_replaceAllBtn != null) { _replaceAllBtn.Content = L("ReplaceAll"); ToolTip.SetTip(_replaceAllBtn, L("ReplaceAll")); AutomationProperties.SetName(_replaceAllBtn, L("ReplaceAll")); }
    }

    /// <summary>Opens the find bar (with the replace row when <paramref name="withReplace"/> and the editor is
    /// editable) and focuses the query box, pre-filled with the last query.</summary>
    public void ShowFindBar(bool withReplace)
    {
        if (!ShowBuiltInFindBar || !Editor.AllowFindReplace) return;
        BuildFindBar();
        SetReplaceVisible(withReplace && !Editor.IsReadOnly);
        _expandReplace!.IsVisible = !Editor.IsReadOnly; // a viewer cannot replace: no dead chevron
        _findBarHost.IsVisible = true;
        if (string.IsNullOrEmpty(_findBox!.Text) && Editor.LastFindQuery is { } last) _findBox.Text = last;
        Editor.SetFindHighlight(_findBox.Text, _matchCase?.IsChecked == true);
        UpdateMatchLabel();
        // Posted: the bar became visible in this same tick (usually inside the editor's Ctrl+F handler) and is not
        // laid out yet, so an immediate Focus() can be lost and typing keeps going into the document.
        var box = _findBox;
        Dispatcher.UIThread.Post(() => { box.SelectAll(); box.Focus(); });
    }

    /// <summary>Hides the find bar and returns focus to the editor.</summary>
    public void HideFindBar() => CloseFindBar(focusEditor: true);

    // A setting that closes the bar is no reason to take the focus from the host's own box.
    private void CloseFindBar(bool focusEditor)
    {
        _findBarHost.IsVisible = false;
        Editor.ClearFindHighlight(); // the highlight-all overlay lives only while the bar is open
        if (focusEditor) Editor.Focus();
    }

    // The one place that drives the replace row and the chevron together, so Ctrl+H and the chevron never disagree.
    private void SetReplaceVisible(bool show)
    {
        _replaceRow!.IsVisible = show;
        _expandReplace!.IsChecked = show;
        _expandReplace.Content = show ? "▾" : "▸";
    }

    // The "n/m" counter ("m" alone when the selection is not on a match).
    private void UpdateMatchLabel()
    {
        if (_matchLabel == null) return;
        var (cur, total) = Editor.GetFindMatchPosition();
        _matchLabel.Text = total == 0 ? "0" : cur > 0 ? $"{cur}/{total}" : total.ToString();
    }

    private void BuildFindBar()
    {
        if (_findBar != null) return;

        _findBox = new TextBox { PlaceholderText = L("Find"), FontSize = 12 };
        AutomationProperties.SetName(_findBox, L("Find"));
        void ToggleMatchCase()
        {
            if (_matchCase == null) return;
            _matchCase.IsChecked = !(_matchCase.IsChecked == true);
            Editor.SetFindHighlight(_findBox.Text, _matchCase.IsChecked == true);
            UpdateMatchLabel();
        }
        bool HandleCommonFindKeys(KeyEventArgs e)
        {
            if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Alt)
            {
                ToggleMatchCase();
                return true;
            }
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                _findBox.SelectAll();
                _findBox.Focus();
                return true;
            }
            if (e.Key == Key.H && e.KeyModifiers == KeyModifiers.Control && !Editor.IsReadOnly)
            {
                bool show = !(_replaceRow?.IsVisible == true);
                SetReplaceVisible(show);
                if (show) _replaceBox?.Focus();
                else _findBox.Focus();
                return true;
            }
            return false;
        }
        _findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { DoFind(backwards: e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
        };
        // Highlight-all as the user types (browser find); the counter follows.
        _findBox.TextChanged += (_, _) =>
        {
            Editor.SetFindHighlight(_findBox.Text, _matchCase?.IsChecked == true);
            UpdateMatchLabel();
        };

        // Tab reaches the buttons (Replace All could be pressed with the mouse only), but a click leaves the focus in the box
        // it was in (browser / VS Code), or the next Enter would re-press the button instead of searching on.
        static T KeepsFocus<T>(T b) where T : Button
        {
            b.GotFocus += (_, e) => { if (e.NavigationMethod == NavigationMethod.Pointer) e.OldFocusedElement?.Focus(); };
            return b;
        }

        _matchCase = KeepsFocus(new ToggleButton { Content = "Aa", FontSize = 12, Padding = new Thickness(6, 2) });
        ToolTip.SetTip(_matchCase, L("MatchCase"));
        AutomationProperties.SetName(_matchCase, L("MatchCase"));
        _matchCase.Click += (_, _) =>
        {
            Editor.SetFindHighlight(_findBox.Text, _matchCase.IsChecked == true);
            UpdateMatchLabel();
        };

        _matchLabel = new TextBlock { FontSize = 12, MinWidth = 40, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };

        Button Btn(string text, string tip, Action act)
        {
            var b = KeepsFocus(new Button { Content = text, FontSize = 12, Padding = new Thickness(8, 2) });
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => act();
            return b;
        }

        // Leading chevron: expands the replace row in place, so a search started with Ctrl+F need not be reopened.
        _expandReplace = KeepsFocus(new ToggleButton { Content = "▸", FontSize = 12, Padding = new Thickness(6, 2) });
        ToolTip.SetTip(_expandReplace, L("ToggleReplace") + " (Ctrl+H)");
        AutomationProperties.SetName(_expandReplace, L("ToggleReplace"));
        _expandReplace.Click += (_, _) =>
        {
            bool show = _expandReplace.IsChecked == true && !Editor.IsReadOnly;
            SetReplaceVisible(show);
            if (show) _replaceBox?.Focus();
        };

        // The box gives way in a narrow window; at a fixed 200 it pushed the close button out of sight below 400 px.
        static Grid Row(TextBox box, params Control[] controls)
        {
            var row = new Grid();
            foreach (var c in controls)
            {
                row.ColumnDefinitions.Add(ReferenceEquals(c, box) ? new ColumnDefinition(1, GridUnitType.Star) { MaxWidth = 204 } : new ColumnDefinition(GridLength.Auto));
                Grid.SetColumn(c, row.Children.Count);
                c.Margin = new Thickness(0, 0, 4, 0);
                row.Children.Add(c);
            }
            return row;
        }

        _prevBtn = Btn("◀", L("FindPrevious"), () => DoFind(backwards: true));
        _nextBtn = Btn("▶", L("FindNext") + " (F3)", () => DoFind(backwards: false));
        _closeBtn = Btn("✕", L("Cancel"), HideFindBar);
        var findRow = Row(_findBox, _expandReplace, _findBox, _matchLabel, _prevBtn, _nextBtn, _matchCase, _closeBtn);

        _replaceBox = new TextBox { PlaceholderText = L("Replace"), FontSize = 12 };
        AutomationProperties.SetName(_replaceBox, L("Replace"));
        _replaceBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { DoReplace(); e.Handled = true; }
        };

        _replaceBtn = Btn(L("Replace"), L("Replace"), DoReplace);
        _replaceAllBtn = Btn(L("ReplaceAll"), L("ReplaceAll"), DoReplaceAll);
        _replaceRow = Row(_replaceBox, _replaceBox, _replaceBtn, _replaceAllBtn);

        _findBar = new StackPanel { Spacing = 4, Margin = new Thickness(8, 6) };
        _findBar.Children.Add(findRow);
        _findBar.Children.Add(_replaceRow);
        // From anywhere in the bar, its buttons too. F3: after Enter the focus stays in the box, so F3 never reached the
        // editor's own handler and did nothing (live check, 2026-09-19).
        _findBar.KeyDown += (_, e) =>
        {
            if (e.Key == Key.F3) { DoFind(backwards: e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
            else if (HandleCommonFindKeys(e)) { e.Handled = true; }
            else if (e.Key == Key.Escape) { HideFindBar(); e.Handled = true; }
        };
        // Tab goes from one box to the other, as it did, and then to the buttons.
        KeyboardNavigation.SetTabNavigation(_findBar, KeyboardNavigationMode.Local);
        int tab = 0;
        foreach (var c in new Control[] { _findBox, _replaceBox, _replaceBtn, _replaceAllBtn, _prevBtn, _nextBtn, _matchCase, _closeBtn, _expandReplace })
            c.TabIndex = tab++;
        _findBarHost.Child = _findBar;
        _findBarHost.BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
        _findBarHost.Background = new SolidColorBrush(Color.FromArgb(10, 0, 0, 0));
    }

    private void DoFind(bool backwards)
    {
        string q = _findBox?.Text ?? "";
        if (q.Length == 0) return;
        bool mc = _matchCase?.IsChecked == true;
        if (backwards) Editor.FindPrev(q, mc); else Editor.FindNext(q, mc);
        UpdateMatchLabel();
    }

    private void DoReplace()
    {
        string q = _findBox?.Text ?? "";
        if (q.Length == 0 || Editor.IsReadOnly) return;
        Editor.ReplaceNext(q, _replaceBox?.Text ?? "", _matchCase?.IsChecked == true);
        UpdateMatchLabel();
    }

    private void DoReplaceAll()
    {
        string q = _findBox?.Text ?? "";
        if (q.Length == 0 || Editor.IsReadOnly) return;
        Editor.ReplaceAll(q, _replaceBox?.Text ?? "", _matchCase?.IsChecked == true);
        UpdateMatchLabel();
    }
}
