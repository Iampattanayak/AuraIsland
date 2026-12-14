using System.Runtime.InteropServices;
using AuraIsland.Native.Win32;

namespace AuraIsland.Native.Monitors;

public sealed record MonitorDescriptor(
    string DeviceName,
    bool IsPrimary,
    int LeftPx,
    int TopPx,
    int WidthPx,
    int HeightPx,
    double DpiScale)
{
    public double LeftDip => LeftPx / DpiScale;
    public double TopDip => TopPx / DpiScale;
    public double WidthDip => WidthPx / DpiScale;
    public double HeightDip => HeightPx / DpiScale;
}

/// <summary>
/// Enumerates connected monitors and computes per-monitor DPI scale factors for crisp overlay placement.
/// </summary>
public static class MonitorManager
{
    private const uint MONITORINFOF_PRIMARY = 0x00000001;

    public static IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        var monitors = new List<MonitorDescriptor>();

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
        {
            var info = new NativeMethods.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
            };

            if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
            {
                double dpiScale = 1.0;
                if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                {
                    dpiScale = dpiX / 96.0;
                }

                monitors.Add(new MonitorDescriptor(
                    info.szDevice.TrimEnd('\0'),
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    info.rcMonitor.Left,
                    info.rcMonitor.Top,
                    info.rcMonitor.Width,
                    info.rcMonitor.Height,
                    dpiScale));
            }

            return true;
        }, IntPtr.Zero);

        return monitors;
    }

    public static MonitorDescriptor GetTargetMonitor(string? preferredDeviceName)
    {
        IReadOnlyList<MonitorDescriptor> monitors = GetMonitors();
        if (monitors.Count == 0)
        {
            return new MonitorDescriptor("PRIMARY", true, 0, 0, 1920, 1080, 1.0);
        }

        if (!string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            MonitorDescriptor? match = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, preferredDeviceName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }
}
