# MGC Opening Range Breakout: New York + Asia (NinjaTrader 8 bot)

An intraday bot for **Micro Gold futures (MGC)** on **prop-firm accounts**, run on a **15-minute chart**. It marks the four sessions of a session indicator (Asia, London, New York, London Close) and trades **two entry modules with the same rules**: the **New York** session (07:00–10:00 New York time) and the **Asia** session (20:00–00:00 New York time). Both take **buy and sell setups**: a breakout of the session's opening range, filtered by VWAP, a strong candle close and the 5-day trend. New York enters with a **limit order back at the broken range edge**; Asia enters **at market** on the breakout close. Each module can be switched off.

| Item | Rule |
|---|---|
| Instrument | MGC (Micro Gold): tick $0.10 = $1.00. **1 point ($1 of gold price) = $10 per contract** |
| Chart | **15-minute**, **ETH / 24-hour** trading hours, **Days to load 10 or more** |
| Trading windows | **New York 07:00–10:00** and **Asia 20:00–00:00** (New York time). **No trades on Monday's trading day** (Sunday 18:00 – Monday 17:00) |
| Setup | First 15-min close at least 0.5 points outside the opening range, on the correct side of VWAP, with a **strong close** (top 40% of the candle for a buy, bottom 40% for a sell), **with the 5-day trend** (buy only above the close of 5 trading days ago, sell only below it). **New York:** 08:30–09:00 range. **Asia:** 20:00–20:30 range |
| Entry | **New York:** limit order at the range high (buy) or range low (sell) after the breakout, cancelled if not filled by 10:00. **Asia:** at market on the breakout close. Each module's entry type is a setting |
| Stop | Opening-range midpoint. The session is skipped if the stop is more than 12 points from the entry |
| Targets | **1 contract off at +10 points, the other at +20 points** (New York and Asia); once target 1 fills, the runner's stop moves to **entry + 1 point** |
| Size | **2 contracts every trade**. The stop is at most 12 points, so a trade loses at most $240. Sizing from a dollar risk is a setting |
| Limits | At most 1 New York + 1 Asia trade per trading day, one position at a time. **All New York positions closed at 11:30**, Asia positions at **00:00** (New York time). **Monthly target: no new trades once the month reaches +100 points per contract.** Optional daily loss limit, daily profit target and monthly points loss limit |

Files:

- `ninjatrader/MGCOpeningRangeBreakout.cs`: the NinjaTrader 8 bot (also draws the session indicator and the trade lines)
- `SITUATIONS.md`: every situation the bot can meet (skips, entries, fills, exits, status messages, platform issues) and what it does (also as `MGC_bot_situations.pdf`, with the illustrations)
- `backtest/`: full backtest on the January 2026 MGC data: `MGC_backtest_report.pdf` (also `BACKTEST_REPORT.md`), `MGC_backtest_data.xlsx` (summary, every contract, positions, daily, skipped signals, stress and robustness tests, equity chart), equity curve and `trades_jan2026_15min.csv`
- `tools/backtest_orb.py`: backtests the New York module on NinjaTrader 1-minute exports
- `tools/draw_trades.py`: draws every New York trade on a chart (`images/v3_entries.png`)

> Educational material, not financial advice. Futures are leveraged and most traders lose money.
> 15 trading days of data is **not** enough to prove an edge. Read the results section before trading it.

---

## 1. Session indicator and chart

The bot draws each session as a labelled box with its start and end time, for example `NEW YORK 07:00-10:00`. The boxes have a 30% fill opacity and a 1-pixel outline, and the labels use text size 9. The opening-range boxes have a 10% fill opacity and a 1-pixel outline, and the range high and low are solid 1-pixel lines once the range is set. All the times, opacities, outline widths and the text size are settings, so you can match your own indicator.

**Trade lines:** every trade is marked on the chart from the breakout candle until it closes, each line labelled with its price:
- **ENTRY** (grey): `BUY LIMIT` / `SELL LIMIT` while the order waits, then `BUY` / `SELL` at the fill price, or `(cancelled)` if it never fills.
- **SL** (red, dashed): the stop. Once target 1 fills it ends, and an orange dashed **SL BE** line continues at entry + 1 point.
- **TP1** and **TP2** (green): the targets.

The status panel (top right) shows the session times, both ranges, VWAP, the trend and today's decision, and warns if the chart isn't 15-minute. It's text (size 8) in a **coloured box** (a 30% tint, no border), and the colour shows what the bot is doing: **green** = in a long, **red** = in a short, **teal** = limit order working, **blue** = watching for a breakout, **brown** = Monday (no trades), **slate grey** = waiting or done for the session. Text size and box opacity (30%) are settings in **5. Visuals**. Below 60% opacity the text uses your chart's normal text colour so it stays readable; at 60% or more it turns white. A range that hasn't formed yet reads `not set yet`.

