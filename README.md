# ICT Sweep → MSS → FVG / Breaker Strategy (XAUUSD · MGC)

TradingView **Pine Script v6** strategy: [`ICT_Sweep_MSS_Strategy.pine`](ICT_Sweep_MSS_Strategy.pine)

## How to load it
1. Open a **5-minute** chart of `XAUUSD` (e.g. OANDA:XAUUSD) or `MGC1!` (COMEX Micro Gold).
2. Pine Editor → paste the file → **Save** → **Add to chart**.
3. The instrument profile is picked automatically: MGC symbols use the MGC settings, all others use the XAUUSD settings. A dashboard (top right) shows the active settings for the symbol on the chart.

## Trade logic (buy and sell)
| Step | Buy | Sell |
|---|---|---|
| 1. Liquidity | SSL (swing low / session low) is swept | BSL (swing high / session high) is swept |
| 2. Reversal + MSS | Candle closes above the last swing high formed before the sweep low | Candle closes below the last swing low formed before the sweep high |
| 3. Confirmation (5m) | Bullish FVG in the MSS leg **and** an Order Block or Breaker Block | Bearish FVG **and** OB or Breaker |
| 4. Breaker | Last **bullish** candle before the sweep low, **inside the current session only**, body to body (a continuation candle is used when bullish candles follow each other) | Last **bearish** candle before the sweep high, same rules |
| 5. Entry (limit) | Top of the breaker body if a breaker exists, otherwise FVG midpoint | Bottom of the breaker body, otherwise FVG midpoint |
| 6. Stop loss | Sweep swing low, **max 15 points** | Sweep swing high, **max 15 points** |
| 7. Target | Entry + 15 points | Entry − 15 points |

* Trades are placed and filled **only in the Asia (20:00–00:00 NY) and New York (07:00–11:00 NY) sessions**; both times can be changed in the settings. An unfilled entry is cancelled on the last bar of its session.
* **1 trade per session, max 2 trades per day** (the day resets at 18:00 NY).
* **Breakeven**: SL moves to entry after +10 points (on/off switch).
* **Risk**: XAUUSD uses *Points* mode (max 150 points). MGC uses *Currency* mode (max 150 USD = 15 pts × 10 USD × 1 contract). A setup whose stop is larger than the maximum risk is skipped.
* **Size**: 1 lot per trade (XAUUSD: 1 lot = 100 oz units, editable; MGC: 1 contract).

## On the chart
* Session boxes for Asia and New York.
* BSL / SSL as **solid lines extended to the right**. A swept line stops at the sweep candle; no X marks are drawn.
* Solid MSS line.
* FVG / OB / BB boxes for the traded setup, drawn inside the session only.
* Entry, TP and SL as lines with the price written next to them (no risk/reward boxes). After the trade the entry text shows the result (TP / SL / BE).

## Point size
By default **1 point = 1.00 price** for both instruments (2650.00 → 2651.00 = 1 point). If you count gold in pips (0.10) or MT5 points (0.01), change *Point size* in the XAUUSD / MGC settings groups.
