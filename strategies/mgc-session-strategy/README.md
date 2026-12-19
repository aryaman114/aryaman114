# MGC Opening Range Breakout: New York + Asia (NinjaTrader 8 bot)

An intraday bot for **Micro Gold futures (MGC)** on **prop-firm accounts**. It marks the four sessions of a session indicator (Asia, London, New York, London Close) and trades **two entry modules with the same rules**: the **New York** session (07:00–10:00 New York time) and the **Asia** session (20:00–00:00 New York time). Both take **buy and sell setups**: a breakout of the session's opening range, filtered by VWAP. Each module can be switched off.

| Item | Rule |
|---|---|
| Instrument | MGC (Micro Gold): tick $0.10 = $1.00. **1 point ($1 of gold price) = $10 per contract** |
| Chart | 5-minute, **ETH / 24-hour** trading hours |
| Trading windows | **New York 07:00–10:00** and **Asia 20:00–00:00** (New York time). **No trades on Monday's trading day** (Sunday 18:00 – Monday 17:00) |
| Setup | **New York:** first 5-min close at least 0.5 points outside the 08:20–08:50 range, on the correct side of VWAP. **Asia:** the **breakout** and the ICT **sweep → MSS → FVG** run together on the 20:00–20:30 range, and **whichever forms first** is traded |
| Stop | Opening-range midpoint. The day is skipped if the stop is more than 12 points away |
| Targets | **Half off at +15 points, the rest at +20 points** (New York and Asia); the runner's stop moves to breakeven after +15 |
| Size | $200 risk per trade, in whole contracts (max 10) |
| Limits | At most 1 New York + 1 Asia trade per trading day, one position at a time. Closed at the session end (**10:00** New York, **00:00** Asia) |

Files:

- `ninjatrader/MGCOpeningRangeBreakout.cs`: the NinjaTrader 8 bot (also draws the session indicator)
- `tools/backtest_orb.py`: backtests the New York module on NinjaTrader 1-minute exports
- `tools/draw_trades.py`: draws every New York trade on a chart (`images/v3_entries.png`)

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
| New York opening range | 08:20 – 08:50 | 18:50 – 19:20 | 17:50 – 18:20 |
| Asia opening range | 20:00 – 20:30 | 06:30 – 07:00 | 05:30 – 06:00 |
| **London Close** | 10:00 – 12:00 | 20:30 – 22:30 | 19:30 – 21:30 |

\*US daylight saving runs from mid-March to early November. The bot works in New York time, so it adjusts automatically.

The bot places orders **only in the New York and Asia sessions**. London and London Close are drawn for reference only.

## 2. The setups

| Module | Opening range | Entries | Flat at | Why that time |
|---|---|---|---|---|
| **New York** | 08:20 – 08:50 | 08:50 – 10:00 | 10:00 | COMEX gold open (08:20) and US data (08:30) |
| **Asia** | 20:00 – 20:30 | 20:30 – 00:00 | 00:00 | Shanghai gold open (09:00 Beijing) |

### Asia entry: breakout OR sweep → MSS → FVG, whichever forms first (default, setting *Asia entry = Both*)

Both setups are watched from 20:30 to 00:00, and the **first one to form takes the night's single Asia trade**.

- **Breakout first:** a 5-min close at least 0.5 points beyond the Asia range, on the correct side of VWAP. The bot enters at the close and ignores the MSS for the rest of the night.
- **MSS first:** the bot looks for the FVG and works the limit order. The breakout is ignored while that order is waiting.
- **A setup that ends without a trade doesn't use up the night.** This covers no FVG, a limit cancelled unfilled, or a stop that's too wide. The other setup can still trade later.

The sweep → MSS → FVG setup, step by step (also available on its own with *Asia entry = SweepMssFvg*):

1. **Sweep:** between 20:30 and 00:00, price trades at least 0.5 points beyond the Asia range high (for a sell) or low (for a buy).
2. **MSS:** a strong 5-min candle (body at least 40%) closes through the last swing point that formed before the sweep extreme. For a sell, that's a close below the last swing low; for a buy, a close above the last swing high. The candle must also close back inside the range. The MSS must come within 12 candles of the sweep.
3. **FVG:** the bot finds the Fair Value Gap left by the MSS move, at least 0.5 points.
   - **Bearish FVG (for a sell):** candle 1's low is above candle 3's high.
   - **Bullish FVG (for a buy):** candle 1's high is below candle 3's low.
   - It must form after the sweep extreme, by the MSS candle or within 2 candles after it.
