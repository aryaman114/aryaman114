# MgcSmcAmdStrategy (NinjaTrader 8, MGC, 5-minute chart)

Trades Micro Gold in the Asia and New York sessions, both directions, set up for a **$50,000 account with a $2,000 drawdown limit**: **1 contract** and at most **$250 at risk per trade**. It reads the higher timeframes first, waits for confirmation on the 5-minute chart, then enters.

![Monthly results](monthly-results.png)

## Read this first: expect much less than the test

The same 5-minute bot was run again on 2022 and 2026 with its candles starting 1, 2, 3 or 4 minutes later. A solid strategy should earn about the same. This one still made money all four times, but only **about 40% as much**: $1,494 to $3,105, average $2,648, instead of $6,418. So a good part of the results below is luck of the exact candle times.

If 40% is what is real, expect roughly $60 a month with 1 contract, and a chance of about **3 in 10** to pass a $3,000 evaluation instead of 2 in 3. Trade it on Sim101 for a few months before paying for an evaluation.

## Results on your data (2022 to 2026, after costs)

| Year | Trades | Winners | Profit | Per month | Largest drawdown |
|---|---|---|---|---|---|
| 2022 | 98 | 41% | +$1,646 | $137 | $520 |
| 2023 | 109 | 30% | -$59 | -$5 | $731 |
| 2024 | 125 | 39% | +$1,672 | $139 | $604 |
| 2025 | 111 | 37% | +$484 | $40 | $2,295 |
| 2026 | 95 | 44% | +$5,763 | $480 | $1,135 |
| **All** | **538** | **38%** | **+$9,506** | **$158** | **$2,295** |

**The 2025 drawdown is larger than this account allows.** In a replay of all five years with the profit stop off, the bot's own $1,500 stop ended trading on 13 June 2025.

One MGC point is $10. Costs are $1.60 commission per contract plus 2 ticks slippage on every market and stop order.

**The goal of 50 to 100 points ($500 to $1,000) a month.** The five-year average is $158 a month, and 12 of 60 months reached $500. Gold moved about 4 times as much in 2026 as in 2022, and even 2026 averaged just under $500.

About 6 in 10 trades lose. The longest run of losses was 13 in a row, in 2025, and the worst month was -$754.

**Using more contracts.** "Max contracts" can be set to 2 or 3. The bot then takes as many as fit inside the same $250, including a $10 cost allowance for each: a 7-point stop gives 3, a 10-point stop gives 2, a 15-point stop gives 1. With up to 3 the average was $310 a month and 22 months reached $500, but the largest drawdown was $3,530.

## How it trades

All times are New York. The trading day starts at 18:00 the evening before, so "Tuesday" includes Monday evening.

1. **Regime.** Daily = direction of the last five closes. H4 and H1 = market structure with protected swings. Asia trades need the daily direction. New York trades need daily, H4 and H1 to agree.
2. **Setup A, sweep + MSS (AMD / Judas swing).** Price takes liquidity against the regime, then a candle closes back through the last swing and leaves an FVG.
   - Asia liquidity: the 18:00-20:00 range, the previous 13:00-17:00 range, the previous day's high and low. Entry is a limit order at the FVG edge.
   - New York liquidity: the last M15 and 5-minute swings, swept after 08:30. Entry is at market on the MSS close.
3. **Setup B, displacement.** One very large candle in the regime direction: at least 2.5 times the average candle, with a body of at least 70%. Entry at market on its close, stop at the middle of the candle.
4. **Setup C, 08:30 range.** Breakout of the 08:30-08:45 high or low in the regime direction, until 10:00. Stop at the middle of the range.
5. **Fake-breakout filter** (setup C). The candle must close through the line, its body must be at least 60% of the candle, it must be at least as large as the average candle, and the regime must agree.
6. **Exit.** The stop is always at least 15% of the average daily range away, and behind the sweep for setup A. The size follows from the stop (see above). Target 3R. Everything is closed at 11:00.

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

## Which timeframe is best?

![Results by timeframe](timeframe-results.png)

**5 minutes, and the bot stays on it.** All five years (1 to 3 minutes cannot be tested for 2023 to 2025, because there is no 1-minute data):

| Timeframe | Trades | Profit | Largest drawdown |
|---|---|---|---|
| **5 min** | 538 | **+$9,506** | $2,295 |
| 10 min | 316 | +$2,553 | $3,200 |
| 15 min | 229 | +$2,289 | $1,919 |
| 30 min | 74 | +$2,757 | $1,055 |

- The bot's settings were chosen on 5-minute candles, which favours that timeframe. The shifted 5-minute runs (black dots) are no better than 3 minutes.
- 1 and 2 minutes took many more trades for much less profit.

## Chart patterns were removed

