// ICT Session Sweep - complete NinjaTrader 8 strategy for MGC in ONE file.
// Copy this file to Documents\NinjaTrader 8\bin\Custom\Strategies\ and press F5 in the NinjaScript Editor.
// Do NOT also keep IctSessionSweepEngine.cs or the two-file IctSessionSweep.cs in that folder (duplicate classes).
//
// 1H bias -> liquidity sweep -> 5m market structure shift -> limit entry in FVG / breaker block.
// One trade in the Asia session and one in the New York session, at most 2 a day.
// Stop: 15 points or the session high/low, whichever is the smaller loss. Target: 15 points.
// Everything is drawn on the chart. While an order is working or a trade is open you can drag
// the ENTRY / STOP / TARGET lines and the strategy moves the real orders.
//
// The setup detection (IctEngine) is further down in this same file.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Strategies.IctSessionSweepCore;

namespace NinjaTrader.NinjaScript.Strategies
{
	public class IctSessionSweep : Strategy, IIctSink
	{
		private const string P = "ICT_";

		private IctEngine engine;
		private IctConfig cfg;
		private TimeZoneInfo chartTz, sessionTz;
		private TimeSpan lastOffset;
		private TimeSpan flattenTod;
		private DateTime drawFrom = DateTime.MinValue;
		private SimpleFont smallFont, panelFont;

		private Order entryOrder;
		private string activeSignal;
		private bool entryFilled;
		private double entryFillPrice, tradePnl, lastExitPrice;
		private int entryDir;
		private double dayPnl;
		private int bosCount;

		private HorizontalLine lineEntry, lineStop, lineTarget;
		private DispatcherTimer dragTimer;
		private readonly List<string> recentLog = new List<string>();

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Name = "IctSessionSweep";
				Description = "ICT model for MGC: 1H bias, liquidity sweep, 5m MSS, FVG / breaker entry. One Asia and one NY trade a day.";
				Calculate = Calculate.OnBarClose;
				EntriesPerDirection = 1;
				EntryHandling = EntryHandling.AllEntries;
				IsExitOnSessionCloseStrategy = true;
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

				// 1. Sessions
				SessionTimeZone = "Eastern Standard Time";
				ChartTimeZone = "";
				AsiaStart = "20:00"; AsiaEnd = "00:00";
				NyStart = "07:00"; NyEnd = "11:00";
				LondonStart = "02:00"; LondonEnd = "05:00";
				TradeAsia = true; TradeNy = true;
				FlattenEnabled = true; FlattenTime = "16:50";

				// 2. Bias and liquidity
				UseBias = true;
				HtfMinutes = 60;
				HtfSwingStrength = 2;
				LtfSwingStrength = 2;
				LtfSwingMaxAgeBars = 48;
				UsePrevDayLevels = true; UseSessionLevels = true; UseHtfSwingLevels = true; UseLtfSwingLevels = true;
				EqualTolTicks = 5;
				ReclaimBars = 2;
				RequireRoomToDraw = false;

				// 3. Entry
				AllowLongs = true; AllowShorts = true;
				EntryModel = IctEntryModel.FvgThenBreaker;
				EntryLevel = IctEntryLevel.ZoneMiddle;
				MinFvgTicks = 3;
				MaxBarsSweepToMss = 12;
				MssMinBodyPct = 50;
				FvgWaitBars = 2;
				MaxBarsToFill = 12;

				// 4. Risk
				Contracts = 1;
				StopPoints = 15;
				TargetPoints = 15;
				StopMode = IctStopMode.SmallerOfBoth;
				StopBufferTicks = 2;
				MinStopTicks = 10;
				MaxTradesPerDay = 2;
				DailyLossLimit = 0;
				IncludeHistoricalTrades = true;

