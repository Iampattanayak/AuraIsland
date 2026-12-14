using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AuraIsland.Services.Media;

/// <summary>
/// Watches Windows Global System Media Transport Controls (SMTC) for Spotify, Chrome, Edge,
/// Apple Music, VLC, and other media players, and provides non-focus-stealing playback commands.
/// </summary>
public sealed class SmtcMediaService : IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private GlobalSystemMediaTransportControlsSession? _activeSession;
    private MediaTrackInfo _currentTrack = MediaTrackInfo.Empty;
    private string? _lastThumbnailKey;
    private byte[]? _lastThumbnailBytes;
    private RgbColor _lastDominantColor = RgbColor.DefaultAccent;
    private bool _disposed;

    public SmtcMediaService(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    public MediaTrackInfo CurrentTrack => _currentTrack;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (_sessionManager is null || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            _sessionManager.CurrentSessionChanged += OnSessionsUpdated;
            _sessionManager.SessionsChanged += OnSessionsUpdated;

            AttachToBestSession();
            await RefreshActiveSessionAsync();
        }
        catch
        {
            // SMTC may be unavailable in restricted headless environments; fail gracefully.
        }
    }

    /// <summary>
    /// Re-binds SMTC session manager and active media session after system sleep/wake.
    /// </summary>
    public async Task RebindAsync(CancellationToken cancellationToken = default)
    {
        DetachActiveSession();
        if (_sessionManager is not null)
        {
            _sessionManager.CurrentSessionChanged -= OnSessionsUpdated;
            _sessionManager.SessionsChanged -= OnSessionsUpdated;
            _sessionManager = null;
        }

        _lastThumbnailKey = null;
        await InitializeAsync(cancellationToken);
    }

    public async Task TogglePlayPauseAsync()
    {
        GlobalSystemMediaTransportControlsSession? session = _activeSession;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TryTogglePlayPauseAsync();
        }
        catch
        {
            // Ignore transient WinRT COM errors
        }
    }

    public async Task NextAsync()
    {
        GlobalSystemMediaTransportControlsSession? session = _activeSession;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipNextAsync();
        }
        catch
        {
        }
    }

    public async Task PreviousAsync()
    {
        GlobalSystemMediaTransportControlsSession? session = _activeSession;
        if (session is null)
        {
            return;
        }

        try
        {
            await session.TrySkipPreviousAsync();
        }
        catch
        {
        }
    }

    public async Task SeekAsync(TimeSpan position)
    {
        GlobalSystemMediaTransportControlsSession? session = _activeSession;
        if (session is null)
        {
            return;
        }

        try
        {
            long ticks = Math.Max(0, position.Ticks);
            await session.TryChangePlaybackPositionAsync(ticks);
        }
        catch
        {
        }
    }

    private void OnSessionsUpdated(GlobalSystemMediaTransportControlsSessionManager sender, object args)
    {
        AttachToBestSession();
        _ = RefreshActiveSessionAsync();
    }

    private void AttachToBestSession()
    {
        if (_sessionManager is null)
        {
            return;
        }

        GlobalSystemMediaTransportControlsSession? best = SelectPreferredSession(_sessionManager);
        if (ReferenceEquals(best, _activeSession))
        {
            return;
        }

        DetachActiveSession();
        _activeSession = best;

        if (_activeSession is not null)
        {
            _activeSession.MediaPropertiesChanged += OnSessionDataChanged;
            _activeSession.PlaybackInfoChanged += OnSessionDataChanged;
            _activeSession.TimelinePropertiesChanged += OnSessionDataChanged;
        }
    }

    private static GlobalSystemMediaTransportControlsSession? SelectPreferredSession(
        GlobalSystemMediaTransportControlsSessionManager manager)
    {
        try
        {
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
            if (sessions.Count == 0)
            {
                return manager.GetCurrentSession();
            }

            // Prefer any actively playing session first
            foreach (var session in sessions)
            {
                if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    return session;
                }
            }

            return manager.GetCurrentSession() ?? sessions[0];
        }
        catch
        {
            return null;
        }
    }

    private void OnSessionDataChanged(GlobalSystemMediaTransportControlsSession sender, object args)
    {
        _ = RefreshActiveSessionAsync();
    }

    private async Task RefreshActiveSessionAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _refreshLock.WaitAsync();
        try
        {
            GlobalSystemMediaTransportControlsSession? session = _activeSession;
            if (session is null)
            {
                if (_currentTrack.HasMedia)
                {
                    _currentTrack = MediaTrackInfo.Empty;
                    _eventBus.Publish(new MediaTrackChangedEvent(_currentTrack, false, DateTimeOffset.UtcNow));
                }
                return;
            }

            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            try
            {
                props = await session.TryGetMediaPropertiesAsync();
            }
            catch
            {
                // Media properties may be transiently unavailable during track transitions
            }

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            string title = props?.Title ?? string.Empty;
            string artist = props?.Artist ?? string.Empty;
            string album = props?.AlbumTitle ?? string.Empty;
            string sourceApp = session.SourceAppUserModelId ?? string.Empty;

            MediaPlaybackState state = playback?.PlaybackStatus switch
            {
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => MediaPlaybackState.Playing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => MediaPlaybackState.Paused,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => MediaPlaybackState.Changing,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => MediaPlaybackState.Opened,
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => MediaPlaybackState.Closed,
                _ => MediaPlaybackState.Stopped
            };

            TimeSpan duration = timeline is not null && timeline.EndTime > timeline.StartTime
                ? timeline.EndTime - timeline.StartTime
                : TimeSpan.Zero;
            TimeSpan position = timeline is not null && timeline.Position >= timeline.StartTime
                ? timeline.Position - timeline.StartTime
                : TimeSpan.Zero;

            string thumbKey = $"{sourceApp}|{artist}|{title}|{album}";
            byte[]? thumbBytes = _lastThumbnailBytes;
            RgbColor accent = _lastDominantColor;

            if (!string.Equals(thumbKey, _lastThumbnailKey, StringComparison.Ordinal) || thumbBytes is null)
            {
                byte[]? rawThumb = await ReadThumbnailBytesAsync(props?.Thumbnail);
                (thumbBytes, accent) = AlbumArtColorExtractor.ProcessArtwork(rawThumb, AlbumArtColorExtractor.MaxCachedArtworkDimension);
                _lastThumbnailKey = thumbKey;
                _lastThumbnailBytes = thumbBytes;
                _lastDominantColor = accent;
            }

            bool isNewTrack = !string.Equals(_currentTrack.TrackKey, $"{artist.Trim().ToLowerInvariant()}::{title.Trim().ToLowerInvariant()}", StringComparison.Ordinal)
                              && !string.IsNullOrWhiteSpace(title);

            DateTimeOffset updatedAt = timeline?.LastUpdatedTime is { } lut && lut != default
                ? lut
                : DateTimeOffset.UtcNow;

            _currentTrack = new MediaTrackInfo(
                sourceApp,
                title,
                artist,
                album,
                state,
                position,
                duration,
                thumbBytes,
                accent,
                updatedAt);

            _eventBus.Publish(new MediaTrackChangedEvent(_currentTrack, isNewTrack, DateTimeOffset.UtcNow));
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static async Task<byte[]?> ReadThumbnailBytesAsync(IRandomAccessStreamReference? thumbnailRef)
    {
        if (thumbnailRef is null)
        {
            return null;
        }

        try
        {
            using IRandomAccessStreamWithContentType stream = await thumbnailRef.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > 8 * 1024 * 1024)
            {
                return null;
            }

            using var reader = new DataReader(stream.GetInputStreamAt(0));
            uint size = (uint)stream.Size;
            await reader.LoadAsync(size);
            byte[] bytes = new byte[size];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    private void DetachActiveSession()
    {
        if (_activeSession is null)
        {
            return;
        }

        _activeSession.MediaPropertiesChanged -= OnSessionDataChanged;
        _activeSession.PlaybackInfoChanged -= OnSessionDataChanged;
        _activeSession.TimelinePropertiesChanged -= OnSessionDataChanged;
        _activeSession = null;
    }

    public void Dispose()
    {
        _disposed = true;
        DetachActiveSession();
        if (_sessionManager is not null)
        {
            _sessionManager.CurrentSessionChanged -= OnSessionsUpdated;
            _sessionManager.SessionsChanged -= OnSessionsUpdated;
        }
        _refreshLock.Dispose();
    }
}
