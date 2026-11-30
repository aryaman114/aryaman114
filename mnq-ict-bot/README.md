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

## The strategy

All times are **New York time (ET)**. **1 contract** per trade, set separately for each
setup (Setup A: `quantity`, Setup B: `setup_b.quantity`, Setup C: `setup_c.quantity`, all 1).
Maximum **3 trades per day** (one per setup). Every position is **closed at 11:59**
(`flatten_time` for Setups A and B, `setup_c.flatten_time` for Setup C).

**Entry zone rule (Setups A and B, both directions; Setup C is described below):**
- **Swing** = a 1m candle with **2 candles before and 2 after** that don't exceed it.
- Look at the FVGs **between the swing high/low (the sweep) and the MSS candle**. Mark
  only the **first** and the **last** of them. The entry uses the **last** one, nearest
  the MSS (settable to the first).
- **FVG entry = midpoint (50%)** of the gap.
- **Breaker block:** for a buy, the bullish breaker is the **up-close candle at the swing
  high that the MSS broke** (if the swing candle itself closed down, the nearest up-close
  candle before it). For a sell (mirror image), it's the **down-close candle at the swing
  low that the MSS broke**. Candles of the **same type** directly before it and directly
  after it (until the drop / rally into the sweep starts) join the breaker. A doji or an
  opposite candle ends the run. The zone is **wick to wick**: from the highest high to the
  lowest low of those candles.
  - **Buy:** if the breaker's **50%** is **below the FVG** (price reaches the FVG first,
    then the breaker), **enter at the breaker's 50%**.
  - **Sell:** if the breaker's **50%** is **above the FVG**, enter at the breaker's 50%.
  - Otherwise, or if a candle has body-closed through the breaker, the FVG midpoint is
    used as usual.
- **If no FVG is present, use the IFVG.** **IFVG entry = its starting point**, the edge
  price reaches first on the retracement.
- The order is sent and can fill **only inside the entry window**: **10:00–10:30** for A,
  **9:45–10:20** for B. B orders are only sent once the 9am candle has **closed inside**
  the 8am range, which is known at 10:00, so B trades in practice happen 10:00–10:20.

### Setup A: 7:00–10:00 range, 5-minute sweep

**🟢 Buy setup (A)**
- Mark the **7:00–10:00 range** (high and low).
- **5m sweep, 10:00–10:20:** a 5m candle trades **below the range low**, and its body
  **closes back inside** the range. That's the sell-side liquidity sweep.
- **1m MSS:** a 1m candle **body-closes above** the last swing high (a wick through it is
  not enough).
- **Entry zone (1m):** the last bullish FVG between the swing low and the MSS candle.
  If there is none, an IFVG: a bearish FVG that price has body-closed above.
- **Entry:** buy limit at the **FVG midpoint**. If the **breaker block is below the FVG**,
  the limit goes at the **midpoint of the breaker's upper wick** instead. With no FVG, the limit
  goes at the **IFVG starting point**. The order waits for the retracement and works only
  **10:00–10:30**.
- **New FVG / IFVG:** if the entry isn't reached and price keeps rising and prints a
  **new FVG** above the current entry, the order moves to the **new FVG's midpoint**. If
  instead an **IFVG** forms there, the order moves to the **IFVG's starting point**. The
  newest zone wins. The target moves
  to the new entry + 130, and the stop stays at the swing low (max X points). This
  repeats for each new FVG while the order is unfilled.
- **Stop loss:** the sweep swing low, at most **X points** from the entry (default
  **130**). FVG/breaker entries and IFVG entries each have their own X setting.
- **Target:** **entry + 130 points** (setting, default 130).
- **Exit:** only at the target, the stop, or **11:59**. The stop and target never move.

**🔴 Sell setup (A)**
- Mark the **7:00–10:00 range** (high and low).
- **5m sweep, 10:00–10:20:** a 5m candle trades **above the range high**, and its body
  **closes back inside** the range. That's the buy-side liquidity sweep.
- **1m MSS:** a 1m candle **body-closes below** the last swing low.
- **Entry zone (1m):** the last bearish FVG between the swing high and the MSS candle.
  If there is none, an IFVG: a bullish FVG that price has body-closed below.
