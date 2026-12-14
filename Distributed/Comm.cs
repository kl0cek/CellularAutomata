using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;

namespace CellularAutomata;

// Lab 10: komunikacja między procesami na soketach TCP – mały odpowiednik MPI (model pamięci rozproszonej).
// Każdy proces to osobny program z własną pamięcią; dane wymieniają tylko przez wiadomości.
//
//   Comm.Launch(P)         – proces 0 (≈ mpirun -np P): startuje procesy 1..P-1 i łączy wszystkich ze wszystkimi,
//   Comm.Join(rank, P, …)  – proces 1..P-1: dołącza do grupy (wywołuje go Program dla argumentu mpi-worker).
//
// Każda para procesów ma jedno połączenie TCP (localhost). Wiadomość = nagłówek [tag, długość] + dane.
// Dla każdego połączenia osobny wątek od razu odbiera wiadomości do kolejki – dzięki temu Send nigdy nie czeka
// na to, aż druga strona zawoła Recv (bez zakleszczeń, gdy dwa procesy wysyłają do siebie naraz duże warstwy).
// Recv(src, tag) bierze następną wiadomość od src; wiadomości od jednego nadawcy przychodzą w kolejności wysłania.
//
// Operacje zbiorowe (Bcast, Gather, Allgather, Barrier) idą liniowo przez proces 0 – przy kilku procesach wystarcza;
// AllgatherDirect (Lab 11) – bez pośrednika.
public sealed class Comm : IDisposable
{
    // Tagi operacji zbiorowych (ujemne – tagi algorytmów są dodatnie).
    private const int TagBcast = -1, TagGather = -2, TagAllgather = -3, TagAllgatherDirect = -4;
    private const int HeaderBytes = 8;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    private readonly record struct Message(int Tag, byte[] Buffer, int Length);

    private sealed class Peer(Socket socket)
    {
        public readonly Socket Socket = socket;
        public readonly NetworkStream Stream = new(socket, ownsSocket: true);
        public readonly BlockingCollection<Message> Inbox = new();
    }

    private readonly Peer?[] _peers;                                  // _peers[Rank] = null (do siebie – _self)
    private readonly BlockingCollection<Message> _self = new();
    private readonly List<Process> _children = new();

    private Comm(int rank, int size)
    {
        Rank = rank;
        Size = size;
        _peers = new Peer?[size];
    }

    public int Rank { get; }
    public int Size { get; }

    // Statystyki do analizy: czas spędzony w Send/Recv (w tym czekanie na innych) i wysłane bajty.
    // SendMs – sama wysyłka (kopiowanie do gniazda); reszta CommMs to czekanie w Recv na wiadomość od innego procesu.
    public double CommMs { get; private set; }
    public double SendMs { get; private set; }
    public long BytesSent { get; private set; }

    public void ResetStats()
    {
        CommMs = 0;
        SendMs = 0;
        BytesSent = 0;
    }

    // ---------------- Uruchomienie grupy procesów ----------------

    public static Comm Launch(int size)
    {
        if (size < 1)
            throw new ArgumentException("Liczba procesów musi być dodatnia.");

        var comm = new Comm(0, size);
        using var listener = Listen(out int port);
        try
        {
            for (int r = 1; r < size; r++)
                comm._children.Add(StartWorker(r, size, port));

            // Każdy proces zgłasza się z numerem i portem, na którym czeka na połączenia od procesów o wyższych numerach.
            var ports = new int[size];
            var sockets = new Socket[size];
            for (int k = 1; k < size; k++)
            {
                var socket = Accept(listener, comm);
                var hello = ReadInts(socket, 2);
                (sockets[hello[0]], ports[hello[0]]) = (socket, hello[1]);
            }
            // Tablica portów do wszystkich – na jej podstawie procesy łączą się między sobą.
            for (int r = 1; r < size; r++)
                WriteInts(sockets[r], ports);
            for (int r = 1; r < size; r++)
                comm.AddPeer(r, sockets[r]);
        }
        catch
        {
            comm.Dispose();
            throw;
        }
        return comm;
    }

