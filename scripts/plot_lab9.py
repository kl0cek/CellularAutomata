# Lab 9: wykresy wersji wielowątkowej.
# Dane wejściowe (tworzy je scripts/lab9.sh):
#   OutputTXT/bench-par.csv         – czasy dla 1–8 wątków (bench-par)
#   OutputTXT/bench-par-mc.csv      – MC: energia i liczba ziaren, sekwencyjna vs pasy
#   OutputTXT/lab9/steps_mc_*.txt   – energia po każdym MCS (sekwencyjna i na pasach)
# Wynik: OutputTXT/lab9/*.png
# Uruchomienie: python3 scripts/plot_lab9.py   (wymaga matplotlib)
import csv
import os
import sys

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import FuncFormatter, MaxNLocator

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
BENCH = os.path.join(ROOT, "OutputTXT", "bench-par.csv")
OUT = os.path.join(ROOT, "OutputTXT", "lab9")

# Kolor = rozmiar siatki (ten sam na wszystkich wykresach); linia idealna – szara przerywana.
SURFACE, INK, INK2, GRID = "#fcfcfb", "#0b0b0b", "#52514e", "#e4e3df"
SIZE_COLORS = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100"]
SEQ, PAR = "#2a78d6", "#eb6834"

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


def load_bench():
    # {alg: {n: [(threads, ms, speedup, efficiency, speedup_vs_seq, seq_ms)]}}
    data = {}
    with open(BENCH, encoding="utf-8") as f:
        for r in csv.DictReader(f, delimiter=";"):
            data.setdefault(r["alg"], {}).setdefault(int(r["n"]), []).append(
                (int(r["threads"]), float(r["ms"]), float(r["speedup"]), float(r["efficiency"]),
                 float(r["speedup_vs_seq"]), float(r["seq_ms"])))
    return data


ALG_TITLES = {"CA": "CA (wynik identyczny z sekwencyjnym)", "MC": "MC na pasach"}


# Etykiety na końcach linii rozsunięte w pionie, żeby się nie nakładały (gap – minimalny odstęp w jednostkach osi Y).
def end_labels(ax, ends, fmt, gap):
    ends = sorted(ends, key=lambda e: e[1])
    placed = []
    for x, y in ends:
        y_text = max(y, placed[-1] + gap) if placed else y
        placed.append(y_text)
        ax.annotate(fmt(y), (x, y), xytext=(x + 0.15, y_text), textcoords="data",
                    va="center", fontsize=9, color=INK)


def per_alg_panels(data, ylabel, value, ideal, name, fmt, gap, legend_loc):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.3), sharey=True)
    max_t = 1
    for ax, alg in zip(axes, ["CA", "MC"]):
        ends = []
        for (n, rows), color in zip(sorted(data.get(alg, {}).items()), SIZE_COLORS):
            ts = [r[0] for r in rows]
            ys = [value(r) for r in rows]
            max_t = max(max_t, max(ts))
            ax.plot(ts, ys, "o-", color=color, label=f"{n}³")
            ends.append((ts[-1], ys[-1]))
        end_labels(ax, ends, fmt, gap)
        ideal(ax, max_t)
        ax.set_title(ALG_TITLES[alg], loc="left", fontsize=11, color=INK)
        ax.set_xlabel("liczba wątków p")
        ax.xaxis.set_major_locator(MaxNLocator(integer=True))
        ax.set_xlim(0.5, max_t + 1.2)
        ax.legend(frameon=False, loc=legend_loc, title="siatka", title_fontsize=9)
    axes[0].set_ylabel(ylabel)
    fig.tight_layout()
    save(fig, name)


# 1. Przyspieszenie S(p) = T(1) / T(p) z linią idealną S = p.
def plot_speedup(data):
    def ideal(ax, max_t):
        ax.plot([1, max_t], [1, max_t], "--", color=INK2, linewidth=1)
        ax.text(max_t, max_t, " idealnie", fontsize=8, color=INK2, va="center")
        ax.set_ylim(0, max_t + 0.5)
    per_alg_panels(data, "przyspieszenie S(p) = T(1) / T(p)", lambda r: r[2], ideal,
                   "1_przyspieszenie.png", lambda v: f"{pl(v, 1)}×", gap=0.3, legend_loc="upper left")


