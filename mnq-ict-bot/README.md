# MNQ ICT Liquidity-Sweep Bot

Automated trading bot for **Micro E-mini Nasdaq-100 futures (MNQ)** built on an ICT
liquidity-sweep model. It trades both buy and sell setups. It includes:

- a **strategy engine** that turns each rule into code (`ictbot/strategy.py`, `ictbot/structure.py`)
- a **backtester** on 1-minute data with a conservative fill model (`ictbot/backtest.py`)
- a **live/paper connector for Interactive Brokers** (TWS or IB Gateway) that sends native
  bracket orders (`ictbot/broker/ib.py`)

The backtester and the live runner use the same strategy object, so a backtest runs the
exact logic that trades live.

> ⚠️ Futures trading carries a risk of loss. Run this on an IB **paper** account for several
> weeks and compare its trades with your own chart reading before you risk real money.

---

## The strategy as coded

All times are **New York time (ET)**. Each setup tracks long and short independently.

### Setup A: 7:00–10:00 range, 5-minute sweep
1. **Range**: the high and low of all bars from 7:00 to 10:00.
2. **Sweep (5m)**: a 5-minute candle starting at 10:00, 10:05, 10:10 or 10:15 trades
   *above the range high* (sell setup) or *below the range low* (buy setup) and
   **closes back inside** the range.
3. **MSS (1m)**: a 1-minute candle **body-closes** through the last swing low (for sells)
   or swing high (for buys) that formed before the sweep extreme. A wick through the swing
   does not count.
4. **Zone (1m)**: a **FVG** left by the displacement. If there is none, an **IFVG**
   (an opposite FVG that price body-closed through).
5. **Entry**: limit order at the zone, which waits for the retracement. The fill must
   happen **10:00–10:30**.

### Setup B: 8am hourly candle range, 9am hourly candle sweep
1. **Range**: the high and low of the 8:00–9:00 hourly candle.
2. **Sweep**: the 9am hourly candle trades beyond the 8am high or low.
3. **MSS (1m)** at **9:30 or later**, with a body close back inside the 8am range.
4. **Zone**: FVG, else IFVG, as in Setup A.
5. **Entry**: limit order at the zone. The fill must happen **9:45–10:10**.

### Trade management (both setups)
| Rule | Implementation |
|---|---|
| Lot size | 1 contract (`quantity`) |
| Target | **100 points** from entry (take-profit limit) |
| Stop loss | the swing high/low = the sweep extreme. **Capped at 100 points** if the swing is further away |
| Early exit | in a trade, an opposite **1m MSS** (a body close through a swing formed after entry) **exits at market** before the target |
| Time exit | **all positions closed at 11:30**, and unfilled orders cancelled |
| Max trades | **2 per day** (and at most 1 per setup) |
| One at a time | only one order or position is open at any moment |

### Places where I had to interpret your rules (all configurable)
- **The 9am candle closes at 10:00, but Setup B entries start at 9:45.** The bot therefore
  requires the MSS candle to close back inside the 8am range. At 10:00, if the 9am candle
  closed *outside* the 8am range, it cancels any B setup that has not filled yet.
  Settings: `require_mss_close_inside_range`, `require_hourly_close_inside`.
- **A structure break before 9:30 (Setup B)** does not count. The bot waits for a new
  break at or after 9:30. A new sweep extreme resets the reference swing.
- **Swing = 5-bar fractal** on 1m (`swing_strength = 2`: 2 bars on each side). Set it to 1
  for a more sensitive 3-bar swing.
- **Entry price**: the first touch of the gap (`entry_mode = "edge"`). Set `"ce"` to enter
  at the 50% level of the FVG instead.
- **Zone choice**: the newest valid FVG wins. An IFVG is used only when no FVG exists
  (`zone_priority = "fvg_first"`).
- **Setup A failed sweep**: if a later 5m candle closes back outside the range on the
  swept side before entry, the setup is dropped.
