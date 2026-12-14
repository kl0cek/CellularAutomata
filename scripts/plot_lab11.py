# Lab 11: wykresy – komunikaty spakowane i równoległy zapis.
# Dane wejściowe (tworzy je scripts/lab11.sh): OutputTXT/bench-mpi-msg.csv, OutputTXT/bench-mpi-io.csv
# Wynik: OutputTXT/lab11/*.png
# Uruchomienie: python3 scripts/plot_lab11.py   (wymaga matplotlib)
import csv
import os
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import FuncFormatter, MaxNLocator

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
MSG = os.path.join(ROOT, "OutputTXT", "bench-mpi-msg.csv")
IO = os.path.join(ROOT, "OutputTXT", "bench-mpi-io.csv")
OUT = os.path.join(ROOT, "OutputTXT", "lab11")

# Lab 10 (Basic) – niebieski, Lab 11 (Packed) – pomarańczowy; zapis: proces 0 / jeden plik / plik na proces.
SURFACE, INK, INK2, GRID = "#fcfcfb", "#0b0b0b", "#52514e", "#e4e3df"
BASIC, PACKED, THIRD = "#2a78d6", "#eb6834", "#1baf7a"
COMPUTE, WAIT, SEND = "#2a78d6", "#eda100", "#eb6834"
NETWORK_MB_S = 125.0  # 1 Gb/s – szacunek dla prawdziwej sieci

plt.rcParams.update({
    "figure.facecolor": SURFACE, "axes.facecolor": SURFACE, "savefig.facecolor": SURFACE,
    "axes.edgecolor": INK2, "axes.labelcolor": INK2, "text.color": INK,
    "xtick.color": INK2, "ytick.color": INK2, "font.size": 10,
    "axes.spines.top": False, "axes.spines.right": False,
    "axes.grid": True, "grid.color": GRID, "grid.linewidth": 0.8,
    "lines.linewidth": 2, "lines.markersize": 7,
})


def pl(x, digits=0):
    return f"{x:,.{digits}f}".replace(",", " ").replace(".", ",")


def save(fig, name):
    path = os.path.join(OUT, name)
    fig.savefig(path, dpi=200, bbox_inches="tight")
    plt.close(fig)
    print("  " + os.path.relpath(path, ROOT))


def load(path):
    with open(path, encoding="utf-8") as f:
        return [{k: (v if k in ("alg", "same") else float(v)) for k, v in r.items()}
                for r in csv.DictReader(f, delimiter=";")]


def largest(rows, alg=None):
    rows = [r for r in rows if alg is None or r["alg"] == alg]
    n = max(r["n"] for r in rows)
    return int(n), [r for r in rows if r["n"] == n]


def grouped_bars(ax, labels, series, colors, names, width=0.38):
    xs = range(len(labels))
    for k, (values, color, name) in enumerate(zip(series, colors, names)):
        offset = (k - (len(series) - 1) / 2) * width
        ax.bar([x + offset for x in xs], values, width, color=color, label=name)
    ax.set_xticks(list(xs))
    ax.set_xticklabels(labels)
    ax.set_axisbelow(True)
    ax.grid(axis="x", visible=False)


# 1. Przesłane dane: Basic vs Packed (największa siatka), nad słupkami – ile razy mniej.
def plot_data(msg):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.3))
    for ax, alg in zip(axes, ["CA", "MC"]):
        n, rows = largest(msg, alg)
        rows = [r for r in rows if r["processes"] > 1]
        basic = [r["basic_mb"] for r in rows]
        packed = [r["packed_mb"] for r in rows]
        grouped_bars(ax, [f"{int(r['processes'])}" for r in rows], [basic, packed], [BASIC, PACKED],
                     ["Lab 10: całe warstwy", "Lab 11: tylko zmienione komórki"])
        top = max(basic)
        for x, b, p in zip(range(len(rows)), basic, packed):
            ax.text(x, b + top * 0.02, f"{pl(b / p, 1)}× mniej", ha="center", va="bottom", fontsize=8, color=INK)
        ax.set_ylim(0, top * 1.22)
        ax.set_xlabel("liczba procesów P")
        ax.set_ylabel("wysłane dane – wszystkie procesy [MB]")
        ax.set_title(f"{alg} {n}³ – przesłane dane w jednej symulacji", loc="left", fontsize=11, color=INK)
        ax.legend(frameon=False, loc="upper left", fontsize=8)
    fig.tight_layout()
    save(fig, "1_przeslane_dane.png")


