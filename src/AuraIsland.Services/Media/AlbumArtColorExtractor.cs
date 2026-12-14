using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.Media;

/// <summary>
/// Resizes album artwork to a bounded 128x128 cache footprint and extracts a vibrant dominant accent color.
/// </summary>
public static class AlbumArtColorExtractor
{
    public const int MaxCachedArtworkDimension = 128;

    public static (byte[]? ResizedPngBytes, RgbColor DominantColor) ProcessArtwork(
        byte[]? rawBytes,
        int maxDimension = MaxCachedArtworkDimension)
    {
        if (rawBytes is null || rawBytes.Length == 0)
        {
            return (null, RgbColor.DefaultAccent);
        }

        try
        {
            using var ms = new MemoryStream(rawBytes);
            using var original = new Bitmap(ms);

            int targetW = original.Width;
            int targetH = original.Height;
            if (original.Width > maxDimension || original.Height > maxDimension)
            {
                double scale = Math.Min((double)maxDimension / original.Width, (double)maxDimension / original.Height);
                targetW = Math.Max(1, (int)Math.Round(original.Width * scale));
                targetH = Math.Max(1, (int)Math.Round(original.Height * scale));
            }

            byte[] resizedBytes;
            using (var resized = new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(resized))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(original, 0, 0, targetW, targetH);
                }

                using var outMs = new MemoryStream();
                resized.Save(outMs, ImageFormat.Png);
                resizedBytes = outMs.ToArray();
            }

            RgbColor dominant = ExtractDominantColorFromBitmap(original);
            return (resizedBytes, dominant);
        }
        catch
        {
            return (null, RgbColor.DefaultAccent);
        }
    }

    public static RgbColor ExtractDominantColor(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return RgbColor.DefaultAccent;
        }

        try
        {
            using var ms = new MemoryStream(imageBytes);
            using var original = new Bitmap(ms);
            return ExtractDominantColorFromBitmap(original);
        }
        catch
        {
            return RgbColor.DefaultAccent;
        }
    }

    private static RgbColor ExtractDominantColorFromBitmap(Bitmap original)
    {
        using var scaled = new Bitmap(original, new Size(24, 24));
        var buckets = new Dictionary<int, (long R, long G, long B, double Weight)>();

        for (int y = 0; y < scaled.Height; y++)
        {
            for (int x = 0; x < scaled.Width; x++)
            {
                Color c = scaled.GetPixel(x, y);
                if (c.A < 128)
                {
                    continue;
                }

                byte max = Math.Max(c.R, Math.Max(c.G, c.B));
                byte min = Math.Min(c.R, Math.Min(c.G, c.B));
                double lum = (max + min) / 510.0;
                double sat = max == 0 ? 0 : (double)(max - min) / max;

                if (lum < 0.08 || lum > 0.94)
                {
                    continue;
                }

                int key = ((c.R >> 4) << 8) | ((c.G >> 4) << 4) | (c.B >> 4);
                double weight = 0.25 + sat * 2.5;

                if (buckets.TryGetValue(key, out var existing))
                {
                    buckets[key] = (existing.R + c.R, existing.G + c.G, existing.B + c.B, existing.Weight + weight);
                }
                else
                {
                    buckets[key] = (c.R, c.G, c.B, weight);
                }
            }
        }

        if (buckets.Count == 0)
        {
            return RgbColor.DefaultAccent;
        }

        var best = buckets.Values.OrderByDescending(b => b.Weight).First();
        double maxChannel = Math.Max(best.R, Math.Max(best.G, best.B));
        if (maxChannel <= 0)
        {
            return RgbColor.DefaultAccent;
        }

        double scale = Math.Min(230.0 / maxChannel, 255.0 / maxChannel);
        double minVisible = 140.0 / maxChannel;
        double factor = Math.Max(minVisible, Math.Min(scale, 220.0 / maxChannel));
        byte r = (byte)Math.Clamp(best.R * factor, 0, 255);
        byte g = (byte)Math.Clamp(best.G * factor, 0, 255);
        byte b = (byte)Math.Clamp(best.B * factor, 0, 255);
        return new RgbColor(r, g, b);
    }
}
