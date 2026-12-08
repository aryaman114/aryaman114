# ICT Intraday Strategy: 4H Bias → Liquidity Sweep → MSS → FVG Entry

**Instruments:** XAUUSD (spot gold), MGC (Micro Gold futures)
**Direction:** both BUY and SELL
**Entry sessions:** Asia and New York
**Code:**
- [`ict_sweep_mss_fvg_strategy.pine`](ict_sweep_mss_fvg_strategy.pine): TradingView (Pine Script v5 strategy)
- [`ICT_Sweep_MSS_FVG_EA.mq5`](ICT_Sweep_MSS_FVG_EA.mq5): MetaTrader 5 Expert Advisor (same rules)

---

## 1. Rules at a glance

| Rule | Value |
|---|---|
| Higher timeframe (bias) | 4H market structure |
| Setup timeframe (sweep + MSS) | Chart timeframe: 1m–5m (defaults tuned for 5m) |
| Entry timeframe (FVG + order block) | **15m** |
| Setup | LTF liquidity sweep → market structure shift (MSS) → **15m** fair value gap (FVG) |
| Entry | Limit order at the **15m FVG midpoint** (50%, "consequent encroachment") |
| Stop loss | **15m order-block low** (buy) / **15m order-block high** (sell) |
| Take profit | **1.5 R** |
| Max stop distance | **13.0 price units** (130 pips on XAUUSD, 13 points on MGC). If the stop is wider, the setup is skipped. |
| Max trades | **2 per day** |
| Entry windows | Asia **20:00–00:00** and New York **07:00–11:00** (New York time, editable) |

---

## 2. Step by step

### Step 1: 4H bias (higher-timeframe confirmation)
- 4H swing highs and lows are pivots with 3 bars on each side.
- **Bullish bias:** a 4H candle **closes above** the last 4H swing high (break of structure up).
- **Bearish bias:** a 4H candle **closes below** the last 4H swing low (break of structure down).
- The bias holds until structure breaks the other way.
- The script only reads **completed** 4H candles, so the bias does not repaint.
- Bullish bias → only BUY setups. Bearish bias → only SELL setups.

### Step 2: Liquidity sweep (lower timeframe)
| BUY | SELL |
|---|---|
| Price trades **below the last LTF swing low** (sell-side liquidity taken) | Price trades **above the last LTF swing high** (buy-side liquidity taken) |
| By default the sweep candle must **close back above** the swept low | By default the sweep candle must **close back below** the swept high |

Each swing level can be used for only one sweep.

### Step 3: Market structure shift (MSS)
| BUY | SELL |
|---|---|
| A candle **closes above** the swing high that started the move down into the sweep | A candle **closes below** the swing low that started the move up into the sweep |

- The MSS must come within 30 bars of the sweep. If it doesn't, the setup is cancelled.
- By default the MSS candle must also close inside an entry session.

### Step 4: 15m fair value gap (FVG) from the displacement
The FVG is found on the **15-minute** chart. Only completed 15m candles are used.

| BUY (bullish FVG) | SELL (bearish FVG) |
|---|---|
| `low[15m candle 3] > high[15m candle 1]` | `high[15m candle 3] < low[15m candle 1]` |

- The FVG's first 15m candle must be the 15m candle that contains the sweep, or a later one. This means the gap belongs to the move that starts at the sweep.
- After the MSS, the FVG has up to 2 more 15m candles to form. If it doesn't, the setup is cancelled.
- If price has already traded back to the FVG midpoint before the order can be placed, the FVG is treated as stale and the setup is skipped.

### Step 5: 15m order block, order and risk
| | BUY | SELL |
|---|---|---|
| **Entry** | Buy limit at `(15m FVG top + bottom) / 2` | Sell limit at `(15m FVG top + bottom) / 2` |
| **Order block (15m)** | Last **down-close** 15m candle at or before the FVG's first candle | Last **up-close** 15m candle at or before the FVG's first candle |
| **SL** | 15m order-block **low** (minus an optional buffer) | 15m order-block **high** (plus an optional buffer) |
| **Risk** | `entry − SL` | `SL − entry` |
| **TP** | `entry + 1.5 × risk` | `entry − 1.5 × risk` |

- The order block must not be older than the 15m candle that swept liquidity. If no suitable 15m candle exists, the stop goes at the sweep low (buys) or sweep high (sells).
- **If risk > 13.0, the setup is skipped.** The chart shows a grey "Skip" label. A 15m order block usually gives a wider stop than a 5m one, so expect more skips.
- The order is placed only if all of these are true: you are in an entry session, no position is open, no other order is working, and fewer than 2 trades have been taken today.
- To go back to taking the FVG and order block from the chart timeframe, set **FVG + order block timeframe** to the chart timeframe.

### Step 6: Cancelling an unfilled order
An unfilled limit order is cancelled when any of these happens:
- 24 bars pass without a fill.
- The entry session ends.
- Price reaches the take-profit level before it retraces to the entry.
- The daily trade limit is reached.

### Step 7: Trade management
- After the fill, the trade exits only at SL or TP.
- At 16:45–18:00 New York time, any open trade is closed and any working order is cancelled. This keeps the strategy intraday and avoids holding through the daily gold close at 17:00. You can turn this off.

---

## 3. Checklist for manual trading

```
BUY                                          SELL
[ ] 4H bias bullish (close above 4H swing high)   [ ] 4H bias bearish (close below 4H swing low)
[ ] Asia or NY session                            [ ] Asia or NY session
[ ] Sweep of LTF swing low                        [ ] Sweep of LTF swing high
[ ] Candle closes above the swing high (MSS)      [ ] Candle closes below the swing low (MSS)
[ ] Bullish 15m FVG in the up-move               [ ] Bearish 15m FVG in the down-move
[ ] Buy limit at 15m FVG 50%                      [ ] Sell limit at 15m FVG 50%
[ ] SL = 15m order-block low, ≤ 13.0 away         [ ] SL = 15m order-block high, ≤ 13.0 away
[ ] TP = 1.5 R                                    [ ] TP = 1.5 R
[ ] Fewer than 2 trades today                     [ ] Fewer than 2 trades today
```

