# ICT Sweep → MSS → FVG / OB / Breaker (XAUUSD & MGC, 5-minute)

A TradingView **Pine Script v6 strategy**, `ICT_Sweep_MSS_XAUUSD_MGC.pine`, with buy and sell setups.

## How to load it
1. Open a **5-minute** chart of `XAUUSD` (e.g. OANDA:XAUUSD) or `MGC1!` (COMEX micro gold).
2. Open Pine Editor, paste the file, click **Add to chart**.
3. Open the Strategy Tester to see the backtest. To get alerts, create an alert on the strategy (order fills) or use the "SELL/BUY limit" `alert()` messages.

## MetaTrader 5 version
The same strategy is available as an MT5 Expert Advisor: `ICT_Sweep_MSS_XAUUSD_MGC.mq5`.

1. In MT5, go to **File → Open Data Folder → MQL5 → Experts** and copy the `.mq5` file there.
2. Open it in MetaEditor (F4) and press **Compile** (F7).
3. Attach it to a **M5** chart of XAUUSD (or MGC if your broker offers it), and enable **Algo Trading**.
4. To backtest it, use the Strategy Tester with the "Every tick based on real ticks" or "1 minute OHLC" model.

**Set this input first: "Broker server time minus New York time".** MT5 runs on your broker's server clock, so the EA needs this offset to find the sessions.
* Most brokers run on GMT+2 in winter and GMT+3 in summer, which is **7 hours ahead of New York** all year. That's the default.
* To check yours, compare the time in Market Watch with the current New York time.
* The info panel on the chart shows the New York time the EA is using, so you can confirm it's right.

MT5-specific behaviour:
* **Points:** in the EA, "point" means a **$1.00 price move**, not MT5's internal `_Point` (0.01 on gold).
* **Market fill:** if price is already at or through the entry when the setup confirms, the EA enters at market with the same SL and TP. This matches TradingView, which fills such orders at the bar open.
* **Trade count:** trades per day are counted from your deal history, so the count survives a restart. If the EA is restarted, it also picks up its own unfilled order again.
* **Warm-up:** on start, the EA replays the last 1,000 bars to rebuild the liquidity levels before it trades.
* **Max risk:** the default **Auto** mode checks risk in **points on XAUUSD** (150 points) and in **account currency on other symbols** such as MGC ($150, using `OrderCalcProfit` so your broker's real contract size is used).

## Rules implemented

| Step | SELL setup | BUY setup |
|---|---|---|
| 1. Liquidity sweep | Wick above an untouched old high (swing high, Asia high or previous-day high) | Wick below an untouched old low (swing low, Asia low or previous-day low) |
| 2. Reverse + MSS | Close below the last internal swing low before the sweep, within 24 bars | Close above the last internal swing high before the sweep, within 24 bars |
| 3. Confluence in the MSS leg | Bearish FVG **and** (bearish order block **or** bearish breaker) | Bullish FVG **and** (bullish order block **or** bullish breaker) |
| 4. Entry (limit) | Breaker body (lower edge) if a breaker exists, else FVG midpoint | Breaker body (upper edge) if a breaker exists, else FVG midpoint |
| 5. Stop loss | Sweep swing high. Capped at 15 points | Sweep swing low. Capped at 15 points |
| 6. Target | Entry − 15 points | Entry + 15 points |

* **Sessions:** a setup is only placed, and only fills, during the Asia session (default 20:00–24:00 New York time) or the New York session (default 07:00–11:00). Unfilled orders are cancelled when the session ends. Both sessions can be changed in the inputs.
* **Max 2 trades per day.** The day starts at 18:00 New York time (the CME gold day roll).
* **1 lot / contract per trade**, one position at a time.
* **Max risk 150 per trade.** A setup whose stop would risk more is skipped.
* An unfilled order is also cancelled after 24 bars, or if price reaches the target without filling it.

## Definitions used
* **Order block:** for a sell, the last up-close candle before the drop from the sweep high. For a buy, the last down-close candle before the rally from the sweep low.
* **Breaker block** (ICT's definition): for a sell, the up-close candle in the swing low that the MSS broke. For a buy, the down-close candle in the swing high that the MSS broke.
* **FVG:** a 3-candle gap inside the MSS leg, at least 0.5 points, whose midpoint has not been traded through yet. The most recent one is used.

## Settings to check per instrument
| | MGC | XAUUSD (CFD) |
|---|---|---|
| 1 point | $1.00 price move | $1.00 price move |
| Units per lot | 1 | 100 (TradingView trades XAUUSD in ounces) |
| $ per point, 1 lot | $10 | $100 |
| 15-point stop, 1 lot | **$150** | **$1,500** |

With MGC, the 15-point stop on 1 contract is exactly the $150 max risk. With 1 standard lot of XAUUSD, a 15-point stop is $1,500, so on XAUUSD the risk limit is checked in **points** instead.

**Max risk measured in** (both versions) defaults to **Auto**: points on any symbol containing "XAU", account currency on everything else. You can still force **Currency** or **Points**.

## Not financial advice
This is a mechanical interpretation of the ICT concepts you described. Backtest it on your own data and forward-test it before risking money.
