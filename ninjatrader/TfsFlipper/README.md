# TfsFlipperStrategy: NinjaTrader 8 strategy

**Setup C** (10:00–12:00, copied from `MNQICTLiquiditySweepAryaV2`): a **reversal** after a sweep of the pre-10:00 high / low, and a **continuation** when price breaks the pre-10:00 high / low and holds, both with the **two TFS entry models** (Inversion + CISD and CISD + Breaker, from the *TFS Price Action Trading Blueprint*, p.49–50). It trades buys and sells on a **1-minute MNQ** chart. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

Everything else from the earlier versions (order flow, sweep window, dealing range, premium / discount, daily-open filter, zones, SMT) has been removed.

## How it trades

**High-probability only** (on by default): only the **sweep reversal** below trades, and its MSS must be **firm**: the move from the sweep high / low to the MSS close leaves an **FVG** in the MSS direction. The continuation, firm MSS without a sweep and flip scenarios further down only trade when this setting is **off**.

| Step | Rule |
|---|---|
| 1. Liquidity | The **pre-10:00 high and low** are taken from **7:00 to 10:00**. |
| 2. Sweep | From 10:00 (the 10:00–12:00 range is built live), the **sell** side starts when price **trades above the pre-10:00 high**, the **buy** side when price **trades below the pre-10:00 low**. No close back inside is needed; the MSS confirms the turn. After the sweep, the sell side follows every new range **high**, the buy side every new range **low**: that high / low is the **sweep extreme**. A side with no sweep by 11:00 is done for the day. |
| 3. MSS | A 1-minute candle **closes** through the last swing that formed before the sweep extreme: below a swing low for a sell, above a swing high for a buy. A swing is a candle whose high (low) is beyond the 2 candles before it (strictly) and the 2 after it (or equal). If price makes a new extreme, the setup goes back to this step. With **High-probability only** on, the MSS must also be **firm** (its move leaves an FVG). |
| 4. Entry model | After the sweep extreme, one of the two TFS entry models confirms in the same direction:<br>**Inversion + CISD:** an opposite FVG is closed through (it becomes an IFVG) and a CISD prints within 3 bars.<br>**CISD + Breaker:** a CISD prints, then within 3 bars a candle closes through the breaker (the continuous opposite-close candles right before the run the CISD flipped). |
| 5. Order | A **limit order at the edge of the IFVG / breaker** (the edge price reaches first on the retest). Orders work only from **10:10:00 to 11:00:00**: they go in at the close of the candle that ends at 10:10 or later, so **nothing can fill before 10:10**. **No entry before 10:10:** if price comes back to the entry price before 10:10, that entry is **not taken late**; the strategy waits for a new entry model. If no entry model appears within 20 bars of the MSS, that side is done for the day. |
| 6. Stop | **5 points beyond the sweep low** (buy) / **sweep high** (sell), but **at least 40 and at most 100 points** from the entry: a tighter stop is widened to 40 points, a wider one is cut to 100. |
| 7. Target | **100 points**. |
| 8. Exit | Stop or target, or **flat at 11:59**. |

![Setup C entry](setup-c-entry.png)

*A sell (top) and a buy (bottom) from the test data (made-up prices): price trades beyond the pre-10:00 high / low (solid line, 7:00–10:00), the liquidity sweep; a 1-minute candle closes through the last swing (MSS, aqua line); Inversion + CISD (sell, gold IFVG box) and CISD + Breaker (buy, grey box) give the limit order at the zone edge; both stops would sit 5 points beyond the sweep high / low but that is closer than 40 points, so they are widened to the 40-point minimum; the 100-point target is hit.*

### Continuation (break and hold), with High-probability only off

If price does not reverse after taking the pre-10:00 high / low but keeps going, the strategy also trades **with the break** ("Trade continuation", on by default):

| Step | Rule |
|---|---|
| 1. Break | From 10:00, a 1-minute candle **closes above the pre-10:00 high** (buy) / **below the pre-10:00 low** (sell). |
| 2. Hold | Every candle after the break must keep closing beyond the level. A **close back inside** cancels the continuation (and its order); a new close beyond starts it again. |
| 3. Entry model | After a pullback, the next TFS entry model in the break direction (Inversion + CISD or CISD + Breaker), confirmed after the break candle. **Limit order at the edge of the IFVG / breaker.** |
| 4. Order | Same as the reversal: orders work **10:10:00–11:00:00**, no entry before 10:10. No break by 11:00: done for the day. |
| 5. Stop | **5 points beyond the pullback low** (buy) / **pullback high** (sell), the lowest low / highest high since the break candle; **at least 40, at most 100 points** from the entry. |
| 6. Target / exit | **100 points**; stop or target, or **flat at 11:59**. |

![Continuation entry](continuation-entry.png)

*A continuation buy from the test data (made-up prices, High-probability only off): at 10:21 a candle closes above the pre-10:00 high 21655.50 (light-blue ▲ "Break above") and the break holds; after the pullback, Inversion + CISD gives a buy limit at 21667.75 (gold IFVG box); the stop would be 5 points below the pullback low 21656.75, which is closer than 40 points, so it is widened to 21627.75 (40 points); the 100-point target is hit at 11:07. An earlier break at 10:04 was cancelled when a candle closed back inside at 10:18.*

