// =============================================================================
//  MGC OPENING RANGE BREAKOUT - NEW YORK + ASIA (v3.15)  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Built and tested on real MGC 02-26 1-minute data (2 - 22 Jan 2026).
//
//  SESSION INDICATOR (New York time, each start/end is a setting):
//    ASIA 20:00-00:00   LONDON 02:00-05:00   NEW YORK 07:00-10:00   LC 10:00-12:00
//    Each session is drawn as a box labelled with its name, start and end time
//    (fill opacity 30%, outline width 1, label text size 9; all are settings).
//    Opening-range boxes: fill opacity 10%, outline width 1 (also settings).
//
//  TWO ENTRY MODULES, the same rules in two sessions (each can be switched off):
//    NEW YORK: opening range 08:20 - 08:50 (COMEX gold open), entries until 10:00,
//              flat at 10:00.
//    ASIA:     opening range 20:00 - 20:30 (Shanghai gold open), entries until 00:00,
//              flat at 00:00.
//  BUY : the first 5-min candle after the range that CLOSES AT LEAST 0.5 POINTS
//        ABOVE the range high AND above the session VWAP AND above the EMA 14
//        ->  buy at the close.
//  SELL: the first 5-min candle after the range that CLOSES AT LEAST 0.5 POINTS
//        BELOW the range low AND below the session VWAP AND below the EMA 14
//        ->  sell at the close.
//  Weaker closes (a marginal poke through the range) are ignored and the bot keeps
//  watching: on the Jan 2026 data this cut losing trades from 6 to 4.
//  Only the first qualifying breakout of each module counts each day. If its stop
//  would be wider than the max stop, that module does not trade that day.
//
//  STOP:    the opening-range midpoint.
//  TARGETS: half the contracts at +15 points, the rest at +20 points; the
//           runner's stop moves to breakeven once +15 is reached (New York and Asia).
//           (1 point = $1.00 of gold price = $10 per MGC contract.)
//  SIZE:    whole contracts from a fixed dollar risk per trade ($200 default).
//  RULES:   at most 1 Asia + 1 New York trade per trading day, one position at a
//           time, no trades on Monday's trading day (Sunday 18:00 - Monday 17:00).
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

        // One opening-range entry module (New York or Asia)
        private class RangeSetup
        {
            public string Name, Tag;
            public double H = double.NaN, L = double.NaN;
            public int StartBar = -1;
            public bool Seen;                   // the module's first qualifying breakout has happened today
            public string Note = string.Empty;
            public void Reset()
            {
                H = L = double.NaN;
                StartBar = -1;
                Seen = false;
                Note = string.Empty;
            }
        }

        private TimeZoneInfo etZone;
        private SimpleFont sessionFont;         // font of the session labels
        private ISeries<double> ema;            // EMA filter (14 by default)
        private readonly SessionBox asia = new SessionBox(), london = new SessionBox(), ny = new SessionBox(), lc = new SessionBox();
        private readonly RangeSetup nySetup = new RangeSetup { Name = "NY", Tag = "ORB" };
        private readonly RangeSetup asiaSetup = new RangeSetup { Name = "ASIA", Tag = "ASIA" };
        private RangeSetup active;              // the module that opened the current trade

        // Session VWAP (from 18:00 New York)
        private double cumPV, cumVol, vwap = double.NaN;

        // Active trade
        private string runnerTag = string.Empty;
        private double tRef, tT1;
        private bool split, beDone;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC: session indicator + opening range breakout in the New York and Asia sessions, VWAP + EMA 14 filters, both directions, 15/20-point targets.";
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
                DrawSessions = true; SessionBoxOpacity = 30; SessionBoxWidth = 1; SessionTextSize = 9;

                UseNYModule = true; RangeStart = 820; RangeEnd = 850;
                MaxStopPoints = 12; Target1Points = 15; Target2Points = 20;

                UseAsiaModule = true; AsiaRangeStart = 2000; AsiaRangeEnd = 2030;
                AsiaMaxStopPoints = 12; AsiaTarget1Points = 15; AsiaTarget2Points = 20;

                UseVwapFilter = true; MinBreakPoints = 0.5; SkipMondayEvening = false;
                RiskUSD = 200; MaxQty = 10; SkipMonday = true;
                UseEmaFilter = true; EmaPeriod = 14;
                DrawRange = true; RangeBoxOpacity = 10; RangeBoxWidth = 1;

                AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Hash, "RangeHigh");
                AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Hash, "RangeLow");
                AddPlot(new Stroke(Brushes.Gray, 1), PlotStyle.Hash, "RangeMid");
                AddPlot(new Stroke(Brushes.Orange, 1), PlotStyle.Line, "SessionVWAP");
                AddPlot(new Stroke(Brushes.Gold, 1), PlotStyle.Line, "EMA");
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
                sessionFont = new SimpleFont("Arial", SessionTextSize);
                ema = EMA(EmaPeriod);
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
                    NinjaTrader.NinjaScript.DrawingTools.Rectangle box = Draw.Rectangle(this, name + s.StartBar, false,
                        CurrentBar - s.StartBar, s.H, 0, s.L, brush, brush, SessionBoxOpacity);
                    if (box != null && box.OutlineStroke != null)
                        box.OutlineStroke.Width = SessionBoxWidth;
                    Draw.Text(this, name + "Lbl" + s.StartBar, false, name + "  " + Clock(start) + "-" + Clock(end),
                        CurrentBar - s.StartBar, s.H + 8 * TickSize, 0, brush, sessionFont,
                        TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
                }
            }
            s.PrevIn = inSess;
        }

        // Builds a module's opening range while the bar is inside its range window
        private void UpdateRange(RangeSetup rs, int openHm, int start, int end, Brush brush)
        {
            if (!InWindow(openHm, start, end))
                return;
            if (double.IsNaN(rs.H))
            {
                rs.H = High[0];
                rs.L = Low[0];
                rs.StartBar = CurrentBar;
            }
            else
            {
                rs.H = Math.Max(rs.H, High[0]);
                rs.L = Math.Min(rs.L, Low[0]);
            }
            if (DrawRange)
            {
                NinjaTrader.NinjaScript.DrawingTools.Rectangle box = Draw.Rectangle(this, rs.Name + "OR" + rs.StartBar, false,
                    CurrentBar - rs.StartBar, rs.H, 0, rs.L, brush, brush, RangeBoxOpacity);
                if (box != null && box.OutlineStroke != null)
                    box.OutlineStroke.Width = RangeBoxWidth;
            }
        }

        // Places the two-leg bracket at market (entry at the next bar open)
        private string SubmitBracket(int dir, double price, double stop, int qty, string tag, double t1, double t2)
        {
            double tp1 = Instrument.MasterInstrument.RoundToTickSize(price + dir * t1);
            double tp2 = Instrument.MasterInstrument.RoundToTickSize(price + dir * t2);
            split = qty >= 2 && t2 > t1;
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
                EnterLong(q1, a);
                if (split)
                    EnterLong(q2, b);
            }
            else
            {
                EnterShort(q1, a);
                if (split)
                    EnterShort(q2, b);
            }
            runnerTag = split ? b : a;
            tRef = price;
            tT1 = t1;
            beDone = false;
            return split ? string.Format("{0} @ T1 {1}, {2} @ T2 {3}, stop {4}", q1, tp1, q2, tp2, stop)
                         : string.Format("{0} @ T1 {1}, stop {2}", qty, tp1, stop);
        }

        // The first 5-min close outside the module's range, on the right side of VWAP and the EMA
        private void TryBreakout(RangeSetup rs, bool allowed, bool monday, double maxStop, double t1, double t2, DateTime barCloseEt)
        {
            if (rs.Seen || !allowed || double.IsNaN(rs.H))
                return;
            bool up = Close[0] > rs.H + MinBreakPoints && (!UseVwapFilter || Close[0] > vwap)    // weak pokes are ignored:
                      && (!UseEmaFilter || Close[0] > ema[0]);                                     // keep watching for a decisive close
            bool dn = Close[0] < rs.L - MinBreakPoints && (!UseVwapFilter || Close[0] < vwap)    // on the right side of VWAP and the EMA
                      && (!UseEmaFilter || Close[0] < ema[0]);
            if (!up && !dn)
                return;

            rs.Seen = true;
            int dir = up ? 1 : -1;
            double mid = (rs.H + rs.L) / 2.0;
            double dist = Math.Abs(Close[0] - mid);
            int qty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
            string side = rs.Name + " " + (up ? "BUY" : "SELL");

            if (monday)
                rs.Note = side + " breakout skipped: Monday";
            else if (dist > maxStop)
                rs.Note = string.Format("{0} breakout skipped: stop {1:F1} pts > {2:F1}", side, dist, maxStop);
            else if (qty < 1)
                rs.Note = side + " breakout skipped: size rounds to 0 contracts";
            else if (Position.MarketPosition != MarketPosition.Flat)
                rs.Note = side + " breakout skipped: already in a position";
            else
            {
                double stop = Instrument.MasterInstrument.RoundToTickSize(mid);
                rs.Note = side + " " + qty + ": " + SubmitBracket(dir, Close[0], stop, qty, rs.Tag + (up ? "-L" : "-S"), t1, t2);
                active = rs;
                string msg = string.Format("MGC {0} | entry ~{1} | range {2}-{3} | VWAP {4:F1} | EMA {5:F1}", rs.Note, Close[0], rs.L, rs.H, vwap, ema[0]);
                if (State == State.Realtime)
                    Alert("MGCORB" + CurrentBar, Priority.High, msg, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
            }
            Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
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
            DateTime tradeDay = barOpenEt.AddHours(6).Date;                // CME trading day: 18:00 New York to 17:00
            bool monday = (SkipMonday && tradeDay.DayOfWeek == DayOfWeek.Monday)
                       || (SkipMondayEvening && barOpenEt.DayOfWeek == DayOfWeek.Monday);   // Monday evening Asia (calendar Monday in New York)

            // ---- New trading day (18:00 New York on an ETH template)
            if (Bars.IsFirstBarOfSession)
            {
                cumPV = 0;
                cumVol = 0;
                nySetup.Reset();
                asiaSetup.Reset();
            }

            // ---- Session indicator
            bool inAsia = InWindow(openHm, AsiaStart, AsiaEnd);
            bool inNY = InWindow(openHm, NYStart, NYEnd);
            TrackSession(asia, inAsia, "ASIA", AsiaStart, AsiaEnd, Brushes.RoyalBlue);
            TrackSession(london, InWindow(openHm, LondonStart, LondonEnd), "LONDON", LondonStart, LondonEnd, Brushes.DarkOrange);
            TrackSession(ny, inNY, "NEW YORK", NYStart, NYEnd, Brushes.SeaGreen);
            TrackSession(lc, InWindow(openHm, LCStart, LCEnd), "LC", LCStart, LCEnd, Brushes.MediumPurple);

            // ---- Session VWAP
            cumPV += (High[0] + Low[0] + Close[0]) / 3.0 * Volume[0];
            cumVol += Volume[0];
            vwap = cumVol > 0 ? cumPV / cumVol : Close[0];

            // ---- Opening ranges and breakouts (entries only inside the module's session, after its range)
            if (UseAsiaModule)
            {
                UpdateRange(asiaSetup, openHm, AsiaRangeStart, AsiaRangeEnd, Brushes.SlateBlue);
                bool asiaWindow = inAsia && !InWindow(openHm, AsiaRangeStart, AsiaRangeEnd);
                TryBreakout(asiaSetup, asiaWindow, monday, AsiaMaxStopPoints, AsiaTarget1Points, AsiaTarget2Points, barCloseEt);
            }
            if (UseNYModule)
            {
                UpdateRange(nySetup, openHm, RangeStart, RangeEnd, Brushes.DodgerBlue);
                bool nyWindow = inNY && !InWindow(openHm, RangeStart, RangeEnd);
                TryBreakout(nySetup, nyWindow, monday, MaxStopPoints, Target1Points, Target2Points, barCloseEt);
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

            // ---- Flat at the end of the session that opened the trade (order goes out at its last bar's close)
            if (Position.MarketPosition != MarketPosition.Flat && active != null)
            {
                bool isAsia = active == asiaSetup;
                bool inSess = isAsia ? inAsia : inNY;
                int sStart = isAsia ? AsiaStart : NYStart, sEnd = isAsia ? AsiaEnd : NYEnd;
                bool ending = inSess && !InWindow(closeHm, sStart, sEnd);
                if (ending || !inSess)
                {
                    if (Position.MarketPosition == MarketPosition.Long)
                        ExitLong("Time exit");
                    else
                        ExitShort("Time exit");
                }
            }

            // ---- Plots: the range of the module whose session is running
            RangeSetup shown = inNY ? nySetup : inAsia ? asiaSetup : null;
            if (shown != null && !double.IsNaN(shown.H))
            {
                RangeHigh[0] = shown.H;
                RangeLow[0] = shown.L;
                RangeMid[0] = (shown.H + shown.L) / 2.0;
            }
            SessionVWAP[0] = vwap;
            EmaLine[0] = ema[0];

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE (" + (active != null ? active.Name : "?") + ")"
                              : monday ? "MONDAY - NO TRADES"
                              : inAsia && UseAsiaModule ? (asiaSetup.Seen ? "ASIA DONE" : "ASIA: WATCHING")
                              : inNY && UseNYModule ? (nySetup.Seen ? "NEW YORK DONE" : "NEW YORK: WATCHING")
                              : "WAITING FOR A SESSION";
                string sessions = string.Format("Asia {0}-{1}  London {2}-{3}  New York {4}-{5}  LC {6}-{7}",
                    Clock(AsiaStart), Clock(AsiaEnd), Clock(LondonStart), Clock(LondonEnd), Clock(NYStart), Clock(NYEnd), Clock(LCStart), Clock(LCEnd));
                string panel = string.Format("MGC Opening Range Breakout: {0}\n{1}\nASIA range {2} - {3}  {4}\nNY range {5} - {6}  {7}\nVWAP {8:F1}   EMA{9} {10:F1}",
                    status, sessions, asiaSetup.L, asiaSetup.H, asiaSetup.Note, nySetup.L, nySetup.H, nySetup.Note, vwap, EmaPeriod, ema[0]);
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

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> EmaLine { get { return Values[4]; } }
        #endregion

        #region Properties
        // 1. Sessions (New York time, HHMM) - copy these from your session indicator
        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia start (HHMM ET)", Order = 1, GroupName = "1. Sessions (New York time)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia end (HHMM ET) - Asia trades flat here", Order = 2, GroupName = "1. Sessions (New York time)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London start (HHMM ET)", Order = 3, GroupName = "1. Sessions (New York time)")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London end (HHMM ET)", Order = 4, GroupName = "1. Sessions (New York time)")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York start (HHMM ET)", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int NYStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York end (HHMM ET) - New York trades flat here", Order = 6, GroupName = "1. Sessions (New York time)")]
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

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Session box opacity (%)", Order = 10, GroupName = "1. Sessions (New York time)")]
        public int SessionBoxOpacity { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Session box outline width", Order = 11, GroupName = "1. Sessions (New York time)")]
        public int SessionBoxWidth { get; set; }

        [NinjaScriptProperty]
        [Range(6, 30)]
        [Display(Name = "Session label text size", Order = 12, GroupName = "1. Sessions (New York time)")]
        public int SessionTextSize { get; set; }

        // 2. New York entry module
        [NinjaScriptProperty]
        [Display(Name = "Trade the New York module", Order = 1, GroupName = "2. New York entry module")]
        public bool UseNYModule { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY opening range start (HHMM ET)", Order = 2, GroupName = "2. New York entry module")]
        public int RangeStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY opening range end (HHMM ET)", Order = 3, GroupName = "2. New York entry module")]
        public int RangeEnd { get; set; }

        [NinjaScriptProperty][Range(1, double.MaxValue)]
        [Display(Name = "NY max stop (points), skip if wider", Order = 4, GroupName = "2. New York entry module")]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "NY target 1 (points) - half off", Order = 5, GroupName = "2. New York entry module")]
        public double Target1Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "NY target 2 (points) - runner", Order = 6, GroupName = "2. New York entry module")]
        public double Target2Points { get; set; }

        // 3. Asia entry module
        [NinjaScriptProperty]
        [Display(Name = "Trade the Asia module", Order = 1, GroupName = "3. Asia entry module")]
        public bool UseAsiaModule { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia opening range start (HHMM ET)", Order = 2, GroupName = "3. Asia entry module")]
        public int AsiaRangeStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia opening range end (HHMM ET)", Order = 3, GroupName = "3. Asia entry module")]
        public int AsiaRangeEnd { get; set; }

        [NinjaScriptProperty][Range(1, double.MaxValue)]
        [Display(Name = "Asia max stop (points), skip if wider", Order = 4, GroupName = "3. Asia entry module")]
        public double AsiaMaxStopPoints { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Asia target 1 (points) - half off", Order = 5, GroupName = "3. Asia entry module")]
        public double AsiaTarget1Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Asia target 2 (points) - runner", Order = 6, GroupName = "3. Asia entry module")]
        public double AsiaTarget2Points { get; set; }

        // 4. Common
        [NinjaScriptProperty]
        [Display(Name = "VWAP filter (buy above, sell below)", Order = 1, GroupName = "4. Risk and filters")]
        public bool UseVwapFilter { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Min breakout close beyond the range (points)", Order = 5, GroupName = "4. Risk and filters")]
        public double MinBreakPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Also skip Monday-evening Asia (Monday in New York)", Order = 6, GroupName = "4. Risk and filters")]
        public bool SkipMondayEvening { get; set; }

        [NinjaScriptProperty][Range(10, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 2, GroupName = "4. Risk and filters")]
        public double RiskUSD { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max contracts", Order = 3, GroupName = "4. Risk and filters")]
        public int MaxQty { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on Monday's trading day", Order = 4, GroupName = "4. Risk and filters")]
        public bool SkipMonday { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "EMA filter (buy above, sell below)", Order = 7, GroupName = "4. Risk and filters")]
        public bool UseEmaFilter { get; set; }

        [NinjaScriptProperty][Range(2, int.MaxValue)]
        [Display(Name = "EMA period", Order = 8, GroupName = "4. Risk and filters")]
        public int EmaPeriod { get; set; }

        // 5. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw opening range boxes", Order = 1, GroupName = "5. Visuals")]
        public bool DrawRange { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Opening range box opacity (%)", Order = 2, GroupName = "5. Visuals")]
        public int RangeBoxOpacity { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Opening range box outline width", Order = 3, GroupName = "5. Visuals")]
        public int RangeBoxWidth { get; set; }
        #endregion
    }
}
