using System;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

/// <summary>
/// Optional formatting toolbar for <see cref="RichEditor"/> (roadmap N3.6). Point <see cref="Target"/>
/// at an editor and the toolbar drives it through the editor's public commands, reflects the caret's
/// formatting on its buttons (via <see cref="RichEditor.StatusChanged"/> + <see cref="RichEditor.GetCaretFormat"/>),
/// and follows the editor's feature flags: <see cref="RichEditor.AllowImages"/>/<see cref="RichEditor.AllowTables"/>
/// hide the insert buttons and <see cref="RichEditor.IsReadOnly"/> hides the whole toolbar.
/// Labels/tooltips come from <see cref="RichEditorLocalization"/>. Layout/placement is up to the host —
/// this control is only the strip itself. App-shell concerns (save/open, zoom, printing) are deliberately
/// out of scope.
/// <para>No button in the strip takes focus — including buttons the host adds through
/// <see cref="LeadingItems"/>/<see cref="TrailingItems"/>, whose <c>Focusable</c> is cleared as well.
/// The caret is only painted while the editor is focused, so a focus grab would hide it and send the next
/// keystroke to the button. A picker's popup (colour, table, list markers, line spacing) does take focus
/// while it is open, and focus returns to <see cref="Target"/> when it closes.</para>
/// </summary>
public partial class RichEditorToolbar : UserControl
{
    /// <inheritdoc cref="Target"/>
    public static readonly StyledProperty<RichEditor?> TargetProperty =
        AvaloniaProperty.Register<RichEditorToolbar, RichEditor?>(nameof(Target));

    /// <summary>The editor this toolbar drives. The toolbar is hidden while this is null.</summary>
    public RichEditor? Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    /// <summary>Host controls shown at the start of the strip, before the formatting buttons (e.g.
    /// app-shell actions like save/open). Add/remove controls and the toolbar rebuilds. They share the
    /// strip's wrapping, so the whole toolbar stays a single row that wraps together when narrow.</summary>
    public AvaloniaList<Control> LeadingItems { get; } = new();

    /// <summary>Host controls shown at the end of the strip, after the formatting buttons (e.g. zoom).</summary>
    public AvaloniaList<Control> TrailingItems { get; } = new();

    // Immutable, like the editor's SelectionBrush default: a plain SolidColorBrush is an AvaloniaObject
    // and takes the thread affinity of whoever runs this static initializer, so one shared across every
    // toolbar in the process throws "the calling thread cannot access this object" the moment a second
    // UI thread paints with it. Nothing here mutates or binds these, so the immutable form is a drop-in.
    private static readonly IBrush ActiveBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#90CAF9"));

    // Controls that reflect caret state (assigned in Build).
    internal Button? _boldBtn, _italicBtn, _underlineBtn, _strikeBtn, _bulletBtn, _numberBtn, _quoteBtn, _undoBtn, _redoBtn;
    internal ComboBox? _fontCombo, _sizeCombo, _headingCombo, _alignCombo;
    internal TextBox? _spacingBox; // editable line-spacing %, reflects/sets the caret paragraph
    private TextBlock? _bulletPreview, _numberPreview; // current list marker shown in the list combo boxes
    private static readonly int[] SpacingPercents = { 100, 110, 120, 130, 150, 160, 180, 200, 250, 300 };

    private static double[] _fontSizes = { 8, 9, 10, 11, 12, 14, 16, 18, 20, 24, 28, 36, 48, 72 };

