using System.ComponentModel;
using System.Diagnostics;

namespace AppUltimator.Core.Infrastructure;

/// <summary>Starts an installer the way a double-click does, so Windows shows its own prompts and checks.</summary>
public interface IInstallerLauncher
{
    /// <summary>Waits for the program to end. Null means the user said no at the Windows prompt.</summary>
    Task<int?> RunAsync(string file, IReadOnlyList<string> arguments, bool elevate, bool hidden);
}

public sealed class InstallerLauncher : IInstallerLauncher
{
    private const int CancelledByUser = 1223;

    public async Task<int?> RunAsync(string file, IReadOnlyList<string> arguments, bool elevate, bool hidden)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = true, WindowStyle = hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal };
        if (elevate)
        {
            start.Verb = "runas";
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start) ?? throw new IOException("Windows did not start the installer.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == CancelledByUser)
        {
            return null;
        }
    }
}
