// =============================================================================
//  MGC OPENING RANGE BREAKOUT - NEW YORK + ASIA BREAKOUT OR SWEEP/MSS/FVG (v3.9)  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Built and tested on real MGC 02-26 1-minute data (2 - 22 Jan 2026).
//
//  SESSION INDICATOR (New York time, each start/end is a setting):
//    ASIA 20:00-00:00   LONDON 02:00-05:00   NEW YORK 07:00-10:00   LC 10:00-12:00
//    Each session is drawn as a box labelled with its name, start and end time.
//
//  TWO ENTRY MODULES (each can be switched off):
//    NEW YORK: opening range 08:20 - 08:50 (COMEX gold open), breakout entries
//              until 10:00, flat at 10:00 (rules below).
//    ASIA:     opening range 20:00 - 20:30 (Shanghai gold open), entries until 00:00,
//              flat at 00:00. Default "Asia entry = Both": the BREAKOUT (New York rules)
//              and the ICT SWEEP -> MSS -> FVG run side by side, and WHICHEVER FORMS FIRST
//              takes the night's one Asia trade. A breakout enters at its close; an MSS
//              first means the bot works the FVG limit (breakout ignored meanwhile). If a
//              setup ends without a trade (no FVG, limit cancelled, stop too wide), the
//              other one can still trade later that night.
//              The ICT SWEEP -> MSS -> FVG entry:
//      After the sweep and MSS below, the bot finds the Fair Value Gap left by the
//      MSS move (bearish FVG for a sell: candle-1 low above candle-3 high; bullish for
//      a buy; at least 0.5 points; formed after the sweep extreme, by the MSS candle or
//      up to 2 candles later) and places a LIMIT order at the FVG midpoint. Stop 1 tick
//      beyond the sweep extreme (skip if > 12 points). The order is cancelled if a
//      candle closes through the far side of the FVG, after 12 candles, or at 00:00.
//      (Setting "Asia entry = SweepMSS" enters at the MSS candle close instead.)
//    The sweep + MSS:
//      SELL: price sweeps ABOVE the Asia range high (by 0.5+ points), then a strong
//            5-min candle (body >= 40%) closes BELOW the last 5-min swing low that
//            formed before the sweep high (market structure shift) and back inside
//            the range  ->  sell at the close. Stop 1 tick above the sweep high.
//      BUY : price sweeps BELOW the Asia range low, then a strong candle closes ABOVE
//            the last swing high before the sweep low  ->  buy. Stop 1 tick below.
//      Swing = a 5-min low (high) with 2 higher lows (lower highs) on each side.
//      The MSS must come within 12 candles of the sweep. No VWAP filter here.
//      (Setting "Asia entry = Breakout" uses the New York breakout rules instead.)
//  BUY : the first 5-min candle after the range that CLOSES AT LEAST 0.5 POINTS
//        ABOVE the range high AND above the session VWAP  ->  buy at the close.
//  SELL: the first 5-min candle after the range that CLOSES AT LEAST 0.5 POINTS
//        BELOW the range low AND below the session VWAP   ->  sell at the close.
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

public enum MGCAsiaEntry
{
    Both,
    SweepMssFvg,
    SweepMSS,
    Breakout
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

        // One opening-range entry module (New York or Asia)
        private class RangeSetup
        {
            public string Name, Tag;
            public double H = double.NaN, L = double.NaN;
            public int StartBar = -1;
            public bool Seen;                   // the module's first qualifying breakout has happened today
            public bool MssSeen;                // Asia: the sweep + MSS signal has happened today
            public bool Traded;                 // an order from this module has been placed / filled today
            public string Note = string.Empty;
            public void Reset()
            {
                H = L = double.NaN;
                StartBar = -1;
                Seen = false;
                MssSeen = false;
                Traded = false;
                Note = string.Empty;
            }
        }

        // A sweep of the Asia range, waiting for a 5-min market structure shift (MSS) the other way
        private class SweepState
        {
            public bool Armed, Done;
            public double Level = double.NaN, Ext = double.NaN, Mss = double.NaN;
            public int Bar = -1, ExtBar = -1, MssBar = -1;
            public void Reset()
            {
                Armed = Done = false;
                Level = Ext = Mss = double.NaN;
                Bar = ExtBar = MssBar = -1;
            }
        }

        private TimeZoneInfo etZone;
        private readonly SweepState asiaHiSweep = new SweepState(), asiaLoSweep = new SweepState();
        private double swingLow = double.NaN, swingHigh = double.NaN;
        private int swingLowBar = -1, swingHighBar = -1;

