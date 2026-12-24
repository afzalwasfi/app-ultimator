using System.Text;

namespace AppUpdater.Core.Models;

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

/// <summary>One official place updates come from: a package manager and the catalog behind it.</summary>
public interface IUpdateSource
{
    /// <summary>Stable id used in settings, JSON and logs, such as "winget".</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>Whether this source exists on this computer. A missing optional source is simply not listed.</summary>
    bool IsPresent { get; }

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
