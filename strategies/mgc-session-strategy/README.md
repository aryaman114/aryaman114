# MGC Session Liquidity Strategy

An intraday plan for **Micro Gold futures (MGC)** traded on **prop-firm accounts**. It uses the Asia and London sessions from a session indicator to find key levels, then trades the New York morning. It has two setups, and **each works in both directions** (buy and sell). Risk is sized so the plan can make **$900–$1,000 a month** without breaking typical prop-firm drawdown rules.

| Item | Rule |
|---|---|
| Instrument | MGC (Micro Gold, COMEX): 10 oz. Tick $0.10 = **$1.00**. A $1.00 move = **$10 per contract** |
| Chart | 5-minute, **24-hour / electronic (ETH) session** |
| Key levels | Overnight high and low (Asia + London, 18:00 → 08:30 ET), frozen at 08:30 ET |
| Bias references | Midnight open (00:00 ET) and session VWAP |
| Entry window | **08:30 – 11:30 ET** (New York morning). Be flat by 12:00 ET |
| Setup A | **Sweep & Reclaim** (reversal): BUY a swept low, SELL a swept high |
| Setup B | **Break & Retest** (continuation): BUY above a broken high, SELL below a broken low |
| Stop / target | Stop beyond the swing ($2 min, $10 max). Target **2R** |
| Daily rules | Max 2 trades. Stop after 1 win, or after 2 losses |
| Risk per trade | **$200 total** (one 100K account, or two 50K accounts copy-traded at $100 each) |

> **Update, Dec 2026: v1 lost money. Don't trade it.** In a NinjaTrader backtest on MGC from 1 Jan to 18 Dec 2026, v1 (Sweep & Reclaim / Break & Retest, sections 1–14 below) took about 112 trades and won only about 26% of them, with a profit factor below 1. A 2R target needs at least 34% winners to break even. Its fixed $2–$10 stops were too tight for gold's current volatility, and it traded both directions without a daily direction.
>
> **v2, `ninjatrader/MGCSessionBias.cs`**, is described in the v2 section below. It lost money on real data (see the next section).

## v3: New York Opening Range Breakout (tested on real MGC data)

**File:** `ninjatrader/MGCOpeningRangeBreakout.cs`. **Backtester:** `tools/backtest_orb.py`.

### Results on real data

Data: MGC 02-26, 1-minute bars, **2–22 Jan 2026** (15 New York sessions). All versions were run with the same fill model:

- Entry at the next 5-min open plus 1 tick.
- Stops checked minute by minute (+1 tick slippage).
- $1 commission per contract round trip.
- $200 risk per trade.

| Version | Trades | Net |
|---|---|---|
| v1: Sweep & Reclaim / Break & Retest | 8 | **−$903** |
| v2.3: London bias + midpoint pullback (no Mondays) | 4 (all stopped out) | **−$728** |
| v2.2: v2 + bias score, MSS reversals, London range, 10/15-pt targets | 3 | **−$543** |
| **v3: NY opening range breakout** | **6 (4 wins)** | **+$308** (profit factor 1.8) |

The C# bot was run trade-for-trade through the same data and matches the Python backtest ($308 vs $307, rounding).

**Be careful with these numbers:**

- **15 days and 6 trades prove nothing.** A good or bad week can produce this result by luck.
- **January 2026 was a one-way rally** (+14%), so the bot mostly bought. Buys made +$492 on 5 trades; the only sell lost −$184. The sell side is untested.
- **The pace is about $430 a month at $200 risk.** That is below the $800–$1,000 goal. Don't raise the risk to close the gap until many more months confirm the edge.
- Robustness check: 30 of 36 nearby settings (range window, last entry time, max stop) were also profitable. That's encouraging, but it's still the same 15 days.

### Rules (all New York time)

