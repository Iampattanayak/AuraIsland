using AuraIsland.Core.Events;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.Telemetry;

/// <summary>
/// Low-overhead system telemetry and battery alert service.
/// Polls CPU/RAM/GPU only when the island is expanded or in fullscreen Game HUD strip mode.
/// </summary>
public sealed class SystemTelemetryService : IDisposable
{
    private static readonly int[] LowBatteryThresholds = [20, 10, 5];

    private readonly IEventBus _eventBus;
    private readonly ISystemTelemetryProbe _probe;
    private readonly HashSet<int> _triggeredLowThresholds = [];

    private CancellationTokenSource? _cts;
    private SystemTelemetrySnapshot _latest = SystemTelemetrySnapshot.Empty;
    private string? _preferredMonitor;
    private bool _highFreqActive;
    private bool? _lastChargingState;
    private int _lastBatteryPercent = -1;

    public SystemTelemetryService(IEventBus eventBus, ISystemTelemetryProbe probe)
    {
        _eventBus = eventBus;
        _probe = probe;

        var (_, isCharging, pct) = _probe.ReadBatteryStatus();
        _lastChargingState = isCharging;
        _lastBatteryPercent = pct;
    }

    public SystemTelemetrySnapshot Latest => _latest;
    public bool IsHighFrequencyActive => _highFreqActive;

    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _ = RunLoopAsync(_cts.Token);
    }

    public void SetPreferredMonitor(string? deviceName)
    {
        _preferredMonitor = deviceName;
    }

    public void SetHighFrequencyActive(bool active)
    {
        bool changed = _highFreqActive != active;
        _highFreqActive = active;
        if (changed && active)
        {
            SampleAndPublish();
        }
    }

    public void SampleAndPublish()
    {
        double cpu = _probe.ReadCpuPercent();
        (double ramPct, double ramUsed, double ramTotal) = _probe.ReadMemoryStatus();
        double gpu = _probe.ReadGpuPercent();
        (bool hasBattery, bool isCharging, int batteryPct) = _probe.ReadBatteryStatus();
        int refreshHz = _probe.GetDisplayRefreshRateHz(_preferredMonitor);

        _latest = new SystemTelemetrySnapshot(
            cpu,
            ramPct,
            ramUsed,
            ramTotal,
            gpu,
            hasBattery,
            isCharging,
            batteryPct,
            refreshHz,
            DateTimeOffset.UtcNow);

        _eventBus.Publish(new SystemTelemetryUpdatedEvent(_latest, DateTimeOffset.UtcNow));
        EvaluateBatteryAlerts(hasBattery, isCharging, batteryPct);
    }

    /// <summary>
    /// Evaluates charging plug/unplug transitions and 20% / 10% / 5% low-battery warnings.
    /// </summary>
    public void EvaluateBatteryAlerts(bool hasBattery, bool isCharging, int batteryPercent)
    {
        if (!hasBattery)
        {
            return;
        }

        if (_lastChargingState is { } prevCharging && prevCharging != isCharging)
        {
            string label = isCharging ? $"Charging • {batteryPercent}%" : $"On Battery • {batteryPercent}%";
            string detail = isCharging ? "AC Power Connected" : "Power Adapter Disconnected";
            _eventBus.Publish(new OsdTriggeredEvent(
                OsdKind.Charging,
                batteryPercent / 100f,
                !isCharging,
                label,
                detail,
                DateTimeOffset.UtcNow));
        }

        _lastChargingState = isCharging;

        if (isCharging)
        {
            // Reset crossed thresholds above current charge so future discharges alert properly
            _triggeredLowThresholds.RemoveWhere(t => batteryPercent > t);
        }
        else
        {
            foreach (int threshold in LowBatteryThresholds)
            {
                if (batteryPercent <= threshold &&
                    (_lastBatteryPercent < 0 || _lastBatteryPercent > threshold || !_triggeredLowThresholds.Contains(threshold)) &&
                    _triggeredLowThresholds.Add(threshold))
                {
                    string detail = threshold <= 5 ? "Plug in charger immediately" : "Low battery warning";
                    _eventBus.Publish(new OsdTriggeredEvent(
                        OsdKind.LowBattery,
                        batteryPercent / 100f,
                        true,
                        $"Low Battery {batteryPercent}%",
                        detail,
                        DateTimeOffset.UtcNow));
                    break;
                }
            }
        }

        _lastBatteryPercent = batteryPercent;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        int idleTickCounter = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_highFreqActive)
                {
                    SampleAndPublish();
                    await Task.Delay(1000, ct);
                    idleTickCounter = 0;
                }
                else
                {
                    // When idle, only check lightweight GetSystemPowerStatus every 4s for charging/low-battery alerts
                    idleTickCounter++;
                    if (idleTickCounter >= 4)
                    {
                        idleTickCounter = 0;
                        var (hasBattery, isCharging, pct) = _probe.ReadBatteryStatus();
                        EvaluateBatteryAlerts(hasBattery, isCharging, pct);
                    }
                    await Task.Delay(1000, ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(2000, ct);
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
