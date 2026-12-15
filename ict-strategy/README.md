# ICT Sweep → MSS → FVG or Breaker (XAUUSD & MGC, 5-minute)

An ICT strategy that takes both buy and sell setups on gold, in two versions:

| File | Platform |
|---|---|
| `ICT_Sweep_MSS_XAUUSD_MGC.mq5` | MetaTrader 5 Expert Advisor |
| `ICT_Sweep_MSS_XAUUSD_MGC.pine` | TradingView Pine Script v6 strategy |
| `ICTSweepMSS.cs` | NinjaTrader 8 strategy (NinjaScript C#), for MGC / GC futures |
| `images/sell_setup.png`, `images/buy_setup.png` | Diagrams: entry at the FVG midpoint (breaker also present), stop loss, breakeven, target |
| `images/fvg_sell_setup.png`, `images/fvg_buy_setup.png` | Diagrams: entry at the FVG midpoint with an order block (no breaker), stop loss, breakeven, target |

## Entry, stop loss and target

### SELL setup (breaker as confluence)
![Sell setup](images/sell_setup.png)

### BUY setup (breaker as confluence)
![Buy setup](images/buy_setup.png)

### Entry: FVG or breaker, whichever is present
A setup needs an **FVG or a breaker block** (one of them is enough). The entry uses whichever one is there:
* **FVG present:** limit at the **FVG midpoint**: (candle 1 edge + candle 3 edge) / 2.
* **No FVG, breaker present:** limit at the **breaker body** (sell: bottom of the lowest body; buy: top of the highest body).
* **Both present:** FVG midpoint by default. Set *Entry at = Breaker body* (MT5: `InpBreakerEntry = true`; NinjaTrader: *Prefer breaker body when FVG and breaker*) to use the breaker instead.

An order block is no longer required. It is only drawn when there is an FVG but no breaker.

![Sell setup, FVG entry](images/fvg_sell_setup.png)

![Buy setup, FVG entry](images/fvg_buy_setup.png)

## Rules

| Step | SELL | BUY |
|---|---|---|
| 1. Liquidity sweep | Wick above an untouched old high (swing high, Asia high or previous-day high) | Wick below an untouched old low (swing low, Asia low or previous-day low) |
| 2. Reverse + MSS | Within 24 bars, a candle closes below the last swing low before the sweep | Within 24 bars, a candle closes above the last swing high before the sweep |
| 3. Entry zone in the MSS move | Bearish FVG **or** breaker of **bearish** candles (after the session start) | Bullish FVG **or** breaker of **bullish** candles (after the session start) |
| 4. Entry (limit order) | **FVG midpoint** (FVG inside the session, within 10 points of the session high). No FVG: **breaker body bottom** | **FVG midpoint** (FVG inside the session, within 10 points of the session low). No FVG: **breaker body top** |
| 4b. Premium / discount | Entry must be **above** the 50% of the range from the sweep high to the lowest low since the sweep (premium) | Entry must be **below** the 50% of the range from the sweep low to the highest high since the sweep (discount) |
| 5. Stop loss | Sweep swing high. If that is more than 15 points away, the stop is entry + 15 | Sweep swing low. If that is more than 15 points away, the stop is entry − 15 |
| 6. Target | Entry − 15 points. Reward : risk must be at least 1.5, so the stop can be at most 10 points | Entry + 15 points. Reward : risk must be at least 1.5, so the stop can be at most 10 points |
| 7. Breakeven | When price reaches entry − 10 points, the stop moves to the entry price | When price reaches entry + 10 points, the stop moves to the entry price |

**Trade management**
* **Sessions:** trades are only placed and filled during Asia (20:00–24:00 New York time) or New York (07:00–11:00 New York time). Both windows can be changed in the inputs.
* **Max 2 trades per day, 1 order per session**: one order in the Asia session and one in the New York session. Once a session's order is placed, no new order is placed in that session, even if the first one is cancelled unfilled (setting: *Session limit counts every order placed*, `InpSessCountOrders` in MT5; turn it off to count only filled trades). The trading day starts at 18:00 New York time, so each day's Asia session (20:00–24:00) and the following New York session (07:00–11:00) make up one day.
* **1 lot / contract per trade**, one trade open at a time.
* **Max risk 150 per trade.** On XAUUSD this is measured in points (150 points); on other symbols such as MGC it is measured in account currency ($150). A setup that breaks the limit is skipped.
* **Breakeven:** once a trade is 10 points in profit, the stop moves to the entry price, so the trade can no longer lose (apart from spread or slippage). It moves once and is not trailed further. "Breakeven offset" can place it slightly beyond entry, e.g. 0.3 points to cover spread.
* **Unfilled orders are cancelled** when the session ends, after 24 bars, or if price reaches the target before the entry fills (**cancel at target**). The chart label then says *cancelled (target hit first)*. A setup is also skipped if price already reached the target between the sweep and the MSS, because the move is already over.

**Example (from the sell diagram):** the FVG runs from 2651.00 to 2653.50, inside the session and 9 points below the session high. The entry is a sell limit at its midpoint, 2652.25. The breaker (two bearish candles at the swing low, 2649.00–2651.00) is the confluence. The sweep high is 2662.50, which is 10.25 points away, so the stop goes at 2662.50. The target is 2652.25 − 15 = 2637.25. When price reaches 2642.25 (+10 points), the stop moves from 2662.50 to 2652.25. If the sweep high had been at 2670, which is 17.75 points away, the stop would be capped at 2652.25 + 15 = 2667.25.

## Install on MetaTrader 5
1. In MT5, go to **File → Open Data Folder → MQL5 → Experts** and copy `ICT_Sweep_MSS_XAUUSD_MGC.mq5` there.
2. Open it in MetaEditor (F4) and press **Compile** (F7).
3. Attach it to an **XAUUSD M5** chart and turn on **Algo Trading**.
4. To backtest it, open the Strategy Tester and pick the "Every tick based on real ticks" or "1 minute OHLC" model.

**Set "Broker server time minus New York time" first.** MT5 runs on your broker's server clock, so the EA needs this to find the sessions.
* The default is **7**. That's right for most brokers whose server is on GMT+2 in winter and GMT+3 in summer.
* To check yours, compare the time in Market Watch with the current New York time.
* The panel on the chart shows the New York time the EA is using.

**How the MT5 version behaves**
* **Points:** 1 point means a **$1.00 move in the gold price**, not MT5's internal point (0.01).
* **Entry already passed:** if price is already at or past the entry when the setup confirms, the EA enters at market with the same stop loss and target.
* **Restarts:** trades per day and per week are counted from your account history. After a restart, the EA also picks up its own unfilled order again.
* **Start-up:** when attached, the EA reads the last 1,000 bars to find old highs and lows before it trades.
* **Breakeven** is checked on every tick: for a buy it uses the bid price, for a sell the ask price.
* Every setup it places or skips is printed in the **Experts** tab, along with the reason.

## Install on NinjaTrader 8
1. Copy `ICTSweepMSS.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, then press **F5** to compile. Errors show at the bottom of the editor.
3. Open a **5-minute MGC** chart. Set its trading hours to the **ETH (24-hour)** template (Data Series → Trading hours). With RTH only, there are no Asia bars and no Asia trades.
4. Add the strategy: right-click the chart → **Strategies** → **ICTSweepMSS** → set **Enabled**. Test it in the **Strategy Analyzer** first.

Notes:
* Times are New York time. NinjaTrader's own time zone (Tools → Options → General) is converted to New York automatically.
* **Max risk** is in account currency by default: MGC 15 points × $10 × 1 contract = $150. On GC (full-size, $100 a point) a 15-point stop is $1,500, so every setup would be skipped: raise **Max risk** or use MGC.
* Same rules, filters and panels as the TradingView version. The info panel is top right, the results panel bottom right, and the skipped-setups panel (Asia / New York / Outside columns) bottom left.
* Stop and target are attached to each entry. The breakeven move changes the stop to the entry price; if price is already back through the entry, the trade is closed at market.

## Install on TradingView
1. Open a **5-minute** chart of `XAUUSD` (e.g. OANDA:XAUUSD) or `MGC1!` (COMEX micro gold).
2. Open the Pine Editor, paste the `.pine` file and click **Add to chart**.
3. The results appear in the Strategy Tester. For XAUUSD, set **Units per lot = 100**, because TradingView trades XAUUSD in ounces.

TradingView only sees the high and low of each candle, so it moves the stop to breakeven from the bar after the one that reached +10 points. If one candle reaches +10 and then hits the original stop, the backtest counts it as a loss. The MT5 EA moves the stop on the tick, so it doesn't have this limitation.

## Chart drawings (TradingView)
* **Session FVG / breaker boxes:** FVGs and breaker blocks are always found only from candles after the Asia / New York session start (an FVG needs all 3 candles after it). Every one found is drawn on the chart:
  * **FVG:** every bullish (green, "Bull FVG") and bearish (orange, "Bear FVG") gap in the session. The box ends when the gap is filled or the session ends.
  * **Breaker:** the breaker of every MSS inside the session (teal "Bull breaker", red "Bear breaker"). The box ends when price closes through it or the session ends.
  * Nothing is drawn outside the session. Settings: *Draw every FVG found in the session*, *Draw every breaker block found in the session* (MT5: `InpDrawSessFvg`, `InpDrawSessBrk`).
  * For the entry, an FVG must also sit near the session high (sells) or low (buys). The order block of an order (when there is no breaker) is drawn while the order waits.
* **Session boxes:** each Asia (purple) and New York (blue) session is drawn as a box from its first to its last candle, spanning the session's high and low.
* **BSL / SSL lines:**
  * Only untouched liquidity is shown. Each level is a **solid** line from the candle that made it, extending to the right edge of the chart. BSL lines (old highs) are red; SSL lines (old lows) are green.
  * Labels show the type: `BSL` / `SSL` for swing points, `Asia H` / `Asia L` for the Asia range, `PDH` / `PDL` for the previous day's high/low.
  * When a level is swept, or is older than 24 hours, its line and label are removed.
* **Entry / SL / TP with prices:** when an order is placed, three lines are drawn with price labels at their right end, and they follow the trade bar by bar:
  * Entry (blue), e.g. `SELL LIMIT 2652.25 | FVG 50% | RR 1:1.46`. It changes to `SELL 2652.25 filled` on fill, with a ▼ SELL / ▲ BUY marker.
  * SL (red), e.g. `SL 2662.50 (-10.25 pts)`. TP (green), e.g. `TP 2637.25 (+15 pts)`.
  * Only lines and price text are drawn, no shaded boxes.
* **Stop modifications:** when the stop moves to breakeven, the old stop line turns dotted and ends there, a new SL line starts at the entry price, an `SL → BE 2652.25` marker is placed on that candle and the SL label changes to `(moved to BE)`.
* **Result:** when the trade closes, the lines stop and the entry label shows the outcome, e.g. `Closed (TP) @ 2637.25 +15 pts`, `Closed (SL) ...` or `Closed (BE) ...`. An entry that never fills is marked `cancelled` (or `replaced` if a newer setup took its place).
* Colours, and turning each drawing on or off, are under **Visuals** in the settings.

## Using it on other instruments (TradingView)
The script runs on any symbol. **Point size → Auto** picks what "1 point" means:

| Instrument | 1 point = |
|---|---|
| Gold (XAUUSD, GOLD, GC, MGC) | 1.00 of price |
| Forex (EURUSD, GBPUSD, USDJPY, ...) | 1 pip (0.0001, or 0.01 on JPY pairs) |
| Futures, indices, crypto, stocks | 1.00 of price |

So 15-point TP/SL means 15 pips on forex and 15.00 of price elsewhere. Choose **Custom** to set your own. The info panel shows the point size in use. Risk in **Auto** mode is measured in points on XAU symbols and in account currency on everything else, so on large contracts (e.g. ES at $50 a point) a 150 limit will skip most trades: raise **Max risk per trade** or switch it to **Points**. Margin checks are turned off in the strategy settings, so 1 lot / contract is always taken in the backtest whatever the starting capital.

## Filters and results panel (TradingView)
The basic rules gave a negative backtest, so the TradingView version has filters you can switch on and off (**Filters** group in the settings). All filters are also in NinjaTrader. MT5 has bias, displacement, min reward : risk, premium / discount and cancel at target (`InpUseBias`, `InpUseDisp`, `InpMinRR`, `InpUsePD`, `InpCancelAtTgt`); skip capped stops is TradingView / NinjaTrader only.

| Filter | Default | What it does |
|---|---|---|
| Higher-timeframe bias | **On** (1-hour, EMA 50) | Buys only when the last closed 1-hour candle is above the EMA, sells only when it is below. |
| Displacement on the MSS candle | **On** (body ≥ 1.0 × ATR 14 in New York, 0.7 × ATR in Asia) | The candle that breaks structure must be a strong candle, not a slow drift. Asia has its own, lower setting because Asia candles are smaller. Also in MT5 (`InpAsiaDispMult`) and NinjaTrader. |
| Min reward : risk | **On (1.5)** | Skips setups whose stop is wider than 10 points (with a 15-point target). A stop capped at 15 points is 1 : 1, so those setups are skipped too. |
| Premium / discount entry | **On** | Sells only from the upper half (premium) of the sweep-to-MSS range, buys only from the lower half (discount). Better prices and tighter stops. |
| Cancel at target | **On** | Cancels the unfilled entry when price touches the target first, and skips the setup if the target was already reached after the MSS. |
| Skip capped stops | Off | Skips the setup instead of capping the stop at 15 points when the sweep swing is further away. |

**Skipped-setups panel** (bottom left) counts how many setups each rule rejected, in separate **Asia** and **New York** columns (the **Outside** column counts sweeps and MSS outside both sessions, which can't trade). A setup can fail several rules, so the numbers can add up to more than the setups found. It also shows orders placed and orders filled: an order that is placed but not filled was cancelled at the session end, after 24 bars, or because price reached the target first. If one number is large, that rule is costing the most trades:

| Panel row | Setting to loosen if this number is large |
|---|---|
| Outside column (sweeps / MSS) | Session times (*Asia session*, *New York session*) |
| No session FVG and no breaker | *FVG max distance from session high / low* → 15 |
| Against HTF bias | Bias timeframe or EMA length, or the bias filter off |
| MSS candle too small | *MSS candle body at least ATR ×* (Asia or New York column → that session's setting): lower it by 0.1–0.2, or displacement off |
| Entry not in premium / discount | *Premium / discount entry* → off |
| Stop wider than 15 pts | Only counts with *Skip capped stops* on |
| Reward : risk below 1.5 | *Min reward : risk* → 1.2 or 0 (off) |
| Target already reached after MSS | *Cancel at target* → off (not recommended) |
| Price past entry / risk | *Max risk* |
| Trade limit or open trade | *Max trades per day*, *Max orders per session*, or *Session limit counts every order placed* → off |
| Cancelled: target hit first | Not a rejected setup: orders that were placed but cancelled because price reached the target before the fill |

Change one setting at a time and keep it only if the **Per week** net points in the results panel don't get worse. In MT5, the reason for every skipped setup is printed in the Experts tab.

**Results panel** (bottom right) shows trades, win %, net points and average points per trade, split into: all trades, Asia, New York, buys, sells, breaker entries and FVG entries. It also counts exits by TP, SL and BE, and shows the average trades and points per week. The info panel (top right) shows **Trades this week**; the MT5 panel shows the same count. Use it to find which part of the strategy loses, and switch that part off.

**How to test:**
1. Add realistic costs in the strategy settings (**Properties → Slippage / Commission**). On XAUUSD, 30–50 ticks of slippage (0.30–0.50) is realistic.
2. Note the results with all filters off (the original rules).
3. Switch on one filter at a time and keep it only if it improves the result.
4. Check the final settings on a different date range than the one you tuned on.

## Main inputs (both versions)

| Input | Default |
|---|---|
| Asia session (New York time) | 20:00–24:00 |
| New York session (New York time) | 07:00–11:00 |
| Entry at | **FVG midpoint (breaker body if no FVG)**; option: breaker body when both are present |
| Take profit | 15 points |
| Max stop loss | 15 points |
| Lots per trade | 1 |
| Max risk per trade | 150 |
| Max risk measured in | **Auto** (points on XAUUSD, account currency otherwise) |
| Max trades per day | 2 |
| Max orders per session (Asia / New York) | 1 (cancelled orders count too) |
| Move stop to breakeven | On |
| Breakeven after price moves | 10 points |
| Breakeven offset beyond entry | 0 points |
| Max bars from sweep to MSS | 24 |
| Cancel unfilled entry after | 24 bars |
| Min FVG size | 0.5 points |
| FVG and breaker search | Always from candles after the session start |
| FVG max distance from session high (sells) / low (buys) | 10 points |
| Structure swing strength for MSS | 1 bar each side |
| Max candles in breaker (incl. continuation candles) | 5 |
| Draw every FVG / breaker block found in the session | On / On |
| Point size (TradingView) | Auto (gold 1.00, forex 1 pip) |

## Definitions used
* **Liquidity:** untouched swing highs/lows (5 bars on each side), plus the Asia range high/low and the previous day's high/low. Levels older than 288 bars (24 hours) are dropped.
* **MSS (market structure shift):** a candle closes beyond the last short-term swing point (1 bar on each side) that formed before the sweep.
* **FVG (fair value gap):** a 3-candle gap inside the MSS move, at least 0.5 points wide, whose midpoint hasn't been traded through yet. If there is more than one, the most recent is used.
  * All 3 candles must be **inside the session** (after the Asia / New York session start).
  * It must be **near the session extreme**: for a sell, the FVG top is within 10 points of the session high; for a buy, the FVG bottom is within 10 points of the session low.
* **Order block:** for a sell, the last up-close candle before the drop from the sweep high. For a buy, the last down-close candle before the rally from the sweep low.
* **Breaker block:** for a sell, the **bearish** (down-close) candle at the swing low that the MSS broke. For a buy, the **bullish** (up-close) candle at the swing high that the MSS broke. It is picked only from candles after the session start:
  * If the broken swing formed inside the session, the breaker is the first breaker-colour candle at or before the swing (up to 5 candles back, never before the session's first candle).
  * If the broken swing formed before the session started, the breaker is the first breaker-colour candle after the session start, before the sweep.
  * **Continuation candles:** same-colour candles right next to it (inside the session) are all merged into one breaker. The zone runs **body to body**, from the lowest body to the highest body of the group, ignoring wicks. Up to 5 candles are merged; you can change this with "Max candles in breaker".
  * **Use:** the entry when there is no FVG (or when both are present and *Entry at = Breaker body*). The entry is at the edge of the merged zone that price reaches first: for a sell, the bottom of the lowest body; for a buy, the top of the highest body.

## Not financial advice
This is a mechanical version of the ICT rules described above. Backtest it and run it on a demo account before risking real money.
