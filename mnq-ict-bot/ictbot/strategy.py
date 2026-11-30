"""ICT liquidity-sweep strategy for MNQ (Setup A and Setup B).

The strategy is driven by completed 1-minute bars (New York time). It returns
``Action`` objects (place bracket / cancel / close) and is told about fills
through ``on_entry_filled`` and ``on_position_closed``. The exact same object
is used by the backtester and by the live broker runner.

Flow for each setup and each direction (long and short are tracked separately):

    WAIT_SWEEP -> WAIT_MSS -> SEEK_ZONE -> READY -> PENDING -> IN_TRADE -> DONE

* Sweep  : price trades beyond the range and the candle closes back inside.
* MSS    : a 1m candle BODY-closes beyond the last swing that formed before the
           sweep extreme (a wick through it does not count).
* Zone   : an FVG in the direction of the trade (or an IFVG if there is none).
* Entry  : limit order at the zone, only inside the setup's entry window.
* Stop   : A: the sweep extreme (swing high/low), capped at ``max_stop_points`` (130) for
           FVG / breaker entries and ``ifvg_max_stop_points`` (130) for IFVG entries.
           B: the 9am candle low (buy) / high (sell); more than 130 pts away -> no trade.
* Target : A: ``target_points`` (130). B: the 8am candle high (buy) / low (sell).
           The stop and target are fixed for the whole trade.
* 11:59  : everything is flattened (A / B: flatten_time, C: setup_c.flatten_time).
"""
from __future__ import annotations

import logging
import math
from dataclasses import dataclass
from datetime import date, datetime, time, timedelta
from typing import Callable, Optional

from .config import StrategyConfig
from .models import ONE_MIN, Action, Bar, CancelOrder, ClosePosition, PlaceBracket, Side
from .structure import SwingTracker, Zone, find_entry_zone, find_fvgs, find_ifvgs

log = logging.getLogger("ictbot.strategy")

WAIT_SWEEP, WAIT_MSS, SEEK_ZONE, READY, PENDING, IN_TRADE, DONE = (
    "WAIT_SWEEP", "WAIT_MSS", "SEEK_ZONE", "READY", "PENDING", "IN_TRADE", "DONE")
PRE_TRADE = (WAIT_SWEEP, WAIT_MSS, SEEK_ZONE, READY)


@dataclass
class Candle:
    start: datetime
    open: float
    high: float
    low: float
    close: float
    high_idx: int
    low_idx: int


