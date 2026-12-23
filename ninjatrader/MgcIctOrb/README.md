# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

An **opening range breakout** on a **5-minute MGC** (Micro Gold) chart, buys and sells, in the **Asia** and the **New York** session, at most one trade each a day. An **8am momentum trade** can replace the New York breakout; it is built in but off by default. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

**In testing the New York breakout lost money and the 8am momentum trade made money** (see the results). To use the 8am trade instead, turn on *Trade the 8am momentum* in **3a. New York 8am momentum**.

## Entry, SL and target: breakout

| | Asia | New York |
|---|---|---|
| **Opening range** | 20:00–20:30 | 08:00–08:20 |
| **No trade if** | the range is under **0.40% of the price** (16 points at 4000) | the range is under **0.20% of the price** (8 points at 4000) |
| **No trade if** | the range is over **4 x its average** of the last 20 evenings | – |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell | the same, up to 08:45 |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback | the same |
| **SL** | the other side of the range, but at most $250 (25 points) from the entry | the same |
| **Target** | as far from the entry as the range is high (1 x range) | the same |
| **Lots** | 1 | 1 |
| **Order cancelled** | at 21:15 | **20 minutes** after it was sent |
| **Open trade closed** | 00:00 | 11:00 |

One order a session: if it is not filled or stops out, there is no second one on the other side.

**Optional, off by default:** *Skip breakouts on the first candle* in **2. Asia**. When it is on, there is no Asia trade that evening if the candle from 20:30 to 20:35 already closes outside the range.

## Entry, SL and target: 8am momentum (off by default)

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

Turn it on with *Trade the 8am momentum* in **3a. New York 8am momentum**. *Wait before entry (minutes)* 0 enters at 08:00 again, *Target (x stop)* 0 removes the target. While it is on, the New York breakout does not trade.

## Both entries

**Breakout examples** (made-up prices)

| | Range | Signal | Entry | SL | Target |
|---|---|---|---|---|---|
| **Asia buy** | 4000–4020 | close at 4023, pullback | 4020 | 4000 | 4040 |
| **Asia sell** | 4000–4020 | close at 3997, pullback | 4000 | 4020 | 3980 |
| **New York buy** | 4000–4015 | close at 4018, pullback | 4015 | 4000 | 4030 |
| **New York sell** | 4000–4015 | close at 3997, pullback | 4000 | 4015 | 3985 |

**How often:** New York about 3 to 4 times a month. Asia only when gold moves enough: it traded once in 2023 and twice in 2024, and in 2026 about 3 times a month. Weeks or months without a trade are normal.

**Days:** Asia on Sunday, Tuesday, Wednesday and Thursday evening, New York on Tuesday to Friday. **No trade on Monday.** To change the days, use *Trade on Sunday evening* and *Trade on Monday* in **1. Sessions**. *Trade New York* in the same group turns the New York breakout off.

**Daily loss limit: $350** for the whole trading day (18:00 to 17:00), all lots together, before commission. Set it in **1. Sessions**; 0 turns it off.

* If a trade's normal SL risks more than is left for the day, the SL is moved closer. The chart then shows *SL (daily limit)*.
* If the Asia trade loses, the New York trade can still be taken, but only with what is left: after a $200 loss it can lose $150. If less than $35 (10%) is left, there is no New York trade.
* Slippage and commission come on top, so a full day's loss is about $357.
* With 2 lots set this to 700 and *Max loss per trade* to 500, with 3 lots to 1050 and 750. Otherwise the SL becomes much tighter than tested.
* After a restart the day is counted from the trades replayed on the chart, not from your account.

**Max loss per trade: $250** (25 points with 1 lot), also all lots together and before commission. Set it with *Max loss per trade ($)* in **1. Sessions**; 0 = off. If the normal SL risks more, it is moved closer to the entry, and the chart shows *SL (max loss)*. The target stays where it was. This happens often when gold moves a lot. The real entry price can differ a little from the price the SL was worked out from, so the risk can end up a few dollars above $250.

There is no weekly loss limit.

**Risk without the limits, 8am momentum:** the SL was about $192 for a typical trade, but **$435 in 2026** and up to $1,147; the largest loss was $476.

**Risk without the limits, Asia:** one MGC point is $10 per lot, and the SL is as wide as the range. In the results below that was **$246 for a typical trade, $334 on average and up to $1,072** on one very volatile day; the largest actual loss was $406. To cap it, set *Max opening range (points)* in **2. Asia**: 40 keeps the risk around $400, but lowered the total profit from $8,752 to $3,846.

## Results on real data: this version, 2023 to November 2026

1 lot, after $2.50 commission per lot and slippage ($2 on stops and closing at the session end):

