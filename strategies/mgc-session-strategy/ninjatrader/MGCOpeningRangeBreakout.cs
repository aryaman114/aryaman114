// =============================================================================
//  MGC NEW YORK OPENING RANGE BREAKOUT (v3.3)  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Built and tested on real MGC 02-26 1-minute data (2 - 22 Jan 2026).
//
//  SESSION INDICATOR (New York time, each start/end is a setting):
//    ASIA 20:00-00:00   LONDON 02:00-05:00   NEW YORK 07:00-10:00   LC 10:00-12:00
//    Each session is drawn as a box labelled with its name, start and end time.
//  TRADES ONLY IN THE NEW YORK SESSION: entries and exits happen between the
//  New York start and end; anything still open is closed at the New York end.
//
//  OPENING RANGE: high / low of 08:20 - 08:50 New York time (COMEX gold open).
//  BUY : the first 5-min candle from 08:50 to the New York end that CLOSES ABOVE
//        the range high AND above the session VWAP  ->  buy at the close.
//  SELL: the first 5-min candle from 08:50 to the New York end that CLOSES BELOW
//        the range low AND below the session VWAP   ->  sell at the close.
//  Only the first qualifying breakout of the day counts. If its stop would be
//  wider than 12 points, there is no trade that day.
//
//  ENTRY MODE (setting "Entry mode"):
//    BreakoutClose (default) - enter at the close of the breakout candle (above).
//    FvgRetrace (ICT)        - after the breakout, use the Fair Value Gap the move left
//        behind and wait for price to come back into it:
//        * bullish FVG: candle 3 low > candle 1 high (gap = c1 high .. c3 low),
//          bearish FVG: candle 3 high < candle 1 low; gap at least 1 point;
//          formed by the breakout move (up to 6 candles before the breakout candle,
//          or within 2 candles after it), in the breakout direction.
//        * BUY/SELL limit order at the FVG midpoint (consequent encroachment).
//        * Stop 1 tick beyond candle 1 of the FVG (skip if wider than 12 points).
//        * Cancelled if a candle closes through the far side of the FVG, after
//          12 candles, or at the New York end.
//
//  STOP:    the opening-range midpoint.
//  TARGETS: half the contracts at +10 points, the rest at +15 points; the
//           runner's stop moves to breakeven once +10 is reached.
//           (1 point = $1.00 of gold price = $10 per MGC contract.)
//  SIZE:    whole contracts from a fixed dollar risk per trade ($200 default).
//  RULES:   1 trade per day, no trades on Monday, flat at the New York session end.
//
//  Install: copy to Documents\NinjaTrader 8\bin\Custom\Strategies\ and press F5
//  in the NinjaScript Editor (or New Strategy > paste > F5).
//  Chart:   MGC front month, 5 Minute, Trading hours = an ETH / 24-hour template
//           (the VWAP starts at the 18:00 New York session open).
//  Times are New York time whatever your PC time zone is.
//  Educational tool. 15 trading days of data is NOT enough to prove an edge:
//  backtest on more months, replay and sim-trade before using real money.
// =============================================================================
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
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

