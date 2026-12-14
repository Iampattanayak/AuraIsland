using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using AuraIsland.Core.Models;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace AuraIsland.Rendering;

/// <summary>
/// High-performance WPF + SkiaSharp overlay surface with adaptive 0fps-to-120fps tick scheduling,
/// 400ms album color interpolation, staggered expand reveals, and tactile 0.95x button press animation.
/// </summary>
public sealed class IslandSkiaCanvas : SKElement, IDisposable
{
    public const double ColorLerpDurationSeconds = 0.400;
    public const double ExpandRevealDurationSeconds = 0.240;
    public const double ButtonReleaseDurationSeconds = 0.140;

    public sealed record ExpandedTabHitBox(string ModuleId, string Label, SKRect Bounds);

    private readonly LiquidGlassRenderer _backdropRenderer = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private SpringPhysicsEngine? _physics;
    private Func<IslandState>? _getState;
    private Func<AuraSettings>? _getSettings;
    private Func<RgbColor>? _getAccentColor;
    private Func<PrivacyStatusInfo>? _getPrivacy;
    private Func<SystemTelemetrySnapshot>? _getTelemetry;
    private Func<AgentTelemetryState>? _getAgentState;
    private Func<ActiveTimerState?>? _getActiveTimer;
    private Func<ISkiaIslandModuleRenderer?>? _getActiveRenderer;
    private Func<IReadOnlyList<(string Id, string Label)>>? _getExpandedTabs;

    private float[] _spectrumBands = new float[24];
    private bool _hasActiveAudio;
    private bool _isLoopActive;
    private double _lastFrameTimeSeconds;
    private SKRect _currentPillRectHostDip;
    private float _currentScale = 1.0f;
    private float _lastAnchorX;
    private float _lastAnchorY;
    private readonly List<ExpandedTabHitBox> _tabHitBoxesHostDip = [];
    private SKRect? _closeExpandedHitBoxHostDip;

    // 400ms Album-Art Accent Color Lerp
    private RgbColor _lerpStartColor = RgbColor.DefaultAccent;
    private RgbColor _lerpTargetColor = RgbColor.DefaultAccent;
    private RgbColor _currentDisplayColor = RgbColor.DefaultAccent;
    private double _colorLerpStartSec = -1.0;

    // Staggered Expand Reveal
    private IslandState _lastObservedState = IslandState.Idle;
    private string? _lastObservedModuleId;
    private double _expandRevealStartSec = -1.0;

    // Tactile 0.95x Button Press State
    private SKPoint? _pressCanvasPoint;
    private bool _isPointerHeld;
    private double _pressReleaseStartSec = -1.0;
    private float _currentPressScale = 1.0f;

    public IslandSkiaCanvas()
    {
        IgnorePixelScaling = false;
        PaintSurface += OnPaintSurface;
    }

    public SKRect CurrentPillRectDip => _currentPillRectHostDip;
    public float CurrentPillScale => _currentScale;
    public bool IsRenderLoopActive => _isLoopActive;
    public IReadOnlyList<ExpandedTabHitBox> ExpandedTabHitBoxes => _tabHitBoxesHostDip;
    public SKRect? CloseExpandedHitBoxHostDip => _closeExpandedHitBoxHostDip;

    public void Bind(
        SpringPhysicsEngine physics,
        Func<IslandState> getState,
        Func<AuraSettings> getSettings,
        Func<RgbColor> getAccentColor,
        Func<ISkiaIslandModuleRenderer?> getActiveRenderer,
        Func<PrivacyStatusInfo>? getPrivacy = null,
        Func<SystemTelemetrySnapshot>? getTelemetry = null,
        Func<IReadOnlyList<(string Id, string Label)>>? getExpandedTabs = null,
        Func<AgentTelemetryState>? getAgentState = null,
        Func<ActiveTimerState?>? getActiveTimer = null)
    {
        _physics = physics;
        _getState = getState;
        _getSettings = getSettings;
        _getAccentColor = getAccentColor;
        _getActiveRenderer = getActiveRenderer;
        _getPrivacy = getPrivacy;
        _getTelemetry = getTelemetry;
        _getExpandedTabs = getExpandedTabs;
        _getAgentState = getAgentState;
        _getActiveTimer = getActiveTimer;

        RgbColor initial = getAccentColor();
        _lerpStartColor = initial;
        _lerpTargetColor = initial;
        _currentDisplayColor = initial;

        RequestWakeUp();
    }

