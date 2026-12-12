# ICT Intraday Strategy: 4H Bias → Liquidity Sweep → MSS → FVG Entry

**Instruments:** XAUUSD (spot gold), MGC (Micro Gold futures)
**Direction:** both BUY and SELL
**Entry sessions:** Asia and New York
**Code:**
- [`ict_sweep_mss_fvg_strategy.pine`](ict_sweep_mss_fvg_strategy.pine): TradingView (Pine Script v5 strategy)
- [`ICT_Sweep_MSS_FVG_EA.mq5`](ICT_Sweep_MSS_FVG_EA.mq5): MetaTrader 5 Expert Advisor (same rules)
- [`ict_fvg_orderblock_indicator.pine`](ict_fvg_orderblock_indicator.pine) / [`ICT_FVG_OrderBlock_Indicator.mq5`](ICT_FVG_OrderBlock_Indicator.mq5): Sweep · MSS · FVG · order block marker indicator (TradingView / MT5) ([indicator guide](INDICATOR_README.md))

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
| **Strict (default):** candle 2 closes **up** and **above** candle 1's high | **Strict (default):** candle 2 closes **down** and **below** candle 1's low |

![Correct FVG marking](docs/fvg_rule.png)

- **Strict FVG** (on by default): candle 2 must be the **displacement candle** that created the gap. A gap whose middle candle closed the wrong way, or didn't close beyond candle 1, is not counted. Turn *Strict FVG* off to accept any 3-candle gap.

- The FVG's first 15m candle must be the 15m candle that contains the sweep, or a later one. This means the gap belongs to the move that starts at the sweep.
- After the MSS, the FVG has up to 2 more 15m candles to form. If it doesn't, the setup is cancelled.
- If price has already traded back to the FVG midpoint before the order can be placed, the FVG is treated as stale and the setup is skipped.

### Step 5: 15m order block, order and risk
| | BUY | SELL |
|---|---|---|
| **Entry** | Buy limit at `(15m FVG top + bottom) / 2` | Sell limit at `(15m FVG top + bottom) / 2` |
| **Order block (15m)** | The 15m candle **below the FVG** (the FVG's first candle) | The 15m candle **above the FVG** (the FVG's first candle) |
| **SL** | 15m order-block **low** (minus an optional buffer) | 15m order-block **high** (plus an optional buffer) |
| **Risk** | `entry − SL` | `SL − entry` |
| **TP** | `entry + 1.5 × risk` | `entry − 1.5 × risk` |

- **Order block = the candle below the FVG (buy) / above the FVG (sell).** An FVG is made of 3 candles. For a buy, candle 1 sits **under** the gap. That candle is the order block, and the stop goes at its **low**. For a sell, candle 1 sits **above** the gap, and the stop goes at its **high**.
- If that candle can't be found, the stop goes at the sweep low (buys) or sweep high (sells).
- This gives a tighter stop than an order block further back at the sweep, so fewer setups are skipped by the 13.0 limit.
- **Order block rule** has two other choices:
  - *Swing origin (ICT)*: the last down-close (buy) / up-close (sell) 15m candle at the sweep low / high, where the move started. If that candle closed the other way (for example a hammer), the opposite candle just before it is used, stretched to the sweep. The stop is wider.
  - *Last opposite candle before FVG*: the nearest down-close (buy) / up-close (sell) 15m candle at or before the FVG's first candle, not older than the sweep candle.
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

## 3. Trade structure

![ICT trade structure: buy and sell setups](docs/trade_structure.png)

### Sequence
```
4H BIAS ──► LIQUIDITY ──► SWEEP ──► MSS ──► 15m FVG ──► RETRACE ──► ENTRY ──► SL / TP
(close     (5m swing     (wick     (5m      (3-candle    (price      (limit    (15m OB /
 beyond     high/low)     through,  close    gap in the   comes back  at FVG    1.5R)
 4H swing)                close     beyond   move away    to the      50%)
                          back)     swing)   from sweep)  50% level)
```

### BUY setup (4H bias bullish)
```
price
  ^                                                  [8] TP = entry + 1.5 x risk
  |  ...........................................................................
  |                                                /
  |   [4] MSS level = swing high                  /   <- [4] MSS: 5m candle CLOSES above
  |  - - - - - - - - o - - - - - - - - - - - - - / - - - - - - - - - - - -
  |                 / \                         /
  |                /   \           +--------------------+
  |       o       /     \          |   15m FVG  top      |   [5] bullish FVG
  |      / \     /       \         | - - - - 50% - - - - |   <- [6] BUY LIMIT (entry)
  |     /   \   /         \        |   15m FVG  bottom   |
  |    /     \ /           \       +--------------------+
  |  - - - - -o- - - - - - -\- - - /- - - - - - - - - - -   [2] swing low = sell-side liquidity
  |                          \ # /
  |  [7] SL ..................\#/........................   SL = 15m order-block low (<= 13.0 below entry)
  |                            v
  |                           [3] SWEEP: wick below the swing low, close back above
  +--------------------------------------------------------------------------> time
      # = order block (option "Swing origin"). Default rule: the 15m candle just below the FVG; SL = its low
```

