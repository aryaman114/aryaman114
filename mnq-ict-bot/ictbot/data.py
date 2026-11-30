"""Loading 1-minute OHLC data and generating synthetic sample data."""
from __future__ import annotations

import math
import random
from datetime import datetime, timedelta
from typing import Iterator, Optional
from zoneinfo import ZoneInfo

from .models import Bar

NY = ZoneInfo("America/New_York")

_TS_NAMES = ("timestamp", "datetime", "date_time", "time", "date", "ts")


def load_csv(path: str, tz: str = "America/New_York", ts_col: Optional[str] = None) -> list[Bar]:
    """Load 1m bars from CSV.

    Accepts a single timestamp column (``timestamp``/``datetime``/``time``...) or
    separate ``date`` + ``time`` columns, plus open/high/low/close[/volume]
    (case-insensitive). Naive timestamps are interpreted in ``tz``; everything is
    converted to New York time. Timestamps must be the bar OPEN time.
    """
    import pandas as pd

    df = pd.read_csv(path)
    df.columns = [str(c).strip().lower() for c in df.columns]
    if ts_col:
        ts = pd.to_datetime(df[ts_col.lower()])
    elif "date" in df.columns and "time" in df.columns:
        ts = pd.to_datetime(df["date"].astype(str) + " " + df["time"].astype(str))
    else:
        col = next((c for c in _TS_NAMES if c in df.columns), None)
        if col is None:
            raise ValueError(f"no timestamp column found in {list(df.columns)}")
        raw = df[col]
        if pd.api.types.is_numeric_dtype(raw):  # epoch seconds / milliseconds
            unit = "ms" if raw.abs().max() > 1e11 else "s"
            ts = pd.to_datetime(raw, unit=unit, utc=True)
        elif raw.astype(str).str.contains(r"(?:[+-]\d\d:?\d\d|Z)$", regex=True).any():
            ts = pd.to_datetime(raw, utc=True)  # offsets present (may change with DST)
        else:
            ts = pd.to_datetime(raw)
    if ts.dt.tz is None:
        ts = ts.dt.tz_localize(tz, ambiguous="infer", nonexistent="shift_forward")
    ts = ts.dt.tz_convert(NY)
    vol = df["volume"] if "volume" in df.columns else [0.0] * len(df)
    bars = [Bar(t.to_pydatetime(), float(o), float(h), float(l), float(c), float(v))
            for t, o, h, l, c, v in zip(ts, df["open"], df["high"], df["low"], df["close"], vol)]
    bars.sort(key=lambda b: b.ts)
    return bars


def save_csv(bars: list[Bar], path: str) -> None:
    with open(path, "w") as fh:
        fh.write("timestamp,open,high,low,close,volume\n")
        for b in bars:
            fh.write(f"{b.ts.isoformat()},{b.open},{b.high},{b.low},{b.close},{b.volume}\n")


def download_yfinance(symbol: str = "MNQ=F", period: str = "7d") -> list[Bar]:
    """Recent 1m bars from Yahoo Finance (max ~7 days, for quick experiments only)."""
    import yfinance as yf  # optional dependency

    df = yf.download(symbol, period=period, interval="1m", progress=False, auto_adjust=False)
    if df.empty:
        raise RuntimeError("no data returned")
    if hasattr(df.columns, "levels"):
        df.columns = [c[0] if isinstance(c, tuple) else c for c in df.columns]
    df = df.tz_convert(NY)
    return [Bar(ts.to_pydatetime(), float(r.Open), float(r.High), float(r.Low), float(r.Close),
                float(getattr(r, "Volume", 0) or 0)) for ts, r in df.iterrows()]


def synthetic_days(n_days: int = 60, start: str = "2026-01-05", seed: int = 7,
                   price: float = 20000.0) -> Iterator[Bar]:
    """Random-walk 1m bars 06:00-12:00 NY on weekdays (for smoke tests / demos)."""
    rng = random.Random(seed)
    d = datetime.fromisoformat(start).replace(tzinfo=NY)
    made = 0
    while made < n_days:
        if d.weekday() < 5:
            t = d.replace(hour=6, minute=0)
            end = d.replace(hour=12, minute=0)
            drift = rng.gauss(0, 0.3)
            while t < end:
                minute_of_day = t.hour * 60 + t.minute
                vol = 6.0 if minute_of_day >= 9 * 60 + 30 else 3.0
                o = price
                c = o + drift + rng.gauss(0, vol)
                h = max(o, c) + abs(rng.gauss(0, vol * 0.6))
                l = min(o, c) - abs(rng.gauss(0, vol * 0.6))
                q = lambda x: round(x * 4) / 4  # noqa: E731
                yield Bar(t, q(o), q(h), q(l), q(c), rng.randint(50, 500))
                price = q(c)
                t += timedelta(minutes=1)
            made += 1
        d += timedelta(days=1)
        price += rng.gauss(0, 40)
        if not math.isfinite(price):  # pragma: no cover
            price = 20000.0
