# ICT Sweep → MSS → FVG / OB / Breaker (XAUUSD & MGC, 5-minute)

An ICT strategy that takes both buy and sell setups on gold, in two versions:

| File | Platform |
|---|---|
| `ICT_Sweep_MSS_XAUUSD_MGC.mq5` | MetaTrader 5 Expert Advisor |
| `ICT_Sweep_MSS_XAUUSD_MGC.pine` | TradingView Pine Script v6 strategy |
| `images/sell_setup.png`, `images/buy_setup.png` | Diagrams: entry at the FVG midpoint (breaker as confluence), stop loss, breakeven, target |
| `images/fvg_sell_setup.png`, `images/fvg_buy_setup.png` | Diagrams: entry at the FVG midpoint with an order block (no breaker), stop loss, breakeven, target |

## Entry, stop loss and target

### SELL setup (breaker as confluence)
![Sell setup](images/sell_setup.png)

### BUY setup (breaker as confluence)
![Buy setup](images/buy_setup.png)

### FVG entry with an order block (no breaker)
The entry is always the **FVG midpoint**: (candle 1 edge + candle 3 edge) / 2. The breaker or order block is confluence: one of them must be present, but it does not set the entry price.

![Sell setup, FVG entry](images/fvg_sell_setup.png)

![Buy setup, FVG entry](images/fvg_buy_setup.png)

## A+ model: New York + Asia windows (on by default)
The A+ model takes fewer, stronger trades. It is on by default in both versions (**A+ model** group in the settings, `InpAPlus` in MT5). Turn it off to go back to the rules in the next section. Each A+ rule can also be switched off on its own, so you can test which ones help.

| # | A+ rule | Default |
|---|---|---|
| 1 | **Trading windows:** new orders only inside the New York AM window or the Asia window. An unfilled order is cancelled when its window ends. The Asia window can be switched off (*Also trade the Asia window*, `InpAPAsia`). | New York 07:00–10:00, Asia 20:00–24:00 (New York time) |
| 2 | **Major liquidity only:** the sweep must take an Asia, London, New York or previous-day high/low. Sweeps of small swing points don't count. In Asia, the levels in play are the previous-day, New York and London highs/lows. | London = 02:00–05:00, New York range = 07:00–11:00 |
| 3 | **Bias:** buys only above, sells only below the 1-hour EMA 50 (last closed 1-hour candle). | On |
| 4 | **Displacement:** the MSS candle body is at least 1.0 × ATR(14). The MSS must come within 24 bars of the sweep. | 1.0 × ATR, 24 bars |
| 5 | **Premium / discount:** the FVG midpoint entry must be 40–79% back into the move from the sweep extreme to the lowest low (sells) or highest high (buys) after it. | 40–79% |
| 6 | **Room to target:** no untouched old low (sells) or old high (buys) within 10 points of the entry in the trade direction. | 10 points |
| 7 | **Tighter stop:** if the sweep swing is more than 10 points from the entry, the setup is skipped (not capped). | 10 points |
| 8 | **Trade limits:** max 1 trade per session (1 Asia + 1 New York), 2 a day and 8 a week. The trading day starts 18:00 New York time, so an evening's Asia trade and the next morning's New York trade are the same day. The week starts Sunday 18:00. | 1 / session, 2 / day, 8 / week |
| 9 | **Days:** optionally skip Monday and/or Friday (by trading day: Sunday-evening Asia counts as Monday). | Off |

Entry (FVG midpoint), target (15 points) and breakeven (+10 points) are the same as in the base rules.

**Example:** the sell diagram above would be **skipped** by the A+ model, because its stop is 10.25 points (more than 10). Its entry of 2652.25 is 46% back into the move from 2662.50 down to 2643.50, which is inside the 40–79% zone. With the sweep high at 2662.00 or lower it would be taken.

**Why these numbers:** with a 10-point stop and a 15-point target, the model breaks even at a 40% win rate. With a 15-point stop it needs 50%. At 3 trades a week and a 50% win rate that is 22.5 − 15 = **+7.5 points a week** before costs (+12.5 at 5 trades). Treat this as a target to test, not a result.

**Asia trades:** gold moves less in Asia, so the 15-point target is reached less often there. Check the **Asia** row of the results panel: if its net points are negative after enough trades, switch the Asia window off and keep New York only.

**News:** the scripts don't know the news calendar. CPI and NFP come out at 08:30 New York time, inside the A+ window: skip setups from 08:30 to 08:45 on those days, and pause the EA around FOMC.

**Session start:** each A+ window starts with its session (New York 07:00, Asia 20:00), so the FVG and breaker must form from the session start on. A sweep just before the start can still start a setup.

**Why entries drop, and the skipped-setups panel:** every A+ rule removes some setups, and a setup must pass all of them. The first version (50–79% zone, 15 points of room, 1.5 × ATR, MSS within 10 bars, 3 a week) took too few trades, so the defaults above are looser. The **Skipped setups** panel (bottom left, TradingView) counts, for each rule, how many setups it rejected. A setup can fail several rules, so the numbers can add up to more than the setups found.

