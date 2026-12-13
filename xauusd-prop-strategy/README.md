# XAUUSD ICT 2022 Model for Prop-Firm Accounts

A rule-based gold (XAUUSD) strategy built on the **ICT 2022 entry model** that **trades only the Asia and New York killzones**. Its risk controls are built to pass and keep prop-firm accounts (FTMO, FundedNext, The5ers and similar).

| File | What it is |
|---|---|
| [`mt5/XAUUSD_SessionProp.mq5`](mt5/XAUUSD_SessionProp.mq5) | MetaTrader 5 Expert Advisor (live / demo / Strategy Tester) |
| [`tradingview/xauusd_session_prop.pine`](tradingview/xauusd_session_prop.pine) | TradingView Pine v6 strategy for quick visual backtests |

> ⚠️ **Not financial advice.** Nothing here has been backtested on your broker's data yet. Before risking a paid challenge, run the backtest and forward-test steps in the checklist at the bottom.

![ICT 2022 model: NY killzone short, as drawn on the chart](images/ict2022-setup.png)

*Illustration with made-up prices. It shows one NY killzone short and the drawings the EA and TradingView script put on the chart.*

---

## 1. The idea: ICT 2022 entry model

Each trade follows the ICT 2022 mentorship entry model, and is only taken inside the **Asia or New York killzone**:

