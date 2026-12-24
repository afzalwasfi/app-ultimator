using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using AppUltimator.App.Branding;
using AppUltimator.App.Services;
using AppUltimator.App.Services.Icons;
using AppUltimator.App.Settings;
using AppUltimator.App.ViewModels;
using AppUltimator.App.Views;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Engine;

namespace AppUltimator.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var options = Program.Options;
        if (options.RenderIconDirectory is { } iconDir)
        {
            IconExporter.Export(iconDir);
            if (options.IconSheetPath is { } sheet)
            {
                IconExporter.WriteContactSheet(sheet);
            }

            Console.WriteLine("icon.ico sizes: " + string.Join(", ", IconExporter.ReadIcoSizes(Path.Combine(iconDir, "icon.ico"))));
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Startup += (_, _) => Dispatcher.UIThread.Post(() => desktop.Shutdown(0));
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var log = new FileAppLog();
        log.Info($"App Ultimator starting ({(options.Demo ? "demo" : "live")}){(options.IsScreenshot ? ", screenshot mode" : string.Empty)}");

        // Screenshot mode ignores saved settings so the output is reproducible.
        var store = new SettingsStore(AppPaths.SettingsFile, log, readOnly: options.IsScreenshot);
        var vm = new MainViewModel(UpdateEngine.Create(log, options.Demo), log, store, options.Demo);
        ApplyTheme(options.Theme ?? ToVariant(vm.Theme));
        vm.ThemeChanged += t => ApplyTheme(ToVariant(t));

        var window = new MainWindow(vm);
        desktop.MainWindow = window;
        if (!options.Demo)
        {
            // Rows draw icons at 32 px, so ask for exactly that many pixels on this screen.
            var icons = new ProgramIcons(log, () => (int)Math.Ceiling(32 * window.RenderScaling));
            vm.LoadIcon = icons.LoadAsync;
            vm.RefreshIcons = icons.Refresh;
        }

        window.Opened += async (_, _) =>
        {
            if (options.IsScreenshot)
            {
                await ScreenshotRunner.RunAsync(window, vm, options, desktop);
                return;
            }

            // Reads only. It fills in the update count and marks what is installed in the catalog.
            await vm.ScanAsync();
        };

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyTheme(ThemeVariant variant) => RequestedThemeVariant = variant;

    private static ThemeVariant ToVariant(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => ThemeVariant.Light,
        ThemePreference.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };
}
