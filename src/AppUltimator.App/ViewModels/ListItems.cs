using AppUltimator.App.Controls;
using AppUltimator.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppUltimator.App.ViewModels;

/// <summary>One entry in the legend beside the shelf.</summary>
public sealed record LegendItem(StatusTone Tone, string Text);

public sealed record SourceLine(string Text, bool Failed);

/// <summary>The last section: what each source answered.</summary>
public sealed record SourcesFooterViewModel(IReadOnlyList<SourceLine> Lines);

/// <summary>Shown when the filter matches nothing.</summary>
public sealed record EmptyFilterViewModel(string Text);

/// <summary>Names a group while the filter searches every section at once.</summary>
public sealed record GroupHeaderViewModel(string Title, int Count);

/// <summary>A sentence at the top of a section.</summary>
public sealed record SectionNoteViewModel(string Text);

public enum Section
{
    Updates,
    UpToDate,
    NotCovered,
    Skipped,

    /// <summary>The catalog. A page of its own, not part of a scan.</summary>
    Install,

    /// <summary>What can be taken off. Also a page of its own.</summary>
    Uninstall,
}

/// <summary>One section in the sidebar.</summary>
public sealed partial class NavItemViewModel(Section section, string title, StatusTone tone, Action<Section> chosen) : ObservableObject
{
    public Section Section { get; } = section;

    public string Title { get; } = title;

    public StatusTone Tone { get; } = tone;

    /// <summary>Null when there is no result to count.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(AccessibleName), nameof(IsVisible))]
    public partial int? Count { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    public string? CountText => Count?.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public string AccessibleName => Count is null ? Title : $"{Title}, {CountText}";

    /// <summary>Most people never skip anything, so that section only appears once it holds something.</summary>
    public bool IsVisible => Section != Section.Skipped || Count > 0;

    partial void OnIsSelectedChanged(bool value)
    {
        if (value)
        {
            chosen(Section);
        }
    }
}

/// <summary>What a row needs from the window it is in.</summary>
public interface IRowHost
{
    Task<AppDetails?> GetDetailsAsync(AppItem item);

    Task OpenAsync(Uri uri);

    void SetSkipped(AppItem item, bool skipped);

    Task<ProgramIcon?> GetIconAsync(AppItem item);
}

/// <summary>A program, or the one row that stands for all system packages.</summary>
public sealed partial class AppRowViewModel : ObservableObject
{
    private readonly IRowHost _host;
    private Uri? _link;
    private bool _detailsAsked;
    private bool _iconAsked;

    public AppRowViewModel(AppItem item, bool isSkipped, IRowHost host)
    {
        Item = item;
        IsSkipped = isSkipped;
        _host = host;
        IsSelected = HasUpdate && !isSkipped && item.Caution == UpdateCaution.None;
        PackageLines = [.. item.Packages.Select(p => p.OldVersion is null ? $"{p.Name} {p.NewVersion}" : $"{p.Name} {p.OldVersion} to {p.NewVersion}")];
    }

    public AppItem Item { get; }

    public bool IsSkipped { get; }

    public string Name => Item.Name;

    /// <summary>The row is part of an uninstall rather than an update.</summary>
    public bool IsRemoval { get; init; }

    public string? Warning { get; init; }

    private bool IsNew => Item.Status == AppStatus.NotInstalled;

    public bool HasUpdate => Item.Status == AppStatus.UpdateAvailable;

    /// <summary>The version to act on: the new one when there is one.</summary>
    public string PrimaryVersion => Item.AvailableVersion ?? Item.InstalledVersion;

    /// <summary>What it is updated from. Null when there is nothing to compare.</summary>
    public string? OldVersion => !HasUpdate || Item.Kind == AppKind.System ? null
        : Item.InstalledVersion.Length > 0 ? Item.InstalledVersion
        : "Unknown";

    public string VersionName => OldVersion is null ? PrimaryVersion : $"From {OldVersion} to {PrimaryVersion}";

    /// <summary>The line under the name, only when it says something the section doesn't.</summary>
    public string? Caption => Report is not null ? null : Warning ?? Item.Caution switch
    {
        UpdateCaution.UnknownVersion => "Might be up to date already",
        UpdateCaution.ExplicitOnly => "Updated only when you choose it",
        UpdateCaution.Pinned => "Pinned in winget",
        _ => Item.SourceName is "winget" or "No catalog" ? null : Item.SourceName,
    };

    private string Verb(string removal, string install, string update) => IsRemoval ? removal : IsNew ? install : update;

    public bool HasSecondLine => Caption is not null || HasStatus;

    /// <summary>The program's own icon, looked up the first time the row is on screen.</summary>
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

    private async Task LoadIconAsync() => Icon = await _host.GetIconAsync(Item);

    public IReadOnlyList<string> PackageLines { get; }

