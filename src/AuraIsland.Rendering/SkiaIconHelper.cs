using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Shared crisp vector icon glyphs for SkiaSharp pill surfaces so UI never relies on raw ASCII or color emojis.
/// </summary>
public static class SkiaIconHelper
{
    public static void DrawCloseGlyph(SKCanvas canvas, float cx, float cy, float radius, SKColor color, float strokeWidth = 1.5f)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round
        };
        canvas.DrawLine(cx - radius, cy - radius, cx + radius, cy + radius, paint);
        canvas.DrawLine(cx - radius, cy + radius, cx + radius, cy - radius, paint);
    }

    public static void DrawChevronRight(SKCanvas canvas, float cx, float cy, float size, SKColor color, float strokeWidth = 1.5f)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = strokeWidth,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };
        using var path = new SKPath();
        path.MoveTo(cx - size * 0.4f, cy - size * 0.7f);
        path.LineTo(cx + size * 0.4f, cy);
        path.LineTo(cx - size * 0.4f, cy + size * 0.7f);
        canvas.DrawPath(path, paint);
    }

    public static void DrawPinGlyph(SKCanvas canvas, float cx, float cy, bool isPinned, SKColor color)
    {
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            Style = isPinned ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
            StrokeWidth = 1.3f,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round
        };

        // Crisp bookmark/pin silhouette
        using var path = new SKPath();
        path.MoveTo(cx - 3.6f, cy - 4.8f);
        path.LineTo(cx + 3.6f, cy - 4.8f);
        path.LineTo(cx + 3.6f, cy + 4.8f);
        path.LineTo(cx, cy + 2.0f);
        path.LineTo(cx - 3.6f, cy + 4.8f);
        path.Close();
        canvas.DrawPath(path, paint);
    }

    public static void DrawSpeakerGlyph(SKCanvas canvas, float cx, float cy, bool isMuted, SKColor color)
    {
        using var fill = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
        using var cone = new SKPath();
        cone.MoveTo(cx - 5.2f, cy - 2.0f);
        cone.LineTo(cx - 2.6f, cy - 2.0f);
        cone.LineTo(cx + 0.8f, cy - 4.8f);
        cone.LineTo(cx + 0.8f, cy + 4.8f);
        cone.LineTo(cx - 2.6f, cy + 2.0f);
        cone.LineTo(cx - 5.2f, cy + 2.0f);
        cone.Close();
        canvas.DrawPath(cone, fill);

        using var stroke = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.4f,
            StrokeCap = SKStrokeCap.Round
        };

        if (isMuted)
        {
            canvas.DrawLine(cx + 2.4f, cy - 2.4f, cx + 5.8f, cy + 2.4f, stroke);
            canvas.DrawLine(cx + 2.4f, cy + 2.4f, cx + 5.8f, cy - 2.4f, stroke);
        }
        else
        {
            canvas.DrawArc(new SKRect(cx - 0.5f, cy - 3.2f, cx + 3.6f, cy + 3.2f), -48f, 96f, false, stroke);
            canvas.DrawArc(new SKRect(cx + 0.5f, cy - 5.2f, cx + 6.0f, cy + 5.2f), -48f, 96f, false, stroke);
        }
    }

    public static void DrawBatteryGlyph(
        SKCanvas canvas,
        float left,
        float midY,
        int percent,
        bool isCharging,
        SKColor borderColor,
        SKColor fillColor)
    {
        float w = 17f;
        float h = 9.5f;
        var body = new SKRect(left, midY - h * 0.5f, left + w, midY + h * 0.5f);

        using var outline = new SKPaint
        {
            IsAntialias = true,
            Color = borderColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.1f
        };
        canvas.DrawRoundRect(body, 2.5f, 2.5f, outline);

        // Positive terminal nub
        using var nubPaint = new SKPaint { IsAntialias = true, Color = borderColor };
        canvas.DrawRoundRect(new SKRect(body.Right + 0.8f, midY - 2f, body.Right + 2.2f, midY + 2f), 0.7f, 0.7f, nubPaint);

        float ratio = Math.Clamp(percent / 100f, 0.08f, 1f);
        var inner = new SKRect(body.Left + 2f, body.Top + 2f, body.Left + 2f + ((body.Width - 4f) * ratio), body.Bottom - 2f);
        using var fill = new SKPaint { IsAntialias = true, Color = fillColor };
        canvas.DrawRoundRect(inner, 1.3f, 1.3f, fill);

        if (isCharging)
        {
            DrawBoltGlyph(canvas, body.MidX, midY, 3.6f, new SKColor(250, 204, 21));
        }
    }

    public static void DrawBoltGlyph(SKCanvas canvas, float cx, float cy, float size, SKColor color)
    {
        using var path = new SKPath();
        path.MoveTo(cx + size * 0.15f, cy - size);
        path.LineTo(cx - size * 0.55f, cy + size * 0.12f);
        path.LineTo(cx + size * 0.02f, cy + size * 0.12f);
        path.LineTo(cx - size * 0.18f, cy + size);
        path.LineTo(cx + size * 0.55f, cy - size * 0.12f);
        path.LineTo(cx - size * 0.02f, cy - size * 0.12f);
        path.Close();
        using var fill = new SKPaint { IsAntialias = true, Color = color, Style = SKPaintStyle.Fill };
        canvas.DrawPath(path, fill);
    }
}
