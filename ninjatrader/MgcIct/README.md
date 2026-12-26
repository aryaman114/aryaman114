# MgcIctStrategy: NinjaTrader 8 strategy for MGC

Trades **MGC (Micro Gold) only**, buys and sells, on a **5-minute chart**. On any other instrument or time frame it shows a red message and does not trade. All times are New York time; your PC time zone does not matter.

## How it trades

Shown for a buy. A sell is the mirror image. Everything is decided on closed 5-minute candles.

| Step | Rule |
|---|---|
| 0. 1-hour direction | **First an ITL must be confirmed on the 1-hour chart** (its right swing has formed). Then the bot goes to the 5-minute chart and looks **only for buys**, from an FVG made **after** the confirm. **After an ITH: only sells.** The direction changes when the other one is confirmed. It ends when price breaks the level (4 closes in a row beyond it) or after 5 days; then the bot waits for a new ITH / ITL. |
| 1. Liquidity | **STL** = **three 5-minute swing lows**: left, middle, right, with the **middle one the lowest**. The STL is the middle low. **STH** = the same with swing highs, the middle one the highest. **ITH / ITL** = the same three swings on the **1-hour** chart. *Off, can be switched on:* an STH / STL also needs a valid FVG between the middle and the right swing. A level is active once its right swing has formed. A level counts until price trades through it. |
| 2. Sweep | Price goes below an STL or ITL, and a 5-minute candle **closes back above it** within 3 candles. No close back = a real break, no setup. |
| 3. MSS | A 5-minute candle **closes** above the last swing high (3 candles) before the sweep low. **No MSS, no trade.** |
| 4. Zone | An **FVG** near the swept level (within 1.5 x ATR). Order block and breaker block are off; they can be switched on. Only the **two nearest** are kept. A zone is extended **until it is filled or until the end of the day**. |
| 5. Entry | Limit order, waiting for price to come back: **FVG = its middle (50%)**, order block and breaker block = the zone edge. With two zones open, the order goes to the entry price reaches first. Only in the **Asia session 20:00-00:00** and the **New York session 07:00-10:00**. |
| EMA 14 | *Off, can be switched on:* **buy only while the last 5-minute candle closed above the EMA 14, sell only while it closed below.** The waiting order is cancelled when price closes on the wrong side and sent again when it comes back. |
| 6. Stop | At the **sweep low**, the new short-term low the sweep made (sell: the sweep high). |
| 7. Target | The nearest opposite STH / ITH that pays at least 1.5 x the risk. If there is none: 2 x the risk. |
| 8. End of day | Orders cancelled, position closed and zones ended at **15:55**. |

**The levels:** the left, mid and right swing of an STH / STL (5-minute) and an ITH / ITL (1-hour). A line ends where price trades through it. On the chart an STH / STL is marked only when there is a valid FVG (gold) from its mid to its right swing.

![STH, STL, ITH and ITL](sth-stl-ith-itl.png)

The 1-hour levels larger:

![ITH and ITL](ith-itl.png)

**The zones**

* **FVG:** the gap between candle 1 and candle 3. It is valid only if the **2nd candle does not cross the 1st candle's low** (bearish FVG: the 1st candle's high). Filled when price trades to the far side.
* **Order block:** the last down-close candle at the sweep low, once a candle closes above it. Filled when a candle closes through the far side.
* **Breaker block:** the **continuous up-close candles** of the swing high between the swept level and the sweep low, once a candle closes above them. Filled like an order block.

**Sessions:** sweeps, MSS and zones are followed all day, so a setup made outside a session can still be entered in the next one while its zone is open. An unfilled order is cancelled when its session ends. An **open trade is kept** after the session ends, until its stop, its target or 15:55.

**Trade rules:** one order or position at a time; the newest sweep goes first. If price goes beyond the sweep low / high, the setup is dropped and starts again from the sweep. After a trade, that side needs a new sweep and a new MSS.

![Sell example](chart-sell.png)

![Buy example](chart-buy.png)

*The 5-minute part is drawn from the strategy's own drawing calls on test data (made-up prices).*

## On the chart

| Drawing | What it shows |
|---|---|
| Gold box *FVG*, silver box *Breaker* | The zones of a setup, extended until filled or the end of the day (+ buy, - sell) |
| Orange line *ITH / ITL*, grey dotted line *STH / STL* | The nearest levels not taken yet. An STH / STL is marked **only when a valid FVG lies between its middle and right swing**; the others are still traded, their line is just not drawn |
| Blue ▲ / orange ▼ | The sweep, with its price |
| EMA line | EMA 14 of the 5-minute closes, only when the EMA filter is on |
| Orange label *ITL confirmed: buy* / *ITH confirmed: sell* | The moment the 1-hour level was confirmed |
| Aqua line *MSS* | The swing the MSS closed through |
| Gold / red / green line | Entry, stop, target; the one that was hit says *hit* |
| Green ▲ / red ▼ arrow | The fill |
| Note, top left | Each side's step, trades, day P&L, and why there is no new order |

**Only FVGs are traded.** To trade order blocks and breaker blocks too, switch them on under *2. Entry zones*. Order block boxes are hidden; each drawing has its own switch under *6. Display*.

## Prop firm limits

