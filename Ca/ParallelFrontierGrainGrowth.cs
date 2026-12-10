using System.Diagnostics;

namespace CellularAutomata;

// Rozrost ziaren CA – wersja wielowątkowa (Lab 9), model pamięci wspólnej.
// Siatka jest dzielona na pasy (SlabPartition); każdy pas liczy inny wątek (Parallel.For ≈ „omp parallel for”).
//
// Wynik jest identyczny co do bitu z FrontierGrainGrowth (i z naiwną VectorGrainGrowth) dla dowolnej liczby
// wątków i pasów. Jedyna losowość w kroku CA to rng.Next(ties) przy remisie, wołane raz na komórkę frontu
// w kolejności indeksów. Dlatego krok ma trzy fazy:
//   A (równolegle)   – każdy pas: znajduje swój front, zlicza sąsiadów, zapisuje zwycięzcę albo listę remisujących,
//   B (sekwencyjnie) – jedno przejście po froncie w kolejności indeksów: rng.Next(ties) jak w wersji sekwencyjnej,
//   C (równolegle)   – wpisanie nowych ID do siatki i przygotowanie frontu na następny krok.
// Faza B to jedno losowanie na komórkę frontu – najdroższe (zliczanie sąsiadów) jest w fazie A.
// Fazy (MarkFront, EvaluateFront, DrawTies, ApplyChanges) są internal – używa ich też wersja rozproszona (Lab 10).
public static class ParallelFrontierGrainGrowth
{
    // Dane jednego pasa. Każdy pas ma własne listy i bufory, więc wątki nie dzielą niczego poza siatką.
    internal sealed class Slab
    {
        public int Start, End;                 // zakres indeksów [Start, End)
        public List<int> Filled = new();       // komórki tego pasa zapełnione w poprzednim kroku
        public List<int> Front = new();        // komórki frontu w kolejności indeksów
        public readonly List<int> Ties = new();        // liczba remisujących ID (1 = jednoznaczny zwycięzca)
        public readonly List<int> Result = new();      // nowe ID; przy remisie – początek listy w Candidates
        public readonly List<int> Candidates = new();  // remisujące ID, w kolejności jak w PickMostFrequent
        public int[] Neighbours = [], Ids = [], Hits = [];
    }

    public static (int[] Cells, int Steps) Generate(int sizeX, int sizeY, int sizeZ, int nuclei,
                                                     Neighbourhood neighbourhood, Boundary boundary, int seed,
                                                     int threads, int slabCount, SimulationLog? log = null)
    {
        CaRules.Validate(sizeX, sizeY, sizeZ, nuclei);
        if (threads < 1)
            throw new ArgumentException("Liczba wątków (Threads) musi być dodatnia.");
        var rng = new Random(seed);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = threads };

        // Alokacja pamięci – tak jak w wersji sekwencyjnej: siatka + znaczniki frontu.
        long t = Stopwatch.GetTimestamp();
        var cells = new int[sizeX * sizeY * sizeZ];
        var inFront = new bool[cells.Length];
        if (log != null)
            log.AllocationMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        // Zarodkowanie – sekwencyjnie, te same pozycje co w pozostałych wersjach.
        t = Stopwatch.GetTimestamp();
        var positions = CaRules.PickNucleiPositions(cells.Length, nuclei, rng);
        for (int n = 0; n < nuclei; n++)
            cells[positions[n]] = n + 1;
        if (log != null)
            log.InitMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;

        var index = new NeighbourIndex(sizeX, sizeY, sizeZ, neighbourhood, boundary);
        var partition = new SlabPartition(sizeX, sizeY, sizeZ, slabCount);
        var slabs = new Slab[partition.Count];
        for (int s = 0; s < slabs.Length; s++)
            slabs[s] = new Slab
            {
                Start = partition.Start(s), End = partition.End(s),
                Neighbours = new int[index.Count], Ids = new int[index.Count], Hits = new int[index.Count],
            };

        // Zarodki trafiają do pasów, w których leżą (pasy to ciągłe zakresy indeksów).
        foreach (int p in positions)
            slabs[SlabOf(slabs, p)].Filled.Add(p);

        int emptyCells = cells.Length - nuclei;
        int steps = 0;