| Step | Rule |
|---|---|
| Opening range | High and low of **08:20–08:50** (the COMEX gold open) |
| **BUY** | The first 5-min candle between 08:50 and 11:00 that **closes above the range high and above the session VWAP** |
| **SELL** | The first 5-min candle between 08:50 and 11:00 that **closes below the range low and below the session VWAP** |
| One shot a day | Only the first qualifying breakout counts. If its stop would be more than **12 points**, there's no trade that day |
| Stop | The **opening-range midpoint** |
| Targets | **Half off at +10 points**, the rest at **+15 points**, with the runner's stop moved to breakeven after +10 |
| Size | floor($200 ÷ (stop points × $10)), max 10 contracts |
| Days | **No trades on Monday**. Flat by **12:00** |

### Before trading it: get more data

The bot needs to be tested on **at least 6–12 months**. In NinjaTrader:

1. Go to **Tools > Historical Data > Export**.
2. Choose **Minute**, value **1**.
3. Export each contract for the period it was the front month: **MGC 04-26** (Feb–Mar), **06-26** (Apr–May), **08-26** (Jun–Jul), **10-26** (Aug–Sep), **12-26** (Oct–Nov), **02-27** (Dec).
4. Run all the files together:

```bash
python3 tools/backtest_orb.py "MGC 02-26.Last.txt" "MGC 04-26.Last.txt" "MGC 06-26.Last.txt" ...
```

**Pass mark before risking money:**
- At least 80 trades.
- A profit factor of 1.3 or more.
- Both buys and sells profitable.
- No single month worse than −$600.

Only then size the risk to the $800–$1,000 goal.

## v2: Session Bias (Asia → London → New York → London Close)

These are the four killzone sessions of a typical session indicator. Every time is an input, so type in your indicator's exact times if they differ.

| Session (New York time) | What it does |
|---|---|
| **Asia** 20:00 – 00:00 | Marks the Asia high and low (where the stops sit) |
| **London** 02:00 – 05:00 | Decides the day's **bias** (direction) |
| **New York** 07:00 – 10:00 | Entry window: trade **only with the bias** |
| **London Close** 10:00 – 12:00 | No new trades. Anything still open is closed at 12:00 |

**Bias** (checked when London ends):

| Bias | "Judas" type | "Continuation" type |
|---|---|---|
| **LONG** | London swept below the Asia low, then closed back above it | London closed above the Asia high |
| **SHORT** | London swept above the Asia high, then closed back below it | London closed below the Asia low |
| **No trade** | London swept both sides, or nothing happened | |

**Entry (New York window):**

- **Long:** price pulls back to the **London midpoint** or lower. Then a 5-min candle closes **green, above the previous candle's high**. Buy at the close.
- **Short:** price rallies to the London midpoint or higher. Then a 5-min candle closes **red, below the previous candle's low**. Sell at the close.
- If price breaks the London low before a long entry (or the London high before a short entry), the bias is cancelled for the day.

**Stop:** beyond the pullback extreme plus 0.2 ATR(14). It is at least **1 ATR**, and the trade is skipped if the stop is wider than **3 ATR**. This replaces v1's fixed $2 minimum, which gold's normal noise kept hitting.

**Target:** 2R. **Limits:** 1 trade a day, **no trades on Mondays**. **Size:** whole contracts from the risk per trade ($200 by default).

**How to test v2 without fooling yourself:**

1. In Strategy Analyzer, backtest **1 Jan – 30 Sep 2026 only**, with the default settings. In the **Trades** tab, check the results for each signal name: `L-Judas`, `L-Cont`, `S-Judas`, `S-Cont`.
2. If one bias type loses, turn it off with **Bias model** (*JudasOnly* or *ContinuationOnly*). You can also try the New York window at **0830–1100**. Change only one thing at a time.
3. Run the version you chose **once** on **1 Oct – 18 Dec 2026**, data it has never seen. If it doesn't hold up there, it doesn't work. Don't keep tuning until it looks good.
4. Pass mark: at least 40 trades, a win rate of 38% or more at 2R (profit factor ≥ 1.3 after costs), and a profitable result on the unseen months.

