# ICT CRT Gold Bot (MGC / GC)

This is a TradingView Pine Script v6 strategy for COMEX Gold futures, based on ICT **Candle Range Theory (CRT)**. It trades both buys and sells. TradingView sends the alerts to **TradersPost**, which places the orders on your **Tradovate / prop firm** account.

File: [`crt_gold_bot.pine`](crt_gold_bot.pine)

NinjaTrader 8 version: [`ninjatrader/CRTGoldBot.cs`](ninjatrader/CRTGoldBot.cs) (see [`ninjatrader/README.md`](ninjatrader/README.md)).

## Strategy rules

| Item | Rule |
|---|---|
| Instrument | MGC (micro gold) or GC (gold). Run it on a **5-minute** chart, e.g. `MGC1!`. The bot builds its own 15m candles from the 5m bars and finds the MSS, breaker and FVG on **15m** |
| Range candle | The 4H candle that opens at **2:00 AM New York** time (02:00–06:00 NY). Daylight saving is handled automatically |
| Entry window | 06:00–10:00 NY (the next 4H candle) |
| **Buy model** | Price sweeps the range **low**, then an entry-timeframe candle **closes above** the last swing high (MSS) back inside the range → **limit buy** at the **bullish breaker block** |
| **Sell model** | Price sweeps the range **high**, then an entry-timeframe candle **closes below** the last swing low (MSS) back inside the range → **limit sell** at the **bearish breaker block** |
| Swings | A swing high needs **2 lower highs before** and **2 lower highs after** it (5-candle swing; swing low: mirror). The MSS level is the last such swing before the sweep. Both counts are settings |
| Inside-bar filter | If the swing to break sits inside a bigger **mother candle** (its high–low contains every candle up to the swing), that swing is internal. The MSS must then close beyond the **mother candle's** low (sell) / high (buy). On/off setting |
| Breaker block | **Buy:** low L → high H → lower low (sweep) → close above H (MSS). Breaker = the whole **L → H leg**, **body to body** (lowest body to highest body). **Sell:** high H → low L → higher high (sweep) → close below L; breaker = **H → L leg**, body to body. Entry at **50% of the breaker** (setting: proximal edge) |
| Breaker candles | **Sell:** only the **red** candles of the H→L leg form the breaker. **Buy:** only the **green** candles of the L→H leg. Opposite candles at the ends of the leg (e.g. the big rally candle that made the swing) are left out. No breaker-colour candle → no breaker → FVG |
| Continuous leg | The breaker leg must be one continuous move. Buy (L→H): a red candle in the leg is allowed only if it is **completely inside the previous candle** (high and low). Sell (H→L): same for green candles. Otherwise no breaker (FVG fallback / no trade). On/off setting |
| Breaker vs FVG | **Breaker present → entry in the breaker** (50%), any 15m FVG is ignored |
| No breaker | If no breaker block is found after the MSS, the limit order goes at the **nearest open FVG (on the entry timeframe)** from the move between the sweep and the MSS. No breaker and no FVG → no trade |
| Unfilled order | Stays live after 10:00 AM. Cancelled if price reaches **TP1 without filling** the order, if price trades through the **stop level** first, or at **12:00 PM NY** (close-all time) |
| Stop loss | **4H sweep candle** (the 06:00–10:00 NY candle) **low** for a buy, **high** for a sell, measured up to the entry. Buffer is 0 ticks by default (setting) |
| TP1 | Range **midpoint**, 50% of the position. The stop **stays at the original SL** (no breakeven) |
| TP2 | **Opposite side** of the range, the remaining 50% |
| Time exit | Any open trade is closed at **12:00 PM NY** |
| News filter | On/off. Type news times (New York, `YYYY-MM-DD HH:MM`). From **2 min before to 2 min after** each time: no new setups, unfilled limit orders cancelled, open trades closed. Because the bot works on 5m bar closes, it goes flat at the close of the last 5m bar before the window |
| Size | A fixed number of contracts, 2 by default (1 to TP1, 1 to TP2) |
| Trades per day | **1** |
| Skip rule | If the entry is already past the midpoint, the trade is skipped. This can be changed to send the full size to TP2 |
| Chart marks | Each setup gets a label with **Entry, SL, TP1, TP2** prices and the risk in points. While a trade is live, price tags sit at the right end of the lines, and the panel (top right) lists the levels |
| Old entry | Set *Entry type* to **MSS candle close** to enter at market on the MSS candle instead of waiting for the breaker |

### Optional filters (all OFF by default)
- **Daily bias**: buys only after a bullish previous day, or only above the daily open; the reverse for sells.
- **Range size**: skip days when the 2 AM range is smaller or larger than a set number of points.
- **News days**: type in the dates to skip (e.g. CPI, FOMC, NFP) as `YYYY-MM-DD`. TradingView can't read a news calendar.
- **Day of week**: choose which weekdays to trade.

## How a setup looks (buy example)

