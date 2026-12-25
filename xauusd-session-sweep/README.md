# XAUUSD Session Sweep

Your rules for gold on the **5-minute** chart, buys and sells, in the **New York** and **Asia** sessions.

* **MetaTrader 5** (places the trades): [`XAUUSD_SessionSweep.mq5`](XAUUSD_SessionSweep.mq5)
* **TradingView** (chart, backtest, alerts): [`XAUUSD_SessionSweep.pine`](XAUUSD_SessionSweep.pine)

**Not proven.** The rules gave only 17 trades in about three years of gold prices, and 1 winner in 8 on the most recent and best data (see [Results](#results)). Use a demo account first.

## Times

Both sessions use the same clock times, New York in New York time and Asia in Asia time (UTC+8: China, Hong Kong, Singapore). Summer time and your broker's clock are handled for you.

| | Clock time | New York, IST winter | New York, IST summer | Asia, IST all year |
|---|---|---|---|---|
| Range | 5:00–9:00 | 3:30–7:30 pm | 2:30–6:30 pm | 2:30–6:30 am |
| Sweep | 9:00–10:30 | 7:30–9:00 pm | 6:30–8:00 pm | 6:30–8:00 am |
| **Entry** | **10:00–11:00** | **8:30–9:30 pm** | **7:30–8:30 pm** | **7:30–8:30 am** |
| Open trade closed | 15:55 | 2:25 am | 1:25 am | 1:25 pm |

Gold does not trade for one hour a day (17:00–18:00 New York), which falls inside the Asia range. On Monday morning in Asia the range is shorter, because the market has just opened.

## Rules (buys; sells are the mirror image)

| # | Rule | How the bot reads it |
|---|---|---|
| 1 | Bias | The last completed 1H candle's EMA 14 is above the one before. The **entry price** must be in the lower half of the 5–9 range |
| 2 | Sweep | Price trades below the 5–9 low or an earlier session's low that was still untouched. New York uses Asia (20:00–00:00 NY) and London (02:00–05:00 NY); Asia uses London and New York (08:00–17:00 NY) |
| 3 | Confirm | First 5m close above the last swing high before the sweep low. The move must contain a strong up candle that leaves an FVG: at least as tall as the average of 14 candles, body at least half of it |
| 4 | Entry | Buy limit at the FVG midpoint. It only works from 10:00 to 11:00, then it is deleted |
| 5 | Stop | $0.50 below the sweep wick. No trade if that is more than **$15** from the entry |
| 6 | Target | 2R, only if an untouched high lies at or beyond it: the 5–9 range, the two earlier sessions, or the previous day |
| 7 | Limit | 1 trade a day, no trades on CPI, NFP and FOMC days |

"10 points" is read as a **$10** move in the gold price.

**Things your rules did not say, so I chose them.** Change them in the settings:

* **One trade a day covers both sessions.** The day starts at 18:00 New York, so an Asia trade uses it up and New York is skipped. Set *Max trades a day* to **2** for one in each session.
* **An open trade is closed at 15:55** session time.
* **Risk is 0.5%** of the account per trade.
* A new low after the MSS restarts the setup.
* In Asia, the news date is the Asian calendar date: the morning *before* the evening release is skipped, the morning after an FOMC decision is not.

## Results

The EA file itself, run in a test engine on 5-minute prices with a $0.30 spread, default settings. Spot XAUUSD history was not available here, so these are close stand-ins, limited to gold's trading hours.

| Prices | Session | Trades | Won | Result |
|---|---|---|---|---|
| Binance gold contract, Dec 2025 – 24 Dec 2026 (**closer to XAUUSD**) | New York | 3 | 0 | −3.0R |
| | Asia | 5 | 1 | −2.0R |
| PAXG gold token, Nov 2023 – Dec 2025 (thin trading, rougher) | New York | 5 | 4 | +4.0R |
| | Asia | 4 | 3 | +5.0R |
| **All** | | **17** | **8** | **+4.0R** |

* **17 trades prove nothing either way.** The two periods point in opposite directions.
* **Expect about 5 to 8 trades a year**, not one a day. The main reason is rule 1: after a sweep of the lows, the 1H EMA is usually falling. It blocked about half of the setups that were otherwise ready to check.
* With Asia on Tokyo time (UTC+9): 24 trades, 8 won, +0.3R. That is why it is only an option.
* No setting was tuned to improve these numbers.

## Install

**MetaTrader 5**

1. **File → Open Data Folder**, copy the `.mq5` file to `MQL5\Experts`.
2. Open it in MetaEditor and press **F7**. It should say 0 errors.
3. Drag it onto a **XAUUSD** chart and switch on **Algo Trading**. It always reads 5-minute candles, whatever the chart shows.
4. Keep the PC or VPS on during the sessions.

In the **Strategy Tester** set *Broker UTC offset in winter* to your broker's (2 for most gold brokers) and use *Every tick based on real ticks*. If your broker has no summer time, switch *Broker adds 1 hour in US summer time* off.

**TradingView**: open a **5-minute** XAUUSD chart, paste the script into the **Pine Editor**, **Add to chart**. For alerts choose the condition *Session Sweep* → *alert() function calls only*. TradingView fills an order when price only touches it and ignores the spread, so its results look a little better than real ones.

The status text says what each session is waiting for, or why there is no trade.

## News dates

CPI, NFP and FOMC days are built in for 2024 to 2027, and the bots stop trading after 2027 until the list is updated. The 2026 and 2027 dates come from web search results, because the official pages could not be opened from here, and release dates do change. Check them against [bls.gov/schedule](https://www.bls.gov/schedule/) and the [FOMC calendar](https://www.federalreserve.gov/monetarypolicy/fomccalendars.htm), and add changes under *More dates to skip*.

## How it was checked

* **Neither file has been compiled in MetaEditor or TradingView yet.** The EA was compiled as C++ against a stand-in for the MT5 functions; the Pine script ran in PineTS, an offline Pine engine. If either reports an error, send the message.
* The EA's trades matched a separately written Python version: all 17 above and 50 more on random prices.
* The Pine script, run on the weeks around those 17 trades, took all of them. It also took one the EA did not fill, because price only touched the entry.
* Buys and sells mirror each other: the same prices upside down gave the opposite trades.
* On random prices it won 34% and averaged about 0R, as it should: it does not look into the future.

To repeat a run: `tests/run.sh bars.csv trades.csv InpMaxTradesDay=2`

*Trading gold on leverage can lose more than you expect. This is a tool for testing, not financial advice.*
