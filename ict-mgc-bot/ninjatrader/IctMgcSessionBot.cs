// =====================================================================================
//  ICT MGC Session Bot  -  NinjaTrader 8 strategy
// -------------------------------------------------------------------------------------
//  Instrument : MGC (Micro Gold futures). Apply to a 15-minute MGC chart.
//  Model      : ICT market structure
//               1) 1H bias from the last break of a 1H swing high or low
//               2) 15m liquidity sweep against the bias (sell-side for longs,
//                  buy-side for shorts)
//               3) Market structure shift (MSS): a 15m close through the last swing
//               4) Entry on a limit order at the FVG left by the displacement, or at the
//                  breaker block if there is no FVG
//  Risk       : Stop = 15 points OR the session low/high, whichever is the SMALLER loss
//               Target = 15 points
//  Filters    : Sweeps of KEY liquidity only (previous day, Asia, London, previous New York
//               session highs/lows), no entries around the 8:30 news, breakeven stop.
//  Limits     : At most 1 trade in the Asia session and 1 in the New York session.
//               At most 2 trades per trading day (the CME day starts at 18:00 New York time).
//  Chart      : Draws everything: session boxes, 1H levels, the sweep, the MSS,
//               the FVG or breaker, and the entry, stop and target. In real time the
//               entry, stop and target lines can be dragged and the live orders follow them.
//
//  DISCLAIMER: For education and research. Futures trading carries substantial risk.
//  Test on Sim101 or Playback first. Check your prop firm's rules on automated trading.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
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
#endregion

// Enums used by the property grid must be declared outside the strategy class.
public enum IctEntryModel
{
    FvgThenBreaker,
    FvgOnly,
    BreakerOnly
}

public enum IctSweepSource
{
    KeyLevels,      // previous day, Asia, London and previous New York session highs/lows
    SwingPoints,    // any 15m swing high/low
    Both
}

public enum IctEntryLevel
{
    Edge,       // first touch of the zone (top of a bullish zone, bottom of a bearish one)
    Midpoint    // consequent encroachment (50% of the zone)
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class IctMgcSessionBot : Strategy
    {
        #region Private types and fields

        private enum SetupState { Idle, Swept, Pending, InTrade }
        private enum SessionKind { None, Asia, NewYork }

        private class SwingPoint
        {
            public int Bar;
            public double Price;
            public bool Swept;
        }

        private const string LongSignal  = "ICT_Long";
        private const string ShortSignal = "ICT_Short";
        private const string LiveEntryTag  = "ICT_LIVE_ENTRY";
        private const string LiveStopTag   = "ICT_LIVE_STOP";
        private const string LiveTargetTag = "ICT_LIVE_TARGET";
        private const int    TradingDayStartHour = 18;   // CME Globex day starts 18:00 New York time

        // 15m structure
        private readonly List<SwingPoint> swingHighs = new List<SwingPoint>();
        private readonly List<SwingPoint> swingLows  = new List<SwingPoint>();
        private readonly List<SwingPoint> sweptHighsThisBar = new List<SwingPoint>();
        private readonly List<SwingPoint> sweptLowsThisBar  = new List<SwingPoint>();

        // 1H bias
        private int    htfBias;                 // 1 bullish, -1 bearish, 0 none yet
        private double htfSwingHigh = double.NaN;
        private double htfSwingLow  = double.NaN;
        private bool   htfHighBroken;
        private bool   htfLowBroken;
        private double drawnHtfHigh = double.NaN;
        private double drawnHtfLow  = double.NaN;

        // Session and day
        private TimeZoneInfo easternZone;
        private SessionKind currentSession = SessionKind.None;
        private int    sessionStartBar = -1;
        private double sessionHigh;
        private double sessionLow;
        private int    tradesThisSession;
        private DateTime tradingDay = DateTime.MinValue;
        private int    tradesToday;
        private double pnlToday;
        private bool   dayLocked;
        private bool   inFlattenWindow;
        private bool   inNewsWindow;

        // Key liquidity levels (previous day / Asia / London / previous New York session)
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
            public double Hi, Lo;
            public int    HiBar, LoBar;
        }

        private readonly List<KeyLevel> keyLevels = new List<KeyLevel>();
        private readonly List<KeyLevel> sweptKeyThisBar = new List<KeyLevel>();
        private readonly RangeTracker dayRange    = new RangeTracker();
        private readonly RangeTracker asiaRange   = new RangeTracker();
        private readonly RangeTracker londonRange = new RangeTracker();
        private readonly RangeTracker nyRange     = new RangeTracker();
        private int keyLevelId;

        // Breakeven
        private bool   breakevenDone;
        private double bestPriceInTrade;

        // Active setup
        private SetupState state = SetupState.Idle;
        private int    direction;               // 1 long, -1 short
        private int    setupId;
        private string tag = string.Empty;
        private int    sweepBar;
        private double sweepExtreme;
        private double sweptLevel;
        private int    sweptLevelBar;
        private int    legStartBar;             // swing that started the leg into the sweep
        private int    mssSwingBar;
        private double mssLevel;
        private string zoneName = string.Empty;
        private double zoneTop;
        private double zoneBottom;
        private int    zoneStartBar;
        private double entryPrice;
        private double stopPrice;
        private double targetPrice = double.NaN;
        private string stopSource = string.Empty;
        private int    orderBar;
        private Order  entryOrder;
        private bool   fillCounted;
        private int    tradeCountAtEntry;

        // Draggable lines (real time only)
        private HorizontalLine liveEntryLine;
        private HorizontalLine liveStopLine;
        private HorizontalLine liveTargetLine;
        private DateTime lastLineSync = DateTime.MinValue;

        private SimpleFont labelFont;
        private SimpleFont dashFont;

        #endregion

        #region Lifecycle

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT model for MGC: 1H bias, then a 15m liquidity sweep, an MSS and an FVG or breaker entry. "
                            + "One trade in Asia and one in New York, at most 2 a day.";
                Name = "IctMgcSessionBot";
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

                // 1. Sessions (New York time, HHMM)
                TradeAsia      = true;
                AsiaStart      = 2000;
                AsiaEnd        = 0;
                TradeNewYork   = true;
                NewYorkStart   = 700;
                NewYorkEnd     = 1030;
                CloseAtSessionEnd = false;
                UseFlattenTime = true;
                FlattenTime    = 1650;