    public static Comm Join(int rank, int size, int rootPort)
    {
        var comm = new Comm(rank, size);
        using var listener = Listen(out int myPort);
        try
        {
            var root = Connect(rootPort);
            WriteInts(root, [rank, myPort]);
            var ports = ReadInts(root, size);
            comm.AddPeer(0, root);

            // Proces r łączy się z 1..r-1, a połączenia od r+1..P-1 przyjmuje.
            for (int q = 1; q < rank; q++)
            {
                var socket = Connect(ports[q]);
                WriteInts(socket, [rank]);
                comm.AddPeer(q, socket);
            }
            for (int k = rank + 1; k < size; k++)
            {
                var socket = Accept(listener, comm);
                comm.AddPeer(ReadInts(socket, 1)[0], socket);
            }
        }
        catch
        {
            comm.Dispose();
            throw;
        }
        return comm;
    }

    // Ten sam program z argumentami mpi-worker <rank> <size> <port>. Przez „dotnet CellularAutomata.dll”
    // albo przez plik wykonywalny z bin/ (dotnet run) – zależnie od tego, jak uruchomiono proces 0.
    private static Process StartWorker(int rank, int size, int port) =>
        Process.Start(SelfStartInfo("mpi-worker", rank.ToString(), size.ToString(), port.ToString()))
        ?? throw new IOException($"Nie udało się uruchomić procesu {rank}.");

    // Uruchomienie tego samego programu z innymi argumentami (też dla pomiarów pamięci w Lab 12 – mem-probe).
    internal static ProcessStartInfo SelfStartInfo(params string[] args)
    {
        string host = Environment.ProcessPath ?? throw new IOException("Nie znam ścieżki programu.");
        var info = new ProcessStartInfo(host) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        foreach (string a in args)
            info.ArgumentList.Add(a);
        return info;
    }

