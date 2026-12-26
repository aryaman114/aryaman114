# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

For a **5-minute MGC** (Micro Gold) chart, buys and sells, at most one Asia and one New York trade a day. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

1. **Asia opening range breakout**, limit order between 20:30 and 21:30
2. **New York 8:20 entry**, limit order
3. **New York breakout**, limit order, on mornings without an 8:20 order

*Trade Asia*, *Trade New York breakout* and *Trade New York 8:20 entry* in **1. Sessions** switch each one on or off.

## Asia: opening range breakout

| | Rule |
|---|---|
| **Opening range** | 20:00–20:30 |
| **No trade if** | the range is under **0.40% of the price** (16 points at 4000) or over **4 x its average** of the last 20 evenings |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell |
| **No trade if** | the first candle, 20:30–20:35, already closes outside the range |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback |
| **SL** | the other side of the range, but at most **$350 for both lots** (17.5 points) from the entry |
| **Target** | as far from the entry as the range is high (1 x range) |
| **Lots** | **2** |
| **Order cancelled** | at 21:30 |
| **Open trade closed** | 00:00 |

One order an evening: if it is not filled or stops out, there is no second one on the other side. *Skip breakouts on the first candle* in **2. Asia** switches the first-candle rule off.

## New York: opening range breakout

| | Rule |
|---|---|
| **Opening range** | 08:00–08:20 |
| **No trade if** | the range is under **0.20% of the price** (8 points at 4000) |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell. The last candle that counts closes at 08:40 |
| **Direction** | only a buy if gold rose from 06:00 to 08:00, only a sell if it fell. A first breakout the other way means no trade |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback |
| **SL** | the other side of the range, but at most $250 (25 points) from the entry |
| **Target** | 1 x range |
| **Lots** | 1 |
| **Order cancelled** | after 20 minutes |
| **Open trade closed** | 11:00 |

It trades Tuesday to Friday, on mornings without an 8:20 order. With *Trade New York 8:20 entry* off it can trade every morning. *Trade New York breakout* in **1. Sessions** switches it off.

## New York: 8:20 entry

On by default. Switch it off with *Trade New York 8:20 entry* in **1. Sessions**.

| | Rule |
|---|---|
| **Signal** | once, at 08:00 |
| **Signal only if** | gold has moved at least **3 average candles** since 18:00 |
| **And** | the last hour (07:00–08:00) went the **same way** |
| **Side** | buy if gold is up since 18:00, sell if it is down |
| **Entry** | **limit order at 08:20, at the price of that moment**, only if price is further in that direction than at 08:00. Otherwise no 8:20 trade |
| **Order cancelled** | after 20 minutes. Then there is no New York trade that day |
| **SL** | **6 average candles** from the entry, but at most $250 (25 points) |
| **Target** | **1.25 x the normal SL distance** (7.5 average candles) |
| **Closed at** | 11:00 |
| **Lots** | 1 |

*Average candle* is the average height of the 5-minute candles from 07:00 to 11:00 on the last 10 mornings, so the SL grows and shrinks with the market. If it is 4 points, gold must have moved 12 points, the SL is 24 points ($240) and the target 30 points.

**Example** (made-up prices): gold is up since 18:00 and the last hour rose, 4000 at 08:00. At 08:20 it is 4004: buy limit at 4004, SL 3980, target 4034. If it is 3999 at 08:20, there is no 8:20 trade.

Its other settings are in **3a. New York 8:20 entry**. *Cancel the limit order after (minutes)* 0 makes it a market order, *Wait before entry (minutes)* 0 enters at 08:00, *Target (x stop)* 0 removes the target.

## All entries

**Breakout examples** (made-up prices)

| | Range | Signal | Entry | SL | Target |
|---|---|---|---|---|---|
| **Asia buy** | 4000–4020 | close at 4023, pullback | 4020 | 4002.5 | 4040 |
| **Asia sell** | 4000–4020 | close at 3997, pullback | 4000 | 4017.5 | 3980 |
| **New York buy** | 4000–4015 | close at 4018, pullback | 4015 | 4000 | 4030 |
| **New York sell** | 4000–4015 | close at 3997, pullback | 4000 | 4015 | 3985 |

The Asia range here is 20 points, so with 2 lots the SL is moved from 20 to 17.5 points ($350).

**How often:** New York 3 to 4 times a month (1 to 2 times with the 8:20 entry off). Asia only when gold moves enough: it did not trade in 2023, once in 2024, and in 2026 about 3 times a month. Weeks or months without a trade are normal.

**Days:** Asia on Sunday, Tuesday, Wednesday and Thursday evening, New York on Tuesday to Friday. **No trade on Monday.** To change the days, use *Trade on Sunday evening* and *Trade on Monday* in **1. Sessions**. To switch New York off completely, turn off both *Trade New York breakout* and *Trade New York 8:20 entry*.

