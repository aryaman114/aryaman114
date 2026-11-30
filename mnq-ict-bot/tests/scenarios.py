"""Hand-built 1m price paths that exercise each rule of the strategy."""
from __future__ import annotations

from datetime import date, datetime, timedelta
from zoneinfo import ZoneInfo

from ictbot.models import Bar

NY = ZoneInfo("America/New_York")
DAY = date(2026, 11, 30)


def at(h: int, m: int, day: date = DAY) -> datetime:
    return datetime(day.year, day.month, day.day, h, m, tzinfo=NY)


def zigzag(start: datetime, end: datetime, lo: float, hi: float, period: int = 80) -> list[Bar]:
    """Slow triangle wave strictly inside [lo, hi] (step <= 1pt, so no FVGs)."""
    out, k, t = [], 0, start
    prev = lo
    while t < end:
        ph = (k % period) / period
        tri = 1 - abs(2 * ph - 1)
        c = round((lo + 1 + (hi - lo - 2) * tri) * 4) / 4
        o = prev
        out.append(Bar(t, o, max(o, c) + 0.75, min(o, c) - 0.75, c))
        prev, k, t = c, k + 1, t + timedelta(minutes=1)
    return out


def flat(start: datetime, end: datetime, price: float) -> list[Bar]:
    out, t = [], start
    while t < end:
        out.append(Bar(t, price, price + 1, price - 1, price))
        t += timedelta(minutes=1)
    return out


def explicit(rows, day: date = DAY) -> list[Bar]:
    return [Bar(at(h, m, day), o, hi, lo, c) for (h, m, o, hi, lo, c) in rows]


def override(bars: list[Bar], when: datetime, *, high=None, low=None) -> None:
    for i, b in enumerate(bars):
        if b.ts == when:
            bars[i] = Bar(b.ts, b.open, high if high is not None else b.high,
                          low if low is not None else b.low, b.close)


def merge(*parts: list[Bar]) -> list[Bar]:
    by_ts: dict = {}
    for p in parts:
        for b in p:
            by_ts[b.ts] = b
    return [by_ts[k] for k in sorted(by_ts)]


def mirror(bars: list[Bar], pivot: float) -> list[Bar]:
    """Reflect prices around ``pivot`` - turns a short scenario into a long one."""
    f = lambda x: 2 * pivot - x  # noqa: E731
    return [Bar(b.ts, f(b.open), f(b.low), f(b.high), f(b.close)) for b in bars]


# --------------------------------------------------------------------------
# Setup A: 7-10 range [20000, 20050]; 10:00 5m candle sweeps 20050 to 20070
# and closes at 20040; 10:05 1m closes 20012 through the 20020 swing low (MSS);
# bearish FVG [20020, 20038]; retrace fills a sell at its midpoint 20029.
# --------------------------------------------------------------------------
A_CORE = [
    (9, 55, 20035, 20038, 20030, 20031),
    (9, 56, 20031, 20033, 20025, 20027),
    (9, 57, 20027, 20029, 20020, 20024),  # swing low 20020
    (9, 58, 20024, 20030, 20022, 20029),
    (9, 59, 20029, 20034, 20028, 20033),
    (10, 0, 20033, 20045, 20032, 20044),
    (10, 1, 20044, 20058, 20043, 20057),
    (10, 2, 20057, 20070, 20048, 20060),  # sweep high 20070
    (10, 3, 20060, 20065, 20040, 20050),
    (10, 4, 20050, 20052, 20038, 20040),  # 5m closes 20040 inside the range
    (10, 5, 20040, 20041, 20010, 20012),  # MSS: body close below 20020
    (10, 6, 20012, 20020, 20000, 20005),  # FVG [20020, 20038]
    (10, 7, 20005, 20015, 20001, 20010),
    (10, 8, 20010, 20030, 20008, 20018),  # retrace -> sell at FVG midpoint 20029 fills
]


def a_base() -> list[Bar]:
    pre = zigzag(at(7, 0), at(9, 55), 20005, 20045)
    override(pre, at(7, 30), high=20050)
    override(pre, at(7, 45), low=20000)
    return pre + explicit(A_CORE)


