# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Trades buys and sells on a **5-minute MGC** chart. **At most two trades a day: one in Asia, one in New York.** All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

**No trades on Sunday evening or Monday** (New York date): the Sunday Asia session (20:00), the Monday New York session (08:30) and the Monday Asia session (20:00) are skipped. That leaves New York on Tuesday to Friday and Asia on Tuesday to Thursday evening. To trade them, turn on *Trade on Sunday evening* or *Trade on Monday* in **1. Sessions**.

**Done for the day after a win:** if the first trade of the day makes money, there is no second trade. The day runs from 18:00 to 17:00, as in futures trading, so an evening Asia trade that wins cancels the **New York session the next morning**. The result is the whole trade, both lots together and before costs, so target 1 followed by breakeven counts as a win. After a loss, New York is traded as usual. Turn off *Stop for the day after a winning trade* in **1. Sessions** to always take both.

**Side:** both buys and sells are possible in every session. The first 5-minute **close outside the opening range** decides a breakout (above: buy, below: sell). The **MSS** decides the Asia MSS entry.

## Entry, SL and target at a glance

| | Asia breakout (first choice) | Asia MSS (if the breakout gave no trade) | New York breakout |
|---|---|---|---|
| **Lots** | 2 | 1 | 2 |
| **Range** | 20:00–20:30, at most 15 points | none | 08:30–09:00, at most 30 points |
| **Signal** | 5-minute close outside the range | MSS, then the first FVG or breaker | 5-minute close outside the range |
| **Buy entry** | Limit at the range **high**, on the retest | Limit at the FVG midpoint / breaker top body | Limit at the range **high**, on the retest |
| **Sell entry** | Limit at the range **low**, on the retest | Limit at the FVG midpoint / breaker bottom body | Limit at the range **low**, on the retest |
| **SL** | **12 points** | Beyond the FVG's first candle or the breaker candles, 3 to **20 points** | **Middle of the range** |
| **TP 1** (first lot) | **12 points** | **15 points**, or the nearest swing if it is further | **12 points** |
| **TP 2** (second lot) | **17 points** | none | **20 points** |
| **After TP 1** | SL to breakeven | – | SL to breakeven |
| **Unfilled order cancelled** | 21:00 | 00:00 | 10:00 |
| **Open trade closed** | 00:00 | 00:00 | 11:00 |
| **Skipped when** | Range over 15 points | – | Range over 30 points, the Asia session before it moved over 30 points, or its trade won |

### Profit and loss

One MGC point is $10 per lot. Before slippage and costs:

| Result | Asia breakout | Asia MSS | New York, 20-point range | New York, 30-point range |
|---|---|---|---|---|
| SL hit first | -$240 | up to -$200 | -$200 | -$300 |
| TP 1, then breakeven | +$120 | – | +$120 | +$120 |
| All targets hit | +$290 | +$150 or more | +$320 | +$320 |

A trade still open at the end of the session is closed at the market price, so it can end anywhere between these.

### Buy and sell examples (made-up prices)

| Setup | What happens | Entry | SL | TP 1 | TP 2 | SL after TP 1 |
|---|---|---|---|---|---|---|
| **Asia breakout BUY** | Range 4000–4010, close at 4012, retest of 4010 | 4010 | 3998 | 4022 | 4027 | 4010 |
| **Asia breakout SELL** | Range 4000–4010, close at 3998, retest of 4000 | 4000 | 4012 | 3988 | 3983 | 4000 |
| **Asia MSS BUY, FVG** | MSS up, FVG 3998–4000, low of its first candle 3995 | 3999 | 3994.8 | 4014 | – | – |
| **Asia MSS SELL, FVG** | MSS down, FVG 4000–4002, high of its first candle 4005 | 4001 | 4005.2 | 3986 | – | – |
| **Asia MSS BUY, breaker** | MSS up, breaker bodies 3992–3995, lowest wick 3990 | 3995 | 3989.8 | 4010 | – | – |
| **Asia MSS SELL, breaker** | MSS down, breaker bodies 4005–4008, highest wick 4010 | 4005 | 4010.2 | 3990 | – | – |
| **New York breakout BUY** | Range 4000–4020, close at 4023, retest of 4020 | 4020 | 4010 | 4032 | 4040 | 4020 |
| **New York breakout SELL** | Range 4000–4020, close at 3997, retest of 4000 | 4000 | 4010 | 3988 | 3980 | 4000 |

For the Asia MSS, TP 1 moves out to the nearest swing when that is more than 15 points away.

The sections below give the full rules.

## Asia (20:00–00:00)

**1. Opening range breakout**

| | Rule |
|---|---|
| Range | 20:00–20:30. **Over 15 points: no breakout trade.** |
| Side | The first close outside the range: above it buy, below it sell. **One order a session**, so there is no second one on the other side. |
| Order | After a 5-minute candle **closes outside the range**, a **limit order at the range high (buy) / low (sell)** waits for price to pull back. Not filled by **21:00: cancelled**. |
| Size, stop, targets | **2 lots**, stop **12 points**, targets **12** and **17 points**, measured from the fill |
| Breakeven | When target 1 is hit, the other lot's stop moves to its entry price |

