# CRT Gold Bot for NinjaTrader 8

`CRTGoldBot.cs` is the NinjaTrader 8 version of the TradingView strategy in `../crt_gold_bot.pine`. The trading rules are the same: 2 AM NY 4H range, sweep, then MSS (5m if the range is under 25 points, 15m otherwise), then a limit order at the breaker / FVG. SL is at the 4H sweep candle; TP1 is the midpoint and TP2 the opposite side; everything is closed at 12 PM; 1 trade per day.

## What is different from the TradingView version
- **No webhook / TradersPost.** NinjaTrader sends orders directly to the account you pick (Tradovate, Rithmic, or a prop firm account such as Apex or Topstep connected through NinjaTrader).
- **Real bracket orders.** Each half of the position (`L1` = TP1 half, `L2` = TP2 half) gets its own stop loss and profit target at the broker. A TP1 fill only closes the L1 contracts; the L2 stop and target keep working.
- **15m series is native.** The strategy runs on a 5-minute chart and adds a 15-minute data series itself.
- Settings use on/off switches instead of drop-down lists (e.g. *Entry at 50% of zone*, *Bias: price vs daily open*).

## Install
1. In NinjaTrader 8: **New → NinjaScript Editor**.
2. Right-click **Strategies → New Strategy**, name it `CRTGoldBot`, and click through to the editor. Alternatively, copy `CRTGoldBot.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
3. Replace all the code with `CRTGoldBot.cs` and press **F5** to compile. Errors are listed at the bottom of the editor.

## Run
1. Open a **5-minute** chart of `MGC` (or `GC`) with the trading hours template **CME US Index Futures ETH** (or the default for the instrument, 6 PM–5 PM ET).
2. **Strategies → CRTGoldBot**, choose the account (start with **Sim101**), and set the settings.
3. Backtest first in the **Strategy Analyzer** (5-minute data). For more accurate limit fills, set *Order fill resolution* to **High** with 1-tick or 1-minute data.

## Check before going live
- Run on **Sim101** or a demo account for a few weeks, and compare entries with the TradingView version.
- Time zone: the strategy converts bar times to New York time using your NinjaTrader time zone setting (Tools → Options → General), so it works from India or anywhere else.
- Prop firm rules (daily loss limit, news bans, contract limits) are not enforced by the strategy.
- *Exit on session close* is on (30 s before the session ends) as an extra safety net.
