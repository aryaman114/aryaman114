# MGC New York Session Strategy — Prop Firm Edition

**Instrument:** MGC (CME Micro Gold futures)
**Style:** Intraday, flat before lunch
**Session:** New York, 8:20 – 11:45 AM ET
**Chart:** 5-minute for execution, 15-minute for trend
**Setup:** Opening-range breakout, entered on the retest

> This plan has **not been backtested**. Treat every number as a starting point,
> run the included Pine Script in TradingView to backtest it, and forward-test in sim before using it on an evaluation.

---

## 1. Contract facts (check these with your broker)

| Item | MGC |
|---|---|
| Size | 10 troy oz |
| Tick | $0.10 = **$1.00 per contract** |
| $1.00 move | **$10 per contract** |
| Active months | Feb, Apr, Jun, Aug, Oct, Dec (roll about a week before first notice) |
| Globex hours | Sun–Fri 6:00 PM – 5:00 PM ET |

Tip: many traders read the chart on **GC** (full-size gold, deeper order book) and place orders on **MGC**. The price is the same.

## 2. Why the New York session

| Time (ET) | What happens |
|---|---|
| 8:20 | COMEX gold open: volume and volatility jump |
| 8:30 | US data (CPI, NFP, PPI, jobless claims, retail sales) |
| 9:30 | US stock market open |
| 10:00 | US data (ISM, JOLTS, sentiment) and LBMA PM gold price fix (10:00 ET most of the year) |
| 11:30 → | Volume falls off into lunch |

Most of gold's daily range during US hours happens between 8:20 and 11:30. After that the moves are choppy, so the plan stops there.

## 3. Pre-market routine (7:30 – 8:15 ET)

1. **Economic calendar.** Note any release at 8:30 or 10:00. On **FOMC, CPI and NFP days**, either skip or trade only if the range filter (below) says the range is normal.
2. **Mark levels on the chart:**
   - Prior day high / low (PDH / PDL)
   - Asia session high / low (6:00 PM – 2:00 AM ET)
   - London session high / low (2:00 – 8:00 AM ET)
3. **Bias:** price above session VWAP and a rising 15-min 50 EMA means longs only. Below VWAP and a falling EMA means shorts only. A mixed reading means no trade, or a smaller size.
4. **Check room to target:** if a marked level sits less than 1R from your entry in the trade's direction, skip that trade.

## 4. The setup: Opening-range retest

### Opening range (OR)
- High and low of **8:20 – 8:50 ET** (six 5-min candles).
- OR midpoint = (high + low) ÷ 2.

### Range filter
- Take the **14-day daily ATR**.
- Trade only if the **OR width is between 10% and 35% of the daily ATR**.
  - Too narrow: no real participation, so breakouts tend to fail.
  - Too wide (often a news spike): the stop would be too large for prop risk.

### Long entry (shorts are the mirror image)
1. After 8:50, a 5-min candle **closes at least 2 ticks above the OR high**.
2. Price is **above VWAP** and the **15-min 50 EMA is rising**.
3. Place a **buy limit at OR high + 1 tick** to catch the retest.
4. The retest must come within **6 candles (30 min)**. If it does not, cancel the order. Don't chase.
5. No new entries after **11:30 ET**.

### Stop loss
- **OR midpoint − 2 ticks** (default), or
- OR low − 2 ticks (wider and safer, but means a smaller position).

### Targets
- **TP1 = 1R:** close half the position and move the stop to breakeven.
- **TP2 = 2R:** the runner. Take profit early if price reaches PDH/PDL or the London/Asia high/low first.
- **Time stop:** be flat by **11:45 ET**, whatever the trade is doing.

## 5. Prop-firm risk rules

Built for a typical **$50K evaluation with about $2,000 max drawdown**. Scale the numbers to your own account, and read your firm's rules: daily loss limit, intraday vs end-of-day trailing drawdown, consistency rule, contract limits and news restrictions.

| Rule | Setting | Why |
|---|---|---|
| Risk per trade | **$200** (≈10% of drawdown) | It takes 10 losses in a row to fail |
| Max trades/day | **2** | Stops overtrading |
| Daily loss stop | **−$400** (2 losses) | Stays well inside any daily loss limit |
| Daily profit cap | **+$600** | Helps with consistency rules; protects good days |
| After a winning trade | **Stop for the day** | Avoids giving it back |
| Funded account | Cut risk to **$100–150/trade** until you have a buffer | Your drawdown floor is closest early on |

**Intraday trailing drawdown warning:** if your firm trails the drawdown on *unrealized* profit, taking half off at 1R and moving the stop to breakeven helps a lot, because open profit that you give back still raises your floor.

### Position sizing

```
contracts = floor( risk $ ÷ (stop distance in $ × 10) )
```

**Example:** OR = $8.00 wide. Entry at OR high + $0.10, stop at OR mid − $0.20, so the stop distance is about **$4.30**.
- Risk per contract = $4.30 × 10 = **$43**
- Contracts = floor(200 ÷ 43) = **4 MGC**
- TP1: 2 contracts × $43 = **+$86**. TP2: 2 contracts × $86 = **+$172**. Full win ≈ **+$258**; full loss ≈ **−$172 to −$200**.

If the size comes out as 0 contracts, the stop is too wide for your risk. **Skip the trade**; don't widen your risk.

## 6. Optional setup B: London-level sweep (discretionary, not coded)

Use it only when setup A has not triggered by 9:30.
1. Between 8:20 and 10:30, price trades **through the London high (or low)**.
2. Within 1–3 candles, a 5-min candle **closes back inside** the level, so the breakout failed.
3. Enter on that close against the sweep. Stop goes 2 ticks beyond the sweep's extreme.
4. Target: VWAP first, then the opposite side of the opening range.
5. This counts toward the 2-trades-per-day limit.

## 7. Do-not-trade list

- From 2 minutes before to 2 minutes after any tier-1 release (or follow your firm's news rule if it is stricter)
- FOMC days after 1:30 PM (you are flat by 11:45 anyway)
- Roll week and thin holiday sessions
- After hitting the daily loss stop or profit cap
- When you are tilted, tired or trying to "make it back"

## 8. How to validate before risking an evaluation

1. Load `mgc_ny_orr.pine` in TradingView on **MGC1!** (or GC1!), **5-minute** chart.
2. Set commission and slippage to your firm's real costs (Properties tab).
3. Backtest as far back as your plan allows (Deep Backtesting gives more history). You want **at least 100 trades**.
4. Look at: profit factor (aim > 1.3), **max consecutive losses × $200 compared with your drawdown**, and average win ÷ average loss.
5. **Walk-forward:** tune the inputs on the older half of the data, then check them on the newer half without changing anything. If results collapse, the edge was curve-fit.
6. Paper or sim trade for **2–4 weeks** with the exact rules before paying for an evaluation.

## 9. Daily journal (one line per trade)

`Date | Setup | Direction | OR width / ATR | Entry | Stop | Contracts | Result (R) | Followed rules? (Y/N) | Note`

Review it weekly. If "followed rules" is N more than once a week, fix that before you touch the strategy.

---
*Educational material only, not financial advice. Futures trading carries substantial risk of loss.*
