# NinjaTrader 8: MGC NY Open-Range Retest

`MgcNyOrRetest.cs` is a NinjaScript port of `../mgc_ny_orr.pine`. It uses the same rules, inputs and defaults. The full trading plan is in `../STRATEGY.md`.

## Install

1. Copy `MgcNyOrRetest.cs` to
   `Documents\NinjaTrader 8\bin\Custom\Strategies\`
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, then press **F5** to compile.
   The bottom panel must show no errors. If it shows any, send them to me.
3. The strategy then appears as **MgcNyOrRetest** in the Strategy Analyzer and in chart strategies.

## Backtest (Strategy Analyzer)

| Setting | Value |
|---|---|
| Instrument | MGC continuous contract (e.g. `MGC ##-##`, merge policy *Merge back adjusted*) or a single contract month |
| Type | Minute, **5** |
| Trading hours | The instrument's default ETH template (needed so the session VWAP starts at 6 PM ET) |
| Data range | As much as you have; aim for at least 100 trades |
| Commission | Turn on *Include commission* and use your firm's commission template |
| Slippage | 1 tick (set in the strategy's properties) |
| Order fill resolution | **High**, 1 tick (more realistic fills for limit orders and stop/target on the same bar) |

The strategy adds a 15-minute series (trend EMA) and a daily series (ATR) by itself. Make sure the data range loads at least ~20 days before your start date so the daily ATR is ready.

## Live / sim

- Run it in **Sim101** or your firm's sim for 2–4 weeks before using an evaluation account.
- Session times are New York time. The code converts from your NinjaTrader time zone (Tools → Options → General), so you don't need to change anything if you're in another time zone.
- `StartBehavior = WaitUntilFlat`: if you enable it mid-trade, it waits until flat.
- It flattens at **11:45 ET**, and NinjaTrader's *Exit on session close* is also on as a backup.

## How it maps to the Pine version

| Pine Script | NinjaScript |
|---|---|
| `strategy.entry` limit, resubmitted each bar | `EnterLongLimit` / `EnterShortLimit`, resubmitted each bar (an unsent order is cancelled automatically) |
| Two `strategy.exit` legs (TP1 / TP2) | Two entries, `L1`/`L2` (`S1`/`S2`), each with its own `SetStopLoss` / `SetProfitTarget` |
| Breakeven after TP1 | `OnExecutionUpdate`: when L1's target fills, L2's stop moves to the average price |
| `ta.vwap(hlc3)` | Session VWAP calculated in the script (no Order Flow+ license needed) |
| `request.security` 15m EMA / daily ATR | `AddDataSeries` + `EMA(BarsArray[1])` / `ATR(BarsArray[2])` |
| `strategy.netprofit` daily P&L | `SystemPerformance.AllTrades...CumProfit` |

With only **1 contract** the whole position targets TP2 with no breakeven move, same as the Pine version. Raise the risk budget or use the wider-stop mode only if that fits your plan.
