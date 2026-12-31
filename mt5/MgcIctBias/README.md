# MgcIctBias for MetaTrader 5

The NinjaTrader 8 strategy `MgcIctBias.cs` as an MT5 Expert Advisor, for spot gold (XAUUSD), set up for overnight trading
on a $50K account with a $4,000 maximum loss and a 3% daily loss.

| File | What it is |
|---|---|
| `MgcIctBias.ex5` | the trading bot, ready to use |
| `MgcIctBias_ExportNews.ex5` | script that saves the news history for backtests, ready to use |
| `*.mq5` | the source code of both |
| `Recommended.set` | the default trading settings of the bot, to go back to them at any time |
| `Compare-with-NinjaTrader.set` | settings of the NinjaTrader version, for a backtest against the NinjaTrader report |

## Install

1. In MT5: **File > Open Data Folder**. Copy `MgcIctBias.ex5` to `MQL5\Experts` and `MgcIctBias_ExportNews.ex5` to `MQL5\Scripts`.
2. In the Navigator window: right click, **Refresh**. (Or copy the `.mq5` files, open them in MetaEditor and press **F7**.)
3. **Tools > Options > Expert Advisors**: tick *Allow WebRequest for listed URL* and add `https://nfs.faireconomy.media`.
   Without the news calendar the bot takes no trades.
4. **Tools > Options > Charts**: set *Max bars in chart* to 50,000 or more.
5. Put the bot on a XAUUSD chart (any period) and switch **Algo Trading** on. The status box shows what it is doing.

The PC must stay on, with the right time and time zone. A VPS works too.

## Settings to check first

| Setting | Default | Meaning |
|---|---|---|
| Loss per trade ($) | 200 | You choose the loss, the lot is calculated from the stop distance, spread included |
| Raise the loss after this closed profit | 4000 | Automatic lot only. Counted from the account size, open trades do not count. 0 = off |
| Loss per trade from that profit on ($) | 400 | Below +$4,000 closed profit the bot goes back to the first amount by itself |
| Second raise after this closed profit | 8000 | Works the same way, and only while the first raise is on. 0 = off |
| Loss per trade after the second raise ($) | 600 | Below +$8,000 closed profit the bot goes back to $400 |
| Stop (x 1H ATR) | 2.5 | Pullback trades. The NinjaTrader version uses 2.0 |
| Lot size | Automatic | The other choice is the NinjaTrader size: whole contracts, 1 MGC = 0.10 lot |
| Largest lot | 1.0 | Upper limit for the calculated lot |
| Firm: maximum loss | 4000, fixed | The account may never fall to $46,000. *Trailing* would follow your best day end |
| Firm: daily loss | 3%, from the balance | From the balance at the start of the day, open trade included. Below $50,000 it is 3% of that lower balance |
| Stop this many $ before a firm limit | 100 | The bot stops at -$1,400 on the day and at a balance or equity of $46,100 |
| Stop trading at total profit | 0 (off) | Set your evaluation target here, for example 3050 |
| Hold trades overnight | on | Off = every trade is closed at 16:45 New York |

The trading day runs from 18:00 to 17:00 New York time. If your firm resets the daily loss at another hour, its number can
differ from the bot's.

**Loss per trade and the $4,000 limit.** A simulated test was started again in each of the 60 months from January 2022 to
December 2026, always with a new $50,000 account, a 2 x ATR stop and without swap. It used prices of PAXG, a gold token that moved in
whole-dollar steps until mid-2025, so the numbers are rough:

| Loss per trade | Profit from January 2022 | Starts that reached the $4,000 limit | Deepest loss from the start |
|---|---|---|---|
| $200 always | $18,094 | 0 of 60 | $3,206 |
| **$200, and $400 from +$4,000** | $33,316 | 0 of 60 | $3,206 |
| $250 always | $23,839 | 1 of 60 | $3,898 |
| $300 always | $28,309 | 12 of 60 | $3,900 |

