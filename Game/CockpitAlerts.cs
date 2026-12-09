using SE2Core;

namespace SE2TARIAN.Game;

internal static class CockpitAlerts
{
    private const int Ground = 1, Traffic = 2;
    private static int _enabled = Ground | Traffic;

    internal static bool GpwsEnabled => (Volatile.Read(ref _enabled) & Ground) != 0;
    internal static bool TcasEnabled => (Volatile.Read(ref _enabled) & Traffic) != 0;
    internal static void ToggleGpws() => Toggle(Ground);
    internal static void ToggleTcas() => Toggle(Traffic);
    internal static void ToggleBoth() => Toggle(Ground | Traffic);

    private static void Toggle(int mask)
    {
        int before, after;
        do
        {
            before = Volatile.Read(ref _enabled);
            after = (before & mask) == 0 ? before | mask : before & ~mask;
        }
        while (Interlocked.CompareExchange(ref _enabled, after, before) != before);

        Log.Write($"Cockpit alerts · GPWS {(GpwsEnabled ? "on" : "off")} · TCAS {(TcasEnabled ? "on" : "off")}");
    }
}
