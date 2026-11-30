"""ICT market-structure primitives: swings, fair value gaps and inverse FVGs.

All functions work on a list of 1-minute ``Bar`` objects and never look at
bars beyond the index they are told to stop at, so they are free of
look-ahead bias in the backtest.
"""
from __future__ import annotations

from dataclasses import dataclass
from typing import Optional, Sequence

from .models import Bar, Side


@dataclass(frozen=True)
class Swing:
    idx: int            # index of the pivot bar
    price: float
    confirmed_idx: int  # first bar index at which the pivot is known


class SwingTracker:
    """Incremental fractal swing detector.

    A swing high at bar ``j`` needs ``n`` bars on the left with strictly lower
    highs and ``n`` bars on the right with lower-or-equal highs. It is only
    confirmed once those ``n`` right-hand bars have closed.
    """

    def __init__(self, strength: int):
        self.n = strength
        self.highs: list[Swing] = []
        self.lows: list[Swing] = []

    def update(self, bars: Sequence[Bar]) -> None:
        i = len(bars) - 1
        j = i - self.n
        if j - self.n < 0:
            return
        c = bars[j]
        left = bars[j - self.n:j]
        right = bars[j + 1:i + 1]
        if all(c.high > b.high for b in left) and all(c.high >= b.high for b in right):
            self.highs.append(Swing(j, c.high, i))
        if all(c.low < b.low for b in left) and all(c.low <= b.low for b in right):
            self.lows.append(Swing(j, c.low, i))

    @staticmethod
    def _latest(swings: list[Swing], *, before_idx: Optional[int] = None,
                min_idx: Optional[int] = None, confirmed_by: Optional[int] = None) -> Optional[Swing]:
        for s in reversed(swings):
            if before_idx is not None and s.idx >= before_idx:
                continue
            if confirmed_by is not None and s.confirmed_idx > confirmed_by:
                continue
            if min_idx is not None and s.idx < min_idx:
                return None
            return s
        return None

    def latest_high(self, **kw) -> Optional[Swing]:
        return self._latest(self.highs, **kw)

    def latest_low(self, **kw) -> Optional[Swing]:
        return self._latest(self.lows, **kw)


@dataclass(frozen=True)
class Zone:
    """An entry zone (FVG, IFVG or BREAKER) for a trade in direction ``side``."""

    kind: str           # "FVG", "IFVG" or "BREAKER"
    side: Side          # direction of the trade this zone is used for
    top: float
    bottom: float
    formed_idx: int     # bar index where the gap's 3rd candle closed
    active_idx: int     # formed_idx for FVG, inversion bar for IFVG

    def entry_price(self, mode: str) -> float:
        if mode == "ce":
            return (self.top + self.bottom) / 2.0
        # "edge": first price reached on the retracement
        return self.bottom if self.side is Side.SHORT else self.top

    @property
    def far_edge(self) -> float:
        return self.top if self.side is Side.SHORT else self.bottom

    def invalidated_by(self, bar: Bar) -> bool:
        """A candle CLOSING through the far side of the zone kills it."""
        if self.side is Side.SHORT:
            return bar.close > self.top
        return bar.close < self.bottom


def _closed_through(bars: Sequence[Bar], zone: Zone, start: int, end: int) -> bool:
    for k in range(start, end + 1):
        if zone.invalidated_by(bars[k]):
            return True
    return False


def find_fvgs(bars: Sequence[Bar], side: Side, first_c1: int, upto: int,
              last_mid: Optional[int] = None) -> list[Zone]:
    """FVGs in the direction of ``side``, oldest first.

    The 1st candle must be at/after ``first_c1`` and the middle candle at/before
    ``last_mid`` (when given) - i.e. the gap lies in the leg from the swing to the
    MSS candle. The 3rd candle must have closed by ``upto``.
    Bearish FVG (for shorts): candle1.low > candle3.high, zone = [c3.high, c1.low].
    Bullish FVG (for longs):  candle1.high < candle3.low, zone = [c1.high, c3.low].
    Gaps already closed through (body close beyond the far edge) are dropped.
    """
    out: list[Zone] = []
    stop = upto if last_mid is None else min(upto, last_mid + 1)
    for j in range(max(first_c1 + 1, 1), stop):
        c1, c3 = bars[j - 1], bars[j + 1]
        if side is Side.SHORT and c1.low > c3.high:
            z = Zone("FVG", side, top=c1.low, bottom=c3.high, formed_idx=j + 1, active_idx=j + 1)
        elif side is Side.LONG and c1.high < c3.low:
            z = Zone("FVG", side, top=c3.low, bottom=c1.high, formed_idx=j + 1, active_idx=j + 1)
        else:
            continue
        if not _closed_through(bars, z, j + 2, upto):
            out.append(z)
    return out


