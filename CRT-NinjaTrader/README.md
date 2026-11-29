# CRT Strategy for NinjaTrader 8 — MGC / GC

Marks every CRT range, decides whether it is a **VALID** or **INVALID** CRT (printed in the NinjaScript Output window, not on the chart), and **trades the valid ones** (setting *Place trades*, on by default).

File: [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs)

TradingView version (older rules, with entries): [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. Range candles

| Range mode | Which candles are ranges |
|---|---|
| **Ict2AmOnly** (default) | **Only the 2 AM 4H candle**: **2:00–6:00 AM New York**. The next candle is 6:00–10:00 AM. |
| IctFutures4H | Every 4H candle of the CME day for MGC / GC: 6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York. |
| Custom | **Your own candle**: start and end time (hour, minute, AM/PM), once a day. |

Each range candle gets a box with **`Range 02:00`** (its start time) on it. When the next candle (same length) closes, the range gets its **status**. The status is printed in the Output window only; nothing is written under the range.

## 2. Status of each range (Output window)

| Status | When |
|---|---|
| **VALID CRT - SELL - 15m MSS** | The next candle went **above the range high**, came back, and **closed inside the range**. While that candle was still open, a **15m candle closed below the first 3-candle swing low** to the left of the high (the MSS). |
| **VALID CRT - BUY - 15m MSS** | The same the other way round: below the range low, closed back inside, a 15m candle closed above the swing high. |
| **INVALID CRT - next candle did not take the range high or low** | The next candle stayed inside the range (an inside candle). |
| **INVALID CRT - next candle took both the high and the low** | It went above the high **and** below the low. |
| **INVALID CRT - next candle took the high but closed outside the range** | It went above the high and **closed above it** (or below the low and closed below it). |
| **INVALID CRT - no MSS on 15m inside the next candle** | It took one side and closed inside, but **no 15m candle** broke the swing before it closed. A 5m MSS does not count. |

**Example, ICT 4H:** the 2 AM candle is the range. The 6 AM candle takes its high, closes back inside at 10 AM, and at 9:15 a 15m candle closed below the swing low. The 2 AM range is a **VALID CRT - SELL - 15m MSS**. If that 15m close had come only at 10:15, after the 6 AM candle closed, it would be **INVALID CRT - no MSS on 15m inside the next candle**.

For a **valid CRT** it also draws:
* the sweep candle box with `CRT SELL` / `CRT BUY`;
* the **MSS line** (`MSS 15m`);
* the range high, low and 50% lines;
* the sweep high / low line.

An invalid range keeps only its box (turn *Show invalid ranges* off to remove those too). The status box at the top left shows the working order or open trade, and the last trade's result.

## 3. Entry

| | Rule |
|---|---|
| When | **As soon as the 15m MSS happens** inside the next candle, the CRT counts as valid and **one limit order** is placed. The bot does not wait for that candle to close. |
| Where | The first zone found, in this order: **1. 15m breaker block → 2. 5m breaker block → 3. 15m FVG → 4. 5m FVG**. A breaker block is used before an FVG. If there is no 15m FVG after the MSS, the **5m FVG is the backup**. |
| Breaker block | The run of consecutive opposite-colour candles at the swing the MSS broke. Block **≤ 6 points** → middle of the wick price touches first. Bigger → its **0.5** level. |
| FVG | The **first FVG** of the move from the sweep to the MSS (premium half for sells, discount half for buys). FVG **≤ 4 points** → at the touch. Bigger → **just before its midpoint**. |
| Checks | The entry must be beyond 50% of the range, inside the stop, and not traded yet. |
| Stop / target | Stop = the **range high** (sell) / **range low** (buy), plus *Stop buffer* (default 0 points). Target = the **opposite end of the range**. A zone beyond the stop cannot be used: for a sell, a breaker / FVG **above the range high** is skipped and the next zone in the order is taken. If none is left, there is no trade (`no breaker block / FVG to enter (… entry is beyond the stop)`). |
| Size | Risk of 1 contract = stop distance × $ per point. **≤ $160 → 2 contracts**. **≤ $200 → 1 contract**. **More than $200 → 1 contract, target 1:1** (target at the same distance as the stop). On MGC ($10 a point): 16 points → 2 contracts, 20 points → 1 contract. |
| Waiting | The order waits for the retracement. It is **cancelled if the target is reached first**, if it is **not filled within 6 hours** of the MSS, at the force-close time, or if the next candle closes outside the range. |
| Breakeven | When price reaches **50% of the range**, the stop moves to the entry price. |
| One at a time | While a trade is open, a new valid CRT gets `no entry: another CRT trade is still open`. |

The Output window logs every step, for example:
* `CRT1: SELL LIMIT 2 contracts @ 2652.5 (15m breaker 0.5), SL 2665.0, TP 2600.0 …`;
* then `CRT1: entry filled 2/2 @ 2652.5`;
* then `CRT1: TP hit @ 2600.0 (+$1050.00)`, `stopped at breakeven`, `SL hit`, `Force close 4:45 PM …` or `order cancelled: target reached before the retracement`.

The status box at the top left shows the working order or open trade, and the last trade's result.

On the chart: the zone box (`BB 15m` / `FVG 5m` …), and the entry (cyan), stop (red) and target (green) lines.

## 4. Force close

Every day at the **force-close time** (default **4:45 PM New York**, before the CME daily close at 5 PM), a working order is cancelled and any open position is closed. *Flatten before weekend* (Friday 4:45 PM New York) is still there too.

---

## 5. Install in NinjaTrader 8

1. Copy **`CrtStrategy.cs`** to `Documents\NinjaTrader 8\bin\Custom\Strategies\`. If you installed **`CrtDrawings.cs`** before, delete it from `...\Custom\Indicators\`.
2. **New → NinjaScript Editor**, then press **F5**.
3. Open an **MGC or GC** chart (any minute timeframe) with at least **10 days** loaded. Right-click → **Strategies** → add **CrtStrategy**, tick **Enabled**, then click **OK**.

## 6. Settings

| Group | Setting | Default |
|---|---|---|
| 1. CRT Range | **Range mode** | **Ict2AmOnly** (or IctFutures4H / Custom) |
| | Time zone | NewYork (custom range and force close) |
| | Custom range start / end – hour / minute / AM-PM | 2:00 AM / 6:00 AM (Custom mode only) |
| | Allowed direction | Both |
| 2. CRT Confirmation (MSS) | MSS timeframe (minutes) | 15 |
| | 2nd timeframe for breaker / FVG (minutes) | 5 (entry zones only, not used for the MSS) |
| | Swing strength | 1 (= 3-candle swing) |
| 3. Entry & Size | **Place trades** | **on** |
| | Order expiry (hours after the MSS) | 6 |
| | **Stop buffer (points)** | **0** (stop exactly at the range high / low) |
| | 2 contracts if stop ≤ / 1 contract if stop ≤ ($ per contract) | 160 / 200 (above: 1 contract, target 1:1) |
| | Breakeven at 50% of the range | on |
| 4. Force Close / Session | **Force close** / time | **on / 4:45 PM** |
| | Flatten before weekend | on |
| 5. Display | Show drawings / **Show invalid ranges** / Print log | on / on / on |
| | Range box, sweep box colour, fill opacity | DodgerBlue, Orange, 10% |
| | MSS line colour, width, text, text size | Magenta, 2, "MSS", 11 |
| | Breaker block / FVG colour | MediumPurple / Goldenrod |
| 6. Diagnostics | Trace orders (debug) / Send test order when live | off / off |

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
