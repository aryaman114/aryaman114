# TfsFlipperStrategy: NinjaTrader 8 strategy

**Setup C** (10:00–12:00 range reversal, copied from `MNQICTLiquiditySweepAryaV2`) with the **two TFS entry models** (Inversion + CISD and CISD + Breaker, from the *TFS Price Action Trading Blueprint*, p.49–50). It trades buys and sells on a **1-minute MNQ** chart. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

Everything else from the earlier versions (order flow, sweep window, dealing range, premium / discount, daily-open filter, zones, SMT) has been removed.

## How it trades

| Step | Rule |
|---|---|
| 1. Range | Built live from **10:00 to 12:00**. The first range candle starts both sides. The **sell** side follows every new range **high**, the **buy** side every new range **low**: that high / low is the **sweep extreme**. |
| 2. MSS | A 1-minute candle **closes** through the last swing that formed before the sweep extreme: below a swing low for a sell, above a swing high for a buy. A swing is a candle whose high (low) is beyond the 2 candles before it (strictly) and the 2 after it (or equal). If price makes a new extreme, the setup goes back to this step. |
| 3. Entry model | After the sweep extreme, one of the two TFS entry models confirms in the same direction:<br>**Inversion + CISD:** an opposite FVG is closed through (it becomes an IFVG) and a CISD prints within 3 bars.<br>**CISD + Breaker:** a CISD prints, then within 3 bars a candle closes through the breaker (the continuous opposite-close candles right before the run the CISD flipped). |
| 4. Order | A **limit order at the edge of the IFVG / breaker** (the edge price reaches first on the retest). Orders work only from **10:10:00 to 11:00:00**: they go in at the close of the candle that ends at 10:10 or later, so **nothing can fill before 10:10**. **No entry before 10:10:** if price comes back to the entry price before 10:10, that entry is **not taken late**; the strategy waits for a new entry model. If no entry model appears within 20 bars of the MSS, that side is done for the day. |
| 5. Stop | Set by the situation: if the **sweep low** (buy) / **sweep high** (sell) is **within 100 points** of the entry, the stop goes **there**; otherwise the stop is **100 points** from the entry. |
| 6. Targets | Every trade is **2 lots** (2 contracts) with the same entry and stop:<br>**Lot 1:** **35 points**.<br>**Lot 2:** the **opposite end of the CRT range** (the 10:00 range): the **range low** for a sell, the **range high** for a buy. It follows the live range until the order fills, then stays fixed. |
| 7. Exit | Each lot closes at its own target, at the stop, or **flat at 11:59**. When **lot 1 hits its 35-point target, lot 2's stop moves to its entry price**. |

![Setup C entry](setup-c-entry.png)

*A sell (top) and a buy (bottom) from the test data (made-up prices): the range starts at 10:00, a new range high / low is the sweep, a 1-minute candle closes through the last swing (MSS, aqua line), CISD + Breaker gives the limit order at the breaker edge (grey box), the stop sits at the sweep high / low (within 100 points), and the target is hit. This image was made before the 2-lot exits: it shows the old single 100-point target.*

**Trade rules:**

* **Max 2 trades a day** (the 2 lots count as one trade). After a trade closes, that side waits for a **new range high (sell) / low (buy)**, a new sweep, before it can trade again; the other side carries on. When the second trade fills, the other side is done for the day.
* **One direction at a time:** while an order or position is open, the other side waits.
* An order is **cancelled** if price runs 100 points from the entry before it fills, at 11:00 if still unfilled, or if price makes a new extreme (back to the MSS step). If price closes through the far side of the IFVG / breaker, the order is cancelled and the strategy waits for a new entry model.
* If only one lot fills, the other lot's order is cancelled when the filled lot closes, or at 11:00.
* If the opposite end of the range is not beyond the entry, lot 2 uses the 35-point target too. The opposite end can also be closer than 35 points; lot 2 then closes first.
* An order is **not sent** if price is already through its stop when it would go in.

**CISD** (Change in State of Delivery): a run of consecutive down-close candles that makes the lowest low of the last 10 bars is bearish delivery; a bullish CISD is the first candle that closes above the open of the first candle in that run. A bearish CISD is the mirror image.

## On the chart

With **Show drawings** on, the strategy draws each step as it happens:

