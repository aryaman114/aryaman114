# Ict2022ModelStrategy: NinjaTrader 8 strategy

The **ICT 2022 Mentorship Model** for buys and sells on a **1-minute** chart. Entries only in the New York AM session, **09:00 to 11:59**. Intraday only: any open trade is closed at 11:59. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

## How it trades

| Step | Sell | Buy |
|---|---|---|
| 1. Liquidity sweep in an HTF PDA | Price trades above the previous day, Asian (20:00-00:00) or London (02:00-05:00) **high**, and the sweep high is inside a **bearish 60-minute FVG** | Price trades below one of those **lows**, inside a **bullish 60-minute FVG** |
| 2. Displacement + FVG | A strong down candle (body at least 1 x ATR 14 and half of the candle) leaves a bearish FVG | A strong up candle leaves a bullish FVG |
| 3. MSS | Those candles **close below a swing low**, and that swing low is level with one of the three FVG candles | They **close above a swing high** that is level with one of the FVG candles |
| 4. 50% fib | From the sweep high to the low of the move: the FVG must reach the 50% line or higher | From the sweep low to the high of the move: the FVG must reach the 50% line or lower |
| 5. Entry | **Sell limit** in the FVG at the 62% (OTE) level, or the nearest FVG edge if 62% is outside it | **Buy limit**, same rule |
| 6. Stop | 4 ticks above the sweep high | 4 ticks below the sweep low |
| 7. Target | 2 x risk | 2 x risk |

**Details**

* The MSS must come within 60 bars of the sweep. Each sweep gives one setup, and each level is used once a day.
* A 60-minute FVG counts until a 60-minute candle closes through it.
* A trade filled late in the window has little time to reach its target, because everything is closed at 11:59.
* The swing can form before or after the sweep; both are valid in the model.
* While the order waits, the fib follows the move if price extends, so the entry price can change.
* The order is **cancelled** at 11:59, after 30 bars without a fill, or if price takes out the sweep high / low first. A newer setup replaces an unfilled one.
* A setup found before 09:00 can be traded from 09:00, unless price has already returned to its entry price.
* **Max 2 trades a day**, one at a time.
* **Max risk $200 a trade.** If one contract risks more than that, the trade is skipped. With `Contracts (max)` above 1, the size is reduced to fit.

## On the chart

Every line is **1 pixel wide** and every line, box and label is **50% opaque**. Both are settings (`Line width`, `Drawing opacity (%)`), and `Show drawings` turns everything off.

| Drawing | What it shows |
|---|---|
| Orange / blue dashed line | Untouched highs / lows: previous day, Asian, London. The line stops where price sweeps it (*London high swept*) |
| Slate box, *60m FVG (HTF PDA)* | The 60-minute FVG the sweep ran into |
| Aqua line, *MSS* | The swing the MSS closed through |
| Red / green box, *FVG* | The 1-minute sell / buy FVG |
| Violet dotted lines | Fib 0%, 50%, 62% (entry level) and 100% |
| Gold, red, green line | Entry, stop and target with their prices |
| Green / red dashed vertical line | 09:00 entries open / 11:59 entries closed and flat |
| Status text, top left | What each side is waiting for, trades today, last event (normal text, not faded) |

The entry, stop, target and fib lines of a setup that never became a trade are removed.

![Chart drawings](chart-drawings.png)

*Drawn from the strategy's own drawing calls on made-up prices. It is not a NinjaTrader screenshot, so text positions can differ a little.*

## Choices the model leaves open

The picture gives no numbers for these, so they are settings. Test them before you trust them.

| Setting | Default | Alternatives |
|---|---|---|
| Target | `RiskMultiple` (2R) | `OpposingLiquidity`: nearest untouched opposite level at least 2R away, otherwise 2R. `StdDevProjection`: the -2.5 level in the picture |
| Sweep must be inside an HTF FVG | on | The "HTF PDA" step of the checklist. Off gave about 3 times as many trades on random prices |
| Entry fib level | 62 | 50 fills more often with a wider stop; 70.5 fills less often with a tighter one |
| Displacement body | 1.0 x ATR | Lower gives more, weaker setups |
| Flatten time | 1159 | 1555 lets open trades run into the afternoon |

## Install

