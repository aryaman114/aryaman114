#!/usr/bin/env python3
"""Draw the four MGC entry setups as annotated candlestick charts.

Output: ../images/mgc_entry_setups.png  (illustrative, simulated candles)
Prices match the worked examples in the strategy README.
"""
import os
import random

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle
from matplotlib.ticker import FuncFormatter

# ---- palette (reference instance, light mode) --------------------------------
TEXT, TEXT2, GRID = "#191919", "#666666", "#e6e6e6"
UP, DOWN = "#008a17", "#ec4647"          # up = hollow green, down = filled red
ASIA, LONDON = "#257de0", "#f47230"
GOOD, BAD = "#0aac23", "#dc3c3d"          # target / stop
VWAP_C, MID_C, LEVEL_C = "#6a4ce2", "#666666", "#191919"
WINDOW = "#f2a600"

KEY_L, KEY_H = 4300.0, 4315.0
N_ASIA, N_LON, GAP = 8, 6, 2
MIDNIGHT_X = 6          # 00:00 ET candle (1-hour candles overnight)
RIGHT_PAD = 6.2        # room for the position labels


def waypoint_closes(points, n, rnd, noise=0.5):
    """n closes walking through the given waypoints with a little noise."""
    out = []
    for i in range(1, n + 1):
        t = i / n * (len(points) - 1)
        k = min(int(t), len(points) - 2)
        f = t - k
        out.append(points[k] + (points[k + 1] - points[k]) * f + rnd.uniform(-noise, noise))
    out[-1] = points[-1]
    return out


def overnight(ny_open, seed):
    rnd = random.Random(seed)
    candles, o = [], 4305.0
    asia = waypoint_closes([4305, 4307.5, 4302.5, 4300.8, 4304.5, 4309.0, 4306.0], N_ASIA, rnd)
    lon = waypoint_closes([4306.0, 4309.5, 4312.8, 4314.2, 4311.0, 4308.5, ny_open], N_LON, rnd)
    for c in asia + lon:
        h = max(o, c) + rnd.uniform(0.2, 1.0)
        l = min(o, c) - rnd.uniform(0.2, 1.0)
        candles.append([o, min(h, KEY_H - 0.3), max(l, KEY_L + 0.3), c])
        o = c
    # exact overnight extremes: Asia sets the key low, London sets the key high
    candles[3][2] = KEY_L
    candles[N_ASIA + 2][1] = KEY_H
    return candles


def draw_candles(ax, xs, candles, width=0.62):
    for x, (o, h, l, c) in zip(xs, candles):
        up = c >= o
        col = UP if up else DOWN
        ax.plot([x, x], [l, min(o, c)], color=col, lw=1.1, zorder=3, solid_capstyle="butt")
        ax.plot([x, x], [max(o, c), h], color=col, lw=1.1, zorder=3, solid_capstyle="butt")
        body = max(abs(c - o), 0.08)
        ax.add_patch(Rectangle((x - width / 2, min(o, c)), width, body,
                               facecolor="white" if up else DOWN, edgecolor=col, lw=1.1, zorder=4))


def callout(ax, x, y, num, dy):
    ax.annotate(str(num), xy=(x, y), xytext=(x, y + dy), ha="center", va="center",
                fontsize=10, fontweight="bold", color="white", zorder=8,
                bbox=dict(boxstyle="circle,pad=0.25", fc=TEXT, ec="none"),
                arrowprops=dict(arrowstyle="-", color=TEXT, lw=0.9, shrinkA=0, shrinkB=3))


