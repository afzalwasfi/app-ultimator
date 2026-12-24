using System.Text;

namespace AppUltimator.Core.Models;

public interface IAppLog
{
    void Info(string message);

    void Warn(string message);

    void Error(string message, Exception? exception = null);
}

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IProcessRunner
{
    /// <summary>Runs a program without a shell and returns its output. <paramref name="outputEncoding"/> null means the console's own.</summary>
    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct, string? workingDirectory = null, Encoding? outputEncoding = null);
}

/// <summary>A source that can also install programs that aren't on this computer yet.</summary>
public interface IAppCatalog
{
    /// <summary>True for a catalog that is only asked when the others find little, or when the user asks for it.</summary>
    bool OnRequest => false;

    /// <summary>The tool that installing from here would set up first, or null when everything is in place.</summary>
    string? NeedsSetup => null;

    /// <summary>The well-known apps this source has, in the order of <see cref="Sources.PopularApps"/>.</summary>
    Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct);

    /// <summary>Looks through the whole catalog. Never changes the system.</summary>
    Task<IReadOnlyList<AppItem>> SearchAsync(string text, CancellationToken ct);

    /// <summary>Same rules as <see cref="IUpdateSource.UpdateAsync"/>.</summary>
    Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop);
}

/// <summary>A source that can also take programs off this computer.</summary>
public interface IAppRemover
{
    /// <summary>False for parts of the system, and for what this app itself needs to work.</summary>
    bool CanRemove(AppItem item);

    /// <summary>Why someone may want to keep it, or null.</summary>
    string? RemovalWarning(AppItem item) => null;

    /// <summary>Same rules as <see cref="IUpdateSource.UpdateAsync"/>.</summary>
    Task UninstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop);
}

/// <summary>One official place updates come from: a package manager and the catalog behind it.</summary>
public interface IUpdateSource
{
    /// <summary>Stable id used in settings, JSON and logs, such as "winget".</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>Whether this source exists on this computer. A missing optional source is simply not listed.</summary>
    bool IsPresent { get; }

    /// <summary>False for a source that can install but has nothing to say about what is on this computer.</summary>
    bool CanScan => true;

    /// <summary>Lists installed programs and their updates. Never changes the system.</summary>
    Task<SourceScan> ScanAsync(CancellationToken ct);

    /// <summary>
    /// Updates <paramref name="items"/>, reporting every one through <paramref name="report"/>. Sources that need
    /// a password handle all their items in one go, so it is asked for once. <paramref name="stop"/> means
    /// "finish what is running, start nothing new"; it never kills a running installer.
    /// </summary>
    Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop);

    /// <summary>Where the update is downloaded from, or null when the source has nothing to add.</summary>
    Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct);
}
