using System.Diagnostics;

namespace CellularAutomata;

// Rozrost ziaren CA – wersja rozproszona (Lab 10–11), model pamięci rozproszonej: P procesów, każdy ma tylko swój pas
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
//   Wynik zostaje w pasach – zebranie albo równoległy zapis robi DistributedSession.
//
// Wynik jest identyczny co do bitu z wersją sekwencyjną. Wersja sekwencyjna losuje remisy jednym generatorem,
// w kolejności indeksów, czyli: najpierw wszystkie komórki frontu procesu 0, potem procesu 1 itd. Każdy proces ma
// więc ten sam generator Random(seed) i w każdym kroku:
//   - wszyscy wymieniają się liczbą swoich losowań (Allgather – przy okazji też liczbą zapełnionych komórek),
//   - proces r przewija generator o losowania procesów 0..r-1, losuje swoje i przewija o resztę.
// Po kroku wszystkie generatory są w tym samym stanie, a każdy proces wylosował dokładnie te liczby, które w wersji
// sekwencyjnej przypadłyby jego komórkom. Przewijanie to jedno wywołanie rng na komórkę frontu (tanie wobec fazy A).
//
// Lab 11 (MpiMessaging.Packed) – ten sam algorytm, inna komunikacja:
//   - warstwy wysyłane spakowane (tylko zmienione komórki – HaloGrid),
//   - Allgather bez pośrednika (każdy do każdego zamiast przez proces 0),
//   - nakładanie: po wysłaniu warstw proces od razu znakuje front od własnych nowych komórek, a warstwy sąsiadów
//     odbiera dopiero potem – w tym czasie wiadomości są w drodze.
public static class DistributedFrontierGrainGrowth
{
    private const int TagDraws = 10, TagNuclei = 11;

    public static SlabResult Generate(Comm comm, int sizeX, int sizeY, int sizeZ, int nuclei,
                                      Neighbourhood neighbourhood, Boundary boundary, int seed,
                                      MpiMessaging messaging, SimulationLog? log = null)
    {
        CaRules.Validate(sizeX, sizeY, sizeZ, nuclei);
        var partition = new SlabPartition(sizeX, sizeY, sizeZ, comm.Size); // pas na proces
        int cellCount = sizeX * sizeY * sizeZ;
        bool packed = messaging == MpiMessaging.Packed;
        var rng = new Random(seed);

        // Alokacja: tylko własny pas + 2 warstwy nadmiarowe.
        long t = Stopwatch.GetTimestamp();
        var grid = new HaloGrid(comm, sizeX, sizeY, sizeZ, neighbourhood, boundary,
                                partition.FirstLayer(comm.Rank), partition.LayerCount(comm.Rank), messaging);
        var inFront = new bool[grid.Cells.Length];
        var slab = new ParallelFrontierGrainGrowth.Slab
        {
            Start = grid.OwnedStart, End = grid.OwnedEnd,
            Neighbours = new int[grid.Index.Count], Ids = new int[grid.Index.Count], Hits = new int[grid.Index.Count],
        };
        var ghostFilled = new List<int>(); // Packed: komórki nadmiarowe zapełnione w ostatnim kroku
        if (log != null)
            log.AllocationMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        // 1–2. Zarodkowanie i pierwsza wymiana warstw nadmiarowych.
        t = Stopwatch.GetTimestamp();
        ScatterNuclei(comm, grid, partition, cellCount, nuclei, rng, slab.Filled);
        grid.Exchange(slab.Filled);
        ParallelFrontierGrainGrowth.MarkFront(slab, grid.Cells, inFront, grid.Index);
        if (log != null)
            log.InitMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        int emptyCells = cellCount - nuclei;
        int steps = 0;
        Span<int> mine = stackalloc int[2];

        while (emptyCells > 0)
        {
            long stepStart = Stopwatch.GetTimestamp();

            // A. Front własnego pasa (znaczniki ustawione na końcu poprzedniego kroku).
            ParallelFrontierGrainGrowth.EvaluateFront(slab, grid.Cells, inFront, grid.Index);

            // B. Ile losowań i zapełnień ma każdy proces → przewinięcie generatora i własne losowania.
            int draws = ParallelFrontierGrainGrowth.CountDraws(slab);
            mine[0] = draws;
            mine[1] = slab.Front.Count;
            int[] all = packed ? comm.AllgatherDirect<int>(mine) : comm.Allgather<int>(mine);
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

            // C. Zmiany we własnym pasie, wymiana granic z sąsiadami i znaczniki frontu na następny krok.
            ParallelFrontierGrainGrowth.ApplyChanges(slab, grid.Cells); // slab.Filled = właśnie zapełnione
            if (packed)
            {
                grid.SendFirstLayer();
                grid.SendLastLayer();
                ParallelFrontierGrainGrowth.MarkFront(slab, grid.Cells, inFront, grid.Index); // warstwy są w drodze
                ghostFilled.Clear();
                grid.ReceiveUpperGhost(ghostFilled);
                grid.ReceiveLowerGhost(ghostFilled);
                ParallelFrontierGrainGrowth.MarkFront(ghostFilled, slab.Neighbours, grid.Cells, inFront, grid.Index);
            }
            else
            {
                grid.Exchange(slab.Filled); // Lab 10: najpierw cała wymiana, potem znaczniki
                ParallelFrontierGrainGrowth.MarkFront(slab, grid.Cells, inFront, grid.Index);
            }

            emptyCells -= changed;
            steps++;
            log?.Steps.Add(new StepTime(steps, changed, emptyCells, Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds));

            if (changed == 0)
                break; // zabezpieczenie jak w wersji sekwencyjnej
        }

        return new SlabResult(grid, partition.Start, steps);
    }

    // Proces 0 losuje zarodki dla całej siatki i rozsyła: każdy proces dostaje liczbę losowań (o tyle przewija swój
    // generator) i tablicę struktur Nucleus – tylko zarodki z jego pasa.
    private static void ScatterNuclei(Comm comm, HaloGrid grid, SlabPartition partition, int cellCount, int nuclei,
                                      Random rng, List<int> filled)
    {
        Nucleus[] mine;
        if (comm.Rank == 0)
        {
            var positions = CaRules.PickNucleiPositions(cellCount, nuclei, rng, out long draws);
            var perRank = new List<Nucleus>[comm.Size];
            for (int r = 0; r < comm.Size; r++)
                perRank[r] = new List<Nucleus>();
            for (int n = 0; n < nuclei; n++)
                perRank[OwnerOf(partition, positions[n])].Add(new Nucleus(positions[n], n + 1));
            for (int r = 1; r < comm.Size; r++)
            {
                comm.Send<long>(r, TagDraws, [draws]);
                comm.Send<Nucleus>(r, TagNuclei, perRank[r].ToArray());
            }
            mine = perRank[0].ToArray();
        }
        else
        {
            Span<long> draws = stackalloc long[1];
            comm.Recv(0, TagDraws, draws);
            Skip(rng, draws[0]);
            mine = comm.RecvArray<Nucleus>(0, TagNuclei);
        }

        foreach (var nucleus in mine)
        {
            int local = nucleus.Index - grid.GlobalOffset;
            grid.Cells[local] = nucleus.Id;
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
