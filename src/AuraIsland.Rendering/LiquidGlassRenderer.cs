using AuraIsland.Core.Models;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Renders the dark frosted Liquid Glass / Pitch Black / Frosted Light pill with
/// quadratic Bezier ferrofluid edge bulge (max 4px), 1px top-to-bottom specular rim,
/// and 400ms-lerped radial album-art ambient glow.
/// </summary>
public sealed class LiquidGlassRenderer : IDisposable
{
    public const float MaxFerrofluidBulgePx = 4.0f;
    public const double FerrofluidProximityRadiusPx = 60.0;

    /// <summary>
    /// Computes damped ferrofluid pull targets for a cursor within 60px of the pill (max 4px bulge).
    /// Returns (IsNearby, OffsetX, OffsetY, StretchX, StretchY).
    /// </summary>
    public static (bool IsNearby, double OffsetX, double OffsetY, double StretchX, double StretchY) ComputeFerrofluidPull(
        SKRect pillRect,
        double cursorX,
        double cursorY)
    {
        double dxOut = cursorX < pillRect.Left
            ? pillRect.Left - cursorX
            : (cursorX > pillRect.Right ? cursorX - pillRect.Right : 0.0);
        double dyOut = cursorY < pillRect.Top
            ? pillRect.Top - cursorY
            : (cursorY > pillRect.Bottom ? cursorY - pillRect.Bottom : 0.0);

        double distance = Math.Sqrt((dxOut * dxOut) + (dyOut * dyOut));
        if (distance > FerrofluidProximityRadiusPx)
        {
            return (false, 0.0, 0.0, 0.0, 0.0);
        }

        double strength = 1.0 - (distance / FerrofluidProximityRadiusPx);
        double nx = Math.Clamp((cursorX - pillRect.MidX) / Math.Max(30.0, pillRect.Width * 0.5), -1.0, 1.0);
        double ny = Math.Clamp((cursorY - pillRect.MidY) / Math.Max(16.0, pillRect.Height * 0.5), -1.0, 1.0);

        double stretchX = Math.Clamp(nx * MaxFerrofluidBulgePx * strength, -MaxFerrofluidBulgePx, MaxFerrofluidBulgePx);
        double stretchY = Math.Clamp(Math.Max(0.0, ny) * MaxFerrofluidBulgePx * strength, 0.0, MaxFerrofluidBulgePx);
        double offsetX = nx * 1.5 * strength;
        double offsetY = Math.Max(0.0, ny) * 1.2 * strength;

        return (true, offsetX, offsetY, stretchX, stretchY);
    }

    private const string FerrofluidGlassSksl = """
        uniform float2 uResolution;
        uniform float uTime;
        uniform float4 uBaseColor;
        uniform float4 uAccentColor;
        uniform float uGlowStrength;

        half4 main(float2 fragCoord) {
            float2 uv = fragCoord / max(uResolution, float2(1.0, 1.0));
            float shimmer = sin(uv.x * 3.14159 + uTime * 0.8) * 0.012;
            float topSheen = smoothstep(0.45, 0.0, uv.y) * 0.045;
            float edgeTint = smoothstep(0.85, 0.0, uv.y) * (0.055 * uGlowStrength) + shimmer;
            half4 col = half4(uBaseColor);
            col.rgb += half3(uAccentColor.rgb) * half(max(0.0, edgeTint));
            col.rgb += half3(1.0, 1.0, 1.0) * half(topSheen);
            return col;
        }
        """;

    private readonly SKRuntimeEffect? _glassEffect;
    private readonly SKMaskFilter _auraBlur;
    private readonly SKMaskFilter _shadowBlur;

