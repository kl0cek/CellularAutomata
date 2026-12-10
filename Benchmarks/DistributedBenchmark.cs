using System.Diagnostics;
using System.Globalization;

namespace CellularAutomata;

// Lab 10: wersja rozproszona dla różnej liczby procesów.
//   dotnet run -c Release -- bench-mpi            → siatki 100³ i 150³
//   dotnet run -c Release -- bench-mpi 100 200    → wybrane rozmiary
// Dla każdej liczby procesów P:
//   S(P) = T(1) / T(P)        – przyspieszenie względem wersji rozproszonej na 1 procesie,
//   E(P) = S(P) / P           – efektywność,
//   S vs Lab 8                – względem wersji sekwencyjnej,
//   Lab 9 / Lab 10            – czas wersji wielowątkowej z P wątkami przez czas wersji rozproszonej z P procesami
//                               (> 1 – rozproszona szybsza),
//   Komunikacja               – średni udział czasu w Send/Recv (z czekaniem na innych) w czasie procesu.
// „Zgodne”: CA – siatka identyczna z sekwencyjną; MC – identyczna z Lab 9 z 2P pasami.
// Czas wersji rozproszonej: od wspólnego startu procesów do zebrania wyniku w procesie 0 (bez uruchamiania procesów).
// Mierzy wariant z Lab 10 (Messaging = Basic, zebranie siatki w procesie 0); usprawnienia z Lab 11 – bench-mpi-opt.
// Wyniki: OutputTXT/bench-mpi.csv.
public static class DistributedBenchmark
{
    private const int Repetitions = 3;
    private const int Seed = 1;
    private const string CsvPath = "OutputTXT/bench-mpi.csv";

    private sealed record Row(string Alg, int N, int P, double SeqMs, double Lab9Ms, double Ms, double CommShare,
                              double SentMb, double Memory0Mb, double MemoryOtherMb, bool Same);

