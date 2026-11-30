from datetime import timedelta

from ictbot.models import Bar, Side
from ictbot.structure import SwingTracker, find_breaker, find_entry_zone, find_fvgs, find_ifvgs
from scenarios import at


def bars_from(rows):
    t0 = at(10, 0)
    return [Bar(t0 + timedelta(minutes=i), o, h, l, c) for i, (o, h, l, c) in enumerate(rows)]


def test_swing_needs_n_bars_each_side_and_confirms_late():
    rows = [(10, 11, 9, 10), (10, 12, 8, 11), (11, 15, 10, 14), (14, 14.5, 11, 12), (12, 13, 10.5, 11)]
    bars = bars_from(rows)
    sw = SwingTracker(2)
    for k in range(1, len(bars) + 1):
        sw.update(bars[:k])
    assert [(s.idx, s.price, s.confirmed_idx) for s in sw.highs] == [(2, 15, 4)]
    assert sw.lows == []


def test_bearish_fvg_and_closed_through_fvg_is_dropped():
    rows = [(20, 21, 19, 19.5), (19.5, 19.6, 15, 15.5), (15.5, 16, 14, 14.5), (14.5, 15, 13, 14)]
    bars = bars_from(rows)
    (z,) = find_fvgs(bars, Side.SHORT, 0, 3)
    assert (z.bottom, z.top, z.kind) == (16, 19, "FVG")
    bars.append(Bar(bars[-1].end, 14, 19.5, 14, 19.25))  # body close above the gap top
    assert find_fvgs(bars, Side.SHORT, 0, 4) == []


def test_ifvg_short_is_bullish_gap_closed_below_after_the_sweep():
    rows = [
        (10, 11, 9, 10.5),    # 0 c1  high 11
        (10.5, 14, 10.5, 13.5),
        (13.5, 15, 12, 14.5),  # 2 c3  low 12 -> bullish FVG [11, 12]
        (14.5, 18, 14, 17),    # 3 sweep extreme 18
        (17, 17.5, 12.5, 13),
        (13, 13.2, 10, 10.2),  # 5 closes below 11 -> inverted
    ]
    bars = bars_from(rows)
    (z,) = find_ifvgs(bars, Side.SHORT, extreme_idx=3, upto=5, lookback=30)
    assert (z.kind, z.bottom, z.top, z.active_idx) == ("IFVG", 11, 12, 5)
    assert z.entry_price("edge") == 11 and z.entry_price("ce") == 11.5
    picked = find_entry_zone(bars, Side.SHORT, 3, 4, 5, lookback=30, stop_price=18).entry_zone
    # bars 3-5 also leave a bearish FVG [13.2, 14]: an FVG always wins over an IFVG
    assert (picked.kind, picked.bottom, picked.top) == ("FVG", 13.2, 14)
    no_fvg = bars[:5] + [Bar(bars[5].ts, 13, 14.5, 10, 10.2)]  # wick fills that FVG
    picked = find_entry_zone(no_fvg, Side.SHORT, 3, 4, 5, lookback=30, stop_price=18).entry_zone
    assert (picked.kind, picked.bottom, picked.top) == ("IFVG", 11, 12)
    assert find_entry_zone(bars, Side.SHORT, 3, 4, 5, lookback=30, stop_price=11.5) is None


def test_fvgs_after_the_mss_candle_are_not_part_of_the_leg():
    rows = [(20, 21, 19, 19.5), (19.5, 19.6, 15, 15.5), (15.5, 16, 14, 14.5),   # FVG [16, 19], middle = 1
            (14.5, 15, 13, 13.5), (13.5, 13.6, 10, 10.5), (10.5, 11, 9, 9.5)]    # FVG [11, 13], middle = 4
    bars = bars_from(rows)
    # three gaps in the leg: [16, 19] (first), [13.6, 14] (middle), [11, 13] (last)
    assert [(z.bottom, z.top) for z in find_fvgs(bars, Side.SHORT, 0, 5)] == [(16, 19), (13.6, 14), (11, 13)]
    assert [(z.bottom, z.top) for z in find_fvgs(bars, Side.SHORT, 0, 5, last_mid=2)] == [(16, 19)]
    ch = find_entry_zone(bars, Side.SHORT, 0, 4, 5, lookback=30, stop_price=21)
    assert (ch.first_fvg.bottom, ch.last_fvg.bottom, ch.entry_zone.bottom) == (16, 11, 11)  # middle one ignored


