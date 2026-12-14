using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Native.Screen;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.AI;
using AuraIsland.Services.FileShelf;
using AuraIsland.Services.Network;
using AuraIsland.Services.Security;
using AuraIsland.Services.Storage;
using Xunit;

namespace AuraIsland.Tests;

public sealed class PolishPass3Tests
{
    [Fact]
    public void AgentTelemetryServer_BindsLoopbackOnlyAndEnforcesSharedToken()
    {
        Assert.Equal("http://127.0.0.1:47890/", AgentTelemetryServer.LoopbackPrefix);

        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_IpcTok_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DpapiSecretStore(tempRoot);
            string token1 = store.GetOrCreateAgentIpcToken();
            string token2 = store.GetOrCreateAgentIpcToken();

            Assert.Equal(32, token1.Length);
            Assert.Equal(token1, token2);

            var bus = new EventBus();
            using var server = new AgentTelemetryServer(bus, store);
            Assert.True(server.ValidateSharedToken(token1));
            Assert.False(server.ValidateSharedToken("wrong-token"));
            Assert.False(server.ValidateSharedToken(null));

            string claudePath = Path.Combine(tempRoot, "claude_settings.json");
            ClaudeHookInstaller.Connect(claudePath, token1);
            string json = File.ReadAllText(claudePath);
            Assert.Contains("X-Aura-Token", json);
            Assert.Contains(token1, json);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LanDropServer_RejectsPathTraversalAndEnforcesMaxSize()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_DropSec_" + Guid.NewGuid().ToString("N"));
        try
        {
            var bus = new EventBus();
            var shelf = new FileShelfService(bus);
            using var server = new LanDropServer(shelf, tempRoot)
            {
                MaxUploadBytes = 5 * 1024 * 1024
            };

            Assert.False(server.TryResolveSafeUploadPath("../secret.txt", out _, out _));
            Assert.False(server.TryResolveSafeUploadPath(@"..\secret.txt", out _, out _));
            Assert.False(server.TryResolveSafeUploadPath("%2e%2e/secret.txt", out _, out _));
            Assert.False(server.TryResolveSafeUploadPath("sub/folder/file.txt", out _, out _));
            Assert.False(server.TryResolveSafeUploadPath(@"C:\Windows\win.ini", out _, out _));

            Assert.True(server.TryResolveSafeUploadPath("vacation_photo.jpg", out string safePath, out _));
            Assert.StartsWith(Path.GetFullPath(tempRoot), safePath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(5 * 1024 * 1024, server.MaxUploadBytes);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CleanUninstallService_RestoresBackupRemovesAutostartAndDeletesUserDirs()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Clean_" + Guid.NewGuid().ToString("N"));
        string roaming = Path.Combine(tempRoot, "Roaming");
        string local = Path.Combine(tempRoot, "Local");
        string claudeDir = Path.Combine(tempRoot, "Claude");
        Directory.CreateDirectory(roaming);
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(claudeDir);

        try
        {
            File.WriteAllText(Path.Combine(roaming, "test.db"), "data");
            File.WriteAllText(Path.Combine(local, "crash.log"), "log");
            string claudeSettings = Path.Combine(claudeDir, "settings.json");
            File.WriteAllText(claudeSettings, """{"theme":"dark"}""");
            ClaudeHookInstaller.Connect(claudeSettings, "tok123");

            bool autostartCleared = false;
            CleanUninstallResult result = CleanUninstallService.ExecuteCleanReset(
                deleteUserData: true,
                removeAutostartAction: () => autostartCleared = true,
                claudeSettingsPath: claudeSettings,
                appDataRoot: roaming,
                localAppDataRoot: local);

            Assert.True(autostartCleared);
            Assert.True(result.AutostartRemoved);
            Assert.True(result.ClaudeBackupRestored);
            Assert.True(result.AppDataDeleted);
            Assert.True(result.LocalDataDeleted);
            Assert.False(Directory.Exists(roaming));
            Assert.False(Directory.Exists(local));
            Assert.False(ClaudeHookInstaller.IsConnected(claudeSettings));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task UniversalAiService_RejectsBinaryDroppedFilesGracefully()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_AiBin_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string binFile = Path.Combine(tempRoot, "payload.bin");
            await File.WriteAllBytesAsync(binFile, [0x4D, 0x5A, 0x00, 0x00, 0x01, 0x02]);

            var bus = new EventBus();
            var store = new DpapiSecretStore(tempRoot);
            using var ai = new UniversalAiService(bus, store);
            await ai.AskWithDroppedFileAsync(binFile, "Summarize", new AuraSettings());

            Assert.False(ai.IsStreaming);
            Assert.NotNull(ai.LastError);
            Assert.Contains("Unsupported binary file", ai.LastError);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ScreenCaptureHelper_CopiesRawBgra32PixelsWithoutPngRoundtrip()
    {
        using var bmp = new Bitmap(8, 6, PixelFormat.Format32bppArgb);
        bmp.SetPixel(2, 3, Color.FromArgb(255, 56, 189, 248));

        byte[] buffer = ScreenCaptureHelper.CopyBgra32Pixels(bmp, out int w, out int h, out int stride);
        Assert.Equal(8, w);
        Assert.Equal(6, h);
        Assert.True(stride >= 32);

        int offset = (3 * stride) + (2 * 4);
        Assert.Equal(248, buffer[offset + 0]); // B
        Assert.Equal(189, buffer[offset + 1]); // G
        Assert.Equal(56, buffer[offset + 2]);  // R
        Assert.Equal(255, buffer[offset + 3]); // A
    }
}
