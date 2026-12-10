using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace CellularAutomata;

// Lab 11: usprawnienia wersji rozproszonej dla 1–8 procesów.
//   dotnet run -c Release -- bench-mpi-opt            → siatki 100³ i 150³
//   dotnet run -c Release -- bench-mpi-opt 100 200    → wybrane rozmiary
//
// 1. Komunikaty: Basic (Lab 10: całe warstwy, Allgather przez proces 0) vs Packed (Lab 11: tylko zmienione komórki,
//    Allgather bez pośrednika, odbiór warstw w trakcie liczenia). Czas samej symulacji, przesłane dane, udział
//    komunikacji. „Zgodne”: CA – identyczne z sekwencyjną, MC – Packed identyczne z Basic.
// 2. Zapis mikrostruktury CA: Gather (Lab 10: zebranie siatki w procesie 0 + zapis przez proces 0) vs SharedFile
//    (wszystkie procesy do jednego pliku, każdy w swoje miejsce) vs FilePerProcess (plik na proces).
//    „Zgodne”: md5 pliku (albo sklejonych części) = md5 pliku z wersji sekwencyjnej. Czas zapisu = mediana z 5 powtórzeń.
//    Zapis trafia do pamięci podręcznej systemu (page cache) – mierzymy formatowanie i przekazanie danych systemowi,
//    nie fizyczny zapis na dysk.
// Wyniki: OutputTXT/bench-mpi-msg.csv, OutputTXT/bench-mpi-io.csv.
public static class DistributedOptBenchmark
{
    private const int Repetitions = 3;
    private const int IoRepetitions = 5; // zapis: mediana – pojedyncze opóźnienia dysku nie psują wyniku
    private const int Seed = 1;
    private const string MsgCsv = "OutputTXT/bench-mpi-msg.csv";
    private const string IoCsv = "OutputTXT/bench-mpi-io.csv";
    private const string TempDir = "OutputTXT/lab11/tmp";

    private sealed record MsgRow(string Alg, int N, int P, double BasicMs, double PackedMs, double BasicMb, double PackedMb,
                                 double BasicComm, double PackedComm, double BasicSend, double PackedSend, bool Same);

    private sealed record IoRow(int N, int P, double GatherMs, double SharedMs, double PerProcessMs, double Mb,
                                bool SameShared, bool SameParts);