                // 2. Risk / prop firm
                Contracts            = 1;
                MaxStopPoints       = 15;
                TargetPoints        = 15;
                StopBufferTicks     = 10;
                MinStopPoints       = 4;
                BreakevenTriggerPoints = 10;
                BreakevenOffsetTicks   = 2;
                MaxTradesPerDay     = 2;
                MaxTradesPerSession = 1;
                MaxDailyLossCurrency   = 0;
                DailyProfitTargetCurrency = 0;

                // 3. Market structure
                HtfSwingStrength      = 1;
                LtfSwingStrength      = 2;
                LiquidityLookbackBars = 24;
                SweepValidityBars     = 6;
                MinMssBodyPoints      = 2;
                SweepSource           = IctSweepSource.KeyLevels;
                LondonStart           = 200;
                LondonEnd             = 500;
                UseNewsFilter         = true;
                NewsStart             = 815;
                NewsEnd               = 845;
                ShowKeyLevels         = true;

                // 4. Entry
                EntryModel             = IctEntryModel.FvgThenBreaker;
                SmallFvgPoints         = 3;
                EntryLevel             = IctEntryLevel.Midpoint;
                BreakerEntryLevel      = IctEntryLevel.Edge;
                MinFvgPoints           = 1.0;
                EntryExpiryBars        = 6;
                CancelIfTargetHitFirst = true;

