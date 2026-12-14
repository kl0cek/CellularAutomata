# Lab 10: wykresy wersji rozproszonej (procesy połączone soketami).
# Dane wejściowe (tworzy je scripts/lab10.sh): OutputTXT/bench-mpi.csv
# Wynik: OutputTXT/lab10/*.png
# Uruchomienie: python3 scripts/plot_lab10.py   (wymaga matplotlib)
import csv
import os
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import FuncFormatter, MaxNLocator

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
BENCH = os.path.join(ROOT, "OutputTXT", "bench-mpi.csv")
OUT = os.path.join(ROOT, "OutputTXT", "lab10")

# Kolor = rozmiar siatki (jak w Lab 9); Lab 9 (wątki) – niebieski, Lab 10 (procesy) – pomarańczowy.
SURFACE, INK, INK2, GRID = "#fcfcfb", "#0b0b0b", "#52514e", "#e4e3df"
SIZE_COLORS = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100"]
LAB9, LAB10 = "#2a78d6", "#eb6834"

plt.rcParams.update({
    "figure.facecolor": SURFACE, "axes.facecolor": SURFACE, "savefig.facecolor": SURFACE,
    "axes.edgecolor": INK2, "axes.labelcolor": INK2, "text.color": INK,
    "xtick.color": INK2, "ytick.color": INK2, "font.size": 10,
    "axes.spines.top": False, "axes.spines.right": False,
    "axes.grid": True, "grid.color": GRID, "grid.linewidth": 0.8,
    "lines.linewidth": 2, "lines.markersize": 7,
})

ALG_TITLES = {"CA": "CA (wynik identyczny z sekwencyjnym)", "MC": "MC (wynik identyczny z Lab 9, 2 pasy na proces)"}


def pl(x, digits=0):
    return f"{x:,.{digits}f}".replace(",", " ").replace(".", ",")


def save(fig, name):
    path = os.path.join(OUT, name)
    fig.savefig(path, dpi=200, bbox_inches="tight")
    plt.close(fig)
    print("  " + os.path.relpath(path, ROOT))


def load():
    # {alg: {n: [wiersz, …]}} – wiersze posortowane po liczbie procesów
    data = {}
    with open(BENCH, encoding="utf-8") as f:
        for r in csv.DictReader(f, delimiter=";"):
            row = {k: (r[k] if k in ("alg", "same") else float(r[k])) for k in r}
            data.setdefault(r["alg"], {}).setdefault(int(r["n"]), []).append(row)
    return data


# Etykiety na końcach linii rozsunięte w pionie, żeby się nie nakładały.
def end_labels(ax, ends, fmt, gap):
    ends = sorted(ends, key=lambda e: e[1])
    placed = []
    for x, y in ends:
        y_text = max(y, placed[-1] + gap) if placed else y
        placed.append(y_text)
        ax.annotate(fmt(y), (x, y), xytext=(x + 0.15, y_text), textcoords="data", va="center", fontsize=9, color=INK)


def per_alg_panels(data, ylabel, key, ideal, name, fmt, gap, legend_loc):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.3), sharey=True)
    max_p = 1
    for ax, alg in zip(axes, ["CA", "MC"]):
        ends = []
        for (n, rows), color in zip(sorted(data.get(alg, {}).items()), SIZE_COLORS):
            ps = [r["processes"] for r in rows]
            ys = [r[key] for r in rows]
            max_p = max(max_p, max(ps))
            ax.plot(ps, ys, "o-", color=color, label=f"{n}³")
            ends.append((ps[-1], ys[-1]))
        end_labels(ax, ends, fmt, gap)
        ideal(ax, max_p)
        ax.set_title(ALG_TITLES[alg], loc="left", fontsize=11, color=INK)
        ax.set_xlabel("liczba procesów P")
        ax.xaxis.set_major_locator(MaxNLocator(integer=True))
        ax.set_xlim(0.5, max_p + 1.2)
        ax.legend(frameon=False, loc=legend_loc, title="siatka", title_fontsize=9)
    axes[0].set_ylabel(ylabel)
    fig.tight_layout()
    save(fig, name)


# 1. Przyspieszenie S(P) = T(1) / T(P) z linią idealną.
def plot_speedup(data):
    def ideal(ax, max_p):
        ax.plot([1, max_p], [1, max_p], "--", color=INK2, linewidth=1)
        ax.text(max_p, max_p, " idealnie", fontsize=8, color=INK2, va="center")
        ax.set_ylim(0, max_p + 0.5)
    per_alg_panels(data, "przyspieszenie S(P) = T(1) / T(P)", "speedup", ideal, "1_przyspieszenie.png",
                   lambda v: f"{pl(v, 1)}×", gap=0.3, legend_loc="upper left")


