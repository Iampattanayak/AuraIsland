using AuraIsland.Core.Models;
using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Renders the 24-band WASAPI FFT spectrum along the pill edge or inside the expanded media strip.
/// </summary>
public static class AudioVisualizerRenderer
{
    public static void DrawEdgeSpectrum(
        SKCanvas canvas,
        SKRect pillRect,
        float cornerRadius,
        float[] bands,
        RgbColor accent,
        float opacity = 0.85f)
    {
        if (bands.Length == 0)
        {
            return;
        }

        using var clipPath = new SKPath();
        clipPath.AddRoundRect(pillRect, cornerRadius, cornerRadius);

        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, antialias: true);

        float usableWidth = Math.Max(40f, pillRect.Width - (cornerRadius * 1.4f));
        float startX = pillRect.Left + (pillRect.Width - usableWidth) / 2f;
        float step = usableWidth / bands.Length;
        float barWidth = Math.Max(1.8f, step * 0.52f);
        float baselineY = pillRect.Bottom - 2.5f;
        float maxBarHeight = Math.Clamp(pillRect.Height * 0.22f, 6f, 22f);

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        var primary = new SKColor(accent.R, accent.G, accent.B, (byte)(210 * opacity));
        var bright = new SKColor(
            (byte)Math.Min(255, accent.R + 70),
            (byte)Math.Min(255, accent.G + 70),
            (byte)Math.Min(255, accent.B + 70),
            (byte)(240 * opacity));

        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, baselineY - maxBarHeight),
            new SKPoint(0, baselineY),
            [bright, primary],
            SKShaderTileMode.Clamp);
        paint.Shader = shader;

        for (int i = 0; i < bands.Length; i++)
        {
            float level = Math.Clamp(bands[i], 0f, 1f);
            float h = Math.Max(1.5f, level * maxBarHeight);
            float x = startX + (i * step) + ((step - barWidth) * 0.5f);
            var barRect = new SKRect(x, baselineY - h, x + barWidth, baselineY);
            canvas.DrawRoundRect(barRect, barWidth / 2f, barWidth / 2f, paint);
        }

        canvas.Restore();
    }

    public static void DrawCompactBars(
        SKCanvas canvas,
        SKRect bounds,
        float[] bands,
        RgbColor accent)
    {
        const int barCount = 5;
        float gap = 2.2f;
        float barWidth = (bounds.Width - (gap * (barCount - 1))) / barCount;
        if (barWidth <= 0.5f)
        {
            return;
        }

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(accent.R, accent.G, accent.B, 235)
        };

        int stride = Math.Max(1, bands.Length / barCount);
        for (int i = 0; i < barCount; i++)
        {
            int bandIdx = Math.Min(bands.Length - 1, i * stride + 1);
            float level = bands.Length > 0 ? Math.Clamp(bands[bandIdx], 0.12f, 1f) : 0.25f;
            float h = Math.Max(3f, bounds.Height * level);
            float x = bounds.Left + i * (barWidth + gap);
            float y = bounds.MidY - (h * 0.5f);
            canvas.DrawRoundRect(new SKRect(x, y, x + barWidth, y + h), barWidth / 2f, barWidth / 2f, paint);
        }
    }
}
