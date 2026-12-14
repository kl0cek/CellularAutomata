# Lab 12: wykresy – przyspieszenie, efektywność, pamięć główna i podręczna.
# Dane wejściowe (tworzy je scripts/lab12.sh): OutputTXT/bench-perf-*.csv
# Wynik: OutputTXT/lab12/*.png (brakujące CSV – dany wykres jest pomijany)
# Uruchomienie: python3 scripts/plot_lab12.py   (wymaga matplotlib)
import csv
import os

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.ticker import FuncFormatter

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
DATA = os.path.join(ROOT, "OutputTXT")
OUT = os.path.join(ROOT, "OutputTXT", "lab12")

SURFACE, INK, INK2, GRID, MUTED = "#fcfcfb", "#0b0b0b", "#52514e", "#e4e3df", "#9a9893"
THREADS, PROCESSES, SEQ, LIGHT = "#2a78d6", "#eb6834", "#1baf7a", "#f6b598"
NAMES = {"threads": "wątki (Lab 9)", "processes": "procesy (Lab 11)"}
COLORS = {"threads": THREADS, "processes": PROCESSES}
L1_KB, L2_KB = 128, 16 * 1024  # M2, rdzeń P: L1d 128 KB, L2 16 MB (wspólne dla 4 rdzeni P)

plt.rcParams.update({
    "figure.facecolor": SURFACE, "axes.facecolor": SURFACE, "savefig.facecolor": SURFACE,
    "axes.edgecolor": INK2, "axes.labelcolor": INK2, "text.color": INK,
    "xtick.color": INK2, "ytick.color": INK2, "font.size": 10,
    "axes.spines.top": False, "axes.spines.right": False,
    "axes.grid": True, "grid.color": GRID, "grid.linewidth": 0.8,
    "lines.linewidth": 2, "lines.markersize": 7,
})
PERCENT = FuncFormatter(lambda v, _: f"{v:.0%}")


def pl(x, digits=0):
    return f"{x:,.{digits}f}".replace(",", " ").replace(".", ",")


def save(fig, name):
    path = os.path.join(OUT, name)
    fig.savefig(path, dpi=200, bbox_inches="tight")
    plt.close(fig)
    print("  " + os.path.relpath(path, ROOT))


def load(name):
    path = os.path.join(DATA, name)
    if not os.path.exists(path):
        print(f"  (brak {name} – pomijam)")
        return None
    with open(path, encoding="utf-8") as f:
        rows = list(csv.DictReader(f, delimiter=";"))
    for r in rows:
        for k, v in r.items():
            try:
                r[k] = float(v)
            except ValueError:
                pass
    return rows


def end_label(ax, x, y, text, dy=0):
    ax.annotate(text, (x, y), xytext=(6, dy), textcoords="offset points", va="center", fontsize=9, color=INK)


# Etykiety końców dwóch linii; gdy końce są blisko (< 5% zakresu osi), wyższą przesuwa w górę, niższą w dół.
def end_labels(ax, ends, span):
    ends = sorted(ends, key=lambda e: e[1], reverse=True)
    close = len(ends) == 2 and ends[0][1] - ends[1][1] < 0.05 * span
    for (x, y, text), dy in zip(ends, (6, -6) if close else (0, 0)):
        end_label(ax, x, y, text, dy)


def legend_below(fig, axes, ncol=2):
    handles, labels = axes[0].get_legend_handles_labels()
    fig.legend(handles, labels, loc="lower center", ncol=ncol, frameon=False, fontsize=9, bbox_to_anchor=(0.5, -0.04))
    fig.tight_layout(rect=(0, 0.06, 1, 1))


def p_axis(ax, ps):
    ax.set_xticks(ps)
    ax.set_xlim(0.5, max(ps) + 1.2)
    ax.set_xlabel("liczba wątków / procesów P")


