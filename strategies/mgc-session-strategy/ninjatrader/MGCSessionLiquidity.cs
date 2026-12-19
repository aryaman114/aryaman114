// =============================================================================
//  MGC SESSION LIQUIDITY STRATEGY  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Same rules as the TradingView version (mgc_session_strategy.pine):
//    * Asia box 18:00-02:00 ET, London box 02:00-08:00 ET.
//    * Overnight high / low frozen at 08:30 ET.
//    * NY entry window 08:30-11:30 ET, two setups, both directions:
//        Setup A  Sweep & Reclaim  (reversal)     BUY at the low / SELL at the high
//        Setup B  Break & Retest   (continuation) BUY above the high / SELL below the low
//    * Fixed-dollar risk in whole contracts, 2R bracket, daily stop rules,
//      force-flat at 12:00 ET.
//
//  Install: NinjaTrader 8 > New > NinjaScript Editor > Strategies (right-click)
//           > New Strategy... name it MGCSessionLiquidity, replace ALL the code
//           with this file, press F5 to compile.
//  Chart:   MGC front month, 5 Minute, Trading hours = an ETH / 24-hour template
//           (NOT RTH, or the Asia and London sessions will not exist).
//  Times are New York time whatever your PC time zone is.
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

public enum MGCSessionLevelMode
{
    OvernightHighLow,
    LondonHighLow,
    AsiaHighLow
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MGCSessionLiquidity : Strategy
    {
        private TimeZoneInfo etZone;

        // Session levels
        private double asiaH = double.NaN, asiaL = double.NaN;
        private double lonH = double.NaN, lonL = double.NaN;
        private double onH = double.NaN, onL = double.NaN;
        private double lvlH = double.NaN, lvlL = double.NaN;
        private double midOpen = double.NaN;
        private int asiaStartBar = -1, lonStartBar = -1;
        private bool prevInAsia, prevInLondon, prevInTrade;
        private int prevHour = -1;

        // Session VWAP (reset at the start of each trading day)
        private double cumPV, cumVol, vwap = double.NaN;

        // Daily bookkeeping
        private double dayStartNet;
        private int dayStartWins, dayStartLosses, dayTrades;

        // Setup state machines (reset every morning when the window opens)
        private bool aHiArmed, aHiDone, aLoArmed, aLoDone;
        private double aHiExt = double.NaN, aLoExt = double.NaN;
        private int aHiBar, aLoBar;
        private bool bHiBroken, bHiDone, bLoBroken, bLoDone;
        private int bHiBar, bLoBar;

        // Active trade
        private string activeSignal = string.Empty;
        private double tRisk;
        private bool beDone;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC intraday: Asia/London session sweep & reclaim and break & retest, prop-firm risk rules.";
                Name = "MGCSessionLiquidity";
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

                AsiaStart = 1800; AsiaEnd = 200;
                LondonStart = 200; LondonEnd = 800;
                TradeStart = 830; TradeEnd = 1130;
                FlatStart = 1200; FlatEnd = 1700;
                LevelMode = MGCSessionLevelMode.OvernightHighLow;

                UseSweep = true; SweepMin = 0.5; ReclaimBars = 3;
                UseBreak = true; BreakMin = 0.5; BodyPct = 50; RetestTol = 1.0; RetestBars = 12;

                UseMidFilter = true; UseVwapFilter = true; MinRoomR = 0;

                RiskUSD = 200; MaxQty = 10; StopBuffer = 0.5; MinStop = 2.0; MaxStop = 10.0;
                TargetR = 2.0; UseBreakeven = false; BreakevenR = 1.0;
                MaxTradesPerDay = 2; MaxLossesPerDay = 2; StopAfterWin = true; DailyLossR = 2.0;

                DrawBoxes = true;

                AddPlot(new Stroke(Brushes.Red, 2), PlotStyle.Hash, "KeyHigh");
                AddPlot(new Stroke(Brushes.LimeGreen, 2), PlotStyle.Hash, "KeyLow");
                AddPlot(new Stroke(Brushes.Gray, 1), PlotStyle.Hash, "MidnightOpen");
                AddPlot(new Stroke(Brushes.Orange, 1), PlotStyle.Line, "SessionVWAP");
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
            bool inTrade = InWindow(hhmm, TradeStart, TradeEnd);
            bool inFlat = InWindow(hhmm, FlatStart, FlatEnd);
            bool newDay = Bars.IsFirstBarOfSession;     // CME trading day starts 18:00 ET
            bool winStart = inTrade && !prevInTrade;

            double cumNet = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
            int wins = SystemPerformance.AllTrades.WinningTrades.Count;
            int losses = SystemPerformance.AllTrades.LosingTrades.Count;

            // ---- Daily reset
            if (newDay)
            {
                dayStartNet = cumNet;
                dayStartWins = wins;
                dayStartLosses = losses;
                dayTrades = 0;
                cumPV = 0;
                cumVol = 0;
            }

            // ---- Session VWAP
            cumPV += (High[0] + Low[0] + Close[0]) / 3.0 * Volume[0];
            cumVol += Volume[0];
            vwap = cumVol > 0 ? cumPV / cumVol : Close[0];

            // ---- Midnight (00:00 ET) open
            if (barOpenEt.Hour == 0 && prevHour != 0)
                midOpen = Open[0];
            prevHour = barOpenEt.Hour;

            // ---- Asia / London boxes
            if (inAsia)
            {
                if (!prevInAsia)
                {
                    asiaH = High[0];
                    asiaL = Low[0];
                    asiaStartBar = CurrentBar;
                }
                else
                {
                    asiaH = Math.Max(asiaH, High[0]);
                    asiaL = Math.Min(asiaL, Low[0]);
                }
                if (DrawBoxes && asiaStartBar >= 0)
                    Draw.Rectangle(this, "Asia" + asiaStartBar, false, CurrentBar - asiaStartBar, asiaH, 0, asiaL, Brushes.RoyalBlue, Brushes.RoyalBlue, 10);
            }
            if (inLondon)
            {
                if (!prevInLondon)
                {
                    lonH = High[0];
                    lonL = Low[0];
                    lonStartBar = CurrentBar;
                }
                else
                {
                    lonH = Math.Max(lonH, High[0]);
                    lonL = Math.Min(lonL, Low[0]);
                }
                if (DrawBoxes && lonStartBar >= 0)
                    Draw.Rectangle(this, "London" + lonStartBar, false, CurrentBar - lonStartBar, lonH, 0, lonL, Brushes.DarkOrange, Brushes.DarkOrange, 10);
            }
            prevInAsia = inAsia;
            prevInLondon = inLondon;

            // ---- Freeze key levels and reset setups when the NY window opens
            if (winStart)
            {
                lvlH = LevelMode == MGCSessionLevelMode.LondonHighLow ? lonH : LevelMode == MGCSessionLevelMode.AsiaHighLow ? asiaH : onH;
                lvlL = LevelMode == MGCSessionLevelMode.LondonHighLow ? lonL : LevelMode == MGCSessionLevelMode.AsiaHighLow ? asiaL : onL;
                aHiArmed = aHiDone = aLoArmed = aLoDone = false;
                bHiBroken = bHiDone = bLoBroken = bLoDone = false;
                aHiExt = aLoExt = double.NaN;
                aHiBar = aLoBar = bHiBar = bLoBar = -1;
            }
            prevInTrade = inTrade;

            // Overnight extremes, updated after the freeze so the 08:30 bar is not included
            if (newDay)
            {
                onH = High[0];
                onL = Low[0];
            }
            else
            {
                onH = Math.Max(onH, High[0]);
                onL = Math.Min(onL, Low[0]);
            }

            // ---- Daily rules
            double dayPnL = cumNet - dayStartNet;
            int dayWins = wins - dayStartWins;
            int dayLosses = losses - dayStartLosses;
            bool dailyLocked = dayTrades >= MaxTradesPerDay || dayLosses >= MaxLossesPerDay
                               || (StopAfterWin && dayWins > 0) || dayPnL <= -DailyLossR * RiskUSD;

            // ---- Signals
            bool goLong = false, goShort = false;
            double longSL = double.NaN, shortSL = double.NaN;
            string longTag = string.Empty, shortTag = string.Empty;

            if (inTrade && !double.IsNaN(lvlH) && !double.IsNaN(lvlL))
            {
                // Setup A - SELL: trade above the key high, then close back below it
                if (UseSweep && !aHiDone)
                {
                    if (!aHiArmed)
                    {
                        if (High[0] >= lvlH + SweepMin)
                        {
                            aHiArmed = true;
                            aHiExt = High[0];
                            aHiBar = CurrentBar;
                        }
                    }
                    else
                        aHiExt = Math.Max(aHiExt, High[0]);

                    if (aHiArmed)
                    {
                        if (Close[0] < lvlH)
                        {
                            aHiDone = true;
                            if (!UseMidFilter || (!double.IsNaN(midOpen) && Close[0] > midOpen))
                            {
                                goShort = true;
                                shortSL = aHiExt + StopBuffer;
                                shortTag = "A-SweepSell";
                            }
                        }
                        else if (CurrentBar - aHiBar >= ReclaimBars)
                            aHiDone = true;     // price accepted above the high
                    }
                }

                // Setup A - BUY: trade below the key low, then close back above it
                if (UseSweep && !aLoDone)
                {
                    if (!aLoArmed)
                    {
                        if (Low[0] <= lvlL - SweepMin)
                        {
                            aLoArmed = true;
                            aLoExt = Low[0];
                            aLoBar = CurrentBar;
                        }
                    }
                    else
                        aLoExt = Math.Min(aLoExt, Low[0]);

                    if (aLoArmed)
                    {
                        if (Close[0] > lvlL)
                        {
                            aLoDone = true;
                            if (!UseMidFilter || (!double.IsNaN(midOpen) && Close[0] < midOpen))
                            {
                                goLong = true;
                                longSL = aLoExt - StopBuffer;
                                longTag = "A-SweepBuy";
                            }
                        }
                        else if (CurrentBar - aLoBar >= ReclaimBars)
                            aLoDone = true;     // price accepted below the low
                    }
                }

                // Setup B - BUY: strong close above the key high, then a retest that holds
                if (UseBreak && !bHiDone)
                {
                    if (!bHiBroken)
                    {
                        double rng = High[0] - Low[0];
                        if (Close[0] > lvlH + BreakMin && Close[0] > Open[0] && rng > 0 && (Close[0] - Open[0]) >= rng * BodyPct / 100.0)
                        {
                            bHiBroken = true;
                            bHiBar = CurrentBar;
                        }
                    }
                    else if (Close[0] < lvlH - RetestTol)
                        bHiDone = true;         // failed breakout
                    else if (Low[0] <= lvlH + RetestTol && Close[0] > lvlH && Close[0] > Open[0])
                    {
                        bHiDone = true;
                        if ((!UseVwapFilter || Close[0] > vwap) && !goLong)
                        {
                            goLong = true;
                            longSL = Low[0] - StopBuffer;
                            longTag = "B-RetestBuy";
                        }
                    }
                    else if (CurrentBar - bHiBar >= RetestBars)
                        bHiDone = true;         // no retest in time
                }

                // Setup B - SELL: strong close below the key low, then a retest that holds
                if (UseBreak && !bLoDone)
                {
                    if (!bLoBroken)
                    {
                        double rng = High[0] - Low[0];
                        if (Close[0] < lvlL - BreakMin && Close[0] < Open[0] && rng > 0 && (Open[0] - Close[0]) >= rng * BodyPct / 100.0)
                        {
                            bLoBroken = true;
                            bLoBar = CurrentBar;
                        }
                    }
                    else if (Close[0] > lvlL + RetestTol)
                        bLoDone = true;         // failed breakdown
                    else if (High[0] >= lvlL - RetestTol && Close[0] < lvlL && Close[0] < Open[0])
                    {
                        bLoDone = true;
                        if ((!UseVwapFilter || Close[0] < vwap) && !goShort)
                        {
                            goShort = true;
                            shortSL = High[0] + StopBuffer;
                            shortTag = "B-RetestSell";
                        }
                    }
                    else if (CurrentBar - bLoBar >= RetestBars)
                        bLoDone = true;         // no retest in time
                }
            }

            if (goLong && goShort)
                goLong = goShort = false;       // conflicting signals: stand aside

            // ---- Orders
            bool canTrade = inTrade && Position.MarketPosition == MarketPosition.Flat && !dailyLocked && CurrentBar >= BarsRequiredToTrade;

            if (goLong || goShort)
            {
                double entry = Close[0];
                double rawSL = goLong ? longSL : shortSL;
                double dist = Math.Max(Math.Abs(entry - rawSL), MinStop);
                double pointValue = Instrument.MasterInstrument.PointValue;
                int qty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * pointValue)));
                double opp = goLong ? (lvlH > entry ? lvlH : double.NaN) : (lvlL < entry ? lvlL : double.NaN);
                bool roomOK = MinRoomR <= 0 || double.IsNaN(opp) || Math.Abs(opp - entry) >= MinRoomR * dist;
                string tag = goLong ? longTag : shortTag;

                if (canTrade && dist <= MaxStop && qty >= 1 && roomOK)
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

                    string msg = string.Format("MGC {0} | entry ~{1} | SL {2} | TP {3} | qty {4}", tag, entry, stop, target, qty);
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + msg);
                    if (State == State.Realtime)
                        Alert("MGCSignal" + CurrentBar, Priority.High, msg, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
                }
                else
                    Draw.Text(this, "Blocked" + CurrentBar, "x", 0, High[0] + 4 * TickSize, Brushes.Gray);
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

            // ---- Time exit
            if (inFlat)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("Time exit");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("Time exit");
            }

            // ---- Plots
            if ((inTrade || Position.MarketPosition != MarketPosition.Flat) && !double.IsNaN(lvlH) && !double.IsNaN(lvlL))
            {
                KeyHigh[0] = lvlH;
                KeyLow[0] = lvlL;
            }
            if (!double.IsNaN(midOpen))
                MidnightOpen[0] = midOpen;
            SessionVWAP[0] = vwap;

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE" : dailyLocked ? "DONE FOR TODAY" : inTrade ? "HUNTING" : "OUTSIDE WINDOW";
                string panel = string.Format("MGC Sessions: {0}\nKey high {1}   Key low {2}\nMidnight open {3}\nToday P&L ${4:N0}   Trades {5} (W {6} / L {7})\nRisk per trade ${8:N0}",
                    status, lvlH, lvlL, midOpen, dayPnL, dayTrades, dayWins, dayLosses, RiskUSD);
                Draw.TextFixed(this, "MGCStatus", panel, TextPosition.TopRight);
            }
        }

        #region Plots
        [Browsable(false)]
        [XmlIgnore]
        public Series<double> KeyHigh { get { return Values[0]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> KeyLow { get { return Values[1]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> MidnightOpen { get { return Values[2]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> SessionVWAP { get { return Values[3]; } }
        #endregion

        #region Properties
        // 1. Sessions (New York time, HHMM)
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
        [Display(Name = "NY entry window start (HHMM ET)", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int TradeStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY entry window end (HHMM ET)", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int TradeEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Force-flat start (HHMM ET)", Order = 7, GroupName = "1. Sessions (New York time)")]
        public int FlatStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Force-flat end (HHMM ET)", Order = 8, GroupName = "1. Sessions (New York time)")]
        public int FlatEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Levels to trade", Order = 9, GroupName = "1. Sessions (New York time)")]
        public MGCSessionLevelMode LevelMode { get; set; }

        // 2. Setups
        [NinjaScriptProperty]
        [Display(Name = "Setup A: Sweep & Reclaim", Order = 1, GroupName = "2. Setups")]
        public bool UseSweep { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "A: min sweep beyond level ($)", Order = 2, GroupName = "2. Setups")]
        public double SweepMin { get; set; }

        [NinjaScriptProperty][Range(0, int.MaxValue)]
        [Display(Name = "A: bars allowed to reclaim after sweep bar", Order = 3, GroupName = "2. Setups")]
        public int ReclaimBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Setup B: Break & Retest", Order = 4, GroupName = "2. Setups")]
        public bool UseBreak { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "B: min close beyond level ($)", Order = 5, GroupName = "2. Setups")]
        public double BreakMin { get; set; }

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "B: break candle min body (% of range)", Order = 6, GroupName = "2. Setups")]
        public double BodyPct { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "B: retest tolerance ($)", Order = 7, GroupName = "2. Setups")]
        public double RetestTol { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "B: bars allowed for the retest", Order = 8, GroupName = "2. Setups")]
        public int RetestBars { get; set; }

        // 3. Filters
        [NinjaScriptProperty]
        [Display(Name = "A: buy below / sell above midnight open", Order = 1, GroupName = "3. Filters")]
        public bool UseMidFilter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "B: buy above / sell below VWAP", Order = 2, GroupName = "3. Filters")]
        public bool UseVwapFilter { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Min room to opposite level (R, 0 = off)", Order = 3, GroupName = "3. Filters")]
        public double MinRoomR { get; set; }

        // 4. Risk (prop firm)
        [NinjaScriptProperty][Range(10, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Description = "1x100K: 200. Two 50K copied: 100 each. One 50K: 150.", Order = 1, GroupName = "4. Risk (prop firm)")]
        public double RiskUSD { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "4. Risk (prop firm)")]
        public int MaxQty { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Stop buffer beyond swing ($)", Order = 3, GroupName = "4. Risk (prop firm)")]
        public double StopBuffer { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Min stop distance ($)", Order = 4, GroupName = "4. Risk (prop firm)")]
        public double MinStop { get; set; }

        [NinjaScriptProperty][Range(1, double.MaxValue)]
        [Display(Name = "Max stop distance ($), skip if wider", Order = 5, GroupName = "4. Risk (prop firm)")]
        public double MaxStop { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target (R multiple)", Order = 6, GroupName = "4. Risk (prop firm)")]
        public double TargetR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move stop to breakeven", Description = "Recommended on intraday-trailing drawdown accounts.", Order = 7, GroupName = "4. Risk (prop firm)")]
        public bool UseBreakeven { get; set; }

        [NinjaScriptProperty][Range(0.25, double.MaxValue)]
        [Display(Name = "...when price reaches (R)", Order = 8, GroupName = "4. Risk (prop firm)")]
        public double BreakevenR { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", Order = 9, GroupName = "4. Risk (prop firm)")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Stop after N losing trades in a day", Order = 10, GroupName = "4. Risk (prop firm)")]
        public int MaxLossesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a winning trade", Order = 11, GroupName = "4. Risk (prop firm)")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Daily loss limit (R)", Order = 12, GroupName = "4. Risk (prop firm)")]
        public double DailyLossR { get; set; }

        // 5. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw Asia / London boxes", Order = 1, GroupName = "5. Visuals")]
        public bool DrawBoxes { get; set; }
        #endregion
    }
}
