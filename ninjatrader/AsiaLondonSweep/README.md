# AsiaLondonSweepMNQ: NinjaTrader 8 strategy

An automated ICT-style **Asia range → London sweep (1m) → MSS (5m) → premium/discount FVG entry (1m)** model for **MNQ**, built for prop-firm futures accounts.

**Timeframes:** run the strategy on a **1-minute chart**. The sweep, the entry FVG, the stop swing and all orders use **1-minute** bars. The strategy loads a **5-minute** series itself for the **MSS** and for the London FVG / IFVG / breaker marks.

![Final setup](final-setup-example.png)

*Final setup with default settings: made-up 1-minute bars run through the strategy code. These are not real MNQ prices.*

![1-minute chart example](chart-1min-example.png)

*1-minute example: made-up bars run through the strategy code. These are not real MNQ prices. The FVG at 20,017–20,018 is in discount, so it is skipped for the sell, and the strategy enters at the premium FVG above the 50% line.*

## The model

![Sell and buy setup example](setup-example.png)

*Illustrative bars run through the strategy logic. These are not real MNQ prices. The example images were drawn on 5-minute candles. On the 1-minute chart the same objects appear, with the sweep, entry FVG and stop taken from 1-minute candles.*

| Step | What the strategy does |
|---|---|
| 1. Asia range | Records the high and low of the Asia session (default **20:00–00:00 New York**). |
| 2. London sweep (1m) | During London (default **02:00–05:00 NY**) it waits for a **1-minute** candle to trade beyond **one** end of the Asia range. |
| 3. MSS (5m) | After the sweep, a **5-minute** candle must **close** through the swing that launched the run into the purge. For a high purge that is the last swing low before the purge high; for a low purge it is the last swing high. |
| 4. Entry (1m) | A **1-lot limit order at the 50% midpoint of the 1-minute FVG** created by the move away from the sweep. **Sell only from an FVG in premium, buy only from an FVG in discount** (see below). Of the FVGs that qualify, it uses the one nearest to price. **If no FVG qualifies**, it uses the nearest **order block, breaker or IFVG** that is present in premium (sell) or discount (buy), also at its 50%. If an FVG forms later while that order is still unfilled, the order moves to the FVG. |
| 5. Stop (1m) | **Buy:** just below the latest 1-minute **swing low**. **Sell:** just above the latest 1-minute **swing high**. Only swings from the sweep onward count: the sweep low/high itself, or a later higher low / lower high. |
| 6. Target | The **opposite end of the Asia range**. |

You get one setup per day. The strategy cancels the setup when:
* both sides of the Asia range get swept,
* no MSS prints within the time or bar limit,
* price reaches the target before the order fills,
* price takes out the purge extreme after the MSS,
* the cancel time passes without a fill.

### Fallback: order block / breaker / IFVG

![Fallback entry example](fallback-entry-example.png)

*Made-up bars run through the strategy code. The drop after the sweep leaves no FVG, so the strategy sells at the 50% of the IFVG in premium. With FVG-only entries this day had no trade.*

### Premium / discount (on by default)

The **dealing range** runs from the sweep extreme to the far end of the move away from it:
* **Sell:** from the sweep high down to the lowest low made since the sweep. **Premium** is the upper half and **discount** is the lower half.
* **Buy:** from the sweep low up to the highest high made since the sweep.

