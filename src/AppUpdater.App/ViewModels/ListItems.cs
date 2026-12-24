using AppUpdater.App.Controls;
using AppUpdater.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AppUpdater.App.ViewModels;

/// <summary>One entry in the legend beside the shelf.</summary>
public sealed record LegendItem(StatusTone Tone, string Text);

public sealed record SourceLine(string Text, bool Failed);

/// <summary>The last section: what each source answered.</summary>
public sealed record SourcesFooterViewModel(IReadOnlyList<SourceLine> Lines);

/// <summary>Shown when the filter matches nothing.</summary>
public sealed record EmptyFilterViewModel(string Text);

public sealed partial class GroupHeaderViewModel(string title, int count, bool isCollapsible, bool isExpanded, string? hint, Action<bool>? toggled) : ObservableObject
{
    public string Title { get; } = title;

    public string CountText { get; } = count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    public bool IsCollapsible { get; } = isCollapsible;

    public bool IsStatic => !IsCollapsible;

    public string? Hint { get; } = hint;

    public bool ShowHint => Hint is not null && IsExpanded;

    public string AccessibleName => $"{Title}, {CountText}, {(IsExpanded ? "expanded" : "collapsed")}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName), nameof(ShowHint))]
    public partial bool IsExpanded { get; set; } = isExpanded;

    [RelayCommand]
    private void Toggle()
    {
        IsExpanded = !IsExpanded;
        toggled?.Invoke(IsExpanded);
    }
}

/// <summary>What a row needs from the window it is in.</summary>
public interface IRowHost
{
    Task<AppDetails?> GetDetailsAsync(AppItem item);

    Task OpenAsync(Uri uri);

    void SetSkipped(AppItem item, bool skipped);
}

/// <summary>A program, or the one row that stands for all system packages.</summary>
public sealed partial class AppRowViewModel : ObservableObject
{
    private readonly IRowHost _host;
    private Uri? _link;
    private bool _detailsAsked;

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

    public bool HasUpdate => Item.Status == AppStatus.UpdateAvailable;

    /// <summary>The version to act on: the new one when there is one.</summary>
    public string PrimaryVersion => Item.AvailableVersion ?? Item.InstalledVersion;

    public string? VersionNote => !HasUpdate ? null
        : Item.InstalledVersion.Length > 0 ? $"{(Tone is StatusTone.Updated or StatusTone.Restart ? "Was" : "Installed")}: {Item.InstalledVersion}"
        : Item.Kind == AppKind.System ? null
        : "Installed version unknown";

    public string SourceName => Item.SourceName;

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
    [NotifyPropertyChangedFor(nameof(Tone), nameof(StatusText), nameof(CanSelect), nameof(CanSkip), nameof(IsWorking), nameof(ResultDetail), nameof(VersionNote))]
    public partial UpdateReport? Report { get; set; }

    public bool CanSelect => HasUpdate && !IsSkipped && Report is null;

    public bool CanSkip => HasUpdate && Report is null && Item.Kind == AppKind.App;

    public string SkipText => IsSkipped ? "Offer updates for this program again" : "Skip updates for this program";

    public bool IsWorking => Report?.Stage == UpdateStage.Running;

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
        UpdateStage.Running => "Updating",
        UpdateStage.Succeeded => "Updated",
        UpdateStage.SucceededNeedsRestart => "Updated, restart needed",
        UpdateStage.Failed => "Not updated",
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
        if (!IsExpanded || _detailsAsked || Item.Status == AppStatus.NotChecked || Item.Kind == AppKind.System)
        {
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
        var lines = new List<string> { $"Package: {Item.Id}" };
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
