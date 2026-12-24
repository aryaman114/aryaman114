# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Two entries on a **5-minute MGC** (Micro Gold) chart, buys and sells, at most one trade each a day: an **Asia opening range breakout** and an **8:20 New York momentum trade**. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

*Trade Asia* in **1. Sessions** and *Trade the 8am momentum* in **3a** switch each one on or off. A New York breakout is built in as well. It is only traded when the 8am momentum is off.

## Asia: opening range breakout

| | Rule |
|---|---|
| **Opening range** | 20:00–20:30 |
| **No trade if** | the range is under **0.40% of the price** (16 points at 4000) or over **4 x its average** of the last 20 evenings |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell |
| **No trade if** | the first candle, 20:30–20:35, already closes outside the range |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback |
| **SL** | the other side of the range, but at most $250 (25 points) from the entry |
| **Target** | as far from the entry as the range is high (1 x range) |
| **Lots** | 1 |
| **Order cancelled** | at 21:15 |
| **Open trade closed** | 00:00 |

One order an evening: if it is not filled or stops out, there is no second one on the other side. *Skip breakouts on the first candle* in **2. Asia** switches the first-candle rule off.

## New York: 8:20 momentum trade

| | Rule |
|---|---|
| **Signal** | once, at 08:00 |
| **Signal only if** | gold has moved at least **3 average candles** since 18:00 |
| **And** | the last hour (07:00–08:00) went the **same way** |
| **Side** | buy if gold is up since 18:00, sell if it is down |
| **Entry** | **market order at 08:20**, only if price is further in that direction than at 08:00. Otherwise no trade that day |
| **SL** | **6 average candles** from the entry, but at most $250 (25 points) |
| **Target** | **1.25 x the normal SL distance** (7.5 average candles) |
| **Closed at** | 11:00 |
| **Lots** | 1 |

*Average candle* is the average height of the 5-minute candles from 07:00 to 11:00 on the last 10 mornings, so the SL grows and shrinks with the market. If it is 4 points, gold must have moved 12 points, the SL is 24 points ($240) and the target 30 points.

**Example** (made-up prices): gold is up since 18:00 and the last hour rose, 4000 at 08:00. At 08:20 it is 4004: buy at 4004, SL 3980, target 4034. If it is 3999 at 08:20, no trade.

Its settings are in **3a. New York 8am momentum**. *Wait before entry (minutes)* 0 enters at 08:00 again, *Target (x stop)* 0 removes the target.

## New York breakout (off)

Turn *Trade the 8am momentum* off to trade this instead. Range 08:00–08:20, at least 0.20% of the price. After the first 5-minute close outside it (the last one that counts closes at 08:40) a limit order at the range high (buy) / low (sell), cancelled after 20 minutes. Only in the direction gold moved from 06:00 to 08:00. SL and target as in Asia, closed at 11:00. *Trade New York breakout* in **1. Sessions** switches it off too.

## Both entries

**Asia examples** (made-up prices)

| | Range | Signal | Entry | SL | Target |
|---|---|---|---|---|---|
| **Asia buy** | 4000–4020 | close at 4023, pullback | 4020 | 4000 | 4040 |
| **Asia sell** | 4000–4020 | close at 3997, pullback | 4000 | 4020 | 3980 |

**How often:** New York about 2 times a month. Asia only when gold moves enough: it did not trade in 2023, once in 2024, and in 2026 about 3 times a month. Weeks or months without a trade are normal.

**Days:** Asia on Sunday, Tuesday, Wednesday and Thursday evening, New York on Tuesday to Friday. **No trade on Monday.** To change the days, use *Trade on Sunday evening* and *Trade on Monday* in **1. Sessions**. To switch New York off completely, turn off both *Trade the 8am momentum* and *Trade New York breakout*.

**Daily loss limit: $350** for the whole trading day (18:00 to 17:00), all lots together, before commission. Set it in **1. Sessions**; 0 turns it off.

* If a trade's normal SL risks more than is left for the day, the SL is moved closer. The chart then shows *SL (daily limit)*.
* If the Asia trade loses, the New York trade can still be taken, but only with what is left: after a $200 loss it can lose $150. If less than $35 (10%) is left, there is no New York trade.
* Slippage and commission come on top, so a full day's loss is about $357.
* With 2 lots set this to 700 and *Max loss per trade* to 500, with 3 lots to 1050 and 750. Otherwise the SL becomes much tighter than tested.
* After a restart the day is counted from the trades replayed on the chart, not from your account.

