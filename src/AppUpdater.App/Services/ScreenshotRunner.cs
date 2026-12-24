using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AppUpdater.App.ViewModels;

namespace AppUpdater.App.Services;

/// <summary>
/// Drives the window into a state, renders it to a PNG and exits (--screenshot). Exit code 0 on
/// success, 2 if the watchdog fires, 3 if rendering fails.
/// </summary>
internal static class ScreenshotRunner
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(90);

    public static async Task RunAsync(Window window, MainViewModel vm, AppOptions options, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var watchdog = new DispatcherTimer(Watchdog, DispatcherPriority.Normal, (_, _) => desktop.Shutdown(2));
        watchdog.Start();
        try
        {
            await Task.Delay(400);
            if (options.ScreenshotState == ScreenshotState.Tour)
            {
                watchdog.Stop();
                await RecordTourAsync(window, vm, options.ScreenshotPath!);
                desktop.Shutdown(0);
                return;
            }

            if (vm.Phase != AppPhase.Unavailable)
            {
                await DriveAsync(vm, options.ScreenshotState);
            }

            // Let layout settle and any 160 ms reveal finish.
            await Task.Delay(600);
            Capture(window, options.ScreenshotPath!);
            desktop.Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Screenshot failed: {ex}");
            desktop.Shutdown(3);
        }
        finally
        {
            watchdog.Stop();
        }
    }

    private static async Task DriveAsync(MainViewModel vm, ScreenshotState state)
    {
        if (state == ScreenshotState.Empty)
        {
            return;
        }

        if (state == ScreenshotState.Scanning)
        {
            _ = vm.ScanAsync();
            await Task.Delay(1300);
            return;
        }

        await vm.ScanAsync();
        switch (state)
        {
            case ScreenshotState.Settings:
                vm.IsSettingsOpen = true;
                break;
            case ScreenshotState.Expanded:
                foreach (var row in vm.Items.OfType<AppRowViewModel>().Take(2))
                {
                    await row.ToggleExpandCommand.ExecuteAsync(null);
                }

                break;
            case ScreenshotState.Updating:
                var reached = new TaskCompletionSource();
                vm.Progressed += () =>
                {
                    if (vm.FinishedCount >= 2)
                    {
                        reached.TrySetResult();
                    }
                };
                _ = vm.UpdateAsync();
                await reached.Task;
                break;
            case ScreenshotState.Done:
                await vm.UpdateAsync();
                break;
            case ScreenshotState.UpToDate:
                foreach (var row in vm.Items.OfType<AppRowViewModel>().Where(r => r.HasUpdate && !r.IsSelected || r.Item.Id.StartsWith("OBS", StringComparison.Ordinal)).ToList())
                {
                    vm.SetSkipped(row.Item, true);
                }

                await vm.UpdateAsync();
                await vm.ScanAsync();
                break;
        }
    }

    /// <summary>
    /// Plays the whole flow at real speed and saves a frame every 50 ms, plus frames.txt for
    /// FFmpeg's concat demuxer with each frame's real duration (rendering can lag the timer).
    /// Used to make the README animation from the app itself, so it always matches the real UI.
    /// </summary>
    private static async Task RecordTourAsync(Window window, MainViewModel vm, string directory)
    {
        var dir = Path.GetFullPath(directory);
        Directory.CreateDirectory(dir);
        vm.ReduceMotion = false;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var frames = new List<(string Name, double At)>();
        var saves = new List<Task>();
        var recorder = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (_, _) =>
        {
            // Render on the UI thread, encode the PNG elsewhere so the animations keep their pace.
            var name = $"f{frames.Count:D5}.png";
            frames.Add((name, clock.Elapsed.TotalSeconds));
            var bitmap = Render(window);
            var path = Path.Combine(dir, name);
            saves.Add(Task.Run(() =>
            {
                using (bitmap)
                {
                    bitmap.Save(path, PngBitmapEncoderOptions.Default);
                }
            }));
        });
        recorder.Start();

        await Task.Delay(1200);
        await vm.ScanAsync();
        await Task.Delay(2400);
        await vm.UpdateAsync();
        await Task.Delay(3000);
        recorder.Stop();
        await Task.WhenAll(saves);

        var lines = new List<string>();
        for (var i = 0; i < frames.Count; i++)
        {
            var duration = i + 1 < frames.Count ? frames[i + 1].At - frames[i].At : 0.05;
            lines.Add($"file '{frames[i].Name}'");
            lines.Add(FormattableString.Invariant($"duration {duration:0.000}"));
        }

        // The concat demuxer ignores the last duration unless the last file is listed again.
        lines.Add($"file '{frames[^1].Name}'");
        await File.WriteAllLinesAsync(Path.Combine(dir, "frames.txt"), lines);
    }

    private static RenderTargetBitmap Render(Window window)
    {
        var size = new PixelSize((int)Math.Round(window.Bounds.Width), (int)Math.Round(window.Bounds.Height));
        var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        bitmap.Render(window);
        return bitmap;
    }

    private static void Capture(Window window, string path)
    {
        using var bitmap = Render(window);
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        bitmap.Save(full, PngBitmapEncoderOptions.Default);
    }
}
