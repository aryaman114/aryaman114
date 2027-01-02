# MgcSmcAmdStrategy (NinjaTrader 8, MGC, 5-minute chart)

Trades Micro Gold in the Asia and New York sessions, both directions, set up for a **$50,000 account with a $2,000 drawdown limit**: **1 contract** and at most **$250 at risk per trade** in long mode, the default (up to 2 contracts and $160 in steady mode). The target is always larger than the risk. It reads the higher timeframes first, waits for confirmation on the 5-minute chart, then enters.

![Monthly results](monthly-results.png)

## Three modes

| | **Long mode (default)** | Steady mode | Steady mode off |
|---|---|---|---|
| Target | 6 times the risk | at least 12 points and at least 1.5 times the risk | 5 times the risk |
| Everything closed at | **16:00** | 11:00 | 11:00 |
| Max contracts | 1 | 2 | 1 |
| Max risk per trade, all contracts together | $250 | $160 | $250 |
| Five-year profit | **$16,036 ($267 a month)** | $9,337 ($156 a month) | $14,595 ($243 a month) |
| Losing years | none | none | none |
| Largest drawdown | $1,350 | $1,556 | $1,813 |
| Worst trade | -$243 | -$155 | -$243 |
| Worst month | -$884 | -$678 | -$815 |
| Trades / winners | 375 / 33% | 346 / 43% | 379 / 38% |
| Average win / average loss | $287 / $78 | $191 / $96 | $223 / $76 |
| Longest run of losses | 14 | 14 | 14 |

| Profit by year | 2022 | 2023 | 2024 | 2025 | 2026 |
|---|---|---|---|---|---|
| Long mode | +$2,160 | +$377 | +$2,350 | +$1,787 | +$9,363 |
| Steady mode | +$2,874 | +$660 | +$3,108 | +$2,222 | +$473 |
| Steady mode off | +$1,856 | +$176 | +$2,634 | +$1,070 | +$8,860 |

- **Steady mode** has the smallest loss per trade. 86% of its targets are 12 to 15 points away; the rest go up to 23 points, because a wider stop needs a larger target. It skips every trade that needs a stop of more than 15 points. In 2026 gold moved so much that only 25 trades were left, and none in February and March.
- **Steady mode off** earns more, but 61% of its profit came from 2026.
- **Long mode** lets winners run past 11:00. Two in three trades lose, and 58% of the profit came from 2026.
- **The bot's own $1,500 stop.** With the profit stop off, it ended a five-year replay on 24 March 2023 in steady mode and on 4 November 2025 with steady mode off. Long mode was never stopped. With the default $3,000 profit stop, all three modes reached the $3,000 first.
- No month-by-month steady income in any mode: 35 of 60 months made money in steady mode, 39 with it off, and 37 in long mode.

## Fake-trade filter (delta)

![Average result by delta](delta-filter.png)

The bot adds up an **estimated delta** from 18:00: buying minus selling, in percent of the day's volume. It skips a buy when that is above +12.5%, and a sell when it is below -12.5%. By then most of the move has often already happened. The status text on your chart shows the delta of the day, and every skipped trade is written to the Output window.

| | Steady: filter off | **Steady: on** | Steady off: filter off | **Steady off: on** | Long: filter off | **Long: on** |
|---|---|---|---|---|---|---|
| Trades | 480 | **346** | 506 | **379** | 497 | **375** |
| Trades stopped out | 275 | **187** | 316 | **222** | 337 | **243** |
| Five-year profit | $8,582 | **$9,337** | $12,954 | **$14,595** | $15,786 | **$16,036** |
| Profit per trade | $18 | **$27** | $26 | **$39** | $32 | **$43** |
| Largest drawdown | $1,274 | **$1,556** | $3,084 | **$1,813** | $2,081 | **$1,350** |
| Longest run of losses | 7 | **14** | 13 | **14** | 13 | **14** |
| Shifted candles, average | $1,591 | **$2,256** | $5,771 | **$6,726** | $7,633 | **$8,060** |

