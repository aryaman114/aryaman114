# TfsFlipperStrategy: NinjaTrader 8 strategy

An automated version of the **TFS Price Action Trading Blueprint** ("The Flipper Private Lessons Blueprint", 68 pages) for **MNQ** (Micro E-mini Nasdaq-100 futures).

**Chart:** run it on a **1-minute MNQ** chart. On any other instrument it places no orders and the status note says so; clear *Trade only this instrument* to allow any instrument. The strategy adds its own **5-minute** series (order flow), **15-minute** series (PD arrays, swings, dealing range) and **60-minute** series (PD arrays).

## Daily timetable (New York time)

![Daily timetable](daily-timetable.png)

| Time | What happens |
|---|---|
| **18:00** (evening before) | New trading day. Daily open taken; yesterday's high / low become liquidity; trade counter resets; the overnight gap becomes the NDOG (NWOG on Sunday). |
| **20:00 – 00:00** | Asia session: its high and low become liquidity at 00:00. |
| **02:00 – 05:00** | London session: its high and low become liquidity at 05:00. |
| **Until 10:10** | Order flow follows each new 5-minute CISD: bullish = buys only, bearish = sells only. |
| **09:50 – 10:20** | **Sweep window**: a sweep of liquidity in the order-flow direction arms a setup (sweep of a low for buys, of a high for sells). No new setups outside this window. |
| **After the sweep** | On the 1-minute chart: **MSS** (close beyond the last 1-minute swing before the sweep) **and** an entry model (Inversion + CISD or CISD + Breaker). Then a limit order on the retest. |
| **10:05 – 11:30** | **Trading window**: buys and sells can be placed (the first order at the close of the 10:05 candle). |
| **10:10** | Direction **locked** for the rest of the day. |
| **11:30** | No new orders; unfilled orders cancelled; armed setups dropped. Open trades keep their stop and target. |
| **15:55** | Any open trade is closed (NinjaTrader's session-close exit at 16:59:30 is the backup). |
| **17:00 – 18:00** | CME daily break. |

An unfilled limit order is cancelled after 10 minutes, and an armed setup is dropped 30 minutes after its last new low / high. Every time here is a setting.

## How the strategy finds its direction (order flow)

![How the strategy finds its direction](order-flow-cisd.png)

**Order flow** is the direction the strategy is allowed to trade: **bullish = buys only**, **bearish = sells only**. It comes from a **CISD on 5-minute candles**:

1. **Bearish** (left): price climbs on green 5-minute candles to a new high. The strategy marks where the **first green candle** of that climb opened (20930). When a 5-minute candle **closes below** that price (the 10:05 candle, at 20925.25), the climb is cancelled and order flow turns **bearish**.
2. **Bullish** (right) is the mirror image: price drops on red candles to a new low, and a 5-minute candle **closes above** the open of the first red candle (21317.5) at 10:05.
3. **Locked at 10:10:** before 10:10 the direction follows every new 5-minute CISD. Whatever it is at 10:10 (a CISD on the candle that closes at 10:10 still counts) is kept for the rest of the day; later CISDs are ignored until the next day.

Trades go in from 10:05 to 11:30, only in that direction (between 10:05 and 10:10 the direction can still change; from 10:10 it is fixed). The CISD can happen at any time before 10:10, even overnight: the direction stays the same until the opposite CISD.

## Liquidity sweep, MSS and entry

![Liquidity sweep, 1-minute MSS and entry](sweep-mss-entry.png)

Once the direction is known, a trade needs three things, all on the 1-minute chart:

1. **Liquidity sweep (09:50–10:20):** price trades through an old low (for a buy) or an old high (for a sell): previous day / week / month, Asia, London, or an M15 / H1 swing. That arms the setup. Price can keep going a little further; the furthest point becomes the setup low (high), and the stop goes 4 ticks beyond it.
2. **MSS:** a 1-minute candle **closes** back through the last 1-minute swing before that low (high), shown as the aqua line. That shows the move has turned.
3. **Entry model with a CISD:** Inversion + CISD or CISD + Breaker confirms (on the same candle as the MSS in both examples above, or up to 10 bars before it). A limit order goes in at the edge of the IFVG or breaker, and fills when price comes back to it, between 10:05 and 11:30.

## Example setups

Both charts use default settings: made-up 1-minute bars run through the strategy code. These are not real MNQ prices. The numbers on each chart match the step list under it. The **dealing range** is the one on the chart when the trade was taken: grey dashed high and low, a dotted EQ 0.5 line, red **premium** shading above EQ and green **discount** shading below it.

### Long: sweep, MSS, CISD + Breaker

![Example long setup](example-setup.png)

1. **Order flow** turns bullish on a 5-minute CISD at 09:15 and is still bullish at 10:10, so it is locked: buys only today.
2. At 09:52, inside the 09:50–10:20 sweep window, price **sweeps the M15 swing low** at 22302.75 (blue dotted line, also the dealing range low). That arms a long setup.
3. At 10:31 a 1-minute candle closes above the last 1-minute swing high before the sweep (22315.75): the **MSS** (aqua line).
4. On the same candle the **CISD + Breaker** entry model confirms (violet CISD line, grey breaker box), so a buy limit goes in at the top of the breaker: 22306.75, in **discount** (below EQ 22335.88).
5. Price comes back and **fills the limit** at 10:32. The **stop** (red) sits 4 ticks below the setup low.
6. The **target** (green) is the nearest M15 swing high that pays at least 2R, at the **dealing range high** (22368.5), 4.4R away. Price reaches it at 12:25.

### Short: sweep, MSS, Inversion + CISD

![Example short setup](example-setup-short.png)

1. **Order flow** turns bearish on a 5-minute CISD at 09:35 and is still bearish at 10:10, so it is locked: sells only today.
2. At 10:01, inside the 09:50–10:20 sweep window, price **sweeps the M15 swing high** at 20206 (orange dotted line, also the dealing range high). That arms a short setup. Price keeps climbing to about 20265.
3. At 10:42 a 1-minute candle closes below the last 1-minute swing low before that high (20234.25): the **MSS** (aqua line).
4. On the same candle the **Inversion + CISD** entry model confirms: a bullish FVG is closed through (gold IFVG box) and a bearish CISD prints. A sell limit goes in at the bottom of the IFVG: 20236.25, in **premium** (above the whole dealing range; EQ 20184.75).
5. Price comes back up and **fills the limit** at 10:44. The **stop** sits 4 ticks above the setup high.
6. The **target** is the nearest M15 swing low that pays at least 2R (20164), at the **dealing range low**, 2.2R away. Price reaches it at 12:35.

> The PDF explains the building blocks but says the full "Flipper Model breakdown" is only taught in the author's paid group (p.48 and p.66). Where the PDF stops, this strategy uses standard ICT definitions. The table below shows which rules come from the PDF and which are interpretation. Every interpreted rule is a setting you can change.

## The model

| Step | What the strategy does | Source |
|---|---|---|
| 1. Order flow | The bias changes **only on a CISD**, on **5-minute** candles. After a bullish CISD it only buys; after a bearish one it only sells. The direction is **locked at 10:10** for the rest of the day. | PDF p.35: "Our bias can only shift by M15 CISD". 5-minute candles and the 10:10 lock are your choice; set *Order flow timeframe* to 15 for the PDF's version |
| 2. Setup (sweep) | Between **09:50 and 10:20**, price **sweeps liquidity** in the direction of the order flow: for buys a low (previous day / week / month low, Asia or London low, M15 / H1 swing low), for sells the matching high. Taps of M15 / H1 PD arrays (FVG, OB, IFVG, NDOG / NWOG) can also arm a setup if *Setup trigger* is set to IrlTap or Either. | PDF p.10 (liquidity pools); the 09:50–10:20 sweep window is your choice |
| 3. Entry model | On the 1-minute chart, a **market structure shift (MSS)** after the sweep plus one of the two models from the PDF: **Inversion + CISD** (a bearish FVG is closed through, so it becomes an IFVG, and a bullish CISD prints within 3 bars), or **CISD + Breaker** (a bullish CISD prints, then a candle closes above the breaker: the continuous up-close candles before the drop). The MSS can come first or up to 10 bars after the entry model. | MSS: your choice; PDF p.49–50: "We have two entry models: Inversion + CISD, CISD + Breaker" |
| 4. Order | A limit order on the **retest** of the IFVG top or breaker top, cancelled after 10 bars, at 11:30, or if price reaches the target first. You can switch to a market order instead. Buys only in **discount** and sells only in **premium** of the M15 dealing range. | Interpretation; premium / discount: PDF p.11 |
| 5. Stop | Beyond the setup low (long) or high (short), plus 4 ticks. | Interpretation (PDF p.60: "If I lose, I lose 1R") |
| 6. Target | **External range liquidity**: the nearest old high (long) or old low (short) that pays **at least 2R**. If there is none, a fixed 2R target. | PDF p.14–15, 60: "If I win, I win 2R +" |
| 7. Daily rules | Buys and sells only from **10:05 to 11:30 New York**. **Max 2 trades a day**, and it **stops for the day after a win**. | PDF p.46, 59 (the PDF's window starts at 9:30; 10:05 is your choice) |
| 8. Risk | **0.5% of the account** per trade (the PDF says 0.5–1%); contracts are sized from the stop distance. | PDF p.57 |
| 9. Daily open | Buys only **below the daily open** and sells only **above it**, in the manipulation leg of the candle (OLHC / OHLC). | PDF p.44–46 |
| 10. SMT (optional) | Off by default. Enter a second market such as `MES 03-27` and every entry then needs **SMT divergence**: in the setup leg, one market makes a new low and the other does not. | PDF p.37–40 |

### Definitions used in the code

* **CISD (Change in State of Delivery):** a run of consecutive down-close candles that makes the lowest low of the last N bars is bearish delivery. A bullish CISD is the first candle that **closes above the open of the first candle in that run**. A bearish CISD is the mirror image. N is 12 on the 5-minute order-flow candles (one hour) and 10 on the 1-minute chart. The PDF warns that "every up-close candle before buy-side delivery is not your CISD" (p.34), so the run must have made a new low first.
* **FVG:** a three-candle gap (candle 1's high below candle 3's low, or the reverse). Minimum size: 4 ticks on M15 / H1 and 2 ticks on the chart.
* **IFVG:** an FVG that price closes through. On M15 / H1 a failed FVG flips into an IFVG zone facing the other way (PDF p.21: "When an old FVG fails, it becomes an IFVG").
* **Order block:** the last opposite-close candle before the candle sequence that created an M15 / H1 FVG (PDF p.19).
* **MSS (market structure shift):** after the sweep, a 1-minute candle **closes above the last 1-minute swing high before the sweep low** (long) or below the last swing low before the sweep high (short). Swings are 1-minute fractals with 2 candles on each side, looked for up to 60 candles back; without one, the high / low of the few candles just before the extreme is used. A new low (high) after the MSS cancels it.
* **Breaker:** the **continuous up-close candles** right before the down run that made the setup low, as one zone from their highest high to their lowest low (up to 10 candles). Once price closes above it, it becomes the bullish breaker (PDF p.22). The short side is the mirror image. Turn off *Breaker = continuous candles* to use only the last candle.
* **NDOG / NWOG:** the gap between the previous session's last close and the new session's first open (PDF p.24–25). It is used for one day (NDOG) or one week (NWOG).
* **Dealing range:** from the latest confirmed M15 swing high to the latest confirmed M15 swing low (PDF p.11). Its midpoint is the 0.5 equilibrium: above it is **premium**, below it is **discount**. It is drawn on the chart (*Show dealing range*): grey dashed high and low, a dotted EQ 0.5 line, red premium shading and green discount shading, redrawn as new M15 swings form. With *Require discount / premium* (**on by default**), longs only enter in discount (at or below EQ) and shorts only in premium (at or above EQ). Turn it off to trade both halves of the range; in the tests on made-up data that roughly doubles the number of trades, and many of the extra entries are on the wrong side of EQ (longs in premium, shorts in discount).
* **Liquidity pools:** the previous day's, week's and month's highs and lows, the Asia (20:00–00:00) and London (02:00–05:00) highs and lows, and M15 / H1 swing highs and lows (PDF p.10). A pool counts as **taken** once price trades through it, and a taken pool is no longer a target.

### Interpretation: rules the PDF does not spell out

* The PDF says "If the first trade wins, I'm …", but the text is cut off. The strategy reads it as "done for the day", which is the usual rule. Turn off *Stop for the day after a win* if that is wrong.
* Setups only arm in the **sweep window, 09:50 to 10:20** (*Sweep window start / end*), and only on a liquidity sweep (*Setup trigger* = LiquiditySweep). An armed setup can be entered until 11:30. Orders only go in from 10:05 to 11:30, for buys and sells alike.
* Open trades are **flattened at 15:55** (*Flatten time*). The PDF gives an entry window but no exit time.
* Order flow uses **5-minute** candles (*Order flow timeframe*) and is **locked at 10:10** (*Lock order flow*, *Order flow lock time*). The PDF uses 15-minute candles and has no lock.
* "Neutral order flow, no trade" (p.32) only happens before the first order-flow CISD unless you set *Bias max age* or *Also require M15 structure break*.
* The **10 AM candle / wait for the H1 or M30 open** idea (p.46) is available as *Open filter = HourlyOpen* or *Both*. It is not on by default.

## Install

1. Copy `TfsFlipperStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **1-minute MNQ** chart with the **CME US Index Futures ETH** trading hours, and **Days to load ≥ 45**. The previous month's high and low need a full month of data.
4. **Strategies → TfsFlipperStrategy**, check the settings, choose the **Sim101** account, and enable it.

Test it in the **Strategy Analyzer** first: 1-minute bars, a few months of data, and your commission. Then run it on **Sim101** for a few weeks before you trade live money with it.

## Main settings

| Group | Setting | Default | Notes |
|---|---|---|---|
| Instrument | Trade only this instrument | MNQ | On any other instrument: no orders. Blank = any instrument |
| Sessions | Trading window | 1005–1130 | Buys and sells; the PDF uses 0930–1130 |
| | Sweep window | 0950–1020 | A liquidity sweep in this window arms a setup |
| | Flatten time | 1555 | Close any open trade |
| | Daily open time | 1800 | 1800 = futures daily candle; 0000 = midnight open |
| Order flow | Order flow timeframe | 5 minutes | Candles whose CISD sets the direction; 15 = the PDF's version |
| | Order flow CISD lookback | 12 bars | The run must make the lowest low / highest high of this many candles (1 hour) |
| | Lock order flow / lock time | on / 1010 | Direction found before 10:10 is kept for the rest of the day |
| Setup | Setup trigger | LiquiditySweep | LiquiditySweep, IrlTap or Either |
| | IRL timeframe | Both | M15, H1 or both |
| | Setup expiry | 30 bars | After the last new low / high or trigger |
| | Require discount / premium | on | Buy only at or below the M15 dealing range's EQ 0.5, sell only at or above it |
| Display | Show dealing range | on | M15 dealing range: high, EQ 0.5, low, premium / discount shading (10% opacity) |
| Entry | Entry model | Both | Inversion + CISD, CISD + Breaker, or both |
| | Confluence window | 3 bars | Max gap between the CISD and the IFVG / breaker close |
| | Require 1-minute MSS | on | Close beyond the last 1-minute swing before the sweep, plus the entry model |
| | MSS swing strength / lookback / window | 2 / 60 / 10 bars | Swing size, how far back to look, max bars from model to MSS |
| | Breaker = continuous candles | on | The breaker spans every consecutive opposite-close candle; off = last candle only |
| | Entry order | LimitRetest | Or MarketOnConfirm |
| | Open filter | DailyOpen | DailyOpen, HourlyOpen, Both, Off |
| Stop and target | Stop buffer | 4 ticks | |
| | Max stop | 200 ticks | Wider setups are skipped |
| | Target mode | LiquidityOrFixed | Nearest ERL ≥ Min R:R, else Fixed R:R |
| | Min R:R / Fixed R:R | 2.0 / 2.0 | |
| | Break-even at R | 0 (off) | |
| Position size | Risk per trade | 0.5% of 50,000 | Contracts = risk $ / (stop ticks × tick value); MNQ tick = $0.50 |
| | Max contracts | 10 | |
| Daily rules | Max trades per day | 2 | |
| | Stop for the day after a win | on | |
| SMT | SMT instrument | blank (off) | e.g. `MES 03-27`; tick *inverse* for DXY |

The chart shows a status note in the top-left (order flow, setup state, trades today, last event). Its box is coloured by order flow (green bullish, red bearish, grey neutral), with no border and 30% opacity. Each trade is drawn as in the example charts above: the zone or level that armed it, the CISD line, the IFVG or breaker box, an arrow on the confirming candle, and entry, stop and target lines that extend while the order or trade is live. Every label (Entry, Stop, Target, the zone name, CISD, IFVG, Breaker) sits in a box of its own colour with no border and 30% opacity, just above or below its line so the line never runs through the text. *Note and label box opacity* sets the opacity of both. The status note's text is 10 pt (*Status note text size*) and the labels' text is 9 pt (*Label text size*). Turn on **Log to Output window** to see every decision: setups armed, entries skipped and why, orders, and results.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It was checked as follows:

* It **compiles as C# 5**, the oldest language version NinjaTrader 8 uses, against a stand-in for the NinjaTrader API.
* A small bar-by-bar engine ran it on **made-up 1-minute data** (17 runs, 7 weeks each, plus variants of the main settings). There were no errors and no rule breaks: never more than 2 trades a day, no trade after a win, setups armed only between 09:50 and 10:20, a 1-minute MSS before every order, entries only in the 10:05–11:30 window, no day with both a buy and a sell after the 10:10 lock, stops and targets on the correct side, R:R at least 2.

Made-up prices say nothing about whether the model makes money. Judge that from Strategy Analyzer results on real data. If NinjaTrader reports a compile error, send the message and it can be fixed quickly.

*Trading futures carries substantial risk. This code is a tool for testing the TFS model, not financial advice.*