| | Asia | New York breakout | Both |
|---|---|---|---|
| **Trades** | 71 | 167 | 238 |
| **Won** | 65% | 49% | 53% |
| **Net** | +$6,421 | **-$593** | **+$5,828** |
| – 2023 | +$29 | -$272 | -$243 |
| – 2024 | +$92 | +$52 | +$144 |
| – 2025 | +$1,047 | +$272 | +$1,319 |
| – 2026 (to November) | +$5,253 | -$644 | +$4,609 |
| **Average a month** | $137 | -$13 | $124 |
| **Profit factor** | 2.62 | 0.94 | 1.41 |
| **Largest drawdown** | $1,181 | $1,840 | $1,363 |

With the 8am momentum trade instead of the New York breakout: +$12,078, 60% won, drawdown $950 (next table).

New York breakout with other minimum ranges: 0 (every breakout) -$4,288 on 449 trades, 0.30% -$346 on 75 trades, 0.40% -$1,113 on 36 trades. Other waiting times (5 to 45 minutes), targets of 1.5 and 2 x the range and opening ranges of 15 and 30 minutes lost money too.

## Results on real data: Asia and the 8am momentum trade, 2023 to November 2026

*All numbers from here on are with the 8am momentum trade instead of the New York breakout.*

1 lot, after $2.50 commission per lot and slippage ($1 on market entries, $1–2 on exits that are not a target):

| | Asia breakout | 8am momentum | Both |
|---|---|---|---|
| **Trades** | 71 | 110 | 181 |
| **Won** | 65% | 57% | 60% |
| **Losing trades** | 25 | 47 | 72 |
| **Net** | +$6,421 | +$5,657 | **+$12,078** |
| – 2023 | +$29 | +$842 | +$871 |
| – 2024 | +$92 | +$1,033 | +$1,125 |
| – 2025 | +$1,047 | +$1,119 | +$2,166 |
| – 2026 (to November) | +$5,253 | +$2,663 | +$7,917 |
| **Average a month** | $137 | $120 | $257 |
| **Profit factor** | 2.62 | 2.03 | 2.28 |
| **Largest drawdown** | $1,181 | $903 | $950 |
| **Losing months (of 47)** | 4 | 15 | 14 |
| **Worst day** | -$254 | -$257 | -$358 |

**Volume is not used, in Asia or New York.** An optional check for Asia is in **2. Asia**: *Min volume (x average)*, 0 = off. With 1.2 the opening range needs 1.2 x its average volume of the last 20 evenings; that gives 157 trades, 62% won, +$12,159 and a largest drawdown of $573.

**Asia entry until 21:15:** *Breakout order works for (minutes)* in **2. Asia**, 45 by default. 75 (until 21:45) gives +$12,698 with 193 trades and a largest drawdown of $1,071. The best entries come after 20:45, so do not make it much shorter.

**Maximum Asia range:** *Max opening range (x average)* in **2. Asia**, 4 by default, 0 = off. It grows and shrinks with the market: with an average range of 10 points the maximum is 40. It is only a brake for extreme evenings. With the entry until 21:15 it changes no trade in this data. Smaller values cost money (tested with the volume check, the entry until 21:45 and a maximum loss of $350 a trade: 4 x +$13,624, 3 x +$12,228, 2 x +$11,024), because large ranges made most of the profit.

**Size of the SL:** change *Max loss per trade ($)* in **1. Sessions**. $250 costs $385 of the profit over almost four years against $350, but one loss is up to $100 smaller and the drawdown was smaller too.

| Largest SL, 1 lot | Net | Won | Largest drawdown |
|---|---|---|---|
| $350, 35 points | +$12,463 | 61% | $1,427 |
| $300, 30 points | +$11,866 | 61% | $1,227 |
| **$250, 25 points (default)** | **+$12,078** | 60% | $950 |
| $200, 20 points | +$10,726 | 58% | $826 |
| $150, 15 points | +$9,576 | 54% | $744 |
| $100, 10 points | +$4,935 | 41% | $999 |

**What the daily loss limit and the 8am target change** (tested without the maximum Asia range, with a maximum loss of $350 a trade the volume check and the Asia entry until 21:45):

| | Net | Won | Losing trades | Largest drawdown | Worst day |
|---|---|---|---|---|---|
| **Both on** | **+$13,944** | 64% | 59 | $573 | -$358 |
| No daily loss limit | +$15,170 | 66% | 56 | $704 | -$476 |
| No 8am target | +$13,005 | 63% | 61 | $791 | -$358 |
| Neither | +$14,231 | 65% | 58 | $791 | -$476 |

**The 8am target rests on few trades.** Only 20 trades reached it: 11 earned more than they would have without it, 9 earned less, and most of the gain comes from two of them. It also earned more at the other waiting times tested (8:05 to 8:35), but expect a small gain at best.

*The numbers from here on are without the daily loss limit and without the 8am target.*

**Why the 8am entry waits until 8:20:** entering at 8:00 instead gave 255 trades, 114 losing ones, +$6,025 and a drawdown of $2,357. Waiting removes more losers than winners and costs a little profit. Waiting until 8:10, 8:15, 8:25 or 8:30 also made money in every year, but less than 8:20 ($3,700 to $4,500, drawdown about $1,000 to $1,150), so expect something nearer to that. 8:40 did not work.

