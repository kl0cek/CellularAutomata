using System.Diagnostics;

namespace CellularAutomata;

// Rozrost ziaren Monte Carlo – wersja rozproszona (Lab 10): pasy parzyste/nieparzyste z Lab 9 rozłożone na procesy.
//
// Siatka jest dzielona na 2P pasów; proces r ma dwa sąsiednie: parzysty 2r (dolny) i nieparzysty 2r + 1 (górny).
// Każdy krok MCS:
//   1. każdy proces liczy swój pas parzysty, potem wysyła swoją pierwszą warstwę procesowi poniżej,
//   2. każdy proces liczy swój pas nieparzysty, potem wysyła swoją ostatnią warstwę procesowi powyżej.
// Pas parzysty 2r graniczy z nieparzystym 2r - 1 (ostatnia warstwa procesu poniżej – nie zmienia się w fazie 1)
// i z własnym nieparzystym; pas nieparzysty 2r + 1 – z własnym parzystym i z parzystym 2r + 2 (pierwsza warstwa
// procesu powyżej – właśnie przyszła po fazie 1). Dlatego w każdej fazie wystarcza wymiana w jedną stronę.
//
// Generatory, tasowanie i reguła są te same co w ParallelMonteCarloGrainGrowth (Random na pas z SlabSeed), więc wynik
// przy P procesach jest identyczny co do bitu z wersją wielowątkową z 2P pasami – to sprawdzamy w bench-mpi.
// Stan początkowy losuje proces 0 (tak samo jak wersja sekwencyjna) i rozsyła procesom ich pasy.
// Wynik zostaje w pasach – zebranie albo równoległy zapis robi DistributedSession.
// Lab 11 (MpiMessaging.Packed): warstwy wysyłane spakowane (tylko zmienione komórki – HaloGrid); w MC zmienia się
// zwykle kilka–kilkanaście procent komórek warstwy na krok, więc zysk jest mniejszy niż w CA.
public static class DistributedMonteCarloGrainGrowth
{
    public static SlabResult Generate(Comm comm, int sizeX, int sizeY, int sizeZ, int states, int mcSteps,
                                      Neighbourhood neighbourhood, Boundary boundary, double j, McProposal proposal,
                                      int seed, MpiMessaging messaging, SimulationLog? log = null)
    {
        MonteCarloGrainGrowth.Validate(sizeX, sizeY, sizeZ, states, mcSteps, j);
        var partition = Partition(sizeX, sizeY, sizeZ, comm.Size);
        int cellCount = sizeX * sizeY * sizeZ;
        int rank = comm.Rank;
        int RankStart(int r) => partition.Start(2 * r);

        // Alokacja: własne dwa pasy + 2 warstwy nadmiarowe (proces 0 dodatkowo całą siatkę – do rozesłania).
        long t = Stopwatch.GetTimestamp();
        var grid = new HaloGrid(comm, sizeX, sizeY, sizeZ, neighbourhood, boundary, partition.FirstLayer(2 * rank),
                                partition.LayerCount(2 * rank) + partition.LayerCount(2 * rank + 1), messaging);
        var order = new int[grid.Cells.Length]; // pas tasuje tylko swój fragment, jak w Lab 9
        int[]? full = rank == 0 ? new int[cellCount] : null;
        if (log != null)
            log.AllocationMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        // Stan początkowy: proces 0 losuje całą siatkę tym samym generatorem co wersja sekwencyjna i rozsyła pasy.
        t = Stopwatch.GetTimestamp();
        if (full != null)
        {
            var rng = new Random(seed);
            for (int i = 0; i < full.Length; i++)
                full[i] = rng.Next(1, states + 1);
        }
        grid.ScatterFromRoot(full, RankStart);
        full = null; // stan początkowy jest już w pasach – proces 0 nie trzyma całej siatki
        grid.Exchange();
        for (int i = grid.OwnedStart; i < grid.OwnedEnd; i++)
            order[i] = i;
        if (log != null)
            log.InitMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        // Dwa pasy procesu w indeksach lokalnych: [OwnedStart, middle) parzysty i [middle, OwnedEnd) nieparzysty.
        int middle = partition.Start(2 * rank + 1) - grid.GlobalOffset;
        var index = grid.Index;
        var buffer = FastMonteCarloGrainGrowth.NewStateBuffer(index);
        var evenRng = new Random(ParallelMonteCarloGrainGrowth.SlabSeed(seed, 2 * rank));
        var oddRng = new Random(ParallelMonteCarloGrainGrowth.SlabSeed(seed, 2 * rank + 1));

        double energy = TotalEnergy(comm, grid, buffer, j);
        log?.McSteps.Add(new McStepTime(0, 0, energy, 0));

        var stats = new McSlabStep[2];
        for (int step = 1; step <= mcSteps; step++)
        {
            long stepStart = Stopwatch.GetTimestamp();

            // Faza parzysta, potem moja pierwsza warstwa (pas parzysty) → proces poniżej.
            var (acceptedEven, deltaEven) = ParallelMonteCarloGrainGrowth.Sweep(
                grid.Cells, order, grid.OwnedStart, middle, index, buffer, evenRng, states, j, proposal);
            grid.SendFirstLayer();
            grid.ReceiveUpperGhost();

            // Faza nieparzysta, potem moja ostatnia warstwa (pas nieparzysty) → proces powyżej.
            var (acceptedOdd, deltaOdd) = ParallelMonteCarloGrainGrowth.Sweep(
                grid.Cells, order, middle, grid.OwnedEnd, index, buffer, oddRng, states, j, proposal);
            grid.SendLastLayer();
            grid.ReceiveLowerGhost();

            // Energia i liczba zmian: proces 0 sumuje po pasach w kolejności 0, 1, 2… – jak Lab 9 (ta sama energia).
            stats[0] = new McSlabStep(acceptedEven, deltaEven);
            stats[1] = new McSlabStep(acceptedOdd, deltaOdd);
            var all = comm.Gather<McSlabStep>(stats);
            if (all != null)
            {
                int accepted = 0;
                foreach (var slab in all) // pasy 0, 1, 2… – proces r ma 2r i 2r + 1
                {
                    accepted += slab.Accepted;
                    energy += slab.DeltaE;
                }
                log?.McSteps.Add(new McStepTime(step, accepted, energy, Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds));
            }
        }

        return new SlabResult(grid, RankStart, mcSteps);
    }