### SELL setup (4H bias bearish)
```
price
  ^                           [3] SWEEP: wick above the swing high, close back below
  |                            ^
  |  [7] SL ................../#\........................   SL = 15m order-block high (<= 13.0 above entry)
  |                          / # \
  |  - - - - -o- - - - - - -/- - - \- - - - - - - - - - -   [2] swing high = buy-side liquidity
  |    \     / \           /       +--------------------+
  |     \   /   \         /        |   15m FVG  top      |
  |      \ /     \       /         | - - - - 50% - - - - |   <- [6] SELL LIMIT (entry)
  |       o       \     /          |   15m FVG  bottom   |   [5] bearish FVG
  |                \   /           +--------------------+
  |                 \ /                         \
  |  - - - - - - - - o - - - - - - - - - - - - - \ - - - - - - - - - - - -
  |   [4] MSS level = swing low                   \   <- [4] MSS: 5m candle CLOSES below
  |                                                \
  |  ...........................................................................
  |                                                  [8] TP = entry - 1.5 x risk
  +--------------------------------------------------------------------------> time
      # = order block (option "Swing origin"). Default rule: the 15m candle just above the FVG; SL = its high
```

### Worked example: price ladder (XAUUSD)
```
BUY                                         SELL
TP     2659.80  (+9.60 = 1.5R)              SL     2675.90  (15m OB high)
FVG    2652.40  top                          FVG    2671.60  top
ENTRY  2650.20  (FVG 50%)                    ENTRY  2669.40  (FVG 50%)
FVG    2648.00  bottom                       FVG    2667.20  bottom
SL     2643.80  (15m OB low)                 TP     2659.65  (-9.75 = 1.5R)

risk = 2650.20 - 2643.80 = 6.40  <= 13 OK   risk = 2675.90 - 2669.40 = 6.50  <= 13 OK
TP   = 2650.20 + 1.5 x 6.40 = 2659.80       TP   = 2669.40 - 1.5 x 6.50 = 2659.65

SKIP example: entry 2650.20, OB low 2635.00 -> risk 15.20 > 13.0 -> no trade
```

### Trade plan template (fill in before placing the order)
```
Date / session      : ____________   (Asia 20:00-00:00 / NY 07:00-11:00, NY time)
Trade # today       : __ / 2
Instrument          : XAUUSD / MGC
4H bias             : BULLISH / BEARISH   (4H close beyond swing at ______)
Liquidity swept     : swing LOW / HIGH at ______   sweep extreme ______
MSS                 : 5m close beyond ______ at time ______
15m FVG             : top ______  bottom ______  formed ______
15m order block     : candle at ______   low / high ______
ENTRY  (FVG 50%)    : ______
SL     (OB)         : ______        risk = |entry - SL| = ______  (<= 13.0 ?)  YES / NO -> skip
TP     (1.5R)       : ______
Size                : ______ lots / contracts   ($ risk ______)
Result              : TP / SL / cancelled (expired, session end, TP before fill)
Notes / screenshot  : ________________________________________________
```

## 4. Checklist for manual trading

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

## 5. Using the script in TradingView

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
| | Strict FVG | on | Candle 2 must be a displacement candle in the trade direction |
| | Order block rule | Candle below / above FVG | Or *Swing origin (ICT)*, or *Last opposite candle before FVG* |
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

## 6. Using the EA in MetaTrader 5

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

## 7. Sweep · MSS · FVG · Order Block indicator

This is a separate indicator that marks every part of the setup on the chart: **liquidity sweeps, MSS, FVGs and order blocks**. It uses the **same definitions as the strategy**, so what it draws matches what the strategy and EA look for. It's useful for trading manually, for checking the strategy's trades, or just to see the structure.

**Default view:** only the **FVGs and order blocks of the chart timeframe** are shown. The sweep and MSS marks below are **off by default**. Turn on *Mark liquidity sweeps* and *Mark market structure shifts (MSS)* to see them.

