# MgcSmcAmdStrategy (NinjaTrader 8, MGC, 5-minute chart)

Trades Micro Gold in the Asia and New York sessions, both directions, always **1 contract**, with at most **$250 at risk per trade**. It reads the higher timeframes first, waits for confirmation on the 5-minute chart, then enters.

![Monthly results](monthly-results.png)

## Results on your data (2022 to 2026, 1 MGC, after costs)

| Year | Trades | Winners | Points | Per month | Profit factor | Largest drawdown | Losing months |
|---|---|---|---|---|---|---|---|
| 2022 | 81 | 41% | +97 | 8 | 1.43 | 41 pts | 4 |
| 2023 | 79 | 29% | +6 | 1 | 1.03 | 59 pts | 7 |
| 2024 | 93 | 42% | +140 | 12 | 1.44 | 54 pts | 4 |
| 2025 | 78 | 41% | +137 | 11 | 1.32 | 93 pts | 6 |
| 2026 | 67 | 40% | +452 | 38 | 1.71 | 133 pts | 2 |

One point is $10. Costs are 0.16 points commission plus 2 ticks slippage on every market and stop order.

**The goal of 50 to 100 points a month is not met on average.** 6 of 60 months reached it, 4 of them in 2026. Gold's daily range was about 24 points in 2022 and about 100 in 2026, and the points follow the range. If gold calms down, expect 2022 to 2025 numbers, not 2026 numbers.

About 6 in 10 trades lose. The profit comes from winners being about 2.5 times the size of losers. Runs of 5 to 9 losses in a row happened every year.

## How it trades

All times are New York. The trading day starts at 18:00 the evening before, so "Tuesday" includes Monday evening.

1. **Regime.** Daily = direction of the last five closes. H4 and H1 = market structure with protected swings. Asia trades need the daily direction. New York trades need daily, H4 and H1 to agree.
2. **Setup A, sweep + MSS (AMD / Judas swing).** Price takes liquidity against the regime, then a candle closes back through the last swing and leaves an FVG.
   - Asia liquidity: the 18:00-20:00 range, the previous 13:00-17:00 range, the previous day's high and low. Entry is a limit order at the FVG edge.
   - New York liquidity: the last M15 and 5-minute swings, swept after 08:30. Entry is at market on the MSS close.
3. **Setup B, pattern breakout.** Head and shoulders, ascending / descending triangle, rectangle.
4. **Fake-breakout filter.** The candle must close through the line, its body must be at least 60% of the candle, it must be at least as large as the average candle, and the regime must agree.
5. **Exit.** Stop behind the sweep or pattern swing and at least 15% of the average daily range away. Target 3R. Everything is closed at 11:00.

![Example trades](example-trades.png)

| Rule | Setting |
|---|---|
| Asia entries | 20:00 to 00:00 |
| New York entries | 08:35 to 10:00, after the 08:30 news |
| London close | no new trades, all closed at 11:00 |
| Trades a day | 2 at most |
| Monday | no Sunday-night Asia and no Monday New York; Monday-night Asia counts as Tuesday |
| CPI week | Monday-night Asia only, then nothing until Friday New York |
| US holidays | no trades |
| Live news | Forex Factory weekly file: New York waits for the last red USD event before 10:00 |

## Which setups made money

Each was tested with the same risk rules. To be switched on, a setup had to make money over 2022 to 2025 and in at least 3 of those 4 years. 2026 was only looked at afterwards.

| Setup | 2022-2025 | 2026 | In the bot |
|---|---|---|---|
| Sweep + MSS, New York, all timeframes agree | +205, 4 of 4 years | +66 | on |
| Sweep + MSS, Asia, FVG limit | +123, 4 of 4 years | +287 | on |
| Head and shoulders, triangle, rectangle, with the filter | +151, 4 of 4 years | +233 | on |
| Flag and pole, Asia (best version) | +164, 1 of 4 years | -27 | off |
| Double top / bottom, wedge, symmetrical triangle | not steady from year to year | mixed | off |
| Pennant | 0 to 14 trades, too few to judge | | off |

Every pattern can be switched on in the settings. With all of them on, the result was +850 points instead of +832, with 50% more trades and a larger drawdown (216 points instead of 133).

**Entry times.** Every half hour was checked. The 20:30 and 23:00 half hours lost in all four years from 2022 to 2025 and then made money in 2026, so no time was cut out. Starting New York at 07:00, before the news, cut the total from +832 to +451.

## Install

1. Copy `MgcSmcAmdStrategy.cs` into `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. **New > NinjaScript Editor**, open the file, press **F5**.
3. Open a **5-minute MGC** chart with the default (18:00 to 17:00) trading hours and **60 days** to load.
4. **Strategies > MgcSmcAmdStrategy**, choose **Sim101**, enable.

Run it in the Strategy Analyzer first, then on Sim101 for a few weeks, then on an evaluation account.

## Prop firm settings

| Setting | Default | What it does |
|---|---|---|
| Max risk per trade | $250 | skips any trade whose stop plus costs is larger |
| Daily loss limit (live) | $500 | no new trades that day |
| Stop after this drawdown (live) | $1,500 | stops the bot; set it below your firm's limit |
| Stop after this profit (live) | off | set it to your evaluation target |

The live limits count from when the strategy was last enabled, so they reset after a restart. Check that your firm allows automated trading and holding a trade from 20:00 to 11:00.

A $200 limit per trade is possible, but it skipped many 2026 setups: +189 points that year instead of +452.

## How it was checked

- The same rules were written twice, in Python for the research and in this C# file. Run over all five years, both took the same 398 trades at the same prices.
- 2022 and 2026 were replayed with 1-minute fills: same trades, same result.
- An audit of the trade list found no entry outside the sessions, no Monday, holiday or CPI-week violation, never more than 2 trades a day, nothing open after 11:00. The worst trade was -$241.
- It gives the same trades with the PC set to New York, London, India or Sydney time.

- The live Forex Factory file for 28 Dec 2026 to 1 Jan 2027 was read correctly: it found the FOMC minutes and blocked the New Year holiday.

**Not checked yet**
- It compiles against a stand-in for the NinjaTrader API. It has **not been compiled inside NinjaTrader**, which only runs on Windows. If F5 shows an error, send the message.
- Forex Factory only publishes the current week, so the backtest could not include 10:00 news days. Live, the bot takes fewer New York trades than the backtest. Using typical release dates, that would have cost about 126 of the 832 points.
- The pattern setups were added after the 2026 result of Setup A was known, so 2026 is a weaker test for the combination than for each part.

*Past results do not promise future results. Futures trading can lose more than you expect. This is a testing tool, not financial advice.*