def a_short_target() -> list[Bar]:
    rows = [(10, 9, 20018, 20020, 20004, 20006)]
    o = 20006
    for m in range(10, 17):
        c = o - 12
        rows.append((10, m, o, o + 2, c - 2, c))
        o = c
    bars = merge(a_base(), explicit(rows))
    return merge(bars, flat(at(10, 17), at(12, 15), 19922))


def a_short_pullback() -> list[Bar]:
    """After entry price dips, then closes back above a lower swing high (20003).
    There is no MSS exit: the trade is held until 11:59."""
    rows = [
        (10, 9, 20018, 20019, 19996, 19998),
        (10, 10, 19998, 19999, 19990, 19992),
        (10, 11, 19992, 19996, 19988, 19994),
        (10, 12, 19994, 20003, 19993, 20000),  # lower swing high 20003
        (10, 13, 20000, 20001, 19990, 19991),
        (10, 14, 19991, 19994, 19985, 19987),
        (10, 15, 19987, 19990, 19984, 19989),
        (10, 16, 19989, 20012, 19988, 20008),  # closes above 20003: no early exit
    ]
    return merge(a_base(), explicit(rows), flat(at(10, 17), at(12, 15), 20008))


def a_short_time_exit() -> list[Bar]:
    return merge(a_base(), flat(at(10, 9), at(12, 15), 20015))


def a_short_ifvg_only() -> list[Bar]:
    """No FVG after the MSS (the 10:06 wick fills it), so the bot must fall back
    to an IFVG: a bullish gap from the run-up that the 10:05 MSS candle closed below."""
    bars = a_short_target()
    override(bars, at(10, 6), high=20039)
    override(bars, at(10, 8), high=20031)
    return bars


def a_short_breaker() -> list[Bar]:
    """The last FVG [20015, 20022] sits BELOW the bearish breaker: the run of
    down-close candles 9:55-9:57 (wick to wick 20020-20038) ending at the swing low
    the MSS broke. Sell at its 50%: 20029, above the FVG."""
    bars = a_short_target()
    override(bars, at(10, 4), low=20022)
    override(bars, at(10, 6), high=20015)
    return bars


def a_short_runup_reversal() -> list[Bar]:
    """Sell fills at 20029 (10:08), runs to 19975 (+54 pts), then rallies back to 20035.
    The stop is fixed at 20070, so the trade is still open at 11:59."""
    rows = [
        (10, 9, 20018, 20020, 20000, 20002),
        (10, 10, 20002, 20004, 19985, 19988),
        (10, 11, 19988, 19990, 19975, 19980),
        (10, 12, 19980, 20000, 19978, 19998),
        (10, 13, 19998, 20035, 19996, 20030),
    ]
    return merge(a_base(), explicit(rows), flat(at(10, 14), at(12, 15), 20030))


def a_short_wide_stop() -> list[Bar]:
    bars = a_short_target()
    override(bars, at(10, 2), high=20200)
    return bars