def panel(ax, cfg):
    ny = cfg["ny"]
    on = overnight(ny[0][0], cfg["seed"])
    x_on = list(range(len(on)))
    x0 = len(on) + GAP
    x_ny = list(range(x0, x0 + len(ny)))
    xmax = x_ny[-1] + RIGHT_PAD
    xend = x_ny[-1] + 0.9

    lows = [c[2] for c in on + ny] + [cfg["stop"], cfg["target"]]
    highs = [c[1] for c in on + ny] + [cfg["stop"], cfg["target"]]
    ylo, yhi = min(lows) - 3.2, max(highs) + 4.2
    ax.set_xlim(-1, xmax)
    ax.set_ylim(ylo, yhi)

    # session boxes
    for start, n, col, name in ((0, N_ASIA, ASIA, "ASIA 18:00–02:00"),
                                (N_ASIA, N_LON, LONDON, "LONDON 02:00–08:00")):
        seg = on[start:start + n]
        top, bot = max(c[1] for c in seg), min(c[2] for c in seg)
        ax.add_patch(Rectangle((start - 0.45, bot), n - 0.1, top - bot, facecolor=col, alpha=0.10,
                               edgecolor=col, lw=1.0, zorder=1))
        ax.text(start - 0.3, top + 0.35, name, color=col, fontsize=8.5, fontweight="bold", va="bottom")

    # NY entry window shading + open line
    ax.axvspan(x0 - 0.5, xend, color=WINDOW, alpha=0.08, zorder=0)
    ax.axvline(x0 - 0.5, color=TEXT2, lw=0.9, ls=(0, (2, 2)), zorder=1)
    if cfg.get("window_label") == "bottom":
        ax.text(x0 - 0.3, ylo + 0.9, "NY entry window\n08:30–11:30 ET", color=TEXT2, fontsize=8.5, va="bottom")
    else:
        ax.text(x0 - 0.3, yhi - 0.3, "NY entry window\n08:30–11:30 ET", color=TEXT2, fontsize=8.5, va="top")

    # key level
    lvl = cfg["level"]
    ax.axhline(lvl, xmax=(xend + 1) / (xmax + 1), color=LEVEL_C, lw=1.6, ls=(0, (6, 3)), zorder=2)
    above = lvl == KEY_H
    ax.text(-0.6, lvl + (0.35 if above else -0.35), cfg["level_name"], color=TEXT, fontsize=9,
            fontweight="bold", ha="left", va="bottom" if above else "top", zorder=6)

    # bias reference: midnight open (Setup A) or VWAP (Setup B), labelled in the right margin
    lx = xend + 0.35
    if "midnight" in cfg:
        m = cfg["midnight"]
        ax.plot([MIDNIGHT_X - 0.4, xend], [m, m], color=MID_C, lw=1.1, ls=(0, (1, 2)), zorder=2)
        ax.text(lx, m, "Midnight open", color=TEXT2, fontsize=8.5, va="center")
    if "vwap" in cfg:
        v0, v1 = cfg["vwap"]
        ax.plot([0, xend], [v0, v1], color=VWAP_C, lw=1.6, zorder=2)
        ax.text(lx, v1, "VWAP", color=VWAP_C, fontsize=8.5, va="center", fontweight="bold")

    draw_candles(ax, x_on, on)
    draw_candles(ax, x_ny, ny)

    # long/short position tool from the entry candle
    e_i = cfg["entry_i"]
    xe = x_ny[e_i]
    entry, stop, tgt = ny[e_i][3], cfg["stop"], cfg["target"]
    ax.add_patch(Rectangle((xe, min(entry, tgt)), xend - xe, abs(tgt - entry), facecolor=GOOD, alpha=0.13, lw=0, zorder=1))
    ax.add_patch(Rectangle((xe, min(entry, stop)), xend - xe, abs(stop - entry), facecolor=BAD, alpha=0.13, lw=0, zorder=1))
    ax.plot([xe, xend], [tgt, tgt], color=GOOD, lw=1.8, zorder=5)
    ax.plot([xe, xend], [stop, stop], color=BAD, lw=1.8, zorder=5)
    ax.plot([xe, xend], [entry, entry], color=TEXT, lw=1.0, zorder=5)
    risk, qty = abs(entry - stop), cfg["qty"]
    ax.text(lx, tgt, f"Target 2R {tgt:,.1f}\n+${2 * risk * 10 * qty:,.0f}", fontsize=8.5, color=TEXT, va="center")
    ax.text(lx, entry, f"Entry {entry:,.1f}\n{qty} MGC", fontsize=8.5, color=TEXT, va="center", fontweight="bold")
    ax.text(lx, stop, f"Stop {stop:,.1f}\n−${risk * 10 * qty:,.0f}", fontsize=8.5, color=TEXT, va="center")

    for idx, label, at, dx, dy in cfg["callouts"]:
        c = ny[idx]
        y = c[2] if at == "low" else c[1]
        ax.annotate(label, xy=(x_ny[idx], y), xytext=(dx, dy), textcoords="offset points",
                    ha="center", va="center", fontsize=9.5, fontweight="bold", color="white", zorder=9,
                    bbox=dict(boxstyle="round,pad=0.3", fc=TEXT, ec="none"),
                    arrowprops=dict(arrowstyle="-|>", color=TEXT, lw=1.0, mutation_scale=9, shrinkA=0, shrinkB=2))

    # rules, under the chart
    ax.text(0.0, -0.085, cfg["steps"], transform=ax.transAxes, fontsize=9, color=TEXT, va="top", ha="left",
            linespacing=1.5)

    # axes
    ax.set_title(cfg["title"], loc="left", fontsize=12.5, fontweight="bold", color=TEXT, pad=8)
    ax.yaxis.set_major_formatter(FuncFormatter(lambda v, _: f"{v:,.0f}"))
    ax.tick_params(axis="both", colors=TEXT2, labelsize=8.5, length=0)
    ticks = [0, MIDNIGHT_X, N_ASIA, x0, x0 + 6]
    ax.set_xticks(ticks)
    ax.set_xticklabels(["18:00", "00:00", "02:00", "08:30", "09:00"])
    ax.grid(axis="y", color=GRID, lw=0.8, zorder=0)
    for side in ("top", "left", "right"):
        ax.spines[side].set_visible(False)
    ax.spines["bottom"].set_color(GRID)
    ax.text(N_ASIA + N_LON + GAP / 2 - 0.5, ylo + 0.15, "//", ha="center", va="bottom", color=TEXT2, fontsize=10)


