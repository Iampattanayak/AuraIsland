using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.Lyrics;

/// <summary>
/// Asynchronously fetches synced .lrc karaoke lyrics from lrclib.net with local disk caching
/// under %APPDATA%\AuraIsland\lyrics_cache.
/// </summary>
public sealed partial class LrclibLyricsService : IDisposable
{
    private static readonly Regex LrcTimestampRegex = LrcLineRegexGenerated();

    private readonly IEventBus _eventBus;
    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    private string? _activeTrackKey;
    private IReadOnlyList<LyricLine> _activeLyrics = [];

    public LrclibLyricsService(IEventBus eventBus, string? appDataRoot = null)
    {
        _eventBus = eventBus;
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("AuraIsland/1.0 (+https://github.com/aura-island)");

        string root = appDataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AuraIsland");
        _cacheDirectory = Path.Combine(root, "lyrics_cache");
        Directory.CreateDirectory(_cacheDirectory);
    }

    public IReadOnlyList<LyricLine> ActiveLyrics => _activeLyrics;

    public async Task LoadLyricsForTrackAsync(MediaTrackInfo track, CancellationToken cancellationToken = default)
    {
        if (!track.HasMedia)
        {
            _activeTrackKey = null;
            _activeLyrics = [];
            return;
        }

        string trackKey = track.TrackKey;
        if (string.Equals(trackKey, _activeTrackKey, StringComparison.Ordinal))
        {
            return;
        }

        await _fetchLock.WaitAsync(cancellationToken);
        try
        {
            if (string.Equals(trackKey, _activeTrackKey, StringComparison.Ordinal))
            {
                return;
            }

            _activeTrackKey = trackKey;
            _activeLyrics = [];

            string cacheFile = Path.Combine(_cacheDirectory, $"{ComputeHash(trackKey)}.lrc");
            if (File.Exists(cacheFile))
            {
                string cachedLrc = await File.ReadAllTextAsync(cacheFile, cancellationToken);
                IReadOnlyList<LyricLine> parsedCached = ParseLrc(cachedLrc);
                _activeLyrics = parsedCached;
                _eventBus.Publish(new LyricsUpdatedEvent(trackKey, parsedCached, DateTimeOffset.UtcNow));
                return;
            }

            string? syncedLrc = await FetchFromLrclibAsync(track, cancellationToken);
            if (!string.IsNullOrWhiteSpace(syncedLrc))
            {
                await File.WriteAllTextAsync(cacheFile, syncedLrc, cancellationToken);
                IReadOnlyList<LyricLine> parsed = ParseLrc(syncedLrc);
                _activeLyrics = parsed;
                _eventBus.Publish(new LyricsUpdatedEvent(trackKey, parsed, DateTimeOffset.UtcNow));
            }
            else
            {
                _eventBus.Publish(new LyricsUpdatedEvent(trackKey, [], DateTimeOffset.UtcNow));
            }
        }
        catch
        {
            // Network errors should never disrupt media UI
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    public static LyricLine? GetActiveLine(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        int low = 0;
        int high = lines.Count - 1;
        int match = -1;

        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            if (lines[mid].Timestamp <= position)
            {
                match = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return match >= 0 ? lines[match] : null;
    }

    public static IReadOnlyList<LyricLine> ParseLrc(string lrcContent)
    {
        if (string.IsNullOrWhiteSpace(lrcContent))
        {
            return [];
        }

        var result = new List<LyricLine>();
        string[] rawLines = lrcContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (string raw in rawLines)
        {
            MatchCollection matches = LrcTimestampRegex.Matches(raw);
            if (matches.Count == 0)
            {
                continue;
            }

            int lastEnd = matches[^1].Index + matches[^1].Length;
            string text = raw[lastEnd..].Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Groups[1].Value, out int minutes) ||
                    !int.TryParse(m.Groups[2].Value, out int seconds))
                {
                    continue;
                }

                int ms = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value.PadRight(3, '0');
                    int.TryParse(frac[..3], out ms);
                }

                var ts = new TimeSpan(0, 0, minutes, seconds, ms);
                result.Add(new LyricLine(ts, text));
            }
        }

        result.Sort((a, b) => a.Timestamp.CompareTo(b.Timestamp));
        return result;
    }

    private async Task<string?> FetchFromLrclibAsync(MediaTrackInfo track, CancellationToken cancellationToken)
    {
        string artist = Uri.EscapeDataString(track.Artist);
        string title = Uri.EscapeDataString(track.Title);
        string album = Uri.EscapeDataString(track.AlbumTitle);
        int durationSec = Math.Max(0, (int)Math.Round(track.Duration.TotalSeconds));

        string url = durationSec > 0
            ? $"https://lrclib.net/api/get?artist_name={artist}&track_name={title}&album_name={album}&duration={durationSec}"
            : $"https://lrclib.net/api/get?artist_name={artist}&track_name={title}";

        using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("syncedLyrics", out JsonElement syncedEl) &&
                syncedEl.ValueKind == JsonValueKind.String)
            {
                return syncedEl.GetString();
            }
        }

        // Fallback search query
        string searchQuery = Uri.EscapeDataString($"{track.Artist} {track.Title}".Trim());
        using HttpResponseMessage searchResp = await _httpClient.GetAsync(
            $"https://lrclib.net/api/search?q={searchQuery}", cancellationToken);
        if (!searchResp.IsSuccessStatusCode)
        {
            return null;
        }

        await using Stream searchStream = await searchResp.Content.ReadAsStreamAsync(cancellationToken);
        using JsonDocument searchDoc = await JsonDocument.ParseAsync(searchStream, cancellationToken: cancellationToken);
        if (searchDoc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement item in searchDoc.RootElement.EnumerateArray())
        {
            if (item.TryGetProperty("syncedLyrics", out JsonElement synced) &&
                synced.ValueKind == JsonValueKind.String)
            {
                string? text = synced.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }

        return null;
    }

    private static string ComputeHash(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash)[..24];
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _fetchLock.Dispose();
    }

    [GeneratedRegex(@"\[(\d{1,3}):(\d{2})(?:\.(\d{1,3}))?\]")]
    private static partial Regex LrcLineRegexGenerated();
}
