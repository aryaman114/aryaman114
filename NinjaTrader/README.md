# IctAsiaSweepMss – NinjaTrader 8 automated ICT strategy

File: [`Strategies/IctAsiaSweepMss.cs`](Strategies/IctAsiaSweepMss.cs)

![Strategy overview](docs/strategy-overview.png)

## What it does

| Step | Rule |
|---|---|
| 1. Sessions | Draws a box for each session, in New York time: **Asia 20:00–00:00**, **London 02:00–05:00**, **New York 07:00–10:00**, **London Close 10:00–11:59** |
| 2. ERL | Each session's high and low becomes **external range liquidity**. It is drawn as a ray until price trades through it, then shown as "$ … swept" |
| 3. FVG / OB zones | Only the **latest swing high and latest swing low** are marked. Each gets **one FVG** (the first gap of the move away from the swing) and **one OB** (the swing's order block), extended to the **end of the day** (17:00 NY). The trade setup's own FVG + OB is also drawn. When a newer swing forms its FVG, the old zone on that side is removed. Setting `FVGs to draw` = `SetupOnly` / `Major` / `None` changes this. The logic still uses every FVG |
| 4. STL | **Short-term liquidity**: only the latest swing high (STH) and swing low (STL) are shown as dotted rays. Older ones are removed from the chart |
| 5. Asia range | When Asia closes, its high and low become the trading range for the day |
| 6. Sweep | Waits for **one** side of the Asia range to be taken. Asia high taken means a short setup (BSL sweep). Asia low taken means a long setup (SSL sweep) |
| 7. MSS | A **candle body close** through the last short-term swing that formed before the sweep extreme |
| 8. FVG + OB | Finds the fast displacement FVG from the sweep extreme to the MSS, and the order block (the last opposite-colour candle at the extreme) |
| 9. Entry | Places a limit order for the retracement into the FVG, the FVG 50%, or the OB open, or at the **OTE** (62–79% of the MSS leg, default 70.5%) |
| 10. Risk | Stop goes beyond the sweep extreme plus a buffer. The target is the next unswept session high/low, the opposite Asia side, or a fixed R multiple |

### London inside Asia rule (setting group "3b")

When London **closes inside the Asia range**, London is treated as having no setup. The strategy then waits for a **new liquidity sweep after London ends** (New York / London Close), then looks for the MSS → FVG/OB or OTE entry as usual.

| Setting | Choices | Default |
|---|---|---|
| London inside Asia rule | `Off` · `LondonRangeInsideAsia` (London high **and** low stayed inside Asia) · `LondonCloseInsideAsia` (London may have poked out, but its 05:00 close is back inside Asia) | `LondonRangeInsideAsia` |
| Range to sweep after London | `OvernightRange` (Asia open → London end high/low) · `AsiaRange` · `LondonRange` | `OvernightRange` |
| Skip day if London NOT inside Asia | true = only trade days where the rule triggers | false |

When the rule triggers, any London setup that hasn't filled is cancelled; a London trade already running is left alone. The range is drawn in cyan with the label "London inside Asia → wait for sweep".

### Asia IRL model (setting group "3c")

If **Asia moves away without ever tapping its first FVG**, the strategy waits for **London to retrace into Asia's last internal range liquidity**: the most recent untapped FVG of that Asia move. It enters there in the direction of the Asia move (IRL → ERL).

* Direction = direction of the first Asia FVG: a bullish FVG gives a long, a bearish FVG gives a short.
* The limit order is placed at the close of the last pre-London bar and is live **only while London is open**. It is cancelled if London ends without a fill.
* Entry = the first edge of the FVG that price touches, or its 50% (CE) if "Entry at FVG 50%" is on.
* Stop = beyond the entry FVG's 3-candle pattern, or beyond the first Asia FVG. Target = the same Target mode as the sweep model (next session high/low, opposite side of Asia, or a fixed R).
* If the first Asia FVG was tapped during Asia, or price reaches the IRL before London opens, the model stays off and the day falls back to the sweep model.
* On the chart: pink outline = first Asia FVG (untapped), pink filled box = "Asia last IRL → London entry".

### Automatic entry (default)

You don't have to pick an entry type. After the MSS, the strategy checks which setups have formed:

1. **FVG + order block formed** → limit at the FVG, stop at the OB high/low.
2. **No FVG (yet)** → limit at the OTE (70.5%), stop at the session high/low.
3. **Both valid** → the level price reaches first on the retracement.
4. If an order is resting on the OTE and an FVG with an OB forms afterwards, the order moves to the FVG when price would reach it first.
5. If one setup breaks a rule (stop over 15 points, no target at least 1.5R away), the other one is used. If both break a rule, there is no trade.

The entry label on the chart shows which setup was taken, e.g. `Entry 21,441 (FVG)` or `Entry 21,439.5 (OTE)`.

A setup is cancelled if price makes a new sweep extreme, reaches the target before the fill, the order expires, or price leaves the enabled killzone. Open trades are closed at the time exit (default 12:00 NY).

## Entry timeframe

Setting **0. Timeframe → Entry timeframe** = `FiveMinute` (default), `FifteenMinute` or `ChartTimeframe`.

All the logic runs on 5-minute or 15-minute bars: sessions, liquidity, sweep, MSS, FVG/OB/OTE and orders. This works whatever timeframe the chart is. For example, you can watch a 1-minute chart while the strategy reads 5-minute bars. Every drawing is placed by time, so it lines up on any chart. If the chart already is the chosen timeframe, no extra data series is added.

## Stop loss and target

| Entry type | Stop loss |
|---|---|
| FVG / FVG 50% / OB entry (sweep model) | **Order block low** (longs) / **order block high** (shorts) |
| OTE entry (sweep model) | **Session low** (longs) / **session high** (shorts) of the session in progress (London, NY or London Close). Between sessions, the low/high since Asia close |
| Asia IRL model | **Order block low/high** of the entry FVG (optionally of the first Asia FVG) |

* **Max stop = 15 points** (`Max stop (points)`). If the stop is more than 15 points from the entry, the trade is **skipped** and the chart shows "stop X pts > 15 max - trade skipped". Set it to 0 to turn the limit off.
* `Stop buffer` (default 0 ticks) adds extra ticks beyond the OB or session level.
* The SL line on the chart says where the stop came from, e.g. `SL 21450.25 (OB high)`.

`Target mode`:
* `NextExternalLiquidity` (default): the nearest **untouched session high/low** (Asia/London/NY/London Close, today or earlier) in the trade direction that is at least `Min reward:risk` (1.5R) away. If there is none, it uses `Reward:risk` (2R).
* `OppositeAsiaSide`: the other side of the Asia range (or of the post-London range).
* `RiskReward`: a fixed multiple of the risk (2R).

### Breakeven and partial profit (setting group "5b")

| Setting | Default | What it does |
|---|---|---|
| Quantity (contracts) | **2** | Partial profit needs at least 2 contracts |
| Take partial profit | on | Splits the position into a **partial leg** and a **runner** |
| Partial size | 50% | 2 contracts → 1 partial + 1 runner |
| Partial target | **1R** | TP1 = entry ± 1 × risk |
| Move stop to breakeven | on | |
| Breakeven at | **1R** | When price has moved 1R in your favour, the stop of every open contract moves to entry |
| Breakeven offset | 0 ticks | Add 1–2 ticks to cover commission |

Example (short, entry 21,441, stop 21,454 = 13 pts): TP1 1 contract at 21,428 (1R) → stop moves to 21,441 (BE) → the runner rides to TP2 = the next untouched session low (Asia low 21,410). Worst case after 1R is a flat runner.

The breakeven check runs at each entry-timeframe bar close (5-min or 15-min). The chart shows the TP1 line and a "BE @ 1R" label. If the partial target would be at or beyond the final target, the whole position runs to the final target.

Other exits: the trade is closed at the **time exit** (12:00 NY) and at the exchange session close. 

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
| Entry | Entry mode | **Auto** | Takes whichever setup forms: FVG + OB if it forms, otherwise OTE. If both are valid, the level price reaches first is used. Other values (`FvgProximal`, `FvgConsequentEncroachment`, `OrderBlockOpen`, `Ote`, `FirstTouchFvgOrOte`) force one entry type |
| Entry | OTE level | 0.705 | |
| Risk | Target mode | NextExternalLiquidity | Falls back to the R multiple if no liquidity pool is at least `Min RR` away |
| Trade windows | Max trades per day | 2 | Shared by both models, e.g. a London Asia-IRL trade plus a New York sweep trade |

The NinjaScript Output window logs every sweep, MSS, order, fill and cancel reason.

## Notes

* Uses `Calculate.OnBarClose`, so the MSS is always a confirmed body close.
* Limit orders are managed orders that are re-submitted on each bar and cancel themselves when the setup is no longer valid.
* This is an educational tool, not financial advice. Backtest and forward-test it in simulation first.
