// Prop Copy Trader for NinjaTrader 8 - complete add-on in one file.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\AddOns\PropCopyTrader.cs
//          open New > NinjaScript Editor, press F5 to compile, then open New > Prop Copy Trader.
// Use EITHER this single file OR the PropCopyTrader folder with separate files, never both
// (the same classes twice will not compile).
//
// Written in C# 5 syntax so it compiles on every NinjaTrader 8 release.
// Trading futures carries substantial risk. Test on simulation accounts first.

#region Using declarations
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
#endregion

// ==========================================================================================
// PropCopyTraderAddOn.cs
// ==========================================================================================
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>Owns the settings and the running engine, so copying continues when the window is closed.</summary>
	public static class CopyTraderHost
	{
		private static CopierSettings settings;
		private static CopyEngine engine;
		private static TelegramNotifier telegram;

		public static event Action<string> LogMessage;

		public static CopierSettings Settings
		{
			get
			{
				if (settings == null)
					settings = SettingsStore.Load();
				return settings;
			}
		}

		/// <summary>Telegram alerts; lives as long as NinjaTrader so alerts also work after Stop.</summary>
		public static TelegramNotifier Telegram
		{
			get
			{
				if (telegram == null)
				{
					telegram = new TelegramNotifier(Settings);
					telegram.Info += RaiseLog;
				}
				return telegram;
			}
		}

		/// <summary>Called when NinjaTrader closes or recompiles.</summary>
		public static void Shutdown()
		{
			Stop();
			if (telegram != null)
			{
				telegram.Shutdown();
				telegram.Info -= RaiseLog;
				telegram = null;
			}
		}

		public static bool IsRunning { get { return engine != null && engine.IsRunning; } }

		public static CopyEngine Engine { get { return engine; } }

		public static string Start()
		{
			if (IsRunning)
				return null;
			Save();
			CopyEngine newEngine = new CopyEngine(Settings, Telegram);
			newEngine.LogMessage += RaiseLog;
			string error = newEngine.Start();
			if (error != null)
			{
				newEngine.LogMessage -= RaiseLog;
				return error;
			}
			engine = newEngine;
			return null;
		}

		public static void Stop()
		{
			if (engine == null)
				return;
			engine.Stop();
			engine.LogMessage -= RaiseLog;
			engine = null;
			Save();
		}

		public static void Save()
		{
			try
			{
				SettingsStore.Save(Settings);
			}
			catch (Exception ex)
			{
				RaiseLog("Could not save settings: " + ex.Message);
			}
		}

		public static void RaiseLog(string message)
		{
			NinjaTrader.Code.Output.Process("[PropCopyTrader] " + message, PrintTo.OutputTab1);
			Action<string> handler = LogMessage;
			if (handler != null)
				handler(message);
		}
	}

	/// <summary>Adds "Prop Copy Trader" to the Control Center's New menu.</summary>
	public class PropCopyTraderAddOn : AddOnBase
	{
		private NTMenuItem	menuItem;
		private NTMenuItem	newMenu;
		private bool		active;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Name		= "PropCopyTrader";
				Description	= "Copies trades from a leader account to prop firm follower accounts with per-account risk rules.";
			}
			else if (State == State.Active)
			{
				active = true;
			}
			else if (State == State.Terminated)
			{
				// NinjaTrader also creates short-lived instances (for example while compiling): only the live one stops the engine.
				if (active)
					CopyTraderHost.Shutdown();
			}
		}

		protected override void OnWindowCreated(Window window)
		{
			ControlCenter controlCenter = window as ControlCenter;
			if (controlCenter == null)
				return;

			newMenu = controlCenter.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
			if (newMenu == null)
				return;

			menuItem = new NTMenuItem
			{
				Header	= "Prop Copy Trader",
				Style	= Application.Current.TryFindResource("MainMenuItem") as Style
			};
			newMenu.Items.Add(menuItem);
			menuItem.Click += OnMenuItemClick;
		}

		protected override void OnWindowDestroyed(Window window)
		{
			if (menuItem != null && window is ControlCenter)
			{
				if (newMenu != null && newMenu.Items.Contains(menuItem))
					newMenu.Items.Remove(menuItem);
				menuItem.Click -= OnMenuItemClick;
				menuItem = null;
				newMenu = null;
			}
		}

		private void OnMenuItemClick(object sender, RoutedEventArgs e)
		{
			Core.Globals.RandomDispatcher.BeginInvoke(new Action(() => new CopyTraderWindow().Show()));
		}
	}
}

