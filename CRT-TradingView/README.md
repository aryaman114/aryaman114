# CRT Strategy (4H) for TradingView (Pine Script v6)

This is the TradingView version of the **4H Candle Range Theory** strategy, with the same rules as the NinjaTrader version in [`../CRT-NinjaTrader`](../CRT-NinjaTrader).
It works on **whatever symbol you open**. Tick size and point value come from the symbol.

File: [`CrtStrategy.pine`](CrtStrategy.pine)

## Rules

1. **Range candle:** the 4H candle that starts at your time box (hour, minute, **AM/PM**, time zone). Wicks are included.
2. **Sweep candle:** the next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL** (target range low), **low swept → BUY** (target range high). No sweep → no trade.
3. **MSS:** the first 3-candle swing to the **left of the sweep point** (swing low for sells, swing high for buys). A candle **closing beyond** it = MSS.
4. **Entry** (during the 4H candle after the sweep): limit orders at
   * the **0.5 level of the breaker block**: the run of **consecutive** down-close candles (sells) or up-close candles (buys) at the broken swing, from their highest high to their lowest low, and
   * **just before the midpoint of the first FVG** of the sweep → MSS move (premium half for sells, discount half for buys). The limit is above the midpoint for buys and below it for sells, by 15% of the FVG height by default.

   **If both are present, the contracts are split between them.** Both are drawn with a dashed **0.5 middle line** and a price label.
5. **Stop loss:** the sweep candle high (sells) / low (buys).
6. **Size:** **Risk per trade ($)** ÷ risk per contract (stop distance × point value), rounded down, capped by **Max contracts**. You can also choose the old fixed 1/2-lot rules.
7. **Exits:**
   * **Contracts booked at 50% (%)** (default 50%) of the contracts take profit at **50% of the range**. The rest run to the **opposite end**.
   * When 50% is reached, the open contracts move to **breakeven** and unfilled limits are cancelled.

## Add it to TradingView

1. Open your symbol on **5 minute** (or 15 minute) bars. Keep the full session (not regular hours only).
2. Open **Pine Editor**, delete everything, and paste the whole of `CrtStrategy.pine`. Then click **Save** and **Add to chart**.
   If you had the older "MNQ CRT" script on the chart, remove it.
3. Under **Settings → Properties**, set your **commission**. On a paid plan, turn on **Bar Magnifier** for more accurate fills.
4. **Strategy Tester** shows the trades. The Pine Editor's **⋯ → Pine Logs** panel shows the reason for every decision, including the size calculation.
5. To set alerts, create an alert on the strategy and choose **"alert() function calls only"**. You'll get messages when a CRT is confirmed, limits are placed, and stops move to breakeven. Choose **"Order fills and alert() function calls"** to also get every fill.

> TradingView does not send strategy orders to a broker by itself. To automate, either forward the alerts by webhook to a broker bridge, or run the NinjaTrader version.

## Settings

| Group | Setting | Default |
|---|---|---|
| CRT Range | Time box time zone | America/New_York |
| | Range start (hour : minute AM/PM) | 2:00 AM |
| | Only the time-box candle | On |
| LTF Entry | Swing strength | 1 (3-candle swing) |
| | Entry model | Breaker + FVG (also Breaker only / FVG only) |
| | Min FVG size / Stop buffer | 2 ticks / 0 ticks |
| | FVG entry: before midpoint (% of FVG) | 15 (0 = exactly at the midpoint) |
| Risk & Position Size | Position size | Risk per trade ($) (or Fixed 1/2-lot rules) |
| | Risk per trade ($) | 300 |
| | Max contracts | 10 |
| | Contracts booked at 50% (%) | 50 |
| | Fixed rules: max total risk for 2 lots / max risk per lot | $300 / $215 |
| | Breakeven offset / Cancel if 50% hit before fill / Allowed direction | 0 ticks / On / Both |
| Session / Display | Flatten before weekend (Fri 4:45 PM New York) | On (turn off for markets that trade at the weekend) |
| | CRT range box / Sweep candle box (line + fill) | Blue / Orange |
| Breaker / FVG / MSS drawing | Breaker block / FVG (line + fill) | Purple / Teal |
| | Show 0.5 middle lines | On |
| | MSS line colour + width, MSS text + size | Pink, 2, "MSS", small |

## Differences from the NinjaTrader version

| | NinjaTrader | TradingView |
|---|---|---|
| 4H candles and trade management | Built from a 1 minute series | Built from your chart bars (5 or 15 min) |
| "Price reached 50%" breakeven check | Every 1 minute | At each chart bar close |
| Fills in backtests | NinjaTrader fill engine on 1 minute bars | TradingView's broker emulator (Bar Magnifier improves this) |

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
