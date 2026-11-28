# CRT Strategy for NinjaTrader 8 — MGC / GC

**This version marks CRT ranges only. It does not place trades** (no entry rule yet).

File: [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs)

TradingView version (older rules, with entries): [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. Range candles

| Range mode | Which candles are ranges |
|---|---|
| **IctFutures4H** (default) | **Every 4H candle of the CME day** for MGC / GC: **6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM** New York. |
| Custom | **Your own candle**: start and end time (hour, minute, AM/PM), once a day. |

Each range candle gets a box with **`Range 02:00`** (its start time) on it. Underneath it says **`waiting for the next candle`**. When the next candle (same length) closes, that line changes to the range's **status**.

## 2. Status under each range

| Status | When |
|---|---|
| **VALID CRT - SELL - 15m MSS** | The next candle went **above the range high**, came back, and **closed inside the range**. While that candle was still open, a **15m candle closed below the first 3-candle swing low** to the left of the high (the MSS). |
| **VALID CRT - BUY - 15m MSS** | The same the other way round: below the range low, closed back inside, a 15m candle closed above the swing high. |
| **VALID CRT - … - 5m MSS (backup)** | There was no 15m MSS inside the next candle, but there was a **5m MSS**. |
| **INVALID CRT - next candle did not take the range high or low** | The next candle stayed inside the range (an inside candle). |
| **INVALID CRT - next candle took both the high and the low** | It went above the high **and** below the low. |
| **INVALID CRT - next candle took the high but closed outside the range** | It went above the high and **closed above it** (or below the low and closed below it). |
| **INVALID CRT - no MSS on 15m or 5m inside the next candle** | It took one side and closed inside, but there was **no MSS** before it closed. |

**Example, ICT 4H:** the 2 AM candle is the range. The 6 AM candle takes its high, closes back inside at 10 AM, and at 9:15 a 15m candle closed below the swing low. The 2 AM range shows **VALID CRT - SELL - 15m MSS**. If that 15m close had come only at 10:15, after the 6 AM candle closed, the bot checks 5m. With no 5m MSS either, it shows **INVALID CRT - no MSS on 15m or 5m inside the next candle**.

For a **valid CRT** it also draws:
* the sweep candle box with `CRT SELL CRT1` / `CRT BUY CRT1`;
* the **MSS line** (`MSS 15m` or `MSS 5m`);
* the range high, low and 50% lines;
* the sweep high / low line.

The NinjaScript Output window prints the same status for every range. The status box at the top left shows the last result.

## 3. Force close

Every day at the **force-close time** (default **4:45 PM New York**, before the CME daily close at 5 PM), any open position is closed. *Flatten before weekend* (Friday 4:45 PM New York) is still there too. No positions are opened in this version; the force close is ready for when the entry is added.

---

## 4. Install in NinjaTrader 8

1. Copy **`CrtStrategy.cs`** to `Documents\NinjaTrader 8\bin\Custom\Strategies\`. If you installed **`CrtDrawings.cs`** before, delete it from `...\Custom\Indicators\`.
2. **New → NinjaScript Editor**, then press **F5**.
3. Open an **MGC or GC** chart (any minute timeframe) with at least **10 days** loaded. Right-click → **Strategies** → add **CrtStrategy**, tick **Enabled**, then click **OK**.

## 5. Settings

| Group | Setting | Default |
|---|---|---|
| 1. CRT Range | **Range mode** | **IctFutures4H** (or Custom) |
| | Time zone | NewYork (custom range and force close) |
| | Custom range start / end – hour / minute / AM-PM | 2:00 AM / 6:00 AM (Custom mode only) |
| | Allowed direction | Both |
| 2. CRT Confirmation (MSS) | MSS timeframe (minutes) | 15 |
| | **Use backup MSS timeframe** / Backup MSS timeframe | **on / 5** |
| | Swing strength | 1 (= 3-candle swing) |
| 3. Force Close / Session | **Force close** / time | **on / 4:45 PM** |
| | Flatten before weekend | on |
| 4. Display | Show drawings / **Show invalid ranges** / Print log | on / on / on |
| | Range box, sweep box colour, fill opacity | DodgerBlue, Orange, 10% |
| | MSS line colour, width, text, text size | Magenta, 2, "MSS", 11 |
| | VALID / INVALID CRT text colour | LimeGreen / IndianRed |
| 5. Diagnostics | Trace orders (debug) / Send test order when live | off / off |

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
