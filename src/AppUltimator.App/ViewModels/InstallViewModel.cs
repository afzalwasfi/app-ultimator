using System.Collections.ObjectModel;
using AppUltimator.App.Controls;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Models;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppUltimator.App.ViewModels;

public enum InstallPhase
{
    Browsing,
    Installing,
    Done,
}

/// <summary>An app that can be ticked for installing.</summary>
public sealed partial class CatalogAppViewModel(AppItem item, AppItem? installed, bool isSelected, IRowHost host, Action<CatalogAppViewModel> toggled) : ObservableObject
{
    private bool _iconAsked;

    public AppItem Item { get; } = item;

    public string Name => Item.Name;

    public bool IsInstalled { get; } = installed is not null;

    public bool CanSelect => !IsInstalled;

    public string Caption => IsInstalled ? "Installed"
        : Item.Description is { Length: > 0 } text ? text
        : Item.SourceName == "winget" ? Item.Id
        : Item.SourceName;

    public string Tip => $"{Item.Name}\nPackage: {Item.Id}\nSource: {Item.SourceName}{(Item.AvailableVersion is null ? "" : $"\nVersion: {Item.AvailableVersion}")}";

    public string AccessibleName => $"{Name}, {Caption}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;

    partial void OnIsSelectedChanged(bool value) => toggled(this);

    /// <summary>Only an installed app has an icon on this computer.</summary>
    public ProgramIcon? Icon
    {
        get
        {
            if (!_iconAsked && installed is not null)
            {
                _iconAsked = true;
                _ = LoadIconAsync(installed);
            }

            return field;
        }
        private set => SetProperty(ref field, value);
    }

    private async Task LoadIconAsync(AppItem from) => Icon = await host.GetIconAsync(from);
}

/// <param name="Hint">What to know about a source before installing from it.</param>
public sealed record CatalogGroup(string Title, string? Hint, IReadOnlyList<CatalogAppViewModel> Apps);

/// <summary>The Install apps page: tick any number of apps, then install them in one go.</summary>
public sealed partial class InstallViewModel : ObservableObject
{
    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(400);

    private const int FewResults = 5;

    private readonly UpdateEngine _engine;
    private readonly IRowHost _host;
    private readonly IAppLog _log;
    private readonly Func<bool> _updating;
    private readonly List<AppItem> _chosen = [];
    private Dictionary<string, AppItem> _installed = [];
    private IReadOnlyList<AppItem> _popular = [];
    private IReadOnlyList<AppItem> _shown = [];
    private CancellationTokenSource? _search;
    private CancellationTokenSource? _stop;

    public InstallViewModel(UpdateEngine engine, IRowHost host, IAppLog log, Func<bool> updating)
    {
        _engine = engine;
        _host = host;
        _log = log;
        _updating = updating;
        ShowBrowsing();
        Loaded = engine.CanInstall ? LoadPopularAsync() : Task.CompletedTask;
    }

    /// <summary>Completes when the starting page is filled.</summary>
    public Task Loaded { get; }

    /// <summary>Raised when an installation run has ended.</summary>
    public event Action? Finished;

    /// <summary>Raised after each report; the screenshot mode waits on it.</summary>
    public event Action? Progressed;

    public ObservableCollection<CatalogGroup> Groups { get; } = [];