- **It cannot see every fake trade.** More than half of the trades still hit the stop. Of the 141 steady-mode trades it skips, 91 were losers and 50 were winners, and together they made nothing (-$47). So the main gain is the same money with about a quarter fewer trades.
- **In steady mode the drawdown and the longest run of losses got worse**, because some winners between the losses are skipped.
- Every limit from 10% to 15% helped steady mode. Long mode had a smaller drawdown with all of them, but about the same profit. Six ways to estimate delta were tried, and the result was similar with each. One of them uses no volume at all, so the gain comes from how one-sided the day is, not from volume.
- Skipping the same number of trades at random did as well in about 3% of trials. Many filters were tried before this one, so part of the gain is probably luck.

**Using delta as confirmation loses money.** Taking a trade only when the day's delta agrees with it cut the five-year profit from $8,582 to $4,066 in steady mode and from $15,786 to $8,428 in long mode.

**This is not real order-flow delta.** The price files hold only the total volume, not which trades were buys and sells, so real delta could not be tested. The estimate compares each candle's price change with the usual change. It needs no extra data or licence.

### Long mode

![Two long-mode trades](long-mode.png)

On by default since the choice to let winners run past 11:00. New trades still stop at 10:00. Switch it off under **0. Long mode** to close everything at 11:00 again; the bot then uses steady mode.

- Of 375 entries that both versions took, holding until 16:00 was better 81 times, worse 61 times, and made no difference 233 times.
- Every target from 5R to 20R with a 16:00 close made between $15,100 and $16,100, so the result does not depend on one exact number.
- On the Friday after Thanksgiving, 24 December and 3 July the market can close early, so everything is closed at 12:30.
- A trade can be open during 14:00 news such as the Fed decision. The stop is in the market, but it can slip.
- Check that your firm allows holding until 16:00.

## Read this first: expect less than the test

The bot was run again on 2022 and 2026 with its candles starting 1, 2, 3 or 4 minutes later. A solid strategy should earn about the same. Every mode still made money all four times, but less: steady mode kept **75%** of its profit ($2,256 on average instead of $2,990), with steady mode off it was **70%** ($6,726 instead of $9,579), and long mode kept **82%** ($8,060 instead of $9,847). So part of the results is luck of the exact candle times.

The modes were also chosen after seeing all five years. Trade on Sim101 for a few months before paying for an evaluation.

One MGC point is $10. Costs are $1.60 commission per contract plus 2 ticks slippage on every market and stop order.

**The goal of 50 to 100 points ($500 to $1,000) a month** is not reached on average in any mode. In long mode 17 of 60 months reached $500, and in the other two modes 16.

**Number of contracts.** The bot takes as many as fit inside the risk limit, including a $10 cost allowance for each. In steady mode a stop of up to 7 points gives 2 contracts and a wider stop gives 1, so the risk per trade stays at $160 in total. 252 of the 346 trades used 2 contracts.

| Steady mode | Five-year profit | Largest drawdown | Worst month |
|---|---|---|---|
| 1 contract | $5,040 | $817 | -$469 |
| **up to 2 (standard)** | **$9,337** | **$1,556** | **-$678** |
| up to 3 | $10,718 | $1,934 | -$680 |

## How it trades

All times are New York. The trading day starts at 18:00 the evening before, so "Tuesday" includes Monday evening.

1. **Regime.** Daily = direction of the last five closes. H4 and H1 = market structure with protected swings. Asia trades need the daily direction. New York trades need daily, H4 and H1 to agree.
2. **Setup A, sweep + MSS (AMD / Judas swing).** Price takes liquidity against the regime, then a candle closes back through the last swing and leaves an FVG.
   - Asia liquidity: the 18:00-20:00 range, the previous 13:00-17:00 range, the previous day's high and low. Entry is a limit order at the FVG edge.
   - New York liquidity: the last M15 and 5-minute swings, swept after 08:30. Entry is at market on the MSS close.
