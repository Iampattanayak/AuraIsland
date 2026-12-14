using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Provides staggered fade + 6px vertical slide-in for expanding module content
/// and 0.95x tactile press scaling for interactive pill buttons.
/// </summary>
public static class SkiaMicroInteractionHelper
{
    public const float TactilePressedScale = 0.95f;
    public const float MaxSlideOffsetDip = 6.0f;

    public static (float Alpha, float OffsetY) ComputeStaggerLayer(float expandProgress, int layerIndex, int totalLayers = 3)
    {
        float p = Math.Clamp(expandProgress, 0f, 1f);
        if (p >= 0.999f)
        {
            return (1f, 0f);
        }

        float staggerStep = totalLayers > 1 ? 0.28f / (totalLayers - 1) : 0f;
        float start = Math.Clamp(layerIndex * staggerStep, 0f, 0.5f);
        float span = Math.Max(0.25f, 1f - start);
        float localT = Math.Clamp((p - start) / span, 0f, 1f);
        float eased = 1f - (float)Math.Pow(1f - localT, 3.0);

        return (eased, (1f - eased) * MaxSlideOffsetDip);
    }

    public static void BeginStaggerLayer(
        SKCanvas canvas,
        SKRect clipBounds,
        float expandProgress,
        int layerIndex,
        int totalLayers = 3)
    {
        (float alpha, float offsetY) = ComputeStaggerLayer(expandProgress, layerIndex, totalLayers);
        if (alpha < 0.995f)
        {
            using var layerPaint = new SKPaint { Color = new SKColor(255, 255, 255, (byte)Math.Clamp(alpha * 255f, 0f, 255f)) };
            canvas.SaveLayer(clipBounds, layerPaint);
        }
        else
        {
            canvas.Save();
        }

        if (offsetY > 0.02f)
        {
            canvas.Translate(0f, offsetY);
        }
    }

    public static bool TryPushButtonPress(SKCanvas canvas, SKRect buttonBoundsAbs, SKPoint? activePressPoint, float pressScale)
    {
        if (activePressPoint is not { } pt || pressScale >= 0.998f || !buttonBoundsAbs.Contains(pt))
        {
            return false;
        }

        canvas.Save();
        canvas.Scale(pressScale, pressScale, buttonBoundsAbs.MidX, buttonBoundsAbs.MidY);
        return true;
    }
}