**2. MSS entry, only if the breakout gave no trade** (range too big, no close outside it, or not filled by 21:00)

| | Rule |
|---|---|
| MSS | The first 5-minute **close through a swing** against the current structure after 20:00 sets the direction. If the market shifts the other way, the MSS and the direction **change once**; later shifts are ignored. |
| Zone | Only the **first FVG or breaker** of that MSS is marked, and it extends to the end of the session. If price comes back to it before the order can go in (for example while the breakout order is working), it is used up. |
| Entry | Limit order. **FVG:** midpoint. **Breaker** (consecutive same-colour candles, body to body): buy at the top body, sell at the bottom body. **Unicorn** (the FVG overlaps the breaker): midpoint of the overlap. |
| Stop | 2 ticks beyond the high / low of the FVG's first candle, or of the breaker candles. At least 3 points, at most **20 points ($200)**. |
| Target | The **nearest swing** price has not taken yet, if it is **15 points or more** away; otherwise **15 points**. |
| Size | 1 lot |

Open trades are closed at **midnight**.

The limit waits for the close because a buy limit at the range high would fill at once while price is still inside the range. If price breaks out and never comes back, there is no breakout trade.

## New York (08:30–11:00)

| | Rule |
|---|---|
| Range | **08:30–09:00** |
| Side | The first close outside the range: above it buy, below it sell. One order a session. |
| Order | After a 5-minute candle **closes outside the range**, a **limit order at the range high (buy) / low (sell)**. Not filled by **10:00: cancelled**. |
| Size, stop, targets | **2 lots**, stop at the **middle of the range**, targets **12** and **20 points** |
| Breakeven | When target 1 is hit, the other lot's stop moves to its entry price |
| Range limit | Over **30 points: no trade**, so the stop stays at about 15 points or less. 0 turns the limit off. |
| Asia filter | If the **Asia session before it** (20:00–00:00, high to low) was over **30 points: no New York trade**. 0 turns the filter off. |
| After a win | If the Asia trade before it made money: **no New York trade** |
| Close | Everything is closed at **11:00** |

**Why 08:30–09:00:** most big US reports (CPI, jobs) come out at 08:30, and COMEX gold's traditional floor hours start at 08:20. This range takes in that first spike. With an 08:00–08:30 range the breakout would often be the news spike itself. This is reasoning, not a test result: compare other times in the Strategy Analyzer (*New York start*, *Opening range*).

## On the chart

| | Buy | Sell |
|---|---|---|
| **Asia breakout** | ![Asia breakout buy](asia-breakout-buy.png) | ![Asia breakout sell](asia-breakout-sell.png) |
| **Asia MSS** | ![Asia MSS buy](asia-mss-buy.png) | ![Asia MSS sell](asia-mss-sell.png) |
| **New York breakout** | ![New York breakout buy](newyork-breakout-buy.png) | ![New York breakout sell](newyork-breakout-sell.png) |

*Made-up prices, drawn from the strategy's own drawing calls in a test engine. They are not NinjaTrader screenshots, and they were picked to show the rules, not the results.*

It marks the session start / end, opening range, MSS, the first FVG / breaker / unicorn, entry, **SL, TP 1 and TP 2**, the fill, and a status note at the top left. Labels show names only. On a skipped day only the session start / end is drawn, and the status note gives the reason.

**Everything can be changed** in the strategy settings:

* **6. Display:** switch each drawing on or off, show prices on the labels, line width (default 1 pixel), line opacity (60%), box opacity (12%), label box opacity (50%), label text size (7), status note text size (8).
* **7. Colours:** a colour for each drawing, and one plain colour (grey) for the box behind the labels.

## Install

1. Copy `MgcIctOrbStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least 5 days of data.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

If an older version is already on a chart, remove it and add it again so it picks up the new settings. Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

All the numbers above are settings, in **1. Sessions**, **2. Asia**, **3. New York**, **4. Structure** and **5. Asia FVG / breaker**.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as **C# 5** against a stand-in for the NinjaTrader API. A bar-by-bar test engine ran it on **made-up 5-minute data** (24 runs of 8 weeks, including setting variants, 483 trades: 228 buys and 255 sells, with both in every setup). A separate check on the raw candles found no broken rule for: one trade per session and two a day, no trades on Sunday evening or Monday, order and fill times, range limits, the first close outside the range setting the side, no second trade after a win, the limit price, stops, targets, breakeven, and at most one MSS change. Rejected orders and a wrong chart timeframe were tested too. Zone choice was checked by eye on charts.

Made-up prices say nothing about whether it makes money. Test it in the **Strategy Analyzer** on real MGC data, then on **Sim101**, before trading live. On 5-minute bars the Strategy Analyzer has to guess whether the stop or target came first inside a candle, so use Market Replay for the closest result.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