    public void TriggerButtonPress(double hostX, double hostY)
    {
        float scale = Math.Max(0.5f, _currentScale);
        float canvasX = _lastAnchorX + (((float)hostX - _lastAnchorX) / scale);
        float canvasY = _lastAnchorY + (((float)hostY - _lastAnchorY) / scale);
        _pressCanvasPoint = new SKPoint(canvasX, canvasY);
        _isPointerHeld = true;
        _pressReleaseStartSec = -1.0;
        _currentPressScale = SkiaMicroInteractionHelper.TactilePressedScale;
        RequestWakeUp();
    }

    public void ReleaseButtonPress()
    {
        if (_isPointerHeld)
        {
            _isPointerHeld = false;
            _pressReleaseStartSec = _clock.Elapsed.TotalSeconds;
            RequestWakeUp();
        }
    }

    public void NotifyExpandContentTransition()
    {
        _expandRevealStartSec = _clock.Elapsed.TotalSeconds;
        RequestWakeUp();
    }

    public void UpdateSpectrum(float[] bands, bool hasActiveAudio)
    {
        _spectrumBands = bands;
        _hasActiveAudio = hasActiveAudio;
        if (hasActiveAudio)
        {
            RequestWakeUp();
        }
        else
        {
            InvalidateVisual();
        }
    }

