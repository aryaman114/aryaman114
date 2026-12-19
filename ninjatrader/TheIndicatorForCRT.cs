// This source code is subject to the terms of the Mozilla Public License 2.0 at https://mozilla.org/MPL/2.0/
//
// NinjaTrader 8 port of "The Indicator for CRT (1/2)" (c) TorioTrades,
// originally written in Pine Script v5 for TradingView.
//
// What it draws (same feature set as the active parts of the original script):
//   * Higher-timeframe Fair Value Gaps (1H, 4H, D, W) that extend to the right, change colour
//     when price trades into them and are removed once price trades through them.
//   * Session highlighting (London, New York, Extra) from the top to the bottom of the chart.
//   * Daily Open vertical lines, TrueDay (midnight) Open price line, Day-of-week labels, notes.
//   * CBDR (16:00-20:00) and ASIA (20:00-00:00) ranges with standard deviation projections.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Indicators\
//          then open the NinjaScript Editor in NinjaTrader and press F5 to compile.

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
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
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

public enum CRTTimeZoneMode
{
	FixedUtcOffset,
	NewYork,
	Chicago,
	London,
	Utc
}

public enum CRTTextSize
{
	Auto,
	Tiny,
	Small,
	Normal,
	Large,
	Huge
}

public enum CRTVerticalLocation
{
	Top,
	Bottom
}

public enum CRTPosition
{
	TopLeft,
	TopCenter,
	TopRight,
	MiddleLeft,
	MiddleRight,
	BottomLeft,
	BottomCenter,
	BottomRight
}

public enum CRTColorTheme
{
	Auto,
	Light,
	Dark
}

public enum CRTSdDirection
{
	Both,
	UpsideOnly,
	DownsideOnly
}

//This namespace holds Indicators in this folder and is required. Do not change it.
namespace NinjaTrader.NinjaScript.Indicators
{
	public class TheIndicatorForCRT : Indicator
	{
		#region Internal model

		private class HtfCandle
		{
			public long		Key;
			public DateTime	Open;
			public double	High;
			public double	Low;
			public bool		Partial;
		}

		private class HtfTracker
		{
			public string			Label;
			public int				Kind;		// 0 = 1H, 1 = 4H, 2 = D, 3 = W
			public double			Minutes;
			public bool				Allowed;	// the chart period is not higher than this timeframe
			public bool				Enabled;	// user switched this timeframe on
			public HtfCandle		Current;
			public List<HtfCandle>	Closed = new List<HtfCandle>();
		}

		private class FvgZone
		{
			public int		Tf;
			public int		Dir;		// 1 = bullish, -1 = bearish
			public DateTime	Left;
			public double	Top;
			public double	Bottom;
			public bool		Tested;
		}

		private class TimeBand
		{
			public int		Kind;
			public DateTime	Start;
			public DateTime	End;
		}

		private class SdRange
		{
			public int		Kind;		// 0 = CBDR, 1 = ASIA
			public DateTime	Start;
			public DateTime	End;
			public double	Hi;
			public double	Lo;
		}

		private class BarText
		{
			public int		BarIndex;
			public DateTime	Time;
			public string	Text;
		}

		private class PriceLine
		{
			public DateTime	Start;
			public double	Price;
		}

		private class SessionWindow
		{
			public bool	Valid;
			public int	StartMinute;
			public int	EndMinute;
		}

		#endregion

		#region Constants (values the original script hard-codes)

		private const int		HideAboveMinutes		= 60;			// "inputMaxInterval": sessions/labels only on intraday charts <= 60 min
		private const int		TrueDayTerminusMinutes	= 60;			// "Terminus @ Current Time +1hr"
		private const string	CbdrSessionText			= "1600-2000";
		private const string	AsiaSessionText			= "2000-0000";
		private const string	CbdrBoxText				= "SD CBDR";
		private const string	AsiaBoxText				= "SD ASIA";
		private const double	CbdrFridayHours			= 52;			// CBDR on Friday is projected over the weekend
		private const double	WeekCutoffHours			= 4.5;			// "current week" starts 4.5h before Monday 00:00
		private const int		MaxStoredObjects		= 500;

		private const string	GroupSettings			= "01. Settings";
		private const string	GroupFvg				= "02. FVG settings";
		private const string	GroupFvgTf				= "03. FVG timeframes";
		private const string	GroupFvgColors			= "04. FVG colors";
		private const string	GroupLabels				= "05. Label settings";
		private const string	GroupSessions			= "06. Session highlights";
		private const string	GroupSd					= "07. Standard deviation";

		#endregion

		#region State

		private readonly object	sync = new object();

		private TimeZoneInfo	platformTimeZone;
		private TimeZoneInfo	sessionTimeZone;
		private SessionIterator	sessionIterator;
		private bool			hasTradingSession;
		private DateTime		tradingSessionBegin;
		private DateTime		tradingDay;

		private bool			sessionChart;		// Pine "DOM": intraday chart with a period <= 60 minutes
		private bool			calendarBars;		// day / week / month / year bars
		private double			periodSeconds;		// > 0 for minute and second bars
		private double			primaryMinutes;		// chart period in minutes (0 for tick based bars)

		private SessionWindow[]	highlightWindows;
		private SessionWindow	cbdrWindow;
		private SessionWindow	asiaWindow;

		private HtfTracker[]	trackers;
		private List<FvgZone>	bullZones;
		private List<FvgZone>	bearZones;
		private List<TimeBand>	sessionBands;
		private List<DateTime>	dailyOpenLines;
		private List<SdRange>	sdRanges;
		private List<BarText>	dayLabels;
		private PriceLine		trueDayOpen;

		private SdRange			activeCbdr;
		private SdRange			activeAsia;
		private bool			prevInCbdr;
		private bool			prevInAsia;
		private bool			curInCbdr;
		private bool			curInAsia;

		private bool			darkMode;		// resolved on every render from the colour theme / chart background

		// On a dark background these original defaults are drawn in a light counterpart instead.
		private static readonly Brush DarkInkBrush		= MakeBrush(209, 212, 220);	// #2A2E39 -> #D1D4DC
		private static readonly Brush DarkMaroonBrush	= MakeBrush(233, 30, 99);	// #880E4F -> #E91E63

		private DateTime		lastSessionDate;
		private DateTime		lastDayLabelDate;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "The Indicator for CRT (1/2) by TorioTrades, ported from Pine Script: HTF fair value gaps, session highlights, daily/TrueDay opens, day-of-week labels and CBDR/ASIA standard deviations.";
				Name						= "The Indicator for CRT (1 of 2)";
				Calculate					= Calculate.OnPriceChange;
				IsOverlay					= true;
				DisplayInDataBox			= false;
				DrawOnPricePanel			= true;
				PaintPriceMarkers			= false;
				ScaleJustification			= NinjaTrader.Gui.Chart.ScaleJustification.Right;
				IsSuspendedWhileInactive	= true;

				// 01. Settings
				ShowTodaySessionsOnly		= true;
				ShowCurrentWeekOnly			= true;
				ShowSessionHighlighting		= true;
				TimeZoneMode				= CRTTimeZoneMode.FixedUtcOffset;
				UtcOffsetHours				= -5;
				ColorTheme					= CRTColorTheme.Auto;

				// 02. FVG settings
				ChangeColorOnTouch			= true;
				ShowFvgLabel				= false;
				FvgLabelBrush				= MakeBrush(120, 123, 134);
				FvgLabelSize				= CRTTextSize.Tiny;
				MaxFvg						= 5;
				ExtendRightBars				= 2;

				// 03. FVG timeframes
				Show1H						= true;
				Show4H						= true;
				ShowDaily					= true;
				ShowWeekly					= true;

