# HtfMssFvgStrategy (NinjaTrader 8)

The strategy finds a market structure shift on the 4h chart, waits for price to retrace into discount (buys) or premium (sells) of that 4h leg, then enters on a 30 or 15 min fair value gap.

![Buy setup](docs/setup.png)

## Rules (buy; sell is the mirror)

1. **4h sweep:** a 4h candle trades below the last 4h swing low.
2. **4h MSS:** within `Max 4h bars sweep -> MSS` (12), a 4h candle **closes** above the last 4h swing high.
   - The **4h leg** runs from the sweep low to the highest high since then.
3. **Discount:** price must trade at or below `Discount / premium level` (50% = equilibrium) of the 4h leg.
   - If price makes a new high above the leg first, the range is extended and the strategy waits for a new retracement.
4. **Entry:** the first bullish FVG on the main entry timeframe (30 min) that forms after the retracement.
   - **15 min backup:** 15 min FVGs are used when the 30 min has not given an entry:
     - no 30 min entry within `Backup after (main bars)` (2) 30 min bars of the discount touch, or
     - a 30 min order expired, its swing broke before the fill, or its FVG was skipped for risk or R:R (`Backup after a failed 30 min order`).
   - Set `Backup entry timeframe` to 0 to turn the backup off. A 15 min order expires after `Backup order expiry` (8 bars = 2 hours).
   - A limit order goes at the FVG's CE (50%). Near or far edge is selectable.
   - With `Entry FVG must be in discount` on, the limit price itself must be in discount.
5. **Stop:** below the swing low of the retracement on the timeframe that gave the entry (30 or 15 min), minus `Stop buffer` (2 ticks).
6. **Targets:**
   - **TP1:** `TP1 (R multiple)` (2R) for `TP1 partial %` (50%). The runner's stop then moves to breakeven + 1 tick.
   - **TP2:** the 4h leg high. It must be at least `Min R:R` (2R) away, otherwise the FVG is skipped.

![15 min backup entry](docs/backup-15m.png)

### Stop loss and take profit

![SL and TP criteria](docs/sl-tp.png)

## Order handling

- **Order cancelled:**
  - the 30m swing low breaks before the fill;
  - after `Entry order expiry` bars (8);
  - outside the trade window.

  The setup then waits for the next FVG.
- **Setup over:**
  - price closes below the 4h leg low;
  - after `Setup valid for` 4h bars (30);
  - a newer 4h MSS replaces it;
  - one trade per MSS has been taken.

## Risk and limits

- **Position size:** risk-based by default. `Max $ risk per trade` is $250 and `Max contracts` is 10. If 1 contract would risk more than the cap, the trade is skipped.
- **Trade window:** 07:00–12:00 New York time.
- **Daily limits:** max 2 trades a day, stop after the first win.
- **Session close:** open trades are closed at session close (`Exit on session close`, a standard NinjaTrader setting). Turn it off in the strategy settings to let a runner hold overnight toward the 4h target.

## Install

1. Copy `HtfMssFvgStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. Open the NinjaScript Editor and press **F5** to compile.
3. Add the strategy to a chart of any timeframe. The 4h and entry-timeframe data are loaded by the strategy.

All drawings can be edited (`Allow editing drawings`) and recoloured. `Print log` writes every step and skip reason to the Output window.
