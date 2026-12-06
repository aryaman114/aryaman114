# XAUUSD ICT Algo: 4H Structure Bias + 5M Sweep → MSS → FVG

An MT5 Expert Advisor for gold (XAUUSD) built on **ICT (Inner Circle Trader) concepts**. It uses **no moving averages**:

- Every trade risks **1R** and targets **1R** (**1 : 1**), sized from your % or $ risk.
- **4H** decides the higher-timeframe bias from **market structure** (break of structure) and **premium/discount**.
- **15M** decides the **intraday bias** from the last **market structure shift (MSS)**. By default a trade is taken only when the 4H bias and the intraday MSS bias agree.
- **5M** times the entry: **liquidity sweep → market structure shift with displacement → limit entry in the fair value gap**.
- It trades **only in the Asia and New York kill zones**, and takes both buys and sells.

Files:
- MetaTrader 5: [`XAUUSD_ICT_H4Bias_M5.mq5`](XAUUSD_ICT_H4Bias_M5.mq5)
- TradingView (Pine Script v6): [`XAUUSD_ICT_H4Bias_M5.pine`](XAUUSD_ICT_H4Bias_M5.pine), see [section 9](#9-tradingview-version)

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

### 1b. Intraday bias: market structure shift (MSS)

![Intraday bias from the MSS](mss_bias.png)

The EA also reads closed **15-minute** candles (changeable) and tracks their structure the same way:
- A close through a swing **in the direction of the trend** is a **BOS**: the trend continues.
- A close through a swing **against the trend** is a **market structure shift (MSS)**: the trend flips.

**The last MSS sets the intraday bias.**

| Last 15M MSS | Intraday bias |
|---|---|
| A candle **closed above the last swing high** while structure was bearish | **Bullish**: look for buys |
| A candle **closed below the last swing low** while structure was bullish | **Bearish**: look for sells |

**Which direction is traded** (input *Bias mode* / *Trade direction decided by*):

| Mode | Buys when | Sells when |
|---|---|---|
| **H4 + intraday MSS agree** (default) | H4 bullish **and** last 15M MSS bullish | H4 bearish **and** last 15M MSS bearish |
| **Intraday MSS only** | Last 15M MSS bullish | Last 15M MSS bearish |
| **H4 only** (old behaviour) | H4 bullish | H4 bearish |

If H4 and the intraday MSS disagree in the default mode, nothing is traded. The panel shows "H4 and MSS disagree".

**Other settings:**
- **Expiry:** *Intraday bias expires N hours after its MSS* (0 = never). Use 8–12 to require a fresh shift each session.
- **Timeframe:** use 15M (default) for a steady intraday bias, 5M for faster flips, 1H for slower ones.

The 5M entry model below still needs its **own** sweep → MSS → FVG in the intraday bias direction.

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
| **Take profit** | **1R (1:1)** by default. Optional: target the **opposing liquidity** (the old high before the sweep) when it gives at least 1R. |

The limit order is **cancelled** if:
- it is not filled within 12 candles (1 hour),
- the kill zone ends, or
- price reaches the target without filling it.

---

### Final entry, stop loss and target (quick reference)

![Final entry, stop loss and target](trade_plan.png)

| | BUY | SELL |
|---|---|---|
| **Entry** | Buy limit at FVG 50% = (FVG top + FVG bottom) ÷ 2 | Sell limit at FVG 50% = (FVG top + FVG bottom) ÷ 2 |
| **Stop loss** | Sweep low − 0.1 × ATR | Sweep high + 0.1 × ATR |
| **Target (1:1)** | Entry + (Entry − SL) | Entry − (SL − Entry) |
| **Lot size** | Risk $ ÷ (risk distance × $100) | same |
| **Cancel** | Not filled in 1 h, kill zone ends, or target reached first | same |

**Worked example (BUY, $10,000 account, 0.5% risk = $50):**
- **FVG:** 2402.40 – 2403.60, so **entry = 2403.00**
- **Sweep low:** 2399.40, ATR 1.60, so **SL = 2399.40 − 0.16 = 2399.24** (risk distance 3.76)
- **Target:** 2403.00 + 3.76 = **2406.76**
- **Lots:** 50 ÷ (3.76 × 100) = **0.13 lots**, so a loss is −$48.88 and a win is +$48.88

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

Every trade risks a **fixed amount (1R)** and targets the **same amount (1R)**: risk 1 to make 1, i.e. **1 : 1**.
The whole position stays open until it hits the stop loss or the take profit. There is no partial close and no break-even move, because the target is already at +1R.

### Settings

| Input | Default | Meaning |
|---|---|---|
| `InpRiskMode` | `RISK_PERCENT` | `RISK_PERCENT` = % of balance, `RISK_FIXED_MONEY` = same $ amount every trade |
| `InpRiskPercent` | `0.5` | Risk per trade in % (percent mode) |
| `InpRiskMoney` | `50` | Risk per trade in account currency (fixed-money mode) |
| `InpRewardRisk` | `1.0` | Reward : risk. `1.0` = 1:1, `1.5` = 1:1.5, `2.0` = 1:2 |
| `InpUsePartial` | `false` | Partial close. Only useful with RR > 1 (e.g. RR 2 + partial at 1R) |
| `InpTPMode` | `TP_FIXED_RR` | Or `TP_LIQUIDITY`: target the opposing liquidity when it gives between `InpMinRR` (1.0) and `InpMaxRR` |

The lot size is calculated so that **a stop-loss hit always costs exactly 1R**, however wide the stop is. A wide stop gives a smaller lot, and a tight stop gives a bigger lot. If even the minimum lot (0.01) would risk more than 1R, the trade is **skipped**; it never over-risks.

### What 1R looks like in money (0.5% risk)

| Account | Risk (loss = −1R) | Reward (win = +1R) |
|---|---|---|
| $1,000 | −$5 | +$5 |
| $5,000 | −$25 | +$25 |
| $10,000 | −$50 | +$50 |
| $25,000 | −$125 | +$125 |

With a $1,000 account, many gold setups will be skipped: 0.01 lot already risks $1 per $1 of price move, so a $6 stop costs $6, more than the $5 budget.

### Why win rate matters at 1:1

At 1:1 a win and a loss are the same size, so **you only make money if you win more than half your trades**. Spread and commission are paid on every trade, so in practice you need roughly **53–55%+ wins**.

| Reward : risk | Break-even win rate (before costs) |
|---|---|
| **1 : 1** | **50%** |
| 1 : 1.5 | 40% |
| 1 : 2 | 33% |

The upside of 1:1 is that the target is closer, so it gets hit more often and trades are shorter. The downside is that it has no room for a below-50% week.

Example: 5 trades per week at 1:1, at 0.5% risk:
- 4 wins, 1 loss: +4R − 1R = **+3R ≈ +1.5%**
- 3 wins, 2 losses: +3R − 2R = **+1R ≈ +0.5%**
- 2 wins, 3 losses: +2R − 3R = **−1R ≈ −0.5%**

### On the chart and panel

- **Chart:** every order draws a **red risk box** (entry → SL) and a **green reward box** (entry → TP). They are labelled with the money amounts, e.g. `RISK -USD 50.00` and `REWARD +USD 50.00  1:1.0`.
- **Chart (MT5):** every intraday **15M MSS** is drawn as a green/red line from the broken swing, labelled `M15 MSS up: intraday BULLISH (buys)`.
- **Panel (top-left):**
  - H4 bias, intraday MSS bias (level and time of the last MSS) and the resulting trade direction
  - risk per trade in % and money, and the reward:risk setting
  - for a pending order: its risk, reward and RR
  - for an open trade: live P/L in money **and in R**, the reward still left, and whether the stop now **locks profit** or still **risks** money
  - today's and this week's result in money, %, and R
- **Journal:** the Experts log prints `RISK` and `REWARD` for every order.

---

## 5. Trade management

| Item | Rule |
|---|---|
| **Default (1:1)** | Hold the full position until **SL (−1R)** or **TP (+1R)**. No partial, no break-even move. |
| **If you raise RR (e.g. 2.0)** | At `InpPartialAtR` (+1R) the SL moves to entry + 0.1R (and closes 50% if `InpUsePartial = true`). After that the SL trails behind each new **M5 swing low/high**. |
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
- At 1:1 the win rate **must stay above about 53%** (after spread) to make money. Measure this in the backtest; don't assume it.
- At 0.5% risk, a good week is about **+0.5% to +1.5%**. Some weeks have no clean setups, and some weeks will be losing weeks.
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
- `InpRewardRisk`: 1.0 / 1.5 / 2.0 (compare the win rate *and* the net profit), and `InpTPMode`: fixed RR vs. opposing liquidity
- `InpUsePremiumDiscount`: on / off
- NY kill zone `07:00–10:00` vs. the ICT "silver bullet" hour `10:00–11:00`

Optimize on one period and confirm on a period it has not seen.

---

## 9. TradingView version

[`XAUUSD_ICT_H4Bias_M5.pine`](XAUUSD_ICT_H4Bias_M5.pine) is the same strategy as a TradingView **strategy** script (Pine Script v6), so you can backtest it in the Strategy Tester and get alerts.

### Install
1. Open a **5-minute XAUUSD** chart (for example `OANDA:XAUUSD`).
2. Open **Pine Editor** (bottom panel) and delete the template.
3. Paste the whole `.pine` file, click **Save**, then **Add to chart**.
4. Results appear in the **Strategy Tester** tab. Open **Settings** (gear icon) to change any input.

### What it marks on the chart
Each item can be switched on or off in **Settings → Inputs → Chart markings**.

| Marking | What you see |
|---|---|
| **H4 structure** | `H4 HH / HL / LH / LL` swing labels, dotted H4 swing levels, gold `H4 BOS ▲ / ▼` line and label |
| **Intraday MSS** | Green / red line from the broken 15M swing to the candle that closed through it, labelled `15m MSS ▲ intraday BULLISH: buys` / `▼ intraday BEARISH: sells`; light green / red background while the intraday bias is bullish / bearish |
| **Premium / discount** | H4 dealing range shaded **red (premium, sell zone)** above the EQ 50% line and **green (discount, buy zone)** below, named at the right edge |
| **PDH / PDL** | Previous day high and low lines with price labels |
| **Kill zones** | A box around each **Asia** (purple) and **New York** (blue) session, growing with the session high and low |
| **M5 swings** | Small triangles above swing highs and below swing lows |
| **Liquidity** | **BSL** lines above swing highs and **SSL** lines below swing lows, extended until price takes them, then marked `BSL swept` / `SSL swept` |
| **Fair value gaps** | Every FVG (green ▲ / red ▼), extended until filled, then greyed out |
| **Traded setup** | `1. SWEEP`, `2. MSS` line, `3. FVG` box, `4. ENTRY`, red **SL / risk** box and green **TP / reward** box, labelled with price, quantity and money |
| **Cancelled orders** | `x cancelled: expired / kill zone ended / target reached without fill` |
| **Results** | `WIN +$48.88 (+1.0R)` / `LOSS -$48.88 (-1.0R)` at the exit |
| **Panel** | H4 bias, intraday (MSS) bias, trade direction, kill zone, status, risk, reward:risk, open order/trade, today, this week, net profit |

### Modification options (Settings → Inputs)
| Group | You can change |
|---|---|
| **H4 bias** | Bias timeframe (default 4H), swing strength, premium/discount filter on/off |
| **Intraday bias (MSS)** | **Trade direction decided by**: H4 + intraday MSS agree / intraday MSS only / H4 only; MSS timeframe (default 15M); MSS swing strength; bias expiry in hours |
| **M5 entry** | Swing strength, sweep window, liquidity look-back, ATR length, displacement size, minimum FVG size, **entry level inside the FVG** (edge / 50% / far edge), order expiry |
| **Risk & reward** | Risk mode (% or fixed money), risk %, risk money, **reward:risk** (1:1 default), SL buffer, min/max SL, quantity step, break-even on/off + trigger + lock, structure trailing on/off |
| **Account protection** | One trade per kill zone, max trades per day, daily and weekly loss limits, weekly profit target |
| **Kill zones** | Asia on/off + times, New York on/off + times (NY time), cancel at session end, Friday close on/off + time |
| **Chart markings** | Every marking above on/off, max liquidity lines, max open FVGs |
| **Style** | Colours (bullish, bearish, liquidity, MSS/BOS, setup FVG, Asia, NY, entry/EQ), label and panel text size, line width, liquidity line style, FVG transparency, risk/reward box length, panel position |

**Properties** tab (TradingView's own settings): initial capital, commission, slippage, and the "verify price for limit orders" option.

### Alerts
**Create alert** → condition **XAU ICT** → **"alert() function calls only"**. Each new order sends a message like this:
`XAUUSD ICT BUY LIMIT 2403.00 | SL 2399.24 | TP 2406.76 | qty 13 | risk -$48.88 | reward +$48.88`

### Quantity
TradingView sizes orders in **units**:
- On `OANDA:XAUUSD`, 1 unit = 1 oz = 0.01 lot, so `qty 13` means 0.13 lots.
- The script uses `syminfo.pointvalue`, so it also sizes correctly on futures (e.g. `GC1!`). Set the **Quantity step** input to 1 there.

### Differences from the MT5 bot
| Feature | MT5 | TradingView |
|---|---|---|
| H4 structure bias, premium/discount | ✅ | ✅ (non-repainting, uses the last closed H4 bar) |
| Intraday bias from 15M MSS (3 modes, expiry) | ✅ | ✅ (non-repainting, uses the last closed 15M bar) |
| Sweep → MSS → FVG entry, limit at CE | ✅ | ✅ |
| Asia + NY kill zones, NY time, DST automatic | ✅ | ✅ |
| Risk % or fixed money, reward:risk (1:1 default) | ✅ | ✅ |
| Break-even and structure trail (optional) | ✅ | ✅ |
| Partial close | ✅ | ❌ (not needed at 1:1) |
| Opposing-liquidity target mode | ✅ | ❌ (fixed RR only) |
| News filter | ✅ (MT5 calendar) | ❌ (no calendar in Pine; avoid trading around NFP, CPI and FOMC yourself) |
| Spread filter | ✅ | ❌ (set spread or slippage in the strategy's **Properties** instead) |

TradingView fills limit orders on candle data, not real ticks, so its results are an approximation. Treat the MT5 "real ticks" backtest as the more accurate one.

---

⚠️ **Disclaimer:** Trading gold with leverage carries a high risk of loss. This code is for educational purposes. Backtest and demo-test it yourself; past performance does not guarantee future results.
