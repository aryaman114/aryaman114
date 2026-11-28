# CRT Strategy (4H) for NinjaTrader 8

This is an automated **Candle Range Theory (CRT)** strategy on the **4H** candle. It trades both the buy model and the sell model.
It works on **whatever instrument you put it on** (MNQ, NQ, ES, CL, GC, FX, ...). Tick size and point value come from the instrument.

File: [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs)
TradingView version with the same rules: [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. How the strategy trades

```
 Candle 1: RANGE (4H)   Candle 2: SWEEP (4H)            Candle 3: ENTRY (5 / 15 min chart)
 (your time box)        must take ONE end and           MSS -> limit orders at breaker 0.5 and FVG 0.5
                        close back inside the range
 ┌──────────┐            ╷  <- sweeps high (sell)
 │  high    │ ─ ─ ─ ─ ─ ─│─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─   stop = candle 2 high
 │          │          ┌─┴─┐
 │   50%    │ ─ ─ ─ ─ ─│   │─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─   TP1 (partial) + breakeven trigger
 │          │          │   │ <- closes inside
 │  low     │ ─ ─ ─ ─ ─└───┘─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─ ─   final target (opposite end)
 └──────────┘
```

| Step | Rule |
|---|---|
| Range candle | The 4H candle that starts at your **time box** (start hour, minute, **AM/PM**). Its high and low include the wicks. |
| Sweep candle | The next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL**, target = range low. **Low swept → BUY**, target = range high. If there is no sweep, both ends are swept, or it closes outside the range, the setup is ignored. |
| MSS | On the 5/15 min chart, the **sweep point** is the candle that made the sweep candle's high (sell) or low (buy). The **MSS level** is the **first 3-candle swing to the left** of it. A candle **closing beyond** that level is the MSS. It can print inside the sweep candle or the entry candle. |
| Entry | During the **next 4H candle**, the strategy places limit orders at the **breaker block 0.5** level and at the **first FVG 0.5** level. **If both are present, the contracts are split between the two.** |
| Stop loss | The sweep candle **high (sells) / low (buys)**, plus an optional buffer. |

### Breaker block and FVG

* **Breaker block:** the run of **consecutive** down-close candles (sells) or up-close candles (buys) at the swing the MSS broke, not just one candle. Its zone runs from the highest high to the lowest low of those candles, wicks included. The entry is the **0.5 level** of that zone.
* **FVG:** the **first** FVG of the move from the sweep point to the MSS. It must lie in the premium half of that move for sells, or the discount half for buys. The limit sits **just before the FVG midpoint** so it fills a little earlier: **above** the midpoint for buys, **below** it for sells. The default is 15% of the FVG height (setting *FVG entry: before midpoint*).
* Both are drawn on the chart as boxes with a dashed **0.5 middle line** and a price label (e.g. `BB 0.5  20099.75`, `FVG 0.5  20124.00`).
* Each entry level must also pass these checks:
  * It is above 50% of the range for sells (below for buys).
  * It is inside the stop.
  * Price has not already traded back to it.

### Position size (contracts / lots)

**Risk per trade ($)** (default `$300`). For each level:

> risk per contract = (entry − stop) × point value

Contracts are added one at a time, alternating between the two levels (the one price reaches first goes first). This continues while the **total** risk stays within Risk per trade, up to **Max contracts**. If not even one contract fits, there is no trade.

Example on MNQ ($2 per point), sell:

| Level | Entry | Stop | Risk per contract |
|---|---|---|---|
| Breaker 0.5 (2-candle zone 20097.75–20105.25) | 20101.50 | 20130.25 | 28.75 pts = $57.50 |
| FVG (20122.25–20125.75, midpoint 20124.00) − 15% | 20123.50 | 20130.25 | 6.75 pts = $13.50 |

With $300 risk that gives **4 contracts at the breaker and 5 at the FVG** (total risk $297.50).

**Fixed 1/2-lot rules** are still available as an option (`Position size mode = FixedRules`):
* 2 lots if both together risk ≤ $300 (one per level when both are present).
* Otherwise 1 lot if it risks ≤ $215.
* Otherwise no trade.

### Exits

* **Contracts booked at 50% (%)** (default 50%): that share of the contracts at each level takes profit at **50% of the range**. The rest run to the **opposite end** of the range. A 1-contract trade always runs to the opposite end.
* When price reaches 50% of the range, or a 50% target fills, the stops of all open contracts move to **breakeven** (their own entry price ± offset). Any entry orders that have not filled are cancelled.
* Unfilled limits are also cancelled at the end of the entry candle, at the end of the session, or if 50% is reached before any of them fills.

---

## 2. Install in NinjaTrader 8

1. **If you installed an earlier version, delete `MnqCrtStrategy.cs`** from `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. Copy `Strategies/CrtStrategy.cs` into that folder.
3. **New → NinjaScript Editor**, then press **F5** to compile.
4. Open a chart of your instrument on **5 minute** (or 15 minute) bars, with the instrument's full (ETH) trading hours and at least **10 days** loaded.
5. Right-click the chart → **Strategies** → add **CrtStrategy**, set the parameters, use account **Sim101** first, tick **Enabled**, then click **OK**.
6. **New → NinjaScript Output** shows the log: every setup, MSS, breaker, FVG, size calculation, order and exit, with the reason.

The strategy adds a **1 minute** series by itself. Don't set *Order Fill Resolution = High* in the Strategy Analyzer, because NinjaTrader doesn't allow it for strategies that add a series.

---

## 3. Settings

### 1. CRT Range (Time Box)

| Setting | Default | Meaning |
|---|---|---|
| Time box time zone | NewYork | Time zone of the time box (NewYork, Chicago, London, India, or your NinjaTrader clock). |
| Range start – hour / minute / AM-PM | 2 : 00 AM | Start of the 4H range candle. **2:00 AM** range → **6–10 AM** sweep → **10 AM–2 PM** entry. |
| Only the time-box candle | true | `false` = every 4H candle (grid anchored at your time box) is checked. |

### 2. LTF Entry (MSS + Breaker / FVG)

| Setting | Default | Meaning |
|---|---|---|
| Swing strength | 1 | Candles on each side of a swing. 1 = 3-candle swing. |
| Entry model | BreakerAndFvg | `BreakerAndFvg` (limits at both levels, contracts split), `BreakerOnly`, `FvgOnly`. |
| Min FVG size (ticks) | 2 | Smaller gaps are ignored. |
| FVG entry: before midpoint (% of FVG) | 15 | The FVG limit sits this % of the FVG height before its midpoint (above it for buys, below it for sells). 0 = exactly at the midpoint. |
| Stop buffer (ticks) | 0 | Extra ticks beyond the sweep candle high/low. |

### 3. Risk & Position Size

| Setting | Default | Meaning |
|---|---|---|
| Position size mode | RiskPerTrade | `RiskPerTrade` (automatic contracts) or `FixedRules` (old 1/2-lot rules). |
| Risk per trade ($) | 300 | Maximum total loss if the stop is hit. |
| Max contracts | 10 | Upper limit for one trade. |
| Contracts booked at 50% (%) | 50 | Share of contracts that take profit at 50% of the range. |
| Fixed rules: max total risk for 2 lots ($) | 300 | FixedRules mode only. |
| Fixed rules: max risk per lot ($) | 215 | FixedRules mode only. |
| Breakeven offset (ticks) | 0 | 0 = stop exactly at entry. |
| Cancel if 50% hit before fill | true | Cancel the limits if price reaches 50% before any fills. |
| Allowed direction | Both | Both / LongOnly / ShortOnly. |

### 4. Session

| Setting | Default | Meaning |
|---|---|---|
| Flatten before weekend | true | Friday 4:45 PM New York: cancel entries and close the position. Turn it **off** for markets that trade at the weekend. |

### 5. Display

| Setting | Default |
|---|---|
| Show drawings / Print log | on / on |
| CRT range box colour, Sweep candle box colour, Box fill opacity | DodgerBlue, Orange, 10% |
| Breaker block colour, FVG colour, Breaker / FVG fill opacity | MediumPurple, Goldenrod, 25% |
| Show 0.5 middle lines | on (dashed line + price label on the breaker and FVG) |
| MSS line colour, MSS line width, MSS text, MSS text size | Magenta, 2, "MSS", 11 |

---

## 4. Before going live

1. Run it in the **Strategy Analyzer** on several months of data for your instrument. Read the Output log for a few trades and check them against how you would trade them by hand.
2. Run it in **Playback** with drawings on, to see the boxes, MSS, breaker / FVG middle lines and orders on the chart.
3. Run it **live on Sim101** for a couple of weeks before any real account. Start small.

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
