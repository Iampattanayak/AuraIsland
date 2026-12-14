using AuraIsland.Core.Models;
using AuraIsland.Core.State;
using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Renders iPhone-style Privacy Dots (Orange = Microphone, Green = Camera) and
/// the compact fullscreen Game HUD strip (Hz / CPU / GPU / RAM).
/// </summary>
public static class OverlayBadgeRenderer
{
    public static void DrawPrivacyDots(SKCanvas canvas, SKRect pillRect, PrivacyStatusInfo privacy, double elapsedSeconds)
    {
        if (!privacy.HasAnyActive)
        {
            return;
        }

        float pulse = 0.78f + 0.22f * (float)Math.Sin(elapsedSeconds * 4.2);
        float x = pillRect.Right - 9.5f;
        float y = pillRect.Top + 9.5f;

        if (privacy.IsCameraActive)
        {
            DrawDot(canvas, x, y, new SKColor(48, 209, 88), pulse, isMuted: false);
            x -= 11f;
        }

        if (privacy.IsMicActive)
        {
            SKColor micColor = privacy.IsGlobalMicMuted
                ? new SKColor(239, 68, 68)
                : new SKColor(255, 159, 10);
            DrawDot(canvas, x, y, micColor, pulse, isMuted: privacy.IsGlobalMicMuted);
        }
    }

    public static void DrawAgentStatusDot(SKCanvas canvas, SKRect pillRect, AgentTelemetryState agent, double elapsedSeconds)
    {
        if (agent.Status == AgentTelemetryStatus.Idle)
        {
            return;
        }

        float pulse = 0.72f + 0.28f * (float)Math.Sin(elapsedSeconds * 5.0);
        SKColor color = agent.Status switch
        {
            AgentTelemetryStatus.Working => new SKColor(48, 209, 88),
            AgentTelemetryStatus.PermissionRequired => new SKColor(255, 159, 10),
            AgentTelemetryStatus.Error => new SKColor(239, 68, 68),
            AgentTelemetryStatus.Done => new SKColor(52, 211, 153),
            _ => SKColors.Transparent
        };

        DrawDot(canvas, pillRect.Left + 10.5f, pillRect.Top + 9.5f, color, pulse, isMuted: false);
    }

    private static void DrawDot(SKCanvas canvas, float cx, float cy, SKColor color, float pulse, bool isMuted)
    {
        using var haloBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f);
        using var haloPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(color.Red, color.Green, color.Blue, (byte)(85 * pulse)),
            MaskFilter = haloBlur
        };
        canvas.DrawCircle(cx, cy, 4.8f, haloPaint);

        using var dotPaint = new SKPaint
        {
            IsAntialias = true,
            Color = color
        };
        canvas.DrawCircle(cx, cy, 3.1f, dotPaint);

        if (isMuted)
        {
            using var slashPaint = new SKPaint
            {
                IsAntialias = true,
                Color = SKColors.White,
                StrokeWidth = 1.1f,
                Style = SKPaintStyle.Stroke
            };
            canvas.DrawLine(cx - 2.2f, cy + 2.2f, cx + 2.2f, cy - 2.2f, slashPaint);
        }
    }

    public static void DrawFullscreenGameStrip(
        SKCanvas canvas,
        SKRect pillRect,
        SystemTelemetrySnapshot telemetry,
        IslandThemeMode theme,
        float opacity)
    {
        if (pillRect.Height < 14f)
        {
            return;
        }

        SKColor textColor = theme == IslandThemeMode.FrostedLight
            ? new SKColor(24, 28, 40, (byte)(230 * opacity))
            : new SKColor(226, 232, 240, (byte)(230 * opacity));

        using SKPaint paint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, textColor, SKFontStyleWeight.SemiBold);
        string text = $"{telemetry.DisplayRefreshHz}Hz  ·  CPU {telemetry.CpuPercent:0}%  ·  GPU {telemetry.GpuPercent:0}%  ·  RAM {telemetry.RamPercent:0}%";
        SkiaTextHelper.DrawTextCentered(canvas, text, pillRect, paint);
    }
}
