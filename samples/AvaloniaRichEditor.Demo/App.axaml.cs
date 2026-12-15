using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using AvaloniaRichEditor.Demo.Views;

namespace AvaloniaRichEditor.Demo;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = BenchHarness.Enabled
                ? new BenchWindow()
                : new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }
}