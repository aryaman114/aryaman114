// =====================================================================================
//  ICT NY Scalper  -  NinjaTrader 8 strategy  (MGC, New York session, 10-15 point scalps)
// -------------------------------------------------------------------------------------
//  Model: "NY Open Liquidity Raid" (Judas swing + FVG)
//    Levels  : previous day H/L, Asia H/L (20:00-00:00), London H/L (02:00-05:00),
//              overnight H/L (18:00-08:20), all in New York time
//    Bias    : last 15m break of structure (default), or London direction
//    Sweep   : from the 08:20 COMEX open, price takes a level AGAINST the bias
//    Confirm : within 30 min, a 5m candle closes back inside the level AND a 1m MSS
//              (close through the last 1m swing, body >= 1.5 points)
//    Entry   : limit at the 1m FVG of that move (edge if the gap < 2 points, else midpoint),
//              only inside 08:35-09:30 or 10:00-11:00
//    Stop    : 1 point beyond the sweep wick, max 8 points (the trade is skipped if wider)
//    Targets : TP1 +10 points (half), TP2 +15 points or the next opposite level, whichever is
//              closer; the stop moves to breakeven when TP1 is reached
//    Day     : max 2 trades; stop after 1 win or 2 losses; flat by 12:00
//    Filters : 5m ATR(14) >= 1.5 points, buy only below / sell only above the overnight midpoint,
//              skip-dates (FOMC) and late-start dates (CPI/NFP: start 08:45)
//  Apply to a 1-MINUTE MGC chart (the 5m and 15m series are added by the strategy).
//
//  DISCLAIMER: For education and research. Futures trading carries substantial risk.
//  Backtest and run on Sim101 / Playback before any live or prop-firm account.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Indicators;
#endregion

