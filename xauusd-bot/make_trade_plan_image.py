"""Draws the final trade plan (trade_plan.png): exact ENTRY, STOP LOSS and TARGET rules
for buys and sells, with a worked example computed from the example chart.

Candles are a hand-made illustration, not real XAUUSD data.
Run: python3 make_trade_plan_image.py
"""
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle, FancyBboxPatch

BG, PANEL, GRID = "#0f1420", "#151b2b", "#232b40"
TEXT, MUTED = "#e8ecf4", "#8b95ad"
UP, DOWN = "#26a69a", "#ef5350"
GOLD, BLUE, ORANGE = "#f5c542", "#4f8cff", "#ff9f43"
plt.rcParams.update({"text.parse_math": False, "font.family": "DejaVu Sans", "text.color": TEXT,
                     "xtick.color": MUTED, "ytick.color": MUTED})

# --- strategy settings used in the example (EA defaults) ---
ATR = 1.60            # M5 ATR(14) in the example
SL_BUFFER = 0.1       # x ATR beyond the sweep wick
RR = 1.0              # reward : risk
RISK_USD = 50.0       # 0.5% of a $10,000 account
USD_PER_LOT_PER_1 = 100.0   # XAUUSD: 1 lot = 100 oz -> $100 per $1 move
LOT_STEP = 0.01

# --- example BUY candles (o, h, l, c); index used as x ---
BUY = [
    (2407.6, 2408.0, 2406.4, 2406.8), (2406.8, 2407.0, 2405.2, 2405.6),
    (2406.0, 2406.6, 2404.6, 2405.0), (2405.0, 2405.4, 2403.2, 2403.6),
    (2403.6, 2404.0, 2401.8, 2402.2), (2402.2, 2402.6, 2400.9, 2401.4),   # 5: swing low = liquidity
    (2401.4, 2403.2, 2401.2, 2402.9), (2402.9, 2404.6, 2402.6, 2404.2),
    (2404.2, 2405.3, 2403.7, 2404.9),                                     # 8: swing high = MSS level
    (2404.9, 2405.1, 2403.4, 2403.7), (2403.7, 2403.9, 2402.0, 2402.3),
    (2402.3, 2402.4, 2399.4, 2400.6),                                     # 11: sweep
    (2400.6, 2404.1, 2400.4, 2403.9),                                     # 12: displacement
    (2403.9, 2406.0, 2403.6, 2405.8),                                     # 13: MSS close (FVG = 11.high..13.low)
    (2405.8, 2406.3, 2404.6, 2404.9), (2404.9, 2405.1, 2402.9, 2403.4),   # 15: limit filled
    (2403.4, 2405.2, 2403.2, 2405.0), (2405.0, 2406.2, 2404.7, 2406.0),
    (2406.0, 2407.1, 2405.8, 2406.9), (2406.9, 2407.4, 2406.3, 2407.0),
]
LIQ, MSS_SW, SWEEP, MSS, FILL = 5, 8, 11, 13, 15


def mirror(candles, c0=2403.0):
    return [(2 * c0 - o, 2 * c0 - l, 2 * c0 - h, 2 * c0 - c) for o, h, l, c in candles]


def plan(candles, d):
    """Apply the EA rules to the example and return every level."""
    o, h, l, c = zip(*candles)
    if d > 0:
        fvg_near, fvg_far = l[MSS], h[SWEEP]                # bullish FVG: candle 3 low > candle 1 high
        sweep_px = l[SWEEP]
    else:
        fvg_near, fvg_far = h[MSS], l[SWEEP]
        sweep_px = h[SWEEP]
    entry = (fvg_near + fvg_far) / 2                        # CE = 50% of the gap
    sl = sweep_px - d * SL_BUFFER * ATR
    risk = abs(entry - sl)
    tp = entry + d * RR * risk
    lots = int(RISK_USD / (risk * USD_PER_LOT_PER_1) / LOT_STEP) * LOT_STEP
    return dict(fvg_near=fvg_near, fvg_far=fvg_far, sweep=sweep_px, entry=entry, sl=sl, tp=tp, risk=risk,
                lots=lots, risk_usd=lots * risk * USD_PER_LOT_PER_1,
                reward_usd=lots * abs(tp - entry) * USD_PER_LOT_PER_1,
                liq=l[LIQ] if d > 0 else h[LIQ], mss=h[MSS_SW] if d > 0 else l[MSS_SW])


