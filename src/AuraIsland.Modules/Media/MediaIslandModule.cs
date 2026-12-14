using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Native.Hotkeys;
using AuraIsland.Rendering;
using AuraIsland.Services.Lyrics;
using AuraIsland.Services.Media;
using SkiaSharp;

namespace AuraIsland.Modules.Media;

/// <summary>
/// Phase 1 flagship module: SMTC media controller, dominant album glow, synced LRCLIB lyrics,
/// draggable timeline scrubber, HoverPeek quick Play/Pause, and live equalizer bars.
/// </summary>
public sealed class MediaIslandModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly SmtcMediaService _mediaService;
    private readonly LrclibLyricsService _lyricsService;
    private readonly IslandStateMachine _stateMachine;
    private readonly Func<AuraSettings> _getSettings;
    private readonly object _artSync = new();

    private IDisposable? _trackSub;
    private IDisposable? _lyricsSub;

    private MediaTrackInfo _track = MediaTrackInfo.Empty;
    private IReadOnlyList<LyricLine> _lyrics = [];
    private SKImage? _albumArtImage;
    private byte[]? _lastArtBytes;
    private bool _isScrubbing;

    private SKRect _prevButtonRect;
    private SKRect _playPauseButtonRect;
    private SKRect _nextButtonRect;
    private SKRect _hoverPlayPauseRect;
    private SKRect _progressBarRect;
    private SKRect _pillOriginOffset;

    public MediaIslandModule(
        IEventBus eventBus,
        SmtcMediaService mediaService,
        LrclibLyricsService lyricsService,
        IslandStateMachine stateMachine,
        Func<AuraSettings> getSettings)
    {
        _eventBus = eventBus;
        _mediaService = mediaService;
        _lyricsService = lyricsService;
        _stateMachine = stateMachine;
        _getSettings = getSettings;
    }

    public string Id => "media";
    public string ModuleId => Id;
    public string DisplayName => "Media";
    public int Priority => 100;
    public bool HasActiveContent => _track.HasMedia;
    public bool IsEnabled { get; set; } = true;

    public MediaTrackInfo CurrentTrack => _track;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _trackSub = _eventBus.Subscribe<MediaTrackChangedEvent>(OnMediaTrackChanged);
        _lyricsSub = _eventBus.Subscribe<LyricsUpdatedEvent>(OnLyricsUpdated);
        return Task.CompletedTask;
    }

    private void OnMediaTrackChanged(MediaTrackChangedEvent evt)
    {
        _track = evt.Track;

        lock (_artSync)
        {
            if (!ReferenceEquals(_lastArtBytes, evt.Track.ThumbnailBytes))
            {
                _lastArtBytes = evt.Track.ThumbnailBytes;
                _albumArtImage?.Dispose();
                _albumArtImage = evt.Track.ThumbnailBytes is { Length: > 0 } bytes
                    ? SKImage.FromEncodedData(bytes)
                    : null;
            }
        }

        if (_track.HasMedia && _getSettings().EnableSyncedLyrics)
        {
            _ = _lyricsService.LoadLyricsForTrackAsync(_track);
        }
        else if (!_track.HasMedia)
        {
            _lyrics = [];
        }

        if (evt.IsNewTrack && _track.HasMedia && _getSettings().EnableLiveActivityOnTrackChange)
        {
            _stateMachine.TriggerLiveActivity(Id, TimeSpan.FromSeconds(3.5));
        }
    }

    private void OnLyricsUpdated(LyricsUpdatedEvent evt)
    {
        if (string.Equals(evt.TrackKey, _track.TrackKey, StringComparison.Ordinal))
        {
            _lyrics = evt.Lines;
        }
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state switch
    {
        IslandState.Idle => new PillTarget(244, 36, 18, 0.97),
        IslandState.HoverPeek => new PillTarget(312, 46, 23, 0.99),
        IslandState.LiveActivity => new PillTarget(380, 68, 24, 0.99),
        IslandState.Expanded => new PillTarget(500, 206, 28, 0.99),
        _ => null
    };

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
        _isScrubbing = false;
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        float absX = _pillOriginOffset.Left + (float)localX;
        float absY = _pillOriginOffset.Top + (float)localY;

        if (state == IslandState.HoverPeek && _hoverPlayPauseRect.Contains(absX, absY))
        {
            _ = _mediaService.TogglePlayPauseAsync();
            return new ModuleInteractionResult(Handled: true);
        }

        if (state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: true, RequestExpand: true);
        }

        if (_playPauseButtonRect.Contains(absX, absY))
        {
            _ = _mediaService.TogglePlayPauseAsync();
            return new ModuleInteractionResult(Handled: true);
        }

        if (_prevButtonRect.Contains(absX, absY))
        {
            _ = _mediaService.PreviousAsync();
            return new ModuleInteractionResult(Handled: true);
        }

        if (_nextButtonRect.Contains(absX, absY))
        {
            _ = _mediaService.NextAsync();
            return new ModuleInteractionResult(Handled: true);
        }

        var seekHitZone = _progressBarRect;
        seekHitZone.Inflate(4f, 10f);
        if (_track.Duration > TimeSpan.Zero && seekHitZone.Contains(absX, absY))
        {
            _isScrubbing = true;
            SeekToAbsoluteX(absX);
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (!_isScrubbing || state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
        }

        if (!GlobalHotkeyManager.IsLeftMouseButtonDown())
        {
            _isScrubbing = false;
            return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
        }

        float absX = _pillOriginOffset.Left + (float)localX;
        SeekToAbsoluteX(absX);
        return new ModuleInteractionResult(Handled: true);
    }

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    private void SeekToAbsoluteX(float absX)
    {
        if (_track.Duration <= TimeSpan.Zero)
        {
            return;
        }

        double ratio = Math.Clamp((absX - _progressBarRect.Left) / Math.Max(1f, _progressBarRect.Width), 0.0, 1.0);
        TimeSpan seekTarget = TimeSpan.FromTicks((long)(_track.Duration.Ticks * ratio));
        _ = _mediaService.SeekAsync(seekTarget);
    }

    public void RenderContent(IslandRenderContext context)
    {
        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        _pillOriginOffset = rect;
        ThemePalette p = context.Palette;

        switch (context.State)
        {
            case IslandState.Idle:
                RenderIdle(canvas, rect, context, p);
                break;
            case IslandState.HoverPeek:
                RenderHoverPeek(canvas, rect, context, p);
                break;
            case IslandState.LiveActivity:
                RenderLiveActivity(canvas, rect, context, p);
                break;
            case IslandState.Expanded:
                RenderExpanded(canvas, rect, context, p);
                break;
        }
    }

    private void RenderIdle(SKCanvas canvas, SKRect rect, IslandRenderContext context, ThemePalette p)
    {
        float artSize = rect.Height - 10f;
        float leftBase = rect.Left + 8f + context.LeftBadgeInset;
        var artRect = new SKRect(leftBase, rect.Top + 5f, leftBase + artSize, rect.Top + 5f + artSize);
        DrawAlbumArt(canvas, artRect, 7f, context.AccentColor);

        using SKPaint titlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, p.PrimaryText, SKFontStyleWeight.SemiBold);
        float textLeft = artRect.Right + 8f;
        float eqRight = rect.Right - 12f - context.RightBadgeInset;
        float eqLeft = eqRight - 24f;
        float textMaxW = Math.Max(40f, eqLeft - textLeft - 8f);
        SkiaTextHelper.DrawTextCenteredY(canvas, SkiaTextHelper.TruncateText(_track.Title, titlePaint, textMaxW), textLeft, rect.MidY, titlePaint);

        var eqBounds = new SKRect(eqLeft, rect.MidY - 8f, eqRight, rect.MidY + 8f);
        AudioVisualizerRenderer.DrawCompactBars(canvas, eqBounds, context.SpectrumBands, context.AccentColor);
    }

    private void RenderHoverPeek(SKCanvas canvas, SKRect rect, IslandRenderContext context, ThemePalette p)
    {
        float artSize = rect.Height - 12f;
        float leftBase = rect.Left + 9f + context.LeftBadgeInset;
        var artRect = new SKRect(leftBase, rect.Top + 6f, leftBase + artSize, rect.Top + 6f + artSize);
        DrawAlbumArt(canvas, artRect, 8f, context.AccentColor);

        float rightBoundary = rect.Right - 14f - context.RightBadgeInset;
        float eqRight = rightBoundary - 32f;
        var eqBounds = new SKRect(eqRight - 26f, rect.MidY - 9f, eqRight, rect.MidY + 9f);
        AudioVisualizerRenderer.DrawCompactBars(canvas, eqBounds, context.SpectrumBands, context.AccentColor);

        // Quick Play/Pause button right in HoverPeek
        _hoverPlayPauseRect = new SKRect(rightBoundary - 24f, rect.MidY - 12f, rightBoundary, rect.MidY + 12f);
        bool pushedHover = context.PushButtonPress(_hoverPlayPauseRect);
        using var hoverBg = new SKPaint { IsAntialias = true, Color = p.ButtonBackground };
        canvas.DrawCircle(_hoverPlayPauseRect.MidX, _hoverPlayPauseRect.MidY, 12f, hoverBg);
        if (_track.PlaybackState == MediaPlaybackState.Playing)
        {
            DrawPauseIcon(canvas, _hoverPlayPauseRect.MidX, _hoverPlayPauseRect.MidY, p.PrimaryText, 0.72f);
        }
        else
        {
            DrawPlayIcon(canvas, _hoverPlayPauseRect.MidX, _hoverPlayPauseRect.MidY, p.PrimaryText, 0.72f);
        }
        context.PopButtonPress(pushedHover);

        float textLeft = artRect.Right + 10f;
        float textMaxW = Math.Max(60f, eqBounds.Left - textLeft - 8f);

        using SKPaint titlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12f, p.PrimaryText, SKFontStyleWeight.SemiBold);
        using SKPaint artistPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, p.SecondaryText);

        canvas.DrawText(SkiaTextHelper.TruncateText(_track.Title, titlePaint, textMaxW), textLeft, rect.MidY - 1f, titlePaint);
        canvas.DrawText(SkiaTextHelper.TruncateText(_track.Artist, artistPaint, textMaxW), textLeft, rect.MidY + 12f, artistPaint);
    }

    private void RenderLiveActivity(SKCanvas canvas, SKRect rect, IslandRenderContext context, ThemePalette p)
    {
        float artSize = 44f;
        var artRect = new SKRect(rect.Left + 14f, rect.MidY - artSize / 2f, rect.Left + 14f + artSize, rect.MidY + artSize / 2f);
        DrawAlbumArt(canvas, artRect, 10f, context.AccentColor);

        float textLeft = artRect.Right + 12f;
        float textMaxW = Math.Max(80f, rect.Width - artSize - 88f);

        using SKPaint badgePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 9.5f, p.Accent, SKFontStyleWeight.Bold);
        using SKPaint titlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13.5f, p.PrimaryText, SKFontStyleWeight.SemiBold);
        using SKPaint artistPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, p.SecondaryText);

        canvas.DrawText("NOW PLAYING", textLeft, rect.Top + 18f, badgePaint);
        canvas.DrawText(SkiaTextHelper.TruncateText(_track.Title, titlePaint, textMaxW), textLeft, rect.Top + 36f, titlePaint);
        canvas.DrawText(SkiaTextHelper.TruncateText(_track.Artist, artistPaint, textMaxW), textLeft, rect.Top + 52f, artistPaint);

        var eqBounds = new SKRect(rect.Right - 46f, rect.MidY - 10f, rect.Right - 16f, rect.MidY + 10f);
        AudioVisualizerRenderer.DrawCompactBars(canvas, eqBounds, context.SpectrumBands, context.AccentColor);
    }

    private void RenderExpanded(SKCanvas canvas, SKRect rect, IslandRenderContext context, ThemePalette p)
    {
        float pad = 20f;
        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 10f;
        float artSize = 64f;
        var artRect = new SKRect(rect.Left + pad, contentTop, rect.Left + pad + artSize, contentTop + artSize);

        float infoLeft = artRect.Right + 14f;
        float infoMaxW = Math.Max(100f, rect.Right - infoLeft - 62f);

        var brightAccent = new SKColor(
            (byte)Math.Min(255, context.AccentColor.R + (p.IsLight ? 0 : 40)),
            (byte)Math.Min(255, context.AccentColor.G + (p.IsLight ? 0 : 40)),
            (byte)Math.Min(255, context.AccentColor.B + (p.IsLight ? 0 : 40)));

        using SKPaint titlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 15.5f, p.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint artistPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12.5f, p.SecondaryText, SKFontStyleWeight.Medium);
        using SKPaint accentPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12f, brightAccent, SKFontStyleWeight.SemiBold);
        using SKPaint timePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, p.SecondaryText, SKFontStyleWeight.Medium);

        // Layer 0: Album art + track title/artist + equalizer
        context.BeginStaggerLayer(0, 3);
        DrawAlbumArt(canvas, artRect, 14f, context.AccentColor);
        canvas.DrawText(SkiaTextHelper.TruncateText(_track.Title, titlePaint, infoMaxW), infoLeft, contentTop + 20f, titlePaint);
        string sub = string.IsNullOrWhiteSpace(_track.AlbumTitle)
            ? _track.Artist
            : $"{_track.Artist} — {_track.AlbumTitle}";
        canvas.DrawText(SkiaTextHelper.TruncateText(sub, artistPaint, infoMaxW), infoLeft, contentTop + 39f, artistPaint);
        var eqBounds = new SKRect(rect.Right - 48f, contentTop + 8f, rect.Right - 20f, contentTop + 30f);
        AudioVisualizerRenderer.DrawCompactBars(canvas, eqBounds, context.SpectrumBands, context.AccentColor);
        context.EndStaggerLayer();

        // Layer 1: Synced lyrics + draggable timeline scrubber
        context.BeginStaggerLayer(1, 3);
        TimeSpan currentPos = _track.EstimateCurrentPosition(DateTimeOffset.UtcNow);
        LyricLine? activeLyric = LrclibLyricsService.GetActiveLine(_lyrics, currentPos);
        string lyricText = activeLyric?.Text ?? (_track.PlaybackState == MediaPlaybackState.Playing ? "Playing" : "Paused");
        canvas.DrawText(SkiaTextHelper.TruncateText(lyricText, accentPaint, infoMaxW + 24f), infoLeft, contentTop + 60f, accentPaint);

        float barLeft = rect.Left + pad;
        float barRight = rect.Right - pad;
        float barY = contentTop + 80f;
        _progressBarRect = new SKRect(barLeft, barY - 2.5f, barRight, barY + 2.5f);

        using var trackBgPaint = new SKPaint { IsAntialias = true, Color = p.TrackBackground };
        canvas.DrawRoundRect(_progressBarRect, 2.5f, 2.5f, trackBgPaint);

        double progress = _track.Duration > TimeSpan.Zero
            ? Math.Clamp(currentPos.TotalSeconds / _track.Duration.TotalSeconds, 0.0, 1.0)
            : 0.0;
        float knobX = barLeft + (float)((barRight - barLeft) * progress);
        var fillRect = new SKRect(barLeft, barY - 2.5f, Math.Max(barLeft + 3f, knobX), barY + 2.5f);
        using var trackFillPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(context.AccentColor.R, context.AccentColor.G, context.AccentColor.B, 240)
        };
        canvas.DrawRoundRect(fillRect, 2.5f, 2.5f, trackFillPaint);
        canvas.DrawCircle(knobX, barY, 4.5f, trackFillPaint);

        string posText = FormatTime(currentPos);
        string durText = FormatTime(_track.Duration);
        canvas.DrawText(posText, barLeft, barY + 16f, timePaint);
        float durW = timePaint.MeasureText(durText);
        canvas.DrawText(durText, barRight - durW, barY + 16f, timePaint);
        context.EndStaggerLayer();

        // Layer 2: Transport controls with 0.95x tactile button press
        context.BeginStaggerLayer(2, 3);
        float controlsY = contentTop + 118f;
        float centerX = rect.MidX;

        _prevButtonRect = new SKRect(centerX - 72f, controlsY - 16f, centerX - 36f, controlsY + 16f);
        _playPauseButtonRect = new SKRect(centerX - 20f, controlsY - 18f, centerX + 20f, controlsY + 18f);
        _nextButtonRect = new SKRect(centerX + 36f, controlsY - 16f, centerX + 72f, controlsY + 16f);

        bool pPrev = context.PushButtonPress(_prevButtonRect);
        DrawPreviousIcon(canvas, _prevButtonRect.MidX, _prevButtonRect.MidY, p.PrimaryText);
        context.PopButtonPress(pPrev);

        bool pPlay = context.PushButtonPress(_playPauseButtonRect);
        using var btnBgPaint = new SKPaint { IsAntialias = true, Color = p.ButtonBackground };
        canvas.DrawCircle(_playPauseButtonRect.MidX, _playPauseButtonRect.MidY, 18f, btnBgPaint);
        if (_track.PlaybackState == MediaPlaybackState.Playing)
        {
            DrawPauseIcon(canvas, _playPauseButtonRect.MidX, _playPauseButtonRect.MidY, p.PrimaryText);
        }
        else
        {
            DrawPlayIcon(canvas, _playPauseButtonRect.MidX, _playPauseButtonRect.MidY, p.PrimaryText);
        }
        context.PopButtonPress(pPlay);

        bool pNext = context.PushButtonPress(_nextButtonRect);
        DrawNextIcon(canvas, _nextButtonRect.MidX, _nextButtonRect.MidY, p.PrimaryText);
        context.PopButtonPress(pNext);
        context.EndStaggerLayer();
    }

    private void DrawAlbumArt(SKCanvas canvas, SKRect rect, float radius, RgbColor accent)
    {
        using var clip = new SKPath();
        clip.AddRoundRect(rect, radius, radius);
        canvas.Save();
        canvas.ClipPath(clip, SKClipOperation.Intersect, antialias: true);

        lock (_artSync)
        {
            if (_albumArtImage is not null)
            {
                using var imgPaint = new SKPaint
                {
                    IsAntialias = true,
                    FilterQuality = SKFilterQuality.High
                };
                canvas.DrawImage(_albumArtImage, rect, imgPaint);
            }
            else
            {
                using var fallbackPaint = new SKPaint
                {
                    IsAntialias = true,
                    Color = new SKColor(accent.R, accent.G, accent.B, 180)
                };
                canvas.DrawRect(rect, fallbackPaint);
            }
        }

        canvas.Restore();

        using var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(255, 255, 255, 28),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.8f
        };
        canvas.DrawRoundRect(rect, radius, radius, borderPaint);
    }

    private static void DrawPlayIcon(SKCanvas canvas, float cx, float cy, SKColor color, float scale = 1f)
    {
        using var path = new SKPath();
        path.MoveTo(cx - 4f * scale, cy - 7f * scale);
        path.LineTo(cx + 7f * scale, cy);
        path.LineTo(cx - 4f * scale, cy + 7f * scale);
        path.Close();
        using var paint = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
        canvas.DrawPath(path, paint);
    }

    private static void DrawPauseIcon(SKCanvas canvas, float cx, float cy, SKColor color, float scale = 1f)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
        canvas.DrawRoundRect(new SKRect(cx - 5.5f * scale, cy - 6.5f * scale, cx - 1.8f * scale, cy + 6.5f * scale), 1.5f, 1.5f, paint);
        canvas.DrawRoundRect(new SKRect(cx + 1.8f * scale, cy - 6.5f * scale, cx + 5.5f * scale, cy + 6.5f * scale), 1.5f, 1.5f, paint);
    }

    private static void DrawPreviousIcon(SKCanvas canvas, float cx, float cy, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
        canvas.DrawRect(new SKRect(cx - 6.5f, cy - 5.5f, cx - 4.5f, cy + 5.5f), paint);
        using var path = new SKPath();
        path.MoveTo(cx + 5.5f, cy - 5.5f);
        path.LineTo(cx - 3.5f, cy);
        path.LineTo(cx + 5.5f, cy + 5.5f);
        path.Close();
        canvas.DrawPath(path, paint);
    }

    private static void DrawNextIcon(SKCanvas canvas, float cx, float cy, SKColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
        canvas.DrawRect(new SKRect(cx + 4.5f, cy - 5.5f, cx + 6.5f, cy + 5.5f), paint);
        using var path = new SKPath();
        path.MoveTo(cx - 5.5f, cy - 5.5f);
        path.LineTo(cx + 3.5f, cy);
        path.LineTo(cx - 5.5f, cy + 5.5f);
        path.Close();
        canvas.DrawPath(path, paint);
    }

    private static string FormatTime(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    public void Dispose()
    {
        _trackSub?.Dispose();
        _lyricsSub?.Dispose();
        lock (_artSync)
        {
            _albumArtImage?.Dispose();
            _albumArtImage = null;
        }
    }
}
