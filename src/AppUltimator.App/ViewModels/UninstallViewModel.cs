using System.Collections.ObjectModel;
using AppUltimator.App.Controls;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Leftovers;
using AppUltimator.Core.Models;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppUltimator.App.ViewModels;

public enum UninstallPhase
{
    Browsing,

    /// <summary>Shows exactly what will go and waits for a second click.</summary>
    Confirming,
    Working,
    Done,
}

/// <summary>An installed program that can be ticked for removal.</summary>
public sealed partial class InstalledAppViewModel(AppItem item, string? warning, bool isSelected, IRowHost host, Action<InstalledAppViewModel> toggled) : ObservableObject
{
    private bool _iconAsked;

    public AppItem Item { get; } = item;

    public string? Warning { get; } = warning;

    public string Name => Item.Name;

    public string Caption => Item.InstalledVersion.Length == 0 ? "Installed" : $"Version {Item.InstalledVersion}";

    public string Tip => $"{Item.Name}\nPackage: {Item.Id}";

    public string AccessibleName => $"{Name}, {Caption}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = isSelected;

    partial void OnIsSelectedChanged(bool value) => toggled(this);

    public ProgramIcon? Icon
    {
        get
        {
            if (!_iconAsked)
            {
                _iconAsked = true;
                _ = LoadIconAsync();
            }

            return field;
        }
        private set => SetProperty(ref field, value);
    }

    private async Task LoadIconAsync() => Icon = await host.GetIconAsync(Item);
}

/// <summary>Something an uninstalled program left behind. Ticked unless the user wants to keep it.</summary>
public sealed partial class LeftoverViewModel(Leftover item, Action changed) : ObservableObject
{
    public Leftover Item { get; } = item;

    public string Path => Item.Path;

    public string Caption => $"{Item.Program}, {Size(Item.Bytes)}";

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;

    partial void OnIsSelectedChanged(bool value) => changed();

    internal static string Size(long bytes) => bytes switch
    {
        >= 1_000_000_000 => $"{bytes / 1e9:0.0} GB",
        >= 1_000_000 => $"{bytes / 1e6:0.0} MB",
        >= 1_000 => $"{bytes / 1e3:0} KB",
        0 => "empty",
        _ => "under 1 KB",
    };
}

public sealed record InstalledGroup(string Title, string? Hint, IReadOnlyList<InstalledAppViewModel> Apps);

/// <summary>The Uninstall apps page: tick any number of programs, confirm once, and they go one after another.</summary>
public sealed partial class UninstallViewModel : ObservableObject
{
    private readonly UpdateEngine _engine;
    private readonly IRowHost _host;
    private readonly Func<bool> _othersBusy;
    private readonly List<AppItem> _chosen = [];
    private IReadOnlyList<AppItem>? _removable;
    private CancellationTokenSource? _stop;
    private IReadOnlyList<ProgramTrace> _traces = [];
    private bool _checking;

    public UninstallViewModel(UpdateEngine engine, IRowHost host, Func<bool> othersBusy)
    {
        _engine = engine;
        _host = host;
        _othersBusy = othersBusy;
        ShowBrowsing();
    }

