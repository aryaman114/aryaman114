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
- **Own stop and target on every follower**: in ticks from that account's own average entry,
  held at the broker as an OCO pair. They follow scale-ins and partial exits, and keep protecting the
  account if NinjaTrader, the PC or the internet goes down.
- **Evaluation pass target**: once an evaluation reaches its profit target on a green day, it is locked
  (flattened, copying stopped) so the pass is not given back. Minimum trading days are respected.
- **Consistency rule tracker**: best day against total profit or against the profit target, with an
  optional daily cap that stops an account before one day gets too big.
- **Leader disconnect protection**: if the leader account loses its connection for longer than a
  set time, every follower's copied positions are closed.
- **Telegram alerts** to your phone for halts (including evaluation passed), disconnects and reconnects
  of the leader or any follower, and optionally rejected orders.
- **Auto-sync**: if a follower's position stays different from the leader's (because of a rejected
  order, a manual trade, a disconnect or a limit that never filled), the copier corrects it after
  a grace period. It cancels leftover copied orders first so the position is never doubled.
- **Any number of follower accounts.** There is no limit, and tools for 10, 20 or 50+ accounts:
  add many at once with a name filter, select several rows, and copy one row's rules onto the rest.
- **Flatten followers** kill switch, **Sync now**, live equity / day P&L / drawdown floor / position
  per account, and a log in the window and on disk.
- Copying keeps running when you close the window. Settings, high-water marks and halts survive restarts.

## Install

### Option 1 (easiest): import the NinjaScript add-on file

1. Download **`PropCopyTrader_NT8_Import.zip`** from this folder. Do **not** unzip it.
2. In NinjaTrader's Control Center choose **Tools > Import > NinjaScript Add-On...** and pick the zip.
3. NinjaTrader copies the add-on in and compiles it. Click **OK** on the message that it was imported.
4. Open **New > Prop Copy Trader**. If the menu item is not there, restart NinjaTrader.

### Option 2: copy the source by hand

