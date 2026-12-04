# ICT MMXM strategy for NinjaTrader 8

`MMXMStrategy.cs` is a NinjaTrader 8 strategy that trades the ICT **Market Maker Buy Model (MMBM)** and **Market Maker Sell Model (MMSM)**.
It runs on any instrument. You choose the higher timeframe and the **entry timeframe (default 30 min)** in the inputs.

## Diagrams

| | |
|---|---|
| ![MMBM](docs/mmbm.png) | ![MMSM](docs/mmsm.png) |
| ![Entry models](docs/entry_models.png) | ![Decision flow](docs/flow.png) |

**Chart preview** (simulated data) of the phase boxes the strategy draws:

![Phase boxes preview](docs/phases_preview.png)

## Install

1. Copy `MMXMStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open **New → NinjaScript Editor**, then press **F5** to compile.
3. Open a chart (any timeframe, a 30 min chart is easiest to follow). Go to **Strategies → MMXMStrategy**, check the inputs, then enable it.
   The strategy loads the **entry timeframe** (default 30 min) itself, so the chart does not have to be 30 min.
   Load at least **60 days** of data so the 4h swings and arrays have enough history.
4. Backtest it first in the **Strategy Analyzer**, then forward-test it on a **Sim** account before trading real money.

## Timeframes (input group *1. Bias & timeframes*)

| Input | Default | What it does |
|---|---|---|
| HTF minutes | **240 (4h)** | Higher timeframe: bias, HTF swing liquidity and HTF FVG / OB arrays. Keep it **above** the entry timeframe. Change it to 60 for 1h, 1440 for daily. |
| **Entry timeframe (minutes)** | **30** | Timeframe for everything that finds and manages a trade: the SMR raid, the MSS, the entry FVG / OTE / breaker / IOFED, session and previous-day levels, consolidation (phase) boxes, and the orders. Set 15, 5, 60 … to change it, or **0** to use the chart's own timeframe. |

- The strategy adds the entry timeframe as its own data series, so it trades 30 min setups even on a 5 min or 1h chart. The entry drawings are placed by time, so they line up with the right candles on any chart.
- The chart-timeframe FVG boxes (*FVG / OB timeframe* = `ChartTimeframe`) still follow the chart you opened.
- Inputs counted in **bars** (MSS lookback, max bars raid → MSS, FVG wait bars, entry expiry, consolidation bars, SMT lookback) count **entry-timeframe bars**. With 30 min bars, 12 bars of entry expiry is 6 hours.
- If *Require SMT divergence* is on, the SMT instrument is loaded on the entry timeframe too.

## The rules the code follows

| Step | MMBM (buy model) | MMSM (sell model) |
|---|---|---|
| **1. HTF order flow** | The last higher-timeframe swing **high** is broken on a closing basis, so bias is bullish. | The last higher-timeframe swing **low** is broken on a closing basis, so bias is bearish. |
| **2. SMR raid** | Price takes out **sell-side liquidity**: a higher-timeframe swing low, the previous day's low, or the Asia or London low. | Price takes out **buy-side liquidity**: a higher-timeframe swing high, the previous day's high, or the Asia or London high. |
| **3. HTF PD array** *(optional)* | The raid low trades into a valid higher-timeframe **bullish FVG or order block** (discount array). | The raid high trades into a valid higher-timeframe **bearish FVG or order block** (premium array). |
| **4. SMT** *(optional)* | Price makes a lower low while the correlated instrument does not. | Price makes a higher high while the correlated instrument does not. |
| **5. MSS** | Price breaks **above** the reference swing high from before the raid low, by a body close or a wick (see *MSS options*). A bullish FVG must form in that leg. | Price breaks **below** the reference swing low from before the raid high. A bearish FVG must form in that leg. |
| **6. Entry** | A buy limit order, placed by the entry model you chose (see below). | A sell limit order, placed by the entry model you chose. |
| **Stop** | Below the SMR low, minus the stop buffer. | Above the SMR high, plus the stop buffer. |
| **TP1** | The displacement high (internal liquidity). The runner's stop then moves to **breakeven**. | The displacement low. The runner's stop then moves to breakeven. |
| **TP2 (DOL)** | The **high of the original consolidation** (the buy-side liquidity resting above it). | The **low of the original consolidation** (the sell-side liquidity resting below it). |

If there is no original consolidation, or it is closer than *Min R:R*, TP2 uses the nearest **unswept** higher-timeframe swing or previous-day level that is at least *Min R:R* away.
To always use that nearest level, set **TP2 (DOL) source** to `NearestLiquidity`.
If neither qualifies, TP2 falls back to **TP2 fallback R**. To skip the trade instead, turn on **Require liquidity DOL target**.

### Entry models (input: *Entry model*)

**`Auto` (default): takes the entry that forms first.** After the MSS, the strategy works out every model switched on with the *Auto: use ...* inputs. A model only counts once it has **formed**: its FVG exists, its breaker overlaps an FVG, and so on. It is skipped if price has already traded through it or if it fails *Min R:R* or *Max stop*.

From the rest, the buy or sell limit goes on the one **closest to price**, which is the one the pullback reaches first. Ties go in this order: ICT 2022, IOFED, FVG, Breaker, OTE. This is re-checked on every bar until the order fills. If a closer entry forms, the order moves to it.

The chart label and the fill arrow show which model was used, for example `AUTO: IOFED 1st FVG`. To always use one model, choose it in *Entry model*.

![Auto entry](docs/auto_entry.png)


| Model | Where the limit order goes | Chart label |
|---|---|---|
| **FVG** | The **latest** displacement FVG. The *FVG entry level* input picks near edge, 50% or far edge. | `FVG CE 50%` |
| **Model2022** | The FVG left by the candle that **broke structure** (ICT 2022 model), at the *FVG entry level*. | `ICT 2022 FVG CE 50%` |
| **IOFED** | At the first touch of the **first** FVG in the displacement leg. | `IOFED 1st FVG` |
| **BreakerFVG** | Where the breaker candle (the last up-close candle at the swing high before the raid, mirrored for sells) overlaps an FVG. If they don't overlap, there's no trade. | `Breaker + FVG` |
| **OTE** | The 70.5% retracement of the displacement leg (set by the *OTE entry level* input). The orange box shows the 62–79% zone. It follows the leg until filled. | `OTE 70.5%` |

On the chart, every entry gets:
- an **entry-zone box**: the FVG (with a dashed 50% line), the breaker plus the FVG, or the OTE zone with the fib leg;
- a label such as `MMBM | ICT 2022 FVG CE 50%`;
- **ENTRY**, **SL**, **TP1** and **TP2 DOL** lines, with prices;
- an arrow on the fill bar (`BUY ICT 2022 ...`), a `cancelled` tag if the order expires, and the P&L when the trade closes.

### Premium / discount filter (inputs: *Premium / discount filter*, *Premium / discount level (%)*)

![Premium / discount](docs/premium_discount.png)

![Premium / discount entry, buy and sell](docs/premium_discount_entry.png)

MMBM **buys only in discount** and MMSM **sells only in premium**.

| Setting | Range used |
|---|---|
| `EntryLeg` (default) | The reversal leg: SMR low → displacement high (MMBM), SMR high → displacement low (MMSM). |
| `HtfRange` | The 4h dealing range: last 4h swing low → swing high (stretched to the SMR and the leg). |
| `Both` | The entry must be in discount (premium) of both. |
| `Off` | No filter. |

- **Level:** 50% = equilibrium (default). A buy must be at or below it, a sell at or above it. Set e.g. 38 to allow only deeper discount / premium.
- **Entry on the wrong side:** a fixed model **waits**. As the leg extends, the 50% moves and the entry may come into discount. If it doesn't within *FVG wait bars*, the setup is dropped ("entry never came into discount / premium"). **Auto** skips that entry and takes the nearest one that is in discount (often FVG #1 or OTE; OTE is always in discount). The **2nd FVG** isn't used if it is in premium.
- **On the chart:** a dotted line `EQ 50% leg (buy below)` (and a dashed `4h EQ 50%` with `HtfRange`).
- This filter removes trades where the entry sits high in the leg (shallow FVGs), so expect fewer trades.

### 2nd FVG if the 1st gives no entry (input: *Use 2nd FVG if 1st gives no entry*, default on)

![2nd FVG](docs/second_fvg.png)

This works with the FVG-based models: **FVG**, **Model2022** and **IOFED** (also when Auto has picked one of them).
1. The limit order sits in the **1st FVG**, the one the model picked.
2. If price **keeps going without filling it**, the order moves **once** to the **2nd FVG**: the next FVG of the same displacement leg, at the same entry level (IOFED: near edge; FVG / 2022: *FVG entry level*). "Keeps going" means a new leg high for MMBM, or a new leg low for MMSM.
3. The 2nd FVG gets a **fresh entry expiry**. TP2 is worked out again from the new entry price. The stop stays beyond the SMR.
4. If the 2nd FVG fails *Min R:R* or *Max stop*, or price is already inside it, the order **stays on the 1st FVG**. With *Trace orders* on, the reason is printed.

On the chart the 1st FVG stays as a faded box labelled `1st FVG: no entry`. The entry label adds `(2nd FVG)`, for example `ENTRY IOFED 1st FVG (2nd FVG)`. Turn the input off to keep the order on the 1st FVG until it expires.

### MSS options (input group *3. MSS*)

| Input | Choices | What it does |
|---|---|---|
| **MSS break type** | `BodyClose` (default) / `WickBreak` | With BodyClose a candle must **close** beyond the swing. With WickBreak any trade beyond it counts, which is faster but gives more false shifts. |
| **MSS reference swing** | `NearestSwing` (default) / `StrongestSwing` | Nearest uses the short-term high (or low) just before the raid, the classic ICT MSS. Strongest uses the highest high (or lowest low) inside the lookback, which is stricter. |
| **MSS swing strength** | 1–10 (default 2) | How many bars on each side confirm the swing. 1 is very short-term; 3 or more is more significant. |
| **MSS lookback** | bars (default 40) | How far back before the raid to look for that swing. |
| **MSS min break** | ticks (default 0) | How many extra ticks past the level price must go. |
| **Max bars raid → MSS** | bars (default 30) | The MSS must happen within this many bars of the raid. |
| **Min displacement** | × ATR (default 0 = off) | Requires a strong candle body in the reversal leg. |
| **Require displacement FVG (OTE)** | on/off | Makes the OTE model also require an FVG. The other models always do. |

The MSS line's colour, width, style (solid, dash, dot) and label text are set in *9. Visuals*.

### FVG / order block boxes (input group *8. Visuals - boxes*)

![FVG / OB per swing](docs/fvg_ob_per_swing.png)

*Preview on a simulated 30 min chart. FVGs (blue / purple) and order blocks (teal / orange) are each ranked 1st / 2nd / last per swing. A 2nd OB appears when the move pulls back and then displaces again (labelled `2nd/last` when it is also the last). It is drawn with* Keep mitigated boxes *on, so boxes that price has already closed through stay visible and end at that candle. With the default (off), those disappear.*

| Input | Default | What it does |
|---|---|---|
| **FVG / OB timeframe** | `ChartTimeframe` | Draws the FVG/OBs of the chart you opened: a 1h chart shows 1h boxes, 4h shows 4h, 30m shows 30m. `HtfInput` draws the *HTF minutes* series instead. Either way, the trade logic (*Require SMR inside HTF array*) uses *HTF minutes*. |
| **FVG / OB per swing** | `FirstSecondAndLast` | For each swing high, it looks at the move **down** from it (bearish FVGs). For each swing low, the move **up** (bullish ones). It marks the **1st**, **2nd** and **last** FVG of that move, and each box is labelled with its rank, e.g. `1h +FVG 1st`, `1h +FVG 2nd`, `1h +FVG last`. If a move has only two FVGs, the second is labelled `2nd/last`. Other choices: `FirstAndLast`, `FirstOnly`, `LastOnly`, `All` (numbered 1st, 2nd, 3rd …). |
| FVG / OB swing strength | 3 | How many bars on each side confirm a swing high or low for this filter. |
| FVG / OB recent swings | 6 | How many of the latest swings get boxes. |
| Show FVGs / Show order blocks | on / on | Both are marked. Order blocks are ranked 1st / 2nd / last on their own, separately from the FVGs, e.g. `30m +OB 1st`, `30m +OB 2nd`, `30m +OB last`. Turn *Show order blocks* off for FVGs only. |
| **FVG / OB extension** | `UntilMitigated` | `UntilMitigated` extends a box to the right until a candle closes through it. `FixedBars` draws a fixed length (*FVG / OB extension bars*, 20). `ToCurrentBar` always extends to the latest bar, even after mitigation. `None` covers only the candles that formed it. |
| Keep mitigated boxes | off | When off, a box disappears once price closes through it. When on, it stays. |
| Colours | blue / purple FVG, teal / orange OB | Bullish and bearish colours for FVGs and for OBs, plus opacity. |

### MMXM phase boxes (input group *10. MMXM phases*)

The strategy finds price **consolidations** on the entry timeframe: at least *Consolidation min bars* bars (default 8) whose total height fits inside *Consolidation max height* × ATR(14) (default 2.0).
A consolidation ends when a candle **closes** outside it, and the direction of that close is its break direction.
When an MSS confirms, the strategy labels the ranges around it:

| Box | MMBM (buy model) | MMSM (sell model) | Default colour |
|---|---|---|---|
| **Original consolidation** | The earliest range (within *Original consolidation lookback*, 200 bars) that broke **down** and was never traded back above before the SMR | The same, but broke **up** and never traded back below | yellow-green |
| Curve **into** the raid | Ranges that broke down after it: **Distribution**, then **Re-distribution** | Ranges that broke up: **Accumulation**, then **Re-accumulation** | pink / blue |
| Curve **after** the MSS | Ranges that break up: **Accumulation**, then **Re-accumulation** | Ranges that break down: **Distribution**, then **Re-distribution** | blue / pink |
| **DOL line** | Dashed line at the original consolidation's **high** (BSL), marked *(taken)* when hit | Dashed line at its **low** (SSL) | yellow-green |

Labelling after the MSS stops when the DOL is taken, or after *Curve max bars after MSS* (300).

Settings:
- *Show phase boxes* and *Show distribution / re-distribution* turn the boxes on and off.
- *Show DOL line* turns the dashed DOL line on and off.
- *Show every consolidation (grey)* draws every detected range, which helps when tuning the detector.
- Each phase has its own colour input, and *Phase box opacity* sets how see-through they are.

If the boxes come out too small or too many, raise *Consolidation min bars* or lower *Consolidation max height*. If ranges you can see aren't boxed, do the opposite.

### Drawings and boxes you can modify

Every box and line has its own on/off switch, colour and opacity in the input groups *7. Visuals - general*, *8. Visuals - boxes* and *9. Visuals - MSS, liquidity & trade*:

| Drawing | Default | Settings |
|---|---|---|
| FVG / OB boxes (labelled, for example, `1h +OB` or `4h -FVG`) | on | timeframe, per-swing filter, extension, FVG and OB colours, opacity (see below) |
| Chart-timeframe FVG boxes | off | bullish colour, bearish colour, opacity |
| Asia / London range boxes | **off** | colour for each, opacity |
| Original consolidation / accumulation / re-accumulation / distribution boxes | on | colour for each, opacity (group 10) |
| Entry zone (FVG, breaker, OTE) | on | opacity, OTE colour, breaker colour, OTE zone start and end |
| Liquidity lines (PDH/PDL, HTF swings, sessions): dotted while untouched, dashed once raided | on | colour |
| MSS line | on | bullish and bearish colour, width, style, label text |
| Entry / SL / TP lines | on | colour for each, line width, prices in labels |
| Status box (top left) | on | on/off |

- **Keep mitigated boxes:** when off, boxes disappear once price closes through them. When on, they stay and end at the bar that mitigated them.
- **Allow editing drawings** (on by default): unlocks every box, line and label, so you can click, drag, resize or recolour them on the chart.
  A box that is still being extended to the right is redrawn on each new bar, which undoes hand edits. Finished boxes keep your changes.

A pending entry is cancelled in any of these cases:
- It expires (*Entry order expiry* bars).
- The SMR extreme is broken.
- Price reaches TP2 without filling the order.
- The time window ends.
- A daily limit is hit.

### Stop loss (input group *5. Risk & targets*)

![Stop loss](docs/stop_loss.png)

- **Where:** buy = SMR low − *Stop buffer* (2 ticks); sell = SMR high + *Stop buffer*. If the SMR makes a new extreme before the order is placed, the setup waits for a new MSS and the stop follows the new extreme.
- **Checks before the order:** risk must be more than 1 tick, *Max stop (ticks)* (0 = off) and TP2 at least *Min R:R* (2R) away. If any check fails, there is no trade.
- **While the limit waits:** if price trades through the stop level before the fill, the order is cancelled. Moving to the 2nd FVG does not move the stop.
- **After the fill:** same stop for both contracts. When TP1 is touched, the runner's stop moves to breakeven + *Breakeven offset* (1 tick). No trailing stop. *Close at window end* is off by default.

### Position size (input group *5. Risk & targets*)

| Input | Default | What it does |
|---|---|---|
| **Position sizing** | `RiskBased` | `RiskBased`: contracts = *Max $ risk per trade* ÷ risk of one contract, rounded down. `FixedContracts`: always *Contracts*. |
| **Max $ risk per trade** | 250 | The most the whole trade may lose at the stop, in account currency. Commissions and slippage are not included. **Set this to your own risk.** |
| **Max contracts** | 10 | Upper limit, for very tight stops. |

- Risk of one contract = (entry − stop) × the instrument's point value. Example, NQ (point value $20): a 10-point stop is $200 per contract, so $250 allows **1** contract; a 20-point stop ($400) is **skipped**. On MNQ ($2) a 20-point stop is $40 per contract, so **6** contracts ($240).
- If even 1 contract risks more than the maximum, **the trade is skipped** ("risk … $ for 1 contract is above max"). Auto then looks for a deeper entry (smaller stop) that fits, and the 2nd FVG is only used if it fits.
- If the entry moves closer to price (Auto, 2nd FVG, OTE), the stop distance grows, so the size is checked again and the order is **reduced** if needed. It is never increased.
- The TP1 / runner split uses *TP1 partial %* of the sized total. **With 1 contract there is no TP1 partial**: everything runs to TP2.
- *Max stop (ticks)* still works as an extra hard limit.
- The entry label shows the size and $ risk, e.g. `| 2 ct, risk $460`, and the status box shows the sizing setting.

### Take profit (input group *5. Risk & targets*)

![Take profit](docs/take_profit.png)

- **TP1 (partial, internal liquidity):** the displacement high (MMBM) / low (MMSM) of the reversal leg. It follows new leg highs/lows while the order waits. It is at least 1R away, and if it would be past TP2 it goes halfway to TP2. *TP1 R multiple* > 0 uses a fixed R instead. *TP1 partial %* (50%) of *Contracts* (2) closes here, and the runner's stop then moves to breakeven + 1 tick. With 1 contract there is no TP1.
- **TP2 (runner, draw on liquidity):** the first of these that is at least *Min R:R* (2R) away: (a) the far side of the **original consolidation** (its high for MMBM, low for MMSM); (b) the nearest unswept 4h swing high/low or previous-day high/low (Asia/London levels are not used); (c) otherwise *TP2 fallback R* (3R), or no trade if *Require liquidity DOL target* is on.
- **Before the fill:** if price reaches TP2 first, the order is cancelled. When the entry moves (Auto, 2nd FVG, OTE), TP2 is worked out again from the new entry.

### Time and daily limits (New York time)

- New entries are only placed and filled from **07:00 to 12:00**, set by the *Trade start* and *Trade end* inputs in HHmm format.
  Setups (raid and MSS) can form a little before 07:00.
- No more than **2 trades a day**.
- Trading stops for the day after the **first winning trade**.
- *Flatten at window end* (off by default) closes any open position at 12:00.

## Default inputs

| Group | Input | Default |
|---|---|---|
| Bias | Bias mode | `Auto` (also `LongOnly`, `ShortOnly`, `Both`) |
| Bias | HTF minutes | **240 (4h)** |
| Bias | **Entry timeframe (minutes)** | **30** (0 = chart timeframe) |
| Bias | HTF swing strength | 2 |
| MSS | Break type / reference swing / swing strength / lookback | BodyClose / NearestSwing / 2 / 40 bars |
| SMR | Raid: HTF swing, previous day, Asia/London | all on |
| SMR | Asia window / London window | 20:00–00:00 / 02:00–05:00 |
| SMR | Require SMR inside HTF array | on |
| SMR | Require SMT divergence | **off** (turn it on and set *SMT instrument*, for example `ES 03-27` when trading NQ) |
| Entry | Entry model / FVG entry level / OTE entry level / OTE zone | **Auto** (all 5 models on) / 50% / 0.705 / 0.62–0.79 |
| Entry | Max bars raid → MSS, FVG wait bars, entry expiry | 30, 4, 12 |
| Entry | Use 2nd FVG if 1st gives no entry | on |
| Entry | Premium / discount filter / level | `EntryLeg` / 50% |
| Risk | Position sizing / Max $ risk per trade / Max contracts | **RiskBased** / **$250** / 10 |
| Risk | Contracts (FixedContracts only) / TP1 partial % | 2 / 50% (with 1 contract, everything runs to TP2) |
| Risk | Stop buffer / Min R:R / breakeven offset | 2 ticks / 2.0 / 1 tick |

## Notes

- Set **Trace orders = true** to see in the NinjaScript Output window why each setup was dropped (for example "SMR not in HTF array" or "R:R below minimum").
- The SMT instrument must be a valid NinjaTrader instrument name, and its data must be available.
- This is a mechanical reading of a discretionary concept. Backtest and forward-test it before risking money.