```
02:00–06:00  4H range candle forms  ──► High H, Low L, Mid M
06:00–10:00  price trades below L  (sweep)          ▲ triangle marker
             15m candle closes above last swing high ──► "MSS ▲" dashed line + label
             bullish breaker = consecutive up candles that made that swing high (green box)
             limit BUY (qty 2) at top of breaker; filled when price retraces into it
             Stop = low of the 4H sweep candle (06:00–10:00)
             TP1  = M (1 contract), stop stays at 4H candle low
             TP2  = H (1 contract)
12:00        anything still open is closed
```

## Setup

### 1. TradingView
1. Open a **5-minute** chart of `MGC1!` (or `GC1!`).
2. Open the Pine Editor, paste in `crt_gold_bot.pine`, and click **Add to chart**.
3. In the strategy **Settings → Properties**, check the commission (the default is $0.62 per contract, for MGC; GC is higher) and the slippage.
4. Run the backtest in the **Strategy Tester** before you connect a live account.

### 2. TradersPost
1. Connect your Tradovate / prop firm account in TradersPost and create a **Strategy** for the gold contract.
2. Copy the strategy's **webhook URL**.
3. If TradersPost wants a different symbol than the chart ticker (`MGC1!`), type it into the input **TradersPost ticker**.

### 3. TradingView alert
1. Click **Alert** and set *Condition* to `CRT Gold`, with **Order fills only**.
2. **Message**: delete the default text and put only:
   ```
   {{strategy.order.alert_message}}
   ```
3. **Notifications → Webhook URL**: paste the TradersPost URL.
4. Set the expiration to open-ended and save.

### Messages the bot sends

| Event | JSON |
|---|---|
| Buy entry | `{"ticker":"MGC1!","action":"buy","quantity":2,"stopLoss":{"type":"stop","stopPrice":2650.3}}` |
| Sell entry | `{"ticker":"MGC1!","action":"sell","quantity":2,"stopLoss":{"type":"stop","stopPrice":2671.1}}` |
| TP1 on a long (partial) | `{"ticker":"MGC1!","action":"sell","sentiment":"bullish","quantity":1}` |
| TP1 on a short (partial) | `{"ticker":"MGC1!","action":"buy","sentiment":"bearish","quantity":1}` |
| SL / TP2 / time exit | `{"ticker":"MGC1!","action":"exit","sentiment":"flat"}` |

## ⚠️ Test in paper mode first

- **The webhook format is not verified.** It was written from my knowledge of TradersPost's JSON format; their documentation site couldn't be reached from the environment this was built in. Before going live, run it on a **TradersPost paper / Tradovate demo** account and confirm that:
  - the entry fills with the attached stop loss,
  - the TP1 partial closes **1** contract and does **not** flip or close the whole position,
  - the broker-side stop is reduced to the remaining contract after TP1. If it stays at 2 contracts it could open a reverse position. If that happens, turn off *Attach stop loss to entry signal* and let TradingView manage the exits.
- When the stop is hit, TradingView may send `exit` twice, once for each half. A second `exit` when you're already flat should be ignored; check this in paper mode too.
- Webhooks require a paid TradingView plan. The breaker limit order lives in **TradingView**, not at the broker: when TradingView fills it, the alert sends a **market** order, so the real fill can differ from the breaker price. Check how quickly fills arrive in paper mode.
- Prop firm rules (daily loss limit, consistency rules, news trading bans) are **not** enforced by the script.

This is not financial advice. Backtest it, forward test it on a demo account, and size it to fit your prop firm's drawdown rules.

## Test switches (all off by default)
| Setting | What it does |
|---|---|
| Min R:R to TP2 | Skip the setup if (entry → TP2) / (entry → SL) is below this value |
| Max stop loss (points) | Skip the setup if the stop is more than X points from the entry |
| Breakeven after TP1 | When TP1 fills, the TP2 contracts' stop moves to the entry price |
| Cancel at entry-window end | Unfilled limit order is also cancelled at 10:00 AM NY |

The setup label shows **R:R to TP2**. NinjaTrader prints one `CRTGoldBot SETUP ...` line per setup in the NinjaScript Output window.

## Classic CRT mode (on by default)
| Candle (4H, New York) | Role |
|---|---|
| **C1** 02:00–06:00 | Range: high / low / midpoint |
| **C2** 06:00–10:00 | Must **sweep** the range high **or** low and **close back inside** the range |
| **C3** 10:00–14:00 | Entry: 15m MSS + breaker / FVG limit order, new setups 10:00–13:00, everything flat at 14:00 |

- C2 swept the **low** and closed inside → **buy only**. C2 swept the **high** and closed inside → **sell only**.
- Both sides swept, no sweep, or C2 closed outside the range → **no trade** that day.
- If C3 trades beyond C2's extreme before the entry, the setup is cancelled.
- SL = C2's low (buy) / high (sell). TP1 = range midpoint, TP2 = opposite side of the range.
- Setting **Classic CRT** off → old model (setups 06:00–10:00, flat at 12:00).

