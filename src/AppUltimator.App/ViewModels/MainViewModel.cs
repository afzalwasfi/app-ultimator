using System.Collections.ObjectModel;
using System.Globalization;
using AppUltimator.App.Cli;
using AppUltimator.App.Controls;
using AppUltimator.App.Services;
using AppUltimator.App.Settings;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppUltimator.App.ViewModels;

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
    private Section _section;

    public MainViewModel(UpdateEngine engine, IAppLog log, SettingsStore store, bool isDemo)
    {
        _engine = engine;
        _log = log;
        _store = store;
        _isDemo = isDemo;
        _settings = store.Load();
        ReduceMotion = _settings.ReduceMotion ?? SystemActions.OsPrefersReducedMotion();
        Sections =
        [
            new NavItemViewModel(Section.Updates, "Updates", StatusTone.Update, ShowSection) { IsSelected = true },
            new NavItemViewModel(Section.UpToDate, "Up to date", StatusTone.UpToDate, ShowSection),
            new NavItemViewModel(Section.NotCovered, "Not covered", StatusTone.NotChecked, ShowSection),
            new NavItemViewModel(Section.Skipped, "Skipped", StatusTone.Skipped, ShowSection),
        ];
        InstallNav = new NavItemViewModel(Section.Install, "Install apps", StatusTone.Install, _ => ShowInstallPage()) { IsEnabled = true };
        Install = new InstallViewModel(engine, this, log, () => Phase == AppPhase.Updating || Uninstall?.IsWorking == true);
        UninstallNav = new NavItemViewModel(Section.Uninstall, "Uninstall apps", StatusTone.Uninstall, _ => ShowUninstallPage()) { IsEnabled = true };
        Uninstall = new UninstallViewModel(engine, this, () => Phase == AppPhase.Updating || Install.IsInstalling);
        Install.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstallViewModel.Phase))
            {
                OtherWorkChanged();
            }
        };
        Uninstall.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UninstallViewModel.Phase))
            {
                OtherWorkChanged();
            }
        };
        Uninstall.Finished += async () =>
        {
            RefreshIcons?.Invoke();
            await ScanAsync();
            Uninstall.ScanEnded();
        };
        Install.Finished += () =>
        {
            RefreshIcons?.Invoke();
            _ = ScanAsync();
        };
        ShowReady();
        if (engine.CanInstall)
        {
            InstallNav.IsSelected = true;
        }
    }

    public InstallViewModel Install { get; }

    public NavItemViewModel InstallNav { get; }

    public UninstallViewModel Uninstall { get; }

    public NavItemViewModel UninstallNav { get; }

    public bool CanUninstall => _engine.CanUninstall;

    /// <summary>Only one of installing, uninstalling and updating runs at a time.</summary>
    private void OtherWorkChanged()
    {
        Install.ShowSelected();
        Uninstall.ShowSelected();
        if (Phase == AppPhase.Results)
        {
            ShowResultsButton();
        }
    }

    public bool CanInstall => _engine.CanInstall;

    /// <summary>Forgets icon locations after programs were installed; set by the app.</summary>
    public Action? RefreshIcons { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdatePage))]
    public partial bool IsInstallPage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUpdatePage))]
    public partial bool IsUninstallPage { get; private set; }

    public bool IsUpdatePage => !IsInstallPage && !IsUninstallPage;

    private void ShowUninstallPage()
    {
        IsUninstallPage = true;
        IsInstallPage = false;
        InstallNav.IsSelected = false;
        foreach (var item in Sections)
        {
            item.IsSelected = false;
        }
    }

    private void ShowInstallPage()
    {
        IsInstallPage = true;
        IsUninstallPage = false;
        UninstallNav.IsSelected = false;
        foreach (var item in Sections)
        {
            item.IsSelected = false;
        }
    }

    partial void OnPhaseChanged(AppPhase value)
    {
        Install?.ShowSelected();
        Uninstall?.ShowSelected();
    }

    public event Action<ThemePreference>? ThemeChanged;

    /// <summary>Raised after each update report; the screenshot mode waits on it.</summary>
    public event Action? Progressed;

    /// <summary>Opens a web address; set by the window.</summary>
    public Func<Uri, Task>? OpenUrl { get; set; }

    /// <summary>Finds a program's own icon; set by the app. Without it rows show letter tiles.</summary>
    public Func<AppItem, Task<ProgramIcon?>>? LoadIcon { get; set; }

    public ObservableCollection<object> Items { get; } = [];

    public IReadOnlyList<NavItemViewModel> Sections { get; }

    public ObservableCollection<LegendItem> Legend { get; } = [];

    public string VersionText => $"Version {CliApp.Version}";

    public bool IsDemo => _isDemo;

    public string? DemoText => _isDemo ? "Demo mode, sample programs" : null;

    /// <summary>What a scan asks on this computer, for the first-run text.</summary>
    public string SourcesText => OperatingSystem.IsWindows()
        ? "App Ultimator lists your programs and compares them with the Windows Package Manager catalog, which points to each publisher's own installer."
        : "App Ultimator lists your programs and asks your distribution's repositories, plus Flatpak remotes and the Snap Store if you use them.";

    public string SafetyText => OperatingSystem.IsWindows()
        ? "winget checks each download's SHA-256 checksum before running it. Windows asks you before an installer changes system files."
        : "Your package manager checks every signature. You are asked for your password once per package manager.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSweeping), nameof(ShowList), nameof(ShowIntro), nameof(ShowFilter), nameof(ShowSelectAll), nameof(ShowSectionTitle), nameof(SectionTitle), nameof(IsBusy))]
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
    [NotifyPropertyChangedFor(nameof(ShowSelectAll), nameof(ShowSectionTitle), nameof(SectionTitle))]
    public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ReduceMotion { get; set; }

    public bool IsSweeping => Phase == AppPhase.Scanning;

    public bool IsBusy => Phase is AppPhase.Scanning or AppPhase.Updating;

    public bool ShowList => Phase is AppPhase.Results or AppPhase.Updating or AppPhase.Done;

    public bool ShowIntro => Phase == AppPhase.Ready;

    public bool ShowFilter => Phase == AppPhase.Results;

    private bool IsFiltering => Filter.Trim().Length > 0;

    public bool ShowSelectAll => ShowFilter && !IsFiltering && _section == Section.Updates && Offered().Any();

    public bool ShowSectionTitle => ShowFilter && !ShowSelectAll;

    public string SectionTitle => IsFiltering ? "Matches in all sections" : Sections[(int)_section].Title;

    /// <summary>True, false, or null for some. Setting it ticks or clears every update.</summary>
    public bool? AllSelected
    {
        get
        {
            var count = Selected().Count();
            return count == 0 ? false : count == Offered().Count() ? true : null;
        }
        set
        {
            foreach (var row in Offered().ToList())
            {
                row.IsSelected = value == true;
            }

            OnPropertyChanged();
        }
    }

    public string SelectionText => $"{Selected().Count()} of {Offered().Count()} selected";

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
        if (Phase == AppPhase.Results && IsUpdatePage && Selected().Any())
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
        else if (IsInstallPage)
        {
            Install.Query = string.Empty;
        }
        else if (IsUninstallPage)
        {
            if (Uninstall.IsConfirming)
            {
                Uninstall.Cancel();
            }
            else
            {
                Uninstall.Query = string.Empty;
            }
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
    private Task OpenProjectPageAsync() => OpenAsync(new Uri("https://github.com/afzalwasfi/app-ultimator"));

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

    public Task<ProgramIcon?> GetIconAsync(AppItem item) => LoadIcon?.Invoke(item) ?? Task.FromResult<ProgramIcon?>(null);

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

    private void ShowSection(Section section)
    {
        if (IsInstallPage)
        {
            IsInstallPage = false;
            InstallNav.IsSelected = false;
        }

        if (IsUninstallPage)
        {
            IsUninstallPage = false;
            UninstallNav.IsSelected = false;
        }

        if (_section == section && !IsFiltering)
        {
            return;
        }

        _section = section;
        foreach (var other in Sections.Where(s => s.Section != section))
        {
            other.IsSelected = false;
        }

        if (IsFiltering)
        {
            // Choosing a section ends a search. This refills the list too.
            Filter = string.Empty;
        }
        else if (Phase == AppPhase.Results)
        {
            FillResults();
        }

        SectionChanged();
    }

    private void SectionChanged()
    {
        OnPropertyChanged(nameof(ShowSelectAll));
        OnPropertyChanged(nameof(ShowSectionTitle));
        OnPropertyChanged(nameof(SectionTitle));
    }

    /// <summary>Marks the section in the sidebar and makes it the one shown.</summary>
    private void Select(Section section)
    {
        _section = section;
        foreach (var item in Sections)
        {
            item.IsSelected = IsUpdatePage && item.Section == section;
        }

        SectionChanged();
    }

    /// <summary>The other sections only lead somewhere while there are results to look at.</summary>
    private void DisableSections()
    {
        Select(Section.Updates);
        foreach (var item in Sections)
        {
            item.Count = null;
            item.IsEnabled = item.Section == Section.Updates;
        }
    }

    // ----- States -----
    private void ShowReady()
    {
        StepText = null;
        ShelfTiles = null;
        Legend.Clear();
        Items.Clear();
        DisableSections();
        SecondaryText = null;
        if (_engine.Sources.Count == 0)
        {
            Phase = AppPhase.Unavailable;
            Headline = "No package manager found";
            Support = "App Ultimator works with apt, dnf, zypper, pacman, Flatpak and Snap. None of them was found on this computer.";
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
        Support = "Comparing installed versions with the newest official ones. You can keep working.";
        PrimaryText = "Cancel";
        PrimaryIsAccent = false;
        IsPrimaryEnabled = true;
        SecondaryText = null;
        ShelfTiles = null;
        ShelfSummary = "Checking programs";
        Legend.Clear();
        Items.Clear();
        DisableSections();

        var waiting = _engine.ScanSources.Select(s => s.Name).ToList();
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
            Install.SetInstalled(scan);
            Uninstall.SetInstalled(scan);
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
        var notCovered = _rows.Count(r => r.Item.Status == AppStatus.NotChecked);

        // The sidebar shows these counts, so there is no legend here.
        Legend.Clear();
        ShelfSummary = $"{offered.Count} with updates, {current} up to date";
        foreach (var item in Sections)
        {
            item.IsEnabled = true;
            item.Count = item.Section switch
            {
                Section.Updates => offered.Count,
                Section.UpToDate => current,
                Section.NotCovered => notCovered,
                _ => skipped,
            };
        }

        // Never land on an empty list when there is something to see.
        if (Sections[(int)_section].Count == 0)
        {
            Select(offered.Count > 0 || current == 0 ? Section.Updates : Section.UpToDate);
        }

        SectionChanged();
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
        // Installing and updating never run together.
        IsPrimaryEnabled = count == 0 || !(Install.IsInstalling || Uninstall.IsWorking);
        OnPropertyChanged(nameof(AllSelected));
        OnPropertyChanged(nameof(SelectionText));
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

    private static Section SectionOf(AppRowViewModel row) => row.Item.Status switch
    {
        AppStatus.UpdateAvailable => row.IsSkipped ? Section.Skipped : Section.Updates,
        AppStatus.UpToDate => Section.UpToDate,
        _ => Section.NotCovered,
    };

    private void FillResults()
    {
        Items.Clear();
        if (IsFiltering)
        {
            FillMatches(Filter.Trim());
            return;
        }

        var rows = _rows.Where(r => SectionOf(r) == _section).ToList();
        var note = _section switch
        {
            Section.Updates when rows.Count == 0 => "No updates to install.",
            Section.NotCovered => "No official catalog on this computer lists these programs, so App Ultimator can't tell if they are outdated.",
            Section.Skipped => "You chose not to be offered these updates. Open one to change that.",
            _ => null,
        };
        if (note is not null)
        {
            Items.Add(new SectionNoteViewModel(note));
        }

        foreach (var row in rows)
        {
            Items.Add(row);
        }

        Items.Add(new SourcesFooterViewModel([.. _scan!.Sources.Select(s => new SourceLine(
            s.Error is not null ? $"{s.Name}: {s.Error}"
                : $"{s.Name}: {s.Installed} installed, {s.Updates} with updates.{(s.Message is null ? "" : $" {s.Message}")}",
            s.Error is not null || s.Message is not null))]));
    }

    /// <summary>A search looks in every section, so a program is found wherever it is.</summary>
    private void FillMatches(string filter)
    {
        var groups = _rows.Where(r => r.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || r.Item.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || r.Item.Packages.Any(p => p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(SectionOf).OrderBy(g => g.Key).ToList();
        foreach (var group in groups)
        {
            Items.Add(new GroupHeaderViewModel(Sections[(int)group.Key].Title, group.Count()));
            foreach (var row in group)
            {
                Items.Add(row);
            }
        }

        if (groups.Count == 0)
        {
            Items.Add(new EmptyFilterViewModel($"No installed program matches \"{filter}\"."));
        }
    }

    // ----- Update -----
    public async Task UpdateAsync()
    {
        if (Phase != AppPhase.Results || Install.IsInstalling || Uninstall.IsWorking)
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
        DisableSections();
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
