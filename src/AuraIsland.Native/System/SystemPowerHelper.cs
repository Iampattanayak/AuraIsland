using System.Runtime.InteropServices;

namespace AuraIsland.Native.Power;

public readonly record struct BatteryStatusInfo(
    bool HasBattery,
    bool IsCharging,
    int BatteryPercent);

/// <summary>
/// Reads Windows battery and AC power state via kernel32 GetSystemPowerStatus without WinForms.
/// </summary>
public static partial class SystemPowerHelper
{
    public static BatteryStatusInfo GetBatteryStatus()
    {
        if (!GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
        {
            return new BatteryStatusInfo(false, true, 100);
        }

        bool hasBattery = (status.BatteryFlag & 128) == 0;
        bool isCharging = status.ACLineStatus == 1 || (status.BatteryFlag & 8) != 0;
        int percent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : 100;
        return new BatteryStatusInfo(hasBattery, isCharging, percent);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}