# 2. Na co idzie czas procesu (CA, największa siatka): liczenie / czekanie na innych / samo wysyłanie.
def plot_time_split(msg):
    n, rows = largest(msg, "CA")
    rows = [r for r in rows if r["processes"] > 1]
    fig, ax = plt.subplots(figsize=(10, 4.3))
    width = 0.38
    for k, (prefix, label) in enumerate([("basic", "Lab 10"), ("packed", "Lab 11")]):
        xs = [x + (k - 0.5) * width for x in range(len(rows))]
        total = [r[f"{prefix}_ms"] for r in rows]
        send = [t * r[f"{prefix}_send"] for t, r in zip(total, rows)]
        wait = [t * (r[f"{prefix}_comm"] - r[f"{prefix}_send"]) for t, r in zip(total, rows)]
        compute = [t - s - w for t, s, w in zip(total, send, wait)]
        ax.bar(xs, compute, width, color=COMPUTE, label="liczenie" if k == 0 else None)
        ax.bar(xs, wait, width, bottom=compute, color=WAIT, label="czekanie na innych procesach" if k == 0 else None)
        ax.bar(xs, send, width, bottom=[c + w for c, w in zip(compute, wait)], color=SEND,
               label="samo wysyłanie danych" if k == 0 else None)
        for x, t in zip(xs, total):
            ax.text(x, t + 4, label.split()[-1], ha="center", va="bottom", fontsize=7, color=INK2)
    ax.set_xticks(range(len(rows)))
    ax.set_xticklabels([f"{int(r['processes'])}" for r in rows])
    ax.set_axisbelow(True)
    ax.grid(axis="x", visible=False)
    ax.set_xlabel("liczba procesów P (lewy słupek – Lab 10, prawy – Lab 11)")
    ax.set_ylabel("czas symulacji [ms]")
    ax.set_title(f"CA {n}³ – na co idzie czas procesu (średnio po procesach)", loc="left", fontsize=11, color=INK)
    ax.legend(frameon=False, loc="upper right", fontsize=8)
    fig.tight_layout()
    save(fig, "2_czas_procesu.png")


# 3. Szacunek dla prawdziwej sieci 1 Gb/s: czas zmierzony + dane procesu / 125 MB/s (każdy proces na swoim łączu).
def plot_network_estimate(msg):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.3))
    for ax, alg in zip(axes, ["CA", "MC"]):
        n, rows = largest(msg, alg)
        rows = [r for r in rows if r["processes"] > 1]
        est = {}
        for prefix in ("basic", "packed"):
            est[prefix] = [r[f"{prefix}_ms"] + r[f"{prefix}_mb"] / r["processes"] / NETWORK_MB_S * 1000 for r in rows]
        grouped_bars(ax, [f"{int(r['processes'])}" for r in rows], [est["basic"], est["packed"]], [BASIC, PACKED],
                     ["Lab 10: całe warstwy", "Lab 11: tylko zmienione komórki"])
        top = max(est["basic"])
        for x, b, p in zip(range(len(rows)), est["basic"], est["packed"]):
            ax.text(x, max(b, p) + top * 0.02, f"{pl(b / p, 2)}×", ha="center", va="bottom", fontsize=8, color=INK)
        ax.set_ylim(0, top * 1.22)
        ax.set_xlabel("liczba procesów P")
        ax.set_ylabel("szacowany czas [ms]")
        ax.set_title(f"{alg} {n}³ – szacunek w sieci 1 Gb/s; nad słupkami: zysk", loc="left", fontsize=10, color=INK)
        ax.legend(frameon=False, loc="upper right", fontsize=8)
    fig.text(0.01, -0.02, "Szacunek: czas zmierzony na jednym komputerze + (dane wysłane przez proces) / 125 MB/s. "
                          "Nie uwzględnia opóźnień sieci – pokazuje tylko koszt przesłania danych.",
             fontsize=8, color=INK2)
    fig.tight_layout()
    save(fig, "3_szacunek_siec_1gbps.png")


# 4. Zapis mikrostruktury: proces 0 (Lab 10) vs jeden plik vs plik na proces.
def plot_io(io):
    fig, ax = plt.subplots(figsize=(8, 4.3))
    n, rows = largest(io)
    ps = [r["processes"] for r in rows]
    for key, color, name in [("gather_write_ms", BASIC, "proces 0: zebranie + zapis (Lab 10)"),
                             ("shared_ms", PACKED, "wszyscy do jednego pliku (offsety)"),
                             ("per_process_ms", THIRD, "plik na proces")]:
        ys = [r[key] for r in rows]
        ax.plot(ps, ys, "o-", color=color, label=name)
        ax.annotate(f"{pl(ys[-1], 0)} ms", (ps[-1], ys[-1]), xytext=(6, 0), textcoords="offset points",
                    va="center", fontsize=9, color=INK)
    ax.set_xticks(ps)  # tylko zmierzone liczby procesów
    ax.set_ylim(0, None)
    ax.set_xlim(0.5, max(ps) + 1.2)
    ax.set_xlabel("liczba procesów P")
    ax.set_ylabel("czas zapisu [ms]")
    ax.set_title(f"Zapis mikrostruktury CA {n}³ ({pl(rows[0]['file_mb'], 0)} MB) – plik identyczny we wszystkich wariantach",
                 loc="left", fontsize=10, color=INK)
    # legenda pod osią X, żeby nie zasłaniała linii
    ax.legend(frameon=False, loc="upper center", bbox_to_anchor=(0.5, -0.16), ncol=3, fontsize=8)
    fig.tight_layout()
    save(fig, "4_zapis.png")


def main():
    for path in (MSG, IO):
        if not os.path.exists(path):
            sys.exit(f"Brak {path} – najpierw: dotnet run -c Release -- bench-mpi-opt 100 150 200")
    os.makedirs(OUT, exist_ok=True)
    msg, io = load(MSG), load(IO)
    print("Wykresy:")
    plot_data(msg)
    plot_time_split(msg)
    plot_network_estimate(msg)
    plot_io(io)


if __name__ == "__main__":
    main()
