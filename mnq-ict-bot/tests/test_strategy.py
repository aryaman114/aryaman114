import pytest

from ictbot.backtest import run_backtest
from ictbot.config import StrategyConfig
from ictbot.models import Side
from scenarios import (DAY, a_short_ifvg_wide_stop, a_short_new_ifvg_wide_stop, a_short_new_fvg, a_short_new_ifvg, b_short_9am_127, b_short_9am_closes_outside, b_short_wide_9am, a_short_breaker, a_short_runup_reversal, a_short_ifvg_only, a_short_pullback, a_short_target, a_short_time_exit, a_short_wide_stop,
                       at, b_mss_before_930, b_short_target, mirror)


def cfg(a=True, b=True, c=False, **kw) -> StrategyConfig:
    kw.setdefault("target_points", 100)   # the hand-built price paths were drawn for a 100-pt target
    s = StrategyConfig(**kw)
    s.setup_a.enabled = a
    s.setup_b.enabled = b
    s.setup_c.enabled = c                 # Setup C has its own tests (test_setup_c.py)
    return s


def only(trades):
    assert len(trades) == 1, [t.to_row() for t in trades]
    return trades[0]


def test_setup_a_default_target_is_130_points():
    assert StrategyConfig().target_points == 130
    t = only(run_backtest(a_short_target(), cfg(b=False, target_points=130)).trades)
    assert (t.entry_price, t.target_price) == (20029, 19899)        # 20029 - 130
    t = only(run_backtest(mirror(a_short_target(), 20025), cfg(b=False, target_points=130)).trades)
    assert (t.entry_price, t.target_price) == (20021, 20151)        # buy: 20021 + 130
    # Setup B keeps its own target (8am candle), whatever target_points is
    t = only(run_backtest(b_short_target(), cfg(a=False, target_points=130)).trades)
    assert t.target_price == 20000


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
    # 9:55, 9:56 and 9:57 are consecutive down-close candles -> one breaker, wick to wick
    # 20020-20038; sell at its 50% = 20029, above the FVG 20015-20022
    assert t.entry_price == 20029 and t.stop_price == 20070 and t.target_price == 19929
    assert t.exit_reason == "target"
    tr = next(x for x in bt.strategy.trackers if x.name == "A-SHORT")
    assert (tr.breaker.bottom, tr.breaker.top) == (20020, 20038)
    assert tr.breaker.formed_idx == next(i for i, b in enumerate(bt.strategy.bars) if b.ts == at(9, 55))
    assert (tr.last_fvg.bottom, tr.last_fvg.top) == (20015, 20022)


def test_breaker_block_below_fvg_is_the_buy_entry_mirror():
    t = only(run_backtest(mirror(a_short_breaker(), 20025), cfg(b=False)).trades)
    assert (t.side, t.zone_kind) == (Side.LONG, "BREAKER")
    # wick to wick 20012-20030 -> 50% = 20021, below the FVG 20028-20035
    assert t.entry_price == 20021 and t.stop_price == 19980 and t.target_price == 20121


def test_breaker_edge_entry_option():
    # edge = first touch = the breaker's low 20020, which is inside the FVG 20015-20022,
    # so the breaker is not beyond the FVG and the FVG midpoint is used
    t = only(run_backtest(a_short_breaker(), cfg(b=False, breaker_entry="edge")).trades)
    assert (t.zone_kind, t.entry_price) == ("FVG", 20018.5)
    # the old setting names still load
    assert StrategyConfig.from_dict({"breaker_entry": "wick_mid"}).breaker_entry == "mid"


def test_breaker_not_used_when_it_is_inside_or_beyond_the_fvg_or_disabled():
    # default scenario: the breaker's 50% (20029) is inside the FVG (20020-20038) -> FVG midpoint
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


def test_stop_stays_fixed_for_the_whole_trade():
    # +54 pts in profit, then back above the entry: no trailing / breakeven, the original
    # stop (20070) stays and the trade is closed at 11:30
    t = only(run_backtest(a_short_runup_reversal(), cfg(b=False)).trades)
    assert t.stop_price == 20070
    assert t.exit_reason == "time exit"
    assert (t.exit_time, t.exit_price) == (at(11, 30), 20030.25)


def test_all_positions_closed_at_1130():
    t = only(run_backtest(a_short_time_exit(), cfg(b=False)).trades)
    assert t.exit_reason == "time exit"
    assert t.exit_time == at(11, 30)


