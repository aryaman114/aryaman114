//
// CRT Strategy - Candle Range Theory for NinjaTrader 8, gold futures (GC / MGC)
//
// THIS VERSION FINDS AND DRAWS CRT SETUPS ONLY - IT DOES NOT PLACE TRADES.
// The lower-timeframe entry (MSS + breaker / FVG), the risk / position-size rules and "cancel if 50% hit before
// fill" were removed. A new entry will be added again.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//          (and Indicators\CrtDrawings.cs to the Indicators folder), then press F5 in the NinjaScript Editor.
//
// Chart:   any minute chart. The strategy adds a 1 minute series itself and builds your range / sweep candles
//          and the MSS-timeframe candles from it.
//
// What it marks (buy and sell model) - a CRT is valid only when ALL of this is true:
//   1. Range candle = YOUR candle: start time and end time (hour, minute, AM/PM) in the settings (wicks included).
//   2. Sweep candle = the next candle of the same length (it starts when the range candle ends). It must trade
//                     beyond ONE end of the range and close back inside. High swept -> SELL setup (target: range
//                     low). Low swept -> BUY setup (target: range high). An inside candle that sweeps neither
//                     end, both ends swept or a close outside the range -> not a CRT.
//   3. MSS inside the sweep candle: on the MSS timeframe (default 15 minute) a candle closes beyond the FIRST
//                     3-candle swing to the LEFT of the sweep point (the candle that made the sweep high / low),
//                     before the sweep candle closes. No MSS -> not a CRT.
//   Drawn: range box, sweep box, label, the MSS line, and the range high / low / 50% and sweep high / low lines
//   through the next candle. The CrtDrawings indicator shows the same drawings on your other charts.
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

		// One candle of the MSS timeframe (default 15 minutes), built from the 1-minute series.
		private class LtfBar
		{
			public DateTime StartUser, EndUser;   // time-box time zone
			public DateTime FirstTime, Time;      // chart time of its first / last 1-minute bar
			public double Open, High, Low, Close;
		}

		private class CrtSetup
		{
			public string Id;
			public int Direction;              // +1 = BUY (range low swept), -1 = SELL (range high swept)
			public HtfCandle Range;
			public HtfCandle Sweep;
			public double RangeHigh, RangeLow, RangeMid;
			public double SweepExtreme;        // sweep candle high (sell) / low (buy)
			public double FinalTarget;         // opposite end of the range
			public LtfBar SwingBar, MssBar;    // MSS: the broken swing and the candle that closed beyond it
			public double MssLevel;
		}

		#endregion

		#region Fields

		private const string TagPrefix = "CRT4H_";
		private static readonly TimeSpan WeekendCutoffNy = new TimeSpan(16, 45, 0);

		private TimeZoneInfo ntTz;
		private TimeZoneInfo userTz;
		private TimeZoneInfo nyTz;
		private bool sameTz;
		private TimeSpan anchor;          // range candle start (time of day, time-box time zone)
		private int candleMinutes;        // length of the range candle (= length of the sweep candle)
		private int mssMinutes;           // MSS timeframe
		private readonly List<LtfBar> ltf = new List<LtfBar>();
		private LtfBar ltfBuilding;
		private string chartWarning;

		private HtfCandle currentCandle;
		private HtfCandle prevCandle;
		private bool firstCandle = true;
		private int setupCounter;
		private string lastResult;    // last CRT found, shown in the status box
		private bool weekendExitSent;

		private bool hubChecked;
		private string hubKey;        // instrument the drawings are shared under for the CrtDrawings indicator (null = not shared)

		private const string TestSignal = "CRT_TEST";
		private Order testOrder;
		private int testStep;         // 0 = not sent, 1 = sent, 2 = finished
		private bool testWorkingLogged;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = @"CRT (Candle Range Theory) for gold futures (GC / MGC): your range candle (start / end time, AM/PM), the next candle sweeping one end and closing back inside, and an MSS (default 15m) inside that sweep candle. Finds and draws valid CRTs only; this version does not place trades.";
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
				RangeEndHour = 6;
				RangeEndMinute = 0;
				RangeEndAmPm = Crt4hAmPm.AM;
				MssTimeframeMinutes = 15;
				SwingStrength = 1;
				OnlyTimeBoxCandle = true;
				AllowedDirection = Crt4hDirection.Both;

				FlattenBeforeWeekend = true;
				ShowDrawings = true;
				EnableLog = true;
				ShareDrawings = true;
				TraceOrdersDebug = false;
				SendTestOrder = false;
				RangeBoxBrush = Brushes.DodgerBlue;
				SweepBoxBrush = Brushes.Orange;
				BoxOpacity = 10;
				MssBrush = Brushes.Magenta;
				MssLineWidth = 2;
				MssText = "MSS";
				MssTextSize = 11;
			}
			else if (State == State.Configure)
			{
				// 1-minute series: builds the time-box candles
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
				candleMinutes = (int)Math.Round((To24h(RangeEndHour, RangeEndMinute, RangeEndAmPm) - anchor).TotalMinutes);
				if (candleMinutes <= 0) candleMinutes += 1440;      // e.g. 10:00 PM -> 2:00 AM
				mssMinutes = Math.Max(1, MssTimeframeMinutes);
				ValidateChart();
			}
			else if (State == State.Realtime)
			{
				if (testOrder != null) testOrder = GetRealtimeOrder(testOrder);
				Print(string.Format("[CRT] ===== LIVE on account {0}, {1} - setups are marked only, no trades =====",
					Account != null ? Account.Name : "?", Instrument != null ? Instrument.FullName : "?"));
				Print("[CRT] " + TimeBoxText());
				if (lastResult != null)
					Print("[CRT] Last CRT: " + lastResult);
			}
			else if (State == State.Terminated)
			{
				if (hubKey != null)
					CrtDrawingHub.SetStatus(hubKey, "CRT | CrtStrategy on " + hubKey + " stopped - drawings kept from the last run");
			}
		}

		protected override void OnBarUpdate()
		{
			// everything runs on the 1-minute series; the chart series is only used for the drawings
			if (BarsInProgress == 1)
				ProcessMinuteBar();
		}

		#region 1-minute series: time box candles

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
				if (ShowDrawings) UpdateStatus();
			}

			if (SendTestOrder && State == State.Realtime)
				RunTestOrder();

			// safety: no position is kept over the weekend (only the test order could ever open one)
			if (Position.MarketPosition == MarketPosition.Flat)
				weekendExitSent = false;
			else if (FlattenBeforeWeekend && IsWeekendCutoff(tLocal) && !weekendExitSent)
			{
				weekendExitSent = true;
				Note("Friday cut-off - flattening position before the weekend");
				if (Position.MarketPosition == MarketPosition.Long) ExitLong();
				else ExitShort();
			}

			FeedLtf(tLocal, tUser, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);   // first, so the last MSS candle is complete
			BuildHtfCandle(tLocal, tUser, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);
		}

		// MSS-timeframe candles, lined up with the range start time (so they fit inside the range / sweep candles).
		private void FeedLtf(DateTime tLocal, DateTime tUser, double o, double h, double l, double c)
		{
			DateTime openUser = tUser.AddMinutes(-1);
			DateTime a = openUser.Date + anchor;
			if (openUser < a) a = a.AddDays(-1);
			int k = (int)Math.Floor((openUser - a).TotalMinutes / mssMinutes);
			DateTime start = a.AddMinutes((double)k * mssMinutes);

			if (ltfBuilding != null && ltfBuilding.StartUser != start)
				CloseLtf();   // never reached its end time (session gap)
			if (ltfBuilding == null)
			{
				ltfBuilding = new LtfBar();
				ltfBuilding.StartUser = start;
				ltfBuilding.EndUser = start.AddMinutes(mssMinutes);
				ltfBuilding.FirstTime = tLocal;
				ltfBuilding.Time = tLocal;
				ltfBuilding.Open = o;
				ltfBuilding.High = h;
				ltfBuilding.Low = l;
				ltfBuilding.Close = c;
			}
			else
			{
				ltfBuilding.High = Math.Max(ltfBuilding.High, h);
				ltfBuilding.Low = Math.Min(ltfBuilding.Low, l);
				ltfBuilding.Close = c;
				ltfBuilding.Time = tLocal;
			}
			if (tUser >= ltfBuilding.EndUser)
				CloseLtf();
		}

		private void CloseLtf()
		{
			ltf.Add(ltfBuilding);
			ltfBuilding = null;
			if (ltf.Count > 3000) ltf.RemoveRange(0, 1000);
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
				currentCandle.WindowEnd = windowStart.AddMinutes(candleMinutes);
				currentCandle.FirstBarTime = tLocal;
				currentCandle.LastBarTime = tLocal;
				currentCandle.Open = o;
				currentCandle.High = h;
				currentCandle.Low = l;
				currentCandle.Close = c;
				currentCandle.IsTimeBox = windowStart.TimeOfDay == anchor;
				currentCandle.IsPartial = firstCandle && barOpenUser > windowStart;
				firstCandle = false;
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
				Note(string.Format("Candle {0:MM-dd HH:mm} closed - the first candle after loading is incomplete, not used", sweep.WindowStart));
				return;
			}
			if (OnlyTimeBoxCandle && !range.IsTimeBox)
			{
				Note(string.Format("Candle {0:MM-dd HH:mm}-{1:HH:mm} ({2}) closed - no CRT check: the range candle must start at {3} (time box)",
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

			// MSS inside the sweep candle (MSS timeframe): a close beyond the first swing to the left of the sweep point
			LtfBar swingBar, mssBar;
			double mssLevel;
			string why;
			if (!FindMss(sweep, dir, out swingBar, out mssBar, out mssLevel, out why))
			{
				Note(label + " -> " + (dir < 0 ? "high" : "low") + " swept, but " + why + " - not a valid CRT");
				return;
			}

			CrtSetup s = new CrtSetup();
			s.Id = "CRT" + (++setupCounter);
			s.Direction = dir;
			s.Range = range;
			s.Sweep = sweep;
			s.RangeHigh = range.High;
			s.RangeLow = range.Low;
			s.RangeMid = Instrument.MasterInstrument.RoundToTickSize((range.High + range.Low) / 2.0);
			s.SweepExtreme = dir < 0 ? sweep.High : sweep.Low;
			s.FinalTarget = dir < 0 ? range.Low : range.High;
			s.SwingBar = swingBar;
			s.MssBar = mssBar;
			s.MssLevel = mssLevel;

			lastResult = string.Format("{0} {1} - range {2:MM-dd HH:mm}, sweep {3} {4}, 50% {5}, target {6}", s.Id, dir > 0 ? "BUY" : "SELL",
				range.WindowStart, dir < 0 ? "high" : "low", P(s.SweepExtreme), P(s.RangeMid), P(s.FinalTarget));
			Note(string.Format("{0}: {1} CRT confirmed. {2}. {3}m MSS {4:MM-dd HH:mm} - close {5} {6} the swing {7} {8}. 50% = {9}, sweep {10} = {11}, target (opposite end) = {12}. No entry rule set - nothing is traded.",
				s.Id, dir > 0 ? "BUY" : "SELL", label, mssMinutes, mssBar.EndUser, P(mssBar.Close), dir < 0 ? "below" : "above", dir < 0 ? "low" : "high", P(mssLevel),
				P(s.RangeMid), dir < 0 ? "high" : "low", P(s.SweepExtreme), P(s.FinalTarget)));

			if (ShowDrawings)
			{
				DrawSetup(s);
				UpdateStatus();
			}
		}

		// Sweep point = the MSS-timeframe candle of the sweep candle with its high (sell) / low (buy); ties keep the latest.
		// MSS level   = the FIRST swing low (sell) / swing high (buy) to the LEFT of the sweep point.
		//               Swing strength 1 = 3-candle swing (the middle candle's low below both neighbours).
		// MSS         = a candle after the sweep point, still inside the sweep candle, closing beyond that level.
		private bool FindMss(HtfCandle sweep, int dir, out LtfBar swingBar, out LtfBar mssBar, out double level, out string why)
		{
			swingBar = null;
			mssBar = null;
			level = 0;
			string tf = mssMinutes + "m";

			int first = -1, last = -1;
			for (int i = ltf.Count - 1; i >= 0; i--)
			{
				LtfBar b = ltf[i];
				if (b.StartUser < sweep.WindowStart) break;
				if (b.EndUser <= sweep.WindowEnd)
				{
					if (last < 0) last = i;
					first = i;
				}
			}
			if (first < 0)
			{
				why = "no " + tf + " candles inside the sweep candle";
				return false;
			}

			int anchorIdx = first;
			for (int i = first; i <= last; i++)
				if (dir < 0 ? ltf[i].High >= ltf[anchorIdx].High : ltf[i].Low <= ltf[anchorIdx].Low)
					anchorIdx = i;

			int n = SwingStrength, swingIdx = -1;
			for (int i = anchorIdx - n; i - n >= 0 && anchorIdx - i <= 300; i--)
			{
				bool swing = true;
				for (int k = 1; k <= n && swing; k++)
				{
					if (dir < 0)
						swing = ltf[i - k].Low > ltf[i].Low && ltf[i + k].Low >= ltf[i].Low;
					else
						swing = ltf[i - k].High < ltf[i].High && ltf[i + k].High <= ltf[i].High;
				}
				if (swing) { swingIdx = i; break; }
			}
			if (swingIdx < 0)
			{
				why = "no " + tf + " swing " + (dir < 0 ? "low" : "high") + " to the left of the sweep point";
				return false;
			}
			swingBar = ltf[swingIdx];
			level = dir < 0 ? swingBar.Low : swingBar.High;

			for (int j = anchorIdx + 1; j <= last; j++)
			{
				if (dir < 0 ? ltf[j].Close < level : ltf[j].Close > level)
				{
					mssBar = ltf[j];
					why = null;
					return true;
				}
			}
			why = string.Format(CultureInfo.InvariantCulture, "no {0} MSS inside the sweep candle (needed a {0} close {1} {2} after the sweep {3} at {4:HH:mm}, before {5:HH:mm})",
				tf, dir < 0 ? "below the swing low" : "above the swing high", P(level), dir < 0 ? "high" : "low", ltf[anchorIdx].EndUser, sweep.WindowEnd);
			return false;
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
		}

		protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
			MarketPosition marketPosition, string orderId, DateTime time)
		{
			if (execution == null || execution.Order == null) return;
			if (execution.Order.Name == TestSignal)
			{
				Note("TEST ORDER filled unexpectedly - closing it");
				ExitLong(1, quantity, "CRT test exit", TestSignal);
			}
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

		// Range box, sweep box, label, MSS line, and the range high / low / 50% and sweep high / low lines through the next candle.
		private void DrawSetup(CrtSetup s)
		{
			string id = TagPrefix + s.Id;
			HtfCandle range = s.Range, sweep = s.Sweep;
			DateTime end = sweep.LastBarTime.AddMinutes(candleMinutes);

			DrawRect(id + "_range", false, range.FirstBarTime, range.High, range.LastBarTime, range.Low, RangeBoxBrush, RangeBoxBrush, BoxOpacity);
			DrawRect(id + "_sweep", false, sweep.FirstBarTime, sweep.High, sweep.LastBarTime, sweep.Low, SweepBoxBrush, SweepBoxBrush, BoxOpacity);
			DrawText(id + "_label", false, (s.Direction > 0 ? "CRT BUY" : "CRT SELL") + " " + s.Id,
				sweep.FirstBarTime, s.Direction < 0 ? sweep.High : sweep.Low, s.Direction < 0 ? 12 : -12, SweepBoxBrush,
				new SimpleFont("Arial", 11), TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);

			DrawLine(id + "_rh", false, range.FirstBarTime, s.RangeHigh, end, s.RangeHigh, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(id + "_rl", false, range.FirstBarTime, s.RangeLow, end, s.RangeLow, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(id + "_rm", false, range.FirstBarTime, s.RangeMid, end, s.RangeMid, Brushes.Gray, DashStyleHelper.Dash, 1);
			DrawLine(id + "_sx", false, sweep.FirstBarTime, s.SweepExtreme, end, s.SweepExtreme, SweepBoxBrush, DashStyleHelper.Dash, 1);
			DrawText(id + "_sxt", false, "sweep " + (s.Direction < 0 ? "high " : "low ") + P(s.SweepExtreme), end, s.SweepExtreme,
				s.Direction < 0 ? 8 : -8, SweepBoxBrush, new SimpleFont("Arial", 9), TextAlignment.Right, Brushes.Transparent, Brushes.Transparent, 0);

			// MSS: from the broken swing to the candle that closed beyond it, with your text
			if (s.SwingBar != null && s.MssBar != null)
			{
				DrawLine(id + "_mss", false, s.SwingBar.FirstTime, s.MssLevel, s.MssBar.Time, s.MssLevel, MssBrush, DashStyleHelper.Solid, MssLineWidth);
				if (!string.IsNullOrWhiteSpace(MssText))
					DrawText(id + "_msst", false, MssText, s.SwingBar.FirstTime.AddTicks((s.MssBar.Time - s.SwingBar.FirstTime).Ticks / 2), s.MssLevel,
						s.Direction < 0 ? -(MssTextSize + 4) : MssTextSize + 4, MssBrush, new SimpleFont("Arial", MssTextSize),
						TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
			}
		}

		private void UpdateStatus()
		{
			string mode = string.Format("range candle {0}-{1} ({2}){3} | MSS {4}m inside the sweep candle | entries OFF - CRT setups are marked only",
				FormatClock(anchor), FormatClock(anchor.Add(TimeSpan.FromMinutes(candleMinutes))), TimeBoxTimeZone,
				OnlyTimeBoxCandle ? "" : " - every candle of this length", mssMinutes);
			DrawStatus(TagPrefix + "status", "CRT | " + mode + "\n" + (lastResult != null ? "Last CRT: " + lastResult : "Waiting for range candle + sweep")
				+ (chartWarning != null ? "\n" + chartWarning : ""));
		}

		// The time box in its own time zone and on the NinjaTrader clock.
		private string TimeBoxText()
		{
			DateTime r = DateTime.Today + anchor;
			Func<DateTime, string> clock = t => t.ToString("h:mm tt", CultureInfo.InvariantCulture);
			Func<DateTime, string> nt = t => clock(sameTz ? t : ConvertTz(t, userTz, ntTz));
			DateTime e = r.AddMinutes(candleMinutes), e2 = r.AddMinutes(2 * candleMinutes);
			string own = string.Format("Time box: range candle {0}-{1}, sweep candle {1}-{2} ({3}), MSS on {4}m candles inside the sweep candle",
				clock(r), clock(e), clock(e2), TimeBoxTimeZone, mssMinutes);
			string every = OnlyTimeBoxCandle ? "" : " - every candle of this length is checked";
			if (sameTz) return own + every;
			return own + " = range " + nt(r) + "-" + nt(e) + ", sweep " + nt(e) + "-" + nt(e2) + " on your NinjaTrader clock" + every;
		}

		#endregion

		#region Utilities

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

		// Start of the range-length window that contains userTime (grid anchored at the range start time).
		private DateTime WindowStartFor(DateTime userTime)
		{
			DateTime a = userTime.Date + anchor;
			if (userTime < a) a = a.AddDays(-1);
			int k = (int)Math.Floor((userTime - a).TotalMinutes / candleMinutes);
			return a.AddMinutes((double)k * candleMinutes);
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

		private void ValidateChart()
		{
			if (BarsArray[0].BarsPeriod.BarsPeriodType != BarsPeriodType.Minute)
				chartWarning = "Note: use a minute chart for the drawings.";
			if (chartWarning != null)
				Print("[CRT] " + chartWarning);
			Print("[CRT] Entries are OFF in this version - the strategy only finds and draws CRT setups.");
			Print("[CRT] " + TimeBoxText());
			if (candleMinutes < 3 * mssMinutes)
				Print("[CRT] Note: the sweep candle (" + candleMinutes + " min) holds fewer than 3 MSS candles (" + mssMinutes + " min) - an MSS inside it is hardly possible.");
			else if (candleMinutes % mssMinutes != 0)
				Print("[CRT] Note: the candle length (" + candleMinutes + " min) is not a multiple of the MSS timeframe (" + mssMinutes + " min); the last MSS candle of the sweep candle is not used.");
			if (Instrument != null)
			{
				string nm = Instrument.MasterInstrument.Name.ToUpperInvariant();
				if (!nm.Contains("XAU") && nm != "GC" && nm != "MGC")
					Print("[CRT] Note: this strategy is tuned for gold futures (GC / MGC); running on " + Instrument.MasterInstrument.Name + ".");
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
		[Display(Name = "Range candle start - hour (1-12)", Description = "Start of YOUR range candle. The sweep candle is the next candle of the same length.", Order = 2, GroupName = "1. CRT Range (Time Box)")]
		public int RangeStartHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Range candle start - minute", Order = 3, GroupName = "1. CRT Range (Time Box)")]
		public int RangeStartMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Range candle start - AM/PM", Order = 4, GroupName = "1. CRT Range (Time Box)")]
		public Crt4hAmPm RangeStartAmPm { get; set; }

		[NinjaScriptProperty]
		[Range(1, 12)]
		[Display(Name = "Range candle end - hour (1-12)", Description = "End of YOUR range candle (e.g. 2:00 AM -> 6:00 AM = a 4H candle). An end before the start crosses midnight.", Order = 5, GroupName = "1. CRT Range (Time Box)")]
		public int RangeEndHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Range candle end - minute", Order = 6, GroupName = "1. CRT Range (Time Box)")]
		public int RangeEndMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Range candle end - AM/PM", Order = 7, GroupName = "1. CRT Range (Time Box)")]
		public Crt4hAmPm RangeEndAmPm { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Only the time-box candle", Description = "True = only the candle that starts at your start time can be a range candle (once a day). False = every candle of this length (grid from your start time).", Order = 8, GroupName = "1. CRT Range (Time Box)")]
		public bool OnlyTimeBoxCandle { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Allowed direction", Description = "Both / LongOnly (low swept, buy setups) / ShortOnly (high swept, sell setups).", Order = 9, GroupName = "1. CRT Range (Time Box)")]
		public Crt4hDirection AllowedDirection { get; set; }

		[NinjaScriptProperty]
		[Range(1, 240)]
		[Display(Name = "MSS timeframe (minutes)", Description = "Candles the MSS is looked for on (default 15). The MSS must happen inside the sweep candle, or it is not a CRT.", Order = 1, GroupName = "2. CRT Confirmation (MSS)")]
		public int MssTimeframeMinutes { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Swing strength (bars each side)", Description = "1 = 3-candle swing. The MSS level is the first swing to the left of the sweep point.", Order = 2, GroupName = "2. CRT Confirmation (MSS)")]
		public int SwingStrength { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Flatten before weekend", Description = "Friday 4:45 PM New York: close any open position (safety; this version opens none). Turn off for markets that trade at the weekend.", Order = 1, GroupName = "4. Session")]
		public bool FlattenBeforeWeekend { get; set; }

		[Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
		public bool ShowDrawings { get; set; }

		[Display(Name = "Print log to Output window", Order = 2, GroupName = "5. Display")]
		public bool EnableLog { get; set; }

		[Display(Name = "Share drawings (CrtDrawings indicator)", Description = "Lets the CrtDrawings indicator show this strategy's drawings on other charts of the same instrument (5m, 15m, 4H ...).", Order = 3, GroupName = "5. Display")]
		public bool ShareDrawings { get; set; }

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

		[Display(Name = "MSS text", Description = "Text written on the MSS line. Leave empty for no text.", Order = 9, GroupName = "5. Display")]
		public string MssText { get; set; }

		[Range(6, 30)]
		[Display(Name = "MSS text size", Order = 10, GroupName = "5. Display")]
		public int MssTextSize { get; set; }

		[Display(Name = "Trace orders (debug)", Description = "Also print NinjaTrader's own order messages, e.g. why an order was ignored or rejected.", Order = 1, GroupName = "6. Diagnostics")]
		public bool TraceOrdersDebug { get; set; }

		[Display(Name = "Send test order when live", Description = "When the strategy goes live: a 1-contract BUY LIMIT 5% below the price, cancelled one minute later, to check that orders reach your broker. The result is printed in the Output window.", Order = 2, GroupName = "6. Diagnostics")]
		public bool SendTestOrder { get; set; }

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