    private static Socket Listen(out int port)
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0)); // port wybiera system
        listener.Listen(64);
        port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        return listener;
    }

    private static Socket Accept(Socket listener, Comm comm)
    {
        try
        {
            return listener.AcceptAsync().WaitAsync(ConnectTimeout).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            string dead = string.Join(", ", comm._children.Where(c => c.HasExited).Select(c => $"kod {c.ExitCode}"));
            throw new IOException($"Proces {comm.Rank}: nie wszystkie procesy połączyły się w ciągu {ConnectTimeout.TotalSeconds} s" +
                                  (dead.Length > 0 ? $" (zakończone procesy: {dead})." : "."));
        }
    }

    private static Socket Connect(int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Connect(new IPEndPoint(IPAddress.Loopback, port));
        return socket;
    }

    // Wymiana powitalna – zanim ruszy wątek odbierający, więc czytamy wprost z gniazda.
    private static void WriteInts(Socket socket, int[] values) => socket.Send(MemoryMarshal.AsBytes(values.AsSpan()));

    private static int[] ReadInts(Socket socket, int count)
    {
        var values = new int[count];
        var bytes = MemoryMarshal.AsBytes(values.AsSpan());
        for (int read = 0; read < bytes.Length;)
        {
            int n = socket.Receive(bytes[read..]);
            if (n == 0)
                throw new IOException("Połączenie zamknięte w trakcie łączenia procesów.");
            read += n;
        }
        return values;
    }

    private void AddPeer(int rank, Socket socket)
    {
        socket.NoDelay = true; // małe wiadomości (liczniki, sumy) wysyłamy od razu, bez czekania na więcej danych
        var peer = new Peer(socket);
        _peers[rank] = peer;
        new Thread(() => ReceiveLoop(peer)) { IsBackground = true, Name = $"Comm {Rank}<-{rank}" }.Start();
    }

    private static void ReceiveLoop(Peer peer)
    {
        var header = new byte[HeaderBytes];
        try
        {
            while (true)
            {
                peer.Stream.ReadExactly(header);
                int tag = BinaryPrimitives.ReadInt32LittleEndian(header);
                int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
                var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(length, 1));
                peer.Stream.ReadExactly(buffer, 0, length);
                peer.Inbox.Add(new Message(tag, buffer, length));
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or EndOfStreamException)
        {
            // druga strona zamknęła połączenie – Recv dostanie wyjątek z czytelnym komunikatem
        }
        finally
        {
            peer.Inbox.CompleteAdding();
        }
    }

    // ---------------- Wysyłanie i odbiór ----------------
    //
    // Lab 11: wiadomości z typem. Send<T>/Recv<T> przyjmują tablicę dowolnych struktur bez referencji (unmanaged) –
    // odpowiednik typów pochodnych MPI (MPI_Type_create_struct). W MPI trzeba opisać układ pól (przesunięcia, typy),
    // bo procesy mogą działać na różnych maszynach; tu po obu stronach jest ten sam program na tym samym procesorze,
    // więc układ struktury w pamięci jest identyczny i wysyłamy jej bajty wprost (MemoryMarshal.AsBytes), bez kopiowania
    // pole po polu. Przykłady: Nucleus, CellChange, McSlabStep, ProcessStats.

    public void Send<T>(int dest, int tag, ReadOnlySpan<T> data) where T : unmanaged =>
        SendRaw(dest, tag, MemoryMarshal.AsBytes(data));

    // Odbiór do bufora o znanym rozmiarze (np. warstwa siatki).
    public void Recv<T>(int src, int tag, Span<T> destination) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(destination);
        var message = Take(src, tag);
        if (message.Length != bytes.Length)
            throw new IOException($"Proces {Rank}: od procesu {src} przyszło {message.Length} B, oczekiwano {bytes.Length} B.");
        message.Buffer.AsSpan(0, message.Length).CopyTo(bytes);
        ArrayPool<byte>.Shared.Return(message.Buffer);
    }

    // Odbiór wiadomości o nieznanej z góry długości (np. lista zarodków albo zmienionych komórek).
    public T[] RecvArray<T>(int src, int tag) where T : unmanaged =>
        MemoryMarshal.Cast<byte, T>(RecvBytes(src, tag)).ToArray();

    // Odbiór następnej wiadomości od src z jednym z dwóch tagów (≈ MPI_Probe + odczyt tagu): warstwa może przyjść
    // w całości albo spakowana – nadawca wybiera, co krótsze.
    public (int Tag, byte[] Data) RecvEither(int src, int tagA, int tagB)
    {
        var message = Take(src, tagA, tagB);
        var data = message.Buffer.AsSpan(0, message.Length).ToArray();
        ArrayPool<byte>.Shared.Return(message.Buffer);
        return (message.Tag, data);
    }

    private void SendRaw(int dest, int tag, ReadOnlySpan<byte> data)
    {
        long start = Stopwatch.GetTimestamp();
        if (dest == Rank)
        {
            var copy = ArrayPool<byte>.Shared.Rent(Math.Max(data.Length, 1));
            data.CopyTo(copy);
            _self.Add(new Message(tag, copy, data.Length));
        }
        else
        {
            // Nagłówek i dane w jednym buforze – jeden zapis do gniazda.
            var frame = ArrayPool<byte>.Shared.Rent(HeaderBytes + data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(frame, tag);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), data.Length);
            data.CopyTo(frame.AsSpan(HeaderBytes));
            try
            {
                _peers[dest]!.Stream.Write(frame, 0, HeaderBytes + data.Length);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                throw new IOException($"Proces {Rank}: nie można wysłać do procesu {dest} – zakończył pracę.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(frame);
            }
            BytesSent += data.Length;
        }
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        CommMs += ms;
        SendMs += ms;
    }

    private byte[] RecvBytes(int src, int tag)
    {
        var message = Take(src, tag);
        var data = message.Buffer.AsSpan(0, message.Length).ToArray();
        ArrayPool<byte>.Shared.Return(message.Buffer);
        return data;
    }

    private Message Take(int src, int tag, int otherTag = int.MinValue)
    {
        long start = Stopwatch.GetTimestamp();
        var inbox = src == Rank ? _self : _peers[src]!.Inbox;
        Message message;
        try
        {
            message = inbox.Take();
        }
        catch (InvalidOperationException)
        {
            throw new IOException($"Proces {Rank}: proces {src} zakończył połączenie (przerwał pracę – jego komunikat jest wyżej).");
        }
        if (message.Tag != tag && message.Tag != otherTag)
            throw new IOException($"Proces {Rank}: od procesu {src} przyszła wiadomość z tagiem {message.Tag}, oczekiwano {tag} – błąd protokołu.");
        CommMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return message;
    }

    // ---------------- Operacje zbiorowe ----------------

    // Rozesłanie z procesu 0 do wszystkich (≈ MPI_Bcast). Pozostałe procesy dostają nową tablicę.
    public void Bcast(ref byte[] data)
    {
        if (Rank == 0)
            for (int r = 1; r < Size; r++)
                SendRaw(r, TagBcast, data);
        else
            data = RecvBytes(0, TagBcast);
    }

    // Zebranie po k elementów od każdego procesu w procesie 0 (≈ MPI_Gather). Wynik: [proces 0, proces 1, …]; inni – null.
    public T[]? Gather<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        if (Rank != 0)
        {
            Send(0, TagGather, values);
            return null;
        }
        var all = new T[Size * values.Length];
        values.CopyTo(all);
        for (int r = 1; r < Size; r++)
            Recv(r, TagGather, all.AsSpan(r * values.Length, values.Length));
        return all;
    }

    // Każdy proces daje k elementów, każdy dostaje wszystkie (≈ MPI_Allgather) – Lab 10: zebranie w procesie 0
    // i rozesłanie, czyli dwa „przejścia” przez sieć i proces 0 jako wąskie gardło.
    public T[] Allgather<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        var all = new T[Size * values.Length];
        if (Rank == 0)
        {
            values.CopyTo(all);
            for (int r = 1; r < Size; r++)
                Recv(r, TagAllgather, all.AsSpan(r * values.Length, values.Length));
            for (int r = 1; r < Size; r++)
                Send<T>(r, TagAllgather, all);
        }
        else
        {
            Send(0, TagAllgather, values);
            Recv(0, TagAllgather, all.AsSpan());
        }
        return all;
    }

    // To samo bez pośrednika (Lab 11): każdy wysyła swoje elementy wprost do każdego. Więcej wiadomości (P·(P-1)),
    // ale jedno przejście przez sieć i nikt nie czeka na proces 0.
    public T[] AllgatherDirect<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        var all = new T[Size * values.Length];
        for (int r = 0; r < Size; r++)
            if (r != Rank)
                Send(r, TagAllgatherDirect, values);
        values.CopyTo(all.AsSpan(Rank * values.Length));
        for (int r = 0; r < Size; r++)
            if (r != Rank)
                Recv(r, TagAllgatherDirect, all.AsSpan(r * values.Length, values.Length));
        return all;
    }

    public void Barrier() => Allgather(ReadOnlySpan<int>.Empty);

    // ---------------- Zamknięcie ----------------

    public void Dispose()
    {
        foreach (var peer in _peers)
        {
            if (peer == null)
                continue;
            try { peer.Socket.Shutdown(SocketShutdown.Both); } catch (SocketException) { }
            peer.Stream.Dispose();
        }
        foreach (var child in _children)
        {
            if (!child.WaitForExit(10_000))
                child.Kill();
            child.Dispose();
        }
    }
}
