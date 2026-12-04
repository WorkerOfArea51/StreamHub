using System.Runtime.InteropServices;

namespace StreamHub.Windows.NativeOS;

/// <summary>
/// Reads native Windows power/battery capabilities via kernel32 GetSystemPowerStatus
/// so the Player Status HUD shows battery only on laptops/tablets and omits it on desktops.
/// </summary>
public static class DevicePowerHelper
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    public static void SetDisplayKeepAwake(bool keepAwake)
    {
        try
        {
            SetThreadExecutionState(keepAwake
                ? (EsContinuous | EsDisplayRequired | EsSystemRequired)
                : EsContinuous);
        }
        catch { }
    }

    public readonly record struct PowerSnapshot(bool HasBattery, int Percent, bool IsCharging);

    public static PowerSnapshot GetPowerSnapshot()
    {
        try
        {
            if (!GetSystemPowerStatus(out var s)) return new PowerSnapshot(false, 0, false);
            // 128 (0x80) = No system battery; 255 = Unknown status
            if ((s.BatteryFlag & 128) != 0 || s.BatteryLifePercent == 255)
                return new PowerSnapshot(false, 0, false);

            var pct = System.Math.Clamp((int)s.BatteryLifePercent, 0, 100);
            var charging = (s.BatteryFlag & 8) != 0 || s.ACLineStatus == 1;
            return new PowerSnapshot(true, pct, charging);
        }
        catch
        {
            return new PowerSnapshot(false, 0, false);
        }
    }
}
