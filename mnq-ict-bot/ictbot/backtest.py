"""Bar-by-bar backtester using 1-minute bars.

Fill model (deliberately conservative):
* Orders the strategy sends at a bar's close start working on the NEXT bar.
* Limit entry fills when price touches it (at the open if the bar gaps through).
* On the bar that fills the entry, only the stop is checked (we cannot know
  whether the target printed before or after the fill).
* If a bar touches both stop and target, the stop is assumed to hit first.
* Stops and market exits pay ``slippage_ticks``; limit orders do not.
"""
from __future__ import annotations

import csv
import logging
from dataclasses import dataclass, field
from typing import Iterable, Optional

from .config import StrategyConfig
from .models import Bar, CancelOrder, ClosePosition, ModifyStop, PlaceBracket, Side, Trade
from .strategy import ICTLiquidityStrategy

log = logging.getLogger("ictbot.backtest")


@dataclass
class BacktestResult:
    trades: list[Trade] = field(default_factory=list)
    cfg: Optional[StrategyConfig] = None

    def stats(self) -> dict:
        t = self.trades
        n = len(t)
        wins = [x for x in t if x.pnl_usd > 0]
        losses = [x for x in t if x.pnl_usd <= 0]
        gross_win = sum(x.pnl_usd for x in wins)
        gross_loss = -sum(x.pnl_usd for x in losses)
        equity, peak, mdd = 0.0, 0.0, 0.0
        for x in t:
            equity += x.pnl_usd
            peak = max(peak, equity)
            mdd = max(mdd, peak - equity)
        by_setup: dict[str, dict] = {}
        for x in t:
            d = by_setup.setdefault(x.setup, {"trades": 0, "wins": 0, "pnl_usd": 0.0})
            d["trades"] += 1
            d["wins"] += x.pnl_usd > 0
            d["pnl_usd"] = round(d["pnl_usd"] + x.pnl_usd, 2)
        by_reason: dict[str, int] = {}
        for x in t:
            key = x.exit_reason.split(" (")[0]
            by_reason[key] = by_reason.get(key, 0) + 1
        return {
            "trades": n,
            "wins": len(wins),
            "losses": len(losses),
            "win_rate_pct": round(100 * len(wins) / n, 1) if n else 0.0,
            "net_points": round(sum(x.pnl_points for x in t), 2),
            "net_usd": round(sum(x.pnl_usd for x in t), 2),
            "avg_usd": round(sum(x.pnl_usd for x in t) / n, 2) if n else 0.0,
            "profit_factor": round(gross_win / gross_loss, 2) if gross_loss > 0 else None,
            "max_drawdown_usd": round(mdd, 2),
            "by_setup": by_setup,
            "exit_reasons": by_reason,
        }

    def to_csv(self, path: str) -> None:
        rows = [x.to_row() for x in self.trades]
        if not rows:
            open(path, "w").close()
            return
        with open(path, "w", newline="") as fh:
            w = csv.DictWriter(fh, fieldnames=list(rows[0].keys()))
            w.writeheader()
            w.writerows(rows)


