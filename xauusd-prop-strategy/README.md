# XAUUSD Session Strategy for Prop-Firm Accounts

A rule-based gold (XAUUSD) strategy that **trades only the Asia and New York sessions**. Its risk controls are built to pass and keep prop-firm accounts (FTMO, FundedNext, The5ers and similar).

| File | What it is |
|---|---|
| [`mt5/XAUUSD_SessionProp.mq5`](mt5/XAUUSD_SessionProp.mq5) | MetaTrader 5 Expert Advisor (live / demo / Strategy Tester) |
| [`tradingview/xauusd_session_prop.pine`](tradingview/xauusd_session_prop.pine) | TradingView Pine v6 strategy for quick visual backtests |

> ⚠️ **Not financial advice.** Nothing here has been backtested on your broker's data yet. Before risking a paid challenge, run the backtest and forward-test steps in the checklist at the bottom.

---

## 1. The idea

Gold behaves very differently in each session, so each session uses its own module:

| Session (New York time) | Typical gold behaviour | Module |
|---|---|---|
| **Asia** 20:00 – 02:30 | Low volume, ranges, false breaks | **Mean reversion**: fade moves to the range edges |
| London 02:30 – 08:00 | *Not traded* | Only observed. Its action sets up the NY range |
| **New York** 08:00 – 13:30 | Data releases, COMEX open, highest volume, trends | **Range breakout**: trade the expansion out of the pre-open range |

Only one position is open at a time, and every trade is closed before its session ends. **No overnight or weekend holding**, which many prop firms restrict.

---

## 2. Asia module: mean reversion (M15)

**Entry window:** 20:00 – 01:30 NY. **Hard close:** 02:30 NY, before the London open.
The Sunday-evening week open is skipped by default because of gaps.

**Filter:** ADX(14) < 25. Trades are taken only when the market is ranging. If Asia is trending (for example on China or PBoC news), the module stays out.

**Long setup** (short is the mirror image):
1. The last closed candle's **wick went below the lower Bollinger Band (20, 2.0)**,
2. the candle **closed back inside** the band, and it is a **bullish** candle,
3. **RSI(14) ≤ 30** on this candle or the one before it.

**Orders:**
- **Stop loss:** signal-candle low − 0.3 × ATR(14). Skipped if the stop is wider than 2 × ATR.
- **Take profit:** the Bollinger **middle band**, the "mean" the price reverts to.
- Skipped if the reward:risk to the middle band is **below 1.0**.

---

## 3. New York module: range breakout (M5)

**Range:** high and low from **08:00 to 09:30 NY**. This covers the COMEX open (08:20) and the 08:30 US data releases.
**Entry window:** 09:30 – 11:30 NY. **Hard close:** 13:30 NY, around the COMEX close.

**Filters:**
- Range size must be between **0.5× and 2.5× the H1 ATR(14)**. Tiny ranges give fake breaks, and huge ranges mean the move already happened.
- **Trend:** longs only when H1 EMA50 > EMA200 and the H1 close is above EMA200. Shorts are the opposite.
- **No chasing:** the breakout candle must close within 0.5 × H1 ATR of the range edge.

**Long setup:** the **first** M5 close above the range high + 0.1 × ATR buffer. Short is the mirror image.

**Orders:**
- **Stop loss:** range **midpoint** by default. You can switch it to the opposite side of the range.
- **Take profit:** **2R**.

---

## 4. Trade management (both modules)
- **Break-even:** at +1R the stop moves to entry + 0.05R.
- **Optional ATR trailing stop** after break-even. It is off by default.
- **Session flatten:** anything still open at the session's hard-close time is closed at market.

---

## 5. Prop-firm risk engine

Every limit is set **below** the firm's limit, so spread spikes and slippage don't breach your account.

