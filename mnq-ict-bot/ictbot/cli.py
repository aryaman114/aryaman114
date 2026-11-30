"""Command line:  python -m ictbot {backtest,sample,download,live} ..."""
from __future__ import annotations

import argparse
import json
import logging
import sys

from .config import StrategyConfig


def _cfg(path: str | None) -> StrategyConfig:
    return StrategyConfig.load(path) if path else StrategyConfig()


def cmd_backtest(a) -> None:
    from .backtest import Backtester
    from .data import load_csv

    cfg = _cfg(a.config)
    bars = load_csv(a.csv, tz=a.tz)
    print(f"loaded {len(bars)} bars {bars[0].ts:%Y-%m-%d} -> {bars[-1].ts:%Y-%m-%d}", file=sys.stderr)
    res = Backtester(cfg, slippage_ticks=a.slippage_ticks, commission_per_side=a.commission).run(bars)
    for t in res.trades:
        r = t.to_row()
        print(f"{r['date']} {r['setup']} {r['side']:5} {r['zone']:4} in {r['entry_time']} @ {r['entry']:.2f} "
              f"SL {r['stop']:.2f} TP {r['target']:.2f} | out {r['exit_time']} @ {r['exit']:.2f} "
              f"{r['exit_reason']:<12.40} {r['pnl_points']:+8.2f} pts {r['pnl_usd']:+9.2f} $")
    print(json.dumps(res.stats(), indent=2))
    if a.out:
        res.to_csv(a.out)
        print(f"trades written to {a.out}", file=sys.stderr)


def cmd_sample(a) -> None:
    from .data import save_csv, synthetic_days

    bars = list(synthetic_days(a.days, seed=a.seed))
    save_csv(bars, a.out)
    print(f"wrote {len(bars)} synthetic bars to {a.out}")


def cmd_download(a) -> None:
    from .data import download_yfinance, save_csv

    bars = download_yfinance(a.symbol, a.period)
    save_csv(bars, a.out)
    print(f"wrote {len(bars)} bars to {a.out}")


def cmd_live(a) -> None:
    from .broker.ib import IBRunner

    IBRunner(_cfg(a.config), host=a.host, port=a.port, client_id=a.client_id, dry_run=a.dry_run,
             allow_live=a.allow_live, trade_log=a.trade_log).run()


def main(argv=None) -> None:
    p = argparse.ArgumentParser(prog="ictbot", description="MNQ ICT liquidity-sweep bot")
    p.add_argument("-v", "--verbose", action="count", default=0)
    sub = p.add_subparsers(dest="cmd", required=True)

    b = sub.add_parser("backtest", help="backtest on a CSV of 1-minute bars")
    b.add_argument("--csv", required=True)
    b.add_argument("--tz", default="America/New_York", help="timezone of naive timestamps in the CSV")
    b.add_argument("--config")
    b.add_argument("--out", help="write trades to this CSV")
    b.add_argument("--slippage-ticks", type=int, default=1)
    b.add_argument("--commission", type=float, default=0.62, help="$ per contract per side")
    b.set_defaults(func=cmd_backtest)

    s = sub.add_parser("sample", help="generate random-walk sample data (for smoke testing only)")
    s.add_argument("--days", type=int, default=60)
    s.add_argument("--seed", type=int, default=7)
    s.add_argument("--out", default="data/sample_mnq_1m.csv")
    s.set_defaults(func=cmd_sample)

    d = sub.add_parser("download", help="download recent 1m bars from Yahoo (needs yfinance)")
    d.add_argument("--symbol", default="MNQ=F")
    d.add_argument("--period", default="7d")
    d.add_argument("--out", default="data/mnq_1m.csv")
    d.set_defaults(func=cmd_download)

    lv = sub.add_parser("live", help="trade through Interactive Brokers TWS / Gateway")
    lv.add_argument("--config")
    lv.add_argument("--host", default="127.0.0.1")
    lv.add_argument("--port", type=int, default=7497, help="7497 = TWS paper, 4002 = Gateway paper")
    lv.add_argument("--client-id", type=int, default=17)
    lv.add_argument("--dry-run", action="store_true", help="log signals only, send no orders")
    lv.add_argument("--allow-live", action="store_true", help="required to use a live-money port")
    lv.add_argument("--trade-log", default="live_trades.csv")
    lv.set_defaults(func=cmd_live)

    a = p.parse_args(argv)
    level = logging.WARNING if a.verbose == 0 and a.cmd == "backtest" else logging.INFO
    if a.verbose >= 1 and a.cmd == "backtest":
        level = logging.INFO
    if a.verbose >= 2:
        level = logging.DEBUG
    logging.basicConfig(level=level, format="%(asctime)s %(levelname)s %(name)s: %(message)s")
    a.func(a)


if __name__ == "__main__":  # pragma: no cover
    main()
