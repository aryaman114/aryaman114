"""Core data types shared by the strategy, the backtester and the live runner."""
from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, timedelta
from enum import Enum
from typing import Optional, Union

ONE_MIN = timedelta(minutes=1)


class Side(Enum):
    LONG = 1
    SHORT = -1

    @property
    def sign(self) -> int:
        return self.value

    @property
    def opposite(self) -> "Side":
        return Side.SHORT if self is Side.LONG else Side.LONG

    def __str__(self) -> str:  # pragma: no cover - cosmetic
        return self.name


@dataclass(frozen=True)
class Bar:
    """A completed OHLC bar. ``ts`` is the bar's OPEN time (tz-aware, New York)."""

    ts: datetime
    open: float
    high: float
    low: float
    close: float
    volume: float = 0.0

    @property
    def end(self) -> datetime:
        return self.ts + ONE_MIN


# --------------------------------------------------------------------------
# Actions emitted by the strategy; the executor (backtester / broker) obeys them
# --------------------------------------------------------------------------
@dataclass(frozen=True)
class PlaceBracket:
    """Limit entry with an attached take-profit limit and stop-loss stop (OCO)."""

    order_id: str
    setup: str
    side: Side
    qty: int
    entry_price: float
    stop_price: float
    target_price: float
    zone_kind: str
    created_at: datetime
    note: str = ""


@dataclass(frozen=True)
class CancelOrder:
    order_id: str
    reason: str


@dataclass(frozen=True)
class ClosePosition:
    """Flatten the open position at market (also cancels its TP/SL orders)."""

    reason: str


@dataclass(frozen=True)
class ModifyStop:
    """Move the working stop-loss of the open position (e.g. to breakeven)."""

    stop_price: float
    reason: str


Action = Union[PlaceBracket, CancelOrder, ClosePosition, ModifyStop]


@dataclass
class Trade:
    setup: str
    side: Side
    qty: int
    entry_time: datetime
    entry_price: float
    stop_price: float
    target_price: float
    zone_kind: str
    exit_time: Optional[datetime] = None
    exit_price: Optional[float] = None
    exit_reason: str = ""
    pnl_points: float = 0.0
    pnl_usd: float = 0.0
    commission: float = 0.0
    extra: dict = field(default_factory=dict)

    def to_row(self) -> dict:
        return {
            "date": self.entry_time.date().isoformat(),
            "setup": self.setup,
            "side": self.side.name,
            "qty": self.qty,
            "zone": self.zone_kind,
            "entry_time": self.entry_time.strftime("%H:%M"),
            "entry": self.entry_price,
            "stop": self.stop_price,
            "target": self.target_price,
            "exit_time": self.exit_time.strftime("%H:%M") if self.exit_time else "",
            "exit": self.exit_price,
            "exit_reason": self.exit_reason,
            "breakeven": "yes" if "stop_moved" in self.extra else "",
            "pnl_points": round(self.pnl_points, 2),
            "pnl_usd": round(self.pnl_usd, 2),
        }
