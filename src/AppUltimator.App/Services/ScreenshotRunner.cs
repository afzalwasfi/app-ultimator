using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AppUltimator.App.ViewModels;

namespace AppUltimator.App.Services;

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
            await Task.Delay(vm.LoadIcon is null ? 600 : 2500);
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
        if (state is ScreenshotState.Install or ScreenshotState.InstallSearch or ScreenshotState.Installing or ScreenshotState.Installed)
        {
            await DriveInstallAsync(vm, state);
            return;
        }

        if (state is ScreenshotState.Uninstall or ScreenshotState.UninstallConfirm or ScreenshotState.Uninstalled)
        {
            vm.UninstallNav.IsSelected = true;
            await vm.ScanAsync();
            if (!vm.IsDemo)
            {
                return;
            }

            foreach (var app in vm.Uninstall.Groups.SelectMany(g => g.Apps).Where(a => a.Name is "Audacity" or "Inkscape" or "Label Maker").ToList())
            {
                app.IsSelected = true;
            }

            if (state != ScreenshotState.Uninstall)
            {
                vm.Uninstall.AskFirst();
            }

            if (state == ScreenshotState.Uninstalled)
            {
                await vm.Uninstall.UninstallAsync();
                await Task.Delay(3000);
            }

            return;
        }

        vm.Sections[(int)Section.Updates].IsSelected = true;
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
            case ScreenshotState.Current:
                vm.Sections[(int)Section.UpToDate].IsSelected = true;
                break;
            case ScreenshotState.NotCovered:
                vm.Sections[(int)Section.NotCovered].IsSelected = true;
                break;
            case ScreenshotState.Search:
                vm.Filter = "o";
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

    private static async Task DriveInstallAsync(MainViewModel vm, ScreenshotState state)
    {
        await vm.ScanAsync();
        await vm.Install.Loaded;
        if (state == ScreenshotState.InstallSearch)
        {
            vm.Install.Query = "video";
            await Task.Delay(1500);
            for (var i = 0; i < 300 && vm.Install.IsSearching; i++)
            {
                await Task.Delay(100);
            }

            return;
        }

        Pick(vm);
        if ((state is ScreenshotState.Installing or ScreenshotState.Installed) && !vm.IsDemo)
        {
            throw new InvalidOperationException("Installing for a screenshot needs --demo.");
        }

        if (state == ScreenshotState.Installed)
        {
            await vm.Install.InstallAsync();
        }
        else if (state == ScreenshotState.Installing)
        {
            var reached = new TaskCompletionSource();
            vm.Install.Progressed += () =>
            {
                if (vm.Install.FinishedCount >= 2)
                {
                    reached.TrySetResult();
                }
            };
            _ = vm.Install.InstallAsync();
            await reached.Task;
        }
    }

    private static void Pick(MainViewModel vm)
    {
        foreach (var app in vm.Install.Groups.SelectMany(g => g.Apps).Where(a => a.CanSelect && (a.Name is "Google Chrome" or "Signal" or "Spotify" or "Steam")).ToList())
        {
            app.IsSelected = true;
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

        await vm.ScanAsync();
        await Task.Delay(600);
        foreach (var name in (string[])["Google Chrome", "Signal", "Brave"])
        {
            vm.Install.Groups.SelectMany(g => g.Apps).First(a => a.Name == name).IsSelected = true;
            await Task.Delay(500);
        }

        await vm.Install.InstallAsync();
        await Task.Delay(1800);
        vm.Sections[(int)Section.Updates].IsSelected = true;
        await vm.ScanAsync();
        await Task.Delay(1800);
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