def find_ifvgs(bars: Sequence[Bar], side: Side, extreme_idx: int, upto: int, lookback: int) -> list[Zone]:
    """Inverse FVGs usable for a trade in direction ``side``.

    For a SHORT: a *bullish* FVG that price later CLOSES below (bottom broken by
    a body close) after the sweep extreme. It flips into resistance.
    For a LONG: a *bearish* FVG that price later closes above.
    """
    out: list[Zone] = []
    for j in range(max(1, extreme_idx - lookback), upto):
        c1, c3 = bars[j - 1], bars[j + 1]
        if side is Side.SHORT and c1.high < c3.low:
            top, bottom = c3.low, c1.high
            broke = lambda b: b.close < bottom  # noqa: E731
        elif side is Side.LONG and c1.low > c3.high:
            top, bottom = c1.low, c3.high
            broke = lambda b: b.close > top  # noqa: E731
        else:
            continue
        inv_idx = None
        for k in range(max(j + 2, extreme_idx), upto + 1):
            if broke(bars[k]):
                inv_idx = k
                break
        if inv_idx is None:
            continue
        z = Zone("IFVG", side, top=top, bottom=bottom, formed_idx=j + 1, active_idx=inv_idx)
        if not _closed_through(bars, z, inv_idx + 1, upto):
            out.append(z)
    return out


def find_breaker(bars: Sequence[Bar], side: Side, ref_idx: int, mss_idx: int, upto: int,
                 lookback: int = 5) -> Optional[Zone]:
    """Breaker block left behind by the MSS.

    BUY : the swing high that the MSS candle closed above. The breaker is the last
          UP-close candle there before the drop into the sweep: starting at that swing
          high (or, if the swing candle is not an up-close, the nearest up-close candle
          before it, up to ``lookback`` candles back), the whole continuous run of
          up-close candles around it - the ones directly before it and the ones
          directly after it until the drop starts. Price ran down through it into the
          sweep, then back up through it, so it now acts as support.
    SELL: mirror image - the DOWN-close candle run at the swing low the MSS closed below.
    Zone = WICK TO WICK: highest high to lowest low of the run. A doji or an opposite
    candle ends the run. A body close through the far side of the zone after the MSS
    kills it.
    """
    if ref_idx < 0:
        return None

    def same(b: Bar) -> bool:
        return b.close > b.open if side is Side.LONG else b.close < b.open

    for j in range(ref_idx, max(-1, ref_idx - lookback - 1), -1):
        if not same(bars[j]):
            continue
        first, last = j, j
        while first - 1 >= 0 and same(bars[first - 1]):
            first -= 1
        while last + 1 < mss_idx and same(bars[last + 1]):
            last += 1
        run = bars[first:last + 1]
        z = Zone("BREAKER", side, top=max(b.high for b in run), bottom=min(b.low for b in run),
                 formed_idx=first, active_idx=mss_idx)
        return None if _closed_through(bars, z, mss_idx + 1, upto) else z
    return None


@dataclass(frozen=True)
class ZoneChoice:
    entry_zone: Zone
    first_fvg: Optional[Zone] = None   # marked on the chart
    last_fvg: Optional[Zone] = None    # marked on the chart
    breaker: Optional[Zone] = None     # set when the breaker block is the entry


def find_entry_zone(bars: Sequence[Bar], side: Side, extreme_idx: int, mss_idx: int, upto: int,
                    *, lookback: int, stop_price: float, fvg_pick: str = "last",
                    ref_idx: int = -1, use_breaker: bool = False,
                    breaker_lookback: int = 5, breaker_mode: str = "ce") -> Optional[ZoneChoice]:
    """Pick the zone to enter from after an MSS.

    * FVGs: only gaps between the swing (sweep extreme) and the MSS candle count.
      The first and the last of them are reported; the entry uses ``fvg_pick``.
    * Breaker block (wick to wick): if its entry price (``breaker_mode``: "ce" = 50%,
      "edge" = first touch) lies BELOW that FVG (buy) / ABOVE it (sell), price
      reaches the FVG first and the breaker entry after it - the entry moves to the
      breaker.
    * Only if NO FVG is present: the newest valid IFVG (on a tie, the one price
      reaches first on the retracement).
    Zones beyond the stop (the sweep extreme) are ignored.
    """
    def ok(z: Zone) -> bool:
        if side is Side.SHORT:
            return z.top <= stop_price
        return z.bottom >= stop_price

    fvgs = [z for z in find_fvgs(bars, side, extreme_idx, upto, last_mid=mss_idx) if ok(z)]
    if fvgs:
        first, last = fvgs[0], fvgs[-1]
        fvg = last if fvg_pick == "last" else first
        if use_breaker:
            brk = find_breaker(bars, side, ref_idx, mss_idx, upto, breaker_lookback)
            if brk is not None and ok(brk):
                e = brk.entry_price(breaker_mode)
                beyond = e <= fvg.bottom if side is Side.LONG else e >= fvg.top
                if beyond:
                    return ZoneChoice(brk, first, last, brk)
        return ZoneChoice(fvg, first, last)

    def key(z: Zone):
        near = -z.bottom if side is Side.SHORT else z.top
        return (z.active_idx, near)

    ifvgs = [z for z in find_ifvgs(bars, side, extreme_idx, upto, lookback) if ok(z)]
    return ZoneChoice(max(ifvgs, key=key)) if ifvgs else None
