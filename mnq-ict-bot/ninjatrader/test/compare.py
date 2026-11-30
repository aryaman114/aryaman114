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
          "Profit target": "T", "Stop loss": "S", "Time exit": "X"}


def py_trades(bars, cfg):
    res = Backtester(cfg, slippage_ticks=1).run(bars)
    out = []
    for t in res.trades:
        reason = REASON[t.exit_reason]
        out.append((t.setup, t.side.name, t.entry_time.strftime("%Y-%m-%d %H:%M"), round(t.entry_price, 2),
                    round(t.stop_price, 2), round(t.target_price, 2), t.exit_time.strftime("%Y-%m-%d %H:%M"),
                    round(t.exit_price, 2), reason, t.qty))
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
                     round(float(r["target"]), 2), r["exit_time"], round(float(r["exit"]), 2), REASON[r["reason"]],
                     int(r["qty"])))
    return rows


def cfg_for(a=True, b=True, c=False, **kw):
    s = StrategyConfig(**kw)
    s.setup_a.enabled = a
    s.setup_b.enabled = b
    s.setup_c.enabled = c
    return s


def main(exe: str) -> int:
    cases = []
    for name in ("a_short_target", "a_short_pullback", "a_short_runup_reversal", "a_short_time_exit", "a_short_wide_stop",
                 "a_short_ifvg_only", "a_short_breaker"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(b=False), ["EnableSetupB=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20025), cfg_for(b=False), ["EnableSetupB=False"]))
    for name in ("a_short_new_fvg", "a_short_new_ifvg"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(b=False), ["EnableSetupB=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20025), cfg_for(b=False), ["EnableSetupB=False"]))
    c_nf = cfg_for(b=False)
    c_nf.setup_a.follow_new_fvg = False
    cases.append(("a_short_new_fvg, follow off", sc.a_short_new_fvg(), c_nf, ["EnableSetupB=False", "AFollowNewFvg=False"]))
    c_ni = cfg_for(b=False)
    c_ni.setup_a.follow_new_ifvg = False
    cases.append(("a_short_new_ifvg, IFVG follow off", sc.a_short_new_ifvg(), c_ni, ["EnableSetupB=False", "AFollowNewIfvg=False"]))
    c_ni2 = cfg_for(b=False)
    c_ni2.setup_a.new_fvg_min_distance = 25
    cases.append(("a_short_new_ifvg, min distance 25", sc.a_short_new_ifvg(), c_ni2, ["EnableSetupB=False", "ANewFvgMinDistance=25"]))
    cases.append(("a_short_target, target 100", sc.a_short_target(), cfg_for(b=False, target_points=100),
                  ["EnableSetupB=False", "TargetPoints=100"]))
    cases.append(("synthetic, target 100", list(synthetic_days(150, seed=14)), cfg_for(c=True, target_points=100),
                  ["TargetPoints=100"]))
    cases.append(("a_short_wide_stop, FVG max stop 100", sc.a_short_wide_stop(), cfg_for(b=False, max_stop_points=100),
                  ["EnableSetupB=False", "MaxStopPoints=100"]))
    for name in ("a_short_ifvg_wide_stop", "a_short_new_ifvg_wide_stop"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(b=False), ["EnableSetupB=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20025), cfg_for(b=False), ["EnableSetupB=False"]))
        c_x = cfg_for(b=False, ifvg_max_stop_points=75)
        cases.append((name + ", IFVG stop 75", bars, c_x, ["EnableSetupB=False", "IfvgMaxStopPoints=75"]))
    for mn, mx in ((30, 0), (40, 0), (0, 50), (0, 30)):
        c_d = cfg_for(b=False)
        c_d.setup_a.new_fvg_min_distance, c_d.setup_a.new_fvg_max_distance = mn, mx
        cases.append((f"a_short_new_fvg, distance {mn}-{mx}", sc.a_short_new_fvg(), c_d,
                      ["EnableSetupB=False", f"ANewFvgMinDistance={mn}", f"ANewFvgMaxDistance={mx}"]))
    c_d2 = cfg_for(c=True)
    c_d2.setup_a.new_fvg_min_distance, c_d2.setup_a.new_fvg_max_distance = 10, 40
    cases.append(("synthetic, new FVG distance 10-40", list(synthetic_days(150, seed=13)), c_d2,
                  ["ANewFvgMinDistance=10", "ANewFvgMaxDistance=40"]))
    for name in ("b_short_target", "b_mss_before_930", "b_short_9am_closes_outside"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(a=False), ["EnableSetupA=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20025), cfg_for(a=False), ["EnableSetupA=False"]))
    cases.append(("a_short_breaker edge entry", sc.a_short_breaker(), cfg_for(b=False, breaker_entry="edge"),
                  ["EnableSetupB=False", "BreakerEntry=Edge"]))
    cases.append(("b_short_target fvg first", sc.b_short_target(), cfg_for(a=False, fvg_pick="first"),
                  ["EnableSetupA=False", "FvgPick=First"]))
    cases.append(("synthetic 250 days", list(synthetic_days(250, seed=1)), cfg_for(c=True), []))
    cases.append(("synthetic 250 days seed 9", list(synthetic_days(250, seed=9)), cfg_for(c=True), []))
    cases.append(("synthetic 250 days A + B only", list(synthetic_days(250, seed=1)), cfg_for(), []))
    cases.append(("synthetic 250 days C only", list(synthetic_days(250, seed=3)), cfg_for(a=False, b=False, c=True),
                  ["EnableSetupA=False", "EnableSetupB=False"]))
    c_c = cfg_for(a=False, b=False, c=True)
    c_c.setup_c.target_points, c_c.setup_c.max_stop_points = 60, 40
    cases.append(("synthetic C only, TP 60 / max stop 40", list(synthetic_days(200, seed=8)), c_c,
                  ["EnableSetupA=False", "EnableSetupB=False", "CTargetPoints=60", "CMaxStopPoints=40"]))
    for name in ("c_short_target", "c_short_drift", "c_short_no_mss"):
        bars = getattr(sc, name)()
        cases.append((name, bars, cfg_for(a=False, b=False, c=True), ["EnableSetupA=False", "EnableSetupB=False"]))
        cases.append((name + " (mirror)", sc.mirror(bars, 20000), cfg_for(a=False, b=False, c=True),
                      ["EnableSetupA=False", "EnableSetupB=False"]))
    cases.append(("b_short_wide_9am (167.5 pts: ignored)", sc.b_short_wide_9am(), cfg_for(a=False), ["EnableSetupA=False"]))
    cases.append(("b_short_wide_9am mirror", sc.mirror(sc.b_short_wide_9am(), 20025), cfg_for(a=False), ["EnableSetupA=False"]))
    cases.append(("b_short_9am_127 (127.5 pts: traded)", sc.b_short_9am_127(), cfg_for(a=False), ["EnableSetupA=False"]))
    cases.append(("b_short_9am_127 mirror", sc.mirror(sc.b_short_9am_127(), 20025), cfg_for(a=False), ["EnableSetupA=False"]))
    c_w = cfg_for(a=False)
    c_w.setup_b.max_stop_points = 200
    cases.append(("b_short_wide_9am, B max stop 200", sc.b_short_wide_9am(), c_w, ["EnableSetupA=False", "BMaxStopPoints=200"]))
    c_off = cfg_for(a=False)
    c_off.setup_b.stop_target_from_candles = False
    cases.append(("b_short_target, B on points rules", sc.b_short_target(), c_off,
                  ["EnableSetupA=False", "BStopTargetFromCandles=False"]))
    c_off2 = cfg_for(c=True)
    c_off2.setup_b.stop_target_from_candles = False
    cases.append(("synthetic, B on points rules", list(synthetic_days(150, seed=5)), c_off2,
                  ["BStopTargetFromCandles=False"]))
    c_q = cfg_for(c=True, quantity=3)
    c_q.setup_b.quantity = 2
    c_q.setup_c.quantity = 4
    cases.append(("synthetic, 3 contracts A / 2 B / 4 C", list(synthetic_days(120, seed=11)), c_q,
                  ["Contracts=3", "BContracts=2", "CContracts=4"]))
    c_nw = cfg_for(c=True)
    c_nw.setup_b.wait_for_hourly_close = False
    c_nw.setup_a.follow_new_fvg = False
    cases.append(("synthetic, old A/B entry rules", list(synthetic_days(150, seed=12)), c_nw,
                  ["BWaitForHourlyClose=False", "AFollowNewFvg=False"]))
    cases.append(("synthetic, no breaker", list(synthetic_days(150, seed=4)),
                  cfg_for(c=True, use_breaker=False), ["UseBreaker=False"]))
    cases.append(("synthetic, breaker edge entry", list(synthetic_days(150, seed=6)),
                  cfg_for(breaker_entry="edge"), ["BreakerEntry=Edge"]))

    failed = 0
    for name, bars, cfg, args in cases:
        if not cfg.setup_c.enabled:
            args = [*args, "EnableSetupC=False"]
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
