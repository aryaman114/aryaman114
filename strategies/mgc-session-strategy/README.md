# MGC Opening Range Breakout: New York + Asia (NinjaTrader 8 bot)

An intraday bot for **Micro Gold futures (MGC)** on **prop-firm accounts**. It marks the four sessions of a session indicator (Asia, London, New York, London Close) and trades **two entry modules with the same rules**: the **New York** session (07:00–10:00 New York time) and the **Asia** session (20:00–00:00 New York time). Both take **buy and sell setups**: a breakout of the session's opening range, filtered by VWAP. New York enters with a **limit order back at the broken range edge**; Asia enters **at market** on the breakout close. Each module can be switched off.

| Item | Rule |
|---|---|
| Instrument | MGC (Micro Gold): tick $0.10 = $1.00. **1 point ($1 of gold price) = $10 per contract** |
| Chart | 5-minute, **ETH / 24-hour** trading hours |
| Trading windows | **New York 07:00–10:00** and **Asia 20:00–00:00** (New York time). **No trades on Monday's trading day** (Sunday 18:00 – Monday 17:00) |
| Setup | First 5-min close at least 0.5 points outside the opening range, on the correct side of VWAP, with a **strong close** (top 40% of the candle for a buy, bottom 40% for a sell), **with the 5-day trend** (buy only above the close of 5 trading days ago, sell only below it). **New York:** 08:20–08:50 range. **Asia:** 20:00–20:30 range (breakout only) |
| Entry | **New York:** limit order at the range high (buy) or range low (sell) after the breakout, cancelled if not filled by 10:00. **Asia:** at market on the breakout close. Each module's entry type is a setting |
| Stop | Opening-range midpoint. The session is skipped if the stop is more than 12 points from the entry |
| Targets | **Half off at +10 points, the rest at +20 points** (New York and Asia); the runner's stop moves to breakeven once target 1 fills |
| Size | **2 contracts every trade** (1 at each target). The stop is at most 12 points, so a trade loses at most $240. Sizing from a dollar risk is a setting |
| Limits | At most 1 New York + 1 Asia trade per trading day, one position at a time. **All New York positions closed at 11:30**, Asia positions at **00:00** (New York time) |

Files:

- `ninjatrader/MGCOpeningRangeBreakout.cs`: the NinjaTrader 8 bot (also draws the session indicator)
- `tools/backtest_orb.py`: backtests the New York module on NinjaTrader 1-minute exports
- `tools/draw_trades.py`: draws every New York trade on a chart (`images/v3_entries.png`)

> Educational material, not financial advice. Futures are leveraged and most traders lose money.
> 15 trading days of data is **not** enough to prove an edge. Read the results section before trading it.

---

## 1. Session indicator

The bot draws each session as a labelled box with its start and end time, for example `NEW YORK 07:00-10:00`. The boxes have a 30% fill opacity and a 1-pixel outline, and the labels use text size 9. The opening-range boxes have a 10% fill opacity and a 1-pixel outline, and the range high and low are solid 1-pixel lines once the range is set. All the times, opacities, outline widths and the text size are settings, so you can match your own indicator.

**Trade lines:** every trade is marked on the chart from the breakout candle until it closes, each line labelled with its price:
- **ENTRY** (grey): `BUY LIMIT` / `SELL LIMIT` while the order waits, then `BUY` / `SELL` at the fill price, or `(cancelled)` if it never fills.
- **SL** (red, dashed): the stop. Once target 1 fills it ends, and an orange dashed **SL BE** line continues at the entry price.
- **TP1** and **TP2** (green): the targets (just **TP** with 1 contract).

| Session | New York time | India (IST), winter | India (IST), summer* |
|---|---|---|---|
| **Asia** | 20:00 – 00:00 | 06:30 – 10:30 | 05:30 – 09:30 |
| **London** | 02:00 – 05:00 | 12:30 – 15:30 | 11:30 – 14:30 |
| **New York** (trading) | **07:00 – 10:00** | **17:30 – 20:30** | **16:30 – 19:30** |
| New York opening range | 08:20 – 08:50 | 18:50 – 19:20 | 17:50 – 18:20 |
| Asia opening range | 20:00 – 20:30 | 06:30 – 07:00 | 05:30 – 06:00 |
| New York close-out | **11:30** | **22:00** | **21:00** |
| **London Close** | 10:00 – 12:00 | 20:30 – 22:30 | 19:30 – 21:30 |

