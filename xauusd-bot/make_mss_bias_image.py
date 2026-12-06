"""Draws mss_bias.png: how the intraday bias is decided by a 15M market structure shift (MSS),
and how the 5M entry is then taken in that direction.

Candles are a hand-made illustration, not real XAUUSD data.
Run: python3 make_mss_bias_image.py
"""
import random
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle, FancyBboxPatch

BG, PANEL, GRID = "#0f1420", "#151b2b", "#232b40"
TEXT, MUTED = "#e8ecf4", "#8b95ad"
UP, DOWN = "#26a69a", "#ef5350"
GOLD, BLUE, ORANGE = "#f5c542", "#4f8cff", "#ff9f43"
plt.rcParams.update({"text.parse_math": False, "font.family": "DejaVu Sans", "text.color": TEXT,
                     "xtick.color": MUTED, "ytick.color": MUTED})
random.seed(7)

# ---------------------------------------------------------------- 15M candles from swing waypoints
# (price, label) ; bearish structure LH / LL, then a rally that closes above the last LH = MSS
WAY = [(2413.0, None), (2405.0, "LL"), (2409.5, "LH"), (2401.5, "LL"), (2406.0, "LH"),
       (2398.5, "LL  (sell-side liquidity)"), (2409.0, "HH"), (2404.0, "HL"), (2411.5, None)]
SEG = [5, 4, 5, 4, 5, 6, 4, 5]


def build(way, seg):
    closes, piv = [way[0][0]], {}
    for (a, _), (b, lab), n in zip(way, way[1:], seg):
        for j in range(1, n + 1):
            closes.append(a + (b - a) * j / n + (random.uniform(-0.35, 0.35) if j < n else 0))
        if lab:
            piv[len(closes) - 1] = (b, lab)
    cs = []
    for i in range(1, len(closes)):
        o, c = closes[i - 1], closes[i]
        h, l = max(o, c) + random.uniform(0.15, 0.6), min(o, c) - random.uniform(0.15, 0.6)
        cs.append([o, h, l, c])
    for i, (p, lab) in piv.items():   # make the pivot candle hold the swing extreme
        k = i - 1
        if lab.startswith(("LH", "HH")):
            cs[k][1] = p + 0.5
            if k + 1 < len(cs):
                cs[k + 1][1] = min(cs[k + 1][1], p + 0.2)
        else:
            cs[k][2] = p - 0.5
            if k + 1 < len(cs):
                cs[k + 1][2] = max(cs[k + 1][2], p - 0.2)
    return cs, {i - 1: v for i, v in piv.items()}


M15, PIV = build(WAY, SEG)
lh_idx = [i for i, (_, lab) in PIV.items() if lab == "LH"]
last_lh = lh_idx[-1]
mss_level = M15[last_lh][1]
mss_idx = next(i for i in range(last_lh + 1, len(M15)) if M15[i][3] > mss_level)
first_ll = min(i for i, (_, lab) in PIV.items() if lab == "LL")
bos_level = M15[first_ll][2]
bos_idx = next(i for i in range(first_ll + 3, len(M15)) if M15[i][3] < bos_level)
# make the MSS candle a clear displacement candle
o, h, l, c = M15[mss_idx]
M15[mss_idx] = [o, max(h, mss_level + 1.6), l, mss_level + 1.3]
if mss_idx + 1 < len(M15):
    M15[mss_idx + 1][0] = mss_level + 1.3


def candles(ax, cs, w=0.6):
    for i, (o, h, l, c) in enumerate(cs):
        col = UP if c >= o else DOWN
        ax.plot([i, i], [l, h], color=col, lw=1.1, zorder=3)
        ax.add_patch(Rectangle((i - w / 2, min(o, c)), w, max(abs(c - o), 0.05), color=col, zorder=4))


def style(ax, title, col):
    ax.set_facecolor(PANEL)
    for s in ax.spines.values():
        s.set_visible(False)
    ax.grid(color=GRID, lw=0.6)
    ax.set_xticks([])
    ax.tick_params(labelsize=8)
    ax.set_title(title, loc="left", fontsize=15, fontweight="bold", pad=10, color=col)


