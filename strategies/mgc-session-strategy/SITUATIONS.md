# MGC Opening Range Breakout (v3.37): every situation and what the bot does

A complete note for running `ninjatrader/MGCOpeningRangeBreakout.cs` on a **15-minute MGC chart**. All times are **New York time**; India times (IST) are given for winter (Nov–Mar) and summer (Mar–Nov). The bot converts to New York time itself, so daylight saving needs no action.

> Educational tool, not financial advice. The results come from 3 weeks of January 2026 data; test on a Sim account and on more months before trading real money.

---

## 1. One trading day, start to finish

| New York | IST winter | IST summer | What happens |
|---|---|---|---|
| 18:00 | 04:30 | 03:30 | **New trading day.** VWAP restarts, both ranges are cleared, the daily profit/loss count restarts, and yesterday's close is stored for the trend filter. |
| 20:00 – 20:30 | 06:30 – 07:00 | 05:30 – 06:00 | **Asia opening range** forms (2 candles). |
| 20:30 – 23:45 | 07:00 – 10:15 | 06:00 – 09:15 | Asia **watches for a breakout** (last usable candle closes at 23:45). |
| 00:00 | 10:30 | 09:30 | **Any Asia position is closed.** |
| 02:00 – 05:00 | 12:30 – 15:30 | 11:30 – 14:30 | London session box (drawn only, no trading). |
| 07:00 | 17:30 | 16:30 | New York session box starts. |
| 08:30 – 09:00 | 19:00 – 19:30 | 18:00 – 18:30 | **New York opening range** forms (2 candles; US data at 08:30). |
| 09:00 – 09:45 | 19:30 – 20:15 | 18:30 – 19:15 | New York **watches for a breakout** (candles closing 09:15, 09:30, 09:45). |
| 10:00 | 20:30 | 19:30 | **An unfilled New York limit order is cancelled.** No new New York entries. |
| 10:00 – 12:00 | 20:30 – 22:30 | 19:30 – 21:30 | London Close box (drawn only). |
| 11:30 | 22:00 | 21:00 | **Any New York position is closed.** |
| 17:00 | 03:30 | 02:30 | Daily close. NinjaTrader's session-close exit closes anything still open (a safety net; normally nothing is). |

**Monday:** the whole Monday trading day (Sunday 18:00 to Monday 17:00) is skipped, which includes the **Sunday-evening Asia** session and **Monday's New York** session. The **Monday-evening Asia** session belongs to Tuesday and is traded (setting *Also skip Monday-evening Asia* to skip it too).

**At most 2 trades a day** (1 Asia + 1 New York), one position at a time.

---

## 2. Before the trade: will the bot take this breakout?

A candle is a **breakout** only if it passes all four checks at its close. If any check fails, the bot **ignores that candle and keeps watching** the next ones.

| Check | Buy | Sell | If it fails |
|---|---|---|---|
| Distance | Close at least **0.5 points above** the range high | Close at least **0.5 points below** the range low | Ignored, keep watching |
| VWAP | Close **above** VWAP | Close **below** VWAP | Ignored, keep watching |
| Strong close | Close in the **top 40%** of the candle | Close in the **bottom 40%** | Ignored, keep watching |
| 5-day trend | Close **above** the close of 5 trading days ago | Close **below** it | Ignored, keep watching |

The **first** candle that passes all four is the session's breakout. Then one of these happens (checked in this order):

| Situation | What the bot does | Note in the status box |
|---|---|---|
| Monday's trading day | No trade; that session is done | `NY BUY breakout skipped: Monday` |
| Daily loss limit reached (if set) | No trade | `... skipped: daily loss limit (day -240)` |
| Daily profit target reached (if set) | No trade | `... skipped: daily profit target reached (day +300)` |
| **Monthly points target reached** (default +100 points per contract) | No trade for the rest of the month | `... skipped: monthly target reached (+101.5 pts)` |
| Monthly points loss limit reached (if set) | No trade for the rest of the month | `... skipped: monthly loss limit (-60.0 pts)` |
| Stop would be **more than 12 points** from the entry | No trade; that session is done | `ASIA BUY breakout skipped: stop 14.3 pts > 12.0` |
| Size rounds to 0 (only with dollar-risk sizing) | No trade | `... skipped: size rounds to 0 contracts` |
| Already in a position | No trade | `... skipped: already in a position` |
| A limit order is already working | No trade | `... skipped: a limit order is already working` |
| **All clear, New York** | Places a **limit order** at the broken range edge (buy at the high, sell at the low) | `NY BUY LIMIT @ 4607 2: 1 @ T1 4617, 1 @ T2 4627, stop 4597.8` |
| **All clear, Asia** | Enters **at market** at the next candle's open | `ASIA SELL 2: 1 @ T1 4439.8, 1 @ T2 4429.8, stop 4461` |

**Only the first breakout counts.** Once a session has had its breakout (traded or skipped), it doesn't look for another one that day.

Other situations before the trade:

| Situation | What happens |
|---|---|
| The range hasn't formed yet | The status box reads `range not set yet`. |
| No candle passes all four checks | No trade that session. The status box stays blue (`WATCHING`) until the session ends, then grey. |
| Breakout on New York's last candle (09:45–10:00) | Not used: too late for a limit order before 10:00. |
| Breakout on Asia's last candle (23:45–00:00) | Not used: the position would have to close at once at 00:00. |
| Fewer than 5 days of history loaded | The trend check is skipped (buys and sells both allowed). The status box says `Trend: not enough history (load more days)`. Set *Days to load* to 10 or more. |
| Very wide range | The stop (the range midpoint) is more than 12 points away. New York uses a limit at the range edge, so its stop is half the range: ranges up to 24 points can trade. Asia's stop is measured from the breakout close. |
| Very narrow range | Small stop, same 2 contracts, so a small loss if it fails. |
| News at 08:30 (CPI, jobs) | The release happens inside the New York range, so the range is often wide; a stop over 12 points means no trade. |

---

## 3. Entry

| Situation | What the bot does | Status box | Chart |
|---|---|---|---|
| New York limit placed | Re-sends the limit every 15-minute candle | **Teal**: `NY LIMIT ORDER WORKING` | Grey line labelled `BUY LIMIT 4607.0` (or `SELL LIMIT`), red SL and green TP1/TP2 lines |
| Price trades **through** the limit by a tick | Filled: 2 contracts at the limit price | **Green** (long) or **red** (short): `IN TRADE (NY)`, note `NY BUY limit filled @ 4607` | Entry label changes to `BUY 4607.0` |
| Price only **touches** the limit | Not filled yet (NinjaTrader's *fill limit on touch* is off in backtests; live fills depend on the queue) | Still teal | |
| Not filled by **10:00** | Order cancelled, no trade today in New York | Grey: `NEW YORK DONE`, note `NY BUY limit @ 4629.4 cancelled: not filled by 10:00` | Entry label `BUY LIMIT (cancelled)`; the lines stop at 10:00 |
| Asia market entry | Fills at the next candle's open (slippage possible) | **Green** or **red**: `IN TRADE (ASIA)` | Entry line at the real fill price |

When an order is placed in real time, NinjaTrader also plays an **alert sound** and adds a line to the **Alerts** window. Every decision is printed in the **Output** window (New > NinjaScript Output).

---

## 4. In the trade

Every trade is **2 contracts**: contract 1 targets **+10 points**, contract 2 (the runner) targets **+20 points**. Both start with the stop at the **range midpoint**.

| Situation | What the bot does | Result (2 contracts, before costs) |
|---|---|---|
| Stop hit before target 1 | Both contracts stop out | −2 × stop points × $10, at most **−$240** |
| **Target 1 hit (+10)** | Contract 1 closes. At the close of that 15-minute candle the runner's stop moves to **entry + 1 point** (orange dashed `SL BE` line; the red SL line ends) | +$100 banked |
| Then target 2 hit (+20) | Runner closes | **+$300** total |
| Then price comes back | Runner closes at entry + 1 | **+$110** total |
| Then still open at the close-out time | Runner closed at market | +$100 plus the runner's open profit |
| At that candle's close, price has already fallen back to entry + 1 or below (but not past the entry) | Runner stop at exact entry instead | about +$100 total if it comes back |
| At that candle's close, price is already back through the entry (rare, a fast reversal) | Runner closed at market at the next candle | about +$100, less the runner's loss |
| Neither target nor stop by the close-out time | Both contracts closed at market: **New York 11:30, Asia 00:00** | Any amount between the stop and target 1 |

Approximate costs: $1 per contract round trip in the backtest (check your broker's fee) plus a tick of slippage on stops and market orders.

---

## 5. After the trade

| Situation | Status box |
|---|---|
| New York traded, skipped or cancelled; still inside 07:00–10:00 | Grey: `NEW YORK DONE` |
| Asia traded or skipped; still inside 20:00–00:00 | Grey: `ASIA DONE` |
| Outside the Asia and New York sessions | Grey: `WAITING FOR A SESSION` |

The note next to each range keeps the last decision for the rest of the trading day (for example `NY BUY limit filled @ 4607`). It doesn't show the trade's profit or loss: see NinjaTrader's **Strategies** tab, **Positions** tab or the trade markers on the chart.

---

## 6. The status box (top right)

```
MGC Opening Range Breakout: <STATUS>
Asia 20:00-00:00  London 02:00-05:00  New York 07:00-10:00  LC 10:00-12:00
ASIA range <low> - <high>  <Asia note>
NY range <low> - <high>  <New York note>
VWAP <value>   Trend: <UP - buys only / DOWN - sells only> (5-day close <price>)
Points per contract: today <+x.x>   month <+y.y> / target 100
```

**Points** are per contract, after commission and slippage (1 MGC point = $10 per contract; with 2 contracts, +1 point = +$20). The month starts on its first trading day.

| Colour | Status text | Meaning |
|---|---|---|
| **Blue** | `ASIA: WATCHING` / `NEW YORK: WATCHING` | Session open, waiting for a breakout that passes all four checks |
| **Teal** | `NY LIMIT ORDER WORKING` | Limit order waiting to fill |
| **Green** | `IN TRADE (NY)` / `IN TRADE (ASIA)` | In a **buy** |
| **Red** | `IN TRADE (NY)` / `IN TRADE (ASIA)` | In a **sell** |
| **Brown** | `MONDAY - NO TRADES` | Monday's trading day |
| **Brown** | `MONTHLY TARGET REACHED - NO TRADES` / `MONTHLY LOSS LIMIT - NO TRADES` | The month's points target (or loss limit) is reached; trading resumes on the next month's first trading day |
| **Slate grey** | `ASIA DONE` / `NEW YORK DONE` / `WAITING FOR A SESSION` | Nothing to do now |

Extra lines that can appear:
- `WARNING: the settings are made for a 15-minute chart`: change the chart to 15 Minute.
- `Trend: not enough history (load more days)`: set *Days to load* to 10 or more.
- `Trend: off`: the trend filter is switched off in the settings.

The box is a 30% tint with no border; the text uses your chart's text colour (white if you set the box opacity to 60 or more).

---

## 7. Platform situations

| Situation | What happens / what to do |
|---|---|
| Chart isn't 15-minute | The bot still runs but on the wrong candles; the status box shows a warning. |
| Trading hours template isn't ETH / 24-hour | The 18:00 day start, VWAP and the Asia session are wrong. Use an ETH template. |
| Strategy enabled in the middle of a trade it would have taken | *Start behaviour = Wait until flat*: it waits for that historical trade to finish and doesn't jump in halfway. |
| Strategy disabled while a trade is open | With NinjaTrader's default options (Tools > Options > Strategies), the strategy's stop and target orders are cancelled, leaving the position **unprotected**. Avoid it, or manage the position by hand. |
| An order is rejected or an error occurs in real time | *Realtime error handling = Stop, cancel, close*: the strategy stops, cancels its orders and closes the position. Check the Log tab, then re-enable it. |
| Internet or data feed drops | Orders already at the broker (stop, targets, limit) stay working; the bot makes no new decisions until data returns. |
| Contract roll | Move the chart to the new front month a few days before the old one's last trading days (gold: **04, 06, 08, 12, 02**, skipping October). |
| Holidays and early closes | The bot doesn't know the exchange calendar. If range candles are missing, the range never forms and there's no trade. |
| Daylight saving changes | Handled automatically (the bot works in New York time). India times shift by an hour (see section 1). |
| Two charts with the bot on the same account | Each instance trades on its own. Run it on one chart per account. |

---

## 8. Settings that change these situations

| Setting (group) | Default | Effect |
|---|---|---|
| *Fixed contracts* (4) | 2 | Size of every trade. 0 = size from *Risk per trade* / *Max contracts* |
| *Daily loss limit $* (4) | 0 (off) | No new trades after the day's closed loss reaches it. $250 stops after one full loss |
| *Daily profit target $* (4) | 0 (off) | No new trades after the day's closed profit reaches it |
| *Runner stop after target 1: breakeven + points* (4) | 1 | Where the runner's stop moves after target 1 |
| *Monthly points target* (4) | 100 | No new trades that month once the month reaches +100 points per contract; 0 = off |
| *Monthly points loss limit* (4) | 0 (off) | No new trades that month once it reaches −N points per contract |
| *Strong close* (4) | 60 | 60 = top/bottom 40% of the candle; 0 = off |
| *Trend filter* (4) | 5 | Trading days for the trend; 0 = off |
| *Min breakout close beyond the range* (4) | 0.5 | Points the close must clear the range by |
| *VWAP filter* (4) | on | Buy above / sell below VWAP |
| *No trades on Monday's trading day* (4) | on | Skip Sunday 18:00 – Monday 17:00 |
| *NY / Asia max stop* (2, 3) | 12 | Skip if the stop is wider |
| *NY / Asia target 1, target 2* (2, 3) | 10, 20 | Targets in points |
| *NY / Asia limit entry* (2, 3) | NY on, Asia off | Limit at the range edge, or market at the breakout close |
| *NY cancel an unfilled limit at* (2) | 10:00 | Limit cancel time |
| *NY / Asia close all positions at* (2, 3) | 11:30, 00:00 | Time exits |
| *Status panel text size / box opacity* (5) | 8, 30 | Look of the status box |

---

## 9. Daily checklist

1. Chart: **MGC front month, 15 Minute, ETH**, *Days to load* 10 or more; status box has no warning.
2. Status box shows the expected state (brown on Monday, blue in a session, grey otherwise) and a trend (`UP` or `DOWN`).
3. Account: the size (2 contracts, at most $240 a trade, about −$480 on the worst day) fits your prop firm's daily loss and drawdown limits; set *Daily loss limit* if needed.
4. Check the month's points in the status box (target 50–100 per contract; the bot stops for the month at +100).
5. Don't disable the strategy while a trade is open.
6. After the session, check the Output window and the trades against the chart.