def draw_chart(ax, candles, d, p):
    for i, (o, h, l, c) in enumerate(candles):
        col = UP if c >= o else DOWN
        ax.plot([i, i], [l, h], color=col, lw=1.1, zorder=3)
        ax.add_patch(Rectangle((i - 0.3, min(o, c)), 0.6, max(abs(c - o), 0.04), color=col, zorder=4))
    n = len(candles)
    xe = n + 0.5
    lab = lambda x, y, t, col, ha="left", va="center": ax.text(x, y, t, color=col, fontsize=9, fontweight="bold",
                                                               ha=ha, va=va, zorder=8)
    # liquidity + sweep
    ax.plot([LIQ, SWEEP + 0.5], [p["liq"]] * 2, color=ORANGE, lw=1.3, ls="--", zorder=5)
    lab(LIQ - 0.5, p["liq"], "old swing\n" + ("low" if d > 0 else "high"), ORANGE, ha="right")
    ax.annotate("SWEEP", xy=(SWEEP, p["sweep"]), xytext=(SWEEP - 3.2, p["sweep"] - d * 1.3), color=ORANGE,
                fontsize=9, fontweight="bold", arrowprops=dict(arrowstyle="-|>", color=ORANGE), zorder=8)
    # MSS
    ax.plot([MSS_SW, MSS], [p["mss"]] * 2, color=GOLD, lw=1.4, ls="--", zorder=5)
    lab(MSS_SW - 0.5, p["mss"], "MSS", GOLD, ha="right")
    # FVG
    lo, hi = sorted((p["fvg_near"], p["fvg_far"]))
    ax.add_patch(Rectangle((SWEEP - 0.4, lo), xe - SWEEP + 0.4, hi - lo, color=BLUE, alpha=0.22, zorder=2))
    # risk / reward zones
    x0 = MSS + 0.5
    ax.add_patch(Rectangle((x0, min(p["entry"], p["sl"])), xe - x0, p["risk"], color=DOWN, alpha=0.20, zorder=1))
    ax.add_patch(Rectangle((x0, min(p["entry"], p["tp"])), xe - x0, abs(p["tp"] - p["entry"]), color=UP,
                           alpha=0.18, zorder=1))
    for y, col, t, ls in [(p["tp"], UP, f"TARGET  {p['tp']:.2f}   (+1R = +${p['reward_usd']:.0f})", "--"),
                          (p["entry"], TEXT, f"ENTRY   {p['entry']:.2f}   ({'buy' if d > 0 else 'sell'} limit, FVG 50%)", "-"),
                          (p["sl"], DOWN, f"STOP     {p['sl']:.2f}   (−1R = −${p['risk_usd']:.0f})", "--")]:
        ax.plot([x0, xe], [y, y], color=col, lw=1.8 if ls == "-" else 1.5, ls=ls, zorder=6)
        lab(xe + 0.3, y, t, col)
    ax.text(xe - 0.2, p["entry"] + d * (hi - lo) / 4, "FVG", color=BLUE, fontsize=9, fontweight="bold",
            ha="right", va="center", zorder=8)
    ax.set_xlim(-0.8, xe + 13)
    ys = [x for cd in candles for x in cd[1:3]] + [p["sl"], p["tp"], p["sweep"] - d * 1.6]
    ax.set_ylim(min(ys) - 0.8, max(ys) + 0.8)
    ax.set_facecolor(PANEL)
    for s in ax.spines.values():
        s.set_visible(False)
    ax.grid(color=GRID, lw=0.6)
    ax.set_xticks([])
    ax.tick_params(labelsize=8)
    title = "BUY SETUP  (4H bullish, price in discount)" if d > 0 else "SELL SETUP  (4H bearish, price in premium)"
    ax.set_title(title, loc="left", fontsize=15, fontweight="bold", pad=10, color=UP if d > 0 else DOWN)


