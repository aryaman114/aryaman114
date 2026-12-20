"""Draw the scripted test day from the strategy's own drawing calls (tests/TestRunner.cs --dump).

Usage: python3 draw_chart.py chart.json out.png
Close to what NinjaTrader shows, but not a NinjaTrader screenshot.
"""
import json
import sys

import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle

COLOURS = {
    "White": "#e6e6e6", "Gray": "#8a8a8a", "Orange": "#ff9f1a", "DodgerBlue": "#1e90ff", "Aqua": "#00e5ff",
    "Gold": "#ffd700", "Red": "#ff4040", "LimeGreen": "#32cd32", "Crimson": "#dc143c", "HotPink": "#ff69b4",
    "DimGray": "#8f8f8f", "Goldenrod": "#daa520", "SlateGray": "#8090a0", "CornflowerBlue": "#6495ed",
}


def col(name):
    return COLOURS.get(name, "#cccccc")


def main(src, out):
    data = json.load(open(src))
    bars = data["bars"]
    first, last = bars[0][0], bars[-1][0]
    lo = min(b[4] for b in bars)
    hi = max(b[3] for b in bars)

    fig, ax = plt.subplots(figsize=(15, 8), dpi=110)
    fig.patch.set_facecolor("#141414")
    ax.set_facecolor("#141414")
    for b in bars:
        x, _, o, h, l, c = b
        up = c >= o
        colour = "#26a69a" if up else "#ef5350"
        ax.plot([x, x], [l, h], color=colour, linewidth=0.8)
        ax.add_patch(Rectangle((x - 0.35, min(o, c)), 0.7, max(abs(c - o), 0.05), color=colour))

    def clip(b):
        return max(first, min(last, b))

    for d in data["draw"]:
        k, t = d["kind"], d["tag"]
        c = col(d["brush"])
        if k.startswith("Line"):
            style = "--" if k.endswith("Dash") else ":" if k.endswith("Dot") else "-"
            ax.plot([clip(d["b1"]), clip(d["b2"])], [d["y1"], d["y2"]], color=c, linestyle=style, linewidth=1)
        elif k == "Rectangle":
            x1, x2 = clip(d["b1"]), clip(d["b2"])
            alpha = 0.2 if t.endswith("box") else 0.22
            ax.add_patch(Rectangle((x1, min(d["y1"], d["y2"])), max(x2 - x1, 0.5), abs(d["y1"] - d["y2"]), color=c, alpha=alpha, linewidth=0))
        elif k == "VLine":
            ax.axvline(clip(d["b1"]), color=c, linestyle="--", linewidth=1)
        elif k in ("TriUp", "TriDown"):
            ax.plot(clip(d["b1"]), d["y1"] + (-1.2 if k == "TriUp" else 1.2), marker="^" if k == "TriUp" else "v", color=c, markersize=9)

    # matplotlib has no colour emoji: draw the note emoji as plain symbols
    emoji = {"\U0001F53A": "\u25B2", "\U0001F53B": "\u25BC", "\U0001F3AF": "\u25CE", "\u2705": "\u2714", "\u274C": "\u2716", "\u23F9": "\u25A0"}
    for d in data["draw"]:
        if d["kind"] != "Text" or not d["text"]:
            continue
        for e, rep in emoji.items():
            d["text"] = d["text"].replace(e, rep)
        c = col(d["brush"])
        x = clip(d["b1"])
        y = d["y1"]
        off = d["y2"]
        boxed = d["tag"].endswith(("swT", "mssT", "fvgT", "pfT", "w0", "w1", "fl")) or "_n_" in d["tag"]
        if d["tag"].endswith(("w0", "w1", "fl")):
            y = hi + 3
        txt_c = "#e6e6e6" if boxed else c
        ax.annotate(d["text"], (x, y), xytext=(2, 3 + (off if boxed and abs(off) > 5 else 0) * (0.85 if "_n_" in d["tag"] else 0.4)), textcoords="offset points",
                    color=txt_c, fontsize=7.5, va="bottom",
                    bbox=dict(boxstyle="square,pad=0.2", fc=c, alpha=0.35, lw=0) if boxed else None)

    labels = {b[0]: b[1] for b in bars}
    ticks = [b[0] for b in bars if b[1].endswith((":00", ":15", ":30", ":45"))]
    ax.set_xticks(ticks)
    ax.set_xticklabels([labels[x] for x in ticks], color="#bbbbbb", fontsize=8)
    ax.tick_params(axis="y", colors="#bbbbbb", labelsize=8)
    for s in ax.spines.values():
        s.set_color("#444444")
    ax.set_xlim(first - 1, last + 6)
    ax.set_ylim(lo - 12, hi + 12)
    ax.grid(color="#222222", linewidth=0.5)
    ax.set_title("IctOpeningRangeStrategy - scripted MNQ sell day (made-up prices), New York time",
                 color="#dddddd", fontsize=10, loc="left")
    fig.tight_layout()
    fig.savefig(out, facecolor=fig.get_facecolor())


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
