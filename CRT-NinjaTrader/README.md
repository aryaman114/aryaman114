# CRT Strategy (4H) for NinjaTrader 8 — Gold futures (GC / MGC)

**This version finds and draws CRT setups only. It does not place trades.**

The entry rules (5m / 15m MSS + breaker block / FVG), the risk and position-size rules, and *Cancel if 50% hit before fill* were removed. A new entry will be added again.

Files:
* [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs): the strategy.
* [`Indicators/CrtDrawings.cs`](Indicators/CrtDrawings.cs): shows the strategy's drawings on your other charts (5m, 15m, 4H ...).

TradingView version (still with the earlier entry rules): [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. What it marks

A CRT is marked **only when all three are true**:

| Step | Rule |
|---|---|
| Range candle | **Your candle**: start and end time (hour, minute, **AM/PM**) in the settings, e.g. 2:00 AM → 6:00 AM (a 4H candle) or 9:30 AM → 11:00 AM. Its high and low include the wicks. An end before the start crosses midnight. |
| Sweep candle | The **next candle of the same length**, starting when the range candle ends. It must trade beyond **one** end of the range and **close back inside**. **High swept → SELL**, target = range low. **Low swept → BUY**, target = range high. |
| MSS inside the sweep candle | On the **MSS timeframe** (default **15 minute**), a candle must **close beyond the first 3-candle swing to the left of the sweep point** before the sweep candle closes. The sweep point is the 15m candle that made the sweep high / low. Example: 4H range candle → the MSS must happen on 15m within the next 4H. |

**Not a CRT** (logged, not drawn):
* the next candle forms inside the range without sweeping it;
* both ends are swept, or the close is outside the range;
* no MSS inside the sweep candle. The log names the level and time needed, for example `no 15m MSS inside the sweep candle (needed a 15m close below the swing low … after the sweep high at 08:30, before 10:00)`.

For each setup it draws:
* the range box and the sweep candle box, with a `CRT SELL CRT1` / `CRT BUY CRT1` label;
* the range high, low and 50% lines;
* the sweep high / low line (where a stop would go);
* the **MSS line**, from the broken swing to the candle that closed beyond it, with your MSS text.

The range and sweep lines run through the next candle.

The NinjaScript Output window prints one line for every range-length candle and every setup, for example:

`CRT1: SELL CRT confirmed. Range 01-14 02:00 H … | Sweep candle H … 15m MSS 01-14 09:15 - close … below the swing low …. 50% = …, sweep high = …, target (opposite end) = …. No entry rule set - nothing is traded.`

The status box at the top left shows *entries OFF* and the last CRT.

---

## 2. Install in NinjaTrader 8

1. Copy **`CrtStrategy.cs`** to `Documents\NinjaTrader 8\bin\Custom\Strategies\` and **`CrtDrawings.cs`** to `Documents\NinjaTrader 8\bin\Custom\Indicators\`.
2. **New → NinjaScript Editor**, then press **F5**.
3. Open a **GC or MGC** chart (any minute timeframe) with at least **10 days** loaded. The strategy builds your range / sweep candles and the 15m candles itself from 1-minute data. Right-click → **Strategies** → add **CrtStrategy**, tick **Enabled**, then click **OK**.
4. On your other charts of the same instrument (for example 15 minute and 4H), right-click → **Indicators** → add **CrtDrawings** to see the same drawings there.

Run the strategy on **one chart only**.

---

## 3. Settings

| Group | Setting | Default |
|---|---|---|
| 1. CRT Range (Time Box) | Time box time zone | NewYork |
| | **Range candle start** – hour / minute / AM-PM | 2 : 00 AM |
| | **Range candle end** – hour / minute / AM-PM | 6 : 00 AM (→ sweep candle 6–10 AM) |
| | Only the time-box candle | true (`false` = every candle of that length is checked) |
| | Allowed direction | Both (LongOnly / ShortOnly) |
| 2. CRT Confirmation (MSS) | **MSS timeframe (minutes)** | **15** |
| | Swing strength | 1 (= 3-candle swing) |
| 4. Session | Flatten before weekend (Fri 4:45 PM New York) | on (safety only; no positions are opened) |
| 5. Display | Show drawings / Print log / Share drawings (CrtDrawings indicator) | on / on / on |
| | CRT range box colour, Sweep candle box colour, Box fill opacity | DodgerBlue, Orange, 10% |
| | MSS line colour, width, text, text size | Magenta, 2, "MSS", 11 |
| 6. Diagnostics | Trace orders (debug) / Send test order when live | off / off |

*Send test order when live* places a 1-contract BUY LIMIT 5% below the price and cancels it one minute later. It checks that orders reach your broker. The result is printed in the Output window.

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
