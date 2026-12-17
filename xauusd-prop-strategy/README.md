# XAUUSD Liquidity Sweep + MSS + EMA 14 Strategy for Prop-Firm Accounts

A rule-based gold (XAUUSD) strategy built on three things: a **liquidity sweep**, a **market structure shift (MSS)** and the **EMA 14**. Entries are found on **5-minute candles**, the bias comes from the **15-minute EMA 14**. It **trades only the Asia and New York killzones**. Its risk controls are built to pass and keep prop-firm accounts (FTMO, FundedNext, The5ers and similar).

| File | What it is |
|---|---|
| [`mt5/XAUUSD_SessionProp.mq5`](mt5/XAUUSD_SessionProp.mq5) | MetaTrader 5 Expert Advisor (live / demo / Strategy Tester) |
| [`tradingview/xauusd_session_prop.pine`](tradingview/xauusd_session_prop.pine) | TradingView Pine v6 strategy for quick visual backtests |
| [`tradingview/long_entry_module.pine`](tradingview/long_entry_module.pine) | TradingView buy-only entry module (see section 6) |
| [`tradingview/short_entry_module.pine`](tradingview/short_entry_module.pine) | TradingView sell-only entry module (see section 6) |
| [`ninjatrader/XauSweepMssEma14Prop.cs`](ninjatrader/XauSweepMssEma14Prop.cs) | NinjaTrader 8 strategy, same rules as the TradingView script (see section 6b) |
| [`images/`](images) | Sell and buy setup charts and the NY trend entry chart (section 2), entry / stop loss / target chart (section 3) |

> ⚠️ **Not financial advice.** Nothing here has been backtested on your broker's data yet. Before risking a paid challenge, run the backtest and forward-test steps in the checklist at the bottom.

