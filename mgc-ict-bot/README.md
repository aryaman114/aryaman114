# MGC ICT Sweep Bot: FVG / Breaker, Asia + New York

This is a TradingView (Pine Script v6) strategy for **Micro Gold futures (MGC)** on the **5-minute** chart.
It is built to run a prop-firm account through webhook alerts.
It draws every part of the setup on the chart, and the same script backtests and trades.

| | |
|---|---|
| Instrument | MGC (`COMEX:MGC1!`) |
| Timeframe | 5 min |
| Sessions | Asia (20:00–00:00 NY) and New York (07:00–11:00 NY). You can change both. |
| Trades | Max **1 per session**, so max **2 per day** |
| Direction | Buy and sell, with the same rules mirrored |

---

## The setup (same rules for buy and sell)

```
 1. LIQUIDITY SWEEP FIRST
    Sell-side swept (a low taken, candle closes back above)  → only LONGS
    Buy-side  swept (a high taken, candle closes back below) → only SHORTS

 2. MARKET STRUCTURE SHIFT (MSS) — confirmation
    Long : after the sweep a candle CLOSES above the last swing high
    Short: after the sweep a candle CLOSES below the last swing low
    (dashed "MSS" line on the chart; can be switched off in the settings)

 3. SESSION OPEN → FIRST entry model formed after the sweep
    (an FVG/breaker formed before the MSS is still used if price has not reached it yet):

    a) FAIR VALUE GAP                         b) BREAKER BLOCK
       candle1 high < candle3 low (bull)         consecutive same-colour candles
       entry = LIMIT at FVG midpoint (50%)       (inside candles skipped), zone is
                                                 marked BODY to BODY. Price closes
                                                 through it, then
                                                 entry = LIMIT at the edge (on touch)

 4. Stop   = session low (longs) / session high (shorts) + 2 ticks,
             or 15 points from entry, whichever is CLOSER (max $150 per MGC contract)
    Target = 15 points from entry ($150 per MGC contract)  → 1:1
 5. Order not filled by the end of the session → cancelled. One setup per session.
```

### Reverse mode (on by default)

Every setup above is traded the **opposite** way:

| Setup found | Order placed | Stop | Target |
|---|---|---|---|
| Buy setup (entry at E) | **SELL STOP** at E | E + 15 pts (where the buy target was) | session low (where the buy stop was) |
| Sell setup (entry at E) | **BUY STOP** at E | E − 15 pts | session high |

Turn it off with **Entry models → "REVERSE trades"** to go back to the normal direction.

**What counts as liquidity** (each one can be switched on or off):

| Session | Liquidity watched |
|---|---|
| Asia | Previous New York session high/low, previous day high/low |
| New York | Asia high/low, London high/low (02:00–05:00), previous day high/low |

For New York, a sweep made during London or pre-market (from 00:00) also counts.
The entry still waits until the NY window opens. For Asia, the bot watches from 18:00.

**How the breaker is found.** Take a long as the example. When the low is swept, the bot takes the last group of
**consecutive bullish candles** before the sell-off. It skips inside candles and marks the zone
from the **highest body to the lowest body**. When a candle **closes above** that zone inside the session,
it becomes a bullish breaker. A buy limit then sits on the zone top, so the trade fills when price touches the breaker.
Shorts are the mirror image.

The bot uses whichever of the FVG or the breaker appears first. If both appear on the same candle, the input
`If FVG and Breaker print on the same candle` decides.

### What is drawn on the chart

Examples of every entry type (illustrations with made-up candles, not real prices):

| | Fair Value Gap entry | Breaker block entry |
|---|---|---|
| **Buy** | ![Buy FVG](example-buy-fvg.png) | ![Buy breaker](example-buy-breaker.png) |
| **Sell** | ![Sell FVG](example-sell-fvg.png) | ![Sell breaker](example-sell-breaker.png) |

All four on one page: [example-all-entries.png](example-all-entries.png)

- Orange and blue shading for the Asia and NY trade windows
- Liquidity lines (Asia H/L, London H/L, PDH/PDL, NY H/L). A line turns dotted once it is swept.
- `SSL SWEEP` / `BSL SWEEP` labels
- The FVG box with its dashed 50% line, or the breaker box (body to body)
- The entry line, a red risk box, a green reward box, and a label with the entry, SL, TP and size
- `FILLED`, `WIN +$` / `LOSS -$`, and cancel labels
- A status panel at the top right: session, bias, status, working order, today's trades and P&L

---

## Install (TradingView)

1. Open a chart of **`MGC1!`** on the **5-minute** timeframe. The script uses New York time internally, whatever timezone your chart shows.
2. Open **Pine Editor**, paste in all of `MGC_ICT_Sweep_Bot.pine`, then click **Save** and **Add to chart**.
3. Open the settings (gear icon) and set your sessions, risk and prop-firm limits.
4. Check the results in **Strategy Tester** before you connect a live account.

## Automate it (prop account)