    public static void Run(string[] args)
    {
        int[] sizes = args.Length > 0 ? args.Select(int.Parse).ToArray() : new[] { 100, 150 };
        int[] processes = new[] { 1, 2, 3, 4, 6, 8 }.Where(p => p <= Environment.ProcessorCount).ToArray();

        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, processes.Max()), io);

        Console.WriteLine($"Procesor: {Environment.ProcessorCount} rdzeni logicznych. Moore, brzegi periodyczne, seed {Seed}.");
        Console.WriteLine($"CA: 100 zarodków, pas na proces. MC: Q = 50, 20 MCS, 2 pasy na proces. Czas = średnia z {Repetitions} powtórzeń.\n");

        // Punkty odniesienia: wersja sekwencyjna (Lab 8).
        Console.WriteLine("Wersja sekwencyjna (Lab 8)…");
        WarmupLocal();
        var caSeq = new Dictionary<int, (int[] Cells, int Steps, double Ms)>();
        var mcSeqMs = new Dictionary<int, double>();
        foreach (int n in sizes)
        {
            (int[] Cells, int Steps) r = ([], 0);
            double ms = Measure(() => r = FrontierGrainGrowth.Generate(n, n, n, 100, Neighbourhood.Moore, Boundary.Periodic, Seed));
            caSeq[n] = (r.Cells, r.Steps, ms);
            mcSeqMs[n] = Measure(() => FastMonteCarloGrainGrowth.Generate(n, n, n, 50, 20, Neighbourhood.Moore, Boundary.Periodic,
                                                                         1.0, McProposal.Random, Seed));
        }

        var rows = new List<Row>();
        foreach (int p in processes)
        {
            Console.WriteLine($"{p} proc.…");
            using var session = DistributedSession.Launch(p);
            WarmupSession(session);

            foreach (int n in sizes)
            {
                // CA: Lab 9 z p wątkami (czas) i wersja rozproszona (czas + zgodność z sekwencyjną).
                double lab9 = Measure(() => ParallelFrontierGrainGrowth.Generate(n, n, n, 100, Neighbourhood.Moore,
                                                                                 Boundary.Periodic, Seed, p, p));
                var (ms, last) = MeasureDistributed(session, CaConfig(n));
                bool same = last.Steps == caSeq[n].Steps && last.Cells.AsSpan().SequenceEqual(caSeq[n].Cells);
                rows.Add(MakeRow("CA", n, p, caSeq[n].Ms, lab9, ms, last.Stats, same));

                // MC: Lab 9 z p wątkami i 2p pasami – czas i wzorzec zgodności.
                int[] reference = [];
                lab9 = Measure(() => reference = ParallelMonteCarloGrainGrowth.Generate(
                    n, n, n, 50, 20, Neighbourhood.Moore, Boundary.Periodic, 1.0, McProposal.Random, Seed, p, 2 * p));
                (ms, last) = MeasureDistributed(session, McConfig(n));
                rows.Add(MakeRow("MC", n, p, mcSeqMs[n], lab9, ms, last.Stats, last.Cells.AsSpan().SequenceEqual(reference)));
            }
        }

        Print(rows, sizes);
        var csv = new List<string> { "alg;n;processes;seq_ms;lab9_ms;t1_ms;ms;speedup;efficiency;speedup_vs_seq;lab9_vs_lab10;comm_share;sent_mb;mem0_mb;mem_other_mb;same" };
        foreach (var r in rows)
        {
            double t1 = T1(rows, r);
            csv.Add(string.Join(';', r.Alg, r.N, r.P, F(r.SeqMs), F(r.Lab9Ms), F(t1), F(r.Ms), F(t1 / r.Ms), F(t1 / r.Ms / r.P),
                                F(r.SeqMs / r.Ms), F(r.Lab9Ms / r.Ms), F(r.CommShare), F(r.SentMb), F(r.Memory0Mb),
                                F(r.MemoryOtherMb), r.Same ? "TAK" : "NIE"));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(CsvPath)!);
        File.WriteAllLines(CsvPath, csv);
        Console.WriteLine($"\nWyniki: {Path.GetFullPath(CsvPath)}");
    }

    private static void Print(List<Row> rows, int[] sizes)
    {
        Console.WriteLine($"\n{"Algorytm",-9} {"Siatka",7} {"Proc.",6} {"Czas [ms]",10} {"S(P)",7} {"E(P)",7} {"S vs Lab8",10} " +
                          $"{"Lab9/Lab10",11} {"Komunik.",9} {"Wysłane",9} {"Zgodne",7}");
        Console.WriteLine(new string('-', 98));
        foreach (string alg in new[] { "CA", "MC" })
            foreach (int n in sizes)
            {
                var group = rows.Where(r => r.Alg == alg && r.N == n).ToList();
                Console.WriteLine($"{alg,-9} {$"{n}³",7} {"sekw.",6} {group[0].SeqMs,10:F1} {"",7} {"",7} {"1,00×",10}");
                foreach (var r in group)
                {
                    double t1 = T1(rows, r), speedup = t1 / r.Ms;
                    Console.WriteLine($"{alg,-9} {$"{n}³",7} {r.P,6} {r.Ms,10:F1} {speedup,6:F2}× {speedup / r.P,7:P0} " +
                                      $"{r.SeqMs / r.Ms,9:F2}× {r.Lab9Ms / r.Ms,10:F2}× {r.CommShare,9:P0} {r.SentMb,6:F1} MB {(r.Same ? "TAK" : "NIE"),7}");
                }
                Console.WriteLine();
            }
        Console.WriteLine("Lab9/Lab10 – czas wersji wielowątkowej (P wątków) / rozproszonej (P procesów); > 1 – rozproszona szybsza.");
        Console.WriteLine("Komunikacja – średni udział czasu w Send/Recv (z czekaniem na innych procesach).");
    }

    private static double T1(List<Row> rows, Row r) => rows.First(x => x.Alg == r.Alg && x.N == r.N && x.P == 1).Ms;

    private static Row MakeRow(string alg, int n, int p, double seqMs, double lab9Ms, double ms, ProcessStats[] stats, bool same)
    {
        double commShare = stats.Average(s => s.CommMs / s.TotalMs);
        double sent = stats.Sum(s => s.SentMb);
        double memoryOther = stats.Length > 1 ? stats.Skip(1).Average(s => s.MemoryMb) : 0;
        Console.WriteLine($"  {alg} {n}³: {ms:F1} ms (Lab 9: {lab9Ms:F1} ms), komunikacja {commShare:P0}, zgodne: {(same ? "TAK" : "NIE")}");
        return new Row(alg, n, p, seqMs, lab9Ms, ms, commShare, sent, stats[0].MemoryMb, memoryOther, same);
    }

    // Czas procesu 0 od wspólnego startu do zebrania wyniku – średnia z powtórzeń; zwraca też ostatni wynik.
    private static (double Ms, DistributedRun Last) MeasureDistributed(DistributedSession session, SimulationConfig config)
    {
        double total = 0;
        DistributedRun last = null!;
        for (int r = 0; r < Repetitions; r++)
        {
            last = session.Run(config);
            total += last.SimulationMs + last.GatherMs;
        }
        return (total / Repetitions, last);
    }

    private static SimulationConfig CaConfig(int n) => new()
    {
        MorphologyPath = "", SizeX = n, SizeY = n, SizeZ = n, Neighbourhood = Neighbourhood.Moore,
        Boundary = Boundary.Periodic, Nucleons = 100, Seed = Seed,
        Messaging = MpiMessaging.Basic, ParallelOutput = MpiOutput.Gather,
    };

    private static SimulationConfig McConfig(int n, int steps = 20) => new()
    {
        Algorithm = SimulationAlgorithm.MC, MorphologyPath = "", SizeX = n, SizeY = n, SizeZ = n,
        Neighbourhood = Neighbourhood.Moore, Boundary = Boundary.Periodic, States = 50, McSteps = steps, Seed = Seed,
        Messaging = MpiMessaging.Basic, ParallelOutput = MpiOutput.Gather,
    };

    // Pierwsze wywołania kompilują kod (JIT) – w każdym procesie osobno, więc rozgrzewamy też całą grupę.
    private static void WarmupLocal()
    {
        for (int r = 0; r < 3; r++)
        {
            FrontierGrainGrowth.Generate(30, 30, 30, 20, Neighbourhood.Moore, Boundary.Periodic, Seed);
            ParallelFrontierGrainGrowth.Generate(30, 30, 30, 20, Neighbourhood.Moore, Boundary.Periodic, Seed, 4, 4);
            FastMonteCarloGrainGrowth.Generate(30, 30, 30, 50, 5, Neighbourhood.Moore, Boundary.Periodic, 1.0, McProposal.Random, Seed);
            ParallelMonteCarloGrainGrowth.Generate(30, 30, 30, 50, 5, Neighbourhood.Moore, Boundary.Periodic, 1.0,
                                                   McProposal.Random, Seed, 4, 8);
        }
    }

    private static void WarmupSession(DistributedSession session)
    {
        for (int r = 0; r < 3; r++)
        {
            session.Run(CaConfig(32));
            session.Run(McConfig(32, 5));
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