    public ObservableCollection<AppRowViewModel> Run { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowsing), nameof(IsRunVisible), nameof(IsInstalling), nameof(ShowSelection))]
    public partial InstallPhase Phase { get; private set; }

    public bool IsBrowsing => Phase == InstallPhase.Browsing;

    public bool IsInstalling => Phase == InstallPhase.Installing;

    public bool IsRunVisible => !IsBrowsing;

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
    public partial bool IsPrimaryEnabled { get; private set; }

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsSearching { get; private set; }

    /// <summary>What to say when there is nothing to show, or a source did not answer.</summary>
    [ObservableProperty]
    public partial string? Note { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<StatusTone>? ShelfTiles { get; private set; }

    /// <summary>The ticked apps by name, because a search can hide them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSelection))]
    public partial string? SelectionText { get; private set; }

    public bool ShowSelection => IsBrowsing && SelectionText is not null;

    internal int FinishedCount => Run.Count(r => r.Report?.Stage is not (null or UpdateStage.Waiting or UpdateStage.Running));

    // ----- Catalog -----
    private async Task LoadPopularAsync()
    {
        try
        {
            _popular = await _engine.PopularAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _log.Error("Popular apps", ex);
        }

        if (Query.Trim().Length < 2)
        {
            ShowPopular();
        }
    }

    private void ShowPopular()
    {
        IsSearching = false;
        Note = _popular.Count == 0 ? "Search for an app above to install it." : null;
        Show(_popular);
    }

    /// <summary>Marks what a scan found on this computer.</summary>
    public void SetInstalled(ScanResult scan)
    {
        _installed = scan.Items.DistinctBy(InstallKey).ToDictionary(InstallKey);
        _chosen.RemoveAll(c => _installed.ContainsKey(InstallKey(c)));
        Show(_shown);
        ShowSelected();
    }

    /// <summary>The same Flatpak app counts as installed whether it is there for the user or for everyone.</summary>
    private static string InstallKey(AppItem item) => $"{item.SourceId}:{item.Id[(item.Id.LastIndexOf('/') + 1)..]}".ToUpperInvariant();

    private void Show(IReadOnlyList<AppItem> items)
    {
        _shown = items;
        Groups.Clear();
        // Popular apps go under their category, search results under the source they come from.
        foreach (var group in items.GroupBy(i => i.Category ?? i.SourceName).OrderBy(g => g.First().Category is null ? SourceOrder(g.First()) : 0))
        {
            Groups.Add(new CatalogGroup(group.Key, group.First().Category is null ? HintFor(group.First()) : null, [.. group.Select(i => new CatalogAppViewModel(
                i, _installed.GetValueOrDefault(InstallKey(i)), _chosen.Any(c => c.Key == i.Key), _host, Toggle))]));
        }
    }

    private int SourceOrder(AppItem item)
    {
        var index = _engine.Sources.Select(s => s.Id).ToList().IndexOf(item.SourceId);
        return (index * 2) + (item.SourceName == "Microsoft Store" ? 1 : 0);
    }

    private static string? HintFor(AppItem item) => item.SourceId switch
    {
        "chocolatey" => "Packages made by the community and checked by Chocolatey's moderators. Windows asks for administrator permission.",
        "github" => "Published by each project itself and not reviewed by anyone. Install only from an owner you trust. You may have to click through the installer.",
        _ => null,
    };

    /// <summary>Set while something is searched for: the last resort for an app no catalog has.</summary>
    [ObservableProperty]
    public partial string? WebSearchText { get; private set; }

    /// <summary>GitHub is asked by itself when the other catalogs find little; otherwise there is a button for it.</summary>
    [ObservableProperty]
    public partial bool CanSearchGitHub { get; private set; }

    [RelayCommand]
    private async Task SearchGitHubAsync()
    {
        using var cts = new CancellationTokenSource();
        _search?.Cancel();
        _search = cts;
        try
        {
            await SearchMoreAsync(Query.Trim(), _shown, [], automatic: false, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Something newer was typed.
        }
        finally
        {
            if (_search == cts)
            {
                _search = null;
            }
        }
    }

    private async Task SearchMoreAsync(string text, IReadOnlyList<AppItem> found, IReadOnlyList<string> earlier, bool automatic, CancellationToken ct)
    {
        CanSearchGitHub = false;
        IsSearching = true;
        var (items, errors) = await _engine.SearchMoreAsync(text, found, ct);
        ct.ThrowIfCancellationRequested();
        // The button comes back when GitHub didn't answer. Its limit is only worth a message when nothing else was found or it was asked for.
        CanSearchGitHub = errors.Count > 0;
        ShowFound(text, items, automatic && items.Count > 0 ? earlier : [.. earlier, .. errors]);
    }

    private void ShowFound(string text, IReadOnlyList<AppItem> items, IReadOnlyList<string> errors)
    {
        IsSearching = false;
        Note = errors.Count > 0 ? string.Join("\n", errors) : items.Count == 0 ? $"No app matches \"{text}\". Try a shorter name, or search the web below." : null;
        WebSearchText = $"Search the web for \"{text}\"";
        Show([.. items.Select(i => i with { Category = null })]);
    }

    [RelayCommand]
    private Task SearchWebAsync() => _host.OpenAsync(new Uri($"https://duckduckgo.com/?q={Uri.EscapeDataString($"{Query.Trim()} official site download")}"));

    partial void OnQueryChanged(string value) => _ = SearchAsync(value.Trim());

    internal async Task SearchAsync(string text)
    {
        _search?.Cancel();
        if (text.Length < 2)
        {
            _search = null;
            WebSearchText = null;
            CanSearchGitHub = false;
            ShowPopular();
            return;
        }

        using var cts = new CancellationTokenSource();
        _search = cts;
        try
        {
            await Task.Delay(TypingPause, cts.Token);
            IsSearching = true;
            Note = null;
            var (items, errors) = await _engine.SearchAsync(text, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            ShowFound(text, items, errors);
            CanSearchGitHub = _engine.CanSearchMore;
            if (CanSearchGitHub && items.Count < FewResults)
            {
                await SearchMoreAsync(text, items, errors, automatic: true, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Something newer was typed.
        }
        finally
        {
            if (_search == cts)
            {
                _search = null;
            }
        }
    }

    // ----- Choosing -----
    private void Toggle(CatalogAppViewModel app)
    {
        _chosen.RemoveAll(c => c.Key == app.Item.Key);
        if (app.IsSelected)
        {
            _chosen.Add(app.Item);
        }

        ShowSelected();
    }

    [RelayCommand]
    private void Clear()
    {
        _chosen.Clear();
        Show(_shown);
        ShowSelected();
    }

    /// <summary>Also called when updates start or stop, because the two never run together.</summary>
    public void ShowSelected()
    {
        if (!IsBrowsing)
        {
            return;
        }

        SelectionText = _chosen.Count == 0 ? null : $"{_chosen.Count} selected: {string.Join(", ", _chosen.Select(c => c.Name))}";
        // Setting up another package manager is never a side effect: the button says so.
        var setup = _engine.SetupFor(_chosen);
        PrimaryText = _chosen.Count switch
        {
            _ when setup is not null => $"Set up {setup} and install {_chosen.Count}",
            0 => "Install",
            1 => "Install 1 app",
            _ => $"Install {_chosen.Count} apps",
        };
        PrimaryIsAccent = _chosen.Count > 0;
        IsPrimaryEnabled = _chosen.Count > 0 && !_updating();
        Support = _updating() ? "Other apps are being updated or uninstalled. You can install when that is done."
            : setup is not null ? $"{setup} isn't on this PC yet, and some of these apps need it. It is set up first, and Windows asks for permission."
            : "Tick as many as you like. They install in one go.";
    }

    private void ShowBrowsing()
    {
        Phase = InstallPhase.Browsing;
        Headline = "Install apps";
        ShelfTiles = null;
        Run.Clear();
        ShowSelected();
    }

    // ----- Installing -----
    [RelayCommand(CanExecute = nameof(IsPrimaryEnabled))]
    private Task PrimaryAsync()
    {
        switch (Phase)
        {
            case InstallPhase.Browsing:
                _ = InstallAsync();
                break;
            case InstallPhase.Installing:
                RequestStop();
                break;
            default:
                ShowBrowsing();
                break;
        }

        // Not awaited: the button stays enabled so it can stop the work it started.
        return Task.CompletedTask;
    }

    /// <summary>Finishes the app being installed and starts no more.</summary>
    public void RequestStop()
    {
        if (_stop is { IsCancellationRequested: false } stop)
        {
            PrimaryText = "Stopping after this one";
            IsPrimaryEnabled = false;
            stop.Cancel();
        }
    }

    public async Task InstallAsync()
    {
        if (!IsBrowsing || _chosen.Count == 0 || _updating())
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        _stop = stop;
        Run.Clear();
        foreach (var item in _chosen)
        {
            Run.Add(new AppRowViewModel(item, false, _host) { Report = new UpdateReport(item, UpdateStage.Waiting) });
        }

        Phase = InstallPhase.Installing;
        PrimaryText = "Stop after this one";
        PrimaryIsAccent = false;
        IsPrimaryEnabled = true;
        Support = OperatingSystem.IsWindows()
            ? "Windows may ask you to allow an installer. Keep this window open."
            : "You may be asked for your password. Keep this window open.";
        ShowProgress();
        await _engine.InstallAsync([.. _chosen], report => Dispatcher.UIThread.Post(() => Apply(report)), stop.Token);

        // The last reports are posted ahead of this, so let them land first.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        _stop = null;
        ShowDone();
        Finished?.Invoke();
    }

    private void Apply(UpdateReport report)
    {
        if (Run.FirstOrDefault(r => ReferenceEquals(r.Item, report.Item)) is { } row)
        {
            row.Report = report;
            ShowProgress();
            Progressed?.Invoke();
        }
    }

    private void ShowProgress()
    {
        Headline = $"Installing {Math.Min(FinishedCount + 1, Run.Count)} of {Run.Count}";
        ShelfTiles = [.. Run.Select(r => r.Tone)];
    }

    private void ShowDone()
    {
        Phase = InstallPhase.Done;
        var installed = Run.Count(r => r.Report?.Stage is UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart);
        var failed = Run.Count(r => r.Report?.Stage == UpdateStage.Failed);
        Headline = installed switch
        {
            0 => "Nothing was installed",
            1 => "1 app installed",
            _ => $"{installed} apps installed",
        };
        Support = Run.Any(r => r.Report?.Stage == UpdateStage.SucceededNeedsRestart) ? "Restart your computer to finish. Save your work first."
            : failed > 0 ? "The reason is shown under each app that wasn't installed. Those are still ticked, so you can try again."
            : installed < Run.Count ? "The rest were not started. They are still ticked."
            : "You can find them in your apps menu.";

        // What is left stays ticked for another try.
        _chosen.RemoveAll(c => Run.Any(r => r.Item.Key == c.Key && r.Report?.Stage is UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart));
        PrimaryText = _chosen.Count > 0 ? "Back to apps" : "Install more";
        PrimaryIsAccent = true;
        IsPrimaryEnabled = true;
    }
}