---

Files:

- `mgc_session_strategy.pine`: TradingView strategy (session boxes + levels + both setups + risk rules + alerts)
- `ninjatrader/MGCSessionLiquidity.cs`: NinjaTrader 8 strategy with the same rules (v1, lost in the 2026 backtest)
- `ninjatrader/MGCSessionBias.cs`: **v2**, NinjaTrader 8 Asia / London / New York / London Close session-bias strategy (no trades on Mondays). Lost on real Jan 2026 data
- `ninjatrader/MGCOpeningRangeBreakout.cs`: **v3**, NinjaTrader 8 New York opening-range breakout, buy and sell, tested on real Jan 2026 data
- `tools/backtest_orb.py`: backtests v3 on NinjaTrader 1-minute exports with the same rules and fills as the bot
- `tools/monte_carlo.py`: monthly-income and drawdown calculator; plug in your own backtest win rate
- `images/mgc_entry_setups.png`: annotated picture of all four entries (drawn by `tools/draw_entries.py`)

> Educational material, not financial advice. Futures are leveraged and most traders lose money.
> No strategy guarantees a monthly income. Backtest it, replay it and sim-trade it before you pay for an evaluation.

---

## 1. Session setup

Set your session indicator (or just use the included script, which draws its own) to **New York time**:

| Block | New York (ET) | UTC, winter (EST) | IST, winter | UTC, summer (EDT) | IST, summer |
|---|---|---|---|---|---|
| Asia box | 18:00 – 02:00 | 23:00 – 07:00 | 04:30 – 12:30 | 22:00 – 06:00 | 03:30 – 11:30 |
| London box | 02:00 – 08:00 | 07:00 – 13:00 | 12:30 – 18:30 | 06:00 – 12:00 | 11:30 – 17:30 |
| Prep (mark levels) | 08:00 – 08:30 | 13:00 – 13:30 | 18:30 – 19:00 | 12:00 – 12:30 | 17:30 – 18:00 |
| **NY entry window** | **08:30 – 11:30** | 13:30 – 16:30 | 19:00 – 22:00 | 12:30 – 15:30 | 18:00 – 21:00 |
| Force flat | 12:00 | 17:00 | 22:30 | 16:00 | 21:30 |

US daylight saving time runs from 14 Mar to 7 Nov 2027. Both scripts work in New York time, so they adjust automatically.

**Why these times for gold:** London sets the overnight range. COMEX gold opens at 08:20 ET and US data comes out at 08:30 ET. Between them, the first NY hours hold most of the day's volume and range. Stops resting above and below the overnight range are the liquidity that the NY open goes after.

## 2. Pre-market routine (08:00 – 08:30 ET)

1. **Calendar.** Check for CPI, NFP, PCE, FOMC, GDP and Fed speakers. On CPI/NFP/PCE days, take **no entry before 08:45 ET**.
2. **Mark levels:**
   - **Key High** = the higher of the Asia high and London high, including any pre-8:30 extreme.
   - **Key Low** = the lower of the Asia low and London low.
3. **Mark the midnight open** (00:00 ET). Above it is "premium" and below it is "discount".
4. **Set price alerts** at the Key High and Key Low.
5. **Know your size** for a $3, $5 and $8 stop before the bell (see section 5).

---

## The four entries at a glance

![The four MGC entries: Setup A sweep & reclaim buy and sell, Setup B break & retest buy and sell](images/mgc_entry_setups.png)

*Illustrative, simulated candles. Prices match the worked examples below. Regenerate with `python3 tools/draw_entries.py`.*

---

## 3. Setup A: Sweep & Reclaim (reversal)

The idea: price runs the stops beyond an overnight extreme, fails to hold there, and snaps back inside the range. The trapped breakout traders then fuel the reversal.

