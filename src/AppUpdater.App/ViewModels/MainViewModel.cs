using System.Collections.ObjectModel;
using System.Globalization;
using AppUpdater.App.Cli;
using AppUpdater.App.Controls;
using AppUpdater.App.Services;
using AppUpdater.App.Settings;
using AppUpdater.Core.Engine;
using AppUpdater.Core.Infrastructure;
using AppUpdater.Core.Models;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppUpdater.App.ViewModels;

public enum AppPhase
{
    Ready,
    Scanning,
    Results,
    Updating,
    Done,

    /// <summary>No supported package manager on this computer.</summary>
    Unavailable,
}

/// <summary>The one window: scan, choose, update.</summary>
public sealed partial class MainViewModel : ObservableObject, IRowHost
{
    private readonly UpdateEngine _engine;
    private readonly IAppLog _log;
    private readonly SettingsStore _store;
    private readonly bool _isDemo;
    private AppSettings _settings;
    private ScanResult? _scan;
    private List<AppRowViewModel> _rows = [];
    private List<AppRowViewModel> _run = [];
    private CancellationTokenSource? _cts;
    private bool _currentExpanded;
    private bool _notCheckedExpanded;
    private bool _skippedExpanded;

    public MainViewModel(UpdateEngine engine, IAppLog log, SettingsStore store, bool isDemo)
    {
        _engine = engine;
        _log = log;
        _store = store;
        _isDemo = isDemo;
        _settings = store.Load();
        ReduceMotion = _settings.ReduceMotion ?? SystemActions.OsPrefersReducedMotion();
        ShowReady();
    }

    public event Action<ThemePreference>? ThemeChanged;

    /// <summary>Raised after each update report; the screenshot mode waits on it.</summary>
    public event Action? Progressed;

    /// <summary>Opens a web address; set by the window.</summary>
    public Func<Uri, Task>? OpenUrl { get; set; }

    public ObservableCollection<object> Items { get; } = [];

    public ObservableCollection<LegendItem> Legend { get; } = [];

    public string VersionText => $"Version {CliApp.Version}";

    public string? DemoText => _isDemo ? "Demo mode, sample programs" : null;

    /// <summary>What a scan asks on this computer, for the first-run text.</summary>
    public string SourcesText => OperatingSystem.IsWindows()
        ? "App Updater lists your programs and compares them with the Windows Package Manager catalog, which points to each publisher's own installer."
        : "App Updater lists your programs and asks your distribution's repositories, plus Flatpak remotes and the Snap Store if you use them.";

    public string SafetyText => OperatingSystem.IsWindows()
        ? "winget checks each download's SHA-256 checksum before running it. Windows asks you before an installer changes system files."
        : "Your package manager checks every signature. You are asked for your password once per package manager.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSweeping), nameof(ShowList), nameof(ShowIntro), nameof(ShowFilter), nameof(IsBusy))]
    public partial AppPhase Phase { get; private set; }

