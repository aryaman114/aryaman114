import pytest

from ictbot.backtest import run_backtest
from ictbot.config import StrategyConfig
from ictbot.models import Side
from scenarios import (DAY, a_short_breaker, a_short_trail, a_short_trail_same_bar, a_short_ifvg_only, a_short_pullback, a_short_target, a_short_time_exit, a_short_wide_stop,
                       at, b_mss_before_930, b_short_target, mirror)


def cfg(a=True, b=True, trail_a=True, trail_b=False, **kw) -> StrategyConfig:
    c = StrategyConfig(**kw)
    c.setup_a.enabled = a
    c.setup_b.enabled = b
    c.setup_a.trailing_stop = trail_a
    c.setup_b.trailing_stop = trail_b
    return c


def only(trades):
    assert len(trades) == 1, [t.to_row() for t in trades]
    return trades[0]


def test_setup_a_short_hits_100pt_target():
    t = only(run_backtest(a_short_target(), cfg(b=False)).trades)
    assert (t.setup, t.side, t.zone_kind) == ("A", Side.SHORT, "FVG")
    # FVG [20020, 20038] -> entry at its midpoint
    assert t.entry_price == 20029 and t.stop_price == 20070 and t.target_price == 19929
    assert t.entry_time == at(10, 8)
    assert t.exit_reason == "target" and t.exit_price == 19929
    assert t.pnl_points == 100
    assert t.pnl_usd == pytest.approx(200 - 1.24)


def test_ifvg_used_when_no_fvg_is_present():
    t = only(run_backtest(a_short_ifvg_only(), cfg(b=False)).trades)
    assert t.zone_kind == "IFVG"
    # nearest inverted gap from the run-up: [20019, 20030] -> sell at 20019
    assert t.entry_price == 20019 and t.stop_price == 20070 and t.target_price == 19919
    t = only(run_backtest(mirror(a_short_ifvg_only(), 20025), cfg(b=False)).trades)
    assert (t.side, t.zone_kind, t.entry_price) == (Side.LONG, "IFVG", 20031)


def test_breaker_block_above_fvg_is_the_sell_entry():
    from ictbot.backtest import Backtester
    bt = Backtester(cfg(b=False))
    t = only(bt.run(a_short_breaker()).trades)
    assert t.zone_kind == "BREAKER"
    # lower wick of the breaker run: body bottom 20024, lowest low 20020 -> midpoint 20022
    assert t.entry_price == 20022 and t.stop_price == 20070 and t.target_price == 19922
    assert t.exit_reason == "target"
    tr = next(x for x in bt.strategy.trackers if x.name == "A-SHORT")
    # 9:55, 9:56 and 9:57 are consecutive down-close candles -> one breaker 20024-20035
    assert (tr.breaker.bottom, tr.breaker.top) == (20024, 20035)
    assert tr.breaker.formed_idx == next(i for i, b in enumerate(bt.strategy.bars) if b.ts == at(9, 55))
    assert (tr.last_fvg.bottom, tr.last_fvg.top) == (20015, 20022)


def test_breaker_block_below_fvg_is_the_buy_entry_mirror():
    t = only(run_backtest(mirror(a_short_breaker(), 20025), cfg(b=False)).trades)
    assert (t.side, t.zone_kind) == (Side.LONG, "BREAKER")
    # upper wick: body top 20026, highest high 20030 -> midpoint 20028
    assert t.entry_price == 20028 and t.stop_price == 19980 and t.target_price == 20128


def test_breaker_body_touch_entry_option():
    t = only(run_backtest(a_short_breaker(), cfg(b=False, breaker_entry="body")).trades)
    assert (t.zone_kind, t.entry_price) == ("BREAKER", 20024)


def test_breaker_not_used_when_it_is_inside_or_beyond_the_fvg_or_disabled():
    # default scenario: the breaker (20024-20027) is inside the FVG (20020-20038) -> FVG midpoint
    assert only(run_backtest(a_short_target(), cfg(b=False)).trades).zone_kind == "FVG"
    t = only(run_backtest(a_short_breaker(), cfg(b=False, use_breaker=False)).trades)
    assert (t.zone_kind, t.entry_price) == ("FVG", 20018.5)  # midpoint of 20015-20022


def test_setup_a_long_is_mirror_of_short():
    t = only(run_backtest(mirror(a_short_target(), 20025), cfg(b=False)).trades)
    assert (t.setup, t.side) == ("A", Side.LONG)
    assert t.entry_price == 20021 and t.stop_price == 19980 and t.target_price == 20121
    assert t.exit_reason == "target" and t.pnl_points == 100


def test_no_early_exit_on_opposite_mss():
    # price closes back above a swing high that formed after the entry: the trade is kept
    t = only(run_backtest(a_short_pullback(), cfg(b=False)).trades)
    assert t.exit_reason == "time exit"
    assert t.exit_time == at(11, 30)
    assert t.exit_price == 20008.25  # 11:29 close + 1 tick slippage


def test_trailing_stop_follows_price_50_points_behind():
    t = only(run_backtest(a_short_trail(), cfg(b=False)).trades)
    assert t.stop_price == 20070                    # original stop is kept in the record
    assert t.extra["stop_now"] == 20025             # best low 19975 + 50
    assert t.exit_reason == "trailing stop"
    assert t.exit_time == at(10, 13)
    assert t.pnl_points == pytest.approx(3.75)      # 20029 - (20025 + 1 tick slippage)


