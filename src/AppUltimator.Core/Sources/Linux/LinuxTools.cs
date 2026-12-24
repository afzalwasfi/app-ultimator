using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Linux;

/// <summary>Finds and runs command-line tools, and runs the ones that need root through pkexec.</summary>
public sealed class LinuxTools(IProcessRunner runner, IAppLog log, Func<string, string?> find)
{
    /// <summary>pkexec: the password dialog was dismissed.</summary>
    public const int PromptDismissed = 126;

    /// <summary>pkexec: not authorized, or no way to ask.</summary>
    public const int NotAuthorized = 127;

    private static readonly TimeSpan ScanTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan UpdateTimeout = TimeSpan.FromHours(3);

    public bool Has(string tool) => find(tool) is not null;

    public async Task<ProcessResult> ReadAsync(string tool, IReadOnlyList<string> args, CancellationToken ct) =>
        await runner.RunAsync(find(tool) ?? throw new SourceException($"{tool} was not found."), args, ScanTimeout, ct).ConfigureAwait(false);

    public async Task<ProcessResult> RunAsync(string tool, IReadOnlyList<string> args)
    {
        log.Info($"Running {tool} {string.Join(' ', args)}");
        // Not cancellable: interrupting a package manager can leave packages half configured.
        var result = await runner.RunAsync(find(tool) ?? throw new SourceException($"{tool} was not found."), args, UpdateTimeout, CancellationToken.None).ConfigureAwait(false);
        log.Info($"{tool} finished with exit code {result.ExitCode}");
        if (result.ExitCode != 0)
        {
            log.Warn($"{result.StandardOutput.Trim()}\n{result.StandardError.Trim()}".Trim());
        }

        return result;
    }

    /// <summary>
    /// Runs <paramref name="script"/> as root with one password prompt. The script is always a constant from
    /// this program; package names are passed as positional arguments, so the shell never parses them.
    /// </summary>
    public Task<ProcessResult> RunRootScriptAsync(string script, IEnumerable<string> arguments)
    {
        string[] shell = ["/bin/sh", "-c", script, "app-ultimator", .. arguments];
        if (Environment.IsPrivilegedProcess)
        {
            return RunAsync("sh", shell[1..]);
        }

        if (!Has("pkexec"))
        {
            throw new SourceException("pkexec (polkit) was not found, so App Ultimator can't ask for your password. Install polkit, then try again.");
        }

        return RunAsync("pkexec", shell);
    }

    /// <summary>Turns an exit code into what to tell the user.</summary>
    public static (UpdateStage Stage, string? Message) Explain(string tool, ProcessResult result, params int[] alsoSuccess)
    {
        if (result.ExitCode == 0 || alsoSuccess.Contains(result.ExitCode))
        {
            return (UpdateStage.Succeeded, null);
        }

        if (result.ExitCode == PromptDismissed)
        {
            return (UpdateStage.Skipped, "The password prompt was dismissed, so nothing was changed.");
        }

        if (result.ExitCode == NotAuthorized)
        {
            return (UpdateStage.Failed, "Your account wasn't allowed to change software, or no password prompt could be shown.");
        }

        var reason = PackageLists.Lines(result.StandardError).LastOrDefault(l => l.Any(char.IsLetter))
            ?? PackageLists.Lines(result.StandardOutput).LastOrDefault(l => l.Any(char.IsLetter));
        return (UpdateStage.Failed, reason is null
            ? $"{tool} failed with exit code {result.ExitCode}."
            : $"{tool} failed: {reason.Trim()}");
    }

    public static string? Locate(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin"])
            .Where(Path.IsPathRooted)
            .Select(folder => Path.Combine(folder, tool))
            .FirstOrDefault(File.Exists);
}