3. **Setup B, displacement.** One very large candle in the regime direction: at least 2.5 times the average candle, with a body of at least 70%. Entry at market on its close, stop at the middle of the candle.
4. **Setup C, 08:30 range.** Breakout of the 08:30-08:45 high or low in the regime direction, until 10:00. Stop at the middle of the range.
5. **Fake-breakout filter** (setup C). The candle must close through the line, its body must be at least 60% of the candle, it must be at least as large as the average candle, and the regime must agree.
6. **Fake-trade filter** (all setups). No trade when the day's estimated delta is already more than 12.5% in the trade direction (see above).
7. **Exit.** The stop is always at least 15% of the average daily range away, and behind the sweep for setup A. The size follows from the stop (see above). The target depends on the mode (see above). Everything is closed at 16:00 (long mode off: 11:00).

![Example trades](example-trades.png)

| Rule | Setting |
|---|---|
| Asia entries | 20:00 to 00:00 |
| New York entries | 08:35 to 10:00, after the 08:30 news |
| London close | no new trades; open trades may run until 16:00 (long mode off: all closed at 11:00) |
| Trades a day | 2 at most |
| Monday | no Sunday-night Asia and no Monday New York; Monday-night Asia counts as Tuesday |
| CPI week | Monday-night Asia only, then nothing until Friday New York |
| US holidays | no trades |
| Live news | Forex Factory weekly file: New York waits for the last red USD event before 10:00 |

## Which timeframe is best?

![Results by timeframe](timeframe-results.png)

**5 minutes, and the bot stays on it.** This was measured with the earlier 3R target and $250 risk, before the delta filter. All five years (1 to 3 minutes cannot be tested for 2023 to 2025, because there is no 1-minute data):

| Timeframe | Trades | Profit | Largest drawdown |
|---|---|---|---|
| **5 min** | 538 | **+$9,506** | $2,295 |
| 10 min | 316 | +$2,553 | $3,200 |
| 15 min | 229 | +$2,289 | $1,919 |
| 30 min | 74 | +$2,757 | $1,055 |

- The bot's settings were chosen on 5-minute candles, which favours that timeframe. The shifted 5-minute runs (black dots) are no better than 3 minutes.
- 1 and 2 minutes took many more trades for much less profit.

## Chart patterns were removed

Head and shoulders, triangles, rectangle, double top / bottom, wedge, pennant and flag and pole are no longer in the code. Removing them lowered the test result (measured with the earlier 3R target, before the delta filter):

| 1 contract | With patterns (no flag) | Without patterns |
|---|---|---|
| Five-year profit | $12,126 | $9,506 |
| Largest drawdown | $1,450 | $2,295 |
| Evaluation passed (simulated) | 77% | 66% |
| 2022 and 2026 with shifted candles, average | $3,206 | $2,648 |

Commit `495cde7` still holds the version with patterns.

## Which setups made money

The trades of each setup:

| Long mode | Trades | 2022 | 2023 | 2024 | 2025 | 2026 | Total |
|---|---|---|---|---|---|---|---|
| Sweep + MSS | 184 | +$817 | +$21 | +$1,111 | -$673 | +$3,729 | +$5,006 |
| Displacement | 128 | +$928 | +$418 | +$1,041 | +$1,779 | +$3,423 | +$7,589 |
| 08:30 range | 63 | +$415 | -$63 | +$198 | +$681 | +$2,211 | +$3,441 |

| Steady mode | Trades | 2022 | 2023 | 2024 | 2025 | 2026 | Total |
|---|---|---|---|---|---|---|---|
| Sweep + MSS | 161 | +$554 | +$450 | +$1,511 | +$573 | -$939 | +$2,149 |
| Displacement | 123 | +$1,582 | +$538 | +$789 | +$969 | +$785 | +$4,663 |
| 08:30 range | 62 | +$738 | -$328 | +$808 | +$680 | +$627 | +$2,525 |

| Steady mode off | Trades | 2022 | 2023 | 2024 | 2025 | 2026 | Total |
|---|---|---|---|---|---|---|---|
| Sweep + MSS | 184 | +$744 | +$169 | +$1,033 | -$866 | +$2,758 | +$3,839 |
| Displacement | 130 | +$642 | +$48 | +$975 | +$1,726 | +$4,618 | +$8,009 |
| 08:30 range | 65 | +$469 | -$42 | +$626 | +$210 | +$1,484 | +$2,747 |

