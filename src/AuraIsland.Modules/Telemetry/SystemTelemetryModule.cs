using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Native.Audio;
using AuraIsland.Rendering;
using AuraIsland.Services.Telemetry;
using SkiaSharp;

namespace AuraIsland.Modules.Telemetry;

/// <summary>
/// Expanded System Telemetry & Privacy Hub displaying CPU %, GPU %, RAM %, Battery status,
/// active Microphone/Camera apps, and a 1-click Global Mic Mute toggle.
/// </summary>
public sealed class SystemTelemetryModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly SystemTelemetryService _telemetryService;
    private readonly CoreAudioSessionService _audioService;

    private IDisposable? _telemetrySub;
    private IDisposable? _privacySub;

    private SystemTelemetrySnapshot _snapshot = SystemTelemetrySnapshot.Empty;
    private PrivacyStatusInfo _privacy = PrivacyStatusInfo.Empty;
    private SKRect _micMuteButtonLocalRect;

    public SystemTelemetryModule(
        IEventBus eventBus,
        SystemTelemetryService telemetryService,
        CoreAudioSessionService audioService)
    {
        _eventBus = eventBus;
        _telemetryService = telemetryService;
        _audioService = audioService;
    }

    public string Id => "system-telemetry";
    public string ModuleId => Id;
    public string DisplayName => "System & Privacy";
    public int Priority => 50;
    public bool HasActiveContent => true;
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _telemetrySub = _eventBus.Subscribe<SystemTelemetryUpdatedEvent>(e => _snapshot = e.Snapshot);
        _privacySub = _eventBus.Subscribe<PrivacyIndicatorsChangedEvent>(e => _privacy = e.Status);
        return Task.CompletedTask;
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.Expanded
        ? new PillTarget(500, 214, 28, 0.99)
        : null;

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
        if (newState == IslandState.Expanded)
        {
            _telemetryService.SampleAndPublish();
        }
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: true, RequestExpand: true);
        }

        if (_micMuteButtonLocalRect.Contains((float)localX, (float)localY))
        {
            _audioService.ToggleGlobalMicMute();
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public void RenderContent(IslandRenderContext context)
    {
        if (context.State != IslandState.Expanded)
        {
            return;
        }

        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette palette = context.Palette;
        _snapshot = context.Telemetry;
        _privacy = context.PrivacyStatus;

        using SKPaint headerPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13f, palette.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint labelPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, palette.SecondaryText, SKFontStyleWeight.SemiBold);
        using SKPaint valuePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 17f, palette.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint subPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, palette.SecondaryText);

        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 6f;

        context.BeginStaggerLayer(0, 3);
        SkiaTextHelper.DrawTextCenteredY(canvas, "System & Privacy", rect.Left + 18f, contentTop + 8f, headerPaint);
        string powerSummary = _snapshot.HasBattery
            ? $"{_snapshot.BatteryPercent}%{(_snapshot.IsCharging ? " · Charging" : string.Empty)}"
            : "AC Power";
        float pwrW = subPaint.MeasureText(powerSummary);
        SkiaTextHelper.DrawTextCenteredY(canvas, powerSummary, rect.Right - 18f - pwrW, contentTop + 8f, subPaint);
        context.EndStaggerLayer();

        // 3 Telemetry Cards (CPU, GPU, RAM)
        float cardGap = 10f;
        float cardW = (rect.Width - 36f - (2 * cardGap)) / 3f;
        float cardTop = contentTop + 26f;
        float cardH = 66f;

        context.BeginStaggerLayer(1, 3);
        DrawMetricCard(canvas, new SKRect(rect.Left + 18f, cardTop, rect.Left + 18f + cardW, cardTop + cardH),
            "CPU", $"{_snapshot.CpuPercent:0}%", (float)(_snapshot.CpuPercent / 100.0),
            new SKColor(99, 102, 241), palette.CardBackground, palette.TrackBackground, labelPaint, valuePaint);

        DrawMetricCard(canvas, new SKRect(rect.Left + 18f + cardW + cardGap, cardTop, rect.Left + 18f + (2 * cardW) + cardGap, cardTop + cardH),
            "GPU", $"{_snapshot.GpuPercent:0}%", (float)(_snapshot.GpuPercent / 100.0),
            new SKColor(16, 185, 129), palette.CardBackground, palette.TrackBackground, labelPaint, valuePaint);

        DrawMetricCard(canvas, new SKRect(rect.Left + 18f + (2 * (cardW + cardGap)), cardTop, rect.Right - 18f, cardTop + cardH),
            $"RAM ({_snapshot.RamUsedGb:0.0}/{_snapshot.RamTotalGb:0}G)", $"{_snapshot.RamPercent:0}%", (float)(_snapshot.RamPercent / 100.0),
            new SKColor(56, 189, 248), palette.CardBackground, palette.TrackBackground, labelPaint, valuePaint);
        context.EndStaggerLayer();

        // Privacy + Mic Mute Footer
        context.BeginStaggerLayer(2, 3);
        float footerTop = cardTop + cardH + 10f;
        var privacyCard = new SKRect(rect.Left + 18f, footerTop, rect.Right - 18f, rect.Bottom - 14f);
        using var privacyBgPaint = new SKPaint { IsAntialias = true, Color = palette.CardBackground };
        canvas.DrawRoundRect(privacyCard, 12f, 12f, privacyBgPaint);

        string micSummary = _privacy.IsMicActive
            ? $"Mic: {string.Join(", ", _privacy.ActiveMicApps)}"
            : "Mic: Idle";
        string camSummary = _privacy.IsCameraActive
            ? $"Cam: {string.Join(", ", _privacy.ActiveCameraApps)}"
            : "Cam: Idle";

        using var micDot = new SKPaint { IsAntialias = true, Color = _privacy.IsMicActive ? new SKColor(255, 159, 10) : new SKColor(100, 116, 139) };
        using var camDot = new SKPaint { IsAntialias = true, Color = _privacy.IsCameraActive ? new SKColor(48, 209, 88) : new SKColor(100, 116, 139) };

        canvas.DrawCircle(privacyCard.Left + 14f, privacyCard.Top + 19f, 4f, micDot);
        canvas.DrawText(SkiaTextHelper.TruncateText(micSummary, subPaint, privacyCard.Width - 150f), privacyCard.Left + 24f, privacyCard.Top + 23f, subPaint);

        canvas.DrawCircle(privacyCard.Left + 14f, privacyCard.Top + 40f, 4f, camDot);
        canvas.DrawText(SkiaTextHelper.TruncateText(camSummary, subPaint, privacyCard.Width - 150f), privacyCard.Left + 24f, privacyCard.Top + 44f, subPaint);

        // 1-Click Global Mic Mute Button
        var muteBtnAbs = new SKRect(privacyCard.Right - 114f, privacyCard.MidY - 14f, privacyCard.Right - 10f, privacyCard.MidY + 14f);
        _micMuteButtonLocalRect = new SKRect(
            muteBtnAbs.Left - rect.Left,
            muteBtnAbs.Top - rect.Top,
            muteBtnAbs.Right - rect.Left,
            muteBtnAbs.Bottom - rect.Top);

        bool muted = _privacy.IsGlobalMicMuted;
        bool pushedMute = context.PushButtonPress(muteBtnAbs);
        using var btnBg = new SKPaint
        {
            IsAntialias = true,
            Color = muted ? new SKColor(239, 68, 68, 225) : new SKColor(255, 159, 10, 210)
        };
        canvas.DrawRoundRect(muteBtnAbs, 10f, 10f, btnBg);

        string btnLabel = muted ? "Unmute Mic" : "Mute Mic";
        using SKPaint btnTextPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, SKColors.White, SKFontStyleWeight.SemiBold);
        SkiaTextHelper.DrawTextCentered(canvas, btnLabel, muteBtnAbs, btnTextPaint);
        context.PopButtonPress(pushedMute);
        context.EndStaggerLayer();
    }

    private static void DrawMetricCard(
        SKCanvas canvas,
        SKRect rect,
        string label,
        string valueText,
        float ratio,
        SKColor barColor,
        SKColor cardBg,
        SKColor trackBg,
        SKPaint labelPaint,
        SKPaint valuePaint)
    {
        using var bgPaint = new SKPaint { IsAntialias = true, Color = cardBg };
        canvas.DrawRoundRect(rect, 12f, 12f, bgPaint);

        canvas.DrawText(SkiaTextHelper.TruncateText(label, labelPaint, rect.Width - 16f), rect.Left + 10f, rect.Top + 18f, labelPaint);
        canvas.DrawText(valueText, rect.Left + 10f, rect.Top + 42f, valuePaint);

        float barY = rect.Bottom - 12f;
        var trackRect = new SKRect(rect.Left + 10f, barY, rect.Right - 10f, barY + 4.5f);
        using var trackPaint = new SKPaint
        {
            IsAntialias = true,
            Color = trackBg
        };
        canvas.DrawRoundRect(trackRect, 2.2f, 2.2f, trackPaint);

        float fillW = Math.Max(3f, trackRect.Width * Math.Clamp(ratio, 0f, 1f));
        var fillRect = new SKRect(trackRect.Left, trackRect.Top, Math.Min(trackRect.Right, trackRect.Left + fillW), trackRect.Bottom);
        using var fillPaint = new SKPaint { IsAntialias = true, Color = barColor };
        canvas.DrawRoundRect(fillRect, 2.2f, 2.2f, fillPaint);
    }

    public void Dispose()
    {
        _telemetrySub?.Dispose();
        _privacySub?.Dispose();
    }
}
