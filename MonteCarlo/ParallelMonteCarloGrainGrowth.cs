using System.Diagnostics;

namespace CellularAutomata;

// Rozrost ziaren Monte Carlo – wersja wielowątkowa (Lab 9), model pamięci wspólnej, pasy parzyste/nieparzyste.
//
// Siatka jest dzielona na pasy (SlabPartition). W każdym kroku MCS:
//   1. równolegle wszystkie pasy parzyste (0, 2, 4…),
//   2. bariera (koniec Parallel.For),
//   3. równolegle wszystkie pasy nieparzyste (1, 3, 5…).
// Sąsiedztwo sięga jednej warstwy, więc dwa pasy tej samej parzystości nigdy się nie stykają – wątki nie zmieniają
// komórek, które czyta inny wątek (brak wyścigów, bez blokad). Przy brzegach periodycznych pierwszy i ostatni pas
// sąsiadują, dlatego wtedy liczba pasów musi być parzysta.
//
// Każdy pas ma własny generator Random (ziarno wyliczone z Seed i numeru pasu) i w każdym MCS odwiedza swoje
// komórki w losowej kolejności (tasowanie Fishera–Yatesa w obrębie pasa). Wynik:
//   - INNY niż w wersji sekwencyjnej (kolejność prób i liczby losowe są inne) – statystycznie równoważny,
//   - POWTARZALNY: ten sam Seed i ta sama liczba pasów dają identyczną mikrostrukturę dla dowolnej liczby wątków.
// Stan początkowy (losowe orientacje) jest losowany jak w wersji sekwencyjnej – obie wersje startują z tej samej siatki.
public static class ParallelMonteCarloGrainGrowth
{
    public static int[] Generate(int sizeX, int sizeY, int sizeZ, int states, int mcSteps,
                                 Neighbourhood neighbourhood, Boundary boundary,
                                 double j, McProposal proposal, int seed,
                                 int threads, int slabCount, SimulationLog? log = null)
    {
        MonteCarloGrainGrowth.Validate(sizeX, sizeY, sizeZ, states, mcSteps, j);
        if (threads < 1)
            throw new ArgumentException("Liczba wątków (Threads) musi być dodatnia.");
        if (slabCount < 2)
            throw new ArgumentException("MC na pasach wymaga co najmniej 2 pasów (SplitInZdim >= 2).");
        if (boundary == Boundary.Periodic && slabCount % 2 != 0)
            throw new ArgumentException("MC na pasach z brzegami periodycznymi wymaga parzystej liczby pasów (SplitInZdim) – " +
                                        "inaczej pierwszy i ostatni pas (oba parzyste) stykałyby się przez brzeg.");

        var partition = new SlabPartition(sizeX, sizeY, sizeZ, slabCount);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = threads };
        var rng = new Random(seed);

