# MgcBigMoveStrategy: NinjaTrader 8 bot for MGC

A fully automatic bot for a **5-minute MGC** (Micro Gold) chart. It takes few trades, buys and sells, and only trades while gold is moving a lot. All times are New York time; the PC's time zone does not matter.

**The 60-100 points a month goal is not proven.** In the 2026 test it averaged about 90 points a month, but only 5 of 12 months reached 60, and before 2026 it lost a little. Run it on **Sim101** first.

*Points here are added up over all lots: 1 point on 1 lot = $10.*

## How it trades

**First check, every day:** the average daily range of the last 20 sessions must be at least **2% of the price** (80 points at 4000). Otherwise there is no trade. This was true on 84% of days in 2026, but only on 5-26% of days in 2020 to 2025.

| | Asia | New York |
|---|---|---|
| **Opening range** | 20:00-20:30, at least 0.40% of price | 08:00-08:20, at least 0.20% of price |
| **Signal** | first 5-minute close outside the range: above = buy, below = sell | the same, up to 08:40 |
| **No trade if** | the very first candle already breaks out | the breakout goes against the 06:00-08:00 move |
| **Entry** | limit order back at the broken edge, until 21:15 | limit order at the edge, for 20 minutes |
| **Stop** | other side of the range, at most 17.5 points | other side of the range, at most 25 points |
| **Lots** | 2: one **bank** lot, one **runner** | 1 |
| **Target** | bank 1 x range, runner **3 x range** | 1 x range |
| **Closed at the latest** | bank 00:00, runner 08:00 | 11:00 |

At most one Asia and one New York trade a day. None on Monday morning or Monday evening. No position is held through the 17:00 close.

**Example** (made-up prices), Asia range 4000-4020: a candle closes at 4023, buy limit 4020, stop 4002.5, bank target 4040, runner target 4080. A sell is the mirror image: limit 4000, stop 4017.5, targets 3980 and 3940.

### Buy, sell and losing examples

**Asia buy:** both lots reach their targets, +21.5 and +64.5 points.

![Asia buy, 19 March 2026](asia-buy.png)

**Asia sell:** both lots reach their targets, +22.3 and +66.9 points.

![Asia sell, 3 December 2026](asia-sell.png)

**New York buy:** +14.2 points.

![New York buy, 9 July 2026](newyork-buy.png)

**New York sell:** +22.9 points.

![New York sell, 27 November 2026](newyork-sell.png)

**Asia buy that lost:** the breakout fails and both lots are stopped out, -17.7 points each. That is $359 with commission, a full planned loss plus slippage.

![Losing Asia buy, 25 March 2026](asia-loss.png)

*Five trades from the 2026 backtest, points before commission. The first four are winners picked to show the rules, not typical results: in 2026 both Asia lots reached their targets on 5 of 27 trades and both were stopped out on 7; New York reached its target on 18 of 28. Drawn by `tests/draw_examples.py`, not NinjaTrader screenshots, so the bot's own drawings look different.*

## What it manages by itself

| | Default |
|---|---|
| **Largest planned loss** | $355 for an Asia trade, $253 for New York |
| **Daily loss limit** | $650 |
| **Monthly loss limit** | $1,000, then no trades until next month |
| **Max drawdown** | $2,000 below the highest result, then the bot stops |
| **Stop for the month after a profit** | off; $1,000 = 100 points |
| **Contract roll** | no new trades from 3 days before the delivery month, with an alert |
| **Alerts** | fills, exits, rejected orders, roll |

* A trade is only taken if its **full stop** still fits inside every limit. Slippage can still make a loss bigger than planned.
* Live results are saved in `Documents\NinjaTrader 8\MgcBigMove_<account>.csv`, so the limits still hold after a restart. To start again after the drawdown stop, delete that file or raise the limit.
* The limits count this bot's trades only, not your manual ones.

**You still have to:** keep the PC or VPS on and connected, change the chart to the next contract when the alert comes, and check the account by hand if the PC restarts while a trade is open.

## Results

Default settings, after $2.50 commission a lot and 0.2 points slippage on stops and timed exits. The **real MGC data was not available here**, so these are close stand-ins, limited to MGC trading hours: a gold token (PAXG) up to 10 December 2025, then the Binance gold contract. A rerun with only PAXG for 2026 gave a similar total ($11,253) but a middle month of just 22 points.