### Liquidity sweep + MSS (chart timeframe)
| Mark | Definition | Drawn as |
|---|---|---|
| **SSL sweep** (buy side) | Price trades below the last swing low, and the candle closes back above it | Gold dashed line from the swing low to the sweep candle, with an "SSL sweep" label under the candle |
| **BSL sweep** (sell side) | Price trades above the last swing high, and the candle closes back below it | Gold dashed line from the swing high to the sweep candle, with a "BSL sweep" label above the candle |
| **MSS ▲** (bullish) | Within 30 bars of an SSL sweep, a candle closes above the swing high that started the move down into the sweep | Solid green line from that swing high to the break candle |
| **MSS ▼** (bearish) | Within 30 bars of a BSL sweep, a candle closes below the swing low that started the move up into the sweep | Solid red line from that swing low to the break candle |
| Swing points (optional) | Pivots with 3 bars on each side: the resting liquidity | Small grey triangles |

- Each swing level can only be swept once. An MSS is only marked after a sweep, so a plain break of structure with no sweep before it isn't labelled as an MSS.
- Optional **"Only mark in the HTF bias direction"**: with this on, it marks only SSL sweeps and bullish MSS while the 4H bias is bullish, and only BSL sweeps and bearish MSS while it's bearish. This is the same filter the strategy uses. It's **off by default**, so you see both sides.

### FVG + order block (chart timeframe by default)

![How the indicator marks FVGs and order blocks](docs/ob_fvg_marking.png)

| Zone | Definition | Box | Removed / greyed out when |
|---|---|---|---|
| Bullish FVG (green) | `low[candle 3] > high[candle 1]`, and (strict, default) candle 2 closes up, above candle 1's high | high of candle 1 → low of candle 3, with a dashed **50% line** (the entry level) | Price fills the gap (default). Can be set to "touches 50%" or "touches zone" |
| Bearish FVG (red) | `high[candle 3] < low[candle 1]`, and (strict, default) candle 2 closes down, below candle 1's low | high of candle 3 → low of candle 1, with a dashed 50% line | Same as above |
| Bullish OB (blue) | The candle **below** the bullish FVG (FVG candle 1) | Candle high → low | A candle **closes** below the OB (default), or wicks below it |
| Bearish OB (orange) | The candle **above** the bearish FVG (FVG candle 1) | Candle high → low | A candle **closes** above the OB (default), or wicks above it |

- **Order block rule: Candle below / above FVG** (default). Every FVG gets its own OB: the candle directly under a bullish FVG, or directly over a bearish FVG. The first FVG of a leg has `OB ▲ first`, the last one has `OB ▲ last`.
- *Swing origin (ICT)*: one OB per swing leg, at the swing low / high where the move started. The first and last FVG of the leg share it. If the swing candle is more than *OB search* candles before the FVG, the indicator falls back to the last opposite candle for that FVG.
- *Last opposite candle before FVG*: one OB for each FVG, the nearest opposite candle before it.

- **FVG / OB from the chart timeframe only** (on by default). You only see the FVGs and OBs of the timeframe you have open: a 5m chart shows 5m zones, a 15m chart shows 15m zones, a 1H chart shows 1H zones, and so on. Switching the chart timeframe redraws the zones for the new timeframe.
- To see one fixed timeframe's zones on every chart (for example 15m zones on a 5m chart, as the strategy uses for entries), turn the option off and set *Fixed zone timeframe*. A fixed timeframe only uses completed candles, so the zones don't change after the fact.
- Active zones extend to the right until price mitigates them. By default it keeps the latest 8 zones of each type. Turn on *Keep mitigated zones* to see old zones in grey.

### Only the first and last FVG + OB of each swing leg (default)
After every swing, the indicator shows only the **first FVG** of the move away from it and the **last (most recent) FVG** of that move, each with its order block. FVGs in between are hidden. When a newer FVG forms in the same move, it becomes the new "last" and the previous "last" is removed. Each zone is tagged with its timeframe, for example `15m FVG ▲ first`, `15m OB ▲ first`, `15m FVG ▲ last`, `15m OB ▲ last`.

| Side | The move (leg) starts at | Count restarts when |
|---|---|---|
| Bullish FVG / OB | The **swing low**: the lowest low since the last confirmed swing high (zone timeframe) | A new swing high is confirmed (the next leg starts at the low after it), or price makes a lower low |
| Bearish FVG / OB | The **swing high**: the highest high since the last confirmed swing low (zone timeframe) | A new swing low is confirmed, or price makes a higher high |

