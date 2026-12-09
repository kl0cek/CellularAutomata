using System.Diagnostics;

namespace CellularAutomata;

// Rozrost ziaren CA – wersja rozproszona (Lab 10), model pamięci rozproszonej: P procesów, każdy ma tylko swój pas
// siatki (warstwy w osi Z, w 2D – Y) i po jednej warstwie nadmiarowej z każdej strony (HaloGrid).
//
// Przebieg:
//   1. Zarodki: proces 0 losuje pozycje tym samym kodem i generatorem co wersja sekwencyjna, a każdemu procesowi
//      wysyła tylko zarodki z jego pasa (rozesłanie i poprawne zarodkowanie – każdy zarodek trafia do jednego procesu).
//   2. Wymiana warstw nadmiarowych – zarodki sąsiadów przy granicy pasów też są widoczne.
//   3. Każdy krok:
//      A. front własnego pasa i zwycięzcy (jak faza A w Lab 9),
//      B. losowanie remisów – patrz niżej,
//      C. wpisanie zmian, wymiana warstw nadmiarowych z sąsiadami (komórki zapełnione u sąsiada przy granicy
//         dokładamy do „zapełnionych”, bo od nich rośnie front po mojej stronie).
//   4. Proces 0 zbiera pasy w całą siatkę.
//
// Wynik jest identyczny co do bitu z wersją sekwencyjną. Wersja sekwencyjna losuje remisy jednym generatorem,
// w kolejności indeksów, czyli: najpierw wszystkie komórki frontu procesu 0, potem procesu 1 itd. Każdy proces ma
// więc ten sam generator Random(seed) i w każdym kroku:
//   - wszyscy wymieniają się liczbą swoich losowań (Allgather – przy okazji też liczbą zapełnionych komórek),
//   - proces r przewija generator o losowania procesów 0..r-1, losuje swoje i przewija o resztę.
// Po kroku wszystkie generatory są w tym samym stanie, a każdy proces wylosował dokładnie te liczby, które w wersji
// sekwencyjnej przypadłyby jego komórkom. Przewijanie to jedno wywołanie rng na komórkę frontu (tanie wobec fazy A).
public static class DistributedFrontierGrainGrowth
{
    private const int TagNuclei = 10;

