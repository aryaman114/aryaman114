import pytest

from ictbot.backtest import run_backtest
from ictbot.config import StrategyConfig
from ictbot.models import Side
from scenarios import (DAY, a_short_ifvg_only, a_short_mss_exit, a_short_target, a_short_time_exit, a_short_wide_stop,
                       at, b_mss_before_930, b_short_target, mirror)


def cfg(a=True, b=True, **kw) -> StrategyConfig:
    c = StrategyConfig(**kw)
    c.setup_a.enabled = a
    c.setup_b.enabled = b
    return c


def only(trades):
    assert len(trades) == 1, [t.to_row() for t in trades]
    return trades[0]


def test_setup_a_short_hits_100pt_target():
    t = only(run_backtest(a_short_target(), cfg(b=False)).trades)
    assert (t.setup, t.side, t.zone_kind) == ("A", Side.SHORT, "FVG")
    assert t.entry_price == 20020 and t.stop_price == 20070 and t.target_price == 19920
    assert t.entry_time == at(10, 8)
    assert t.exit_reason == "target" and t.exit_price == 19920
    assert t.pnl_points == 100
    assert t.pnl_usd == pytest.approx(200 - 1.24)


def test_ifvg_used_when_no_fvg_is_present():
    t = only(run_backtest(a_short_ifvg_only(), cfg(b=False)).trades)
    assert t.zone_kind == "IFVG"
    # nearest inverted gap from the run-up: [20019, 20030] -> sell at 20019
    assert t.entry_price == 20019 and t.stop_price == 20070 and t.target_price == 19919
    t = only(run_backtest(mirror(a_short_ifvg_only(), 20025), cfg(b=False)).trades)
    assert (t.side, t.zone_kind, t.entry_price) == (Side.LONG, "IFVG", 20031)


def test_setup_a_long_is_mirror_of_short():
    t = only(run_backtest(mirror(a_short_target(), 20025), cfg(b=False)).trades)
    assert (t.setup, t.side) == ("A", Side.LONG)
    assert t.entry_price == 20030 and t.stop_price == 19980 and t.target_price == 20130
    assert t.exit_reason == "target" and t.pnl_points == 100


def test_setup_a_exits_on_opposite_1m_mss_before_target():
    t = only(run_backtest(a_short_mss_exit(), cfg(b=False)).trades)
    assert t.exit_reason.startswith("opposite MSS")
    assert t.exit_time == at(10, 17)
    assert t.exit_price == 20008.25  # close + 1 tick slippage
    assert t.pnl_points == pytest.approx(11.75)


def test_mss_exit_can_be_disabled():
    t = only(run_backtest(a_short_mss_exit(), cfg(b=False, mss_exit_enabled=False)).trades)
    assert t.exit_reason == "time exit"


def test_all_positions_closed_at_1130():
    t = only(run_backtest(a_short_time_exit(), cfg(b=False)).trades)
    assert t.exit_reason == "time exit"
    assert t.exit_time == at(11, 30)


def test_stop_capped_at_100_points():
    t = only(run_backtest(a_short_wide_stop(), cfg(b=False)).trades)
    assert t.entry_price == 20020
    assert t.stop_price == 20120  # swing high 20200 is 180pt away -> capped


def test_setup_b_short_waits_for_entry_window_and_hits_target():
    t = only(run_backtest(b_short_target(), cfg(a=False)).trades)
    assert (t.setup, t.side, t.zone_kind) == ("B", Side.SHORT, "FVG")
    assert t.entry_time == at(9, 47)          # zone was ready at 9:37, window opens 9:45
    assert t.entry_price == 20025 and t.stop_price == 20070 and t.target_price == 19925
    assert t.exit_reason == "target" and t.pnl_points == 100


def test_setup_b_long_mirror():
    t = only(run_backtest(mirror(b_short_target(), 20025), cfg(a=False)).trades)
    assert (t.setup, t.side) == ("B", Side.LONG)
    assert t.entry_price == 20025 and t.target_price == 20125


def test_setup_b_ignores_mss_before_930():
    assert run_backtest(b_mss_before_930(), cfg(a=False)).trades == []


def test_entry_window_respected_for_a():
    c = cfg(b=False)
    c.setup_a.entry_end = c.setup_a.entry_start.replace(minute=7)  # 10:00-10:07: fill at 10:08 too late
    assert run_backtest(a_short_target(), c).trades == []


def test_max_trades_per_day():
    from datetime import timedelta
    from ictbot.models import Bar
    # Two qualifying setups on the same day: B at 9:47 and an A-style day shifted later is
    # hard to hand-build, so check the cap directly: zero allowed -> nothing trades.
    assert run_backtest(b_short_target(), cfg(max_trades_per_day=0)).trades == []
    # Multi-day run: state resets every day
    day2 = [Bar(b.ts + timedelta(days=1), b.open, b.high, b.low, b.close) for b in a_short_target()]
    res = run_backtest(b_short_target() + day2, cfg())
    assert [(t.setup, t.entry_time.date()) for t in res.trades] == [
        ("B", DAY), ("A", DAY + timedelta(days=1))]


def test_strategy_is_deterministic_on_random_data():
    from ictbot.data import synthetic_days
    r1 = run_backtest(synthetic_days(120, seed=3), cfg())
    r2 = run_backtest(synthetic_days(120, seed=3), cfg())
    assert len(r1.trades) > 10
    assert [t.to_row() for t in r1.trades] == [t.to_row() for t in r2.trades]
    for t in r1.trades:
        limit = t.extra["limit"]  # TP/SL are anchored to the limit; gap fills can be better
        assert 0 < (limit - t.stop_price) * t.side.sign <= 100
        assert (t.target_price - limit) * t.side.sign == 100
        assert (t.entry_price - limit) * t.side.sign <= 0
        assert t.exit_time.time() <= at(11, 30).time()
        w = {"A": ("10:00", "10:30"), "B": ("09:45", "10:10")}[t.setup]
        assert w[0] <= t.entry_time.strftime("%H:%M") < w[1]
    per_day = {}
    for t in r1.trades:
        per_day[t.entry_time.date()] = per_day.get(t.entry_time.date(), 0) + 1
    assert all(n <= 2 for n in per_day.values())
