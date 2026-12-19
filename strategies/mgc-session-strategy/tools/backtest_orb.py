#!/usr/bin/env python3
"""Backtest the MGC opening-range-breakout bot (ninjatrader/MGCOpeningRangeBreakout.cs)
on NinjaTrader 1-minute exports ("MGC 02-26.Last.txt" style: yyyyMMdd HHmmss;o;h;l;c;v).

    python3 backtest_orb.py "MGC 02-26.Last.txt" ["MGC 04-26.Last.txt" ...] [--tz UTC]

Export each contract only for the dates it was the front month, so files don't overlap.
--tz is the time zone of the timestamps in the file (NinjaTrader export: check where the
daily 17:00-18:00 New York break falls; UTC puts it at 22:00-23:00 in winter).

Same rules and fill model as the NinjaScript strategy:
  * 5-min bars built from the 1-min data, New York time; session VWAP from 18:00.
  * Opening range 08:20-08:50. First 5-min close at least 0.5 points outside it, on the right side of VWAP
    and of the 14-period EMA of the 5-min closes
    (08:50 to the New York session end, 10:00) is the day's only signal; skipped if the
    stop (range midpoint) is more than 12 points away, or on Mondays.
  * Size = floor($200 / (stop distance x $10)), max 10. Half off at +15 points, rest at
    +20 with breakeven after +15 (targets/size from the signal close, like NinjaTrader).
  * Entry at the next bar open + 1 tick; stops checked first inside each 1-minute bar
    (+1 tick slippage); $1 commission per contract round trip; flat at the New York end (10:00).
"""
import argparse
import pandas as pd

TICK, PV, FEE = 0.1, 10.0, 1.0
P = dict(range_start=820, range_end=850, last_entry=1000, flat=1000, max_stop=12.0, min_break=0.5,   # NY 07:00-10:00
         t1=15.0, t2=20.0, risk=200.0, max_qty=10, vwap_filter=True, ema_filter=True, ema_period=14,
         skip_monday=True)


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
    m5 = (df.set_index('et').groupby(['tday', pd.Grouper(freq='5min')])
          .agg(o=('o', 'first'), h=('h', 'max'), l=('l', 'min'), c=('c', 'last'), v=('v', 'sum')).dropna().reset_index())
    m5['hm'] = m5.et.dt.hour * 100 + m5.et.dt.minute
    tp = (m5.h + m5.l + m5.c) / 3
    m5['vwap'] = (tp * m5.v).groupby(m5.tday).cumsum() / m5.v.groupby(m5.tday).cumsum()
    m5['ema'] = m5.c.ewm(span=P['ema_period'], adjust=False).mean()    # same as NinjaTrader's EMA
    df['b5'] = df.et.dt.floor('5min')
    m1 = {k: g[['o', 'h', 'l']].values for k, g in df.groupby('b5')}
    return m5, m1


def signals(m5):
    out, notes = [], []
    for d, g in m5.groupby('tday'):
        rng = g[(g.hm >= P['range_start']) & (g.hm < P['range_end'])]
        if rng.empty:
            continue
        hi, lo = rng.h.max(), rng.l.min()
        mid = (hi + lo) / 2
        for i, b in g[(g.hm >= P['range_end']) & (g.hm < P['last_entry'])].iterrows():
            up = (b.c > hi + P['min_break'] and (not P['vwap_filter'] or b.c > b.vwap)   # decisive close only
                  and (not P['ema_filter'] or b.c > b.ema))
            dn = (b.c < lo - P['min_break'] and (not P['vwap_filter'] or b.c < b.vwap)
                  and (not P['ema_filter'] or b.c < b.ema))
            if not (up or dn):
                continue
            side = 'BUY' if up else 'SELL'
            dist = abs(b.c - mid)
            if P['skip_monday'] and b.et.weekday() == 0:
                notes.append((b.et, side + ' skipped: Monday'))
            elif dist > P['max_stop']:
                notes.append((b.et, f'{side} skipped: stop {dist:.1f} pts > {P["max_stop"]}'))
            else:
                out.append(dict(i=i, side=1 if up else -1, stop=mid))
            break
    return out, notes


def simulate(m5, m1, entries):
    trades = []
    for e in entries:
        i, side = e['i'], e['side']
        if i + 1 >= len(m5):
            continue
        sig, nxt = m5.iloc[i], m5.iloc[i + 1]
        ref, entry, stop = sig.c, nxt.o + side * TICK, e['stop']
        qty = min(P['max_qty'], int(P['risk'] // (abs(ref - stop) * PV)))
        if qty < 1:
            continue
        if qty >= 2:
            legs = [dict(q=(qty + 1) // 2, tgt=ref + side * P['t1'], open=True),
                    dict(q=qty - (qty + 1) // 2, tgt=ref + side * P['t2'], open=True)]
        else:
            legs = [dict(q=qty, tgt=ref + side * P['t1'], open=True)]
        be, pnl, j = False, 0.0, i + 1
        while j < len(m5) and any(x['open'] for x in legs):
            bar = m5.iloc[j]
            if bar.tday != sig.tday or (P['flat'] <= bar.hm < 1800):
                for x in legs:
                    if x['open']:
                        pnl += (bar.o - side * TICK - entry) * side * PV * x['q'] - FEE * x['q']
                        x['open'] = False
                break
            for (o, h, lo) in m1[bar.et]:
                for k, x in enumerate(legs):
                    if not x['open']:
                        continue
                    s = entry if (be and k == 1) else stop
                    if (side == 1 and lo <= s) or (side == -1 and h >= s):
                        px = min(s, o) - TICK if side == 1 else max(s, o) + TICK
                        pnl += (px - entry) * side * PV * x['q'] - FEE * x['q']
                        x['open'] = False
                    elif (side == 1 and h >= x['tgt']) or (side == -1 and lo <= x['tgt']):
                        pnl += (x['tgt'] - entry) * side * PV * x['q'] - FEE * x['q']
                        x['open'] = False
            if len(legs) == 2 and not be and ((side == 1 and bar.h >= ref + P['t1']) or (side == -1 and bar.l <= ref - P['t1'])):
                be = True
            j += 1
        trades.append(dict(day=sig.tday.strftime('%a %d %b %Y'), signal_bar=sig.et.strftime('%H:%M'),
                           side='BUY' if side == 1 else 'SELL', qty=qty, entry=round(entry, 1),
                           stop_pts=round(abs(ref - stop), 1), pnl=round(pnl, 2)))
    return pd.DataFrame(trades)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('files', nargs='+')
    ap.add_argument('--tz', default='UTC', help='time zone of the timestamps in the export (default UTC)')
    a = ap.parse_args()
    m5, m1 = load(a.files, a.tz)
    days = m5[(m5.hm >= P['range_start']) & (m5.hm < P['flat'])].tday.nunique()   # days with a New York session
    entries, notes = signals(m5)
    t = simulate(m5, m1, entries)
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
