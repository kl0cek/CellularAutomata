using System.Buffers.Text;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace CellularAutomata;

// Lab 11: równoległy zapis mikrostruktury – każdy proces zapisuje swój pas sam, bez zbierania siatki w procesie 0.
// Format pliku jest ten sam co w ResultWriter.WriteMorphologyFast (nagłówek + „x y z id” w kolejności indeksów),
// a pasy to kolejne warstwy, więc fragment procesu r w pliku to ciągły blok linii zaraz za fragmentem procesu r - 1.
//
//   SharedFile     – jeden plik (≈ MPI_File_open + MPI_File_write_at). Linie mają różną długość (różna liczba cyfr),
//                    więc każdy proces najpierw liczy, ile bajtów zajmie jego fragment; po wymianie tych liczb
//                    (Allgather) offset procesu r = suma długości procesów 0..r-1 (≈ MPI_Exscan). Proces 0 zakłada plik
//                    o docelowej długości, potem wszyscy piszą jednocześnie, każdy w swoje miejsce. Plik wychodzi
//                    identyczny co do bajtu z zapisem sekwencyjnym.
//   FilePerProcess – każdy proces swój plik Micro.p00.txt, Micro.p01.txt… (nagłówek tylko w p00). Najprostsze –
//                    bez liczenia długości i offsetów – ale plików jest tyle, ile procesów; sklejone po kolei
//                    (cat Micro.p*.txt) dają ten sam Micro.txt.
//
// Formatowanie liczb (Utf8Formatter) jest najdroższą częścią zapisu i teraz robi je każdy proces dla swojej części.
public static class ParallelFileWriter
{
    private const int BufferBytes = 1 << 20;

    public static string PartPath(string path, int rank) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "",
                     $"{Path.GetFileNameWithoutExtension(path)}.p{rank:D2}{Path.GetExtension(path)}");

    // Wołają wszystkie procesy. Zwraca czasy procesu 0 (utworzenie / zapis do końca ostatniego procesu) i rozmiar danych.
    public static FileWriteTime Write(Comm comm, HaloGrid grid, int sizeX, int sizeY, int sizeZ, string path, MpiOutput mode)
    {
        comm.Barrier();
        long t = Stopwatch.GetTimestamp();
        byte[] header = comm.Rank == 0 ? Encoding.UTF8.GetBytes(ResultWriter.MorphologyHeader(sizeX, sizeY, sizeZ)) : [];

        string myPath;
        long offset = 0, total = 0;
        if (mode == MpiOutput.SharedFile)
        {
            // Długości fragmentów wszystkich procesów → offset mój (≈ MPI_Exscan) i rozmiar pliku.
            long mine = header.Length + CountBytes(grid, sizeX, sizeY);
            long[] lengths = comm.AllgatherDirect<long>([mine]);
            offset = lengths.Take(comm.Rank).Sum();
            total = lengths.Sum();
            myPath = path;
            if (comm.Rank == 0)
            {
                CreateDirectoryFor(path);
                using var created = File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                RandomAccess.SetLength(created, total);
            }
            comm.Barrier(); // plik istnieje i ma docelową długość – dopiero teraz inni go otwierają
        }
        else
        {
            myPath = PartPath(path, comm.Rank);
            CreateDirectoryFor(path);
            if (comm.Rank == 0)
                RemoveStaleParts(path, comm.Size);
        }

        double createMs;
        long written;
        using (var handle = File.OpenHandle(myPath, mode == MpiOutput.SharedFile ? FileMode.Open : FileMode.Create,
                                            FileAccess.Write, FileShare.ReadWrite))
        {
            createMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            t = Stopwatch.GetTimestamp();
            written = WriteLines(handle, offset, header, grid, sizeX, sizeY);
        }
        if (mode == MpiOutput.FilePerProcess)
            total = comm.AllgatherDirect<long>([written]).Sum(); // też czeka na wszystkich
        else
            comm.Barrier(); // wszyscy skończyli – plik kompletny
        return new FileWriteTime(createMs, Stopwatch.GetElapsedTime(t).TotalMilliseconds, total);
    }

    // Linie „x y z id\n” własnych komórek w kolejności indeksów, od pozycji offset; bufor 1 MB. Zwraca liczbę bajtów.
    private static long WriteLines(SafeFileHandle handle, long offset, byte[] header, HaloGrid grid, int sizeX, int sizeY)
    {
        var buffer = new byte[BufferBytes];
        const int maxLine = 4 * 11 + 4;
        long start = offset;
        header.CopyTo(buffer, 0);
        int used = header.Length;

        var (x, y, z) = Coordinates(grid.OwnedStart + grid.GlobalOffset, sizeX, sizeY);
        var cells = grid.Cells;
        for (int i = grid.OwnedStart; i < grid.OwnedEnd; i++)
        {
            if (buffer.Length - used < maxLine)
            {
                RandomAccess.Write(handle, buffer.AsSpan(0, used), offset);
                offset += used;
                used = 0;
            }
            used += WriteInt(buffer, used, x, (byte)' ');
            used += WriteInt(buffer, used, y, (byte)' ');
            used += WriteInt(buffer, used, z, (byte)' ');
            used += WriteInt(buffer, used, cells[i], (byte)'\n');
            if (++x == sizeX)
            {
                x = 0;
                if (++y == sizeY)
                {
                    y = 0;
                    z++;
                }
            }
        }
        RandomAccess.Write(handle, buffer.AsSpan(0, used), offset);
        return offset + used - start;
    }

    // Ile bajtów zajmą linie własnych komórek (bez zapisywania) – potrzebne do offsetów, zanim ktokolwiek zacznie pisać.
    private static long CountBytes(HaloGrid grid, int sizeX, int sizeY)
    {
        var (x, y, z) = Coordinates(grid.OwnedStart + grid.GlobalOffset, sizeX, sizeY);
        var cells = grid.Cells;
        long bytes = 0;
        for (int i = grid.OwnedStart; i < grid.OwnedEnd; i++)
        {
            bytes += Digits(x) + Digits(y) + Digits(z) + Digits(cells[i]) + 4;
            if (++x == sizeX)
            {
                x = 0;
                if (++y == sizeY)
                {
                    y = 0;
                    z++;
                }
            }
        }
        return bytes;
    }

    private static (int X, int Y, int Z) Coordinates(int index, int sizeX, int sizeY) =>
        (index % sizeX, index / sizeX % sizeY, index / sizeX / sizeY);

    private static int Digits(int value)
    {
        if (value < 0)
            return 1 + Digits(-value);
        int digits = 1;
        while (value >= 10)
        {
            value /= 10;
            digits++;
        }
        return digits;
    }

    private static int WriteInt(byte[] buffer, int at, int value, byte separator)
    {
        Utf8Formatter.TryFormat(value, buffer.AsSpan(at), out int written);
        buffer[at + written] = separator;
        return written + 1;
    }

    // Pliki części z poprzedniego uruchomienia na większej liczbie procesów – inaczej „cat Micro.p*.txt” by je dokleił.
    private static void RemoveStaleParts(string path, int processes)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string pattern = $"{Path.GetFileNameWithoutExtension(path)}.p??{Path.GetExtension(path)}";
        foreach (string file in Directory.GetFiles(directory, pattern))
        {
            string number = Path.GetFileNameWithoutExtension(file)[^2..];
            if (int.TryParse(number, out int rank) && rank >= processes)
                File.Delete(file);
        }
    }

    private static void CreateDirectoryFor(string path)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
    }
}
