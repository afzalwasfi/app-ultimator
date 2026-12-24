using System.Text;
using AppUltimator.App.Cli;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Infrastructure;
using Avalonia;
using Avalonia.Media;

namespace AppUltimator.App;

internal static class Program
{
    public static AppOptions Options { get; private set; } = new();

    // Don't touch Avalonia or anything that needs a SynchronizationContext before the app starts.
    [STAThread]
    public static int Main(string[] args)
    {
        if (CliApp.IsCommand(args))
        {
            return RunCommand(args);
        }

        Options = AppOptions.Parse(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static int RunCommand(string[] args)
    {
        CliApp.AttachConsole();
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        using var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // The first Ctrl+C lets the running installer finish; a second one ends the process.
            if (!stop.IsCancellationRequested)
            {
                e.Cancel = true;
                stop.Cancel();
            }
        };
        try
        {
            return CliApp.RunAsync(args, demo => UpdateEngine.Create(new FileAppLog(), demo), output, error, stop.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
    }

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .With(new FontManagerOptions { DefaultFamilyName = "avares://AppUltimator/Assets/Fonts#IBM Plex Sans" })
            .LogToTrace();
}