### Firm MSS without a sweep, with High-probability only off

If price does **not** sweep the pre-10:00 high / low but still gives a **firm MSS** and an entry model, the strategy also takes the trade ("Trade a firm MSS without a sweep", on by default):

| Step | Rule |
|---|---|
| 1. Extreme | From 10:00, the sell side follows the **range high**, the buy side the **range low**, as long as the pre-10:00 high (sell) / low (buy) is **not swept**. Once it is swept, this side is done and the sweep setup takes over. |
| 2. Firm MSS | A 1-minute candle **closes through the last swing** before that high / low **and** the move from the high / low to that close **leaves an FVG** in the MSS direction (at least the min FVG size). |
| 3. Entry model | The next TFS entry model in the same direction; limit order at the edge of the IFVG / breaker; orders 10:10–11:00, no entry before 10:10. |
| 4. Stop / target | Stop **5 points beyond that high (sell) / low (buy) since 10:00**, at least 40 and at most 100 points from the entry; target 100 points; flat at 11:59. |

![Firm MSS entry](mss-entry.png)

*A firm MSS buy without a sweep (test data, made-up prices, High-probability only off): the 10:00 range low 20237.25 stays above the pre-10:00 low 20173.50; at 10:05 a candle closes above the swing at 20246.50 and the move leaves an FVG (small aqua box); CISD + Breaker gives the buy at 20285.25; the stop is 5 points below the low, 20232.25 (53 points); the 100-point target is hit at 10:52.*

### Flip after a reversal stop, with High-probability only off

When a **reversal trade hits its stop loss** (before 11:00), the second entry is the **opposite direction** ("Flip after a reversal stop", on by default):

| Step | Rule |
|---|---|
| 1. Arm | From the stop-out candle, a sell that was stopped arms a **flip buy**, which follows the **low** made from there; a stopped buy arms a **flip sell**, which follows the **high**. |
| 2. MSS | A 1-minute candle closes through the last swing before that low / high (above a swing high for a flip buy, below a swing low for a flip sell). A new low / high goes back to this step. |
| 3. Entry model | The next TFS entry model in the flip direction; limit order at the edge of the IFVG / breaker, orders 10:10–11:00. |
| 4. Stop / target | Stop **5 points beyond that low (flip buy) / high (flip sell)**, at least 40 and at most 100 points from the entry; target 100 points; flat at 11:59. |

The stopped side does **not** trade again in its own direction that day: after a stop, the flip is the second entry. Continuation trades do not flip.

With the 40-point minimum stop, a flip is rare: a reversal stop is usually hit too late to leave time for the flip's own MSS and entry model before 11:00, or another scenario has already taken the day's second trade.

### Shorts only in premium

On MNQ more shorts lose, so every **short** needs its entry in the **premium**: the **upper half of the 7:00–10:00 range**, at or above its middle ("Sell only in premium", on by default). A sell entry model below the middle is skipped and that side waits for a new entry model. **Longs are not filtered.** A continuation short always enters below the 7:00–10:00 low, so it cannot trigger while this is on; switch it off to trade continuation shorts again.

**Trade rules:**

* **Max 2 trades a day**, all scenarios together. After a trade closes (except a reversal stop, which flips), a reversal side waits for a **new range high (sell) / low (buy)**, a new sweep; a continuation side waits for a **close back inside and a new break**. The other sides carry on. When the second trade fills, every other side is done for the day.
* **One direction at a time:** while an order or position is open, the other sides wait. When one side fills, another side in the same direction that already had an order ready needs a new entry model (no second trade off the same zone).
* An order is **cancelled** if price reaches its target before it fills, at 11:00 if still unfilled, or if price makes a new extreme (back to the MSS step). If price closes through the far side of the IFVG / breaker, the order is cancelled and the strategy waits for a new entry model.
* An order is **not sent** if price is already through its stop when it would go in.

**CISD** (Change in State of Delivery): a run of consecutive down-close candles that makes the lowest low of the last 10 bars is bearish delivery; a bullish CISD is the first candle that closes above the open of the first candle in that run. A bearish CISD is the mirror image.

## On the chart

With **Show drawings** on, the strategy draws each step as it happens:

| Drawing | What it shows |
|---|---|
| Light box from 7:00 to 10:00, edged by an orange / blue **solid 1-pixel line**, *Pre-10:00 high / low price* | The 7:00–10:00 range and its high and low (the liquidity); each label sits at the candle that made the level and adds *swept* once price trades beyond it |
| Grey box | The 10:00–12:00 range, growing live |
| Grey dashed line, *7-10 mid price (sells above)* | The middle of the 7:00–10:00 range: shorts only above it (premium) |
| Green dashed lines, *Orders from 10:10* / *No new orders* | The order window (10:10–11:00) |
| Red dashed line, *Flat 11:59* | Flatten time |
| Orange ▼ *Sell sweep* / blue ▲ *Buy sweep* | Each reversal side's sweep extreme, with its price |
| Light-blue ▲ *Break above* / red-orange ▼ *Break below* | A continuation's break candle, with the pre-10:00 level it closed beyond |
| ▼ *Flip sell, high* / ▲ *Flip buy, low* | A flip's high / low after the stop-out (its stop) |
| ▼ *High (no sweep)* / ▲ *Low (no sweep)* | A no-sweep MSS side's high / low since 10:00 (its stop) |
| *Firm MSS*, small aqua box | A firm MSS and the FVG its move leaves (every MSS with High-probability only on, and every no-sweep MSS) |
| Aqua line, *MSS* | The swing the MSS closed through, with its price |
| Violet line, *CISD* | The CISD level |
| Silver box *Breaker* / gold box *IFVG* | The entry model's zone (the name is inside the zone) |
| **Gold line** *Buy / Sell price* | Entry |
| **Red line** *Stop price* | Stop loss |
| **Green line** *Target price* | Target |
| Red ▼ / green ▲ arrow | The fill |
| Status note, top left | *High-probability only* when it is on, the pre-10:00 high / low and its middle (*sells only above*), the range high / low, the step of each side, sell / buy reversal, buy / sell continuation, sell / buy firm MSS without a sweep and, once armed, the flip (*waiting for a sweep of the pre-10:00 high*, *break held, waiting for a pullback and an entry model*, *ready, order at 10:10*, ...), trades today (n / 2) and the last event |

Entry, stop and target are **solid 1-pixel lines** from the candle the order was sent (10:10 or later) to the exit, with the **price written on the line** in the line's colour: **no box, 80% opacity** (setting *Entry / stop / target opacity*). When the trade closes, the line that was hit says **hit** (*Target 20592.25  hit*, *Stop 20722.50  hit*); a trade closed at 11:59 shows *flat at price* on the entry line. **All lines are 1 pixel wide.** The status note is plain text with **no background**. The other labels sit in a box of their own colour, no border, 30% opacity. Attempts that never became a trade are removed from the chart; each trade's drawings stay.

![Chart drawings](chart-drawings.png)

*What the strategy draws from 7:00 on a sell that swept the pre-10:00 high and hit its target (test data, made-up prices). The status note shows the state at 10:30.*

## Install

1. Copy `TfsFlipperStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **1-minute MNQ** chart with the **CME US Index Futures ETH** trading hours. ETH is needed: the pre-10:00 high / low comes from 7:00–10:00, before the cash open.
4. **Strategies → TfsFlipperStrategy**, check the settings, choose the **Sim101** account, and enable it.

Test it in the **Strategy Analyzer** first, then on **Sim101**, before trading live money with it.

## Settings

| Group | Setting | Default |
|---|---|---|
| 1. Setup C | High-probability only | on |
| | Range start / end | 1000 / 1200 |
| | Require sweep of the pre-10:00 high / low | on |
| | Pre-10:00 range start / end | 700 / 1000 |
| | Trade continuation (break and hold) | on |
| | Flip after a reversal stop | on |
| | Trade a firm MSS without a sweep | on |
| | Sell only in premium | on |
| | Entry window start / end | 1010 / 1100 |
| | Flatten time | 1159 |
| | Target (points) | 100 |
| | Max stop (points) | 100 |
| | Min stop (points) | 40 |
| | Stop buffer beyond the high / low (points) | 5 |
| | Contracts | 1 |
| | Swing strength (candles each side) | 2 |
| | Bars to find an entry model after the MSS | 20 |
| | Cancel order if target hit before fill | on |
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
| | Entry / stop / target opacity (%) | 80 |
| | Label text size | 9 |
| | Status note text size | 10 |

With **Print events** on, the NinjaScript Output window shows each step: sweep, break, MSS, entry model, order, fill, cancel and the reason a side is done.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as **C# 5** against a stand-in for the NinjaTrader API, and a bar-by-bar test engine ran it on **made-up MNQ 1-minute data** (16 runs of 7 weeks, including setting variants) with no errors and no rule breaks: orders only working 10:10–11:00, no fill before 10:10, no entry whose price was reached before 10:10, a sweep of the pre-10:00 high (sell) / low (buy) and an MSS before every reversal order (with High-probability only on: a firm MSS, its FVG checked against the candles, and no other scenario trading), a close beyond the pre-10:00 level that held until every continuation order, a stopped-out opposite reversal trade and its own MSS before every flip order, no sweep and a firm MSS (close through the swing, FVG in its move) before every no-sweep order, every short entered at or above the middle of the 7:00–10:00 range, no same-direction reversal after a stop, stops 5 points beyond the sweep / pullback / flip extreme and between 40 and 100 points from the entry, at most 2 trades a day, stops no more than 100 points away, 100-point targets, flat by 11:59. The chart image above is drawn from the strategy's own drawing calls in that test run, so the layout is close to NinjaTrader's but not a NinjaTrader screenshot. Made-up prices say nothing about whether it makes money. If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