---

## 4. Using the script in TradingView

1. Open TradingView → **Pine Editor** → paste in `ict_sweep_mss_fvg_strategy.pine` → **Save** → **Add to chart**.
2. Chart symbol: `OANDA:XAUUSD`, `FOREXCOM:XAUUSD` or `COMEX:MGC1!`. Timeframe: **5m** (1m and 3m also work).
3. Results are in the **Strategy Tester** tab.
4. **Alerts:** create an alert on the strategy and choose *"alert() function calls only"*. Each new order sends a message like
   `ICT BUY LIMIT XAUUSD entry 2650.35 SL 2642.10 TP 2662.73`.

### Settings

| Group | Setting | Default | Notes |
|---|---|---|---|
| HTF bias | HTF timeframe | 240 (4H) | |
| | HTF swing strength | 3 | Bars on each side of a 4H pivot |
| | Trade only with HTF bias | on | Turn off to take both directions |
| LTF setup | LTF swing strength | 3 | Lower = more swings and setups; higher = fewer, cleaner ones |
| | Sweep must close back inside | on | Strict ICT-style sweep |
| | Max bars sweep → MSS | 30 | Chart bars |
| Entry zone | FVG + order block timeframe | 15 (15m) | Set to the chart timeframe to use chart-timeframe FVGs |
| | Entry-TF candles after MSS for FVG | 2 | |
| | Min FVG size | 0 | Raise this to ignore tiny gaps (for example 0.5) |
| | Order block search | 20 | 15m candles to look back from the FVG |
| | Cancel unfilled order after | 24 bars | Chart bars: 2 hours on a 5m chart |
| Risk | Risk : Reward | 1.5 | |
| | Max SL distance | 13.0 | 130 pips XAUUSD / 13 points MGC |
| | SL buffer | 0 | Extra room beyond the order block |
| | Max trades per day | 2 | Counted per trading day of the symbol |
| | Position sizing | Fixed quantity | Or risk % of equity |
| Sessions | Asia | 20:00–00:00 NY | ICT Asian session |
| | New York | 07:00–11:00 NY | NY AM session |
| | Force flat | 16:45–18:00 NY | |

## 5. Using the EA in MetaTrader 5

1. Copy `ICT_Sweep_MSS_FVG_EA.mq5` into `MQL5/Experts/` (in MT5: **File → Open Data Folder**).
2. Open it in **MetaEditor** and press **Compile** (F7). It should compile with 0 errors.
3. Open an **M5** chart of `XAUUSD` (or your broker's MGC symbol), drag the EA onto the chart, and turn on **Algo Trading**.
4. **Set the time zone first.** Sessions are in New York time, but MT5 runs on your broker's server time. When the EA starts, the Experts log prints `Server time ... = NY time ...`. Check that the NY time is correct.
   - Most gold brokers (IC Markets, Pepperstone, FTMO and others) run New York time + 7 hours all year. The defaults (`Server time = New York + N hours`, N = 7) handle this.
   - If your broker uses plain GMT (N = 0), choose `Server time = GMT + N hours, no DST`.
   - If your broker uses GMT+2 in winter and GMT+3 in summer on the European calendar, choose `GMT + N hours + EU summer time` with N = 2.
5. **Backtest:** use the Strategy Tester with *Every tick based on real ticks*, symbol XAUUSD, period M5.

How the EA works:
- Orders are real **Buy Limit / Sell Limit** pending orders with the SL and TP attached. Unfilled orders are deleted using the same cancel rules as the TradingView version.
- The daily trade count comes from the account's deal history for this EA's magic number. The day starts at 17:00 New York time.
- If the stop distance is too large, or price has already reached the entry, the setup is skipped and logged in the **Experts** tab.
- Sizing is either fixed lots or risk % of equity. Risk % uses the broker's tick value, so it works for XAUUSD and MGC.
- A new order triggers a popup alert. You can also turn on push notifications to your phone.
- The chart shows the sweep, MSS, 15m FVG, entry, SL and TP, plus a status panel: 4H bias, session, trades today and the state of each setup.

### What 13.0 of stop distance costs
| Instrument | Value of 1.0 move | Max risk per unit at 13.0 |
|---|---|---|
| MGC (10 oz) | $10 per contract | **$130 per contract** |
| XAUUSD (1 standard lot = 100 oz) | $100 per lot | **$1,300 per lot** (0.01 lot = $13) |

---

## 6. Notes and limits

- **Backtest accuracy:** the stop, target and limit fill all happen inside one bar, and TradingView can only estimate the price path within a bar. Turn on *Bar Magnifier* (Strategy settings → Properties, paid plans) or test on a 1m chart for more realistic results.
- **Spread and commission:** these are 0 by default. Set them under Properties, for example a 0.20–0.30 spread on XAUUSD, or $0.50–$1.00 commission per side on MGC.
- **Sessions:** times are New York time, so the script handles daylight saving time automatically. If you want the ICT Asian *range* (19:00–00:00) or the NY *open* (08:30–11:00) instead, change the session inputs.
- **Trading day:** the 2-trades-per-day limit resets at the symbol's daily bar. For MGC that is 18:00 NY. For most XAUUSD CFD feeds it is 17:00 NY. This means an Asia session trade counts toward the *next* calendar day, which matches how the gold trading day works.
- This is a rule-based model for research and education. Backtest and forward-test it on demo before trading real money.
