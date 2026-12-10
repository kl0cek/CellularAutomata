using System.Text.Json;
using System.Text.Json.Serialization;

namespace CellularAutomata;

public enum SimulationAlgorithm
{
    CA, // naiwny rozrost ziaren automatem komórkowym (Lab 2)
    MC, // naiwny rozrost ziaren Monte Carlo (Lab 3)
}

// Lab 11 (wersja rozproszona): wymiana warstw brzegowych między procesami.
public enum MpiMessaging
{
    Basic,  // Lab 10: zawsze cała warstwa, Allgather przez proces 0
    Packed, // Lab 11: tylko zmienione komórki (CellChange), Allgather bez pośrednika, odbiór warstw w trakcie liczenia
}

// Lab 11 (wersja rozproszona): zapis mikrostruktury.
public enum MpiOutput
{
    Gather,         // Lab 10: proces 0 zbiera całą siatkę i sam zapisuje plik
    SharedFile,     // jeden plik, każdy proces pisze swój fragment we własne miejsce (≈ MPI_File_write_at)
    FilePerProcess, // każdy proces swój plik: Micro.p00.txt, Micro.p01.txt… (sklejone = Micro.txt)
}

public sealed class SimulationConfig
{
    public SimulationAlgorithm Algorithm { get; init; } = SimulationAlgorithm.CA;

    public required string MorphologyPath { get; init; }
    public string TimePath { get; init; } = "OutputTXT/Time.txt";
    public string StepTimePath { get; init; } = "OutputTXT/StepTimes.txt";

    [JsonPropertyName("FullSpaceSizeX")] public required int SizeX { get; init; }
    [JsonPropertyName("FullSpaceSizeY")] public required int SizeY { get; init; }
    [JsonPropertyName("FullSpaceSizeZ")] public required int SizeZ { get; init; }

    public required Neighbourhood Neighbourhood { get; init; }
    [JsonPropertyName("BC")] public required Boundary Boundary { get; init; }

    // Lab 9: liczba pasów, na które dzielimy siatkę (w osi Z, w 2D – w osi Y). 1 = bez podziału.
    public int SplitInZdim { get; init; } = 1;
    public int Seed { get; init; } = 1;

    // Lab 8: true – wersja zoptymalizowana (domyślnie), false – naiwna z projektu 1. Wynik jest ten sam.
    public bool Optimized { get; init; } = true;

    // Lab 9: liczba wątków. 1 i SplitInZdim = 1 → wersja sekwencyjna (Lab 8).
    public int Threads { get; init; } = 1;

    // Czy liczymy wersją wielowątkową (na pasach). Threads = 1 z SplitInZdim > 1 też – to ten sam algorytm
    // na jednym wątku, punkt odniesienia do przyspieszenia.
    [JsonIgnore] public bool IsParallel => Threads > 1 || SplitInZdim > 1;

    // Faktyczna liczba pasów. Bez SplitInZdim: CA – pas na wątek, MC – para pasów (parzysty + nieparzysty) na wątek.
    // Uwaga: wynik MC zależy od liczby pasów, więc do porównań między liczbą wątków ustaw SplitInZdim jawnie.
    [JsonIgnore] public int Slabs => !IsParallel ? 1
        : SplitInZdim > 1 ? SplitInZdim
        : Algorithm == SimulationAlgorithm.CA ? Threads : 2 * Threads;

    // Lab 10–11 (tylko „mpi”): wymiana warstw i zapis wyniku. Domyślnie wersje z Lab 11.
    public MpiMessaging Messaging { get; init; } = MpiMessaging.Packed;
    public MpiOutput ParallelOutput { get; init; } = MpiOutput.SharedFile;

    // CA: liczba zarodków.
    public int Nucleons { get; init; }

    // MC: liczba stanów początkowych (orientacji Q), liczba kroków MCS, energia granicy J
    // i sposób losowania nowego stanu.
    public int States { get; init; }
    public int McSteps { get; init; }
    public double J { get; init; } = 1.0;
    public McProposal McProposal { get; init; } = McProposal.Random;

    // Liczba ziaren/stanów na start – do wypisywania i pliku z czasami.
    [JsonIgnore] public int InitialGrains => Algorithm == SimulationAlgorithm.CA ? Nucleons : States;

    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() }, // "Moore" zamiast liczby
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    // Lab 10: konfiguracja w wiadomości – proces 0 rozsyła ją pozostałym procesom (ten sam format co plik).
    public byte[] ToJsonBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Options);

    public static SimulationConfig FromJsonBytes(byte[] json) =>
        JsonSerializer.Deserialize<SimulationConfig>(json, Options) ?? throw new FormatException("Pusta konfiguracja.");

    public static SimulationConfig Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<SimulationConfig>(File.ReadAllText(path), Options)
                   ?? throw new FormatException($"Plik {path} jest pusty.");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Niepoprawny plik konfiguracyjny {path}: {ex.Message}");
        }
    }
}
