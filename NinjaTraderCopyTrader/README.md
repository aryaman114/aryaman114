# Prop Copy Trader for NinjaTrader 8

A NinjaTrader 8 add-on that copies trades from one **leader** account to any number of
**follower** accounts. It was built for prop firm accounts on Rithmic, Tradovate or any other
NinjaTrader connection, and enforces each account's risk rules itself so a follower does not
blow an evaluation or funded account.

## Features

- **Two copy modes**
  - **Executions** (default, most robust): each time the leader gets a fill, every follower is brought to
    the leader's scaled net position with a market order. Works with any way you trade: Chart
    Trader, SuperDOM, ATM strategies, NinjaScript strategies.
  - **Orders**: every leader order is mirrored, including market, limit, stop, stop-limit, MIT and
    OCO brackets (ATM stops and targets). Price moves, size changes and cancels are copied too, so
    followers hold their own server-side stops.
- **Per-follower sizing**: ratio multiplier (0.5x, 2x, 10x and so on), a max-contracts cap, and an
  **invert** option to take the other side.
- **Symbol mapping**: trade minis on the leader and micros on a follower (`NQ=MNQ; ES=MES`). Combine
  it with a ratio of 10 for the same dollar exposure.
- **Prop firm risk guard (per follower)**
  - Daily loss limit: flattens the account and stops copying until the next trading day.
  - Daily profit target: flattens the account and stops for the day (helps with consistency rules).
  - Trailing drawdown, **intraday** (real time, open profit included) or **end of day**, with an
    optional level where the floor stops trailing (for example start balance + 100).
  - Safety buffer: acts a set number of dollars *before* a limit is reached.
  - Auto-flatten time: closes all followers at a set time, for example before the firm's daily cutoff.
  - A drawdown breach halts the account until you press **Reset halt**. Daily halts clear on their own at the next session.
- **Auto-sync**: if a follower's position stays different from the leader's (because of a rejected
  order, a manual trade, a disconnect or a limit that never filled), the copier corrects it after
  a grace period. It cancels leftover copied orders first so the position is never doubled.
- **Flatten followers** kill switch, **Sync now**, live equity / day P&L / drawdown floor / position
  per account, and a log in the window and on disk.
- Copying keeps running when you close the window. Settings, high-water marks and halts survive restarts.

## Install

1. Close any open NinjaScript Editor.
2. Copy the `AddOns/PropCopyTrader` folder to
   `Documents\NinjaTrader 8\bin\Custom\AddOns\PropCopyTrader`.
3. In NinjaTrader open **New > NinjaScript Editor** and press **F5** to compile.
   The editor's bottom panel should show no errors.
4. In the Control Center, open **New > Prop Copy Trader**.

To remove it, delete that folder and compile again.

## Set up

1. **Leader account**: the account you trade by hand.
2. **Add follower** for each prop account and pick it in the *Follower account* column.
3. Fill in each follower's rules from your prop firm's dashboard:

| Column | Meaning |
|---|---|
| On | Copy to this account |
| Ratio | Size multiplier. 1 = same size, 0.5 = half (rounded, minimum 1 per order), 10 = NQ to MNQ |
| Invert | Opposite direction. Inverted followers always copy by position |
| Max qty | Position cap in contracts. 0 = none |
| Symbol map | `NQ=MNQ; ES=MES`. Empty = same instrument as the leader |
| Daily loss | Flatten and stop for the day at this loss (realized + unrealized). 0 = off |
| Profit target | Flatten and stop for the day at this profit. 0 = off |
| Trailing | None / Intraday / EndOfDay |
| Trail DD | Trailing drawdown amount, e.g. 2500 |
| Stop trail at | Balance where the floor stops trailing, e.g. 50100. 0 = keeps trailing |
| Buffer | Dollars of margin kept before any limit |
| High water | Peak balance the trailing drawdown is measured from. **Set it to match your firm's dashboard** before the first start, otherwise it starts at the current balance |

4. Optional settings:
   - **Auto-sync positions after (s)**: on by default, 5 s grace period.
   - **Sync on start**: puts followers into the leader's open positions when you press Start.
   - **Auto-flatten at (HH:mm)**: local time to flatten every follower and pause until the next session.
   - **New day at (HH:mm)**: local time the trading day rolls over and daily limits reset.
     For CME futures that is 17:00 Central, so enter 18:00 if your PC runs on Eastern time.
5. Press **START**.

Test everything on **Sim** accounts first: make a few Sim accounts in the Control Center's
Accounts tab, use one as the leader, and check sizes, mapping and halts before you go live.

## Good to know

- **Start flat.** In Executions mode a follower always matches the leader's *position*. If the
  leader is already long 1 when you start and then adds 1, followers buy 2. Use *Sync on start* if
  you want followers to join an open trade.
- **Executions vs Orders.** In Executions mode a follower only holds positions. Its exits come
  as market orders when the leader exits, so if the PC or connection fails while you are in a
  trade, the follower has no stop of its own. Orders mode gives every follower its own working stop and target, but a
  copied limit may not fill when the leader's fills. Auto-sync then cancels it and enters at market.
- **Brackets in Orders mode**: when an ATM places its stop and target, they are copied straight
  away, even to a follower whose entry limit has not filled yet. Auto-sync fixes the position
  within the grace period. If that matters to you, use market entries or Executions mode.
- Daily P&L uses NinjaTrader's *Realized + Unrealized P&L* account values, and equity uses *Net
  Liquidation* (or cash value + unrealized). Check they match your firm's numbers for your connection.
- Stopping the copier does **not** cancel orders on followers, so copied stops keep protecting
  open positions. Use **Flatten followers** to close everything.
- Logs: `Documents\NinjaTrader 8\PropCopyTrader\log-YYYYMMDD.txt`.
  Settings: `Documents\NinjaTrader 8\PropCopyTrader\settings.xml`.
- **Read your prop firm's rules on copy trading.** Most firms allow copying between your own
  accounts at that firm. Some do not allow copying between different firms, or to or from accounts that belong to other people.
  You are responsible for following each firm's terms.

## Files

| File | Purpose |
|---|---|
| `PropCopyTraderAddOn.cs` | Registers the add-on, adds the menu item, holds the running engine |
| `CopyEngine.cs` | Copying, order mirroring, auto-sync and the risk guard |
| `CopyTraderWindow.cs` | The window, built in code with no XAML |
| `Models.cs` | Settings for the copier and each follower |
| `SettingsStore.cs` | Saves settings and writes the log file |

All NinjaTrader events are handed to one worker thread and handled in order, so fills,
order updates and risk checks never race each other. The code uses C# 5 syntax so that it
compiles on every NinjaTrader 8 release.

## Disclaimer

Trading futures carries substantial risk. This software comes with no warranty. Test it on
simulation accounts and watch it closely when you first run it live.
