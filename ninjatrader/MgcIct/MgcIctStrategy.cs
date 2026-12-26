// =====================================================================================
//  MgcIctStrategy  -  NinjaTrader 8 strategy, MGC (Micro Gold) only, buys and sells
//
//  Buy (a sell is the mirror image). All decisions are made on closed 5-minute candles.
//    0. 1 hour    : first an ITL must be confirmed (its right swing has formed). Then only buys are
//                   looked for on the 5-minute chart, from an FVG made after that. An ITH: only
//                   sells. It lasts until the other one is confirmed, or until price breaks the
//                   level (closes beyond it and does not close back).
//    1. Liquidity : STL = three 5-minute swing lows, the middle one lower than the left and the right one
//                   (STH: three swing highs, the middle one highest). ITH / ITL = three swings on
//                   the 1-hour chart. Can be switched on: an STH / STL also needs an FVG between
//                   the middle and the right swing.
//    2. Sweep     : price trades below an STL / ITL and a 5-minute candle closes back above it
//                   within "Bars to close back" candles. No close back = a break, not a sweep.
//    3. MSS       : a 5-minute candle closes above the last swing high before the sweep low.
//                   No MSS = no trade.
//    4. Zone      : FVG made after / around the sweep and near the swept level (order block and
//                   breaker block can be switched on). At most two are kept, the ones nearest to
//                   the level. A zone is extended until it is filled or until the end of the day.
//                     FVG     : 3 candles; the 2nd candle must not cross the 1st candle's low
//                               (bearish FVG: the 1st candle's high).
//                     OB      : last down-close candle at the sweep low, once a candle closes above it.
//                     Breaker : the continuous up-close candles of the swing high between the swept
//                               level and the sweep low, once a candle closes above them.
//    5. Entry     : limit order at the middle of the FVG (order block / breaker: at the zone edge), only in
//                   the entry sessions: Asia 20:00-00:00 and New York 07:00-10:00. One order /
//                   position at a time.
//       EMA       : off, can be switched on. Buy only while the last 5-minute close is above the EMA 14, sell only while it is
//                   below. The waiting order is cancelled when price closes on the wrong side, and
//                   sent again when it comes back.
//    6. Exit      : stop at the swept STL low (the sweep low, for a sell the STH high); target = next
//                   opposite STH / ITH that pays at least "Minimum reward / risk". Flat at the end
//                   of the day.
//    7. Prop firm : contracts are sized from the stop so that a full stop fits the risk per trade,
//                   the daily loss limit, the trailing drawdown and the account floor.
//
//  Run it on a 5-minute MGC chart. Bar times are converted to New York time, so your PC time zone
//  does not matter.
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
    public enum MgcSweepLevels
    {
        ShortAndIntermediate,   // sweeps of STH / STL and ITH / ITL
        IntermediateOnly        // sweeps of ITH / ITL only
    }

    public enum MgcSwingType
    {
        ThreeSwings,            // low: the middle swing low is lower than the swing lows left and right of it
        ThreeCandles            // low: the middle candle's low is lower than the candles left and right of it
    }

    public enum MgcEntryPoint
    {
        FvgMiddle,              // FVG: its middle; order block and breaker: the edge price reaches first
        ZoneEdge,               // every zone: the edge price reaches first
        ZoneMiddle              // every zone: its middle
    }

    public enum MgcTargetMode { OppositeLiquidity, FixedRewardRisk }

    public class MgcIctStrategy : Strategy
    {
        #region Private types and fields

        private const string LongSignal  = "MGC Long";
        private const string ShortSignal = "MGC Short";
        private const string FlatSignal  = "MGC Flat";
        private const int DayEndMin = 18 * 60;      // the futures day rolls at 18:00 New York

        // steps of one side
        private const int Idle  = 0;    // waiting for a sweep
        private const int Taken = 1;    // level traded through, waiting for the close back
        private const int Swept = 2;    // swept, waiting for the MSS
        private const int Ready = 3;    // MSS done, trading the zones

        private class Swing
        {
            public int Bar;             // 5-minute bar of the swing candle
            public double Price;
        }

        /// <summary>Liquidity that has not been taken yet.</summary>
        private class Level
        {
            public int Id, Dir;         // Dir +1 high (STH / ITH), -1 low (STL / ITL)
            public bool Itf;            // true ITH / ITL, false STH / STL
            public int Bar;
            public double Price;
            public bool Drawn;
            public bool Marked = true;  // false: an STH / STL without an FVG, traded but not marked on the chart
            public string Name { get { return (Itf ? "IT" : "ST") + (Dir > 0 ? "H" : "L"); } }
        }

        private class Zone
        {
            public string Key;          // kind + first bar: a zone is only looked at once
            public string Kind;         // FVG, OB, Breaker
            public int Id, Dir;
            public double Top, Bottom;
            public int StartBar, ConfBar;
            public int EndBar = -1;     // filled / end of the day
        }

        /// <summary>One direction: +1 buy (sweeps lows), -1 sell (sweeps highs).</summary>
        private class Side
        {
            public int Dir, State;
            public string Name;
            public int Id;              // setup number (drawing tags)
            public Level Lvl;
            public double Ext;          // sweep low (buy) / sweep high (sell)
            public int ExtBar, TakenBar;
            public int MssBar = -1;
            public Swing MssSwing;
            public List<Zone> Zones = new List<Zone>();
            public HashSet<string> Seen = new HashSet<string>();
        }

        private class Plan
        {
            public Side Side;
            public Zone Zone;
            public double Entry, Stop, Target;
            public int Qty;
            public int MovedBar = -1;   // the stop was moved to the entry at this bar
            public double MovedStop;
        }

        private TimeZoneInfo nyTz;
        private string problem;                     // wrong instrument / time frame: no trading
        private readonly List<Swing> stHighs = new List<Swing>();
        private readonly List<Swing> stLows = new List<Swing>();
        private readonly List<Swing> h1Highs = new List<Swing>();
        private readonly List<Swing> h1Lows = new List<Swing>();
        private readonly List<Level> levels = new List<Level>();
        private readonly List<Zone> zones = new List<Zone>();
        private readonly List<int[]> sessions = new List<int[]>();
        private readonly List<int[]> noTrade = new List<int[]>();
        private Side buy, sell;
        private Level hourLevel;                    // the last confirmed ITH / ITL: it sets the direction
        private int hourBar;                        // 5-minute bar at which this direction started
        private int hourLabelBar = -1;              // confirmed at this bar, label not drawn yet
        private int hourBeyond;                     // closes in a row beyond it
        private int nextId;
        private double atr;
        private EMA ema;
        private int emaSide;                        // +1 last close above the EMA, -1 below
        private DateTime tradeDay = DateTime.MinValue;
        private int closeMin;

        // orders and the open trade
        private Plan work;                          // the entry order that was sent
        private Order entryOrder;
        private bool resubmit;                      // the order is being cancelled to replace it
        private bool tradeOpen;
        private Plan trade;
        private int netQty;
        private double cash, tradeFees;
        private bool skipTradePnl;                  // trade that started before the strategy went live

        // prop firm numbers
        private double dayPnl, equity, peak;
        private int tradesToday, lossesToday;
        private string blocked = "";

        // drawing
        private int workBar = -1, orderNo;
        private bool fillPending, closePending;
        private int fillBar;
        private DateTime fillTime;
        private string closeText = "";
        private int closeKind;                      // 1 target, 2 stop, 3 flat
        private Plan closedTrade;
        private int closedBar, closedNo;
        private Brush textBrush;
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC only. ICT model: STH/STL (5m) and ITH/ITL (1h) liquidity sweep, MSS, then FVG / order block / "
                            + "breaker block entry. Prop firm risk limits.";
                Name = "MgcIctStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;    // backup for early closes (holidays)
                ExitOnSessionCloseSeconds = 60;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.Infinite;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 1;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                HourFirst = true;
                SweepLevels = MgcSweepLevels.ShortAndIntermediate;
                ShortTermType = MgcSwingType.ThreeSwings;
                ShortTermNeedsFvg = false;
                IntermediateType = MgcSwingType.ThreeSwings;
                SwingStrength = 1;
                StMaxAgeBars = 144;
                ItMaxAgeDays = 5;
                SweepCloseBars = 3;
                MssMaxBars = 24;

                UseFvg = true;
                UseOrderBlock = false;
                UseBreaker = false;
                MaxZones = 2;
                NearAtr = 1.5;
                MinFvgTicks = 5;
                ZoneMaxBars = 12;
                EntryPoint = MgcEntryPoint.FvgMiddle;
                UseEma = false;
                EmaPeriod = 14;

                StopBufferTicks = 0;
                MoveStopToEntry = false;
                MoveStopAtR = 1;
                TargetMode = MgcTargetMode.OppositeLiquidity;
                MinRewardRisk = 1.5;
                FixedRewardRisk = 2;

                EntrySessions = "2000-0000,0700-1000";
                FlattenTime = 1555;
                NoTradeWindows = "";

                RiskPerTrade = 200;
                MaxContracts = 3;
                DailyLossLimit = 500;
                DailyProfitStop = 1000;
                MaxTradesPerDay = 3;
                MaxLossesPerDay = 2;
                TrailingDrawdown = 2000;
                AccountFloor = 0;
                UseAccountPnl = true;

                PrintEvents = true;
                DrawFvg = true;
                DrawOrderBlock = false;
                DrawBreaker = true;
                DrawStructure = true;
                MarkFvgOnly = true;
                DrawTrades = true;
                ShowStatus = true;
                LevelsShown = 2;
                BoxOpacity = 30;
                LabelTextSize = 9;
                StatusTextSize = 10;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 60);
            }
            else if (State == State.DataLoaded)
            {
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch (Exception) { problem = "This PC has no New York time zone, so the trading hours cannot be kept."; }
                labelFont = new SimpleFont("Arial", LabelTextSize);
                statusFont = new SimpleFont("Arial", StatusTextSize);
                ema = EMA(EmaPeriod);
                if (UseEma)
                    AddChartIndicator(ema);         // draws the EMA on the chart
                buy = new Side(); buy.Dir = 1; buy.Name = "Buy";
                sell = new Side(); sell.Dir = -1; sell.Name = "Sell";

                if (Instrument.MasterInstrument.Name != "MGC")
                    problem = "This strategy trades MGC only. Open an MGC chart.";
                else if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 5)
                    problem = "Use a 5-minute chart.";
                else if (!ParseWindows(EntrySessions, sessions) || sessions.Count == 0)
                    problem = "Entry sessions must look like 2000-0000,0700-1000.";
                else if (!ParseWindows(NoTradeWindows, noTrade))
                    problem = "No-trade windows must look like 0825-0840,1355-1410.";
            }
            else if (State == State.Historical)
            {
                if (ChartControl != null)
                    textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.Realtime)
            {
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
                // simulated trades on the loaded chart do not count against the real limits
                skipTradePnl = netQty != 0;
                dayPnl = equity = peak = 0;
                tradesToday = lossesToday = 0;
            }
        }

        protected override void OnBarUpdate()
        {
            if (problem != null)
            {
                if (BarsInProgress == 0)
                    Draw.TextFixed(this, "mgc_status", problem, TextPosition.TopLeft, Brushes.Red, statusFont,
                                   Brushes.Transparent, Brushes.Transparent, 0);
                return;
            }
            if (BarsInProgress == 1)
            {
                UpdateHourSwings();
                return;
            }
            if (BarsInProgress != 0 || CurrentBar < 20)
                return;

            DateTime ny = ToNy(Time[0]);
            closeMin = MinuteOfDay(ny);
            DateTime day = ny.AddMinutes(-5).AddHours(6).Date;      // 18:00 starts the next day
            if (day != tradeDay)
            {
                tradeDay = day;
                EndDay();
                dayPnl = 0;
                tradesToday = lossesToday = 0;
            }
            bool dayOver = closeMin >= Hm(FlattenTime) && closeMin <= DayEndMin;

            UpdateHourLevel();
            UpdateAtr();
            emaSide = Close[0].CompareTo(ema[0]);
            UpdatePeak();
            FillZones();
            Level low = TakeLevels(-1), high = TakeLevels(1);
            UpdateSwings();
            if (dayOver)
                EndDay();
            else
            {
                Step(buy, low);
                Step(sell, high);
            }
            if (tradeOpen && Position.MarketPosition == MarketPosition.Flat && CurrentBar > fillBar + 1)
                ForgetTrade();
            SyncOrder();
            if (!dayOver)
                MoveStop();

            if (dayOver && Position.MarketPosition != MarketPosition.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long) ExitLong(FlatSignal, LongSignal);
                else ExitShort(FlatSignal, ShortSignal);
            }

            DrawAll();
        }

        #region Liquidity: STH / STL, ITH / ITL

        /// <summary>5-minute swings. A swing candle is beyond the N candles before it and not passed by the N after it.</summary>
        private void UpdateSwings()
        {
            int n = SwingStrength;
            if (CurrentBar < 2 * n + 1)
                return;
            bool h = true, l = true;
            for (int q = 1; q <= n; q++)
            {
                if (High[n] <= High[n + q] || High[n] < High[n - q]) h = false;
                if (Low[n] >= Low[n + q] || Low[n] > Low[n - q]) l = false;
            }
            if (h) NewSwing(1, false, stHighs, CurrentBar - n, High[n]);
            if (l) NewSwing(-1, false, stLows, CurrentBar - n, Low[n]);
        }

        /// <summary>1-hour swings (runs on the 1-hour series).</summary>
        private void UpdateHourSwings()
        {
            int n = SwingStrength;
            if (CurrentBars[1] < 2 * n + 1 || CurrentBars[0] < 20)
                return;
            bool h = true, l = true;
            for (int q = 1; q <= n; q++)
            {
                if (Highs[1][n] <= Highs[1][n + q] || Highs[1][n] < Highs[1][n - q]) h = false;
                if (Lows[1][n] >= Lows[1][n + q] || Lows[1][n] > Lows[1][n - q]) l = false;
            }
            if (h) NewSwing(1, true, h1Highs, FindBar(1, Highs[1][n]), Highs[1][n]);
            if (l) NewSwing(-1, true, h1Lows, FindBar(-1, Lows[1][n]), Lows[1][n]);
        }

        /// <summary>A new swing. Three candles: it is a level itself. Three swings: it is the right swing, and the
        /// middle one is the level when it is beyond both the left and the right swing.</summary>
        private void NewSwing(int dir, bool itf, List<Swing> list, int bar, double price)
        {
            AddSwing(list, bar, price);
            if ((itf ? IntermediateType : ShortTermType) == MgcSwingType.ThreeCandles)
            {
                AddLevel(dir, itf, bar, price, true);
                return;
            }
            if (list.Count < 3)
                return;
            Swing left = list[list.Count - 3], mid = list[list.Count - 2], right = list[list.Count - 1];
            if ((mid.Price - left.Price) * dir <= 0 || (mid.Price - right.Price) * dir <= 0)
                return;
            // STH / STL: did the move from the middle to the right swing leave an FVG?
            bool fvg = itf || HasFvg(-dir, mid.Bar, right.Bar);
            if (ShortTermNeedsFvg && !fvg)
                return;
            AddLevel(dir, itf, mid.Bar, mid.Price, fvg || !MarkFvgOnly);
        }

        /// <summary>Is there a valid FVG in this direction with all three candles from bar a to bar b?</summary>
        private bool HasFvg(int d, int a, int b)
        {
            for (int k = a + 2; k <= b; k++)
                if (IsFvg(d, k))
                    return true;
            return false;
        }

        /// <summary>The 5-minute candle that made the high / low of the 1-hour swing candle.</summary>
        private int FindBar(int dir, double price)
        {
            DateTime end = Times[1][SwingStrength], start = Times[1][SwingStrength + 1];
            for (int i = 0; i < CurrentBars[0] && Times[0][i] > start; i++)
                if (Times[0][i] <= end && Math.Abs((dir > 0 ? Highs[0][i] : Lows[0][i]) - price) < TickSize / 2)
                    return CurrentBars[0] - i;
            return Math.Max(0, CurrentBars[0] - 12 * (SwingStrength + 1));
        }

        private static void AddSwing(List<Swing> list, int bar, double price)
        {
            Swing s = new Swing(); s.Bar = bar; s.Price = price;
            list.Add(s);
            if (list.Count > 200)
                list.RemoveAt(0);
        }

        private void AddLevel(int dir, bool itf, int bar, double price, bool marked)
        {
            // already traded through since it formed: no liquidity left there
            for (int i = 0; i < CurrentBars[0] - bar; i++)
                if (dir > 0 ? Highs[0][i] > price : Lows[0][i] < price)
                    return;
            // a 1-hour swing is also a 5-minute swing: keep it once, as the ITH / ITL
            for (int q = levels.Count - 1; q >= 0; q--)
                if (levels[q].Dir == dir && Math.Abs(levels[q].Price - price) < TickSize / 2)
                {
                    if (!itf && levels[q].Itf)
                        return;
                    DropLevel(levels[q]);
                }
            Level v = new Level();
            v.Id = ++nextId; v.Dir = dir; v.Itf = itf; v.Bar = bar; v.Price = price; v.Marked = marked;
            levels.Add(v);
            if (itf && HourFirst)
                ConfirmHourLevel(v);
        }

        /// <summary>The right 1-hour swing has formed. ITL: look for buys on the 5-minute chart. ITH: look for sells.</summary>
        private void ConfirmHourLevel(Level v)
        {
            // another ITL while looking for buys: zones found since the first one stay valid
            if (hourLevel == null || hourLevel.Dir != v.Dir)
                hourBar = CurrentBars[0];
            hourLevel = v;
            hourBeyond = 0;
            hourLabelBar = CurrentBars[0];
            Note(v.Name + " " + Px(v.Price) + " confirmed on the 1-hour chart, looking for " + (v.Dir < 0 ? "buys" : "sells"));
        }

        /// <summary>May this side trade a zone completed at this bar? ITL confirmed first: buys, ITH: sells, zones made after it.</summary>
        private bool HourAllows(int dir, int zoneBar)
        {
            return !HourFirst || (hourLevel != null && hourLevel.Dir == -dir && zoneBar > hourBar);
        }

        /// <summary>The direction ends when price breaks the ITH / ITL (closes beyond it and does not close back) or it is too old.</summary>
        private void UpdateHourLevel()
        {
            if (hourLevel == null)
                return;
            hourBeyond = (Close[0] - hourLevel.Price) * hourLevel.Dir > 0 ? hourBeyond + 1 : 0;
            bool broken = hourBeyond > SweepCloseBars;
            if (!broken && CurrentBar - hourLevel.Bar <= ItMaxAgeDays * 276)
                return;
            Note(hourLevel.Name + " " + Px(hourLevel.Price) + (broken ? " broken" : " too old") + ", waiting for a new ITH / ITL");
            hourLevel = null;
        }

        private void DropLevel(Level v)
        {
            levels.Remove(v);
            if (v.Drawn)
            {
                RemoveDrawObject("mgc_lv" + v.Id);
                RemoveDrawObject("mgc_lvT" + v.Id);
            }
        }

        /// <summary>Remove the levels this candle traded through and return the one that counts:
        /// an ITH / ITL before an STH / STL, then the furthest one.</summary>
        private Level TakeLevels(int dir)
        {
            Level best = null;
            for (int q = levels.Count - 1; q >= 0; q--)
            {
                Level v = levels[q];
                if (v.Dir != dir)
                    continue;
                if (dir > 0 ? High[0] > v.Price : Low[0] < v.Price)
                {
                    DropLevel(v);
                    if (!v.Itf && SweepLevels == MgcSweepLevels.IntermediateOnly)
                        continue;
                    if (best == null || (v.Itf && !best.Itf) || (v.Itf == best.Itf && (v.Price - best.Price) * dir > 0))
                        best = v;
                }
                else if (CurrentBar - v.Bar > (v.Itf ? ItMaxAgeDays * 276 : StMaxAgeBars))
                    DropLevel(v);
            }
            return best;
        }

        #endregion

        #region Setup: sweep, MSS, zones

        private void Step(Side s, Level taken)
        {
            int d = s.Dir;
            double wick = d > 0 ? Low[0] : High[0];

            // price beyond the sweep low / high: the sweep is still running, start again from here
            if (s.State >= Swept && (s.Ext - wick) * d > 0)
            {
                Level lvl = taken ?? s.Lvl;
                foreach (Zone z in s.Zones)
                    if (z.EndBar < 0)
                        z.EndBar = CurrentBar;
                if (s.State == Ready)
                    Note(s.Name + ": new " + (d > 0 ? "low" : "high") + " beyond the sweep, back to the sweep step");
                Reset(s);
                Begin(s, lvl, wick);
            }
            else if (s.State == Taken)
            {
                if ((s.Ext - wick) * d > 0) { s.Ext = wick; s.ExtBar = CurrentBar; }
                if (taken != null && (taken.Itf || !s.Lvl.Itf))
                {
                    s.Lvl = taken;
                    s.TakenBar = CurrentBar;
                }
            }
            else if (taken != null && (s.State == Idle || (taken.Itf && !s.Lvl.Itf && s.State == Swept)))
            {
                Reset(s);
                Begin(s, taken, wick);
            }

            if (s.State == Taken)
            {
                if ((Close[0] - s.Lvl.Price) * d > 0)
                {
                    s.State = Swept;
                    s.MssSwing = LastSwing(d > 0 ? stHighs : stLows, s.ExtBar);
                    Note(s.Name + ": " + s.Lvl.Name + " " + Px(s.Lvl.Price) + " swept, " + (d > 0 ? "low " : "high ") + Px(s.Ext));
                }
                else if (CurrentBar - s.TakenBar >= SweepCloseBars)
                {
                    Note(s.Name + ": " + s.Lvl.Name + " " + Px(s.Lvl.Price) + " broken, no close back");
                    Reset(s);
                }
            }

            if (s.State == Swept)
            {
                if (s.MssSwing != null && (Close[0] - s.MssSwing.Price) * d > 0)
                {
                    s.State = Ready;
                    s.MssBar = CurrentBar;
                    Note(s.Name + ": MSS, close " + Px(Close[0]) + " through " + Px(s.MssSwing.Price));
                }
                else if (s.MssSwing == null || CurrentBar - s.ExtBar >= MssMaxBars)
                {
                    Note(s.Name + ": no MSS after the sweep, setup dropped");
                    Reset(s);
                }
            }

            if (s.State >= Swept)
            {
                if (s.State == Swept || CurrentBar - s.MssBar <= ZoneMaxBars)
                    FindZones(s);
                else if (!s.Zones.Any(z => z.EndBar < 0))
                {
                    Note(s.Name + ": no open zone left, setup done");
                    Reset(s);
                }
            }
        }

        private void Begin(Side s, Level lvl, double wick)
        {
            s.Id = ++nextId;
            s.State = Taken;
            s.Lvl = lvl;
            s.Ext = wick;
            s.ExtBar = CurrentBar;
            s.TakenBar = CurrentBar;
        }

        /// <summary>Forget the setup. Before the MSS nothing could be traded, so its drawings go too.</summary>
        private void Reset(Side s)
        {
            if (s.State != Idle && s.State != Ready)
            {
                foreach (string p in new[] { "lv", "lvT", "sw", "swT" })
                    RemoveDrawObject("mgc_s" + s.Id + p);
                foreach (Zone z in s.Zones)
                    RemoveZone(z);
            }
            s.State = Idle;
            s.Lvl = null;
            s.MssBar = -1;
            s.MssSwing = null;
            s.Zones.Clear();
            s.Seen.Clear();
        }

        /// <summary>FVG, order block and breaker block near the swept level (each is added once).</summary>
        private void FindZones(Side s)
        {
            int d = s.Dir;

            if (UseFvg)
                for (int b = s.ExtBar + 2; b <= CurrentBar; b++)
                    if (IsFvg(d, b))
                        AddZone(s, "FVG", d > 0 ? Lo(b) : Lo(b - 2), d > 0 ? Hi(b - 2) : Hi(b), b - 2, b);

            if (UseOrderBlock)
                for (int k = s.ExtBar; k > s.Lvl.Bar && k > s.ExtBar - 5; k--)
                {
                    if (!Opposite(k, d))
                        continue;
                    int conf = FirstCloseBeyond(d, d > 0 ? Hi(k) : Lo(k), Math.Max(k + 1, s.ExtBar));
                    if (conf >= 0)
                        AddZone(s, "OB", Hi(k), Lo(k), k, conf);
                    break;
                }

            if (UseBreaker)
            {
                // swing between the swept level and the sweep: highest high for a buy, lowest low for a sell
                int sw = -1;
                for (int k = s.Lvl.Bar + 1; k < s.ExtBar; k++)
                    if (sw < 0 || (d > 0 ? Hi(k) >= Hi(sw) : Lo(k) <= Lo(sw)))
                        sw = k;
                while (sw > s.Lvl.Bar && !Opposite(sw, -d))
                    sw--;
                if (sw > s.Lvl.Bar)
                {
                    int first = sw;
                    double top = Hi(sw), bottom = Lo(sw);
                    for (int k = sw - 1; k > s.Lvl.Bar && Opposite(k, -d); k--)     // continuous candles
                    {
                        first = k;
                        top = Math.Max(top, Hi(k));
                        bottom = Math.Min(bottom, Lo(k));
                    }
                    int conf = FirstCloseBeyond(d, d > 0 ? top : bottom, s.ExtBar);
                    if (conf >= 0)
                        AddZone(s, "Breaker", top, bottom, first, conf);
                }
            }
        }

        /// <summary>A valid FVG made by the 5-minute candles b-2, b-1 and b (+1 bullish, -1 bearish).</summary>
        private bool IsFvg(int d, int b)
        {
            double gap = d > 0 ? Lo(b) - Hi(b - 2) : Lo(b - 2) - Hi(b);
            if (gap < MinFvgTicks * TickSize - TickSize / 2)
                return false;
            // valid only if the 2nd candle did not cross the 1st candle's low (bearish: high)
            return d > 0 ? Lo(b - 1) >= Lo(b - 2) : Hi(b - 1) <= Hi(b - 2);
        }

        private void AddZone(Side s, string kind, double top, double bottom, int start, int conf)
        {
            string key = kind + start;
            if (!s.Seen.Add(key))
                return;
            if (Distance(s, top, bottom) > NearAtr * atr)
                return;     // not near the STH / STL / ITH / ITL
            if (!HourAllows(s.Dir, conf))
                return;     // no ITL (buy) / ITH (sell) confirmed before it
            Zone z = new Zone();
            z.Key = key; z.Kind = kind; z.Dir = s.Dir; z.Top = top; z.Bottom = bottom; z.StartBar = start; z.ConfBar = conf;
            for (int b = conf + 1; b <= CurrentBar; b++)
                if (IsFilled(z, b))
                    return;
            z.Id = ++nextId;
            s.Zones.Add(z);
            zones.Add(z);
            Note(s.Name + ": " + kind + " " + Px(bottom) + "-" + Px(top) + " near the " + s.Lvl.Name);

            // keep the one or two zones nearest to the level
            List<Zone> open = s.Zones.Where(x => x.EndBar < 0).ToList();
            if (open.Count > MaxZones)
            {
                Zone drop = open.OrderByDescending(x => Distance(s, x.Top, x.Bottom)).First();
                s.Zones.Remove(drop);
                RemoveZone(drop);
            }
        }

        /// <summary>From the swept level to the nearest edge of the zone (0 when the level is inside or beyond it).</summary>
        private static double Distance(Side s, double top, double bottom)
        {
            return Math.Max(0, s.Dir > 0 ? bottom - s.Lvl.Price : s.Lvl.Price - top);
        }

        /// <summary>FVG: price traded to its far side. OB / breaker: a candle closed through its far side.</summary>
        private bool IsFilled(Zone z, int bar)
        {
            if (z.Kind == "FVG")
                return z.Dir > 0 ? Lo(bar) <= z.Bottom : Hi(bar) >= z.Top;
            return z.Dir > 0 ? Bars.GetClose(bar) < z.Bottom : Bars.GetClose(bar) > z.Top;
        }

        private void FillZones()
        {
            foreach (Zone z in zones)
                if (z.EndBar < 0 && IsFilled(z, CurrentBar))
                    z.EndBar = CurrentBar;
        }

        private void RemoveZone(Zone z)
        {
            zones.Remove(z);
            RemoveDrawObject("mgc_z" + z.Id);
            RemoveDrawObject("mgc_zT" + z.Id);
        }

        /// <summary>End of the day: zones stop here and both sides start again.</summary>
        private void EndDay()
        {
            Reset(buy);
            Reset(sell);
            foreach (Zone z in zones)
                if (z.EndBar < 0)
                    z.EndBar = CurrentBar;
        }

        private static Swing LastSwing(List<Swing> list, int beforeBar)
        {
            for (int q = list.Count - 1; q >= 0; q--)
                if (list[q].Bar < beforeBar)
                    return list[q];
            return null;
        }

        private int FirstCloseBeyond(int dir, double price, int fromBar)
        {
            for (int b = fromBar; b <= CurrentBar; b++)
                if ((Bars.GetClose(b) - price) * dir > 0)
                    return b;
            return -1;
        }

        /// <summary>A candle that closed against the direction (down-close for a buy).</summary>
        private bool Opposite(int bar, int dir)
        {
            return (Bars.GetClose(bar) - Bars.GetOpen(bar)) * dir < 0;
        }

        private double Hi(int bar) { return Bars.GetHigh(bar); }
        private double Lo(int bar) { return Bars.GetLow(bar); }

        #endregion

        #region Orders and prop firm limits

        /// <summary>The order that should be working now, or null.</summary>
        private Plan BestPlan()
        {
            blocked = WhyBlocked();
            if (blocked != "")
                return null;
            double room = RiskRoom();
            // the newest sweep first
            foreach (Side s in new[] { buy, sell }.OrderByDescending(x => x.State == Ready ? x.ExtBar : -1))
            {
                if (s.State != Ready)
                    continue;
                int d = s.Dir;
                if (HourFirst && (hourLevel == null || hourLevel.Dir == d))
                {
                    blocked = s.Name + " setup ready, but no " + (d > 0 ? "ITL" : "ITH") + " confirmed on the 1-hour chart";
                    continue;
                }
                if (UseEma && emaSide != d)
                {
                    blocked = s.Name + " setup ready, but price is not " + (d > 0 ? "above" : "below") + " the EMA " + EmaPeriod;
                    continue;
                }
                Plan best = null;
                foreach (Zone z in s.Zones)
                {
                    if (z.EndBar >= 0 || !HourAllows(d, z.ConfBar))
                        continue;
                    bool middle = EntryPoint == MgcEntryPoint.ZoneMiddle || (EntryPoint == MgcEntryPoint.FvgMiddle && z.Kind == "FVG");
                    double entry = middle ? (z.Top + z.Bottom) / 2 : d > 0 ? z.Top : z.Bottom;
                    entry = Round(entry);
                    double stop = Round(s.Ext - d * StopBufferTicks * TickSize);
                    double risk = (entry - stop) * d;
                    if (risk < TickSize / 2 || (Closes[0][0] - entry) * d <= 0)
                        continue;       // price is already past the entry: do not chase
                    int qty = (int)Math.Min(MaxContracts, Math.Floor(room / (risk * PointValue) + 1e-9));
                    if (qty < 1)
                    {
                        blocked = z.Kind + " stop is $" + (risk * PointValue).ToString("0") + " a contract, allowed $" + room.ToString("0");
                        continue;
                    }
                    if (best != null && (entry - best.Entry) * d <= 0)
                        continue;       // the zone price reaches first
                    best = new Plan();
                    best.Side = s; best.Zone = z; best.Entry = entry; best.Stop = stop; best.Target = FindTarget(d, entry, risk); best.Qty = qty;
                }
                if (best != null)
                {
                    blocked = "";
                    return best;
                }
            }
            return null;
        }

        private double FindTarget(int d, double entry, double risk)
        {
            if (TargetMode == MgcTargetMode.OppositeLiquidity)
            {
                double best = double.NaN;
                foreach (Level v in levels)
                    if (v.Dir == d && (v.Price - entry) * d >= MinRewardRisk * risk - TickSize / 2
                        && (double.IsNaN(best) || (best - v.Price) * d > 0))
                        best = v.Price;
                if (!double.IsNaN(best))
                    return Round(best);
            }
            return Round(entry + d * FixedRewardRisk * risk);
        }

        /// <summary>Dollars the next trade may lose without breaking any limit.</summary>
        private double RiskRoom()
        {
            double room = RiskPerTrade;
            if (DailyLossLimit > 0)
                room = Math.Min(room, DailyLossLimit + Math.Min(dayPnl, AccountDayPnl()));
            if (TrailingDrawdown > 0)
                room = Math.Min(room, TrailingDrawdown - (peak - equity));
            if (AccountFloor > 0 && State == State.Realtime)
                room = Math.Min(room, Account.Get(AccountItem.CashValue, Currency.UsDollar) - AccountFloor);
            return room;
        }

        private double AccountDayPnl()
        {
            return UseAccountPnl && State == State.Realtime
                ? Account.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar) : dayPnl;
        }

        private string WhyBlocked()
        {
            if (tradesToday >= MaxTradesPerDay) return "max trades for the day";
            if (lossesToday >= MaxLossesPerDay) return "max losses for the day";
            if (DailyProfitStop > 0 && Math.Max(dayPnl, AccountDayPnl()) >= DailyProfitStop) return "daily profit reached";
            if (RiskRoom() <= 0) return "loss limit reached";
            if (!sessions.Any(w => InWindow(closeMin, w)) || (closeMin >= Hm(FlattenTime) && closeMin <= DayEndMin))
                return "outside the entry sessions";
            // an order sent now works for the next 5 minutes at least
            for (int m = closeMin; m < closeMin + 5; m++)
                if (noTrade.Any(w => InWindow(m % 1440, w))) return "no-trade window";
            return "";
        }

        /// <summary>Send, keep, replace or cancel the entry order.</summary>
        private void SyncOrder()
        {
            if (tradeOpen || Position.MarketPosition != MarketPosition.Flat)
            {
                if (entryOrder != null)
                    CancelOrder(entryOrder);    // rest of a partly filled entry
                return;
            }
            Plan p = BestPlan();
            if (work != null)
            {
                bool same = p != null && p.Zone == work.Zone && p.Qty == work.Qty && Math.Abs(p.Stop - work.Stop) < TickSize / 2;
                if (same && Math.Abs(p.Target - work.Target) > TickSize / 2)
                {
                    // the nearest opposite liquidity changed: only the target moves, the order keeps its place
                    work.Target = p.Target;
                    SetProfitTarget(p.Side.Dir > 0 ? LongSignal : ShortSignal, CalculationMode.Price, p.Target);
                }
                if (!same && entryOrder != null)
                {
                    resubmit = true;            // OnOrderUpdate sends the new one once this is cancelled
                    CancelOrder(entryOrder);
                }
                return;
            }
            if (p == null)
                return;

            string signal = p.Side.Dir > 0 ? LongSignal : ShortSignal;
            SetStopLoss(signal, CalculationMode.Price, p.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, p.Target);
            work = p;
            workBar = CurrentBars[0];
            orderNo++;
            Order o = p.Side.Dir > 0 ? EnterLongLimit(0, true, p.Qty, p.Entry, signal) : EnterShortLimit(0, true, p.Qty, p.Entry, signal);
            if (o == null)
            {
                work = null;                    // NinjaTrader ignored it; tried again on the next candle
                return;
            }
            Note(string.Format("{0} limit x{1} @ {2} ({3}) stop {4} target {5}", p.Side.Name, p.Qty, Px(p.Entry), p.Zone.Kind,
                               Px(p.Stop), Px(p.Target)));
        }

        /// <summary>Once the trade was up by the size of its stop (x MoveStopAtR), the stop goes to the entry price.</summary>
        private void MoveStop()
        {
            if (!MoveStopToEntry || !tradeOpen || trade == null || trade.MovedBar >= 0 || entryOrder != null
                || Position.MarketPosition == MarketPosition.Flat)
                return;
            // only candles that opened after the fill: the high / low of the fill candle can be from before it
            if (Time[1] < fillTime)
                return;
            int d = trade.Side.Dir;
            double entry = Position.AveragePrice, risk = (entry - trade.Stop) * d;
            double best = d > 0 ? High[0] - entry : entry - Low[0];
            if (risk <= 0 || best < risk * MoveStopAtR - TickSize / 100)
                return;

            trade.MovedBar = CurrentBar;
            trade.MovedStop = Round(entry);
            string signal = d > 0 ? LongSignal : ShortSignal;
            double market = d > 0 ? Math.Min(Close[0], GetCurrentBid()) : Math.Max(Close[0], GetCurrentAsk());
            if ((market - trade.MovedStop) * d >= TickSize * 0.99)
            {
                SetStopLoss(signal, CalculationMode.Price, trade.MovedStop, false);
                Note("stop moved to entry " + Px(trade.MovedStop));
                return;
            }
            // price is already back at the entry: a stop there would be rejected
            Note("back at entry " + Px(trade.MovedStop) + ", closing");
            if (d > 0) ExitLong(FlatSignal, LongSignal);
            else ExitShort(FlatSignal, ShortSignal);
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            if (order.Name != LongSignal && order.Name != ShortSignal)
                return;
            if (!Order.IsTerminalState(orderState))
            {
                entryOrder = order;
                return;
            }
            entryOrder = null;
            bool again = resubmit;
            resubmit = false;
            if (filled > 0)
                return;
            RemoveOrderLines(orderNo);
            work = null;
            if (again)
                SyncOrder();
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            string name = execution.Order != null ? execution.Order.Name : execution.Name;
            bool bought = execution.Order != null
                ? execution.Order.OrderAction == OrderAction.Buy || execution.Order.OrderAction == OrderAction.BuyToCover
                : marketPosition == MarketPosition.Long;

            if ((name == LongSignal || name == ShortSignal) && !tradeOpen && work != null)
            {
                tradeOpen = true;
                trade = work;
                tradesToday++;
                fillPending = true;
                fillBar = CurrentBars[0];
                fillTime = time;
                Note(trade.Side.Name + ": filled at " + Px(price));
                Reset(trade.Side);              // the next trade on this side needs a new sweep and MSS
            }

            netQty += bought ? quantity : -quantity;
            cash += (bought ? -1 : 1) * price * quantity;
            tradeFees += execution.Commission;
            if (netQty != 0)
                return;

            double pnl = cash * PointValue - tradeFees;
            cash = tradeFees = 0;
            if (skipTradePnl)
                skipTradePnl = false;
            else
            {
                dayPnl += pnl;
                equity += pnl;
                peak = Math.Max(peak, equity);
                // out at the moved stop costs only the fees: not a loss, unless price jumped well past it
                double small = trade != null && trade.MovedBar >= 0
                    ? Math.Abs(trade.Entry - trade.Stop) * trade.Qty * PointValue / 4 : 0;
                if (pnl < -small)
                    lossesToday++;
            }
            closeKind = name == "Profit target" ? 1 : name == "Stop loss" ? 2 : 3;
            closeText = "at " + Px(price) + "  " + (pnl < 0 ? "-$" : "+$") + Math.Abs(pnl).ToString("0");
            Note((closeKind == 1 ? "Target hit " : closeKind == 2 ? "Stopped " : "Flat ") + closeText);
            closedTrade = trade;
            closedBar = workBar;
            closedNo = orderNo;
            closePending = trade != null;
            tradeOpen = false;
            trade = null;
            if (entryOrder != null)
                CancelOrder(entryOrder);
            else
                work = null;
        }

        /// <summary>The position is gone but its exit was never reported (for example a reconnect).</summary>
        private void ForgetTrade()
        {
            Note("position closed outside the strategy");
            tradeOpen = false;
            trade = null;
            netQty = 0;
            cash = tradeFees = 0;
            skipTradePnl = false;
            if (entryOrder == null)
                work = null;
        }

        /// <summary>Highest equity so far, open profit included (the strict way prop firms trail the drawdown).</summary>
        private void UpdatePeak()
        {
            if (Position.MarketPosition == MarketPosition.Flat || skipTradePnl || trade == null)
                return;
            double best = trade.Side.Dir > 0 ? High[0] - Position.AveragePrice : Position.AveragePrice - Low[0];
            // never more than the target pays
            best = Math.Min(best, Math.Abs(trade.Target - Position.AveragePrice));
            peak = Math.Max(peak, equity + best * Position.Quantity * PointValue);
        }

        #endregion

        #region Drawing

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

        private void DrawAll()
        {
            foreach (Zone z in zones)
                if (z.Kind == "FVG" ? DrawFvg : z.Kind == "OB" ? DrawOrderBlock : DrawBreaker)
                    DrawZone(z);
            zones.RemoveAll(z => z.EndBar >= 0);        // finished; its box stays on the chart

            if (DrawStructure)
            {
                DrawLevels();
                DrawSide(buy);
                DrawSide(sell);
                if (hourLabelBar >= 0 && hourLevel != null)
                    DrawLabel("mgc_h" + hourLevel.Id, hourLevel.Name + " confirmed: " + (hourLevel.Dir < 0 ? "buy" : "sell"),
                              Ago(hourLabelBar), hourLevel.Price, hourLevel.Dir, Brushes.Orange);
                hourLabelBar = -1;
            }

            if (DrawTrades)
            {
                if (closePending)
                {
                    DrawFill(closedTrade, closedNo);
                    DrawOrderLines(closedTrade, closedNo, closedBar, closeKind);
                }
                if (tradeOpen)
                {
                    DrawFill(trade, orderNo);
                    DrawOrderLines(trade, orderNo, workBar, 0);
                }
                else if (work != null)
                    DrawOrderLines(work, orderNo, workBar, 0);
            }
            closePending = false;

            if (!ShowStatus)
                return;
            if (State == State.Realtime || CurrentBar >= Bars.Count - 2)
                DrawStatus();
        }

        /// <summary>The nearest untaken STH / STL and ITH / ITL ("Levels shown" of each).</summary>
        private void DrawLevels()
        {
            foreach (int dir in new[] { 1, -1 })
                foreach (bool itf in new[] { true, false })
                {
                    int n = 0;
                    foreach (Level v in levels.Where(x => x.Marked && x.Dir == dir && x.Itf == itf).OrderBy(x => x.Price * dir).ToList())
                    {
                        if (n++ >= LevelsShown)
                        {
                            if (v.Drawn)
                            {
                                RemoveDrawObject("mgc_lv" + v.Id);
                                RemoveDrawObject("mgc_lvT" + v.Id);
                                v.Drawn = false;
                            }
                            continue;
                        }
                        v.Drawn = true;
                        Brush c = itf ? Brushes.Orange : Brushes.Gray;
                        Draw.Line(this, "mgc_lv" + v.Id, false, Ago(v.Bar), v.Price, 0, v.Price, c,
                                  itf ? DashStyleHelper.Solid : DashStyleHelper.Dot, 1);
                        LineText("mgc_lvT" + v.Id, v.Name + " " + Px(v.Price), Ago(v.Bar), v.Price, c);
                    }
                }
        }

        private void DrawSide(Side s)
        {
            if (s.State < Swept)
                return;
            string k = "mgc_s" + s.Id;
            int d = s.Dir;
            Brush c = d > 0 ? Brushes.DodgerBlue : Brushes.Orange;
            if (s.Lvl.Marked)
            {
                Draw.Line(this, k + "lv", false, Ago(s.Lvl.Bar), s.Lvl.Price, Ago(s.ExtBar), s.Lvl.Price, c, DashStyleHelper.Solid, 1);
                LineText(k + "lvT", s.Lvl.Name + " " + Px(s.Lvl.Price), Ago(s.Lvl.Bar), s.Lvl.Price, c);
            }
            if (d > 0) Draw.TriangleUp(this, k + "sw", false, Ago(s.ExtBar), s.Ext - 3 * TickSize, c);
            else Draw.TriangleDown(this, k + "sw", false, Ago(s.ExtBar), s.Ext + 3 * TickSize, c);
            DrawLabel(k + "swT", s.Lvl.Name + " sweep " + Px(s.Ext), Ago(s.ExtBar), s.Ext, -2 * d, c);
            if (s.State == Ready)
            {
                Draw.Line(this, k + "ms", false, Ago(s.MssSwing.Bar), s.MssSwing.Price, Ago(s.MssBar), s.MssSwing.Price,
                          Brushes.Aqua, DashStyleHelper.Solid, 1);
                DrawLabel(k + "msT", "MSS " + Px(s.MssSwing.Price), Ago(s.MssSwing.Bar), s.MssSwing.Price, d, Brushes.Aqua);
            }
        }

        private void DrawZone(Zone z)
        {
            Brush c = z.Kind == "FVG" ? Brushes.Gold : z.Kind == "OB" ? Brushes.MediumPurple : Brushes.Silver;
            int end = z.EndBar >= 0 ? z.EndBar : CurrentBar;
            Draw.Rectangle(this, "mgc_z" + z.Id, false, Ago(z.StartBar), z.Top, Ago(end), z.Bottom, Brushes.Transparent, c, 25);
            DrawLabel("mgc_zT" + z.Id, (z.Dir > 0 ? "+" : "-") + z.Kind, Ago((z.StartBar + end) / 2),
                      z.Dir > 0 ? z.Bottom : z.Top, -z.Dir, c);      // outside the box: the entry line is in its middle
        }

        private void DrawFill(Plan p, int no)
        {
            if (!fillPending)
                return;
            fillPending = false;
            int a = 0;
            while (a < CurrentBar && Time[a + 1] >= fillTime)
                a++;
            if (p.Side.Dir > 0) Draw.ArrowUp(this, "mgc_o" + no + "f", false, a, Low[a] - 3 * TickSize, Brushes.LimeGreen);
            else Draw.ArrowDown(this, "mgc_o" + no + "f", false, a, High[a] + 3 * TickSize, Brushes.Red);
        }

        /// <summary>Entry, stop and target as solid 1-pixel lines, price written on the line. exitKind: 1 target, 2 stop, 3 flat.</summary>
        private void DrawOrderLines(Plan p, int no, int fromBar, int exitKind)
        {
            string k = "mgc_o" + no;
            int a = Ago(fromBar), mid = Ago((fromBar + CurrentBar) / 2);
            Draw.Line(this, k + "en", false, a, p.Entry, 0, p.Entry, Brushes.Gold, DashStyleHelper.Solid, 1);
            bool moved = p.MovedBar >= 0;
            Draw.Line(this, k + "sl", false, a, p.Stop, moved ? Ago(p.MovedBar) : 0, p.Stop, Brushes.Red, DashStyleHelper.Solid, 1);
            if (moved)
                Draw.Line(this, k + "be", false, Ago(p.MovedBar), p.MovedStop, 0, p.MovedStop, Brushes.Red, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "tp", false, a, p.Target, 0, p.Target, Brushes.LimeGreen, DashStyleHelper.Solid, 1);
            LineText(k + "enT", p.Side.Name + " x" + p.Qty + " " + Px(p.Entry) + (exitKind == 3 ? "  flat " + closeText : ""), mid, p.Entry, Brushes.Gold);
            LineText(k + "slT", "Stop " + Px(p.Stop) + (moved ? "  moved to entry" : "") + (exitKind == 2 ? "  hit" : ""), mid, p.Stop, Brushes.Red);
            LineText(k + "tpT", "Target " + Px(p.Target) + (exitKind == 1 ? "  hit" : ""), mid, p.Target, Brushes.LimeGreen);
        }

        private void RemoveOrderLines(int no)
        {
            foreach (string p in new[] { "en", "sl", "tp", "enT", "slT", "tpT" })
                RemoveDrawObject("mgc_o" + no + p);
        }

        private string StateText(Side s)
        {
            if (tradeOpen && trade != null && trade.Side == s)
                return "in the trade, x" + trade.Qty + " from " + Px(trade.Entry) + (trade.MovedBar >= 0 ? ", stop at entry" : "");
            switch (s.State)
            {
                case Taken: return s.Lvl.Name + " " + Px(s.Lvl.Price) + " taken, waiting for the close back";
                case Swept: return s.Lvl.Name + " swept, waiting for the MSS through " + Px(s.MssSwing.Price);
                case Ready:
                    if (work != null && work.Side == s)
                        return "order working: x" + work.Qty + " " + Px(work.Entry) + "  stop " + Px(work.Stop) + "  target " + Px(work.Target);
                    return s.Zones.Any(z => z.EndBar < 0) ? "MSS done, zone open" : "MSS done, waiting for a zone";
                default: return "waiting for a sweep";
            }
        }

        private void DrawStatus()
        {
            string text = "MGC ICT  (entries " + EntrySessions + ", flat " + HhmmText(FlattenTime) + " NY)\n"
                        + (HourFirst ? "1 hour: " + (hourLevel == null ? "waiting for an ITH / ITL"
                            : hourLevel.Name + " " + Px(hourLevel.Price) + " confirmed, " + (hourLevel.Dir < 0 ? "buys" : "sells") + " only") + "\n" : "")
                        + "Buy: " + StateText(buy) + "\n"
                        + "Sell: " + StateText(sell) + "\n"
                        + "Trades " + tradesToday + " / " + MaxTradesPerDay + ", losses " + lossesToday + " / " + MaxLossesPerDay
                        + ", day P&L $" + dayPnl.ToString("0") + "\n"
                        + (blocked != "" ? "No new order: " + blocked + "\n" : "")
                        + "Last: " + lastNote;
            Draw.TextFixed(this, "mgc_status", text, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        #endregion

        #region Helpers

        private double PointValue { get { return Instrument.MasterInstrument.PointValue; } }

        private double Round(double p) { return Instrument.MasterInstrument.RoundToTickSize(p); }

        /// <summary>Average true range of the last 14 candles.</summary>
        private void UpdateAtr()
        {
            double sum = 0;
            for (int i = 0; i < 14; i++)
                sum += Math.Max(High[i], Close[i + 1]) - Math.Min(Low[i], Close[i + 1]);
            atr = sum / 14;
        }

        /// <summary>Reads "2000-0000,0700-1000" (HHMM). A window may run past midnight.</summary>
        private static bool ParseWindows(string text, List<int[]> list)
        {
            list.Clear();
            foreach (string part in (text ?? "").Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] ab = part.Split('-');
                int a, b;
                if (ab.Length != 2 || !int.TryParse(ab[0], out a) || !int.TryParse(ab[1], out b)
                    || a < 0 || b < 0 || a > 2359 || b > 2400 || a % 100 > 59 || b % 100 > 59 || a == b)
                    return false;
                list.Add(new[] { Hm(a), Hm(b) });
            }
            return true;
        }

        private static bool InWindow(int minute, int[] w)
        {
            return w[0] < w[1] ? minute >= w[0] && minute < w[1] : minute >= w[0] || minute < w[1];
        }

        private DateTime ToNy(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int MinuteOfDay(DateTime t) { return t.Hour * 60 + t.Minute; }

        private static int Hm(int hhmm) { return (hhmm / 100) * 60 + hhmm % 100; }

        private static string HhmmText(int hhmm) { return (hhmm / 100).ToString("00") + ":" + (hhmm % 100).ToString("00"); }

        private static string Px(double p) { return p.ToString("0.0"); }

        private void Note(string text)
        {
            lastNote = text;
            if (PrintEvents)
                Print(Times[0][0].ToString("yyyy-MM-dd HH:mm") + "  MGC  " + text);
        }

        #endregion

        #region Properties

        // ---------- 1-hour direction ----------
        [NinjaScriptProperty]
        [Display(Name = "Confirm ITH / ITL first", Description = "After an ITL is confirmed on the 1-hour chart: only buys. After an ITH: only sells.", Order = 0, GroupName = "1. Liquidity and MSS")]
        public bool HourFirst { get; set; }

        // ---------- Liquidity and MSS ----------
        [NinjaScriptProperty]
        [Display(Name = "Sweeps to trade", Order = 1, GroupName = "1. Liquidity and MSS")]
        public MgcSweepLevels SweepLevels { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "STH / STL type (5m)", Description = "Three swings: the middle swing low is lower than the swing lows left and right of it (high: higher).", Order = 2, GroupName = "1. Liquidity and MSS")]
        public MgcSwingType ShortTermType { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "STH / STL needs an FVG", Description = "Three swings only: a valid FVG between the middle and the right swing (bullish after an STL, bearish after an STH).", Order = 3, GroupName = "1. Liquidity and MSS")]
        public bool ShortTermNeedsFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "ITH / ITL type (1h)", Description = "The same choice on the 1-hour chart.", Order = 4, GroupName = "1. Liquidity and MSS")]
        public MgcSwingType IntermediateType { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 5, GroupName = "1. Liquidity and MSS")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(5, 2000)]
        [Display(Name = "STH / STL max age (5m bars)", Order = 6, GroupName = "1. Liquidity and MSS")]
        public int StMaxAgeBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 60)]
        [Display(Name = "ITH / ITL max age (days)", Order = 7, GroupName = "1. Liquidity and MSS")]
        public int ItMaxAgeDays { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Bars to close back", Description = "A sweep must close back inside within this many candles. 0 = the same candle.", Order = 8, GroupName = "1. Liquidity and MSS")]
        public int SweepCloseBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Max bars from sweep to MSS", Order = 9, GroupName = "1. Liquidity and MSS")]
        public int MssMaxBars { get; set; }

        // ---------- Entry zones ----------
        [NinjaScriptProperty]
        [Display(Name = "Use FVG", Order = 1, GroupName = "2. Entry zones")]
        public bool UseFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use order block", Order = 2, GroupName = "2. Entry zones")]
        public bool UseOrderBlock { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use breaker block", Order = 3, GroupName = "2. Entry zones")]
        public bool UseBreaker { get; set; }

        [NinjaScriptProperty]
        [Range(1, 5)]
        [Display(Name = "Max zones per setup", Order = 4, GroupName = "2. Entry zones")]
        public int MaxZones { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20)]
        [Display(Name = "Near the level (x ATR 14)", Description = "Largest distance from the swept level to the zone.", Order = 5, GroupName = "2. Entry zones")]
        public double NearAtr { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 6, GroupName = "2. Entry zones")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Bars to find a zone after the MSS", Order = 7, GroupName = "2. Entry zones")]
        public int ZoneMaxBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry at", Order = 8, GroupName = "2. Entry zones")]
        public MgcEntryPoint EntryPoint { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use EMA filter", Description = "Buy only above the 5-minute EMA, sell only below it.", Order = 9, GroupName = "2. Entry zones")]
        public bool UseEma { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "EMA period", Order = 10, GroupName = "2. Entry zones")]
        public int EmaPeriod { get; set; }

        // ---------- Stop and target ----------
        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer (ticks)", Description = "0 = exactly at the STL low / STH high.", Order = 1, GroupName = "3. Stop and target")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target", Order = 2, GroupName = "3. Stop and target")]
        public MgcTargetMode TargetMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 50)]
        [Display(Name = "Minimum reward / risk", Description = "Opposite liquidity closer than this is skipped.", Order = 3, GroupName = "3. Stop and target")]
        public double MinRewardRisk { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 50)]
        [Display(Name = "Fixed reward / risk", Description = "Used for the fixed target, and when there is no opposite liquidity.", Order = 4, GroupName = "3. Stop and target")]
        public double FixedRewardRisk { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move stop to entry", Description = "Moves the stop to the entry price once the trade was up far enough. Checked when a 5-minute candle closes.", Order = 5, GroupName = "3. Stop and target")]
        public bool MoveStopToEntry { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 50)]
        [Display(Name = "Move it at (x the stop)", Description = "1 = the trade was up by the size of the stop.", Order = 6, GroupName = "3. Stop and target")]
        public double MoveStopAtR { get; set; }

        // ---------- Hours ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry sessions", Description = "HHMM New York. Asia 2000-0000 and New York 0700-1000. Separate sessions with a comma.", Order = 1, GroupName = "4. Hours (New York)")]
        public string EntrySessions { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1800)]
        [Display(Name = "End of day (flat)", Order = 2, GroupName = "4. Hours (New York)")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No-trade windows", Description = "News times, for example 0825-0840,1355-1410. Empty = none. Open positions are kept.", Order = 3, GroupName = "4. Hours (New York)")]
        public string NoTradeWindows { get; set; }

        // ---------- Prop firm ----------
        [NinjaScriptProperty]
        [Range(1, 1000000)]
        [Display(Name = "Risk per trade ($)", Order = 1, GroupName = "5. Prop firm limits")]
        public double RiskPerTrade { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "5. Prop firm limits")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Daily loss limit ($, 0 = off)", Order = 3, GroupName = "5. Prop firm limits")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Stop after daily profit ($, 0 = off)", Order = 4, GroupName = "5. Prop firm limits")]
        public double DailyProfitStop { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max trades per day", Order = 5, GroupName = "5. Prop firm limits")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Max losing trades per day", Order = 6, GroupName = "5. Prop firm limits")]
        public int MaxLossesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Trailing drawdown ($, 0 = off)", Description = "Counted from the moment the strategy is enabled.", Order = 7, GroupName = "5. Prop firm limits")]
        public double TrailingDrawdown { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000000)]
        [Display(Name = "Account floor ($, 0 = off)", Description = "The balance at which your firm closes the account. Live only.", Order = 8, GroupName = "5. Prop firm limits")]
        public double AccountFloor { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Count the account's own day P&L", Description = "Live only: also counts trades made outside this strategy or before a restart.", Order = 9, GroupName = "5. Prop firm limits")]
        public bool UseAccountPnl { get; set; }

        // ---------- Display ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "6. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Draw FVG", Order = 2, GroupName = "6. Display")]
        public bool DrawFvg { get; set; }

        [Display(Name = "Draw order block", Description = "Drawing only. Order blocks are traded either way: see 2. Entry zones.", Order = 3, GroupName = "6. Display")]
        public bool DrawOrderBlock { get; set; }

        [Display(Name = "Draw breaker block", Description = "Drawing only. Breakers are traded either way: see 2. Entry zones.", Order = 4, GroupName = "6. Display")]
        public bool DrawBreaker { get; set; }

        [Display(Name = "Draw levels, sweep and MSS", Order = 5, GroupName = "6. Display")]
        public bool DrawStructure { get; set; }

        [Display(Name = "Mark only STH / STL with an FVG", Description = "Drawing only: an STH / STL is marked when a valid FVG lies between its middle and right swing. To trade only those as well, switch on 'STH / STL needs an FVG'.", Order = 6, GroupName = "6. Display")]
        public bool MarkFvgOnly { get; set; }

        [Display(Name = "Draw entry, stop and target", Order = 7, GroupName = "6. Display")]
        public bool DrawTrades { get; set; }

        [Display(Name = "Show status note", Order = 8, GroupName = "6. Display")]
        public bool ShowStatus { get; set; }

        [Range(0, 20)]
        [Display(Name = "Levels shown (of each type)", Order = 9, GroupName = "6. Display")]
        public int LevelsShown { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 10, GroupName = "6. Display")]
        public int BoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 11, GroupName = "6. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 12, GroupName = "6. Display")]
        public int StatusTextSize { get; set; }

        #endregion
    }
}
