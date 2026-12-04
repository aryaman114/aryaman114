# AsiaLondonSweepMNQ: NinjaTrader 8 strategy

An automated ICT-style **Asia range → London purge → 5m MSS → PD-array entry** model for **MNQ**, built for prop-firm futures accounts.

## The model

![Sell and buy setup example](setup-example.png)

*Illustrative 5-minute bars run through the strategy logic. These are not real MNQ prices.*

| Step | What the strategy does |
|---|---|
| 1. Asia range | Records the high and low of the Asia session (default **20:00–00:00 New York**). |
| 2. London purge | During London (default **02:00–05:00 NY**) it waits for price to trade beyond **one** end of the Asia range. |
| 3. 5m MSS | After the purge, a 5-minute candle must **close** through the swing that launched the run into the purge. For a high purge that is the last swing low before the purge high; for a low purge it is the last swing high. |
| 4. Entry | It places a **limit order** at the first PD array present in the purge/MSS leg: **Order Block → FVG → Breaker Block → Inverse FVG** (you can change the order). |
| 5. Stop | **Buy:** just below the latest 5m **swing low**. **Sell:** just above the latest 5m **swing high**. Only swings from the sweep onward count: the sweep low/high itself, or a later higher low / lower high. |
| 6. Target | The **opposite end of the Asia range**. |

You get one setup per day. The strategy cancels the setup when:
* both sides of the Asia range get swept,
* no MSS prints within the time or bar limit,
* price reaches the target before the order fills,
* price takes out the purge extreme after the MSS,
* the cancel time passes without a fill.

### How each PD array is defined (bearish case; bullish is mirrored)
* **Order Block**: the last up-close candle at or just before the purge high, which a later candle then closes below.
* **FVG**: a 3-candle gap made by the displacement down: `Low[candle 1] > High[candle 3]`.
* **Breaker**: the down-close candle that formed the swing low broken by the MSS. After the break it becomes resistance.
* **Inverse FVG**: a bullish FVG from the run up into the purge that a later candle has closed through.

A zone only counts if price has not come back to the entry level since the zone became valid (it is still "unmitigated"). It also has to pass the **Min R:R**, **Min stop** and **Max stop** filters.

## Install

1. Copy `AsiaLondonSweepMNQ.cs` to
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`
2. In NinjaTrader, open **New → NinjaScript Editor**, open the file and press **F5** to compile.
   (Or use **Tools → Import → NinjaScript Add-On** if you package it as a zip.)
3. Open a **5 minute MNQ chart**. Use the trading hours template **CME US Index Futures ETH**, because the Asia and London sessions need overnight data.
4. Add the strategy, set the parameters and enable it.

> The session times use the **Time zone id** parameter (default `Eastern Standard Time`, which is New York time with daylight saving handled automatically). Your PC's time zone does not matter.

## Parameters (defaults)

**1. Sessions** (HHMM, New York time)
* Asia start `2000`, Asia end `0000`
* London start `0200`, London end `0500`: the purge must happen in this window
* MSS deadline `0500`
* Cancel unfilled entry at `0730`
* Force exit at `1100` (on/off)
* Skip day if range broken before London: `false`

**2. Structure (5m)**
* Swing strength `2` (fractal: 2 bars each side)
* Structure lookback `36` bars
* Min purge beyond Asia `1` tick
* MSS needs candle close: `true` (set `false` to accept a wick break)
* Max bars purge → MSS `24` (2 hours)
* MSS displacement `0` (off). For example, `1.2` requires the MSS candle's body to be at least 1.2× ATR(14).

**3. Entry (PD arrays)**
* Toggle each type: OB / FVG / Breaker / IFVG
* Zone selection:
  * `Priority`: OB → FVG → Breaker → IFVG
  * `Nearest`: the zone closest to price, which fills most often
  * `BestRR`
* Entry level:
  * `Proximal`: the zone edge
  * `Midpoint`: 50% of the zone
* Min FVG size `2` ticks, OB lookback `5` bars

**4. Risk / Prop firm**
* Contracts `1` (fixed), **or** set *Risk per trade $*. The strategy then sizes contracts from the stop distance (MNQ = $2/point) and caps the size at *Max contracts*.
* Stop placement `SwingPoint` (default), stop buffer `4` ticks
  * `SwingPoint`: buy → below the most recent confirmed 5m swing low under the entry; sell → above the most recent confirmed 5m swing high over the entry. If there is no later swing, this is the sweep low/high.
  * `SweepExtreme`: always beyond the sweep low/high
  * `ZoneDistal`: beyond the far edge of the entry zone
* Min stop `20` ticks (5 points). A swing closer than this to the entry is skipped and an older one is used, so the stop isn't set too tight.
* Target offset `0` ticks. A positive value exits a few ticks **before** the Asia extreme.
* Min R:R `1.5`
* Max stop `200` ticks (50 points). Setups with a wider stop are skipped.
* Breakeven at R `0` (off). For example, `1` moves the stop to entry + 1 tick once price has gone 1R in your favour.

## Prop-firm checklist

* Test it first in **Strategy Analyzer** and **Playback**, then on **Sim101**.
* In Strategy Analyzer, set **Order fill resolution = High (1 minute)**. Otherwise the limit, stop and target fills on 5-minute bars can be optimistic.
* Use **Risk per trade $** so that one loss stays well inside the firm's daily loss limit, including commissions.
* For the live account, keep `Start behavior = Wait until flat`. Do not run a second copy of the strategy on the same account.
* Check that your firm allows automated trading and trading through news. The default cancel time of 07:30 NY avoids having an unfilled order still working into the 08:30 data releases.
* Leave **Log to Output window** on. Every decision (range locked, purge, MSS, zone chosen, why a day was skipped) is printed to the Output window, so you can audit each trade.

## Notes and limitations

* All logic runs on bar close (`Calculate.OnBarClose`) of the 5-minute primary series.
* "Swing" means a fractal pivot, so it needs `Swing strength` bars on each side to confirm. If no confirmed swing exists, the strategy falls back to the extreme of the last few bars before the purge.
* The strategy takes one trade per Asia/London cycle. After a stop-out it does not re-enter the same day.
* This is a starting point for backtesting, not financial advice. Validate it over several months of data, and with your firm's rules, before you run it on a funded account.