    public void RequestWakeUp()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RequestWakeUp);
            return;
        }

        if (!_isLoopActive)
        {
            _lastFrameTimeSeconds = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnCompositionTargetRendering;
            _isLoopActive = true;
        }

        InvalidateVisual();
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        if (_physics is null)
        {
            StopRenderLoop();
            return;
        }

        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastFrameTimeSeconds, 0.0, 0.05);
        _lastFrameTimeSeconds = now;

        bool springsMoving = _physics.Step(dt);
        bool colorLerping = UpdateColorLerp(now);
        bool expandRevealing = ComputeExpandRevealProgress(now) < 0.999f;
        bool pressAnimating = UpdateButtonPressAnimation(now);

        InvalidateVisual();

        bool privacyPulsing = _getPrivacy?.Invoke().HasAnyActive == true &&
                              (_getSettings?.Invoke().EnablePrivacyDots == true);
        AgentTelemetryStatus agentStatus = _getAgentState?.Invoke().Status ?? AgentTelemetryStatus.Idle;
        bool agentPulsing = agentStatus is AgentTelemetryStatus.Working or AgentTelemetryStatus.PermissionRequired;

        if (!springsMoving &&
            !_hasActiveAudio &&
            !privacyPulsing &&
            !agentPulsing &&
            !colorLerping &&
            !expandRevealing &&
            !pressAnimating)
        {
            StopRenderLoop();
        }
    }

    private bool UpdateColorLerp(double now)
    {
        if (_getAccentColor is null)
        {
            return false;
        }

        RgbColor desired = _getAccentColor();
        if (desired != _lerpTargetColor)
        {
            _lerpStartColor = _currentDisplayColor;
            _lerpTargetColor = desired;
            _colorLerpStartSec = now;
        }

        if (_colorLerpStartSec < 0.0)
        {
            _currentDisplayColor = _lerpTargetColor;
            return false;
        }

        double t = (now - _colorLerpStartSec) / ColorLerpDurationSeconds;
        if (t >= 1.0)
        {
            _currentDisplayColor = _lerpTargetColor;
            _colorLerpStartSec = -1.0;
            return false;
        }

        _currentDisplayColor = LiquidGlassRenderer.LerpColor(_lerpStartColor, _lerpTargetColor, t);
        return true;
    }

    private float ComputeExpandRevealProgress(double now)
    {
        if (_expandRevealStartSec < 0.0)
        {
            return 1f;
        }

        double t = (now - _expandRevealStartSec) / ExpandRevealDurationSeconds;
        if (t >= 1.0)
        {
            _expandRevealStartSec = -1.0;
            return 1f;
        }

        return (float)Math.Clamp(t, 0.0, 1.0);
    }

    private bool UpdateButtonPressAnimation(double now)
    {
        if (_isPointerHeld)
        {
            _currentPressScale = SkiaMicroInteractionHelper.TactilePressedScale;
            return true;
        }

        if (_pressReleaseStartSec < 0.0)
        {
            _currentPressScale = 1.0f;
            return false;
        }

        double t = (now - _pressReleaseStartSec) / ButtonReleaseDurationSeconds;
        if (t >= 1.0)
        {
            _currentPressScale = 1.0f;
            _pressReleaseStartSec = -1.0;
            _pressCanvasPoint = null;
            return false;
        }

        float eased = 1f - (float)Math.Pow(1f - t, 3.0);
        _currentPressScale = SkiaMicroInteractionHelper.TactilePressedScale +
                             ((1.0f - SkiaMicroInteractionHelper.TactilePressedScale) * eased);
        return true;
    }

    private void StopRenderLoop()
    {
        if (_isLoopActive)
        {
            CompositionTarget.Rendering -= OnCompositionTargetRendering;
            _isLoopActive = false;
        }
    }

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        SKCanvas canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        _tabHitBoxesHostDip.Clear();
        _closeExpandedHitBoxHostDip = null;

        if (_physics is null || _getState is null || _getSettings is null || _getAccentColor is null)
        {
            return;
        }

        double now = _clock.Elapsed.TotalSeconds;
        UpdateColorLerp(now);

        double dpiScale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        if (dpiScale <= 0)
        {
            dpiScale = 1.0;
        }

        AuraSettings settings = _getSettings();
        float pillScale = (float)Math.Clamp(settings.PillScale, 0.8, 1.5);
        _currentScale = pillScale;

        canvas.Save();
        canvas.Scale((float)dpiScale, (float)dpiScale);

        float hostWidthDip = (float)(e.Info.Width / dpiScale);
        float anchorX = hostWidthDip * 0.5f;
        float anchorY = (float)settings.TopMarginDip;
        _lastAnchorX = anchorX;
        _lastAnchorY = anchorY;

        PillSnapshot snap = _physics.Current;
        IslandState state = _getState();
        ISkiaIslandModuleRenderer? moduleRenderer = _getActiveRenderer?.Invoke();
        string? moduleId = moduleRenderer?.ModuleId;

        if (state == IslandState.Expanded &&
            (_lastObservedState != IslandState.Expanded || !string.Equals(_lastObservedModuleId, moduleId, StringComparison.OrdinalIgnoreCase)))
        {
            _expandRevealStartSec = now;
        }
        _lastObservedState = state;
        _lastObservedModuleId = moduleId;

        float expandReveal = state == IslandState.Expanded ? ComputeExpandRevealProgress(now) : 1f;

        RgbColor accent = _currentDisplayColor;
        PrivacyStatusInfo privacy = _getPrivacy?.Invoke() ?? PrivacyStatusInfo.Empty;
        SystemTelemetrySnapshot telemetry = _getTelemetry?.Invoke() ?? SystemTelemetrySnapshot.Empty;
        AgentTelemetryState agentState = _getAgentState?.Invoke() ?? AgentTelemetryState.Empty;
        ActiveTimerState? activeTimer = _getActiveTimer?.Invoke();

        float pillW = (float)snap.Width;
        float pillH = (float)snap.Height;
        float left = anchorX - (pillW * 0.5f) + (float)snap.OffsetX;
        float top = anchorY + (float)snap.OffsetY;

        var localPillRect = new SKRect(left, top, left + pillW, top + pillH);
        float radiusScale = (float)Math.Clamp(settings.CustomTheme.CornerRadiusScale, 0.60, 1.35);
        float cornerRadius = (float)Math.Min(snap.CornerRadius * radiusScale, Math.Min(pillW, pillH) * 0.5);
        ThemePalette palette = ThemePalette.Resolve(settings.Theme, settings.CustomTheme, accent);

        float leftInset = (settings.EnableAgentHub && state is IslandState.Idle or IslandState.HoverPeek && agentState.Status != AgentTelemetryStatus.Idle)
            ? 14f
            : 0f;
        float rightInset = 0f;
        if (settings.EnablePrivacyDots && state is IslandState.Idle or IslandState.HoverPeek && privacy.HasAnyActive)
        {
            rightInset = (privacy.IsMicActive && privacy.IsCameraActive) ? 24f : 13f;
        }

        _currentPillRectHostDip = ScaleRectAround(localPillRect, pillScale, anchorX, anchorY);

        canvas.Save();
        canvas.Scale(pillScale, pillScale, anchorX, anchorY);

        _backdropRenderer.DrawPillBackdrop(
            canvas,
            localPillRect,
            cornerRadius,
            snap,
            settings.Theme,
            accent,
            state,
            now,
            settings.CustomTheme);

        using SKPath clipPath = LiquidGlassRenderer.CreateFerrofluidPillPath(localPillRect, cornerRadius, snap);
        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, antialias: true);

        if (state == IslandState.Hidden)
        {
            if (settings.FullscreenBehavior == FullscreenBehavior.TranslucentStrip && settings.ShowGameHudInFullscreen)
            {
                OverlayBadgeRenderer.DrawFullscreenGameStrip(canvas, localPillRect, telemetry, settings.Theme, (float)snap.Opacity);
            }
        }
        else
        {
            if (moduleRenderer is not null)
            {
                var ctx = new IslandRenderContext
                {
                    Canvas = canvas,
                    PillRect = localPillRect,
                    CornerRadius = cornerRadius,
                    State = state,
                    Theme = settings.Theme,
                    Palette = palette,
                    AccentColor = accent,
                    SpectrumBands = _spectrumBands,
                    HasActiveAudio = _hasActiveAudio,
                    PrivacyStatus = privacy,
                    Telemetry = telemetry,
                    AgentState = agentState,
                    ActiveTimer = activeTimer,
                    ElapsedSeconds = now,
                    Snapshot = snap,
                    ExpandRevealProgress = expandReveal,
                    ActivePressPoint = _pressCanvasPoint,
                    ActivePressScale = _currentPressScale,
                    LeftBadgeInset = leftInset,
                    RightBadgeInset = rightInset
                };
                moduleRenderer.RenderContent(ctx);
            }

            if (settings.EnableVisualizer && _hasActiveAudio && (state == IslandState.Expanded || state == IslandState.LiveActivity))
            {
                AudioVisualizerRenderer.DrawEdgeSpectrum(canvas, localPillRect, cornerRadius, _spectrumBands, accent, (float)snap.Opacity);
            }

            if (state is IslandState.Idle or IslandState.HoverPeek)
            {
                if (settings.EnablePrivacyDots)
                {
                    OverlayBadgeRenderer.DrawPrivacyDots(canvas, localPillRect, privacy, now);
                }

                if (settings.EnableAgentHub)
                {
                    OverlayBadgeRenderer.DrawAgentStatusDot(canvas, localPillRect, agentState, now);
                }
            }

            if (state == IslandState.Expanded)
            {
                DrawExpandedModuleTabs(canvas, localPillRect, moduleId, palette, pillScale, anchorX, anchorY);
            }
        }

        canvas.Restore();
        canvas.Restore();
        canvas.Restore();
    }

    private void DrawExpandedModuleTabs(
        SKCanvas canvas,
        SKRect pillRect,
        string? activeModuleId,
        ThemePalette palette,
        float scale,
        float anchorX,
        float anchorY)
    {
        IReadOnlyList<(string Id, string Label)>? tabs = _getExpandedTabs?.Invoke();
        if (tabs is null || tabs.Count <= 1)
        {
            return;
        }

        using SKPaint tabPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, palette.SecondaryText, SKFontStyleWeight.SemiBold);

        float trackH = 24f;
        float topY = pillRect.Top + 8f;
        float closeW = 24f;
        var closeRect = new SKRect(pillRect.Right - 14f - closeW, topY, pillRect.Right - 14f, topY + trackH);

        // Unified segmented navigation bar inside top header (only active item shows an elevated pill)
        float gap = 3f;
        float totalTabsW = 0f;
        float[] tabWidths = new float[tabs.Count];
        for (int i = 0; i < tabs.Count; i++)
        {
            tabWidths[i] = tabPaint.MeasureText(tabs[i].Label) + 18f;
            totalTabsW += tabWidths[i];
        }
        totalTabsW += gap * (tabs.Count - 1);

        float trackPad = 3f;
        float availableLeft = pillRect.Left + 14f;
        float availableRight = closeRect.Left - 10f;
        float trackWidth = totalTabsW + (trackPad * 2f);
        float trackLeft = Math.Max(availableLeft, ((availableLeft + availableRight) * 0.5f) - (trackWidth * 0.5f));
        var trackRect = new SKRect(trackLeft, topY, Math.Min(availableRight, trackLeft + trackWidth), topY + trackH);

        using (var trackBgPaint = new SKPaint { IsAntialias = true, Color = palette.CardBackground })
        {
            canvas.DrawRoundRect(trackRect, trackH * 0.5f, trackH * 0.5f, trackBgPaint);
        }

        SKColor activeBg = palette.IsLight
            ? new SKColor(15, 23, 42, 225)
            : new SKColor(255, 255, 255, 34);
        SKColor activeFg = SKColors.White;

        float innerH = trackH - 4f;
        float innerY = topY + 2f;
        float cursorX = trackRect.Left + trackPad;

        for (int i = 0; i < tabs.Count; i++)
        {
            (string id, string label) = tabs[i];
            float tabW = tabWidths[i];
            var tabRect = new SKRect(cursorX, innerY, cursorX + tabW, innerY + innerH);
            bool isActive = string.Equals(id, activeModuleId, StringComparison.OrdinalIgnoreCase);

            bool pushed = SkiaMicroInteractionHelper.TryPushButtonPress(canvas, tabRect, _pressCanvasPoint, _currentPressScale);

            if (isActive)
            {
                using var bgPaint = new SKPaint { IsAntialias = true, Color = activeBg };
                canvas.DrawRoundRect(tabRect, innerH * 0.5f, innerH * 0.5f, bgPaint);

                if (!palette.IsLight)
                {
                    using var borderPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Color = new SKColor(255, 255, 255, 28),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 0.8f
                    };
                    canvas.DrawRoundRect(tabRect, innerH * 0.5f, innerH * 0.5f, borderPaint);
                }
            }

            tabPaint.Color = isActive ? activeFg : palette.SecondaryText;
            SkiaTextHelper.DrawTextCentered(canvas, label, tabRect, tabPaint);

            if (pushed) canvas.Restore();

            _tabHitBoxesHostDip.Add(new ExpandedTabHitBox(id, label, ScaleRectAround(tabRect, scale, anchorX, anchorY)));
            cursorX += tabW + gap;
        }

        // Clean Close / Collapse (×) circular button on top-right
        bool pushedClose = SkiaMicroInteractionHelper.TryPushButtonPress(canvas, closeRect, _pressCanvasPoint, _currentPressScale);
        using (var closeBgPaint = new SKPaint { IsAntialias = true, Color = palette.CardBackground })
        {
            canvas.DrawRoundRect(closeRect, trackH * 0.5f, trackH * 0.5f, closeBgPaint);
        }

        SkiaIconHelper.DrawCloseGlyph(canvas, closeRect.MidX, closeRect.MidY, 3.6f, palette.SecondaryText, 1.5f);

        if (pushedClose) canvas.Restore();
        _closeExpandedHitBoxHostDip = ScaleRectAround(closeRect, scale, anchorX, anchorY);

        // Subtle glass divider separating header navigation rail from module content
        using var divPaint = new SKPaint
        {
            IsAntialias = false,
            Color = palette.Divider,
            StrokeWidth = 1f
        };
        float divY = pillRect.Top + IslandRenderContext.ExpandedHeaderHeight - 2f;
        canvas.DrawLine(pillRect.Left + 16f, divY, pillRect.Right - 16f, divY, divPaint);
    }

    private static SKRect ScaleRectAround(SKRect r, float scale, float ax, float ay) =>
        new(
            ax + ((r.Left - ax) * scale),
            ay + ((r.Top - ay) * scale),
            ax + ((r.Right - ax) * scale),
            ay + ((r.Bottom - ay) * scale));

    public void Dispose()
    {
        StopRenderLoop();
        PaintSurface -= OnPaintSurface;
        _backdropRenderer.Dispose();
    }
}
