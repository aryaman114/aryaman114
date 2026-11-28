//
// CRT Strategy (4H) - Candle Range Theory automation for NinjaTrader 8, for gold futures (GC / MGC)
//
// Point = 1.00 of price (2650.0 -> 2651.0).
// Size: whole futures contracts (gold: GC $100 / MGC $10 per point), up to "Max contracts" (default 2).
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//          (delete the old MnqCrtStrategy.cs if you installed an earlier version)
//          then open New > NinjaScript Editor and press F5 to compile.
//
// Chart:   any minute chart (5 minute recommended for the drawings). The strategy adds a 1 minute series
//          itself and builds from it the 4H candles of your time box and the 5 minute + 15 minute candles
//          it looks for the entry on.
//
// Rules (buy and sell model, 4H range candle):
//   1. Range candle   = the 4H candle that starts at your time box (wicks included).
//   2. Sweep candle   = the next 4H candle. It must trade beyond ONE end of the range and close back
//                       inside the range. High swept -> SELL (target range low). Low swept -> BUY
//                       (target range high). No sweep -> setup ignored.
//   3. Entry candle   = the 4H candle after the sweep:
//                         - MSS level = the first 3-candle swing to the LEFT of the sweep point. MSS = a candle closing
//                           beyond it. Only the 15 minute MSS allows an entry ("MSS only on 15m").
//                         - Breaker block = the run of consecutive opposite-colour candles at the broken swing.
//                             size <= 6 points : entry at the middle of its wick (the wick price touches first)
//                             bigger           : entry at its 0.5 level
//                         - FVG = the FIRST FVG of the sweep -> MSS leg (premium half sells / discount half buys).
//                             size <= 4 points : entry when price touches the FVG (its near edge)
//                             bigger           : entry just before its midpoint (15% of the FVG height)
//                       Entry zone, in this order: 15m breaker, 5m breaker, 15m FVG, 5m FVG (the 5m zones come
//                       from the 5m MSS and are only a backup). A better zone that appears while the limit is
//                       unfilled moves the order there.
//   4. Stop loss      = previous 4H candle (the sweep candle) high for sells / low for buys.
//   5. Size           = Risk per trade ($) / risk of 1 contract, rounded down, up to Max contracts (default 2)
//                       (or the fixed rules: 2 contracts if the total risk <= $300, else 1 if <= $215).
//                       All contracts target the opposite end of the range; when price reaches 50% of the range
//                       the stop moves to breakeven.
//
// This file is provided as-is for educational purposes. Test it on Sim101 / Strategy Analyzer before
// using it with real money. Trading involves substantial risk of loss.
//
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.SuperDom;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.Core.FloatingPoint;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
	public enum Crt4hAmPm { AM, PM }
	public enum Crt4hTimeZone { NewYork, Chicago, London, India, NinjaTraderLocal }
	public enum Crt4hDirection { Both, LongOnly, ShortOnly }
	public enum Crt4hEntryModel { BreakerElseFvg, BreakerAndFvg, BreakerOnly, FvgOnly }
	public enum Crt4hLowerTimeframes { FiveAndFifteen, FiveOnly, FifteenOnly }
	public enum Crt4hTfPriority { FifteenMinuteFirst, SmallerStop }
	public enum Crt4hLotMode { RiskPerTrade, FixedRules }

	public class CrtStrategy : Strategy
	{
		#region Internal types

		private class HtfCandle
		{
			public DateTime WindowStart;   // time box start, in the selected time zone
			public DateTime WindowEnd;     // time box end, in the selected time zone
			public DateTime FirstBarTime;  // chart time of the first 1-minute bar
			public DateTime LastBarTime;   // chart time of the last 1-minute bar
			public double Open, High, Low, Close;
			public bool IsTimeBox;
			public bool IsPartial;
			public bool Finalized;
		}

		// One lower-timeframe candle (5 or 15 minutes), built from the 1-minute series.
		private class LtfBar
		{
			public DateTime Start, End;        // candle start / end, chart time
			public DateTime StartUser;         // candle start, time-box time zone
			public DateTime FirstTime;         // chart time of its first 1-minute bar (drawings)
			public DateTime Time;              // chart time of its last 1-minute bar
			public double Open, High, Low, Close;
		}

		private class LtfSeries
		{
			public int Minutes;
			public string Name;                // "5m" / "15m"
			public List<LtfBar> Bars = new List<LtfBar>();
			public int Base;                   // index of Bars[0] (old candles are trimmed)
			public LtfBar Building;
			public int Last { get { return Base + Bars.Count - 1; } }
			public bool Has(int i) { return i >= Base && i <= Last; }
			public LtfBar this[int i] { get { return Bars[i - Base]; } }
		}

		// Sweep point, MSS and breaker block of one setup on one lower timeframe.
		private class TfTrack
		{
			public LtfSeries Ser;
			public bool NoSwing;               // no swing found to the left of the sweep point
			public int AnchorBar = -1;         // candle of the sweep high (sell) / low (buy)
			public int SwingBar = -1;          // swing that sets the MSS level
			public int MssBar = -1;            // candle that closed beyond the MSS level
			public double MssLevel;
			public double LegExtreme;
			public int BreakerBar = -1;        // first candle of the breaker block (-1 = none)
			public int BreakerCandles;         // number of consecutive candles in the breaker block
			public double BreakerTop, BreakerBottom;
			public double BreakerBodyEdge;     // lowest body (sells) / highest body (buys) of the breaker candles
			public bool BreakerReported;
			public int LastReportedFvgBar = -1;
			public int ShowFvgBar = -1;        // first FVG of the leg (third candle), for the chart
			public double ShowFvgTop, ShowFvgBottom;
			public bool FvgScanDone;
		}

		private enum SetupState { WaitingForWindow, WaitingForMss, WaitingForEntry, OrderWorking, InTrade, Done }

		// A price level the strategy can enter at (breaker block or FVG on one timeframe).
		private class EntryLevel
		{
			public string Model;               // "Breaker" or "FVG"
			public string Tf;                  // "5m" / "15m"
			public string Rule;                // how the entry price was chosen (e.g. "FVG touch")
			public double Top, Bottom, Entry;
			public int FirstBar;               // first candle of the zone (on its timeframe)
			public DateTime ZoneStart;         // chart time of that candle
			public double RiskPerUnit;         // $ lost per instrument unit (oz / contract) if the stop is hit
		}

		// One limit order: a group of units (oz or contracts) at one level with one target.
		private class OrderSlot
		{
			public string Signal;              // e.g. CRT3_A1 (A = level reached first, 1 = 50% target, 2 = runner)
			public EntryLevel Level;
			public int Qty;
			public double Target;
			public bool IsRunner;              // true = target is the opposite end of the range
			public bool Replaced;              // order moved to a better level (this one was cancelled)
			public Order Order;
			public int Filled;
			public double FillPrice;
			public int Exited;
			public int OpenQty() { return Math.Max(0, Filled - Exited); }
		}

		private class CrtSetup
		{
			public string Id;
			public int Direction;              // +1 = BUY (range low swept), -1 = SELL (range high swept)
			public HtfCandle Range;
			public HtfCandle Sweep;
			public double RangeHigh, RangeLow, RangeMid;
			public double SweepExtreme;        // sweep candle high (sell) / low (buy)
			public double StopPrice;           // SweepExtreme +/- buffer
			public double FinalTarget;         // opposite end of the range
			public DateTime WindowStart, WindowEnd;   // entry window (selected time zone)
			public SetupState State;

			public List<TfTrack> Tracks = new List<TfTrack>();   // one per lower timeframe (5m, 15m)
			public bool Marked;                // MSS levels marked (first candle of the entry window)
			public bool BusyReported;
			public bool SizeReported;
			public string WhyNot;              // why there is no entry yet (shown when the setup ends without a trade)
			public List<string> Skips = new List<string>();
			public string CancelReason;
			public string SizeWhy;             // the size did not fit at some point
			public bool LiveCheck;             // check at the switch to live that the limit orders reached the broker

			public List<EntryLevel> Levels = new List<EntryLevel>();
			public int[] LevelSteps = new int[0];
			public List<OrderSlot> Slots = new List<OrderSlot>();
			public int Version = 1;            // +1 each time the orders are moved to a better level
			public int TotalQty;               // units
			public double TotalRisk;
			public double CurrentStop;
			public DateTime OrderTime;
			public bool AwaitingSubmit;
			public bool BreakevenDone;
			public bool CancelLogged;
		}

		#endregion

		#region Fields

		private const string TagPrefix = "CRT4H_";
		private const int HtfMinutes = 240;
		private const int BreakerLookback = 5;      // how far left of the swing to look for the breaker candles
		private const int BreakerMaxCandles = 10;   // longest run of consecutive candles taken as one breaker
		private const int MaxScanBars = 300;
		private static readonly TimeSpan WeekendCutoffNy = new TimeSpan(16, 45, 0);

		private TimeZoneInfo ntTz;
		private TimeZoneInfo userTz;
		private TimeZoneInfo nyTz;
		private bool sameTz;
		private TimeSpan anchor;
		private string chartWarning;

		private SessionIterator sessionIterator;
		private DateTime sessionEndLocal = DateTime.MinValue;

		private HtfCandle currentCandle;
		private HtfCandle prevCandle;
		private bool firstCandle = true;
		private int setupCounter;

		private CrtSetup pending;     // confirmed CRT, looking for MSS + entry
		private CrtSetup trade;       // setup that owns the working orders / open position
		private CrtSetup lastTrade;
		private bool weekendExitSent;
		private bool liveChecked;
		private const string TestSignal = "CRT_TEST";
		private Order testOrder;
		private int testStep;         // 0 = not sent, 1 = sent, 2 = finished
		private bool testWorkingLogged;
		private string lastResult;    // last setup result, shown in the status box
		private bool hubChecked;
		private string hubKey;        // instrument the drawings are shared under for the CrtDrawings indicator (null = not shared)

		// lower timeframes (5m and/or 15m) and the candles that closed on the current 1-minute bar
		private readonly List<LtfSeries> ltf = new List<LtfSeries>();
		private readonly List<KeyValuePair<LtfSeries, int>> closedNow = new List<KeyValuePair<LtfSeries, int>>();

		private int maxContracts;     // Max contracts (at least 1)
		private bool need15mMss;      // MSS only on 15m (and the 15m candles are in use)

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = @"CRT (Candle Range Theory) on the 4H, for gold futures (GC / MGC). Range candle from a time box (AM/PM), sweep + close back inside, 5m and 15m MSS from the first swing left of the sweep, limit entry at the breaker block (or the first FVG if there is no breaker) with the smaller stop, stop at the sweep candle, risk-based size in contracts (max 2 by default) with 50% partial and breakeven.";
				Name = "CrtStrategy";
				Calculate = Calculate.OnBarClose;
				EntriesPerDirection = 1;
				EntryHandling = EntryHandling.UniqueEntries;
				IsExitOnSessionCloseStrategy = false;
				ExitOnSessionCloseSeconds = 30;
				IsFillLimitOnTouch = false;
				MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
				OrderFillResolution = OrderFillResolution.Standard;
				Slippage = 0;
				StartBehavior = StartBehavior.WaitUntilFlat;
				TimeInForce = TimeInForce.Gtc;
				TraceOrders = false;
				RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
				StopTargetHandling = StopTargetHandling.PerEntryExecution;
				BarsRequiredToTrade = 20;
				IsInstantiatedOnEachOptimizationIteration = true;

				TimeBoxTimeZone = Crt4hTimeZone.NewYork;
				RangeStartHour = 2;
				RangeStartMinute = 0;
				RangeStartAmPm = Crt4hAmPm.AM;
				OnlyTimeBoxCandle = true;

				LowerTimeframes = Crt4hLowerTimeframes.FiveAndFifteen;
				MssOnly15m = true;
				TfPriority = Crt4hTfPriority.FifteenMinuteFirst;
				SwingStrength = 1;
				EntryModel = Crt4hEntryModel.BreakerElseFvg;
				MinFvgPoints = 0.2;
				FvgTouchMaxSize = 4;
				FvgEntryOffsetPercent = 15;
				BreakerWickMaxSize = 6;
				StopBufferPoints = 0;

				LotMode = Crt4hLotMode.RiskPerTrade;
				RiskPerTrade = 300;
				MaxContracts = 2;
				MaxRiskTwoLots = 300;
				MaxRiskPerLot = 215;
				BreakevenOffsetPoints = 0;
				CancelIfMidReachedBeforeFill = true;
				AllowedDirection = Crt4hDirection.Both;

				FlattenBeforeWeekend = true;
				ShowDrawings = true;
				ShareDrawings = true;
				EnableLog = true;
				TraceOrdersDebug = false;
				SendTestOrder = false;
				RangeBoxBrush = Brushes.DodgerBlue;
				SweepBoxBrush = Brushes.Orange;
				BoxOpacity = 10;
				BreakerBrush = Brushes.MediumPurple;
				FvgBrush = Brushes.Goldenrod;
				ZoneOpacity = 25;
				ShowMidLines = true;
				BreakerMidBrush = Brushes.MediumPurple;
				FvgMidBrush = Brushes.Goldenrod;
				MidLineWidth = 1;
				MidLineStyle = DashStyleHelper.Dash;
				MssBrush = Brushes.Magenta;
				MssLineWidth = 2;
				MssText = "MSS";
				MssTextSize = 11;
			}
			else if (State == State.Configure)
			{
				// 1-minute series: builds the time-box candles and the 5m / 15m candles, and manages orders bar-by-bar.
				AddDataSeries(BarsPeriodType.Minute, 1);
				TraceOrders = TraceOrdersDebug;
			}
			else if (State == State.DataLoaded)
			{
				ntTz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
				userTz = ResolveTimeZone(TimeBoxTimeZone);
				nyTz = FindTimeZone("Eastern Standard Time") ?? ntTz;
				sameTz = userTz.Id == ntTz.Id;
				anchor = To24h(RangeStartHour, RangeStartMinute, RangeStartAmPm);
				sessionIterator = new SessionIterator(BarsArray[1]);
				ltf.Clear();
				if (LowerTimeframes != Crt4hLowerTimeframes.FifteenOnly)
					ltf.Add(new LtfSeries { Minutes = 5, Name = "5m" });
				if (LowerTimeframes != Crt4hLowerTimeframes.FiveOnly)
					ltf.Add(new LtfSeries { Minutes = 15, Name = "15m" });
				need15mMss = MssOnly15m && ltf.Any(x => x.Minutes == 15);
				SetupSizing();
				ValidateChart();
			}
			else if (State == State.Terminated)
			{
				if (hubKey != null)
					CrtDrawingHub.SetStatus(hubKey, "CRT | CrtStrategy on " + hubKey + " stopped - drawings kept from the last run");
			}
			else if (State == State.Transition)
			{
				// historical orders may be cancelled while switching to live: keep the setup until it is checked
				if (trade != null && trade.State == SetupState.OrderWorking && !trade.AwaitingSubmit)
					trade.LiveCheck = true;
			}
			else if (State == State.Realtime)
			{
				foreach (CrtSetup s in new[] { trade, lastTrade })
				{
					if (s == null) continue;
					foreach (OrderSlot slot in s.Slots)
						if (slot.Order != null) slot.Order = GetRealtimeOrder(slot.Order);
				}
				if (trade != null && trade.State == SetupState.OrderWorking && !trade.AwaitingSubmit)
					trade.LiveCheck = true;
				PrintLiveSummary();
			}
		}

		// What the bot is doing at the moment it switches from the historical bars to live trading.
		private void PrintLiveSummary()
		{
			Print(string.Format("[CRT] ===== LIVE on account {0}, {1} =====",
				Account != null ? Account.Name : "?", Instrument != null ? Instrument.FullName : "?"));
			if (Position.MarketPosition != MarketPosition.Flat)
				Print("[CRT] The strategy holds a " + Position.MarketPosition + " position from the historical bars"
					+ (trade != null ? " (" + trade.Id + ")" : "") + ". With Start behavior 'Wait until flat' NinjaTrader sends NO live orders until that"
					+ " position is closed (the strategy shows yellow in Control Center > Strategies).");
			else if (trade != null && trade.State == SetupState.OrderWorking)
				Print("[CRT] " + trade.Id + ": limit order(s) working - they are checked on the next 1 minute bar.");
			else if (pending != null && pending.State != SetupState.Done)
				Print("[CRT] " + pending.Id + " (" + (pending.Direction > 0 ? "BUY" : "SELL") + ") is in progress: " + pending.State + ".");
			else
				Print("[CRT] No setup in progress - waiting for the next time-box range candle + sweep. " + TimeBoxText());
			if (lastResult != null)
				Print("[CRT] Last setup: " + lastResult);
		}

		// The time box in its own time zone and on the NinjaTrader clock.
		private string TimeBoxText()
		{
			DateTime r = DateTime.Today + anchor;
			Func<DateTime, string> clock = t => t.ToString("h:mm tt", CultureInfo.InvariantCulture);
			Func<DateTime, string> nt = t => clock(sameTz ? t : ConvertTz(t, userTz, ntTz));
			string own = string.Format("Range candle {0}-{1}, sweep {1}-{2}, entry {2}-{3} ({4})",
				clock(r), clock(r.AddHours(4)), clock(r.AddHours(8)), clock(r.AddHours(12)), TimeBoxTimeZone);
			if (sameTz) return own + (OnlyTimeBoxCandle ? "" : " - every 4H candle is checked");
			return own + " = range " + nt(r) + "-" + nt(r.AddHours(4)) + ", sweep " + nt(r.AddHours(4)) + "-" + nt(r.AddHours(8)) + ", entry "
				+ nt(r.AddHours(8)) + "-" + nt(r.AddHours(12)) + " on your NinjaTrader clock" + (OnlyTimeBoxCandle ? "" : " - every 4H candle is checked");
		}

		protected override void OnBarUpdate()
		{
			// everything runs on the 1-minute series; the chart series is only used for the drawings
			if (BarsInProgress == 1)
				ProcessMinuteBar();
		}

		#region 1-minute series: time box candles, expiry, trade management

		private void ProcessMinuteBar()
		{
			DateTime tLocal = Times[1][0];
			DateTime tUser = ToUser(tLocal);

			if (!hubChecked)
			{
				hubChecked = true;
				if (ShowDrawings && ShareDrawings && ChartControl != null && Instrument != null)
				{
					hubKey = Instrument.MasterInstrument.Name;
					CrtDrawingHub.Begin(hubKey);
				}
			}

			// track the end of the current trading session
			if (sessionIterator != null && (BarsArray[1].IsFirstBarOfSession || tLocal > sessionEndLocal))
			{
				sessionIterator.GetNextSession(tLocal, true);
				sessionEndLocal = sessionIterator.ActualSessionEnd;
			}
			bool sessionEnding = sessionEndLocal > DateTime.MinValue && tLocal >= sessionEndLocal;

			if (Position.MarketPosition == MarketPosition.Flat)
				weekendExitSent = false;
			if (FlattenBeforeWeekend && IsWeekendCutoff(tLocal))
				HandleWeekendCutoff();

			if (State == State.Realtime && !liveChecked)
			{
				liveChecked = true;
				ResendIfNotLive();
			}
			if (SendTestOrder && State == State.Realtime)
				RunTestOrder();

			ManageTrade(tUser, Highs[1][0], Lows[1][0], sessionEnding);

			if (pending != null
				&& (pending.State == SetupState.WaitingForMss || pending.State == SetupState.WaitingForEntry)
				&& (tUser >= pending.WindowEnd || sessionEnding))
				EndPending("entry window closed" + (pending.WhyNot != null ? " - " + pending.WhyNot : " without a valid MSS + entry")
					+ (pending.SizeWhy != null && pending.SizeWhy != pending.WhyNot ? " (before that: " + pending.SizeWhy + ")" : ""));

			BuildHtfCandle(tLocal, tUser, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);

			// price traded beyond the sweep candle extreme before we got in -> setup invalid
			if (pending != null
				&& (pending.State == SetupState.WaitingForMss || pending.State == SetupState.WaitingForEntry)
				&& tUser.AddMinutes(-1) >= pending.WindowStart
				&& (pending.Direction < 0 ? Highs[1][0] > pending.SweepExtreme : Lows[1][0] < pending.SweepExtreme))
				EndPending("price traded beyond the sweep candle " + (pending.Direction < 0 ? "high" : "low") + " (the stop) before an entry");

			// 5m / 15m candles; when one closes: MSS, breaker / FVG, entry
			closedNow.Clear();
			foreach (LtfSeries x in ltf)
				FeedLtf(x, tLocal, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);
			if (closedNow.Count > 0)
				ProcessLtfClose(tUser);

			SubmitQueuedEntry();
		}

		private void BuildHtfCandle(DateTime tLocal, DateTime tUser, double o, double h, double l, double c)
		{
			DateTime barOpenUser = tUser.AddMinutes(-1);
			DateTime windowStart = WindowStartFor(barOpenUser);

			if (currentCandle == null || windowStart != currentCandle.WindowStart)
			{
				// a new time box started; close the previous one if it was not closed on time (session gap)
				if (currentCandle != null && !currentCandle.Finalized)
					FinalizeCandle(currentCandle);

				currentCandle = new HtfCandle();
				currentCandle.WindowStart = windowStart;
				currentCandle.WindowEnd = windowStart.AddMinutes(HtfMinutes);
				currentCandle.FirstBarTime = tLocal;
				currentCandle.LastBarTime = tLocal;
				currentCandle.Open = o;
				currentCandle.High = h;
				currentCandle.Low = l;
				currentCandle.Close = c;
				currentCandle.IsTimeBox = windowStart.TimeOfDay == anchor;
				currentCandle.IsPartial = firstCandle && barOpenUser > windowStart;
				firstCandle = false;
				OnHtfCandleStarted(currentCandle);
			}
			else
			{
				currentCandle.High = Math.Max(currentCandle.High, h);
				currentCandle.Low = Math.Min(currentCandle.Low, l);
				currentCandle.Close = c;
				currentCandle.LastBarTime = tLocal;
			}

			if (!currentCandle.Finalized && tUser >= currentCandle.WindowEnd)
				FinalizeCandle(currentCandle);
		}

		private void OnHtfCandleStarted(HtfCandle c)
		{
			if (pending != null && pending.State == SetupState.WaitingForWindow)
			{
				pending.WindowStart = c.WindowStart;
				pending.WindowEnd = c.WindowEnd;
				pending.State = SetupState.WaitingForMss;
				Note(string.Format("{0}: entry window open {1:MM-dd HH:mm} -> {2:MM-dd HH:mm} ({3}). Marking the MSS levels.",
					pending.Id, c.WindowStart, c.WindowEnd, TimeBoxTimeZone));
			}
		}

		private void FinalizeCandle(HtfCandle c)
		{
			c.Finalized = true;
			HtfCandle range = prevCandle;
			prevCandle = c;
			if (range != null)
				EvaluateCrt(range, c);
		}

		private void EvaluateCrt(HtfCandle range, HtfCandle sweep)
		{
			if (range.IsPartial || sweep.IsPartial)
			{
				Note(string.Format("4H candle {0:MM-dd HH:mm} closed - the first candle after loading is incomplete, not used", sweep.WindowStart));
				return;
			}
			if (OnlyTimeBoxCandle && !range.IsTimeBox)
			{
				Note(string.Format("4H candle {0:MM-dd HH:mm}-{1:HH:mm} ({2}) closed - no CRT check: the range candle must start at {3} (time box)",
					sweep.WindowStart, sweep.WindowEnd, TimeBoxTimeZone, FormatClock(anchor)));
				return;
			}

			string label = string.Format("Range {0:MM-dd HH:mm} H {1} L {2} | Sweep candle H {3} L {4} C {5}",
				range.WindowStart, P(range.High), P(range.Low), P(sweep.High), P(sweep.Low), P(sweep.Close));

			bool sweptHigh = sweep.High > range.High;
			bool sweptLow = sweep.Low < range.Low;
			bool closedInside = sweep.Close < range.High && sweep.Close > range.Low;

			if (!sweptHigh && !sweptLow) { Note(label + " -> no sweep, setup ignored"); return; }
			if (sweptHigh && sweptLow) { Note(label + " -> both ends swept, setup ignored"); return; }
			if (!closedInside) { Note(label + " -> swept but closed outside the range, setup ignored"); return; }

			int dir = sweptHigh ? -1 : 1;
			if ((AllowedDirection == Crt4hDirection.LongOnly && dir < 0) || (AllowedDirection == Crt4hDirection.ShortOnly && dir > 0))
			{
				Note(label + " -> " + (dir > 0 ? "BUY" : "SELL") + " setup skipped (direction filter)");
				return;
			}

			if (pending != null && pending.State != SetupState.Done)
				EndPending("replaced by a newer CRT setup");

			CrtSetup s = new CrtSetup();
			s.Id = "CRT" + (++setupCounter);
			s.Direction = dir;
			s.Range = range;
			s.Sweep = sweep;
			s.RangeHigh = range.High;
			s.RangeLow = range.Low;
			s.RangeMid = RoundPrice((range.High + range.Low) / 2.0);
			s.SweepExtreme = dir < 0 ? sweep.High : sweep.Low;
			s.StopPrice = RoundPrice(dir < 0 ? sweep.High + StopBufferPoints : sweep.Low - StopBufferPoints);
			s.FinalTarget = dir < 0 ? range.Low : range.High;
			s.State = SetupState.WaitingForWindow;
			foreach (LtfSeries x in ltf)
				s.Tracks.Add(new TfTrack { Ser = x });
			pending = s;

			Note(string.Format("{0}: {1} CRT confirmed. {2}. 50% = {3}, stop = {4}, final target = {5}",
				s.Id, dir > 0 ? "BUY" : "SELL", label, P(s.RangeMid), P(s.StopPrice), P(s.FinalTarget)));

			if (ShowDrawings)
			{
				DrawRect(TagPrefix + s.Id + "_range", false, range.FirstBarTime, range.High, range.LastBarTime, range.Low,
					RangeBoxBrush, RangeBoxBrush, BoxOpacity);
				DrawRect(TagPrefix + s.Id + "_sweep", false, sweep.FirstBarTime, sweep.High, sweep.LastBarTime, sweep.Low,
					SweepBoxBrush, SweepBoxBrush, BoxOpacity);
				DrawText(TagPrefix + s.Id + "_label", false, (dir > 0 ? "CRT BUY" : "CRT SELL") + " " + s.Id,
					sweep.FirstBarTime, dir < 0 ? sweep.High : sweep.Low, dir < 0 ? 12 : -12, SweepBoxBrush,
					new SimpleFont("Arial", 11), TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
			}
		}

		private void ManageTrade(DateTime tUser, double high, double low, bool sessionEnding)
		{
			if (trade == null) return;
			if (trade.AwaitingSubmit)
			{
				// signal from this same minute; drop it only if the window is already over
				if (tUser >= trade.WindowEnd || sessionEnding)
				{
					trade.AwaitingSubmit = false;
					trade.State = SetupState.Done;
					NoEntry(trade, "entry window closed before the orders could be sent");
					trade = null;
				}
				return;
			}
			ReleaseTradeIfIdle();
			if (trade == null) return;

			bool windowOver = tUser >= trade.WindowEnd || sessionEnding;
			bool midReached = trade.Direction > 0 ? high >= trade.RangeMid : low <= trade.RangeMid;

			if (trade.State == SetupState.OrderWorking)
			{
				if (windowOver)
					CancelEntries("entry window closed - limit orders not filled");
				else if (CancelIfMidReachedBeforeFill && midReached)
					CancelEntries("price reached 50% of the range before any limit filled");
				return;
			}

			if (trade.State == SetupState.InTrade)
			{
				if (windowOver && AnyEntryAlive(trade))
					CancelEntries("entry window closed - unfilled orders cancelled");
				if (midReached)
					TriggerBreakeven("price reached 50% of the range");
			}
		}

		private bool IsWeekendCutoff(DateTime tLocal)
		{
			DateTime ny = ConvertTz(tLocal, ntTz, nyTz);
			return ny.DayOfWeek == DayOfWeek.Friday && ny.TimeOfDay >= WeekendCutoffNy;
		}

		private void HandleWeekendCutoff()
		{
			if (pending != null)
				EndPending("Friday cut-off - no new trades before the weekend");
			if (trade != null && trade.AwaitingSubmit)
			{
				trade.AwaitingSubmit = false;
				trade.State = SetupState.Done;
				trade = null;
			}
			if (trade != null)
				CancelEntries("Friday cut-off");
			if (Position.MarketPosition != MarketPosition.Flat && !weekendExitSent)
			{
				weekendExitSent = true;
				Note("Friday cut-off - flattening position before the weekend");
				if (Position.MarketPosition == MarketPosition.Long)
					ExitLong();
				else
					ExitShort();
			}
		}

		#endregion

		#region Lower timeframes (5m / 15m): sweep point, MSS, breaker / FVG, entry

		// Adds the 1-minute bar to the 5m / 15m candle it belongs to; a finished candle goes to closedNow.
		private void FeedLtf(LtfSeries x, DateTime tLocal, double o, double h, double l, double c)
		{
			DateTime open = tLocal.AddMinutes(-1);
			DateTime start = open.Date.AddMinutes(Math.Floor(open.TimeOfDay.TotalMinutes / x.Minutes) * x.Minutes);
			if (x.Building != null && x.Building.Start != start)
				CloseLtfBar(x);   // the previous candle never reached its end time (session gap)

			if (x.Building == null)
			{
				LtfBar b = new LtfBar();
				b.Start = start;
				b.End = start.AddMinutes(x.Minutes);
				b.StartUser = ToUser(start);
				b.FirstTime = tLocal;
				b.Time = tLocal;
				b.Open = o;
				b.High = h;
				b.Low = l;
				b.Close = c;
				x.Building = b;
			}
			else
			{
				x.Building.High = Math.Max(x.Building.High, h);
				x.Building.Low = Math.Min(x.Building.Low, l);
				x.Building.Close = c;
				x.Building.Time = tLocal;
			}

			if (tLocal >= x.Building.End)
				CloseLtfBar(x);
		}

		private void CloseLtfBar(LtfSeries x)
		{
			x.Bars.Add(x.Building);
			x.Building = null;
			if (x.Bars.Count > 3000)
			{
				x.Bars.RemoveRange(0, 1000);
				x.Base += 1000;
			}
			closedNow.Add(new KeyValuePair<LtfSeries, int>(x, x.Last));
		}

		private void ProcessLtfClose(DateTime tUser)
		{
			if (pending != null && (pending.State == SetupState.WaitingForMss || pending.State == SetupState.WaitingForEntry))
				UpdateSetup(pending, tUser);
			// limits not filled yet: keep watching the other timeframe for a better breaker / FVG
			if (trade != null && trade != pending && trade.State == SetupState.OrderWorking)
				UpdateSetup(trade, tUser);

			if (ShowDrawings)
			{
				DrawSetup(pending);
				if (trade != pending)
					DrawSetup(trade);
				UpdateStatus();
			}
		}

		private void UpdateSetup(CrtSetup s, DateTime tUser)
		{
			// only candles of the entry window count
			bool inWindow = false;
			foreach (KeyValuePair<LtfSeries, int> kv in closedNow)
			{
				LtfBar b = kv.Key[kv.Value];
				if (b.StartUser >= s.WindowStart && b.StartUser < s.WindowEnd) { inWindow = true; break; }
			}
			if (!inWindow) return;

			// first candle of the entry window: mark the sweep point and the MSS level on each timeframe
			if (!s.Marked)
			{
				s.Marked = true;
				foreach (TfTrack tr in s.Tracks)
				{
					if (!MarkMssLevel(s, tr))
					{
						tr.NoSwing = true;
						Note(string.Format("{0} {1}: no {2} found to the left of the sweep", s.Id, tr.Ser.Name, s.Direction < 0 ? "swing low" : "swing high"));
						continue;
					}
					// the MSS may already have printed after the sweep, inside the sweep candle
					for (int j = tr.AnchorBar + 1; j <= tr.Ser.Last; j++)
					{
						if (IsMssClose(s, tr, j))
						{
							ConfirmMss(s, tr, j);
							break;
						}
					}
				}
				if (s.Tracks.All(t => t.NoSwing))
				{
					if (s == pending) EndPending("no MSS level - setup skipped");
					return;
				}
			}

			// MSS: a candle closing beyond the MSS level of its timeframe
			foreach (KeyValuePair<LtfSeries, int> kv in closedNow)
			{
				TfTrack tr = s.Tracks.FirstOrDefault(t => t.Ser == kv.Key);
				if (tr == null || tr.NoSwing || tr.MssBar >= 0) continue;
				LtfBar b = kv.Key[kv.Value];
				if (b.StartUser < s.WindowStart || b.StartUser >= s.WindowEnd) continue;
				if (IsMssClose(s, tr, kv.Value))
					ConfirmMss(s, tr, kv.Value);
			}

			if (s.State == SetupState.WaitingForMss && s.Tracks.Any(IsEntryMss))
				s.State = SetupState.WaitingForEntry;
			if (!s.Tracks.Any(IsEntryMss))
			{
				s.WhyNot = (need15mMss ? "no 15m MSS - needed " : "no MSS - needed ") + string.Join(" or ", s.Tracks.Where(t => !t.NoSwing && (!need15mMss || t.Ser.Minutes == 15))
					.Select(t => "a " + t.Ser.Name + " close " + (s.Direction < 0 ? "below " : "above ") + P(t.MssLevel)).ToArray());
				if (need15mMss && s.Tracks.Any(t => t.MssBar >= 0))
					s.WhyNot += " (the 5m MSS confirmed, but an entry needs the 15m MSS)";
			}

			if (tUser < s.WindowEnd && (s.State == SetupState.WaitingForEntry || s.State == SetupState.OrderWorking))
				TryEntry(s);
		}

		// an MSS that allows an entry: with "MSS only on 15m" only the 15m one (the 5m MSS only gives backup zones)
		private bool IsEntryMss(TfTrack t)
		{
			return t.MssBar >= 0 && (!need15mMss || t.Ser.Minutes == 15);
		}

		private static bool IsMssClose(CrtSetup s, TfTrack tr, int j)
		{
			return s.Direction < 0 ? tr.Ser[j].Close < tr.MssLevel : tr.Ser[j].Close > tr.MssLevel;
		}

		// Sweep point = the candle that made the sweep candle's high (sell) / low (buy).
		// MSS level   = the FIRST swing low (sell) / swing high (buy) to the LEFT of the sweep point.
		//               Swing strength 1 = 3-candle swing (the middle candle's low is below both neighbours).
		private bool MarkMssLevel(CrtSetup s, TfTrack tr)
		{
			LtfSeries x = tr.Ser;
			int anchorBar = -1;
			double ext = 0;
			for (int i = x.Last; i >= x.Base && x.Last - i <= MaxScanBars; i--)
			{
				LtfBar b = x[i];
				if (b.StartUser < s.Sweep.WindowStart) break;
				if (b.StartUser >= s.Sweep.WindowEnd) continue;
				double v = s.Direction < 0 ? b.High : b.Low;
				if (anchorBar < 0 || (s.Direction < 0 ? v > ext : v < ext))   // ties keep the latest candle
				{
					anchorBar = i;
					ext = v;
				}
			}
			if (anchorBar < 0) return false;

			int n = SwingStrength;
			for (int i = anchorBar - n; i - n >= x.Base && anchorBar - i <= MaxScanBars; i--)
			{
				bool swing = true;
				for (int k = 1; k <= n && swing; k++)
				{
					if (s.Direction < 0)
						swing = x[i - k].Low > x[i].Low && x[i + k].Low >= x[i].Low;
					else
						swing = x[i - k].High < x[i].High && x[i + k].High <= x[i].High;
				}
				if (!swing) continue;

				tr.AnchorBar = anchorBar;
				tr.LegExtreme = ext;
				tr.SwingBar = i;
				tr.MssLevel = s.Direction < 0 ? x[i].Low : x[i].High;
				Note(string.Format("{0} {1}: sweep point {2} at {3:MM-dd HH:mm}. MSS level = first swing {4} to its left: {5} ({6:MM-dd HH:mm})",
					s.Id, x.Name, P(ext), x[anchorBar].Time, s.Direction < 0 ? "low" : "high", P(tr.MssLevel), x[i].Time));
				return true;
			}
			return false;
		}

		private void ConfirmMss(CrtSetup s, TfTrack tr, int bar)
		{
			LtfSeries x = tr.Ser;
			tr.MssBar = bar;

			// Breaker block: the run of CONSECUTIVE opposite-colour candles at/before the swing that was broken
			// (down-close candles at the swing low for sells, up-close candles at the swing high for buys).
			// Its zone is the highest high to the lowest low of those candles.
			tr.BreakerBar = -1;
			tr.BreakerCandles = 0;
			tr.BreakerReported = false;
			for (int i = tr.SwingBar; i >= Math.Max(x.Base, tr.SwingBar - BreakerLookback); i--)
			{
				if (!IsOpposite(s, x[i])) continue;
				int first = i;
				while (first > x.Base && i - first + 1 < BreakerMaxCandles && IsOpposite(s, x[first - 1]))
					first--;
				tr.BreakerBar = first;
				tr.BreakerCandles = i - first + 1;
				tr.BreakerTop = x[first].High;
				tr.BreakerBottom = x[first].Low;
				tr.BreakerBodyEdge = s.Direction < 0 ? Math.Min(x[first].Open, x[first].Close) : Math.Max(x[first].Open, x[first].Close);
				for (int k = first + 1; k <= i; k++)
				{
					tr.BreakerTop = Math.Max(tr.BreakerTop, x[k].High);
					tr.BreakerBottom = Math.Min(tr.BreakerBottom, x[k].Low);
					tr.BreakerBodyEdge = s.Direction < 0
						? Math.Min(tr.BreakerBodyEdge, Math.Min(x[k].Open, x[k].Close))
						: Math.Max(tr.BreakerBodyEdge, Math.Max(x[k].Open, x[k].Close));
				}
				break;
			}

			Note(string.Format("{0} {1}: {2} MSS confirmed {3:MM-dd HH:mm} - close {4} beyond {5}. {6}{7}",
				s.Id, x.Name, s.Direction < 0 ? "bearish" : "bullish", x[bar].Time, P(x[bar].Close), P(tr.MssLevel),
				tr.BreakerBar >= 0
					? "Breaker block (" + tr.BreakerCandles + " candle" + (tr.BreakerCandles > 1 ? "s" : "") + ") " + P(tr.BreakerBottom) + "-" + P(tr.BreakerTop) + " (0.5 = " + P(RoundPrice((tr.BreakerTop + tr.BreakerBottom) / 2.0)) + ")."
					: "No breaker candle found.",
				need15mMss && x.Minutes != 15 ? " 5m zones are a backup - the entry waits for the 15m MSS." : ""));
		}

		// down-close candle for sells, up-close candle for buys
		private static bool IsOpposite(CrtSetup s, LtfBar b)
		{
			return s.Direction < 0 ? b.Close < b.Open : b.Close > b.Open;
		}

		// After an MSS: pick the entry level(s), size the trade and place it. While the limits are still unfilled
		// this runs again on every 5m / 15m candle and moves the orders if a better level has appeared.
		//   Entry model "breaker, else FVG": the breaker block if there is one, otherwise the FVG.
		//   Breakers on both timeframes -> the one with the smaller stop loss (entry closest to the stop); same for FVGs.
		private void TryEntry(CrtSetup s)
		{
			bool working = s == trade;
			if (!working && (trade != null || Position.MarketPosition != MarketPosition.Flat))
			{
				s.WhyNot = "another CRT trade was still open";
				if (!s.BusyReported)
				{
					s.BusyReported = true;
					Note(s.Id + ": entry waiting - another CRT trade is still active");
				}
				return;
			}
			if (FlattenBeforeWeekend && IsWeekendCutoff(Times[1][0]))
				return;

			bool useBreaker = EntryModel != Crt4hEntryModel.FvgOnly;
			bool useFvg = EntryModel != Crt4hEntryModel.BreakerOnly;

			// the levels of working orders stay candidates (a touch without a fill does not remove them)
			EntryLevel bestB = null, bestF = null;
			if (working)
			{
				foreach (EntryLevel lv in s.Levels)
				{
					if (lv.Model == "Breaker") bestB = lv;
					else bestF = lv;
				}
			}
			s.Skips.Clear();
			foreach (TfTrack tr in s.Tracks)
			{
				if (tr.MssBar < 0)
				{
					s.Skips.Add(tr.Ser.Name + ": no MSS");
					continue;
				}
				if (useBreaker && !HasLevel(s, working, "Breaker", tr))
					bestB = Prefer(bestB, FindBreakerLevel(s, tr));
				if (useFvg && !HasLevel(s, working, "FVG", tr))
					bestF = Prefer(bestF, FindFvgLevel(s, tr));
			}

			List<EntryLevel> levels = new List<EntryLevel>();
			if (EntryModel == Crt4hEntryModel.BreakerAndFvg)
			{
				if (bestB != null) levels.Add(bestB);
				if (bestF != null && (bestB == null || Math.Abs(bestF.Entry - bestB.Entry) >= TickSize / 2))
					levels.Add(bestF);
			}
			else if (bestB != null)
				levels.Add(bestB);
			else if (bestF != null)
				levels.Add(bestF);
			if (levels.Count == 0)
			{
				s.WhyNot = "MSS confirmed but no usable breaker / FVG (" + (s.Skips.Count > 0 ? string.Join("; ", s.Skips.ToArray()) : "none found") + ")";
				return;
			}

			// level A = the one price reaches first on the pullback (lower for sells, higher for buys)
			if (levels.Count == 2 && (s.Direction < 0 ? levels[1].Entry < levels[0].Entry : levels[1].Entry > levels[0].Entry))
				levels.Reverse();

			string reason;
			int[] steps = AllocateSteps(levels, out reason);
			if (steps.Sum() == 0)
			{
				if (!working)
				{
					s.WhyNot = reason;
					s.SizeWhy = reason;
				}
				if (!s.SizeReported)
				{
					s.SizeReported = true;
					Note(s.Id + ": " + (working ? "better level not used - " : "no trade - ") + reason);
				}
				return;
			}

			if (!working)
				PlaceEntry(s, levels, steps, null);
			else if (!SamePlacement(s, levels, steps))
				PlaceEntry(s, levels, steps, "better entry - moving the limit order(s) from " + Describe(s, s.Levels) + " to " + Describe(s, levels));
		}

		private static bool HasLevel(CrtSetup s, bool working, string model, TfTrack tr)
		{
			if (!working) return false;
			foreach (EntryLevel lv in s.Levels)
				if (lv.Model == model && lv.Tf == tr.Ser.Name) return true;
			return false;
		}

		// Which of two levels of the same model (breaker / FVG) to use. FifteenMinuteFirst: the 15m one, otherwise
		// (same timeframe, or priority SmallerStop) the one with the smaller stop loss. On a tie the one already held.
		private EntryLevel Prefer(EntryLevel held, EntryLevel other)
		{
			if (other == null) return held;
			if (held == null) return other;
			if (TfPriority == Crt4hTfPriority.FifteenMinuteFirst && held.Tf != other.Tf)
				return other.Tf == "15m" ? other : held;
			return other.RiskPerUnit < held.RiskPerUnit - 1e-9 ? other : held;
		}

		private static bool SamePlacement(CrtSetup s, List<EntryLevel> levels, int[] steps)
		{
			if (s.Levels.Count != levels.Count || s.LevelSteps.Length != steps.Length) return false;
			for (int i = 0; i < levels.Count; i++)
				if (s.Levels[i] != levels[i] || s.LevelSteps[i] != steps[i]) return false;
			return true;
		}

		private string Describe(CrtSetup s, List<EntryLevel> levels)
		{
			return string.Join(" + ", levels.Select(lv => string.Format(CultureInfo.InvariantCulture, "{0} {1} @ {2} ({3:0.##} pt stop)",
				lv.Tf, lv.Rule, P(lv.Entry), Math.Abs(s.StopPrice - lv.Entry))).ToArray());
		}

		// FVG whose third candle is bar j, inside the premium half (sell) / discount half (buy) of the
		// sweep -> MSS leg. Returns false with reason = null when there is no FVG at j.
		private bool FvgAt(CrtSetup s, TfTrack tr, int j, out double top, out double bottom, out string reason)
		{
			LtfSeries x = tr.Ser;
			reason = null;
			if (s.Direction < 0)
			{
				top = x[j - 2].Low;        // bearish FVG: candle 1 low above candle 3 high
				bottom = x[j].High;
			}
			else
			{
				top = x[j].Low;            // bullish FVG: candle 3 low above candle 1 high
				bottom = x[j - 2].High;
			}
			if (top - bottom < Math.Max(MinFvgPoints, TickSize) - 1e-9) return false;

			double legMid = (tr.LegExtreme + tr.MssLevel) / 2.0;
			double mid = (top + bottom) / 2.0;
			if (s.Direction < 0 ? mid <= legMid : mid >= legMid)
			{
				reason = "not in the " + (s.Direction < 0 ? "premium" : "discount") + " half of the sweep -> MSS leg";
				return false;
			}
			return true;
		}

		// FIRST FVG of the sweep -> MSS leg (premium half sells / discount half buys) that passes the entry checks.
		// FVGs whose middle candle is at most one candle after the MSS candle count (same displacement).
		private EntryLevel FindFvgLevel(CrtSetup s, TfTrack tr)
		{
			LtfSeries x = tr.Ser;
			int firstJ = Math.Max(tr.AnchorBar + 2, x.Base + 2);
			int lastJ = Math.Min(x.Last, tr.MssBar + 2);
			string lastReason = null;
			for (int j = firstJ; j <= lastJ; j++)
			{
				double top, bottom;
				string reason;
				if (!FvgAt(s, tr, j, out top, out bottom, out reason))
				{
					if (reason == null) continue;   // no FVG at this candle
				}
				else
				{
					string rule;
					double entry = FvgEntryPrice(s, top, bottom, out rule);
					if (TouchedSince(x[j].Time, entry, s.Direction))
						reason = "price already came back to the entry level";
					else
					{
						EntryLevel lv = ValidateLevel(s, tr, "FVG", rule, top, bottom, entry, j - 2, out reason);
						if (lv != null) return lv;
					}
				}

				lastReason = reason;
				if (j > tr.LastReportedFvgBar)
				{
					tr.LastReportedFvgBar = j;
					Note(string.Format("{0} {1}: FVG {2}-{3} skipped: {4}", s.Id, x.Name, P(bottom), P(top), reason));
				}
			}
			s.Skips.Add(x.Name + " FVG: " + (lastReason ?? "no FVG in the sweep -> MSS move"));
			return null;
		}

		// Breaker block found at the MSS, as long as price has not come back to its entry level since.
		private EntryLevel FindBreakerLevel(CrtSetup s, TfTrack tr)
		{
			if (tr.BreakerBar < 0)
			{
				s.Skips.Add(tr.Ser.Name + " breaker: no opposite-colour candles at the broken swing");
				return null;
			}
			string rule;
			double entry = BreakerEntryPrice(s, tr, out rule);
			if (TouchedSince(tr.Ser[tr.MssBar].Time, entry, s.Direction))
			{
				s.Skips.Add(tr.Ser.Name + " breaker: price already came back to its entry level");
				if (!tr.BreakerReported)
				{
					tr.BreakerReported = true;
					Note(s.Id + " " + tr.Ser.Name + ": price already came back to the breaker entry level - breaker skipped");
				}
				return null;
			}

			string reason;
			EntryLevel lv = ValidateLevel(s, tr, "Breaker", rule, tr.BreakerTop, tr.BreakerBottom, entry, tr.BreakerBar, out reason);
			if (lv == null)
				s.Skips.Add(tr.Ser.Name + " breaker: " + reason);
			if (lv == null && !tr.BreakerReported)
			{
				tr.BreakerReported = true;
				Note(string.Format("{0} {1}: breaker block {2}-{3} skipped: {4}", s.Id, tr.Ser.Name, P(tr.BreakerBottom), P(tr.BreakerTop), reason));
			}
			return lv;
		}

		// Did any 1-minute bar after `afterLocal` (chart time) trade at / beyond the level? (high for sells, low for buys)
		private bool TouchedSince(DateTime afterLocal, double level, int direction)
		{
			for (int i = CurrentBars[1]; i >= 0 && CurrentBars[1] - i < 5000; i--)
			{
				if (BarsArray[1].GetTime(i) <= afterLocal) break;
				if (direction < 0 ? BarsArray[1].GetHigh(i) >= level : BarsArray[1].GetLow(i) <= level) return true;
			}
			return false;
		}

		// FVG limit price.
		//   FVG size <= FvgTouchMaxSize : at the edge price touches first (FVG bottom for sells, top for buys).
		//   bigger                      : just before the midpoint (above it for buys, below it for sells)
		//                                 by FvgEntryOffsetPercent of the FVG height.
		private double FvgEntryPrice(CrtSetup s, double top, double bottom, out string rule)
		{
			if (top - bottom <= FvgTouchMaxSize + 1e-9)
			{
				rule = "FVG touch";
				return RoundPrice(s.Direction < 0 ? bottom : top);
			}
			rule = "FVG, before 0.5";
			double mid = (top + bottom) / 2.0;
			return RoundPrice(mid + s.Direction * (top - bottom) * FvgEntryOffsetPercent / 100.0);
		}

		// Breaker limit price.
		//   breaker size <= BreakerWickMaxSize : middle of the wick price touches first (the lower wick of the
		//                                        breaker candles for sells, the upper wick for buys).
		//   bigger                             : the 0.5 level of the whole breaker block.
		private double BreakerEntryPrice(CrtSetup s, TfTrack tr, out string rule)
		{
			if (tr.BreakerTop - tr.BreakerBottom <= BreakerWickMaxSize + 1e-9)
			{
				rule = "Breaker wick 0.5";
				double wickEdge = s.Direction < 0 ? tr.BreakerBottom : tr.BreakerTop;
				return RoundPrice((wickEdge + tr.BreakerBodyEdge) / 2.0);
			}
			rule = "Breaker 0.5";
			return RoundPrice((tr.BreakerTop + tr.BreakerBottom) / 2.0);
		}

		// Entry level of a zone: must be inside the stop, beyond 50% of the range and not yet traded through.
		private EntryLevel ValidateLevel(CrtSetup s, TfTrack tr, string model, string rule, double top, double bottom, double entry, int firstBar, out string reason)
		{
			reason = null;
			double riskPoints = s.Direction < 0 ? s.StopPrice - entry : entry - s.StopPrice;
			if (riskPoints < TickSize)
			{
				reason = "entry is beyond the stop";
				return null;
			}
			if (s.Direction < 0 ? entry <= s.RangeMid : entry >= s.RangeMid)
			{
				reason = "entry level is not " + (s.Direction < 0 ? "above" : "below") + " 50% of the range";
				return null;
			}
			double last = Closes[1][0];
			if (s.Direction < 0 ? last >= entry : last <= entry)
			{
				reason = "price is already through the entry level";
				return null;
			}

			EntryLevel lv = new EntryLevel();
			lv.Model = model;
			lv.Tf = tr.Ser.Name;
			lv.Rule = rule;
			lv.Top = top;
			lv.Bottom = bottom;
			lv.Entry = entry;
			lv.FirstBar = firstBar;
			lv.ZoneStart = tr.Ser[firstBar].FirstTime;
			lv.RiskPerUnit = riskPoints * Instrument.MasterInstrument.PointValue;
			return lv;
		}

		// Contracts per level. RiskPerTrade: add one contract at a time, alternating between the levels (level A
		// first), while the total risk stays within Risk per trade and the size within Max contracts.
		// FixedRules: 2 contracts if the total risk <= Max total risk for 2 contracts, else 1 if <= Max risk per
		// contract (one per level when there are two levels).
		private int[] AllocateSteps(List<EntryLevel> lv, out string reason)
		{
			reason = null;
			int[] n = new int[lv.Count];
			bool two = lv.Count == 2;

			if (LotMode == Crt4hLotMode.RiskPerTrade)
			{
				double used = 0;
				for (int total = 0; total < maxContracts; total++)
				{
					int pref = two ? total % 2 : 0;
					double rp = lv[pref].RiskPerUnit;
					double ro = two ? lv[1 - pref].RiskPerUnit : 0;
					if (used + rp <= RiskPerTrade + 1e-9)
					{
						n[pref]++;
						used += rp;
					}
					else if (two && used + ro <= RiskPerTrade + 1e-9)
					{
						n[1 - pref]++;
						used += ro;
					}
					else
						break;
				}
				if (n.Sum() == 0)
					reason = string.Format(CultureInfo.InvariantCulture, "risk for the smallest size (1 contract) ${0:0.00} is more than Risk per trade ${1:0.00}",
						lv.Min(x => x.RiskPerUnit), RiskPerTrade);
			}
			else
			{
				double r0 = lv[0].RiskPerUnit, r1 = two ? lv[1].RiskPerUnit : 0;
				if (maxContracts >= 2 && r0 + (two ? r1 : r0) <= MaxRiskTwoLots + 1e-9)
				{
					n[0]++;
					n[two ? 1 : 0]++;
				}
				else if (r0 <= MaxRiskPerLot + 1e-9)
					n[0] = 1;
				else if (two && r1 <= MaxRiskPerLot + 1e-9)
					n[1] = 1;
				else
					reason = string.Format(CultureInfo.InvariantCulture, "risk per contract ${0:0.00} is more than the max ${1:0.00}",
						lv.Min(x => x.RiskPerUnit), MaxRiskPerLot);
			}
			return n;
		}

		// Creates the limit orders for the levels (sent on the 1-minute series). With moveNote set, the setup
		// already has working orders: they are cancelled and replaced by orders with new signal names.
		private void PlaceEntry(CrtSetup s, List<EntryLevel> levels, int[] steps, string moveNote)
		{
			int total = steps.Sum();


			s.AwaitingSubmit = true;    // set first, so cancelling the old orders does not end the setup
			if (moveNote != null)
			{
				Note(s.Id + ": " + moveNote);
				s.Slots.RemoveAll(x => x.Order == null);     // never sent
				foreach (OrderSlot slot in s.Slots)
				{
					if (slot.Replaced) continue;
					slot.Replaced = true;
					if (IsCancellable(slot.Order)) CancelOrder(slot.Order);
				}
				s.Version++;
			}
			string prefix = s.Id + (s.Version > 1 ? "-" + s.Version : "");

			s.Levels = levels;
			s.LevelSteps = steps;
			s.TotalRisk = 0;
			List<OrderSlot> fresh = new List<OrderSlot>();
			for (int i = 0; i < levels.Count; i++)
			{
				// all contracts of a level in one order, target = opposite end of the range (no partial booking)
				string letter = i == 0 ? "A" : "B";
				if (steps[i] > 0)
					fresh.Add(NewSlot(prefix + "_" + letter + "2", levels[i], steps[i], s.FinalTarget, true));
				s.TotalRisk += steps[i] * levels[i].RiskPerUnit;
			}
			s.Slots.AddRange(fresh);
			s.TotalQty = total;
			s.CurrentStop = s.StopPrice;
			s.OrderTime = Times[1][0];
			s.State = SetupState.OrderWorking;
			trade = s;
			if (pending == s) pending = null;

			StringBuilder sb = new StringBuilder();
			foreach (OrderSlot slot in fresh)
				sb.AppendFormat(CultureInfo.InvariantCulture, " | {0} @ {1} ({2} {3}) -> {4} {5}",
					SizeText(slot.Qty), P(slot.Level.Entry), slot.Level.Tf, slot.Level.Rule, slot.IsRunner ? "TP" : "TP1", P(slot.Target));
			Note(string.Format(CultureInfo.InvariantCulture, "{0}: {1} LIMIT {2}, SL {3}, total risk ${4:0.00}{5}",
				s.Id, s.Direction > 0 ? "BUY" : "SELL",
				SizeText(total), P(s.StopPrice), s.TotalRisk, sb));
		}

		private static string SizeText(int contracts)
		{
			return contracts + (contracts == 1 ? " contract" : " contracts");
		}

		private static OrderSlot NewSlot(string signal, EntryLevel level, int qty, double target, bool runner)
		{
			OrderSlot slot = new OrderSlot();
			slot.Signal = signal;
			slot.Level = level;
			slot.Qty = qty;
			slot.Target = target;
			slot.IsRunner = runner;
			return slot;
		}

		// Orders are sent at the end of the 1-minute bar, so in backtests they can only fill on
		// 1-minute bars that come AFTER the candle that produced the signal.
		private void SubmitQueuedEntry()
		{
			if (trade == null || !trade.AwaitingSubmit) return;
			CrtSetup s = trade;
			s.AwaitingSubmit = false;
			List<OrderSlot> toSend = s.Slots.Where(x => !x.Replaced && x.Order == null).ToList();

			// stops / targets must be set BEFORE the entries are submitted (managed approach)
			foreach (OrderSlot slot in toSend)
			{
				SetStopLoss(slot.Signal, CalculationMode.Price, s.StopPrice, false);
				SetProfitTarget(slot.Signal, CalculationMode.Price, slot.Target);
			}
			foreach (OrderSlot slot in toSend)
			{
				Order o = s.Direction > 0
					? EnterLongLimit(1, true, slot.Qty, slot.Level.Entry, slot.Signal)
					: EnterShortLimit(1, true, slot.Qty, slot.Level.Entry, slot.Signal);
				if (o != null) slot.Order = o;
			}
			ReleaseTradeIfIdle();   // in case the orders were ignored / rejected
		}

		#endregion

		#region Order / execution / position events

		protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
			double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
		{
			if (order == null) return;
			if (order.Name == TestSignal)
			{
				testOrder = order;
				if ((orderState == OrderState.Accepted || orderState == OrderState.Working) && !testWorkingLogged)
				{
					testWorkingLogged = true;
					Note("TEST ORDER is " + orderState + " at the broker - orders from the bot reach the market. It is cancelled on the next bar.");
				}
				else if (orderState == OrderState.Rejected)
				{
					testStep = 2;
					Note("TEST ORDER REJECTED: " + error + " " + comment + " - the bot's orders cannot be placed on this account / instrument");
				}
				else if (orderState == OrderState.Cancelled)
				{
					testStep = 2;
					Note("TEST ORDER cancelled - test finished");
				}
				return;
			}
			OrderSlot slot = FindSlot(order.Name);
			if (slot != null) slot.Order = order;

			if (orderState == OrderState.Rejected)
				Note("ORDER REJECTED: " + order.Name + " " + error + " " + comment);

			ReleaseTradeIfIdle();
		}

		protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
			MarketPosition marketPosition, string orderId, DateTime time)
		{
			if (execution == null || execution.Order == null) return;
			Order o = execution.Order;
			if (o.Name == TestSignal)
			{
				Note("TEST ORDER filled unexpectedly - closing it");
				ExitLong(1, quantity, "CRT test exit", TestSignal);
				return;
			}

			OrderSlot entrySlot = FindSlot(o.Name);
			if (entrySlot != null)
			{
				entrySlot.Filled = o.Filled;
				entrySlot.FillPrice = o.AverageFillPrice;
				if (trade == null && lastTrade != null && lastTrade.Slots.Contains(entrySlot))
					trade = lastTrade;   // fill raced a cancel request
				if (trade != null)
				{
					trade.State = SetupState.InTrade;
					lastResult = trade.Id + " " + (trade.Direction > 0 ? "BUY" : "SELL") + ": entry filled @ " + P(o.AverageFillPrice);
					Note(string.Format("{0}: entry {1} filled {2}/{3} @ {4}", trade.Id, o.Name, o.Filled, entrySlot.Qty, P(o.AverageFillPrice)));
					if (entrySlot.Replaced)
						CancelEntries("an order filled just before it could be moved - the moved order(s) are cancelled");
					if (trade.BreakevenDone)
						MoveToBreakeven(entrySlot);
				}
				return;
			}

			OrderSlot exitSlot = FindSlot(o.FromEntrySignal);
			if (exitSlot == null) return;
			exitSlot.Exited += quantity;
			if (trade != null)
				Note(string.Format("{0}: {1} ({2}) filled {3} @ {4}", trade.Id, o.Name, o.FromEntrySignal, quantity, P(price)));

			if (o.Name == "Profit target" && !exitSlot.IsRunner)
				TriggerBreakeven("partial profit booked at 50% of the range");
		}

		protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
		{
			if (marketPosition != MarketPosition.Flat) return;
			if (trade != null && trade.State == SetupState.InTrade)
			{
				CancelEntries("position closed");
				trade.State = SetupState.Done;
				Note(trade.Id + ": position flat - setup complete");
				lastTrade = trade;
				trade = null;
			}
		}

		#endregion

		#region Trade helpers

		private OrderSlot FindSlot(string signal)
		{
			if (string.IsNullOrEmpty(signal)) return null;
			foreach (CrtSetup s in new[] { trade, lastTrade })
			{
				if (s == null) continue;
				foreach (OrderSlot slot in s.Slots)
					if (slot.Signal == signal) return slot;
			}
			return null;
		}

		private void TriggerBreakeven(string reason)
		{
			if (trade == null || trade.BreakevenDone) return;
			trade.BreakevenDone = true;
			CancelEntries("50% of the range reached - unfilled orders cancelled");

			bool moved = false;
			foreach (OrderSlot slot in trade.Slots)
				if (slot.OpenQty() > 0) moved |= MoveToBreakeven(slot);
			if (moved)
				Note(trade.Id + ": stops moved to breakeven (" + reason + ")");
		}

		private bool MoveToBreakeven(OrderSlot slot)
		{
			if (trade == null || slot.OpenQty() <= 0) return false;
			double be = RoundPrice(trade.Direction > 0
				? slot.FillPrice + BreakevenOffsetPoints
				: slot.FillPrice - BreakevenOffsetPoints);

			double reference = State == State.Realtime
				? (trade.Direction > 0 ? GetCurrentBid() : GetCurrentAsk())
				: Closes[1][0];
			bool valid = trade.Direction > 0 ? be < reference : be > reference;

			if (valid)
			{
				SetStopLoss(slot.Signal, CalculationMode.Price, be, false);
				trade.CurrentStop = be;
			}
			else
			{
				// price is already back at/through breakeven: close these contracts at market instead
				if (trade.Direction > 0) ExitLong(1, slot.OpenQty(), "CRT BE exit", slot.Signal);
				else ExitShort(1, slot.OpenQty(), "CRT BE exit", slot.Signal);
			}
			return true;
		}

		private void CancelEntries(string reason)
		{
			if (trade == null) return;
			bool any = false;
			foreach (OrderSlot slot in trade.Slots)
				if (IsCancellable(slot.Order)) any = true;
			if (!any) return;
			if (trade.CancelReason == null) trade.CancelReason = reason;
			if (!trade.CancelLogged)
			{
				trade.CancelLogged = true;
				Note(trade.Id + ": cancelling entry order(s) - " + reason);
			}
			foreach (OrderSlot slot in trade.Slots.ToList())
				if (IsCancellable(slot.Order)) CancelOrder(slot.Order);
		}

		private static bool AnyEntryAlive(CrtSetup s)
		{
			foreach (OrderSlot slot in s.Slots)
				if (IsAlive(slot.Order)) return true;
			return false;
		}

		private void ReleaseTradeIfIdle()
		{
			if (trade == null || trade.State != SetupState.OrderWorking || trade.AwaitingSubmit || trade.LiveCheck) return;
			foreach (OrderSlot slot in trade.Slots)
				if (IsAlive(slot.Order) || HasFill(slot.Order) || slot.Filled > 0) return;
			if (Position.MarketPosition != MarketPosition.Flat) return;
			trade.State = SetupState.Done;
			NoEntry(trade, "limit order(s) " + string.Join(" / ", trade.Levels.Select(l => P(l.Entry)).ToArray()) + " not filled - "
				+ (trade.CancelReason ?? "rejected or ignored by NinjaTrader (turn on 'Trace orders' to see why)"));
			lastTrade = trade;
			trade = null;
		}

		private void EndPending(string reason)
		{
			if (pending == null) return;
			pending.State = SetupState.Done;
			NoEntry(pending, reason);
			pending = null;
		}

		// A confirmed CRT that ended without a trade: one clear log line, a label on the chart and the status box.
		private void NoEntry(CrtSetup s, string reason)
		{
			lastResult = s.Id + " " + (s.Direction > 0 ? "BUY" : "SELL") + ": NO ENTRY - " + reason;
			Note(s.Id + ": NO ENTRY - " + reason);
			if (ShowDrawings && CurrentBars[1] >= 0)
				DrawText(TagPrefix + s.Id + "_noentry", false, s.Id + " no entry: " + reason, Times[1][0], s.SweepExtreme,
					s.Direction < 0 ? 14 : -14, Brushes.Gray, new SimpleFont("Arial", 9), TextAlignment.Right, Brushes.Transparent, Brushes.Transparent, 0);
		}

		// Optional check that orders reach the broker: a tiny BUY LIMIT 5% below the price (it cannot fill in the
		// minute it is live), cancelled again on the next 1-minute bar. The result is printed in the Output window.
		private void RunTestOrder()
		{
			if (testStep == 0)
			{
				testStep = 1;
				if (trade != null || Position.MarketPosition != MarketPosition.Flat)
				{
					testStep = 2;
					Note("TEST ORDER skipped - a CRT trade / position is active");
					return;
				}
				double px = RoundPrice(Closes[1][0] * 0.95);
				Note(string.Format("TEST ORDER: sending BUY LIMIT {0} @ {1} (5% below the price, it will not fill) to account {2}",
					SizeText(1), P(px), Account != null ? Account.Name : "?"));
				testOrder = EnterLongLimit(1, true, 1, px, TestSignal);
				if (testOrder == null)
				{
					testStep = 2;
					Note("TEST ORDER was IGNORED by NinjaTrader - turn on 'Trace orders (debug)' to see why");
				}
			}
			else if (testStep == 1 && IsCancellable(testOrder))
				CancelOrder(testOrder);
		}

		// At the switch from historical bars to live, limit orders placed while the history was processed are not
		// always passed on to the broker (Start behavior "Wait until flat"). If none of them is live, send them again.
		private void ResendIfNotLive()
		{
			if (trade == null || !trade.LiveCheck) return;
			trade.LiveCheck = false;
			if (trade.State != SetupState.OrderWorking || trade.AwaitingSubmit || trade.Levels.Count == 0) return;
			List<OrderSlot> open = trade.Slots.Where(x => !x.Replaced && x.Filled == 0).ToList();
			if (open.Count == 0 || open.Any(x => IsAlive(x.Order))) return;    // carried over to the broker
			foreach (OrderSlot slot in open)
				slot.Order = null;                                            // only existed on the historical bars
			PlaceEntry(trade, trade.Levels, trade.LevelSteps, "strategy is now live - the limit order(s) from the historical bars did not reach the broker, sending them now");
		}

		private static bool IsAlive(Order o)
		{
			if (o == null) return false;
			OrderState st = o.OrderState;
			return st != OrderState.Filled && st != OrderState.Cancelled && st != OrderState.Rejected;
		}

		private static bool IsCancellable(Order o)
		{
			return IsAlive(o) && o.OrderState != OrderState.CancelPending && o.OrderState != OrderState.CancelSubmitted;
		}

		private static bool HasFill(Order o)
		{
			return o != null && o.Filled > 0;
		}

		#endregion

		#region Drawing / status

		// Every drawing goes to this chart AND, when "Share drawings" is on, to CrtDrawingHub, from where the
		// CrtDrawings indicator copies it onto any other chart of the instrument (5m, 15m, 4H ...).
		private void DrawRect(string tag, bool autoScale, DateTime t1, double y1, DateTime t2, double y2, Brush brush, Brush area, int opacity)
		{
			Draw.Rectangle(this, tag, autoScale, t1, y1, t2, y2, brush, area, opacity);
			if (hubKey != null)
				CrtDrawingHub.Put(hubKey, new CrtDrawingHub.Item { Kind = "R", Tag = tag, T1 = t1, Y1 = y1, T2 = t2, Y2 = y2,
					Brush = Serialize.BrushToString(brush), Opacity = opacity });
		}

		private void DrawLine(string tag, bool autoScale, DateTime t1, double y1, DateTime t2, double y2, Brush brush, DashStyleHelper dash, int width)
		{
			Draw.Line(this, tag, autoScale, t1, y1, t2, y2, brush, dash, width);
			if (hubKey != null)
				CrtDrawingHub.Put(hubKey, new CrtDrawingHub.Item { Kind = "L", Tag = tag, T1 = t1, Y1 = y1, T2 = t2, Y2 = y2,
					Brush = Serialize.BrushToString(brush), Dash = dash, Width = width });
		}

		private void DrawText(string tag, bool autoScale, string text, DateTime t, double y, int yOffset, Brush brush, SimpleFont font,
			TextAlignment align, Brush outline, Brush area, int opacity)
		{
			Draw.Text(this, tag, autoScale, text, t, y, yOffset, brush, font, align, outline, area, opacity);
			if (hubKey != null)
				CrtDrawingHub.Put(hubKey, new CrtDrawingHub.Item { Kind = "T", Tag = tag, Text = text, T1 = t, Y1 = y, YOffset = yOffset,
					Brush = Serialize.BrushToString(brush), FontSize = font != null ? font.Size : 10, Align = align });
		}

		private void DrawStatus(string tag, string text)
		{
			Draw.TextFixed(this, tag, text, TextPosition.TopLeft);
			if (hubKey != null)
				CrtDrawingHub.SetStatus(hubKey, text);
		}

		private void RemoveDraw(string tag)
		{
			RemoveDrawObject(tag);
			if (hubKey != null)
				CrtDrawingHub.Remove(hubKey, tag);
		}

		// Range levels, MSS, breaker block and first FVG of each timeframe (zones with their 0.5 middle line)
		// and the order levels. Redrawn on every 5m / 15m candle while the setup is active.
		private void DrawSetup(CrtSetup s)
		{
			if (s == null || s.State == SetupState.WaitingForWindow || s.State == SetupState.Done) return;
			DateTime now = Times[1][0];
			string id = TagPrefix + s.Id;

			DrawLine(id + "_rh", false, s.Range.FirstBarTime, s.RangeHigh, now, s.RangeHigh, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(id + "_rl", false, s.Range.FirstBarTime, s.RangeLow, now, s.RangeLow, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(id + "_rm", false, s.Range.FirstBarTime, s.RangeMid, now, s.RangeMid, Brushes.Gray, DashStyleHelper.Dash, 1);

			foreach (TfTrack tr in s.Tracks)
			{
				LtfSeries x = tr.Ser;
				string tf = x.Name;

				// MSS: dashed level while waiting for the break, solid line + text once it is broken
				// (with "MSS only on 15m" the 5m MSS is not drawn; its zones are)
				if (tr.SwingBar >= 0 && x.Has(tr.SwingBar) && (!need15mMss || x.Minutes == 15))
				{
					DateTime swingTime = x[tr.SwingBar].FirstTime;
					if (tr.MssBar < 0)
					{
						DrawLine(id + "_mss" + tf, false, swingTime, tr.MssLevel, now, tr.MssLevel, MssBrush, DashStyleHelper.Dash, 1);
					}
					else if (x.Has(tr.MssBar))
					{
						DrawLine(id + "_mss" + tf, false, swingTime, tr.MssLevel, x[tr.MssBar].Time, tr.MssLevel,
							MssBrush, DashStyleHelper.Solid, MssLineWidth);
						if (!string.IsNullOrWhiteSpace(MssText))
							DrawText(id + "_msst" + tf, false, MssText + " " + tf, x[(tr.SwingBar + tr.MssBar) / 2].Time, tr.MssLevel,
								s.Direction < 0 ? -(MssTextSize + 4) : MssTextSize + 4, MssBrush, new SimpleFont("Arial", MssTextSize),
								TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
					}
				}

				if (tr.BreakerBar >= 0 && x.Has(tr.BreakerBar))
					DrawZone(id + "_bb" + tf, "BB " + tf, x[tr.BreakerBar].FirstTime, tr.BreakerTop, tr.BreakerBottom, now, BreakerBrush, BreakerMidBrush);

				FindFirstFvgForDisplay(s, tr);
				if (tr.ShowFvgBar >= 0 && x.Has(tr.ShowFvgBar - 2))
					DrawZone(id + "_fvg" + tf, "FVG " + tf, x[tr.ShowFvgBar - 2].FirstTime, tr.ShowFvgTop, tr.ShowFvgBottom, now, FvgBrush, FvgMidBrush);
				foreach (EntryLevel lv in s.Levels)      // an FVG used for the entry that is not the one shown above
					if (lv.Model == "FVG" && lv.Tf == tf && lv.FirstBar != tr.ShowFvgBar - 2)
						DrawZone(id + "_zone" + tf, "FVG " + tf, lv.ZoneStart, lv.Top, lv.Bottom, now, FvgBrush, FvgMidBrush);
			}

			if (s.State == SetupState.OrderWorking || s.State == SetupState.InTrade)
			{
				for (int i = 0; i < s.Levels.Count; i++)
					DrawLine(id + "_entry" + i, false, s.OrderTime, s.Levels[i].Entry, now, s.Levels[i].Entry, Brushes.Cyan, DashStyleHelper.Solid, 2);
				if (s.Levels.Count < 2)
					RemoveDraw(id + "_entry1");
				DrawLine(id + "_sl", false, s.OrderTime, s.CurrentStop, now, s.CurrentStop, Brushes.Red, DashStyleHelper.Solid, 2);
				if (s.Slots.Any(x => !x.Replaced && !x.IsRunner))
					DrawLine(id + "_tp1", false, s.OrderTime, s.RangeMid, now, s.RangeMid, Brushes.LimeGreen, DashStyleHelper.Dash, 2);
				if (s.Slots.Any(x => !x.Replaced && x.IsRunner))
					DrawLine(id + "_tp2", false, s.OrderTime, s.FinalTarget, now, s.FinalTarget, Brushes.LimeGreen, DashStyleHelper.Solid, 2);
			}
		}

		// Zone box from its first candle to `end`, plus its 0.5 middle line (colour / width / style from the
		// settings) with a price label.
		private void DrawZone(string tag, string name, DateTime start, double top, double bottom, DateTime end, Brush brush, Brush midBrush)
		{
			DrawRect(tag, false, start, top, end, bottom, brush, brush, ZoneOpacity);
			if (ShowMidLines)
			{
				double mid = RoundPrice((top + bottom) / 2.0);
				Brush mb = midBrush ?? brush;
				DrawLine(tag + "_mid", false, start, mid, end, mid, mb, MidLineStyle, MidLineWidth);
				DrawText(tag + "_midt", false, name + " 0.5  " + P(mid), start, mid, 8, mb,
					new SimpleFont("Arial", 9), TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
			}
		}

		// The first FVG of the sweep -> MSS leg on one timeframe, shown on the chart even when it is not traded.
		private void FindFirstFvgForDisplay(CrtSetup s, TfTrack tr)
		{
			LtfSeries x = tr.Ser;
			if (tr.MssBar < 0 || tr.FvgScanDone || tr.ShowFvgBar >= 0) return;
			int lastJ = Math.Min(x.Last, tr.MssBar + 2);
			for (int j = Math.Max(tr.AnchorBar + 2, x.Base + 2); j <= lastJ; j++)
			{
				double top, bottom;
				string reason;
				if (FvgAt(s, tr, j, out top, out bottom, out reason))
				{
					tr.ShowFvgBar = j;
					tr.ShowFvgTop = top;
					tr.ShowFvgBottom = bottom;
					break;
				}
			}
			if (x.Last >= tr.MssBar + 2)
				tr.FvgScanDone = true;
		}

		private string TimeframesText()
		{
			return string.Join(" + ", ltf.Select(x => x.Name).ToArray());
		}

		private void UpdateStatus()
		{
			string mode = string.Format("4H range starts {0} ({1}){2} | LTF {3} | entry: {4} | size: {5}", FormatClock(anchor), TimeBoxTimeZone,
				OnlyTimeBoxCandle ? "" : " - every 4H candle", TimeframesText(), EntryModel,
				(LotMode == Crt4hLotMode.RiskPerTrade ? "risk $" + RiskPerTrade.ToString("0.##", CultureInfo.InvariantCulture) + " per trade" : "fixed 1/2-contract rules")
				+ ", max " + SizeText(maxContracts));

			string state;
			if (trade != null && (trade.State == SetupState.OrderWorking || trade.State == SetupState.InTrade))
			{
				StringBuilder sb = new StringBuilder();
				foreach (EntryLevel lv in trade.Levels)
				{
					int q = trade.Slots.Where(x => !x.Replaced && x.Level == lv).Sum(x => x.Qty);
					sb.AppendFormat(" {0} @ {1} ({2} {3});", SizeText(q), P(lv.Entry), lv.Tf, lv.Rule);
				}
				state = string.Format("{0} {1}: {2}{3} SL {4}", trade.Id,
					trade.State == SetupState.OrderWorking ? (trade.Direction > 0 ? "BUY limits working" : "SELL limits working") : (trade.Direction > 0 ? "LONG" : "SHORT"),
					SizeText(trade.TotalQty) + ":", sb, P(trade.CurrentStop));
			}
			else if (pending != null && pending.State == SetupState.WaitingForWindow)
				state = pending.Id + ": CRT confirmed - waiting for the next candle";
			else if (pending != null && pending.State == SetupState.WaitingForMss)
				state = pending.Id + ": entry window open - waiting for the " + (need15mMss ? "15m " : "") + "MSS (close beyond the swing left of the sweep)";
			else if (pending != null && pending.State == SetupState.WaitingForEntry)
				state = pending.Id + ": MSS confirmed (" + string.Join(", ", pending.Tracks.Where(t => t.MssBar >= 0).Select(t => t.Ser.Name).ToArray()) + ") - waiting for breaker / FVG entry";
			else
				state = "Waiting for range candle + sweep";

			DrawStatus(TagPrefix + "status", "CRT | " + mode + "\n" + state + (lastResult != null ? "\nLast: " + lastResult : "")
				+ (chartWarning != null ? "\n" + chartWarning : ""));
		}

		#endregion

		#region Utilities

		private double RoundPrice(double price)
		{
			return Instrument.MasterInstrument.RoundToTickSize(price);
		}

		private string P(double price)
		{
			return Instrument != null ? Instrument.MasterInstrument.FormatPrice(price) : price.ToString(CultureInfo.InvariantCulture);
		}

		private static string FormatClock(TimeSpan t)
		{
			return new DateTime(2000, 1, 1).Add(t).ToString("h:mm tt", CultureInfo.InvariantCulture);
		}

		private static TimeSpan To24h(int hour12, int minute, Crt4hAmPm ampm)
		{
			int h = hour12 % 12;
			if (ampm == Crt4hAmPm.PM) h += 12;
			return new TimeSpan(h, minute, 0);
		}

		// Start of the 4H window (time box grid anchored at the chosen start time).
		private DateTime WindowStartFor(DateTime userTime)
		{
			DateTime a = userTime.Date + anchor;
			if (userTime < a) a = a.AddDays(-1);
			int k = (int)Math.Floor((userTime - a).TotalMinutes / HtfMinutes);
			return a.AddMinutes((double)k * HtfMinutes);
		}

		private DateTime ToUser(DateTime chartTime)
		{
			return sameTz ? chartTime : ConvertTz(chartTime, ntTz, userTz);
		}

		private static DateTime ConvertTz(DateTime t, TimeZoneInfo from, TimeZoneInfo to)
		{
			if (from == null || to == null || from.Id == to.Id) return t;
			try { return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), from, to); }
			catch { return t; }
		}

		private static TimeZoneInfo FindTimeZone(string id)
		{
			try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
			catch { return null; }
		}

		private TimeZoneInfo ResolveTimeZone(Crt4hTimeZone z)
		{
			string id = null;
			switch (z)
			{
				case Crt4hTimeZone.NewYork: id = "Eastern Standard Time"; break;
				case Crt4hTimeZone.Chicago: id = "Central Standard Time"; break;
				case Crt4hTimeZone.London: id = "GMT Standard Time"; break;
				case Crt4hTimeZone.India: id = "India Standard Time"; break;
			}
			if (id == null) return ntTz;
			TimeZoneInfo tzInfo = FindTimeZone(id);
			if (tzInfo == null)
			{
				Print("[CRT] Time zone '" + id + "' not found - using the NinjaTrader time zone instead.");
				return ntTz;
			}
			return tzInfo;
		}

		// Position size = whole futures contracts, up to Max contracts.
		private void SetupSizing()
		{
			maxContracts = Math.Max(1, MaxContracts);
		}

		private void ValidateChart()
		{
			// the strategy builds its own 5m / 15m candles; the chart timeframe only affects the drawings
			if (BarsArray[0].BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsArray[0].BarsPeriod.Value > 15)
				chartWarning = "Note: the drawings are easiest to read on a 5 minute chart.";
			if (chartWarning != null)
				Print("[CRT] " + chartWarning);
			Print("[CRT] Lower timeframes: " + TimeframesText() + " (candles built from the 1 minute series)");
			Print("[CRT] Time box: " + TimeBoxText());
			if (Instrument != null)
			{
				string nm = Instrument.MasterInstrument.Name.ToUpperInvariant();
				if (!nm.Contains("XAU") && nm != "GC" && nm != "MGC")
					Print("[CRT] Note: this strategy is tuned for gold futures (GC / MGC); running on " + Instrument.MasterInstrument.Name + ".");
				Print(string.Format(CultureInfo.InvariantCulture, "[CRT] Size: whole futures contracts, max {0}. 1 contract = ${1:0.##} per point (GC $100, MGC $10).",
					maxContracts, Instrument.MasterInstrument.PointValue));
				if (Instrument.MasterInstrument.InstrumentType != InstrumentType.Future)
					Print("[CRT] Note: " + Instrument.FullName + " is not a futures instrument - this strategy sizes in whole contracts.");
			}
		}

		private void Note(string message)
		{
			if (!EnableLog) return;
			DateTime t = CurrentBars[BarsInProgress] >= 0 ? Times[BarsInProgress][0] : DateTime.MinValue;
			Print(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd HH:mm} [CRT] {1}", t, message));
		}

		#endregion

		#region Properties

		[NinjaScriptProperty]
		[Display(Name = "Time box time zone", Description = "Time zone of the time box below. NewYork is standard for CME futures.", Order = 1, GroupName = "1. CRT Range (Time Box)")]
		public Crt4hTimeZone TimeBoxTimeZone { get; set; }

		[NinjaScriptProperty]
		[Range(1, 12)]
		[Display(Name = "Range start - hour (1-12)", Description = "Start of the 4H range candle. Sweep candle = next 4H, entry candle = the 4H after that.", Order = 2, GroupName = "1. CRT Range (Time Box)")]
		public int RangeStartHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Range start - minute", Order = 3, GroupName = "1. CRT Range (Time Box)")]
		public int RangeStartMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Range start - AM/PM", Order = 4, GroupName = "1. CRT Range (Time Box)")]
		public Crt4hAmPm RangeStartAmPm { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Only the time-box candle", Description = "True = only the 4H candle that starts at the time box can be a range candle. False = every 4H candle (grid anchored at the time box).", Order = 5, GroupName = "1. CRT Range (Time Box)")]
		public bool OnlyTimeBoxCandle { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Lower timeframes", Description = "Candles the MSS, breaker block and FVG are looked for on: 5 minute and 15 minute (default), 5m only or 15m only.", Order = 0, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public Crt4hLowerTimeframes LowerTimeframes { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "MSS only on 15m", Description = "True = no entry until a 15 minute candle closes beyond the 15m MSS level; the 5m MSS only provides backup zones (5m breaker / FVG) and is not drawn. False = the 5m or the 15m MSS.", Order = 1, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public bool MssOnly15m { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Timeframe priority", Description = "FifteenMinuteFirst = a 15m breaker (or FVG) is used before a 5m one. SmallerStop = the one with the smaller stop loss.", Order = 2, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public Crt4hTfPriority TfPriority { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Swing strength (bars each side)", Description = "1 = 3-candle swing. The MSS level is the first swing to the left of the sweep point.", Order = 3, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public int SwingStrength { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Entry model", Description = "BreakerElseFvg = the breaker block if there is one, otherwise the FVG. BreakerAndFvg = limits at both (contracts split). BreakerOnly / FvgOnly = only that one.", Order = 4, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public Crt4hEntryModel EntryModel { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Min FVG size (points)", Order = 5, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double MinFvgPoints { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "FVG touch entry: max FVG size (points)", Description = "FVG of this size or smaller: the limit is placed where price first touches the FVG (its bottom for sells, its top for buys).", Order = 6, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double FvgTouchMaxSize { get; set; }

		[NinjaScriptProperty]
		[Range(0, 50)]
		[Display(Name = "Bigger FVG: entry before midpoint (% of FVG)", Description = "FVG bigger than the touch size: the limit sits this % of the FVG height before its midpoint (above it for buys, below it for sells). 0 = exactly at the midpoint.", Order = 7, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double FvgEntryOffsetPercent { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Breaker wick entry: max breaker size (points)", Description = "Breaker block of this size or smaller: the limit is placed at the middle of the wick price touches first (lower wick for sells, upper wick for buys). Bigger: at the 0.5 level of the block.", Order = 8, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double BreakerWickMaxSize { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Stop buffer (points)", Description = "Extra points beyond the sweep candle high/low for the stop loss.", Order = 9, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double StopBufferPoints { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Position size mode", Description = "RiskPerTrade = contracts worked out from Risk per trade. FixedRules = 2 contracts if total risk <= Max total risk for 2 contracts, else 1 if <= Max risk per contract.", Order = 1, GroupName = "3. Risk & Position Size")]
		public Crt4hLotMode LotMode { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Risk per trade ($)", Description = "Contracts = Risk per trade / (stop points x $ per point of 1 contract), rounded down, up to Max contracts. No trade if 1 contract risks more.", Order = 2, GroupName = "3. Risk & Position Size")]
		public double RiskPerTrade { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Max contracts", Description = "Upper limit on the number of contracts of one trade (default 2). All contracts target the opposite end of the range.", Order = 3, GroupName = "3. Risk & Position Size")]
		public int MaxContracts { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Fixed rules: max total risk for 2 contracts ($)", Order = 4, GroupName = "3. Risk & Position Size")]
		public double MaxRiskTwoLots { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Fixed rules: max risk per contract ($)", Order = 5, GroupName = "3. Risk & Position Size")]
		public double MaxRiskPerLot { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Breakeven offset (points)", Description = "0 = stop exactly at entry. A small offset covers spread / commission.", Order = 6, GroupName = "3. Risk & Position Size")]
		public double BreakevenOffsetPoints { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Cancel if 50% hit before fill", Description = "Cancel the limit entries if price reaches 50% of the range before any of them fills.", Order = 7, GroupName = "3. Risk & Position Size")]
		public bool CancelIfMidReachedBeforeFill { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Allowed direction", Order = 8, GroupName = "3. Risk & Position Size")]
		public Crt4hDirection AllowedDirection { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Flatten before weekend", Description = "Friday 4:45 PM New York: cancel entries and close any open position. Turn off for markets that trade at the weekend.", Order = 1, GroupName = "4. Session")]
		public bool FlattenBeforeWeekend { get; set; }

		[Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
		public bool ShowDrawings { get; set; }

		[Display(Name = "Print log to Output window", Order = 2, GroupName = "5. Display")]
		public bool EnableLog { get; set; }

		[Display(Name = "Share drawings (CrtDrawings indicator)", Description = "Lets the CrtDrawings indicator show this strategy's drawings on other charts of the same instrument (5m, 15m, 4H ...).", Order = 2, GroupName = "5. Display")]
		public bool ShareDrawings { get; set; }

		[Display(Name = "Trace orders (debug)", Description = "Also print NinjaTrader's own order messages, e.g. why an order was ignored or rejected.", Order = 1, GroupName = "6. Diagnostics")]
		public bool TraceOrdersDebug { get; set; }

		[Display(Name = "Send test order when live", Description = "When the strategy goes live: a tiny BUY LIMIT 5% below the price, cancelled one minute later, to check that orders reach your broker. The result is printed in the Output window.", Order = 2, GroupName = "6. Diagnostics")]
		public bool SendTestOrder { get; set; }

		[XmlIgnore]
		[Display(Name = "CRT range box colour", Order = 3, GroupName = "5. Display")]
		public Brush RangeBoxBrush { get; set; }

		[Browsable(false)]
		public string RangeBoxBrushSerializable
		{
			get { return Serialize.BrushToString(RangeBoxBrush); }
			set { RangeBoxBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Sweep candle box colour", Order = 4, GroupName = "5. Display")]
		public Brush SweepBoxBrush { get; set; }

		[Browsable(false)]
		public string SweepBoxBrushSerializable
		{
			get { return Serialize.BrushToString(SweepBoxBrush); }
			set { SweepBoxBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Box fill opacity (%)", Description = "0 = outline only, 100 = solid.", Order = 5, GroupName = "5. Display")]
		public int BoxOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Breaker block colour", Order = 6, GroupName = "5. Display")]
		public Brush BreakerBrush { get; set; }

		[Browsable(false)]
		public string BreakerBrushSerializable
		{
			get { return Serialize.BrushToString(BreakerBrush); }
			set { BreakerBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "FVG colour", Order = 7, GroupName = "5. Display")]
		public Brush FvgBrush { get; set; }

		[Browsable(false)]
		public string FvgBrushSerializable
		{
			get { return Serialize.BrushToString(FvgBrush); }
			set { FvgBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Breaker / FVG fill opacity (%)", Order = 8, GroupName = "5. Display")]
		public int ZoneOpacity { get; set; }

		[Display(Name = "Show 0.5 middle lines", Description = "Line + price label at the 0.5 level of the breaker block and of the FVG.", Order = 9, GroupName = "5. Display")]
		public bool ShowMidLines { get; set; }

		[XmlIgnore]
		[Display(Name = "Breaker 0.5 line colour", Order = 10, GroupName = "5. Display")]
		public Brush BreakerMidBrush { get; set; }

		[Browsable(false)]
		public string BreakerMidBrushSerializable
		{
			get { return Serialize.BrushToString(BreakerMidBrush); }
			set { BreakerMidBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "FVG 0.5 line colour", Order = 11, GroupName = "5. Display")]
		public Brush FvgMidBrush { get; set; }

		[Browsable(false)]
		public string FvgMidBrushSerializable
		{
			get { return Serialize.BrushToString(FvgMidBrush); }
			set { FvgMidBrush = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "0.5 line width", Order = 12, GroupName = "5. Display")]
		public int MidLineWidth { get; set; }

		[Display(Name = "0.5 line style", Description = "Dash, Dot, Solid, ...", Order = 13, GroupName = "5. Display")]
		public DashStyleHelper MidLineStyle { get; set; }

		[XmlIgnore]
		[Display(Name = "MSS line colour", Order = 14, GroupName = "5. Display")]
		public Brush MssBrush { get; set; }

		[Browsable(false)]
		public string MssBrushSerializable
		{
			get { return Serialize.BrushToString(MssBrush); }
			set { MssBrush = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "MSS line width", Order = 15, GroupName = "5. Display")]
		public int MssLineWidth { get; set; }

		[Display(Name = "MSS text", Description = "Text written on the MSS line. Leave empty for no text. The timeframe is added (e.g. MSS 15m).", Order = 16, GroupName = "5. Display")]
		public string MssText { get; set; }

		[Range(6, 30)]
		[Display(Name = "MSS text size", Order = 17, GroupName = "5. Display")]
		public int MssTextSize { get; set; }

		#endregion
	}

	// Drawings of a running CrtStrategy, per instrument, for the CrtDrawings indicator on other charts.
	// Strategy and indicators run on different threads: everything is behind one lock, items are never changed
	// after they are stored, and brushes travel as strings.
	public static class CrtDrawingHub
	{
		public class Item
		{
			public string Kind;          // "R" rectangle, "L" line, "T" text
			public string Tag, Text, Brush;
			public DateTime T1, T2;
			public double Y1, Y2, FontSize;
			public int Opacity, Width, YOffset;
			public DashStyleHelper Dash;
			public TextAlignment Align;

			public bool SameAs(Item o)
			{
				return o != null && Kind == o.Kind && Tag == o.Tag && Text == o.Text && Brush == o.Brush && T1 == o.T1 && T2 == o.T2
					&& Y1 == o.Y1 && Y2 == o.Y2 && FontSize == o.FontSize && Opacity == o.Opacity && Width == o.Width
					&& YOffset == o.YOffset && Dash == o.Dash && Align == o.Align;
			}
		}

		private class Board
		{
			public readonly Dictionary<string, Item> Items = new Dictionary<string, Item>();
			public string Status = "";
			public long Version = 1;
		}

		private static readonly object Sync = new object();
		private static readonly Dictionary<string, Board> Boards = new Dictionary<string, Board>();

		private static Board Get(string key)
		{
			Board b;
			if (!Boards.TryGetValue(key, out b))
			{
				b = new Board();
				Boards[key] = b;
			}
			return b;
		}

		// A strategy (re)starts on this instrument: drop the drawings of an earlier run.
		public static void Begin(string key)
		{
			lock (Sync)
			{
				Board b = Get(key);
				b.Items.Clear();
				b.Status = "";
				b.Version++;
			}
		}

		public static void Put(string key, Item item)
		{
			lock (Sync)
			{
				Board b = Get(key);
				Item old;
				if (b.Items.TryGetValue(item.Tag, out old) && old.SameAs(item)) return;
				b.Items[item.Tag] = item;
				b.Version++;
			}
		}

		public static void Remove(string key, string tag)
		{
			lock (Sync)
			{
				Board b = Get(key);
				if (b.Items.Remove(tag)) b.Version++;
			}
		}

		public static void SetStatus(string key, string text)
		{
			lock (Sync)
			{
				Board b = Get(key);
				if (b.Status == text) return;
				b.Status = text;
				b.Version++;
			}
		}

		// All drawings of the instrument, or null when nothing changed since `version`.
		public static List<Item> Read(string key, ref long version, out string status)
		{
			lock (Sync)
			{
				Board b;
				if (!Boards.TryGetValue(key, out b))
				{
					status = "CRT | waiting for CrtStrategy to run on a chart of " + key;
					if (version == 0) return null;
					version = 0;
					return new List<Item>();
				}
				status = b.Status;
				if (b.Version == version) return null;
				version = b.Version;
				return new List<Item>(b.Items.Values);
			}
		}
	}
}