## What was tried to earn more

All of this was measured before the delta filter was added.

- **Other ways to avoid fake trades did not help in every mode:** waiting for one more candle in the trade direction, leaving early when the trade goes wrong at once, leaving after one or two hours without profit, no entry far from the average price, a stronger MSS candle, and a volume limit. Entering on a small pullback instead of at market helped steady mode, hurt long mode, and added nothing once the delta filter was on.
- **A larger target helped.** 2R, 3R, 4R and 5R made $5,060, $9,506, $11,338 and $12,954 in five years, and 4R and 5R beat 3R on all five candle timings. Beyond 5R the five-year profit falls again. Nearly all of the gain came from 2026, when gold trended strongly.
- **Very tight stops did not help.** Cutting every stop to 5 or 7.5 points lost more trades than it saved: with a 12-point target, $2,153 and $2,467 instead of $5,307.
- **Moving the stop to breakeven did not help.** After 5 points in profit it raised the winners from 45% to 55%, but lowered the profit from $5,307 to $3,916.
- **Changing the other settings did not help.** 17,496 combinations were tested on the earlier version with patterns. Picking the best one on past years and trading it the next year did worse than leaving the bot alone.
- **New entry types helped.** Of 27 tried, displacement and the 08:30 range were kept. Random entries in the same sessions and direction did as well in only 1 to 2% of trials.
- **Fewer, stricter trades did not help.** Asia trades only when H4 or H1 agrees with the daily direction, one trade a day, only buys or only sells: each one lowered the total profit.
- **Adding a contract to a winning trade** raised the profit to about $18,000, but the largest drawdown grew to about $4,000, so it was not built in.
- Did not help: London session, trailing stops, holding longer, a bigger risk cap, a third trade a day, starting New York at 07:00 before the news.

## Install

