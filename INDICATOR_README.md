# ICT Sweep · MSS · FVG · OB Marker: indicator guide

This indicator marks the parts of an ICT setup on your chart: **liquidity sweeps, market structure shifts (MSS), fair value gaps (FVG) and order blocks (OB)**.
It is available for **TradingView** (`ict_fvg_orderblock_indicator.pine`) and **MT5** (`ICT_FVG_OrderBlock_Indicator.mq5`).
It only draws on the chart and does not place trades. The strategy (`ict_sweep_mss_fvg_strategy.pine`) and the EA (`ICT_Sweep_MSS_FVG_EA.mq5`) use the same rules.

![How the indicator marks FVGs and order blocks](docs/ob_fvg_marking.png)

---

## 1. Install

**TradingView**
1. Open the **Pine Editor** at the bottom of the chart.
2. Select all the code, delete it, and paste the contents of `ict_fvg_orderblock_indicator.pine`.
3. Click **Save**, then **Add to chart**.
4. Open the settings with the gear icon on the indicator name.

**MT5**
1. In MT5, go to **File → Open Data Folder → MQL5 → Indicators**, and copy `ICT_FVG_OrderBlock_Indicator.mq5` there.
2. Open it in **MetaEditor** and press **Compile** (F7).
3. In MT5, go to **Navigator → Indicators**, then drag the indicator onto the chart.

---

## 2. What it marks

| Mark | Rule | How it looks |
|---|---|---|
| **SSL sweep** (buy side) | Price trades below the last swing low, and the candle closes back above it | Gold dashed line + "SSL sweep" label |
| **BSL sweep** (sell side) | Price trades above the last swing high, and the candle closes back below it | Gold dashed line + "BSL sweep" label |
| **MSS ▲** | After an SSL sweep, a candle **closes above** the swing high that started the move down | Green line + "MSS ▲" |
| **MSS ▼** | After a BSL sweep, a candle **closes below** the swing low that started the move up | Red line + "MSS ▼" |
| **Bullish FVG** | Low of candle 3 > high of candle 1, and candle 2 closes **up**, above candle 1's high (strict) | Green box. The dashed line is the 50% level, where you enter |
| **Bearish FVG** | High of candle 3 < low of candle 1, and candle 2 closes **down**, below candle 1's low (strict) | Red box. The dashed line is the 50% level, where you enter |
| **Bullish OB** | The candle **below** the bullish FVG (candle 1) | Blue box from the candle's high to its low. The dotted line is its 50% level |
| **Bearish OB** | The candle **above** the bearish FVG (candle 1) | Orange box from the candle's high to its low. The dotted line is its 50% level |

- **Stop loss:** at the OB **low** for a buy, and at the OB **high** for a sell.
- **First and last FVG per swing (default):** for each swing leg only the **first** FVG + OB and the **last** (most recent) FVG + OB are shown, labelled `FVG ▲ first` / `OB ▲ first` and `FVG ▲ last` / `OB ▲ last`. When a newer FVG forms in the same leg, it becomes the new "last" and the previous "last" is removed.
- **Default view:** only **FVGs and OBs** from the chart timeframe are shown. Sweep and MSS marks are off by default, and you can turn them on in *Liquidity sweep + MSS*.
- **Chart timeframe:** zones come from the timeframe you have open. A 5m chart shows 5m zones, a 15m chart shows 15m zones, and so on.
- **When zones disappear:** an FVG is removed when price fills it (full fill by default). An OB is removed when a candle closes through it.

![Correct FVG marking](docs/fvg_rule.png)

---

## 3. Settings