    // Podział na 2P pasów (parzysty i nieparzysty na proces) – z tymi samymi warunkami co w Lab 9.
    public static SlabPartition Partition(int sizeX, int sizeY, int sizeZ, int processes)
    {
        var probe = new SlabPartition(sizeX, sizeY, sizeZ, 1);
        if (2 * processes > probe.Layers)
            throw new ArgumentException($"MC rozproszone: {processes} procesów potrzebuje {2 * processes} pasów, " +
                                        $"a siatka ma tylko {probe.Layers} warstw w osi {probe.Axis}.");
        return new SlabPartition(sizeX, sizeY, sizeZ, 2 * processes);
    }

    // Energia początkowa: każdy proces liczy różne pary sąsiadów u siebie, proces 0 sumuje (wartości całkowite – dokładnie).
    private static double TotalEnergy(Comm comm, HaloGrid grid, int[] buffer, double j)
    {
        long different = 0;
        for (int i = grid.OwnedStart; i < grid.OwnedEnd; i++)
        {
            int count = FastMonteCarloGrainGrowth.Gather(grid.Cells, grid.Index, i, buffer);
            different += count - FastMonteCarloGrainGrowth.CountSame(buffer, grid.Cells[i]);
        }
        var all = comm.Gather<long>([different]);
        if (all == null)
            return 0; // energię zna tylko proces 0
        return j * all.Sum() / 2; // ten sam wzór co w wersji sekwencyjnej i Lab 9
    }
}
