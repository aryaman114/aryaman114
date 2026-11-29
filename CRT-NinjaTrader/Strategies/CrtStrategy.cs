//
// CRT Strategy - Candle Range Theory for NinjaTrader 8, gold futures (MGC / GC)
//
// Marks every CRT range with its status (VALID / INVALID) and trades the valid ones.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\  and press F5 in the NinjaScript
//          Editor. (If you installed CrtDrawings.cs before, delete it from the Indicators folder.)
// Chart:   any minute chart of MGC / GC. The strategy adds a 1 minute series itself and builds the range candles
//          and the 15m / 5m candles from it.
//
// Range candles ("Range mode"):
//   Ict2AmOnly (default)   = only the 2 AM 4H candle: 2:00-6:00 AM New York (next candle 6:00-10:00 AM).
//   IctFutures4H           = every 4H candle of the CME day: 6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York.
//   Custom                 = your own candle: start and end time (hour, minute, AM/PM), once a day.
// The candle right after a range candle (same length) decides its status:
//   VALID CRT   = it takes ONE end of the range (high -> SELL, low -> BUY), closes back inside the range, AND
//                 before it closes an MSS happens: a 15m candle closes beyond the FIRST 3-candle swing to the
//                 left of the sweep point. No 15m MSS -> not a CRT.
//   INVALID CRT = anything else (the reason is printed in the Output window).
// Drawn: every range candle (box + "Range 02:00"); for valid CRTs also the sweep candle, the MSS line, and the
// range high / low / 50% and sweep high / low lines through the next candle. VALID / INVALID and the reason are
// printed in the NinjaScript Output window (not on the chart).
//
// Entry (when "Place trades" is on): as soon as the 15m MSS happens inside the next candle the CRT is valid and
// ONE limit order is placed at the first zone found in this order: 15m breaker block, 5m breaker block,
// 15m FVG, 5m FVG (first FVG of the sweep -> MSS move). Breaker <= 6 points: at the touch, else its 0.5;
// FVG <= 4 points: at the touch, else just before its midpoint. The entry must be in DISCOUNT for a buy (below 50%
// of the 15m move from the sweep low up to the MSS high) / in PREMIUM for a sell (above 50% of the move from the
// sweep high down to the MSS low). If no breaker / FVG is there, the limit goes at that 50% level itself.
//   Stop   = 1 tick ABOVE the sweep candle high (sell) / BELOW the sweep candle low (buy) (+ optional buffer).
//            Target = the opposite end of the range.
//   Size   = a fixed number of contracts (setting "Contracts per trade", default 1).
//   Exit   = the opposite end of the range, the stop, or the force close. The stop is never moved (no trailing).
//   The order waits for the retracement; cancelled if the target is reached first, after 6 hours or at the force close.
//   One trade at a time.
//
// Force close: every day at the force-close time (default 1:00 PM New York) a working order is cancelled and any
// open position is closed (the trade is intraday: it runs until the target or the stop, at the latest until the
// force close). No new order is placed after the force-close time on the same day.
//
// This file is provided as-is for educational purposes. Trading involves substantial risk of loss.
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
	public enum Crt4hRangeMode { Ict2AmOnly, IctFutures4H, Custom }

	public class CrtStrategy : Strategy
	{
		#region Internal types

		private class HtfCandle
		{
			public DateTime WindowStart;   // candle start, range time zone
			public DateTime WindowEnd;     // candle end, range time zone
			public DateTime FirstBarTime;  // chart time of the first 1-minute bar
			public DateTime LastBarTime;   // chart time of the last 1-minute bar
			public double Open, High, Low, Close;
			public bool IsTimeBox;         // starts at the custom start time
			public bool IsPartial;
			public bool Finalized;
		}

		// One 15m / 5m candle, built from the 1-minute series.
		private class LtfBar
		{
			public DateTime StartUser, EndUser;   // range time zone
			public DateTime FirstTime, Time;      // chart time of its first / last 1-minute bar
			public double Open, High, Low, Close;
		}

		private class LtfSeries
		{
			public int Minutes;
			public List<LtfBar> Bars = new List<LtfBar>();
			public LtfBar Building;
		}

		private enum TradeState { None, Working, InTrade, Done }

		// An entry zone: breaker block or FVG of one timeframe, with its entry price.
		private class Zone
		{
			public string Model, Tf, Rule;
			public double Top, Bottom, Entry;
			public DateTime Start;
		}

		// MSS of one timeframe inside the next candle (indexes into Ser.Bars).
		private class MssInfo
		{
			public LtfSeries Ser;
			public int SweepIdx, SwingIdx, MssIdx;
			public double Level, Extreme;
			public LtfBar Bar(int i) { return Ser.Bars[i]; }
		}

		// A range candle, its next candle (watched live) and, if there is one, its trade.
		private class CrtSetup
		{
			public HtfCandle Range;
			public string Tag;
			public DateTime NextStart, NextEnd;     // range time zone
			public bool TookHigh, TookLow;
			public double HighSoFar, LowSoFar, Mid;
			public double LegMid;                   // 50% of the 15m sweep -> MSS move (discount / premium line)
			public bool Decided;                    // entry placed, or decided there is none
			public int WaitBars = -1;               // 15m closes left to wait for an FVG after the MSS
			public MssInfo Mss;
			public string NoEntry, ValidText;
			// trade
			public string Id, Signal;
			public int Dir, Qty;
			public double Entry, Stop, Target, FillPrice;
			public bool LiveCheck;
			public DateTime Expiry;                 // range time zone
			public TradeState State;
			public Order EntryOrder;
			public Zone Zone;
			public string CancelReason, ExitReason, LastExitName;
			public double LastExitPrice;
		}

		#endregion

		#region Fields

		private const string TagPrefix = "CRT_";
		private static readonly TimeSpan WeekendCutoffNy = new TimeSpan(16, 45, 0);
		private static readonly TimeSpan IctAnchor = new TimeSpan(18, 0, 0);   // CME day starts 6 PM New York

		private TimeZoneInfo ntTz;
		private TimeZoneInfo userTz;      // time zone setting (custom range, force close)
		private TimeZoneInfo rangeTz;     // time zone of the range candles (New York in ICT mode)
		private TimeZoneInfo nyTz;
		private TimeSpan anchor;          // range candle start (time of day, range time zone)
		private int candleMinutes;        // range candle length (= length of the next candle)
		private bool everyCandle;         // ICT mode: every candle is a range candle
		private TimeSpan forceCloseTime;
		private DateTime lastForceCloseDay = DateTime.MinValue;
		private string chartWarning;

		private LtfSeries mss1;           // MSS timeframe (15m)
		private LtfSeries mss2;           // second timeframe (5m) for the breaker / FVG entry zones, null if the same as mss1

		private HtfCandle currentCandle;
		private HtfCandle prevCandle;
		private bool firstCandle = true;
		private int tradeCounter;
		private CrtSetup watching;        // latest range candle, its next candle is forming
		private CrtSetup active;          // setup with the working order / open trade
		private bool liveChecked;
		private const int BreakerLookback = 5;      // how far left of the swing to look for the breaker candles
		private const int BreakerMaxCandles = 10;   // longest run of consecutive candles taken as one breaker
		private const double BreakerTouchMaxSize = 6;  // points: breaker this size or smaller -> entry at the touch
		private const double FvgTouchMaxSize = 4;      // points: FVG this size or smaller -> entry at the touch
		private const double FvgEntryOffsetPercent = 15;
		private const double MinFvgPoints = 0.2;
		private string lastResult;
		private bool weekendExitSent;

		private const string TestSignal = "CRT_TEST";
		private Order testOrder;
		private int testStep;             // 0 = not sent, 1 = sent, 2 = finished
		private bool testWorkingLogged;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = @"CRT (Candle Range Theory) for MGC / GC: marks the 2 AM 4H range candle (or every ICT 4H candle / your own start - end time) and decides VALID / INVALID CRT, and on the 15m MSS places a limit order at the 15m / 5m breaker block or FVG in discount (buy) / premium (sell) of the sweep-MSS move, else at its 50% level (stop above the sweep candle high / below its low, target the opposite end, fixed contracts, no trailing stop).";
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

				RangeMode = Crt4hRangeMode.Ict2AmOnly;
				TimeBoxTimeZone = Crt4hTimeZone.NewYork;
				RangeStartHour = 2;
				RangeStartMinute = 0;
				RangeStartAmPm = Crt4hAmPm.AM;
				RangeEndHour = 6;
				RangeEndMinute = 0;
				RangeEndAmPm = Crt4hAmPm.AM;
				AllowedDirection = Crt4hDirection.Both;

				MssTimeframeMinutes = 15;
				ZoneTimeframe2Minutes = 5;
				SwingStrength = 1;

				PlaceTrades = true;
				OrderExpiryHours = 6;
				StopBufferPoints = 0;
				Contracts = 1;

				ForceClose = true;
				ForceCloseHour = 1;
				ForceCloseMinute = 0;
				ForceCloseAmPm = Crt4hAmPm.PM;
				FlattenBeforeWeekend = true;

				ShowDrawings = true;
				ShowInvalidRanges = true;
				EnableLog = true;
				RangeBoxBrush = Brushes.DodgerBlue;
				SweepBoxBrush = Brushes.Orange;
				BoxOpacity = 10;
				BreakerBrush = Brushes.MediumPurple;
				FvgBrush = Brushes.Goldenrod;
				MssBrush = Brushes.Magenta;
				MssLineWidth = 2;
				MssText = "MSS";
				MssTextSize = 11;
				TraceOrdersDebug = false;
				SendTestOrder = false;
			}
			else if (State == State.Configure)
			{
				AddDataSeries(BarsPeriodType.Minute, 1);
				TraceOrders = TraceOrdersDebug;
			}
			else if (State == State.DataLoaded)
			{
				ntTz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
				userTz = ResolveTimeZone(TimeBoxTimeZone);
				nyTz = FindTimeZone("Eastern Standard Time") ?? ntTz;
				everyCandle = RangeMode == Crt4hRangeMode.IctFutures4H;
				if (everyCandle)
				{
					rangeTz = nyTz;
					anchor = IctAnchor;
					candleMinutes = 240;
				}
				else if (RangeMode == Crt4hRangeMode.Ict2AmOnly)
				{
					rangeTz = nyTz;                       // only the 2:00-6:00 AM New York 4H candle
					anchor = new TimeSpan(2, 0, 0);
					candleMinutes = 240;
				}
				else
				{
					rangeTz = userTz;
					anchor = To24h(RangeStartHour, RangeStartMinute, RangeStartAmPm);
					candleMinutes = (int)Math.Round((To24h(RangeEndHour, RangeEndMinute, RangeEndAmPm) - anchor).TotalMinutes);
					if (candleMinutes <= 0) candleMinutes += 1440;      // e.g. 10:00 PM -> 2:00 AM
				}
				forceCloseTime = To24h(ForceCloseHour, ForceCloseMinute, ForceCloseAmPm);
				mss1 = new LtfSeries { Minutes = Math.Max(1, MssTimeframeMinutes) };
				// second timeframe (5m): breaker / FVG zones for the entry when the 15m has none
				mss2 = ZoneTimeframe2Minutes != MssTimeframeMinutes ? new LtfSeries { Minutes = Math.Max(1, ZoneTimeframe2Minutes) } : null;
				ValidateChart();
			}
			else if (State == State.Transition)
			{
				// a working order from the historical bars may be cancelled while switching to live: check it then
				if (active != null && active.State == TradeState.Working)
					active.LiveCheck = true;
			}
			else if (State == State.Realtime)
			{
				if (testOrder != null) testOrder = GetRealtimeOrder(testOrder);
				if (active != null && active.EntryOrder != null) active.EntryOrder = GetRealtimeOrder(active.EntryOrder);
				Print(string.Format("[CRT] ===== LIVE on account {0}, {1} - {2} =====",
					Account != null ? Account.Name : "?", Instrument != null ? Instrument.FullName : "?", PlaceTrades ? "trading valid CRTs" : "ranges are marked only, trading is off"));
				if (active != null)
					Print("[CRT] " + active.Id + ": " + (active.State == TradeState.Working ? "limit order working" : "trade open") + " from the historical bars"
						+ (Position.MarketPosition != MarketPosition.Flat ? " - with Start behavior 'Wait until flat' NinjaTrader sends live orders only after it is closed" : ""));
				Print("[CRT] " + RangesText());
				if (lastResult != null)
					Print("[CRT] Last trade: " + lastResult);
			}
		}

		protected override void OnBarUpdate()
		{
			// everything runs on the 1-minute series; the chart series is only used for the drawings
			if (BarsInProgress == 1)
				ProcessMinuteBar();
		}

		#region 1-minute series: candles, live entry, trade management

		private void ProcessMinuteBar()
		{
			DateTime tLocal = Times[1][0];
			DateTime tRange = ToRange(tLocal);
			double h = Highs[1][0], l = Lows[1][0];

			if (CurrentBars[1] == 0 && ShowDrawings)
				UpdateStatus();

			if (State == State.Realtime && !liveChecked)
			{
				liveChecked = true;
				ResendIfNotLive();
			}
			if (SendTestOrder && State == State.Realtime)
				RunTestOrder();

			// 1. the working order / open trade
			ManageActive(tRange, h, l);

			// 2. force close (every day) and the weekend cut-off
			DateTime tUser = UserTime(tLocal);
			if (ForceClose && tUser.TimeOfDay >= forceCloseTime && lastForceCloseDay != tUser.Date)
			{
				lastForceCloseDay = tUser.Date;
				CloseEverything("Force close " + FormatClock(forceCloseTime) + " (" + TimeBoxTimeZone + ")");
			}
			if (Position.MarketPosition == MarketPosition.Flat && (active == null || active.State != TradeState.Working))
				weekendExitSent = false;
			else if (FlattenBeforeWeekend && IsWeekendCutoff(tLocal) && !weekendExitSent)
			{
				weekendExitSent = true;
				CloseEverything("Friday cut-off before the weekend");
			}

			// 3. sweep of the range while its next candle is forming
			UpdateSweep(tRange, h, l);

			// 4. 15m / 5m candles (first, so the last ones are complete when a range candle is judged)
			bool closed1 = FeedLtf(mss1, tLocal, tRange, Opens[1][0], h, l, Closes[1][0]);
			if (mss2 != null)
				FeedLtf(mss2, tLocal, tRange, Opens[1][0], h, l, Closes[1][0]);
			if (closed1)
				LiveEntryCheck(tLocal, tRange);

			// 5. range candles: judge the range before, mark a new one
			BuildHtfCandle(tLocal, tRange, Opens[1][0], h, l, Closes[1][0]);
		}

		// MSS-timeframe candles, lined up with the range start time (so they fit inside the range candles).
		// Returns true when a candle closed on this 1-minute bar.
		private bool FeedLtf(LtfSeries x, DateTime tLocal, DateTime tRange, double o, double h, double l, double c)
		{
			bool closed = false;
			DateTime openR = tRange.AddMinutes(-1);
			DateTime a = openR.Date + anchor;
			if (openR < a) a = a.AddDays(-1);
			int k = (int)Math.Floor((openR - a).TotalMinutes / x.Minutes);
			DateTime start = a.AddMinutes((double)k * x.Minutes);

			if (x.Building != null && x.Building.StartUser != start)
			{
				CloseLtf(x);   // never reached its end time (session gap)
				closed = true;
			}
			if (x.Building == null)
			{
				LtfBar b = new LtfBar();
				b.StartUser = start;
				b.EndUser = start.AddMinutes(x.Minutes);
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
			if (tRange >= x.Building.EndUser)
			{
				CloseLtf(x);
				closed = true;
			}
			return closed;
		}

		private static void CloseLtf(LtfSeries x)
		{
			x.Bars.Add(x.Building);
			x.Building = null;
			if (x.Bars.Count > 4000) x.Bars.RemoveRange(0, 1500);
		}

		private void BuildHtfCandle(DateTime tLocal, DateTime tRange, double o, double h, double l, double c)
		{
			DateTime barOpen = tRange.AddMinutes(-1);
			DateTime windowStart = WindowStartFor(barOpen);

			if (currentCandle == null || windowStart != currentCandle.WindowStart)
			{
				// a new candle started; close the previous one if it was not closed on time (session gap)
				if (currentCandle != null && !currentCandle.Finalized)
					FinalizeCandle(currentCandle);

				currentCandle = new HtfCandle();
				currentCandle.WindowStart = windowStart;
				currentCandle.WindowEnd = windowStart.AddMinutes(candleMinutes);
				currentCandle.FirstBarTime = tLocal;
				currentCandle.LastBarTime = tLocal;
				currentCandle.Open = o;
				currentCandle.High = h;
				currentCandle.Low = l;
				currentCandle.Close = c;
				currentCandle.IsTimeBox = windowStart.TimeOfDay == anchor;
				currentCandle.IsPartial = firstCandle && barOpen > windowStart;
				firstCandle = false;
			}
			else
			{
				currentCandle.High = Math.Max(currentCandle.High, h);
				currentCandle.Low = Math.Min(currentCandle.Low, l);
				currentCandle.Close = c;
				currentCandle.LastBarTime = tLocal;
			}

			if (!currentCandle.Finalized && tRange >= currentCandle.WindowEnd)
				FinalizeCandle(currentCandle);
		}

		private bool IsRangeCandle(HtfCandle c)
		{
			return everyCandle || c.IsTimeBox;
		}

		// A candle closed: it decides the status of the range candle before it, and may itself be a new range.
		private void FinalizeCandle(HtfCandle c)
		{
			c.Finalized = true;
			HtfCandle range = prevCandle;
			prevCandle = c;
			if (range != null && IsRangeCandle(range) && !range.IsPartial)
				JudgeRange(range, c);

			if (IsRangeCandle(c))
			{
				if (c.IsPartial)
					Note(string.Format("Candle {0:MM-dd HH:mm} is incomplete (first candle after loading) - not used as a range", c.WindowStart));
				else
					MarkRange(c);
			}
		}

		// New range candle: box + "Range" + status "waiting for the next candle". Its next candle is watched live.
		private void MarkRange(HtfCandle r)
		{
			CrtSetup s = new CrtSetup();
			s.Range = r;
			s.Tag = RangeTag(r);
			s.NextStart = r.WindowEnd;
			s.NextEnd = r.WindowEnd.AddMinutes(candleMinutes);
			s.Mid = Instrument.MasterInstrument.RoundToTickSize((r.High + r.Low) / 2.0);
			s.HighSoFar = double.MinValue;
			s.LowSoFar = double.MaxValue;
			watching = s;

			Note(string.Format("Range {0:MM-dd HH:mm}-{1:HH:mm} H {2} L {3} - waiting for the next candle ({1:HH:mm}-{4:HH:mm})",
				r.WindowStart, r.WindowEnd, P(r.High), P(r.Low), s.NextEnd));
			if (!ShowDrawings) return;
			DrawRect(s.Tag + "_range", r.FirstBarTime, r.High, r.LastBarTime, r.Low, RangeBoxBrush, BoxOpacity);
			DrawText(s.Tag + "_name", "Range " + r.WindowStart.ToString("HH:mm", CultureInfo.InvariantCulture), r.FirstBarTime, r.High, 10, RangeBoxBrush, 9, TextAlignment.Left);
		}

		// While the next candle is forming: has it taken the range high / low, and how far did it go?
		private void UpdateSweep(DateTime tRange, double h, double l)
		{
			CrtSetup s = watching;
			if (s == null || tRange <= s.NextStart || tRange > s.NextEnd) return;
			s.HighSoFar = Math.Max(s.HighSoFar, h);
			s.LowSoFar = Math.Min(s.LowSoFar, l);
			if (h > s.Range.High) s.TookHigh = true;
			if (l < s.Range.Low) s.TookLow = true;
		}

		// On every 15m close during the next candle: 15m MSS after the sweep -> the CRT is valid -> limit order at
		// the 15m breaker, else the 5m breaker, else the 15m FVG, else the 5m FVG.
		private void LiveEntryCheck(DateTime tLocal, DateTime tRange)
		{
			CrtSetup s = watching;
			if (s == null || s.Decided || tRange <= s.NextStart || tRange > s.NextEnd) return;
			if (s.TookHigh && s.TookLow) { s.Decided = true; return; }   // both ends taken: not a CRT
			if (!s.TookHigh && !s.TookLow) return;
			int dir = s.TookHigh ? -1 : 1;
			if ((AllowedDirection == Crt4hDirection.LongOnly && dir < 0) || (AllowedDirection == Crt4hDirection.ShortOnly && dir > 0)) { s.Decided = true; return; }

			string why;
			MssInfo m1 = FindMssIn(mss1, s.NextStart, s.NextEnd, dir, dir < 0 ? s.Range.High : s.Range.Low, out why);
			if (m1 == null) return;
			s.Mss = m1;
			string valid = "VALID CRT - " + (dir > 0 ? "BUY" : "SELL") + " - " + mss1.Minutes + "m MSS";
			if (s.WaitBars < 0)
				Note(string.Format("Range {0:MM-dd HH:mm} -> {1}: the next candle took the {2}; {3}m MSS {4:MM-dd HH:mm} - close {5} {6} the swing {7} {8}",
					s.Range.WindowStart, valid, dir < 0 ? "high" : "low", mss1.Minutes, m1.Bar(m1.MssIdx).EndUser, P(m1.Bar(m1.MssIdx).Close),
					dir < 0 ? "below" : "above", dir < 0 ? "low" : "high", P(m1.Level)));
			if (ShowDrawings) DrawMss(s.Tag, m1, dir);

			if (!PlaceTrades)
			{
				s.Decided = true;
				return;
			}
			if ((active != null && active.State != TradeState.Done) || Position.MarketPosition != MarketPosition.Flat)
			{
				s.Decided = true;
				s.NoEntry = "another CRT trade is still open";
				Note(s.Tag + ": no entry - " + s.NoEntry);
				return;
			}
			if (FlattenBeforeWeekend && IsWeekendCutoff(tLocal))
			{
				s.Decided = true;
				s.NoEntry = "Friday cut-off";
				return;
			}
			if (ForceClose && UserTime(tLocal).TimeOfDay >= forceCloseTime)
			{
				s.Decided = true;
				s.NoEntry = "after the force-close time " + FormatClock(forceCloseTime) + " (" + TimeBoxTimeZone + ")";
				Note(s.Tag + ": no entry - " + s.NoEntry);
				return;
			}

			// stop: 1 tick above the sweep candle high (sell) / below its low (buy), plus the optional buffer
			double stop = Instrument.MasterInstrument.RoundToTickSize(dir < 0 ? s.HighSoFar + TickSize + StopBufferPoints : s.LowSoFar - TickSize - StopBufferPoints);
			MssInfo m2 = mss2 != null ? FindMssIn(mss2, s.NextStart, s.NextEnd, dir, dir < 0 ? s.Range.High : s.Range.Low, out why) : null;
			// the 15m move from the sweep to the MSS: buy -> sweep low up to the highest high so far; sell -> mirrored
			double legEnd = dir > 0 ? m1.Bar(m1.SweepIdx).High : m1.Bar(m1.SweepIdx).Low;
			for (int k = m1.SweepIdx; k <= m1.MssIdx; k++)
				legEnd = dir > 0 ? Math.Max(legEnd, m1.Bar(k).High) : Math.Min(legEnd, m1.Bar(k).Low);
			s.LegMid = Instrument.MasterInstrument.RoundToTickSize((m1.Extreme + legEnd) / 2.0);

			List<string> skipped = new List<string>();
			Zone z = BreakerZone(m1, s, dir, stop, skipped);
			if (z == null && m2 != null) z = BreakerZone(m2, s, dir, stop, skipped);
			if (z == null) z = FvgZone(m1, s, dir, stop, skipped);
			if (z == null && m2 != null) z = FvgZone(m2, s, dir, stop, skipped);
			if (z == null) z = LevelZone(m1, s, dir, stop, skipped);   // no zone in discount / premium -> the 50% level

			if (z == null)
			{
				// an FVG of the MSS move can still form on the next 15m candles
				if (s.WaitBars < 0) s.WaitBars = 2;
				else s.WaitBars--;
				if (s.WaitBars > 0) return;
				s.Decided = true;
				s.NoEntry = "no breaker block / FVG / 50% level to enter" + (skipped.Count > 0 ? " (" + string.Join("; ", skipped.ToArray()) + ")" : "");
				Note(s.Tag + ": no entry - " + s.NoEntry);
				return;
			}
			s.Decided = true;
			PlaceTrade(s, dir, z, stop, valid, tLocal, tRange);
		}

		private void PlaceTrade(CrtSetup s, int dir, Zone z, double stop, string valid, DateTime tLocal, DateTime tRange)
		{
			double pv = Instrument.MasterInstrument.PointValue;
			double riskPts = Math.Abs(stop - z.Entry);
			double risk1 = riskPts * pv;
			s.Id = "CRT" + (++tradeCounter);
			s.Signal = s.Id;
			s.Dir = dir;
			s.Zone = z;
			s.Entry = z.Entry;
			s.Stop = stop;
			// fixed size; the exit is always the opposite end of the range
			s.Qty = Math.Max(1, Contracts);
			s.Target = dir < 0 ? s.Range.Low : s.Range.High;
			s.Expiry = tRange.AddHours(OrderExpiryHours);
			s.ValidText = valid;
			s.State = TradeState.Working;
			active = s;

			SetStopLoss(s.Signal, CalculationMode.Price, s.Stop, false);
			SetProfitTarget(s.Signal, CalculationMode.Price, s.Target);
			s.EntryOrder = dir > 0 ? EnterLongLimit(1, true, s.Qty, s.Entry, s.Signal) : EnterShortLimit(1, true, s.Qty, s.Entry, s.Signal);

			// the order lives until the expiry or the force close, whichever comes first
			DateTime endLocal = tLocal.AddHours(OrderExpiryHours);
			string deadline = string.Format(CultureInfo.InvariantCulture, "not filled by {0:MM-dd HH:mm}", s.Expiry);
			if (ForceClose)
			{
				DateTime tUser = UserTime(tLocal);
				DateTime fcUser = tUser.Date + forceCloseTime;
				if (fcUser <= tUser) fcUser = fcUser.AddDays(1);
				DateTime fcLocal = sameTz(userTz) ? fcUser : ConvertTz(fcUser, userTz, ntTz);
				if (fcLocal < endLocal)
				{
					endLocal = fcLocal;
					deadline = string.Format(CultureInfo.InvariantCulture, "not filled by the force close {0} ({1})", FormatClock(forceCloseTime), TimeBoxTimeZone);
				}
			}
			string size = s.Qty + (s.Qty == 1 ? " contract" : " contracts");
			string sizeWhy = string.Format(CultureInfo.InvariantCulture, "stop {0} pts = ${1:0.00} per contract, ${2:0.00} in total", P(riskPts), risk1, risk1 * s.Qty);
			Note(string.Format(CultureInfo.InvariantCulture, "{0} ({1}): {2} LIMIT {3} @ {4} ({5} {6}), SL {7}, TP {8}{9} | {10} | cancelled if TP is reached first or {11} | {12} {13} (50% of the sweep-MSS move)",
				s.Tag, s.Id, dir > 0 ? "BUY" : "SELL", size, P(s.Entry), z.Tf, z.Rule, P(s.Stop), P(s.Target), " (opposite end)", sizeWhy, deadline,
				dir > 0 ? "discount below" : "premium above", P(s.LegMid)));
			if (s.EntryOrder == null)
				Note(s.Id + ": the order was IGNORED by NinjaTrader - turn on 'Trace orders (debug)' to see why");
			if (ShowDrawings) UpdateStatus();

			if (ShowDrawings)
			{
				DateTime end = endLocal;
				Brush zb = z.Model == "breaker" ? BreakerBrush : z.Model == "FVG" ? FvgBrush : Brushes.Gray;
				if (z.Model != "level") DrawRect(s.Tag + "_zone", z.Start, z.Top, end, z.Bottom, zb, 25);
				DrawText(s.Tag + "_zonet", (z.Model == "breaker" ? "BB " : z.Model == "FVG" ? "FVG " : "50% ") + z.Tf + "  " + P(s.Entry), z.Start, z.Top, 8, zb, 9, TextAlignment.Left);
				DrawLine(s.Tag + "_eq", s.Mss.Bar(s.Mss.SweepIdx).FirstTime, s.LegMid, end, s.LegMid, Brushes.Gray, DashStyleHelper.Dot, 1);
				DrawText(s.Tag + "_eqt", dir > 0 ? "discount below" : "premium above", end, s.LegMid, 8, Brushes.Gray, 8, TextAlignment.Right);
				DrawLine(s.Tag + "_entry", tLocal, s.Entry, end, s.Entry, Brushes.Cyan, DashStyleHelper.Solid, 2);
				DrawLine(s.Tag + "_sl", tLocal, s.Stop, end, s.Stop, Brushes.Red, DashStyleHelper.Solid, 2);
				DrawLine(s.Tag + "_tp", tLocal, s.Target, end, s.Target, Brushes.LimeGreen, DashStyleHelper.Solid, 2);
				DrawLine(s.Tag + "_rm", s.Range.FirstBarTime, s.Mid, end, s.Mid, Brushes.Gray, DashStyleHelper.Dash, 1);
			}
		}

		// Breaker block of one timeframe: the run of CONSECUTIVE opposite-colour candles at/before the swing the MSS broke
		// (down-close candles for sells, up-close / buying candles for buys - the whole run, not one candle).
		// Entry: block <= 6 points -> at the touch (its top for a buy, its bottom for a sell); bigger -> its 0.5 level.
		private Zone BreakerZone(MssInfo m, CrtSetup s, int dir, double stop, List<string> skipped)
		{
			List<LtfBar> b = m.Ser.Bars;
			string tf = m.Ser.Minutes + "m";
			for (int i = m.SwingIdx; i >= Math.Max(0, m.SwingIdx - BreakerLookback); i--)
			{
				if (!IsOpposite(dir, b[i])) continue;
				int first = i;
				while (first > 0 && i - first + 1 < BreakerMaxCandles && IsOpposite(dir, b[first - 1]))
					first--;
				double top = b[first].High, bottom = b[first].Low;
				for (int k = first + 1; k <= i; k++)
				{
					top = Math.Max(top, b[k].High);
					bottom = Math.Min(bottom, b[k].Low);
				}
				Zone z = new Zone();
				z.Model = "breaker";
				z.Tf = tf;
				z.Top = top;
				z.Bottom = bottom;
				z.Start = b[first].FirstTime;
				if (top - bottom <= BreakerTouchMaxSize + 1e-9)
				{
					z.Rule = "breaker touch";
					z.Entry = Instrument.MasterInstrument.RoundToTickSize(dir < 0 ? bottom : top);
				}
				else
				{
					z.Rule = "breaker 0.5";
					z.Entry = Instrument.MasterInstrument.RoundToTickSize((top + bottom) / 2.0);
				}
				string why = CheckEntry(s, dir, z.Entry, stop, m.Bar(m.MssIdx).Time);
				if (why == null) return z;
				skipped.Add(tf + " breaker: " + why);
				return null;
			}
			skipped.Add(tf + ": no breaker block");
			return null;
		}

		// FIRST FVG of the sweep -> MSS move (premium half for sells, discount half for buys). Entry: FVG <= 4 points ->
		// at the touch (its near edge); bigger -> just before its midpoint (15% of its height).
		private Zone FvgZone(MssInfo m, CrtSetup s, int dir, double stop, List<string> skipped)
		{
			List<LtfBar> b = m.Ser.Bars;
			string tf = m.Ser.Minutes + "m";
			double legMid = s.LegMid;
			int last = b.Count - 1;
			for (int j = m.SweepIdx + 2; j <= last; j++)
			{
				double top = dir < 0 ? b[j - 2].Low : b[j].Low;
				double bottom = dir < 0 ? b[j].High : b[j - 2].High;
				if (top - bottom < Math.Max(MinFvgPoints, TickSize) - 1e-9) continue;
				double mid = (top + bottom) / 2.0;
				if (dir < 0 ? mid <= legMid : mid >= legMid) continue;
				Zone z = new Zone();
				z.Model = "FVG";
				z.Tf = tf;
				z.Top = top;
				z.Bottom = bottom;
				z.Start = b[j - 2].FirstTime;
				if (top - bottom <= FvgTouchMaxSize + 1e-9)
				{
					z.Rule = "FVG touch";
					z.Entry = Instrument.MasterInstrument.RoundToTickSize(dir < 0 ? bottom : top);
				}
				else
				{
					z.Rule = "FVG, before 0.5";
					z.Entry = Instrument.MasterInstrument.RoundToTickSize(mid + dir * (top - bottom) * FvgEntryOffsetPercent / 100.0);
				}
				string why = CheckEntry(s, dir, z.Entry, stop, b[j].Time);
				if (why == null) return z;
				skipped.Add(tf + " FVG: " + why);
			}
			skipped.Add(tf + ": no FVG");
			return null;
		}

		// No breaker / FVG in discount (buy) / premium (sell): the limit goes at the 50% level of the sweep -> MSS move.
		private Zone LevelZone(MssInfo m, CrtSetup s, int dir, double stop, List<string> skipped)
		{
			Zone z = new Zone();
			z.Model = "level";
			z.Tf = m.Ser.Minutes + "m";
			z.Rule = "50% of the sweep-MSS move";
			z.Top = z.Bottom = z.Entry = s.LegMid;
			z.Start = m.Bar(m.SweepIdx).FirstTime;
			string why = CheckEntry(s, dir, z.Entry, stop, m.Bar(m.MssIdx).Time);
			if (why == null) return z;
			skipped.Add("50% level: " + why);
			return null;
		}

		// An entry level must be inside the stop, in discount (buy) / premium (sell) of the 15m sweep -> MSS move, and
		// not traded yet.
		private string CheckEntry(CrtSetup s, int dir, double entry, double stop, DateTime sinceLocal)
		{
			if ((dir < 0 ? stop - entry : entry - stop) < TickSize) return "entry is beyond the stop";
			if (dir < 0 ? entry < s.LegMid : entry > s.LegMid)
				return "entry is not in " + (dir < 0 ? "premium (above" : "discount (below") + " 50% of the sweep-MSS move, " + P(s.LegMid) + ")";
			if (dir < 0 ? Closes[1][0] >= entry : Closes[1][0] <= entry) return "price is already through the entry";
			if (TouchedSince(sinceLocal, entry, dir)) return "price already came back to it";
			return null;
		}

		private static bool IsOpposite(int dir, LtfBar b)
		{
			return dir < 0 ? b.Close < b.Open : b.Close > b.Open;
		}

		// Did any 1-minute bar after `afterLocal` (chart time) trade at / beyond the level? (high for sells, low for buys)
		private bool TouchedSince(DateTime afterLocal, double level, int dir)
		{
			for (int i = CurrentBars[1]; i >= 0 && CurrentBars[1] - i < 5000; i--)
			{
				if (BarsArray[1].GetTime(i) <= afterLocal) break;
				if (dir < 0 ? BarsArray[1].GetHigh(i) >= level : BarsArray[1].GetLow(i) <= level) return true;
			}
			return false;
		}

		// Working order: cancelled if the target is reached first or after the expiry. (An open trade keeps its stop and
		// target - the stop is not trailed.)
		private void ManageActive(DateTime tRange, double h, double l)
		{
			CrtSetup s = active;
			if (s == null || s.LiveCheck) return;
			if (s.State == TradeState.Working)
			{
				if (s.Dir < 0 ? l <= s.Target : h >= s.Target)
					CancelActive("target reached before the retracement");
				else if (tRange >= s.Expiry)
					CancelActive("not filled within " + OrderExpiryHours.ToString("0.##", CultureInfo.InvariantCulture) + "h after the MSS");
			}
		}

		private void CancelActive(string reason)
		{
			CrtSetup s = active;
			if (s == null || s.State != TradeState.Working) return;
			s.CancelReason = reason;
			Note(s.Id + ": cancelling the limit order - " + reason);
			if (IsCancellable(s.EntryOrder)) CancelOrder(s.EntryOrder);
			else FinishActive("order cancelled: " + reason);
		}

		private void CloseEverything(string reason)
		{
			if (active != null && active.State == TradeState.Working)
				CancelActive(reason);
			if (Position.MarketPosition != MarketPosition.Flat)
			{
				Note(reason + " - closing the open position");
				if (active != null) active.ExitReason = reason;
				ExitPosition(Position.MarketPosition == MarketPosition.Long ? 1 : -1, "CRT force close");
			}
		}

		private void ExitPosition(int dir, string name)
		{
			if (dir > 0) ExitLong(1, Position.Quantity, name, active != null && active.Signal != null ? active.Signal : "");
			else ExitShort(1, Position.Quantity, name, active != null && active.Signal != null ? active.Signal : "");
		}

		private void FinishActive(string result)
		{
			CrtSetup s = active;
			if (s == null) return;
			s.State = TradeState.Done;
			lastResult = string.Format("{0} {1} (range {2:MM-dd HH:mm}) - {3}", s.Id, s.Dir > 0 ? "BUY" : "SELL", s.Range.WindowStart, result);
			Note(s.Id + ": " + result);
			active = null;
			if (ShowDrawings) UpdateStatus();
		}

		// At the switch from historical bars to live, a limit order placed on the historical bars may not reach the
		// broker (Start behavior "Wait until flat"). If it is not live, send it again.
		private void ResendIfNotLive()
		{
			CrtSetup s = active;
			if (s == null || !s.LiveCheck) return;
			s.LiveCheck = false;
			if (s.State != TradeState.Working || IsAlive(s.EntryOrder)) return;
			s.Signal = s.Id + "-L";
			SetStopLoss(s.Signal, CalculationMode.Price, s.Stop, false);
			SetProfitTarget(s.Signal, CalculationMode.Price, s.Target);
			s.EntryOrder = s.Dir > 0 ? EnterLongLimit(1, true, s.Qty, s.Entry, s.Signal) : EnterShortLimit(1, true, s.Qty, s.Entry, s.Signal);
			Note(s.Id + ": strategy is now live - the limit order from the historical bars did not reach the broker, sending it now");
		}

		// The candle after the range candle closed: the range's final status.
		private void JudgeRange(HtfCandle range, HtfCandle next)
		{
			CrtSetup s = watching != null && watching.Range == range ? watching : null;
			bool entered = s != null && s.Id != null;
			string head = string.Format("Range {0:MM-dd HH:mm}-{1:HH:mm} H {2} L {3}, next candle H {4} L {5} C {6}",
				range.WindowStart, range.WindowEnd, P(range.High), P(range.Low), P(next.High), P(next.Low), P(next.Close));

			bool tookHigh = next.High > range.High;
			bool tookLow = next.Low < range.Low;
			bool closedInside = next.Close < range.High && next.Close > range.Low;
			int dir = tookHigh ? -1 : 1;

			string bad = null;
			if (!tookHigh && !tookLow) bad = "next candle did not take the range high or low";
			else if (tookHigh && tookLow) bad = "next candle took both the high and the low";
			else if (!closedInside) bad = "next candle took the " + (dir < 0 ? "high" : "low") + " but closed outside the range";
			else if ((AllowedDirection == Crt4hDirection.LongOnly && dir < 0) || (AllowedDirection == Crt4hDirection.ShortOnly && dir > 0))
				bad = (dir > 0 ? "buy" : "sell") + " setups are switched off (Allowed direction)";
			if (bad != null)
			{
				if (entered && active == s && s.State == TradeState.Working)
					CancelActive("the CRT became invalid: " + bad);
				if (entered)
				{
					Note(head + " -> CRT became INVALID: " + bad + (s.State == TradeState.InTrade ? " (the open trade keeps its stop / target)" : ""));
					return;
				}
				Invalid(range, head, bad);
				return;
			}

			// MSS inside the next candle (15m only)
			string why1;
			MssInfo m = FindMssIn(mss1, next.WindowStart, next.WindowEnd, dir, dir < 0 ? range.High : range.Low, out why1);
			if (m == null)
			{
				Invalid(range, head, "no MSS on " + mss1.Minutes + "m inside the next candle", why1);
				return;
			}

			string mssTxt = m.Ser.Minutes + "m MSS";
			string status = "VALID CRT - " + (dir > 0 ? "BUY" : "SELL") + " - " + mssTxt;
			double mid = Instrument.MasterInstrument.RoundToTickSize((range.High + range.Low) / 2.0);
			double sweepExt = dir < 0 ? next.High : next.Low;
			double target = dir < 0 ? range.Low : range.High;
			string noEntry = entered ? ""
				: !PlaceTrades ? " (trading is off)"
				: s != null && s.NoEntry != null ? " - no entry: " + (s.NoEntry.StartsWith("no breaker") ? "no breaker block / FVG" : s.NoEntry)
				: "";
			Note(string.Format("{0} -> {1}: the next candle took the {2} and closed back inside; {3} {4:MM-dd HH:mm} - close {5} {6} the swing {7} {8}. Range 50% = {9}, sweep {2} = {10}, target (opposite end) = {11}.",
				head, status + noEntry, dir < 0 ? "high" : "low", mssTxt, m.Bar(m.MssIdx).EndUser, P(m.Bar(m.MssIdx).Close), dir < 0 ? "below" : "above", dir < 0 ? "low" : "high", P(m.Level),
				P(mid), P(sweepExt), P(target)));

			if (!ShowDrawings) return;
			string t = RangeTag(range);
			DateTime end = next.LastBarTime.AddMinutes(candleMinutes);
			DrawRect(t + "_sweep", next.FirstBarTime, next.High, next.LastBarTime, next.Low, SweepBoxBrush, BoxOpacity);
			DrawText(t + "_label", dir > 0 ? "CRT BUY" : "CRT SELL", next.FirstBarTime, sweepExt, dir < 0 ? 12 : -12, SweepBoxBrush, 11, TextAlignment.Left);
			DrawLine(t + "_rh", range.FirstBarTime, range.High, end, range.High, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(t + "_rl", range.FirstBarTime, range.Low, end, range.Low, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(t + "_rm", range.FirstBarTime, mid, end, mid, Brushes.Gray, DashStyleHelper.Dash, 1);
			DrawLine(t + "_sx", next.FirstBarTime, sweepExt, end, sweepExt, SweepBoxBrush, DashStyleHelper.Dash, 1);
			DrawText(t + "_sxt", "sweep " + (dir < 0 ? "high " : "low ") + P(sweepExt), end, sweepExt, dir < 0 ? 8 : -8, SweepBoxBrush, 9, TextAlignment.Right);
			if (!entered) DrawMss(t, m, dir);
			UpdateStatus();
		}

		private void Invalid(HtfCandle range, string head, string reason, string detail = null)
		{
			Note(head + " -> INVALID CRT: " + reason + (detail != null ? " (" + detail + ")" : ""));
			if (!ShowDrawings || ShowInvalidRanges) return;
			string t = RangeTag(range);
			RemoveDrawObject(t + "_range");
			RemoveDrawObject(t + "_name");
		}

		// Sweep point = the candle (of this timeframe, inside [from, to)) with the highest high (sell) / lowest low (buy),
		// beyond the range end; ties keep the latest. MSS level = the FIRST swing low (sell) / swing high (buy) to the
		// LEFT of the sweep point (strength 1 = 3-candle swing). MSS = a later candle, still inside, closing beyond it.
		private MssInfo FindMssIn(LtfSeries x, DateTime from, DateTime to, int dir, double rangeEnd, out string why)
		{
			string tf = x.Minutes + "m";
			List<LtfBar> b = x.Bars;
			int first = -1, last = -1;
			for (int i = b.Count - 1; i >= 0; i--)
			{
				if (b[i].StartUser < from) break;
				if (b[i].EndUser <= to)
				{
					if (last < 0) last = i;
					first = i;
				}
			}
			if (first < 0)
			{
				why = "no " + tf + " candles inside the next candle";
				return null;
			}
			int sweepIdx = first;
			for (int i = first; i <= last; i++)
				if (dir < 0 ? b[i].High >= b[sweepIdx].High : b[i].Low <= b[sweepIdx].Low)
					sweepIdx = i;
			if (dir < 0 ? b[sweepIdx].High <= rangeEnd : b[sweepIdx].Low >= rangeEnd)
			{
				why = tf + ": the range " + (dir < 0 ? "high" : "low") + " is not taken yet";
				return null;
			}

			int n = SwingStrength, swingIdx = -1;
			for (int i = sweepIdx - n; i - n >= 0 && sweepIdx - i <= 300; i--)
			{
				bool swing = true;
				for (int k = 1; k <= n && swing; k++)
				{
					if (dir < 0)
						swing = b[i - k].Low > b[i].Low && b[i + k].Low >= b[i].Low;
					else
						swing = b[i - k].High < b[i].High && b[i + k].High <= b[i].High;
				}
				if (swing) { swingIdx = i; break; }
			}
			if (swingIdx < 0)
			{
				why = "no " + tf + " swing " + (dir < 0 ? "low" : "high") + " to the left of the sweep";
				return null;
			}
			double level = dir < 0 ? b[swingIdx].Low : b[swingIdx].High;
			for (int j = sweepIdx + 1; j <= last; j++)
			{
				if (dir < 0 ? b[j].Close < level : b[j].Close > level)
				{
					MssInfo m = new MssInfo();
					m.Ser = x;
					m.SweepIdx = sweepIdx;
					m.SwingIdx = swingIdx;
					m.MssIdx = j;
					m.Level = level;
					m.Extreme = dir < 0 ? b[sweepIdx].High : b[sweepIdx].Low;
					why = null;
					return m;
				}
			}
			why = string.Format(CultureInfo.InvariantCulture, "{0}: no close {1} {2} between the sweep at {3:HH:mm} and {4:HH:mm}",
				tf, dir < 0 ? "below the swing low" : "above the swing high", P(level), b[sweepIdx].EndUser, to);
			return null;
		}

		private bool IsWeekendCutoff(DateTime tLocal)
		{
			DateTime ny = ConvertTz(tLocal, ntTz, nyTz);
			return ny.DayOfWeek == DayOfWeek.Friday && ny.TimeOfDay >= WeekendCutoffNy;
		}

		#endregion

		#region Test order / order events

		// Optional check that orders reach the broker: a 1-contract BUY LIMIT 5% below the price (it cannot fill in
		// the minute it is live), cancelled again on the next 1-minute bar. The result is printed in the Output window.
		private void RunTestOrder()
		{
			if (testStep == 0)
			{
				testStep = 1;
				if (Position.MarketPosition != MarketPosition.Flat)
				{
					testStep = 2;
					Note("TEST ORDER skipped - a position is open");
					return;
				}
				double px = Instrument.MasterInstrument.RoundToTickSize(Closes[1][0] * 0.95);
				Note(string.Format("TEST ORDER: sending BUY LIMIT 1 contract @ {0} (5% below the price, it will not fill) to account {1}",
					P(px), Account != null ? Account.Name : "?"));
				testOrder = EnterLongLimit(1, true, 1, px, TestSignal);
				if (testOrder == null)
				{
					testStep = 2;
					Note("TEST ORDER was IGNORED by NinjaTrader - turn on 'Trace orders (debug)' to see why");
				}
			}
			else if (testStep == 1 && testOrder != null)
			{
				OrderState st = testOrder.OrderState;
				if (st != OrderState.Filled && st != OrderState.Cancelled && st != OrderState.Rejected
					&& st != OrderState.CancelPending && st != OrderState.CancelSubmitted)
					CancelOrder(testOrder);
			}
		}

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
					Note("TEST ORDER REJECTED: " + error + " " + comment + " - orders cannot be placed on this account / instrument");
				}
				else if (orderState == OrderState.Cancelled)
				{
					testStep = 2;
					Note("TEST ORDER cancelled - test finished");
				}
				return;
			}

			if (orderState == OrderState.Rejected)
				Note("ORDER REJECTED: " + order.Name + " " + error + " " + comment);

			CrtSetup s = active;
			if (s == null || order.Name != s.Signal) return;
			s.EntryOrder = order;
			if (s.State != TradeState.Working || s.LiveCheck) return;
			if (orderState == OrderState.Rejected)
				FinishActive("order rejected: " + comment);
			else if (orderState == OrderState.Cancelled && order.Filled == 0)
				FinishActive("order cancelled: " + (s.CancelReason ?? "cancelled"));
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
			CrtSetup s = active;
			if (s == null) return;
			if (o.Name == s.Signal)
			{
				if (s.State == TradeState.Working)
				{
					s.State = TradeState.InTrade;
					s.LiveCheck = false;
				}
				s.FillPrice = o.AverageFillPrice;
				Note(string.Format("{0}: entry filled {1}/{2} @ {3}", s.Id, o.Filled, s.Qty, P(o.AverageFillPrice)));
				if (ShowDrawings) UpdateStatus();
				return;
			}
			if (o.FromEntrySignal == s.Signal)
			{
				s.LastExitName = o.Name;
				s.LastExitPrice = price;
				Note(string.Format("{0}: {1} filled {2} @ {3}", s.Id, o.Name, quantity, P(price)));
			}
		}

		protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
		{
			CrtSetup s = active;
			if (marketPosition != MarketPosition.Flat || s == null || s.State != TradeState.InTrade) return;
			double pnl = (s.LastExitPrice - s.FillPrice) * s.Dir * s.Qty * Instrument.MasterInstrument.PointValue;
			string how = s.LastExitName == "Profit target" ? "TP hit"
				: s.LastExitName == "Stop loss" ? "SL hit"
				: s.ExitReason ?? "closed";
			FinishActive(string.Format(CultureInfo.InvariantCulture, "{0} @ {1} ({2}${3:0.00})", how, P(s.LastExitPrice), pnl >= 0 ? "+" : "-", Math.Abs(pnl)));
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

		#endregion

		#region Drawing / status

		private string RangeTag(HtfCandle r)
		{
			return TagPrefix + r.WindowStart.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
		}

		private void DrawRect(string tag, DateTime t1, double y1, DateTime t2, double y2, Brush brush, int opacity)
		{
			Draw.Rectangle(this, tag, false, t1, y1, t2, y2, brush, brush, opacity);
		}

		private void DrawLine(string tag, DateTime t1, double y1, DateTime t2, double y2, Brush brush, DashStyleHelper dash, int width)
		{
			Draw.Line(this, tag, false, t1, y1, t2, y2, brush, dash, width);
		}

		private void DrawText(string tag, string text, DateTime t, double y, int yOffset, Brush brush, int size, TextAlignment align)
		{
			Draw.Text(this, tag, false, text, t, y, yOffset, brush, new SimpleFont("Arial", size), align, Brushes.Transparent, Brushes.Transparent, 0);
		}

		private void DrawMss(string tag, MssInfo m, int dir)
		{
			LtfBar sw = m.Bar(m.SwingIdx), ms = m.Bar(m.MssIdx);
			DrawLine(tag + "_mss", sw.FirstTime, m.Level, ms.Time, m.Level, MssBrush, DashStyleHelper.Solid, MssLineWidth);
			if (!string.IsNullOrWhiteSpace(MssText))
				DrawText(tag + "_msst", MssText + " " + m.Ser.Minutes + "m", sw.FirstTime.AddTicks((ms.Time - sw.FirstTime).Ticks / 2), m.Level,
					dir < 0 ? -(MssTextSize + 4) : MssTextSize + 4, MssBrush, MssTextSize, TextAlignment.Center);
		}

		private void UpdateStatus()
		{
			string mss = "MSS " + mss1.Minutes + "m";
			string trade = null;
			if (active != null && active.State == TradeState.Working)
				trade = string.Format("{0}: {1} LIMIT {2} @ {3}, SL {4}, TP {5}", active.Id, active.Dir > 0 ? "BUY" : "SELL", active.Qty, P(active.Entry), P(active.Stop), P(active.Target));
			else if (active != null && active.State == TradeState.InTrade)
				trade = string.Format("{0}: {1} {2} @ {3}, SL {4}, TP {5}", active.Id, active.Dir > 0 ? "LONG" : "SHORT", active.Qty, P(active.FillPrice), P(active.Stop), P(active.Target));
			Draw.TextFixed(this, TagPrefix + "status", "CRT | " + RangesShort() + " | " + mss + " | " + (PlaceTrades ? "trading valid CRTs" : "trading OFF")
				+ (trade != null ? "\n" + trade : "") + (lastResult != null ? "\nLast trade: " + lastResult : "") + (chartWarning != null ? "\n" + chartWarning : ""), TextPosition.TopLeft);
		}

		private string RangesShort()
		{
			if (everyCandle) return "ICT 4H ranges (MGC/GC): 6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York";
			if (RangeMode == Crt4hRangeMode.Ict2AmOnly) return "range: the 2 AM 4H candle (2:00-6:00 AM New York)";
			return "range candle " + FormatClock(anchor) + "-" + FormatClock(anchor.Add(TimeSpan.FromMinutes(candleMinutes))) + " (" + TimeBoxTimeZone + ")";
		}

		// The range candles in their own time zone and on the NinjaTrader clock.
		private string RangesText()
		{
			Func<DateTime, string> clock = t => t.ToString("h:mm tt", CultureInfo.InvariantCulture);
			Func<DateTime, string> nt = t => clock(sameTz(rangeTz) ? t : ConvertTz(t, rangeTz, ntTz));
			DateTime r = DateTime.Today + anchor;
			if (everyCandle)
			{
				string own = "Ranges: every ICT 4H candle of the CME day (6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York)";
				if (sameTz(rangeTz)) return own;
				string list = string.Join(", ", Enumerable.Range(0, 6).Select(i => nt(r.AddHours(4 * i))).ToArray());
				return own + " = " + list + " on your NinjaTrader clock";
			}
			DateTime e = r.AddMinutes(candleMinutes), e2 = r.AddMinutes(2 * candleMinutes);
			string txt = RangeMode == Crt4hRangeMode.Ict2AmOnly
				? string.Format("Range: only the 2 AM 4H candle - range candle {0}-{1}, next candle {1}-{2} (New York)", clock(r), clock(e), clock(e2))
				: string.Format("Range candle {0}-{1}, next candle {1}-{2} ({3})", clock(r), clock(e), clock(e2), TimeBoxTimeZone);
			if (sameTz(rangeTz)) return txt;
			return txt + " = range " + nt(r) + "-" + nt(e) + ", next " + nt(e) + "-" + nt(e2) + " on your NinjaTrader clock";
		}

		#endregion

		#region Utilities

		private DateTime UserTime(DateTime tLocal)
		{
			return sameTz(userTz) ? tLocal : ConvertTz(tLocal, ntTz, userTz);
		}

		private bool sameTz(TimeZoneInfo z)
		{
			return z == null || ntTz == null || z.Id == ntTz.Id;
		}

		private DateTime ToRange(DateTime chartTime)
		{
			return sameTz(rangeTz) ? chartTime : ConvertTz(chartTime, ntTz, rangeTz);
		}

		// Start of the range-length candle that contains t (grid anchored at the range start time).
		private DateTime WindowStartFor(DateTime t)
		{
			DateTime a = t.Date + anchor;
			if (t < a) a = a.AddDays(-1);
			int k = (int)Math.Floor((t - a).TotalMinutes / candleMinutes);
			return a.AddMinutes((double)k * candleMinutes);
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

		private void ValidateChart()
		{
			if (BarsArray[0].BarsPeriod.BarsPeriodType != BarsPeriodType.Minute)
				chartWarning = "Note: use a minute chart for the drawings.";
			if (chartWarning != null)
				Print("[CRT] " + chartWarning);
			Print("[CRT] " + (PlaceTrades
				? string.Format(CultureInfo.InvariantCulture, "Trading valid CRTs: limit at 15m / 5m breaker or FVG after the 15m MSS; {0} contract(s) per trade; stop 1 tick above the sweep candle high / below its low (not trailed); exit at the opposite end of the range; order expires after {1:0.##}h.",
					Math.Max(1, Contracts), OrderExpiryHours)
				: "Trading is OFF - the strategy only marks CRT ranges (VALID / INVALID)."));
			Print("[CRT] " + RangesText());
			Print("[CRT] MSS: " + mss1.Minutes + "m inside the next candle; entry zones " + mss1.Minutes + "m" + (mss2 != null ? ", then " + mss2.Minutes + "m" : "") + ". Force close: "
				+ (ForceClose ? "every day at " + FormatClock(forceCloseTime) + " (" + TimeBoxTimeZone + ")" : "off") + ".");
			if (!everyCandle && candleMinutes < 3 * mss1.Minutes)
				Print("[CRT] Note: the candle (" + candleMinutes + " min) holds fewer than 3 MSS candles (" + mss1.Minutes + " min) - an MSS inside it is hardly possible.");
			if (Instrument != null)
			{
				string nm = Instrument.MasterInstrument.Name.ToUpperInvariant();
				if (nm != "GC" && nm != "MGC")
					Print("[CRT] Note: the ICT 4H ranges are made for MGC / GC; running on " + Instrument.MasterInstrument.Name + ".");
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
		[Display(Name = "Range mode", Description = "Ict2AmOnly (default) = only the 2:00-6:00 AM New York 4H candle is a range. IctFutures4H = every 4H candle of the CME day (6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York). Custom = your own candle (start / end time below), once a day.", Order = 1, GroupName = "1. CRT Range")]
		public Crt4hRangeMode RangeMode { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Time zone", Description = "Time zone of the custom range candle and of the force-close time. (The ICT 4H ranges always use New York.)", Order = 2, GroupName = "1. CRT Range")]
		public Crt4hTimeZone TimeBoxTimeZone { get; set; }

		[NinjaScriptProperty]
		[Range(1, 12)]
		[Display(Name = "Custom range start - hour (1-12)", Description = "Range mode Custom: start of your range candle. The next candle has the same length.", Order = 3, GroupName = "1. CRT Range")]
		public int RangeStartHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Custom range start - minute", Order = 4, GroupName = "1. CRT Range")]
		public int RangeStartMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Custom range start - AM/PM", Order = 5, GroupName = "1. CRT Range")]
		public Crt4hAmPm RangeStartAmPm { get; set; }

		[NinjaScriptProperty]
		[Range(1, 12)]
		[Display(Name = "Custom range end - hour (1-12)", Description = "Range mode Custom: end of your range candle (an end before the start crosses midnight).", Order = 6, GroupName = "1. CRT Range")]
		public int RangeEndHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Custom range end - minute", Order = 7, GroupName = "1. CRT Range")]
		public int RangeEndMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Custom range end - AM/PM", Order = 8, GroupName = "1. CRT Range")]
		public Crt4hAmPm RangeEndAmPm { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Allowed direction", Description = "Both / LongOnly (low taken, buy setups) / ShortOnly (high taken, sell setups).", Order = 9, GroupName = "1. CRT Range")]
		public Crt4hDirection AllowedDirection { get; set; }

		[NinjaScriptProperty]
		[Range(1, 240)]
		[Display(Name = "MSS timeframe (minutes)", Description = "The MSS must happen on these candles inside the next candle (default 15).", Order = 1, GroupName = "2. CRT Confirmation (MSS)")]
		public int MssTimeframeMinutes { get; set; }

		[NinjaScriptProperty]
		[Range(1, 240)]
		[Display(Name = "2nd timeframe for breaker / FVG (minutes)", Description = "Entry zones: breaker block and FVG of the MSS timeframe first, then of this timeframe (default 5). Not used for the MSS.", Order = 2, GroupName = "2. CRT Confirmation (MSS)")]
		public int ZoneTimeframe2Minutes { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Swing strength (bars each side)", Description = "1 = 3-candle swing. The MSS level is the first swing to the left of the sweep point.", Order = 3, GroupName = "2. CRT Confirmation (MSS)")]
		public int SwingStrength { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Place trades", Description = "On: a valid CRT (15m MSS) places a limit order at the breaker block / FVG. Off: ranges are only marked.", Order = 1, GroupName = "3. Entry & Size")]
		public bool PlaceTrades { get; set; }

		[NinjaScriptProperty]
		[Range(0.25, 48)]
		[Display(Name = "Order expiry (hours after the MSS)", Description = "An unfilled limit order is cancelled this long after the MSS (default 6). It is also cancelled if the target is reached first.", Order = 2, GroupName = "3. Entry & Size")]
		public double OrderExpiryHours { get; set; }

		[NinjaScriptProperty]
		[Range(0, double.MaxValue)]
		[Display(Name = "Stop buffer (points)", Description = "Stop = 1 tick above the sweep candle high (sell) / below its low (buy). This many points further away (default 0).", Order = 3, GroupName = "3. Entry & Size")]
		public double StopBufferPoints { get; set; }

		[NinjaScriptProperty]
		[Range(1, 100)]
		[Display(Name = "Contracts per trade", Description = "Every trade uses this many MGC / GC contracts (default 1). The exit is always the opposite end of the range.", Order = 4, GroupName = "3. Entry & Size")]
		public int Contracts { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Force close", Description = "Every day at the force-close time working orders are cancelled and any open position is closed.", Order = 1, GroupName = "4. Force Close / Session")]
		public bool ForceClose { get; set; }

		[NinjaScriptProperty]
		[Range(1, 12)]
		[Display(Name = "Force close - hour (1-12)", Description = "Default 1:00 PM (time zone setting, New York by default). The open position is closed and a working order cancelled; no new order after this time on the same day.", Order = 2, GroupName = "4. Force Close / Session")]
		public int ForceCloseHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Force close - minute", Order = 3, GroupName = "4. Force Close / Session")]
		public int ForceCloseMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Force close - AM/PM", Order = 4, GroupName = "4. Force Close / Session")]
		public Crt4hAmPm ForceCloseAmPm { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Flatten before weekend", Description = "Friday 4:45 PM New York: close any open position.", Order = 5, GroupName = "4. Force Close / Session")]
		public bool FlattenBeforeWeekend { get; set; }

		[Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
		public bool ShowDrawings { get; set; }

		[Display(Name = "Show invalid ranges", Description = "Keep the boxes of INVALID ranges on the chart. Off = only valid CRTs stay (the reason is always in the Output window).", Order = 2, GroupName = "5. Display")]
		public bool ShowInvalidRanges { get; set; }

		[Display(Name = "Print log to Output window", Order = 3, GroupName = "5. Display")]
		public bool EnableLog { get; set; }

		[XmlIgnore]
		[Display(Name = "CRT range box colour", Order = 4, GroupName = "5. Display")]
		public Brush RangeBoxBrush { get; set; }

		[Browsable(false)]
		public string RangeBoxBrushSerializable
		{
			get { return Serialize.BrushToString(RangeBoxBrush); }
			set { RangeBoxBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Sweep candle box colour", Order = 5, GroupName = "5. Display")]
		public Brush SweepBoxBrush { get; set; }

		[Browsable(false)]
		public string SweepBoxBrushSerializable
		{
			get { return Serialize.BrushToString(SweepBoxBrush); }
			set { SweepBoxBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Box fill opacity (%)", Description = "0 = outline only, 100 = solid.", Order = 6, GroupName = "5. Display")]
		public int BoxOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "MSS line colour", Order = 7, GroupName = "5. Display")]
		public Brush MssBrush { get; set; }

		[Browsable(false)]
		public string MssBrushSerializable
		{
			get { return Serialize.BrushToString(MssBrush); }
			set { MssBrush = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "MSS line width", Order = 8, GroupName = "5. Display")]
		public int MssLineWidth { get; set; }

		[Display(Name = "MSS text", Description = "Text written on the MSS line (the timeframe is added, e.g. MSS 15m). Leave empty for no text.", Order = 9, GroupName = "5. Display")]
		public string MssText { get; set; }

		[Range(6, 30)]
		[Display(Name = "MSS text size", Order = 10, GroupName = "5. Display")]
		public int MssTextSize { get; set; }

		[XmlIgnore]
		[Display(Name = "Breaker block colour", Order = 13, GroupName = "5. Display")]
		public Brush BreakerBrush { get; set; }

		[Browsable(false)]
		public string BreakerBrushSerializable
		{
			get { return Serialize.BrushToString(BreakerBrush); }
			set { BreakerBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "FVG colour", Order = 14, GroupName = "5. Display")]
		public Brush FvgBrush { get; set; }

		[Browsable(false)]
		public string FvgBrushSerializable
		{
			get { return Serialize.BrushToString(FvgBrush); }
			set { FvgBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Trace orders (debug)", Description = "Also print NinjaTrader's own order messages, e.g. why an order was ignored or rejected.", Order = 1, GroupName = "6. Diagnostics")]
		public bool TraceOrdersDebug { get; set; }

		[Display(Name = "Send test order when live", Description = "When the strategy goes live: a 1-contract BUY LIMIT 5% below the price, cancelled one minute later, to check that orders reach your broker. The result is printed in the Output window.", Order = 2, GroupName = "6. Diagnostics")]
		public bool SendTestOrder { get; set; }

		#endregion
	}
}
