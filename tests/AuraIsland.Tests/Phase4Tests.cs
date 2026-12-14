using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Modules;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.Command;
using AuraIsland.Services.Security;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AuraIsland.Tests;

public sealed class Phase4Tests
{
    [Fact]
    public void DpapiSecretStore_EncryptsAndDecryptsApiKeyLocally()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Dpapi_" + Guid.NewGuid().ToString("N"));
        try
        {
            const string rawKey = "AIzaSy-test-secret-key-98765";
            string cipher = DpapiSecretStore.EncryptString(rawKey);
            Assert.NotEqual(rawKey, cipher);
            Assert.Equal(rawKey, DpapiSecretStore.DecryptString(cipher));

            var store = new DpapiSecretStore(tempRoot);
            store.SaveApiKey(AiProviderKind.Gemini, rawKey);
            Assert.True(store.HasApiKey(AiProviderKind.Gemini));
            Assert.Equal(rawKey, store.GetApiKey(AiProviderKind.Gemini));

            store.SaveApiKey(AiProviderKind.Gemini, string.Empty);
            Assert.False(store.HasApiKey(AiProviderKind.Gemini));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AgentTelemetryServer_ParsesEventsAndResolvesPermissionDecisions()
    {
        var bus = new EventBus();
        using var server = new AgentTelemetryServer(bus, "test-ipc-token");

        var (workState, workPending) = server.ProcessEventJson("""
            { "agent": "Claude Code", "status": "working", "tool": "Edit", "message": "Updating App.xaml.cs" }
            """);
        Assert.Equal(AgentTelemetryStatus.Working, workState.Status);
        Assert.Equal("Edit", workState.ActionOrTool);
        Assert.Null(workPending);

        var (permState, permPending) = server.ProcessEventJson("""
            { "agent": "Claude Code", "status": "permission_required", "tool": "Bash", "message": "Run dotnet publish", "request_id": "req-42" }
            """);
        Assert.Equal(AgentTelemetryStatus.PermissionRequired, permState.Status);
        Assert.NotNull(permPending);

        Assert.True(server.SubmitPermissionDecision("req-42", allow: true));
        Assert.True(await permPending.Task);

        var (doneState, _) = server.ProcessEventJson("""{ "agent": "Codex", "status": "done", "message": "Completed" }""");
        Assert.Equal(AgentTelemetryStatus.Done, doneState.Status);

        var (errState, _) = server.ProcessEventJson("""{ "agent": "GitHub Actions", "status": "error", "message": "Build failed" }""");
        Assert.Equal(AgentTelemetryStatus.Error, errState.Status);
    }

    [Fact]
    public void ClaudeHookInstaller_BacksUpInjectsAndRestoresCleanly()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_Claude_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            string settingsPath = Path.Combine(tempRoot, "settings.json");
            const string originalJson = """
                {
                  "theme": "dark",
                  "permissions": { "allow": ["Read"] }
                }
                """;
            File.WriteAllText(settingsPath, originalJson);

            Assert.True(ClaudeHookInstaller.Connect(settingsPath));
            Assert.True(ClaudeHookInstaller.IsConnected(settingsPath));
            Assert.True(File.Exists(ClaudeHookInstaller.GetBackupPath(settingsPath)));

            string updated = File.ReadAllText(settingsPath);
            Assert.Contains("127.0.0.1:47890", updated);
            Assert.Contains("\"theme\": \"dark\"", updated);

            Assert.True(ClaudeHookInstaller.DisconnectAndRestore(settingsPath));
            Assert.False(ClaudeHookInstaller.IsConnected(settingsPath));
            Assert.Equal(originalJson, File.ReadAllText(settingsPath));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void CommandBarService_EvaluatesMathUnitsTimersAndAiPrefix()
    {
        var bus = new EventBus();
        using var cmd = new CommandBarService(bus);

        Assert.True(CommandBarService.TryEvaluateMath("25 * 48 + sqrt(16)", out double mathVal));
        Assert.Equal(1204.0, mathVal);

        Assert.True(CommandBarService.TryConvertUnits("100 c to f", out string tempConv));
        Assert.Contains("212", tempConv);

        Assert.True(CommandBarService.TryParseTimer("timer 25m focus", out TimeSpan dur, out string label));
        Assert.Equal(TimeSpan.FromMinutes(25), dur);
        Assert.Equal("focus", label);

        IReadOnlyList<CommandMatch> aiMatches = cmd.EvaluateQuery("? explain spring physics");
        Assert.Single(aiMatches);
        Assert.Equal(CommandResultKind.AskAi, aiMatches[0].Kind);
        Assert.Equal("explain spring physics", aiMatches[0].Payload);
    }

    [Fact]
    public void DependencyInjection_ResolvesAllTenPhase4Modules()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_DI4_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            App.App.ConfigureServices(services, tempRoot);
            using ServiceProvider provider = services.BuildServiceProvider();

            ModuleRegistry registry = provider.GetRequiredService<ModuleRegistry>();
            string[] ids = registry.Modules.Select(m => m.Id).ToArray();

            Assert.Contains("system-hud", ids);
            Assert.Contains("agent-hub", ids);
            Assert.Contains("media", ids);
            Assert.Contains("command-bar", ids);
            Assert.Contains("audio-mixer", ids);
            Assert.Contains("file-shelf", ids);
            Assert.Contains("clipboard", ids);
            Assert.Contains("ai", ids);
            Assert.Contains("system-telemetry", ids);
            Assert.Contains("idle-clock", ids);
            Assert.All(registry.Modules, m => Assert.NotNull(registry.ResolveRenderer(m)));

            // Explicit tab / LiveActivity selection must resolve modules even when empty/idle
            Assert.Equal("command-bar", registry.ResolveActiveModule("command-bar", requireActiveContentForPreferred: false)?.Id);
            Assert.Equal("file-shelf", registry.ResolveActiveModule("file-shelf", requireActiveContentForPreferred: false)?.Id);
            Assert.Equal("audio-mixer", registry.ResolveActiveModule("audio-mixer", requireActiveContentForPreferred: false)?.Id);
            Assert.Equal("system-hud", registry.ResolveActiveModule("system-hud", requireActiveContentForPreferred: false)?.Id);
            Assert.Equal("update-banner", registry.ResolveActiveModule("update-banner", requireActiveContentForPreferred: false)?.Id);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
