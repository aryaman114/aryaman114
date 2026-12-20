# IctOpeningRangeStrategy: NinjaTrader 8 strategy

The **ICT opening range** model turned into fixed rules, for **MNQ** and **MGC** on prop firm accounts. It covers **six opening ranges**: the guide's five plus **Asia**. Each range can be **switched on or off**, its **times changed**, and it trades **buys and sells** (or buy only / sell only). It runs on a **1-minute** chart. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

The rules come from the *Master ICT Opening Ranges* guide (the five 30-minute opening ranges, the raid → MSS → first FVG framework, standard deviation targets and its list of what invalidates a setup), rewritten as exact rules a bot can follow.

## The idea

An opening range is a 30-minute window. The algorithm uses it to set the session's **high, low, midpoint (CE)** and **opening price**, to leave **fair value gaps**, and to **raid the stops** above or below before the real move. *The manipulation comes first, the real move after.*

So the bot does not buy the first break of the range high. It waits for that break to **fail**: the raid takes the liquidity, price shifts structure the other way with displacement, and the bot enters on the retrace into the fair value gap, aiming at the range's standard deviation projections. A raid of the **high** gives a **sell**, a raid of the **low** gives a **buy**: every range watches both sides at once.

## The six ranges

| Range | Range | Orders | Flat by | Auto | From the guide |
|---|---|---|---|---|---|
| **Asia** | 20:00–20:30 (the evening before) | 20:30–22:00 | 23:00 | off | Not one of the guide's five ranges (it only uses the Asia kill zone low as a target). Added with ICT's usual Asia timing: the 20:00 open and the 20:00–22:00 Asia kill zone. Change the times if you use a different Asia window. |
| **Midnight** | 00:00–00:30 | 03:00–05:00 | 06:00 | off | Sets the day's blueprint; London trades off it, mostly after 3 AM |
| **London** | 01:30–02:00 | 02:00–04:00 | 05:00 | off | First real move of the day; 3:30 AM is the sweet spot |
| **NY kill zone** | 07:00–07:30 | 07:30–09:30 | 10:30 | **on for MGC / GC** | The one range that covers every market, metals included |
| **AM session** | 09:30–10:00 | 10:00–11:00 | 12:00 | **on for MNQ / NQ** | The strongest range of the day for indices |
| **PM session** | 13:30–14:00 | 14:00–15:10 | 15:50 | off | Sets up the afternoon and the move into the close |

For **every** range you can set:

* **On / Off / Auto / Chart only.** Auto keeps your earlier choice: AM for MNQ, NY kill zone for MGC. **Chart only** draws the range and its notes (sweeps, projections reached) but never trades it: trade only AM and still see when it takes the London or Midnight high. Chart-only ranges do not change the trading.
* **Direction:** **Both** (buys and sells), **Buy only** or **Sell only**.
* **Range start, range end, orders from, orders until, flatten time** (HHMM, New York). Times must run in order: range start < range end ≤ orders until ≤ flatten. If not, that range switches itself off and says so in the Output window.

The ranges work on their own, at the same time if their windows overlap. They **share** the risk rules: **one position at a time**, **max trades a day**, **stop after a win** and the **daily loss limit** count all ranges together. Each range's trades carry its own name (**ICT AM Long**, **ICT LOR Short**, …), so the Strategy Analyzer's trade list shows which range made or lost money.

The trading day starts at **18:00 New York** (the CME open), as at most prop firms, so the daily P&L and trade count reset there. **Asia is the first range of the trading day**: an Asia trade on Sunday evening counts toward Monday's trades and Monday's $400 limit. The *midnight open* bias filter does nothing for Asia trades (the midnight open comes later).

## How it trades

