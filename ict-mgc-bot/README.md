# ICT MGC Session Bot

An automated ICT market-structure strategy for **MGC (Micro Gold futures)** on prop-firm accounts.
It works long and short, and takes **at most 2 trades a day: one in the Asia session and one in the New York session**.

| File | Platform | Purpose |
|---|---|---|
| `ninjatrader/IctMgcSessionBot.cs` | NinjaTrader 8 | Full automation for prop accounts (Apex, Topstep and others on Rithmic, Tradovate or CQG). Draws everything. **Drag the entry, stop or target line and the live order moves with it.** |
| `tradingview/ict_mgc_session_bot.pine` | TradingView (Pine v6) | Same rules for visual backtesting, plus JSON webhook alerts for bridges like TradersPost, PickMyTrade or CrossTrade. |

> **Risk warning.** This is a tool, not a promise of profit. Run it on Sim or Playback for at least 2 to 4 weeks before
> using a funded or evaluation account. Check that your prop firm allows automated strategies.

---

## The setup (both directions)

| Step | Timeframe | Long (buy) | Short (sell) |
|---|---|---|---|
| 1. Bias | **1H** | The most recent 1H break of structure was a close above a swing high → **bullish** | The most recent 1H break of structure was a close below a swing low → **bearish** |
| 2. Liquidity sweep | **15m** | Price trades **below** a key low: previous day, Asia, London or previous New York session low (sell-side liquidity) | Price trades **above** a key high (buy-side liquidity) |
| 3. Reversal / MSS | 15m | A candle **closes above** the last 15m swing high | A candle **closes below** the last 15m swing low |
| 4. Entry | 15m | Limit buy at the **bullish FVG** from the displacement. If there is no FVG, at the **bullish breaker** | Limit sell at the **bearish FVG**, else the **bearish breaker** |
| 5. Stop loss | — | **15 points** or **1 point below the session low**, whichever is the smaller loss (at least 4 points) | **15 points** or **1 point above the session high**, whichever is the smaller loss (at least 4 points) |
| 6. Target | — | **+15 points** | **−15 points** |

On MGC 1 point = $10 per contract, so the maximum stop is **$150** and the target is **$150** per contract.
When the session low or high is closer than 15 points, the stop goes there and the risk is smaller.
Once a trade is **10 points in profit**, the stop moves to **breakeven** (entry + 2 ticks).

### Improvements (filters for better trades)
| Improvement | Default | What it does |
|---|---|---|
| **Key liquidity only** | on | A sweep only counts if it takes a level that matters: **PDH/PDL** (previous day high/low), the **Asia** high/low, the **London** high/low (02:00–05:00) or the **previous New York session** high/low. Any small 15m swing no longer triggers a setup. The levels are drawn as dotted magenta lines. *Liquidity to sweep* = `SwingPoints` or `Both` brings back the old behaviour. |
| **Breakeven stop** | 10 points | When the trade has moved 10 points in your favour, the stop moves to entry + 2 ticks, so a winning trade can't turn into a full loss. `0` = off. |
| **Stop buffer** | 10 ticks (1 point) | The stop sits 1 point past the session low/high instead of exactly on it, so a 1-tick wick doesn't stop you out. |
| **Minimum stop** | 4 points | If the session low/high stop would be tighter than 4 points, it is **widened** to 4. Very tight stops get hit by normal 15m noise. |
| **News filter** | 08:15–08:45 | No new entries, and any working entry order is cancelled, around the 08:30 releases (CPI, NFP, claims). It is checked on the 15m candle close time. |
| **Displacement** | MSS body ≥ 2 points, FVG ≥ 1 point | Skips weak structure breaks and tiny gaps. |

With key levels only you get **fewer trades**, but each one is a cleaner ICT setup. If the backtest shows too few trades,
set *Liquidity to sweep* to `Both`.

### Trade limits
- **Asia session**: 20:00 to 00:00 New York time. At most 1 trade.
- **New York session**: 07:00 to 10:30 New York time. At most 1 trade.
- **At most 2 trades per trading day.** The CME trading day starts at 18:00 New York time, so the Asia session
  and the New York morning that follows it count as the same day.
