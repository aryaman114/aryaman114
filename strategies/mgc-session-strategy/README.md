# MGC New York Opening Range Breakout (NinjaTrader 8 bot)

An intraday bot for **Micro Gold futures (MGC)** on **prop-firm accounts**. It marks the four sessions of a session indicator (Asia, London, New York, London Close), then trades **only in the New York session (07:00–10:00 New York time)**. It takes **both buy and sell setups**: a breakout of the 08:20–08:50 opening range, filtered by VWAP.

| Item | Rule |
|---|---|
| Instrument | MGC (Micro Gold): tick $0.10 = $1.00. **1 point ($1 of gold price) = $10 per contract** |
| Chart | 5-minute, **ETH / 24-hour** trading hours |
| Trading window | **New York session 07:00–10:00 New York time**, Tuesday to Friday (**no Mondays**) |
| Setup | First 5-min close outside the **08:20–08:50 opening range**, on the correct side of VWAP (optional: ICT **FVG retrace** entry) |
| Stop | Opening-range midpoint. The day is skipped if the stop is more than 12 points away |
| Targets | **Half off at +10 points, the rest at +15 points**; the runner's stop moves to breakeven after +10 |
| Size | $200 risk per trade, in whole contracts (max 10) |
| Limits | 1 trade a day. Anything still open is closed at **10:00** |

Files:

- `ninjatrader/MGCOpeningRangeBreakout.cs`: the NinjaTrader 8 bot (also draws the session indicator)
- `tools/backtest_orb.py`: backtests the same rules on NinjaTrader 1-minute exports
- `tools/draw_trades.py`: draws every trade on a chart (`images/v3_entries.png`)

> Educational material, not financial advice. Futures are leveraged and most traders lose money.
> 15 trading days of data is **not** enough to prove an edge. Read the results section before trading it.

---

## 1. Session indicator

The bot draws each session as a labelled box with its start and end time, for example `NEW YORK 07:00-10:00`. All the times are settings, so you can type in your own indicator's times.

| Session | New York time | India (IST), winter | India (IST), summer* |
|---|---|---|---|
| **Asia** | 20:00 – 00:00 | 06:30 – 10:30 | 05:30 – 09:30 |
| **London** | 02:00 – 05:00 | 12:30 – 15:30 | 11:30 – 14:30 |
| **New York** (trading) | **07:00 – 10:00** | **17:30 – 20:30** | **16:30 – 19:30** |
| Opening range (inside New York) | 08:20 – 08:50 | 18:50 – 19:20 | 17:50 – 18:20 |
| **London Close** | 10:00 – 12:00 | 20:30 – 22:30 | 19:30 – 21:30 |

\*US daylight saving runs from mid-March to early November. The bot works in New York time, so it adjusts automatically.

The bot places orders **only during the New York session**. Asia, London and London Close are drawn for reference only.

## 2. The two setups

**Opening range:** the high and low of **08:20–08:50**, around the COMEX gold open. The midpoint is halfway between them.

### BUY

1. A 5-minute candle **closes above the range high**, between 08:50 and 10:00.
2. That close is **above the session VWAP** (VWAP starts at the 18:00 session open).
3. Buy at the close of that candle.

### SELL

1. A 5-minute candle **closes below the range low**, between 08:50 and 10:00.
2. That close is **below the session VWAP**.
3. Sell at the close of that candle.

**Only the first qualifying breakout of the day counts.** If its stop (the distance to the range midpoint) is more than **12 points**, there's no trade that day. A very wide range means too much risk for the 10–15 point targets.

### Optional ICT entry: FVG retrace (setting *Entry mode = FvgRetrace*)

Instead of entering on the breakout candle's close, the bot waits for price to come back into the **Fair Value Gap** the breakout left behind.

1. **Same breakout first.** It waits for the same opening-range breakout and VWAP condition.
2. **Find the FVG** in the breakout direction (3 candles, at least 1 point):
   - **Bullish FVG:** candle 3's low is above candle 1's high.
   - **Bearish FVG:** candle 3's high is below candle 1's low.
   - The gap must form up to 6 candles before the breakout candle, or within 2 candles after it.
3. **Entry:** a **limit order at the gap's midpoint** (ICT "consequent encroachment").
4. **Stop:** 1 tick beyond candle 1 of the FVG. The trade is skipped if that's more than 12 points away.
5. **Same targets:** +10 and +15 points, with the runner moved to breakeven after +10.
6. **Cancellation:** the order is cancelled if a candle closes through the far side of the gap, after 12 candles, or at 10:00.

**On the Jan 2026 data the FVG entry did worse**, so the default stays *Breakout close*:

