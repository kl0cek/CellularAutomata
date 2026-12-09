using System.Diagnostics;

namespace CellularAutomata;

// Statystyki jednego procesu po symulacji: ile warstw liczył, ile trwało (razem i w komunikacji), ile wysłał,
// ile pamięci zajmował (zestaw roboczy procesu po symulacji).
public readonly record struct ProcessStats(int Rank, int Layers, double TotalMs, double CommMs, double SentMb, double MemoryMb);

// Lab 10: grupa P procesów gotowa do liczenia symulacji (≈ program MPI uruchomiony przez mpirun -np P).
//
//   using var session = DistributedSession.Launch(4);       // proces 0 = ten program, 1..3 – nowe procesy
//   var result = session.Run(config, log);                  // można wołać wiele razy (bench-mpi)
//
// Run: proces 0 rozsyła konfigurację (JSON) do wszystkich (≈ MPI_Bcast) – pozostałe procesy znają tylko swój
// numer i port procesu 0. Potem wszyscy liczą tę samą symulację, każdy swój pas. Pusta wiadomość = koniec pracy.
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

    // Proces 0: symulacja na całej grupie. Zwraca siatkę, liczbę kroków i statystyki każdego procesu.
    public (int[] Cells, int Steps, ProcessStats[] Stats) Run(SimulationConfig config, SimulationLog? log = null)
    {
        Validate(config, _comm.Size);
        var job = config.ToJsonBytes();
        _comm.Bcast(ref job);
        var (cells, steps, stats) = Execute(_comm, config, log);
        return (cells!, steps, stats!);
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

    private static (int[]? Cells, int Steps, ProcessStats[]? Stats) Execute(Comm comm, SimulationConfig c, SimulationLog? log)
    {
        comm.Barrier(); // wszyscy startują razem – czas liczymy od tego miejsca
        comm.ResetStats();
        long start = Stopwatch.GetTimestamp();

        int[]? cells;
        int steps;
        if (c.Algorithm == SimulationAlgorithm.CA)
            (cells, steps) = DistributedFrontierGrainGrowth.Generate(comm, c.SizeX, c.SizeY, c.SizeZ, c.Nucleons,
                                                                     c.Neighbourhood, c.Boundary, c.Seed, log);
        else
            (cells, steps) = (DistributedMonteCarloGrainGrowth.Generate(comm, c.SizeX, c.SizeY, c.SizeZ, c.States, c.McSteps,
                                                                        c.Neighbourhood, c.Boundary, c.J, c.McProposal,
                                                                        c.Seed, log), c.McSteps);

        double totalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        double commMs = comm.CommMs;
        double sentMb = comm.BytesSent / 1e6;
        double memoryMb = Process.GetCurrentProcess().WorkingSet64 / 1e6;
        var all = comm.Gather([totalMs, commMs, sentMb, memoryMb]);
        if (all == null)
            return (null, steps, null);

        var stats = new ProcessStats[comm.Size];
        for (int r = 0; r < comm.Size; r++)
            stats[r] = new ProcessStats(r, LayersOf(c, comm.Size, r), all[4 * r], all[4 * r + 1], all[4 * r + 2], all[4 * r + 3]);
        return (cells, steps, stats);
    }

    private static int LayersOf(SimulationConfig c, int processes, int rank)
    {
        if (c.Algorithm == SimulationAlgorithm.CA)
            return new SlabPartition(c.SizeX, c.SizeY, c.SizeZ, processes).LayerCount(rank);
        var partition = DistributedMonteCarloGrainGrowth.Partition(c.SizeX, c.SizeY, c.SizeZ, processes);
        return partition.LayerCount(2 * rank) + partition.LayerCount(2 * rank + 1);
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
