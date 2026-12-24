namespace AppUltimator.Core.Models;

public enum AppStatus
{
    UpdateAvailable,
    UpToDate,

    /// <summary>Installed, but no official catalog on this computer covers it.</summary>
    NotChecked,

    /// <summary>In a catalog, not on this computer. Never part of a scan.</summary>
    NotInstalled,
}

public enum AppKind
{
    App,

    /// <summary>Libraries and system components, shown apart from programs.</summary>
    System,
}

/// <summary>Why an update is offered but not selected.</summary>
public enum UpdateCaution
{
    None,

    /// <summary>The installed version can't be read, so the update may already be installed.</summary>
    UnknownVersion,

    /// <summary>The catalog asks that this package is only updated when chosen by name.</summary>
    ExplicitOnly,

    /// <summary>Held back with the package manager's own pin.</summary>
    Pinned,
}

public sealed record AppItem
{
    public required string SourceId { get; init; }

    public required string SourceName { get; init; }

    /// <summary>The package manager's own id.</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string InstalledVersion { get; init; } = string.Empty;

    public string? AvailableVersion { get; init; }

    public AppStatus Status { get; init; }

    public AppKind Kind { get; init; }

    public UpdateCaution Caution { get; init; }

    /// <summary>A plain sentence shown with the item, such as why it wasn't checked.</summary>
    public string? Note { get; init; }

    /// <summary>For one item that stands for many system packages: what it contains.</summary>
    public IReadOnlyList<PackageChange> Packages { get; init; } = [];

    /// <summary>For an app from a catalog: one line on what it is.</summary>
    public string? Description { get; init; }

    /// <summary>For a popular app: the heading it goes under.</summary>
    public string? Category { get; init; }

    /// <summary>For a Flatpak app from a catalog: the remote it is installed from.</summary>
    public string? Remote { get; init; }

    /// <summary>Identifies the app across scans, for the skip list.</summary>
    public string Key => $"{SourceId}:{Id}";
}

public sealed record PackageChange(string Name, string? OldVersion, string NewVersion);

/// <param name="Message">What happened, in a sentence: a warning about stale lists, or null.</param>
public sealed record SourceScan(IReadOnlyList<AppItem> Items, string? Message = null);

/// <summary>What one source answered. <see cref="Error"/> is null when it worked.</summary>
public sealed record SourceReport(string Id, string Name, int Installed, int Updates, string? Message, string? Error);

public sealed record ScanResult(IReadOnlyList<AppItem> Items, IReadOnlyList<SourceReport> Sources, DateTimeOffset FinishedAt)
{
    public IEnumerable<AppItem> Updates => Items.Where(i => i.Status == AppStatus.UpdateAvailable);
}

public enum UpdateStage
{
    Waiting,
    Running,
    Succeeded,
    SucceededNeedsRestart,
    Failed,

    /// <summary>Not started because the user stopped, or declined the prompt.</summary>
    Skipped,
}

public sealed record UpdateReport(AppItem Item, UpdateStage Stage, string? Message = null);

public sealed record AppDetails
{
    public string? Publisher { get; init; }

    public Uri? DownloadUrl { get; init; }

    public string? Sha256 { get; init; }

    public string? ReleaseDate { get; init; }

    public Uri? Homepage { get; init; }

    public Uri? ReleaseNotes { get; init; }
}