# 2. Efektywność E(P) = S(P) / P.
def plot_efficiency(data):
    def ideal(ax, max_p):
        ax.axhline(1, color=INK2, linewidth=1, linestyle="--")
        ax.set_ylim(0, 1.15)
        ax.yaxis.set_major_formatter(FuncFormatter(lambda v, _: f"{v:.0%}"))
    per_alg_panels(data, "efektywność E(P) = S(P) / P", "efficiency", ideal, "2_efektywnosc.png",
                   lambda v: f"{v:.0%}", gap=0.045, legend_loc="lower left")


# 3. Pamięć wspólna (Lab 9, P wątków) vs rozproszona (Lab 10, P procesów) – największa siatka.
def plot_lab9_vs_lab10(data):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.3))
    width = 0.38
    for ax, alg in zip(axes, ["CA", "MC"]):
        sizes = data.get(alg, {})
        if not sizes:
            continue
        n = max(sizes)
        rows = sizes[n]
        xs = range(len(rows))
        lab9 = [r["lab9_ms"] for r in rows]
        lab10 = [r["ms"] for r in rows]
        ax.set_axisbelow(True)
        ax.bar([x - width / 2 for x in xs], lab9, width, color=LAB9, label="Lab 9: P wątków (pamięć wspólna)")
        ax.bar([x + width / 2 for x in xs], lab10, width, color=LAB10, label="Lab 10: P procesów (sokety)")
        top = max(lab9 + lab10)
        for x, a, b in zip(xs, lab9, lab10):
            ax.text(x, max(a, b) + top * 0.02, f"{pl(a / b, 2)}×", ha="center", va="bottom", fontsize=8, color=INK)
        ax.set_xticks(list(xs))
        ax.set_xticklabels([f"{int(r['processes'])}" for r in rows])
        ax.set_xlabel("liczba wątków / procesów P")
        ax.set_ylabel("czas symulacji [ms]")
        ax.set_ylim(0, top * 1.25)
        ax.grid(axis="x", visible=False)
        ax.legend(frameon=False, loc="upper right", fontsize=8)
        ax.set_title(f"{alg} {n}³ – czas; nad słupkami: Lab 9 / Lab 10 (> 1 – procesy szybsze)",
                     loc="left", fontsize=10, color=INK)
    fig.tight_layout()
    save(fig, "3_lab9_vs_lab10.png")


# 4. Udział komunikacji (Send/Recv z czekaniem) w czasie procesu – największa siatka.
def plot_communication(data):
    fig, ax = plt.subplots(figsize=(8, 4.3))
    for alg, color in zip(["CA", "MC"], [LAB9, LAB10]):
        sizes = data.get(alg, {})
        if not sizes:
            continue
        n = max(sizes)
        rows = sizes[n]
        ps = [r["processes"] for r in rows]
        share = [r["comm_share"] for r in rows]
        ax.plot(ps, share, "o-", color=color, label=f"{alg} {n}³")
        ax.annotate(f"{share[-1]:.0%}", (ps[-1], share[-1]), xytext=(6, 0), textcoords="offset points",
                    va="center", fontsize=9, color=INK)
    ax.yaxis.set_major_formatter(FuncFormatter(lambda v, _: f"{v:.0%}"))
    ax.xaxis.set_major_locator(MaxNLocator(integer=True))
    ax.set_ylim(0, None)
    ax.set_xlabel("liczba procesów P")
    ax.set_ylabel("czas w Send/Recv / czas procesu")
    ax.set_title("Udział komunikacji (z czekaniem na innych procesach)", loc="left", fontsize=11, color=INK)
    ax.legend(frameon=False, loc="upper left")
    fig.tight_layout()
    save(fig, "4_komunikacja.png")


def main():
    if not os.path.exists(BENCH):
        sys.exit(f"Brak {BENCH} – najpierw: dotnet run -c Release -- bench-mpi 100 150 200")
    os.makedirs(OUT, exist_ok=True)
    data = load()
    print("Wykresy:")
    plot_speedup(data)
    plot_efficiency(data)
    plot_lab9_vs_lab10(data)
    plot_communication(data)


if __name__ == "__main__":
    main()
