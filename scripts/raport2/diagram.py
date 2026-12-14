import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle, FancyArrowPatch

INK, INK2 = "#1A2128", "#5B6672"
BLUE, ORANGE, GREEN, GREY = "#2A78D6", "#EB6834", "#1BAA7E", "#C9CED4"
plt.rcParams.update({"font.family": "DejaVu Sans", "font.size": 11})

fig, axes = plt.subplots(1, 3, figsize=(10, 3.9), gridspec_kw={"width_ratios": [1, 1, 1.45]})
for ax in axes:
    ax.set_xlim(0, 10); ax.set_ylim(-0.6, 11.4); ax.axis("off")

def slab_column(ax, colors, labels, hatches=None, x=1.9, w=7.4, y0=1.0, h=1.25):
    for k, c in enumerate(colors):
        y = y0 + k * h
        ax.add_patch(Rectangle((x, y), w, h, facecolor=c, edgecolor="white", linewidth=1.5,
                               hatch=None if hatches is None else hatches[k]))
        ax.text(x + w / 2, y + h / 2, labels[k], ha="center", va="center", color="white", fontsize=10, weight="bold")
    return y0 + len(colors) * h

# a) CA – wątki
top = slab_column(axes[0], [BLUE, ORANGE, GREEN, "#8A5CD0"] * 1 + [BLUE, ORANGE, GREEN, "#8A5CD0"][:0],
                  [f"pas {k} – wątek {k}" for k in range(4)], y0=2.4, h=1.9)
axes[0].annotate("", xy=(1.3, 10.0), xytext=(1.3, 2.4), arrowprops=dict(arrowstyle="->", color=INK2))
axes[0].text(0.8, 6.2, "oś Z (w 2D – Y)", rotation=90, ha="center", va="center", color=INK2, fontsize=8)
axes[0].set_title("a) CA, wątki (Lab 9)", loc="left", fontsize=10, color=INK)
axes[0].text(5.4, 0.9, "jedna wspólna siatka; krok:\nA równolegle, B losowanie\nremisów po kolei, C równolegle",
             ha="center", va="center", fontsize=9.5, color=INK2)

# b) MC – pasy parzyste/nieparzyste
cols = [BLUE if k % 2 == 0 else ORANGE for k in range(8)]
labs = [f"pas {k} – faza {'1' if k % 2 == 0 else '2'}" for k in range(8)]
slab_column(axes[1], cols, labs, y0=2.4, h=0.95)
axes[1].set_title("b) MC, wątki (Lab 9)", loc="left", fontsize=10, color=INK)
axes[1].text(5.4, 0.9, "faza 1: pasy parzyste razem,\nbariera, faza 2: nieparzyste\n(pasy jednej fazy się nie stykają)",
             ha="center", va="center", fontsize=9.5, color=INK2)

# c) procesy z warstwami nadmiarowymi
ax = axes[2]
ax.set_title("c) procesy (Lab 10–11)", loc="left", fontsize=10, color=INK)
px, pw = 0.9, 4.6
procs = [(0.6, "proces 0", BLUE), (4.2, "proces 1", ORANGE), (7.8, "proces 2", GREEN)]
for y, name, c in procs:
    ax.add_patch(Rectangle((px, y), pw, 0.45, facecolor="white", edgecolor=c, hatch="////", linewidth=1))
    ax.add_patch(Rectangle((px, y + 0.45), pw, 1.9, facecolor=c, edgecolor="white"))
    ax.add_patch(Rectangle((px, y + 2.35), pw, 0.45, facecolor="white", edgecolor=c, hatch="////", linewidth=1))
    ax.text(px + pw / 2, y + 1.4, f"{name}\nwłasne warstwy", ha="center", va="center", color="white", fontsize=9.5, weight="bold")
    ax.add_patch(Rectangle((px - 0.15, y - 0.12), pw + 0.3, 3.04, fill=False, edgecolor=INK2, linewidth=0.8, linestyle=(0, (3, 2))))
# strzałki wymiany: ostatnia własna warstwa → dolna nadmiarowa procesu wyżej i odwrotnie
for (y1, _, c1), (y2, _, c2) in zip(procs, procs[1:]):
    ax.add_patch(FancyArrowPatch((px + pw + 0.1, y1 + 2.2), (px + pw + 0.1, y2 + 0.22), connectionstyle="arc3,rad=-0.5",
                                 arrowstyle="-|>", mutation_scale=9, color=c1, linewidth=1.2))
    ax.add_patch(FancyArrowPatch((px - 0.1, y2 + 0.6), (px - 0.1, y1 + 2.58), connectionstyle="arc3,rad=-0.5",
                                 arrowstyle="-|>", mutation_scale=9, color=c2, linewidth=1.2))
ax.add_patch(Rectangle((6.3, 9.7), 0.5, 0.3, facecolor="white", edgecolor=INK2, hatch="////"))
ax.text(6.95, 9.85, "warstwa nadmiarowa\n(kopia warstwy\nsąsiada)", va="center", fontsize=9.5, color=INK2)
ax.text(6.3, 7.3, "po każdym kroku proces\nwysyła swoją pierwszą\ni ostatnią warstwę\nsąsiadom (TCP)", va="center", fontsize=9.5, color=INK2)
ax.text(6.3, 4.3, "brzegi periodyczne:\nproces 0 i ostatni też\nsą sąsiadami (pierścień)", va="center", fontsize=9.5, color=INK2)
ax.text(6.3, 1.5, "każdy proces ma tylko\nswój pas + 2 warstwy", va="center", fontsize=9.5, color=INK2)

fig.tight_layout()
fig.savefig(__import__("sys").argv[1], dpi=200, facecolor="white")
