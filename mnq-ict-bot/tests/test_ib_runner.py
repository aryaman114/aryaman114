"""Exercise the IB order routing with a fake ib_async (no TWS needed)."""
import sys
import types
from collections import namedtuple
from datetime import timezone

import pytest

from ictbot.config import StrategyConfig
from scenarios import a_short_new_fvg, a_short_target, a_short_time_exit


class Event:
    def __init__(self):
        self.handlers = []

    def __iadd__(self, h):
        self.handlers.append(h)
        return self

    def emit(self, *a):
        for h in self.handlers:
            h(*a)


class FakeOrder:
    def __init__(self, action, qty, kind, price=None):
        self.action, self.totalQuantity, self.kind, self.price = action, qty, kind, price
        self.tif = self.orderRef = ""
        self.outsideRth = False


class FakeTrade:
    def __init__(self, order):
        self.order = order
        self.status = "Submitted"
        self.filledEvent = Event()
        self.orderStatus = types.SimpleNamespace(avgFillPrice=0.0)

    def isDone(self):
        return self.status in ("Filled", "Cancelled")

    def fill(self, price):
        self.status = "Filled"
        self.orderStatus.avgFillPrice = price
        self.filledEvent.emit(self)


Bracket = namedtuple("Bracket", "parent takeProfit stopLoss")


class FakeIB:
    def __init__(self):
        self.trades, self.pos = [], 0

    def bracketOrder(self, action, qty, limit, tp, sl):
        rev = "SELL" if action == "BUY" else "BUY"
        return Bracket(FakeOrder(action, qty, "LMT", limit), FakeOrder(rev, qty, "LMT", tp),
                       FakeOrder(rev, qty, "STP", sl))

    def placeOrder(self, contract, order):
        for t in self.trades:
            if t.order is order:   # same order again = modification
                return t
        t = FakeTrade(order)
        self.trades.append(t)
        return t

    def cancelOrder(self, order):
        for t in self.trades:
            if t.order is order and not t.isDone():
                t.status = "Cancelled"

    def positions(self):
        return [types.SimpleNamespace(contract=types.SimpleNamespace(conId=1), position=self.pos)] if self.pos else []


@pytest.fixture
def runner(monkeypatch):
    mod = types.ModuleType("ib_async")
    mod.MarketOrder = lambda action, qty: FakeOrder(action, qty, "MKT")
    monkeypatch.setitem(sys.modules, "ib_async", mod)
    from ictbot.broker.ib import IBRunner
    cfg = StrategyConfig(target_points=100)   # the test price paths were drawn for a 100-pt target
    cfg.setup_b.enabled = False
    cfg.setup_c.enabled = False
    r = IBRunner(cfg, trade_log="/dev/null")
    r.ib = FakeIB()
    r.contract = types.SimpleNamespace(conId=1)
    return r


def ib_bars(bars):
    return [types.SimpleNamespace(date=b.ts.astimezone(timezone.utc), open=b.open, high=b.high, low=b.low,
                                  close=b.close, volume=0) for b in bars]


def feed(r, bars, on_bar=None):
    raw = ib_bars(bars)
    for k in range(1, len(raw)):
        r._on_bar_update(raw[:k + 1], True)  # raw[k-1] just completed
        if on_bar:
            on_bar(bars[k - 1])
        r._progress_close()


def test_bracket_sent_and_target_fill_flows_back(runner):
    ib = runner.ib

    def broker(bar):  # emulate the exchange: fill the entry, then the TP
        b = runner.bracket
        if b is None:
            return
        if not b.filled and bar.high >= b.order.entry_price:
            ib.pos = -1
            b.parent.fill(b.order.entry_price)
        elif b.filled and not b.closed and bar.low <= b.order.target_price:
            ib.pos = 0
            b.tp.fill(b.order.target_price)

    feed(runner, a_short_target(), broker)
    parent, tp, sl = ib.trades[:3]
    assert (parent.order.action, parent.order.kind, parent.order.price) == ("SELL", "LMT", 20029)
    assert (tp.order.kind, tp.order.price, sl.order.kind, sl.order.price) == ("LMT", 19929, "STP", 20070)
    assert runner.bracket.closed and runner.strategy.position is None
    assert runner.strategy.trades_today == 1
    assert len(ib.trades) == 3  # no extra orders


def test_1159_exit_cancels_legs_then_sends_market_order(runner):
    ib = runner.ib

    def broker(bar):
        b = runner.bracket
        if b and not b.filled and bar.high >= b.order.entry_price:
            ib.pos = -1
            b.parent.fill(b.order.entry_price)
        mkt = runner.closing_trade
        if mkt is not None and not mkt.isDone():
            ib.pos = 0
            mkt.fill(bar.close)

    feed(runner, a_short_time_exit(), broker)
    tp, sl, mkt = ib.trades[1], ib.trades[2], ib.trades[3]
    assert tp.status == sl.status == "Cancelled"
    assert (mkt.order.action, mkt.order.kind) == ("BUY", "MKT")
    assert mkt.status == "Filled" and runner.bracket.closed
    assert runner.strategy.position is None


def test_new_fvg_moves_the_working_bracket(runner):
    ib = runner.ib

    def broker(bar):
        b = runner.bracket
        if b is not None and not b.filled and bar.high >= b.order.entry_price:
            ib.pos = -1
            b.parent.fill(b.order.entry_price)

    feed(runner, a_short_new_fvg(), broker)
    parent, tp, sl = ib.trades[:3]
    assert [t.order.kind for t in ib.trades if t.order.kind != "MKT"] == ["LMT", "LMT", "STP"]  # moved, not re-sent
    assert (parent.order.lmtPrice, tp.order.lmtPrice, sl.order.auxPrice) == (19990, 19890, 20070)
    assert runner.bracket.filled
