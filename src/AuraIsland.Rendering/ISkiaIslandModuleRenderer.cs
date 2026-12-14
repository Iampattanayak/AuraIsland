using AuraIsland.Core.Models;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Per-frame rendering context passed to active module renderers.
/// </summary>
public sealed class IslandRenderContext
{
    public const float ExpandedHeaderHeight = 40f;

    public required SKCanvas Canvas { get; init; }
    public required SKRect PillRect { get; init; }
    public required float CornerRadius { get; init; }
    public required IslandState State { get; init; }
    public required IslandThemeMode Theme { get; init; }
    public required ThemePalette Palette { get; init; }
    public required RgbColor AccentColor { get; init; }
    public required float[] SpectrumBands { get; init; }
    public required bool HasActiveAudio { get; init; }
    public required PrivacyStatusInfo PrivacyStatus { get; init; }
    public required SystemTelemetrySnapshot Telemetry { get; init; }
    public AgentTelemetryState AgentState { get; init; } = AgentTelemetryState.Empty;
    public ActiveTimerState? ActiveTimer { get; init; }
    public required double ElapsedSeconds { get; init; }
    public required PillSnapshot Snapshot { get; init; }
    public float ExpandRevealProgress { get; init; } = 1f;
    public SKPoint? ActivePressPoint { get; init; }
    public float ActivePressScale { get; init; } = 1f;
    public float LeftBadgeInset { get; init; }
    public float RightBadgeInset { get; init; }

    public void BeginStaggerLayer(int layerIndex, int totalLayers = 3) =>
        SkiaMicroInteractionHelper.BeginStaggerLayer(Canvas, PillRect, ExpandRevealProgress, layerIndex, totalLayers);

    public void EndStaggerLayer() => Canvas.Restore();

    public bool PushButtonPress(SKRect buttonBoundsAbs) =>
        SkiaMicroInteractionHelper.TryPushButtonPress(Canvas, buttonBoundsAbs, ActivePressPoint, ActivePressScale);

    public void PopButtonPress(bool pushed)
    {
        if (pushed)
        {
            Canvas.Restore();
        }
    }
}

/// <summary>
/// Implemented by modules capable of drawing custom SkiaSharp graphics inside the pill bounds.
/// </summary>
public interface ISkiaIslandModuleRenderer
{
    string ModuleId { get; }
    void RenderContent(IslandRenderContext context);
}
