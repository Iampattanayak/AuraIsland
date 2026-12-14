using AuraIsland.App;
using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Modules;
using AuraIsland.Native.Privacy;
using AuraIsland.Services.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AuraIsland.Tests;

public sealed class Phase2Tests
{
    private sealed class FakeTelemetryProbe : ISystemTelemetryProbe
    {
        public double ReadCpuPercent() => 18.5;
        public (double Percent, double UsedGb, double TotalGb) ReadMemoryStatus() => (52.0, 16.6, 32.0);
        public double ReadGpuPercent() => 34.0;
        public (bool HasBattery, bool IsCharging, int BatteryPercent) ReadBatteryStatus() => (true, false, 80);
        public int GetDisplayRefreshRateHz(string? deviceName) => 120;
    }

    [Fact]
    public void SystemTelemetryService_TriggersChargingAndLowBatteryAlerts()
    {
        var bus = new EventBus();
        var events = new List<OsdTriggeredEvent>();
        using var sub = bus.Subscribe<OsdTriggeredEvent>(e => events.Add(e));

        using var svc = new SystemTelemetryService(bus, new FakeTelemetryProbe());

        // Plug in AC power -> Charging alert
        svc.EvaluateBatteryAlerts(hasBattery: true, isCharging: true, batteryPercent: 80);
        Assert.Single(events);
        Assert.Equal(OsdKind.Charging, events[0].Kind);

        // Unplug AC power -> On Battery alert
        svc.EvaluateBatteryAlerts(hasBattery: true, isCharging: false, batteryPercent: 79);
        Assert.Equal(2, events.Count);
        Assert.Equal(OsdKind.Charging, events[1].Kind);

        // Cross 20%, 10%, 5% thresholds once each
        svc.EvaluateBatteryAlerts(hasBattery: true, isCharging: false, batteryPercent: 20);
        svc.EvaluateBatteryAlerts(hasBattery: true, isCharging: false, batteryPercent: 19);
        svc.EvaluateBatteryAlerts(hasBattery: true, isCharging: false, batteryPercent: 10);
        svc.EvaluateBatteryAlerts(hasBattery: true, isCharging: false, batteryPercent: 5);

        var lowAlerts = events.Where(e => e.Kind == OsdKind.LowBattery).ToList();
        Assert.Equal(3, lowAlerts.Count);
    }

    [Fact]
    public void PrivacyMonitor_FormatsPackagedAndNonPackagedAppNames()
    {
        string chrome = PrivacyMonitorService.FormatAppName(
            @"C:#Program Files#Google#Chrome#Application#chrome.exe", isNonPackaged: true);
        string camera = PrivacyMonitorService.FormatAppName(
            "Microsoft.WindowsCamera_8wekyb3d8bbwe", isNonPackaged: false);

        Assert.Equal("Chrome", chrome);
        Assert.Equal("WindowsCamera", camera);
    }

    [Fact]
    public void DependencyInjection_ResolvesAllPhase2IslandModules()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "AuraIsland_DI2_" + Guid.NewGuid().ToString("N"));
        try
        {
            var services = new ServiceCollection();
            App.App.ConfigureServices(services, tempRoot);
            using ServiceProvider provider = services.BuildServiceProvider();

            ModuleRegistry registry = provider.GetRequiredService<ModuleRegistry>();
            string[] moduleIds = registry.Modules.Select(m => m.Id).ToArray();

            Assert.Contains("system-hud", moduleIds);
            Assert.Contains("media", moduleIds);
            Assert.Contains("audio-mixer", moduleIds);
            Assert.Contains("system-telemetry", moduleIds);
            Assert.Contains("idle-clock", moduleIds);
            Assert.All(registry.Modules, m => Assert.NotNull(registry.ResolveRenderer(m)));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }
}