def draw_m15(ax):
    n = len(M15)
    lo = min(x[2] for x in M15) - 2.2
    hi = max(x[1] for x in M15) + 2.2
    # bias background
    ax.axvspan(-1, mss_idx + 0.5, color=DOWN, alpha=0.07, zorder=0)
    ax.axvspan(mss_idx + 0.5, n + 1, color=UP, alpha=0.08, zorder=0)
    ax.text(1, hi - 0.6, "INTRADAY BIAS: BEARISH  (sells only)", color=DOWN, fontsize=10.5, fontweight="bold", va="top")
    ax.text(mss_idx + 1.2, hi - 0.6, "INTRADAY BIAS: BULLISH  (buys only)", color=UP, fontsize=10.5,
            fontweight="bold", va="top")
    candles(ax, M15)
    # swing labels
    for i, (p, lab) in PIV.items():
        lab = "last LH" if i == last_lh else lab
        top = lab.startswith(("LH", "HH", "last"))
        y = M15[i][1] + 0.45 if top else M15[i][2] - 0.45
        col = GOLD if i == last_lh else DOWN if lab.startswith(("LH", "LL")) else UP
        ax.text(i, y, lab, color=col, fontsize=9, fontweight="bold", ha="center", va="bottom" if top else "top", zorder=8)
    # bearish BOS (continuation)
    ax.plot([first_ll, bos_idx], [bos_level] * 2, color=MUTED, lw=1.2, ls=":", zorder=5)
    ax.annotate("BOS ▼ (trend continues)", xy=(bos_idx - 0.5, bos_level), xytext=(0.5, bos_level - 3.2), color=MUTED,
                fontsize=8.5, arrowprops=dict(arrowstyle="-|>", color=MUTED, lw=1), zorder=9)
    # MSS
    ax.plot([last_lh, mss_idx + 0.4], [mss_level] * 2, color=GOLD, lw=2.2, zorder=6)
    ax.annotate("MSS ▲\nfirst close ABOVE the last lower high\n= intraday bias flips to BULLISH",
                xy=(mss_idx, M15[mss_idx][2] - 0.1), xytext=(mss_idx - 0.15, M15[mss_idx][2] - 5.6), color=GOLD,
                fontsize=9.5, fontweight="bold", va="top",
                arrowprops=dict(arrowstyle="-|>", color=GOLD, lw=1.4, relpos=(0, 1)), zorder=9)
    # where the 5M entry happens
    hl = [i for i, (_, lab) in PIV.items() if lab == "HL"][0]
    ax.add_patch(Rectangle((hl - 1.6, M15[hl][2] - 0.9), 3.2, 3.4, fill=False, ec=BLUE, lw=1.6, ls="--", zorder=7))
    ax.text(hl, M15[hl][2] - 1.1, "5M entry here\n(zoom on the right)", color=BLUE, fontsize=9, fontweight="bold",
            ha="center", va="top", zorder=8)
    ax.set_xlim(-1, n + 0.5)
    ax.set_ylim(lo - 2.6, hi)
    style(ax, "1 · 15M CHART: THE LAST MSS DECIDES THE INTRADAY BIAS", GOLD)


# ---------------------------------------------------------------- 5M entry (same data as trade_plan.png)
BUY = [
    (2407.6, 2408.0, 2406.4, 2406.8), (2406.8, 2407.0, 2405.2, 2405.6),
    (2406.0, 2406.6, 2404.6, 2405.0), (2405.0, 2405.4, 2403.2, 2403.6),
    (2403.6, 2404.0, 2401.8, 2402.2), (2402.2, 2402.6, 2400.9, 2401.4),
    (2401.4, 2403.2, 2401.2, 2402.9), (2402.9, 2404.6, 2402.6, 2404.2),
    (2404.2, 2405.3, 2403.7, 2404.9),
    (2404.9, 2405.1, 2403.4, 2403.7), (2403.7, 2403.9, 2402.0, 2402.3),
    (2402.3, 2402.4, 2399.4, 2400.6),
    (2400.6, 2404.1, 2400.4, 2403.9),
    (2403.9, 2406.0, 2403.6, 2405.8),
    (2405.8, 2406.3, 2404.6, 2404.9), (2404.9, 2405.1, 2402.9, 2403.4),
    (2403.4, 2405.2, 2403.2, 2405.0), (2405.0, 2406.2, 2404.7, 2406.0),
    (2406.0, 2407.1, 2405.8, 2406.9), (2406.9, 2407.4, 2406.3, 2407.0),
]
LIQ, MSS_SW, SWEEP, MSS = 5, 8, 11, 13
ATR = 1.6