def test_breaker_is_last_up_close_candle_at_the_broken_swing_high():
    rows = [(10, 12, 9.5, 11.5),   # 0 up-close
            (11.5, 13, 11, 12.5),  # 1 up-close (last one before the swing high)
            (12.5, 14, 12, 12.2),  # 2 swing high (down-close)
            (12.2, 12.3, 8, 8.5),  # 3 sweep low
            (8.5, 15, 8.4, 14.5),  # 4 MSS: closes above 14
            (14.5, 14.8, 12.8, 13)]
    bars = bars_from(rows)
    z = find_breaker(bars, Side.LONG, ref_idx=2, mss_idx=4, upto=5)
    # candles 0 and 1 are both up-close -> one breaker, wick to wick 9.5 .. 13
    assert (z.kind, z.bottom, z.top, z.formed_idx) == ("BREAKER", 9.5, 13, 0)
    assert z.entry_price("ce") == 11.25            # 50% of the wick-to-wick range
    assert z.entry_price("edge") == 13             # first touch: the top wick
    bars.append(Bar(bars[-1].end, 13, 13, 9.2, 9.3))  # body close below the breaker's low
    assert find_breaker(bars, Side.LONG, 2, 4, 6) is None


def test_breaker_joins_consecutive_candles_of_the_same_type():
    rows = [(9, 9.5, 8, 8.2),      # 0 down-close: ends the run
            (8.2, 10.6, 8, 10.5),  # 1 up-close  \
            (10.5, 12, 10, 11.5),  # 2 up-close   > one breaker: bodies 8.2 .. 12.5
            (11.5, 13, 11, 12.5),  # 3 up-close  /
            (12.5, 14, 12, 12.2),  # 4 swing high (down-close)
            (12.2, 12.3, 7, 7.5),  # 5 sweep low
            (7.5, 15, 7.4, 14.5)]  # 6 MSS
    z = find_breaker(bars_from(rows), Side.LONG, ref_idx=4, mss_idx=6, upto=6)
    # wick to wick: lowest low 8, highest high 13 of candles 1-3
    assert (z.bottom, z.top, z.formed_idx) == (8, 13, 1)
    assert (z.entry_price("ce"), z.entry_price("edge")) == (10.5, 13)
    # sell side is the mirror image
    from scenarios import mirror
    zs = find_breaker(mirror(bars_from(rows), 10), Side.SHORT, ref_idx=4, mss_idx=6, upto=6)
    assert (zs.bottom, zs.top, zs.formed_idx) == (7, 12, 1)
    assert (zs.entry_price("ce"), zs.entry_price("edge")) == (9.5, 7)


def test_breaker_includes_same_type_candles_right_after_the_swing():
    rows = [(9, 9.5, 8, 8.2),      # 0 down-close
            (8.2, 12, 8, 11.5),    # 1 up-close: the swing high candle
            (11.5, 11.8, 11, 11.7),  # 2 up-close, lower high: last up candle before the drop
            (11.7, 11.8, 9, 9.2),  # 3 down-close: the drop starts
            (9.2, 9.4, 7, 7.5),    # 4 sweep low
            (7.5, 12.5, 7.4, 12.4)]  # 5 MSS: closes above 12
    z = find_breaker(bars_from(rows), Side.LONG, ref_idx=1, mss_idx=5, upto=5)
    assert (z.bottom, z.top, z.formed_idx) == (8, 12, 1)   # candles 1 and 2, wick to wick