**Daily loss limit: $350** for the whole trading day (18:00 to 17:00), all lots together, before commission. Set it in **1. Sessions**; 0 turns it off.

* If a trade's normal SL risks more than is left for the day, the SL is moved closer. The chart then shows *SL (daily limit)*.
* If the Asia trade loses, the New York trade can still be taken, but only with what is left: after a $200 loss it can lose $150. If less than $35 (10%) is left, there is no New York trade. A full SL in Asia ($350) uses up the whole day.
* Slippage and commission come on top, so a full day's loss is about $360.
* Raise the limits together with the lots, otherwise the SL becomes tighter than tested. Double the lots (4 in Asia, 2 in New York) need 700 here, 700 for an Asia trade and 500 for a New York trade.
* After a restart the day is counted from the trades replayed on the chart, not from your account.

**Max loss per trade: $350 in Asia** (17.5 points with 2 lots) **and $250 in New York** (25 points with 1 lot), all lots together and before commission. Set them with *Max loss per Asia trade ($)* and *Max loss per New York trade ($)* in **1. Sessions**; 0 = off. If the normal SL risks more, it is moved closer to the entry, and the chart shows *SL (max loss)*. The target stays where it was. In Asia this is normal: it happened on 38 of the 45 trades below. The real entry price can differ a little from the price the SL was worked out from, so the risk can end up a few dollars higher.

**Lots:** *Asia: lots* and *New York breakout: lots* in **1b**, *Lots* for the 8:20 entry in **3a**.

There is no weekly loss limit.

**Risk without the limits, Asia:** one MGC point is $10 per lot, and the SL is as wide as the range. In the results below that was **$246 for a typical trade, $334 on average and up to $1,072** on one very volatile day; the largest actual loss was $406. To cap it, set *Max opening range (points)* in **2. Asia**: 40 keeps the risk around $400, but lowered the total profit from $8,752 to $3,846.

## Newest change: Asia until 21:30, 8:20 entry on

Two defaults changed, no new rule: the Asia order waits until **21:30** (was 21:15), and the **8:20 entry is on** (was off). SL, targets, lots and the $350 daily loss limit are the same.

**Goal: 60 to 100 points a month.** A point here is one point on one lot, $10, so 10 points with 2 lots count as 20. After costs, January to 24 December 2026:

| 2026 | Jan | Feb | Mar | Apr | May | Jun | Jul | Aug | Sep | Oct | Nov | Dec | **Average** | **Middle month** |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| **This version** | 320 | 287 | 79 | 22 | 25 | 85 | 149 | 106 | 69 | -3 | 193 | -79 | **104** | **82** |
| Version before | 405 | 147 | 24 | 22 | 9 | 74 | 63 | 46 | 54 | -13 | 106 | 10 | 79 | 50 |

| 2026 | Trades | Won | Points | Profit factor | Largest drawdown | Months with 60 or more | Losing months |
|---|---|---|---|---|---|---|---|
| **This version** | 89 | 61% | **+1,254** | 2.66 | 101 | 8 of 12 | 2 |
| Version before | 64 | 62% | +948 | 2.98 | 77 | 5 of 12 | 1 |
| This version, Asia with 1 lot and $250 | 90 | 62% | +837 | 2.50 | 87 | 6 of 12 | 2 |

**These are not MGC prices.** They are gold prices from Binance (XAUUSDT perpetual), because the MGC files were not available for this test. The version before made +938 points there from January to November and +1,220 on real MGC prices. Run this version in the Strategy Analyzer on MGC before you use it.

**Read this first:**

* **60 to 100 points is an average for a year in which gold moves a lot, not a promise.** On real MGC prices the version before, with the 8:20 entry on, made about 4 points a month in 2023, 13 in 2024, 26 in 2025 and 134 in 2026. On a gold token (PAXG) this version lost in 2021, 2022 and 2023.
* **The later Asia time rests on 6 extra trades** in 2026: 4 winners, 2 losers, +179 points, and one of them made 152. On real MGC prices waiting until 21:45 also made a little more than 21:15 (+$458 in four years with 1 Asia lot), with a larger drawdown ($669 against $510).
* **The 8:20 entry is the weaker part**: 54% won in 2026, and it caused the December loss. On real MGC prices it added $5,155 in four years, with 16 losing months instead of 10.
* About 150 settings were compared for this, so expect less in real trading. Without the three best trades 2026 gives 759 points.

**Tested and not used:** range breakouts at 25 other times of the day (nearly all lost, none held up in both tests), 8:20-style entries at 13 other times, holding Asia trades past midnight, larger targets, smaller minimum ranges, the MSS entry and Monday trades.

## Results on real MGC data: the version before, 2023 to November 2026

