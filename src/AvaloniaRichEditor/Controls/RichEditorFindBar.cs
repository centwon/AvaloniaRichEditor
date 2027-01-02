using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AvaloniaRichEditor.Controls;

/// <summary>A find and replace bar for a <see cref="RichEditor"/>. Put it where it is to appear, above the editor as a rule,
/// and set <see cref="Target"/>: Ctrl+F and Ctrl+H in the editor and the Find button of a <see cref="RichEditorToolbar"/>
/// then open it. Enter and F3 find the next match, Shift with them the one before, and Esc closes the bar. It takes no
/// room while it is closed. <see cref="RichEditorView"/> has one of its own.</summary>
// Built lazily in code, so a host that never searches pays nothing.
public sealed class RichEditorFindBar : UserControl
{
    // The bar itself: a host's own IsVisible stays the host's.
    internal readonly Border _findBarHost = new()
    {
        IsVisible = false,
        BorderThickness = new Thickness(0, 0, 0, 1),
        BorderBrush = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
        Background = new SolidColorBrush(Color.FromArgb(10, 0, 0, 0)),
    };
    private StackPanel? _findBar;
    internal TextBox? _findBox, _replaceBox;
    internal ToggleButton? _matchCase, _expandReplace;
    internal Grid? _replaceRow;
    private TextBlock? _matchLabel;

    internal Button? _prevBtn, _nextBtn, _closeBtn, _replaceBtn, _replaceAllBtn;

    /// <summary>Creates the bar. Assign <see cref="Target"/> to connect it to an editor.</summary>
    public RichEditorFindBar() => Content = _findBarHost;

    /// <inheritdoc cref="Target"/>
    public static readonly StyledProperty<RichEditor?> TargetProperty =
        AvaloniaProperty.Register<RichEditorFindBar, RichEditor?>(nameof(Target));

