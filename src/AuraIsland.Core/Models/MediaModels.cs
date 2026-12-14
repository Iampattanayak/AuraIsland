namespace AuraIsland.Core.Models;

public enum MediaPlaybackState
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5
}

public sealed record LyricLine(TimeSpan Timestamp, string Text);

public sealed record RgbColor(byte R, byte G, byte B)
{
    public static RgbColor DefaultAccent => new(99, 102, 241); // Indigo aura fallback

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";
}

public sealed record MediaTrackInfo(
    string SourceAppId,
    string Title,
    string Artist,
    string AlbumTitle,
    MediaPlaybackState PlaybackState,
    TimeSpan Position,
    TimeSpan Duration,
    byte[]? ThumbnailBytes,
    RgbColor DominantColor,
    DateTimeOffset PositionUpdatedAt)
{
    public string TrackKey => $"{Artist.Trim().ToLowerInvariant()}::{Title.Trim().ToLowerInvariant()}";

    public bool HasMedia => !string.IsNullOrWhiteSpace(Title);

    /// <summary>
    /// Estimates real-time playback position accounting for elapsed wall-clock time when playing.
    /// </summary>
    public TimeSpan EstimateCurrentPosition(DateTimeOffset now)
    {
        if (PlaybackState != MediaPlaybackState.Playing || Duration <= TimeSpan.Zero)
        {
            return Position;
        }

        TimeSpan elapsed = now - PositionUpdatedAt;
        if (elapsed <= TimeSpan.Zero)
        {
            return Position;
        }

        TimeSpan estimated = Position + elapsed;
        return estimated > Duration ? Duration : estimated;
    }

    public static MediaTrackInfo Empty { get; } = new(
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        MediaPlaybackState.Stopped,
        TimeSpan.Zero,
        TimeSpan.Zero,
        null,
        RgbColor.DefaultAccent,
        DateTimeOffset.UtcNow);
}
