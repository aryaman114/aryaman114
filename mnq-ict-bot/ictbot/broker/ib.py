"""Live / paper trading through Interactive Brokers (TWS or IB Gateway).

Uses ``ib_async`` (the maintained successor of ib_insync):  pip install ib_async

* Streams 1-minute MNQ bars (front month), replays today's history to rebuild
  the 7:00-10:00 / 8am ranges, then feeds every completed bar to the strategy.
* Entries are sent as native IB bracket orders: limit entry + take-profit limit
  + stop-loss stop, so the exchange-side TP/SL protect you even if the bot dies.
* The 11:59 flatten (A / B and C each have a setting) cancels the TP/SL and sends a market
  order. A wall-clock watchdog also flattens then if bars stop arriving.

ALWAYS run against a paper account first (TWS paper port 7497, Gateway 4002).
"""
from __future__ import annotations

import csv
import logging
import os
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from typing import Optional
from zoneinfo import ZoneInfo

from ..config import StrategyConfig
from ..models import Bar, CancelOrder, ClosePosition, PlaceBracket, Side
from ..strategy import ICTLiquidityStrategy

log = logging.getLogger("ictbot.ib")
NY = ZoneInfo("America/New_York")
LIVE_PORTS = {7496, 4001}


@dataclass
class _Bracket:
    order: PlaceBracket
    parent: object
    tp: object
    sl: object
    filled: bool = False
    cancelled: bool = False
    closed: bool = False
    entry_price: float = 0.0
    entry_time: Optional[datetime] = None