- Only a **filled** trade counts. If the limit order is never filled, the bot can look for another setup in the same session.
- A prop-firm **flatten window** (16:50 to 18:00 New York time by default) closes positions and cancels orders before the daily close.
- Optional daily loss limit and daily profit target in $.

### How each ICT idea is coded
- **Swing high / low**: a candle whose high (low) beats the N candles on each side. The default N is 1 on 1H and 2 on 15m.
- **Liquidity sweep**: price trades through an untouched key level (PDH/PDL, Asia, London or previous New York high/low),
  against the bias. Each level can be swept once. With *SwingPoints* or *Both*, any untouched 15m swing from the last
  24 bars (6 hours) also counts. The level and a "PDL sweep" / "Asia high sweep" style label are drawn on the chart.
- **MSS**: a 15m candle *closes* through the most recent swing within 6 bars (90 minutes) of the sweep. You can also require a
  minimum body size for displacement.
- **FVG**: a 3-candle gap in the move away from the sweep (candle 1 high < candle 3 low for a bullish gap). The default
  minimum size is 1 point. The bot uses the newest FVG that price hasn't traded back into yet.
- **Breaker block**: the last up-close candle (for longs) or down-close candle (for shorts) at the swing that price ran from
  into the sweep. The MSS has broken through it, so it flips to support (or resistance).
- **Entry level**:
  - **FVG smaller than 3 points**: the limit goes at the **first touch** of the gap. That's the top of a bullish FVG or the bottom of a bearish one.
  - **FVG of 3 points or more**: the limit goes at the **midpoint** (50%, "consequent encroachment"). You can switch this to the edge.
  - **Breaker**: the edge (first touch).
  The 3-point threshold and each level can be changed in the settings.
- **Unfilled orders** are cancelled after 6 bars (90 minutes) or when the session ends. They are also cancelled if the target is reached first.

---

## What is drawn on the chart

- Grey **session boxes** for Asia and New York, which show the session high and low used for the stop
- Dotted **1H swing high and low** lines, the levels that set the bias
- Dotted magenta **key liquidity levels** (PDH, PDL, Asia high/low, London high/low, NY high/low), extended until they are swept
- A magenta dashed line at the **swept liquidity**, with a triangle on the sweep candle
- A grey **MSS** line from the broken swing to the break candle
- A blue (bullish) or orange (bearish) **FVG or Breaker** box
- **Entry, stop and target lines** (blue entry, red stop, green target), no boxes. Labels show the prices, $ risk and $ reward, plus the reason for the stop
- Result labels (+$150 / −$xx) and grey "x reason" notes when a setup is cancelled
- A **dashboard**: 1H bias, session, trades today (x/2), day P&L and current state

### Changing things
1. **Every rule is a setting.** Sessions, stop points, target points, buffer, swing strength, FVG size, entry model,
   entry level, expiry, colors and on/off switches for drawings. In NinjaTrader, right-click the chart → Strategies → edit.
   In TradingView, open the strategy's ⚙ Settings.
2. **Drag the lines (NinjaTrader, real time).** While an order or position is live, the bot shows dashed lines for
   **ENTRY**, **STOP** and **TARGET**. Drag any of them and the bot amends the order within about 200 ms. If a drop is
   invalid, for example a stop above the price on a long, the line snaps back. Turn this off with *Drag lines to modify orders*.

---

## NinjaTrader 8: install and run

