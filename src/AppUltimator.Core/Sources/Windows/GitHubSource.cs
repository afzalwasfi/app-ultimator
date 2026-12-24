using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppUltimator.Core.Infrastructure;
using AppUltimator.Core.Models;

namespace AppUltimator.Core.Sources.Windows;

/// <summary>
/// Installers that projects publish on GitHub. No catalog reviews these, so only established projects are
/// listed, a file only runs when it matches the checksum GitHub published, and it carries the same mark a browser puts on downloads.
/// </summary>
public sealed partial class GitHubSource(HttpClient http, IInstallerLauncher launcher, IAppLog log, string downloads) : IUpdateSource, IAppCatalog
{
    public const int FewestStars = 100;

    /// <summary>Each one costs a request, and GitHub allows 60 an hour.</summary>
    private const int MostProjects = 8;

    private readonly ConcurrentDictionary<string, string> _answers = new();

    private const string Api = "https://api.github.com/";

    internal sealed record Asset(string Name, Uri Url, string Sha256);

    public string Id => "github";

    public string Name => "GitHub";

    public bool IsPresent => true;

    /// <summary>Programs installed from here show up in the installed list through winget.</summary>
    public bool CanScan => false;

    public Task<SourceScan> ScanAsync(CancellationToken ct) => Task.FromResult(new SourceScan([]));