With the Asia order until 21:15. "The version before" is the third column; the last column has the 8:20 entry on, like this version.

2 lots in Asia and 1 in New York, after $2.50 commission per lot and slippage ($2 per lot on stops and closing at the session end):

| | Asia (2 lots) | New York breakout | **Version before** | With the 8:20 entry on |
|---|---|---|---|---|
| **Trades** | 45 | 75 | 120 | 208 |
| **Losing trades** | 15 | 27 | 42 | 79 |
| **Won** | 67% | 64% | 65% | 62% |
| **Net** | +$11,667 | +$3,134 | **+$14,801** | +$19,956 |
| – 2023 | $0 | +$88 | +$88 | +$493 |
| – 2024 | +$229 | +$374 | +$604 | +$1,569 |
| – 2025 | +$1,646 | +$260 | +$1,906 | +$3,111 |
| – 2026 (to November) | +$9,792 | +$2,411 | +$12,203 | +$14,783 |
| **Average a month** | $248 | $67 | $315 | $425 |
| **Middle month** | $0 | $0 | $55 | $99 |
| **Profit factor** | 4.32 | 2.04 | 3.27 | 2.86 |
| **Largest drawdown** | $718 | $509 | $718 | $871 |
| **Worst day** | -$359 | -$254 | -$359 | -$359 |
| **Worst month** | -$626 | -$256 | -$378 | -$446 |
| **Losing months of 47** | 4 | 13 | 10 | 16 |

**The second Asia lot** does not make the entries better: it earns more because it risks more. It added $4,993 on only 45 trades, 81% of it in 2026, and nothing in 2023.

**The 8:20 entry** would add $5,155 and 88 trades, with more losing months. Its limit order filled on 106 of 110 mornings; the 4 missed trades were winners. A limit order that price only touches counts as not filled here.

**Expect less in real trading.** The rules were found on this same data after trying many ideas, and 2026 made 82% of the profit. The New York breakout made $2,909 in the odd months and only $225 in the even ones, so it is the least certain part. The Asia first-candle rule rests on 26 skipped trades (12 losers, 14 winners, -$253 together with 1 lot). The 8:20 signal is the best of about 1,900 versions, and its target rests on only about 20 trades that reached it.

**With one setting changed in the version before (all entries together):**

| | Trades | Won | Net | Largest drawdown |
|---|---|---|---|---|
| **Version before** | 120 | 65% | **+$14,801** | $718 |
| *Trade New York 8:20 entry* on | 208 | 62% | +$19,956 | $871 |
| The same, market order at 8:20 | 212 | 63% | +$20,518 | $777 |
| No New York trade (Asia only) | 45 | 67% | +$11,667 | $718 |
| Asia 1 lot, *Max loss per Asia trade* $250 | 120 | 67% | +$9,808 | $510 |
| *Max loss per Asia trade* $250, 2 lots | 120 | 62% | +$10,957 | $652 |
| *Max loss per Asia trade* $300, 2 lots | 120 | 63% | +$13,745 | $698 |
| *Max loss per Asia trade* and *Daily loss limit* $500 | 120 | 67% | +$16,483 | $1,018 |
| Asia first-candle rule off | 146 | 62% | +$14,817 | $1,171 |
| New York minimum range 0.15% | 175 | 56% | +$13,927 | $836 |
| New York minimum range 0.25% | 95 | 66% | +$14,581 | $757 |
| New York order works 10 minutes | 105 | 63% | +$13,545 | $718 |
| New York order works 40 minutes | 128 | 66% | +$15,103 | $718 |
| *Max loss per New York trade* $350 | 120 | 65% | +$14,701 | $718 |
| *Max loss per New York trade* $200 | 120 | 64% | +$14,463 | $718 |
| *Max loss per New York trade* $150 | 120 | 63% | +$14,338 | $718 |

**Volume is not used, in Asia or New York.** An Asia check, *Min volume (x average)* in **2. Asia**, is optional and off (0).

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
| **New York breakout** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |
| **New York 8:20** | ![8:20 buy](newyork-momentum-buy.png) | ![8:20 sell](newyork-momentum-sell.png) |

*Real 2026 prices (19 July, 13 August, 9 July, 27 November, 5 August and 30 October), drawn from the strategy's own drawing calls in the test engine. They are not NinjaTrader screenshots, and all six are winning trades picked to show the rules.*