**Max loss per trade: $250** (25 points with 1 lot), also all lots together and before commission. Set it with *Max loss per trade ($)* in **1. Sessions**; 0 = off. If the normal SL risks more, it is moved closer to the entry, and the chart shows *SL (max loss)*. The target stays where it was. This happens often when gold moves a lot. The real entry price can differ a little from the price the SL was worked out from, so the risk can end up a few dollars above $250.

There is no weekly loss limit.

**Risk without the limits, Asia:** one MGC point is $10 per lot, and the SL is as wide as the range. In the results below that was **$246 for a typical trade, $334 on average and up to $1,072** on one very volatile day; the largest actual loss was $406. To cap it, set *Max opening range (points)* in **2. Asia**: 40 keeps the risk around $400, but lowered the total profit from $8,752 to $3,846.

## Results on real data: this version, 2023 to November 2026

1 lot, after $2.50 commission per lot and slippage ($1 on market entries, $1–2 on exits that are not a target):

| | Asia | New York 8:20 | Both |
|---|---|---|---|
| **Trades** | 45 | 110 | 155 |
| **Losing trades** | 13 | 46 | 59 |
| **Won** | 71% | 58% | 62% |
| **Net** | +$6,675 | +$5,777 | **+$12,451** |
| – 2023 | $0 | +$842 | +$842 |
| – 2024 | +$115 | +$1,033 | +$1,147 |
| – 2025 | +$823 | +$1,119 | +$1,942 |
| – 2026 (to November) | +$5,737 | +$2,784 | +$8,520 |
| **Average a month** | $142 | $123 | $265 |
| **Profit factor** | 5.48 | 2.08 | 2.82 |
| **Largest drawdown** | $509 | $903 | $530 |

Worst day -$257, worst month -$233, 14 losing months of 47.

**Expect less in real trading.** The rules were found on this same data after trying many ideas, and 2026 made 68% of the profit. The 8:20 signal is the best of about 1,900 versions, and its target rests on only about 20 trades that reached it. The Asia first-candle rule rests on 26 skipped trades (12 losers, 14 winners, -$253 together).

**With one setting changed (both sessions together):**

| | Trades | Won | Net | Largest drawdown |
|---|---|---|---|---|
| **This version** | 155 | 62% | **+$12,451** | $530 |
| *Trade the 8am momentum* off (New York breakout instead) | 120 | 67% | +$9,808 | $510 |
| No New York trade (Asia only) | 45 | 71% | +$6,675 | $509 |
| Asia first-candle rule off | 181 | 60% | +$12,078 | $950 |
| 8:20 trade: enter at 8:15 | 172 | 59% | +$12,971 | $578 |
| 8:20 trade: enter at 8:25 | 171 | 60% | +$10,564 | $567 |
| 8:20 trade: no target | 155 | 60% | +$11,105 | $734 |
| *Max loss per trade* $350 | 155 | 63% | +$12,980 | $703 |
| *Max loss per trade* $300 | 155 | 63% | +$12,257 | $609 |
| *Max loss per trade* $200 | 155 | 59% | +$10,771 | $631 |
| *Max loss per trade* $150 | 155 | 55% | +$9,593 | $481 |
| Asia *Breakout order works for* 75 (until 21:45) | 166 | 61% | +$12,909 | $817 |
| Asia *Min volume (x average)* 1.2 | 140 | 63% | +$12,035 | $530 |

**Volume is not used, in Asia or New York.** The Asia check in the last row is optional and off (0).

**Maximum Asia range:** *Max opening range (x average)* in **2. Asia**, 4 by default, 0 = off. It grows and shrinks with the market: with an average range of 10 points the maximum is 40. It is only a brake for extreme evenings and changes no trade in this data.

## Results on real data: Asia only, earlier version

These older tests used the volume check (1.2 x), the entry until 21:45 and no limit on the SL.

Five-minute MGC prices for January 2024 to November 2026, 1 lot, after $2.50 commission per lot and slippage ($1 on market entries, $2 on stops and closing at the session end):

| | Trades | Won | Net | Profit factor | Largest drawdown |
|---|---|---|---|---|---|
| **All three years** | 53 | 75% | **+$8,752** | 5.54 | $469 |
| – 2024 | 2 | 0% | -$49 | – | $49 |
| – 2025 | 17 | 76% | +$1,792 | 5.54 | $301 |
| – 2026 (to November) | 34 | 79% | +$7,009 | 5.72 | $469 |
| – buys | 29 | 72% | +$3,818 | 3.42 | $469 |
| – sells | 24 | 79% | +$4,933 | 15.03 | $152 |