    public Task UpdateAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop) => InstallAsync(items, report, stop);

    public Task<IReadOnlyList<AppItem>> PopularAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AppItem>>([]);

    /// <summary>GitHub allows few anonymous requests, and most projects there are code rather than apps.</summary>
    public bool OnRequest => true;

    /// <summary>Lists only projects whose latest release has an installer this app would run.</summary>
    public async Task<IReadOnlyList<AppItem>> SearchAsync(string text, CancellationToken ct)
    {
        // Letters, digits and spaces only: a colon would be read as one of GitHub's search filters.
        var words = NotWord().Replace(text, " ").Trim();
        if (words.Length < 2)
        {
            return [];
        }

        var query = Uri.EscapeDataString($"{words} in:name stars:>={FewestStars} archived:false");
        var projects = ParseRepositories(await GetAsync($"search/repositories?q={query}&per_page={MostProjects}", ct).ConfigureAwait(false));
        SourceException? problem = null;
        var checkedProjects = await Task.WhenAll(projects.Select(async project =>
        {
            try
            {
                var release = await GetAsync($"repos/{project.Id}/releases/latest", ct).ConfigureAwait(false);
                return PickInstaller(release, IsArm) is null ? null : project with { AvailableVersion = Tag(release) };
            }
            catch (NoReleaseException)
            {
                return null;
            }
            catch (SourceException ex)
            {
                problem = ex;
                return null;
            }
        })).ConfigureAwait(false);

        var found = checkedProjects.OfType<AppItem>().ToList();
        return found.Count == 0 && problem is not null ? throw problem : found;
    }

    private static bool IsArm => RuntimeInformation.OSArchitecture == Architecture.Arm64;

    private static string? Tag(string release)
    {
        using var document = JsonDocument.Parse(release);
        return document.RootElement.TryGetProperty("tag_name", out var tag) ? tag.GetString()?.TrimStart('v') : null;
    }

    internal static IReadOnlyList<AppItem> ParseRepositories(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("items").EnumerateArray().Select(r =>
        {
            var full = r.GetProperty("full_name").GetString()!;
            return new AppItem
            {
                SourceId = "github",
                SourceName = "GitHub",
                Id = full,
                Name = r.GetProperty("name").GetString()!,
                Description = $"{full}, {ChocolateySource.Short(r.GetProperty("stargazers_count").GetInt64())} stars",
                Status = AppStatus.NotInstalled,
            };
        }).Where(i => RepositoryId().IsMatch(i.Id))];
    }

    /// <summary>Answers are kept while the app is open, so installing what was found costs no second request.</summary>
    private async Task<string> GetAsync(string path, CancellationToken ct)
    {
        if (_answers.TryGetValue(path, out var known))
        {
            return known;
        }

        using var response = await http.AskAsync(Api + path, Name, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new SourceException($"The limit for searching without an account is reached. Try again {ResetTime(response)}.");
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new NoReleaseException();
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new SourceException($"The website answered with an error ({(int)response.StatusCode}).");
        }

        return _answers[path] = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static string ResetTime(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("x-ratelimit-reset", out var values) || !long.TryParse(values.First(), CultureInfo.InvariantCulture, out var reset))
        {
            return "later";
        }

        var minutes = Math.Max(1, (int)Math.Ceiling((DateTimeOffset.FromUnixTimeSeconds(reset) - DateTimeOffset.UtcNow).TotalMinutes));
        return minutes == 1 ? "in a minute" : $"in {minutes} minutes";
    }

    private sealed class NoReleaseException : Exception;

    /// <summary>The installer for this PC in a release, or null. Portable files, other systems and files without a checksum are left out.</summary>
    internal static Asset? PickInstaller(string json, bool arm)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("assets").EnumerateArray()
            .Select(a => new Asset(
                a.GetProperty("name").GetString()!,
                new Uri(a.GetProperty("browser_download_url").GetString()!),
                a.TryGetProperty("digest", out var d) && d.GetString() is { } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest[7..] : string.Empty))
            .Where(a => a.Sha256.Length == 64)
            .Where(a => a.Url.Scheme == Uri.UriSchemeHttps && a.Url.Host == "github.com" && FileName().IsMatch(a.Name) && !Elsewhere().IsMatch(a.Name))
            .Where(a => a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || (a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && Setup().IsMatch(a.Name)))
            .Where(a => arm || !Arm().IsMatch(a.Name))
            .OrderByDescending(a => arm == Arm().IsMatch(a.Name))
            .ThenByDescending(a => X64().IsMatch(a.Name))
            .ThenByDescending(a => a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
    }

    public async Task InstallAsync(IReadOnlyList<AppItem> items, Action<UpdateReport> report, CancellationToken stop)
    {
        foreach (var item in items)
        {
            if (stop.IsCancellationRequested)
            {
                report(new UpdateReport(item, UpdateStage.Skipped, "Not started."));
                continue;
            }

            report(new UpdateReport(item, UpdateStage.Running));
            string? file = null;
            try
            {
                var release = await GetAsync($"repos/{item.Id}/releases/latest", CancellationToken.None).ConfigureAwait(false);
                var asset = PickInstaller(release, IsArm)
                    ?? throw new SourceException("Its latest release has no Windows installer with a checksum. Open its page to see what it offers.");
                file = await DownloadAsync(asset).ConfigureAwait(false);

                // Opened like a double-click, .msi too, so Windows sees the download mark.
                var code = await launcher.RunAsync(file, [], elevate: false, hidden: false).ConfigureAwait(false);
                log.Info($"{item.Id} {asset.Name}: exit {code?.ToString(CultureInfo.InvariantCulture) ?? "declined"}");
                report(code switch
                {
                    0 => new UpdateReport(item, UpdateStage.Succeeded),
                    1641 or 3010 => new UpdateReport(item, UpdateStage.SucceededNeedsRestart, "Restart your PC to finish."),
                    null or 1602 => new UpdateReport(item, UpdateStage.Skipped, "The installation was cancelled."),
                    _ => new UpdateReport(item, UpdateStage.Failed, $"The installer ended with code {code}. It may have been cancelled."),
                });
            }
            catch (Exception ex) when (ex is SourceException or NoReleaseException or HttpRequestException or IOException or UnauthorizedAccessException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception)
            {
                log.Error($"GitHub {item.Id}", ex);
                report(new UpdateReport(item, UpdateStage.Failed, ex is SourceException ? ex.Message : ex is NoReleaseException ? "This project has no published release." : $"The download or installer failed: {ex.Message}"));
            }
            finally
            {
                TryDelete(file);
            }
        }
    }

    /// <summary>Downloads into a new folder of its own, so nothing already lying there can be loaded by the installer.</summary>
    internal async Task<string> DownloadAsync(Asset asset)
    {
        var folder = Directory.CreateDirectory(Path.Combine(downloads, Guid.NewGuid().ToString("N"))).FullName;
        var file = Path.Combine(folder, asset.Name);
        try
        {
            using (var response = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var target = File.Create(file);
                await response.Content.CopyToAsync(target).ConfigureAwait(false);
            }

            await using (var stream = File.OpenRead(file))
            {
                if (!Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new SourceException("The download didn't match the checksum GitHub published, so it was not run.");
                }
            }

            if (OperatingSystem.IsWindows())
            {
                // The mark a browser writes on downloads.
                await File.WriteAllTextAsync($"{file}:Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={asset.Url}\r\n").ConfigureAwait(false);
            }

            return file;
        }
        catch
        {
            TryDelete(file);
            throw;
        }
    }

    private void TryDelete(string? file)
    {
        try
        {
            if (file is not null)
            {
                Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn($"Could not delete {file}: {ex.Message}");
        }
    }

    public Task<AppDetails?> GetDetailsAsync(AppItem item, CancellationToken ct) =>
        Task.FromResult<AppDetails?>(new AppDetails { Homepage = new Uri($"https://github.com/{item.Id}") });

    [GeneratedRegex(@"[^\p{L}\p{N} ._-]+")]
    private static partial Regex NotWord();

    [GeneratedRegex(@"^[A-Za-z0-9-]+/[A-Za-z0-9._-]+\z")]
    private static partial Regex RepositoryId();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._+()\[\]-]*\z")]
    private static partial Regex FileName();

    [GeneratedRegex("setup|install", RegexOptions.IgnoreCase)]
    private static partial Regex Setup();

    [GeneratedRegex("portable|uninstall|linux|darwin|macos|debug|symbols", RegexOptions.IgnoreCase)]
    private static partial Regex Elsewhere();

    [GeneratedRegex("arm64|aarch64|arm", RegexOptions.IgnoreCase)]
    private static partial Regex Arm();

    [GeneratedRegex("x64|x86_64|amd64|win64|64-?bit", RegexOptions.IgnoreCase)]
    private static partial Regex X64();
}
