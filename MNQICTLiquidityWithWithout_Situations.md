# MNQICTLiquidityWithWithout – complete note with situations

What the strategy does in every situation it can meet, setup by setup, with worked
examples. All times are **New York time** (India time in brackets, US winter time).
All values are the **default settings**. Prices are examples on MNQ, not real trades.

---

## 1. The strategy in one page

| Item | Rule |
|---|---|
| Market and chart | MNQ, **1-minute** chart, **CME US Index Futures ETH** trading hours |
| Idea | Wait for a **liquidity sweep** of a range, then a **market structure shift (MSS)**, then enter with a **limit order** in the FVG / breaker / IFVG the move left behind |
| Setups | **A** (7–10 range, 5-minute sweep), **B** (8 am candle range, 9 am candle sweep), **C** (10–12 range reversal). Each one trades buy and sell. **Setup B is off by default** |
| Orders | Limit entries only, inside each setup's entry window. SL and TP go in with the entry and **never move**. Setup C trades **2 contracts with two targets** (90 and 250 pts) |
| Daily limits | **2 trades per day** in total, **1 per setup**, one direction at a time |
| End of day | Setup A / B trades flat at **11:59** (22:29 IST), Setup C trades at **15:00** (01:30 IST, next day) |

| Setup | Range | Sweep | MSS from | Order window | Stop | Target |
|---|---|---|---|---|---|---|
| **A** | 7:00–10:00 | 5-min candle 10:00–10:20 closes back inside | 10:00 | **10:00–10:30** | sweep extreme, max **130** | **130** |
| **B** (off by default) | 8 am candle | 9 am candle | 9:30 | **10:00–10:20** | 9 am candle high / low (skip if > 130) | 8 am candle low / high |
| **C** | 10:00–12:00 (live) | each new range high / low | 10:00 | **10:10–11:00** | range high / low, max **100** | 2 contracts: **TP1 90** + **TP2 250** |

![Daily timetable](daily-timetable.png)

---

## 2. Words used in this note

| Word | Meaning |
|---|---|
| **Swing low / high** | A 1-minute candle whose low (high) is beyond the 2 candles before and the 2 after |
| **Sweep extreme** | The furthest price reached beyond the range. It moves if price keeps going |
| **MSS** | A 1-minute candle **body close** through the last swing that formed **before** the sweep extreme (sell: below a swing low; buy: above a swing high) |
| **FVG** | 3-candle gap between the sweep and the MSS. Default entry: **midpoint of the last FVG** |
| **Breaker** | Same-colour candle run at the swing the MSS broke (wick to wick). Used if its **edge** (first touch: its low for a sell, its high for a buy) is deeper in the pullback than the FVG; entry at that edge |
| **IFVG** | Used only if there is no FVG: an old opposite gap that price closed through. Entry at its **starting point** (the edge price reaches first) |
| **Setup side** | Each setup has a BUY side and a SELL side that run separately (A-BUY, A-SELL, …) |

---

## 3. Setup A situations

### A1. Normal sell trade (the main example)

| Time | What happens | Price |
|---|---|---|
| 7:00–10:00 | Range A builds | high **21,000**, low 20,880 |
| 10:05–10:10 | 5-minute candle goes above the range high and **closes back inside** | high **21,020**, close 20,992 → sweep |
| 10:09 | 1-minute candle closes below the last swing low before the sweep high | swing low 20,960, close **20,955** → MSS |
| 10:10 | FVG found between sweep and MSS | FVG 20,975–20,985 → **sell limit 20,980** |
| 10:10 | Stop and target | SL **21,020** (40 pts risk), TP **20,850** (130 pts) |
| 10:14 | Price pulls back to 20,980 | **filled** |
| 10:41 | Price falls to 20,850 | **target hit, +130 pts** |

NinjaScript Output (Print events on):

```
A-SELL: liquidity sweep at 21020
A-SELL: MSS close 20955 through swing 20960
A-SELL: FVG [20975-20985] -> entry 20980 (midpoint) stop 21020 target 20850
place AS1222-1 SELL LIMIT 1 @ 20980 SL 21020 TP 20850 (FVG)
FILLED AS1222-1 @ 20980
CLOSED AS1222-1 @ 20850 (Target) +130.00 pts | total 1 closed, 1 wins, +130.00 pts
A-SELL: done (trade closed: Target)
```

