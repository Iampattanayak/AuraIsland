using System.Runtime.InteropServices;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;

namespace AuraIsland.Native.Hardware;

/// <summary>
/// Reads and adjusts monitor brightness via WMI (WmiMonitorBrightness for laptops)
/// with a DDC/CI (dxva2.dll GetMonitorBrightness / SetVCPFeature) fallback for external monitors.
/// </summary>
public sealed class BrightnessService
{
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const byte VCP_LUMINANCE = 0x10;

    private readonly IEventBus _eventBus;
    private int _lastBrightness = -1;

    public BrightnessService(IEventBus eventBus)
    {
        _eventBus = eventBus;
        _lastBrightness = TryReadBrightnessPercent();
    }

    public int CurrentBrightnessPercent => _lastBrightness < 0 ? 100 : _lastBrightness;

    /// <summary>
    /// Polls brightness safely and emits OsdTriggeredEvent only when an actual change occurred.
    /// </summary>
    public void PollAndNotifyIfChanged()
    {
        int current = TryReadBrightnessPercent();
        if (current < 0)
        {
            return;
        }

        if (_lastBrightness >= 0 && current != _lastBrightness)
        {
            _lastBrightness = current;
            _eventBus.Publish(new OsdTriggeredEvent(
                OsdKind.Brightness,
                current / 100f,
                false,
                $"Brightness {current}%",
                null,
                DateTimeOffset.UtcNow));
        }
        else if (_lastBrightness < 0)
        {
            _lastBrightness = current;
        }
    }

    public bool SetBrightnessPercent(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        if (TrySetWmiBrightness(clamped) || TrySetDdcCiBrightness(clamped))
        {
            _lastBrightness = clamped;
            _eventBus.Publish(new OsdTriggeredEvent(
                OsdKind.Brightness,
                clamped / 100f,
                false,
                $"Brightness {clamped}%",
                null,
                DateTimeOffset.UtcNow));
            return true;
        }

        return false;
    }

    private static int TryReadBrightnessPercent()
    {
        int wmi = TryReadWmiBrightness();
        if (wmi >= 0)
        {
            return wmi;
        }

        return TryReadDdcCiBrightness();
    }

    private static int TryReadWmiBrightness()
    {
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
            {
                return -1;
            }

            dynamic? locator = Activator.CreateInstance(locatorType);
            if (locator is null)
            {
                return -1;
            }

            dynamic services = locator.ConnectServer(".", @"root\WMI");
            dynamic items = services.ExecQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness");
            foreach (dynamic item in items)
            {
                int val = Convert.ToInt32(item.CurrentBrightness);
                return Math.Clamp(val, 0, 100);
            }
        }
        catch
        {
        }

        return -1;
    }

    private static bool TrySetWmiBrightness(int percent)
    {
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null)
            {
                return false;
            }

            dynamic? locator = Activator.CreateInstance(locatorType);
            if (locator is null)
            {
                return false;
            }

            dynamic services = locator.ConnectServer(".", @"root\WMI");
            dynamic items = services.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (dynamic item in items)
            {
                item.WmiSetBrightness(1, (byte)percent);
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static int TryReadDdcCiBrightness()
    {
        IntPtr hMonitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        if (hMonitor == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
        {
            return -1;
        }

        var monitors = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
        {
            return -1;
        }

        try
        {
            if (GetMonitorBrightness(monitors[0].hPhysicalMonitor, out uint min, out uint current, out uint max) && max > min)
            {
                return (int)Math.Round(((double)(current - min) / (max - min)) * 100.0);
            }
        }
        catch
        {
        }
        finally
        {
            DestroyPhysicalMonitors(count, monitors);
        }

        return -1;
    }

    private static bool TrySetDdcCiBrightness(int percent)
    {
        IntPtr hMonitor = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        if (hMonitor == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
        {
            return false;
        }

        var monitors = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
        {
            return false;
        }

        try
        {
            return SetVCPFeature(monitors[0].hPhysicalMonitor, VCP_LUMINANCE, (uint)percent);
        }
        catch
        {
            return false;
        }
        finally
        {
            DestroyPhysicalMonitors(count, monitors);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);
}