        // Alokacja pamięci.
        long t = Stopwatch.GetTimestamp();
        var cells = new int[sizeX * sizeY * sizeZ];
        var order = new int[cells.Length]; // pas s tasuje tylko swój fragment order[Start(s)..End(s))
        if (log != null)
            log.AllocationMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        // Stan początkowy – sekwencyjnie i tym samym generatorem co wersja sekwencyjna (identyczna siatka startowa).
        t = Stopwatch.GetTimestamp();
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = rng.Next(1, states + 1);
            order[i] = i;
        }
        if (log != null)
            log.InitMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        var index = new NeighbourIndex(sizeX, sizeY, sizeZ, neighbourhood, boundary);
        int slabs = partition.Count;
        var slabRng = new Random[slabs];
        var buffers = new int[slabs][];
        var accepted = new int[slabs];
        var deltaE = new double[slabs];
        for (int s = 0; s < slabs; s++)
        {
            slabRng[s] = new Random(SlabSeed(seed, s));
            buffers[s] = FastMonteCarloGrainGrowth.NewStateBuffer(index);
        }

        double energy = TotalEnergy(cells, index, partition, j, parallel);
        log?.McSteps.Add(new McStepTime(0, 0, energy, 0));

        for (int step = 1; step <= mcSteps; step++)
        {
            long stepStart = Stopwatch.GetTimestamp();

            for (int parity = 0; parity < 2; parity++)
            {
                int first = parity;
                Parallel.For(0, (slabs - first + 1) / 2, parallel, k =>
                {
                    int s = first + 2 * k;
                    (accepted[s], deltaE[s]) = Sweep(cells, order, partition.Start(s), partition.End(s), index,
                                                     buffers[s], slabRng[s], states, j, proposal);
                });
                // koniec Parallel.For = bariera: pasy nieparzyste ruszają dopiero po wszystkich parzystych
            }

            // Suma po pasach w stałej kolejności – energia nie zależy od liczby wątków.
            int acceptedTotal = 0;
            for (int s = 0; s < slabs; s++)
            {
                acceptedTotal += accepted[s];
                energy += deltaE[s];
            }
            log?.McSteps.Add(new McStepTime(step, acceptedTotal, energy, Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds));
        }

        return cells;
    }

    // Jeden MCS w obrębie pasa: każda komórka pasa raz, w losowej kolejności. Reguła jak w FastMonteCarloGrainGrowth.
    // internal – tej samej funkcji używa wersja rozproszona (Lab 10).
    internal static (int Accepted, double DeltaE) Sweep(int[] cells, int[] order, int start, int end,
                                                       NeighbourIndex index, int[] neighbours, Random rng,
                                                       int states, double j, McProposal proposal)
    {
        var slabOrder = order.AsSpan(start, end - start);
        Shuffle(slabOrder, rng);

        int accepted = 0;
        double sum = 0;
        foreach (int i in slabOrder)
        {
            int current = cells[i];
            int count = FastMonteCarloGrainGrowth.Gather(cells, index, i, neighbours);

            int diffBefore = count - FastMonteCarloGrainGrowth.CountSame(neighbours, current);
            if (diffBefore == 0)
                continue;

            int candidate = proposal == McProposal.Random
                ? rng.Next(1, states + 1)
                : neighbours[rng.Next(count)];
            if (candidate == current)
                continue;

            int diffAfter = count - FastMonteCarloGrainGrowth.CountSame(neighbours, candidate);
            double deltaE = j * diffAfter - j * diffBefore;
            if (deltaE <= 0)
            {
                cells[i] = candidate;
                sum += deltaE;
                accepted++;
            }
        }
        return (accepted, sum);
    }

    // Energia początkowa – równolegle po pasach; liczby różnych par są całkowite, więc suma jest dokładna.
    private static double TotalEnergy(int[] cells, NeighbourIndex index, SlabPartition partition, double j,
                                      ParallelOptions parallel)
    {
        var different = new long[partition.Count];
        Parallel.For(0, partition.Count, parallel, s =>
        {
            var neighbours = FastMonteCarloGrainGrowth.NewStateBuffer(index);
            long sum = 0;
            for (int i = partition.Start(s); i < partition.End(s); i++)
            {
                int count = FastMonteCarloGrainGrowth.Gather(cells, index, i, neighbours);
                sum += count - FastMonteCarloGrainGrowth.CountSame(neighbours, cells[i]);
            }
            different[s] = sum;
        });
        return j * different.Sum() / 2; // ten sam wzór co w wersji sekwencyjnej (każda para liczona dwa razy)
    }

    // Tasowanie Fishera–Yatesa (jak MonteCarloGrainGrowth.Shuffle, ale na fragmencie tablicy).
    private static void Shuffle(Span<int> span, Random rng)
    {
        for (int i = span.Length - 1; i > 0; i--)
        {
            int k = rng.Next(i + 1);
            (span[i], span[k]) = (span[k], span[i]);
        }
    }

    // Ziarno generatora pasa: zależy tylko od Seed i numeru pasu (nie od liczby wątków). Celowo nie HashCode.Combine –
    // ten w .NET jest losowany przy każdym uruchomieniu programu.
    internal static int SlabSeed(int seed, int slab) => unchecked(seed * 1_000_003 + 7_919 * (slab + 1));
}
