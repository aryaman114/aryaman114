"""Draws the strategy infographic (strategy.png).

Prices are synthetic and only illustrate the rules; they are not real XAUUSD data.
Run: python3 make_strategy_image.py
"""
import numpy as np
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle, FancyBboxPatch

BG, PANEL, GRID = "#0f1420", "#151b2b", "#232b40"
TEXT, MUTED = "#e8ecf4", "#8b95ad"
UP, DOWN = "#26a69a", "#ef5350"
EMA_FAST, EMA_SLOW = "#f5c542", "#4f8cff"
GOLD = "#f5c542"

plt.rcParams.update({"font.family": "DejaVu Sans", "text.color": TEXT,
                     "axes.labelcolor": MUTED, "xtick.color": MUTED, "ytick.color": MUTED})


def ema(x, n):
    a, out = 2 / (n + 1), np.empty_like(x)
    out[0] = x[0]
    for i in range(1, len(x)):
        out[i] = a * x[i] + (1 - a) * out[i - 1]
    return out


def ohlc_from_closes(closes, rng, wick=0.35):
    opens = np.r_[closes[0], closes[:-1]]
    body = np.abs(closes - opens)
    highs = np.maximum(opens, closes) + rng.uniform(0.1, wick, len(closes)) * (body + 0.6)
    lows = np.minimum(opens, closes) - rng.uniform(0.1, wick, len(closes)) * (body + 0.6)
    return opens, highs, lows, closes


def draw_candles(ax, o, h, l, c, start=0, width=0.6):
    for i in range(start, len(c)):
        col = UP if c[i] >= o[i] else DOWN
        x = i - start
        ax.plot([x, x], [l[i], h[i]], color=col, lw=1, zorder=2)
        ax.add_patch(Rectangle((x - width / 2, min(o[i], c[i])), width,
                               max(abs(c[i] - o[i]), 0.05), color=col, zorder=3))


def style(ax, title, subtitle):
    ax.set_facecolor(PANEL)
    for s in ax.spines.values():
        s.set_visible(False)
    ax.grid(color=GRID, lw=0.6)
    ax.set_xticks([])
    ax.tick_params(labelsize=8)
    ax.set_title(title, loc="left", fontsize=14, fontweight="bold", pad=22, color=TEXT)
    ax.text(0, 1.02, subtitle, transform=ax.transAxes, fontsize=9.5, color=MUTED)


# ---------------------------------------------------------------- H4 bias
def h4_panel(ax, direction, seed):
    rng = np.random.default_rng(seed)
    n, show = 260, 70
    t = np.arange(n)
    closes = 2400 + 2.4 * direction * t + 20 * np.sin(t / 4.5) + rng.normal(0, 5.0, n)
    o, h, l, c = ohlc_from_closes(closes, rng, wick=0.25)
    e50, e200 = ema(closes, 50), ema(closes, 200)
    s = n - show
    draw_candles(ax, o, h, l, c, start=s, width=0.55)
    x = np.arange(show)
    ax.plot(x, e50[s:], color=EMA_FAST, lw=2, label="EMA 50", zorder=4)
    ax.plot(x, e200[s:], color=EMA_SLOW, lw=2, label="EMA 200", zorder=4)
    ax.set_xlim(-1, show + 1)
    leg = ax.legend(loc="upper left" if direction > 0 else "lower left", fontsize=8.5,
                    facecolor=PANEL, edgecolor=GRID, labelcolor=TEXT)
    if direction > 0:
        style(ax, "4H BIAS → BULLISH: BUYS ONLY",
              "Close > EMA 50 > EMA 200  ·  EMA 50 rising  ·  ADX ≥ 20")
    else:
        style(ax, "4H BIAS → BEARISH: SELLS ONLY",
              "Close < EMA 50 < EMA 200  ·  EMA 50 falling  ·  ADX ≥ 20")
    return leg


