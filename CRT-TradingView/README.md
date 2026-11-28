# CRT Strategy (4H) for TradingView (Pine Script v6) — XAUUSD (Gold)

This is the TradingView version of the **4H Candle Range Theory** strategy, tuned for **XAUUSD (gold)**. It uses the same rules as the NinjaTrader version in [`../CRT-NinjaTrader`](../CRT-NinjaTrader).

* **Point = 1.00 of price.**
* **CFD and futures:** the setting **Instrument type** (Auto / CFD (lots) / Futures (contracts)) picks how the size is counted. Auto uses contracts on futures symbols (`COMEX:GC1!`, `COMEX:MGC1!`) and lots on everything else (`OANDA:XAUUSD` ...).

| | CFD (XAUUSD) | Futures (GC / MGC) |
|---|---|---|
| Size unit | **lots** (1 lot = 100 oz, setting *CFD: units per lot*) | **whole contracts** |
| Smallest size | 0.01 lot (*CFD: lot step*) | 1 contract |
| $ per point | 1.00 lot = $100 (0.01 lot = $1) | GC $100, MGC $10 per contract |
| Upper limit | *CFD: max lots* (1.00) | *Futures: max contracts* (10) |
| $300 risk, 28.75-point stop | 300 ÷ 28.75 = 10 oz → **0.10 lot**: 0.05 at 50%, 0.05 runs | MGC: 300 ÷ 287.50 → **1 contract** (runs to the opposite end, breakeven at 50%) |
| 50% partial | possible from 0.02 lot | needs **2+ contracts** (e.g. MGC with $600 risk) |

The status table shows the size mode and the $ per point, for example `1.00 lot = $100 per point`. Check it once against your broker. If your CFD broker uses a different contract size, change **CFD: units per lot**.

> On a CFD, TradingView's Strategy Tester counts the quantity in **units (oz)**, so `37` means **0.37 lot**. The order comments, logs and alerts show the size in lots, for example `CRT1 0.18 lot 15m Breaker 0.5`.

File: [`CrtStrategy.pine`](CrtStrategy.pine)

## Rules

1. **Range candle:** the 4H candle that starts at your time box (hour, minute, **AM/PM**, time zone). Wicks are included.
2. **Sweep candle:** the next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL** (target range low), **low swept → BUY** (target range high). No sweep → no trade.
3. **MSS**, on the **5 minute and the 15 minute** candles separately: the first 3-candle swing to the **left of the sweep point**. A candle **closing beyond** it = MSS.
4. **Entry** (during the 4H candle after the sweep):
   * **Breaker block** (the run of consecutive opposite-colour candles at the broken swing):
     * **≤ 6 points** → limit at the **middle of the wick** price touches first (the lower wick for sells, the upper wick for buys).
     * bigger → at its **0.5 level**.
   * **First FVG** of the sweep → MSS move (premium half for sells, discount half for buys):
     * **≤ 4 points** → limit **at the touch** (FVG bottom for sells, top for buys).
     * bigger → **just before its midpoint** (15% of the FVG height).
   * **Which one is used** (entry model *Breaker, else FVG*):
     * the **breaker block** if there is one, otherwise the **FVG**;
     * breaker on **both 5m and 15m** → the one with the **smaller stop loss** (entry closest to the stop). The same applies to the FVG.
   * The 15m MSS often confirms after the 5m one. If a better zone appears while the limit is **not filled yet**, the order is **moved** there and resized. Examples: a 15m breaker with a smaller stop, or a breaker when the order sits on an FVG.
   * All zones are drawn per timeframe (`BB 5m`, `BB 15m`, `FVG 5m` ...), each with a **0.5 middle line** and a price label.
5. **Stop loss:** the sweep candle high (sells) / low (buys).
6. **Size:** **Risk per trade ($)** ÷ risk of the smallest size (0.01 lot on a CFD, 1 contract on futures), rounded down. The result is capped by **CFD: max lots** or **Futures: max contracts**. For example, on a CFD, $300 risk with an 8-point stop gives 300 ÷ 8 = 37 oz = 0.37 lot.
7. **Exits:**
   * Half of the lots (setting) take profit at **50% of the range**. The rest run to the **opposite end**.
   * At 50%, the stops move to **breakeven** and unfilled limits are cancelled.

## Add it to TradingView

1. Open **XAUUSD** (for example `OANDA:XAUUSD`) on **5 minute** bars. The script builds the 15 minute candles from them. On a 15 minute chart, only the 15m timeframe can be used.
2. Open **Pine Editor**, delete everything, and paste the whole of `CrtStrategy.pine`. Then click **Save** and **Add to chart**.
3. In **Settings → Properties**, set your commission or spread cost. On a paid plan, turn on **Bar Magnifier**.
4. **Strategy Tester** shows the trades. The Pine Editor's **⋯ → Pine Logs** panel shows every decision: the timeframe and entry rule used (`15m Breaker 0.5`, `5m FVG touch`, ...), order moves, the lots and the risk.
5. To set alerts, create an alert on the strategy and choose **"alert() function calls only"** (or **"Order fills and alert() function calls"**).

> TradingView does not send strategy orders to a broker by itself. To automate, forward the alerts by webhook to a broker bridge, or run the NinjaTrader version.

## Settings

| Group | Setting | Default |
|---|---|---|
| CRT Range | Time box time zone / Range start / Only the time-box candle | America/New_York / 2:00 AM / On |
| LTF Entry | **Lower timeframes** | **5m + 15m** (also 5m only / 15m only) |
| | Swing strength | 1 (3-candle swing) |
| | **Entry model** | **Breaker, else FVG** (also Breaker + FVG (split) / Breaker only / FVG only) |
| | Min FVG size (points) | 0.2 |
| | **FVG touch entry: max FVG size (points)** | **4** |
| | Bigger FVG: entry before midpoint (% of FVG) | 15 |
| | **Breaker wick entry: max breaker size (points)** | **6** |
| | Stop buffer (points) | 0 |
| Risk & Position Size | **Instrument type** | **Auto** (also CFD (lots) / Futures (contracts)) |
| | Position size | Risk per trade ($) (or Fixed 1/2-lot rules) |
| | Risk per trade ($) | 300 |
| | CFD: units per lot / CFD: lot step / CFD: max lots | 100 / 0.01 / 1 |
| | **Futures: max contracts** | **10** |
| | Lots booked at 50% (%) | 50 |
| | Breakeven offset (points) / Cancel if 50% hit before fill / Allowed direction | 0 / On / Both |
| Session / Display | Flatten before weekend (Fri 4:45 PM New York) | On |
| | CRT range box / Sweep candle box (line + fill) | Blue / Orange |
| Breaker / FVG / MSS drawing | Breaker block / FVG (line + fill), 0.5 middle lines | Purple / Teal, On |
| | **Breaker 0.5 line / FVG 0.5 line colour, 0.5 line width + style** | **Purple / Teal, 1, Dashed** (Dotted / Solid) |
| | MSS line colour + width, MSS text + size | Pink, 2, "MSS" (+ timeframe), small |

## Differences from the NinjaTrader version

| | NinjaTrader | TradingView |
|---|---|---|
| 4H, 5m and 15m candles, trade management | Built from a 1 minute series (any chart timeframe) | Built from your 5 minute chart bars |
| Moving an unfilled order to a better level | Cancel + new orders (signal names `CRT3-2_A1` ...) | Same order ids, modified |
| "Price reached 50%" breakeven check | Every 1 minute | At each chart bar close |
| Fills in backtests | NinjaTrader fill engine on 1 minute bars | TradingView's broker emulator (Bar Magnifier improves this) |

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