    /// <summary>Runs something on the window's thread, after what is already waiting there. Replaced in tests.</summary>
    internal Func<Action, Task> OnUi { get; set; } = action => Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Background).GetTask();

    /// <summary>Raised when a run has ended.</summary>
    public event Action? Finished;

    public ObservableCollection<InstalledGroup> Groups { get; } = [];

    public ObservableCollection<AppRowViewModel> Run { get; } = [];

    public ObservableCollection<LeftoverViewModel> Leftovers { get; } = [];

    [ObservableProperty]
    public partial bool HasLeftovers { get; private set; }

    /// <summary>What the search for leftovers is doing or found.</summary>
    [ObservableProperty]
    public partial string? LeftoverNote { get; private set; }

    /// <summary>The button beside the main one, or null.</summary>
    [ObservableProperty]
    public partial string? SecondaryText { get; private set; }

    private static string Bin => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    public string LeftoverHint => $"These files and folders were left behind. They can hold settings and saved data. Untick what you want to keep. The rest goes to the {Bin}, so you can still get it back.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowsing), nameof(IsRunVisible), nameof(IsWorking), nameof(IsConfirming), nameof(ShowSelection))]
    public partial UninstallPhase Phase { get; private set; }

    public bool IsBrowsing => Phase == UninstallPhase.Browsing;

    public bool IsConfirming => Phase == UninstallPhase.Confirming;

    public bool IsWorking => Phase == UninstallPhase.Working;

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
    public partial string? Note { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<StatusTone>? ShelfTiles { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSelection))]
    public partial string? SelectionText { get; private set; }

    public bool ShowSelection => IsBrowsing && SelectionText is not null;

    // ----- List -----

    /// <summary>Takes over what a scan found. After a run it also checks that what was uninstalled is really gone.</summary>
    public void SetInstalled(ScanResult scan)
    {
        _removable = [.. scan.Items.Where(_engine.CanRemove).OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)];
        _chosen.RemoveAll(c => !_removable.Any(i => Same(i, c)));
        if (Phase == UninstallPhase.Done)
        {
            foreach (var row in Run.Where(r => r.Report?.Stage == UpdateStage.Succeeded && _removable.Any(i => Same(i, r.Item))))
            {
                row.Report = new UpdateReport(row.Item, UpdateStage.Failed, "It is still on this computer. Its uninstaller may still be open, or was cancelled.");
                if (!_chosen.Any(c => Same(c, row.Item)))
                {
                    _chosen.Add(_removable.First(i => Same(i, row.Item)));
                }
            }

            ShowDone();
            _ = FindLeftoversAsync(scan);
        }

        Fill();
        ShowSelected();
    }

    /// <summary>The same program in two scans. Several versions can share an id.</summary>
    private static bool Same(AppItem a, AppItem b) => a.Key == b.Key && a.InstalledVersion == b.InstalledVersion;

    partial void OnQueryChanged(string value) => Fill();

    private void Fill()
    {
        Groups.Clear();
        if (_removable is null)
        {
            Note = "Your programs appear here as soon as the scan is done.";
            return;
        }

        var text = Query.Trim();
        var shown = _removable.Where(i => i.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) || i.Id.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(i => new InstalledAppViewModel(i, _engine.RemovalWarning(i), _chosen.Any(c => Same(c, i)), _host, Toggle)).ToList();
        Note = shown.Count > 0 ? null : text.Length > 0 ? $"No installed program matches \"{text}\"." : "No programs that can be uninstalled were found.";
        Add("Programs", null, a => a.Warning is null);
        Add("Shared parts", "Runtimes and hardware software. Other programs may need these, so remove one only if you are sure.", a => a.Warning is not null);

        void Add(string title, string? hint, Func<InstalledAppViewModel, bool> belongs)
        {
            if (shown.Where(belongs).ToList() is { Count: > 0 } apps)
            {
                Groups.Add(new InstalledGroup(title, hint, apps));
            }
        }
    }

    private void Toggle(InstalledAppViewModel app)
    {
        _chosen.RemoveAll(c => Same(c, app.Item));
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
        Fill();
        ShowSelected();
    }

    private string CountText => _chosen.Count == 1 ? "1 app" : $"{_chosen.Count} apps";

    /// <summary>Also called when other work starts or stops, because the two never run together.</summary>
    public void ShowSelected()
    {
        if (IsConfirming)
        {
            IsPrimaryEnabled = !_othersBusy();
            return;
        }

        if (!IsBrowsing)
        {
            return;
        }

        SelectionText = _chosen.Count == 0 ? null : $"{_chosen.Count} selected: {string.Join(", ", _chosen.Select(c => c.Name))}";
        PrimaryText = _chosen.Count == 0 ? "Uninstall" : $"Uninstall {CountText}";
        PrimaryIsAccent = _chosen.Count > 0;
        IsPrimaryEnabled = _chosen.Count > 0 && !_othersBusy();
        Support = _othersBusy() ? "Other apps are being installed or updated. You can uninstall when that is done."
            : "Tick everything you want to remove. You confirm once, and they go one after another.";
    }

    private void ShowBrowsing()
    {
        Phase = UninstallPhase.Browsing;
        Headline = "Uninstall apps";
        ShelfTiles = null;
        SecondaryText = null;
        LeftoverNote = null;
        Leftovers.Clear();
        HasLeftovers = false;
        Run.Clear();
        Fill();
        ShowSelected();
    }

    // ----- Uninstalling -----
    [RelayCommand(CanExecute = nameof(IsPrimaryEnabled))]
    private Task PrimaryAsync()
    {
        switch (Phase)
        {
            case UninstallPhase.Browsing:
                AskFirst();
                break;
            case UninstallPhase.Confirming:
                _ = UninstallAsync();
                break;
            case UninstallPhase.Working:
                RequestStop();
                break;
            default:
                if (Leftovers.Any(l => l.IsSelected))
                {
                    _ = RemoveLeftoversAsync();
                }
                else
                {
                    ShowBrowsing();
                }

                break;
        }

        // Not awaited: the button stays enabled so it can stop the work it started.
        return Task.CompletedTask;
    }

    public void AskFirst()
    {
        if (!IsBrowsing || _chosen.Count == 0)
        {
            return;
        }

        Run.Clear();
        foreach (var item in _chosen)
        {
            // Without the pending update: only what is installed matters here.
            Run.Add(new AppRowViewModel(item with { Status = item.Status == AppStatus.NotChecked ? item.Status : AppStatus.UpToDate, AvailableVersion = null, Caution = UpdateCaution.None }, false, _host)
            {
                IsRemoval = true,
                Warning = _engine.RemovalWarning(item),
            });
        }

        Phase = UninstallPhase.Confirming;
        Headline = $"Uninstall {CountText}?";
        Support = "This can't be undone from here. Some programs also delete their settings, so save anything you need first.";
        PrimaryText = $"Yes, uninstall {CountText}";
        PrimaryIsAccent = false;
        SecondaryText = "Cancel";
        IsPrimaryEnabled = !_othersBusy();
    }

    [RelayCommand]
    public void Cancel()
    {
        if (IsConfirming || Phase == UninstallPhase.Done)
        {
            ShowBrowsing();
        }
    }

    /// <summary>Finishes the program being removed and starts no more.</summary>
    public void RequestStop()
    {
        if (_stop is { IsCancellationRequested: false } stop)
        {
            PrimaryText = "Stopping after this one";
            IsPrimaryEnabled = false;
            stop.Cancel();
        }
    }

    public async Task UninstallAsync()
    {
        if (!IsConfirming || _othersBusy())
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        _stop = stop;
        foreach (var row in Run)
        {
            row.IsExpanded = false;
            row.Report = new UpdateReport(row.Item, UpdateStage.Waiting);
        }

        // Before anything goes: afterwards the system no longer knows where it was. Shared parts are left alone.
        var items = Run.Where(r => r.Warning is null).Select(r => r.Item).ToList();
        Phase = UninstallPhase.Working;
        SecondaryText = null;
        PrimaryText = "Stop after this one";
        IsPrimaryEnabled = true;
        Support = OperatingSystem.IsWindows()
            ? "Windows may ask for permission, and some programs open their own uninstaller. Keep this window open."
            : "You may be asked for your password. Keep this window open.";
        ShowProgress();
        _traces = await TraceAsync(items);
        await _engine.UninstallAsync([.. Run.Select(r => r.Item)], report => _ = OnUi(() => Apply(report)), stop.Token);

        // The last reports are posted ahead of this, so let them land first.
        await OnUi(() => { });
        _stop = null;
        _checking = _traces.Count > 0 && Run.Any(IsRemoved);
        Phase = UninstallPhase.Done;
        ShowDone();
        Finished?.Invoke();
    }

    private static bool IsRemoved(AppRowViewModel row) => row.Report?.Stage is UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart;

    // ----- Leftovers -----
    private async Task<IReadOnlyList<ProgramTrace>> TraceAsync(IReadOnlyList<AppItem> items)
    {
        try
        {
            return _engine.Leftovers is { } finder ? await Task.Run(() => finder.Trace(items)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    /// <summary>Only for programs the scan no longer sees, so nothing is taken from one that is still there.</summary>
    internal async Task FindLeftoversAsync(ScanResult scan)
    {
        var gone = _traces.Where(t => Run.Any(r => IsRemoved(r) && ReferenceEquals(r.Item, t.Item)) && !scan.Items.Any(i => Same(i, t.Item))).ToList();
        _traces = [];
        // A source that didn't answer may be hiding programs that are still installed.
        if (gone.Count > 0 && _engine.Leftovers is { } finder && scan.Sources.All(s => s.Error is null))
        {
            try
            {
                foreach (var item in await Task.Run(() => finder.Find(gone, scan.Items)))
                {
                    Leftovers.Add(new LeftoverViewModel(item, ShowLeftoverButton));
                }

                LeftoverNote = Leftovers.Count == 0 ? "No leftover files or folders were found." : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                LeftoverNote = $"Leftover files could not be looked for: {ex.Message}";
            }
        }

        _checking = false;
        ShowLeftoverButton();
    }

    /// <summary>The scan after a run ended, even if it failed: never keep the button waiting.</summary>
    public void ScanEnded()
    {
        if (_checking && _traces.Count > 0)
        {
            _checking = false;
            LeftoverNote = "The scan didn't finish, so leftover files were not looked for.";
            ShowLeftoverButton();
        }
    }

    private void ShowLeftoverButton()
    {
        if (Phase != UninstallPhase.Done)
        {
            return;
        }

        HasLeftovers = Leftovers.Count > 0;
        var count = Leftovers.Count(l => l.IsSelected);
        PrimaryText = _checking ? "Checking for leftovers" : count > 0 ? $"Remove {count} {(count == 1 ? "leftover" : "leftovers")}" : "Back to apps";
        SecondaryText = !_checking && count > 0 ? "Keep them" : null;
        IsPrimaryEnabled = !_checking;
    }

    internal async Task RemoveLeftoversAsync()
    {
        var chosen = Leftovers.Where(l => l.IsSelected).ToList();
        if (chosen.Count == 0 || _engine.Leftovers is not { } finder)
        {
            return;
        }

        PrimaryText = "Removing leftovers";
        IsPrimaryEnabled = false;
        SecondaryText = null;
        IReadOnlyList<Leftover> kept;
        try
        {
            kept = await finder.RemoveAsync([.. chosen.Select(c => c.Item)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            kept = [.. chosen.Select(c => c.Item)];
        }

        foreach (var item in chosen)
        {
            if (kept.Contains(item.Item))
            {
                item.IsSelected = false;
            }
            else
            {
                Leftovers.Remove(item);
            }
        }

        var moved = chosen.Count - kept.Count;
        LeftoverNote = kept.Count == 0 ? $"{moved} moved to the {Bin}."
            : $"{moved} moved to the {Bin}. The ones still listed are in use or need permission. Tick them to try again, or restart first.";
        ShowLeftoverButton();
    }

    private void Apply(UpdateReport report)
    {
        if (Run.FirstOrDefault(r => ReferenceEquals(r.Item, report.Item)) is { } row)
        {
            row.Report = report;
            ShowProgress();
        }
    }

    private void ShowProgress()
    {
        var finished = Run.Count(r => r.Report?.Stage is not (null or UpdateStage.Waiting or UpdateStage.Running));
        Headline = $"Uninstalling {Math.Min(finished + 1, Run.Count)} of {Run.Count}";
        ShelfTiles = [.. Run.Select(r => r.Tone)];
    }

    private void ShowDone()
    {
        ShelfTiles = [.. Run.Select(r => r.Tone)];
        var removed = Run.Where(r => r.Report?.Stage is UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart).ToList();
        Headline = removed.Count switch
        {
            0 => "Nothing was uninstalled",
            1 => "1 app uninstalled",
            _ => $"{removed.Count} apps uninstalled",
        };
        Support = Run.Any(r => r.Report?.Stage == UpdateStage.SucceededNeedsRestart) ? "Restart your computer to finish. Save your work first."
            : Run.Any(r => r.Report?.Stage == UpdateStage.Failed) ? "The reason is shown under each app that wasn't uninstalled. Those are still ticked, so you can try again."
            : removed.Count < Run.Count ? "The rest were not started. They are still ticked."
            : "They are gone from this computer.";
        _chosen.RemoveAll(c => removed.Any(r => Same(r.Item, c)));
        PrimaryIsAccent = true;
        LeftoverNote = _checking ? "Checking what was left behind." : LeftoverNote;
        ShowLeftoverButton();
    }
}
