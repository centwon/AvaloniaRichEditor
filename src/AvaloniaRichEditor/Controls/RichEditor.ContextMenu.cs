using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Right-click context menus (per-object: text / link / inline-image / image / table) and the
// shared menu-item builders. Part of RichEditor (split out of the main file for readability).
public partial class RichEditor
{
    // ---------------- Context menu (right-click) ----------------

    /// <summary>When <see langword="true"/>, the right-click menu includes the full character/paragraph/
    /// list/heading formatting groups. Default <see langword="false"/> (slim): the menu shows only clipboard,
    /// quick bold/italic/underline toggles, hyperlink and inserts — the rich formatting lives on the toolbar.
    /// A standalone host without a toolbar can opt in.</summary>
    public static readonly StyledProperty<bool> ShowFormattingMenuProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(ShowFormattingMenu));

    /// <summary>Gets or sets whether the right-click menu carries the full formatting groups. Default false.</summary>
    public bool ShowFormattingMenu
    {
        get => GetValue(ShowFormattingMenuProperty);
        set => SetValue(ShowFormattingMenuProperty, value);
    }

    // Menu labels come from the shared localization table (ko/en built in, host-extensible).
    // Menus are rebuilt on every right-click, so a runtime language switch needs no extra wiring.
    private static string Loc(string key) => RichEditorLocalization.GetString(key);

    // The currently open context menu, so an interactive submenu item (the table-size grid picker)
    // can dismiss it after acting. Set just before Open.
    internal ContextMenu? _openContextMenu;

    private static MenuItem Mi(string header, Action action, bool enabled = true, RichEditorIcon? icon = null, KeyGesture? gesture = null)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled };
        // Menus are rebuilt per right-click, so a host-provided icon (RichEditorIcons.Provider)
        // shows up immediately; null keeps the text-only item.
        if (icon is { } k && RichEditorIcons.TryCreate(k) is { } ic) mi.Icon = ic;
        // Display-only shortcut hint (the editor handles keys itself in OnKeyDown, so InputGesture must not
        // be bound as a live accelerator — Avalonia's MenuItem shows it without invoking it).
        if (gesture != null) mi.InputGesture = gesture;
        mi.Click += (_, _) => action();
        return mi;
    }

    // A checkable toggle item (checkbox) reflecting a current on/off state — e.g. a bold toggle or a list state.
    private static MenuItem CheckItem(string header, bool isChecked, Action action, bool enabled = true, KeyGesture? gesture = null)
    {
        var mi = new MenuItem { Header = header, IsEnabled = enabled, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
        if (gesture != null) mi.InputGesture = gesture;
        mi.Click += (_, _) => action();
        return mi;
    }

    // A radio item within a named group, checked when it matches the current value.
    private static MenuItem RadioItem(string header, string group, bool isChecked, Action action, KeyGesture? gesture = null)
    {
        var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = group, IsChecked = isChecked };
        if (gesture != null) mi.InputGesture = gesture;
        mi.Click += (_, _) => action();
        return mi;
    }

    private static MenuItem Sub(string header, params Control[] children)
    {
        var mi = new MenuItem { Header = header };
        mi.ItemsSource = children;
        return mi;
    }

    // "Insert table" submenu carrying an 8×10 grid picker (hover to choose rows×columns, click to
    // insert) — the same affordance as the toolbar button, replacing the old fixed 2×2 item.
    private MenuItem BuildInsertTableMenu()
    {
        const int rows = 8, cols = 10;
        var cells = new Border[rows, cols];
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Columns = cols, Rows = rows };
        var label = new TextBlock
        {
            Text = Loc("DragToSelectSize"),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
        };
        var active = new SolidColorBrush(Color.Parse("#90CAF9"));
        void Highlight(int hr, int hc)
        {
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    cells[r, c].Background = (r <= hr && c <= hc) ? active : Brushes.White;
            label.Text = $"{hr + 1} × {hc + 1}";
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
                cell.PointerPressed += (_, _) => { BeginTableDraw(rr + 1, cc + 1); _openContextMenu?.Close(); };
                cells[r, c] = cell;
                grid.Children.Add(cell);
            }
        var panel = new StackPanel { Margin = new Thickness(8, 6) };
        panel.Children.Add(grid);
        panel.Children.Add(label);
        var mi = new MenuItem { Header = Loc("InsertTable") };
        if (RichEditorIcons.TryCreate(RichEditorIcon.InsertTable) is { } ic) mi.Icon = ic;
        mi.ItemsSource = new Control[] { panel };
        return mi;
    }

    // "Margin" submenu with per-side presets for a block (paragraph, image, or table). The current
    // value is radio-checked; picking one pushes an undo checkpoint and re-measures. Left maps to
    // Block.Indent (the existing left offset); right exists for paragraphs only — nothing flows
    // around images/tables, so a right margin would be invisible there.
    internal MenuItem MarginMenu(Block target)
    {
        // `auto`: lead with Block.AutoTopMargin (NaN, one line gap) — the default top of a table, picture or divider,
        // which no px preset shows checked and nothing else could restore once a preset was picked.
        Control[] Presets(Func<double> get, Action<double> set, bool auto = false)
        {
            var items = new List<Control>();
            foreach (double v in auto ? new[] { Block.AutoTopMargin, 0d, 5, 10, 20, 30 } : new[] { 0d, 5, 10, 20, 30 })
            {
                var mi = new MenuItem
                {
                    Header = double.IsNaN(v) ? Loc("MarginAuto") : $"{v:0} px",
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = double.IsNaN(v) ? double.IsNaN(get()) : Math.Abs(get() - v) < 0.5,
                };
                mi.Click += (_, _) =>
                {
                    if (get().Equals(v)) return; // already in force (NaN included): no undo step that undoes nothing (as the cell v-align radio)
                    if (Document != null) PushUndo();
                    set(v);
                    NotifyStatus(); // content size changed -> re-measure scroll extent
                    InvalidateVisual();
                };
                items.Add(mi);
            }
            return items.ToArray();
        }
        // A paragraph's goes on every selected one, as the rest of this menu does; it went on the caret's alone (round 37).
        Block[] all = target is Paragraph
            ? SelectedParagraphsInOrder().Where(p => ReferenceEquals(p, target) || Document?.Blocks.Contains(p) == true).ToArray()
            : new[] { target };
        Func<double> Of(Func<Block, double> get) => () => Array.TrueForAll(all, b => get(b).Equals(get(target))) ? get(target) : double.NegativeInfinity;
        Action<double> On(Action<Block, double> set) => v => { foreach (var b in all) set(b, v); };
        var sides = new List<Control>
        {
            Sub(Loc("MarginTop"), Presets(Of(b => b.MarginTop), On((b, v) => b.MarginTop = v), auto: target is not Paragraph)),
            Sub(Loc("MarginBottom"), Presets(Of(b => b.MarginBottom), On((b, v) => b.MarginBottom = v))),
            Sub(Loc("MarginLeft"), Presets(Of(b => b.Indent), On((b, v) => b.Indent = v))),
        };
        if (target is Paragraph)
            sides.Add(Sub(Loc("MarginRight"), Presets(Of(b => ((Paragraph)b).MarginRight), On((b, v) => ((Paragraph)b).MarginRight = v))));
        return Sub(Loc("Margin"), sides.ToArray());
    }

    // A context menu with a compact look: smaller font and tight row height/padding so long menus don't
    // dominate the screen. The MenuItem style applies to nested submenu items too.
    private ContextMenu NewContextMenu()
    {
        // Pin the menu's font to the editor's UI font. A ContextMenu opened on this control otherwise
        // inherits FontFamily down from it, so it would drift with whatever the host/theme sets — the
        // menu is chrome and must stay on a stable UI face, never the document's per-run font.
        var menu = new ContextMenu { Placement = PlacementMode.Pointer, FontFamily = DefaultFontFamily };
        menu.Styles.Add(new Style(x => x.OfType<MenuItem>())
        {
            Setters =
            {
                new Setter(MenuItem.FontSizeProperty, 12.0),
                new Setter(MenuItem.MinHeightProperty, 0.0),
                new Setter(MenuItem.PaddingProperty, new Thickness(10, 2)),
            }
        });
        // The theme's arrow, check and radio dot are drawn for its own, taller rows: here the arrow filled the row, and the
        // check was cut at its right end. WinUI's sizes and its paler ink (user request, 2026-12-28). Max sizes, because
        // the theme's template sets Width and Height, which a style does not override; opacity, to fit a light and a dark theme.
        menu.Styles.Add(new Style(x => x.OfType<MenuItem>().Template().OfType<Path>().Name("PART_ChevronPath"))
        {
            Setters =
            {
                new Setter(MaxWidthProperty, 4.5),
                new Setter(MaxHeightProperty, 9.0),
                new Setter(OpacityProperty, 0.78),
            }
        });
        menu.Styles.Add(new Style(x => ToggleMark(x).OfType<Path>())
        {
            Setters =
            {
                new Setter(Shape.StretchProperty, Stretch.Uniform),
                new Setter(MaxWidthProperty, 9.0),
                new Setter(MarginProperty, new Thickness(3, 0, 4, 0)), // the 16 of its column, so the text stays in line
                new Setter(OpacityProperty, 0.62),
            }
        });
        menu.Styles.Add(new Style(x => ToggleMark(x).OfType<Ellipse>())
        {
            Setters =
            {
                new Setter(MaxWidthProperty, 4.5),
                new Setter(MaxHeightProperty, 4.5),
                new Setter(OpacityProperty, 0.62),
            }
        });
        return menu;

        static Selector ToggleMark(Selector? x)
            => x.OfType<MenuItem>().Template().OfType<ContentControl>().Name("PART_ToggleIconPresenter").Descendant();
    }

    internal void CollapseSelectionToCaret()
    {
        _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
    }

    private void ShowContextMenu(Point point)
    {
        if (Document == null) return;
        // A left press clears the block caret first thing (OnPointerPressed), and an inline picture or table held selected;
        // the right-click leaves before that, so they are cleared here. The branches below hold what was clicked.
        // (Held on to, it took the formatting meant for the text, or the block, clicked.)
        _caretBlock = null;
        _selectedInline = null;
        _selectedInlineTable = null;

        bool hadSelection = HasTextOrCellSelection, hasSelection = hadSelection && SelectionHolds(point);

        if (IsReadOnly)
        {
            // An image under the pointer wins even in a viewer, matching the WinUI peer. The generic menu
            // below offers a Copy that acts on the TEXT SELECTION — usually empty when you have just
            // right-clicked a picture — so a reader who wants the image got nothing that could give it to
            // them. The image menu returns after its Copy while read-only, so no editing verb appears.
            var roImage = GetBlockAtPoint(point) as ImageBlock ?? CellImageAtPoint(point);
            if (roImage != null)
            {
                var imgItems = new List<Control>();
                BuildImageMenu(imgItems, roImage);
                var imgMenu = NewContextMenu();
                imgMenu.ItemsSource = imgItems;
                _openContextMenu = imgMenu;
                imgMenu.Open(this);
                return;
            }

            if (hadSelection && !hasSelection) { _caretPosition = GetPositionFromPoint(point); CollapseSelectionToCaret(); ResetCaretBlink(); InvalidateVisual(); }

            // A TABLE right-clicked with nothing selected is selected whole — the cell fill a staged Ctrl+A
            // shows — so Copy takes the table, and the viewer can see that it will. Copy acts on the text
            // selection, which is empty after a right-click: it was greyed out, and a viewer had no way to
            // take a table. The border band (partly outside the grid) counts as the table. From the WinUI peer.
            // A nested or inline table is selected as an object, as a click on its border selects it.
            if (!hasSelection && (NestedTableBorderAtPoint(point) ?? TableLeftOrTopBorderAtPoint(point) ?? ContextMenuTargetTable(point)) is { } roTable)
                hasSelection = roTable.Parent is FlowDocument ? SelectWholeTableForCopy(roTable) : SelectTableObject(roTable);

            var roItems = new List<Control> { Mi(Loc("Copy"), CopySelectionToClipboard, hasSelection, RichEditorIcon.Copy, RichEditorShortcuts.Gesture(RichEditorShortcutId.Copy)), Mi(Loc("SelectAll"), SelectAll, icon: RichEditorIcon.SelectAll, gesture: RichEditorShortcuts.Gesture(RichEditorShortcutId.SelectAll)) };
            var roMenu = NewContextMenu();
            roMenu.ItemsSource = roItems;
            _openContextMenu = roMenu;
            roMenu.Open(this);
            return;
        }

        var items = new List<Control>();
        // The left/top border band lies partly OUTSIDE the grid, where GetBlockAtPoint finds the neighbouring
        // paragraph — so a border is looked for first, as the hover cursor does.
        // A nested table's border is asked first, as the click does (NestedTableBorderAtPoint).
        var nestedEdge = NestedTableBorderAtPoint(point);
        var borderTable = nestedEdge == null ? TableLeftOrTopBorderAtPoint(point) : null;
        var block = (Block?)borderTable ?? GetBlockAtPoint(point);

        bool pictureInPlace = false; // a picture menu leaves the caret where it was — see ResetCaretBlinkInPlace
        if (nestedEdge is { } inlineEdge)
        {
            // A nested table's border — inline, or in a cell: the table as a unit, as a click there selects it —
            // selected as an object, and the table's own menu (Copy takes it; 표 삭제, and 글자처럼 취급). The band lies
            // partly outside the grid, where the surrounding text's menu came up.
            SelectTableObject(inlineEdge);
            BuildTableMenu(items, inlineEdge, null, hasSelection: false);
        }
        else if (block is ImageBlock ib)
        {
            pictureInPlace = true;
            _selectedBlock = ib;
            CollapseSelectionToCaret();
            BuildImageMenu(items, ib);
        }
        else if (CellImageAtPoint(point) is { } cellImg)
        {
            // A block image inside a table cell (P4-2b): GetBlockAtPoint returns the enclosing table, so
            // detect the image via its rendered rect and give it the same image menu as a top-level one.
            pictureInPlace = true;
            _selectedBlock = cellImg;
            CollapseSelectionToCaret();
            BuildImageMenu(items, cellImg);
        }
        else if (block is TableBlock tbk)
        {
            _selectedBlock = null;
            var tp = GetPositionFromPoint(point);
            // A right-click ON the selection acts on it, so the caret stays with it (as the non-table branch and the WinUI
            // port do); off it (SelectionHolds) the caret goes to the clicked cell and the selection ends.
            if (!hasSelection)
            {
                _caretPosition = tp;
                CollapseSelectionToCaret();
            }
            // A right-click on the border does what a click there does — the block caret, the table held as
            // a unit — so the menu is the table's own and its Copy takes the table. It opened the text menu,
            // or the table menu with Copy greyed out (live check, 2026-09-13).
            if (ReferenceEquals(borderTable, tbk) && !hasSelection)
            {
                _caretBlock = tbk; _caretBlockAfter = false;
            }
            // The table is "selected as a structure" when a one-cell block is on it, when the whole table
            // carries the block caret, or when the drag selection spans cells. In those cases show the
            // table-structure menu. Otherwise the user is editing inside a cell (bare caret or text within
            // one cell) -> text-formatting menu with the table ops tucked into a "Table" submenu.
            bool tableStructureMode = ReferenceEquals(MarkedCell()?.tb, tbk)
                || ReferenceEquals(_caretBlock, tbk)
                || (hasSelection && SelectedCellRange(tbk) != null);
            if (tableStructureMode)
                // A table held whole by the block caret (its border) names no cell: the cell items are greyed, as in
                // the WinUI port (user decision, 2026-09-14) — they took the cell nearest the border, one nobody chose.
                BuildTableMenu(items, tbk, ReferenceEquals(_caretBlock, tbk) && !hasSelection ? null : tp.Paragraph, hasSelection);
            else
                // Editing inside a cell: same caret menu as a top-level paragraph, with the table ops in a
                // submenu. Target the INNERMOST table the caret is in (a nested table — P4-2b), not the
                // top-level one GetBlockAtPoint returned, so row/column/merge act on the right table.
                BuildCaretMenu(items, point, hasSelection, MenuCellTable(point, hasSelection, tbk));
        }
        else
        {
            _selectedBlock = null;
            // A right-click inside an INLINE table's cell lands here: its grid hangs off a paragraph's
            // inlines, so GetBlockAtPoint — top-level blocks only — never sees it and the menu used to
            // come up with no table operations at all. Resolving the target from the hit position covers
            // it, exactly as the block-table branch above does.
            BuildCaretMenu(items, point, hasSelection, MenuCellTable(point, hasSelection));
        }

        if (pictureInPlace) ResetCaretBlinkInPlace();
        else ResetCaretBlink();
        InvalidateVisual();

        if (items.Count == 0) return;
        CloseOpenContextMenu();
        var menu = NewContextMenu();
        menu.ItemsSource = items;
        menu.Closed += (_, _) => { if (ReferenceEquals(_openContextMenu, menu)) _openContextMenu = null; };
        _openContextMenu = menu;
        menu.Open(this);
    }

    // Whether a right-click there is on the selection, whose menu it then opens. Elsewhere the caret goes there and the
    // selection ends, as in Word: Paste overwrote the word selected in another paragraph, and a right-click in the text
    // opened the menu of a table whose cells were still selected.
    private bool SelectionHolds(Point point)
    {
        if (GetPositionFromPoint(point) is not { Paragraph: { } p } at) return true;
        if (CellBlockTable() is { } tb) return IsCellOf(tb, p); // anywhere in its table: the table menu
        var (s, e) = _selectionStart.CompareTo(_selectionEnd) > 0 ? (_selectionEnd, _selectionStart) : (_selectionStart, _selectionEnd);
        return s.CompareTo(at) <= 0 && at.CompareTo(e) <= 0;
    }

    private void CloseOpenContextMenu()
    {
        var menu = _openContextMenu;
        _openContextMenu = null;
        menu?.Close();
    }

    // The block image inside a table cell whose rendered rect contains p (P4-2b), or null. Mirrors the
    // click-selection lookup; populated each render in _cellImageRects.
    // The table the right-click menu's table operations should act on: the innermost table enclosing the
    // clicked position, at any depth. Derived from the hit position rather than from GetBlockAtPoint,
    // which only sees top-level blocks — that is what makes it resolve an inline table, whose grid lives
    // in a paragraph's inlines and is never a block of the document.
    internal TableBlock? ContextMenuTargetTable(Point point)
        => GetPositionFromPoint(point).Paragraph is { } p ? FindCell(p)?.tb : null;

    private ImageBlock? CellImageAtPoint(Point p)
    {
        foreach (var ci in _cellImageRects)
            if (ci.rect.Contains(p)) return ci.img;
        return null;
    }

    // The table whose "Table" submenu the text menu carries. Its row/column items take their cell from the CARET
    // (AddTableStructureItems gets _caretPosition.Paragraph), so the table has to be the caret's too: with a
    // selection the right-click keeps the caret, and the table under the pointer could be another one — its rows
    // would be addressed by the caret table's indices. Without a selection the caret has just moved to the pointer.
    private TableBlock? MenuCellTable(Point point, bool hasSelection, TableBlock? fallback = null)
        => hasSelection
            ? (_caretPosition.Paragraph is { } cp && FindCell(cp) is { } loc ? loc.tb : null)
            : ContextMenuTargetTable(point) ?? fallback;

    // The caret-position menu (inline-image / hyperlink / text), shared by top-level paragraphs and
    // table cells so the two stay identical. `cellTable` non-null means the caret is inside that table's
    // cell: BuildTextMenu then drops the table-insert picker and appends a "Table" submenu.
    private void BuildCaretMenu(List<Control> items, Point point, bool hasSelection, TableBlock? cellTable)
    {
        var tp = GetPositionFromPoint(point);
        // Right-clicking exactly on an inline image (and not over a selection) gets its own menu.
        var inlineImg = !hasSelection && tp.Paragraph != null ? InlineImageAt(tp.Paragraph, tp.Offset) : null;
        if (!hasSelection)
        {
            _caretPosition = tp;
            CollapseSelectionToCaret();
        }
        if (inlineImg != null && tp.Paragraph != null)
        {
            _selectedInline = (tp.Paragraph, inlineImg); // show selection chrome for the menu target
            BuildInlineImageMenu(items, tp.Paragraph, inlineImg);
        }
        else
        {
            _selectedInline = null;
            var link = GetLinkRunAtPoint(point);
            if (link != null && !string.IsNullOrEmpty(link.NavigateUri))
                BuildLinkMenu(items, hasSelection, link);
            else
                BuildTextMenu(items, hasSelection, link, cellTable);
        }
    }

    // `canCopy`: Copy, Cut and Delete have something to act on without a text selection — the block caret's table, or
    // a table selected as an object (Cut and Delete remove it: RemoveSelectedTableObject). A cell block's Cut takes
    // whole rows, columns or the table (CutCellBlock); its Delete empties the cells.
    private void AddClipboardItems(List<Control> items, bool hasSelection, bool canCopy = false)
    {
        items.Add(Mi(Loc("Cut"), () => { _ = CutAsync(); }, hasSelection || canCopy, RichEditorIcon.Cut, RichEditorShortcuts.Gesture(RichEditorShortcutId.Cut)));
        items.Add(Mi(Loc("Copy"), CopySelectionToClipboard, hasSelection || canCopy, RichEditorIcon.Copy, RichEditorShortcuts.Gesture(RichEditorShortcutId.Copy)));
        items.Add(Mi(Loc("Paste"), () => { _ = PasteFromClipboardAsync(); }, icon: RichEditorIcon.Paste, gesture: RichEditorShortcuts.Gesture(RichEditorShortcutId.Paste)));
        items.Add(Mi(Loc("Delete"), DeleteSelection, hasSelection || canCopy, RichEditorIcon.Delete));
    }

    // ── 글자 모양 (character shape) ── quick toggles (checked) + font larger/smaller + clear. The precise
    // pickers (specific size, text color, highlight, font family) are toolbar-only, HWP-style.
    // Always enabled: without a selection a toggle acts on the caret's word or arms the format for the next typed
    // text, as Ctrl+B does — greying them out without a selection hid a command that works (converged with the
    // WinUI port, 2026-09-13). The same for ClearFormatting.
    private MenuItem CharacterFormatSub(CaretFormat fmt) => Sub(Loc("CharacterFormat"),
        CheckItem(Loc("Bold"), fmt.Bold, ToggleBold, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Bold)),
        CheckItem(Loc("Italic"), fmt.Italic, ToggleItalic, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Italic)),
        CheckItem(Loc("Underline"), fmt.Underline, ToggleUnderline, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Underline)),
        CheckItem(Loc("Strikethrough"), fmt.Strike, ToggleStrikethrough, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Strikethrough)),
        new Separator(),
        Mi(Loc("FontSizeIncrease"), IncreaseFontSize, true, RichEditorIcon.FontSizeIncrease, RichEditorShortcuts.Gesture(RichEditorShortcutId.FontLarger)),
        Mi(Loc("FontSizeDecrease"), DecreaseFontSize, true, RichEditorIcon.FontSizeDecrease, RichEditorShortcuts.Gesture(RichEditorShortcutId.FontSmaller)),
        new Separator(),
        Mi(Loc("ClearFormatting"), ClearFormatting, true, RichEditorIcon.ClearFormatting));

    // 문단 모양 (paragraph shape): alignment as a radio group (current value checked) + indent + margin,
    // flattened into one level (HWP-style — no nested 정렬/여백 submenus).
    private MenuItem BuildParagraphFormatSub(CaretFormat fmt)
    {
        var children = new List<Control>
        {
            RadioItem(Loc("AlignLeft"), "ctxAlign", fmt.Align == TextAlignment.Left, () => SetTextAlignment(TextAlignment.Left), RichEditorShortcuts.Gesture(RichEditorShortcutId.AlignLeft)),
            RadioItem(Loc("AlignCenter"), "ctxAlign", fmt.Align == TextAlignment.Center, () => SetTextAlignment(TextAlignment.Center), RichEditorShortcuts.Gesture(RichEditorShortcutId.AlignCenter)),
            RadioItem(Loc("AlignRight"), "ctxAlign", fmt.Align == TextAlignment.Right, () => SetTextAlignment(TextAlignment.Right), RichEditorShortcuts.Gesture(RichEditorShortcutId.AlignRight)),
            RadioItem(Loc("AlignJustify"), "ctxAlign", fmt.Align == TextAlignment.Justify, () => SetTextAlignment(TextAlignment.Justify), RichEditorShortcuts.Gesture(RichEditorShortcutId.AlignJustify)),
            new Separator(),
            Mi(Loc("IndentIncrease"), () => Indent(20), true, RichEditorIcon.IndentIncrease, RichEditorShortcuts.Gesture(RichEditorShortcutId.IndentIncrease)),
            Mi(Loc("IndentDecrease"), () => Indent(-20), true, RichEditorIcon.IndentDecrease, RichEditorShortcuts.Gesture(RichEditorShortcutId.IndentDecrease)),
        };
        // Margin (top-level paragraphs only — cell paragraphs lay out inside the cell).
        if (ReportedParagraph() is { } mp && Document != null && Document.Blocks.IndexOf(mp) >= 0)
        {
            children.Add(new Separator());
            children.Add(MarginMenu(mp));
        }
        return Sub(Loc("ParagraphFormat"), children.ToArray());
    }

    // ── 목록 (list) — promoted to top level; bullet/number/quote states are checked to reflect the caret.
    private MenuItem ListSub(CaretFormat fmt) => Sub(Loc("List"),
        CheckItem(Loc("BulletList"), fmt.List == ListKind.Bullet, ToggleBullet, gesture: RichEditorShortcuts.Gesture(RichEditorShortcutId.BulletList)),
        Sub(Loc("BulletStyle"),
            Mi("•", () => SetListStyle(ListMarkerStyle.Disc)),
            Mi("◦", () => SetListStyle(ListMarkerStyle.Circle)),
            Mi("▪", () => SetListStyle(ListMarkerStyle.Square)),
            Mi("–", () => SetListStyle(ListMarkerStyle.Dash))),
        CheckItem(Loc("NumberedList"), fmt.List == ListKind.Ordered, ToggleNumbering, gesture: RichEditorShortcuts.Gesture(RichEditorShortcutId.NumberedList)),
        Sub(Loc("NumberStyle"),
            Mi("1.", () => SetListStyle(ListMarkerStyle.Decimal)),
            Mi("1)", () => SetListStyle(ListMarkerStyle.DecimalParen)),
            Mi("a)", () => SetListStyle(ListMarkerStyle.LowerAlpha)),
            Mi("A)", () => SetListStyle(ListMarkerStyle.UpperAlpha)),
            Mi("i)", () => SetListStyle(ListMarkerStyle.LowerRoman))),
        new Separator(),
        CheckItem(Loc("Quote"), fmt.Quote, ToggleQuote));

    // ── 제목 (heading / style) — promoted to top level, radio-checked at the current level.
    private MenuItem HeadingSub(CaretFormat fmt) => Sub(Loc("Heading"),
        HeadingRadio(Loc("Heading1"), 1, fmt.Heading), HeadingRadio(Loc("Heading2"), 2, fmt.Heading),
        HeadingRadio(Loc("Heading3"), 3, fmt.Heading), HeadingRadio(Loc("Heading4"), 4, fmt.Heading),
        HeadingRadio(Loc("Heading5"), 5, fmt.Heading), HeadingRadio(Loc("Heading6"), 6, fmt.Heading),
        new Separator(),
        HeadingRadio(Loc("BodyText"), 0, fmt.Heading));

    // A heading level as a radio item within the 제목 group (current level checked); carries its Ctrl+Alt+n hint.
    private MenuItem HeadingRadio(string header, int level, int current)
    {
        // Heading1..6 are consecutive enum values; level 0 = body text.
        var sc = level == 0 ? RichEditorShortcutId.BodyText : (RichEditorShortcutId)((int)RichEditorShortcutId.Heading1 + level - 1);
        return RadioItem(header, "ctxHeading", current == level, () => SetHeading(level), RichEditorShortcuts.Gesture(sc));
    }

    /// <summary>Inserts a horizontal rule (<see cref="DividerBlock"/>) at the caret position.</summary>
    public void InsertDivider()
    {
        if (Document == null || IsReadOnly) return;
        PushUndo();
        InsertBlockAtCaret(new DividerBlock());
        InvalidateVisual();
    }

    // The caret-position text menu. `cellTable` non-null means the caret is inside that table's cell:
    // the menu is identical to a top-level paragraph's, except the table-insert picker is dropped (no
    // nested tables yet) and the table-structure operations are appended as a "Table" submenu.
    internal void BuildTextMenu(List<Control> items, bool hasSelection, Run? link, TableBlock? cellTable = null)
    {
        var fmt = GetCaretFormat(); // current caret state → radio/check reflection
        AddClipboardItems(items, hasSelection);
        items.Add(new Separator());

        if (ShowFormattingMenu)
        {
            // HWP-style: 글자 모양 / 문단 모양 / 목록 / 제목 grouping submenus (flattened — alignment and
            // margin under 문단 모양, list/heading promoted to top level). Full formatting opt-in.
            items.Add(CharacterFormatSub(fmt));
            items.Add(BuildParagraphFormatSub(fmt));
            items.Add(ListSub(fmt));
            items.Add(HeadingSub(fmt));
        }
        else
        {
            // Slim (default): just the quick character toggles, checked to reflect the caret. The rich
            // formatting groups live on the toolbar; opt in with ShowFormattingMenu for a toolbar-less host.
            // Always enabled — see CharacterFormatSub.
            items.Add(CheckItem(Loc("Bold"), fmt.Bold, ToggleBold, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Bold)));
            items.Add(CheckItem(Loc("Italic"), fmt.Italic, ToggleItalic, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Italic)));
            items.Add(CheckItem(Loc("Underline"), fmt.Underline, ToggleUnderline, true, RichEditorShortcuts.Gesture(RichEditorShortcutId.Underline)));
        }

        items.Add(new Separator());
        if (link != null && !string.IsNullOrEmpty(link.NavigateUri))
        {
            items.Add(Mi(Loc("OpenLink"), () => ActivateLink(link.NavigateUri!), CanActivateLink(link.NavigateUri), RichEditorIcon.OpenLink));
            items.Add(Mi(Loc("EditLink"), () => { _ = EditHyperlinkAsync(link.NavigateUri, link); }, icon: RichEditorIcon.EditLink));
            items.Add(Mi(Loc("RemoveLink"), () => SetHyperlink(null, link), icon: RichEditorIcon.RemoveLink));
        }
        else
        {
            // Enabled without a selection too: the link goes on the caret's word (SetHyperlink).
            items.Add(Mi(Loc("InsertLink"), () => { _ = EditHyperlinkAsync(null, null); }, true, RichEditorIcon.InsertLink,
                RichEditorShortcuts.Gesture(RichEditorShortcutId.InsertLink)));
        }
        items.Add(new Separator());
        items.Add(Mi(Loc("SelectAll"), SelectAll, icon: RichEditorIcon.SelectAll, gesture: RichEditorShortcuts.Gesture(RichEditorShortcutId.SelectAll)));
        items.Add(Mi(Loc("Undo"), DoUndo, CanUndo, RichEditorIcon.Undo, RichEditorShortcuts.Gesture(RichEditorShortcutId.Undo)));
        items.Add(Mi(Loc("Redo"), DoRedo, CanRedo, RichEditorIcon.Redo, RichEditorShortcuts.Gesture(RichEditorShortcutId.Redo)));
        // Block-insert items appear only when the corresponding feature flag is enabled (N3.5). Inside a
        // cell, image/divider/table all insert into the cell (P4-2a/P4-2b nested tables).
        if (AllowTables || AllowImages) items.Add(new Separator());
        if (AllowTables) items.Add(BuildInsertTableMenu());
        if (AllowImages) items.Add(Mi(Loc("InsertImage"), () => { _ = InsertImageFromFileAsync(); }, icon: RichEditorIcon.InsertImage));
        if (AllowTables || AllowImages) items.Add(Mi(Loc("InsertDivider"), InsertDivider, icon: RichEditorIcon.InsertDivider));
        // Inside a cell: row/column/merge/delete-table operations live in a "Table" submenu.
        if (cellTable != null)
        {
            var tableItems = new List<Control>();
            AddTableStructureItems(tableItems, cellTable, _caretPosition.Paragraph, hasSelection);
            items.Add(new Separator());
            items.Add(SelectCellItem(_caretPosition.Paragraph)); // in reach while editing the cell, not only in the submenu
            items.Add(Sub(Loc("TableOps"), tableItems.ToArray()));
        }
    }

    internal void BuildImageMenu(List<Control> items, ImageBlock img)
    {
        // Edit
        items.Add(Mi(Loc("Copy"), () => { _ = CopyImageToClipboardAsync(img.RawBytes, img.RawBytes == null ? img.Image : null, inline: false, img.Width, img.Height); }, HasPicture(img), RichEditorIcon.Copy, RichEditorShortcuts.Gesture(RichEditorShortcutId.Copy)));
        // A viewer gets the copy and nothing else. Everything below MUTATES the image — resize, promote
        // to a character, margins, replace, save, delete — so a read-only editor must not offer any of
        // it. Copy is the whole point of reaching this menu in a viewer: it copies the IMAGE, which the
        // generic read-only menu's Copy cannot do (that one acts on the text selection).
        if (IsReadOnly) return;
        // 개체 모양 (object shape): size preset, 글자처럼 취급, margin.
        items.Add(new Separator());
        // Size presets in a submenu. "Original" resets to natural size; the fractions scale the
        // current display size (so they compound). Width/Height only — encoded bytes untouched.
        items.Add(Sub(Loc("ImageSize"),
            Mi(Loc("OriginalSize"), () => ResetImageSize(img), HasPicture(img)),
            Mi(Loc("HalfSize"), () => ScaleImageSize(img, 1.0 / 2), HasPicture(img)),
            Mi(Loc("ThirdSize"), () => ScaleImageSize(img, 1.0 / 3), HasPicture(img)),
            Mi(Loc("QuarterSize"), () => ScaleImageSize(img, 1.0 / 4), HasPicture(img))));
        // HWP-style toggle: unchecked here (block image); checking it demotes to an inline character.
        // A cell image converts too: the inline lands in a paragraph of its own cell.
        items.Add(CheckItem(Loc("InlineWithText"), false, () => ConvertImageBlockToInline(img), img.Parent is FlowDocument or TableCell));
        items.Add(MarginMenu(img));
        // Accessibility description (HTML alt). Round-trips through JSON/.flow and HTML.
        items.Add(Mi(Loc("AltText"), () => { _ = EditImageAltTextAsync(img, null); }));
        // File ops: replace / save.
        items.Add(new Separator());
        items.Add(Mi(Loc("ReplaceImage"), () => { _ = ReplaceImageAsync(img); }, icon: RichEditorIcon.ReplaceImage));
        items.Add(Mi(Loc("SaveImageAs"), () => { _ = SaveImageAsync(img); }, HasPicture(img), RichEditorIcon.SaveImageAs));
        // Delete
        items.Add(new Separator());
        items.Add(Mi(Loc("Delete"), () => DeleteBlock(img), icon: RichEditorIcon.Delete));
    }

    // Concise menu shown when right-clicking a hyperlink: link actions + copy, no formatting clutter.
    internal void BuildLinkMenu(List<Control> items, bool hasSelection, Run link)
    {
        items.Add(Mi(Loc("OpenLink"), () => ActivateLink(link.NavigateUri!), CanActivateLink(link.NavigateUri), RichEditorIcon.OpenLink));
        items.Add(Mi(Loc("EditLink"), () => { _ = EditHyperlinkAsync(link.NavigateUri, link); }, icon: RichEditorIcon.EditLink));
        items.Add(Mi(Loc("RemoveLink"), () => SetHyperlink(null, link), icon: RichEditorIcon.RemoveLink));
        items.Add(Mi(Loc("CopyLink"), () =>
        {
            if (link.NavigateUri != null) TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(link.NavigateUri);
        }, !string.IsNullOrEmpty(link.NavigateUri), RichEditorIcon.CopyLink));
        items.Add(new Separator());
        items.Add(Mi(Loc("Copy"), CopySelectionToClipboard, hasSelection, RichEditorIcon.Copy));
    }

    // Menu for an inline image (small in-paragraph icon): mirrors the block-image menu but operates on
    // the InlineImage in place.
    internal void BuildInlineImageMenu(List<Control> items, Paragraph p, InlineImage img)
    {
        // Edit
        items.Add(Mi(Loc("Copy"), () => { _ = CopyImageToClipboardAsync(img.RawBytes, img.RawBytes == null ? img.Image : null, inline: true, img.Width, img.Height); }, HasPicture(img), RichEditorIcon.Copy, RichEditorShortcuts.Gesture(RichEditorShortcutId.Copy)));
        if (IsReadOnly) return; // see BuildImageMenu: everything below mutates the image
        // 개체 모양 (object shape): size preset + 글자처럼 취급.
        items.Add(new Separator());
        items.Add(Sub(Loc("ImageSize"),
            Mi(Loc("OriginalSize"), () => ResetInlineImageSize(img), HasPicture(img)),
            Mi(Loc("HalfSize"), () => ScaleInlineImageSize(img, 1.0 / 2), HasPicture(img)),
            Mi(Loc("ThirdSize"), () => ScaleInlineImageSize(img, 1.0 / 3), HasPicture(img)),
            Mi(Loc("QuarterSize"), () => ScaleInlineImageSize(img, 1.0 / 4), HasPicture(img))));
        // Checked here (inline = treated as a character). Unchecking promotes back to a block image, in the paragraph's
        // own list — a cell's too.
        bool canBlock = Document != null && BlockListOf(p) != null;
        items.Add(CheckItem(Loc("InlineWithText"), true, () => ConvertInlineImageToBlock(p, img), canBlock));
        // Accessibility description (HTML alt). Round-trips through JSON/.flow and HTML.
        items.Add(Mi(Loc("AltText"), () => { _ = EditImageAltTextAsync(null, img); }));
        // File ops: replace / save.
        items.Add(new Separator());
        items.Add(Mi(Loc("ReplaceImage"), () => { _ = ReplaceInlineImageAsync(img); }, icon: RichEditorIcon.ReplaceImage));
        items.Add(Mi(Loc("SaveImageAs"), () => { _ = SaveBitmapAsync(img.RawBytes, img.RawBytes == null ? img.Image : null); }, HasPicture(img), RichEditorIcon.SaveImageAs));
        // Delete
        items.Add(new Separator());
        items.Add(Mi(Loc("Delete"), () => DeleteInlineImage(p, img), icon: RichEditorIcon.Delete));
    }

    internal void BuildTableMenu(List<Control> items, TableBlock tb, Paragraph? cell, bool hasSelection)
    {
        AddClipboardItems(items, hasSelection, canCopy: ReferenceEquals(_caretBlock, tb) || ReferenceEquals(_selectedBlock, tb)
            || ReferenceEquals(_selectedInlineTable?.it.Table, tb));
        items.Add(new Separator());
        items.Add(SelectCellItem(cell));
        items.Add(new Separator());
        AddTableStructureItems(items, tb, cell, hasSelection);
    }

    // The table-structure operations (row/column insert-delete, cell merge, margin, delete table).
    // Used both as the body of the table-selection menu and as a "Table" submenu inside the cell-text
    // menu (right-clicking while editing inside a cell).
    // Cell vertical alignment (HWP/Word's 세로 정렬). The alignment lives on the ANCHOR cell — a covered
    // cell has no content of its own — and only shifts where the content sits inside the cell box, so
    // nothing needs re-measuring: the table layout cache holds cell rects, and the offset is computed
    // from the rect at draw and hit-test time.
    private MenuItem BuildCellVAlignSub(TableBlock tb, int r, int c)
    {
        var (ar, ac) = tb.AnchorOf(r, c);
        var target = tb.Cells[ar][ac];
        var cells = MenuTargetCells(tb, r, c); // every cell of a cell block, as the background beside it
        MenuItem Opt(string key, CellVerticalAlignment va) =>
            RadioItem(Loc(key), "ctxCellVAlign", target.VerticalAlignment == va, () =>
            {
                if (Document == null || IsReadOnly || cells.All(cell => cell.VerticalAlignment == va)) return;
                PushUndo();
                foreach (var cell in cells) cell.VerticalAlignment = va;
                InvalidateVisual();
                NotifyStatus(); // the toolbar's Undo
            });
        return Sub(Loc("CellVerticalAlign"),
            Opt("VAlignTop", CellVerticalAlignment.Top),
            Opt("VAlignCenter", CellVerticalAlignment.Center),
            Opt("VAlignBottom", CellVerticalAlignment.Bottom));
    }

    // 셀 선택 (F5): the cell as a ONE-cell block — dragging across cells can never produce one. In the table menu after
    // the clipboard verbs, and in a cell's text menu right above the "Table" submenu (user decision, 2026-09-14: in
    // reach while editing). Greyed with no cell (a table held whole by its border).
    private MenuItem SelectCellItem(Paragraph? cell)
    {
        var loc = cell != null ? FindCell(cell) : null;
        return Mi(Loc("SelectCell"), () =>
        {
            if (loc is not { } lc) return;
            var (ar, ac) = lc.tb.AnchorOf(lc.r, lc.c);
            SelectCellAsBlock(lc.tb, lc.tb.Cells[ar][ac]);
        }, loc != null, gesture: RichEditorShortcuts.Gesture(RichEditorShortcutId.SelectCell));
    }

    // 셀 배경: the toolbar's palette as a swatch grid inside the submenu (as the table-size picker is), plus "none".
    // The model and every format already carried TableCell.Background; this is the way to set it here (the WinUI
    // port had it; converged 2026-09-14).
    internal MenuItem BuildCellBackgroundSub(TableBlock tb, int r, int c)
    {
        var targets = MenuTargetCells(tb, r, c);
        void Apply(IBrush? brush)
        {
            _openContextMenu?.Close();
            if (Document == null || IsReadOnly || targets.Count == 0) return;
            if (targets.All(cell => (cell.Background as ISolidColorBrush)?.Color == (brush as ISolidColorBrush)?.Color)) return; // already so: no empty undo step
            PushUndo();
            foreach (var cell in targets) cell.Background = brush;
            InvalidateVisual();
            NotifyStatus();
        }
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Columns = 8 };
        foreach (var hex in RichEditorToolbar.Palette)
        {
            Color color;
            try { color = Color.Parse(hex); }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); color = Colors.Black; } // as the toolbar's swatches
            var swatch = new Border
            {
                Width = 18, Height = 18, Margin = new Thickness(1),
                Background = new SolidColorBrush(color), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            };
            swatch.PointerPressed += (_, _) => Apply(new SolidColorBrush(color));
            grid.Children.Add(swatch);
        }
        var none = new Button { Content = Loc("HighlightNone"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) };
        none.Click += (_, _) => Apply(null);
        var panel = new StackPanel { Margin = new Thickness(8, 6) };
        panel.Children.Add(grid);
        panel.Children.Add(none);
        return new MenuItem { Header = Loc("CellBackground"), IsEnabled = !IsReadOnly && targets.Count > 0, ItemsSource = new Control[] { panel } };
    }

    // The cells a background or a vertical alignment goes on: the cell block when one is on this table (a one-cell block included), else the
    // cell (r, c); none when the right-click was on the border with no block.
    private List<TableCell> MenuTargetCells(TableBlock tb, int r, int c)
    {
        var result = new List<TableCell>();
        if (SelectedCellRange(tb) is { } rg)
        {
            foreach (var (rr, cc, cell) in tb.LogicalCells())
                if (rr >= rg.r0 && rr <= rg.r1 && cc >= rg.c0 && cc <= rg.c1) result.Add(cell);
        }
        else if (r >= 0 && c >= 0)
        {
            var (ar, ac) = tb.AnchorOf(r, c);
            result.Add(tb.Cells[ar][ac]);
        }
        return result;
    }

    internal void AddTableStructureItems(List<Control> items, TableBlock tb, Paragraph? cell, bool hasSelection)
    {
        var loc = cell != null ? CellOf(tb, cell) : null;
        int r = loc?.r ?? -1;
        int c = loc?.c ?? -1;
        // Past the caret cell's whole merged area (PastMerge) — shared with the public caret commands.
        var (rBelow, cRight) = loc is { } at ? PastMerge(at.tb, at.r, at.c) : (r + 1, c + 1);
        // Delete Row and Delete Column take every row or column of the cell block the menu is on (1.5.0); the public
        // DeleteRow() and DeleteColumn() are still the caret's one.
        var range = SelectedCellRange(tb);
        var (r0, r1) = range is { } rr && r >= rr.r0 && r <= rr.r1 ? (rr.r0, rr.r1) : (r, r);
        var (c0, c1) = range is { } cr && c >= cr.c0 && c <= cr.c1 ? (cr.c0, cr.c1) : (c, c);
        items.Add(Mi(Loc("InsertRowAbove"), () => TableInsertRow(tb, r), r >= 0, RichEditorIcon.InsertRowAbove));
        items.Add(Mi(Loc("InsertRowBelow"), () => TableInsertRow(tb, rBelow), r >= 0, RichEditorIcon.InsertRowBelow));
        items.Add(Mi(Loc("DeleteRow"), () => TableDeleteRows(tb, r0, r1), r >= 0 && tb.Rows > 1, RichEditorIcon.DeleteRow));
        items.Add(new Separator());
        items.Add(Mi(Loc("InsertColumnLeft"), () => TableInsertColumn(tb, c), c >= 0, RichEditorIcon.InsertColumnLeft));
        items.Add(Mi(Loc("InsertColumnRight"), () => TableInsertColumn(tb, cRight), c >= 0, RichEditorIcon.InsertColumnRight));
        items.Add(Mi(Loc("DeleteColumn"), () => TableDeleteColumns(tb, c0, c1), c >= 0 && tb.Columns > 1, RichEditorIcon.DeleteColumn));
        items.Add(new Separator());
        bool canMerge = range is { } rg && IsCleanRect(tb, rg.r0, rg.c0, rg.r1, rg.c1);
        items.Add(Mi(Loc("MergeCells"), () =>
        {
            if (range is not { } g) return;
            if (Document != null) PushUndo();
            tb.MergeCells(g.r0, g.c0, g.r1, g.c1);
            if (Document != null) UpdateParents(Document);
            var (ar, ac) = tb.AnchorOf(g.r0, g.c0);
            if (!SelectCellContents(tb.Cells[ar][ac])) FocusCell(tb.Cells[ar][ac].Para);
            InvalidateTableChain(tb);
            InvalidateMeasure();
            InvalidateVisual();
        }, canMerge, RichEditorIcon.MergeCells));
        bool canUnmerge = r >= 0 && c >= 0 && (tb.SpanOf(r, c).cs > 1 || tb.SpanOf(r, c).rs > 1);
        items.Add(Mi(Loc("UnmergeCells"), () =>
        {
            if (Document != null) PushUndo();
            tb.UnmergeCell(r, c);
            if (Document != null) UpdateParents(Document);
            if (!SelectCellContents(tb.Cells[r][c])) FocusCell(tb.Cells[r][c].Para);
            InvalidateTableChain(tb);
            InvalidateMeasure();
            InvalidateVisual();
        }, canUnmerge, RichEditorIcon.UnmergeCells));
        items.Add(new Separator());
        // An item that does not apply is greyed, not dropped (user decision, 2026-09-14): the same items in the same
        // places as the WinUI port's table menu.
        items.Add(r >= 0 && c >= 0 ? BuildCellVAlignSub(tb, r, c) : new MenuItem { Header = Loc("CellVerticalAlign"), IsEnabled = false });
        items.Add(BuildCellBackgroundSub(tb, r, c));
        items.Add(MarginMenu(tb));
        // HWP-style "treat as character": a block table can become inline (a table nested in a cell, within its cell);
        // an inline table can promote back to a block in its host paragraph's list.
        if (tb.Parent is FlowDocument or TableCell)
        {
            var asChar = new MenuItem { Header = Loc("InlineWithText"), ToggleType = MenuItemToggleType.CheckBox, IsChecked = false };
            asChar.Click += (_, _) => ConvertTableBlockToInline(tb);
            items.Add(asChar);
        }
        else if (tb.Parent is InlineTable itw && itw.Parent is Paragraph itHost)
        {
            var asChar = new MenuItem
            {
                Header = Loc("InlineWithText"),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = true,
                IsEnabled = Document != null && BlockListOf(itHost) != null,
            };
            asChar.Click += (_, _) => ConvertInlineTableToBlock(itHost, itw);
            items.Add(asChar);
        }
        items.Add(new Separator());
        items.Add(Mi(Loc("DeleteTable"), () =>
        {
            if (tb.Parent is InlineTable it2 && it2.Parent is Paragraph host2) DeleteInlineTable(host2, it2);
            else DeleteBlock(tb);
        }, icon: RichEditorIcon.DeleteTable));
    }
}
