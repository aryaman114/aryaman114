"""Draws the ICT strategy infographic (strategy.png).

Prices are synthetic and only illustrate the rules; they are not real XAUUSD data.
Run: python3 make_strategy_image.py
"""
import numpy as np
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle, FancyBboxPatch

BG, PANEL, GRID = "#0f1420", "#151b2b", "#232b40"
TEXT, MUTED = "#e8ecf4", "#8b95ad"
UP, DOWN = "#26a69a", "#ef5350"
GOLD, BLUE, ORANGE = "#f5c542", "#4f8cff", "#ff9f43"

plt.rcParams.update({"text.parse_math": False, "font.family": "DejaVu Sans", "text.color": TEXT,
                     "xtick.color": MUTED, "ytick.color": MUTED})


def path_from_pivots(pivots, bars_per_leg, rng, noise):
    pts = []
    for (a, b), n in zip(zip(pivots[:-1], pivots[1:]), bars_per_leg):
        pts.extend(np.linspace(a, b, n + 1)[1:])
    pts = np.array(pts)
    return pts + rng.normal(0, noise, len(pts))


def ohlc(closes, rng, wick):
    o = np.r_[closes[0] - (closes[1] - closes[0]), closes[:-1]]
    h = np.maximum(o, closes) + rng.uniform(0.15, 1, len(closes)) * wick
    l = np.minimum(o, closes) - rng.uniform(0.15, 1, len(closes)) * wick
    return o, h, l, closes.copy()


def candles(ax, o, h, l, c, w=0.6):
    for i in range(len(c)):
        col = UP if c[i] >= o[i] else DOWN
        ax.plot([i, i], [l[i], h[i]], color=col, lw=1, zorder=3)
        ax.add_patch(Rectangle((i - w / 2, min(o[i], c[i])), w, max(abs(c[i] - o[i]), 0.04),
                               color=col, zorder=4))


def style(ax, title, subtitle):
    ax.set_facecolor(PANEL)
    for s in ax.spines.values():
        s.set_visible(False)
    ax.grid(color=GRID, lw=0.6)
    ax.set_xticks([])
    ax.tick_params(labelsize=8)
    ax.set_title(title, loc="left", fontsize=14, fontweight="bold", pad=22, color=TEXT)
    ax.text(0, 1.02, subtitle, transform=ax.transAxes, fontsize=9.5, color=MUTED)


def label(ax, x, y, text, color, va="center", ha="left", size=8.5):
    ax.text(x, y, text, color=color, fontsize=size, fontweight="bold", va=va, ha=ha, zorder=7)


# ----------------------------------------------------------------- H4 structure
def h4_panel(ax, d, seed):
    rng = np.random.default_rng(seed)
    piv = [2300 + d * p for p in [0, 60, 30, 100, 65, 140, 92]]
    legs = [9, 6, 10, 6, 10, 7]
    c = path_from_pivots(piv, legs, rng, 2.5)
    o, h, l, c = ohlc(c, rng, 4)
    candles(ax, o, h, l, c, w=0.55)
    idx = np.cumsum(legs) - 1
    n = len(c)

    names = ["HH", "HL", "HH", "HL", "HH"] if d > 0 else ["LL", "LH", "LL", "LH", "LL"]
    for k, i in enumerate(idx[:-1]):
        top = (k % 2 == 0) == (d > 0)
        y = (h[i] + 3) if top else (l[i] - 3)
        label(ax, i, y, names[k], MUTED, va="bottom" if top else "top", ha="center")

    for prev in (idx[0], idx[2]):
        lvl = h[prev] if d > 0 else l[prev]
        brk = next(i for i in range(prev + 1, n) if (c[i] > lvl if d > 0 else c[i] < lvl))
        ax.plot([prev, brk], [lvl, lvl], color=GOLD, lw=1.4, ls="--", zorder=5)
        label(ax, (prev + brk) / 2, lvl + d * 2, "BOS", GOLD, va="bottom" if d > 0 else "top", ha="center")

    a, b = idx[3], idx[4]
    lo = l[a] if d > 0 else l[b]
    hi = h[b] if d > 0 else h[a]
    eq = (lo + hi) / 2
    x0, x1 = a, n + 6
    ax.add_patch(Rectangle((x0, eq), x1 - x0, hi - eq, color=DOWN, alpha=0.10, zorder=1))
    ax.add_patch(Rectangle((x0, lo), x1 - x0, eq - lo, color=UP, alpha=0.10, zorder=1))
    ax.plot([x0, x1], [eq, eq], color=TEXT, lw=1, ls=":", zorder=5)
    label(ax, x1 + 0.5, eq, "EQ 50%", TEXT)
    label(ax, x1 + 0.5, (hi + eq) / 2, "PREMIUM" + ("\nsell zone" if d < 0 else ""), DOWN)
    label(ax, x1 + 0.5, (lo + eq) / 2, "DISCOUNT" + ("\nbuy zone" if d > 0 else ""), UP)
    ax.set_xlim(-1, x1 + 12)

    if d > 0:
        style(ax, "4H BIAS → BULLISH: BUYS ONLY",
              "Last break of structure is UP (close above swing high)  ·  buy only in DISCOUNT (< 50% of range)")
    else:
        style(ax, "4H BIAS → BEARISH: SELLS ONLY",
              "Last break of structure is DOWN (close below swing low)  ·  sell only in PREMIUM (> 50% of range)")


