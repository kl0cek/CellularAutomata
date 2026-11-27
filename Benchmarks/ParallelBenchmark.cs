using System.Diagnostics;
using System.Globalization;

namespace CellularAutomata;

// Lab 9: wersja wielowątkowa dla różnej liczby wątków.
//   dotnet run -c Release -- bench-par            → siatki 100³ i 150³
//   dotnet run -c Release -- bench-par 100 200    → wybrane rozmiary
// Dla każdej liczby wątków p:
//   S(p) = T(1) / T(p)  – przyspieszenie względem tej samej wersji na 1 wątku,
//   E(p) = S(p) / p     – efektywność,
//   S_seq(p) = T_seq / T(p) – przyspieszenie względem wersji sekwencyjnej z Lab 8.
// „Zgodne”: CA – siatka identyczna z sekwencyjną; MC – identyczna z wynikiem na 1 wątku (ta sama liczba pasów).
// Wyniki: OutputTXT/bench-par.csv (czasy) i OutputTXT/bench-par-mc.csv (MC: energia i ziarna vs sekwencyjna).
public static class ParallelBenchmark
{
    private const int Repetitions = 3;
    private const int Seed = 1;
    private const int McSlabs = 16; // stała liczba pasów MC – wtedy wynik nie zależy od liczby wątków
    private const Neighbourhood Moore = Neighbourhood.Moore;
    private const Boundary Periodic = Boundary.Periodic;
    private const string CsvPath = "OutputTXT/bench-par.csv";
    private const string McCsvPath = "OutputTXT/bench-par-mc.csv";

    private static readonly List<string> Csv = new() { "alg;n;threads;slabs;seq_ms;t1_ms;ms;speedup;efficiency;speedup_vs_seq;same" };
    private static readonly List<string> McCsv = new() { "n;slabs;seq_energy;slab_energy;seq_grains;slab_grains" };