# 1–3. Stała siatka: przyspieszenie względem Lab 8, efektywność, miara Karpa–Flatta.
def plot_strong(rows):
    n = max(r["n"] for r in rows)
    rows = [r for r in rows if r["n"] == n]
    ps = sorted({int(r["p"]) for r in rows})
    series = lambda alg, v: [r for r in rows if r["alg"] == alg and r["variant"] == v]

    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4))
    for ax, alg in zip(axes, ("CA", "MC")):
        ax.plot(ps, ps, "--", color=INK2, linewidth=1.2, label="idealnie (S = P)")
        top = max(ps)
        for v in ("threads", "processes"):
            s = series(alg, v)
            ax.plot([r["p"] for r in s], [r["speedup_seq"] for r in s], "o-", color=COLORS[v], label=NAMES[v])
            ax.annotate(f"{pl(s[-1]['speedup_seq'], 1)}×", (s[-1]["p"], s[-1]["speedup_seq"]), va="center", fontsize=9,
                        xytext=(6, 6 if v == "processes" else -6), textcoords="offset points")  # bliskie końce linii
            top = max(top, max(r["speedup_seq"] for r in s))
        p_axis(ax, ps)
        ax.set_ylim(0, top * 1.1)
        ax.set_title(f"{alg} {int(n)}³ – względem wersji sekwencyjnej (Lab 8)", loc="left", fontsize=10)
    axes[0].set_ylabel("przyspieszenie S = T(Lab 8) / T(P)")
    axes[1].annotate("powyżej linii idealnej: pasy mieszczą się\nw cache, a Lab 8 nie (wykres 9)", (1.3, 0.93 * axes[1].get_ylim()[1]),
                     fontsize=8, color=INK2, va="top")
    legend_below(fig, axes, 3)
    save(fig, "1_przyspieszenie.png")

    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4), sharey=True)
    for ax, alg in zip(axes, ("CA", "MC")):
        ax.axhline(1, ls="--", color=INK2, linewidth=1.2)
        ends = []
        for v in ("threads", "processes"):
            s = series(alg, v)
            ax.plot([r["p"] for r in s], [r["efficiency"] for r in s], "o-", color=COLORS[v], label=NAMES[v])
            ends.append((s[-1]["p"], s[-1]["efficiency"], f"{s[-1]['efficiency']:.0%}"))
        end_labels(ax, ends, 1.15)
        p_axis(ax, ps)
        ax.set_ylim(0, 1.15)
        ax.yaxis.set_major_formatter(PERCENT)
        ax.set_title(f"{alg} {int(n)}³ – efektywność E = S(P) / P (S względem P = 1)", loc="left", fontsize=10)
    axes[0].set_ylabel("efektywność")
    legend_below(fig, axes)
    save(fig, "2_efektywnosc.png")

    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4), sharey=True)
    top = max(r["karp_flatt"] for r in rows if r["p"] > 1)
    for ax, alg in zip(axes, ("CA", "MC")):
        ends = []
        for v in ("threads", "processes"):
            s = [r for r in series(alg, v) if r["p"] > 1]
            ys = [r["karp_flatt"] for r in s]
            ax.plot([r["p"] for r in s], ys, "o-", color=COLORS[v], label=NAMES[v])
            ends.append((s[-1]["p"], ys[-1], f"{ys[-1]:.0%}"))
        end_labels(ax, ends, top * 1.15)
        p_axis(ax, ps)
        ax.yaxis.set_major_formatter(PERCENT)
        ax.set_title(f"{alg} {int(n)}³ – miara Karpa–Flatta", loc="left", fontsize=10)
    for ax in axes:
        ax.set_ylim(0, top * 1.15)
    axes[0].set_ylabel("część sekwencyjna e = (1/S − 1/P) / (1 − 1/P)")
    legend_below(fig, axes)
    fig.text(0.01, -0.09, "Stała e – ograniczenie z prawa Amdahla (część, której nie da się zrównoleglić). "
                          "e rosnące z P – narzut rośnie z liczbą wątków/procesów (synchronizacja, komunikacja, rdzenie E).",
             fontsize=8, color=INK2)
    save(fig, "3_karp_flatt.png")


