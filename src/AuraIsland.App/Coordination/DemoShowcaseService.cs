using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.State;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.FileShelf;
using AuraIsland.Services.Network;

namespace AuraIsland.App.Coordination;

/// <summary>
/// 15-second scripted showcase mode (--demo CLI flag or Settings -> About)
/// cycling through Music + Lyrics -> Volume HUD -> Privacy Dots -> LAN QR Drop -> Claude Code Permission Card.
/// </summary>
public sealed class DemoShowcaseService : IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly IslandStateMachine _stateMachine;
    private readonly FileShelfService _fileShelf;
    private readonly LanDropServer _lanServer;
    private readonly AgentTelemetryServer _agentServer;

    private CancellationTokenSource? _cts;

    public DemoShowcaseService(
        IEventBus eventBus,
        IslandStateMachine stateMachine,
        FileShelfService fileShelf,
        LanDropServer lanServer,
        AgentTelemetryServer agentServer)
    {
        _eventBus = eventBus;
        _stateMachine = stateMachine;
        _fileShelf = fileShelf;
        _lanServer = lanServer;
        _agentServer = agentServer;
    }

    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;

    public void StartDemo()
    {
        StopDemo();
        _cts = new CancellationTokenSource();
        _ = RunScriptedShowcaseAsync(_cts.Token);
    }

    public void StopDemo()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private async Task RunScriptedShowcaseAsync(CancellationToken ct)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "AuraIsland_Demo_" + Guid.NewGuid().ToString("N"));
        string demoFile = Path.Combine(tempDir, "AuraIsland_Showcase.txt");

        try
        {
            // Chapter 1 (0s - 3s): Music + Synced Lyrics + Spectrum
            byte[] demoArt = GenerateDemoArtworkPng();
            var demoTrack = new MediaTrackInfo(
                "AuraMusic",
                "Midnight Aura (120fps Mix)",
                "Synthwave Collective",
                "Liquid Glass EP",
                MediaPlaybackState.Playing,
                TimeSpan.FromSeconds(42),
                TimeSpan.FromMinutes(3.2),
                demoArt,
                new RgbColor(129, 140, 248),
                DateTimeOffset.UtcNow);

            _eventBus.Publish(new MediaTrackChangedEvent(demoTrack, IsNewTrack: true, DateTimeOffset.UtcNow));
            _eventBus.Publish(new LyricsUpdatedEvent(demoTrack.TrackKey,
            [
                new LyricLine(TimeSpan.Zero, "♪ Glowing above your desktop at 120fps"),
                new LyricLine(TimeSpan.FromSeconds(40), "♪ Ferrofluid glass • Zero focus stealing")
            ], DateTimeOffset.UtcNow));

            _stateMachine.Expand("media");
            await PumpDemoSpectrumAsync(TimeSpan.FromSeconds(3), ct);

            // Chapter 2 (3s - 6s): Volume HUD
            _stateMachine.Collapse();
            await Task.Delay(250, ct);
            _eventBus.Publish(new AudioSpectrumUpdatedEvent(new float[24], 0f, false, DateTimeOffset.UtcNow));
            _eventBus.Publish(new OsdTriggeredEvent(OsdKind.Volume, 0.78f, false, "Volume 78%", "Spatial Audio", DateTimeOffset.UtcNow));
            await Task.Delay(2750, ct);

            // Chapter 3 (6s - 9s): iPhone-Style Privacy Dots
            _eventBus.Publish(new PrivacyIndicatorsChangedEvent(
                new PrivacyStatusInfo(["Discord"], ["OBS Studio"], IsGlobalMicMuted: false),
                DateTimeOffset.UtcNow));
            _stateMachine.Collapse();
            await Task.Delay(3000, ct);

            // Chapter 4 (9s - 12s): LAN QR Phone Drop
            Directory.CreateDirectory(tempDir);
            await File.WriteAllTextAsync(demoFile, "Aura Island LAN QR Phone Drop Showcase", ct);
            _fileShelf.AddPaths([demoFile]);
            _lanServer.Start();
            _stateMachine.Expand("file-shelf");
            await Task.Delay(3000, ct);

            // Chapter 5 (12s - 15s): Claude Code Permission Card
            _lanServer.Stop();
            _fileShelf.Clear();
            _stateMachine.Collapse();
            await Task.Delay(200, ct);
            _agentServer.ProcessEventJson("""
                {
                  "agent": "Claude Code",
                  "status": "permission_required",
                  "tool": "Bash",
                  "message": "Run dotnet publish -c Release",
                  "request_id": "demo-perm-1"
                }
                """);
            await Task.Delay(2800, ct);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _lanServer.Stop();
            _fileShelf.Clear();
            _agentServer.SubmitPermissionDecision("demo-perm-1", allow: true);
            _agentServer.ProcessEventJson("""{ "agent": "Agent", "status": "idle", "message": "" }""");
            _eventBus.Publish(new PrivacyIndicatorsChangedEvent(PrivacyStatusInfo.Empty, DateTimeOffset.UtcNow));
            _eventBus.Publish(new MediaTrackChangedEvent(MediaTrackInfo.Empty, false, DateTimeOffset.UtcNow));
            _eventBus.Publish(new AudioSpectrumUpdatedEvent(new float[24], 0f, false, DateTimeOffset.UtcNow));
            _stateMachine.Collapse();

            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch
            {
            }

            if (!ct.IsCancellationRequested)
            {
                _eventBus.Publish(new OsdTriggeredEvent(
                    OsdKind.Toast, 1f, false, "Demo Showcase Complete", "Ready for live desktop use", DateTimeOffset.UtcNow));
            }
        }
    }

    private async Task PumpDemoSpectrumAsync(TimeSpan duration, CancellationToken ct)
    {
        var start = DateTimeOffset.UtcNow;
        double phase = 0;
        while (DateTimeOffset.UtcNow - start < duration && !ct.IsCancellationRequested)
        {
            float[] bands = new float[24];
            for (int i = 0; i < bands.Length; i++)
            {
                bands[i] = (float)(0.35 + 0.55 * Math.Abs(Math.Sin(phase + i * 0.35)));
            }
            _eventBus.Publish(new AudioSpectrumUpdatedEvent(bands, 0.85f, true, DateTimeOffset.UtcNow));
            phase += 0.28;
            await Task.Delay(33, ct);
        }
    }

    private static byte[] GenerateDemoArtworkPng()
    {
        using var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            using var brush = new LinearGradientBrush(
                new Point(0, 0),
                new Point(128, 128),
                Color.FromArgb(255, 79, 70, 229),
                Color.FromArgb(255, 236, 72, 153));
            g.FillRectangle(brush, 0, 0, 128, 128);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public void Dispose() => StopDemo();
}