- **One file:** copy `PropCopyTrader.cs` to `Documents\NinjaTrader 8\bin\Custom\AddOns\`, or
- **Separate files:** copy the `AddOns/PropCopyTrader` folder to `Documents\NinjaTrader 8\bin\Custom\AddOns\PropCopyTrader`,

then open **New > NinjaScript Editor**, press **F5** to compile, and open **New > Prop Copy Trader**.

**Install it only one way.** The import zip and `PropCopyTrader.cs` both create
`AddOns\PropCopyTrader.cs`, so importing again just updates it. But having that file *and* the
`PropCopyTrader` folder means the same classes twice, and nothing will compile. To switch methods, delete
the other copy first.

### Update or remove

- **Update:** import the new zip and allow it to replace the old file. Your settings are kept, because
  they are saved separately in `Documents\NinjaTrader 8\PropCopyTrader`.
- **Remove:** **Tools > Remove NinjaScript Assembly** does not apply to source add-ons. Instead, delete
  `Documents\NinjaTrader 8\bin\Custom\AddOns\PropCopyTrader.cs` (or the folder) and press F5 in the
  NinjaScript Editor.

## Set up

1. **Leader account**: the account you trade by hand.
2. Add your prop accounts. Either:
   - press **Add accounts...**, type part of the name (e.g. `PA-` or `50K`), press **Tick all shown**,
     then **Add**; or
   - press **Add row** and pick the account in the *Follower account* column.
3. Fill in each follower's rules from your prop firm's dashboard:

| Column | Meaning |
|---|---|
| On | Copy to this account |
| Ratio | Size multiplier. 1 = same size, 0.5 = half (rounded, minimum 1 per order), 10 = NQ to MNQ |
| Invert | Opposite direction. Inverted followers always copy by position |
| Max qty | Position cap in contracts. 0 = none |
| Symbol map | `NQ=MNQ; ES=MES`. Empty = same instrument as the leader |
| Stop ticks | This account's own stop, ticks from its average entry. 0 = none (Executions mode) |
| Target ticks | This account's own profit target, ticks from its average entry. 0 = none (Executions mode) |
| Daily loss | Flatten and stop for the day at this loss (realized + unrealized). 0 = off |
| Profit target | Flatten and stop for the day at this profit. 0 = off |
| Trailing | None / Intraday / EndOfDay |
| Trail DD | Trailing drawdown amount, e.g. 2500 |
| Stop trail at | Balance where the floor stops trailing, e.g. 50100. 0 = keeps trailing |
| Buffer | Dollars of margin kept before any limit |
| High water | Peak balance the trailing drawdown is measured from. **Set it to match your firm's dashboard** before the first start, otherwise it starts at the current balance |
| Start bal | Balance profit is measured from: the evaluation's start balance (e.g. 50000), or the balance after your last payout |
| Pass target | Evaluation profit target, e.g. 3000. 0 = off |
| Min days | Trading days the firm requires to pass. 0 = none |
| Days | Days traded so far, counted from copied fills. Edit it to match the firm |
| Consist. % | Largest share one day may make, e.g. 30 or 50. 0 = off |
| Consist. of | `TotalProfit` (best day vs all profit since Start bal) or `ProfitTarget` (best day vs the pass target) |
| Cap day | Stop for the day before today's profit breaks the consistency rule |
| Best day | Best closed day this period. Edit it to match the firm's dashboard |
| Pass progress, Consistency | Live: profit against target and days, and where the best day stands |

4. Optional settings:
   - **Auto-sync positions after (s)**: on by default, 5 s grace period.
   - **Sync on start**: puts followers into the leader's open positions when you press Start.
   - **Close followers if leader offline for (s)**: default 10. 0 turns it off.
   - **Auto-flatten at (HH:mm)**: local time to flatten every follower and pause until the next session.
   - **New day at (HH:mm)**: local time the trading day rolls over and daily limits reset.
     For CME futures that is 17:00 Central, so enter 18:00 if your PC runs on Eastern time.
5. Press **START**.

Test everything on **Sim** accounts first: make a few Sim accounts in the Control Center's
Accounts tab, use one as the leader, and check sizes, mapping and halts before you go live.

## Follower stop and target

Set **Stop ticks** and/or **Target ticks** on a follower (Executions mode, or any inverted follower):

- When the follower gets into a position, it gets a stop and a target as one OCO pair, priced from
  **its own** average entry price and sized to the whole position. NQ with Stop ticks 40 is a 10-point
  stop.
- When the leader adds, the follower's stop and target grow to the new size and move to the new average.
  When the leader exits, they are cancelled before the exit order is sent, so they can't fill on top of it.
- **If a follower's own stop or target is hit**, that account **sits out** the instrument until the leader is
  flat. It won't jump back in on the leader's next add, and auto-sync won't re-enter it. Its status shows
  *Sitting out until leader is flat*. The next trade after the leader is flat is copied as normal.
- If the broker rejects the stop (usually because price is already past it), the position is closed at market
  so the account is never left without a stop.
- Stopping the copier leaves the stops and targets in place. When you start it again, it replaces them with fresh ones.
- They are *Day* orders, so they expire at the end of the session like most prop firm orders.
- In **Orders** mode these columns are ignored, because followers copy the leader's own stops and targets.

## Evaluation pass target

Set **Start bal** and **Pass target** (and **Min days** if your firm has one) on an evaluation account:

- **Pass progress** shows profit since Start bal against the target, e.g. `2,150 / 3,000 (72%), days 3/5`.
- On a **green day** where profit reaches the target:
  - if every requirement is met (enough trading days, consistency OK), the account is **flattened and
    locked for good**: `EVALUATION PASSED`. You don't give the profit back on the next leader trade.
  - if trading days or consistency are still missing, it is locked **for today only**. Each later day it trades
    until it is green, then locks again, so it builds the remaining days without risking the pass.
- A trading day is counted when a copied order fills on that account. Manual trades are not counted,
  so fix the **Days** column if the firm's count differs.
- To use the account again after a pass (e.g. it becomes funded), press **Reset halt** and set new numbers.

## Consistency rule

Set **Consist. %** and choose what it is measured against:

- **TotalProfit**, typical for payouts: the best day may be at most X% of all profit since *Start bal*.
  The Consistency column shows e.g. `Best 1,500 = 75% of 2,000 (max 30%), need 5,000 total`: keep trading normal
  days until total profit reaches 5,000.
- **ProfitTarget**, typical for evaluations: the best day may be at most X% of the pass target
  (50% of 3,000 means no day above 1,500).
- With **Cap day** ticked, the account is flattened and stopped for the day once today's profit reaches
  the most it may make without breaking the rule (minus *Buffer*). It resumes the next trading day.
- Each day's P&L is recorded at the end of the day (the last value seen before *New day at*), and the
  largest becomes **Best day**. If NinjaTrader wasn't running on a trading day, enter the firm's best
  day yourself.
- **After a payout**: select the accounts, right-click, then **Start new period**. Start bal becomes the current
  equity, and Best day and Days go back to 0.

## Leader disconnect protection

If the leader account's connection is down for longer than **Close followers if leader offline for (s)**:

- The followers' positions in the instruments copied from the leader are closed, and their copied
  orders are cancelled. Anything else on those accounts is left alone.
- When the leader comes back, copying resumes. Followers stay out of any trade the leader still has
  open, and join again from the leader's next trade after it is flat.
- While the leader is offline, auto-sync does nothing, because the leader's positions can't be trusted then.
- If a follower account is disconnected too, nothing can be sent to it. Its broker-side stop
  (*Stop ticks*) is what protects it, which is why setting one is worth it.

## Telegram alerts

1. In Telegram, message **@BotFather**, send `/newbot` and follow the steps. It gives you a **bot token**
   like `123456789:AAH...`.
2. Open a chat with your new bot and send it any message. A bot can't message you first.
3. Get your **chat ID**: open `https://api.telegram.org/bot<your token>/getUpdates` in a browser and copy the
   number after `"chat":{"id":`. For a group, add the bot to the group, send a message there, and use the
   group's ID, which starts with `-`.
