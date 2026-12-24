using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppUpdater.Core.Engine;
using AppUpdater.Core.Models;

namespace AppUpdater.App.Cli;

public sealed record CliItem(string Source, string Id, string Name, string Installed, string? Available, string Status, string Kind, string? Caution, string? Note, IReadOnlyList<PackageChange>? Packages);

public sealed record CliSource(string Id, string Name, int Installed, int Updates, string? Message, string? Error);

public sealed record CliScan(DateTimeOffset FinishedAt, IReadOnlyList<CliSource> Sources, IReadOnlyList<CliItem> Items);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CliScan))]
internal sealed partial class CliJsonContext : JsonSerializerContext;

/// <summary>
/// The same scan and update without a window: "scan", "update". Exit codes: 0 done, 1 something failed, 2 wrong usage.
/// </summary>
public static class CliApp
{
    private const string Help = """
        App Updater finds outdated programs and updates them from official sources.

        Usage:
          app-updater                      open the window
          app-updater scan [--json]        list updates; with --json, everything installed
          app-updater update <id> [<id>]   update these programs
          app-updater update --all         update everything the window would select
          app-updater --version

        Options:
          --demo    use sample programs; nothing on this computer is read or changed
        """;

    public static bool IsCommand(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0] is "scan" or "update" or "help" or "--help" or "-h" or "--version";

    public static string Version =>
        typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

    public static async Task<int> RunAsync(IReadOnlyList<string> args, Func<bool, UpdateEngine> createEngine, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var command = args[0];
        var flags = args.Skip(1).Where(a => a.StartsWith('-')).ToHashSet(StringComparer.Ordinal);
        var ids = args.Skip(1).Where(a => !a.StartsWith('-')).ToList();
        switch (command)
        {
            case "--version":
                await output.WriteLineAsync(Version);
                return 0;
            case "help" or "--help" or "-h":
                await output.WriteLineAsync(Help);
                return 0;
        }

        string[] allowed = command == "scan" ? ["--demo", "--json"] : ["--demo", "--all"];
        if (flags.Except(allowed).FirstOrDefault() is { } unknown)
        {
            return await UsageAsync(error, $"Unknown option {unknown}.");
        }

        if (command == "scan" && ids.Count > 0)
        {
            return await UsageAsync(error, "scan doesn't take a program id.");
        }

        if (command == "update" && (ids.Count > 0) == flags.Contains("--all"))
        {
            return await UsageAsync(error, "Name the programs to update, or use --all.");
        }

        var engine = createEngine(flags.Contains("--demo"));
        if (engine.Sources.Count == 0)
        {
            await error.WriteLineAsync("No supported package manager was found on this computer.");
            return 1;
        }

        var scan = await engine.ScanAsync(null, ct);
        return command == "scan"
            ? await ScanAsync(scan, flags.Contains("--json"), output, error)
            : await UpdateAsync(engine, scan, ids, output, error, ct);
    }

    private static async Task<int> UsageAsync(TextWriter error, string message)
    {
        await error.WriteLineAsync($"{message}\n\n{Help}");
        return 2;
    }

    private static async Task<int> ScanAsync(ScanResult scan, bool json, TextWriter output, TextWriter error)
    {
        if (json)
        {
            var model = new CliScan(
                scan.FinishedAt,
                [.. scan.Sources.Select(s => new CliSource(s.Id, s.Name, s.Installed, s.Updates, s.Message, s.Error))],
                [.. scan.Items.Select(i => new CliItem(i.SourceId, i.Id, i.Name, i.InstalledVersion, i.AvailableVersion, Camel(i.Status), Camel(i.Kind),
                    i.Caution == UpdateCaution.None ? null : Camel(i.Caution), i.Note, i.Packages.Count == 0 ? null : i.Packages))]);
            await output.WriteLineAsync(JsonSerializer.Serialize(model, CliJsonContext.Default.CliScan));
        }
        else
        {
            var updates = scan.Updates.ToList();
            if (updates.Count > 0)
            {
                string[][] rows = [["Name", "Id", "Installed", "Available", "Source"],
                    .. updates.Select(u => new[] { u.Name, u.Id, u.InstalledVersion.Length == 0 ? (u.Kind == AppKind.System ? "" : "unknown") : u.InstalledVersion, u.AvailableVersion ?? "", u.SourceName })];
                var widths = Enumerable.Range(0, 5).Select(c => rows.Max(r => r[c].Length)).ToArray();
                foreach (var row in rows)
                {
                    await output.WriteLineAsync(string.Join("  ", row.Select((cell, c) => cell.PadRight(widths[c]))).TrimEnd());
                }

                await output.WriteLineAsync();
            }

            var current = scan.Items.Count(i => i.Status == AppStatus.UpToDate);
            var unchecked_ = scan.Items.Count(i => i.Status == AppStatus.NotChecked);
            await output.WriteLineAsync($"{updates.Count} to update, {current} up to date, {unchecked_} not covered by an official catalog.");
        }

        return await ReportSourcesAsync(scan, error);
    }

    private static async Task<int> ReportSourcesAsync(ScanResult scan, TextWriter error)
    {
        foreach (var source in scan.Sources.Where(s => s.Error is not null || s.Message is not null))
        {
            await error.WriteLineAsync($"{source.Name}: {source.Error ?? source.Message}");
        }

        return scan.Sources.Any(s => s.Error is not null) ? 1 : 0;
    }

    private static async Task<int> UpdateAsync(UpdateEngine engine, ScanResult scan, List<string> ids, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var sourcesExit = await ReportSourcesAsync(scan, error);
        var updates = scan.Updates.ToList();
        List<AppItem> chosen;
        if (ids.Count == 0)
        {
            chosen = [.. updates.Where(u => u.Caution == UpdateCaution.None)];
        }
        else
        {
            bool Matches(AppItem i, string id) => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || i.Key.Equals(id, StringComparison.OrdinalIgnoreCase);
            var missing = ids.Where(id => !scan.Items.Any(i => Matches(i, id))).ToList();
            if (missing.Count > 0)
            {
                await error.WriteLineAsync($"Not found: {string.Join(", ", missing)}. Run \"app-updater scan\" to see the ids.");
                return 1;
            }

            chosen = [.. updates.Where(u => ids.Any(id => Matches(u, id)))];
        }

        if (chosen.Count == 0)
        {
            await output.WriteLineAsync("Nothing to update.");
            return sourcesExit;
        }

        var failed = false;
        var gate = new Lock();
        await engine.UpdateAsync(chosen, r =>
        {
            lock (gate)
            {
                failed |= r.Stage is UpdateStage.Failed or UpdateStage.Skipped;
                var state = r.Stage switch
                {
                    UpdateStage.Running => "updating",
                    UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart => "updated",
                    UpdateStage.Skipped => "skipped",
                    _ => "failed",
                };
                output.WriteLine($"{r.Item.Name}: {state}{(r.Message is null ? "" : $". {r.Message}")}");
            }
        }, ct);
        return failed ? 1 : sourcesExit;
    }

    private static string Camel<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>A windowed program starts without a console; this borrows the terminal it was started from.</summary>
    public static void AttachConsole()
    {
        if (OperatingSystem.IsWindows() && GetStdHandle(-11) is 0 or -1)
        {
            AttachConsole(-1);
        }
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);
}