public enum NyBiasMode
{
    Structure15m,     // direction of the last 15m break of structure
    LondonDirection   // London took the Asia high only -> bullish; Asia low only -> bearish
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class IctNyScalper : Strategy
    {
        #region Private types and fields

        private enum SetupState { Idle, Swept, Pending, InTrade }

        private class SwingPoint
        {
            public int Bar;
            public double Price;
        }

        private class KeyLevel
        {
            public string Name;
            public double Price;
            public int    Bar;
            public bool   IsHigh;
            public bool   Swept;
        }

        private class RangeTracker
        {
            public bool   Active;
            public bool   Done;
            public double Hi, Lo;
            public int    HiBar, LoBar;
        }

        private const string LongA  = "NY_L1";   // TP1 half
        private const string LongB  = "NY_L2";   // TP2 runner
        private const string ShortA = "NY_S1";
        private const string ShortB = "NY_S2";
        private const string LiveEntryTag = "NYS_LIVE_ENTRY";
        private const string LiveStopTag  = "NYS_LIVE_STOP";
        private const string LiveTp1Tag   = "NYS_LIVE_TP1";
        private const string LiveTp2Tag   = "NYS_LIVE_TP2";
        private const int    TradingDayStartHour = 18;

        // 1m structure
        private readonly List<SwingPoint> swingHighs = new List<SwingPoint>();
        private readonly List<SwingPoint> swingLows  = new List<SwingPoint>();

        // Key levels
        private readonly List<KeyLevel> levels = new List<KeyLevel>();
        private readonly List<KeyLevel> sweptThisBar = new List<KeyLevel>();
        private readonly RangeTracker dayRange       = new RangeTracker();
        private readonly RangeTracker asiaRange      = new RangeTracker();
        private readonly RangeTracker londonRange    = new RangeTracker();
        private readonly RangeTracker overnightRange = new RangeTracker();

        // 15m bias
        private int    bias15;
        private double sh15 = double.NaN, sl15 = double.NaN;
        private bool   sh15Broken, sl15Broken;

        // Filters
        private ATR atr5;
        private readonly HashSet<DateTime> skipDates = new HashSet<DateTime>();
        private readonly HashSet<DateTime> lateDates = new HashSet<DateTime>();

        // Day
        private TimeZoneInfo easternZone;
        private DateTime tradingDay = DateTime.MinValue;
        private int    tradesToday, winsToday, lossesToday;
        private double pnlToday;
        private bool   dayLocked;
        private DateTime nowEt;

        // Setup
        private SetupState state = SetupState.Idle;
        private int    direction;
        private int    setupId;
        private string tag = string.Empty;
        private int    sweepBar;
        private double sweepExtreme;
        private KeyLevel sweptLevel;
        private bool   backInside;
        private bool   mssDone;
        private int    mssSwingBar;
        private double mssLevel;
        private double zoneTop, zoneBottom;
        private int    zoneStartBar;
        private string zoneName = string.Empty;
        private double entryPrice, stopPrice, tp1Price, tp2Price;
        private string tp2Source = string.Empty;
        private int    qtyA, qtyB;
        private int    orderBar;
        private Order  entryOrderA, entryOrderB;
        private bool   fillCounted;
        private int    tradeCountAtEntry;
        private bool   breakevenDone;

        // Draggable lines (real time)
        private HorizontalLine liveEntryLine, liveStopLine, liveTp1Line, liveTp2Line;
        private DateTime lastLineSync = DateTime.MinValue;

        private SimpleFont labelFont, dashFont;

        #endregion

        #region Lifecycle

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "NY Open Liquidity Raid for MGC: sweep of Asia/London/overnight/previous-day liquidity, "
                            + "5m close back inside + 1m MSS, 1m FVG entry, TP1 10 / TP2 15 points.";
                Name = "IctNyScalper";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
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
                BarsRequiredToTrade = 30;
                IsInstantiatedOnEachOptimizationIteration = true;

                // 1. Times (New York, HHMM)
                ComexOpen     = 820;
                Window1Start  = 835;
                Window1End    = 930;
                Window2Start  = 1000;
                Window2End    = 1100;
                LateStartTime = 845;
                FlattenTime   = 1200;
                AsiaStart     = 2000;
                AsiaEnd       = 0;
                LondonStart   = 200;
                LondonEnd     = 500;

                // 2. Risk
                Contracts            = 2;
                MaxStopPoints        = 8;
                StopBufferPoints     = 1;
                Tp1Points            = 10;
                Tp2Points            = 15;
                UseOppositeLevel     = true;
                BreakevenOffsetTicks = 2;
                MaxTradesPerDay      = 2;
                StopAfterWins        = 1;
                StopAfterLosses      = 2;

                // 3. Setup
                BiasMode              = NyBiasMode.Structure15m;
                Bias15mSwingStrength  = 2;
                SwingStrength1m       = 2;
                SweepValidityMinutes  = 30;
                MinMssBodyPoints      = 1.5;
                MinFvgPoints          = 0.3;
                SmallFvgPoints        = 2;
                EntryExpiryBars       = 15;
                CancelIfTp1First      = true;

                // 4. Filters
                MinAtr5mPoints     = 1.5;
                UsePremiumDiscount = true;
                SkipDates          = string.Empty;
                LateStartDates     = string.Empty;

                // 5. Chart
                ShowDrawings          = true;
                AllowLineModification = true;
                ShowLevels            = true;
                BullZoneBrush  = Brushes.DodgerBlue;
                BearZoneBrush  = Brushes.DarkOrange;
                EntryBrush     = Brushes.RoyalBlue;
                StopBrush      = Brushes.Red;
                TargetBrush    = Brushes.LimeGreen;
                LiquidityBrush = Brushes.Magenta;
                MssBrush       = Brushes.Gray;
                TextBrush      = Brushes.DimGray;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 5);    // BarsInProgress 1: back-inside close + ATR
                AddDataSeries(BarsPeriodType.Minute, 15);   // BarsInProgress 2: bias
            }
            else if (State == State.DataLoaded)
            {
                try { easternZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch { easternZone = TimeZoneInfo.Local; }

                labelFont = new SimpleFont("Arial", 10);
                dashFont  = new SimpleFont("Consolas", 12);
                atr5 = ATR(BarsArray[1], 14);

                ParseDates(SkipDates, skipDates);
                ParseDates(LateStartDates, lateDates);

                if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 1)
                    Print(Name + ": this model is built for a 1-minute primary chart (current: " + BarsPeriod + ").");
            }
            else if (State == State.Realtime)
            {
                if (entryOrderA != null) entryOrderA = GetRealtimeOrder(entryOrderA);
                if (entryOrderB != null) entryOrderB = GetRealtimeOrder(entryOrderB);
            }
        }

        #endregion

        #region Main loop

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == 2) { Update15mBias(); return; }
            if (BarsInProgress == 1) { On5mBar(); return; }
            if (BarsInProgress != 0) return;

            nowEt = ToEastern(Time[0]);
            RollTradingDay(nowEt);
            UpdateSwings();
            UpdateRanges(nowEt);
            MarkSweeps();

            if (state == SetupState.InTrade && Position.MarketPosition == MarketPosition.Flat)
                FinalizeTrade();
            else if (state == SetupState.InTrade)
                ManageBreakeven(High[0], Low[0], Close[0]);

            HandleFlatten();

            if (CurrentBar >= BarsRequiredToTrade)
            {
                if (state == SetupState.Idle && CanStartSetup())
                    TryDetectSweep();
                if (state == SetupState.Swept)
                    ProcessSwept();
                if (state == SetupState.Pending)
                    ProcessPending();
            }

            if (ShowDrawings)
            {
                if (State == State.Realtime && AllowLineModification
                    && (state == SetupState.Pending || state == SetupState.InTrade) && liveEntryLine == null)
                    CreateLiveLines();
                DrawLevels();
                DrawActiveTrade();
                DrawDashboard();
            }
        }

        // 5m: has a candle closed back inside the swept level?
        private void On5mBar()
        {
            if (state != SetupState.Swept || backInside || sweptLevel == null)
                return;
            if (direction == 1 ? Close[0] > sweptLevel.Price : Close[0] < sweptLevel.Price)
                backInside = true;
        }

        #endregion

        #region Bias

        private void Update15mBias()
        {
            int n = Bias15mSwingStrength;
            if (CurrentBar < 2 * n)
                return;

            if (IsPivotHigh(n, n)) { sh15 = High[n]; sh15Broken = false; }
            if (IsPivotLow(n, n))  { sl15 = Low[n];  sl15Broken = false; }

            // the most recent break of structure sets the bias; each swing can be broken once
            bool bullBos = !double.IsNaN(sh15) && !sh15Broken && Close[0] > sh15;
            bool bearBos = !double.IsNaN(sl15) && !sl15Broken && Close[0] < sl15;
            if (bullBos) sh15Broken = true;
            if (bearBos) sl15Broken = true;

            if (bullBos && bearBos) bias15 = Close[0] >= Open[0] ? 1 : -1;
            else if (bullBos)       bias15 = 1;
            else if (bearBos)       bias15 = -1;
        }

        private int CurrentBias()
        {
            if (BiasMode == NyBiasMode.Structure15m)
                return bias15;

            // London direction: London took the Asia high only -> bullish, the Asia low only -> bearish
            if (!asiaRange.Done || !londonRange.Done)
                return 0;
            bool tookHigh = londonRange.Hi > asiaRange.Hi;
            bool tookLow  = londonRange.Lo < asiaRange.Lo;
            if (tookHigh && !tookLow) return 1;
            if (tookLow && !tookHigh) return -1;
            return 0;
        }

        #endregion

        #region 1m swings

        private bool IsPivotHigh(int barsAgo, int strength)
        {
            for (int k = 1; k <= strength; k++)
            {
                if (High[barsAgo] <= High[barsAgo + k]) return false;
                if (High[barsAgo] <  High[barsAgo - k]) return false;
            }
            return true;
        }

        private bool IsPivotLow(int barsAgo, int strength)
        {
            for (int k = 1; k <= strength; k++)
            {
                if (Low[barsAgo] >= Low[barsAgo + k]) return false;
                if (Low[barsAgo] >  Low[barsAgo - k]) return false;
            }
            return true;
        }

        private void UpdateSwings()
        {
            int m = SwingStrength1m;
            if (CurrentBar < 2 * m)
                return;
            if (IsPivotHigh(m, m)) swingHighs.Add(new SwingPoint { Bar = CurrentBar - m, Price = High[m] });
            if (IsPivotLow(m, m))  swingLows.Add(new SwingPoint  { Bar = CurrentBar - m, Price = Low[m] });
            while (swingHighs.Count > 300) swingHighs.RemoveAt(0);
            while (swingLows.Count > 300)  swingLows.RemoveAt(0);
        }

        private static SwingPoint LastSwing(List<SwingPoint> list)
        {
            return list.Count > 0 ? list[list.Count - 1] : null;
        }

        #endregion

        #region Time, day and key levels

        private DateTime ToEastern(DateTime t)
        {
            try
            {
                return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified),
                    NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, easternZone);
            }
            catch
            {
                return t;
            }
        }

        private static int ToMinutes(int hhmm)
        {
            return (hhmm / 100) * 60 + (hhmm % 100);
        }

        private static int MinuteOfDay(DateTime t)
        {
            return t.Hour * 60 + t.Minute;
        }

        private static bool InWindow(int minuteOfDay, int startHhmm, int endHhmm)
        {
            int s = ToMinutes(startHhmm), e = ToMinutes(endHhmm);
            if (s == e) return false;
            return s < e ? (minuteOfDay >= s && minuteOfDay < e)
                         : (minuteOfDay >= s || minuteOfDay < e);
        }

        private static void ParseDates(string text, HashSet<DateTime> target)
        {
            target.Clear();
            if (string.IsNullOrWhiteSpace(text))
                return;
            foreach (string part in text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                DateTime d;
                if (DateTime.TryParseExact(part.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                    target.Add(d.Date);
            }
        }

        private void RollTradingDay(DateTime et)
        {
            DateTime day = et.AddHours(24 - TradingDayStartHour).Date;
            if (day == tradingDay)
            {
                ExtendRange(dayRange);
                return;
            }

            levels.Clear();
            if (dayRange.Active)
            {
                AddLevel("PDH", dayRange.Hi, dayRange.HiBar, true);
                AddLevel("PDL", dayRange.Lo, dayRange.LoBar, false);
            }
            StartRange(dayRange);
            asiaRange.Active = asiaRange.Done = false;
            londonRange.Active = londonRange.Done = false;
            overnightRange.Active = overnightRange.Done = false;

            tradingDay  = day;
            tradesToday = winsToday = lossesToday = 0;
            pnlToday    = 0;
            dayLocked   = false;
        }

        private void StartRange(RangeTracker r)
        {
            r.Active = true;
            r.Done   = false;
            r.Hi = High[0]; r.HiBar = CurrentBar;
            r.Lo = Low[0];  r.LoBar = CurrentBar;
        }

        private void ExtendRange(RangeTracker r)
        {
            if (!r.Active) return;
            if (High[0] > r.Hi) { r.Hi = High[0]; r.HiBar = CurrentBar; }
            if (Low[0]  < r.Lo) { r.Lo = Low[0];  r.LoBar = CurrentBar; }
        }

        private void TrackWindow(RangeTracker r, bool inWindow, string name)
        {
            if (inWindow)
            {
                if (!r.Active && !r.Done) StartRange(r);
                else ExtendRange(r);
                return;
            }
            if (!r.Active)
                return;
            r.Active = false;
            r.Done   = true;
            AddLevel(name + " high", r.Hi, r.HiBar, true);
            AddLevel(name + " low",  r.Lo, r.LoBar, false);
        }

        private void UpdateRanges(DateTime et)
        {
            int m = MinuteOfDay(et.AddMinutes(-BarsPeriod.Value));   // bar open time
            TrackWindow(asiaRange,      InWindow(m, AsiaStart, AsiaEnd),                  "Asia");
            TrackWindow(londonRange,    InWindow(m, LondonStart, LondonEnd),              "London");
            TrackWindow(overnightRange, InWindow(m, TradingDayStartHour * 100, ComexOpen), "ON");
        }

        private void AddLevel(string name, double price, int bar, bool isHigh)
        {
            levels.Add(new KeyLevel { Name = name, Price = price, Bar = bar, IsHigh = isHigh });
        }

        private void MarkSweeps()
        {
            sweptThisBar.Clear();
            foreach (KeyLevel kl in levels)
            {
                if (kl.Swept || kl.Bar >= CurrentBar)
                    continue;
                if (kl.IsHigh ? High[0] > kl.Price : Low[0] < kl.Price)
                {
                    kl.Swept = true;
                    sweptThisBar.Add(kl);
                }
            }
        }

        #endregion

        #region Filters and windows

        private bool IsSkipDay()
        {
            return skipDates.Contains(nowEt.Date);
        }

        private bool InEntryWindow()
        {
            int now = MinuteOfDay(nowEt);
            int w1Start = Window1Start;
            if (lateDates.Contains(nowEt.Date) && ToMinutes(LateStartTime) > ToMinutes(w1Start))
                w1Start = LateStartTime;
            return InWindow(now, w1Start, Window1End) || InWindow(now, Window2Start, Window2End);
        }

        private bool InHuntingTime()
        {
            return InWindow(MinuteOfDay(nowEt), ComexOpen, Window2End);
        }

        private bool AtrOk()
        {
            if (MinAtr5mPoints <= 0) return true;
            if (CurrentBars[1] < 15) return false;
            return atr5[0] >= MinAtr5mPoints;
        }

        private bool InFlattenWindow()
        {
            int now = MinuteOfDay(nowEt);
            int f = ToMinutes(FlattenTime);
            return now >= f && now < TradingDayStartHour * 60;
        }

        private void HandleFlatten()
        {
            if (!InFlattenWindow())
                return;
            if (Position.MarketPosition != MarketPosition.Flat)
                ExitAll("Time flatten");
            if (state == SetupState.Swept || state == SetupState.Pending)
                ResetSetup("Time over");
        }

        private bool CanStartSetup()
        {
            return CurrentBias() != 0
                && !dayLocked
                && !IsSkipDay()
                && InHuntingTime()
                && !InFlattenWindow()
                && AtrOk()
                && tradesToday < MaxTradesPerDay
                && Position.MarketPosition == MarketPosition.Flat;
        }

        private void ExitAll(string name)
        {
            if (Position.MarketPosition == MarketPosition.Long)
            {
                ExitLong(name + " 1", LongA);
                ExitLong(name + " 2", LongB);
            }
            else if (Position.MarketPosition == MarketPosition.Short)
            {
                ExitShort(name + " 1", ShortA);
                ExitShort(name + " 2", ShortB);
            }
        }

        #endregion

        #region Setup state machine

        private void TryDetectSweep()
        {
            int bias = CurrentBias();
            bool bull = bias == 1;

            KeyLevel best = null;
            foreach (KeyLevel kl in sweptThisBar)
            {
                if (kl.IsHigh == bull)   // longs need a low taken, shorts a high
                    continue;
                if (best == null || (bull ? kl.Price < best.Price : kl.Price > best.Price))
                    best = kl;
            }
            if (best == null)
                return;

            SwingPoint leg = LastSwing(bull ? swingHighs : swingLows);
            if (leg == null)
                return;

            direction    = bias;
            setupId++;
            tag          = "NYS" + setupId + "_";
            sweepBar     = CurrentBar;
            sweepExtreme = bull ? Low[0] : High[0];
            sweptLevel   = best;
            backInside   = false;
            mssDone      = false;
            mssSwingBar  = leg.Bar;
            mssLevel     = leg.Price;
            state        = SetupState.Swept;

            if (ShowDrawings)
            {
                Draw.Line(this, tag + "liq", false, CurrentBar - best.Bar, best.Price, 0, best.Price,
                    LiquidityBrush, DashStyleHelper.Dash, 2);
                DrawLabel(tag + "liqLbl", best.Name + " sweep", 0, best.Price, bull ? -14 : 14, LiquidityBrush);
                if (bull) Draw.TriangleUp(this, tag + "sw", false, 0, Low[0] - 4 * TickSize, LiquidityBrush);
                else      Draw.TriangleDown(this, tag + "sw", false, 0, High[0] + 4 * TickSize, LiquidityBrush);
            }
        }

        private void ProcessSwept()
        {
            bool bull = direction == 1;

            if (CurrentBias() != direction) { ResetSetup("Bias changed"); return; }

            if (!mssDone)
            {
                sweepExtreme = bull ? Math.Min(sweepExtreme, Low[0]) : Math.Max(sweepExtreme, High[0]);

                SwingPoint latest = LastSwing(bull ? swingHighs : swingLows);
                if (latest != null && latest.Bar > mssSwingBar)
                {
                    mssSwingBar = latest.Bar;
                    mssLevel    = latest.Price;
                }

                bool broke = bull ? Close[0] > mssLevel : Close[0] < mssLevel;
                if (broke && Math.Abs(Close[0] - Open[0]) >= MinMssBodyPoints)
                {
                    mssDone = true;
                    if (ShowDrawings)
                    {
                        Draw.Line(this, tag + "mss", false, CurrentBar - mssSwingBar, mssLevel, 0, mssLevel,
                            MssBrush, DashStyleHelper.Solid, 2);
                        DrawLabel(tag + "mssLbl", "MSS", (CurrentBar - mssSwingBar) / 2, mssLevel, bull ? 12 : -12, MssBrush);
                    }
                }
            }
            else if (bull ? Low[0] < sweepExtreme : High[0] > sweepExtreme)
            {
                ResetSetup("MSS failed");
                return;
            }

            if (mssDone && backInside && InEntryWindow())
            {
                if (FindFvg())
                    PlaceEntry();
                else
                    ResetSetup("No 1m FVG");
                return;
            }

            if (CurrentBar - sweepBar >= SweepValidityMinutes)
                ResetSetup(!mssDone ? "No MSS in time" : !backInside ? "No 5m close back inside" : "Outside entry window");
        }

        // 1m FVG in the move away from the sweep (middle candle at or after the sweep candle)
        private bool FindFvg()
        {
            bool bull = direction == 1;
            int maxI = CurrentBar - sweepBar - 1;
            for (int i = 0; i <= maxI && i + 2 <= CurrentBar; i++)
            {
                double top    = bull ? Low[i]      : Low[i + 2];
                double bottom = bull ? High[i + 2] : High[i];
                double size   = top - bottom;
                if (size <= 0 || size < MinFvgPoints)
                    continue;

                bool small = size < SmallFvgPoints;
                double raw = small ? (bull ? top : bottom) : (top + bottom) / 2.0;
                double entry = RoundTick(raw);

                if (bull ? entry >= Close[0] : entry <= Close[0])
                    continue;
                bool touched = false;
                for (int j = 0; j < i; j++)
                    if (bull ? Low[j] <= entry : High[j] >= entry) { touched = true; break; }
                if (touched)
                    continue;

                zoneTop = top; zoneBottom = bottom; zoneStartBar = CurrentBar - (i + 2);
                zoneName = small ? "FVG touch" : "FVG CE";
                entryPrice = entry;
                return true;
            }
            return false;
        }

        private void PlaceEntry()
        {
            bool bull = direction == 1;

            // premium / discount: buy below, sell above the overnight midpoint
            if (UsePremiumDiscount && overnightRange.Done)
            {
                double mid = (overnightRange.Hi + overnightRange.Lo) / 2.0;
                if (bull ? entryPrice > mid : entryPrice < mid)
                {
                    ResetSetup(bull ? "Entry in premium" : "Entry in discount");
                    return;
                }
            }

            stopPrice = RoundTick(bull ? sweepExtreme - StopBufferPoints : sweepExtreme + StopBufferPoints);
            double risk = Math.Abs(entryPrice - stopPrice);
            if (risk <= 0 || risk > MaxStopPoints)
            {
                ResetSetup("Stop " + risk.ToString("0.0") + " pts > max");
                return;
            }

            tp1Price  = RoundTick(bull ? entryPrice + Tp1Points : entryPrice - Tp1Points);
            tp2Price  = RoundTick(bull ? entryPrice + Tp2Points : entryPrice - Tp2Points);
            tp2Source = Tp2Points.ToString("0.##") + " pts";

            // TP2 = the closer of +15 points and the next opposite level beyond TP1
            if (UseOppositeLevel)
            {
                KeyLevel opp = null;
                foreach (KeyLevel kl in levels)
                {
                    if (kl.Swept || kl.IsHigh != bull)
                        continue;
                    if (bull ? kl.Price <= tp1Price + TickSize : kl.Price >= tp1Price - TickSize)
                        continue;
                    if (opp == null || (bull ? kl.Price < opp.Price : kl.Price > opp.Price))
                        opp = kl;
                }
                if (opp != null)
                {
                    double cand = RoundTick(bull ? opp.Price - TickSize : opp.Price + TickSize);
                    if (bull ? cand < tp2Price : cand > tp2Price)
                    {
                        tp2Price  = cand;
                        tp2Source = opp.Name;
                    }
                }
            }

            // Split: half at TP1, the rest at TP2. With 1 contract it all goes to TP2 (breakeven at TP1).
            qtyA = Contracts >= 2 ? Contracts / 2 : 0;
            qtyB = Contracts - qtyA;

            string sigA = bull ? LongA : ShortA;
            string sigB = bull ? LongB : ShortB;
            if (qtyA > 0)
            {
                SetStopLoss(sigA, CalculationMode.Price, stopPrice, false);
                SetProfitTarget(sigA, CalculationMode.Price, tp1Price);
            }
            SetStopLoss(sigB, CalculationMode.Price, stopPrice, false);
            SetProfitTarget(sigB, CalculationMode.Price, tp2Price);

            fillCounted   = false;
            breakevenDone = false;
            orderBar      = CurrentBar;
            state         = SetupState.Pending;

            if (bull)
            {
                if (qtyA > 0) EnterLongLimit(0, true, qtyA, entryPrice, sigA);
                EnterLongLimit(0, true, qtyB, entryPrice, sigB);
            }
            else
            {
                if (qtyA > 0) EnterShortLimit(0, true, qtyA, entryPrice, sigA);
                EnterShortLimit(0, true, qtyB, entryPrice, sigB);
            }

            Print(string.Format("{0} {1} {2} limit {3} | SL {4} | TP1 {5} | TP2 {6} ({7}) | {8}",
                Time[0], Name, bull ? "BUY" : "SELL", entryPrice, stopPrice, tp1Price, tp2Price, tp2Source, zoneName));

            if (ShowDrawings)
            {
                DrawActiveTrade();
                if (State == State.Realtime && AllowLineModification)
                    CreateLiveLines();
            }
        }

        private void ProcessPending()
        {
            bool bull = direction == 1;
            string reason = null;
            if (CurrentBar - orderBar >= EntryExpiryBars)
                reason = "Entry expired";
            else if (!InWindow(MinuteOfDay(nowEt), ComexOpen, Window2End))
                reason = "Window closed";
            else if (CancelIfTp1First && CurrentBar > orderBar && (bull ? High[0] >= tp1Price : Low[0] <= tp1Price))
                reason = "TP1 hit before fill";
            if (reason != null)
                ResetSetup(reason);
        }

        private void CancelEntries()
        {
            if (entryOrderA != null && IsOrderActive(entryOrderA)) CancelOrder(entryOrderA);
            if (entryOrderB != null && IsOrderActive(entryOrderB)) CancelOrder(entryOrderB);
        }

        private void ResetSetup(string reason)
        {
            bool wasPending = state == SetupState.Pending;
            if (wasPending)
                CancelEntries();

            if (ShowDrawings && setupId > 0)
            {
                if (wasPending)
                    foreach (string t in new[] { "eLn", "sLn", "t1Ln", "t2Ln", "eLbl", "sLbl", "t1Lbl", "t2Lbl" })
                        RemoveDrawObject(tag + t);
                if (!string.IsNullOrEmpty(reason))
                    DrawLabel(tag + "why", "x " + reason, 0, direction == 1 ? Low[0] : High[0],
                        direction == 1 ? -28 : 28, TextBrush);
            }

            RemoveLiveLines();
            state = SetupState.Idle;
        }

        // Breakeven once price has reached TP1
        private void ManageBreakeven(double hi, double lo, double last)
        {
            if (breakevenDone || Position.MarketPosition == MarketPosition.Flat)
                return;
            bool isLong = Position.MarketPosition == MarketPosition.Long;
            if (isLong ? hi < tp1Price : lo > tp1Price)
                return;

            double fill = Position.AveragePrice;
            double be = RoundTick(isLong ? fill + BreakevenOffsetTicks * TickSize : fill - BreakevenOffsetTicks * TickSize);
            if (isLong ? be <= stopPrice : be >= stopPrice)
            {
                breakevenDone = true;
                return;
            }
            if (isLong ? last <= be + TickSize : last >= be - TickSize)
                return;   // price is already back through breakeven; a stop can't rest there yet

            stopPrice = be;
            SetStopLoss(isLong ? LongA : ShortA, CalculationMode.Price, stopPrice, false);
            SetStopLoss(isLong ? LongB : ShortB, CalculationMode.Price, stopPrice, false);
            breakevenDone = true;
            if (liveStopLine != null)
                SnapLine(liveStopLine, stopPrice);
            Print(Name + ": stop moved to breakeven " + stopPrice);
        }

        private void FinalizeTrade()
        {
            CancelEntries();   // a second entry order that never filled

            double pnl = 0;
            for (int i = tradeCountAtEntry; i < SystemPerformance.AllTrades.Count; i++)
                pnl += SystemPerformance.AllTrades[i].ProfitCurrency;

            pnlToday += pnl;
            if (pnl > 0) winsToday++;
            else if (pnl < 0) lossesToday++;
            if ((StopAfterWins > 0 && winsToday >= StopAfterWins)
                || (StopAfterLosses > 0 && lossesToday >= StopAfterLosses)
                || tradesToday >= MaxTradesPerDay)
                dayLocked = true;

            if (ShowDrawings)
                DrawLabel(tag + "res", (pnl >= 0 ? "+$" : "-$") + Math.Abs(pnl).ToString("0"), 0,
                    direction == 1 ? (pnl >= 0 ? High[0] : Low[0]) : (pnl >= 0 ? Low[0] : High[0]),
                    (pnl >= 0) == (direction == 1) ? 16 : -16, pnl >= 0 ? TargetBrush : StopBrush);

            RemoveLiveLines();
            state = SetupState.Idle;
        }

        #endregion

        #region Order events

        private bool IsEntrySignal(string n)
        {
            return n == LongA || n == LongB || n == ShortA || n == ShortB;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (!IsEntrySignal(order.Name))
                return;

            bool isA = order.Name == LongA || order.Name == ShortA;
            bool terminal = orderState == OrderState.Filled
                || ((orderState == OrderState.Cancelled || orderState == OrderState.Rejected) && filled == 0);

            if (isA) entryOrderA = terminal ? null : order;
            else     entryOrderB = terminal ? null : order;

            if (orderState == OrderState.Rejected && state == SetupState.Pending)
                state = SetupState.Idle;
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price,
            int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null || !IsEntrySignal(execution.Order.Name) || fillCounted)
                return;

            fillCounted       = true;
            tradesToday++;
            tradeCountAtEntry = SystemPerformance.AllTrades.Count;
            breakevenDone     = false;
            state             = SetupState.InTrade;
        }

        private static bool IsOrderActive(Order o)
        {
            return o.OrderState == OrderState.Working
                || o.OrderState == OrderState.Accepted
                || o.OrderState == OrderState.Submitted
                || o.OrderState == OrderState.ChangePending
                || o.OrderState == OrderState.ChangeSubmitted
                || o.OrderState == OrderState.TriggerPending;
        }

        #endregion

        #region Real time: breakeven on ticks + draggable lines

        protected override void OnMarketData(MarketDataEventArgs e)
        {
            if (State != State.Realtime || e.MarketDataType != MarketDataType.Last)
                return;

            if (state == SetupState.InTrade && !breakevenDone)
                ManageBreakeven(e.Price, e.Price, e.Price);

            if (!AllowLineModification || !ShowDrawings)
                return;
            if (state != SetupState.Pending && state != SetupState.InTrade)
                return;
            if ((DateTime.Now - lastLineSync).TotalMilliseconds < 200)
                return;
            lastLineSync = DateTime.Now;
            SyncLines(e.Price);
        }

        private void SyncLines(double lastPrice)
        {
            bool bull = direction == 1;
            string sigA = bull ? LongA : ShortA;
            string sigB = bull ? LongB : ShortB;

            if (state == SetupState.Pending && liveEntryLine != null)
            {
                double p = RoundTick(liveEntryLine.StartAnchor.Price);
                if (!SamePrice(p, entryPrice))
                {
                    if (bull ? p < lastPrice : p > lastPrice)
                    {
                        entryPrice = p;
                        if (bull)
                        {
                            if (qtyA > 0) EnterLongLimit(0, true, qtyA, entryPrice, sigA);
                            EnterLongLimit(0, true, qtyB, entryPrice, sigB);
                        }
                        else
                        {
                            if (qtyA > 0) EnterShortLimit(0, true, qtyA, entryPrice, sigA);
                            EnterShortLimit(0, true, qtyB, entryPrice, sigB);
                        }
                    }
                    else SnapLine(liveEntryLine, entryPrice);
                }
            }

            double reference = state == SetupState.InTrade ? lastPrice : entryPrice;

            if (liveStopLine != null)
            {
                double p = RoundTick(liveStopLine.StartAnchor.Price);
                if (!SamePrice(p, stopPrice))
                {
                    if (bull ? p < reference : p > reference)
                    {
                        stopPrice = p;
                        if (qtyA > 0) SetStopLoss(sigA, CalculationMode.Price, stopPrice, false);
                        SetStopLoss(sigB, CalculationMode.Price, stopPrice, false);
                    }
                    else SnapLine(liveStopLine, stopPrice);
                }
            }

            if (liveTp1Line != null)
            {
                double p = RoundTick(liveTp1Line.StartAnchor.Price);
                if (!SamePrice(p, tp1Price))
                {
                    if (bull ? p > reference : p < reference)
                    {
                        tp1Price = p;
                        if (qtyA > 0) SetProfitTarget(sigA, CalculationMode.Price, tp1Price);
                    }
                    else SnapLine(liveTp1Line, tp1Price);
                }
            }

            if (liveTp2Line != null)
            {
                double p = RoundTick(liveTp2Line.StartAnchor.Price);
                if (!SamePrice(p, tp2Price))
                {
                    if (bull ? p > reference : p < reference)
                    {
                        tp2Price  = p;
                        tp2Source = "manual";
                        SetProfitTarget(sigB, CalculationMode.Price, tp2Price);
                    }
                    else SnapLine(liveTp2Line, tp2Price);
                }
            }
        }

        private void CreateLiveLines()
        {
            liveEntryLine = Draw.HorizontalLine(this, LiveEntryTag, entryPrice, EntryBrush, DashStyleHelper.Dash, 2);
            liveStopLine  = Draw.HorizontalLine(this, LiveStopTag,  stopPrice,  StopBrush,  DashStyleHelper.Dash, 2);
            liveTp1Line   = Draw.HorizontalLine(this, LiveTp1Tag,   tp1Price,   TargetBrush, DashStyleHelper.Dash, 1);
            liveTp2Line   = Draw.HorizontalLine(this, LiveTp2Tag,   tp2Price,   TargetBrush, DashStyleHelper.Dash, 2);
            liveEntryLine.IsLocked = false;
            liveStopLine.IsLocked  = false;
            liveTp1Line.IsLocked   = false;
            liveTp2Line.IsLocked   = false;
        }

        private void RemoveLiveLines()
        {
            if (liveEntryLine != null) { RemoveDrawObject(LiveEntryTag); liveEntryLine = null; }
            if (liveStopLine != null)  { RemoveDrawObject(LiveStopTag);  liveStopLine  = null; }
            if (liveTp1Line != null)   { RemoveDrawObject(LiveTp1Tag);   liveTp1Line   = null; }
            if (liveTp2Line != null)   { RemoveDrawObject(LiveTp2Tag);   liveTp2Line   = null; }
        }

        private void SnapLine(HorizontalLine line, double price)
        {
            line.StartAnchor.Price = price;
            line.EndAnchor.Price   = price;
            ForceRefresh();
        }

        #endregion

        #region Drawing

        private void DrawLevels()
        {
            if (!ShowLevels)
                return;
            foreach (KeyLevel kl in levels)
            {
                if (kl.Swept || kl.Bar > CurrentBar)
                    continue;
                string t = "NYS_LV_" + kl.Name + "_" + kl.Bar;
                Draw.Line(this, t, false, CurrentBar - kl.Bar, kl.Price, 0, kl.Price, LiquidityBrush, DashStyleHelper.Dot, 1);
                DrawLabel(t + "_lbl", kl.Name, 0, kl.Price, kl.IsHigh ? 8 : -8, LiquidityBrush);
            }
        }

        private void DrawActiveTrade()
        {
            if (state != SetupState.Pending && state != SetupState.InTrade)
                return;

            bool bull = direction == 1;
            Brush zb = bull ? BullZoneBrush : BearZoneBrush;
            int start = CurrentBar - orderBar;
            double pv = Instrument.MasterInstrument.PointValue;

            Draw.Rectangle(this, tag + "zone", false, CurrentBar - zoneStartBar, zoneTop, 0, zoneBottom, zb, zb, 25);
            Draw.Line(this, tag + "eLn",  false, start, entryPrice, 0, entryPrice, EntryBrush,  DashStyleHelper.Solid, 2);
            Draw.Line(this, tag + "sLn",  false, start, stopPrice,  0, stopPrice,  StopBrush,   DashStyleHelper.Solid, 2);
            Draw.Line(this, tag + "t1Ln", false, start, tp1Price,   0, tp1Price,   TargetBrush, DashStyleHelper.Dash, 1);
            Draw.Line(this, tag + "t2Ln", false, start, tp2Price,   0, tp2Price,   TargetBrush, DashStyleHelper.Solid, 2);

            DrawLabel(tag + "eLbl", (bull ? "BUY " : "SELL ") + entryPrice.ToString("0.0") + " x" + Contracts + "  [" + zoneName + "]",
                0, entryPrice, 0, EntryBrush);
            DrawLabel(tag + "sLbl", "SL " + stopPrice.ToString("0.0") + "  -$" + (Math.Abs(entryPrice - stopPrice) * pv * Contracts).ToString("0")
                + (breakevenDone ? "  (breakeven)" : ""), 0, stopPrice, bull ? -10 : 10, StopBrush);
            if (qtyA > 0)
                DrawLabel(tag + "t1Lbl", "TP1 " + tp1Price.ToString("0.0") + "  +$" + (Math.Abs(tp1Price - entryPrice) * pv * qtyA).ToString("0")
                    + " (x" + qtyA + ")", 0, tp1Price, bull ? 10 : -10, TargetBrush);
            else
                DrawLabel(tag + "t1Lbl", "BE at " + tp1Price.ToString("0.0"), 0, tp1Price, bull ? 10 : -10, TargetBrush);
            DrawLabel(tag + "t2Lbl", "TP2 " + tp2Price.ToString("0.0") + "  +$" + (Math.Abs(tp2Price - entryPrice) * pv * qtyB).ToString("0")
                + " (x" + qtyB + ", " + tp2Source + ")", 0, tp2Price, bull ? 10 : -10, TargetBrush);
        }

        private void DrawDashboard()
        {
            int bias = CurrentBias();
            string st = state == SetupState.Idle ? (dayLocked ? "Done for the day" : IsSkipDay() ? "Skip day" : "Waiting for a sweep")
                      : state == SetupState.Swept ? "Swept: MSS " + (mssDone ? "yes" : "no") + ", 5m back inside " + (backInside ? "yes" : "no")
                      : state == SetupState.Pending ? "Limit working (" + zoneName + ")"
                      : "In trade" + (breakevenDone ? " (breakeven)" : "");
            string atr = CurrentBars[1] >= 15 ? atr5[0].ToString("0.0") : "-";
            string mid = overnightRange.Done ? ((overnightRange.Hi + overnightRange.Lo) / 2.0).ToString("0.0") : "-";

            string text = "ICT NY Scalper"
                + "\nBias (" + (BiasMode == NyBiasMode.Structure15m ? "15m" : "London") + ") : "
                    + (bias == 1 ? "BULLISH" : bias == -1 ? "BEARISH" : "none")
                + "\n5m ATR       : " + atr + (AtrOk() ? "" : "  (too quiet)")
                + "\nON midpoint  : " + mid
                + "\nEntry window : " + (InEntryWindow() ? "OPEN" : "closed")
                + "\nTrades       : " + tradesToday + "/" + MaxTradesPerDay + "  W" + winsToday + " L" + lossesToday
                + "\nDay P&L      : " + (pnlToday >= 0 ? "+$" : "-$") + Math.Abs(pnlToday).ToString("0")
                + "\nState        : " + st;

            Draw.TextFixed(this, "NYS_DASH", text, TextPosition.TopLeft, Brushes.White, dashFont,
                Brushes.Transparent, Brushes.Black, 70);
        }

        private void DrawLabel(string tagName, string text, int barsAgo, double y, int yPixelOffset, Brush brush)
        {
            Draw.Text(this, tagName, false, text, barsAgo, y, yPixelOffset, brush, labelFont,
                TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private double RoundTick(double price)
        {
            return Instrument.MasterInstrument.RoundToTickSize(price);
        }

        private bool SamePrice(double a, double b)
        {
            return Math.Abs(a - b) < TickSize / 2.0;
        }

        #endregion

        #region Properties

        private const string G1 = "1. Times (New York, HHMM)";
        private const string G2 = "2. Risk / prop firm";
        private const string G3 = "3. Setup";
        private const string G4 = "4. Filters";
        private const string G5 = "5. Chart";

        [Range(0, 2359)] [Display(Name = "COMEX open (sweeps from)", GroupName = G1, Order = 1)]
        public int ComexOpen { get; set; }

        [Range(0, 2359)] [Display(Name = "Entry window 1 start", GroupName = G1, Order = 2)]
        public int Window1Start { get; set; }

        [Range(0, 2359)] [Display(Name = "Entry window 1 end", GroupName = G1, Order = 3)]
        public int Window1End { get; set; }

        [Range(0, 2359)] [Display(Name = "Entry window 2 start", GroupName = G1, Order = 4)]
        public int Window2Start { get; set; }

        [Range(0, 2359)] [Display(Name = "Entry window 2 end", GroupName = G1, Order = 5)]
        public int Window2End { get; set; }

        [Range(0, 2359)] [Display(Name = "Late start on news dates", GroupName = G1, Order = 6)]
        public int LateStartTime { get; set; }

        [Range(0, 2359)] [Display(Name = "Flatten time", GroupName = G1, Order = 7)]
        public int FlattenTime { get; set; }

        [Range(0, 2359)] [Display(Name = "Asia range start", GroupName = G1, Order = 8)]
        public int AsiaStart { get; set; }

        [Range(0, 2359)] [Display(Name = "Asia range end", GroupName = G1, Order = 9)]
        public int AsiaEnd { get; set; }

        [Range(0, 2359)] [Display(Name = "London range start", GroupName = G1, Order = 10)]
        public int LondonStart { get; set; }

        [Range(0, 2359)] [Display(Name = "London range end", GroupName = G1, Order = 11)]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty] [Range(1, int.MaxValue)]
        [Display(Name = "Contracts (half at TP1 when 2+)", GroupName = G2, Order = 1)]
        public int Contracts { get; set; }

        [NinjaScriptProperty] [Range(0.1, double.MaxValue)]
        [Display(Name = "Max stop (points, skip if wider)", GroupName = G2, Order = 2)]
        public double MaxStopPoints { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Stop buffer beyond sweep wick (points)", GroupName = G2, Order = 3)]
        public double StopBufferPoints { get; set; }

        [NinjaScriptProperty] [Range(0.1, double.MaxValue)]
        [Display(Name = "TP1 (points)", GroupName = G2, Order = 4)]
        public double Tp1Points { get; set; }

        [NinjaScriptProperty] [Range(0.1, double.MaxValue)]
        [Display(Name = "TP2 (points)", GroupName = G2, Order = 5)]
        public double Tp2Points { get; set; }

        [Display(Name = "TP2 at opposite level if closer", GroupName = G2, Order = 6)]
        public bool UseOppositeLevel { get; set; }

        [Range(0, 100)]
        [Display(Name = "Breakeven offset (ticks)", GroupName = G2, Order = 7)]
        public int BreakevenOffsetTicks { get; set; }

        [Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", GroupName = G2, Order = 8)]
        public int MaxTradesPerDay { get; set; }

        [Range(0, int.MaxValue)]
        [Display(Name = "Stop after N wins (0 = off)", GroupName = G2, Order = 9)]
        public int StopAfterWins { get; set; }

        [Range(0, int.MaxValue)]
        [Display(Name = "Stop after N losses (0 = off)", GroupName = G2, Order = 10)]
        public int StopAfterLosses { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Bias", GroupName = G3, Order = 1)]
        public NyBiasMode BiasMode { get; set; }

        [Range(1, 10)]
        [Display(Name = "15m swing strength (bias)", GroupName = G3, Order = 2)]
        public int Bias15mSwingStrength { get; set; }

        [Range(1, 10)]
        [Display(Name = "1m swing strength (MSS)", GroupName = G3, Order = 3)]
        public int SwingStrength1m { get; set; }

        [Range(1, 240)]
        [Display(Name = "Minutes from sweep to entry", GroupName = G3, Order = 4)]
        public int SweepValidityMinutes { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Min MSS candle body (points)", GroupName = G3, Order = 5)]
        public double MinMssBodyPoints { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Min FVG size (points)", GroupName = G3, Order = 6)]
        public double MinFvgPoints { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "FVG under this = enter at edge, else midpoint", GroupName = G3, Order = 7)]
        public double SmallFvgPoints { get; set; }

        [Range(1, 240)]
        [Display(Name = "Cancel unfilled entry after (1m bars)", GroupName = G3, Order = 8)]
        public int EntryExpiryBars { get; set; }

        [Display(Name = "Cancel if TP1 hit before fill", GroupName = G3, Order = 9)]
        public bool CancelIfTp1First { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Min 5m ATR(14) (points, 0 = off)", GroupName = G4, Order = 1)]
        public double MinAtr5mPoints { get; set; }

        [Display(Name = "Buy below / sell above overnight midpoint", GroupName = G4, Order = 2)]
        public bool UsePremiumDiscount { get; set; }

        [Display(Name = "Skip dates (FOMC), yyyy-MM-dd, comma separated", GroupName = G4, Order = 3)]
        public string SkipDates { get; set; }

        [Display(Name = "Late-start dates (CPI/NFP), yyyy-MM-dd", GroupName = G4, Order = 4)]
        public string LateStartDates { get; set; }

        [Display(Name = "Show drawings", GroupName = G5, Order = 1)]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Drag lines to modify orders (real time)", GroupName = G5, Order = 2)]
        public bool AllowLineModification { get; set; }

        [Display(Name = "Show key levels", GroupName = G5, Order = 3)]
        public bool ShowLevels { get; set; }

        [XmlIgnore] [Display(Name = "Bullish zone color", GroupName = G5, Order = 10)]
        public Brush BullZoneBrush { get; set; }
        [Browsable(false)]
        public string BullZoneBrushSerializable { get { return Serialize.BrushToString(BullZoneBrush); } set { BullZoneBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "Bearish zone color", GroupName = G5, Order = 11)]
        public Brush BearZoneBrush { get; set; }
        [Browsable(false)]
        public string BearZoneBrushSerializable { get { return Serialize.BrushToString(BearZoneBrush); } set { BearZoneBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "Entry color", GroupName = G5, Order = 12)]
        public Brush EntryBrush { get; set; }
        [Browsable(false)]
        public string EntryBrushSerializable { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "Stop color", GroupName = G5, Order = 13)]
        public Brush StopBrush { get; set; }
        [Browsable(false)]
        public string StopBrushSerializable { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "Target color", GroupName = G5, Order = 14)]
        public Brush TargetBrush { get; set; }
        [Browsable(false)]
        public string TargetBrushSerializable { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "Liquidity color", GroupName = G5, Order = 15)]
        public Brush LiquidityBrush { get; set; }
        [Browsable(false)]
        public string LiquidityBrushSerializable { get { return Serialize.BrushToString(LiquidityBrush); } set { LiquidityBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "MSS color", GroupName = G5, Order = 16)]
        public Brush MssBrush { get; set; }
        [Browsable(false)]
        public string MssBrushSerializable { get { return Serialize.BrushToString(MssBrush); } set { MssBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore] [Display(Name = "Text color", GroupName = G5, Order = 17)]
        public Brush TextBrush { get; set; }
        [Browsable(false)]
        public string TextBrushSerializable { get { return Serialize.BrushToString(TextBrush); } set { TextBrush = Serialize.StringToBrush(value); } }

        #endregion
    }
}
