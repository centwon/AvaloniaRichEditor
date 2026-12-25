using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AvaloniaRichEditor;
using AvaloniaRichEditor.Controls;

namespace AvaloniaRichEditor.Demo.Views;

// Print preview + output (P-milestone Phase 3/4): pages rendered by the library's RenderPrintPage
// at screen DPI, stacked on a grey desk, with printer selection / print / save-as-PDF on top.
// Printing uses System.Drawing.Printing — a host-app concern; the library stays dependency-free.
internal class PrintPreviewWindow : Window
{
    private readonly RichEditor _editor;
    private readonly ComboBox _printerCombo;
    private readonly TextBlock _status;
    private readonly System.Collections.Generic.List<Avalonia.Media.Imaging.Bitmap> _renderedPages = new();

    private static string Loc(string key) => RichEditorLocalization.GetString(key);
    private static string Lang => RichEditorLocalization.Language.ToLowerInvariant();
    private static string DemoText(string en, string ko, string es) => Lang switch { "ko" => ko, "es" => es, _ => en };

    public PrintPreviewWindow(RichEditor editor)
    {
        _editor = editor;
        int pages = editor.GetPrintPageCount();
        Title = $"{DemoText("Print Preview", "인쇄 미리 보기", "Vista previa de impresión")} — {pages}p";
        Width = 900;
        Height = 1000;

        // Toolbar: printer picker + print + save-as-PDF. Printing is Windows-only (System.Drawing);
        // PDF export works everywhere (library code, no dependencies).
        _printerCombo = new ComboBox { MinWidth = 220, FontSize = 12 };
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
        {
            try
            {
                var printers = System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().ToList();
                _printerCombo.ItemsSource = printers;
                string def = new System.Drawing.Printing.PrinterSettings().PrinterName;
                _printerCombo.SelectedIndex = Math.Max(0, printers.IndexOf(def));
            }
            catch { /* no printing subsystem — combo stays empty, print button will report */ }
        }

        var printBtn = new Button { Content = Loc("Print"), FontSize = 12 };
        printBtn.Click += async (_, _) => await GuardAsync(() =>
            OperatingSystem.IsWindowsVersionAtLeast(6, 1)
                ? Print()
                : throw new PlatformNotSupportedException(DemoText(
                    "Printing requires Windows; use Save PDF instead.",
                    "인쇄는 Windows에서만 지원됩니다. 대신 PDF 저장을 사용해 주세요.",
                    "La impresión solo está disponible en Windows; utilice Guardar PDF.")));
        var pdfBtn = new Button { Content = DemoText("Save PDF", "PDF 저장", "Guardar PDF"), FontSize = 12 };
        pdfBtn.Click += async (_, _) => await GuardAsync(SavePdfAsync);
        _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray, FontSize = 12 };

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(10, 8),
            Children = { _printerCombo, printBtn, pdfBtn, _status }
        };

        var stack = new StackPanel
        {
            Spacing = 16,
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var paper = editor.GetPaperPixelSize();
        try
        {
            for (int i = 0; i < pages; i++)
            {
                var bmp = editor.RenderPrintPage(i);
                _renderedPages.Add(bmp);
                stack.Children.Add(new Border
                {
                    BorderBrush = new SolidColorBrush(Color.Parse("#CFCFCF")),
                    BorderThickness = new Thickness(1),
                    BoxShadow = BoxShadows.Parse("0 1 10 0 #40000000"),
                    Child = new Image
                    {
                        Source = bmp,
                        Width = paper.Width,
                        Height = paper.Height
                    }
                });
            }
        }
        catch
        {
            foreach (var bmp in _renderedPages) bmp.Dispose();
            _renderedPages.Clear();
            throw;
        }
        Closed += (_, _) =>
        {
            foreach (var bmp in _renderedPages) bmp.Dispose();
            _renderedPages.Clear();
        };

        var dock = new DockPanel();
        var barHost = new ThemeVariantScope
        {
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light,
            Child = new Border { Background = new SolidColorBrush(Color.Parse("#F5F6F8")), Child = bar },
        };
        DockPanel.SetDock(barHost, Dock.Top);
        dock.Children.Add(barHost);
        dock.Children.Add(new ScrollViewer
        {
            Content = stack,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, // a landscape page is wider than the window
            Background = new SolidColorBrush(Color.Parse("#9E9E9E"))
        });
        Content = dock;
    }

    private async System.Threading.Tasks.Task GuardAsync(Func<System.Threading.Tasks.Task> action)
    {
        try { _status.Text = ""; await action(); }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    private System.Threading.Tasks.Task Print()
    {
        using var doc = new System.Drawing.Printing.PrintDocument();
        doc.DefaultPageSettings.Landscape = _editor.PageOrientation == RichEditorPageOrientation.Landscape;
        if (_printerCombo.SelectedItem is string printer) doc.PrinterSettings.PrinterName = printer;
        int page = 0, total = _editor.GetPrintPageCount();
        doc.PrintPage += (_, e) =>
        {
            // Render at print DPI, hand to GDI+ as PNG. PageBounds covers the full sheet; the
            // printer's hardware margins clip less than the page's own 48px (~0.5in) margins.
            using var av = _editor.RenderPrintPage(page, 300);
            using var ms = new MemoryStream();
            av.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            ms.Position = 0;
            using var img = System.Drawing.Image.FromStream(ms);
            e.Graphics!.DrawImage(img, e.PageBounds);
            page++;
            e.HasMorePages = page < total;
        };
        doc.Print();
        _status.Text = DemoText("Sent to printer.", "인쇄를 보냈습니다.", "Enviado a la impresora.");
        return System.Threading.Tasks.Task.CompletedTask;
    }

    private async System.Threading.Tasks.Task SavePdfAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "document.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = new[] { new FilePickerFileType(Loc("FileFilterPdf")) { Patterns = new[] { "*.pdf" } } }
        });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        _editor.SavePdf(stream); // UI thread by contract (renders pages)
        _status.Text = DemoText("PDF saved.", "PDF를 저장했습니다.", "PDF guardado.");
    }
}
