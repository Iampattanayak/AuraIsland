using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Native.Audio;
using AuraIsland.Native.Hotkeys;
using AuraIsland.Rendering;
using SkiaSharp;

namespace AuraIsland.Modules.Audio;

/// <summary>
/// Per-App CoreAudio Volume Mixer inside the expanded island with draggable SkiaSharp sliders
/// and 1-click mute toggles per application.
/// </summary>
public sealed class AudioMixerModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly CoreAudioSessionService _audioService;
    private readonly Dictionary<int, SKImage?> _iconCache = [];
    private readonly List<SessionRowHitBox> _rowHitBoxes = [];

    private IReadOnlyList<AudioSessionInfo> _sessions = [];
    private IDisposable? _sessionsSub;
    private int _scrollOffset;
    private string? _draggingSessionId;
    private SKRect _draggingSliderRect;

    private sealed record SessionRowHitBox(string SessionId, SKRect RowRect, SKRect SliderRect, SKRect MuteButtonRect);

    public AudioMixerModule(IEventBus eventBus, CoreAudioSessionService audioService)
    {
        _eventBus = eventBus;
        _audioService = audioService;
    }

    public string Id => "audio-mixer";
    public string ModuleId => Id;
    public string DisplayName => "Mixer";
    public int Priority => 70;
    public bool HasActiveContent => _sessions.Count > 0;
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _sessionsSub = _eventBus.Subscribe<AudioSessionsChangedEvent>(evt => _sessions = evt.Sessions);
        RefreshSessions();
        return Task.CompletedTask;
    }

    public void RefreshSessions()
    {
        _sessions = _audioService.GetActiveSessions();
        var activePids = _sessions.Select(s => s.ProcessId).ToHashSet();
        foreach (int stalePid in _iconCache.Keys.Where(pid => !activePids.Contains(pid)).ToList())
        {
            _iconCache[stalePid]?.Dispose();
            _iconCache.Remove(stalePid);
        }
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.Expanded
        ? new PillTarget(500, 232, 28, 0.99)
        : null;

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
        _draggingSessionId = null;
        if (newState == IslandState.Expanded)
        {
            RefreshSessions();
        }
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: true, RequestExpand: true);
        }

        float x = (float)localX;
        float y = (float)localY;

        foreach (SessionRowHitBox row in _rowHitBoxes)
        {
            if (row.MuteButtonRect.Contains(x, y))
            {
                _audioService.ToggleSessionMute(row.SessionId);
                RefreshSessions();
                return new ModuleInteractionResult(Handled: true);
            }

            var sliderHit = row.SliderRect;
            sliderHit.Inflate(4f, 8f);
            if (sliderHit.Contains(x, y))
            {
                _draggingSessionId = row.SessionId;
                _draggingSliderRect = row.SliderRect;
                float ratio = Math.Clamp((x - row.SliderRect.Left) / Math.Max(1f, row.SliderRect.Width), 0f, 1f);
                _audioService.SetSessionVolume(row.SessionId, ratio);
                RefreshSessions();
                return new ModuleInteractionResult(Handled: true);
            }
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (string.IsNullOrEmpty(_draggingSessionId) || state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
        }

        if (!GlobalHotkeyManager.IsLeftMouseButtonDown())
        {
            _draggingSessionId = null;
            return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
        }

        float ratio = Math.Clamp(((float)localX - _draggingSliderRect.Left) / Math.Max(1f, _draggingSliderRect.Width), 0f, 1f);
        _audioService.SetSessionVolume(_draggingSessionId, ratio);
        RefreshSessions();
        return new ModuleInteractionResult(Handled: true);
    }

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state)
    {
        if (state != IslandState.Expanded)
        {
            _audioService.AdjustMasterVolume(delta > 0 ? 0.04f : -0.04f);
            return new ModuleInteractionResult(Handled: true);
        }

        float x = (float)localX;
        float y = (float)localY;
        foreach (SessionRowHitBox row in _rowHitBoxes)
        {
            if (row.RowRect.Contains(x, y))
            {
                AudioSessionInfo? target = _sessions.FirstOrDefault(s => s.SessionId == row.SessionId);
                if (target is not null)
                {
                    float nextVol = Math.Clamp(target.Volume + (delta > 0 ? 0.05f : -0.05f), 0f, 1f);
                    _audioService.SetSessionVolume(row.SessionId, nextVol);
                    RefreshSessions();
                    return new ModuleInteractionResult(Handled: true);
                }
            }
        }

        if (_sessions.Count > 4)
        {
            _scrollOffset = Math.Clamp(_scrollOffset + (delta < 0 ? 1 : -1), 0, _sessions.Count - 4);
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
    }

    public void RenderContent(IslandRenderContext context)
    {
        if (context.State != IslandState.Expanded)
        {
            return;
        }

        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette p = context.Palette;
        _rowHitBoxes.Clear();

        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 8f;

        using SKPaint headerPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13.5f, p.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint subPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, p.SecondaryText, SKFontStyleWeight.Medium);
        using SKPaint namePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12f, p.PrimaryText, SKFontStyleWeight.SemiBold);
        using SKPaint pctPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, p.SecondaryText, SKFontStyleWeight.Medium);

        context.BeginStaggerLayer(0, 3);
        string masterText = $"Master  {(_audioService.IsMasterMuted ? "Muted" : $"{(int)Math.Round(_audioService.MasterVolume * 100f)}%")}";
        float mw = subPaint.MeasureText(masterText);
        SkiaTextHelper.DrawTextCenteredY(canvas, "Volume Mixer", rect.Left + 18f, contentTop + 10f, headerPaint);
        SkiaTextHelper.DrawTextCenteredY(canvas, masterText, rect.Right - 18f - mw, contentTop + 10f, subPaint);
        context.EndStaggerLayer();

        if (_sessions.Count == 0)
        {
            context.BeginStaggerLayer(1, 3);
            canvas.DrawText("No active audio streams detected", rect.Left + 18f, rect.MidY + 14f, subPaint);
            context.EndStaggerLayer();
            return;
        }

        const int maxRows = 4;
        int start = Math.Clamp(_scrollOffset, 0, Math.Max(0, _sessions.Count - maxRows));
        int count = Math.Min(maxRows, _sessions.Count - start);

        float rowTop = contentTop + 26f;
        float rowHeight = 36f;

        for (int idx = 0; idx < count; idx++)
        {
            context.BeginStaggerLayer(Math.Min(idx + 1, 2), 3);
            AudioSessionInfo session = _sessions[start + idx];
            float y = rowTop + (idx * rowHeight);
            var localRowRect = new SKRect(14f, y - rect.Top, rect.Width - 14f, (y + rowHeight - 4f) - rect.Top);

            var iconRect = new SKRect(rect.Left + 18f, y + 4f, rect.Left + 40f, y + 26f);
            DrawSessionIcon(canvas, iconRect, session, p.Accent);

            float nameLeft = iconRect.Right + 10f;
            string name = SkiaTextHelper.TruncateText(session.DisplayName, namePaint, 130f);
            canvas.DrawText(name, nameLeft, y + 19f, namePaint);

            float sliderLeft = rect.Left + 188f;
            float sliderRight = rect.Right - 102f;
            float sliderMidY = y + 15f;
            var sliderRectAbs = new SKRect(sliderLeft, sliderMidY - 3f, sliderRight, sliderMidY + 3f);
            var sliderRectLocal = new SKRect(sliderLeft - rect.Left, sliderMidY - 3f - rect.Top, sliderRight - rect.Left, sliderMidY + 3f - rect.Top);

            using var trackBg = new SKPaint { IsAntialias = true, Color = p.TrackBackground };
            canvas.DrawRoundRect(sliderRectAbs, 3f, 3f, trackBg);

            float fillRatio = session.IsMuted ? 0f : session.Volume;
            float thumbX = sliderLeft + (sliderRectAbs.Width * fillRatio);
            var fillAbs = new SKRect(sliderLeft, sliderRectAbs.Top, Math.Max(sliderLeft + 4f, thumbX), sliderRectAbs.Bottom);
            using var fillPaint = new SKPaint
            {
                IsAntialias = true,
                Color = session.IsMuted ? new SKColor(120, 128, 145) : p.Accent
            };
            canvas.DrawRoundRect(fillAbs, 3f, 3f, fillPaint);

            using var thumbPaint = new SKPaint { IsAntialias = true, Color = p.IsLight ? p.PrimaryText : SKColors.White };
            canvas.DrawCircle(thumbX, sliderMidY, 5.5f, thumbPaint);

            string pctText = session.IsMuted ? "MUTE" : $"{(int)Math.Round(session.Volume * 100f)}%";
            canvas.DrawText(pctText, sliderRight + 10f, y + 19f, pctPaint);

            float muteSize = 24f;
            var muteAbs = new SKRect(rect.Right - 18f - muteSize, y + 3f, rect.Right - 18f, y + 3f + muteSize);
            var muteLocal = new SKRect(muteAbs.Left - rect.Left, muteAbs.Top - rect.Top, muteAbs.Right - rect.Left, muteAbs.Bottom - rect.Top);
            bool pushedMute = context.PushButtonPress(muteAbs);
            using var muteBg = new SKPaint
            {
                IsAntialias = true,
                Color = session.IsMuted ? new SKColor(239, 68, 68, 42) : p.ButtonBackground
            };
            canvas.DrawRoundRect(muteAbs, 7f, 7f, muteBg);

            SKColor speakerColor = session.IsMuted ? new SKColor(248, 113, 113) : p.PrimaryText;
            SkiaIconHelper.DrawSpeakerGlyph(canvas, muteAbs.MidX, muteAbs.MidY, session.IsMuted, speakerColor);
            context.PopButtonPress(pushedMute);

            _rowHitBoxes.Add(new SessionRowHitBox(session.SessionId, localRowRect, sliderRectLocal, muteLocal));
            context.EndStaggerLayer();
        }
    }

    private void DrawSessionIcon(SKCanvas canvas, SKRect rect, AudioSessionInfo session, SKColor accent)
    {
        if (!_iconCache.TryGetValue(session.ProcessId, out SKImage? img) && session.IconBytes is { Length: > 0 })
        {
            img = SKImage.FromEncodedData(session.IconBytes);
            _iconCache[session.ProcessId] = img;
        }

        if (img is not null)
        {
            using var imgPaint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
            canvas.DrawImage(img, rect, imgPaint);
            return;
        }

        using var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(accent.Red, accent.Green, accent.Blue, 180)
        };
        canvas.DrawRoundRect(rect, 6f, 6f, bgPaint);

        string initial = string.IsNullOrEmpty(session.DisplayName) ? "A" : session.DisplayName[..1].ToUpperInvariant();
        using SKPaint letter = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, SKColors.White, SKFontStyleWeight.Bold);
        float w = letter.MeasureText(initial);
        canvas.DrawText(initial, rect.MidX - (w * 0.5f), rect.MidY + 4f, letter);
    }

    public void Dispose()
    {
        _sessionsSub?.Dispose();
        foreach (SKImage? img in _iconCache.Values)
        {
            img?.Dispose();
        }
        _iconCache.Clear();
    }
}
