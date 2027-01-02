# MgcSmcAmdStrategy (NinjaTrader 8, MGC, 5-minute chart)

Trades Micro Gold in the Asia and New York sessions, both directions, set up for a **$50,000 account with a $2,000 drawdown limit**: **1 contract** and at most **$250 at risk per trade**. It reads the higher timeframes first, waits for confirmation on the 5-minute chart, then enters.

![Monthly results](monthly-results.png)

## Read this first: expect much less than the test

The same 5-minute bot was run again on 2022 and 2026 with its candles starting 1, 2, 3 or 4 minutes later. A solid strategy should earn about the same. This one still made money all four times, but only **about 40% as much**: $1,111 to $4,673, average $3,245, instead of $7,968. So a good part of the results below is luck of the exact candle times.

If 40% is what is real, expect roughly $75 a month with 1 contract, and a chance of about **1 in 3** to pass a $3,000 evaluation instead of 3 in 4. Trade it on Sim101 for a few months before paying for an evaluation.

## Results on your data (2022 to 2026, after costs)

| Year | Trades | Winners | Profit | Per month | Largest drawdown | Per month with flags off |
|---|---|---|---|---|---|---|
| 2022 | 119 | 41% | +$1,912 | $159 | $411 | $160 |
| 2023 | 130 | 31% | +$233 | $19 | $519 | $10 |
| 2024 | 147 | 37% | +$1,235 | $103 | $758 | $128 |
| 2025 | 124 | 39% | +$1,463 | $122 | $1,344 | $111 |
| 2026 | 113 | 44% | +$6,769 | $564 | $1,582 | $600 |

One MGC point is $10. Costs are $1.60 commission per contract plus 2 ticks slippage on every market and stop order.

**The goal of 50 to 100 points ($500 to $1,000) a month.** The five-year average is $194 a month, and 11 of 60 months reached $500. Only 2026 averaged more than $500, because gold moved about 4 times as much as in 2022.

About 6 in 10 trades lose, and runs of 8 or 9 losses in a row happened every year. The worst month was -$706.

**Using more contracts.** "Max contracts" can be set to 2 or 3. The bot then takes as many as fit inside the same $250, including a $10 cost allowance for each: a 7-point stop gives 3, a 10-point stop gives 2, a 15-point stop gives 1. With up to 3 the average was $354 a month and 22 months reached $500, but the largest drawdown was $2,296, which is more than this account allows.

## How it trades

All times are New York. The trading day starts at 18:00 the evening before, so "Tuesday" includes Monday evening.

1. **Regime.** Daily = direction of the last five closes. H4 and H1 = market structure with protected swings. Asia trades need the daily direction. New York trades need daily, H4 and H1 to agree.
2. **Setup A, sweep + MSS (AMD / Judas swing).** Price takes liquidity against the regime, then a candle closes back through the last swing and leaves an FVG.
   - Asia liquidity: the 18:00-20:00 range, the previous 13:00-17:00 range, the previous day's high and low. Entry is a limit order at the FVG edge.
   - New York liquidity: the last M15 and 5-minute swings, swept after 08:30. Entry is at market on the MSS close.
3. **Setup B, pattern breakout.** Head and shoulders, ascending / descending triangle, rectangle.
4. **Setup C, displacement.** One very large candle in the regime direction: at least 2.5 times the average candle, with a body of at least 70%. Entry at market on its close, stop at the middle of the candle.
5. **Setup D, 08:30 range.** Breakout of the 08:30-08:45 high or low in the regime direction, until 10:00. Stop at the middle of the range.
6. **Setup E, flag and pole.** See the next section.
7. **Fake-breakout filter** (setups B, D and E). The candle must close through the line, its body must be at least 60% of the candle, it must be at least as large as the average candle, and the regime must agree.
8. **Exit.** The stop is always at least 15% of the average daily range away, and behind the sweep or pattern swing for setups A and B. The size follows from the stop (see above). Target 3R. Everything is closed at 11:00.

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

## Flag and pole entry

![Flag and pole entry](flag-entry.png)

A buy works like this. A sell is the mirror image.

1. **Trend:** the daily direction is up. In New York, H4 and H1 are up too.
2. **Pole:** a fast rise of at least 6 average candles within 12 bars (1 hour). It ends at the highest high.
3. **Flag:** 3 to 16 bars that drift down and give back no more than half of the pole.
4. **Entry:** a strong green candle closes above the flag (body at least 60%, at least as large as the average candle). Buy at market.
5. **Stop:** below the low of the flag. **Target:** 3 times the risk. Closed at 11:00 at the latest.

Sweeps and the other patterns are checked first. The chart shows the pole and the line that broke.

**The test found almost no edge in it.** Traded alone: 61 trades in five years, 36% winners, +$995, and a loss in 2022 and 2024. Inside the bot it takes 21 trades, and 7 of them won. 32 versions of the rules were tested and none raised the bot's total.