# 4. Skalowanie słabe.
def plot_weak(rows):
    ps = sorted({int(r["p"]) for r in rows})
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4), sharey=True)
    for ax, alg in zip(axes, ("CA", "MC")):
        ax.axhline(1, ls="--", color=INK2, linewidth=1.2)
        ends = []
        for v in ("threads", "processes"):
            s = [r for r in rows if r["alg"] == alg and r["variant"] == v]
            ax.plot([r["p"] for r in s], [r["weak_efficiency"] for r in s], "o-", color=COLORS[v], label=NAMES[v])
            ends.append((s[-1]["p"], s[-1]["weak_efficiency"], f"{s[-1]['weak_efficiency']:.0%}"))
        end_labels(ax, ends, 1.15)
        p_axis(ax, ps)
        ax.set_ylim(0, 1.15)
        ax.yaxis.set_major_formatter(PERCENT)
        ax.set_title(f"{alg} – siatka rośnie z P (stała praca na wątek/proces)", loc="left", fontsize=10)
    axes[0].set_ylabel("efektywność T(1) / T(P)")
    legend_below(fig, axes)
    z1 = int(min(r["size_z"] for r in rows))
    side = int(round((rows[0]["cells"] / rows[0]["size_z"]) ** 0.5))
    fig.text(0.01, -0.09, f"Siatka {side} × {side} × {z1}·P (przy P = 8: {side} × {side} × {8 * z1}); "
                          "CA: zarodki proporcjonalnie do objętości. Idealnie czas stały (100%).", fontsize=8, color=INK2)
    save(fig, "4_skalowanie_slabe.png")


# 5–6. Pamięć główna.
def bytes_per_cell(rows):
    big = sorted((r for r in rows if r["n"] >= 100), key=lambda r: r["n"])
    return (big[-1]["total_mb"] - big[0]["total_mb"]) * 1e6 / (big[-1]["cells"] - big[0]["cells"])


def plot_memory(rows):
    pmax = int(max(r["p"] for r in rows))
    top = max(r["total_mb"] for r in rows) * 1.08
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4), sharey=True)
    for ax, alg in zip(axes, ("CA", "MC")):
        # dy – przesunięcie etykiety, bo linie wersji sekwencyjnej i wątków prawie się pokrywają
        lines = [("seq", 1, SEQ, "sekwencyjna (Lab 8)", -9), ("threads", pmax, THREADS, f"{pmax} wątków (Lab 9)", 9),
                 ("processes", 4, LIGHT, "4 procesy – suma", 0), ("processes", pmax, PROCESSES, f"{pmax} procesów – suma", 0)]
        for v, p, color, name, dy in lines:
            s = sorted((r for r in rows if r["alg"] == alg and r["variant"] == v and r["p"] == p), key=lambda r: r["n"])
            if not s:
                continue
            ax.plot([r["n"] for r in s], [r["total_mb"] for r in s], "o-", color=color, label=name)
            ax.annotate(f"{pl(s[-1]['total_mb'])} MB · {pl(bytes_per_cell(s), 0)} B/kom.", (s[-1]["n"], s[-1]["total_mb"]),
                        xytext=(6, dy), textcoords="offset points", va="center", fontsize=8, color=INK)
        grid = sorted((r for r in rows if r["alg"] == alg and r["variant"] == "seq"), key=lambda r: r["n"])
        ax.plot([r["n"] for r in grid], [r["grid_mb"] for r in grid], ":", color=MUTED, linewidth=1.5,
                label="sama siatka (4 B/komórkę)")
        ns = [int(r["n"]) for r in grid]
        ax.set_xticks(ns)
        ax.set_xticklabels([f"{n}³" for n in ns])
        ax.set_xlim(min(ns) - 10, max(ns) + 105)
        ax.set_ylim(0, top)
        ax.set_xlabel("rozmiar siatki")
        ax.set_title(f"{alg} – szczytowe zużycie RAM (wszystkie procesy razem)", loc="left", fontsize=10)
    axes[0].set_ylabel("pamięć [MB]")
    legend_below(fig, axes, 3)
    fig.text(0.01, -0.12, "B/kom. – przyrost pamięci na komórkę siatki (nachylenie między 100³ a największą siatką). "
                          "Przy małej siatce dominuje sam program .NET (~60 MB na proces).", fontsize=8, color=INK2)
    save(fig, "5_pamiec.png")

    n = 200 if any(r["n"] == 200 for r in rows) else max(r["n"] for r in rows)
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4), sharey=True)
    for ax, alg in zip(axes, ("CA", "MC")):
        s = [r for r in rows if r["alg"] == alg and r["n"] == n]
        order = [("seq", 1, "sekw."), ("threads", pmax, f"{pmax} wątków")] + \
                [("processes", p, f"{p} proc.") for p in sorted({int(r["p"]) for r in s if r["variant"] == "processes"})]
        labels, root, others = [], [], []
        for v, p, label in order:
            r = next(r for r in s if r["variant"] == v and r["p"] == p)
            labels.append(label)
            root.append(r["peak0_mb"])
            others.append(r["total_mb"] - r["peak0_mb"])
        xs = range(len(labels))
        colors = [SEQ, THREADS] + [PROCESSES] * (len(labels) - 2)
        ax.bar(xs, root, 0.6, color=colors, label="proces 0 (główny)")
        ax.bar(xs, others, 0.6, bottom=root, color=LIGHT, label="pozostałe procesy")
        for x, a, b in zip(xs, root, others):
            ax.annotate(f"{pl(a + b)} MB", (x, a + b), xytext=(0, 3), textcoords="offset points", ha="center", fontsize=9)
        ax.set_xticks(list(xs))
        ax.set_xticklabels(labels)
        ax.grid(axis="x", visible=False)
        ax.set_axisbelow(True)
        ax.set_title(f"{alg} {int(n)}³ – pamięć: wątki dzielą, procesy powielają", loc="left", fontsize=10)
    axes[0].set_ylabel("szczytowe zużycie RAM [MB]")
    handles = [plt.Rectangle((0, 0), 1, 1, color=c) for c in (PROCESSES, LIGHT)]
    fig.legend(handles, ["proces 0 (zbiera całą siatkę)", "pozostałe procesy (każdy: .NET + swój pas)"],
               loc="lower center", ncol=2, frameon=False, fontsize=9, bbox_to_anchor=(0.5, -0.04))
    fig.tight_layout(rect=(0, 0.06, 1, 1))
    save(fig, "6_pamiec_procesy.png")


