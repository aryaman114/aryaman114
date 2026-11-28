//
// CRT Strategy - Candle Range Theory for NinjaTrader 8, gold futures (MGC / GC)
//
// THIS VERSION FINDS AND MARKS CRT RANGES ONLY - IT DOES NOT PLACE TRADES (no entry rule yet).
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\  and press F5 in the NinjaScript
//          Editor. (If you installed CrtDrawings.cs before, delete it from the Indicators folder.)
// Chart:   any minute chart of MGC / GC. The strategy adds a 1 minute series itself and builds the range candles
//          and the 15m / 5m candles from it.
//
// Range candles ("Range mode"):
//   IctFutures4H (default) = every 4H candle of the CME day: 6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York.
//   Custom                 = your own candle: start and end time (hour, minute, AM/PM), once a day.
// The candle right after a range candle (same length) decides its status:
//   VALID CRT   = it takes ONE end of the range (high -> SELL, low -> BUY), closes back inside the range, AND
//                 before it closes an MSS happens: a 15m candle closes beyond the FIRST 3-candle swing to the
//                 left of the sweep point. If there is no 15m MSS, a 5m MSS counts as a backup.
//   INVALID CRT = anything else; the reason is written under the range.
// Drawn: every range candle (box + "Range" + its status underneath); for valid CRTs also the sweep candle,
// the MSS line, and the range high / low / 50% and sweep high / low lines through the next candle.
//
// Force close: every day at the force-close time (default 4:45 PM New York) any open position is closed.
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
	public enum Crt4hRangeMode { IctFutures4H, Custom }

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
		private LtfSeries mss2;           // backup MSS timeframe (5m), null when off

		private HtfCandle currentCandle;
		private HtfCandle prevCandle;
		private bool firstCandle = true;
		private int crtCounter;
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
				Description = @"CRT (Candle Range Theory) for MGC / GC: marks every range candle (ICT 4H candles of the CME day, or your own start / end time) and writes under it whether it is a VALID CRT (next candle sweeps one end, closes back inside, 15m MSS - 5m as backup - inside that candle) or an INVALID CRT. No trades in this version.";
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

				RangeMode = Crt4hRangeMode.IctFutures4H;
				TimeBoxTimeZone = Crt4hTimeZone.NewYork;
				RangeStartHour = 2;
				RangeStartMinute = 0;
				RangeStartAmPm = Crt4hAmPm.AM;
				RangeEndHour = 6;
				RangeEndMinute = 0;
				RangeEndAmPm = Crt4hAmPm.AM;
				AllowedDirection = Crt4hDirection.Both;

				MssTimeframeMinutes = 15;
				UseBackupMss = true;
				BackupMssTimeframeMinutes = 5;
				SwingStrength = 1;

				ForceClose = true;
				ForceCloseHour = 4;
				ForceCloseMinute = 45;
				ForceCloseAmPm = Crt4hAmPm.PM;
				FlattenBeforeWeekend = true;

				ShowDrawings = true;
				ShowInvalidRanges = true;
				EnableLog = true;
				RangeBoxBrush = Brushes.DodgerBlue;
				SweepBoxBrush = Brushes.Orange;
				BoxOpacity = 10;
				ValidBrush = Brushes.LimeGreen;
				InvalidBrush = Brushes.IndianRed;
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
				else
				{
					rangeTz = userTz;
					anchor = To24h(RangeStartHour, RangeStartMinute, RangeStartAmPm);
					candleMinutes = (int)Math.Round((To24h(RangeEndHour, RangeEndMinute, RangeEndAmPm) - anchor).TotalMinutes);
					if (candleMinutes <= 0) candleMinutes += 1440;      // e.g. 10:00 PM -> 2:00 AM
				}
				forceCloseTime = To24h(ForceCloseHour, ForceCloseMinute, ForceCloseAmPm);
				mss1 = new LtfSeries { Minutes = Math.Max(1, MssTimeframeMinutes) };
				mss2 = UseBackupMss && BackupMssTimeframeMinutes != MssTimeframeMinutes ? new LtfSeries { Minutes = Math.Max(1, BackupMssTimeframeMinutes) } : null;
				ValidateChart();
			}
			else if (State == State.Realtime)
			{
				if (testOrder != null) testOrder = GetRealtimeOrder(testOrder);
				Print(string.Format("[CRT] ===== LIVE on account {0}, {1} - ranges are marked only, no trades =====",
					Account != null ? Account.Name : "?", Instrument != null ? Instrument.FullName : "?"));
				Print("[CRT] " + RangesText());
				if (lastResult != null)
					Print("[CRT] Last range: " + lastResult);
			}
		}

		protected override void OnBarUpdate()
		{
			// everything runs on the 1-minute series; the chart series is only used for the drawings
			if (BarsInProgress == 1)
				ProcessMinuteBar();
		}

		#region 1-minute series: range candles, MSS candles, force close

		private void ProcessMinuteBar()
		{
			DateTime tLocal = Times[1][0];
			DateTime tRange = ToRange(tLocal);

			if (CurrentBars[1] == 0 && ShowDrawings)
				UpdateStatus();

			if (SendTestOrder && State == State.Realtime)
				RunTestOrder();

			// force close: every day at the force-close time; and before the weekend
			DateTime tUser = sameTz(userTz) ? tLocal : ConvertTz(tLocal, ntTz, userTz);
			if (ForceClose && tUser.TimeOfDay >= forceCloseTime && lastForceCloseDay != tUser.Date)
			{
				lastForceCloseDay = tUser.Date;
				if (Position.MarketPosition != MarketPosition.Flat)
				{
					Note("Force close " + FormatClock(forceCloseTime) + " (" + TimeBoxTimeZone + ") - closing the open position");
					if (Position.MarketPosition == MarketPosition.Long) ExitLong();
					else ExitShort();
				}
			}
			if (Position.MarketPosition == MarketPosition.Flat)
				weekendExitSent = false;
			else if (FlattenBeforeWeekend && IsWeekendCutoff(tLocal) && !weekendExitSent)
			{
				weekendExitSent = true;
				Note("Friday cut-off - flattening position before the weekend");
				if (Position.MarketPosition == MarketPosition.Long) ExitLong();
				else ExitShort();
			}

			// 15m / 5m candles first, so the last ones are complete when a range candle is judged
			FeedLtf(mss1, tLocal, tRange, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);
			if (mss2 != null)
				FeedLtf(mss2, tLocal, tRange, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);
			BuildHtfCandle(tLocal, tRange, Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);
		}

		// MSS-timeframe candles, lined up with the range start time (so they fit inside the range candles).
		private void FeedLtf(LtfSeries x, DateTime tLocal, DateTime tRange, double o, double h, double l, double c)
		{
			DateTime openR = tRange.AddMinutes(-1);
			DateTime a = openR.Date + anchor;
			if (openR < a) a = a.AddDays(-1);
			int k = (int)Math.Floor((openR - a).TotalMinutes / x.Minutes);
			DateTime start = a.AddMinutes((double)k * x.Minutes);

			if (x.Building != null && x.Building.StartUser != start)
				CloseLtf(x);   // never reached its end time (session gap)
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
				CloseLtf(x);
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

		// New range candle: box + "Range" + status "waiting for the next candle".
		private void MarkRange(HtfCandle r)
		{
			Note(string.Format("Range {0:MM-dd HH:mm}-{1:HH:mm} H {2} L {3} - waiting for the next candle ({1:HH:mm}-{4:HH:mm})",
				r.WindowStart, r.WindowEnd, P(r.High), P(r.Low), r.WindowEnd.AddMinutes(candleMinutes)));
			if (!ShowDrawings) return;
			string id = RangeTag(r);
			DrawRect(id + "_range", r.FirstBarTime, r.High, r.LastBarTime, r.Low, RangeBoxBrush, BoxOpacity);
			DrawText(id + "_name", "Range " + r.WindowStart.ToString("HH:mm", CultureInfo.InvariantCulture), r.FirstBarTime, r.High, 10, RangeBoxBrush, 9, TextAlignment.Left);
			DrawText(id + "_status", "waiting for the next candle", r.FirstBarTime, r.Low, -12, Brushes.Gray, 9, TextAlignment.Left);
			UpdateStatus();
		}

		// The candle after the range candle closed: VALID or INVALID CRT.
		private void JudgeRange(HtfCandle range, HtfCandle next)
		{
			string head = string.Format("Range {0:MM-dd HH:mm}-{1:HH:mm} H {2} L {3}, next candle H {4} L {5} C {6}",
				range.WindowStart, range.WindowEnd, P(range.High), P(range.Low), P(next.High), P(next.Low), P(next.Close));

			bool tookHigh = next.High > range.High;
			bool tookLow = next.Low < range.Low;
			bool closedInside = next.Close < range.High && next.Close > range.Low;

			if (!tookHigh && !tookLow)
			{
				Invalid(range, head, "next candle did not take the range high or low");
				return;
			}
			if (tookHigh && tookLow)
			{
				Invalid(range, head, "next candle took both the high and the low");
				return;
			}
			int dir = tookHigh ? -1 : 1;
			if (!closedInside)
			{
				Invalid(range, head, "next candle took the " + (dir < 0 ? "high" : "low") + " but closed outside the range");
				return;
			}
			if ((AllowedDirection == Crt4hDirection.LongOnly && dir < 0) || (AllowedDirection == Crt4hDirection.ShortOnly && dir > 0))
			{
				Invalid(range, head, (dir > 0 ? "buy" : "sell") + " setups are switched off (Allowed direction)");
				return;
			}

			// MSS inside the next candle: 15m first, 5m as the backup
			LtfBar swingBar, mssBar;
			double level;
			string why1, why2 = null;
			LtfSeries used = mss1;
			bool ok = FindMss(mss1, next, dir, out swingBar, out mssBar, out level, out why1);
			if (!ok && mss2 != null)
			{
				used = mss2;
				ok = FindMss(mss2, next, dir, out swingBar, out mssBar, out level, out why2);
			}
			if (!ok)
			{
				Invalid(range, head, "no MSS on " + mss1.Minutes + "m" + (mss2 != null ? " or " + mss2.Minutes + "m" : "") + " inside the next candle", why1 + (why2 != null ? "; " + why2 : ""));
				return;
			}

			string id = "CRT" + (++crtCounter);
			bool backup = used != mss1;
			string mssTxt = used.Minutes + "m MSS" + (backup ? " (backup)" : "");
			double mid = Instrument.MasterInstrument.RoundToTickSize((range.High + range.Low) / 2.0);
			double sweepExt = dir < 0 ? next.High : next.Low;
			double target = dir < 0 ? range.Low : range.High;
			string status = "VALID CRT - " + (dir > 0 ? "BUY" : "SELL") + " - " + mssTxt;

			lastResult = string.Format("{0:MM-dd HH:mm} {1} ({2}): sweep {3} {4}, 50% {5}, target {6}", range.WindowStart, status, id,
				dir < 0 ? "high" : "low", P(sweepExt), P(mid), P(target));
			Note(string.Format("{0} -> {1} ({2}): the next candle took the {3} and closed back inside; {4} {5:MM-dd HH:mm} - close {6} {7} the swing {8} {9}. 50% = {10}, sweep {3} = {11}, target (opposite end) = {12}. No entry rule set - nothing is traded.",
				head, status, id, dir < 0 ? "high" : "low", mssTxt, mssBar.EndUser, P(mssBar.Close), dir < 0 ? "below" : "above", dir < 0 ? "low" : "high", P(level),
				P(mid), P(sweepExt), P(target)));

			if (!ShowDrawings) return;
			string t = RangeTag(range);
			DateTime end = next.LastBarTime.AddMinutes(candleMinutes);
			DrawText(t + "_status", status, range.FirstBarTime, range.Low, -12, ValidBrush, 10, TextAlignment.Left);
			DrawRect(t + "_sweep", next.FirstBarTime, next.High, next.LastBarTime, next.Low, SweepBoxBrush, BoxOpacity);
			DrawText(t + "_label", (dir > 0 ? "CRT BUY " : "CRT SELL ") + id, next.FirstBarTime, sweepExt, dir < 0 ? 12 : -12, SweepBoxBrush, 11, TextAlignment.Left);
			DrawLine(t + "_rh", range.FirstBarTime, range.High, end, range.High, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(t + "_rl", range.FirstBarTime, range.Low, end, range.Low, RangeBoxBrush, DashStyleHelper.Solid, 1);
			DrawLine(t + "_rm", range.FirstBarTime, mid, end, mid, Brushes.Gray, DashStyleHelper.Dash, 1);
			DrawLine(t + "_sx", next.FirstBarTime, sweepExt, end, sweepExt, SweepBoxBrush, DashStyleHelper.Dash, 1);
			DrawText(t + "_sxt", "sweep " + (dir < 0 ? "high " : "low ") + P(sweepExt), end, sweepExt, dir < 0 ? 8 : -8, SweepBoxBrush, 9, TextAlignment.Right);
			DrawLine(t + "_mss", swingBar.FirstTime, level, mssBar.Time, level, MssBrush, DashStyleHelper.Solid, MssLineWidth);
			if (!string.IsNullOrWhiteSpace(MssText))
				DrawText(t + "_msst", MssText + " " + used.Minutes + "m", swingBar.FirstTime.AddTicks((mssBar.Time - swingBar.FirstTime).Ticks / 2), level,
					dir < 0 ? -(MssTextSize + 4) : MssTextSize + 4, MssBrush, MssTextSize, TextAlignment.Center);
			UpdateStatus();
		}

		private void Invalid(HtfCandle range, string head, string reason, string detail = null)
		{
			lastResult = string.Format("{0:MM-dd HH:mm} INVALID CRT - {1}", range.WindowStart, reason);
			Note(head + " -> INVALID CRT: " + reason + (detail != null ? " (" + detail + ")" : ""));
			if (!ShowDrawings) return;
			string t = RangeTag(range);
			if (ShowInvalidRanges)
				DrawText(t + "_status", "INVALID CRT - " + reason, range.FirstBarTime, range.Low, -12, InvalidBrush, 9, TextAlignment.Left);
			else
			{
				RemoveDrawObject(t + "_range");
				RemoveDrawObject(t + "_name");
				RemoveDrawObject(t + "_status");
			}
			UpdateStatus();
		}

		// Sweep point = the MSS-timeframe candle of the next candle with its high (sell) / low (buy); ties keep the latest.
		// MSS level   = the FIRST swing low (sell) / swing high (buy) to the LEFT of the sweep point
		//               (swing strength 1 = 3-candle swing: the middle candle's low below both neighbours).
		// MSS         = a candle after the sweep point, still inside the next candle, closing beyond that level.
		private bool FindMss(LtfSeries x, HtfCandle next, int dir, out LtfBar swingBar, out LtfBar mssBar, out double level, out string why)
		{
			swingBar = null;
			mssBar = null;
			level = 0;
			string tf = x.Minutes + "m";
			List<LtfBar> b = x.Bars;

			int first = -1, last = -1;
			for (int i = b.Count - 1; i >= 0; i--)
			{
				if (b[i].StartUser < next.WindowStart) break;
				if (b[i].EndUser <= next.WindowEnd)
				{
					if (last < 0) last = i;
					first = i;
				}
			}
			if (first < 0)
			{
				why = "no " + tf + " candles inside the next candle";
				return false;
			}

			int sweepIdx = first;
			for (int i = first; i <= last; i++)
				if (dir < 0 ? b[i].High >= b[sweepIdx].High : b[i].Low <= b[sweepIdx].Low)
					sweepIdx = i;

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
				return false;
			}
			swingBar = b[swingIdx];
			level = dir < 0 ? swingBar.Low : swingBar.High;

			for (int j = sweepIdx + 1; j <= last; j++)
			{
				if (dir < 0 ? b[j].Close < level : b[j].Close > level)
				{
					mssBar = b[j];
					why = null;
					return true;
				}
			}
			why = string.Format(CultureInfo.InvariantCulture, "{0}: no close {1} {2} between the sweep at {3:HH:mm} and {4:HH:mm}",
				tf, dir < 0 ? "below the swing low" : "above the swing high", P(level), b[sweepIdx].EndUser, next.WindowEnd);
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

		private void UpdateStatus()
		{
			string mss = "MSS " + mss1.Minutes + "m" + (mss2 != null ? " (backup " + mss2.Minutes + "m)" : "");
			Draw.TextFixed(this, TagPrefix + "status", "CRT | " + RangesShort() + " | " + mss + " | entries OFF - ranges are marked only\n"
				+ (lastResult != null ? "Last: " + lastResult : "Waiting for the first range candle") + (chartWarning != null ? "\n" + chartWarning : ""), TextPosition.TopLeft);
		}

		private string RangesShort()
		{
			if (everyCandle) return "ICT 4H ranges (MGC/GC): 6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York";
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
			string txt = string.Format("Range candle {0}-{1}, next candle {1}-{2} ({3})", clock(r), clock(e), clock(e2), TimeBoxTimeZone);
			if (sameTz(rangeTz)) return txt;
			return txt + " = range " + nt(r) + "-" + nt(e) + ", next " + nt(e) + "-" + nt(e2) + " on your NinjaTrader clock";
		}

		#endregion

		#region Utilities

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
			Print("[CRT] Entries are OFF in this version - the strategy only marks CRT ranges (VALID / INVALID).");
			Print("[CRT] " + RangesText());
			Print("[CRT] MSS: " + mss1.Minutes + "m" + (mss2 != null ? ", backup " + mss2.Minutes + "m" : "") + " inside the next candle. Force close: "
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
		[Display(Name = "Range mode", Description = "IctFutures4H = every 4H candle of the CME day (6 PM, 10 PM, 2 AM, 6 AM, 10 AM, 2 PM New York) is a range. Custom = your own candle (start / end time below), once a day.", Order = 1, GroupName = "1. CRT Range")]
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
		[Display(Name = "Use backup MSS timeframe", Description = "If there is no MSS on the MSS timeframe, an MSS on the backup timeframe (default 5m) still makes the CRT valid.", Order = 2, GroupName = "2. CRT Confirmation (MSS)")]
		public bool UseBackupMss { get; set; }

		[NinjaScriptProperty]
		[Range(1, 240)]
		[Display(Name = "Backup MSS timeframe (minutes)", Order = 3, GroupName = "2. CRT Confirmation (MSS)")]
		public int BackupMssTimeframeMinutes { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Swing strength (bars each side)", Description = "1 = 3-candle swing. The MSS level is the first swing to the left of the sweep point.", Order = 4, GroupName = "2. CRT Confirmation (MSS)")]
		public int SwingStrength { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Force close", Description = "Every day at the force-close time any open position is closed.", Order = 1, GroupName = "3. Force Close / Session")]
		public bool ForceClose { get; set; }

		[NinjaScriptProperty]
		[Range(1, 12)]
		[Display(Name = "Force close - hour (1-12)", Description = "Default 4:45 PM (time zone setting, New York by default) - before the CME daily close at 5 PM New York.", Order = 2, GroupName = "3. Force Close / Session")]
		public int ForceCloseHour { get; set; }

		[NinjaScriptProperty]
		[Range(0, 59)]
		[Display(Name = "Force close - minute", Order = 3, GroupName = "3. Force Close / Session")]
		public int ForceCloseMinute { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Force close - AM/PM", Order = 4, GroupName = "3. Force Close / Session")]
		public Crt4hAmPm ForceCloseAmPm { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Flatten before weekend", Description = "Friday 4:45 PM New York: close any open position.", Order = 5, GroupName = "3. Force Close / Session")]
		public bool FlattenBeforeWeekend { get; set; }

		[Display(Name = "Show drawings", Order = 1, GroupName = "4. Display")]
		public bool ShowDrawings { get; set; }

		[Display(Name = "Show invalid ranges", Description = "Keep INVALID ranges on the chart (with their reason). Off = only valid CRTs stay.", Order = 2, GroupName = "4. Display")]
		public bool ShowInvalidRanges { get; set; }

		[Display(Name = "Print log to Output window", Order = 3, GroupName = "4. Display")]
		public bool EnableLog { get; set; }

		[XmlIgnore]
		[Display(Name = "CRT range box colour", Order = 4, GroupName = "4. Display")]
		public Brush RangeBoxBrush { get; set; }

		[Browsable(false)]
		public string RangeBoxBrushSerializable
		{
			get { return Serialize.BrushToString(RangeBoxBrush); }
			set { RangeBoxBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Sweep candle box colour", Order = 5, GroupName = "4. Display")]
		public Brush SweepBoxBrush { get; set; }

		[Browsable(false)]
		public string SweepBoxBrushSerializable
		{
			get { return Serialize.BrushToString(SweepBoxBrush); }
			set { SweepBoxBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Box fill opacity (%)", Description = "0 = outline only, 100 = solid.", Order = 6, GroupName = "4. Display")]
		public int BoxOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "MSS line colour", Order = 7, GroupName = "4. Display")]
		public Brush MssBrush { get; set; }

		[Browsable(false)]
		public string MssBrushSerializable
		{
			get { return Serialize.BrushToString(MssBrush); }
			set { MssBrush = Serialize.StringToBrush(value); }
		}

		[Range(1, 10)]
		[Display(Name = "MSS line width", Order = 8, GroupName = "4. Display")]
		public int MssLineWidth { get; set; }

		[Display(Name = "MSS text", Description = "Text written on the MSS line (the timeframe is added, e.g. MSS 15m). Leave empty for no text.", Order = 9, GroupName = "4. Display")]
		public string MssText { get; set; }

		[Range(6, 30)]
		[Display(Name = "MSS text size", Order = 10, GroupName = "4. Display")]
		public int MssTextSize { get; set; }

		[XmlIgnore]
		[Display(Name = "VALID CRT text colour", Order = 11, GroupName = "4. Display")]
		public Brush ValidBrush { get; set; }

		[Browsable(false)]
		public string ValidBrushSerializable
		{
			get { return Serialize.BrushToString(ValidBrush); }
			set { ValidBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "INVALID CRT text colour", Order = 12, GroupName = "4. Display")]
		public Brush InvalidBrush { get; set; }

		[Browsable(false)]
		public string InvalidBrushSerializable
		{
			get { return Serialize.BrushToString(InvalidBrush); }
			set { InvalidBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Trace orders (debug)", Description = "Also print NinjaTrader's own order messages, e.g. why an order was ignored or rejected.", Order = 1, GroupName = "5. Diagnostics")]
		public bool TraceOrdersDebug { get; set; }

		[Display(Name = "Send test order when live", Description = "When the strategy goes live: a 1-contract BUY LIMIT 5% below the price, cancelled one minute later, to check that orders reach your broker. The result is printed in the Output window.", Order = 2, GroupName = "5. Diagnostics")]
		public bool SendTestOrder { get; set; }

		#endregion
	}
}