        while (emptyCells > 0)
        {
            long stepStart = Stopwatch.GetTimestamp();

            // 0. Znaczniki frontu: puste komórki obok zapełnionych w poprzednim kroku.
            // Sąsiad może leżeć w pasie obok – wtedy dwa wątki mogą wpisać true w to samo miejsce.
            // To bezpieczne: obie wpisują tę samą wartość, a siatki w tej fazie nikt nie zmienia.
            Parallel.For(0, slabs.Length, parallel, s => MarkFront(slabs[s], cells, inFront, index));

            // A. Front każdego pasa i zwycięzcy (bez losowania).
            Parallel.For(0, slabs.Length, parallel, s => EvaluateFront(slabs[s], cells, inFront, index));

            // B. Losowanie przy remisach – jedno przejście w kolejności indeksów (pas 0, 1, 2…, w pasie rosnąco),
            // czyli dokładnie w tej kolejności, w jakiej wersja sekwencyjna woła PickMostFrequent.
            int changed = 0;
            foreach (var slab in slabs)
            {
                DrawTies(slab, rng);
                changed += slab.Front.Count;
            }

            // C. Aktualizacja synchroniczna: nowe ID do siatki; front staje się „zapełnionymi” na następny krok.
            Parallel.For(0, slabs.Length, parallel, s => ApplyChanges(slabs[s], cells));

            emptyCells -= changed;
            steps++;
            log?.Steps.Add(new StepTime(steps, changed, emptyCells, Stopwatch.GetElapsedTime(stepStart).TotalMilliseconds));

            if (changed == 0)
                break; // zabezpieczenie: nic już nie może urosnąć
        }

        return (cells, steps);
    }

    internal static void MarkFront(Slab slab, int[] cells, bool[] inFront, NeighbourIndex index) =>
        MarkFront(slab.Filled, slab.Neighbours, cells, inFront, index);

    // To samo dla dowolnej listy zapełnionych komórek (Lab 11: osobno własne i te z warstw nadmiarowych).
    internal static void MarkFront(List<int> filled, int[] neighbours, int[] cells, bool[] inFront, NeighbourIndex index)
    {
        foreach (int c in filled)
        {
            int count = index.Fill(c, neighbours);
            for (int k = 0; k < count; k++)
            {
                int n = neighbours[k];
                if (cells[n] == CaRules.Empty)
                    inFront[n] = true;
            }
        }
    }

    // Front pasa w kolejności indeksów. Znaczniki przeglądamy przez IndexOf (wektorowo), bo zwykle są rzadkie.
    internal static void EvaluateFront(Slab slab, int[] cells, bool[] inFront, NeighbourIndex index)
    {
        slab.Front.Clear();
        slab.Ties.Clear();
        slab.Result.Clear();
        slab.Candidates.Clear();
        var (neighbours, ids, hits) = (slab.Neighbours, slab.Ids, slab.Hits);

        int i = slab.Start;
        while (true)
        {
            int found = inFront.AsSpan(i, slab.End - i).IndexOf(true);
            if (found < 0)
                break;
            i += found;
            inFront[i] = false;

            int distinct = 0;
            int count = index.Fill(i, neighbours);
            for (int k = 0; k < count; k++)
                CaRules.CountNeighbour(cells[neighbours[k]], ids, hits, ref distinct);

            // Najczęstsze ID – to samo co PickMostFrequent, tylko bez losowania (to robi faza B).
            int best = 0, ties = 0;
            for (int j = 0; j < distinct; j++)
            {
                if (hits[j] > best) { best = hits[j]; ties = 1; }
                else if (hits[j] == best) ties++;
            }

            slab.Front.Add(i);
            slab.Ties.Add(ties);
            if (ties <= 1)
            {
                int winner = CaRules.Empty;
                for (int j = 0; j < distinct; j++)
                    if (hits[j] == best) { winner = ids[j]; break; }
                slab.Result.Add(winner);
            }
            else
            {
                // Remis: zapamiętujemy remisujące ID w kolejności z ids – faza B wybierze pick-te z nich.
                slab.Result.Add(slab.Candidates.Count);
                for (int j = 0; j < distinct; j++)
                    if (hits[j] == best)
                        slab.Candidates.Add(ids[j]);
            }
            i++;
        }
    }

    // Faza B dla jednego pasa: rng.Next(ties) dla każdej komórki frontu z sąsiadami-ziarnami, w kolejności indeksów.
    internal static void DrawTies(Slab slab, Random rng)
    {
        for (int k = 0; k < slab.Front.Count; k++)
        {
            int ties = slab.Ties[k];
            if (ties == 0)
                continue; // brak sąsiadów-ziaren: PickMostFrequent nie losuje (w praktyce nie występuje)
            int pick = rng.Next(ties);
            if (ties > 1)
                slab.Result[k] = slab.Candidates[slab.Result[k] + pick];
        }
    }

    // Ile liczb losowych zużyje DrawTies (komórki frontu z co najmniej jednym sąsiadem-ziarnem).
    internal static int CountDraws(Slab slab)
    {
        int draws = 0;
        foreach (int ties in slab.Ties)
            if (ties > 0)
                draws++;
        return draws;
    }

    internal static void ApplyChanges(Slab slab, int[] cells)
    {
        for (int k = 0; k < slab.Front.Count; k++)
            cells[slab.Front[k]] = slab.Result[k];
        (slab.Filled, slab.Front) = (slab.Front, slab.Filled);
    }

    private static int SlabOf(Slab[] slabs, int cell)
    {
        int s = 0;
        while (cell >= slabs[s].End)
            s++;
        return s;
    }
}
