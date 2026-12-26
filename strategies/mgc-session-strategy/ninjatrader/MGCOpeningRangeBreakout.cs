// =============================================================================
//  MGC OPENING RANGE BREAKOUT - NEW YORK + ASIA (v3.37)  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Built and tested on real MGC 02-26 1-minute data (2 - 22 Jan 2026).
//
//  SESSION INDICATOR (New York time, each start/end is a setting):
//    ASIA 20:00-00:00   LONDON 02:00-05:00   NEW YORK 07:00-10:00   LC 10:00-12:00
//    Each session is drawn as a box labelled with its name, start and end time
//    (fill opacity 30%, outline width 1, label text size 9; all are settings).
//    Opening-range boxes: fill opacity 10%, outline width 1 (also settings).
//    Opening-range high and low: solid lines, width 1, drawn once the range is set.
//    Status panel (top right): text size 8 in a 30%-opaque coloured box (no border) whose colour shows the
//    state (green long, red short, teal limit working, blue watching, brown Monday, grey idle).
//    Every trade: ENTRY (grey), SL (red dashed, orange once moved to breakeven) and
//    TP1 / TP2 (green) lines with their prices, from the breakout candle to the exit.
//
//  TIMEFRAME: 15-MINUTE candles (ranges, breakout closes, VWAP and all checks).
//
//  TWO ENTRY MODULES, the same rules in two sessions (each can be switched off):
//    NEW YORK: opening range 08:30 - 09:00 (US data at 08:30), entries until 10:00,
//              all positions closed at 11:30.
//    ASIA:     opening range 20:00 - 20:30 (Shanghai gold open), entries until 00:00,
//              flat at 00:00.
//  BUY : the first 15-min candle after the range that CLOSES AT LEAST 0.5 POINTS
//        ABOVE the range high, above the session VWAP, and in the TOP 40% of its
//        own high-low range (a strong close).
//  SELL: the first 15-min candle after the range that CLOSES AT LEAST 0.5 POINTS
//        BELOW the range low, below the session VWAP, and in the BOTTOM 40% of its
//        own high-low range.
//  TREND: buys only above the close of 5 trading days ago, sells only below it
//        (load at least 10 days of data so the filter is active from the start).
//  ENTRY: NEW YORK - a LIMIT at the broken range edge (buy at the range high, sell at
//         the range low), re-sent every bar; cancelled if not filled by 10:00.
//         ASIA - at MARKET at the breakout close.
//         Each module's entry type is a setting (limit or market).
//  A candle that fails any of these checks is ignored and the bot keeps watching.
//  Only the first qualifying breakout of each module counts each day. If its stop
//  (from the entry price) is wider than the max stop, that module does not trade that day.
//
//  STOP:    the opening-range midpoint.
//  TARGETS: 1 contract at +10 points, the other at +20 points; the
//           runner's stop moves to entry + 1 point once target 1 fills, so a runner that
//           comes back still closes with a small profit (New York and Asia).
//           (1 point = $1.00 of gold price = $10 per MGC contract.)
//  SIZE:    2 contracts every trade (1 at target 1, 1 at target 2), so every win is
//           the same size; the stop is at most 12 points, so the most a trade can lose
//           is $240. Set Fixed contracts to 0 to size from a dollar risk instead.
//  DAILY:   optional daily loss limit and daily profit target (prop-firm rules).
//  MONTHLY: points per contract (after costs) are tracked for the day and the month in the
//           status box; no new trades for the rest of the month once +100 points is reached
//           (setting), and an optional monthly points loss limit.
//  RULES:   at most 1 Asia + 1 New York trade per trading day, one position at a
//           time, no trades on Monday's trading day (Sunday 18:00 - Monday 17:00).
//  STATUS:  the status box (top right) shows what the bot is doing and why; see
//           SITUATIONS.md next to this file for every situation and message.
//
//  Install: copy to Documents\NinjaTrader 8\bin\Custom\Strategies\ and press F5
//  in the NinjaScript Editor (or New Strategy > paste > F5).
//  Chart:   MGC front month, 15 Minute, Trading hours = an ETH / 24-hour template,
//           Days to load 10 or more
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
        private SimpleFont panelFont;           // font of the status panel (top right)
        private readonly SessionBox asia = new SessionBox(), london = new SessionBox(), ny = new SessionBox(), lc = new SessionBox();
        private readonly RangeSetup nySetup = new RangeSetup { Name = "NY", Tag = "ORB" };
        private readonly RangeSetup asiaSetup = new RangeSetup { Name = "ASIA", Tag = "ASIA" };
        private RangeSetup active;              // the module that opened the current trade

        // Session VWAP (from 18:00 New York)
        private double cumPV, cumVol, vwap = double.NaN;

        // Closes of past trading days (for the trend filter)
        private readonly List<double> dayCloses = new List<double>();

        // Realized profit at the start of the trading day (daily profit target / loss limit)
        private double dayStartProfit;

        // Realized profit at the start of the month (monthly points target / loss limit)
        private double monthStartProfit;
        private int monthKey = -1;

        // Active trade
        private string runnerTag = string.Empty;
        private bool split, beDone;
        private int beTrades;                   // closed trades when the bracket was set (target 1 fill = one more)

        // Entry orders of the current bracket
        private int eDir, eQ1, eQ2;
        private double ePrice;
        private string eA = string.Empty, eB = string.Empty;

        // Limit order waiting for the retest of the range high / low after the breakout
        private RangeSetup pendSetup;           // module whose limit order is working (null = none)
        private string pendSide = string.Empty;
        private int pendTrades;                 // closed trades when it was placed (detects fill + exit in one bar)

        // Entry / stop / target lines of the current trade
        private string lnTag = string.Empty;
        private int lnStart = -1, lnBeBar = -1;
        private double lnEntry, lnStop, lnT1, lnT2, lnBePrice;
        private bool lnLive, lnPending, lnCancelled;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC: session indicator + opening range breakout in the New York and Asia sessions, VWAP filter, limit entry in New York, market entry in Asia, both directions, 10/20-point targets.";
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

                UseNYModule = true; RangeStart = 830; RangeEnd = 900;
                MaxStopPoints = 12; Target1Points = 10; Target2Points = 20; NYLimitEntry = true; NYLimitCancel = 1000; NYFlatTime = 1130;

                UseAsiaModule = true; AsiaRangeStart = 2000; AsiaRangeEnd = 2030;
                AsiaMaxStopPoints = 12; AsiaTarget1Points = 10; AsiaTarget2Points = 20; AsiaLimitEntry = false; AsiaLimitCancel = 2330; AsiaFlatTime = 0;

                UseVwapFilter = true; MinBreakPoints = 0.5; SkipMondayEvening = false;
                RiskUSD = 200; MaxQty = 10; SkipMonday = true; StrongClosePct = 60; TrendDays = 5;
                FixedQty = 2; DailyLossLimit = 0; DailyProfitTarget = 0; BreakevenPlusPoints = 1;
                MonthlyPointsTarget = 100; MonthlyPointsLoss = 0;
                DrawRange = true; RangeBoxOpacity = 10; RangeBoxWidth = 1;
                DrawTradeLevels = true; TradeLineWidth = 1; PanelTextSize = 8; PanelBoxOpacity = 30;

                AddPlot(new Stroke(Brushes.DodgerBlue, DashStyleHelper.Solid, 1), PlotStyle.Line, "RangeHigh");
                AddPlot(new Stroke(Brushes.DodgerBlue, DashStyleHelper.Solid, 1), PlotStyle.Line, "RangeLow");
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
                sessionFont = new SimpleFont("Arial", SessionTextSize);
                panelFont = new SimpleFont("Arial", PanelTextSize);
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

        // Sets the stop and both targets of the two-leg bracket (the entry orders are sent by SendEntries)
        private string SetBracket(int dir, double price, double stop, int qty, string tag, double t1, double t2)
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
            eDir = dir;
            eQ1 = q1;
            eQ2 = q2;
            eA = a;
            eB = b;
            ePrice = price;
            runnerTag = split ? b : a;
            beTrades = SystemPerformance.AllTrades.Count;
            lnTag = "TRD" + CurrentBar;
            lnStart = CurrentBar;
            lnBeBar = -1;
            lnEntry = price;
            lnStop = stop;
            lnT1 = tp1;
            lnT2 = split ? tp2 : double.NaN;
            lnLive = true;
            lnPending = false;
            lnCancelled = false;
            beDone = false;
            return split ? string.Format("{0} @ T1 {1}, {2} @ T2 {3}, stop {4}", q1, tp1, q2, tp2, stop)
                         : string.Format("{0} @ T1 {1}, stop {2}", qty, tp1, stop);
        }

        // Sends the entry orders: a limit at the range high / low (re-sent every bar until it
        // fills or is cancelled), or at market (fills at the next bar open)
        private void SendEntries(bool limit)
        {
            if (eDir == 1)
            {
                if (limit) EnterLongLimit(eQ1, ePrice, eA); else EnterLong(eQ1, eA);
                if (split)
                {
                    if (limit) EnterLongLimit(eQ2, ePrice, eB); else EnterLong(eQ2, eB);
                }
            }
            else
            {
                if (limit) EnterShortLimit(eQ1, ePrice, eA); else EnterShort(eQ1, eA);
                if (split)
                {
                    if (limit) EnterShortLimit(eQ2, ePrice, eB); else EnterShort(eQ2, eB);
                }
            }
        }

        // Dollars -> points per contract (1 MGC point = $10 per contract), after commission and slippage
        private double Points(double dollars)
        {
            return dollars / (Instrument.MasterInstrument.PointValue * (FixedQty > 0 ? FixedQty : 1));
        }

        private double MonthPoints()
        {
            return Points(SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit - monthStartProfit);
        }

        private bool MonthStopped()
        {
            double mp = MonthPoints();
            return (MonthlyPointsTarget > 0 && mp >= MonthlyPointsTarget) || (MonthlyPointsLoss > 0 && mp <= -MonthlyPointsLoss);
        }

        // A module's opening range for the status panel ("not set yet" before it forms)
        private static string RangeText(RangeSetup rs)
        {
            return double.IsNaN(rs.H) ? "not set yet" : rs.L + " - " + rs.H;
        }

        // One price level of the trade: a horizontal line with its label at the right end
        private void Level(string tag, string label, double y, int startAgo, int endAgo, Brush brush, DashStyleHelper dash)
        {
            Draw.Line(this, tag, false, startAgo, y, endAgo, y, brush, dash, TradeLineWidth);
            Draw.Text(this, tag + "Lbl", false, label + " " + Instrument.MasterInstrument.FormatPrice(y), endAgo, y, 7,
                brush, sessionFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        // ENTRY, SL, TP1 / TP2 (and the breakeven stop) of the current trade, from the breakout candle
        private void DrawTradeLines()
        {
            int ago = CurrentBar - lnStart;
            int beAgo = lnBeBar >= 0 ? CurrentBar - lnBeBar : 0;       // SL and TP1 end where the stop moved to breakeven
            string side = eDir == 1 ? "BUY" : "SELL";
            string entry = lnCancelled ? side + " LIMIT (cancelled)" : lnPending ? side + " LIMIT" : side;
            Level(lnTag + "E", entry, lnEntry, ago, 0, Brushes.Gray, DashStyleHelper.Solid);
            Level(lnTag + "SL", "SL", lnStop, ago, beAgo, Brushes.Red, DashStyleHelper.Dash);
            Level(lnTag + "TP1", double.IsNaN(lnT2) ? "TP" : "TP1", lnT1, ago, beAgo, Brushes.LimeGreen, DashStyleHelper.Solid);
            if (!double.IsNaN(lnT2))
                Level(lnTag + "TP2", "TP2", lnT2, ago, 0, Brushes.LimeGreen, DashStyleHelper.Solid);
            if (lnBeBar >= 0)
                Level(lnTag + "BE", "SL BE", lnBePrice, beAgo, 0, Brushes.Orange, DashStyleHelper.Dash);
        }

        // The first candle close outside the module's range, on the right side of VWAP
        private void TryBreakout(RangeSetup rs, bool allowed, bool monday, double maxStop, double t1, double t2, bool limit, DateTime barCloseEt)
        {
            if (rs.Seen || !allowed || double.IsNaN(rs.H))
                return;
            double span = High[0] - Low[0];
            double closeLoc = span > 0 ? (Close[0] - Low[0]) / span : 0.5;   // 1 = closed at the high, 0 = at the low
            bool trendKnown = TrendDays > 0 && dayCloses.Count >= TrendDays;
            double trendRef = trendKnown ? dayCloses[dayCloses.Count - TrendDays] : double.NaN;   // close N trading days ago
            bool up = Close[0] > rs.H + MinBreakPoints && (!UseVwapFilter || Close[0] > vwap)        // weak pokes are ignored:
                      && closeLoc >= StrongClosePct / 100.0                                           // keep watching for a decisive,
                      && (!trendKnown || Close[0] > trendRef);                                        // strong close with the trend
            bool dn = Close[0] < rs.L - MinBreakPoints && (!UseVwapFilter || Close[0] < vwap)
                      && 1 - closeLoc >= StrongClosePct / 100.0
                      && (!trendKnown || Close[0] < trendRef);
            if (!up && !dn)
                return;

            rs.Seen = true;
            int dir = up ? 1 : -1;
            double mid = (rs.H + rs.L) / 2.0;
            double entry = limit ? (up ? rs.H : rs.L) : Close[0];     // limit: back at the broken range edge
            double dist = Math.Abs(entry - mid);
            int qty = FixedQty > 0 ? FixedQty                                   // same size every trade, or
                    : Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));   // from the $ risk
            double dayProfit = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit - dayStartProfit;
            string side = rs.Name + " " + (up ? "BUY" : "SELL");

            if (monday)
                rs.Note = side + " breakout skipped: Monday";
            else if (DailyLossLimit > 0 && dayProfit <= -DailyLossLimit)
                rs.Note = string.Format("{0} breakout skipped: daily loss limit (day {1:F0})", side, dayProfit);
            else if (DailyProfitTarget > 0 && dayProfit >= DailyProfitTarget)
                rs.Note = string.Format("{0} breakout skipped: daily profit target reached (day +{1:F0})", side, dayProfit);
            else if (MonthlyPointsTarget > 0 && MonthPoints() >= MonthlyPointsTarget)
                rs.Note = string.Format("{0} breakout skipped: monthly target reached (+{1:F1} pts)", side, MonthPoints());
            else if (MonthlyPointsLoss > 0 && MonthPoints() <= -MonthlyPointsLoss)
                rs.Note = string.Format("{0} breakout skipped: monthly loss limit ({1:F1} pts)", side, MonthPoints());
            else if (dist > maxStop)
                rs.Note = string.Format("{0} breakout skipped: stop {1:F1} pts > {2:F1}", side, dist, maxStop);
            else if (qty < 1)
                rs.Note = side + " breakout skipped: size rounds to 0 contracts";
            else if (Position.MarketPosition != MarketPosition.Flat)
                rs.Note = side + " breakout skipped: already in a position";
            else if (pendSetup != null)
                rs.Note = side + " breakout skipped: a limit order is already working";
            else
            {
                double stop = Instrument.MasterInstrument.RoundToTickSize(mid);
                string bracket = SetBracket(dir, entry, stop, qty, rs.Tag + (up ? "-L" : "-S"), t1, t2);
                active = rs;
                if (limit)
                {
                    pendSetup = rs;
                    pendSide = side;
                    lnPending = true;
                    pendTrades = SystemPerformance.AllTrades.Count;
                    rs.Note = side + " LIMIT @ " + entry + " " + qty + ": " + bracket;
                    SendEntries(true);
                }
                else
                {
                    rs.Note = side + " " + qty + ": " + bracket;
                    SendEntries(false);
                }
                string msg = string.Format("MGC {0} | entry {1} | range {2}-{3} | VWAP {4:F1}", rs.Note, limit ? entry.ToString() : "~" + Close[0], rs.L, rs.H, vwap);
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
                if (CurrentBar > 0)
                    dayCloses.Add(Close[1]);                      // the trading day that just ended
                dayStartProfit = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
                int mk = tradeDay.Year * 12 + tradeDay.Month;      // a new month starts with its first trading day
                if (mk != monthKey)
                {
                    monthKey = mk;
                    monthStartProfit = dayStartProfit;
                }
                cumPV = 0;
                cumVol = 0;
                nySetup.Reset();
                asiaSetup.Reset();
                pendSetup = null;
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

            // ---- Working limit order: filled, cancelled, or re-sent for the next bar
            if (pendSetup != null)
            {
                bool pendAsia = pendSetup == asiaSetup;
                int sStart = pendAsia ? AsiaStart : NYStart, sEnd = pendAsia ? AsiaLimitCancel : NYLimitCancel;
                string cancel = null;
                if (Position.MarketPosition != MarketPosition.Flat || SystemPerformance.AllTrades.Count > pendTrades)
                {
                    pendSetup.Note = pendSide + " limit filled @ " + ePrice;
                    lnPending = false;
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + pendSetup.Note);
                    pendSetup = null;
                }
                else if (!InWindow(closeHm, sStart, sEnd))
                    cancel = "not filled by " + Clock(sEnd);
                else
                    SendEntries(true);
                if (cancel != null)
                {
                    pendSetup.Note = pendSide + " limit @ " + ePrice + " cancelled: " + cancel;   // not re-sent: NinjaTrader cancels it
                    lnCancelled = true;
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + pendSetup.Note);
                    pendSetup = null;
                }
            }

            // ---- Opening ranges and breakouts (entries only inside the module's session, after its range)
            if (UseAsiaModule)
            {
                UpdateRange(asiaSetup, openHm, AsiaRangeStart, AsiaRangeEnd, Brushes.SlateBlue);
                bool asiaWindow = inAsia && !InWindow(openHm, AsiaRangeStart, AsiaRangeEnd)
                               && (!AsiaLimitEntry || InWindow(closeHm, AsiaStart, AsiaLimitCancel))    // no new limit after the cancel time
                               && InWindow(closeHm, AsiaStart, AsiaFlatTime);                           // nor an entry that would close at once
                TryBreakout(asiaSetup, asiaWindow, monday, AsiaMaxStopPoints, AsiaTarget1Points, AsiaTarget2Points, AsiaLimitEntry, barCloseEt);
            }
            if (UseNYModule)
            {
                UpdateRange(nySetup, openHm, RangeStart, RangeEnd, Brushes.DodgerBlue);
                bool nyWindow = inNY && !InWindow(openHm, RangeStart, RangeEnd)
                             && (!NYLimitEntry || InWindow(closeHm, NYStart, NYLimitCancel))
                             && InWindow(closeHm, NYStart, NYFlatTime);
                TryBreakout(nySetup, nyWindow, monday, MaxStopPoints, Target1Points, Target2Points, NYLimitEntry, barCloseEt);
            }

            // ---- Runner to breakeven once target 1 is reached
            //      (target 1 has filled: a trade closed while the runner is still open. Checking the fill,
            //      not the bar's high/low, ignores prices from before a limit entry filled)
            //      Breakeven + N points locks in a small profit, so a runner that comes back is a win
            if (split && !beDone && Position.MarketPosition != MarketPosition.Flat && SystemPerformance.AllTrades.Count > beTrades)
            {
                bool lng = Position.MarketPosition == MarketPosition.Long;
                double avg = Position.AveragePrice;
                double bePx = Instrument.MasterInstrument.RoundToTickSize(avg + (lng ? 1 : -1) * BreakevenPlusPoints);
                if (lng ? Close[0] <= bePx + TickSize : Close[0] >= bePx - TickSize)
                    bePx = avg;                                          // price already at the lock-in level: plain breakeven
                if (lng ? Close[0] <= avg : Close[0] >= avg)
                {
                    if (lng) ExitLong("BE exit", runnerTag); else ExitShort("BE exit", runnerTag);   // back through the entry: close it
                }
                else
                    SetStopLoss(runnerTag, CalculationMode.Price, bePx, false);
                beDone = true;
                lnBeBar = CurrentBar;
                lnBePrice = bePx;
            }

            // ---- Close all positions at the module's close-out time (New York 11:30, Asia 00:00);
            //      the order goes out at the close of the bar that ends at that time
            if (Position.MarketPosition != MarketPosition.Flat && active != null)
            {
                bool isAsia = active == asiaSetup;
                int sStart = isAsia ? AsiaStart : NYStart, sEnd = isAsia ? AsiaFlatTime : NYFlatTime;
                bool inHold = InWindow(openHm, sStart, sEnd);
                bool ending = inHold && !InWindow(closeHm, sStart, sEnd);
                if (ending || !inHold)
                {
                    if (Position.MarketPosition == MarketPosition.Long)
                        ExitLong("Time exit");
                    else
                        ExitShort("Time exit");
                }
            }

            // ---- Entry, SL and TP lines: extended every bar until the trade is closed or the limit cancelled
            if (lnLive)
            {
                if (Position.MarketPosition != MarketPosition.Flat)
                {
                    lnPending = false;
                    lnEntry = Position.AveragePrice;                 // the actual fill
                }
                bool done = CurrentBar > lnStart && Position.MarketPosition == MarketPosition.Flat && pendSetup == null;
                if (DrawTradeLevels)
                    DrawTradeLines();
                if (done)
                    lnLive = false;
            }

            // ---- Plots: the finished range of the module whose session is running
            //      (only after the range window, so the solid lines stay flat)
            RangeSetup shown = inNY && !InWindow(openHm, RangeStart, RangeEnd) ? nySetup
                             : inAsia && !InWindow(openHm, AsiaRangeStart, AsiaRangeEnd) ? asiaSetup : null;
            if (shown != null && !double.IsNaN(shown.H))
            {
                RangeHigh[0] = shown.H;
                RangeLow[0] = shown.L;
                RangeMid[0] = (shown.H + shown.L) / 2.0;
            }
            SessionVWAP[0] = vwap;

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE (" + (active != null ? active.Name : "?") + ")"
                              : pendSetup != null ? pendSetup.Name + " LIMIT ORDER WORKING"
                              : monday ? "MONDAY - NO TRADES"
                              : MonthStopped() ? (MonthPoints() > 0 ? "MONTHLY TARGET REACHED - NO TRADES" : "MONTHLY LOSS LIMIT - NO TRADES")
                              : inAsia && UseAsiaModule ? (asiaSetup.Seen ? "ASIA DONE" : "ASIA: WATCHING")
                              : inNY && UseNYModule ? (nySetup.Seen ? "NEW YORK DONE" : "NEW YORK: WATCHING")
                              : "WAITING FOR A SESSION";
                string sessions = string.Format("Asia {0}-{1}  London {2}-{3}  New York {4}-{5}  LC {6}-{7}",
                    Clock(AsiaStart), Clock(AsiaEnd), Clock(LondonStart), Clock(LondonEnd), Clock(NYStart), Clock(NYEnd), Clock(LCStart), Clock(LCEnd));
                string tf = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value == 15 ? string.Empty
                          : "\nWARNING: the settings are made for a 15-minute chart";
                string trend = TrendDays <= 0 ? "off"
                             : dayCloses.Count < TrendDays ? "not enough history (load more days)"
                             : (Close[0] > dayCloses[dayCloses.Count - TrendDays] ? "UP - buys only" : "DOWN - sells only")
                               + " (" + TrendDays + "-day close " + dayCloses[dayCloses.Count - TrendDays] + ")";
                double cum = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
                string points = string.Format("Points per contract: today {0:+0.0;-0.0;0.0}   month {1:+0.0;-0.0;0.0}{2}",
                    Points(cum - dayStartProfit), Points(cum - monthStartProfit),
                    MonthlyPointsTarget > 0 ? string.Format(" / target {0:0}", MonthlyPointsTarget) : string.Empty);
                string panel = string.Format("MGC Opening Range Breakout: {0}\n{1}\nASIA range {2}  {3}\nNY range {4}  {5}\nVWAP {6:F1}   Trend: {7}\n{8}",
                    status, sessions, RangeText(asiaSetup), asiaSetup.Note, RangeText(nySetup), nySetup.Note, vwap, trend, points) + tf;
                // Status panel (the note) in a coloured box (30% tint by default, white text from 60%); the colour shows what the bot is doing:
                //   green = in a long, red = in a short, teal = limit order working, blue = watching for a breakout,
                //   brown = no trades (Monday, monthly target or loss limit), slate grey = waiting / done for the session
                bool watching = (inAsia && UseAsiaModule && !asiaSetup.Seen) || (inNY && UseNYModule && !nySetup.Seen);
                Brush panelFill = Position.MarketPosition == MarketPosition.Long ? Brushes.DarkGreen
                                : Position.MarketPosition == MarketPosition.Short ? Brushes.Firebrick
                                : pendSetup != null ? Brushes.Teal
                                : monday || MonthStopped() ? Brushes.Sienna
                                : watching ? Brushes.RoyalBlue
                                : Brushes.DarkSlateGray;
                bool boxed = PanelBoxOpacity > 0;
                Brush chartText = ChartControl != null ? ChartControl.Properties.ChartText : Brushes.Gray;
                Brush panelText = PanelBoxOpacity >= 60 ? Brushes.White : chartText;   // see-through box: the chart's text colour
                Draw.TextFixed(this, "MGCORBStatus", panel, TextPosition.TopRight, panelText, panelFont,
                    Brushes.Transparent, boxed ? panelFill : Brushes.Transparent, PanelBoxOpacity);   // no border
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
        [Display(Name = "Asia end (HHMM ET) - no new Asia entries after", Order = 2, GroupName = "1. Sessions (New York time)")]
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
        [Display(Name = "New York end (HHMM ET) - no new New York entries after", Order = 6, GroupName = "1. Sessions (New York time)")]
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
        [Display(Name = "NY target 1 (points) - first contract", Order = 5, GroupName = "2. New York entry module")]
        public double Target1Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "NY target 2 (points) - second contract (runner)", Order = 6, GroupName = "2. New York entry module")]
        public double Target2Points { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "NY limit entry at the range high/low after the breakout (off = market)", Order = 7, GroupName = "2. New York entry module")]
        public bool NYLimitEntry { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY cancel an unfilled limit at (HHMM ET)", Order = 8, GroupName = "2. New York entry module")]
        public int NYLimitCancel { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY close all positions at (HHMM ET)", Order = 9, GroupName = "2. New York entry module")]
        public int NYFlatTime { get; set; }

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
        [Display(Name = "Asia target 1 (points) - first contract", Order = 5, GroupName = "3. Asia entry module")]
        public double AsiaTarget1Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Asia target 2 (points) - second contract (runner)", Order = 6, GroupName = "3. Asia entry module")]
        public double AsiaTarget2Points { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Asia limit entry at the range high/low after the breakout (off = market)", Order = 7, GroupName = "3. Asia entry module")]
        public bool AsiaLimitEntry { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia cancel an unfilled limit at (HHMM ET)", Order = 8, GroupName = "3. Asia entry module")]
        public int AsiaLimitCancel { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia close all positions at (HHMM ET)", Order = 9, GroupName = "3. Asia entry module")]
        public int AsiaFlatTime { get; set; }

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

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "Strong close: breakout candle closes in its top/bottom (%) of range, 0 = off", Order = 7, GroupName = "4. Risk and filters")]
        public int StrongClosePct { get; set; }

        [NinjaScriptProperty][Range(0, 60)]
        [Display(Name = "Trend filter: buy above / sell below the close N trading days ago (0 = off)", Order = 8, GroupName = "4. Risk and filters")]
        public int TrendDays { get; set; }

        [NinjaScriptProperty][Range(0, 50)]
        [Display(Name = "Fixed contracts per trade (0 = size from the $ risk)", Order = 9, GroupName = "4. Risk and filters")]
        public int FixedQty { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Daily loss limit $ - no new trades that day (0 = off)", Order = 10, GroupName = "4. Risk and filters")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Daily profit target $ - no new trades that day (0 = off)", Order = 11, GroupName = "4. Risk and filters")]
        public double DailyProfitTarget { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Runner stop after target 1: breakeven + points", Order = 12, GroupName = "4. Risk and filters")]
        public double BreakevenPlusPoints { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Monthly points target - no new trades that month once reached (0 = off)", Order = 13, GroupName = "4. Risk and filters")]
        public double MonthlyPointsTarget { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Monthly points loss limit - no new trades that month (0 = off)", Order = 14, GroupName = "4. Risk and filters")]
        public double MonthlyPointsLoss { get; set; }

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

        [NinjaScriptProperty]
        [Display(Name = "Draw entry, SL and TP lines of each trade", Order = 4, GroupName = "5. Visuals")]
        public bool DrawTradeLevels { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Entry / SL / TP line width", Order = 5, GroupName = "5. Visuals")]
        public int TradeLineWidth { get; set; }

        [NinjaScriptProperty]
        [Range(6, 30)]
        [Display(Name = "Status panel text size", Order = 6, GroupName = "5. Visuals")]
        public int PanelTextSize { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Status panel box opacity (%) (0 = no box)", Order = 7, GroupName = "5. Visuals")]
        public int PanelBoxOpacity { get; set; }
        #endregion
    }
}