    public static void Run(string[] args)
    {
        int[] sizes = args.Length > 0 ? args.Select(int.Parse).ToArray() : new[] { 100, 150 };
        int[] processes = new[] { 1, 2, 3, 4, 6, 8 }.Where(p => p <= Environment.ProcessorCount).ToArray();
        Directory.CreateDirectory(TempDir);

        Console.WriteLine($"Procesor: {Environment.ProcessorCount} rdzeni logicznych. Moore, brzegi periodyczne, seed {Seed}.");
        Console.WriteLine($"CA: 100 zarodków. MC: Q = 50, 20 MCS, 2 pasy na proces. Czas symulacji = średnia z {Repetitions}, " +
                          $"zapisu = mediana z {IoRepetitions} powtórzeń.\n");

        // Wzorce: CA sekwencyjnie (siatka + md5 pliku zapisanego sekwencyjnie).
        Console.WriteLine("Wersja sekwencyjna (wzorce)…");
        var caSeq = new Dictionary<int, (int[] Cells, int Steps, byte[] FileMd5)>();
        foreach (int n in sizes)
        {
            var (cells, steps) = FrontierGrainGrowth.Generate(n, n, n, 100, Neighbourhood.Moore, Boundary.Periodic, Seed);
            string path = Path.Combine(TempDir, "seq.txt");
            ResultWriter.WriteMorphologyFast(path, n, n, n, cells);
            caSeq[n] = (cells, steps, Md5([path]));
            File.Delete(path);
        }

        var msgRows = new List<MsgRow>();
        var ioRows = new List<IoRow>();
        foreach (int p in processes)
        {
            Console.WriteLine($"{p} proc.…");
            using var session = DistributedSession.Launch(p);
            for (int r = 0; r < 3; r++) // rozgrzewka (JIT w każdym procesie)
            {
                session.Run(CaConfig(32, MpiMessaging.Packed));
                session.Run(CaConfig(32, MpiMessaging.Basic));
                session.Run(McConfig(32, MpiMessaging.Packed, 5));
                session.Run(McConfig(32, MpiMessaging.Basic, 5));
                string warm = Path.Combine(TempDir, "warmup.txt");
                session.Run(CaConfig(32, MpiMessaging.Packed, MpiOutput.SharedFile, warm));
                session.Run(CaConfig(32, MpiMessaging.Packed, MpiOutput.FilePerProcess, warm));
            }

            foreach (int n in sizes)
            {
                // 1. Komunikaty.
                var caBasic = Measure(session, CaConfig(n, MpiMessaging.Basic));
                var caPacked = Measure(session, CaConfig(n, MpiMessaging.Packed));
                bool caSame = SameAs(caBasic.Last, caSeq[n]) && SameAs(caPacked.Last, caSeq[n]);
                msgRows.Add(MsgRowOf("CA", n, p, caBasic, caPacked, caSame));

                var mcBasic = Measure(session, McConfig(n, MpiMessaging.Basic));
                var mcPacked = Measure(session, McConfig(n, MpiMessaging.Packed));
                msgRows.Add(MsgRowOf("MC", n, p, mcBasic, mcPacked, mcBasic.Last.Cells.AsSpan().SequenceEqual(mcPacked.Last.Cells)));

                // 2. Zapis.
                string path = Path.Combine(TempDir, "Micro.txt");
                var gatherMs = new List<double>();
                var sharedMs = new List<double>();
                var partsMs = new List<double>();
                double mb = 0;
                bool sameShared = true, sameParts = true;
                for (int r = 0; r < IoRepetitions; r++)
                {
                    var run = session.Run(CaConfig(n, MpiMessaging.Packed, MpiOutput.Gather, path));
                    var file = ResultWriter.WriteMorphologyFast(path, n, n, n, run.Cells);
                    gatherMs.Add(run.GatherMs + file.CreateMs + file.WriteMs);
                    File.Delete(path);

                    run = session.Run(CaConfig(n, MpiMessaging.Packed, MpiOutput.SharedFile, path));
                    sharedMs.Add(run.File!.Value.CreateMs + run.File.Value.WriteMs);
                    mb = run.File.Value.Bytes / 1e6;
                    sameShared &= Md5([path]).AsSpan().SequenceEqual(caSeq[n].FileMd5);
                    File.Delete(path);

                    run = session.Run(CaConfig(n, MpiMessaging.Packed, MpiOutput.FilePerProcess, path));
                    partsMs.Add(run.File!.Value.CreateMs + run.File.Value.WriteMs);
                    var parts = Enumerable.Range(0, p).Select(k => ParallelFileWriter.PartPath(path, k)).ToArray();
                    sameParts &= Md5(parts).AsSpan().SequenceEqual(caSeq[n].FileMd5);
                    foreach (string part in parts)
                        File.Delete(part);
                }
                var io = new IoRow(n, p, Median(gatherMs), Median(sharedMs), Median(partsMs), mb, sameShared, sameParts);
                ioRows.Add(io);
                Console.WriteLine($"  zapis {n}³: proces 0 {io.GatherMs:F1} ms, jeden plik {io.SharedMs:F1} ms, " +
                                  $"plik na proces {io.PerProcessMs:F1} ms, zgodne: {(sameShared && sameParts ? "TAK" : "NIE")}");
            }
        }
        Directory.Delete(TempDir, recursive: true);

        Print(msgRows, ioRows, sizes);
        WriteCsv(msgRows, ioRows);
    }

    private static void Print(List<MsgRow> msgRows, List<IoRow> ioRows, int[] sizes)
    {
        Console.WriteLine($"\n1. Komunikaty: Basic (Lab 10) vs Packed (Lab 11) – czas symulacji");
        Console.WriteLine($"{"Algorytm",-9} {"Siatka",7} {"Proc.",6} {"Basic [ms]",11} {"Packed [ms]",12} {"Zysk",7} " +
                          $"{"Wysłane B→P [MB]",18} {"Komunik. B→P",14} {"Wysyłanie B→P",15} {"Zgodne",7}");
        Console.WriteLine(new string('-', 114));
        foreach (string alg in new[] { "CA", "MC" })
            foreach (int n in sizes)
            {
                foreach (var r in msgRows.Where(r => r.Alg == alg && r.N == n))
                    Console.WriteLine($"{alg,-9} {$"{n}³",7} {r.P,6} {r.BasicMs,11:F1} {r.PackedMs,12:F1} {r.BasicMs / r.PackedMs,6:F2}× " +
                                      $"{$"{r.BasicMb:F1} → {r.PackedMb:F2}",18} {$"{r.BasicComm:P0} → {r.PackedComm:P0}",14} " +
                                      $"{$"{r.BasicSend:P1} → {r.PackedSend:P1}",15} {(r.Same ? "TAK" : "NIE"),7}");
                Console.WriteLine();
            }
        Console.WriteLine("Komunikacja – średni udział czasu w Send/Recv (z czekaniem na innych procesach); " +
                          "wysyłanie – udział samego przekazania danych do gniazda.");

        Console.WriteLine($"\n2. Zapis mikrostruktury CA – czas [ms]");
        Console.WriteLine($"{"Siatka",7} {"Proc.",6} {"Plik [MB]",10} {"Proces 0 (Lab 10)",18} {"Jeden plik",11} {"Plik/proces",12} {"Zysk",7} {"Zgodne",7}");
        Console.WriteLine(new string('-', 86));
        foreach (int n in sizes)
        {
            foreach (var r in ioRows.Where(r => r.N == n))
                Console.WriteLine($"{$"{n}³",7} {r.P,6} {r.Mb,10:F1} {r.GatherMs,18:F1} {r.SharedMs,11:F1} {r.PerProcessMs,12:F1} " +
                                  $"{r.GatherMs / r.SharedMs,6:F2}× {(r.SameShared && r.SameParts ? "TAK" : "NIE"),7}");
            Console.WriteLine();
        }
        Console.WriteLine("Proces 0 = zebranie siatki + zapis przez proces 0. Zysk = proces 0 / jeden plik. " +
                          "Zgodne = md5 pliku (i sklejonych części) jak z wersji sekwencyjnej.");
    }

