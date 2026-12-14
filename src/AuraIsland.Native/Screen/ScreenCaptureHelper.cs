using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using AuraIsland.Core.Models;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace AuraIsland.Native.Screen;

public sealed record ScreenSnapshot(
    Bitmap Bitmap,
    int VirtualLeftPx,
    int VirtualTopPx,
    int VirtualWidthPx,
    int VirtualHeightPx) : IDisposable
{
    public void Dispose() => Bitmap.Dispose();
}

/// <summary>
/// Captures virtual desktop regions, runs 100% offline Windows.Media.Ocr, and samples pixel colors.
/// </summary>
public static class ScreenCaptureHelper
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    public static ScreenSnapshot CaptureVirtualScreen()
    {
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int height = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(width, height), CopyPixelOperation.SourceCopy);
        }

        return new ScreenSnapshot(bitmap, left, top, width, height);
    }

    public static byte[] CropRegionToPngBytes(ScreenSnapshot snapshot, int relX, int relY, int width, int height)
    {
        int x = Math.Clamp(relX, 0, Math.Max(0, snapshot.VirtualWidthPx - 1));
        int y = Math.Clamp(relY, 0, Math.Max(0, snapshot.VirtualHeightPx - 1));
        int w = Math.Clamp(width, 1, snapshot.VirtualWidthPx - x);
        int h = Math.Clamp(height, 1, snapshot.VirtualHeightPx - y);

        using var cropped = snapshot.Bitmap.Clone(new Rectangle(x, y, w, h), PixelFormat.Format32bppArgb);
        using var ms = new MemoryStream();
        cropped.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public static RgbColor SamplePixel(ScreenSnapshot snapshot, int screenPxX, int screenPxY)
    {
        int x = Math.Clamp(screenPxX - snapshot.VirtualLeftPx, 0, snapshot.VirtualWidthPx - 1);
        int y = Math.Clamp(screenPxY - snapshot.VirtualTopPx, 0, snapshot.VirtualHeightPx - 1);
        Color c = snapshot.Bitmap.GetPixel(x, y);
        return new RgbColor(c.R, c.G, c.B);
    }

    /// <summary>
    /// Copies a captured GDI+ 32bpp bitmap into an unmanaged-stride BGRA8888 pixel buffer without PNG re-encoding.
    /// </summary>
    public static byte[] CopyBgra32Pixels(Bitmap bitmap, out int width, out int height, out int stride)
    {
        width = bitmap.Width;
        height = bitmap.Height;
        var rect = new Rectangle(0, 0, width, height);
        BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            stride = data.Stride;
            byte[] buffer = new byte[stride * height];
            Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
            return buffer;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    /// <summary>
    /// Runs native Windows.Media.Ocr completely offline against PNG bytes.
    /// </summary>
    public static async Task<string> RecognizeTextOfflineAsync(byte[] pngBytes)
    {
        if (pngBytes.Length == 0)
        {
            return string.Empty;
        }

        OcrEngine? engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null)
        {
            return string.Empty;
        }

        using var randomAccessStream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(randomAccessStream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(pngBytes);
            await writer.StoreAsync();
        }

        randomAccessStream.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(randomAccessStream);
        using SoftwareBitmap softwareBitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied);

        OcrResult result = await engine.RecognizeAsync(softwareBitmap);
        return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
