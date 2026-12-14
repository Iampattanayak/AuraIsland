using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using AuraIsland.Core.Events;

namespace AuraIsland.Services.Updates;

public sealed record ReleaseUpdateInfo(
    string TagName,
    Version ParsedVersion,
    string ReleaseUrl,
    string? PortableExeUrl);

/// <summary>
/// Queries GitHub Releases API (releases/latest) once on startup to notify users
/// when a newer SemVer release is available. Opt-out via Settings.
/// </summary>
public sealed class UpdateCheckerService : IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly HttpClient _http;

    public UpdateCheckerService(IEventBus eventBus)
    {
        _eventBus = eventBus;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AuraIsland-Updater/1.0");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static Version CurrentAppVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version is { } v && v.Major >= 1
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build))
            : new Version(1, 0, 0);

    public async Task CheckForUpdatesOnceAsync(string repoSlug, Version? currentVersion = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(repoSlug) || !repoSlug.Contains('/'))
        {
            return;
        }

        try
        {
            string url = $"https://api.github.com/repos/{repoSlug.Trim()}/releases/latest";
            using HttpResponseMessage resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return;
            }

            string json = await resp.Content.ReadAsStringAsync(ct);
            Version current = currentVersion ?? CurrentAppVersion;
            if (TryEvaluateLatestReleaseJson(json, current, out ReleaseUpdateInfo? update) && update is not null)
            {
                _eventBus.Publish(new UpdateAvailableEvent(
                    update.TagName,
                    update.ReleaseUrl,
                    update.PortableExeUrl,
                    DateTimeOffset.UtcNow));
            }
        }
        catch
        {
            // Network/rate-limit issues must never disturb startup
        }
    }

    public static bool TryEvaluateLatestReleaseJson(string json, Version currentVersion, out ReleaseUpdateInfo? update)
    {
        update = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (root.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True)
            {
                return false;
            }

            string? tag = root.TryGetProperty("tag_name", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
                ? tagEl.GetString()
                : null;
            string? htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
                ? urlEl.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(htmlUrl) ||
                !TryParseSemVer(tag, out Version? latest) || latest is null)
            {
                return false;
            }

            if (latest <= currentVersion)
            {
                return false;
            }

            string? exeUrl = null;
            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                    string? dl = asset.TryGetProperty("browser_download_url", out JsonElement dEl) ? dEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(name) &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(dl))
                    {
                        exeUrl = dl;
                        break;
                    }
                }
            }

            update = new ReleaseUpdateInfo(tag, latest, htmlUrl, exeUrl);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryParseSemVer(string? tag, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tag))
        {
            return false;
        }

        string clean = tag.Trim().TrimStart('v', 'V');
        int dashIdx = clean.IndexOf('-');
        if (dashIdx >= 0)
        {
            clean = clean[..dashIdx];
        }

        string[] parts = clean.Split('.');
        if (parts.Length < 2)
        {
            return false;
        }

        if (!int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor))
        {
            return false;
        }

        int patch = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;
        version = new Version(major, minor, patch);
        return true;
    }

    public void Dispose() => _http.Dispose();
}
