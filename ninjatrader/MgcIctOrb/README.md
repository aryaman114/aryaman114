# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Opening range breakout on a **5-minute MGC** (Micro Gold) chart, buys and sells. **It trades the Asia session only, at most one trade a day.** New York is built in but off by default, because it did not hold up in testing (see the results). All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

## Entry, SL and target

| | Asia | New York (off by default) |
|---|---|---|
| **Opening range** | 20:00–20:30 | 08:00–08:30 |
| **No trade if** | the range is under **0.40% of the price** (16 points at 4000) | the same |
| **No trade if** | volume from 20:00 to 20:30 is under **1.2 x its average** of the last 20 evenings | – |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell | the same |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback | **market order** right after that close |
| **SL** | the other side of the range | the other side of the range |
| **Target** | as far from the entry as the range is high (1 x range) | the same |
| **Lots** | 1 | 1 |
| **No entry after** | 21:45 (a waiting order is cancelled) | 10:00 |
| **Open trade closed** | 00:00 | 11:00 |

One order a session: if it is not filled or stops out, there is no second one on the other side.

**Examples** (made-up prices)

| | Range | Signal | Entry | SL | Target |
|---|---|---|---|---|---|
| **Asia buy** | 4000–4020 | close at 4023, pullback | 4020 | 4000 | 4040 |
| **Asia sell** | 4000–4020 | close at 3997, pullback | 4000 | 4020 | 3980 |
| **New York buy** | 4000–4020 | close at 4023 | 4023 | 4000 | 4043 |
| **New York sell** | 4000–4020 | close at 3997 | 3997 | 4020 | 3977 |

**How often:** only when gold moves enough. It traded once in 2023 and twice in 2024, and in 2026 about 3 times a month. Weeks or months without a trade are normal.

**Days:** Sunday, Tuesday, Wednesday and Thursday evening. **No trade on Monday.** To change the days, use *Trade on Sunday evening* and *Trade on Monday* in **1. Sessions**. *Trade New York* in the same group turns New York on.

**Weekly loss limit:** after losing $500 in a week (Sunday evening to Friday, closed trades before commission) there is no new trade until the next week. It never triggered in the data below. One trade can still lose more than $500, because the SL depends on the range. After a restart the week is counted again from the trades replayed on the chart, not from your account. Set it in **1. Sessions**; 0 turns it off.

**Risk:** one MGC point is $10 per lot, and the SL is as wide as the range. In the results below that was **$246 for a typical trade, $334 on average and up to $1,072** on one very volatile day; the largest actual loss was $406. To cap it, set *Max opening range (points)* in **2. Asia**: 40 keeps the risk around $400, but lowered the total profit from $8,752 to $3,846.

## Results on real data

Five-minute MGC prices for January 2024 to November 2026, 1 lot, after $2.50 commission per lot and slippage ($1 on market entries, $2 on stops and closing at the session end):

| | Trades | Won | Net | Profit factor | Largest drawdown |
|---|---|---|---|---|---|
| **This bot, all three years** | 53 | 75% | **+$8,752** | 5.54 | $469 |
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
* The 0.40% minimum, the 21:45 cancel time and the volume check were then chosen using this data, so expect less in real trading. The volume check was the best of about 40 filters; the chance that it is only luck is about 3%. New prices or Sim101 are the real test.
* The data has no prices for 6–15 April 2023, 20–27 May 2023, 22–28 January 2024, 18–24 November 2024 and 12–25 November 2025. One trade was open when a gap began, and is closed here at the last price before it.
* These numbers come from a test engine that runs this file, not from NinjaTrader.

**What the data showed**

* In Asia, opening ranges under 0.40% lost money in each of the three years; the bigger ones made the profit.
* Almost all of the profit came on high volume: the 31 trades the volume check removes lost $65 in total. Limits from 1.0 x to 1.3 x gave a similar profit.
* EMA, VWAP, RSI, ADX and the direction of the days before did not help reliably. A weekly profit target lowered the profit.
* Fixed 12-point and half-range stops sit inside gold's normal movement: a normal 5-minute candle is about 5 points in Asia and 7.5 in New York.
* New York lost $2,322 over the three years with these rules, so it is off. The Asia MSS entry (FVG, breaker, unicorn) lowered the profit, so it is off too.
* Moving the stop to breakeven early lowered the result (tested on 2026 only).

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia** | ![Asia buy](asia-breakout-buy.png) | ![Asia sell](asia-breakout-sell.png) |
| **New York (off by default)** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |

*Real 2026 prices (19 July, 24 June, 10 June and 12 November), drawn from the strategy's own drawing calls in the test engine. They are not NinjaTrader screenshots, and all four are winning trades picked to show the rules.*

It marks the session start / end, opening range, entry, **SL and TP**, the fill, and a status note at the top left. On a skipped day only the session start / end is drawn, and the status note gives the reason. Everything can be switched off, recoloured or resized in **6. Display** and **7. Colours**.

## Install

1. Copy `MgcIctOrbStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least **40 days** of data (*Days to load*). The volume average needs them: with fewer than 10 evenings the bot does not trade and says so. Use the *Merge back adjusted* policy, so that the evenings before a contract change count with their real volume.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

If an older version is already on a chart, remove it and add it again so it picks up the new settings. Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

## Settings

| Group | What is in it |
|---|---|
| **1. Sessions** | session times, *Trade Asia*, *Trade New York*, *Trade on Sunday evening*, *Trade on Monday*, *Stop for the day after a winning trade*, *Weekly loss limit* |
| **1b. Breakout, both sessions** | *Size stop and target to the range*, target size, lots, minimum range |
| **2. Asia** | range length, how long the order waits, maximum range, *Min volume (x average)*, *Use the MSS entry* and its settings |
| **3. New York** | range length, last entry time, *Enter at the close (market order)*, maximum range, Asia range filter |
| **4. / 5.** | swings, FVG, breaker and unicorn for the optional MSS entry |

**To go back to the previous version:** *Min volume* 0, *Weekly loss limit* 0.

**To go back to the first version:** *Min volume* 0, *Weekly loss limit* 0, *Trade New York* on, *Trade on Sunday evening* and *Trade on Monday* off, *Stop for the day after a winning trade* on, New York start 830, Asia *Breakout order works for* 30, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
