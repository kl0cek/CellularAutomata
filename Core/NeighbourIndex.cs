namespace CellularAutomata;

// Indeksy sąsiadów komórki w płaskim wektorze (Lab 8 – optymalizacja wersji sekwencyjnej).
// Komórka z dala od brzegu ma sąsiadów pod stałymi przesunięciami: i + Linear[k], bez dzielenia
// i bez warunków brzegowych. Pełne CaRules.ApplyBoundary zostaje tylko dla komórek przy brzegu.
// Kolejność sąsiadów jest ta sama co w CaRules.BuildOffsets, więc wyniki się nie zmieniają.
//
// Lab 10: drugi konstruktor – indeksy w pasie jednego procesu (warstwy nadmiarowe po obu stronach, patrz HaloGrid).
// Wtedy siatka lokalna ma w osi podziału (Z, w 2D – Y) tylko localLayers warstw, a brzeg w tej osi rozstrzygamy
// według współrzędnej globalnej: pochłaniający – sąsiad poza całą siatką odpada; periodyczny – sąsiad zza brzegu
// leży już w warstwie nadmiarowej (przysłał ją proces z drugiego końca), więc niczego nie zawijamy.
public sealed class NeighbourIndex
{
    private enum SplitAxis { None, Y, Z }

    private readonly int _sizeX, _sizeY, _sizeZ;  // rozmiary siatki lokalnej (bez okna – całej)
    private readonly Boundary _boundary;
    private readonly (int Dx, int Dy, int Dz)[] _offsets;

    // Komórka jest wewnętrzna (wszyscy sąsiedzi pod stałymi przesunięciami), gdy Lo < y < Hi i Lo < z < Hi.
    private readonly int _yLo, _yHi, _zLo, _zHi;

    // Okno (Lab 10): oś podziału, globalny numer lokalnej warstwy 0 i liczba warstw całej siatki w tej osi.
    private readonly SplitAxis _split;
    private readonly int _firstLayer, _globalLayers;

    public NeighbourIndex(int sizeX, int sizeY, int sizeZ, Neighbourhood neighbourhood, Boundary boundary)
        : this(sizeX, sizeY, sizeZ, neighbourhood, boundary, SplitAxis.None, 0, 0)
    {
    }

    // Pas: warstwy firstLayer .. firstLayer + localLayers - 1 (numery globalne; mogą wyjść poza siatkę o 1 –
    // to warstwy nadmiarowe przy brzegu). sizeX, sizeY, sizeZ – rozmiary CAŁEJ siatki.
    public NeighbourIndex(int sizeX, int sizeY, int sizeZ, Neighbourhood neighbourhood, Boundary boundary,
                          int firstLayer, int localLayers)
        : this(sizeX, sizeZ > 1 ? sizeY : localLayers, sizeZ > 1 ? localLayers : 1,
               neighbourhood, boundary, sizeZ > 1 ? SplitAxis.Z : SplitAxis.Y, firstLayer, sizeZ > 1 ? sizeZ : sizeY)
    {
    }

    private NeighbourIndex(int sizeX, int sizeY, int sizeZ, Neighbourhood neighbourhood, Boundary boundary,
                           SplitAxis split, int firstLayer, int globalLayers)
    {
        _sizeX = sizeX;
        _sizeY = sizeY;
        _sizeZ = sizeZ;
        _boundary = boundary;
        _split = split;
        _firstLayer = firstLayer;
        _globalLayers = globalLayers;
        bool is3D = split == SplitAxis.Z || sizeZ > 1;
        _offsets = CaRules.BuildOffsets(neighbourhood, is3D);

        (_yLo, _yHi) = split == SplitAxis.Y ? WindowBounds(sizeY) : (0, sizeY - 1);
        (_zLo, _zHi) = split == SplitAxis.Z ? WindowBounds(sizeZ)
                     : is3D ? (0, sizeZ - 1)
                     : (-1, 1); // 2D: z = 0 zawsze „wewnątrz”

        Linear = new int[_offsets.Length];
        for (int k = 0; k < _offsets.Length; k++)
        {
            var (dx, dy, dz) = _offsets[k];
            Linear[k] = dx + sizeX * (dy + sizeY * dz);
        }
    }

