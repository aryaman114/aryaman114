# CRT Strategy (4H) for TradingView (Pine Script v6) — XAUUSD (Gold)

This is the TradingView version of the **4H Candle Range Theory** strategy, tuned for **XAUUSD (gold)**. It uses the same rules as the NinjaTrader version in [`../CRT-NinjaTrader`](../CRT-NinjaTrader).

* **Point = 1.00 of price.**
* **Size is in lots:** 1 lot = **100 oz** on spot / CFD gold (e.g. `OANDA:XAUUSD`), in **0.01 lot** steps. On gold futures (GC, MGC), 1 lot = 1 contract.

File: [`CrtStrategy.pine`](CrtStrategy.pine)

## Rules

1. **Range candle:** the 4H candle that starts at your time box (hour, minute, **AM/PM**, time zone). Wicks are included.
2. **Sweep candle:** the next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL** (target range low), **low swept → BUY** (target range high). No sweep → no trade.
3. **MSS:** the first 3-candle swing to the **left of the sweep point**. A candle **closing beyond** it = MSS.
4. **Entry** (during the 4H candle after the sweep):
   * **Breaker block** (the run of consecutive opposite-colour candles at the broken swing):
     * **≤ 6 points** → limit at the **middle of the wick** price touches first (the lower wick for sells, the upper wick for buys).
     * bigger → at its **0.5 level**.
   * **First FVG** of the sweep → MSS move (premium half for sells, discount half for buys):
     * **≤ 4 points** → limit **at the touch** (FVG bottom for sells, top for buys).
     * bigger → **just before its midpoint** (15% of the FVG height).
   * **Both present → the lots are split between them.** Both zones are drawn with a dashed **0.5 middle line** and a price label.
5. **Stop loss:** the sweep candle high (sells) / low (buys).
6. **Size:** **Risk per trade ($)** ÷ risk per 0.01 lot, rounded down, capped by **Max lots**. For example, $300 risk with an 8-point stop gives 300 ÷ 8 = 37 oz = 0.37 lot.
7. **Exits:**
   * Half of the lots (setting) take profit at **50% of the range**. The rest run to the **opposite end**.
   * At 50%, the stops move to **breakeven** and unfilled limits are cancelled.

## Add it to TradingView

1. Open **XAUUSD** (for example `OANDA:XAUUSD`) on **5 minute** (or 15 minute) bars.
2. Open **Pine Editor**, delete everything, and paste the whole of `CrtStrategy.pine`. Then click **Save** and **Add to chart**.
3. In **Settings → Properties**, set your commission or spread cost. On a paid plan, turn on **Bar Magnifier**.
4. **Strategy Tester** shows the trades. The Pine Editor's **⋯ → Pine Logs** panel shows every decision: the entry rule used (`FVG touch`, `Breaker wick 0.5`, ...), the lots and the risk.
5. To set alerts, create an alert on the strategy and choose **"alert() function calls only"** (or **"Order fills and alert() function calls"**).

> TradingView does not send strategy orders to a broker by itself. To automate, forward the alerts by webhook to a broker bridge, or run the NinjaTrader version.

## Settings

| Group | Setting | Default |
|---|---|---|
| CRT Range | Time box time zone / Range start / Only the time-box candle | America/New_York / 2:00 AM / On |
| LTF Entry | Swing strength | 1 (3-candle swing) |
| | Entry model | Breaker + FVG (also Breaker only / FVG only) |
| | Min FVG size (points) | 0.2 |
| | **FVG touch entry: max FVG size (points)** | **4** |
| | Bigger FVG: entry before midpoint (% of FVG) | 15 |
| | **Breaker wick entry: max breaker size (points)** | **6** |
| | Stop buffer (points) | 0 |
| Risk & Position Size | Position size | Risk per trade ($) (or Fixed 1/2-lot rules) |
| | Risk per trade ($) | 300 |
| | Units per lot / Lot step / Max lots | 100 / 0.01 / 1 |
| | Lots booked at 50% (%) | 50 |
| | Breakeven offset (points) / Cancel if 50% hit before fill / Allowed direction | 0 / On / Both |
| Session / Display | Flatten before weekend (Fri 4:45 PM New York) | On |
| | CRT range box / Sweep candle box (line + fill) | Blue / Orange |
| Breaker / FVG / MSS drawing | Breaker block / FVG (line + fill), 0.5 middle lines | Purple / Teal, On |
| | MSS line colour + width, MSS text + size | Pink, 2, "MSS", small |

## Differences from the NinjaTrader version

| | NinjaTrader | TradingView |
|---|---|---|
| 4H candles and trade management | Built from a 1 minute series | Built from your chart bars (5 or 15 min) |
| "Price reached 50%" breakeven check | Every 1 minute | At each chart bar close |
| Fills in backtests | NinjaTrader fill engine on 1 minute bars | TradingView's broker emulator (Bar Magnifier improves this) |

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
