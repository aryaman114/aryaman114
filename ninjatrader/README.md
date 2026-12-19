# The Indicator for CRT (1/2): NinjaTrader 8

A NinjaTrader 8 port of TorioTrades' TradingView indicator *The Indicator for CRT (1/2)* (Pine Script v5).

File: [`TheIndicatorForCRT.cs`](TheIndicatorForCRT.cs)

| Light background | Dark background |
|---|---|
| ![Preview on a light chart](preview.png) | ![Preview on a dark chart](preview-dark.png) |

*Previews drawn from the indicator's own output on synthetic test data with default settings (times in UTC−5). The blue labels are explanations added to the picture, not part of the indicator.*

## What it draws

| Feature | Default | Notes |
|---|---|---|
| Higher-timeframe Fair Value Gaps (1H, 4H, D, W) | on | 3-candle gaps. They extend to the last bar plus 2 candles and switch to the "tested" colour when price trades into them. They are removed once price trades through. Max 5 bullish and 5 bearish. |
| Session highlighting | London 02:00–05:00, New York 07:00–10:00 (Extra 10:00–12:00 off) | Shaded from the top to the bottom of the chart. |
| Daily Open | on, 17:00 | Dotted vertical line each day. |
| Day-of-week labels | on, 05:00, bottom | `M O N` … `F R I` |
| TrueDay Open | off | Midnight opening price, drawn until 1 hour past the last bar. |
| SD ASIA (20:00–00:00) | on | The range high + n × range and the range low − n × range (2 SD by default). |
| SD CBDR (16:00–20:00) | off | Same projections. On Fridays they extend 52 hours. |
| Notes | on, top centre | Free text. |

**Light and dark charts:** *Color theme* (in *01. Settings*) defaults to **Auto**, which follows the chart background. On a dark background, the original's dark-grey defaults (`#2A2E39`: daily open, day labels, notes, SD lines, session shading) are drawn in light grey `#D1D4DC`, and the maroon "tested bearish" colour becomes pink `#E91E63`. Colours you pick yourself are never changed. Choose **Light** or **Dark** to force one.

All session times use the **session time zone**. Like the original it defaults to a fixed **UTC−5**. You can switch it to New York (adjusts for daylight saving), Chicago, London or UTC in *01. Settings*.

## Install

1. Copy `TheIndicatorForCRT.cs` into
   `Documents\NinjaTrader 8\bin\Custom\Indicators\`
2. In NinjaTrader, open **New → NinjaScript Editor** and press **F5** to compile.
   The bottom panel should show no errors.
3. On a chart: **right-click → Indicators…**, choose **The Indicator for CRT (1 of 2)**, click **Add**, then **OK**.

## Chart tips

- Sessions, the daily open, SD ranges and the day labels only appear on intraday charts of **60 minutes or less**, as in the original. FVGs show on any chart that is not above the FVG timeframe.
- FVGs are built from the chart's own bars. They need enough history: load at least **10 days** for daily gaps and **60 days** for weekly gaps (Data Series → *Days to load*).

## Differences from the Pine Script

- **HTF candles:** 1H/4H/D/W candles are built from the chart's bars, aligned to the instrument's trading session as NinjaTrader's own charts are, instead of using `request.security`. The gap's left edge starts at the open of the first of the three candles.
- **Removed:** the "hidden" features that were commented out in the original are not included. These are the London/NY/Equities lines, weekly/monthly opens, FLOUT, the Auto-SD and bias tables, and the 4-week history. The leftover debug labels are also gone ("Timezone: UTC -5", "Current Week Session", "BIAS" on every bar).
- **SD boxes:** in the original these are always invisible. Here *Box opacity %* (default 0) and *Show text* (default off) let you show them.
- **Real time:** FVG mitigation and the session high/low update on every price change, not just on bar close.

## License

Mozilla Public License 2.0, as for the original. Original script © TorioTrades.
