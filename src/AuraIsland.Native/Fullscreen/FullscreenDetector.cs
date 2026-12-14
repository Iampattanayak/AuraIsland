using System.Diagnostics;
using System.Text;
using AuraIsland.Native.Monitors;
using AuraIsland.Native.Win32;

namespace AuraIsland.Native.Fullscreen;

public readonly record struct FullscreenCheckResult(bool IsFullscreen, string? ForegroundProcessName);

/// <summary>
/// Detects exclusive D3D fullscreen games, presentation mode, and borderless fullscreen windows
/// covering the target monitor using SHQueryUserNotificationState + foreground window rect inspection.
/// </summary>
public sealed class FullscreenDetector
{
    private static readonly HashSet<string> IgnoredShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow"
    };

    public FullscreenCheckResult Evaluate(IntPtr ownHwnd, MonitorDescriptor targetMonitor)
    {
        // 1. Check Windows Shell User Notification State (catches D3D exclusive fullscreen & presentation mode)
        if (NativeMethods.SHQueryUserNotificationState(out NativeMethods.QUERY_USER_NOTIFICATION_STATE state) == 0)
        {
            if (state is NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
                or NativeMethods.QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE)
            {
                return new FullscreenCheckResult(true, TryGetForegroundProcessName());
            }
        }

        // 2. Check foreground window rect against target monitor bounds (catches borderless fullscreen & video players)
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero || fgHwnd == ownHwnd)
        {
            return new FullscreenCheckResult(false, null);
        }

        var classNameBuilder = new StringBuilder(128);
        if (NativeMethods.GetClassName(fgHwnd, classNameBuilder, classNameBuilder.Capacity) > 0)
        {
            string className = classNameBuilder.ToString();
            if (IgnoredShellClasses.Contains(className))
            {
                return new FullscreenCheckResult(false, null);
            }
        }

        if (!NativeMethods.GetWindowRect(fgHwnd, out NativeMethods.RECT rect))
        {
            return new FullscreenCheckResult(false, null);
        }

        const int tolerancePx = 2;
        bool coversTargetMonitor =
            rect.Left <= targetMonitor.LeftPx + tolerancePx &&
            rect.Top <= targetMonitor.TopPx + tolerancePx &&
            rect.Right >= targetMonitor.LeftPx + targetMonitor.WidthPx - tolerancePx &&
            rect.Bottom >= targetMonitor.TopPx + targetMonitor.HeightPx - tolerancePx;

        if (coversTargetMonitor)
        {
            return new FullscreenCheckResult(true, TryGetForegroundProcessName(fgHwnd));
        }

        return new FullscreenCheckResult(false, null);
    }

    private static string? TryGetForegroundProcessName(IntPtr hwnd = default)
    {
        try
        {
            IntPtr target = hwnd == IntPtr.Zero ? NativeMethods.GetForegroundWindow() : hwnd;
            if (target == IntPtr.Zero)
            {
                return null;
            }

            NativeMethods.GetWindowThreadProcessId(target, out uint pid);
            if (pid == 0)
            {
                return null;
            }

            using Process proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }
}
