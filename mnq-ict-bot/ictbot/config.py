"""Strategy configuration. Every rule of the trading plan is a field here.

All clock times are New York time (America/New_York), the standard for ICT
sessions and for CME equity-index futures such as MNQ.
"""
from __future__ import annotations

import dataclasses
from dataclasses import dataclass, field
from datetime import time
from pathlib import Path
from typing import Any

try:  # Python 3.11+
    import tomllib
except ModuleNotFoundError:  # pragma: no cover
    tomllib = None  # type: ignore


def _t(s: str) -> time:
    h, m = s.split(":")
    return time(int(h), int(m))


@dataclass
class SetupAConfig:
    """Setup A - 7:00-10:00 range, 5m sweep 10:00-10:20, 1m MSS + FVG/IFVG."""

    enabled: bool = True
    range_start: time = time(7, 0)
    range_end: time = time(10, 0)
    sweep_start: time = time(10, 0)   # first 5m candle that may sweep
    sweep_end: time = time(10, 20)    # 5m candles must START before this (last = 10:15)
    sweep_timeframe_min: int = 5
    mss_start: time = time(10, 0)
    entry_start: time = time(10, 0)
    entry_end: time = time(10, 30)
    # If the FVG entry is not reached and price keeps moving and prints a NEW FVG beyond
    # the current entry, move the limit to the new FVG's midpoint (repeats while unfilled).
    follow_new_fvg: bool = True
    # Same, for an IFVG that forms (is inverted) while the entry is waiting: the order
    # moves to the IFVG's starting point. The newest zone wins (FVG on a tie).
    follow_new_ifvg: bool = True
    # Distance between the current entry (first FVG midpoint) and the new FVG midpoint,
    # in points. The order only moves when min <= distance <= max (max 0 = no limit).
    new_fvg_min_distance: float = 0.0
    new_fvg_max_distance: float = 0.0


@dataclass
class SetupBConfig:
    """Setup B - 8am 1h candle is the range, 9am 1h candle sweeps it."""

    enabled: bool = True
    range_start: time = time(8, 0)    # the 8am hourly candle
    range_end: time = time(9, 0)
    sweep_start: time = time(9, 0)    # the 9am hourly candle
    sweep_end: time = time(10, 0)
    mss_start: time = time(9, 30)     # MSS only counts from 9:30 onward
    entry_start: time = time(9, 45)
    entry_end: time = time(10, 20)
    # The 9am candle only closes at 10:00, but entries start at 9:45. So the
    # bot requires the MSS candle to close back inside the 8am range, and at
    # 10:00 it cancels any B setup that has not filled yet if the 9am candle
    # closed outside the 8am range.
    require_mss_close_inside_range: bool = True
    require_hourly_close_inside: bool = True
    # No Setup B trade unless the 9am candle CLOSED inside the 8am range. The 9am candle
    # closes at 10:00, so B orders are only sent from 10:00 (after that close is known).
    wait_for_hourly_close: bool = True
    # Stop / target from the hourly candles (Setup B only):
    #   buy : stop = 9am candle low,  target = 8am candle high
    #   sell: stop = 9am candle high, target = 8am candle low
    # (no 100-point target / 100-point stop cap). Before 10:00 the 9am candle is still
    # forming, so its low/high so far is used. False = same points rules as Setup A.
    stop_target_from_candles: bool = True
    # The 9am-candle stop may be at most this far from the entry. Wider -> the setup is
    # ignored (no trade), it is not capped.
    max_stop_points: float = 130.0
    quantity: int = 1                   # contracts per Setup B trade


@dataclass
class SetupCConfig:
    """Setup C - 10:00-12:00 range. Reversal trades from the range high and low.

    The range is built live from 10:00 (running high / low).
    SELL: after the range high, wait for the 1m MSS - a candle body-closing below the last
          swing low (2 candles before & after) that formed before the high. Entry zone =
          the FVGs between that swing and the MSS candle, same rules as Setup A: last FVG
          midpoint (normally the FVG the MSS candle makes), the breaker if its 50% lies
          beyond that FVG, or the IFVG starting point if there is no FVG.
    BUY : mirror image from the range low.
    A new range high (low) before the order goes in means a new MSS is needed.
    Stop = range high (sell) / range low (buy), capped at ``max_stop_points``.
    Target = entry +/- ``target_points``.
    """

    enabled: bool = True
    range_start: time = time(10, 0)
    range_end: time = time(12, 0)
    entry_start: time = time(10, 0)   # orders are only placed 10:00-11:00
    entry_end: time = time(11, 0)
    flatten_time: time = time(11, 59)  # an open Setup C trade is closed at 11:59
    target_points: float = 130.0
    max_stop_points: float = 130.0
    quantity: int = 1