1. Copy `MgcSmcAmdStrategy.cs` into `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. **New > NinjaScript Editor**, open the file, press **F5**.
3. Open a **5-minute MGC** chart with the default (18:00 to 17:00) trading hours and **60 days** to load.
4. **Strategies > MgcSmcAmdStrategy**, choose **Sim101**, enable. If an older version is already on the chart, remove it and add it again: NinjaTrader keeps the old settings otherwise.

Run it in the Strategy Analyzer first, then on Sim101 for a few weeks, then on an evaluation account.

## Settings for the $50,000 account

| Setting | Default | What it does |
|---|---|---|
| Long mode | on | target 6R and everything closed at 16:00; while it is on, the steady-mode settings are not used |
| Steady mode | on | fixed target in points with a smaller risk; used only when long mode is off |
| Steady mode: target | 12 points | the smallest target |
| Steady mode: max risk per trade | $160 | total for all contracts, costs included; skips the trade if 1 contract does not fit |
| Steady mode: max contracts | 2 | the second contract is used only when both fit inside $160 |
| Steady mode: target at least this many times the risk | 1.5 | keeps the reward larger than the risk |
| Max risk per trade | $250 | the limit in long mode and with steady mode off; also an upper limit for steady mode |
| Target (R) | 5 | used only when steady mode and long mode are off |
| Max contracts | 1 | not used in steady mode; keep it at 1 for a $2,000 limit |
| Fake-trade filter | on | skips a trade when the day's delta is too one-sided |
| Fake-trade filter: max delta | 12.5% | lower = fewer trades; 10% to 15% gave similar results |
| Cost allowance per contract | $10 | room for commission and about 4 ticks of slippage each way |
| Daily loss limit (live) | $500 | no new trades that day |
| Stop after this drawdown (live) | $1,500 | stops the bot; leaves room for one more full loss before $2,000 |
| Stop after this profit (live) | $3,000 | no new trades once the evaluation target is reached; set it to 0 on a funded account |
| New account, forget the saved result (live) | off | see below |

**Chance to pass an evaluation.** Simulated with a $3,000 target, a $2,000 drawdown that trails the open profit, and the bot's $1,500 stop. Weeks were drawn at random from all five years, for up to 2 years:

| | Passed | $2,000 limit broken | Bot stopped itself | Not finished | Typical time to pass | Passed if only half the profit is real |
|---|---|---|---|---|---|---|
| Steady mode, 1 contract | 25% | 0% | 4% | 71% | 19 months | 7% |
| Steady mode, up to 2 | 70% | 0% | 13% | 17% | 14 months | 34% |
| Steady mode, up to 3 | 72% | 0% | 19% | 8% | 12 months | 39% |
| Steady mode off, 1 contract | 87% | 0% | 8% | 5% | 11 months | 48% |
| **Long mode, 1 contract (default)** | **82%** | **1%** | **14%** | 3% | 9 months | 45% |

Steady mode with 1 contract is safer but slow. It suits a funded account better than an evaluation with a large profit target.

**The bot remembers its result.** Profit and drawdown are saved for each account in `Documents\NinjaTrader 8\MgcSmcAmd_account_<name>.txt`, so restarting NinjaTrader does not reset the $1,500 stop.

- Start the bot on a fresh account. It counts only its own trades, not manual trades or losses from before.
- The $3,000 is counted from closed trades, after the commission that NinjaTrader knows about. Set your commission in NinjaTrader, or the bot can stop a little before your firm's own balance reaches the target.
- If the account is reset but keeps its name, switch on "New account, forget the saved result", enable the bot once, then switch it off again.
- If the saved file cannot be read, the bot does not trade.
- **Do not restart NinjaTrader or switch the bot off while a trade is open.** After a restart the bot waits for its next trade and does not take over the open one. Check your account, and close that trade yourself by 16:00.

Check that your firm allows automated trading and holding a trade from 20:00 to 16:00 (11:00 with long mode off). Keep NinjaTrader running until then, because the bot closes the trade itself.

## How it was checked

- The same rules were written twice, in Python for the research and in this C# file. With the delta filter off and steady mode off, 504 of the 506 trades are the same, at the same prices; in long mode it is 496 of 497. The difference starts with one candle with a body of exactly 70%, which Python misses because of rounding; the C# reading is the correct one.
- The delta filter was also written twice: 22 runs (steady and long mode, five years and all shifted candles) gave exactly the same trades. With the filter off, the trades are the same as before it was added. Without volume data the filter does nothing.
- Before the filter was added, every steady-mode exit was calculated again by a separate script: 479 of 480 are identical, and one differs by a single tick because its target fell between two ticks. The planned reward was never less than 1.5 times the risk (1.4 times after costs).
- 2022 and 2026 were replayed with 1-minute fills: same trades, results within $10.
- An audit of the trade list found no entry outside the sessions, no Monday, holiday or CPI-week violation, never more than 2 trades a day, nothing open after 11:00 (16:00 in long mode) and nothing held into the next trading day. The worst trade was -$155 in steady mode and -$243 in the other two. A price gap through the stop can still lose more than the limit.
- With steady mode off and a 3R target, the trades are identical to the earlier version. The limit of 2 contracts changes only the size of the steady-mode trades, not the entries or exits.
- Restarting the bot in the middle of a run gives the same trades, profit and stop as no restart. This is a simulation; see the warning above about a restart with an open trade.
- Orders that fill one contract at a time were simulated: each trade is counted once, no leftover order fills after a trade is closed, and the profit total is right.
- It gives the same trades with the PC set to New York, London, India or Sydney time.
- The live Forex Factory file for 28 Dec 2026 to 1 Jan 2027 was read correctly: it found the FOMC minutes and blocked the New Year holiday.

**Not checked yet**
- It compiles against a stand-in for the NinjaTrader API. It has **not been compiled inside NinjaTrader**, which only runs on Windows. If F5 shows an error, send the message.
- Forex Factory only publishes the current week, so the backtest could not include 10:00 news days. Live, the bot takes fewer New York trades than the backtest. Using typical release dates, that cost the earlier version about 13% of its profit.
- Every year of the data has now been used for testing, so there is no unseen period left to prove the result. Sim101 is the next real test.

*Past results do not promise future results. Futures trading can lose more than you expect. This is a testing tool, not financial advice.*
