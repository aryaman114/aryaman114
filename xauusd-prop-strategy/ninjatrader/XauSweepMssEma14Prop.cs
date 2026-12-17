// XAUUSD Sweep + MSS + EMA 14 - 5m entry - Asia + NY killzones (prop-firm rules)
// NinjaTrader 8 strategy. Port of tradingview/xauusd_session_prop.pine.
//
//  1. Liquidity sweep : price trades through a session high/low or previous-day high/low
//  2. MSS             : a close through the last swing point, beyond the 5m EMA 14
//  3. Entry           : when price pulls back and touches the 5m EMA 14 (or FVG / OB limit - see "Entry zone")
//                       NY: if price keeps moving after the MSS -> FVG entry, stop at the first order block high/low
//  Order block        : the first candle of the first FVG after the sweep (sell: bearish FVG, buy: bullish FVG)
//  4. Exits           : 50% partial at 1R (stop to break-even), runner to the opposite liquidity
//  Filters: bias = last closed 15-minute candle vs its EMA 14 (above = buys only, below = sells only).
//  Risk drops after a losing trade. Max 2 trades per day. Daily loss limit and max drawdown guards.
//
// Use on a 5-MINUTE chart of gold (MGC / GC futures, or your broker's XAUUSD).
// All session times are New York time; the strategy converts bar times itself,
// whatever time zone NinjaTrader is set to.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
// then open New > NinjaScript Editor, open the file and press F5 to compile.

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Indicators;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
	public enum XauTradeDirection { Both, LongOnly, ShortOnly }
	public enum XauEntryZone { EmaTouch, Fvg, OrderBlock }
	public enum XauZoneEntry { Edge, Ce50 }
	public enum XauTargetMode { OppositeLiquidity, FixedRR }
	public enum XauBiasMode { M15Ema, Daily, H1Ema, Off }

	public class XauSweepMssEma14Prop : Strategy
	{
		#region Private types and fields

		// High/low of a session window, and the FIRST trade through each side after the window closed.
		private class RefLevel
		{
			public double Hi = double.NaN, Lo = double.NaN;
			public bool HiTaken = true, LoTaken = true;
			public bool SweptHi, SweptLo, PrevIn;
			public DateTime BoxStart;
			public string BoxTag;
			public bool TakenHiBefore { get { return HiTaken && !SweptHi; } }
			public bool TakenLoBefore { get { return LoTaken && !SweptLo; } }
		}

		// Drawing that grows to the right while its killzone (or trade) is live
		private class LiveObj
		{
			public bool IsRect;
			public string Tag;
			public DateTime Start;
			public double P1, P2;
			public Brush Br;
			public int Opacity;
			public DashStyleHelper Dash;
			public int Width;
			public string LabelTag;
		}

		private EMA ema5, ema15, h1Fast, h1Slow;
		private ATR atrInd;
		private TimeZoneInfo nyTz;
		private SimpleFont font, fontB;
		private int barMinutes = 5;

		private int[] sAsiaKZ, sAsiaHold, sAsiaRef, sNyKZ, sNyHold, sNyRef1, sNyRef2;
		private bool prevInAsiaKZ, prevInNYKZ;

		// trading day (for PDH/PDL, daily bias and the daily caps)
		private DateTime lastTradeDate = DateTime.MinValue;
		private bool haveDay;
		private double curO, curH, curL, curC;
		private double pO = double.NaN, pH = double.NaN, pL = double.NaN, pC = double.NaN, p2H = double.NaN, p2L = double.NaN;
		private bool pdhTaken = true, pdlTaken = true;

		private int asiaCount, nyCount, dayCount;
		private bool asiaSkip;

		private readonly RefLevel refAsia = new RefLevel();   // prior NY session (liquidity for Asia)
		private readonly RefLevel refN1 = new RefLevel();     // Asia range (liquidity for NY)
		private readonly RefLevel refN2 = new RefLevel();     // London range (liquidity for NY)

		// setup state
		private int setDir;            // -1 short setup (buy-side swept), +1 long setup (sell-side swept)
		private string setMod = "";
		private double sweepExt = double.NaN, legOpp = double.NaN, mssLvl = double.NaN;
		private int sweepBar, mssPivBar, mssBar;
		private bool mssOk;
		private double fvgTop = double.NaN, fvgBot = double.NaN;
		private int fvgBar, confBar;
		private double postHi = double.NaN, postLo = double.NaN;

		// order / trade state
		private bool orderLive, ordShort, inTrade, fillPending, partialDone, hasPartialLeg, lastLoss;
		private string ordMod = "", curMod = "", tgtName = "";
		private string sigA = "", sigB = "";
		private double stopPx = double.NaN, tgtPx = double.NaN, riskPx = double.NaN, entryPx = double.NaN, appliedStop = double.NaN;
		private int ordQty, entryQty;
		private double netAtEntry, peakBal, peakEq, dayStartEq;
		private bool ddHit, ddLocked, dayLocked;
		private DateTime ddTime;

		// NY trend mode
		private bool trendMode;
		private int tSwitchBar, tFvgBar;
		private double tFvgTop = double.NaN, tFvgBot = double.NaN, tPostHi = double.NaN, tPostLo = double.NaN;

		// order block = first candle of the first FVG after the sweep
		private int obBar = -1;
		private double obHi = double.NaN, obLo = double.NaN;

		// swings
		private double lastSwL = double.NaN, lastSwH = double.NaN;
		private int lastSwLBar, lastSwHBar;

		// diagnostics
		private int dSweep, dMss, dEmaSide, dBias, dWide, dQty, dOther, dPlaced, dFilled, dExpired, dTrend;

		// drawings
		private int tagN;
		private DateTime kzStartT;
		private double kzHi, kzLo;
		private string kzTag;
		private LiveObj lv1H, lv1L, lv2H, lv2L, lvPDH, lvPDL;
		private readonly List<LiveObj> liveObjs = new List<LiveObj>();
		private readonly List<LiveObj> tradeObjs = new List<LiveObj>();
		private readonly List<string> tradeLabelTags = new List<string>();

		private Brush brAsia, brNY, brRange, brBSL, brSSL, brMSS, brFvgBear, brFvgBull, brOBBear, brOBBull, brEntry, brSL, brTP;

		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "XAUUSD liquidity sweep + MSS + EMA 14 (5m entry, 15m bias), Asia + NY killzones, prop-firm risk rules.";
				Name = "XauSweepMssEma14Prop";
				Calculate = Calculate.OnBarClose;
				EntriesPerDirection = 2;                    // partial leg + runner leg
				EntryHandling = EntryHandling.UniqueEntries;
				IsExitOnSessionCloseStrategy = false;       // the strategy flattens at the end of its own hold windows
				IsFillLimitOnTouch = false;
				MaximumBarsLookBack = MaximumBarsLookBack.Infinite;
				OrderFillResolution = OrderFillResolution.Standard;
				Slippage = 2;
				StartBehavior = StartBehavior.WaitUntilFlat;
				TimeInForce = TimeInForce.Gtc;
				TraceOrders = false;
				RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
				StopTargetHandling = StopTargetHandling.PerEntryExecution;
				BarsRequiredToTrade = 20;
				IsInstantiatedOnEachOptimizationIteration = true;

				// Prop-firm risk
				AccountSize = 100000;
				RiskPct = 0.5;
				RiskAfterLossPct = 0.25;
				DailyLossPct = 3.0;
				MaxDrawdownPct = 8.0;
				StopAtMaxDD = false;
				ProfitTargetPct = 0.0;
				MaxTradesPerSession = 1;
				MaxTradesPerDay = 2;
				QtyStep = 1;

				// Model
				TradeDir = XauTradeDirection.Both;
				SwingStrength = 2;
				MaxBarsToMSS = 18;
				DispBodyAtr = 0.8;
				MinFvgAtr = 0.1;
				EntryZone = XauEntryZone.EmaTouch;
				ZoneEntry = XauZoneEntry.Edge;
				LargeZone = 5.0;
				SlBufAtr = 0.1;
				MinSlAtr = 0.3;
				MaxSlAtr = 4.0;
				TargetMode = XauTargetMode.OppositeLiquidity;
				RewardRisk = 2.0;
				MinTargetRR = 1.5;
				MaxTargetRR = 5.0;
				TargetBufAtr = 0.05;
				ExpiryBars = 24;
				TrendFvg = true;
				TrendBars = 3;
				TrendObBufAtr = 0.0;
				UsePDHL = true;
				PremiumDiscount = false;
				Bias = XauBiasMode.M15Ema;
				EmaLength = 14;
				TradeNeutral = false;
				H1FastEma = 50;
				H1SlowEma = 200;
				DayStartHour = 18;

				// Sessions (New York time, HHMM-HHMM)
				UseAsia = true;
				AsiaKillzone = "2000-2359";
				AsiaHold = "2000-0200";
				AsiaSunday = false;
				AsiaLiquidity = "0700-1600";
				UseNY = true;
				NyKillzone = "0700-1100";
				NyHold = "0700-1330";
				NyLiquidity1 = "2000-2359";
				NyLiquidity2 = "0200-0500";

				// Management
				PartialR = 1.0;
				PartialPct = 50;
				BreakEvenR = 1.0;
				BreakEvenLockR = 0.05;

				// Drawings
				ShowDrawings = true;
				ShowRanges = true;
				ShowOB = true;
				ShowEmas = true;
				ShowDiagnostics = true;

				AddPlot(new Stroke(Brushes.DeepSkyBlue, 2), PlotStyle.Line, "Ema5mEntry");
				AddPlot(new Stroke(Brushes.MediumPurple, 2), PlotStyle.Line, "Ema15mBias");
			}
			else if (State == State.Configure)
			{
				AddDataSeries(BarsPeriodType.Minute, 15);   // BarsArray[1]: bias
				AddDataSeries(BarsPeriodType.Minute, 60);   // BarsArray[2]: optional H1 bias
			}
			else if (State == State.DataLoaded)
			{
				ema5 = EMA(Close, EmaLength);
				ema15 = EMA(Closes[1], EmaLength);
				h1Fast = EMA(Closes[2], H1FastEma);
				h1Slow = EMA(Closes[2], H1SlowEma);
				atrInd = ATR(14);

				try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
				catch { nyTz = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }

				sAsiaKZ = ParseSess(AsiaKillzone);
				sAsiaHold = ParseSess(AsiaHold);
				sAsiaRef = ParseSess(AsiaLiquidity);
				sNyKZ = ParseSess(NyKillzone);
				sNyHold = ParseSess(NyHold);
				sNyRef1 = ParseSess(NyLiquidity1);
				sNyRef2 = ParseSess(NyLiquidity2);

				if (BarsPeriod.BarsPeriodType == BarsPeriodType.Minute)
					barMinutes = BarsPeriod.Value;
				else
					Print(Name + ": use a 5-minute chart (minute bars). Bar times are treated as 5-minute bars.");
				if (BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value != 5)
					Print(Name + ": built for a 5-minute chart; this chart is " + BarsPeriod.Value + " minutes.");

				font = new SimpleFont("Arial", 10);
				fontB = new SimpleFont("Arial", 11) { Bold = true };

				brAsia = Brushes.RoyalBlue;
				brNY = Brushes.DarkOrange;
				brRange = Brushes.SlateGray;
				brBSL = Brushes.Red;
				brSSL = Brushes.LimeGreen;
				brMSS = Brushes.Gold;
				brFvgBear = Brushes.Red;
				brFvgBull = Brushes.LimeGreen;
				brOBBear = Brushes.MediumPurple;
				brOBBull = Brushes.DodgerBlue;
				brEntry = Brushes.Orange;
				brSL = Brushes.Red;
				brTP = Brushes.Lime;

				peakBal = AccountSize;
				peakEq = AccountSize;
				dayStartEq = AccountSize;
			}
		}

		#region Helpers

		private int[] ParseSess(string s)
		{
			// "HHMM-HHMM" -> {start minute, end minute}
			try
			{
				string[] p = s.Trim().Split('-');
				int a = int.Parse(p[0].Trim()), b = int.Parse(p[1].Trim());
				return new[] { (a / 100) * 60 + a % 100, (b / 100) * 60 + b % 100 };
			}
			catch
			{
				Print(Name + ": session '" + s + "' must look like 0700-1100. Session ignored.");
				return new[] { 0, 0 };
			}
		}

		// minute of day m (bar OPEN time, NY) inside [start, end); windows may wrap past midnight
		private static bool InSess(int m, int[] s)
		{
			if (s[0] == s[1]) return false;
			return s[0] < s[1] ? (m >= s[0] && m < s[1]) : (m >= s[0] || m < s[1]);
		}

		private DateTime ToNy(DateTime t)
		{
			return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
		}

		private DateTime BT(int barIdx)
		{
			int ago = CurrentBar - barIdx;
			if (ago < 0) ago = 0;
			if (ago > CurrentBar) ago = CurrentBar;
			return Time[ago];
		}

		private string NewTag(string kind)
		{
			tagN++;
			return "xau_" + kind + "_" + tagN;
		}

		private double Rnd(double p)
		{
			return Instrument.MasterInstrument.RoundToTickSize(p);
		}

		private string Px(double p)
		{
			return Instrument.MasterInstrument.FormatPrice(p);
		}

		private void Txt(string tag, string text, DateTime t, double y, int yOff, Brush br)
		{
			Draw.Text(this, tag, false, text, t, y, yOff, br, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
		}

		private void Badge(string tag, string text, DateTime t, double y, int yOff, Brush bg)
		{
			Draw.Text(this, tag, false, text, t, y, yOff, Brushes.White, fontB, TextAlignment.Center, Brushes.Transparent, bg, 90);
		}

		private void DrawObj(LiveObj o)
		{
			if (o.IsRect)
				Draw.Rectangle(this, o.Tag, false, o.Start, o.P1, Time[0], o.P2, Brushes.Transparent, o.Br, o.Opacity);
			else
				Draw.Line(this, o.Tag, false, o.Start, o.P1, Time[0], o.P1, o.Br, o.Dash, o.Width);
		}

		private LiveObj AddRect(List<LiveObj> list, string kind, DateTime start, double top, double bot, Brush br, int opacity, string label)
		{
			LiveObj o = new LiveObj { IsRect = true, Tag = NewTag(kind), Start = start, P1 = top, P2 = bot, Br = br, Opacity = opacity };
			list.Add(o);
			DrawObj(o);
			if (!string.IsNullOrEmpty(label))
			{
				o.LabelTag = o.Tag + "_t";
				Txt(o.LabelTag, label, start, top, 10, Brushes.Gray);
			}
			return o;
		}

		private LiveObj AddLine(List<LiveObj> list, string kind, DateTime start, double price, Brush br, DashStyleHelper dash, int width)
		{
			LiveObj o = new LiveObj { IsRect = false, Tag = NewTag(kind), Start = start, P1 = price, Br = br, Dash = dash, Width = width };
			list.Add(o);
			DrawObj(o);
			return o;
		}

		// Liquidity line for the current killzone (grey dotted if already taken before the killzone)
		private LiveObj MkLevel(double price, string txt, bool isHigh, bool taken)
		{
			if (!ShowDrawings || double.IsNaN(price)) return null;
			Brush c = taken ? Brushes.Gray : isHigh ? brBSL : brSSL;
			LiveObj l = AddLine(liveObjs, "LV", Time[0], price, c, taken ? DashStyleHelper.Dot : DashStyleHelper.Solid, 1);
			Txt(l.Tag + "_t", txt + (taken ? " (taken)" : ""), Time[0], price, isHigh ? 8 : -8, c);
			return l;
		}

		private void MarkSweep(LiveObj l, bool isHigh, string txt)
		{
			if (!ShowDrawings) return;
			if (l != null)
			{
				l.Dash = DashStyleHelper.Dash;
				DrawObj(l);
			}
			Badge(NewTag("SW"), txt + " swept", Time[0], isHigh ? High[0] : Low[0], isHigh ? 16 : -16, isHigh ? brBSL : brSSL);
		}

		private void UpdateRef(RefLevel r, bool inW, bool drawIt, string title)
		{
			r.SweptHi = false;
			r.SweptLo = false;
			if (inW && !r.PrevIn)
			{
				r.Hi = High[0];
				r.Lo = Low[0];
				r.HiTaken = false;
				r.LoTaken = false;
				r.BoxStart = Time[0];
				r.BoxTag = drawIt ? NewTag("RG") : null;
			}
			else if (inW)
			{
				r.Hi = Math.Max(r.Hi, High[0]);
				r.Lo = Math.Min(r.Lo, Low[0]);
			}
			else
			{
				if (!r.HiTaken && High[0] > r.Hi) { r.HiTaken = true; r.SweptHi = true; }
				if (!r.LoTaken && Low[0] < r.Lo) { r.LoTaken = true; r.SweptLo = true; }
			}
			if (inW && drawIt && r.BoxTag != null)
			{
				Draw.Rectangle(this, r.BoxTag, false, r.BoxStart, r.Hi, Time[0], r.Lo, brRange, brRange, 6);
				Txt(r.BoxTag + "_t", title, r.BoxStart, r.Hi, 10, brRange);
			}
			r.PrevIn = inW;
		}

		private bool IsPivotLow(int k)
		{
			for (int i = 1; i <= k; i++)
				if (!(Low[k] < Low[k + i] && Low[k] <= Low[k - i]))
					return false;
			return true;
		}

		private bool IsPivotHigh(int k)
		{
			for (int i = 1; i <= k; i++)
				if (!(High[k] > High[k + i] && High[k] >= High[k - i]))
					return false;
			return true;
		}

		private int QtyFor(double dist, double riskPctNow, double balance)
		{
			double pv = Instrument.MasterInstrument.PointValue;
			if (dist <= 0 || pv <= 0) return 0;
			double raw = balance * riskPctNow / 100.0 / (dist * pv);
			int step = Math.Max(1, QtyStep);
			return (int)(Math.Floor(raw / step) * step);
		}

		private void DrawOB(int d)
		{
			AddRect(liveObjs, "OB", BT(obBar), obHi, obLo, d < 0 ? brOBBear : brOBBull, 30, d < 0 ? "Bearish OB" : "Bullish OB");
		}

		private void FlattenAll(string why)
		{
			if (Position.MarketPosition == MarketPosition.Long) ExitLong(why, "");
			else if (Position.MarketPosition == MarketPosition.Short) ExitShort(why, "");
			orderLive = false;   // a pending entry is not resubmitted -> NinjaTrader cancels it at the end of this bar
			setDir = 0;
		}

		// (Re)submit the entry: a partial leg (target at +PartialR R) and a runner leg (target at the liquidity).
		// Orders are not "live until cancelled": they are sent again on every bar while the setup is valid,
		// which also re-prices the EMA-touch limit. Not sending them = cancelled at the end of the bar.
		private void SubmitOrders()
		{
			int qA = 0;
			if (PartialR > 0 && ordQty >= 2)
			{
				qA = (int)Math.Floor(ordQty * PartialPct / 100.0);
				qA = Math.Min(Math.Max(qA, 1), ordQty - 1);
			}
			int qB = ordQty - qA;
			hasPartialLeg = qA > 0;
			sigA = ordShort ? "ICT S partial" : "ICT L partial";
			sigB = ordShort ? "ICT S" : "ICT L";
			double ep = Rnd(entryPx);
			double sp = Rnd(stopPx);
			double p1 = Rnd(ordShort ? entryPx - PartialR * riskPx : entryPx + PartialR * riskPx);
			if (hasPartialLeg)
			{
				SetStopLoss(sigA, CalculationMode.Price, sp, false);
				SetProfitTarget(sigA, CalculationMode.Price, p1);
			}
			SetStopLoss(sigB, CalculationMode.Price, sp, false);
			SetProfitTarget(sigB, CalculationMode.Price, Rnd(tgtPx));
			appliedStop = stopPx;
			if (ordShort)
			{
				if (hasPartialLeg) EnterShortLimit(0, false, qA, ep, sigA);
				EnterShortLimit(0, false, qB, ep, sigB);
			}
			else
			{
				if (hasPartialLeg) EnterLongLimit(0, false, qA, ep, sigA);
				EnterLongLimit(0, false, qB, ep, sigB);
			}
		}

		#endregion

		protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
			MarketPosition marketPosition, string orderId, DateTime time)
		{
			if (execution == null || execution.Order == null) return;
			string n = execution.Order.Name;
			if (n.Length > 0 && (n == sigA || n == sigB))
				fillPending = true;   // handled on the bar close, like the TradingView version
		}

		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0) return;
			if (CurrentBars[1] < 1 || CurrentBars[2] < 1) return;
			if (CurrentBar < Math.Max(2 * SwingStrength + 3, TrendBars + 2)) return;

			// ------------------------------------------------------------ Sessions & trade counters
			DateTime nyOpen = ToNy(Time[0]).AddMinutes(-barMinutes);   // bar OPEN time in New York
			int m = nyOpen.Hour * 60 + nyOpen.Minute;

			bool inAsiaKZ = UseAsia && InSess(m, sAsiaKZ);
			bool inNYKZ = UseNY && InSess(m, sNyKZ);
			bool inAsiaHold = InSess(m, sAsiaHold);
			bool inNYHold = InSess(m, sNyHold);
			bool asiaStart = inAsiaKZ && !prevInAsiaKZ;
			bool nyStart = inNYKZ && !prevInNYKZ;
			prevInAsiaKZ = inAsiaKZ;
			prevInNYKZ = inNYKZ;
			DateTime tDate = nyOpen.AddHours(24 - DayStartHour).Date;
			bool newDay = tDate != lastTradeDate;
			lastTradeDate = tDate;

			bool flat = Position.MarketPosition == MarketPosition.Flat;
			double realized = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
			double equity = AccountSize + realized + (flat ? 0 : Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, Close[0]));
			double balance = AccountSize + realized;

			if (asiaStart)
			{
				asiaCount = 0;
				asiaSkip = !AsiaSunday && nyOpen.DayOfWeek == DayOfWeek.Sunday;
			}
			if (nyStart)
				nyCount = 0;
			if (newDay)
			{
				dayCount = 0;
				dayLocked = false;
				dayStartEq = equity;
				if (haveDay)
				{
					p2H = pH; p2L = pL;
					pO = curO; pH = curH; pL = curL; pC = curC;
				}
				curO = Open[0]; curH = High[0]; curL = Low[0]; curC = Close[0];
				haveDay = true;
				pdhTaken = false;
				pdlTaken = false;
			}
			else
			{
				curH = Math.Max(curH, High[0]);
				curL = Math.Min(curL, Low[0]);
				curC = Close[0];
			}

			// limit order filled -> counts toward the session and the daily cap
			if (fillPending)
			{
				fillPending = false;
				if (orderLive)
				{
					dFilled++;
					if (ShowDrawings && !flat)
					{
						bool isL = Position.MarketPosition == MarketPosition.Long;
						Badge(NewTag("FILL"), (isL ? "BUY " : "SELL ") + Px(Position.AveragePrice), Time[0], isL ? Low[0] : High[0], isL ? -18 : 18,
							isL ? Brushes.Green : Brushes.Firebrick);
					}
					orderLive = false;
					setDir = 0;
					curMod = ordMod;
					entryQty = flat ? ordQty : Position.Quantity;
					partialDone = false;
					inTrade = true;
					dayCount++;
					if (ordMod == "ASIA") asiaCount++;
					else nyCount++;
				}
			}
			// position fully closed -> was it a loss? (all partial exits counted together)
			if (inTrade && flat)
			{
				inTrade = false;
				lastLoss = realized - netAtEntry < 0;
			}
			peakBal = Math.Max(peakBal, balance);
			double riskNow = RiskAfterLossPct > 0 && lastLoss && balance < peakBal ? Math.Min(RiskPct, RiskAfterLossPct) : RiskPct;
			bool targetHit = ProfitTargetPct > 0 && realized >= AccountSize * ProfitTargetPct / 100.0;

			// prop-firm guards: daily loss limit and max drawdown
			if (!dayLocked && dayStartEq > 0 && equity <= dayStartEq * (1 - DailyLossPct / 100.0))
			{
				dayLocked = true;
				FlattenAll("Daily loss limit");
				if (ShowDrawings)
					Badge(NewTag("DL"), "Daily loss limit " + DailyLossPct + "% - no more trades today", Time[0], High[0], 30, Brushes.DarkRed);
			}
			peakEq = Math.Max(peakEq, equity);
			if (!ddHit && peakEq > 0 && (peakEq - equity) / peakEq * 100.0 >= MaxDrawdownPct)
			{
				ddHit = true;
				ddTime = nyOpen;
				if (StopAtMaxDD) ddLocked = true;
				if (ShowDrawings)
					Badge(NewTag("DD"), "Max drawdown " + MaxDrawdownPct + "% reached" + (StopAtMaxDD ? " - trading stopped" : ""), Time[0], High[0], 30, Brushes.Purple);
			}
			if (ddLocked && !flat)
				FlattenAll("Max drawdown");

			bool dayOk = dayCount < MaxTradesPerDay && !dayLocked && !ddLocked;
			bool asiaOk = inAsiaKZ && !asiaSkip && asiaCount < MaxTradesPerSession && dayOk && !targetHit;
			bool nyOk = inNYKZ && nyCount < MaxTradesPerSession && dayOk && !targetHit;

			// ------------------------------------------------------------ Liquidity
			UpdateRef(refAsia, InSess(m, sAsiaRef), ShowDrawings && ShowRanges && UseAsia, "NY session");
			UpdateRef(refN1, InSess(m, sNyRef1), ShowDrawings && ShowRanges && UseNY, "Asia range");
			UpdateRef(refN2, InSess(m, sNyRef2), ShowDrawings && ShowRanges && UseNY, "London range");

			bool pdhSw = false, pdlSw = false;
			if (!pdhTaken && High[0] > pH) { pdhTaken = true; pdhSw = true; }
			if (!pdlTaken && Low[0] < pL) { pdlTaken = true; pdlSw = true; }

			bool bslSweep = (asiaOk && (refAsia.SweptHi || (UsePDHL && pdhSw))) || (nyOk && (refN1.SweptHi || refN2.SweptHi || (UsePDHL && pdhSw)));
			bool sslSweep = (asiaOk && (refAsia.SweptLo || (UsePDHL && pdlSw))) || (nyOk && (refN1.SweptLo || refN2.SweptLo || (UsePDHL && pdlSw)));

			// ------------------------------------------------------------ Bias
			// Closes[1][0] = the last CLOSED 15-minute candle (the primary 5m series is processed first on equal times)
			double c15 = Closes[1][0], e15 = ema15[0];
			int emaBias = c15 > e15 ? 1 : c15 < e15 ? -1 : 0;
			double dMid = (pH + pL) / 2;
			int dailyBias = pC > p2H || (pC > pO && pC > dMid) ? 1 : pC < p2L || (pC < pO && pC < dMid) ? -1 : 0;
			int h1Bias = h1Fast[0] > h1Slow[0] ? 1 : h1Fast[0] < h1Slow[0] ? -1 : 0;
			int biasNow = Bias == XauBiasMode.M15Ema ? emaBias : Bias == XauBiasMode.Daily ? dailyBias : Bias == XauBiasMode.H1Ema ? h1Bias : 0;
			string biasTxt = Bias == XauBiasMode.Off ? "bias off"
				: Bias == XauBiasMode.M15Ema ? ("M15 EMA" + EmaLength + (biasNow > 0 ? ": price above -> BUY only" : biasNow < 0 ? ": price below -> SELL only" : ": on the EMA -> no trade"))
				: biasNow > 0 ? "bias BULLISH" : biasNow < 0 ? "bias BEARISH" : "bias NEUTRAL";
			bool emaEntry = EntryZone == XauEntryZone.EmaTouch;
			if (ShowEmas)
			{
				if (emaEntry) Values[0][0] = ema5[0];
				if (Bias == XauBiasMode.M15Ema) Values[1][0] = e15;
			}

			// ------------------------------------------------------------ Killzone drawings
			bool inAnyKZ = inAsiaKZ || inNYKZ;
			if (asiaStart || nyStart)
			{
				kzHi = High[0];
				kzLo = Low[0];
				kzStartT = Time[0];
				liveObjs.Clear();
				kzTag = null;
				if (ShowDrawings)
				{
					kzTag = NewTag("KZ");
					if (asiaStart)
					{
						lv1H = MkLevel(refAsia.Hi, "NY H", true, refAsia.TakenHiBefore);
						lv1L = MkLevel(refAsia.Lo, "NY L", false, refAsia.TakenLoBefore);
						lv2H = null;
						lv2L = null;
					}
					else
					{
						lv1H = MkLevel(refN1.Hi, "Asia H", true, refN1.TakenHiBefore);
						lv1L = MkLevel(refN1.Lo, "Asia L", false, refN1.TakenLoBefore);
						lv2H = MkLevel(refN2.Hi, "London H", true, refN2.TakenHiBefore);
						lv2L = MkLevel(refN2.Lo, "London L", false, refN2.TakenLoBefore);
					}
					lvPDH = UsePDHL ? MkLevel(pH, "PDH", true, pdhTaken && !pdhSw) : null;
					lvPDL = UsePDHL ? MkLevel(pL, "PDL", false, pdlTaken && !pdlSw) : null;
				}
			}
			else if (inAnyKZ)
			{
				kzHi = Math.Max(kzHi, High[0]);
				kzLo = Math.Min(kzLo, Low[0]);
			}

			if (ShowDrawings && inAnyKZ && kzTag != null)
			{
				Draw.Rectangle(this, kzTag, false, kzStartT, kzHi, Time[0], kzLo, Brushes.Transparent, inAsiaKZ ? brAsia : brNY, 8);
				Txt(kzTag + "_t", (inAsiaKZ ? "ASIA KILLZONE  |  " : "NY KILLZONE  |  ") + biasTxt, kzStartT, kzHi, 14, Brushes.Gray);
				foreach (LiveObj o in liveObjs)
					DrawObj(o);
			}

			// sweep markers (every level taken inside a killzone)
			if (inAsiaKZ)
			{
				if (refAsia.SweptHi) MarkSweep(lv1H, true, "NY H");
				if (refAsia.SweptLo) MarkSweep(lv1L, false, "NY L");
			}
			if (inNYKZ)
			{
				if (refN1.SweptHi) MarkSweep(lv1H, true, "Asia H");
				if (refN1.SweptLo) MarkSweep(lv1L, false, "Asia L");
				if (refN2.SweptHi) MarkSweep(lv2H, true, "London H");
				if (refN2.SweptLo) MarkSweep(lv2L, false, "London L");
			}
			if (inAnyKZ && UsePDHL)
			{
				if (pdhSw) MarkSweep(lvPDH, true, "PDH");
				if (pdlSw) MarkSweep(lvPDL, false, "PDL");
			}

			// ------------------------------------------------------------ Structure
			double atr = atrInd[0];
			int k = SwingStrength;
			if (IsPivotLow(k)) { lastSwL = Low[k]; lastSwLBar = CurrentBar - k; }
			if (IsPivotHigh(k)) { lastSwH = High[k]; lastSwHBar = CurrentBar - k; }

			bool bearFvg = Low[2] > High[0] && (Low[2] - High[0]) >= MinFvgAtr * atr && Close[1] < Open[1] && Math.Abs(Close[1] - Open[1]) >= DispBodyAtr * atr;
			bool bullFvg = High[2] < Low[0] && (Low[0] - High[2]) >= MinFvgAtr * atr && Close[1] > Open[1] && Math.Abs(Close[1] - Open[1]) >= DispBodyAtr * atr;
			bool obEntry = EntryZone == XauEntryZone.OrderBlock;

			// ------------------------------------------------------------ Model
			// 1) cancel an unfilled limit: expired, target reached first, or killzone over
			if (orderLive && flat)
			{
				bool kzOn = ordMod == "ASIA" ? inAsiaKZ : inNYKZ;
				bool ranAway = ordShort ? Low[0] <= tgtPx : High[0] >= tgtPx;
				if (CurrentBar - confBar > ExpiryBars || ranAway || !kzOn || targetHit || dayLocked || ddLocked)
				{
					orderLive = false;   // not resubmitted -> cancelled at the end of this bar
					setDir = 0;
					dExpired++;
				}
			}

			// order block: first FVG of the setup -> its first candle (2 bars ago) is the OB
			if (setDir != 0 && flat && obBar < 0 && CurrentBar - 2 >= sweepBar && (setDir < 0 ? bearFvg : bullFvg))
			{
				obBar = CurrentBar - 2;
				obHi = High[2];
				obLo = Low[2];
				if (ShowDrawings && mssOk && (ShowOB || obEntry))   // before the MSS it is drawn on the MSS candle
					DrawOB(setDir);
			}

			// 2) progress an armed setup (before arming, so the sweep bar itself is not used for MSS)
			if (setDir != 0 && !orderLive && CurrentBar > sweepBar)
			{
				if (fvgBar > 0)
				{
					postHi = double.IsNaN(postHi) ? High[0] : Math.Max(postHi, High[0]);
					postLo = double.IsNaN(postLo) ? Low[0] : Math.Min(postLo, Low[0]);
				}
				if (!mssOk && (setDir < 0 ? High[0] > sweepExt : Low[0] < sweepExt))
				{
					obBar = -1;   // new extreme before the MSS -> the OB comes from the next FVG
					obHi = double.NaN;
					obLo = double.NaN;
				}
				if (setDir < 0)
				{
					sweepExt = Math.Max(sweepExt, High[0]);
					legOpp = Math.Min(legOpp, Low[0]);
				}
				else
				{
					sweepExt = Math.Min(sweepExt, Low[0]);
					legOpp = Math.Max(legOpp, High[0]);
				}
				// FVG in the displacement leg: up to the MSS bar, or the bar right after it
				bool canFvg = CurrentBar - 2 >= sweepBar && (!mssOk || (CurrentBar == mssBar + 1 && fvgBar == 0));
				if (canFvg && (setDir < 0 ? bearFvg : bullFvg))
				{
					fvgTop = setDir < 0 ? Low[2] : Low[0];
					fvgBot = setDir < 0 ? High[0] : High[2];
					fvgBar = CurrentBar;
					postHi = double.NaN;
					postLo = double.NaN;
					if (ShowDrawings)
						AddRect(liveObjs, "FVG", Time[2], fvgTop, fvgBot, setDir < 0 ? brFvgBear : brFvgBull, 25, setDir < 0 ? "Bearish FVG" : "Bullish FVG");
				}
				if (!mssOk)
				{
					if (setDir < 0 ? Close[0] < mssLvl : Close[0] > mssLvl)
					{
						mssOk = true;
						mssBar = CurrentBar;
						dMss++;
						if (ShowDrawings)
						{
							string mt = NewTag("MSS");
							Draw.Line(this, mt, false, BT(mssPivBar), mssLvl, Time[0], mssLvl, brMSS, DashStyleHelper.Solid, 2);
							Txt(mt + "_t", "MSS", BT(mssPivBar), mssLvl, setDir < 0 ? -10 : 10, brMSS);
							if ((ShowOB || obEntry) && obBar >= 0)
								DrawOB(setDir);
						}
					}
					else if (CurrentBar - sweepBar >= MaxBarsToMSS)
						setDir = 0;
				}
				if (setDir != 0 && mssOk && fvgBar == 0 && CurrentBar > mssBar + 1 && !emaEntry)
					setDir = 0;   // FVG / OB entry: MSS without displacement FVG -> no trade
			}

			// 3) arm a new setup on a fresh liquidity sweep
			bool armShort = bslSweep && !sslSweep && !double.IsNaN(lastSwL) && TradeDir != XauTradeDirection.LongOnly;
			bool armLong = sslSweep && !bslSweep && !double.IsNaN(lastSwH) && TradeDir != XauTradeDirection.ShortOnly;
			if (flat && !orderLive && (armShort || armLong))
			{
				setDir = armShort ? -1 : 1;
				sweepExt = armShort ? High[0] : Low[0];
				legOpp = armShort ? Low[0] : High[0];
				mssLvl = armShort ? lastSwL : lastSwH;
				mssPivBar = armShort ? lastSwLBar : lastSwHBar;
				setMod = inNYKZ ? "NY" : "ASIA";
				sweepBar = CurrentBar;
				dSweep++;
				obBar = -1;
				obHi = double.NaN;
				obLo = double.NaN;
				mssOk = false;
				mssBar = 0;
				trendMode = false;
				tFvgBar = 0;
				fvgBar = 0;
				fvgTop = double.NaN;
				fvgBot = double.NaN;
				postHi = double.NaN;
				postLo = double.NaN;
			}

			// 4) place the limit order once sweep + MSS (+ FVG for FVG/OB entries) are in.
			//    EMA touch: placed on the MSS candle's close, then re-priced to the EMA every bar until filled.
			double emaLine = ema5[0];

			// NY trend mode. Continuous move: TrendBars closes in a row lower (sell) / higher (buy),
			// close below a falling EMA (sell) / above a rising EMA (buy).
			bool runDn = true, runUp = true;
			for (int ti = 0; ti < TrendBars; ti++)
			{
				if (Close[ti] >= Close[ti + 1]) runDn = false;
				if (Close[ti] <= Close[ti + 1]) runUp = false;
			}
			bool trendDn = runDn && Close[0] < emaLine && emaLine < ema5[1];
			bool trendUp = runUp && Close[0] > emaLine && emaLine > ema5[1];
			// latest displacement FVG since the sweep
			if (setDir != 0 && emaEntry && TrendFvg && !trendMode)
			{
				if (CurrentBar - 2 >= sweepBar && (setDir < 0 ? bearFvg : bullFvg))
				{
					tFvgTop = setDir < 0 ? Low[2] : Low[0];
					tFvgBot = setDir < 0 ? High[0] : High[2];
					tFvgBar = CurrentBar;
					tPostHi = double.NaN;
					tPostLo = double.NaN;
				}
			}
			if (setDir != 0 && tFvgBar > 0 && CurrentBar > tFvgBar)
			{
				tPostHi = double.IsNaN(tPostHi) ? High[0] : Math.Max(tPostHi, High[0]);
				tPostLo = double.IsNaN(tPostLo) ? Low[0] : Math.Min(tPostLo, Low[0]);
			}
			// switch: NY setup, after the MSS, price still moving (no EMA pullback yet) and an FVG exists
			if (setDir != 0 && emaEntry && TrendFvg && !trendMode && mssOk && setMod == "NY" && tFvgBar > 0 && flat
				&& CurrentBar - mssBar <= ExpiryBars && (setDir < 0 ? trendDn : trendUp))
			{
				trendMode = true;
				tSwitchBar = CurrentBar;
				dTrend++;
				if (ShowDrawings)
				{
					if (tFvgBar != fvgBar)
						AddRect(liveObjs, "TFVG", BT(tFvgBar - 2), tFvgTop, tFvgBot, setDir < 0 ? brFvgBear : brFvgBull, 25, "FVG (trend entry)");
					if (!ShowOB && obBar >= 0)   // the first OB is already drawn when OB marking is on
						AddRect(liveObjs, "OBS", BT(obBar), obHi, obLo, setDir < 0 ? brOBBear : brOBBull, 30, "OB (stop)");
				}
			}

			bool submitted = false;
			if (setDir != 0 && flat && mssOk && (emaEntry || (fvgBar > 0 && !orderLive)))
			{
				bool isShort = setDir < 0;
				bool firstPlace = !orderLive;
				int cBar = trendMode ? tSwitchBar : emaEntry ? mssBar : fvgBar;
				bool useEma = emaEntry && !trendMode;
				// EMA entry: the MSS candle must close on the trade side of the EMA
				bool emaSideOk = !emaEntry || CurrentBar != mssBar || (isShort ? Close[0] < emaLine : Close[0] > emaLine);
				// entry zone: EMA, FVG, or order block (deeper, better price, fewer fills)
				double zTop = trendMode ? tFvgTop : obEntry ? obHi : fvgTop;
				double zBot = trendMode ? tFvgBot : obEntry ? obLo : fvgBot;
				// large zone (> LargeZone in price, e.g. $5) -> 50% (CE / mean threshold), else the chosen mode
				bool useCE = !useEma && (ZoneEntry != XauZoneEntry.Edge || (LargeZone > 0 && zTop - zBot > LargeZone));
				double entry = useEma ? emaLine : useCE ? (zTop + zBot) / 2 : (isShort ? zBot : zTop);
				double sl = isShort ? sweepExt + SlBufAtr * atr : sweepExt - SlBufAtr * atr;
				if (trendMode && obBar >= 0)   // trend FVG entry: stop at the FIRST order block high (sell) / low (buy)
					sl = isShort ? obHi + TrendObBufAtr * atr : obLo - TrendObBufAtr * atr;
				double risk = isShort ? sl - entry : entry - sl;
				if (risk > 0 && risk < MinSlAtr * atr)
				{
					risk = MinSlAtr * atr;
					sl = isShort ? entry + risk : entry - risk;
				}
				// final target: nearest untaken opposite liquidity (>= MinTargetRR, capped), else fixed R:R
				double tp = isShort ? entry - RewardRisk * risk : entry + RewardRisk * risk;
				string tName = RewardRisk + "R";
				if (TargetMode == XauTargetMode.OppositeLiquidity && risk > 0)
				{
					bool isA = setMod == "ASIA";
					double[] cP = isA ? new[] { refAsia.Hi, refAsia.Lo, pH, pL } : new[] { refN1.Hi, refN1.Lo, refN2.Hi, refN2.Lo, pH, pL };
					bool[] cOpen = isA
						? new[] { !refAsia.HiTaken, !refAsia.LoTaken, UsePDHL && !pdhTaken, UsePDHL && !pdlTaken }
						: new[] { !refN1.HiTaken, !refN1.LoTaken, !refN2.HiTaken, !refN2.LoTaken, UsePDHL && !pdhTaken, UsePDHL && !pdlTaken };
					string[] cName = isA ? new[] { "NY H", "NY L", "PDH", "PDL" } : new[] { "Asia H", "Asia L", "London H", "London L", "PDH", "PDL" };
					double best = double.NaN;
					string bestName = "";
					for (int i = 0; i < cP.Length; i++)
					{
						double lvl = cP[i];
						bool candHigh = i % 2 == 0;
						if (cOpen[i] && !double.IsNaN(lvl) && (isShort ? (!candHigh && lvl < entry) : (candHigh && lvl > entry)))
						{
							double tgt = isShort ? lvl + TargetBufAtr * atr : lvl - TargetBufAtr * atr;
							if (Math.Abs(tgt - entry) / risk >= MinTargetRR && (double.IsNaN(best) || (isShort ? tgt > best : tgt < best)))
							{
								best = tgt;
								bestName = cName[i];
							}
						}
					}
					if (!double.IsNaN(best))
					{
						double capTp = isShort ? entry - MaxTargetRR * risk : entry + MaxTargetRR * risk;
						if (isShort ? best < capTp : best > capTp)
						{
							best = capTp;
							bestName += " capped";
						}
						tp = best;
						tName = bestName + " " + (Math.Abs(best - entry) / risk).ToString("0.0") + "R";
					}
				}
				double eqm = (sweepExt + legOpp) / 2;
				bool pdOk = !PremiumDiscount || (isShort ? entry >= eqm : entry <= eqm);
				bool biasOk = Bias == XauBiasMode.Off || (biasNow == 0 ? (Bias == XauBiasMode.Daily && TradeNeutral) : (isShort ? biasNow < 0 : biasNow > 0));
				bool untouched = trendMode
					? (isShort ? (double.IsNaN(tPostHi) || tPostHi < entry) && (double.IsNaN(tPostLo) || tPostLo > tp)
					           : (double.IsNaN(tPostLo) || tPostLo > entry) && (double.IsNaN(tPostHi) || tPostHi < tp))
					: emaEntry || (isShort ? (double.IsNaN(postHi) || postHi < entry) && (double.IsNaN(postLo) || postLo > tp)
					                       : (double.IsNaN(postLo) || postLo > entry) && (double.IsNaN(postHi) || postHi < tp));
				bool priceOk = isShort ? Close[0] < entry : Close[0] > entry;
				int q = risk > 0 ? QtyFor(risk, riskNow, balance) : 0;
				bool kzOn = setMod == "ASIA" ? asiaOk : nyOk;
				if (!double.IsNaN(entry) && emaSideOk && risk > 0 && risk <= MaxSlAtr * atr && pdOk && biasOk && untouched && priceOk && q > 0 && kzOn
					&& CurrentBar - cBar <= ExpiryBars)
				{
					if (firstPlace)
					{
						dPlaced++;
						netAtEntry = realized;
					}
					orderLive = true;
					ordShort = isShort;
					ordQty = q;
					confBar = cBar;
					ordMod = setMod;
					entryPx = entry;
					stopPx = sl;
					tgtPx = tp;
					riskPx = risk;
					tgtName = tName;
					SubmitOrders();   // same signal names -> the working order is re-priced
					submitted = true;
					if (ShowDrawings)
					{
						double pp = isShort ? entry - PartialR * risk : entry + PartialR * risk;
						string eTxt = (isShort ? "SELL limit " : "BUY limit ")
							+ (useEma ? "EMA" + EmaLength + " touch " : (trendMode ? "FVG trend " : obEntry ? "OB " : "FVG ") + (useCE ? "50% " : "edge "))
							+ Px(Rnd(entry));
						string sTxt = "SL " + (trendMode && obBar >= 0 ? (isShort ? "OB high " : "OB low ") : "") + Px(Rnd(sl));
						string tTxt = "TP " + tName + " " + Px(Rnd(tp));
						string pTxt = "Partial " + PartialPct + "% at " + PartialR + "R, SL to BE";
						double[] prices = { entry, sl, tp, pp };
						string[] texts = { eTxt, sTxt, tTxt, pTxt };
						Brush[] brs = { brEntry, brSL, brTP, brTP };
						int nLines = PartialR > 0 ? 4 : 3;
						if (firstPlace)
						{
							tradeObjs.Clear();
							tradeLabelTags.Clear();
							for (int i = 0; i < nLines; i++)
							{
								LiveObj o = AddLine(tradeObjs, "TR", BT(cBar), prices[i], brs[i], i == 3 ? DashStyleHelper.Dot : DashStyleHelper.Solid, i == 0 ? 2 : 1);
								tradeLabelTags.Add(o.Tag + "_t");
							}
						}
						// EMA entry re-priced: move the lines and labels with it
						for (int i = 0; i < Math.Min(tradeObjs.Count, nLines); i++)
						{
							tradeObjs[i].P1 = prices[i];
							DrawObj(tradeObjs[i]);
							bool above = (i == 1) == isShort;   // SL above a sell / below a buy
							Txt(tradeLabelTags[i], texts[i], BT(cBar), prices[i], above ? 8 : -8, brs[i]);
						}
					}
				}
				else
				{
					// diagnostics: first reason the setup was dropped
					if (!emaSideOk) dEmaSide++;
					else if (!biasOk) dBias++;
					else if (!(risk > 0 && risk <= MaxSlAtr * atr)) dWide++;
					else if (q <= 0) dQty++;
					else if (orderLive) dExpired++;
					else dOther++;
					orderLive = false;   // not resubmitted -> cancelled at the end of this bar
					setDir = 0;
				}
			}
			// FVG / OB limit placed earlier: keep it working
			if (orderLive && flat && !submitted)
				SubmitOrders();

			// 5) manage the open position
			flat = Position.MarketPosition == MarketPosition.Flat;
			if (!flat)
			{
				bool isLong = Position.MarketPosition == MarketPosition.Long;
				double avg = Position.AveragePrice;
				if (PartialR > 0 && !partialDone && entryQty > 0 && Position.Quantity < entryQty)
				{
					partialDone = true;   // partial target filled -> stop to break-even
					stopPx = isLong ? avg + BreakEvenLockR * riskPx : avg - BreakEvenLockR * riskPx;
				}
				if (!partialDone)
					entryQty = Math.Max(entryQty, Position.Quantity);
				if (BreakEvenR > 0 && !double.IsNaN(riskPx))
				{
					if (isLong && stopPx < avg && High[0] >= avg + BreakEvenR * riskPx)
						stopPx = avg + BreakEvenLockR * riskPx;
					if (!isLong && stopPx > avg && Low[0] <= avg - BreakEvenR * riskPx)
						stopPx = avg - BreakEvenLockR * riskPx;
				}
				if (stopPx != appliedStop)
				{
					if (hasPartialLeg && !partialDone)
						SetStopLoss(sigA, CalculationMode.Price, Rnd(stopPx), false);
					SetStopLoss(sigB, CalculationMode.Price, Rnd(stopPx), false);
					appliedStop = stopPx;
				}
				bool holdOk = curMod == "ASIA" ? inAsiaHold : inNYHold;
				if (!holdOk)
				{
					if (isLong) ExitLong("Session end", "");
					else ExitShort("Session end", "");
				}
			}

			// trade lines follow the order/position and stop when it is gone
			if (ShowDrawings && (orderLive || !flat))
				foreach (LiveObj o in tradeObjs)
					DrawObj(o);

			// ------------------------------------------------------------ Diagnostics panel
			if (ShowDiagnostics && (State == State.Realtime || CurrentBar >= Count - 2))
			{
				bool tfOk = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value == 5;
				StringBuilder sb = new StringBuilder();
				sb.AppendLine("Diagnostics");
				sb.AppendLine("Chart timeframe: " + BarsPeriod.Value + " " + BarsPeriod.BarsPeriodType + (tfOk ? "  OK" : "  -> use 5 Minute"));
				sb.AppendLine("Point value: " + Instrument.MasterInstrument.PointValue);
				sb.AppendLine("Liquidity sweeps: " + dSweep);
				sb.AppendLine("MSS confirmed: " + dMss);
				sb.AppendLine("Skip: MSS not beyond EMA: " + dEmaSide);
				sb.AppendLine("Skip: bias: " + dBias);
				sb.AppendLine("Skip: stop > max SL: " + dWide);
				sb.AppendLine("Skip: size rounds to 0: " + dQty + (dQty > 0 ? "  (use MGC or a bigger account)" : ""));
				sb.AppendLine("Skip: other: " + dOther);
				sb.AppendLine("Orders placed: " + dPlaced);
				sb.AppendLine("Filled (trades): " + dFilled);
				sb.AppendLine("No EMA touch / cancelled: " + dExpired);
				sb.AppendLine("NY trend -> FVG entry: " + dTrend);
				sb.Append("Max drawdown: " + (ddHit ? "hit " + ddTime.ToString("yyyy-MM-dd") + (StopAtMaxDD ? " (stopped)" : "") : "not hit"));
				Draw.TextFixed(this, "xau_diag", sb.ToString(), TextPosition.TopRight, Brushes.White, font, Brushes.DimGray, Brushes.Black, 80);
			}
		}

		#region Properties

		// ---------------- Prop-firm risk
		[NinjaScriptProperty]
		[Range(1000, double.MaxValue)]
		[Display(Name = "Account size ($)", Order = 1, GroupName = "1. Prop-firm risk")]
		public double AccountSize { get; set; }

		[NinjaScriptProperty]
		[Range(0.05, 5.0)]
		[Display(Name = "Risk per trade (% of balance)", Order = 2, GroupName = "1. Prop-firm risk")]
		public double RiskPct { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 5.0)]
		[Display(Name = "Risk after a losing trade % (0 = off)", Description = "Used after a losing trade until a win or a new balance high.", Order = 3, GroupName = "1. Prop-firm risk")]
		public double RiskAfterLossPct { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 100.0)]
		[Display(Name = "Daily loss limit % (stop for the day)", Order = 4, GroupName = "1. Prop-firm risk")]
		public double DailyLossPct { get; set; }

		[NinjaScriptProperty]
		[Range(1.0, 100.0)]
		[Display(Name = "Max drawdown %", Order = 5, GroupName = "1. Prop-firm risk")]
		public double MaxDrawdownPct { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Stop trading for good after max drawdown", Description = "Prop rule. OFF = keep trading in the backtest so every entry stays visible; the panel still shows when the max drawdown was reached.", Order = 6, GroupName = "1. Prop-firm risk")]
		public bool StopAtMaxDD { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 100.0)]
		[Display(Name = "Profit target % (0 = off)", Order = 7, GroupName = "1. Prop-firm risk")]
		public double ProfitTargetPct { get; set; }

		[NinjaScriptProperty]
		[Range(1, 3)]
		[Display(Name = "Max trades per session", Order = 8, GroupName = "1. Prop-firm risk")]
		public int MaxTradesPerSession { get; set; }

		[NinjaScriptProperty]
		[Range(1, 6)]
		[Display(Name = "Max trades per day", Order = 9, GroupName = "1. Prop-firm risk")]
		public int MaxTradesPerDay { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Quantity step (contracts / units)", Order = 10, GroupName = "1. Prop-firm risk")]
		public int QtyStep { get; set; }

		// ---------------- Model
		[NinjaScriptProperty]
		[Display(Name = "Trade direction", Order = 1, GroupName = "2. Sweep + MSS + EMA model")]
		public XauTradeDirection TradeDir { get; set; }

		[NinjaScriptProperty]
		[Range(1, 10)]
		[Display(Name = "Swing strength (bars each side)", Order = 2, GroupName = "2. Sweep + MSS + EMA model")]
		public int SwingStrength { get; set; }

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "Max bars from sweep to MSS", Description = "18 x 5m = 1.5 h", Order = 3, GroupName = "2. Sweep + MSS + EMA model")]
		public int MaxBarsToMSS { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Displacement candle body (ATR x)", Order = 4, GroupName = "2. Sweep + MSS + EMA model")]
		public double DispBodyAtr { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Min FVG size (ATR x)", Order = 5, GroupName = "2. Sweep + MSS + EMA model")]
		public double MinFvgAtr { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Entry zone", Description = "EmaTouch = after the MSS a limit sits on the EMA and fills on the pullback (no FVG needed). Fvg / OrderBlock = limit in the displacement FVG or the order block (FVG required).", Order = 6, GroupName = "2. Sweep + MSS + EMA model")]
		public XauEntryZone EntryZone { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Entry inside the zone", Order = 7, GroupName = "2. Sweep + MSS + EMA model")]
		public XauZoneEntry ZoneEntry { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 1000.0)]
		[Display(Name = "Zone larger than this ($) -> enter at 50% (0 = off)", Order = 8, GroupName = "2. Sweep + MSS + EMA model")]
		public double LargeZone { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "SL buffer beyond sweep (ATR x)", Order = 9, GroupName = "2. Sweep + MSS + EMA model")]
		public double SlBufAtr { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Min SL distance (ATR x)", Order = 10, GroupName = "2. Sweep + MSS + EMA model")]
		public double MinSlAtr { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 50.0)]
		[Display(Name = "Max SL distance (ATR x)", Order = 11, GroupName = "2. Sweep + MSS + EMA model")]
		public double MaxSlAtr { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Final target", Order = 12, GroupName = "2. Sweep + MSS + EMA model")]
		public XauTargetMode TargetMode { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 20.0)]
		[Display(Name = "Fixed reward:risk (also the fallback)", Order = 13, GroupName = "2. Sweep + MSS + EMA model")]
		public double RewardRisk { get; set; }

		[NinjaScriptProperty]
		[Range(0.5, 20.0)]
		[Display(Name = "Liquidity target: min reward:risk", Order = 14, GroupName = "2. Sweep + MSS + EMA model")]
		public double MinTargetRR { get; set; }

		[NinjaScriptProperty]
		[Range(1.0, 50.0)]
		[Display(Name = "Liquidity target: cap at reward:risk", Order = 15, GroupName = "2. Sweep + MSS + EMA model")]
		public double MaxTargetRR { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Liquidity target: exit before the level (ATR x)", Order = 16, GroupName = "2. Sweep + MSS + EMA model")]
		public double TargetBufAtr { get; set; }

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "Cancel unfilled limit after N bars", Description = "24 x 5m = 2 h", Order = 17, GroupName = "2. Sweep + MSS + EMA model")]
		public int ExpiryBars { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "NY: FVG entry + OB stop when price moves continuously", Description = "EMA-touch entry only. In the NY killzone, if price keeps falling (sell) / rising (buy) after the MSS instead of pulling back to the EMA, the order moves to the latest displacement FVG and the stop goes to the high (sell) / low (buy) of the FIRST order block = the first candle of the first FVG after the sweep.", Order = 18, GroupName = "2. Sweep + MSS + EMA model")]
		public bool TrendFvg { get; set; }

		[NinjaScriptProperty]
		[Range(1, 20)]
		[Display(Name = "Continuous move = N closes in a row", Order = 19, GroupName = "2. Sweep + MSS + EMA model")]
		public int TrendBars { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Trend FVG entry: stop buffer beyond the first OB (ATR x)", Order = 20, GroupName = "2. Sweep + MSS + EMA model")]
		public double TrendObBufAtr { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Previous-day high/low as liquidity", Order = 21, GroupName = "2. Sweep + MSS + EMA model")]
		public bool UsePDHL { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Premium/discount filter", Order = 22, GroupName = "2. Sweep + MSS + EMA model")]
		public bool PremiumDiscount { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Bias filter", Description = "M15Ema: last closed 15-minute candle above its EMA = buy trades only, below = sell trades only.", Order = 23, GroupName = "2. Sweep + MSS + EMA model")]
		public XauBiasMode Bias { get; set; }

		[NinjaScriptProperty]
		[Range(1, 500)]
		[Display(Name = "EMA length (15m bias + 5m EMA-touch entry)", Order = 24, GroupName = "2. Sweep + MSS + EMA model")]
		public int EmaLength { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Daily bias neutral: trade both directions", Order = 25, GroupName = "2. Sweep + MSS + EMA model")]
		public bool TradeNeutral { get; set; }

		[NinjaScriptProperty]
		[Range(1, 1000)]
		[Display(Name = "H1 bias fast EMA", Order = 26, GroupName = "2. Sweep + MSS + EMA model")]
		public int H1FastEma { get; set; }

		[NinjaScriptProperty]
		[Range(1, 1000)]
		[Display(Name = "H1 bias slow EMA", Order = 27, GroupName = "2. Sweep + MSS + EMA model")]
		public int H1SlowEma { get; set; }

		[NinjaScriptProperty]
		[Range(0, 23)]
		[Display(Name = "Trading day starts at (NY hour)", Description = "18 for CME gold futures (MGC / GC), 17 for most forex XAUUSD feeds. Sets the previous-day high/low and the daily trade cap.", Order = 28, GroupName = "2. Sweep + MSS + EMA model")]
		public int DayStartHour { get; set; }

		// ---------------- Sessions
		[NinjaScriptProperty]
		[Display(Name = "Enable Asia session", Order = 1, GroupName = "3. Asia killzone (NY time)")]
		public bool UseAsia { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Killzone (HHMM-HHMM)", Order = 2, GroupName = "3. Asia killzone (NY time)")]
		public string AsiaKillzone { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Hold window (flat outside)", Order = 3, GroupName = "3. Asia killzone (NY time)")]
		public string AsiaHold { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Trade Sunday-night (week open) session", Order = 4, GroupName = "3. Asia killzone (NY time)")]
		public bool AsiaSunday { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Liquidity range: prior NY session", Order = 5, GroupName = "3. Asia killzone (NY time)")]
		public string AsiaLiquidity { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Enable NY session", Order = 1, GroupName = "4. New York killzone (NY time)")]
		public bool UseNY { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Killzone (HHMM-HHMM)", Order = 2, GroupName = "4. New York killzone (NY time)")]
		public string NyKillzone { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Hold window (flat outside)", Order = 3, GroupName = "4. New York killzone (NY time)")]
		public string NyHold { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Liquidity range 1: Asia", Order = 4, GroupName = "4. New York killzone (NY time)")]
		public string NyLiquidity1 { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Liquidity range 2: London", Order = 5, GroupName = "4. New York killzone (NY time)")]
		public string NyLiquidity2 { get; set; }

		// ---------------- Management
		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Take partial profit at +R (0 = off)", Order = 1, GroupName = "5. Trade management")]
		public double PartialR { get; set; }

		[NinjaScriptProperty]
		[Range(1, 99)]
		[Display(Name = "Partial size %", Order = 2, GroupName = "5. Trade management")]
		public int PartialPct { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 10.0)]
		[Display(Name = "Move SL to break-even at +R (0 = off)", Order = 3, GroupName = "5. Trade management")]
		public double BreakEvenR { get; set; }

		[NinjaScriptProperty]
		[Range(0.0, 5.0)]
		[Display(Name = "R locked at break-even", Order = 4, GroupName = "5. Trade management")]
		public double BreakEvenLockR { get; set; }

		// ---------------- Drawings
		[Display(Name = "Show drawings", Order = 1, GroupName = "6. Chart drawings")]
		public bool ShowDrawings { get; set; }

		[Display(Name = "Show liquidity source ranges (Asia / London / NY)", Order = 2, GroupName = "6. Chart drawings")]
		public bool ShowRanges { get; set; }

		[Display(Name = "Mark order blocks (OB)", Order = 3, GroupName = "6. Chart drawings")]
		public bool ShowOB { get; set; }

		[Display(Name = "Plot the EMAs (5m entry, 15m bias)", Order = 4, GroupName = "6. Chart drawings")]
		public bool ShowEmas { get; set; }

		[Display(Name = "Show diagnostics panel", Order = 5, GroupName = "6. Chart drawings")]
		public bool ShowDiagnostics { get; set; }

		#endregion
	}
}
