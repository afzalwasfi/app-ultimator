using Avalonia.Styling;

namespace AppUpdater.App;

/// <summary>What the screenshot mode captures.</summary>
public enum ScreenshotState
{
    Results,
    Empty,
    Scanning,
    Updating,
    Done,
    UpToDate,
    Settings,
    Expanded,

    /// <summary>Records the whole flow as timed frames into the --screenshot folder.</summary>
    Tour,
}

/// <summary>Command-line flags. Unknown arguments are ignored.</summary>
public sealed record AppOptions
{
    public bool Demo { get; init; }

    /// <summary>Theme forced from the command line. Not saved to settings.</summary>
    public ThemeVariant? Theme { get; init; }

    public bool AutoScan { get; init; }

    public string? ScreenshotPath { get; init; }

    public ScreenshotState ScreenshotState { get; init; } = ScreenshotState.Results;

    public string? RenderIconDirectory { get; init; }

    /// <summary>Hidden: with --render-icon, also write a contact sheet of every size here.</summary>
    public string? IconSheetPath { get; init; }

    public bool IsScreenshot => ScreenshotPath is not null;

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        var options = new AppOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string? Next() => i + 1 < args.Count ? args[++i] : null;

            switch (arg.ToLowerInvariant())
            {
                case "--demo":
                    options = options with { Demo = true };
                    break;
                case "--autoscan":
                    options = options with { AutoScan = true };
                    break;
                case "--theme":
                    options = options with
                    {
                        Theme = Next()?.ToLowerInvariant() switch
                        {
                            "light" => ThemeVariant.Light,
                            "dark" => ThemeVariant.Dark,
                            _ => null,
                        },
                    };
                    break;
                case "--screenshot":
                    options = options with { ScreenshotPath = Next() };
                    break;
                case "--screenshot-state":
                    options = options with
                    {
                        ScreenshotState = Enum.TryParse<ScreenshotState>(Next()?.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var state) ? state : ScreenshotState.Results,
                    };
                    break;
                case "--render-icon":
                    options = options with { RenderIconDirectory = Next() };
                    break;
                case "--icon-sheet":
                    options = options with { IconSheetPath = Next() };
                    break;
                default:
                    break;
            }
        }

        return options;
    }
}
