// =============================================================================
//  MGC SESSION BIAS STRATEGY (v2.3)  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Uses the four killzone sessions of a session indicator (New York time):
//    ASIA          20:00-00:00   marks the Asia high / low (the liquidity)
//    LONDON        02:00-05:00   decides the day's direction (bias)
//    NEW YORK      07:00-10:00   entry window, trade only WITH the bias
//    LONDON CLOSE  10:00-12:00   no new entries, everything closed by 12:00
//
//  BIAS (decided when London ends):
//    LONG  - Judas:        London swept BELOW the Asia low, then closed back above it
//          - Continuation: London closed ABOVE the Asia high
//    SHORT - Judas:        London swept ABOVE the Asia high, then closed back below it
//          - Continuation: London closed BELOW the Asia low
//    Both sides swept, or nothing happened  ->  no trade today.
//
//  ENTRY (New York window, bias direction only):
//    LONG : price pulls back to the London midpoint or lower, then a 5-min candle
//           closes green ABOVE the previous candle's high  ->  buy at the close.
//    SHORT: price rallies to the London midpoint or higher, then a 5-min candle
//           closes red BELOW the previous candle's low     ->  sell at the close.
//    The bias is cancelled for the day if price breaks the London low (longs)
//    or the London high (shorts) before the entry.
//
//  STOP:   beyond the pullback extreme + 0.2 ATR, at least 1 ATR, skip if > 3 ATR.
//  TARGET: 2R.  Max 1 trade per day.  No trades on Monday.  Flat at the end of London Close (12:00 ET).
//  Sizing: whole micro contracts from a fixed dollar risk per trade.
//
//  Install: copy to Documents\NinjaTrader 8\bin\Custom\Strategies\ and press F5
//  in the NinjaScript Editor (or New Strategy > paste > F5).
//  Chart:   MGC front month, 5 Minute, Trading hours = an ETH / 24-hour template.
//  Signal names (L-Judas, L-Cont, S-Judas, S-Cont) let you see in Strategy
//  Analyzer > Trades which bias type makes or loses money.
//  Educational tool. Backtest, replay and sim-trade it before using real money.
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