# ----------------------------------------------------------------- M5 model
def m5_panel(ax, d, seed):
    rng = np.random.default_rng(seed)
    piv = [2400 + d * p for p in [12, 3, 9, 1.5, 7.5, -2.0, 11.5, 8.2, 20]]
    legs = [6, 5, 4, 5, 4, 3, 3, 3, 9]
    c = path_from_pivots(piv, legs, rng, 0.25)
    o, h, l, c = ohlc(c, rng, 0.6)
    idx = np.cumsum(legs) - 1
    liq_i, mss_i, sw_i = idx[2], idx[3], idx[4]
    if d > 0:
        l[liq_i - 1] = l[liq_i] + 0.4
        l[liq_i + 1] = l[liq_i] + 0.3
        l[sw_i] = min(o[sw_i], c[sw_i]) - 0.8
    else:
        h[liq_i - 1] = h[liq_i] - 0.4
        h[liq_i + 1] = h[liq_i] - 0.3
        h[sw_i] = max(o[sw_i], c[sw_i]) + 0.8

    for i in range(sw_i + 1, idx[5] + 1):           # displacement candles: full bodies
        o[i] = c[i - 1]
        h[i] = max(o[i], c[i]) + 0.15
        l[i] = min(o[i], c[i]) - 0.15
    level = h[mss_i] if d > 0 else l[mss_i]
    mss_bar = next(i for i in range(sw_i + 1, len(c)) if (c[i] > level if d > 0 else c[i] < level))

    f = None
    for i in range(mss_bar, sw_i + 1, -1):
        gap = (l[i] - h[i - 2]) if d > 0 else (l[i - 2] - h[i])
        if gap > 0.3:
            f = i
            break
    top = l[f] if d > 0 else l[f - 2]
    bot = h[f - 2] if d > 0 else h[f]
    entry = (top + bot) / 2
    sl = (l[sw_i] - 0.4) if d > 0 else (h[sw_i] + 0.4)
    R = abs(entry - sl)
    tp = entry + d * 2 * R

    fill = idx[6]
    if d > 0:
        l[fill] = min(l[fill], entry - 0.2)
    else:
        h[fill] = max(h[fill], entry + 0.2)
    end = next((i for i in range(fill + 1, len(c)) if (h[i] >= tp if d > 0 else l[i] <= tp)), len(c) - 1) + 2
    o, h, l, c = o[:end], h[:end], l[:end], c[:end]
    candles(ax, o, h, l, c)
    xe = end + 1

    liq = l[liq_i] if d > 0 else h[liq_i]
    ax.plot([liq_i, sw_i + 1], [liq, liq], color=ORANGE, lw=1.4, ls="--", zorder=5)
    label(ax, liq_i - 0.5, liq - d * 0.5, "SELL-SIDE LIQUIDITY\n(old swing low)" if d > 0
          else "BUY-SIDE LIQUIDITY\n(old swing high)", ORANGE, va="top" if d > 0 else "bottom", ha="right")
    sw_y = l[sw_i] if d > 0 else h[sw_i]
    ax.annotate("1. SWEEP", xy=(sw_i, sw_y), xytext=(sw_i - 4, sw_y - d * 2.2), color=ORANGE,
                fontsize=9, fontweight="bold", arrowprops=dict(arrowstyle="-|>", color=ORANGE, lw=1.3), zorder=7)

    ax.plot([mss_i, mss_bar], [level, level], color=GOLD, lw=1.6, ls="--", zorder=5)
    label(ax, mss_i - 0.5, level + d * 0.5, "2. MSS\n(close through\nswing " + ("high)" if d > 0 else "low)"),
          GOLD, va="bottom" if d > 0 else "top", ha="right")
    dmid = sw_i + 2
    ax.annotate("DISPLACEMENT\n(strong-bodied candles)", xy=(dmid + 0.3, (o[dmid] + c[dmid]) / 2),
                xytext=(dmid + 2.5, sl - d * 1.6), color=MUTED, fontsize=8.5, fontweight="bold",
                va="center", arrowprops=dict(arrowstyle="-|>", color=MUTED, lw=1.2), zorder=7)

    ax.add_patch(Rectangle((f - 2, bot), xe - (f - 2), top - bot, color=BLUE, alpha=0.25, zorder=2))
    far = bot if d > 0 else top
    label(ax, xe + 0.4, far, "3. FVG (3-candle gap)", BLUE)

    x0 = mss_bar + 1
    for lvl, col, txt, ls in [(tp, UP, "TP 2R  ·  REWARD +$100", "--"),
                              (entry + d * R, GOLD, "+1R (+$50): close 50%, SL → BE", "--"),
                              (entry, TEXT, "4. LIMIT ENTRY at FVG 50% (CE)", "-"),
                              (sl, DOWN, "SL beyond sweep  ·  RISK −$50 (1R)", "--")]:
        ax.plot([x0, xe], [lvl, lvl], color=col, lw=1.4, ls=ls, zorder=5)
        label(ax, xe + 0.4, lvl, txt, col)
    ax.add_patch(Rectangle((x0, min(entry, tp)), xe - x0, abs(tp - entry), color=UP, alpha=0.14, zorder=1))
    ax.add_patch(Rectangle((x0, min(entry, sl)), xe - x0, abs(entry - sl), color=DOWN, alpha=0.18, zorder=1))
    ax.set_xlim(-1, xe + 19)
    ys = np.r_[h, l, tp, sl, sl - d * 1.6, sw_y - d * 2.8]
    ax.set_ylim(ys.min() - 1.2, ys.max() + 1.2)

    if d > 0:
        style(ax, "5M ENTRY → BUY MODEL",
              "Sweep sell-side liquidity  →  bullish MSS with displacement  →  buy limit in the FVG")
    else:
        style(ax, "5M ENTRY → SELL MODEL",
              "Sweep buy-side liquidity  →  bearish MSS with displacement  →  sell limit in the FVG")


