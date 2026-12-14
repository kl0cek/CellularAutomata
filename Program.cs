using System.Diagnostics;
using CellularAutomata;

// Wersja serwerowa – bez interfejsu użytkownika, wszystkie parametry z pliku konfiguracyjnego.
//   dotnet run -c Release                  → parametry z config.json
//   dotnet run -c Release -- config-mc.json  → rozrost ziaren Monte Carlo (Lab 3)
//   dotnet run -c Release -- moj.json         → parametry z innego pliku
//   dotnet run -c Release -- bench         → porównanie czasu: wektor vs macierz
//   dotnet run -c Release -- bench-opt     → wersja naiwna vs zoptymalizowana (Lab 8)
//   dotnet run -c Release -- bench-par     → przyspieszenie i efektywność dla 1–8 wątków (Lab 9)
//   dotnet run -c Release -- mpi 4 config.json → wersja rozproszona (Lab 10): 4 procesy połączone soketami
//   dotnet run -c Release -- bench-mpi     → przyspieszenie dla 1–8 procesów i porównanie z Lab 9 (Lab 10)
//   dotnet run -c Release -- bench-mpi-opt → komunikaty spakowane i równoległy zapis vs Lab 10 (Lab 11)
//   dotnet run -c Release -- bench-perf    → przyspieszenie, efektywność, pamięć główna i podręczna (Lab 12)
//   dotnet run -c Release -- demo          → podgląd MC na małej siatce 2D
//
// Struktura:
//   Core/        – wspólne dla CA i MC: sąsiedztwa i brzegi (CaRules), indeksy sąsiadów, liczenie ziaren
//   Ca/          – rozrost ziaren CA: wektor, macierz, wersja zoptymalizowana (front), wielowątkowa
//   MonteCarlo/  – rozrost ziaren MC: wersja naiwna, zoptymalizowana, wielowątkowa (pasy), tryb demo
//   IO/          – konfiguracja (config.json), log czasów, zapis wyników
//   Distributed/ – wersja rozproszona: komunikacja na soketach (Comm), pas z warstwami nadmiarowymi, CA i MC
//   Benchmarks/  – porównania wydajności (bench, bench-opt, bench-par, bench-mpi, bench-mpi-opt, bench-perf)
//   Gui/         – osobny projekt: interfejs WWW (Lab 5–6)

#if DEBUG
Console.WriteLine("UWAGA: build Debug – czasy będą zawyżone. Uruchom: dotnet run -c Release\n");
#endif

long appStart = Stopwatch.GetTimestamp();
string argument = args.Length > 0 ? args[0] : "config.json";