// ==========================================================================================
// CopyEngine.cs
// ==========================================================================================
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>Live numbers for one follower, handed to the window.</summary>
	public class FollowerSnapshot
	{
		public string	Status;
		public string	Position;
		public double	Equity;
		public double	DayPnl;
		public double	Floor;
		public string	Progress;
		public string	Consistency;
	}

	/// <summary>
	/// Copies trades from one leader account to any number of follower accounts.
	///
	/// Threading: NinjaTrader raises account events on its own threads. Every handler here only
	/// captures the event data and queues it; a single worker thread does all the copying work in
	/// order, so the engine's state never needs locks and events are never processed out of order.
	/// </summary>
	public sealed class CopyEngine
	{
		private const string OrderTag		= "PCT";
		private const string StopName		= "PCT-SL";
		private const string TargetName		= "PCT-TP";
		// A connection must be down this long before an alert is sent, so short blips stay quiet.
		private const int AlertAfterSeconds	= 10;

		private const string IconStop		= "\uD83D\uDED1";
		private const string IconOk			= "\u2705";
		private const string IconWarning	= "\u26A0\uFE0F";
		private const string IconPlug		= "\uD83D\uDD0C";
		private const string IconInfo		= "\u2139\uFE0F";

		#region Inner types
		private sealed class FollowerState
		{
			public FollowerConfig						Config;
			public Account								Account;
			public Dictionary<string, string>			SymbolMap;
			// Follower instrument full name -> net position we expect once our orders are done.
			public readonly Dictionary<string, int>		Intended		= new Dictionary<string, int>();
			// Leader instrument full name -> follower instrument (null if it could not be resolved).
			public readonly Dictionary<string, Instrument> InstrumentMap = new Dictionary<string, Instrument>();
			// Follower instrument full name -> when its position first stopped matching the leader.
			public readonly Dictionary<string, DateTime> MismatchSince	= new Dictionary<string, DateTime>();
			// Follower instrument full name -> this account's own stop/target.
			public readonly Dictionary<string, Bracket>	Brackets		= new Dictionary<string, Bracket>();
			// Follower instruments this account stays flat on until the leader is flat
			// (its own stop or target was hit, or it was closed because the leader disconnected).
			public readonly HashSet<string>				SittingOut		= new HashSet<string>();
			public EventHandler<PositionEventArgs>		PositionHandler;
			public bool									WasConnected	= true;
			public DateTime								DownSince;
			public bool									DownAlerted;
		}

		/// <summary>Where an account stands against its pass target and consistency rule.</summary>
		private sealed class Standing
		{
			public string	ProgressText		= string.Empty;
			public string	ConsistencyText		= string.Empty;
			public bool		ConsistencyOk		= true;
			public double	DayCap;				// most today may make without breaking consistency; 0 = no cap
		}

		private sealed class Bracket
		{
			public Instrument	Instrument;
			public int			Side;		// +1 protects a long, -1 a short
			public CopierOrder	Stop;
			public CopierOrder	Target;
		}

		private sealed class CopierOrder
		{
			public FollowerState	Follower;
			public Order			Order;
			public Order			LeaderOrder;	// null for position copies and syncs
			public Instrument		Instrument;
			public int				SignedQuantity;
			public bool				IsMarket;
			public bool				IsProtective;	// this account's own stop or target
			public bool				IsStop;
			public int				Filled;
			public bool				Done;
		}

		private sealed class MirrorSnapshot
		{
			public double	LimitPrice;
			public double	StopPrice;
			public int		Quantity;
			public bool		Terminal;
			public readonly List<CopierOrder> Copies = new List<CopierOrder>();
		}

		/// <summary>NinjaTrader Order objects are matched by reference, never by value.</summary>
		private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
		{
			public bool Equals(T x, T y)		{ return ReferenceEquals(x, y); }
			public int GetHashCode(T obj)	{ return RuntimeHelpers.GetHashCode(obj); }
		}
		#endregion

		private readonly CopierSettings									settings;
		private readonly BlockingCollection<Action>						queue			= new BlockingCollection<Action>();
		private readonly List<FollowerState>							followers		= new List<FollowerState>();
		private readonly Dictionary<string, int>						leaderPositions	= new Dictionary<string, int>();
		private readonly Dictionary<string, Instrument>					leaderInstruments = new Dictionary<string, Instrument>();
		private readonly HashSet<string>								seenExecutions	= new HashSet<string>();
		private readonly Dictionary<Order, CopierOrder>					copierOrders	= new Dictionary<Order, CopierOrder>(new ReferenceComparer<Order>());
		private readonly Dictionary<Order, MirrorSnapshot>				mirrored		= new Dictionary<Order, MirrorSnapshot>(new ReferenceComparer<Order>());
		private readonly Dictionary<FollowerConfig, FollowerSnapshot>	snapshots		= new Dictionary<FollowerConfig, FollowerSnapshot>();
		private readonly object											snapshotLock	= new object();
		private readonly BlockingCollection<string>						logQueue		= new BlockingCollection<string>();

		private Account		leader;
		private Thread		worker;
		private Thread		logThread;
		private System.Threading.Timer timer;
		private int			tickQueued;
		private bool		leaderWasConnected = true;
		private DateTime	leaderDownSince;
		private bool		leaderDownHandled;
		private bool		leaderDownAlerted;
		private readonly TelegramNotifier notifier;
		private string		currentDay;
		private volatile bool running;

		public event Action<string> LogMessage;

		public CopyEngine(CopierSettings settings) : this(settings, null)
		{
		}

		public CopyEngine(CopierSettings settings, TelegramNotifier notifier)
		{
			this.settings	= settings;
			this.notifier	= notifier;
		}

		public bool IsRunning { get { return running; } }

		#region Start / stop
		/// <summary>Resolves accounts and starts copying. Returns null on success, otherwise the reason it could not start.</summary>
		public string Start()
		{
			if (running)
				return "Already running.";

			// Logging runs on its own thread so writing to disk never delays orders, even with many followers.
			if (logThread == null)
			{
				logThread = new Thread(LogLoop) { IsBackground = true, Name = "PropCopyTrader log" };
				logThread.Start();
			}

			string error = StartCore();
			if (error != null)
				StopLogger();
			return error;
		}

		private string StartCore()
		{
			if (running)
				return "Already running.";
			if (queue.IsAddingCompleted)
				return "This engine was stopped; create a new one to start again.";

			leader = FindAccount(settings.LeaderAccountName);
			if (leader == null)
				return "Choose a leader account that is connected.";

			HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { leader.Name };
			foreach (FollowerConfig config in settings.Followers)
			{
				if (string.IsNullOrWhiteSpace(config.AccountName))
					continue;
				if (!used.Add(config.AccountName))
					return "Account " + config.AccountName + " is listed twice, or is also the leader.";

				Account account = FindAccount(config.AccountName);
				if (account == null)
				{
					Log("Follower " + config.AccountName + " was not found, it is skipped until the next Start.");
					continue;
				}
				followers.Add(new FollowerState { Config = config, Account = account, SymbolMap = config.ParseSymbolMap() });
			}

			if (followers.Count == 0)
				return "Add at least one follower account.";

			currentDay = settings.GetTradingDay(DateTime.Now);

			// Remember where the leader starts, so fills are measured from here.
			lock (leader.Positions)
				foreach (Position p in leader.Positions)
				{
					int signed = Signed(p);
					if (signed == 0)
						continue;
					leaderPositions[p.Instrument.FullName]		= signed;
					leaderInstruments[p.Instrument.FullName]	= p.Instrument;
				}

			running	= true;
			worker	= new Thread(WorkerLoop) { IsBackground = true, Name = "PropCopyTrader" };
			worker.Start();

			leader.ExecutionUpdate	+= OnLeaderExecutionUpdate;
			leader.OrderUpdate		+= OnLeaderOrderUpdate;
			foreach (FollowerState f in followers)
			{
				f.Account.OrderUpdate += OnFollowerOrderUpdate;
				FollowerState follower = f;
				f.PositionHandler = delegate(object sender, PositionEventArgs e)
				{
					Instrument instrument = e.Position != null ? e.Position.Instrument : null;
					if (instrument != null)
						Enqueue(delegate { EnsureBracket(follower, instrument); });
				};
				f.Account.PositionUpdate += f.PositionHandler;
				foreach (Instrument instrument in leaderInstruments.Values.ToList())
					MapInstrument(f, instrument);
			}

			timer = new System.Threading.Timer(OnTimer, null, 1000, 1000);

			Log(string.Format("Started. Leader {0}, mode {1}, {2} follower(s): {3}", leader.Name, settings.Mode,
				followers.Count, string.Join(", ", followers.Select(f => f.Account.Name + " x" + f.Config.Ratio))));

			if (settings.Mode == CopyMode.Orders && followers.Any(f => !f.Config.Invert && (f.Config.StopLossTicks > 0 || f.Config.TakeProfitTicks > 0)))
				Log("Note: Stop/Target ticks are used in Executions mode (and on inverted followers). In Orders mode followers copy the leader's own stops and targets.");

			if (settings.SyncOnStart)
				Enqueue(delegate { SyncAll(true, true); });

			Alert(AlertKind.Connection, IconInfo + " Copier started: leader " + leader.Name + ", " + followers.Count + " follower(s).");
			return null;
		}

		/// <summary>Stops copying. Orders already placed on followers are left in place, so their stops keep protecting them.</summary>
		public void Stop()
		{
			if (!running)
				return;
			running = false;

			if (timer != null)
			{
				timer.Dispose();
				timer = null;
			}

			if (leader != null)
			{
				leader.ExecutionUpdate	-= OnLeaderExecutionUpdate;
				leader.OrderUpdate		-= OnLeaderOrderUpdate;
			}
			foreach (FollowerState f in followers)
			{
				f.Account.OrderUpdate -= OnFollowerOrderUpdate;
				if (f.PositionHandler != null)
					f.Account.PositionUpdate -= f.PositionHandler;
			}

			queue.CompleteAdding();
			if (worker != null && worker != Thread.CurrentThread)
				worker.Join(3000);

			lock (snapshotLock)
				snapshots.Clear();

			Log("Stopped. Working orders on follower accounts, including their stops and targets, were left in place.");
			Alert(AlertKind.Connection, IconInfo + " Copier stopped. Followers' working orders, stops and targets were left in place.");
			StopLogger();
		}

		private void StopLogger()
		{
			logQueue.CompleteAdding();
			if (logThread != null && logThread != Thread.CurrentThread)
				logThread.Join(2000);
		}
		#endregion

		#region Commands from the window
		/// <summary>Brings every follower in line with the leader now, without waiting for the grace period.</summary>
		public void SyncNow()
		{
			Enqueue(delegate { SyncAll(true, true); });
		}

		public void FlattenAll(string reason)
		{
			Enqueue(delegate
			{
				foreach (FollowerState f in followers)
					FlattenFollower(f, reason);
			});
		}

		public Dictionary<FollowerConfig, FollowerSnapshot> GetSnapshots()
		{
			lock (snapshotLock)
				return new Dictionary<FollowerConfig, FollowerSnapshot>(snapshots);
		}

		/// <summary>Flattens accounts by name without a running engine (used by the window's Flatten button).</summary>
		public static void FlattenAccounts(IEnumerable<string> accountNames, Action<string> log)
		{
			foreach (string name in accountNames)
			{
				Account account = FindAccount(name);
				if (account == null)
					continue;
				List<Instrument> instruments = InstrumentsInUse(account);
				if (instruments.Count > 0)
					account.Flatten(instruments);
				if (log != null)
					log("Flatten sent to " + account.Name + " (" + instruments.Count + " instrument(s)).");
			}
		}
		#endregion

		#region Event handlers (NinjaTrader threads: capture and queue only)
		private void OnLeaderExecutionUpdate(object sender, ExecutionEventArgs e)
		{
			Execution execution = e.Execution;
			if (execution == null)
				return;
			Enqueue(delegate { HandleLeaderExecution(execution); });
		}

		private void OnLeaderOrderUpdate(object sender, OrderEventArgs e)
		{
			Order order			= e.Order;
			OrderState state	= e.OrderState;
			int filled			= e.Filled;
			if (order == null)
				return;
			Enqueue(delegate { HandleLeaderOrder(order, state, filled); });
		}

		private void OnFollowerOrderUpdate(object sender, OrderEventArgs e)
		{
			Order order			= e.Order;
			OrderState state	= e.OrderState;
			int filled			= e.Filled;
			string error		= e.Error.ToString();
			string comment		= e.NativeError;
			if (order == null)
				return;
			Enqueue(delegate { HandleFollowerOrder(order, state, filled, error, comment); });
		}

		private void OnTimer(object state)
		{
			// Never let ticks pile up if the worker is busy.
			if (Interlocked.CompareExchange(ref tickQueued, 1, 0) != 0)
				return;
			Enqueue(delegate
			{
				Interlocked.Exchange(ref tickQueued, 0);
				Tick();
			});
		}
		#endregion

		#region Worker
		private void Enqueue(Action action)
		{
			if (!running)
				return;
			try
			{
				queue.Add(action);
			}
			catch (InvalidOperationException)
			{
				// Stopped while the event was in flight.
			}
		}

		private void WorkerLoop()
		{
			foreach (Action action in queue.GetConsumingEnumerable())
			{
				try
				{
					action();
				}
				catch (Exception ex)
				{
					Log("ERROR: " + ex);
				}
			}
		}
		#endregion

		#region Leader handling
		private void HandleLeaderExecution(Execution execution)
		{
			if (!string.IsNullOrEmpty(execution.ExecutionId) && !seenExecutions.Add(execution.ExecutionId))
				return;	// some connections report the same fill twice

			Instrument instrument	= execution.Instrument;
			string key				= instrument.FullName;
			int signed				= execution.MarketPosition == MarketPosition.Long ? execution.Quantity : -execution.Quantity;

			int position;
			leaderPositions.TryGetValue(key, out position);
			position += signed;
			leaderPositions[key]	= position;
			leaderInstruments[key]	= instrument;

			Log(string.Format("Leader {0} {1} {2} @ {3} -> position {4}",
				signed > 0 ? "BOUGHT" : "SOLD", Math.Abs(signed), key, execution.Price, position));

			if (position == 0)
				foreach (FollowerState f in followers)
					StopSittingOut(f, instrument);

			foreach (FollowerState f in followers)
				if (CopiesByPosition(f))
					CopyPosition(f, instrument);
		}

		private void StopSittingOut(FollowerState f, Instrument leaderInstrument)
		{
			Instrument instrument = MapInstrument(f, leaderInstrument);
			if (instrument != null && f.SittingOut.Remove(instrument.FullName))
				Log(f.Account.Name + ": leader is flat on " + leaderInstrument.FullName + ", " + instrument.FullName + " is copied again.");
		}

		private void HandleLeaderOrder(Order order, OrderState state, int filled)
		{
			if (settings.Mode != CopyMode.Orders)
				return;

			MirrorSnapshot snapshot;
			if (!mirrored.TryGetValue(order, out snapshot))
			{
				if (state == OrderState.Initialized || state == OrderState.Cancelled || state == OrderState.Rejected
					|| state == OrderState.Unknown || state == OrderState.CancelPending || state == OrderState.CancelSubmitted)
					return;

				if (state == OrderState.Filled)
				{
					// Filled before we ever saw it working: copy what filled as a market order.
					MirrorOrder(order, true, filled);
					mirrored[order].Terminal = true;
				}
				else
					MirrorOrder(order, false, 0);
				return;
			}

			if (snapshot.Terminal)
				return;

			if (state == OrderState.Cancelled || state == OrderState.Rejected)
			{
				snapshot.Terminal = true;
				foreach (CopierOrder copy in snapshot.Copies)
					CancelCopy(copy);
				return;
			}

			if (state == OrderState.Filled)
			{
				// Each follower's copy fills on its own; AutoSync cleans up any copy that never fills.
				snapshot.Terminal = true;
				return;
			}

			if (state == OrderState.Accepted || state == OrderState.Working || state == OrderState.TriggerPending
				|| state == OrderState.PartFilled || state == OrderState.ChangeSubmitted)
			{
				bool quantityChanged = order.Quantity != snapshot.Quantity;
				if (quantityChanged || order.LimitPrice != snapshot.LimitPrice || order.StopPrice != snapshot.StopPrice)
				{
					snapshot.LimitPrice	= order.LimitPrice;
					snapshot.StopPrice	= order.StopPrice;
					snapshot.Quantity	= order.Quantity;
					foreach (CopierOrder copy in snapshot.Copies)
						ChangeCopy(copy, order, quantityChanged);
				}
			}
		}

		/// <summary>Places a copy of a leader order on every follower that copies orders.</summary>
		private void MirrorOrder(Order leaderOrder, bool asMarketForFilled, int filledQuantity)
		{
			MirrorSnapshot snapshot = new MirrorSnapshot
			{
				LimitPrice	= leaderOrder.LimitPrice,
				StopPrice	= leaderOrder.StopPrice,
				Quantity	= leaderOrder.Quantity
			};
			mirrored[leaderOrder] = snapshot;

			bool isBuy			= leaderOrder.OrderAction == OrderAction.Buy || leaderOrder.OrderAction == OrderAction.BuyToCover;
			OrderType type		= asMarketForFilled ? OrderType.Market : leaderOrder.OrderType;
			int leaderQuantity	= asMarketForFilled ? filledQuantity : leaderOrder.Quantity;

			foreach (FollowerState f in followers)
			{
				if (CopiesByPosition(f) || !CanTrade(f))
					continue;

				Instrument instrument = MapInstrument(f, leaderOrder.Instrument);
				if (instrument == null || f.SittingOut.Contains(instrument.FullName))
					continue;

				int quantity = ScaleQuantity(f, leaderQuantity);
				if (quantity <= 0)
					continue;

				string oco = string.IsNullOrEmpty(leaderOrder.Oco) ? string.Empty : leaderOrder.Oco + "_" + f.Account.Name;
				double limit = type == OrderType.Limit || type == OrderType.StopLimit
					? instrument.MasterInstrument.RoundToTickSize(leaderOrder.LimitPrice) : 0;
				double stop = type == OrderType.StopMarket || type == OrderType.StopLimit || type == OrderType.MIT
					? instrument.MasterInstrument.RoundToTickSize(leaderOrder.StopPrice) : 0;

				Order order = f.Account.CreateOrder(instrument, isBuy ? OrderAction.Buy : OrderAction.Sell, type, OrderEntry.Automated,
					leaderOrder.TimeInForce, quantity, limit, stop, oco, OrderTag, NinjaTrader.Core.Globals.MaxDate, null);

				CopierOrder copy = new CopierOrder
				{
					Follower		= f,
					Order			= order,
					LeaderOrder		= leaderOrder,
					Instrument		= instrument,
					SignedQuantity	= isBuy ? quantity : -quantity,
					IsMarket		= type == OrderType.Market
				};
				copierOrders[order] = copy;
				snapshot.Copies.Add(copy);
				if (copy.IsMarket)
					AdjustIntended(f, instrument, copy.SignedQuantity);

				f.Account.Submit(new[] { order });
				Log(string.Format("{0}: copied {1} {2} {3} {4}{5}", f.Account.Name, type, isBuy ? "BUY" : "SELL", quantity,
					instrument.FullName, limit > 0 ? " lmt " + limit : stop > 0 ? " stp " + stop : string.Empty));
			}
		}

		private void ChangeCopy(CopierOrder copy, Order leaderOrder, bool quantityChanged)
		{
			if (copy.Done || IsTerminal(copy.Order.OrderState))
				return;

			MasterInstrument master	= copy.Instrument.MasterInstrument;
			bool changed			= false;

			if (copy.Order.LimitPrice > 0 && leaderOrder.LimitPrice > 0)
			{
				double limit = master.RoundToTickSize(leaderOrder.LimitPrice);
				if (limit != copy.Order.LimitPrice)
				{
					copy.Order.LimitPriceChanged = limit;
					changed = true;
				}
			}
			if (copy.Order.StopPrice > 0 && leaderOrder.StopPrice > 0)
			{
				double stop = master.RoundToTickSize(leaderOrder.StopPrice);
				if (stop != copy.Order.StopPrice)
				{
					copy.Order.StopPriceChanged = stop;
					changed = true;
				}
			}
			if (quantityChanged)
			{
				int quantity = Math.Max(ScaleQuantity(copy.Follower, leaderOrder.Quantity), copy.Order.Filled + 1);
				if (quantity != copy.Order.Quantity)
				{
					copy.Order.QuantityChanged = quantity;
					changed = true;
				}
			}

			if (changed)
			{
				copy.Follower.Account.Change(new[] { copy.Order });
				Log(copy.Follower.Account.Name + ": changed copy of " + leaderOrder.Name + " " + copy.Instrument.FullName);
			}
		}

		private void CancelCopy(CopierOrder copy)
		{
			if (copy.Done || IsTerminal(copy.Order.OrderState))
				return;
			copy.Follower.Account.Cancel(new[] { copy.Order });
			Log(copy.Follower.Account.Name + ": cancelled copy on " + copy.Instrument.FullName);
		}
		#endregion

		#region Follower handling
		/// <summary>Executions mode (and inverted followers): make the follower's position match the leader's scaled position.</summary>
		private void CopyPosition(FollowerState f, Instrument leaderInstrument)
		{
			if (!CanTrade(f))
				return;

			Instrument instrument = MapInstrument(f, leaderInstrument);
			if (instrument == null)
				return;

			int leaderPosition;
			leaderPositions.TryGetValue(leaderInstrument.FullName, out leaderPosition);

			int target	= TargetFor(f, instrument, leaderPosition);
			int current	= GetIntended(f, instrument);
			int delta	= target - current;
			if (delta == 0)
				return;

			// Pull the stop and target before closing or reducing, so they can never fill on top of the exit.
			if (Reduces(current, target))
				CancelBracket(f, instrument.FullName);
			SubmitMarket(f, instrument, delta, "copy");
		}

		private void SubmitMarket(FollowerState f, Instrument instrument, int delta, string reason)
		{
			Order order = f.Account.CreateOrder(instrument, delta > 0 ? OrderAction.Buy : OrderAction.Sell, OrderType.Market,
				OrderEntry.Automated, TimeInForce.Day, Math.Abs(delta), 0, 0, string.Empty, OrderTag, NinjaTrader.Core.Globals.MaxDate, null);

			copierOrders[order] = new CopierOrder
			{
				Follower		= f,
				Order			= order,
				Instrument		= instrument,
				SignedQuantity	= delta,
				IsMarket		= true
			};
			AdjustIntended(f, instrument, delta);

			f.Account.Submit(new[] { order });
			Log(string.Format("{0}: {1} {2} {3} market ({4}) -> target {5}", f.Account.Name, delta > 0 ? "BUY" : "SELL",
				Math.Abs(delta), instrument.FullName, reason, GetIntended(f, instrument)));
		}

		private void HandleFollowerOrder(Order order, OrderState state, int filled, string error, string comment)
		{
			CopierOrder copy;
			if (!copierOrders.TryGetValue(order, out copy) || copy.Done)
				return;

			if (filled > 0)
				MarkTraded(copy.Follower);

			if (state == OrderState.Rejected)
			{
				string what = copy.IsProtective ? (copy.IsStop ? "STOP order" : "target order") : "order";
				Log(string.Format("{0}: {1} REJECTED on {2} ({3} {4})", copy.Follower.Account.Name, what, copy.Instrument.FullName, error, comment));
				Alert(AlertKind.Reject, string.Format("{0} {1}: {2} rejected on {3} ({4})", IconWarning, copy.Follower.Account.Name, what,
					copy.Instrument.FullName, string.IsNullOrEmpty(comment) ? error : comment)
					+ (copy.IsProtective && copy.IsStop ? ". Position is being closed at market." : string.Empty));
			}

			if (copy.IsProtective)
				HandleProtectiveUpdate(copy, state, filled);

			if (!IsTerminal(state))
				return;

			copy.Done = true;
			copierOrders.Remove(order);

			// An old stop/target is gone: put the right one on the remaining position straight away.
			if (copy.IsProtective)
				EnsureBracket(copy.Follower, copy.Instrument);

			// A market order that did not fully fill never moved the position as far as we expected.
			if (copy.IsMarket)
			{
				int unfilled = Math.Abs(copy.SignedQuantity) - filled;
				if (unfilled > 0)
					AdjustIntended(copy.Follower, copy.Instrument, -Math.Sign(copy.SignedQuantity) * unfilled);
			}
		}

		private void FlattenFollower(FollowerState f, string reason)
		{
			foreach (CopierOrder copy in copierOrders.Values.Where(c => c.Follower == f).ToList())
				CancelCopy(copy);

			List<Instrument> instruments = InstrumentsInUse(f.Account);
			if (instruments.Count > 0)
				f.Account.Flatten(instruments);

			f.Intended.Clear();
			f.MismatchSince.Clear();
			f.Brackets.Clear();
			f.SittingOut.Clear();
			Log(f.Account.Name + ": FLATTEN (" + reason + ")");
		}
		#endregion

		#region Timer: risk rules, daily reset, auto flatten, auto sync
		private void Tick()
		{
			DateTime now	= DateTime.Now;
			string day		= settings.GetTradingDay(now);

			if (day != currentDay)
			{
				currentDay = day;
				seenExecutions.Clear();
				foreach (FollowerState f in followers)
					if (f.Config.Halted && f.Config.HaltIsDaily)
					{
						f.Config.ClearHalt();
						Log(f.Account.Name + ": new trading day " + day + ", copying resumes.");
					}
			}

			CheckLeaderConnection(now);

			TimeSpan? flattenAt	= CopierSettings.ParseTime(settings.AutoFlattenTime);
			TimeSpan? resetAt	= CopierSettings.ParseTime(settings.SessionResetTime);
			bool pastFlattenTime = flattenAt.HasValue && now.TimeOfDay >= flattenAt.Value
				&& (!resetAt.HasValue || resetAt.Value <= flattenAt.Value || now.TimeOfDay < resetAt.Value);

			foreach (FollowerState f in followers)
			{
				bool connected = IsConnected(f.Account);
				if (connected != f.WasConnected)
				{
					f.WasConnected = connected;
					Log(f.Account.Name + (connected ? ": connection restored." : ": DISCONNECTED, copying to it is paused."));
					if (!connected)
						f.DownSince = now;
					else if (f.DownAlerted)
					{
						f.DownAlerted = false;
						Alert(AlertKind.Connection, IconOk + " " + f.Account.Name + " reconnected after " + Duration(now - f.DownSince)
							+ ". Copying resumes" + (settings.AutoSync ? " and auto-sync will line its position up with the leader." : "."));
					}
				}
				if (!connected && !f.DownAlerted && (now - f.DownSince).TotalSeconds >= AlertAfterSeconds)
				{
					f.DownAlerted = true;
					string position = LastKnownPosition(f);
					Alert(AlertKind.Connection, IconPlug + " " + f.Account.Name + " DISCONNECTED for " + Duration(now - f.DownSince)
						+ ". Nothing can be sent to it" + (position == "Flat" ? "." : "; last known position " + position
						+ (f.Brackets.Count > 0 ? ", protected by its stop at the broker." : ". It has no copier stop: check it at the broker.")));
				}

				double equity, dayPnl, floor;
				Standing standing;
				CheckRisk(f, day, connected, out equity, out dayPnl, out floor, out standing);

				if (pastFlattenTime && connected && f.Config.Enabled && !f.Config.Halted)
					Halt(f, "Auto-flatten time " + settings.AutoFlattenTime, true, day);

				if (connected)
					foreach (Instrument instrument in BracketInstruments(f))
						EnsureBracket(f, instrument);

				UpdateSnapshot(f, equity, dayPnl, floor, connected, standing);
			}

			// Without AutoSync this only flags followers as "Out of sync".
			SyncAll(false, settings.AutoSync);
		}

		private void CheckRisk(FollowerState f, string day, bool connected, out double equity, out double dayPnl, out double floor, out Standing standing)
		{
			FollowerConfig c	= f.Config;
			Currency currency	= Currency.UsDollar;
			double realized		= f.Account.Get(AccountItem.RealizedProfitLoss, currency);
			double unrealized	= f.Account.Get(AccountItem.UnrealizedProfitLoss, currency);
			double netLiq		= f.Account.Get(AccountItem.NetLiquidation, currency);

			equity	= netLiq != 0 ? netLiq : f.Account.Get(AccountItem.CashValue, currency) + unrealized;
			dayPnl		= realized + unrealized;
			floor		= 0;
			standing	= new Standing();

			if (!connected || equity <= 0)
				return;

			TrackDay(f, day, dayPnl);
			standing = Evaluate(c, equity, dayPnl);

			// Trailing drawdown high-water mark.
			if (c.TrailingMode != TrailingMode.None && c.TrailingDrawdown > 0)
			{
				if (c.HighWaterMark <= 0)
					c.HighWaterMark = equity;

				if (c.TrailingMode == TrailingMode.Intraday && equity > c.HighWaterMark)
					c.HighWaterMark = equity;
				else if (c.TrailingMode == TrailingMode.EndOfDay && !string.IsNullOrEmpty(c.LastEquityDay)
					&& c.LastEquityDay != day && c.LastEquity > c.HighWaterMark)
					c.HighWaterMark = c.LastEquity;	// yesterday's closing equity

				floor = c.HighWaterMark - c.TrailingDrawdown;
				if (c.DrawdownLockLevel > 0)
					floor = Math.Min(floor, c.DrawdownLockLevel);
			}
			c.LastEquity	= equity;
			c.LastEquityDay	= day;

			if (!c.Enabled || c.Halted)
				return;

			if (floor > 0 && equity <= floor + c.SafetyBuffer)
				Halt(f, string.Format("Trailing drawdown: equity {0:N2} reached floor {1:N2} (+{2:N0} buffer)", equity, floor, c.SafetyBuffer), false, day);
			else if (c.DailyLossLimit > 0 && dayPnl <= -(c.DailyLossLimit - c.SafetyBuffer))
				Halt(f, string.Format("Daily loss limit: day P&L {0:N2}", dayPnl), true, day);
			else if (CheckPassTarget(f, day, equity, dayPnl, standing))
				return;
			else if (c.CapDayForConsistency && standing.DayCap > 0 && dayPnl > 0
				&& dayPnl >= (standing.DayCap - c.SafetyBuffer > 0 ? standing.DayCap - c.SafetyBuffer : standing.DayCap))
				Halt(f, string.Format("Consistency cap: day P&L {0:N2}, today may make at most {1:N0} ({2}% rule)",
					dayPnl, standing.DayCap, c.ConsistencyPercent), true, day);
			else if (c.DailyProfitTarget > 0 && dayPnl >= c.DailyProfitTarget)
				Halt(f, string.Format("Daily profit target reached: day P&L {0:N2}", dayPnl), true, day);
		}

		/// <summary>Records each day's result so the best day is known; the last value seen in a day is its close.</summary>
		private void TrackDay(FollowerState f, string day, double dayPnl)
		{
			FollowerConfig c = f.Config;
			if (c.TodayDay != day)
			{
				if (!string.IsNullOrEmpty(c.TodayDay) && c.TodayPnl > c.BestDayPnl)
				{
					c.BestDayPnl	= c.TodayPnl;
					c.BestDay		= c.TodayDay;
					Log(string.Format("{0}: new best day {1:N2} on {2}", f.Account.Name, c.TodayPnl, c.TodayDay));
				}
				c.TodayDay = day;
			}
			c.TodayPnl = dayPnl;
		}

		private void MarkTraded(FollowerState f)
		{
			if (f.Config.LastTradedDay == currentDay)
				return;
			f.Config.LastTradedDay	= currentDay;
			f.Config.TradingDays	= f.Config.TradingDays + 1;
		}

		/// <summary>Works out pass-target progress and the consistency rule for one account.</summary>
		private static Standing Evaluate(FollowerConfig c, double equity, double dayPnl)
		{
			Standing result	= new Standing();
			bool hasStart	= c.StartingBalance > 0;
			double total	= equity - c.StartingBalance;
			double best		= Math.Max(c.BestDayPnl, dayPnl);

			if (c.EvalProfitTarget > 0)
			{
				result.ProgressText = !hasStart ? "Set Start bal"
					: string.Format("{0:N0} / {1:N0} ({2:N0}%)", total, c.EvalProfitTarget, Math.Max(0, total) / c.EvalProfitTarget * 100);
				if (c.MinTradingDays > 0)
					result.ProgressText += string.Format(", days {0}/{1}", c.TradingDays, c.MinTradingDays);
			}
			else if (c.MinTradingDays > 0)
				result.ProgressText = string.Format("days {0}/{1}", c.TradingDays, c.MinTradingDays);

			if (c.ConsistencyPercent <= 0)
				return result;

			double share = c.ConsistencyPercent / 100.0;
			if (c.ConsistencyBasis == ConsistencyBasis.ProfitTarget)
			{
				if (c.EvalProfitTarget <= 0)
				{
					result.ConsistencyText = "Set Pass target";
					return result;
				}
				double maxDay			= share * c.EvalProfitTarget;
				result.DayCap			= maxDay;
				result.ConsistencyOk	= best <= maxDay;
				result.ConsistencyText	= string.Format("Best day {0:N0} / max {1:N0}", Math.Max(0, best), maxDay)
					+ (result.ConsistencyOk ? string.Empty : " - TOO BIG");
				return result;
			}

			if (!hasStart)
			{
				result.ConsistencyText = "Set Start bal";
				return result;
			}

			result.ConsistencyOk = best <= 0 || (total > 0 && best <= share * total + 0.005);
			if (best <= 0)
				result.ConsistencyText = "No winning day yet";
			else if (result.ConsistencyOk)
				result.ConsistencyText = string.Format("OK: best {0:N0} = {1:N0}% of {2:N0}", best, best / total * 100, total);
			else
				result.ConsistencyText = string.Format("Best {0:N0} = {1}% of {2:N0} (max {3}%), need {4:N0} total",
					best, total > 0 ? (best / total * 100).ToString("N0") : "-", total, c.ConsistencyPercent, best / share);

			// Today can only break the rule by becoming the best day: today <= share * (earlier profit + today).
			double earlier = total - dayPnl;
			if (share < 1 && earlier > 0)
				result.DayCap = Math.Max(c.BestDayPnl, share / (1 - share) * earlier);
			else if (c.BestDayPnl > 0)
				result.DayCap = c.BestDayPnl;
			return result;
		}

		/// <summary>
		/// Once the account is at its pass target, lock any green day: stop for good when every requirement is met,
		/// otherwise stop for the day (the next day trades until it is green, then stops again).
		/// </summary>
		private bool CheckPassTarget(FollowerState f, string day, double equity, double dayPnl, Standing standing)
		{
			FollowerConfig c = f.Config;
			if (c.EvalProfitTarget <= 0 || c.StartingBalance <= 0 || dayPnl <= 0)
				return false;
			double profit = equity - c.StartingBalance;
			if (profit < c.EvalProfitTarget)
				return false;

			List<string> missing = new List<string>();
			if (c.MinTradingDays > c.TradingDays)
				missing.Add((c.MinTradingDays - c.TradingDays) + " more trading day(s)");
			if (!standing.ConsistencyOk)
				missing.Add("consistency (" + standing.ConsistencyText + ")");

			if (missing.Count == 0)
				Halt(f, string.Format("EVALUATION PASSED: profit {0:N2} of {1:N0} target. Copying stopped so it is not given back", profit, c.EvalProfitTarget), false, day);
			else
				Halt(f, string.Format("Pass target reached ({0:N2}) but still needs {1}. Locked for today", profit, string.Join(" and ", missing)), true, day);
			return true;
		}

		private void Halt(FollowerState f, string reason, bool daily, string day)
		{
			f.Config.Halted			= true;
			f.Config.HaltIsDaily	= daily;
			f.Config.HaltReason		= reason;
			f.Config.HaltDay		= day;
			FlattenFollower(f, reason);
			Log(f.Account.Name + ": HALTED - " + reason + (daily ? " (resumes next trading day)" : " (press Reset Halt to resume)"));
			bool passed = reason.StartsWith("EVALUATION PASSED");
			Alert(AlertKind.Halt, (passed ? IconOk : IconStop) + " " + f.Account.Name + (daily ? " stopped for today: " : passed ? ": " : " HALTED: ") + reason
				+ (passed ? "." : daily ? ". Positions closed, resumes next trading day." : ". Positions closed. Press Reset halt to resume."));
		}

		/// <summary>Keeps followers' positions in line with the leader's actual positions.</summary>
		/// <param name="immediate">Act now instead of waiting for the grace period.</param>
		/// <param name="act">False only records mismatches for the status column.</param>
		private void SyncAll(bool immediate, bool act)
		{
			// Leader's real positions win over our running count once they have settled.
			Dictionary<string, int> actualLeader = new Dictionary<string, int>();
			lock (leader.Positions)
				foreach (Position p in leader.Positions)
				{
					actualLeader[p.Instrument.FullName]			= Signed(p);
					leaderInstruments[p.Instrument.FullName]	= p.Instrument;
				}

			bool leaderConnected = IsConnected(leader);
			foreach (string key in leaderInstruments.Keys.ToList())
			{
				int actual;
				actualLeader.TryGetValue(key, out actual);
				if (leaderConnected)
					leaderPositions[key] = actual;
				if (leaderConnected && actual == 0)
					foreach (FollowerState f in followers)
						StopSittingOut(f, leaderInstruments[key]);
			}

			// The leader's positions cannot be trusted while it is offline: never trade on them.
			if (!leaderConnected)
				act = false;

			DateTime now = DateTime.Now;
			foreach (FollowerState f in followers)
			{
				if (!CanTrade(f))
				{
					f.MismatchSince.Clear();
					continue;
				}

				foreach (KeyValuePair<string, Instrument> pair in leaderInstruments.ToList())
				{
					Instrument instrument = MapInstrument(f, pair.Value);
					if (instrument == null)
						continue;

					string fKey		= instrument.FullName;
					int target		= TargetFor(f, instrument, leaderPositions[pair.Key]);
					int actual		= ActualPosition(f.Account, instrument);

					if (target == actual)
					{
						f.MismatchSince.Remove(fKey);
						continue;
					}

					DateTime since;
					if (!f.MismatchSince.TryGetValue(fKey, out since))
					{
						since = now;
						f.MismatchSince[fKey] = now;
					}
					if (!act || (!immediate && (now - since).TotalSeconds < settings.SyncGraceSeconds))
						continue;

					List<CopierOrder> live = copierOrders.Values
						.Where(c => c.Follower == f && !c.Done && !c.IsProtective && c.Instrument.FullName == fKey).ToList();

					// Wait for our market orders to finish, and for leader orders that are part way filled,
					// before judging the position.
					if (live.Any(c => c.IsMarket || (c.LeaderOrder != null && c.LeaderOrder.OrderState == OrderState.PartFilled)))
						continue;

					// Copies whose leader order is already finished would change the position later: cancel them first.
					List<CopierOrder> orphans = live.Where(c => c.LeaderOrder == null || IsLeaderOrderFinished(c.LeaderOrder)).ToList();
					if (orphans.Count > 0)
					{
						foreach (CopierOrder orphan in orphans)
							CancelCopy(orphan);
						continue;
					}

					f.Intended[fKey] = actual;
					if (Reduces(actual, target))
						CancelBracket(f, fKey);
					SubmitMarket(f, instrument, target - actual, "sync, was " + actual);
					f.MismatchSince.Remove(fKey);
				}
			}
		}

		private bool IsLeaderOrderFinished(Order leaderOrder)
		{
			MirrorSnapshot snapshot;
			if (mirrored.TryGetValue(leaderOrder, out snapshot) && snapshot.Terminal)
				return true;
			return IsTerminal(leaderOrder.OrderState);
		}

		private void UpdateSnapshot(FollowerState f, double equity, double dayPnl, double floor, bool connected, Standing standing)
		{
			string status;
			if (!f.Config.Enabled)				status = "Disabled";
			else if (f.Config.Halted)			status = "HALTED: " + f.Config.HaltReason;
			else if (!connected)				status = "Disconnected";
			else if (!leaderWasConnected)		status = "Leader disconnected";
			else if (f.SittingOut.Count > 0)	status = "Sitting out until leader is flat (" + string.Join(", ", f.SittingOut) + ")";
			else if (f.MismatchSince.Count > 0)	status = "Out of sync";
			else								status = "Copying";

			List<string> positions = new List<string>();
			lock (f.Account.Positions)
				foreach (Position p in f.Account.Positions)
				{
					int signed = Signed(p);
					if (signed != 0)
						positions.Add((signed > 0 ? "+" : string.Empty) + signed + " " + p.Instrument.FullName);
				}

			lock (snapshotLock)
				snapshots[f.Config] = new FollowerSnapshot
				{
					Status		= status,
					Position	= positions.Count == 0 ? "Flat" : string.Join(", ", positions),
					Equity		= equity,
					DayPnl		= dayPnl,
					Floor		= floor,
					Progress	= standing.ProgressText,
					Consistency	= standing.ConsistencyText
				};
		}
		#endregion

		#region Follower stop and target
		private bool UsesBrackets(FollowerState f)
		{
			return CopiesByPosition(f) && (f.Config.StopLossTicks > 0 || f.Config.TakeProfitTicks > 0);
		}

		/// <summary>Instruments whose stop/target need checking: everything copied to this account, plus any live bracket.</summary>
		private List<Instrument> BracketInstruments(FollowerState f)
		{
			Dictionary<string, Instrument> result = new Dictionary<string, Instrument>();
			if (UsesBrackets(f))
				foreach (Instrument instrument in f.InstrumentMap.Values)
					if (instrument != null)
						result[instrument.FullName] = instrument;
			foreach (Bracket b in f.Brackets.Values)
				result[b.Instrument.FullName] = b.Instrument;
			return result.Values.ToList();
		}

		/// <summary>
		/// Keeps one OCO stop + target on the follower's own position, sized to the whole position and
		/// priced from its average entry. They sit at the broker, so they protect the account even if
		/// NinjaTrader, the PC or the connection goes down.
		/// </summary>
		private void EnsureBracket(FollowerState f, Instrument instrument)
		{
			string key = instrument.FullName;
			Bracket b;
			if (f.Brackets.TryGetValue(key, out b))
			{
				if (b.Stop != null && b.Stop.Done)		b.Stop = null;
				if (b.Target != null && b.Target.Done)	b.Target = null;
				if (b.Stop == null && b.Target == null)
				{
					f.Brackets.Remove(key);
					b = null;
				}
			}

			double average;
			int position = ActualPosition(f.Account, instrument, out average);
			if (position == 0 || !UsesBrackets(f))
			{
				if (b != null)
					CancelBracket(f, key);
				return;
			}
			if (!IsConnected(f.Account) || average <= 0 || CancelLeftoverProtection(f, instrument))
				return;

			int side					= Math.Sign(position);
			int quantity				= Math.Abs(position);
			MasterInstrument master		= instrument.MasterInstrument;
			double stopPrice			= f.Config.StopLossTicks > 0
				? master.RoundToTickSize(average - side * f.Config.StopLossTicks * master.TickSize) : 0;
			double targetPrice			= f.Config.TakeProfitTicks > 0
				? master.RoundToTickSize(average + side * f.Config.TakeProfitTicks * master.TickSize) : 0;

			if (b != null && b.Side != side)
			{
				CancelBracket(f, key);
				b = null;
			}

			if (b == null)
			{
				// Never let an old stop/target that is still being cancelled overlap a new one.
				if (copierOrders.Values.Any(c => c.Follower == f && c.IsProtective && !c.Done && c.Instrument.FullName == key))
					return;

				string oco			= OrderTag + Guid.NewGuid().ToString("N").Substring(0, 16);
				OrderAction exit	= side > 0 ? OrderAction.Sell : OrderAction.Buy;
				List<Order> orders	= new List<Order>();
				b = new Bracket { Instrument = instrument, Side = side };
				if (stopPrice > 0)
				{
					b.Stop = CreateProtective(f, instrument, exit, OrderType.StopMarket, quantity, 0, stopPrice, oco, true);
					orders.Add(b.Stop.Order);
				}
				if (targetPrice > 0)
				{
					b.Target = CreateProtective(f, instrument, exit, OrderType.Limit, quantity, targetPrice, 0, oco, false);
					orders.Add(b.Target.Order);
				}
				if (orders.Count == 0)
					return;
				f.Brackets[key] = b;
				f.Account.Submit(orders);
				Log(string.Format("{0}: stop {1} / target {2} placed for {3} {4} (avg {5})", f.Account.Name,
					stopPrice > 0 ? stopPrice.ToString() : "-", targetPrice > 0 ? targetPrice.ToString() : "-",
					position > 0 ? "+" + position : position.ToString(), key, average));
				return;
			}

			// Follow scale-ins and changes to the ticks setting.
			UpdateLeg(f, b.Stop, quantity, stopPrice);
			UpdateLeg(f, b.Target, quantity, targetPrice);
		}

		private CopierOrder CreateProtective(FollowerState f, Instrument instrument, OrderAction action, OrderType type,
			int quantity, double limit, double stop, string oco, bool isStop)
		{
			Order order = f.Account.CreateOrder(instrument, action, type, OrderEntry.Automated, TimeInForce.Day, quantity,
				limit, stop, oco, isStop ? StopName : TargetName, NinjaTrader.Core.Globals.MaxDate, null);
			CopierOrder copy = new CopierOrder
			{
				Follower		= f,
				Order			= order,
				Instrument		= instrument,
				SignedQuantity	= action == OrderAction.Buy ? quantity : -quantity,
				IsProtective	= true,
				IsStop			= isStop
			};
			copierOrders[order] = copy;
			return copy;
		}

		private void UpdateLeg(FollowerState f, CopierOrder leg, int quantity, double price)
		{
			if (leg == null || leg.Done || price <= 0)
				return;
			Order order = leg.Order;
			if (order.OrderState != OrderState.Working && order.OrderState != OrderState.Accepted && order.OrderState != OrderState.TriggerPending)
				return;	// a change or cancel is already on its way

			double halfTick	= leg.Instrument.MasterInstrument.TickSize / 2;
			bool changed	= false;
			if (order.Quantity != quantity)
			{
				order.QuantityChanged = quantity;
				changed = true;
			}
			if (leg.IsStop && Math.Abs(order.StopPrice - price) > halfTick)
			{
				order.StopPriceChanged = price;
				changed = true;
			}
			if (!leg.IsStop && Math.Abs(order.LimitPrice - price) > halfTick)
			{
				order.LimitPriceChanged = price;
				changed = true;
			}
			if (!changed)
				return;

			leg.SignedQuantity = Math.Sign(leg.SignedQuantity) * quantity;
			f.Account.Change(new[] { order });
			Log(string.Format("{0}: {1} moved to {2} x{3} on {4}", f.Account.Name, leg.IsStop ? "stop" : "target", price, quantity, leg.Instrument.FullName));
		}

		private void CancelBracket(FollowerState f, string key)
		{
			Bracket b;
			if (!f.Brackets.TryGetValue(key, out b))
				return;
			f.Brackets.Remove(key);
			foreach (CopierOrder leg in new[] { b.Stop, b.Target })
				if (leg != null && !leg.Done && !IsTerminal(leg.Order.OrderState))
					leg.Follower.Account.Cancel(new[] { leg.Order });
		}

		/// <summary>Cancels stops/targets this copier left behind in an earlier run. Returns true while any are still live.</summary>
		private bool CancelLeftoverProtection(FollowerState f, Instrument instrument)
		{
			List<Order> leftovers = new List<Order>();
			lock (f.Account.Orders)
				foreach (Order o in f.Account.Orders)
					if ((o.Name == StopName || o.Name == TargetName) && !IsTerminal(o.OrderState)
						&& o.Instrument.FullName == instrument.FullName && !copierOrders.ContainsKey(o))
						leftovers.Add(o);
			if (leftovers.Count == 0)
				return false;
			if (leftovers.Any(o => o.OrderState != OrderState.CancelPending && o.OrderState != OrderState.CancelSubmitted))
			{
				f.Account.Cancel(leftovers);
				Log(f.Account.Name + ": replacing " + leftovers.Count + " stop/target order(s) left from an earlier run on " + instrument.FullName);
			}
			return true;
		}

		private void HandleProtectiveUpdate(CopierOrder leg, OrderState state, int filled)
		{
			FollowerState f	= leg.Follower;
			string key		= leg.Instrument.FullName;

			if (filled > leg.Filled)
			{
				int newlyFilled = filled - leg.Filled;
				leg.Filled = filled;
				AdjustIntended(f, leg.Instrument, Math.Sign(leg.SignedQuantity) * newlyFilled);
				if (f.SittingOut.Add(key))
					Log(string.Format("{0}: {1} HIT on {2}. This account sits out {2} until the leader is flat.",
						f.Account.Name, leg.IsStop ? "STOP" : "TARGET", key));
			}

			// A stop is usually rejected because price is already through it: close the position instead of leaving it unprotected.
			if (state == OrderState.Rejected && leg.IsStop)
			{
				CancelBracket(f, key);
				f.SittingOut.Add(key);
				int actual = ActualPosition(f.Account, leg.Instrument);
				if (actual != 0 && IsConnected(f.Account))
				{
					f.Intended[key] = actual;
					SubmitMarket(f, leg.Instrument, -actual, "stop rejected, closing");
				}
			}
		}
		#endregion

		#region Leader disconnect protection
		private void CheckLeaderConnection(DateTime now)
		{
			bool connected = IsConnected(leader);
			if (connected)
			{
				if (!leaderWasConnected)
				{
					leaderWasConnected	= true;
					Log("Leader " + leader.Name + " reconnected. Copying resumes; followers that were closed stay out of those trades until the leader is flat.");
					if (leaderDownAlerted)
						Alert(AlertKind.Connection, IconOk + " Leader " + leader.Name + " reconnected after " + Duration(now - leaderDownSince)
							+ ". Copying resumes" + (leaderDownHandled ? "; closed followers rejoin from the leader's next trade after it is flat." : "."));
					leaderDownHandled	= false;
					leaderDownAlerted	= false;
				}
				return;
			}

			if (leaderWasConnected)
			{
				leaderWasConnected	= false;
				leaderDownSince		= now;
				Log("LEADER " + leader.Name + " DISCONNECTED." + (settings.LeaderDisconnectSeconds > 0
					? " Followers' copied positions will be closed if it is not back within " + settings.LeaderDisconnectSeconds + " s."
					: " Leader disconnect protection is off."));
			}

			double downSeconds = (now - leaderDownSince).TotalSeconds;
			if (leaderDownHandled || settings.LeaderDisconnectSeconds <= 0 || downSeconds < settings.LeaderDisconnectSeconds)
			{
				if (!leaderDownAlerted && !leaderDownHandled && downSeconds >= AlertAfterSeconds)
				{
					leaderDownAlerted = true;
					Alert(AlertKind.Connection, IconPlug + " Leader " + leader.Name + " DISCONNECTED for " + Duration(now - leaderDownSince) + ". "
						+ (settings.LeaderDisconnectSeconds > 0
							? "Followers' copied positions will be closed at " + settings.LeaderDisconnectSeconds + " s."
							: "Disconnect protection is off: followers keep their positions."));
				}
				return;
			}

			leaderDownHandled = true;
			List<string> closed = new List<string>();
			foreach (FollowerState f in followers)
				if (CloseCopiedPositions(f, "leader disconnected"))
					closed.Add(f.Account.Name);

			leaderDownAlerted = true;
			Alert(AlertKind.Connection, IconPlug + " Leader " + leader.Name + " offline for " + Duration(now - leaderDownSince) + ". "
				+ (closed.Count > 0 ? "Closed copied positions on " + closed.Count + " follower(s): " + string.Join(", ", closed) + "."
					: "No follower had a copied position to close."));
		}

		private static string Duration(TimeSpan span)
		{
			return span.TotalMinutes >= 1 ? ((int)span.TotalMinutes) + " min " + span.Seconds + " s" : ((int)span.TotalSeconds) + " s";
		}

		private string LastKnownPosition(FollowerState f)
		{
			FollowerSnapshot snapshot;
			lock (snapshotLock)
				if (snapshots.TryGetValue(f.Config, out snapshot) && !string.IsNullOrEmpty(snapshot.Position))
					return snapshot.Position;
			return "Flat";
		}

		private void Alert(AlertKind kind, string text)
		{
			if (notifier != null)
				notifier.Notify(kind, text);
		}

		/// <summary>Closes only the instruments copied from the leader; anything else on the account is left alone. True if a position was closed.</summary>
		private bool CloseCopiedPositions(FollowerState f, string reason)
		{
			if (!IsConnected(f.Account))
			{
				Log(f.Account.Name + ": cannot close copied positions (" + reason + "), the account is disconnected too. Its broker-side stops still apply.");
				Alert(AlertKind.Connection, IconWarning + " " + f.Account.Name + ": could not close its copied position (" + reason
					+ "), it is disconnected too. Check it at the broker.");
				return false;
			}

			List<Instrument> toFlatten = new List<Instrument>();
			foreach (KeyValuePair<string, Instrument> pair in leaderInstruments.ToList())
			{
				Instrument instrument = MapInstrument(f, pair.Value);
				if (instrument == null)
					continue;
				string key = instrument.FullName;

				int leaderPosition;
				leaderPositions.TryGetValue(pair.Key, out leaderPosition);
				int actual		= ActualPosition(f.Account, instrument);
				bool hasOrders	= copierOrders.Values.Any(c => c.Follower == f && !c.Done && c.Instrument.FullName == key);
				if (actual == 0 && !hasOrders && leaderPosition == 0)
					continue;

				foreach (CopierOrder copy in copierOrders.Values.Where(c => c.Follower == f && c.Instrument.FullName == key).ToList())
					CancelCopy(copy);
				f.Brackets.Remove(key);
				f.Intended[key] = 0;
				f.SittingOut.Add(key);
				if (actual != 0)
					toFlatten.Add(instrument);
			}

			if (toFlatten.Count == 0)
				return false;
			f.Account.Flatten(toFlatten);
			Log(f.Account.Name + ": closed " + string.Join(", ", toFlatten.Select(i => i.FullName)) + " (" + reason + ")");
			return true;
		}
		#endregion

		#region Helpers
		private bool CopiesByPosition(FollowerState f)
		{
			return settings.Mode == CopyMode.Executions || f.Config.Invert;
		}

		private bool CanTrade(FollowerState f)
		{
			return f.Config.Enabled && !f.Config.Halted && IsConnected(f.Account);
		}

		private static bool IsConnected(Account account)
		{
			return account.Connection != null && account.Connection.Status == ConnectionStatus.Connected;
		}

		private int TargetPosition(FollowerState f, int leaderPosition)
		{
			int target = (int)Math.Round(leaderPosition * f.Config.Ratio, MidpointRounding.AwayFromZero);
			if (f.Config.Invert)
				target = -target;
			if (f.Config.MaxContracts > 0)
				target = Math.Max(-f.Config.MaxContracts, Math.Min(f.Config.MaxContracts, target));
			return target;
		}

		/// <summary>Target position, or flat while the account is sitting out that instrument.</summary>
		private int TargetFor(FollowerState f, Instrument followerInstrument, int leaderPosition)
		{
			return f.SittingOut.Contains(followerInstrument.FullName) ? 0 : TargetPosition(f, leaderPosition);
		}

		/// <summary>True when going from current to target closes, reduces or reverses the position.</summary>
		private static bool Reduces(int current, int target)
		{
			return current != 0 && (target == 0 || Math.Sign(target) != Math.Sign(current) || Math.Abs(target) < Math.Abs(current));
		}

		private int ScaleQuantity(FollowerState f, int leaderQuantity)
		{
			if (leaderQuantity <= 0 || f.Config.Ratio <= 0)
				return 0;
			int quantity = Math.Max(1, (int)Math.Round(leaderQuantity * f.Config.Ratio, MidpointRounding.AwayFromZero));
			if (f.Config.MaxContracts > 0)
				quantity = Math.Min(quantity, f.Config.MaxContracts);
			return quantity;
		}

		private int GetIntended(FollowerState f, Instrument instrument)
		{
			int value;
			if (!f.Intended.TryGetValue(instrument.FullName, out value))
			{
				value = ActualPosition(f.Account, instrument);
				f.Intended[instrument.FullName] = value;
			}
			return value;
		}

		private void AdjustIntended(FollowerState f, Instrument instrument, int delta)
		{
			f.Intended[instrument.FullName] = GetIntended(f, instrument) + delta;
		}

		/// <summary>The follower's instrument for a leader instrument, applying its symbol map (e.g. NQ 12-26 to MNQ 12-26).</summary>
		private Instrument MapInstrument(FollowerState f, Instrument leaderInstrument)
		{
			Instrument result;
			if (f.InstrumentMap.TryGetValue(leaderInstrument.FullName, out result))
				return result;

			result = leaderInstrument;
			string master = leaderInstrument.MasterInstrument.Name;
			string mapped;
			if (f.SymbolMap.TryGetValue(master, out mapped))
			{
				string full		= leaderInstrument.FullName;
				string suffix	= full.Length > master.Length ? full.Substring(master.Length) : string.Empty;
				result			= Instrument.GetInstrument(mapped + suffix);
				if (result == null)
					Log(f.Account.Name + ": could not find instrument " + mapped + suffix + ", " + full + " is not copied to this account.");
			}
			f.InstrumentMap[leaderInstrument.FullName] = result;
			return result;
		}

		private static int ActualPosition(Account account, Instrument instrument)
		{
			double average;
			return ActualPosition(account, instrument, out average);
		}

		private static int ActualPosition(Account account, Instrument instrument, out double averagePrice)
		{
			averagePrice = 0;
			lock (account.Positions)
				foreach (Position p in account.Positions)
					if (p.Instrument.FullName == instrument.FullName)
					{
						averagePrice = p.AveragePrice;
						return Signed(p);
					}
			return 0;
		}

		private static int Signed(Position p)
		{
			if (p.MarketPosition == MarketPosition.Long)	return p.Quantity;
			if (p.MarketPosition == MarketPosition.Short)	return -p.Quantity;
			return 0;
		}

		private static bool IsTerminal(OrderState state)
		{
			return state == OrderState.Filled || state == OrderState.Cancelled || state == OrderState.Rejected || state == OrderState.Unknown;
		}

		private static List<Instrument> InstrumentsInUse(Account account)
		{
			Dictionary<string, Instrument> result = new Dictionary<string, Instrument>();
			lock (account.Positions)
				foreach (Position p in account.Positions)
					if (p.MarketPosition != MarketPosition.Flat)
						result[p.Instrument.FullName] = p.Instrument;
			lock (account.Orders)
				foreach (Order o in account.Orders)
					if (!IsTerminal(o.OrderState))
						result[o.Instrument.FullName] = o.Instrument;
			return result.Values.ToList();
		}

		public static Account FindAccount(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
				return null;
			lock (Account.All)
				return Account.All.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
		}

		public static List<string> AccountNames()
		{
			lock (Account.All)
				return Account.All.Select(a => a.Name).OrderBy(n => n).ToList();
		}

		private void Log(string message)
		{
			try
			{
				logQueue.Add(message);
			}
			catch (InvalidOperationException)
			{
				WriteLogLine(message);	// logger already closed
			}
		}

		private void LogLoop()
		{
			foreach (string message in logQueue.GetConsumingEnumerable())
				WriteLogLine(message);
		}

		private void WriteLogLine(string message)
		{
			try
			{
				SettingsStore.WriteLog(message);
				Action<string> handler = LogMessage;
				if (handler != null)
					handler(message);
			}
			catch
			{
				// Logging must never break trading.
			}
		}
		#endregion
	}
}

