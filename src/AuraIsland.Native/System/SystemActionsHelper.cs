using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AuraIsland.Native.Power;

/// <summary>
/// OS-level system commands (Lock, Sleep, Autostart registry entry).
/// </summary>
public static class SystemActionsHelper
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "AuraIsland";

    public static void LockWorkstation() => LockWorkStation();

    public static void SleepSystem() => SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);

    public static void SetStartWithWindows(bool enabled, string? executablePath)
    {
        try
        {
            using RegistryKey? key = enabled
                ? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                : Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (enabled && !string.IsNullOrWhiteSpace(executablePath))
            {
                key.SetValue(AppValueName, $"\"{executablePath}\"");
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