A **buy** is the mirror image: the 5-minute candle goes **below** the range low and closes
back inside, the MSS closes **above** a swing high, SL at the sweep low, TP entry + 130.

### A2–A13. Other Setup A situations

| # | Situation | What the strategy does |
|---|---|---|
| A2 | 5-min candle goes above the range high but **closes above it** | Not a sweep. Waits for a later candle (last one checked starts 10:15) |
| A3 | First sweep happens on the **10:20 candle or later** | Ignored. No Setup A trade on that side today |
| A4 | After the sweep, price makes a **higher high** before the MSS | Sweep extreme moves up to the new high. The stop will be there |
| A5 | After the zone is found but **before the order is sent**, price goes above the sweep high | Starts again: waits for a new MSS from the new high |
| A6 | **No FVG** between sweep and MSS | Uses an **IFVG**, entry at its starting point (A IFVG max stop 130) |
| A7 | No FVG and **no IFVG within 20 bars** of the MSS | A-SELL done for the day: *no FVG/IFVG after MSS* |
| A8 | The whole **breaker** is above the FVG (sell): its low is higher than the FVG top | Entry moves to the **breaker low (edge)** instead of the FVG midpoint |
| A9 | Sweep high **too far**: sweep 21,150, entry 20,980 (170 pts) | SL **capped** at entry + 130 = **21,110**. TP 20,850 |
| A10 | Entry **not reached**; price falls and leaves a **new FVG** 20,935–20,945 | Order **moved once** to 20,940. SL 21,020 (80 pts), TP **20,810** |
| A11 | Price reaches the **target before the fill** | Order cancelled, A-SELL done: *target reached before entry* |
| A12 | **10:30** and the order has not filled | Order cancelled, A-SELL done: *entry window closed* |
| A13 | After that one move, price falls further and leaves a **third FVG** | **No more moves** (max 1): the order stays at the second FVG, 20,940 |

---

## 4. Setup B situations

**Setup B is off by default.** These situations apply only when *Enable Setup B* is ticked
in the strategy settings.

### B1. Normal sell trade

| Time | What happens | Price |
|---|---|---|
| 8:00–9:00 | 8 am candle = range | high **21,000**, low **20,900** |
| 9:20 | 9 am candle goes above the 8 am high | **21,030** → sweep |
| 9:35 | MSS candle closes below the swing low **and inside the 8 am range** | swing 20,980, close **20,975** |
| 9:36 | FVG found | 20,985–20,995 → **sell limit 20,990** |
| 9:36 | Stop and target | SL = 9 am high **21,030** (40 pts), TP = 8 am low **20,900** (90 pts) |
| 10:00 | 9 am candle closed at 20,970 – **inside** the 8 am range | order **sent at 10:00** |
| 10:00–10:20 | Price pulls back to 20,990 | filled, then TP or SL |

Buy is the mirror image: 9 am candle goes below the 8 am low, SL = 9 am low, TP = 8 am high.

### B2–B10. Other Setup B situations

| # | Situation | What the strategy does |
|---|---|---|
| B2 | 9 am candle **does not go beyond** the 8 am range | At 10:00 B is done: *9am candle did not sweep the 8am range* |
| B3 | MSS happens **before 9:30** | That break does not count. Waits for a new swing break after 9:30 |
| B4 | MSS candle **closes outside** the 8 am range | Not counted. Waits for another MSS candle that closes inside |
| B5 | 9 am candle **closes outside** the 8 am range at 10:00 | B done, no order: *9am candle closed outside the 8am range* |
| B6 | 9 am-candle stop **more than 130 pts** from entry (9 am high 21,140, entry 20,990 = 150) | Setup **skipped**: *9am-candle stop 150 pts > 130 - setup ignored* |
| B7 | Price reaches the **8 am low (target) before the fill**, even before 10:00 | **Setup B off for the whole day** (both sides), any B order cancelled |
| B8 | **10:20** and the order has not filled | Order cancelled, B done |
| B9 | 9 am candle sweeps **both** the high and the low | Both B-SELL and B-BUY run; only one direction can have an order at a time (section 6) |
| B10 | Zone found but entry, stop and target leave **no room** (e.g. entry already beyond TP) | No order; keeps looking until the window ends |

