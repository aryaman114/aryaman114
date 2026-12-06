# XAUUSD ICT Algo: 4H Structure Bias + 5M Sweep → MSS → FVG

An MT5 Expert Advisor for gold (XAUUSD) built on **ICT (Inner Circle Trader) concepts**. It uses **no moving averages**:

- Every trade risks **1R** and targets **2R** (1 : 2), sized from your % or $ risk.
- **4H** decides the bias from **market structure** (break of structure) and **premium/discount**.
- **5M** times the entry: **liquidity sweep → market structure shift with displacement → limit entry in the fair value gap**.
- It trades **only in the Asia and New York kill zones**, and takes both buys and sells.

File: [`XAUUSD_ICT_H4Bias_M5.mq5`](XAUUSD_ICT_H4Bias_M5.mq5)

![Strategy overview](strategy.png)

---

## 1. 4H bias: market structure

The EA reads closed H4 candles and marks **swing highs and lows** (fractals: a high with 2 lower highs on each side, and the mirror for lows).

| Bias | Rule |
|---|---|
| **Bullish: buys only** | The most recent **break of structure (BOS)** was a candle **closing above** the last swing high |
| **Bearish: sells only** | The most recent BOS was a candle **closing below** the last swing low |
| **No trade** | No structure yet |

**Premium / discount.** The current **dealing range** runs from the last swing low to the highest high since then in a bullish trend (mirrored in a bearish trend). Its 50% level is **equilibrium (EQ)**.
- Buy entries are allowed only in **discount** (below EQ).
- Sell entries are allowed only in **premium** (above EQ).

This keeps you from buying the top of a move.

---

## 2. 5M entry: the ICT model

The EA checks this on every closed M5 candle inside a kill zone. Here is the **BUY** model; the **SELL** model is the exact mirror.

| Step | Rule in the code |
|---|---|
| **1. Liquidity sweep** | The lowest low of the last 24 candles **traded below an older swing low** (sell-side liquidity taken; stops run) |
| **2. MSS (market structure shift)** | The last closed candle is the **first close above the swing high** that formed before the sweep |
| **3. Displacement** | The move up contains a strong candle with a **body ≥ 1.2 × ATR** (a real shift, not drift) |
| **4. FVG (fair value gap)** | Newest 3-candle gap in that move: candle 3's low is above candle 1's high (minimum 0.15 × ATR) |
| **Entry** | **Buy limit at the FVG 50% level** (consequent encroachment, "CE") |
| **Stop loss** | Below the sweep wick, plus 0.1 × ATR |
| **Take profit** | 2R by default. Optional: target the **opposing liquidity** (the old high before the sweep) when it gives at least 2R. |

The limit order is **cancelled** if:
- it is not filled within 12 candles (1 hour),
- the kill zone ends, or
- price reaches the target without filling it.

---

## 3. Kill zones: only Asia and New York

Times are in **New York time**. US daylight saving is handled automatically, so you don't change anything in March or November.

| Session | Default (NY time) | UTC (winter / summer) |
|---|---|---|
| **Asia kill zone** | 20:00 – 00:00 | 01:00–05:00 / 00:00–04:00 |
| **New York kill zone** | 07:00 – 10:00 | 12:00–15:00 / 11:00–14:00 |

London is not traded. **One trade per kill zone**, so at most 2 per day.

---

## 4. Risk & reward

Every trade risks a **fixed amount (1R)** and targets **2R**: risk 1 to make 2, i.e. **1 : 2**.

### Settings

| Input | Default | Meaning |
|---|---|---|
| `InpRiskMode` | `RISK_PERCENT` | `RISK_PERCENT` = % of balance, `RISK_FIXED_MONEY` = same $ amount every trade |
| `InpRiskPercent` | `0.5` | Risk per trade in % (percent mode) |
| `InpRiskMoney` | `50` | Risk per trade in account currency (fixed-money mode) |
| `InpRewardRisk` | `2.0` | Reward : risk. `2.0` = 1:2, `3.0` = 1:3 |
| `InpTPMode` | `TP_FIXED_RR` | Or `TP_LIQUIDITY`: target the opposing liquidity when it gives between `InpMinRR` and `InpMaxRR` |

The lot size is calculated so that **a stop-loss hit always costs exactly 1R**, however wide the stop is. A wide stop gives a smaller lot, and a tight stop gives a bigger lot. If even the minimum lot (0.01) would risk more than 1R, the trade is **skipped**; it never over-risks.

### What 1R and 2R look like in money (0.5% risk)

| Account | Risk (1R) | Reward (2R) | Full win with partial (+1.5R) |
|---|---|---|---|
| $1,000 | $5 | $10 | $7.50 |
| $5,000 | $25 | $50 | $37.50 |
| $10,000 | $50 | $100 | $75 |
| $25,000 | $125 | $250 | $187.50 |

With a $1,000 account, many gold setups will be skipped: 0.01 lot already risks $1 per $1 of price move, so a $6 stop costs $6, more than the $5 budget.

### The three possible outcomes of a trade

