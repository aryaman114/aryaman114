// =====================================================================================
//  AsiaLondonSweepMNQ  -  NinjaTrader 8 strategy
//
//  Model:
//    1. Asia session builds a range (high / low).
//    2. After Asia closes, wait for the London session to PURGE (sweep) one end of the range  [1-minute].
//    3. Wait for a 5-minute Market Structure Shift (MSS) back against the sweep               [5-minute].
//    4. Enter on a pullback into the FVG (50%) made by the move away from the sweep           [1-minute].
//       (Order Block, Breaker and Inverse FVG entries can be switched on.)
//    5. Target = the OPPOSITE end of the Asia range. Stop = beyond the latest 1-minute swing.
//
//  Run it on a 1-MINUTE MNQ chart. The strategy adds a 5-minute series itself for the MSS
//  and for the London FVG / IFVG / Breaker marks.
//  All session times are entered as HHMM in the time zone named by "Time zone id"
//  (default New York / Eastern). The strategy converts bar times itself, so your
//  NinjaTrader PC time zone does not matter.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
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

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum AslZoneSelection
    {
        Priority,   // FVG first; if no FVG is usable, the nearest Order Block / Breaker / IFVG that is present
        Nearest,    // zone closest to current price (highest fill probability)
        BestRR      // zone that gives the best reward:risk
    }

    public enum AslEntryLevel
    {
        Proximal,   // edge of the zone closest to price (fills most often)
        Midpoint    // 50% of the zone (consequent encroachment)
    }

    public enum AslStopMode
    {
        SwingPoint,     // beyond the latest 5m swing LOW (buy) / swing HIGH (sell) of the setup leg
        SweepExtreme,   // beyond the high/low made by the London purge
        ZoneDistal      // beyond the far edge of the entry zone (tighter)
    }

    public enum AslPdRange
    {
        SweepLeg,   // sweep extreme -> furthest point of the move away from it (the displacement leg)
        AsiaRange   // Asia high -> Asia low
    }

    public class AsiaLondonSweepMNQ : Strategy
    {
        #region Private types / fields

        private enum SetupState { Idle, BuildingAsia, WaitingSweep, WaitingMss, SeekingEntry, OrderWorking, InTrade, Done }
        private enum ZoneType { OrderBlock = 0, FVG = 1, Breaker = 2, IFVG = 3 }

        /// <summary>One timeframe: its bars and the fractal swings found on them.</summary>
        private class Tf
        {
            public int Index;                       // BarsInProgress index
            public Bars B;
            public readonly List<SwingPoint> Swings = new List<SwingPoint>();
            public double H(int i) { return B.GetHigh(i); }
            public double L(int i) { return B.GetLow(i); }
            public double O(int i) { return B.GetOpen(i); }
            public double C(int i) { return B.GetClose(i); }
        }

        private class SwingPoint
        {
            public int Bar;
            public double Price;
            public bool IsHigh;
        }

        private class Zone
        {
            public ZoneType Type;
            public double Top;
            public double Bottom;
            public int OriginBar;   // where the zone was created (for drawing)
            public int ValidFrom;   // first bar from which a touch counts as mitigation
            public double Entry;
            public double Stop;
            public double Target;
            public double RR;
            public int Qty;
            public int StopBar = -1; // bar of the swing used for the stop
            public double RiskPoints;
            public double RiskCurrency;
            public string Reject = "";  // why the zone cannot be traded (for the log / status panel)
            public bool RiskTooHigh;
            public bool Valid;
        }

        private const string LongSignal  = "ASL_Long";
        private const string ShortSignal = "ASL_Short";

        private TimeZoneInfo tradeTz;
        private TimeSpan tsAsiaStart, tsAsiaEnd, tsLondonStart, tsLondonEnd, tsMssStart, tsMssDeadline, tsOrderCancel, tsForceExit;

        private SetupState state = SetupState.Idle;
        private bool prevInAsia;
        private int cycleId = -1;

        private double asiaHigh, asiaLow;
        private int asiaStartBar, asiaEndBar;

        private int sweepDir;           // -1 = Asia HIGH purged (look for shorts), +1 = Asia LOW purged (look for longs)
        private DateTime sweepTime;
        private double sweepExtreme;
        private int sweepExtremeBar;    // 1m bar of the purge extreme
        private int sweepExtreme5Bar = -1; // 5m bar that contains the purge extreme

        private double mssLevel = double.NaN;
        private int refSwing5Bar = -1;  // 5m swing broken by the MSS
        private int refSwingBar = -1;   // 1m swing that launched the run into the sweep (for OB/Breaker/IFVG entries)
        private int mssBar = -1;        // 1m bar index when the 5m MSS closed
        private bool mssDrawPending;

        private Tf tf1;                 // primary series: 1 minute (sweep, entry, stop)
        private Tf tf5;                 // added series:   5 minute (MSS, London marks)
        private int asiaStart5Bar;

        private Order entryOrder;
        private bool pendingCancel;
        private Zone activeZone;
        private bool beMoved;

        private ATR atr;                // ATR(14) on the 5-minute series (MSS displacement filter)

        // premium / discount dealing range for the entry FVG
        private double pdHigh = double.NaN, pdLow = double.NaN;
        private int pdStartBar = -1;
        private string waitReason = ""; // why no entry has been placed yet (shown in the log and status panel)
        private string waitKey;         // reasons last printed, so the log only repeats when they change

        // London PD-array marking (first N of each type)
        private class MarkedZone
        {
            public string Name;
            public double Top, Bottom;
            public int StartBar;      // 5m bar where the box starts (FVG: candle 1, IFVG: inversion bar, Breaker: first candle of the run)
            public int EndBar = -1;   // 5m bar where it stops; -1 = still extending to the right
            public Brush Brush;
        }
        private class OpenFvg
        {
            public bool Bull;
            public double Top, Bottom;
            public int OriginBar;
            public MarkedZone Mark;   // set if this FVG was one of the marked ones
        }
        private readonly List<MarkedZone> londonMarks = new List<MarkedZone>();
        private readonly List<OpenFvg> openFvgs = new List<OpenFvg>();
        private readonly HashSet<int> brokenSwingBars = new HashSet<int>();
        private int fvgMarks, ifvgMarks, breakerMarks;

        // drawing / status
        private bool prevInLondon;
        private int orderBar = -1;
        private bool finalDrawn;
        private string lastOutcome = "-";
        private double entryFillPrice, exitPrice;
        private string exitName = "";
        private bool exitPending;

        #endregion

        #region OnStateChange

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "Asia range -> London purge -> 5m MSS -> OB/FVG/Breaker/IFVG entry -> opposite Asia extreme target.";
                Name = "AsiaLondonSweepMNQ";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.Infinite;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 0;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // Sessions (HHMM, in TimeZoneId)
                TimeZoneId = "Eastern Standard Time";
                AsiaStartTime = 2000;
                AsiaEndTime = 0;
                LondonStartTime = 200;
                LondonEndTime = 500;
                MssStartTime = 200;
                MssDeadlineTime = 500;
                OrderCancelTime = 500;
                UseForceExit = true;
                ForceExitTime = 700;
                InvalidateIfBrokenBeforeLondon = false;

                // Structure
                SwingStrength = 2;
                StructureLookbackBars = 36;
                SweepMinTicks = 1;
                MssRequireClose = true;
                MaxMinutesSweepToMss = 120;
                DisplacementAtrMult = 0.0;

                // Entry zones
                UseOrderBlock = true;
                UseFvg = true;
                UseBreaker = true;
                UseIfvg = true;
                ZoneSelection = AslZoneSelection.Priority;
                EntryLevel = AslEntryLevel.Midpoint;
                MinFvgTicks = 2;
                ObLookbackBars = 5;

                // Risk
                Contracts = 1;
                RiskPerTradeCurrency = 0;
                MaxContracts = 1;
                StopMode = AslStopMode.SwingPoint;
                StopBufferTicks = 4;
                TargetOffsetTicks = 0;
                MinRR = 1.5;
                UsePremiumDiscount = true;
                PdRange = AslPdRange.SweepLeg;
                MinStopTicks = 20;
                MaxStopTicks = 200;
                MaxRiskCurrency = 100;
                BreakevenAtR = 0;
                BreakevenOffsetTicks = 1;

                // Display
                ShowDrawings = true;
                MarkLondonPdArrays = true;
                LondonMarksPerType = 2;
                EnableLogging = true;
            }
            else if (State == State.Configure)
            {
                // 5-minute series for the MSS and the London marks (BarsInProgress = 1)
                AddDataSeries(BarsPeriodType.Minute, 5);
            }
            else if (State == State.DataLoaded)
            {
                try
                {
                    tradeTz = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
                }
                catch (Exception)
                {
                    tradeTz = Core.Globals.GeneralOptions.TimeZoneInfo;
                    Print(Name + ": time zone '" + TimeZoneId + "' not found - using NinjaTrader's time zone instead.");
                }

                tsAsiaStart   = Hhmm(AsiaStartTime);
                tsAsiaEnd     = Hhmm(AsiaEndTime);
                tsLondonStart = Hhmm(LondonStartTime);
                tsLondonEnd   = Hhmm(LondonEndTime);
                tsMssStart    = Hhmm(MssStartTime);
                tsMssDeadline = Hhmm(MssDeadlineTime);
                tsOrderCancel = Hhmm(OrderCancelTime);
                tsForceExit   = Hhmm(ForceExitTime);

                tf1 = new Tf { Index = 0, B = BarsArray[0] };
                tf5 = new Tf { Index = 1, B = BarsArray[1] };
                atr = ATR(BarsArray[1], 14);

                if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 1)
                    Print(Name + ": WARNING - this strategy is designed for a 1 minute chart (sweep + entry on 1m, MSS on 5m). Current: " + BarsPeriod);
            }
            else if (State == State.Realtime)
            {
                // hand the historical working order over to its live counterpart
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
            }
        }

        #endregion

        #region OnBarUpdate

        protected override void OnBarUpdate()
        {
            if (CurrentBars[0] < 2 * SwingStrength + 2 || CurrentBars[1] < 2 * SwingStrength + 2)
                return;

            if (BarsInProgress == 1)
            {
                OnFiveMinuteBar();
                return;
            }
            if (BarsInProgress != 0)
                return;

            // ===================== 1-minute bar =====================
            DetectSwings(tf1);

            TimeSpan t = ToTradeTz(Time[0]).TimeOfDay;
            bool inAsia = InWindow(t, tsAsiaStart, tsAsiaEnd);
            bool inLondon = InWindow(t, tsLondonStart, tsLondonEnd);

            // ---------- new cycle at the first Asia bar ----------
            if (inAsia && !prevInAsia)
                StartNewCycle();
            prevInAsia = inAsia;

            ManageOpenPosition(t);

            ProcessSetup(t, inAsia, inLondon);

            if (ShowDrawings)
            {
                DrawMss();
                DrawSessionMarkers(inLondon);
                DrawLondonMarks(inLondon);
                DrawCycle();
                DrawExitLabel();
                DrawStatus();
            }
            prevInLondon = inLondon;
        }

        /// <summary>5-minute bar: swings, the MSS check and the London marks.</summary>
        private void OnFiveMinuteBar()
        {
            DetectSwings(tf5);
            TimeSpan t5 = ToTradeTz(Times[1][0]).TimeOfDay;
            bool inLondon5 = InWindow(t5, tsLondonStart, tsLondonEnd);

            // the 5m MSS candle must close after the MSS start time (bar close-time stamped: 02:00-02:05 closes 02:05)
            if (state == SetupState.WaitingMss && Rel(t5) > Rel(tsMssStart))
                CheckMss();
            if (MarkLondonPdArrays && cycleId >= 0)
                UpdateLondonMarks(inLondon5);
        }

        /// <summary>
        /// 5-minute Market Structure Shift: a 5m candle closes through the 5m swing that launched the run
        /// into the sweep (short: the last swing LOW before the purge high; long: the last swing HIGH).
        /// </summary>
        private void CheckMss()
        {
            int i5 = CurrentBars[1];
            bool isShort = sweepDir < 0;

            // the 5m bar that holds the purge extreme (its high/low equals the 1m extreme tracked so far)
            if (isShort ? tf5.H(i5) >= sweepExtreme : tf5.L(i5) <= sweepExtreme)
                sweepExtreme5Bar = i5;
            if (sweepExtreme5Bar < 0)
                return;

            int rb;
            double lvl = FindReferenceSwing(tf5, isShort, sweepExtreme5Bar, StructureLookbackBars, out rb);
            if (double.IsNaN(lvl))
                return;

            double px = MssRequireClose ? tf5.C(i5) : (isShort ? tf5.L(i5) : tf5.H(i5));
            bool broke = isShort ? px < lvl : px > lvl;
            if (!broke || !DisplacementOk(i5))
                return;

            mssLevel = lvl;
            refSwing5Bar = rb;
            mssBar = CurrentBars[0];
            mssDrawPending = true;
            state = SetupState.SeekingEntry;

            // 1m swing that launched the run into the sweep (used by the optional OB / Breaker / IFVG entries)
            int rb1;
            FindReferenceSwing(tf1, isShort, sweepExtremeBar, StructureLookbackBars * 5, out rb1);
            refSwingBar = rb1;

            Msg(string.Format("{0} 5m MSS through {1}  (purge extreme {2}) -> looking for 1m entry",
                isShort ? "Bearish" : "Bullish", lvl, sweepExtreme));
        }

        /// <summary>The setup state machine: Asia range -> London purge -> MSS -> entry.</summary>
        private void ProcessSetup(TimeSpan t, bool inAsia, bool inLondon)
        {
            // ---------- 1. build the Asia range ----------
            if (state == SetupState.BuildingAsia)
            {
                if (inAsia)
                {
                    asiaHigh = Math.Max(asiaHigh, High[0]);
                    asiaLow = Math.Min(asiaLow, Low[0]);
                    return;
                }

                asiaEndBar = CurrentBar - 1;
                state = SetupState.WaitingSweep;
                Msg(string.Format("Asia range locked  H={0}  L={1}  ({2} pts)", asiaHigh, asiaLow, asiaHigh - asiaLow));
            }

            // ---------- 2. wait for the London purge ----------
            if (state == SetupState.WaitingSweep)
            {
                if (!inLondon)
                {
                    if (Rel(t) <= Rel(tsLondonStart))
                    {
                        // between Asia close and London open
                        if (InvalidateIfBrokenBeforeLondon && (High[0] > asiaHigh || Low[0] < asiaLow))
                            EndCycle("Asia range broken before London opened");
                    }
                    else
                        EndCycle("No purge of the Asia range during London");
                    return;
                }

                double minSweep = SweepMinTicks * TickSize;
                bool highPurged = High[0] >= asiaHigh + minSweep;
                bool lowPurged = Low[0] <= asiaLow - minSweep;

                if (highPurged && lowPurged)
                {
                    EndCycle("Both Asia extremes purged in the same bar");
                    return;
                }

                if (highPurged || lowPurged)
                {
                    sweepDir = highPurged ? -1 : 1;
                    sweepTime = Time[0];
                    sweepExtreme = highPurged ? High[0] : Low[0];
                    sweepExtremeBar = CurrentBar;
                    sweepExtreme5Bar = -1;
                    state = SetupState.WaitingMss;
                    Msg(highPurged ? "Asia HIGH purged in London (1m) -> looking for bearish 5m MSS"
                                   : "Asia LOW purged in London (1m) -> looking for bullish 5m MSS");
                    if (ShowDrawings)
                    {
                        if (highPurged)
                        {
                            Draw.ArrowDown(this, DrawTag("sweep"), false, 0, High[0] + 4 * TickSize, Brushes.OrangeRed);
                            Draw.Text(this, DrawTag("sweeptxt"), "Asia High swept", 0, High[0] + 14 * TickSize, Brushes.OrangeRed);
                        }
                        else
                        {
                            Draw.ArrowUp(this, DrawTag("sweep"), false, 0, Low[0] - 4 * TickSize, Brushes.DodgerBlue);
                            Draw.Text(this, DrawTag("sweeptxt"), "Asia Low swept", 0, Low[0] - 14 * TickSize, Brushes.DodgerBlue);
                        }
                    }
                }
                else
                {
                    return;
                }
            }

            // ---------- 3. waiting for the 5m Market Structure Shift: keep tracking on 1m ----------
            if (state == SetupState.WaitingMss)
            {
                bool isShort = sweepDir < 0;

                // the other side of the range got taken -> target is gone
                if (isShort ? Low[0] < asiaLow : High[0] > asiaHigh)
                {
                    EndCycle("Opposite Asia extreme taken before MSS");
                    return;
                }

                // purge keeps extending -> track the new extreme
                if (isShort ? High[0] > sweepExtreme : Low[0] < sweepExtreme)
                {
                    sweepExtreme = isShort ? High[0] : Low[0];
                    sweepExtremeBar = CurrentBar;
                }

                // the MSS itself is checked on every 5-minute close (CheckMss)
                if ((Time[0] - sweepTime).TotalMinutes > MaxMinutesSweepToMss)
                    EndCycle("No 5m MSS within " + MaxMinutesSweepToMss + " minutes of the sweep");
                else if (Rel(t) > Rel(tsMssDeadline))
                    EndCycle("No 5m MSS before the MSS deadline");
                return;
            }

            // ---------- 4. find a PD array and place the limit order ----------
            if (state == SetupState.SeekingEntry)
            {
                TrySetupEntry(t);
            }
            else if (state == SetupState.OrderWorking)
            {
                ManageWorkingOrder(t);
            }
        }

        #endregion

        #region Entry logic

        private void TrySetupEntry(TimeSpan t)
        {
            bool isShort = sweepDir < 0;
            double target = isShort ? asiaLow + TargetOffsetTicks * TickSize : asiaHigh - TargetOffsetTicks * TickSize;

            if (Rel(t) >= Rel(tsOrderCancel))
            {
                EndCycle("No entry before the cancel time" + (waitReason.Length > 0 ? " - " + waitReason : ""));
                return;
            }
            if (isShort ? Low[0] <= target : High[0] >= target)
            {
                EndCycle("Target reached before an entry was available" + (waitReason.Length > 0 ? " - " + waitReason : ""));
                return;
            }
            if (CurrentBar > mssBar && (isShort ? High[0] > sweepExtreme : Low[0] < sweepExtreme))
            {
                EndCycle("Price exceeded the purge extreme after MSS - setup invalid");
                return;
            }
            if (Position.MarketPosition != MarketPosition.Flat)
                return;

            Zone tooRisky;
            Zone z = SelectZone(isShort, target, out tooRisky);
            if (z == null)
            {
                if (tooRisky != null)
                    EndCycle(string.Format("Risk too high - stop {0:0.00} pts = ${1:0.00} for {2} lot (max {3})",
                        tooRisky.RiskPoints, tooRisky.RiskCurrency, tooRisky.Qty, RiskLimitText()));
                return; // otherwise keep scanning on the next bars (new FVGs can still form)
            }

            string signal = isShort ? ShortSignal : LongSignal;
            SetStopLoss(signal, CalculationMode.Price, z.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, z.Target);

            activeZone = z;
            pendingCancel = false;
            beMoved = false;
            state = SetupState.OrderWorking;

            if (isShort)
                EnterShortLimit(0, true, z.Qty, z.Entry, ShortSignal);
            else
                EnterLongLimit(0, true, z.Qty, z.Entry, LongSignal);

            Msg(string.Format("{0} LIMIT x{1} @ {2} | SL {3} | TP {4} | RR {5:0.00} | zone {6} [{7} - {8}]",
                isShort ? "SELL" : "BUY", z.Qty, z.Entry, z.Stop, z.Target, z.RR, z.Type, z.Bottom, z.Top));

            orderBar = CurrentBar;
        }

        private void ManageWorkingOrder(TimeSpan t)
        {
            if (Position.MarketPosition != MarketPosition.Flat)
            {
                state = SetupState.InTrade;
                return;
            }
            if (activeZone == null)
                return;

            bool isShort = sweepDir < 0;

            if (Rel(t) >= Rel(tsOrderCancel))
                EndCycle("Order cancel time reached - entry not filled");
            else if (isShort ? Low[0] <= activeZone.Target : High[0] >= activeZone.Target)
                EndCycle("Target reached without filling the entry");
            else if (isShort ? High[0] >= activeZone.Stop : Low[0] <= activeZone.Stop)
                EndCycle("Stop level traded before entry fill - setup invalid");
            else if (UseFvg && activeZone.Type != ZoneType.FVG)
                MoveOrderToFvg(isShort);
        }

        /// <summary>
        /// The working order is on a fallback zone (OB / Breaker / IFVG). If a usable FVG in premium (sell) /
        /// discount (buy) has formed since, move the unfilled limit order to that FVG's 50%.
        /// </summary>
        private void MoveOrderToFvg(bool isShort)
        {
            Zone tooRisky;
            Zone z = SelectZone(isShort, activeZone.Target, out tooRisky, false);
            if (z == null || z.Type != ZoneType.FVG)
                return;

            string signal = isShort ? ShortSignal : LongSignal;
            SetStopLoss(signal, CalculationMode.Price, z.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, z.Target);
            // same signal name + new price = NinjaTrader changes the working limit order
            if (isShort)
                EnterShortLimit(0, true, z.Qty, z.Entry, ShortSignal);
            else
                EnterLongLimit(0, true, z.Qty, z.Entry, LongSignal);

            Msg(string.Format("Order moved from {0} to FVG: {1} LIMIT x{2} @ {3} | SL {4} | TP {5} | RR {6:0.00} | zone [{7} - {8}]",
                activeZone.Type, isShort ? "SELL" : "BUY", z.Qty, z.Entry, z.Stop, z.Target, z.RR, z.Bottom, z.Top));
            activeZone = z;
            orderBar = CurrentBar;
        }

        private Zone SelectZone(bool isShort, double target, out Zone riskTooHigh, bool report = true)
        {
            riskTooHigh = null;
            UpdateDealingRange(isShort);
            List<Zone> candidates = ScanZones(isShort);
            foreach (Zone z in candidates)
                z.Valid = BuildPlan(z, isShort, target);

            // pick the preferred zone among the tradable ones AND the ones rejected only for risk:
            // if the preferred zone is too risky the setup is skipped - a deeper zone is NOT used instead
            List<Zone> pool = candidates.Where(z => z.Valid || z.RiskTooHigh).ToList();
            if (pool.Count == 0)
            {
                if (!report)
                    return null;
                if (candidates.Count == 0)
                {
                    SetWaitReason("no 1m FVG / OB / breaker / IFVG since the sweep yet", "");
                    return null;
                }
                var groups = candidates.GroupBy(z => z.Reject).OrderByDescending(g => g.Count()).ToList();
                var parts = new List<string>();
                foreach (var g in groups)
                {
                    string part = g.Count() + " " + g.Key;
                    if (g.Key == "R:R too low")
                        part += string.Format(" (best {0:0.0}, min {1:0.0})", g.Max(z => z.RR), MinRR);
                    else if (g.Key == "in discount" || g.Key == "in premium")
                        part += " (EQ " + FormatPrice(RoundTick((pdHigh + pdLow) / 2.0)) + ")";
                    parts.Add(part);
                }
                string kinds = string.Join(" ", candidates.GroupBy(z => z.Type).OrderBy(g => (int)g.Key).Select(g => g.Count() + " " + ZoneName(g.Key)));
                SetWaitReason(kinds + " - none usable: " + string.Join(", ", parts),
                    string.Join("|", groups.Select(g => g.Key).OrderBy(k => k)));
                return null;
            }

            Zone pick;
            switch (ZoneSelection)
            {
                case AslZoneSelection.Nearest:
                    pick = pool.OrderBy(z => Math.Abs(z.Entry - Close[0])).First();
                    break;
                case AslZoneSelection.BestRR:
                    pick = pool.Where(z => z.Valid).OrderByDescending(z => z.RR).FirstOrDefault()
                           ?? pool.OrderBy(z => Math.Abs(z.Entry - Close[0])).First();
                    break;
                default:
                    // FVG first (nearest one); only if no FVG is usable, the nearest OB / Breaker / IFVG that is present
                    pick = pool.OrderBy(z => z.Type == ZoneType.FVG ? 0 : 1).ThenBy(z => Math.Abs(z.Entry - Close[0])).First();
                    break;
            }

            if (pick.RiskTooHigh)
            {
                riskTooHigh = pick;
                return null;
            }
            return pick;
        }

        private static string ZoneName(ZoneType t)
        {
            switch (t)
            {
                case ZoneType.OrderBlock: return "OB";
                case ZoneType.Breaker: return "Breaker";
                case ZoneType.IFVG: return "IFVG";
                default: return "FVG";
            }
        }

        /// <summary>Remembers why no entry was placed yet; printed to the Output window when it changes.</summary>
        private void SetWaitReason(string r, string key)
        {
            waitReason = r;
            if (key == waitKey && waitKey != null)
                return;
            waitKey = key;
            Msg("Waiting for entry - " + r);
        }

        /// <summary>
        /// Dealing range used for premium / discount.
        /// SweepLeg (default): SELL = sweep high -> lowest low made since the sweep; BUY = sweep low -> highest
        /// high since the sweep. It grows while price keeps running away from the sweep, and is frozen once
        /// the order is placed. AsiaRange: Asia high -> Asia low.
        /// </summary>
        private void UpdateDealingRange(bool isShort)
        {
            if (PdRange == AslPdRange.AsiaRange)
            {
                pdHigh = asiaHigh;
                pdLow = asiaLow;
                pdStartBar = asiaStartBar;
                return;
            }
            double far = isShort ? double.MaxValue : double.MinValue;
            for (int j = sweepExtremeBar; j <= CurrentBar; j++)
                far = isShort ? Math.Min(far, L(j)) : Math.Max(far, H(j));
            pdHigh = isShort ? sweepExtreme : far;
            pdLow = isShort ? far : sweepExtreme;
            pdStartBar = sweepExtremeBar;
        }

        /// <summary>
        /// Finds every OB / FVG / Breaker / IFVG that belongs to this purge + MSS leg.
        /// For a SHORT (Asia high purged) all zones are bearish; for a LONG all are bullish.
        /// </summary>
        private List<Zone> ScanZones(bool isShort)
        {
            var zones = new List<Zone>();
            int ext = sweepExtremeBar;
            int minFvg = Math.Max(1, MinFvgTicks);

            // ---- Order Block: last opposite-coloured candle at / just before the purge extreme,
            //      that was then closed through by the displacement
            if (UseOrderBlock)
            {
                for (int k = ext; k >= Math.Max(0, ext - ObLookbackBars); k--)
                {
                    bool opposite = isShort ? C(k) > O(k) : C(k) < O(k);
                    if (!opposite)
                        continue;
                    int brk = FirstCloseBeyond(k + 1, isShort ? L(k) : H(k), isShort);
                    if (brk > 0)
                        zones.Add(new Zone { Type = ZoneType.OrderBlock, Top = H(k), Bottom = L(k), OriginBar = k, ValidFrom = brk + 1 });
                    break;
                }
            }

            // ---- Fair Value Gap created by the displacement away from the purge
            if (UseFvg)
            {
                for (int i = ext + 2; i <= CurrentBar; i++)
                {
                    double top = isShort ? L(i - 2) : L(i);
                    double bot = isShort ? H(i) : H(i - 2);
                    if (top - bot >= minFvg * TickSize)
                        zones.Add(new Zone { Type = ZoneType.FVG, Top = top, Bottom = bot, OriginBar = i - 2, ValidFrom = i + 1 });
                }
            }

            // ---- Breaker: the order block (run of continuation candles) that formed the swing broken by the MSS
            if (UseBreaker && refSwingBar >= 0)
            {
                for (int k = refSwingBar; k >= Math.Max(0, refSwingBar - 3); k--)
                {
                    bool candle = isShort ? C(k) < O(k) : C(k) > O(k);
                    if (!candle)
                        continue;
                    int start; double top, bottom;
                    CandleRun(tf1, k, isShort, out start, out top, out bottom);
                    int brk = FirstCloseBeyond(ext, isShort ? bottom : top, isShort);
                    if (brk > 0)
                        zones.Add(new Zone { Type = ZoneType.Breaker, Top = top, Bottom = bottom, OriginBar = start, ValidFrom = brk + 1 });
                    break;
                }
            }

            // ---- Inverse FVG: an FVG made on the run INTO the purge, later closed through
            if (UseIfvg)
            {
                int legStart = refSwingBar >= 0 ? refSwingBar : Math.Max(0, ext - StructureLookbackBars * 5);
                for (int i = Math.Max(2, legStart + 2); i <= ext; i++)
                {
                    double top = isShort ? L(i) : L(i - 2);
                    double bot = isShort ? H(i - 2) : H(i);
                    if (top - bot < minFvg * TickSize)
                        continue;
                    int inv = FirstCloseBeyond(i + 1, isShort ? bot : top, isShort);
                    if (inv > 0)
                        zones.Add(new Zone { Type = ZoneType.IFVG, Top = top, Bottom = bot, OriginBar = i - 2, ValidFrom = inv + 1 });
                }
            }

            return zones;
        }

        /// <summary>Computes entry / stop / target / size for a zone and checks that it is tradable.</summary>
        private bool BuildPlan(Zone z, bool isShort, double target)
        {
            z.RiskTooHigh = false;
            double proximal = isShort ? z.Bottom : z.Top;
            double distal = isShort ? z.Top : z.Bottom;
            double entry = EntryLevel == AslEntryLevel.Midpoint ? (z.Top + z.Bottom) / 2.0 : proximal;
            entry = RoundTick(entry);

            double buffer = StopBufferTicks * TickSize;
            double stop;
            int stopBar = sweepExtremeBar;
            if (StopMode == AslStopMode.SwingPoint)
                stop = SwingStop(isShort, entry, buffer, out stopBar);
            else if (StopMode == AslStopMode.SweepExtreme)
                stop = isShort ? sweepExtreme + buffer : sweepExtreme - buffer;
            else
            {
                stop = isShort ? distal + buffer : distal - buffer;
                stopBar = z.OriginBar;
            }
            stop = RoundTick(stop);
            double tgt = RoundTick(target);

            // geometry: price must still be on the right side of the entry, entry inside the purge leg
            if (isShort)
            {
                if (!(entry > Close[0])) { z.Reject = "price past entry"; return false; }
                if (!(stop > entry && tgt < entry && entry < sweepExtreme)) { z.Reject = "bad geometry"; return false; }
            }
            else
            {
                if (!(entry < Close[0])) { z.Reject = "price past entry"; return false; }
                if (!(stop < entry && tgt > entry && entry > sweepExtreme)) { z.Reject = "bad geometry"; return false; }
            }

            // premium / discount: SELL only from an FVG in premium (entry at or above 50% of the dealing range),
            // BUY only from an FVG in discount (entry at or below 50%). Zones in the wrong half are ignored.
            if (UsePremiumDiscount && !double.IsNaN(pdHigh))
            {
                double eq = RoundTick((pdHigh + pdLow) / 2.0);
                if (isShort ? entry < eq : entry > eq)
                {
                    z.Reject = isShort ? "in discount" : "in premium";
                    return false;
                }
            }

            // zone must be unmitigated (price has not come back to the entry yet)
            for (int j = z.ValidFrom; j <= CurrentBar; j++)
            {
                if (isShort ? H(j) >= entry : L(j) <= entry)
                {
                    z.Reject = "already mitigated";
                    return false;
                }
            }

            double risk = Math.Abs(entry - stop);
            double reward = Math.Abs(tgt - entry);
            if (risk <= 0)
            {
                z.Reject = "no risk";
                return false;
            }
            double riskPerContract = risk * Instrument.MasterInstrument.PointValue;

            int qty = Contracts;
            if (RiskPerTradeCurrency > 0)
            {
                qty = Math.Min((int)Math.Floor(RiskPerTradeCurrency / riskPerContract), MaxContracts);
                qty = Math.Max(qty, 1); // the risk check below rejects the trade if even 1 lot is too much
            }

            double rr = reward / risk;
            if (rr < MinRR)
            {
                z.Reject = "R:R too low";
                z.RR = rr;
                return false;
            }
            if (MinStopTicks > 0 && risk / TickSize < MinStopTicks)
            {
                z.Reject = "stop < min stop";
                return false;
            }

            // a zone that passes everything else but whose stop is too far: the whole setup is skipped
            z.Entry = entry;
            z.Stop = stop;
            z.Qty = qty;
            z.RiskPoints = risk;
            z.RiskCurrency = riskPerContract * qty;
            if ((MaxStopTicks > 0 && risk / TickSize > MaxStopTicks)
                || (MaxRiskCurrency > 0 && z.RiskCurrency > MaxRiskCurrency)
                || (RiskPerTradeCurrency > 0 && riskPerContract > RiskPerTradeCurrency))
            {
                z.RiskTooHigh = true;
                z.Reject = "risk too high";
                return false;
            }

            z.Entry = entry;
            z.Stop = stop;
            z.Target = tgt;
            z.RR = rr;
            z.Qty = qty;
            z.StopBar = stopBar;
            return true;
        }

        /// <summary>
        /// Stop for StopMode.SwingPoint. BUY: just below the most recent confirmed 5m swing LOW
        /// that sits below the entry. SELL: just above the most recent confirmed swing HIGH above the entry.
        /// Only swings from the purge onward count (the purge low/high itself, or a later higher low /
        /// lower high). A swing closer than MinStopTicks is skipped in favour of an older one, and if
        /// none qualifies the purge extreme is used.
        /// </summary>
        private double SwingStop(bool isShort, double entry, double buffer, out int bar)
        {
            bar = sweepExtremeBar;
            for (int i = tf1.Swings.Count - 1; i >= 0; i--)
            {
                SwingPoint sw = tf1.Swings[i];
                if (sw.Bar < sweepExtremeBar)
                    break;
                if (sw.IsHigh != isShort)
                    continue; // sells use swing highs, buys use swing lows

                double st = isShort ? sw.Price + buffer : sw.Price - buffer;
                if (isShort ? st <= entry : st >= entry)
                    continue;
                if (Math.Abs(st - entry) < MinStopTicks * TickSize)
                    continue;
                bar = sw.Bar;
                return st;
            }
            return isShort ? sweepExtreme + buffer : sweepExtreme - buffer;
        }

        #endregion

        #region Position management

        private void ManageOpenPosition(TimeSpan t)
        {
            if (Position.MarketPosition == MarketPosition.Flat)
                return;

            if (UseForceExit && Rel(t) >= Rel(tsForceExit))
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("ASL_TimeExit", LongSignal);
                else
                    ExitShort("ASL_TimeExit", ShortSignal);
                Msg("Force exit time reached - flattening");
                return;
            }

            if (BreakevenAtR > 0 && !beMoved && activeZone != null)
            {
                double entry = Position.AveragePrice;
                double risk = Math.Abs(entry - activeZone.Stop);
                double off = BreakevenOffsetTicks * TickSize;

                if (Position.MarketPosition == MarketPosition.Long
                    && High[0] >= entry + BreakevenAtR * risk && Close[0] > entry + off)
                {
                    SetStopLoss(LongSignal, CalculationMode.Price, entry + off, false);
                    beMoved = true;
                    Msg("Stop moved to breakeven");
                }
                else if (Position.MarketPosition == MarketPosition.Short
                    && Low[0] <= entry - BreakevenAtR * risk && Close[0] < entry - off)
                {
                    SetStopLoss(ShortSignal, CalculationMode.Price, entry - off, false);
                    beMoved = true;
                    Msg("Stop moved to breakeven");
                }
            }
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (order.Name != LongSignal && order.Name != ShortSignal)
                return;

            entryOrder = order;

            if (pendingCancel && (orderState == OrderState.Working || orderState == OrderState.Accepted || orderState == OrderState.PartFilled))
                CancelOrder(order);

            if (orderState == OrderState.Filled || orderState == OrderState.PartFilled)
            {
                if (state != SetupState.InTrade)
                {
                    state = SetupState.InTrade;
                    beMoved = false;
                    Msg("Entry filled @ " + averageFillPrice);
                }
            }

            if (orderState == OrderState.Filled || orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                entryOrder = null;
                pendingCancel = false;
                if (orderState != OrderState.Filled && state == SetupState.OrderWorking)
                    state = SetupState.Done;
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null)
                return;
            string n = execution.Order.Name;
            if (n == LongSignal || n == ShortSignal)
                entryFillPrice = price;
            else
            {
                exitPrice = price;
                exitName = n;
            }
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            if (marketPosition == MarketPosition.Flat && state == SetupState.InTrade)
            {
                state = SetupState.Done;
                exitPending = true;
                Msg("Position closed - done for this session");
            }
        }

        #endregion

        #region Cycle helpers

        private void StartNewCycle()
        {
            if (entryOrder != null)
                CancelWorkingEntry();

            cycleId = CurrentBar;
            state = SetupState.BuildingAsia;
            asiaHigh = High[0];
            asiaLow = Low[0];
            asiaStartBar = CurrentBar;
            asiaStart5Bar = CurrentBars[1] + 1;   // first 5m bar of the cycle
            asiaEndBar = CurrentBar;
            sweepDir = 0;
            sweepExtreme = 0;
            sweepExtremeBar = -1;
            pdHigh = pdLow = double.NaN;
            pdStartBar = -1;
            waitReason = "";
            waitKey = null;
            sweepExtreme5Bar = -1;
            refSwing5Bar = -1;
            mssDrawPending = false;
            mssLevel = double.NaN;
            refSwingBar = -1;
            mssBar = -1;
            activeZone = null;
            pendingCancel = false;
            beMoved = false;
            orderBar = -1;
            finalDrawn = false;
            londonMarks.Clear();
            openFvgs.Clear();
            brokenSwingBars.Clear();
            fvgMarks = ifvgMarks = breakerMarks = 0;
            exitPending = false;
            lastOutcome = "-";
        }

        private void EndCycle(string reason)
        {
            if (entryOrder != null || state == SetupState.OrderWorking)
                CancelWorkingEntry();
            bool wasInTrade = state == SetupState.InTrade;
            if (!wasInTrade)
                state = SetupState.Done;
            Msg("Setup ended: " + reason);
            if (!wasInTrade)
            {
                lastOutcome = "No trade: " + reason;
                if (ShowDrawings)
                    Draw.Text(this, DrawTag("end"), "No trade: " + reason, 0, Math.Max(High[0], asiaHigh) + 20 * TickSize, Brushes.Gray);
            }
        }

        private void CancelWorkingEntry()
        {
            pendingCancel = true; // covers the case where the order is not acknowledged yet (real-time)
            if (entryOrder != null)
                CancelOrder(entryOrder);
        }

        private void DrawSessionMarkers(bool inLondon)
        {
            if (CurrentBar < 1 || cycleId < 0)
                return;
            double y = Math.Max(High[1], asiaHigh) + 30 * TickSize;
            if (inLondon && !prevInLondon)
            {
                Draw.VerticalLine(this, DrawTag("lonopen"), 1, Brushes.SteelBlue, DashStyleHelper.Dot, 1);
                Draw.Text(this, DrawTag("lonopentxt"), "London open", 1, y, Brushes.SteelBlue);
            }
            else if (!inLondon && prevInLondon)
            {
                Draw.VerticalLine(this, DrawTag("lonclose"), 1, Brushes.SteelBlue, DashStyleHelper.Dot, 1);
                Draw.Text(this, DrawTag("lonclosetxt"), "London close", 1, y, Brushes.SteelBlue);
            }
        }

        /// <summary>
        /// Finds FVGs, inverse FVGs and breaker blocks that form during London (any direction) and
        /// keeps only the first N of each type (default 2) for drawing.
        /// </summary>
        private void UpdateLondonMarks(bool inLondon)
        {
            Tf t = tf5;
            int i = CurrentBars[1];
            double minGap = Math.Max(1, MinFvgTicks) * TickSize;
            int n = LondonMarksPerType;

            // --- inverse FVG: an open FVG (formed since Asia open) closed through during London
            for (int k = openFvgs.Count - 1; k >= 0; k--)
            {
                OpenFvg f = openFvgs[k];
                bool inverted = f.Bull ? t.C(i) < f.Bottom : t.C(i) > f.Top;
                if (!inverted)
                    continue;
                openFvgs.RemoveAt(k);
                if (f.Mark != null)
                    f.Mark.EndBar = i; // the FVG box stops where it was closed through
                if (inLondon && ifvgMarks < n)
                {
                    ifvgMarks++;
                    londonMarks.Add(new MarkedZone { Name = string.Format("IFVG {0} ({1})", ifvgMarks, f.Bull ? "bear" : "bull"),
                        Top = f.Top, Bottom = f.Bottom, StartBar = i, Brush = Brushes.Orange });
                }
            }

            // --- FVG made by the last three candles
            if (i >= 2)
            {
                OpenFvg f = null;
                if (t.L(i) - t.H(i - 2) >= minGap)
                    f = new OpenFvg { Bull = true, Top = t.L(i), Bottom = t.H(i - 2), OriginBar = i - 2 };
                else if (t.L(i - 2) - t.H(i) >= minGap)
                    f = new OpenFvg { Bull = false, Top = t.L(i - 2), Bottom = t.H(i), OriginBar = i - 2 };
                if (f != null)
                {
                    openFvgs.Add(f);
                    if (inLondon && fvgMarks < n)
                    {
                        fvgMarks++;
                        f.Mark = new MarkedZone { Name = string.Format("FVG {0} ({1})", fvgMarks, f.Bull ? "bull" : "bear"),
                            Top = f.Top, Bottom = f.Bottom, StartBar = f.OriginBar, Brush = f.Bull ? Brushes.LimeGreen : Brushes.Red };
                        londonMarks.Add(f.Mark);
                    }
                }
            }

            // --- breaker block (ICT): a failed order block after a liquidity sweep
            //   BEARISH: swing high -> swing LOW -> price runs ABOVE that swing high (sweep)
            //            -> a candle CLOSES BELOW the swing low.
            //            Breaker = last DOWN-close candle at that swing low (the bullish OB that failed).
            //   BULLISH: swing low -> swing HIGH -> price runs BELOW that swing low (sweep)
            //            -> a candle CLOSES ABOVE the swing high.
            //            Breaker = last UP-close candle at that swing high (the bearish OB that failed).
            foreach (SwingPoint sw in t.Swings)
            {
                if (sw.Bar < asiaStart5Bar || sw.Bar >= i || brokenSwingBars.Contains(sw.Bar))
                    continue;

                // first close through the swing (swings confirm a few bars late, so scan from the swing)
                int brk = -1;
                for (int j = sw.Bar + 1; j <= i && brk < 0; j++)
                    if (sw.IsHigh ? t.C(j) > sw.Price : t.C(j) < sw.Price)
                        brk = j;
                if (brk < 0)
                    continue;
                brokenSwingBars.Add(sw.Bar);
                if (!inLondon || breakerMarks >= n)
                    continue;
                if (brk - sw.Bar > StructureLookbackBars)
                    continue; // stale swing - not part of the current structure

                // the opposite swing before it must have been swept BEFORE the break
                SwingPoint prior = t.Swings.LastOrDefault(p => p.IsHigh != sw.IsHigh && p.Bar < sw.Bar);
                if (prior == null)
                    continue;
                bool swept = false;
                for (int j = sw.Bar + 1; j < brk && !swept; j++)
                    swept = sw.IsHigh ? t.L(j) < prior.Price : t.H(j) > prior.Price;
                if (!swept)
                    continue;

                // breaker = the uninterrupted run of continuation candles into the broken swing
                for (int k = sw.Bar; k >= Math.Max(0, sw.Bar - 3); k--)
                {
                    bool candle = sw.IsHigh ? t.C(k) > t.O(k) : t.C(k) < t.O(k);
                    if (!candle)
                        continue;
                    int start; double top, bottom;
                    CandleRun(t, k, !sw.IsHigh, out start, out top, out bottom);
                    breakerMarks++;
                    londonMarks.Add(new MarkedZone { Name = string.Format("Breaker {0} ({1})", breakerMarks, sw.IsHigh ? "bull" : "bear"),
                        Top = top, Bottom = bottom, StartBar = start, Brush = Brushes.DeepSkyBlue });
                    break;
                }
            }

            if (openFvgs.Count > 300)
                openFvgs.RemoveRange(0, openFvgs.Count - 300);
        }

        /// <summary>Draws the marked London zones, extending them to the right until London closes.</summary>
        private void DrawLondonMarks(bool inLondon)
        {
            if (!MarkLondonPdArrays || londonMarks.Count == 0)
                return;
            if (!inLondon && !prevInLondon)
                return; // frozen after London close
            foreach (MarkedZone m in londonMarks)
            {
                string tag = DrawTag("lm_" + m.Name);
                int ago = CurrentBar - FirstMinuteOf5(m.StartBar);
                int endAgo = m.EndBar >= 0 ? Math.Max(0, CurrentBar - LastMinuteOf5(m.EndBar)) : 0;
                Draw.Rectangle(this, tag, false, ago, m.Top, endAgo, m.Bottom, m.Brush, m.Brush, 15);
                Draw.Text(this, tag + "_t", m.Name, ago, m.Top + 3 * TickSize, m.Brush);
            }
        }

        /// <summary>Draws the 5m MSS level on the 1m chart (from the broken 5m swing to the MSS close).</summary>
        private void DrawMss()
        {
            if (!mssDrawPending || refSwing5Bar < 0)
                return;
            mssDrawPending = false;
            bool isShort = sweepDir < 0;
            int from = MinuteOfPrice(refSwing5Bar, mssLevel, !isShort);
            int startAgo = CurrentBar - from;
            int endAgo = Math.Max(0, CurrentBar - mssBar);
            Draw.Line(this, DrawTag("mss"), false, startAgo, mssLevel, endAgo, mssLevel, Brushes.Gold, DashStyleHelper.Solid, 2);
            Draw.Text(this, DrawTag("msstxt"), "5m MSS " + FormatPrice(mssLevel), startAgo, mssLevel + (isShort ? -1 : 1) * 6 * TickSize, Brushes.Gold);
            Draw.Dot(this, DrawTag("mssswing"), false, startAgo, mssLevel, Brushes.Gold);
        }

        /// <summary>Redraws the cycle's objects so they extend to the current bar; frozen once the cycle is done.</summary>
        private void DrawCycle()
        {
            if (cycleId < 0 || state == SetupState.Idle)
                return;
            if (state == SetupState.Done)
            {
                if (finalDrawn)
                    return;
                finalDrawn = true; // one last extension on the bar the cycle ended
            }

            int startAgo = CurrentBar - asiaStartBar;
            bool building = state == SetupState.BuildingAsia;
            int endAgo = building ? 0 : CurrentBar - asiaEndBar;

            // Asia range box + label
            Draw.Rectangle(this, DrawTag("asia"), false, startAgo, asiaHigh, endAgo, asiaLow, Brushes.SlateGray, Brushes.SlateGray, 12);
            Draw.Text(this, DrawTag("asiatxt"),
                string.Format("ASIA  H {0}  L {1}  ({2:0.00} pts)", FormatPrice(asiaHigh), FormatPrice(asiaLow), asiaHigh - asiaLow),
                startAgo, asiaHigh + 10 * TickSize, Brushes.SlateGray);
            if (building)
                return;

            // Asia high / low extended to the right
            Draw.Line(this, DrawTag("ah"), false, startAgo, asiaHigh, 0, asiaHigh, Brushes.OrangeRed, DashStyleHelper.Dash, 1);
            Draw.Line(this, DrawTag("al"), false, startAgo, asiaLow, 0, asiaLow, Brushes.DodgerBlue, DashStyleHelper.Dash, 1);
            Draw.Text(this, DrawTag("ahtxt"), "Asia High " + FormatPrice(asiaHigh), 0, asiaHigh + 4 * TickSize, Brushes.OrangeRed);
            Draw.Text(this, DrawTag("altxt"), "Asia Low " + FormatPrice(asiaLow), 0, asiaLow - 4 * TickSize, Brushes.DodgerBlue);

            DrawPremiumDiscount();

            if (activeZone == null || orderBar < 0)
                return;

            Zone z = activeZone;
            bool isShort = sweepDir < 0;
            int zAgo = CurrentBar - z.OriginBar;
            int oAgo = CurrentBar - orderBar;

            // entry zone + its 50% line
            Draw.Rectangle(this, DrawTag("zone"), false, zAgo, z.Top, 0, z.Bottom, Brushes.MediumPurple, Brushes.MediumPurple, 30);
            double mid = (z.Top + z.Bottom) / 2.0;
            Draw.Line(this, DrawTag("zonemid"), false, zAgo, mid, 0, mid, Brushes.MediumPurple, DashStyleHelper.Dash, 1);
            Draw.Text(this, DrawTag("zonetxt"), z.Type + (EntryLevel == AslEntryLevel.Midpoint ? " (entry 50%)" : " (entry edge)"),
                zAgo, isShort ? z.Top + 6 * TickSize : z.Bottom - 6 * TickSize, Brushes.MediumPurple);

            // swing used for the stop
            if (z.StopBar >= 0)
            {
                double swingPx = isShort ? H(z.StopBar) : L(z.StopBar);
                Draw.Diamond(this, DrawTag("stopswing"), false, CurrentBar - z.StopBar, swingPx, Brushes.Red);
            }

            // entry / stop / target lines with labels at the right edge
            string side = isShort ? "SELL" : "BUY";
            Draw.Line(this, DrawTag("entry"), false, oAgo, z.Entry, 0, z.Entry, Brushes.DodgerBlue, DashStyleHelper.Solid, 2);
            Draw.Line(this, DrawTag("sl"), false, oAgo, z.Stop, 0, z.Stop, Brushes.Red, DashStyleHelper.Solid, 2);
            Draw.Line(this, DrawTag("tp"), false, oAgo, z.Target, 0, z.Target, Brushes.LimeGreen, DashStyleHelper.Solid, 2);
            Draw.Text(this, DrawTag("entrytxt"), string.Format("{0} {1} lot @ {2}", side, z.Qty, FormatPrice(z.Entry)), 0, z.Entry, Brushes.DodgerBlue);
            Draw.Text(this, DrawTag("sltxt"), string.Format("SL {0}  (-{1:0.00} pts)", FormatPrice(z.Stop), Math.Abs(z.Entry - z.Stop)), 0, z.Stop, Brushes.Red);
            Draw.Text(this, DrawTag("tptxt"), string.Format("TP {0}  (+{1:0.00} pts, RR {2:0.0})", FormatPrice(z.Target), Math.Abs(z.Target - z.Entry), z.RR), 0, z.Target, Brushes.LimeGreen);
        }

        /// <summary>Premium (red) and discount (green) halves of the dealing range, with the 50% line.</summary>
        private void DrawPremiumDiscount()
        {
            if (!UsePremiumDiscount || mssBar < 0 || pdStartBar < 0 || double.IsNaN(pdHigh) || pdHigh <= pdLow)
                return;
            bool isShort = sweepDir < 0;
            double eq = RoundTick((pdHigh + pdLow) / 2.0);
            int sAgo = CurrentBar - pdStartBar;

            Draw.Rectangle(this, DrawTag("prem"), false, sAgo, pdHigh, 0, eq, Brushes.Transparent, Brushes.IndianRed, isShort ? 14 : 6);
            Draw.Rectangle(this, DrawTag("disc"), false, sAgo, eq, 0, pdLow, Brushes.Transparent, Brushes.SeaGreen, isShort ? 6 : 14);
            Draw.Line(this, DrawTag("eq"), false, sAgo, eq, 0, eq, Brushes.Gold, DashStyleHelper.DashDot, 1);
            Draw.Text(this, DrawTag("eqtxt"), "EQ 50% " + FormatPrice(eq), sAgo, eq + 3 * TickSize, Brushes.Gold);
            Draw.Text(this, DrawTag("premtxt"), isShort ? "PREMIUM - sell FVG here" : "Premium", sAgo, pdHigh - 6 * TickSize, Brushes.IndianRed);
            Draw.Text(this, DrawTag("disctxt"), isShort ? "Discount" : "DISCOUNT - buy FVG here", sAgo, pdLow + 6 * TickSize, Brushes.SeaGreen);
        }

        /// <summary>Writes the trade result on the bar where the position closed.</summary>
        private void DrawExitLabel()
        {
            if (!exitPending || activeZone == null)
                return;
            exitPending = false;

            bool isShort = sweepDir < 0;
            double pts = isShort ? entryFillPrice - exitPrice : exitPrice - entryFillPrice;
            string kind = exitName.IndexOf("Profit", StringComparison.OrdinalIgnoreCase) >= 0 ? "TP hit"
                        : exitName.IndexOf("Stop", StringComparison.OrdinalIgnoreCase) >= 0 ? "SL hit"
                        : exitName;
            lastOutcome = string.Format("{0}  {1}{2:0.00} pts", kind, pts >= 0 ? "+" : "", pts);
            double y = isShort ? Low[0] - 16 * TickSize : High[0] + 16 * TickSize;
            Draw.Text(this, DrawTag("result"), lastOutcome, 0, y, pts >= 0 ? Brushes.LimeGreen : Brushes.Red);
        }

        /// <summary>Status panel in the top-left corner of the chart.</summary>
        private void DrawStatus()
        {
            string st;
            switch (state)
            {
                case SetupState.BuildingAsia: st = "Building Asia range"; break;
                case SetupState.WaitingSweep: st = "Waiting for London sweep"; break;
                case SetupState.WaitingMss:   st = "1m sweep done - waiting for 5m MSS"; break;
                case SetupState.SeekingEntry: st = "5m MSS done - waiting for 1m entry"; break;
                case SetupState.OrderWorking: st = "Limit order working"; break;
                case SetupState.InTrade:      st = "IN TRADE"; break;
                case SetupState.Done:         st = "Done for today"; break;
                default:                      st = "Waiting for Asia session"; break;
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("AsiaLondonSweep  |  " + st);
            if (cycleId >= 0 && state != SetupState.Idle)
                sb.AppendLine(string.Format("Asia  H {0}   L {1}   ({2:0.00} pts)", FormatPrice(asiaHigh), FormatPrice(asiaLow), asiaHigh - asiaLow));
            if (sweepDir != 0)
                sb.AppendLine(string.Format("Bias  {0}   (swept {1})", sweepDir < 0 ? "SELL - Asia High swept" : "BUY - Asia Low swept", FormatPrice(sweepExtreme)));
            if (mssBar >= 0)
                sb.AppendLine("5m MSS " + FormatPrice(mssLevel));
            if (UsePremiumDiscount && mssBar >= 0 && !double.IsNaN(pdHigh))
                sb.AppendLine(string.Format("Range {0} - {1}   EQ {2}   ({3})", FormatPrice(pdHigh), FormatPrice(pdLow),
                    FormatPrice(RoundTick((pdHigh + pdLow) / 2.0)), sweepDir < 0 ? "sell in premium only" : "buy in discount only"));
            if (state == SetupState.SeekingEntry && waitReason.Length > 0)
                sb.AppendLine("Waiting: " + waitReason);
            if (activeZone != null && orderBar >= 0)
                sb.AppendLine(string.Format("{0} {1} lot  Entry {2}  SL {3}  TP {4}  RR {5:0.0}",
                    sweepDir < 0 ? "SELL" : "BUY", activeZone.Qty, FormatPrice(activeZone.Entry), FormatPrice(activeZone.Stop),
                    FormatPrice(activeZone.Target), activeZone.RR));
            sb.Append("Last  " + lastOutcome);

            Draw.TextFixed(this, "ASL_status", sb.ToString(), TextPosition.TopLeft);
        }

        #endregion

        #region Structure helpers

        /// <summary>Fractal swing detection on one timeframe: a swing is confirmed SwingStrength bars after it prints.</summary>
        private void DetectSwings(Tf t)
        {
            int s = SwingStrength;
            int c = CurrentBars[t.Index] - s;
            if (c - s < 0)
                return;

            double h = t.H(c), l = t.L(c);
            bool isHigh = true, isLow = true;
            for (int k = 1; k <= s; k++)
            {
                if (!(h > t.H(c - k)) || !(h >= t.H(c + k))) isHigh = false;
                if (!(l < t.L(c - k)) || !(l <= t.L(c + k))) isLow = false;
            }
            if (isHigh) t.Swings.Add(new SwingPoint { Bar = c, Price = h, IsHigh = true });
            if (isLow) t.Swings.Add(new SwingPoint { Bar = c, Price = l, IsHigh = false });

            if (t.Swings.Count > 1000)
                t.Swings.RemoveRange(0, t.Swings.Count - 1000);
        }

        /// <summary>
        /// The structure point the MSS must break: for a short, the most recent swing LOW before the purge
        /// extreme (the low that launched the run into the Asia high); mirrored for longs.
        /// </summary>
        private double FindReferenceSwing(Tf t, bool isShort, int beforeBar, int lookback, out int bar)
        {
            bar = -1;
            for (int i = t.Swings.Count - 1; i >= 0; i--)
            {
                SwingPoint sw = t.Swings[i];
                if (sw.Bar >= beforeBar)
                    continue;
                if (beforeBar - sw.Bar > lookback)
                    break;
                if (isShort ? !sw.IsHigh : sw.IsHigh)
                {
                    bar = sw.Bar;
                    return sw.Price;
                }
            }

            // fallback: extreme of the few bars right before the purge extreme
            int from = Math.Max(0, beforeBar - (2 * SwingStrength + 1));
            if (from >= beforeBar)
                return double.NaN;
            double best = isShort ? double.MaxValue : double.MinValue;
            for (int j = from; j < beforeBar; j++)
            {
                if (isShort ? t.L(j) < best : t.H(j) > best)
                {
                    best = isShort ? t.L(j) : t.H(j);
                    bar = j;
                }
            }
            return best;
        }

        /// <summary>Optional: the 5m MSS candle's body must be at least DisplacementAtrMult x ATR(14, 5m).</summary>
        private bool DisplacementOk(int i5)
        {
            if (DisplacementAtrMult <= 0)
                return true;
            return Math.Abs(tf5.C(i5) - tf5.O(i5)) >= DisplacementAtrMult * atr[0];
        }

        // ---- mapping 5-minute bars onto the 1-minute chart ----
        private int PrimaryMinutes { get { return BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? Math.Max(1, BarsPeriod.Value) : 1; } }

        /// <summary>1m bar index of the first minute inside 5m bar i5.</summary>
        private int FirstMinuteOf5(int i5)
        {
            DateTime close5 = tf5.B.GetTime(i5);
            return Math.Min(CurrentBars[0], BarsArray[0].GetBar(close5.AddMinutes(-(5 - PrimaryMinutes))));
        }

        /// <summary>1m bar index of the last minute inside 5m bar i5 (closes at the same time).</summary>
        private int LastMinuteOf5(int i5)
        {
            return Math.Min(CurrentBars[0], BarsArray[0].GetBar(tf5.B.GetTime(i5)));
        }

        /// <summary>1m bar inside 5m bar i5 whose high (or low) equals price - where a 5m swing actually printed.</summary>
        private int MinuteOfPrice(int i5, double price, bool high)
        {
            int a = FirstMinuteOf5(i5), b = LastMinuteOf5(i5);
            for (int j = a; j <= b; j++)
                if (high ? H(j) >= price : L(j) <= price)
                    return j;
            return a;
        }

        /// <summary>
        /// Breaker zone = the run of consecutive same-colour (continuation) candles ending at bar k:
        /// down-close candles for a bearish breaker, up-close candles for a bullish one. The run stops at
        /// the first candle that is not the same colour (an opposite candle or a doji interrupts it).
        /// Zone = highest high to lowest low of the run.
        /// </summary>
        private void CandleRun(Tf t, int k, bool downClose, out int start, out double top, out double bottom)
        {
            start = k;
            top = t.H(k);
            bottom = t.L(k);
            for (int j = k - 1; j >= Math.Max(0, k - 9); j--) // at most 10 candles
            {
                bool same = downClose ? t.C(j) < t.O(j) : t.C(j) > t.O(j);
                if (!same)
                    break;
                start = j;
                top = Math.Max(top, t.H(j));
                bottom = Math.Min(bottom, t.L(j));
            }
        }

        /// <summary>First bar index >= from whose CLOSE is beyond level (below for shorts, above for longs).</summary>
        private int FirstCloseBeyond(int from, double level, bool below)
        {
            for (int j = Math.Max(0, from); j <= CurrentBars[0]; j++)
            {
                if (below ? C(j) < level : C(j) > level)
                    return j;
            }
            return -1;
        }

        #endregion

        #region Small utilities

        // 1-minute (primary series) prices by absolute bar index
        private double H(int i) { return BarsArray[0].GetHigh(i); }
        private double L(int i) { return BarsArray[0].GetLow(i); }
        private double O(int i) { return BarsArray[0].GetOpen(i); }
        private double C(int i) { return BarsArray[0].GetClose(i); }

        private double RoundTick(double price) { return Instrument.MasterInstrument.RoundToTickSize(price); }

        private string DrawTag(string what) { return "ASL_" + cycleId + "_" + what; }

        private string FormatPrice(double p) { return Instrument.MasterInstrument.FormatPrice(p); }

        private string RiskLimitText()
        {
            var parts = new List<string>();
            if (MaxStopTicks > 0) parts.Add(string.Format("{0:0.00} pts", MaxStopTicks * TickSize));
            if (MaxRiskCurrency > 0) parts.Add(string.Format("${0:0.00}", MaxRiskCurrency));
            if (RiskPerTradeCurrency > 0) parts.Add(string.Format("${0:0.00} per lot", RiskPerTradeCurrency));
            return parts.Count == 0 ? "none" : string.Join(" / ", parts);
        }

        private static TimeSpan Hhmm(int v)
        {
            int h = Math.Max(0, Math.Min(23, v / 100));
            int m = Math.Max(0, Math.Min(59, v % 100));
            return new TimeSpan(h, m, 0);
        }

        private DateTime ToTradeTz(DateTime barTime)
        {
            DateTime unspecified = DateTime.SpecifyKind(barTime, DateTimeKind.Unspecified);
            try
            {
                return TimeZoneInfo.ConvertTime(unspecified, Core.Globals.GeneralOptions.TimeZoneInfo, tradeTz);
            }
            catch (ArgumentException)
            {
                return barTime; // DST edge case - fall back to platform time
            }
        }

        /// <summary>Bar (close-time stamped) belongs to (start, end]; handles windows that cross midnight.</summary>
        private static bool InWindow(TimeSpan t, TimeSpan start, TimeSpan end)
        {
            if (start < end)
                return t > start && t <= end;
            return t > start || t <= end;
        }

        /// <summary>Minutes elapsed since Asia open, so times after midnight compare correctly within one cycle.</summary>
        private double Rel(TimeSpan t)
        {
            TimeSpan d = t - tsAsiaStart;
            if (d <= TimeSpan.Zero)
                d += TimeSpan.FromDays(1);
            return d.TotalMinutes;
        }

        private void Msg(string msg)
        {
            if (EnableLogging)
                Print(string.Format("{0:yyyy-MM-dd HH:mm}  [{1}]  {2}", Time[0], Name, msg));
        }

        #endregion

        #region Properties

        // ---------------- 1. Sessions ----------------
        [NinjaScriptProperty]
        [Display(Name = "Time zone id", Description = "Windows time zone the session times below are expressed in (DST handled automatically).", Order = 1, GroupName = "1. Sessions")]
        public string TimeZoneId { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia start (HHMM)", Order = 2, GroupName = "1. Sessions")]
        public int AsiaStartTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia end (HHMM)", Order = 3, GroupName = "1. Sessions")]
        public int AsiaEndTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London start (HHMM)", Order = 4, GroupName = "1. Sessions")]
        public int LondonStartTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London end (HHMM)", Description = "The purge must happen between London start and London end.", Order = 5, GroupName = "1. Sessions")]
        public int LondonEndTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "MSS start (HHMM)", Description = "The 5m MSS only counts from this time on.", Order = 6, GroupName = "1. Sessions")]
        public int MssStartTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "MSS deadline (HHMM)", Description = "Latest time the MSS may print.", Order = 7, GroupName = "1. Sessions")]
        public int MssDeadlineTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Cancel unfilled entry at (HHMM)", Order = 8, GroupName = "1. Sessions")]
        public int OrderCancelTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use force exit", Order = 9, GroupName = "1. Sessions")]
        public bool UseForceExit { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Force exit at (HHMM)", Order = 10, GroupName = "1. Sessions")]
        public int ForceExitTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Skip day if range broken before London", Order = 11, GroupName = "1. Sessions")]
        public bool InvalidateIfBrokenBeforeLondon { get; set; }

        // ---------------- 2. Structure ----------------
        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (bars each side, 1m and 5m)", Order = 1, GroupName = "2. Sweep (1m) / MSS (5m)")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(5, 300)]
        [Display(Name = "Structure lookback (5m bars)", Order = 2, GroupName = "2. Sweep (1m) / MSS (5m)")]
        public int StructureLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Min sweep beyond Asia (ticks, 1m)", Order = 3, GroupName = "2. Sweep (1m) / MSS (5m)")]
        public int SweepMinTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "5m MSS needs candle CLOSE beyond swing", Order = 4, GroupName = "2. Sweep (1m) / MSS (5m)")]
        public bool MssRequireClose { get; set; }

        [NinjaScriptProperty]
        [Range(1, 600)]
        [Display(Name = "Max minutes sweep -> 5m MSS", Order = 5, GroupName = "2. Sweep (1m) / MSS (5m)")]
        public int MaxMinutesSweepToMss { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10)]
        [Display(Name = "MSS displacement (body x ATR, 0 = off)", Order = 6, GroupName = "2. Sweep (1m) / MSS (5m)")]
        public double DisplacementAtrMult { get; set; }

        // ---------------- 3. Entry zones ----------------
        [NinjaScriptProperty]
        [Display(Name = "Use Order Block", Order = 1, GroupName = "3. Entry (1m)")]
        public bool UseOrderBlock { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use FVG", Order = 2, GroupName = "3. Entry (1m)")]
        public bool UseFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use Breaker Block", Order = 3, GroupName = "3. Entry (1m)")]
        public bool UseBreaker { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use Inverse FVG", Order = 4, GroupName = "3. Entry (1m)")]
        public bool UseIfvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Zone selection", Description = "Priority = FVG first; if no FVG is usable, the nearest OB / Breaker / IFVG that is present.", Order = 5, GroupName = "3. Entry (1m)")]
        public AslZoneSelection ZoneSelection { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry level", Order = 6, GroupName = "3. Entry (1m)")]
        public AslEntryLevel EntryLevel { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "Min FVG size (ticks)", Order = 7, GroupName = "3. Entry (1m)")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 30)]
        [Display(Name = "Order block lookback (1m bars)", Order = 8, GroupName = "3. Entry (1m)")]
        public int ObLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Premium / discount filter", Description = "SELL only from an FVG in premium (above 50% of the dealing range), BUY only from an FVG in discount (below 50%).", Order = 9, GroupName = "3. Entry (1m)")]
        public bool UsePremiumDiscount { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Premium / discount range", Description = "SweepLeg = sweep extreme to the far end of the move away from it. AsiaRange = Asia high to Asia low.", Order = 10, GroupName = "3. Entry (1m)")]
        public AslPdRange PdRange { get; set; }

        // ---------------- 4. Risk ----------------
        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Contracts (fixed)", Order = 1, GroupName = "4. Risk / Prop firm")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Risk per trade $ (0 = use fixed contracts)", Order = 2, GroupName = "4. Risk / Prop firm")]
        public double RiskPerTradeCurrency { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max contracts", Order = 3, GroupName = "4. Risk / Prop firm")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop placement", Description = "SwingPoint = below last swing low (buy) / above last swing high (sell).", Order = 4, GroupName = "4. Risk / Prop firm")]
        public AslStopMode StopMode { get; set; }

        [NinjaScriptProperty]
        [Range(0, 200)]
        [Display(Name = "Stop buffer (ticks)", Order = 5, GroupName = "4. Risk / Prop firm")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(-200, 200)]
        [Display(Name = "Target offset (ticks, + = before the level)", Order = 6, GroupName = "4. Risk / Prop firm")]
        public int TargetOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Min reward:risk", Order = 7, GroupName = "4. Risk / Prop firm")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 5000)]
        [Display(Name = "Min stop (ticks, 0 = off)", Description = "Swings closer than this to the entry are ignored for the stop.", Order = 8, GroupName = "4. Risk / Prop firm")]
        public int MinStopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 5000)]
        [Display(Name = "Max stop (ticks, 0 = off)", Description = "If the stop is further than this, the setup is skipped for the day.", Order = 9, GroupName = "4. Risk / Prop firm")]
        public int MaxStopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max risk $ per trade (0 = off)", Description = "If stop distance x lots x $/point is above this, the setup is skipped for the day.", Order = 9, GroupName = "4. Risk / Prop firm")]
        public double MaxRiskCurrency { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Breakeven at R (0 = off)", Order = 10, GroupName = "4. Risk / Prop firm")]
        public double BreakevenAtR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Breakeven offset (ticks)", Order = 11, GroupName = "4. Risk / Prop firm")]
        public int BreakevenOffsetTicks { get; set; }

        // ---------------- 5. Display ----------------
        [Display(Name = "Mark FVG / IFVG / Breaker in London", Order = 3, GroupName = "5. Display")]
        public bool MarkLondonPdArrays { get; set; }

        [Range(1, 10)]
        [Display(Name = "London marks per type", Description = "Only the first N of each type are drawn (2 = first and second).", Order = 4, GroupName = "5. Display")]
        public int LondonMarksPerType { get; set; }

        [Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Log to Output window", Order = 2, GroupName = "5. Display")]
        public bool EnableLogging { get; set; }

        #endregion
    }
}
