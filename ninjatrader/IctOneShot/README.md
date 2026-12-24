# IctOneShotStrategy: ICT One Shot One Kill for MGC (NinjaTrader 8)

One trade a day (or a week) on **Micro Gold (MGC)**, buys and sells, with the setup from the **1D** time frame and the entry on a **5-minute or 15-minute** chart, and risk limits for a funded account. All times are New York time; the strategy converts bar times itself.

**No proven edge.** The backtest below has too few trades to show that it makes money. Backtest it on real MGC data, then run it on Sim101, before a funded account.

## How it trades

| Step | Buy (sell is the mirror image) |
|---|---|
| 1. Bias (1D) | The last completed day closed **above** the day before's high, or ran its low and closed back inside. An inside day, or one that ran both sides, keeps the previous bias. |
| 2. Sweep (1D) | After midnight, price trades below the **low of one of the last 20 daily candles** that has not been taken yet (yesterday's low is the usual one). |
| 3. MSS (5/15 min) | A candle closes above the last swing high before the sweep low, within 24 candles, and the move leaves a **fair value gap** (displacement). |
| 4. Entry (5/15 min) | Limit order in the **OTE zone** (62–79% retracement of the sweep-to-high leg): at the gap's edge if a gap overlaps the zone, otherwise at 70.5%. If the leg goes higher, the order moves with it. |
| 5. Stop | 10 ticks ($1.00 in price) below the sweep low. |
| 6. Target (1D) | The first untaken daily high between **2R and 3R**; 3R if the next one is further away; 2R if there is none. |
| 7. Done | **One shot**: win or lose, no more trades that day. Flat at 15:55. |

Entry orders work only in the **London (02:00–05:00)** and **New York (07:00–10:00)** kill zones, and never from **08:25 to 08:35** (US data). If price reaches the entry outside those times, the setup is dropped, not chased. A setup is also dropped if it is not filled within 24 candles of the MSS, or if all the highs above have been taken. A new low sends it back to step 3.

![Buy](buy-setup.png)
![Sell](sell-setup.png)

*The sweeps shown are of an Asia low and a London high (**Liquidity from = DayWeekSessions**); with the default 1D setting the swept level is a daily low or high, and the rest is the same. Drawn from the strategy's own drawing calls in the test engine, on made-up prices. Not NinjaTrader screenshots.*

**1D liquidity makes trades rare:** 3 or 4 a year in the backtest below. **Liquidity from = DayWeekSessions** (previous day, previous week, Asia 20:00–00:00 and London levels) trades more often.

**Classic weekly version:** the original One Shot One Kill is one trade a *week* on a *weekly* bias. Set **One shot = PerWeek** and **Bias from = Weekly**.

## Funded account limits

| Limit | Default | What it does |
|---|---|---|
| Risk per trade | $200 | Contracts = risk ÷ stop distance, rounded down (MGC is $10 a point). If one contract risks more than this, there is **no trade**: with $200, any stop over 20 points is skipped. |
| Max contracts | 5 | Upper limit whatever the stop. |
| Daily loss limit | $500 | Open and closed loss together. When hit: flat, no trades until 18:00. |
| Firm's max drawdown | $2,000 | Trails the highest balance, open profit included, and never locks. This is as strict as or stricter than most firms' rule. |
| Stop before drawdown | $300 | At $300 above the failure balance: flat, no more trades. Trade size also shrinks as you get close. |
| Highest balance so far | 0 | **Type this in from your firm's dashboard every time you enable the strategy.** At 0 it uses the current balance, so if you are already below your peak the guard would allow too much loss. |

The defaults suit a typical 50K account; change them to your firm's numbers. The daily limit counts only this strategy's trades, not your manual ones. The drawdown guard needs your connection to report the cash balance; if it does not, the status note says so and no trades are taken.

**Check your firm's rules on bots first.** They differ by firm and between evaluation and funded accounts, and they change. Some firms ban full automation on funded accounts. Ask support in writing.

## Backtest

Run in the test engine described below, not in NinjaTrader. MGC futures data was not available, so the prices are gold proxies on 1-minute bars, limited to MGC trading hours:

* **Dec 2025 – Dec 2026:** Binance gold contract XAUUSDT. The better proxy.
* **Jan 2024 – Dec 2025:** PAXG, a gold-backed token. Thinner trading, so a rougher check.

$200 risk per trade, default settings, $1.50 commission per contract round trip, 1 tick slippage on stops and flat exits.

| Liquidity | Chart | Period | Trades | Won | Net | Profit factor | Max drawdown |
|---|---|---|---|---|---|---|---|
| **Daily1D** (default) | 5 min | Dec 2025 – Dec 2026 | 3 | 33% | +$234 | 1.82 | $285 |
| | | 2024 – 2025 | 11 | 27% | +$409 | 1.35 | $775 |
| **Daily1D** (default) | 15 min | Dec 2025 – Dec 2026 | 4 | 50% | +$865 | 4.28 | $264 |
| | | 2024 – 2025 | 7 | 14% | −$508 | 0.47 | $966 |
| DayWeekSessions | 5 min | Dec 2025 – Dec 2026 | 50 | 30% | +$1,260 | 1.22 | **$2,367** |
| | | 2024 – 2025 | 63 | 32% | +$573 | 1.08 | $1,672 |
| DayWeekSessions | 15 min | Dec 2025 – Dec 2026 | 31 | 35% | +$1,522 | 1.50 | $680 |
| | | 2024 – 2025 | 46 | 24% | −$2,173 | 0.62 | **$2,806** |

* No row is statistically different from zero. The largest sample (5 min, sessions, 113 trades) averages +0.09R per trade with an error of ±0.16R.
* **Bold drawdowns** are over $2,000, enough to fail a typical 50K account. The live drawdown guard is not active in a backtest. Drawdown is measured on closed trades, so the real trailing figure would be higher.

## Install

1. Copy `IctOneShotStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open an **MGC** chart (current front month), **5 Minute** or **15 Minute**, with **40 or more days to load**. The setup needs 20 completed daily candles. Use the default full-session (ETH) trading hours.
4. Backtest in the **Strategy Analyzer** with your commission set. Slippage is preset to 1 tick.
5. On the chart: **Strategies → IctOneShotStrategy**, account **Sim101**, enable.

The status note (top left) shows the bias, what each side is waiting for, today's result and the drawdown guard. The NinjaScript Output window logs every step and why each setup was dropped.

**Good to know**

* The chart must be MGC and 5 or 15 minutes. On anything else it does not trade and says why.
* Edit **News blackouts** for the day, for example `0825-0835,0955-1005`. It only blocks *entries*; an open trade keeps its stop and target.
* When you enable it, today's earlier bars are replayed. If a setup already filled in that replay, the shot counts as used and it waits for the next day.
* Keep the PC on and connected while a trade is open.

## How it was checked

NinjaTrader only runs on Windows, so this file **has not been compiled inside NinjaTrader yet**. It compiles as C# 5 against a stand-in for the NinjaTrader API, and a test engine ran it on **made-up** 1-minute prices (the backtest above uses real ones):

* 5- and 15-minute charts, several settings, with late cancels and part-fills like a live account: every order inside the kill zones, risk within the limit, reward:risk in range, one shot respected, flat on time.
* Buys and sells are exact mirror images: flipping the prices upside down gives the same trades the other way round.
* The daily limit, the drawdown stop, an unreadable balance and a wrong chart all behave as described.
* On purely random prices the average trade is about zero (slightly negative), as it should be: no hidden look-ahead. It also means the rules are not an edge by themselves; only real MGC data can show one.

If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