| Entry mode | Trades | Wins | Losses | Net |
|---|---|---|---|---|
| **Breakout close** (default) | 6 | 4 | 2 | **+$307** |
| FVG retrace | 3 | 1 | 2 | **−$41** |

On the strongest breakouts (Jan 6, 13 and 16), price never came back to the gap, or no gap formed, or the stop was too wide. The FVG orders did fill on two of the days that reversed (Jan 8 and Jan 21). Test both modes on more months before choosing. `tools/backtest_orb.py` and `tools/draw_trades.py` cover the breakout-close mode; the FVG mode was tested by running the NinjaScript code itself through the same data.

## 3. Stop, targets and size

- **Stop:** the opening-range midpoint.
- **Target 1:** +10 points, for half the contracts (rounded up).
- **Target 2:** +15 points, for the rest. Once +10 is reached, this runner's stop moves to breakeven.
- **Contracts:** floor($200 ÷ (stop points × $10)), max 10. With only 1 contract there's a single target at +10.
- **Time exit:** anything still open is closed at 10:00, the end of the New York session.

| Stop distance | Contracts | Full win (T1 + T2) | Loss |
|---|---|---|---|
| 4 points | 5 (3 + 2) | +$600 | −$200 |
| 6 points | 3 (2 + 1) | +$350 | −$180 |
| 8 points | 2 (1 + 1) | +$250 | −$160 |
| 10 points | 2 (1 + 1) | +$250 | −$200 |
| 12 points | 1 | +$100 | −$120 |

## 4. Results on real data

**Data:** MGC 02-26, 1-minute bars, **2–22 Jan 2026**, 15 New York sessions.

**Fill model:**
- Entry at the next 5-min open plus 1 tick.
- Stops checked minute by minute, with 1 tick of slippage.
- $1 commission per contract round trip.

The NinjaScript bot was run through this data and matches the Python backtester trade for trade.

![Every trade the bot took on the Jan 2026 MGC data: opening range, VWAP, entry, stop, targets and exits](images/v3_entries.png)

*Redraw it from any export with `python3 tools/draw_trades.py "MGC 02-26.Last.txt"`.*

| Day | Setup | Contracts | Result |
|---|---|---|---|
| Tue 06 Jan | BUY | 2 | +$238 |
| Thu 08 Jan | SELL | 3 | −$184 |
| Tue 13 Jan | BUY | 1 | +$97 |
| Fri 16 Jan | BUY | 1 | +$98 |
| Tue 20 Jan | BUY | 2 | +$252 |
| Wed 21 Jan | BUY | 2 | −$193 |
| **Total** | 6 trades, 4 wins | | **+$308** (profit factor 1.8) |

**Days with no trade:**
- **Mondays:** 3 days.
- **Stop more than 12 points:** 5 days.
- **No breakout inside the New York session:** 1 day.

**Removed strategies:** these were tested on the same data, lost money, and have been deleted from the project. They're still in the git history.

| Strategy | Trades | Result |
|---|---|---|
| Overnight-range sweep & reclaim / break & retest (v1) | 8 | −$903 |
| London-bias session strategy (v2.3) | 4 | −$728 |
| London bias + MSS reversals + London range (v2.2) | 3 | −$543 |

**Read this before trading:**

- **6 trades in 3 weeks proves nothing.** Luck alone can produce a result like this.
- **January 2026 was a strong rally** (gold +14%). Buys made +$492 on 5 trades; the only sell lost $184. **The sell side is untested.**
- **The pace is about $430 a month at $200 risk**, which is below an $800–$1,000 goal. Don't raise the risk to close the gap until more months confirm the result.

## 5. Install

1. Copy `MGCOpeningRangeBreakout.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open the **NinjaScript Editor** and press **F5** to compile.
3. Open a chart of the **MGC front month**, **5 Minute**, with an **ETH / 24-hour** trading-hours template.
4. Add the strategy **MGCOpeningRangeBreakout**. Check these settings:
   - **Sessions:** Asia, London, New York (07:00–10:00) and London Close. The opening range is 08:20–08:50.
   - **Entry:** VWAP filter on, max stop 12 points.
   - **Targets:** 10 and 15 points.
   - **Risk:** $200 per trade, max 10 contracts, *No trades on Monday* on.
5. Run it on a **Sim** account first. The status panel (top right) shows the session times, the range, VWAP and today's decision. The Output window logs every breakout, including skipped ones and why.

**Prop firms:** $200 risk per trade suits one 100K account. For two 50K accounts copy-traded, use $100 each. With 1 trade a day, the worst day is about −$200. Some firms don't allow fully automated trading on funded accounts; if yours doesn't, use the bot's alerts and place the trades yourself.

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