Before each order the number of contracts is worked out from the stop, so that a full stop fits **all** of these. If not even one contract fits, there is no trade.

| Setting | Default | |
|---|---|---|
| Risk per trade | $200 | 1 MGC contract = $10 per point |
| Max contracts | 3 | |
| Daily loss limit | $500 | Set it below your firm's limit: slippage and commission come on top |
| Stop after daily profit | $1000 | Helps with consistency rules |
| Max trades / losing trades per day | 3 / 2 | |
| Trailing drawdown | $2000 | From the highest equity, open profit included. Starts again each time the strategy is enabled |
| **Account floor** | off | **Set this.** The balance at which your firm closes the account, from your dashboard. Update it when it trails up |
| Count the account's own day P&L | on | Also counts manual trades and trades before a restart. If Sim101 stays blocked because of old results, turn it off there |

These defaults are a starting point for a 50K account, not any firm's rules. The trading day starts at 18:00, so **Asia and the New York session after it share the same daily limits**: 3 trades (or 2 losses) in Asia means no New York trade. The trade and loss counts start again if you disable and enable the strategy; the account's day P&L does not.

**Ask your firm before you run it.** Some firms ban fully automated trading on funded accounts even if evaluations allow it, and some do not support NinjaTrader at all. A breach can cost the account.

## Install

1. Copy `MgcIctStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with at least 10 days of data.
4. **Strategies → MgcIctStrategy**, check the settings, choose **Sim101**, enable it.

Order of testing: **Strategy Analyzer** (set *Trailing drawdown* to 0 to see the whole period, otherwise it stops when $2000 is lost) → **Sim101** for a few weeks → evaluation account.

## Other settings

| Group | Setting | Default |
|---|---|---|
| 1. Liquidity and MSS | Sweeps to trade | STH/STL and ITH/ITL (or ITH/ITL only) |
| | STH / STL type (5m) | Three swings (or three candles: many more levels and trades) |
| | Confirm ITH / ITL first | on |
| | STH / STL needs an FVG | off |
| | ITH / ITL type (1h) | Three swings (or three candles) |
| | Swing strength | 1 candle each side |
| | STH / STL max age, ITH / ITL max age | 144 bars, 5 days |
| | Bars to close back, max bars from sweep to MSS | 3, 24 |
| 2. Entry zones | FVG; order block, breaker block | on; off |
| | Max zones per setup, near the level | 2, 1.5 x ATR |
| | Min FVG size, bars to find a zone after the MSS | 5 ticks, 12 |
| | Entry at | `FvgMiddle` (or `ZoneEdge`, `ZoneMiddle` for all zones) |
| | Use EMA filter, EMA period | off, 14 |
| 3. Stop and target | Stop buffer | 0 ticks (exactly at the STL / STH) |
| | Target, minimum / fixed reward to risk | opposite liquidity, 1.5 / 2 |
| | Move stop to entry; move it at | off; 1 x the stop |
| 4. Hours | Entry sessions | `2000-0000,0700-1000` |
| | End of day | 1555 |
| | No-trade windows | empty; for news write `0825-0840,1355-1410` |
| 6. Display | Draw FVG; breaker; levels, sweep and MSS; entry, stop and target; status note | on |
| | Mark only STH / STL with an FVG | on |
| | Draw order block | off |

**Move stop to entry** (off by default): once a 5-minute candle after the fill has gone as far in favour as the stop is away, the stop moves to the entry price. It is checked when a candle closes, not inside the candle. If price is already back at the entry by then, the trade is closed at market. Being out at the entry counts as a trade, but not as a loss, for the daily limits.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as C# 5 against a stand-in for the NinjaTrader API, and a bar-by-bar test engine ran it on **made-up MGC prices** (20 setting variants, 6 price series of 60 days each, plus 69 more series of 30 days). Separate checks looked at every order, level and zone: left / middle / right swing (and the FVG, when that rule is on) for every STH / STL, the 1-hour direction rebuilt on its own for every order, MSS before every order, entry at the FVG middle, stop on the swept STL / STH, the FVG 2nd-candle rule, at most two zones, zones ending at the fill or the end of the day, risk and contracts within the limits, entries only inside the two sessions and on the right side of the EMA 14 when that filter is on, flat after 15:55. Every trade was also replayed on the candles with separate code, the moved stop included.

**First test on real MGC prices: it lost money.** Default settings, Yahoo 5-minute MGC candles, 15 October to 24 December 2026 (51 trading days), $1.20 cost per contract, run in the same test engine and not in NinjaTrader: 19 trades, 5 wins, **-$1,010**, largest drop $1,709. Trades: [mgc-backtest-trades.csv](mgc-backtest-trades.csv). With *Move stop to entry* on, the same weeks gave 20 trades: 4 wins, 10 out at the entry, 6 losses, **+$55** (about -$9 with 2 ticks of slippage on each stop or market exit). This is a small sample; test at least 12 months in the Strategy Analyzer before using an account.

One case can go over the daily trade or loss count by one: an entry fills in parts, the first part is stopped out, and the rest fills before the broker processes the cancel. The stop still protects it.

Made-up prices say nothing about whether it makes money. If NinjaTrader reports a compile error, send the message.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
