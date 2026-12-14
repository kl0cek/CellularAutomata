using System.Runtime.InteropServices;

namespace CellularAutomata;

// Lab 12: szczytowe zużycie pamięci głównej przez proces (maksymalny RSS – strony procesu, które były naraz w RAM).
// Odczyt z getrusage (biblioteka systemowa): system pamięta maksimum od startu procesu, więc pomiar ma sens tylko
// w świeżym procesie, który policzył jedną symulację (bench-perf uruchamia do tego osobne procesy mem-probe).
// Process.WorkingSet64 daje tylko bieżącą wartość, a maksimum mogło wypaść w środku symulacji.
public static class ProcessMemory
{
    // struct rusage: dwa timeval (po 16 B = 2 pola long), potem 14 pól long; ru_maxrss to pierwsze z nich (indeks 4).
    private const int RusageLongs = 18, MaxRssField = 4, RusageSelf = 0;

    [DllImport("libc", SetLastError = true)]
    private static extern int getrusage(int who, [Out] long[] usage);

    public static double PeakMb()
    {
        var usage = new long[RusageLongs];
        if (OperatingSystem.IsWindows() || getrusage(RusageSelf, usage) != 0)
            return Environment.WorkingSet / 1e6; // brak getrusage – choć bieżąca wartość
        long maxRss = usage[MaxRssField];
        // macOS podaje bajty, Linux – kilobajty.
        return OperatingSystem.IsMacOS() ? maxRss / 1e6 : maxRss * 1024 / 1e6;
    }
}
