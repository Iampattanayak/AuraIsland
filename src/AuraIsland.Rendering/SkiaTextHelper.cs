using System.Collections.Concurrent;
using SkiaSharp;

namespace AuraIsland.Rendering;

/// <summary>
/// Shared SkiaSharp typography, exact font-metric baseline centering, and text-truncation helpers.
/// Validates installed system fonts cleanly so Display/Text variants never fall back to Arial.
/// </summary>
public static class SkiaTextHelper
{
    private static readonly ConcurrentDictionary<(string Family, SKFontStyleWeight Weight), SKTypeface> TypefaceCache = new();
    private static readonly ConcurrentDictionary<string, string> FamilyAliasCache = new(StringComparer.OrdinalIgnoreCase);

    public static SKPaint CreateTextPaint(
        string familyName,
        float size,
        SKColor color,
        SKFontStyleWeight weight = SKFontStyleWeight.Normal)
    {
        string resolvedFamily = ResolveInstalledFamily(familyName);
        SKTypeface typeface = TypefaceCache.GetOrAdd((resolvedFamily, weight), static key =>
        {
            var style = new SKFontStyle(key.Weight, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
            return SKTypeface.FromFamilyName(key.Family, style) ?? SKTypeface.Default;
        });

        return new SKPaint
        {
            IsAntialias = true,
            SubpixelText = true,
            Color = color,
            TextSize = size,
            Typeface = typeface
        };
    }

    public static void DrawTextCenteredY(SKCanvas canvas, string text, float x, float midY, SKPaint paint)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        SKFontMetrics fm = paint.FontMetrics;
        float baseline = midY - ((fm.Ascent + fm.Descent) * 0.5f);
        canvas.DrawText(text, x, baseline, paint);
    }

    public static void DrawTextCentered(SKCanvas canvas, string text, SKRect bounds, SKPaint paint)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        float w = paint.MeasureText(text);
        DrawTextCenteredY(canvas, text, bounds.MidX - (w * 0.5f), bounds.MidY, paint);
    }

    public static string TruncateText(string text, SKPaint paint, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || paint.MeasureText(text) <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "…";
        float ellipsisW = paint.MeasureText(ellipsis);
        int low = 0;
        int high = text.Length;

        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (paint.MeasureText(text[..mid]) + ellipsisW <= maxWidth)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return low > 0 ? text[..low] + ellipsis : ellipsis;
    }

    private static string ResolveInstalledFamily(string requested)
    {
        return FamilyAliasCache.GetOrAdd(requested, static name =>
        {
            string[] candidates = name.Contains("Variable", StringComparison.OrdinalIgnoreCase)
                ? [name, "Segoe UI Variable", "Segoe UI", "Inter"]
                : [name, "Segoe UI"];

            foreach (string candidate in candidates)
            {
                using SKTypeface? tf = SKTypeface.FromFamilyName(candidate);
                if (tf is not null &&
                    !string.Equals(tf.FamilyName, "Arial", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(tf.FamilyName, "Microsoft Sans Serif", StringComparison.OrdinalIgnoreCase))
                {
                    return tf.FamilyName;
                }
            }

            return "Segoe UI";
        });
    }
}
