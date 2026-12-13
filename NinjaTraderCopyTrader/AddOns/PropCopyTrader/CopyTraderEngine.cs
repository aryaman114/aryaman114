// Prop Copy Trader for NinjaTrader 8
// Engine: mirrors every order placed on the leader account to N follower accounts
// (submit / change / cancel, OCO brackets preserved), watches for position drift,
// and enforces per-follower prop-firm risk rules.
//
// Threading: NinjaTrader raises account events on its own threads. Handlers here only
// take a snapshot of the event and queue it. One worker thread processes the queue, so the
// engine state needs no locks and no NinjaTrader call is made while one of our locks is held.

#region Using declarations
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using NinjaTrader.Cbi;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public sealed class CopyTraderEngine : IDisposable
	{
		#region Nested types

		private sealed class RefComparer<T> : IEqualityComparer<T> where T : class
		{
			public static readonly RefComparer<T> Instance = new RefComparer<T>();
			public bool Equals(T x, T y) { return ReferenceEquals(x, y); }
			public int GetHashCode(T obj) { return RuntimeHelpers.GetHashCode(obj); }
		}

		/// <summary>Values of a leader order captured when the event fired (the Order object keeps changing).</summary>
		private sealed class OrderSnapshot
		{
			public Order Order;
			public OrderState State;
			public double LimitPrice;
			public double StopPrice;
			public int Quantity;
			public string Error;
			public string Comment;
		}

		private sealed class FollowerCopy
		{
			public FollowerRuntime Follower;
			public Account Account;
			public Order Order;
			public bool CancelSent;
		}

		private sealed class LeaderLink
		{
			public Order LeaderOrder;
			public double LimitPrice;
			public double StopPrice;
			public int Quantity;
			public bool CancelHandled;
			public DateTime? DoneAt;              // leader order reached a terminal state
			public readonly List<FollowerCopy> Copies = new List<FollowerCopy>();
		}

		private sealed class FollowerRuntime
		{
			public FollowerConfig Config;
			public Account Account;
			public bool Halted;
			public string LastMapText;
			public Dictionary<string, string> RootMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			public readonly Dictionary<string, string> OcoMap = new Dictionary<string, string>();
			public readonly Dictionary<string, Instrument> InstrumentCache = new Dictionary<string, Instrument>();
			public readonly Dictionary<string, DateTime> DriftSince = new Dictionary<string, DateTime>();
			public readonly HashSet<string> TouchedInstruments = new HashSet<string>();
		}

		#endregion

		private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
		private readonly Dictionary<Order, LeaderLink> links = new Dictionary<Order, LeaderLink>(RefComparer<Order>.Instance);
		private readonly HashSet<Order> ignoredLeaderOrders = new HashSet<Order>(RefComparer<Order>.Instance);
		private readonly Dictionary<Order, FollowerCopy> copiesByOrder = new Dictionary<Order, FollowerCopy>(RefComparer<Order>.Instance);
		private readonly List<FollowerRuntime> followers = new List<FollowerRuntime>();
		private readonly HashSet<Account> subscribedFollowerAccounts = new HashSet<Account>(RefComparer<Account>.Instance);
		private readonly Thread worker;

		private CopyTraderSettings settings;
		private Account leader;
		private Timer timer;
		private volatile bool running;
		private DateTime autoFlattenDoneDate = DateTime.MinValue;
		private bool disposed;

		// Telegram alerts: queued, then sent as one combined message at most every AlertBatchSeconds.
		private const int AlertBatchSeconds = 2;
		private const int DisconnectAlertSeconds = 10;   // ignore connection blips shorter than this
		private const int KillCheckSeconds = 5;          // follow-up check after the kill switch
		private readonly List<string> pendingAlerts = new List<string>();
		private DateTime lastAlertSent = DateTime.MinValue;
		private readonly Dictionary<Order, FollowerRuntime> syncOrders = new Dictionary<Order, FollowerRuntime>(RefComparer<Order>.Instance);
		private readonly Dictionary<string, DateTime> disconnectedSince = new Dictionary<string, DateTime>();
		private readonly HashSet<string> disconnectAlerted = new HashSet<string>();

		// Drift alerts: key "account|instrument". Alert once a mismatch lasts DriftAlertSeconds, then again when resolved.
		private readonly Dictionary<string, DateTime> driftFirstSeen = new Dictionary<string, DateTime>();
		private readonly HashSet<string> driftAlerted = new HashSet<string>();
		private Timer killCheckTimer;

		// Trade alerts (entry / SL / TP) follow the LEADER's fills; each message summarises the followers.
		private const double EntryAlertDelaySeconds = 1.5;  // wait for the ATM bracket so SL/TP prices are known
		private const double ExitAlertDelaySeconds = 3.0;   // wait for partial fills and for followers to fill
		private readonly Dictionary<string, LeaderTrade> leaderTrades = new Dictionary<string, LeaderTrade>();
		private readonly List<PendingEntry> pendingEntries = new List<PendingEntry>();
		private readonly List<PendingExit> pendingExits = new List<PendingExit>();

		private sealed class LeaderTrade
		{
			public int Net;          // signed position
			public double AvgPrice;
		}

		private sealed class PendingEntry
		{
			public Instrument Instrument;
			public DateTime At;
			public bool Reversal;
		}

		private sealed class PendingExit
		{
			public Order Order;
			public Instrument Instrument;
			public bool StopType;
			public bool LimitType;
			public int Quantity;
			public double PriceTimesQty;
			public double Points;     // summed over contracts
			public double Dollars;
			public DateTime LastFill;
		}

		public event Action<string> LogMessage;
		public event Action<bool> RunningChanged;
		public event Action<LeaderInfo> LeaderUpdated;

		public bool IsRunning { get { return running; } }

		/// <summary>When copying was last started (null while stopped).</summary>
		public DateTime? RunningSince { get; private set; }

		public CopyTraderEngine()
		{
			worker = new Thread(WorkerLoop) { IsBackground = true, Name = "PropCopyTrader" };
			worker.Start();
		}

		#region Public commands (safe to call from any thread)

		/// <summary>Gives the engine the settings used by Flatten / Kill switch before copying has been started.</summary>
		public void Attach(CopyTraderSettings current) { Enqueue(() => { if (!running) settings = current; }); }

		public void Start(CopyTraderSettings newSettings) { Enqueue(() => StartInternal(newSettings)); }
		public void Stop() { Enqueue(() => StopInternal("Stopped by user")); }
		public void SyncNow() { Enqueue(() => { if (running) SyncAll(true); else Log("Start copying before syncing."); }); }
		public void FlattenFollowers() { Enqueue(() => { foreach (FollowerRuntime rt in ActiveFollowersForFlatten()) FlattenAccount(rt.Account, "manual flatten"); }); }

		/// <summary>Kill switch: stop copying, then flatten the leader and every follower.</summary>
		public void KillSwitch()
		{
			Enqueue(() =>
			{
				List<FollowerRuntime> toFlatten = ActiveFollowersForFlatten();
				Account leaderAccount = leader ?? FindAccount(settings != null ? settings.LeaderAccountName : null);
				StopInternal("KILL SWITCH");

				List<Account> accounts = new List<Account>();
				List<string> lines = new List<string>();
				if (leaderAccount != null)
				{
					accounts.Add(leaderAccount);
					lines.Add("\u2022 Leader " + leaderAccount.Name + ": " + AccountState(leaderAccount));
				}
				foreach (FollowerRuntime rt in toFlatten)
					if (!accounts.Contains(rt.Account))
					{
						accounts.Add(rt.Account);
						lines.Add("\u2022 " + rt.Account.Name + ": " + AccountState(rt.Account));
					}

				foreach (Account acct in accounts)
					FlattenAccount(acct, "kill switch");

				if (settings != null && settings.TelegramEnabled && settings.AlertOnKill)
				{
					QueueAlert(string.Format(
						"\uD83D\uDEA8 Prop Copy Trader: KILL SWITCH used\n\n" +
						"Copying stopped. Flatten sent to {0} account(s). Before flatten:\n{1}\nTime: {2:yyyy-MM-dd HH:mm:ss}\n\n" +
						"A follow-up in ~{3} s will confirm whether everything is flat.",
						accounts.Count, string.Join("\n", lines), DateTime.Now, KillCheckSeconds));
					FlushAlerts(true);

					if (killCheckTimer != null)
						killCheckTimer.Dispose();
					killCheckTimer = new Timer(_ => Enqueue(() => KillFollowUp(accounts)), null, KillCheckSeconds * 1000, Timeout.Infinite);
				}
			});
		}

		#endregion

		#region Worker

		private void Enqueue(Action action)
		{
			if (disposed)
				return;
			try { queue.Add(action); }
			catch (InvalidOperationException) { } // queue completed during shutdown
		}

		private void WorkerLoop()
		{
			foreach (Action action in queue.GetConsumingEnumerable())
			{
				try { action(); }
				catch (Exception ex) { Log("ERROR: " + ex.Message); }
			}
		}

		public void Dispose()
		{
			if (disposed)
				return;
			Enqueue(() => StopInternal(null));
			if (killCheckTimer != null)
				killCheckTimer.Dispose();
			disposed = true;
			queue.CompleteAdding();
		}

		#endregion

		#region Start / stop

		private void StartInternal(CopyTraderSettings newSettings)
		{
			if (running)
				StopInternal(null);

			settings = newSettings;
			leader = FindAccount(settings.LeaderAccountName);
			if (leader == null)
			{
				Log("Leader account '" + settings.LeaderAccountName + "' not found. Connect it first.");
				return;
			}

			followers.Clear();
			links.Clear();
			ignoredLeaderOrders.Clear();
			copiesByOrder.Clear();
			syncOrders.Clear();
			disconnectedSince.Clear();
			disconnectAlerted.Clear();
			driftFirstSeen.Clear();
			driftAlerted.Clear();
			pendingAlerts.Clear();
			pendingEntries.Clear();
			pendingExits.Clear();

			foreach (FollowerConfig cfg in settings.Followers)
			{
				if (string.IsNullOrWhiteSpace(cfg.AccountName))
					continue;
				FollowerRuntime rt = new FollowerRuntime { Config = cfg };
				rt.Account = FindAccount(cfg.AccountName);
				followers.Add(rt);
				cfg.Status = rt.Account == null ? "Account not found" : (cfg.Enabled ? "Ready" : "Disabled");
				SubscribeFollower(rt.Account);
			}

			// Orders already working on the leader are not copied (use Sync to align positions).
			lock (leader.Orders)
				foreach (Order o in leader.Orders)
					if (!IsTerminal(o.OrderState))
						ignoredLeaderOrders.Add(o);

			leaderTrades.Clear();
			lock (leader.Positions)
				foreach (Position p in leader.Positions)
					if (p.MarketPosition != MarketPosition.Flat)
						leaderTrades[p.Instrument.FullName] = new LeaderTrade { Net = Signed(p), AvgPrice = p.AveragePrice };

			leader.OrderUpdate += OnLeaderOrderUpdate;
			leader.ExecutionUpdate += OnLeaderExecution;
			timer = new Timer(_ => Enqueue(OnTick), null, 1000, 1000);
			running = true;
			RunningSince = DateTime.Now;

			int enabledCount = followers.Count(f => f.Config.Enabled && f.Account != null);
			Log(string.Format("Started. Leader {0} -> {1} follower account(s). {2} pre-existing leader order(s) will not be copied.",
				leader.Name, enabledCount, ignoredLeaderOrders.Count));
			RaiseRunning(true);
		}

		private void StopInternal(string reason)
		{
			if (timer != null)
			{
				timer.Dispose();
				timer = null;
			}
			if (leader != null)
			{
				leader.OrderUpdate -= OnLeaderOrderUpdate;
				leader.ExecutionUpdate -= OnLeaderExecution;
			}
			foreach (Account acct in subscribedFollowerAccounts)
				acct.OrderUpdate -= OnFollowerOrderUpdate;
			subscribedFollowerAccounts.Clear();

			bool wasRunning = running;
			running = false;
			RunningSince = null;
			foreach (FollowerRuntime rt in followers)
				rt.Config.Status = rt.Halted ? rt.Config.Status : "Stopped";

			if (wasRunning && reason != null)
				Log("Copying stopped (" + reason + "). Orders already placed on follower accounts were left as they are.");
			ProcessTradeAlerts(true);
			FlushAlerts(true);
			RaiseRunning(false);
		}

		private void SubscribeFollower(Account acct)
		{
			if (acct != null && subscribedFollowerAccounts.Add(acct))
				acct.OrderUpdate += OnFollowerOrderUpdate;
		}

		#endregion

		#region Leader events -> copy / change / cancel

		private void OnLeaderOrderUpdate(object sender, OrderEventArgs e)
		{
			OrderSnapshot snap = new OrderSnapshot
			{
				Order = e.Order,
				State = e.OrderState,
				LimitPrice = e.LimitPrice,
				StopPrice = e.StopPrice,
				Quantity = e.Quantity,
				Error = e.Error.ToString(),
				Comment = e.Comment
			};
			Enqueue(() => ProcessLeaderOrder(snap));
		}

		private void ProcessLeaderOrder(OrderSnapshot snap)
		{
			if (!running)
				return;

			if (snap.State == OrderState.Rejected)
				QueueRejectAlert(leader != null ? leader.Name : settings.LeaderAccountName, "LEADER order (followers get nothing)",
					DescribeOrder(snap.Order, snap.Quantity, snap.LimitPrice, snap.StopPrice), snap.Error, snap.Comment);

			if (ignoredLeaderOrders.Contains(snap.Order))
				return;

			LeaderLink link;
			if (!links.TryGetValue(snap.Order, out link))
			{
				if (!IsCopyTrigger(snap.State))
					return;

				if (IsAfterAutoFlattenTime())
				{
					ignoredLeaderOrders.Add(snap.Order);
					Log("Not copied (after auto-flatten time): " + Describe(snap));
					return;
				}

				link = new LeaderLink
				{
					LeaderOrder = snap.Order,
					LimitPrice = snap.LimitPrice,
					StopPrice = snap.StopPrice,
					Quantity = snap.Quantity
				};
				links[snap.Order] = link;
				Log("Leader " + Describe(snap));

				foreach (FollowerRuntime rt in followers)
					CopyToFollower(link, rt, snap);

				if (IsTerminal(snap.State))
					link.DoneAt = DateTime.Now;
				return;
			}

			if (snap.State == OrderState.CancelPending || snap.State == OrderState.CancelSubmitted
				|| snap.State == OrderState.Cancelled || snap.State == OrderState.Rejected)
			{
				HandleLeaderCancel(link, snap);
				if (IsTerminal(snap.State) && link.DoneAt == null)
					link.DoneAt = DateTime.Now;
				return;
			}

			if (IsTerminal(snap.State))
			{
				if (link.DoneAt == null)
					link.DoneAt = DateTime.Now;
				return;
			}

			bool limitChanged = !SamePrice(snap.LimitPrice, link.LimitPrice);
			bool stopChanged = !SamePrice(snap.StopPrice, link.StopPrice);
			bool qtyChanged = snap.Quantity != link.Quantity;
			if (limitChanged || stopChanged || qtyChanged)
			{
				link.LimitPrice = snap.LimitPrice;
				link.StopPrice = snap.StopPrice;
				link.Quantity = snap.Quantity;
				Log("Leader change " + Describe(snap));
				ChangeCopies(link, limitChanged, stopChanged, qtyChanged);
			}
		}

		private void CopyToFollower(LeaderLink link, FollowerRuntime rt, OrderSnapshot snap)
		{
			FollowerConfig cfg = rt.Config;
			if (!cfg.Enabled || rt.Halted)
				return;

			Account acct = ResolveAccount(rt);
			if (acct == null)
			{
				Log(cfg.AccountName + ": account not found, order not copied.");
				return;
			}
			if (!IsConnected(acct))
			{
				Log(cfg.AccountName + ": not connected, order not copied.");
				cfg.Status = "Disconnected";
				return;
			}

			Order lo = snap.Order;
			Instrument inst = MapInstrument(rt, lo.Instrument);
			if (inst == null)
				return;

			int qty = ScaleQuantity(cfg, snap.Quantity);
			if (cfg.MaxQty > 0 && IsIncreasing(lo.OrderAction, NetPosition(acct, inst)))
				qty = Math.Min(qty, cfg.MaxQty - Math.Abs(NetPosition(acct, inst)));
			if (qty <= 0)
			{
				Log(cfg.AccountName + ": quantity is 0 after ratio/max-qty, order not copied.");
				return;
			}

			string oco = MapOco(rt, lo.Oco);
			string name = "CT " + (lo.Name ?? string.Empty);
			Order fo = acct.CreateOrder(inst, lo.OrderAction, lo.OrderType, OrderEntry.Automated, lo.TimeInForce, qty,
				RoundPrice(inst, snap.LimitPrice), RoundPrice(inst, snap.StopPrice), oco, name, NinjaTrader.Core.Globals.MaxDate, null);

			FollowerCopy copy = new FollowerCopy { Follower = rt, Account = acct, Order = fo };
			link.Copies.Add(copy);
			copiesByOrder[fo] = copy;
			rt.TouchedInstruments.Add(inst.FullName);

			acct.Submit(new[] { fo });
			cfg.Status = "Copying";
		}

		private void ChangeCopies(LeaderLink link, bool limitChanged, bool stopChanged, bool qtyChanged)
		{
			foreach (FollowerCopy copy in link.Copies)
			{
				Order fo = copy.Order;
				if (copy.CancelSent || IsTerminal(fo.OrderState))
					continue;

				bool any = false;
				if (limitChanged && link.LimitPrice > 0)
				{
					fo.LimitPriceChanged = RoundPrice(fo.Instrument, link.LimitPrice);
					any = true;
				}
				if (stopChanged && link.StopPrice > 0)
				{
					fo.StopPriceChanged = RoundPrice(fo.Instrument, link.StopPrice);
					any = true;
				}
				if (qtyChanged)
				{
					int q = ScaleQuantity(copy.Follower.Config, link.Quantity);
					if (copy.Follower.Config.MaxQty > 0)
						q = Math.Min(q, copy.Follower.Config.MaxQty);
					if (q > 0 && q != fo.Quantity)
					{
						fo.QuantityChanged = q;
						any = true;
					}
				}
				if (any)
					copy.Account.Change(new[] { fo });
			}
		}

		private void HandleLeaderCancel(LeaderLink link, OrderSnapshot snap)
		{
			if (link.CancelHandled)
				return;
			link.CancelHandled = true;

			// When a bracket leg is cancelled because its OCO partner FILLED on the leader, do not cancel the
			// follower's leg: the follower's own OCO will do it when its partner fills. Cancelling here could
			// leave a follower in a position with no stop if its target has not filled yet.
			if (snap.State != OrderState.Rejected && !string.IsNullOrEmpty(snap.Order.Oco) && OcoPartnerFilled(snap.Order))
				return;

			Log("Leader " + (snap.State == OrderState.Rejected ? "order rejected" : "cancel") + ": " + Describe(snap));
			foreach (FollowerCopy copy in link.Copies)
				CancelCopy(copy);
		}

		private bool OcoPartnerFilled(Order order)
		{
			lock (leader.Orders)
				foreach (Order o in leader.Orders)
					if (!ReferenceEquals(o, order) && o.Oco == order.Oco
						&& (o.OrderState == OrderState.Filled || o.OrderState == OrderState.PartFilled))
						return true;
			return false;
		}

		private void CancelCopy(FollowerCopy copy)
		{
			if (copy.CancelSent || IsTerminal(copy.Order.OrderState))
				return;
			copy.CancelSent = true;
			copy.Account.Cancel(new[] { copy.Order });
		}

		#endregion

		#region Leader fills -> entry / SL / TP alerts

		private void OnLeaderExecution(object sender, ExecutionEventArgs e)
		{
			Execution ex = e.Execution;
			if (ex == null)
				return;
			Order order = ex.Order;
			Instrument inst = ex.Instrument;
			bool buy = order != null
				? order.OrderAction == OrderAction.Buy || order.OrderAction == OrderAction.BuyToCover
				: e.MarketPosition == MarketPosition.Long;
			int qty = e.Quantity;
			double price = e.Price;
			OrderType type = order != null ? order.OrderType : OrderType.Market;
			string name = order != null ? order.Name ?? string.Empty : string.Empty;
			Enqueue(() => ProcessLeaderFill(order, inst, buy, qty, price, type, name));
		}

		private void ProcessLeaderFill(Order order, Instrument inst, bool buy, int qty, double price, OrderType type, string name)
		{
			if (!running || inst == null || qty <= 0)
				return;

			LeaderTrade t;
			if (!leaderTrades.TryGetValue(inst.FullName, out t))
			{
				t = new LeaderTrade();
				leaderTrades[inst.FullName] = t;
			}

			int signed = buy ? qty : -qty;
			int before = t.Net;

			// Entry or add-on
			if (before == 0 || Math.Sign(before) == Math.Sign(signed))
			{
				t.AvgPrice = (t.AvgPrice * Math.Abs(before) + price * qty) / (Math.Abs(before) + qty);
				t.Net += signed;
				if (before == 0)
					QueueEntryAlert(inst, false);
				return;
			}

			// Exit (full, partial, or reversal)
			int closed = Math.Min(qty, Math.Abs(before));
			double points = (price - t.AvgPrice) * Math.Sign(before);
			bool stopType = type == OrderType.StopMarket || type == OrderType.StopLimit || name.StartsWith("Stop", StringComparison.OrdinalIgnoreCase);
			bool limitType = !stopType && (type == OrderType.Limit || type == OrderType.MIT || name.StartsWith("Target", StringComparison.OrdinalIgnoreCase));

			PendingExit pe = order == null ? null : pendingExits.FirstOrDefault(x => ReferenceEquals(x.Order, order));
			if (pe == null)
			{
				pe = new PendingExit { Order = order, Instrument = inst, StopType = stopType, LimitType = limitType };
				pendingExits.Add(pe);
			}
			pe.Quantity += closed;
			pe.PriceTimesQty += price * closed;
			pe.Points += points * closed;
			pe.Dollars += points * closed * inst.MasterInstrument.PointValue;
			pe.LastFill = DateTime.Now;

			t.Net += signed;
			if (qty > closed)
			{
				t.AvgPrice = price;            // reversed: the rest opened a new position
				QueueEntryAlert(inst, true);
			}
			else if (t.Net == 0)
				t.AvgPrice = 0;
		}

		private void QueueEntryAlert(Instrument inst, bool reversal)
		{
			if (settings.TelegramEnabled && settings.AlertOnEntry)
				pendingEntries.Add(new PendingEntry { Instrument = inst, At = DateTime.Now, Reversal = reversal });
		}

		private void ProcessTradeAlerts(bool force)
		{
			if (settings == null)
				return;

			foreach (PendingExit pe in pendingExits.Where(x => force || (DateTime.Now - x.LastFill).TotalSeconds >= ExitAlertDelaySeconds).ToList())
			{
				pendingExits.Remove(pe);
				if (settings.TelegramEnabled && settings.AlertOnExit)
					QueueAlert(ComposeExitAlert(pe));
			}

			foreach (PendingEntry en in pendingEntries.Where(x => force || (DateTime.Now - x.At).TotalSeconds >= EntryAlertDelaySeconds).ToList())
			{
				pendingEntries.Remove(en);
				string text = ComposeEntryAlert(en);
				if (text != null)
					QueueAlert(text);
			}
		}

		private string ComposeEntryAlert(PendingEntry en)
		{
			LeaderTrade t;
			if (leader == null || !leaderTrades.TryGetValue(en.Instrument.FullName, out t) || t.Net == 0)
				return null; // already out again; the exit alert covers it

			Instrument inst = en.Instrument;
			double pointValue = inst.MasterInstrument.PointValue;
			int dir = Math.Sign(t.Net);
			List<string> stops = new List<string>();
			List<string> targets = new List<string>();

			lock (leader.Orders)
				foreach (Order o in leader.Orders)
				{
					if (IsTerminal(o.OrderState) || o.Instrument == null || o.Instrument.FullName != inst.FullName)
						continue;
					bool buy = o.OrderAction == OrderAction.Buy || o.OrderAction == OrderAction.BuyToCover;
					if ((buy ? 1 : -1) == dir)
						continue; // same side as the position: not an exit order
					int remaining = o.Quantity - o.Filled;
					if (o.OrderType == OrderType.StopMarket || o.OrderType == OrderType.StopLimit)
						stops.Add(Level(o.StopPrice, t.AvgPrice, dir, remaining, pointValue));
					else if (o.OrderType == OrderType.Limit || o.OrderType == OrderType.MIT)
						targets.Add(Level(o.LimitPrice > 0 ? o.LimitPrice : o.StopPrice, t.AvgPrice, dir, remaining, pointValue));
				}

			return string.Format(
				"{0} {1}: {2} {3} {4} @ {5}\n\n" +
				"SL: {6}\nTP: {7}\nLeader: {8}\n{9}\nTime: {10:yyyy-MM-dd HH:mm:ss}",
				dir > 0 ? "\uD83D\uDFE2" : "\uD83D\uDD34",
				en.Reversal ? "REVERSAL ENTRY" : "ENTRY",
				dir > 0 ? "LONG" : "SHORT", Math.Abs(t.Net), inst.FullName, Price(t.AvgPrice),
				stops.Count > 0 ? string.Join(" | ", stops) : "\u26A0\uFE0F none",
				targets.Count > 0 ? string.Join(" | ", targets) : "none",
				leader.Name, FollowerSummary(inst, t.Net), DateTime.Now);
		}

		private string ComposeExitAlert(PendingExit pe)
		{
			string icon, title;
			if (pe.StopType && pe.Dollars < 0) { icon = "\uD83D\uDED1"; title = "STOP LOSS hit"; }
			else if (pe.StopType) { icon = "\uD83D\uDFE1"; title = "STOP hit in profit / breakeven"; }
			else if (pe.LimitType && pe.Dollars >= 0) { icon = "\uD83C\uDFAF"; title = "TAKE PROFIT hit"; }
			else { icon = "\u26AA"; title = "EXIT"; }

			LeaderTrade t;
			int net = leaderTrades.TryGetValue(pe.Instrument.FullName, out t) ? t.Net : 0;
			string left = net == 0 ? "flat" : (net > 0 ? "still LONG " : "still SHORT ") + Math.Abs(net);

			return string.Format(
				"{0} {1}: {2}\n\n" +
				"Closed {3} @ {4}{5}\nResult: {6} pts, {7} (leader, before commissions)\nLeader now: {8}\n{9}\nTime: {10:yyyy-MM-dd HH:mm:ss}",
				icon, title, pe.Instrument.FullName,
				pe.Quantity, Price(pe.PriceTimesQty / pe.Quantity), pe.Quantity > 1 ? " (avg)" : string.Empty,
				(pe.Points / pe.Quantity).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture), Money(pe.Dollars),
				left, FollowerSummary(pe.Instrument, net), DateTime.Now);
		}

		/// <summary>"Followers matching leader: 9/10" plus the ones that are not.</summary>
		private string FollowerSummary(Instrument leaderInstrument, int leaderNet)
		{
			int total = 0, matching = 0;
			List<string> off = new List<string>();
			foreach (FollowerRuntime rt in followers)
			{
				if (!rt.Config.Enabled || rt.Halted || rt.Account == null)
					continue;
				total++;
				Instrument fi = MapInstrument(rt, leaderInstrument);
				if (fi == null)
					continue;
				int want = (int)Math.Round(leaderNet * rt.Config.Ratio, MidpointRounding.AwayFromZero);
				if (rt.Config.MaxQty > 0)
					want = Math.Max(-rt.Config.MaxQty, Math.Min(rt.Config.MaxQty, want));
				int have = NetPosition(rt.Account, fi);
				if (have == want)
					matching++;
				else
					off.Add(string.Format("{0} (have {1}, want {2})", rt.Config.AccountName, have, want));
			}
			string text = "Followers matching leader: " + matching + "/" + total;
			if (off.Count > 0)
				text += "\n\u26A0\uFE0F Not matching: " + string.Join(", ", off);
			return text;
		}

		private static string Level(double level, double avg, int dir, int qty, double pointValue)
		{
			double points = (level - avg) * dir;
			return string.Format("{0} ({1} pts, {2})", Price(level),
				points.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture), Money(points * qty * pointValue));
		}

		private static string Price(double p)
		{
			return p.ToString("0.00######", CultureInfo.InvariantCulture);
		}

		private static string Money(double d)
		{
			return (d < 0 ? "-" : "+") + Math.Abs(d).ToString("C0", CultureInfo.GetCultureInfo("en-US"));
		}

		#endregion

		#region Follower events

		private void OnFollowerOrderUpdate(object sender, OrderEventArgs e)
		{
			if (e.OrderState != OrderState.Rejected)
				return;
			Order order = e.Order;
			string error = e.Error.ToString();
			string comment = e.Comment;
			string description = DescribeOrder(order, e.Quantity, e.LimitPrice, e.StopPrice);
			Enqueue(() =>
			{
				FollowerCopy copy;
				FollowerRuntime syncOwner;
				if (copiesByOrder.TryGetValue(order, out copy))
				{
					copy.Follower.Config.Status = "Order rejected";
					Log(copy.Follower.Config.AccountName + ": copied order REJECTED (" + error + ") " + comment);
					QueueRejectAlert(copy.Follower.Config.AccountName, "copy of a leader order", description, error, comment);
				}
				else if (syncOrders.TryGetValue(order, out syncOwner))
				{
					syncOwner.Config.Status = "Sync order rejected";
					Log(syncOwner.Config.AccountName + ": sync order REJECTED (" + error + ") " + comment);
					QueueRejectAlert(syncOwner.Config.AccountName, "position sync (market)", description, error, comment);
				}
			});
		}

		#endregion

		#region Timer: risk rules, auto-flatten, drift, UI stats

		private void OnTick()
		{
			if (!running)
				return;

			CheckAutoFlatten();
			CheckConnections();

			foreach (FollowerRuntime rt in followers)
			{
				Account acct = ResolveAccount(rt);
				if (acct == null)
				{
					rt.Config.Status = "Account not found";
					continue;
				}
				SubscribeFollower(acct);

				double realized = acct.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
				double unrealized = acct.Get(AccountItem.UnrealizedProfitLoss, Currency.UsDollar);
				double dayPnl = realized + unrealized;
				double equity = acct.Get(AccountItem.NetLiquidation, Currency.UsDollar);
				if (equity == 0)
					equity = acct.Get(AccountItem.CashValue, Currency.UsDollar) + unrealized;

				rt.Config.DayPnl = dayPnl;
				rt.Config.HasPnl = true;
				rt.Config.PnlText = Money(dayPnl);
				rt.Config.PositionText = PositionSummary(acct);

				if (!rt.Halted && rt.Config.Enabled)
				{
					FollowerConfig c = rt.Config;
					if (c.DailyLossLimit > 0 && dayPnl <= -c.DailyLossLimit)
						Halt(rt, "daily loss limit hit (" + rt.Config.PnlText + ")");
					else if (c.DailyProfitTarget > 0 && dayPnl >= c.DailyProfitTarget)
						Halt(rt, "daily profit target hit (" + rt.Config.PnlText + ")");
					else if (c.EquityFloor > 0 && equity > 0 && equity <= c.EquityFloor)
						Halt(rt, "equity " + equity.ToString("N0") + " at/below floor " + c.EquityFloor.ToString("N0"));
					else if (!IsConnected(acct))
						c.Status = "Disconnected";
					else
						c.Status = "Active"; // SyncAll below overwrites this with DRIFT details when positions differ
				}
				else if (!rt.Halted && !rt.Config.Enabled)
					rt.Config.Status = "Disabled";
			}

			SyncAll(false);
			PruneLinks();
			ProcessTradeAlerts(false);
			FlushAlerts(false);

			if (leader != null)
			{
				Account current = FindAccount(leader.Name) ?? leader;
				double leaderPnl = current.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar)
					+ current.Get(AccountItem.UnrealizedProfitLoss, Currency.UsDollar);
				RaiseLeaderUpdated(new LeaderInfo
				{
					Name = current.Name,
					Position = PositionSummary(current),
					DayPnl = leaderPnl,
					DayPnlText = Money(leaderPnl),
					Connected = IsConnected(current)
				});
			}
		}

		private void Halt(FollowerRuntime rt, string reason)
		{
			rt.Halted = true;
			rt.Config.Enabled = false;
			rt.Config.Status = "HALTED: " + reason;
			Log(rt.Config.AccountName + " HALTED: " + reason + ". Flattening.");
			string positionBefore = rt.Account != null ? PositionSummary(rt.Account) : "unknown";
			FlattenAccount(rt.Account, reason);
			SendHaltAlert(rt, reason, positionBefore);
		}

		private void SendHaltAlert(FollowerRuntime rt, string reason, string positionBefore)
		{
			if (settings == null || !settings.TelegramEnabled || !settings.AlertOnHalt)
				return;

			QueueAlert(string.Format(
				"\u26D4 Prop Copy Trader: account HALTED\n\n" +
				"Account: {0}\nReason: {1}\nPosition before flatten: {2}\nDay P&L: {3}\nLeader: {4}\nTime: {5:yyyy-MM-dd HH:mm:ss}\n\n" +
				"The account was flattened and copying to it is off. Re-enable it in the Copy Trader window when you are ready.",
				rt.Config.AccountName, reason, positionBefore, rt.Config.PnlText,
				leader != null ? leader.Name : settings.LeaderAccountName, DateTime.Now));
		}

		private void QueueRejectAlert(string account, string kind, string order, string error, string comment)
		{
			if (settings == null || !settings.TelegramEnabled || !settings.AlertOnReject)
				return;

			QueueAlert(string.Format(
				"\u26A0\uFE0F Prop Copy Trader: order REJECTED\n\n" +
				"Account: {0}\nOrder: {1}\nType: {2}\n{3}Broker message: {4}\nTime: {5:yyyy-MM-dd HH:mm:ss}\n\n" +
				"This account may now be out of step with the leader. Check its Status column for DRIFT.",
				account, order, kind, string.IsNullOrEmpty(error) || error == "NoError" ? string.Empty : "Error: " + error + "\n",
				string.IsNullOrWhiteSpace(comment) ? "(none)" : comment.Trim(), DateTime.Now));
		}

		/// <summary>
		/// Tracks the leader and every enabled follower. Alerts once an account has been disconnected (or missing)
		/// for DisconnectAlertSeconds, and again when it comes back. Accounts sharing one connection are grouped.
		/// </summary>
		private void CheckConnections()
		{
			List<string> down = new List<string>();
			List<string> up = new List<string>();
			bool leaderDown = false;

			TrackConnection("Leader", settings.LeaderAccountName, down, up, ref leaderDown);
			bool ignored = false;
			foreach (FollowerRuntime rt in followers)
				if (rt.Config.Enabled && !rt.Halted)
					TrackConnection("Follower", rt.Config.AccountName, down, up, ref ignored);

			if (settings == null || !settings.TelegramEnabled || !settings.AlertOnDisconnect)
				return;

			if (down.Count > 0)
				QueueAlert("\uD83D\uDD0C Prop Copy Trader: DISCONNECTED\n\n" + string.Join("\n", down) +
					string.Format("\nTime: {0:yyyy-MM-dd HH:mm:ss}\n\n", DateTime.Now) +
					(leaderDown ? "Leader is down: NOTHING is being copied until it reconnects.\n" : string.Empty) +
					"Orders are not copied to disconnected followers. Stops already at the broker keep working.");

			if (up.Count > 0)
				QueueAlert("\u2705 Prop Copy Trader: RECONNECTED\n\n" + string.Join("\n", up) +
					string.Format("\nTime: {0:yyyy-MM-dd HH:mm:ss}\n\n", DateTime.Now) +
					"Orders placed while it was down were not copied. Check positions (Sync positions now, or Auto-sync).");
		}

		private void TrackConnection(string role, string accountName, List<string> down, List<string> up, ref bool isDownAlert)
		{
			if (string.IsNullOrWhiteSpace(accountName))
				return;

			Account acct = FindAccount(accountName);
			bool connected = acct != null && IsConnected(acct);
			DateTime since;

			if (!connected)
			{
				if (!disconnectedSince.TryGetValue(accountName, out since))
				{
					disconnectedSince[accountName] = DateTime.Now;
					Log(role + " " + accountName + (acct == null ? " not found (connection closed?)" : " disconnected") + ".");
				}
				else if (!disconnectAlerted.Contains(accountName) && (DateTime.Now - since).TotalSeconds >= DisconnectAlertSeconds)
				{
					disconnectAlerted.Add(accountName);
					down.Add("\u2022 " + role + " " + accountName + (acct == null ? " (account not available)" : " (" + ConnectionText(acct) + ")"));
					if (role == "Leader")
						isDownAlert = true;
				}
				return;
			}

			if (disconnectedSince.TryGetValue(accountName, out since))
			{
				disconnectedSince.Remove(accountName);
				Log(role + " " + accountName + " connected.");
				if (disconnectAlerted.Remove(accountName))
					up.Add(string.Format("\u2022 {0} {1} (down {2:0} s)", role, accountName, (DateTime.Now - since).TotalSeconds));
			}
		}

		private static string ConnectionText(Account acct)
		{
			return acct.Connection == null ? "no connection" : acct.Connection.Status.ToString();
		}

		private void QueueAlert(string text)
		{
			if (settings == null || !settings.TelegramEnabled)
				return;
			pendingAlerts.Add(text);
		}

		/// <summary>Sends queued alerts as one message, at most once every AlertBatchSeconds (Telegram rate limits).</summary>
		private void FlushAlerts(bool force)
		{
			if (pendingAlerts.Count == 0 || settings == null)
				return;
			if (!force && (DateTime.Now - lastAlertSent).TotalSeconds < AlertBatchSeconds)
				return;

			int count = pendingAlerts.Count;
			string text = string.Join("\n\n\u2015\u2015\u2015\n\n", pendingAlerts);
			if (text.Length > 4000) // Telegram limit is 4096 characters
				text = text.Substring(0, 3900) + "\n\n\u2026 more alerts in the NinjaTrader Copy Trader log.";
			pendingAlerts.Clear();
			lastAlertSent = DateTime.Now;

			TelegramNotifier.Send(settings.TelegramBotToken, settings.TelegramChatId, text, error =>
				Enqueue(() => Log(error == null
					? "Telegram: " + count + " alert(s) sent."
					: "Telegram alert FAILED: " + error)));
		}

		private void CheckAutoFlatten()
		{
			if (!settings.AutoFlattenEnabled || !IsAfterAutoFlattenTime() || autoFlattenDoneDate == DateTime.Today)
				return;
			autoFlattenDoneDate = DateTime.Today;
			Log("Auto-flatten time " + settings.AutoFlattenTime + " reached: flattening followers" +
				(settings.AutoFlattenLeader ? " and leader" : string.Empty) + ". New leader orders will not be copied until tomorrow.");
			foreach (FollowerRuntime rt in ActiveFollowersForFlatten())
				FlattenAccount(rt.Account, "auto-flatten");
			if (settings.AutoFlattenLeader && leader != null)
				FlattenAccount(leader, "auto-flatten");
		}

		private bool IsAfterAutoFlattenTime()
		{
			TimeSpan t;
			return settings != null && settings.AutoFlattenEnabled && settings.TryGetAutoFlattenTime(out t)
				&& DateTime.Now.TimeOfDay >= t;
		}

		/// <summary>
		/// Compares each follower's net position with leader x ratio. Cancels orphaned copies (leader order finished,
		/// follower copy still working while positions match). With auto-sync on (or force), corrects drift with market orders.
		/// </summary>
		private void SyncAll(bool force)
		{
			if (leader == null)
				return;

			List<string> driftLines = new List<string>();
			List<string> resolvedLines = new List<string>();
			List<string> syncLines = new List<string>();
			HashSet<string> driftingNow = new HashSet<string>();

			Dictionary<string, KeyValuePair<Instrument, int>> leaderPositions = new Dictionary<string, KeyValuePair<Instrument, int>>();
			lock (leader.Positions)
				foreach (Position p in leader.Positions)
					leaderPositions[p.Instrument.FullName] = new KeyValuePair<Instrument, int>(p.Instrument, Signed(p));

			foreach (FollowerRuntime rt in followers)
			{
				if (!rt.Config.Enabled || rt.Halted || rt.Account == null || !IsConnected(rt.Account))
					continue;

				// expected follower positions keyed by follower instrument
				Dictionary<string, KeyValuePair<Instrument, int>> expected = new Dictionary<string, KeyValuePair<Instrument, int>>();
				foreach (KeyValuePair<Instrument, int> lp in leaderPositions.Values)
				{
					Instrument fi = MapInstrument(rt, lp.Key);
					if (fi == null)
						continue;
					int target = (int)Math.Round(lp.Value * rt.Config.Ratio, MidpointRounding.AwayFromZero);
					if (rt.Config.MaxQty > 0)
						target = Math.Max(-rt.Config.MaxQty, Math.Min(rt.Config.MaxQty, target));
					expected[fi.FullName] = new KeyValuePair<Instrument, int>(fi, target);
					rt.TouchedInstruments.Add(fi.FullName);
				}

				foreach (string fullName in rt.TouchedInstruments.ToList())
				{
					KeyValuePair<Instrument, int> exp;
					Instrument inst;
					int want;
					if (expected.TryGetValue(fullName, out exp)) { inst = exp.Key; want = exp.Value; }
					else { inst = Instrument.GetInstrument(fullName); want = 0; }
					if (inst == null)
						continue;

					int have = NetPosition(rt.Account, inst);
					TrackDrift(rt, inst, have, want, driftingNow, driftLines, resolvedLines);
					List<FollowerCopy> orphans = CopiesWithFinishedLeader(rt, fullName, force ? 0 : settings.SyncGraceSeconds);

					if (have == want)
					{
						rt.DriftSince.Remove(fullName);
						foreach (FollowerCopy c in orphans)
						{
							Log(rt.Config.AccountName + ": cancelling leftover copied order " + c.Order.Name + " (leader order finished).");
							CancelCopy(c);
						}
						continue;
					}

					DateTime since;
					if (!rt.DriftSince.TryGetValue(fullName, out since))
					{
						since = DateTime.Now;
						rt.DriftSince[fullName] = since;
					}
					bool graceOver = (DateTime.Now - since).TotalSeconds >= settings.SyncGraceSeconds;
					rt.Config.Status = string.Format("DRIFT {0}: have {1}, want {2}", inst.MasterInstrument.Name, have, want);

					if (!(force || (settings.AutoSync && graceOver)))
						continue;
					if (!force && LeaderHasPendingOrders(inst, rt))
						continue; // leader is mid-change; check again next tick

					foreach (FollowerCopy c in orphans)
						CancelCopy(c);

					int diff = want - have;
					OrderAction action = diff > 0 ? (have < 0 ? OrderAction.BuyToCover : OrderAction.Buy)
					                              : (have > 0 ? OrderAction.Sell : OrderAction.SellShort);
					// Never cross zero in one order with BuyToCover/Sell; split into close + open when reversing.
					int closeQty = 0;
					if (have != 0 && Math.Sign(want) != Math.Sign(have) && want != 0)
						closeQty = Math.Abs(have);

					Log(string.Format("{0}: SYNC {1} have {2} want {3} -> market {4} {5}", rt.Config.AccountName,
						inst.FullName, have, want, diff > 0 ? "BUY" : "SELL", Math.Abs(diff)));
					syncLines.Add(string.Format("\u2022 {0}: {1} have {2}, want {3} \u2192 market {4} {5}", rt.Config.AccountName,
						inst.FullName, have, want, diff > 0 ? "BUY" : "SELL", Math.Abs(diff)));

					List<Order> orders = new List<Order>();
					if (closeQty > 0)
					{
						orders.Add(rt.Account.CreateOrder(inst, action, OrderType.Market, OrderEntry.Automated, TimeInForce.Day, closeQty, 0, 0,
							string.Empty, "CT Sync", NinjaTrader.Core.Globals.MaxDate, null));
						OrderAction open = diff > 0 ? OrderAction.Buy : OrderAction.SellShort;
						orders.Add(rt.Account.CreateOrder(inst, open, OrderType.Market, OrderEntry.Automated, TimeInForce.Day, Math.Abs(want), 0, 0,
							string.Empty, "CT Sync", NinjaTrader.Core.Globals.MaxDate, null));
					}
					else
						orders.Add(rt.Account.CreateOrder(inst, action, OrderType.Market, OrderEntry.Automated, TimeInForce.Day, Math.Abs(diff), 0, 0,
							string.Empty, "CT Sync", NinjaTrader.Core.Globals.MaxDate, null));

					foreach (Order so in orders)
						syncOrders[so] = rt;
					rt.Account.Submit(orders);
					rt.DriftSince.Remove(fullName);
				}
			}

			foreach (string key in driftFirstSeen.Keys.Where(k => !driftingNow.Contains(k)).ToList())
				driftFirstSeen.Remove(key);
			QueueDriftAlerts(driftLines, resolvedLines, syncLines, force);
		}

		private int DriftAlertSeconds
		{
			get { return Math.Max(15, (settings != null ? settings.SyncGraceSeconds : 5) + 10); }
		}

		private void TrackDrift(FollowerRuntime rt, Instrument inst, int have, int want,
			HashSet<string> driftingNow, List<string> driftLines, List<string> resolvedLines)
		{
			string key = rt.Config.AccountName + "|" + inst.FullName;
			if (have == want)
			{
				driftFirstSeen.Remove(key);
				if (driftAlerted.Remove(key))
					resolvedLines.Add(string.Format("\u2022 {0}: {1} back in line ({2})", rt.Config.AccountName, inst.FullName,
						want == 0 ? "flat" : (want > 0 ? "+" : string.Empty) + want));
				return;
			}

			driftingNow.Add(key);
			DateTime first;
			if (!driftFirstSeen.TryGetValue(key, out first))
				driftFirstSeen[key] = DateTime.Now;
			else if (!driftAlerted.Contains(key) && (DateTime.Now - first).TotalSeconds >= DriftAlertSeconds)
			{
				driftAlerted.Add(key);
				driftLines.Add(string.Format("\u2022 {0}: {1} have {2}, want {3} (for {4:0} s)", rt.Config.AccountName, inst.FullName,
					have, want, (DateTime.Now - first).TotalSeconds));
			}
		}

		private void QueueDriftAlerts(List<string> driftLines, List<string> resolvedLines, List<string> syncLines, bool manual)
		{
			if (settings == null || !settings.TelegramEnabled || !settings.AlertOnDrift)
				return;

			if (driftLines.Count > 0)
				QueueAlert("\u26A0\uFE0F Prop Copy Trader: DRIFT (follower position differs from leader \u00D7 ratio)\n\n" +
					string.Join("\n", driftLines) + string.Format("\nTime: {0:yyyy-MM-dd HH:mm:ss}\n\n", DateTime.Now) +
					(settings.AutoSync
						? "Auto-sync is ON but has not fixed it yet (leader orders pending, sync rejected, or a halted/disconnected account). Check NinjaTrader."
						: "Auto-sync is OFF. Fix it with \"Sync positions now\" or by hand. Working stops on the follower stay as they are."));

			if (syncLines.Count > 0)
				QueueAlert("\uD83D\uDD27 Prop Copy Trader: " + (manual ? "MANUAL SYNC" : "AUTO-SYNC") + " market orders sent\n\n" +
					string.Join("\n", syncLines) + string.Format("\nTime: {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now));

			if (resolvedLines.Count > 0)
				QueueAlert("\u2705 Prop Copy Trader: DRIFT resolved\n\n" + string.Join("\n", resolvedLines) +
					string.Format("\nTime: {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now));
		}

		private void KillFollowUp(List<Account> accounts)
		{
			List<string> open = new List<string>();
			foreach (Account acct in accounts)
				if (PositionSummary(acct) != "Flat" || WorkingOrderCount(acct) > 0)
					open.Add("\u2022 " + acct.Name + ": " + AccountState(acct));

			if (open.Count == 0)
			{
				Log("Kill switch check: all accounts flat, no working orders.");
				QueueAlert(string.Format("\u2705 KILL SWITCH check: all {0} account(s) are flat with no working orders.", accounts.Count));
			}
			else
			{
				Log("Kill switch check: still open on " + open.Count + " account(s)!");
				QueueAlert(string.Format("\uD83D\uDEA8 KILL SWITCH check: still OPEN after {0} s\n\n{1}\n\nCheck these accounts in NinjaTrader NOW.",
					KillCheckSeconds, string.Join("\n", open)));
			}
			FlushAlerts(true);
		}

		private static int WorkingOrderCount(Account acct)
		{
			int n = 0;
			lock (acct.Orders)
				foreach (Order o in acct.Orders)
					if (!IsTerminal(o.OrderState))
						n++;
			return n;
		}

		private static string AccountState(Account acct)
		{
			int working = WorkingOrderCount(acct);
			return PositionSummary(acct) + (working > 0 ? ", " + working + " working order" + (working == 1 ? string.Empty : "s") : string.Empty);
		}

		private List<FollowerCopy> CopiesWithFinishedLeader(FollowerRuntime rt, string instrumentFullName, int minAgeSeconds)
		{
			List<FollowerCopy> result = new List<FollowerCopy>();
			foreach (LeaderLink link in links.Values)
			{
				if (link.DoneAt == null || (DateTime.Now - link.DoneAt.Value).TotalSeconds < minAgeSeconds)
					continue;
				foreach (FollowerCopy c in link.Copies)
					if (ReferenceEquals(c.Follower, rt) && !c.CancelSent && !IsTerminal(c.Order.OrderState)
						&& c.Order.Instrument.FullName == instrumentFullName)
						result.Add(c);
			}
			return result;
		}

		private bool LeaderHasPendingOrders(Instrument followerInstrument, FollowerRuntime rt)
		{
			lock (leader.Orders)
				foreach (Order o in leader.Orders)
				{
					OrderState s = o.OrderState;
					bool inFlight = s == OrderState.Initialized || s == OrderState.Submitted || s == OrderState.ChangePending
						|| s == OrderState.ChangeSubmitted || s == OrderState.CancelPending || s == OrderState.CancelSubmitted
						|| (s == OrderState.Working && o.OrderType == OrderType.Market);
					if (inFlight)
					{
						Instrument mapped = MapInstrument(rt, o.Instrument);
						if (mapped != null && mapped.FullName == followerInstrument.FullName)
							return true;
					}
				}
			return false;
		}

		private void PruneLinks()
		{
			List<Order> remove = new List<Order>();
			foreach (KeyValuePair<Order, LeaderLink> kv in links)
				if (kv.Value.DoneAt != null && (DateTime.Now - kv.Value.DoneAt.Value).TotalMinutes > 30
					&& kv.Value.Copies.All(c => IsTerminal(c.Order.OrderState)))
					remove.Add(kv.Key);
			foreach (Order o in remove)
			{
				foreach (FollowerCopy c in links[o].Copies)
					copiesByOrder.Remove(c.Order);
				links.Remove(o);
			}
			foreach (Order so in syncOrders.Keys.Where(so => IsTerminal(so.OrderState)).ToList())
				syncOrders.Remove(so);
		}

		#endregion

		#region Helpers

		private List<FollowerRuntime> ActiveFollowersForFlatten()
		{
			List<FollowerRuntime> list = new List<FollowerRuntime>();
			IEnumerable<FollowerRuntime> source = running || settings == null
				? followers
				: settings.Followers.Where(f => !string.IsNullOrWhiteSpace(f.AccountName)).Select(f => new FollowerRuntime { Config = f }).ToList();
			foreach (FollowerRuntime rt in source)
			{
				if (rt.Account == null)
					rt.Account = FindAccount(rt.Config.AccountName);
				if (rt.Account != null)
					list.Add(rt);
			}
			return list;
		}

		private void FlattenAccount(Account acct, string reason)
		{
			if (acct == null)
				return;
			HashSet<Instrument> instruments = new HashSet<Instrument>();
			lock (acct.Positions)
				foreach (Position p in acct.Positions)
					if (p.MarketPosition != MarketPosition.Flat)
						instruments.Add(p.Instrument);
			lock (acct.Orders)
				foreach (Order o in acct.Orders)
					if (!IsTerminal(o.OrderState))
						instruments.Add(o.Instrument);
			if (instruments.Count == 0)
				return;
			Log("Flatten " + acct.Name + " (" + reason + "): " + string.Join(", ", instruments.Select(i => i.FullName)));
			acct.Flatten(instruments.ToList());
		}

		private Account ResolveAccount(FollowerRuntime rt)
		{
			if (rt.Account == null || rt.Account.Name != rt.Config.AccountName)
				rt.Account = FindAccount(rt.Config.AccountName);
			return rt.Account;
		}

		public static Account FindAccount(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
				return null;
			lock (Account.All)
				return Account.All.FirstOrDefault(a => a.Name == name);
		}

		private static bool IsConnected(Account acct)
		{
			return acct.Connection == null || acct.Connection.Status == ConnectionStatus.Connected;
		}

		private Instrument MapInstrument(FollowerRuntime rt, Instrument leaderInstrument)
		{
			if (rt.LastMapText != rt.Config.SymbolMap)
			{
				rt.RootMap = CopyMath.ParseSymbolMap(rt.Config.SymbolMap);
				rt.InstrumentCache.Clear();
				rt.LastMapText = rt.Config.SymbolMap;
			}

			Instrument cached;
			if (rt.InstrumentCache.TryGetValue(leaderInstrument.FullName, out cached))
				return cached;

			string root = leaderInstrument.MasterInstrument.Name;
			string mappedRoot;
			Instrument result = leaderInstrument;
			if (rt.RootMap.TryGetValue(root, out mappedRoot))
			{
				string fullName = CopyMath.ReplaceRoot(leaderInstrument.FullName, root, mappedRoot);
				result = Instrument.GetInstrument(fullName);
				if (result == null)
				{
					Log(rt.Config.AccountName + ": symbol map " + root + "=" + mappedRoot + " -> '" + fullName + "' not found in the instrument database.");
					return null;
				}
			}
			rt.InstrumentCache[leaderInstrument.FullName] = result;
			return result;
		}

		private static string MapOco(FollowerRuntime rt, string leaderOco)
		{
			if (string.IsNullOrEmpty(leaderOco))
				return string.Empty;
			string oco;
			if (!rt.OcoMap.TryGetValue(leaderOco, out oco))
			{
				// OCO ids must be unique and never reused, so every follower gets its own id per leader group.
				oco = "CT" + Guid.NewGuid().ToString("N").Substring(0, 16);
				rt.OcoMap[leaderOco] = oco;
			}
			return oco;
		}

		private static int ScaleQuantity(FollowerConfig cfg, int leaderQty)
		{
			int qty = CopyMath.Scale(leaderQty, cfg.Ratio);
			if (cfg.MaxQty > 0)
				qty = Math.Min(qty, cfg.MaxQty);
			return qty;
		}

		private static double RoundPrice(Instrument inst, double price)
		{
			return price > 0 ? inst.MasterInstrument.RoundToTickSize(price) : 0;
		}

		private static int Signed(Position p)
		{
			return p.MarketPosition == MarketPosition.Long ? p.Quantity
				: p.MarketPosition == MarketPosition.Short ? -p.Quantity : 0;
		}

		private static int NetPosition(Account acct, Instrument inst)
		{
			lock (acct.Positions)
				foreach (Position p in acct.Positions)
					if (p.Instrument.FullName == inst.FullName)
						return Signed(p);
			return 0;
		}

		private static string PositionSummary(Account acct)
		{
			List<string> parts = new List<string>();
			lock (acct.Positions)
				foreach (Position p in acct.Positions)
				{
					int n = Signed(p);
					if (n != 0)
						parts.Add(p.Instrument.MasterInstrument.Name + " " + (n > 0 ? "+" : string.Empty) + n);
				}
			return parts.Count == 0 ? "Flat" : string.Join(", ", parts);
		}

		private static bool IsIncreasing(OrderAction action, int position)
		{
			bool buy = action == OrderAction.Buy || action == OrderAction.BuyToCover;
			return position == 0 || (buy && position > 0) || (!buy && position < 0);
		}

		private static bool IsCopyTrigger(OrderState s)
		{
			return s == OrderState.Submitted || s == OrderState.Accepted || s == OrderState.Working
				|| s == OrderState.TriggerPending || s == OrderState.PartFilled || s == OrderState.Filled;
		}

		private static bool IsTerminal(OrderState s)
		{
			return s == OrderState.Filled || s == OrderState.Cancelled || s == OrderState.Rejected || s == OrderState.Unknown;
		}

		private static bool SamePrice(double a, double b) { return Math.Abs(a - b) < 1e-9; }

		private static string DescribeOrder(Order o, int quantity, double limit, double stop)
		{
			string price = limit > 0 && stop > 0 ? " stop " + stop + " limit " + limit
				: limit > 0 ? " @ " + limit : stop > 0 ? " stop " + stop : string.Empty;
			return string.Format("{0} {1} {2} {3}{4} [{5}]", o.OrderAction, quantity,
				o.Instrument != null ? o.Instrument.FullName : "?", o.OrderType, price, o.Name);
		}

		private static string Describe(OrderSnapshot s)
		{
			Order o = s.Order;
			string price = s.LimitPrice > 0 && s.StopPrice > 0 ? " stop " + s.StopPrice + " limit " + s.LimitPrice
				: s.LimitPrice > 0 ? " @ " + s.LimitPrice : s.StopPrice > 0 ? " stop " + s.StopPrice : string.Empty;
			return string.Format("{0} {1} {2} {3}{4} [{5}] {6}", o.OrderAction, s.Quantity, o.Instrument.FullName, o.OrderType,
				price, o.Name, s.State);
		}

		private void Log(string message)
		{
			string line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
			Action<string> handler = LogMessage;
			if (handler != null)
				handler(line);
			try
			{
				string dir = Path.Combine(CopyTraderSettings.Folder, "logs");
				Directory.CreateDirectory(dir);
				File.AppendAllText(Path.Combine(dir, DateTime.Now.ToString("yyyy-MM-dd") + ".log"), line + Environment.NewLine);
			}
			catch (Exception) { }
		}

		private void RaiseRunning(bool value)
		{
			Action<bool> handler = RunningChanged;
			if (handler != null)
				handler(value);
		}

		private void RaiseLeaderUpdated(LeaderInfo info)
		{
			Action<LeaderInfo> handler = LeaderUpdated;
			if (handler != null)
				handler(info);
		}

		#endregion
	}

	/// <summary>Leader snapshot for the dashboard, raised once a second while copying.</summary>
	public sealed class LeaderInfo
	{
		public string Name;
		public string Position;
		public double DayPnl;
		public string DayPnlText;
		public bool Connected;
	}

	/// <summary>Pure helpers, kept free of NinjaTrader types so they can be unit tested.</summary>
	public static class CopyMath
	{
		/// <summary>leaderQty x ratio, rounded half away from zero. Returns 0 for ratio &lt;= 0.</summary>
		public static int Scale(int leaderQty, double ratio)
		{
			if (ratio <= 0 || leaderQty <= 0)
				return 0;
			return (int)Math.Round(leaderQty * ratio, MidpointRounding.AwayFromZero);
		}

		/// <summary>Parses "NQ=MNQ; ES=MES, YM=MYM" into a root-symbol map.</summary>
		public static Dictionary<string, string> ParseSymbolMap(string text)
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (string.IsNullOrWhiteSpace(text))
				return map;
			foreach (string pair in text.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string[] parts = pair.Split(new[] { '=', '>' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length != 2)
					continue;
				string from = parts[0].Trim().TrimEnd('-').Trim().ToUpperInvariant();
				string to = parts[1].Trim().ToUpperInvariant();
				if (from.Length > 0 && to.Length > 0)
					map[from] = to;
			}
			return map;
		}

		/// <summary>"NQ 03-27" with NQ->MNQ gives "MNQ 03-27".</summary>
		public static string ReplaceRoot(string fullName, string root, string newRoot)
		{
			if (fullName.StartsWith(root, StringComparison.OrdinalIgnoreCase))
				return newRoot + fullName.Substring(root.Length);
			return newRoot;
		}
	}
}