def C(o, h, l, c):
    return [o, h, l, c]


SETUPS = [
    dict(  # Setup A BUY (README example)
        title="SETUP A · BUY  —  Sweep & Reclaim of the key LOW",
        side="BUY", seed=3, level=KEY_L, level_name="KEY LOW 4,300.0", level_label_above=True,
        midnight=4310.5,
        ny=[C(4305.0, 4305.5, 4302.0, 4302.6), C(4302.6, 4303.0, 4299.2, 4299.8), C(4299.8, 4301.8, 4299.0, 4301.5),
            C(4301.5, 4303.4, 4300.8, 4303.0), C(4303.0, 4304.6, 4302.4, 4304.2), C(4304.2, 4304.8, 4303.0, 4303.6),
            C(4303.6, 4305.9, 4303.3, 4305.6), C(4305.6, 4307.8, 4305.2, 4307.4), C(4307.4, 4308.2, 4306.5, 4306.9),
            C(4306.9, 4307.3, 4305.8, 4306.2)],
        entry_i=2, hit_i=7, stop=4298.5, target=4307.5, qty=6,
        callouts=[(1, "1", "low", -22, -26), (2, "2  BUY", "low", 14, -46)],
        steps="① Price trades ≥ $0.50 BELOW the key low (sweep)\n"
              "② Within 3 candles a candle CLOSES back above it, below the midnight open → BUY at the close\n"
              "Stop: sweep low − $0.50   ·   Target: 2R   ·   Size: $200 ÷ ($3.00 × 10) = 6"),
    dict(  # Setup A SELL (mirror)
        title="SETUP A · SELL  —  Sweep & Reclaim of the key HIGH",
        side="SELL", seed=5, window_label="bottom", level=KEY_H, level_name="KEY HIGH 4,315.0", level_label_above=False,
        midnight=4305.0,
        ny=[C(4311.0, 4313.6, 4310.6, 4313.2), C(4313.2, 4315.8, 4312.9, 4315.3), C(4315.3, 4316.0, 4312.9, 4313.4),
            C(4313.4, 4313.8, 4311.6, 4312.0), C(4312.0, 4312.5, 4310.5, 4310.8), C(4310.8, 4311.9, 4310.4, 4311.5),
            C(4311.5, 4311.7, 4309.1, 4309.4), C(4309.4, 4309.6, 4306.8, 4307.0), C(4307.0, 4308.1, 4306.6, 4307.8),
            C(4307.8, 4308.6, 4307.4, 4308.3)],
        entry_i=2, hit_i=7, stop=4316.5, target=4307.2, qty=6,
        callouts=[(1, "1", "high", -22, 26), (2, "2  SELL", "high", 14, 46)],
        steps="① Price trades ≥ $0.50 ABOVE the key high (sweep)\n"
              "② Within 3 candles a candle CLOSES back below it, above the midnight open → SELL at the close\n"
              "Stop: sweep high + $0.50   ·   Target: 2R   ·   Size: $200 ÷ ($3.10 × 10) = 6"),
    dict(  # Setup B BUY
        title="SETUP B · BUY  —  Break & Retest of the key HIGH",
        side="BUY", seed=8, level=KEY_H, level_name="KEY HIGH 4,315.0", level_label_above=False,
        vwap=(4305.5, 4311.0),
        ny=[C(4312.5, 4314.2, 4312.1, 4313.8), C(4313.8, 4318.2, 4313.6, 4317.9), C(4317.9, 4319.0, 4317.0, 4317.4),
            C(4317.4, 4317.7, 4315.9, 4316.2), C(4316.2, 4317.6, 4315.4, 4317.3), C(4317.3, 4318.8, 4317.0, 4318.6),
            C(4318.6, 4320.2, 4318.3, 4319.9), C(4319.9, 4320.3, 4318.9, 4319.2), C(4319.2, 4321.2, 4319.0, 4321.0),
            C(4321.0, 4322.5, 4320.6, 4322.2), C(4322.2, 4322.6, 4321.1, 4321.5)],
        entry_i=4, hit_i=9, stop=4314.9, target=4322.1, qty=8,
        callouts=[(1, "1", "high", -22, 22), (3, "2", "low", -22, -30), (4, "3  BUY", "low", 16, -50)],
        steps="① Strong candle CLOSES ≥ $0.50 above the key high (body ≥ 50%)\n"
              "② Price pulls back to within $1 of the level (within 12 candles)\n"
              "③ GREEN candle closes back above the level, above VWAP → BUY\n"
              "Stop: retest low − $0.50   ·   Target: 2R   ·   Size: $200 ÷ ($2.40 × 10) = 8"),
    dict(  # Setup B SELL (README example)
        title="SETUP B · SELL  —  Break & Retest of the key LOW",
        side="SELL", seed=11, level=KEY_L, level_name="KEY LOW 4,300.0", level_label_above=True,
        vwap=(4308.0, 4304.0),
        ny=[C(4301.0, 4301.2, 4296.0, 4296.5), C(4296.5, 4299.5, 4295.5, 4299.2), C(4299.2, 4300.6, 4298.1, 4298.4),
            C(4298.4, 4298.7, 4296.6, 4297.0), C(4297.0, 4297.4, 4295.4, 4295.8), C(4295.8, 4296.9, 4295.5, 4296.4),
            C(4296.4, 4296.6, 4293.9, 4294.1), C(4294.1, 4294.4, 4292.7, 4293.1), C(4293.1, 4294.2, 4292.9, 4293.9),
            C(4293.9, 4294.5, 4293.2, 4294.2)],
        entry_i=2, hit_i=7, stop=4301.1, target=4293.0, qty=7,
        callouts=[(0, "1", "low", -22, -22), (1, "2", "high", -22, 30), (2, "3  SELL", "high", 16, 50)],
        steps="① Strong candle CLOSES ≥ $0.50 below the key low (body ≥ 50%)\n"
              "② Price rallies back to within $1 of the level (within 12 candles)\n"
              "③ RED candle closes back below the level, below VWAP → SELL\n"
              "Stop: retest high + $0.50   ·   Target: 2R   ·   Size: $200 ÷ ($2.70 × 10) = 7"),
]


def main():
    plt.rcParams["font.family"] = "DejaVu Sans"
    fig, axes = plt.subplots(2, 2, figsize=(18, 14), facecolor="white")
    for ax, cfg in zip(axes.flat, SETUPS):
        panel(ax, cfg)
    fig.suptitle("MGC Session Liquidity Strategy — the 4 entries (5-minute chart, New York time)",
                 x=0.01, ha="left", fontsize=16, fontweight="bold", color=TEXT, y=0.982)
    fig.text(0.01, 0.948,
             "ILLUSTRATIVE, SIMULATED CANDLES — not real market data. Overnight shown as 1-hour candles; "
             "NY candles are 5-minute. Hollow candle = up, filled = down. Green zone = reward, red zone = risk. "
             "Sizes at $200 risk per trade.",
             fontsize=9.5, color=TEXT2, ha="left")
    fig.subplots_adjust(left=0.045, right=0.99, top=0.905, bottom=0.09, wspace=0.14, hspace=0.42)
    out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "images", "mgc_entry_setups.png")
    os.makedirs(os.path.dirname(out), exist_ok=True)
    fig.savefig(out, dpi=150)
    print(os.path.normpath(out))


if __name__ == "__main__":
    main()