def test_stop_capped_at_130_points():
    t = only(run_backtest(a_short_wide_stop(), cfg(b=False)).trades)
    assert t.entry_price == 20029
    assert t.stop_price == 20159  # swing high 20200 is 171pt away -> capped at 130 (20029 + 130)


def test_setup_b_short_waits_for_entry_window_and_hits_target():
    t = only(run_backtest(b_short_target(), cfg(a=False)).trades)
    assert (t.setup, t.side, t.zone_kind) == ("B", Side.SHORT, "FVG")
    assert t.entry_time == at(10, 2)          # zone ready 9:37; B orders wait for the 9am close
    # Setup B: stop = 9am candle high (20070), target = 8am candle low (20000)
    assert t.entry_price == 20032.5 and t.stop_price == 20070 and t.target_price == 20000
    assert t.exit_reason == "target" and t.pnl_points == 32.5


def test_setup_b_no_trade_if_9am_candle_closes_outside_8am_range():
    assert run_backtest(b_short_9am_closes_outside(), cfg(a=False)).trades == []


def test_setup_b_order_only_sent_after_the_9am_candle_closed():
    from ictbot.backtest import Backtester
    bt = Backtester(cfg(a=False))
    placed = []
    orig = bt._apply
    bt._apply = lambda action, bar: (placed.append((action, bar.end)), orig(action, bar))[1]
    bt.run(b_short_target())
    from ictbot.models import PlaceBracket
    times = [t for a, t in placed if isinstance(a, PlaceBracket)]
    assert times and min(times) == at(10, 0)


def test_setup_a_moves_entry_to_a_new_fvg_when_price_runs_away():
    t = only(run_backtest(a_short_new_fvg(), cfg(b=False)).trades)
    assert t.zone_kind == "FVG"
    assert (t.entry_price, t.stop_price, t.target_price) == (19990, 20070, 19890)
    assert t.entry_time == at(10, 10) and t.exit_reason == "target"
    c = cfg(b=False)
    c.setup_a.follow_new_fvg = False                 # off: the old 20029 order is never filled
    assert run_backtest(a_short_new_fvg(), c).trades == []


def test_setup_a_moves_entry_to_a_new_ifvg_when_fvg_midpoint_not_reached():
    t = only(run_backtest(a_short_new_ifvg(), cfg(b=False)).trades)
    assert t.zone_kind == "IFVG"
    assert (t.entry_price, t.stop_price, t.target_price) == (20011, 20070, 19911)
    assert t.entry_time == at(10, 11) and t.exit_reason == "target"
    c = cfg(b=False)
    c.setup_a.follow_new_ifvg = False                # off: the 20029 order is never filled
    assert run_backtest(a_short_new_ifvg(), c).trades == []
    t = only(run_backtest(mirror(a_short_new_ifvg(), 20025), cfg(b=False)).trades)
    assert (t.side, t.zone_kind, t.entry_price, t.target_price) == (Side.LONG, "IFVG", 20039, 20139)
    c = cfg(b=False)
    c.setup_a.new_fvg_min_distance = 25              # 18 pts from 20029 -> too close, stays
    assert run_backtest(a_short_new_ifvg(), c).trades == []


def test_fvg_and_ifvg_stop_caps_are_separate_settings():
    c = cfg(b=False, max_stop_points=100)                       # FVG / breaker cap 100
    assert only(run_backtest(a_short_wide_stop(), c).trades).stop_price == 20129
    assert only(run_backtest(a_short_ifvg_wide_stop(), c).trades).stop_price == 20149   # IFVG still 130


def test_ifvg_entries_cap_the_stop_at_130_points():
    t = only(run_backtest(a_short_ifvg_wide_stop(), cfg(b=False)).trades)
    assert (t.zone_kind, t.entry_price, t.stop_price) == ("IFVG", 20019, 20149)   # 20019 + 130
    t = only(run_backtest(a_short_new_ifvg_wide_stop(), cfg(b=False)).trades)
    assert (t.zone_kind, t.entry_price, t.stop_price) == ("IFVG", 20011, 20141)   # moved order: 20011 + 130
    t = only(run_backtest(a_short_wide_stop(), cfg(b=False)).trades)
    assert (t.zone_kind, t.stop_price) == ("FVG", 20159)                         # FVG cap 130 too
    t = only(run_backtest(mirror(a_short_ifvg_wide_stop(), 20025), cfg(b=False)).trades)
    assert (t.side, t.entry_price, t.stop_price) == (Side.LONG, 20031, 19901)   # buy: 20031 - 130
    c = cfg(b=False, ifvg_max_stop_points=100)
    assert only(run_backtest(a_short_ifvg_wide_stop(), c).trades).stop_price == 20119