        // Fair Value Gaps (most recent bullish / bearish; c1Bar = bar index of candle 1)
        private double bullTop = double.NaN, bullBot = double.NaN, bearTop = double.NaN, bearBot = double.NaN;
        private int bullC1Bar = -1, bearC1Bar = -1;

        // Asia sweep -> MSS -> FVG entry state: 0 idle, 1 looking for the FVG, 2 limit order working, 3 done
        private int fvgState, fvgDir, fvgExtBar, fvgMssBar, fvgBar, fvgQty, fvgTradesAtStart;
        private double fvgStop, fvgTop, fvgBot, fvgEntry;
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
                Description = "MGC: session indicator + opening range breakout in the New York and Asia sessions, VWAP filter, both directions, 15/20-point targets.";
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

                UseNYModule = true; RangeStart = 820; RangeEnd = 850;
                MaxStopPoints = 12; Target1Points = 15; Target2Points = 20;

                UseAsiaModule = true; AsiaRangeStart = 2000; AsiaRangeEnd = 2030;
                AsiaMaxStopPoints = 12; AsiaTarget1Points = 15; AsiaTarget2Points = 20;
                AsiaEntry = MGCAsiaEntry.Both; AsiaSweepMin = 0.5; SwingStrength = 2; MssMaxBars = 12; MssMinBodyPct = 40;
                FvgMinPoints = 0.5; FvgEntryPct = 50; FvgWaitBars = 2; FvgMaxBars = 12;