                // 5. Chart
                ShowDrawings          = true;
                AllowLineModification = true;
                ShowSessionBoxes      = true;
                ShowHtfLevels         = true;
                BullZoneBrush  = Brushes.DodgerBlue;
                BearZoneBrush  = Brushes.DarkOrange;
                EntryBrush     = Brushes.RoyalBlue;
                StopBrush      = Brushes.Red;
                TargetBrush    = Brushes.LimeGreen;
                LiquidityBrush = Brushes.Magenta;
                MssBrush       = Brushes.Gray;
                SessionBrush   = Brushes.SlateGray;
                TextBrush      = Brushes.DimGray;
            }
            else if (State == State.Configure)
            {
                // Higher-timeframe series used for the bias (BarsInProgress == 1)
                AddDataSeries(BarsPeriodType.Minute, 60);
            }
            else if (State == State.DataLoaded)
            {
                try { easternZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch { easternZone = TimeZoneInfo.Local; }

                labelFont = new SimpleFont("Arial", 10);
                dashFont  = new SimpleFont("Consolas", 12);

                if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 15)
                    Print(Name + ": this model is built for a 15-minute primary chart (current: " + BarsPeriod + ").");
                if (Instrument != null && Instrument.MasterInstrument.Name != "MGC")
                    Print(Name + ": built for MGC; running on " + Instrument.MasterInstrument.Name + ". Check the point settings.");
            }
            else if (State == State.Realtime)
            {
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
            }
        }

        #endregion

        #region Main loop

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == 1)
            {
                UpdateHtfBias();
                return;
            }
            if (BarsInProgress != 0)
                return;

            DateTime et = ToEastern(Time[0]);
            RollTradingDay(et);
            UpdateSwings();
            UpdateKeyLevels(et);
            HandleSession(GetSession(et));
            UpdateFlattenWindow(et);
            UpdateNewsWindow(et);

            if (state == SetupState.InTrade && Position.MarketPosition == MarketPosition.Flat)
                FinalizeTrade();
            else if (state == SetupState.InTrade)
                ManageBreakeven(High[0], Low[0], Close[0]);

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

                DrawActiveTrade();
                DrawKeyLevels();
                DrawHtfLevels();
                DrawDashboard();
            }
        }

        #endregion

        #region Higher timeframe bias (1H)

        private void UpdateHtfBias()
        {
            int n = HtfSwingStrength;
            if (CurrentBar < 2 * n)
                return;

            if (IsPivotHigh(n, n)) { htfSwingHigh = High[n]; htfHighBroken = false; }
            if (IsPivotLow(n, n))  { htfSwingLow  = Low[n];  htfLowBroken  = false; }

            // Bias = direction of the MOST RECENT 1H break of structure. Each swing can be
            // broken only once, so an old broken swing high can't keep the bias bullish
            // after a newer swing low has been broken (and vice versa).
            bool bullBos = !double.IsNaN(htfSwingHigh) && !htfHighBroken && Close[0] > htfSwingHigh;
            bool bearBos = !double.IsNaN(htfSwingLow)  && !htfLowBroken  && Close[0] < htfSwingLow;
            if (bullBos) htfHighBroken = true;
            if (bearBos) htfLowBroken  = true;

            if (bullBos && bearBos)
                htfBias = Close[0] >= Open[0] ? 1 : -1;
            else if (bullBos)
                htfBias = 1;
            else if (bearBos)
                htfBias = -1;
        }

        #endregion

        #region 15m swings and liquidity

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
            int m = LtfSwingStrength;
            if (CurrentBar >= 2 * m)
            {
                if (IsPivotHigh(m, m)) swingHighs.Add(new SwingPoint { Bar = CurrentBar - m, Price = High[m] });
                if (IsPivotLow(m, m))  swingLows.Add(new SwingPoint  { Bar = CurrentBar - m, Price = Low[m] });
            }

            // Mark the liquidity taken by this bar
            sweptHighsThisBar.Clear();
            sweptLowsThisBar.Clear();
            foreach (SwingPoint sp in swingHighs)
                if (!sp.Swept && sp.Bar < CurrentBar && High[0] > sp.Price) { sp.Swept = true; sweptHighsThisBar.Add(sp); }
            foreach (SwingPoint sp in swingLows)
                if (!sp.Swept && sp.Bar < CurrentBar && Low[0] < sp.Price) { sp.Swept = true; sweptLowsThisBar.Add(sp); }

            while (swingHighs.Count > 200) swingHighs.RemoveAt(0);
            while (swingLows.Count > 200)  swingLows.RemoveAt(0);
        }

        private static SwingPoint LastSwing(List<SwingPoint> list)
        {
            return list.Count > 0 ? list[list.Count - 1] : null;
        }

        #endregion

        #region Sessions, trading day and prop-firm limits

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

        private static bool InWindow(int minuteOfDay, int startHhmm, int endHhmm)
        {
            int s = ToMinutes(startHhmm), e = ToMinutes(endHhmm);
            if (s == e) return false;
            return s < e ? (minuteOfDay >= s && minuteOfDay < e)
                         : (minuteOfDay >= s || minuteOfDay < e);   // window that crosses midnight
        }

        private SessionKind GetSession(DateTime barCloseEt)
        {
            // A bar belongs to a session if it opens inside the window.
            DateTime barOpen = barCloseEt.AddMinutes(-BarsPeriod.Value);
            int m = barOpen.Hour * 60 + barOpen.Minute;
            if (TradeAsia && InWindow(m, AsiaStart, AsiaEnd))       return SessionKind.Asia;
            if (TradeNewYork && InWindow(m, NewYorkStart, NewYorkEnd)) return SessionKind.NewYork;
            return SessionKind.None;
        }

        private void RollTradingDay(DateTime et)
        {
            // 18:00 New York time starts a new CME trading day, so Asia (20:00) and the
            // New York morning that follows it count as the same day.
            DateTime day = et.AddHours(24 - TradingDayStartHour).Date;
            if (day == tradingDay)
            {
                if (dayRange.Active)
                    ExtendRange(dayRange);
                return;
            }

            // New day: keep only the unswept New York levels from the day that just ended,
            // then add the previous day's high and low.
            keyLevels.RemoveAll(k => k.Swept || !k.Name.StartsWith("NY"));
            if (dayRange.Active)
            {
                AddKeyLevel("PDH", dayRange.Hi, dayRange.HiBar, true);
                AddKeyLevel("PDL", dayRange.Lo, dayRange.LoBar, false);
            }
            StartRange(dayRange);

            tradingDay  = day;
            tradesToday = 0;
            pnlToday    = 0;
            dayLocked   = false;
        }

        private void HandleSession(SessionKind sess)
        {
            if (sess != currentSession)
            {
                if (currentSession != SessionKind.None)
                    EndSession();

                currentSession = sess;
                if (sess != SessionKind.None)
                {
                    sessionStartBar   = CurrentBar;
                    sessionHigh       = High[0];
                    sessionLow        = Low[0];
                    tradesThisSession = 0;
                }
            }
            else if (sess != SessionKind.None)
            {
                sessionHigh = Math.Max(sessionHigh, High[0]);
                sessionLow  = Math.Min(sessionLow, Low[0]);
            }

            if (sess != SessionKind.None && ShowDrawings && ShowSessionBoxes)
            {
                string t = "ICT_SESS_" + sessionStartBar;
                Draw.Rectangle(this, t, false, CurrentBar - sessionStartBar, sessionHigh, 0, sessionLow,
                    SessionBrush, SessionBrush, 6);
                DrawLabel(t + "_lbl", sess == SessionKind.Asia ? "ASIA" : "NEW YORK", CurrentBar - sessionStartBar,
                    sessionHigh, 12, SessionBrush);
            }
        }

        private void EndSession()
        {
            if (state == SetupState.Swept || state == SetupState.Pending)
                ResetSetup("Session over");
            if (CloseAtSessionEnd && Position.MarketPosition != MarketPosition.Flat)
                ExitPosition("Session end");
        }

        private void UpdateFlattenWindow(DateTime et)
        {
            if (!UseFlattenTime)
            {
                inFlattenWindow = false;
                return;
            }
            int now = et.Hour * 60 + et.Minute;
            int f = ToMinutes(FlattenTime);
            int dayStart = TradingDayStartHour * 60;
            inFlattenWindow = f < dayStart ? (now >= f && now < dayStart) : (now >= f);

            if (!inFlattenWindow)
                return;
            if (Position.MarketPosition != MarketPosition.Flat)
                ExitPosition("Prop flatten");
            if (state == SetupState.Swept || state == SetupState.Pending)
                ResetSetup("Flatten time");
        }

        // No new entries (and no working entry orders) around scheduled news. The check uses the bar's
        // CLOSE time, so with 15m bars the default 08:15-08:45 window covers the 08:30 releases.
        private void UpdateNewsWindow(DateTime et)
        {
            int now = et.Hour * 60 + et.Minute;
            inNewsWindow = UseNewsFilter && InWindow(now, NewsStart, NewsEnd);
            if (inNewsWindow && state == SetupState.Pending)
                ResetSetup("News time");
        }

        private bool CanStartSetup()
        {
            return currentSession != SessionKind.None
                && htfBias != 0
                && !dayLocked
                && !inFlattenWindow
                && !inNewsWindow
                && tradesToday < MaxTradesPerDay
                && tradesThisSession < MaxTradesPerSession
                && Position.MarketPosition == MarketPosition.Flat;
        }

        private void ExitPosition(string name)
        {
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong(name, LongSignal);
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort(name, ShortSignal);
        }

        #endregion

        #region Setup state machine

        // Step 2: liquidity sweep against the 1H bias
        private void TryDetectSweep()
        {
            bool bull = htfBias == 1;

            // Collect the liquidity taken by this bar on the side against the bias
            double bestPrice = double.NaN;
            int    bestBar = -1;
            string bestName = string.Empty;

            if (SweepSource != IctSweepSource.SwingPoints)
            {
                foreach (KeyLevel kl in sweptKeyThisBar)
                {
                    if (kl.IsHigh == bull)
                        continue;
                    if (double.IsNaN(bestPrice) || (bull ? kl.Price < bestPrice : kl.Price > bestPrice))
                    {
                        bestPrice = kl.Price; bestBar = kl.Bar; bestName = kl.Name;
                    }
                }
            }
            if (SweepSource != IctSweepSource.KeyLevels)
            {
                foreach (SwingPoint sp in bull ? sweptLowsThisBar : sweptHighsThisBar)
                {
                    if (CurrentBar - sp.Bar > LiquidityLookbackBars)
                        continue;
                    if (double.IsNaN(bestPrice) || (bull ? sp.Price < bestPrice : sp.Price > bestPrice))
                    {
                        bestPrice = sp.Price; bestBar = sp.Bar; bestName = bull ? "SSL" : "BSL";
                    }
                }
            }
            if (double.IsNaN(bestPrice))
                return;

            // The swing whose break will confirm the MSS: last swing high (longs) or swing low (shorts)
            SwingPoint leg = LastSwing(bull ? swingHighs : swingLows);
            if (leg == null)
                return;

            direction     = htfBias;
            setupId++;
            tag           = "ICT" + setupId + "_";
            sweepBar      = CurrentBar;
            sweepExtreme  = bull ? Low[0] : High[0];
            sweptLevel    = bestPrice;
            sweptLevelBar = bestBar;
            legStartBar   = leg.Bar;
            mssSwingBar   = leg.Bar;
            mssLevel      = leg.Price;
            state         = SetupState.Swept;

            if (ShowDrawings)
            {
                Draw.Line(this, tag + "liq", false, CurrentBar - sweptLevelBar, sweptLevel, 0, sweptLevel,
                    LiquidityBrush, DashStyleHelper.Dash, 2);
                DrawLabel(tag + "liqLbl", bestName + " sweep", 0, sweptLevel, bull ? -14 : 14, LiquidityBrush);
                if (bull)
                    Draw.TriangleUp(this, tag + "sw", false, 0, Low[0] - 4 * TickSize, LiquidityBrush);
                else
                    Draw.TriangleDown(this, tag + "sw", false, 0, High[0] + 4 * TickSize, LiquidityBrush);
            }
        }

        // Step 3: market structure shift, then Step 4: find the FVG or breaker
        private void ProcessSwept()
        {
            if (htfBias != direction)
            {
                ResetSetup("Bias changed");
                return;
            }

            bool bull = direction == 1;
            sweepExtreme = bull ? Math.Min(sweepExtreme, Low[0]) : Math.Max(sweepExtreme, High[0]);

            // If price keeps running after the sweep, the MSS level follows the newest swing
            SwingPoint latest = LastSwing(bull ? swingHighs : swingLows);
            if (latest != null && latest.Bar > mssSwingBar)
            {
                mssSwingBar = latest.Bar;
                mssLevel    = latest.Price;
            }

            bool broke = bull ? Close[0] > mssLevel : Close[0] < mssLevel;
            bool displaced = Math.Abs(Close[0] - Open[0]) >= MinMssBodyPoints;

            if (broke && displaced)
            {
                if (ShowDrawings)
                {
                    Draw.Line(this, tag + "mss", false, CurrentBar - mssSwingBar, mssLevel, 0, mssLevel,
                        MssBrush, DashStyleHelper.Solid, 2);
                    DrawLabel(tag + "mssLbl", "MSS", (CurrentBar - mssSwingBar) / 2, mssLevel, bull ? 12 : -12, MssBrush);
                }

                if (inNewsWindow)
                    ResetSetup("News time");
                else if (FindEntryZone())
                    PlaceEntry();
                else
                    ResetSetup("MSS, no FVG or breaker");
                return;
            }

            if (CurrentBar - sweepBar >= SweepValidityBars)
                ResetSetup("No MSS in time");
        }

        private bool FindEntryZone()
        {
            bool bull = direction == 1;

            // Fair value gap in the displacement leg (the middle candle at or after the sweep)
            if (EntryModel != IctEntryModel.BreakerOnly)
            {
                int maxI = CurrentBar - sweepBar - 1;
                for (int i = 0; i <= maxI && i + 2 <= CurrentBar; i++)
                {
                    double top    = bull ? Low[i]      : Low[i + 2];
                    double bottom = bull ? High[i + 2] : High[i];
                    if (top - bottom <= 0 || top - bottom < MinFvgPoints)
                        continue;

                    // Small FVG (under the threshold): enter on the first touch of the gap.
                    // Larger FVG: use the "Entry level for larger FVG" setting (midpoint by default).
                    bool small = top - bottom < SmallFvgPoints;
                    IctEntryLevel level = small ? IctEntryLevel.Edge : EntryLevel;
                    double entry = EntryFromZone(top, bottom, level);
                    if (!EntryStillValid(entry, i))
                        continue;

                    SetZone(level == IctEntryLevel.Edge ? "FVG touch" : "FVG CE", top, bottom, CurrentBar - (i + 2), entry);
                    return true;
                }
            }

            // Breaker block: the last up-close (long) or down-close (short) candle at the
            // swing that price ran from into the sweep; the MSS has just broken through it.
            if (EntryModel != IctEntryModel.FvgOnly)
            {
                for (int idx = legStartBar; idx >= 0 && idx >= legStartBar - 5; idx--)
                {
                    int b = CurrentBar - idx;
                    if (b > CurrentBar)
                        break;
                    bool candle = bull ? Close[b] > Open[b] : Close[b] < Open[b];
                    if (!candle)
                        continue;

                    double entry = EntryFromZone(High[b], Low[b], BreakerEntryLevel);
                    if (!EntryStillValid(entry, 0))
                        break;

                    SetZone("Breaker", High[b], Low[b], idx, entry);
                    return true;
                }
            }
            return false;
        }

        private double EntryFromZone(double top, double bottom, IctEntryLevel level)
        {
            double raw = level == IctEntryLevel.Midpoint ? (top + bottom) / 2.0
                       : (direction == 1 ? top : bottom);
            return RoundTick(raw);
        }

        // The limit has to sit away from the price, and the bars since the zone formed
        // must not have traded back to it already.
        private bool EntryStillValid(double entry, int barsSinceZone)
        {
            bool bull = direction == 1;
            if (bull ? entry >= Close[0] : entry <= Close[0])
                return false;
            for (int j = 0; j < barsSinceZone; j++)
                if (bull ? Low[j] <= entry : High[j] >= entry)
                    return false;
            return true;
        }

        private void SetZone(string name, double top, double bottom, int startBar, double entry)
        {
            zoneName     = name;
            zoneTop      = top;
            zoneBottom   = bottom;
            zoneStartBar = startBar;
            entryPrice   = entry;
        }

        // Step 5: risk. The stop is 15 points or the session low/high, whichever is the smaller loss.
        private void PlaceEntry()
        {
            bool bull = direction == 1;
            double buffer = StopBufferTicks * TickSize;
            double structuralStop = bull ? sessionLow - buffer : sessionHigh + buffer;
            double structuralDist = bull ? entryPrice - structuralStop : structuralStop - entryPrice;

            double stopDist;
            if (structuralDist > 0 && structuralDist <= MaxStopPoints)
            {
                stopDist   = structuralDist;
                stopSource = bull ? "session low" : "session high";
            }
            else
            {
                stopDist   = MaxStopPoints;
                stopSource = MaxStopPoints.ToString("0.##") + " pts";
            }

            // A very tight stop gets hit by normal 15m noise: widen it to the minimum (never past the max)
            if (stopDist < MinStopPoints)
            {
                stopDist   = Math.Min(MinStopPoints, MaxStopPoints);
                stopSource = "min " + stopDist.ToString("0.##") + " pts";
            }

            stopPrice   = RoundTick(bull ? entryPrice - stopDist : entryPrice + stopDist);
            string signal = bull ? LongSignal : ShortSignal;
            SetStopLoss(signal, CalculationMode.Price, stopPrice, false);
            targetPrice = RoundTick(bull ? entryPrice + TargetPoints : entryPrice - TargetPoints);
            SetProfitTarget(signal, CalculationMode.Price, targetPrice);

            fillCounted = false;
            orderBar    = CurrentBar;
            state       = SetupState.Pending;

            if (bull)
                EnterLongLimit(0, true, Contracts, entryPrice, signal);
            else
                EnterShortLimit(0, true, Contracts, entryPrice, signal);

            Print(string.Format("{0} {1} {2} limit {3} | SL {4} ({5}) | TP {6} | zone {7}",
                Time[0], Name, bull ? "BUY" : "SELL", entryPrice, stopPrice, stopSource, targetPrice, zoneName));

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
            else if (CancelIfTargetHitFirst && CurrentBar > orderBar
                     && (bull ? High[0] >= targetPrice : Low[0] <= targetPrice))
                reason = "Target hit before fill";

            if (reason != null)
                ResetSetup(reason);
        }

        private void ResetSetup(string reason)
        {
            bool wasPending = state == SetupState.Pending;

            if (wasPending && entryOrder != null && IsOrderActive(entryOrder))
                CancelOrder(entryOrder);

            if (ShowDrawings && setupId > 0)
            {
                if (wasPending)
                {
                    RemoveDrawObject(tag + "sLn");
                    RemoveDrawObject(tag + "tLn");
                    RemoveDrawObject(tag + "eLn");
                    RemoveDrawObject(tag + "eLbl");
                    RemoveDrawObject(tag + "sLbl");
                    RemoveDrawObject(tag + "tLbl");
                }
                if (!string.IsNullOrEmpty(reason))
                    DrawLabel(tag + "why", "x " + reason, 0, direction == 1 ? Low[0] : High[0],
                        direction == 1 ? -28 : 28, TextBrush);
            }

            RemoveLiveLines();
            state = SetupState.Idle;
        }

        #region Key liquidity levels

        private void StartRange(RangeTracker r)
        {
            r.Active = true;
            r.Hi = High[0]; r.HiBar = CurrentBar;
            r.Lo = Low[0];  r.LoBar = CurrentBar;
        }

        private void ExtendRange(RangeTracker r)
        {
            if (High[0] > r.Hi) { r.Hi = High[0]; r.HiBar = CurrentBar; }
            if (Low[0]  < r.Lo) { r.Lo = Low[0];  r.LoBar = CurrentBar; }
        }

        // Builds the range while the bar opens inside the window; when the window ends,
        // its high and low become key liquidity levels.
        private void TrackWindow(RangeTracker r, bool inWindow, string name)
        {
            if (inWindow)
            {
                if (!r.Active) StartRange(r);
                else ExtendRange(r);
                return;
            }
            if (!r.Active)
                return;
            r.Active = false;
            if (name == "NY")
                keyLevels.RemoveAll(k => k.Name.StartsWith("NY"));   // keep only the latest New York session
            AddKeyLevel(name + " high", r.Hi, r.HiBar, true);
            AddKeyLevel(name + " low",  r.Lo, r.LoBar, false);
        }

        private void AddKeyLevel(string name, double price, int bar, bool isHigh)
        {
            keyLevels.Add(new KeyLevel { Name = name, Price = price, Bar = bar, IsHigh = isHigh, Swept = false });
            keyLevelId++;
        }

        private void UpdateKeyLevels(DateTime et)
        {
            DateTime barOpen = et.AddMinutes(-BarsPeriod.Value);
            int m = barOpen.Hour * 60 + barOpen.Minute;
            TrackWindow(asiaRange,   InWindow(m, AsiaStart, AsiaEnd),       "Asia");
            TrackWindow(londonRange, InWindow(m, LondonStart, LondonEnd),   "London");
            TrackWindow(nyRange,     InWindow(m, NewYorkStart, NewYorkEnd), "NY");

            sweptKeyThisBar.Clear();
            foreach (KeyLevel kl in keyLevels)
            {
                if (kl.Swept || kl.Bar >= CurrentBar)
                    continue;
                if (kl.IsHigh ? High[0] > kl.Price : Low[0] < kl.Price)
                {
                    kl.Swept = true;
                    sweptKeyThisBar.Add(kl);
                }
            }
        }

        private void DrawKeyLevels()
        {
            if (!ShowKeyLevels || SweepSource == IctSweepSource.SwingPoints)
                return;
            foreach (KeyLevel kl in keyLevels)
            {
                if (kl.Swept || kl.Bar > CurrentBar)
                    continue;
                string t = "ICT_KL_" + kl.Name + "_" + kl.Bar;
                Draw.Line(this, t, false, CurrentBar - kl.Bar, kl.Price, 0, kl.Price, LiquidityBrush, DashStyleHelper.Dot, 1);
                DrawLabel(t + "_lbl", kl.Name, 0, kl.Price, kl.IsHigh ? 8 : -8, LiquidityBrush);
            }
        }

        #endregion

        // Breakeven: once the trade has moved BreakevenTriggerPoints in profit, move the stop to
        // entry plus BreakevenOffsetTicks (to cover commissions).
        private void ManageBreakeven(double hi, double lo, double last)
        {
            if (BreakevenTriggerPoints <= 0 || breakevenDone || Position.MarketPosition == MarketPosition.Flat)
                return;

            bool isLong = Position.MarketPosition == MarketPosition.Long;
            double fill = Position.AveragePrice;
            bestPriceInTrade = isLong ? Math.Max(bestPriceInTrade, hi) : Math.Min(bestPriceInTrade, lo);

            if ((isLong ? bestPriceInTrade - fill : fill - bestPriceInTrade) < BreakevenTriggerPoints)
                return;

            double be = RoundTick(isLong ? fill + BreakevenOffsetTicks * TickSize : fill - BreakevenOffsetTicks * TickSize);
            if (isLong ? be <= stopPrice : be >= stopPrice)
            {
                breakevenDone = true;   // the stop is already at or beyond breakeven (e.g. dragged)
                return;
            }
            // A stop can only rest on the correct side of the market; if price is already back
            // through the breakeven level, wait for it to come back.
            if (isLong ? last <= be + TickSize : last >= be - TickSize)
                return;

            stopPrice  = be;
            stopSource = "breakeven";
            SetStopLoss(isLong ? LongSignal : ShortSignal, CalculationMode.Price, stopPrice, false);
            breakevenDone = true;
            if (liveStopLine != null)
                SnapLine(liveStopLine, stopPrice);
            Print(Name + ": stop moved to breakeven " + stopPrice);
        }

        private void FinalizeTrade()
        {
            double pnl = 0;
            for (int i = tradeCountAtEntry; i < SystemPerformance.AllTrades.Count; i++)
                pnl += SystemPerformance.AllTrades[i].ProfitCurrency;

            pnlToday += pnl;
            if (MaxDailyLossCurrency > 0 && pnlToday <= -MaxDailyLossCurrency)
                dayLocked = true;
            if (DailyProfitTargetCurrency > 0 && pnlToday >= DailyProfitTargetCurrency)
                dayLocked = true;

            if (ShowDrawings)
            {
                Brush b = pnl >= 0 ? TargetBrush : StopBrush;
                DrawLabel(tag + "res", (pnl >= 0 ? "+$" : "-$") + Math.Abs(pnl).ToString("0"), 0,
                    pnl >= 0 ? (direction == 1 ? High[0] : Low[0]) : (direction == 1 ? Low[0] : High[0]),
                    (pnl >= 0) == (direction == 1) ? 16 : -16, b);
            }

            RemoveLiveLines();
            state = SetupState.Idle;
        }

        #endregion

        #region Order and execution events

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (order.Name != LongSignal && order.Name != ShortSignal)
                return;

            entryOrder = order;
            if (orderState == OrderState.Filled
                || ((orderState == OrderState.Cancelled || orderState == OrderState.Rejected) && filled == 0))
                entryOrder = null;

            if (orderState == OrderState.Rejected && state == SetupState.Pending)
                state = SetupState.Idle;
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price,
            int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null)
                return;

            string n = execution.Order.Name;
            if ((n == LongSignal || n == ShortSignal) && !fillCounted)
            {
                fillCounted       = true;
                tradesToday++;
                tradesThisSession++;
                tradeCountAtEntry = SystemPerformance.AllTrades.Count;
                breakevenDone     = false;
                bestPriceInTrade  = price;
                state             = SetupState.InTrade;
            }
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

        #region Draggable lines: drag the line and the order follows

        protected override void OnMarketData(MarketDataEventArgs marketDataUpdate)
        {
            if (State != State.Realtime)
                return;
            if (!AllowLineModification || !ShowDrawings)
            {
                if (marketDataUpdate.MarketDataType == MarketDataType.Last && state == SetupState.InTrade && !breakevenDone)
                    ManageBreakeven(marketDataUpdate.Price, marketDataUpdate.Price, marketDataUpdate.Price);
                return;
            }
            if (marketDataUpdate.MarketDataType != MarketDataType.Last)
                return;
            if (state == SetupState.InTrade && !breakevenDone)
                ManageBreakeven(marketDataUpdate.Price, marketDataUpdate.Price, marketDataUpdate.Price);
            if (state != SetupState.Pending && state != SetupState.InTrade)
                return;
            if ((DateTime.Now - lastLineSync).TotalMilliseconds < 200)
                return;

            lastLineSync = DateTime.Now;
            SyncLinesWithOrders(marketDataUpdate.Price);
        }

        private void SyncLinesWithOrders(double lastPrice)
        {
            bool bull = direction == 1;
            string signal = bull ? LongSignal : ShortSignal;

            // Entry: only while the limit order is still working
            if (state == SetupState.Pending && liveEntryLine != null)
            {
                double p = RoundTick(liveEntryLine.StartAnchor.Price);
                if (!SamePrice(p, entryPrice))
                {
                    if (bull ? p < lastPrice : p > lastPrice)
                    {
                        entryPrice = p;
                        if (bull) EnterLongLimit(0, true, Contracts, entryPrice, signal);
                        else      EnterShortLimit(0, true, Contracts, entryPrice, signal);
                        Print(Name + ": entry moved to " + entryPrice);
                    }
                    else
                        SnapLine(liveEntryLine, entryPrice);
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
                        stopPrice  = p;
                        stopSource = "manual";
                        SetStopLoss(signal, CalculationMode.Price, stopPrice, false);
                        Print(Name + ": stop moved to " + stopPrice);
                    }
                    else
                        SnapLine(liveStopLine, stopPrice);
                }
            }

            if (liveTargetLine != null)
            {
                double p = RoundTick(liveTargetLine.StartAnchor.Price);
                if (!SamePrice(p, targetPrice))
                {
                    if (bull ? p > reference : p < reference)
                    {
                        targetPrice = p;
                        SetProfitTarget(signal, CalculationMode.Price, targetPrice);
                        Print(Name + ": target moved to " + targetPrice);
                    }
                    else
                        SnapLine(liveTargetLine, targetPrice);
                }
            }
        }

        private void CreateLiveLines()
        {
            liveEntryLine  = Draw.HorizontalLine(this, LiveEntryTag,  entryPrice,  EntryBrush,  DashStyleHelper.Dash, 2);
            liveStopLine   = Draw.HorizontalLine(this, LiveStopTag,   stopPrice,   StopBrush,   DashStyleHelper.Dash, 2);
            liveEntryLine.IsLocked  = false;
            liveStopLine.IsLocked   = false;
            liveTargetLine = Draw.HorizontalLine(this, LiveTargetTag, targetPrice, TargetBrush, DashStyleHelper.Dash, 2);
            liveTargetLine.IsLocked = false;
        }

        private void RemoveLiveLines()
        {
            if (liveEntryLine != null)  { RemoveDrawObject(LiveEntryTag);  liveEntryLine  = null; }
            if (liveStopLine != null)   { RemoveDrawObject(LiveStopTag);   liveStopLine   = null; }
            if (liveTargetLine != null) { RemoveDrawObject(LiveTargetTag); liveTargetLine = null; }
        }

        private void SnapLine(HorizontalLine line, double price)
        {
            line.StartAnchor.Price = price;
            line.EndAnchor.Price   = price;
            ForceRefresh();
        }

        #endregion

        #region Drawing helpers

        private void DrawActiveTrade()
        {
            if (state != SetupState.Pending && state != SetupState.InTrade)
                return;

            bool bull = direction == 1;
            Brush zb = bull ? BullZoneBrush : BearZoneBrush;
            int start = CurrentBar - orderBar;
            double pv = Instrument.MasterInstrument.PointValue * Contracts;

            Draw.Rectangle(this, tag + "zone", false, CurrentBar - zoneStartBar, zoneTop, 0, zoneBottom, zb, zb, 25);
            DrawLabel(tag + "zoneLbl", zoneName, CurrentBar - zoneStartBar, bull ? zoneBottom : zoneTop, bull ? -12 : 12, zb);

            // Entry, stop and target as lines (no risk/reward boxes)
            Draw.Line(this, tag + "eLn", false, start, entryPrice, 0, entryPrice, EntryBrush, DashStyleHelper.Solid, 2);
            Draw.Line(this, tag + "sLn", false, start, stopPrice, 0, stopPrice, StopBrush, DashStyleHelper.Solid, 2);
            Draw.Line(this, tag + "tLn", false, start, targetPrice, 0, targetPrice, TargetBrush, DashStyleHelper.Solid, 2);

            DrawLabel(tag + "eLbl", (bull ? "BUY " : "SELL ") + entryPrice.ToString("0.0") + "  [" + zoneName + "]",
                0, entryPrice, 0, EntryBrush);
            DrawLabel(tag + "sLbl", "SL " + stopPrice.ToString("0.0") + "  -$" + (Math.Abs(entryPrice - stopPrice) * pv).ToString("0")
                + "  (" + stopSource + ")", 0, stopPrice, bull ? -10 : 10, StopBrush);
            DrawLabel(tag + "tLbl", "TP " + targetPrice.ToString("0.0") + "  +$" + (Math.Abs(targetPrice - entryPrice) * pv).ToString("0"),
                0, targetPrice, bull ? 10 : -10, TargetBrush);
        }

        private void DrawHtfLevels()
        {
            if (!ShowHtfLevels)
                return;
            if (!double.IsNaN(htfSwingHigh) && htfSwingHigh != drawnHtfHigh)
            {
                Draw.HorizontalLine(this, "ICT_HTF_H", htfSwingHigh, MssBrush, DashStyleHelper.Dot, 1);
                drawnHtfHigh = htfSwingHigh;
            }
            if (!double.IsNaN(htfSwingLow) && htfSwingLow != drawnHtfLow)
            {
                Draw.HorizontalLine(this, "ICT_HTF_L", htfSwingLow, MssBrush, DashStyleHelper.Dot, 1);
                drawnHtfLow = htfSwingLow;
            }
            if (!double.IsNaN(htfSwingHigh)) DrawLabel("ICT_HTF_H_lbl", "1H swing high", 0, htfSwingHigh, 8, MssBrush);
            if (!double.IsNaN(htfSwingLow))  DrawLabel("ICT_HTF_L_lbl", "1H swing low",  0, htfSwingLow, -8, MssBrush);
        }

        private void DrawDashboard()
        {
            string bias = htfBias == 1 ? "BULLISH" : htfBias == -1 ? "BEARISH" : "none yet";
            string sess = currentSession == SessionKind.Asia ? "Asia" : currentSession == SessionKind.NewYork ? "New York" : "out of session";
            string st = state == SetupState.Idle ? (dayLocked ? "Locked for the day" : "Waiting for a sweep")
                      : state == SetupState.Swept ? "Swept, waiting for MSS"
                      : state == SetupState.Pending ? "Limit working (" + zoneName + ")"
                      : "In trade";
            string text = "ICT MGC Session Bot"
                + "\n1H bias      : " + bias
                + "\nSession      : " + sess
                + "\nTrades today : " + tradesToday + " / " + MaxTradesPerDay
                + "\nDay P&L      : " + (pnlToday >= 0 ? "+$" : "-$") + Math.Abs(pnlToday).ToString("0")
                + "\nState        : " + st;

            Draw.TextFixed(this, "ICT_DASH", text, TextPosition.TopLeft, Brushes.White, dashFont,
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

        // ---------- 1. Sessions ----------
        [NinjaScriptProperty]
        [Display(Name = "Trade Asia session", GroupName = "1. Sessions (New York time, HHMM)", Order = 1)]
        public bool TradeAsia { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia start", GroupName = "1. Sessions (New York time, HHMM)", Order = 2)]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia end", GroupName = "1. Sessions (New York time, HHMM)", Order = 3)]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York session", GroupName = "1. Sessions (New York time, HHMM)", Order = 4)]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "New York start", GroupName = "1. Sessions (New York time, HHMM)", Order = 5)]
        public int NewYorkStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "New York end", GroupName = "1. Sessions (New York time, HHMM)", Order = 6)]
        public int NewYorkEnd { get; set; }

        [Display(Name = "Close open trade at session end", GroupName = "1. Sessions (New York time, HHMM)", Order = 7)]
        public bool CloseAtSessionEnd { get; set; }

        [Display(Name = "Prop-firm flatten (before 18:00)", GroupName = "1. Sessions (New York time, HHMM)", Order = 8)]
        public bool UseFlattenTime { get; set; }

        [Range(0, 2359)]
        [Display(Name = "Flatten time", GroupName = "1. Sessions (New York time, HHMM)", Order = 9)]
        public int FlattenTime { get; set; }

        // ---------- 2. Risk ----------
        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Contracts", GroupName = "2. Risk / prop firm", Order = 1)]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, double.MaxValue)]
        [Display(Name = "Max stop (points)", Description = "Stop = this or the session low/high, whichever is smaller", GroupName = "2. Risk / prop firm", Order = 2)]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, double.MaxValue)]
        [Display(Name = "Target (points)", GroupName = "2. Risk / prop firm", Order = 3)]
        public double TargetPoints { get; set; }


        [Range(0, int.MaxValue)]
        [Display(Name = "Stop buffer beyond session H/L (ticks)", GroupName = "2. Risk / prop firm", Order = 4)]
        public int StopBufferTicks { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Min stop (points, 0 = off)", Description = "If the session low/high stop would be tighter than this, widen it to this", GroupName = "2. Risk / prop firm", Order = 5)]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", GroupName = "2. Risk / prop firm", Order = 6)]
        public int MaxTradesPerDay { get; set; }

        [Range(1, int.MaxValue)]
        [Display(Name = "Max trades per session", GroupName = "2. Risk / prop firm", Order = 7)]
        public int MaxTradesPerSession { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Breakeven after (points, 0 = off)", Description = "Move the stop to entry once the trade is this many points in profit", GroupName = "2. Risk / prop firm", Order = 6)]
        public double BreakevenTriggerPoints { get; set; }

        [Range(0, 100)]
        [Display(Name = "Breakeven offset (ticks)", Description = "Stop goes this many ticks past entry, to cover commissions", GroupName = "2. Risk / prop firm", Order = 6)]
        public int BreakevenOffsetTicks { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Daily loss limit $ (0 = off)", GroupName = "2. Risk / prop firm", Order = 8)]
        public double MaxDailyLossCurrency { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Daily profit target $ (0 = off)", GroupName = "2. Risk / prop firm", Order = 9)]
        public double DailyProfitTargetCurrency { get; set; }

        // ---------- 3. Market structure ----------
        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "1H swing strength (bars each side)", GroupName = "3. Market structure", Order = 1)]
        public int HtfSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "15m swing strength (bars each side)", GroupName = "3. Market structure", Order = 2)]
        public int LtfSwingStrength { get; set; }

        [Range(5, 500)]
        [Display(Name = "Liquidity lookback (15m bars)", GroupName = "3. Market structure", Order = 3)]
        public int LiquidityLookbackBars { get; set; }

        [Range(1, 100)]
        [Display(Name = "Max bars from sweep to MSS", GroupName = "3. Market structure", Order = 4)]
        public int SweepValidityBars { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Min MSS candle body (points)", GroupName = "3. Market structure", Order = 5)]
        public double MinMssBodyPoints { get; set; }

        // ---------- 4. Entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry model", GroupName = "4. Entry", Order = 1)]
        public IctEntryModel EntryModel { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Small FVG threshold (points)", Description = "An FVG smaller than this is entered on the first touch (edge)", GroupName = "4. Entry", Order = 2)]
        public double SmallFvgPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry level for larger FVG", Description = "Used when the FVG is at least the small-FVG threshold", GroupName = "4. Entry", Order = 3)]
        public IctEntryLevel EntryLevel { get; set; }

        [Display(Name = "Entry level for breaker", GroupName = "4. Entry", Order = 4)]
        public IctEntryLevel BreakerEntryLevel { get; set; }

        [Range(0, double.MaxValue)]
        [Display(Name = "Min FVG size (points)", GroupName = "4. Entry", Order = 5)]
        public double MinFvgPoints { get; set; }

        [Range(1, 200)]
        [Display(Name = "Cancel unfilled entry after (bars)", GroupName = "4. Entry", Order = 6)]
        public int EntryExpiryBars { get; set; }

        [Display(Name = "Cancel if target hit before fill", GroupName = "4. Entry", Order = 7)]
        public bool CancelIfTargetHitFirst { get; set; }

        // ---------- 6. Filters ----------
        [NinjaScriptProperty]
        [Display(Name = "Liquidity to sweep", Description = "KeyLevels: previous day, Asia, London and previous New York session highs/lows. SwingPoints: any 15m swing. Both: either", GroupName = "6. Filters", Order = 1)]
        public IctSweepSource SweepSource { get; set; }

        [Range(0, 2359)]
        [Display(Name = "London range start (HHMM)", GroupName = "6. Filters", Order = 2)]
        public int LondonStart { get; set; }

        [Range(0, 2359)]
        [Display(Name = "London range end (HHMM)", GroupName = "6. Filters", Order = 3)]
        public int LondonEnd { get; set; }

        [Display(Name = "News filter (no entries)", GroupName = "6. Filters", Order = 4)]
        public bool UseNewsFilter { get; set; }

        [Range(0, 2359)]
        [Display(Name = "News window start (HHMM)", GroupName = "6. Filters", Order = 5)]
        public int NewsStart { get; set; }

        [Range(0, 2359)]
        [Display(Name = "News window end (HHMM)", GroupName = "6. Filters", Order = 6)]
        public int NewsEnd { get; set; }

        [Display(Name = "Show key liquidity levels", GroupName = "6. Filters", Order = 7)]
        public bool ShowKeyLevels { get; set; }

        // ---------- 5. Chart ----------
        [Display(Name = "Show drawings", GroupName = "5. Chart", Order = 1)]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Drag lines to modify orders (real time)", GroupName = "5. Chart", Order = 2)]
        public bool AllowLineModification { get; set; }

        [Display(Name = "Show session boxes", GroupName = "5. Chart", Order = 3)]
        public bool ShowSessionBoxes { get; set; }

        [Display(Name = "Show 1H swing levels", GroupName = "5. Chart", Order = 4)]
        public bool ShowHtfLevels { get; set; }

        [XmlIgnore]
        [Display(Name = "Bullish zone color", GroupName = "5. Chart", Order = 10)]
        public Brush BullZoneBrush { get; set; }
        [Browsable(false)]
        public string BullZoneBrushSerializable { get { return Serialize.BrushToString(BullZoneBrush); } set { BullZoneBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bearish zone color", GroupName = "5. Chart", Order = 11)]
        public Brush BearZoneBrush { get; set; }
        [Browsable(false)]
        public string BearZoneBrushSerializable { get { return Serialize.BrushToString(BearZoneBrush); } set { BearZoneBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Entry color", GroupName = "5. Chart", Order = 12)]
        public Brush EntryBrush { get; set; }
        [Browsable(false)]
        public string EntryBrushSerializable { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Stop color", GroupName = "5. Chart", Order = 13)]
        public Brush StopBrush { get; set; }
        [Browsable(false)]
        public string StopBrushSerializable { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Target color", GroupName = "5. Chart", Order = 14)]
        public Brush TargetBrush { get; set; }
        [Browsable(false)]
        public string TargetBrushSerializable { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Liquidity sweep color", GroupName = "5. Chart", Order = 15)]
        public Brush LiquidityBrush { get; set; }
        [Browsable(false)]
        public string LiquidityBrushSerializable { get { return Serialize.BrushToString(LiquidityBrush); } set { LiquidityBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "MSS / structure color", GroupName = "5. Chart", Order = 16)]
        public Brush MssBrush { get; set; }
        [Browsable(false)]
        public string MssBrushSerializable { get { return Serialize.BrushToString(MssBrush); } set { MssBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Session box color", GroupName = "5. Chart", Order = 17)]
        public Brush SessionBrush { get; set; }
        [Browsable(false)]
        public string SessionBrushSerializable { get { return Serialize.BrushToString(SessionBrush); } set { SessionBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Text color", GroupName = "5. Chart", Order = 18)]
        public Brush TextBrush { get; set; }
        [Browsable(false)]
        public string TextBrushSerializable { get { return Serialize.BrushToString(TextBrush); } set { TextBrush = Serialize.StringToBrush(value); } }

        #endregion
    }
}