# --------------------------------------------------------------------------
# Setup B: 8am candle [20000, 20050]; 9am candle sweeps to 20070 at 9:18;
# 9:35 closes 20018 through the 20030 swing low. The leg 9:18 -> 9:35 has
# FVGs [20053, 20058] (first), [20046, 20050] and [20025, 20040] (last);
# the B order only goes in at 10:00, after the 9am candle closed inside the 8am range;
# the retrace fills a sell at 20032.5 (last FVG midpoint) at 10:02.
# --------------------------------------------------------------------------
def b_base(day: date = DAY) -> list[Bar]:
    pre = zigzag(at(7, 0, day), at(9, 0, day), 20005, 20045)
    override(pre, at(8, 20, day), high=20050)
    override(pre, at(8, 40, day), low=20000)
    rows = [
        (9, 11, 20035, 20036, 20033, 20034),
        (9, 12, 20034, 20035, 20032, 20033),
        (9, 13, 20033, 20034, 20030, 20032),  # swing low 20030
        (9, 14, 20032, 20040, 20031, 20039),
        (9, 15, 20039, 20048, 20038, 20047),
        (9, 16, 20047, 20055, 20046, 20054),  # sweeps the 8am high
        (9, 17, 20054, 20062, 20052, 20060),
        (9, 18, 20060, 20070, 20058, 20062),  # extreme 20070
        (9, 19, 20062, 20064, 20050, 20052),
        (9, 20, 20052, 20053, 20044, 20045),
        (9, 34, 20045, 20046, 20040, 20041),
        (9, 35, 20041, 20042, 20015, 20018),  # MSS after 9:30
        (9, 36, 20018, 20025, 20008, 20010),  # FVG [20025, 20040]
    ]
    # 9:37-9:59 drifts at 20006: the 9am candle closes INSIDE the 8am range (20006)
    return merge(pre, flat(at(9, 0, day), at(9, 11, day), 20035),
                 flat(at(9, 21, day), at(9, 34, day), 20045),
                 flat(at(9, 37, day), at(10, 0, day), 20006),
                 explicit(rows, day))


def b_short_target(day: date = DAY) -> list[Bar]:
    """B sell order goes in at 10:00 (after the 9am close), fills 20032.5 at 10:02,
    target = 8am low 20000 reached at 10:05."""
    rows = [
        (10, 0, 20006, 20012, 20005, 20011),
        (10, 1, 20011, 20020, 20010, 20019),
        (10, 2, 20019, 20034, 20017, 20022),  # fills sell at the last FVG's midpoint 20032.5
        (10, 3, 20022, 20023, 20015, 20016),
    ]
    o = 20016
    for m in range(4, 7):
        c = o - 12
        rows.append((10, m, o, o + 2, c - 2, c))
        o = c
    return merge(b_base(day), explicit(rows, day), flat(at(10, 7, day), at(12, 15, day), o))


def b_short_9am_closes_outside() -> list[Bar]:
    """Same setup, but the 9am candle closes at 20055 - above the 8am high -> no B trade."""
    bars = b_short_target()
    for k, b in enumerate(bars):
        if b.ts == at(9, 59):
            bars[k] = Bar(b.ts, 20006, 20056, 20005, 20055)
    return bars


def b_mss_before_930() -> list[Bar]:
    bars = [b for b in b_short_target() if not (at(9, 21) <= b.ts < at(9, 49))]
    rows = [(9, 25, 20045, 20046, 20015, 20018)]  # structure breaks at 9:25 - too early
    return merge(bars, flat(at(9, 21), at(9, 25), 20045), explicit(rows),
                 flat(at(9, 26), at(9, 49), 20020))


def b_short_wide_9am() -> list[Bar]:
    """Setup B sell where the 9am candle spikes to 20200: stop 167.5 pts away -> ignored."""
    bars = b_short_target()
    override(bars, at(9, 18), high=20200)
    return bars


def b_short_9am_127() -> list[Bar]:
    """Setup B sell where the 9am candle high is 20160: stop 127.5 pts from the entry."""
    bars = b_short_target()
    override(bars, at(9, 18), high=20160)
    return bars


def a_short_new_fvg() -> list[Bar]:
    """A sell: FVG [20020, 20038] (entry 20029) is never reached. Price keeps falling and
    prints a new FVG [19985, 19995] at 10:09 -> the order moves to 19990 and fills at 10:10."""
    rows = [
        (10, 7, 20005, 20011, 19995, 19996),
        (10, 8, 19996, 20001, 19975, 19977),
        (10, 9, 19977, 19985, 19970, 19980),  # 10:07 low 19995 > 10:09 high 19985 -> new FVG
        (10, 10, 19980, 19992, 19978, 19988),  # retrace to 19990 -> filled
    ]
    o = 19988
    for m in range(11, 19):
        c = o - 12
        rows.append((10, m, o, o + 2, c - 2, c))
        o = c
    base = [b for b in a_base() if b.ts < at(10, 7)]
    return merge(base, explicit(rows), flat(at(10, 19), at(12, 15), o))


