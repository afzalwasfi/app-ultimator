using System.Text.RegularExpressions;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Windows;

/// <summary>What winget lists beside ordinary programs: parts of Windows, and parts that programs share.</summary>
internal static partial class WindowsParts
{
    /// <summary>Windows, other apps or this app stop working without these, so they are never offered for removal.</summary>
    public static bool IsProtected(AppItem item)
    {
        var id = item.Id.StartsWith("MSIX\\", StringComparison.OrdinalIgnoreCase) ? item.Id[5..] : item.Id;
        return id.Contains(OwnProductCode, StringComparison.OrdinalIgnoreCase) || (SystemId().IsMatch(id) && !Removable().IsMatch(id)) || WindowsUpdate().IsMatch(item.Name);
    }

    /// <summary>Runtimes and hardware software: removable, but something else may rely on them.</summary>
    public static bool IsShared(AppItem item) => SharedId().IsMatch(item.Id) || SharedName().IsMatch(item.Name);

    /// <summary>AppId in installer/AppUltimator.iss.</summary>
    private const string OwnProductCode = "{6C3841F7-919E-4C85-8D3F-4FE0D915D3E1}";

    [GeneratedRegex(@"^(Microsoft\.(AppInstaller|DesktopAppInstaller|Winget\.|WindowsStore|StorePurchaseApp|Services\.Store|VCLibs|UI\.Xaml|NET\.Native|DotNet\.Native|WindowsAppRuntime|WinAppRuntime|SecHealthUI|XboxIdentityProvider|EdgeWebView2|Edge$|MicrosoftEdge|Windows\.)|MicrosoftWindows\.|MicrosoftCorporationII\.WinAppRuntime|Windows\.)", RegexOptions.IgnoreCase)]
    private static partial Regex SystemId();

    [GeneratedRegex(@"^Microsoft\.Windows\.(Photos|DevHome)", RegexOptions.IgnoreCase)]
    private static partial Regex Removable();

    [GeneratedRegex(@"\(KB\d+\)")]
    private static partial Regex WindowsUpdate();

    [GeneratedRegex(@"^Microsoft\.(VCRedist|DotNet|XNARedist|DirectX)", RegexOptions.IgnoreCase)]
    private static partial Regex SharedId();

    [GeneratedRegex(@"Redistributable|\bRuntime\b|\bChipset\b|\bDrivers?\b(?! Ultimator)|Thunderbolt|Touchpad|Graphics Command|Audio$|\.NET (Framework|SDK)", RegexOptions.IgnoreCase)]
    private static partial Regex SharedName();
}
