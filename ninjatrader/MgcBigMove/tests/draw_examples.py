#!/usr/bin/env python3
"""Draws the README example charts from the backtest's own trades (not NinjaTrader screenshots).

    python3 draw_examples.py bars.csv trades.csv output_folder
"""
import sys
import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
import pandas as pd

INK, MUTED, GRID, SURFACE = '#191919', '#666666', '#e8e8e8', '#ffffff'
BLUE, GREEN, RED = '#257de0', '#0aac23', '#dc3c3d'
# file name, time the order was sent, where the "Pullback" label goes (points from the fill)
EXAMPLES = [('asia-buy', '2026-03-19 21:05', (62, -78)), ('asia-sell', '2026-12-03 20:55', (48, 62)),
            ('newyork-buy', '2026-07-09 08:40', (46, 50)), ('newyork-sell', '2026-11-27 08:25', (34, 34)),
            ('asia-loss', '2026-03-25 21:00', (52, 38))]

bars = pd.read_csv(sys.argv[1], header=None, names=['t', 'o', 'h', 'l', 'c'], parse_dates=['t']).set_index('t')
trades = pd.read_csv(sys.argv[2], parse_dates=['sent', 'in', 'out'])
plt.rcParams.update({'font.family': 'DejaVu Sans', 'font.size': 9, 'text.color': INK})


def draw(name, sent, fill_label):
    sent = pd.Timestamp(sent)
    legs = trades[trades.sent == sent].sort_values('out')
    first, last = legs.iloc[0], legs.iloc[-1]
    asia, d = first.signal != 'New York', first.dir
    day = sent.normalize()
    r0, r1 = (day + pd.Timedelta(hours=20), day + pd.Timedelta(hours=20, minutes=30)) if asia else \
             (day + pd.Timedelta(hours=8), day + pd.Timedelta(hours=8, minutes=20))
    # bars are stamped with their closing time; x is the bar number
    b = bars[r0 - pd.Timedelta(minutes=30):legs.out.max() + pd.Timedelta(minutes=30)]
    x = {t: i for i, t in enumerate(b.index)}
    rng = b[(b.index > r0) & (b.index <= r1)]
    hi, lo = rng.h.max(), rng.l.min()
    assert abs((hi if d > 0 else lo) - first.entry) < 0.051, 'the entry is not the range edge'

    fig, ax = plt.subplots(figsize=(9, 4.8), dpi=200, facecolor=SURFACE)
    n, end = len(b), len(b) - 0.5
    span = max(b.h.max(), legs.target.max(), first.stop) - min(b.l.min(), legs.target.min(), first.stop)
    ax.set_xlim(-1, n * 1.24)
    ax.set_ylim(min(b.l.min(), legs.target.min(), first.stop) - span * (.14 if d > 0 else .09),
                max(b.h.max(), legs.target.max(), first.stop) + span * (.09 if d > 0 else .16))
    ax.grid(axis='y', color=GRID, lw=.6)
    ax.set_axisbelow(True)

    a, z = x[rng.index[0]] - .5, x[rng.index[-1]] + .5
    ax.add_patch(plt.Rectangle((a, lo), z - a, hi - lo, color=BLUE, alpha=.14, lw=0))
    ax.annotate(f'Opening range\n{hi - lo:.1f} points', ((a + z) / 2, lo if d > 0 else hi), xytext=(0, -7 if d > 0 else 7),
                textcoords='offset points', ha='center', va='top' if d > 0 else 'bottom', color=MUTED, fontsize=8)

    for t, k in b.iterrows():                                      # hollow = up, filled = down
        i = x[t]
        ax.plot([i, i], [k.l, min(k.o, k.c)], color=MUTED, lw=.9, zorder=3)
        ax.plot([i, i], [max(k.o, k.c), k.h], color=MUTED, lw=.9, zorder=3)
        ax.add_patch(plt.Rectangle((i - .32, min(k.o, k.c)), .64, max(abs(k.c - k.o), span * .002), zorder=3,
                                   facecolor=SURFACE if k.c >= k.o else MUTED, edgecolor=MUTED, lw=.9))

    s = x[sent]
    levels = [(first.entry, BLUE, f"{'Buy' if d > 0 else 'Sell'} limit {first.entry:.1f}"), (first.stop, RED, f'Stop {first.stop:.1f}')]
    for _, leg in legs.iterrows():
        label = {'Asia bank': 'Bank target', 'Asia runner': 'Runner target', 'New York': 'Target'}[leg.signal]
        levels.append((leg.target, GREEN, f'{label} {leg.target:.1f}'))
    for price, colour, text in levels:
        ax.plot([s, end], [price, price], color=colour, lw=1.6, zorder=2)
        ax.text(end + n * .012, price, text, va='center', fontsize=8.5)

    def mark(t, price, text, dx, dy):
        ax.annotate(text, (x[t], price), xytext=(dx, dy), textcoords='offset points', ha='center', va='center', fontsize=8.5,
                    bbox=dict(facecolor=SURFACE, edgecolor='none', pad=1), arrowprops=dict(arrowstyle='-', color=MUTED, lw=.8, shrinkB=5), zorder=6)

    def dot(t, price, colour):
        ax.plot(x[t], price, 'o', ms=7, color=colour, mec=SURFACE, mew=1.5, zorder=5)

    k = b.loc[sent]
    mark(sent, k.h if d > 0 else k.l, '1  Close outside\nthe range', -34, 34 * d)
    dot(first['in'], first.entry, BLUE)
    mark(first['in'], first.entry, '2  Pullback fills\nthe limit order', *fill_label)
    stopped = (legs.why == 'Stop loss').all()
    if stopped:
        dot(first.out, first.stop, RED)
        mark(first.out, first.stop, f"3  Stop hit, {first.points:.1f} points\n{'on each lot' if len(legs) > 1 else ''}", 40, -34 * d)
    for q, (_, leg) in enumerate(legs.iterrows()):
        if stopped:
            break
        assert leg.why == 'Profit target'
        dot(leg.out, leg.exit, GREEN)
        mark(leg.out, leg.exit, f'{q + 3}  {leg.points:+.1f} points', -38, 15 * d)

    step = 6 if n <= 60 else 12
    ticks = [i for i, t in enumerate(b.index) if (t.hour * 60 + t.minute) % (step * 5) == 0]
    ax.set_xticks(ticks, [b.index[i].strftime('%H:%M') for i in ticks])
    ax.tick_params(colors=MUTED, length=0, labelsize=8.5)
    ax.yaxis.set_major_formatter(lambda v, _: f'{v:.0f}')
    for side in ax.spines.values():
        side.set_visible(False)
    ax.set_title(f"{'Asia' if asia else 'New York'} {'buy' if d > 0 else 'sell'}{' that lost' if stopped else ''}, {sent.day} {sent:%B %Y}", loc='left', fontsize=12, fontweight='bold', pad=22)
    ax.text(0, 1.025, '5-minute candles, New York time. Hollow candle = up, filled = down.', transform=ax.transAxes, color=MUTED, fontsize=8.5)
    fig.tight_layout()
    fig.savefig(f'{sys.argv[3]}/{name}.png', facecolor=SURFACE)
    plt.close(fig)


for example in EXAMPLES:
    draw(*example)