| | Trades | Won | Net | Points |
|---|---|---|---|---|
| Oct 2020 - Dec 2025 | 28 | 43% | **-$1,282** | -128 |
| 2026 (to 24 December) | 55 | 64% | **+$10,591** | +1,059 |
| - buys / sells | | | +$4,553 / +$6,038 | |
| - Asia bank / runner / New York | | | +$2,917 / +$5,422 / +$2,253 | |

2026: 4.7 trades a month, average win $432, average loss $227, largest drawdown $718, worst day -$359. Largest drawdown over all years: $1,684.

| 2026 | Jan | Feb | Mar | Apr | May | Jun | Jul | Aug | Sep | Oct | Nov | Dec |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| **Points** | 466 | 195 | 54 | 79 | 9 | -41 | 97 | 7 | 22 | 0 | 128 | 45 |
| **Trades** | 3 | 8 | 8 | 4 | 4 | 5 | 3 | 4 | 5 | 0 | 5 | 6 |

**Read this before trusting it**

* **The average is not a normal month.** The middle month was 49 points. Without January the average is 55.
* **Three trades made 66% of the 2026 profit.** Missing one of them changes the year.
* If 2026 simply repeated, a month would reach 60 points about 44% of the time and lose money about 25% of the time.
* **The rules have seen this data.** The entries come from `MgcIctOrb`, which was tuned on 2023 to November 2026. The 2% filter and the runner were chosen here, on these same prices. Expect less live.
* When gold calms down, the bot will stop trading, possibly for months. That is intended.

### With one setting changed

Drawdown stop off, so that all rows cover the same years.

| | 2020-2025 | 2026 | Largest drawdown |
|---|---|---|---|
| **Default** | -$1,282 | +$10,591 | $1,684 |
| No movement filter | -$3,490 | +$10,925 | $4,048 |
| Filter 1.6% / 1.8% | -$2,278 / -$2,195 | +$10,925 / +$10,292 | $2,769 / $2,688 |
| Filter 2.2% / 2.5% | -$942 / -$355 | +$10,624 / +$6,042 | $1,343 / $718 |
| No runner (1 Asia lot) | -$111 | +$5,170 | $692 |
| Runner target 2 x / 4 x range | -$1,207 / -$1,282 | +$8,950 / +$9,373 | $1,609 / $1,684 |
| Asia only | -$1,913 | +$8,338 | $1,913 |
| Stop for the month after $1,000 | -$1,282 | +$11,085 (38 trades) | $1,684 |

### Tested and not used

About 15,000 combinations of other ideas were tried on 2020-2024: multi-day breakouts, previous-day breakouts, liquidity sweeps, pullbacks, momentum and trend following, held for up to 12 days. Most lost money. The best one made 25 points a month there, then **lost 34 points a month on the unseen 2025-2026 prices** with a 1,875-point drawdown, so it was dropped.

## Install

1. Copy `MgcBigMoveStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. **New > NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart, full (ETH) trading hours, **40 or more days to load** (the filter needs 21 full trading days), *Merge back adjusted*.
4. **Strategies > MgcBigMoveStrategy**, account **Sim101**, enable it while no trade is open.

The note at the top left shows the filter, what each session is doing or why it did not trade, and today's and this month's result.

**Before real money:** run the Strategy Analyzer on your own MGC data for 2023 to 2026, with your commission, and compare it with the tables above. Then run it on Sim101 until it has at least 20 trades. If you use a prop firm, check that it allows full automation and set the limits below the firm's.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled in NinjaTrader yet**, and its drawings have not been looked at on a chart. If it reports an error, send the message. In the test engine in `tests/`:

* all 122 orders filled in the backtest match a separately written Python version, to the cent;
* entry times, stop sizes, one trade a session and closing times hold on real and random prices;
* buys and sells are exact mirror images, and other PC time zones give the same trades;
* cutting off the future changes nothing, and random prices give no profit (-0.09R a trade), so it does not look ahead;
* partly filled and rejected orders, a restart after losses, the monthly limit and the contract roll behave as described.

*Trading futures carries substantial risk. Past results do not predict future results. This is a tool for testing, not financial advice.*