// Proces 1..P-1 wersji rozproszonej – uruchamia go proces 0 (Comm.Launch), nie użytkownik.
if (argument == "mpi-worker")
{
    try
    {
        DistributedSession.Worker(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[proces {args[1]}] Błąd: {ex.Message}");
        return 1;
    }
}

try
{
    if (argument == "bench")
    {
        VectorMatrixBenchmark.Run();
        return 0;
    }
    if (argument == "bench-opt")
    {
        OptimizationBenchmark.Run(args[1..]);
        return 0;
    }
    if (argument == "bench-par")
    {
        ParallelBenchmark.Run(args[1..]);
        return 0;
    }
    if (argument == "bench-mpi")
    {
        DistributedBenchmark.Run(args[1..]);
        return 0;
    }
    if (argument == "bench-mpi-opt")
    {
        DistributedOptBenchmark.Run(args[1..]);
        return 0;
    }
    if (argument == "bench-perf")
    {
        PerformanceBenchmark.Run(args[1..]);
        return 0;
    }
    // Lab 12: pojedynczy pomiar pamięci w świeżym procesie – uruchamia go bench-perf, nie użytkownik.
    if (argument == "mem-probe")
    {
        PerformanceBenchmark.MemProbe(args[1..]);
        return 0;
    }
    if (argument == "demo")
    {
        McDemo.Run();
        return 0;
    }

    // Lab 10: mpi <P> [config] – wersja rozproszona na P procesach.
    int processes = 0;
    string configPath = argument;
    if (argument == "mpi")
    {
        if (args.Length < 2 || !int.TryParse(args[1], out processes) || processes < 1)
            throw new ArgumentException("Użycie: mpi <liczba procesów> [plik konfiguracyjny]");
        configPath = args.Length > 2 ? args[2] : "config.json";
    }

    //Dane początkowe z pliku konfiguracyjnego.
    var config = SimulationConfig.Load(configPath);
    Console.WriteLine($"Konfiguracja: {Path.GetFullPath(configPath)}");
    Console.WriteLine($"Algorytm: {config.Algorithm}, siatka {config.SizeX}x{config.SizeY}x{config.SizeZ}, " +
                      $"sąsiedztwo: {config.Neighbourhood}, BC: {config.Boundary}");
    Console.WriteLine(config.Algorithm == SimulationAlgorithm.CA
        ? $"Zarodki: {config.Nucleons}"
        : $"Stany Q: {config.States}, kroki MCS: {config.McSteps}, J: {config.J}, nowy stan: {config.McProposal}");
    Console.WriteLine($"Wersja: {VersionName(config, processes)}");

    //Symulacja
    var log = new SimulationLog();
    int[] cells;
    int steps;
    double simulationMs;
    DistributedRun? run = null;
    if (processes > 0)
    {
        if (config.Threads > 1 || config.SplitInZdim > 1)
            Console.WriteLine("(Threads i SplitInZdim pomijam – w wersji rozproszonej pasy wynikają z liczby procesów.)");
        DistributedSession.Validate(config, processes);
        long launch = Stopwatch.GetTimestamp();
        using var session = DistributedSession.Launch(processes);
        Console.WriteLine($"Uruchomienie i połączenie procesów: {Stopwatch.GetElapsedTime(launch).TotalMilliseconds:F1} ms");
        run = session.Run(config, log);
        (cells, steps, simulationMs) = (run.Cells, run.Steps, run.SimulationMs);
    }
    else
    {
        long start = Stopwatch.GetTimestamp();
        (cells, steps) = Simulate(config, log);
        simulationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    Console.WriteLine($"\nAlokacja pamięci: {log.AllocationMs,10:F3} ms");
    Console.WriteLine($"Stan początkowy:  {log.InitMs,10:F3} ms\n");
    double cumulative = 0;
    if (config.Algorithm == SimulationAlgorithm.CA)
    {
        Console.WriteLine($"{"Krok",5} {"Zapełnione",11} {"Puste",10} {"Δt [ms]",10} {"Suma [ms]",10}");
        foreach (var s in log.Steps)
        {
            cumulative += s.Ms;
            Console.WriteLine($"{s.Step,5} {s.Changed,11:N0} {s.EmptyLeft,10:N0} {s.Ms,10:F3} {cumulative,10:F3}");
        }
    }
    else
    {
        Console.WriteLine($"{"MCS",5} {"Przyjęte",11} {"Energia",12} {"Δt [ms]",10} {"Suma [ms]",10}");
        foreach (var s in log.McSteps)
        {
            cumulative += s.Ms;
            Console.WriteLine($"{s.Step,5} {s.Accepted,11:N0} {s.Energy,12:N0} {s.Ms,10:F3} {cumulative,10:F3}");
        }
    }
    Console.WriteLine($"\nSymulacja razem: {simulationMs:F2} ms ({steps} kroków)");
    if (run == null)
        Console.WriteLine($"Pamięć (szczyt, RSS): {ProcessMemory.PeakMb():F1} MB");
    if (run != null)
    {
        Console.WriteLine($"\n{"Proces",6} {"Warstwy",8} {"Czas [ms]",10} {"Komunikacja [ms]",17} {"Udział",7} {"w tym wysyłanie",16} {"Wysłane [MB]",13} {"Pamięć [MB]",12} {"Szczyt [MB]",12}");
        foreach (var p in run.Stats)
            Console.WriteLine($"{p.Rank,6} {p.Layers,8} {p.TotalMs,10:F1} {p.CommMs,17:F1} {p.CommMs / p.TotalMs,7:P0} {p.SendMs,13:F1} ms {p.SentMb,13:F2} {p.MemoryMb,12:F1} {p.PeakMb,12:F1}");
        Console.WriteLine("Komunikacja = czas w Send/Recv, razem z czekaniem na innych; wysyłanie = samo przekazanie danych do gniazda.");
        Console.WriteLine("Pamięć = zestaw roboczy procesu po symulacji; szczyt = największe zużycie RAM od startu procesu.");
        Console.WriteLine($"Pamięć wszystkich procesów razem (szczyt): {run.Stats.Sum(p => p.PeakMb):F1} MB");
        Console.WriteLine($"Zebranie siatki w procesie 0: {run.GatherMs:F1} ms" +
                          (run.File == null ? " (do zapisu pliku)" : " (tylko do liczenia ziaren – plik zapisały procesy)"));
    }

    // Liczba ziaren na końcu (spójne obszary o tym samym ID) – poza pomiarem czasu symulacji.
    int grains = config.Optimized
        ? GrainAnalysis.CountGrainsFast(cells, config.SizeX, config.SizeY, config.SizeZ, config.Neighbourhood, config.Boundary)
        : GrainAnalysis.CountGrains(cells, config.SizeX, config.SizeY, config.SizeZ, config.Neighbourhood, config.Boundary);
    Console.WriteLine($"Ziarna na końcu: {grains:N0}, średnia wielkość: {(double)cells.Length / grains:F1} komórek");

    // Zapis mikrostruktury (Lab 11: w wersji rozproszonej mógł go już zrobić każdy proces dla swojego pasa)
    var file = run?.File
        ?? (config.Optimized
            ? ResultWriter.WriteMorphologyFast(config.MorphologyPath, config.SizeX, config.SizeY, config.SizeZ, cells)
            : ResultWriter.WriteMorphology(config.MorphologyPath, config.SizeX, config.SizeY, config.SizeZ, cells));
    if (run?.File != null && config.ParallelOutput == MpiOutput.FilePerProcess)
        Console.WriteLine($"Pliki {Path.GetFullPath(ParallelFileWriter.PartPath(config.MorphologyPath, 0))} … " +
                          $"p{processes - 1:D2} – plik na proces, razem {file.Bytes / 1e6:F1} MB:");
    else
        Console.WriteLine($"Plik {Path.GetFullPath(config.MorphologyPath)} ({file.Bytes / 1e6:F1} MB" +
                          (run?.File != null ? ", zapis równoległy – wszystkie procesy do jednego pliku" : "") + "):");
    Console.WriteLine($"  utworzenie: {file.CreateMs:F3} ms, zapis: {file.WriteMs:F3} ms");

    //Zapis czasu
    ResultWriter.WriteStepTimes(config.StepTimePath, log);
    double totalMs = Stopwatch.GetElapsedTime(appStart).TotalMilliseconds;
    ResultWriter.AppendTime(config.TimePath, config, steps, grains, log, simulationMs, file, totalMs, processes);
    Console.WriteLine($"Czasy: {Path.GetFullPath(config.TimePath)}, {Path.GetFullPath(config.StepTimePath)}");
    Console.WriteLine($"Całość: {totalMs:F2} ms");
}
catch (Exception ex) when (ex is FormatException or ArgumentException or IOException)
{
    Console.Error.WriteLine($"Błąd: {ex.Message}");
    return 1;
}
return 0;

static string VersionName(SimulationConfig c, int processes) =>
    processes > 0 ? $"rozproszona (Lab 10–11), procesy: {processes}, pasy: " +
                    (c.Algorithm == SimulationAlgorithm.CA ? $"{processes} (wynik identyczny z sekwencyjnym)"
                                                           : $"{2 * processes} (wynik jak Lab 9 z {2 * processes} pasami)") +
                    $", komunikaty: {c.Messaging}, zapis: {c.ParallelOutput}"
    : c.IsParallel ? $"wielowątkowa (Lab 9), wątki: {c.Threads}, pasy: {c.Slabs}" +
                   (c.Algorithm == SimulationAlgorithm.MC ? " (MC na pasach – wynik inny niż sekwencyjny, powtarzalny)" : "")
    : c.Optimized ? "zoptymalizowana (Lab 8)" : "naiwna";

// Wybór algorytmu (CA/MC) i wersji (naiwna/zoptymalizowana/wielowątkowa); zwraca siatkę i liczbę kroków.
static (int[] Cells, int Steps) Simulate(SimulationConfig c, SimulationLog log)
{
    if (c.IsParallel)
    {
        if (!c.Optimized)
            throw new ArgumentException("Wersja wielowątkowa (Threads > 1 albo SplitInZdim > 1) wymaga Optimized = true.");
        if (c.Threads < 1)
            throw new ArgumentException("Liczba wątków (Threads) musi być dodatnia.");

        // Pula wątków .NET dokłada wątki stopniowo – bez tego pierwsze kroki szłyby na mniejszej liczbie wątków.
        ThreadPool.GetMinThreads(out int workers, out int io);
        ThreadPool.SetMinThreads(Math.Max(workers, c.Threads), io);

        if (c.Algorithm == SimulationAlgorithm.CA)
            return ParallelFrontierGrainGrowth.Generate(c.SizeX, c.SizeY, c.SizeZ, c.Nucleons, c.Neighbourhood, c.Boundary,
                                                        c.Seed, c.Threads, c.Slabs, log);
        return (ParallelMonteCarloGrainGrowth.Generate(c.SizeX, c.SizeY, c.SizeZ, c.States, c.McSteps, c.Neighbourhood,
                                                       c.Boundary, c.J, c.McProposal, c.Seed, c.Threads, c.Slabs, log),
                c.McSteps);
    }

    if (c.Algorithm == SimulationAlgorithm.CA)
        return c.Optimized
            ? FrontierGrainGrowth.Generate(c.SizeX, c.SizeY, c.SizeZ, c.Nucleons, c.Neighbourhood, c.Boundary, c.Seed, log)
            : VectorGrainGrowth.Generate(c.SizeX, c.SizeY, c.SizeZ, c.Nucleons, c.Neighbourhood, c.Boundary, c.Seed, log);

    int[] cells = c.Optimized
        ? FastMonteCarloGrainGrowth.Generate(c.SizeX, c.SizeY, c.SizeZ, c.States, c.McSteps, c.Neighbourhood, c.Boundary,
                                             c.J, c.McProposal, c.Seed, log)
        : MonteCarloGrainGrowth.Generate(c.SizeX, c.SizeY, c.SizeZ, c.States, c.McSteps, c.Neighbourhood, c.Boundary,
                                         c.J, c.McProposal, c.Seed, log);
    return (cells, c.McSteps);
}