\*US daylight saving runs from mid-March to early November. The bot works in New York time, so it adjusts automatically.

The bot places orders **only in the New York and Asia sessions**. London and London Close are drawn for reference only.

## 2. The setups

| Module | Opening range | Entries | Positions closed at | Why that time |
|---|---|---|---|---|
| **New York** | 08:20 – 08:50 | 08:50 – 10:00 | 11:30 | COMEX gold open (08:20) and US data (08:30) |
| **Asia** | 20:00 – 20:30 | 20:30 – 00:00 | 00:00 | Shanghai gold open (09:00 Beijing) |

### Entry: opening-range breakout (New York and Asia)

**Opening range:** the high and low of **08:20–08:50** in New York (around the COMEX gold open) and **20:00–20:30** in Asia (around the Shanghai gold open). The midpoint is halfway between them. The times below are for New York. Asia uses the same breakout rules from 20:30 to 00:00, but enters at market (see below).

### BUY

1. A 5-minute candle **closes at least 0.5 points above the range high**, between 08:50 and 10:00. A weaker close is ignored, and the bot keeps watching.
2. That close is **above the session VWAP** (VWAP starts at the 18:00 session open).
3. It's a **strong close**: in the **top 40%** of that candle's high-low range. A candle that pokes through but closes near its middle or low is ignored, and the bot keeps watching.
4. **The trend is up:** that close is above the close of **5 trading days ago**.
5. Place a **buy limit at the range high**. It's re-sent every 5-minute bar until it fills.
6. If the limit hasn't filled by **10:00**, it's **cancelled**. No new limit is placed after that time.

### SELL

1. A 5-minute candle **closes at least 0.5 points below the range low**, between 08:50 and 10:00. A weaker close is ignored, and the bot keeps watching.
2. That close is **below the session VWAP**.
3. It's a **strong close**: in the **bottom 40%** of that candle's high-low range.
4. **The trend is down:** that close is below the close of **5 trading days ago**.
5. Place a **sell limit at the range low**. It's re-sent every 5-minute bar until it fills.
6. If the limit hasn't filled by 10:00, it's **cancelled**.

**Asia (market entry):** steps 1 to 4 are the same on the 20:00–20:30 range, then the bot **buys or sells at the close of the breakout candle**. Strong Asia breakouts rarely come back to the range edge, so a limit there missed the best trades (section 4).

**Only the first qualifying breakout of each session counts.** If its stop is more than **12 points** from the entry, there's no trade in that session. With the limit entry, that distance is half the range; at market it's measured from the breakout close.

**Entry type is a setting:** *NY limit entry* (on) and *Asia limit entry* (off). An Asia limit, if switched on, is cancelled at 23:30 (*Asia cancel an unfilled limit at*).

## 3. Stop, targets and size

- **Stop:** the opening-range midpoint.
- **Target 1:** +10 points, for half the contracts (rounded up).
- **Target 2:** +20 points, for the rest. Once target 1 has filled, this runner's stop moves to breakeven.
- **Contracts:** **2 per trade**: 1 comes off at target 1, the other is the runner. (Setting *Fixed contracts* = 0 sizes from a dollar risk instead: floor($200 ÷ (stop points × $10)), max 10.)
- **Targets and breakeven** are measured from the entry: the range edge in New York, the breakout close in Asia.
- **Time exit:** New York positions still open are closed at **11:30**, and Asia positions at **00:00** (New York time). Both times are settings. New entries still stop at 10:00.

| Outcome (2 contracts) | Result |
|---|---|
| T1 + T2 | +$300 |
| T1, then the runner at breakeven | +$100 |
| Stop at 4 / 6 / 8 / 10 / 12 points | −$80 / −$120 / −$160 / −$200 / −$240 |

(Before commission and slippage.)

## 4. Results on real data

**Data:** MGC 02-26, 1-minute bars, **2–22 Jan 2026**, 15 trading days.