1. Copy `ninjatrader/IctMgcSessionBot.cs` into
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`
   (or NinjaScript Editor → right-click *Strategies* → *New Strategy*, paste the file's contents and save it as `IctMgcSessionBot`).
2. In the NinjaScript Editor press **F5** to compile. You should hear the success sound.
3. Open a **15-minute MGC chart** (front month, e.g. `MGC 02-27`). Use the instrument's default
   **ETH (24-hour)** trading-hours template so the Asia session is loaded, and load 10 or more days of data so the 1H bias has history.
4. Right-click → **Strategies** → add **IctMgcSessionBot**. Pick your account (start with **Sim101**). Check the settings,
   set it **Enabled**, then OK.
5. *Start behavior* is **Wait until flat**, so the bot never inherits a position from the historical backtest.

**Backtest:** Control Center → New → **Strategy Analyzer**. Use MGC, 15 minutes, 3 to 12 months.
**Forward test:** use NinjaTrader **Playback** with Market Replay data, then **Sim101** live for a few weeks.

### Prop-firm checklist
- Most firms want you **flat before 16:59 New York time**. The flatten window does this (16:50 by default).
- Daily loss limit: with 2 trades × $150 the most a 1-contract day can lose is about $300. Set
  *Daily loss limit $* below your firm's limit if you trade more contracts.
- *Contracts*: start with **1**. The risk per trade is `stop points × $10 × contracts`.
- Some firms (and some evaluation types) ban fully automated trading or certain news events. Check your rules.
- Keep the PC or VPS running with a stable connection. NinjaTrader must stay open for the bot to work.

---

## TradingView: install and alerts

1. Pine Editor → paste `tradingview/ict_mgc_session_bot.pine` → **Add to chart**.
2. Use the chart **MGC1!** (COMEX_MINI) on **15 minutes**.
3. The Strategy Tester shows the backtest. All rules and colors are in ⚙ Settings.
4. **Automation:** create an alert on the strategy with the condition *"alert() function calls only"*, then set the webhook URL
   of your bridge. The bot sends:
   - when the setup triggers: a limit order with a stop loss and take profit (bracket)
   ```json
   {"ticker":"MGC1!","action":"buy","orderType":"limit","limitPrice":2345.6,"quantity":1,
    "stopLoss":{"type":"stop","stopPrice":2333.1},"takeProfit":{"limitPrice":2357.6}}
   ```
   - when an unfilled order is cancelled: `{"ticker":"MGC1!","action":"cancel"}`
   - when the bot flattens: `{"ticker":"MGC1!","action":"exit"}`

   This JSON follows the TradersPost style. Change `orderJson()` in the script if your bridge needs a different format.
   You can't drag Pine drawings to change orders. Change orders from Settings, or use the NinjaTrader version.

---

## Settings reference (defaults)

| Group | Setting | Default |
|---|---|---|
| Sessions | Asia | 20:00 to 00:00 NY time, on |
| | New York | 07:00 to 10:30 NY time, on |
| | Prop flatten | 16:50, on |
| | Close open trade at session end | off |
| Risk | Contracts | 1 |
| | Max stop (points) | 15 |
| | Target (points) | 15 |
| | Stop buffer beyond session H/L | 10 ticks (1 point) |
| | Min stop (points, widens the stop) | 4 |
| | Breakeven after / offset | 10 points / 2 ticks |
| | Max trades per day / per session | 2 / 1 |
| | Daily loss limit / profit target $ | 0 (off) |
| Structure | 1H swing strength | 1 |
| | 15m swing strength | 2 |
| | Liquidity lookback | 24 bars (6 h) |
| | Max bars from sweep to MSS | 6 (90 min) |
| | Min MSS candle body | 2 points |
| Entry | Entry model | FVG then Breaker |
| | Small FVG threshold | 3 points (smaller FVG = enter on first touch) |
| | Entry level for larger FVG | Midpoint (CE) |
| | Entry level for breaker | Edge |
| | Min FVG size | 1 point |
| | Cancel unfilled after | 6 bars (90 min) |
| | Cancel if target hit before fill | on |
| Filters | Liquidity to sweep | KeyLevels |
| | London range | 02:00–05:00 |
| | News filter | on, 08:15–08:45 |
| | Show key liquidity levels | on |

## Notes and limitations
- ICT concepts are partly discretionary. This code is one precise, testable version of them. Change the
  swing strength, FVG size and timing windows to match how *you* read the chart, and compare the results in the backtest.
- The stop rule is `min(15 points, distance to the session low/high + 1 point buffer)`, widened to at least 4 points.
  Set *Stop buffer* and *Min stop* to 0 for the original rule: exactly the session low/high.
- In TradingView the breakeven move sends an `update_stop` alert. Your webhook bridge has to support moving the stop,
  otherwise the broker-side stop stays where it was. In NinjaTrader the stop order itself is moved.
- In NinjaTrader all times use New York time, whatever time zone your PC is set to.