- If price reaches the 100-point target before the retracement fills the order, the order
  is cancelled.

All rules are fields in [`config.example.toml`](config.example.toml).

---

## Installation

```bash
cd mnq-ict-bot
python -m venv .venv && source .venv/bin/activate     # Windows: .venv\Scripts\activate
pip install -e ".[live,dev]"        # live = Interactive Brokers, dev = tests
pytest                               # 22 tests
```

## Backtesting

You need **1-minute MNQ (or NQ) bars**, e.g. exported from TradingView, NinjaTrader,
FirstRate Data, Databento or IB. The CSV needs a timestamp column (the bar's **open** time)
plus `open, high, low, close` and optionally `volume`:

```csv
timestamp,open,high,low,close,volume
2026-11-02 07:00:00,20412.25,20415.00,20410.50,20414.75,812
```

```bash
# naive timestamps are read in --tz (default New York); offsets like -05:00 are honoured
python -m ictbot backtest --csv data/mnq_1m.csv --tz America/New_York --out trades.csv
python -m ictbot backtest --csv data/mnq_1m.csv --config config.toml -v   # -v prints every sweep/MSS/FVG
```

The output lists every trade (setup, side, entry, SL, TP, exit reason, P&L) and a summary
(win rate, net $, profit factor, max drawdown, results per setup).

Fill model: orders start working on the next bar after the signal. Limit orders fill on
touch. If a bar touches both stop and target, the stop is assumed hit first. The target
is not counted on the fill bar. Stops and market exits pay 1 tick of slippage, and
commission is $0.62 per side. All of this can be changed on the command line.

Other data helpers:
```bash
python -m ictbot download --out data/mnq_1m.csv     # last ~7 days from Yahoo (pip install yfinance)
python -m ictbot sample --days 120 --out data/sample.csv   # random-walk data, for smoke tests only
```

## Live / paper trading with Interactive Brokers

1. Open TWS or IB Gateway and log into your **paper** account. You need CME futures
   market-data permissions.
2. In *Global Configuration → API → Settings*: enable "ActiveX and Socket Clients" and
   untick "Read-Only API".
3. Start the bot **before 7:00 ET** (it can catch up on today's bars if started later):

```bash
python -m ictbot live --port 7497 --dry-run    # signals only, no orders
python -m ictbot live --port 7497              # paper trading (TWS paper port)
python -m ictbot live --port 4002              # IB Gateway paper port
python -m ictbot live --port 7496 --allow-live # live money - only after paper testing
```

What the live runner does:
- Picks the front-month MNQ contract. It refuses to start if the account already holds MNQ.
- Replays today's 1m history to rebuild the 7–10 and 8am ranges, then trades on each new bar.
- Sends each entry as an **IB bracket order** (limit entry + TP limit + SL stop). The
  exchange holds your stop and target even if the bot or your PC crashes.
- For an opposite-MSS or 11:30 exit, it first cancels the TP and SL, waits for the cancel
  confirmation, then sends a market order. This order prevents a double fill that would
  leave you in a reversed position.
- A wall-clock watchdog flattens at 11:30 even if bar data stops arriving.
- Logs every trade to `live_trades.csv` and exits after the session.

To run it every weekday, schedule `python -m ictbot live --port 4002` around 6:55 ET with
cron (Linux/macOS) or Task Scheduler (Windows), with IB Gateway running.

## Project layout

```
ictbot/
  config.py      all strategy parameters (+ TOML loading)
  models.py      Bar, Side, order actions, Trade
  structure.py   swings, FVG, IFVG detection, zone selection
  strategy.py    setup A/B state machines, risk & trade management
  backtest.py    bar-by-bar simulator + statistics
  data.py        CSV loader, Yahoo download, synthetic data
  broker/ib.py   Interactive Brokers live runner
  cli.py         command line
tests/           hand-built price paths for each rule + broker routing tests
```
