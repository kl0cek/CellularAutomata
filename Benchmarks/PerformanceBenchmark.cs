using System.Diagnostics;
using System.Globalization;

namespace CellularAutomata;

// Lab 12: testy wydajności – przyspieszenie, efektywność, wykorzystanie pamięci głównej i podręcznej.
//   dotnet run -c Release -- bench-perf                  → wszystkie części, siatka 200³ w części 1
//   dotnet run -c Release -- bench-perf strong 150 200   → jedna część (strong | weak | memory | cache), wybrane siatki
//
// 1. strong – stała siatka, P = 1…8 wątków (Lab 9) i procesów (Lab 11: komunikaty spakowane, wynik zebrany w procesie 0):
//    S(P) względem wersji sekwencyjnej (Lab 8) i względem P = 1 tej samej wersji, E(P) = S(P) / P oraz miara Karpa–Flatta
//    e(P) = (1/S − 1/P) / (1 − 1/P) – „część sekwencyjna” wynikająca z pomiaru (prawo Amdahla: S ≤ 1 / (e + (1 − e)/P)).
// 2. weak – siatka rośnie razem z P (160 × 160 × 25P, CA: 20P zarodków), więc każdy wątek/proces ma tyle samo pracy.
//    Efektywność skalowania słabego = T(1) / T(P); idealnie 1 (czas stały).
// 3. memory – szczytowe zużycie RAM (maksymalny RSS). Każdy pomiar w osobnym, świeżym procesie (mem-probe), bo system
//    pamięta maksimum od startu procesu. Wersja rozproszona: każdy proces osobno + suma.
// 4. cache – pośrednio, bez liczników sprzętowych (na macOS dostępne tylko w Instruments z pełnego Xcode):
//    a) opóźnienie pamięci: skoki po tablicy w losowej kolejności (każdy odczyt zależy od poprzedniego) i po kolei –
//       „schody” przy rozmiarach L1 i L2 tej maszyny,
//    b) czas na komórkę w zależności od rozmiaru siatki (CA i MC sekwencyjnie),
//    c) MC na 1 wątku z różną liczbą pasów – im mniejszy pas, tym lepiej mieści się w cache.
// Wyniki: OutputTXT/bench-perf-*.csv (wykresy: scripts/plot_lab12.py).
public static class PerformanceBenchmark
{
    private const int Repetitions = 3;
    private const int Seed = 1;
    private const int Nuclei = 100, States = 50, McSteps = 20;
    private const int WeakXY = 160, WeakLayers = 25, WeakNucleiPerWorker = 20;
    private const int MemoryMcSteps = 2; // zużycie pamięci nie zależy od liczby kroków MCS
    private const int CacheMcSteps = 5;
    private const string Dir = "OutputTXT";

    private static readonly int[] Workers = new[] { 1, 2, 3, 4, 6, 8 }.Where(p => p <= Environment.ProcessorCount).ToArray();
    private static int MaxWorkers => Workers.Max();