# 2. Efektywność E(p) = S(p) / p.
def plot_efficiency(data):
    def ideal(ax, max_t):
        ax.axhline(1, color=INK2, linewidth=1, linestyle="--")
        ax.set_ylim(0, 1.15)
        ax.yaxis.set_major_formatter(FuncFormatter(lambda v, _: f"{v:.0%}"))
    per_alg_panels(data, "efektywność E(p) = S(p) / p", lambda r: r[3], ideal,
                   "2_efektywnosc.png", lambda v: f"{v:.0%}", gap=0.045, legend_loc="lower left")


# 3. Czas względem wersji sekwencyjnej z Lab 8 (największa siatka): słupki dla każdej liczby wątków.
def plot_vs_sequential(data):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.3))
    for ax, alg in zip(axes, ["CA", "MC"]):
        sizes = data.get(alg, {})
        if not sizes:
            continue
        n = max(sizes)
        rows = sizes[n]
        labels = ["sekw.\n(Lab 8)"] + [f"{r[0]}" for r in rows]
        values = [rows[0][5]] + [r[1] for r in rows]
        colors = [SEQ] + [PAR] * len(rows)
        ax.set_axisbelow(True)  # siatka pod słupkami
        bars = ax.bar(range(len(values)), values, color=colors, width=0.7)
        for b, v, r in zip(bars, values, [None] + rows):
            text = pl(v / 1000, 2) + " s" if v >= 1000 else pl(v, 0) + " ms"
            if r is not None:
                text += f"\n{pl(r[4], 1)}×"
            ax.text(b.get_x() + b.get_width() / 2, v, text, ha="center", va="bottom", fontsize=8, color=INK)
        ax.set_xticks(range(len(values)))
        ax.set_xticklabels(labels)
        ax.set_xlabel("liczba wątków")
        ax.set_ylabel("czas symulacji [ms]")
        ax.set_ylim(0, max(values) * 1.22)
        ax.grid(axis="x", visible=False)
        ax.set_title(f"{alg} {n}³ – czas; pod czasem: przyspieszenie vs Lab 8", loc="left", fontsize=11, color=INK)
    fig.tight_layout()
    save(fig, "3_czas_vs_sekwencyjna.png")


def load_energy(name):
    path = os.path.join(OUT, name)
    if not os.path.exists(path):
        return None
    with open(path, encoding="utf-8") as f:
        rows = list(csv.reader(f, delimiter=";"))[1:]
    return [int(r[0]) for r in rows], [float(r[2]) for r in rows]


def grains(console):
    path = os.path.join(OUT, console)
    if not os.path.exists(path):
        return None
    for line in open(path, encoding="utf-8"):
        if line.startswith("Ziarna na końcu:"):
            return line.split(":")[1].split(",")[0].strip()
    return None


# 4. MC: energia po każdym MCS – sekwencyjna vs na pasach (statystyczna równoważność).
def plot_energy():
    seq, par = load_energy("steps_mc_seq.txt"), load_energy("steps_mc_par8.txt")
    if seq is None or par is None:
        print("  (brak OutputTXT/lab9/steps_mc_*.txt – pomijam wykres energii)")
        return
    fig, ax = plt.subplots(figsize=(8, 4.3))
    g_seq, g_par = grains("console_mc_seq.txt"), grains("console_mc_par8.txt")
    ax.plot(seq[0], seq[1], "o-", color=SEQ, markersize=4,
            label=f"sekwencyjna (Lab 8)" + (f", ziarna na końcu: {g_seq}" if g_seq else ""))
    ax.plot(par[0], par[1], "o--", color=PAR, markersize=4,
            label=f"16 pasów, 8 wątków" + (f", ziarna na końcu: {g_par}" if g_par else ""))
    ax.yaxis.set_major_formatter(FuncFormatter(lambda v, _: pl(v / 1e6, 1) + " mln"))
    ax.xaxis.set_major_locator(MaxNLocator(integer=True))
    ax.set_xlabel("krok MCS")
    ax.set_ylabel("energia granic E")
    ax.set_title("MC 100³ – energia po każdym kroku: sekwencyjna vs na pasach", loc="left", fontsize=11, color=INK)
    ax.legend(frameon=False, loc="upper right")
    fig.tight_layout()
    save(fig, "4_energia_mc.png")


def main():
    if not os.path.exists(BENCH):
        sys.exit(f"Brak {BENCH} – najpierw: dotnet run -c Release -- bench-par 100 150 200")
    os.makedirs(OUT, exist_ok=True)
    data = load_bench()
    print("Wykresy:")
    plot_speedup(data)
    plot_efficiency(data)
    plot_vs_sequential(data)
    plot_energy()


if __name__ == "__main__":
    main()