**Fill model:**
- Market entries at the next 5-min open plus 1 tick.
- Limit entries only when price trades through the limit by a tick (NinjaTrader's *fill limit on touch* is off).
- Stops checked minute by minute, with 1 tick of slippage.
- $1 commission per contract round trip.

The NinjaScript bot was run through this data, and its New York module matches `tools/backtest_orb.py` trade for trade.

**Default settings:**
- **New York:** breakout close at least 0.5 points beyond the range, limit entry at the range edge, positions closed at 11:30.
- **Asia:** the same breakout on the 20:00–20:30 range, market entry, positions closed at 00:00.
- **Targets:** +10 / +20 points, breakeven once target 1 fills.
- **Strong close:** breakout candle closes in its top/bottom 40%.
- **Trend filter:** 5 trading days.
- **Size:** 2 contracts per trade.

| Module | Trades | Wins | Losses | Net |
|---|---|---|---|---|
| New York | 5 | 4 | 1 | +$679 |
| Asia | 6 | 5 | 1 | +$1,178 |
| **Total** | **11** | **9** | **2** | **+$1,857** (profit factor 13.5, worst drop −$149) |

All 7 trading days with a trade ended positive, and so did all 4 weeks. NinjaTrader's *percent profitable* counts each half of a trade separately: **16 of 22 = 73%** here (two runners closed at breakeven for −$2 after target 1).

### How the win rate was raised

With the earlier defaults (limit entry in both sessions, target 1 at +15), only 43% of trades were profitable on this data. Two changes raised it:

| Settings | % profitable (NinjaTrader) | Trades | Wins | Losses | Net |
|---|---|---|---|---|---|
| Limit entry both, target 1 +15 (v3.22) | 43% | 12 | 5 | 7 | +$440.50 |
| Target 1 +10 only | 48% | 12 | 7 | 5 | +$616.50 |
| Asia market entry only | 58% | 14 | 8 | 6 | +$1,181.50 |
| Asia market entry + target 1 +10 (v3.23) | 67% | 14 | 10 | 4 | +$1,357.50 |
| Market entry both + target 1 +10 | 64% | 13 | 9 | 4 | +$1,070 |
| v3.23 + strong close 60% (v3.24) | 73% | 13 | 10 | 3 | +$1,451.50 |
| v3.24 + 5-day trend filter (v3.25) | 79% | 11 | 9 | 2 | +$1,608.50 |
| **v3.25 + 2 contracts per trade (default)** | **73%** | **11** | **9** | **2** | **+$1,857** |

- **Asia market entry:** with a limit, the Asia breakouts that came back to fill were mostly the failing ones, while the three best (Jan 1, Jan 5, Jan 19) never came back and were missed. Asia won 2 of 6 with the limit and 5 of 8 at market.
- **Target 1 at +10:** several trades went 10–14 points in profit and then reversed or ran out of time before +15. Now they bank half. New York won 5 of 6.
- **New York keeps the limit:** its breakouts came back to the range edge, and the better price helped (+$724.50 with the limit, +$437 at market).
- **Close-out time:** with these targets every New York trade had finished by 10:00, so closing at 11:30 or 10:00 gave the same result.
- **0.5-point breakout rule:** removing it drops the v3.23 result to +$670.50 (+$1,204.50 with the strong-close filter on).

### Strong-close filter (v3.24): only the higher-probability breakouts

A breakout candle that closes near its high (for a buy) shows buyers in control at the close; one that pokes through the range and then closes near its middle often fails. So the breakout candle must close in the **top 40%** of its own high-low range for a buy (bottom 40% for a sell). Otherwise the bot ignores it and keeps watching.

The setting is *Strong close* in **4. Risk and filters** (60 = top/bottom 40%; 0 turns it off). In January it changed one trade: the Thu 08 Jan Asia buy (−$94) closed weakly, and the later strong breakout had a stop wider than 12 points, so there was no trade. 55% to 65% all gave the same result, and 60% helped in every other configuration tested:

| Configuration | Strong close off | Strong close 60% |
|---|---|---|
| Default (v3.23 settings) | +$1,357.50 | **+$1,451.50** |
| Target 1 +15 | +$1,181.50 | +$1,275.50 |
| Market entry both | +$1,070 | +$1,156 |
| Limit entry both | +$616.50 | +$822 |
| Mondays traded | +$860.50 | +$1,076.50 |
| No 0.5-point minimum | +$670.50 | +$1,204.50 |

Other traits were checked and didn't separate winners from losers in January: breakout-candle volume, candle body size, the previous day's direction, the previous session's direction and the time of the breakout.

### Trend filter (v3.25): fewer losing trades

All three losers left in v3.24 were **sells during a strong rally** (gold rose 14% in January). Breakouts against the bigger trend fail more often, so the bot now trades **only in the direction of the last 5 trading days**: it buys only if the breakout close is above the close of 5 trading days ago, and sells only if it's below. In a falling market it does the opposite and takes only sells.

| Trend look-back | Trades | Wins | Losses | Net |
|---|---|---|---|---|
| Off (v3.24) | 13 | 10 | 3 | +$1,451.50 |
| 1 day | 10 | 7 | 3 | +$1,158.50 |
| 2 days | 11 | 8 | 3 | +$1,330.50 |
| 3 days | 11 | 9 | 2 | +$1,608.50 |
| **5 days (default)** | **11** | **9** | **2** | **+$1,608.50** |
| 10 days | 11 | 9 | 2 | +$1,533.50 |

What it changed in January:
- **Mon 12 Jan Asia:** the sell (−$113) was blocked; the bot later took a buy that closed at 00:00 for −$38.
- **Thu 15 Jan Asia:** the sell (−$179) was blocked: no trade.
- **Wed 21 Jan New York:** the sell (+$97) was blocked too. The filter cost one winner.

**Caveats:**
- January only went up, so the filter simply removed sells. A month that chops up and down will test it properly.
- The filter needs 5 finished trading days. The data here starts on 1 Jan, so it wasn't active until the evening of 8 Jan: the Jan 7 Asia sell (+$207) and the Jan 8 New York sell (−$166.50) were taken without it. In NinjaTrader, **load at least 10 days of data** so it's active from the first bar.
- The status panel shows the trend (`UP - buys only` / `DOWN - sells only`) and the reference close.
- Setting: *Trend filter* in **4. Risk and filters** (5; 0 turns it off).

### Consistency (v3.26): same size every trade, optional daily limits

With dollar-risk sizing, the bot traded 1 to 3 contracts depending on the stop, so a win paid anywhere from $97 to $298. Now it trades **2 contracts every time**, so wins are the same size and the risk per trade is capped by the 12-point maximum stop.

| Sizing | Net | Best day (share of total) | Worst day | Worst drop |
|---|---|---|---|---|
| $200 risk, 1–3 contracts (v3.25) | +$1,608.50 | +$596 (37%) | +$40.50 | −$204 |
| Fixed 1 contract | +$806.50 | +$198 (25%) | +$40.50 | −$74 |
| **Fixed 2 contracts (default)** | **+$1,857** | **+$596 (32%)** | **+$59** | **−$149** |
| Fixed 3 contracts | +$2,663.50 | +$794 (30%) | +$136 | −$224 |

Prop-firm settings in **4. Risk and filters**, both off by default:
- **Daily loss limit ($):** no new trades that trading day once the day's realized loss reaches it. With 2 trades a day, the worst possible day is about −$480; a limit of $250 stops after one full loss. No January day was affected.
- **Daily profit target ($):** no new trades that day once it's reached. It helps with a payout *consistency rule* (best day no more than 30–40% of total profit) but costs profit: at $250 it skipped the Jan 20 New York win, cutting the best day to 30% and the total to +$1,310.50 (with dollar-risk sizing).

**Breakeven fix (v3.23):** the runner's stop now moves to breakeven only after target 1 has actually filled. Before, a limit entry could move it early because the 5-minute candle had already touched +10 before the order filled.

### New York trades

![Every New York trade on the Jan 2026 MGC data: opening range, VWAP, entry, stop, targets and exits](images/v3_entries.png)

*Redraw it from any export with `python3 tools/draw_trades.py "MGC 02-26.Last.txt"`.*

| Day | Setup | Contracts | Exit | Result |
|---|---|---|---|---|
| Tue 06 Jan | BUY limit 4479.4 | 2 | T1 + T2 | +$298 |
| Thu 08 Jan | SELL limit 4433.8 | 2 | stop | −$111 |
| Tue 13 Jan | BUY limit 4629.4 | 2 | T1 + breakeven | +$97 |
| Wed 14 Jan | SELL limit 4631.6 | – | cancelled at 10:00 (not filled) | – |
| Fri 16 Jan | BUY limit 4606.2 | 2 | T1 + breakeven | +$97 |
| Tue 20 Jan | BUY limit 4736.6 | 2 | T1 + T2 | +$298 |
| Wed 21 Jan | SELL | – | no trade: against the 5-day trend | – |

### Asia trades

New York time. Monday-evening sessions belong to Tuesday's trading day.

| Session (evening of) | Setup | Contracts | Exit | Result |
|---|---|---|---|---|
| Thu 01 Jan | BUY | 2 | T1 + 00:00 exit | +$225 |
| Mon 05 Jan | BUY | 2 | T1 + T2 | +$294 |
| Wed 07 Jan | SELL | 2 | T1 + 00:00 exit | +$207 |
| Thu 08 Jan | BUY | – | no trade: weak close, then stop too wide | – |
| Mon 12 Jan | BUY (the sell was against the trend) | 2 | 00:00 exit | −$38 |
| Tue 13 Jan | BUY | 2 | T1 + 00:00 exit | +$192 |
| Thu 15 Jan | SELL | – | no trade: against the 5-day trend | – |
| Mon 19 Jan | BUY | 2 | T1 + T2 | +$298 |

**Read this before trading:**

- **11 trades in 3 weeks proves nothing.** The 0.5-point rule, the strong-close and trend filters, the 10/20 targets and the entry types were chosen after looking at this data, so they will look better here than on new months.
- **January 2026 was a strong rally** (gold +14%). Most of the profit came from buys.
- **Test on more months** (section 6) before trusting the pace this sample suggests.

## 5. Install

1. Copy `MGCOpeningRangeBreakout.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open the **NinjaScript Editor** and press **F5** to compile.
3. Open a chart of the **MGC front month**, **5 Minute**, with an **ETH / 24-hour** trading-hours template, and **Days to load at least 10** (for the trend filter).
4. Add the strategy **MGCOpeningRangeBreakout**. Check these settings:
   - **Sessions:** Asia (20:00–00:00), London, New York (07:00–10:00) and London Close. Session box opacity 30%, outline width 1, label text size 9.
   - **New York module:** on, range 08:20–08:50, max stop 12 points, targets 10 and 20 points, limit entry on, cancel an unfilled limit at 10:00, close all positions at 11:30.
   - **Asia module:** on, range 20:00–20:30, max stop 12 points, targets 10 and 20 points, limit entry **off** (market entry), close all positions at 00:00.
   - **Risk and filters:** VWAP filter on, minimum breakout close 0.5 points, strong close 60, trend filter 5 days, fixed contracts 2, daily loss limit and profit target off, *No trades on Monday's trading day* on (*Also skip Monday-evening Asia* off).
   - **Visuals:** opening range boxes on, opacity 10%, outline width 1. Entry, SL and TP lines on, width 1.
5. Run it on a **Sim** account first. The status panel (top right) shows the session times, the range, VWAP and today's decision. The Output window logs every breakout, including skipped ones and why, and when each limit order fills or is cancelled.

**Prop firms:** 2 MGC contracts risk at most $240 a trade; with up to 2 trades a day (Asia + New York), the worst day is about −$480. That suits a 50K account; set a *daily loss limit* below your firm's daily limit. Some firms don't allow fully automated trading on funded accounts; if yours doesn't, use the bot's alerts and place the trades yourself.

## 6. Test it on more data before risking money

1. In NinjaTrader, go to **Tools > Historical Data > Export**.
2. Choose **Minute**, value **1**.
3. Export each contract for the months it was the most-traded (front) month. Gold rolls a few days before the end of the month before expiry, and skips October: **MGC 04-26** (late Jan – late Mar), **06-26** (late Mar – late May), **08-26** (late May – late Jul), **12-26** (late Jul – late Nov), **02-27** (late Nov – Dec).
4. Run them all together:

```bash
python3 tools/backtest_orb.py "MGC 02-26.Last.txt" "MGC 04-26.Last.txt" "MGC 06-26.Last.txt" "MGC 08-26.Last.txt" "MGC 12-26.Last.txt" "MGC 02-27.Last.txt"
```

**Pass mark before trading real money:**
- At least 80 trades.
- A profit factor of 1.3 or more.
- Buys and sells both profitable.
- No month worse than −$600.

Only then size the risk toward a monthly income goal.
