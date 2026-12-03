# ICT MMXM strategy for NinjaTrader 8

`MMXMStrategy.cs` is a NinjaTrader 8 strategy that trades the ICT **Market Maker Buy Model (MMBM)** and **Market Maker Sell Model (MMSM)**.
It runs on any instrument. You choose the higher timeframe in the inputs.

## Diagrams

| | |
|---|---|
| ![MMBM](docs/mmbm.png) | ![MMSM](docs/mmsm.png) |
| ![Entry models](docs/entry_models.png) | ![Decision flow](docs/flow.png) |

## Install

1. Copy `MMXMStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open **New → NinjaScript Editor**, then press **F5** to compile.
3. Open a chart on your **entry timeframe** (for example 5 min). Go to **Strategies → MMXMStrategy**, check the inputs, then enable it.
   Load at least **30 days** of data so the higher-timeframe swings and arrays have enough history.
4. Backtest it first in the **Strategy Analyzer**, then forward-test it on a **Sim** account before trading real money.

## The rules the code follows

| Step | MMBM (buy model) | MMSM (sell model) |
|---|---|---|
| **1. HTF order flow** | The last higher-timeframe swing **high** is broken on a closing basis, so bias is bullish. | The last higher-timeframe swing **low** is broken on a closing basis, so bias is bearish. |
| **2. SMR raid** | Price takes out **sell-side liquidity**: a higher-timeframe swing low, the previous day's low, or the Asia or London low. | Price takes out **buy-side liquidity**: a higher-timeframe swing high, the previous day's high, or the Asia or London high. |
| **3. HTF PD array** *(optional)* | The raid low trades into a valid higher-timeframe **bullish FVG or order block** (discount array). | The raid high trades into a valid higher-timeframe **bearish FVG or order block** (premium array). |
| **4. SMT** *(optional)* | Price makes a lower low while the correlated instrument does not. | Price makes a higher high while the correlated instrument does not. |
| **5. MSS** | A candle **closes above** the short-term swing high that came before the raid low. A bullish FVG must form in that leg. | A candle **closes below** the short-term swing low that came before the raid high. A bearish FVG must form in that leg. |
| **6. Entry** | A buy limit order, placed by the entry model you chose (see below). | A sell limit order, placed by the entry model you chose. |
| **Stop** | Below the SMR low, minus the stop buffer. | Above the SMR high, plus the stop buffer. |
| **TP1** | The displacement high (internal liquidity). The runner's stop then moves to **breakeven**. | The displacement low. The runner's stop then moves to breakeven. |
| **TP2 (DOL)** | The nearest **unswept** higher-timeframe swing high or previous day's high that is at least *Min R:R* away. | The nearest unswept higher-timeframe swing low or previous day's low that is at least *Min R:R* away. |

If no draw-on-liquidity level qualifies, TP2 falls back to **TP2 fallback R**. To skip the trade instead, turn on **Require liquidity DOL target**.

### Entry models (input: *Entry model*)

| Model | Where the limit order goes |
|---|---|
| **Model2022** | Inside the FVG left by the displacement that broke structure. The *2022 model FVG level* input picks the edge or the 50% level (default 50%). |
| **IOFED** | At the first touch of the **first** FVG in the displacement leg. |
| **BreakerFVG** | Where the breaker candle (the last up-close candle at the swing high before the raid, mirrored for sells) overlaps an FVG. If they don't overlap, there's no trade. |
| **OTE** | The 70.5% retracement of the displacement leg (set by the *OTE level* input). It follows the leg until filled. |

A pending entry is cancelled in any of these cases:
- It expires (*Entry order expiry* bars).
- The SMR extreme is broken.
- Price reaches TP2 without filling the order.
- The time window ends.
- A daily limit is hit.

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
| Bias | HTF minutes | 60 |
| Bias | HTF swing strength / LTF swing strength | 2 / 2 |
| SMR | Raid: HTF swing, previous day, Asia/London | all on |
| SMR | Asia window / London window | 20:00–00:00 / 02:00–05:00 |
| SMR | Require SMR inside HTF array | on |
| SMR | Require SMT divergence | **off** (turn it on and set *SMT instrument*, for example `ES 03-27` when trading NQ) |
| Entry | Entry model / 2022 model FVG level / OTE level | Model2022 / 50% / 0.705 |
| Entry | Max bars raid → MSS, FVG wait bars, entry expiry | 30, 4, 12 |
| Risk | Contracts / TP1 partial % | 2 / 50% (with 1 contract, everything runs to TP2) |
| Risk | Stop buffer / Min R:R / breakeven offset | 2 ticks / 2.0 / 1 tick |

## Notes

- Set **Trace orders = true** to see in the NinjaScript Output window why each setup was dropped (for example "SMR not in HTF array" or "R:R below minimum").
- The chart shows the raided level ($$$), the SMR, the MSS line, the higher-timeframe array, the entry FVG, the entry, stop, TP1 and DOL lines, and a status box at the top left.
- The SMT instrument must be a valid NinjaTrader instrument name, and its data must be available.
- This is a mechanical reading of a discretionary concept. Backtest and forward-test it before risking money.
