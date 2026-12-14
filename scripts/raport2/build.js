// Sprawozdanie z projektu 2 (Lab 8–12) – styl jak w Projekt1_raport_MichałKowalik.docx.
const fs = require("fs");
const path = require("path");
const {
  Document, Packer, Paragraph, TextRun, ImageRun, Table, TableRow, TableCell, WidthType, BorderStyle,
  AlignmentType, LevelFormat, Footer, PageNumber, TabStopType, TableLayoutType,
} = require("docx");

const ROOT = path.resolve(__dirname, "../..");
const OUT = process.argv[2];
const HERE = __dirname;

const INK = "1A2128", INK2 = "5B6672", ACCENT = "2F6F8F";
const FONT = "Times New Roman";
const PAGE_W = 11905, M_LEFT = 1216, M_RIGHT = 1241;
const TABLE_W = 9400;
const NB = " ";

// ---------- pomocnicze ----------

// Tekst z **pogrubieniem** → TextRun-y.
function runs(text, extra = {}) {
  const out = text.split("**").map((p, k) => ({ p, k })).filter((o) => o.p !== "")
    .map((o) => new TextRun({ ...extra, text: o.p, bold: o.k % 2 === 1 || !!extra.bold }));
  return out.length ? out : [new TextRun({ ...extra, text: "" })];
}

const P = (text, opts = {}) => new Paragraph({ children: runs(text), ...opts });

const bullet = (text) => new Paragraph({ numbering: { reference: "bullets", level: 0 }, spacing: { after: 70 }, children: runs(text) });

function h1(text) {
  return new Paragraph({ keepNext: true, spacing: { before: 220, after: 60 },
    children: [new TextRun({ text, size: 28, color: ACCENT })] });
}
function h2(text) {
  return new Paragraph({ keepNext: true, spacing: { before: 140, after: 70 },
    children: [new TextRun({ text, bold: true, color: ACCENT })] });
}

function pngSize(file) {
  const b = fs.readFileSync(file);
  return { w: b.readUInt32BE(16), h: b.readUInt32BE(20) };
}

let figNo = 0;
function figure(file, widthPx, caption) {
  const { w, h } = pngSize(file);
  figNo++;
  return [
    new Paragraph({ alignment: AlignmentType.CENTER, keepNext: true, spacing: { before: 80, after: 40 },
      children: [new ImageRun({ type: "png", data: fs.readFileSync(file),
        transformation: { width: widthPx, height: Math.round(widthPx * h / w) } })] }),
    new Paragraph({ spacing: { after: 160 }, children: [new TextRun({ text: `Rys. ${figNo}. ${caption}`, color: INK2, size: 20 })] }),
  ];
}

const LINE = { style: BorderStyle.SINGLE, size: 6, color: INK };
const NONE = { style: BorderStyle.NONE, size: 0, color: "FFFFFF" };

// Tabela w stylu P1: linia nad i pod nagłówkiem oraz pod ostatnim wierszem, 9 pt.
// align: "l" / "r" / "c" na kolumnę; wiersz może być tablicą tekstów albo {cells, bold}.
function table(header, rows, widths, align) {
  const total = widths.reduce((a, b) => a + b, 0);
  if (total !== TABLE_W) throw new Error(`szerokości ${total} ≠ ${TABLE_W}: ${header[0]}`);
  const jc = (k) => ({ l: AlignmentType.LEFT, r: AlignmentType.RIGHT, c: AlignmentType.CENTER })[align[k]];
  const cell = (text, k, { bold = false, top = NONE, bottom = NONE } = {}) => new TableCell({
    width: { size: widths[k], type: WidthType.DXA },
    margins: { left: 80, right: 80, top: 15, bottom: 15 },
    borders: { top, bottom, left: NONE, right: NONE },
    children: [new Paragraph({ alignment: jc(k), spacing: { before: 10, after: 10, line: 240 },
      children: runs(String(text), { size: 18, bold }) })],
  });
  const head = new TableRow({ tableHeader: true, cantSplit: true,
    children: header.map((t, k) => cell(t, k, { bold: true, top: LINE, bottom: LINE })) });
  const body = rows.map((r, i) => {
    const cells = Array.isArray(r) ? r : r.cells;
    const bold = !Array.isArray(r) && r.bold;
    const last = i === rows.length - 1;
    return new TableRow({ cantSplit: true,
      children: cells.map((t, k) => cell(t, k, { bold, bottom: last ? LINE : NONE })) });
  });
  return new Table({ width: { size: TABLE_W, type: WidthType.DXA }, columnWidths: widths, layout: TableLayoutType.FIXED,
    rows: [head, ...body] });
}
const tableNote = (text) => new Paragraph({ spacing: { before: 40, after: 140 }, children: runs(text, { size: 20, color: INK2 }) });
const gap = () => new Paragraph({ spacing: { after: 60 }, children: [] });

const img = (rel) => path.join(ROOT, "OutputTXT", rel);

// ---------- treść ----------

const content = [];
const add = (...xs) => xs.flat().forEach((x) => content.push(x));