    public LiquidGlassRenderer()
    {
        _glassEffect = SKRuntimeEffect.Create(FerrofluidGlassSksl, out _);
        _auraBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 14f);
        _shadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 8f);
    }

    /// <summary>
    /// Builds a rounded-rect SKPath whose nearest edge gently warps toward the cursor
    /// via a quadratic Bezier bulge (capped at 4px).
    /// </summary>
    public static SKPath CreateFerrofluidPillPath(SKRect rect, float cornerRadius, PillSnapshot snapshot)
    {
        float bulgeX = (float)Math.Clamp(snapshot.StretchX, -MaxFerrofluidBulgePx, MaxFerrofluidBulgePx);
        float bulgeY = (float)Math.Clamp(snapshot.StretchY, -MaxFerrofluidBulgePx, MaxFerrofluidBulgePx);

        if (Math.Abs(bulgeX) < 0.08f && Math.Abs(bulgeY) < 0.08f)
        {
            var clean = new SKPath();
            clean.AddRoundRect(rect, cornerRadius, cornerRadius);
            return clean;
        }

        float r = Math.Min(cornerRadius, Math.Min(rect.Width, rect.Height) * 0.5f);
        float l = rect.Left;
        float t = rect.Top;
        float ri = rect.Right;
        float b = rect.Bottom;

        // Quadratic Bezier midpoint apex = mid + 0.5 * (control - mid), so control offset = 2 * bulge
        float rightCtrlX = ri + (bulgeX > 0f ? bulgeX * 2f : 0f);
        float leftCtrlX = l + (bulgeX < 0f ? bulgeX * 2f : 0f);
        float bottomCtrlY = b + (bulgeY > 0f ? bulgeY * 2f : 0f);
        float topCtrlY = t + (bulgeY < 0f ? bulgeY * 2f : 0f);

        // Bias bulge apex smoothly along the edge based on cursor offset
        float biasX = (float)Math.Clamp(snapshot.OffsetX * 6.0, -rect.Width * 0.25, rect.Width * 0.25);
        float biasY = (float)Math.Clamp(snapshot.OffsetY * 4.0, -rect.Height * 0.2, rect.Height * 0.2);
        bool hasFlatVerticalSide = (b - r) - (t + r) > 1.5f;
        float sideApexY = Math.Clamp(rect.MidY + biasY, t + 4f, b - 4f);

        var path = new SKPath();
        path.MoveTo(l + r, t);

        // Top edge
        if (bulgeY < -0.08f)
        {
            path.QuadTo(rect.MidX + biasX, topCtrlY, ri - r, t);
        }
        else
        {
            path.LineTo(ri - r, t);
        }

        // Top-right corner + Right edge + Bottom-right corner
        if (!hasFlatVerticalSide && bulgeX > 0.08f)
        {
            float rightApexX = ri + bulgeX;
            float rightShoulderX = ri + (bulgeX * 0.55f);
            path.QuadTo(rightShoulderX, t, rightApexX, sideApexY);
            path.QuadTo(rightShoulderX, b, ri - r, b);
        }
        else
        {
            path.QuadTo(ri, t, ri, t + r);
            if (bulgeX > 0.08f)
            {
                path.QuadTo(rightCtrlX, rect.MidY + biasY, ri, b - r);
            }
            else
            {
                path.LineTo(ri, b - r);
            }
            path.QuadTo(ri, b, ri - r, b);
        }

        // Bottom edge
        if (bulgeY > 0.08f)
        {
            path.QuadTo(rect.MidX + biasX, bottomCtrlY, l + r, b);
        }
        else
        {
            path.LineTo(l + r, b);
        }

        // Bottom-left corner + Left edge + Top-left corner
        if (!hasFlatVerticalSide && bulgeX < -0.08f)
        {
            float leftApexX = l + bulgeX;
            float leftShoulderX = l + (bulgeX * 0.55f);
            path.QuadTo(leftShoulderX, b, leftApexX, sideApexY);
            path.QuadTo(leftShoulderX, t, l + r, t);
        }
        else
        {
            path.QuadTo(l, b, l, b - r);
            if (bulgeX < -0.08f)
            {
                path.QuadTo(leftCtrlX, rect.MidY + biasY, l, t + r);
            }
            else
            {
                path.LineTo(l, t + r);
            }
            path.QuadTo(l, t, l + r, t);
        }

        path.Close();
        return path;
    }

    public static RgbColor LerpColor(RgbColor from, RgbColor to, double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        // Ease-out cubic for silky 400ms album color transition
        double eased = 1.0 - Math.Pow(1.0 - clamped, 3.0);
        byte r = (byte)Math.Round(from.R + ((to.R - from.R) * eased));
        byte g = (byte)Math.Round(from.G + ((to.G - from.G) * eased));
        byte b = (byte)Math.Round(from.B + ((to.B - from.B) * eased));
        return new RgbColor(r, g, b);
    }

    public void DrawPillBackdrop(
        SKCanvas canvas,
        SKRect pillRect,
        float cornerRadius,
        PillSnapshot snapshot,
        IslandThemeMode theme,
        RgbColor accent,
        IslandState state,
        double elapsedSeconds,
        IslandThemeProfile? customTheme = null)
    {
        byte globalAlpha = (byte)Math.Clamp(snapshot.Opacity * 255.0, 0, 255);
        if (globalAlpha == 0)
        {
            return;
        }

        using SKPath pillPath = CreateFerrofluidPillPath(pillRect, cornerRadius, snapshot);

        // 1. Subtle radial ambient rim behind the pill tinted by the lerped accent color
        if (state != IslandState.Hidden)
        {
            float glowAlpha = state switch
            {
                IslandState.Expanded => 0.24f,
                IslandState.LiveActivity => 0.22f,
                IslandState.HoverPeek => 0.18f,
                _ => 0.10f
            };

            float glowRadius = Math.Max(pillRect.Width * 0.58f, 75f);
            var center = new SKPoint(pillRect.MidX, pillRect.MidY + 1f);
            var innerColor = new SKColor(accent.R, accent.G, accent.B, (byte)(glowAlpha * 110 * snapshot.Opacity));
            var outerColor = new SKColor(accent.R, accent.G, accent.B, 0);

            using var radialShader = SKShader.CreateRadialGradient(
                center,
                glowRadius,
                [innerColor, outerColor],
                [0f, 1f],
                SKShaderTileMode.Clamp);

            using var auraPaint = new SKPaint
            {
                IsAntialias = true,
                Shader = radialShader,
                MaskFilter = _auraBlur
            };
            var glowBounds = pillRect;
            glowBounds.Inflate(14f, 10f);
            canvas.DrawRoundRect(glowBounds, cornerRadius + 8f, cornerRadius + 8f, auraPaint);
        }

        // 2. Crisp drop shadow for depth separation
        using (var shadowPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(0, 0, 0, (byte)((state == IslandState.Expanded ? 148 : 110) * snapshot.Opacity)),
            MaskFilter = _shadowBlur
        })
        {
            var shadowRect = pillRect;
            shadowRect.Offset(0f, state == IslandState.Expanded ? 5f : 3f);
            canvas.DrawRoundRect(shadowRect, cornerRadius, cornerRadius, shadowPaint);
        }

        // 3. Glass surface fill (expanded cards stay crisp and legible even over bright web pages)
        double minExpandedOpacity = state == IslandState.Expanded ? 0.94 : 0.0;
        SKColor baseFill;
        if (customTheme is not null && IslandThemeProfile.TryParseHexRgb(customTheme.BackgroundHex, out RgbColor bgRgb))
        {
            double effectiveOpacity = Math.Max(customTheme.GlassOpacity, minExpandedOpacity);
            byte alpha = (byte)Math.Clamp(effectiveOpacity * 255.0 * snapshot.Opacity, 0, 255);
            baseFill = new SKColor(bgRgb.R, bgRgb.G, bgRgb.B, alpha);
        }
        else
        {
            double fallbackOpacity = theme switch
            {
                IslandThemeMode.PitchBlack => 0.97,
                IslandThemeMode.FrostedLight => Math.Max(0.92, minExpandedOpacity),
                _ => Math.Max(0.92, minExpandedOpacity)
            };
            byte alpha = (byte)(fallbackOpacity * 255.0 * snapshot.Opacity);
            baseFill = theme switch
            {
                IslandThemeMode.PitchBlack => new SKColor(5, 5, 7, alpha),
                IslandThemeMode.FrostedLight => new SKColor(245, 247, 250, alpha),
                _ => new SKColor(13, 15, 20, alpha)
            };
        }

        using var fillPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };

        if (theme == IslandThemeMode.LiquidGlass && _glassEffect is not null && state != IslandState.Hidden)
        {
            var uniforms = new SKRuntimeEffectUniforms(_glassEffect)
            {
                ["uResolution"] = new[] { Math.Max(1f, pillRect.Width), Math.Max(1f, pillRect.Height) },
                ["uTime"] = (float)elapsedSeconds,
                ["uBaseColor"] = new[] { baseFill.Red / 255f, baseFill.Green / 255f, baseFill.Blue / 255f, baseFill.Alpha / 255f },
                ["uAccentColor"] = new[] { accent.R / 255f, accent.G / 255f, accent.B / 255f, 1f },
                ["uGlowStrength"] = state == IslandState.Expanded ? 0.85f : 0.45f
            };

            using var shader = _glassEffect.ToShader(false, uniforms);
            if (shader is not null)
            {
                canvas.Save();
                canvas.ClipPath(pillPath, SKClipOperation.Intersect, antialias: true);
                canvas.Translate(pillRect.Left, pillRect.Top);
                fillPaint.Shader = shader;
                canvas.DrawRect(new SKRect(-6f, -6f, pillRect.Width + 6f, pillRect.Height + 6f), fillPaint);
                canvas.Restore();
            }
            else
            {
                fillPaint.Color = baseFill;
                canvas.DrawPath(pillPath, fillPaint);
            }
        }
        else
        {
            fillPaint.Color = baseFill;
            canvas.DrawPath(pillPath, fillPaint);
        }

        // 4. 1px top-to-bottom linear gradient specular border (22% -> 4%)
        if (state != IslandState.Hidden)
        {
            byte topAlpha = theme == IslandThemeMode.FrostedLight
                ? (byte)(210 * snapshot.Opacity)
                : (byte)Math.Round(255 * 0.22 * snapshot.Opacity);
            byte bottomAlpha = theme == IslandThemeMode.FrostedLight
                ? (byte)(64 * snapshot.Opacity)
                : (byte)Math.Round(255 * 0.04 * snapshot.Opacity);

            RgbColor rimRgb = customTheme is not null && IslandThemeProfile.TryParseHexRgb(customTheme.BorderHex, out RgbColor parsedRim)
                ? parsedRim
                : new RgbColor(255, 255, 255);

            SKColor topRim = new(rimRgb.R, rimRgb.G, rimRgb.B, topAlpha);
            SKColor bottomRim = theme == IslandThemeMode.FrostedLight
                ? new SKColor(180, 190, 210, bottomAlpha)
                : new SKColor(rimRgb.R, rimRgb.G, rimRgb.B, bottomAlpha);

            using var rimShader = SKShader.CreateLinearGradient(
                new SKPoint(pillRect.MidX, pillRect.Top),
                new SKPoint(pillRect.MidX, pillRect.Bottom),
                [topRim, bottomRim],
                SKShaderTileMode.Clamp);

            using var rimPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.0f,
                Shader = rimShader
            };
            canvas.Save();
            canvas.ClipPath(pillPath, SKClipOperation.Intersect, antialias: true);
            canvas.DrawPath(pillPath, rimPaint);
            canvas.Restore();
        }
    }

    public void Dispose()
    {
        _auraBlur.Dispose();
        _shadowBlur.Dispose();
        _glassEffect?.Dispose();
    }
}