class Backtester:
    def __init__(self, cfg: Optional[StrategyConfig] = None, *, slippage_ticks: int = 1,
                 commission_per_side: float = 0.62):
        self.cfg = cfg or StrategyConfig()
        self.strategy = ICTLiquidityStrategy(self.cfg)
        self.slip = slippage_ticks * self.cfg.tick_size
        self.commission = commission_per_side
        self.pending: Optional[PlaceBracket] = None
        self.open_trade: Optional[Trade] = None
        self.result = BacktestResult(cfg=self.cfg)

    # ------------------------------------------------------------------
    def run(self, bars: Iterable[Bar]) -> BacktestResult:
        last: Optional[Bar] = None
        for bar in bars:
            if last is not None and bar.ts.date() != last.ts.date() and self.open_trade:
                self._close(last.close, last.end, "end of data/day", slip=True)
            self._process_fills(bar)
            for action in self.strategy.on_bar(bar):
                self._apply(action, bar)
            last = bar
        if self.open_trade is not None and last is not None:
            self._close(last.close, last.end, "end of data", slip=True)
        return self.result

    # ------------------------------------------------------------------
    def _apply(self, action, bar: Bar) -> None:
        if isinstance(action, PlaceBracket):
            self.pending = action
        elif isinstance(action, CancelOrder):
            if self.pending is not None and self.pending.order_id == action.order_id:
                self.pending = None
        elif isinstance(action, ClosePosition):
            if self.open_trade is not None:
                self._close(bar.close, bar.end, action.reason, slip=True)
        elif isinstance(action, ModifyStop):
            if self.open_trade is not None:   # works from the next bar
                self.open_trade.extra["stop_now"] = action.stop_price
                self.open_trade.extra["stop_moved"] = action.reason

    def _process_fills(self, bar: Bar) -> None:
        if self.open_trade is not None:
            self._check_exit(bar, fill_bar=False)
            return
        o = self.pending
        if o is None:
            return
        price = None
        if o.side is Side.SHORT:
            if bar.open >= o.entry_price:
                price = bar.open
            elif bar.high >= o.entry_price:
                price = o.entry_price
        else:
            if bar.open <= o.entry_price:
                price = bar.open
            elif bar.low <= o.entry_price:
                price = o.entry_price
        if price is None:
            return
        self.pending = None
        self.open_trade = Trade(o.setup, o.side, o.qty, bar.ts, price, o.stop_price, o.target_price,
                                o.zone_kind, extra={"order_id": o.order_id, "limit": o.entry_price, "note": o.note})
        self.strategy.on_entry_filled(o.order_id, price, bar.ts)
        self._check_exit(bar, fill_bar=True)

    def _check_exit(self, bar: Bar, *, fill_bar: bool) -> None:
        tr = self.open_trade
        assert tr is not None
        stop, target = tr.extra.get("stop_now", tr.stop_price), tr.target_price
        sl = tr.extra["stop_moved"] + " stop" if "stop_moved" in tr.extra else "stop loss"
        if tr.side is Side.LONG:
            if not fill_bar and bar.open <= stop:
                return self._close(bar.open, bar.ts, sl + " (gap)", slip=True)
            if not fill_bar and bar.open >= target:
                return self._close(bar.open, bar.ts, "target")
            if bar.low <= stop:
                return self._close(stop, bar.ts, sl, slip=True)
            if not fill_bar and bar.high >= target:
                return self._close(target, bar.ts, "target")
        else:
            if not fill_bar and bar.open >= stop:
                return self._close(bar.open, bar.ts, sl + " (gap)", slip=True)
            if not fill_bar and bar.open <= target:
                return self._close(bar.open, bar.ts, "target")
            if bar.high >= stop:
                return self._close(stop, bar.ts, sl, slip=True)
            if not fill_bar and bar.low <= target:
                return self._close(target, bar.ts, "target")
        return None

    def _close(self, price: float, ts, reason: str, *, slip: bool = False) -> None:
        tr = self.open_trade
        assert tr is not None
        if slip:
            price = price - self.slip if tr.side is Side.LONG else price + self.slip
        tr.exit_price = round(price, 2)
        tr.exit_time = ts
        tr.exit_reason = reason
        tr.pnl_points = (price - tr.entry_price) * tr.side.sign * tr.qty
        tr.commission = 2 * self.commission * tr.qty
        tr.pnl_usd = tr.pnl_points * self.cfg.point_value - tr.commission
        self.result.trades.append(tr)
        self.open_trade = None
        self.strategy.on_position_closed(price, ts, reason)


def run_backtest(bars: Iterable[Bar], cfg: Optional[StrategyConfig] = None, **kw) -> BacktestResult:
    return Backtester(cfg, **kw).run(bars)