public enum MGCBiasModel
{
    JudasAndContinuation,
    JudasOnly,
    ContinuationOnly
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MGCSessionBias : Strategy
    {
        private class SessionBox
        {
            public double H = double.NaN, L = double.NaN, LastClose = double.NaN;
            public int StartBar = -1;
            public bool PrevIn, JustEnded;
        }

        private TimeZoneInfo etZone;
        private readonly SessionBox asia = new SessionBox(), london = new SessionBox(), ny = new SessionBox(), lc = new SessionBox();

        // Daily bias and entry state
        private int bias;                       // +1 long, -1 short, 0 none
        private string biasType = string.Empty; // "Judas" or "Cont"
        private double zone = double.NaN;       // London midpoint
        private bool zoneTouched, biasDead;
        private double pullbackExt = double.NaN;

        // Daily bookkeeping
        private double dayStartNet;
        private int dayStartWins, dayTrades;

        // Active trade
        private string activeSignal = string.Empty;
        private double tRisk;
        private bool beDone;
        private bool mondayNoted;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC intraday: Asia range, London bias, New York entry, London Close exit.";
                Name = "MGCSessionBias";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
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
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                AsiaStart = 2000; AsiaEnd = 0;
                LondonStart = 200; LondonEnd = 500;
                NYStart = 700; NYEnd = 1000;
                LCStart = 1000; LCEnd = 1200;

                BiasModel = MGCBiasModel.JudasAndContinuation;
                SweepMin = 0.5;

                AtrPeriod = 14; StopBufferATR = 0.2; MinStopATR = 1.0; MaxStopATR = 3.0;
                RiskUSD = 200; MaxQty = 10; TargetR = 2.0;
                UseBreakeven = false; BreakevenR = 1.0;
                MaxTradesPerDay = 1; StopAfterWin = true; DailyLossR = 2.0; SkipMonday = true;

                DrawBoxes = true;

                AddPlot(new Stroke(Brushes.DarkOrange, 2), PlotStyle.Hash, "LondonHigh");
                AddPlot(new Stroke(Brushes.DarkOrange, 2), PlotStyle.Hash, "LondonLow");
                AddPlot(new Stroke(Brushes.Gray, 1), PlotStyle.Hash, "LondonMid");
            }
            else if (State == State.DataLoaded)
            {
                etZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            }
        }

        private static bool InWindow(int t, int start, int end)
        {
            return start < end ? (t >= start && t < end) : (t >= start || t < end);
        }

        private void TrackSession(SessionBox s, bool inSess, string name, Brush brush)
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
                s.LastClose = Close[0];
                if (DrawBoxes)
                    Draw.Rectangle(this, name + s.StartBar, false, CurrentBar - s.StartBar, s.H, 0, s.L, brush, brush, 8);
            }
            s.JustEnded = s.PrevIn && !inSess;
            s.PrevIn = inSess;
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;

            // ---- New York time of the bar OPEN (NinjaTrader stamps bars with their close time)
            DateTime barCloseEt = TimeZoneInfo.ConvertTime(Time[0], Core.Globals.GeneralOptions.TimeZoneInfo, etZone);
            DateTime barOpenEt = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? barCloseEt.AddMinutes(-BarsPeriod.Value) : barCloseEt;
            int hhmm = barOpenEt.Hour * 100 + barOpenEt.Minute;

            bool inAsia = InWindow(hhmm, AsiaStart, AsiaEnd);
            bool inLondon = InWindow(hhmm, LondonStart, LondonEnd);
            bool inNY = InWindow(hhmm, NYStart, NYEnd);
            bool inLC = InWindow(hhmm, LCStart, LCEnd);
            bool inFlat = InWindow(hhmm, LCEnd, 1700);

            double cumNet = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
            int wins = SystemPerformance.AllTrades.WinningTrades.Count;

            // ---- New trading day (18:00 ET on an ETH template)
            if (Bars.IsFirstBarOfSession)
            {
                dayStartNet = cumNet;
                dayStartWins = wins;
                dayTrades = 0;
                mondayNoted = false;
                bias = 0;
                biasType = string.Empty;
                zone = double.NaN;
                zoneTouched = false;
                biasDead = false;
                asia.H = asia.L = london.H = london.L = double.NaN;
            }

            // ---- Sessions
            TrackSession(asia, inAsia, "Asia", Brushes.RoyalBlue);
            TrackSession(london, inLondon, "London", Brushes.DarkOrange);
            TrackSession(ny, inNY, "NY", Brushes.SeaGreen);
            TrackSession(lc, inLC, "LC", Brushes.MediumPurple);

            // ---- Bias, decided on the first bar after London ends
            if (london.JustEnded && !double.IsNaN(asia.H) && !double.IsNaN(london.H))
            {
                bool sweptLow = london.L <= asia.L - SweepMin;
                bool sweptHigh = london.H >= asia.H + SweepMin;
                bool judasBull = sweptLow && london.LastClose > asia.L;
                bool judasBear = sweptHigh && london.LastClose < asia.H;
                bool contBull = london.LastClose > asia.H;
                bool contBear = london.LastClose < asia.L;
                bool useJudas = BiasModel != MGCBiasModel.ContinuationOnly;
                bool useCont = BiasModel != MGCBiasModel.JudasOnly;
                bool bull = (useJudas && judasBull) || (useCont && contBull);
                bool bear = (useJudas && judasBear) || (useCont && contBear);

                bias = bull && !bear ? 1 : bear && !bull ? -1 : 0;
                biasType = bias == 1 ? (useJudas && judasBull ? "Judas" : "Cont")
                         : bias == -1 ? (useJudas && judasBear ? "Judas" : "Cont") : string.Empty;
                zone = (london.H + london.L) / 2.0;
                zoneTouched = false;
                biasDead = false;

                string txt = bias == 1 ? "BIAS LONG (" + biasType + ")" : bias == -1 ? "BIAS SHORT (" + biasType + ")" : "NO BIAS";
                Draw.Text(this, "Bias" + CurrentBar, txt, 1, london.H + 6 * TickSize, Brushes.Gray);
                Print(barCloseEt.ToString("yyyy-MM-dd") + "  " + txt + string.Format("  Asia {0}-{1}  London {2}-{3} close {4}", asia.L, asia.H, london.L, london.H, london.LastClose));
            }

            // ---- Daily rules
            double dayPnL = cumNet - dayStartNet;
            int dayWins = wins - dayStartWins;
            bool dailyLocked = dayTrades >= MaxTradesPerDay || (StopAfterWin && dayWins > 0) || dayPnL <= -DailyLossR * RiskUSD;

            // ---- Entry logic (New York window, with the bias only)
            bool goLong = false, goShort = false;
            double rawStop = double.NaN;
            double atrNow = ATR(AtrPeriod)[0];

            if (inNY && bias != 0 && !biasDead && !double.IsNaN(zone) && CurrentBar > 0)
            {
                if (bias == 1)
                {
                    if (Low[0] < london.L)
                        biasDead = true;                    // London low broken: idea failed
                    else
                    {
                        if (!zoneTouched && Low[0] <= zone)
                        {
                            zoneTouched = true;
                            pullbackExt = Low[0];
                        }
                        else if (zoneTouched)
                            pullbackExt = Math.Min(pullbackExt, Low[0]);

                        if (zoneTouched && Close[0] > High[1] && Close[0] > Open[0])
                        {
                            goLong = true;
                            rawStop = pullbackExt - StopBufferATR * atrNow;
                        }
                    }
                }
                else
                {
                    if (High[0] > london.H)
                        biasDead = true;                    // London high broken: idea failed
                    else
                    {
                        if (!zoneTouched && High[0] >= zone)
                        {
                            zoneTouched = true;
                            pullbackExt = High[0];
                        }
                        else if (zoneTouched)
                            pullbackExt = Math.Max(pullbackExt, High[0]);

                        if (zoneTouched && Close[0] < Low[1] && Close[0] < Open[0])
                        {
                            goShort = true;
                            rawStop = pullbackExt + StopBufferATR * atrNow;
                        }
                    }
                }
            }

            // ---- Orders
            bool mondaySkip = SkipMonday && barOpenEt.DayOfWeek == DayOfWeek.Monday;
            bool canTrade = Position.MarketPosition == MarketPosition.Flat && !dailyLocked && !mondaySkip && CurrentBar >= BarsRequiredToTrade;
            if ((goLong || goShort) && mondaySkip && !mondayNoted)
            {
                mondayNoted = true;
                Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  signal skipped: Monday (no trades)");
            }
            if ((goLong || goShort) && canTrade)
            {
                double entry = Close[0];
                double dist = Math.Max(Math.Abs(entry - rawStop), MinStopATR * atrNow);
                int qty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
                string tag = (goLong ? "L-" : "S-") + biasType;

                if (dist <= MaxStopATR * atrNow && qty >= 1)
                {
                    double stop = Instrument.MasterInstrument.RoundToTickSize(goLong ? entry - dist : entry + dist);
                    double target = Instrument.MasterInstrument.RoundToTickSize(goLong ? entry + dist * TargetR : entry - dist * TargetR);

                    SetStopLoss(tag, CalculationMode.Price, stop, false);
                    SetProfitTarget(tag, CalculationMode.Price, target);
                    if (goLong)
                        EnterLong(qty, tag);
                    else
                        EnterShort(qty, tag);

                    activeSignal = tag;
                    tRisk = dist;
                    beDone = false;
                    dayTrades++;
                    zoneTouched = false;                    // a second trade needs a fresh pullback

                    string msg = string.Format("MGC {0} | entry ~{1} | SL {2} | TP {3} | qty {4} | ATR {5:F2}", tag, entry, stop, target, qty, atrNow);
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + msg);
                    if (State == State.Realtime)
                        Alert("MGCBias" + CurrentBar, Priority.High, msg, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
                }
                else
                {
                    Draw.Text(this, "Skip" + CurrentBar, "x", 0, goLong ? Low[0] - 4 * TickSize : High[0] + 4 * TickSize, Brushes.Gray);
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + string.Format(" ET  skipped {0}: stop {1:F2} vs max {2:F2} (ATR {3:F2}), qty {4}", tag, dist, MaxStopATR * atrNow, atrNow, qty));
                }
            }

            // ---- Optional breakeven
            if (UseBreakeven && !beDone && activeSignal.Length > 0)
            {
                if (Position.MarketPosition == MarketPosition.Long && High[0] >= Position.AveragePrice + tRisk * BreakevenR)
                {
                    SetStopLoss(activeSignal, CalculationMode.Price, Position.AveragePrice, false);
                    beDone = true;
                }
                else if (Position.MarketPosition == MarketPosition.Short && Low[0] <= Position.AveragePrice - tRisk * BreakevenR)
                {
                    SetStopLoss(activeSignal, CalculationMode.Price, Position.AveragePrice, false);
                    beDone = true;
                }
            }

            // ---- Time exit at the end of London Close
            if (inFlat)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("LC exit");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("LC exit");
            }

            // ---- Plots: London high / low / midpoint during New York and London Close
            if ((inNY || inLC) && !double.IsNaN(zone))
            {
                LondonHigh[0] = london.H;
                LondonLow[0] = london.L;
                LondonMid[0] = zone;
            }

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE"
                              : SkipMonday && barOpenEt.DayOfWeek == DayOfWeek.Monday ? "MONDAY - NO TRADES" : dailyLocked ? "DONE FOR TODAY"
                              : biasDead ? "BIAS CANCELLED" : inNY ? "HUNTING" : "WAITING";
                string b = bias == 1 ? "LONG (" + biasType + ")" : bias == -1 ? "SHORT (" + biasType + ")" : "none";
                string panel = string.Format("MGC Session Bias: {0}\nBias {1}\nAsia {2} - {3}\nLondon {4} - {5}   mid {6}\nToday P&L ${7:N0}   Trades {8}   ATR {9:F2}",
                    status, b, asia.L, asia.H, london.L, london.H, zone, dayPnL, dayTrades, atrNow);
                Draw.TextFixed(this, "MGCBiasStatus", panel, TextPosition.TopRight);
            }
        }

        #region Plots
        [Browsable(false)]
        [XmlIgnore]
        public Series<double> LondonHigh { get { return Values[0]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> LondonLow { get { return Values[1]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> LondonMid { get { return Values[2]; } }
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
        [Display(Name = "New York start (HHMM ET)", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int NYStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York end (HHMM ET)", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int NYEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close start (HHMM ET)", Order = 7, GroupName = "1. Sessions (New York time)")]
        public int LCStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close end = flat (HHMM ET)", Order = 8, GroupName = "1. Sessions (New York time)")]
        public int LCEnd { get; set; }

        // 2. Bias
        [NinjaScriptProperty]
        [Display(Name = "Bias model", Order = 1, GroupName = "2. Bias")]
        public MGCBiasModel BiasModel { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Min sweep beyond Asia level ($)", Order = 2, GroupName = "2. Bias")]
        public double SweepMin { get; set; }

        // 3. Stops and targets
        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "ATR period", Order = 1, GroupName = "3. Stops and targets")]
        public int AtrPeriod { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Stop buffer beyond pullback (ATR)", Order = 2, GroupName = "3. Stops and targets")]
        public double StopBufferATR { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Min stop (ATR)", Order = 3, GroupName = "3. Stops and targets")]
        public double MinStopATR { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Max stop (ATR), skip if wider", Order = 4, GroupName = "3. Stops and targets")]
        public double MaxStopATR { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target (R multiple)", Order = 5, GroupName = "3. Stops and targets")]
        public double TargetR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move stop to breakeven", Order = 6, GroupName = "3. Stops and targets")]
        public bool UseBreakeven { get; set; }

        [NinjaScriptProperty][Range(0.25, double.MaxValue)]
        [Display(Name = "...when price reaches (R)", Order = 7, GroupName = "3. Stops and targets")]
        public double BreakevenR { get; set; }

        // 4. Risk (prop firm)
        [NinjaScriptProperty][Range(10, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 1, GroupName = "4. Risk (prop firm)")]
        public double RiskUSD { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "4. Risk (prop firm)")]
        public int MaxQty { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", Order = 3, GroupName = "4. Risk (prop firm)")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a winning trade", Order = 4, GroupName = "4. Risk (prop firm)")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Daily loss limit (R)", Order = 5, GroupName = "4. Risk (prop firm)")]
        public double DailyLossR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on Monday", Order = 6, GroupName = "4. Risk (prop firm)")]
        public bool SkipMonday { get; set; }

        // 5. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw session boxes", Order = 1, GroupName = "5. Visuals")]
        public bool DrawBoxes { get; set; }
        #endregion
    }
}