| Group | Setting | Default | What it does |
|---|---|---|---|
| Timeframe | FVG / OB from the chart timeframe only | On | Off = use the *Fixed zone timeframe* (for example 15m zones on a 5m chart) |
| | Fixed zone timeframe | 15 | Only used when the setting above is off |
| Fair value gaps | Bullish / Bearish FVG + colours | On | Show or hide each side and pick colours |
| | Show 50% line | On | The dashed entry line inside each FVG |
| | Min FVG size | 0 | Ignore gaps smaller than this (for example 0.5 on XAUUSD) |
| | Strict FVG (candle 2 = displacement candle) | On | Off = accept any 3-candle gap, even if the middle candle closed the wrong way |
| | FVG is mitigated when price… | Full fill | Or *Touches 50%*, or *Touches zone* |
| Order blocks | Bullish / Bearish OB + colours | On | |
| | **Order block rule** | **Candle below / above FVG** | *Swing origin (ICT)*: the candle at the swing low or high where liquidity was swept. *Last opposite candle before FVG*: the nearest down candle (buy) or up candle (sell) |
| | OB search | 20 | How many candles back to look. Used by the other two rules |
| | OB is invalidated when price… | Close through | Or *Wick through* |
| Liquidity sweep + MSS | Mark sweeps / MSS / swing points | Off / Off / Off | Off by default, so only the FVGs and OBs show. Turn them on to see sweeps and MSS |
| | Swing strength | 3 | Candles on each side of a swing point |
| | Sweep must close back inside | On | Strict ICT sweep |
| | Max bars from sweep to MSS | 30 | |
| | Only mark in the HTF bias direction | Off | On = only mark buys when the 4H bias is bullish and sells when it's bearish |
| Swing legs | FVGs + OBs shown per swing leg | First and last | Or *First N* (uses N, default 2), or *All* |
| | Leg swing strength | 3 | Zone-timeframe candles on each side |
| Extended lines | Extend lines from FVG / OB | On | Lines at the top, bottom and 50% of each zone, running to the right |
| | Extend lines until | Mitigation | Or *End of day*, or *End of week* |
| | Zone boxes also stop at end of day / week | On | |
| | Lines run… | Until mitigated | *Keep after mitigation* = mitigated levels stay on the chart as grey dotted support/resistance |
| | Line style / width / price labels | Solid / 1 / On | |
| Display | Max active zones per type | 8 | |
| | Keep mitigated zones | Off | On = old zones stay on the chart in grey |
| | Max sweep / MSS marks | 40 | TradingView only. Keeps drawings within TradingView's limits |

The MT5 inputs use the same names. MT5 also has *Zone-TF candles to scan* (500), *Extend live zones N bars*, and *Popup / Push alerts*.

---

## 4. Reading a buy setup (a sell is the mirror image)

1. **4H bias is bullish.** The 4H candle closed above the last 4H swing high. You can turn on *Only mark in the HTF bias direction* to filter for this.
2. **SSL sweep** appears: liquidity below a swing low was taken. *(Sweep and MSS marks are off by default; turn them on in Liquidity sweep + MSS to see steps 2 and 3.)*
3. **MSS ▲** appears: structure has shifted up.
4. A green **FVG ▲ #1** appears, with the blue **OB ▲ #1** directly **below** it.
5. Place a **buy limit at the FVG's 50% line**. Put the **SL at the OB low**, and the **TP at 1.5 × risk**.
6. If the risk is more than **13.0** (130 pips XAUUSD / 13 points MGC), skip the trade. Take at most **2 trades per day**, only in the **Asia or New York session**.

---

## 5. Alerts

**TradingView:** click **Alert (+)** → *Condition* → **ICT Sweep/MSS/FVG/OB**. Then choose one of:
- Sell-side or buy-side liquidity sweep
- Bullish or bearish MSS
- New bullish or bearish FVG
- New bullish or bearish order block
- Price tapped the 50% of a bullish or bearish FVG

**MT5:** turn on *Popup alert* or *Push notification* in the indicator inputs. Sweep and MSS alerts only fire when *Mark liquidity sweeps* / *Mark MSS* are turned on.

---

## 6. Notes

- **Completed candles only:** with a fixed higher timeframe, the indicator only uses completed candles, so the zones don't change after they appear. On the chart timeframe, an FVG is drawn only after its third candle has **closed**, so it doesn't flicker on the live candle.
- **Swing points appear late:** a swing high or low is only confirmed after *swing strength* candles have closed on its right, so sweep and MSS marks appear that many candles after the swing.
- **Not compiled:** the scripts haven't been compiled or tested here. If TradingView or MetaEditor shows an error, send the message so it can be fixed.
- **Backtest first:** this is a charting tool, not financial advice. Test any setup on a demo account before trading real money.