// ==========================================================================================
// CopyTraderWindow.cs
// ==========================================================================================
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>The copier window. Built in code so the add-on is plain .cs files with no XAML to import.</summary>
	public class CopyTraderWindow : NTWindow
	{
		private const int MaxLogLines = 500;

		private readonly CopierSettings					settings;
		private readonly ObservableCollection<string>	accountNames	= new ObservableCollection<string>();
		private readonly ObservableCollection<string>	logLines		= new ObservableCollection<string>();
		private readonly DispatcherTimer				refreshTimer;
		private readonly List<UIElement>				lockedWhileRunning = new List<UIElement>();

		private DataGrid				grid;
		private DataGridComboBoxColumn	accountColumn;
		private Button					startButton;
		private FollowerConfig			copiedRules;
		private TextBlock				statusText;
		private ListBox					logList;

		public CopyTraderWindow()
		{
			settings	= CopyTraderHost.Settings;
			Caption		= "Prop Copy Trader";
			Width		= 1400;
			Height		= 720;

			RefreshAccounts();
			Content = BuildLayout();

			CopyTraderHost.LogMessage += OnLog;
			refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
			refreshTimer.Tick += delegate { RefreshStats(); };
			refreshTimer.Start();

			Closed += OnClosed;
			UpdateRunningState();
		}

		#region Layout
		private UIElement BuildLayout()
		{
			Grid root = new Grid { Margin = new Thickness(8) };
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(170) });

			AddRow(root, 0, BuildLeaderBar());
			AddRow(root, 1, BuildOptionsBar());
			AddRow(root, 2, BuildTelegramBar());
			AddRow(root, 3, BuildGrid());
			AddRow(root, 4, BuildButtonBar());

			logList = new ListBox { ItemsSource = logLines, Margin = new Thickness(0, 6, 0, 0), FontFamily = new FontFamily("Consolas") };
			AddRow(root, 5, logList);
			return root;
		}

		private static void AddRow(Grid grid, int row, UIElement element)
		{
			Grid.SetRow(element, row);
			grid.Children.Add(element);
		}

		private UIElement BuildLeaderBar()
		{
			StackPanel bar = Bar();

			bar.Children.Add(Label("Leader account:"));
			ComboBox leader = new ComboBox { ItemsSource = accountNames, Width = 200, Margin = new Thickness(4, 0, 16, 0) };
			leader.SetBinding(ComboBox.SelectedItemProperty, new Binding("LeaderAccountName") { Source = settings, Mode = BindingMode.TwoWay });
			leader.DropDownOpened += delegate { RefreshAccounts(); };
			bar.Children.Add(leader);
			lockedWhileRunning.Add(leader);

			bar.Children.Add(Label("Copy mode:"));
			ComboBox mode = new ComboBox { ItemsSource = Enum.GetValues(typeof(CopyMode)), Width = 110, Margin = new Thickness(4, 0, 16, 0) };
			mode.SetBinding(ComboBox.SelectedItemProperty, new Binding("Mode") { Source = settings, Mode = BindingMode.TwoWay });
			mode.ToolTip = "Executions: followers mirror the leader's position with market orders on every leader fill (most robust).\n"
				+ "Orders: leader orders (limit, stop, brackets) are mirrored with their prices, changes and cancels.";
			bar.Children.Add(mode);
			lockedWhileRunning.Add(mode);

			startButton = new Button { Width = 120, Height = 28, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 16, 0) };
			startButton.Click += OnStartStop;
			bar.Children.Add(startButton);

			statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold };
			bar.Children.Add(statusText);
			return bar;
		}

		private UIElement BuildOptionsBar()
		{
			StackPanel bar = Bar();

			CheckBox autoSync = new CheckBox { Content = "Auto-sync positions", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
				ToolTip = "If a follower's position stays different from the leader's (scaled) position, correct it with a market order." };
			autoSync.SetBinding(CheckBox.IsCheckedProperty, new Binding("AutoSync") { Source = settings, Mode = BindingMode.TwoWay });
			bar.Children.Add(autoSync);

			bar.Children.Add(Label("after (s):"));
			bar.Children.Add(BoundTextBox("SyncGraceSeconds", 40, "Seconds a mismatch must last before auto-sync acts."));

			CheckBox syncOnStart = new CheckBox { Content = "Sync on start", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
				ToolTip = "When you press Start, immediately put followers into the leader's open positions." };
			syncOnStart.SetBinding(CheckBox.IsCheckedProperty, new Binding("SyncOnStart") { Source = settings, Mode = BindingMode.TwoWay });
			bar.Children.Add(syncOnStart);
			lockedWhileRunning.Add(syncOnStart);

			bar.Children.Add(Label("Auto-flatten at (HH:mm):"));
			bar.Children.Add(BoundTextBox("AutoFlattenTime", 60, "Local time to flatten every follower and pause until the next session. Empty = off."));

			bar.Children.Add(Label("Close followers if leader offline for (s):"));
			bar.Children.Add(BoundTextBox("LeaderDisconnectSeconds", 40,
				"If the leader account loses its connection this long, close the followers' copied positions. They stay out of those trades until the leader is flat. 0 = off."));

			bar.Children.Add(Label("New day at (HH:mm):"));
			bar.Children.Add(BoundTextBox("SessionResetTime", 60, "Local time when a new trading day starts (daily limits reset). CME: 17:00 Central."));
			return bar;
		}

		private UIElement BuildTelegramBar()
		{
			StackPanel bar = Bar();

			bar.Children.Add(BoundCheckBox("Telegram alerts", "TelegramEnabled", "Send alerts to your phone through a Telegram bot."));

			bar.Children.Add(Label("Bot token:"));
			PasswordBox token = new PasswordBox
			{
				Width			= 170,
				Margin			= new Thickness(0, 0, 12, 0),
				Password		= settings.TelegramBotToken,
				VerticalContentAlignment = VerticalAlignment.Center,
				ToolTip			= "From @BotFather, e.g. 123456789:AA... Hidden here, but saved in settings.xml in plain text."
			};
			token.PasswordChanged += delegate { settings.TelegramBotToken = token.Password; };
			bar.Children.Add(token);

			bar.Children.Add(Label("Chat ID:"));
			bar.Children.Add(BoundTextBox("TelegramChatId", 110, "Your chat ID, or a group's (starts with -). See the README for how to find it."));

			bar.Children.Add(Label("Send:"));
			bar.Children.Add(BoundCheckBox("Halts", "TelegramHalts", "Risk halts, daily stops, consistency caps, evaluation passed."));
			bar.Children.Add(BoundCheckBox("Disconnects", "TelegramDisconnects",
				"Leader or follower down for 10 s or more, reconnects, positions closed because the leader went offline, copier start/stop."));
			bar.Children.Add(BoundCheckBox("Rejected orders", "TelegramRejects", "Any order rejected on a follower account."));

			Button test = ActionButton("Send test", "Send a test message now.");
			test.Click += delegate
			{
				CopyTraderHost.Save();
				CopyTraderHost.Telegram.SendTest();
				AddLog("Sending a Telegram test message...");
			};
			bar.Children.Add(test);
			return bar;
		}

		private CheckBox BoundCheckBox(string text, string path, string tooltip)
		{
			CheckBox box = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = tooltip };
			box.SetBinding(CheckBox.IsCheckedProperty, new Binding(path) { Source = settings, Mode = BindingMode.TwoWay });
			return box;
		}

		private UIElement BuildGrid()
		{
			grid = new DataGrid
			{
				ItemsSource				= settings.Followers,
				AutoGenerateColumns		= false,
				CanUserAddRows			= false,
				CanUserDeleteRows		= false,
				SelectionMode			= DataGridSelectionMode.Extended,
				HeadersVisibility		= DataGridHeadersVisibility.Column,
				RowHeight				= 24,
				FrozenColumnCount		= 2,	// keep On + account visible while scrolling sideways
				Margin					= new Thickness(0, 6, 0, 0)
			};

			grid.Columns.Add(CheckColumn("On", "Enabled", "Copy to this account."));

			accountColumn = new DataGridComboBoxColumn
			{
				Header				= "Follower account",
				ItemsSource			= accountNames,
				SelectedItemBinding	= new Binding("AccountName") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width				= 170
			};
			grid.Columns.Add(accountColumn);

			grid.Columns.Add(TextColumn("Ratio", "Ratio", 55, false, null, "Size multiplier. 1 = same size, 0.5 = half, 10 = NQ to MNQ equivalent."));
			grid.Columns.Add(CheckColumn("Invert", "Invert", "Trade the opposite direction of the leader."));
			grid.Columns.Add(TextColumn("Max qty", "MaxContracts", 60, false, null, "Largest position allowed. 0 = no cap."));
			grid.Columns.Add(TextColumn("Symbol map", "SymbolMap", 110, false, null, "e.g. NQ=MNQ; ES=MES. Empty = same instrument."));
			grid.Columns.Add(TextColumn("Stop ticks", "StopLossTicks", 70, false, null,
				"This account's own stop, in ticks from its average entry, held at the broker. 0 = none. Executions mode."));
			grid.Columns.Add(TextColumn("Target ticks", "TakeProfitTicks", 75, false, null,
				"This account's own profit target, in ticks from its average entry. 0 = none. Executions mode."));
			grid.Columns.Add(TextColumn("Daily loss", "DailyLossLimit", 75, false, "N0", "Flatten and stop for the day at this loss. 0 = off."));
			grid.Columns.Add(TextColumn("Profit target", "DailyProfitTarget", 80, false, "N0", "Flatten and stop for the day at this profit. 0 = off."));

			grid.Columns.Add(new DataGridComboBoxColumn
			{
				Header				= "Trailing",
				ItemsSource			= Enum.GetValues(typeof(TrailingMode)),
				SelectedItemBinding	= new Binding("TrailingMode") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width				= 85
			});
			grid.Columns.Add(TextColumn("Trail DD", "TrailingDrawdown", 70, false, "N0", "Trailing drawdown amount, e.g. 2500."));
			grid.Columns.Add(TextColumn("Stop trail at", "DrawdownLockLevel", 85, false, "N0", "Floor stops trailing at this balance (e.g. start balance + 100). 0 = never."));
			grid.Columns.Add(TextColumn("Buffer", "SafetyBuffer", 55, false, "N0", "Act this many dollars before a limit is hit."));
			grid.Columns.Add(TextColumn("High water", "HighWaterMark", 85, false, "N2", "Peak balance used for the trailing drawdown. Set it to match your prop firm dashboard."));

			grid.Columns.Add(TextColumn("Start bal", "StartingBalance", 80, false, "N0",
				"Balance profit is measured from: the evaluation's start balance, or the balance after your last payout."));
			grid.Columns.Add(TextColumn("Pass target", "EvalProfitTarget", 80, false, "N0",
				"Evaluation profit target, e.g. 3000. When reached on a green day the account is locked so the profit is not given back. 0 = off."));
			grid.Columns.Add(TextColumn("Min days", "MinTradingDays", 60, false, null, "Trading days the firm requires to pass. 0 = none."));
			grid.Columns.Add(TextColumn("Days", "TradingDays", 45, false, null, "Days traded so far (counted from copied fills). Edit to match the firm."));
			grid.Columns.Add(TextColumn("Consist. %", "ConsistencyPercent", 70, false, null,
				"Largest share of profit one day may make, e.g. 30 or 50. 0 = off."));
			grid.Columns.Add(new DataGridComboBoxColumn
			{
				Header				= "Consist. of",
				ItemsSource			= Enum.GetValues(typeof(ConsistencyBasis)),
				SelectedItemBinding	= new Binding("ConsistencyBasis") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width				= 95
			});
			grid.Columns.Add(CheckColumn("Cap day", "CapDayForConsistency",
				"Flatten and stop for the day before today's profit breaks the consistency rule."));
			grid.Columns.Add(TextColumn("Best day", "BestDayPnl", 75, false, "N2", "Best closed day this period. Edit to match the firm's dashboard."));

			grid.Columns.Add(TextColumn("Equity", "DisplayEquity", 85, true, "N2", null));
			grid.Columns.Add(TextColumn("Day P&L", "DisplayDayPnl", 75, true, "N2", null));
			grid.Columns.Add(TextColumn("DD floor", "DisplayFloor", 85, true, "N2", "Liquidation floor from the trailing drawdown."));
			grid.Columns.Add(TextColumn("Pass progress", "DisplayProgress", 150, true, null, "Profit since Start bal against the pass target."));
			grid.Columns.Add(TextColumn("Consistency", "DisplayConsistency", 210, true, null, "Best day against the consistency rule."));
			grid.Columns.Add(TextColumn("Position", "DisplayPosition", 120, true, null, null));
			grid.Columns.Add(new DataGridTextColumn
			{
				Header		= "Status",
				Binding		= new Binding("DisplayStatus"),
				IsReadOnly	= true,
				Width		= new DataGridLength(1, DataGridLengthUnitType.Star),
				MinWidth	= 160
			});
			grid.ContextMenu = BuildContextMenu();
			return grid;
		}

		private UIElement BuildButtonBar()
		{
			StackPanel bar = Bar();
			bar.Margin = new Thickness(0, 6, 0, 0);

			Button addMany = ActionButton("Add accounts...", "Pick many follower accounts at once, with a name filter (e.g. PA- or 50K).");
			addMany.Click += OnAddAccounts;
			bar.Children.Add(addMany);
			lockedWhileRunning.Add(addMany);

			Button add = ActionButton("Add row", "Add one empty follower row.");
			add.Click += delegate
			{
				settings.Followers.Add(new FollowerConfig());
				grid.SelectedIndex = settings.Followers.Count - 1;
			};
			bar.Children.Add(add);
			lockedWhileRunning.Add(add);

			Button remove = ActionButton("Remove selected", "Remove the selected follower rows (Ctrl/Shift-click to select several).");
			remove.Click += OnRemoveSelected;
			bar.Children.Add(remove);
			lockedWhileRunning.Add(remove);

			Button copy = ActionButton("Copy rules", "Remember the selected row's ratio and risk rules.");
			copy.Click += OnCopyRules;
			bar.Children.Add(copy);

			Button paste = ActionButton("Paste rules", "Apply the copied rules to every selected row (Ctrl+A selects all).");
			paste.Click += OnPasteRules;
			bar.Children.Add(paste);

			Button resetHalt = ActionButton("Reset halt", "Allow copying again to the selected followers after a risk halt.");
			resetHalt.Click += OnResetHalt;
			bar.Children.Add(resetHalt);

			Button sync = ActionButton("Sync now", "Bring every follower into line with the leader's open positions now.");
			sync.Click += delegate
			{
				if (CopyTraderHost.IsRunning)
					CopyTraderHost.Engine.SyncNow();
				else
					AddLog("Start the copier first.");
			};
			bar.Children.Add(sync);

			Button flatten = ActionButton("FLATTEN FOLLOWERS", "Close every position and cancel every working order on all follower accounts.");
			flatten.Foreground = Brushes.OrangeRed;
			flatten.FontWeight = FontWeights.Bold;
			flatten.Click += OnFlattenAll;
			bar.Children.Add(flatten);

			Button save = ActionButton("Save", "Save settings now (they are also saved on Start, Stop and when the window closes).");
			save.Click += delegate
			{
				CopyTraderHost.Save();
				AddLog("Settings saved to " + SettingsStore.Folder);
			};
			bar.Children.Add(save);
			return bar;
		}

		private static StackPanel Bar()
		{
			return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
		}

		private static TextBlock Label(string text)
		{
			return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
		}

		private TextBox BoundTextBox(string path, double width, string tooltip)
		{
			TextBox box = new TextBox { Width = width, Margin = new Thickness(0, 0, 16, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = tooltip };
			box.SetBinding(TextBox.TextProperty, new Binding(path) { Source = settings, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
			return box;
		}

		private static Button ActionButton(string text, string tooltip)
		{
			return new Button { Content = text, ToolTip = tooltip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0) };
		}

		private static DataGridCheckBoxColumn CheckColumn(string header, string path, string tooltip)
		{
			DataGridCheckBoxColumn column = new DataGridCheckBoxColumn
			{
				Header	= header,
				Binding	= new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width	= 50
			};
			SetHeaderTooltip(column, tooltip);
			return column;
		}

		private static DataGridTextColumn TextColumn(string header, string path, double width, bool readOnly, string format, string tooltip)
		{
			Binding binding = new Binding(path) { Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay };
			if (format != null)
				binding.StringFormat = format;
			DataGridTextColumn column = new DataGridTextColumn { Header = header, Binding = binding, IsReadOnly = readOnly, Width = width };
			SetHeaderTooltip(column, tooltip);
			return column;
		}

		private static void SetHeaderTooltip(DataGridColumn column, string tooltip)
		{
			if (string.IsNullOrEmpty(tooltip))
				return;
			Style style = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
			style.Setters.Add(new Setter(ToolTipProperty, tooltip));
			column.HeaderStyle = style;
		}
		#endregion

		#region Actions
		private void OnStartStop(object sender, RoutedEventArgs e)
		{
			grid.CommitEdit(DataGridEditingUnit.Row, true);

			if (CopyTraderHost.IsRunning)
			{
				CopyTraderHost.Stop();
			}
			else
			{
				string warning = Validate();
				if (warning != null)
				{
					AddLog(warning);
					return;
				}
				string error = CopyTraderHost.Start();
				if (error != null)
					AddLog("Could not start: " + error);
			}
			UpdateRunningState();
		}

		/// <summary>Catches settings that would make the copier trade in a way you did not intend.</summary>
		private string Validate()
		{
			foreach (FollowerConfig f in settings.Followers)
			{
				if (!f.Enabled || string.IsNullOrWhiteSpace(f.AccountName))
					continue;
				if (f.Ratio <= 0)
					return f.AccountName + ": ratio must be above 0.";
				if (f.TrailingMode != TrailingMode.None && f.TrailingDrawdown <= 0)
					return f.AccountName + ": set Trail DD, or set Trailing to None.";
				if (f.EvalProfitTarget > 0 && f.StartingBalance <= 0)
					return f.AccountName + ": set Start bal so the pass target can be measured.";
				if (f.ConsistencyPercent > 0 && f.ConsistencyBasis == ConsistencyBasis.TotalProfit && f.StartingBalance <= 0)
					return f.AccountName + ": set Start bal so the consistency rule can be measured.";
				if (f.ConsistencyPercent > 0 && f.ConsistencyBasis == ConsistencyBasis.ProfitTarget && f.EvalProfitTarget <= 0)
					return f.AccountName + ": set Pass target, or measure consistency against TotalProfit.";
			}
			return null;
		}

		private ContextMenu BuildContextMenu()
		{
			ContextMenu menu = new ContextMenu();
			menu.Items.Add(MakeMenuItem("Turn on selected", delegate { SetEnabled(true); }));
			menu.Items.Add(MakeMenuItem("Turn off selected", delegate { SetEnabled(false); }));
			menu.Items.Add(new Separator());
			menu.Items.Add(MakeMenuItem("Copy rules", OnCopyRules));
			menu.Items.Add(MakeMenuItem("Paste rules to selected", OnPasteRules));
			menu.Items.Add(new Separator());
			menu.Items.Add(MakeMenuItem("Reset halt on selected", OnResetHalt));
			menu.Items.Add(MakeMenuItem("Start new period on selected (after a payout)", OnNewPeriod));
			menu.Items.Add(MakeMenuItem("Select all", delegate { grid.SelectAll(); }));
			return menu;
		}

		private static MenuItem MakeMenuItem(string header, RoutedEventHandler click)
		{
			MenuItem item = new MenuItem { Header = header };
			item.Click += click;
			return item;
		}

		private List<FollowerConfig> SelectedFollowers()
		{
			return grid.SelectedItems.OfType<FollowerConfig>().ToList();
		}

		private void OnNewPeriod(object sender, RoutedEventArgs e)
		{
			List<FollowerConfig> targets = SelectedFollowers();
			if (targets.Count == 0)
				return;
			if (MessageBox.Show(this, "Start a new profit period on " + targets.Count + " follower(s)?\n\n"
					+ "Start bal becomes the current equity, and Best day and Days go back to 0.", "New period",
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			foreach (FollowerConfig f in targets)
			{
				f.StartNewPeriod(f.DisplayEquity);
				AddLog(f.AccountName + ": new period from " + f.StartingBalance.ToString("N2")
					+ (f.DisplayEquity > 0 ? string.Empty : " (equity not known yet, Start bal unchanged)"));
			}
			CopyTraderHost.Save();
		}

		private void OnAddAccounts(object sender, RoutedEventArgs e)
		{
			RefreshAccounts();
			HashSet<string> taken = new HashSet<string>(settings.Followers.Select(f => f.AccountName), StringComparer.OrdinalIgnoreCase);
			taken.Add(settings.LeaderAccountName);
			List<string> available = accountNames.Where(n => !taken.Contains(n)).OrderBy(n => n).ToList();
			if (available.Count == 0)
			{
				AddLog("Every connected account is already the leader or a follower.");
				return;
			}

			FollowerConfig template = grid.SelectedItem as FollowerConfig;
			string templateName = template == null ? null
				: string.IsNullOrWhiteSpace(template.AccountName) ? "the selected row" : template.AccountName;

			AddAccountsWindow dialog = new AddAccountsWindow(available, templateName) { Owner = this };
			if (dialog.ShowDialog() != true || dialog.SelectedAccounts.Count == 0)
				return;

			foreach (string name in dialog.SelectedAccounts)
			{
				FollowerConfig follower = new FollowerConfig { AccountName = name };
				if (template != null && dialog.CopyRulesFromTemplate)
					follower.CopyRulesFrom(template);
				settings.Followers.Add(follower);
			}
			CopyTraderHost.Save();
			AddLog("Added " + dialog.SelectedAccounts.Count + " follower(s)"
				+ (template != null && dialog.CopyRulesFromTemplate ? " with the rules of " + templateName : string.Empty)
				+ ". Check High water on each before starting.");
		}

		private void OnRemoveSelected(object sender, RoutedEventArgs e)
		{
			List<FollowerConfig> selected = SelectedFollowers();
			if (selected.Count == 0)
				return;
			if (selected.Count > 1 && MessageBox.Show(this, "Remove " + selected.Count + " follower rows?", "Remove followers",
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			foreach (FollowerConfig f in selected)
				settings.Followers.Remove(f);
		}

		private void OnCopyRules(object sender, RoutedEventArgs e)
		{
			FollowerConfig source = grid.SelectedItem as FollowerConfig;
			if (source == null)
			{
				AddLog("Select the row whose rules you want to copy.");
				return;
			}
			grid.CommitEdit(DataGridEditingUnit.Row, true);
			copiedRules = new FollowerConfig();
			copiedRules.CopyRulesFrom(source);
			AddLog("Rules copied from " + source.AccountName + ". Select rows (Ctrl+A for all) and press Paste rules.");
		}

		private void OnPasteRules(object sender, RoutedEventArgs e)
		{
			if (copiedRules == null)
			{
				AddLog("Press Copy rules on a row first.");
				return;
			}
			List<FollowerConfig> targets = SelectedFollowers();
			if (targets.Count == 0)
				return;
			if (MessageBox.Show(this, "Apply the copied ratio and risk rules to " + targets.Count + " follower(s)?\n\n"
					+ "Account, on/off, high water, halt state, days traded and best day are kept.", "Paste rules",
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			foreach (FollowerConfig f in targets)
				f.CopyRulesFrom(copiedRules);
			CopyTraderHost.Save();
			AddLog("Rules applied to " + targets.Count + " follower(s).");
		}

		private void SetEnabled(bool enabled)
		{
			List<FollowerConfig> targets = SelectedFollowers();
			foreach (FollowerConfig f in targets)
				f.Enabled = enabled;
			AddLog((enabled ? "Turned on " : "Turned off ") + targets.Count + " follower(s).");
		}

		private void OnResetHalt(object sender, RoutedEventArgs e)
		{
			List<FollowerConfig> halted = SelectedFollowers().Where(f => f.Halted).ToList();
			if (halted.Count == 0)
			{
				AddLog("Select the halted follower rows first.");
				return;
			}
			foreach (FollowerConfig f in halted)
			{
				string reason = f.HaltReason;
				f.ClearHalt();
				AddLog(f.AccountName + ": halt cleared (" + reason + "). Copying resumes with the next leader trade.");
			}
			CopyTraderHost.Save();
		}

		private void OnFlattenAll(object sender, RoutedEventArgs e)
		{
			MessageBoxResult answer = MessageBox.Show(this,
				"Close every position and cancel every working order on all follower accounts?\n\nThe leader account is not touched.",
				"Flatten followers", MessageBoxButton.YesNo, MessageBoxImage.Warning);
			if (answer != MessageBoxResult.Yes)
				return;

			if (CopyTraderHost.IsRunning)
				CopyTraderHost.Engine.FlattenAll("Flatten button");
			else
				CopyEngine.FlattenAccounts(settings.Followers.Select(f => f.AccountName).Where(n => !string.IsNullOrWhiteSpace(n)).ToList(), AddLog);
		}

		private void UpdateRunningState()
		{
			bool running = CopyTraderHost.IsRunning;
			startButton.Content		= running ? "STOP" : "START";
			startButton.Foreground	= running ? Brushes.OrangeRed : Brushes.LimeGreen;
			statusText.Text			= (running ? "Copying from " + settings.LeaderAccountName : "Stopped") + "   |   " + FollowerSummary();
			statusText.Foreground	= running ? Brushes.LimeGreen : Brushes.Gray;
			accountColumn.IsReadOnly = running;
			foreach (UIElement element in lockedWhileRunning)
				element.IsEnabled = !running;
		}
		#endregion

		private string FollowerSummary()
		{
			int total	= settings.Followers.Count(f => !string.IsNullOrWhiteSpace(f.AccountName));
			int on		= settings.Followers.Count(f => f.Enabled && !string.IsNullOrWhiteSpace(f.AccountName));
			int halted	= settings.Followers.Count(f => f.Halted);
			return total + " followers, " + on + " on" + (halted > 0 ? ", " + halted + " halted" : string.Empty);
		}

		#region Refresh
		private void RefreshAccounts()
		{
			List<string> names = CopyEngine.AccountNames();
			foreach (string name in names)
				if (!accountNames.Contains(name))
					accountNames.Add(name);
		}

		private void RefreshStats()
		{
			if (startButton != null)
				UpdateRunningState();

			Dictionary<FollowerConfig, FollowerSnapshot> snapshots = CopyTraderHost.IsRunning
				? CopyTraderHost.Engine.GetSnapshots()
				: new Dictionary<FollowerConfig, FollowerSnapshot>();

			foreach (FollowerConfig f in settings.Followers)
			{
				FollowerSnapshot s;
				if (snapshots.TryGetValue(f, out s))
				{
					f.DisplayStatus		= s.Status;
					f.DisplayPosition	= s.Position;
					f.DisplayEquity		= s.Equity;
					f.DisplayDayPnl		= s.DayPnl;
					f.DisplayFloor		= s.Floor;
					f.DisplayProgress	= s.Progress;
					f.DisplayConsistency = s.Consistency;
				}
				else
				{
					f.DisplayStatus = f.Halted ? "HALTED: " + f.HaltReason
						: CopyTraderHost.IsRunning ? "Not copying (account not found at Start)" : "Stopped";
				}
			}
		}

		private void OnLog(string message)
		{
			Dispatcher.BeginInvoke(new Action(() => AddLog(message)));
		}

		private void AddLog(string message)
		{
			logLines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + message);
			while (logLines.Count > MaxLogLines)
				logLines.RemoveAt(0);
			logList.ScrollIntoView(logLines[logLines.Count - 1]);
		}

		private void OnClosed(object sender, EventArgs e)
		{
			refreshTimer.Stop();
			CopyTraderHost.LogMessage -= OnLog;
			grid.CommitEdit(DataGridEditingUnit.Row, true);
			CopyTraderHost.Save();
			if (CopyTraderHost.IsRunning)
				CopyTraderHost.RaiseLog("Window closed, copying continues in the background. Reopen from New > Prop Copy Trader to stop it.");
		}
		#endregion
	}
}

// ==========================================================================================
// AddAccountsWindow.cs
// ==========================================================================================
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>One account in the Add accounts list.</summary>
	public class AccountChoice : NotifyBase
	{
		private bool isChecked;
		public string Name { get; set; }
		public bool IsChecked { get { return isChecked; } set { SetField(ref isChecked, value); } }
	}

	/// <summary>Picks many follower accounts at once, with a filter such as "PA-" or "50K".</summary>
	public class AddAccountsWindow : NTWindow
	{
		private readonly ObservableCollection<AccountChoice>	choices = new ObservableCollection<AccountChoice>();
		private readonly ICollectionView						view;
		private readonly TextBox								filterBox;
		private readonly TextBlock								countText;
		private readonly CheckBox								copyRules;

		/// <summary>Accounts the user ticked, in name order. Empty if cancelled.</summary>
		public List<string> SelectedAccounts { get; private set; }

		/// <summary>True when new rows should take the rules of the row selected in the main window.</summary>
		public bool CopyRulesFromTemplate { get { return copyRules.IsChecked == true; } }

		/// <param name="available">Accounts that are not already the leader or a follower.</param>
		/// <param name="templateName">Account name of the selected row, or null when no row is selected.</param>
		public AddAccountsWindow(IEnumerable<string> available, string templateName)
		{
			Caption				= "Add follower accounts";
			Width				= 420;
			Height				= 560;
			SelectedAccounts	= new List<string>();

			foreach (string name in available)
				choices.Add(new AccountChoice { Name = name });
			foreach (AccountChoice choice in choices)
				choice.PropertyChanged += delegate { UpdateCount(); };

			view		= CollectionViewSource.GetDefaultView(choices);
			view.Filter	= Matches;

			Grid root = new Grid { Margin = new Thickness(8) };
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			// Row 0: filter
			DockPanel filterRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
			TextBlock filterLabel = new TextBlock { Text = "Filter:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
			DockPanel.SetDock(filterLabel, Dock.Left);
			filterRow.Children.Add(filterLabel);
			filterBox = new TextBox { ToolTip = "Show only accounts whose name contains this text, e.g. PA- or 50K. Separate several with spaces." };
			filterBox.TextChanged += delegate { view.Refresh(); };
			filterRow.Children.Add(filterBox);
			Grid.SetRow(filterRow, 0);
			root.Children.Add(filterRow);

			// Row 1: select / clear
			StackPanel selectRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
			Button selectShown = SmallButton("Tick all shown");
			selectShown.Click += delegate { SetShown(true); };
			Button clearShown = SmallButton("Untick all shown");
			clearShown.Click += delegate { SetShown(false); };
			countText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
			selectRow.Children.Add(selectShown);
			selectRow.Children.Add(clearShown);
			selectRow.Children.Add(countText);
			Grid.SetRow(selectRow, 1);
			root.Children.Add(selectRow);

			// Row 2: the account list
			ListBox list = new ListBox { ItemsSource = view };
			FrameworkElementFactory box = new FrameworkElementFactory(typeof(CheckBox));
			box.SetBinding(CheckBox.IsCheckedProperty, new Binding("IsChecked") { Mode = BindingMode.TwoWay });
			box.SetBinding(ContentControl.ContentProperty, new Binding("Name"));
			list.ItemTemplate = new DataTemplate { VisualTree = box };
			Grid.SetRow(list, 2);
			root.Children.Add(list);

			// Row 3: template option
			copyRules = new CheckBox
			{
				Margin		= new Thickness(0, 6, 0, 0),
				IsEnabled	= templateName != null,
				IsChecked	= templateName != null,
				Content		= templateName != null
					? "Copy ratio and risk rules from " + templateName
					: "Select a row first to copy its rules to the new accounts"
			};
			Grid.SetRow(copyRules, 3);
			root.Children.Add(copyRules);

			// Row 4: OK / Cancel
			StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
			Button ok = SmallButton("Add");
			ok.IsDefault = true;
			ok.Click += delegate
			{
				SelectedAccounts = choices.Where(c => c.IsChecked).Select(c => c.Name).ToList();
				DialogResult = true;
			};
			Button cancel = SmallButton("Cancel");
			cancel.IsCancel = true;
			buttons.Children.Add(ok);
			buttons.Children.Add(cancel);
			Grid.SetRow(buttons, 4);
			root.Children.Add(buttons);

			Content = root;
			UpdateCount();
			Loaded += delegate { filterBox.Focus(); };
		}

		private bool Matches(object item)
		{
			AccountChoice choice = item as AccountChoice;
			if (choice == null)
				return false;
			string[] words = (filterBox == null ? string.Empty : filterBox.Text)
				.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			return words.Length == 0 || words.Any(w => choice.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
		}

		private void SetShown(bool value)
		{
			foreach (object item in view)
				((AccountChoice)item).IsChecked = value;
		}

		private void UpdateCount()
		{
			if (countText != null)
				countText.Text = choices.Count(c => c.IsChecked) + " of " + choices.Count + " ticked";
		}

		private static Button SmallButton(string text)
		{
			return new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
		}
	}
}

// ==========================================================================================
// TelegramNotifier.cs
// ==========================================================================================
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public enum AlertKind
	{
		/// <summary>Risk halts, daily stops, evaluation passed.</summary>
		Halt,
		/// <summary>Leader or follower disconnects and reconnects, copier start and stop.</summary>
		Connection,
		/// <summary>Orders rejected on a follower.</summary>
		Reject,
		/// <summary>The window's Send test button.</summary>
		Test
	}

	/// <summary>
	/// Sends alerts to Telegram through a bot. Sending happens on its own thread, so trading is never
	/// delayed; messages that arrive close together are sent as one (40 accounts halting at once is one
	/// message, not 40), and Telegram's rate limit is respected.
	/// </summary>
	public sealed class TelegramNotifier
	{
		/// <summary>Telegram Bot API address. Only changed by tests.</summary>
		public static string ApiBase = "https://api.telegram.org";

		private const int MaxMessageLength	= 3800;	// Telegram allows 4096
		private const int BatchMilliseconds	= 1500;

		private readonly CopierSettings				settings;
		private readonly BlockingCollection<string>	queue		= new BlockingCollection<string>(1000);
		private readonly object						startLock	= new object();
		private Thread								thread;
		private volatile bool						testPending;

		/// <summary>Problems and confirmations for the copier log. Never contains the bot token.</summary>
		public event Action<string> Info;

		public TelegramNotifier(CopierSettings settings)
		{
			this.settings = settings;
		}

		public bool Wants(AlertKind kind)
		{
			if (!settings.TelegramEnabled)
				return false;
			switch (kind)
			{
				case AlertKind.Halt:		return settings.TelegramHalts;
				case AlertKind.Connection:	return settings.TelegramDisconnects;
				case AlertKind.Reject:		return settings.TelegramRejects;
				default:					return true;
			}
		}

		/// <summary>Queues an alert if that kind is switched on. Returns at once.</summary>
		public void Notify(AlertKind kind, string text)
		{
			if (Wants(kind))
				Enqueue(text);
		}

		/// <summary>Sends a test message whether or not alerts are switched on.</summary>
		public void SendTest()
		{
			testPending = true;
			Enqueue("Test message: Telegram alerts are working.");
		}

		/// <summary>Stops the sending thread (NinjaTrader is closing or recompiling).</summary>
		public void Shutdown()
		{
			queue.CompleteAdding();
		}

		private void Enqueue(string text)
		{
			lock (startLock)
			{
				if (queue.IsAddingCompleted)
					return;
				if (thread == null)
				{
					thread = new Thread(SendLoop) { IsBackground = true, Name = "PropCopyTrader Telegram" };
					thread.Start();
				}
			}
			// If Telegram is unreachable for a long time the queue fills up; drop rather than ever block trading.
			queue.TryAdd(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
		}

		private void SendLoop()
		{
			try
			{
				string carry = null;	// a message that did not fit in the previous batch
				while (true)
				{
					string first = carry;
					carry = null;
					if (first == null && !queue.TryTake(out first, Timeout.Infinite))
						break;	// shut down and nothing left

					StringBuilder batch	= new StringBuilder(Fit(first));
					DateTime until		= DateTime.UtcNow.AddMilliseconds(BatchMilliseconds);
					string next;
					while (queue.TryTake(out next, Math.Max(0, (int)(until - DateTime.UtcNow).TotalMilliseconds)))
					{
						if (batch.Length + 1 + next.Length > MaxMessageLength)
						{
							carry = next;	// never cut a message off: send it in the next batch
							break;
						}
						batch.Append('\n').Append(next);
					}
					Send(batch.ToString());
				}
			}
			catch (Exception ex)
			{
				RaiseInfo("Telegram alerts stopped after an error: " + ex.Message);
			}
		}

		/// <summary>Only a single alert longer than Telegram allows is shortened.</summary>
		private static string Fit(string text)
		{
			return text.Length <= MaxMessageLength ? text : text.Substring(0, MaxMessageLength) + "...";
		}

		private void Send(string text)
		{
			string token	= (settings.TelegramBotToken ?? string.Empty).Trim();
			string chatId	= (settings.TelegramChatId ?? string.Empty).Trim();
			if (token.Length == 0 || chatId.Length == 0)
			{
				RaiseInfo("Telegram: enter the bot token and chat ID to receive alerts.");
				testPending = false;
				return;
			}

			try
			{
				ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			}
			catch (NotSupportedException)
			{
			}

			NameValueCollection values = new NameValueCollection();
			values.Add("chat_id", chatId);
			values.Add("text", "Prop Copy Trader\n" + text);
			values.Add("disable_web_page_preview", "true");
			string url = ApiBase.TrimEnd('/') + "/bot" + token + "/sendMessage";

			for (int attempt = 1; attempt <= 4; attempt++)
			{
				try
				{
					using (WebClient client = new WebClient())
					{
						client.Encoding = Encoding.UTF8;
						client.UploadValues(url, "POST", values);
					}
					if (testPending)
					{
						testPending = false;
						RaiseInfo("Telegram test message sent.");
					}
					return;
				}
				catch (WebException ex)
				{
					HttpWebResponse response	= ex.Response as HttpWebResponse;
					int status					= response != null ? (int)response.StatusCode : 0;
					string body					= ReadBody(response);

					if (status == 429)
					{
						// Rate limited: wait as long as Telegram asks, then try again.
						Match wait = Regex.Match(body, "\"retry_after\"\\s*:\\s*(\\d+)");
						Thread.Sleep(1000 * Math.Min(60, wait.Success ? int.Parse(wait.Groups[1].Value) : 5));
						continue;
					}
					if (status >= 400 && status < 500)
					{
						// Wrong token, wrong chat ID, or the bot was never messaged: retrying will not help.
						Match description = Regex.Match(body, "\"description\"\\s*:\\s*\"([^\"]*)\"");
						RaiseInfo("Telegram refused the alert (" + status + (description.Success ? ": " + description.Groups[1].Value : string.Empty)
							+ "). Check the bot token and chat ID, and that you have sent the bot a message.");
						testPending = false;
						return;
					}
					if (attempt == 4)
					{
						RaiseInfo("Telegram alert could not be sent: " + Clean(ex.Message, token));
						testPending = false;
						return;
					}
					Thread.Sleep(2000 * attempt);	// network trouble: back off and retry
				}
				catch (Exception ex)
				{
					RaiseInfo("Telegram alert could not be sent: " + Clean(ex.Message, token));
					testPending = false;
					return;
				}
			}
		}

		private static string ReadBody(HttpWebResponse response)
		{
			if (response == null)
				return string.Empty;
			try
			{
				using (Stream stream = response.GetResponseStream())
				using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
					return reader.ReadToEnd();
			}
			catch
			{
				return string.Empty;
			}
		}

		/// <summary>Makes sure the bot token never ends up in a log.</summary>
		private static string Clean(string message, string token)
		{
			return string.IsNullOrEmpty(token) || message == null ? message : message.Replace(token, "<token>");
		}

		private void RaiseInfo(string message)
		{
			Action<string> handler = Info;
			if (handler != null)
			{
				try
				{
					handler(message);
				}
				catch
				{
				}
			}
		}
	}
}

// ==========================================================================================
// Models.cs
// ==========================================================================================
// Prop Copy Trader - settings and data models.
// Written in C# 5 syntax on purpose so it compiles with every NinjaTrader 8 release.
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>How trades are copied from the leader account.</summary>
	public enum CopyMode
	{
		/// <summary>Followers mirror the leader's net position with market orders whenever the leader gets a fill.</summary>
		Executions,
		/// <summary>Leader orders (market, limit, stop, OCO brackets) are mirrored, including price changes and cancels.</summary>
		Orders
	}

	/// <summary>How a prop-firm trailing drawdown is tracked for a follower account.</summary>
	public enum TrailingMode
	{
		None,
		/// <summary>High-water mark follows equity in real time (includes open profit).</summary>
		Intraday,
		/// <summary>High-water mark only moves up with the equity seen at the end of each trading day.</summary>
		EndOfDay
	}

	/// <summary>What a consistency rule measures the best day against.</summary>
	public enum ConsistencyBasis
	{
		/// <summary>Best day must be at most X% of total profit (typical payout rule on funded accounts).</summary>
		TotalProfit,
		/// <summary>Best day must be at most X% of the profit target (typical evaluation rule).</summary>
		ProfitTarget
	}

	public abstract class NotifyBase : INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler PropertyChanged;

		protected bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
		{
			if (EqualityComparer<T>.Default.Equals(field, value))
				return false;
			field = value;
			OnPropertyChanged(propertyName);
			return true;
		}

		protected void OnPropertyChanged(string propertyName)
		{
			PropertyChangedEventHandler handler = PropertyChanged;
			if (handler != null)
				handler(this, new PropertyChangedEventArgs(propertyName));
		}
	}

	/// <summary>One follower account and its prop-firm risk rules.</summary>
	public class FollowerConfig : NotifyBase
	{
		private bool			enabled				= true;
		private string			accountName			= string.Empty;
		private double			ratio				= 1.0;
		private bool			invert;
		private int				maxContracts;
		private string			symbolMap			= string.Empty;
		private double			dailyLossLimit;
		private double			dailyProfitTarget;
		private TrailingMode	trailingMode		= TrailingMode.None;
		private double			trailingDrawdown;
		private double			drawdownLockLevel;
		private double			safetyBuffer;
		private int				stopLossTicks;
		private int				takeProfitTicks;
		private double			startingBalance;
		private double			evalProfitTarget;
		private int				minTradingDays;
		private double			consistencyPercent;
		private ConsistencyBasis consistencyBasis	= ConsistencyBasis.TotalProfit;
		private bool			capDayForConsistency;
		private int				tradingDays;
		private string			lastTradedDay		= string.Empty;
		private double			bestDayPnl;
		private string			bestDay				= string.Empty;
		private double			todayPnl;
		private string			todayDay			= string.Empty;
		private string			displayProgress		= string.Empty;
		private string			displayConsistency	= string.Empty;
		private double			highWaterMark;
		private double			lastEquity;
		private string			lastEquityDay		= string.Empty;
		private bool			halted;
		private bool			haltIsDaily;
		private string			haltReason			= string.Empty;
		private string			haltDay				= string.Empty;

		// Display-only values, refreshed by the window from the engine.
		private string			displayStatus		= "Stopped";
		private string			displayPosition		= string.Empty;
		private double			displayEquity;
		private double			displayDayPnl;
		private double			displayFloor;

		#region Settings
		/// <summary>Copy to this account at all.</summary>
		public bool Enabled { get { return enabled; } set { SetField(ref enabled, value); } }

		/// <summary>NinjaTrader account name, e.g. "APEX-12345-01" or "Sim101".</summary>
		public string AccountName { get { return accountName; } set { SetField(ref accountName, value ?? string.Empty); } }

		/// <summary>Quantity multiplier. 1 = same size, 0.5 = half, 10 = ten times (e.g. NQ to MNQ).</summary>
		public double Ratio { get { return ratio; } set { SetField(ref ratio, value < 0 ? 0 : value); } }

		/// <summary>Take the opposite side of the leader (always copied by position).</summary>
		public bool Invert { get { return invert; } set { SetField(ref invert, value); } }

		/// <summary>Largest position (contracts) allowed on this account. 0 = no cap.</summary>
		public int MaxContracts { get { return maxContracts; } set { SetField(ref maxContracts, value < 0 ? 0 : value); } }

		/// <summary>Symbol substitutions, e.g. "NQ=MNQ; ES=MES". Empty = trade the leader's instrument.</summary>
		public string SymbolMap { get { return symbolMap; } set { SetField(ref symbolMap, value ?? string.Empty); } }

		/// <summary>Flatten and stop for the day once the day's P&amp;L reaches -limit. 0 = off.</summary>
		public double DailyLossLimit { get { return dailyLossLimit; } set { SetField(ref dailyLossLimit, Math.Abs(value)); } }

		/// <summary>Flatten and stop for the day once the day's P&amp;L reaches +target. 0 = off.</summary>
		public double DailyProfitTarget { get { return dailyProfitTarget; } set { SetField(ref dailyProfitTarget, Math.Abs(value)); } }

		public TrailingMode TrailingMode { get { return trailingMode; } set { SetField(ref trailingMode, value); } }

		/// <summary>Trailing drawdown amount in account currency, e.g. 2500.</summary>
		public double TrailingDrawdown { get { return trailingDrawdown; } set { SetField(ref trailingDrawdown, Math.Abs(value)); } }

		/// <summary>Liquidation floor never trails above this balance (e.g. start balance + 100). 0 = keeps trailing.</summary>
		public double DrawdownLockLevel { get { return drawdownLockLevel; } set { SetField(ref drawdownLockLevel, Math.Abs(value)); } }

		/// <summary>Act this many dollars before a limit is actually hit.</summary>
		public double SafetyBuffer { get { return safetyBuffer; } set { SetField(ref safetyBuffer, Math.Abs(value)); } }

		/// <summary>Protective stop this many ticks from the follower's average entry price. 0 = none. Executions mode only.</summary>
		public int StopLossTicks { get { return stopLossTicks; } set { SetField(ref stopLossTicks, Math.Max(0, value)); } }

		/// <summary>Profit target this many ticks from the follower's average entry price. 0 = none. Executions mode only.</summary>
		public int TakeProfitTicks { get { return takeProfitTicks; } set { SetField(ref takeProfitTicks, Math.Max(0, value)); } }

		/// <summary>Balance profit is measured from: the evaluation's start balance, or the balance after the last payout.</summary>
		public double StartingBalance { get { return startingBalance; } set { SetField(ref startingBalance, Math.Abs(value)); } }

		/// <summary>Profit needed to pass the evaluation, e.g. 3000. Reaching it locks the account. 0 = off.</summary>
		public double EvalProfitTarget { get { return evalProfitTarget; } set { SetField(ref evalProfitTarget, Math.Abs(value)); } }

		/// <summary>Trading days the firm requires before the evaluation counts as passed. 0 = none.</summary>
		public int MinTradingDays { get { return minTradingDays; } set { SetField(ref minTradingDays, Math.Max(0, value)); } }

		/// <summary>Largest share of profit one day may make, e.g. 30 or 50. 0 = off.</summary>
		public double ConsistencyPercent { get { return consistencyPercent; } set { SetField(ref consistencyPercent, Math.Max(0, Math.Min(100, value))); } }

		public ConsistencyBasis ConsistencyBasis { get { return consistencyBasis; } set { SetField(ref consistencyBasis, value); } }

		/// <summary>Flatten and stop for the day before today's profit breaks the consistency rule.</summary>
		public bool CapDayForConsistency { get { return capDayForConsistency; } set { SetField(ref capDayForConsistency, value); } }
		#endregion

		#region Persisted risk state
		/// <summary>Highest equity seen (drives the trailing drawdown). Editable so it can match the prop firm dashboard.</summary>
		public double HighWaterMark { get { return highWaterMark; } set { SetField(ref highWaterMark, value); } }

		public double LastEquity { get { return lastEquity; } set { SetField(ref lastEquity, value); } }

		public string LastEquityDay { get { return lastEquityDay; } set { SetField(ref lastEquityDay, value ?? string.Empty); } }

		public bool Halted { get { return halted; } set { SetField(ref halted, value); } }

		/// <summary>True when the halt clears by itself on the next trading day (daily loss, profit target, flatten time).</summary>
		public bool HaltIsDaily { get { return haltIsDaily; } set { SetField(ref haltIsDaily, value); } }

		public string HaltReason { get { return haltReason; } set { SetField(ref haltReason, value ?? string.Empty); } }

		public string HaltDay { get { return haltDay; } set { SetField(ref haltDay, value ?? string.Empty); } }

		/// <summary>Days with at least one copied fill. Editable so it can match the firm's count.</summary>
		public int TradingDays { get { return tradingDays; } set { SetField(ref tradingDays, Math.Max(0, value)); } }

		public string LastTradedDay { get { return lastTradedDay; } set { SetField(ref lastTradedDay, value ?? string.Empty); } }

		/// <summary>Largest closed day P&amp;L in the current period. Editable so it can match the firm's dashboard.</summary>
		public double BestDayPnl { get { return bestDayPnl; } set { SetField(ref bestDayPnl, value); } }

		public string BestDay { get { return bestDay; } set { SetField(ref bestDay, value ?? string.Empty); } }

		public double TodayPnl { get { return todayPnl; } set { SetField(ref todayPnl, value); } }

		public string TodayDay { get { return todayDay; } set { SetField(ref todayDay, value ?? string.Empty); } }
		#endregion

		#region Display only
		[XmlIgnore] public string DisplayStatus { get { return displayStatus; } set { SetField(ref displayStatus, value); } }
		[XmlIgnore] public string DisplayPosition { get { return displayPosition; } set { SetField(ref displayPosition, value); } }
		[XmlIgnore] public double DisplayEquity { get { return displayEquity; } set { SetField(ref displayEquity, value); } }
		[XmlIgnore] public double DisplayDayPnl { get { return displayDayPnl; } set { SetField(ref displayDayPnl, value); } }
		[XmlIgnore] public double DisplayFloor { get { return displayFloor; } set { SetField(ref displayFloor, value); } }
		[XmlIgnore] public string DisplayProgress { get { return displayProgress; } set { SetField(ref displayProgress, value); } }
		[XmlIgnore] public string DisplayConsistency { get { return displayConsistency; } set { SetField(ref displayConsistency, value); } }
		#endregion

		/// <summary>
		/// Copies sizing and risk rules from another follower. Account name, enabled state, high-water
		/// mark and halt state belong to each account and are not copied.
		/// </summary>
		public void CopyRulesFrom(FollowerConfig source)
		{
			if (source == null || ReferenceEquals(source, this))
				return;
			Ratio				= source.Ratio;
			Invert				= source.Invert;
			MaxContracts		= source.MaxContracts;
			SymbolMap			= source.SymbolMap;
			DailyLossLimit		= source.DailyLossLimit;
			DailyProfitTarget	= source.DailyProfitTarget;
			TrailingMode		= source.TrailingMode;
			TrailingDrawdown	= source.TrailingDrawdown;
			DrawdownLockLevel	= source.DrawdownLockLevel;
			SafetyBuffer		= source.SafetyBuffer;
			StopLossTicks		= source.StopLossTicks;
			TakeProfitTicks		= source.TakeProfitTicks;
			StartingBalance		= source.StartingBalance;
			EvalProfitTarget	= source.EvalProfitTarget;
			MinTradingDays		= source.MinTradingDays;
			ConsistencyPercent	= source.ConsistencyPercent;
			ConsistencyBasis	= source.ConsistencyBasis;
			CapDayForConsistency = source.CapDayForConsistency;
		}

		/// <summary>Starts a new consistency / profit period, e.g. after a payout: profit is measured from this balance.</summary>
		public void StartNewPeriod(double balance)
		{
			if (balance > 0)
				StartingBalance = balance;
			BestDayPnl		= 0;
			BestDay			= string.Empty;
			TradingDays		= 0;
			LastTradedDay	= string.Empty;
		}

		public void ClearHalt()
		{
			Halted		= false;
			HaltIsDaily	= false;
			HaltReason	= string.Empty;
			HaltDay		= string.Empty;
		}

		/// <summary>Parses SymbolMap ("NQ=MNQ; ES=MES") into master-name pairs.</summary>
		public Dictionary<string, string> ParseSymbolMap()
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (string.IsNullOrWhiteSpace(symbolMap))
				return map;

			foreach (string pair in symbolMap.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string[] parts = pair.Split(new[] { '=', '>' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length != 2)
					continue;
				string from	= parts[0].Trim();
				string to	= parts[1].Trim();
				if (from.Length > 0 && to.Length > 0)
					map[from] = to;
			}
			return map;
		}
	}

	/// <summary>All copier settings. Saved as XML in Documents\NinjaTrader 8\PropCopyTrader\settings.xml.</summary>
	public class CopierSettings : NotifyBase
	{
		private string	leaderAccountName	= string.Empty;
		private CopyMode mode				= CopyMode.Executions;
		private bool	autoSync			= true;
		private int		syncGraceSeconds	= 5;
		private bool	syncOnStart;
		private string	autoFlattenTime		= string.Empty;
		private string	sessionResetTime	= "17:00";
		private int		leaderDisconnectSeconds = 10;
		private bool	telegramEnabled;
		private string	telegramBotToken	= string.Empty;
		private string	telegramChatId		= string.Empty;
		private bool	telegramHalts		= true;
		private bool	telegramDisconnects	= true;
		private bool	telegramRejects;
		private ObservableCollection<FollowerConfig> followers = new ObservableCollection<FollowerConfig>();

		public string LeaderAccountName { get { return leaderAccountName; } set { SetField(ref leaderAccountName, value ?? string.Empty); } }

		public CopyMode Mode { get { return mode; } set { SetField(ref mode, value); } }

		/// <summary>Fix follower positions automatically when they stay out of line with the leader.</summary>
		public bool AutoSync { get { return autoSync; } set { SetField(ref autoSync, value); } }

		/// <summary>How long a mismatch must last before AutoSync acts.</summary>
		public int SyncGraceSeconds { get { return syncGraceSeconds; } set { SetField(ref syncGraceSeconds, Math.Max(1, value)); } }

		/// <summary>On Start, bring followers straight into line with the leader's open positions.</summary>
		public bool SyncOnStart { get { return syncOnStart; } set { SetField(ref syncOnStart, value); } }

		/// <summary>Local time "HH:mm" at which all followers are flattened and paused until the next session. Empty = off.</summary>
		public string AutoFlattenTime { get { return autoFlattenTime; } set { SetField(ref autoFlattenTime, (value ?? string.Empty).Trim()); } }

		/// <summary>Local time "HH:mm" at which a new trading day starts (CME futures: 17:00 Central).</summary>
		public string SessionResetTime { get { return sessionResetTime; } set { SetField(ref sessionResetTime, (value ?? string.Empty).Trim()); } }

		/// <summary>
		/// If the leader account stays disconnected this long, followers' copied positions are closed and
		/// they sit out until the leader is flat again. 0 = off.
		/// </summary>
		public int LeaderDisconnectSeconds { get { return leaderDisconnectSeconds; } set { SetField(ref leaderDisconnectSeconds, Math.Max(0, value)); } }

		/// <summary>Send alerts to Telegram.</summary>
		public bool TelegramEnabled { get { return telegramEnabled; } set { SetField(ref telegramEnabled, value); } }

		/// <summary>Bot token from @BotFather. Stored in settings.xml in plain text.</summary>
		public string TelegramBotToken { get { return telegramBotToken; } set { SetField(ref telegramBotToken, (value ?? string.Empty).Trim()); } }

		/// <summary>Your chat ID (or a group's, which starts with -).</summary>
		public string TelegramChatId { get { return telegramChatId; } set { SetField(ref telegramChatId, (value ?? string.Empty).Trim()); } }

		public bool TelegramHalts { get { return telegramHalts; } set { SetField(ref telegramHalts, value); } }

		public bool TelegramDisconnects { get { return telegramDisconnects; } set { SetField(ref telegramDisconnects, value); } }

		public bool TelegramRejects { get { return telegramRejects; } set { SetField(ref telegramRejects, value); } }

		public ObservableCollection<FollowerConfig> Followers
		{
			get { return followers; }
			set { SetField(ref followers, value ?? new ObservableCollection<FollowerConfig>()); }
		}

		/// <summary>Parses "HH:mm"; returns null when empty or invalid.</summary>
		public static TimeSpan? ParseTime(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				return null;
			TimeSpan ts;
			if (TimeSpan.TryParse(text.Trim(), out ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
				return ts;
			return null;
		}

		/// <summary>The trading day a moment belongs to: after the session reset it is already the next day.</summary>
		public string GetTradingDay(DateTime localNow)
		{
			TimeSpan? reset = ParseTime(sessionResetTime);
			DateTime day = localNow.Date;
			if (reset.HasValue && reset.Value > TimeSpan.Zero && localNow.TimeOfDay >= reset.Value)
				day = day.AddDays(1);
			return day.ToString("yyyy-MM-dd");
		}
	}
}

// ==========================================================================================
// SettingsStore.cs
// ==========================================================================================
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>Loads and saves settings, and writes a daily log file, under Documents\NinjaTrader 8\PropCopyTrader.</summary>
	public static class SettingsStore
	{
		private static readonly object fileLock = new object();

		public static string Folder
		{
			get
			{
				string folder = Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "PropCopyTrader");
				if (!Directory.Exists(folder))
					Directory.CreateDirectory(folder);
				return folder;
			}
		}

		private static string SettingsPath { get { return Path.Combine(Folder, "settings.xml"); } }

		public static CopierSettings Load()
		{
			lock (fileLock)
			{
				try
				{
					if (File.Exists(SettingsPath))
					{
						XmlSerializer serializer = new XmlSerializer(typeof(CopierSettings));
						using (StreamReader reader = new StreamReader(SettingsPath, Encoding.UTF8))
						{
							CopierSettings loaded = serializer.Deserialize(reader) as CopierSettings;
							if (loaded != null)
								return loaded;
						}
					}
				}
				catch (Exception ex)
				{
					WriteLog("Could not read settings, starting with defaults: " + ex.Message);
				}
				return new CopierSettings();
			}
		}

		public static void Save(CopierSettings settings)
		{
			if (settings == null)
				return;
			lock (fileLock)
			{
				// Write to a temp file first so a crash mid-write never corrupts the saved settings.
				string temp = SettingsPath + ".tmp";
				XmlSerializer serializer = new XmlSerializer(typeof(CopierSettings));
				using (StreamWriter writer = new StreamWriter(temp, false, Encoding.UTF8))
					serializer.Serialize(writer, settings);
				if (File.Exists(SettingsPath))
					File.Replace(temp, SettingsPath, null);
				else
					File.Move(temp, SettingsPath);
			}
		}

		/// <summary>Appends one line to today's log file. Never throws.</summary>
		public static void WriteLog(string line)
		{
			try
			{
				lock (fileLock)
				{
					string path = Path.Combine(Folder, "log-" + DateTime.Now.ToString("yyyyMMdd") + ".txt");
					File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + Environment.NewLine, Encoding.UTF8);
				}
			}
			catch
			{
				// Logging must never break trading.
			}
		}
	}
}