| Outcome | Result |
|---|---|
| Stop loss hit before +1R | **−1R** |
| Reaches +1R, then comes back to break-even | 50% closed at +1R, rest at entry + 0.1R → **≈ +0.55R** |
| Reaches the 2R target | 50% at +1R + 50% at +2R → **+1.5R** (more if the structure trail is still running) |

Set `InpUsePartial = false` for a pure 1:2 trade: each win is then **+2R**, but fewer trades get protected at break-even.

### Why 1:2 matters: break-even win rate

| Reward : risk | You are profitable above |
|---|---|
| 1 : 1 | 50% wins |
| **1 : 2** | **≈ 33% wins** (≈ 40% with the 50% partial) |
| 1 : 3 | 25% wins |

Example: 5 trades per week at 1:2 without partials, at 0.5% risk:
- 2 wins, 3 losses: +4R − 3R = **+1R ≈ +0.5%**
- 3 wins, 2 losses: +6R − 2R = **+4R ≈ +2%**
- 1 win, 4 losses: +2R − 4R = **−2R ≈ −1%**

### On the chart and panel

- **Chart:** every order draws a **red risk box** (entry → SL) and a **green reward box** (entry → TP). They are labelled with the money amounts, e.g. `RISK -USD 50.00` and `REWARD +USD 100.00  1:2.0`.
- **Panel (top-left):**
  - risk per trade in % and money, and the reward:risk setting
  - for a pending order: its risk, reward and RR
  - for an open trade: live P/L in money **and in R**, the reward still left, and whether the stop now **locks profit** or still **risks** money
  - today's and this week's result in money, %, and R
- **Journal:** the Experts log prints `RISK` and `REWARD` for every order.

---

## 5. Trade management

| Item | Rule |
|---|---|
| **At +1R** | Close 50%, move SL to entry + 0.1R. The trade can no longer become a loss. |
| **After that** | Trail the SL behind each new **M5 swing low** (buys) or **swing high** (sells): structure-based, no indicators |
| **Weekend** | Everything closed Friday 15:00 NY |

---

## 6. Filters and account protection

| Filter | Default |
|---|---|
| Risk per trade | see section 4 |
| Max trades per day | 2 (one per kill zone) |
| Daily loss limit | −2%, then stop for the day |
| Weekly loss limit | −4%, then stop for the week |
| Weekly profit target | Off (set e.g. `3.0` to stop after +3%) |
| Spread | No new setup if spread > $0.50 |
| News | No new setup 30 min before or after **high-impact USD news** (MT5 calendar, live only) |
| SL size | Skip if SL > 4 × ATR; minimum 0.5 × ATR |

The EA also **draws each setup on the chart** (FVG box, MSS line, "SSL/BSL swept" label, red risk box and green reward box) and shows a status panel. You can see why it did or didn't trade.

---

## 7. Realistic weekly expectations

- About **2–6 trades per week** (strict model plus two kill zones).
- A sweep + MSS + FVG model at 2R typically wins about **40–50%** of trades.
- At 0.5% risk, a good week is about **+1% to +3%**. Some weeks have no clean setups, and some weeks will be losing weeks.
- The daily and weekly limits keep a bad week small. Raise risk only **after** a solid backtest and demo period.

No strategy profits every week. Anyone who guarantees that is selling something.

---

## 8. Install and test

1. MT5 → **File → Open Data Folder** → `MQL5/Experts/` → copy `XAUUSD_ICT_H4Bias_M5.mq5` there.
2. Open in **MetaEditor** → **Compile** (F7).
3. **Strategy Tester** (Ctrl+R):
   - Symbol `XAUUSD` (or your broker's name, such as `GOLD` or `XAUUSDm`), timeframe **M5**
   - Modelling: **Every tick based on real ticks**
   - Period: at least **2–3 years**
   - Set **`InpServerGMTOffset`** to your broker's winter offset (most brokers use 2, i.e. GMT+2 in winter and GMT+3 in summer, so leave `InpServerFollowsUSDST = true`). The tester cannot detect this, and wrong values put the kill zones at the wrong hours.
4. Check: profit factor > 1.3, max drawdown < 15%, at least 150 trades.
5. **Demo-test for at least 4–6 weeks** before using real money.

### Parameters worth testing (keep it small to avoid curve-fitting)
- `InpFVGEntryLevel`: 0.0 (FVG edge, more fills) / 0.5 (CE) / 0.75
- `InpDisplacementATR`: 1.0 / 1.2 / 1.5
- `InpRewardRisk`: 1.5 / 2.0 / 3.0, and `InpTPMode`: fixed RR vs. opposing liquidity
- `InpUsePremiumDiscount`: on / off
- NY kill zone `07:00–10:00` vs. the ICT "silver bullet" hour `10:00–11:00`

Optimize on one period and confirm on a period it has not seen.

---

⚠️ **Disclaimer:** Trading gold with leverage carries a high risk of loss. This code is for educational purposes. Backtest and demo-test it yourself; past performance does not guarantee future results.