    private static void WriteCsv(List<MsgRow> msgRows, List<IoRow> ioRows)
    {
        var msg = new List<string> { "alg;n;processes;basic_ms;packed_ms;gain;basic_mb;packed_mb;basic_comm;packed_comm;basic_send;packed_send;same" };
        msg.AddRange(msgRows.Select(r => string.Join(';', r.Alg, r.N, r.P, F(r.BasicMs), F(r.PackedMs), F(r.BasicMs / r.PackedMs),
                                                     F(r.BasicMb), F(r.PackedMb), F(r.BasicComm), F(r.PackedComm),
                                                     F(r.BasicSend), F(r.PackedSend), r.Same ? "TAK" : "NIE")));
        var io = new List<string> { "n;processes;file_mb;gather_write_ms;shared_ms;per_process_ms;gain;same" };
        io.AddRange(ioRows.Select(r => string.Join(';', r.N, r.P, F(r.Mb), F(r.GatherMs), F(r.SharedMs), F(r.PerProcessMs),
                                                   F(r.GatherMs / r.SharedMs), r.SameShared && r.SameParts ? "TAK" : "NIE")));
        File.WriteAllLines(MsgCsv, msg);
        File.WriteAllLines(IoCsv, io);
        Console.WriteLine($"\nWyniki: {Path.GetFullPath(MsgCsv)}, {Path.GetFullPath(IoCsv)}");
    }

    private static MsgRow MsgRowOf(string alg, int n, int p, Measured basic, Measured packed, bool same)
    {
        var row = new MsgRow(alg, n, p, basic.Ms, packed.Ms, basic.SentMb, packed.SentMb, basic.CommShare, packed.CommShare,
                             basic.SendShare, packed.SendShare, same);
        Console.WriteLine($"  {alg} {n}³: Basic {row.BasicMs:F1} ms ({row.BasicMb:F1} MB), Packed {row.PackedMs:F1} ms " +
                          $"({row.PackedMb:F2} MB), zgodne: {(same ? "TAK" : "NIE")}");
        return row;
    }

    private sealed record Measured(double Ms, double SentMb, double CommShare, double SendShare, DistributedRun Last);

    // Czas samej symulacji (od wspólnego startu, bez zebrania i zapisu) – średnia z powtórzeń.
    private static Measured Measure(DistributedSession session, SimulationConfig config)
    {
        double ms = 0, sent = 0, comm = 0, send = 0;
        DistributedRun last = null!;
        for (int r = 0; r < Repetitions; r++)
        {
            last = session.Run(config);
            ms += last.SimulationMs;
            sent += last.Stats.Sum(s => s.SentMb);
            comm += last.Stats.Average(s => s.CommMs / s.TotalMs);
            send += last.Stats.Average(s => s.SendMs / s.TotalMs);
        }
        return new Measured(ms / Repetitions, sent / Repetitions, comm / Repetitions, send / Repetitions, last);
    }

    private static bool SameAs(DistributedRun run, (int[] Cells, int Steps, byte[] FileMd5) reference) =>
        run.Steps == reference.Steps && run.Cells.AsSpan().SequenceEqual(reference.Cells);

    // md5 plików sklejonych po kolei (jeden plik – po prostu jego md5).
    private static byte[] Md5(string[] paths)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = new byte[1 << 20];
        foreach (string path in paths)
        {
            using var stream = File.OpenRead(path);
            int read;
            while ((read = stream.Read(buffer)) > 0)
                md5.AppendData(buffer, 0, read);
        }
        return md5.GetHashAndReset();
    }

    private static SimulationConfig CaConfig(int n, MpiMessaging messaging, MpiOutput output = MpiOutput.Gather,
                                             string path = "") => new()
    {
        MorphologyPath = path, SizeX = n, SizeY = n, SizeZ = n, Neighbourhood = Neighbourhood.Moore,
        Boundary = Boundary.Periodic, Nucleons = 100, Seed = Seed, Messaging = messaging, ParallelOutput = output,
    };

    private static SimulationConfig McConfig(int n, MpiMessaging messaging, int steps = 20) => new()
    {
        Algorithm = SimulationAlgorithm.MC, MorphologyPath = "", SizeX = n, SizeY = n, SizeZ = n,
        Neighbourhood = Neighbourhood.Moore, Boundary = Boundary.Periodic, States = 50, McSteps = steps, Seed = Seed,
        Messaging = messaging, ParallelOutput = MpiOutput.Gather,
    };

    private static double Median(List<double> values)
    {
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    private static string F(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
}