| Step | Rule |
|---|---|
| 1. Range | Marks the 30-minute range: **open, high, low, CE (midpoint), quadrants**, the **1st presented FVG** and the **standard deviation projections** (±0.5 to ±2.5 range sizes beyond the high / low). A range smaller or larger than the limits means no trades from that range that day (choppy or wild). Auto limits: MNQ 15–250 points (Asia, Midnight and London 6–150), MGC 2–40 (Asia, Midnight and London 1–30). |
| 2. Raid | Price must **take liquidity** first. While the range forms: the **high / low of the hour before the range**. After the range: the **range high / low** (a false breakout / turtle soup). Taking a **high** sets up a **sell**, taking a **low** sets up a **buy**. The highest high (lowest low) after the raid is the **raid extreme**. |
| 3. MSS | A candle **closes** through the last swing that formed before the raid extreme (below a swing low for a sell, above a swing high for a buy). A swing is a candle whose high (low) is beyond the 2 candles on each side. No MSS within 30 bars → reset. |
| 4. Displacement FVG | A **fair value gap in the trade direction** made by a **displacement candle** (body ≥ 1.5 × the average body of the last 20 candles), formed after the raid extreme, found by 3 bars after the MSS. No such FVG → reset (*no displacement / weak FVG*). |
| 5. Entry | **Limit order at the FVG edge** price reaches first on the retrace (or at its midpoint, a setting). It is sent only inside that range's order window and **not in a news blackout** (2 minutes either side of 8:30 and 10:00 by default). |
| 6. Stop | Beyond the **raid extreme** + a buffer (auto: MNQ 1 point, MGC 0.3), at least the minimum stop (auto: MNQ 8 points, MGC 1.5). |
| 7. Target | The **first projection of that range that pays at least 2R**, in order: range low / high, then −0.5, −1, −1.5, −2, −2.5 SD for a sell (+ for a buy). If none within 2.5 SD pays 2R, the trade is skipped. A fixed-R target is also available. |
| 8. Exit | Target or stop, or **flat** at that range's flatten time. Optional: stop to breakeven at 1R (off by default). |

