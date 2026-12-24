namespace AppUltimator.Core.Sources.Linux;

/// <summary>
/// The programs in the applications menu. A package that owns one of these files is shown as an app
/// under the name people know; every other package is a system package.
/// </summary>
internal static class DesktopEntries
{
    public const string Folder = "/usr/share/applications";

    /// <summary>File path to display name, for entries the menu shows.</summary>
    public static IReadOnlyDictionary<string, string> Read(string folder = Folder)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(folder))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*.desktop").Order(StringComparer.Ordinal))
        {
            try
            {
                if (ParseName(File.ReadLines(file)) is { } name)
                {
                    result[file] = name;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A broken link or a private file: its package is listed with the system packages.
            }
        }

        return result;
    }

    internal static string? ParseName(IEnumerable<string> lines)
    {
        string? name = null;
        var inEntry = false;
        foreach (var line in lines.Select(l => l.Trim()))
        {
            if (line.StartsWith('['))
            {
                if (inEntry)
                {
                    break;
                }

                inEntry = line == "[Desktop Entry]";
            }
            else if (inEntry && line.Split('=', 2, StringSplitOptions.TrimEntries) is [var key, var value])
            {
                if (key is "NoDisplay" or "Hidden" && value == "true")
                {
                    return null;
                }

                if (key == "Type" && value != "Application")
                {
                    return null;
                }

                if (key == "Name" && value.Length > 0)
                {
                    name = value;
                }
            }
        }

        return name;
    }
}