It marks the session start / end, a **box around the whole Asia session** (20:00 to midnight) **and the New York session** (7:00 to 10:00), each from its high to its low, the Asia opening range as a darker box with its high, low and **distance** (*OR range 23.6 points*), entry, **SL and TP with their prices and the session** (*Asia SL 3992.7*, *New York TP 3932.3*), the fill, and a status note at the top left. The Asia box is purple and the New York box orange, without an outline. The New York box is only a drawing: a trade can stay open until 11:00, and the dashed lines mark 8:00 and 11:00. The **New York opening range, 8:00 to 8:20**, is a blue box with its high, low and distance, and its lines run to 10:00. The New York breakout trades it; the 8:20 entry does not use it (*Show New York opening range* in **6. Display**). *New York box: start* and *end*, *Outline around the session boxes* and *Session box opacity (%)* in **6. Display** and the colours *Asia session* and *New York session* in **7. Colours** change that. *Show prices on labels*, *Show Asia session box* and *Show New York session box* in **6. Display** switch them off. **If there is no trade, a label above the session says why**, for example *No Asia entry: buy order 4128.6 was not filled by 21:30* or *No New York entry: sell order 3500.0 was not filled in 20 minutes*. With the 8:20 entry on there are two lines for New York (*Show why there is no entry* in **6. Display**). Everything can be switched off, recoloured or resized in **6. Display** and **7. Colours**.

**Results box (top right):** profit today, this week and this month, the win rate, and how much the bot can still lose today. A day runs from 18:00 to 17:00.

![Results box](results-box.png)

* It counts the closed trades **on this chart**, including the ones the bot replays on the chart's history when you add it. It is not your account's result.
* Profit and win rate are **after commission**. Set your broker's fee in *Commission per lot, buy and sell ($)* in **6. Display**; it is $2.50 by default, as in the backtest.
* *Can still lose today* is before commission, like the daily loss limit itself.
* It updates when a 5-minute candle closes.
* After a winning trade *Can still lose today* is more than $350, because the day's profit is added. One trade still risks at most $350 in Asia and $250 in New York.

**Sound alerts:** a sound and a line in **New → Alerts Log** when a trade opens (with its session, SL and TP), hits TP or SL or is closed by time, and when the daily loss limit is reached. Only in real time, never for old trades on the chart. If you hear nothing, check that NinjaTrader is not muted in the Windows volume mixer.

Neither changes a trade. Switch them off with *Show results box* and *Sound alerts* in **6. Display**.

## Install

1. Copy `MgcIctOrbStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least **40 days** of data (*Days to load*). The averages need them: the Asia range limit looks back 20 evenings, and with fewer than 10 mornings there is no 8:20 entry. Use the *Merge back adjusted* policy, so that the evenings before a contract change count with their real volume.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

If an older version is already on a chart, remove it and add it again so it picks up the new settings. Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

## Settings

| Group | What is in it |
|---|---|
| **1. Sessions** | session times, *Trade Asia*, *Trade New York breakout*, *Trade New York 8:20 entry*, *Trade on Sunday evening*, *Trade on Monday*, *Stop for the day after a winning trade*, *Daily loss limit*, *Max loss per Asia trade*, *Max loss per New York trade* |
| **1b. Breakout, both sessions** | *Size stop and target to the range*, target size, *Asia: lots*, *New York breakout: lots*, minimum range for Asia |
| **2. Asia** | range length, how long the order waits, maximum range, *Max opening range (x average)*, *Min volume (x average)*, *Skip breakouts on the first candle*, *Use the MSS entry* and its settings |
| **3a. New York 8:20 entry** | signal and closing time, minimum move, last minutes that must agree, wait before entry, *Cancel the limit order after (minutes)*, stop, target, lots |
| **3. New York** | breakout: range length, *No entry after*, *Cancel the limit order after (minutes)*, *Only with the direction of the last (minutes)*, minimum range, *Enter at the close (market order)*, maximum range, Asia range filter |
| **4. / 5.** | swings, FVG, breaker and unicorn for the optional MSS entry |

**To go back to 1 lot in Asia:** *Asia: lots* 1 and *Max loss per Asia trade* 250.

**To use the version before this one:** *Trade New York 8:20 entry* off and Asia *Breakout order works for* 45.

**To go back to the older Asia-only version:** *Trade New York breakout* and *Trade New York 8:20 entry* off, *Skip breakouts on the first candle* off, *Asia: lots* 1, *Daily loss limit* and both *Max loss* settings 0, Asia *Max opening range (x average)* 0, *Min volume* 1.2 and *Breakout order works for* 75.

**To go back to the version before that:** the same, and *Min volume* 0.

**To go back to the first version:** *Trade New York 8:20 entry* off, *Skip breakouts on the first candle* off, *Asia: lots* 1, *Daily loss limit* and both *Max loss* settings 0, Asia *Max opening range (x average)* 0, *Min volume* 0, *Trade New York breakout* on, New York *Opening range (minutes)* 30, *No entry after* 1000, *Cancel the limit order after* 0, *Only with the direction of the last* 0 and *Min opening range* 0, *Trade on Sunday evening* and *Trade on Monday* off, *Stop for the day after a winning trade* on, New York start 830, Asia *Breakout order works for* 30, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