- **Entry:** sell limit at the **FVG midpoint**. If the **breaker block is above the FVG**,
  the limit goes at the **midpoint of the breaker's lower wick** instead. With no FVG, the limit
  goes at the **IFVG starting point**. The order works only **10:00–10:30**.
- **New FVG / IFVG:** if the entry isn't reached and price keeps falling and prints a
  **new FVG** below the current entry, the order moves to the **new FVG's midpoint**. A new
  **IFVG** there moves it to the **IFVG's starting point**. The target moves
  to the new entry − 130, and the stop stays at the swing high (max X points).
- **Stop loss:** the sweep swing high, at most **X points** from the entry (default
  **130**). FVG/breaker entries and IFVG entries each have their own X setting.
- **Target:** **entry − 130 points** (setting, default 130).
- **Exit:** only at the target, the stop, or **11:59**. The stop and target never move.

### Setup B: 8am hourly candle range, 9am hourly candle sweep

**🟢 Buy setup (B)**
- Mark the **8:00 1h candle** high and low as the range.
- **Sweep:** the **9:00 1h candle** trades **below the 8am low** and comes back inside
  the 8am range.
- **1m MSS at or after 9:30:** a body close **above** the last swing high, and the close
  is inside the 8am range.
- **Entry zone (1m):** the last bullish FVG between the swing low and the MSS candle,
  else an IFVG.
- **Entry:** buy limit at the **FVG midpoint**, or at the **breaker's wick midpoint** if
  the breaker is below the FVG, or at the **IFVG starting point** if there's no FVG. The order
  works only **9:45–10:20**, and only once the **9am candle has closed inside the 8am
  range** (so from 10:00). If the 9am candle closes outside, there's **no trade**.
- **Stop loss:** the **9am candle low**, at most **130 points** from the entry. If it's
  further, the setup is **ignored** (no trade). If the order goes in before
  10:00, the 9am candle's low so far is used.
- **Target:** the **8am candle high**. If the entry is already at or above it, the trade
  is skipped.
- **Exit:** only at the target, the stop, or **11:59**. The stop and target never move.

**🔴 Sell setup (B)**
- Mark the **8:00 1h candle** high and low as the range.
- **Sweep:** the **9:00 1h candle** trades **above the 8am high** and comes back inside
  the 8am range.
- **1m MSS at or after 9:30:** a body close **below** the last swing low, and the close
  is inside the 8am range.
- **Entry zone (1m):** the last bearish FVG between the swing high and the MSS candle,
  else an IFVG.
- **Entry:** sell limit at the **FVG midpoint**, or at the **breaker's wick midpoint** if
  the breaker is above the FVG, or at the **IFVG starting point** if there's no FVG. The order
  works only **9:45–10:20**, and only once the **9am candle has closed inside the 8am
  range** (so from 10:00). If the 9am candle closes outside, there's **no trade**.
- **Stop loss:** the **9am candle high**, at most **130 points** from the entry. If it's
  further, the setup is **ignored** (no trade). If the order goes in before
  10:00, the 9am candle's high so far is used.
- **Target:** the **8am candle low**. If the entry is already at or below it, the trade
  is skipped.
- **Exit:** only at the target, the stop, or **11:59**. The stop and target never move.

### Setup C: 10:00–12:00 range, reversal from the range high and low
The range is built live from 10:00: the range high and low are the highest high and the
lowest low since 10:00. The range high (or low) plays the part of the sweep in Setup A.

**Sell setup (from the range high)**
- **1m MSS:** after the range high, a 1m candle **body-closes below** the last swing low
  (2 candles before and 2 after) that formed before the high.
- **Entry zone:** the same rule as Setups A and B. Look at the FVGs between that swing and
  the MSS candle, and enter at the **midpoint of the last one**, which is normally the FVG
  the MSS candle makes. If the breaker block's 50% is above that FVG, enter there. If there's
  no FVG, enter at the IFVG starting point.
- **Stop:** the **range high**, capped at **130 points** (`setup_c.max_stop_points`).
- **Target:** entry − **130 points** (`setup_c.target_points`).