class IBRunner:
    def __init__(self, cfg: StrategyConfig, *, host: str = "127.0.0.1", port: int = 7497,
                 client_id: int = 17, exchange: str = "CME", dry_run: bool = False,
                 allow_live: bool = False, trade_log: str = "live_trades.csv",
                 exit_after_flatten: bool = True):
        if port in LIVE_PORTS and not allow_live and not dry_run:
            raise SystemExit(f"port {port} is a LIVE-money port. Pass --allow-live if you really mean it.")
        self.cfg = cfg
        self.host, self.port, self.client_id = host, port, client_id
        self.exchange = exchange
        self.dry_run = dry_run
        self.trade_log = trade_log
        self.exit_after_flatten = exit_after_flatten
        self.strategy = ICTLiquidityStrategy(cfg)
        self.bracket: Optional[_Bracket] = None
        self.closing_trade = None
        self.close_reason: Optional[str] = None
        self.close_requested_at: Optional[datetime] = None
        self.ib = None
        self.contract = None
        self._stop = False

    # ------------------------------------------------------------------
    def run(self) -> None:
        from ib_async import IB, ContFuture, Future  # noqa: F401  (optional dependency)

        self.ib = ib = IB()
        ib.connect(self.host, self.port, clientId=self.client_id)
        log.info("connected to IB %s:%s (dry_run=%s)", self.host, self.port, self.dry_run)

        cont = ContFuture(self.cfg.symbol, exchange=self.exchange, currency="USD")
        ib.qualifyContracts(cont)
        fut = Future(conId=cont.conId)
        ib.qualifyContracts(fut)
        self.contract = fut
        log.info("trading %s (%s)", fut.localSymbol, fut.lastTradeDateOrContractMonth)

        if self._ib_position() != 0:
            raise SystemExit(f"account already holds {self._ib_position()} {fut.localSymbol}; flatten it first")

        bars = ib.reqHistoricalData(fut, endDateTime="", durationStr="1 D", barSizeSetting="1 min",
                                    whatToShow="TRADES", useRTH=False, formatDate=2, keepUpToDate=True)
        today = datetime.now(NY).date()
        self.strategy.warmup = True
        for b in bars[:-1]:  # the last bar is still forming
            bar = self._to_bar(b)
            if bar.ts.date() == today:
                self.strategy.on_bar(bar)
        self.strategy.end_warmup()
        log.info("warm-up done: %s", self.strategy.status())
        bars.updateEvent += self._on_bar_update

        try:
            while not self._stop:
                ib.sleep(0.25)
                self._progress_close()
                self._watchdog()
        finally:
            ib.cancelHistoricalData(bars)
            ib.disconnect()

    # ------------------------------------------------------------------
    @staticmethod
    def _to_bar(b) -> Bar:
        ts = b.date
        if isinstance(ts, datetime):
            ts = ts if ts.tzinfo else ts.replace(tzinfo=timezone.utc)
        else:  # daily bars come back as date - not expected for 1 min
            ts = datetime.combine(ts, datetime.min.time(), tzinfo=timezone.utc)
        return Bar(ts.astimezone(NY), float(b.open), float(b.high), float(b.low), float(b.close),
                   float(b.volume or 0))

    def _on_bar_update(self, bars, has_new_bar: bool) -> None:
        if not has_new_bar or len(bars) < 2:
            return
        bar = self._to_bar(bars[-2])
        actions = self.strategy.on_bar(bar)
        log.debug("bar %s O%.2f H%.2f L%.2f C%.2f | %s", bar.ts.strftime("%H:%M"), bar.open, bar.high,
                  bar.low, bar.close, self.strategy.status())
        for a in actions:
            self._execute(a)

    def _watchdog(self) -> None:
        now = datetime.now(NY)
        # the open / working trade's own flatten time (Setup C: 11:59), else the last one
        ft = self.cfg.flatten_for(self.bracket.order.setup) if self.bracket else self.cfg.last_flatten()
        flat_at = now.replace(hour=ft.hour, minute=ft.minute, second=0, microsecond=0)
        if now >= flat_at + timedelta(seconds=20):
            if self.bracket and self.bracket.filled and not self.bracket.closed and self.close_reason is None:
                log.warning("watchdog: past flatten time with an open position - closing")
                self._execute(ClosePosition("time exit (watchdog)"))
            elif self.bracket and not self.bracket.filled and not self.bracket.cancelled:
                self._execute(CancelOrder(self.bracket.order.order_id, "flatten time (watchdog)"))
            last = self.cfg.last_flatten()
            done_at = max(flat_at, now.replace(hour=last.hour, minute=last.minute, second=0, microsecond=0))
            if (self.exit_after_flatten and now >= done_at + timedelta(minutes=2)
                    and (self.bracket is None or self.bracket.closed or not self.bracket.filled)
                    and self._ib_position() == 0):
                log.info("session finished - exiting")
                self._stop = True

    # ------------------------------------------------------------------
    def _execute(self, action) -> None:
        if isinstance(action, PlaceBracket):
            self._place(action)
        elif isinstance(action, CancelOrder):
            self._cancel(action)
        elif isinstance(action, ClosePosition):
            self._close(action.reason)

    def _place(self, o: PlaceBracket) -> None:
        b = self.bracket
        if b is not None and b.order.order_id == o.order_id and not b.filled and not b.cancelled:
            return self._amend(b, o)
        log.info("ENTRY %s %s %d @ %.2f SL %.2f TP %.2f [%s]", o.order_id, o.side.name, o.qty,
                 o.entry_price, o.stop_price, o.target_price, o.zone_kind)
        if self.dry_run:
            self.bracket = _Bracket(o, None, None, None)
            return
        if self._ib_position() != 0:
            log.error("refusing new entry: account position is %s", self._ib_position())
            self.strategy.on_order_cancelled(o.order_id)
            return
        action = "BUY" if o.side is Side.LONG else "SELL"
        br = self.ib.bracketOrder(action, o.qty, o.entry_price, o.target_price, o.stop_price)
        for leg in br:
            leg.tif = "DAY"
            leg.outsideRth = True
            leg.orderRef = o.order_id
        parent = self.ib.placeOrder(self.contract, br.parent)
        tp = self.ib.placeOrder(self.contract, br.takeProfit)
        sl = self.ib.placeOrder(self.contract, br.stopLoss)
        self.bracket = b = _Bracket(o, parent, tp, sl)
        parent.filledEvent += lambda t: self._on_entry_fill(b, t)
        tp.filledEvent += lambda t: self._on_exit_fill(b, t, "target")
        sl.filledEvent += lambda t: self._on_exit_fill(b, t, "stop loss")

    def _amend(self, b: _Bracket, o: PlaceBracket) -> None:
        """Same order id again = move the working bracket (new FVG for Setup A)."""
        log.info("MOVE %s -> @ %.2f SL %.2f TP %.2f", o.order_id, o.entry_price, o.stop_price, o.target_price)
        b.order = o
        if self.dry_run or b.parent is None:
            return
        b.parent.order.lmtPrice = o.entry_price
        b.tp.order.lmtPrice = o.target_price
        b.sl.order.auxPrice = o.stop_price
        for leg in (b.parent, b.tp, b.sl):   # re-placing an existing order modifies it
            self.ib.placeOrder(self.contract, leg.order)

    def _cancel(self, c: CancelOrder) -> None:
        b = self.bracket
        if b is None or b.order.order_id != c.order_id or b.filled:
            return
        log.info("CANCEL %s (%s)", c.order_id, c.reason)
        b.cancelled = True
        if not self.dry_run and b.parent is not None:
            self.ib.cancelOrder(b.parent.order)  # children are cancelled with the parent
        self.strategy.on_order_cancelled(c.order_id)  # no-op if the strategy already knows

    def _close(self, reason: str) -> None:
        """Step 1 of a market exit: cancel the TP/SL legs (step 2 runs in the main loop)."""
        b = self.bracket
        if b is None or not b.filled or b.closed or self.close_reason is not None:
            return
        log.info("EXIT at market requested (%s)", reason)
        if self.dry_run:
            b.closed = True
            self.strategy.on_position_closed(b.entry_price, datetime.now(NY), reason)
            return
        self.close_reason = reason
        self.close_requested_at = datetime.now(NY)
        for leg in (b.tp, b.sl):
            if leg is not None and not leg.isDone():
                self.ib.cancelOrder(leg.order)

    def _progress_close(self) -> None:
        """Step 2: once both legs are confirmed cancelled, send the market order.

        Waiting for the cancel confirmations means the TP/SL can never fill on
        top of our market order and leave us with a reversed position.
        """
        b = self.bracket
        if self.close_reason is None or self.closing_trade is not None or b is None:
            return
        if b.closed:  # TP or SL filled while the cancels were in flight
            self.close_reason = None
            return
        legs_done = all(leg is None or leg.isDone() for leg in (b.tp, b.sl))
        waited = datetime.now(NY) - (self.close_requested_at or datetime.now(NY))
        if not legs_done and waited < timedelta(seconds=5):
            return
        if not legs_done:
            log.error("TP/SL cancel not confirmed after 5s - sending market exit anyway")
        qty = abs(self._ib_position())
        if qty == 0:
            log.warning("no position at IB while closing - marking flat")
            b.closed = True
            self.strategy.on_position_closed(b.entry_price, datetime.now(NY), self.close_reason)
            self.close_reason = None
            return
        from ib_async import MarketOrder
        action = "SELL" if b.order.side is Side.LONG else "BUY"
        mo = MarketOrder(action, qty)
        mo.orderRef = b.order.order_id + "-exit"
        mo.outsideRth = True
        reason = self.close_reason
        self.closing_trade = t = self.ib.placeOrder(self.contract, mo)
        t.filledEvent += lambda tr: self._on_exit_fill(b, tr, reason)

    # ------------------------------------------------------------------
    def _on_entry_fill(self, b: _Bracket, trade) -> None:
        if b.cancelled:
            log.warning("entry %s filled after cancel request - managing the position", b.order.order_id)
        b.filled = True
        b.entry_price = float(trade.orderStatus.avgFillPrice)
        b.entry_time = datetime.now(NY)
        log.info("FILLED entry %s @ %.2f", b.order.order_id, b.entry_price)
        self.strategy.on_entry_filled(b.order.order_id, b.entry_price, b.entry_time)

    def _on_exit_fill(self, b: _Bracket, trade, reason: str) -> None:
        if b.closed:
            return
        b.closed = True
        self.closing_trade = None
        self.close_reason = None
        price = float(trade.orderStatus.avgFillPrice)
        now = datetime.now(NY)
        pts = (price - b.entry_price) * b.order.side.sign * b.order.qty
        log.info("CLOSED %s @ %.2f (%s) %.2f pts / $%.2f", b.order.order_id, price, reason, pts,
                 pts * self.cfg.point_value)
        self.strategy.on_position_closed(price, now, reason)
        self._log_trade(b, price, now, reason, pts)

    def _log_trade(self, b: _Bracket, price: float, now: datetime, reason: str, pts: float) -> None:
        new = not os.path.exists(self.trade_log)
        with open(self.trade_log, "a", newline="") as fh:
            w = csv.writer(fh)
            if new:
                w.writerow(["date", "setup", "side", "qty", "zone", "entry_time", "entry", "stop", "target",
                            "exit_time", "exit", "exit_reason", "pnl_points", "pnl_usd"])
            w.writerow([now.date(), b.order.setup, b.order.side.name, b.order.qty, b.order.zone_kind,
                        b.entry_time.strftime("%H:%M:%S") if b.entry_time else "", b.entry_price,
                        b.order.stop_price, b.order.target_price, now.strftime("%H:%M:%S"), price, reason,
                        round(pts, 2), round(pts * self.cfg.point_value, 2)])

    def _ib_position(self) -> float:
        if self.ib is None or self.contract is None:
            return 0
        return sum(p.position for p in self.ib.positions() if p.contract.conId == self.contract.conId)