| Panel row | Setting to loosen if this number is large |
|---|---|
| Major-liquidity sweeps / MSS confirmed | *Only sweeps of Asia / London / New York / previous-day high or low* → off |
| Outside window / skipped day | *New York trading window* (e.g. 07:00–11:00), *Also trade the Asia window* on, skip days off |
| No session FVG or no OB / breaker | *FVG max distance from session high / low* → 15, or *FVG only inside the session* → off |
| Against HTF bias | Bias timeframe or EMA length |
| MSS candle too small | *MSS candle body at least ATR ×* → 0.8 |
| Stop wider than 10 pts | *Max stop* → 12–15 |
| Entry outside the zone | *Zone from* → 30, or the zone rule off |
| Old high / low within 10 pts | *Room needed* → 5, or the room rule off |
| Price past entry / risk / RR | *Max risk*, *Min reward : risk* |
| Trade limit or open trade | *Max trades per day / week* |

Change one setting at a time and keep it only if the **Per week** net points in the results panel don't get worse. In MT5, the same reasons are printed in the Experts tab for every skipped setup.

The TradingView results panel has a **Per week** row with average trades and net points per week. The info panel shows **Trades this week**, and the MT5 panel shows the same count.

## Base rules (A+ model off)

| Step | SELL | BUY |
|---|---|---|
| 1. Liquidity sweep | Wick above an untouched old high (swing high, Asia high or previous-day high) | Wick below an untouched old low (swing low, Asia low or previous-day low) |
| 2. Reverse + MSS | Within 24 bars, a candle closes below the last swing low before the sweep | Within 24 bars, a candle closes above the last swing high before the sweep |
| 3. Confluence in the MSS move | Bearish FVG **and** (bearish order block **or** breaker of **bearish** candles, after the session start) | Bullish FVG **and** (bullish order block **or** breaker of **bullish** candles, after the session start) |
| 4. Entry (limit order) | **FVG midpoint.** The FVG must be inside the session and within 10 points of the session high | **FVG midpoint.** The FVG must be inside the session and within 10 points of the session low |
| 5. Stop loss | Sweep swing high. If that is more than 15 points away, the stop is entry + 15 | Sweep swing low. If that is more than 15 points away, the stop is entry − 15 |
| 6. Target | Entry − 15 points | Entry + 15 points |
| 7. Breakeven | When price reaches entry − 10 points, the stop moves to the entry price | When price reaches entry + 10 points, the stop moves to the entry price |

**Trade management**
* **Sessions:** trades are only placed and filled during Asia (20:00–24:00 New York time) or New York (07:00–11:00 New York time). Both windows can be changed in the inputs.
* **Max 2 trades per day, 1 per session** (A+ model: 1 per session, 2 a day, 8 a week, inside the A+ windows only): one trade in the Asia session and one in the New York session. A trade counts for the session its order was placed in. The trading day starts at 18:00 New York time, so each day's Asia session (20:00–24:00) and the following New York session (07:00–11:00) make up one day.
* **1 lot / contract per trade**, one trade open at a time.
* **Max risk 150 per trade.** On XAUUSD this is measured in points (150 points); on other symbols such as MGC it is measured in account currency ($150). A setup that breaks the limit is skipped.
* **Breakeven:** once a trade is 10 points in profit, the stop moves to the entry price, so the trade can no longer lose (apart from spread or slippage). It moves once and is not trailed further. "Breakeven offset" can place it slightly beyond entry, e.g. 0.3 points to cover spread.
* **Unfilled orders are cancelled** when the session ends (A+ model: when its window ends, 10:00 for New York, 24:00 for Asia), after 24 bars, or if price reaches the target before the entry fills.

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

## Install on TradingView
1. Open a **5-minute** chart of `XAUUSD` (e.g. OANDA:XAUUSD) or `MGC1!` (COMEX micro gold).
2. Open the Pine Editor, paste the `.pine` file and click **Add to chart**.
3. The results appear in the Strategy Tester. For XAUUSD, set **Units per lot = 100**, because TradingView trades XAUUSD in ounces.

TradingView only sees the high and low of each candle, so it moves the stop to breakeven from the bar after the one that reached +10 points. If one candle reaches +10 and then hits the original stop, the backtest counts it as a loss. The MT5 EA moves the stop on the tick, so it doesn't have this limitation.