| 1 contract, five years | Flags on | Flags off |
|---|---|---|
| Profit | $11,611 | $12,126 |
| Largest drawdown | $1,582 | $1,450 |
| Evaluation passed (simulated) | 75% | 77% |
| $1,500 stop hit | October 2026 | never |

To switch it off: **3. Setups > Flag and pole**.

## Which timeframe is best?

![Results by timeframe](timeframe-results.png)

**5 minutes, and the bot stays on it.** All five years (1 to 3 minutes cannot be tested for 2023 to 2025, because there is no 1-minute data):

| Timeframe | Whole bot: trades | Profit | Largest drawdown | Flag alone: trades | Profit |
|---|---|---|---|---|---|
| **5 min** | 633 | **+$11,611** | $1,582 | 61 | +$995 |
| 10 min | 385 | +$5,919 | $2,247 | 17 | +$1,217 |
| 15 min | 251 | +$2,649 | $2,462 | 3 | -$335 |
| 30 min | 106 | +$2,705 | $1,192 | 14 | +$643 |

- The bot's settings were chosen on 5-minute candles, which favours that timeframe. The shifted 5-minute runs (black dots) are no better than 3 or 10 minutes.
- 1 and 2 minutes are poor: many more trades, little or no profit, and drawdowns above $4,000.
- For the flag alone, 10 minutes looks best, but on 17 trades. With the candles shifted by 5 minutes its profit fell from $1,217 to $116, so it is not a real advantage.

The latest flag trade on each timeframe (15 minutes had only three in five years, all losers):

![Flag and pole on each timeframe](flag-timeframes.png)

## ICT or patterns: which made more?

Each group traded alone with 1 contract, with the same risk rules, 2022 to 2026:

| Group alone | Trades | Points | Points per trade | Profit factor | Largest drawdown |
|---|---|---|---|---|---|
| ICT: sweep + MSS | 245 | +668 | 2.7 | 1.60 | 156 pts |
| ICT: sweep + MSS and displacement | 469 | +870 | 1.9 | 1.39 | 196 pts |
| Patterns: head and shoulders, triangle, rectangle | 227 | +418 | 1.8 | 1.40 | 128 pts |
| Patterns: all 8 | 507 | +512 | 1.0 | 1.20 | 172 pts |
| **Everything in the bot, flags off** | **623** | **+1,213** | **1.9** | **1.41** | **145 pts** |

ICT also gives more entries. Without flags the bot took 623 trades: 397 are ICT (184 sweep + MSS, 213 displacement), 152 are patterns and 74 are the 08:30 range.

ICT sweeps beat the patterns in 4 of 5 years (not in 2025). Together they made more than either one alone.

## Trying to reach 50 to 100 points a month

All numbers in this section are for 1 contract.

- **Changing the settings did not help.** 17,496 combinations were tested. Picking the best one on past years and trading it the next year did worse than leaving the bot alone. Even the best with hindsight made about 25 points a month on a 75-point average day.
- **New entry types helped.** Of 27 tried with the bot's own settings, displacement and the 08:30 range were kept. They took the total from +832 to +1,213. Random entries in the same sessions and direction did as well in only 1 to 2% of trials.
- **These two were chosen after seeing all five years,** so expect less from them live.
- **The cost:** the worst 2025 drawdown grew from 93 to 134 points. Displacement entries are also sensitive to slippage: at 4 ticks instead of 2, the total is +990.
- Did not help: London session, other exits (trailing, breakeven, holding longer), a bigger risk cap. A 4R target made +1,458, but nearly all of the gain came from 2026, so the target stays at 3R.

## Which setups made money

Points are for 1 contract. Each was tested with the same risk rules. To be switched on, a setup had to make money over 2022 to 2025 and in at least 3 of those 4 years. 2026 was only looked at afterwards.

| Setup | 2022-2025 | 2026 | In the bot |
|---|---|---|---|
| Sweep + MSS, New York, all timeframes agree | +205, 4 of 4 years | +66 | on |
| Sweep + MSS, Asia, FVG limit | +123, 4 of 4 years | +287 | on |
| Head and shoulders, triangle, rectangle, with the filter | +151, 4 of 4 years | +233 | on |
| Displacement candle (added later, its trades inside the bot) | +117, 3 of 4 years | +254 | on |
| 08:30 range breakout (added later, its trades inside the bot) | +91, 4 of 4 years | +87 | on |
| Flag and pole, classic version (alone) | -22, 2 of 4 years | +122 | on by request |
| Double top / bottom, wedge, symmetrical triangle | not steady from year to year | mixed | off |
| Pennant | 0 to 14 trades, too few to judge | | off |

Every pattern can be switched on in the settings. Before setups C and D were added, switching them all on made +850 points instead of +832, with 50% more trades and a larger drawdown (216 points instead of 133).