**The second raise to $600 from +$8,000** was tested with the default 2.5 x ATR stop on 40 copies of the past prices with small
changes. The middle result went from $16,978-$22,358 to $20,773-$28,030, and 5 of 2,400 starts reached the $4,000 limit, the same
as without it. Losses above that profit are bigger too: the worst simulated trade lost $864, because the price jumped over the
stop. A payout lowers the balance, so the bot can go back to a smaller loss per trade after it.

**Stop distance.** The default stop is 2.5 x ATR, the NinjaTrader version uses 2 x ATR. Both were tested from January 2022 to December 2026 with $200 and then $400 per trade, on 40 copies of
the past prices with small changes and with a new account in each of the 60 months:

| Stop | Middle result, prices moved by $0.40 | Middle result, prices moved by $1 | Worst result | Starts that reached the $4,000 limit |
|---|---|---|---|---|
| 2 x ATR (NinjaTrader) | $29,140 | $20,126 | -$4,041 | 87 of 2,400 |
| 2.5 x ATR (default) | $22,358 | $16,978 | $5,998 | 5 of 2,400 |

The wider stop costs profit and protects the account. A 2 x ATR stop with $150 and then $300 per trade gives nearly the same.
These sums are calculated from the $200 trades, without swap.

## New York time

Live, New York time comes from the clock of the PC with the US summer-time rule. The bot compares it with gold's daily
break (17:00-18:00 New York) in the price history. If the two do not fit, it opens no trades and says so on the chart.
In the Strategy Tester there is no PC clock; the broker's time zone is read from the daily break alone.

## Backtest

1. Run the script `MgcIctBias_ExportNews` once on any chart. The tester cannot load news itself; without this file the
   backtest trades through CPI weeks, holidays and news, and does not match the NinjaTrader report.
2. Strategy Tester: XAUUSD, M5, *Every tick based on real ticks*, deposit 50,000, hedging account.
3. For the comparison with NinjaTrader load `Compare-with-NinjaTrader.set`.

The maximum loss is not enforced in the tester, so the run does not end early. Switch it on with
*Strategy Tester: use maximum loss and profit stop too*.

## How close is it to NinjaTrader?

The original C# code and this code were run on the same price files, with twelve combinations of settings and about 1,700
trades. All trades were identical except one: a weekly trade that NinjaTrader opens and closes at $0 across a price gap.
This was done with test programs that stand in for NinjaTrader and MetaTrader.

In the real MetaTrader 5 (build 4865) both files compile without errors or warnings. On a real chart with 34,560 candles
the bot drew the same 526 lines, boxes and names as the test program. Orders were not tested in the real MetaTrader,
because its Strategy Tester only starts with a broker account.

On your broker the trades will be similar, not identical:

- XAUUSD prices are not MGC futures prices. A level can be hit on one and missed on the other.
- Spread, swap for every night a trade is held, and slippage are different.
- Forex Factory and the MetaTrader calendar rate some news differently.
- Automatic lots risk the same amount on every trade, whatever the stop distance. NinjaTrader takes one whole contract, up to $900 risk, when the stop is
  wide. Profits and losses in dollars are different for that reason.

Test on Yahoo gold prices, August 2024 to December 2026, $0.30 spread, without swap. The 5-minute candles were made from
1-hour candles and the CPI dates are approximate, so this compares the two lot modes and does not predict profit:

| Lot size | Profit | Largest closed drawdown |
|---|---|---|
| Automatic, $200 on every trade, 2 x ATR stop | $17,402 | $1,135 |
| Same size as NinjaTrader | $33,894 | $1,412 |

The NinjaTrader report is a simulation too, and five of its 172 trades made more than half of the profit. Start on a demo account.

## Good to know

- Stop and target are stored at the broker. After a restart the bot takes over its open trade.
- Without the bot running, a waiting order expires after 15 minutes and break-even is not set.
- A price gap over the weekend can jump over the stop, so a loss can be larger than the amount you chose.
- The bot manages only its own trades. In overnight mode it opens nothing while another gold trade is open on
  the account.
- When the bot starts, the balance must lie between 80% and 160% of the account size setting. Otherwise it does not trade
  and says so on the chart.
- One account, one chart: do not run the bot twice with the same magic number.