![The status box in each of its six colours, with real text from the January run](images/v3_status_colours.png)

![Illustration of the bot's drawings on a 15-minute MGC chart for Fri 16 Jan 2026: session boxes, opening ranges, VWAP, trade lines and the status panel](images/v3_chart_preview.png)

*Illustration from the real January data, not a NinjaTrader screenshot.*

| Session | New York time | India (IST), winter | India (IST), summer* |
|---|---|---|---|
| **Asia** | 20:00 – 00:00 | 06:30 – 10:30 | 05:30 – 09:30 |
| **London** | 02:00 – 05:00 | 12:30 – 15:30 | 11:30 – 14:30 |
| **New York** (trading) | **07:00 – 10:00** | **17:30 – 20:30** | **16:30 – 19:30** |
| New York opening range | 08:30 – 09:00 | 19:00 – 19:30 | 18:00 – 18:30 |
| Asia opening range | 20:00 – 20:30 | 06:30 – 07:00 | 05:30 – 06:00 |
| New York close-out | **11:30** | **22:00** | **21:00** |
| **London Close** | 10:00 – 12:00 | 20:30 – 22:30 | 19:30 – 21:30 |

\*US daylight saving runs from mid-March to early November. The bot works in New York time, so it adjusts automatically.

The bot places orders **only in the New York and Asia sessions**. London and London Close are drawn for reference only.

## 2. The setups (15-minute candles)

| Module | Opening range | Entries | Positions closed at | Why that time |
|---|---|---|---|---|
| **New York** | 08:30 – 09:00 (2 candles) | 09:00 – 10:00 | 11:30 | US data (08:30), right after the COMEX gold open (08:20) |
| **Asia** | 20:00 – 20:30 (2 candles) | 20:30 – 00:00 | 00:00 | Shanghai gold open (09:00 Beijing) |

The ranges start on 15-minute boundaries so that each one is exactly two candles. (08:20–08:50 doesn't fit 15-minute candles.)

### BUY

1. A 15-minute candle **closes at least 0.5 points above the range high**. A weaker close is ignored, and the bot keeps watching.
2. That close is **above the session VWAP** (VWAP starts at the 18:00 session open).
3. It's a **strong close**: in the **top 40%** of that candle's high-low range. A candle that pokes through but closes near its middle or low is ignored, and the bot keeps watching.
4. **The trend is up:** that close is above the close of **5 trading days ago**.
5. **New York:** place a **buy limit at the range high**, re-sent every candle until it fills. If it hasn't filled by **10:00**, it's **cancelled**. **Asia:** buy at market at the close of the breakout candle.

### SELL

1. A 15-minute candle **closes at least 0.5 points below the range low**.
2. That close is **below the session VWAP**.
3. It's a **strong close**: in the **bottom 40%** of that candle's high-low range.
4. **The trend is down:** that close is below the close of **5 trading days ago**.
5. **New York:** place a **sell limit at the range low** (cancelled at 10:00 if unfilled). **Asia:** sell at market at the close of the breakout candle.

**Only the first qualifying breakout of each session counts.** If its stop is more than **12 points** from the entry, there's no trade in that session. With the limit entry, that distance is half the range; at market it's measured from the breakout close.

**Settings:** *NY limit entry* (on), *Asia limit entry* (off), *Strong close* (60), *Trend filter* (5 days).

## 3. Stop, targets and size

- **Stop:** the opening-range midpoint.
- **Target 1:** +10 points, for 1 contract.
- **Target 2:** +20 points, for the other. Once target 1 has filled, this runner's stop moves to **entry + 1 point**, so a runner that comes back still closes with a small profit (setting *Runner stop after target 1: breakeven + points*, 1).
- **Contracts:** **2 per trade**. (Setting *Fixed contracts* = 0 sizes from a dollar risk instead: floor($200 ÷ (stop points × $10)), max 10.)
- **Targets and breakeven** are measured from the entry: the range edge in New York, the breakout close in Asia.
- **Time exit:** New York positions still open are closed at **11:30**, and Asia positions at **00:00** (New York time). Both times are settings. New York entries stop at 10:00.
- **Daily limits** (off by default): *Daily loss limit ($)* and *Daily profit target ($)* stop new trades for the rest of the trading day.

| Outcome (2 contracts) | Result |
|---|---|
| T1 + T2 | +$300 |
| T1, then the runner at entry + 1 point | +$110 |
| Stop at 4 / 6 / 8 / 10 / 12 points | −$80 / −$120 / −$160 / −$200 / −$240 |

(Before commission and slippage.)

## 4. Results on real data

**Data:** MGC 02-26, 1-minute bars, **2–22 Jan 2026**, 15 trading days, built into 15-minute candles.

**Fill model:**
- Market entries at the next candle's open plus 1 tick.
- Limit entries only when price trades through the limit by a tick (NinjaTrader's *fill limit on touch* is off).
- Stops and targets checked minute by minute, with 1 tick of slippage on stops.
- $1 commission per contract round trip.

The NinjaScript bot was run through this data, and its New York module matches `tools/backtest_orb.py` trade for trade.

| Module | Trades | Wins | Losses | Net |
|---|---|---|---|---|
| New York | 3 | 3 | 0 | +$703 |
| Asia | 5 | 3 | 2 | +$535 |
| **Total** | **8** | **6** | **2** | **+$1,238** (profit factor 10.4, worst drop −$132) |

In points: **+61.9 points per contract** after costs in 15 trading days (about 87 points a month at that pace; 1 point = $10 per contract).

All 4 weeks were positive; 6 of the 8 trading days with a trade were positive (worst day −$94, best day +$298, 24% of the total). NinjaTrader's *percent profitable* counts each contract separately: **12 of 16 = 75%** here.

### Percent profitable (v3.28)

NinjaTrader's *percent profitable* counts each contract as its own trade, and a $1-per-contract commission turns an exit at exactly the entry price into a −$1 "loss". On the January 15-minute data the 5 losing contracts in v3.27 were:
- **4 from two Asia trades** (Thu 08 and Mon 12 Jan) that reached neither a target nor the stop and closed slightly down at 00:00.
- **1 runner** stopped at exact breakeven after target 1 (−$2 for that contract).

Moving the runner's stop to **entry + 1 point** instead of exact breakeven turns that scratch into a small win (+$8):

| Change (15-minute) | % profitable | Net |
|---|---|---|
| v3.27 (exact breakeven) | 69% (11 of 16) | +$1,228 |
| **Breakeven + 1 point (default)** | **75% (12 of 16)** | **+$1,238** |
| Breakeven + 0.5 / + 2 points | 75% | +$1,233 / +$1,248 |
| Breakeven + 5 points | 69% | +$1,040 |
| One target: both contracts at +10 | 75% (6 of 8) | +$1,044 |
| New York positions closed at 10:00 | 75% | +$1,160 |
| Target 1 at +8 / +12 | 69% | +$1,108 / +$1,293 |

+1 point is the smallest lock-in that covers commission and slippage; a bigger one sits closer to price and stops more runners out before +20. Any further filter would be tuned to the last two losing trades, so it isn't added: test on more months first (section 6).

### 15-minute compared with 5-minute (same rules)

| Chart | Trades | Wins | Losses | % profitable (NinjaTrader) | Net | Worst drop |
|---|---|---|---|---|---|---|
| 5-minute (v3.26, New York range 08:20–08:50) | 11 | 9 | 2 | 73% | +$1,857 | −$149 |
| **15-minute (v3.27, New York range 08:30–09:00)** | **8** | **6** | **2** | **69%** | **+$1,228** | **−$132** |

(Both rows use exact breakeven for the runner; v3.28's entry + 1 point adds $10 on 15-minute.)

On 15-minute candles the bot traded less in January:
- **Bigger breakout candles:** an Asia market entry is taken at the close of a 15-minute candle, which is usually further from the range midpoint, so more stops came out wider than 12 points (Asia Jan 1, Jan 5 and Jan 6; New York Jan 20 was skipped for the same reason).
- **Later New York signals:** the range ends at 09:00, leaving one hour for the breakout and the limit fill; two New York limits (Jan 13 and Jan 22) didn't fill by 10:00.
- A max stop of 15 points added 4 trades on 15-minute (12 trades, +$1,353, worst drop −$255). It isn't the default: those trades risk up to $300 for a $100–$300 win.

### How the rules were chosen (tested on 5-minute candles, before v3.27)

| Change | % profitable (NinjaTrader) | Trades | Wins | Losses | Net |
|---|---|---|---|---|---|
| Limit entry both, target 1 +15 (v3.22) | 43% | 12 | 5 | 7 | +$440.50 |
| Asia market entry + target 1 +10 (v3.23) | 67% | 14 | 10 | 4 | +$1,357.50 |
| + strong close 60% (v3.24) | 73% | 13 | 10 | 3 | +$1,451.50 |
| + 5-day trend filter (v3.25) | 79% | 11 | 9 | 2 | +$1,608.50 |
| + 2 contracts per trade (v3.26) | 73% | 11 | 9 | 2 | +$1,857 |

- **Asia market entry:** with a limit, the Asia breakouts that came back to fill were mostly the failing ones; the best ones never came back.
- **Target 1 at +10:** several trades went 10–14 points in profit and then reversed or ran out of time before +15.
- **Strong close:** a breakout candle that closes near its middle often fails. 55–65% gave the same result, and it helped in every configuration tested.
- **Trend filter:** all three losers left in v3.24 were sells during a strong rally. A 3-day look-back gave the same result, 10 days nearly the same.
- **2 contracts:** with dollar-risk sizing, wins ranged from $97 to $298; now every win is the same size, and the best day fell from 37% to 32% of the total.
- **0.5-point breakout rule:** without it, losses rose in every version tested.
- **Breakeven fix (v3.23):** the runner's stop moves to breakeven only after target 1 has actually filled.

### Every entry (15-minute, New York and Asia)

![Every entry the bot took on the January 2026 data: breakout candle, entry, stop, targets, runner stop and exits for all 8 trades](images/v3_all_entries.png)

*Drawn from the NinjaScript bot's own run on the January data (illustration, not a NinjaTrader screenshot).*

### New York trades (15-minute)

![Every New York trade on the Jan 2026 MGC data: opening range, VWAP, entry, stop, targets and exits](images/v3_entries.png)

*Redraw it from any export with `python3 tools/draw_trades.py "MGC 02-26.Last.txt"`.*

| Day | Setup | Contracts | Exit | Result |
|---|---|---|---|---|
| Fri 02 Jan | SELL limit 4373.5 | 2 | T1 + T2 | +$298 |
| Tue 06 Jan | BUY limit 4478.6 | 2 | T1 + T2 | +$298 |
| Tue 13 Jan | BUY limit 4629.4 | – | cancelled at 10:00 (not filled) | – |
| Fri 16 Jan | BUY limit 4607.0 | 2 | T1 + runner at entry + 1 | +$107 |
| Thu 22 Jan | BUY limit 4830.8 | – | cancelled at 10:00 (not filled) | – |

Skipped: Mon 05 Jan (Monday); Fri 09 and Tue 20 Jan (stop wider than 12 points). Thu 15 Jan broke out on the 09:45 candle, too late for a limit before 10:00.

### Asia trades (15-minute)

New York time. Monday-evening sessions belong to Tuesday's trading day.

| Session (evening of) | Setup | Contracts | Exit | Result |
|---|---|---|---|---|
| Wed 07 Jan | SELL | 2 | T1 + 00:00 exit | +$188 |
| Thu 08 Jan | BUY | 2 | 00:00 exit | −$94 |
| Mon 12 Jan | BUY | 2 | 00:00 exit | −$38 |
| Tue 13 Jan | BUY | 2 | T1 + 00:00 exit | +$183 |
| Mon 19 Jan | BUY | 2 | T1 + T2 | +$296 |

Skipped: Thu 01, Mon 05, Tue 06 and Tue 20 Jan (stop wider than 12 points).

**Read this before trading:**

- **8 trades in 3 weeks proves nothing.** The 0.5-point rule, the strong-close and trend filters, the 10/20 targets, the entry types and the timeframe were all chosen after looking at this data, so they will look better here than on new months.
- **January 2026 was a strong rally** (gold +14%). Most of the profit came from buys, and the trend filter mostly removed sells.
- **The trend filter needs 5 finished trading days.** The data here starts on 1 Jan, so it wasn't active until the evening of 8 Jan. In NinjaTrader, load at least 10 days so it's active from the start.
- **Test on more months** (section 6) before trusting the pace this sample suggests.

## 5. Install

1. Copy `MGCOpeningRangeBreakout.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open the **NinjaScript Editor** and press **F5** to compile.
3. Open a chart of the **MGC front month**, **15 Minute**, with an **ETH / 24-hour** trading-hours template, and **Days to load at least 10** (for the trend filter).
4. Add the strategy **MGCOpeningRangeBreakout**. Check these settings:
   - **Sessions:** Asia (20:00–00:00), London, New York (07:00–10:00) and London Close. Session box opacity 30%, outline width 1, label text size 9.
   - **New York module:** on, range 08:30–09:00, max stop 12 points, targets 10 and 20 points, limit entry on, cancel an unfilled limit at 10:00, close all positions at 11:30.
   - **Asia module:** on, range 20:00–20:30, max stop 12 points, targets 10 and 20 points, limit entry **off** (market entry), close all positions at 00:00.
   - **Risk and filters:** VWAP filter on, minimum breakout close 0.5 points, strong close 60, trend filter 5 days, fixed contracts 2, daily loss limit and profit target off, monthly points target 100 (loss limit off), *No trades on Monday's trading day* on (*Also skip Monday-evening Asia* off).
   - **Visuals:** opening range boxes on, opacity 10%, outline width 1. Entry, SL and TP lines on, width 1. Status panel text size 8, box opacity 30%.
5. Read `SITUATIONS.md` for what the bot does in each situation and what each status message means.
6. Run it on a **Sim** account first. The Output window logs every breakout, including skipped ones and why, and when each limit order fills or is cancelled.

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

Only then size the position toward a monthly income goal.
