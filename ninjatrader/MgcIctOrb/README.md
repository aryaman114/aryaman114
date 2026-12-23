# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Opening range breakout on a **5-minute MGC** (Micro Gold) chart, buys and sells. **It trades the Asia session only, at most one trade a day.** New York is built in but off by default, because it did not hold up in testing (see the results). All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

## Entry, SL and target

| | Asia | New York (off by default) |
|---|---|---|
| **Opening range** | 20:00–20:30 | 08:00–08:30 |
| **No trade if** | the range is under **0.35% of the price** (14 points at 4000) | the same |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell | the same |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback | **market order** right after that close |
| **SL** | the other side of the range | the other side of the range |
| **Target** | as far from the entry as the range is high (1 x range) | the same |
| **Lots** | 1 | 1 |
| **No entry after** | 21:30 (a waiting order is cancelled) | 10:00 |
| **Open trade closed** | 00:00 | 11:00 |

One order a session: if it is not filled or stops out, there is no second one on the other side.

**Examples** (made-up prices)

| | Range | Signal | Entry | SL | Target |
|---|---|---|---|---|---|
| **Asia buy** | 4000–4020 | close at 4023, pullback | 4020 | 4000 | 4040 |
| **Asia sell** | 4000–4020 | close at 3997, pullback | 4000 | 4020 | 3980 |
| **New York buy** | 4000–4020 | close at 4023 | 4023 | 4000 | 4043 |
| **New York sell** | 4000–4020 | close at 3997 | 3997 | 4020 | 3977 |

**Days:** Sunday, Tuesday, Wednesday and Thursday evening. **No trade on Monday.** To change the days, use *Trade on Sunday evening* and *Trade on Monday* in **1. Sessions**. *Trade New York* in the same group turns New York on.

**Risk:** one MGC point is $10 per lot, and the SL is as wide as the range. On the 2026 data below that was **$237 for a typical trade, $311 on average and up to $1,072** on one very volatile day; the largest actual loss was $406. To cap it, set *Max opening range (points)* in **2. Asia**: 40 kept the risk under $400, but lowered the total profit from $5,794 to $1,865.

## Results on real data

Five-minute MGC prices for 1 January to 30 November 2026, 1 lot, after $2.50 commission per lot and slippage ($1 on market entries, $2 on stops and closing at the session end):

| | Trades | Won | Net | Profit factor | Largest drawdown |
|---|---|---|---|---|---|
| **This bot (Asia only, no Monday)** | 69 | 58% | **+$5,794** | 2.35 | $1,053 |
| – buys | 37 | 54% | +$2,191 | 1.87 | $708 |
| – sells | 32 | 62% | +$3,603 | 3.04 | $478 |
| With Monday evening | 83 | 59% | +$6,743 | 2.29 | $808 |
| With New York, no Monday | 162 | 54% | +$4,438 | 1.29 | $2,301 |
| First version (fixed 12-point stops, MSS entry, maximum range limits) | 108 | 37% | +$417 | 1.05 | $1,347 |

Asia by month: January +$2,192, February +$1,556, March +$169, April +$29, May -$404, June +$1,175, July +$893, August -$55, September -$158, October -$524, November +$920.

**Why New York is off:** its rules were chosen on parts of the year and made money there. On the dates not used for that (February, April, June, August and a few other days) the two sessions went opposite ways (all days, Mondays included):

| Dates not used to choose the rules | Trades | Won | Net |
|---|---|---|---|
| **Asia** | 34 | 56% | **+$4,441** |
| **New York** | 49 | 37% | **-$4,315** |

Of 64 New York variants (start time, entry, stop, target, minimum range), one made money on both sets of dates.

**How to read this:**

* The average is about $530 a month with 1 lot, but it is uneven: four of the eleven months lost and April made almost nothing.
* From August to November together it made only about $180.
* Without the three best trades the total is about $3,260.
* Skipping Monday is a choice, not something the data asked for: the 14 Monday trades made $949.
* New York was turned off after looking at the whole year, so no unused data is left. Only new prices or Sim101 can test this version properly.
* These numbers come from a test engine that runs this file, not from NinjaTrader. A second, separate calculation found the same trades, apart from one on the last evening of the file, which it leaves out.

**What the data showed**

* In Asia, trades on small opening ranges added little or lost money; the bigger ranges made the profit.
* Fixed 12-point and half-range stops sit inside gold's normal movement: a normal 5-minute candle is about 5 points in Asia and 7.5 in New York.
* Turning on the Asia MSS entry (FVG, breaker, unicorn) lowered the full-year profit to $4,267 and raised the drawdown to $1,774, so it is off.
* Moving the stop to breakeven early lowered the result.

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia** | ![Asia buy](asia-breakout-buy.png) | ![Asia sell](asia-breakout-sell.png) |
| **New York (off by default)** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |

*Real 2026 prices, drawn from the strategy's own drawing calls in the test engine. They are not NinjaTrader screenshots, and all four are winning trades picked to show the rules.*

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

**To go back to the first version:** *Trade New York* on, *Trade on Sunday evening* and *Trade on Monday* off, *Stop for the day after a winning trade* on, New York start 830, Asia *Breakout order works for* 30, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