**Setups at a glance:** see the [sell setup and buy setup charts](#2-entry-rules-m5-entry-m15-bias-sell-setup-and-buy-setup) in section 2. The charts are illustrations with made-up prices, not backtests.

---

## 1. The idea: liquidity sweep + MSS + EMA 14

**Timeframes:** everything that finds and enters the trade runs on **5-minute (M5) candles**: the sweep, the MSS, the EMA 14 touch, the FVG and the order block. Only the **bias** uses the **15-minute** chart: the last closed 15m candle above its EMA 14 → buys only, below → sells only.

Every trade is taken inside the **Asia or New York killzone** and follows the same 4 steps:

1. **Liquidity sweep:** price trades through a level where stops sit (a session high/low or the previous day's high/low).
2. **Market structure shift (MSS):** price reverses and a candle **closes through the last swing point** in the other direction **and beyond the 5-minute EMA 14**, in the direction of the 15-minute bias.
3. **Entry: pullback to the EMA 14.** After the MSS, price usually pulls back. The trade is entered when price **touches the EMA 14**. In the NY killzone, if price keeps moving without pulling back, the entry moves to the latest **FVG** with the stop at the **first order block** (see [NY trend entry](#ny-trend-entry-price-keeps-moving--fvg-entry-stop-at-the-first-order-block)).
4. **Exits:** stop beyond the sweep's extreme. **50% partial at 1R** and the stop moves to break-even. The **runner targets the opposite liquidity**.

| Killzone (New York time) | Liquidity it hunts | Close all trades at |
|---|---|---|
| **Asia** 20:00 – 00:00 | Prior NY session high/low (07:00–16:00), previous-day high/low | 02:00 |
| London 02:00 – 05:00 | *Not traded.* Its range becomes liquidity for NY | — |
| **New York** 07:00 – 11:00 | Asia range high/low (20:00–00:00), London range high/low (02:00–05:00), previous-day high/low | 13:30 |

Only one position is open at a time, at most **2 trades per day**, and every trade is closed before its session ends. **No overnight or weekend holding**, which many prop firms restrict.

---

## 2. Entry rules (M5 entry, M15 bias): sell setup and buy setup

The model trades **both directions**. Which side depends on which liquidity gets swept, filtered by the bias.

### Bias: EMA 14 on the 15-minute chart (default)

The bias is the **last closed 15-minute candle** compared with its EMA 14, checked when the 5m setup is confirmed (the MSS candle, or with the optional FVG / OB entry the later of the MSS and FVG candles). Only closed 15m candles are used, so it never repaints:

| Bias | Rule | Allowed setups |
|---|---|---|
| **Bullish** | Last closed 15m candle **above** its EMA 14 | **Buy setups only** |
| **Bearish** | Last closed 15m candle **below** its EMA 14 | **Sell setups only** |
| **Neutral** | Closed exactly on the EMA | No trade |

On top of the bias, the 5m MSS candle must close beyond the **5m EMA 14** (see the setups below).

- **Settings:** `InpBiasMode = BIAS_M15_EMA` and `InpBiasEMA = 14` (EA), or *Bias filter = M15 EMA* and *EMA length = 14* (TradingView). The same length (14) is used for the 5m entry EMA.
- **On the chart:**
  - TradingView draws two lines: the **5m EMA 14** (light blue, entry) and the **15m EMA 14** (purple steps, bias). The EA adds the M5 EMA to an M5 chart.
  - The panel (EA) and the killzone box (TradingView) show the current state, e.g. `M15 EMA14: price above -> BUY only`.
- **How it fits the model:**
  - After a sell-side sweep, the bullish 5m MSS candle must close above the 5m EMA 14 and the 15m bias must be bullish, so only strong reversals with the higher timeframe pass.
  - A weak reaction that breaks structure but stays below the EMA is skipped.
- **Other modes:** daily bias (yesterday's candle), H1 EMA 50/200, or off.

<details><summary>Daily bias mode (optional)</summary>

Read from **yesterday's daily candle**:

| Bias | Rule | Allowed setups |
|---|---|---|
| **Bullish** | Yesterday closed above the day before's high, **or** closed up (close > open) in the upper half of its range | **Buy setups only** |
| **Bearish** | Yesterday closed below the day before's low, **or** closed down in the lower half of its range | **Sell setups only** |
| **Neutral** | Anything else | No trade (set `InpTradeNeutral = true` to allow both) |

</details>

### Sell setup (price below EMA 14)

![Sell setup: liquidity sweep + MSS + EMA 14](images/ict2022-sell-setup.png)
*Illustration, made-up prices. Drawn with 15-minute candles for readability; on the 5m chart the same steps play out on 5-minute candles.*

1. **Buy-side liquidity is swept.** During the killzone, price trades **above** a session high (Asia H, London H, NY H) or the **PDH**. It must be the level's **first** trade-through. A level already taken before the killzone opened is "spent" and ignored.
2. **Bearish MSS.** Within **18 candles (1.5 h on M5)** of the sweep, a candle **closes below the last swing low** (a 2-bar swing point) that formed before the sweep.
3. **MSS candle closes below the EMA 14.** If it closes above the EMA, the setup is skipped.
4. **SELL when price pulls back up and touches the EMA 14.**
   - A sell limit sits on the EMA 14 and moves with it on every new candle, until price touches it and it fills.
   - The limit uses the EMA value of the last closed candle.
   - In the example: MSS at 09:00, the 09:45 candle's wick touches the EMA at 2644.7 → sell.
5. **Stop loss:** sweep high + 0.1 × ATR. The stop is at least 0.3 × ATR, and the setup is skipped if the stop is wider than 4 × ATR.
6. **Exits:**
   - **50% partial at 1R**, then the stop moves to break-even.
   - **Runner** goes to the **nearest untaken sell-side liquidity** below (Asia L, London L, NY L or PDL) if that is at least 1.5R away. Beyond 5R it is capped at 5R. If no level qualifies it uses a fixed 2R.

### Buy setup (price above EMA 14)

![Buy setup: liquidity sweep + MSS + EMA 14](images/ict2022-buy-setup.png)
*Illustration, made-up prices. Drawn with 15-minute candles for readability.*

1. **Sell-side liquidity is swept.** During the killzone, price trades **below** a session low (Asia L, London L, NY L) or the **PDL**, for the first time.
2. **Bullish MSS.** Within **18 candles (1.5 h)** of the sweep, a candle **closes above the last swing high** that formed before the sweep.
3. **MSS candle closes above the EMA 14.** If it closes below the EMA, the setup is skipped.
4. **BUY when price pulls back down and touches the EMA 14.** A buy limit sits on the EMA 14 and moves with it on every candle until it fills.
5. **Stop loss:** sweep low − 0.1 × ATR, with the same minimum and maximum as the sell setup.
6. **Exits:**
   - **50% partial at 1R**, then the stop moves to break-even.
   - **Runner** goes to the **nearest untaken buy-side liquidity** above (Asia H, London H, NY H or PDH), with the same 1.5R minimum, 5R cap and 2R fallback.

### NY trend entry: price keeps moving → FVG entry, stop at the first order block

In the **New York killzone**, a strong move often runs straight down (or up) after the MSS and never pulls back to the EMA 14, so the EMA order is missed. When that happens the setup switches to an **FVG entry**:

![NY trend entry: FVG entry with the stop at the first order block](images/ny-trend-fvg-entry.png)
*Illustration, made-up prices: what the TradingView strategy draws for a NY trend entry, with the script's default settings on the right. Not a TradingView screenshot and not a backtest. Drawn with 15-minute candles for readability; the script runs on 5m candles and its bar counts (18 to MSS, 24 to cancel) are set for M5. In the example: sweep of the Asia high; the first bearish FVG (2648.40–2649.00) starts on the sweep candle, so that candle is the OB (2649.00–2655.00); MSS at 07:45, three lower closes switch the order to the FVG at 08:00, sell fills at 2644.60 at 09:15, stop 2655.00 (1R = $10.40), partial at 2634.20, target London low 2620.25 (2.3R).*

| | Sell (price falling continuously) | Buy (price rising continuously) |
|---|---|---|
| **Trigger** | After the MSS, **3 closes in a row each lower** than the one before, the close **below the EMA 14** and the EMA **falling** | 3 closes in a row each higher, the close above a **rising** EMA 14 |
| **Entry** | Sell limit at the **latest bearish FVG** in the move: its bottom edge, or its 50% if the FVG is taller than $5 | Buy limit at the latest bullish FVG: its top edge, or its 50% if taller than $5 |
| **Stop loss** | **High of the first order block**: candle 1 of the **first bearish FVG** after the sweep. Later FVGs and OBs inside the move are ignored | **Low of the first order block**: candle 1 of the **first bullish FVG** after the sweep |
| **Exits** | Same as always: 50% at 1R, stop to break-even, runner to the opposite liquidity | Same |

- The switch only happens **before the EMA order fills**, within 24 candles (2 h) of the MSS. Once switched, the setup stays an FVG trade. It is cancelled if price doesn't return to the FVG within 24 candles of the switch, or when the killzone ends.
- If there is no order block (the first FVG formed before a new sweep extreme and no FVG came after it), the normal stop beyond the sweep extreme is used.
- The FVG must still be untouched, and the bias, min/max stop (0.3–4 ATR) and risk rules still apply. Position size is based on the OB stop. If the FVG is far below (above) the first OB, the stop can get wider than 4 ATR and the setup is skipped.
- **Asia is not affected.** It always uses the EMA-touch entry.
- **On the chart:** an *FVG (trend entry)* box, the first OB box (*Bearish OB* / *Bullish OB*, or *OB (stop)* if OB marking is off), and the labels `SELL limit FVG trend edge …` and `SL OB high …` (`BUY` / `OB low` for buys).
- **Settings:** `InpTrendFVG`, `InpTrendBars` (3) and `InpTrendOBBufATR` (stop buffer beyond the first OB, default 0) in the EA; *NY: FVG entry + OB stop when price moves continuously*, *Continuous move = N closes in a row* and *Trend FVG entry: stop buffer beyond the first OB* in TradingView. Turn it off to always use the EMA touch.

**For both setups:**
- The EMA limit is **cancelled** if price doesn't touch the EMA within **24 candles (2 h on M5)** of the MSS (`InpFVGExpiryBars` / *Cancel unfilled limit after N bars*), if price reaches the target first, or when the killzone ends.
- **Entry setting:** `InpEntryZone = ZONE_EMA` (EA) or *Entry = EMA touch* (TradingView) is the default. The older FVG and order-block entries are still available as options (see 7a). They need a displacement FVG after the MSS.
- **Optional:** a premium/discount filter. Sell only if the entry is in the upper half of the sweep leg, buy only in the lower half.

---

## 3. Trade management

![Entry, stop loss and target for a sell and a buy trade](images/entry-sl-target.png)
*Illustration, made-up prices (drawn with 15-minute candles; the levels work the same on 5m): where the entry, stop loss, 1R partial, break-even stop and target go, with the position size and the three possible results at 0.5% risk.*

- **Partial take-profit:** 50% of the position closes at +1R and the stop moves to entry + 0.05R. The EA remembers this across restarts, so it never takes a partial twice.
- **Runner** exits at the opposite liquidity (or 2R fallback), at break-even, or at session close.
- **Optional ATR trailing stop** after break-even. It is off by default.
- **Session flatten:** anything still open at the session's close time is closed at market.
- **Maximum 2 trades per day:** 1 filled trade per session (Asia + New York). Unfilled or cancelled limit orders don't count.

---

## 4. Prop-firm risk engine

Every limit is set **below** the firm's limit, so spread spikes and slippage don't breach your account.

| Rule | Default | Why |
|---|---|---|
| Risk per trade | **0.5%** of balance | 10 straight losses ≈ 5%. You survive bad streaks |
| Risk after a loss | **0.25%** until a winning trade or a new balance high | Two bad days cost much less of your loss buffers |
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

1. Open **XAUUSD on a 5-minute chart** (OANDA, FOREXCOM or your broker's feed). The script reads the 15-minute bias by itself.
2. **Pine Editor → paste `xauusd_session_prop.pine` → Add to chart.**
3. Settings → Properties: set the initial capital to your challenge size. Commission is preset to $7 per lot ($0.07 per oz).
4. *Trade direction* (Both / Long only / Short only) limits the script to one side. All other defaults match the EA: M5 entry, EMA-touch entry, M15 EMA 14 bias, 0.5% risk.

The Pine version follows the bars forward, while the EA re-scans the killzone on every new candle, so a few trades may differ. The news filter exists only in the MT5 EA.

### Long-only entry module

[`tradingview/long_entry_module.pine`](tradingview/long_entry_module.pine) is a short, standalone script that takes **buy trades only**, using the same rules:

1. **Sell-side sweep** in the Asia or NY killzone: price trades below the prior NY session low (Asia), the Asia or London range low (NY), or the previous-day low. It must be the level's first break.
2. **Bullish MSS** within 18 candles: a 5m candle closes above the last swing high **and** above the 5m EMA 14, with the last closed 15m candle above its EMA 14. Otherwise the chart shows *MSS below EMA - skip* or *15m bias not up - skip*.
3. **Buy limit on the 5m EMA 14**, re-priced every candle. It is cancelled if price doesn't touch the EMA within 24 candles (2 h) or the killzone ends.
4. **Stop** below the sweep low. **50% partial at 1R** with the stop moved to break-even, and the rest at 2R. Trades close at 02:00 (Asia) or 13:30 (NY).

The chart marks the sweep, the MSS, the entry/SL/TP lines and a green **BUY** label at the fill. The module sends alerts (create the alert with *Any alert() function call*) when a setup arms and when the order fills.

In the full script you can get the same thing with **Trade direction = Long only**. That version keeps the liquidity targets and the prop-firm risk engine.

### Short-only entry module

[`tradingview/short_entry_module.pine`](tradingview/short_entry_module.pine) is the mirror image. It takes **sell trades only**:

1. **Buy-side sweep** in the Asia or NY killzone: price trades above the prior NY session high (Asia), the Asia or London range high (NY), or the previous-day high. It must be the level's first break.
2. **Bearish MSS** within 18 candles: a 5m candle closes below the last swing low **and** below the 5m EMA 14, with the last closed 15m candle below its EMA 14. Otherwise the chart shows *MSS above EMA - skip* or *15m bias not down - skip*.
3. **Sell limit on the 5m EMA 14**, re-priced every candle. It is cancelled if price doesn't touch the EMA within 24 candles (2 h) or the killzone ends.
4. **Stop** above the sweep high. **50% partial at 1R** with the stop moved to break-even, and the rest at 2R. Trades close at 02:00 (Asia) or 13:30 (NY).

The chart marks the sweep, the MSS, the entry/SL/TP lines and a red **SELL** label at the fill, and the module sends the same alerts. In the full script, use **Trade direction = Short only**.

Both modules use a fixed 2R final target and have no daily-loss or drawdown limits. Use them to see entries; use the full script to judge prop-firm results.

### No entries on the chart? Check the diagnostics panel

The script shows a **Diagnostics** panel (top right) that counts every step. Each fill is marked with a green **BUY** or red **SELL** label.

| Panel row | If it shows a problem | Fix |
|---|---|---|
| Chart timeframe | Red, not 5 | Switch the chart to **5 minutes** |
| Point value / Skip: size rounds to 0 | Size-0 count above 0 (common on futures like `GC1!`) | Lower *Quantity step* (default 0.01) or use a spot XAUUSD symbol |
| Liquidity sweeps = 0 | No sweeps found | Check the session times; the chart needs data covering the Asia and NY sessions |
| MSS confirmed much lower than sweeps | Most sweeps get no MSS | Raise *Max bars from sweep to MSS* (default 18) |
| Skip: MSS not beyond EMA | MSS candles close on the wrong side of the EMA 14 | Expected; this is the EMA filter |
| Skip: stop > max SL | The EMA is too far from the sweep | Raise *Max SL distance* (default 4 ATR) |
| No EMA touch / cancelled | Price never pulled back to the EMA within 24 candles | Raise *Cancel unfilled limit after N bars* |
| NY trend -> FVG entry | How many NY setups switched to the FVG entry with the OB stop | Lower *Continuous move = N closes in a row* for more switches, raise it for fewer |
| Max drawdown | "hit … (stopped)" | The 8% drawdown was reached and trading stopped. *Stop trading for good after max drawdown* is **off** by default in TradingView so later entries stay visible |

Also make sure trade markers are on: strategy settings → **Style** → tick **Trades on chart**.

## 6b. Using the NinjaTrader 8 version

[`ninjatrader/XauSweepMssEma14Prop.cs`](ninjatrader/XauSweepMssEma14Prop.cs) is a NinjaScript strategy with the same rules and defaults as the TradingView script:
- Sweep → MSS → entry on the 5m EMA 14, with the bias from the last closed 15m candle.
- NY trend entry (FVG entry, stop at the first order block). The OB is candle 1 of the first FVG.
- 50% partial at 1R, then the stop goes to break-even; the runner targets the opposite liquidity.
- Risk: 0.5% (0.25% after a loss), 3% daily loss limit, 8% max drawdown, 1 trade per session, 2 per day.

**Install**
1. Copy the file to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open *Strategies → XauSweepMssEma14Prop*, press **F5** to compile.
3. Open a **5-minute chart** of gold: **MGC** (micro gold, $10 per $1 move) or **GC** ($100 per $1), or your broker's XAUUSD. Use the instrument's full (ETH) trading hours, so the Asia session is on the chart.
4. Right-click the chart → **Strategies** → add *XauSweepMssEma14Prop*. Set **Account size** to your challenge size, then enable it.

**Notes**
- **Time zone:** session times are New York time. The strategy converts bar times itself, whatever time zone NinjaTrader is set to.
- **Trading day:** *Trading day starts at (NY hour)* is **18** for CME gold (MGC / GC) and **17** for most forex XAUUSD feeds. It sets the previous-day high/low and the 2-trades-per-day cap.
- **Position size** is whole contracts. With $100k and 0.5% risk ($500), a $10 stop is 5 MGC but 0 GC (one GC contract would risk $1,000). Use **MGC** unless the account is large. *Skip: size rounds to 0* in the panel counts setups skipped for this reason.
- **Partial:** the order is sent as two legs, *ICT S partial* / *ICT L partial* (target at 1R) and *ICT S* / *ICT L* (target at the liquidity). With 1 contract there is no partial leg, but the stop still moves to break-even at 1R.
- **Limit orders** are re-sent on every candle while the setup is valid; that is how the EMA-touch limit follows the EMA. A setup that is no longer valid is simply not re-sent, so NinjaTrader cancels it at the end of the candle.
- **Daily loss and drawdown** are worked out from *Account size* plus the strategy's own closed and open P&L, not from your broker account. *Stop trading for good after max drawdown* is off by default, like in TradingView.
- **Chart:** the strategy draws the killzone boxes, liquidity lines, sweeps, MSS, FVG and OB boxes, entry / SL / TP / partial lines, BUY / SELL fill labels and a Diagnostics panel with the same rows as the TradingView table (top right). Turn *Show drawings* off for faster long backtests.
- **Not included:** the MT5 news filter and spread filter, and the *Extended* drawing mode.
- Run it in the **Strategy Analyzer** on 5-minute data first, then on a sim account, before any real or prop account.

---

## 7. What's drawn on the chart

Both the EA and the TradingView script draw every step of the model:

| Drawing | Meaning |
|---|---|
| **Killzone box** (blue = Asia, orange = NY) | The killzone's time span and its high/low |
| **Liquidity source ranges** (grey dashed boxes) | Asia range, London range, prior NY session: where the levels come from |
| **Liquidity lines** (red = highs, green = lows) | Session highs/lows and PDH/PDL. Solid = live, dashed + arrow/label = swept in the killzone, grey dotted = already taken before the killzone |
| **MSS line** (gold) | From the swing point to the candle that closed through it |
| **FVG box** (red = bearish, green = bullish) | The displacement gap, if one forms. The entry zone only with *Entry = FVG* |
| **OB box** (purple = bearish, blue = bullish) | The order block: candle 1 of the first FVG after the sweep. A marker, the stop for the NY trend entry, or the entry zone with *Entry = Order block*, see 7a |
| **Entry / SL / TP lines** (orange / red / green) | The limit order, stop and final target with its liquidity name and R:R. With the EMA-touch entry they move with the EMA until the order fills |
| **Partial line** (green dotted) | Where 50% is taken at 1R and the stop moves to break-even |
| **Bias** (killzone box title / EA panel) | EMA 14 mode: `price above -> BUY only` or `price below -> SELL only`. Daily mode: BULLISH / BEARISH / NEUTRAL |
| **EMA 14 lines** | Light blue = 5m EMA 14 (entry). Purple steps = 15m EMA 14 (bias, last closed 15m candle) |

### 7a. How FVG and OB are marked

The EA and the TradingView script mark both zones for you. The rules below are what they use, so you can also find the zones by hand on an M5 chart.

> With the default **EMA-touch entry**, the FVG and OB are **not needed**. They are still drawn when they appear (OB marking can be turned off), and they become the entry zone only if you pick *Entry = FVG* or *Order block*.

**Fair value gap (FVG): three candles, a gap between candle 1 and candle 3**

| | Bearish FVG (sell setup) | Bullish FVG (buy setup) |
|---|---|---|
| Condition | Candle 1 **low** is above candle 3 **high** | Candle 1 **high** is below candle 3 **low** |
| Middle candle | Big bearish body (≥ 0.8 × ATR): the displacement | Big bullish body (≥ 0.8 × ATR) |
| Box top | Candle 1 low | Candle 3 low |
| Box bottom | Candle 3 high | Candle 1 high |
| Minimum size | Gap ≥ 0.1 × ATR (`InpMinFVGATR` / *Min FVG*) | Same |
| Where | After the sweep, up to the MSS candle or the candle right after it | Same |

- The box starts at candle 1 and is labelled *Bearish FVG* or *Bullish FVG*.
- **Entry:**
  - The limit order goes at the near edge of the box: the bottom for a sell, the top for a buy.
  - If the box is taller than **$5.00** (`InpLargeFVG` / *Large FVG*), the order goes at its **50% midpoint** (CE) instead.
- A gap that price fills before the entry, or that is older than 24 candles, is not traded.

**Order block (OB): the first candle of the first FVG**

| | Bearish OB (sell setup) | Bullish OB (buy setup) |
|---|---|---|
| Candle | **Candle 1 of the first bearish FVG** after the sweep: the candle just before the big bearish displacement candle | **Candle 1 of the first bullish FVG** after the sweep: the candle just before the big bullish displacement candle |
| Why it matters | Price broke down from it and left a gap: the move started there | Price rallied from it and left a gap |
| Box | That candle's high to low. Its **low is the FVG's top** | That candle's high to low. Its **high is the FVG's bottom** |
| Drawn when | The MSS is confirmed, or as soon as the FVG forms if that comes after the MSS | Same |

- Only the **first** FVG after the sweep counts. Candle 1 can be the sweep candle itself. Later FVGs in the move don't create a new OB.
- If price makes a new sweep extreme before the MSS, the OB is reset and the next FVG after the new extreme sets it.
- No FVG after the sweep = no OB.
- The box is labelled *Bearish OB* or *Bullish OB*. It stops at the killzone end, or extends right in *Extended* mode.
- Turn it off with `InpDrawOB = false` or by unticking *Mark order blocks (OB)*.

**How OB and FVG work together**

- The OB sits right on top of the first FVG for a sell (right below it for a buy): its low (high) is the FVG's far edge.
- With *Entry = FVG*, the FVG is the entry and the OB is context (see *Entry zone* below to enter on the OB instead):
  - **Stop:** the stop goes above the sweep high (below the sweep low). That also places it beyond the OB, so the OB being respected = the trade idea still holds.
  - **Confluence:** when the FVG overlaps or touches the OB, the setup is stronger.
  - **Invalidation:** a candle **closing** through the far side of the OB means the setup has failed, even before the stop is hit. You can close the trade by hand.

**Entry zone options: EMA touch (default), FVG or order block**

| Setting | EA | TradingView | Limit order goes at |
|---|---|---|---|
| **EMA touch** (default) | `InpEntryZone = ZONE_EMA` | *Entry = EMA touch* | On the EMA 14, re-priced every candle until price touches it. No FVG needed. In NY, a continuous move switches it to the latest FVG with the stop at the first OB (see section 2) |
| **FVG** | `InpEntryZone = ZONE_FVG` | *Entry = FVG* | FVG near edge: bottom for a sell, top for a buy |
| **Order block** | `InpEntryZone = ZONE_OB` | *Entry = Order block* | OB near edge: OB **low** for a sell, OB **high** for a buy (= the far edge of the first FVG) |

- The FVG and OB modes need the full model first: sweep, MSS **and** a displacement FVG. With *Order block*, the FVG is the confirmation and the order sits deeper, at the OB.
- *Entry inside the zone* (`InpFVGEntry` / *Edge* or *50% (CE)*) and the **$5 large-zone rule** (`InpLargeFVG`) work for both zones. An OB taller than $5 is entered at its 50% level (the "mean threshold").
- The stop stays beyond the sweep extreme, so it is always beyond the OB too. Targets, partial, break-even and risk rules are unchanged.
- The OB is always drawn when it is the entry zone, even with OB marking turned off.
- The chart's entry label shows the entry used, e.g. `SELL limit EMA14 touch 2644.67`, `SELL limit OB edge 2647.40` or `BUY limit FVG 50% 2630.00`.

| | FVG entry | OB entry |
|---|---|---|
| Price | Closer to the market | Deeper: better price, smaller stop, higher R:R |
| Fills | More trades fill | Fewer fills: price often only retraces into the FVG and leaves |
| Best for | Strong, fast displacement | Slower markets with deep retracements |

Backtest both on your broker's data before you choose. If OB entries fill too rarely, go back to FVG.

**Marking them by hand (TradingView drawing tools)**

1. Find the liquidity sweep: a wick through a session high/low or the PDH/PDL inside the killzone.
2. Wait for the MSS: a candle body closing through the last swing low (sell) or swing high (buy).
3. **FVG:** in the displacement leg, find three candles where candle 1's wick and candle 3's wick don't overlap. Draw a rectangle over the empty space between them.
4. **OB:** take candle 1 of the **first** FVG after the sweep. Draw a rectangle from its high to its low and extend it right.
5. Put a limit order at the FVG edge (or its midpoint if the FVG is taller than $5). Put the stop beyond the sweep extreme.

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
   - Compare different large-FVG thresholds ($3 / $5 / $8), EMA-touch vs FVG vs order-block entry, edge vs always-50% entry, liquidity target vs fixed 2R, partial on/off, and EMA 14 bias vs daily bias vs off.
2. **Out-of-sample:** tune on e.g. 2023–2024, then confirm on 2025–2026 without changing anything. If it only works on the tuned period, it is curve-fit.
3. **Forward test 2–4 weeks on a free trial or demo** from the same prop firm, to confirm their spreads, execution and server time.
4. **Read your firm's rules.** Check news trading, minimum trading days, consistency rules, EA/copy-trading permissions and whether the daily loss counts from balance or equity. Then adjust the inputs.
5. Gold moves fast. Never raise risk above 1% per trade on a prop account.

---

## 9. Ideas to improve the strategy

Ranked by expected impact for a prop account. Backtest each change on its own before keeping it.

✅ **Ideas 1–3 are now built in** and on by default. Each one can be switched off in the inputs to compare.

1. ✅ **Target the opposite liquidity, with a partial** (`InpTargetMode`, `InpPartialR`, `InpPartialPct`). Take 50% at 1R and move the stop to break-even. Run the rest to the next opposing liquidity (e.g. Asia low or PDL) instead of a fixed 2R. ICT entries often reach the opposite pool, and the partial makes prop-firm drawdown much smoother.
2. ✅ **Bias filter** (`InpBiasMode`: M15 EMA 14 by default, or daily / H1 EMA). Only take setups in the direction of the higher-timeframe "draw on liquidity", e.g. the H4/daily market structure or which side of the previous day's range price is heading to. Counter-bias sweeps are where most ICT losses come from.
3. ✅ **Dynamic risk** (`InpRiskAfterLossPct`). Drop to 0.25% after a losing trade and go back to 0.5% after a win or a new equity high. Two bad days then cost much less of the daily and max-loss buffers.
4. **Silver Bullet window.** Test NY entries restricted to **10:00–11:00 NY** (and 08:30–11:00) versus the full 07:00–11:00. The narrower windows often have cleaner displacement on gold.
5. **Range and ADR filters.** Skip NY when the Asia + London range is already more than about 1.5× the H1 ATR. Skip a trade if gold has already moved over about 80% of its average daily range, because there is little room left to 2R.
6. **OTE entry.** Require the FVG to sit in the 62–79% retracement of the sweep-to-MSS leg (a stricter premium/discount filter). Expect fewer trades but a higher win rate.
7. **SMT divergence.** Confirm the sweep with silver (XAGUSD) or DXY. For example, gold makes a higher high but silver doesn't.
8. **Time stop.** Close the trade if it hasn't reached +0.5R within about 18 M5 candles (1.5 h). Stalled ICT trades usually fail.
9. **Day-of-week and news-day filters.** Check results by weekday. Consider skipping CPI, NFP and FOMC days entirely, not just the 30-minute window.
10. ✅ **Lower-timeframe entry.** Entries now run on M5 with the M15 bias (`InpEntryTF = PERIOD_M5`). Next step to test: an M1 refinement inside the M5 setup.

