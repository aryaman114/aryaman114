"""Check that the NinjaTrader strategy makes exactly the same trades as the Python bot.

Runs every hand-built test scenario (and their mirror images) plus a long run of
synthetic random-walk days through both engines and compares the trade lists.

    mcs -langversion:5 -r:System.Xml.dll -out:harness.exe NtStubs.cs Harness.cs ../MNQICTLiquiditySweep.cs
    python ninjatrader/test/compare.py path/to/harness.exe
"""
from __future__ import annotations

import csv
import io
import os
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, ROOT)
sys.path.insert(0, os.path.join(ROOT, "tests"))

import scenarios as sc  # noqa: E402
from ictbot.backtest import Backtester  # noqa: E402
from ictbot.config import StrategyConfig  # noqa: E402
from ictbot.data import save_csv, synthetic_days  # noqa: E402

REASON = {"target": "T", "stop loss": "S", "stop loss (gap)": "S", "time exit": "X",
          "trailing stop": "TR", "trailing stop (gap)": "TR", "trailing exit": "TRX",
          "Profit target": "T", "Stop loss": "S", "Time exit": "X", "Trailing stop": "TR", "Trailing exit": "TRX"}


def py_trades(bars, cfg):
    res = Backtester(cfg, slippage_ticks=1).run(bars)
    out = []
    for t in res.trades:
        reason = REASON[t.exit_reason]
        out.append((t.setup, t.side.name, t.entry_time.strftime("%Y-%m-%d %H:%M"), round(t.entry_price, 2),
                    round(t.stop_price, 2), round(t.target_price, 2), t.exit_time.strftime("%Y-%m-%d %H:%M"),
                    round(t.exit_price, 2), reason))
    return out


def cs_trades(exe, bars, args):
    with tempfile.NamedTemporaryFile("w", suffix=".csv", delete=False) as fh:
        path = fh.name
    save_csv(bars, path)
    out = subprocess.run(["mono", exe, path, *args], capture_output=True, text=True, check=True).stdout
    os.unlink(path)
    rows = []
    for r in csv.DictReader(io.StringIO(out)):
        rows.append((r["setup"], r["side"], r["entry_time"], round(float(r["entry"]), 2), round(float(r["stop"]), 2),
                     round(float(r["target"]), 2), r["exit_time"], round(float(r["exit"]), 2), REASON[r["reason"]]))
    return rows


def cfg_for(a=True, b=True, trail_a=True, trail_b=False, **kw):
    c = StrategyConfig(**kw)
    c.setup_a.enabled = a
    c.setup_b.enabled = b
    c.setup_a.trailing_stop = trail_a
    c.setup_b.trailing_stop = trail_b
    return c


def main(exe: str) -> int:
    cases = []
    for name in ("a_short_target", "a_short_pullback", "a_short_trail", "a_short_trail_same_bar", "a_short_time_exit", "a_short_wide_stop",
                 "a_short_ifvg_only", "a_short_breaker"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(b=False), ["EnableSetupB=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20025), cfg_for(b=False), ["EnableSetupB=False"]))
    for name in ("b_short_target", "b_mss_before_930"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(a=False), ["EnableSetupA=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20025), cfg_for(a=False), ["EnableSetupA=False"]))
    cases.append(("a_short_breaker body entry", sc.a_short_breaker(), cfg_for(b=False, breaker_entry="body"),
                  ["EnableSetupB=False", "BreakerEntry=BodyTouch"]))
    cases.append(("b_short_target fvg first", sc.b_short_target(), cfg_for(a=False, fvg_pick="first"),
                  ["EnableSetupA=False", "FvgPick=First"]))
    cases.append(("synthetic 250 days", list(synthetic_days(250, seed=1)), cfg_for(), []))
    cases.append(("synthetic 250 days seed 9", list(synthetic_days(250, seed=9)), cfg_for(), []))
    cases.append(("synthetic, no breaker", list(synthetic_days(150, seed=4)),
                  cfg_for(use_breaker=False), ["UseBreaker=False"]))
    cases.append(("synthetic, trailing off", list(synthetic_days(150, seed=5)),
                  cfg_for(trail_a=False), ["ATrailingStop=False"]))
    cases.append(("synthetic, trailing on for A and B", list(synthetic_days(150, seed=8)),
                  cfg_for(trail_b=True), ["BTrailingStop=True"]))
    cases.append(("b_short_target, B trailing on", sc.b_short_target(), cfg_for(a=False, trail_b=True),
                  ["EnableSetupA=False", "BTrailingStop=True"]))
    cases.append(("synthetic, trail from 30 pts at 20 pts", list(synthetic_days(150, seed=6)),
                  cfg_for(trailing_start_points=30, trailing_distance_points=20),
                  ["TrailStartPoints=30", "TrailDistancePoints=20"]))

    failed = 0
    for name, bars, cfg, args in cases:
        p, c = py_trades(bars, cfg), cs_trades(exe, bars, args)
        ok = p == c
        failed += not ok
        print(f"{'OK  ' if ok else 'FAIL'} {name}: {len(p)} trades (python) / {len(c)} trades (ninjatrader)")
        if not ok:
            for i, (x, y) in enumerate(zip(p, c)):
                if x != y:
                    print("   first difference at trade", i)
                    print("   python:", x)
                    print("   ninja :", y)
                    break
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