				// 04. FVG colors
				TestedBullBrush				= MakeBrush(0, 230, 118);
				TestedBearBrush				= MakeBrush(136, 14, 79);
				TestedOpacity				= 20;
				Bull1HBrush					= MakeBrush(76, 175, 80);
				Bear1HBrush					= MakeBrush(255, 82, 82);
				Bull4HBrush					= MakeBrush(76, 175, 80);
				Bear4HBrush					= MakeBrush(255, 82, 82);
				BullDBrush					= MakeBrush(76, 175, 80);
				BearDBrush					= MakeBrush(255, 82, 82);
				BullWBrush					= MakeBrush(76, 175, 80);
				BearWBrush					= MakeBrush(255, 82, 82);
				ZoneOpacity					= 10;

				// 05. Label settings
				ShowDailyOpen				= true;
				DailyOpenHour				= 17;
				DailyOpenStroke				= new Stroke(MakeBrush(42, 46, 57), DashStyleHelper.Dot, 1);
				ShowDayOfWeek				= true;
				DayOfWeekBrush				= MakeBrush(42, 46, 57);
				DayOfWeekHour				= 5;
				DayOfWeekLocation			= CRTVerticalLocation.Bottom;
				ShowTrueDayOpen				= false;
				TrueDayOpenStroke			= new Stroke(MakeBrush(42, 46, 57), DashStyleHelper.Dash, 1);
				ShowNotes					= true;
				NotesText					= "@TorioTrades - (x.com/TorioTrades)";
				NotesBrush					= MakeBrush(42, 46, 57);
				NotesPosition				= CRTPosition.TopCenter;

				// 06. Session highlights
				ShowLondon					= true;
				LondonSession				= "0200-0500";
				LondonBrush					= MakeBrush(42, 46, 57);
				ShowNewYork					= true;
				NewYorkSession				= "0700-1000";
				NewYorkBrush				= MakeBrush(42, 46, 57);
				ShowExtra					= false;
				ExtraSession				= "1000-1200";
				ExtraBrush					= MakeBrush(42, 46, 57);
				SessionOpacity				= 5;

