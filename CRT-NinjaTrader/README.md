# CRT Strategy (4H) for NinjaTrader 8 — XAUUSD (Gold)

This is an automated **Candle Range Theory (CRT)** strategy on the **4H** candle, tuned for **XAUUSD (gold)**. It trades both the buy model and the sell model.

* **Point = 1.00 of price** (e.g. 2650.00 → 2651.00).
* **Size is in lots:**
  * On spot / CFD gold (XAUUSD), 1 lot = **100 oz** (setting *Units per lot*), in steps of **0.01 lot**.
  * On gold futures (GC, MGC), 1 lot = 1 contract.

File: [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs)
TradingView version with the same rules: [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. How the strategy trades

| Step | Rule |
|---|---|
| Range candle | The 4H candle that starts at your **time box** (start hour, minute, **AM/PM**). Its high and low include the wicks. |
| Sweep candle | The next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL**, target = range low. **Low swept → BUY**, target = range high. Otherwise the setup is ignored. |
| MSS | Looked for on the **5 minute and the 15 minute** candles separately. The **sweep point** is the candle that made the sweep candle's high (sell) or low (buy). The **MSS level** is the **first 3-candle swing to the left** of it. A candle **closing beyond** that level is the MSS. |
| Entry | During the **next 4H candle**, a limit order at the **breaker block** if there is one, otherwise at the **first FVG** (price rules below). Breaker on **both 5m and 15m** → the one with the **smaller stop loss** (same for the FVG). |
| Better level later | The 15m MSS often confirms after the 5m one. If a better zone appears while the limit is **still unfilled**, the order is cancelled and placed again there, with the lots worked out again. Examples: a 15m breaker with a smaller stop, or a breaker when the order sits on an FVG. The new orders are named `CRT3-2_A1`, ... |
| Stop loss | The sweep candle **high (sells) / low (buys)**, plus an optional buffer. |

### Entry price rules

**Breaker block:** the run of **consecutive** down-close candles (sells) or up-close candles (buys) at the swing the MSS broke. Its size is the highest high minus the lowest low of those candles.

| Breaker size | Limit order |
|---|---|
| **≤ 6 points** | **Middle of the wick** price touches first. For a sell that is the **lower wick**: halfway between the block's low and the lowest candle body. For a buy it is the **upper wick**: halfway between the block's high and the highest candle body. |
| bigger | The **0.5 level** of the whole block. |

**FVG:** the **first** FVG of the move from the sweep point to the MSS. It must be in the premium half of that move for sells, or the discount half for buys.

| FVG size | Limit order |
|---|---|
| **≤ 4 points** | **At the touch**: the edge price reaches first. That is the **bottom** of the FVG for sells and the **top** for buys. |
| bigger | **Just before the midpoint**, by 15% of the FVG height: below the midpoint for sells, above it for buys. |

Each level must also pass these checks:
* It is beyond 50% of the range.
* It is inside the stop.
* Price has not already traded back to it.

Every zone is drawn per timeframe (`BB 5m`, `BB 15m`, `FVG 5m` ...) as a box with a **0.5 middle line** and a price label. The order price is shown as an aqua line.

### Position size (lots)

**Risk per trade ($)** (default $300):

> risk per lot step = (entry − stop) × point value × units per step

Lot steps (0.01 lot) are added one at a time while the **total** risk fits within Risk per trade and the size within **Max lots** (default 1.00). If not even 0.01 lot fits, there is no trade.

Example, sell on XAUUSD. Point value is $1 per oz, so 0.01 lot (1 oz) loses $1 per point:

| Level | Entry | Stop | Risk per 0.01 lot | Lots for $300 |
|---|---|---|---|---|
| 5m breaker wick 0.5 (block 4.5 pts) | 2646.00 | 2680.25 | $34.25 | 0.08 |
| 15m breaker 0.5 (block 45.5 pts) | 2652.50 | 2680.25 | $27.75 | **0.10** ← smaller stop, used |

With `EntryModel = BreakerAndFvg`, the lots are split between the breaker and the FVG instead. Steps alternate between the two levels.

**Fixed 1/2-lot rules** are still available as an option (`Position size mode = FixedRules`). With 1 lot = 100 oz, those $300 / $215 limits rarely allow a trade on XAUUSD.

### Exits

* **Lots booked at 50% (%)** (default 50%): that share of the lots at each level takes profit at **50% of the range**. The rest run to the **opposite end**. A 0.01-lot trade runs to the opposite end.
* When price reaches 50% of the range, or a 50% target fills, the stops of all open lots move to **breakeven**, and unfilled entry orders are cancelled.
* Unfilled limits are also cancelled at the end of the entry candle, at the end of the session, or if 50% is reached before any of them fills.

---

## 2. Install in NinjaTrader 8

1. If you installed an earlier version, delete **`MnqCrtStrategy.cs`** from `Documents\NinjaTrader 8\bin\Custom\Strategies\`, and replace `CrtStrategy.cs` with this one.
2. **New → NinjaScript Editor**, then press **F5**.
3. Open an **XAUUSD** chart (from a broker connection that offers spot gold), or GC / MGC futures, with at least **10 days** loaded. Any minute chart works, because the strategy builds its own 5m / 15m candles. **5 minute** bars show the drawings best.
4. Right-click the chart → **Strategies** → add **CrtStrategy**, set the parameters, use **Sim101** first, tick **Enabled**, then click **OK**.
5. **New → NinjaScript Output** shows the size setup (`Size: 1 lot = 100 units ...`) and every decision: setup, the 5m / 15m MSS, breaker, FVG, the entry rule used (`15m Breaker 0.5` ...), order moves, lots, orders and exits.

The strategy adds a **1 minute** series by itself. Don't set *Order Fill Resolution = High* in the Strategy Analyzer.

---

## 3. Settings

### 1. CRT Range (Time Box)

| Setting | Default | Meaning |
|---|---|---|
| Time box time zone | NewYork | NewYork, Chicago, London, India, or your NinjaTrader clock. |
| Range start – hour / minute / AM-PM | 2 : 00 AM | **2:00 AM** range → **6–10 AM** sweep → **10 AM–2 PM** entry (New York). |
| Only the time-box candle | true | `false` = every 4H candle is checked. |

### 2. LTF Entry (MSS + Breaker / FVG)

| Setting | Default | Meaning |
|---|---|---|
| **Lower timeframes** | **FiveAndFifteen** | `FiveAndFifteen`, `FiveOnly`, `FifteenOnly`. The 5m / 15m candles are built from the 1 minute series. |
| Swing strength | 1 | 1 = 3-candle swing. |
| **Entry model** | **BreakerElseFvg** | Breaker if present, else FVG. Also `BreakerAndFvg` (split), `BreakerOnly`, `FvgOnly`. |
| Min FVG size (points) | 0.2 | Smaller gaps are ignored. |
| FVG touch entry: max FVG size (points) | **4** | FVG this size or smaller → limit at the touch. |
| Bigger FVG: entry before midpoint (% of FVG) | 15 | For bigger FVGs. 0 = exactly at the midpoint. |
| Breaker wick entry: max breaker size (points) | **6** | Breaker this size or smaller → limit at the middle of its wick. |
| Stop buffer (points) | 0 | Extra distance beyond the sweep candle high/low. |

### 3. Risk & Position Size

| Setting | Default | Meaning |
|---|---|---|
| Position size mode | RiskPerTrade | `RiskPerTrade` or `FixedRules`. |
| Risk per trade ($) | 300 | Maximum total loss if the stop is hit. |
| Units per lot | 100 | oz per lot on spot / CFD gold (ignored on futures). |
| Lot step | 0.01 | Smallest lot increment (ignored on futures). |
| Max lots | 1 | Upper limit for one trade. |
| Lots booked at 50% (%) | 50 | Share of lots that take profit at 50% of the range. |
| Fixed rules: max total risk for 2 lots / max risk per lot ($) | 300 / 215 | FixedRules mode only. |
| Breakeven offset (points) | 0 | 0 = stop exactly at entry. |
| Cancel if 50% hit before fill | true | |
| Allowed direction | Both | Both / LongOnly / ShortOnly. |

### 4. Session / 5. Display

| Setting | Default |
|---|---|
| Flatten before weekend (Friday 4:45 PM New York) | on |
| Show drawings / Print log | on / on |
| CRT range box colour, Sweep candle box colour, Box fill opacity | DodgerBlue, Orange, 10% |
| Breaker block colour, FVG colour, Breaker / FVG fill opacity | MediumPurple, Goldenrod, 25% |
| Show 0.5 middle lines | on |
| **Breaker 0.5 line colour, FVG 0.5 line colour, 0.5 line width, 0.5 line style** | **MediumPurple, Goldenrod, 1, Dash** |
| MSS line colour, width, text (+ timeframe), text size | Magenta, 2, "MSS", 11 |

---

## 4. Before going live

1. Run it in the **Strategy Analyzer** on several months of XAUUSD data. Read the Output log for a few trades and check them against how you would trade them by hand.
2. Run it in **Playback** with drawings on, to see the breaker / FVG zones, their middle lines and the order prices.
3. Run it **live on Sim101** for a couple of weeks before any real account. Start small.

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
