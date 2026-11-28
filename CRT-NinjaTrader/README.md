# CRT Strategy (4H) for NinjaTrader 8 — Gold futures (GC / MGC)

**This version finds and draws CRT setups only. It does not place trades.**

The entry rules (5m / 15m MSS + breaker block / FVG), the risk and position-size rules, and *Cancel if 50% hit before fill* were removed. A new entry will be added again.

Files:
* [`Strategies/CrtStrategy.cs`](Strategies/CrtStrategy.cs): the strategy.
* [`Indicators/CrtDrawings.cs`](Indicators/CrtDrawings.cs): shows the strategy's drawings on your other charts (5m, 15m, 4H ...).

TradingView version (still with the earlier entry rules): [`../CRT-TradingView`](../CRT-TradingView)

---

## 1. What it marks

| Step | Rule |
|---|---|
| Range candle | The 4H candle that starts at your **time box** (start hour, minute, **AM/PM**). Its high and low include the wicks. |
| Sweep candle | The next 4H candle must trade beyond **one** end of the range and **close back inside**. **High swept → SELL setup**, target = range low. **Low swept → BUY setup**, target = range high. |
| Ignored | No sweep, both ends swept, or a close outside the range. |

For each setup it draws:
* the range box and the sweep candle box, with a `CRT SELL CRT1` / `CRT BUY CRT1` label;
* the range high, low and 50% lines;
* the sweep high / low line (where a stop would go).

The lines run through the next 4H candle.

The NinjaScript Output window prints one line for every 4H candle and every setup, for example:

`CRT1: SELL CRT confirmed. Range 01-14 02:00 H … | Sweep candle H … 50% = …, sweep high = …, target (opposite end) = …. No entry rule set - nothing is traded.`

The status box at the top left shows *entries OFF* and the last CRT.

---

## 2. Install in NinjaTrader 8

1. Copy **`CrtStrategy.cs`** to `Documents\NinjaTrader 8\bin\Custom\Strategies\` and **`CrtDrawings.cs`** to `Documents\NinjaTrader 8\bin\Custom\Indicators\`.
2. **New → NinjaScript Editor**, then press **F5**.
3. Open a **GC or MGC** chart (any minute timeframe) with at least **10 days** loaded. Right-click → **Strategies** → add **CrtStrategy**, tick **Enabled**, then click **OK**.
4. On your other charts of the same instrument (for example 15 minute and 4H), right-click → **Indicators** → add **CrtDrawings** to see the same drawings there.

Run the strategy on **one chart only**.

---

## 3. Settings

| Group | Setting | Default |
|---|---|---|
| 1. CRT Range (Time Box) | Time box time zone | NewYork |
| | Range start – hour / minute / AM-PM | 2 : 00 AM (2–6 AM range, 6–10 AM sweep, New York) |
| | Only the time-box candle | true (`false` = every 4H candle is checked) |
| | Allowed direction | Both (LongOnly / ShortOnly) |
| 4. Session | Flatten before weekend (Fri 4:45 PM New York) | on (safety only; no positions are opened) |
| 5. Display | Show drawings / Print log / Share drawings (CrtDrawings indicator) | on / on / on |
| | CRT range box colour, Sweep candle box colour, Box fill opacity | DodgerBlue, Orange, 10% |
| 6. Diagnostics | Trace orders (debug) / Send test order when live | off / off |

*Send test order when live* places a 1-contract BUY LIMIT 5% below the price and cancels it one minute later. It checks that orders reach your broker. The result is printed in the Output window.

> Disclaimer: This code is for education and research. It is not financial advice. Trading carries substantial risk of loss.