class CandleAggregator:
    """Builds N-minute candles out of 1m bars (handles missing minutes)."""

    def __init__(self, minutes: int):
        self.minutes = minutes
        self.cur: Optional[Candle] = None

    def _bucket(self, ts: datetime) -> datetime:
        m = (ts.hour * 60 + ts.minute) // self.minutes * self.minutes
        return ts.replace(hour=m // 60, minute=m % 60, second=0, microsecond=0)

    def add(self, bar: Bar, idx: int) -> list[Candle]:
        done: list[Candle] = []
        b = self._bucket(bar.ts)
        if self.cur is not None and self.cur.start != b:
            done.append(self.cur)
            self.cur = None
        if self.cur is None:
            self.cur = Candle(b, bar.open, bar.high, bar.low, bar.close, idx, idx)
        else:
            c = self.cur
            if bar.high > c.high:
                c.high, c.high_idx = bar.high, idx
            if bar.low < c.low:
                c.low, c.low_idx = bar.low, idx
            c.close = bar.close
        if bar.end >= self.cur.start + timedelta(minutes=self.minutes):
            done.append(self.cur)
            self.cur = None
        return done


class SetupTracker:
    """State machine for one setup in one direction on one day."""

    def __init__(self, strat: "ICTLiquidityStrategy", setup: str, side: Side, *,
                 mss_start: time, entry_start: time, entry_end: time,
                 mss_filter: Optional[Callable[[Bar], bool]] = None):
        self.s = strat
        self.setup = setup
        self.side = side
        self.mss_start = mss_start
        self.entry_start = entry_start
        self.entry_end = entry_end
        self.mss_filter = mss_filter
        self.state = WAIT_SWEEP
        self.extreme: float = math.nan
        self.extreme_idx: int = -1
        self.last_idx: int = -1
        self.consumed_ref: Optional[int] = None
        self.mss_idx: int = -1
        self.mss_ref_idx: int = -1
        self.zone: Optional[Zone] = None
        self.first_fvg: Optional[Zone] = None
        self.last_fvg: Optional[Zone] = None
        self.breaker: Optional[Zone] = None
        self.order: Optional[tuple[float, float, float]] = None  # entry, stop, target
        self.ready_seq: int = 0
        self.cancel_reason: Optional[str] = None
        self.zone_set_idx: int = -1     # bar index at which the current zone was chosen
        self.replaced: bool = False     # order moved to a newer FVG (PENDING)
        self.done_reason: str = ""

    # -- helpers -------------------------------------------------------
    @property
    def name(self) -> str:
        return f"{self.setup}-{self.side.name}"

    def _finish(self, reason: str) -> None:
        if self.state != DONE:
            log.info("%s %s: done (%s)", self.s.day, self.name, reason)
        self.state = DONE
        self.done_reason = reason

    def _beyond(self, bar: Bar) -> Optional[float]:
        """New extreme made by ``bar`` (higher high for shorts, lower low for longs)."""
        if self.side is Side.SHORT:
            return bar.high if bar.high > self.extreme else None
        return bar.low if bar.low < self.extreme else None

    # -- lifecycle -----------------------------------------------------
    def start_sweep(self, extreme: float, extreme_idx: int, upto: int) -> None:
        if self.state != WAIT_SWEEP:
            return
        self.state = WAIT_MSS
        self.extreme, self.extreme_idx = extreme, extreme_idx
        self.last_idx = extreme_idx - 1
        log.info("%s %s: liquidity sweep at %.2f (%s)", self.s.day, self.name, extreme,
                 self.s.bars[extreme_idx].ts.strftime("%H:%M"))
        self.catch_up(upto)

    def catch_up(self, upto: int) -> None:
        for k in range(self.last_idx + 1, upto + 1):
            if self.state in (WAIT_SWEEP, IN_TRADE, DONE):
                break
            self._step(k)
            self.last_idx = k

    def _step(self, k: int) -> None:
        bar = self.s.bars[k]
        if bar.ts.time() >= self.entry_end and self.state in PRE_TRADE:
            self._finish("entry window over")
            return
        if self.state == WAIT_MSS:
            self._step_mss(k, bar)
        elif self.state == SEEK_ZONE:
            new = self._beyond(bar)
            if new is not None:
                self._reset_to_mss(new, k)
                self._step_mss(k, bar)
                return
            self._seek_zone(k)
        elif self.state == READY:
            new = self._beyond(bar)
            if new is not None:
                self._reset_to_mss(new, k)
                self._step_mss(k, bar)
                return
            if self._target_hit(bar):
                self._finish("target reached before entry")
                return
            if self.zone is not None and self.zone.invalidated_by(bar):
                log.info("%s %s: %s closed through, searching again", self.s.day, self.name, self.zone.kind)
                self.zone, self.order, self.state = None, None, SEEK_ZONE
                self._seek_zone(k)
                return
            self._follow_new_fvg(k)
        elif self.state == PENDING:
            if self._follow_new_fvg(k):
                self.replaced = True
            if self._target_hit(bar):
                self.cancel_reason = "target reached before entry"

    def _follow_new_fvg(self, k: int) -> bool:
        """Setup A: entry not reached and price moved on, printing a NEW FVG (or a new
        IFVG) beyond the current entry -> move the order there: FVG midpoint / IFVG
        starting point. The newest zone wins (FVG on a tie). Stop = sweep extreme
        (capped at max_stop_points), target = new entry +/- target_points."""
        cfg = self.s.cfg
        a = cfg.setup_a
        if self.setup != "A" or not (a.follow_new_fvg or a.follow_new_ifvg) or self.order is None:
            return False
        sgn = self.side.sign
        cur_entry = self.order[0]
        buf = cfg.stop_buffer_ticks * cfg.tick_size
        swing_stop = self.extreme + buf if self.side is Side.SHORT else self.extreme - buf
        cands = []
        if a.follow_new_fvg:
            cands += [(z, cfg.fvg_entry) for z in find_fvgs(self.s.bars, self.side, self.zone_set_idx - 1, k)]
        if a.follow_new_ifvg:
            cands += [(z, cfg.ifvg_entry) for z in find_ifvgs(self.s.bars, self.side, self.extreme_idx, k,
                                                               cfg.ifvg_lookback_bars)]
        best = None
        for z, mode in cands:
            if z.active_idx <= self.zone_set_idx:
                continue          # not new: formed / inverted before the current zone was chosen
            entry = cfg.round_price(z.entry_price(mode))
            dist = (entry - cur_entry) * sgn
            if dist <= 0:
                continue          # not beyond the current entry (in the trade's direction)
            if dist < a.new_fvg_min_distance or (a.new_fvg_max_distance > 0 and dist > a.new_fvg_max_distance):
                continue          # outside the allowed distance from the current entry
            key = (z.active_idx, z.kind == "FVG")
            if best is None or key > best[2]:
                best = (z, entry, key)
        if best is None:
            return False
        z, entry, _ = best
        risk = (entry - swing_stop) * sgn
        cap = cfg.ifvg_max_stop_points if z.kind == "IFVG" else cfg.max_stop_points
        stop = entry - sgn * cap if risk > cap else swing_stop
        stop = (math.floor if self.side is Side.LONG else math.ceil)(stop / cfg.tick_size + sgn * 1e-9) * cfg.tick_size
        stop = cfg.round_price(stop)
        target = cfg.round_price(entry + sgn * cfg.target_points)
        self.zone = z
        self.zone_set_idx = k
        self.first_fvg = self.last_fvg = None
        self.breaker = None
        self.order = (entry, stop, target)
        log.info("%s %s: entry not reached, new %s [%.2f-%.2f] -> entry moved to %.2f stop %.2f target %.2f",
                 self.s.day, self.name, z.kind, z.bottom, z.top, entry, stop, target)
        return True

    def _reset_to_mss(self, new_extreme: float, k: int) -> None:
        self.state = WAIT_MSS
        self.extreme, self.extreme_idx = new_extreme, k
        self.zone, self.order = None, None

    def _target_hit(self, bar: Bar) -> bool:
        if not self.s.cfg.cancel_if_target_hit_before_entry or self.order is None:
            return False
        target = self.order[2]
        return bar.low <= target if self.side is Side.SHORT else bar.high >= target

    def _step_mss(self, k: int, bar: Bar) -> None:
        new = self._beyond(bar)
        if new is not None:
            self.extreme, self.extreme_idx = new, k
        sw = self.s.swings
        if self.side is Side.SHORT:
            ref = sw.latest_low(before_idx=self.extreme_idx, confirmed_by=k)
            broke = ref is not None and bar.close < ref.price
        else:
            ref = sw.latest_high(before_idx=self.extreme_idx, confirmed_by=k)
            broke = ref is not None and bar.close > ref.price
        if not broke:
            return
        if self.consumed_ref == ref.idx:
            return  # this swing was already broken before the MSS window opened
        if bar.ts.time() < self.mss_start:
            self.consumed_ref = ref.idx
            return
        if self.mss_filter is not None and not self.mss_filter(bar):
            return
        self.mss_idx = k
        self.mss_ref_idx = ref.idx
        self.state = SEEK_ZONE
        log.info("%s %s: MSS at %s close %.2f through swing %.2f", self.s.day, self.name,
                 bar.ts.strftime("%H:%M"), bar.close, ref.price)
        self._seek_zone(k)

    def _seek_zone(self, k: int) -> None:
        cfg = self.s.cfg
        if k < self.mss_idx + 1:
            # wait for the MSS candle to close out its 3-candle pattern: the
            # displacement candle is usually the middle candle of the FVG
            return
        buf = cfg.stop_buffer_ticks * cfg.tick_size
        swing_stop = self.extreme + buf if self.side is Side.SHORT else self.extreme - buf
        choice = find_entry_zone(self.s.bars, self.side, self.extreme_idx, self.mss_idx, k,
                                 lookback=cfg.ifvg_lookback_bars, stop_price=swing_stop,
                                 fvg_pick=cfg.fvg_pick, ref_idx=self.mss_ref_idx,
                                 use_breaker=cfg.use_breaker,
                                 breaker_lookback=cfg.breaker_lookback_bars,
                                 breaker_mode="ce" if cfg.breaker_entry in ("mid", "wick_mid") else "edge")
        if choice is None:
            if k - self.mss_idx >= cfg.zone_search_bars_after_mss:
                self._finish("no FVG/IFVG after MSS")
            return
        zone = choice.entry_zone
        # FVG -> midpoint, IFVG -> starting point, breaker -> midpoint of its wick
        mode = {"FVG": cfg.fvg_entry, "IFVG": cfg.ifvg_entry,
                "BREAKER": "ce" if cfg.breaker_entry in ("mid", "wick_mid") else "edge"}[zone.kind]
        entry = cfg.round_price(zone.entry_price(mode))
        sgn = self.side.sign
        if self.setup == "B" and cfg.setup_b.stop_target_from_candles:
            # Setup B: stop beyond the 9am candle, target at the far side of the 8am candle
            s = self.s
            stop = s.b9_high + buf if self.side is Side.SHORT else s.b9_low - buf
            target = s.b_low if self.side is Side.SHORT else s.b_high
            if (entry - stop) * sgn <= 0 or (target - entry) * sgn <= 0:
                return   # no room: entry beyond the 9am extreme or already past the 8am level
            if (entry - stop) * sgn > cfg.setup_b.max_stop_points:
                self._finish(f"9am-candle stop {abs(entry - stop):.2f} pts > "
                             f"{cfg.setup_b.max_stop_points:g} - setup ignored")
                return
        else:
            risk = (entry - swing_stop) * sgn  # positive number of points
            if risk <= 0:
                return
            cap = cfg.ifvg_max_stop_points if zone.kind == "IFVG" else cfg.max_stop_points
            if risk > cap:
                stop = entry - sgn * cap
            else:
                stop = swing_stop
            target = entry + sgn * cfg.target_points
        # round the stop away from entry so the tick rounding never shrinks risk
        stop = (math.floor if self.side is Side.LONG else math.ceil)(stop / cfg.tick_size + sgn * 1e-9) * cfg.tick_size
        stop = cfg.round_price(stop)
        target = cfg.round_price(target)
        self.zone = zone
        self.zone_set_idx = k
        self.first_fvg, self.last_fvg, self.breaker = choice.first_fvg, choice.last_fvg, choice.breaker
        self.order = (entry, stop, target)
        self.state = READY
        self.s._ready_counter += 1
        self.ready_seq = self.s._ready_counter
        if choice.first_fvg is not None and choice.first_fvg is not choice.last_fvg:
            f, l = choice.first_fvg, choice.last_fvg
            log.info("%s %s: first FVG [%.2f-%.2f], last FVG [%.2f-%.2f]", self.s.day, self.name,
                     f.bottom, f.top, l.bottom, l.top)
        log.info("%s %s: %s [%.2f-%.2f] -> entry %.2f (%s) stop %.2f target %.2f", self.s.day, self.name,
                 zone.kind, zone.bottom, zone.top, entry,
                 "midpoint" if mode == "ce" else "edge",
                 stop, target)


class RangeCTracker:
    """Setup C, one side: reversal from the 10:00-12:00 range high (SELL) or low (BUY).

    Same interface as ``SetupTracker`` for the strategy's order handling (state, order,
    zone, ready_seq, entry window, cancel_reason, replaced, catch_up, _finish).
    States used: SEEK_ZONE -> READY -> PENDING -> IN_TRADE -> DONE.
    """

    def __init__(self, strat: "ICTLiquidityStrategy", side: Side):
        c = strat.cfg.setup_c
        self.s = strat
        self.setup = "C"
        self.side = side
        self.entry_start = c.entry_start
        self.entry_end = c.entry_end
        self.state = SEEK_ZONE
        self.start_idx: int = -1        # first bar of the range (10:00)
        self.extreme: float = math.nan  # range high (SELL) / range low (BUY) so far
        self.extreme_idx: int = -1
        self.last_idx: int = -1
        self.zone: Optional[Zone] = None
        self.order: Optional[tuple[float, float, float]] = None
        self.ready_seq: int = 0
        self.cancel_reason: Optional[str] = None
        self.replaced: bool = False
        self.done_reason: str = ""

    @property
    def name(self) -> str:
        return f"C-{self.side.name}"

    def _finish(self, reason: str) -> None:
        if self.state != DONE:
            log.info("%s %s: done (%s)", self.s.day, self.name, reason)
        self.state = DONE
        self.done_reason = reason

    def catch_up(self, upto: int) -> None:
        for k in range(self.last_idx + 1, upto + 1):
            self.last_idx = k
            if self.state in (IN_TRADE, DONE):
                break
            self._step(k)

    def _step(self, k: int) -> None:
        c = self.s.cfg.setup_c
        bar = self.s.bars[k]
        tb = bar.ts.time()
        if not (c.range_start <= tb < c.range_end):
            return
        if tb >= self.entry_end and self.state in PRE_TRADE:
            self._finish("entry window over")
            return
        if self.start_idx < 0:
            self.start_idx = k
        new_extreme = (self.extreme_idx < 0
                       or (bar.high > self.extreme if self.side is Side.SHORT else bar.low < self.extreme))
        if self.state == PENDING:
            if self._target_hit(bar):
                self.cancel_reason = "target reached before entry"
            return
        if new_extreme:
            # new range high / low: the zone is searched again from this candle
            self.extreme = bar.high if self.side is Side.SHORT else bar.low
            self.extreme_idx = k
            if self.zone is not None:
                log.info("%s %s: new range %s %.2f, zone dropped", self.s.day, self.name,
                         "high" if self.side is Side.SHORT else "low", self.extreme)
            self.zone, self.order, self.state = None, None, SEEK_ZONE
            return
        if self.state == READY:
            if self._target_hit(bar):
                self._finish("target reached before entry")
                return
            if self.zone is not None and self.zone.invalidated_by(bar):
                log.info("%s %s: %s closed through, searching again", self.s.day, self.name, self.zone.kind)
                self.zone, self.order, self.state = None, None, SEEK_ZONE
            else:
                return
        self._seek_zone(k)

    def _target_hit(self, bar: Bar) -> bool:
        if not self.s.cfg.cancel_if_target_hit_before_entry or self.order is None:
            return False
        target = self.order[2]
        return bar.low <= target if self.side is Side.SHORT else bar.high >= target

    def _seek_zone(self, k: int) -> None:
        cfg = self.s.cfg
        c = cfg.setup_c
        bars = self.s.bars
        buf = cfg.stop_buffer_ticks * cfg.tick_size
        stop_px = self.extreme + buf if self.side is Side.SHORT else self.extreme - buf

        def ok(z: Zone) -> bool:
            return z.top <= stop_px if self.side is Side.SHORT else z.bottom >= stop_px

        # first FVG left by the move away from the range high / low
        fvgs = [z for z in find_fvgs(bars, self.side, self.extreme_idx, k) if ok(z)]
        if fvgs:
            zone, mode = fvgs[0], cfg.fvg_entry
        else:
            # IFVG: an opposite FVG inside the range, body-closed through after the extreme
            lb = min(cfg.ifvg_lookback_bars, self.extreme_idx - self.start_idx - 1)
            ifvgs = [z for z in find_ifvgs(bars, self.side, self.extreme_idx, k, lb) if ok(z)]
            if not ifvgs:
                return
            zone = min(ifvgs, key=lambda z: (z.active_idx, z.bottom if self.side is Side.SHORT else -z.top))
            mode = cfg.ifvg_entry
        sgn = self.side.sign
        entry = cfg.round_price(zone.entry_price(mode))
        risk = (entry - stop_px) * sgn
        if risk <= 0:
            return
        stop = entry - sgn * c.max_stop_points if risk > c.max_stop_points else stop_px
        stop = (math.floor if self.side is Side.LONG else math.ceil)(stop / cfg.tick_size + sgn * 1e-9) * cfg.tick_size
        stop = cfg.round_price(stop)
        target = cfg.round_price(entry + sgn * c.target_points)
        self.zone = zone
        self.order = (entry, stop, target)
        self.state = READY
        self.s._ready_counter += 1
        self.ready_seq = self.s._ready_counter
        log.info("%s %s: range %s %.2f, %s [%.2f-%.2f] -> entry %.2f stop %.2f target %.2f", self.s.day,
                 self.name, "high" if self.side is Side.SHORT else "low", self.extreme, zone.kind,
                 zone.bottom, zone.top, entry, stop, target)


@dataclass
class Position:
    order: PlaceBracket
    tracker: Optional[SetupTracker]
    entry_price: float
    entry_time: datetime
    entry_idx: int
    closing: bool = False


class ICTLiquidityStrategy:
    def __init__(self, cfg: Optional[StrategyConfig] = None):
        self.cfg = cfg or StrategyConfig()
        self.day: Optional[date] = None
        self.pending: Optional[PlaceBracket] = None
        self.position: Optional[Position] = None
        self.warmup = False
        self._last_order: Optional[PlaceBracket] = None
        self._reset_day(None)

    # ==================================================================
    # day state
    # ==================================================================
    def _reset_day(self, day: Optional[date]) -> None:
        cfg = self.cfg
        self.day = day
        self.bars: list[Bar] = []
        self.swings = SwingTracker(cfg.swing_strength)
        self.trades_today = 0
        self.trades_by_setup = {"A": 0, "B": 0, "C": 0}
        self._ready_counter = 0
        self._order_seq = 0
        # Setup A state
        self.a_high = -math.inf
        self.a_low = math.inf
        self.agg5 = CandleAggregator(cfg.setup_a.sweep_timeframe_min)
        # Setup B state
        self.b_high = -math.inf
        self.b_low = math.inf
        self.b_last_close = math.nan
        self.b9_high = -math.inf   # 9am candle high / low so far
        self.b9_low = math.inf
        self.b_hour_checked = False
        self.b_sweep_closed = False

        a, b = cfg.setup_a, cfg.setup_b
        self.trackers: list = []
        if a.enabled:
            for side in (Side.LONG, Side.SHORT):
                self.trackers.append(SetupTracker(self, "A", side, mss_start=a.mss_start,
                                                  entry_start=a.entry_start, entry_end=a.entry_end))
        if b.enabled:
            filt = self._b_mss_filter if b.require_mss_close_inside_range else None
            for side in (Side.LONG, Side.SHORT):
                self.trackers.append(SetupTracker(self, "B", side, mss_start=b.mss_start,
                                                  entry_start=b.entry_start, entry_end=b.entry_end,
                                                  mss_filter=filt))
        if cfg.setup_c.enabled:
            for side in (Side.LONG, Side.SHORT):
                self.trackers.append(RangeCTracker(self, side))

    def _tracker(self, setup: str, side: Side):
        for t in self.trackers:
            if t.setup == setup and t.side is side:
                return t
        return None

    def _b_mss_filter(self, bar: Bar) -> bool:
        return self.b_low < bar.close < self.b_high

    # ==================================================================
    # main entry point
    # ==================================================================
    def on_bar(self, bar: Bar) -> list[Action]:
        if bar.ts.date() != self.day:
            if self.position is not None:
                log.warning("new day with an open position - keeping it under management")
            self._reset_day(bar.ts.date())
        self.bars.append(bar)
        i = len(self.bars) - 1
        self.swings.update(self.bars)

        now = bar.end.time()
        actions: list[Action] = []

        # 1) manage the open position
        if self.position is not None and not self.position.closing:
            reason = self._exit_reason(bar, i, now)
            if reason:
                self.position.closing = True
                actions.append(ClosePosition(reason))

        # 2) update ranges / sweeps / trackers
        self._update_setup_a(bar, i)
        self._update_setup_b(bar, i, now)
        for t in self.trackers:
            t.catch_up(i)

        # 3) manage the working entry order
        if self.pending is not None:
            t = self._tracker(self.pending.setup, self.pending.side)
            reason = None
            if now >= self.cfg.flatten_for(self.pending.setup):
                reason = "flatten time"
            elif t is None or t.state != PENDING:
                reason = "setup invalidated"
            elif now >= t.entry_end:
                reason = "entry window closed"
            elif t.cancel_reason:
                reason = t.cancel_reason
            if reason is None and t is not None and t.replaced:
                t.replaced = False
                actions.append(self._amend(t, bar))
            if reason:
                actions.append(CancelOrder(self.pending.order_id, reason))
                log.info("%s cancel %s: %s", self.day, self.pending.order_id, reason)
                if t is not None and t.state == PENDING:
                    t._finish(reason)
                self._last_order = self.pending
                self.pending = None

        # 4) place a new entry order
        if (self.position is None and self.pending is None
                and self.trades_today < self.cfg.max_trades_per_day):
            ready = [t for t in self.trackers if t.state == READY
                     and t.entry_start <= now < t.entry_end
                     and now < self.cfg.flatten_for(t.setup)
                     and self.trades_by_setup[t.setup] < self.cfg.max_trades_per_setup
                     and not (t.setup == "B" and self.cfg.setup_b.wait_for_hourly_close
                              and not self.b_hour_checked)]
            if ready:
                t = min(ready, key=lambda x: x.ready_seq)
                actions.append(self._place(t, bar))

        if self.warmup:
            return []
        return actions

    # ------------------------------------------------------------------
    def _amend(self, t: SetupTracker, bar: Bar) -> PlaceBracket:
        """Re-send the working order (same order id) with the tracker's new levels."""
        assert self.pending is not None and t.order is not None and t.zone is not None
        entry, stop, target = t.order
        old = self.pending
        order = PlaceBracket(old.order_id, old.setup, old.side, old.qty, entry, stop, target,
                             t.zone.kind, bar.end, note=f"moved to FVG {t.zone.bottom:.2f}-{t.zone.top:.2f}")
        self.pending = order
        log.info("%s amend %s -> @ %.2f SL %.2f TP %.2f", self.day, old.order_id, entry, stop, target)
        return order

    def _place(self, t: SetupTracker, bar: Bar) -> PlaceBracket:
        assert t.order is not None and t.zone is not None
        entry, stop, target = t.order
        self._order_seq += 1
        oid = f"{self.day:%Y%m%d}-{t.setup}-{t.side.name}-{self._order_seq}"
        qty = {"B": self.cfg.setup_b.quantity, "C": self.cfg.setup_c.quantity}.get(t.setup, self.cfg.quantity)
        order = PlaceBracket(oid, t.setup, t.side, qty, entry, stop, target,
                             t.zone.kind, bar.end,
                             note=f"zone {t.zone.bottom:.2f}-{t.zone.top:.2f} "
                                  f"{'range' if t.setup == 'C' else 'sweep'} {t.extreme:.2f}")
        t.state = PENDING
        t.cancel_reason = None
        self.pending = order
        log.info("%s place %s %s %s @ %.2f SL %.2f TP %.2f (%s)", self.day, oid, t.side.name,
                 order.qty, entry, stop, target, t.zone.kind)
        return order

    def _exit_reason(self, bar: Bar, i: int, now: time) -> Optional[str]:
        """The only exit besides the bracket's target and stop: flat at 11:59 (A / B and C each have their own setting)."""
        assert self.position is not None
        if now >= self.cfg.flatten_for(self.position.order.setup):
            return "time exit"
        return None

    # ------------------------------------------------------------------
    def _update_setup_a(self, bar: Bar, i: int) -> None:
        a = self.cfg.setup_a
        if not a.enabled:
            return
        tb = bar.ts.time()
        if a.range_start <= tb < a.range_end:
            self.a_high = max(self.a_high, bar.high)
            self.a_low = min(self.a_low, bar.low)
        if tb < a.range_end:
            self.agg5.add(bar, i)  # keep the aggregator aligned, candles before 10:00 unused
            return
        for c in self.agg5.add(bar, i):
            self._on_a_candle(c, i)

    def _on_a_candle(self, c: Candle, i: int) -> None:
        a = self.cfg.setup_a
        hi, lo = self.a_high, self.a_low
        if not (math.isfinite(hi) and math.isfinite(lo)):
            return
        ct = c.start.time()
        if not (a.sweep_start <= ct < a.sweep_end):
            return
        inside = lo < c.close < hi
        if not inside:
            return
        short_t = self._tracker("A", Side.SHORT)
        long_t = self._tracker("A", Side.LONG)
        if c.high > hi and short_t is not None:
            short_t.start_sweep(c.high, c.high_idx, i)
        if c.low < lo and long_t is not None:
            long_t.start_sweep(c.low, c.low_idx, i)

    # ------------------------------------------------------------------
    def _update_setup_b(self, bar: Bar, i: int, now: time) -> None:
        b = self.cfg.setup_b
        if not b.enabled:
            return
        tb = bar.ts.time()
        if b.range_start <= tb < b.range_end:
            self.b_high = max(self.b_high, bar.high)
            self.b_low = min(self.b_low, bar.low)
            return
        if not (math.isfinite(self.b_high) and math.isfinite(self.b_low)):
            return
        if b.sweep_start <= tb < b.sweep_end:
            self.b_last_close = bar.close
            self.b9_high = max(self.b9_high, bar.high)
            self.b9_low = min(self.b9_low, bar.low)
            if bar.high > self.b_high:
                t = self._tracker("B", Side.SHORT)
                if t is not None:
                    t.start_sweep(bar.high, i, i)
            if bar.low < self.b_low:
                t = self._tracker("B", Side.LONG)
                if t is not None:
                    t.start_sweep(bar.low, i, i)
        if not self.b_hour_checked and now >= b.sweep_end:
            self.b_hour_checked = True
            closed_inside = self.b_low < self.b_last_close < self.b_high
            for t in self.trackers:
                if t.setup != "B":
                    continue
                if t.state == WAIT_SWEEP:
                    t._finish("9am candle did not sweep the 8am range")
                elif not closed_inside and b.require_hourly_close_inside and t.state in PRE_TRADE + (PENDING,):
                    # PENDING trackers are cancelled in step 3 of on_bar
                    t._finish("9am candle closed outside the 8am range")

    # ==================================================================
    # executor callbacks
    # ==================================================================
    def on_entry_filled(self, order_id: str, price: float, ts: datetime) -> None:
        if self.pending is not None and self.pending.order_id == order_id:
            order = self.pending
        elif self._last_order is not None and self._last_order.order_id == order_id:
            # filled while our cancel was in flight - manage the position anyway
            log.warning("late fill for cancelled order %s - managing the position", order_id)
            order = self._last_order
        else:
            log.error("fill for unknown order %s ignored", order_id)
            return
        t = self._tracker(order.setup, order.side)
        if t is not None:
            t.state = IN_TRADE
        self.pending = None
        self.position = Position(order, t, price, ts, entry_idx=len(self.bars))
        self.trades_today += 1
        self.trades_by_setup[order.setup] = self.trades_by_setup.get(order.setup, 0) + 1
        log.info("%s FILLED %s %s @ %.2f", self.day, order.order_id, order.side.name, price)

    def on_order_cancelled(self, order_id: str) -> None:
        if self.pending is not None and self.pending.order_id == order_id:
            self._last_order = self.pending
            t = self._tracker(self.pending.setup, self.pending.side)
            if t is not None and t.state == PENDING:
                t._finish("order cancelled")
            self.pending = None

    def on_position_closed(self, price: float, ts: datetime, reason: str) -> None:
        pos = self.position
        if pos is None:
            return
        log.info("%s CLOSED %s @ %.2f (%s)", self.day, pos.order.order_id, price, reason)
        if pos.tracker is not None:
            pos.tracker._finish(f"trade closed: {reason}")
        if self.trades_by_setup.get(pos.order.setup, 0) >= self.cfg.max_trades_per_setup:
            for t in self.trackers:
                if t.setup == pos.order.setup and t.state in PRE_TRADE:
                    t._finish("max trades for this setup reached")
        self.position = None

    # ------------------------------------------------------------------
    def end_warmup(self) -> None:
        """Called by the live runner after replaying today's history.

        Orders 'placed' during the replay never reached the broker, so put the
        setup back to READY; the next live bar re-places it if still valid.
        """
        self.warmup = False
        if self.pending is not None:
            t = self._tracker(self.pending.setup, self.pending.side)
            if t is not None and t.state == PENDING:
                t.state = READY
            self.pending = None
        self.position = None

    def status(self) -> str:
        parts = [f"{t.name}:{t.state}" for t in self.trackers]
        return f"{self.day} trades={self.trades_today} " + " ".join(parts)
