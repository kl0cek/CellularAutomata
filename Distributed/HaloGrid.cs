namespace CellularAutomata;

// Lab 10: pas siatki należący do jednego procesu + komórki nadmiarowe (warstwy „duchy”, ang. ghost/halo).
//
//   lokalna warstwa 0          – kopia ostatniej warstwy procesu poniżej (rank - 1),
//   lokalne warstwy 1 .. L     – własne warstwy procesu (globalnie FirstLayer .. FirstLayer + L - 1),
//   lokalna warstwa L + 1      – kopia pierwszej warstwy procesu powyżej (rank + 1).
//
// Sąsiedztwo sięga jednej warstwy, więc do policzenia własnych komórek wystarczy po jednej warstwie z każdej strony.
// Proces liczy tylko własne warstwy; warstwy nadmiarowe odświeża wymiana z sąsiadami (Exchange).
// Procesy tworzą pierścień: przy brzegach periodycznych proces 0 i P-1 też są sąsiadami. Przy pochłaniających
// za brzegiem siatki nic nie ma – tej wymiany nie robimy, a NeighbourIndex pomija te komórki.
// Indeks lokalny = indeks globalny - GlobalOffset; własne komórki to ciągły zakres [OwnedStart, OwnedEnd).
public sealed class HaloGrid
{
    // Tagi wiadomości: „w dół” – moja pierwsza warstwa do procesu poniżej, „w górę” – ostatnia do procesu powyżej.
    private const int TagDown = 1, TagUp = 2, TagScatter = 3, TagGather = 4;

    private readonly Comm _comm;
    private readonly int _below, _above;            // numery sąsiednich procesów w pierścieniu
    private readonly bool _hasBelow, _hasAbove;     // czy po tej stronie w ogóle jest siatka (pochłaniające: nie)
    private readonly int[] _incoming;               // bufor na warstwę, gdy trzeba wykryć zmienione komórki

    public HaloGrid(Comm comm, int sizeX, int sizeY, int sizeZ, Neighbourhood neighbourhood, Boundary boundary,
                    int firstLayer, int layers)
    {
        bool is3D = sizeZ > 1;
        int globalLayers = is3D ? sizeZ : sizeY;
        _comm = comm;
        LayerSize = is3D ? sizeX * sizeY : sizeX;
        FirstLayer = firstLayer;
        Layers = layers;
        Cells = new int[LayerSize * (layers + 2)];
        Index = new NeighbourIndex(sizeX, sizeY, sizeZ, neighbourhood, boundary, firstLayer - 1, layers + 2);

        _below = (comm.Rank - 1 + comm.Size) % comm.Size;
        _above = (comm.Rank + 1) % comm.Size;
        _hasBelow = boundary == Boundary.Periodic || firstLayer > 0;
        _hasAbove = boundary == Boundary.Periodic || firstLayer + layers < globalLayers;
        _incoming = new int[LayerSize];
    }

    public int LayerSize { get; }
    public int FirstLayer { get; }   // globalny numer pierwszej własnej warstwy
    public int Layers { get; }       // liczba własnych warstw
    public int[] Cells { get; }      // pas z warstwami nadmiarowymi
    public NeighbourIndex Index { get; }

    public int OwnedStart => LayerSize;
    public int OwnedEnd => LayerSize * (Layers + 1);
    public int GlobalOffset => (FirstLayer - 1) * LayerSize;
    public Span<int> Owned => Cells.AsSpan(OwnedStart, OwnedEnd - OwnedStart);

    // Pełna wymiana: obie warstwy nadmiarowe. changed != null → dopisuje indeksy komórek nadmiarowych,
    // które się zmieniły (CA: zapełnione u sąsiada w ostatnim kroku – od nich rośnie front po mojej stronie).
    // Kolejność odbioru (najpierw od procesu powyżej) jest ważna przy 1 i 2 procesach – wtedy „powyżej” i „poniżej”
    // to ten sam proces, a jego wiadomości przychodzą w kolejności wysłania: najpierw „w dół”, potem „w górę”.
    public void Exchange(List<int>? changed = null)
    {
        SendFirstLayer();
        SendLastLayer();
        ReceiveUpperGhost(changed);
        ReceiveLowerGhost(changed);
    }

    public void SendFirstLayer()
    {
        if (_hasBelow)
            _comm.Send(_below, TagDown, Cells.AsSpan(OwnedStart, LayerSize));
    }

    public void SendLastLayer()
    {
        if (_hasAbove)
            _comm.Send(_above, TagUp, Cells.AsSpan(OwnedEnd - LayerSize, LayerSize));
    }

    public void ReceiveUpperGhost(List<int>? changed = null)
    {
        if (_hasAbove)
            Receive(_above, TagDown, OwnedEnd, changed);
    }

    public void ReceiveLowerGhost(List<int>? changed = null)
    {
        if (_hasBelow)
            Receive(_below, TagUp, 0, changed);
    }

    // Proces 0 rozsyła całą siatkę: każdy proces dostaje swój pas (≈ MPI_Scatterv). rankStart(r) – globalny indeks
    // pierwszej komórki procesu r; rankStart(Size) – koniec siatki. W procesie 0 full to cała siatka, w innych – null.
    public void ScatterFromRoot(int[]? full, Func<int, int> rankStart)
    {
        if (_comm.Rank != 0)
        {
            _comm.Recv(0, TagScatter, Owned);
            return;
        }
        for (int r = 1; r < _comm.Size; r++)
            _comm.Send(r, TagScatter, full!.AsSpan(rankStart(r), rankStart(r + 1) - rankStart(r)));
        full!.AsSpan(0, rankStart(1)).CopyTo(Owned);
    }

    // Proces 0 składa całą siatkę z pasów (≈ MPI_Gatherv); w pozostałych procesach zwraca null.
    public int[]? GatherToRoot(int cellCount, Func<int, int> rankStart)
    {
        if (_comm.Rank != 0)
        {
            _comm.Send(0, TagGather, Owned);
            return null;
        }
        var cells = new int[cellCount];
        Owned.CopyTo(cells);
        for (int r = 1; r < _comm.Size; r++)
            _comm.Recv(r, TagGather, cells.AsSpan(rankStart(r), rankStart(r + 1) - rankStart(r)));
        return cells;
    }

    private void Receive(int source, int tag, int at, List<int>? changed)
    {
        var ghost = Cells.AsSpan(at, LayerSize);
        if (changed == null)
        {
            _comm.Recv(source, tag, ghost);
            return;
        }
        _comm.Recv(source, tag, _incoming);
        for (int k = 0; k < LayerSize; k++)
            if (ghost[k] != _incoming[k])
            {
                ghost[k] = _incoming[k];
                changed.Add(at + k);
            }
    }
}
