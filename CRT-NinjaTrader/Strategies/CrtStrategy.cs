//
// CRT Strategy (4H) - Candle Range Theory automation for NinjaTrader 8, tuned for XAUUSD (gold)
//
// Point = 1.00 of price (XAUUSD 2650.00 -> 2651.00). Sizes are in lots: 1 lot = "Units per lot" (100 oz)
// for spot / CFD gold; on gold futures (GC, MGC) 1 lot = 1 contract.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//          (delete the old MnqCrtStrategy.cs if you installed an earlier version)
//          then open New > NinjaScript Editor and press F5 to compile.
//
// Chart:   5 minute or 15 minute bars (the lower timeframe). The strategy adds a 1 minute series itself
//          (used to build the 4H candles from your time box and to manage orders precisely).
//
// Rules (buy and sell model, 4H range candle):
//   1. Range candle   = the 4H candle that starts at your time box (wicks included).
//   2. Sweep candle   = the next 4H candle. It must trade beyond ONE end of the range and close back
//                       inside the range. High swept -> SELL (target range low). Low swept -> BUY
//                       (target range high). No sweep -> setup ignored.
//   3. Entry candle   = the 4H candle after the sweep. On the lower timeframe:
//                         - MSS level = the first 3-candle swing to the LEFT of the sweep point. A close beyond it = MSS.
//                         - Breaker block = the run of consecutive opposite-colour candles at the broken swing.
//                             size <= 6 points : entry at the middle of its wick (the wick price touches first)
//                             bigger           : entry at its 0.5 level
//                         - FVG = the FIRST FVG of the sweep -> MSS leg (premium half sells / discount half buys).
//                             size <= 4 points : entry when price touches the FVG (its near edge)
//                             bigger           : entry just before its midpoint (15% of the FVG height)
//                         - Both present -> the lots are split between the two limit orders.
//   4. Stop loss      = previous 4H candle (the sweep candle) high for sells / low for buys.
//   5. Size           = Risk per trade ($) / risk per lot step, rounded down (or the fixed 1/2-lot rules).
//                       Part of the lots (default 50%) books at 50% of the range, the rest runs to the
//                       opposite end. When 50% is reached the stops of the open lots move to breakeven.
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
	public enum Crt4hEntryModel { BreakerAndFvg, BreakerOnly, FvgOnly }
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

		private enum SetupState { WaitingForWindow, WaitingForMss, WaitingForEntry, OrderWorking, InTrade, Done }

		// A price level the strategy can enter at (breaker block 0.5 or FVG 0.5).
		private class EntryLevel
		{
			public string Model;               // "Breaker" or "FVG"
			public string Rule;                // how the entry price was chosen (e.g. "FVG touch")
			public double Top, Bottom, Entry;
			public int FirstBar;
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

			public int AnchorBar = -1;         // LTF candle of the sweep high (sell) / low (buy)
			public int MssBar = -1;
			public int MssSwingBar = -1;
			public double MssLevel;
			public double LegExtreme;
			public int LastReportedFvgBar = -1;

			public int ShowFvgBar = -1;        // first FVG of the leg (third candle), for the chart
			public double ShowFvgTop, ShowFvgBottom;
			public bool FvgScanDone;

			public int BreakerBar = -1;        // first candle of the breaker block (-1 = none)
			public int BreakerCandles;         // number of consecutive candles in the breaker block
			public double BreakerTop, BreakerBottom;
			public double BreakerBodyEdge;     // lowest body (sells) / highest body (buys) of the breaker candles
			public bool BreakerReported;
			public bool BusyReported;
			public bool SizeReported;

			public List<EntryLevel> Levels = new List<EntryLevel>();
			public List<OrderSlot> Slots = new List<OrderSlot>();
			public int TotalQty;               // units
			public double TotalLots;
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
		private int ltfMinutes;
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

		// position size units: on spot / CFD gold 1 lot = UnitsPerLot units (oz); on futures 1 lot = 1 contract
		private bool isFuture;
		private double unitsPerLot;
		private double lotStep;
		private int unitsPerStep;
		private int stepsPerLot;
		private int maxSteps;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = @"CRT (Candle Range Theory) on the 4H, tuned for XAUUSD. Range candle from a time box (AM/PM), sweep + close back inside, LTF MSS from the first swing left of the sweep, limit entries at the breaker block 0.5 and first FVG 0.5, stop at the sweep candle, risk-based position size with 50% partial and breakeven.";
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

				SwingStrength = 1;
				EntryModel = Crt4hEntryModel.BreakerAndFvg;
				MinFvgPoints = 0.2;
				FvgTouchMaxSize = 4;
				FvgEntryOffsetPercent = 15;
				BreakerWickMaxSize = 6;
				StopBufferPoints = 0;

				LotMode = Crt4hLotMode.RiskPerTrade;
				RiskPerTrade = 300;
				UnitsPerLot = 100;
				LotStep = 0.01;
				MaxLots = 1;
				PartialPercent = 50;
				MaxRiskTwoLots = 300;
				MaxRiskPerLot = 215;
				BreakevenOffsetPoints = 0;
				CancelIfMidReachedBeforeFill = true;
				AllowedDirection = Crt4hDirection.Both;

				FlattenBeforeWeekend = true;
				ShowDrawings = true;
				EnableLog = true;
				RangeBoxBrush = Brushes.DodgerBlue;
				SweepBoxBrush = Brushes.Orange;
				BoxOpacity = 10;
				BreakerBrush = Brushes.MediumPurple;
				FvgBrush = Brushes.Goldenrod;
				ZoneOpacity = 25;
				ShowMidLines = true;
				MssBrush = Brushes.Magenta;
				MssLineWidth = 2;
				MssText = "MSS";
				MssTextSize = 11;
			}
			else if (State == State.Configure)
			{
				// 1-minute series: builds the time-box candles and manages orders bar-by-bar.
				AddDataSeries(BarsPeriodType.Minute, 1);
			}
			else if (State == State.DataLoaded)
			{
				ntTz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
				userTz = ResolveTimeZone(TimeBoxTimeZone);
				nyTz = FindTimeZone("Eastern Standard Time") ?? ntTz;
				sameTz = userTz.Id == ntTz.Id;
				anchor = To24h(RangeStartHour, RangeStartMinute, RangeStartAmPm);
				sessionIterator = new SessionIterator(BarsArray[1]);
				SetupSizing();
				ValidateChart();
			}
			else if (State == State.Realtime)
			{
				foreach (CrtSetup s in new[] { trade, lastTrade })
				{
					if (s == null) continue;
					foreach (OrderSlot slot in s.Slots)
						if (slot.Order != null) slot.Order = GetRealtimeOrder(slot.Order);
				}
			}
		}

		protected override void OnBarUpdate()
		{
			if (BarsInProgress == 1)
			{
				ProcessMinuteBar();
			}
			else if (BarsInProgress == 0)
			{
				if (CurrentBars[0] < 2 * SwingStrength + 3) return;
				ProcessLtfBar();
			}
		}

		#region 1-minute series: time box candles, expiry, trade management

		private void ProcessMinuteBar()
		{
			DateTime tLocal = Times[1][0];
			DateTime tUser = ToUser(tLocal);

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

			ManageTrade(tUser, Highs[1][0], Lows[1][0], sessionEnding);

			if (pending != null
				&& (pending.State == SetupState.WaitingForMss || pending.State == SetupState.WaitingForEntry)
				&& (tUser >= pending.WindowEnd || sessionEnding))
				EndPending("entry window closed without a valid MSS + entry");

			BuildHtfCandle(tLocal, tUser, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);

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
				Note(string.Format("{0}: entry window open {1:MM-dd HH:mm} -> {2:MM-dd HH:mm} ({3}). Marking the MSS level.",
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
			if (range.IsPartial || sweep.IsPartial) return;
			if (OnlyTimeBoxCandle && !range.IsTimeBox) return;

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
			pending = s;

			Note(string.Format("{0}: {1} CRT confirmed. {2}. 50% = {3}, stop = {4}, final target = {5}",
				s.Id, dir > 0 ? "BUY" : "SELL", label, P(s.RangeMid), P(s.StopPrice), P(s.FinalTarget)));

			if (ShowDrawings)
			{
				Draw.Rectangle(this, TagPrefix + s.Id + "_range", false, range.FirstBarTime, range.High, range.LastBarTime, range.Low,
					RangeBoxBrush, RangeBoxBrush, BoxOpacity);
				Draw.Rectangle(this, TagPrefix + s.Id + "_sweep", false, sweep.FirstBarTime, sweep.High, sweep.LastBarTime, sweep.Low,
					SweepBoxBrush, SweepBoxBrush, BoxOpacity);
				Draw.Text(this, TagPrefix + s.Id + "_label", false, (dir > 0 ? "CRT BUY" : "CRT SELL") + " " + s.Id,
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
					Note(trade.Id + ": entry window closed before the orders could be sent");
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
					CancelEntries("entry window closed - unfilled lots cancelled");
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

		#region Lower timeframe: sweep point, MSS, breaker / FVG, entry

		private void ProcessLtfBar()
		{
			int cb = CurrentBars[0];
			ProcessSetup(cb);
			if (ShowDrawings)
			{
				DrawSetup(pending, cb);
				if (trade != pending)
					DrawSetup(trade, cb);
				UpdateStatus();
			}
		}

		private void ProcessSetup(int cb)
		{
			CrtSetup s = pending;
			if (s == null || s.State == SetupState.WaitingForWindow || s.State == SetupState.Done)
				return;

			DateTime closeUser = ToUser(Times[0][0]);
			DateTime openUser = LtfOpenUser(cb);
			if (openUser < s.WindowStart) return;   // bar still belongs to the sweep candle
			if (openUser >= s.WindowEnd) return;    // window over (expiry is handled on the 1-minute series)
			bool canPlace = closeUser < s.WindowEnd;

			// price traded beyond the previous 4H candle extreme before we got in -> setup invalid
			if (s.Direction < 0 ? Highs[0][0] > s.SweepExtreme : Lows[0][0] < s.SweepExtreme)
			{
				EndPending("price traded beyond the sweep candle " + (s.Direction < 0 ? "high" : "low") + " before entry");
				return;
			}

			// first bar of the entry candle: mark the sweep point and the MSS level to its left
			if (s.AnchorBar < 0)
			{
				if (!MarkMssLevel(s, cb))
				{
					EndPending("no " + (s.Direction < 0 ? "swing low" : "swing high") + " found to the left of the sweep - setup skipped");
					return;
				}
				// the MSS may already have printed after the sweep, inside the sweep candle
				for (int j = s.AnchorBar + 1; j < cb; j++)
				{
					if (s.Direction < 0 ? BarClose(j) < s.MssLevel : BarClose(j) > s.MssLevel)
					{
						ConfirmMss(s, j);
						break;
					}
				}
			}

			if (s.State == SetupState.WaitingForMss && (s.Direction < 0 ? Closes[0][0] < s.MssLevel : Closes[0][0] > s.MssLevel))
				ConfirmMss(s, cb);

			if (s.State == SetupState.WaitingForEntry && canPlace)
				TryEntry(s, cb);
		}

		private DateTime LtfOpenUser(int barIndex)
		{
			DateTime closeUser = ToUser(BarsArray[0].GetTime(barIndex));
			if (ltfMinutes > 0) return closeUser.AddMinutes(-ltfMinutes);
			return barIndex > 0 ? ToUser(BarsArray[0].GetTime(barIndex - 1)) : closeUser;
		}

		// Sweep point = the lower-timeframe candle that made the sweep candle's high (sell) / low (buy).
		// MSS level   = the FIRST swing low (sell) / swing high (buy) to the LEFT of the sweep point.
		//               Swing strength 1 = 3-candle swing (the middle candle's low is below both neighbours).
		private bool MarkMssLevel(CrtSetup s, int cb)
		{
			int anchorBar = -1;
			double ext = 0;
			for (int i = cb - 1; i >= 0 && cb - i <= MaxScanBars; i--)
			{
				DateTime open = LtfOpenUser(i);
				if (open < s.Sweep.WindowStart) break;
				if (open >= s.Sweep.WindowEnd) continue;
				double v = s.Direction < 0 ? H(i) : L(i);
				if (anchorBar < 0 || (s.Direction < 0 ? v > ext : v < ext))   // ties keep the latest candle
				{
					anchorBar = i;
					ext = v;
				}
			}
			if (anchorBar < 0) return false;

			int n = SwingStrength;
			for (int i = anchorBar - n; i >= n && anchorBar - i <= MaxScanBars; i--)
			{
				bool swing = true;
				for (int k = 1; k <= n && swing; k++)
				{
					if (s.Direction < 0)
						swing = L(i - k) > L(i) && L(i + k) >= L(i);
					else
						swing = H(i - k) < H(i) && H(i + k) <= H(i);
				}
				if (!swing) continue;

				s.AnchorBar = anchorBar;
				s.LegExtreme = ext;
				s.MssSwingBar = i;
				s.MssLevel = s.Direction < 0 ? L(i) : H(i);
				Note(string.Format("{0}: sweep point {1} at {2:MM-dd HH:mm}. MSS level = first swing {3} to its left: {4} ({5:MM-dd HH:mm})",
					s.Id, P(ext), BarsArray[0].GetTime(anchorBar), s.Direction < 0 ? "low" : "high", P(s.MssLevel), BarsArray[0].GetTime(i)));
				return true;
			}
			return false;
		}

		private void ConfirmMss(CrtSetup s, int bar)
		{
			s.MssBar = bar;
			s.State = SetupState.WaitingForEntry;

			// Breaker block: the run of CONSECUTIVE opposite-colour candles at/before the swing that was broken
			// (down-close candles at the swing low for sells, up-close candles at the swing high for buys).
			// Its zone is the highest high to the lowest low of those candles.
			s.BreakerBar = -1;
			s.BreakerCandles = 0;
			s.BreakerReported = false;
			for (int i = s.MssSwingBar; i >= Math.Max(0, s.MssSwingBar - BreakerLookback); i--)
			{
				if (!IsOpposite(s, i)) continue;
				int first = i;
				while (first > 0 && i - first + 1 < BreakerMaxCandles && IsOpposite(s, first - 1))
					first--;
				s.BreakerBar = first;
				s.BreakerCandles = i - first + 1;
				s.BreakerTop = H(first);
				s.BreakerBottom = L(first);
				s.BreakerBodyEdge = s.Direction < 0 ? Math.Min(BarOpen(first), BarClose(first)) : Math.Max(BarOpen(first), BarClose(first));
				for (int k = first + 1; k <= i; k++)
				{
					s.BreakerTop = Math.Max(s.BreakerTop, H(k));
					s.BreakerBottom = Math.Min(s.BreakerBottom, L(k));
					s.BreakerBodyEdge = s.Direction < 0
						? Math.Min(s.BreakerBodyEdge, Math.Min(BarOpen(k), BarClose(k)))
						: Math.Max(s.BreakerBodyEdge, Math.Max(BarOpen(k), BarClose(k)));
				}
				break;
			}

			Note(string.Format("{0}: {1} MSS confirmed {2:MM-dd HH:mm} - close {3} beyond {4}. {5}",
				s.Id, s.Direction < 0 ? "bearish" : "bullish", BarsArray[0].GetTime(bar), P(BarClose(bar)), P(s.MssLevel),
				s.BreakerBar >= 0
					? "Breaker block (" + s.BreakerCandles + " candle" + (s.BreakerCandles > 1 ? "s" : "") + ") " + P(s.BreakerBottom) + "-" + P(s.BreakerTop) + " (0.5 = " + P(RoundPrice((s.BreakerTop + s.BreakerBottom) / 2.0)) + ")."
					: "No breaker candle found."));
		}

		// down-close candle for sells, up-close candle for buys
		private bool IsOpposite(CrtSetup s, int i)
		{
			return s.Direction < 0 ? BarClose(i) < BarOpen(i) : BarClose(i) > BarOpen(i);
		}

		// After the MSS: collect the valid entry levels (breaker 0.5 and/or first FVG 0.5), size the trade and place it.
		private void TryEntry(CrtSetup s, int cb)
		{
			if (trade != null || Position.MarketPosition != MarketPosition.Flat)
			{
				if (!s.BusyReported)
				{
					s.BusyReported = true;
					Note(s.Id + ": entry waiting - another CRT trade is still active");
				}
				return;
			}
			if (FlattenBeforeWeekend && IsWeekendCutoff(Times[0][0]))
				return;

			EntryLevel breaker = EntryModel != Crt4hEntryModel.FvgOnly ? FindBreakerLevel(s, cb) : null;
			EntryLevel fvg = EntryModel != Crt4hEntryModel.BreakerOnly ? FindFvgLevel(s, cb) : null;

			List<EntryLevel> levels = new List<EntryLevel>();
			if (breaker != null) levels.Add(breaker);
			if (fvg != null && (breaker == null || Math.Abs(fvg.Entry - breaker.Entry) >= TickSize / 2))
				levels.Add(fvg);
			if (levels.Count == 0) return;

			// level A = the one price reaches first on the pullback (lower for sells, higher for buys)
			if (levels.Count == 2 && (s.Direction < 0 ? levels[1].Entry < levels[0].Entry : levels[1].Entry > levels[0].Entry))
				levels.Reverse();

			string reason;
			int[] qty = AllocateSteps(levels, out reason);
			int total = 0;
			foreach (int q in qty) total += q;
			if (total == 0)
			{
				if (!s.SizeReported)
				{
					s.SizeReported = true;
					Note(s.Id + ": no trade - " + reason);
				}
				return;
			}
			PlaceEntry(s, levels, qty);
		}

		// FVG whose third candle is bar j, inside the premium half (sell) / discount half (buy) of the
		// sweep -> MSS leg. Returns false with reason = null when there is no FVG at j.
		private bool FvgAt(CrtSetup s, int j, out double top, out double bottom, out string reason)
		{
			reason = null;
			if (s.Direction < 0)
			{
				top = L(j - 2);        // bearish FVG: candle 1 low above candle 3 high
				bottom = H(j);
			}
			else
			{
				top = L(j);            // bullish FVG: candle 3 low above candle 1 high
				bottom = H(j - 2);
			}
			if (top - bottom < Math.Max(MinFvgPoints, TickSize) - 1e-9) return false;

			double legMid = (s.LegExtreme + s.MssLevel) / 2.0;
			double mid = (top + bottom) / 2.0;
			if (s.Direction < 0 ? mid <= legMid : mid >= legMid)
			{
				reason = "not in the " + (s.Direction < 0 ? "premium" : "discount") + " half of the sweep -> MSS leg";
				return false;
			}
			return true;
		}

		// FIRST FVG of the sweep -> MSS leg (premium half sells / discount half buys) that passes the entry checks.
		// FVGs whose middle candle is at most one bar after the MSS candle count (same displacement).
		private EntryLevel FindFvgLevel(CrtSetup s, int cb)
		{
			int firstJ = Math.Max(s.AnchorBar + 2, 2);
			int lastJ = Math.Min(cb, s.MssBar + 2);
			for (int j = firstJ; j <= lastJ; j++)
			{
				double top, bottom;
				string reason;
				if (!FvgAt(s, j, out top, out bottom, out reason))
				{
					if (reason == null) continue;   // no FVG at this candle
				}
				else
				{
					string rule;
					double entry = FvgEntryPrice(s, top, bottom, out rule);
					bool mitigated = false;
					for (int k = j + 1; k <= cb; k++)
					{
						if (s.Direction < 0 ? H(k) >= entry : L(k) <= entry) { mitigated = true; break; }
					}
					if (mitigated)
						reason = "price already came back to the entry level";
					else
					{
						EntryLevel lv = ValidateLevel(s, "FVG", rule, top, bottom, entry, j - 2, out reason);
						if (lv != null) return lv;
					}
				}

				if (j > s.LastReportedFvgBar)
				{
					s.LastReportedFvgBar = j;
					Note(string.Format("{0}: FVG {1}-{2} skipped: {3}", s.Id, P(bottom), P(top), reason));
				}
			}
			return null;
		}

		// Breaker block found at the MSS, as long as price has not come back to its 0.5 level since.
		private EntryLevel FindBreakerLevel(CrtSetup s, int cb)
		{
			if (s.BreakerBar < 0) return null;
			string rule;
			double entry = BreakerEntryPrice(s, out rule);
			for (int k = s.MssBar + 1; k <= cb; k++)
			{
				if (s.Direction < 0 ? H(k) >= entry : L(k) <= entry)
				{
					if (!s.BreakerReported)
					{
						s.BreakerReported = true;
						Note(s.Id + ": breaker entry level already traded before an order could be placed - breaker skipped");
					}
					return null;
				}
			}

			string reason;
			EntryLevel lv = ValidateLevel(s, "Breaker", rule, s.BreakerTop, s.BreakerBottom, entry, s.BreakerBar, out reason);
			if (lv == null && !s.BreakerReported)
			{
				s.BreakerReported = true;
				Note(string.Format("{0}: breaker block {1}-{2} skipped: {3}", s.Id, P(s.BreakerBottom), P(s.BreakerTop), reason));
			}
			return lv;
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
		private double BreakerEntryPrice(CrtSetup s, out string rule)
		{
			if (s.BreakerTop - s.BreakerBottom <= BreakerWickMaxSize + 1e-9)
			{
				rule = "Breaker wick 0.5";
				double wickEdge = s.Direction < 0 ? s.BreakerBottom : s.BreakerTop;
				return RoundPrice((wickEdge + s.BreakerBodyEdge) / 2.0);
			}
			rule = "Breaker 0.5";
			return RoundPrice((s.BreakerTop + s.BreakerBottom) / 2.0);
		}

		// Entry level of a zone: must be inside the stop, beyond 50% of the range and not yet traded through.
		private EntryLevel ValidateLevel(CrtSetup s, string model, string rule, double top, double bottom, double entry, int firstBar, out string reason)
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
			double last = Closes[0][0];
			if (s.Direction < 0 ? last >= entry : last <= entry)
			{
				reason = "price is already through the entry level";
				return null;
			}

			EntryLevel lv = new EntryLevel();
			lv.Model = model;
			lv.Rule = rule;
			lv.Top = top;
			lv.Bottom = bottom;
			lv.Entry = entry;
			lv.FirstBar = firstBar;
			lv.RiskPerUnit = riskPoints * Instrument.MasterInstrument.PointValue;
			return lv;
		}

		// Lot steps per level (1 step = LotStep lots). RiskPerTrade: add one step at a time, alternating between
		// the levels (level A first), while the total risk stays within Risk per trade and the size within Max lots.
		// FixedRules: the original 2-lot / 1-lot rules, one lot per level when there are two levels.
		private int[] AllocateSteps(List<EntryLevel> lv, out string reason)
		{
			reason = null;
			int[] n = new int[lv.Count];
			bool two = lv.Count == 2;

			if (LotMode == Crt4hLotMode.RiskPerTrade)
			{
				double used = 0;
				for (int total = 0; total < maxSteps; total++)
				{
					int pref = two ? total % 2 : 0;
					double rp = lv[pref].RiskPerUnit * unitsPerStep;
					double ro = two ? lv[1 - pref].RiskPerUnit * unitsPerStep : 0;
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
					reason = string.Format(CultureInfo.InvariantCulture, "risk for the smallest size ({0} lot) ${1:0.00} is more than Risk per trade ${2:0.00}",
						Lots(1), lv.Min(x => x.RiskPerUnit) * unitsPerStep, RiskPerTrade);
			}
			else
			{
				int second = two ? 1 : 0;
				double lot0 = lv[0].RiskPerUnit * unitsPerLot, lot1 = two ? lv[1].RiskPerUnit * unitsPerLot : 0;
				if (lot0 + (two ? lot1 : lot0) <= MaxRiskTwoLots + 1e-9)
				{
					n[0] += stepsPerLot;
					n[second] += stepsPerLot;
				}
				else if (lot0 <= MaxRiskPerLot + 1e-9)
					n[0] = stepsPerLot;
				else if (two && lot1 <= MaxRiskPerLot + 1e-9)
					n[1] = stepsPerLot;
				else
					reason = string.Format(CultureInfo.InvariantCulture, "risk per lot ${0:0.00} is more than the max ${1:0.00}",
						lv.Min(x => x.RiskPerUnit) * unitsPerLot, MaxRiskPerLot);
			}
			return n;
		}

		private void PlaceEntry(CrtSetup s, List<EntryLevel> levels, int[] steps)
		{
			int total = steps.Sum();

			// steps that book at 50% of the range; the rest run to the opposite end
			int[] tp1 = new int[levels.Count];
			if (total >= 2 && PartialPercent > 0)
			{
				for (int i = 0; i < levels.Count; i++)
					tp1[i] = (int)Math.Floor(steps[i] * PartialPercent / 100.0);
				if (tp1.Sum() == 0)
				{
					for (int i = 0; i < levels.Count; i++)
						if (steps[i] > 0) { tp1[i] = 1; break; }
				}
			}

			s.Levels = levels;
			s.Slots.Clear();
			s.TotalRisk = 0;
			for (int i = 0; i < levels.Count; i++)
			{
				string letter = i == 0 ? "A" : "B";
				if (tp1[i] > 0)
					AddSlot(s, s.Id + "_" + letter + "1", levels[i], tp1[i] * unitsPerStep, s.RangeMid, false);
				if (steps[i] - tp1[i] > 0)
					AddSlot(s, s.Id + "_" + letter + "2", levels[i], (steps[i] - tp1[i]) * unitsPerStep, s.FinalTarget, true);
				s.TotalRisk += steps[i] * unitsPerStep * levels[i].RiskPerUnit;
			}
			s.TotalQty = total * unitsPerStep;
			s.TotalLots = Lots(total);
			s.CurrentStop = s.StopPrice;
			s.OrderTime = Times[0][0];
			s.State = SetupState.OrderWorking;
			s.AwaitingSubmit = true;    // submitted on the 1-minute series (see SubmitQueuedEntry)
			trade = s;
			pending = null;

			StringBuilder sb = new StringBuilder();
			foreach (OrderSlot slot in s.Slots)
				sb.AppendFormat(CultureInfo.InvariantCulture, " | {0} lot @ {1} ({2}) -> {3} {4}",
					FormatLots(slot.Qty / (double)unitsPerStep * lotStep), P(slot.Level.Entry), slot.Level.Rule, slot.IsRunner ? "TP" : "TP1", P(slot.Target));
			Note(string.Format(CultureInfo.InvariantCulture, "{0}: {1} LIMIT {2} lot(s) ({3} units), SL {4}, total risk ${5:0.00}{6}",
				s.Id, s.Direction > 0 ? "BUY" : "SELL", FormatLots(s.TotalLots), s.TotalQty, P(s.StopPrice), s.TotalRisk, sb));
		}

		private double Lots(int steps) { return steps * lotStep; }

		private static string FormatLots(double lots) { return lots.ToString("0.##", CultureInfo.InvariantCulture); }

		private static void AddSlot(CrtSetup s, string signal, EntryLevel level, int qty, double target, bool runner)
		{
			OrderSlot slot = new OrderSlot();
			slot.Signal = signal;
			slot.Level = level;
			slot.Qty = qty;
			slot.Target = target;
			slot.IsRunner = runner;
			s.Slots.Add(slot);
		}

		// Orders are sent from the 1-minute series so that, in backtests, they can only fill on
		// 1-minute bars that come AFTER the lower-timeframe bar that produced the signal.
		private void SubmitQueuedEntry()
		{
			if (trade == null || !trade.AwaitingSubmit) return;
			CrtSetup s = trade;
			s.AwaitingSubmit = false;

			// stops / targets must be set BEFORE the entries are submitted (managed approach)
			foreach (OrderSlot slot in s.Slots)
			{
				SetStopLoss(slot.Signal, CalculationMode.Price, s.StopPrice, false);
				SetProfitTarget(slot.Signal, CalculationMode.Price, slot.Target);
			}
			foreach (OrderSlot slot in s.Slots)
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
					Note(string.Format("{0}: entry {1} filled {2}/{3} @ {4}", trade.Id, o.Name, o.Filled, entrySlot.Qty, P(o.AverageFillPrice)));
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
			CancelEntries("50% of the range reached - unfilled lots cancelled");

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
			if (trade == null || trade.State != SetupState.OrderWorking || trade.AwaitingSubmit) return;
			foreach (OrderSlot slot in trade.Slots)
				if (IsAlive(slot.Order) || HasFill(slot.Order) || slot.Filled > 0) return;
			if (Position.MarketPosition != MarketPosition.Flat) return;
			trade.State = SetupState.Done;
			Note(trade.Id + ": entry order(s) closed without a fill - setup finished");
			lastTrade = trade;
			trade = null;
		}

		private void EndPending(string reason)
		{
			if (pending == null) return;
			pending.State = SetupState.Done;
			Note(pending.Id + ": " + reason);
			pending = null;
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

		// Range levels, MSS, breaker block, first FVG (each with its 0.5 middle line) and order levels.
		// Redrawn every lower-timeframe bar while the setup is active, so zones extend to the current bar.
		private void DrawSetup(CrtSetup s, int cb)
		{
			if (s == null || s.State == SetupState.WaitingForWindow || s.State == SetupState.Done) return;
			DateTime now = Times[0][0];
			string id = TagPrefix + s.Id;

			Draw.Line(this, id + "_rh", false, s.Range.FirstBarTime, s.RangeHigh, now, s.RangeHigh, RangeBoxBrush, DashStyleHelper.Solid, 1);
			Draw.Line(this, id + "_rl", false, s.Range.FirstBarTime, s.RangeLow, now, s.RangeLow, RangeBoxBrush, DashStyleHelper.Solid, 1);
			Draw.Line(this, id + "_rm", false, s.Range.FirstBarTime, s.RangeMid, now, s.RangeMid, Brushes.Gray, DashStyleHelper.Dash, 1);

			// MSS: dashed level while waiting for the break, solid line + text once it is broken
			if (s.MssSwingBar >= 0)
			{
				DateTime swingTime = BarsArray[0].GetTime(s.MssSwingBar);
				if (s.MssBar < 0)
				{
					Draw.Line(this, id + "_mss", false, swingTime, s.MssLevel, now, s.MssLevel, MssBrush, DashStyleHelper.Dash, 1);
				}
				else
				{
					Draw.Line(this, id + "_mss", false, swingTime, s.MssLevel, BarsArray[0].GetTime(s.MssBar), s.MssLevel,
						MssBrush, DashStyleHelper.Solid, MssLineWidth);
					if (!string.IsNullOrWhiteSpace(MssText))
						Draw.Text(this, id + "_msst", false, MssText, BarsArray[0].GetTime((s.MssSwingBar + s.MssBar) / 2), s.MssLevel,
							s.Direction < 0 ? -(MssTextSize + 4) : MssTextSize + 4, MssBrush, new SimpleFont("Arial", MssTextSize),
							TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
				}
			}

			if (s.BreakerBar >= 0)
				DrawZone(id + "_bb", "BB", s.BreakerBar, s.BreakerTop, s.BreakerBottom, now, BreakerBrush);

			FindFirstFvgForDisplay(s, cb);
			if (s.ShowFvgBar >= 0)
				DrawZone(id + "_fvg", "FVG", s.ShowFvgBar - 2, s.ShowFvgTop, s.ShowFvgBottom, now, FvgBrush);
			foreach (EntryLevel lv in s.Levels)      // an FVG used for the entry that is not the one shown above
				if (lv.Model == "FVG" && lv.FirstBar != s.ShowFvgBar - 2)
					DrawZone(id + "_zone", "FVG", lv.FirstBar, lv.Top, lv.Bottom, now, FvgBrush);

			if (s.State == SetupState.OrderWorking || s.State == SetupState.InTrade)
			{
				for (int i = 0; i < s.Levels.Count; i++)
					Draw.Line(this, id + "_entry" + i, false, s.OrderTime, s.Levels[i].Entry, now, s.Levels[i].Entry, Brushes.Cyan, DashStyleHelper.Solid, 2);
				Draw.Line(this, id + "_sl", false, s.OrderTime, s.CurrentStop, now, s.CurrentStop, Brushes.Red, DashStyleHelper.Solid, 2);
				if (s.Slots.Any(x => !x.IsRunner))
					Draw.Line(this, id + "_tp1", false, s.OrderTime, s.RangeMid, now, s.RangeMid, Brushes.LimeGreen, DashStyleHelper.Dash, 2);
				if (s.Slots.Any(x => x.IsRunner))
					Draw.Line(this, id + "_tp2", false, s.OrderTime, s.FinalTarget, now, s.FinalTarget, Brushes.LimeGreen, DashStyleHelper.Solid, 2);
			}
		}

		// Zone box from its first candle to `end`, plus its 0.5 middle line with a price label.
		private void DrawZone(string tag, string name, int firstBar, double top, double bottom, DateTime end, Brush brush)
		{
			DateTime start = BarsArray[0].GetTime(firstBar);
			Draw.Rectangle(this, tag, false, start, top, end, bottom, brush, brush, ZoneOpacity);
			if (ShowMidLines)
			{
				double mid = RoundPrice((top + bottom) / 2.0);
				Draw.Line(this, tag + "_mid", false, start, mid, end, mid, brush, DashStyleHelper.Dash, 2);
				Draw.Text(this, tag + "_midt", false, name + " 0.5  " + P(mid), start, mid, 8, brush,
					new SimpleFont("Arial", 9), TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
			}
		}

		// The first FVG of the sweep -> MSS leg, shown on the chart even when it is not traded.
		private void FindFirstFvgForDisplay(CrtSetup s, int cb)
		{
			if (s.MssBar < 0 || s.FvgScanDone || s.ShowFvgBar >= 0) return;
			int lastJ = Math.Min(cb, s.MssBar + 2);
			for (int j = Math.Max(s.AnchorBar + 2, 2); j <= lastJ; j++)
			{
				double top, bottom;
				string reason;
				if (FvgAt(s, j, out top, out bottom, out reason))
				{
					s.ShowFvgBar = j;
					s.ShowFvgTop = top;
					s.ShowFvgBottom = bottom;
					break;
				}
			}
			if (cb >= s.MssBar + 2)
				s.FvgScanDone = true;
		}

		private void UpdateStatus()
		{
			string mode = string.Format("4H range starts {0} ({1}){2} | entry: {3} | size: {4}", FormatClock(anchor), TimeBoxTimeZone,
				OnlyTimeBoxCandle ? "" : " - every 4H candle", EntryModel,
				LotMode == Crt4hLotMode.RiskPerTrade ? "risk $" + RiskPerTrade.ToString("0.##", CultureInfo.InvariantCulture) + " per trade" : "fixed 1/2-lot rules");

			string state;
			if (trade != null && (trade.State == SetupState.OrderWorking || trade.State == SetupState.InTrade))
			{
				StringBuilder sb = new StringBuilder();
				foreach (EntryLevel lv in trade.Levels)
				{
					int q = trade.Slots.Where(x => x.Level == lv).Sum(x => x.Qty);
					sb.AppendFormat(" {0} lot @ {1} ({2});", FormatLots(q / (double)unitsPerStep * lotStep), P(lv.Entry), lv.Rule);
				}
				state = string.Format("{0} {1}: {2}{3} SL {4}", trade.Id,
					trade.State == SetupState.OrderWorking ? (trade.Direction > 0 ? "BUY limits working" : "SELL limits working") : (trade.Direction > 0 ? "LONG" : "SHORT"),
					FormatLots(trade.TotalLots) + " lot(s):", sb, P(trade.CurrentStop));
			}
			else if (pending != null && pending.State == SetupState.WaitingForWindow)
				state = pending.Id + ": CRT confirmed - waiting for the next candle";
			else if (pending != null && pending.State == SetupState.WaitingForMss)
				state = pending.Id + ": entry window open - waiting for MSS (close beyond the swing left of the sweep)";
			else if (pending != null && pending.State == SetupState.WaitingForEntry)
				state = pending.Id + ": MSS confirmed - waiting for breaker / FVG entry";
			else
				state = "Waiting for range candle + sweep";

			Draw.TextFixed(this, TagPrefix + "status", "CRT | " + mode + "\n" + state + (chartWarning != null ? "\n" + chartWarning : ""), TextPosition.TopLeft);
		}

		#endregion

		#region Utilities

		private double H(int barIndex) { return BarsArray[0].GetHigh(barIndex); }
		private double L(int barIndex) { return BarsArray[0].GetLow(barIndex); }
		private double BarOpen(int barIndex) { return BarsArray[0].GetOpen(barIndex); }
		private double BarClose(int barIndex) { return BarsArray[0].GetClose(barIndex); }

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

		// 1 lot = UnitsPerLot units on spot / CFD gold, 1 contract on futures; sizes move in steps of LotStep lots.
		private void SetupSizing()
		{
			isFuture = Instrument != null && Instrument.MasterInstrument.InstrumentType == InstrumentType.Future;
			unitsPerLot = isFuture ? 1 : Math.Max(1, UnitsPerLot);
			lotStep = isFuture ? 1 : Math.Max(LotStep, 1.0 / unitsPerLot);
			unitsPerStep = Math.Max(1, (int)Math.Round(unitsPerLot * lotStep));
			lotStep = unitsPerStep / unitsPerLot;
			stepsPerLot = Math.Max(1, (int)Math.Round(1.0 / lotStep));
			maxSteps = Math.Max(1, (int)Math.Floor(MaxLots / lotStep + 1e-9));
		}

		private void ValidateChart()
		{
			ltfMinutes = BarsArray[0].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? BarsArray[0].BarsPeriod.Value : 0;

			if (ltfMinutes == 0)
				chartWarning = "WARNING: use a 5 or 15 minute chart.";
			else if (ltfMinutes != 5 && ltfMinutes != 15)
				chartWarning = "WARNING: the 4H CRT expects a 5 or 15 minute chart (current " + ltfMinutes + " min).";

			if (chartWarning != null)
				Print("[CRT] " + chartWarning);
			if (Instrument != null)
			{
				string nm = Instrument.MasterInstrument.Name.ToUpperInvariant();
				if (!nm.Contains("XAU") && nm != "GC" && nm != "MGC")
					Print("[CRT] Note: this strategy is tuned for XAUUSD (gold); running on " + Instrument.MasterInstrument.Name + ".");
				Print(string.Format(CultureInfo.InvariantCulture, "[CRT] Size: 1 lot = {0} {1}, step {2} lot, max {3} lot(s), point value {4}",
					unitsPerLot, isFuture ? "contract" : "units", FormatLots(lotStep), FormatLots(maxSteps * lotStep), Instrument.MasterInstrument.PointValue));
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
		[Range(1, 10)]
		[Display(Name = "Swing strength (bars each side)", Description = "1 = 3-candle swing. The MSS level is the first swing to the left of the sweep point.", Order = 1, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public int SwingStrength { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Entry model", Description = "BreakerAndFvg = limits at the breaker block and at the first FVG (lots split when both exist). BreakerOnly / FvgOnly = use only that one.", Order = 2, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public Crt4hEntryModel EntryModel { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Min FVG size (points)", Order = 3, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double MinFvgPoints { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "FVG touch entry: max FVG size (points)", Description = "FVG of this size or smaller: the limit is placed where price first touches the FVG (its bottom for sells, its top for buys).", Order = 4, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double FvgTouchMaxSize { get; set; }

		[NinjaScriptProperty]
		[Range(0, 50)]
		[Display(Name = "Bigger FVG: entry before midpoint (% of FVG)", Description = "FVG bigger than the touch size: the limit sits this % of the FVG height before its midpoint (above it for buys, below it for sells). 0 = exactly at the midpoint.", Order = 5, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double FvgEntryOffsetPercent { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Breaker wick entry: max breaker size (points)", Description = "Breaker block of this size or smaller: the limit is placed at the middle of the wick price touches first (lower wick for sells, upper wick for buys). Bigger: at the 0.5 level of the block.", Order = 6, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double BreakerWickMaxSize { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Stop buffer (points)", Description = "Extra points beyond the sweep candle high/low for the stop loss.", Order = 7, GroupName = "2. LTF Entry (MSS + Breaker / FVG)")]
		public double StopBufferPoints { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Position size mode", Description = "RiskPerTrade = lots worked out from Risk per trade. FixedRules = 2 lots if total risk <= Max total risk for 2 lots, else 1 lot if <= Max risk per lot.", Order = 1, GroupName = "3. Risk & Position Size")]
		public Crt4hLotMode LotMode { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Risk per trade ($)", Description = "Lots = Risk per trade / (stop distance x point value x units per lot), rounded down to the lot step. Skipped if not even one step fits.", Order = 2, GroupName = "3. Risk & Position Size")]
		public double RiskPerTrade { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Units per lot", Description = "Spot / CFD gold: 100 oz per standard lot. Ignored on futures (1 lot = 1 contract).", Order = 3, GroupName = "3. Risk & Position Size")]
		public double UnitsPerLot { get; set; }

		[NinjaScriptProperty]
		[Range(0.001, double.MaxValue)]
		[Display(Name = "Lot step", Description = "Smallest lot increment (0.01 = 1 oz on XAUUSD). Ignored on futures.", Order = 4, GroupName = "3. Risk & Position Size")]
		public double LotStep { get; set; }

		[NinjaScriptProperty]
		[Range(0.001, double.MaxValue)]
		[Display(Name = "Max lots", Description = "Upper limit on the size of one trade (Risk per trade mode).", Order = 5, GroupName = "3. Risk & Position Size")]
		public double MaxLots { get; set; }

		[NinjaScriptProperty]
		[Range(0, 100)]
		[Display(Name = "Lots booked at 50% (%)", Description = "Share of the lots that take profit at 50% of the range. The rest run to the opposite end. A one-step trade always runs to the opposite end.", Order = 6, GroupName = "3. Risk & Position Size")]
		public int PartialPercent { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Fixed rules: max total risk for 2 lots ($)", Order = 7, GroupName = "3. Risk & Position Size")]
		public double MaxRiskTwoLots { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Fixed rules: max risk per lot ($)", Order = 8, GroupName = "3. Risk & Position Size")]
		public double MaxRiskPerLot { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Breakeven offset (points)", Description = "0 = stop exactly at entry. A small offset covers spread / commission.", Order = 9, GroupName = "3. Risk & Position Size")]
		public double BreakevenOffsetPoints { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Cancel if 50% hit before fill", Description = "Cancel the limit entries if price reaches 50% of the range before any of them fills.", Order = 10, GroupName = "3. Risk & Position Size")]
		public bool CancelIfMidReachedBeforeFill { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Allowed direction", Order = 11, GroupName = "3. Risk & Position Size")]
		public Crt4hDirection AllowedDirection { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Flatten before weekend", Description = "Friday 4:45 PM New York: cancel entries and close any open position. Turn off for markets that trade at the weekend.", Order = 1, GroupName = "4. Session")]
		public bool FlattenBeforeWeekend { get; set; }

		[Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
		public bool ShowDrawings { get; set; }

		[Display(Name = "Print log to Output window", Order = 2, GroupName = "5. Display")]
		public bool EnableLog { get; set; }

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

		[Display(Name = "Show 0.5 middle lines", Description = "Dashed line + price label at the 0.5 level of the breaker block and of the FVG.", Order = 9, GroupName = "5. Display")]
		public bool ShowMidLines { get; set; }

		[XmlIgnore]
		[Display(Name = "MSS line colour", Order = 10, GroupName = "5. Display")]
		public Brush MssBrush { get; set; }

		[Browsable(false)]
		public string MssBrushSerializable
		{
			get { return Serialize.BrushToString(MssBrush); }
			set { MssBrush = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "MSS line width", Order = 11, GroupName = "5. Display")]
		public int MssLineWidth { get; set; }

		[Display(Name = "MSS text", Description = "Text written on the MSS line. Leave empty for no text.", Order = 12, GroupName = "5. Display")]
		public string MssText { get; set; }

		[Range(6, 30)]
		[Display(Name = "MSS text size", Order = 13, GroupName = "5. Display")]
		public int MssTextSize { get; set; }

		#endregion
	}
}
