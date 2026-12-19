#!/usr/bin/env python3
"""Backtest the MGC opening-range-breakout bot (ninjatrader/MGCOpeningRangeBreakout.cs)
on NinjaTrader 1-minute exports ("MGC 02-26.Last.txt" style: yyyyMMdd HHmmss;o;h;l;c;v).

    python3 backtest_orb.py "MGC 02-26.Last.txt" ["MGC 04-26.Last.txt" ...] [--tz UTC]

Export each contract only for the dates it was the front month, so files don't overlap.
--tz is the time zone of the timestamps in the file (NinjaTrader export: check where the
daily 17:00-18:00 New York break falls; UTC puts it at 22:00-23:00 in winter).

Same rules and fill model as the NinjaScript strategy:
  * 15-min bars built from the 1-min data, New York time; session VWAP from 18:00.
  * Opening range 08:30-09:00. First 15-min close at least 0.5 points outside it, on the right side of VWAP,
    in the top 40% of its candle for a buy (bottom 40% for a sell), and with the 5-day trend
    (buys only above the close of 5 trading days ago, sells only below it)
    (09:00 to the New York session end, 10:00) is the day's only signal.
  * Entry: a limit order at the broken range edge (buy at the range high, sell at the range low),
    working from the next bar until price trades through it (filled) or 10:00 (cancelled). With limit_entry=False: at market, the next bar open + 1 tick.
  * Skipped if the stop (range midpoint) is more than 12 points from the entry, or on Mondays.
  * Size = 2 contracts (fixed_qty=0: floor($200 / (stop distance x $10)), max 10). Half off at +10 points, rest at
    +20; once target 1 has filled the runner's stop moves to entry + 1 point (from the limit price, or the
    signal close at market).
  * Stops checked first inside each 1-minute bar (+1 tick slippage); $1 commission per
    contract round trip; all positions closed at 11:30 New York time.
"""
import argparse
import pandas as pd

TICK, PV, FEE = 0.1, 10.0, 1.0
P = dict(bar=15, range_start=830, range_end=900, last_entry=1000, flat=1130, max_stop=12.0, min_break=0.5,   # NY 07:00-10:00
         t1=10.0, t2=20.0, risk=200.0, max_qty=10, vwap_filter=True, skip_monday=True,
         limit_entry=True, strong_close=0.6, trend_days=5,
         fixed_qty=2, be_plus=1.0)


def load(files, tz):
    df = pd.concat([pd.read_csv(f, sep=';', header=None, names=['ts', 'o', 'h', 'l', 'c', 'v']) for f in files])
    df['ts'] = pd.to_datetime(df['ts'], format='%Y%m%d %H%M%S')
    df = df.drop_duplicates('ts').sort_values('ts')
    opn = (df.ts - pd.Timedelta(minutes=1)).dt.tz_localize(tz)          # bars are stamped with their close time
    df['et'] = opn.dt.tz_convert('America/New_York').dt.tz_localize(None)
    t = df.et.dt.hour * 100 + df.et.dt.minute
    wd = df.et.dt.weekday
    df = df[~((t >= 1700) & (t < 1800)) & (wd != 5) & ~((wd == 6) & (t < 1800))].copy()
    df['tday'] = (df.et + pd.Timedelta(hours=6)).dt.normalize()        # CME trading day starts 18:00 New York
    m5 = (df.set_index('et').groupby(['tday', pd.Grouper(freq=f"{P['bar']}min")])   # candles of P['bar'] minutes
          .agg(o=('o', 'first'), h=('h', 'max'), l=('l', 'min'), c=('c', 'last'), v=('v', 'sum')).dropna().reset_index())
    m5['hm'] = m5.et.dt.hour * 100 + m5.et.dt.minute
    tp = (m5.h + m5.l + m5.c) / 3
    m5['vwap'] = (tp * m5.v).groupby(m5.tday).cumsum() / m5.v.groupby(m5.tday).cumsum()
    df['b5'] = df.et.dt.floor(f"{P['bar']}min")
    m1 = {k: g[['o', 'h', 'l']].values for k, g in df.groupby('b5')}
    return m5, m1