**Buy setup (from the range low)**, the mirror image:
- **1m MSS:** after the range low, a 1m candle **body-closes above** the last swing high
  that formed before the low.
- **Entry:** the last FVG midpoint between the swing and the MSS candle (breaker / IFVG
  rules as above).
- **Stop:** the **range low**, capped at 130 points. **Target:** entry + 130 points.

**Both sides**
- If price makes a **new range high** (low) before the order goes in, the zone is dropped and
  a new MSS is needed. No MSS, no trade.
- Orders are placed only **10:00–11:00**. An open trade is closed at **11:59**.
- One Setup C trade per day. Only one order is working at a time across all setups, so
  if both sides have a zone, the one found first is placed first.

### Rules for all setups
- Only one order or position is open at a time.
- An order that hasn't filled is cancelled when its entry window ends, when price reaches
  the target first, or at 11:59.
- After a setup has traded once, it is finished for the day.
- **The 130-point target and the X-point stop cap (130) apply to Setup A** (Setup C has its
  own 130 / 130 settings). Setup B uses the
  hourly candles (`setup_b.stop_target_from_candles = true`; set it to false to use the
  Setup A points rules for B as well). A Setup B stop more than
  `setup_b.max_stop_points` (130) from the entry means the setup is skipped. The stop is
  not capped.
- **The stop and target are fixed** for the whole trade. There's no trailing stop, no
  breakeven and no early exit. A trade ends at the target, the stop, or 11:59.

### Places where I had to interpret your rules (all configurable)
- **The 9am candle closes at 10:00, but the Setup B window starts at 9:45.** No B trade is
  taken unless the 9am candle closed inside the 8am range, so B orders are only sent from
  10:00, once that close is known (`setup_b.wait_for_hourly_close`). The MSS candle must
  also close back inside the 8am range. Settings: `require_mss_close_inside_range`,
  `require_hourly_close_inside`, `wait_for_hourly_close`.
- **Setup A "new FVG":** an FVG only replaces the entry if it formed after the current
  zone was chosen and its midpoint is further along than the current entry (lower for a
  sell, higher for a buy). Price has moved on, so it's the midpoint price reaches first
  on a retracement. Setting: `setup_a.follow_new_fvg`.
- **IFVG when the FVG midpoint isn't reached (Setup A):** an IFVG counts as a new zone
  when it was inverted after the current entry was set and its starting point is further
  along than the current entry. The same distance limits apply. Setting:
  `setup_a.follow_new_ifvg`; in NinjaTrader, "Move entry to a new IFVG".
- **IFVG stop (Setup A):** when the entry is an IFVG (first choice, or after the order
  moved to a new IFVG), the stop is still the sweep high/low, but capped at
  `ifvg_max_stop_points` (X, default 130). FVG and breaker entries use
  `max_stop_points` (X, default 130). In NinjaTrader: "Max stop (points) - Setup A FVG /
  breaker" and "Max stop (points) - Setup A IFVG entries".
- **Distance between the first and second FVG (Setup A):**
  `setup_a.new_fvg_min_distance` / `new_fvg_max_distance` (points, both 0 = off) limit
  how far the new FVG midpoint may be from the current entry. The order only moves when
  min ≤ distance ≤ max (max 0 = no limit). A third FVG is measured from the second
  entry. In NinjaTrader: "New FVG min / max distance (points)" under *1. Setup A*.
- **A structure break before 9:30 (Setup B)** does not count. The bot waits for a new
  break at or after 9:30. A new sweep extreme resets the reference swing.
- **Which FVG to enter from**: of the first and last FVG in the swing-to-MSS leg, the bot
  enters from the **last** one (`fvg_pick = "last"`). Set `"first"` to use the one nearest
  the swing. FVGs that price has already closed through are skipped.
- **The FVG made by the MSS candle counts**: when the MSS candle is the middle candle of
  the gap, that gap is part of the leg. Its third candle is the one right after the MSS.
