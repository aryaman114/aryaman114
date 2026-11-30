"""Setup C: 10:00-12:00 range, sell from the range high, buy from the range low."""
from datetime import time

from scenarios import at, c_short_drift, c_short_target, mirror, override

from ictbot.backtest import run_backtest
from ictbot.config import StrategyConfig
from ictbot.models import Side


def cfg(**kw) -> StrategyConfig:
    c = StrategyConfig(**kw)
    c.setup_a.enabled = False
    c.setup_b.enabled = False
    return c


def only(trades):
    assert len(trades) == 1, [t.to_row() for t in trades]
    return trades[0]


def test_defaults():
    c = StrategyConfig().setup_c
    assert c.enabled and (c.range_start, c.range_end) == (time(10), time(12))
    assert (c.entry_start, c.entry_end, c.flatten_time) == (time(10), time(11), time(11, 59))
    assert (c.target_points, c.max_stop_points, c.quantity) == (130, 130, 1)
    assert StrategyConfig().max_trades_per_day == 3


def test_sell_from_first_fvg_after_range_high():
    t = only(run_backtest(c_short_target(), cfg()).trades)
    assert (t.setup, t.side, t.zone_kind) == ("C", Side.SHORT, "FVG")
    assert (t.entry_price, t.stop_price, t.target_price) == (20026.5, 20060, 19896.5)
    assert t.entry_time == at(10, 8) and t.exit_reason == "target" and t.pnl_points == 130


def test_buy_from_range_low_is_the_mirror():
    t = only(run_backtest(mirror(c_short_target(), 20000), cfg()).trades)
    assert (t.setup, t.side, t.zone_kind) == ("C", Side.LONG, "FVG")
    assert (t.entry_price, t.stop_price, t.target_price) == (19973.5, 19940, 20103.5)
    assert t.exit_reason == "target"


def test_stop_capped_at_130_points():
    bars = c_short_target()
    override(bars, at(10, 3), high=20200)
    t = only(run_backtest(bars, cfg()).trades)
    assert (t.entry_price, t.stop_price) == (20026.5, 20156.5)


def test_flat_at_1159():
    t = only(run_backtest(c_short_drift(), cfg()).trades)
    assert t.exit_reason == "time exit" and t.exit_time == at(11, 59)


def test_orders_only_inside_the_entry_window():
    c = cfg()
    c.setup_c.entry_end = time(10, 8)    # the pullback comes at 10:08 -> too late
    assert run_backtest(c_short_target(), c).trades == []


def test_disabled():
    c = cfg()
    c.setup_c.enabled = False
    assert run_backtest(c_short_target(), c).trades == []
