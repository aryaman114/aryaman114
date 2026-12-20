# IctOpeningRangeStrategy: NinjaTrader 8 strategy

The **ICT opening range** model turned into fixed rules, for **MNQ** and **MGC** on prop firm accounts. It trades **buys and sells** on a **1-minute** chart. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

The rules come from the *Master ICT Opening Ranges* guide (the five 30-minute opening ranges, the raid → MSS → first FVG framework, standard deviation targets and its list of what invalidates a setup), rewritten as exact rules a bot can follow.

## The idea

An opening range is a 30-minute window. The algorithm uses it to set the session's **high, low, midpoint (CE)** and **opening price**, to leave **fair value gaps**, and to **raid the stops** above or below before the real move. *The manipulation comes first, the real move after.*

So the bot does not buy the first break of the range high. It waits for that break to **fail**: the raid takes the liquidity, price shifts structure the other way with displacement, and the bot enters on the retrace into the fair value gap, aiming at the range's standard deviation projections.

## Which range

| Instrument | Range (Auto) | Orders | Flat by |
|---|---|---|---|
| **MNQ / NQ** | **AM session 9:30–10:00** (the guide's strongest range for indices) | 10:00–11:00 | 12:00 |
| **MGC / GC** | **NY kill zone 7:00–7:30** (the guide's range that covers every market, metals included) | 7:30–9:30 | 10:30 |

You can also choose **London** (1:30–2:00, orders 2:00–4:00, flat 5:00), **PM session** (13:30–14:00, orders 14:00–15:10, flat 15:50) or **Custom** times.

## How it trades

| Step | Rule |
|---|---|
| 1. Range | Marks the 30-minute range: **open, high, low, CE (midpoint), quadrants**, the **1st presented FVG** and the **standard deviation projections** (±0.5 to ±2.5 range sizes beyond the high / low). A range smaller or larger than the limits (auto: MNQ 15–250 points, MGC 2–40) means no trades that day (choppy or wild). |
| 2. Raid | Price must **take liquidity** first. While the range forms: the **high / low of the hour before the range**. After the range: the **range high / low** (a false breakout / turtle soup). Taking a **high** sets up a **sell**, taking a **low** sets up a **buy**. The highest high (lowest low) after the raid is the **raid extreme**. |
| 3. MSS | A candle **closes** through the last swing that formed before the raid extreme (below a swing low for a sell, above a swing high for a buy). A swing is a candle whose high (low) is beyond the 2 candles on each side. No MSS within 30 bars → reset. |
| 4. Displacement FVG | A **fair value gap in the trade direction** made by a **displacement candle** (body ≥ 1.5 × the average body of the last 20 candles), formed after the raid extreme, found by 3 bars after the MSS. No such FVG → reset (*no displacement / weak FVG*). |
| 5. Entry | **Limit order at the FVG edge** price reaches first on the retrace (or at its midpoint, a setting). It is sent only inside the order window and **not in a news blackout** (2 minutes either side of 8:30 and 10:00 by default). |
| 6. Stop | Beyond the **raid extreme** + a buffer (auto: MNQ 1 point, MGC 0.3), at least the minimum stop (auto: MNQ 8 points, MGC 1.5). |
| 7. Target | The **first projection that pays at least 2R**, in order: range low / high, then −0.5, −1, −1.5, −2, −2.5 SD for a sell (+ for a buy). If none within 2.5 SD pays 2R, the trade is skipped. A fixed-R target is also available. |
| 8. Exit | Target or stop, or **flat** at the flatten time. Optional: stop to breakeven at 1R (off by default). |

**Cancelled / reset** (the side waits for a new raid beyond the day's extreme):

* price makes a **new extreme** beyond the raid (back to the MSS step, the raid is still running)
* a candle **closes through the far side of the FVG** (failed)
* price reaches the **target before the fill**
* price is already through the stop when the order would go in
* the order window ends (that side is done for the day)

## Prop firm risk rules (your settings)

| Rule | Default |
|---|---|
| **Risk per trade** | **$200.** Contracts = $200 ÷ (stop distance + 1 tick slippage, × point value, + $1 commission), up to **10** contracts. If 1 contract already risks more, the trade is skipped. |
| **Daily loss limit** | **$400.** A trade never risks more than what is left before the limit, and trading stops for the day when it is reached. After one full loss (about −$200) the next trade is sized to the ~$200 left. |
| **After a win** | **Stop for the day.** |
| **Max trades a day** | **2** |
| **One position at a time** | the other side waits while an order or position is open |
| **No-trade dates** | list FOMC / CPI / NFP days (`2027-01-13, 2027-01-28`) and the bot sits them out |

MNQ is $2 a point, MGC $10 a point. Example: an MNQ stop of 19 points costs (19 + 0.25) × $2 + $1 = $39.50 a contract, so $200 buys **5 contracts** ($197.50 at risk).

**Not tracked by the bot:** your firm's **trailing drawdown** and contract limits. Keep "Max contracts" at or below your firm's limit and watch the trailing drawdown yourself. The daily limit counts only this strategy's trades: running it on MNQ and MGC at the same time gives **each** its own $400.

## Example

![Setup example](setup-example.png)

*A scripted MNQ sell day from the test bench (made-up prices; times are bar close times, as in NinjaTrader). Price **raids** the liquidity above the hour before the range and runs to 21025 (the range high). A **displacement** candle breaks the swing low at 21005 (**MSS**) and leaves an **FVG** (21007–21020). The range ends at 10:00: high 21025, low 20995, so −1 SD is 20965. Entry 21007 (FVG edge), stop 21026, risk 19 points, so the first projection paying 2R is **−1 SD 20965**. Five contracts risk $197.50. The order waits out the 10:00 news blackout, goes in at 10:02, fills at 10:06 and reaches the target at 10:30 (**+$415**); then the bot stops for the day.*

## On the chart

| Drawing | What it shows |
|---|---|
| Grey box, **no border**, *OR high / OR low* labels | The range, from its first candle to the flatten time (it grows live while the range forms) |
| Pink dashed *OR CE*, grey dotted quadrants, gold dotted *OR open* | The range levels inside the box |
| Grey dotted *±0.5 … ±2.5 SD* | Standard deviation projections (the targets) |
| Blue dashed *Liquidity* | High / low of the hour before the range |
| Grey dotted *Midnight open* | The midnight opening price |
| Blue box *1st P.FVG* | The first displacement FVG made inside the range |
| Orange ▼ / blue ▲ *Raid* | The raid extreme of the sell / buy side |
| Aqua line *MSS* | The swing the MSS closed through |
| Gold box *FVG* | The entry FVG |
| Gold / red / green lines | **Entry** (with contracts), **stop**, **target** (with its SD name) |
| Green / red dashed verticals | Order window start / end, flatten time |
| Status note, top left | Each side's step, trades and P&L today, $ left before the loss limit, last event |

Attempts that never became a trade are removed; each trade's drawings stay.

## Install

1. Copy `IctOpeningRangeStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **1-minute** chart: **MNQ** with the *CME US Index Futures ETH* trading hours, or **MGC** with the *CME Metals ETH* (or *Nymex Metals*) trading hours. Use ETH (24-hour) hours so the midnight open and the hour before the range are on the chart.
4. **Strategies → IctOpeningRangeStrategy**, check the settings, choose the **Sim101** account, and enable it.

## Settings

| Group | Setting | Default |
|---|---|---|
| 1. Session | Opening range | Auto (MNQ → AM 9:30, MGC → NY kill zone 7:00) |
| | Custom range / orders / flatten times | 0930–1000 / 1000–1100 / 1200 |
| | Liquidity before the range (minutes) | 60 |
| | News times / blackout (minutes each side) | 0830,1000 / 2 |
| | No-trade dates | (empty) |
| 2. Setup | Min / max range size (points, 0 = auto) | 0 / 0 |
| | Swing strength | 2 |
| | Swing for the MSS: max bars before the raid | 30 |
| | Max bars from the raid to the MSS | 30 |
| | Displacement: body × average body / average of bars | 1.5 / 20 |
| | Min FVG size (ticks) | 2 |
| | Bars after the MSS to find the FVG | 3 |
| | Entry at | FVG edge (or FVG midpoint) |
| | Bias filter | Off (or Midnight open) |
| 3. Exits | Stop buffer / min stop (points, 0 = auto) | 0 / 0 |
| | Target | Standard deviation (or Fixed RR) |
| | Min reward : risk / furthest SD / fixed RR | 2.0 / 2.5 / 2.0 |
| | Stop to breakeven at R (0 = off) | 0 |
| 4. Risk | Risk per trade ($, 0 = fixed contracts) | 200 |
| | Fixed contracts / max contracts | 1 / 10 |
| | Daily loss limit / daily profit target ($, 0 = off) | 400 / 0 |
| | Max trades per day | 2 |
| | Stop for the day after a win | on |
| | Commission per contract (round trip) / slippage (ticks), for sizing | 1.00 / 1 |
| 5. Display | Print events, show drawings, show SD projections | on |

With **Print events** on, the NinjaScript Output window shows every step: range, raid, MSS, FVG, order, fill, exit with P&L, and the reason anything was skipped.

## Finding out whether it makes money

Nobody can know that before testing. The rules here are a starting point, not a proven edge. Test it like this before using an evaluation account:

1. **Strategy Analyzer**, 1-minute MNQ (then MGC), at least **12 months**, with commission set to your firm's. Look at the **profit factor** (want > 1.3), **max drawdown** (must fit your firm's limit) and the **worst day** (should not reach $400).
2. Try **one change at a time** and keep what helps on **both** halves of the data (e.g. 2025 and 2026), not just one:
   * **Bias filter: Midnight open** (the guide's premium / discount idea)
   * **Entry at: FVG midpoint**
   * **Min reward : risk 1.5 or 3**
   * **Breakeven at 1R**
   * the **PM session** for MNQ, the **AM session** for MGC
3. Run the chosen settings on **Sim101** for 2–4 weeks and check that live fills look like the backtest.
4. Only then put it on an evaluation account, and **add FOMC / CPI / NFP dates** to *No-trade dates* each month.

Avoid over-tuning: settings that look perfect on one year usually fail on the next.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as **C# 5** against a stand-in for the NinjaTrader API (`tests/NtStub.cs`), and a bar-by-bar test engine (`tests/TestRunner.cs`) ran it:

* **the scripted day above**, checking the exact entry, stop, target, contracts, order time, fill and P&L;
* **39 runs of 8 weeks of made-up 1-minute data** (MNQ and MGC, every session, and setting variants), checking every order, fill and exit: orders and fills only inside the window and after the range, none in the news blackout, stop and target on the right side, target ≥ 2R, risk ≤ $200 and ≤ the $ left before the $400 limit, nothing after the loss limit or after a win, at most 2 trades a day, flat by the flatten time. All passed. A deliberately broken news blackout was caught by these checks.

To rerun: install Mono, then from this folder
`mcs -langversion:5 -r:System.Xml.dll -r:System.Core.dll -out:test.exe IctOpeningRangeStrategy.cs tests/NtStub.cs tests/TestRunner.cs && mono test.exe`
(`mono test.exe --dump chart.json` then `python3 tests/draw_chart.py chart.json setup-example.png` redraws the image).

Made-up prices say nothing about whether it makes money. If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