                UseVwapFilter = true; MinBreakPoints = 0.5; SkipMondayEvening = false;
                RiskUSD = 200; MaxQty = 10; SkipMonday = true;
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
                Draw.Rectangle(this, rs.Name + "OR" + rs.StartBar, false, CurrentBar - rs.StartBar, rs.H, 0, rs.L, brush, brush, 10);
        }

        // One bar of a sweep + MSS state machine for the Asia range.
        // dir = -1: sweep ABOVE lvl, then MSS down (close below the swing low that led into the sweep) -> sell.
        // dir = +1: sweep BELOW lvl, then MSS up (close above the swing high that led into the sweep) -> buy.
        private bool StepSweep(SweepState st, int dir, double lvl, bool strongBody, out double stopPx)
        {
            stopPx = double.NaN;
            if (st.Done)
                return false;
            if (!st.Armed)
            {
                if (double.IsNaN(lvl) || (dir == -1 ? High[0] < lvl + AsiaSweepMin : Low[0] > lvl - AsiaSweepMin))
                    return false;
                st.Armed = true;
                st.Level = lvl;
                st.Bar = CurrentBar;
                st.Ext = dir == -1 ? High[0] : Low[0];
                st.ExtBar = CurrentBar;
                st.Mss = dir == -1 ? swingLow : swingHigh;
                st.MssBar = dir == -1 ? swingLowBar : swingHighBar;
            }
            else if (dir == -1 ? High[0] > st.Ext : Low[0] < st.Ext)
            {
                st.Ext = dir == -1 ? High[0] : Low[0];       // new extreme: MSS level = latest swing before it
                st.ExtBar = CurrentBar;
                int sb = dir == -1 ? swingLowBar : swingHighBar;
                if (sb > st.MssBar)
                {
                    st.Mss = dir == -1 ? swingLow : swingHigh;
                    st.MssBar = sb;
                }
            }
            bool mss = !double.IsNaN(st.Mss) && strongBody
                    && (dir == -1 ? Close[0] < st.Mss && Close[0] < st.Level : Close[0] > st.Mss && Close[0] > st.Level);
            if (mss)
            {
                st.Done = true;
                stopPx = dir == -1 ? st.Ext + TickSize : st.Ext - TickSize;
                Brush br = dir == -1 ? Brushes.Firebrick : Brushes.ForestGreen;
                Draw.Line(this, "MSS" + CurrentBar, false, CurrentBar - st.MssBar, st.Mss, 0, st.Mss, br, DashStyleHelper.Dash, 2);
                Draw.Text(this, "MSSt" + CurrentBar, "MSS", 0, dir == -1 ? st.Mss - 6 * TickSize : st.Mss + 6 * TickSize, br);
                return true;
            }
            if (CurrentBar - st.Bar >= MssMaxBars)
                st.Done = true;                             // no MSS in time
            return false;
        }

        // A newly confirmed swing that sits before the sweep extreme becomes the MSS level
        private static void OfferSwing(SweepState st, double level, int bar)
        {
            if (st.Armed && !st.Done && bar < st.ExtBar && bar > st.MssBar)
            {
                st.Mss = level;
                st.MssBar = bar;
            }
        }

        // Asia sweep + MSS entry
        private void TryAsiaMss(bool allowed, bool monday, DateTime barCloseEt)
        {
            RangeSetup rs = asiaSetup;
            if (rs.MssSeen || rs.Traded || !allowed || double.IsNaN(rs.H))
                return;
            double range = High[0] - Low[0];
            bool bullBody = Close[0] > Open[0] && range > 0 && (Close[0] - Open[0]) >= range * MssMinBodyPct / 100.0;
            bool bearBody = Close[0] < Open[0] && range > 0 && (Open[0] - Close[0]) >= range * MssMinBodyPct / 100.0;
            double stopS, stopL;
            bool sell = StepSweep(asiaHiSweep, -1, rs.H, bearBody, out stopS);
            bool buy = StepSweep(asiaLoSweep, 1, rs.L, bullBody, out stopL);
            if (sell == buy)
                return;                                     // nothing, or both at once (stand aside)

            rs.MssSeen = true;
            int dir = buy ? 1 : -1;
            double stop = Instrument.MasterInstrument.RoundToTickSize(buy ? stopL : stopS);
            double dist = Math.Abs(Close[0] - stop);
            int qty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
            string side = "ASIA MSS " + (buy ? "BUY" : "SELL");

            if (monday)
                rs.Note = side + " skipped: Monday";
            else if (AsiaEntry == MGCAsiaEntry.SweepMssFvg || AsiaEntry == MGCAsiaEntry.Both)
            {
                SweepState st = buy ? asiaLoSweep : asiaHiSweep;
                fvgState = 1;                               // look for the MSS move's FVG (this bar included)
                fvgDir = dir;
                fvgStop = stop;
                fvgExtBar = st.ExtBar;
                fvgMssBar = CurrentBar;
                rs.Note = side + ": looking for the FVG";
            }
            else if (dist > AsiaMaxStopPoints)
                rs.Note = string.Format("{0} skipped: stop {1:F1} pts > {2:F1}", side, dist, AsiaMaxStopPoints);
            else if (qty < 1)
                rs.Note = side + " skipped: size rounds to 0 contracts";
            else if (Position.MarketPosition != MarketPosition.Flat)
                rs.Note = side + " skipped: already in a position";
            else
            {
                rs.Note = side + " " + qty + ": " + SubmitBracket(dir, Close[0], stop, qty, buy ? "ASIA-MSS-L" : "ASIA-MSS-S", AsiaTarget1Points, AsiaTarget2Points);
                rs.Traded = true;
                active = rs;
                if (State == State.Realtime)
                    Alert("MGCMSS" + CurrentBar, Priority.High, "MGC " + rs.Note, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
            }
            Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
        }

        // Asia: after the MSS, find the FVG of the MSS move and work a limit order at its midpoint
        private void AsiaFvgStep(bool inAsia, bool asiaEnding, DateTime barCloseEt)
        {
            RangeSetup rs = asiaSetup;
            string side = "ASIA FVG " + (fvgDir == 1 ? "BUY" : "SELL");
            if (fvgState == 1)
            {
                bool have = fvgDir == 1 ? bullC1Bar >= fvgExtBar : bearC1Bar >= fvgExtBar;
                if (have)
                {
                    fvgTop = fvgDir == 1 ? bullTop : bearTop;
                    fvgBot = fvgDir == 1 ? bullBot : bearBot;
                    fvgBar = (fvgDir == 1 ? bullC1Bar : bearC1Bar) + 2;
                    double edge = fvgDir == 1 ? fvgTop : fvgBot;       // the side price reaches first on the pullback
                    fvgEntry = Instrument.MasterInstrument.RoundToTickSize(edge - fvgDir * (fvgTop - fvgBot) * FvgEntryPct / 100.0);
                    double dist = Math.Abs(fvgEntry - fvgStop);
                    fvgQty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
                    if (dist > AsiaMaxStopPoints)
                    {
                        fvgState = 3;
                        rs.Note = string.Format("{0} skipped: stop {1:F1} pts > {2:F1}", side, dist, AsiaMaxStopPoints);
                    }
                    else if (fvgQty < 1)
                    {
                        fvgState = 3;
                        rs.Note = side + " skipped: size rounds to 0 contracts";
                    }
                    else
                    {
                        fvgState = 2;
                        fvgTradesAtStart = SystemPerformance.AllTrades.Count;
                        rs.Note = string.Format("{0}: FVG {1}-{2}, limit {3}, stop {4}", side, fvgBot, fvgTop, fvgEntry, fvgStop);
                        if (State == State.Realtime)
                            Alert("MGCFVG" + CurrentBar, Priority.High, "MGC " + rs.Note, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
                    }
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
                }
                else if (CurrentBar >= fvgMssBar + FvgWaitBars || asiaEnding || !inAsia)
                {
                    fvgState = 3;
                    rs.Note = side + ": no FVG after the MSS, no trade";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
                }
            }
            if (fvgState == 2)
            {
                if (Position.MarketPosition != MarketPosition.Flat || SystemPerformance.AllTrades.Count > fvgTradesAtStart)
                {
                    fvgState = 3;                           // filled: the bracket manages (or already closed) the trade
                    active = rs;
                    rs.Note = side + " limit filled at " + fvgEntry;
                    rs.Traded = true;
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
                }
                else if (fvgDir == 1 ? Close[0] < fvgBot : Close[0] > fvgTop)
                {
                    fvgState = 3;
                    rs.Note = side + " cancelled: candle closed through the FVG";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
                }
                else if (CurrentBar - fvgBar >= FvgMaxBars || asiaEnding || !inAsia)
                {
                    fvgState = 3;
                    rs.Note = side + " cancelled: not filled in time";
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + rs.Note);
                }
                else if (Position.MarketPosition == MarketPosition.Flat)
                {
                    SubmitBracket(fvgDir, fvgEntry, fvgStop, fvgQty, fvgDir == 1 ? "ASIA-FVG-L" : "ASIA-FVG-S", AsiaTarget1Points, AsiaTarget2Points, true);
                    if (DrawRange)
                        Draw.Rectangle(this, "AFVG" + fvgBar, false, CurrentBar - fvgBar + 2, fvgTop, 0, fvgBot,
                            fvgDir == 1 ? Brushes.LimeGreen : Brushes.IndianRed, fvgDir == 1 ? Brushes.LimeGreen : Brushes.IndianRed, 25);
                    active = rs;
                }
            }
        }

        // Places the two-leg bracket: at market (entry at the next bar open) or as limit orders.
        // Limit orders must be re-submitted on every bar while they should stay working.
        private string SubmitBracket(int dir, double price, double stop, int qty, string tag, double t1, double t2, bool limit = false)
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
            tT1 = t1;
            beDone = false;
            return split ? string.Format("{0} @ T1 {1}, {2} @ T2 {3}, stop {4}", q1, tp1, q2, tp2, stop)
                         : string.Format("{0} @ T1 {1}, stop {2}", qty, tp1, stop);
        }

        // The first 5-min close outside the module's range, on the right side of VWAP
        private void TryBreakout(RangeSetup rs, bool allowed, bool monday, double maxStop, double t1, double t2, DateTime barCloseEt)
        {
            if (rs.Seen || rs.Traded || !allowed || double.IsNaN(rs.H))
                return;
            bool up = Close[0] > rs.H + MinBreakPoints && (!UseVwapFilter || Close[0] > vwap);   // weak pokes are ignored:
            bool dn = Close[0] < rs.L - MinBreakPoints && (!UseVwapFilter || Close[0] < vwap);   // keep watching for a decisive close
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
                rs.Traded = true;
                active = rs;
                string msg = string.Format("MGC {0} | entry ~{1} | range {2}-{3} | VWAP {4:F1}", rs.Note, Close[0], rs.L, rs.H, vwap);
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
                asiaHiSweep.Reset();
                fvgState = 0;
                bullC1Bar = bearC1Bar = -1;
                asiaLoSweep.Reset();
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

            // ---- 5-min swing points (a low with SwingStrength higher lows on each side, and vice versa)
            int k = SwingStrength;
            if (CurrentBar >= 2 * k)
            {
                bool isLow = true, isHigh = true;
                for (int j = 1; j <= k; j++)
                {
                    if (Low[k - j] <= Low[k] || Low[k + j] <= Low[k])
                        isLow = false;
                    if (High[k - j] >= High[k] || High[k + j] >= High[k])
                        isHigh = false;
                }
                if (isLow)
                {
                    swingLow = Low[k];
                    swingLowBar = CurrentBar - k;
                    OfferSwing(asiaHiSweep, swingLow, swingLowBar);
                }
                if (isHigh)
                {
                    swingHigh = High[k];
                    swingHighBar = CurrentBar - k;
                    OfferSwing(asiaLoSweep, swingHigh, swingHighBar);
                }
            }

            // ---- Fair Value Gaps (3-candle pattern) - most recent of each kind
            if (CurrentBar >= 2)
            {
                if (Low[0] - High[2] >= FvgMinPoints)
                {
                    bullTop = Low[0];
                    bullBot = High[2];
                    bullC1Bar = CurrentBar - 2;
                }
                if (Low[2] - High[0] >= FvgMinPoints)
                {
                    bearTop = Low[2];
                    bearBot = High[0];
                    bearC1Bar = CurrentBar - 2;
                }
            }

            // ---- Opening ranges and entries (only inside the module's session, after its range)
            if (UseAsiaModule)
            {
                UpdateRange(asiaSetup, openHm, AsiaRangeStart, AsiaRangeEnd, Brushes.SlateBlue);
                bool asiaWindow = inAsia && !InWindow(openHm, AsiaRangeStart, AsiaRangeEnd);
                bool asiaEnding = inAsia && !InWindow(closeHm, AsiaStart, AsiaEnd);
                bool useBreakout = AsiaEntry == MGCAsiaEntry.Breakout || AsiaEntry == MGCAsiaEntry.Both;
                bool useMss = AsiaEntry != MGCAsiaEntry.Breakout;
                bool fvgBusy = fvgState == 1 || fvgState == 2;      // an MSS formed first: its FVG order has priority
                if (useBreakout && !fvgBusy)
                    TryBreakout(asiaSetup, asiaWindow, monday, AsiaMaxStopPoints, AsiaTarget1Points, AsiaTarget2Points, barCloseEt);
                if (useMss)
                    TryAsiaMss(asiaWindow, monday, barCloseEt);
                if (fvgState == 1 || fvgState == 2)
                    AsiaFvgStep(inAsia, asiaEnding, barCloseEt);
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

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE (" + (active != null ? active.Name : "?") + ")"
                              : monday ? "MONDAY - NO TRADES"
                              : inAsia && UseAsiaModule ? (asiaSetup.Traded ? "ASIA DONE" : fvgState == 2 ? "ASIA: FVG LIMIT WORKING" : "ASIA: WATCHING")
                              : inNY && UseNYModule ? (nySetup.Seen ? "NEW YORK DONE" : "NEW YORK: WATCHING")
                              : "WAITING FOR A SESSION";
                string sessions = string.Format("Asia {0}-{1}  London {2}-{3}  New York {4}-{5}  LC {6}-{7}",
                    Clock(AsiaStart), Clock(AsiaEnd), Clock(LondonStart), Clock(LondonEnd), Clock(NYStart), Clock(NYEnd), Clock(LCStart), Clock(LCEnd));
                string panel = string.Format("MGC Opening Range Breakout: {0}\n{1}\nASIA range {2} - {3}  {4}\nNY range {5} - {6}  {7}\nVWAP {8:F1}",
                    status, sessions, asiaSetup.L, asiaSetup.H, asiaSetup.Note, nySetup.L, nySetup.H, nySetup.Note, vwap);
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

        [NinjaScriptProperty]
        [Display(Name = "Asia entry (Both = breakout or sweep/MSS/FVG, whichever forms first)", Order = 7, GroupName = "3. Asia entry module")]
        public MGCAsiaEntry AsiaEntry { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "MSS: min sweep beyond the Asia range (points)", Order = 8, GroupName = "3. Asia entry module")]
        public double AsiaSweepMin { get; set; }

        [NinjaScriptProperty][Range(1, 10)]
        [Display(Name = "MSS: swing strength (candles each side)", Order = 9, GroupName = "3. Asia entry module")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty][Range(1, 100)]
        [Display(Name = "MSS: must happen within N candles of the sweep", Order = 10, GroupName = "3. Asia entry module")]
        public int MssMaxBars { get; set; }

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "MSS: candle min body (% of range)", Order = 11, GroupName = "3. Asia entry module")]
        public double MssMinBodyPct { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "FVG: minimum gap (points)", Order = 12, GroupName = "3. Asia entry module")]
        public double FvgMinPoints { get; set; }

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "FVG: entry level in the gap (% from the near edge, 50 = midpoint)", Order = 13, GroupName = "3. Asia entry module")]
        public double FvgEntryPct { get; set; }

        [NinjaScriptProperty][Range(0, 20)]
        [Display(Name = "FVG: may form up to N candles after the MSS candle", Order = 14, GroupName = "3. Asia entry module")]
        public int FvgWaitBars { get; set; }

        [NinjaScriptProperty][Range(1, 100)]
        [Display(Name = "FVG: cancel the limit order after N candles", Order = 15, GroupName = "3. Asia entry module")]
        public int FvgMaxBars { get; set; }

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

        // 5. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw opening range boxes", Order = 1, GroupName = "5. Visuals")]
        public bool DrawRange { get; set; }
        #endregion
    }
}