TradingView cannot send orders to a prop account on its own. It sends a **webhook** to a connector, and the connector
places the order on the broker that holds the prop account (Tradovate, Rithmic, NinjaTrader…).
Some common connectors are TradersPost, PickMyTrade, and CrossTrade (for NinjaTrader).

1. Connect your prop account in the connector and copy its **webhook URL**.
2. In the script settings, under **Automation**:
   - Set **Symbol sent to the connector** to the format your connector expects, for example `MGC1!` or a contract month like `MGCG2027`.
   - Check the three message templates (entry, cancel, flatten) against your connector's documentation.
     The defaults use the TradersPost JSON format. Available tokens: `{{ticker}} {{action}} {{qty}} {{entry}} {{sl}} {{tp}} {{setup}}`.
3. On TradingView, create the alert:
   - **Condition:** `MGC ICT Bot` → **`alert() function calls only`**
   - **Expiration:** open-ended
   - **Notifications:** turn on **Webhook URL** and paste the connector URL. Leave the message box as it is, because the script writes the message.
4. If you change any input later, **delete the alert and create it again**. An alert keeps the settings it was created with.

When the bot sends a message:

| Event | Message |
|---|---|
| Setup armed | Entry: **limit** order at the FVG 50% or the breaker edge, with SL and TP attached (bracket) |
| TP reached before fill, session over, daily loss hit, or hard-flatten time | Cancel the pending order |
| Session end (if "close at session end" is on), daily loss hit, or hard-flatten time | Flatten the position |

> Webhooks need a paid TradingView plan. Alerts fire when a 5-minute candle closes.

---

## Key settings

| Group | Setting | Default |
|---|---|---|
| Sessions | Asia window / start watching | `2000-0000` / `1800` |
| | NY window / start watching | `0700-1100` / `0000` |
| Liquidity | Sweep must close back inside the level | on |
| Entry | Min FVG size | 3 ticks |
| | FVG middle candle must be displacement | on |
| | Breaker lookback from the sweep | 30 candles |
| | Cancel if TP is reached before fill | on |
| Risk | Stop | Session low (long) / session high (short) + 2 ticks, or 15 points if that is closer (max $150 per MGC contract). Other options: fixed points, sweep extreme, setup zone. |
| | Target | Fixed 15 points ($150 per MGC contract). Other option: R multiple of the stop. |
| | Size | 1 contract fixed, or risk $ per trade |
| Prop | Close at session end | on |
| | Daily loss stop | $500 |
| | Hard flatten | 16:55 NY |

MGC math: 1 point = $10 per contract, and 1 tick (0.10) = $1.

---

## Before going live (checklist)

- [ ] Read your prop firm's rules. **Many firms limit or ban fully automated trading, or trading around news.** Confirm that bots are allowed on your account type.
- [ ] Backtest several months in Strategy Tester. Look at win rate, drawdown and the worst day compared with your firm's daily loss and trailing drawdown.
- [ ] Run it on a **sim or evaluation account** for at least 1–2 weeks. Check that each alert opens, cancels and closes the order you expect.
- [ ] Set `Max contracts` and `Daily loss` **below** your firm's limits.
- [ ] Watch the gold futures roll (Feb, Apr, Jun, Aug, Oct, Dec) if your connector needs a contract-month symbol.

## Known limitations

- The strategy on TradingView and the broker account are not linked. If a broker order is rejected or filled differently,
  TradingView will not know. Keep the bracket (SL and TP) on the broker side, which is what the entry message does.
- Fills in the backtest are simulated: a limit fills when it is touched, with 1 tick of slippage and $0.62 commission per side.
- Detection happens on candle close. The FVG or breaker is confirmed when its candle closes, and only then is the limit order sent.
- This is a tool for testing and automating your own rules. It does not guarantee results. Trade at your own risk.

---

## NinjaTrader 8 version (`MGCICTSweepBot.cs`)

The same strategy as a NinjaTrader 8 C# (NinjaScript) strategy. NinjaTrader connects straight to Rithmic or Tradovate
prop accounts, so it places the orders itself. No webhook or connector is needed.

**Install**
1. Copy `MGCICTSweepBot.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
   - Or: **New → NinjaScript Editor**, right-click **Strategies → New Strategy**, name it `MGCICTSweepBot`, then replace all of its text with this file.
2. In the NinjaScript Editor press **F5** to compile. The bottom panel must show no errors.
3. Open a chart: **MGC** front month, **5 Minute**, trading hours **CME US Index Futures ETH** (or the default for MGC). Load enough days (for example 30).
4. Right-click the chart → **Strategies** → add **MGCICTSweepBot**. Choose your **prop account** (or **Sim101** to test first), then set **Enabled = true**.

**Notes**
- Session times are entered in **New York time** (HHMM; `0` = midnight). The bot converts them from your PC's time zone automatically.
- The stop and target are sent as real orders (OCO) to the broker as soon as the entry fills.
- **Strategy Analyzer** can backtest it with the same settings.
- Test on **Sim101** or an evaluation account first, and check that your prop firm allows automated strategies.
