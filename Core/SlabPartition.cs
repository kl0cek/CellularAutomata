namespace CellularAutomata;

// Podział siatki na pasy (Lab 9): warstwy wzdłuż osi Z, a w 2D (sizeZ = 1) wzdłuż osi Y.
// Indeks komórki to x + sizeX * (y + sizeY * z), więc pas złożony z całych warstw to ciągły zakres
// indeksów [Start(s), End(s)). Pasy w kolejności 0, 1, 2… dają razem kolejność indeksów całej siatki.
public sealed class SlabPartition
{
    private readonly int[] _bounds; // granice pasów w indeksach komórek: pas s = [_bounds[s], _bounds[s + 1])

    public SlabPartition(int sizeX, int sizeY, int sizeZ, int count)
    {
        bool is3D = sizeZ > 1;
        Layers = is3D ? sizeZ : sizeY;
        int layerSize = is3D ? sizeX * sizeY : sizeX;
        Axis = is3D ? 'Z' : 'Y';

        if (count < 1 || count > Layers)
            throw new ArgumentException($"Liczba pasów (SplitInZdim) musi być od 1 do {Layers} (rozmiar w osi {Axis}).");

        LayerSize = layerSize;

        // Warstwy dzielimy możliwie równo: pierwsze pasy dostają o jedną warstwę więcej, jeśli się nie dzieli.
        _bounds = new int[count + 1];
        for (int s = 0; s <= count; s++)
            _bounds[s] = (int)((long)Layers * s / count) * layerSize;
    }

    public int Count => _bounds.Length - 1;
    public int Layers { get; }  // liczba warstw w osi podziału
    public char Axis { get; }   // 'Z' albo 'Y' (2D)
    public int LayerSize { get; } // liczba komórek w jednej warstwie

    // Pierwsza warstwa pasa i liczba jego warstw (Lab 10: pas procesu).
    public int FirstLayer(int slab) => _bounds[slab] / LayerSize;
    public int LayerCount(int slab) => (_bounds[slab + 1] - _bounds[slab]) / LayerSize;

    public int Start(int slab) => _bounds[slab];
    public int End(int slab) => _bounds[slab + 1];
}