1. Copy `Ict2022ModelStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New > NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **1-minute** chart (for example MNQ) with the **CME US Index Futures ETH** trading hours and at least 5 days of data. With RTH hours there are no Asian or London levels.
4. **Strategies > Ict2022ModelStrategy**, choose **Sim101**, check the settings, enable it.

**Backtest** in the Strategy Analyzer with 1-minute data, ETH hours, *Order fill resolution = High* (1 tick or 1 second) and your commission. Standard resolution has to guess which came first when one candle touches both stop and target.

## Before live money

* It does not know about news. CPI, FOMC and NFP days can fill far past the stop; turn it off on those days or test them separately.
* Only the two-trade limit and the risk per trade cap the day's loss. There is no separate daily loss limit, and slippage comes on top.
* Do not run it with another strategy on the same account and instrument: their positions net against each other.

## Backtest on real MNQ data

**With these settings the strategy lost money. Do not trade it live.** MNQ 1-minute bars, 3 January 2021 to 22 December 2026, 1 contract, $1.50 commission a trade, 1 tick slippage on stops and timed exits. Run in the test engine in `tests/`, not in NinjaTrader.

| Year | Trades | Win rate | Net | Profit factor | Max drawdown |
|---|---|---|---|---|---|
| 2021 | 22 | 32% | -$355 | 0.51 | $362 |
| 2022 | 21 | 29% | -$133 | 0.86 | $316 |
| 2023 | 19 | 37% | +$217 | 1.39 | $126 |
| 2024 | 24 | 38% | +$110 | 1.13 | $450 |
| 2025 | 24 | 46% | +$345 | 1.35 | $356 |
| 2026 | 17 | 18% | -$847 | 0.35 | $1,045 |
| **All** | **127** | **34%** | **-$663** | **0.88** | **$1,159** |

| Version | Trades | Net | Profit factor |
|---|---|---|---|
| HTF PDA off | 322 | -$2,591 | 0.80 |
| Flat 15:55 | 127 | -$232 | 0.96 |
| HTF PDA off, flat 15:55 | 322 | -$2,520 | 0.82 |
| Next liquidity level as target, flat 15:55 | 124 | -$626 | 0.90 |

Before costs the default settings lost $424, so costs are not the main reason. Buys made $717 (53 trades) and sells lost $1,380 (74 trades). That split was seen after the fact on few trades, so it is an idea to test, not a result. The data is not adjusted at contract rolls, which can distort levels on about four days a year.

### Attempt to improve it: failed

768 combinations of settings (HTF PDA, direction or daily trend filter, start time, flat time, entry level, displacement, target) were run on **2021-2024 only** with `tests/Optimize.cs`. The winner was chosen by rules fixed beforehand: at least 80 trades, 3 of 4 years profitable, similar settings also profitable, then the most reliable average. It was then run once on 2025-2026.

Winner: HTF PDA off, 20-day trend filter, entries from 09:30, flat 15:55, 50% entry level, 3R target.

| Period | Trades | Win rate | Net | Profit factor | Max drawdown |
|---|---|---|---|---|---|
| 2021-2024 (used to choose) | 82 | 32% | +$1,154 | 1.31 | $1,038 |
| **2025-2026 (unseen)** | **47** | **19%** | **-$1,354** | **0.66** | **$2,222** |

Only 351 of the 768 combinations made money even on 2021-2024. The defaults were left as they are, and the trend filter is off. 2025-2026 has now been used, so it can no longer serve as an unseen test for this strategy.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled in NinjaTrader yet**. It compiles as C# 5 against a stand-in for the NinjaTrader API. A bar-by-bar test engine ran:

* scripted days: a sell and its mirrored buy, too early, too late, and no retrace;
* 84 runs of 6 weeks of random prices over 7 setting variants: every order inside the window, risk and reward / risk within the settings, max trades a day, flat on time, and every sweep inside a 60-minute FVG when that filter is on;
* the same prices upside down, where buys must match sells exactly;
* a PC set to Indian time, which gave the same trades as New York time.

On driftless random prices 30% of trades reach the 2R target and the average result is close to zero, as it should be for any strategy there. That shows the test does not look into the future. Every trade of the real-data backtest was also checked against the raw bars by a separate script. If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