# 7. Opóźnienie pamięci – schody cache.
def plot_latency(rows):
    fig, ax = plt.subplots(figsize=(9, 4.6))
    kb = [r["kb"] for r in rows]
    ax.plot(kb, [r["random_ns"] for r in rows], "o-", color=THREADS, label="losowa kolejność (każdy odczyt czeka na poprzedni)")
    ax.plot(kb, [r["sequential_ns"] for r in rows], "o-", color=PROCESSES, label="po kolei (procesor pobiera dane z wyprzedzeniem)")
    ax.set_xscale("log", base=2)
    ax.set_yscale("log")
    for x, name in ((L1_KB, "L1 128 KB"), (L2_KB, "L2 16 MB")):
        ax.axvline(x, ls="--", color=INK2, linewidth=1)
        ax.annotate(name, (x, ax.get_ylim()[1]), xytext=(4, -12), textcoords="offset points", fontsize=9, color=INK2)
    ticks = [16, 128, 1024, 8192, 16384, 65536, 262144]
    ax.set_xticks(ticks)
    ax.set_xticklabels([f"{t // 1024} MB" if t >= 1024 else f"{t} KB" for t in ticks])
    ax.yaxis.set_major_formatter(FuncFormatter(lambda v, _: pl(v, 0 if v >= 1 else 1)))
    last = rows[-1]
    end_label(ax, last["kb"], last["random_ns"], f"{pl(last['random_ns'], 0)} ns")
    end_label(ax, last["kb"], last["sequential_ns"], f"{pl(last['sequential_ns'], 1)} ns")
    ax.set_xlim(kb[0] / 1.5, kb[-1] * 3)
    ax.set_xlabel("rozmiar danych (skala logarytmiczna)")
    ax.set_ylabel("czas jednego odczytu [ns] (skala log.)")
    ax.set_title("Opóźnienie pamięci na tym komputerze (Apple M2, rdzeń P)", loc="left", fontsize=10)
    ax.legend(frameon=False, loc="upper center", bbox_to_anchor=(0.5, -0.16), ncol=1, fontsize=9)
    fig.tight_layout()
    save(fig, "7_opoznienie_pamieci.png")


