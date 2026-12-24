using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using AppUltimator.Core.Engine;
using AppUltimator.Core.Models;

namespace AppUltimator.App.Cli;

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
        App Ultimator installs programs and keeps them up to date, from official sources.

        Usage:
          app-ultimator                      open the window
          app-ultimator scan [--json]        list updates; with --json, everything installed
          app-ultimator update <id> [<id>]   update these programs
          app-ultimator update --all         update everything the window would select
          app-ultimator search <text>        look for programs to install
          app-ultimator install <id> [<id>]  install these programs, one after another
          app-ultimator uninstall <id> [<id>] --yes [--clean]
                                           remove these programs; with --clean, also move
                                           what they leave behind to the Recycle Bin or Trash
          app-ultimator --version

        Options:
          --setup   let install set up Chocolatey when an app needs it
          --demo    use sample programs; nothing on this computer is read or changed
        """;

    public static bool IsCommand(IReadOnlyList<string> args) =>
        args.Count > 0 && args[0] is "scan" or "update" or "search" or "install" or "uninstall" or "help" or "--help" or "-h" or "--version";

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

        string[] allowed = command switch
        {
            "scan" => ["--demo", "--json"],
            "update" => ["--demo", "--all"],
            "install" => ["--demo", "--setup"],
            "uninstall" => ["--demo", "--yes", "--clean"],
            _ => ["--demo"],
        };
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

        if (command is "search" or "install" or "uninstall" && ids.Count == 0)
        {
            return await UsageAsync(error, command == "search" ? "Say what to look for." : $"Name the programs to {command}.");
        }

        var engine = createEngine(flags.Contains("--demo"));
        if (engine.Sources.Count == 0)
        {
            await error.WriteLineAsync("No supported package manager was found on this computer.");
            return 1;
        }

        switch (command)
        {
            case "search":
                return await SearchAsync(engine, string.Join(' ', ids), output, error, ct);
            case "install":
                return await InstallAsync(engine, ids, flags.Contains("--setup"), output, error, ct);
        }

        var scan = await engine.ScanAsync(null, ct);
        if (command == "uninstall")
        {
            return await UninstallAsync(engine, scan, ids, flags.Contains("--yes"), flags.Contains("--clean"), output, error, ct);
        }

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
                await WriteTableAsync(output, [["Name", "Id", "Installed", "Available", "Source"],
                    .. updates.Select(u => new[] { u.Name, u.Id, u.InstalledVersion.Length == 0 ? (u.Kind == AppKind.System ? "" : "unknown") : u.InstalledVersion, u.AvailableVersion ?? "", u.SourceName })]);
                await output.WriteLineAsync();
            }

            var current = scan.Items.Count(i => i.Status == AppStatus.UpToDate);
            var unchecked_ = scan.Items.Count(i => i.Status == AppStatus.NotChecked);
            await output.WriteLineAsync($"{updates.Count} to update, {current} up to date, {unchecked_} not covered by an official catalog.");
        }

        return await ReportSourcesAsync(scan, error);
    }

    private static async Task WriteTableAsync(TextWriter output, string[][] rows)
    {
        var widths = Enumerable.Range(0, rows[0].Length).Select(c => rows.Max(r => r[c].Length)).ToArray();
        foreach (var row in rows)
        {
            await output.WriteLineAsync(string.Join("  ", row.Select((cell, c) => cell.PadRight(widths[c]))).TrimEnd());
        }
    }

    private static async Task<int> SearchAsync(UpdateEngine engine, string text, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var (items, errors) = await engine.SearchAsync(text, ct);
        if (engine.CanSearchMore && items.Count < 5)
        {
            var more = await engine.SearchMoreAsync(text, items, ct);
            (items, errors) = (more.Items, more.Items.Count > 0 ? errors : [.. errors, .. more.Errors]);
        }

        foreach (var message in errors)
        {
            await error.WriteLineAsync(message);
        }

        if (items.Count > 0)
        {
            await WriteTableAsync(output, [["Name", "Id", "Version", "Source"], .. items.Select(i => new[] { i.Name, i.Id, i.AvailableVersion ?? "", i.SourceName })]);
        }
        else
        {
            await output.WriteLineAsync($"Nothing found for \"{text}\".");
        }

        return errors.Count > 0 ? 1 : 0;
    }

    private static async Task<int> InstallAsync(UpdateEngine engine, List<string> ids, bool setup, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var chosen = new List<AppItem>();
        foreach (var id in ids)
        {
            // "apt:vlc" picks one source when several have the same id.
            var text = engine.Sources.Any(s => id.StartsWith($"{s.Id}:", StringComparison.OrdinalIgnoreCase)) ? id[(id.IndexOf(':') + 1)..] : id;
            var name = text[(text.LastIndexOf('/') + 1)..];
            List<AppItem> Matching(IReadOnlyList<AppItem> found) => [.. found.Where(i => Matches(i, id) || (i.SourceId != "github" && i.Id.EndsWith($"/{id}", StringComparison.OrdinalIgnoreCase)))];
            var (items, _) = await engine.SearchAsync(name, ct);
            var matches = Matching(items);
            if (matches.Count == 0 && engine.CanSearchMore && text.Contains('/'))
            {
                matches = Matching((await engine.SearchMoreAsync(name, [], ct)).Items);
            }

            if (matches.Count != 1)
            {
                await error.WriteLineAsync(matches.Count == 0
                    ? $"Not found: {id}. Run \"app-ultimator search\" to see the ids."
                    : $"Several sources have {id}. Choose one: {string.Join(", ", matches.Select(m => m.Key))}");
                return 1;
            }

            chosen.Add(matches[0]);
        }

        if (!setup && engine.SetupFor(chosen) is { } tool)
        {
            await error.WriteLineAsync($"{tool} isn't on this computer yet. Add --setup to set it up and go on.");
            return 1;
        }

        return await RunAsync((report, stop) => engine.InstallAsync([.. chosen.DistinctBy(c => c.Key)], report, stop), "installing", "installed", output, ct) ? 0 : 1;
    }

    private static async Task<int> UninstallAsync(UpdateEngine engine, ScanResult scan, List<string> ids, bool yes, bool clean, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var chosen = new List<AppItem>();
        foreach (var id in ids)
        {
            var matches = scan.Items.Where(i => Matches(i, id)).ToList();
            if (matches.Count != 1 || !engine.CanRemove(matches[0]))
            {
                await error.WriteLineAsync(matches.Count switch
                {
                    0 => $"Not found: {id}. Run \"app-ultimator scan --json\" to see the ids.",
                    1 => $"{matches[0].Name} can't be uninstalled from here, because your system or App Ultimator needs it.",
                    _ => $"{id} is installed more than once: {string.Join(", ", matches.Select(m => $"{m.Key} {m.InstalledVersion}"))}. Use the window to choose one.",
                });
                return 1;
            }

            chosen.Add(matches[0]);
        }

        chosen = [.. chosen.Distinct()];
        if (!yes)
        {
            await output.WriteLineAsync($"This would uninstall: {string.Join(", ", chosen.Select(c => c.Name))}. Add --yes to do it.");
            return 1;
        }

        var traces = engine.Leftovers?.Trace([.. chosen.Where(c => engine.RemovalWarning(c) is null)]) ?? [];
        var worked = await RunAsync((report, stop) => engine.UninstallAsync(chosen, report, stop), "uninstalling", "uninstalled", output, ct);
        var after = await engine.ScanAsync(null, ct);
        foreach (var item in chosen.Where(c => after.Items.Any(i => i.Key == c.Key && i.InstalledVersion == c.InstalledVersion)))
        {
            worked = false;
            await error.WriteLineAsync($"{item.Name} is still on this computer.");
        }

        if (engine.Leftovers is { } finder && after.Sources.All(s => s.Error is null))
        {
            var found = finder.Find([.. traces.Where(t => !after.Items.Any(i => i.Key == t.Item.Key && i.InstalledVersion == t.Item.InstalledVersion))], after.Items);
            var kept = clean && found.Count > 0 ? await finder.RemoveAsync(found) : found;
            foreach (var item in found)
            {
                await output.WriteLineAsync(kept.Contains(item) ? $"Left behind: {item.Path}" : $"Moved to the bin: {item.Path}");
            }

            worked &= !clean || kept.Count == 0;
        }

        return worked ? 0 : 1;
    }

    private static bool Matches(AppItem i, string id) => i.Id.Equals(id, StringComparison.OrdinalIgnoreCase) || i.Key.Equals(id, StringComparison.OrdinalIgnoreCase);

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
            var missing = ids.Where(id => !scan.Items.Any(i => Matches(i, id))).ToList();
            if (missing.Count > 0)
            {
                await error.WriteLineAsync($"Not found: {string.Join(", ", missing)}. Run \"app-ultimator scan\" to see the ids.");
                return 1;
            }

            chosen = [.. updates.Where(u => ids.Any(id => Matches(u, id)))];
        }

        if (chosen.Count == 0)
        {
            await output.WriteLineAsync("Nothing to update.");
            return sourcesExit;
        }

        return await RunAsync((report, stop) => engine.UpdateAsync(chosen, report, stop), "updating", "updated", output, ct) ? sourcesExit : 1;
    }

    /// <summary>Prints each report. True when nothing failed or was left out.</summary>
    private static async Task<bool> RunAsync(Func<Action<UpdateReport>, CancellationToken, Task> work, string doing, string done, TextWriter output, CancellationToken ct)
    {
        var failed = false;
        var gate = new Lock();
        await work(r =>
        {
            lock (gate)
            {
                failed |= r.Stage is UpdateStage.Failed or UpdateStage.Skipped;
                var state = r.Stage switch
                {
                    UpdateStage.Running => doing,
                    UpdateStage.Succeeded or UpdateStage.SucceededNeedsRestart => done,
                    UpdateStage.Skipped => "skipped",
                    _ => "failed",
                };
                output.WriteLine($"{r.Item.Name}: {state}{(r.Message is null ? "" : $". {r.Message}")}");
            }
        }, ct);
        return !failed;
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
