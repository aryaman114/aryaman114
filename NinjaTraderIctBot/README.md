# ICT Session Sweep: a NinjaTrader 8 bot for MGC

A NinjaTrader 8 strategy that trades **MGC (Micro Gold)** using the ICT market-structure model:

> **1H bias → resting liquidity → 5m liquidity sweep → market structure shift (MSS) → entry in an FVG or breaker block.**

It takes both buys and sells. It trades at most **2 times a day**: one trade in the **Asia** session and one in the **New York** session. The stop is **15 points or the session high/low, whichever loses less**, and the target is **15 points**. Everything is drawn on the chart. You can **drag the entry, stop and target lines** to move the live orders, and change every rule in the settings.

**Bearish (sell) setup:**

![What the bot draws on a 5-minute MGC chart: liquidity levels, sweep, MSS, FVG, entry, stop, target and the status panel](images/ict-session-sweep-chart.png)

**Bullish (buy) setup:** the mirror image. Price sweeps a **low**, MSS breaks a **swing high**, the bot buys in a **bullish FVG**, with the stop below and the target above.

![Bullish buy setup: sweep of the Asia low, MSS up, buy limit in the bullish FVG, stop below the session low, target 15 points higher](images/ict-bullish-setup.png)

*The trades in both pictures come from the bot's test run on simulated prices, not live market data.*

> ⚠️ This is a trading tool, not a promise of profit. Test it in **Playback** and on a **Sim account** before using real or prop-firm accounts. Also check that your prop firm allows automated trading: some firms don't, or only on evaluation accounts.

## The rules

The rules below describe a long. A short is the mirror image.

| Step | What the bot checks |
|---|---|
| 1. **1H bias** | It tracks 1H swing highs and lows. When a 1H candle **closes above the last 1H swing high**, the bias is **bullish**: longs only. When a 1H candle closes below the last 1H swing low, the bias is bearish: shorts only. |
| 2. **Liquidity** | It marks where stops rest: **previous day high/low** (PDH/PDL), **Asia, London and NY session highs/lows**, **1H swing highs/lows**, **5m swing highs/lows**, and **equal highs/lows** (EQH/EQL). The status panel shows the *draw on liquidity*: the next level price is likely to reach in the bias direction. |
| 3. **Sweep** | Inside the Asia or NY window, a 5m candle trades **below sell-side liquidity** and **closes back above it**, either on the same candle or the next one. |
| 4. **MSS** | Within 12 candles, a 5m candle **closes above the last 5m swing high** that formed before the sweep low. The candle needs a real body: by default at least 50% of its range (displacement). |
| 5. **Entry** | **Limit order** at the 50% level of the latest unfilled **bullish FVG** in the move up. If there is no FVG, it uses the **bullish breaker block**: the last up-close candle at that swing high. |
| 6. **Stop** | **15 points** below the entry **or** 2 ticks below the **session low**, whichever is **closer** (the smaller loss). |
| 7. **Target** | **15 points** above the entry. |
| 8. **Limits** | 1 trade per session and at most 2 per day. An entry order that doesn't fill within 12 candles is cancelled. It is also cancelled if price reaches the target first, closes beyond the stop, or the session ends. |

**MGC points:** 1 point is a $1.00 move in the gold price, which is **$10 per MGC contract**. So 15 points = **$150 per contract**, and 1 tick = 0.1 = $1. If by "15 points" you meant something else (for example 15 ticks = 1.5 points), change **Stop (points)** and **Target (points)**.

**Sessions** default to New York time:

| Window | Time (ET) | Use |
|---|---|---|
| Asia | 20:00–00:00 | trade window, and its high/low becomes liquidity |
| London | 02:00–05:00 | liquidity only (no trades) |
| New York | 07:00–11:00 | trade window, and its high/low becomes liquidity |
| Flatten | 16:50 | cancels orders and closes any position before the CME close |

In India time (IST), Asia is 05:30–09:30 and NY is 17:30–21:30 in winter. In US summer time, both are one hour earlier. The bot converts the times itself, so you only change them if you want different windows.

## Install