def a_short_new_ifvg() -> list[Bar]:
    """A sell: FVG entry 20029 not reached. Price bounces (bullish gap 20011-20012 at
    10:09) and 10:10 closes below it -> IFVG; the order moves to its starting point
    20011 and fills at 10:11. No new bearish FVG forms in between."""
    rows = [
        (10, 7, 20005, 20011, 19990, 19992),
        (10, 8, 19992, 20003, 19991, 20002),
        (10, 9, 20002, 20018, 20012, 20016),   # 10:07 high 20011 < 10:09 low 20012 -> bullish gap
        (10, 10, 20016, 20017, 19995, 19998),  # body closes below 20011 -> IFVG
        (10, 11, 19998, 20013, 19996, 20000),  # touches 20011 -> sell filled
    ]
    o = 20000
    for m in range(12, 20):
        c = o - 12
        rows.append((10, m, o, o + 2, c - 2, c))
        o = c
    base = [b for b in a_base() if b.ts < at(10, 7)]
    return merge(base, explicit(rows), flat(at(10, 20), at(12, 15), o))


def a_short_ifvg_wide_stop() -> list[Bar]:
    """IFVG entry (20019) with the sweep high at 20200 (181 pts away)."""
    bars = a_short_ifvg_only()
    override(bars, at(10, 2), high=20200)
    return bars


def a_short_new_ifvg_wide_stop() -> list[Bar]:
    """Order moved to the new IFVG (20011) with the sweep high at 20200 (189 pts away)."""
    bars = a_short_new_ifvg()
    override(bars, at(10, 2), high=20200)
    return bars


# --------------------------------------------------------------------------
# Setup C: 10:00-12:00 range built live. The rally makes the range high 20060 at
# 10:05. The last swing low before it is 20010 (10:03). 10:08 closes 20004 below it:
# the MSS. FVGs between the swing and the MSS: 20024-20040 (first) and 20012-20020
# (last, made by the MSS candle) -> SELL at its midpoint 20016, filled at 10:11.
# Stop = range high 20060 (44 pts), target 20016 - 130 = 19886, reached at 10:22.
# --------------------------------------------------------------------------
def c_short_target() -> list[Bar]:
    rows = [
        (10, 0, 20000, 20015, 19998, 20014),
        (10, 1, 20014, 20030, 20013, 20028),
        (10, 2, 20028, 20032, 20020, 20030),
        (10, 3, 20024, 20025, 20010, 20014),   # swing low 20010
        (10, 4, 20014, 20040, 20012, 20038),
        (10, 5, 20038, 20060, 20036, 20055),   # range high 20060
        (10, 6, 20055, 20057, 20040, 20042),
        (10, 7, 20042, 20044, 20020, 20022),
        (10, 8, 20022, 20024, 20002, 20004),   # MSS: closes below 20010
        (10, 9, 20004, 20012, 19998, 20000),   # MSS FVG 20012-20020
        (10, 10, 20000, 20008, 19996, 20006),
        (10, 11, 20006, 20018, 20005, 20014),  # touches 20016 -> sell filled
    ]
    o = 20014
    for m in range(12, 30):
        c = o - 12
        rows.append((10, m, o, o + 2, c - 2, c))
        o = c
    return merge(flat(at(9, 30), at(10, 0), 20000), explicit(rows), flat(at(10, 30), at(12, 30), o))


def c_short_drift() -> list[Bar]:
    """Same sell, but after the fill price only drifts: the trade is closed at 11:59."""
    bars = [b for b in c_short_target() if b.ts <= at(10, 11)]
    return merge(bars, flat(at(10, 12), at(12, 30), 20010))


def c_short_no_mss() -> list[Bar]:
    """Same rally and drop, but the drop stops at 20012, above the 20010 swing low:
    no MSS, so no Setup C trade even though bearish FVGs formed."""
    bars = [b for b in c_short_target() if b.ts < at(10, 8)]
    return merge(bars, flat(at(10, 8), at(12, 30), 20013))