def test_setup_a_new_fvg_distance_limits():
    # first entry 20029, new FVG midpoint 19990 -> 39 points apart
    def run(mn, mx):
        c = cfg(b=False)
        c.setup_a.new_fvg_min_distance, c.setup_a.new_fvg_max_distance = mn, mx
        return run_backtest(a_short_new_fvg(), c).trades
    assert only(run(30, 0)).entry_price == 19990     # 39 >= 30 -> moved
    assert run(40, 0) == []                          # 39 < 40 -> stays at 20029, never filled
    assert only(run(0, 50)).entry_price == 19990     # 39 <= 50 -> moved
    assert run(0, 30) == []                          # 39 > 30 -> stays
    assert only(run(39, 39)).entry_price == 19990    # limits are inclusive


def test_setup_a_new_fvg_mirror_for_buys():
    t = only(run_backtest(mirror(a_short_new_fvg(), 20025), cfg(b=False)).trades)
    assert (t.side, t.entry_price, t.target_price) == (Side.LONG, 20060, 20160)


def test_setup_b_stop_up_to_130_points_is_traded():
    t = only(run_backtest(b_short_9am_127(), cfg(a=False)).trades)
    assert t.stop_price == 20160                     # 127.5 pts from 20032.5: allowed
    assert t.target_price == 20000


def test_setup_b_ignored_when_9am_stop_is_more_than_130_points():
    assert run_backtest(b_short_wide_9am(), cfg(a=False)).trades == []      # 167.5 pts
    assert run_backtest(b_short_9am_127(), cfg(a=False)).trades != []
    c = cfg(a=False)
    c.setup_b.max_stop_points = 120                                          # setting
    assert run_backtest(b_short_9am_127(), c).trades == []
    c.setup_b.max_stop_points = 200
    assert only(run_backtest(b_short_wide_9am(), c).trades).stop_price == 20200


def test_contracts_per_setup():
    t = only(run_backtest(b_short_target(), cfg(a=False)).trades)
    assert t.qty == 1                                   # Setup B default: 1 contract
    c = cfg(a=False, quantity=3)                        # Setup A size does not affect B
    assert only(run_backtest(b_short_target(), c).trades).qty == 1
    c.setup_b.quantity = 2
    t = only(run_backtest(b_short_target(), c).trades)
    assert t.qty == 2 and t.pnl_points == 65           # 32.5 pts x 2 contracts
    t = only(run_backtest(a_short_target(), cfg(b=False, quantity=3)).trades)
    assert t.qty == 3


def test_setup_b_can_use_the_setup_a_points_rules():
    c = cfg(a=False)
    c.setup_b.stop_target_from_candles = False
    t = only(run_backtest(b_short_target(), c).trades)
    assert (t.stop_price, t.target_price) == (20070, 19932.5)


def test_setup_a_still_uses_points():
    t = only(run_backtest(a_short_target(), cfg(b=False)).trades)
    assert (t.target_price - t.entry_price) == -100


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
    # buy: stop = 9am candle low (19980), target = 8am candle high (20050)
    assert (t.entry_price, t.stop_price, t.target_price) == (20017.5, 19980, 20050)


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
        assert (limit - t.stop_price) * t.side.sign > 0
        assert (t.target_price - limit) * t.side.sign > 0
        if t.setup == "A":
            assert (limit - t.stop_price) * t.side.sign <= 130
            assert (t.target_price - limit) * t.side.sign == 100
        assert (t.entry_price - limit) * t.side.sign <= 0
        assert t.exit_time.time() <= at(11, 30).time()
        w = {"A": ("10:00", "10:30"), "B": ("09:45", "10:20")}[t.setup]
        assert w[0] <= t.entry_time.strftime("%H:%M") < w[1]
    per_day = {}
    for t in r1.trades:
        per_day[t.entry_time.date()] = per_day.get(t.entry_time.date(), 0) + 1
    assert all(n <= 2 for n in per_day.values())
