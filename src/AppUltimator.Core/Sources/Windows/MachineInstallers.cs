using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;
using Microsoft.Win32;

namespace AppUltimator.Core.Sources.Windows;

/// <summary>A Windows Installer product that is installed for everyone on the PC.</summary>
/// <param name="Hidden">Part of a bigger installer, which has its own entry. Removing only the part would break the program.</param>
internal sealed record MachineProduct(string Code, string Name, string Version, bool Hidden = false);

/// <summary>
/// Removes Windows Installer programs that were installed for everyone. A silent uninstall through winget never
/// shows the permission prompt for these and fails, so they are removed together behind one prompt.
/// </summary>
internal sealed partial class MachineInstallers(IInstallerLauncher launcher, Func<IReadOnlyList<MachineProduct>> read, IAppLog log)
{
    /// <summary>The product behind each item, only where there is exactly one that fits.</summary>
    public IReadOnlyDictionary<AppItem, string> Match(IReadOnlyList<AppItem> items)
    {
        var products = read().Where(p => !p.Hidden).ToList();
        var matches = new Dictionary<AppItem, string>();
        foreach (var item in items)
        {
            var key = item.Id[(item.Id.LastIndexOf('\\') + 1)..];
            var fits = products.Where(p => p.Code.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (fits.Count == 0 && !item.Id.Contains('\\'))
            {
                fits = [.. products.Where(p => p.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && p.Version == item.InstalledVersion)];
            }

            if (fits.Count == 1 && ProductCode().IsMatch(fits[0].Code))
            {
                matches[item] = fits[0].Code;
            }
        }

        return matches;
    }

    public async Task RemoveAsync(IReadOnlyDictionary<AppItem, string> items, Action<UpdateReport> report)
    {
        foreach (var item in items.Keys)
        {
            report(new UpdateReport(item, UpdateStage.Running));
        }

        // Full paths, because this runs as administrator. The codes were checked to be nothing but GUIDs.
        var msiexec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
        var commands = string.Join(" & ", items.Values.Select(code => $"start /wait {msiexec} /x {code} /qn /norestart"));
        var exit = items.Count == 1
            ? await launcher.RunAsync(msiexec, ["/x", items.Values.Single(), "/qn", "/norestart"], elevate: true, hidden: true).ConfigureAwait(false)
            : await launcher.RunAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/d", "/s", "/c", commands], elevate: true, hidden: true).ConfigureAwait(false);
        log.Info($"msiexec /x {string.Join(' ', items.Values)}: exit {exit?.ToString(CultureInfo.InvariantCulture) ?? "declined"}");

        var left = read().Select(p => p.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, code) in items)
        {
            report(exit is null ? new UpdateReport(item, UpdateStage.Skipped, "Administrator permission was declined, so nothing was changed.")
                : left.Contains(code) ? new UpdateReport(item, UpdateStage.Failed, "Windows Installer could not remove it. Close the program, then try again.")
                : exit is 3010 or 1641 ? new UpdateReport(item, UpdateStage.SucceededNeedsRestart, "Restart your PC to finish.")
                : new UpdateReport(item, UpdateStage.Succeeded));
        }
    }

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}\z")]
    private static partial Regex ProductCode();

    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<MachineProduct> Read()
    {
        var products = new List<MachineProduct>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var list = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var code in list?.GetSubKeyNames() ?? [])
            {
                using var entry = list!.OpenSubKey(code);
                if (entry?.GetValue("WindowsInstaller") is 1 && entry.GetValue("DisplayName") is string name)
                {
                    products.Add(new MachineProduct(code, name.Trim(), entry.GetValue("DisplayVersion") as string ?? string.Empty, entry.GetValue("SystemComponent") is 1));
                }
            }
        }

        return products;
    }
}
