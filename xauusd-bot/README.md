# XAUUSD Algo: H4 Bias + M5 Pullback Entry

An MT5 Expert Advisor for gold (XAUUSD) that **trades in the direction of the 4-hour trend** and **enters on 5-minute pullbacks**. It takes both buys and sells. The H4 chart decides which side is allowed, and the M5 chart decides when to get in.

File: [`XAUUSD_H4Bias_M5Pullback.mq5`](XAUUSD_H4Bias_M5Pullback.mq5)

![Strategy overview](strategy.png)

---

## 1. The idea in one line

> Find the trend on H4, wait for price to pull back on M5, and enter when momentum returns in the trend direction, with a fixed small risk and at least a 1:2 reward.

Gold trends strongly during the London and New York sessions and pulls back often. Buying dips in an H4 uptrend, or selling rallies in an H4 downtrend, keeps you on the side of the bigger flow. The M5 entry gives a tight stop, so the reward-to-risk is good.

---

## 2. Step 1: 4H bias (direction filter)

Checked on the **last closed H4 candle**:

| Bias | Conditions (all must be true) |
|---|---|
| **Bullish: buys only** | H4 close > EMA 50 · EMA 50 > EMA 200 · EMA 50 rising (higher than 3 bars ago) · ADX(14) ≥ 20 |
| **Bearish: sells only** | H4 close < EMA 50 · EMA 50 < EMA 200 · EMA 50 falling · ADX(14) ≥ 20 |
| **Neutral: no trades** | Anything else (ranging, EMAs crossing, weak ADX) |

Not trading when the bias is neutral is the most important filter. Most losing gold trades happen in choppy, directionless markets.

---

## 3. Step 2: 5M entry (timing)

On each new **closed M5 candle**, when the H4 bias is set:

**BUY setup (H4 bullish)**
1. **M5 trend agrees:** EMA 21 > EMA 50.
2. **Pullback:** within the last 8 candles, price dipped to or below EMA 21, **without closing below EMA 50**. The trend is intact and only retracing.
3. **Trigger candle:** a bullish candle that
   - closes above EMA 21,
   - closes above the **previous candle's high** (break of structure on M5), and
   - has RSI(14) **above 50 and rising**.
4. **No chasing:** skip if the close is more than 1 × ATR away from EMA 21.

**SELL setup (H4 bearish):** the exact mirror. EMA 21 < EMA 50, a rally to EMA 21 without closing above EMA 50, then a bearish candle that closes below EMA 21 and below the previous low, with RSI below 50 and falling.

---

## 4. Stop loss, take profit and trade management

| Item | Rule |
|---|---|
| **Stop loss** | Beyond the swing low (buys) or swing high (sells) of the last 10 M5 candles, + 0.2 × ATR buffer. Minimum 1 × ATR. **Skip** the trade if the stop would be wider than 3.5 × ATR. |
| **Take profit** | 2R (twice the stop distance) |
| **At +1R** | Close 50% of the position, then move the stop to entry + 0.1R. The trade can no longer become a loss. |
| **After that** | Trail the stop at 2 × ATR(M5) behind price until it hits TP or the trailing stop |

---

## 5. Filters and account protection

| Filter | Default |
|---|---|
| Sessions (UTC) | London **07:00–11:00**, New York **13:00–17:00**. Asia is skipped (thin, ranging). |
| Spread | No entry if spread > $0.50 |
| News | No entry 30 min before or after **high-impact USD news** (NFP, CPI, FOMC…), using MT5's built-in economic calendar (live only) |
| Risk per trade | **0.5% of balance** |
| Max trades per day | 2 |
| Daily loss limit | −2%, then stop for the day |
| Weekly loss limit | −4%, then stop for the week |
| Weekly profit target | Off by default. Set e.g. `3.0` to stop for the week after +3%. |
| Weekend | All positions closed Friday 20:00 UTC |
| Positions | One at a time |

---

## 6. What "decent weekly profit" realistically means

No strategy makes a profit every week, and anyone who promises that is selling something. Here is a reasonable expectation **if the backtest confirms the edge**:

- Typical result for a trend-pullback system with 1:2 RR: **win rate about 40–50%**.
- About 4–8 trades per week, 0.5% risk each.
- Example week with 6 trades and 3 wins: 3 × (+0.5R partial + ~1R runner) − 3 × 1R ≈ **+1.5R ≈ +0.75%**. Good trending weeks can reach +2–3%. Choppy weeks are often flat or −1 to −2%.
- Over a month, a realistic aim is about **2–6%**, with some losing weeks. The weekly and daily limits keep a bad week small.

If you want bigger weekly numbers, raise `InpRiskPercent` slowly (for example to 1%). Drawdowns grow just as fast, so do this **only after** the strategy is proven on a demo account.

---

## 7. How to install and test

1. MT5 → **File → Open Data Folder** → `MQL5/Experts/` → copy `XAUUSD_H4Bias_M5Pullback.mq5` there.
2. Open it in **MetaEditor** and press **Compile** (F7).
3. **Strategy Tester** (Ctrl+R):
   - Symbol: `XAUUSD` (or your broker's name, such as `GOLD` or `XAUUSDm`)
   - Timeframe: **M5**
   - Modelling: **Every tick based on real ticks**
   - Period: at least **2–3 years**, so it covers both trending and ranging regimes
   - Set `InpServerGMTOffset` to your broker's GMT offset (usually 2 or 3). The tester cannot detect it.
4. Check: profit factor > 1.3, max drawdown < 15%, at least 200 trades, and a smooth equity curve.
5. **Forward test on demo for at least 4–6 weeks** before using real money.

### Parameters worth optimizing (keep it small to avoid curve-fitting)
- `InpRewardRisk`: 1.5 / 2.0 / 2.5
- `InpMinADX`: 15 / 20 / 25
- `InpPullbackBars`: 5 / 8 / 12
- Session hours, to fit your broker's liquidity

Optimize on one period (for example 2023–2024) and confirm on a period it has not seen (for example 2025–2026). If it only works on the optimized period, it is curve-fit.

---

## 8. Ideas for version 2
- Use H1 market structure (higher highs and higher lows) as an extra confirmation layer
- Asian-range breakout as a second setup at the London open
- Scale risk down after 2 consecutive losses
- Telegram notifications on entries and exits

---

⚠️ **Disclaimer:** Trading gold with leverage carries a high risk of loss. This code is for educational purposes. Backtest and demo-test it yourself; past performance does not guarantee future results.
