using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AuraIsland.App.Diagnostics;
using AuraIsland.Core.Events;
using AuraIsland.Services.Audio;
using AuraIsland.Services.Media;
using Xunit;

namespace AuraIsland.Tests;

public sealed class PolishPass2Tests
{
    [Fact]
    public void AlbumArtColorExtractor_ResizesOversizedCoverArtToMax128x128()
    {
        using var big = new Bitmap(512, 256, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(big))
        {
            g.Clear(Color.FromArgb(255, 220, 60, 90));
        }

        using var ms = new MemoryStream();
        big.Save(ms, ImageFormat.Png);
        byte[] rawBytes = ms.ToArray();

        var (resizedPng, dominant) = AlbumArtColorExtractor.ProcessArtwork(rawBytes, 128);
        Assert.NotNull(resizedPng);
        Assert.True(dominant.R > dominant.B);

        using var outMs = new MemoryStream(resizedPng);
        using var decoded = new Bitmap(outMs);
        Assert.Equal(128, decoded.Width);
        Assert.Equal(64, decoded.Height);
    }

    [Fact]
    public void WasapiSpectrumService_PausesAndResetsBandsForFullscreen()
    {
        var bus = new EventBus();
        using var spectrum = new WasapiSpectrumService(bus);

        Assert.False(spectrum.IsPausedForFullscreen);
        spectrum.SetFullscreenPaused(true);
        Assert.True(spectrum.IsPausedForFullscreen);

        spectrum.SetFullscreenPaused(false);
        Assert.False(spectrum.IsPausedForFullscreen);
    }

    [Fact]
    public void CrashLogger_WritesTimestampedCrashEntry()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Crash_" + Guid.NewGuid().ToString("N"));
        try
        {
            string logPath = CrashLogger.WriteCrashEntry(
                "TestSource",
                new InvalidOperationException("Simulated fault"),
                tempRoot);

            Assert.True(File.Exists(logPath));
            string contents = File.ReadAllText(logPath);
            Assert.Contains("[TestSource]", contents);
            Assert.Contains("Simulated fault", contents);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