    // Zwraca całą siatkę w procesie 0 (w pozostałych null) i liczbę kroków (we wszystkich).
    public static (int[]? Cells, int Steps) Generate(Comm comm, int sizeX, int sizeY, int sizeZ, int nuclei,
                                                      Neighbourhood neighbourhood, Boundary boundary, int seed,
                                                      SimulationLog? log = null)
    {
        CaRules.Validate(sizeX, sizeY, sizeZ, nuclei);
        var partition = new SlabPartition(sizeX, sizeY, sizeZ, comm.Size); // pas na proces
        int cellCount = sizeX * sizeY * sizeZ;
        var rng = new Random(seed);

        // Alokacja: tylko własny pas + 2 warstwy nadmiarowe.
        long t = Stopwatch.GetTimestamp();
        var grid = new HaloGrid(comm, sizeX, sizeY, sizeZ, neighbourhood, boundary,
                                partition.FirstLayer(comm.Rank), partition.LayerCount(comm.Rank));
        var inFront = new bool[grid.Cells.Length];
        var slab = new ParallelFrontierGrainGrowth.Slab
        {
            Start = grid.OwnedStart, End = grid.OwnedEnd,
            Neighbours = new int[grid.Index.Count], Ids = new int[grid.Index.Count], Hits = new int[grid.Index.Count],
        };
        if (log != null)
            log.AllocationMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        // 1–2. Zarodkowanie i pierwsza wymiana warstw nadmiarowych.
        t = Stopwatch.GetTimestamp();
        ScatterNuclei(comm, grid, partition, cellCount, nuclei, rng, slab.Filled);
        grid.Exchange(slab.Filled);
        if (log != null)
            log.InitMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        int emptyCells = cellCount - nuclei;
        int steps = 0;
        Span<int> mine = stackalloc int[2];

        while (emptyCells > 0)
        {
            long stepStart = Stopwatch.GetTimestamp();

            // A. Front własnego pasa (od komórek zapełnionych w poprzednim kroku – własnych i nadmiarowych).
            ParallelFrontierGrainGrowth.MarkFront(slab, grid.Cells, inFront, grid.Index);
            ParallelFrontierGrainGrowth.EvaluateFront(slab, grid.Cells, inFront, grid.Index);

            // B. Ile losowań i zapełnień ma każdy proces → przewinięcie generatora i własne losowania.
            int draws = ParallelFrontierGrainGrowth.CountDraws(slab);
            mine[0] = draws;
            mine[1] = slab.Front.Count;
            int[] all = comm.Allgather(mine);
            long drawsBefore = 0, drawsTotal = 0;
            int changed = 0;
            for (int r = 0; r < comm.Size; r++)
            {
                if (r < comm.Rank)
                    drawsBefore += all[2 * r];
                drawsTotal += all[2 * r];
                changed += all[2 * r + 1];
            }
            Skip(rng, drawsBefore);
            ParallelFrontierGrainGrowth.DrawTies(slab, rng);
            Skip(rng, drawsTotal - drawsBefore - draws);

            // C. Zmiany we własnym pasie, potem wymiana granic z sąsiadami.
            ParallelFrontierGrainGrowth.ApplyChanges(slab, grid.Cells); // slab.Filled = właśnie zapełnione
            grid.Exchange(slab.Filled);

            emptyCells -= changed;
            steps++;
            log?.Steps.Add(new StepTime(steps, changed, emptyCells, Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds));

            if (changed == 0)
                break; // zabezpieczenie jak w wersji sekwencyjnej
        }

        return (grid.GatherToRoot(cellCount, partition.Start), steps);
    }

    // Proces 0 losuje zarodki dla całej siatki i rozsyła: do procesu r idzie [liczba losowań (2 × int), pary (indeks, ID)…]
    // tylko dla zarodków z jego pasa. Liczbę losowań dostają wszyscy – o tyle przewijają swój generator.
    private static void ScatterNuclei(Comm comm, HaloGrid grid, SlabPartition partition, int cellCount, int nuclei,
                                      Random rng, List<int> filled)
    {
        int[] message;
        if (comm.Rank == 0)
        {
            var positions = CaRules.PickNucleiPositions(cellCount, nuclei, rng, out long draws);
            var perRank = new List<int>[comm.Size];
            for (int r = 0; r < comm.Size; r++)
                perRank[r] = [(int)draws, (int)(draws >> 32)];
            for (int n = 0; n < nuclei; n++)
            {
                int r = OwnerOf(partition, positions[n]);
                perRank[r].Add(positions[n]);
                perRank[r].Add(n + 1);
            }
            for (int r = 1; r < comm.Size; r++)
                comm.Send(r, TagNuclei, perRank[r].ToArray());
            message = perRank[0].ToArray();
        }
        else
        {
            message = comm.RecvInts(0, TagNuclei);
            long draws = (uint)message[0] | ((long)message[1] << 32);
            Skip(rng, draws);
        }

        for (int k = 2; k < message.Length; k += 2)
        {
            int local = message[k] - grid.GlobalOffset;
            grid.Cells[local] = message[k + 1];
            filled.Add(local);
        }
    }

    private static int OwnerOf(SlabPartition partition, int cell)
    {
        int r = 0;
        while (cell >= partition.End(r))
            r++;
        return r;
    }

    // Przewinięcie generatora: Next() i Next(n) zużywają po jednej liczbie z ciągu.
    private static void Skip(Random rng, long count)
    {
        for (long i = 0; i < count; i++)
            rng.Next();
    }
}