    /// <summary>The editor this bar searches. While one is set, the bar answers its
    /// <see cref="RichEditor.FindRequested"/>. Another editor, or none, closes the bar.</summary>
    public RichEditor? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    /// <summary>Whether the bar is open.</summary>
    public bool IsOpen => _findBarHost.IsVisible;

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TargetProperty) return;
        if (change.GetOldValue<RichEditor?>() is { } old) Shut(old);
        if (this.IsAttachedToVisualTree()) Subscribe(change.GetNewValue<RichEditor?>());
    }

    private RichEditor? _subscribed;

    // While it is shown, as the toolbar does: the editor kept one that never was, and a bar off the screen answers nothing.
    private void Subscribe(RichEditor? target)
    {
        if (ReferenceEquals(_subscribed, target)) return;
        if (_subscribed is { } old)
        {
            old.FindRequested -= OnFindRequested;
            old.PropertyChanged -= OnTargetPropertyChanged;
            old.SelectionChanged -= OnTargetChanged;
            old.TextChanged -= OnTargetChanged;
        }
        _subscribed = target;
        if (target == null) return;
        target.FindRequested += OnFindRequested;
        target.PropertyChanged += OnTargetPropertyChanged;
        target.SelectionChanged += OnTargetChanged;
        target.TextChanged += OnTargetChanged;
    }

    private void OnFindRequested(object? sender, bool withReplace) => Open(withReplace);

    private void OnTargetPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RichEditor.IsReadOnlyProperty || e.Property == RichEditor.AllowFindReplaceProperty) SyncFindBarState();
    }

    private void OnTargetChanged(object? sender, EventArgs e) { if (IsOpen) UpdateMatchLabel(); }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RichEditorLocalization.LanguageChanged += OnLanguageChanged;
        Subscribe(Target);
        // What changed while it was off the screen raised nothing here.
        RelocalizeFindBar();
        SyncFindBarState();
        if (IsOpen) UpdateMatchLabel();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        RichEditorLocalization.LanguageChanged -= OnLanguageChanged;
        Subscribe(null);
    }

    // Raised on whatever thread switched the language.
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) RelocalizeFindBar();
        else Dispatcher.UIThread.Post(RelocalizeFindBar);
    }

    private static string L(string key) => RichEditorLocalization.GetString(key);

    private void SyncFindBarState()
    {
        if (Target is not { } editor || !IsOpen) return;
        if (!editor.AllowFindReplace) { Shut(editor); return; }
        if (_expandReplace != null) _expandReplace.IsVisible = !editor.IsReadOnly;
        if (editor.IsReadOnly && _replaceRow != null) SetReplaceVisible(false);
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

    /// <summary>Opens the bar, with the replace row when <paramref name="withReplace"/> and the editor can be edited, and
    /// puts the focus in its box, which holds the last query. Does nothing without a <see cref="Target"/>, or with one whose
    /// <see cref="RichEditor.AllowFindReplace"/> is off.</summary>
    public void Open(bool withReplace)
    {
        if (Target is not { AllowFindReplace: true } editor) return;
        BuildFindBar();
        SetReplaceVisible(withReplace && !editor.IsReadOnly);
        _expandReplace!.IsVisible = !editor.IsReadOnly; // a viewer cannot replace: no dead chevron
        _findBarHost.IsVisible = true;
        if (string.IsNullOrEmpty(_findBox!.Text) && editor.LastFindQuery is { } last) _findBox.Text = last;
        Highlight();
        // Posted: the bar became visible in this same tick (usually inside the editor's Ctrl+F handler) and is not
        // laid out yet, so an immediate Focus() can be lost and typing keeps going into the document.
        var box = _findBox;
        Dispatcher.UIThread.Post(() => { box.SelectAll(); box.Focus(); });
    }

    /// <summary>Closes the bar and returns the focus to the editor.</summary>
    public void Close()
    {
        if (Target is { } editor) Close(editor, focusEditor: true);
    }

    // Closed by a setting: no reason to take the focus from the host's own box.
    private void Shut(RichEditor editor)
    {
        if (IsOpen) Close(editor, focusEditor: _findBarHost.IsKeyboardFocusWithin);
    }

    private void Close(RichEditor editor, bool focusEditor)
    {
        _findBarHost.IsVisible = false;
        editor.ClearFindHighlight(); // the highlight-all overlay lives only while the bar is open
        if (focusEditor) editor.Focus();
    }

    // The one place that drives the replace row and the chevron together, so Ctrl+H and the chevron never disagree.
    private void SetReplaceVisible(bool show)
    {
        _replaceRow!.IsVisible = show;
        _expandReplace!.IsChecked = show;
        _expandReplace.Content = show ? "▾" : "▸";
    }

    // Every match of the query as it stands, and the counter with them.
    private void Highlight()
    {
        Target?.SetFindHighlight(_findBox?.Text, _matchCase?.IsChecked == true);
        UpdateMatchLabel();
    }

    // The "n/m" counter ("m" alone when the selection is not on a match).
    private void UpdateMatchLabel()
    {
        if (_matchLabel == null || Target is not { } editor) return;
        var (cur, total) = editor.GetFindMatchPosition();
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
            Highlight();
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
            if (e.Key == Key.H && e.KeyModifiers == KeyModifiers.Control && Target is { IsReadOnly: false })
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
            Highlight();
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
            Highlight();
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
            bool show = _expandReplace.IsChecked == true && Target is { IsReadOnly: false };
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
        _closeBtn = Btn("✕", L("Cancel"), Close);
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
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        // Tab goes from one box to the other, as it did, and then to the buttons.
        KeyboardNavigation.SetTabNavigation(_findBar, KeyboardNavigationMode.Local);
        int tab = 0;
        foreach (var c in new Control[] { _findBox, _replaceBox, _replaceBtn, _replaceAllBtn, _prevBtn, _nextBtn, _matchCase, _closeBtn, _expandReplace })
            c.TabIndex = tab++;
        _findBarHost.Child = _findBar;
    }

    private void DoFind(bool backwards)
    {
        string q = _findBox?.Text ?? "";
        if (q.Length == 0 || Target is not { } editor) return;
        bool mc = _matchCase?.IsChecked == true;
        if (backwards) editor.FindPrev(q, mc); else editor.FindNext(q, mc);
        UpdateMatchLabel();
    }

    private void DoReplace()
    {
        string q = _findBox?.Text ?? "";
        if (q.Length == 0 || Target is not { IsReadOnly: false } editor) return;
        editor.ReplaceNext(q, _replaceBox?.Text ?? "", _matchCase?.IsChecked == true);
        UpdateMatchLabel();
    }

    private void DoReplaceAll()
    {
        string q = _findBox?.Text ?? "";
        if (q.Length == 0 || Target is not { IsReadOnly: false } editor) return;
        editor.ReplaceAll(q, _replaceBox?.Text ?? "", _matchCase?.IsChecked == true);
        UpdateMatchLabel();
    }
}