| Rule | Default | Why |
|---|---|---|
| Risk per trade | **0.5%** of balance | 10 straight losses ≈ 5%. You survive bad streaks |
| Lot sizing | from stop distance, **rounded down**, commission included | A stop-out never costs more than the risk % |
| Daily loss limit | **3%** (firm usually 4–5%) | Closes everything and stops trading for the day |
| Pre-trade check | Trade skipped if its full risk doesn't fit the daily or max loss room | You can never breach the limit by hitting a stop |
| Max drawdown | **8%** of start balance (firm usually 10%). Trailing mode available | Hard stop of the EA |
| Profit target | off. Set e.g. 10 for a Phase 1 challenge | Closes everything and stops once passed |
| Daily profit cap | off | Helps with "consistency" rules on some firms |
| Max trades | 1 per session, 2 per day | No overtrading or revenge trading |
| Max losses per day | 2 | Stop after two losses |
| Spread filter | 40 points ($0.40) | Avoids rollover and news spreads |
| News filter | 30 min before and after **high-impact USD** news (MT5 calendar). Open trades are closed | Many firms ban news trading. Gold reacts hard to CPI, NFP and FOMC |

The daily limit resets at **server midnight**. For NY-close brokers (GMT+2/+3) this is 17:00 NY, which is how FTMO-style firms count the day. The day's start value is the **higher of balance or equity**, so the limit is the most conservative interpretation.

### Suggested settings by account phase

| Phase | Risk/trade | Daily limit | Max DD | Profit target |
|---|---|---|---|---|
| Challenge Phase 1 (10% target) | 0.5 – 0.75% | 3% | 8% | 10 |
| Challenge Phase 2 (5% target) | 0.5% | 3% | 8% | 5 |
| Funded account | 0.25 – 0.5% | 2% | 6% | 0 (off) |

---

## 6. Installing the MT5 EA

1. In MT5: **File → Open Data Folder → MQL5 → Experts**, then copy `XAUUSD_SessionProp.mq5` there.
2. Open it in **MetaEditor** and press **Compile** (F7).
3. Drag the EA onto an **XAUUSD chart** (any timeframe; the EA reads its own timeframes). Enable **Algo Trading**.
4. **Check the time settings.** This is the most important step:
   - Most prop-firm MT5 servers run on **GMT+2 (winter) / GMT+3 (summer)**. That is always **7 hours ahead of New York**. Keep `Server is NY-close` and `InpServerMinusNY = 7`.
   - If your server uses a fixed GMT offset with no DST, choose `Server has fixed GMT offset` and enter that offset. The EA then handles US daylight saving itself.
   - Check: the chart panel shows **NY time**. It must match the real New York clock.
5. Set `InpInitialBalance` to the **account size of the challenge** (e.g. 100000). That makes the drawdown and target math exact.
6. If your symbol has a suffix (`XAUUSD.r`, `GOLD`), just attach the EA to that chart.
7. Check `InpMaxSpreadPoints`: on 2-digit gold quotes, 40 points = $0.40. On 3-digit quotes, use about 400.

The EA saves its state (day start equity, high-water mark, halts) in terminal global variables, so a restart does not reset your limits. To fully reset after a new challenge, press **F3** in MT5 and delete the variables starting with `XSP_`.

## 7. Using the TradingView version

1. Open **XAUUSD on a 15-minute chart** (OANDA, FOREXCOM or your broker's feed).
2. **Pine Editor → paste `xauusd_session_prop.pine` → Add to chart.**
3. Settings → Properties: set the initial capital to your challenge size. Commission is preset to $7 per lot ($0.07 per oz).

The Pine version runs both modules on the chart timeframe (15m). The MT5 EA runs the NY module on M5, so results will differ a little. The news filter exists only in the MT5 EA.

---

## 8. Checklist before a paid challenge

1. **Backtest** in the MT5 Strategy Tester. Use *Every tick based on real ticks*, 2+ years, your prop firm's broker data, and real commission. Look for:
   - Profit factor > 1.3, max drawdown well under 8%, worst losing day under 3%.
   - Results that hold up **per module**. Test Asia only, then NY only (toggle `InpAsiaEnabled` / `InpNYEnabled`).
2. **Out-of-sample:** tune on e.g. 2023–2024, then confirm on 2025–2026 without changing anything. If it only works on the tuned period, it is curve-fit.
3. **Forward test 2–4 weeks on a free trial or demo** from the same prop firm, to confirm their spreads, execution and server time.
4. **Read your firm's rules.** Check news trading, minimum trading days, consistency rules, EA/copy-trading permissions and whether the daily loss counts from balance or equity. Then adjust the inputs.
5. Gold moves fast. Never raise risk above 1% per trade on a prop account.