4. **Entry:** a **limit order at the FVG midpoint** (consequent encroachment).
5. **Stop:** 1 tick beyond the sweep extreme. The trade is skipped if that's more than 12 points from the entry.
6. **Cancellation:** the order is cancelled if a candle closes through the far side of the FVG, after 12 candles, or at 00:00.
7. **Targets:** +15 and +20 points from the entry, with breakeven after +15. Flat at 00:00.

**Other settings:**
- *Asia entry = SweepMSS* enters at the MSS candle's close instead of waiting for the FVG.
- *Asia entry = Breakout* uses the New York breakout rules below on the Asia range.
- **Swing:** a 5-min low with 2 higher lows on each side (or a high with 2 lower highs).
- **No VWAP filter** on the sweep entries.

### New York entry: opening-range breakout

**Opening range:** the high and low of **08:20–08:50**, around the COMEX gold open. The midpoint is halfway between them.

### BUY

1. A 5-minute candle **closes at least 0.5 points above the range high**, between 08:50 and 10:00. A weaker close is ignored, and the bot keeps watching.
2. That close is **above the session VWAP** (VWAP starts at the 18:00 session open).
3. Buy at the close of that candle.

### SELL

1. A 5-minute candle **closes at least 0.5 points below the range low**, between 08:50 and 10:00. A weaker close is ignored, and the bot keeps watching.
2. That close is **below the session VWAP**.
3. Sell at the close of that candle.

**Only the first qualifying breakout of the day counts.** If its stop (the distance to the range midpoint) is more than **12 points**, there's no trade that day. A very wide range means too much risk for the 15–20 point targets.

## 3. Stop, targets and size

- **Stop:** the opening-range midpoint.
- **Target 1:** +15 points, for half the contracts (rounded up).
- **Target 2:** +20 points, for the rest. Once +15 is reached, this runner's stop moves to breakeven.
- **Contracts:** floor($200 ÷ (stop points × $10)), max 10. With only 1 contract there's a single target at +15.
- **Time exit:** anything still open is closed at 10:00, the end of the New York session.

| Stop distance | Contracts | Full win (T1 + T2) | Loss |
|---|---|---|---|
| 4 points | 5 (3 + 2) | +$850 | −$200 |
| 6 points | 3 (2 + 1) | +$500 | −$180 |
| 8 points | 2 (1 + 1) | +$350 | −$160 |
| 10 points | 2 (1 + 1) | +$350 | −$200 |
| 12 points | 1 | +$150 | −$120 |

## 4. Results on real data

**Data:** MGC 02-26, 1-minute bars, **2–22 Jan 2026**, 15 trading days.

**Fill model:**
- Entry at the next 5-min open plus 1 tick.
- Stops checked minute by minute, with 1 tick of slippage.
- $1 commission per contract round trip.

The NinjaScript bot was run through this data, and its New York module matches `tools/backtest_orb.py` trade for trade.

**Default settings:**
- **New York:** breakout, close at least 0.5 points beyond the range.
- **Asia:** *Both* (breakout or sweep → MSS → FVG, whichever forms first).
- **Targets:** +15 / +20 points.

| Module | Trades | Wins | Losses | Net |
|---|---|---|---|---|
| New York | 5 | 4 | 1 | +$419 |
| Asia | 8 | 5 | 3 | +$794 |
| **Total** | **13** | **9** | **4** | **+$1,213** (profit factor 3.3, worst drop −$352) |

### Targets compared (same entries)

| Targets | New York | Asia | Total |
|---|---|---|---|
| +10 / +15 (previous) | +$540 | +$598 | +$1,138 |
| **+15 / +20 (default)** | **+$419** | **+$794** | **+$1,213** |

Bigger targets helped **Asia**, which has until 00:00 for price to travel. They hurt **New York**, where everything must close at 10:00:
- **Jan 13 and Jan 16:** the trades closed at 10:00 for +$78 and +$35 instead of reaching target 1.
- **Jan 20:** reached +15, but the runner came back to breakeven instead of reaching +20.

The New York and Asia targets are separate settings if you want them to differ.

### Asia entry compared (targets +15 / +20)

| Asia entry | Asia trades | Wins | Losses | Asia net | Total with New York |
|---|---|---|---|---|---|
| **Both, first one wins (default)** | 8 | 5 | 3 | +$794 | +$1,213 (13 trades) |
| Sweep → MSS → FVG only | 0 | 0 | 0 | $0 | +$419 (5 trades) |
| Sweep → MSS only | 1 | 0 | 1 | −$33 | +$386 (6 trades) |
| Breakout only | 8 | 5 | 3 | +$794 | +$1,213 (13 trades) |