The 50% line (**EQ**) splits the range:
* **Sell:** the entry (the FVG's 50%) must be **at or above EQ**, which is premium. An FVG in discount is ignored.
* **Buy:** the entry must be **at or below EQ**, which is discount. An FVG in premium is ignored.

The range grows while price keeps running away from the sweep, so a new FVG further along the move can still be in premium or discount. The same rule applies to the fallback order block, breaker and IFVG. If no zone qualifies before the cancel time, the day is skipped with `No trade: No entry before the cancel time - …` and the reasons.

The filter runs before the risk check, so the risk check is judged on the premium (sell) or discount (buy) zone that the strategy would actually trade.

Settings (group **3. Entry**):
* **Premium / discount filter**: on/off.
* **Premium / discount range**: `SweepLeg` (default, as above) or `AsiaRange`, which uses the Asia high to Asia low with EQ at the Asia midpoint.

### How each PD array is defined (bearish case; bullish is mirrored)
* **Order Block**: the last up-close candle at or just before the purge high, which a later candle then closes below.
* **FVG**: a 3-candle gap made by the displacement down: `Low[candle 1] > High[candle 3]`.
* **Breaker**: the down-close candle that formed the swing low broken by the MSS. After the break it becomes resistance.
* **Inverse FVG**: a bullish FVG from the run up into the purge that a later candle has closed through.

A zone only counts if price has not come back to the entry level since the zone became valid (it is still "unmitigated"). It also has to pass the **Min R:R**, **Min stop** and **Max stop** filters.

## What is drawn on the chart

| Object | Meaning |
|---|---|
| Grey box + `ASIA H … L … (pts)` | The Asia range, drawn live while it builds |
| Dashed orange / blue lines | Asia high / low, extended right with price labels |
| Dotted vertical lines | London open and London close |
| Arrow + `Asia High swept` / `Asia Low swept` | The London sweep |
| Gold line + dot + `MSS price` | The swing that was broken, from the swing point to the MSS candle |
| Green / red boxes `FVG 1`, `FVG 2` | The **first and second FVG** that form during London (bull = green, bear = red) |
| Orange boxes `IFVG 1`, `IFVG 2` | The **first and second inverse FVG** in London: an FVG (formed since Asia open) closed through during London |
| Blue boxes `Breaker 1`, `Breaker 2` | The **first and second breaker block** in London (rules below) |
| Red / green shading + `EQ 50%` line | Premium (upper) and discount (lower) halves of the dealing range, from the sweep onward. Labels say which half to sell or buy from |
| Purple box + dashed 50% line | The zone used for the entry (FVG, or the fallback OB / Breaker / IFVG), labelled with its type |
| Red diamond | The swing high/low the stop is placed behind |
| Blue / red / green lines | Entry (`SELL 1 lot @ …`), stop (`SL … (-pts)`), target (`TP … (+pts, RR)`) |
| `TP hit +pts` / `SL hit -pts` | The result, written on the exit bar |
| `No trade: …` | Why the day was skipped (no sweep, no MSS, target already hit, …) |
| Panel in the top-left corner | Live status: current step, Asia H/L, bias, MSS level, dealing range and EQ, order details, last result |

![London marks example](london-marks-example.png)

**Breaker block rules** (ICT: an order block that failed after a liquidity sweep)
* **Bearish breaker:**
  1. A swing high forms.
  2. A swing low forms.
  3. Price runs **above** that swing high (the sweep).
  4. A candle **closes below** the swing low.

  The breaker is the **run of back-to-back down-close candles into that swing low**, the bullish order block that failed. Expect resistance when price comes back up into it.
* **Bullish breaker:**
  1. A swing low forms.
  2. A swing high forms.
  3. Price runs **below** that swing low.
  4. A candle **closes above** the swing high.

  The breaker is the **run of back-to-back up-close candles into that swing high**. Expect support when price comes back down into it.
* **Continuation candles:** the zone covers every consecutive candle of the same colour, with no interruption, from the highest high to the lowest low of the run (up to 10 candles). A candle of the other colour or a doji (open = close) ends the run. The same zone is used if you turn on breaker entries.
* The broken swing must be recent: no more than *Structure lookback* bars (default 36 = 3 hours) before the break. A break of an old Asia swing during the London sweep is not counted.
* The break must be a candle **close**, and it must happen in London.

An FVG box stops at the bar that closes through it, and the IFVG box starts on that bar. A breaker box sits on its candles, starting at the first candle of the run. IFVG and breaker boxes extend to the right until London closes. Change how many are kept with **London marks per type** (default `2` = first and second), or turn them off with **Mark FVG / IFVG / Breaker in London**. They are chart marks only. The trade itself still enters at the 50% midpoint of the FVG that forms after the MSS.

Turn all drawings off with **Show drawings = false** (for example, to make optimisation faster).

## Install

1. Copy `AsiaLondonSweepMNQ.cs` to
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`
2. In NinjaTrader, open **New → NinjaScript Editor**, open the file and press **F5** to compile.
   (Or use **Tools → Import → NinjaScript Add-On** if you package it as a zip.)
3. Open a **1 minute MNQ chart** (the 5-minute series for the MSS is added automatically). Use the trading hours template **CME US Index Futures ETH**, because the Asia and London sessions need overnight data.
4. Add the strategy, set the parameters and enable it.

> The session times use the **Time zone id** parameter (default `Eastern Standard Time`, which is New York time with daylight saving handled automatically). Your PC's time zone does not matter.

## Parameters (defaults)

**1. Sessions** (HHMM, New York time)

![Session times](session-times-example.png)

*Default times over a whole cycle (made-up bars run through the strategy code, drawn on 5-minute candles so the night fits).*

* Asia start `2000`, Asia end `0000`
* London start `0200`, London end `0500`: the purge must happen in this window
* MSS start `0200`: the 5m MSS candle only counts from 02:00 (the first one is the 02:00–02:05 candle)
* MSS deadline `0500`
* Cancel unfilled entry at `0500`
* Force exit at `0700` (on/off): an open trade is closed at market at 07:00
* Skip day if range broken before London: `false`

**2. Sweep (1m) / MSS (5m)**
* Swing strength `2` (fractal: 2 bars each side, used on both 1m and 5m)
* Structure lookback `36` 5m bars (3 hours)
* Min sweep beyond Asia `1` tick (1m)
* 5m MSS needs candle close: `true` (set `false` to accept a wick break)
* Max minutes sweep → 5m MSS `120`
* MSS displacement `0` (off). For example, `1.2` requires the 5m MSS candle's body to be at least 1.2× ATR(14) on 5m.

**3. Entry (1m)**
* Toggle each type: FVG, OB, Breaker and IFVG are all **on**. Turn OB / Breaker / IFVG off for FVG-only entries.
* Zone selection:
  * `Priority` (default): the nearest usable FVG; if there is none, the nearest usable OB / Breaker / IFVG
  * `Nearest`: the zone closest to price, which fills most often
  * `BestRR`
* Entry level:
  * `Midpoint` (default): 50% of the FVG
  * `Proximal`: the edge of the FVG nearest to price
* Min FVG size `2` ticks (also used for the 5m London marks), OB lookback `5` 1m bars
* Premium / discount filter **on**: sell only from a premium FVG, buy only from a discount FVG
* Premium / discount range `SweepLeg` (sweep extreme → far end of the move) or `AsiaRange`

**4. Risk / Prop firm**
* Contracts `1` (fixed **1 lot**). *Risk per trade $* is `0` (off), and *Max contracts* is `1`.
* Stop placement `SwingPoint` (default), stop buffer `4` ticks
  * `SwingPoint`: buy → below the most recent confirmed 1m swing low under the entry; sell → above the most recent confirmed 1m swing high over the entry. If there is no later swing, this is the sweep low/high.
  * `SweepExtreme`: always beyond the sweep low/high
  * `ZoneDistal`: beyond the far edge of the entry zone
* Min stop `20` ticks (5 points). A swing closer than this to the entry is skipped and an older one is used, so the stop isn't set too tight.
* Target offset `0` ticks. A positive value exits a few ticks **before** the Asia extreme.
* Min R:R `1.5`
* **Risk too high → no trade for that setup.** If the stop for the entry FVG is wider than **Max stop** `200` ticks (50 pts) **or** costs more than **Max risk $ per trade** `$100` (stop pts × $2 × 1 lot), the setup is cancelled for the day. A different, deeper FVG is **not** used instead. The chart shows the reason, e.g. `No trade: Risk too high - stop 61.00 pts = $122.00 for 1 lot`.
* Breakeven at R `0` (off). For example, `1` moves the stop to entry + 1 tick once price has gone 1R in your favour.

## Troubleshooting: no entry

The strategy says why it did not trade in three places:
* **Chart:** the text `No trade: …` on the bar where the setup ended.
* **Status panel** (top left): the current step, and while it waits for an entry, a `Waiting:` line that says why no FVG can be used yet.
* **Output window** (New → NinjaScript Output): every step and every change in the waiting reason, for example
  `Waiting for entry - 1 OB 5 FVG 1 Breaker 4 IFVG - none usable: 7 in discount (EQ 20026.75), 4 R:R too low (best 1.2, min 1.5)`.

![Waiting reason example](waiting-reason-example.png)

*Made-up bars run through the strategy code with FVG-only entries (OB / Breaker / IFVG off): every FVG of the drop is in discount, so the strategy waits and prints why. It places a sell when a premium FVG forms at 03:04, but price never comes back to fill it.*

| Message | What it means | What you can change |
|---|---|---|
| Nothing at all, no Asia box | No overnight data, the strategy is not enabled, or it stopped on an error | Use the **CME US Index Futures ETH** trading hours template, tick **Enabled**, and check the **Log** tab of the Control Center for errors |
| `No purge of the Asia range during London` | Price did not trade through the Asia high or low between 02:00 and 05:00 | Nothing: no setup that day |
| `No 5m MSS …` / `Opposite Asia extreme taken before MSS` | The sweep happened, but no 5m candle closed through the swing in time | *MSS needs candle close* = false, or a later *MSS deadline* |
| `in discount` / `in premium` | The zones are on the wrong side of the 50% line | Keep OB / Breaker / IFVG on, turn off *Premium / discount filter*, or use `AsiaRange` |
| `R:R too low` | Asia target too close for the stop | Lower *Min R:R* |
| `price past entry` / `already mitigated` | Price already traded back through the FVG's 50% | *Entry level* = `Proximal` fills earlier |
| `Risk too high …` | The stop is wider than *Max stop* or costs more than *Max risk $* | Raise *Max risk $ per trade* / *Max stop* |
| `Order cancel time reached` | The limit order was placed but price never came back to it before 05:00 | A later *Cancel unfilled entry* time |
| `Target reached before an entry …` | Price ran to the Asia target without a usable FVG or a fill | Nothing: missed move |

A strategy that shows **yellow** in the Strategies tab is waiting to be flat (`Start behavior = Wait until flat`) and will not place orders until then.

## Prop-firm checklist

* Test it first in **Strategy Analyzer** and **Playback**, then on **Sim101**.
* In Strategy Analyzer, use 1-minute data. For the most realistic fills, set **Order fill resolution = High** (1 tick) if you have tick data.
* Use **Risk per trade $** so that one loss stays well inside the firm's daily loss limit, including commissions.
* For the live account, keep `Start behavior = Wait until flat`. Do not run a second copy of the strategy on the same account.
* Check that your firm allows automated trading and trading through news. With the defaults, an unfilled order is cancelled at 05:00 and any open trade is closed at 07:00 NY, so nothing is still working into the 08:30 data releases.
* Leave **Log to Output window** on. Every decision (range locked, purge, MSS, zone chosen, why a day was skipped) is printed to the Output window, so you can audit each trade.

## Notes and limitations

* All logic runs on bar close (`Calculate.OnBarClose`): sweep and entry on every 1-minute close, MSS and London marks on every 5-minute close. The entry limit is placed on the first 1-minute close after the 5m MSS.
* "Swing" means a fractal pivot, so it needs `Swing strength` bars on each side to confirm. If no confirmed swing exists, the strategy falls back to the extreme of the last few bars before the purge.
* The strategy takes one trade per Asia/London cycle. After a stop-out it does not re-enter the same day.
* This is a starting point for backtesting, not financial advice. Validate it over several months of data, and with your firm's rules, before you run it on a funded account.
