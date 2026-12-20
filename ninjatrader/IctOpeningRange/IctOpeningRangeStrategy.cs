// =====================================================================================
//  IctOpeningRangeStrategy  -  NinjaTrader 8 strategy (MNQ / MGC, buys and sells)
//
//  The ICT opening range model, made mechanical. All times New York.
//
//    1. Range    : a 30-minute opening range. Auto picks the AM range (9:30-10:00) for MNQ / NQ
//                  and the New York kill zone range (7:00-7:30) for MGC / GC. London (1:30-2:00),
//                  PM (13:30-14:00) or custom times can be chosen. It marks the opening price,
//                  high, low, midpoint (CE), quadrants and standard deviation projections.
//    2. Raid     : price takes liquidity first. During the range: the high / low of the hour
//                  before the range. After the range: the range high / low (false breakout).
//                  Taking a HIGH sets up a SELL, taking a LOW sets up a BUY.
//    3. MSS      : a candle closes through the last swing that formed before the raid extreme.
//    4. FVG      : a fair value gap in the trade direction, made by a displacement candle
//                  (body >= 1.5 x the average body), after the raid extreme.
//    5. Order    : limit at the FVG edge (or its midpoint), only inside the entry window and
//                  never in the news blackout. Stop beyond the raid extreme (+ buffer).
//    6. Target   : the first standard deviation projection of the range (range low / high,
//                  then 0.5, 1, 1.5, 2, 2.5 SD) that pays at least the minimum reward : risk.
//    7. Risk     : contracts sized from the $ risk per trade, never more than the $ left before
//                  the daily loss limit; max trades a day; stop for the day after a win;
//                  flat at the flatten time.
//
//  Invalidations (cancel / reset): a new extreme beyond the raid, the FVG closed through, the
//  target reached before the fill, no MSS or no displacement FVG in time, range too small or
//  too large, against the midnight open (if that filter is on), news dates.
//
//  Run it on a 1-minute chart. Bar times are converted to New York time, so the PC time zone
//  does not matter.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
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
    public enum IctOrSession
    {
        Auto,         // MNQ / NQ -> AM session, MGC / GC -> NY kill zone
        London,       // 01:30-02:00
        NyKillZone,   // 07:00-07:30
        AmSession,    // 09:30-10:00
        PmSession,    // 13:30-14:00
        Custom        // the custom times below
    }

    public enum IctOrEntry
    {
        FvgEdge,      // the FVG edge price reaches first on the retrace (more fills)
        FvgMidpoint   // the FVG midpoint (consequent encroachment, better price, fewer fills)
    }

    public enum IctOrTarget
    {
        StandardDeviation,  // first SD projection of the range that pays the minimum reward : risk
        FixedRR             // a fixed multiple of the risk
    }

    public enum IctOrBias
    {
        Off,
        MidnightOpen        // sell only above the midnight open (premium), buy only below it (discount)
    }

    public class IctOpeningRangeStrategy : Strategy
    {
        #region Private types and fields

        private const string LongSignal = "ICT OR Long";
        private const string ShortSignal = "ICT OR Short";
        private const string FlatName = "ICT OR flatten";

        // side states
        private const int WK = 0;   // waiting for a liquidity raid
        private const int WM = 1;   // raided, waiting for the MSS
        private const int WF = 2;   // MSS done, waiting for a displacement FVG
        private const int RD = 3;   // FVG found: order ready / working
        private const int IT = 4;   // in the trade
        private const int DN = 5;   // done for the day

        private class Fvg
        {
            public double Top, Bottom;
            public int Dir;              // +1 bullish, -1 bearish
            public int CreatedBar;       // third candle
            public int MidBar;           // the candle that made the gap
            public bool Displaced;       // the middle candle is a displacement candle
            public int BrokenBar = -1;   // a candle closed through its far side
        }

        private class Swing
        {
            public int Bar;
            public int Conf;
            public double Price;
        }

        private class Side
        {
            public int Dir;              // -1 sell (raids highs), +1 buy (raids lows)
            public string Name;
            public int State = DN;
            public double Ext;           // raid extreme
            public int ExtBar = -1;
            public double Level;         // the liquidity that was taken
            public string LevelName;
            public int SweepBar = -1;
            public int MssBar = -1, SwingBar = -1;
            public double MssLevel;
            public Fvg F;
            public int ReadyBar = -1;
            public bool Priced;
            public double Entry, Stop, Target, Risk;
            public string TargetName;
            public double RearmLevel = double.NaN;   // after a reset: needs a raid beyond this
            public int PricedBar = -1;   // order first sent (drawing start)
            public int TradeNo;
            public bool BeDone;
            public double PnlAtEntry;
            public int Qty;
        }

        private TimeZoneInfo nyTz;
        private readonly List<Fvg> fvgs = new List<Fvg>();
        private readonly List<Swing> swingHighs = new List<Swing>();
        private readonly List<Swing> swingLows = new List<Swing>();
        private Side sell, buy;
        private Side working;          // side whose entry order is working or filled
        private Order entryOrder;

        // session times (minutes after midnight NY), resolved in DataLoaded
        private int orS, orE, enS, enE, flatM;
        private string sessionName;
        private double minRange, maxRange, stopBuffer, minStop;
        private HashSet<DateTime> noTradeDates = new HashSet<DateTime>();
        private List<int> newsTimes = new List<int>();

        // the day
        private DateTime curDate = DateTime.MinValue;
        private string dayKey = "";
        private double midnightOpen;
        private double preHi, preLo;
        private int preStartBar;
        private double orOpen, orHi, orLo;
        private int orStartBar;
        private bool rangeDone, rangeOk;
        private double dayHi, dayLo;
        private Fvg firstPfvg;
        private int tradesToday, winsToday;
        private double dayPnl;
        private int seenTrades;
        private bool stoppedForDay;
        private string stopReason = "";

        // drawing
        private Brush textBrush;
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";
        private int lastCloseMin;
        private int lastExitKind;      // 1 target, 2 stop, 3 flatten
        private double lastExitPrice;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT opening range: raid of liquidity, MSS, displacement FVG entry, standard deviation targets. "
                            + "Buys and sells. Prop-firm risk rules (risk per trade, daily loss limit, stop after a win).";
                Name = "IctOpeningRangeStrategy";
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
                BarsRequiredToTrade = 30;
                IsInstantiatedOnEachOptimizationIteration = true;

                // 1. Session
                OpeningRange = IctOrSession.Auto;
                CustomRangeStart = 930;
                CustomRangeEnd = 1000;
                CustomEntryStart = 1000;
                CustomEntryEnd = 1100;
                CustomFlatten = 1200;
                LiquidityLookbackMinutes = 60;
                NewsTimes = "0830,1000";
                NewsBlackoutMinutes = 2;
                NoTradeDates = "";

                // 2. Setup
                MinRangePoints = 0;
                MaxRangePoints = 0;
                SwingStrength = 2;
                SwingLookbackBars = 30;
                MaxBarsToMss = 30;
                DisplacementFactor = 1.5;
                DisplacementAvgBars = 20;
                MinFvgTicks = 2;
                FvgAfterMssBars = 3;
                EntryAt = IctOrEntry.FvgEdge;
                Bias = IctOrBias.Off;

                // 3. Exits
                StopBufferPoints = 0;
                MinStopPoints = 0;
                TargetMode = IctOrTarget.StandardDeviation;
                MinRR = 2.0;
                MaxSd = 2.5;
                FixedRR = 2.0;
                BreakevenAtR = 0;

                // 4. Risk (prop firm)
                RiskPerTrade = 200;
                FixedContracts = 1;
                MaxContracts = 10;
                DailyLossLimit = 400;
                DailyProfitTarget = 0;
                MaxTradesPerDay = 2;
                StopAfterWin = true;
                CommissionPerContract = 1.0;
                SlippageTicks = 1;

                // 5. Display
                PrintEvents = true;
                ShowDrawings = true;
                ShowProjections = true;
                BoxOpacity = 30;
                LabelTextSize = 9;
                StatusTextSize = 10;
            }
            else if (State == State.Historical)
            {
                if (ChartControl != null)
                    textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.DataLoaded)
            {
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch (Exception) { nyTz = Core.Globals.GeneralOptions.TimeZoneInfo; }
                labelFont = new SimpleFont("Arial", LabelTextSize);
                statusFont = new SimpleFont("Arial", StatusTextSize);
                sell = new Side(); sell.Dir = -1; sell.Name = "Sell";
                buy = new Side(); buy.Dir = 1; buy.Name = "Buy";
                ResolveSession();
                ResolveInstrument();
                ParseLists();
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || CurrentBar < Math.Max(2 * SwingStrength + 3, DisplacementAvgBars + 3))
                return;

            DateTime ny = ToNy(Time[0]);
            DateTime barStart = ny.AddMinutes(-BarMinutes());
            int startMin = MinuteOfDay(barStart);
            int closeMin = MinuteOfDay(ny);
            lastCloseMin = closeMin;
            NewDayCheck(barStart.Date, startMin);

            SyncTrades();
            UpdateSwings();
            UpdateFvgs();

            // liquidity before the range
            if (startMin >= orS - LiquidityLookbackMinutes && startMin < orS)
            {
                if (preStartBar < 0) preStartBar = CurrentBar;
                preHi = Math.Max(preHi, High[0]);
                preLo = Math.Min(preLo, Low[0]);
            }

            // the opening range
            if (startMin >= orS && startMin < orE)
            {
                if (orStartBar < 0)
                {
                    orStartBar = CurrentBar;
                    orOpen = Open[0];
                    if (!stoppedForDay)
                    {
                        Start(sell);
                        Start(buy);
                    }
                    Note("range started, open " + Px(orOpen) + (preHi > double.MinValue
                         ? "; liquidity above " + Px(preHi) + ", below " + Px(preLo) : ""));
                }
                orHi = Math.Max(orHi, High[0]);
                orLo = Math.Min(orLo, Low[0]);
            }
            if (orStartBar >= 0 && startMin >= orS)
            {
                dayHi = Math.Max(dayHi, High[0]);
                dayLo = Math.Min(dayLo, Low[0]);
            }
            if (!rangeDone && orStartBar >= 0 && closeMin >= orE)
            {
                rangeDone = true;
                double size = orHi - orLo;
                rangeOk = size >= minRange && size <= maxRange;
                Note(string.Format("range done: high {0} low {1} size {2}{3}", Px(orHi), Px(orLo), Px(size),
                     rangeOk ? "" : " - outside " + Px(minRange) + "-" + Px(maxRange) + ", no trades today"));
                if (!rangeOk)
                {
                    StopSide(sell, "range size");
                    StopSide(buy, "range size");
                }
            }

            if (working != null && working.State == IT && Position.MarketPosition == MarketPosition.Flat)
                CloseTrade(working);

            CheckDayLimits();
            Step(sell, startMin, closeMin);
            Step(buy, startMin, closeMin);
            ManageOrders(closeMin);
            Breakeven();

            if (closeMin >= flatM && closeMin < flatM + 60 && Position.MarketPosition != MarketPosition.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long) ExitLong(FlatName, LongSignal);
                else ExitShort(FlatName, ShortSignal);
                Note("flat at " + MinText(flatM));
            }

            if (ShowDrawings)
                DrawAll(startMin, closeMin);
        }

        #region Day, limits, sizing

        private void NewDayCheck(DateTime date, int startMin)
        {
            if (date == curDate)
                return;
            curDate = date;
            dayKey = date.ToString("yyyyMMdd");
            midnightOpen = startMin < 60 ? Open[0] : double.NaN;
            preHi = double.MinValue; preLo = double.MaxValue; preStartBar = -1;
            orHi = double.MinValue; orLo = double.MaxValue; orStartBar = -1; orOpen = 0;
            dayHi = double.MinValue; dayLo = double.MaxValue;
            rangeDone = false; rangeOk = false;
            firstPfvg = null;
            tradesToday = 0; winsToday = 0; dayPnl = 0;
            stoppedForDay = false; stopReason = "";
            foreach (Side s in new[] { sell, buy })
            {
                s.State = DN;
                s.TradeNo = 0;
                ResetSetup(s);
                s.RearmLevel = double.NaN;
            }
            if (noTradeDates.Contains(date))
            {
                stoppedForDay = true;
                stopReason = "no-trade date";
                Note("no-trade date (news): no trades today");
            }
        }

        private void Start(Side s)
        {
            ResetSetup(s);
            s.RearmLevel = double.NaN;
            s.State = WK;
        }

        /// <summary>Add closed trades to today's P&L (net of commission).</summary>
        private void SyncTrades()
        {
            int n = SystemPerformance.AllTrades.Count;
            while (seenTrades < n)
            {
                Trade t = SystemPerformance.AllTrades[seenTrades];
                dayPnl += t.ProfitCurrency - t.Commission;
                seenTrades++;
            }
        }

        private void CloseTrade(Side s)
        {
            working = null;
            double pnl = dayPnl - s.PnlAtEntry;
            s.TradeNo++;
            if (pnl > 0) winsToday++;
            string how = lastExitKind == 1 ? "target" : lastExitKind == 2 ? (s.BeDone ? "breakeven stop" : "stop") : "flatten";
            lastExitKind = 0;
            Note(string.Format("{0}: trade closed at the {1} ({2}), {3}{4:0.00} $, day {5:0.00} $", s.Name, how, Px(lastExitPrice),
                               pnl >= 0 ? "+" : "", pnl, dayPnl));
            s.State = DN;   // the trade's drawings keep their tags (TradeNo moved on)
            if (pnl > 0 && StopAfterWin)
                StopDay("a winning trade - done for the day");
            else if (tradesToday >= MaxTradesPerDay)
                StopDay("max " + MaxTradesPerDay + " trades a day");
            else
            {
                // this side needs a fresh raid beyond the day's extreme
                s.State = WK;
                ResetSetup(s);
                s.RearmLevel = s.Dir < 0 ? dayHi : dayLo;
            }
        }

        private void CheckDayLimits()
        {
            if (stoppedForDay)
                return;
            if (DailyLossLimit > 0 && dayPnl <= -DailyLossLimit + 1e-9)
                StopDay("daily loss limit " + DailyLossLimit + " $ reached");
            else if (DailyProfitTarget > 0 && dayPnl >= DailyProfitTarget)
                StopDay("daily profit target " + DailyProfitTarget + " $ reached");
        }

        private void StopDay(string why)
        {
            if (!stoppedForDay)
                Note("stopped for the day: " + why);
            stoppedForDay = true;
            stopReason = why;
            StopSide(sell, why);
            StopSide(buy, why);
        }

        private void StopSide(Side s, string why)
        {
            if (s.State == IT)
                return;
            if (s.State == RD)
            {
                CancelSide(s, why);
                RemoveDrawings(s);
            }
            Finish(s, why);
        }

        /// <summary>Contracts for this risk: $ risk per trade (or fixed), never more than the $ left before the daily loss limit.</summary>
        private int SizeFor(Side s, out string why)
        {
            why = "";
            double pv = Instrument.MasterInstrument.PointValue;
            double perContract = (s.Risk + SlippageTicks * TickSize) * pv + CommissionPerContract;
            double left = DailyLossLimit > 0 ? DailyLossLimit + dayPnl : double.MaxValue;
            int qty;
            if (RiskPerTrade > 0)
                qty = (int)Math.Floor(Math.Min(RiskPerTrade, left) / perContract + 1e-9);
            else
            {
                qty = FixedContracts;
                if (qty * perContract > left)
                    qty = (int)Math.Floor(left / perContract + 1e-9);
            }
            qty = Math.Min(qty, MaxContracts);
            if (qty < 1)
                why = string.Format("1 contract risks {0:0.00} $, more than the {1:0.00} $ allowed", perContract,
                                    RiskPerTrade > 0 ? Math.Min(RiskPerTrade, left) : left);
            return qty;
        }

        #endregion

        #region Setup

        private void ResetSetup(Side s)
        {
            s.ExtBar = -1;
            s.SweepBar = -1;
            s.MssBar = -1;
            s.SwingBar = -1;
            s.F = null;
            s.ReadyBar = -1;
            s.Priced = false;
            s.PricedBar = -1;
            s.BeDone = false;
        }

        /// <summary>The setup failed: wait for a new raid beyond the day's extreme (or the old raid extreme).</summary>
        private void Reset(Side s, string why)
        {
            RemoveDrawings(s);
            Note(s.Name + ": " + why + " - waiting for a new raid");
            double ext = s.ExtBar >= 0 ? s.Ext : (s.Dir < 0 ? dayHi : dayLo);
            s.RearmLevel = s.Dir < 0 ? Math.Max(ext, dayHi) : Math.Min(ext, dayLo);
            ResetSetup(s);
            s.State = WK;
        }

        /// <summary>The liquidity a raid must take: before the range is done, the hour before it;
        /// after, the range high / low. After a reset, also beyond the rearm level.</summary>
        private double LiquidityLevel(Side s, out string name)
        {
            double lvl;
            if (!rangeDone)
            {
                lvl = s.Dir < 0 ? preHi : preLo;
                name = s.Dir < 0 ? "pre-range high" : "pre-range low";
                if (preStartBar < 0)
                    lvl = double.NaN;
            }
            else
            {
                lvl = s.Dir < 0 ? orHi : orLo;
                name = s.Dir < 0 ? "range high" : "range low";
            }
            if (!double.IsNaN(s.RearmLevel))
            {
                if (double.IsNaN(lvl) || (s.Dir < 0 ? s.RearmLevel > lvl : s.RearmLevel < lvl))
                {
                    lvl = s.RearmLevel;
                    name = s.Dir < 0 ? "session high" : "session low";
                }
            }
            return lvl;
        }

        private void Step(Side s, int startMin, int closeMin)
        {
            if (s.State == IT || s.State == DN || orStartBar < 0)
                return;
            int d = s.Dir;

            if (closeMin >= enE)
            {
                if (s.State == RD)
                {
                    CancelSide(s, "entry window over");
                    RemoveDrawings(s);
                }
                Finish(s, "entry window over");
                return;
            }

            double extreme = d < 0 ? High[0] : Low[0];
            if (s.State == WK)
            {
                string name;
                double level = LiquidityLevel(s, out name);
                if (double.IsNaN(level) || !(d < 0 ? High[0] > level : Low[0] < level))
                    return;
                ResetSetup(s);
                s.Level = level;
                s.LevelName = name;
                s.Ext = extreme;
                s.ExtBar = CurrentBar;
                s.SweepBar = CurrentBar;
                s.State = WM;
                Note(s.Name + ": raid of the " + name + " " + Px(level));
            }
            else if (d < 0 ? High[0] > s.Ext : Low[0] < s.Ext)
            {
                // the raid is still running: new extreme, look for a new MSS
                if (s.State == RD)
                {
                    CancelSide(s, "new extreme");
                    RemoveDrawings(s);
                }
                s.Ext = extreme;
                s.ExtBar = CurrentBar;
                s.MssBar = -1;
                s.SwingBar = -1;
                s.F = null;
                s.Priced = false;
                s.State = WM;
            }

            if (s.State == WM)
            {
                if (CurrentBar - s.ExtBar > MaxBarsToMss)
                {
                    Reset(s, "no MSS within " + MaxBarsToMss + " bars");
                    return;
                }
                Swing sw = LatestSwing(d < 0 ? swingLows : swingHighs, s.ExtBar, s.ExtBar - SwingLookbackBars);
                if (sw == null || !(d < 0 ? Close[0] < sw.Price : Close[0] > sw.Price))
                    return;
                s.MssBar = CurrentBar;
                s.MssLevel = sw.Price;
                s.SwingBar = sw.Bar;
                s.State = WF;
                Note(s.Name + ": MSS, close " + Px(Close[0]) + " through swing " + Px(sw.Price));
            }

            if (s.State == WF)
            {
                Fvg f = FindDisplacementFvg(s);
                if (f != null)
                {
                    s.F = f;
                    s.ReadyBar = CurrentBar;
                    s.Priced = false;
                    s.State = RD;
                    Note(string.Format("{0}: displacement FVG {1}-{2}", s.Name, Px(f.Bottom), Px(f.Top)));
                }
                else
                {
                    if (CurrentBar - s.MssBar >= FvgAfterMssBars)
                        Reset(s, "no displacement FVG at the MSS");
                    return;
                }
            }

            if (s.State == RD)
            {
                bool failed = d < 0 ? Close[0] > s.F.Top : Close[0] < s.F.Bottom;
                if (failed)
                {
                    CancelSide(s, "FVG closed through");
                    RemoveDrawings(s);
                    Reset(s, "FVG closed through");
                    return;
                }
                if (!s.Priced)
                {
                    if (!rangeDone)
                        return;   // targets come from the finished range
                    string why;
                    if (!PriceSetup(s, out why))
                    {
                        RemoveDrawings(s);
                        Reset(s, why);
                    }
                    return;
                }
                bool targetFirst = d < 0 ? Low[0] <= s.Target : High[0] >= s.Target;
                if (targetFirst && CurrentBar > s.ReadyBar)
                {
                    CancelSide(s, "target reached before the fill");
                    RemoveDrawings(s);
                    Reset(s, "target reached before the fill");
                }
            }
        }

        /// <summary>Entry at the FVG, stop beyond the raid extreme, target at a standard deviation projection.</summary>
        private bool PriceSetup(Side s, out string why)
        {
            why = "";
            int d = s.Dir;
            Fvg f = s.F;
            double entry = EntryAt == IctOrEntry.FvgEdge ? (d < 0 ? f.Bottom : f.Top) : (f.Top + f.Bottom) / 2;
            entry = Instrument.MasterInstrument.RoundToTickSize(entry);
            double stop = s.Ext - d * stopBuffer;
            double risk = (entry - stop) * d;
            if (risk < minStop)
            {
                stop = entry - d * minStop;
                risk = minStop;
            }
            double ticks = stop / TickSize;
            stop = (d > 0 ? Math.Floor(ticks + 1e-9) : Math.Ceiling(ticks - 1e-9)) * TickSize;
            stop = Instrument.MasterInstrument.RoundToTickSize(stop);
            risk = (entry - stop) * d;
            if (risk <= 0)
            {
                why = "no room between the FVG and the raid extreme";
                return false;
            }

            if (Bias == IctOrBias.MidnightOpen && !double.IsNaN(midnightOpen)
                && (d < 0 ? entry < midnightOpen : entry > midnightOpen))
            {
                why = (d < 0 ? "sell below" : "buy above") + " the midnight open " + Px(midnightOpen);
                return false;
            }

            double target = double.NaN;
            string tname = "";
            if (TargetMode == IctOrTarget.FixedRR)
            {
                target = entry + d * FixedRR * risk;
                tname = FixedRR.ToString("0.#") + "R";
            }
            else
            {
                double r = orHi - orLo;
                double baseLevel = d < 0 ? orLo : orHi;
                for (double k = 0; k <= MaxSd + 1e-9; k += 0.5)
                {
                    double lvl = baseLevel + d * k * r;
                    if ((lvl - entry) * d >= MinRR * risk - 1e-9)
                    {
                        target = lvl;
                        tname = k == 0 ? (d < 0 ? "range low" : "range high") : (d < 0 ? "-" : "+") + k.ToString("0.0") + " SD";
                        break;
                    }
                }
                if (double.IsNaN(target))
                {
                    why = "no SD target within " + MaxSd.ToString("0.0") + " SD pays " + MinRR.ToString("0.0") + "R";
                    return false;
                }
            }
            target = Instrument.MasterInstrument.RoundToTickSize(target);
            if (d < 0 ? Close[0] <= target : Close[0] >= target)
            {
                why = "price already at the target";
                return false;
            }

            s.Entry = entry;
            s.Stop = stop;
            s.Target = target;
            s.Risk = risk;
            s.TargetName = tname;
            s.Priced = true;
            Note(string.Format("{0}: ready - entry {1} stop {2} target {3} ({4}), risk {5} pts", s.Name, Px(entry), Px(stop),
                               Px(target), tname, Px(risk)));
            return true;
        }

        /// <summary>Send a ready order inside the entry window (not in a news blackout); one position at a time.</summary>
        private void ManageOrders(int closeMin)
        {
            bool blackout = InBlackout(closeMin);
            if (blackout && working != null && working.State == RD)
            {
                Side w = working;
                CancelSide(w, "news blackout");
                w.PricedBar = -1;
                RemoveOrderLines(w);
            }
            bool inWindow = closeMin >= enS && closeMin < enE && !blackout;
            if (!inWindow || stoppedForDay || working != null || Position.MarketPosition != MarketPosition.Flat
                || tradesToday >= MaxTradesPerDay)
                return;

            Side s = null;
            foreach (Side c in new[] { sell, buy })
                if (c.State == RD && c.Priced && (s == null || c.ReadyBar > s.ReadyBar))
                    s = c;
            if (s == null)
                return;

            if (s.Dir < 0 ? Close[0] >= s.Stop : Close[0] <= s.Stop)
            {
                RemoveDrawings(s);
                Reset(s, "price already through the stop");
                return;
            }
            string why;
            int qty = SizeFor(s, out why);
            if (qty < 1)
            {
                RemoveDrawings(s);
                Reset(s, why);
                return;
            }
            string signal = s.Dir > 0 ? LongSignal : ShortSignal;
            SetStopLoss(signal, CalculationMode.Price, s.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, s.Target);
            bool marketable = s.Dir > 0 ? s.Entry >= Close[0] : s.Entry <= Close[0];
            if (s.Dir > 0)
            {
                if (marketable) EnterLong(0, qty, signal);
                else EnterLongLimit(0, true, qty, s.Entry, signal);
            }
            else
            {
                if (marketable) EnterShort(0, qty, signal);
                else EnterShortLimit(0, true, qty, s.Entry, signal);
            }
            working = s;
            s.Qty = qty;
            s.BeDone = false;
            if (s.PricedBar < 0)
                s.PricedBar = CurrentBar;
            Note(string.Format("{0}: {1} {2} x{3} @ {4} stop {5} target {6} ({7}), risk {8:0.00} $", s.Name,
                               s.Dir > 0 ? "BUY" : "SELL", marketable ? "market" : "limit", qty, Px(s.Entry), Px(s.Stop),
                               Px(s.Target), s.TargetName, qty * ((s.Risk + SlippageTicks * TickSize) * Instrument.MasterInstrument.PointValue
                               + CommissionPerContract)));
        }

        /// <summary>Move the stop to the entry once price has moved "Breakeven at R" times the risk.</summary>
        private void Breakeven()
        {
            if (BreakevenAtR <= 0 || working == null || working.State != IT || working.BeDone
                || Position.MarketPosition == MarketPosition.Flat)
                return;
            Side s = working;
            double trigger = s.Entry + s.Dir * BreakevenAtR * s.Risk;
            if (s.Dir > 0 ? High[0] >= trigger : Low[0] <= trigger)
            {
                SetStopLoss(s.Dir > 0 ? LongSignal : ShortSignal, CalculationMode.Price, s.Entry, false);
                s.BeDone = true;
                Note(s.Name + ": stop to breakeven " + Px(s.Entry));
            }
        }

        private void CancelSide(Side s, string why)
        {
            if (working == s && entryOrder != null && !Order.IsTerminalState(entryOrder.OrderState))
            {
                CancelOrder(entryOrder);
                Note(s.Name + ": order cancelled (" + why + ")");
            }
        }

        private void Finish(Side s, string reason)
        {
            if (s.State != DN && s.State != IT)
                RemoveDrawings(s);
            if (s.State != DN)
                Note(s.Name + ": done (" + reason + ")");
            s.State = DN;
        }

        private bool InBlackout(int minute)
        {
            foreach (int t in newsTimes)
                if (minute >= t - NewsBlackoutMinutes && minute < t + NewsBlackoutMinutes)
                    return true;
            return false;
        }

        #endregion

        #region FVGs and swings

        private bool IsDisplacement(int index, int dir)
        {
            if (index - DisplacementAvgBars < 0)
                return false;
            double body = (Bars.GetClose(index) - Bars.GetOpen(index)) * dir;
            if (body <= 0)
                return false;
            double sum = 0;
            for (int k = 1; k <= DisplacementAvgBars; k++)
                sum += Math.Abs(Bars.GetClose(index - k) - Bars.GetOpen(index - k));
            double avg = sum / DisplacementAvgBars;
            return avg > 0 && body >= DisplacementFactor * avg;
        }

        private void UpdateFvgs()
        {
            double c = Close[0];
            foreach (Fvg f in fvgs)
                if (f.BrokenBar < 0 && ((f.Dir < 0 && c > f.Top) || (f.Dir > 0 && c < f.Bottom)))
                    f.BrokenBar = CurrentBar;

            double minGap = MinFvgTicks * TickSize - 1e-9;
            Fvg nf = null;
            if (Low[0] - High[2] >= minGap)
            {
                nf = new Fvg();
                nf.Dir = 1; nf.Top = Low[0]; nf.Bottom = High[2];
            }
            else if (Low[2] - High[0] >= minGap)
            {
                nf = new Fvg();
                nf.Dir = -1; nf.Top = Low[2]; nf.Bottom = High[0];
            }
            if (nf != null)
            {
                nf.CreatedBar = CurrentBar;
                nf.MidBar = CurrentBar - 1;
                nf.Displaced = IsDisplacement(nf.MidBar, nf.Dir);
                fvgs.Add(nf);
                // the first presented FVG of the range: a displacement FVG made inside the range
                if (firstPfvg == null && nf.Displaced && orStartBar >= 0 && nf.CreatedBar - 2 >= orStartBar && !rangeDone)
                {
                    firstPfvg = nf;
                    Note(string.Format("1st presented FVG ({0}) {1}-{2}", nf.Dir > 0 ? "bullish" : "bearish", Px(nf.Bottom), Px(nf.Top)));
                }
            }
            fvgs.RemoveAll(x => CurrentBar - x.CreatedBar > 300);
        }

        /// <summary>The newest displacement FVG in the trade direction made after the raid extreme and not closed through.</summary>
        private Fvg FindDisplacementFvg(Side s)
        {
            for (int q = fvgs.Count - 1; q >= 0; q--)
            {
                Fvg f = fvgs[q];
                if (f.Dir == s.Dir && f.Displaced && f.BrokenBar < 0 && f.CreatedBar - 2 >= s.ExtBar)
                    return f;
            }
            return null;
        }

        /// <summary>Swing high: higher than the N candles before (strictly) and at least as high as the N after.</summary>
        private void UpdateSwings()
        {
            int n = SwingStrength;
            double h = High[n], l = Low[n];
            bool isH = true, isL = true;
            for (int q = 1; q <= n; q++)
            {
                if (!(h > High[n + q])) isH = false;
                if (!(l < Low[n + q])) isL = false;
                if (!(h >= High[n - q])) isH = false;
                if (!(l <= Low[n - q])) isL = false;
            }
            if (isH) { Swing s = new Swing(); s.Bar = CurrentBar - n; s.Conf = CurrentBar; s.Price = h; swingHighs.Add(s); }
            if (isL) { Swing s = new Swing(); s.Bar = CurrentBar - n; s.Conf = CurrentBar; s.Price = l; swingLows.Add(s); }
            if (swingHighs.Count > 300) swingHighs.RemoveRange(0, swingHighs.Count - 300);
            if (swingLows.Count > 300) swingLows.RemoveRange(0, swingLows.Count - 300);
        }

        /// <summary>The newest confirmed swing that formed before the extreme bar, and not older than minBar.</summary>
        private Swing LatestSwing(List<Swing> list, int beforeBar, int minBar)
        {
            for (int q = list.Count - 1; q >= 0; q--)
            {
                if (list[q].Bar < minBar)
                    return null;
                if (list[q].Bar < beforeBar && list[q].Conf <= CurrentBar)
                    return list[q];
            }
            return null;
        }

        #endregion

        #region Order events

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            if (orderState == OrderState.Filled && (order.Name == "Profit target" || order.Name == "Stop loss" || order.Name == FlatName))
            {
                lastExitKind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : 3;
                lastExitPrice = averageFillPrice;
            }
            if (order.Name != LongSignal && order.Name != ShortSignal)
                return;
            entryOrder = order;
            if (!Order.IsTerminalState(orderState))
                return;
            entryOrder = null;
            if (working == null)
                return;
            if (filled > 0)
            {
                // a fill counts even if a cancel was on its way
                tradesToday++;
                working.State = IT;
                working.PnlAtEntry = dayPnl;
                if (working.PricedBar < 0)
                    working.PricedBar = CurrentBar;
                Note(working.Name + ": filled " + filled + " at " + Px(averageFillPrice));
            }
            else
                working = null;
        }

        #endregion

        #region Drawing

        private string Key(Side s)
        {
            return "ictOR_" + dayKey + "_" + (s.Dir < 0 ? "S" : "B") + s.TradeNo + "_";
        }

        private int Ago(int bar)
        {
            return Math.Max(0, Math.Min(CurrentBar - bar, CurrentBar));
        }

        private void DrawLabel(string tag, string text, int barsAgo, double y, int row, Brush colour)
        {
            int off = Math.Sign(row) * (LabelTextSize + 3 + (Math.Abs(row) - 1) * (LabelTextSize + 7));
            Draw.Text(this, tag, false, text, barsAgo, y, off, textBrush ?? Brushes.White, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, colour, BoxOpacity);
        }

        private void LineText(string tag, string text, int barsAgo, double y, Brush colour)
        {
            Draw.Text(this, tag, false, text, barsAgo, y, (int)Math.Ceiling(LabelTextSize * 0.75) + 1, colour, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void DrawAll(int startMin, int closeMin)
        {
            string k = "ictOR_" + dayKey + "_";

            // liquidity before the range
            if (preStartBar >= 0 && orStartBar >= 0 && startMin < enE)
            {
                Draw.Line(this, k + "pH", false, Ago(preStartBar), preHi, 0, preHi, Brushes.DodgerBlue, DashStyleHelper.Dash, 1);
                Draw.Line(this, k + "pL", false, Ago(preStartBar), preLo, 0, preLo, Brushes.DodgerBlue, DashStyleHelper.Dash, 1);
                LineText(k + "pHT", "Liquidity " + Px(preHi), Ago(preStartBar), preHi, Brushes.DodgerBlue);
                LineText(k + "pLT", "Liquidity " + Px(preLo), Ago(preStartBar), preLo, Brushes.DodgerBlue);
            }
            if (!double.IsNaN(midnightOpen) && orStartBar >= 0 && startMin < flatM)
            {
                Draw.Line(this, k + "mo", false, Ago(orStartBar), midnightOpen, 0, midnightOpen, Brushes.Gray, DashStyleHelper.Dot, 1);
                LineText(k + "moT", "Midnight open " + Px(midnightOpen), Ago(orStartBar), midnightOpen, Brushes.Gray);
            }

            // the range: a box with no border (high to low) up to the flatten time, then levels and projections
            if (orStartBar >= 0 && orHi > orLo && startMin < flatM)
            {
                int a = Ago(orStartBar);
                Draw.Rectangle(this, k + "box", false, a, orHi, 0, orLo, Brushes.Transparent, Brushes.Gray, 15);
                if (rangeDone)
                {
                    double r = orHi - orLo;
                    Draw.Line(this, k + "ce", false, a, orLo + r / 2, 0, orLo + r / 2, Brushes.HotPink, DashStyleHelper.Dash, 1);
                    Draw.Line(this, k + "q1", false, a, orLo + r / 4, 0, orLo + r / 4, Brushes.DimGray, DashStyleHelper.Dot, 1);
                    Draw.Line(this, k + "q3", false, a, orLo + 3 * r / 4, 0, orLo + 3 * r / 4, Brushes.DimGray, DashStyleHelper.Dot, 1);
                    Draw.Line(this, k + "op", false, a, orOpen, 0, orOpen, Brushes.Goldenrod, DashStyleHelper.Dot, 1);
                    LineText(k + "hT", "OR high " + Px(orHi), a, orHi, Brushes.Crimson);
                    LineText(k + "lT", "OR low " + Px(orLo), a, orLo, Brushes.Crimson);
                    LineText(k + "ceT", "OR CE " + Px(orLo + r / 2), a, orLo + r / 2, Brushes.HotPink);
                    LineText(k + "opT", "OR open " + Px(orOpen), a, orOpen, Brushes.Goldenrod);
                    if (ShowProjections && closeMin <= enE)
                    {
                        for (double sd = 0.5; sd <= MaxSd + 1e-9; sd += 0.5)
                        {
                            string t = sd.ToString("0.0");
                            double up = orHi + sd * r, dn = orLo - sd * r;
                            Draw.Line(this, k + "u" + t, false, a, up, 0, up, Brushes.SlateGray, DashStyleHelper.Dot, 1);
                            Draw.Line(this, k + "d" + t, false, a, dn, 0, dn, Brushes.SlateGray, DashStyleHelper.Dot, 1);
                            LineText(k + "u" + t + "T", "+" + t + " SD " + Px(up), a, up, Brushes.SlateGray);
                            LineText(k + "d" + t + "T", "-" + t + " SD " + Px(dn), a, dn, Brushes.SlateGray);
                        }
                    }
                }
                if (firstPfvg != null && closeMin <= enE)
                {
                    Draw.Rectangle(this, k + "pf", false, Ago(firstPfvg.CreatedBar - 2), firstPfvg.Top, 0, firstPfvg.Bottom,
                                   Brushes.Transparent, Brushes.CornflowerBlue, 20);
                    DrawLabel(k + "pfT", "1st P.FVG", Ago(firstPfvg.CreatedBar - 2), firstPfvg.Top, 1, Brushes.CornflowerBlue);
                }
            }

            if (closeMin == enS)
                DrawLabel(k + "w0", "Orders from " + MinText(enS), 0, orHi, 3, Brushes.LimeGreen);
            if (closeMin == enS || closeMin == enE || closeMin == flatM)
                Draw.VerticalLine(this, k + "v" + closeMin, 0, closeMin == flatM ? Brushes.Red : Brushes.LimeGreen, DashStyleHelper.Dash, 1);
            if (closeMin == enE)
                DrawLabel(k + "w1", "No new orders", 0, orHi, 3, Brushes.LimeGreen);
            if (closeMin == flatM)
                DrawLabel(k + "fl", "Flat " + MinText(flatM), 0, orHi, 3, Brushes.Red);

            DrawSide(sell);
            DrawSide(buy);

            if (State == State.Realtime || CurrentBar >= Bars.Count - 2)
                DrawStatus();
        }

        private void DrawSide(Side s)
        {
            string k = Key(s);
            int d = s.Dir;
            Brush side = d < 0 ? Brushes.Orange : Brushes.DodgerBlue;
            if (s.State == DN || s.State == WK || s.ExtBar < 0)
                return;
            if (s.State != IT)
            {
                int a = Ago(s.ExtBar);
                if (d < 0) Draw.TriangleDown(this, k + "sw", false, a, s.Ext + 2 * TickSize, side);
                else Draw.TriangleUp(this, k + "sw", false, a, s.Ext - 2 * TickSize, side);
                DrawLabel(k + "swT", "Raid " + Px(s.Ext), a, s.Ext, d < 0 ? 2 : -2, side);
            }
            if (s.MssBar >= 0 && s.SwingBar >= 0)
            {
                Draw.Line(this, k + "mss", false, Ago(s.SwingBar), s.MssLevel, Ago(s.MssBar), s.MssLevel, Brushes.Aqua,
                          DashStyleHelper.Solid, 1);
                DrawLabel(k + "mssT", "MSS " + Px(s.MssLevel), Ago(s.SwingBar), s.MssLevel, d, Brushes.Aqua);
            }
            if (s.F != null && (s.State == RD || s.State == IT))
            {
                Draw.Rectangle(this, k + "fvg", false, Ago(s.F.CreatedBar - 2), s.F.Top, s.State == IT ? Ago(Math.Max(s.PricedBar, s.F.CreatedBar)) : 0,
                               s.F.Bottom, Brushes.Transparent, Brushes.Gold, 25);
                DrawLabel(k + "fvgT", "FVG", Ago(s.F.CreatedBar - 2), (s.F.Top + s.F.Bottom) / 2, 0, Brushes.Gold);
            }
            if (s.PricedBar >= 0 && (s.State == RD || s.State == IT))
                DrawOrderLines(s, k, 0, 0);
        }

        /// <summary>Entry, stop and target as 1-pixel lines from the bar the order went in to now.</summary>
        private void DrawOrderLines(Side s, string k, int exitKind, double exitPrice)
        {
            int a = Ago(s.PricedBar);
            int mid = Ago((s.PricedBar + CurrentBar) / 2);
            Draw.Line(this, k + "en", false, a, s.Entry, 0, s.Entry, Brushes.Gold, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "sl", false, a, s.Stop, 0, s.Stop, Brushes.Red, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "tp", false, a, s.Target, 0, s.Target, Brushes.LimeGreen, DashStyleHelper.Solid, 1);
            LineText(k + "enT", (s.Dir > 0 ? "Buy " : "Sell ") + Px(s.Entry) + " x" + s.Qty, mid, s.Entry, Brushes.Gold);
            LineText(k + "slT", "Stop " + Px(s.Stop), mid, s.Stop, Brushes.Red);
            LineText(k + "tpT", "Target " + Px(s.Target) + " (" + s.TargetName + ")", mid, s.Target, Brushes.LimeGreen);
        }

        private void RemoveOrderLines(Side s)
        {
            if (!ShowDrawings)
                return;
            string k = Key(s);
            foreach (string p in new[] { "en", "enT", "sl", "slT", "tp", "tpT" })
                RemoveDrawObject(k + p);
        }

        /// <summary>Remove the drawings of an attempt that did not become a trade.</summary>
        private void RemoveDrawings(Side s)
        {
            if (!ShowDrawings || s.State == IT)
                return;
            string k = Key(s);
            foreach (string p in new[] { "sw", "swT", "mss", "mssT", "fvg", "fvgT", "en", "enT", "sl", "slT", "tp", "tpT" })
                RemoveDrawObject(k + p);
        }

        private string StateText(Side s)
        {
            switch (s.State)
            {
                case WK:
                    {
                        string name;
                        double lvl = orStartBar < 0 ? double.NaN : LiquidityLevel(s, out name);
                        return double.IsNaN(lvl) ? "waiting for the range" : "waiting for a raid beyond " + Px(lvl);
                    }
                case WM: return "raid " + Px(s.Ext) + ", waiting for the MSS";
                case WF: return "MSS done, waiting for a displacement FVG";
                case RD:
                    if (!s.Priced) return "FVG found, waiting for the range to finish";
                    return (working == s ? "order working: " : lastCloseMin < enS ? "ready, order at " + MinText(enS) + ": " : "ready: ")
                           + (s.Dir > 0 ? "buy " : "sell ") + Px(s.Entry) + "  stop " + Px(s.Stop) + "  target " + Px(s.Target);
                case IT: return "in the trade";
                default: return orStartBar < 0 && !stoppedForDay ? "waiting for " + MinText(orS) : "done";
            }
        }

        private void DrawStatus()
        {
            string text = "ICT opening range: " + sessionName + " (" + MinText(orS) + "-" + MinText(orE) + ", orders "
                        + MinText(enS) + "-" + MinText(enE) + ", flat " + MinText(flatM) + ")\n"
                        + "Sell: " + StateText(sell) + "\n"
                        + "Buy: " + StateText(buy) + "\n"
                        + string.Format("Today: {0} / {1} trades, P&L {2:0.00} $", tradesToday, MaxTradesPerDay, dayPnl)
                        + (DailyLossLimit > 0 ? string.Format(", {0:0.00} $ left before the loss limit", DailyLossLimit + dayPnl) : "")
                        + (stoppedForDay ? "\nStopped: " + stopReason : "") + "\n"
                        + "Last: " + lastNote;
            Draw.TextFixed(this, "ictOR_status", text, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        #endregion

        #region Setup of session and instrument, helpers

        private void ResolveSession()
        {
            IctOrSession s = OpeningRange;
            if (s == IctOrSession.Auto)
                s = IsGold() ? IctOrSession.NyKillZone : IctOrSession.AmSession;
            switch (s)
            {
                case IctOrSession.London:     SetTimes("London", 130, 200, 200, 400, 500); break;
                case IctOrSession.NyKillZone: SetTimes("NY kill zone", 700, 730, 730, 930, 1030); break;
                case IctOrSession.PmSession:  SetTimes("PM session", 1330, 1400, 1400, 1510, 1550); break;
                case IctOrSession.Custom:     SetTimes("custom", CustomRangeStart, CustomRangeEnd, CustomEntryStart, CustomEntryEnd, CustomFlatten); break;
                default:                      SetTimes("AM session", 930, 1000, 1000, 1100, 1200); break;
            }
        }

        private void SetTimes(string name, int rs, int re, int es, int ee, int fl)
        {
            sessionName = name;
            orS = Hm(rs); orE = Hm(re); enS = Hm(es); enE = Hm(ee); flatM = Hm(fl);
        }

        private bool IsGold()
        {
            string n = Instrument != null ? Instrument.MasterInstrument.Name.ToUpperInvariant() : "";
            return n == "MGC" || n == "GC" || n == "1OZ";
        }

        private bool IsNasdaq()
        {
            string n = Instrument != null ? Instrument.MasterInstrument.Name.ToUpperInvariant() : "";
            return n == "MNQ" || n == "NQ";
        }

        /// <summary>0 = auto: values that suit the instrument.</summary>
        private void ResolveInstrument()
        {
            bool gold = IsGold(), nq = IsNasdaq();
            minRange = MinRangePoints > 0 ? MinRangePoints : gold ? 2.0 : nq ? 15 : 0;
            maxRange = MaxRangePoints > 0 ? MaxRangePoints : gold ? 40 : nq ? 250 : double.MaxValue;
            stopBuffer = StopBufferPoints > 0 ? StopBufferPoints : gold ? 0.3 : nq ? 1.0 : 2 * TickSize;
            minStop = MinStopPoints > 0 ? MinStopPoints : gold ? 1.5 : nq ? 8 : 8 * TickSize;
        }

        private void ParseLists()
        {
            noTradeDates.Clear();
            foreach (string part in (NoTradeDates ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                DateTime dt;
                if (DateTime.TryParseExact(part.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    noTradeDates.Add(dt.Date);
            }
            newsTimes.Clear();
            foreach (string part in (NewsTimes ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int hhmm;
                if (int.TryParse(part.Trim().Replace(":", ""), out hhmm) && hhmm >= 0 && hhmm < 2400)
                    newsTimes.Add(Hm(hhmm));
            }
        }

        private int BarMinutes()
        {
            return BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? BarsPeriod.Value : 1;
        }

        private DateTime ToNy(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int MinuteOfDay(DateTime t)
        {
            return t.Hour * 60 + t.Minute;
        }

        private static int Hm(int hhmm)
        {
            return (hhmm / 100) * 60 + hhmm % 100;
        }

        private static string MinText(int minutes)
        {
            return (minutes / 60).ToString("00") + ":" + (minutes % 60).ToString("00");
        }

        private static string Px(double p)
        {
            return p.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private void Note(string text)
        {
            lastNote = text;
            if (PrintEvents)
                Print(Time[0].ToString("yyyy-MM-dd HH:mm") + "  " + text);
        }

        #endregion

        #region Properties

        // ---------- 1. Session ----------
        [NinjaScriptProperty]
        [Display(Name = "Opening range", Description = "Auto: AM session (9:30-10:00) for MNQ / NQ, NY kill zone (7:00-7:30) for MGC / GC.", Order = 1, GroupName = "1. Session")]
        public IctOrSession OpeningRange { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Custom: range start (HHMM)", Order = 2, GroupName = "1. Session")]
        public int CustomRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Custom: range end", Order = 3, GroupName = "1. Session")]
        public int CustomRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Custom: orders from", Order = 4, GroupName = "1. Session")]
        public int CustomEntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Custom: no new orders from", Order = 5, GroupName = "1. Session")]
        public int CustomEntryEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Custom: flatten time", Order = 6, GroupName = "1. Session")]
        public int CustomFlatten { get; set; }

        [NinjaScriptProperty]
        [Range(5, 600)]
        [Display(Name = "Liquidity before the range (minutes)", Description = "Its high / low is the liquidity a raid during the range must take.", Order = 7, GroupName = "1. Session")]
        public int LiquidityLookbackMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "News times (HHMM, comma separated)", Description = "No orders working around these times.", Order = 8, GroupName = "1. Session")]
        public string NewsTimes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 60)]
        [Display(Name = "News blackout (minutes each side)", Order = 9, GroupName = "1. Session")]
        public int NewsBlackoutMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No-trade dates (yyyy-MM-dd, comma separated)", Description = "FOMC, CPI, NFP days and so on.", Order = 10, GroupName = "1. Session")]
        public string NoTradeDates { get; set; }

        // ---------- 2. Setup ----------
        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Min range size (points, 0 = auto)", Description = "Auto: MNQ 15, MGC 2.", Order = 1, GroupName = "2. Setup")]
        public double MinRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max range size (points, 0 = auto)", Description = "Auto: MNQ 250, MGC 40.", Order = 2, GroupName = "2. Setup")]
        public double MaxRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 3, GroupName = "2. Setup")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(3, 300)]
        [Display(Name = "Swing for the MSS: max bars before the raid", Order = 4, GroupName = "2. Setup")]
        public int SwingLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 300)]
        [Display(Name = "Max bars from the raid to the MSS", Order = 5, GroupName = "2. Setup")]
        public int MaxBarsToMss { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 10)]
        [Display(Name = "Displacement: body x average body", Order = 6, GroupName = "2. Setup")]
        public double DisplacementFactor { get; set; }

        [NinjaScriptProperty]
        [Range(5, 200)]
        [Display(Name = "Displacement: average of bars", Order = 7, GroupName = "2. Setup")]
        public int DisplacementAvgBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 8, GroupName = "2. Setup")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Bars after the MSS to find the FVG", Order = 9, GroupName = "2. Setup")]
        public int FvgAfterMssBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry at", Order = 10, GroupName = "2. Setup")]
        public IctOrEntry EntryAt { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Bias filter", Description = "Midnight open: sell only above it (premium), buy only below it (discount).", Order = 11, GroupName = "2. Setup")]
        public IctOrBias Bias { get; set; }

        // ---------- 3. Exits ----------
        [NinjaScriptProperty]
        [Range(0, 10000)]
        [Display(Name = "Stop buffer beyond the raid (points, 0 = auto)", Description = "Auto: MNQ 1, MGC 0.3.", Order = 1, GroupName = "3. Exits")]
        public double StopBufferPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10000)]
        [Display(Name = "Min stop (points, 0 = auto)", Description = "Auto: MNQ 8, MGC 1.5.", Order = 2, GroupName = "3. Exits")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target", Order = 3, GroupName = "3. Exits")]
        public IctOrTarget TargetMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Min reward : risk (SD target)", Order = 4, GroupName = "3. Exits")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 10)]
        [Display(Name = "Furthest SD projection", Order = 5, GroupName = "3. Exits")]
        public double MaxSd { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Fixed reward : risk", Order = 6, GroupName = "3. Exits")]
        public double FixedRR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Stop to breakeven at R (0 = off)", Order = 7, GroupName = "3. Exits")]
        public double BreakevenAtR { get; set; }

        // ---------- 4. Risk (prop firm) ----------
        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Risk per trade ($, 0 = fixed contracts)", Order = 1, GroupName = "4. Risk")]
        public double RiskPerTrade { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Fixed contracts", Order = 2, GroupName = "4. Risk")]
        public int FixedContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Order = 3, GroupName = "4. Risk")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Daily loss limit ($, 0 = off)", Order = 4, GroupName = "4. Risk")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Daily profit target ($, 0 = off)", Order = 5, GroupName = "4. Risk")]
        public double DailyProfitTarget { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per day", Order = 6, GroupName = "4. Risk")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a win", Order = 7, GroupName = "4. Risk")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Commission per contract, round trip ($)", Description = "Used for sizing only.", Order = 8, GroupName = "4. Risk")]
        public double CommissionPerContract { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Slippage allowance (ticks)", Description = "Used for sizing only.", Order = 9, GroupName = "4. Risk")]
        public int SlippageTicks { get; set; }

        // ---------- 5. Display ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "5. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings", Order = 2, GroupName = "5. Display")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Show SD projections", Order = 3, GroupName = "5. Display")]
        public bool ShowProjections { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 4, GroupName = "5. Display")]
        public int BoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 5, GroupName = "5. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 6, GroupName = "5. Display")]
        public int StatusTextSize { get; set; }

        #endregion
    }
}
