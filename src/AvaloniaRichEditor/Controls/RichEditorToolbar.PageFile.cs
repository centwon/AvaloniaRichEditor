using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;

namespace AvaloniaRichEditor.Controls;

/// <summary>How much of the toolbar is shown. A coarse density knob layered over the individual controls;
/// capability (read-only, <see cref="RichEditor.AllowTables"/>/<see cref="RichEditor.AllowImages"/>) still
/// vetoes what a level would otherwise show.</summary>
public enum ToolbarLevel
{
    /// <summary>Derive from the target: editable → <see cref="Normal"/>. (Read-only always shows the view
    /// toolbar regardless of level.)</summary>
    Auto,
    /// <summary>Undo/redo, B/I/U/S, font size only.</summary>
    Minimal,
    /// <summary>Full text formatting (font, colour, heading, align, lists, indent, spacing) + inserts.</summary>
    Normal,
    /// <summary>Everything, plus the page/zoom controls and file actions (Export/Import/Print).</summary>
    Maximum,
}

// Built-in page/zoom controls (zoom · paper · orientation) and file actions (Export / Import / Print), so a
// standalone toolbar carries them too (ported from WinUIRichEditor). Paper/orientation drive the editor
// directly; zoom is view-level in this port (RichEditorView owns a LayoutTransform), so the zoom combo is
// driven through the host-wired hooks below (null on a bare toolbar → the combo is inert). Both sections
// default on and are appended by Build() at ToolbarLevel.Maximum (and in the read-only view toolbar).
public partial class RichEditorToolbar
{
    // ---- toolbar density level --------------------------------------------
    // ToolbarLevel, ShowPageControls and ShowFileActions are styled properties so a host can bind them in XAML, as the
    // WinUI control's dependency properties (1.4.0); a change rebuilds the toolbar (OnPropertyChanged).

    /// <inheritdoc cref="ToolbarLevel"/>
    public static readonly StyledProperty<ToolbarLevel> ToolbarLevelProperty =
        AvaloniaProperty.Register<RichEditorToolbar, ToolbarLevel>(nameof(ToolbarLevel), ToolbarLevel.Auto);

    /// <summary>Toolbar density. <see cref="ToolbarLevel.Auto"/> (default) resolves to
    /// <see cref="ToolbarLevel.Normal"/> for an editable target; a read-only target always shows the view
    /// toolbar (page/zoom + Export/Print) regardless of this. Capability (Allow*) still vetoes buttons.</summary>
    public ToolbarLevel ToolbarLevel
    {
        get => GetValue(ToolbarLevelProperty);
        set => SetValue(ToolbarLevelProperty, value);
    }

    // The concrete level to build (Auto → Normal). Read-only is handled separately in Build().
    private ToolbarLevel EffectiveLevel() => ToolbarLevel == ToolbarLevel.Auto ? ToolbarLevel.Normal : ToolbarLevel;

    // ---- zoom hooks (host-wired; zoom is view-level in this port) ----------
    /// <summary>Returns the current zoom factor (1.0 = 100%). Wired by <see cref="RichEditorView"/>.</summary>
    public Func<double>? ZoomGetter { get; set; }
    /// <summary>Sets an explicit zoom factor (cancels fit-to-width). Wired by <see cref="RichEditorView"/>.</summary>
    public Action<double>? ZoomSetter { get; set; }
    /// <summary>Switches to fit-to-width. Wired by <see cref="RichEditorView"/>.</summary>
    public Action? FitWidthAction { get; set; }
    /// <summary>Returns whether fit-to-width is currently active. Wired by <see cref="RichEditorView"/>.</summary>
    public Func<bool>? IsFitWidthGetter { get; set; }

    // ---- page / zoom ------------------------------------------------------
    internal ComboBox? _zoomCombo, _paperCombo, _orientCombo;
    internal Border? _marginBox;
    internal TextBlock? _marginLabel;
    internal readonly System.Collections.Generic.List<Button> _marginItems = new();