B orders **never move** to a new FVG (only A and C do).

---

## 5. Setup C situations

### C1. Normal sell trade (10:10 window, 2 contracts, TP1 90 / TP2 250)

| Time | What happens | Price |
|---|---|---|
| 10:00 | Range C starts building | — |
| 10:12 | New range high (this is C's "sweep") | **21,050** |
| 10:16 | MSS: close below the last swing low before 21,050 | swing 21,010, close **21,005** |
| 10:17 | FVG found → order sent (window 10:10–11:00 is open) | FVG 21,020–21,030 → **sell limit 21,025** |
| 10:17 | Two sell limits at the same price, same stop | SL **21,050** (25 pts) for both |
| 10:17 | Order **a**: 1 contract, target 1 | TP1 **20,935** (90 pts) |
| 10:17 | Order **b**: 1 contract, target 2 | TP2 **20,775** (250 pts) |
| 10:22 | Pullback to 21,025 | **both filled** – counts as **one** trade |
| 10:40 | Price falls to 20,935 | contract **a** closed at TP1, **+90** |
| 10:40 → | Contract **b** keeps running with the **same stop 21,050** | until TP2, SL or **15:00** |
| 11:20 | Price falls to 20,775 | contract **b** closed at TP2, **+250** |

NinjaScript Output (Print events on):

```
C-SELL: FVG [21020-21030] -> entry 21025 (midpoint) stop 21050 target 20935 / 20775
place CS1222-1a SELL LIMIT 1 @ 21025 SL 21050 TP 20935 (FVG)
place CS1222-1b SELL LIMIT 1 @ 21025 SL 21050 TP 20775 (FVG)
FILLED CS1222-1a @ 21025
FILLED CS1222-1b @ 21025
CLOSED CS1222-1a @ 20935 (Target) +90.00 pts | total 1 closed, 1 wins, +90.00 pts
C-SELL: done (trade closed: Target)
CLOSED CS1222-1b @ 20775 (Target) +250.00 pts | total 2 closed, 2 wins, +340.00 pts
```

Possible results of this trade (2 contracts, risk 25 pts each):

| What happens after the fill | Contract a | Contract b | Total |
|---|---|---|---|
| TP1, then TP2 | +90 | +250 | **+340 pts** |
| TP1, then price comes back to the stop | +90 | −25 | **+65 pts** |
| Stop before TP1 | −25 | −25 | **−50 pts** |
| TP1, then 15:00 before TP2 or the stop | +90 | whatever price is at 15:00 | – |

Buy is the mirror image from the range **low** (TP1 = entry + 90, TP2 = entry + 250).

### C2–C10. Other Setup C situations

| # | Situation | What the strategy does |
|---|---|---|
| C2 | Price makes a **new range high** before the order is sent | Starts again from the new high (new MSS needed) |
| C3 | MSS and zone found **before 10:10** | Waits; order sent at 10:10 if the setup is still valid |
| C4 | At 10:10 price is **already through the stop** | Order **not sent**, C-SELL done: *already through the stop - not sent* |
| C5 | Range high **too far**: 21,140, entry 21,025 (115 pts) | SL **capped** at entry + 100 = **21,125** for both contracts. TP1 20,935, TP2 20,775 |
| C6 | Entry not reached, **new FVG** further down | **Both** orders moved together, **once** (stop worked out again with the 100 cap; TP1 90 and TP2 250 from the new entry). A third FVG does not move them again |
| C7 | **11:00** and not filled | **Both** orders cancelled, C done |
| C8 | A breaker exists at the broken swing | Drawn on the chart (orange) even when the entry is the FVG |
| C9 | Target 1 reached **before the fill** | **Both** orders cancelled, C done: *target reached before entry* |
| C10 | *Contracts at target 2* set to **0** | One order only, closing at target 1 (90 pts) |
| C11 | A Setup C contract is **still open at 15:00** | Closed at market: *Time exit* |

---

## 6. Situations between setups (trade management)

| # | Situation | What the strategy does |
|---|---|---|
| M1 | A-BUY order working, B-SELL becomes ready | **B-SELL waits** (one direction at a time). If the buy order is cancelled and B's window is still open, B-SELL is sent |
| M2 | Long from A is open, C-BUY becomes ready | **Allowed** (same direction). It is trade 2 of 2 |
| M3 | Long open, a sell order was working | The sell order is **pulled** and goes back to ready; resent when flat if its window is open |
| M4 | A-BUY and B-BUY orders both working | Both count toward the 2-trade limit, so **C cannot send** an order even if ready |
| M5 | The **2nd trade fills** | All other working orders are cancelled: *max trades per day reached* |
| M6 | A trade from Setup A **closes** | The other A side is done (**1 trade per setup**) |
| M7 | **11:59** / **15:00** | Open Setup A and B trades closed at market at 11:59, Setup C trades at 15:00 (*Time exit*) |
| M8 | Target and stop **never move** | No trailing, no break-even. Exit only at TP, SL or the flatten time (11:59 A / B, 15:00 C) |
| M9 | Contracts **more than 1** and the entry fills partly | Position tracked as one trade; the unfilled rest is cancelled at the window end or at exit |
| M10 | NinjaTrader **ignores** an order | *not accepted by NinjaTrader - setup stays ready*; tried again on a later bar |
| M11 | Strategy **enabled during the session** | Working orders are matched to live orders; any without one are resent |
| M12 | A position is somehow **still open the next day** | Closed at the next bar. NinjaTrader's exit on session close also protects |

### Example morning with all three setups (Setup B turned on)

| Time | Event | Trades today |
|---|---|---|
| 10:00 | A-BUY order sent at 20,940 | 0 |
| 10:05 | B-SELL ready – **waits** (buy order working) | 0 |
| 10:12 | A-BUY **filled** | 1 |
| 10:20 | B window closes – B-SELL done without a trade | 1 |
| 10:25 | C-BUY order sent (same direction allowed) | 1 |
| 10:31 | C-BUY **filled** (2 contracts, one trade) – nothing else can be sent today | 2 |
| 10:40 | A-BUY hits TP **+130** | 2 |
| 10:55 | C-BUY contract a hits TP1 **+90** | 2 |
| 11:30 | C-BUY contract b hits TP2 **+250** | 2 |

---

## 7. Situations you handle in NinjaTrader

| Situation | What to do |
|---|---|
| Installing or updating | Copy `MNQICTLiquidityWithWithout.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`, open the NinjaScript Editor, press **F5** |
| Error **CS0101 "already contains a definition"** | Two files hold the same strategy. Keep only one copy in the Strategies folder |
| You updated the file but the chart still uses old values | Saved settings stay on a running strategy. **Remove and re-add** it, or change the values in its settings |
| Strategy does nothing | Check the chart is **1-minute** MNQ with **ETH** hours (Setup A needs bars from 7:00) |
| Holiday or short session | If a range has no bars, that setup simply does not trade that day |
| India time changes in March / November | Nothing to do: the strategy converts from your NinjaTrader time zone. IST times are 1 hour earlier in US summer |
| Backtest looks too good | Turn **Is fill limit on touch** off and compare; use High order fill resolution for accuracy |

---

## 8. Settings that matter most (defaults)

| Group | Setting | Default |
|---|---|---|
| Setup A | Range / sweep / entry window | 0700–1000 / 1000–1020 / 1000–1030 |
| Setup A | Target / max stop (FVG, breaker) / max stop (IFVG) | 130 / 130 / 130 |
| Setup A / C | Max entry moves (first FVG → second FVG) | **1** / **1** |
| Setup B | Enable Setup B | **off** |
| Setup B | 8 am range / 9 am sweep / MSS from / entry window | 0800–0900 / 0900–1000 / 0930 / 1000–1020 |
| Setup B | Max stop (skip if wider) | 130 |
| Setup C | Range / entry window | 1000–1200 / **1010–1100** |
| Setup C | Max stop / target 1 / target 2 | **100 / 90 / 250** |
| All | Flatten time (A/B and C) | 1159 / **1500** |
| All | Max trades per day / per setup | 2 / 1 |
| All | Contracts (A, B, C) | 1 / 1 / **2** (1 at target 1 + 1 at target 2) |
| All | Swing strength / bars to find a zone | 2 / 20 |
| All | FVG entry / IFVG entry / breaker entry | Midpoint / Starting point / **Edge** |

Times are typed as HHMM (1010 = 10:10).