def signals(m5):
    out, notes = [], []
    size = m5.groupby('tday').size()
    days = sorted(size[size >= 12].index)                               # ignore stray holiday bars
    closes = m5.groupby('tday').c.last()                                # close of each trading day
    for d, g in m5.groupby('tday'):
        if d not in days:
            continue
        k = days.index(d)
        n = P['trend_days']
        ref = closes[days[k - n]] if n > 0 and k >= n else None         # close n trading days ago
        rng = g[(g.hm >= P['range_start']) & (g.hm < P['range_end'])]
        if rng.empty:
            continue
        hi, lo = rng.h.max(), rng.l.min()
        mid = (hi + lo) / 2
        for i, b in g[(g.hm >= P['range_end']) & (g.hm < P['last_entry'])].iterrows():
            end = b.et + pd.Timedelta(minutes=P['bar'])
            if P['limit_entry'] and end.hour * 100 + end.minute >= P['last_entry']:
                break                                   # last candle: too late for a limit, as in the bot
            loc = (b.c - b.l) / (b.h - b.l) if b.h > b.l else 0.5               # 1 = closed at the high
            up = (b.c > hi + P['min_break'] and (not P['vwap_filter'] or b.c > b.vwap)   # decisive, strong close only
                  and loc >= P['strong_close'] and (ref is None or b.c > ref))         # with the trend
            dn = (b.c < lo - P['min_break'] and (not P['vwap_filter'] or b.c < b.vwap)
                  and 1 - loc >= P['strong_close'] and (ref is None or b.c < ref))
            if not (up or dn):
                continue
            side = 'BUY' if up else 'SELL'
            ref = (hi if up else lo) if P['limit_entry'] else b.c     # limit at the broken range edge
            dist = abs(ref - mid)
            if P['skip_monday'] and b.et.weekday() == 0:
                notes.append((b.et, side + ' skipped: Monday'))
            elif dist > P['max_stop']:
                notes.append((b.et, f'{side} skipped: stop {dist:.1f} pts > {P["max_stop"]}'))
            else:
                out.append(dict(i=i, side=1 if up else -1, stop=mid, ref=ref))
            break
    return out, notes


def fill_limit(m5, m1, i, side, px):
    """Limit at px, working from bar i+1: (bar, minute, fill price) or (None, why it was cancelled)."""
    tday, j = m5.iloc[i].tday, i + 1
    while j < len(m5):
        bar = m5.iloc[j]
        if bar.tday != tday or bar.hm >= P['last_entry']:
            return None, 'session end'
        for k, (o, h, lo) in enumerate(m1[bar.et]):
            if (side == 1 and lo < px - 1e-9) or (side == -1 and h > px + 1e-9):   # traded through
                return (j, k, min(px, o) if side == 1 else max(px, o)), None
        j += 1
    return None, 'end of data'