Head and shoulders, triangles, rectangle, double top / bottom, wedge, pennant and flag and pole are no longer in the code. Removing them lowered the test result:

| 1 contract | With patterns (no flag) | Without patterns |
|---|---|---|
| Five-year profit | $12,126 | $9,506 |
| Largest drawdown | $1,450 | $2,295 |
| Evaluation passed (simulated) | 77% | 66% |
| 2022 and 2026 with shifted candles, average | $3,206 | $2,648 |

Commit `495cde7` still holds the version with patterns.

## Which setups made money

The trades of each setup inside this version, 1 contract:

| Setup | Trades | 2022 | 2023 | 2024 | 2025 | 2026 | Total |
|---|---|---|---|---|---|---|---|
| Sweep + MSS | 198 | +$498 | +$153 | +$1,077 | -$196 | +$2,620 | +$4,151 |
| Displacement | 246 | +$612 | -$304 | +$220 | +$521 | +$1,846 | +$2,894 |
| 08:30 range | 94 | +$537 | +$91 | +$375 | +$160 | +$1,297 | +$2,461 |

## What was tried to earn more

These tests were done on the earlier version that still traded patterns.

- **Changing the settings did not help.** 17,496 combinations were tested. Picking the best one on past years and trading it the next year did worse than leaving the bot alone.
- **New entry types helped.** Of 27 tried, displacement and the 08:30 range were kept. Random entries in the same sessions and direction did as well in only 1 to 2% of trials. They were chosen after seeing all five years, so expect less from them live.
- Did not help: London session, other exits (trailing, breakeven, holding longer), a bigger risk cap, starting New York at 07:00 before the news. A 4R target gained almost only in 2026, so the target stays at 3R.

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
| **1** | **66%** | **0.4%** | **21%** | 13% | 13 months |
| 2 | 60% | 1% | 39% | 0% | 8 months |
| 3 | 57% | 2% | 42% | 0% | 5 to 6 months |

In a market like 2026, 1 contract passed 89% of the time in about 5 to 6 months, and more contracts were no faster. In quiet years like 2022 to 2024, 1 contract is slow: about two thirds of the runs had not finished after 2 years. If only 40% of the tested profit is real, the chance to pass falls to about 29%, and the bot stops itself in about 55% of the runs.

**The bot remembers its result.** Profit and drawdown are saved for each account in `Documents\NinjaTrader 8\MgcSmcAmd_account_<name>.txt`, so restarting NinjaTrader does not reset the $1,500 stop.

- Start the bot on a fresh account. It counts only its own trades, not manual trades or losses from before.
- The $3,000 is counted from closed trades, after the commission that NinjaTrader knows about. Set your commission in NinjaTrader, or the bot can stop a little before your firm's own balance reaches the target.
- If the account is reset but keeps its name, switch on "New account, forget the saved result", enable the bot once, then switch it off again.
- If the saved file cannot be read, the bot does not trade.

Check that your firm allows automated trading and holding a trade from 20:00 to 11:00.

A $200 limit per trade is possible, but it skips 20 trades: $7,757 in five years instead of $9,506.

## How it was checked

- The same rules were written twice, in Python for the research and in this C# file. Run over all five years, 537 of the 538 trades are the same, at the same prices. The other one comes from a candle with a body of exactly 70%, which Python misses because of rounding; the C# reading is the correct one.
- 2022 and 2026 were replayed with 1-minute fills: same trades, results within $10.
- An audit of the trade list found no entry outside the sessions, no Monday, holiday or CPI-week violation, never more than 2 trades a day, nothing open after 11:00. The worst trade was -$243 and the worst day -$393. A price gap through the stop can still lose more than $250.
- After the patterns were removed, the trades are identical to the previous version with every pattern switched off.
- Restarting the bot in the middle of a run gives the same trades, profit and stop as no restart.
- Orders that fill one contract at a time were simulated: each trade is counted once, no leftover order fills after a trade is closed, and the profit total is right.
- It gives the same trades with the PC set to New York, London, India or Sydney time.
- The live Forex Factory file for 28 Dec 2026 to 1 Jan 2027 was read correctly: it found the FOMC minutes and blocked the New Year holiday.

**Not checked yet**
- It compiles against a stand-in for the NinjaTrader API. It has **not been compiled inside NinjaTrader**, which only runs on Windows. If F5 shows an error, send the message.
- Forex Factory only publishes the current week, so the backtest could not include 10:00 news days. Live, the bot takes fewer New York trades than the backtest. Using typical release dates, that cost the earlier version about 13% of its profit.
- Every year of the data has now been used for testing, so there is no unseen period left to prove the result. Sim101 is the next real test.

*Past results do not promise future results. Futures trading can lose more than you expect. This is a testing tool, not financial advice.*
