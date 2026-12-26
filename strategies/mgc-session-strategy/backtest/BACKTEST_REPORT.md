# MGC backtest: Opening Range Breakout v3.36 (15-minute)

A full backtest of `ninjatrader/MGCOpeningRangeBreakout.cs` (v3.36, default settings) on real Micro Gold futures data. v3.37 gives identical results: its monthly target of +100 points per contract was never reached in January. The NinjaScript bot itself was run bar by bar through the data, with fills simulated minute by minute.

> **Read this first.** The only MGC data available here is **3 weeks (1–22 Jan 2026)**, and the bot's settings were chosen on these same weeks. So this is an **in-sample** test: it shows the bot works as designed, not that it will make money in other months. Section 8 explains how to test it on years of data in NinjaTrader.

---

## 1. Test setup

| Item | Value |
|---|---|
| Market | MGC (Micro Gold), contract 02-26; 1 point = $10 per contract, tick $0.10 = $1 |
| Data | NinjaTrader 1-minute export, 1–22 Jan 2026 (15 trading days), built into 15-minute candles, New York time, ETH session (18:00–17:00) |
| Strategy | MGCOpeningRangeBreakout v3.36, all default settings |
| Size | 2 contracts per trade (target 1 = +10 points, target 2 = +20 points, runner stop to entry + 1 after target 1) |
| Sessions traded | New York (range 08:30–09:00, limit entry, flat 11:30) and Asia (range 20:00–20:30, market entry, flat 00:00); no trades on Monday's trading day |
| Market orders | Filled at the next candle's open plus **1 tick of slippage** |
| Limit orders | Filled only when price **trades through** the limit by a tick (NinjaTrader's *fill limit on touch* off) |
| Stops | Checked minute by minute, **1 tick of slippage**; stop prices rounded to the tick |
| Targets | Filled at the target price when a 1-minute bar reaches it |
| Commission | **$1.00 per contract round trip** (included in every figure) |

---

## 2. Performance summary

NinjaTrader's Strategy Analyzer counts **each contract as one trade**, so 8 positions of 2 contracts show as 16 trades.

| Statistic | Value |
|---|---|
| **Total net profit** | **+$1,238.00** |
| Gross profit | $1,370.00 |
| Gross loss | −$132.00 |
| Commission (included) | $16.00 |
| **Profit factor** | **10.38** |
| **Max drawdown** (closed trades) | **−$132.00** |
| Total # of trades (contracts) | 16 |
| **Percent profitable** | **75.0%** (12 of 16) |
| # of winning / losing trades | 12 / 4 |
| Average trade | +$77.38 |
| Average winning / losing trade | +$114.17 / −$33.00 |
| Ratio avg win / avg loss | 3.46 |
| Largest winning / losing trade | +$199.00 / −$47.00 |
| Max consecutive winners / losers | 6 / 4 |

Per position (both contracts together):

| Statistic | Value |
|---|---|
| Positions | **8** (6 winners, 2 losers) |
| Average position | +$154.75 |
| Average winner / loser | +$228.33 / −$66.00 |
| Largest winner / loser | +$298 / −$94 |
| Positions stopped out | **0 of 8** (both losers were time exits) |
| Average time in a trade | 1 h 36 min |
| Trades per trading day | 0.53 (8 in 15 days; never 2 on one day) |
| Days with a trade | 8: 6 positive, 2 negative (best +$298, worst −$94) |
| **Points per contract** (after costs) | **+61.9** in 15 trading days (gross +62.7); per trade: +15.0, +15.0, +9.5, −4.6, −1.8, +9.2, +5.4, +14.9 |
| Pace | about $1,700, or about **87 points per contract**, per 21 trading days at January's rate (not a forecast) |

![Equity curve: closed-trade profit through January 2026, with the drawdown from the high shaded](equity_jan2026_15min.png)

---

## 3. Breakdown

| Group | Trades | Winners | Net |
|---|---|---|---|
| **New York** | 3 | 3 | +$703 |
| **Asia** | 5 | 3 | +$535 |
| Buys | 6 | 4 | +$752 |
| Sells | 2 | 2 | +$486 |
| Week of 29 Dec (2 Jan) | 1 | 1 | +$298 |
| Week of 5 Jan | 3 | 2 | +$392 |
| Week of 12 Jan | 3 | 2 | +$252 |
| Week of 19 Jan | 1 | 1 | +$296 |

---

## 4. Every trade

| # | Entry (NY time) | Session | Side | Entry price | Contract 1 (target +10) | Contract 2 (runner) | Net |
|---|---|---|---|---|---|---|---|
| 1 | Fri 02 Jan 09:47 | New York | Sell (limit) | 4373.5 | Target 09:58: +$99 | Target 2 10:04: +$199 | **+$298** |
| 2 | Tue 06 Jan 09:16 | New York | Buy (limit) | 4478.6 | Target 09:34: +$99 | Target 2 09:52: +$199 | **+$298** |
| 3 | Wed 07 Jan 21:30 | Asia | Sell (market) | 4449.4 | Target 23:45: +$95 | Time exit 00:00: +$93 | **+$188** |
| 4 | Thu 08 Jan 21:00 | Asia | Buy (market) | 4477.9 | Time exit 00:00: −$47 | Time exit 00:00: −$47 | **−$94** |
| 5 | Mon 12 Jan 22:15 | Asia | Buy (market) | 4607.3 | Time exit 00:00: −$19 | Time exit 00:00: −$19 | **−$38** |
| 6 | Tue 13 Jan 21:30 | Asia | Buy (market) | 4628.0 | Target 22:58: +$98 | Time exit 00:00: +$85 | **+$183** |
| 7 | Fri 16 Jan 09:22 | New York | Buy (limit) | 4607.0 | Target 09:47: +$99 | Entry + 1 at 10:19: +$8 | **+$107** |
| 8 | Mon 19 Jan 22:45 | Asia | Buy (market) | 4681.6 | Target 23:28: +$98 | Target 2 23:59: +$198 | **+$296** |

Breakouts the bot did **not** trade:

| When (NY time) | Session | Why |
|---|---|---|
| Thu 01 Jan 22:00 | Asia buy | Stop 12.6 points (more than 12) |
| Mon 05 Jan 09:15 | New York buy | Monday's trading day |
| Mon 05 Jan 21:00 | Asia buy | Stop 14.3 points |
| Tue 06 Jan 20:45 | Asia sell | Stop 14.3 points |
| Fri 09 Jan 09:30 | New York buy | Stop 17.0 points |
| Tue 13 Jan 09:45 | New York buy | Limit at 4629.4 not filled by 10:00 |
| Tue 20 Jan 09:30 | New York buy | Stop 12.5 points |
| Tue 20 Jan 21:00 | Asia buy | Stop 28.7 points |
| Thu 22 Jan 09:45 | New York buy | Limit at 4830.8 not filled by 10:00 |

The full contract-by-contract list is in `trades_jan2026_15min.csv` (NinjaTrader *Trades* tab layout).

---

## 5. Costs and fills stress test

| Assumption | Net | Percent profitable | Profit factor | Max drawdown |
|---|---|---|---|---|
| **Base** ($1 commission, 1-tick slippage) | **+$1,238** | 75% | 10.38 | −$132 |
| Commission $2.50 per contract round trip | +$1,214 | 75% | 9.80 | −$138 |
| Slippage 2 ticks | +$1,221 | 75% | 9.72 | −$140 |
| Commission $2.50 + slippage 2 ticks | +$1,197 | 75% | 9.20 | −$146 |
| Limit orders fill on touch (optimistic) | +$1,238 | 75% | 10.38 | −$132 |

With only 16 contracts traded and targets of 10–20 points, realistic costs barely move the result.

---

## 6. Robustness: one setting changed at a time

| Change from the defaults | Trades | Wins | Net | Max drawdown |
|---|---|---|---|---|
| **Defaults** | **8** | **6** | **+$1,238** | **−$132** |
| Target 1 at 8 / 12 points | 8 / 8 | 6 / 6 | +$1,118 / +$1,303 | −$132 / −$132 |
| Target 2 at 15 / 25 points | 8 / 8 | 6 / 6 | +$1,229 / +$1,091 | −$132 / −$132 |
| Max stop 10 / 15 points | 7 / 12 | 5 / 9 | +$1,050 / +$1,374 | −$132 / −$254 |
| Strong close 50% / 70% / off | 8 / 7 / 8 | 6 / 5 / 6 | +$1,238 / +$861 / +$1,238 | −$132 |
| Trend filter 3 / 10 days / off | 7 / 8 / 9 | 6 / 6 / 7 | +$1,332 / +$1,048 / +$1,346 | −$38 / −$322 / −$322 |
| Minimum breakout 0.3 / 1.0 points | 8 / 8 | 6 / 6 | +$1,248 / +$1,238 | −$132 |
| VWAP filter off | 8 | 6 | +$1,238 | −$132 |
| Runner stop at exact breakeven | 8 | 6 | +$1,228 | −$132 |
| New York closed at 10:00 | 8 | 6 | +$1,160 | −$132 |
| Asia limit entry instead of market | 7 | 6 | +$1,101 | −$44 |
| New York market entry instead of limit | 6 | 4 | +$643 | −$132 |
| Monday traded too | 9 | 7 | +$1,536 | −$132 |
| New York only / Asia only | 3 / 5 | 3 / 3 | +$703 / +$535 | $0 / −$132 |

Every variation stayed profitable, but all of them were tested on the same rising month, so that says little about other markets. On 15-minute candles in January, the VWAP filter and a strong close of up to 60% changed nothing, and the 0.5-point minimum changed very little; they were chosen on the 5-minute version.

---

## 7. What this backtest can and can't tell you

**It shows that:**
- The bot behaves as designed on real MGC data: ranges, filters, limit and market entries, both targets, the runner stop, time exits and every skip rule.
- The results hold up to realistic commission and slippage.

**It can't show:**
- **How it does in other months.** 8 trades is far too few, January 2026 was a strong rally (gold +14%), and the settings were picked on these weeks.
- **A full stop-out.** No trade hit its stop in January. Expect losses of −$80 to −$240 per trade (2 contracts, 4–12 point stops) in a normal month.
- **Exact live fills.** Fills inside each 15-minute candle are estimated from 1-minute data; a live limit at the range edge may not fill when price only just reaches it.

---

## 8. How to backtest it on years of MGC data

### In NinjaTrader (Strategy Analyzer)

1. **New > Strategy Analyzer.**
2. **Strategy:** MGCOpeningRangeBreakout (default settings).
3. **Instrument:** the MGC front month (for example MGC 02-27). In **Tools > Options > Market data**, set *Merge policy* to *Merge back adjusted* so the history runs across contract rolls.
4. **Data series:** Minute, **15**, with your **ETH** trading-hours template for COMEX metals.
5. **Time frame:** for example 1 Jan 2025 to today. Start at least 2 weeks before the period you care about, so the 5-day trend filter has history.
6. **Order fill resolution:** *High*, type *Minute*, value *1* (more accurate fills inside 15-minute candles).
7. **Commission:** your broker's MGC commission template. **Slippage:** 1. *Fill limit orders on touch*: **off**.
8. **Run**, then check the **Summary** tab (net profit, profit factor, max drawdown, percent profitable), the **Trades** tab and the **Chart** tab.

**Pass mark before trading real money:** at least 80 trades, a profit factor of 1.3 or more, buys and sells both profitable, and no month worse than −$600.

### Or send the data here

Export 1-minute MGC data (**Tools > Historical Data > Export**, Minute, 1) for each contract in the months it was the front month (**MGC 04-26, 06-26, 08-26, 12-26, 02-27**) and upload the files. I'll run this same bot through all of it and report month by month.

---

*Files: `BACKTEST_REPORT.md` / `MGC_backtest_report.pdf` (this report), `equity_jan2026_15min.png` (equity curve), `trades_jan2026_15min.csv` (every contract).*
