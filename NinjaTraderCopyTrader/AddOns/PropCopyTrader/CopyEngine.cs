#region Using declarations
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using NinjaTrader.Cbi;
#endregion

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