    private static readonly (RichEditorPageSize size, string label)[] PaperSizes =
    {
        (RichEditorPageSize.Continuous, "PaperContinuous"), (RichEditorPageSize.A4, "A4"),
        (RichEditorPageSize.A3, "A3"), (RichEditorPageSize.A5, "A5"), (RichEditorPageSize.B4, "B4"),
        (RichEditorPageSize.B5, "B5"), (RichEditorPageSize.Letter, "Letter"),
        (RichEditorPageSize.Legal, "Legal"), (RichEditorPageSize.Tabloid, "Tabloid"),
    };

    /// <inheritdoc cref="ShowPageControls"/>
    public static readonly StyledProperty<bool> ShowPageControlsProperty =
        AvaloniaProperty.Register<RichEditorToolbar, bool>(nameof(ShowPageControls), true);

    /// <summary>Whether the built-in zoom / paper-size / orientation controls are shown (at
    /// <see cref="ToolbarLevel.Maximum"/> or in the read-only view toolbar). Default true.</summary>
    public bool ShowPageControls
    {
        get => GetValue(ShowPageControlsProperty);
        set => SetValue(ShowPageControlsProperty, value);
    }

    // `width` is the least the box gets. A longer entry, in another language or the host's own font, widens it once the font is
    // known. With no Width at all the box would take that of the chosen entry, and every pick would move what stands after it.
    private ComboBox PageCombo(double width, string tip)
    {
        var cb = new ComboBox
        {
            Width = width, FontSize = 12, MinHeight = 28, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0),
            BorderBrush = new SolidColorBrush(Color.Parse("#DCDCDC")),
        };
        ToolTip.SetTip(cb, tip);
        cb.DropDownClosed += (_, _) => Target?.Focus(); // see the Combo factory — give the caret back
        cb.AttachedToVisualTree += (_, _) =>
        {
            foreach (var item in cb.Items)
            {
                var text = new TextBlock { Text = (item as ComboBoxItem)?.Content as string, FontFamily = cb.FontFamily, FontSize = cb.FontSize };
                text.Measure(Size.Infinity);
                // 44 is the Fluent theme's padding and arrow, 2 is for rounding to whole pixels.
                cb.Width = Math.Max(cb.Width, Math.Ceiling(text.DesiredSize.Width) + 44 + 2);
            }
        };
        return cb;
    }

    private void BuildPageControls(System.Collections.Generic.List<Control> items)
    {
        // Zoom: "Fit" (index 0) + percent presets. Driven through the host zoom hooks (view-level zoom).
        _zoomCombo = PageCombo(88, Loc("ZoomTip"));
        _zoomCombo.Items.Add(new ComboBoxItem { Content = Loc("Fit") });
        foreach (var p in new[] { "50%", "75%", "100%", "125%", "150%", "200%" })
            _zoomCombo.Items.Add(new ComboBoxItem { Content = p });
        _zoomCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress) return;
            if (_zoomCombo.SelectedIndex <= 0) FitWidthAction?.Invoke();
            else if (_zoomCombo.SelectedItem is ComboBoxItem it
                     && int.TryParse(it.Content?.ToString()?.TrimEnd('%'), out int pct))
                ZoomSetter?.Invoke(pct / 100.0);
        };
        items.Add(_zoomCombo);

        // Paper, orientation and margins only in page view: a continuous editor draws no pages, so changing them would
        // change nothing on screen. A host that wants them turns page view on (RichEditor.ViewMode).
        _marginLabel = null; _marginBox = null;
        if (Target?.ViewMode != RichEditorViewMode.Page) return;

        // Paper size — "Continuous" reflows to width; a concrete size fixes the column and shows the outline.
        _paperCombo = PageCombo(100, Loc("PaperTip"));
        foreach (var (size, label) in PaperSizes)
            _paperCombo.Items.Add(new ComboBoxItem { Content = label == "PaperContinuous" ? Loc(label) : label, Tag = size });
        _paperCombo.SelectionChanged += (_, _) => OnPaperChanged();
        items.Add(_paperCombo);

        // Orientation (meaningful only for a concrete paper).
        _orientCombo = PageCombo(84, Loc("OrientationTip"));
        _orientCombo.Items.Add(new ComboBoxItem { Content = Loc("OrientPortrait"), Tag = RichEditorPageOrientation.Portrait });
        _orientCombo.Items.Add(new ComboBoxItem { Content = Loc("OrientLandscape"), Tag = RichEditorPageOrientation.Landscape });
        _orientCombo.SelectionChanged += (_, _) =>
        {
            if (_suppress || Target is not { } t || _orientCombo.SelectedItem is not ComboBoxItem { Tag: RichEditorPageOrientation o }) return;
            // The pickers edit the OPEN DOCUMENT's page setup, not the host's defaults (see EditDocumentPageSetup).
            t.EditDocumentPageSetup(() => t.PageOrientation = o);
        };
        items.Add(_orientCombo);

        // Page margins. Presets only, as Word and HWP lead with: the band is a page property a reader
        // notices, not a number most people want to type. A margin set by a host or carried by a document
        // need not be one of these — then nothing is selected (the zoom combo does the same for an
        // off-grid zoom) and picking an entry is what changes it.
        //
        items.Add(BuildMarginControl());
    }

    // The margin picker, built like the line-spacing control rather than as a plain combo: one bordered box
    // holding the icon once, the current step, and a chevron that drops a list of plain entries. The icon
    // says what the control is, so nothing has to spell out "여백"/"Margins" and spend toolbar width on it.
    private Control BuildMarginControl()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

        if ((RichEditorIcons.TryCreate(RichEditorIcon.PageMargin) ?? ToolbarIcons.Create(RichEditorIcon.PageMargin))
            is { } glyph)
        {
            if (glyph is Layoutable lg) lg.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(glyph);
        }

        // 12pt, the size every other page control uses (PageCombo, the line-spacing box).
        _marginLabel = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, MinWidth = 88 };
        row.Children.Add(_marginLabel);

        var presets = new Button
        {
            Content = ToolbarIcons.ChevronDown(),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(2, 0),
            MinWidth = 16,
            MinHeight = BoxInnerHeight,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(presets, Loc("MarginTip"));
        Avalonia.Automation.AutomationProperties.SetName(presets, Loc("MarginTip"));
        var flyout = PickerFlyout(new Flyout { Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft });
        var panel = new StackPanel { MinWidth = 120 };
        _marginItems.Clear();
        foreach (var (label, margin) in MarginPresets)
        {
            var m = margin;
            var item = new Button
            {
                Content = Loc(label),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
            };
            // The pickers edit the OPEN DOCUMENT's setup, not the host's defaults (see EditDocumentPageSetup).
            item.Click += (_, _) =>
            {
                if (Target is { } t) t.EditDocumentPageSetup(() => t.PageMargin = m);
                flyout.Hide();
                Sync();
            };
            _marginItems.Add(item);
            panel.Children.Add(item);
        }
        flyout.Content = panel;
        row.Children.Add(presets);

        _marginBox = MenuBox(row, 6, presets, flyout);
        ToolTip.SetTip(_marginBox, Loc("MarginTip"));
        return _marginBox;
    }

    // Five steps, narrowest first, in the millimetres page setup is discussed in. The middle one is the
    // editor's own default, so a document that has never been touched shows "Normal".
    private static readonly (string Label, PageMargins Margin)[] MarginPresets =
    {
        ("MarginNarrowest", new PageMargins(5)),
        ("MarginNarrow", new PageMargins(10)),
        ("MarginNormal", PageSetup.DefaultMargin),   // 15 mm
        ("MarginWide", new PageMargins(20)),
        ("MarginWidest", new PageMargins(30)),
    };

    // Margins that match no step, written as short as they are regular: one number when all four sides
    // agree, two when the sides and the top/bottom pair up, else all four.
    private static string MarginText(PageMargins m)
    {
        if (m.Left == m.Right && m.Top == m.Bottom)
            return m.Left == m.Top ? $"{m.Left:0.#}mm" : $"{m.Left:0.#} / {m.Top:0.#}mm";
        return $"{m.Left:0.#} {m.Top:0.#} {m.Right:0.#} {m.Bottom:0.#}mm";
    }

    /// <summary>Reflects the host's current zoom / fit-width and the editor's paper state onto the built-in
    /// page controls. Call after changing view-level zoom (which the toolbar can't observe directly).</summary>
    public void RefreshPageControls() => SyncPage();

    private void OnPaperChanged()
    {
        if (_suppress || Target is not { } t || _paperCombo?.SelectedItem is not ComboBoxItem { Tag: RichEditorPageSize size }) return;
        t.EditDocumentPageSetup(() => // an edit of the open document, not of the host's defaults
        {
            t.PageSize = size;
            // A concrete paper size shows the page outline (page view); Continuous reflows with no chrome.
            t.ShowPageBoundaries = size != RichEditorPageSize.Continuous;
        });
        SyncPage();
    }

    // Reflect the editor's page/zoom state onto the built-in controls (called from Sync()). Guarded here, not by
    // each caller: it is also called straight from the target's PageSize change and after a paper pick, and there
    // setting the combos fired their handlers — a host's paper was answered as a picked one (boundaries forced on),
    // and emptying the zoom combo for an off-grid zoom read as "Fit".
    private void SyncPage()
    {
        bool was = _suppress;
        _suppress = true;
        try { SyncPageCore(); }
        finally { _suppress = was; }
    }

    private void SyncPageCore()
    {
        if (Target == null) return;
        bool paged = Target.PageSize != RichEditorPageSize.Continuous;
        if (_paperCombo != null)
            foreach (var it in _paperCombo.Items)
                if (it is ComboBoxItem { Tag: RichEditorPageSize s } ci && s == Target.PageSize) { _paperCombo.SelectedItem = ci; break; }
        if (_orientCombo != null)
        {
            foreach (var it in _orientCombo.Items)
                if (it is ComboBoxItem { Tag: RichEditorPageOrientation o } ci && o == Target.PageOrientation) { _orientCombo.SelectedItem = ci; break; }
            _orientCombo.IsEnabled = paged; // orientation is meaningless in Continuous
        }
        if (_marginLabel != null && _marginBox != null)
        {
            // A host's margins, or a document's, need not be one of the steps; then the box states the
            // millimetres themselves rather than a step name that is not the page's.
            string? step = null;
            foreach (var (label, m) in MarginPresets)
                if (m.Equals(Target.PageMargin)) { step = Loc(label); break; }
            _marginLabel.Text = step ?? MarginText(Target.PageMargin);
            _marginBox.IsEnabled = paged; // margins are meaningless in Continuous, as orientation is
        }
        if (_zoomCombo != null)
        {
            if (IsFitWidthGetter?.Invoke() == true) _zoomCombo.SelectedIndex = 0;
            else
            {
                int pct = (int)Math.Round((ZoomGetter?.Invoke() ?? 1.0) * 100);
                SelectByContent(_zoomCombo, pct + "%"); // an off-grid zoom (a Ctrl+wheel step) as the placeholder
            }
        }
    }

    // ---- file actions -----------------------------------------------------
    private Button? _exportBtn, _importBtn, _printBtn;

    /// <inheritdoc cref="ShowFileActions"/>
    public static readonly StyledProperty<bool> ShowFileActionsProperty =
        AvaloniaProperty.Register<RichEditorToolbar, bool>(nameof(ShowFileActions), true);

    /// <summary>Whether the built-in Export / Import buttons are shown (at <see cref="ToolbarLevel.Maximum"/> or in
    /// the read-only view toolbar, where Import is dropped). They use the platform file picker. Default true.
    /// Print has a switch of its own, <see cref="ShowPrintAction"/>.</summary>
    public bool ShowFileActions
    {
        get => GetValue(ShowFileActionsProperty);
        set => SetValue(ShowFileActionsProperty, value);
    }

    /// <inheritdoc cref="ShowPrintAction"/>
    public static readonly StyledProperty<bool> ShowPrintActionProperty =
        AvaloniaProperty.Register<RichEditorToolbar, bool>(nameof(ShowPrintAction), true);

    /// <summary>Whether the built-in Print button is shown (at <see cref="ToolbarLevel.Maximum"/> or in the read-only view
    /// toolbar), and Ctrl+P in the editor prints. Default true. Either needs a handler of <see cref="PrintRequested"/>;
    /// without one the button stays hidden.</summary>
    public bool ShowPrintAction
    {
        get => GetValue(ShowPrintActionProperty);
        set => SetValue(ShowPrintActionProperty, value);
    }

    private EventHandler? _printRequested;
    /// <summary>Raised by the built-in Print button and by Ctrl+P in the editor. Printing is platform-specific (and
    /// intentionally not implemented in this cross-platform library), so a host handles this to drive its
    /// own print/preview. The Print button stays hidden until a handler is attached.</summary>
    public event EventHandler? PrintRequested
    {
        add { _printRequested += value; SyncFileActions(); }
        remove { _printRequested -= value; SyncFileActions(); }
    }

    private Button FileButton(RichEditorIcon icon, string tipKey, Action onClick)
    {
        var b = new Button
        {
            Content = RichEditorIcons.TryCreate(icon) ?? ToolbarIcons.Create(icon),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 5),
            Margin = new Thickness(1, 0),
            MinWidth = 30,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(b, Loc(tipKey));
        b.Click += (_, _) => onClick();
        return b;
    }

    private void BuildFileActions(System.Collections.Generic.List<Control> items)
    {
        _exportBtn = FileButton(RichEditorIcon.Export, "Export", () => _ = ExportAsync());
        _importBtn = FileButton(RichEditorIcon.Import, "Import", () => _ = ImportAsync());
        items.Add(_exportBtn);
        items.Add(_importBtn);
    }

    // Print stands with the file buttons, or after a line of its own where there are none.
    private void BuildPrintAction(System.Collections.Generic.List<Control> items, Func<Control> line)
    {
        if (!ShowFileActions) items.Add(line());
        _printBtn = FileButton(RichEditorIcon.Print, "Print", () => Print());
        ToolTip.SetTip(_printBtn, Loc("Print") + " (" + RichEditorShortcuts.Display(RichEditorShortcutId.Print) + ")");
        items.Add(_printBtn);
    }

    // Import edits, so it's hidden in the read-only view toolbar; Print while nothing prints. (Called from Sync().)
    private void SyncFileActions()
    {
        bool ro = Target?.IsReadOnly == true;
        if (_importBtn != null) _importBtn.IsVisible = !ro;
        if (_printBtn != null) _printBtn.IsVisible = CanPrint;
        SyncLines();
    }

    private bool CanPrint => ShowPrintAction && _printRequested != null;

    // The button, and Ctrl+P in the editor: false when nothing prints, and the key is the host's.
    internal bool Print()
    {
        if (!CanPrint) return false;
        _printRequested!(this, EventArgs.Empty);
        return true;
    }

    private void OnTargetPrintAsked(object? sender, System.ComponentModel.HandledEventArgs e)
    {
        if (!e.Handled) e.Handled = Print();
    }

    // Both file actions are invoked fire-and-forget from their button (`() => _ = ExportAsync()`), so an
    // exception that escapes becomes an UNOBSERVED task exception and disappears without a trace — no
    // dialog, no error, nothing on screen. The picker calls themselves are the likeliest throwers (a
    // storage provider that refuses, an unreadable file), which is exactly why the guard has to wrap the
    // WHOLE body including the picker, not just the parsing that follows it.
    private Task ExportAsync() => ExportAsync(ExportCoreAsync);

    // One that failed went to the diagnostics only, and the user believed the file was there.
    internal async Task ExportAsync(Func<Task> export)
    {
        try { await export(); }
        catch (Exception ex)
        {
            RichEditorDiagnostics.Report(ex);
            System.Diagnostics.Debug.WriteLine($"Export failed: {ex.Message}");
            ShowFailed("ExportFailed", _exportBtn);
        }
    }

    private async Task ExportCoreAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null || Target?.Document == null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc("Export"),
            DefaultExtension = "json",
            FileTypeChoices = new[]
            {
                new FilePickerFileType(Loc("FileFilterJson")) { Patterns = new[] { "*.json" } },
                new FilePickerFileType(Loc("FileFilterFlow")) { Patterns = new[] { "*.flow" } },
                new FilePickerFileType(Loc("FileFilterHtml")) { Patterns = new[] { "*.html", "*.htm" } },
                new FilePickerFileType(Loc("FileFilterRtf")) { Patterns = new[] { "*.rtf" } },
                new FilePickerFileType(Loc("FileFilterPdf")) { Patterns = new[] { "*.pdf" } },
            }
        });
        if (file == null) return;
        await ExportToAsync(file.Name, file.OpenWriteAsync);
    }

    internal Task ExportToAsync(string name, Stream stream) => ExportToAsync(name, () => Task.FromResult(stream));

    // Writes the target in the format its file name names: .flow = ZIP package, .html/.htm = HTML, .rtf = RTF, .pdf = PDF
    // (as the WinUI view offers, 2026-11-09), else JSON. A PDF cannot be opened again, so it leaves the document modified.
    // The file is opened — which empties the one it replaces — only once there is something to write: a document that
    // could not be turned into the format left that file at 0 bytes (round 37).
    internal async Task ExportToAsync(string name, Func<Task<Stream>> open)
    {
        if (Target?.Document == null) return;
        var saved = Target.Document;
        int stamp = Target.EditStamp;
        bool pdf = name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        using var stream = new MemoryStream();
        if (pdf) Target.SavePdf(stream);
        else if (name.EndsWith(".flow", StringComparison.OrdinalIgnoreCase))
        {
            await Target.SavePackageAsync(stream);
        }
        else if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
        {
            string html = Target.ToHtml();
            using var writer = new StreamWriter(stream, leaveOpen: true);
            await writer.WriteAsync(html);
        }
        else if (name.EndsWith(".rtf", StringComparison.OrdinalIgnoreCase))
        {
            string rtf = Target.ToRtf();
            // RTF is ASCII (non-ASCII text is \u-escaped), so Latin-1 keeps the bytes exact.
            using var writer = new StreamWriter(stream, System.Text.Encoding.Latin1, leaveOpen: true);
            await writer.WriteAsync(rtf);
        }
        else
        {
            string json = await Target.ToJsonAsync(); // serialize off the UI thread
            using var writer = new StreamWriter(stream, leaveOpen: true);
            await writer.WriteAsync(json);
        }
        stream.Position = 0;
        using (var file = await open()) await stream.CopyToAsync(file);
        if (pdf) return; // not reloadable: the document stays modified
        // persisted → clear the modified flag (all export formats here are reloadable). Not with an edit made, or another
        // document opened, while the file was being written: that is not in the file, and marked saved, closing lost it
        // without a question.
        if (Target is { } t && ReferenceEquals(t.Document, saved) && t.EditStamp == stamp) t.MarkSaved();
    }

    internal static FilePickerFileType[] ImportFileTypes => BuildImportFileTypes();

    private static FilePickerFileType[] BuildImportFileTypes() => new FilePickerFileType[]
    {
        new(Loc("FileFilterDocuments")) { Patterns = new[] { "*.flow", "*.json", "*.html", "*.htm", "*.rtf" } },
    };

    private Task ImportAsync() => ImportAsync(ImportCoreAsync);

    // `import` answers whether the file was read. One that was not went to the diagnostics only, which nobody using the
    // editor sees: the picker closed and nothing happened.
    internal async Task ImportAsync(Func<Task<bool>> import)
    {
        try { if (!await import()) ShowFailed("ImportFailed", _importBtn); }
        catch (Exception ex)
        {
            RichEditorDiagnostics.Report(ex);
            System.Diagnostics.Debug.WriteLine($"Import failed: {ex.Message}");
            ShowFailed("ImportFailed", _importBtn);
        }
    }

    internal Flyout? _failed;

    // Under the button that was pressed, as the pickers open. Not a dialog: that needs a window of its own, which there
    // is none of in a browser or on a phone.
    private void ShowFailed(string message, Button? pressed)
    {
        if (!this.IsAttachedToVisualTree()) return;
        _failed = PickerFlyout(new Flyout
        {
            Content = new TextBlock { Text = Loc(message), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 },
        });
        _failed.ShowAt(pressed is { IsEffectivelyVisible: true } button ? button : this);
    }

    // False when the file could not be read; one that was not picked is no failure.
    private async Task<bool> ImportCoreAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null || Target == null) return true;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc("Import"),
            AllowMultiple = false,
            FileTypeFilter = BuildImportFileTypes(), // only what Import can read (it listed every file), as the WinUI view
        });
        if (files == null || files.Count == 0) return true;

        using var stream = await files[0].OpenReadAsync();
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms);
        return await ImportStreamAsync(ms);
    }

    /// <summary>Loads an imported file into the target, whatever format it is — Import minus its picker, so a
    /// test can hand it the bytes of any file. False when there is nothing in it to load.</summary>
    internal async Task<bool> ImportStreamAsync(MemoryStream ms)
    {
        if (Target == null) return true;
        ms.Position = 0;
        // Sniff the content: ZIP magic ("PK") = .flow package, "{\rtf" = RTF, "<" = HTML, else JSON.
        // Faults land in ImportAsync's guard; the RTF branch reports through TryParse before that.
        // Every sniff reads the BUFFER: deciding the format used to decode the whole file BOTH ways
        // first (and copy it out twice to do so), so importing a 20 MB document built two 20 MB strings
        // and threw one away. The format is known from the first few bytes.
        byte[] buf = ms.GetBuffer();
        int len = (int)ms.Length;
        if (len == 0) return false; // an empty file is nothing to import (it reached the JSON reader and was reported as a fault)
        if (len >= 2 && buf[0] == (byte)'P' && buf[1] == (byte)'K')
        {
            await Target.LoadPackageAsync(ms);
            return true;
        }

        // A byte-order mark goes before the sniff. Windows tools write one (Notepad before 1903, Visual Studio,
        // PowerShell 5's -Encoding utf8, "Unicode" = UTF-16), and it is neither whitespace to TrimStart nor
        // skipped by LooksLikeRtf: every such file went to the JSON reader and failed (from the WinUI port,
        // 2026-09-19; measured here too — HTML, JSON and RTF with a UTF-8 mark, HTML and JSON in UTF-16). The
        // failure lands in the diagnostics channel only, so on screen the import did nothing.
        int bom = 0;
        System.Text.Encoding encoding = new System.Text.UTF8Encoding(false);
        if (len >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF) bom = 3;
        else if (len >= 2 && buf[0] == 0xFF && buf[1] == 0xFE) { bom = 2; encoding = System.Text.Encoding.Unicode; }
        else if (len >= 2 && buf[0] == 0xFE && buf[1] == 0xFF) { bom = 2; encoding = System.Text.Encoding.BigEndianUnicode; }
        if (encoding is not System.Text.UTF8Encoding)
        {
            // UTF-16: decode first (RTF is 7-bit ASCII, so its text IS its Latin1 reading), then sniff the text.
            string text = encoding.GetString(buf, bom, len - bom);
            if (RtfDocumentFormatter.LooksLikeRtf(text))
            {
                if (!RtfDocumentFormatter.TryParse(text, out var d16, out var e16))
                {
                    System.Diagnostics.Debug.WriteLine($"Import failed: {e16}");
                    return false;
                }
                Target.LoadDocument(d16);
            }
            else if (text.TrimStart().StartsWith("<", StringComparison.Ordinal)) await Target.LoadHtmlAsync(text); // its web pictures too, as a paste (AllowRemoteImagesOnPaste)
            else await Target.LoadJsonAsync(text);
            return true;
        }

        // RTF is parsed here rather than through LoadRtf so a damaged file reports on the same channel
        // as every other import fault: LoadRtf deliberately keeps the open document and stays silent,
        // which on a file-open reads as "nothing happened".
        if (LooksLikeRtf(buf, bom, len))
        {
            string latin1 = System.Text.Encoding.Latin1.GetString(buf, bom, len - bom);
            if (RtfDocumentFormatter.TryParse(latin1, out var rtfDoc, out var rtfError))
            {
                Target.LoadDocument(rtfDoc);
                return true;
            }
            System.Diagnostics.Debug.WriteLine($"Import failed: {rtfError}");
            return false;
        }

        string plain = (bom > 0 ? encoding : UnmarkedEncodingOf(buf.AsSpan(0, len))).GetString(buf, bom, len - bom);
        if (plain.TrimStart().StartsWith("<", StringComparison.Ordinal)) await Target.LoadHtmlAsync(plain);
        else await Target.LoadJsonAsync(plain);
        return true;
    }

    // The encoding of a file with no byte-order mark: UTF-8 (what every exporter here writes) when the bytes are that,
    // else the one an HTML file names, else the system's own — Word's "Web page" in Korean Windows is CP949, and read as
    // UTF-8 every Hangul letter was a replacement mark.
    private static System.Text.Encoding UnmarkedEncodingOf(ReadOnlySpan<byte> b)
    {
        if (System.Text.Unicode.Utf8.IsValid(b)) return System.Text.Encoding.UTF8;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var named = System.Text.RegularExpressions.Regex.Match(System.Text.Encoding.Latin1.GetString(b[..Math.Min(b.Length, 4096)]),
            @"charset\s*=\s*[""']?\s*([\w.:-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (named.Success)
        {
            string name = named.Groups[1].Value.ToLowerInvariant();
            // As browsers read them: "euc-kr" and its aliases mean the CP949 superset, "iso-8859-1" means Windows-1252.
            int? page = name switch
            {
                "euc-kr" or "ks_c_5601-1987" or "ks_c_5601" or "ksc5601" or "cp949" or "ms949" or "windows-949" or "x-windows-949" => 949,
                "iso-8859-1" or "latin1" or "us-ascii" => 1252,
                "utf-8" or "utf8" or "utf-16" or "unicode" => null, // it is not
                _ => 0,
            };
            try
            {
                if (page is { } cp) return cp > 0 ? System.Text.Encoding.GetEncoding(cp) : System.Text.Encoding.GetEncoding(name);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { } // a name nobody knows: the system's
        }
        return System.Text.Encoding.GetEncoding(0);
    }

    // RtfDocumentFormatter.LooksLikeRtf on the raw bytes, so the file is not decoded just to be
    // classified. Both the signature and the whitespace that may precede it are single bytes under
    // Latin1, and the skipped set is exactly the one string.TrimStart() removes from a Latin1-decoded
    // string — HT/LF/VT/FF/CR, space, NEL (0x85) and NBSP (0xA0) are the only chars below U+0100 that
    // char.IsWhiteSpace accepts. So this answers what LooksLikeRtf(latin1) answered, without the string.
    internal static bool LooksLikeRtf(byte[] buf, int start, int len)
    {
        int i = start;
        while (i < len && buf[i] is 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x20 or 0x85 or 0xA0) i++;
        return len - i >= 5
            && buf[i] == (byte)'{' && buf[i + 1] == (byte)'\\'
            && buf[i + 2] == (byte)'r' && buf[i + 3] == (byte)'t' && buf[i + 4] == (byte)'f';
    }
}