**Entry times.** Every half hour was checked. The 20:30 and 23:00 half hours lost in all four years from 2022 to 2025 and then made money in 2026, so no time was cut out. Starting New York at 07:00, before the news, cut the total from +1,213 to +984.

## Install

1. Copy `MgcSmcAmdStrategy.cs` into `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. **New > NinjaScript Editor**, open the file, press **F5**.
3. Open a **5-minute MGC** chart with the default (18:00 to 17:00) trading hours and **60 days** to load.
4. **Strategies > MgcSmcAmdStrategy**, choose **Sim101**, enable.

Run it in the Strategy Analyzer first, then on Sim101 for a few weeks, then on an evaluation account.

## Settings for the $50,000 account

| Setting | Default | What it does |
|---|---|---|
| Max risk per trade | $250 | total for all contracts, costs included; skips the trade if 1 contract does not fit |
| Max contracts | 1 | 2 or 3 is possible, but not advised with a $2,000 limit |
| Cost allowance per contract | $10 | room for commission and about 4 ticks of slippage each way |
| Daily loss limit (live) | $500 | no new trades that day |
| Stop after this drawdown (live) | $1,500 | stops the bot; leaves room for one more full loss before $2,000 |
| Stop after this profit (live) | $3,000 | no new trades once the evaluation target is reached; set it to 0 on a funded account |
| New account, forget the saved result (live) | off | see below |

**Why 1 contract.** Simulated evaluation with a $3,000 target, a $2,000 drawdown that trails the open profit, and the bot's $1,500 stop. Weeks were drawn at random from all five years, for up to 2 years:

| Max contracts | Passed | $2,000 limit broken | Bot stopped itself | Not finished | Typical time to pass |
|---|---|---|---|---|---|
| **1** | **75%** | **0%** | **18%** | 7% | 12 months |
| 1, flags off | 77% | 0% | 16% | 6% | 12 months |
| 2 | 61% | 1% | 38% | 0% | 7 months |
| 3 | 56% | 2% | 42% | 0% | 5 months |

In a market like 2026, 1 contract passed 89% of the time in about 4 to 5 months, and 3 contracts were not noticeably faster. In quiet years like 2022 to 2024, 1 contract is slow: about half of the runs had not finished after 2 years. If only half of the tested profit is real, the chance to pass falls to about 41% (calculated with flags off).

**The bot remembers its result.** Profit and drawdown are saved for each account in `Documents\NinjaTrader 8\MgcSmcAmd_account_<name>.txt`, so restarting NinjaTrader does not reset the $1,500 stop.

- Start the bot on a fresh account. It counts only its own trades, not manual trades or losses from before.
- The $3,000 is counted from closed trades, after the commission that NinjaTrader knows about. Set your commission in NinjaTrader, or the bot can stop a little before your firm's own balance reaches the target.
- If the account is reset but keeps its name, switch on "New account, forget the saved result", enable the bot once, then switch it off again.
- If the saved file cannot be read, the bot does not trade.

Check that your firm allows automated trading and holding a trade from 20:00 to 11:00.

A $200 limit per trade is possible, but with 1 contract it skipped many 2026 setups: +359 points that year instead of +720.

## How it was checked

- The same rules were written twice, in Python for the research and in this C# file. Run over all five years, both took the same 633 trades at the same prices. One candle with a body of exactly 70% was first read differently because of rounding; the C# reading is the correct one.
- 2022 and 2026 were replayed with 1-minute fills: same trades, results within $10.
- An audit of the trade list found no entry outside the sessions, no Monday, holiday or CPI-week violation, never more than 2 trades a day, nothing open after 11:00. The worst trade was -$243 and the worst day -$393. A price gap through the stop can still lose more than $250.
- With size limited to 1 contract, the trades are identical to the previous version. The number of contracts was checked against a separate Python calculation.
- Restarting the bot in the middle of a run gives the same trades, profit and stop as no restart.
- Orders that fill one contract at a time were simulated: each trade is counted once, no leftover order fills after a trade is closed, and the profit total is right.
- It gives the same trades with the PC set to New York, London, India or Sydney time.

- The live Forex Factory file for 28 Dec 2026 to 1 Jan 2027 was read correctly: it found the FOMC minutes and blocked the New Year holiday.

**Not checked yet**
- It compiles against a stand-in for the NinjaTrader API. It has **not been compiled inside NinjaTrader**, which only runs on Windows. If F5 shows an error, send the message.
- Forex Factory only publishes the current week, so the backtest could not include 10:00 news days. Live, the bot takes fewer New York trades than the backtest. Using typical release dates, that would have cost about 160 of the 1,213 points.
- The pattern setups were added after the 2026 result of Setup A was known, so 2026 is a weaker test for the combination than for each part.

*Past results do not promise future results. Futures trading can lose more than you expect. This is a testing tool, not financial advice.*