# 8. Czas na komórkę a rozmiar siatki.
def plot_cells(rows):
    fig, axes = plt.subplots(1, 2, figsize=(10, 4.4))
    for ax, alg, color, unit in ((axes[0], "CA", THREADS, "ns na komórkę"), (axes[1], "MC", PROCESSES, "ns na komórkę i krok MCS")):
        s = [r for r in rows if r["alg"] == alg]
        ax.plot([r["grid_mb"] for r in s], [r["ns_per_cell_step"] for r in s], "o-", color=color)
        for r in (s[0], s[-1]):
            ax.annotate(f"{int(r['n'])}³", (r["grid_mb"], r["ns_per_cell_step"]), xytext=(0, 8),
                        textcoords="offset points", ha="center", fontsize=9, color=INK2)
        ax.set_xscale("log")
        ax.axvline(16.8, ls="--", color=INK2, linewidth=1)
        ax.set_ylim(0, max(r["ns_per_cell_step"] for r in s) * 1.2)
        ax.annotate("L2 16 MB", (16.8, ax.get_ylim()[1]), xytext=(4, -12), textcoords="offset points", fontsize=9, color=INK2)
        ax.xaxis.set_major_formatter(FuncFormatter(lambda v, _: pl(v, 0 if v >= 1 else 1)))
        ax.set_xlabel("rozmiar siatki [MB] (4 B na komórkę, skala log.)")
        ax.set_ylabel(unit)
        ax.set_title(f"{alg} sekwencyjnie – czas na komórkę", loc="left", fontsize=10)
    fig.text(0.01, -0.04, "CA czyta komórki po kolei (front, sąsiedzi obok w pamięci) – czas prawie nie zależy od rozmiaru. "
                          "MC losuje kolejność komórek – gdy siatka przestaje mieścić się w L2, każdy odczyt czeka na RAM.",
             fontsize=8, color=INK2)
    fig.tight_layout()
    save(fig, "8_czas_na_komorke.png")


# 9. MC na pasach (1 wątek) – rozmiar pasa a cache.
def plot_slabs(rows, cells):
    fig, ax = plt.subplots(figsize=(9, 4.4))
    xs = [r["slab_mb"] for r in rows]
    ys = [r["ns_per_cell_step"] for r in rows]
    ax.plot(xs, ys, "o-", color=PROCESSES, label="MC na pasach, 1 wątek (Lab 9)")
    for r in rows:
        k = int(r["slabs"])
        ax.annotate(f"{k} {'pasy' if k % 10 in (2, 3, 4) and k % 100 not in (12, 13, 14) else 'pasów'}", (r["slab_mb"], r["ns_per_cell_step"]), xytext=(0, 9),
                    textcoords="offset points", ha="center", fontsize=8, color=INK2)
    top = max(ys)
    if cells:
        seq = [r for r in cells if r["alg"] == "MC" and r["n"] == 200]
        if seq:
            ax.axhline(seq[0]["ns_per_cell_step"], ls=":", color=MUTED, linewidth=1.5,
                       label=f"bez pasów – Lab 8 ({pl(seq[0]['ns_per_cell_step'], 0)} ns)")
            top = max(top, seq[0]["ns_per_cell_step"])
    ax.set_xscale("log")
    ax.set_ylim(0, top * 1.2)
    ax.axvline(16.8, ls="--", color=INK2, linewidth=1)
    ax.annotate("L2 16 MB", (16.8, ax.get_ylim()[1]), xytext=(-56, -12), textcoords="offset points", fontsize=9, color=INK2)
    ax.xaxis.set_major_formatter(FuncFormatter(lambda v, _: pl(v, 0 if v >= 1 else 1)))
    ax.set_xlabel("rozmiar jednego pasa [MB] (skala log.)")
    ax.set_ylabel("ns na komórkę i krok MCS")
    ax.set_title("MC 200³ na 1 wątku – im mniejszy pas, tym lepiej mieści się w cache", loc="left", fontsize=10)
    ax.legend(frameon=False, loc="upper center", bbox_to_anchor=(0.5, -0.16), ncol=2, fontsize=9)
    fig.tight_layout()
    save(fig, "9_pasy_mc.png")


def main():
    os.makedirs(OUT, exist_ok=True)
    print("Wykresy:")
    strong, weak, memory = load("bench-perf-strong.csv"), load("bench-perf-weak.csv"), load("bench-perf-memory.csv")
    latency, cells, slabs = load("bench-perf-latency.csv"), load("bench-perf-cells.csv"), load("bench-perf-slabs.csv")
    if strong:
        plot_strong(strong)
    if weak:
        plot_weak(weak)
    if memory:
        plot_memory(memory)
    if latency:
        plot_latency(latency)
    if cells:
        plot_cells(cells)
    if slabs:
        plot_slabs(slabs, cells)


if __name__ == "__main__":
    main()