def draw_rules(ax, d, p):
    ax.axis("off")
    ax.add_patch(FancyBboxPatch((0, 0), 1, 1, boxstyle="round,pad=0,rounding_size=0.03", transform=ax.transAxes,
                                facecolor=PANEL, edgecolor=GRID, lw=1.2))
    buy = d > 0
    rows = [
        ("ENTRY", GOLD,
         f"{'Buy' if buy else 'Sell'} LIMIT at 50% of the FVG (CE)\n"
         f"= ({'FVG top' if buy else 'FVG bottom'} + {'FVG bottom' if buy else 'FVG top'}) ÷ 2",
         f"({p['fvg_near']:.2f} + {p['fvg_far']:.2f}) ÷ 2 = {p['entry']:.2f}"),
        ("STOP LOSS", DOWN,
         f"{'Below the sweep low − 0.1 × ATR' if buy else 'Above the sweep high + 0.1 × ATR'} buffer\n"
         "min 0.5 × ATR, skip trade if wider than 4 × ATR",
         f"{p['sweep']:.2f} {'−' if buy else '+'} 0.1 × {ATR:.2f} = {p['sl']:.2f}\n"
         f"risk distance = {p['risk']:.2f}"),
        ("TARGET", UP,
         f"Entry {'+' if buy else '−'} 1 × risk distance   (1 : 1)",
         f"{p['entry']:.2f} {'+' if buy else '−'} {p['risk']:.2f} = {p['tp']:.2f}"),
        ("LOT SIZE", BLUE,
         "Risk $ ÷ (risk distance × $100 per lot)\nrounded down to 0.01",
         f"50 ÷ ({p['risk']:.2f} × 100) = {p['lots']:.2f} lots\n"
         f"loss −${p['risk_usd']:.2f}  ·  win +${p['reward_usd']:.2f}"),
        ("CANCEL ORDER", MUTED,
         "Not filled within 1 hour (12 candles), kill zone ends,\nor price reaches the target before filling", ""),
    ]
    ax.text(0.03, 0.94, "RULE", color=MUTED, fontsize=9, fontweight="bold", transform=ax.transAxes)
    ax.text(0.25, 0.94, "HOW IT IS CALCULATED", color=MUTED, fontsize=9, fontweight="bold", transform=ax.transAxes)
    ax.text(0.66, 0.94, "EXAMPLE (chart above, $10k, 0.5%)", color=MUTED, fontsize=9, fontweight="bold",
            transform=ax.transAxes)
    y = 0.82
    for name, col, how, ex in rows:
        ax.text(0.03, y, name, color=col, fontsize=11, fontweight="bold", va="top", transform=ax.transAxes)
        ax.text(0.25, y, how, color=TEXT, fontsize=9.6, va="top", linespacing=1.45, transform=ax.transAxes)
        ax.text(0.66, y, ex, color=TEXT, fontsize=9.6, va="top", linespacing=1.45, family="DejaVu Sans Mono",
                transform=ax.transAxes)
        y -= 0.165


fig = plt.figure(figsize=(18, 13), facecolor=BG)
gs = fig.add_gridspec(2, 2, height_ratios=[1.15, 1], hspace=0.10, wspace=0.10,
                      left=0.04, right=0.985, top=0.87, bottom=0.03)
fig.text(0.04, 0.945, "XAUUSD ICT Bot: Final Entry · Stop Loss · Target  (1 : 1)", fontsize=25,
         fontweight="bold", color=GOLD)
fig.text(0.04, 0.913, "5M chart, inside the Asia (20:00–00:00 NY) or New York (07:00–10:00 NY) kill zone, after "
         "sweep → MSS → FVG. Risk 0.5% per trade.   (Example candles are illustrative, not real data.)",
         fontsize=11.5, color=MUTED)

for col, d, candles in [(0, 1, BUY), (1, -1, mirror(BUY))]:
    p = plan(candles, d)
    draw_chart(fig.add_subplot(gs[0, col]), candles, d, p)
    draw_rules(fig.add_subplot(gs[1, col]), d, p)

fig.savefig("trade_plan.png", dpi=120, facecolor=BG)
print("saved trade_plan.png")
