using System.Diagnostics;

namespace CellularAutomata;

// Wynik symulacji w jednym procesie: jego pas (z warstwami nadmiarowymi), granice pasów wszystkich procesów
// (RankStart(r) – globalny indeks pierwszej komórki procesu r, RankStart(P) – koniec siatki) i liczba kroków.
public sealed record SlabResult(HaloGrid Grid, Func<int, int> RankStart, int Steps);

// Wynik w procesie 0. File != null – plik zapisały procesy równolegle (Lab 11); null – zapisuje go wywołujący
// z Cells (Lab 10: zebranie siatki i zapis przez proces 0).
// SimulationMs – sama symulacja (od wspólnego startu); GatherMs – zebranie siatki w procesie 0.
public sealed record DistributedRun(int[] Cells, int Steps, ProcessStats[] Stats, double SimulationMs,
                                    double GatherMs, FileWriteTime? File);

// Lab 10: grupa P procesów gotowa do liczenia symulacji (≈ program MPI uruchomiony przez mpirun -np P).
//
//   using var session = DistributedSession.Launch(4);       // proces 0 = ten program, 1..3 – nowe procesy
//   var result = session.Run(config, log);                  // można wołać wiele razy (bench-mpi)
//
// Run: proces 0 rozsyła konfigurację (JSON) do wszystkich (≈ MPI_Bcast) – pozostałe procesy znają tylko swój
// numer i port procesu 0. Potem wszyscy liczą tę samą symulację, każdy swój pas. Pusta wiadomość = koniec pracy.
// Po symulacji (Lab 11): zapis równoległy (SharedFile / FilePerProcess), potem zebranie siatki w procesie 0
// (liczenie ziaren i sprawdzanie zgodności – poza czasem symulacji i zapisu).
public sealed class DistributedSession : IDisposable
{
    private readonly Comm _comm;

    private DistributedSession(Comm comm) => _comm = comm;

    public int Processes => _comm.Size;

    public static DistributedSession Launch(int processes) => new(Comm.Launch(processes));

    // Sprawdzenie przed uruchomieniem procesów – błąd w konfiguracji zgłasza tylko proces 0.
    public static void Validate(SimulationConfig c, int processes)
    {
        if (processes < 1)
            throw new ArgumentException("Liczba procesów musi być dodatnia.");
        if (c.Algorithm == SimulationAlgorithm.CA)
        {
            CaRules.Validate(c.SizeX, c.SizeY, c.SizeZ, c.Nucleons);
            var probe = new SlabPartition(c.SizeX, c.SizeY, c.SizeZ, 1);
            if (processes > probe.Layers)
                throw new ArgumentException($"CA rozproszone: {processes} procesów, a siatka ma tylko {probe.Layers} warstw " +
                                            $"w osi {probe.Axis} (co najmniej jedna warstwa na proces).");
        }
        else
        {
            MonteCarloGrainGrowth.Validate(c.SizeX, c.SizeY, c.SizeZ, c.States, c.McSteps, c.J);
            DistributedMonteCarloGrainGrowth.Partition(c.SizeX, c.SizeY, c.SizeZ, processes);
        }
    }

    // Proces 0: symulacja na całej grupie.
    public DistributedRun Run(SimulationConfig config, SimulationLog? log = null)
    {
        Validate(config, _comm.Size);
        var job = config.ToJsonBytes();
        _comm.Bcast(ref job);
        return Execute(_comm, config, log)!;
    }

    // Proces 1..P-1 (Program: mpi-worker <rank> <size> <port>): czeka na kolejne zadania od procesu 0.
    public static void Worker(int rank, int size, int rootPort)
    {
        using var comm = Comm.Join(rank, size, rootPort);
        while (true)
        {
            byte[] job = [];
            comm.Bcast(ref job);
            if (job.Length == 0)
                return;
            Execute(comm, SimulationConfig.FromJsonBytes(job), null);
        }
    }

    private static DistributedRun? Execute(Comm comm, SimulationConfig c, SimulationLog? log)
    {
        comm.Barrier(); // wszyscy startują razem – czas liczymy od tego miejsca
        comm.ResetStats();
        long start = Stopwatch.GetTimestamp();

        var result = c.Algorithm == SimulationAlgorithm.CA
            ? DistributedFrontierGrainGrowth.Generate(comm, c.SizeX, c.SizeY, c.SizeZ, c.Nucleons, c.Neighbourhood,
                                                      c.Boundary, c.Seed, c.Messaging, log)
            : DistributedMonteCarloGrainGrowth.Generate(comm, c.SizeX, c.SizeY, c.SizeZ, c.States, c.McSteps,
                                                        c.Neighbourhood, c.Boundary, c.J, c.McProposal, c.Seed,
                                                        c.Messaging, log);
        double simulationMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var mine = new ProcessStats(comm.Rank, result.Grid.Layers, simulationMs, comm.CommMs, comm.SendMs, comm.BytesSent / 1e6,
                                    Process.GetCurrentProcess().WorkingSet64 / 1e6);

        // Lab 11: zapis równoległy – każdy proces swój pas.
        FileWriteTime? file = null;
        if (c.ParallelOutput != MpiOutput.Gather && !string.IsNullOrEmpty(c.MorphologyPath))
            file = ParallelFileWriter.Write(comm, result.Grid, c.SizeX, c.SizeY, c.SizeZ, c.MorphologyPath, c.ParallelOutput);

        // Zebranie siatki w procesie 0: Lab 10 – do zapisu; zawsze – do liczenia ziaren i sprawdzania zgodności.
        long gather = Stopwatch.GetTimestamp();
        var cells = result.Grid.GatherToRoot(c.SizeX * c.SizeY * c.SizeZ, result.RankStart);
        double gatherMs = Stopwatch.GetElapsedTime(gather).TotalMilliseconds;

        // Szczyt pamięci dopiero teraz – proces 0 ma już całą siatkę.
        var stats = comm.Gather<ProcessStats>([mine with { PeakMb = ProcessMemory.PeakMb() }]);
        return cells == null ? null : new DistributedRun(cells, result.Steps, stats!, simulationMs, gatherMs, file);
    }

    // Koniec: pusta wiadomość zamiast konfiguracji – procesy wychodzą z pętli, potem zamykamy połączenia.
    public void Dispose()
    {
        try
        {
            byte[] stop = [];
            _comm.Bcast(ref stop);
        }
        catch (IOException)
        {
            // któryś proces już nie żyje – i tak zamykamy
        }
        _comm.Dispose();
    }
}