    // Przesunięcia indeksu do sąsiadów komórki wewnętrznej.
    public int[] Linear { get; }

    // Największa możliwa liczba sąsiadów (26, 6, 8 albo 4) – rozmiar bufora dla Fill.
    public int Count => Linear.Length;

    // Wpisuje do result indeksy sąsiadów komórki i; zwraca, ilu ich jest
    // (przy brzegach pochłaniających komórka brzegowa ma ich mniej).
    public int Fill(int i, int[] result)
    {
        int x = i % _sizeX;
        int rest = i / _sizeX;
        int y = rest % _sizeY;
        int z = rest / _sizeY;

        bool interior = x > 0 && x < _sizeX - 1 &&
                        y > _yLo && y < _yHi &&
                        z > _zLo && z < _zHi;
        if (interior)
        {
            var linear = Linear;
            for (int k = 0; k < linear.Length; k++)
                result[k] = i + linear[k];
            return linear.Length;
        }

        return FillAtBoundary(x, y, z, result);
    }

    // Wpisuje do result stany sąsiadów komórki i (a nie ich indeksy); zwraca, ilu ich jest.
    // Dla komórki wewnętrznej czyta siatkę od razu, bez pośredniej tablicy indeksów.
    public int FillStates(int[] cells, int i, int[] result)
    {
        int x = i % _sizeX;
        int rest = i / _sizeX;
        int y = rest % _sizeY;
        int z = rest / _sizeY;

        bool interior = x > 0 && x < _sizeX - 1 &&
                        y > _yLo && y < _yHi &&
                        z > _zLo && z < _zHi;
        if (interior)
        {
            var linear = Linear;
            for (int k = 0; k < linear.Length; k++)
                result[k] = cells[i + linear[k]];
            return linear.Length;
        }

        int count = FillAtBoundary(x, y, z, result);
        for (int k = 0; k < count; k++)
            result[k] = cells[result[k]];
        return count;
    }

    // Komórka przy brzegu: jak w wersji naiwnej, z zawijaniem albo pominięciem sąsiada.
    private int FillAtBoundary(int x, int y, int z, int[] result)
    {
        int count = 0;
        foreach (var (dx, dy, dz) in _offsets)
        {
            int nx = x + dx, ny = y + dy, nz = z + dz;
            if (CaRules.ApplyBoundary(ref nx, _sizeX, _boundary) &&
                (_split == SplitAxis.Y ? InWindow(ny) : CaRules.ApplyBoundary(ref ny, _sizeY, _boundary)) &&
                (_split == SplitAxis.Z ? InWindow(nz) : CaRules.ApplyBoundary(ref nz, _sizeZ, _boundary)))
                result[count++] = nx + _sizeX * (ny + _sizeY * nz);
        }
        return count;
    }

    // Okno: sąsiad musi leżeć w pasie (z warstwami nadmiarowymi), a przy brzegu pochłaniającym – w całej siatce.
    private bool InWindow(int local) =>
        local >= 0 && local < (_split == SplitAxis.Z ? _sizeZ : _sizeY) &&
        (_boundary == Boundary.Periodic || (uint)(local + _firstLayer) < (uint)_globalLayers);

    // Granice „wnętrza” w osi podziału: sąsiedzi ±1 mieszczą się w pasie i (brzeg pochłaniający) w całej siatce.
    private (int Lo, int Hi) WindowBounds(int localLayers) => _boundary == Boundary.Periodic
        ? (0, localLayers - 1)
        : (Math.Max(0, -_firstLayer), Math.Min(localLayers - 1, _globalLayers - 1 - _firstLayer));
}