    /// <summary>The font sizes (in points) offered by the toolbar's size combo. Hosts can replace this
    /// array to customize the options.
    /// <para>Read while the strip is being built, so assign it BEFORE creating the toolbar. An existing
    /// toolbar keeps the sizes it was built with until something rebuilds it.</para></summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException">The array is empty, or holds a size that is not a positive
    /// finite number.</exception>
    public static double[] FontSizes
    {
        get => _fontSizes;
        // Validated here rather than at the point of use: the array is consumed while the toolbar builds
        // itself, so a bad value would otherwise surface as a crash inside the build with nothing
        // pointing back at the assignment that caused it.
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length == 0)
                throw new ArgumentException("At least one font size is required.", nameof(value));
            foreach (double pt in value)
                if (!double.IsFinite(pt) || pt <= 0)
                    throw new ArgumentException($"Font size must be a positive finite number, was {pt}.", nameof(value));
            _fontSizes = value;
        }
    }

    // The combo matches its selection by ITEM TEXT (SelectByContent), so the item labels and the value
    // reflected back from the caret must be formatted by the same function — otherwise a size that is
    // not a whole number can never show as selected. Invariant so the round trip does not depend on the
    // decimal separator of the current culture.
    private static string SizeText(double pt)
        => pt.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    internal Control? _tableBtn, _imageBtn, _dividerBtn, _findBtn;
    // Color-picker faces, synced to the caret's run: either a swatch bar under the built-in glyph,
    // or (with a host icon) a wrapper whose Foreground tints the icon's colour-inheriting layers.
    private Border? _colorSwatch, _highlightSwatch;
    private ContentControl? _colorIconHost, _highlightIconHost;

    // Immutable for the same reason as ActiveBrush — see the note there.
    private static readonly IBrush NoColorBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#DDDDDD"));
    private static readonly IBrush DimInk = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#BFC3C7")); // inactive list marker

    // Shows `brush` as the picker's current colour, whichever face style is in use.
    private void ReflectPickerColor(bool highlight, IBrush brush)
    {
        if (highlight)
        {
            if (_highlightSwatch != null) _highlightSwatch.Background = brush;
            if (_highlightIconHost != null) _highlightIconHost.Foreground = brush;
        }
        else
        {
            if (_colorSwatch != null) _colorSwatch.Background = brush;
            if (_colorIconHost != null) _colorIconHost.Foreground = brush;
        }
    }
    private bool _suppress; // guards combo SelectionChanged while syncing toolbar -> caret state

    private static string Loc(string key) => RichEditorLocalization.GetString(key);

    /// <summary>Creates the toolbar. Assign <see cref="Target"/> to connect it to an editor.</summary>
    public RichEditorToolbar()
    {
        // Disabled buttons (undo/redo) dim via opacity instead of the theme's grey fill, which
        // reads as a stray box on this flat transparent strip.
        Styles.Add(new Style(x => x.OfType<Button>().Class(":disabled"))
        {
            Setters = { new Setter(OpacityProperty, 0.35) },
        });
        Styles.Add(new Style(x => x.OfType<Button>().Class(":disabled").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
        });
        // Host item slots: changing them rebuilds the strip so they sit inline with the formatting buttons.
        LeadingItems.CollectionChanged += (_, _) => { Build(); Sync(); };
        TrailingItems.CollectionChanged += (_, _) => { Build(); Sync(); };
        Build();
    }

    internal RichEditor? _subscribedTarget;

    private void SubscribeTarget(RichEditor? rt)
    {
        if (ReferenceEquals(_subscribedTarget, rt)) return;
        UnsubscribeTarget();
        if (rt == null) return;
        rt.StatusChanged += OnTargetStatusChanged;
        rt.PropertyChanged += OnTargetPropertyChanged;
        rt.FindUiChanged += OnTargetFindUiChanged;
        rt.PrintAsked += OnTargetPrintAsked;
        _subscribedTarget = rt;
    }

    private void UnsubscribeTarget()
    {
        if (_subscribedTarget is not { } old) return;
        old.StatusChanged -= OnTargetStatusChanged;
        old.PropertyChanged -= OnTargetPropertyChanged;
        old.FindUiChanged -= OnTargetFindUiChanged;
        old.PrintAsked -= OnTargetPrintAsked;
        _subscribedTarget = null;
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RichEditorLocalization.LanguageChanged += OnLanguageChanged;
        SubscribeTarget(Target);
        // While detached the strip hears no language or target change, so on attach rebuild it if what it was built
        // from changed meanwhile (e.g. a tab switch) — and only then: the constructor/Target already built it, and a
        // rebuild on every attach built the first strip twice. Allow* changes need no rebuild, only the flags.
        if (!Equals(_builtFor, BuildInputs())) Build();
        else ApplyFlags();
        Sync();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        RichEditorLocalization.LanguageChanged -= OnLanguageChanged;
        UnsubscribeTarget();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // The event is raised on whatever thread set the language, and rebuilding the strip creates
        // Avalonia controls — thread-affine objects. A host that switches language from a background
        // thread (or any worker) would otherwise take down the app on "the calling thread cannot access
        // this object"; hop to the UI thread instead.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnLanguageChanged(sender, e));
            return;
        }
        Build();
        Sync();
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ToolbarLevelProperty || change.Property == ShowPageControlsProperty
            || change.Property == ShowFileActionsProperty || change.Property == ShowPrintActionProperty)
        {
            Build();
            Sync();
        }
        if (change.Property == TargetProperty)
        {
            if (this.IsAttachedToVisualTree()) SubscribeTarget(change.NewValue as RichEditor); // else on attach: the editor kept one never shown
            Build(); // font list comes from the target, so rebuild
            Sync();
        }
    }

    private void OnTargetStatusChanged(object? sender, EventArgs e) => Sync();

    private void OnTargetPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == RichEditor.FontFamilyChoicesProperty) { Build(); Sync(); }
        else if (e.Property == RichEditor.IsReadOnlyProperty) { Build(); Sync(); } // editable vs view toolbar differ structurally
        else if (e.Property == RichEditor.ViewModeProperty) { Build(); Sync(); } // the paper fields come and go with page view
        else if (e.Property == RichEditor.AllowImagesProperty
              || e.Property == RichEditor.AllowTablesProperty
              || e.Property == RichEditor.AllowFindReplaceProperty) ApplyFlags();
        else if (e.Property == RichEditor.DefaultFontSizeProperty) Sync(); // text with no size of its own shows it
        else if (e.Property == RichEditor.PageSizeProperty
              || e.Property == RichEditor.PageOrientationProperty
              || e.Property == RichEditor.PageMarginProperty
              || e.Property == RichEditor.ShowPageBoundariesProperty) SyncPage();
    }

    // A picker's popup takes focus while it is open, so the caret stops being painted and the next
    // keystroke would go to whatever the popup left focused. Hand focus back to the editor on close —
    // the same guarantee the strip's buttons give by refusing focus outright.
    // `content`, when given, is built the first time the picker opens: the panels behind the pickers (two 40-swatch
    // palettes, an 80-cell table grid, the list and spacing menus) were over half of each strip build, built again with
    // every rebuild and kept alive though most are never opened (2026-11-09).
    private Flyout PickerFlyout(Flyout f, Func<Control>? content = null)
    {
        if (content != null) f.Opening += (_, _) => f.Content ??= content();
        f.Closed += (_, _) => Target?.Focus();
        return f;
    }

    // Clears Focusable on every Button in a built subtree. Host-supplied Leading/TrailingItems are walked
    // too: they sit in the same strip, so a focus grab there hides the caret just the same.
    private static void DisableButtonFocus(Control c)
    {
        if (c is Button b) b.Focusable = false;
        if (ToolTip.GetTip(c) is string tip && !string.IsNullOrEmpty(tip)
            && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(c)))
            Avalonia.Automation.AutomationProperties.SetName(c, tip);
        foreach (var child in Avalonia.LogicalTree.LogicalExtensions.GetLogicalChildren(c))
            if (child is Control cc) DisableButtonFocus(cc);
    }

    // ---------------- UI construction ----------------

    // What a strip is built from that change events report only while attached (see OnAttachedToVisualTree).
    private (string Language, RichEditor? Target, bool ReadOnly, RichEditorViewMode ViewMode, object? Fonts) _builtFor;
    private (string, RichEditor?, bool, RichEditorViewMode, object?) BuildInputs()
        => (RichEditorLocalization.Language, Target, Target?.IsReadOnly == true,
            Target?.ViewMode ?? default, Target?.FontFamilyChoices);

    private void Build()
    {
        _builtFor = BuildInputs();
        var items = new System.Collections.Generic.List<Control>();
        void Add(Control c) => items.Add(c);

        Button Btn(object content, string tip, Action click, RichEditorIcon? icon = null)
        {
            // Icon precedence: host override (RichEditorIcons.Provider) > built-in vector glyph
            // (ToolbarIcons) > styled-text fallback (`content`, for letter-conventional buttons).
            var resolved = (icon is { } k ? RichEditorIcons.TryCreate(k) : null)
                          ?? (icon is { } vk ? ToolbarIcons.Create(vk) : null);
            var b = new Button
            {
                Content = resolved ?? content,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
                // Icon buttons get tighter padding so the larger (20px) glyph keeps the same button size
                // the letter buttons (B/I/U/S) have with their original padding.
                Padding = resolved != null ? new Thickness(7, 3) : new Thickness(9, 5),
                Margin = new Thickness(1, 0),
                MinWidth = 30,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => { click(); Sync(); };
            return b;
        }
        ComboBox Combo(string tip, double minWidth = 0)
        {
            var cb = new ComboBox
            {
                Margin = new Thickness(2, 0),
                MinHeight = 28,
                MinWidth = minWidth,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                // The Fluent theme's default combo border is much darker than the rest of the strip.
                BorderBrush = new SolidColorBrush(Color.Parse("#DCDCDC")),
            };
            ToolTip.SetTip(cb, tip);
            // A combo legitimately needs focus while its list is open, so it can't simply refuse it like
            // the buttons do. Hand focus back once the dropdown closes — doing it on SelectionChanged
            // instead would yank focus away while arrowing through an open list.
            cb.DropDownClosed += (_, _) => Target?.Focus();
            return cb;
        }
        Control FindButton() => Btn("🔎", Loc("Find") + " (" + RichEditorShortcuts.Display(RichEditorShortcutId.Find) + ")",
            () => Target?.RaiseFindRequested(false), RichEditorIcon.Find);

        Control Div() => new Border
        {
            Tag = Line,
            Width = 1, Height = 22, Margin = new Thickness(6, 4),
            Background = new SolidColorBrush(Color.Parse("#DCDCDC")),
            VerticalAlignment = VerticalAlignment.Center,
        };

        // Reset reflected controls to null so Sync() null-guards whatever subset this level builds.
        _undoBtn = _redoBtn = _boldBtn = _italicBtn = _underlineBtn = _strikeBtn = _bulletBtn = _numberBtn = _quoteBtn = null;
        _fontCombo = _sizeCombo = _headingCombo = _alignCombo = null;
        _spacingBox = null; _bulletPreview = _numberPreview = null;
        _tableBtn = _imageBtn = _dividerBtn = _findBtn = null;
        _zoomCombo = _paperCombo = _orientCombo = null; _exportBtn = _importBtn = _printBtn = null;
        _marginBox = null; _marginLabel = null; _marginItems.Clear();
        _colorSwatch = _highlightSwatch = null; _colorIconHost = _highlightIconHost = null;

        // No target, no strip: the toolbar is hidden then (ApplyFlags) and the target's arrival rebuilds it, so a toolbar
        // made before its editor is assigned builds once instead of once per property (each build is a whole strip).
        if (Target == null) { Content = null; ApplyFlags(); return; }

        bool ro = Target?.IsReadOnly == true;
        var lvl = EffectiveLevel();
        bool normal = lvl >= ToolbarLevel.Normal;
        bool maximum = lvl >= ToolbarLevel.Maximum;

        if (ro)
        {
            // Read-only = view toolbar: find + page/zoom + Export/Print (no editing controls; Import hidden).
            // Find only reads, so a viewer keeps it.
            _findBtn = FindButton();
            Add(_findBtn);
            if (ShowPageControls) { Add(Div()); BuildPageControls(items); }
            if (ShowFileActions) { Add(Div()); BuildFileActions(items); }
            if (ShowPrintAction) BuildPrintAction(items, Div);
        }
        else
        {

        // Undo/redo lead the strip (quick-access convention), so they keep a stable spot regardless
        // of how the rest wraps.
        _undoBtn = Btn("↶", Loc("Undo") + " (Ctrl+Z)", () => Target?.Undo(), RichEditorIcon.Undo);
        _redoBtn = Btn("↷", Loc("Redo") + " (Ctrl+Y)", () => Target?.Redo(), RichEditorIcon.Redo);
        Add(_undoBtn); Add(_redoBtn);
        Add(Div());

        // Character toggles
        _boldBtn = Btn(new TextBlock { Text = "B", FontWeight = FontWeight.Bold }, Loc("Bold") + " (Ctrl+B)", () => Target?.ToggleBold(), RichEditorIcon.Bold);
        _italicBtn = Btn(new TextBlock { Text = "I", FontStyle = FontStyle.Italic }, Loc("Italic") + " (Ctrl+I)", () => Target?.ToggleItalic(), RichEditorIcon.Italic);
        _underlineBtn = Btn(new TextBlock { Text = "U", TextDecorations = TextDecorations.Underline }, Loc("Underline") + " (Ctrl+U)", () => Target?.ToggleUnderline(), RichEditorIcon.Underline);
        _strikeBtn = Btn(new TextBlock { Text = "S", TextDecorations = TextDecorations.Strikethrough }, Loc("Strikethrough"), () => Target?.ToggleStrikethrough(), RichEditorIcon.Strikethrough);
        // Format painter is available via StartFormatPainter()/the API; no toolbar button (rarely used).
        Add(_boldBtn); Add(_italicBtn); Add(_underlineBtn); Add(_strikeBtn);
        Add(Div());

        // Color pickers (Normal+)
        if (normal)
        {
            Add(BuildColorButton(highlight: false));
            Add(BuildColorButton(highlight: true));
            Add(Div());
        }

        // Font family (Normal+, from the target's host-overridable list) + size (Minimal). Plain string items + an
        // ItemTemplate that renders each name in its own font: Avalonia applies the same template to
        // the closed selection box, so the chosen font shows in its own typeface there too. Crucially
        // the FontFamily lives on each item's TextBlock — scoped to the combo, so it never leaks to the
        // rest of the toolbar (which is what made the whole strip change font with ComboBoxItem faces).
        if (normal)
        {
        _fontCombo = Combo(Loc("FontFamily"), 120);
        // The closed selection box drives this template with a null value when nothing is selected,
        // so guard the empty case (new FontFamily(null) throws). Recycling must stay OFF: the template
        // derives FontFamily from the data at build time (not via a binding), so a recycled TextBlock
        // would keep the previously built font when the selected name changes.
        _fontCombo.ItemTemplate = new FuncDataTemplate<string>(
            (name, _) => new TextBlock
            {
                Text = name,
                FontFamily = string.IsNullOrEmpty(name) ? FontFamily.Default : new FontFamily(name)
            });
        foreach (var f in Target?.FontFamilyChoices ?? Array.Empty<string>())
            _fontCombo.Items.Add(f);
        _fontCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || _fontCombo.SelectedItem is not string fam) return;
            Target?.SetFontFamily(fam);
        };
        ReapplyOnRepick(_fontCombo, item => Target?.SetFontFamily((string)item));
        Add(_fontCombo);
        }

        _sizeCombo = Combo(Loc("FontSize"), 60);
        // Font sizes are points (pt). Body default is 10pt; range ~6–72.
        foreach (var s in FontSizes)
            _sizeCombo.Items.Add(new ComboBoxItem { Content = SizeText(s) });
        void ApplySize(object? item)
        {
            if (double.TryParse((item as ComboBoxItem)?.Content?.ToString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double size))
                Target?.SetFontSize(size);
        }
        _sizeCombo.SelectionChanged += (_, _) => { if (!_suppress) ApplySize(_sizeCombo.SelectedItem); };
        ReapplyOnRepick(_sizeCombo, ApplySize);
        Add(_sizeCombo);
        Add(Div());

        if (normal)
        {
        // Paragraph style / alignment
        _headingCombo = Combo(Loc("ParagraphStyle"));
        foreach (var key in new[] { "BodyText", "Heading1", "Heading2", "Heading3", "Heading4", "Heading5", "Heading6" })
            _headingCombo.Items.Add(new ComboBoxItem { Content = Loc(key) });
        _headingCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || _headingCombo.SelectedIndex < 0) return;
            Target?.SetHeading(_headingCombo.SelectedIndex);
        };
        ReapplyOnRepick(_headingCombo, item => Target?.SetHeading(_headingCombo.Items.IndexOf(item)));
        Add(_headingCombo);

        _alignCombo = Combo(Loc("Alignment"));
        foreach (var key in new[] { "AlignLeft", "AlignCenter", "AlignRight", "AlignJustify" })
            _alignCombo.Items.Add(new ComboBoxItem { Content = Loc(key) });
        _alignCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || _alignCombo.SelectedIndex < 0) return;
            Target?.SetTextAlignment(_alignCombo.SelectedIndex switch
            {
                1 => TextAlignment.Center,
                2 => TextAlignment.Right,
                3 => TextAlignment.Justify,
                _ => TextAlignment.Left,
            });
        };
        Add(_alignCombo);
        Add(Div());

        // Lists / indent. Each is a combo-style box: [icon (toggles the list) | current marker | ▾ (picks
        // a specific bullet glyph •/◦/▪/– or number format 1./1)/a)/A)/i))], matching the line-spacing box.
        var bullet = BuildListBox(RichEditorIcon.BulletList, Loc("BulletList"), () => Target?.ToggleBullet(),
            (ListMarkerStyle.Disc, "•"), (ListMarkerStyle.Circle, "◦"),
            (ListMarkerStyle.Square, "▪"), (ListMarkerStyle.Dash, "–"));
        _bulletBtn = bullet.Icon; _bulletPreview = bullet.Preview;
        Add(bullet.Box);
        var number = BuildListBox(RichEditorIcon.NumberedList, Loc("NumberedList"), () => Target?.ToggleNumbering(),
            (ListMarkerStyle.Decimal, "1."), (ListMarkerStyle.DecimalParen, "1)"),
            (ListMarkerStyle.LowerAlpha, "a)"), (ListMarkerStyle.UpperAlpha, "A)"),
            (ListMarkerStyle.LowerRoman, "i)"));
        _numberBtn = number.Icon; _numberPreview = number.Preview;
        Add(number.Box);
        // Quote (blockquote): beside the lists — without it the default UI had no way to set one (the right-click
        // item exists only with ShowFormattingMenu, and there is no shortcut). User decision, 2026-09-23.
        _quoteBtn = Btn("❝", Loc("Quote"), () => Target?.ToggleQuote(), RichEditorIcon.Quote);
        Add(_quoteBtn);
        Add(Btn("→|", Loc("IndentIncrease"), () => Target?.Indent(20), RichEditorIcon.IndentIncrease));
        Add(Btn("|←", Loc("IndentDecrease"), () => Target?.Indent(-20), RichEditorIcon.IndentDecrease));
        Add(Div());

        // Line spacing: an icon dropdown (HWP %), where the value maps to Paragraph.LineSpacing = %/100
        // (line box = font size × %). 160% is the HWP default; the list spans 100–300%.
        Add(BuildLineSpacingControl());
        Add(Div());

        // Block inserts (gated by the target's feature flags in ApplyFlags)
        _tableBtn = BuildTableButton();
        _imageBtn = Btn("🖼", Loc("InsertImage"), () => { _ = Target?.InsertImageFromFileAsync(); }, RichEditorIcon.InsertImage);
        _dividerBtn = Btn("―", Loc("InsertDivider"), () => Target?.InsertDivider(), RichEditorIcon.InsertDivider);
        Add(_tableBtn); Add(_imageBtn); Add(_dividerBtn);

        // Find: opens whatever answers RichEditor.FindRequested (RichEditorView's bar), the path Ctrl+F takes.
        Add(Div());
        _findBtn = FindButton();
        Add(_findBtn);
        }

        // Maximum adds the built-in page/zoom controls and file actions at the end.
        if (maximum)
        {
            if (ShowPageControls) { Add(Div()); BuildPageControls(items); }
            if (ShowFileActions) { Add(Div()); BuildFileActions(items); }
            if (ShowPrintAction) BuildPrintAction(items, Div);
        }
        } // end editable

        // When the host is narrower than the strip, items wrap to additional rows instead of
        // clipping or scrolling. WrapPanel never mutates the visual tree during layout, so it is
        // immune to the layout-reentrancy crash that a reparenting overflow dropdown hit during an
        // interactive window resize.
        var wrap = _strip = new WrapPanel { Orientation = Orientation.Horizontal };
        // Host items detach from the previous build's panel before re-adding (a control has one parent).
        void AddHost(Control c) { (c.Parent as Panel)?.Children.Remove(c); wrap.Children.Add(c); }
        foreach (var c in LeadingItems) AddHost(c);
        if (LeadingItems.Count > 0) wrap.Children.Add(Div());
        foreach (var c in items) wrap.Children.Add(c);
        if (TrailingItems.Count > 0) wrap.Children.Add(Div());
        foreach (var c in TrailingItems) AddHost(c);
        // No toolbar button may take focus, and every tipped control gets an accessible AutomationProperties.Name.
        foreach (var c in wrap.Children) DisableButtonFocus(c);

        var stripBorder = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F5F6F8")),
            Padding = new Thickness(8, 4),
            Child = wrap,
        };
        // Scope the light toolbar strip to ThemeVariant.Light so FluentTheme Dark Button/ComboBox/TextBox
        // control-theme foregrounds (white) do not override ink on the light #F5F6F8 background.
        Content = new ThemeVariantScope
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
            Child = stripBorder,
        };
        ApplyFlags();
    }

    /// <summary>The colour palette (hex strings) offered by the toolbar's text and highlight pickers.
    /// Hosts can replace this array. The default is 40 swatches: greys plus hues in a few shades.
    /// <para>Read when a colour flyout is built, so assign it before the toolbar is created. Entries are
    /// parsed by <c>Color.Parse</c>; an entry that does not parse renders as BLACK rather than throwing,
    /// so a typo shows up as an unexpected swatch, not a toolbar that fails to build.</para>
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException">The array is empty.</exception>
    public static string[] Palette
    {
        get => _palette;
        // Entry FORMAT is deliberately not validated — the swatch grid is cosmetic and an unparseable
        // entry already degrades gracefully. Null/empty is different: it produces an empty colour
        // picker, which reads as a broken toolbar rather than a wrong colour.
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length == 0)
                throw new ArgumentException("At least one palette entry is required.", nameof(value));
            _palette = value;
        }
    }

    // Color.Parse throws on anything it does not recognise, which would take down the whole toolbar
    // build over one bad entry. Palette is host-supplied, so a typo degrades to black instead — the
    // swatch grid is cosmetic, and a wrong colour is a far better failure than a crash.
    private static Color ParseSwatch(string hex)
    {
        try { return Color.Parse(hex); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return Colors.Black; }
    }

    private static string[] _palette =
    {
        "#000000","#444444","#666666","#999999","#BBBBBB","#DDDDDD","#EEEEEE","#FFFFFF",
        "#FF0000","#E67E22","#F1C40F","#2ECC71","#1ABC9C","#3498DB","#9B59B6","#E91E63",
        "#C0392B","#D35400","#F39C12","#27AE60","#16A085","#2980B9","#8E44AD","#AD1457",
        "#7B241C","#935116","#9A7D0A","#196F3D","#0E6251","#1A5276","#5B2C6F","#78281F",
        "#FFCDD2","#FFE0B2","#FFF9C4","#C8E6C9","#B2DFDB","#BBDEFB","#E1BEE7","#F8BBD0",
    };

    // A palette + hex-input flyout button. `highlight` selects whether the chosen colour is applied
    // as text foreground or as a highlight (background) brush.
    private Button BuildColorButton(bool highlight)
    {
        // Button face. With a host-provided icon the icon is the whole face: the current colour is
        // pushed through the host wrapper's Foreground, which icon layers without an explicit
        // Foreground inherit — so a layered icon (mono letter over an accent bar) shows the colour
        // in its own bar, with no separate swatch. Without a provider the face is the built-in
        // glyph over a swatch bar.
        var initial = new SolidColorBrush(highlight ? Color.Parse("#FFF176") : Colors.Black);
        Control face;
        if (RichEditorIcons.TryCreate(highlight ? RichEditorIcon.Highlight : RichEditorIcon.TextColor) is { } icon)
        {
            var host = new ContentControl { Content = icon, Foreground = initial };
            if (highlight) { _highlightIconHost = host; _highlightSwatch = null; }
            else { _colorIconHost = host; _colorSwatch = null; }
            face = host;
        }
        else
        {
            var swatch = new Border
            {
                Height = 6, MinWidth = 24,
                CornerRadius = new CornerRadius(1),
                Background = initial,
                Margin = new Thickness(0, 2, 0, 0),
            };
            if (highlight) { _highlightSwatch = swatch; _highlightIconHost = null; }
            else { _colorSwatch = swatch; _colorIconHost = null; }
            // Highlight uses the built-in marker vector; text color keeps the conventional "A".
            Control glyph = highlight
                ? (ToolbarIcons.Create(RichEditorIcon.Highlight) ?? (Control)new TextBlock { Text = "🖍", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center })
                : new TextBlock { Text = "A", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center };
            var stack = new StackPanel();
            stack.Children.Add(glyph);
            stack.Children.Add(swatch);
            face = stack;
        }

        var btn = new Button
        {
            Content = face,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            // The stacked glyph+swatch face is taller, so it gets less vertical padding; an
            // icon-only face uses the same padding as the other toolbar buttons.
            Padding = face is StackPanel ? new Thickness(9, 3) : new Thickness(9, 5),
            Margin = new Thickness(1, 0),
            MinWidth = 30,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, Loc(highlight ? "Highlight" : "TextColor"));

        void Apply(Color? c)
        {
            if (Target == null) return;
            // Reflect the chosen colour on the button (cleared highlight -> light grey, automatic text -> black). Before the
            // command: one that does nothing, with a picture held selected, has the button put back (Sync).
            ReflectPickerColor(highlight, c.HasValue ? new SolidColorBrush(c.Value) : highlight ? NoColorBrush : Brushes.Black);
            IBrush? brush = c.HasValue ? new SolidColorBrush(c.Value) : null;
            if (highlight) Target.SetHighlight(brush);
            else Target.SetForeground(brush); // null = back to the automatic default (theme-aware)
            (btn.Flyout as FlyoutBase)?.Hide();
        }

        btn.Flyout = PickerFlyout(new Flyout(), () =>
        {
        var grid = new UniformGrid { Columns = 8 };
        foreach (var hex in Palette)
        {
            var color = ParseSwatch(hex);
            var sw = new Button
            {
                Background = new SolidColorBrush(color),
                Width = 22, Height = 22, Margin = new Thickness(1), Padding = new Thickness(0),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                Focusable = false, // see the Btn factory — the caret must survive a swatch click
            };
            Avalonia.Automation.AutomationProperties.SetName(sw, hex);
            sw.Click += (_, _) => Apply(color);
            grid.Children.Add(sw);
        }

        var panel = new StackPanel { Spacing = 6, Width = 200 };
        panel.Children.Add(grid);

        // "No highlight" / "Automatic (default)": both clear the explicit colour back to null. The foreground
        // previously had no way back to the automatic default short of ClearFormatting (as in the WinUI port).
        var none = new Button { Content = Loc(highlight ? "NoHighlight" : "AutoColor"), HorizontalAlignment = HorizontalAlignment.Stretch };
        none.Click += (_, _) => Apply(null);
        panel.Children.Add(none);

        var hexRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var hexBox = new TextBox { PlaceholderText = "#RRGGBB", Width = 110 };
        Avalonia.Automation.AutomationProperties.SetName(hexBox, Loc(highlight ? "Highlight" : "TextColor") + " (#RRGGBB)");
        void ApplyHex() { if (Color.TryParse(hexBox.Text, out var c)) Apply(c); }
        hexBox.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { ApplyHex(); e.Handled = true; } };
        var applyBtn = new Button { Content = Loc("Apply") };
        applyBtn.Click += (_, _) => ApplyHex();
        hexRow.Children.Add(hexBox);
        hexRow.Children.Add(applyBtn);
        panel.Children.Add(hexRow);

        return panel;
        });
        return btn;
    }

    // A drag-to-size table picker (hover the grid to choose rows×columns, click to insert).
    private Button BuildTableButton()
    {
        // Grid glyph + dropdown chevron. Host icon wins, else the built-in vector grid, else text.
        object tableFace = "▦ ▾";
        var tableGlyph = RichEditorIcons.TryCreate(RichEditorIcon.InsertTable) ?? ToolbarIcons.Create(RichEditorIcon.InsertTable);
        if (tableGlyph != null)
        {
            var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            face.Children.Add(tableGlyph);
            face.Children.Add(ToolbarIcons.ChevronDown());
            tableFace = face;
        }
        var btn = new Button
        {
            Content = tableFace,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 5),
            Margin = new Thickness(1, 0),
            MinWidth = 30,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(btn, Loc("InsertTable"));

        var tableFlyout = new Flyout();
        btn.Flyout = PickerFlyout(tableFlyout, () =>
        {
        const int rows = 8, cols = 10;
        var cells = new Border[rows, cols];
        var grid = new UniformGrid { Columns = cols, Rows = rows };
        var label = new TextBlock { Text = Loc("DragToSelectSize"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        int curR = 0, curC = 0;

        void Highlight(int hr, int hc)
        {
            curR = Math.Clamp(hr, 0, rows - 1);
            curC = Math.Clamp(hc, 0, cols - 1);
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    cells[r, c].Background = (r <= curR && c <= curC) ? ActiveBrush : Brushes.White;
            label.Text = $"{curR + 1} × {curC + 1}";
        }

        // With the pointer, arm "draw table" mode: the chosen rows×cols is drawn at the size of the next drag on
        // the editor (a plain click falls back to the default size). Same as the context menu. With the keyboard it goes
        // in at the caret: there is no drag to wait for.
        void Commit(int r, int c, bool draw)
        {
            if (draw) Target?.BeginTableDraw(r + 1, c + 1);
            else Target?.InsertTable(r + 1, c + 1);
            (btn.Flyout as FlyoutBase)?.Hide();
        }

        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                int rr = r, cc = c;
                var cell = new Border
                {
                    Width = 16, Height = 16, Margin = new Thickness(1),
                    Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                };
                cell.PointerEntered += (_, _) => Highlight(rr, cc);
                cell.PointerPressed += (_, _) => Commit(rr, cc, draw: true);
                cells[r, c] = cell;
                grid.Children.Add(cell);
            }

        var panel = new StackPanel { Spacing = 4, Focusable = true };
        Avalonia.Automation.AutomationProperties.SetName(panel, Loc("InsertTable"));
        // Reset grid highlight and post Focus() after Popup/Flyout activation finishes.
        tableFlyout.Opened += (_, _) =>
        {
            Highlight(0, 0);
            Dispatcher.UIThread.Post(() => panel.Focus());
        };
        panel.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Avalonia.Input.Key.Up: Highlight(curR - 1, curC); e.Handled = true; break;
                case Avalonia.Input.Key.Down: Highlight(curR + 1, curC); e.Handled = true; break;
                case Avalonia.Input.Key.Left: Highlight(curR, curC - 1); e.Handled = true; break;
                case Avalonia.Input.Key.Right: Highlight(curR, curC + 1); e.Handled = true; break;
                case Avalonia.Input.Key.Enter:
                case Avalonia.Input.Key.Space: Commit(curR, curC, draw: false); e.Handled = true; break;
                case Avalonia.Input.Key.Escape: (btn.Flyout as FlyoutBase)?.Hide(); e.Handled = true; break;
            }
        };
        panel.Children.Add(grid);
        panel.Children.Add(label);
        return panel;
        });
        return btn;
    }

    // Picking the item already shown applies it again: over a selection that mixes values the box shows the caret's, and
    // that one could not be given to the rest; on a heading it restores the bold and size the user changed
    // (HeadingStyle.Retype). SelectionChanged cannot see that pick: the selection does not change. The press records
    // whether the item was ALREADY the selected one and the release applies only then, so picking a different item is
    // applied once, by SelectionChanged. (As the WinUI port. On the combo: the drop-down's events reach it.)
    private static void ReapplyOnRepick(ComboBox combo, Action<object> apply)
    {
        object? pressed = null;
        object? ItemOf(RoutedEventArgs e)
            => (e.Source as Visual)?.FindAncestorOfType<ComboBoxItem>(includeSelf: true) is { } c ? combo.ItemFromContainer(c) : null;
        combo.AddHandler(PointerPressedEvent, (_, e) => pressed = ItemOf(e) is { } item && Equals(item, combo.SelectedItem) ? item : null,
            RoutingStrategies.Bubble, handledEventsToo: true);
        combo.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var item = pressed;
            pressed = null;
            if (item != null && Equals(item, ItemOf(e))) apply(item);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // Line-spacing control: one bordered box (matching the combos) holding the glyph, an editable % box,
    // tight ▲▼ steppers and a ▾ presets dropdown. Each maps to Paragraph.LineSpacing = %/100.
    private Control BuildLineSpacingControl()
    {
        var ink = new SolidColorBrush(Color.Parse("#80868B")); // soft grey for the steppers (not stark black)
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        var glyph = RichEditorIcons.TryCreate(RichEditorIcon.LineSpacing) ?? ToolbarIcons.Create(RichEditorIcon.LineSpacing);
        if (glyph != null) { if (glyph is Layoutable lg) lg.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(glyph); }

        _spacingBox = new TextBox
        {
            Text = "100%",
            MinWidth = 0,                            // hug the content (no fixed width => no inner gap)
            FontSize = 12,
            MinHeight = 0,
            Padding = new Thickness(0, 1),
            BorderThickness = new Thickness(0),     // blends into the outer border
            Background = Brushes.Transparent,
            Foreground = Brushes.Black,
            TextAlignment = Avalonia.Media.TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _spacingBox.KeyDown += (_, e) =>
        {
            // Sync: a value that went nowhere (a picture is held selected) is not left in the box.
            if (e.Key == Avalonia.Input.Key.Enter) { ApplySpacingPercent(CurrentSpacingPercent(), onlyIfChanged: true); Target?.Focus(); Sync(); e.Handled = true; }
            // Put back by hand: Sync leaves a focused box alone, and losing the focus then applied the abandoned value.
            else if (e.Key == Avalonia.Input.Key.Escape) { _spacingBox.Text = _spacingShown; Target?.Focus(); e.Handled = true; }
        };
        // Left as it was shown: a click in and out changes nothing — not even a selection mixing spacings, where the box
        // shows only the caret's.
        // Nor is a box that a rebuild took out of the strip (the new one still says "100%"), or one whose document was
        // replaced under it, a value given to the paragraph now at the caret (round 37).
        var box = _spacingBox;
        FlowDocument? editing = null;
        box.GotFocus += (_, _) => editing = Target?.Document;
        box.LostFocus += (_, _) =>
        {
            if (!ReferenceEquals(_spacingBox, box)) return;
            if (!ReferenceEquals(editing, Target?.Document)) Sync();
            else if (box.Text != _spacingShown) ApplySpacingPercent(CurrentSpacingPercent(), onlyIfChanged: true);
        };
        ToolTip.SetTip(_spacingBox, Loc("LineSpacing"));
        row.Children.Add(_spacingBox);

        // Tight ▲▼ steppers (±10%): crisp vector chevrons (not stretched glyphs), stacked close together.
        Button Step(bool up, int delta)
        {
            var chevron = new Avalonia.Controls.Shapes.Path
            {
                Data = Avalonia.Media.Geometry.Parse(up ? "M0 3 L3 0 L6 3" : "M0 0 L3 3 L6 0"),
                Stroke = ink, StrokeThickness = 1.2,
                StrokeLineCap = Avalonia.Media.PenLineCap.Round, StrokeJoin = Avalonia.Media.PenLineJoin.Round,
                Width = 6, Height = 3,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var b = new Button
            {
                Content = chevron,
                Width = 15, Height = 8, Padding = new Thickness(0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            };
            Avalonia.Automation.AutomationProperties.SetName(b, Loc("LineSpacing") + (up ? " +" : " -"));
            b.Click += (_, _) =>
            {
                int cur = CurrentSpacingPercent();
                if (delta < 0 && cur <= 100) return; // below the box's own floor already (90% in a file): a step down went UP to it
                ApplySpacingPercent(cur + delta);
            };
            return b;
        }
        var steppers = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        steppers.Children.Add(Step(true, +10));
        steppers.Children.Add(Step(false, -10));

        var presets = new Button
        {
            Content = ToolbarIcons.ChevronDown(), // same thin chevron as the combos / list dropdowns
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(2, 0),
            MinWidth = 16,
            MinHeight = BoxInnerHeight,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(presets, Loc("LineSpacing"));
        Flyout flyout = null!;
        flyout = PickerFlyout(new Flyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft }, () =>
        {
        var panel = new StackPanel { MinWidth = 64 };
        foreach (var pct in SpacingPercents)
        {
            int p = pct;
            var item = new Button
            {
                Content = p + "%",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            item.Click += (_, _) => { ApplySpacingPercent(p); flyout.Hide(); };
            panel.Children.Add(item);
        }
        return panel;
        });
        row.Children.Add(presets);   // dropdown before the spinner
        row.Children.Add(steppers);

        return MenuBox(row, 6, presets, flyout);
    }

    // The bordered box round a control's parts, unified with the toolbar combos: same border colour, height and vertical
    // centring. Its menu opens below the whole box (like a ComboBox), not anchored to the small ▾ button.
    private static Border MenuBox(Control row, double padding, Button presets, Flyout flyout)
    {
        var box = new Border
        {
            Child = row,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.Parse("#DCDCDC")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(padding, 0),
            Margin = new Thickness(2, 0),
            MinHeight = 28,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Controls.Primitives.FlyoutBase.SetAttachedFlyout(box, flyout);
        presets.Click += (_, _) => Avalonia.Controls.Primitives.FlyoutBase.ShowAttachedFlyout(box);
        return box;
    }

    // The percentage in the spacing box, rounded to a whole one; 100 when empty/unparsable. (Read by its digits alone,
    // "112.5%" was 1125.)
    private int CurrentSpacingPercent()
    {
        var m = System.Text.RegularExpressions.Regex.Match(_spacingBox?.Text ?? "", @"[0-9]+(?:[.,][0-9]+)?");
        return m.Success && double.TryParse(m.Value.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
            System.Globalization.CultureInfo.InvariantCulture, out double p) && p >= 0.5 ? (int)System.Math.Round(System.Math.Min(p, 1e6)) : 100;
    }

    private string? _spacingShown; // what the toolbar last put in the box

    private void ShowSpacing(int pct)
    {
        _spacingShown = pct + "%";
        if (_spacingBox != null) _spacingBox.Text = _spacingShown;
    }

    // Clamps a line-spacing %, reflects it in the box, and applies it to the selected paragraphs. onlyIfChanged (the box's
    // own commit): a value they all already show is no edit. The steppers and presets always apply.
    private void ApplySpacingPercent(int pct, bool onlyIfChanged = false)
    {
        // Before the clamp: a file's 90% is below what the box takes, and leaving it alone must not make it 100%. All the
        // selected paragraphs, not the caret's: the value it shows can still be new to the others.
        if (onlyIfChanged && Target?.SelectionShowsLineSpacing(pct) == true) { ShowSpacing(pct); return; }
        pct = System.Math.Clamp(pct, 100, 1000);
        ShowSpacing(pct);
        Target?.SetLineSpacing(pct / 100.0);
    }

    // The ▾ of a box (28 px, its border included) is pressed anywhere down its height: it was as tall as its glyph, 5 px.
    private const double BoxInnerHeight = 26;

    // A combo-style list control: a bordered box of [icon (toggles the list) | current marker | ▾ (style
    // menu)], matching the line-spacing box. Returns the box plus the icon button and preview label so
    // Sync can highlight the active state and show the caret paragraph's current marker.
    private (Control Box, Button Icon, TextBlock Preview) BuildListBox(
        RichEditorIcon iconKind, string tip, Action toggle,
        params (ListMarkerStyle Style, string Glyph)[] options)
    {
        var glyph = RichEditorIcons.TryCreate(iconKind) ?? ToolbarIcons.Create(iconKind);
        var icon = new Button
        {
            Content = glyph ?? (object)options[0].Glyph,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(3),
            Padding = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        icon.Click += (_, _) => toggle();
        ToolTip.SetTip(icon, tip);

        var preview = new TextBlock
        {
            Text = options[0].Glyph, FontSize = 12, MinWidth = 16,
            TextAlignment = Avalonia.Media.TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };

        var presets = new Button
        {
            Content = ToolbarIcons.ChevronDown(),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(3),
            Padding = new Thickness(2, 0), MinWidth = 16, MinHeight = BoxInnerHeight, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(presets, tip);
        Flyout flyout = null!;
        flyout = PickerFlyout(new Flyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft }, () =>
        {
        var panel = new StackPanel { MinWidth = 64 };
        foreach (var (style, g) in options)
        {
            var s = style;
            var item = new Button
            {
                Content = g,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 14,
            };
            item.Click += (_, _) => { Target?.SetListStyle(s); flyout.Hide(); };
            panel.Children.Add(item);
        }
        return panel;
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(icon); row.Children.Add(preview); row.Children.Add(presets);
        return (MenuBox(row, 4, presets, flyout), icon, preview);
    }

    // ---------------- Target state -> toolbar ----------------

    // Feature flags: insert buttons follow AllowTables/AllowImages. The strip is hidden only when there is
    // no target — a read-only target now shows the view toolbar (page/zoom + Export/Print) instead of hiding.
    private void ApplyFlags()
    {
        IsVisible = Target != null;
        if (Target == null) return;
        if (_tableBtn != null) _tableBtn.IsVisible = Target.AllowTables;
        if (_imageBtn != null) _imageBtn.IsVisible = Target.AllowImages;
        if (_dividerBtn != null) _dividerBtn.IsVisible = Target.AllowTables || Target.AllowImages;
        // Only while something answers Find: on a bare editor + toolbar nothing does, and the button opened nothing.
        if (_findBtn != null) _findBtn.IsVisible = Target.AllowFindReplace && Target.HasFindUi;
        SyncLines();
    }

    // A line stands between two groups that show something: a group can be hidden as a whole (find, print, the inserts).
    // The host's items count whether they show or not, as nothing tells when one of them is shown.
    private void SyncLines()
    {
        if (_strip == null) return;
        Control? waiting = null;
        bool any = false;
        foreach (var c in _strip.Children)
        {
            if (c.Tag == Line)
            {
                if (any && waiting == null) waiting = c;
                else c.IsVisible = false;
            }
            else if (c.IsVisible || LeadingItems.Contains(c) || TrailingItems.Contains(c))
            {
                if (waiting != null) waiting.IsVisible = true;
                (waiting, any) = (null, true);
            }
        }
        if (waiting != null) waiting.IsVisible = false;
    }
    internal WrapPanel? _strip;
    private static readonly object Line = new();

    private void OnTargetFindUiChanged(object? sender, EventArgs e) => ApplyFlags();

    // Reflects the caret's formatting on the toolbar: active B/I/U/S, list, font, alignment, undo/redo.
    internal void Sync()
    {
        var rt = Target;
        if (rt == null) return;
        var f = rt.GetCaretFormat();

        static void SetActive(Button? b, bool active)
        {
            if (b == null) return;
            if (active) b.Background = ActiveBrush;
            else b.Background = Brushes.Transparent;
        }
        SetActive(_boldBtn, f.Bold);
        SetActive(_italicBtn, f.Italic);
        SetActive(_underlineBtn, f.Underline);
        SetActive(_strikeBtn, f.Strike);
        SetActive(_bulletBtn, f.List == ListKind.Bullet);
        SetActive(_numberBtn, f.List == ListKind.Ordered);
        SetActive(_quoteBtn, f.Quote);
        // List combo previews show the caret paragraph's current marker; dimmed (inactive) when the
        // caret isn't in that list kind, full-ink (active) when it is.
        if (_bulletPreview != null)
        {
            bool on = f.List == ListKind.Bullet;
            _bulletPreview.Text = RichEditor.ListMarkerText(ListKind.Bullet, on ? f.ListMarker : ListMarkerStyle.Default, 1);
            _bulletPreview.Foreground = on ? Brushes.Black : DimInk;
        }
        if (_numberPreview != null)
        {
            bool on = f.List == ListKind.Ordered;
            _numberPreview.Text = RichEditor.ListMarkerText(ListKind.Ordered, on ? f.ListMarker : ListMarkerStyle.Default, 1);
            _numberPreview.Foreground = on ? Brushes.Black : DimInk;
        }
        if (_undoBtn != null) _undoBtn.IsEnabled = rt.CanUndo;
        if (_redoBtn != null) _redoBtn.IsEnabled = rt.CanRedo;
        // Spacing box shows the caret paragraph's current % (unset = the HWP default 160%). Set the text
        // directly (not via ApplySpacingPercent) so reflecting the caret doesn't re-apply to the document.
        if (_spacingBox != null && !_spacingBox.IsFocused)
            ShowSpacing(RichEditor.ShownSpacingPercent(f.LineSpacing));

        // Picker colours follow the caret's run: explicit colours show as-is, defaults fall back to
        // black text / "no highlight" grey (same brush Apply() uses for a cleared highlight).
        ReflectPickerColor(highlight: false, f.Foreground ?? Brushes.Black);
        ReflectPickerColor(highlight: true, f.Background ?? NoColorBrush);

        _suppress = true;
        try
        {
            if (_sizeCombo != null) SelectByContent(_sizeCombo, SizeText(f.FontSize));
            if (_fontCombo != null)
            {
                // Runs without an explicit font fall back to the editor's DefaultFontFamily for
                // rendering, so the combo shows that effective default as placeholder text instead of
                // faking a selection (selecting would suggest the run carries the font explicitly).
                if (f.FontFamily != null && _fontCombo.Items.Contains(f.FontFamily))
                {
                    _fontCombo.SelectedItem = f.FontFamily;
                    // Selected items render through the item template's own font; drop any placeholder font.
                    _fontCombo.ClearValue(TemplatedControl.FontFamilyProperty);
                }
                else
                {
                    // No explicit font (falls back to the editor default) or a font not in the curated
                    // list (e.g. from a loaded document): show the effective name as placeholder rather
                    // than faking a selection. The placeholder uses the combo's OWN font (not the item
                    // template), so set that to the named font — otherwise "맑은 고딕" renders in the theme
                    // font (Inter) and looks nothing like the actual face. Scoped to the combo.
                    _fontCombo.SelectedItem = null;
                    string eff = f.FontFamily ?? EffectiveDefaultFamilyName(rt);
                    _fontCombo.PlaceholderText = eff;
                    _fontCombo.FontFamily = string.IsNullOrEmpty(eff) ? FontFamily.Default : new FontFamily(eff);
                }
            }
            if (_headingCombo != null) _headingCombo.SelectedIndex = Math.Min(f.Heading, 6);
            if (_alignCombo != null) _alignCombo.SelectedIndex = f.Align switch
            {
                TextAlignment.Center => 1,
                TextAlignment.Right => 2,
                TextAlignment.Justify => 3,
                _ => 0,
            };
            SyncPage();         // reflect paper/orientation/zoom onto the built-in page controls (if present)
            SyncFileActions();  // hide Import in the read-only view toolbar; Print until a host handles it
        }
        finally { _suppress = false; }
    }

    // Display name of the font a run without explicit FontFamily actually renders with: the
    // editor's DefaultFontFamily, resolving Avalonia's "$Default" sentinel through the FontManager
    // (e.g. "Inter" when the app uses WithInterFont()).
    private static string EffectiveDefaultFamilyName(RichEditor rt)
    {
        var fam = rt.DefaultFontFamily;
        if (fam.Name != FontFamily.DefaultFontFamilyName) return fam.Name;
        return FontManager.Current.DefaultFontFamily.Name;
    }

    private static void SelectByContent(ComboBox cb, string content)
    {
        foreach (var it in cb.Items)
            if (it is ComboBoxItem ci && ci.Content?.ToString() == content) { cb.SelectedItem = ci; return; }
        cb.SelectedItem = null;
        cb.PlaceholderText = content; // one the list does not have: shown, as an unlisted font is, not a blank box
    }
}
