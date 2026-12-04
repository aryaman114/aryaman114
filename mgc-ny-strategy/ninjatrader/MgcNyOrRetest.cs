// ─────────────────────────────────────────────────────────────────────────────
// MGC New York Opening-Range Retest — prop-firm intraday strategy (NinjaTrader 8)
//
// Port of mgc_ny_orr.pine. Same rules:
//   Opening range 08:20–08:50 ET, entries 08:50–11:30 ET, flat by 11:45 ET.
//   5-min close beyond the OR -> limit order at the OR edge (retest).
//   Stop at OR midpoint, half off at 1R + runner stop to breakeven, runner to 2R.
//   Filters: OR width vs daily ATR, session VWAP side, 15-min EMA slope.
//   Risk: fixed $ per trade, max trades/day, daily loss stop, daily profit cap.
//
// Chart: MGC (or GC), 1- to 5-minute bars (5-minute recommended).
// All session times are New York time; the strategy converts from your
// NinjaTrader time zone automatically.
// Commission comes from your account's commission template, not from this file.
// Educational use only. Not financial advice.
// ─────────────────────────────────────────────────────────────────────────────
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Indicators;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum MgcStopPlacement
    {
        ORMidpoint,
        OppositeOREdge
    }

    public class MgcNyOrRetest : Strategy
    {
        private TimeZoneInfo easternTz;
        private EMA ema15;
        private ATR atrDaily;
        private bool validChart = true;

        // Opening range / day state
        private double orHigh = double.NaN;
        private double orLow = double.NaN;
        private bool orReady;
        private bool prevInOR;
        private bool dayLocked;
        private int tradesToday;
        private double dayStartCum;

        // Setup state
        private bool longArmed;
        private bool shortArmed;
        private int armedBar;
        private bool tradeCounted;
        private bool tradeEvaluated;
        private double cumAtEntry;

        // Session VWAP
        private double vwapPV;
        private double vwapVol;
        private double vwap;

        private double CumProfit
        {
            get { return SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit; }
        }

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name = "MgcNyOrRetest";
                Description = "MGC New York opening-range retest, prop-firm risk rules.";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 1;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Day;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // Sessions (New York time, HHMM)
                OrStartTime = 820;
                OrEndTime = 850;
                EntryEndTime = 1130;
                FlatTime = 1145;

                // Risk
                RiskPerTrade = 200;
                MaxContracts = 10;
                MaxTradesPerDay = 2;
                DailyLossStop = 400;
                DailyProfitCap = 600;
                StopAfterWin = true;

                // Setup
                BreakoutTicks = 2;
                RetestTicks = 1;
                RetestBars = 6;
                StopMode = MgcStopPlacement.ORMidpoint;
                StopTicks = 2;
                Tp1R = 1.0;
                Tp2R = 2.0;

                // Filters
                UseVwap = true;
                UseEma = true;
                EmaLength = 50;
                AtrLength = 14;
                MinWidthAtr = 0.10;
                MaxWidthAtr = 0.35;

                AddPlot(new Stroke(Brushes.LimeGreen, 2), PlotStyle.Line, "OR High");
                AddPlot(new Stroke(Brushes.Red, 2), PlotStyle.Line, "OR Low");
                AddPlot(new Stroke(Brushes.Gray, 1), PlotStyle.Line, "OR Mid");
                AddPlot(new Stroke(Brushes.Orange, 1), PlotStyle.Line, "VWAP");
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 15);  // BarsArray[1]: trend EMA
                AddDataSeries(BarsPeriodType.Day, 1);      // BarsArray[2]: daily ATR
            }
            else if (State == State.DataLoaded)
            {
                ema15 = EMA(BarsArray[1], EmaLength);
                atrDaily = ATR(BarsArray[2], AtrLength);
                easternTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

                validChart = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value <= 5;
                if (!validChart)
                    Print(Name + ": use a 1- to 5-minute chart. Strategy is inactive.");
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || !validChart)
                return;

            // ───── Session VWAP (resets at the start of each trading session) ─────
            if (Bars.IsFirstBarOfSession)
            {
                vwapPV = 0;
                vwapVol = 0;
            }
            double typical = (High[0] + Low[0] + Close[0]) / 3.0;
            vwapPV += typical * Volume[0];
            vwapVol += Volume[0];
            vwap = vwapVol > 0 ? vwapPV / vwapVol : Close[0];

            if (CurrentBars[0] < BarsRequiredToTrade || CurrentBars[1] < EmaLength + 2 || CurrentBars[2] < AtrLength + 1)
                return;

            // ───── New York time of the bar's OPEN (NinjaTrader stamps bars at close) ─────
            DateTime closeEt = TimeZoneInfo.ConvertTime(
                DateTime.SpecifyKind(Time[0], DateTimeKind.Unspecified),
                NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, easternTz);
            DateTime openEt = closeEt.AddMinutes(-BarsPeriod.Value);
            int hhmm = openEt.Hour * 100 + openEt.Minute;
            bool weekday = openEt.DayOfWeek != DayOfWeek.Saturday && openEt.DayOfWeek != DayOfWeek.Sunday;

            bool inOR = weekday && hhmm >= OrStartTime && hhmm < OrEndTime;
            bool inEntry = weekday && hhmm >= OrEndTime && hhmm < EntryEndTime;
            bool inFlat = weekday && hhmm >= FlatTime && hhmm < 1700;
            bool orStart = inOR && !prevInOR;
            bool orEnd = !inOR && prevInOR;
            prevInOR = inOR;

            // ───── New trading day starts at the opening-range open ─────
            if (orStart)
            {
                orHigh = High[0];
                orLow = Low[0];
                orReady = false;
                tradesToday = 0;
                dayStartCum = CumProfit;
                dayLocked = false;
                longArmed = false;
                shortArmed = false;
                tradeCounted = false;
                tradeEvaluated = false;
            }
            else if (inOR)
            {
                orHigh = Math.Max(orHigh, High[0]);
                orLow = Math.Min(orLow, Low[0]);
            }
            if (orEnd)
                orReady = true;

            double orMid = (orHigh + orLow) / 2.0;
            double orWidth = orHigh - orLow;
            double atr = atrDaily[0];   // last completed daily bar
            bool widthOk = !double.IsNaN(orWidth) && atr > 0
                           && orWidth >= MinWidthAtr * atr && orWidth <= MaxWidthAtr * atr;

            bool flat = Position.MarketPosition == MarketPosition.Flat;

            // ───── Stop for the day after a winning trade ─────
            if (tradeCounted && !tradeEvaluated && flat)
            {
                tradeEvaluated = true;
                if (StopAfterWin && CumProfit - cumAtEntry > 0)
                    dayLocked = true;
            }

            // ───── Daily risk limits ─────
            double dayPnl = CumProfit - dayStartCum;
            if ((DailyProfitCap > 0 && dayPnl >= DailyProfitCap)
                || (DailyLossStop > 0 && dayPnl <= -DailyLossStop)
                || tradesToday >= MaxTradesPerDay)
                dayLocked = true;

            if (!flat && DailyLossStop > 0
                && dayPnl + Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, Close[0]) <= -DailyLossStop)
            {
                ExitAll("Daily loss stop");
                dayLocked = true;
            }

            // ───── Time exit: cancel setups, flatten ─────
            if (inFlat)
            {
                longArmed = false;
                shortArmed = false;
                orReady = false;
                if (!flat)
                    ExitAll("Time exit");
            }

            // ───── Breakout detection (arms a retest order) ─────
            bool canArm = orReady && inEntry && !dayLocked && flat && widthOk;
            bool emaUp = ema15[0] > ema15[1];
            bool emaDown = ema15[0] < ema15[1];
            bool longBias = (!UseVwap || Close[0] > vwap) && (!UseEma || emaUp);
            bool shortBias = (!UseVwap || Close[0] < vwap) && (!UseEma || emaDown);

            if (canArm && !longArmed && longBias && Close[0] > orHigh + BreakoutTicks * TickSize)
            {
                longArmed = true;
                shortArmed = false;
                armedBar = CurrentBar;
                tradeCounted = false;
                tradeEvaluated = false;
                Draw.ArrowUp(this, "LA" + CurrentBar, false, 0, Low[0] - 4 * TickSize, Brushes.LimeGreen);
            }
            else if (canArm && !shortArmed && shortBias && Close[0] < orLow - BreakoutTicks * TickSize)
            {
                shortArmed = true;
                longArmed = false;
                armedBar = CurrentBar;
                tradeCounted = false;
                tradeEvaluated = false;
                Draw.ArrowDown(this, "SA" + CurrentBar, false, 0, High[0] + 4 * TickSize, Brushes.Red);
            }

            // Retest window expired, session over, or day locked -> stop resubmitting
            // (managed limit orders not resubmitted on a bar are cancelled automatically)
            if ((longArmed || shortArmed) && flat
                && (CurrentBar - armedBar > RetestBars || !inEntry || dayLocked))
            {
                longArmed = false;
                shortArmed = false;
            }

            // ───── Orders (resubmitted every bar while armed and flat) ─────
            if (longArmed && flat)
                SubmitLong(orMid);
            else if (shortArmed && flat)
                SubmitShort(orMid);

            // ───── Plots ─────
            if (orReady || inOR)
            {
                Values[0][0] = orHigh;
                Values[1][0] = orLow;
                Values[2][0] = orMid;
            }
            Values[3][0] = vwap;
        }

        private void SubmitLong(double orMid)
        {
            double pointValue = Instrument.MasterInstrument.PointValue;   // MGC = 10
            double entry = Round(orHigh + RetestTicks * TickSize);
            double stopBase = StopMode == MgcStopPlacement.ORMidpoint ? orMid : orLow;
            double stop = Round(stopBase - StopTicks * TickSize);
            double risk = entry - stop;
            int qty = risk > 0 ? Math.Min(MaxContracts, (int)Math.Floor(RiskPerTrade / (risk * pointValue))) : 0;

            if (qty < 1)
            {
                longArmed = false;   // stop too wide for the risk budget: skip
                return;
            }

            int q1 = qty / 2;
            int q2 = qty - q1;

            if (q1 > 0)
            {
                SetStopLoss("L1", CalculationMode.Price, stop, false);
                SetProfitTarget("L1", CalculationMode.Price, Round(entry + Tp1R * risk));
                EnterLongLimit(0, false, q1, entry, "L1");
            }
            SetStopLoss("L2", CalculationMode.Price, stop, false);
            SetProfitTarget("L2", CalculationMode.Price, Round(entry + Tp2R * risk));
            EnterLongLimit(0, false, q2, entry, "L2");
        }

        private void SubmitShort(double orMid)
        {
            double pointValue = Instrument.MasterInstrument.PointValue;
            double entry = Round(orLow - RetestTicks * TickSize);
            double stopBase = StopMode == MgcStopPlacement.ORMidpoint ? orMid : orHigh;
            double stop = Round(stopBase + StopTicks * TickSize);
            double risk = stop - entry;
            int qty = risk > 0 ? Math.Min(MaxContracts, (int)Math.Floor(RiskPerTrade / (risk * pointValue))) : 0;

            if (qty < 1)
            {
                shortArmed = false;
                return;
            }

            int q1 = qty / 2;
            int q2 = qty - q1;

            if (q1 > 0)
            {
                SetStopLoss("S1", CalculationMode.Price, stop, false);
                SetProfitTarget("S1", CalculationMode.Price, Round(entry - Tp1R * risk));
                EnterShortLimit(0, false, q1, entry, "S1");
            }
            SetStopLoss("S2", CalculationMode.Price, stop, false);
            SetProfitTarget("S2", CalculationMode.Price, Round(entry - Tp2R * risk));
            EnterShortLimit(0, false, q2, entry, "S2");
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price,
            int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            Order order = execution.Order;
            if (order == null)
                return;

            // First entry fill of a setup: count the trade, disarm
            bool isEntry = order.Name == "L1" || order.Name == "L2" || order.Name == "S1" || order.Name == "S2";
            if (isEntry && !tradeCounted)
            {
                tradeCounted = true;
                tradeEvaluated = false;
                tradesToday++;
                cumAtEntry = CumProfit;
                longArmed = false;
                shortArmed = false;
            }

            // TP1 filled: move the runner's stop to breakeven
            if (order.Name == "Profit target" && order.OrderState == OrderState.Filled
                && Position.MarketPosition != MarketPosition.Flat)
            {
                if (order.FromEntrySignal == "L1")
                    SetStopLoss("L2", CalculationMode.Price, Position.AveragePrice, false);
                else if (order.FromEntrySignal == "S1")
                    SetStopLoss("S2", CalculationMode.Price, Position.AveragePrice, false);
            }
        }

        private void ExitAll(string reason)
        {
            if (Position.MarketPosition == MarketPosition.Long)
                ExitLong(reason, "");
            else if (Position.MarketPosition == MarketPosition.Short)
                ExitShort(reason, "");
        }

        private double Round(double price)
        {
            return Instrument.MasterInstrument.RoundToTickSize(price);
        }

        #region Properties
        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "OR start (HHMM, NY)", Order = 1, GroupName = "1. Sessions (New York time)")]
        public int OrStartTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "OR end / entries start (HHMM, NY)", Order = 2, GroupName = "1. Sessions (New York time)")]
        public int OrEndTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Last entry (HHMM, NY)", Order = 3, GroupName = "1. Sessions (New York time)")]
        public int EntryEndTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Force flat (HHMM, NY)", Order = 4, GroupName = "1. Sessions (New York time)")]
        public int FlatTime { get; set; }

        [NinjaScriptProperty]
        [Range(10, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 1, GroupName = "2. Risk (prop firm)")]
        public double RiskPerTrade { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "2. Risk (prop firm)")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", Order = 3, GroupName = "2. Risk (prop firm)")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Daily loss stop ($, 0 = off)", Order = 4, GroupName = "2. Risk (prop firm)")]
        public double DailyLossStop { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Daily profit cap ($, 0 = off)", Order = 5, GroupName = "2. Risk (prop firm)")]
        public double DailyProfitCap { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a win", Order = 6, GroupName = "2. Risk (prop firm)")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty]
        [Range(0, int.MaxValue)]
        [Display(Name = "Breakout close beyond OR (ticks)", Order = 1, GroupName = "3. Setup")]
        public int BreakoutTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, int.MaxValue)]
        [Display(Name = "Retest entry offset (ticks)", Order = 2, GroupName = "3. Setup")]
        public int RetestTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Bars allowed for the retest", Order = 3, GroupName = "3. Setup")]
        public int RetestBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop placement", Order = 4, GroupName = "3. Setup")]
        public MgcStopPlacement StopMode { get; set; }

        [NinjaScriptProperty]
        [Range(0, int.MaxValue)]
        [Display(Name = "Stop buffer (ticks)", Order = 5, GroupName = "3. Setup")]
        public int StopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.25, double.MaxValue)]
        [Display(Name = "TP1 (R): half off, stop to BE", Order = 6, GroupName = "3. Setup")]
        public double Tp1R { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, double.MaxValue)]
        [Display(Name = "TP2 (R): runner", Order = 7, GroupName = "3. Setup")]
        public double Tp2R { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade only on the VWAP side", Order = 1, GroupName = "4. Filters")]
        public bool UseVwap { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "15-min EMA slope must agree", Order = 2, GroupName = "4. Filters")]
        public bool UseEma { get; set; }

        [NinjaScriptProperty]
        [Range(5, int.MaxValue)]
        [Display(Name = "15-min EMA length", Order = 3, GroupName = "4. Filters")]
        public int EmaLength { get; set; }

        [NinjaScriptProperty]
        [Range(2, int.MaxValue)]
        [Display(Name = "Daily ATR length", Order = 4, GroupName = "4. Filters")]
        public int AtrLength { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Min OR width (x daily ATR)", Order = 5, GroupName = "4. Filters")]
        public double MinWidthAtr { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Max OR width (x daily ATR)", Order = 6, GroupName = "4. Filters")]
        public double MaxWidthAtr { get; set; }
        #endregion
    }
}