**The 8am entry is far less proven than Asia.** The signal is the best of about 1,900 versions of 10 entry ideas, and the 8:20 wait was chosen on the same data afterwards, so part of its result is probably luck. It is in the market during the 08:30 news. Try it on Sim101 first.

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
* **Skipping breakouts on the first candle** would cut the Asia losers from 13 to 7 in 2023 to 2026 and the largest drawdown from $469 to $158, but also the profit from $8,781 to $7,665: the 18 trades it skips include 12 winners. On 98 similar breakouts that the range and volume rules skip, the first-candle ones did better than the rest, so it may be luck. It is off by default; compare both on Sim101.
* An earlier New York breakout (08:00–08:30, market order) lost $2,322 over the three years. The Asia MSS entry (FVG, breaker, unicorn) lowered the profit, so it is off.
* Moving the stop to breakeven early lowered the result (tested on 2026 only).

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia** | ![Asia buy](asia-breakout-buy.png) | ![Asia sell](asia-breakout-sell.png) |
| **8am momentum (off by default)** | ![8am buy](newyork-momentum-buy.png) | ![8am sell](newyork-momentum-sell.png) |
| **New York breakout** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |

*Real 2026 prices (19 July, 24 June, 5 August, 30 October, 9 July and 27 November), drawn from the strategy's own drawing calls in the test engine. They are not NinjaTrader screenshots, and all six are winning trades picked to show the rules.*

It marks the session start / end, a **box around the whole Asia session** (20:00 to midnight) **and the New York session** (7:00 to 10:00), each from its high to its low, the Asia opening range as a darker box with its high, low and **distance** (*OR range 23.6 points*), entry, **SL and TP with their prices and the session** (*Asia SL 3986.6*, *New York TP 3932.3*), the fill, and a status note at the top left. The Asia box is purple and the New York box orange, without an outline. The New York box is only a drawing: a trade can stay open until 11:00, and the dashed lines mark 8:00 and 11:00. The **New York opening range, 8:00 to 8:20**, is a blue box with its high, low and distance, and its lines run to 10:00. The New York breakout trades it; for the 8am momentum trade it is only a mark (*Show New York opening range* in **6. Display**). *New York box: start* and *end*, *Outline around the session boxes* and *Session box opacity (%)* in **6. Display** and the colours *Asia session* and *New York session* in **7. Colours** change that. *Show prices on labels*, *Show Asia session box* and *Show New York session box* in **6. Display** switch them off. **If there is no trade, a label above the session says why**, for example *No Asia entry: buy order 4128.6 was not filled by 21:15* or *No New York entry: no candle closed outside the range by 8:45* (*Show why there is no entry* in **6. Display**). Everything can be switched off, recoloured or resized in **6. Display** and **7. Colours**.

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
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least **40 days** of data (*Days to load*). The averages need them. Use the *Merge back adjusted* policy, so that the evenings before a contract change count with their real volume.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

If an older version is already on a chart, remove it and add it again so it picks up the new settings. Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

## Settings

| Group | What is in it |
|---|---|
| **1. Sessions** | session times, *Trade Asia*, *Trade New York*, *Trade on Sunday evening*, *Trade on Monday*, *Stop for the day after a winning trade*, *Daily loss limit*, *Max loss per trade* |
| **1b. Breakout, both sessions** | *Size stop and target to the range*, target size, lots, minimum range for Asia |
| **2. Asia** | range length, how long the order waits, maximum range, *Max opening range (x average)*, *Min volume (x average)*, *Skip breakouts on the first candle*, *Use the MSS entry* and its settings |
| **3a. New York 8am momentum** | on/off, signal and closing time, minimum move, last minutes that must agree, wait before entry, stop, target, lots |
| **3. New York** | range length, *No entry after*, *Cancel the limit order after (minutes)*, minimum range, *Enter at the close (market order)*, maximum range, Asia range filter |
| **4. / 5.** | swings, FVG, breaker and unicorn for the optional MSS entry |

**To go back to the version with the 8am trade:** *Trade the 8am momentum* on. That is the only change.

**To go back to Asia only:** *Trade New York* off, *Daily loss limit* and *Max loss per trade* 0, Asia *Max opening range (x average)* 0, *Min volume* 1.2 and *Breakout order works for* 75.

**To go back to the version before that:** the same, and *Min volume* 0.

**To go back to the first version:** *Trade the 8am momentum* off, *Daily loss limit* and *Max loss per trade* 0, Asia *Max opening range (x average)* 0, *Min volume* 0, *Trade New York* on, New York *Opening range (minutes)* 30, *No entry after* 1000, *Cancel the limit order after* 0 and *Min opening range* 0, *Trade on Sunday evening* and *Trade on Monday* off, *Stop for the day after a winning trade* on, New York start 830, Asia *Breakout order works for* 30, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
