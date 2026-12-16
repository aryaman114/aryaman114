# ICT Sweep → MSS → FVG / Breaker Strategy (XAUUSD · MGC)

Two versions of the same strategy:

| Platform | File |
|---|---|
| TradingView (Pine Script v6) | [`ICT_Sweep_MSS_Strategy.pine`](ICT_Sweep_MSS_Strategy.pine) |
| NinjaTrader 8 (NinjaScript C#) | [`NinjaTrader/ICTSweepMSSStrategy.cs`](NinjaTrader/ICTSweepMSSStrategy.cs) |

### Buy setup (New York session)
![Buy example: SSL sweep, MSS, Bull IFVG entry](docs/example_buy.png)

### Sell setup (Asia session)
![Sell example: BSL sweep, MSS, Bear IFVG entry](docs/example_sell.png)

*These are illustrations on simulated candles, built with the same rules as the strategy.* **Buy:** a major SSL is swept and makes the session low. The MSS closes above the internal high. The two continuous bullish candles at the top of the move into the low form the Bull BB, body to body. The bearish FVG in the drop into the low fails (closed through) and the MSS follows, so it is marked as a bullish **IFVG**. The Bottom FVG is also marked. Because an IFVG is present, the buy fills at the **top edge of the IFVG**. The stop moves to breakeven at +10 points and the trade closes at TP +15. **Sell:** the mirror image. A major BSL is swept and makes the session high. The two continuous bearish candles before the high form the Bear BB, body to body, the failed bullish FVG becomes a bearish **IFVG**, and the sell fills at the **bottom edge of the IFVG**.

## How to load it
1. Open a **5-minute** chart of `XAUUSD` (e.g. OANDA:XAUUSD) or `MGC1!` (COMEX Micro Gold).
2. Pine Editor → paste the file → **Save** → **Add to chart**.
3. The instrument profile is picked automatically: MGC symbols use the MGC settings, all others use the XAUUSD settings. A dashboard (top right) shows the active settings for the symbol on the chart.

## Trade logic (buy and sell)
| Step | Buy | Sell |
|---|---|---|
| 0. Bias (1h EMA 14) | Last completed **1h candle closed above the 1h EMA 14** → buys only | Last completed **1h candle closed below the 1h EMA 14** → sells only |
| 1. Liquidity sweep | **Any** SSL is swept: any swing low (default 3 bars each side), previous day low, previous session low or major SSL. The sweep makes the **session bottom** | **Any** BSL is swept: any swing high, previous day high, previous session high or major BSL. The sweep makes the **session top** |
| 2. Reversal + MSS | A **strong bullish candle** (displacement: body ≥ 3 points and ≥ 50% of its range) closes above the last swing high formed before the sweep low | A **strong bearish candle** (same displacement rule) closes below the last swing low formed before the sweep high |
| 3. Session FVG | **Bottom FVG** = first bullish FVG after the session low | **Top FVG** = first bearish FVG after the session high |
| 4. Confirmation (5m) | Bottom FVG **and** an Order Block or Bull Breaker | Top FVG **and** OB or Bear Breaker |
| 5. Breaker | Looking back from the session low, **inside the session only**: the last **bullish** candle that is **not an inside candle** and is the **top of the move down** into the low (its high is above every high after it). If **continuous bullish candles** are present, the **whole run** is the Bull BB, body to body. Marked once a candle closes above it | Mirror: the last **bearish**, non-inside candle at the **bottom of the move up** into the session high. If **continuous bearish candles** are present, the **whole run** is the Bear BB, body to body. Marked once a candle closes below it |
| 6. Entry (limit) | **Top edge of the Bull IFVG** if present, otherwise **top of the Bull BB body**, otherwise **midpoint of the Bottom FVG** | **Bottom edge of the Bear IFVG** if present, otherwise **bottom of the Bear BB body**, otherwise **midpoint of the Top FVG** |
| 7. Stop loss | Sweep swing low, **max 15 points** | Sweep swing high, **max 15 points** |
| 8. Target | Entry + 15 points | Entry − 15 points |

* Trades are placed and filled **only in the Asia (20:00–00:00 NY) and New York (07:00–11:00 NY) sessions**; both times can be changed in the settings. An unfilled entry is cancelled on the last bar of its session.
* **1 trade per session, max 2 trades per day** (the day resets at 18:00 NY).
* **Breakeven**: SL moves to entry after +10 points (on/off switch).
* **One loss per day**: after a losing trade (SL hit; breakeven exits don't count) no new trades until the next trading day (on/off, number of losses allowed).
* **Risk**: XAUUSD uses *Points* mode (max 150 points). MGC uses *Currency* mode (max 150 USD = 15 pts × 10 USD × 1 contract). A setup whose stop is larger than the maximum risk is skipped.
* **Size**: 1 lot per trade (XAUUSD: 1 lot = 100 oz units, editable; MGC: 1 contract).

## On the chart
* Session boxes for Asia and New York.
* BSL / SSL as **solid lines extended to the right**, only at **major swings** (default swing strength 20 bars each side, max 4 lines per side) plus each session's high / low. Internal swings are not drawn, but they still count as liquidity for the sweep (setting *Liquidity that counts as a sweep*: Any swing / Major only). A swept line stops at the sweep candle; no X marks are drawn.
* **Only 2 FVGs per session**: *Bottom FVG* (from the session low) and *Top FVG* (from the session high). A new session low or high replaces the old one.
* **Breaker blocks** (*Bull BB* / *Bear BB*), only inside the session.
* **IFVG**: an FVG of the move **into the sweep** (inside the session) that **fails** after the sweep (a candle closes through it), followed by an **MSS** in the other direction. A failed bearish FVG + bullish MSS = bullish IFVG; a failed bullish FVG + bearish MSS = bearish IFVG. Marked on the MSS candle and **used for entry when present** (see step 6).
* A solid MSS line, drawn only for setups that are actually traded.
* The order block of the traded setup, drawn inside the session only.
* Entry, TP and SL as lines with the price written next to them (no risk/reward boxes). After the trade the entry text shows the result (TP / SL / BE).

## Point size
By default **1 point = 1.00 price** for both instruments (2650.00 → 2651.00 = 1 point). If you count gold in pips (0.10) or MT5 points (0.01), change *Point size* in the XAUUSD / MGC settings groups.

## Alerts (entry, TP, SL)
Settings group **8) Alerts** turns each alert on or off:

| Alert | When it fires |
|---|---|
| Entry order placed | MSS confirmed and the limit order is set (shows entry / SL / TP) |
| Entry filled | The limit order is filled |
| TP hit | Trade closed at target |
| SL hit | Trade closed at stop (also breakeven stop and session-end close) |
| SL moved to breakeven | Price reached +10 points and the stop moved to entry |
| Unfilled entry cancelled | Off by default |

**Message format:** *Text* (for phone and e-mail) or *JSON* (for webhooks and trade bots):
`{"symbol":"XAUUSD","event":"TP HIT","side":"BUY","entry":2650.25,"sl":2635.25,"tp":2665.25,"price":2665.25,"qty":100}`

**How to create the alert in TradingView**
1. With the strategy on the 5-minute chart, open **Alerts → Create alert** (Alt + A).
2. Condition: **ICT Sweep-MSS** → choose **alert() function calls only**.
3. Set the expiry and notifications (app, e-mail, webhook URL), then click **Create**.

These alerts fire when the 5-minute candle closes.
*Optional, for instant fill alerts:* create a **second** alert with **Order fills only** and put `{{strategy.order.alert_message}}` in the message box. It fires the moment an entry, TP, SL or breakeven stop fills. Don't choose "Order fills and alert() function calls" in a single alert, because every fill would then be reported twice.

## NinjaTrader 8 version
**Install**
1. Copy `NinjaTrader/ICTSweepMSSStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file and press **F5 (Compile)**.
3. Open a **5-minute** chart of `MGC 02-27` (or the current contract) or `XAUUSD`, right-click → **Strategies** → add **ICTSweepMSSStrategy**, select your account and enable it.

**Differences from the TradingView version**
* Sessions are typed as numbers in HHMM format: Asia `2000`–`0` (0 = midnight), New York `700`–`1100`. The time zone is a Windows id (`Eastern Standard Time`).
* Orders: the entry is a limit order with a managed stop loss and profit target. Breakeven moves the stop loss to the average entry price. If price is already back through entry, the trade exits at market.
* Alerts show in the **Alerts Log** with a sound, and are also printed to the Output window. To get e-mail or SMS, set up a share service in **Tools → Options → Share Services** and type its name in *Share service*. Alerts fire only in real time, not on historical bars.
* Colours are fixed in the code (the `Brush` fields at the top of the class).

### Inside candle
A candle whose high **and** low are both inside the previous candle's range (high ≤ previous high and low ≥ previous low). An inside candle is never selected as the breaker candle itself (the turn candle). When continuous candles are present, **buys and sells both use the whole continuous run**, body to body, including an inside candle that is part of the run. Settings *Breaker candles — BUY* and *Breaker candles — SELL* offer: whole continuous run (default) / run without inside candles / last candle only.
