# MNQICTLiquidityWithWithout – NinjaTrader 8 strategy

An automated MNQ (Micro Nasdaq futures) strategy built on ICT ideas. It waits for a
**liquidity sweep** of a session range, then a **market structure shift (MSS)** on the
1-minute chart, then enters with a **limit order** in the fair value gap (FVG), breaker
block or inverse FVG (IFVG) the move left behind. It trades buys and sells, has three
setups (A, B and C; **Setup B is off by default**), and is flat by 11:59 (Setups A and B) or 15:00
(Setup C) New York time every day.

File: `MNQICTLiquidityWithWithout.cs`

---

## 1. Installation

1. Copy `MNQICTLiquidityWithWithout.cs` to
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`
2. In NinjaTrader: **New → NinjaScript Editor**, then press **F5** to compile.
3. Only one copy of this strategy may be in the Strategies folder. If you get
   *CS0101 "already contains a definition"*, another file holds the same code: delete
   it or move it out of the `Custom` folder.

## 2. Chart / data requirements

| Item | Setting |
|---|---|
| Instrument | MNQ (front month) |
| Bars | **1 Minute** – on any other bar type the strategy stays idle and prints a warning |
| Trading hours | **CME US Index Futures ETH** – Setup A's 7:00 range needs pre-market bars |
| Time zone | Any. All rule times are New York time; the strategy converts from your NinjaTrader time zone (daylight saving included) |

---

## 3. Common building blocks

**Swing** – a 1-minute candle whose high (or low) is beyond the 2 candles before it
(strictly) and the 2 candles after it (or equal). "2" is the *Swing* setting.

**Liquidity sweep** – price trades beyond a range high (sell setup) or range low (buy
setup). The furthest price reached is the **sweep extreme**; if price keeps going, the
extreme moves with it and the setup starts over from the MSS step.

**MSS (market structure shift)** – a 1-minute candle whose **body closes** through the
last swing that formed *before* the sweep extreme:

- Sell: close below the last swing low.
- Buy: close above the last swing high.

A swing broken before the setup's MSS start time does not count.

**Entry zone** (searched between the sweep extreme and the MSS candle):

1. **FVG** – a 3-candle gap. The *last* FVG (nearest the MSS) is used by default;
   entry at its **midpoint**. The first and last FVGs are both drawn.
2. **Breaker block** – the run of same-colour candles at the swing the MSS broke,
   measured wick to wick. If its **edge** – the first price a pullback touches: its low
   for a sell, its high for a buy – is *beyond* the FVG (deeper into the pullback), the
   entry moves to the breaker edge instead.
3. **IFVG** – only if there is no FVG: an opposite FVG that price body-closed through.
   Entry at its **starting point** (the edge price reaches first).

A zone is dropped if a candle closes through it, and the search starts again. If no
zone appears within 20 bars of the MSS, the setup is done for the day.

**Follow a new FVG** (Setups A and C) – if the entry is not reached and price prints a
new FVG or IFVG further in the trade direction, the order moves to the new zone (with a
new stop and target computed the same way). This happens **only once** per MSS by
default: from the first FVG to the second. After that the order stays where it is, even if
price leaves a third FVG (setting *Max entry moves*, 0 = never move).

---

## 4. The setups (default times, New York)

### Setup A – 7:00–10:00 range, 5-minute sweep
| Step | Rule |
|---|---|
| Range | High / low of 7:00–10:00 |
| Sweep | A **5-minute** candle starting 10:00–10:15 trades beyond the range and **closes back inside** it |
| MSS | From 10:00 |
| Entry window | Limit order works 10:00–10:30 |
| Stop | Sweep extreme, capped at **130 pts** from entry (separate cap for IFVG entries, also 130) |
| Target | **130 pts** |

### Setup B – 8 am candle range, 9 am candle sweep

**Off by default.** Tick *Enable Setup B* in the strategy settings to use it.

| Step | Rule |
|---|---|
| Range | High / low of the 8:00–9:00 candle |
| Sweep | The 9:00–10:00 candle trades beyond the 8 am range |
| MSS | From 9:30; the MSS candle must close **inside** the 8 am range |
| Filter | No trade if the 9 am candle **closes outside** the 8 am range; orders only go in once that close is known |
| Entry window | 10:00–10:20 |
| Stop | Buy: 9 am candle low. Sell: 9 am candle high |
| Target | Buy: 8 am candle high. Sell: 8 am candle low |
| Skip | If that stop is more than **130 pts** from the entry, the setup is ignored |
| Day off | If B's target is reached before the entry fills, Setup B is cancelled for the rest of the day |

### Setup C – 10:00–12:00 range reversal
| Step | Rule |
|---|---|
| Range | Built live from 10:00; the sell side follows each new range high, the buy side each new range low |
| MSS | From 10:00, after the range high (sell) / low (buy) |
| Entry window | 10:10–11:00 |
| Stop | Range high (sell) / range low (buy), capped at **100 pts** – the same stop for both contracts |
| Contracts | **2**: one limit order per target, same entry and stop, counted as **one trade** |
| Target 1 | **90 pts** (1 contract) |
| Target 2 | **250 pts** (1 contract) |
| Time exit | **15:00** – a Setup C trade still open is closed at market |
| Breaker | Marked on the chart even when the entry is an FVG |

---

## 5. Trade management

- Entries are **limit orders only**, and only inside each setup's entry window. An
  unfilled order is cancelled when its window closes.
- Stop loss and take profit are sent with the entry and **never move** once filled.
- **Setup C has two targets:** it sends two orders at the same entry and stop, signal
  names ending in `a` (target 1, 90 pts) and `b` (target 2, 250 pts). They move and are
  cancelled together and count as one trade. After target 1 fills, the second contract
  stays open with the same stop until target 2, the stop or 15:00.
- **Time exit:** open Setup A and B trades are closed at market at **11:59**, Setup C
  trades at **15:00** (each has its own flatten-time setting).
- **Max 2 trades per day across all setups, max 1 per setup.** With Setup B off (the
  default), A and C can each take their trade. If you turn B on, Setup C only gets a slot
  if A or B did not use one – raise *Max trades per day* to 3 if you want all three.
- An order is cancelled if its target is reached before it fills.
- **One direction at a time:** while a position or a working entry order is long, sell
  setups wait (and the reverse). Same-direction setups can add while in a trade.
- An order is **not sent** if price has already gone through its stop by the time the
  entry window opens (prints `already through the stop - not sent`).

---

## 6. Settings (defaults)

**1. Setup A** – Enable: on · Range 0700–1000 · Sweep window 1000–1020 · Entry window
1000–1030 · Move entry to a new FVG: on · Move entry to a new IFVG: on · New FVG
min / max distance: 0 / 0 (0 = no limit) · Max entry moves: **1**

**2. Setup B** – Enable: **off** · Range candle 0800–0900 · Sweep candle 0900–1000 · MSS
from 0930 · Entry window 1000–1020 · MSS candle must close inside 8 am range: on ·
Cancel if 9 am candle closes outside: on · Trade only after 9 am candle closed inside:
on · Disable B for the day if target hit before entry: on · SL / TP from the hourly
candles: on · Max stop: 130 · Contracts: 1

**2b. Setup C** – Enable: on · Range 1000–1200 · Entry window 1010–1100 · Flatten **1500** ·
Max stop 100 · Target 1: 90 · Contracts at target 1: 1 · Target 2: 250 · Contracts at
target 2: 1 (0 = one target only) · Move entry to a 2nd/new FVG: on · Move to a
new IFVG: on · New FVG min / max distance: 0 / 0 · Max entry moves: **1**

**3. Trade rules** – Contracts (A): 1 · Target (A): 130 · Max stop (A, FVG/breaker): 130
· Max stop (A, IFVG): 130 · Stop buffer: 0 ticks · Swing: 2 · Enter from FVG: Last ·
FVG entry: Midpoint · IFVG entry: Starting point · Use breaker: on · Breaker entry:
**Edge** · Breaker search: 5 candles · Bars to find a zone after MSS: 20 · IFVG
lookback: 20 · Cancel order if target hit before fill: on · Flatten (A/B): 1159 · Max
trades per day: 2 · Max trades per setup: 1

**4. Display** – Show drawings: on · Days to draw: 20 · Print events: on · Colour
opacity: 30 %

**5. Colours** – Range A blue · Range B purple · Range C green · FVG teal · IFVG gold ·
Breaker orange · MSS magenta · Entry sky blue · Stop red · Target lime

Times are entered as HHMM (e.g. 1030 = 10:30).

---

## 7. What you see on the chart

- Range boxes (A, B, C) with their high and low.
- "A sweep" / "B sweep" / "C range high/low" label at the sweep extreme.
- Dashed MSS line from the broken swing to the MSS candle, labelled `mss(a)` etc.
- FVG / IFVG / breaker boxes, with "(entry …)" on the one being traded.
- Entry, SL and TP lines with prices while an order works or a trade is open.
- Exit label with the result in points.

## 8. NinjaScript Output messages (Print events = on)

| Message | Meaning |
|---|---|
| `liquidity sweep at …` | Sweep found, waiting for MSS |
| `MSS close … through swing …` | MSS confirmed, looking for a zone |
| `FVG [..] -> entry … stop … target …` | Zone chosen, waiting for the entry window |
| `place …` / `move …` | Limit order sent / moved to a new FVG |
| `FILLED …` / `CLOSED … pts` | Trade opened / closed, with running totals |
| `cancel …: reason` | Order cancelled (window closed, target first, opposite position, …) |
| `done (reason)` | Setup finished for the day |
| `already through the stop - not sent` | Price passed the stop before the window opened |
| `not accepted by NinjaTrader` | NinjaTrader ignored the order; the setup will retry |

---

## 9. Backtesting notes

- Use the Strategy Analyzer with **1-minute MNQ, ETH trading hours**.
- *Is fill limit on touch* is **on** by default, which counts every touched limit as
  filled – optimistic. Run once with it off to see the realistic difference.
- With 1-minute bars NinjaTrader cannot know whether the stop or the target came first
  inside one bar. For more accurate results use *Order fill resolution = High* with a
  1-tick series.
- Test on a sim account before trading live.

---

## 10. Changes (vs. the original MNQICTLiquiditySweepArya)

1. **Opposite-direction orders** – only one direction of entry orders works at a time.
   NinjaTrader silently ignores an entry opposite to a working entry while flat; the
   old version still treated that order as working, which blocked a trade slot.
2. **Stale entries** – no order is sent (or moved) when price has already gone through
   its stop, which would have caused a rejected stop and stopped the strategy.
3. **Historical → live switch** – working orders are mapped to their live orders; any
   without one are resent.
4. **Late cancel messages** no longer disturb a newer order of the same setup.
5. **Partial fills** (more than 1 contract) – a trade is not counted as closed while part
   of its entry is still working; the unfilled rest is cancelled at the end of the entry
   window or at exit.
6. A position still open on a later day is closed at the next bar.
7. Renamed to `MNQICTLiquidityWithWithout` (class, file and option lists), so it compiles
   next to an older copy. Saved settings of an older version do not carry over.
8. Setup C defaults: entry window now **10:10–11:00** (was 10:20–11:00), max stop
   **100 pts** (was 130), and **2 contracts with two targets: 90 pts and 250 pts** (was one
   contract, one target of 130).
9. **Setup B is off by default** (*Enable Setup B* unticked). Tick it to trade Setup B.
10. **Breaker entry: Edge** by default (was Midpoint). The breaker is used when its edge
    is beyond the FVG, and the order goes at that edge.
11. **Setup C flatten time 15:00** (was 11:59). Setups A and B still close at 11:59.
12. **The entry moves only once** to a new FVG / IFVG (first FVG → second FVG); before, it
    could move again with every new FVG. New setting *Max entry moves* (Setups A and C).

Apart from these changes, the setup rules (ranges, sweeps, MSS, zones and stops) are
unchanged.