def test_trailing_stop_ratchets_and_target_still_wins():
    # the A sell runs to target; the stop tightens bar by bar on the way down
    t = only(run_backtest(a_short_target(), cfg(b=False)).trades)
    assert t.exit_reason == "target"
    assert t.extra["stop_now"] == 19982             # last trail: best low 19932 + 50


def test_trailing_stop_mirror_for_buys():
    t = only(run_backtest(mirror(a_short_trail(), 20025), cfg(b=False)).trades)
    assert (t.side, t.entry_price, t.extra["stop_now"], t.exit_reason) == (Side.LONG, 20021, 20025, "trailing stop")


def test_candle_closing_through_new_trail_level_exits_at_market():
    t = only(run_backtest(a_short_trail_same_bar(), cfg(b=False)).trades)
    assert t.exit_reason == "trailing exit"
    assert (t.exit_time, t.exit_price) == (at(10, 12), 20031.25)


def test_trailing_stop_off_keeps_the_original_stop():
    t = only(run_backtest(a_short_trail(), cfg(b=False, trail_a=False)).trades)
    assert "stop_now" not in t.extra
    assert t.exit_reason == "time exit"


def test_setup_b_has_no_trailing_stop_by_default():
    t = only(run_backtest(b_short_target(), cfg(a=False)).trades)
    assert "stop_now" not in t.extra and t.exit_reason == "target"
    # it can be switched on for B as well
    t = only(run_backtest(b_short_target(), cfg(a=False, trail_b=True)).trades)
    assert t.extra["stop_now"] < t.entry_price and t.exit_reason == "target"


def test_trailing_start_and_distance_are_settings():
    # 60 pts never reached (best was +54) -> no trailing
    t = only(run_backtest(a_short_trail(), cfg(b=False, trailing_start_points=60)).trades)
    assert t.exit_reason == "time exit"
    # 30-point distance: stop 19975 + 30 = 20005 -> exit 20005.25
    t = only(run_backtest(a_short_trail(), cfg(b=False, trailing_distance_points=30)).trades)
    assert (t.extra["stop_now"], t.exit_price, t.exit_reason) == (20005, 20005.25, "trailing stop")


def test_all_positions_closed_at_1130():
    t = only(run_backtest(a_short_time_exit(), cfg(b=False)).trades)
    assert t.exit_reason == "time exit"
    assert t.exit_time == at(11, 30)


def test_stop_capped_at_100_points():
    t = only(run_backtest(a_short_wide_stop(), cfg(b=False)).trades)
    assert t.entry_price == 20029
    assert t.stop_price == 20129  # swing high 20200 is 171pt away -> capped at 100


def test_setup_b_short_waits_for_entry_window_and_hits_target():
    t = only(run_backtest(b_short_target(), cfg(a=False)).trades)
    assert (t.setup, t.side, t.zone_kind) == ("B", Side.SHORT, "FVG")
    assert t.entry_time == at(9, 47)          # zone was ready at 9:37, window opens 9:45
    assert t.entry_price == 20032.5 and t.stop_price == 20070 and t.target_price == 19932.5
    assert t.exit_reason == "target" and t.pnl_points == 100


def test_only_first_and_last_fvg_of_the_leg_are_marked():
    from ictbot.backtest import Backtester
    bt = Backtester(cfg(a=False))
    bt.run(b_short_target())
    tr = next(t for t in bt.strategy.trackers if t.name == "B-SHORT")
    # leg 9:18 swing high -> 9:35 MSS holds three FVGs; only first and last are kept
    assert (tr.first_fvg.bottom, tr.first_fvg.top) == (20053, 20058)
    assert (tr.last_fvg.bottom, tr.last_fvg.top) == (20025, 20040)
    assert tr.zone is tr.last_fvg


def test_fvg_pick_first_uses_the_fvg_nearest_the_swing():
    from ictbot.backtest import Backtester
    bt = Backtester(cfg(a=False, fvg_pick="first"))
    bt.run(b_short_target())
    tr = next(t for t in bt.strategy.trackers if t.name == "B-SHORT")
    assert tr.zone is tr.first_fvg and tr.order[0] == 20055.5  # midpoint of [20053, 20058]


def test_fvg_edge_entry_option():
    t = only(run_backtest(a_short_target(), cfg(b=False, fvg_entry="edge")).trades)
    assert t.entry_price == 20020


def test_setup_b_entry_window_ends_1020():
    c = cfg(a=False)
    assert (c.setup_b.entry_start.strftime("%H:%M"), c.setup_b.entry_end.strftime("%H:%M")) == ("09:45", "10:20")


def test_setup_b_long_mirror():
    t = only(run_backtest(mirror(b_short_target(), 20025), cfg(a=False)).trades)
    assert (t.setup, t.side) == ("B", Side.LONG)
    assert t.entry_price == 20017.5 and t.target_price == 20117.5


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
        w = {"A": ("10:00", "10:30"), "B": ("09:45", "10:20")}[t.setup]
        assert w[0] <= t.entry_time.strftime("%H:%M") < w[1]
    per_day = {}
    for t in r1.trades:
        per_day[t.entry_time.date()] = per_day.get(t.entry_time.date(), 0) + 1
    assert all(n <= 2 for n in per_day.values())