**Easiest: one file.**
1. Download **`dist/IctSessionSweep.cs`**. It's the complete bot in a single file.
2. Copy it into `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
3. Open **New → NinjaScript Editor** and press **F5** to compile.

**Or import:** go to **Tools → Import → NinjaScript Add-On…** and choose `dist/IctSessionSweep_NT8.zip`, which contains the same single file.

Use only one copy. Don't also put the two files from `Strategies/` in that folder, or NinjaTrader reports duplicate classes.

## Use it

1. Open a **5-minute MGC chart** with at least **10 days** of data. Right-click the chart → **Strategies… → IctSessionSweep**.
2. Choose the **account**: Sim101 to test, or your leader account if you use the copy trader.
3. Check the settings (below), tick **Enabled**, then click **OK**.
4. The chart now shows the liquidity lines, session boxes, setups and the status panel (top-left). The bot places orders only in **real time**. History is drawn and simulated so you can see past setups.

**With the Prop Copy Trader:** run the bot on the **leader account only**. The copy trader sends each trade to your prop accounts at their ratio. Don't run the bot on the follower accounts too, or they get double trades.

## What's on the chart

| Drawing | Meaning |
|---|---|
| Blue lines | Buy-side liquidity (highs), labelled PDH, Asia high, 1H high, EQH… |
| Orange lines | Sell-side liquidity (lows). The line turns **dashed** once price takes it. |
| Grey boxes | Asia, London and NY session ranges |
| ▲ / ▼ + "Sweep …" | The liquidity sweep that started the setup |
| Solid line "MSS" | The swing that was broken: the market structure shift |
| Purple box "FVG" / gold box "Breaker" | The entry zone |
| White dashed / red / green | Entry, stop and target, with $ amounts. These stay on the chart as a record. |
| "TARGET +$150" / "STOP -$39" | The result of each trade |
| "1H BOS up/down" | Where the 1H bias changed |
| Status panel (top-left) | Bias, draw on liquidity, current session, trades today, day P&L, the current setup step and the last messages |

### Modify a trade on the chart

While an order is working or a trade is open, three full-width lines appear: **ENTRY** (white dashed), **STOP** (red) and **TARGET** (green). **Click a line and drag it**, and the bot moves the real order within about half a second:
- The entry line moves the limit order, before it fills.
- The stop and target lines move the bracket, before or after the fill.

A line dragged to an impossible place snaps back, and the reason appears in the panel. Examples: a stop above the entry on a long, or a target below the market. Turn this off with **Drag lines to modify orders**.

## Settings

| Group | Main settings |
|---|---|
| 1. Sessions | Session time zone (default Eastern), Asia / NY / London times, trade Asia, trade NY, flatten time |
| 2. Bias and liquidity | Use 1H bias, bias timeframe, swing strength (1H and 5m), which liquidity to use, equal-high/low tolerance, candles allowed to close back after a sweep, *need room to the draw on liquidity* |
| 3. Entry | Allow longs/shorts, **Entry model** (FVG then breaker / FVG only / breaker only), **Entry price in zone** (edge or 50%), minimum FVG size, max candles from sweep to MSS, MSS candle body %, cancel if not filled within N candles |
| 4. Risk | Contracts, **Stop (points) = 15**, **Target (points) = 15**, **Stop mode** (smaller of both / 15 points only / session high-low only), stop buffer, minimum stop, max trades per day = 2, daily loss limit $, simulate trades on history |
| 5. Chart | Days to draw, each drawing on/off, status panel, drag lines to modify |
| 6. Colors | Every colour |

If NinjaTrader is set to a time zone other than your PC's (**Tools → Options → General**), enter that zone in **NinjaTrader time zone**, for example `India Standard Time`.

## Testing so far

- **Done:** I compiled the strategy with the C# 5 language version that NinjaTrader uses, against stand-ins for the NinjaTrader API.
- **Done:** I ran the setup logic on about 4 months of **simulated** 5-minute gold prices, using 3 random seeds and simulated fills. Checks that held on every run:
  - never more than 1 trade per session or 2 per day
  - stop never wider than 15 points
  - target always 15 points
  - entries only in the Asia and NY windows
- **Not done:** it has **not been run inside NinjaTrader**, and not on real MGC data. The P&L from simulated prices means nothing about real performance.

Before going live, backtest it:
1. Run it in the **Strategy Analyzer** on MGC 5-minute data with 1 tick per bar, or with Tick Replay for realistic fills.
2. Run it in **Playback** on a few weeks of real data, and check the drawings against your own reading of the chart.

## Limitations

- **Mechanical version of a discretionary method.** ICT traders judge bias, liquidity and displacement by eye. The bot uses fixed rules (swing strength, body %, minimum FVG size), so it takes some setups you would skip and misses some you would take. Adjust the settings during Playback until it matches your reading.
- **Decisions at candle close.** It decides when each 5m and 1H candle closes. Fills, stops and targets work intrabar as normal NinjaTrader orders.
- **No news filter yet.** It will trade through CPI or FOMC if a setup appears. Turn the bot off around big news, or ask for a news blackout feature.
- **Partial fills.** With more than 1 contract, an entry that only partly fills is managed as a trade with the filled quantity.
- **Prop firm rules.** The 16:50 ET flatten covers the usual "flat before the close" rule. Daily loss limits, trailing drawdown and consistency rules are not tracked (only the optional daily loss limit $).

## Files

| File | What it does |
|---|---|
| `Strategies/IctSessionSweep.cs` | The NinjaTrader strategy: settings, orders, drawings, status panel, drag-to-modify |
| `Strategies/IctSessionSweepEngine.cs` | The setup logic (bias, liquidity, sweep, MSS, FVG/breaker, stop/target). It has no NinjaTrader code, so it can be tested on its own. |
| `dist/IctSessionSweep.cs` | **The complete bot in one file**: both files above combined. This is the one to install. |
| `dist/IctSessionSweep_NT8.zip` | The single file packaged for **Tools → Import** |