				// 07. Standard deviation
				ShowCbdr					= false;
				CbdrBoxBrush				= MakeBrush(120, 123, 134);
				CbdrShowText				= false;
				CbdrTextBrush				= MakeBrush(120, 123, 134);
				CbdrShowSd					= true;
				ShowAsia					= true;
				AsiaBoxBrush				= MakeBrush(120, 123, 134);
				AsiaShowText				= false;
				AsiaTextBrush				= MakeBrush(120, 123, 134);
				AsiaShowSd					= true;
				SdBoxOpacity				= 0;
				ShowSdLines					= true;
				SdLineStroke				= new Stroke(MakeBrush(42, 46, 57), DashStyleHelper.Solid, 1);
				SdCount						= 2;
				SdDirection					= CRTSdDirection.Both;
			}
			else if (State == State.DataLoaded)
			{
				lock (sync)
				{
					platformTimeZone	= Core.Globals.GeneralOptions.TimeZoneInfo ?? TimeZoneInfo.Local;
					sessionTimeZone		= BuildSessionTimeZone();
					sessionIterator		= new SessionIterator(Bars);
					hasTradingSession	= false;

					ReadChartPeriod();

					highlightWindows	= new SessionWindow[] { ParseSession(LondonSession), ParseSession(NewYorkSession), ParseSession(ExtraSession) };
					cbdrWindow			= ParseSession(CbdrSessionText);
					asiaWindow			= ParseSession(AsiaSessionText);

					trackers = new HtfTracker[]
					{
						NewTracker("1H", 0, 60, Show1H),
						NewTracker("4H", 1, 240, Show4H),
						NewTracker("D", 2, 1440, ShowDaily),
						NewTracker("W", 3, 10080, ShowWeekly)
					};

					bullZones			= new List<FvgZone>();
					bearZones			= new List<FvgZone>();
					sessionBands		= new List<TimeBand>();
					dailyOpenLines		= new List<DateTime>();
					sdRanges			= new List<SdRange>();
					dayLabels			= new List<BarText>();
					trueDayOpen			= null;
					activeCbdr			= null;
					activeAsia			= null;
					prevInCbdr			= false;
					prevInAsia			= false;
					lastSessionDate		= DateTime.MinValue;
					lastDayLabelDate	= DateTime.MinValue;
				}
			}
		}

		protected override void OnBarUpdate()
		{
			lock (sync)
			{
				if (trackers == null)
					return;

				// Events that belong to the start of a bar run once per bar (historical and real-time),
				// running updates (session highs/lows, FVG mitigation) run on every price change.
				if (IsFirstTickOfBar)
					ProcessBarOpen();

				ProcessBarTick();
			}
		}

		#region Bar processing

		private void ProcessBarOpen()
		{
			DateTime open0	= BarOpenTime(0);
			DateTime s0		= PlatformToSession(open0);

			// Exchange trading session: used to align the 1H / 4H / D / W candles like the platform does.
			if (!calendarBars && (CurrentBar == 0 || Bars.IsFirstBarOfSession || !hasTradingSession))
			{
				try
				{
					sessionIterator.GetNextSession(Time[0], true);
					tradingSessionBegin	= sessionIterator.ActualSessionBegin;
					tradingDay			= sessionIterator.ActualTradingDayExchange.Date;
					hasTradingSession	= true;
				}
				catch (Exception)
				{
					hasTradingSession	= false;
				}
			}

			// Higher-timeframe candles and fair value gaps
			for (int i = 0; i < trackers.Length; i++)
				RollHtfCandle(trackers[i], open0);

			// New day in the session time zone
			DateTime d0		= s0.Date;
			bool newDay		= false;
			if (d0 != lastSessionDate)
			{
				newDay			= lastSessionDate != DateTime.MinValue;
				lastSessionDate	= d0;
				if (newDay)
					OnNewSessionDay(d0, s0);
			}

			// Day of week labels
			if (ShowDayOfWeek && sessionChart && s0.Hour == DayOfWeekHour && d0 != lastDayLabelDate
				&& s0.DayOfWeek >= DayOfWeek.Monday && s0.DayOfWeek <= DayOfWeek.Friday)
			{
				lastDayLabelDate = d0;
				dayLabels.Add(new BarText { BarIndex = CurrentBar, Time = open0, Text = DayText(s0.DayOfWeek) });
				TrimList(dayLabels);
			}

			// TrueDay (midnight) open price
			if (ShowTrueDayOpen && sessionChart && newDay && s0.TimeOfDay.TotalMinutes < Math.Max(1.0, primaryMinutes))
				trueDayOpen = new PriceLine { Start = open0, Price = Open[0] };

			// CBDR / ASIA session starts
			curInCbdr = InWindow(cbdrWindow, s0);
			curInAsia = InWindow(asiaWindow, s0);

			if (CurrentBar > 0 && sessionChart && curInCbdr && !prevInCbdr)
				activeCbdr = BeginSdRange(0, cbdrWindow, s0, ShowCbdr);
			if (CurrentBar > 0 && sessionChart && curInAsia && !prevInAsia)
				activeAsia = BeginSdRange(1, asiaWindow, s0, ShowAsia);

			prevInCbdr = curInCbdr;
			prevInAsia = curInAsia;
		}

		private void ProcessBarTick()
		{
			double hi = High[0];
			double lo = Low[0];

			// CBDR / ASIA high and low while the session is running
			if (curInCbdr && activeCbdr != null)
			{
				activeCbdr.Hi = Math.Max(activeCbdr.Hi, hi);
				activeCbdr.Lo = Math.Min(activeCbdr.Lo, lo);
			}
			if (curInAsia && activeAsia != null)
			{
				activeAsia.Hi = Math.Max(activeAsia.Hi, hi);
				activeAsia.Lo = Math.Min(activeAsia.Lo, lo);
			}

			// FVG mitigation: tested when price trades into the gap, removed when price trades through it
			for (int i = bullZones.Count - 1; i >= 0; i--)
			{
				FvgZone z = bullZones[i];
				if (lo < z.Bottom)
					bullZones.RemoveAt(i);
				else if (lo < z.Top)
					z.Tested = true;
			}
			for (int i = bearZones.Count - 1; i >= 0; i--)
			{
				FvgZone z = bearZones[i];
				if (hi > z.Top)
					bearZones.RemoveAt(i);
				else if (hi > z.Bottom)
					z.Tested = true;
			}
		}

		private void OnNewSessionDay(DateTime d0, DateTime s0)
		{
			if (ShowCurrentWeekOnly)
				PruneBefore(WeekCutoff(s0));

			if (d0.DayOfWeek == DayOfWeek.Sunday || !sessionChart)
				return;

			// Session highlights
			for (int i = 0; i < highlightWindows.Length; i++)
			{
				SessionWindow w = highlightWindows[i];
				if (!SessionEnabled(i) || !w.Valid)
					continue;

				int kind = i;
				if (ShowTodaySessionsOnly)
					sessionBands.RemoveAll(b => b.Kind == kind);

				if (ShowSessionHighlighting)
				{
					DateTime startS	= d0.AddMinutes(w.StartMinute);
					DateTime endS	= d0.AddMinutes(w.EndMinute);
					if (endS <= startS)
						endS = endS.AddDays(1);
					sessionBands.Add(new TimeBand { Kind = kind, Start = SessionToPlatform(startS), End = SessionToPlatform(endS) });
					TrimList(sessionBands);
				}
			}

			// Daily open vertical line
			if (ShowDailyOpen)
			{
				dailyOpenLines.Add(SessionToPlatform(d0.AddHours(DailyOpenHour)));
				TrimList(dailyOpenLines);
			}
		}

		private SdRange BeginSdRange(int kind, SessionWindow w, DateTime s0, bool show)
		{
			if (ShowTodaySessionsOnly)
				sdRanges.RemoveAll(r => r.Kind == kind);

			if (!show)
				return null;

			DateTime sessionDate	= SessionStartDate(w, s0);
			DateTime startS			= sessionDate.AddMinutes(w.StartMinute);
			DateTime endS			= sessionDate.AddMinutes(w.EndMinute);
			if (endS <= startS)
				endS = endS.AddDays(1);
			if (kind == 0 && s0.DayOfWeek == DayOfWeek.Friday)
				endS = startS.AddHours(CbdrFridayHours);

			SdRange range = new SdRange { Kind = kind, Start = SessionToPlatform(startS), End = SessionToPlatform(endS), Hi = High[0], Lo = Low[0] };
			sdRanges.Add(range);
			TrimList(sdRanges);
			return range;
		}

		private void PruneBefore(DateTime cutoff)
		{
			sessionBands.RemoveAll(b => b.Start < cutoff);
			dailyOpenLines.RemoveAll(t => t < cutoff);
			sdRanges.RemoveAll(r => r.End < cutoff);
			dayLabels.RemoveAll(l => l.Time < cutoff);
		}

		// Start of the "current week" as the original Cleanup() computes it: Monday 00:00 minus 4.5 hours.
		private DateTime WeekCutoff(DateTime sessionNow)
		{
			int dayIndex = ((int)sessionNow.DayOfWeek + 6) % 7;	// Monday = 0 ... Sunday = 6
			return SessionToPlatform(sessionNow.Date.AddDays(-dayIndex).AddHours(-WeekCutoffHours));
		}

		#endregion

		#region Higher timeframe candles / FVG

		private HtfTracker NewTracker(string label, int kind, double minutes, bool enabled)
		{
			HtfTracker t	= new HtfTracker();
			t.Label			= label;
			t.Kind			= kind;
			t.Minutes		= minutes;
			t.Enabled		= enabled;
			t.Allowed		= primaryMinutes <= minutes && (kind >= 2 || !calendarBars);
			return t;
		}

		private void RollHtfCandle(HtfTracker t, DateTime open0)
		{
			if (!t.Allowed || !t.Enabled)
				return;

			// The previous chart bar is complete now: add it to the candle it belongs to.
			if (t.Current != null && CurrentBar >= 1)
			{
				t.Current.High	= Math.Max(t.Current.High, High[1]);
				t.Current.Low	= Math.Min(t.Current.Low, Low[1]);
			}

			long key = HtfKey(t, open0);

			if (t.Current == null)
			{
				// The first candle is usually only partly loaded, so it never forms a gap.
				t.Current = NewCandle(key, open0, true);
				return;
			}

			if (key != t.Current.Key)
			{
				CloseCandle(t);
				t.Current = NewCandle(key, open0, false);
			}
		}

		private static HtfCandle NewCandle(long key, DateTime open, bool partial)
		{
			HtfCandle c	= new HtfCandle();
			c.Key		= key;
			c.Open		= open;
			c.High		= double.MinValue;
			c.Low		= double.MaxValue;
			c.Partial	= partial;
			return c;
		}

		private void CloseCandle(HtfTracker t)
		{
			t.Closed.Add(t.Current);
			if (t.Closed.Count > 3)
				t.Closed.RemoveAt(0);
			if (t.Closed.Count < 3)
				return;

			HtfCandle c1 = t.Closed[0];
			HtfCandle c3 = t.Closed[2];
			if (c1.Partial)
				return;

			// Same 3-candle test as find_box(): bearish when candle 1 low >= candle 3 high,
			// bullish when candle 3 low >= candle 1 high.
			int dir = c1.Low >= c3.High ? -1 : (c3.Low >= c1.High ? 1 : 0);
			if (dir == 0)
				return;

			FvgZone z	= new FvgZone();
			z.Tf		= t.Kind;
			z.Dir		= dir;
			z.Left		= c1.Open;
			z.Top		= dir > 0 ? c3.Low : c1.Low;
			z.Bottom	= dir > 0 ? c1.High : c3.High;

			List<FvgZone> list = dir > 0 ? bullZones : bearZones;
			list.Add(z);
			while (list.Count > Math.Max(1, MaxFvg))
				list.RemoveAt(0);
		}

		private long HtfKey(HtfTracker t, DateTime open0)
		{
			if (t.Kind <= 1)
			{
				if (hasTradingSession)
				{
					double index = Math.Floor((open0 - tradingSessionBegin).TotalMinutes / t.Minutes);
					return tradingSessionBegin.Ticks + (long)index;
				}
				return (long)Math.Floor(open0.Ticks / (double)TimeSpan.TicksPerMinute / t.Minutes);
			}

			DateTime day = hasTradingSession && !calendarBars ? tradingDay : Time[0].Date;
			if (t.Kind == 2)
				return day.Ticks;
			return day.AddDays(-(((int)day.DayOfWeek + 6) % 7)).Ticks;
		}

		#endregion

		#region Time helpers

		private void ReadChartPeriod()
		{
			BarsPeriodType type	= BarsPeriod.BarsPeriodType;
			int value			= BarsPeriod.Value;
			if (type == BarsPeriodType.HeikenAshi)
			{
				type	= BarsPeriod.BaseBarsPeriodType;
				value	= BarsPeriod.BaseBarsPeriodValue;
			}

			calendarBars	= type == BarsPeriodType.Day || type == BarsPeriodType.Week || type == BarsPeriodType.Month || type == BarsPeriodType.Year;
			periodSeconds	= type == BarsPeriodType.Minute ? value * 60.0 : (type == BarsPeriodType.Second ? value : 0);

			switch (type)
			{
				case BarsPeriodType.Minute:	primaryMinutes = value;				break;
				case BarsPeriodType.Second:	primaryMinutes = value / 60.0;		break;
				case BarsPeriodType.Day:	primaryMinutes = 1440.0 * value;	break;
				case BarsPeriodType.Week:	primaryMinutes = 10080.0 * value;	break;
				case BarsPeriodType.Month:	primaryMinutes = 43200.0 * value;	break;
				case BarsPeriodType.Year:	primaryMinutes = 525600.0 * value;	break;
				default:					primaryMinutes = 0;					break;
			}

			sessionChart = !calendarBars && !(type == BarsPeriodType.Minute && value > HideAboveMinutes);
		}

		// NinjaTrader stamps bars with their close time; Pine uses the open time.
		private DateTime BarOpenTime(int barsAgo)
		{
			bool hasPrev = CurrentBar - barsAgo >= 1;
			return OpenFromClose(Time[barsAgo], hasPrev ? Time[barsAgo + 1] : DateTime.MinValue, hasPrev);
		}

		private DateTime OpenFromClose(DateTime close, DateTime prevClose, bool hasPrev)
		{
			if (periodSeconds > 0)
				return close.AddSeconds(-periodSeconds);
			if (!hasPrev)
				return close;
			if (calendarBars)
				return prevClose;
			return (close - prevClose).TotalHours > 2 ? close : prevClose;
		}

		private TimeZoneInfo BuildSessionTimeZone()
		{
			switch (TimeZoneMode)
			{
				case CRTTimeZoneMode.NewYork:	return FindTimeZone("Eastern Standard Time");
				case CRTTimeZoneMode.Chicago:	return FindTimeZone("Central Standard Time");
				case CRTTimeZoneMode.London:	return FindTimeZone("GMT Standard Time");
				case CRTTimeZoneMode.Utc:		return TimeZoneInfo.Utc;
				default:						return FixedOffsetTimeZone(UtcOffsetHours);
			}
		}

		private static TimeZoneInfo FindTimeZone(string id)
		{
			try
			{
				return TimeZoneInfo.FindSystemTimeZoneById(id);
			}
			catch (Exception)
			{
				return FixedOffsetTimeZone(-5);
			}
		}

		private static TimeZoneInfo FixedOffsetTimeZone(double hours)
		{
			double clamped	= Math.Max(-14, Math.Min(14, hours));
			TimeSpan offset	= TimeSpan.FromMinutes(Math.Round(clamped * 60));
			string label	= "CRT UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm");
			return TimeZoneInfo.CreateCustomTimeZone(label, offset, label, label);
		}

		private DateTime PlatformToSession(DateTime platformTime)
		{
			return ConvertBetween(platformTime, platformTimeZone, sessionTimeZone);
		}

		private DateTime SessionToPlatform(DateTime sessionTime)
		{
			return ConvertBetween(sessionTime, sessionTimeZone, platformTimeZone);
		}

		private static DateTime ConvertBetween(DateTime time, TimeZoneInfo from, TimeZoneInfo to)
		{
			if (from == null || to == null || from.Id == to.Id || time == DateTime.MinValue || time == DateTime.MaxValue)
				return time;

			DateTime unspecified = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
			try
			{
				return TimeZoneInfo.ConvertTime(unspecified, from, to);
			}
			catch (ArgumentException)
			{
				// Time falls in a daylight-saving gap
				try
				{
					return TimeZoneInfo.ConvertTime(unspecified.AddHours(1), from, to);
				}
				catch (ArgumentException)
				{
					return time;
				}
			}
		}

		private static SessionWindow ParseSession(string text)
		{
			SessionWindow w = new SessionWindow();
			if (string.IsNullOrEmpty(text))
				return w;

			string[] parts = text.Split(':')[0].Trim().Split('-');
			int start, end;
			if (parts.Length != 2 || !TryParseHhmm(parts[0], out start) || !TryParseHhmm(parts[1], out end))
				return w;

			w.StartMinute	= start;
			w.EndMinute		= end;
			w.Valid			= true;
			return w;
		}

		private static bool TryParseHhmm(string text, out int minuteOfDay)
		{
			minuteOfDay = 0;
			string s = text.Trim();
			int value;
			if (s.Length != 4 || !int.TryParse(s, out value))
				return false;
			int h = value / 100;
			int m = value % 100;
			if (h > 23 || m > 59)
				return false;
			minuteOfDay = h * 60 + m;
			return true;
		}

		private static bool InWindow(SessionWindow w, DateTime sessionTime)
		{
			if (w == null || !w.Valid)
				return false;
			int m = sessionTime.Hour * 60 + sessionTime.Minute;
			if (w.StartMinute < w.EndMinute)
				return m >= w.StartMinute && m < w.EndMinute;
			return m >= w.StartMinute || m < w.EndMinute;
		}

		private static DateTime SessionStartDate(SessionWindow w, DateTime sessionTime)
		{
			int m = sessionTime.Hour * 60 + sessionTime.Minute;
			if (w.StartMinute >= w.EndMinute && m < w.EndMinute)
				return sessionTime.Date.AddDays(-1);
			return sessionTime.Date;
		}

		private static string DayText(DayOfWeek day)
		{
			switch (day)
			{
				case DayOfWeek.Monday:		return "M O N";
				case DayOfWeek.Tuesday:		return "T U E";
				case DayOfWeek.Wednesday:	return "W E D";
				case DayOfWeek.Thursday:	return "T H U";
				case DayOfWeek.Friday:		return "F R I";
				case DayOfWeek.Saturday:	return "S A T";
				default:					return "S U N";
			}
		}

		private static void TrimList<T>(List<T> list)
		{
			if (list.Count > MaxStoredObjects)
				list.RemoveRange(0, list.Count - MaxStoredObjects);
		}

		private static Brush MakeBrush(byte r, byte g, byte b)
		{
			SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}

		private bool SessionEnabled(int kind)
		{
			return kind == 0 ? ShowLondon : (kind == 1 ? ShowNewYork : ShowExtra);
		}

		private Brush SessionBrush(int kind)
		{
			return kind == 0 ? LondonBrush : (kind == 1 ? NewYorkBrush : ExtraBrush);
		}

		private Brush ZoneBrush(int tf, int dir)
		{
			switch (tf)
			{
				case 0:		return dir > 0 ? Bull1HBrush : Bear1HBrush;
				case 1:		return dir > 0 ? Bull4HBrush : Bear4HBrush;
				case 2:		return dir > 0 ? BullDBrush : BearDBrush;
				default:	return dir > 0 ? BullWBrush : BearWBrush;
			}
		}

		private static string TfLabel(int tf)
		{
			switch (tf)
			{
				case 0:		return "1H";
				case 1:		return "4H";
				case 2:		return "D";
				default:	return "W";
			}
		}

		private static float TextSizePoints(CRTTextSize size)
		{
			switch (size)
			{
				case CRTTextSize.Tiny:		return 8f;
				case CRTTextSize.Small:		return 10f;
				case CRTTextSize.Normal:	return 12f;
				case CRTTextSize.Large:		return 16f;
				case CRTTextSize.Huge:		return 22f;
				default:					return 9f;
			}
		}

		#endregion

		#region Rendering

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);

			if (chartControl == null || chartScale == null || ChartBars == null || ChartBars.Bars == null
				|| ChartBars.Bars.Count == 0 || RenderTarget == null || ChartPanel == null)
				return;

			SharpDX.Direct2D1.AntialiasMode oldMode = RenderTarget.AntialiasMode;
			Dictionary<string, SharpDX.Direct2D1.Brush> brushes = new Dictionary<string, SharpDX.Direct2D1.Brush>();

			try
			{
				lock (sync)
				{
					if (trackers == null)
						return;

					RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.Aliased;
					darkMode = ColorTheme == CRTColorTheme.Dark
						|| (ColorTheme == CRTColorTheme.Auto && chartControl.Properties != null && IsDark(chartControl.Properties.ChartBackground));

					NinjaTrader.Data.Bars bars	= ChartBars.Bars;
					int lastIndex				= bars.Count - 1;
					float barDistance			= chartControl.Properties.BarDistance;
					float lastX					= chartControl.GetXByBarIndex(ChartBars, lastIndex);
					DateTime lastClose			= bars.GetTime(lastIndex);

					float left		= ChartPanel.X;
					float right		= ChartPanel.X + ChartPanel.W;
					float top		= ChartPanel.Y;
					float bottom	= ChartPanel.Y + ChartPanel.H;

					// Session highlights: top to bottom of the chart
					foreach (TimeBand band in sessionBands)
					{
						float x1 = TimeToX(chartControl, bars, band.Start, barDistance);
						float x2 = TimeToX(chartControl, bars, band.End, barDistance);
						if (x2 <= x1 || x2 < left || x1 > right)
							continue;
						SharpDX.Direct2D1.Brush fill = DxBrush(brushes, SessionBrush(band.Kind), SessionOpacity);
						if (fill != null)
							RenderTarget.FillRectangle(new SharpDX.RectangleF(x1, top, x2 - x1, bottom - top), fill);
					}

					// Fair value gaps, extended to the right of the last bar
					float zoneRight = lastX + barDistance * Math.Max(0, ExtendRightBars);
					RenderZones(bullZones, chartControl, chartScale, bars, barDistance, zoneRight, left, right, brushes);
					RenderZones(bearZones, chartControl, chartScale, bars, barDistance, zoneRight, left, right, brushes);

					// CBDR / ASIA boxes and standard deviation lines
					foreach (SdRange range in sdRanges)
						RenderSdRange(range, chartControl, chartScale, bars, barDistance, left, right, brushes);

					// Daily open vertical lines
					if (ShowDailyOpen && DailyOpenStroke != null)
					{
						SharpDX.Direct2D1.Brush lineBrush = StrokeBrush(DailyOpenStroke, brushes);
						foreach (DateTime t in dailyOpenLines)
						{
							float x = TimeToX(chartControl, bars, t, barDistance);
							if (x < left || x > right || lineBrush == null)
								continue;
							RenderTarget.DrawLine(new SharpDX.Vector2(x, top), new SharpDX.Vector2(x, bottom), lineBrush, DailyOpenStroke.Width, DailyOpenStroke.StrokeStyle);
						}
					}

					// TrueDay open price line, ending one hour after the last bar
					if (ShowTrueDayOpen && trueDayOpen != null && TrueDayOpenStroke != null)
					{
						float x1	= TimeToX(chartControl, bars, trueDayOpen.Start, barDistance);
						float x2	= TimeToX(chartControl, bars, lastClose.AddMinutes(TrueDayTerminusMinutes), barDistance);
						float y		= chartScale.GetYByValue(trueDayOpen.Price);
						SharpDX.Direct2D1.Brush lineBrush = StrokeBrush(TrueDayOpenStroke, brushes);
						if (x2 > left && x1 < right && lineBrush != null)
						{
							RenderTarget.DrawLine(new SharpDX.Vector2(x1, y), new SharpDX.Vector2(x2, y), lineBrush, TrueDayOpenStroke.Width, TrueDayOpenStroke.StrokeStyle);
						}
					}

					// Day of week labels
					if (ShowDayOfWeek)
					{
						SharpDX.Direct2D1.Brush textBrush = DxBrush(brushes, DayOfWeekBrush, 100);
						foreach (BarText label in dayLabels)
						{
							float x = chartControl.GetXByBarIndex(ChartBars, label.BarIndex);
							if (x < left - 50 || x > right + 50 || textBrush == null)
								continue;
							if (DayOfWeekLocation == CRTVerticalLocation.Bottom)
								RenderText(label.Text, 11f, textBrush, x, bottom - 4, 0, 1);
							else
								RenderText(label.Text, 11f, textBrush, x, top + 4, 0, -1);
						}
					}

					// Notes
					if (ShowNotes && !string.IsNullOrEmpty(NotesText))
						RenderNotes(left, right, top, bottom, brushes);
				}
			}
			finally
			{
				RenderTarget.AntialiasMode = oldMode;
				foreach (SharpDX.Direct2D1.Brush b in brushes.Values)
				{
					if (b != null)
						b.Dispose();
				}
			}
		}

		private void RenderZones(List<FvgZone> zones, ChartControl chartControl, ChartScale chartScale, NinjaTrader.Data.Bars bars,
			float barDistance, float zoneRight, float left, float right, Dictionary<string, SharpDX.Direct2D1.Brush> brushes)
		{
			foreach (FvgZone z in zones)
			{
				float x1 = TimeToX(chartControl, bars, z.Left, barDistance);
				if (x1 >= zoneRight || zoneRight < left || x1 > right)
					continue;

				float yTop		= chartScale.GetYByValue(z.Top);
				float yBottom	= chartScale.GetYByValue(z.Bottom);
				float y			= Math.Min(yTop, yBottom);
				float h			= Math.Max(1f, Math.Abs(yBottom - yTop));

				bool tested		= z.Tested && ChangeColorOnTouch;
				Brush color		= tested ? (z.Dir > 0 ? TestedBullBrush : TestedBearBrush) : ZoneBrush(z.Tf, z.Dir);
				SharpDX.Direct2D1.Brush fill = DxBrush(brushes, color, tested ? TestedOpacity : ZoneOpacity);
				if (fill != null)
					RenderTarget.FillRectangle(new SharpDX.RectangleF(x1, y, zoneRight - x1, h), fill);

				if (ShowFvgLabel)
				{
					SharpDX.Direct2D1.Brush textBrush = DxBrush(brushes, FvgLabelBrush, 100);
					if (textBrush != null)
						RenderText(TfLabel(z.Tf), TextSizePoints(FvgLabelSize), textBrush, zoneRight - 3, y + h / 2f, 1, 0);
				}
			}
		}

		private void RenderSdRange(SdRange r, ChartControl chartControl, ChartScale chartScale, NinjaTrader.Data.Bars bars,
			float barDistance, float left, float right, Dictionary<string, SharpDX.Direct2D1.Brush> brushes)
		{
			float x1 = TimeToX(chartControl, bars, r.Start, barDistance);
			float x2 = TimeToX(chartControl, bars, r.End, barDistance);
			if (x2 <= x1 || x2 < left || x1 > right)
				return;

			bool isCbdr = r.Kind == 0;
			float yHi	= chartScale.GetYByValue(r.Hi);
			float yLo	= chartScale.GetYByValue(r.Lo);

			// Box (fully transparent by default, as in the original)
			SharpDX.Direct2D1.Brush boxBrush = DxBrush(brushes, isCbdr ? CbdrBoxBrush : AsiaBoxBrush, SdBoxOpacity);
			if (boxBrush != null)
			{
				SharpDX.RectangleF rect = new SharpDX.RectangleF(x1, Math.Min(yHi, yLo), x2 - x1, Math.Max(1f, Math.Abs(yLo - yHi)));
				RenderTarget.FillRectangle(rect, boxBrush);
				RenderTarget.DrawRectangle(rect, boxBrush, 1f);
			}

			if (isCbdr ? CbdrShowText : AsiaShowText)
			{
				SharpDX.Direct2D1.Brush textBrush = DxBrush(brushes, isCbdr ? CbdrTextBrush : AsiaTextBrush, 100);
				if (textBrush != null)
					RenderText(isCbdr ? CbdrBoxText : AsiaBoxText, 10f, textBrush, (x1 + x2) / 2f, (yHi + yLo) / 2f, 0, 0);
			}

			// Standard deviation projections: high + range * n and low - range * n
			if (!ShowSdLines || SdLineStroke == null || !(isCbdr ? CbdrShowSd : AsiaShowSd))
				return;

			SharpDX.Direct2D1.Brush lineBrush = StrokeBrush(SdLineStroke, brushes);
			if (lineBrush == null)
				return;
			double diff = r.Hi - r.Lo;
			for (int i = 1; i <= Math.Max(1, Math.Min(4, SdCount)); i++)
			{
				if (SdDirection != CRTSdDirection.DownsideOnly)
				{
					float y = chartScale.GetYByValue(r.Hi + diff * i);
					RenderTarget.DrawLine(new SharpDX.Vector2(x1, y), new SharpDX.Vector2(x2, y), lineBrush, SdLineStroke.Width, SdLineStroke.StrokeStyle);
				}
				if (SdDirection != CRTSdDirection.UpsideOnly)
				{
					float y = chartScale.GetYByValue(r.Lo - diff * i);
					RenderTarget.DrawLine(new SharpDX.Vector2(x1, y), new SharpDX.Vector2(x2, y), lineBrush, SdLineStroke.Width, SdLineStroke.StrokeStyle);
				}
			}
		}

		private void RenderNotes(float left, float right, float top, float bottom, Dictionary<string, SharpDX.Direct2D1.Brush> brushes)
		{
			SharpDX.Direct2D1.Brush textBrush = DxBrush(brushes, NotesBrush, 100);
			if (textBrush == null)
				return;

			const float margin	= 8f;
			float centerX		= (left + right) / 2f;
			float centerY		= (top + bottom) / 2f;

			switch (NotesPosition)
			{
				case CRTPosition.TopLeft:		RenderText(NotesText, 12f, textBrush, left + margin, top + margin, -1, -1);		break;
				case CRTPosition.TopCenter:		RenderText(NotesText, 12f, textBrush, centerX, top + margin, 0, -1);				break;
				case CRTPosition.TopRight:		RenderText(NotesText, 12f, textBrush, right - margin, top + margin, 1, -1);		break;
				case CRTPosition.MiddleLeft:	RenderText(NotesText, 12f, textBrush, left + margin, centerY, -1, 0);				break;
				case CRTPosition.MiddleRight:	RenderText(NotesText, 12f, textBrush, right - margin, centerY, 1, 0);				break;
				case CRTPosition.BottomLeft:	RenderText(NotesText, 12f, textBrush, left + margin, bottom - margin, -1, 1);		break;
				case CRTPosition.BottomCenter:	RenderText(NotesText, 12f, textBrush, centerX, bottom - margin, 0, 1);			break;
				default:						RenderText(NotesText, 12f, textBrush, right - margin, bottom - margin, 1, 1);		break;
			}
		}

		// hAlign / vAlign: -1 = anchor is the left / top edge, 0 = centre, 1 = right / bottom edge.
		private void RenderText(string text, float fontSize, SharpDX.Direct2D1.Brush brush, float anchorX, float anchorY, int hAlign, int vAlign)
		{
			using (SharpDX.DirectWrite.TextFormat format = new SharpDX.DirectWrite.TextFormat(Core.Globals.DirectWriteFactory, "Arial", fontSize))
			using (SharpDX.DirectWrite.TextLayout layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, text, format, 2000f, 2000f))
			{
				float w = layout.Metrics.Width;
				float h = layout.Metrics.Height;
				float x = hAlign < 0 ? anchorX : (hAlign == 0 ? anchorX - w / 2f : anchorX - w);
				float y = vAlign < 0 ? anchorY : (vAlign == 0 ? anchorY - h / 2f : anchorY - h);
				RenderTarget.DrawTextLayout(new SharpDX.Vector2(x, y), layout, brush);
			}
		}

		private SharpDX.Direct2D1.Brush DxBrush(Dictionary<string, SharpDX.Direct2D1.Brush> cache, Brush brush, int opacityPercent)
		{
			if (brush == null || opacityPercent <= 0)
				return null;

			brush = ForBackground(brush);
			string key = brush.ToString() + "|" + opacityPercent;
			SharpDX.Direct2D1.Brush dx;
			if (!cache.TryGetValue(key, out dx))
			{
				dx			= brush.ToDxBrush(RenderTarget);
				dx.Opacity	= dx.Opacity * Math.Min(100, opacityPercent) / 100f;
				cache[key]	= dx;
			}
			return dx;
		}

		// Line colour for a stroke: the stroke's own brush, unless the theme swaps its colour.
		private SharpDX.Direct2D1.Brush StrokeBrush(Stroke stroke, Dictionary<string, SharpDX.Direct2D1.Brush> cache)
		{
			stroke.RenderTarget = RenderTarget;
			if (ForBackground(stroke.Brush) == stroke.Brush)
				return stroke.BrushDX;
			float opacity = stroke.BrushDX != null ? stroke.BrushDX.Opacity : 1f;
			return DxBrush(cache, stroke.Brush, (int)Math.Round(opacity * 100));
		}

		private Brush ForBackground(Brush brush)
		{
			SolidColorBrush solid = brush as SolidColorBrush;
			if (!darkMode || solid == null)
				return brush;
			Color c = solid.Color;
			if (c.R == 42 && c.G == 46 && c.B == 57)
				return DarkInkBrush;
			if (c.R == 136 && c.G == 14 && c.B == 79)
				return DarkMaroonBrush;
			return brush;
		}

		private static bool IsDark(Brush background)
		{
			SolidColorBrush solid = background as SolidColorBrush;
			if (solid == null)
				return false;
			Color c = solid.Color;
			return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 < 0.5;
		}

		// Maps a time to an x coordinate. A bar covers the time from its open to its close, so a time
		// inside a bar lands proportionally inside that bar's slot; times after the last bar are
		// projected into the right margin using the chart's bar spacing.
		private float TimeToX(ChartControl chartControl, NinjaTrader.Data.Bars bars, DateTime t, float barDistance)
		{
			int last			= bars.Count - 1;
			DateTime lastClose	= bars.GetTime(last);

			if (t >= lastClose)
			{
				double span		= BarSpanSeconds(bars, last);
				double slots	= span > 0 ? (t - lastClose).TotalSeconds / span : 0;
				return chartControl.GetXByBarIndex(ChartBars, last) + barDistance / 2f + (float)(slots * barDistance);
			}

			// First bar that closes after t
			int lo = 0;
			int hi = last;
			while (lo < hi)
			{
				int mid = lo + (hi - lo) / 2;
				if (bars.GetTime(mid) > t)
					hi = mid;
				else
					lo = mid + 1;
			}

			DateTime close	= bars.GetTime(lo);
			DateTime open	= lo > 0 ? OpenFromClose(close, bars.GetTime(lo - 1), true) : OpenFromClose(close, DateTime.MinValue, false);
			double fraction	= 0;
			if (close > open && t > open)
				fraction = Math.Min(1.0, (t - open).TotalSeconds / (close - open).TotalSeconds);

			return chartControl.GetXByBarIndex(ChartBars, lo) - barDistance / 2f + (float)(fraction * barDistance);
		}

		private double BarSpanSeconds(NinjaTrader.Data.Bars bars, int index)
		{
			if (periodSeconds > 0)
				return periodSeconds;
			int n = Math.Min(20, index);
			if (n <= 0)
				return calendarBars ? 86400 : 60;
			return Math.Max(1.0, (bars.GetTime(index) - bars.GetTime(index - n)).TotalSeconds / n);
		}

		#endregion

		#region Properties

		// 01. Settings
		[Display(Name = "Show today's sessions only", Description = "Hide historical session highlights and CBDR/ASIA ranges", Order = 1, GroupName = GroupSettings)]
		public bool ShowTodaySessionsOnly { get; set; }

		[Display(Name = "Show current week only", Description = "Only keep sessions, daily opens and labels from the current week", Order = 2, GroupName = GroupSettings)]
		public bool ShowCurrentWeekOnly { get; set; }

		[Display(Name = "Show session highlighting", Description = "Highlight sessions from the top to the bottom of the chart", Order = 3, GroupName = GroupSettings)]
		public bool ShowSessionHighlighting { get; set; }

		[Display(Name = "Session time zone", Description = "Time zone used for all session times (the original uses a fixed UTC-5)", Order = 4, GroupName = GroupSettings)]
		public CRTTimeZoneMode TimeZoneMode { get; set; }

		[Range(-14, 14)]
		[Display(Name = "Fixed UTC offset (hours)", Description = "Used when the session time zone is FixedUtcOffset", Order = 5, GroupName = GroupSettings)]
		public double UtcOffsetHours { get; set; }

		[Display(Name = "Color theme", Description = "Auto follows the chart background. On a dark background the original dark-grey (#2A2E39) and maroon defaults are drawn in light colours; colours you choose yourself are kept.", Order = 6, GroupName = GroupSettings)]
		public CRTColorTheme ColorTheme { get; set; }

		// 02. FVG settings
		[Display(Name = "Change box color with price touch", Order = 1, GroupName = GroupFvg)]
		public bool ChangeColorOnTouch { get; set; }

		[Display(Name = "Plot FVG label", Order = 2, GroupName = GroupFvg)]
		public bool ShowFvgLabel { get; set; }

		[XmlIgnore]
		[Display(Name = "FVG label color", Order = 3, GroupName = GroupFvg)]
		public Brush FvgLabelBrush { get; set; }

		[Browsable(false)]
		public string FvgLabelBrushSerializable
		{
			get { return Serialize.BrushToString(FvgLabelBrush); }
			set { FvgLabelBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "FVG label size", Order = 4, GroupName = GroupFvg)]
		public CRTTextSize FvgLabelSize { get; set; }

		[Range(1, int.MaxValue)]
		[Display(Name = "Max FVG", Description = "Maximum number of bullish and of bearish gaps kept", Order = 5, GroupName = GroupFvg)]
		public int MaxFvg { get; set; }

		[Range(0, int.MaxValue)]
		[Display(Name = "Extend to right by candles", Order = 6, GroupName = GroupFvg)]
		public int ExtendRightBars { get; set; }

		// 03. FVG timeframes
		[Display(Name = "1H", Order = 1, GroupName = GroupFvgTf)]
		public bool Show1H { get; set; }

		[Display(Name = "4H", Order = 2, GroupName = GroupFvgTf)]
		public bool Show4H { get; set; }

		[Display(Name = "D", Order = 3, GroupName = GroupFvgTf)]
		public bool ShowDaily { get; set; }

		[Display(Name = "W", Order = 4, GroupName = GroupFvgTf)]
		public bool ShowWeekly { get; set; }

		// 04. FVG colors
		[XmlIgnore]
		[Display(Name = "Tested bullish", Order = 1, GroupName = GroupFvgColors)]
		public Brush TestedBullBrush { get; set; }

		[Browsable(false)]
		public string TestedBullBrushSerializable
		{
			get { return Serialize.BrushToString(TestedBullBrush); }
			set { TestedBullBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Tested bearish", Order = 2, GroupName = GroupFvgColors)]
		public Brush TestedBearBrush { get; set; }

		[Browsable(false)]
		public string TestedBearBrushSerializable
		{
			get { return Serialize.BrushToString(TestedBearBrush); }
			set { TestedBearBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Tested opacity %", Order = 3, GroupName = GroupFvgColors)]
		public int TestedOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Bullish 1H", Order = 4, GroupName = GroupFvgColors)]
		public Brush Bull1HBrush { get; set; }

		[Browsable(false)]
		public string Bull1HBrushSerializable
		{
			get { return Serialize.BrushToString(Bull1HBrush); }
			set { Bull1HBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bearish 1H", Order = 5, GroupName = GroupFvgColors)]
		public Brush Bear1HBrush { get; set; }

		[Browsable(false)]
		public string Bear1HBrushSerializable
		{
			get { return Serialize.BrushToString(Bear1HBrush); }
			set { Bear1HBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bullish 4H", Order = 6, GroupName = GroupFvgColors)]
		public Brush Bull4HBrush { get; set; }

		[Browsable(false)]
		public string Bull4HBrushSerializable
		{
			get { return Serialize.BrushToString(Bull4HBrush); }
			set { Bull4HBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bearish 4H", Order = 7, GroupName = GroupFvgColors)]
		public Brush Bear4HBrush { get; set; }

		[Browsable(false)]
		public string Bear4HBrushSerializable
		{
			get { return Serialize.BrushToString(Bear4HBrush); }
			set { Bear4HBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bullish D", Order = 8, GroupName = GroupFvgColors)]
		public Brush BullDBrush { get; set; }

		[Browsable(false)]
		public string BullDBrushSerializable
		{
			get { return Serialize.BrushToString(BullDBrush); }
			set { BullDBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bearish D", Order = 9, GroupName = GroupFvgColors)]
		public Brush BearDBrush { get; set; }

		[Browsable(false)]
		public string BearDBrushSerializable
		{
			get { return Serialize.BrushToString(BearDBrush); }
			set { BearDBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bullish W", Order = 10, GroupName = GroupFvgColors)]
		public Brush BullWBrush { get; set; }

		[Browsable(false)]
		public string BullWBrushSerializable
		{
			get { return Serialize.BrushToString(BullWBrush); }
			set { BullWBrush = Serialize.StringToBrush(value); }
		}

		[XmlIgnore]
		[Display(Name = "Bearish W", Order = 11, GroupName = GroupFvgColors)]
		public Brush BearWBrush { get; set; }

		[Browsable(false)]
		public string BearWBrushSerializable
		{
			get { return Serialize.BrushToString(BearWBrush); }
			set { BearWBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "FVG opacity %", Order = 12, GroupName = GroupFvgColors)]
		public int ZoneOpacity { get; set; }

		// 05. Label settings
		[Display(Name = "Daily open", Description = "Vertical line at the daily open", Order = 1, GroupName = GroupLabels)]
		public bool ShowDailyOpen { get; set; }

		[Range(0, 23)]
		[Display(Name = "Daily open hour", Description = "Hour of the daily open in the session time zone (17 = 17:00)", Order = 2, GroupName = GroupLabels)]
		public int DailyOpenHour { get; set; }

		[Display(Name = "Daily open line", Order = 3, GroupName = GroupLabels)]
		public Stroke DailyOpenStroke { get; set; }

		[Display(Name = "Day of week", Order = 4, GroupName = GroupLabels)]
		public bool ShowDayOfWeek { get; set; }

		[XmlIgnore]
		[Display(Name = "Day of week color", Order = 5, GroupName = GroupLabels)]
		public Brush DayOfWeekBrush { get; set; }

		[Browsable(false)]
		public string DayOfWeekBrushSerializable
		{
			get { return Serialize.BrushToString(DayOfWeekBrush); }
			set { DayOfWeekBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 23)]
		[Display(Name = "Day of week hour", Description = "Hour (session time zone) of the bar that carries the label", Order = 6, GroupName = GroupLabels)]
		public int DayOfWeekHour { get; set; }

		[Display(Name = "Day of week location", Order = 7, GroupName = GroupLabels)]
		public CRTVerticalLocation DayOfWeekLocation { get; set; }

		[Display(Name = "TrueDay open", Description = "Horizontal line at the midnight opening price", Order = 8, GroupName = GroupLabels)]
		public bool ShowTrueDayOpen { get; set; }

		[Display(Name = "TrueDay open line", Order = 9, GroupName = GroupLabels)]
		public Stroke TrueDayOpenStroke { get; set; }

		[Display(Name = "Notes", Order = 10, GroupName = GroupLabels)]
		public bool ShowNotes { get; set; }

		[Display(Name = "Notes text", Order = 11, GroupName = GroupLabels)]
		public string NotesText { get; set; }

		[XmlIgnore]
		[Display(Name = "Notes color", Order = 12, GroupName = GroupLabels)]
		public Brush NotesBrush { get; set; }

		[Browsable(false)]
		public string NotesBrushSerializable
		{
			get { return Serialize.BrushToString(NotesBrush); }
			set { NotesBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Notes position", Order = 13, GroupName = GroupLabels)]
		public CRTPosition NotesPosition { get; set; }

		// 06. Session highlights
		[Display(Name = "London", Order = 1, GroupName = GroupSessions)]
		public bool ShowLondon { get; set; }

		[Display(Name = "London session (HHMM-HHMM)", Order = 2, GroupName = GroupSessions)]
		public string LondonSession { get; set; }

		[XmlIgnore]
		[Display(Name = "London color", Order = 3, GroupName = GroupSessions)]
		public Brush LondonBrush { get; set; }

		[Browsable(false)]
		public string LondonBrushSerializable
		{
			get { return Serialize.BrushToString(LondonBrush); }
			set { LondonBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "New York", Order = 4, GroupName = GroupSessions)]
		public bool ShowNewYork { get; set; }

		[Display(Name = "New York session (HHMM-HHMM)", Order = 5, GroupName = GroupSessions)]
		public string NewYorkSession { get; set; }

		[XmlIgnore]
		[Display(Name = "New York color", Order = 6, GroupName = GroupSessions)]
		public Brush NewYorkBrush { get; set; }

		[Browsable(false)]
		public string NewYorkBrushSerializable
		{
			get { return Serialize.BrushToString(NewYorkBrush); }
			set { NewYorkBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "Extra", Order = 7, GroupName = GroupSessions)]
		public bool ShowExtra { get; set; }

		[Display(Name = "Extra session (HHMM-HHMM)", Order = 8, GroupName = GroupSessions)]
		public string ExtraSession { get; set; }

		[XmlIgnore]
		[Display(Name = "Extra color", Order = 9, GroupName = GroupSessions)]
		public Brush ExtraBrush { get; set; }

		[Browsable(false)]
		public string ExtraBrushSerializable
		{
			get { return Serialize.BrushToString(ExtraBrush); }
			set { ExtraBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Session opacity %", Order = 10, GroupName = GroupSessions)]
		public int SessionOpacity { get; set; }

		// 07. Standard deviation
		[Display(Name = "SD CBDR (16:00-20:00)", Order = 1, GroupName = GroupSd)]
		public bool ShowCbdr { get; set; }

		[XmlIgnore]
		[Display(Name = "CBDR box color", Order = 2, GroupName = GroupSd)]
		public Brush CbdrBoxBrush { get; set; }

		[Browsable(false)]
		public string CbdrBoxBrushSerializable
		{
			get { return Serialize.BrushToString(CbdrBoxBrush); }
			set { CbdrBoxBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "CBDR show text", Order = 3, GroupName = GroupSd)]
		public bool CbdrShowText { get; set; }

		[XmlIgnore]
		[Display(Name = "CBDR text color", Order = 4, GroupName = GroupSd)]
		public Brush CbdrTextBrush { get; set; }

		[Browsable(false)]
		public string CbdrTextBrushSerializable
		{
			get { return Serialize.BrushToString(CbdrTextBrush); }
			set { CbdrTextBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "CBDR SD lines", Order = 5, GroupName = GroupSd)]
		public bool CbdrShowSd { get; set; }

		[Display(Name = "SD ASIA (20:00-00:00)", Order = 6, GroupName = GroupSd)]
		public bool ShowAsia { get; set; }

		[XmlIgnore]
		[Display(Name = "ASIA box color", Order = 7, GroupName = GroupSd)]
		public Brush AsiaBoxBrush { get; set; }

		[Browsable(false)]
		public string AsiaBoxBrushSerializable
		{
			get { return Serialize.BrushToString(AsiaBoxBrush); }
			set { AsiaBoxBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "ASIA show text", Order = 8, GroupName = GroupSd)]
		public bool AsiaShowText { get; set; }

		[XmlIgnore]
		[Display(Name = "ASIA text color", Order = 9, GroupName = GroupSd)]
		public Brush AsiaTextBrush { get; set; }

		[Browsable(false)]
		public string AsiaTextBrushSerializable
		{
			get { return Serialize.BrushToString(AsiaTextBrush); }
			set { AsiaTextBrush = Serialize.StringToBrush(value); }
		}

		[Display(Name = "ASIA SD lines", Order = 10, GroupName = GroupSd)]
		public bool AsiaShowSd { get; set; }

		[Range(0, 100)]
		[Display(Name = "Box opacity %", Description = "0 = invisible box, as in the original", Order = 11, GroupName = GroupSd)]
		public int SdBoxOpacity { get; set; }

		[Display(Name = "Show SD lines", Order = 12, GroupName = GroupSd)]
		public bool ShowSdLines { get; set; }

		[Display(Name = "SD line", Order = 13, GroupName = GroupSd)]
		public Stroke SdLineStroke { get; set; }

		[Range(1, 4)]
		[Display(Name = "SD count", Order = 14, GroupName = GroupSd)]
		public int SdCount { get; set; }

		[Display(Name = "SD direction", Order = 15, GroupName = GroupSd)]
		public CRTSdDirection SdDirection { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private TheIndicatorForCRT[] cacheTheIndicatorForCRT;
		public TheIndicatorForCRT TheIndicatorForCRT()
		{
			return TheIndicatorForCRT(Input);
		}

		public TheIndicatorForCRT TheIndicatorForCRT(ISeries<double> input)
		{
			if (cacheTheIndicatorForCRT != null)
				for (int idx = 0; idx < cacheTheIndicatorForCRT.Length; idx++)
					if (cacheTheIndicatorForCRT[idx] != null &&  cacheTheIndicatorForCRT[idx].EqualsInput(input))
						return cacheTheIndicatorForCRT[idx];
			return CacheIndicator<TheIndicatorForCRT>(new TheIndicatorForCRT(), input, ref cacheTheIndicatorForCRT);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.TheIndicatorForCRT TheIndicatorForCRT()
		{
			return indicator.TheIndicatorForCRT(Input);
		}

		public Indicators.TheIndicatorForCRT TheIndicatorForCRT(ISeries<double> input )
		{
			return indicator.TheIndicatorForCRT(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.TheIndicatorForCRT TheIndicatorForCRT()
		{
			return indicator.TheIndicatorForCRT(Input);
		}

		public Indicators.TheIndicatorForCRT TheIndicatorForCRT(ISeries<double> input )
		{
			return indicator.TheIndicatorForCRT(input);
		}
	}
}

#endregion