    public bool HasPackages => PackageLines.Count > 0;

    public string SelectName => $"Update {Name}";

    public string ExpandName => IsExpanded ? $"Hide details for {Name}" : $"Show details for {Name}";

    public string? Explanation => Item.Caution switch
    {
        UpdateCaution.UnknownVersion => "The installed version can't be read, so this may already be up to date. Select it to install the newest version anyway.",
        UpdateCaution.ExplicitOnly => "The catalog asks for this one to be updated only when you choose it, often because the program updates itself.",
        UpdateCaution.Pinned => "You pinned this program in winget, so it isn't selected for you.",
        _ => Item.Note,
    };

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandName))]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial string? DetailsText { get; private set; }

    [ObservableProperty]
    public partial string? LinkText { get; private set; }

    /// <summary>Null until an update run includes this row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tone), nameof(StatusText), nameof(CanSelect), nameof(CanSkip), nameof(IsWorking), nameof(ResultDetail), nameof(Caption), nameof(HasStatus), nameof(HasSecondLine))]
    public partial UpdateReport? Report { get; set; }

    public bool CanSelect => HasUpdate && !IsSkipped && Report is null;

    public bool CanSkip => HasUpdate && Report is null && Item.Kind == AppKind.App;

    public string SkipText => IsSkipped ? "Offer updates for this program again" : "Skip updates for this program";

    public bool IsWorking => Report?.Stage == UpdateStage.Running;

    public bool HasStatus => Report is not null;

    public string? ResultDetail => Report?.Message;

    public StatusTone Tone => Report?.Stage switch
    {
        UpdateStage.Waiting or UpdateStage.Running => StatusTone.Working,
        UpdateStage.Succeeded => StatusTone.Updated,
        UpdateStage.SucceededNeedsRestart => StatusTone.Restart,
        UpdateStage.Failed => StatusTone.Failed,
        UpdateStage.Skipped => StatusTone.Skipped,
        _ => IsSkipped && HasUpdate ? StatusTone.Skipped : Item.Status switch
        {
            AppStatus.UpdateAvailable => StatusTone.Update,
            AppStatus.UpToDate => StatusTone.UpToDate,
            _ => StatusTone.NotChecked,
        },
    };

    public string StatusText => Report?.Stage switch
    {
        UpdateStage.Waiting => "Waiting",
        UpdateStage.Running => Verb("Uninstalling", "Installing", "Updating"),
        UpdateStage.Succeeded => Verb("Uninstalled", "Installed", "Updated"),
        UpdateStage.SucceededNeedsRestart => Verb("Uninstalled, restart needed", "Installed, restart needed", "Updated, restart needed"),
        UpdateStage.Failed => Verb("Not uninstalled", "Not installed", "Not updated"),
        UpdateStage.Skipped => "Not started",
        _ => IsSkipped && HasUpdate ? "Skipped" : Item.Status switch
        {
            AppStatus.UpdateAvailable => "Update available",
            AppStatus.UpToDate => "Up to date",
            _ => "Not covered",
        },
    };

    [RelayCommand]
    private async Task ToggleExpandAsync()
    {
        IsExpanded = !IsExpanded;
        if (!IsExpanded || _detailsAsked || Item.Kind == AppKind.System)
        {
            return;
        }

        if (Item.Status == AppStatus.NotChecked)
        {
            // No catalog to ask, but the id still helps someone look the program up.
            DetailsText = $"Package: {Item.Id}";
            return;
        }

        _detailsAsked = true;
        DetailsText = "Looking up the download...";
        var details = await _host.GetDetailsAsync(Item);
        DetailsText = Describe(details);
        _link = details?.ReleaseNotes ?? details?.Homepage;
        LinkText = details?.ReleaseNotes is not null ? "Release notes" : details?.Homepage is not null ? $"Open {details.Homepage.Host}" : null;
    }

    private string Describe(AppDetails? d)
    {
        var lines = new List<string> { $"Package: {Item.Id}", $"Source: {Item.SourceName}" };
        if (d?.Publisher is not null)
        {
            lines.Add($"Publisher: {d.Publisher}");
        }

        if (d?.DownloadUrl is not null)
        {
            lines.Add($"Downloads from: {d.DownloadUrl.Host}");
        }

        if (d?.ReleaseDate is not null)
        {
            lines.Add($"Released: {d.ReleaseDate}");
        }

        if (d?.Sha256 is not null)
        {
            lines.Add($"SHA-256, checked before installing: {d.Sha256}");
        }

        return string.Join('\n', lines);
    }

    [RelayCommand]
    private Task OpenLinkAsync() => _link is null ? Task.CompletedTask : _host.OpenAsync(_link);

    [RelayCommand]
    private void ToggleSkip() => _host.SetSkipped(Item, !IsSkipped);
}
