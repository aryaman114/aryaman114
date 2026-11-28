# CRT Strategy (4H) for NinjaTrader 8 — Gold futures (GC / MGC)

This is an automated **Candle Range Theory (CRT)** strategy on the **4H** candle for **gold futures** (GC, MGC). It trades both the buy model and the sell model.

* **Point = 1.00 of price** (e.g. 2650.0 → 2651.0).
* **Size = whole futures contracts**, worked out from **Risk per trade ($)**, up to **Max contracts** (default **2**).

| $ per point | GC: $100 per contract, MGC: $10 per contract |
|---|---|
| Example: $300 risk, 28.75-point stop | GC: $2,875 per contract → **no trade**. MGC: $287.50 → **1 contract** (runs to the opposite end, breakeven at 50%). |
| Exits | **All contracts** target the opposite end of the range. No partial booking. The stop moves to breakeven when price reaches 50% of the range. |

The first lines in the NinjaScript Output window show the size setup, for example `Size: whole futures contracts, max 2. 1 contract = $10 per point`.

CFD gold (XAUUSD in lots) is handled by the **TradingView version**. NinjaTrader cannot send orders to MetaTrader CFD brokers.

Files:
* [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs): the strategy.
* [`Indicators/CrtDrawings.cs`](Indicators/CrtDrawings.cs): shows the strategy's drawings on your other charts (5m, 15m, 4H ...).
TradingView version with the same rules: [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. How the strategy trades

| Step | Rule |
|---|---|
| Range candle | The 4H candle that starts at your **time box** (start hour, minute, **AM/PM**). Its high and low include the wicks. |
| Sweep candle | The next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL**, target = range low. **Low swept → BUY**, target = range high. Otherwise the setup is ignored. |
| MSS | **Only the 15 minute MSS allows an entry** (setting *MSS only on 15m*). The **sweep point** is the candle that made the sweep candle's high (sell) or low (buy). The **MSS level** is the **first 3-candle swing to the left** of it. A **15m candle closing beyond** that level is the MSS. The 5m MSS is still tracked, but only to find **backup zones**. It does not trigger a trade and is not drawn. |
| Entry | After the 15m MSS, during the **next 4H candle**, one limit order at the first zone found in this order:<br>1. **15m breaker block**<br>2. 5m breaker block<br>3. 15m FVG<br>4. 5m FVG<br>The price rules are below. Setting *Timeframe priority = SmallerStop* uses the zone with the smaller stop instead of 15m first. |
| Better level later | If a zone higher in that order appears while the limit is **still unfilled** (for example a 15m FVG one candle later), the order is cancelled and placed again there, with the contracts worked out again. The new orders are named `CRT3-2_A2`, ... |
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

### Position size (contracts)

**Risk per trade ($)** (default $300):

> risk of 1 contract = (entry − stop) × $ per point of the contract

Contracts are added one at a time while the **total** risk fits within Risk per trade, up to **Max contracts** (default 2). If even 1 contract risks too much, there is no trade. The log says so, for example `no trade - risk for the smallest size (1 contract) $287.50 is more than Risk per trade $200.00`.

Example, sell on MGC ($10 per point), Risk per trade $600, after the 15m MSS:

| Level | Entry | Stop | Risk of 1 contract | Contracts |
|---|---|---|---|---|
| 15m breaker 0.5 (block 45.5 pts) | 2652.5 | 2680.2 | $277 | **2** ← 15m first, used |
| 5m breaker wick 0.5 (block 4.5 pts) | 2646.0 | 2680.2 | $342 | backup only |

With `EntryModel = BreakerAndFvg`, the contracts are split between the breaker and the FVG instead, alternating between the two levels.

**Fixed rules** are still available (`Position size mode = FixedRules`): 2 contracts if the total risk is ≤ $300, else 1 contract if ≤ $215, else no trade. They never go above Max contracts.

### Exits

* **All contracts** have their target at the **opposite end of the range**. There is no partial booking.
* When price reaches **50% of the range**, the stop of all open contracts moves to **breakeven**, and unfilled entry orders are cancelled.
* Unfilled limits are also cancelled at the end of the entry candle, at the end of the session, or if 50% is reached before any of them fills.

---

## 2. Install in NinjaTrader 8

1. Copy **`CrtStrategy.cs`** to `Documents\NinjaTrader 8\bin\Custom\Strategies\` and **`CrtDrawings.cs`** to `Documents\NinjaTrader 8\bin\Custom\Indicators\`. If you installed an earlier version, delete **`MnqCrtStrategy.cs`** from the Strategies folder.
2. **New → NinjaScript Editor**, then press **F5**.
3. Open a **GC or MGC** futures chart with at least **10 days** loaded. Any minute chart works, because the strategy builds its own 5m / 15m candles. **5 minute** bars show the drawings best.
4. Right-click the chart → **Strategies** → add **CrtStrategy**, set the parameters, use **Sim101** first, tick **Enabled**, then click **OK**.
5. **New → NinjaScript Output** shows the size setup (`Size: whole futures contracts, max 2 ...`) and every decision: setup, the 15m (and backup 5m) MSS, breaker, FVG, the entry rule used (`15m Breaker 0.5` ...), order moves, contracts, orders and exits.

The strategy adds a **1 minute** series by itself. Don't set *Order Fill Resolution = High* in the Strategy Analyzer.

### Drawings on the 5 minute, 15 minute and 4H charts

NinjaTrader lets a strategy draw only on the chart it runs on. To see the same drawings on your other charts:

1. Run **CrtStrategy on one chart only**, for example the 5 minute chart. Running it on several charts would place several trades.
2. Open your **15 minute** and **4H** charts of the **same instrument**, right-click → **Indicators** → add **CrtDrawings**.

Each chart then shows everything the strategy draws, and follows it live:
* the CRT range box, the sweep candle box, and the range high / low / 50% lines;
* the 15m MSS line (`MSS 15m`);
* the breaker blocks and FVGs of both timeframes, with their 0.5 lines;
* the entry, stop and target lines;
* the *no entry* labels and the status box.

The indicator does not trade. The drawings are shared per instrument, for example all MGC charts. The setting **Share drawings (CrtDrawings indicator)** (Display group) turns this off. If you enable the strategy while the market is closed, the indicator charts fill in with the next price tick, or press F5.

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
| Lower timeframes | FiveAndFifteen | `FiveAndFifteen`, `FiveOnly`, `FifteenOnly`. The 5m / 15m candles are built from the 1 minute series. |
| **MSS only on 15m** | **true** | Entry only after the 15m MSS. The 5m MSS gives backup zones only. `false` = the 5m or the 15m MSS. |
| **Timeframe priority** | **FifteenMinuteFirst** | 15m breaker / FVG before the 5m one. `SmallerStop` = the one with the smaller stop. |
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
| **Max contracts** | **2** | Upper limit for one trade. |
| Fixed rules: max total risk for 2 contracts, max risk per contract ($) | 300 / 215 | FixedRules mode only. |
| Breakeven offset (points) | 0 | 0 = stop exactly at entry. |
| Cancel if 50% hit before fill | true | |
| Allowed direction | Both | Both / LongOnly / ShortOnly. |

### 4. Session / 5. Display

| Setting | Default |
|---|---|
| Flatten before weekend (Friday 4:45 PM New York) | on |
| Show drawings / Print log / Share drawings (CrtDrawings indicator) | on / on / on |
| Trace orders (debug) / Send test order when live (group 6. Diagnostics) | off / off |
| CRT range box colour, Sweep candle box colour, Box fill opacity | DodgerBlue, Orange, 10% |
| Breaker block colour, FVG colour, Breaker / FVG fill opacity | MediumPurple, Goldenrod, 25% |
| Show 0.5 middle lines | on |
| **Breaker 0.5 line colour, FVG 0.5 line colour, 0.5 line width, 0.5 line style** | **MediumPurple, Goldenrod, 1, Dash** |
| MSS line colour, width, text (+ timeframe), text size | Magenta, 2, "MSS", 11 |

---

## 4. Why did the bot not take a CRT?

Every confirmed CRT that ends without a trade prints **one line starting with `NO ENTRY`** in the NinjaScript Output window. The same reason is shown as a grey label on the chart and as `Last:` in the status box at the top left. The most common reasons:

| Message (shortened) | What it means / what to do |
|---|---|
| *(no `CRT confirmed` line at all)* | The bot only uses the 4H candle that starts at the **time box** (default **2:00 AM New York**, so the sweep is 6–10 AM and the entry 10 AM–2 PM). A CRT on any other 4H candle is ignored. Check *Time box time zone* and *Range start*, or set **Only the time-box candle = false** to check every 4H candle. Candles that don't sweep, or that close outside the range, print `setup ignored`. |
| `no 15m MSS - needed a 15m close below …` | No 15m candle closed beyond the 15m MSS level during the entry 4H candle. A 5m MSS alone is not enough. |
| `price traded beyond the sweep candle high (the stop) before an entry` | The sweep high/low was taken out before an order was placed. |
| `no usable breaker / FVG (…)` | The zones were already traded back into, are not beyond 50% of the range, or there were none. The text in brackets lists each one. |
| `risk for the smallest size (1 contract) $… is more than Risk per trade` | Even the smallest size risks too much. This is common on **GC** with $300 risk. Use MGC, or raise *Risk per trade*. |
| `limit order(s) … not filled - entry window closed` / `price reached 50% of the range before any limit filled` | The order was placed, but price never came back to it in time. |
| `another CRT trade was still open` | Only one CRT trade at a time. |
| `rejected or ignored by NinjaTrader` / `ORDER REJECTED` | Turn on **Trace orders (debug)** (Display group) to see NinjaTrader's reason. Common causes: the account or connection is not live, or the order size is below the broker's minimum. |

**Quick health check:**
1. Open **New → NinjaScript Output**. At start-up the bot prints the time box on *your NinjaTrader clock*, for example `range 12:30 PM-4:30 PM ... on your NinjaTrader clock`. After that it prints one line for every 4H candle that closes, so you can see it is running.
2. When it switches to live it prints `===== LIVE on account Sim101, ... =====` and what it is doing, for example waiting for a setup, or holding a position from the history.
3. Turn on **Send test order when live** (group *6. Diagnostics*) and enable the strategy again. A tiny BUY LIMIT 5% below the price is sent and cancelled one minute later. `TEST ORDER is Working at the broker` means orders reach the market. `TEST ORDER REJECTED: ...` gives the broker's reason. Turn the option off again afterwards.
4. Check the **Account** in the strategy settings. On **Sim101** the orders only appear in NinjaTrader (Orders / Executions tabs), never at your broker.
5. **Instrument:** this version trades futures contracts only (GC / MGC). NinjaTrader cannot place trades on a MetaTrader (MT4 / MT5) CFD account. For CFD gold, use the TradingView version.

Also check:
* The strategy must be **Enabled**, and its row in **Control Center → Strategies** must be **green**. **Yellow** means *waiting until flat*: the strategy is holding a trade from the historical bars and will place live orders only after that virtual trade closes.
* If you switch the bot on while a limit order from the historical bars is still working, the bot now checks that the order reached the broker. If it didn't, the bot sends it again (`strategy is now live - … sending them now`).

## 5. Before going live

1. Run it in the **Strategy Analyzer** on several months of GC / MGC data. Read the Output log for a few trades and check them against how you would trade them by hand.
2. Run it in **Playback** with drawings on, to see the breaker / FVG zones, their middle lines and the order prices.
3. Run it **live on Sim101** for a couple of weeks before any real account. Start small.

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
