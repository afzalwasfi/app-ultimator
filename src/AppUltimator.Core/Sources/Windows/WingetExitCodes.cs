using System.Globalization;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Windows;

/// <summary>
/// winget's documented return codes, in plain words:
/// https://github.com/microsoft/winget-cli/blob/master/doc/windows/package-manager/winget/returnCodes.md
/// </summary>
internal static class WingetExitCodes
{
    public const uint NoPackagesFound = 0x8A150014;
    public const uint NoApplicableUpdate = 0x8A15002B;

    public const uint SeveralInstalled = 0x8A150016;

    public static (UpdateStage Stage, string? Message) ExplainRemoval(int exitCode)
    {
        var code = unchecked((uint)exitCode);
        return code switch
        {
            0x8A15002F => (UpdateStage.Failed, "This program doesn't say how to uninstall it. Try Windows Settings, Apps."),
            0x8A150030 => (UpdateStage.Failed, "Its uninstaller reported a problem or was cancelled."),
            SeveralInstalled => (UpdateStage.Failed, "Several copies are installed and winget can't tell them apart. Use Windows Settings, Apps."),
            NoPackagesFound => (UpdateStage.Failed, "It is no longer installed, or winget can't find it. Scan again."),
            0x8A150101 or 0x8A150103 or 0x8A150111 => (UpdateStage.Failed, "The program is running. Close it, then try again."),
            0x8A150019 => (UpdateStage.Failed, "This needs administrator rights."),
            0 or 0x8A150109 or 0x8A15010B => Explain(exitCode),
            _ => (UpdateStage.Failed, string.Create(CultureInfo.InvariantCulture, $"Its uninstaller reported a problem (code 0x{code:X8}). It may have been cancelled at the Windows prompt.")),
        };
    }

    public static (UpdateStage Stage, string? Message) Explain(int exitCode)
    {
        var code = unchecked((uint)exitCode);
        return code switch
        {
            0 => (UpdateStage.Succeeded, null),
            0x8A150109 => (UpdateStage.SucceededNeedsRestart, "Restart your PC to finish."),
            0x8A15010B => (UpdateStage.SucceededNeedsRestart, "The installer is restarting your PC to finish."),
            0x8A150061 => (UpdateStage.Skipped, "It is already installed."),
            0x8A15010C => (UpdateStage.Skipped, "The installation was cancelled."),
            _ => (UpdateStage.Failed, Failure(code)),
        };
    }

    private static string Failure(uint code) => code switch
    {
        0x8A150101 or 0x8A150103 or 0x8A150111 => "The program is running. Close it, then try again.",
        0x8A150102 => "Another installation is in progress. Wait for it to finish, then try again.",
        0x8A150104 or 0x8A150110 => "Something this program depends on could not be installed.",
        0x8A150105 => "There isn't enough disk space. Free some up, then try again.",
        0x8A150106 => "There isn't enough memory. Close other programs, then try again.",
        0x8A150107 => "The installer needs an internet connection.",
        0x8A15010A => "Restart your PC, then try again.",
        0x8A15010D => "Another version is already installed in a way this installer can't replace.",
        0x8A15010E or 0x8A15004F => "The same or a newer version is already installed.",
        0x8A15010F or 0x8A15003A or 0x8A15001B or 0x8A15001C => "Your organization's policy blocks this.",
        0x8A150113 or 0x8A150010 => "This version doesn't support your PC.",
        0x8A150114 => "The installer can't update an existing copy. Use the program's own updater, or uninstall it first.",
        0x8A150011 => "The download didn't match the published SHA-256 checksum, so it was not installed.",
        0x8A150008 or 0x8A15002E or 0x8A150086 => "The download failed. Check your connection, then try again.",
        0x8A150019 => "This needs administrator rights.",
        0x8A150056 or 0x8A15007D => "This installer can't run as administrator. Open App Ultimator normally and try again.",
        0x8A150068 => "winget has this program pinned, which blocks the update.",
        0x8A15008E => "The new version uses a different kind of installer. Uninstall the old version, then install the new one.",
        NoApplicableUpdate => "winget found no update that applies to this copy of the program.",
        NoPackagesFound => "winget no longer finds this program. Scan again.",
        _ => string.Create(CultureInfo.InvariantCulture, $"The installer reported a problem (code 0x{code:X8}). It may have been cancelled at the Windows prompt."),
    };
}