On this data, *Both* matched the breakout-only result. The breakout formed first every night except Thu 15 Jan: there, the MSS came first (21:15), found no FVG, and the breakout then traded at 21:55. In January the Asia session swept one side of its range in 14 of 16 sessions, but price came back through the range in only 2. Gold was trending, so reversal setups like MSS rarely appeared. On a scripted MSS session, the FVG path worked as designed: it found the FVG, filled at the midpoint and hit both targets.

### How losing trades were reduced (measured with the earlier +10 / +15 targets)

The losing trades shared one trait: **the breakout candle only just closed outside the range**. Losers closed a median of 0.45 points beyond it; winners closed 1.25 points beyond. So a breakout now has to **close at least 0.5 points beyond the range**. Weaker closes are ignored, and the bot keeps watching.

| Settings tested | Trades | Wins | Losses | Net |
|---|---|---|---|---|
| No minimum (v3.4) | 14 | 8 | 6 | +$548.50 |
| **Close ≥ 0.5 points beyond (default)** | **13** | **9** | **4** | **+$1,138** |
| Close ≥ 1.0 point beyond | 12 | 8 | 4 | +$865 |
| Skip Monday-evening Asia too | 11 | 7 | 4 | +$711.50 |
| 0.5 points + skip Monday-evening Asia | 10 | 7 | 3 | +$906 |

### New York trades

![Every New York trade on the Jan 2026 MGC data: opening range, VWAP, entry, stop, targets and exits](images/v3_entries.png)

*Redraw it from any export with `python3 tools/draw_trades.py "MGC 02-26.Last.txt"`.*

| Day | Setup | Contracts | Exit | Result |
|---|---|---|---|---|
| Tue 06 Jan | BUY | 2 | T1 + 10:00 exit | +$302 |
| Thu 08 Jan | SELL | 2 | stop | −$145 |
| Tue 13 Jan | BUY | 1 | 10:00 exit | +$78 |
| Fri 16 Jan | BUY | 1 | 10:00 exit | +$35 |
| Tue 20 Jan | BUY | 2 | T1 + breakeven | +$149 |

### Asia trades

New York time. Monday-evening sessions belong to Tuesday's trading day.

| Session (evening of) | Setup | Contracts | Exit | Result |
|---|---|---|---|---|
| Thu 01 Jan | BUY (breakout) | 2 | T1 + 00:00 exit | +$275 |
| Mon 05 Jan | BUY (breakout) | 1 | T1 | +$147 |
| Wed 07 Jan | SELL (breakout) | 2 | 00:00 exit | +$224 |
| Thu 08 Jan | BUY (breakout) | 2 | 00:00 exit | −$94 |
| Mon 12 Jan | SELL (breakout) | 1 | stop | −$113 |
| Tue 13 Jan | BUY (breakout) | 2 | 00:00 exit | +$186 |
| Thu 15 Jan | SELL (breakout, after an MSS with no FVG) | 2 | stop | −$179 |
| Mon 19 Jan | BUY (breakout) | 2 | T1 + T2 | +$348 |

**Read this before trading:**

- **13 trades in 3 weeks proves nothing.** The 0.5-point rule and the 15/20 targets were chosen after looking at this data, so they will look better here than on new months.
- **January 2026 was a strong rally** (gold +14%). Most of the profit came from buys; sells lost money overall.
- **Test on more months** (section 6) before trusting the pace this sample suggests.

## 5. Install

1. Copy `MGCOpeningRangeBreakout.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open the **NinjaScript Editor** and press **F5** to compile.
3. Open a chart of the **MGC front month**, **5 Minute**, with an **ETH / 24-hour** trading-hours template.
4. Add the strategy **MGCOpeningRangeBreakout**. Check these settings:
   - **Sessions:** Asia (20:00–00:00), London, New York (07:00–10:00) and London Close.
   - **New York module:** on, range 08:20–08:50, max stop 12 points, targets 15 and 20 points.
   - **Asia module:** on, range 20:00–20:30, *Asia entry* = Both (or SweepMssFvg / SweepMSS / Breakout), max stop 12 points, targets 15 and 20 points.
   - **Risk and filters:** VWAP filter on, minimum breakout close 0.5 points, $200 per trade, max 10 contracts, *No trades on Monday's trading day* on (*Also skip Monday-evening Asia* off).
5. Run it on a **Sim** account first. The status panel (top right) shows the session times, the range, VWAP and today's decision. The Output window logs every breakout, including skipped ones and why.

**Prop firms:** $200 risk per trade suits one 100K account. For two 50K accounts copy-traded, use $100 each. With up to 2 trades a day (Asia + New York), the worst day is about −$400. Some firms don't allow fully automated trading on funded accounts; if yours doesn't, use the bot's alerts and place the trades yourself.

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
