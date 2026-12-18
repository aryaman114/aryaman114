# IctAsiaSweepMss – NinjaTrader 8 automated ICT strategy

File: [`Strategies/IctAsiaSweepMss.cs`](Strategies/IctAsiaSweepMss.cs)

## What it does

| Step | Rule |
|---|---|
| 1. Sessions | Draws a box for each session, in New York time: **Asia 20:00–00:00**, **London 02:00–05:00**, **New York 07:00–10:00**, **London Close 10:00–11:59** |
| 2. ERL | Each session's high and low becomes **external range liquidity**. It is drawn as a ray until price trades through it, then shown as "$ … swept" |
| 3. IRL | **Internal range liquidity**: unfilled fair value gaps (boxes that extend right until they fill), plus the Asia 50% equilibrium line |
| 4. STL | **Short-term liquidity**: short-term swing highs and lows (STH/STL, fractal with N bars on each side). Drawn as dotted rays until swept |
| 5. Asia range | When Asia closes, its high and low become the trading range for the day |
| 6. Sweep | Waits for **one** side of the Asia range to be taken. Asia high taken means a short setup (BSL sweep). Asia low taken means a long setup (SSL sweep) |
| 7. MSS | A **candle body close** through the last short-term swing that formed before the sweep extreme |
| 8. FVG + OB | Finds the fast displacement FVG from the sweep extreme to the MSS, and the order block (the last opposite-colour candle at the extreme) |
| 9. Entry | Places a limit order for the retracement into the FVG, the FVG 50%, or the OB open, or at the **OTE** (62–79% of the MSS leg, default 70.5%) |
| 10. Risk | Stop goes beyond the sweep extreme plus a buffer. The target is the next unswept session high/low, the opposite Asia side, or a fixed R multiple |

A setup is cancelled if price makes a new sweep extreme, reaches the target before the fill, the order expires, or price leaves the enabled killzone. Open trades are closed at the time exit (default 12:00 NY).

## Install

1. Copy `IctAsiaSweepMss.cs` into `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader, open **New → NinjaScript Editor** and press **F5** to compile.
3. Add it to a chart: right-click the chart → **Strategies…** → `IctAsiaSweepMss`.
   1-minute or 5-minute charts on NQ, ES, YM or GC are a good start. Use a **24-hour trading-hours template** (for example "CME US Index Futures ETH") so that Asia and London bars exist.
4. Test with **Playback** or the **Strategy Analyzer** (tick replay is not needed) before you switch to Sim101 or a live account.

## Changing the drawings

* **6. Display** switches each layer on or off: sessions, ERL, IRL/FVGs, Asia EQ, STL, setup, OTE and labels. It also sets how many levels stay active and the font size.
* **7. Colours & styles** sets the colour, line width, dash style and opacity of every object.
* **Allow manual edit of drawings** = true unlocks every object the strategy draws. You can click, move, resize, recolour or delete it on the chart. NinjaTrader locks strategy drawings by default.
* **Draw on chart** = false turns all drawing off, for fast optimisation runs.

## Key parameters

| Group | Parameter | Default | Notes |
|---|---|---|---|
| Sessions | Session time zone | Eastern Standard Time | Windows zone id. It follows New York daylight saving automatically, whatever your PC/NinjaTrader time zone is |
| Sessions | Start/end (HHmm) | as above | End times are **exclusive**, so London Close 1000–1200 = 10:00–11:59 |
| Trade windows | Trade London / NY / London Close | on / on / off | The MSS must happen inside an enabled killzone |
| Trade windows | Time exit | 1200 | Flatten time and no-new-trade time |
| Setup | Swing strength | 2 | Size of the short-term swings used for STL and MSS |
| Setup | Require OB / Require FVG | true / true | Set Require FVG = false to allow pure OTE entries |
| Entry | Entry mode | FvgProximal | `FvgProximal`, `FvgConsequentEncroachment`, `OrderBlockOpen`, `Ote`, `FirstTouchFvgOrOte` |
| Entry | OTE level | 0.705 | |
| Risk | Target mode | NextExternalLiquidity | Falls back to the R multiple if no liquidity pool is at least `Min RR` away |
| Risk | Max trades per day | 1 | |

The NinjaScript Output window logs every sweep, MSS, order, fill and cancel reason.

## Notes

* Uses `Calculate.OnBarClose`, so the MSS is always a confirmed body close.
* Limit orders are managed orders that are re-submitted on each bar and cancel themselves when the setup is no longer valid.
* This is an educational tool, not financial advice. Backtest and forward-test it in simulation first.
