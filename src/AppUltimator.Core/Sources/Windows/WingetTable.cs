using System.Globalization;
using System.Text;

namespace AppUltimator.Core.Sources.Windows;

internal sealed record WingetRow(string Name, string Id, string Version, string? Available, string? Source);

/// <summary>
/// Reads the tables winget prints. winget has no machine-readable output for these commands, and its
/// headers and messages are translated, so tables are found by their dashed rule and cut by column
/// position, never by the words in them. Positions are screen cells: East Asian characters take two.
/// </summary>
internal static class WingetTable
{
    /// <summary>Takes the second half of a wide character, so string index equals screen column.</summary>
    private const char Filler = '\0';

    /// <summary>
    /// All tables in the output, in order. <c>winget upgrade</c> prints a second one for packages that
    /// must be named explicitly.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<WingetRow>> Parse(string? output)
    {
        var lines = (output ?? string.Empty).Split('\n').Select(CleanLine).ToArray();
        var tables = new List<IReadOnlyList<WingetRow>>();
        for (var i = 1; i < lines.Length; i++)
        {
            if (!IsRule(lines[i]) || i + 1 >= lines.Length)
            {
                continue;
            }

            var columns = Columns(lines[i - 1], lines[(i + 1)..]);
            if (columns.Count < 3)
            {
                continue;
            }

            var cells = new List<string[]>();
            for (var r = i + 1; r < lines.Length && FitsColumns(lines[r], columns); r++)
            {
                cells.Add(Cut(lines[r], columns));
            }

            tables.Add(ToRows(cells, columns.Count));
        }

        return tables;
    }

    /// <summary>Progress spinners redraw a line with carriage returns and backspaces; only the last drawing counts.</summary>
    private static string CleanLine(string raw)
    {
        var line = raw.TrimEnd('\r', ' ');
        line = line[(line.LastIndexOfAny(['\r', '\b']) + 1)..].TrimStart('\uFEFF');

        var cells = new StringBuilder(line.Length);
        foreach (var rune in line.EnumerateRunes())
        {
            cells.Append(rune.ToString());
            // A character outside the BMP already takes two chars, which matches its two cells.
            if (rune.IsBmp && IsWide(rune.Value))
            {
                cells.Append(Filler);
            }
        }

        return cells.ToString();
    }

    private static bool IsRule(string line) => line.Length >= 10 && line.All(c => c == '-');

    /// <summary>
    /// Where each column starts. A gap of two spaces in the header is always a boundary. A single space may
    /// be inside a translated header such as "Version installée", so it counts only when every row has a gap
    /// there too and some row has a value that starts there.
    /// </summary>
    private static List<int> Columns(string header, IEnumerable<string> below)
    {
        var certain = new List<int> { 0 };
        var possible = new List<int>();
        for (var i = 1; i < header.Length; i++)
        {
            if (header[i] is not (' ' or Filler) && header[i - 1] == ' ')
            {
                (i >= 2 && header[i - 2] == ' ' ? certain : possible).Add(i);
            }
        }

        var rows = below.TakeWhile(l => l.Length > certain[Math.Min(2, certain.Count - 1)] && certain.Skip(1).All(c => GapBefore(l, c))).ToList();
        return [.. certain
            .Concat(possible.Where(c => rows.All(r => GapBefore(r, c)) && rows.Any(r => c < r.Length && r[c] != ' ')))
            .Order()];
    }

    private static bool GapBefore(string line, int column) => column - 1 >= line.Length || line[column - 1] == ' ';

    /// <summary>False for the messages under a table, which ends it.</summary>
    private static bool FitsColumns(string line, List<int> columns) =>
        line.Length > columns[2]
        && line[0] != ' '
        && line[columns[1]] != ' '
        && columns.Skip(1).All(c => GapBefore(line, c));

    private static string[] Cut(string line, List<int> columns)
    {
        var cells = new string[columns.Count];
        for (var c = 0; c < columns.Count; c++)
        {
            var start = Math.Min(columns[c], line.Length);
            var end = c + 1 < columns.Count ? Math.Min(columns[c + 1], line.Length) : line.Length;
            cells[c] = line[start..end].Replace(Filler.ToString(), string.Empty, StringComparison.Ordinal).Trim();
        }

        return cells;
    }

    private static List<WingetRow> ToRows(List<string[]> cells, int columns)
    {
        // Name, Id, Version, then Available and Source. winget leaves out a column with no values,
        // so a single extra column is told apart by what is in it.
        var lastIsSource = columns >= 5
            || (columns == 4 && cells.All(c => c[3] is "" or "winget" or "msstore" or "winget-font"));
        return [.. cells.Select(c => new WingetRow(
            c[0],
            c[1],
            c[2],
            columns >= 5 || (columns == 4 && !lastIsSource) ? NullIfEmpty(c[3]) : null,
            lastIsSource ? NullIfEmpty(c[columns - 1]) : null))];
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private static bool IsWide(int c) =>
        c is (>= 0x1100 and <= 0x115F) or (>= 0x2E80 and <= 0x303E) or (>= 0x3041 and <= 0xA4CF)
            or (>= 0xAC00 and <= 0xD7A3) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFE30 and <= 0xFE6F)
            or (>= 0xFF00 and <= 0xFF60) or (>= 0xFFE0 and <= 0xFFE6);

    /// <summary>winget shortens a value that doesn't fit with an ellipsis; such an id can't be used.</summary>
    public static bool IsTruncated(string id) => id.EndsWith('…');

    public static bool IsUnknownVersion(string version) =>
        version.Length == 0 || !version.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.DecimalDigitNumber);
}
