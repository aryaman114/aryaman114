# MgcIctOrbStrategy: NinjaTrader 8 strategy for MGC

Trades buys and sells on a **5-minute MGC** chart: 1-hour premium / discount bias, opening range breakout, MSS, then an FVG, breaker or unicorn entry. **One trade in Asia (20:00–00:00) and one in New York (07:00–10:00)**, so at most two a day. All times are New York time; the strategy converts bar times itself, so your PC time zone does not matter.

## How it trades

| Step | Rule |
|---|---|
| 1. Bias | The latest **1-hour swing high and swing low** are the range (a swing is higher / lower than the 2 candles on each side). Above 50% is **premium: sells only**. Below 50% is **discount: buys only**. The **entry price** must be in the right half. If price trades past the swing, the range stretches to the new high / low until a new swing forms. |
| 2. Opening range breakout | The first **15 minutes** of the session are the opening range. A 5-minute candle must **close** below it for a sell, above it for a buy. A close out of the other side replaces the breakout. |
| 3. MSS | A 5-minute candle **closes** through the last swing against the current structure: below a swing low for a sell, above a swing high for a buy. It must happen inside the session, before or after the breakout. |
| 4. Entry | A **limit order** on the first zone of the MSS leg that is ready:<br>**FVG:** the **midpoint** of the gap.<br>**Breaker:** the consecutive same-colour candles at the broken swing, marked **body to body**. Buy at the **top body**, sell at the **bottom body**. The leg must first have taken the swing before it (the ICT liquidity sweep).<br>**Unicorn** (FVG overlapping the breaker): the **midpoint of the overlap**.<br>If several are ready on the same candle: the unicorn, otherwise the one nearest to price. A zone is used once; if price has already been back to it, it is skipped. |
| 5. Stop | 2 ticks beyond the high (sell) / low (buy) of the MSS leg, at least 3 and at most **20 points** from the entry. |
| 6. Target | **2 x the risk**. |
| 7. End of session | An unfilled order is cancelled and an open trade is closed. |

An unfilled order is also cancelled if price reaches the target first, if price passes the high / low of the MSS leg, if the structure shifts the other way, or if the opening range breaks the other way. The strategy then looks for the next zone. If an order is rejected, or you cancel it by hand, that session is over.

![Sell from an FVG in Asia](sell-fvg.png)

*Asia sell: entry in premium, MSS, close below the opening range, sell at the middle of the FVG, target hit.*

![Buy from a breaker in New York](buy-breaker.png)

*New York buy: entry in discount, close above the opening range and MSS on the same candle, buy at the top body of the breaker, target hit.*

*Both images use made-up prices and are drawn from the strategy's own drawing calls in a test engine. They are not NinjaTrader screenshots, and they were picked to show the rules, not the results.*

## On the chart

| Drawing | What it shows |
|---|---|
| Red / green shading, dashed lines | 1-hour range: premium, discount and the 50% line |
| Blue dashed vertical lines | Session start and end |
| Blue box and lines | Opening range, its high / low, and the breakout |
| Aqua line | MSS level |
| Gold / silver / violet box | FVG / breaker / unicorn |
| Gold, red, green lines | Entry, stop and target, with the price; the one that was hit says *hit* |
| Arrow | The fill |
| Note, top left | Bias now, the step the session is at, and the last event |

A setup that ends without a trade is removed from the chart. The Output window keeps the full list of events.

## Install

1. Copy `MgcIctOrbStrategy.cs` to `Documents\NinjaTrader 8\bin\Custom\Strategies\`.
2. In NinjaTrader: **New → NinjaScript Editor**, open the file, press **F5** to compile.
3. Open a **5-minute MGC** chart with full (ETH) trading hours and at least 5 days of data.
4. **Strategies → MgcIctOrbStrategy**, check the settings, choose the **Sim101** account and enable it.

Start it before the session: after a restart it replays the chart's history, and a trade it finds there counts as that session's trade.

## Settings

| Group | Setting | Default |
|---|---|---|
| 1. Sessions | Trade Asia, start / end | on, 2000 / 2400 |
| | Trade New York, start / end | on, 700 / 1000 |
| | Close the trade at session end | on |
| 2. Setup | 1H swing strength (candles each side) | 2 |
| | Opening range (minutes) | 15 |
| | Need opening range breakout | on |
| | 5-minute swing strength for the MSS | 2 |
| 3. Entry zones | Use FVG / breaker / unicorn | on / on / on |
| | Min FVG size (ticks) | 5 |
| | Breaker needs a swept high / low | on |
| | Max breaker candles | 5 |
| 4. Risk | Contracts | 1 |
| | Target (x risk) | 2 |
| | Stop buffer (ticks) | 2 |
| | Min / max stop (points) | 3 / 20 |
| | Cancel order if target hit before fill | on |
| 5. Display | Print events, show drawings, label opacity, text sizes | on, on, 30, 9 / 10 |

One MGC point is $10 per contract, so a 20-point stop risks $200 per contract plus costs.

## How it was checked

NinjaTrader only runs on Windows, so this file has **not been compiled inside NinjaTrader yet**. It compiles as **C# 5** against a stand-in for the NinjaTrader API. A bar-by-bar test engine ran it on **made-up 5-minute data** (24 runs of 8 weeks, including setting variants, 443 trades). A separate check on the raw candles found no broken rule for: fills only inside the sessions, one trade per session, a close outside the opening range before the order, entry in the right half of the 1-hour range, stop between 3 and 20 points (when the limit is on), and a 2R target. Rejected orders and a wrong chart timeframe were tested too. The MSS and zones were checked by eye on charts like the ones above.

Made-up prices say nothing about whether it makes money. Test it in the **Strategy Analyzer** on real MGC data, then on **Sim101**, before trading live. On 5-minute bars the Strategy Analyzer has to guess whether the stop or target came first inside a candle, so use Market Replay for the closest result.

*Trading futures carries substantial risk. This code is a tool for testing, not financial advice.*