public enum MGCOrbEntryMode
{
    BreakoutClose,
    FvgRetrace
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MGCOpeningRangeBreakout : Strategy
    {
        private class SessionBox
        {
            public double H = double.NaN, L = double.NaN;
            public int StartBar = -1;
            public bool PrevIn;
        }

        private TimeZoneInfo etZone;
        private readonly SessionBox asia = new SessionBox(), london = new SessionBox(), ny = new SessionBox(), lc = new SessionBox();

        // Opening range
        private double orH = double.NaN, orL = double.NaN;
        private int orStartBar = -1;
        private bool breakoutSeen;              // the day's first qualifying breakout has happened

        // ICT Fair Value Gaps seen today (most recent bullish / bearish) and the FVG entry state
        private double bullTop = double.NaN, bullBot = double.NaN, bullC1Low = double.NaN;
        private double bearTop = double.NaN, bearBot = double.NaN, bearC1High = double.NaN;
        private int bullBar = -1, bearBar = -1;
        private int brkDir, brkBar = -1;
        private int fvgState;                   // 0 idle, 1 hunting for the FVG, 2 limit order working, 3 done
        private double fvgTop, fvgBot, fvgEntry, fvgStop;
        private int fvgBar, fvgQty, fvgTradesAtStart;

        // Session VWAP (from 18:00 New York)
        private double cumPV, cumVol, vwap = double.NaN;

        // Active trade
        private string runnerTag = string.Empty;
        private double tRef, tT1;
        private bool split, beDone;
        private string dayNote = string.Empty;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC: session indicator (Asia/London/New York/London Close) + New York opening range breakout with VWAP filter, both directions, 10/15-point targets, New York session only.";
                Name = "MGCOpeningRangeBreakout";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;     // two legs (target 1 / target 2)
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 1;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 1;
                IsInstantiatedOnEachOptimizationIteration = true;

                AsiaStart = 2000; AsiaEnd = 0;
                LondonStart = 200; LondonEnd = 500;
                NYStart = 700; NYEnd = 1000;
                LCStart = 1000; LCEnd = 1200;
                DrawSessions = true;

                RangeStart = 820; RangeEnd = 850;
                UseVwapFilter = true; MaxStopPoints = 12;
                Target1Points = 10; Target2Points = 15;
                RiskUSD = 200; MaxQty = 10; SkipMonday = true;
                EntryMode = MGCOrbEntryMode.BreakoutClose;
                MinFvgPoints = 1.0; FvgEntryPct = 50; FvgLookbackBars = 6; FvgWaitBars = 2; FvgMaxBars = 12;
                DrawRange = true;

                AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Hash, "RangeHigh");
                AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Hash, "RangeLow");
                AddPlot(new Stroke(Brushes.Gray, 1), PlotStyle.Hash, "RangeMid");
                AddPlot(new Stroke(Brushes.Orange, 1), PlotStyle.Line, "SessionVWAP");
            }
            else if (State == State.DataLoaded)
            {
                try
                {
                    etZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                }
                catch (Exception)
                {
                    etZone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
                }
            }
        }

        private static int Hhmm(DateTime t)
        {
            return t.Hour * 100 + t.Minute;
        }

        private static bool InWindow(int t, int start, int end)
        {
            return start < end ? (t >= start && t < end) : (t >= start || t < end);
        }

        private static string Clock(int hhmm)
        {
            return string.Format("{0:00}:{1:00}", hhmm / 100, hhmm % 100);
        }

        // Places the two-leg bracket: market entries (breakout close) or limit entries (FVG retrace).
        // Limit entries must be re-submitted on every bar while they should stay working.
        private string SubmitBracket(int dir, bool limit, double price, double stop, int qty, string tag)
        {
            double tp1 = Instrument.MasterInstrument.RoundToTickSize(price + dir * Target1Points);
            double tp2 = Instrument.MasterInstrument.RoundToTickSize(price + dir * Target2Points);
            split = qty >= 2 && Target2Points > Target1Points;
            int q1 = split ? (qty + 1) / 2 : qty, q2 = qty - q1;
            string a = split ? tag + "-T1" : tag, b = tag + "-T2";

            SetStopLoss(a, CalculationMode.Price, stop, false);
            SetProfitTarget(a, CalculationMode.Price, tp1);
            if (split)
            {
                SetStopLoss(b, CalculationMode.Price, stop, false);
                SetProfitTarget(b, CalculationMode.Price, tp2);
            }
            if (dir == 1)
            {
                if (limit) EnterLongLimit(q1, price, a); else EnterLong(q1, a);
                if (split) { if (limit) EnterLongLimit(q2, price, b); else EnterLong(q2, b); }
            }
            else
            {
                if (limit) EnterShortLimit(q1, price, a); else EnterShort(q1, a);
                if (split) { if (limit) EnterShortLimit(q2, price, b); else EnterShort(q2, b); }
            }
            runnerTag = split ? b : a;
            tRef = price;
            tT1 = Target1Points;
            beDone = false;
            return split ? string.Format("{0} @ T1 {1}, {2} @ T2 {3}, stop {4}", q1, tp1, q2, tp2, stop)
                         : string.Format("{0} @ T1 {1}, stop {2}", qty, tp1, stop);
        }

        // Session indicator: a box over each session, labelled with its name, start and end time
        private void TrackSession(SessionBox s, bool inSess, string name, int start, int end, Brush brush)
        {
            if (inSess)
            {
                if (!s.PrevIn)
                {
                    s.H = High[0];
                    s.L = Low[0];
                    s.StartBar = CurrentBar;
                }
                else
                {
                    s.H = Math.Max(s.H, High[0]);
                    s.L = Math.Min(s.L, Low[0]);
                }
                if (DrawSessions)
                {
                    Draw.Rectangle(this, name + s.StartBar, false, CurrentBar - s.StartBar, s.H, 0, s.L, brush, brush, 8);
                    Draw.Text(this, name + "Lbl" + s.StartBar, name + "  " + Clock(start) + "-" + Clock(end), CurrentBar - s.StartBar, s.H + 8 * TickSize, brush);
                }
            }
            s.PrevIn = inSess;
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;

            // ---- New York time of the bar open and close (NinjaTrader stamps bars with their close time)
            DateTime barTime = DateTime.SpecifyKind(Time[0], DateTimeKind.Unspecified);   // avoids a "Kind" conversion error
            DateTime barCloseEt = TimeZoneInfo.ConvertTime(barTime, Core.Globals.GeneralOptions.TimeZoneInfo, etZone);
            DateTime barOpenEt = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? barCloseEt.AddMinutes(-BarsPeriod.Value) : barCloseEt;
            int openHm = Hhmm(barOpenEt), closeHm = Hhmm(barCloseEt);

            // ---- New trading day (18:00 New York on an ETH template)
            if (Bars.IsFirstBarOfSession)
            {
                cumPV = 0;
                cumVol = 0;
                orH = orL = double.NaN;
                orStartBar = -1;
                breakoutSeen = false;
                dayNote = string.Empty;
                bullTop = bullBot = bullC1Low = bearTop = bearBot = bearC1High = double.NaN;
                bullBar = bearBar = brkBar = -1;
                fvgState = 0;
            }

            // ---- Session indicator
            bool inNY = InWindow(openHm, NYStart, NYEnd);
            TrackSession(asia, InWindow(openHm, AsiaStart, AsiaEnd), "ASIA", AsiaStart, AsiaEnd, Brushes.RoyalBlue);
            TrackSession(london, InWindow(openHm, LondonStart, LondonEnd), "LONDON", LondonStart, LondonEnd, Brushes.DarkOrange);
            TrackSession(ny, inNY, "NEW YORK", NYStart, NYEnd, Brushes.SeaGreen);
            TrackSession(lc, InWindow(openHm, LCStart, LCEnd), "LC", LCStart, LCEnd, Brushes.MediumPurple);

            // ---- Session VWAP
            cumPV += (High[0] + Low[0] + Close[0]) / 3.0 * Volume[0];
            cumVol += Volume[0];
            vwap = cumVol > 0 ? cumPV / cumVol : Close[0];

            // ---- Opening range
            if (openHm >= RangeStart && openHm < RangeEnd)
            {
                if (double.IsNaN(orH))
                {
                    orH = High[0];
                    orL = Low[0];
                    orStartBar = CurrentBar;
                }
                else
                {
                    orH = Math.Max(orH, High[0]);
                    orL = Math.Min(orL, Low[0]);
                }
                if (DrawRange)
                    Draw.Rectangle(this, "OR" + orStartBar, false, CurrentBar - orStartBar, orH, 0, orL, Brushes.DodgerBlue, Brushes.DodgerBlue, 10);
            }
            double mid = (orH + orL) / 2.0;

            // ---- ICT Fair Value Gaps (3-candle pattern) inside the New York session, from the opening range on
            if (CurrentBar >= 2 && inNY && openHm >= RangeStart)
            {
                if (Low[0] - High[2] >= MinFvgPoints)
                {
                    bullTop = Low[0];
                    bullBot = High[2];
                    bullC1Low = Low[2];
                    bullBar = CurrentBar;
                }
                if (Low[2] - High[0] >= MinFvgPoints)
                {
                    bearTop = Low[2];
                    bearBot = High[0];
                    bearC1High = High[2];
                    bearBar = CurrentBar;
                }
            }
            bool nyEnding = inNY && !InWindow(closeHm, NYStart, NYEnd);

            // ---- Breakout: the first 5-min close outside the range, on the right side of VWAP
            if (!breakoutSeen && !double.IsNaN(orH) && inNY && openHm >= RangeEnd)
            {
                bool up = Close[0] > orH && (!UseVwapFilter || Close[0] > vwap);
                bool dn = Close[0] < orL && (!UseVwapFilter || Close[0] < vwap);
                if (up || dn)
                {
                    breakoutSeen = true;
                    int dir = up ? 1 : -1;
                    brkDir = dir;
                    brkBar = CurrentBar;
                    string side = up ? "BUY" : "SELL";

                    if (SkipMonday && barOpenEt.DayOfWeek == DayOfWeek.Monday)
                        dayNote = side + " breakout skipped: Monday";
                    else if (Position.MarketPosition != MarketPosition.Flat)
                        dayNote = side + " breakout skipped: already in a position";
                    else if (EntryMode == MGCOrbEntryMode.FvgRetrace)
                    {
                        fvgState = 1;                       // look for the FVG below (same bar included)
                        dayNote = side + " breakout: looking for the FVG";
                    }
                    else
                    {
                        double dist = Math.Abs(Close[0] - mid);
                        int qty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
                        if (dist > MaxStopPoints)
                            dayNote = string.Format("{0} breakout skipped: stop {1:F1} pts > {2:F1}", side, dist, MaxStopPoints);
                        else if (qty < 1)
                            dayNote = side + " breakout skipped: size rounds to 0 contracts";
                        else
                        {
                            double stop = Instrument.MasterInstrument.RoundToTickSize(mid);
                            dayNote = side + " " + qty + ": " + SubmitBracket(dir, false, Close[0], stop, qty, up ? "ORB-L" : "ORB-S");
                            string msg = string.Format("MGC ORB {0} | entry ~{1} | range {2}-{3} | VWAP {4:F1} | {5}", side, Close[0], orL, orH, vwap, dayNote);
                            if (State == State.Realtime)
                                Alert("MGCORB" + CurrentBar, Priority.High, msg, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
                        }
                    }
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + dayNote);
                }
            }

            // ---- FVG retrace entry (ICT): pick the breakout's FVG, then work a limit order at its midpoint
            if (fvgState == 1)
            {
                bool haveBull = brkDir == 1 && bullBar >= brkBar - FvgLookbackBars;
                bool haveBear = brkDir == -1 && bearBar >= brkBar - FvgLookbackBars;
                string side = brkDir == 1 ? "BUY" : "SELL";
                if (haveBull || haveBear)
                {
                    fvgTop = haveBull ? bullTop : bearTop;
                    fvgBot = haveBull ? bullBot : bearBot;
                    fvgBar = haveBull ? bullBar : bearBar;
                    double edge = brkDir == 1 ? fvgTop : fvgBot;       // the side price reaches first
                    fvgEntry = Instrument.MasterInstrument.RoundToTickSize(edge - brkDir * (fvgTop - fvgBot) * FvgEntryPct / 100.0);
                    fvgStop = brkDir == 1 ? bullC1Low - TickSize : bearC1High + TickSize;
                    double dist = Math.Abs(fvgEntry - fvgStop);
                    fvgQty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
                    if (dist > MaxStopPoints)
                    {
                        fvgState = 3;
                        dayNote = string.Format("{0} FVG skipped: stop {1:F1} pts > {2:F1}", side, dist, MaxStopPoints);
                    }
                    else if (fvgQty < 1)
                    {
                        fvgState = 3;
                        dayNote = side + " FVG skipped: size rounds to 0 contracts";
                    }
                    else
                    {
                        fvgState = 2;
                        fvgTradesAtStart = SystemPerformance.AllTrades.Count;
                        dayNote = string.Format("{0} FVG {1}-{2}: limit {3}", side, fvgBot, fvgTop, fvgEntry);
                        if (State == State.Realtime)
                            Alert("MGCFVG" + CurrentBar, Priority.High, "MGC " + dayNote, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
                        if (DrawRange)
                            Draw.Rectangle(this, "FVG" + fvgBar, false, CurrentBar - fvgBar + 2, fvgTop, 0, fvgBot,
                                brkDir == 1 ? Brushes.LimeGreen : Brushes.IndianRed, brkDir == 1 ? Brushes.LimeGreen : Brushes.IndianRed, 25);
                    }
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + dayNote);
                }
                else if (CurrentBar >= brkBar + FvgWaitBars || nyEnding)
                {
                    fvgState = 3;
                    dayNote = side + " breakout: no FVG, no trade";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + dayNote);
                }
            }
            if (fvgState == 2)
            {
                string side = brkDir == 1 ? "BUY" : "SELL";
                if (Position.MarketPosition != MarketPosition.Flat || SystemPerformance.AllTrades.Count > fvgTradesAtStart)
                {
                    fvgState = 3;                           // filled: the bracket manages (or already closed) the trade
                    dayNote = side + " FVG limit filled";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + dayNote);
                }
                else if (brkDir == 1 ? Close[0] < fvgBot : Close[0] > fvgTop)
                {
                    fvgState = 3;
                    dayNote = side + " FVG cancelled: candle closed through the gap";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + dayNote);
                }
                else if (CurrentBar - fvgBar >= FvgMaxBars || nyEnding || !inNY)
                {
                    fvgState = 3;
                    dayNote = side + " FVG cancelled: not filled in time";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + dayNote);
                }
                else
                {
                    string legs = SubmitBracket(brkDir, true, fvgEntry, fvgStop, fvgQty, brkDir == 1 ? "FVG-L" : "FVG-S");
                    if (DrawRange)
                        Draw.Rectangle(this, "FVG" + fvgBar, false, CurrentBar - fvgBar + 2, fvgTop, 0, fvgBot,
                            brkDir == 1 ? Brushes.LimeGreen : Brushes.IndianRed, brkDir == 1 ? Brushes.LimeGreen : Brushes.IndianRed, 25);
                    dayNote = string.Format("{0} FVG {1}-{2}: limit {3}, {4} {5}", side, fvgBot, fvgTop, fvgEntry, side, legs);
                }
            }

            // ---- Runner to breakeven once target 1 is reached
            if (split && !beDone && Position.MarketPosition != MarketPosition.Flat)
            {
                bool lng = Position.MarketPosition == MarketPosition.Long;
                if (lng ? High[0] >= tRef + tT1 : Low[0] <= tRef - tT1)
                {
                    SetStopLoss(runnerTag, CalculationMode.Price, Position.AveragePrice, false);
                    beDone = true;
                }
            }

            // ---- Flat at the New York session end (order goes out at the close of the last New York bar)
            if (nyEnding || (!inNY && Position.MarketPosition != MarketPosition.Flat))
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("Time exit");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("Time exit");
            }

            // ---- Plots
            if (!double.IsNaN(orH) && openHm >= RangeStart && inNY)
            {
                RangeHigh[0] = orH;
                RangeLow[0] = orL;
                RangeMid[0] = mid;
            }
            SessionVWAP[0] = vwap;

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE"
                              : SkipMonday && barOpenEt.DayOfWeek == DayOfWeek.Monday ? "MONDAY - NO TRADES"
                              : breakoutSeen ? "DONE FOR TODAY"
                              : !inNY ? "OUTSIDE NEW YORK SESSION" : double.IsNaN(orH) ? "WAITING FOR RANGE" : "WATCHING BREAKOUT";
                string sessions = string.Format("Asia {0}-{1}  London {2}-{3}  New York {4}-{5}  LC {6}-{7}",
                    Clock(AsiaStart), Clock(AsiaEnd), Clock(LondonStart), Clock(LondonEnd), Clock(NYStart), Clock(NYEnd), Clock(LCStart), Clock(LCEnd));
                string panel = string.Format("MGC Opening Range Breakout ({7}): {0}\n{1}\nRange {2} - {3}   mid {4}\nVWAP {5:F1}\n{6}",
                    status, sessions, orL, orH, double.IsNaN(mid) ? 0 : mid, vwap, dayNote, EntryMode);
                Draw.TextFixed(this, "MGCORBStatus", panel, TextPosition.TopRight);
            }
        }

        #region Plots
        [Browsable(false)]
        [XmlIgnore]
        public Series<double> RangeHigh { get { return Values[0]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> RangeLow { get { return Values[1]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> RangeMid { get { return Values[2]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> SessionVWAP { get { return Values[3]; } }
        #endregion

        #region Properties
        // 1. Sessions (New York time, HHMM) - copy these from your session indicator
        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia start (HHMM ET)", Order = 1, GroupName = "1. Sessions (New York time)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia end (HHMM ET)", Order = 2, GroupName = "1. Sessions (New York time)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London start (HHMM ET)", Order = 3, GroupName = "1. Sessions (New York time)")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London end (HHMM ET)", Order = 4, GroupName = "1. Sessions (New York time)")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York start (HHMM ET) - trading allowed from here", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int NYStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York end (HHMM ET) - flat here", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int NYEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close start (HHMM ET)", Order = 7, GroupName = "1. Sessions (New York time)")]
        public int LCStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close end (HHMM ET)", Order = 8, GroupName = "1. Sessions (New York time)")]
        public int LCEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Draw session boxes with start/end times", Order = 9, GroupName = "1. Sessions (New York time)")]
        public bool DrawSessions { get; set; }

        // 1b. Opening range (inside the New York session)
        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Opening range start (HHMM ET)", Order = 10, GroupName = "1. Sessions (New York time)")]
        public int RangeStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Opening range end (HHMM ET)", Order = 11, GroupName = "1. Sessions (New York time)")]
        public int RangeEnd { get; set; }

        // 2. Entry
        [NinjaScriptProperty]
        [Display(Name = "VWAP filter (buy above, sell below)", Order = 1, GroupName = "2. Entry")]
        public bool UseVwapFilter { get; set; }

        [NinjaScriptProperty][Range(1, double.MaxValue)]
        [Display(Name = "Max stop (points), skip if wider", Order = 2, GroupName = "2. Entry")]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry mode (breakout close or ICT FVG retrace)", Order = 3, GroupName = "2. Entry")]
        public MGCOrbEntryMode EntryMode { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "FVG: minimum gap (points)", Order = 4, GroupName = "2. Entry")]
        public double MinFvgPoints { get; set; }

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "FVG: entry level in the gap (% from the near edge, 50 = midpoint)", Order = 5, GroupName = "2. Entry")]
        public double FvgEntryPct { get; set; }

        [NinjaScriptProperty][Range(0, 50)]
        [Display(Name = "FVG: may form up to N candles before the breakout", Order = 6, GroupName = "2. Entry")]
        public int FvgLookbackBars { get; set; }

        [NinjaScriptProperty][Range(0, 20)]
        [Display(Name = "FVG: or within N candles after the breakout", Order = 7, GroupName = "2. Entry")]
        public int FvgWaitBars { get; set; }

        [NinjaScriptProperty][Range(1, 100)]
        [Display(Name = "FVG: cancel the limit order after N candles", Order = 8, GroupName = "2. Entry")]
        public int FvgMaxBars { get; set; }

        // 3. Targets
        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target 1 (points) - half off", Order = 1, GroupName = "3. Targets")]
        public double Target1Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target 2 (points) - runner, stop to breakeven after target 1", Order = 2, GroupName = "3. Targets")]
        public double Target2Points { get; set; }

        // 4. Risk (prop firm)
        [NinjaScriptProperty][Range(10, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 1, GroupName = "4. Risk (prop firm)")]
        public double RiskUSD { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "4. Risk (prop firm)")]
        public int MaxQty { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on Monday", Order = 3, GroupName = "4. Risk (prop firm)")]
        public bool SkipMonday { get; set; }

        // 5. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw opening range box", Order = 1, GroupName = "5. Visuals")]
        public bool DrawRange { get; set; }
        #endregion
    }
}
