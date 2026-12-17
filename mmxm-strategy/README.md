# ICT Market Maker Model (MMXM): automated Buy and Sell Model

`MMXM_Auto.pine` is a TradingView **Pine Script v6 strategy**. It turns the MMXM slides into fixed rules that it can backtest, and it fires webhook alerts that can place orders.
It trades both sides:

| Model | Left side (Phase 2) | Key level (Phase 3) | Right side (Phase 4) |
|---|---|---|---|
| **MMBM, Buy Model** | Sell-side curve: price breaks **down** out of the Original Consolidation and makes stepped lower lows | HTF **bullish** PD array (FVG / Order Block) | Long. Target is the **top** of the Original Consolidation (buy-side liquidity) |
| **MMSM, Sell Model** | Buy-side curve: price breaks **up** out of the Original Consolidation and makes stepped higher highs | HTF **bearish** PD array | Short. Target is the **bottom** of the Original Consolidation (sell-side liquidity) |

---

## How the slides became rules

### Phase 1: Original Consolidation
* A range counts when the high–low of the last `Consolidation bars` (default 15) is **≤ `Max range height` × ATR** (default 2.5 × ATR14).
* The model starts when a bar **closes outside** the range (plus a small ATR buffer) within `N` bars of the range.
  * Close **below** the range starts the Buy Model; close **above** starts the Sell Model.
* The range's high and low are stored. They are the liquidity that the right side later targets.

### Phase 2: Engineering Liquidity (the curve)
* Swings are confirmed pivots (`pivot strength` bars on each side), so they never repaint.
* **Stage** = a new confirmed swing extreme in the curve direction: a lower low for MMBM, a higher high for MMSM. At least `Min curve stages` (default 2) are needed. These are the pink and blue "steps" in the schematic.
* Every FVG that forms on the left side is stored and drawn. On the right side these are the "open" areas price comes back to, and they become **TP1 candidates** (inversion FVGs).
* The model is invalid if price closes back through the far side of the Original Consolidation, or if the curve runs longer than `Max curve length`.

### Phase 3: Smart Money Reversal (SMR) and MSS
* **Key level**: the most recent HTF PD array that hasn't been invalidated. This is a bullish or bearish FVG or Order Block, taken from the previous *closed* HTF bar.
  * HTF in **Auto** mode follows the alignment table:

    | Chart (MMXM TF) | HTF PD array |
    |---|---|
    | 5m | 1H |
    | 15m | 4H |
    | 1H | Daily |
    | 4H | Weekly |
    | Daily | Monthly |
* **Sweep**: price takes the last curve swing (`low < last swing low` for MMBM) while it is touching the HTF PD array. The touch is checked with an ATR tolerance on the current bar or the 2 bars before it.
* **MSS**: a candle closes through the last opposing swing (the lower high for MMBM, the higher low for MMSM). By default the candle body must be ≥ `0.8 × ATR` (displacement). You can also require that the reversal leg leaves an FVG.
* The setup is cancelled if no MSS comes within `Max bars from sweep to MSS`, or if price closes through the HTF PD array.

### Phase 4: Distribution / re-accumulation leg (the trade)
| Item | Rule |
|---|---|
| Entry | Default: a **limit order at the FVG the MSS leg created**, at CE (50%) or its edge. If you choose *Market on MSS close*, or no FVG exists, it enters at market. |
| Stop | Beyond the SMR extreme (the sweep low or high), plus an ATR buffer |
| TP1 (50% by default) | The nearest **left-side FVG** at least `TP1 ≥ N R` away. If there is none, the fallback R multiple is used. |
| TP2 / final | The opposite side of the **Original Consolidation**. You can switch this to a fixed R target. |
| Filter | The trade is skipped if reward:risk to the final target is below `Min reward:risk` (default 2R). |
| Management | Stop moves to breakeven after TP1. An unfilled limit is cancelled after N bars, or if price reaches the target first. |
| Sizing | Risk a percentage of equity per trade (default 1%), or a fixed quantity |
| Session | Optional filter, e.g. 07:00–11:00 New York (killzone) |

---

## Install and backtest
1. In TradingView, open **Pine Editor**, paste `MMXM_Auto.pine`, click **Add to chart**.
2. Choose the timeframe from the alignment table that you want to use as your MMXM timeframe. For example, use 15m when the 4H PD array is your key level.
3. Open **Strategy Tester** for the results. Tune these first, per market:
   * Consolidation bars and Max range height
   * Pivot strength
   * Min stages
   * Displacement
4. For leveraged products, set **Properties → Margin** so risk-based sizing isn't cut back by margin calls.

## Automation (live orders)
The script sends JSON messages like this:

```json
{"strategy":"MMXM","event":"entry","side":"buy","symbol":"EURUSD","tf":"15","price":1.08412,"sl":1.08301,"tp1":1.08590,"tp2":1.08770,"qty":10000}
```

Events:
* `setup`: fired by `alert()` when the order is placed
* `entry` / `exit`: order fills
* `move_sl`: stop moved to breakeven

Create **one** alert on the strategy:
* **Condition**: `MMXM Auto`, then **Order fills only**, with the message set to `{{strategy.order.alert_message}}`. This is recommended because it mirrors the backtest fills exactly.
  * Or choose **alert() function calls only** to get `setup` and `move_sl` events, and let your bridge place limit orders with SL/TP attached.
* **Webhook URL**: your execution bridge, for example PineConnector (MT4/MT5), TradersPost, 3Commas, or your own server that calls a broker API. Map `side`, `qty`, `sl`, `tp1` and `tp2` to the bridge's own syntax if it expects a different format.

> Always forward-test on a demo account first. The rules above put a discretionary method into mechanical terms, and the default settings are a starting point, not tested edge.

## Possible extensions
* Entry at the **left-side Breaker Block** instead of the MSS FVG. The slides call this the "most powerful entry".
* Entering on a lower timeframe than the MMXM timeframe. This needs `request.security_lower_tf`, or running the chart on the entry TF with a manual HTF.
* A Python or MT5 (MQL5) port of the same rules, so it can run directly on a broker.
