#!/usr/bin/env python3
"""Draw every trade the MGC opening-range-breakout bot takes on a NinjaTrader 1-minute export.

    python3 draw_trades.py "MGC 02-26.Last.txt" [more files] [--tz UTC] [--out ../images/v3_entries.png]

Each panel shows 07:00 to the 11:30 close-out (New York time) on 15-min candles: the 08:30-09:00
opening range, the session VWAP, the breakout candle, the entry (a limit at the broken
range edge, or at market), the stop (range midpoint), targets T1/T2 and where each part
of the trade exited. Same rules and fills as backtest_orb.py.
"""
import argparse
import math
import os
import sys

import matplotlib
matplotlib.use('Agg')
import matplotlib.pyplot as plt
from matplotlib.patches import Rectangle

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from backtest_orb import P, TICK, fill_limit, load, signals  # noqa: E402

TEXT, TEXT2, GRID = '#191919', '#666666', '#e6e6e6'
UP, DOWN = '#008a17', '#ec4647'
RANGE_C, VWAP_C, STOP_C, TGT_C, NY_C = '#257de0', '#f47230', '#dc3c3d', '#0aac23', '#f2a600'


def replay(m5, m1, e):
    """Legs of one trade with their exits: same logic as backtest_orb.simulate."""
    i, side = e['i'], e['side']
    sig, ref, stop = m5.iloc[i], e['ref'], e['stop']
    qty = P['fixed_qty'] or min(P['max_qty'], int(P['risk'] // (abs(ref - stop) * 10)))
    if qty < 1:
        return None
    if P['limit_entry']:
        f, _ = fill_limit(m5, m1, i, side, ref)
        if f is None:
            return None                       # limit cancelled: no trade
        j0, k0, entry = f
    else:
        j0, k0, entry = i + 1, -1, m5.iloc[i + 1].o + side * TICK
    tps = [ref + side * P['t1'], ref + side * P['t2']]
    legs = ([dict(q=(qty + 1) // 2, tgt=tps[0]), dict(q=qty - (qty + 1) // 2, tgt=tps[1])] if qty >= 2
            else [dict(q=qty, tgt=tps[0])])
    for x in legs:
        x.update(open=True, exit=None, ex_t=None, why=None)
    be, be_px, j, pnl = False, None, j0, 0.0
    while j < len(m5) and any(x['open'] for x in legs):
        bar = m5.iloc[j]
        if bar.tday != sig.tday or (P['flat'] <= bar.hm < 1800):
            for x in legs:
                if x['open']:
                    x.update(open=False, exit=bar.o - side * TICK, ex_t=bar.et, why='time')
            break
        for mi, (o, h, lo) in enumerate(m1[bar.et]):
            if j == j0 and mi <= k0:
                continue                      # stops and targets from the minute after the fill
            for k, x in enumerate(legs):
                if not x['open']:
                    continue
                s = be_px if (be and k == 1) else stop
                if (side == 1 and lo <= s) or (side == -1 and h >= s):
                    x.update(open=False, exit=(min(s, o) - TICK) if side == 1 else (max(s, o) + TICK), ex_t=bar.et, why='stop' if not (be and k == 1) else 'breakeven')
                elif (side == 1 and h >= x['tgt']) or (side == -1 and lo <= x['tgt']):
                    x.update(open=False, exit=x['tgt'], ex_t=bar.et, why='T%d' % (k + 1))
        if len(legs) == 2 and not be and not legs[0]['open'] and legs[1]['open']:
            be = True
            be_px = entry + side * P['be_plus']
            if (side == 1 and bar.c <= be_px + TICK) or (side == -1 and bar.c >= be_px - TICK):
                be_px = entry
        j += 1
    for x in legs:
        pnl += (x['exit'] - entry) * side * 10 * x['q'] - 1.0 * x['q']
    return dict(sig=sig, entry=entry, stop=stop, tps=tps, qty=qty, legs=legs, pnl=pnl, side=side, ref=ref,
                fill_t=m5.iloc[j0].et)


def panel(ax, m5, tr):
    day = m5[m5.tday == tr['sig'].tday]
    win = day[(day.hm >= 700) & (day.hm < P['flat'] + 5)].reset_index()
    pos = {t: k for k, t in enumerate(win.et)}
    for k, b in win.iterrows():
        up = b.c >= b.o
        col = UP if up else DOWN
        ax.plot([k, k], [b.l, min(b.o, b.c)], color=col, lw=1.0, zorder=3)
        ax.plot([k, k], [max(b.o, b.c), b.h], color=col, lw=1.0, zorder=3)
        ax.add_patch(Rectangle((k - 0.32, min(b.o, b.c)), 0.64, max(abs(b.c - b.o), 0.05),
                               facecolor='white' if up else DOWN, edgecolor=col, lw=1.0, zorder=4))
    rng = win[(win.hm >= P['range_start']) & (win.hm < P['range_end'])]
    hi, lo = rng.h.max(), rng.l.min()
    r0, r1 = pos[rng.et.iloc[0]], pos[rng.et.iloc[-1]]
    ax.add_patch(Rectangle((r0 - 0.45, lo), r1 - r0 + 0.9, hi - lo, facecolor=RANGE_C, alpha=0.12, edgecolor=RANGE_C, lw=1.0, zorder=1))
    above = tr['side'] == 1
    ax.text(r0 - 0.4, hi if above else lo, 'opening range\n%02d:%02d-%02d:%02d' % (P['range_start'] // 100, P['range_start'] % 100,
            P['range_end'] // 100, P['range_end'] % 100), color=RANGE_C, fontsize=8,
            va='bottom' if above else 'top', fontweight='bold', zorder=8,
            bbox=dict(boxstyle='square,pad=0.15', fc='white', ec='none', alpha=0.85))
    ax.plot(range(len(win)), win.vwap, color=VWAP_C, lw=1.6, zorder=2)
    ax.text(len(win) - 0.5, win.vwap.iloc[-1], ' VWAP', color=VWAP_C, fontsize=8, va='center', fontweight='bold')

    k_sig = pos[tr['sig'].et]
    end = len(win) - 0.5
    ax.plot([k_sig, end], [tr['stop']] * 2, color=STOP_C, lw=1.6, ls=(0, (5, 3)), zorder=5)
    ax.text(end, tr['stop'], ' stop %.1f' % tr['stop'], color=TEXT, fontsize=8, va='center')
    names = ['T1 +%g' % P['t1'], 'T2 +%g' % P['t2']] if len(tr['legs']) == 2 else ['T1 +%g' % P['t1']]
    for tp, nm in zip(tr['tps'], names):
        ax.plot([k_sig, end], [tp] * 2, color=TGT_C, lw=1.6, zorder=5)
        ax.text(end, tp, ' %s  %.1f' % (nm, tp), color=TEXT, fontsize=8, va='center')
    ax.plot([k_sig, end], [tr['ref']] * 2, color=TEXT, lw=0.8, zorder=5)
    kf = pos.get(tr['fill_t'])
    if kf is not None:
        ax.plot(kf, tr['entry'], marker='^' if tr['side'] == 1 else 'v', ms=10, color=TEXT, mec='white', mew=1.2, zorder=10)
        if P['limit_entry']:
            ax.text(kf + 0.6, tr['entry'], 'limit fill', color=TEXT, fontsize=8, va='top' if tr['side'] == 1 else 'bottom',
                    fontweight='bold', zorder=9, bbox=dict(boxstyle='square,pad=0.1', fc='white', ec='none', alpha=0.85))

    b = tr['sig']
    y0, y1 = (b.l, b.l - 2.2 * (hi - lo) / 10 - 3) if tr['side'] == 1 else (b.h, b.h + 2.2 * (hi - lo) / 10 + 3)
    ax.annotate('BUY' if tr['side'] == 1 else 'SELL', xy=(k_sig, y0), xytext=(k_sig, y1), ha='center',
                va='top' if tr['side'] == 1 else 'bottom', fontsize=10, fontweight='bold', color=TEXT, zorder=9,
                arrowprops=dict(arrowstyle='-|>', color=TEXT, lw=1.5, mutation_scale=13))
    for x in tr['legs']:
        kx = pos.get(x['ex_t'])
        if kx is not None:
            ax.plot(kx, x['exit'], marker='X' if x['why'] in ('stop', 'breakeven') else 'o', ms=9,
                    color=STOP_C if x['why'] in ('stop', 'breakeven') else TGT_C, mec='white', mew=1.2, zorder=10)

    ticks = [h for h in (700, 800, P['range_start'], P['range_end'], 930, 1000, 1100, P['flat']) if any(win.hm == h)]
    ax.set_xticks([int(win.index[win.hm == h][0]) for h in ticks])
    ax.set_xticklabels(['%02d:%02d' % (h // 100, h % 100) for h in ticks])
    ax.tick_params(colors=TEXT2, labelsize=8, length=0)
    ax.grid(axis='y', color=GRID, lw=0.8, zorder=0)
    for s in ('top', 'right', 'left'):
        ax.spines[s].set_visible(False)
    ax.spines['bottom'].set_color(GRID)
    ax.set_xlim(-1, len(win) + 11)
    lows = [win.l.min(), tr['stop'], min(tr['tps'])]
    highs = [win.h.max(), tr['stop'], max(tr['tps'])]
    pad = (max(highs) - min(lows)) * 0.08
    ax.set_ylim(min(lows) - pad * 2, max(highs) + pad * 2)

    how = ' + '.join(x['why'] for x in tr['legs'])
    result = 'WIN' if tr['pnl'] > 0 else 'LOSS'
    title = '%s  %s %d @ %.1f   %s %s$%.0f  (%s)' % (tr['sig'].tday.strftime('%a %d %b'),
                 'BUY' if tr['side'] == 1 else 'SELL', tr['qty'], tr['entry'], result,
                 '+' if tr['pnl'] > 0 else '-', abs(tr['pnl']), how)
    ax.set_title(title.replace('$', r'\$'), loc='left', fontsize=11, fontweight='bold', color=TEXT, pad=6)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('files', nargs='+')
    ap.add_argument('--tz', default='UTC')
    ap.add_argument('--out', default=os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'images', 'v3_entries.png'))
    a = ap.parse_args()
    m5, m1 = load(a.files, a.tz)
    entries, _ = signals(m5)
    trades = [t for t in (replay(m5, m1, e) for e in entries if e['i'] + 1 < len(m5)) if t]
    if not trades:
        print('No trades to draw.')
        return
    cols = 3
    rows = math.ceil(len(trades) / cols)
    plt.rcParams['font.family'] = 'DejaVu Sans'
    fig, axes = plt.subplots(rows, cols, figsize=(19, 5.6 * rows + 1.3), facecolor='white', squeeze=False)
    for ax, tr in zip(axes.flat, trades):
        panel(ax, m5, tr)
    for ax in list(axes.flat)[len(trades):]:
        ax.axis('off')
    net = sum(t['pnl'] for t in trades)
    wins = sum(t['pnl'] > 0 for t in trades)
    ny_days = m5[(m5.hm >= P['range_start']) & (m5.hm < P['last_entry'])].tday
    fig.suptitle('MGC Opening Range Breakout: every trade on your data (%s - %s, %d-min, New York time)'
                 % (ny_days.min().strftime('%d %b'), ny_days.max().strftime('%d %b %Y'), P['bar']),
                 x=0.01, ha='left', fontsize=16, fontweight='bold', color=TEXT, y=0.995)
    nl = len(trades) - wins
    fmt = ('Real MGC data. %d trades: %d wins, %d ' + ('loss' if nl == 1 else 'losses') + ', net %s$%.0f with 2 contracts per trade.\n'
           'Blue box = opening range   orange = session VWAP   arrow = breakout candle   '
           + ('triangle = limit fill at the range edge   ' if P['limit_entry'] else 'triangle = entry   ') +
           'red dashed = stop (range midpoint)   '
           'green = targets +' + '%g' % P['t1'] + ' / +' + '%g' % P['t2'] + '   circle = target hit   X = stopped out.')
    sub = fmt % (len(trades), wins, nl, '+' if net >= 0 else '-', abs(net))
    fig.text(0.01, 1 - 0.5 / (5.6 * rows + 1.3), sub.replace('$', r'\$'), fontsize=9.5, color=TEXT2, ha='left',
             va='top', linespacing=1.5)
    fig.subplots_adjust(left=0.04, right=0.99, top=1 - 1.35 / (5.6 * rows + 1.3), bottom=0.05, wspace=0.13, hspace=0.3)
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    fig.savefig(a.out, dpi=140)
    print(os.path.normpath(a.out))


if __name__ == '__main__':
    main()