@dataclass
class StrategyConfig:
    timezone: str = "America/New_York"

    # Instrument (MNQ: 0.25 tick, $0.50 per tick = $2 per point)
    symbol: str = "MNQ"
    tick_size: float = 0.25
    point_value: float = 2.0
    quantity: int = 1                   # contracts per Setup A trade (Setup B: setup_b.quantity)

    # Risk / targets (Setup A; Setup B uses the hourly candles, see SetupBConfig)
    target_points: float = 130.0         # Setup A take profit (default 130)
    max_stop_points: float = 130.0       # Setup A FVG / breaker entries: stop cap (X, default 130)
    ifvg_max_stop_points: float = 130.0  # Setup A IFVG entries: stop cap (X, default 130)
    stop_buffer_ticks: int = 0          # extra ticks beyond the swing high/low

    # Market structure
    swing_strength: int = 2             # swing = 2 candles before and 2 after (5-candle fractal)
    # Entry zone: FVGs between the swing (sweep extreme) and the MSS candle.
    # Only the FIRST and the LAST of them are marked; the entry uses ``fvg_pick``.
    # If no FVG is present the IFVG is used.
    fvg_pick: str = "last"              # "last" = nearest the MSS, "first" = nearest the swing
    fvg_entry: str = "ce"               # "ce" = midpoint (50%) of the FVG, "edge" = first touch
    ifvg_entry: str = "edge"            # "edge" = starting point (first touch) of the IFVG, "ce" = midpoint
    # Breaker block (wick to wick: highest high to lowest low of its candles): if it sits
    # below the FVG (buy) / above it (sell), enter at the breaker instead.
    use_breaker: bool = True
    breaker_entry: str = "mid"          # "mid" = 50% of the breaker, "edge" = first touch (top for buys)
    breaker_lookback_bars: int = 5      # candles searched back from the broken swing
                                        # (consecutive same-type candles join the breaker)
    zone_search_bars_after_mss: int = 20 # how long to wait for an FVG/IFVG to print after MSS
    ifvg_lookback_bars: int = 20        # how far before the sweep to look for an FVG to invert

    # Trade management
    cancel_if_target_hit_before_entry: bool = True
    flatten_time: time = time(11, 59)   # Setup A / B positions closed (Setup C: setup_c.flatten_time)
    max_trades_per_day: int = 3
    max_trades_per_setup: int = 1

    setup_a: SetupAConfig = field(default_factory=SetupAConfig)
    setup_b: SetupBConfig = field(default_factory=SetupBConfig)
    setup_c: SetupCConfig = field(default_factory=SetupCConfig)

    # ------------------------------------------------------------------
    def flatten_for(self, setup: str) -> time:
        """Time at which a trade of ``setup`` is closed and its unfilled order cancelled."""
        return self.setup_c.flatten_time if setup == "C" else self.flatten_time

    def last_flatten(self) -> time:
        return max(self.flatten_time, self.setup_c.flatten_time) if self.setup_c.enabled else self.flatten_time

    def round_price(self, price: float) -> float:
        ticks = round(price / self.tick_size)
        return round(ticks * self.tick_size, 6)

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "StrategyConfig":
        data = dict(data)
        a = _build(SetupAConfig, data.pop("setup_a", {}))
        b = _build(SetupBConfig, data.pop("setup_b", {}))
        c = _build(SetupCConfig, data.pop("setup_c", {}))
        cfg = _build(cls, data)
        cfg.setup_a, cfg.setup_b, cfg.setup_c = a, b, c
        cfg.validate()
        return cfg

    @classmethod
    def load(cls, path: str | Path) -> "StrategyConfig":
        if tomllib is None:  # pragma: no cover
            raise RuntimeError("TOML config needs Python 3.11+")
        with open(path, "rb") as fh:
            raw = tomllib.load(fh)
        return cls.from_dict(raw.get("strategy", raw))

    def validate(self) -> None:
        for name in ("fvg_entry", "ifvg_entry"):
            if getattr(self, name) not in ("edge", "ce"):
                raise ValueError(f"{name} must be 'edge' or 'ce'")
        # old names from before the breaker became wick to wick
        self.breaker_entry = {"wick_mid": "mid", "body": "edge"}.get(self.breaker_entry, self.breaker_entry)
        if self.breaker_entry not in ("mid", "edge"):
            raise ValueError("breaker_entry must be 'mid' or 'edge'")
        if self.fvg_pick not in ("first", "last"):
            raise ValueError("fvg_pick must be 'first' or 'last'")
        if self.swing_strength < 1:
            raise ValueError("swing_strength must be >= 1")
        if self.quantity < 1 or self.setup_b.quantity < 1 or self.setup_c.quantity < 1:
            raise ValueError("quantity must be >= 1")


# settings that were removed: still accepted in old config files, but ignored
_REMOVED_KEYS = {"invalidate_on_5m_close_outside"}


def _build(klass, values: dict[str, Any]):
    names = {f.name: f for f in dataclasses.fields(klass)}
    kwargs = {}
    for key, val in values.items():
        if key in _REMOVED_KEYS:
            continue
        if key not in names:
            raise ValueError(f"unknown config key for {klass.__name__}: {key}")
        default = names[key].default
        if isinstance(default, time) and isinstance(val, str):
            val = _t(val)
        kwargs[key] = val
    return klass(**kwargs)