**2023, tested afterwards with these exact rules:** 1 trade, +$29. Only 2 evenings all year had a range of 0.40% or more. It shows that the bot stays out of a quiet market (with no minimum range and no volume check, 2023 gives 134 trades and -$1,048), but one trade says nothing about how good its trades are. All four years together: 54 trades, +$8,781, about $187 a month.

What 2024 to 2026 give with one thing changed:

| | Trades | Won | Net | Largest drawdown |
|---|---|---|---|---|
| Without the volume check | 84 | 65% | +$8,687 | $869 |
| Trading on Monday too | 59 | 75% | +$8,746 | $466 |
| Trading New York too | 164 | 58% | +$5,179 | $1,778 |
| Asia MSS entry on | 377 | 38% | +$6,649 | $1,081 |
| No minimum range | 119 | 57% | +$8,169 | $966 |
| First version (fixed 12-point stops, MSS entry, maximum range limits) | 511 | 36% | -$1,857 | $3,711 |

**How to read this:**

* **The bot earns when gold moves a lot and does little when it is quiet.** 2026 made 80% of the profit. The average is $250 a month over all 35 months, $637 in 2026 and $149 in 2025.
* Without the three best trades the total is about $6,210.
* **The fairest test is an earlier version** (0.35% minimum range, order until 21:30, no volume check)**:** its rules were fixed using 2026 prices and then run unchanged on 2025 (+$1,245 on 32 trades) and 2024 (-$164 on 7 trades).
* The 0.40% minimum, the cancel time and the volume check were then chosen using this data, so expect less in real trading. The volume check was the best of about 40 filters; the chance that it is only luck is about 3%. New prices or Sim101 are the real test.
* The data has no prices for 6–15 April 2023, 20–27 May 2023, 22–28 January 2024, 18–24 November 2024 and 12–25 November 2025. One trade was open when a gap began, and is closed here at the last price before it.
* These numbers come from a test engine that runs this file, not from NinjaTrader.

**What the data showed**

* In Asia, opening ranges under 0.40% lost money in each of the three years; the bigger ones made the profit.
* The optional volume check: almost all of the profit came on high volume. The 31 trades the volume check removes lost $65 in total. Limits from 1.0 x to 1.3 x gave a similar profit.
* EMA, VWAP, RSI, ADX and the direction of the days before did not help reliably. A weekly profit target lowered the profit.
* Fixed 12-point and half-range stops sit inside gold's normal movement: a normal 5-minute candle is about 5 points in Asia and 7.5 in New York.
* **Consolidation:** the minimum range and the optional volume check keep the Asia entry out of it. Without them it would take 520 more trades, which lost $5,730 together. Also skipping low ADX, a high Choppiness Index, a low efficiency ratio, narrow Bollinger Bands or a narrow 2-hour range did not reliably help either entry.
* **Skipping breakouts on the first candle**, in this earlier version with the volume check, would cut the Asia losers from 13 to 7 in 2023 to 2026 and the largest drawdown from $469 to $158, but also the profit from $8,781 to $7,665: the 18 trades it skips include 12 winners. On 98 similar breakouts that the range and volume rules skip, the first-candle ones did better than the rest, so it may be luck. Without the volume check it helps more (see above).
* An earlier New York breakout (08:00–08:30, market order) lost $2,322 over the three years. The Asia MSS entry (FVG, breaker, unicorn) lowered the profit, so it is off.
* Moving the stop to breakeven early lowered the result (tested on 2026 only).

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia** | ![Asia buy](asia-breakout-buy.png) | ![Asia sell](asia-breakout-sell.png) |
| **New York 8:20** | ![8:20 buy](newyork-momentum-buy.png) | ![8:20 sell](newyork-momentum-sell.png) |
| **New York breakout (off)** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |

*Real 2026 prices (19 July, 13 August, 5 August, 30 October, 9 July and 27 November), drawn from the strategy's own drawing calls in the test engine. They are not NinjaTrader screenshots, and all six are winning trades picked to show the rules.*