- Swings are measured on the zone timeframe (the chart timeframe by default), with 3 candles on each side by default (*Leg swing strength*).
- A bullish FVG counts toward the leg only if its first candle is at or after the swing low. For bearish FVGs, the first candle must be at or after the swing high.
- Set *FVGs + OBs shown per swing leg* to **First N** to show the first N FVGs of each leg instead (N = 2 by default), or to **All** to see every FVG.
- Rare edge case: a swing is only confirmed 3 candles later. If price turns and forms FVGs within those 3 candles, those first FVGs can be missed. The count is still correct for the FVGs that form after the swing is confirmed.
- The strategy and EA don't use this filter. They trade the FVG that forms after the sweep and MSS.

### Extended lines (FVG + OB levels)
Every FVG and OB on the chart gets horizontal **level lines that run to the right**, so you can see where the zone's levels are as price comes back to them.

| Zone | Lines | Price label on the right |
|---|---|---|
| FVG | Top and bottom of the gap. The dashed 50% entry line is already shown | Top, bottom and 50% |
| OB | High, low and the **50% line (mean threshold)** | High, low and 50% |

- **Lines run "Until mitigated"** (default): the lines are removed together with the zone. If *Keep mitigated zones* is on, the lines stop where the zone was used up instead.
- **"Keep after mitigation"**: when a zone is used up, its lines stay on the chart as **grey dotted support/resistance levels**. The most recent 20 lines are kept, and you can change that number.
- **Extend lines until** sets how far right the lines run:

  | Option | Lines stop at |
  |---|---|
  | **Mitigation** (default) | The right edge of the chart until the zone is used up, as described above |
  | **End of day** | The close of the trading day in which the zone formed. A zone from the Asia session stops at that day's close |
  | **End of week** | The close of the trading week in which the zone formed |

  With *End of day* or *End of week*, the lines are drawn to that fixed time even while the zone is still live. A zone that is mitigated earlier still stops where it was used up, unless *Keep after mitigation* is on. In that case its grey dotted lines run to the end of the day or week.
- **Zone boxes also stop at end of day / week** (on by default): the FVG/OB boxes end at the same time as the lines. Turn it off to keep the boxes running to the right edge while only the lines stop.
- The day and week follow the symbol's trading session. TradingView uses the symbol's daily and weekly close, and MT5 uses your broker's D1 and W1 candles (broker server time).
- You can set the line style (solid, dashed or dotted) and width, and turn the price labels and the OB 50% line on or off.
- TradingView: to keep drawings within TradingView's limits, the indicator keeps the latest 40 sweep/MSS marks (adjustable in *Display*).

### Reading a setup with the indicator
1. **SSL sweep** label appears.
2. **MSS ▲** line appears.
3. A green **15m FVG** box appears in the move up, with a blue **15m OB** at or below where the move started.
4. Wait for price to come back to the dashed **50% line** to enter. The stop goes at the OB low, and the target is 1.5R.

Sells are the mirror image: BSL sweep, then MSS ▼, then a red FVG with an orange OB.

### Installing it
- **TradingView:** Pine Editor → paste `ict_fvg_orderblock_indicator.pine` → *Add to chart*. Alerts are available for:
  - a sell-side or buy-side sweep
  - a bullish or bearish MSS
  - a new bullish or bearish FVG
  - a new bullish or bearish OB
  - price tapping a bullish or bearish FVG's 50% line
- **MT5:** copy `ICT_FVG_OrderBlock_Indicator.mq5` into `MQL5/Indicators/`, compile it in MetaEditor, then drag it onto the chart. It can show popup and push alerts for new sweeps, MSS, FVGs and OBs. The colours are light so they work on white and dark charts. Change them in the inputs if you like.
- The indicator **doesn't** check the session, the 13.0 stop limit or the daily trade limit. The strategy and EA apply those rules.

## 8. Notes and limits

- **Backtest accuracy:** the stop, target and limit fill all happen inside one bar, and TradingView can only estimate the price path within a bar. Turn on *Bar Magnifier* (Strategy settings → Properties, paid plans) or test on a 1m chart for more realistic results.
- **Spread and commission:** these are 0 by default. Set them under Properties, for example a 0.20–0.30 spread on XAUUSD, or $0.50–$1.00 commission per side on MGC.
- **Sessions:** times are New York time, so the script handles daylight saving time automatically. If you want the ICT Asian *range* (19:00–00:00) or the NY *open* (08:30–11:00) instead, change the session inputs.
- **Trading day:** the 2-trades-per-day limit resets at the symbol's daily bar. For MGC that is 18:00 NY. For most XAUUSD CFD feeds it is 17:00 NY. This means an Asia session trade counts toward the *next* calendar day, which matches how the gold trading day works.
- This is a rule-based model for research and education. Backtest and forward-test it on demo before trading real money.