1. **Liquidity sweep:** price trades through a level where stops sit (a session high/low or the previous day's high/low).
2. **Market structure shift (MSS) with displacement:** price reverses hard and **closes through the last swing point** in the other direction. The move must leave a **fair value gap (FVG)**.
3. **Entry:** a **limit order inside the FVG**, waiting for price to retrace into it.
4. **Stop** beyond the sweep's extreme. **Target** at a fixed 2R.

| Killzone (New York time) | Liquidity it hunts | Close all trades at |
|---|---|---|
| **Asia** 20:00 – 00:00 | Prior NY session high/low (07:00–16:00), previous-day high/low | 02:00 |
| London 02:00 – 05:00 | *Not traded.* Its range becomes liquidity for NY | — |
| **New York** 07:00 – 11:00 | Asia range high/low (20:00–00:00), London range high/low (02:00–05:00), previous-day high/low | 13:30 |

Only one position is open at a time, and every trade is closed before its session ends. **No overnight or weekend holding**, which many prop firms restrict.

---

## 2. Entry rules step by step (M15)

**Short setup** (a long is the mirror image: sell-side sweep, bullish MSS and FVG):

1. **Buy-side liquidity is swept.** During the killzone, price trades **above** one of the session highs or the PDH. A level only counts the **first** time it is taken. A level already taken before the killzone opened is "spent" and ignored.
2. **MSS.** Within **6 candles (1.5 hours)** of the sweep, a candle **closes below the last swing low** (a 2-bar swing point) that formed before the sweep.
3. **Displacement FVG.** The down-move from the sweep to the MSS leaves a **bearish FVG**: candle 1's low is above candle 3's high. The middle candle must be bearish with a **body ≥ 0.8 × ATR(14)**, and the gap must be at least 0.1 × ATR. The most recent such FVG is used (or the one formed right after the MSS candle).
4. **Sell limit** at the **bottom edge of the FVG**, where price first touches it on a retrace. You can switch this to the **50% level (consequent encroachment)**.
5. **Stop loss:** sweep high + 0.1 × ATR. If that's closer than 0.3 × ATR it is widened to 0.3 × ATR. The setup is skipped if the stop is wider than 4 × ATR.
6. **Take profit:** 2R.
7. **Cancel** the limit if it isn't filled within **8 candles (2 hours)**, if price reaches the target first, or when the killzone ends.

**Optional filters (off by default):**
- **Premium/discount:** sell only if the entry is in the upper half of the sweep leg, buy only in the lower half.
- **H1 bias:** shorts only when H1 EMA50 < EMA200, longs only when EMA50 > EMA200.
- The previous-day high/low as liquidity is on by default and can be turned off.

---

## 3. Trade management
- **Break-even:** at +1R the stop moves to entry + 0.05R.
- **Optional ATR trailing stop** after break-even. It is off by default.
- **Session flatten:** anything still open at the session's close time is closed at market.
- **Maximum 2 trades per day:** 1 filled trade per session (Asia + New York). Unfilled or cancelled limit orders don't count.

---

## 4. Prop-firm risk engine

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
| Max trades | **2 per day** (1 per session) | No overtrading or revenge trading |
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

## 5. Installing the MT5 EA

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

## 6. Using the TradingView version

1. Open **XAUUSD on a 15-minute chart** (OANDA, FOREXCOM or your broker's feed).
2. **Pine Editor → paste `xauusd_session_prop.pine` → Add to chart.**
3. Settings → Properties: set the initial capital to your challenge size. Commission is preset to $7 per lot ($0.07 per oz).

The Pine version follows the bars forward, while the EA re-scans the killzone on every new candle, so a few trades may differ. The news filter exists only in the MT5 EA.

---

## 7. What's drawn on the chart

Both the EA and the TradingView script draw every step of the model:

| Drawing | Meaning |
|---|---|
| **Killzone box** (blue = Asia, orange = NY) | The killzone's time span and its high/low |
| **Liquidity source ranges** (grey dashed boxes) | Asia range, London range, prior NY session: where the levels come from |
| **Liquidity lines** (red = highs, green = lows) | Session highs/lows and PDH/PDL. Solid = live, dashed + arrow/label = swept in the killzone, grey dotted = already taken before the killzone |
| **MSS line** (gold) | From the swing point to the candle that closed through it |
| **FVG box** (red = bearish, green = bullish) | The displacement gap used for the entry |
| **Entry / SL / TP lines** (orange / red / green) | The limit order, stop and 2R target, with prices |

**Display mode:**
- **Session only (default):** every drawing stops at the end of its session (liquidity and FVG at the killzone end, trade lines at session close). The chart stays clean.
- **Extended:** set `InpDrawExtended = true` (EA) or tick *Extended* (TradingView). Liquidity lines, FVG boxes and trade lines then continue to the right, so you can see later reactions to those levels.

Other drawing settings:
- Liquidity source ranges can be turned off (`InpDrawRanges` / *Show liquidity source ranges*).
- Every color can be changed.
- The EA keeps and redraws the last `InpDrawDays` (5) days when it starts. In the Strategy Tester, drawings only appear in **visual mode**.
- The EA draws every setup the model finds, but it trades at most 2 a day.

---

## 8. Checklist before a paid challenge

1. **Backtest** in the MT5 Strategy Tester. Use *Every tick based on real ticks*, 2+ years, your prop firm's broker data, and real commission. Look for:
   - Profit factor > 1.3, max drawdown well under 8%, worst losing day under 3%.
   - Results that hold up **per session**. Test Asia only, then NY only (toggle `InpAsiaEnabled` / `InpNYEnabled`).
   - Compare FVG edge vs 50% entry, and with/without the premium/discount and H1 bias filters.
2. **Out-of-sample:** tune on e.g. 2023–2024, then confirm on 2025–2026 without changing anything. If it only works on the tuned period, it is curve-fit.
3. **Forward test 2–4 weeks on a free trial or demo** from the same prop firm, to confirm their spreads, execution and server time.
4. **Read your firm's rules.** Check news trading, minimum trading days, consistency rules, EA/copy-trading permissions and whether the daily loss counts from balance or equity. Then adjust the inputs.
5. Gold moves fast. Never raise risk above 1% per trade on a prop account.

---

## 9. Ideas to improve the strategy

Ranked by expected impact for a prop account. Backtest each change on its own before keeping it.

1. **Target the opposite liquidity, with a partial.** Take 50% at 1R and move the stop to break-even. Run the rest to the next opposing liquidity (e.g. Asia low or PDL) instead of a fixed 2R. ICT entries often reach the opposite pool, and the partial makes prop-firm drawdown much smoother.
2. **Daily bias filter.** Only take setups in the direction of the higher-timeframe "draw on liquidity", e.g. the H4/daily market structure or which side of the previous day's range price is heading to. Counter-bias sweeps are where most ICT losses come from.
3. **Dynamic risk.** Drop to 0.25% after a losing trade and go back to 0.5% after a win or a new equity high. Two bad days then cost much less of the daily and max-loss buffers.
4. **Silver Bullet window.** Test NY entries restricted to **10:00–11:00 NY** (and 08:30–11:00) versus the full 07:00–11:00. The narrower windows often have cleaner displacement on gold.
5. **Range and ADR filters.** Skip NY when the Asia + London range is already more than about 1.5× the H1 ATR. Skip a trade if gold has already moved over about 80% of its average daily range, because there is little room left to 2R.
6. **OTE entry.** Require the FVG to sit in the 62–79% retracement of the sweep-to-MSS leg (a stricter premium/discount filter). Expect fewer trades but a higher win rate.
7. **SMT divergence.** Confirm the sweep with silver (XAGUSD) or DXY. For example, gold makes a higher high but silver doesn't.
8. **Time stop.** Close the trade if it hasn't reached +0.5R within about 6 candles (1.5 h). Stalled ICT trades usually fail.
9. **Day-of-week and news-day filters.** Check results by weekday. Consider skipping CPI, NFP and FOMC days entirely, not just the 30-minute window.
10. **Lower-timeframe entry.** Find the setup on M15, then refine the entry to an M5 or M1 FVG inside it for a tighter stop and better reward:risk.