def simulate(m5, m1, entries):
    trades, cancels = [], []
    for e in entries:
        i, side = e['i'], e['side']
        if i + 1 >= len(m5):
            continue
        sig, stop = m5.iloc[i], e['stop']
        ref = e['ref']
        qty = P['fixed_qty'] or min(P['max_qty'], int(P['risk'] // (abs(ref - stop) * PV)))
        if qty < 1:
            continue
        if P['limit_entry']:
            f, why = fill_limit(m5, m1, i, side, ref)
            if f is None:
                cancels.append((sig.et, f"{'BUY' if side == 1 else 'SELL'} limit @ {ref} cancelled: {why}"))
                continue
            j0, k0, entry = f
        else:
            j0, k0, entry = i + 1, -1, m5.iloc[i + 1].o + side * TICK
        if qty >= 2:
            legs = [dict(q=(qty + 1) // 2, tgt=ref + side * P['t1'], open=True),
                    dict(q=qty - (qty + 1) // 2, tgt=ref + side * P['t2'], open=True)]
        else:
            legs = [dict(q=qty, tgt=ref + side * P['t1'], open=True)]
        be, be_px, pnl, j = False, None, 0.0, j0
        while j < len(m5) and any(x['open'] for x in legs):
            bar = m5.iloc[j]
            if bar.tday != sig.tday or (P['flat'] <= bar.hm < 1800):
                for x in legs:
                    if x['open']:
                        pnl += (bar.o - side * TICK - entry) * side * PV * x['q'] - FEE * x['q']
                        x['open'] = False
                break
            for mi, (o, h, lo) in enumerate(m1[bar.et]):
                if j == j0 and mi <= k0:
                    continue                  # stops and targets from the minute after the fill
                for k, x in enumerate(legs):
                    if not x['open']:
                        continue
                    s = be_px if (be and k == 1) else stop
                    if (side == 1 and lo <= s) or (side == -1 and h >= s):
                        px = min(s, o) - TICK if side == 1 else max(s, o) + TICK
                        pnl += (px - entry) * side * PV * x['q'] - FEE * x['q']
                        x['open'] = False
                    elif (side == 1 and h >= x['tgt']) or (side == -1 and lo <= x['tgt']):
                        pnl += (x['tgt'] - entry) * side * PV * x['q'] - FEE * x['q']
                        x['open'] = False
            if len(legs) == 2 and not be and not legs[0]['open'] and legs[1]['open']:
                be = True                     # target 1 filled: runner stop to breakeven + be_plus from the next bar
                be_px = entry + side * P['be_plus']
                if (side == 1 and bar.c <= be_px + TICK) or (side == -1 and bar.c >= be_px - TICK):
                    be_px = entry             # price already at the lock-in level: plain breakeven
            j += 1
        trades.append(dict(day=sig.tday.strftime('%a %d %b %Y'), signal_bar=sig.et.strftime('%H:%M'),
                           side='BUY' if side == 1 else 'SELL', qty=qty, entry=round(entry, 1),
                           stop_pts=round(abs(ref - stop), 1), pnl=round(pnl, 2)))
    return pd.DataFrame(trades), cancels


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('files', nargs='+')
    ap.add_argument('--tz', default='UTC', help='time zone of the timestamps in the export (default UTC)')
    a = ap.parse_args()
    m5, m1 = load(a.files, a.tz)
    days = m5[(m5.hm >= P['range_start']) & (m5.hm < P['last_entry'])].tday.nunique()   # days with a New York session
    entries, notes = signals(m5)
    t, cancels = simulate(m5, m1, entries)
    notes = sorted(notes + cancels)
    print(f'{days} New York sessions, {m5.et.min():%d %b %Y} - {m5.et.max():%d %b %Y} (New York time)\n')
    for when, n in notes:
        print(f'  {when:%a %d %b %H:%M}  {n}')
    print()
    if t.empty:
        print('No trades.')
        return
    print(t.to_string(index=False))
    wins, net = (t.pnl > 0).sum(), t.pnl.sum()
    gross_win, gross_loss = t.pnl[t.pnl > 0].sum(), -t.pnl[t.pnl < 0].sum()
    print(f'\ntrades {len(t)}  wins {wins} ({wins / len(t):.0%})  net ${net:,.0f}  '
          f'profit factor {gross_win / gross_loss if gross_loss else float("inf"):.2f}')
    print(f'buys ${t[t.side == "BUY"].pnl.sum():,.0f} ({(t.side == "BUY").sum()})   '
          f'sells ${t[t.side == "SELL"].pnl.sum():,.0f} ({(t.side == "SELL").sum()})')
    print(f'pace: ${net / days * 21:,.0f} per 21 trading days (about one month)')


if __name__ == '__main__':
    main()