### BUY (sweep of the Key Low)

1. Between 08:30 and 11:30 ET, price trades **at least $0.50 below the Key Low**.
2. Within the sweep candle or the **next 3 candles** (5-min), a candle **closes back above the Key Low**.
3. **Filter:** that close is **below the midnight open** (you are buying at a discount).
4. **Entry:** at the close of the reclaim candle.
5. **Stop:** $0.50 below the lowest low of the sweep. If that is under $2.00 from entry, use $2.00. If it is over $10.00, **skip the trade**.
6. **Target:** 2R.

### SELL (sweep of the Key High)

1. Between 08:30 and 11:30 ET, price trades **at least $0.50 above the Key High**.
2. Within the sweep candle or the next 3 candles, a candle **closes back below the Key High**.
3. **Filter:** that close is **above the midnight open** (you are selling at a premium).
4. **Entry:** at the close of the reclaim candle.
5. **Stop:** $0.50 above the highest high of the sweep (min $2, max $10, else skip).
6. **Target:** 2R.

If price stays beyond the level for more than 3 candles after the sweep, the market has **accepted** the breakout. Setup A is off for that side for the day; watch for Setup B instead.

```
 SETUP A - BUY                                   SETUP A - SELL
                       ╱‾‾ target 2R                         __
           ╲          ╱                                     ╱  ╲  ← sweep high, stop $0.50 above
 KEY LOW ───╲────────●──────                     KEY HIGH ─╱────●──────
             ╲      ╱   ● reclaim close = BUY             ╱      ╲   ● reclaim close = SELL
              ╲____╱  ← sweep low, stop $0.50 below                ╲__ target 2R
```

**Illustrative example (made-up prices):** Key Low 4,300.0, midnight open 4,308.0. The 08:30 candle trades down to 4,299.2 and closes at 4,299.8. The 08:35 candle (low 4,299.0) closes at 4,301.5, back above the level and below the midnight open, so you **BUY at 4,301.5**. The stop is 4,299.0 − 0.5 = 4,298.5, a $3.00 stop. At $200 risk that is 6 contracts, or $180 at risk. The 2R target is 4,307.5, for **+$360**.

---

## 4. Setup B: Break & Retest (continuation)

The idea: on trend days gold breaks the overnight range and keeps going. Rather than chasing the breakout candle, wait for price to come back and test the broken level from the other side.

### BUY (break of the Key High)