add(
  new Paragraph({ spacing: { after: 40 }, children: [new TextRun({ text: "Sprawozdanie projekt 2", size: 34 })] }),
  new Paragraph({ spacing: { after: 0 }, children: [new TextRun({ text: "Projekt 2 · Metody analizy dyskretnej w złożonych systemach obliczeniowych · 14.12.2026", color: INK2 })] }),
  new Paragraph({ spacing: { after: 200 }, children: [new TextRun({ text: "Autor: Michał Kowalik", color: INK2 })] }),

  P("Projekt 2 przyspiesza wersję serwerową z projektu 1 (rozrost ziaren CA i MC w 2D/3D). Kolejne zajęcia: " +
    "optymalizacja wersji sekwencyjnej (Z8), podział siatki między wątki – model pamięci wspólnej (Z9), podział między " +
    "procesy połączone soketami – model pamięci rozproszonej (Z10), typy komunikatów, pakowanie i równoległy zapis (Z11) " +
    "oraz testy wydajności (Z12). Część użytkowa (GUI) i format plików się nie zmieniły."),
  P("**Założenie: wynik nie może się zmienić.** Każda szybsza wersja CA daje mikrostrukturę identyczną co do bitu z wersją " +
    "naiwną z projektu 1 (ta sama suma MD5 pliku Micro.txt). Dla MC tak jest w Lab 8; od Lab 9 MC liczy się na pasach " +
    "(inna kolejność losowań), więc wynik jest inny niż sekwencyjny, ale powtarzalny i statystycznie równoważny (rozdz. 3)."),
  P(`Środowisko wszystkich pomiarów: Apple M2 – 4 rdzenie wydajne (P) i 4 energooszczędne (E), L1d 128${NB}KB na rdzeń P, ` +
    `L2 16${NB}MB wspólne dla rdzeni P; 16${NB}GB RAM, macOS 27, .NET 10, build Release. Parametry, jeśli nie podano inaczej: ` +
    "sąsiedztwo Moore'a, brzegi periodyczne, seed 1; CA – 100 zarodków; MC – Q = 50, 20 kroków MCS, nowy stan losowy z 1..Q. " +
    "Czas = średnia z 3 powtórzeń."),

  // ---------------- 1 ----------------
  h1("1. Architektura wersji szybszych"),
  P("Kod symulatora podzielono na foldery: Core/ (wspólne: sąsiedztwa, brzegi, podział na pasy), Ca/, MonteCarlo/, " +
    "Distributed/ (wersja na procesach), IO/ i Benchmarks/. Wersje z projektu 1 zostały – służą jako wzorzec do porównań."),
  h2("1.1. Nowe klasy"),
  table(["Klasa", "Zajęcia", "Odpowiedzialność"], [
    ["NeighbourIndex", "8, 10", "indeksy sąsiadów: z dala od brzegu i + stałe przesunięcie, bez warunków brzegowych; okno pasa procesu"],
    ["FrontierGrainGrowth", "8", "CA liczony tylko na froncie (puste komórki obok świeżo zapełnionych); lista zmian zamiast drugiej siatki"],
    ["FastMonteCarloGrainGrowth", "8", "MC: stany sąsiadów w buforze, zliczanie SIMD (Vector128), pominięcie zbędnego liczenia energii"],
    ["GrainAnalysis, ResultWriter", "8", "szybsze liczenie ziaren i zapis Micro.txt (liczby wprost do bufora bajtów)"],
    ["SlabPartition", "9", "podział siatki na pasy całych warstw w osi Z (w 2D – Y); pas = ciągły zakres indeksów"],
    ["ParallelFrontierGrainGrowth", "9", "CA na wątkach: faza A równolegle, B – losowanie remisów po kolei, C równolegle"],
    ["ParallelMonteCarloGrainGrowth", "9", "MC na wątkach: pasy parzyste, bariera, pasy nieparzyste; generator na pas"],
    ["Comm", "10, 11", "własna warstwa komunikacji na soketach TCP (odpowiednik MPI): start procesów, Send/Recv, operacje zbiorowe"],
    ["HaloGrid", "10, 11", "pas procesu + warstwy nadmiarowe; wymiana warstw z sąsiadami (cała albo spakowana)"],
    ["DistributedFrontierGrainGrowth, DistributedMonteCarloGrainGrowth", "10, 11", "CA i MC na procesach"],
    ["DistributedSession", "10, 11", "grupa P procesów: rozesłanie konfiguracji, symulacja, zapis, zebranie wyniku i statystyk"],
    ["Messages", "11", "struktury wiadomości: Nucleus, CellChange, McSlabStep, ProcessStats"],
    ["ParallelFileWriter", "11", "równoległy zapis: jeden wspólny plik z offsetami albo plik na proces"],
    ["ProcessMemory", "12", "szczytowe zużycie pamięci procesu (getrusage, ru_maxrss)"],
    ["5 klas *Benchmark", "8–12", "pomiary bench-opt, bench-par, bench-mpi, bench-mpi-opt, bench-perf → pliki CSV w OutputTXT/"],
  ], [2900, 800, 5700], ["l", "c", "l"]),
  gap(),
  h2("1.2. Uruchamianie"),
  P("Wersję wybiera config.json – stare pliki działają bez zmian, bo nowe klucze mają wartości domyślne:"),
  table(["Klucz / polecenie", "Wartości", "Znaczenie"], [
    ["Optimized", "true (domyślnie) / false", "wersja z Lab 8 albo naiwna z projektu 1"],
    ["Threads, SplitInZdim", "liczba wątków, liczba pasów", "wersja wielowątkowa (Lab 9); 1 i 1 → sekwencyjna"],
    ["mpi P config.json", "P procesów", "wersja rozproszona: proces 0 uruchamia P − 1 kopii programu"],
    ["Messaging", "Basic / Packed (domyślnie)", "całe warstwy (Lab 10) albo tylko zmienione komórki (Lab 11)"],
    ["ParallelOutput", "Gather / SharedFile (domyślnie) / FilePerProcess", "zapis przez proces 0 (Lab 10) albo równoległy (Lab 11)"],
  ], [2200, 3200, 4000], ["l", "l", "l"]),
  gap(),
  P("Każde zajęcia mają skrypt scripts/labN.sh: buduje program, uruchamia pomiar, sprawdza zgodność wyników sumami MD5 " +
    "i rysuje wykresy (scripts/plot_labN.py) do OutputTXT/labN/. Time.txt dostał kolumny threads, slabs i processes."),
  h2("1.3. Sprawdzanie poprawności"),
  P("Każdy pomiar porównuje wynik z wersją odniesienia: CA – z wersją sekwencyjną, MC na pasach – z wersją wielowątkową " +
    "o tej samej liczbie pasów. Sprawdzono: Lab 8 – 10 konfiguracji, Lab 9 – 64, Lab 10 – 128, Lab 11 – 256 (sąsiedztwa " +
    "Moore'a i von Neumanna, brzegi periodyczne i pochłaniające, 2D i 3D, liczba procesów aż do liczby warstw). " +
    "We wszystkich wynik był zgodny co do bitu."),
  figure(path.join(HERE, "rys_podzial.png"), 610,
    "Podział siatki: a) CA na wątkach – pas na wątek; b) MC na wątkach – pasy parzyste i nieparzyste liczone na zmianę; " +
    "c) procesy – każdy ma tylko swój pas i po jednej warstwie nadmiarowej z każdej strony."),

  // ---------------- 2 ----------------
  h1("2. Zajęcia 8 – optymalizacja wersji sekwencyjnej"),
  P(`Punktem wyjścia był profil z projektu 1: czas robi pętla po komórkach – w MC 100³ 21${NB}mln wywołań GetNeighbours ` +
    `i 1,6${NB}mld sprawdzeń warunku brzegowego, a w CA każdy krok przegląda wszystkie puste komórki, także te daleko od ziaren.`),
  table(["Zmiana", "Gdzie", "Dlaczego szybciej"], [
    ["Front zamiast całej siatki", "CA", "pusta komórka z sąsiadem-ziarnem zapełnia się w najbliższym kroku, więc w kroku s liczą się tylko puste komórki obok zapełnionych w kroku s − 1; nowe ID w liście zmian zamiast drugiej siatki i kopiowania (1 B znacznika zamiast 4 B na komórkę)"],
    ["Sąsiedzi bez warunków brzegowych", "CA, MC", "komórka wewnętrzna ma sąsiadów pod stałymi przesunięciami i + Δ; zawijanie tylko przy brzegu"],
    ["Bufor stanów sąsiadów + SIMD", "MC", "stany 26 sąsiadów czytane raz do bufora; liczenie zgodnych po 4 porównania naraz (Vector128), bez skoków warunkowych, których procesor nie przewidzi przy losowych stanach"],
    ["Pominięcie zbędnej energii", "MC", "gdy wylosowany stan = obecny, energii po zmianie nie liczymy – zmiana i tak byłaby odrzucona"],
    ["Liczenie ziaren i zapis", "oba", "liczby zapisywane wprost do bufora bajtów (Utf8Formatter) zamiast przez tekst; flood fill bez zbędnych sprawdzeń"],
    ["Ustawienie JIT", "oba", "TieredCompilationQuickJitForLoops = false – pętle od razu w pełni zoptymalizowane"],
  ], [2300, 800, 6300], ["l", "c", "l"]),
  gap(),
  P("Generator liczb losowych i kolejność losowań się nie zmieniły, więc mikrostruktury są identyczne z wersją naiwną."),
  table(["Część programu", "100³ naiwna", "100³ zopt.", "zysk", "200³ naiwna", "200³ zopt.", "zysk"], [
    ["CA – rozrost", "560 ms", "110 ms", "5,1×", `8${NB}675 ms`, "994 ms", "**8,7×**"],
    ["MC – rozrost (20 MCS)", `2${NB}200 ms`, "805 ms", "2,7×", `40${NB}954 ms`, `15${NB}952 ms`, "**2,6×**"],
    ["Liczenie ziaren (MC)", "161 ms", "95 ms", "1,7×", `1${NB}276 ms`, "832 ms", "1,5×"],
    ["Zapis Micro.txt", "47 ms", "16 ms", "3,0×", "272 ms", "153 ms", "1,8×"],
  ], [2200, 1250, 1150, 800, 1350, 1250, 1400], ["l", "r", "r", "r", "r", "r", "r"]),
  gap(),
  figure(img("lab8/3_czas_na_komorke.png"), 530,
    "Czas na komórkę. CA naiwny drożeje z rozmiarem siatki, CA z frontem ma stały koszt. MC zyskuje ok. 2,6×, " +
    "ale skok przy 200³ zostaje."),
  bullet("**CA: zysk rośnie z siatką (3,3× przy 50³ → 8,7× przy 200³)**, bo wersja naiwna wykonuje pracę proporcjonalną do " +
    "liczby pustych komórek razy liczba kroków (a kroków przybywa z rozmiarem), a front – tylko do liczby komórek."),
  bullet("**MC: stały zysk ok. 2,6×.** Losowej kolejności odwiedzin całej siatki nie zmieniono, bo zmieniłoby to wynik – " +
    "dlatego skok czasu, gdy siatka przestaje mieścić się w pamięci podręcznej, zostaje (rozdz. 6.4). Usuwają go dopiero pasy z Lab 9."),

  // ---------------- 3 ----------------
  h1("3. Zajęcia 9 – wątki (model pamięci wspólnej)"),
  P("Jedna siatka w pamięci, wiele wątków. Odpowiednikiem #pragma omp parallel for jest Parallel.For z .NET. Wariant podziału: " +
    "pasy całych warstw w osi Z, w 2D – Y (rys. 1a, b). Pas to ciągły zakres indeksów wektora, więc wątek czyta pamięć po kolei, " +
    "a pasy stykają się tylko jedną warstwą. Liczba wątków jest dowolna (testy 1–8)."),
  P("**CA – wynik identyczny z sekwencyjnym.** Jedyna losowość w kroku CA to rozstrzyganie remisów (rng.Next) w kolejności " +
    "indeksów. Krok ma więc trzy fazy: A – równolegle każdy pas wyznacza swój front i zwycięzcę (albo listę remisujących ID); " +
    "B – jedno sekwencyjne przejście po froncie losuje remisy w tej samej kolejności co wersja sekwencyjna; C – równolegle " +
    "wpisuje nowe ID. Najdroższe zliczanie sąsiadów jest w fazie A; B to jedno losowanie na komórkę frontu."),
  P("**MC – pasy parzyste i nieparzyste.** Sąsiedztwo sięga jednej warstwy, więc pasy tej samej parzystości się nie stykają: " +
    "najpierw wszystkie parzyste równolegle, bariera, potem nieparzyste – bez blokad i bez wyścigów. Każdy pas ma własny " +
    "generator (ziarno z seeda i numeru pasa) i tasuje tylko swoje komórki. Przy brzegach periodycznych liczba pasów musi być " +
    "parzysta (pierwszy i ostatni pas się stykają). Wynik nie zależy od liczby wątków (przy stałej liczbie pasów) i jest " +
    `statystycznie równoważny sekwencyjnemu – dla 200³ energia końcowa 82${NB}627${NB}506 wobec 82${NB}634${NB}015 (+0,01%), ` +
    `liczba ziaren 770${NB}613 wobec 770${NB}709 (+0,01%).`),
  P("Wynik dla 200³ i 8 wątków: CA 4,2× szybciej od Lab 8, MC 10× (pełne pomiary – rozdz. 6). MC na pasach jest szybszy " +
    "od Lab 8 już na jednym wątku (2,3–2,9× zależnie od liczby pasów), bo tasowanie w obrębie pasa trzyma dane w pamięci podręcznej."),

  // ---------------- 4 ----------------
  h1("4. Zajęcia 10 – procesy i sokety (model pamięci rozproszonej)"),
  P("Na macOS nie ma działającego MPI dla .NET (biblioteka MPI.NET nie jest rozwijana), dlatego wybrano drugi wariant z zadania – " +
    "sokety. Klasa Comm to mały odpowiednik MPI na TCP (localhost):"),
  bullet("**Start:** proces 0 (≈ mpirun -np P) uruchamia P − 1 kopii tego samego programu z argumentami mpi-worker <numer> <P> <port>; " +
    "każda para procesów ma jedno połączenie TCP."),
  bullet("**Wiadomość** = nagłówek [tag, długość] + dane. Osobny wątek na każde połączenie od razu odbiera wiadomości do kolejki, " +
    "więc Send nigdy nie czeka na Recv drugiej strony – dwa procesy mogą jednocześnie wysyłać sobie duże warstwy bez zakleszczenia. " +
    "Wiadomości od jednego nadawcy przychodzą w kolejności wysłania."),
  bullet("**Operacje zbiorowe** (Bcast, Gather, Allgather, Barrier) idą liniowo przez proces 0 – przy kilku procesach to wystarcza."),
  table(["Operacja MPI", "W projekcie", "Do czego"], [
    ["MPI_Init + mpirun", "Comm.Launch / Comm.Join", "start grupy procesów i połączeń"],
    ["MPI_Bcast", "Bcast", "rozesłanie konfiguracji (JSON) z procesu 0 do wszystkich"],
    ["MPI_Send / MPI_Recv", "Send / Recv", "wymiana warstw nadmiarowych"],
    ["MPI_Scatterv / MPI_Gatherv", "HaloGrid.Scatter / Gather", "rozesłanie stanu początkowego MC, zebranie siatki"],
    ["MPI_Allgather", "Allgather", "liczba losowań remisów w kroku CA"],
    ["MPI_Type_create_struct", "Send<T> / Recv<T> (Lab 11)", "wiadomości jako tablice struktur"],
    ["MPI_File_write_at", "ParallelFileWriter (Lab 11)", "zapis do wspólnego pliku"],
  ], [2600, 2800, 4000], ["l", "l", "l"]),
  gap(),
  bullet("**Rozsyłanie parametrów (jeden → wszystkich).** Procesy 1..P−1 znają tylko swój numer i port procesu 0; konfigurację " +
    "dostają przez Bcast. Pusta wiadomość kończy pracę grupy."),
  bullet("**Liczba procesów:** działa dla 1–8 procesów (i więcej – do liczby warstw siatki)."),
  bullet("**Komórki nadmiarowe.** Proces ma swój pas i po jednej warstwie nadmiarowej z każdej strony (rys. 1c). Po każdym kroku " +
    "wysyła pierwszą i ostatnią własną warstwę sąsiadom. Procesy tworzą pierścień; przy brzegach pochłaniających przez brzeg " +
    "siatki nic się nie wymienia."),
  bullet("**Zarodkowanie.** Proces 0 losuje pozycje zarodków tym samym generatorem co wersja sekwencyjna i każdemu procesowi " +
    "wysyła tylko zarodki z jego pasa – każdy zarodek trafia do dokładnie jednego procesu."),
  bullet("**CA identyczny co do bitu.** Wersja sekwencyjna losuje remisy jednym generatorem w kolejności indeksów: najpierw front " +
    "procesu 0, potem 1 itd. Każdy proces ma więc ten sam Random(seed); w każdym kroku procesy wymieniają liczbę swoich losowań " +
    "(Allgather), a proces r przewija generator o losowania procesów 0..r−1, losuje swoje i przewija o resztę."),
  bullet("**MC.** Proces dostaje dwa sąsiednie pasy z Lab 9 (parzysty i nieparzysty), więc w każdej fazie wystarcza wymiana " +
    "w jedną stronę. Wynik przy P procesach = wynik Lab 9 z 2P pasami."),
  table(["Procesy", "CA: czas", "CA: vs Lab 8", "CA: komunik.", "CA: wysłane", "MC: czas", "MC: vs Lab 8", "MC: komunik."], [
    ["2", "446 ms", "2,05×", "7%", "29 MB", `4${NB}169 ms`, "4,29×", "1%"],
    ["3", "356 ms", "2,57×", "11%", "44 MB", `2${NB}975 ms`, "6,01×", "2%"],
    ["4", "305 ms", "3,00×", "13%", "59 MB", `2${NB}461 ms`, "7,27×", "3%"],
    ["8", "299 ms", "3,07×", "32%", "118 MB", `1${NB}838 ms`, "9,73×", "16%"],
  ], [800, 1050, 1200, 1350, 1150, 1200, 1250, 1400], ["c", "r", "r", "r", "r", "r", "r", "r"]),
  tableNote("Siatka 200³, Lab 10 (całe warstwy, zapis przez proces 0). Komunikacja = udział czasu w Send/Recv razem z czekaniem na inne procesy."),
  P("W CA procesy są wolniejsze od wątków o 8–19% – CA synchronizuje procesy w każdym kroku, a krok trwa kilka milisekund. " +
    "W MC procesy są tak samo szybkie jak wątki (0,97–1,06×). Udział komunikacji rośnie z liczbą procesów, ale – jak pokazał Lab 11 – " +
    "to głównie czekanie na najwolniejszy proces, a nie samo przesyłanie."),

  // ---------------- 5 ----------------
  h1("5. Zajęcia 11 – komunikaty i równoległy zapis"),
  P("Zrobiono obie opcje z zadania. Wersję z Lab 10 można dalej wybrać w konfiguracji (Messaging = Basic, ParallelOutput = Gather), " +
    "więc oba warianty porównano w tym samym programie."),
  h2("5.1. Komunikaty"),
  bullet("**Typy wiadomości.** Send<T>/Recv<T> przyjmują tablicę struktur bez referencji i wysyłają jej bajty – odpowiednik " +
    "MPI_Type_create_struct. Opisu pól (przesunięć, typów) nie trzeba, bo po obu stronach działa ten sam program na tym samym " +
    "procesorze. Struktury: Nucleus (indeks, ID ziarna), CellChange (pozycja w warstwie, wartość), McSlabStep (int + double – " +
    "jak przykład z zajęć), ProcessStats (czasy i pamięć procesu)."),
  bullet("**Pakowanie warstw.** Zamiast całej warstwy (4 B na komórkę) proces wysyła tylko komórki zmienione od poprzedniej " +
    "wysyłki jako CellChange (8 B). Gdy zmian jest dużo (stan początkowy MC), wysyła całą warstwę – odbiorca rozpoznaje to po tagu."),
  bullet("**Allgather bez pośrednika** (każdy do każdego zamiast przez proces 0) i **nakładanie obliczeń z komunikacją** – po wysłaniu " +
    "warstw proces od razu wyznacza front od własnych nowych komórek, a warstwy sąsiadów odbiera dopiero potem."),
  table(["Procesy", "CA: wysłane [MB]", "CA: czas Lab 10 → 11", "MC: wysłane [MB]", "MC: czas Lab 10 → 11"], [
    ["2", "29,4 → 1,3", "446 → 448 ms", "29,4 → 21,0", `3${NB}858 → 3${NB}932 ms`],
    ["4", "58,9 → 2,6", "287 → 282 ms", "50,9 → 34,0", `2${NB}278 → 2${NB}295 ms`],
    ["8", "117,8 → 5,1 (23× mniej)", "330 → 369 ms", "81,8 → 48,0 (1,7× mniej)", `2${NB}552 → 2${NB}667 ms`],
  ], [800, 2200, 2100, 2200, 2100], ["c", "r", "r", "r", "r"]),
  tableNote("Siatka 200³. Wysłane = suma po wszystkich procesach w jednej symulacji."),
  P("W CA w warstwie zmienia się w kroku zwykle kilkaset komórek z 40 000, więc danych jest 23 razy mniej; w MC zmienia się " +
    "kilka–kilkanaście procent komórek – 1,7 razy mniej. **Czas się nie zmienił:** na jednym komputerze samo wysyłanie to 0,1–1,4% " +
    "czasu procesu, a resztę „komunikacji” zajmuje czekanie na wolniejsze procesy (nierówne obciążenie, rdzenie E). " +
    "Zysk pojawi się w prawdziwej sieci: przy 1 Gb/s (125 MB/s na łącze) szacowany czas CA 200³ spada 1,2–1,4 razy."),
  h2("5.2. Równoległy zapis"),
  bullet("**Jeden wspólny plik** (≈ MPI_File_write_at). Linie mają różną długość, więc każdy proces najpierw liczy, ile bajtów zajmie " +
    "jego fragment; po wymianie tych liczb offset procesu r to suma długości procesów 0..r−1 (≈ MPI_Exscan). Proces 0 zakłada plik " +
    "o docelowej długości, potem wszyscy piszą naraz, każdy w swoje miejsce. Plik jest identyczny co do bajtu z zapisem sekwencyjnym."),
  bullet("**Plik na proces** (Micro.p00.txt, Micro.p01.txt…) – najprostsze, ale plików jest tyle, ile procesów; sklejone po kolei " +
    "dają ten sam Micro.txt."),
  table(["Procesy", "Proces 0 zbiera i zapisuje (Lab 10)", "Jeden wspólny plik", "Plik na proces", "Zysk (wspólny plik)"], [
    ["1", "118 ms", "145 ms", "108 ms", "0,8×"],
    ["2", "161 ms", "97 ms", "57 ms", "1,7×"],
    ["4", "156 ms", "70 ms", "86 ms", "2,2×"],
    ["8", "181 ms", "63 ms", "74 ms", "**2,9×**"],
  ], [1200, 2800, 1900, 1700, 1800], ["c", "r", "r", "r", "r"]),
  tableNote("Mikrostruktura CA 200³ – plik 106 MB, mediana z 5 zapisów."),
  P("W Lab 10 proces 0 musi najpierw zebrać całą siatkę i sam sformatować 106 MB tekstu – czas rośnie z liczbą procesów. " +
    "Przy zapisie równoległym formatowanie liczb, najdroższa część zapisu, dzieli się między procesy. Plik na proces dochodzi " +
    "do ok. 2 GB/s (limit dysku) już przy 2–3 procesach."),

  // ---------------- 6 ----------------
  h1("6. Zajęcia 12 – testy wydajności"),
  P("Pomiary robi tryb bench-perf (scripts/lab12.sh); wyniki w OutputTXT/bench-perf-*.csv, wykresy w OutputTXT/lab12/. " +
    "Mierzono na zasilaniu, z zamkniętymi aplikacjami w tle – przeglądarka, komunikator i gra zawyżały czasy przy 6–8 wątkach " +
    "o kilkanaście procent. Dla każdego P wątki i procesy mierzone są na zmianę, w tych samych warunkach (temperatura procesora). " +
    "Czas procesów = symulacja + zebranie siatki w procesie 0. Każdy wynik sprawdzono: CA – z wersją sekwencyjną, " +
    "MC na procesach – z MC na wątkach."),
  P("Oznaczenia: **S = T(Lab 8) / T(P)** – przyspieszenie względem najlepszej wersji sekwencyjnej; **E = T(1) / (P · T(P))** – " +
    "efektywność względem tego samego programu na 1 wątku/procesie; **e = (1/S − 1/P) / (1 − 1/P)** – miara Karpa–Flatta " +
    "(doświadczalnie wyznaczona część sekwencyjna, S liczone względem P = 1)."),
  h2("6.1. Przyspieszenie i efektywność (stała siatka 200³)"),
  table(["Wersja", "", "P = 1", "2", "3", "4", "6", "8", "e (P = 8)"], [
    ["CA – wątki", "S", "1,27", "2,27", "3,03", "3,76", "3,71", "**4,25**", "0,20"],
    ["", "E", "100%", "89%", "80%", "74%", "49%", "42%", ""],
    ["CA – procesy", "S", "1,23", "2,00", "2,61", "3,04", "2,98", "**3,06**", "0,32"],
    ["", "E", "100%", "82%", "71%", "62%", "41%", "31%", ""],
    ["MC – wątki", "S", "2,28", "4,45", "6,25", "7,84", "9,18", "**9,99**", "0,12"],
    ["", "E", "100%", "98%", "91%", "86%", "67%", "55%", ""],
    ["MC – procesy", "S", "2,28", "4,31", "6,10", "7,63", "9,31", "**9,96**", "0,12"],
    ["", "E", "100%", "94%", "89%", "84%", "68%", "55%", ""],
  ], [1700, 500, 900, 900, 900, 900, 900, 1000, 1700], ["l", "c", "r", "r", "r", "r", "r", "r", "r"]),
  tableNote(`Lab 8: CA 915${NB}ms, MC 16${NB}294 ms. Przy P = 8: CA – wątki 215${NB}ms, procesy 299${NB}ms; MC – wątki 1,63${NB}s, procesy 1,64${NB}s.`),
  bullet("**Do 4 wątków skalowanie jest dobre** (E = 86% w MC, 74% w CA). Powyżej 4 efektywność spada do 55% i 42%: M2 ma 4 rdzenie " +
    "wydajne i 4 energooszczędne, a pasy są równe, więc wątki na rdzeniach P czekają na pas liczony na rdzeniu E."),
  bullet("**MC przyspiesza nadliniowo względem Lab 8 (10× na 8 wątkach).** Już P = 1 jest 2,3× szybszy, bo pas mieści się " +
    "w pamięci podręcznej L2 (rozdz. 6.4). Względem P = 1 przyspieszenie jest zwykłe: 4,4× na 8 wątkach."),
  bullet("**CA: e ≈ 0,12 stałe do P = 4** – to część sekwencyjna (faza B, zarodkowanie). Z prawa Amdahla CA na wątkach nie " +
    "przekroczy ok. 1/0,12 ≈ 8× względem P = 1. W MC e rośnie z P (0,02 → 0,12), czyli ogranicza narzut rosnący z liczbą wątków " +
    "(rdzenie E, wspólna pamięć), a nie stała część sekwencyjna."),
  bullet("**CA na procesach zatrzymuje się na ok. 300 ms od P = 4**: synchronizacja w każdym kroku (Allgather + wymiana warstw) " +
    "i zebranie całej siatki w procesie 0 nie maleją z P; e rośnie do 0,32. W MC procesy są tak samo szybkie jak wątki – " +
    "dwie warstwy na fazę to mało wobec pracy w pasie."),
  figure(img("lab12/1_przyspieszenie.png"), 560,
    "Przyspieszenie względem wersji sekwencyjnej z Lab 8. Linia przerywana – przyspieszenie idealne S = P."),
  h2("6.2. Skalowanie słabe (siatka rośnie z P)"),
  P("Siatka 160 × 160 × 25·P (przy P = 8: 160 × 160 × 200), w CA 20·P zarodków – praca na wątek/proces jest stała, więc " +
    "idealnie czas się nie zmienia. Efektywność = T(1) / T(P)."),
  table(["Wersja", "P = 1", "2", "3", "4", "6", "8"], [
    ["CA – wątki", "100%", "100%", "97%", "86%", "60%", "**50%**"],
    ["CA – procesy", "100%", "73%", "81%", "49%", "47%", "**37%**"],
    ["MC – wątki", "100%", "100%", "96%", "88%", "64%", "**53%**"],
    ["MC – procesy", "100%", "93%", "89%", "81%", "59%", "**51%**"],
  ], [2200, 1200, 1200, 1200, 1200, 1200, 1200], ["l", "r", "r", "r", "r", "r", "r"]),
  tableNote("Czas przy P = 1: CA 72 ms (wątki) / 67 ms (procesy), MC 558 ms / 508 ms."),
  P("Do 3–4 wątków efektywność wynosi 86–100%. Przy 6–8 spada do ok. 50% z tych samych powodów co wyżej: rdzenie E i wspólna " +
    `pamięć – cała siatka przy P = 8 (20${NB}MB) nie mieści się już w L2 (16 MB). Najwięcej tracą procesy CA (37%): cała symulacja ` +
    "trwa ok. 70 ms, więc każde opóźnienie wymiany warstw jest widoczne; spadek przy P = 2 (73%) i wzrost przy P = 3 (81%) to rozrzut pomiaru."),
  h2("6.3. Pamięć główna"),
  P("Zmierzono szczytowe zużycie pamięci procesu (RSS, getrusage → ru_maxrss). Szczyt nigdy nie maleje, więc każdy wariant " +
    "liczy się w świeżym procesie (tryb mem-probe); w wersji rozproszonej każdy proces podaje swój szczyt w ProcessStats, a proces 0 je sumuje."),
  table(["Wersja", "CA 200³", "MC 200³", "CA 250³", "MC 250³", "pusta siatka 20³"], [
    ["sekwencyjna (Lab 8)", "113 MB", "123 MB", "157 MB", "184 MB", "58 MB"],
    ["8 wątków (Lab 9)", "120 MB", "126 MB", "170 MB", "187 MB", "61 MB"],
    ["2 procesy – razem", "264 MB", "321 MB", "377 MB", "429 MB", "138 MB"],
    ["4 procesy – razem", "420 MB", "474 MB", "549 MB", "640 MB", "276 MB"],
    ["8 procesów – razem", "718 MB", "770 MB", "857 MB", "961 MB", "552 MB"],
  ], [2400, 1300, 1300, 1300, 1300, 1800], ["l", "r", "r", "r", "r", "r"]),
  gap(),
  figure(img("lab12/5_pamiec.png"), 530,
    "Szczytowe zużycie pamięci (wszystkie procesy razem) w funkcji rozmiaru siatki. B/kom. – przyrost pamięci na komórkę."),
  bullet(`**Stały koszt .NET – ok. 58 MB na proces – przeważa.** Sama siatka 200³ to 32${NB}MB (4 B na komórkę). Przyrost na komórkę: ` +
    "CA ok. 6 B (siatka + znaczniki frontu + listy zmian), MC ok. 8 B (siatka + tablica kolejności odwiedzin)."),
  bullet("**Wątki prawie nie kosztują pamięci** (+3–13 MB na stosy i bufory pasów) – wszystkie pracują na jednej siatce."),
  bullet("**Procesy kosztują 6–7 razy więcej:** każdy ma własne środowisko .NET, a proces 0 dodatkowo całą siatkę (zbiera wynik, " +
    "w MC losuje też stan początkowy) – przy 8 procesach 200³ proces 0 zajmuje 138 MB (CA) / 177 MB (MC), pozostałe po ok. 84 MB. " +
    "Na jednym komputerze to czysty koszt; zysk pojawia się na wielu komputerach, gdzie każdy węzeł trzyma tylko 1/P siatki."),
  h2("6.4. Pamięć podręczna"),
  P("Liczniki sprzętowe (trafienia i chybienia w cache) są na macOS dostępne tylko przez Instruments z pełnego Xcode, a na komputerze " +
    "są jedynie Command Line Tools. Pamięć podręczną zbadano więc pośrednio, trzema pomiarami:"),
  bullet("**Opóźnienie odczytu** (rys. 5): tablica-cykl o losowej kolejności (algorytm Sattolo), każdy odczyt zależy od poprzedniego. " +
    "Do 128 KB – ok. 1,3 ns (L1), do 12 MB – 5–9 ns (L2), 16 MB – 18 ns, 256 MB – 103 ns (RAM). Odczyt po kolei – 0,4–0,6 ns, " +
    "bo procesor pobiera dane z wyprzedzeniem. Progi zgadzają się z danymi M2 (L1d 128 KB, L2 16 MB)."),
  bullet("**Czas na komórkę a rozmiar siatki** (rys. 6): CA ma stały koszt ok. 110 ns – czyta front i sąsiadów leżących obok w pamięci. " +
    "MC kosztuje ok. 50 ns do 160³ (16,4 MB), a potem 97 ns przy 180³ i 146 ns przy 240³: losuje kolejność komórek, więc gdy siatka " +
    "przestaje mieścić się w L2, prawie każdy odczyt czeka na RAM."),
  bullet("**MC 200³ na pasach, 1 wątek:** 46–54 ns na komórkę i krok (pas 0,3–16 MB) wobec 117 ns bez pasów. Pas mieszczący się w L2 " +
    "wystarczy, żeby MC był 2,3× szybszy – to wyjaśnia nadliniowe przyspieszenie z rozdz. 6.1."),
  figure(img("lab12/7_opoznienie_pamieci.png"), 470,
    "Opóźnienie jednego odczytu w funkcji rozmiaru danych – widoczne poziomy L1, L2 i RAM."),
  figure(img("lab12/8_czas_na_komorke.png"), 560,
    "Czas na komórkę w wersji sekwencyjnej. MC zwalnia ok. 3 razy, gdy siatka przekracza L2 (16 MB)."),

  // ---------------- Wnioski ----------------
  h1("Wnioski"),
  bullet("**Najwięcej dała zmiana algorytmu, nie liczba rdzeni.** Sam front przyspieszył CA 200³ 8,7 razy – więcej niż 8 wątków " +
    "(3,4× względem 1 wątku). Łącznie względem wersji naiwnej z projektu 1: CA 200³ 8,7 s → 0,22 s (ok. 40×), MC 41 s → 1,6 s (ok. 25×)."),
  bullet("**Wynik może zostać identyczny co do bitu** także na wątkach i procesach – trzeba oddzielić losowanie od liczenia " +
    "(faza B, przewijanie generatora). Kosztuje to niewiele, a każdą wersję można sprawdzić sumą MD5."),
  bullet("**O szybkości MC decyduje pamięć podręczna.** Powyżej 16 MB (L2) losowa kolejność odwiedzin wymusza czekanie na RAM; " +
    "pasy mieszczące się w L2 przyspieszają MC 2,3× już na jednym wątku, stąd 10× na 8 wątkach."),
  bullet("**Skalowanie ogranicza procesor 4P + 4E:** efektywność jest dobra do 4 wątków, potem spada do 42–55%. Poprawić to mogłoby " +
    "więcej pasów niż wątków albo pasy dopasowane do szybkości rdzeni (równoważenie obciążenia)."),
  bullet("**Na jednym komputerze wątki są lepsze od procesów:** tak samo szybkie (MC) albo szybsze (CA: 215 wobec 299 ms przy P = 8) " +
    "i zużywają 6–7 razy mniej pamięci. Procesy mają sens na wielu komputerach – tam przydadzą się zmiany z Lab 11: " +
    "23 razy mniej przesyłanych danych w CA i równoległy zapis, 2,9 razy szybszy przy 8 procesach."),
);

