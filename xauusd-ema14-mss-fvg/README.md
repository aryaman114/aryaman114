# XAUUSD 5m — EMA14 + MSS + FVG-midpoint strategy

An algorithmic trading strategy for **XAUUSD (Gold)**, provided in two matching versions:

| File | Platform | Use it for |
|---|---|---|
| `mt5/XAUUSD_EMA14_MSS_FVG.mq5` | MetaTrader 5 Expert Advisor | Automated live / demo trading and the MT5 Strategy Tester |
| `tradingview/XAUUSD_EMA14_MSS_FVG.pine` | TradingView Pine Script v6 strategy | Visual backtesting and checking setups on the chart |

Both follow the same rules. Buy and sell are **exact mirror images**.

---

## Rules

All logic runs on the **5-minute** timeframe, on **closed candles only**.

### Buy

1. **Session**: the setup candle must be inside the **Asia** session (default 19:00–04:00 New York time) or the **New York** session (default 08:00–17:00 New York time).
2. **Trend filter**: the setup candle closes **above EMA 14**.
3. **MSS (Market Structure Shift)**: a candle **closes above the last swing high**.
   - Swing high = a high with `N` lower highs on each side (default `N = 3`).
   - With *Require shift* on (default), the broken swing high must be a **lower high** (below the swing high before it), so structure really shifts from bearish to bullish.
4. **MSS leg**: runs from the lowest low between that swing high and the MSS candle, up to the MSS candle.
5. **FVG**: a bullish Fair Value Gap inside that leg (candle 3's low is above candle 1's high).
   - The most recent FVG is used by default (option: the largest).
   - Skipped if price has already traded back to its midpoint.
6. **Entry**: a **buy limit at the FVG midpoint** = (FVG low + FVG high) / 2.
7. **Stop loss**: below the **order block low**, plus a buffer.
   - The bullish order block is the **last bearish candle** (close < open) before the up-move that created the FVG.
   - The search starts at the FVG's first candle and goes back up to 5 candles past the leg low.
   - If no order block is found, or its low is not below the entry, the stop falls back to the MSS leg low.
   - Other options: below the MSS leg low, or below the FVG low.
8. **Exit (target)**: hold until
   - **Candle A**: its body crosses EMA 14 and closes **below** it, then
   - **Candle B** (the next candle): closes with its **whole body below** EMA 14.

   The trade closes at the open of the following candle. This EMA 14 cross is the **only target**: there is no fixed take profit.
9. **Break even**: once the trade is **1R in profit**, the stop loss moves to the entry price.
   - 1R = the distance from entry to the original stop loss.
   - Example: entry 2650.00, stop 2645.00 (R = $5). When price reaches 2655.00, the stop moves to 2650.00.
10. **Trailing stop** (after break even): each time a new 5-minute **swing low** forms after entry, the stop moves just under it (swing low − buffer).
    - It only ever moves up, never down.
    - Uses the same swing definition as the MSS (3 candles each side by default).
    - The trade then exits on whichever comes first: the trailing stop or the EMA 14 2-candle exit.

### Sell (mirror image)

1. Setup candle is inside the Asia or New York session.
2. The setup candle closes **below EMA 14**.
3. **MSS**: a candle **closes below the last swing low**. With *Require shift* on, the broken swing low must be a **higher low**.
4. **MSS leg**: from the highest high between that swing low and the MSS candle, down to the MSS candle.
5. **FVG**: a bearish gap inside that leg (candle 3's high is below candle 1's low).
6. **Entry**: a **sell limit at the FVG midpoint**.
7. **Stop loss**: above the **order block high**, plus a buffer.
   - The bearish order block is the **last bullish candle** (close > open) before the down-move that created the FVG.
   - Same fallback to the MSS leg high.
8. **Exit**: one candle's body crosses EMA 14 and closes **above** it, then the next candle closes with its **whole body above** EMA 14.
9. **Break even**: once price has moved 1R down from entry, the stop loss moves to the entry price.
10. **Trailing stop** (after break even): the stop moves just above each new 5-minute **swing high** that forms after entry, and only ever moves down.

### Order handling

- One trade at a time.
- **Max 2 trades per trading day** (0 = no limit).
  - A trade counts when its order fills. Orders that expire or get cancelled don't count.
  - The trading day starts at **17:00 New York time**, so one day = that evening's Asia session + the next New York session.
  - Once the limit is hit, no new orders are placed until the next trading day. An open trade is still managed normally.
- **Max daily loss: 2%** of the balance at the start of the trading day (or a fixed amount; 0 = off).
  - Daily P&L = closed trades since the day started (including commission and swap) + floating P&L on the open trade.
  - When the loss reaches the limit, the open trade is closed, the pending order is cancelled, and no new trades are placed until the next trading day (17:00 New York time).
  - MT5 checks on every tick while a trade is open. TradingView checks on candle close and greys out the locked candles.