# ----------------------------------------------------------------- layout
fig = plt.figure(figsize=(18, 13.5), facecolor=BG)
gs = fig.add_gridspec(3, 2, height_ratios=[1, 1.25, 0.44], hspace=0.30, wspace=0.14,
                      left=0.04, right=0.98, top=0.86, bottom=0.03)

fig.text(0.04, 0.955, "XAUUSD ICT Algo: 4H Structure Bias + 5M Sweep → MSS → FVG", fontsize=25,
         fontweight="bold", color=GOLD)
fig.text(0.04, 0.928, "No moving averages. Trades only the Asia and New York kill zones. Same rules mirrored "
         "for buys and sells.   (Illustrative synthetic prices, not real data; $ amounts assume a $10,000 account.)", fontsize=12, color=MUTED)

h4_panel(fig.add_subplot(gs[0, 0]), +1, seed=4)
h4_panel(fig.add_subplot(gs[0, 1]), -1, seed=9)
m5_panel(fig.add_subplot(gs[1, 0]), +1, seed=2)
m5_panel(fig.add_subplot(gs[1, 1]), -1, seed=6)

cards = [
    ("KILL ZONES (NY TIME)", "Asia      20:00 – 00:00\nNew York 07:00 – 10:00\nNo trades outside them\n"
                             "Unfilled order cancelled at end"),
    ("NO TRADE WHEN", "4H structure unclear\nEntry in wrong half of range\nHigh-impact USD news ±30 min\n"
                      "Spread > $0.50"),
    ("RISK : REWARD = 1 : 2", "Risk 0.5% ($50 on $10k)\nReward 2R = $100\nFull win +1.5R (half at 1R)\nProfitable above ≈40% wins"),
    ("ACCOUNT LIMITS", "Max 2 trades / day\nDaily stop −2%\nWeekly stop −4%\nFlat Friday 15:00 NY"),
    ("REALISTIC GOAL", "Win rate ≈ 40–50%\n≈ 2–6 trades / week\nGood week ≈ +1% to +3%\nLosing weeks will happen"),
]
gcard = gs[2, :].subgridspec(1, len(cards), wspace=0.06)
for i, (head, body) in enumerate(cards):
    ax = fig.add_subplot(gcard[0, i])
    ax.axis("off")
    ax.add_patch(FancyBboxPatch((0, 0), 1, 1, boxstyle="round,pad=0.0,rounding_size=0.06",
                                transform=ax.transAxes, facecolor=PANEL, edgecolor=GRID, lw=1.2))
    ax.text(0.07, 0.85, head, transform=ax.transAxes, fontsize=12, fontweight="bold", color=GOLD)
    ax.text(0.07, 0.71, body, transform=ax.transAxes, fontsize=10.5, color=TEXT, va="top", linespacing=1.6)

fig.savefig("strategy.png", dpi=120, facecolor=BG)
print("saved strategy.png")