    [ObservableProperty]
    public partial string Headline { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Support { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string PrimaryText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool PrimaryIsAccent { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrimaryCommand))]
    public partial bool IsPrimaryEnabled { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecondary))]
    public partial string? SecondaryText { get; private set; }

    public bool HasSecondary => SecondaryText is not null;

    [ObservableProperty]
    public partial string? StepText { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<StatusTone>? ShelfTiles { get; private set; }

    [ObservableProperty]
    public partial string ShelfSummary { get; private set; } = "Not scanned yet";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorTitle { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public bool HasError => ErrorTitle is not null;

    [ObservableProperty]
    public partial bool IsSettingsOpen { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ReduceMotion { get; set; }

    public bool IsSweeping => Phase == AppPhase.Scanning;

    public bool IsBusy => Phase is AppPhase.Scanning or AppPhase.Updating;

    public bool ShowList => Phase is AppPhase.Results or AppPhase.Updating or AppPhase.Done;

    public bool ShowIntro => Phase is AppPhase.Ready or AppPhase.Scanning;

    public bool ShowFilter => Phase == AppPhase.Results;

    // ----- Settings -----
    public ThemePreference Theme
    {
        get => _settings.Theme;
        set
        {
            if (_settings.Theme != value)
            {
                Save(_settings with { Theme = value });
                OnPropertyChanged(nameof(ThemeIsSystem));
                OnPropertyChanged(nameof(ThemeIsLight));
                OnPropertyChanged(nameof(ThemeIsDark));
                ThemeChanged?.Invoke(value);
            }
        }
    }

    public bool ThemeIsSystem
    {
        get => Theme == ThemePreference.System;
        set => SetTheme(value, ThemePreference.System);
    }

    public bool ThemeIsLight
    {
        get => Theme == ThemePreference.Light;
        set => SetTheme(value, ThemePreference.Light);
    }

    public bool ThemeIsDark
    {
        get => Theme == ThemePreference.Dark;
        set => SetTheme(value, ThemePreference.Dark);
    }

    private void SetTheme(bool chosen, ThemePreference theme)
    {
        if (chosen)
        {
            Theme = theme;
        }
    }

    partial void OnReduceMotionChanged(bool value)
    {
        if (value != (_settings.ReduceMotion ?? SystemActions.OsPrefersReducedMotion()))
        {
            Save(_settings with { ReduceMotion = value });
        }
    }

    private void Save(AppSettings settings)
    {
        _settings = settings;
        _store.Save(settings);
    }

    // ----- Commands -----
    [RelayCommand(CanExecute = nameof(IsPrimaryEnabled))]
    private Task PrimaryAsync()
    {
        switch (Phase)
        {
            case AppPhase.Results when Selected().Any():
                _ = UpdateAsync();
                break;
            case AppPhase.Ready or AppPhase.Results or AppPhase.Done:
                _ = ScanAsync();
                break;
            case AppPhase.Scanning or AppPhase.Updating:
                RequestStop();
                break;
        }

        // Not awaited: the button stays enabled so it can stop the work it started.
        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task ScanAgain() => ScanAsync();

    [RelayCommand]
    private void UpdateShortcut()
    {
        if (Phase == AppPhase.Results && Selected().Any())
        {
            _ = UpdateAsync();
        }
    }

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    private void CloseOverlay()
    {
        if (IsSettingsOpen)
        {
            IsSettingsOpen = false;
        }
        else
        {
            Filter = string.Empty;
        }
    }

    [RelayCommand]
    private void DismissError()
    {
        ErrorTitle = null;
        ErrorMessage = null;
    }

    [RelayCommand]
    private void OpenLogFolder() => SystemActions.OpenFolder(AppPaths.LogDirectory, _log);

    [RelayCommand]
    private Task OpenProjectPageAsync() => OpenAsync(new Uri("https://github.com/afzalwasfi/app-updater"));

    /// <summary>Stops a scan at once, or an update run after the program being updated.</summary>
    public void RequestStop()
    {
        if (_cts is { IsCancellationRequested: false } cts)
        {
            if (Phase == AppPhase.Updating)
            {
                PrimaryText = "Stopping after this one";
                IsPrimaryEnabled = false;
            }

            cts.Cancel();
        }
    }

    // ----- Rows -----
    public Task<AppDetails?> GetDetailsAsync(AppItem item) => _engine.GetDetailsAsync(item, CancellationToken.None);

    public Task OpenAsync(Uri uri) => OpenUrl?.Invoke(uri) ?? Task.CompletedTask;

    public void SetSkipped(AppItem item, bool skipped)
    {
        if (_scan is null || Phase != AppPhase.Results)
        {
            return;
        }

        var keys = _settings.SkippedApps.Where(k => k != item.Key);
        Save(_settings with { SkippedApps = skipped ? [.. keys, item.Key] : [.. keys] });

        // Keep what the user has ticked so far.
        var selected = _rows.ToDictionary(r => r.Item, r => r.IsSelected);
        BuildRows(_scan);
        foreach (var row in _rows.Where(r => r.Item.Key != item.Key && r.CanSelect))
        {
            row.IsSelected = selected[row.Item];
        }

        ShowResults();
    }

    private void BuildRows(ScanResult scan)
    {
        var skipped = _settings.SkippedApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _rows = [.. scan.Items.Select(i => new AppRowViewModel(i, skipped.Contains(i.Key), this))];
        foreach (var row in _rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppRowViewModel.IsSelected) && Phase == AppPhase.Results)
                {
                    ShowResultsButton();
                }
            };
        }
    }

    private IEnumerable<AppRowViewModel> Offered() => _rows.Where(r => r.HasUpdate && !r.IsSkipped);

    private IEnumerable<AppRowViewModel> Selected() => Offered().Where(r => r.IsSelected);

    partial void OnFilterChanged(string value)
    {
        if (Phase == AppPhase.Results)
        {
            FillResults();
        }
    }

    // ----- States -----
    private void ShowReady()
    {
        StepText = null;
        ShelfTiles = null;
        Legend.Clear();
        Items.Clear();
        SecondaryText = null;
        if (_engine.Sources.Count == 0)
        {
            Phase = AppPhase.Unavailable;
            Headline = "No package manager found";
            Support = "App Updater works with apt, dnf, zypper, pacman, Flatpak and Snap. None of them was found on this computer.";
            PrimaryText = "Scan now";
            IsPrimaryEnabled = false;
            return;
        }

        Phase = AppPhase.Ready;
        Headline = "Check your programs for updates";
        Support = "A scan only looks. Nothing is changed until you choose what to update.";
        PrimaryText = "Scan now";
        PrimaryIsAccent = true;
        IsPrimaryEnabled = true;
    }

    public async Task ScanAsync()
    {
        if (IsBusy || Phase == AppPhase.Unavailable)
        {
            return;
        }

        DismissError();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        Phase = AppPhase.Scanning;
        Headline = "Checking your programs";
        Support = "Installed versions are compared with the newest official ones. You can keep working while this runs.";
        PrimaryText = "Cancel";
        PrimaryIsAccent = false;
        IsPrimaryEnabled = true;
        SecondaryText = null;
        ShelfTiles = null;
        ShelfSummary = "Checking programs";
        Legend.Clear();
        Items.Clear();

        var waiting = _engine.Sources.Select(s => s.Name).ToList();
        void ShowWaiting() => StepText = waiting.Count == 0 ? "Comparing versions" : $"Asking {string.Join(", ", waiting)}";
        ShowWaiting();
        try
        {
            var scan = await _engine.ScanAsync(
                name => Dispatcher.UIThread.Post(() =>
                {
                    waiting.Remove(name);
                    if (Phase == AppPhase.Scanning)
                    {
                        ShowWaiting();
                    }
                }), cts.Token);
            _scan = scan;
            Filter = string.Empty;
            BuildRows(scan);
            ShowResults();
        }
        catch (OperationCanceledException)
        {
            if (_scan is null)
            {
                ShowReady();
            }
            else
            {
                BuildRows(_scan);
                ShowResults();
            }

            Support = "Scan cancelled. Nothing was changed.";
        }
        catch (Exception ex)
        {
            _log.Error("Scan failed", ex);
            _scan = null;
            ShowReady();
            ShowError("The scan stopped before it finished", ex.Message);
        }
        finally
        {
            _cts = null;
        }
    }

    private void ShowError(string title, string message)
    {
        ErrorTitle = title;
        ErrorMessage = message;
    }

    private void ShowResults()
    {
        var scan = _scan!;
        Phase = AppPhase.Results;
        StepText = null;
        var offered = Offered().ToList();
        var current = _rows.Count(r => r.Item.Status == AppStatus.UpToDate);
        var skipped = _rows.Count(r => r.HasUpdate && r.IsSkipped);
        var failed = scan.Sources.Where(s => s.Error is not null).ToList();
        var at = scan.FinishedAt.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

        Headline = offered.Count switch
        {
            0 when failed.Count > 0 => "Some programs could not be checked",
            0 when current == 0 => "No programs could be checked",
            0 => "Your programs are up to date",
            1 when offered[0].Item.Kind == AppKind.System => "System packages have updates",
            1 => "1 program has an update",
            _ => $"{offered.Count} updates are available",
        };
        Support = offered.Count == 0
            ? skipped > 0 ? $"Checked at {at}. Not counting {skipped} you chose to skip." : $"Checked at {at}."
            : $"Checked at {at}. Choose what to update, and close those programs first.";

        if (failed.Count > 0)
        {
            ShowError(failed.Count == 1 ? $"{failed[0].Name} did not answer" : $"{failed.Count} sources did not answer", string.Join("\n", failed.Select(f => f.Error)));
        }

        ShelfTiles = [.. offered.Select(r => r.Tone), .. Enumerable.Repeat(StatusTone.UpToDate, current)];
        FillLegend(
            (StatusTone.Update, offered.Count, offered.Count == 1 ? "update" : "updates"),
            (StatusTone.UpToDate, current, "up to date"),
            (StatusTone.NotChecked, _rows.Count(r => r.Item.Status == AppStatus.NotChecked), "not covered"));
        ShowResultsButton();
        FillResults();
    }

    private void ShowResultsButton()
    {
        var count = Selected().Count();
        PrimaryText = count switch
        {
            0 => "Scan again",
            1 => "Update 1 program",
            _ => $"Update {count} programs",
        };
        PrimaryIsAccent = count > 0;
        SecondaryText = count > 0 ? "Scan again" : null;
        IsPrimaryEnabled = true;
    }

    private void FillLegend(params (StatusTone Tone, int Count, string Text)[] entries)
    {
        Legend.Clear();
        foreach (var (tone, count, text) in entries.Where(e => e.Count > 0))
        {
            Legend.Add(new LegendItem(tone, $"{count.ToString(CultureInfo.CurrentCulture)} {text}"));
        }

        ShelfSummary = string.Join(", ", Legend.Select(l => l.Text));
    }

    private void FillResults()
    {
        var filter = Filter.Trim();
        var filtering = filter.Length > 0;
        var shown = _rows.Where(r => !filtering
            || r.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Item.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || r.Item.Packages.Any(p => p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();

        Items.Clear();
        void Group(string title, IEnumerable<AppRowViewModel> rows, bool? expanded, Action<bool>? remember, string? hint = null)
        {
            var list = rows.ToList();
            if (list.Count == 0)
            {
                return;
            }

            // A filter opens every group, so a match is never hidden.
            var collapsible = expanded is not null && !filtering;
            var open = expanded is not false || filtering;
            Items.Add(new GroupHeaderViewModel(title, list.Count, collapsible, open, hint, value =>
            {
                remember?.Invoke(value);
                FillResults();
            }));
            if (open)
            {
                foreach (var row in list)
                {
                    Items.Add(row);
                }
            }
        }

        Group("Updates available", shown.Where(r => r.HasUpdate && !r.IsSkipped), null, null);
        Group("Skipped", shown.Where(r => r.HasUpdate && r.IsSkipped), _skippedExpanded, v => _skippedExpanded = v);
        Group("Up to date", shown.Where(r => r.Item.Status == AppStatus.UpToDate), _currentExpanded, v => _currentExpanded = v);
        Group("Not covered", shown.Where(r => r.Item.Status == AppStatus.NotChecked), _notCheckedExpanded, v => _notCheckedExpanded = v,
            "These are installed, but no official catalog on this computer lists them, so App Updater can't tell if they are outdated.");

        if (filtering && shown.Count == 0)
        {
            Items.Add(new EmptyFilterViewModel($"No installed program matches \"{filter}\"."));
        }

        if (!filtering)
        {
            Items.Add(new SourcesFooterViewModel([.. _scan!.Sources.Select(s => new SourceLine(
                s.Error is not null ? $"{s.Name}: {s.Error}"
                    : $"{s.Name}: {s.Installed} installed, {s.Updates} with updates.{(s.Message is null ? "" : $" {s.Message}")}",
                s.Error is not null || s.Message is not null))]));
        }
    }

    // ----- Update -----
    public async Task UpdateAsync()
    {
        if (Phase != AppPhase.Results)
        {
            return;
        }

        _run = [.. Selected()];
        if (_run.Count == 0)
        {
            return;
        }

        DismissError();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        Phase = AppPhase.Updating;
        SecondaryText = null;
        PrimaryText = "Stop after this one";
        PrimaryIsAccent = false;
        IsPrimaryEnabled = true;
        Support = OperatingSystem.IsWindows()
            ? "Windows may ask you to allow an installer. Keep this window open."
            : "You may be asked for your password. Keep this window open.";
        Legend.Clear();
        Items.Clear();
        foreach (var row in _run)
        {
            row.IsExpanded = false;
            row.Report = new UpdateReport(row.Item, UpdateStage.Waiting);
            Items.Add(row);
        }

        ShowProgress();
        await _engine.UpdateAsync([.. _run.Select(r => r.Item)], report => Dispatcher.UIThread.Post(() => Apply(report)), cts.Token);

        // The last reports are posted ahead of this, so let them land first.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        _cts = null;
        ShowDone();
    }

    private void Apply(UpdateReport report)
    {
        if (_run.FirstOrDefault(r => ReferenceEquals(r.Item, report.Item)) is { } row)
        {
            row.Report = report;
            ShowProgress();
            Progressed?.Invoke();
        }
    }

    internal int FinishedCount => _run.Count(IsFinished);

    private static bool IsFinished(AppRowViewModel r) => r.Report?.Stage is not (null or UpdateStage.Waiting or UpdateStage.Running);

    private void ShowProgress()
    {
        var running = _run.Where(r => r.IsWorking).ToList();
        Headline = $"Updating {Math.Min(FinishedCount + 1, _run.Count)} of {_run.Count}";
        StepText = running.Count switch
        {
            0 => null,
            1 => running[0].Name,
            _ => $"{running.Count} programs together",
        };
        ShelfTiles = [.. _run.Select(r => r.Tone)];
        ShelfSummary = $"{FinishedCount} of {_run.Count} finished";
    }

    private void ShowDone()
    {
        Phase = AppPhase.Done;
        StepText = null;
        ShelfTiles = [.. _run.Select(r => r.Tone)];
        var updated = _run.Count(r => r.Report?.Stage is UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart);
        var failed = _run.Count(r => r.Report?.Stage == UpdateStage.Failed);
        var skipped = _run.Count(r => r.Report?.Stage == UpdateStage.Skipped);
        var restart = _run.Any(r => r.Report?.Stage == UpdateStage.SucceededNeedsRestart);

        Headline = updated switch
        {
            0 => "Nothing was updated",
            1 => "1 program updated",
            _ => $"{updated} programs updated",
        };
        Support = restart ? "Restart your computer to finish. Save your work first."
            : failed > 0 ? "The reason is shown under each program that wasn't updated. Scan again to retry."
            : skipped > 0 ? "The rest were left as they were."
            : "Scan again to check the result.";
        FillLegend((StatusTone.Updated, updated, "updated"), (StatusTone.Failed, failed, "not updated"), (StatusTone.Skipped, skipped, "not started"));
        PrimaryText = "Scan again";
        PrimaryIsAccent = true;
        IsPrimaryEnabled = true;
        SecondaryText = null;
    }
}
