# Gold Session FVG + Order Block Bot (XAUUSD / MGC, 5 min)

Two versions of the same strategy:

| File | Platform | Use it for |
|---|---|---|
| `GoldFVG_SessionBot.pine` | TradingView (Pine Script v6 strategy) | **XAUUSD and MGC**: backtesting, chart drawings, webhook alerts for automation |
| `GoldFVG_SessionBot.mq5` | MetaTrader 5 Expert Advisor | **Fully automatic XAUUSD trading** (also MGC if your MT5 broker offers CME futures) |
| `GoldFVGSessionBot.cs` | NinjaTrader 8 strategy (C# / NinjaScript) | **Fully automatic MGC trading** through your NinjaTrader futures broker, with the same customisable drawings as the TradingView version |

## Strategy rules

1. **Sessions** (New York time, editable):
   - Asia: 20:00 – 00:00
   - New York: 08:00 – 12:00
2. **Setup** on the 5-minute chart, after the session starts:
   - **Bullish FVG**: low of candle 3 > high of candle 1, candle 2 (displacement) is bullish,
     and there is a **bearish order block** (last red candle) right before the displacement.
     The bot places a **BUY LIMIT** at the FVG midpoint.
   - **Bearish FVG**: the mirror image, with a **SELL LIMIT** at the FVG midpoint.
   - Only the **first** valid FVG (and its order block) of each session is used and marked
     on the chart. Later FVGs in that session are ignored. *(TradingView script; the MT5 EA
     still marks every FVG and can re-arm after a cancel.)*
3. **Stop loss = session low (buy) / session high (sell) or 15 points, whichever is closer to the entry.**
   **Take profit 15 points** (1 point = $1 move in gold). The session high/low is the range of the
   session up to the moment the order is placed. You can add a buffer beyond it, or switch
   "Stop loss mode" to fixed 15 points only. *(TradingView and NinjaTrader; the MT5 EA uses fixed 15 points.)*
   - MGC: 1 contract × 15 × $10 = **$150**
   - XAUUSD: 0.10 lot (10 oz) × 15 = **$150**
   - Lot size is worked out automatically from **Risk $ = 150** on the 15-point maximum stop (you can switch to a fixed size).
     A closer session high/low stop keeps the same size, so that trade risks less than $150.
   - **Reverse mode** (setting "Trade mode" = Reverse): every signal is flipped. Where the normal
     strategy would BUY it SELLS, and where it would SELL it BUYS, at the same FVG midpoint price.
     Because price is on the other side, the order is a **stop** order: Bull FVG → **SELL STOP**,
     Bear FVG → **BUY STOP**. The stop-loss/target rules are the same, applied to the new direction.
     *(TradingView and NinjaTrader.)*
4. **Trailing stop**: when the trade is **+10 points** in profit, the stop loss starts trailing
   **5 points** behind price, so +5 is locked in at that moment.
   Set the trailing distance to 10 if you want a plain break-even move at +10.
5. **Limits**: 1 entry per session and 2 trades per day. The trading day starts at 18:00 NY.
6. **Order housekeeping**:
   - An unfilled limit order is cancelled when the session ends.
   - It is also cancelled if price reaches the TP level before filling.
     No new entry is taken in that session after a cancel.
   - "Close open trade at session end" is off by default.
7. **Drawings**: a dashed box for each session (blue for Asia, orange for NY), shaded FVG boxes,
   dotted OB boxes, and **Entry / SL / TP lines with price labels**. The SL line moves with
   the trailing stop, and the result (P/L, or "cancelled") is written on the chart when the trade ends.
   **Every drawing can be customised** in the TradingView settings (⚙️). Opacity is 0 = invisible, 100 = solid.

   | Settings group | What you can change |
   |---|---|
   | Drawing ▸ Session boxes | show/hide, Asia & NY colour, fill & border opacity, border style & width, text on/off, Asia/NY text, text size, text opacity, text position |
   | Drawing ▸ FVG box | show/hide, bull & bear colour, fill & border opacity, border style & width, text on/off, bull/bear text, text size, text opacity, text position, box length, stretch box until the trade ends |
   | Drawing ▸ Order block box | show/hide, bullish & bearish OB colour, fill & border opacity, border style & width, text on/off, bull/bear text, text size, text opacity, text position, box length |
   | Drawing ▸ Entry / SL / TP lines | show/hide, colour, style & width for each line, line opacity, how far lines extend right, keep or delete lines of cancelled orders |
   | Drawing ▸ Entry / SL / TP labels | show/hide, price on/off, label size, background opacity, text colour & opacity, every label text (buy, sell, filled, SL, trailing SL, TP, closed) |
   | Info panel | show/hide, position, text size, background colour & opacity, title/text/border colours |

## TradingView (XAUUSD and MGC)

1. Open the Pine Editor, paste in `GoldFVG_SessionBot.pine`, and click **Add to chart**.
2. Use a **5-minute** chart, for example `OANDA:XAUUSD` or `COMEX:MGC1!`.
3. Leave **Session timezone = America/New_York** so the session times are NY time.
4. Check the results in **Strategy Tester**. The info panel at the top right shows the session,
   trades taken today, the position size and the current status.

### Automating MGC or XAUUSD through webhooks

Create an alert on the strategy. Under Condition choose the strategy, tick
**"Order fills"** and **"alert() function calls"**, and set **Message** to:

```
{{strategy.order.alert_message}}
```

Turn on **Webhook URL** and point it at your bridge (TradersPost, PickMyTrade, a Tradovate/NinjaTrader
connector, or your own server). Every alert sends JSON like this:

```json
{"ticker":"MGC1!","action":"buy_limit","side":"buy","qty":1,"entry":2650.3,"sl":2635.3,"tp":2665.3}
```

| action | when |
|---|---|
| `buy_limit` / `sell_limit` | the limit order is placed at the FVG midpoint |
| `cancel` | an unfilled order is cancelled (session ended, or TP reached first) |
| `entry_filled` | the limit order filled |
| `update_sl` | the trailing stop moved |
| `exit` / `close_all` | the trade closed (TP, SL or trail, or session end) |

If your bridge can't handle limit orders, map `entry_filled` to a market order with an attached
SL/TP, and `update_sl` to a stop modification.

## MetaTrader 5 (XAUUSD, fully automatic)

1. Copy `GoldFVG_SessionBot.mq5` to `MQL5/Experts/`, open it in MetaEditor, and press **F7** to compile.
2. Attach it to an **XAUUSD M5** chart and enable **Algo Trading**.
3. **Important:** set `Broker server time minus NY time (hours)`. Most brokers run on GMT+2/GMT+3
   and follow the US daylight-saving dates, so the default of **7** is usually right.
   To check, compare the Market Watch clock with the time in New York.
4. Distances are **price units**: 15.0 means $15 on gold (1500 "MT5 points" on a 2-digit symbol).
5. Run it in the Strategy Tester first, using "Every tick based on real ticks" with visual mode on,
   to see the boxes and lines.

The EA rebuilds its state after a restart from its open orders and trade history,
identified by its magic number, so it won't take extra trades if MT5 restarts mid-session.

## NinjaTrader 8 (MGC, fully automatic)

1. In NinjaTrader 8, open **New → NinjaScript Editor**, right-click **Strategies → New Strategy**,
   name it `GoldFVGSessionBot`, replace everything in it with `GoldFVGSessionBot.cs`, and press **F5** to compile.
2. Open a **5 Minute MGC** chart (front month, e.g. `MGC 02-27`). Right-click → **Strategies** →
   add **GoldFVGSessionBot**, choose your account, and tick **Enabled**.
3. Session times are entered in **New York time**. The strategy converts them from the time zone
   in NinjaTrader's General options itself.
4. Position size comes from Risk $ 150 ÷ (15 points × $10) = **1 contract**.
5. The stop loss and target are sent with the entry, so the broker holds them. In live trading the
   trailing stop and the "TP before fill" check run on every tick. In backtests they run at each bar close.
6. Every drawing has its own settings, in groups **4–9** of the strategy settings.

## Notes and assumptions you can change

- The session hours are a common choice, not a fixed rule. Change them to your preferred times.
- The order block is the last opposite-colour candle within 3 candles before the displacement candle
  (`Order block lookback`). Turn off `Require order block` to trade any FVG.
- `Minimum FVG size` (0.5 points) filters out tiny gaps.
- Neither file has been compiled here. Compile both and backtest on a **demo account**
  before you go live.

> **Risk warning:** this code is for education and automation. It is not financial advice.
> Futures and CFDs on gold carry a high risk of loss.
