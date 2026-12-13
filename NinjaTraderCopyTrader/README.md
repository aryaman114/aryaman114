# Prop Copy Trader for NinjaTrader 8

A NinjaScript AddOn that copies every order from one **leader** account to any number of **follower** accounts: prop firm evaluation or funded accounts, Sim, or live.

You trade the leader as usual (Chart Trader, SuperDOM, ATM strategies, hotkeys, or a strategy). Each follower gets the same order, scaled by its own ratio. When you move or cancel an order on the leader, the copier does the same on every follower.

![Prop Copy Trader window: leader account, 10 follower accounts with ratio and risk limits, Telegram alert options, buttons and log](images/copy-trader-window.png)

<sub>Illustration of the dashboard with sample data (drawn from the add-on's layout code; colors in NinjaTrader follow your skin).</sub>

> **Check your prop firm's rules first.** Most firms let you copy trades between **your own** accounts at that firm. Many forbid copying to or from other people's accounts, hedging between accounts, or copying between some firms. Some cap how many accounts you may hold. Read your firm's current terms before you use this on evaluation or funded accounts.

---

## Install

**Download:** [`dist/PropCopyTrader_NT8.zip`](dist/PropCopyTrader_NT8.zip)

**Option A: import (easiest)**
1. In NinjaTrader: **Control Center → Tools → Import → NinjaScript Add-On…**
2. Pick `PropCopyTrader_NT8.zip`. NinjaTrader copies the files and compiles them.
3. Restart NinjaTrader, then open **Control Center → New → Prop Copy Trader**.

**Option B: copy by hand** (if the import complains)
1. Close any NinjaScript Editor windows.
2. Extract the zip and copy its `AddOns\PropCopyTrader` folder into `Documents\NinjaTrader 8\bin\Custom\AddOns\`.
   You should end up with `...\bin\Custom\AddOns\PropCopyTrader\CopyTraderEngine.cs` and the other `.cs` files. Ignore `Info.xml`.
3. Open **New → NinjaScript Editor** and press **F5** to compile. Fix any errors it reports before you continue.
4. Restart NinjaTrader, then open **Control Center → New → Prop Copy Trader**.

**Updating:** import the new zip and allow it to overwrite the files (or copy the folder over the old one), then restart. Your settings are kept.

The menu entry and the window use the add-on's own icon (drawn in code, so there are no image files to copy):

<img src="images/icon-preview.png" alt="Prop Copy Trader icon in the Control Center New menu and at 16, 32 and 64 px" width="560">

Settings are saved to `Documents\NinjaTrader 8\PropCopyTrader\settings.xml`, and daily logs go to `...\PropCopyTrader\logs\`.

## Quick start

1. Connect every account you need (for example, several Rithmic or Tradovate prop connections at once, via **Connections**).
2. Pick the **Leader** account.
3. Fill the follower rows. There are **10 slots by default**, and you can add as many more as you like. **+ Add all connected accounts** fills them in one click.
4. For each follower, set **Ratio**, **Max qty** and the risk limits (see below), then tick **On**.
5. Click **Start copying**. Test on Sim accounts first: set a Sim account as leader, other Sim accounts as followers, and run a few brackets.
6. Trade **only on the leader account** (in Chart Trader or SuperDOM, set the account to the leader). Don't trade the followers by hand while copying is running.

### Master (leader) and follower positions

Each follower holds **leader position × Ratio**, capped at **Max qty**, with the symbol changed by **Symbol map** if you set one (for example `NQ=MNQ`). The **Leader** tile shows the master's position. In the follower grid, the **Position** and **Status** columns show each follower: **Active** means it matches, **DRIFT** means it doesn't (click **Sync positions** or turn on **Auto-sync**), and **HALTED** means a risk limit flattened it and switched it off.

![Master (leader) and follower accounts: how positions are copied with ratio, symbol map and max qty, how to set it up, and how to read positions on the dashboard](images/leader-and-follower-positions.png)

## The dashboard

**Top bar:** leader account, **Start / Stop copying**, and the actions you need fast, always visible: **⟲ Sync positions**, **Flatten followers** and **⛔ KILL** (stop copying and flatten the leader and every follower).

**Summary tiles** (updated every second; the border turns green, orange or red when something needs your eye):

| Tile | Shows |
|---|---|
| **Copying** | RUNNING (green) since when, or STOPPED |
| **Leader** | Leader position, day P&L, connected or not |
| **Followers active** | Active / enabled followers (orange if some enabled accounts aren't active) |
| **Followers day P&L** | Total of all followers, with the best and worst account |
| **Needs attention** | Count of drifting, halted, disconnected or rejected accounts (`0 ✓` when all is well) |
| **Safety** | Auto-flatten time and countdown, Auto-sync and Telegram on/off |

**Tabs:** **Accounts** (the follower grid; its tab shows `⚠ n` when accounts need attention), **Risk & automation**, **Telegram alerts**.

**Activity log** at the bottom: red = problems (rejections, halts, failures, kill switch), orange = warnings (drift, sync, disconnects, flattens). Tick **Problems only** to hide normal lines. Drag the divider above it to resize.

### Accounts tab: follower columns

Status, position and P&L come first so you can scan them while trading; settings follow. Hover any column header for an explanation. Rows that are switched off (including halted accounts) are dimmed.

| Column | What it does |
|---|---|
| **On** | Copy to this account. The copier turns it off itself when a risk rule halts the account. |
| **Follower account** | The account orders are copied to. |
| **Status** | ● green = Active; ● orange = `DRIFT` (position differs from leader × ratio), Disconnected, Account not found; ● red = `HALTED` or order rejected; ● grey = off/stopped. |
| **Position / Day P&L** | Live read-outs; P&L is green or red. |
| **Ratio ×** | Follower quantity = leader quantity × ratio. `1` = same size, `2` = double, `10` = 1 NQ → 10 MNQ. Whole-number ratios work best (see Limitations). |
| **Max qty** | Hard cap on contracts per order **and** on net position. Set it to your firm's max contracts. `0` = no cap. |
| **Daily loss $** | When today's P&L (realized + unrealized) reaches −value: flatten, halt, and stop copying to this account. |
| **Profit target $** | When today's P&L reaches +value: flatten and halt. Use it to lock in an evaluation pass or respect daily consistency rules. |
| **Equity floor $** | Flatten and halt when account equity falls to this value. Set it a buffer **above** your trailing drawdown liquidation level. |
| **Symbol map** | Trade a different contract on this follower, e.g. `NQ=MNQ; ES=MES`. The expiry month is kept. |

Below the grid: **+ Add follower**, **+ Add all connected**, **− Remove selected**, **⟳ Refresh accounts**, **Enable all / Disable all**, **💾 Save**.

### Risk & automation and Telegram tabs

![Risk & automation tab (Auto-sync, End of day auto-flatten, per-account limits) and Telegram alerts tab (connection and alert types)](images/copy-trader-tabs.png)

- **Auto-sync drift** (+ seconds): if a follower's position stays different from leader × ratio for longer than this, the copier cancels that follower's leftover copied orders and corrects the position with a market order. Typical causes: a limit order filled on the leader but not on the follower, a rejection, or a disconnect. It is off by default, and the Status column flags drift either way.
- **Auto-flatten at HH:mm**: at this time (this PC's clock), flatten all followers (and the leader if ticked) and stop copying new orders until tomorrow. Use it for the "flat by close" rule.
- **Telegram alerts**: the bot token, chat ID, **Send test**, and a switch for each alert type (below).

## Telegram alerts

Tick **Telegram alerts**, then choose which events to send:

| Alert | When | Example |
|---|---|---|
| **entries** | The leader opens (or reverses) a position | `🟢 ENTRY: LONG 2 NQ 03-27 @ 21500.00` · `SL: 21480.00 (-20.00 pts, -$800)` · `TP: 21540.00 (+40.00 pts, +$1,600)` · `Followers matching leader: 9/10` · `⚠️ Not matching: APEX-3 (have 0, want 2)` |
| **SL / TP exits** | A leader exit fills | `🛑 STOP LOSS hit`, `🎯 TAKE PROFIT hit`, `🟡 STOP hit in profit / breakeven` or `⚪ EXIT`, with fill price, points, $ result, what's left, and follower status |
| **halts** | A risk rule halts a follower | `⛔ account HALTED` · account, reason, position before flatten, day P&L |
| **rejected orders** | A copied order, a sync order or a leader order is rejected | `⚠️ order REJECTED` · account, order, broker message |
| **drift / sync** | A follower stays out of line with leader × ratio for 15 s or more (longer if your grace is longer), auto-sync or **Sync positions now** sends market orders, and when it's back in line | `⚠️ DRIFT` · `• PROP-05: NQ 03-27 have 0, want 2 (for 16 s)` / `🔧 AUTO-SYNC market orders sent` / `✅ DRIFT resolved` |
| **kill switch** | The ⛔ KILL button is used, then a check ~5 s later | `🚨 KILL SWITCH used` · every account's position before the flatten · then `✅ all flat` or `🚨 still OPEN after 5 s: PROP-02: NQ +4` |
| **disconnects** | The leader or an enabled follower is down for 10+ seconds, and again when it's back | `🔌 DISCONNECTED` / `✅ RECONNECTED` · accounts, time down |

How they behave:
- **Entry, SL and TP alerts follow the leader's trade**, so with 10 followers you get one message per entry or exit, not ten. Each message says how many followers match the leader and names any that don't. The entry alert waits ~1.5 s so the ATM bracket's SL/TP prices are included. Exit alerts wait ~3 s to combine partial fills.
- **Points and $** are for the leader, before commissions ($ = points × contracts × the instrument's point value).
- Alerts that happen together are combined into one message (at most one every 2 s), so a connection drop that takes 10 accounts with it is one message.
- Connection blips shorter than 10 s are ignored.

<img src="images/telegram-alerts.png" alt="Example Telegram alerts: entry with SL/TP, rejected order, take profit, stop loss, halted account, disconnect" width="380">

Setup (about 2 minutes). The picture walks through it with example values:

![Telegram setup example: create a bot with BotFather to get the bot token, press Start in your bot, open getUpdates to find the chat ID, paste both into the add-on and click Send test](images/telegram-setup-example.png)

![Creating a bot in BotFather: search BotFather with the verified tick, tap START, send /newbot, a name and a username ending in bot, then copy the token](images/botfather-create-bot.png)

![Getting the chat ID: message your bot, open the getUpdates address with your token, and read the number after "chat":{"id":](images/telegram-get-chat-id.png)

Steps:

1. In Telegram, message **@BotFather**, send `/newbot`, and follow the prompts. Copy the **bot token** it gives you (looks like `123456789:AAH...`).
2. Open a chat with your new bot and press **Start** (or send it any message). A bot can't message you until you do.
3. Get your **chat ID**: open `https://api.telegram.org/bot<YOUR_TOKEN>/getUpdates` in a browser and copy the number after `"chat":{"id":`. For a group, add the bot to the group, send a message there, and use the group's ID (it starts with `-`). For your private chat, the chat ID is the same as your Telegram user ID, which **@userinfobot** will also tell you.
4. In the Copy Trader window, tick **Telegram alerts** and the alert types you want, paste the token and chat ID, click **Send test**, and then **Save**.

Troubleshooting:

| Problem | Fix |
|---|---|
| getUpdates shows `{"ok":true,"result":[]}` (no chat ID) | You haven't messaged **this** bot yet, or you messaged a different bot. Open `https://api.telegram.org/bot<YOUR_TOKEN>/getMe` to see the bot's `username`, open `t.me/<username>`, press **Start**, send "hi", and refresh getUpdates. |
| `401 Unauthorized` (in the browser, or in the add-on log after **Send test**) | The token is wrong, incomplete or revoked. Get the current one from @BotFather: `/mybots` → your bot → **API Token**. |
| `400` / `403` after **Send test** | The chat ID is wrong, or you haven't pressed **Start** in your bot's chat. A group ID needs its minus sign. |
| `409 Conflict … webhook` in getUpdates | Open `https://api.telegram.org/bot<YOUR_TOKEN>/deleteWebhook` once, then try getUpdates again. |
| "Telegram unreachable" in the log | The NinjaTrader PC can't reach `api.telegram.org` (no internet, firewall or VPN). |
| Two bots, two tokens | The number before `:` in a token is the bot's ID. The chat ID only works with the bot you messaged, so use that bot's token. |

Notes:
- Messages are sent in the background, so a slow or failed send never delays copying. The result (sent / FAILED + reason) appears in the log.
- The bot token is saved in plain text in `settings.xml`. Anyone with the token can send messages as your bot (not read your account), so don't share that file.
- NinjaTrader's PC needs internet access to `api.telegram.org`.
- If a token has been shared anywhere (a chat, a screenshot), revoke it in @BotFather (`/mybots` → your bot → **API Token** → **Revoke current token**) and paste the new one into the add-on. Your chat ID doesn't change.

## How it works

- The add-on listens to the leader account's order events. A new leader order (market, limit, stop, stop-limit, MIT) is copied to each enabled follower with the same side, type, prices and time in force, at the scaled quantity. Copied orders are named `CT <original name>` and marked as automated.
- **Brackets / ATM:** the leader's stop and target legs are copied as an OCO pair on each follower, with a fresh OCO id per follower. When you drag a stop or target on the leader, the followers' copies move too.
- When the leader cancels an order, it is cancelled on the followers. One exception: if the leg was cancelled because its OCO partner **filled**, the follower leg is left for the follower's own OCO to handle. This avoids leaving a follower in a position with no stop.
- Orders that were already working on the leader when you press Start are **not** copied. Use **Sync positions now** if followers need to catch up.
- All work runs on one background thread, so events are processed in order and the NinjaTrader UI isn't blocked.

## Limitations to know

- A limit order can fill on the leader and not on a follower (queue position). Watch for `DRIFT`, or turn on Auto-sync.
- Fractional ratios (e.g. 0.5) round each order, so partial exits can leave followers off by a contract. Prefer whole ratios, or rely on Auto-sync.
- If **Max qty** shrinks an entry, later exits are still sized from the leader. Auto-sync corrects any over-exit. It's best to choose ratios that stay under the cap.
- Daily P&L comes from the account values your connection reports (Rithmic and Tradovate reset them each session). Your firm's own dashboard is the authority. Treat these limits as an extra safety net set **inside** the firm's limits.
- The copier runs inside NinjaTrader on your PC. If the PC, NinjaTrader or the connection goes down, copying stops, but the stops already sitting on each follower stay at the broker.

## Files

| File | What it is |
|---|---|
| `CopyTraderAddOn.cs` | Adds **Prop Copy Trader** to Control Center → New |
| `CopyTraderWindow.cs` | The dashboard: top bar, summary tiles, Accounts / Risk / Telegram tabs, activity log |
| `CopyTraderEngine.cs` | Copying, risk rules, drift/auto-sync, kill switch, alerts |
| `CopyTraderSettings.cs` | Settings model, saved to `settings.xml` |
| `TelegramNotifier.cs` | Sends Telegram messages in the background |
| `CopyTraderIcon.cs` | The menu and window icon, drawn in code |

## Ideas for later

In order of importance for prop accounts:

1. **Trailing drawdown guard:** track each account's peak balance and move the equity floor up automatically, with a **Buffer $** column and a Telegram warning near the limit.
2. **News and trading-hours blackout:** time windows (e.g. CPI, FOMC) when new entries aren't copied and followers can be flattened beforehand.
3. **Fill guarantee:** when the leader fills, convert any follower copy that hasn't filled within X seconds to market.
4. **Telegram remote control:** `/status`, `/pause`, `/resume`, `/flatten`, `/kill` from your phone, accepted only from your chat ID.
5. **End-of-day summary and consistency tracker:** daily per-account report, plus a warning when today's profit nears the firm's consistency limit.
6. Smaller extras: stop-moved (breakeven) alert, "exits only" mode per account, scaling-plan contract caps, daily trade journal CSV, optional auto-start.