// ---------- dokument ----------

const doc = new Document({
  creator: "Michał Kowalik",
  title: "Sprawozdanie projekt 2",
  styles: {
    default: {
      document: { run: { font: FONT, size: 22, color: INK },
        paragraph: { spacing: { after: 120, line: 276 }, alignment: AlignmentType.JUSTIFIED } },
    },
  },
  numbering: { config: [{ reference: "bullets", levels: [{ level: 0, format: LevelFormat.BULLET, text: "•",
    alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 300, hanging: 240 } } } }] }] },
  sections: [{
    properties: { page: { size: { width: PAGE_W, height: 16840 },
      margin: { top: 1206, right: M_RIGHT, bottom: 1500, left: M_LEFT, header: 720, footer: 650 } } },
    footers: { default: new Footer({ children: [new Paragraph({
      tabStops: [{ type: TabStopType.RIGHT, position: PAGE_W - M_LEFT - M_RIGHT }],
      children: [new TextRun({ text: "Sprawozdanie – projekt 2", font: "Arial", size: 18, color: INK2 }),
        new TextRun({ children: ["\t", PageNumber.CURRENT], font: "Arial", size: 18, color: INK2 })] })] }) },
    children: content,
  }],
});

Packer.toBuffer(doc).then((buf) => { fs.writeFileSync(OUT, buf); console.log("zapisano", OUT, figNo, "rysunków"); });