    public static void Run(string[] args)
    {
        int[] sizes = args.Length > 0 ? args.Select(int.Parse).ToArray() : new[] { 100, 150 };
        int[] threads = new[] { 1, 2, 3, 4, 6, 8 }.Where(t => t <= Environment.ProcessorCount).ToArray();

        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, threads.Max()), io);
        Warmup();

        Console.WriteLine($"Procesor: {Environment.ProcessorCount} rdzeni logicznych. Moore, brzegi periodyczne, seed {Seed}.");
        Console.WriteLine($"CA: 100 zarodków, pas na wątek. MC: Q = 50, 20 MCS, {McSlabs} pasów (stała liczba). Czas = średnia z {Repetitions} powtórzeń.\n");
        Console.WriteLine($"{"Algorytm",-9} {"Siatka",7} {"Wątki",6} {"Czas [ms]",10} {"S(p)",7} {"E(p)",7} {"S vs Lab8",10} {"Zgodne",7}");
        Console.WriteLine(new string('-', 70));

        foreach (int n in sizes)
        {
            // CA: punkt odniesienia – wersja sekwencyjna z Lab 8.
            (int[] Cells, int Steps) caSeq = (Array.Empty<int>(), 0);
            double caSeqMs = Measure(() => caSeq = FrontierGrainGrowth.Generate(n, n, n, 100, Moore, Periodic, Seed));
            Console.WriteLine($"{"CA",-9} {$"{n}³",7} {"sekw.",6} {caSeqMs,10:F1} {"",7} {"",7} {"1,00×",10}");

            double caT1 = 0;
            foreach (int p in threads)
            {
                (int[] Cells, int Steps) result = (Array.Empty<int>(), 0);
                double ms = Measure(() => result = ParallelFrontierGrainGrowth.Generate(n, n, n, 100, Moore, Periodic, Seed, p, p));
                if (p == 1) caT1 = ms;
                bool same = result.Steps == caSeq.Steps && result.Cells.AsSpan().SequenceEqual(caSeq.Cells);
                Row("CA", n, p, p, caSeqMs, caT1, ms, same);
            }
            Console.WriteLine();

            // MC: sekwencyjna (Lab 8) do porównania czasu i statystyk; pasy – 1 wątek jako odniesienie zgodności.
            int slabs = Math.Min(McSlabs, n % 2 == 0 ? n : n - 1);
            int[] mcSeq = Array.Empty<int>();
            var seqLog = new SimulationLog();
            double mcSeqMs = Measure(() =>
            {
                seqLog = new SimulationLog();
                mcSeq = FastMonteCarloGrainGrowth.Generate(n, n, n, 50, 20, Moore, Periodic, 1.0, McProposal.Random, Seed, seqLog);
            });
            Console.WriteLine($"{"MC",-9} {$"{n}³",7} {"sekw.",6} {mcSeqMs,10:F1} {"",7} {"",7} {"1,00×",10}");

            double mcT1 = 0;
            int[] mcRef = Array.Empty<int>();
            var refLog = new SimulationLog();
            foreach (int p in threads)
            {
                int[] result = Array.Empty<int>();
                var log = new SimulationLog();
                double ms = Measure(() =>
                {
                    log = new SimulationLog();
                    result = ParallelMonteCarloGrainGrowth.Generate(n, n, n, 50, 20, Moore, Periodic, 1.0, McProposal.Random,
                                                                    Seed, p, slabs, log);
                });
                if (p == 1) { mcT1 = ms; mcRef = result; refLog = log; }
                Row("MC", n, p, slabs, mcSeqMs, mcT1, ms, result.AsSpan().SequenceEqual(mcRef));
            }

            // MC na pasach daje inną mikrostrukturę – porównujemy statystyki z wersją sekwencyjną.
            double seqEnergy = seqLog.McSteps[^1].Energy, slabEnergy = refLog.McSteps[^1].Energy;
            int seqGrains = GrainAnalysis.CountGrainsFast(mcSeq, n, n, n, Moore, Periodic);
            int slabGrains = GrainAnalysis.CountGrainsFast(mcRef, n, n, n, Moore, Periodic);
            Console.WriteLine($"  MC {n}³ – sekwencyjna vs pasy: energia końcowa {seqEnergy:N0} vs {slabEnergy:N0} " +
                              $"({(slabEnergy - seqEnergy) / seqEnergy:+0.00%;-0.00%}), ziarna {seqGrains:N0} vs {slabGrains:N0} " +
                              $"({(double)(slabGrains - seqGrains) / seqGrains:+0.00%;-0.00%})\n");
            McCsv.Add(string.Join(';', n, slabs, F(seqEnergy), F(slabEnergy), seqGrains, slabGrains));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(CsvPath)!);
        File.WriteAllLines(CsvPath, Csv);
        File.WriteAllLines(McCsvPath, McCsv);
        Console.WriteLine($"Wyniki: {Path.GetFullPath(CsvPath)}, {Path.GetFullPath(McCsvPath)}");
    }

    private static void Row(string alg, int n, int p, int slabs, double seqMs, double t1Ms, double ms, bool same)
    {
        double speedup = t1Ms / ms, efficiency = speedup / p, vsSeq = seqMs / ms;
        Console.WriteLine($"{alg,-9} {$"{n}³",7} {p,6} {ms,10:F1} {speedup,6:F2}× {efficiency,7:P0} {vsSeq,9:F2}× {(same ? "TAK" : "NIE"),7}");
        Csv.Add(string.Join(';', alg, n, p, slabs, F(seqMs), F(t1Ms), F(ms), F(speedup), F(efficiency), F(vsSeq), same ? "TAK" : "NIE"));
    }

    // Pierwsze wywołania kompilują kod (JIT) i budzą wątki puli – poza pomiarem.
    private static void Warmup()
    {
        for (int r = 0; r < 3; r++)
        {
            FrontierGrainGrowth.Generate(30, 30, 30, 20, Moore, Periodic, Seed);
            ParallelFrontierGrainGrowth.Generate(30, 30, 30, 20, Moore, Periodic, Seed, 4, 4);
            FastMonteCarloGrainGrowth.Generate(30, 30, 30, 50, 5, Moore, Periodic, 1.0, McProposal.Random, Seed);
            ParallelMonteCarloGrainGrowth.Generate(30, 30, 30, 50, 5, Moore, Periodic, 1.0, McProposal.Random, Seed, 4, 8);
        }
    }

    private static double Measure(Action action)
    {
        double total = 0;
        for (int r = 0; r < Repetitions; r++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            total += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        return total / Repetitions;
    }

    private static string F(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
}