## Chart drawings (TradingView)
* **Breaker / FVG / OB boxes:** FVGs and breaker blocks are picked only from candles after the Asia / New York session start, and FVGs must sit near the session high (sells) or low (buys) (setting: *Breaker only from candles after the session start*). The boxes run only while the entry order is waiting and stop when it fills, is cancelled or the session ends, so nothing is drawn outside the session.
* **Session boxes:** each Asia (purple) and New York (blue) session is drawn as a box from its first to its last candle, spanning the session's high and low.
* **BSL / SSL lines:**
  * Only untouched liquidity is shown. Each level is a **solid** line from the candle that made it, extending to the right edge of the chart. BSL lines (old highs) are red; SSL lines (old lows) are green.
  * Labels show the type: `BSL` / `SSL` for swing points, `Asia H` / `Asia L` for the Asia range, `London H` / `London L` for the London range, `NY H` / `NY L` for the New York range, `PDH` / `PDL` for the previous day's high/low.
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
The basic rules gave a negative backtest, so the TradingView version has filters you can switch on and off (**Filters** group in the settings). The A+ model turns the bias filter on and uses its own, stricter displacement setting. In MT5, bias and displacement are part of the A+ model; the other filters here are TradingView only.

| Filter | Default | What it does |
|---|---|---|
| Higher-timeframe bias | **On** (1-hour, EMA 50) | Buys only when the last closed 1-hour candle is above the EMA, sells only when it is below. |
| Displacement on the MSS candle | **On** (body ≥ 1.0 × ATR 14) | The candle that breaks structure must be a strong candle, not a slow drift. |
| Min reward : risk | Off (0) | e.g. 1.5 skips setups whose stop is wider than 10 points (with a 15-point target). |
| Skip capped stops | Off | Skips the setup instead of capping the stop at 15 points when the sweep swing is further away. |

**Skipped-setups panel** (bottom left) shows how many setups each rule rejected; see the A+ section.

**Results panel** (bottom right) shows trades, win %, net points and average points per trade, split into: all trades, Asia, New York, buys, sells, breaker entries and FVG entries. It also counts exits by TP, SL and BE, and shows the average trades and points per week. Use it to find which part of the strategy loses, and switch that part off.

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
| Entry at | **FVG midpoint** (option: breaker body) |
| Take profit | 15 points |
| Max stop loss | 15 points |
| Lots per trade | 1 |
| Max risk per trade | 150 |
| Max risk measured in | **Auto** (points on XAUUSD, account currency otherwise) |
| Max trades per day | 2 |
| Max trades per session (Asia / New York) | 1 |
| Move stop to breakeven | On |
| Breakeven after price moves | 10 points |
| Breakeven offset beyond entry | 0 points |
| Max bars from sweep to MSS | 24 |
| Cancel unfilled entry after | 24 bars |
| Min FVG size | 0.5 points |
| FVG only from candles inside the session | On |
| FVG max distance from session high (sells) / low (buys) | 10 points |
| Structure swing strength for MSS | 1 bar each side |
| Max candles in breaker (incl. continuation candles) | 5 |
| Breaker only from candles after the session start | On |
| Point size (TradingView) | Auto (gold 1.00, forex 1 pip) |
| **A+ model** | **On** (see the A+ section for its settings) |

## Definitions used
* **Liquidity:** untouched swing highs/lows (5 bars on each side), plus the Asia, London and New York range highs/lows and the previous day's high/low. In the A+ model, only the Asia, London, New York and previous-day levels can start a setup. Levels older than 288 bars (24 hours) are dropped.
* **MSS (market structure shift):** a candle closes beyond the last short-term swing point (1 bar on each side) that formed before the sweep.
* **FVG (fair value gap):** a 3-candle gap inside the MSS move, at least 0.5 points wide, whose midpoint hasn't been traded through yet. If there is more than one, the most recent is used.
  * All 3 candles must be **inside the session** (after the Asia / New York session start).
  * It must be **near the session extreme**: for a sell, the FVG top is within 10 points of the session high; for a buy, the FVG bottom is within 10 points of the session low.
* **Order block:** for a sell, the last up-close candle before the drop from the sweep high. For a buy, the last down-close candle before the rally from the sweep low.
* **Breaker block:** for a sell, the **bearish** (down-close) candle at the swing low that the MSS broke. For a buy, the **bullish** (up-close) candle at the swing high that the MSS broke. It is picked only from candles after the session start:
  * If the broken swing formed inside the session, the breaker is the first breaker-colour candle at or before the swing (up to 5 candles back, never before the session's first candle).
  * If the broken swing formed before the session started, the breaker is the first breaker-colour candle after the session start, before the sweep.
  * **Continuation candles:** same-colour candles right next to it (inside the session) are all merged into one breaker. The zone runs **body to body**, from the lowest body to the highest body of the group, ignoring wicks. Up to 5 candles are merged; you can change this with "Max candles in breaker".
  * **Use:** confluence only by default (the entry is the FVG midpoint). With *Entry at = Breaker body*, the entry is at the edge of the merged zone that price reaches first: for a sell, the bottom of the lowest body; for a buy, the top of the highest body.

## Not financial advice
This is a mechanical version of the ICT rules described above. Backtest it and run it on a demo account before risking real money.
