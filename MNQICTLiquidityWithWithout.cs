// MNQ ICT Liquidity With/Without - NinjaTrader 8 strategy (Setup A + Setup B + Setup C, buy and sell)
//
// Same rules as the Python bot in this repository:
//   Setup A : 7:00-10:00 range, 5m candle sweeps it 10:00-10:20 and closes back inside
//   Setup B : (OFF by default) 8am 1h candle is the range, 9am 1h candle sweeps it, MSS from 9:30
//   Setup C : 10:00-12:00 range built live. SELL: after the range high, the 1m MSS and its
//             FVG (same zone rules as A). BUY: mirror from the range low.
//             Orders 10:10-11:00, SL = range high / low (max 100). 2 contracts: 1 at TP1 90,
//             1 at TP2 250 (two orders, one trade). Breaker block marked.
//   MSS     : a 1m candle BODY-closes through the last swing (2 candles before & after)
//             that formed before the sweep extreme
//   Zone    : FVGs between the swing and the MSS candle - first & last are marked,
//             entry at the MIDPOINT of the last one. If a BREAKER block (run of same-type
//             candles at the broken swing, wick to wick) has its EDGE (first touch: its
//             high for a buy, its low for a sell) beyond that FVG, enter there instead. No FVG -> IFVG, entry at its starting point.
//   Entry   : limit order only inside the entry window (A 10:00-10:30, B 10:00-10:20).
//             A: if the entry is not reached and price prints a NEW FVG (or IFVG) further
//             along (optionally within a min / max distance), the order moves to the new
//             FVG's midpoint (IFVG: its starting point) - ONCE per MSS by default (first
//             FVG -> second FVG, no further moves; 'Max entry moves' setting, A and C). B: no trade unless the 9am candle
//             closed inside the 8am range, so B orders go in from 10:00.
//   Exit    : Setup A: TP 130 pts, SL = sweep extreme capped at X pts (130 by default;
//             FVG / breaker and IFVG entries each have their own setting).
//             Setup B: buy SL = 9am candle low, TP = 8am candle high (sell: the reverse);
//             if that SL is more than 130 pts from the entry the setup is ignored.
//             Setup A / B flat at 11:59, Setup C flat at 15:00 (each has a setting). Max 2 trades per day across
//             all setups, max 1 per setup (both are settings).
//             SL / TP never move.
//   Orders  : entry orders of only ONE direction work at a time (NinjaTrader's managed order rules
//             ignore an entry opposite to a working entry while flat). An order is not sent if price
//             is already through its stop, and is moved / cancelled the same way.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//          then NinjaScript Editor -> Compile (F5).
// Use on a 1 MINUTE MNQ chart with the "CME US Index Futures ETH" trading hours
// (the 7:00 range needs pre-market bars). All rule times are New York time; the
// strategy converts from your NinjaTrader time zone automatically.
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum MnqIctWwFvgPick { Last, First }
    public enum MnqIctWwFvgEntry { Midpoint, Edge }
    public enum MnqIctWwIfvgEntry { StartingPoint, Midpoint }
    public enum MnqIctWwBreakerEntry { Midpoint, Edge }

    public class MNQICTLiquidityWithWithout : Strategy
    {
        #region Internal types
        // setup states
        private const int WS = 0;   // waiting for the sweep
        private const int WM = 1;   // waiting for the MSS
        private const int SZ = 2;   // looking for FVG / breaker / IFVG
        private const int RD = 3;   // zone ready, waiting for the entry window
        private const int PD = 4;   // limit order working
        private const int IT = 5;   // in trade
        private const int DN = 6;   // finished for the day

        private class IctBar
        {
            public double O, H, L, C;
            public DateTime T;      // NinjaTrader bar time stamp (bar close), used for drawing
            public int M;           // New York minute of day of the bar OPEN
        }

        private class IctSwing
        {
            public int Idx;
            public double Px;
            public int Conf;        // first bar index at which the swing is known
        }

        // Fractal swings: n candles before (strictly lower highs / higher lows) and
        // n candles after (lower-or-equal highs / higher-or-equal lows).
        private class IctSwingTracker
        {
            public readonly int N;
            public readonly List<IctSwing> Highs = new List<IctSwing>();
            public readonly List<IctSwing> Lows = new List<IctSwing>();
            public IctSwingTracker(int n) { N = n; }

            public void Update(List<IctBar> bars)
            {
                int i = bars.Count - 1;
                int j = i - N;
                if (j - N < 0) return;
                IctBar c = bars[j];
                bool isH = true, isL = true;
                for (int q = j - N; q <= i; q++)
                {
                    if (q == j) continue;
                    IctBar b = bars[q];
                    if (q < j)
                    {
                        if (!(c.H > b.H)) isH = false;
                        if (!(c.L < b.L)) isL = false;
                    }
                    else
                    {
                        if (!(c.H >= b.H)) isH = false;
                        if (!(c.L <= b.L)) isL = false;
                    }
                }
                if (isH) Highs.Add(new IctSwing { Idx = j, Px = c.H, Conf = i });
                if (isL) Lows.Add(new IctSwing { Idx = j, Px = c.L, Conf = i });
            }

            // newest swing with Idx < beforeIdx (if >= 0), Idx >= minIdx (if >= 0), known by confBy
            public static IctSwing Latest(List<IctSwing> list, int beforeIdx, int minIdx, int confBy)
            {
                for (int q = list.Count - 1; q >= 0; q--)
                {
                    IctSwing s = list[q];
                    if (beforeIdx >= 0 && s.Idx >= beforeIdx) continue;
                    if (s.Conf > confBy) continue;
                    if (minIdx >= 0 && s.Idx < minIdx) return null;
                    return s;
                }
                return null;
            }
        }

        private class IctZone
        {
            public string Kind;     // FVG, IFVG, BREAKER
            public int Side;        // 1 buy, -1 sell
            public double Top, Bot;
            public int FormedIdx, ActiveIdx, StartIdx;

            public double Edge { get { return Side == -1 ? Bot : Top; } }

            public double EntryPrice(string mode)
            {
                if (mode == "ce") return (Top + Bot) / 2.0;
                return Edge;
            }

            public bool InvalidatedBy(IctBar b)
            {
                return Side == -1 ? b.C > Top : b.C < Bot;
            }
        }

        private class IctChoice
        {
            public IctZone Entry, First, Last, Breaker;
        }

        private class IctCandle5
        {
            public int Start;
            public double O, H, L, C;
            public int HiIdx, LoIdx;
        }

        private class IctTracker
        {
            public string Setup;
            public int Side;
            public int MssStart, EntryStart, EntryEnd;
            public bool FilterB;
            public int State = WS;
            public double Ext = double.NaN;
            public int ExtIdx = -1, LastIdx = -1, ConsumedRef = -1, MssIdx = -1, MssRefIdx = -1;
            public double MssPx = double.NaN;
            public IctZone IctZone, First, Last, Breaker;
            public bool HasOrder;
            public double Entry = double.NaN, Stop = double.NaN, Target = double.NaN;
            public double Target2 = double.NaN;   // Setup C second target (NaN = one target)
            public int ReadySeq;
            public string CancelReason;
            public bool Traded;
            public int ZoneSetIdx = -1;     // bar index at which the current zone was chosen
            public bool Replaced;           // order moved to a newer FVG
            public int Moves;               // moves to a new FVG / IFVG since the MSS
            public string CurGroup;         // the entry (group of 1 or 2 orders) currently working for this setup
            public string Name { get { return Setup + (Side == 1 ? "-BUY" : "-SELL"); } }
        }

        private class IctOrder
        {
            public string Signal, Setup, Kind;
            public string Group;            // one trade: a single order, or Setup C's two target legs
            public int Leg;                 // 0 = single order, 1 = target 1 leg, 2 = target 2 leg
            public IctTracker Tr;
            public int Side;
            public double Entry, Stop, Target;
            public int Qty;
            public DateTime PlacedTime;
            public Order NtOrder;
            public bool RevertToReadyOnCancel;
            public bool Terminal;           // entry order filled / cancelled / rejected: no more fills
        }

        private class IctPos
        {
            public IctOrder Ord;
            public double Entry;
            public int EntryIdx;
            public bool Closing;
            public DateTime EntryTime;
            public DateTime EntryDay;       // New York trading day of the fill
            public int FilledQty;
            public int ExitedQty;
            public double ExitPrice;
            public string LastExitName;
        }
        #endregion

        #region State
        private TimeZoneInfo etZone;
        private bool barsOk;
        private DateTime day = DateTime.MinValue;
        private List<IctBar> bars = new List<IctBar>();
        private IctSwingTracker swings;
        private List<IctTracker> trackers = new List<IctTracker>();
        private int tradesToday, tradesA, tradesB, tradesC, readyCounter, orderSeq;
        private double aHi, aLo, bHi, bLo, bLast, b9Hi, b9Lo, cHi, cLo;
        private bool bChecked, bDisabledToday;
        private IctCandle5 cur5;
        private DateTime aBoxStart, bBoxStart, cBoxStart;
        private List<IctOrder> pendingOrders = new List<IctOrder>();
        private Dictionary<string, IctOrder> ordersBySignal = new Dictionary<string, IctOrder>();
        private HashSet<string> filledGroups = new HashSet<string>();   // trades (groups) filled today
        private List<IctPos> openPositions = new List<IctPos>();
        private bool drawOk;
        private string P;   // drawing tag prefix (date)
        // stats over the run
        private int statTrades, statWins;
        private double statPoints;
        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MNQ ICT liquidity sweep: Setup A (7-10 range, 5m sweep), Setup B (8am range, 9am sweep) "
                    + "and Setup C (10-12 range reversal). FVG / breaker / IFVG limit entries, all flat 11:59.";
                Name = "MNQICTLiquidityWithWithout";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 10;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = true;
                MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 0;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Day;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 0;
                IsInstantiatedOnEachOptimizationIteration = true;

                // Setup A
                EnableSetupA = true;
                ARangeStart = 700; ARangeEnd = 1000;
                ASweepStart = 1000; ASweepEnd = 1020;
                AEntryStart = 1000; AEntryEnd = 1030;
                AFollowNewFvg = true;
                AFollowNewIfvg = true;
                ANewFvgMinDistance = 0;
                ANewFvgMaxDistance = 0;
                AMaxEntryMoves = 1;         // first FVG -> second FVG, then no more moves
                // Setup B
                EnableSetupB = false;   // off by default: tick "Enable Setup B" to use it
                BRangeStart = 800; BRangeEnd = 900;
                BSweepStart = 900; BSweepEnd = 1000;
                BMssStart = 930;
                BEntryStart = 1000; BEntryEnd = 1020;
                BMssCloseInsideRange = true;
                BCancelIfHourClosesOutside = true;
                BWaitForHourlyClose = true;
                BCancelDayIfTargetBeforeEntry = true;
                BStopTargetFromCandles = true;
                BMaxStopPoints = 130;
                BContracts = 1;
                // Setup C
                EnableSetupC = true;
                CRangeStart = 1000; CRangeEnd = 1200;
                CEntryStart = 1010; CEntryEnd = 1100;
                CFlattenTime = 1500;        // Setup C trades may run until 15:00
                CTargetPoints = 90;         // target 1
                CMaxStopPoints = 100;
                CContracts = 1;             // contracts at target 1
                CTarget2Points = 250;       // target 2
                CContractsTarget2 = 1;      // contracts at target 2 (0 = one target)
                CFollowNewFvg = true;
                CFollowNewIfvg = true;
                CNewFvgMinDistance = 0;
                CNewFvgMaxDistance = 0;
                CMaxEntryMoves = 1;         // first FVG -> second FVG, then no more moves
                // Trade rules
                Contracts = 1;
                TargetPoints = 130;
                MaxStopPoints = 130;
                IfvgMaxStopPoints = 130;
                StopBufferTicks = 0;
                SwingStrength = 2;
                FvgPick = MnqIctWwFvgPick.Last;
                FvgEntry = MnqIctWwFvgEntry.Midpoint;
                IfvgEntry = MnqIctWwIfvgEntry.StartingPoint;
                UseBreaker = true;
                BreakerEntry = MnqIctWwBreakerEntry.Edge;   // first touch: breaker high (buy) / low (sell)
                BreakerLookback = 5;
                ZoneSearchBars = 20;
                IfvgLookback = 20;
                CancelIfTargetFirst = true;
                FlattenTime = 1159;
                MaxTradesPerDay = 2;
                MaxTradesPerSetup = 1;
                // Display
                ShowDrawings = true;
                DrawDaysBack = 20;
                PrintEvents = true;
                ColorOpacity = 30;
                RangeABrush = Brushes.RoyalBlue;
                RangeBBrush = Brushes.MediumPurple;
                RangeCBrush = Brushes.SeaGreen;
                FvgBrush = Brushes.Teal;
                IfvgBrush = Brushes.Gold;
                BreakerBrush = Brushes.DarkOrange;
                MssBrush = Brushes.Magenta;
                EntryBrush = Brushes.DeepSkyBlue;
                StopBrush = Brushes.Red;
                TargetBrush = Brushes.LimeGreen;
            }
            else if (State == State.DataLoaded)
            {
                etZone = FindEasternZone();
                barsOk = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value == 1;
                if (!barsOk)
                    Print("MNQICTLiquidityWithWithout: run this strategy on a 1-MINUTE chart. It is idle on other bar types.");
                ResetDay(DateTime.MinValue);
                opCache = new Dictionary<Brush, Brush>();
            }
            else if (State == State.Realtime)
            {
                // Historical -> live: map working entry orders to their live orders. An entry that
                // has no live order goes back to "ready" so it is sent again on the next bar.
                foreach (IctOrder o in new List<IctOrder>(pendingOrders))
                {
                    if (o.NtOrder != null) o.NtOrder = GetRealtimeOrder(o.NtOrder);
                    if (o.NtOrder != null) continue;
                    pendingOrders.Remove(o);
                    o.Terminal = true;
                    if (o.Tr != null && o.Tr.CurGroup == o.Group)
                    {
                        o.Tr.CurGroup = null;
                        if (o.Tr.State == PD)
                        {
                            o.Tr.State = RD;
                            o.Tr.CancelReason = null;
                        }
                    }
                    Note("no live order for " + o.Signal + " after the switch to real-time - will resend");
                }
                foreach (IctPos p in openPositions)
                    if (p.Ord.NtOrder != null) p.Ord.NtOrder = GetRealtimeOrder(p.Ord.NtOrder);
            }
        }

        #region Time helpers
        private static TimeZoneInfo FindEasternZone()
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
            catch (Exception) { }
            return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        }

        private DateTime ToEt(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(t, Core.Globals.GeneralOptions.TimeZoneInfo, etZone);
        }

        private static int Hm(int hhmm) { return (hhmm / 100) * 60 + hhmm % 100; }

        // A / B close at FlattenTime, C at its own flatten time
        private int FlattenFor(string setup) { return Hm(setup == "C" ? CFlattenTime : FlattenTime); }

        private int TradesFor(string setup) { return setup == "A" ? tradesA : setup == "B" ? tradesB : tradesC; }

        private double RoundPx(double p) { return Instrument.MasterInstrument.RoundToTickSize(p); }

        private void Note(string msg)
        {
            if (PrintEvents) Print(day.ToString("yyyy-MM-dd") + " " + msg);
        }
        #endregion

        #region Day reset
        private void ResetDay(DateTime d)
        {
            day = d;
            P = "ICTWW" + d.ToString("yyyyMMdd");
            bars = new List<IctBar>();
            swings = new IctSwingTracker(SwingStrength);
            tradesToday = tradesA = tradesB = tradesC = readyCounter = orderSeq = 0;
            filledGroups = new HashSet<string>();
            aHi = double.NegativeInfinity; aLo = double.PositiveInfinity;
            bHi = double.NegativeInfinity; bLo = double.PositiveInfinity;
            bLast = double.NaN;
            b9Hi = double.NegativeInfinity; b9Lo = double.PositiveInfinity;
            cHi = double.NegativeInfinity; cLo = double.PositiveInfinity;
            bChecked = false;
            bDisabledToday = false;
            cur5 = null;
            trackers = new List<IctTracker>();
            if (EnableSetupA)
            {
                trackers.Add(NewTracker("A", 1, Hm(ASweepStart), Hm(AEntryStart), Hm(AEntryEnd), false));
                trackers.Add(NewTracker("A", -1, Hm(ASweepStart), Hm(AEntryStart), Hm(AEntryEnd), false));
            }
            if (EnableSetupB)
            {
                trackers.Add(NewTracker("B", 1, Hm(BMssStart), Hm(BEntryStart), Hm(BEntryEnd), BMssCloseInsideRange));
                trackers.Add(NewTracker("B", -1, Hm(BMssStart), Hm(BEntryStart), Hm(BEntryEnd), BMssCloseInsideRange));
            }
            if (EnableSetupC)
            {
                // same sweep -> MSS -> FVG machine; the "sweep extreme" is the range high / low
                trackers.Add(NewTracker("C", 1, Hm(CRangeStart), Hm(CEntryStart), Hm(CEntryEnd), false));
                trackers.Add(NewTracker("C", -1, Hm(CRangeStart), Hm(CEntryStart), Hm(CEntryEnd), false));
            }
        }

        private static IctTracker NewTracker(string setup, int side, int mssStart, int entryStart, int entryEnd, bool filterB)
        {
            IctTracker t = new IctTracker();
            t.Setup = setup;
            t.Side = side;
            t.MssStart = mssStart;
            t.EntryStart = entryStart;
            t.EntryEnd = entryEnd;
            t.FilterB = filterB;
            return t;
        }

        private IctTracker FindTracker(string setup, int side)
        {
            foreach (IctTracker t in trackers)
                if (t.Setup == setup && t.Side == side) return t;
            return null;
        }

        private static bool PreTrade(IctTracker t) { return t.State <= RD; }

        private int ActivePositionSide()
        {
            return openPositions.Count > 0 ? openPositions[0].Ord.Side : 0;
        }

        // direction new entries must follow: the open position's, else the working entry orders'
        private int WorkingSide()
        {
            int s = ActivePositionSide();
            if (s == 0 && pendingOrders.Count > 0) s = pendingOrders[0].Side;
            return s;
        }

        // price is already at / through the stop (a stop order there would be rejected)
        private static bool PastStop(int side, double stop, double px)
        {
            return side == 1 ? px <= stop : px >= stop;
        }

        // working entries counted as trades: Setup C's two target legs are one trade
        private int PendingCountFor(string setup)
        {
            HashSet<string> g = new HashSet<string>();
            foreach (IctOrder o in pendingOrders)
                if (setup == null || o.Setup == setup) g.Add(o.Group);
            return g.Count;
        }

        private List<IctOrder> PendingInGroup(string group)
        {
            List<IctOrder> res = new List<IctOrder>();
            foreach (IctOrder o in pendingOrders)
                if (o.Group == group) res.Add(o);
            return res;
        }

        private IctPos FindOpenPos(string signal)
        {
            foreach (IctPos p in openPositions)
                if (p.Ord.Signal == signal) return p;
            return null;
        }

        private IctOrder FindPendingBySignal(string signal)
        {
            foreach (IctOrder o in pendingOrders)
                if (o.Signal == signal) return o;
            return null;
        }
        #endregion

        #region Main loop
        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || !barsOk) return;

            DateTime etOpen = ToEt(Time[0]).AddMinutes(-1);
            if (etOpen.Date != day)
            {
                if (openPositions.Count > 0) Print("MNQICTLiquidityWithWithout: new day with an open position - still managing it");
                ResetDay(etOpen.Date);
            }
            IctBar bar = new IctBar();
            bar.O = Open[0]; bar.H = High[0]; bar.L = Low[0]; bar.C = Close[0];
            bar.T = Time[0];
            bar.M = etOpen.Hour * 60 + etOpen.Minute;
            bars.Add(bar);
            int i = bars.Count - 1;
            swings.Update(bars);
            int now = bar.M + 1;   // minute at which this bar closed
            drawOk = ShowDrawings && (Count - 1 - CurrentBar) <= DrawDaysBack * 1440;

            // 1) manage open positions: flat at flatten time (TP / SL are working orders)
            foreach (IctPos p in new List<IctPos>(openPositions))
            {
                if (p.Closing) continue;
                string why = ExitReason(p, now);
                // partly filled entry: stop the rest of it at the end of the entry window / at exit
                if (!p.Ord.Terminal && p.Ord.NtOrder != null && p.FilledQty < p.Ord.Qty
                    && (why != null || p.EntryDay != day || p.Ord.Tr == null || now >= p.Ord.Tr.EntryEnd))
                {
                    Note("cancel the unfilled rest of " + p.Ord.Signal);
                    CancelOrder(p.Ord.NtOrder);
                }
                if (why != null)
                {
                    p.Closing = true;
                    ExitAtMarket(p, why);
                }
            }

            // 2) ranges, sweeps, setups
            UpdateSetupA(bar, i);
            UpdateSetupB(bar, i, now);
            UpdateSetupC(bar, i);
            foreach (IctTracker t in trackers)
                CatchUp(t, i);

            // 3) cancel or amend working entry orders
            int activeSide = ActivePositionSide();
            foreach (IctOrder o in new List<IctOrder>(pendingOrders))
            {
                if (!pendingOrders.Contains(o)) continue;   // already cancelled with its other leg
                IctTracker t = o.Tr;
                string why = null;
                bool revertToReady = false;
                if (now >= FlattenFor(o.Setup)) why = "flatten time";
                else if (t == null || t.State != PD) why = "setup invalidated";
                else if (now >= t.EntryEnd) why = "entry window closed";
                else if (t.CancelReason != null) why = t.CancelReason;
                else if (activeSide != 0 && o.Side != activeSide)
                {
                    why = "opposite position open";
                    revertToReady = true;
                }
                if (why == null && t.Replaced)
                {
                    t.Replaced = false;
                    if (PastStop(t.Side, t.Stop, bar.C)) why = "price already through the new stop";
                    else foreach (IctOrder leg in PendingInGroup(o.Group)) AmendEntry(leg, t);
                }
                if (why != null)
                {
                    CancelPendingOrder(o, why, revertToReady);
                }
            }

            // 4) place new limit orders. Only one direction at a time: while in a position, or while
            //    flat with an entry order working, the opposite direction waits (NinjaTrader would
            //    otherwise silently ignore the opposite entry order).
            int lockSide = WorkingSide();
            if (tradesToday < MaxTradesPerDay)
            {
                List<IctTracker> ready = new List<IctTracker>();
                foreach (IctTracker t in trackers)
                {
                    if (t.State != RD) continue;
                    if (t.Setup == "B" && bDisabledToday) continue;
                    if (lockSide != 0 && t.Side != lockSide) continue;
                    int used = TradesFor(t.Setup) + PendingCountFor(t.Setup);
                    bool bWait = t.Setup == "B" && BWaitForHourlyClose && !bChecked;   // 9am close not known yet
                    if (now >= t.EntryStart && now < t.EntryEnd && now < FlattenFor(t.Setup)
                        && used < MaxTradesPerSetup && !bWait)
                        ready.Add(t);
                }
                ready.Sort((a, b) => a.ReadySeq.CompareTo(b.ReadySeq));
                foreach (IctTracker t in ready)
                {
                    if (tradesToday + PendingCountFor(null) >= MaxTradesPerDay) break;
                    if (TradesFor(t.Setup) + PendingCountFor(t.Setup) >= MaxTradesPerSetup) continue;
                    if (lockSide != 0 && t.Side != lockSide) continue;   // an earlier one this bar set the side
                    if (PlaceEntry(t)) lockSide = t.Side;
                }
            }

            if (drawOk) RefreshDrawings(bar);
        }

        private string ExitReason(IctPos p, int now)
        {
            if (now >= FlattenFor(p.Ord.Setup)) return "Time exit";
            if (p.EntryDay != day) return "Time exit";   // still open on a later day: close it
            return null;
        }
        #endregion

        #region Setup A / Setup B
        private void UpdateSetupA(IctBar bar, int i)
        {
            if (!EnableSetupA) return;
            int rs = Hm(ARangeStart), re = Hm(ARangeEnd);
            if (bar.M >= rs && bar.M < re)
            {
                if (double.IsInfinity(aHi)) aBoxStart = bar.T;
                aHi = Math.Max(aHi, bar.H);
                aLo = Math.Min(aLo, bar.L);
            }
            List<IctCandle5> done = Add5m(bar, i);
            if (bar.M < re) return;   // candles before the range end are not sweep candles
            foreach (IctCandle5 c in done) OnACandle(c, i);
        }

        private List<IctCandle5> Add5m(IctBar bar, int i)
        {
            List<IctCandle5> done = new List<IctCandle5>();
            int bucket = (bar.M / 5) * 5;
            if (cur5 != null && cur5.Start != bucket)
            {
                done.Add(cur5);   // a minute was missing: close the old candle
                cur5 = null;
            }
            if (cur5 == null)
            {
                cur5 = new IctCandle5 { Start = bucket, O = bar.O, H = bar.H, L = bar.L, C = bar.C, HiIdx = i, LoIdx = i };
            }
            else
            {
                if (bar.H > cur5.H) { cur5.H = bar.H; cur5.HiIdx = i; }
                if (bar.L < cur5.L) { cur5.L = bar.L; cur5.LoIdx = i; }
                cur5.C = bar.C;
            }
            if (bar.M + 1 >= cur5.Start + 5)
            {
                done.Add(cur5);
                cur5 = null;
            }
            return done;
        }

        private void OnACandle(IctCandle5 c, int i)
        {
            if (double.IsInfinity(aHi) || double.IsInfinity(aLo)) return;
            if (c.Start < Hm(ASweepStart) || c.Start >= Hm(ASweepEnd)) return;
            if (!(c.C > aLo && c.C < aHi)) return;   // body must close back inside the range
            IctTracker sell = FindTracker("A", -1), buy = FindTracker("A", 1);
            if (c.H > aHi && sell != null) StartSweep(sell, c.H, c.HiIdx, i);
            if (c.L < aLo && buy != null) StartSweep(buy, c.L, c.LoIdx, i);
        }

        private void UpdateSetupB(IctBar bar, int i, int now)
        {
            if (!EnableSetupB) return;
            if (bar.M >= Hm(BRangeStart) && bar.M < Hm(BRangeEnd))
            {
                if (double.IsInfinity(bHi)) bBoxStart = bar.T;
                bHi = Math.Max(bHi, bar.H);
                bLo = Math.Min(bLo, bar.L);
                return;
            }
            if (double.IsInfinity(bHi) || double.IsInfinity(bLo)) return;
            if (bar.M >= Hm(BSweepStart) && bar.M < Hm(BSweepEnd))
            {
                bLast = bar.C;
                b9Hi = Math.Max(b9Hi, bar.H);   // 9am candle high / low so far
                b9Lo = Math.Min(b9Lo, bar.L);
                if (!bDisabledToday)
                {
                    IctTracker sell = FindTracker("B", -1), buy = FindTracker("B", 1);
                    if (bar.H > bHi && sell != null) StartSweep(sell, bar.H, i, i);
                    if (bar.L < bLo && buy != null) StartSweep(buy, bar.L, i, i);
                }
            }
            if (!bChecked && now >= Hm(BSweepEnd))
            {
                bChecked = true;
                bool inside = bLast > bLo && bLast < bHi;
                foreach (IctTracker t in trackers)
                {
                    if (t.Setup != "B") continue;
                    if (t.State == WS) Finish(t, "9am candle did not sweep the 8am range");
                    else if (!inside && BCancelIfHourClosesOutside && t.State <= PD)
                        Finish(t, "9am candle closed outside the 8am range");
                }
            }
        }

        // Setup C: the first bar of the 10:00-12:00 range starts both sides; from then on the
        // tracker's extreme follows every new range high (sell) / low (buy).
        private void UpdateSetupC(IctBar bar, int i)
        {
            if (!EnableSetupC || bar.M < Hm(CRangeStart) || bar.M >= Hm(CRangeEnd)) return;
            if (double.IsInfinity(cHi)) cBoxStart = bar.T;
            cHi = Math.Max(cHi, bar.H);
            cLo = Math.Min(cLo, bar.L);
            foreach (IctTracker t in trackers)
                if (t.Setup == "C" && t.State == WS) StartSweep(t, t.Side == -1 ? bar.H : bar.L, i, i);
        }
        #endregion

        #region Setup state machine
        private void Finish(IctTracker t, string reason)
        {
            if (t.State != DN) Note(t.Name + ": done (" + reason + ")");
            t.State = DN;
        }

        private void DisableSetupBForDay(string reason)
        {
            if (bDisabledToday) return;
            bDisabledToday = true;
            foreach (IctOrder o in new List<IctOrder>(pendingOrders))
            {
                if (o.Setup == "B")
                    CancelPendingOrder(o, reason, false);
            }
            foreach (IctTracker x in trackers)
            {
                if (x.Setup == "B" && x.State != IT && x.State != DN)
                    Finish(x, reason);
            }
        }

        private double Beyond(IctTracker t, IctBar b)
        {
            if (t.Side == -1) return b.H > t.Ext ? b.H : double.NaN;
            return b.L < t.Ext ? b.L : double.NaN;
        }

        private bool TargetHit(IctTracker t, IctBar b)
        {
            if (!CancelIfTargetFirst || !t.HasOrder) return false;
            return t.Side == -1 ? b.L <= t.Target : b.H >= t.Target;
        }

        private void StartSweep(IctTracker t, double ext, int extIdx, int upto)
        {
            if (t.State != WS) return;
            t.State = WM;
            t.Ext = ext;
            t.ExtIdx = extIdx;
            t.LastIdx = extIdx - 1;
            Note(string.Format("{0}: liquidity sweep at {1}", t.Name, ext));
            if (drawOk) DrawSweep(t);
            CatchUp(t, upto);
        }

        private void CatchUp(IctTracker t, int upto)
        {
            for (int k = t.LastIdx + 1; k <= upto; k++)
            {
                if (t.State == WS || t.State == IT || t.State == DN) break;
                Step(t, k);
                t.LastIdx = k;
            }
        }

        private void Step(IctTracker t, int k)
        {
            IctBar b = bars[k];
            if (t.Setup == "B" && bDisabledToday)
            {
                if (t.State != IT && t.State != DN) Finish(t, "Setup B disabled for the day");
                return;
            }
            if (b.M >= t.EntryEnd && PreTrade(t))
            {
                Finish(t, "entry window over");
                return;
            }
            // Setup B: if target is achieved without entry or before the entry window starts,
            // cancel any working Setup B limit order and stop trading Setup B for the day.
            if (t.Setup == "B" && BCancelDayIfTargetBeforeEntry && t.State >= WM && t.State <= PD)
            {
                double bTgt = double.NaN;
                if (t.HasOrder) bTgt = t.Target;
                else if (BStopTargetFromCandles && !double.IsInfinity(bHi) && !double.IsInfinity(bLo))
                    bTgt = t.Side == -1 ? bLo : bHi;
                if (!double.IsNaN(bTgt) && k > t.ExtIdx)
                {
                    bool hit = t.Side == -1 ? b.L <= bTgt : b.H >= bTgt;
                    if (hit)
                    {
                        string why = b.M < t.EntryStart
                            ? "target reached before entry window start - no Setup B today"
                            : "target reached without entry - no Setup B today";
                        DisableSetupBForDay(why);
                        return;
                    }
                }
            }
            if (t.State == WM)
            {
                StepMss(t, k);
            }
            else if (t.State == SZ || t.State == RD)
            {
                double nx = Beyond(t, b);
                if (!double.IsNaN(nx))
                {
                    ResetToMss(t, nx, k);   // new extreme: the sweep is still running
                    StepMss(t, k);
                    return;
                }
                if (t.State == SZ)
                {
                    if (t.Setup == "C" && t.Breaker != null && t.Breaker.InvalidatedBy(b))
                    {
                        t.Breaker = null;
                        RemoveDrawObject(P + t.Name + "zb");
                        RemoveDrawObject(P + t.Name + "zbt");
                    }
                    SeekZone(t, k);
                }
                else if (TargetHit(t, b))
                {
                    Finish(t, "target reached before entry");
                }
                else if (t.IctZone != null && t.IctZone.InvalidatedBy(b))
                {
                    Note(t.Name + ": " + t.IctZone.Kind + " closed through, searching again");
                    RemoveZoneDrawings(t);
                    t.IctZone = null;
                    t.HasOrder = false;
                    t.State = SZ;
                    SeekZone(t, k);
                }
                else
                {
                    FollowNewFvg(t, k);
                }
            }
            else if (t.State == PD)
            {
                if (FollowNewFvg(t, k)) t.Replaced = true;
                if (TargetHit(t, b)) t.CancelReason = "target reached before entry";
            }
        }

        private void ResetToMss(IctTracker t, double nx, int k)
        {
            t.State = WM;
            t.Ext = nx;
            t.ExtIdx = k;
            t.IctZone = null;
            t.Breaker = null;
            t.HasOrder = false;
            RemoveMssDrawings(t);
            RemoveZoneDrawings(t);
            if (drawOk) DrawSweep(t);
        }

        private void StepMss(IctTracker t, int k)
        {
            IctBar b = bars[k];
            double nx = Beyond(t, b);
            if (!double.IsNaN(nx))
            {
                t.Ext = nx;
                t.ExtIdx = k;
                if (drawOk) DrawSweep(t);
            }
            IctSwing rf = t.Side == -1
                ? IctSwingTracker.Latest(swings.Lows, t.ExtIdx, -1, k)
                : IctSwingTracker.Latest(swings.Highs, t.ExtIdx, -1, k);
            bool broke = rf != null && (t.Side == -1 ? b.C < rf.Px : b.C > rf.Px);
            if (!broke) return;
            if (t.ConsumedRef == rf.Idx) return;
            if (b.M < t.MssStart)
            {
                t.ConsumedRef = rf.Idx;   // broken before the MSS window: does not count
                return;
            }
            if (t.FilterB && !(b.C > bLo && b.C < bHi)) return;
            t.MssIdx = k;
            t.Moves = 0;                    // a new MSS: the entry may move again
            t.MssRefIdx = rf.Idx;
            t.MssPx = rf.Px;
            t.State = SZ;
            Note(string.Format("{0}: MSS close {1} through swing {2}", t.Name, b.C, rf.Px));
            if (drawOk) DrawMss(t);
            if (t.Setup == "C")
            {
                double buf = StopBufferTicks * TickSize;
                double swingStop = t.Side == -1 ? t.Ext + buf : t.Ext - buf;
                IctZone cBrk = FindBreaker(t.Side, t.MssRefIdx, t.ExtIdx, t.MssIdx, k, BreakerLookback);
                t.Breaker = (cBrk != null && OkStop(cBrk, swingStop)) ? cBrk : null;
                if (drawOk && t.Breaker != null) DrawZones(t);
            }
            SeekZone(t, k);
        }

        private void SeekZone(IctTracker t, int k)
        {
            if (k < t.MssIdx + 1) return;   // let the MSS candle complete its 3-candle pattern
            double buf = StopBufferTicks * TickSize;
            double swingStop = t.Side == -1 ? t.Ext + buf : t.Ext - buf;
            IctChoice ch = FindEntryZone(t.Side, t.ExtIdx, t.MssIdx, k, swingStop, t.MssRefIdx);
            if (ch == null)
            {
                if (k - t.MssIdx >= ZoneSearchBars) Finish(t, "no FVG/IFVG after MSS");
                return;
            }
            IctZone z = ch.Entry;
            string mode;
            if (z.Kind == "FVG") mode = FvgEntry == MnqIctWwFvgEntry.Midpoint ? "ce" : "edge";
            else if (z.Kind == "IFVG") mode = IfvgEntry == MnqIctWwIfvgEntry.Midpoint ? "ce" : "edge";
            else mode = BreakerEntry == MnqIctWwBreakerEntry.Midpoint ? "ce" : "edge";
            double entry = RoundPx(z.EntryPrice(mode));
            int sgn = t.Side;
            double stop, target;
            if (t.Setup == "B" && BStopTargetFromCandles)
            {
                // Setup B: stop beyond the 9am candle, target at the far side of the 8am candle
                stop = t.Side == -1 ? b9Hi + buf : b9Lo - buf;
                target = t.Side == -1 ? bLo : bHi;
                if ((entry - stop) * sgn <= 0 || (target - entry) * sgn <= 0) return;   // no room
                if ((entry - stop) * sgn > BMaxStopPoints)
                {
                    Finish(t, string.Format("9am-candle stop {0} pts > {1} - setup ignored", Math.Abs(entry - stop), BMaxStopPoints));
                    return;
                }
            }
            else
            {
                double risk = (entry - swingStop) * sgn;
                if (risk <= 0) return;
                // Setup C: stop = range high / low with its own cap and target
                double cap = t.Setup == "C" ? CMaxStopPoints : z.Kind == "IFVG" ? IfvgMaxStopPoints : MaxStopPoints;
                stop = risk > cap ? entry - sgn * cap : swingStop;
                target = entry + sgn * (t.Setup == "C" ? CTargetPoints : TargetPoints);
            }
            double ticks = stop / TickSize;
            stop = (t.Side == 1 ? Math.Floor(ticks + 1e-9) : Math.Ceiling(ticks - 1e-9)) * TickSize;
            stop = RoundPx(stop);
            t.IctZone = z;
            t.ZoneSetIdx = k;
            t.First = ch.First;
            t.Last = ch.Last;
            t.Breaker = ch.Breaker;
            if (t.Setup == "C" && t.Breaker == null)
            {
                IctZone cBrk = FindBreaker(t.Side, t.MssRefIdx, t.ExtIdx, t.MssIdx, k, BreakerLookback);
                if (cBrk != null && OkStop(cBrk, swingStop)) t.Breaker = cBrk;
            }
            t.Entry = entry;
            t.Stop = stop;
            t.Target = RoundPx(target);
            t.Target2 = SecondTarget(t, entry);
            t.HasOrder = true;
            t.State = RD;
            readyCounter++;
            t.ReadySeq = readyCounter;
            Note(string.Format("{0}: {1} [{2}-{3}] -> entry {4} ({5}) stop {6} target {7}", t.Name, z.Kind, z.Bot, z.Top,
                entry, mode == "ce" ? "midpoint" : "edge", stop, TargetText(t)));
            if (drawOk) DrawZones(t);
        }
        #endregion

        // Setup C with two targets: 1st leg at CTargetPoints, 2nd leg at CTarget2Points
        private bool CTwoTargets { get { return CContractsTarget2 > 0; } }

        private double SecondTarget(IctTracker t, double entry)
        {
            if (t.Setup != "C" || !CTwoTargets) return double.NaN;
            return RoundPx(entry + t.Side * CTarget2Points);
        }

        private static string TargetText(IctTracker t)
        {
            return double.IsNaN(t.Target2) ? t.Target.ToString() : t.Target + " / " + t.Target2;
        }

        // Setup A / Setup C: if the first entry was not reached and price moved on, printing a
        // 2nd / new FVG (or IFVG) beyond the current entry -> move the order to that new zone.
        private bool FollowNewFvg(IctTracker t, int k)
        {
            if ((t.Setup != "A" && t.Setup != "C") || !t.HasOrder) return false;
            int maxMoves = t.Setup == "C" ? CMaxEntryMoves : AMaxEntryMoves;
            if (t.Moves >= maxMoves) return false;   // already moved as often as allowed (default once)
            bool followFvg = t.Setup == "C" ? CFollowNewFvg : AFollowNewFvg;
            bool followIfvg = t.Setup == "C" ? CFollowNewIfvg : AFollowNewIfvg;
            if (!(followFvg || followIfvg)) return false;
            double minDist = t.Setup == "C" ? CNewFvgMinDistance : ANewFvgMinDistance;
            double maxDist = t.Setup == "C" ? CNewFvgMaxDistance : ANewFvgMaxDistance;
            int sgn = t.Side;
            double buf = StopBufferTicks * TickSize;
            double swingStop = t.Side == -1 ? t.Ext + buf : t.Ext - buf;
            List<IctZone> cands = new List<IctZone>();
            if (followFvg) cands.AddRange(FindFvgs(t.Side, t.ZoneSetIdx - 1, k, -1));
            if (followIfvg) cands.AddRange(FindIfvgs(t.Side, t.ExtIdx, k, IfvgLookback));
            IctZone best = null;
            double bestEntry = 0;
            foreach (IctZone z in cands)
            {
                if (z.ActiveIdx <= t.ZoneSetIdx) continue;   // formed / inverted before the current zone
                string mode = z.Kind == "FVG" ? (FvgEntry == MnqIctWwFvgEntry.Midpoint ? "ce" : "edge")
                                              : (IfvgEntry == MnqIctWwIfvgEntry.Midpoint ? "ce" : "edge");
                double e = RoundPx(z.EntryPrice(mode));
                double dist = (e - t.Entry) * sgn;
                if (dist <= 0) continue;   // not beyond the current entry
                if (dist < minDist || (maxDist > 0 && dist > maxDist)) continue;
                bool newer = best == null || z.ActiveIdx > best.ActiveIdx
                    || (z.ActiveIdx == best.ActiveIdx && z.Kind == "FVG" && best.Kind != "FVG");
                if (newer) { best = z; bestEntry = e; }
            }
            if (best == null) return false;
            double risk = (bestEntry - swingStop) * sgn;
            double cap = t.Setup == "C" ? CMaxStopPoints : (best.Kind == "IFVG" ? IfvgMaxStopPoints : MaxStopPoints);
            double tgtPts = t.Setup == "C" ? CTargetPoints : TargetPoints;
            double stop = risk > cap ? bestEntry - sgn * cap : swingStop;
            double ticks = stop / TickSize;
            stop = RoundPx((t.Side == 1 ? Math.Floor(ticks + 1e-9) : Math.Ceiling(ticks - 1e-9)) * TickSize);
            RemoveZoneDrawings(t);
            t.IctZone = best;
            t.ZoneSetIdx = k;
            t.First = t.Last = null;
            if (t.Setup != "C") t.Breaker = null;
            t.Entry = bestEntry;
            t.Stop = stop;
            t.Target = RoundPx(bestEntry + sgn * tgtPts);
            t.Target2 = SecondTarget(t, bestEntry);
            t.Moves++;
            Note(string.Format("{0}: entry not reached, new {1} [{2}-{3}] -> entry moved to {4} stop {5} target {6} (move {7} of {8})",
                t.Name, best.Kind, best.Bot, best.Top, t.Entry, t.Stop, TargetText(t), t.Moves, maxMoves));
            if (drawOk) DrawZones(t);
            return true;
        }

        #region FVG / IFVG / breaker
        private bool ClosedThrough(IctZone z, int start, int end)
        {
            for (int k = start; k <= end; k++)
                if (z.InvalidatedBy(bars[k])) return true;
            return false;
        }

        // FVGs whose 1st candle is at/after firstC1 and whose middle candle is at/before lastMid
        private List<IctZone> FindFvgs(int side, int firstC1, int upto, int lastMid)
        {
            List<IctZone> res = new List<IctZone>();
            int stop = lastMid < 0 ? upto : Math.Min(upto, lastMid + 1);
            for (int j = Math.Max(firstC1 + 1, 1); j < stop; j++)
            {
                IctBar c1 = bars[j - 1], c3 = bars[j + 1];
                IctZone z = null;
                if (side == -1 && c1.L > c3.H)
                    z = new IctZone { Kind = "FVG", Side = side, Top = c1.L, Bot = c3.H };
                else if (side == 1 && c1.H < c3.L)
                    z = new IctZone { Kind = "FVG", Side = side, Top = c3.L, Bot = c1.H };
                if (z == null) continue;
                z.FormedIdx = j + 1; z.ActiveIdx = j + 1; z.StartIdx = j - 1;
                if (!ClosedThrough(z, j + 2, upto)) res.Add(z);
            }
            return res;
        }

        // IFVG: an opposite FVG that price body-closed through after the sweep extreme
        private List<IctZone> FindIfvgs(int side, int extIdx, int upto, int lookback)
        {
            List<IctZone> res = new List<IctZone>();
            for (int j = Math.Max(1, extIdx - lookback); j < upto; j++)
            {
                IctBar c1 = bars[j - 1], c3 = bars[j + 1];
                double top, bot;
                if (side == -1 && c1.H < c3.L) { top = c3.L; bot = c1.H; }
                else if (side == 1 && c1.L > c3.H) { top = c1.L; bot = c3.H; }
                else continue;
                int inv = -1;
                for (int k = Math.Max(j + 2, extIdx); k <= upto; k++)
                {
                    if ((side == -1 && bars[k].C < bot) || (side == 1 && bars[k].C > top)) { inv = k; break; }
                }
                if (inv < 0) continue;
                IctZone z = new IctZone { Kind = "IFVG", Side = side, Top = top, Bot = bot, FormedIdx = j + 1, ActiveIdx = inv, StartIdx = j - 1 };
                if (!ClosedThrough(z, inv + 1, upto)) res.Add(z);
            }
            return res;
        }

        private bool SameType(int side, IctBar b)
        {
            return side == 1 ? b.C > b.O : b.C < b.O;
        }

        // Breaker: the up-close (buy) / down-close (sell) candle run at the swing the MSS broke -
        // starting at the swing candle (or the nearest same-type candle before it), plus the
        // same-type candles directly before it and directly after it (until the drop / rally
        // into the sweep starts). Zone = WICK TO WICK: highest high to lowest low of the run.
        private IctZone FindBreaker(int side, int refIdx, int extIdx, int mssIdx, int upto, int lookback)
        {
            if (refIdx < 0) return null;
            int maxLast = extIdx > refIdx ? Math.Min(extIdx, mssIdx) : mssIdx;
            for (int j = refIdx; j >= Math.Max(0, refIdx - lookback); j--)
            {
                if (!SameType(side, bars[j])) continue;
                int first = j, last = j;
                while (first - 1 >= 0 && SameType(side, bars[first - 1])) first--;
                while (last + 1 < maxLast && SameType(side, bars[last + 1])) last++;
                double top = double.NegativeInfinity, bot = double.PositiveInfinity;
                for (int q = first; q <= last; q++)
                {
                    top = Math.Max(top, bars[q].H);
                    bot = Math.Min(bot, bars[q].L);
                }
                IctZone z = new IctZone { Kind = "BREAKER", Side = side, Top = top, Bot = bot, FormedIdx = first, ActiveIdx = mssIdx, StartIdx = first };
                return ClosedThrough(z, mssIdx + 1, upto) ? null : z;
            }
            return null;
        }

        private static bool OkStop(IctZone z, double stop)
        {
            return z.Side == -1 ? z.Top <= stop : z.Bot >= stop;
        }

        private IctChoice FindEntryZone(int side, int extIdx, int mssIdx, int upto, double stopPx, int refIdx)
        {
            List<IctZone> fvgs = new List<IctZone>();
            foreach (IctZone z in FindFvgs(side, extIdx, upto, mssIdx))
                if (OkStop(z, stopPx)) fvgs.Add(z);
            if (fvgs.Count > 0)
            {
                IctChoice ch = new IctChoice();
                ch.First = fvgs[0];
                ch.Last = fvgs[fvgs.Count - 1];
                IctZone fvg = FvgPick == MnqIctWwFvgPick.Last ? ch.Last : ch.First;
                ch.Entry = fvg;
                if (UseBreaker)
                {
                    IctZone brk = FindBreaker(side, refIdx, extIdx, mssIdx, upto, BreakerLookback);
                    if (brk != null && OkStop(brk, stopPx))
                    {
                        ch.Breaker = brk;
                        // breaker entry price (50% or first touch) beyond the FVG
                        double be = brk.EntryPrice(BreakerEntry == MnqIctWwBreakerEntry.Midpoint ? "ce" : "edge");
                        bool beyond = side == 1 ? be <= fvg.Bot : be >= fvg.Top;
                        if (beyond)
                            ch.Entry = brk;
                    }
                }
                return ch;
            }
            IctZone best = null;
            foreach (IctZone z in FindIfvgs(side, extIdx, upto, IfvgLookback))
            {
                if (!OkStop(z, stopPx)) continue;
                if (best == null || z.ActiveIdx > best.ActiveIdx
                    || (z.ActiveIdx == best.ActiveIdx && Near(z) > Near(best)))
                    best = z;
            }
            if (best == null) return null;
            IctChoice c = new IctChoice();
            c.Entry = best;
            return c;
        }

        private static double Near(IctZone z) { return z.Side == -1 ? -z.Bot : z.Top; }
        #endregion

        #region Orders
        private bool PlaceEntry(IctTracker t)
        {
            // the zone may have been found well before the entry window opened: never send an
            // order whose stop price is already traded through (the stop would be rejected)
            if (PastStop(t.Side, t.Stop, Close[0]))
            {
                Finish(t, string.Format("price {0} already through the stop {1} - not sent", Close[0], t.Stop));
                return false;
            }
            orderSeq++;
            string grp = string.Format("{0}{1}{2}-{3}", t.Setup, t.Side == 1 ? "L" : "S", day.ToString("MMdd"), orderSeq);
            // one trade = one order, or for Setup C with two targets one order per target (same entry
            // and stop; each leg has its own profit target)
            List<IctOrder> legs = new List<IctOrder>();
            if (t.Setup == "C" && CTwoTargets && !double.IsNaN(t.Target2))
            {
                legs.Add(NewLeg(t, grp + "a", grp, 1, CContracts, t.Target));
                legs.Add(NewLeg(t, grp + "b", grp, 2, CContractsTarget2, t.Target2));
            }
            else
            {
                int qty = t.Setup == "B" ? BContracts : t.Setup == "C" ? CContracts : Contracts;
                legs.Add(NewLeg(t, grp, grp, 0, qty, t.Target));
            }
            t.State = PD;
            t.CancelReason = null;
            t.CurGroup = grp;
            bool ignored = false;
            foreach (IctOrder o in legs)
            {
                pendingOrders.Add(o);
                ordersBySignal[o.Signal] = o;
                Note(string.Format("place {0} {1} {2} @ {3} SL {4} TP {5} ({6})", o.Signal, t.Side == 1 ? "BUY LIMIT" : "SELL LIMIT",
                    o.Qty, o.Entry, o.Stop, o.Target, o.Kind));
                SetStopLoss(o.Signal, CalculationMode.Price, o.Stop, false);
                SetProfitTarget(o.Signal, CalculationMode.Price, o.Target);
                Order sent = t.Side == 1
                    ? EnterLongLimit(0, true, o.Qty, o.Entry, o.Signal)
                    : EnterShortLimit(0, true, o.Qty, o.Entry, o.Signal);
                if (sent == null) { ignored = true; break; }
                if (!o.Terminal) o.NtOrder = sent;
            }
            if (ignored)
            {
                // NinjaTrader ignored an order (managed order rules): pull the whole entry so nothing
                // half-placed is left working - the setup stays ready and is tried again on a later bar
                foreach (IctOrder o in legs)
                {
                    pendingOrders.Remove(o);
                    ordersBySignal.Remove(o.Signal);
                    if (!o.Terminal && o.NtOrder != null) CancelOrder(o.NtOrder);
                    o.Terminal = true;
                }
                if (t.CurGroup == grp)
                {
                    t.CurGroup = null;
                    if (t.State == PD) t.State = RD;
                }
                Note("entry order " + grp + " was not accepted by NinjaTrader - setup stays ready");
                return false;
            }
            if (t.CurGroup != grp || t.State != PD) return false;   // rejected at once (handled in OnOrderUpdate)
            if (drawOk) foreach (IctOrder o in legs) DrawOrder(o, Time[0]);
            return true;
        }

        private IctOrder NewLeg(IctTracker t, string signal, string grp, int leg, int qty, double target)
        {
            IctOrder o = new IctOrder();
            o.Signal = signal;
            o.Group = grp;
            o.Leg = leg;
            o.Setup = t.Setup;
            o.Side = t.Side;
            o.Tr = t;
            o.Entry = t.Entry;
            o.Stop = t.Stop;
            o.Target = target;
            o.Kind = t.IctZone.Kind;
            o.PlacedTime = Time[0];
            o.Qty = qty;
            return o;
        }

        // Move the working entry: same signal name with a new price modifies the live order
        private void AmendEntry(IctOrder o, IctTracker t)
        {
            o.Entry = t.Entry;
            o.Stop = t.Stop;
            o.Target = o.Leg == 2 ? t.Target2 : t.Target;
            o.Kind = t.IctZone.Kind;
            Note(string.Format("move {0} -> @ {1} SL {2} TP {3}", o.Signal, o.Entry, o.Stop, o.Target));
            SetStopLoss(o.Signal, CalculationMode.Price, o.Stop, false);
            SetProfitTarget(o.Signal, CalculationMode.Price, o.Target);
            Order sent = t.Side == 1
                ? EnterLongLimit(0, true, o.Qty, o.Entry, o.Signal)
                : EnterShortLimit(0, true, o.Qty, o.Entry, o.Signal);
            if (sent != null && !o.Terminal) o.NtOrder = sent;
        }

        // Cancels the order together with its other target leg (one trade = one group)
        private void CancelPendingOrder(IctOrder o, string why, bool revertToReady)
        {
            List<IctOrder> legs = PendingInGroup(o.Group);
            foreach (IctOrder leg in legs)
            {
                Note("cancel " + leg.Signal + ": " + why);
                leg.RevertToReadyOnCancel = revertToReady;
                pendingOrders.Remove(leg);
            }
            // update the setup first, so the cancel confirmations that follow do not touch it again
            if (o.Tr != null && o.Tr.CurGroup == o.Group && o.Tr.State == PD)
            {
                o.Tr.CurGroup = null;
                if (revertToReady)
                {
                    o.Tr.State = RD;
                    o.Tr.CancelReason = null;
                }
                else
                {
                    Finish(o.Tr, why);
                }
            }
            foreach (IctOrder leg in legs)
                if (leg.NtOrder != null) CancelOrder(leg.NtOrder);
        }

        private void ExitAtMarket(IctPos p, string why)
        {
            Note(string.Format("exit {0} at market ({1})", p.Ord.Signal, why));
            if (p.Ord.Side == 1) ExitLong(why, p.Ord.Signal);
            else ExitShort(why, p.Ord.Signal);
        }

        private void CloseTrackedPos(IctPos p)
        {
            if (!openPositions.Remove(p)) return;
            string raw = p.LastExitName;
            string why = raw == "Profit target" ? "Target"
                : raw == "Stop loss" ? "Stop loss"
                : string.IsNullOrEmpty(raw) ? "Exit" : raw;
            double px = p.ExitedQty > 0 ? p.ExitPrice : Close[0];
            double pts = (px - p.Entry) * p.Ord.Side;
            statTrades++;
            if (pts > 0) statWins++;
            statPoints += pts;
            Note(string.Format("CLOSED {0} @ {1} ({2}) {3:+0.00;-0.00} pts | total {4} closed, {5} wins, {6:+0.00;-0.00} pts",
                p.Ord.Signal, px, why, pts, statTrades, statWins, statPoints));
            if (drawOk) DrawExit(p, px, why, pts);
            IctTracker t = p.Ord.Tr;
            if (t != null) Finish(t, "trade closed: " + why);
            int used = TradesFor(p.Ord.Setup);
            if (used >= MaxTradesPerSetup)
                foreach (IctTracker x in trackers)
                    if (x.Setup == p.Ord.Setup && PreTrade(x)) Finish(x, "max trades for this setup reached");
        }

        protected override void OnOrderUpdate(Cbi.Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, Cbi.OrderState orderState, DateTime time, Cbi.ErrorCode error, string comment)
        {
            IctOrder o;
            if (!ordersBySignal.TryGetValue(order.Name, out o) || o.Terminal) return;
            o.NtOrder = order;
            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                o.Terminal = true;
                pendingOrders.Remove(o);
                o.NtOrder = null;
                IctTracker t = o.Tr;
                // only touch the setup if this is still its current order (a late cancel of an
                // older order must not disturb a newer one)
                if (t != null && t.CurGroup == o.Group)
                {
                    t.CurGroup = null;
                    if (t.State == PD)
                    {
                        if (o.RevertToReadyOnCancel)
                        {
                            t.State = RD;
                            t.CancelReason = null;
                        }
                        else
                        {
                            Finish(t, "entry order " + orderState);
                        }
                    }
                }
                // the unfilled rest of a partly filled entry is gone: close the record if already flat
                IctPos p = FindOpenPos(o.Signal);
                if (p != null && (p.ExitedQty >= p.FilledQty || Position.MarketPosition == MarketPosition.Flat))
                    CloseTrackedPos(p);
            }
            else if (orderState == OrderState.Filled)
            {
                o.Terminal = true;
                o.NtOrder = null;
            }
        }

        // no more entry fills can come for this position
        private static bool EntryDone(IctPos p)
        {
            return p.Ord.Terminal || p.FilledQty >= p.Ord.Qty;
        }

        protected override void OnExecutionUpdate(Cbi.Execution execution, string executionId, double price, int quantity,
            Cbi.MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution == null || execution.Order == null || quantity <= 0) return;
            string orderName = execution.Order.Name;
            IctOrder entryOrd;
            bool isEntry = ordersBySignal.TryGetValue(orderName, out entryOrd)
                && ((entryOrd.Side == 1 && execution.Order.OrderAction == OrderAction.Buy)
                    || (entryOrd.Side == -1 && execution.Order.OrderAction == OrderAction.SellShort));

            if (isEntry)
            {
                IctPos p = FindOpenPos(entryOrd.Signal);
                if (p == null)
                {
                    bool wasPending = pendingOrders.Remove(entryOrd);
                    if (!wasPending) Note("late fill for cancelled order " + entryOrd.Signal + " - managing the position");
                    IctTracker t = entryOrd.Tr;
                    if (t != null) { t.State = IT; t.Traded = true; t.CurGroup = entryOrd.Group; }
                    p = new IctPos();
                    p.Ord = entryOrd;
                    p.Entry = price;
                    p.FilledQty = quantity;
                    p.EntryIdx = bars.Count;   // the bar the fill happened in
                    p.EntryTime = Time[0];
                    p.EntryDay = day;
                    openPositions.Add(p);
                    // a trade counts once, even when Setup C's two target legs both fill
                    if (filledGroups.Add(entryOrd.Group))
                    {
                        tradesToday++;
                        if (entryOrd.Setup == "A") tradesA++; else if (entryOrd.Setup == "B") tradesB++; else tradesC++;
                    }
                    Note(string.Format("FILLED {0} @ {1}", entryOrd.Signal, price));

                    // Block opposite-direction entries while this position is open; enforce MaxTradesPerDay
                    // (never cancel the other target leg of this same trade)
                    foreach (IctOrder po in new List<IctOrder>(pendingOrders))
                    {
                        if (po.Group == entryOrd.Group || !pendingOrders.Contains(po)) continue;
                        if (tradesToday >= MaxTradesPerDay)
                            CancelPendingOrder(po, "max trades per day reached", false);
                        else if (po.Side != entryOrd.Side)
                            CancelPendingOrder(po, "opposite position open", true);
                    }
                }
                else
                {
                    double totalVal = p.Entry * p.FilledQty + price * quantity;
                    p.FilledQty += quantity;
                    p.Entry = totalVal / p.FilledQty;
                }
            }
            else if (openPositions.Count > 0)
            {
                string fromSig = execution.Order.FromEntrySignal;
                IctPos p = !string.IsNullOrEmpty(fromSig) ? FindOpenPos(fromSig) : null;
                if (p == null) p = openPositions[0];

                double totalExitVal = p.ExitPrice * p.ExitedQty + price * quantity;
                p.ExitedQty += quantity;
                p.ExitPrice = totalExitVal / p.ExitedQty;
                p.LastExitName = orderName;

                // with a partly filled entry still working, more contracts may come: keep the record
                if (p.ExitedQty >= p.FilledQty && EntryDone(p))
                    CloseTrackedPos(p);
            }
        }

        protected override void OnPositionUpdate(Cbi.Position position, double averagePrice, int quantity, Cbi.MarketPosition marketPosition)
        {
            if (marketPosition == MarketPosition.Flat && openPositions.Count > 0)
            {
                foreach (IctPos p in new List<IctPos>(openPositions))
                    if (EntryDone(p)) CloseTrackedPos(p);
            }
        }
        #endregion

        #region Drawing
        private SimpleFont font = new SimpleFont("Arial", 10);
        private Dictionary<Brush, Brush> opCache = new Dictionary<Brush, Brush>();

        // Same colour at ColorOpacity % (frozen, as NinjaTrader requires for drawing brushes).
        // Used for lines and box borders; price labels keep their full colour.
        private Brush Op(Brush b)
        {
            if (b == null) return b;
            Brush c;
            if (opCache.TryGetValue(b, out c)) return c;
            c = b.Clone();
            c.Opacity = Math.Max(0, Math.Min(100, ColorOpacity)) / 100.0;
            c.Freeze();
            opCache[b] = c;
            return c;
        }

        private DateTime TimeAt(int idx) { return bars[idx].T; }

        private void DrawSweep(IctTracker t)
        {
            string txt = t.Setup == "C" ? (t.Side == -1 ? "C range high" : "C range low") : t.Setup + " sweep";
            Draw.Text(this, P + t.Name + "sw", false, txt, TimeAt(t.ExtIdx), t.Ext,
                t.Side == -1 ? 12 : -12, Brushes.Orange, font, TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void DrawMss(IctTracker t)
        {
            Draw.Line(this, P + t.Name + "mss", false, TimeAt(t.MssRefIdx), t.MssPx, TimeAt(t.MssIdx), t.MssPx,
                Op(MssBrush), DashStyleHelper.Dash, 1);
            Draw.Text(this, P + t.Name + "msst", false, "mss(" + t.Setup.ToLower() + ")", TimeAt(t.MssIdx), t.MssPx,
                t.Side == -1 ? -10 : 10, MssBrush, font, TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void RemoveMssDrawings(IctTracker t)
        {
            RemoveDrawObject(P + t.Name + "mss");
            RemoveDrawObject(P + t.Name + "msst");
        }

        private void DrawZoneRect(string tag, IctZone z, DateTime end, Brush br, string label, bool unused)
        {
            Draw.Rectangle(this, tag, false, TimeAt(z.StartIdx), z.Top, end, z.Bot, Op(br), br, 20);
            Draw.Text(this, tag + "t", false, label, TimeAt(z.StartIdx), z.Top, 8, br, font, TextAlignment.Left,
                Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void DrawZones(IctTracker t)
        {
            RemoveZoneDrawings(t);
            DateTime end = bars[bars.Count - 1].T;
            if (t.IctZone == null)
            {
                if (t.Setup == "C" && t.Breaker != null)
                    DrawZoneRect(P + t.Name + "zb", t.Breaker, end, BreakerBrush, t.Setup + " breaker", true);
                return;
            }
            if (t.IctZone.Kind == "IFVG")
            {
                DrawZoneRect(P + t.Name + "z1", t.IctZone, end, IfvgBrush, t.Setup + " IFVG (entry " + t.Entry + ")", false);
                if (t.Setup == "C" && t.Breaker != null)
                    DrawZoneRect(P + t.Name + "zb", t.Breaker, end, BreakerBrush, t.Setup + " breaker", true);
                return;
            }
            bool brk = t.IctZone.Kind == "BREAKER";
            if (brk)
                DrawZoneRect(P + t.Name + "z1", t.IctZone, end, BreakerBrush, t.Setup + " breaker (entry " + t.Entry + ")", true);
            else if (t.Setup == "C" && t.Breaker != null)
                DrawZoneRect(P + t.Name + "zb", t.Breaker, end, BreakerBrush, t.Setup + " breaker", true);
            bool two = t.First != null && t.Last != null && t.First != t.Last;
            if (t.Last == null && !brk)
            {
                DrawZoneRect(P + t.Name + "z2", t.IctZone, end, FvgBrush, t.Setup + " new FVG (entry " + t.Entry + ")", false);
                return;
            }
            if (t.Last != null)
                DrawZoneRect(P + t.Name + "z2", t.Last, end, FvgBrush, t.Setup + (two ? " last FVG" : " FVG")
                    + (!brk && FvgPick == MnqIctWwFvgPick.Last ? " (entry " + t.Entry + ")" : ""), false);
            if (two)
                DrawZoneRect(P + t.Name + "z3", t.First, end, FvgBrush, t.Setup + " first FVG"
                    + (!brk && FvgPick == MnqIctWwFvgPick.First ? " (entry " + t.Entry + ")" : ""), false);
        }

        private void RemoveZoneDrawings(IctTracker t)
        {
            string[] tags = { "z1", "z1t", "z2", "z2t", "z3", "z3t", "zb", "zbt" };
            foreach (string s in tags) RemoveDrawObject(P + t.Name + s);
        }

        private void DrawOrder(IctOrder o, DateTime end)
        {
            string tg = P + o.Signal;
            Draw.Line(this, tg + "e", false, o.PlacedTime, o.Entry, end, o.Entry, Op(EntryBrush), DashStyleHelper.Solid, 2);
            Draw.Line(this, tg + "s", false, o.PlacedTime, o.Stop, end, o.Stop, Op(StopBrush), DashStyleHelper.Solid, 2);
            Draw.Line(this, tg + "t", false, o.PlacedTime, o.Target, end, o.Target, Op(TargetBrush), DashStyleHelper.Solid, 2);
            Draw.Text(this, tg + "et", false, (o.Side == 1 ? "BUY " : "SELL ") + o.Entry, end, o.Entry, 0, EntryBrush, font,
                TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            Draw.Text(this, tg + "st", false, "SL " + o.Stop, end, o.Stop, 0, StopBrush, font,
                TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            Draw.Text(this, tg + "tt", false, (o.Leg == 0 ? "TP " : "TP" + o.Leg + " ") + o.Target, end, o.Target, 0, TargetBrush, font,
                TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void DrawExit(IctPos p, double px, string why, double pts)
        {
            Draw.Text(this, P + p.Ord.Signal + "x", false, string.Format("{0} {1:+0.00;-0.00}", why, pts), Time[0], px,
                p.Ord.Side == 1 ? -14 : 14, pts > 0 ? TargetBrush : StopBrush, font, TextAlignment.Center,
                Brushes.Transparent, Brushes.Transparent, 0);
        }

        // Extend the live drawings to the current bar
        private void RefreshDrawings(IctBar bar)
        {
            if (EnableSetupA && !double.IsInfinity(aHi) && bar.M < Hm(AEntryEnd))
            {
                Draw.Rectangle(this, P + "RA", false, aBoxStart, aHi, bar.T, aLo, Op(RangeABrush), RangeABrush, 8);
                Draw.Text(this, P + "RAt", false, string.Format("Range A  H {0}  L {1}", aHi, aLo), aBoxStart, aHi, 10,
                    RangeABrush, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            }
            if (EnableSetupB && !double.IsInfinity(bHi) && bar.M < Hm(BEntryEnd))
            {
                Draw.Rectangle(this, P + "RB", false, bBoxStart, bHi, bar.T, bLo, Op(RangeBBrush), RangeBBrush, 8);
                Draw.Text(this, P + "RBt", false, string.Format("Range B  H {0}  L {1}", bHi, bLo), bBoxStart, bLo, -10,
                    RangeBBrush, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            }
            if (EnableSetupC && !double.IsInfinity(cHi) && bar.M < Hm(CRangeEnd))
            {
                Draw.Rectangle(this, P + "RC", false, cBoxStart, cHi, bar.T, cLo, Op(RangeCBrush), RangeCBrush, 8);
                Draw.Text(this, P + "RCt", false, string.Format("Range C  H {0}  L {1}", cHi, cLo), cBoxStart, cHi, 10,
                    RangeCBrush, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            }
            foreach (IctTracker t in trackers)
                if (((t.State == RD || t.State == PD || t.State == IT) && t.IctZone != null)
                    || (t.Setup == "C" && t.State == SZ && t.Breaker != null))
                    DrawZones(t);
            foreach (IctOrder o in pendingOrders) DrawOrder(o, bar.T);
            foreach (IctPos p in openPositions) DrawOrder(p.Ord, bar.T);
        }
        #endregion

        #region Properties
        [NinjaScriptProperty]
        [Display(Name = "Enable Setup A", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 1)]
        public bool EnableSetupA { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 2)]
        public int ARangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end (HHMM)", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 3)]
        public int ARangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Sweep window start (HHMM)", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 4)]
        public int ASweepStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Sweep window end (HHMM)", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 5)]
        public int ASweepEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window start (HHMM)", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 6)]
        public int AEntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window end (HHMM)", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 7)]
        public int AEntryEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move entry to a new FVG", Description = "If the FVG entry is not reached and price prints a new FVG further along, move the order to the new FVG's midpoint.", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 9)]
        public bool AFollowNewFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move entry to a new IFVG", Description = "If the FVG midpoint is not reached and an IFVG forms further along, move the order to the IFVG's starting point. The newest zone wins.", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 12)]
        public bool AFollowNewIfvg { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "New FVG min distance (points)", Description = "Move only if the new FVG midpoint is at least this far beyond the current entry (first FVG). 0 = any distance.", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 10)]
        public double ANewFvgMinDistance { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "New FVG max distance (points)", Description = "Move only if the new FVG midpoint is at most this far beyond the current entry. 0 = no limit.", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 11)]
        public double ANewFvgMaxDistance { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Max entry moves", Description = "How many times the order may move to a new FVG / IFVG after each MSS. 1 = first FVG -> second FVG only. 0 = never move.", GroupName = "1. Setup A (7-10 range, 5m sweep)", Order = 13)]
        public int AMaxEntryMoves { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable Setup B", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 1)]
        public bool EnableSetupB { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range candle start (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 2)]
        public int BRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range candle end (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 3)]
        public int BRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Sweep candle start (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 4)]
        public int BSweepStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Sweep candle end (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 5)]
        public int BSweepEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "MSS allowed from (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 6)]
        public int BMssStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window start (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 7)]
        public int BEntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window end (HHMM)", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 8)]
        public int BEntryEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MSS candle must close inside the 8am range", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 9)]
        public bool BMssCloseInsideRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel unfilled B if 9am candle closes outside", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 10)]
        public bool BCancelIfHourClosesOutside { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade only after 9am candle closed inside 8am range", Description = "B orders are sent from 10:00, once the 9am candle has closed inside the 8am range.", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 14)]
        public bool BWaitForHourlyClose { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Disable Setup B for day if target hit before entry", Description = "If Setup B's target is reached without entry or before the entry window starts, cancel any Setup B limit order and do not trade Setup B for the rest of the day.", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 15)]
        public bool BCancelDayIfTargetBeforeEntry { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "SL / TP from the hourly candles", Description = "Buy: SL = 9am candle low, TP = 8am candle high. Sell: SL = 9am candle high, TP = 8am candle low. Off = same points rules as Setup A.", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 11)]
        public bool BStopTargetFromCandles { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Max stop (points) - ignore setup if wider", Description = "If the 9am-candle stop is further than this from the entry, the Setup B trade is not taken.", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 12)]
        public double BMaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Contracts", Description = "Contracts per Setup B trade.", GroupName = "2. Setup B (8am range, 9am sweep)", Order = 13)]
        public int BContracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enable Setup C", GroupName = "2b. Setup C (10-12 range reversal)", Order = 1)]
        public bool EnableSetupC { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", GroupName = "2b. Setup C (10-12 range reversal)", Order = 2)]
        public int CRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end (HHMM)", GroupName = "2b. Setup C (10-12 range reversal)", Order = 3)]
        public int CRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window start (HHMM)", GroupName = "2b. Setup C (10-12 range reversal)", Order = 4)]
        public int CEntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window end (HHMM)", GroupName = "2b. Setup C (10-12 range reversal)", Order = 5)]
        public int CEntryEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time (HHMM)", Description = "An open Setup C trade is closed at this time.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 6)]
        public int CFlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Target 1 (points)", Description = "Profit target of the first Setup C order (the 'Contracts at target 1').", GroupName = "2b. Setup C (10-12 range reversal)", Order = 8)]
        public double CTargetPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Max stop (points)", Description = "Stop = range high (sell) / range low (buy), capped at this many points. Same stop for both targets.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 7)]
        public double CMaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Contracts at target 1", Description = "Contracts that exit at target 1.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 9)]
        public int CContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Target 2 (points)", Description = "Profit target of the second Setup C order.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 10)]
        public double CTarget2Points { get; set; }

        [NinjaScriptProperty]
        [Range(0, int.MaxValue)]
        [Display(Name = "Contracts at target 2", Description = "Contracts that exit at target 2. 0 = one target only (target 1).", GroupName = "2b. Setup C (10-12 range reversal)", Order = 11)]
        public int CContractsTarget2 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move entry to a 2nd / new FVG", Description = "If the first FVG entry is not reached and price prints a new FVG further along, move the Setup C order to the new FVG.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 12)]
        public bool CFollowNewFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move entry to a new IFVG", Description = "If the first entry is not reached and an IFVG forms further along, move the Setup C order to the IFVG.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 13)]
        public bool CFollowNewIfvg { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "New FVG min distance (points)", Description = "Move Setup C only if the new FVG entry is at least this far beyond the current entry. 0 = any distance.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 14)]
        public double CNewFvgMinDistance { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "New FVG max distance (points)", Description = "Move Setup C only if the new FVG entry is at most this far beyond the current entry. 0 = no limit.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 15)]
        public double CNewFvgMaxDistance { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Max entry moves", Description = "How many times the Setup C orders may move to a new FVG / IFVG after each MSS. 1 = first FVG -> second FVG only. 0 = never move.", GroupName = "2b. Setup C (10-12 range reversal)", Order = 16)]
        public int CMaxEntryMoves { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Contracts - Setup A", GroupName = "3. Trade rules", Order = 1)]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Target (points) - Setup A", GroupName = "3. Trade rules", Order = 2)]
        public double TargetPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Max stop (points) - Setup A FVG / breaker", Description = "Setup A trades entered on an FVG midpoint or a breaker: stop = sweep high/low, capped at this many points.", GroupName = "3. Trade rules", Order = 3)]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Max stop (points) - Setup A IFVG entries", Description = "Setup A trades entered on an IFVG: stop = sweep high/low, capped at this many points (FVG / breaker entries use the max stop above).", GroupName = "3. Trade rules", Order = 4)]
        public double IfvgMaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, int.MaxValue)]
        [Display(Name = "Stop buffer beyond swing (ticks)", GroupName = "3. Trade rules", Order = 5)]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing (candles before & after)", GroupName = "3. Trade rules", Order = 6)]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enter from FVG", Description = "FVGs between the swing and the MSS candle: Last = nearest the MSS, First = nearest the swing.", GroupName = "3. Trade rules", Order = 7)]
        public MnqIctWwFvgPick FvgPick { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "FVG entry price", GroupName = "3. Trade rules", Order = 8)]
        public MnqIctWwFvgEntry FvgEntry { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "IFVG entry price", Description = "Used only when there is no FVG. Starting point = the edge price reaches first.", GroupName = "3. Trade rules", Order = 9)]
        public MnqIctWwIfvgEntry IfvgEntry { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use breaker block", Description = "Breaker = wick to wick. Buy: its entry below the FVG -> enter at the breaker. Sell: mirror image.", GroupName = "3. Trade rules", Order = 10)]
        public bool UseBreaker { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker entry price", Description = "Midpoint = 50% of the breaker's wick-to-wick range. Edge = first touch (its high for a buy, its low for a sell).", GroupName = "3. Trade rules", Order = 11)]
        public MnqIctWwBreakerEntry BreakerEntry { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Breaker search (candles back from broken swing)", GroupName = "3. Trade rules", Order = 12)]
        public int BreakerLookback { get; set; }

        [NinjaScriptProperty]
        [Range(1, 60)]
        [Display(Name = "Bars to find a zone after MSS", GroupName = "3. Trade rules", Order = 13)]
        public int ZoneSearchBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "IFVG lookback before sweep (bars)", GroupName = "3. Trade rules", Order = 14)]
        public int IfvgLookback { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel order if target hit before fill", GroupName = "3. Trade rules", Order = 16)]
        public bool CancelIfTargetFirst { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time (HHMM) - Setup A / B", GroupName = "3. Trade rules", Order = 17)]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Max trades per day", Description = "Across Setup A, B and C together.", GroupName = "3. Trade rules", Order = 18)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per setup", GroupName = "3. Trade rules", Order = 19)]
        public int MaxTradesPerSetup { get; set; }

        [Display(Name = "Show drawings", GroupName = "4. Display", Order = 1)]
        public bool ShowDrawings { get; set; }

        [Range(1, 365)]
        [Display(Name = "Days to draw", GroupName = "4. Display", Order = 2)]
        public int DrawDaysBack { get; set; }

        [Display(Name = "Print events to Output window", GroupName = "4. Display", Order = 3)]
        public bool PrintEvents { get; set; }

        [Range(0, 100)]
        [Display(Name = "Colour opacity (%)", Description = "Opacity of lines and box borders (box fills stay light, price labels stay fully visible).", GroupName = "4. Display", Order = 4)]
        public int ColorOpacity { get; set; }

        [XmlIgnore]
        [Display(Name = "Range A", GroupName = "5. Colors", Order = 1)]
        public Brush RangeABrush { get; set; }
        [Browsable(false)]
        public string RangeABrushSerializable { get { return Serialize.BrushToString(RangeABrush); } set { RangeABrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Range B", GroupName = "5. Colors", Order = 2)]
        public Brush RangeBBrush { get; set; }
        [Browsable(false)]
        public string RangeBBrushSerializable { get { return Serialize.BrushToString(RangeBBrush); } set { RangeBBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Range C", GroupName = "5. Colors", Order = 10)]
        public Brush RangeCBrush { get; set; }
        [Browsable(false)]
        public string RangeCBrushSerializable { get { return Serialize.BrushToString(RangeCBrush); } set { RangeCBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "FVG", GroupName = "5. Colors", Order = 3)]
        public Brush FvgBrush { get; set; }
        [Browsable(false)]
        public string FvgBrushSerializable { get { return Serialize.BrushToString(FvgBrush); } set { FvgBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "IFVG", GroupName = "5. Colors", Order = 4)]
        public Brush IfvgBrush { get; set; }
        [Browsable(false)]
        public string IfvgBrushSerializable { get { return Serialize.BrushToString(IfvgBrush); } set { IfvgBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Breaker block", GroupName = "5. Colors", Order = 5)]
        public Brush BreakerBrush { get; set; }
        [Browsable(false)]
        public string BreakerBrushSerializable { get { return Serialize.BrushToString(BreakerBrush); } set { BreakerBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "MSS", GroupName = "5. Colors", Order = 6)]
        public Brush MssBrush { get; set; }
        [Browsable(false)]
        public string MssBrushSerializable { get { return Serialize.BrushToString(MssBrush); } set { MssBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Entry", GroupName = "5. Colors", Order = 7)]
        public Brush EntryBrush { get; set; }
        [Browsable(false)]
        public string EntryBrushSerializable { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Stop loss", GroupName = "5. Colors", Order = 8)]
        public Brush StopBrush { get; set; }
        [Browsable(false)]
        public string StopBrushSerializable { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Take profit", GroupName = "5. Colors", Order = 9)]
        public Brush TargetBrush { get; set; }
        [Browsable(false)]
        public string TargetBrushSerializable { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }
        #endregion
    }
}