				// 5. Chart
				DrawDaysBack = 10;
				DrawLevels = true;
				DrawMinorLevels = true;
				DrawSessionBoxes = true;
				DrawSetups = true;
				ShowPanel = true;
				AllowDragToModify = true;
				BuySideBrush = Brushes.DodgerBlue;
				SellSideBrush = Brushes.Orange;
				BullBrush = Brushes.LimeGreen;
				BearBrush = Brushes.Red;
				FvgBrush = Brushes.MediumPurple;
				BreakerBrush = Brushes.Goldenrod;
				EntryBrush = Brushes.White;
				StopBrush = Brushes.Red;
				TargetBrush = Brushes.LimeGreen;
				SessionBrush = Brushes.SlateGray;
			}
			else if (State == State.Configure)
			{
				AddDataSeries(BarsPeriodType.Minute, HtfMinutes);
			}
			else if (State == State.DataLoaded)
			{
				smallFont = new SimpleFont("Arial", 10);
				panelFont = new SimpleFont("Consolas", 12);
				chartTz = FindTz(ChartTimeZone, TimeZoneInfo.Local);
				sessionTz = FindTz(SessionTimeZone, chartTz);
				flattenTod = ParseTime(FlattenTime, new TimeSpan(16, 50, 0), "Flatten time");

				cfg = new IctConfig
				{
					TickSize = TickSize,
					PointValue = Instrument.MasterInstrument.PointValue,
					BarMinutes = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? BarsPeriod.Value : 5,
					AsiaStart = ParseTime(AsiaStart, new TimeSpan(20, 0, 0), "Asia start"),
					AsiaEnd = ParseTime(AsiaEnd, TimeSpan.Zero, "Asia end"),
					LondonStart = ParseTime(LondonStart, new TimeSpan(2, 0, 0), "London start"),
					LondonEnd = ParseTime(LondonEnd, new TimeSpan(5, 0, 0), "London end"),
					NyStart = ParseTime(NyStart, new TimeSpan(7, 0, 0), "NY start"),
					NyEnd = ParseTime(NyEnd, new TimeSpan(11, 0, 0), "NY end"),
					TradeAsia = TradeAsia, TradeNy = TradeNy,
					UseBias = UseBias,
					HtfSwingStrength = HtfSwingStrength, LtfSwingStrength = LtfSwingStrength, LtfSwingMaxAgeBars = LtfSwingMaxAgeBars,
					UsePrevDayLevels = UsePrevDayLevels, UseSessionLevels = UseSessionLevels,
					UseHtfSwingLevels = UseHtfSwingLevels, UseLtfSwingLevels = UseLtfSwingLevels,
					EqualTolTicks = EqualTolTicks, ReclaimBars = ReclaimBars, RequireRoomToDraw = RequireRoomToDraw,
					AllowLongs = AllowLongs, AllowShorts = AllowShorts,
					EntryModel = EntryModel, EntryLevel = EntryLevel, MinFvgTicks = MinFvgTicks,
					MaxBarsSweepToMss = MaxBarsSweepToMss, MssMinBodyPct = MssMinBodyPct, FvgWaitBars = FvgWaitBars,
					MaxBarsToFill = MaxBarsToFill,
					StopPoints = StopPoints, TargetPoints = TargetPoints, StopMode = StopMode,
					StopBufferTicks = StopBufferTicks, MinStopTicks = MinStopTicks, MaxTradesPerDay = MaxTradesPerDay
				};
				engine = new IctEngine(cfg, this);

				if (BarsArray[0].Count > 0)
					drawFrom = BarsArray[0].GetTime(BarsArray[0].Count - 1).AddDays(-Math.Max(1, DrawDaysBack));
				if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 5)
					Print(Name + ": this strategy is designed for a 5-minute chart; the chart is " + BarsPeriod);
				if (Instrument.MasterInstrument.Name != "MGC" && Instrument.MasterInstrument.Name != "GC")
					Print(Name + ": designed for MGC. Check the point settings for " + Instrument.MasterInstrument.Name + ".");
			}
			else if (State == State.Realtime)
			{
				if (entryOrder != null)
					entryOrder = GetRealtimeOrder(entryOrder);
				if (engine != null && engine.Active != null && (engine.Active.Stage == IctStage.OrderWorking || engine.Active.Stage == IctStage.InTrade))
					DrawLiveLines(engine.Active);
				StartDragTimer();
			}
			else if (State == State.Terminated)
			{
				StopDragTimer();
			}
		}

		#region Bars

		protected override void OnBarUpdate()
		{
			if (engine == null) return;

			if (BarsInProgress == 1)
			{
				if (CurrentBars[1] < 0) return;
				engine.OnHtfBar(Times[1][0], ToSessionTime(Times[1][0]), Opens[1][0], Highs[1][0], Lows[1][0], Closes[1][0]);
				return;
			}
			if (BarsInProgress != 0 || CurrentBars[0] < 1) return;

			DateTime et = ToSessionTime(Time[0]);
			engine.OnBar(Time[0], et, Open[0], High[0], Low[0], Close[0]);

			if (FlattenEnabled && IctEngine.InWindow(et.TimeOfDay, flattenTod, new TimeSpan(18, 0, 0)))
				FlattenForTheDay();

			if (IsLive())
			{
				if (DrawLevels)
				{
					foreach (IctLevel lv in engine.Levels)
						if (lv.Active) LevelChanged(lv);
				}
				if (engine.Active != null) SetupChanged(engine.Active);
				UpdatePanel();
			}
		}

		private void FlattenForTheDay()
		{
			IctSetup s = engine.Active;
			if (s != null && s.Stage == IctStage.OrderWorking && entryOrder != null && !s.CancelRequested)
			{
				s.CancelRequested = true;
				s.CancelReason = "flatten time " + FlattenTime;
				CancelOrder(entryOrder);
			}
			if (Position.MarketPosition == MarketPosition.Long) ExitLong();
			else if (Position.MarketPosition == MarketPosition.Short) ExitShort();
		}

		private bool IsLive()
		{
			return State == State.Realtime || CurrentBars[0] >= BarsArray[0].Count - 2;
		}

		#endregion

		#region Orders

		public void PlaceOrder(IctSetup s)
		{
			if (State == State.Historical && !IncludeHistoricalTrades)
			{
				// Still show what would have happened, but don't simulate orders.
				engine.NotifyOrderGone("historical setup (orders only in real time)");
				return;
			}
			activeSignal = (s.IsLong ? "IctL" : "IctS") + s.Id;
			entryFilled = false;
			tradePnl = 0;
			entryDir = s.IsLong ? 1 : -1;
			double entry = Instrument.MasterInstrument.RoundToTickSize(s.Entry);
			SetStopLoss(activeSignal, CalculationMode.Price, Instrument.MasterInstrument.RoundToTickSize(s.Stop), false);
			SetProfitTarget(activeSignal, CalculationMode.Price, Instrument.MasterInstrument.RoundToTickSize(s.Target));
			Order o = s.IsLong
				? EnterLongLimit(0, true, Contracts, entry, activeSignal)
				: EnterShortLimit(0, true, Contracts, entry, activeSignal);
			if (o != null) entryOrder = o;
			if (o == null && !entryFilled && engine.Active == s && s.Stage == IctStage.OrderWorking)
			{
				Log("Entry order was not accepted (see the NinjaScript Output / Log tab).");
				activeSignal = null;
				engine.NotifyOrderGone("order not accepted");
				return;
			}
			if (State == State.Realtime)
				DrawLiveLines(s);
		}

		public void CancelOrder(IctSetup s)
		{
			if (entryOrder != null && !Order.IsTerminalState(entryOrder.OrderState))
				CancelOrder(entryOrder);
			else
				engine.NotifyOrderGone("cancelled");
		}

		protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
			double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
		{
			if (activeSignal == null || order.Name != activeSignal) return;
			entryOrder = order;
			if ((orderState == OrderState.Cancelled || orderState == OrderState.Rejected) && filled == 0)
			{
				entryOrder = null;
				activeSignal = null;
				RemoveLiveLines();
				if (engine != null)
					engine.NotifyOrderGone(orderState == OrderState.Rejected ? "order rejected: " + comment : "order cancelled");
			}
		}

		protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
			MarketPosition marketPosition, string orderId, DateTime time)
		{
			Order o = execution.Order;
			if (o == null || activeSignal == null || engine == null) return;

			if (o.Name == activeSignal)
			{
				if (!entryFilled)
				{
					entryFilled = true;
					entryFillPrice = price;
					engine.NotifyFilled(price, time);
					if (State == State.Realtime && engine.Active != null) DrawLiveLines(engine.Active);
				}
				else
				{
					entryFillPrice = o.AverageFillPrice;
				}
			}
			else if (entryFilled && (o.OrderAction == OrderAction.Sell || o.OrderAction == OrderAction.BuyToCover))
			{
				tradePnl += (price - entryFillPrice) * entryDir * quantity * Instrument.MasterInstrument.PointValue;
				lastExitPrice = price;
			}
		}

		protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
		{
			if (marketPosition != MarketPosition.Flat || !entryFilled || engine == null) return;
			entryFilled = false;
			dayPnl += tradePnl;
			engine.NotifyFlat(tradePnl, lastExitPrice, Time[0]);
			activeSignal = null;
			entryOrder = null;
			RemoveLiveLines();
			if (DailyLossLimit > 0 && dayPnl <= -DailyLossLimit)
			{
				engine.Paused = true;
				engine.PauseReason = "daily loss limit " + IctEngine.Money(-DailyLossLimit) + " reached";
				Log("Paused for the rest of the day: " + engine.PauseReason + ".");
			}
		}

		#endregion

		#region Drag to modify

		private void StartDragTimer()
		{
			if (!AllowDragToModify || ChartControl == null) return;
			ChartControl.Dispatcher.InvokeAsync(() =>
			{
				if (dragTimer != null) return;
				dragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
				dragTimer.Tick += (sender, e) => TriggerCustomEvent(o => CheckDraggedLines(), null);
				dragTimer.Start();
			});
		}

		private void StopDragTimer()
		{
			if (dragTimer == null || ChartControl == null) return;
			DispatcherTimer t = dragTimer;
			dragTimer = null;
			ChartControl.Dispatcher.InvokeAsync(() => t.Stop());
		}

		private void DrawLiveLines(IctSetup s)
		{
			if (ChartControl == null) return;
			lineEntry = Draw.HorizontalLine(this, P + "live_entry", s.Entry, EntryBrush, DashStyleHelper.Dash, 2);
			lineStop = Draw.HorizontalLine(this, P + "live_stop", s.Stop, StopBrush, DashStyleHelper.Solid, 2);
			lineTarget = Draw.HorizontalLine(this, P + "live_target", s.Target, TargetBrush, DashStyleHelper.Solid, 2);
			foreach (HorizontalLine l in new[] { lineEntry, lineStop, lineTarget })
				if (l != null) l.IsLocked = !AllowDragToModify;
		}

		private void RemoveLiveLines()
		{
			RemoveDrawObject(P + "live_entry");
			RemoveDrawObject(P + "live_stop");
			RemoveDrawObject(P + "live_target");
			lineEntry = lineStop = lineTarget = null;
		}

		private void CheckDraggedLines()
		{
			if (engine == null || State != State.Realtime) return;
			IctSetup s = engine.Active;
			if (s == null || activeSignal == null) return;
			bool working = s.Stage == IctStage.OrderWorking && !entryFilled;
			bool inTrade = entryFilled;
			if (!working && !inTrade) return;

			double entry = s.Entry, stop = s.Stop, target = s.Target;
			int d = s.IsLong ? 1 : -1;
			bool changed = false;
			double market = s.IsLong ? GetCurrentBid() : GetCurrentAsk();
			double reference = inTrade ? market : entry;

			if (working && lineEntry != null)
			{
				double p = Instrument.MasterInstrument.RoundToTickSize(lineEntry.StartAnchor.Price);
				if (Math.Abs(p - entry) > TickSize / 2)
				{
					if ((p - stop) * d > 0 && (target - p) * d > 0 && entryOrder != null)
					{
						ChangeOrder(entryOrder, entryOrder.Quantity, p, 0);
						entry = p; changed = true;
						Log("Entry moved to " + engine.Fmt(p) + " (dragged on chart).");
					}
					else Revert(lineEntry, P + "live_entry", entry, EntryBrush, DashStyleHelper.Dash, "Entry must stay between the stop and the target.");
				}
			}
			if (lineStop != null)
			{
				double p = Instrument.MasterInstrument.RoundToTickSize(lineStop.StartAnchor.Price);
				if (Math.Abs(p - stop) > TickSize / 2)
				{
					if ((reference - p) * d > 0)
					{
						SetStopLoss(activeSignal, CalculationMode.Price, p, false);
						stop = p; changed = true;
						Log("Stop moved to " + engine.Fmt(p) + " (dragged on chart).");
					}
					else Revert(lineStop, P + "live_stop", stop, StopBrush, DashStyleHelper.Solid, "The stop must stay on the losing side of " + (inTrade ? "the market" : "the entry") + ".");
				}
			}
			if (lineTarget != null)
			{
				double p = Instrument.MasterInstrument.RoundToTickSize(lineTarget.StartAnchor.Price);
				if (Math.Abs(p - target) > TickSize / 2)
				{
					if ((p - reference) * d > 0)
					{
						SetProfitTarget(activeSignal, CalculationMode.Price, p);
						target = p; changed = true;
						Log("Target moved to " + engine.Fmt(p) + " (dragged on chart).");
					}
					else Revert(lineTarget, P + "live_target", target, TargetBrush, DashStyleHelper.Solid, "The target must stay on the winning side of " + (inTrade ? "the market" : "the entry") + ".");
				}
			}
			if (changed)
			{
				engine.UpdatePrices(entry, stop, target);
				UpdatePanel();
				ForceRefresh();
			}
		}

		private void Revert(HorizontalLine line, string tag, double price, Brush brush, DashStyleHelper dash, string why)
		{
			HorizontalLine l = Draw.HorizontalLine(this, tag, price, brush, dash, 2);
			if (l != null) l.IsLocked = false;
			if (tag.EndsWith("entry")) lineEntry = l;
			else if (tag.EndsWith("stop")) lineStop = l;
			else lineTarget = l;
			Log("Line moved back: " + why);
		}

		#endregion

		#region Engine callbacks (drawing)

		public void DayStarted(DateTime tradingDay)
		{
			dayPnl = 0;
			if (engine != null) { engine.Paused = false; engine.PauseReason = null; }
		}

		public void Log(string message)
		{
			string line = (engine != null ? engine.LastT.ToString("HH:mm", CultureInfo.InvariantCulture) + "  " : "") + message;
			recentLog.Add(line);
			if (recentLog.Count > 4) recentLog.RemoveAt(0);
			if (State == State.Realtime) Print(Name + " " + Instrument.FullName + ": " + line);
		}

		private bool Drawable(DateTime t)
		{
			return ChartControl != null && t >= drawFrom;
		}

		public void LevelChanged(IctLevel lv)
		{
			if (!DrawLevels) return;
			string tag = P + "lv" + lv.Id;
			bool minor = lv.Kind == IctLevelKind.Swing5m;
			bool ended = !lv.Active;
			DateTime end = ended ? lv.EndT : engine.LastT;
			if (!Drawable(end)) return;
			if (minor && (!DrawMinorLevels || (ended && !lv.UsedForSetup)))
			{
				RemoveDrawObject(tag);
				RemoveDrawObject(tag + "t");
				return;
			}
			Brush b = lv.IsHigh ? BuySideBrush : SellSideBrush;
			Draw.Line(this, tag, false, lv.T, lv.Price, end, lv.Price, b,
				ended ? DashStyleHelper.Dash : DashStyleHelper.Solid, minor ? 1 : 2);
			string text = lv.Label + (lv.Swept ? " (swept)" : lv.Broken ? " (taken)" : "");
			Draw.Text(this, tag + "t", false, text, lv.T, lv.Price, lv.IsHigh ? 9 : -9, b, smallFont,
				TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
		}

		public void SessionRange(string name, string key, DateTime startT, DateTime endT, double high, double low, bool finished)
		{
			if (!DrawSessionBoxes || !Drawable(endT) || name == "London" && !UseSessionLevels) return;
			if (!finished && !IsLive()) return;
			Draw.Rectangle(this, P + "sess" + key, false, startT, high, endT, low, SessionBrush, SessionBrush, 8);
			Draw.Text(this, P + "sess" + key + "t", false, name, startT, high, 12, SessionBrush, smallFont,
				TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
		}

		public void BiasChanged(IctDir bias, double level, DateTime fromT, DateTime toT)
		{
			if (!DrawSetups || !Drawable(toT)) return;
			bosCount++;
			Brush b = bias == IctDir.Long ? BullBrush : BearBrush;
			string tag = P + "bos" + bosCount;
			Draw.Line(this, tag, false, fromT, level, toT, level, b, DashStyleHelper.DashDot, 2);
			Draw.Text(this, tag + "t", false, bias == IctDir.Long ? "1H BOS up" : "1H BOS down", toT, level,
				bias == IctDir.Long ? 10 : -10, b, smallFont, TextAlignment.Right, Brushes.Transparent, Brushes.Transparent, 0);
		}

		public void SetupChanged(IctSetup s)
		{
			if (!DrawSetups) return;
			DateTime end = s.Stage == IctStage.Done ? s.EndT : engine.LastT;
			if (!Drawable(end)) return;
			string id = P + "su" + s.Id + "_";
			Brush dirBrush = s.IsLong ? BullBrush : BearBrush;
			int up = s.IsLong ? 1 : -1;
			double offset = 4 * TickSize;

			// 1. Sweep
			if (s.IsLong) Draw.ArrowUp(this, id + "sw", false, s.ExtremeT, s.Extreme - offset, dirBrush);
			else Draw.ArrowDown(this, id + "sw", false, s.ExtremeT, s.Extreme + offset, dirBrush);
			Draw.Text(this, id + "swt", false, "Sweep " + s.Level.Label, s.ExtremeT, s.Extreme, -up * 28, dirBrush, smallFont,
				TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);

			// 2. Market structure shift
			if (s.MssIndex >= 0)
			{
				Draw.Line(this, id + "mss", false, s.MssSwingT, s.MssLevel, s.MssT, s.MssLevel, dirBrush, DashStyleHelper.Solid, 2);
				Draw.Text(this, id + "msst", false, "MSS", s.MssT, s.MssLevel, up * 10, dirBrush, smallFont,
					TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
			}
			else
			{
				Draw.Line(this, id + "mss", false, s.MssSwingT, s.MssLevel, end, s.MssLevel, dirBrush, DashStyleHelper.Dot, 1);
			}

			// 3. Entry zone
			if (s.Zone != null)
			{
				Brush zb = s.Zone.Kind == "FVG" ? FvgBrush : BreakerBrush;
				DateTime zEnd = s.FillT != DateTime.MinValue ? s.FillT : end;
				Draw.Rectangle(this, id + "zone", false, s.Zone.T, s.Zone.Top, zEnd, s.Zone.Bottom, zb, zb, 25);
				Draw.Text(this, id + "zonet", false, s.Zone.Kind, s.Zone.T, s.IsLong ? s.Zone.Bottom : s.Zone.Top, -up * 10, zb,
					smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
			}

			// 4. Entry / stop / target (a record that stays on the chart)
			if (s.PlacedIndex >= 0)
			{
				Draw.Line(this, id + "e", false, s.PlacedT, s.Entry, end, s.Entry, EntryBrush, DashStyleHelper.Dash, 1);
				Draw.Line(this, id + "sl", false, s.PlacedT, s.Stop, end, s.Stop, StopBrush, DashStyleHelper.Solid, 1);
				Draw.Line(this, id + "tp", false, s.PlacedT, s.Target, end, s.Target, TargetBrush, DashStyleHelper.Solid, 1);
				double pv = Instrument.MasterInstrument.PointValue * Contracts;
				Draw.Text(this, id + "et", false, (s.IsLong ? "BUY " : "SELL ") + engine.Fmt(s.Entry), end, s.Entry, 0, EntryBrush, smallFont,
					TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
				Draw.Text(this, id + "slt", false, "SL " + engine.Fmt(s.Stop) + "  " + IctEngine.Money(-Math.Abs(s.Entry - s.Stop) * pv),
					end, s.Stop, 0, StopBrush, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
				Draw.Text(this, id + "tpt", false, "TP " + engine.Fmt(s.Target) + "  " + IctEngine.Money(Math.Abs(s.Target - s.Entry) * pv),
					end, s.Target, 0, TargetBrush, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
			}

			// 5. Result
			if (s.Stage == IctStage.Done && s.Result != null && (s.PlacedIndex >= 0 || s.MssIndex >= 0))
			{
				Brush rb = s.Pnl > 0 ? BullBrush : s.Pnl < 0 ? BearBrush : Brushes.Gray;
				double y = s.PlacedIndex >= 0 ? s.Target : s.MssLevel;
				Draw.Text(this, id + "res", false, s.Result, s.EndT, y, up * 14, rb, smallFont,
					TextAlignment.Right, Brushes.Transparent, Brushes.Transparent, 0);
			}
		}

		private void UpdatePanel()
		{
			if (!ShowPanel || ChartControl == null || engine == null) return;
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("ICT Session Sweep  |  " + Instrument.FullName + "  |  5m entry, " + HtfMinutes + "m bias");

			string bias = !UseBias ? "OFF (both directions)" : engine.Bias == IctDir.Long ? "BULLISH" : engine.Bias == IctDir.Short ? "BEARISH" : "not set yet";
			string draw = "";
			IctLevel dol = engine.DrawOnLiquidity(engine.Bias, engine.LastClose);
			if (dol != null) draw = "   Draw on liquidity: " + engine.Fmt(dol.Price) + " (" + dol.Label + ")";
			sb.AppendLine("1H bias: " + bias + (engine.Bias != IctDir.None && UseBias ? " (BOS " + engine.Fmt(engine.BiasLevel) + ")" : "") + draw);

			string asia = !TradeAsia ? "off" : engine.AsiaTraded ? "traded" : "open";
			string ny = !TradeNy ? "off" : engine.NyTraded ? "traded" : "open";
			sb.AppendLine(string.Format("Now: {0}   Asia {1}-{2}: {3}   NY {4}-{5}: {6}   Trades {7}/{8}   Day P&L {9}",
				engine.CurrentSession ?? "outside sessions", AsiaStart, AsiaEnd, asia, NyStart, NyEnd, ny,
				engine.TradesToday, MaxTradesPerDay, IctEngine.Money(dayPnl)));
			if (engine.Paused) sb.AppendLine("PAUSED: " + engine.PauseReason);

			IctSetup s = engine.Active;
			if (s != null)
			{
				string step;
				if (s.Stage == IctStage.WaitingMss) step = "waiting for MSS (close " + (s.IsLong ? "above " : "below ") + engine.Fmt(s.MssLevel) + ")";
				else if (s.Stage == IctStage.WaitingZone) step = "MSS done, looking for FVG / breaker";
				else if (s.Stage == IctStage.OrderWorking) step = string.Format("LIMIT {0}  SL {1}  TP {2}  (drag the lines to change)", engine.Fmt(s.Entry), engine.Fmt(s.Stop), engine.Fmt(s.Target));
				else step = string.Format("IN TRADE from {0}  SL {1}  TP {2}", engine.Fmt(s.FillPrice), engine.Fmt(s.Stop), engine.Fmt(s.Target));
				sb.AppendLine(string.Format("Setup: {0} after sweep of {1} -> {2}", s.IsLong ? "LONG" : "SHORT", s.Level.Label, step));
			}
			foreach (string l in recentLog) sb.AppendLine("  " + l);
			Draw.TextFixed(this, P + "panel", sb.ToString().TrimEnd(), TextPosition.TopLeft, Brushes.White, panelFont,
				Brushes.DimGray, Brushes.Black, 70);
		}

		#endregion

		#region Time helpers

		private DateTime ToSessionTime(DateTime chartTime)
		{
			try
			{
				DateTime et = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(chartTime, DateTimeKind.Unspecified), chartTz, sessionTz);
				lastOffset = et - chartTime;
				return et;
			}
			catch (ArgumentException)
			{
				return chartTime + lastOffset;   // time skipped by a daylight-saving change
			}
		}

		private TimeZoneInfo FindTz(string id, TimeZoneInfo fallback)
		{
			if (string.IsNullOrWhiteSpace(id)) return fallback;
			try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
			catch (Exception)
			{
				Print(Name + ": unknown time zone '" + id + "', using " + fallback.Id + ".");
				return fallback;
			}
		}

		private TimeSpan ParseTime(string text, TimeSpan fallback, string what)
		{
			TimeSpan t;
			if (!string.IsNullOrWhiteSpace(text) && TimeSpan.TryParseExact(text.Trim(), new[] { "h\\:mm", "hh\\:mm" }, CultureInfo.InvariantCulture, out t))
				return t;
			Print(Name + ": could not read " + what + " '" + text + "' (use HH:mm). Using " + fallback.ToString("hh\\:mm") + ".");
			return fallback;
		}

		#endregion

		#region Properties

		// 1. Sessions
		[Display(Name = "Session time zone", Description = "Time zone of the session times below. Windows id, e.g. Eastern Standard Time, India Standard Time.", GroupName = "1. Sessions", Order = 1)]
		public string SessionTimeZone { get; set; }

		[Display(Name = "NinjaTrader time zone", Description = "Leave empty if NinjaTrader uses your PC time zone (Tools > Options > General). Otherwise enter that Windows time zone id.", GroupName = "1. Sessions", Order = 2)]
		public string ChartTimeZone { get; set; }

		[Display(Name = "Asia start (HH:mm)", GroupName = "1. Sessions", Order = 3)]
		public string AsiaStart { get; set; }

		[Display(Name = "Asia end (HH:mm)", GroupName = "1. Sessions", Order = 4)]
		public string AsiaEnd { get; set; }

		[Display(Name = "New York start (HH:mm)", GroupName = "1. Sessions", Order = 5)]
		public string NyStart { get; set; }

		[Display(Name = "New York end (HH:mm)", GroupName = "1. Sessions", Order = 6)]
		public string NyEnd { get; set; }

		[Display(Name = "London start (HH:mm, levels only)", GroupName = "1. Sessions", Order = 7)]
		public string LondonStart { get; set; }

		[Display(Name = "London end (HH:mm, levels only)", GroupName = "1. Sessions", Order = 8)]
		public string LondonEnd { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Trade Asia session", GroupName = "1. Sessions", Order = 9)]
		public bool TradeAsia { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Trade New York session", GroupName = "1. Sessions", Order = 10)]
		public bool TradeNy { get; set; }

		[Display(Name = "Flatten before close", Description = "Cancel orders and close the position at the flatten time (prop firm rule).", GroupName = "1. Sessions", Order = 11)]
		public bool FlattenEnabled { get; set; }

		[Display(Name = "Flatten time (HH:mm)", GroupName = "1. Sessions", Order = 12)]
		public string FlattenTime { get; set; }

		// 2. Bias and liquidity
		[NinjaScriptProperty]
		[Display(Name = "Use 1H bias", Description = "Longs only when the 1H bias is bullish, shorts only when bearish.", GroupName = "2. Bias and liquidity", Order = 1)]
		public bool UseBias { get; set; }

		[Range(15, 1440)]
		[Display(Name = "Bias timeframe (minutes)", GroupName = "2. Bias and liquidity", Order = 2)]
		public int HtfMinutes { get; set; }

		[Range(1, 10)]
		[Display(Name = "1H swing strength", Description = "Candles on each side for a 1H swing high/low.", GroupName = "2. Bias and liquidity", Order = 3)]
		public int HtfSwingStrength { get; set; }

		[Range(1, 10)]
		[Display(Name = "5m swing strength", Description = "Candles on each side for a 5m swing high/low.", GroupName = "2. Bias and liquidity", Order = 4)]
		public int LtfSwingStrength { get; set; }

		[Range(6, 500)]
		[Display(Name = "5m swing levels kept for (candles)", GroupName = "2. Bias and liquidity", Order = 5)]
		public int LtfSwingMaxAgeBars { get; set; }

		[Display(Name = "Previous day high/low", GroupName = "2. Bias and liquidity", Order = 6)]
		public bool UsePrevDayLevels { get; set; }

		[Display(Name = "Session highs/lows (Asia, London, NY)", GroupName = "2. Bias and liquidity", Order = 7)]
		public bool UseSessionLevels { get; set; }

		[Display(Name = "1H swing highs/lows", GroupName = "2. Bias and liquidity", Order = 8)]
		public bool UseHtfSwingLevels { get; set; }

		[Display(Name = "5m swing highs/lows", GroupName = "2. Bias and liquidity", Order = 9)]
		public bool UseLtfSwingLevels { get; set; }

		[Range(0, 100)]
		[Display(Name = "Equal highs/lows tolerance (ticks)", GroupName = "2. Bias and liquidity", Order = 10)]
		public int EqualTolTicks { get; set; }

		[Range(1, 6)]
		[Display(Name = "Candles to close back (sweep)", Description = "A level counts as swept if price closes back inside within this many candles.", GroupName = "2. Bias and liquidity", Order = 11)]
		public int ReclaimBars { get; set; }

		[Display(Name = "Need room to the draw on liquidity", Description = "Skip a trade if the next liquidity in the trade direction is closer than the target.", GroupName = "2. Bias and liquidity", Order = 12)]
		public bool RequireRoomToDraw { get; set; }

		// 3. Entry
		[NinjaScriptProperty]
		[Display(Name = "Allow longs", GroupName = "3. Entry", Order = 1)]
		public bool AllowLongs { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Allow shorts", GroupName = "3. Entry", Order = 2)]
		public bool AllowShorts { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Entry model", GroupName = "3. Entry", Order = 3)]
		public IctEntryModel EntryModel { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Entry price in zone", Description = "ZoneEdge = first touch of the FVG/breaker, ZoneMiddle = 50% (consequent encroachment).", GroupName = "3. Entry", Order = 4)]
		public IctEntryLevel EntryLevel { get; set; }

		[Range(1, 200)]
		[Display(Name = "Minimum FVG size (ticks)", GroupName = "3. Entry", Order = 5)]
		public int MinFvgTicks { get; set; }

		[Range(1, 100)]
		[Display(Name = "Max candles from sweep to MSS", GroupName = "3. Entry", Order = 6)]
		public int MaxBarsSweepToMss { get; set; }

		[Range(0, 100)]
		[Display(Name = "MSS candle body % (displacement)", Description = "The MSS candle's body must be at least this % of its range. 0 = off.", GroupName = "3. Entry", Order = 7)]
		public int MssMinBodyPct { get; set; }

		[Range(0, 20)]
		[Display(Name = "Candles to wait for an FVG", GroupName = "3. Entry", Order = 8)]
		public int FvgWaitBars { get; set; }

		[Range(1, 200)]
		[Display(Name = "Cancel entry if not filled within (candles)", GroupName = "3. Entry", Order = 9)]
		public int MaxBarsToFill { get; set; }

		// 4. Risk
		[NinjaScriptProperty]
		[Range(1, 100)]
		[Display(Name = "Contracts", GroupName = "4. Risk", Order = 1)]
		public int Contracts { get; set; }

		[NinjaScriptProperty]
		[Range(0.1, 1000)]
		[Display(Name = "Stop (points)", Description = "MGC: 1 point = $1.00 price move = $10 per contract. 15 points = $150.", GroupName = "4. Risk", Order = 2)]
		public double StopPoints { get; set; }

		[NinjaScriptProperty]
		[Range(0.1, 1000)]
		[Display(Name = "Target (points)", GroupName = "4. Risk", Order = 3)]
		public double TargetPoints { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Stop mode", Description = "SmallerOfBoth = 15 points or session high/low, whichever loses less.", GroupName = "4. Risk", Order = 4)]
		public IctStopMode StopMode { get; set; }

		[Range(0, 100)]
		[Display(Name = "Stop buffer beyond session high/low (ticks)", GroupName = "4. Risk", Order = 5)]
		public int StopBufferTicks { get; set; }

		[Range(1, 1000)]
		[Display(Name = "Minimum stop (ticks)", GroupName = "4. Risk", Order = 6)]
		public int MinStopTicks { get; set; }

		[Range(1, 10)]
		[Display(Name = "Max trades per day", GroupName = "4. Risk", Order = 7)]
		public int MaxTradesPerDay { get; set; }

		[Range(0, 1000000)]
		[Display(Name = "Daily loss limit $ (0 = off)", GroupName = "4. Risk", Order = 8)]
		public double DailyLossLimit { get; set; }

		[Display(Name = "Simulate trades on history", Description = "Place simulated orders on historical bars too (backtest on the chart / Strategy Analyzer).", GroupName = "4. Risk", Order = 9)]
		public bool IncludeHistoricalTrades { get; set; }

		// 5. Chart
		[Range(1, 365)]
		[Display(Name = "Draw the last N days", GroupName = "5. Chart", Order = 1)]
		public int DrawDaysBack { get; set; }

		[Display(Name = "Draw liquidity levels", GroupName = "5. Chart", Order = 2)]
		public bool DrawLevels { get; set; }

		[Display(Name = "Draw 5m swing levels", GroupName = "5. Chart", Order = 3)]
		public bool DrawMinorLevels { get; set; }

		[Display(Name = "Draw session boxes", GroupName = "5. Chart", Order = 4)]
		public bool DrawSessionBoxes { get; set; }

		[Display(Name = "Draw setups (sweep, MSS, FVG, trade)", GroupName = "5. Chart", Order = 5)]
		public bool DrawSetups { get; set; }

		[Display(Name = "Show status panel", GroupName = "5. Chart", Order = 6)]
		public bool ShowPanel { get; set; }

		[Display(Name = "Drag lines to modify orders", Description = "Drag the ENTRY / STOP / TARGET lines to move the live orders.", GroupName = "5. Chart", Order = 7)]
		public bool AllowDragToModify { get; set; }

		[XmlIgnore][Display(Name = "Buy-side liquidity", GroupName = "6. Colors", Order = 1)]
		public Brush BuySideBrush { get; set; }
		[Browsable(false)] public string BuySideBrushSerialize { get { return Serialize.BrushToString(BuySideBrush); } set { BuySideBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Sell-side liquidity", GroupName = "6. Colors", Order = 2)]
		public Brush SellSideBrush { get; set; }
		[Browsable(false)] public string SellSideBrushSerialize { get { return Serialize.BrushToString(SellSideBrush); } set { SellSideBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Bullish (sweep, MSS)", GroupName = "6. Colors", Order = 3)]
		public Brush BullBrush { get; set; }
		[Browsable(false)] public string BullBrushSerialize { get { return Serialize.BrushToString(BullBrush); } set { BullBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Bearish (sweep, MSS)", GroupName = "6. Colors", Order = 4)]
		public Brush BearBrush { get; set; }
		[Browsable(false)] public string BearBrushSerialize { get { return Serialize.BrushToString(BearBrush); } set { BearBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Fair value gap", GroupName = "6. Colors", Order = 5)]
		public Brush FvgBrush { get; set; }
		[Browsable(false)] public string FvgBrushSerialize { get { return Serialize.BrushToString(FvgBrush); } set { FvgBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Breaker block", GroupName = "6. Colors", Order = 6)]
		public Brush BreakerBrush { get; set; }
		[Browsable(false)] public string BreakerBrushSerialize { get { return Serialize.BrushToString(BreakerBrush); } set { BreakerBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Entry line", GroupName = "6. Colors", Order = 7)]
		public Brush EntryBrush { get; set; }
		[Browsable(false)] public string EntryBrushSerialize { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Stop line", GroupName = "6. Colors", Order = 8)]
		public Brush StopBrush { get; set; }
		[Browsable(false)] public string StopBrushSerialize { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Target line", GroupName = "6. Colors", Order = 9)]
		public Brush TargetBrush { get; set; }
		[Browsable(false)] public string TargetBrushSerialize { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore][Display(Name = "Session boxes", GroupName = "6. Colors", Order = 10)]
		public Brush SessionBrush { get; set; }
		[Browsable(false)] public string SessionBrushSerialize { get { return Serialize.BrushToString(SessionBrush); } set { SessionBrush = Serialize.StringToBrush(value); } }

		#endregion
	}
}

// ICT Session Sweep - setup detection engine.
//
// Plain C# with no NinjaTrader types, so the logic can be tested outside NinjaTrader.
// The IctSessionSweep strategy feeds it 5-minute and 1-hour bars (with New York times),
// and receives callbacks to draw on the chart and to place or cancel orders.
//
// Model, for a long (shorts are the mirror image):
//   1. 1H bias: bullish after a 1H candle closes above the last 1H swing high (break of structure).
//   2. Liquidity: previous day high/low, Asia / London / NY session highs and lows,
//      1H swing highs/lows, 5m swing highs/lows (equal ones are labelled EQH / EQL).
//   3. Sweep: during the Asia or NY window, a 5m candle trades below sell-side liquidity
//      and closes back above it (within ReclaimBars candles).
//   4. MSS: a 5m candle closes above the last 5m swing high that formed before the sweep low.
//   5. Entry: a limit order in the latest unfilled bullish FVG of the move up,
//      or (if none) in the bullish breaker block, the last up-close candle at that swing high.
//   6. Stop: 15 points or just beyond the session low, whichever is closer. Target: 15 points.
//   7. One trade per session (Asia, NY), maximum 2 per day.

namespace NinjaTrader.NinjaScript.Strategies.IctSessionSweepCore
{
	public enum IctDir { None = 0, Long = 1, Short = -1 }
	public enum IctEntryModel { FvgThenBreaker, FvgOnly, BreakerOnly }
	public enum IctEntryLevel { ZoneEdge, ZoneMiddle }
	public enum IctStopMode { SmallerOfBoth, FixedPointsOnly, SessionHighLowOnly }
	public enum IctStage { WaitingMss, WaitingZone, OrderWorking, InTrade, Done }

	public static class IctLevelKind
	{
		public const int Swing5m = 0, SwingHtf = 1, Session = 2, PrevDay = 3;
	}

	public class IctBar
	{
		public int Index;
		public DateTime T;   // chart time (for drawing)
		public DateTime Et;  // bar close time in the session time zone
		public double O, H, L, C;
	}

	public class IctLevel
	{
		public int Id;
		public double Price;
		public bool IsHigh;          // true = buy-side liquidity (above highs)
		public int Kind;             // IctLevelKind
		public string Label;
		public DateTime T;           // chart time it starts at
		public int CreatedIndex;     // 5m bar index when it was added
		public int ExpireIndex = int.MaxValue;
		public DateTime ExpireEt = DateTime.MaxValue;

		public bool Taken;           // price traded through it
		public int TakenIndex;
		public bool Swept;           // traded through and closed back (liquidity grab)
		public bool Broken;          // traded through and stayed through
		public bool Expired;
		public bool UsedForSetup;
		public DateTime EndT;

		public bool Active { get { return !Swept && !Broken && !Expired; } }
	}

	public class IctZone
	{
		public string Kind;          // "FVG" or "Breaker"
		public double Top, Bottom;
		public DateTime T;
		public int Index;
	}

	public class IctSetup
	{
		public int Id;
		public IctDir Dir;
		public string Session;       // "Asia" or "NY"
		public DateTime TradingDay;
		public IctStage Stage;

		public IctLevel Level;       // the liquidity that was swept
		public int SweepIndex;
		public DateTime SweepT;
		public double Extreme;       // sweep low (long) / sweep high (short)
		public int ExtremeIndex;
		public DateTime ExtremeT;

		public double MssLevel;
		public int MssSwingIndex;
		public DateTime MssSwingT;
		public int MssIndex = -1;
		public DateTime MssT;

		public IctZone Zone;
		public double Entry, Stop, Target;
		public string StopReason;
		public int PlacedIndex = -1;
		public DateTime PlacedT;
		public bool CancelRequested;
		public string CancelReason;

		public double FillPrice;
		public DateTime FillT;
		public double ExitPrice;
		public double Pnl;
		public string Result;        // why it ended
		public DateTime EndT;

		public bool IsLong { get { return Dir == IctDir.Long; } }
	}

	public class IctConfig
	{
		public double TickSize = 0.1;
		public double PointValue = 10;          // $ per 1.0 price move per contract (MGC = 10)
		public int BarMinutes = 5;

		// Sessions, in the session time zone (New York by default)
		public TimeSpan DayStart = new TimeSpan(18, 0, 0);   // CME trading day starts 18:00 ET
		public TimeSpan AsiaStart = new TimeSpan(20, 0, 0), AsiaEnd = new TimeSpan(0, 0, 0);
		public TimeSpan LondonStart = new TimeSpan(2, 0, 0), LondonEnd = new TimeSpan(5, 0, 0);
		public TimeSpan NyStart = new TimeSpan(7, 0, 0), NyEnd = new TimeSpan(11, 0, 0);
		public bool TradeAsia = true, TradeNy = true;

		// Bias and liquidity
		public bool UseBias = true;
		public int HtfSwingStrength = 2;
		public int LtfSwingStrength = 2;
		public int LtfSwingMaxAgeBars = 48;      // 5m swing levels expire after 4 hours
		public int HtfSwingMaxAgeHours = 72;
		public bool UsePrevDayLevels = true, UseSessionLevels = true, UseHtfSwingLevels = true, UseLtfSwingLevels = true;
		public int EqualTolTicks = 5;
		public int ReclaimBars = 2;
		public bool RequireRoomToDraw = false;

		// Entry
		public bool AllowLongs = true, AllowShorts = true;
		public IctEntryModel EntryModel = IctEntryModel.FvgThenBreaker;
		public IctEntryLevel EntryLevel = IctEntryLevel.ZoneMiddle;
		public int MinFvgTicks = 3;
		public int MaxBarsSweepToMss = 12;
		public int MssMinBodyPct = 50;
		public int FvgWaitBars = 2;
		public int MaxBarsToFill = 12;
		public int MssLookbackBars = 36;

		// Risk
		public double StopPoints = 15, TargetPoints = 15;
		public IctStopMode StopMode = IctStopMode.SmallerOfBoth;
		public int StopBufferTicks = 2;
		public int MinStopTicks = 10;
		public int MaxTradesPerDay = 2;
	}

	public interface IIctSink
	{
		void DayStarted(DateTime tradingDay);
		void LevelChanged(IctLevel level);
		void SetupChanged(IctSetup setup);
		void PlaceOrder(IctSetup setup);
		void CancelOrder(IctSetup setup);
		void BiasChanged(IctDir bias, double level, DateTime fromT, DateTime toT);
		void SessionRange(string name, string key, DateTime startT, DateTime endT, double high, double low, bool finished);
		void Log(string message);
	}

	public class IctEngine
	{
		private class Swing { public int Index; public double Price; public bool IsHigh; public DateTime T; public bool Broken; }

		private class RangeTracker
		{
			public string Name; public TimeSpan Start, End;
			public bool Active; public string Key; public DateTime StartT, LastT; public double Hi, Lo;
		}

		private readonly IctConfig cfg;
		private readonly IIctSink sink;
		private readonly List<IctBar> bars = new List<IctBar>();
		private readonly List<IctBar> htf = new List<IctBar>();
		private readonly List<Swing> swings = new List<Swing>();
		private readonly List<IctLevel> levels = new List<IctLevel>();
		private readonly RangeTracker asia, london, ny;
		private Swing htfHigh, htfLow;
		private int nextId = 1;
		private bool dayInit;
		private double dayHi, dayLo;
		private IctLevel pdh, pdl;

		public IctDir Bias { get; private set; }
		public double BiasLevel { get; private set; }
		public IctSetup Active { get; private set; }
		public DateTime TradingDay { get; private set; }
		public int TradesToday { get; private set; }
		public bool AsiaTraded { get; private set; }
		public bool NyTraded { get; private set; }
		public bool Paused { get; set; }
		public string PauseReason { get; set; }
		public string CurrentSession { get; private set; }
		public DateTime LastT { get; private set; }
		public double LastClose { get; private set; }
		public string LastEvent { get; private set; }
		public IList<IctLevel> Levels { get { return levels; } }

		public IctEngine(IctConfig config, IIctSink sink)
		{
			cfg = config;
			this.sink = sink;
			asia = new RangeTracker { Name = "Asia", Start = cfg.AsiaStart, End = cfg.AsiaEnd };
			london = new RangeTracker { Name = "London", Start = cfg.LondonStart, End = cfg.LondonEnd };
			ny = new RangeTracker { Name = "NY", Start = cfg.NyStart, End = cfg.NyEnd };
		}

		#region Helpers

		public static bool InWindow(TimeSpan tod, TimeSpan start, TimeSpan end)
		{
			if (start == end) return false;
			if (start < end) return tod >= start && tod < end;
			return tod >= start || tod < end;   // window crosses midnight
		}

		public DateTime TradingDayOf(DateTime et)
		{
			return et.TimeOfDay >= cfg.DayStart ? et.Date.AddDays(1) : et.Date;
		}

		private double Round(double price)
		{
			double r = Math.Round(price / cfg.TickSize, MidpointRounding.AwayFromZero) * cfg.TickSize;
			return Math.Round(r, 8);   // remove floating point noise such as 2525.1000000000004
		}

		public string Fmt(double price)
		{
			int decimals = 0;
			while (decimals < 6 && Math.Abs(cfg.TickSize * Math.Pow(10, decimals) - Math.Round(cfg.TickSize * Math.Pow(10, decimals))) > 1e-7)
				decimals++;
			return price.ToString("F" + decimals, CultureInfo.InvariantCulture);
		}

		private void Emit(string msg)
		{
			LastEvent = msg;
			sink.Log(msg);
		}

		private string TradeSessionAt(DateTime openEt)
		{
			TimeSpan tod = openEt.TimeOfDay;
			if (InWindow(tod, cfg.AsiaStart, cfg.AsiaEnd)) return "Asia";
			if (InWindow(tod, cfg.NyStart, cfg.NyEnd)) return "NY";
			return null;
		}

		private bool SessionEnabled(string s) { return s == "Asia" ? cfg.TradeAsia : s == "NY" && cfg.TradeNy; }
		private bool SessionTraded(string s) { return s == "Asia" ? AsiaTraded : NyTraded; }

		private RangeTracker TrackerFor(string session) { return session == "Asia" ? asia : ny; }

		#endregion

		#region Higher timeframe (bias)

		public void OnHtfBar(DateTime t, DateTime et, double o, double h, double l, double c)
		{
			IctBar b = new IctBar { Index = htf.Count, T = t, Et = et, O = o, H = h, L = l, C = c };
			htf.Add(b);
			int n = Math.Max(1, cfg.HtfSwingStrength);
			int k = htf.Count - 1 - n;
			if (k >= n)
			{
				if (IsPivot(htf, k, n, true))
				{
					htfHigh = new Swing { Index = k, Price = htf[k].H, IsHigh = true, T = htf[k].T };
					if (cfg.UseHtfSwingLevels)
						AddLevel(htf[k].H, true, IctLevelKind.SwingHtf, "1H high", htf[k].T, int.MaxValue, et.AddHours(cfg.HtfSwingMaxAgeHours));
				}
				if (IsPivot(htf, k, n, false))
				{
					htfLow = new Swing { Index = k, Price = htf[k].L, IsHigh = false, T = htf[k].T };
					if (cfg.UseHtfSwingLevels)
						AddLevel(htf[k].L, false, IctLevelKind.SwingHtf, "1H low", htf[k].T, int.MaxValue, et.AddHours(cfg.HtfSwingMaxAgeHours));
				}
			}

			if (htfHigh != null && !htfHigh.Broken && c > htfHigh.Price)
			{
				htfHigh.Broken = true;
				SetBias(IctDir.Long, htfHigh.Price, htfHigh.T, t);
			}
			if (htfLow != null && !htfLow.Broken && c < htfLow.Price)
			{
				htfLow.Broken = true;
				SetBias(IctDir.Short, htfLow.Price, htfLow.T, t);
			}
		}

		private void SetBias(IctDir dir, double level, DateTime fromT, DateTime toT)
		{
			bool changed = Bias != dir;
			Bias = dir;
			BiasLevel = level;
			sink.BiasChanged(dir, level, fromT, toT);
			if (changed)
				Emit(string.Format("1H bias is now {0} (close beyond 1H swing {1}).", dir == IctDir.Long ? "BULLISH" : "BEARISH", Fmt(level)));
		}

		private static bool IsPivot(List<IctBar> list, int k, int n, bool high)
		{
			for (int j = 1; j <= n; j++)
			{
				if (high)
				{
					if (!(list[k].H > list[k - j].H && list[k].H >= list[k + j].H)) return false;
				}
				else
				{
					if (!(list[k].L < list[k - j].L && list[k].L <= list[k + j].L)) return false;
				}
			}
			return true;
		}

		/// <summary>The liquidity price is expected to reach next in the bias direction.</summary>
		public IctLevel DrawOnLiquidity(IctDir dir, double fromPrice)
		{
			if (dir == IctDir.None) return null;
			bool wantHigh = dir == IctDir.Long;
			IctLevel best = null, bestMinor = null;
			foreach (IctLevel lv in levels)
			{
				if (!lv.Active || lv.IsHigh != wantHigh) continue;
				if (wantHigh ? lv.Price <= fromPrice : lv.Price >= fromPrice) continue;
				if (lv.Kind >= IctLevelKind.SwingHtf)
				{
					if (best == null || Math.Abs(lv.Price - fromPrice) < Math.Abs(best.Price - fromPrice)) best = lv;
				}
				else if (bestMinor == null || Math.Abs(lv.Price - fromPrice) < Math.Abs(bestMinor.Price - fromPrice))
					bestMinor = lv;
			}
			return best ?? bestMinor;
		}

		#endregion

		#region Levels

		private IctLevel AddLevel(double price, bool isHigh, int kind, string label, DateTime t, int expireIndex, DateTime expireEt)
		{
			IctLevel lv = new IctLevel
			{
				Id = nextId++, Price = price, IsHigh = isHigh, Kind = kind, Label = label, T = t,
				CreatedIndex = bars.Count - 1, ExpireIndex = expireIndex, ExpireEt = expireEt
			};

			// Equal highs / lows: two swing points within the tolerance.
			if (kind <= IctLevelKind.SwingHtf)
			{
				foreach (IctLevel other in levels)
				{
					if (!other.Active || other.IsHigh != isHigh || other.Kind > IctLevelKind.SwingHtf) continue;
					if (Math.Abs(other.Price - price) <= cfg.EqualTolTicks * cfg.TickSize + 1e-9)
					{
						string eq = isHigh ? "EQH" : "EQL";
						if (other.Label != eq) { other.Label = eq; sink.LevelChanged(other); }
						lv.Label = eq;
					}
				}
			}

			levels.Add(lv);
			sink.LevelChanged(lv);
			return lv;
		}

		private void ExpireLevels(IctBar b)
		{
			for (int i = levels.Count - 1; i >= 0; i--)
			{
				IctLevel lv = levels[i];
				if (lv.Active && (b.Index >= lv.ExpireIndex || b.Et >= lv.ExpireEt))
				{
					lv.Expired = true;
					lv.EndT = b.T;
					sink.LevelChanged(lv);
				}
				if (!lv.Active)
					levels.RemoveAt(i);
			}
		}

		private int LevelRank(IctLevel lv) { return lv.Kind; }

		#endregion

		#region 5-minute bars

		public void OnBar(DateTime t, DateTime et, double o, double h, double l, double c)
		{
			IctBar b = new IctBar { Index = bars.Count, T = t, Et = et, O = o, H = h, L = l, C = c };
			bars.Add(b);
			LastT = t;
			LastClose = c;
			DateTime openEt = et.AddMinutes(-cfg.BarMinutes);

			DateTime day = TradingDayOf(openEt);
			if (!dayInit || day != TradingDay)
				NewDay(day, b);
			dayHi = Math.Max(dayHi, h);
			dayLo = Math.Min(dayLo, l);

			UpdateTracker(asia, b, openEt, day);
			UpdateTracker(london, b, openEt, day);
			UpdateTracker(ny, b, openEt, day);
			string sess = TradeSessionAt(openEt);
			CurrentSession = sess;

			ExpireLevels(b);
			ConfirmLtfSwing();

			List<IctLevel> sweptLows = new List<IctLevel>(), sweptHighs = new List<IctLevel>();
			ProcessLevels(b, sweptLows, sweptHighs);

			if (Active != null)
				ManageActive(b, openEt);

			if (sweptLows.Count > 0 || sweptHighs.Count > 0)
				TryArm(b, openEt, sess, sweptLows, sweptHighs);

			foreach (IctLevel lv in sweptLows) sink.LevelChanged(lv);
			foreach (IctLevel lv in sweptHighs) sink.LevelChanged(lv);
		}

		private void NewDay(DateTime day, IctBar b)
		{
			if (dayInit && cfg.UsePrevDayLevels)
			{
				if (pdh != null && pdh.Active) { pdh.Expired = true; pdh.EndT = b.T; sink.LevelChanged(pdh); }
				if (pdl != null && pdl.Active) { pdl.Expired = true; pdl.EndT = b.T; sink.LevelChanged(pdl); }
				pdh = AddLevel(dayHi, true, IctLevelKind.PrevDay, "PDH", b.T, int.MaxValue, b.Et.AddHours(24));
				pdl = AddLevel(dayLo, false, IctLevelKind.PrevDay, "PDL", b.T, int.MaxValue, b.Et.AddHours(24));
			}
			dayInit = true;
			TradingDay = day;
			dayHi = b.H;
			dayLo = b.L;
			TradesToday = 0;
			AsiaTraded = false;
			NyTraded = false;
			sink.DayStarted(day);
		}

		private void UpdateTracker(RangeTracker r, IctBar b, DateTime openEt, DateTime day)
		{
			bool inside = InWindow(openEt.TimeOfDay, r.Start, r.End);
			string key = r.Name + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
			if (r.Active && (!inside || key != r.Key))
			{
				r.Active = false;
				sink.SessionRange(r.Name, r.Key, r.StartT, r.LastT, r.Hi, r.Lo, true);
				if (cfg.UseSessionLevels)
				{
					AddLevel(r.Hi, true, IctLevelKind.Session, r.Name + " high", r.StartT, int.MaxValue, b.Et.AddHours(20));
					AddLevel(r.Lo, false, IctLevelKind.Session, r.Name + " low", r.StartT, int.MaxValue, b.Et.AddHours(20));
				}
			}
			if (!inside) return;
			if (!r.Active)
			{
				r.Active = true;
				r.Key = key;
				r.StartT = b.T.AddMinutes(-cfg.BarMinutes);
				r.Hi = b.H;
				r.Lo = b.L;
			}
			r.Hi = Math.Max(r.Hi, b.H);
			r.Lo = Math.Min(r.Lo, b.L);
			r.LastT = b.T;
			sink.SessionRange(r.Name, r.Key, r.StartT, r.LastT, r.Hi, r.Lo, false);
		}

		private void ConfirmLtfSwing()
		{
			int n = Math.Max(1, cfg.LtfSwingStrength);
			int k = bars.Count - 1 - n;
			if (k < n) return;
			for (int side = 0; side < 2; side++)
			{
				bool high = side == 0;
				if (!IsPivot(bars, k, n, high)) continue;
				double p = high ? bars[k].H : bars[k].L;
				swings.Add(new Swing { Index = k, Price = p, IsHigh = high, T = bars[k].T });
				if (cfg.UseLtfSwingLevels)
					AddLevel(p, high, IctLevelKind.Swing5m, high ? "5m high" : "5m low", bars[k].T, k + cfg.LtfSwingMaxAgeBars, DateTime.MaxValue);
			}
			if (swings.Count > 400) swings.RemoveRange(0, swings.Count - 400);
		}

		private void ProcessLevels(IctBar b, List<IctLevel> sweptLows, List<IctLevel> sweptHighs)
		{
			foreach (IctLevel lv in levels)
			{
				if (!lv.Active || lv.CreatedIndex >= b.Index) continue;
				if (!lv.Taken)
				{
					bool taken = lv.IsHigh ? b.H > lv.Price : b.L < lv.Price;
					if (!taken) continue;
					lv.Taken = true;
					lv.TakenIndex = b.Index;
				}
				bool reclaimed = lv.IsHigh ? b.C < lv.Price : b.C > lv.Price;
				if (reclaimed)
				{
					lv.Swept = true;
					lv.EndT = b.T;
					if (lv.IsHigh) sweptHighs.Add(lv); else sweptLows.Add(lv);
				}
				else if (b.Index - lv.TakenIndex + 1 >= Math.Max(1, cfg.ReclaimBars))
				{
					lv.Broken = true;
					lv.EndT = b.T;
					sink.LevelChanged(lv);
				}
			}
		}

		#endregion

		#region Setups

		private bool DirAllowed(IctDir dir)
		{
			if (dir == IctDir.Long && !cfg.AllowLongs) return false;
			if (dir == IctDir.Short && !cfg.AllowShorts) return false;
			if (cfg.UseBias && Bias != dir) return false;
			return true;
		}

		private void TryArm(IctBar b, DateTime openEt, string sess, List<IctLevel> sweptLows, List<IctLevel> sweptHighs)
		{
			if (sess == null || !SessionEnabled(sess) || SessionTraded(sess)) return;
			if (Paused || TradesToday >= cfg.MaxTradesPerDay) return;
			if (Active != null && Active.Stage != IctStage.WaitingMss && Active.Stage != IctStage.WaitingZone) return;

			IctLevel low = Best(sweptLows), high = Best(sweptHighs);
			IctLevel pick = null;
			if (low != null && DirAllowed(IctDir.Long)) pick = low;
			if (high != null && DirAllowed(IctDir.Short) && (pick == null || Bias == IctDir.Short)) pick = high;
			if (pick == null) return;

			IctDir dir = pick.IsHigh ? IctDir.Short : IctDir.Long;

			// A deeper sweep in the same direction while waiting for the MSS: keep the setup, update it.
			if (Active != null && Active.Dir == dir && Active.Stage == IctStage.WaitingMss)
			{
				IctSetup cur = Active;
				cur.Level = pick;
				cur.SweepIndex = pick.TakenIndex;
				cur.SweepT = bars[pick.TakenIndex].T;
				pick.UsedForSetup = true;
				UpdateExtreme(cur, b);
				FindMssLevel(cur);
				Emit(string.Format("{0}: also swept {1} at {2}. MSS level now {3}.", sess, pick.Label, Fmt(pick.Price), Fmt(cur.MssLevel)));
				sink.SetupChanged(cur);
				Advance(cur, b);
				return;
			}
			if (Active != null)
				EndSetup(Active, "replaced by a newer sweep", b);

			IctSetup s = new IctSetup
			{
				Id = nextId++, Dir = dir, Session = sess, TradingDay = TradingDay, Stage = IctStage.WaitingMss,
				Level = pick, SweepIndex = pick.TakenIndex, SweepT = bars[pick.TakenIndex].T
			};
			pick.UsedForSetup = true;

			UpdateExtreme(s, b);

			if (!FindMssLevel(s))
			{
				Emit(string.Format("{0}: sweep of {1} ignored, no swing found for the market structure shift.", sess, pick.Label));
				return;
			}

			Active = s;
			Emit(string.Format("{0}: {1} sweep of {2} at {3}. Waiting for MSS: a close {4} {5}.",
				sess, dir == IctDir.Long ? "Sell-side" : "Buy-side", pick.Label, Fmt(pick.Price),
				dir == IctDir.Long ? "above" : "below", Fmt(s.MssLevel)));
			sink.SetupChanged(s);
			Advance(s, b);
		}

		/// <summary>Sweep extreme = lowest low (long) / highest high (short) since the level was taken.</summary>
		private void UpdateExtreme(IctSetup s, IctBar b)
		{
			int from = Math.Min(s.SweepIndex, s.Extreme != 0 ? s.ExtremeIndex : s.SweepIndex);
			s.ExtremeIndex = from;
			for (int i = from; i <= b.Index; i++)
			{
				if (s.IsLong ? bars[i].L <= bars[s.ExtremeIndex].L : bars[i].H >= bars[s.ExtremeIndex].H)
					s.ExtremeIndex = i;
			}
			s.Extreme = s.IsLong ? bars[s.ExtremeIndex].L : bars[s.ExtremeIndex].H;
			s.ExtremeT = bars[s.ExtremeIndex].T;
		}

		private IctLevel Best(List<IctLevel> list)
		{
			IctLevel best = null;
			foreach (IctLevel lv in list)
			{
				if (best == null || LevelRank(lv) > LevelRank(best)
					|| (LevelRank(lv) == LevelRank(best) && (lv.IsHigh ? lv.Price > best.Price : lv.Price < best.Price)))
					best = lv;
			}
			return best;
		}

		/// <summary>MSS level = the most recent 5m swing that formed before the sweep extreme.</summary>
		private bool FindMssLevel(IctSetup s)
		{
			bool wantHigh = s.IsLong;
			int oldest = Math.Max(0, s.ExtremeIndex - cfg.MssLookbackBars);
			for (int i = swings.Count - 1; i >= 0; i--)
			{
				Swing sw = swings[i];
				if (sw.IsHigh != wantHigh || sw.Index >= s.ExtremeIndex) continue;
				if (sw.Index < oldest) break;
				s.MssLevel = sw.Price;
				s.MssSwingIndex = sw.Index;
				s.MssSwingT = sw.T;
				return true;
			}
			// Fallback: the extreme of the 10 candles before the sweep.
			int from = Math.Max(0, s.ExtremeIndex - 10);
			if (from >= s.ExtremeIndex) return false;
			int best = from;
			for (int i = from; i < s.ExtremeIndex; i++)
			{
				if (wantHigh ? bars[i].H >= bars[best].H : bars[i].L <= bars[best].L) best = i;
			}
			s.MssLevel = wantHigh ? bars[best].H : bars[best].L;
			s.MssSwingIndex = best;
			s.MssSwingT = bars[best].T;
			return true;
		}

		private void ManageActive(IctBar b, DateTime openEt)
		{
			IctSetup s = Active;
			bool inSession = TradeSessionAt(openEt) == s.Session && TradingDayOf(openEt) == s.TradingDay;

			if (s.Stage == IctStage.WaitingMss || s.Stage == IctStage.WaitingZone)
			{
				if (!inSession) { EndSetup(s, "session ended before entry", b); return; }
				if (s.Stage == IctStage.WaitingMss)
				{
					// The sweep can extend lower (long) / higher (short) before the shift.
					if (s.IsLong ? b.L < s.Extreme : b.H > s.Extreme)
					{
						s.Extreme = s.IsLong ? b.L : b.H;
						s.ExtremeIndex = b.Index;
						s.ExtremeT = b.T;
						if (Math.Abs(s.Level.Price - s.Extreme) > cfg.StopPoints)
						{
							EndSetup(s, "sweep ran too far (more than the stop size) beyond the level", b);
							return;
						}
						FindMssLevel(s);
						sink.SetupChanged(s);
					}
				}
				Advance(s, b);
				return;
			}

			if (s.Stage == IctStage.OrderWorking && !s.CancelRequested)
			{
				string reason = null;
				if (!inSession) reason = "session ended before fill";
				else if (s.IsLong ? b.H >= s.Target : b.L <= s.Target) reason = "price reached the target without filling the entry";
				else if (s.IsLong ? b.C < s.Stop : b.C > s.Stop) reason = "price closed beyond the stop before fill";
				else if (b.Index - s.PlacedIndex >= cfg.MaxBarsToFill) reason = string.Format("not filled within {0} candles", cfg.MaxBarsToFill);
				if (reason != null)
				{
					s.CancelRequested = true;
					s.CancelReason = reason;
					Emit(string.Format("{0}: cancelling entry order, {1}.", s.Session, reason));
					sink.CancelOrder(s);   // the strategy calls NotifyOrderGone when it is cancelled
					return;
				}
			}
		}

		private void Advance(IctSetup s, IctBar b)
		{
			if (s.Stage == IctStage.WaitingMss)
			{
				bool closedBeyond = s.IsLong ? b.C > s.MssLevel : b.C < s.MssLevel;
				if (closedBeyond)
				{
					double range = b.H - b.L;
					double body = Math.Abs(b.C - b.O);
					bool rightColor = s.IsLong ? b.C > b.O : b.C < b.O;
					if (rightColor && (cfg.MssMinBodyPct <= 0 || (range > 0 && body / range * 100.0 >= cfg.MssMinBodyPct)))
					{
						s.MssIndex = b.Index;
						s.MssT = b.T;
						s.Stage = IctStage.WaitingZone;
						Emit(string.Format("{0}: market structure shift {1} at {2}. Looking for {3}.", s.Session,
							s.IsLong ? "up" : "down", Fmt(s.MssLevel),
							cfg.EntryModel == IctEntryModel.BreakerOnly ? "a breaker block" : "a fair value gap"));
						sink.SetupChanged(s);
					}
				}
				else if (b.Index - s.SweepIndex >= cfg.MaxBarsSweepToMss)
				{
					EndSetup(s, string.Format("no MSS within {0} candles of the sweep", cfg.MaxBarsSweepToMss), b);
					return;
				}
			}

			if (s.Stage != IctStage.WaitingZone) return;

			if (s.IsLong ? b.C < s.Extreme : b.C > s.Extreme)
			{
				EndSetup(s, "price closed back beyond the sweep extreme", b);
				return;
			}

			IctZone zone = null;
			if (cfg.EntryModel != IctEntryModel.BreakerOnly)
				zone = FindFvg(s, b);
			bool waitedEnough = b.Index - s.MssIndex >= cfg.FvgWaitBars;
			if (zone == null && cfg.EntryModel != IctEntryModel.FvgOnly && (waitedEnough || cfg.EntryModel == IctEntryModel.BreakerOnly))
				zone = FindBreaker(s, b);
			if (zone == null)
			{
				if (waitedEnough)
					EndSetup(s, cfg.EntryModel == IctEntryModel.FvgOnly ? "no fair value gap after the MSS" : "no fair value gap or breaker block after the MSS", b);
				return;
			}
			PlanOrder(s, zone, b);
		}

		private double EntryPrice(IctSetup s, IctZone z)
		{
			if (cfg.EntryLevel == IctEntryLevel.ZoneMiddle) return Round((z.Top + z.Bottom) / 2.0);
			return Round(s.IsLong ? z.Top : z.Bottom);
		}

		private bool Mitigated(IctSetup s, int fromIndex, double entry, IctBar b)
		{
			for (int j = fromIndex; j <= b.Index; j++)
			{
				if (s.IsLong ? bars[j].L <= entry : bars[j].H >= entry) return true;
			}
			return false;
		}

		private IctZone FindFvg(IctSetup s, IctBar b)
		{
			double minGap = cfg.MinFvgTicks * cfg.TickSize - 1e-9;
			for (int i = b.Index; i >= s.ExtremeIndex + 2; i--)
			{
				IctBar a = bars[i - 2], c = bars[i];
				double top, bottom;
				if (s.IsLong) { bottom = a.H; top = c.L; }
				else { top = a.L; bottom = c.H; }
				if (top - bottom < minGap) continue;
				IctZone z = new IctZone { Kind = "FVG", Top = top, Bottom = bottom, T = bars[i - 1].T, Index = i - 1 };
				double entry = EntryPrice(s, z);
				if (i + 1 <= b.Index && Mitigated(s, i + 1, entry, b)) continue;
				return z;
			}
			return null;
		}

		private IctZone FindBreaker(IctSetup s, IctBar b)
		{
			int last = s.MssSwingIndex, first = Math.Max(0, s.MssSwingIndex - 4);
			for (int j = last; j >= first; j--)
			{
				IctBar k = bars[j];
				bool candidate = s.IsLong ? k.C > k.O : k.C < k.O;   // last up-close (long) / down-close (short) candle
				if (!candidate) continue;
				IctZone z = new IctZone { Kind = "Breaker", Top = k.H, Bottom = k.L, T = k.T, Index = j };
				if (s.IsLong ? z.Bottom <= s.Extreme : z.Top >= s.Extreme) return null;
				double entry = EntryPrice(s, z);
				if (s.IsLong ? entry >= b.C : entry <= b.C) return null;
				if (Mitigated(s, s.MssIndex + 1, entry, b)) return null;
				return z;
			}
			return null;
		}

		private void PlanOrder(IctSetup s, IctZone z, IctBar b)
		{
			int d = s.IsLong ? 1 : -1;
			double entry = EntryPrice(s, z);
			double tick = cfg.TickSize;

			double fixedStop = Round(entry - d * cfg.StopPoints);
			RangeTracker r = TrackerFor(s.Session);
			double sessExtreme = s.IsLong ? Math.Min(r.Lo, s.Extreme) : Math.Max(r.Hi, s.Extreme);
			double sessStop = Round(sessExtreme - d * cfg.StopBufferTicks * tick);
			bool sessValid = s.IsLong ? sessStop < entry : sessStop > entry;

			double stop; string why;
			if (cfg.StopMode == IctStopMode.FixedPointsOnly || !sessValid)
			{ stop = fixedStop; why = cfg.StopPoints + " points"; }
			else if (cfg.StopMode == IctStopMode.SessionHighLowOnly)
			{ stop = sessStop; why = "session " + (s.IsLong ? "low" : "high"); }
			else
			{
				bool sessCloser = Math.Abs(entry - sessStop) < Math.Abs(entry - fixedStop);
				stop = sessCloser ? sessStop : fixedStop;
				why = sessCloser ? "session " + (s.IsLong ? "low" : "high") + " (smaller loss)" : cfg.StopPoints + " points (smaller loss)";
			}
			if (Math.Abs(entry - stop) < cfg.MinStopTicks * tick - 1e-9)
			{
				stop = Round(entry - d * cfg.MinStopTicks * tick);
				why = "minimum stop " + cfg.MinStopTicks + " ticks";
			}
			double target = Round(entry + d * cfg.TargetPoints);

			// Already ran to the target since the MSS: the move is gone.
			for (int j = s.MssIndex; j <= b.Index; j++)
			{
				if (s.IsLong ? bars[j].H >= target : bars[j].L <= target)
				{
					EndSetup(s, "price already reached the target level", b);
					return;
				}
			}

			if (cfg.RequireRoomToDraw)
			{
				IctLevel draw = DrawOnLiquidity(s.Dir, entry);
				if (draw != null && Math.Abs(draw.Price - entry) < cfg.TargetPoints)
				{
					EndSetup(s, string.Format("liquidity target {0} ({1}) is closer than the profit target", Fmt(draw.Price), draw.Label), b);
					return;
				}
			}

			s.Zone = z;
			s.Entry = entry;
			s.Stop = stop;
			s.Target = target;
			s.StopReason = why;
			s.Stage = IctStage.OrderWorking;
			s.PlacedIndex = b.Index;
			s.PlacedT = b.T;
			Emit(string.Format("{0}: {1} limit at {2} in {3} {4}-{5}. Stop {6} ({7}), target {8}.", s.Session,
				s.IsLong ? "BUY" : "SELL", Fmt(entry), z.Kind, Fmt(z.Bottom), Fmt(z.Top), Fmt(stop), why, Fmt(target)));
			sink.SetupChanged(s);
			sink.PlaceOrder(s);   // must be the last call: the strategy may report back synchronously
		}

		private void EndSetup(IctSetup s, string reason, IctBar b)
		{
			s.Stage = IctStage.Done;
			s.Result = reason;
			s.EndT = b != null ? b.T : LastT;
			if (Active == s) Active = null;
			Emit(string.Format("{0}: setup ended, {1}.", s.Session, reason));
			sink.SetupChanged(s);
		}

		#endregion

		#region Order feedback from the strategy

		public void NotifyFilled(double price, DateTime t)
		{
			IctSetup s = Active;
			if (s == null || s.Stage == IctStage.InTrade || s.Stage == IctStage.Done) return;
			s.Stage = IctStage.InTrade;
			s.FillPrice = price;
			s.FillT = t;
			TradesToday++;
			if (s.Session == "Asia") AsiaTraded = true; else NyTraded = true;
			Emit(string.Format("{0}: {1} filled at {2}. Trade {3} of {4} today.", s.Session, s.IsLong ? "LONG" : "SHORT",
				Fmt(price), TradesToday, cfg.MaxTradesPerDay));
			sink.SetupChanged(s);
		}

		public void NotifyOrderGone(string reason)
		{
			IctSetup s = Active;
			if (s == null || s.Stage != IctStage.OrderWorking) return;
			s.Stage = IctStage.Done;
			s.Result = s.CancelRequested ? "cancelled: " + s.CancelReason : reason;
			s.EndT = LastT;
			Active = null;
			sink.SetupChanged(s);
		}

		public void NotifyFlat(double pnl, double exitPrice, DateTime t)
		{
			IctSetup s = Active;
			if (s == null || s.Stage != IctStage.InTrade) return;
			s.Stage = IctStage.Done;
			s.Pnl = pnl;
			s.ExitPrice = exitPrice;
			s.EndT = t;
			string how = s.IsLong
				? (exitPrice >= s.Target - cfg.TickSize / 2 ? "target" : exitPrice <= s.Stop + cfg.TickSize / 2 ? "stop" : "exit")
				: (exitPrice <= s.Target + cfg.TickSize / 2 ? "target" : exitPrice >= s.Stop - cfg.TickSize / 2 ? "stop" : "exit");
			s.Result = string.Format("{0} {1}", how.ToUpperInvariant(), Money(pnl));
			Active = null;
			Emit(string.Format("{0}: trade closed at {1} ({2}).", s.Session, Fmt(exitPrice), s.Result));
			sink.SetupChanged(s);
		}

		/// <summary>The user dragged a line on the chart: keep the setup in step with the live orders.</summary>
		public void UpdatePrices(double entry, double stop, double target)
		{
			if (Active == null) return;
			Active.Entry = entry;
			Active.Stop = stop;
			Active.Target = target;
			sink.SetupChanged(Active);
		}

		public static string Money(double v)
		{
			string s = Math.Abs(v).ToString("#,0", CultureInfo.InvariantCulture);
			return (v < 0 ? "-$" : "+$") + s;
		}

		#endregion
	}
}