def draw_m5(ax):
    candles(ax, BUY)
    n = len(BUY)
    xe = n + 0.5
    liq, sweep, mss = BUY[LIQ][2], BUY[SWEEP][2], BUY[MSS_SW][1]
    fvg_top, fvg_bot = BUY[MSS][2], BUY[SWEEP][1]
    entry = (fvg_top + fvg_bot) / 2
    sl = sweep - 0.1 * ATR
    tp = entry + (entry - sl)
    lab = dict(fontsize=9, fontweight="bold", zorder=8)
    ax.plot([LIQ, SWEEP + 0.5], [liq] * 2, color=ORANGE, lw=1.3, ls="--", zorder=5)
    ax.text(LIQ - 0.5, liq, "SSL", color=ORANGE, ha="right", va="center", **lab)
    ax.annotate("1. SWEEP", xy=(SWEEP, sweep), xytext=(SWEEP - 4.2, sweep - 1.2), color=ORANGE,
                arrowprops=dict(arrowstyle="-|>", color=ORANGE), **lab)
    ax.plot([MSS_SW, MSS], [mss] * 2, color=GOLD, lw=1.4, ls="--", zorder=5)
    ax.text(MSS_SW - 0.5, mss, "2. 5M MSS", color=GOLD, ha="right", va="center", **lab)
    ax.add_patch(Rectangle((SWEEP - 0.4, fvg_bot), xe - SWEEP + 0.4, fvg_top - fvg_bot, color=BLUE, alpha=0.22, zorder=2))
    ax.text(xe - 0.2, entry + (fvg_top - fvg_bot) / 4, "3. FVG", color=BLUE, ha="right", va="center", **lab)
    x0 = MSS + 0.5
    ax.add_patch(Rectangle((x0, sl), xe - x0, entry - sl, color=DOWN, alpha=0.2, zorder=1))
    ax.add_patch(Rectangle((x0, entry), xe - x0, tp - entry, color=UP, alpha=0.18, zorder=1))
    for y, col, t, ls in [(tp, UP, f"TP  {tp:.2f}  (+1R)", "--"),
                          (entry, TEXT, f"4. ENTRY  {entry:.2f}  (buy limit)", "-"),
                          (sl, DOWN, f"SL  {sl:.2f}  (−1R)", "--")]:
        ax.plot([x0, xe], [y, y], color=col, lw=1.6, ls=ls, zorder=6)
        ax.text(xe + 0.3, y, t, color=col, va="center", **lab)
    ax.set_xlim(-0.8, xe + 10.5)
    ax.set_ylim(sweep - 2.4, max(tp, 2408) + 0.9)
    style(ax, "2 · 5M ENTRY: ONLY IN THE INTRADAY BIAS DIRECTION", UP)


# ---------------------------------------------------------------- cards
def card(ax, title, col, rows, colx=(0.04, 0.40, 0.70), heads=None, size=10.2, step=0.15, top=0.80):
    ax.axis("off")
    ax.add_patch(FancyBboxPatch((0, 0), 1, 1, boxstyle="round,pad=0,rounding_size=0.03", transform=ax.transAxes,
                                facecolor=PANEL, edgecolor=GRID, lw=1.2))
    ax.text(0.04, 0.91, title, color=col, fontsize=13, fontweight="bold", transform=ax.transAxes, va="center")
    y = top
    if heads:
        for x, h in zip(colx, heads):
            ax.text(x, y, h, color=MUTED, fontsize=9, fontweight="bold", transform=ax.transAxes, va="top")
        y -= 0.1
    for row in rows:
        for x, (txt, c) in zip(colx, row):
            ax.text(x, y, txt, color=c, fontsize=size, transform=ax.transAxes, va="top", linespacing=1.4,
                    fontweight="bold" if x == colx[0] else "normal")
        y -= step


fig = plt.figure(figsize=(19, 13.2), facecolor=BG)
gs = fig.add_gridspec(2, 2, width_ratios=[1.25, 1], height_ratios=[1.25, 0.78], hspace=0.13, wspace=0.08,
                      left=0.035, right=0.985, top=0.885, bottom=0.03)
fig.text(0.035, 0.955, "XAUUSD ICT Bot: Intraday Bias from the Market Structure Shift (MSS)", fontsize=25,
         fontweight="bold", color=GOLD)
fig.text(0.035, 0.922, "15M decides the intraday direction, H4 must agree (default), 5M takes the entry: "
         "sweep → MSS → FVG, 1 : 1.   (Example candles are illustrative, not real data.)", fontsize=11.5, color=MUTED)

draw_m15(fig.add_subplot(gs[0, 0]))
draw_m5(fig.add_subplot(gs[0, 1]))

card(fig.add_subplot(gs[1, 0]), "HOW THE TRADE DIRECTION IS DECIDED", GOLD, [
    [("H4 + intraday MSS agree", GOLD), ("H4 bullish AND\nlast 15M MSS bullish", UP), ("H4 bearish AND\nlast 15M MSS bearish", DOWN)],
    [("Intraday MSS only", TEXT), ("last 15M MSS bullish", UP), ("last 15M MSS bearish", DOWN)],
    [("H4 only", TEXT), ("H4 bullish", UP), ("H4 bearish", DOWN)],
    [("H4 and MSS disagree", MUTED), ("NO TRADE", MUTED), ("NO TRADE", MUTED)],
], heads=["MODE (setting)", "BUYS ONLY WHEN", "SELLS ONLY WHEN"], step=0.155, top=0.79)

card(fig.add_subplot(gs[1, 1]), "MSS vs BOS (15M structure)", BLUE, [
    [("BOS", MUTED), ("close through a swing WITH the trend:\nthe bias stays the same", TEXT)],
    [("MSS ▲", UP), ("close above the last LOWER HIGH while\nbearish: intraday bias turns BULLISH", TEXT)],
    [("MSS ▼", DOWN), ("close below the last HIGHER LOW while\nbullish: intraday bias turns BEARISH", TEXT)],
    [("Expiry", GOLD), ("optional: bias resets N hours after the MSS\n(0 = never, 8–12 = fresh MSS each session)", TEXT)],
], colx=(0.05, 0.25), size=10, step=0.185, top=0.78)

fig.savefig("mss_bias.png", dpi=110, facecolor=BG)
print("saved mss_bias.png", "mss_idx", mss_idx, "level", round(mss_level, 2))