- **Breaker candle**: the bot starts at the swing the MSS broke and searches back, up to
  `breaker_lookback_bars = 5` candles, for the first up-close candle (buy) or down-close
  candle (sell). It then adds every consecutive candle of the same type before and after
  it. The zone is wick to wick. "Below the FVG" means the breaker's entry (its 50%) is at or
  below the FVG's bottom (mirror image for sells). Set `breaker_entry = "edge"` to enter
  at the first touch (the breaker's high for buys, its low for sells) instead, or
  `use_breaker = false` to turn breakers off.
- **IFVG "starting point"**: the edge price reaches first when it retraces (the bottom
  for sells, the top for buys). Set `ifvg_entry = "ce"` for its midpoint, and
  `fvg_entry = "edge"` to enter FVGs at the edge instead of the midpoint.
- If price reaches the target before the retracement fills the order, the order
  is cancelled.

All rules are fields in [`config.example.toml`](config.example.toml).

---

## NinjaTrader 8 strategy

[`ninjatrader/MNQICTLiquiditySweep.cs`](ninjatrader/MNQICTLiquiditySweep.cs) is the same
bot as a single NinjaTrader 8 strategy file. It has the same rules, the same defaults and
the same trades, and it draws the setups on the chart.

**Install**
1. Copy `MNQICTLiquiditySweep.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. NinjaTrader → *New* → *NinjaScript Editor* → press **F5** to compile.
   - Only this one file goes into the folder. Don't copy `ninjatrader/test/`, which
     contains test stand-ins for NinjaTrader's own classes.
   - Delete any older or duplicate copies first, such as
     `MNQICTLiquiditySweep (1).cs` from a repeated download. Two copies of the same
     strategy stop *every* NinjaScript file from compiling ("already contains a
     definition for ...").
3. Open a **1-minute MNQ** chart with *Trading hours* = **CME US Index Futures ETH** (the
   7:00 range needs pre-market bars). Add the strategy **MNQICTLiquiditySweep**, choose
   your account (start with **Sim101**) and enable it.

**How it trades**
- It sends a limit entry with a stop loss and a profit target attached
  (`SetStopLoss` / `SetProfitTarget`), so the stop and target are working orders at the
  broker.
- At 11:59 any open position is closed at market, and NinjaTrader cancels the stop and
  target.
- All rule times are New York time. The strategy converts from your NinjaTrader time
  zone, so it works wherever your PC is set.
- Every setting (times, target, stop cap, FVG/IFVG/breaker entry modes, swing size,
  max trades, colours) is in the strategy's property grid.
- The **Strategy Analyzer** can backtest it on historical MNQ data. *Fill limit orders on
  touch* is on, to match the Python backtester.
- Events (sweep, MSS, zone, order, fill, exit) print to *New → Output*.
- **Colour opacity:** lines and box borders are drawn at **30%** opacity ("Colour opacity
  (%)" under *4. Display*). Box fills stay lighter, and price labels stay fully visible.
  TradingView has the same setting.

**Tested against the Python bot:** `ninjatrader/test/` compiles the strategy with C# 5
rules against stand-ins for NinjaTrader's classes and runs it bar-by-bar on the same data
as the Python backtester. `compare.py` checks every test scenario, their mirror images
and the synthetic runs with different settings. All 65 cases
produce identical trades: entry, stop, target, exit
time, exit price and reason.

```bash
cd ninjatrader/test
mcs -langversion:5 -r:System.Xml.dll -out:harness.exe NtStubs.cs Harness.cs ../MNQICTLiquiditySweep.cs
python compare.py harness.exe
```

## TradingView chart indicator

[`tradingview/ict_sweep_ab.pine`](tradingview/ict_sweep_ab.pine) draws the same logic
on your chart. It uses the bot's rules and the same fill model.

**Install:** TradingView → *Pine Editor* → paste the file → *Save* → *Add to chart*. Use a
**1-minute** MNQ or NQ chart.

What it draws:
| Mark | What it shows |
|---|---|
| **Range box A** | 7:00–10:00 high and low, with prices |
| **Range box B** | 8am hourly candle high and low |
| **Range box C** | 10:00–12:00 high and low, growing live (green) |
| **Sweep** | an orange tag at the sweep high or low (Setup C: `C range high` / `C range low`) |
| **MSS** | a dashed line at the swing level that was broken, from the swing to the MSS candle |
| **FVG / IFVG / breaker** | the entry FVG (teal), the other end of the leg (first or last FVG, dotted grey), the IFVG (yellow), or the breaker block (orange; the FVG it beat turns dotted grey). Each box is labelled, e.g. `A last FVG  entry 50% 20029` or `A breaker  entry 50% 20029`; Setup C zones read `C last FVG  entry 50% 20016` |
| **Entry / SL / TP** | three lines with price labels (`SELL LIMIT 20020`, `SL 20070 (−50)`, `TP 19899 (+130)`), plus red and green risk/reward shading after the fill |
| **Exit** | a result label: `TP +130`, `SL −50`, or `11:59 exit +4.75` |
| **Stats table** | trades, win rate, net points and $, today's trade count |

**Changing the drawings and rules:** open the indicator's *Settings* (gear icon).
- **Range boxes A and B:** show or hide; fill and border colour; border width and style
  (solid/dashed/dotted); extend the box to range end, sweep end, entry-window end or
  the flatten time; label text; high/low prices; 50% line. The **range times** can also be edited.
- **Sweep and MSS:** show or hide, colour, line style and width.
- **FVG/IFVG/breaker zone:** show or hide, entry-FVG / other-FVG / IFVG / breaker
  colours, show or hide the second (first/last) FVG, label.
- **Entry/SL/TP:** show or hide, colours for each line, width, style, risk/reward shading
  and its transparency, price labels and size, keep or remove unfilled orders, hide setups
  that never traded, stats table position.
- **Setup B:** "SL / TP from the hourly candles" on/off, and "Max stop (points)", 130 by
  default: a wider 9am-candle stop means the setup is ignored.
- **Contracts:** one setting per setup. In NinjaTrader these are "Contracts - Setup A"
  under *3. Trade rules* and "Contracts" under *2. Setup B*, both 1.
- **Trade rules:** target points and max stop (Setup A), stop buffer, which FVG to enter (last/first),
  FVG entry (midpoint/edge), IFVG entry (starting point/midpoint), breaker on/off and
  how far back to search for it,
  swing strength, flatten time, max
  trades, and every session window.

**Alerts:** *Create alert* → condition *ICT Sweep A/B* → *Any alert() function call*. You
get a message when a limit order is placed, filled and closed.

Keep the TradingView settings equal to the bot's `config.toml` so the chart shows what
the bot trades.

## Installation

```bash
cd mnq-ict-bot
python -m venv .venv && source .venv/bin/activate     # Windows: .venv\Scripts\activate
pip install -e ".[live,dev]"        # live = Interactive Brokers, dev = tests
pytest                               # 23 tests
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
- For the 11:59 exit, it first cancels the TP and SL, waits for the cancel
  confirmation, then sends a market order. This order prevents a double fill that would
  leave you in a reversed position.
- A wall-clock watchdog flattens at 11:59 even if bar data stops arriving.
- Logs every trade to `live_trades.csv` and exits after the session.

To run it every weekday, schedule `python -m ictbot live --port 4002` around 6:55 ET with
cron (Linux/macOS) or Task Scheduler (Windows), with IB Gateway running.

## Project layout

```
ictbot/
  config.py      all strategy parameters (+ TOML loading)
  models.py      Bar, Side, order actions, Trade
  structure.py   swings, FVG, IFVG detection, zone selection
  strategy.py    setup A/B/C state machines, risk & trade management
  backtest.py    bar-by-bar simulator + statistics
  data.py        CSV loader, Yahoo download, synthetic data
  broker/ib.py   Interactive Brokers live runner
  cli.py         command line
ninjatrader/
  MNQICTLiquiditySweep.cs   NinjaTrader 8 strategy (same rules, draws on the chart)
  test/                     compiles + runs it against the Python bot for identical trades
tradingview/
  ict_sweep_ab.pine   chart indicator (range boxes, sweep, MSS, FVG/IFVG, entry/SL/TP)
tests/           hand-built price paths for each rule + broker routing tests
```