1. A 5-min candle **closes at least $0.50 above the Key High** with a **strong bullish body** (body ≥ 50% of the candle's range).
2. Within the next **12 candles (1 hour)**, price **pulls back to within $1.00 of the Key High**.
3. On that pullback, a candle **closes green and above the Key High**.
4. **Filter:** that close is **above VWAP**.
5. **Entry:** at the close of that retest candle.
6. **Stop:** $0.50 below the retest candle's low (min $2, max $10, else skip).
7. **Target:** 2R.

### SELL (break of the Key Low)

1. A 5-min candle **closes at least $0.50 below the Key Low** with a **strong bearish body** (≥ 50% of range).
2. Within 12 candles, price **rallies back to within $1.00 of the Key Low**.
3. On that rally, a candle **closes red and below the Key Low**.
4. **Filter:** that close is **below VWAP**.
5. **Entry:** at the close of that retest candle.
6. **Stop:** $0.50 above the retest candle's high (min $2, max $10, else skip).
7. **Target:** 2R.

**Invalidation:** if a candle closes back inside the range by more than $1.00 (below the Key High for a buy, above the Key Low for a sell), the breakout has failed. Skip it. This failure is often the start of a Setup A trade on the same level.

```
 SETUP B - BUY                                     SETUP B - SELL
                ╱╲          ╱‾‾ target 2R                         ╱‾‾╲  ← retest high, stop $0.50 above
               ╱  ╲        ╱                       KEY LOW ─╲────╱────●──────
 KEY HIGH ────╱────╲──────●──────                            ╲  ╱      ╲   ● red close below = SELL
             ╱      ╲____╱ ← retest low,                      ╲╱        ╲__ target 2R
   break ↑      ● green close above = BUY             break ↓
                  (stop $0.50 below retest low)
```

**Illustrative example:** Key Low 4,300.0. The 08:30 candle opens at 4,301.0 and closes at 4,296.5: a strong bearish break. The 08:40 candle rallies to 4,300.6 (within $1 of the level), then closes red at 4,298.4, below the level and below VWAP, so you **SELL at 4,298.4**. The stop is 4,300.6 + 0.5 = 4,301.1, a $2.70 stop, which gives 7 contracts ($189 at risk). The target is 4,293.0, for **+$378**.

**At every level, price does one of two things: it rejects the level (Setup A) or it accepts it (Setup B).** You are not predicting which. You wait for the market to show you, then trade with it.

---

## 5. Position sizing

**Contracts = floor( Risk per trade ÷ (stop in $ × 10) )**. Always round down.

| Stop distance | $ risk per contract | Contracts @ $100 | @ $150 | @ $200 | 2R target distance |
|---|---|---|---|---|---|
| $2.00 | $20 | 5 | 7 | 10 | $4.00 |
| $3.00 | $30 | 3 | 5 | 6 | $6.00 |
| $4.00 | $40 | 2 | 3 | 5 | $8.00 |
| $5.00 | $50 | 2 | 3 | 4 | $10.00 |
| $6.00 | $60 | 1 | 2 | 3 | $12.00 |
| $7.50 | $75 | 1 | 2 | 2 | $15.00 |
| $10.00 | $100 | 1 | 1 | 2 | $20.00 |
| > $10.00 | | skip | skip | skip | |

Rounding down means your real risk averages a little under the number you set. The income figures below already include that.

## 6. Trade management

- **Default: set and forget.** Send a bracket order (stop + 2R target) the moment you are filled. Do not touch it.
- **Optional breakeven at +1R.** Turn it on if your firm uses an **intraday trailing drawdown**: a winner that reaches +1.9R and then reverses to your stop also drags your drawdown line up.
- **Time stop:** close anything still open at **12:00 ET**.
- **No adding** to a position, no moving the stop further away, and no re-entering the same setup after it has stopped you out.

## 7. Daily, weekly and monthly risk rules

| Rule | Setting |
|---|---|
| Max trades per day | 2 |
| Stop for the day after | **1 winning trade** (≈ +2R) **or 2 losing trades** (≈ −2R) |
| Daily loss limit | 2R ($400 at $200 risk). Your firm's limit is much larger, and that gap is your safety buffer |
| Weekly circuit breaker *(manual)* | Down 4R in a week: halve your risk until you have made back 2R |
| Monthly target reached *(manual)* | Once you are up $1,000, halve your risk for the rest of the month or stop |
| After 3 red days in a row *(manual)* | One day off, then review your journal before trading again |

The first three rows are built into both scripts. These rules cap the worst day at about −2R and the best day at about +2R. That keeps you clear of daily loss limits and helps with consistency rules.

---

## 8. The math behind $900–$1,000 a month

With a 2R target you break even at a **33% win rate** before costs. The question is how much risk per trade turns your real edge into about $1,000. I ran a 6-month simulation of these exact daily rules, with whole-contract sizing, $1 commission per contract round trip and 1 tick of slippage. It assumes a valid setup on 70% of days and stops evenly spread between $2 and $10. That gives about **19 trades a month**.

| Plan | Your win rate (at 2R) | Avg month | Months ≥ $900 | Losing months | Chance of hitting the trailing drawdown within 6 months |
|---|---|---|---|---|---|
| **A** · one 50K, $150 risk ($2,000 DD) | 45% | $650 | 37% | 20% | 5.5% |
| | 50% | $955 | 53% | 10% | 1.2% |
| **B** · one 100K, $200 risk ($3,000 DD) | 45% | **$980** | 53% | 19% | 4.3% |
| | 50% | $1,430 | 69% | 10% | 0.9% |
| **C** · two 50K copied, $100 each | 45% | **$875** | 49% | 20% | **0.2%** |
| | 50% | $1,310 | 66% | 10% | 0.0% |
| any plan | 40% | $325 – $495 | | 33% | 3 – 20% |

**What this means:**

- **You need about $200 of total risk per trade and at least a 45% win rate at 2R.** At a 40% win rate the plan is still profitable, but you won't reach $1,000.
- **Recommended: Plan C if your firm allows copy-trading between your own accounts, otherwise Plan B.** Plan C makes almost the same money as B with far less chance of losing an account, because each account only risks $100 against a $2,000 drawdown.
- **Even with a real edge, about half of months finish below $900 and about 1 in 5 lose money.** Judge the plan on 3-month averages, not on single months.
- **Payout split:** at a 90% split, $1,000 gross pays out $900. To take home $1,000, aim for about $1,110 gross.

Re-run it with your own backtest numbers:

```bash
python3 tools/monte_carlo.py --win-rate 0.47 --risk 200 --drawdown 3000
python3 tools/monte_carlo.py --win-rate 0.45 --risk 100 --accounts 2 --drawdown 2000 --setup-prob 0.6
```

---

## 9. Prop-firm rules: how this plan fits

Firm rules change often, so **read your firm's current rulebook** before you start. Typical futures-firm numbers are listed below for orientation only.

| Firm rule (typical) | How the plan handles it |
|---|---|
| **Trailing max drawdown** (50K ≈ $2,000–2,500, 100K ≈ $3,000, 150K ≈ $4,500) | You can't lose more than about 2R in a day, and you would need 10–20 straight losses to hit the limit |
| **Intraday vs end-of-day trailing** | Intraday trailing (follows unrealized profit): turn on breakeven at +1R. End-of-day trailing: set and forget is fine |
| **Daily loss limit** (where one exists) | Your personal limit of 2R is far inside it |
| **Consistency rule** (best day ≤ 30–50% of profits) | The best day is capped at about +2R. With a 30% rule, wait until total profit is at least 3.3× your best day before asking for a payout |
| **Contract limits** (50K often 5 minis = 50 micros) | The plan uses at most 10 micros |
| **News restrictions** | No entries on the 08:30 data candle. If your firm bans trading around tier-1 news, sit those minutes out |
| **Automation rules** | Some firms don't allow fully automated trading on funded accounts. You can use the scripts for **alerts only** and click the trades yourself |
| **Copy trading** | Many firms allow it across your own accounts, which is Plan C. Confirm before using it |

**Evaluation phase:** use the **same risk** as the funded plan. Raising risk to "pass faster" is the most common way evaluations fail. If your evaluation has a deadline and you are behind, add trading days, not risk.

## 10. When not to trade

- Bank holidays and half-days (Thanksgiving Friday, Christmas Eve, New Year's Eve, Good Friday)
- Before 08:45 ET on CPI, NFP or PCE days. On FOMC days the 12:00 flat rule already keeps you out of the 14:00 ET statement
- When the stop would be wider than $10. Skip it rather than resizing to 1 contract and hoping
- After your daily stop (1 win or 2 losses), even if "the perfect setup" appears
- When you are tired, upset, or trying to win back a loss

Contract month: backtest on the continuous contract (MGC1! on TradingView). Trade the most active month and switch at the roll; gold's active months are Feb, Apr, Jun, Aug and Dec.

---

## 11. Using the scripts

### TradingView (`mgc_session_strategy.pine`)

1. Open **Pine Editor**, paste the file, then **Save** and **Add to chart**.
2. Chart: **MGC1!**, **5-minute**, with the electronic/extended session showing. If you can't see the Asia and London boxes, your chart is on regular hours.
3. **Strategy Tester** shows trades, win rate and profit factor. Set *Risk per trade* to $100 / $150 / $200 to match your plan.
4. Alerts: **Create alert**, condition **MGC Sessions**, then **alert() function calls only**. Each alert includes the setup, entry, stop, target and size.
5. Grey ✕ marks are valid patterns that a risk rule blocked (stop too wide, daily limit reached, or already in a trade).

### NinjaTrader 8 (`ninjatrader/MGCSessionLiquidity.cs`)

1. **New > NinjaScript Editor**. Right-click **Strategies**, choose **New Strategy**, and name it `MGCSessionLiquidity`.
2. Replace **all** of the generated code with the file's contents and press **F5** to compile.
3. Chart: the MGC front month, **5 Minute**, Trading hours = an **ETH / 24-hour** template (not RTH).
4. Backtest in **Strategy Analyzer** over as much history as your data feed provides. Practise in **Market Replay**.
5. Run it live on a **Sim** account first. The strategy places its own stop and target; don't put an ATM strategy on top.
6. Times are New York time whatever your PC time zone is. The status panel (top-right) shows the levels, today's P&L and whether you are done for the day.

Both scripts use the same inputs: session times, the level source (overnight / London only / Asia only), the setup toggles, both filters, risk, max stop, target in R, breakeven, and the daily limits.

**Backtest limits:** entries fill at the next bar's open. When a stop and a target both fall inside the same 5-minute bar, the platform has to guess which came first (TradingView's *bar magnifier* or NinjaTrader's *High* fill resolution help). Results also depend on commission and slippage settings, so keep the defaults or make them worse, never better.

---

## 12. Before risking money: validation plan

| Step | What to do | Pass if |
|---|---|---|
| 1. Backtest | 6–12 months of MGC 5-min data, default settings | ≥ 60 trades, win rate ≥ 45% at 2R (or profit factor ≥ 1.4 after costs), max drawdown < half your firm's trailing drawdown |
| 2. Plug in results | `tools/monte_carlo.py` with your win rate and trades per month | Average month ≥ $900 and drawdown-hit chance < 5% |
| 3. Replay | 20 sessions of bar replay / Market Replay, trading by hand | You can name the setup, level, stop and size before every entry |
| 4. Sim forward test | 20 live-data trades on a sim account | Results roughly match the backtest and you followed the rules on ≥ 95% of trades |
| 5. Evaluation | Same rules, same risk | |

Change **one** setting at a time, and only after 30 or more trades. Re-tuning after every loss is curve-fitting.

## 13. Journal template

| Date | Setup (A/B) | Side | Level (KH/KL) | Entry | Stop | Target | Qty | Result (R) | $ | Rules followed? | Notes / screenshot |
|---|---|---|---|---|---|---|---|---|---|---|---|
| | | | | | | | | | | | |

Weekly review: win rate per setup and side, average R, rule breaks, and which time of day the wins and losses came.

## 14. One-page checklist

```
08:00  [ ] Calendar checked (red-folder news? -> no entry before 08:45)
       [ ] Key High / Key Low marked   [ ] Midnight open marked   [ ] Alerts set
       [ ] Size for $3 / $5 / $8 stop written down
08:30  SETUP A  [ ] swept >= $0.50 beyond level   [ ] closed back inside within 3 candles
                [ ] BUY below / SELL above midnight open
       SETUP B  [ ] strong-body close >= $0.50 beyond level   [ ] retest within $1 inside 12 candles
                [ ] confirmation candle closes beyond level   [ ] BUY above / SELL below VWAP
ENTRY  [ ] stop $2 to $10   [ ] contracts = floor(risk / (stop x 10))   [ ] bracket at 2R sent
DONE   [ ] 1 win or 2 losses = stop   [ ] flat by 12:00 ET   [ ] journal + screenshot
```
