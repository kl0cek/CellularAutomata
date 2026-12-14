using System.Runtime.InteropServices;

namespace CellularAutomata;

// Lab 11: typy wiadomości między procesami – struktury o stałym układzie w pamięci, wysyłane przez Comm.Send<T>
// (odpowiednik MPI_Type_create_struct + MPI_Type_commit). Pola tylko typów prostych, bez referencji.

// Zarodek CA: indeks komórki (globalny) i ID ziarna. Proces 0 rozsyła każdemu procesowi zarodki z jego pasa.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Nucleus(int Index, int Id);

// Zmieniona komórka warstwy brzegowej: pozycja w warstwie i nowa wartość. Spakowana wymiana warstw wysyła tylko te.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct CellChange(int Offset, int Value);

// Wynik jednego pasa MC w jednym kroku MCS: liczba przyjętych zmian i zmiana energii (int + double, jak w przykładzie
// z zajęć: struktura z polami różnych typów).
[StructLayout(LayoutKind.Sequential)]
public readonly record struct McSlabStep(int Accepted, double DeltaE);

// Statystyki jednego procesu po symulacji: ile warstw liczył, ile trwało (razem, w komunikacji, w samym wysyłaniu),
// ile wysłał, ile pamięci zajmował (zestaw roboczy procesu po symulacji) i szczytowe zużycie pamięci (Lab 12: maksymalny
// RSS od startu procesu – po zebraniu siatki, więc w procesie 0 z całą siatką). Zbierane w procesie 0 jednym Gather<ProcessStats>.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct ProcessStats(int Rank, int Layers, double TotalMs, double CommMs, double SendMs,
                                           double SentMb, double MemoryMb, double PeakMb = 0);