# ---------------------------------------------------------------- M5 entry
def m5_panel(ax, direction, seed):
    rng = np.random.default_rng(seed)
    d = direction
    warm, trend, pull, after = 120, 22, 7, 26
    seg = [np.full(warm, 0.55 * d), np.full(trend, 0.8 * d),
           np.full(pull, -1.15 * d), np.array([2.6 * d]),          # trigger candle
           np.full(after, 0.75 * d)]
    steps = np.concatenate(seg) + rng.normal(0, 0.35, sum(len(s) for s in seg))
    steps[warm + trend + pull] = 2.6 * d                            # clean trigger
    closes = 2400 + np.cumsum(steps)
    o, h, l, c = ohlc_from_closes(closes, rng, wick=0.25)
    e21, e50 = ema(closes, 21), ema(closes, 50)

    s = warm - 4
    trig = warm + trend + pull
    # make the pullback actually tag EMA 21 (wick) but hold EMA 50 on close
    for i in range(trig - 3, trig):
        if d > 0:
            l[i] = min(l[i], e21[i] - 0.3)
        else:
            h[i] = max(h[i], e21[i] + 0.3)

    entry = c[trig]
    atr = 1.6
    if d > 0:
        sl = l[trig - 9:trig + 1].min() - 0.2 * atr
    else:
        sl = h[trig - 9:trig + 1].max() + 0.2 * atr
    R = abs(entry - sl)
    tp, one_r = entry + 2 * R * d, entry + R * d

    # stop the illustrated path once it reaches TP
    hit = next((i for i in range(trig + 1, len(c)) if (h[i] >= tp if d > 0 else l[i] <= tp)), len(c) - 1)
    end = hit + 3
    draw_candles(ax, o[:end], h[:end], l[:end], c[:end], start=s, width=0.6)
    x = np.arange(end - s)
    ax.plot(x, e21[s:end], color=EMA_FAST, lw=2, label="EMA 21", zorder=4)
    ax.plot(x, e50[s:end], color=EMA_SLOW, lw=2, label="EMA 50", zorder=4)

    xt = trig - s
    x_end = end - s
    # pullback zone
    ax.axvspan(xt - pull - 0.5, xt - 0.5, color="#ffffff", alpha=0.05, zorder=1)
    ax.text(xt - pull / 2 - 0.5, (e50[trig - 4] - 3.2 * d), "PULLBACK\nto EMA 21",
            ha="center", va="center", fontsize=8.5, color=MUTED, fontweight="bold")

    # SL / entry / TP lines
    for lvl, col, lab in [(tp, UP if d > 0 else UP, f"TP  2R"),
                          (one_r, GOLD, "+1R: close 50%, SL → breakeven, trail rest"),
                          (entry, TEXT, "ENTRY"),
                          (sl, DOWN, "SL  beyond swing + 0.2 ATR")]:
        ax.plot([xt, x_end], [lvl, lvl], color=col, lw=1.4, ls="--" if lab != "ENTRY" else "-", zorder=5)
        ax.text(x_end + 0.4, lvl, lab, va="center", fontsize=8.5, color=col, fontweight="bold")

    # reward / risk shading
    ax.add_patch(Rectangle((xt, min(entry, tp)), x_end - xt, abs(tp - entry), color=UP, alpha=0.10, zorder=1))
    ax.add_patch(Rectangle((xt, min(entry, sl)), x_end - xt, abs(sl - entry), color=DOWN, alpha=0.12, zorder=1))

    # trigger marker
    tip = l[trig] - 0.3 if d > 0 else h[trig] + 0.3
    ax.annotate("TRIGGER\n" + ("bull candle closes > prev high\nRSI > 50 & rising" if d > 0
                               else "bear candle closes < prev low\nRSI < 50 & falling"),
                xy=(xt, tip), xytext=(xt + 3.5, tip - 5.0 * d), fontsize=8.5, color=GOLD, fontweight="bold",
                arrowprops=dict(arrowstyle="-|>", color=GOLD, lw=1.4), zorder=6)

    ax.set_xlim(-1, x_end + 24)
    ax.legend(loc="upper left" if d > 0 else "lower left", fontsize=8.5,
              facecolor=PANEL, edgecolor=GRID, labelcolor=TEXT)
    if d > 0:
        style(ax, "5M ENTRY → BUY SETUP",
              "EMA 21 > EMA 50  ·  dip touches EMA 21, no close below EMA 50  ·  momentum candle")
    else:
        style(ax, "5M ENTRY → SELL SETUP",
              "EMA 21 < EMA 50  ·  rally touches EMA 21, no close above EMA 50  ·  momentum candle")


# ---------------------------------------------------------------- layout
fig = plt.figure(figsize=(18, 13.5), facecolor=BG)
gs = fig.add_gridspec(3, 2, height_ratios=[1, 1.25, 0.44], hspace=0.30, wspace=0.12,
                      left=0.04, right=0.98, top=0.86, bottom=0.03)

fig.text(0.04, 0.955, "XAUUSD Algo: 4H Bias + 5M Pullback Entry", fontsize=26,
         fontweight="bold", color=GOLD)
fig.text(0.04, 0.928, "Trade only in the 4H trend direction, enter on 5M pullbacks. "
         "Same rules mirrored for buys and sells.   (Illustrative synthetic prices, not real data.)",
         fontsize=12, color=MUTED)

h4_panel(fig.add_subplot(gs[0, 0]), +1, seed=7)
h4_panel(fig.add_subplot(gs[0, 1]), -1, seed=11)
m5_panel(fig.add_subplot(gs[1, 0]), +1, seed=3)
m5_panel(fig.add_subplot(gs[1, 1]), -1, seed=5)

# rule cards
cards = [
    ("NO TRADE WHEN", "4H EMAs tangled / flat\nADX < 20 (ranging)\nHigh-impact USD news ±30 min\nSpread > $0.50"),
    ("SESSIONS (UTC)", "London 07:00 – 11:00\nNew York 13:00 – 17:00\nAsia skipped\nFlat by Fri 20:00"),
    ("RISK PER TRADE", "0.5% of balance\nReward : Risk = 2 : 1\nSL min 1 ATR, skip if > 3.5 ATR\n1 position at a time"),
    ("ACCOUNT LIMITS", "Max 2 trades / day\nDaily stop −2%\nWeekly stop −4%\nOptional weekly target"),
    ("REALISTIC GOAL", "Win rate ≈ 40–50%\n≈ +0.75% to +3% good week\nFlat to −2% choppy week\n≈ 2–6% per month"),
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