| Drawing | What it shows |
|---|---|
| Grey box, *Range high / low* labels | The 10:00–12:00 range, growing live |
| Green dashed lines, *Orders from 10:10* / *No new orders* | The order window (10:10–11:00) |
| Red dashed line, *Flat 11:59* | Flatten time |
| Orange ▼ *Sell sweep* / blue ▲ *Buy sweep* | Each side's sweep extreme, with its price |
| Aqua line, *MSS* | The swing the MSS closed through, with its price |
| Violet line, *CISD* | The CISD level |
| Silver box *Breaker* / gold box *IFVG* | The entry model's zone (the name is inside the zone) |
| **Gold line** *Buy / Sell price* | Entry |
| **Red line** *Stop price* | Stop loss. It ends when lot 2's stop moves to the entry; the entry line then says *lot 2 stop* |
| **Green lines** *Target 1 price*, *Target 2 CRT price* | Lot 1's 35-point target and lot 2's target at the opposite end of the range |
| Red ▼ / green ▲ arrow | The fill |
| Status note, top left | Each side's step (a setup that is ready before 10:10 shows *ready, order at 10:10*), trades today (n / 2) and the last event |

Entry, stop and both targets are **solid 1-pixel lines** from the candle the order was sent (10:10 or later) to the exit, with the **price written on the line** in the line's colour (no box). When the trade closes, the line that was hit says **hit** (*Target 1  20592.25  hit*, *Stop 20722.50  hit*); a trade closed at 11:59 shows *flat at price* on the entry line. **All lines are 1 pixel wide.** The status note is plain text with **no background**. The other labels sit in a box of their own colour, no border, 30% opacity. Attempts that never became a trade are removed from the chart; each trade's drawings stay.

![Chart drawings](chart-drawings.png)

*What the strategy draws on a sell that hit its target (test data, made-up prices; made before the 2-lot exits, so it shows one target). The status note shows the state at 10:30.*

## Install

1. Copy `TfsFlipperStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **1-minute MNQ** chart with the **CME US Index Futures ETH** trading hours.
4. If an older version is already on the chart, remove it and add the strategy again, so it picks up the new settings.
5. **Strategies → TfsFlipperStrategy**, check the settings, choose the **Sim101** account, and enable it.

Test it in the **Strategy Analyzer** first, then on **Sim101**, before trading live money with it.

## Settings

| Group | Setting | Default |
|---|---|---|
| 1. Setup C | Range start / end | 1000 / 1200 |
| | Entry window start / end | 1010 / 1100 |
| | Flatten time | 1159 |
| | Lot 1 target (points) | 35 |
| | Move lot 2 stop to entry after lot 1 target | on |
| | Max stop (points) | 100 |
| | Stop buffer (ticks) | 0 |
| | Contracts per lot (every trade is 2 lots) | 1 |
| | Swing strength (candles each side) | 2 |
| | Bars to find an entry model after the MSS | 20 |
| | Cancel order if price runs away before fill | on |
| | Runs away = points from the entry | 100 |
| | Max trades per day | 2 |
| 2. Entry models | Entry model | Both (or Inversion + CISD only, or CISD + Breaker only) |
| | CISD lookback (bars) | 10 |
| | Confluence window (bars) | 3 |
| | FVG lookback for IFVG (bars) | 20 |
| | Min FVG size (ticks) | 2 |
| | Breaker = continuous candles / max candles | on / 10 |
| 3. Display | Print events to Output window | on |
| | Show drawings | on |
| | Label box opacity (%) | 30 |
| | Label text size | 9 |
| | Status note text size | 10 |

With **Print events** on, the NinjaScript Output window shows each step: range start, MSS, entry model, order, fill, cancel and the reason a side is done.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as **C# 5** against a stand-in for the NinjaTrader API, and a simple bar-by-bar test engine ran the 2-lot version on **real MNQ 1-minute data** (20 trading days, 27 Nov to 24 Dec 2026, 9 trades) and on made-up data (6 runs of 20 weeks). No rule breaks: fills only 10:10–11:00, both lots with the same entry and stop, lot 1 at 35 points, lot 2 at the opposite end of the range, lot 2's stop moved to the entry only after lot 1's target, stops no more than 100 points away, at most 2 trades a day, flat by 11:59. The first entry of each day was the same as in the single-target version. Nine trades say nothing about whether it makes money. If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