- If the order is not filled within `12` bars (1 hour, adjustable), it is cancelled.
- A pending order is also cancelled if the EMA 14 exit pattern appears before it fills, because the trend filter no longer holds.
- A newer setup replaces an older unfilled order.
- Optional: close everything when price is outside both sessions.

---

## Settings

| Setting | Default | Notes |
|---|---|---|
| EMA period | 14 | |
| Swing pivot strength | 3 | Bars on each side of a swing high or low |
| Require shift | on | Turn off to treat any close beyond the last swing as an MSS |
| Max leg bars | 60 | How far back the MSS leg is searched |
| FVG to use | Latest | `Latest` or `Largest` |
| Min FVG size | 0 | MT5: points. TradingView: price |
| Order expiry | 12 bars | |
| Stop loss mode | Order block | or MSS leg extreme, or FVG far edge |
| Order block lookback | 5 bars | How far past the leg low/high to search for the order block |
| SL buffer | 50 points / 0.5 | Gold with 2 digits: 50 points = $0.50 |
| Position sizing | Risk 1% | or fixed lots/qty |
| Asia session (NY time) | 19:00–04:00 | Can be switched off |
| New York session (NY time) | 08:00–17:00 | Can be switched off |
| Max spread (MT5) | 60 points | New orders are skipped above this |
| Break even | on, at 1R | Profit needed before the stop moves to entry |
| Max trades per day | 2 | 0 = no limit |
| Day reset (NY time) | 17:00 | When the daily trade count and daily loss reset |
| Max daily loss | 2% | % of balance at day start. A fixed money amount can be set instead. 0 = off |
| Trailing stop | on | Swing-structure trail, starts only after break even |
| Trail buffer | 50 points / 0.5 | Distance beyond the swing low / high |
| Break-even offset | 0 | Lock in a little profit beyond entry (MT5: points, TradingView: price). Spread and commission mean an exact-entry stop can still close at a small loss |

---

## Installing

### MetaTrader 5

1. In MT5, open **File → Open Data Folder → MQL5 → Experts**, and copy `XAUUSD_EMA14_MSS_FVG.mq5` there.
2. Open it in MetaEditor and press **Compile** (F7).
3. Drag the EA onto an **XAUUSD** chart (any timeframe; it always reads M5 data) and enable **Algo Trading**.
4. **Set `Server time minus New York time` correctly for your broker.** Session times are entered in New York time, and the EA converts them using this value.
   - Most brokers run on GMT+2 in winter and GMT+3 in summer, so the server is **7 hours ahead of New York all year**. The default is `7`.
   - To check: compare your MT5 Market Watch clock with the current New York time.
5. Backtest first in the **Strategy Tester** (*Every tick based on real ticks*), then run it on a demo account.

### TradingView

1. Open an XAUUSD chart on the **5-minute** timeframe (e.g. `OANDA:XAUUSD`).
2. Open **Pine Editor**, paste the `.pine` file, and click **Add to chart**.
3. Results appear in **Strategy Tester**. The chart shows:
   - **MSS triangles**
   - **FVG boxes** with the limit price
   - **Order block boxes** (OB, green = buy, pink = sell) where the stop loss is placed
   - **Session shading**: purple = Asia, blue = New York

---

## Notes and assumptions

- **Daily loss counts this strategy only**: in MT5 it counts this EA's trades on this symbol (by magic number), not other EAs or manual trades on the account. If you need an account-wide limit (e.g. prop-firm rules), keep the broker's own limit as the final safety net.
- **Trailing needs break even**: the trail starts only once the stop is at entry. If you switch break even off, the trailing stop never starts.
- **Trailing confirmation lag**: a swing low is only confirmed 3 candles after it forms (the swing strength setting), so the trail updates a few candles behind price.
- **Break-even timing**:
  - **MT5**: checked on every tick, so the stop moves as soon as price reaches 1R.
  - **TradingView**: checked when the candle closes, so the stop moves from the next candle. A candle that touches 1R and then reverses to the stop in the same candle can show a full loss on TradingView, where MT5 would have closed at break even.

These points weren't covered by the original rules, so they were set as follows. Change them in the settings if your view differs.

- **Order block**: defined as the last opposite-colour candle before the displacement candle (the middle candle of the FVG).
- **"Body crossing"**: candle A must open on one side of EMA 14 and close on the other, or gap across it from the previous close.
- **"Next candle close with body"**: candle B's whole body (open and close) must be beyond EMA 14.
- **Session filter**: applies to entries only. Open trades are managed by the exit rule unless *close outside sessions* is on.
- **Not tested here**: neither file was compiled or run in this environment.
  - **MT5**: compile in MetaEditor.
  - **TradingView**: add it to a chart.
  - In either case, check the logs for errors before using real money.
- **Forward-test before going live**: always test on a demo account first. Past results do not guarantee future performance.