It marks the session start / end, a **box around the whole Asia session** (20:00 to midnight) **and the New York session** (7:00 to 10:00), each from its high to its low, the Asia opening range as a darker box with its high, low and **distance** (*OR range 23.6 points*), entry, **SL and TP with their prices and the session** (*Asia SL 3986.6*, *New York TP 3932.3*), the fill, and a status note at the top left. The Asia box is purple and the New York box orange, without an outline. The New York box is only a drawing: a trade can stay open until 11:00, and the dashed lines mark 8:00 and 11:00. The **New York opening range, 8:00 to 8:20**, is a blue box with its high, low and distance, and its lines run to 10:00. The New York breakout trades it; for the 8:20 trade it is only a mark (*Show New York opening range* in **6. Display**). *New York box: start* and *end*, *Outline around the session boxes* and *Session box opacity (%)* in **6. Display** and the colours *Asia session* and *New York session* in **7. Colours** change that. *Show prices on labels*, *Show Asia session box* and *Show New York session box* in **6. Display** switch them off. **If there is no trade, a label above the session says why**, for example *No Asia entry: buy order 4128.6 was not filled by 21:15* or *No New York entry: the last 60 minutes went the other way* (*Show why there is no entry* in **6. Display**). Everything can be switched off, recoloured or resized in **6. Display** and **7. Colours**.

**Results box (top right):** profit today, this week and this month, the win rate, and how much the bot can still lose today. A day runs from 18:00 to 17:00.

![Results box](results-box.png)

* It counts the closed trades **on this chart**, including the ones the bot replays on the chart's history when you add it. It is not your account's result.
* Profit and win rate are **after commission**. Set your broker's fee in *Commission per lot, buy and sell ($)* in **6. Display**; it is $2.50 by default, as in the backtest.
* *Can still lose today* is before commission, like the daily loss limit itself.
* It updates when a 5-minute candle closes.
* After a winning trade *Can still lose today* is more than $350, because the day's profit is added. One trade still risks at most $250.

**Sound alerts:** a sound and a line in **New → Alerts Log** when a trade opens (with its session, SL and TP), hits TP or SL or is closed by time, and when the daily loss limit is reached. Only in real time, never for old trades on the chart. If you hear nothing, check that NinjaTrader is not muted in the Windows volume mixer.

Neither changes a trade. Switch them off with *Show results box* and *Sound alerts* in **6. Display**.

## Install

1. Copy `MgcIctOrbStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least **40 days** of data (*Days to load*). The averages need them: with fewer than 10 mornings there is no 8:20 trade, and the chart says so. Use the *Merge back adjusted* policy, so that the evenings before a contract change count with their real volume.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

If an older version is already on a chart, remove it and add it again so it picks up the new settings. Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

## Settings

| Group | What is in it |
|---|---|
| **1. Sessions** | session times, *Trade Asia*, *Trade New York breakout*, *Trade on Sunday evening*, *Trade on Monday*, *Stop for the day after a winning trade*, *Daily loss limit*, *Max loss per trade* |
| **1b. Breakout, both sessions** | *Size stop and target to the range*, target size, lots, minimum range for Asia |
| **2. Asia** | range length, how long the order waits, maximum range, *Max opening range (x average)*, *Min volume (x average)*, *Skip breakouts on the first candle*, *Use the MSS entry* and its settings |
| **3a. New York 8am momentum** | on/off, signal and closing time, minimum move, last minutes that must agree, wait before entry, stop, target, lots |
| **3. New York** | (breakout, off) range length, *No entry after*, *Cancel the limit order after (minutes)*, *Only with the direction of the last (minutes)*, minimum range, *Enter at the close (market order)*, maximum range, Asia range filter |
| **4. / 5.** | swings, FVG, breaker and unicorn for the optional MSS entry |

**To go back to the New York breakout version:** *Trade the 8am momentum* off. That is the only change.

**To go back to the older Asia-only version:** *Trade the 8am momentum* and *Trade New York breakout* off, *Skip breakouts on the first candle* off, *Daily loss limit* and *Max loss per trade* 0, Asia *Max opening range (x average)* 0, *Min volume* 1.2 and *Breakout order works for* 75.

**To go back to the version before that:** the same, and *Min volume* 0.

**To go back to the first version:** *Trade the 8am momentum* off, *Skip breakouts on the first candle* off, *Daily loss limit* and *Max loss per trade* 0, Asia *Max opening range (x average)* 0, *Min volume* 0, *Trade New York breakout* on, New York *Opening range (minutes)* 30, *No entry after* 1000, *Cancel the limit order after* 0, *Only with the direction of the last* 0 and *Min opening range* 0, *Trade on Sunday evening* and *Trade on Monday* off, *Stop for the day after a winning trade* on, New York start 830, Asia *Breakout order works for* 30, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
