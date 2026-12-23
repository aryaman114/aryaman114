# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Opening range breakout on a **5-minute MGC** (Micro Gold) chart, buys and sells. **At most two trades a day: one in Asia, one in New York.** All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

## Entry, SL and target

| | Asia | New York |
|---|---|---|
| **Opening range** | 20:00–20:30 | 08:00–08:30 |
| **No trade if** | the range is under **0.35% of the price** (14 points at 4000) | the same |
| **Signal** | first 5-minute close outside the range: above it buy, below it sell | the same |
| **Entry** | **limit order** at the range high (buy) / low (sell), on the pullback | **market order** right after that close |
| **SL** | the other side of the range | the other side of the range |
| **Target** | as far from the entry as the range is high (1 x range) | the same |
| **Lots** | 1 | 1 |
| **No entry after** | 21:00 (a waiting order is cancelled) | 10:00 |
| **Open trade closed** | 00:00 | 11:00 |

One order a session: if it is not filled or stops out, there is no second one on the other side.

**Examples** (made-up prices)

| | Range | Signal | Entry | SL | Target |
|---|---|---|---|---|---|
| **Asia buy** | 4000–4020 | close at 4023, pullback | 4020 | 4000 | 4040 |
| **Asia sell** | 4000–4020 | close at 3997, pullback | 4000 | 4020 | 3980 |
| **New York buy** | 4000–4020 | close at 4023 | 4023 | 4000 | 4043 |
| **New York sell** | 4000–4020 | close at 3997 | 3997 | 4020 | 3977 |

**Days off:** no trades on Sunday evening or Monday (New York date).

**Done for the day after a win:** if the Asia trade made money, there is no New York trade the next morning. The day runs from 18:00 to 17:00, as in futures trading.

**Risk:** one MGC point is $10 per lot, and the SL is as wide as the range or a little more. On the 2026 data below that was **$236 for a typical trade, $291 on average and up to $918** on one very volatile day. To cap it, set *Max opening range (points)* in **2. Asia** and **3. New York**: 40 skips ranges above 40 points. That lowered the largest risk to $600 (New York can enter well past the edge of the range, which adds to the SL distance) and the total profit from $3,820 to $2,606.

## Results on real data

One-minute MGC prices from NinjaTrader for parts of 2026: 1–23 January, 2–27 March, 1–27 May, 1–28 July and 1 September–26 November. After $2.50 commission per lot and slippage ($1 on market entries, $2 on stops and closing at the session end):

| | Trades | Won | Net | Profit factor | Largest drawdown |
|---|---|---|---|---|---|
| **Previous rules** (fixed 12-point stops, MSS entry, maximum range limits) | 66 | 33% | -$1,659 | 0.71 | $2,604 |
| **These rules** | 63 | 65% | +$3,820 | 1.85 | $1,024 |
| – January to July, used to choose the rules | 39 | 72% | +$3,464 | 2.45 | $693 |
| – **September to November, kept aside to check them** | 24 | 54% | **+$357** | 1.17 | $1,024 |
| – Asia | 17 | 59% | +$266 | 1.22 | $520 |
| – New York | 46 | 67% | +$3,554 | 2.08 | $891 |

**How to read this:**

* The September to November line is the fair one, and it is only just positive. 24 trades are far too few to prove an edge.
* March, a very volatile month, made $2,390 of the profit. Without the three best trades the total is about $2,000.
* New York enters on the 08:30 news. With $20 slippage per trade instead of $1, the total falls to about $2,950.
* These numbers come from a test engine that runs this file on 1-minute prices, not from NinjaTrader. A second, separate calculation agreed on 89 of 90 trades (day filters off); the other one falls on the last day of a data file.

**What the data showed**

* Small opening ranges lost and big ones won, in both sessions. The previous limits did the opposite.
* Fixed 12-point and half-range stops sit inside gold's normal movement: a normal 5-minute candle is about 5 points in Asia and 7.5 in New York.
* The Asia MSS entry (FVG, breaker, unicorn) lost with almost every stop and target tried, so it is off.
* Moving the stop to breakeven early lowered the result.

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia** | ![Asia buy](asia-breakout-buy.png) | ![Asia sell](asia-breakout-sell.png) |
| **New York** | ![New York buy](newyork-breakout-buy.png) | ![New York sell](newyork-breakout-sell.png) |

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
| **1. Sessions** | session times, *Trade on Sunday evening*, *Trade on Monday*, *Stop for the day after a winning trade* |
| **1b. Breakout, both sessions** | *Size stop and target to the range*, target size, lots, minimum range |
| **2. Asia** | range length, how long the order waits, maximum range, *Use the MSS entry* and its settings |
| **3. New York** | range length, last entry time, *Enter at the close (market order)*, maximum range, Asia range filter |
| **4. / 5.** | swings, FVG, breaker and unicorn for the optional MSS entry |

**To go back to the previous rules:** New York start 830, *Size stop and target to the range* off, *Min opening range* 0, Asia *Max opening range* 15, *Use the MSS entry* on, New York *Enter at the close* off, New York *Max opening range* 30, *No trade if the Asia range is over* 30.

## Before trading it live

Run it in the **Strategy Analyzer** on data not used above, then on **Sim101** for at least a few weeks, and compare the fills around 08:30 with the slippage assumed here.

*Trading futures carries substantial risk. Past results do not predict future results. This code is a tool for testing, not financial advice.*