**Cancelled / reset** (the side waits for a new raid beyond the range's extreme):

* price makes a **new extreme** beyond the raid (back to the MSS step, the raid is still running)
* a candle **closes through the far side of the FVG** (failed)
* price reaches the **target before the fill**
* price is already through the stop when the order would go in
* the range's order window ends (that side is done for the day)

## Prop firm risk rules (your settings)

| Rule | Default |
|---|---|
| **Risk per trade** | **$200.** Contracts = $200 ÷ (stop distance + 1 tick slippage, × point value, + $1 commission), up to **10** contracts. If 1 contract already risks more, the trade is skipped. |
| **Daily loss limit** | **$400**, all ranges together. A trade never risks more than what is left before the limit, and trading stops for the day when it is reached. After one full loss (about −$200) the next trade is sized to the ~$200 left. |
| **After a win** | **Stop for the day** (all ranges). |
| **Max trades a day** | **2**, all ranges together |
| **One position at a time** | while one range has an order or position, the others wait |
| **No-trade dates** | list FOMC / CPI / NFP days (`2027-01-13, 2027-01-28`) and the bot sits them out |

MNQ is $2 a point, MGC $10 a point. Example: an MNQ stop of 19 points costs (19 + 0.25) × $2 + $1 = $39.50 a contract, so $200 buys **5 contracts** ($197.50 at risk).

With several ranges on, **max 2 trades a day** and **stop after a win** mean the first ranges of the day (Asia, Midnight, London) often use up the day before the AM range opens. Raise *Max trades per day* or turn *Stop after a win* off if you want every range to get its chance. The $400 daily limit always stays.

**Not tracked by the bot:** your firm's **trailing drawdown** and contract limits. Keep "Max contracts" at or below your firm's limit and watch the trailing drawdown yourself. The daily limit counts only this strategy's trades: running it on MNQ and MGC at the same time gives **each** its own $400.

## Example

![Setup example](setup-example.png)

*A scripted MNQ sell day from the test bench (made-up prices; times are bar close times, as in NinjaTrader). The AM range is marked as a **box** (high to low, no border) between the **9:30 and 10:00 vertical lines**. The notes show the AM low being swept after the range, the −0.5 and −1.0 SD projections being reached, and the trade's result. Price **raids** the liquidity above the hour before the AM range and runs to 21025 (the range high). A **displacement** candle breaks the swing low at 21005 (**MSS**) and leaves an **FVG** (21007–21020). The range ends at 10:00: high 21025, low 20995, so −1 SD is 20965. Entry 21007 (FVG edge), stop 21026, risk 19 points, so the first projection paying 2R is **−1 SD 20965**. Five contracts risk $197.50. The order waits out the 10:00 news blackout, goes in at 10:02, fills at 10:06 and reaches the target at 10:30 (**+$415**); then the bot stops for the day. A buy is the mirror image: a raid of the low, an MSS up, a bullish FVG, targets above.*

## Notes on the chart (emoji)

Small emoji notes that mark where a range level was hit. Each note box sits **on the price level** that was taken or reached (the range high / low, the SD level, the trade's exit price), over the candle where it happened, with a short **dotted line in the note's colour** marking that level 6 candles each side. Two notes at the same price on one candle stack just below each other. Ranges set to **On** or **Chart only** get notes. By default they are **emoji only** (no text, small light box) so they do not get in the way of reading the chart; the level they sit on and the dotted line show which range's level it was. Switch to **Compact** to add the range name, or **Detailed** for prices too.

| Emoji only (default) | Compact | Detailed | When |
|---|---|---|---|
| 🔺 | 🔺AM high | 🔺 AM high swept 21025.00 | Price trades above a range's high (first time, after the range is done) |
| 🔻 | 🔻LOR low | 🔻 LOR low swept 20995.00 | Price trades below a range's low |
| 🎯 | 🎯AM -1.0 | 🎯 AM -1.0 SD 20965.00 | Price reaches one of a range's projections (±0.5 to ±2.5 SD), first time each |
| ✅ | ✅AM +415 | ✅ AM sell target 20965.00 +415.00 $ | A trade closed at its target (or in profit) |
| ❌ | ❌PM -198 | ❌ PM buy stop 20988.50 -197.50 $ | A trade closed at its stop with a loss |
| ⏹ | ⏹ASIA +42 | ⏹ ASIA buy flatten 21012.25 +42.00 $ | A trade closed at the flatten time |

Range names: **ASIA**, **MOR** (Midnight), **LOR** (London), **NYKZ** (NY kill zone), **AM**, **PM**. In settings group 14: *Note position* **At the price level** (default) or **At the candle** (above its high / below its low, no level line); *Note level line* length (6 candles each side, 0 = none); *Note style* **Emoji only** (default), **Compact** or **Detailed** (with prices); each note type on / off (sweeps, SD reached, trade results); box opacity (25 %), text size (8) and colours.

By default notes run until the end of the trading day, so you see, for example, the AM session sweeping the London high. Turn *Notes until the end of the day* off to stop each range's notes at its flatten time.

NinjaTrader charts draw emoji with the note font (*Segoe UI Emoji* by default); depending on your Windows and NinjaTrader version they can show in one colour rather than full colour. The box colour of each note type tells them apart either way.

![Note boxes](notes-example.png)

*Left: the emoji-only notes on the scripted day (made-up prices), placed from the strategy's own drawing calls. Right: every note type in its default colour. Drawn in a browser with colour emoji, so close to NinjaTrader's look but not a NinjaTrader screenshot. The example chart further up shows the notes as plain symbols (▲ ▼ ◎ ✔) because that image is drawn without an emoji font.*

## On the chart

Every label starts with the range's short name: **ASIA**, **MOR** (Midnight), **LOR** (London), **NYKZ**, **AM**, **PM**. **Everything can be turned on or off and recoloured** in the settings groups 11–14 (below).

| Drawing | What it shows | Settings |
|---|---|---|
| Grey box, **no border**, *high / low* labels | The range from its high to its low, **over the range candles only** (not extended); it grows live while the range forms | on / off, colour, opacity; labels on / off, colour |
| Grey dashed verticals | **Range start** and **range end** | on / off, colour, line style |
| Blue dashed *liquidity* | High / low of the hour before the range | on / off, colour, line style |
| Grey dotted *Midnight open* | The midnight opening price | on / off, colour, line style |
| Pink dashed *CE*, grey dotted quadrants, gold dotted *open* | **Off** by default; extended to the flatten time when on | on / off, a colour each |
| Grey dotted *±0.5 … ±2.5 SD* | **Off** by default; extended to the end of the order window when on. The target line always shows which projection it is | on / off, colour, line style |
| Blue box *1st P.FVG* | The first displacement FVG made inside the range | on / off, colour, opacity |
| Orange ▼ / blue ▲ *raid* | The raid extreme of the sell / buy side | on / off, sell colour, buy colour |
| Aqua line *MSS* | The swing the MSS closed through | on / off, colour |
| Gold box *FVG* | The entry FVG | on / off, colour, opacity |
| Gold / red / green lines | **Entry** (range, side, contracts), **stop**, **target** (with its SD name) | on / off, a colour each, prices on / off |
| Green / red dashed verticals | Order window start (when it is not the range end) / end, flatten time | on / off, window colour, flatten colour |
| Emoji notes | See above | compact / detailed, on / off per type, a colour per type, box opacity, text size, text colour, font |
| Status note | Trades and P&L today, $ left before the loss limit, one line per range: its times and each side's step (or *chart only*) | on / off, position, text size, colour |

All lines share one **Line width** setting. Text colours set to **Transparent** use the chart's own text colour (readable on dark and light charts). Attempts that never became a trade are removed; each trade's drawings stay.

## Install

1. Copy `IctOpeningRangeStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile. (If an older version is there, replace it; old saved settings of this strategy will not carry over.)
3. Open a **1-minute** chart: **MNQ** with the *CME US Index Futures ETH* trading hours, or **MGC** with the *CME Metals ETH* (or *Nymex Metals*) trading hours. Use ETH (24-hour) hours: the Asia, Midnight and London ranges, the midnight open and the hour before each range need them.
4. **Strategies → IctOpeningRangeStrategy**, set the ranges you want (groups 01–06), check the risk settings, choose the **Sim101** account, and enable it.

## Settings

| Group | Setting | Default |
|---|---|---|
| 01. Asia range | On / Off / Auto / Chart only, direction | Auto (off), Both |
| | Range, orders, flatten | 2000–2030, 2030–2200, 2300 |
| 02. Midnight range | On / Off / Auto / Chart only, direction | Auto (off), Both |
| | Range, orders, flatten | 0000–0030, 0300–0500, 0600 |
| 03. London range | On / Off / Auto / Chart only, direction | Auto (off), Both |
| | Range, orders, flatten | 0130–0200, 0200–0400, 0500 |
| 04. NY kill zone range | On / Off / Auto / Chart only, direction | Auto (on for MGC / GC), Both |
| | Range, orders, flatten | 0700–0730, 0730–0930, 1030 |
| 05. AM session range | On / Off / Auto / Chart only, direction | Auto (on for MNQ / NQ), Both |
| | Range, orders, flatten | 0930–1000, 1000–1100, 1200 |
| 06. PM session range | On / Off / Auto / Chart only, direction | Auto (off), Both |
| | Range, orders, flatten | 1330–1400, 1400–1510, 1550 |
| 07. All ranges | Liquidity before the range (minutes) | 60 |
| | News times / blackout (minutes each side) | 0830,1000 / 2 |
| | No-trade dates | (empty) |
| 08. Setup | Min / max range size (points, 0 = auto) | 0 / 0 |
| | Swing strength | 2 |
| | Swing for the MSS: max bars before the raid | 30 |
| | Max bars from the raid to the MSS | 30 |
| | Displacement: body × average body / average of bars | 1.5 / 20 |
| | Min FVG size (ticks) | 2 |
| | Bars after the MSS to find the FVG | 3 |
| | Entry at | FVG edge (or FVG midpoint) |
| | Bias filter | Off (or Midnight open) |
| 09. Exits | Stop buffer / min stop (points, 0 = auto) | 0 / 0 |
| | Target | Standard deviation (or Fixed RR) |
| | Min reward : risk / furthest SD / fixed RR | 2.0 / 2.5 / 2.0 |
| | Stop to breakeven at R (0 = off) | 0 |
| 10. Risk | Risk per trade ($, 0 = fixed contracts) | 200 |
| | Fixed contracts / max contracts | 1 / 10 |
| | Daily loss limit / daily profit target ($, 0 = off) | 400 / 0 |
| | Max trades per day (all ranges) | 2 |
| | Stop for the day after a win | on |
| | Commission per contract (round trip) / slippage (ticks), for sizing | 1.00 / 1 |
| 11. Display | Print events, show drawings (all), line width | on, on, 1 |
| | Label text size / box opacity / text colour | 9 / 30 % / Transparent (= chart text) |
| | Status note: show, position, text size, text colour | on, top left, 10, Transparent |
| 12. Chart: ranges | Range box: show, colour, opacity | on, Gray, 20 % |
| | Range start / end lines: show, colour, style | on, Gray, Dash |
| | Range high / low prices: show, colour | on, Crimson |
| | Liquidity before the range: show, colour, style | on, DodgerBlue, Dash |
| | Midnight open: show, colour, style | on, Gray, Dot |
| | CE / quadrants / open (extended): show, colours | off, HotPink / DimGray / Goldenrod |
| | SD projections (extended): show, colour, style | off, SlateGray, Dot |
| | 1st presented FVG: show, colour, opacity | on, CornflowerBlue, 20 % |
| 13. Chart: setups and trades | Raid markers: show, sell colour, buy colour | on, Orange, DodgerBlue |
| | MSS: show, colour | on, Aqua |
| | Entry FVG: show, colour, opacity | on, Gold, 25 % |
| | Entry / stop / target lines: show, colours, prices on lines | on, Gold / Red / LimeGreen, on |
| | Order window / flatten lines: show, colours | on, LimeGreen / Red |
| 14. Chart: notes | Notes: show, until the end of the day | on, on |
| | Sweeps: show, high colour, low colour | on, Orange, DodgerBlue |
| | SD reached: show, colour | on, Gold |
| | Trade results: show, win colour, loss colour | on, LimeGreen, Red |
| | Note position / level line (candles each side) | At the price level (or At the candle) / 6 |
| | Note style | Emoji only (or Compact with the range name, or Detailed with prices) |
| | Note box opacity / text size / text colour / font | 25 % / 8 / Transparent / Segoe UI Emoji |

With **Print events** on, the NinjaScript Output window shows every step, with the range's name: range, raid, MSS, FVG, order, fill, exit with P&L, and the reason anything was skipped.

## Finding out whether it makes money

Nobody can know that before testing. The rules here are a starting point, not a proven edge. Test it like this before using an evaluation account:

1. **Strategy Analyzer**, 1-minute MNQ (then MGC), at least **12 months**, with commission set to your firm's.
2. **Test one range at a time** (that range On, the others Off) and look at its **profit factor** (want > 1.3), **max drawdown** (must fit your firm's limit) and **worst day** (should not reach $400). Keep only the ranges that hold up on **both** halves of the data (e.g. 2025 and 2026). Then turn the good ones on together.
3. For each good range, try **one change at a time**: **Direction** (some ranges may only work one way), **Bias filter: Midnight open**, **Entry at: FVG midpoint**, **Min reward : risk 1.5 or 3**, **Breakeven at 1R**, or nearby times. Keep what helps on both halves, not just one.
4. Run the chosen settings on **Sim101** for 2–4 weeks and check that live fills look like the backtest.
5. Only then put it on an evaluation account, and **add FOMC / CPI / NFP dates** to *No-trade dates* each month.

Avoid over-tuning: settings that look perfect on one year usually fail on the next.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as **C# 5** against a stand-in for the NinjaTrader API (`tests/NtStub.cs`), and a bar-by-bar test engine (`tests/TestRunner.cs`) ran it:

* **the scripted day above**, checking the exact entry, stop, target, contracts, order time, fill and P&L;
* **the chart settings**: each on / off, colour, opacity, line style and width changes only its own drawing, colours save and load, the notes appear where expected (AM low swept, −0.5 and −1.0 SD reached, the trade result; no note for levels never reached), each note sits on its price (AM low 20995, −1.0 SD 20965, the exit 20965 stacked under it) with its 6-candle level line, *At the candle* and a 0-candle line work, emoji-only notes have no text, compact notes stay short and the detailed style adds the prices, and turning drawings off gives the same orders and P&L;
* **87 runs of 8 weeks of made-up 1-minute data** (MNQ and MGC): each range alone (Asia included), all six together, AM with the others chart only (same trades as AM alone), all off, buy only, sell only, mixed directions, changed times and the other setting variants. Every order, fill and exit was checked: only from ranges that are on and in the allowed direction, inside that range's window and after its range, none in the news blackout, stop and target on the right side, target ≥ 2R, risk ≤ $200 and ≤ the $ left before the $400 limit, nothing after the loss limit or after a win, never two positions at once, at most the max trades a day, flat by the range's flatten time. All passed, and the default MNQ and MGC results are the same as before the extra ranges were added. Deliberately broken versions (no news blackout, a sell-only range that still buys, Auto treated as On) were caught.

To rerun: install Mono, then from this folder
`mcs -langversion:5 -r:System.Xml.dll -r:System.Core.dll -out:test.exe IctOpeningRangeStrategy.cs tests/NtStub.cs tests/TestRunner.cs && mono test.exe`
(`mono test.exe --dump chart.json` then `python3 tests/draw_chart.py chart.json setup-example.png` redraws the example chart; `python3 tests/draw_notes.py chart.json notes.html` and `node tests/shoot.js notes.html notes-example.png` redraw the note boxes).

Made-up prices say nothing about whether it makes money. If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
