# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Opening range breakout on a **5-minute MGC** (Micro Gold) chart, buys and sells. **It trades the Asia session only, at most one trade a day.** New York is built in but off by default, because it did not hold up in testing (see the results). All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

## Entry, SL and target

| | Asia | New York (off by default) |
|---|---|---|
| **Opening range** | 20:00–20:30 | 08:00–08:30 |
| **No trade if** | the range is under **0.40% of the price** (16 points at 4000) | the same |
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

**How often:** only when gold moves enough. In 2024 it traded 3 times all year, in 2026 about 5 times a month. Weeks or months without a trade are normal.

**Days:** Sunday, Tuesday, Wednesday and Thursday evening. **No trade on Monday.** To change the days, use *Trade on Sunday evening* and *Trade on Monday* in **1. Sessions**. *Trade New York* in the same group turns New York on.

**Risk:** one MGC point is $10 per lot, and the SL is as wide as the range. In the results below that was **$244 for a typical trade, $308 on average and up to $1,072** on one very volatile day; the largest actual loss was $406. To cap it, set *Max opening range (points)* in **2. Asia**: 40 keeps the risk around $400, but lowered the total profit from $8,687 to $3,925.

## Results on real data

Five-minute MGC prices for January 2024 to November 2026, 1 lot, after $2.50 commission per lot and slippage ($1 on market entries, $2 on stops and closing at the session end):

| | Trades | Won | Net | Profit factor | Largest drawdown |
|---|---|---|---|---|---|
| **This bot, all three years** | 84 | 65% | **+$8,687** | 3.16 | $869 |
| – 2024 | 3 | 33% | +$66 | 2.34 | $49 |
| – 2025 | 21 | 76% | +$1,756 | 3.74 | $301 |
| – 2026 (to November) | 60 | 63% | +$6,866 | 3.06 | $869 |
| – buys | 48 | 62% | +$3,898 | 2.43 | $696 |
| – sells | 36 | 69% | +$4,789 | 4.65 | $294 |

What the same three years give with one thing changed:

| | Trades | Won | Net | Largest drawdown |
|---|---|---|---|---|
| Previous version (0.35% minimum range, order until 21:30) | 108 | 57% | +$6,875 | $1,053 |
| Trading on Monday too | 99 | 64% | +$9,218 | $891 |
| Trading New York too | 201 | 57% | +$6,365 | $1,606 |
| Asia MSS entry on | 388 | 39% | +$6,327 | $1,222 |
| No minimum range | 440 | 48% | +$4,099 | $1,956 |
| First version (fixed 12-point stops, MSS entry, maximum range limits) | 511 | 36% | -$1,857 | $3,711 |

**How to read this:**

* **The bot earns when gold moves a lot and does little when it is quiet.** 2026 made 79% of the profit. The average is $248 a month over all 35 months, $624 in 2026 and $146 in 2025.
* Without the three best trades the total is about $6,150.
* **The fairest test is the version before this one:** its rules were fixed using 2026 prices and then run unchanged on 2025 (+$1,245 on 32 trades) and 2024 (-$164 on 7 trades).
* The 0.40% minimum and the 21:45 cancel time were then chosen using 2025 and 2026. 2024 had only 3 trades, too few to check them. New prices or Sim101 are the real test.
* The data has no prices for 22–28 January 2024, 18–24 November 2024 and 12–25 November 2025. One trade was open when a gap began, and is closed here at the last price before it.
* These numbers come from a test engine that runs this file, not from NinjaTrader.

**What the data showed**

* In Asia, opening ranges under 0.40% lost money in each of the three years; the bigger ones made the profit.
* Fixed 12-point and half-range stops sit inside gold's normal movement: a normal 5-minute candle is about 5 points in Asia and 7.5 in New York.
* New York lost $2,322 over the three years with these rules, so it is off. The Asia MSS entry (FVG, breaker, unicorn) lowered the profit, so it is off too.
* Moving the stop to breakeven early lowered the result (tested on 2026 only).

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia** | ![Asia buy](asia-breakout-buy.png) | ![Asia sell](asia-breakout-sell.png) |
| **New York (off by default)** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |

*Real 2026 prices (1 July, 24 June, 10 June and 12 November), drawn from the strategy's own drawing calls in the test engine. They are not NinjaTrader screenshots, and all four are winning trades picked to show the rules.*

It marks the session start / end, opening range, entry, **SL and TP**, the fill, and a status note at the top left. On a skipped day only the session start / end is drawn, and the status note gives the reason. Everything can be switched off, recoloured or resized in **6. Display** and **7. Colours**.

## Install

1. Copy `MgcIctOrbStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least 5 days of data.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

If an older version is already on a chart, remove it and add it again so it picks up the new settings. Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

## Settings

| Group | What is in it |
|---|---|
| **1. Sessions** | session times, *Trade Asia*, *Trade New York*, *Trade on Sunday evening*, *Trade on Monday*, *Stop for the day after a winning trade* |
| **1b. Breakout, both sessions** | *Size stop and target to the range*, target size, lots, minimum range |
| **2. Asia** | range length, how long the order waits, maximum range, *Use the MSS entry* and its settings |
| **3. New York** | range length, last entry time, *Enter at the close (market order)*, maximum range, Asia range filter |
| **4. / 5.** | swings, FVG, breaker and unicorn for the optional MSS entry |

**To go back to the previous version:** *Min opening range* 0.35, Asia *Breakout order works for* 60.

**To go back to the first version:** *Trade New York* on, *Trade on Sunday evening* and *Trade on Monday* off, *Stop for the day after a winning trade* on, New York start 830, Asia *Breakout order works for* 30, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