4. In the copier's Telegram row, tick **Telegram alerts**, paste the token and chat ID, choose what to send
   and press **Send test**. The log confirms it, or says what is wrong.

What is sent:

| Option | Alerts |
|---|---|
| Halts | Trailing drawdown halt, daily loss, daily profit target, consistency cap, auto-flatten time, pass target reached, **EVALUATION PASSED** |
| Disconnects | Leader or follower down for **10 s or more** (short blips stay quiet), the reconnect, positions closed because the leader went offline, copier started/stopped |
| Rejected orders | Any order rejected on a follower, including a rejected stop and the market close that follows it |

- Alerts are sent from a background thread, so they never slow down copying.
- Alerts that happen together are combined into one message. If 30 accounts halt at once, you get one
  message, not 30. Telegram's rate limits are respected.
- Alerts come from NinjaTrader itself. If the PC or NinjaTrader is down, nothing can be sent.
  Stop ticks at the broker still protect the accounts.
- The bot token is hidden in the window but saved in plain text in `settings.xml`. Treat that file as private.

## Managing many accounts

There is no limit on followers. With many accounts:

- **Set one row up, then copy it.** Fill in one follower's ratio and rules, select it, then press
  **Add accounts...**. New accounts get the same rules when *Copy ratio and risk rules from ...* is
  ticked.
- **Copy rules / Paste rules**: select a row and press **Copy rules**. Select the target rows
  (Ctrl-click, Shift-click, or **Ctrl+A** for all) and press **Paste rules**. Account, on/off, high water
  and halt state stay as they are on each row.
- **Right-click** the grid to turn selected rows on or off, reset halts on them, or select all.
- **Remove selected** and **Reset halt** work on every selected row.
- The status line shows how many followers there are, how many are on and how many are halted.
- Orders go to every follower before anything is logged, so the last account is not held up by the log.
- **Set *High water* on each account** to match its prop firm dashboard. It is the one value that is
  never copied between rows.
- Your broker or prop firm may limit how many orders per second one login can send. If many
  accounts share one Rithmic or Tradovate login and you see rejections, split them across logins.

## Good to know

- **Start flat.** In Executions mode a follower always matches the leader's *position*. If the
  leader is already long 1 when you start and then adds 1, followers buy 2. Use *Sync on start* if
  you want followers to join an open trade.
- **Executions vs Orders.** In Executions mode followers enter and exit at market when the leader does.
  Set *Stop ticks* so each account also has its own stop at the broker. Orders mode copies the leader's
  stops and targets instead, but a copied limit may not fill when the leader's does. Auto-sync then
  cancels it and enters at market.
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
| `AddAccountsWindow.cs` | The *Add accounts* picker for adding many followers at once |
| `TelegramNotifier.cs` | Telegram alerts: background sending, batching, rate limits |
| `Models.cs` | Settings for the copier and each follower |
| `SettingsStore.cs` | Saves settings and writes the log file |

All NinjaTrader events are handed to one worker thread and handled in order, so fills,
order updates and risk checks never race each other. The code uses C# 5 syntax so that it
compiles on every NinjaTrader 8 release.

## Disclaimer

Trading futures carries substantial risk. This software comes with no warranty. Test it on
simulation accounts and watch it closely when you first run it live.