    public static void Run(string[] args)
    {
        string part = args.Length > 0 && !int.TryParse(args[0], out _) ? args[0] : "all";
        int[] sizes = args.Where(a => int.TryParse(a, out _)).Select(int.Parse).ToArray();
        if (sizes.Length == 0)
            sizes = [200];
        if (part is not ("all" or "strong" or "weak" or "memory" or "cache"))
            throw new ArgumentException("Użycie: bench-perf [all | strong | weak | memory | cache] [rozmiary siatki]");

        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, MaxWorkers), io);
        Directory.CreateDirectory(Dir);
        Console.WriteLine($"Procesor: {Environment.ProcessorCount} rdzeni logicznych. Moore, brzegi periodyczne, seed {Seed}.");
        Console.WriteLine($"CA: {Nuclei} zarodków. MC: Q = {States}, {McSteps} MCS, 2 pasy na wątek/proces. " +
                          $"Czas = średnia z {Repetitions} powtórzeń.\n");

        if (part is "all" or "strong")
            Strong(sizes);
        if (part is "all" or "weak")
            Weak();
        if (part is "all" or "memory")
            Memory();
        if (part is "all" or "cache")
            Cache();
    }

    // ---------------- 1. Przyspieszenie i efektywność (stała siatka) ----------------

    private sealed record ScalingRow(string Alg, int N, string Variant, int P, double SeqMs, double Ms, bool Same);

    private static void Strong(int[] sizes)
    {
        Console.WriteLine("== 1. Przyspieszenie i efektywność – stała siatka ==");
        WarmupLocal();
        var caSeq = new Dictionary<int, (int[] Cells, int Steps, double Ms)>();
        var mcSeq = new Dictionary<int, double>();
        foreach (int n in sizes)
        {
            (int[] Cells, int Steps) r = ([], 0);
            double ms = Measure(() => r = FrontierGrainGrowth.Generate(n, n, n, Nuclei, Neighbourhood.Moore, Boundary.Periodic, Seed));
            caSeq[n] = (r.Cells, r.Steps, ms);
            mcSeq[n] = Measure(() => FastMonteCarloGrainGrowth.Generate(n, n, n, States, McSteps, Neighbourhood.Moore,
                                                                        Boundary.Periodic, 1.0, McProposal.Random, Seed));
            Console.WriteLine($"  sekwencyjnie {n}³: CA {ms:F1} ms, MC {mcSeq[n]:F1} ms");
        }

        var rows = new List<ScalingRow>();
        foreach (int p in Workers)
        {
            Console.WriteLine($"P = {p}…");
            using var session = DistributedSession.Launch(p);
            WarmupSession(session);
            foreach (int n in sizes)
            {
                // Na przemian wątki i procesy – obie wersje mierzone w podobnym stanie maszyny (temperatura, tło).
                (int[] Cells, int Steps) ca = ([], 0);
                double ms = Measure(() => ca = ParallelFrontierGrainGrowth.Generate(n, n, n, Nuclei, Neighbourhood.Moore,
                                                                                    Boundary.Periodic, Seed, p, p));
                rows.Add(Report(new ScalingRow("CA", n, "threads", p, caSeq[n].Ms, ms, SameCa(ca.Cells, ca.Steps, caSeq[n]))));
                var (dms, run) = MeasureDistributed(session, CaConfig(n, n, n, Nuclei));
                rows.Add(Report(new ScalingRow("CA", n, "processes", p, caSeq[n].Ms, dms, SameCa(run.Cells, run.Steps, caSeq[n]))));

                int[] mc = [];
                ms = Measure(() => mc = ParallelMonteCarloGrainGrowth.Generate(n, n, n, States, McSteps, Neighbourhood.Moore,
                                                                              Boundary.Periodic, 1.0, McProposal.Random, Seed, p, 2 * p));
                (dms, run) = MeasureDistributed(session, McConfig(n, n, n, McSteps));
                bool same = run.Cells.AsSpan().SequenceEqual(mc); // MC: procesy = Lab 9 z 2P pasami
                rows.Add(Report(new ScalingRow("MC", n, "threads", p, mcSeq[n], ms, same)));
                rows.Add(Report(new ScalingRow("MC", n, "processes", p, mcSeq[n], dms, same)));
            }
        }

        var csv = new List<string> { "alg;n;variant;p;seq_ms;t1_ms;ms;speedup_seq;speedup;efficiency;karp_flatt;same" };
        foreach (var r in rows)
        {
            double t1 = rows.First(x => x.Alg == r.Alg && x.N == r.N && x.Variant == r.Variant && x.P == 1).Ms;
            double s = t1 / r.Ms;
            string karpFlatt = r.P > 1 ? F((1 / s - 1.0 / r.P) / (1 - 1.0 / r.P)) : "";
            csv.Add(string.Join(';', r.Alg, r.N, r.Variant, r.P, F(r.SeqMs), F(t1), F(r.Ms), F(r.SeqMs / r.Ms), F(s),
                                F(s / r.P), karpFlatt, r.Same ? "TAK" : "NIE"));
        }
        Save("bench-perf-strong.csv", csv);
    }

    private static ScalingRow Report(ScalingRow r)
    {
        Console.WriteLine($"  {r.Alg} {r.N}³ {(r.Variant == "threads" ? "wątki" : "procesy"),-8} P = {r.P}: {r.Ms,9:F1} ms, " +
                          $"S vs Lab 8 = {r.SeqMs / r.Ms:F2}×, zgodne: {(r.Same ? "TAK" : "NIE")}");
        return r;
    }

    private static bool SameCa(int[] cells, int steps, (int[] Cells, int Steps, double Ms) reference) =>
        steps == reference.Steps && cells.AsSpan().SequenceEqual(reference.Cells);

    // ---------------- 2. Skalowanie słabe (praca na wątek/proces stała) ----------------

    private static void Weak()
    {
        Console.WriteLine($"\n== 2. Skalowanie słabe – siatka {WeakXY} × {WeakXY} × {WeakLayers}·P ==");
        WarmupLocal();
        var csv = new List<string> { "alg;variant;p;size_z;cells;ms;t1_ms;weak_efficiency" };
        var times = new List<(string Alg, string Variant, int P, int Z, double Ms)>();
        foreach (int p in Workers)
        {
            int z = WeakLayers * p, nuclei = WeakNucleiPerWorker * p;
            using var session = DistributedSession.Launch(p);
            WarmupSession(session);

            double ms = Measure(() => ParallelFrontierGrainGrowth.Generate(WeakXY, WeakXY, z, nuclei, Neighbourhood.Moore,
                                                                           Boundary.Periodic, Seed, p, p));
            times.Add(("CA", "threads", p, z, ms));
            times.Add(("CA", "processes", p, z, MeasureDistributed(session, CaConfig(WeakXY, WeakXY, z, nuclei)).Ms));
            ms = Measure(() => ParallelMonteCarloGrainGrowth.Generate(WeakXY, WeakXY, z, States, McSteps, Neighbourhood.Moore,
                                                                      Boundary.Periodic, 1.0, McProposal.Random, Seed, p, 2 * p));
            times.Add(("MC", "threads", p, z, ms));
            times.Add(("MC", "processes", p, z, MeasureDistributed(session, McConfig(WeakXY, WeakXY, z, McSteps)).Ms));
            Console.WriteLine($"  P = {p} ({WeakXY}×{WeakXY}×{z}): " +
                              string.Join(", ", times.Where(t => t.P == p).Select(t => $"{t.Alg} {(t.Variant == "threads" ? "wątki" : "procesy")} {t.Ms:F1} ms")));
        }
        foreach (var t in times)
        {
            double t1 = times.First(x => x.Alg == t.Alg && x.Variant == t.Variant && x.P == 1).Ms;
            csv.Add(string.Join(';', t.Alg, t.Variant, t.P, t.Z, (long)WeakXY * WeakXY * t.Z, F(t.Ms), F(t1), F(t1 / t.Ms)));
        }
        Save("bench-perf-weak.csv", csv);
    }

    // ---------------- 3. Pamięć główna ----------------

    private static void Memory()
    {
        Console.WriteLine("\n== 3. Pamięć główna – szczytowe zużycie RAM (każdy pomiar w osobnym procesie) ==");
        int[] sizes = [20, 100, 150, 200, 250]; // 20³ – prawie sama „pusta” aplikacja (.NET + kod)
        var variants = new List<(string Variant, int P)> { ("seq", 1), ("threads", MaxWorkers) };
        variants.AddRange(new[] { 2, 4, MaxWorkers }.Where(p => p > 1).Distinct().Select(p => ("processes", p)));

        var csv = new List<string> { "alg;variant;n;p;cells;grid_mb;peak0_mb;peak_other_mb;total_mb" };
        foreach (string alg in new[] { "CA", "MC" })
            foreach (var (variant, p) in variants)
                foreach (int n in sizes)
                {
                    var (peak0, other, total) = RunProbe(alg, variant, n, p);
                    long cells = (long)n * n * n;
                    csv.Add(string.Join(';', alg, variant, n, p, cells, F(cells * 4 / 1e6), F(peak0), F(other), F(total)));
                    Console.WriteLine($"  {alg} {variant,-9} P = {p} {n,3}³: proces 0 {peak0,7:F1} MB, " +
                                      (p > 1 && variant == "processes" ? $"pozostałe po {other,6:F1} MB, " : "") +
                                      $"razem {total,7:F1} MB");
                }
        Save("bench-perf-memory.csv", csv);
    }

    private static (double Peak0, double Other, double Total) RunProbe(string alg, string variant, int n, int p)
    {
        var info = Comm.SelfStartInfo("mem-probe", alg, variant, n.ToString(), p.ToString());
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using var process = Process.Start(info) ?? throw new IOException("Nie udało się uruchomić mem-probe.");
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        string? line = output.Split('\n').FirstOrDefault(l => l.StartsWith("MEM;"));
        if (process.ExitCode != 0 || line == null)
            throw new IOException($"mem-probe {alg} {variant} {n} {p}: {error.Result}{output}");
        var v = line.Split(';').Skip(1).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        return (v[0], v[1], v[2]);
    }

    // Wywoływane jako osobny proces: mem-probe <CA|MC> <seq|threads|processes> <n> <P>. Liczy jedną symulację
    // (bez zapisu pliku) i wypisuje „MEM;proces 0;średnio pozostałe;suma” w MB.
    public static void MemProbe(string[] args)
    {
        string alg = args[0], variant = args[1];
        int n = int.Parse(args[2]), p = int.Parse(args[3]);
        bool ca = alg == "CA";
        double peak0, other = 0, total;
        if (variant == "processes")
        {
            using var session = DistributedSession.Launch(p);
            var run = session.Run(ca ? CaConfig(n, n, n, Nuclei) : McConfig(n, n, n, MemoryMcSteps));
            peak0 = run.Stats[0].PeakMb;
            other = p > 1 ? run.Stats.Skip(1).Average(s => s.PeakMb) : 0;
            total = run.Stats.Sum(s => s.PeakMb);
        }
        else
        {
            int threads = variant == "threads" ? p : 1;
            if (ca && threads > 1)
                ParallelFrontierGrainGrowth.Generate(n, n, n, Nuclei, Neighbourhood.Moore, Boundary.Periodic, Seed, threads, threads);
            else if (ca)
                FrontierGrainGrowth.Generate(n, n, n, Nuclei, Neighbourhood.Moore, Boundary.Periodic, Seed);
            else if (threads > 1)
                ParallelMonteCarloGrainGrowth.Generate(n, n, n, States, MemoryMcSteps, Neighbourhood.Moore, Boundary.Periodic,
                                                       1.0, McProposal.Random, Seed, threads, 2 * threads);
            else
                FastMonteCarloGrainGrowth.Generate(n, n, n, States, MemoryMcSteps, Neighbourhood.Moore, Boundary.Periodic,
                                                   1.0, McProposal.Random, Seed);
            peak0 = total = ProcessMemory.PeakMb();
        }
        Console.WriteLine($"MEM;{F(peak0)};{F(other)};{F(total)}");
    }

    // ---------------- 4. Pamięć podręczna (pośrednio) ----------------

    private static int _sink; // wynik pętli pomiarowej – żeby kompilator jej nie usunął

    private static void Cache()
    {
        Console.WriteLine("\n== 4a. Opóźnienie pamięci – odczyty zależne od siebie (losowo i po kolei) ==");
        long[] kilobytes = [16, 32, 64, 96, 128, 192, 256, 512, 1024, 2048, 4096, 6144, 8192, 12288, 16384, 24576,
                            32768, 65536, 131072, 262144];
        var latency = new List<string> { "kb;random_ns;sequential_ns" };
        Thread.CurrentThread.Priority = ThreadPriority.Highest;
        foreach (long kb in kilobytes)
        {
            int count = (int)(kb * 1024 / sizeof(int));
            double random = ChaseNs(RandomCycle(count));
            double sequential = ChaseNs(SequentialCycle(count));
            latency.Add($"{kb};{F(random)};{F(sequential)}");
            Console.WriteLine($"  {FormatKb(kb),8}: losowo {random,6:F2} ns, po kolei {sequential,5:F2} ns");
        }
        Thread.CurrentThread.Priority = ThreadPriority.Normal;
        Save("bench-perf-latency.csv", latency);

        Console.WriteLine($"\n== 4b. Czas na komórkę a rozmiar siatki (sekwencyjnie; MC: {CacheMcSteps} MCS) ==");
        WarmupLocal();
        var cells = new List<string> { "alg;n;cells;grid_mb;ms;ns_per_cell_step" };
        for (int n = 40; n <= 240; n += 20)
        {
            int reps = n <= 120 ? Repetitions : 1;
            long count = (long)n * n * n;
            int nuclei = Math.Max(10, (int)(count / 10_000)); // stała gęstość zarodków (100 na 100³)
            int steps = 0;
            double ca = Measure(() => steps = FrontierGrainGrowth.Generate(n, n, n, nuclei, Neighbourhood.Moore,
                                                                           Boundary.Periodic, Seed).Steps, reps);
            double mc = Measure(() => FastMonteCarloGrainGrowth.Generate(n, n, n, States, CacheMcSteps, Neighbourhood.Moore,
                                                                         Boundary.Periodic, 1.0, McProposal.Random, Seed), reps);
            // CA: na komórkę całej symulacji (każda komórka zapełnia się raz); MC: na komórkę i krok MCS.
            cells.Add($"CA;{n};{count};{F(count * 4 / 1e6)};{F(ca)};{F(ca * 1e6 / count)}");
            cells.Add($"MC;{n};{count};{F(count * 4 / 1e6)};{F(mc)};{F(mc * 1e6 / (count * CacheMcSteps))}");
            Console.WriteLine($"  {n,3}³ ({count * 4 / 1e6,6:F1} MB): CA {ca * 1e6 / count,6:F1} ns/komórkę ({steps} kroków), " +
                              $"MC {mc * 1e6 / (count * CacheMcSteps),6:F1} ns/komórkę/MCS");
        }
        Save("bench-perf-cells.csv", cells);

        const int SlabN = 200;
        Console.WriteLine($"\n== 4c. MC {SlabN}³ na 1 wątku – liczba pasów a czas ({CacheMcSteps} MCS) ==");
        var slabs = new List<string> { "slabs;slab_mb;ms;ns_per_cell_step" };
        long total = (long)SlabN * SlabN * SlabN;
        foreach (int s in new[] { 2, 4, 8, 20, 40, 100 })
        {
            double ms = Measure(() => ParallelMonteCarloGrainGrowth.Generate(SlabN, SlabN, SlabN, States, CacheMcSteps,
                Neighbourhood.Moore, Boundary.Periodic, 1.0, McProposal.Random, Seed, 1, s), 1);
            double slabMb = total * 4 / 1e6 / s;
            slabs.Add($"{s};{F(slabMb)};{F(ms)};{F(ms * 1e6 / (total * CacheMcSteps))}");
            Console.WriteLine($"  {s,3} pasów (pas {slabMb,5:F2} MB): {ms * 1e6 / (total * CacheMcSteps),6:F1} ns/komórkę/MCS");
        }
        Save("bench-perf-slabs.csv", slabs);
    }

    // Jeden cykl przez wszystkie elementy w losowej kolejności (algorytm Sattolo) – następny adres zna się dopiero
    // po odczycie poprzedniego, więc procesor nie może go przewidzieć ani pobrać wcześniej.
    private static int[] RandomCycle(int count)
    {
        var next = new int[count];
        for (int i = 0; i < count; i++)
            next[i] = i;
        var rng = new Random(Seed);
        for (int i = count - 1; i > 0; i--)
        {
            int j = rng.Next(i);
            (next[i], next[j]) = (next[j], next[i]);
        }
        return next;
    }

    // To samo po kolei – adres też zależy od odczytu, ale układ jest przewidywalny i procesor pobiera dane z wyprzedzeniem.
    private static int[] SequentialCycle(int count)
    {
        var next = new int[count];
        for (int i = 0; i < count; i++)
            next[i] = i + 1 == count ? 0 : i + 1;
        return next;
    }

    private static double ChaseNs(int[] next)
    {
        const int Loads = 1 << 24;
        int i = 0;
        for (int k = 0; k < Math.Min(next.Length, Loads); k++) // rozgrzewka: dane w cache, strony w RAM
            i = next[i];
        long start = Stopwatch.GetTimestamp();
        for (int k = 0; k < Loads; k++)
            i = next[i];
        double ns = Stopwatch.GetElapsedTime(start).TotalNanoseconds / Loads;
        _sink += i;
        return ns;
    }

    private static string FormatKb(long kb) => kb >= 1024 ? $"{kb / 1024} MB" : $"{kb} KB";

    // ---------------- Wspólne ----------------

    private static SimulationConfig CaConfig(int x, int y, int z, int nuclei) => new()
    {
        MorphologyPath = "", SizeX = x, SizeY = y, SizeZ = z, Neighbourhood = Neighbourhood.Moore,
        Boundary = Boundary.Periodic, Nucleons = nuclei, Seed = Seed,
        Messaging = MpiMessaging.Packed, ParallelOutput = MpiOutput.Gather,
    };

    private static SimulationConfig McConfig(int x, int y, int z, int steps) => new()
    {
        Algorithm = SimulationAlgorithm.MC, MorphologyPath = "", SizeX = x, SizeY = y, SizeZ = z,
        Neighbourhood = Neighbourhood.Moore, Boundary = Boundary.Periodic, States = States, McSteps = steps, Seed = Seed,
        Messaging = MpiMessaging.Packed, ParallelOutput = MpiOutput.Gather,
    };

    // Czas wersji rozproszonej: od wspólnego startu procesów do zebrania wyniku w procesie 0 – jak w Lab 10.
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

    private static void WarmupLocal()
    {
        for (int r = 0; r < 3; r++)
        {
            FrontierGrainGrowth.Generate(30, 30, 30, 20, Neighbourhood.Moore, Boundary.Periodic, Seed);
            ParallelFrontierGrainGrowth.Generate(30, 30, 30, 20, Neighbourhood.Moore, Boundary.Periodic, Seed, 4, 4);
            FastMonteCarloGrainGrowth.Generate(30, 30, 30, States, 5, Neighbourhood.Moore, Boundary.Periodic, 1.0, McProposal.Random, Seed);
            ParallelMonteCarloGrainGrowth.Generate(30, 30, 30, States, 5, Neighbourhood.Moore, Boundary.Periodic, 1.0,
                                                   McProposal.Random, Seed, 4, 8);
        }
    }

    private static void WarmupSession(DistributedSession session)
    {
        for (int r = 0; r < 3; r++)
        {
            session.Run(CaConfig(32, 32, 32, 20));
            session.Run(McConfig(32, 32, 32, 5));
        }
    }

    private static double Measure(Action action, int repetitions = Repetitions)
    {
        double total = 0;
        for (int r = 0; r < repetitions; r++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            total += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        return total / repetitions;
    }

    private static void Save(string name, List<string> lines)
    {
        string path = Path.Combine(Dir, name);
        File.WriteAllLines(path, lines);
        Console.WriteLine($"Wyniki: {Path.GetFullPath(path)}");
    }

    private static string F(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
}
