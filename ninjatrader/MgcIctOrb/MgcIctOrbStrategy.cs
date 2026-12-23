// =====================================================================================
//  MgcIctOrbStrategy  -  NinjaTrader 8 strategy for MGC (Micro Gold), 5-minute chart
//  All times are New York time. One trade per session, so at most two a day.
//
//  ASIA 20:00-00:00
//    1. Opening range breakout: range 20:00-20:30. The 1-hour bias at 20:30 sets the side (premium:
//       sell, discount: buy). After a 5-minute close outside the range on that side, a limit order
//       waits at the range low (sell) / high (buy) for the pullback.
//       2 lots, stop 12 points, targets 12 and 17 points; when target 1 is hit the other lot's stop
//       moves to breakeven. Not filled by 21:00 -> cancelled.
//       Range over 15 points -> no breakout trade.
//    2. If the breakout gave no trade: MSS entry. The first MSS after 20:00 sets the direction; if
//       the market shifts the other way the MSS and the direction change once. Only the first FVG or
//       breaker of the MSS is marked, and it stays (with its limit order) to the end of the session.
//       Order only if the entry is on the bias side (sell in premium, buy in discount).
//       1 lot, stop at the high / low of the FVG's first candle or of the breaker candles, 20 points
//       at most; target the nearest swing if it is 15 points or more away, otherwise 15 points.
//
//  NEW YORK 08:30-11:00
//    Opening range breakout only: range 08:30-09:00 (it takes in the 08:30 US news). Side,
//    close outside the range and limit order at the range high / low as in Asia. 2 lots, stop at the middle
//    of the range, targets 12 and 20 points; when target 1 is hit the other lot's stop moves to
//    breakeven. Range over 30 points -> no trade. Not filled by 10:00 -> cancelled. Everything closed at 11:00.
//    No trade if the Asia session before it (20:00-00:00, high to low) was over 30 points.
//
//  Common
//    Bias     : the latest 1-hour swing high and low are the range, 50% is equilibrium. If price
//               trades past the swing, the range stretches to the new high / low.
//    MSS      : a 5-minute candle CLOSES through the last swing against the current structure.
//    Entry    : FVG: midpoint. Breaker (consecutive same-colour candles, body to body): buy at the
//               top body, sell at the bottom body. Unicorn (FVG over breaker): midpoint of the overlap.
//    End      : open trades are closed at the end of the session.
//
//  1-hour candles are built from the 5-minute candles, so no second data series is needed and only
//  finished candles are used.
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
    public class MgcIctOrbStrategy : Strategy
    {
        #region Private types and fields

        private const string LongSignal  = "MGC Long";
        private const string ShortSignal = "MGC Short";
        private const string FlatSignal  = "MGC Flat";
        private const int BarMin = 5;

        private enum ZoneKind { Fvg, Breaker, Unicorn }
        private enum TradeState { Working, Open, Closed }

        private class SwingPoint
        {
            public int Bar;
            public double Price;
        }

        private class HourBar
        {
            public double High, Low;
            public int HighBar, LowBar;       // 5-minute bars that made the high / low
        }

        private class Zone
        {
            public ZoneKind Kind;
            public double Top, Bottom, Entry;
            public double StopRef;            // high (sell) / low (buy) of the FVG's first candle or the breaker candles
            public int StartBar, FormedBar;
            public int EndBar = -1;           // bar on which price came back to the entry (zone used up)
            public string Tag;
        }

        /// <summary>A market structure shift and the entry zones of its leg.</summary>
        private class Setup
        {
            public int Dir;                   // -1 sell, +1 buy
            public int MssBar, SwingBar;
            public double Level;              // swing price the MSS closed through
            public double Ext;                // high (sell) / low (buy) of the leg: the stop goes beyond it
            public int ExtBar;
            public Zone Breaker;
            public readonly List<Zone> Zones = new List<Zone>();
            public string Tag;
        }

        private class SessionInfo
        {
            public string Name, Tag;
            public bool Asia;
            public DateTime StartTime;        // New York time
            public int OrbDir;                // side of the breakout, 0 until the opening range is complete
            public bool OrbOver;              // the breakout order was sent or skipped
            // breakout rules of this session
            public int RangeMinutes, OrderEnd;            // minutes from the session start
            public double MaxRange, Target1, Target2;
            public double StopPoints;                     // 0 = the middle of the opening range
            public int Lots;                              // per target
            public bool BreakEven;                        // after target 1
            public int StartBar;
            public double OrHigh = double.MinValue, OrLow = double.MaxValue;
            public bool OrDone;
            public bool Done;                 // trade taken, or an order was rejected
            public string DoneText;
            public int SetupCount;
            public Setup Setup;               // Asia: the current MSS
            // 1-hour range as drawn: follows the live range, frozen while an order or trade is on and after it
            public bool HasRange;
            public double RangeHigh, RangeLow;
            public int RangeHighBar, RangeLowBar;
        }

        /// <summary>One lot size with its own target; a trade has one or two of them.</summary>
        private class Leg
        {
            public string Signal;
            public int Quantity;
            public double Target;
            public Order Order;               // entry order while it is working
            public bool Ended, CancelSent;    // Ended: entry order filled, cancelled or rejected
            public bool Filled;
            public int ExitKind;              // 0 open, 1 target, 2 stop, 3 flat
            public double FillPrice, ExitPrice;
            public int ExitBar = -1;
        }

        private class Trade
        {
            public int Dir, OrderBar;
            public bool Orb;                  // breakout trade (no zone)
            public TradeState State;
            public double Entry, Stop;
            public bool BreakEven;            // the stop has been moved to the entry
            public int BreakEvenBar = -1;
            public readonly List<Leg> Legs = new List<Leg>();
            public Zone Zone;
            public Setup Setup;
            public SessionInfo Session;
            public bool FillPending, Rejected;
            public string CancelReason;
            public string Tag;
        }

        private TimeZoneInfo nyTz;
        // 5-minute structure
        private readonly List<SwingPoint> highs = new List<SwingPoint>();
        private readonly List<SwingPoint> lows = new List<SwingPoint>();
        private int structure;                // +1 last break was up, -1 down, 0 unknown
        // 1-hour range
        private readonly List<HourBar> hours = new List<HourBar>();
        private HourBar hour;
        private DateTime hourKey = DateTime.MinValue;
        private bool haveHigh, haveLow;
        private double rangeHigh, rangeLow;
        private int rangeHighBar, rangeLowBar;
        // high and low of the latest Asia session (also when Asia is not traded)
        private DateTime asiaStart = DateTime.MinValue;
        private double asiaHigh, asiaLow;
        // session and trade
        private SessionInfo ses;
        private Trade trade;
        private int tradeCount;
        // drawing
        private Brush textBrush;
        private readonly Dictionary<Brush, Brush> faded = new Dictionary<Brush, Brush>();
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC 5-minute. Asia (20:00-00:00): opening range breakout, otherwise MSS + first FVG / breaker. "
                            + "New York (08:30-11:00): opening range breakout. One trade per session.";
                Name = "MgcIctOrbStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;     // two lots with their own targets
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

                TradeAsia = true;
                AsiaStart = 2000;
                AsiaEnd = 2400;
                TradeNewYork = true;
                NewYorkStart = 830;
                NewYorkEnd = 1100;
                FlattenAtSessionEnd = true;
                TradeSunday = false;
                TradeMonday = false;

                AsiaRangeMinutes = 30;
                AsiaOrderMinutes = 30;
                AsiaMaxRangePoints = 15;
                AsiaLotsPerTarget = 1;
                AsiaOrbStopPoints = 12;
                AsiaOrbTarget1 = 12;
                AsiaOrbTarget2 = 17;
                AsiaBreakEven = true;
                AsiaMssContracts = 1;
                AsiaMssMaxStop = 20;
                AsiaMssTarget = 15;
                AsiaSkipNearSwing = false;
                AsiaMssNeedsBias = true;

                HourSwingStrength = 2;
                SwingStrength = 2;

                UseFvg = true;
                UseBreaker = true;
                UseUnicorn = true;
                MinFvgTicks = 5;
                BreakerNeedsSweep = true;
                MaxBreakerCandles = 5;

                NewYorkRangeMinutes = 30;
                NewYorkOrderEnd = 1000;
                NewYorkMaxRangePoints = 30;
                NewYorkMaxAsiaRange = 30;
                NewYorkLotsPerTarget = 1;
                NewYorkTarget1 = 12;
                NewYorkTarget2 = 20;
                NewYorkBreakEven = true;

                StopBufferTicks = 2;
                MinStopPoints = 3;

                PrintEvents = true;
                ShowDrawings = true;
                ShowSessions = true;
                ShowHourRange = true;
                ShowOpeningRange = true;
                ShowMss = true;
                ShowZones = true;
                ShowTrades = true;
                ShowLabels = true;
                ShowPrices = false;
                ShowStatus = true;
                LineWidth = 1;
                LineOpacity = 60;
                ZoneOpacity = 12;
                RangeOpacity = 3;
                BoxOpacity = 50;
                SessionColour = Brushes.SteelBlue;
                PremiumColour = Brushes.IndianRed;
                DiscountColour = Brushes.SeaGreen;
                EquilibriumColour = Brushes.Gray;
                RangeColour = Brushes.DodgerBlue;
                MssColour = Brushes.Aqua;
                FvgColour = Brushes.Gold;
                BreakerColour = Brushes.Silver;
                UnicornColour = Brushes.Violet;
                EntryColour = Brushes.Gold;
                StopColour = Brushes.Red;
                TargetColour = Brushes.LimeGreen;
                LabelBoxColour = Brushes.DimGray;
                LabelTextSize = 7;
                StatusTextSize = 8;
            }
            else if (State == State.DataLoaded)
            {
                nyTz = FindNewYork();
                labelFont = new SimpleFont("Arial", LabelTextSize);
                statusFont = new SimpleFont("Arial", StatusTextSize);
            }
            else if (State == State.Historical)
            {
                // labels in the chart's own text colour (readable on dark and light charts)
                if (ChartControl != null)
                    textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.Realtime)
            {
                // an order that was working on historical data gets a new object in real time
                if (trade != null)
                    foreach (Leg leg in trade.Legs)
                        if (leg.Order != null)
                            leg.Order = GetRealtimeOrder(leg.Order);
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;
            string problem = BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != BarMin ? "it needs a 5-minute chart"
                           : nyTz == null ? "New York time zone not found on this PC" : null;
            if (problem != null)
            {
                if (CurrentBar == 0)
                {
                    problem = "MgcIctOrbStrategy will not trade here: " + problem + ".";
                    Draw.TextFixed(this, "mgc_status", problem, TextPosition.TopLeft, Brushes.Red, statusFont, Brushes.Transparent,
                                   Brushes.Transparent, 0);
                    Print(problem);
                }
                return;
            }

            DateTime start = ToNy(Time[0]).AddMinutes(-BarMin);     // bar START, New York
            UpdateHourRange(start);
            UpdateAsiaRange(start);
            if (CurrentBar < 2 * SwingStrength + 3)
                return;
            UpdateSwings();

            int elapsed, length;
            bool inSession = UpdateSession(start, out elapsed, out length);
            int shift = UpdateStructure();
            bool lastBar = inSession && elapsed + BarMin >= length;

            if (inSession)
            {
                UpdateOpeningRange(elapsed);
                if (ses.Asia)
                    UpdateSetup(shift);
            }

            if (!inSession || lastBar)
                CloseSession();
            else if (trade != null)
                ManageOrder(elapsed + BarMin);
            else if (!ses.Done && ses.OrDone)
                TryEntry(elapsed + BarMin);

            if (ShowDrawings)
                DrawAll(inSession, lastBar);

            if (!inSession)
                ses = null;
            if (trade != null && trade.State == TradeState.Closed)
                trade = null;
        }

        #region 1-hour range (bias)

        /// <summary>Build 1-hour candles from the 5-minute candles and keep the latest swing high / low range.</summary>
        private void UpdateHourRange(DateTime start)
        {
            DateTime key = start.Date.AddHours(start.Hour);
            if (key != hourKey)
            {
                FinishHour();                // only if the last candle of the hour was missing
                hourKey = key;
                hour = new HourBar();
                hour.High = double.MinValue;
                hour.Low = double.MaxValue;
            }
            if (High[0] > hour.High) { hour.High = High[0]; hour.HighBar = CurrentBar; }
            if (Low[0] < hour.Low) { hour.Low = Low[0]; hour.LowBar = CurrentBar; }

            // price beyond the swing: the range stretches until a new swing is confirmed
            if (haveHigh && High[0] > rangeHigh) { rangeHigh = High[0]; rangeHighBar = CurrentBar; }
            if (haveLow && Low[0] < rangeLow) { rangeLow = Low[0]; rangeLowBar = CurrentBar; }

            if (start.Minute + BarMin >= 60)
                FinishHour();
        }

        private void FinishHour()
        {
            if (hour == null)
                return;
            hours.Add(hour);
            hour = null;
            hourKey = DateTime.MinValue;
            int n = HourSwingStrength, i = hours.Count - 1 - n;
            if (i - n >= 0)
            {
                bool isHigh = true, isLow = true;
                for (int q = 1; q <= n; q++)
                {
                    if (!(hours[i].High > hours[i - q].High && hours[i].High >= hours[i + q].High)) isHigh = false;
                    if (!(hours[i].Low < hours[i - q].Low && hours[i].Low <= hours[i + q].Low)) isLow = false;
                }
                // the N hours after a swing never pass it, so the swing itself is the range edge
                if (isHigh) { haveHigh = true; rangeHigh = hours[i].High; rangeHighBar = hours[i].HighBar; }
                if (isLow) { haveLow = true; rangeLow = hours[i].Low; rangeLowBar = hours[i].LowBar; }
            }
            if (hours.Count > 100)
                hours.RemoveRange(0, hours.Count - 100);
        }

        private bool HaveRange { get { return haveHigh && haveLow && rangeHigh > rangeLow; } }

        private double Equilibrium { get { return (rangeHigh + rangeLow) / 2; } }

        #endregion

        #region Session, opening range

        /// <summary>Find the session this bar belongs to; start a new one on its first bar.</summary>
        private bool UpdateSession(DateTime start, out int elapsed, out int length)
        {
            bool asia = InWindow(start, AsiaStart, AsiaEnd, out elapsed, out length) && TradeAsia;
            if (!asia && !(InWindow(start, NewYorkStart, NewYorkEnd, out elapsed, out length) && TradeNewYork))
                return false;

            string tag = "mgc_" + start.AddMinutes(-elapsed).ToString("yyyyMMdd") + (asia ? "A_" : "N_");
            if (ses == null || ses.Tag != tag)
            {
                ses = new SessionInfo();
                ses.Asia = asia;
                ses.StartTime = start.AddMinutes(-elapsed);
                ses.Name = asia ? "Asia" : "New York";
                ses.Tag = tag;
                ses.StartBar = CurrentBar;
                ses.RangeMinutes = asia ? AsiaRangeMinutes : NewYorkRangeMinutes;
                ses.OrderEnd = asia ? AsiaRangeMinutes + AsiaOrderMinutes : (Hm(NewYorkOrderEnd) - Hm(NewYorkStart) + 1440) % 1440;
                ses.MaxRange = asia ? AsiaMaxRangePoints : NewYorkMaxRangePoints;
                ses.StopPoints = asia ? AsiaOrbStopPoints : 0;
                ses.Target1 = asia ? AsiaOrbTarget1 : NewYorkTarget1;
                ses.Target2 = asia ? AsiaOrbTarget2 : NewYorkTarget2;
                ses.Lots = asia ? AsiaLotsPerTarget : NewYorkLotsPerTarget;
                ses.BreakEven = asia ? AsiaBreakEven : NewYorkBreakEven;
                if (elapsed > 0)
                {
                    // data starts in the middle of the session: there is no true opening range
                    ses.Done = true;
                    ses.DoneText = "session start missing in the data";
                }
                // by the New York day the session starts on: Sunday 20:00, Monday 08:30 and Monday 20:00
                DayOfWeek day = ses.StartTime.DayOfWeek;
                bool dayOff = (!TradeSunday && day == DayOfWeek.Sunday) || (!TradeMonday && day == DayOfWeek.Monday);
                if (dayOff)
                {
                    ses.Done = true;
                    ses.DoneText = "no trades on " + day;
                }
                Note(ses.Name + " session started" + (dayOff ? ", no trades on " + day : ""));
            }
            return true;
        }

        private static bool InWindow(DateTime start, int from, int to, out int elapsed, out int length)
        {
            const int day = 24 * 60;
            length = (Hm(to) - Hm(from) + 2 * day) % day;
            elapsed = (start.Hour * 60 + start.Minute - Hm(from) + 2 * day) % day;
            return elapsed < length;
        }

        private void UpdateOpeningRange(int elapsed)
        {
            if (elapsed >= ses.RangeMinutes)
                return;
            ses.OrHigh = Math.Max(ses.OrHigh, High[0]);
            ses.OrLow = Math.Min(ses.OrLow, Low[0]);
            ses.OrDone = elapsed + BarMin >= ses.RangeMinutes;
        }

        private void UpdateAsiaRange(DateTime start)
        {
            int elapsed, length;
            if (!InWindow(start, AsiaStart, AsiaEnd, out elapsed, out length))
                return;
            DateTime first = start.AddMinutes(-elapsed);
            if (first != asiaStart)
            {
                asiaStart = first;
                asiaHigh = High[0];
                asiaLow = Low[0];
            }
            asiaHigh = Math.Max(asiaHigh, High[0]);
            asiaLow = Math.Min(asiaLow, Low[0]);
        }

        /// <summary>Why this session takes no breakout trade because of a range, or null.</summary>
        private string RangeProblem(SessionInfo x)
        {
            if (x.MaxRange > 0 && x.OrHigh - x.OrLow > x.MaxRange + 1e-9)
                return "range " + Px(x.OrHigh - x.OrLow) + " points is over " + Px(x.MaxRange);
            // only the Asia session of the night before counts, not an older one
            if (!x.Asia && NewYorkMaxAsiaRange > 0 && x.StartTime - asiaStart < TimeSpan.FromHours(24)
                && asiaHigh - asiaLow > NewYorkMaxAsiaRange + 1e-9)
                return "Asia range " + Px(asiaHigh - asiaLow) + " points is over " + Px(NewYorkMaxAsiaRange);
            return null;
        }

        /// <summary>Session over: cancel an unfilled order and close an open position.</summary>
        private void CloseSession()
        {
            if (trade == null)
                return;
            if (trade.State == TradeState.Working)
                CancelEntry("session over");
            else if (trade.State == TradeState.Open && FlattenAtSessionEnd)
            {
                CancelEntry("session over");     // rest of a partly filled entry
                foreach (Leg leg in trade.Legs)
                {
                    if (leg.ExitKind != 0)
                        continue;
                    if (Position.MarketPosition == MarketPosition.Long) ExitLong(FlatSignal, leg.Signal);
                    else if (Position.MarketPosition == MarketPosition.Short) ExitShort(FlatSignal, leg.Signal);
                }
                Note("session over, closing the position");
            }
        }

        #endregion

        #region Structure, MSS and entry zones

        private void UpdateSwings()
        {
            int n = SwingStrength;
            bool isHigh = true, isLow = true;
            for (int q = 1; q <= n; q++)
            {
                if (!(High[n] > High[n + q] && High[n] >= High[n - q])) isHigh = false;
                if (!(Low[n] < Low[n + q] && Low[n] <= Low[n - q])) isLow = false;
            }
            if (isHigh) AddSwing(highs, High[n]);
            if (isLow) AddSwing(lows, Low[n]);
        }

        private void AddSwing(List<SwingPoint> list, double price)
        {
            SwingPoint s = new SwingPoint();
            s.Bar = CurrentBar - SwingStrength;
            s.Price = price;
            list.Add(s);
            if (list.Count > 200)
                list.RemoveRange(0, 100);
        }

        /// <returns>+1 / -1 when this candle's close shifts the structure up / down (MSS), otherwise 0.</returns>
        private int UpdateStructure()
        {
            int shift = 0;
            if (structure >= 0 && lows.Count > 0 && Close[0] < lows[lows.Count - 1].Price) shift = -1;
            else if (structure <= 0 && highs.Count > 0 && Close[0] > highs[highs.Count - 1].Price) shift = 1;
            if (shift != 0)
                structure = shift;
            return shift;
        }

        /// <summary>Asia: the first MSS sets the direction and it may change once. Only the first zone is kept.</summary>
        private void UpdateSetup(int shift)
        {
            if (ses.Done)
                return;
            Setup s = ses.Setup;
            if (shift != 0 && ses.SetupCount < 2)
            {
                if (s != null)
                    EndSetup(s);
                ses.Setup = s = NewSetup(shift);
                Note(string.Format("Asia: {0} {1}, close {2} through {3}", ses.SetupCount == 1 ? "MSS" : "MSS changed to",
                                   shift > 0 ? "up" : "down", Px(Close[0]), Px(s.Level)));
                if (UseBreaker || UseUnicorn)
                    AddBreaker(s);
                for (int b = Math.Max(Math.Max(s.ExtBar + 1, ses.StartBar), 2); b <= CurrentBar; b++)
                    AddFvg(s, b);
                KeepFirstZone(s);
                return;
            }
            if (s == null)
                return;
            if (s.Zones.Count == 0)
            {
                AddFvg(s, CurrentBar);
                KeepFirstZone(s);
            }
            else if (s.Zones[0].EndBar < 0 && Touches(s.Dir, CurrentBar, s.Zones[0].Entry))
                s.Zones[0].EndBar = CurrentBar;
        }

        /// <summary>First zone to form that price has not been back to. Same candle: unicorn, then nearest to price.</summary>
        private void KeepFirstZone(Setup s)
        {
            Zone first = s.Zones.Where(z => z.EndBar < 0)
                                .OrderBy(z => z.FormedBar)
                                .ThenBy(z => z.Kind == ZoneKind.Unicorn ? 0 : 1)
                                .ThenBy(z => -s.Dir * z.Entry)
                                .FirstOrDefault();
            s.Zones.Clear();
            if (first == null)
                return;
            s.Zones.Add(first);
            Note("Asia: first zone is a " + KindName(first.Kind) + " " + Px(first.Bottom) + "-" + Px(first.Top) + ", entry " + Px(first.Entry));
        }

        private Setup NewSetup(int dir)
        {
            SwingPoint broken = dir < 0 ? lows[lows.Count - 1] : highs[highs.Count - 1];
            Setup s = new Setup();
            s.Dir = dir;
            s.MssBar = CurrentBar;
            s.SwingBar = broken.Bar;
            s.Level = broken.Price;
            s.ExtBar = broken.Bar;
            s.Ext = dir < 0 ? Bars.GetHigh(broken.Bar) : Bars.GetLow(broken.Bar);
            for (int b = broken.Bar + 1; b <= CurrentBar; b++)
            {
                double p = dir < 0 ? Bars.GetHigh(b) : Bars.GetLow(b);
                if (dir < 0 ? p >= s.Ext : p <= s.Ext) { s.Ext = p; s.ExtBar = b; }
            }
            s.Tag = ses.Tag + "m" + (++ses.SetupCount) + "_";
            return s;
        }

        /// <summary>Breaker: the run of down-close candles at the broken swing low (sell) or up-close candles at the
        /// broken swing high (buy), measured body to body. Price must first have run past the swing before it.</summary>
        private void AddBreaker(Setup s)
        {
            if (BreakerNeedsSweep)
            {
                List<SwingPoint> list = s.Dir < 0 ? highs : lows;
                SwingPoint old = null;
                for (int i = list.Count - 1; i >= 0 && old == null; i--)
                    if (list[i].Bar < s.SwingBar)
                        old = list[i];
                if (old == null || (s.Dir < 0 ? s.Ext <= old.Price : s.Ext >= old.Price))
                    return;
            }
            int last = s.SwingBar;
            while (last >= 0 && s.SwingBar - last <= 2 && !IsBreakerCandle(last, s.Dir))
                last--;
            if (last < 0 || s.SwingBar - last > 2)
                return;
            int first = last;
            while (first > 0 && last - first + 1 < MaxBreakerCandles && IsBreakerCandle(first - 1, s.Dir))
                first--;

            Zone z = new Zone();
            z.Kind = ZoneKind.Breaker;
            z.Top = double.MinValue;
            z.Bottom = double.MaxValue;
            z.StopRef = s.Dir > 0 ? double.MaxValue : double.MinValue;
            for (int b = first; b <= last; b++)
            {
                z.StopRef = s.Dir > 0 ? Math.Min(z.StopRef, Bars.GetLow(b)) : Math.Max(z.StopRef, Bars.GetHigh(b));
                z.Top = Math.Max(z.Top, Math.Max(Bars.GetOpen(b), Bars.GetClose(b)));
                z.Bottom = Math.Min(z.Bottom, Math.Min(Bars.GetOpen(b), Bars.GetClose(b)));
            }
            z.Entry = s.Dir > 0 ? z.Top : z.Bottom;
            z.StartBar = first;
            z.FormedBar = CurrentBar;
            if (s.Dir > 0 ? Close[0] <= z.Entry : Close[0] >= z.Entry)
                return;                     // not closed through yet
            s.Breaker = z;
            if (UseBreaker)
                AddZone(s, z);
        }

        private bool IsBreakerCandle(int bar, int dir)
        {
            return dir > 0 ? Bars.GetClose(bar) > Bars.GetOpen(bar) : Bars.GetClose(bar) < Bars.GetOpen(bar);
        }

        /// <summary>FVG whose third candle is this bar, and the unicorn if it overlaps the breaker.</summary>
        private void AddFvg(Setup s, int bar)
        {
            double top = s.Dir > 0 ? Bars.GetLow(bar) : Bars.GetLow(bar - 2);
            double bottom = s.Dir > 0 ? Bars.GetHigh(bar - 2) : Bars.GetHigh(bar);
            if (top - bottom < MinFvgTicks * TickSize - 1e-9)
                return;
            if (UseFvg)
                AddZone(s, GapZone(ZoneKind.Fvg, top, bottom, bar, s.Dir > 0 ? Bars.GetLow(bar - 2) : Bars.GetHigh(bar - 2)));
            if (UseUnicorn && s.Breaker != null)
            {
                double hi = Math.Min(top, s.Breaker.Top), lo = Math.Max(bottom, s.Breaker.Bottom);
                if (hi - lo >= TickSize - 1e-9)
                    AddZone(s, GapZone(ZoneKind.Unicorn, hi, lo, bar, s.Breaker.StopRef));
            }
        }

        private Zone GapZone(ZoneKind kind, double top, double bottom, int bar, double stopRef)
        {
            Zone z = new Zone();
            z.Kind = kind;
            z.Top = top;
            z.Bottom = bottom;
            z.Entry = Instrument.MasterInstrument.RoundToTickSize((top + bottom) / 2);
            z.StopRef = stopRef;
            z.StartBar = bar - 1;
            z.FormedBar = bar;
            return z;
        }

        private void AddZone(Setup s, Zone z)
        {
            for (int b = z.FormedBar + 1; b <= CurrentBar && z.EndBar < 0; b++)
                if (Touches(s.Dir, b, z.Entry))
                    z.EndBar = b;
            z.Tag = s.Tag + "z" + s.Zones.Count;
            s.Zones.Add(z);
        }

        private bool Touches(int dir, int bar, double price)
        {
            return dir > 0 ? Bars.GetLow(bar) <= price : Bars.GetHigh(bar) >= price;
        }

        /// <summary>The MSS changed direction.</summary>
        private void EndSetup(Setup s)
        {
            ses.Setup = null;
            RemoveSetupDrawings(s);
        }

        #endregion

        #region Orders

        /// <summary>The breakout order first. Asia: if it gave no trade, the limit order on the first MSS zone.</summary>
        private void TryEntry(int minute)
        {
            if (Position.MarketPosition != MarketPosition.Flat)
                return;
            if (!ses.OrbOver)
            {
                if (ses.OrbDir == 0)
                    StartBreakout();
                if (!ses.OrbOver && minute >= ses.OrderEnd)
                {
                    ses.OrbOver = true;
                    Note(ses.Name + ": no close outside the range in time, no breakout trade");
                }
                if (!ses.OrbOver)
                {
                    if (ses.OrbDir > 0 ? Close[0] > ses.OrHigh : Close[0] < ses.OrLow)
                    {
                        ses.OrbOver = true;         // one order a session
                        PlaceBreakout(ses.OrbDir);
                    }
                    return;
                }
            }
            if (ses.Asia)
                TryMssEntry();
        }

        /// <summary>The opening range is complete: the 1-hour bias sets the side of the breakout.</summary>
        private void StartBreakout()
        {
            string problem = RangeProblem(ses);
            if (problem == null && (!HaveRange || Close[0] == Equilibrium))
                problem = "no 1-hour bias yet";
            if (problem != null)
            {
                ses.OrbOver = true;
                Note(ses.Name + ": " + problem + ", no breakout trade");
                return;
            }
            ses.OrbDir = Close[0] > Equilibrium ? -1 : 1;
            Note(string.Format("{0}: range {1}-{2}, waiting for a close {3} to {4} (1H 50% {5})", ses.Name, Px(ses.OrLow), Px(ses.OrHigh),
                               ses.OrbDir > 0 ? "above" : "below", SideName(ses.OrbDir), Px(Equilibrium)));
        }

        /// <summary>The Asia MSS entry must be in premium (sell) / discount (buy), unless that is switched off.</summary>
        private bool MssBiasOk(int dir, double entry)
        {
            return !AsiaMssNeedsBias || (HaveRange && RightHalf(dir, entry));
        }

        private void TryMssEntry()
        {
            Setup s = ses.Setup;
            Zone z = s != null && s.Zones.Count > 0 ? s.Zones[0] : null;
            if (z == null || z.EndBar >= 0 || (s.Dir > 0 ? z.Entry >= Close[0] : z.Entry <= Close[0]))
                return;
            if (!MssBiasOk(s.Dir, z.Entry))
                return;
            double swing = SwingDistance(s.Dir, z.Entry);
            if (AsiaSkipNearSwing && swing < AsiaMssTarget - 1e-9)
            {
                z.EndBar = CurrentBar;
                Note("Asia: nearest swing is only " + Px(swing) + " points from the entry, no trade on this zone");
                return;
            }
            // the nearest swing if it is far enough away, otherwise the fixed target
            double reward = swing < AsiaMssTarget || swing == double.MaxValue ? AsiaMssTarget : swing;
            double risk = Math.Max((z.Entry - z.StopRef) * s.Dir + StopBufferTicks * TickSize, MinStopPoints);
            PlaceLimit(s, z, Math.Min(risk, AsiaMssMaxStop), reward, AsiaMssContracts);
        }

        /// <summary>Points from the entry to the nearest swing high above (buy) / low below (sell) that price has
        /// not taken yet. MaxValue if there is none.</summary>
        private double SwingDistance(int dir, double entry)
        {
            List<SwingPoint> list = dir > 0 ? highs : lows;
            double beyond = dir > 0 ? double.MinValue : double.MaxValue;     // extreme since the swing being checked
            int bar = CurrentBar;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                for (; bar > list[i].Bar; bar--)
                    beyond = dir > 0 ? Math.Max(beyond, Bars.GetHigh(bar)) : Math.Min(beyond, Bars.GetLow(bar));
                double p = list[i].Price;
                if (dir > 0 ? p > entry && p >= beyond : p < entry && p <= beyond)
                    return (p - entry) * dir;        // swings not taken get further away going back, so this is the nearest
            }
            return double.MaxValue;
        }

        /// <summary>A candle closed outside the range: limit order at the range high (buy) / low (sell) for the pullback, two lots.</summary>
        private void PlaceBreakout(int dir)
        {
            Trade t = NewTrade(dir);
            t.Orb = true;
            t.Entry = Instrument.MasterInstrument.RoundToTickSize(dir > 0 ? ses.OrHigh : ses.OrLow);
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(ses.StopPoints > 0 ? t.Entry - dir * ses.StopPoints : (ses.OrHigh + ses.OrLow) / 2);
            AddLeg(t, ses.Lots, t.Entry + dir * ses.Target1);
            AddLeg(t, ses.Lots, t.Entry + dir * ses.Target2);
            Note(string.Format("{0}: breakout {1} limit {2} x{3}, stop {4}, targets {5} / {6}, 1H 50% {7}", ses.Name, SideName(dir), Px(t.Entry),
                               2 * ses.Lots, Px(t.Stop), Px(t.Legs[0].Target), Px(t.Legs[1].Target), Px(Equilibrium)));
            foreach (Leg leg in t.Legs)
            {
                if (t.Rejected)
                {
                    // the first lot was refused: do not send the second
                    leg.Ended = true;
                    DropIfUnfilled(t);
                    continue;
                }
                // distances from the real fill price; the middle of the range is a fixed price
                if (ses.StopPoints > 0) SetStopLoss(leg.Signal, CalculationMode.Ticks, Ticks(ses.StopPoints), false);
                else SetStopLoss(leg.Signal, CalculationMode.Price, t.Stop, false);
                SetProfitTarget(leg.Signal, CalculationMode.Ticks, Ticks((leg.Target - t.Entry) * dir));
                if (dir > 0) EnterLongLimit(0, true, leg.Quantity, t.Entry, leg.Signal);
                else EnterShortLimit(0, true, leg.Quantity, t.Entry, leg.Signal);
            }
        }

        private double Ticks(double points)
        {
            return Math.Round(points / TickSize);
        }

        /// <summary>Sell only in premium, buy only in discount of the 1-hour range.</summary>
        private bool RightHalf(int dir, double price)
        {
            return dir > 0 ? price < Equilibrium : price > Equilibrium;
        }

        private void PlaceLimit(Setup s, Zone z, double risk, double reward, int quantity)
        {
            Trade t = NewTrade(s.Dir);
            t.Setup = s;
            t.Zone = z;
            t.Entry = z.Entry;
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(z.Entry - s.Dir * risk);
            AddLeg(t, quantity, z.Entry + s.Dir * reward);
            Leg leg = t.Legs[0];
            Note(string.Format("{0}: {1} limit {2} x{3} ({4}), stop {5}, target {6}, 1H range {7}", ses.Name, SideName(t.Dir), Px(t.Entry),
                               quantity, KindName(z.Kind), Px(t.Stop), Px(leg.Target),
                               HaveRange ? Px(rangeLow) + "-" + Px(rangeHigh) + ", 50% " + Px(Equilibrium) : "not known yet"));
            SetStopLoss(leg.Signal, CalculationMode.Price, t.Stop, false);
            SetProfitTarget(leg.Signal, CalculationMode.Price, leg.Target);
            if (t.Dir > 0) EnterLongLimit(0, true, quantity, t.Entry, leg.Signal);
            else EnterShortLimit(0, true, quantity, t.Entry, leg.Signal);
        }

        /// <summary>Set as the current trade before its orders go in: order events can arrive at once.</summary>
        private Trade NewTrade(int dir)
        {
            Trade t = new Trade();
            t.Dir = dir;
            t.Session = ses;
            t.OrderBar = CurrentBar;
            t.State = TradeState.Working;
            t.Tag = ses.Tag + "t" + (++tradeCount) + "_";
            trade = t;
            return t;
        }

        private void AddLeg(Trade t, int quantity, double target)
        {
            Leg leg = new Leg();
            leg.Signal = (t.Dir > 0 ? LongSignal : ShortSignal) + " " + (t.Legs.Count + 1);
            leg.Quantity = quantity;
            leg.Target = Instrument.MasterInstrument.RoundToTickSize(target);
            t.Legs.Add(leg);
        }

        private void ManageOrder(int minute)
        {
            if (trade.State != TradeState.Working)
                return;
            if (trade.Orb && minute >= trade.Session.OrderEnd)
                CancelEntry("breakout not filled in time");
            else if (!trade.Orb && ses.Setup != trade.Setup)
                CancelEntry("MSS changed direction");
        }

        private void CancelEntry(string why)
        {
            Trade t = trade;
            foreach (Leg leg in t.Legs)
            {
                if (leg.Order == null || leg.Ended || leg.CancelSent)
                    continue;
                leg.CancelSent = true;
                t.CancelReason = why;
                CancelOrder(leg.Order);
            }
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            Trade t = trade;
            if (t == null)
                return;
            Leg leg = t.Legs.FirstOrDefault(x => x.Signal == order.Name);
            if (leg == null)
            {
                // an exit: stop, target, or closing at the end of the session
                if (filled > 0)
                    foreach (Leg x in t.Legs)
                        if (x.ExitKind == 0 && (x.Signal == order.FromEntrySignal || string.IsNullOrEmpty(order.FromEntrySignal)))
                        {
                            x.ExitKind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : 3;
                            x.ExitPrice = averageFillPrice;
                            Note(string.Format("{0}: {1} x{2} out at {3} ({4})", t.Session.Name, SideName(t.Dir), x.Quantity, Px(averageFillPrice),
                                               x.ExitKind == 1 ? "target" : x.ExitKind == 2 ? "stop" : "flat"));
                        }
                return;
            }
            leg.Order = order;
            if (filled > 0)
            {
                leg.Filled = true;
                leg.FillPrice = averageFillPrice;
            }
            if (filled > 0 && t.State == TradeState.Working)
            {
                t.State = TradeState.Open;
                t.FillPending = true;
                t.Session.Done = true;
                t.Session.DoneText = "trade taken";
                if (t.Orb)
                {
                    // the breakout's targets, and a stop in points, are measured from the real fill
                    double slip = averageFillPrice - t.Entry;
                    t.Entry += slip;
                    if (t.Session.StopPoints > 0)
                        t.Stop += slip;
                    foreach (Leg x in t.Legs)
                        x.Target += slip;
                }
                Note(string.Format("{0}: {1} filled at {2}", t.Session.Name, SideName(t.Dir), Px(averageFillPrice)));
            }
            if (!Order.IsTerminalState(orderState) || leg.Ended)
                return;
            leg.Ended = true;
            leg.Order = null;
            if (filled == 0 && !leg.CancelSent)
            {
                // rejected, or cancelled by hand: no more orders this session
                t.Rejected = orderState == OrderState.Rejected;
                t.Session.Done = true;
                t.Session.DoneText = t.Rejected ? "order rejected" : "order cancelled by hand";
                Note(t.Session.Name + ": " + t.Session.DoneText + " " + nativeError);
                CancelEntry(t.Session.DoneText);
            }
            // one lot already out and the rest of the entry just cancelled: nothing left open
            if (t.State == TradeState.Open && t.Legs.All(x => x.Ended && (!x.Filled || x.ExitKind != 0)))
                t.State = TradeState.Closed;
            DropIfUnfilled(t);
        }

        /// <summary>Every entry order ended without a fill: forget the trade.</summary>
        private void DropIfUnfilled(Trade t)
        {
            if (t != trade || t.State != TradeState.Working || t.Legs.Any(x => !x.Ended))
                return;
            if (!t.Session.Done)
                Note(t.Session.Name + ": order cancelled (" + t.CancelReason + ")");
            RemoveTradeDrawings(t);
            trade = null;
        }

        /// <summary>Target 1 hit: move the other lot's stop to its entry price.</summary>
        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            Trade t = trade;
            if (t == null || !t.Orb || t.BreakEven || !t.Session.BreakEven || t.Legs[0].ExitKind != 1)
                return;
            Leg last = t.Legs[1];
            if (!last.Filled || last.ExitKind != 0)
                return;
            t.BreakEven = true;
            SetStopLoss(last.Signal, CalculationMode.Price, Instrument.MasterInstrument.RoundToTickSize(last.FillPrice), false);
            Note(t.Session.Name + ": target 1 hit, stop moved to breakeven " + Px(last.FillPrice));
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            // both lots of a breakout can fill one after the other: closed means flat with no entry order left
            if (marketPosition == MarketPosition.Flat && trade != null && trade.State == TradeState.Open && trade.Legs.All(x => x.Ended))
                trade.State = TradeState.Closed;        // drawn once more on the next bar, then dropped
        }

        #endregion

        #region Drawing

        private void DrawAll(bool inSession, bool lastBar)
        {
            if (inSession)
                DrawSession(lastBar);
            if (trade != null && ShowTrades)
                DrawTrade(trade);
            else if (trade != null && trade.FillPending)
                trade.FillPending = false;
            if (ShowStatus && (State == State.Realtime || CurrentBar >= Bars.Count - 2))
                DrawStatus(inSession);
        }

        private void DrawSession(bool lastBar)
        {
            string k = ses.Tag;
            int a = Ago(ses.StartBar);

            // 1-hour range: premium above 50%, discount below. From the order on it stays as it was
            // when the order was placed.
            if (HaveRange && !ses.Done && (trade == null || trade.OrderBar == CurrentBar))
            {
                ses.HasRange = true;
                ses.RangeHigh = rangeHigh; ses.RangeHighBar = rangeHighBar;
                ses.RangeLow = rangeLow; ses.RangeLowBar = rangeLowBar;
            }
            int left = Ago(ses.StartBar - 24);      // range labels sit left of the session, clear of the setup
            if (ses.HasRange && ShowHourRange)
            {
                double hi = ses.RangeHigh, lo = ses.RangeLow, eq = (hi + lo) / 2;
                Draw.Rectangle(this, k + "prem", false, a, hi, 0, eq, Brushes.Transparent, PremiumColour, RangeOpacity);
                Draw.Rectangle(this, k + "disc", false, a, eq, 0, lo, Brushes.Transparent, DiscountColour, RangeOpacity);
                Segment(k + "rh", Ago(ses.RangeHighBar), hi, 0, hi, PremiumColour, DashStyleHelper.Dash);
                Segment(k + "rl", Ago(ses.RangeLowBar), lo, 0, lo, DiscountColour, DashStyleHelper.Dash);
                Segment(k + "eq", left, eq, 0, eq, EquilibriumColour, DashStyleHelper.Dash);
                DrawLabel(k + "rhT", "1H high" + At(hi) + " (premium: sell)", left, hi, 1);
                DrawLabel(k + "rlT", "1H low" + At(lo) + " (discount: buy)", left, lo, -1);
                DrawLabel(k + "eqT", "50%" + At(eq), left, eq, 1);
            }

            // session start / end
            if (ShowSessions && CurrentBar == ses.StartBar)
            {
                Draw.VerticalLine(this, k + "s", 0, Faded(SessionColour), DashStyleHelper.Dash, LineWidth);
                DrawLabel(k + "sT", ses.Name + " start", 0, High[0], 4);
            }
            if (ShowSessions && lastBar)
            {
                Draw.VerticalLine(this, k + "e", 0, Faded(SessionColour), DashStyleHelper.Dash, LineWidth);
                DrawLabel(k + "eT", ses.Name + " end", 0, High[0], 4);
            }

            // Asia: the breakout filled, so the MSS is not used; otherwise the first zone runs to the session end
            if (ses.Setup != null)
            {
                if (trade != null && trade.Orb && trade.State != TradeState.Working)
                {
                    RemoveSetupDrawings(ses.Setup);
                    ses.Setup = null;
                }
                else
                    DrawZones(ses.Setup);
            }

            // after the fill nothing new is used, so nothing new is drawn
            if (ses.Done)
                return;

            // opening range: box while it forms, its high / low carried on while the breakout order can work
            if (ShowOpeningRange && ses.OrHigh > ses.OrLow)
            {
                if (CurrentBar < ses.StartBar + ses.RangeMinutes / BarMin)
                    Draw.Rectangle(this, k + "or", false, a, ses.OrHigh, 0, ses.OrLow, Brushes.Transparent, RangeColour, ZoneOpacity);
                if (CurrentBar < ses.StartBar + ses.OrderEnd / BarMin)
                {
                    int lead = Ago(ses.StartBar - 5);
                    Segment(k + "orh", lead, ses.OrHigh, 0, ses.OrHigh, RangeColour, DashStyleHelper.Solid);
                    Segment(k + "orl", lead, ses.OrLow, 0, ses.OrLow, RangeColour, DashStyleHelper.Solid);
                    DrawLabel(k + "orhT", "OR high" + At(ses.OrHigh), lead, ses.OrHigh, 1);
                    string problem = RangeProblem(ses);
                    DrawLabel(k + "orlT", "OR low" + At(ses.OrLow) + (problem != null ? " (" + problem + ": no breakout trade)" : ""),
                              lead, ses.OrLow, -1);
                }
            }

            // MSS and its entry zones
            Setup s = ses.Setup;
            if (s == null)
                return;
            if (ShowMss && s.MssBar == CurrentBar)
            {
                Segment(s.Tag + "mss", Ago(s.SwingBar), s.Level, 0, s.Level, MssColour, DashStyleHelper.Solid);
                DrawLabel(s.Tag + "mssT", "MSS" + At(s.Level), Ago(s.SwingBar), s.Level, s.Dir);
            }
        }

        /// <summary>Only the current MSS and its zone stay on the chart.</summary>
        private void RemoveSetupDrawings(Setup s)
        {
            if (!ShowDrawings)
                return;
            RemoveDrawObject(s.Tag + "mss");
            RemoveDrawObject(s.Tag + "mssT");
            foreach (Zone z in s.Zones)
                RemoveZoneDrawing(z);
        }

        private void RemoveZoneDrawing(Zone z)
        {
            RemoveDrawObject(z.Tag);
            RemoveDrawObject(z.Tag + "T");
        }

        private void DrawZones(Setup s)
        {
            if (!ShowZones)
                return;
            foreach (Zone z in s.Zones)
            {
                Brush c = z.Kind == ZoneKind.Fvg ? FvgColour : z.Kind == ZoneKind.Breaker ? BreakerColour : UnicornColour;
                Draw.Rectangle(this, z.Tag, false, Ago(z.StartBar), z.Top, 0, z.Bottom, Brushes.Transparent, c, ZoneOpacity);
                double y = s.Dir > 0 ? z.Bottom : z.Top;
                DrawLabel(z.Tag + "T", KindName(z.Kind), Ago(z.StartBar), y, -s.Dir);
            }
        }

        /// <summary>Entry, stop and target as solid 1-pixel lines from the order to now (or the exit), name on the line.</summary>
        private void DrawTrade(Trade t)
        {
            int a = Ago(t.OrderBar), mid = Ago((t.OrderBar + CurrentBar) / 2);
            string en = (t.Dir > 0 ? "Buy" : "Sell") + At(t.Entry) + " (" + (t.Orb ? "OR breakout" : KindName(t.Zone.Kind)) + ")";
            string sl = "SL" + At(t.Stop);
            if (t.BreakEven && t.BreakEvenBar < 0)
                t.BreakEvenBar = CurrentBar;
            int slEnd = t.BreakEven ? t.BreakEvenBar : CurrentBar;      // the first stop's line ends where it was moved
            if (t.Legs.Any(x => x.ExitKind == 2))
            {
                if (t.BreakEven) en += "  SL at breakeven hit";
                else sl += "  hit";
            }
            else if (t.BreakEven) en += "  SL at breakeven";
            Leg flat = t.Legs.FirstOrDefault(x => x.ExitKind == 3);
            if (flat != null) en += "  closed" + At(flat.ExitPrice);
            Segment(t.Tag + "en", a, t.Entry, 0, t.Entry, EntryColour, DashStyleHelper.Solid);
            Segment(t.Tag + "sl", a, t.Stop, Ago(slEnd), t.Stop, StopColour, DashStyleHelper.Solid);
            LineText(t.Tag + "enT", en, mid, t.Entry, EntryColour);
            LineText(t.Tag + "slT", sl, Ago((t.OrderBar + slEnd) / 2), t.Stop, StopColour);
            for (int i = 0; i < t.Legs.Count; i++)
            {
                Leg leg = t.Legs[i];
                if (leg.ExitKind != 0 && leg.ExitBar < 0)
                    leg.ExitBar = CurrentBar;
                int end = leg.ExitBar < 0 ? CurrentBar : leg.ExitBar;       // a target's line stops where that lot got out
                string tp = "TP" + (t.Legs.Count > 1 ? " " + (i + 1) : "") + At(leg.Target) + (leg.ExitKind == 1 ? "  hit" : "");
                Segment(t.Tag + "tp" + i, a, leg.Target, Ago(end), leg.Target, TargetColour, DashStyleHelper.Solid);
                LineText(t.Tag + "tpT" + i, tp, Ago((t.OrderBar + end) / 2), leg.Target, TargetColour);
            }
            if (t.FillPending)
            {
                t.FillPending = false;
                if (t.Dir > 0) Draw.ArrowUp(this, t.Tag + "fill", false, 0, Low[0] - 3 * TickSize, Brushes.LimeGreen);
                else Draw.ArrowDown(this, t.Tag + "fill", false, 0, High[0] + 3 * TickSize, Brushes.Red);
            }
        }

        private void RemoveTradeDrawings(Trade t)
        {
            if (!ShowDrawings)
                return;
            foreach (string p in new[] { "en", "sl", "enT", "slT", "tp0", "tpT0", "tp1", "tpT1" })
                RemoveDrawObject(t.Tag + p);
        }

        private void DrawStatus(bool inSession)
        {
            string bias = "waiting for a 1H swing high and low";
            if (HaveRange)
            {
                double pct = 100 * (Close[0] - rangeLow) / (rangeHigh - rangeLow);
                bias = (pct > 50 ? "SELL (premium, " : pct < 50 ? "BUY (discount, " : "none (") + pct.ToString("0") + "% of "
                     + Px(rangeLow) + "-" + Px(rangeHigh) + ")";
            }
            string text = "MGC ICT opening range\nBias: " + bias + "\n"
                        + (inSession ? ses.Name + ": " + StepText() : "Outside the sessions"
                           + (trade != null ? ", " + StepText() : "")) + "\nLast: " + lastNote;
            Draw.TextFixed(this, "mgc_status", text, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        private string StepText()
        {
            if (trade != null && trade.State == TradeState.Working)
                return (trade.Orb ? "breakout " : "") + SideName(trade.Dir) + " order working at " + Px(trade.Entry);
            if (trade != null && trade.State == TradeState.Open)
                return "in a " + SideName(trade.Dir) + " trade";
            if (ses == null)
                return "trade closed";
            if (ses.Done)
                return "done (" + ses.DoneText + ")";
            if (!ses.OrDone)
                return "building the opening range";
            if (!ses.OrbOver)
                return "waiting for a close " + (ses.OrbDir > 0 ? "above" : "below") + " the range";
            if (!ses.Asia)
                return "no breakout trade this session";
            if (ses.Setup == null)
                return "breakout over, waiting for the MSS";
            string mss = "MSS " + (ses.Setup.Dir > 0 ? "up" : "down") + (ses.SetupCount == 2 ? " (changed)" : "");
            if (ses.Setup.Zones.Count == 0)
                return mss + ", waiting for the first FVG";
            Zone first = ses.Setup.Zones[0];
            return mss + ", first zone " + (first.EndBar >= 0 ? "already used" : "at " + Px(first.Entry)
                   + (MssBiasOk(ses.Setup.Dir, first.Entry) ? "" : ", no order: against the 1H bias"));
        }

        private void Segment(string tag, int startAgo, double startY, int endAgo, double endY, Brush colour, DashStyleHelper dash)
        {
            Draw.Line(this, tag, false, startAgo, startY, endAgo, endY, Faded(colour), dash, LineWidth);
        }

        /// <summary>The colour at the "Line opacity" setting.</summary>
        private Brush Faded(Brush colour)
        {
            Brush f;
            if (!faded.TryGetValue(colour, out f))
            {
                f = colour.Clone();
                f.Opacity = LineOpacity / 100.0;
                f.Freeze();                 // NinjaTrader draws on another thread
                faded[colour] = f;
            }
            return f;
        }

        /// <summary>A label in a plain box, the same colour for every label, in a row above (+) or below (-) the price.</summary>
        private void DrawLabel(string tag, string text, int barsAgo, double y, int row)
        {
            if (!ShowLabels)
                return;
            int off = Math.Sign(row) * (LabelTextSize + 3 + (Math.Abs(row) - 1) * (LabelTextSize + 7));
            Draw.Text(this, tag, false, text, barsAgo, y, off, textBrush ?? Brushes.White, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, LabelBoxColour, BoxOpacity);
        }

        /// <summary>Text written on a line, in the line's colour, no box.</summary>
        private void LineText(string tag, string text, int barsAgo, double y, Brush colour)
        {
            if (!ShowLabels)
                return;
            Draw.Text(this, tag, false, text, barsAgo, y, (int)Math.Ceiling(LabelTextSize * 0.75) + 1, colour, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        #endregion

        #region Helpers

        private int Ago(int bar)
        {
            return Math.Max(0, Math.Min(CurrentBar - bar, CurrentBar));
        }

        private static TimeZoneInfo FindNewYork()
        {
            foreach (string id in new[] { "Eastern Standard Time", "America/New_York" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (Exception) { }       // try the next name
            }
            return null;                    // never guess: wrong hours would mean wrong trades
        }

        private DateTime ToNy(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int Hm(int hhmm)
        {
            return (hhmm / 100) * 60 + hhmm % 100;
        }

        private static string Px(double p)
        {
            return p.ToString("0.0#");
        }

        /// <summary>The price part of a chart label, if prices are switched on.</summary>
        private string At(double p)
        {
            return ShowPrices ? " " + Px(p) : "";
        }

        private static string SideName(int dir)
        {
            return dir > 0 ? "buy" : "sell";
        }

        private static string KindName(ZoneKind kind)
        {
            return kind == ZoneKind.Fvg ? "FVG" : kind == ZoneKind.Breaker ? "Breaker" : "Unicorn";
        }

        private void Note(string text)
        {
            lastNote = text;
            if (PrintEvents)
                Print(ToNy(Time[0]).ToString("yyyy-MM-dd HH:mm") + " NY  " + text);
        }

        #endregion

        #region Properties

        // ---------- Sessions ----------
        [NinjaScriptProperty]
        [Display(Name = "Trade Asia", Order = 1, GroupName = "1. Sessions (New York time)")]
        public bool TradeAsia { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "Asia start", Description = "HHMM New York.", Order = 2, GroupName = "1. Sessions (New York time)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "Asia end", Description = "HHMM New York. 2400 = midnight.", Order = 3, GroupName = "1. Sessions (New York time)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York", Order = 4, GroupName = "1. Sessions (New York time)")]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York start", Description = "HHMM New York. The opening range starts here.", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int NewYorkStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York end", Description = "Open trades are closed here.", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int NewYorkEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close the trade at session end", Description = "Off: the trade runs on to its stop or target.", Order = 7, GroupName = "1. Sessions (New York time)")]
        public bool FlattenAtSessionEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade on Sunday evening", Description = "Off: no trade in the Asia session that starts on Sunday, New York time.", Order = 8, GroupName = "1. Sessions (New York time)")]
        public bool TradeSunday { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade on Monday", Description = "Off: no trade in a session that starts on a Monday, New York time.", Order = 9, GroupName = "1. Sessions (New York time)")]
        public bool TradeMonday { get; set; }

        // ---------- Asia ----------
        [NinjaScriptProperty]
        [Range(5, 180)]
        [Display(Name = "Opening range (minutes)", Description = "In steps of 5. 30 = 20:00-20:30.", Order = 1, GroupName = "2. Asia")]
        public int AsiaRangeMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(5, 180)]
        [Display(Name = "Breakout order works for (minutes)", Description = "After the opening range. 30 = 20:30-21:00.", Order = 2, GroupName = "2. Asia")]
        public int AsiaOrderMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Max opening range (points)", Description = "Bigger range: no breakout trade, MSS entry only.", Order = 3, GroupName = "2. Asia")]
        public double AsiaMaxRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Breakout: lots per target", Description = "Two targets, so 1 means 2 lots.", Order = 4, GroupName = "2. Asia")]
        public int AsiaLotsPerTarget { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Breakout: stop (points)", Order = 5, GroupName = "2. Asia")]
        public double AsiaOrbStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Breakout: target 1 (points)", Order = 6, GroupName = "2. Asia")]
        public double AsiaOrbTarget1 { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Breakout: target 2 (points)", Order = 7, GroupName = "2. Asia")]
        public double AsiaOrbTarget2 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breakout: stop to breakeven after target 1", Order = 8, GroupName = "2. Asia")]
        public bool AsiaBreakEven { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "MSS entry: contracts", Order = 9, GroupName = "2. Asia")]
        public int AsiaMssContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "MSS entry: max stop (points)", Description = "20 points = 200 USD for one MGC contract.", Order = 10, GroupName = "2. Asia")]
        public double AsiaMssMaxStop { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "MSS entry: target (points)", Description = "The nearest swing is used instead when it is at least this far away.", Order = 11, GroupName = "2. Asia")]
        public double AsiaMssTarget { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "MSS entry: stop buffer (ticks)", Order = 12, GroupName = "2. Asia")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "MSS entry: min stop (points)", Order = 13, GroupName = "2. Asia")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MSS entry: no trade if the nearest swing is closer", Description = "On: skip the trade. Off: use the fixed target.", Order = 14, GroupName = "2. Asia")]
        public bool AsiaSkipNearSwing { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MSS entry: also need the 1H bias", Description = "On: sell only in premium, buy only in discount. Off: the MSS alone sets the direction.", Order = 15, GroupName = "2. Asia")]
        public bool AsiaMssNeedsBias { get; set; }

        // ---------- New York ----------
        [NinjaScriptProperty]
        [Range(5, 180)]
        [Display(Name = "Opening range (minutes)", Description = "From the New York start, in steps of 5. 30 = 08:30-09:00.", Order = 1, GroupName = "3. New York")]
        public int NewYorkRangeMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "Cancel the order at", Description = "HHMM New York.", Order = 2, GroupName = "3. New York")]
        public int NewYorkOrderEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Max opening range (points)", Description = "Bigger range: no New York trade. The stop is half the range, so 30 = about 15 points. 0 = no limit.", Order = 3, GroupName = "3. New York")]
        public double NewYorkMaxRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Lots per target", Description = "Two targets, so 1 means 2 lots.", Order = 4, GroupName = "3. New York")]
        public int NewYorkLotsPerTarget { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Target 1 (points)", Order = 5, GroupName = "3. New York")]
        public double NewYorkTarget1 { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Target 2 (points)", Order = 6, GroupName = "3. New York")]
        public double NewYorkTarget2 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop to breakeven after target 1", Order = 7, GroupName = "3. New York")]
        public bool NewYorkBreakEven { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "No trade if the Asia range is over (points)", Description = "High to low of the whole Asia session before it. 0 = off.", Order = 8, GroupName = "3. New York")]
        public double NewYorkMaxAsiaRange { get; set; }

        // ---------- Setup ----------
        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "1H swing strength (candles each side)", Order = 1, GroupName = "4. Structure")]
        public int HourSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "5-minute swing strength for the MSS", Order = 2, GroupName = "4. Structure")]
        public int SwingStrength { get; set; }

        // ---------- Entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Use FVG", Order = 1, GroupName = "5. Asia FVG / breaker")]
        public bool UseFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use breaker", Order = 2, GroupName = "5. Asia FVG / breaker")]
        public bool UseBreaker { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use unicorn (FVG + breaker)", Order = 3, GroupName = "5. Asia FVG / breaker")]
        public bool UseUnicorn { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 4, GroupName = "5. Asia FVG / breaker")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker needs a swept high / low", Description = "ICT breaker: the leg must first take the swing high (sell) / low (buy) before it.", Order = 5, GroupName = "5. Asia FVG / breaker")]
        public bool BreakerNeedsSweep { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max breaker candles", Order = 6, GroupName = "5. Asia FVG / breaker")]
        public int MaxBreakerCandles { get; set; }

        // ---------- Display ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "6. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings", Description = "Off hides everything below.", Order = 2, GroupName = "6. Display")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Show session lines", Order = 3, GroupName = "6. Display")]
        public bool ShowSessions { get; set; }

        [Display(Name = "Show 1H premium / discount", Order = 4, GroupName = "6. Display")]
        public bool ShowHourRange { get; set; }

        [Display(Name = "Show opening range", Order = 5, GroupName = "6. Display")]
        public bool ShowOpeningRange { get; set; }

        [Display(Name = "Show MSS", Order = 6, GroupName = "6. Display")]
        public bool ShowMss { get; set; }

        [Display(Name = "Show FVG / breaker / unicorn", Order = 7, GroupName = "6. Display")]
        public bool ShowZones { get; set; }

        [Display(Name = "Show entry, stop, target", Order = 8, GroupName = "6. Display")]
        public bool ShowTrades { get; set; }

        [Display(Name = "Show labels", Order = 9, GroupName = "6. Display")]
        public bool ShowLabels { get; set; }

        [Display(Name = "Show prices on labels", Order = 10, GroupName = "6. Display")]
        public bool ShowPrices { get; set; }

        [Display(Name = "Show status note", Order = 11, GroupName = "6. Display")]
        public bool ShowStatus { get; set; }

        [Range(1, 10)]
        [Display(Name = "Line width (pixels)", Order = 12, GroupName = "6. Display")]
        public int LineWidth { get; set; }

        [Range(5, 100)]
        [Display(Name = "Line opacity (%)", Order = 13, GroupName = "6. Display")]
        public int LineOpacity { get; set; }

        [Range(0, 100)]
        [Display(Name = "FVG / breaker / opening range opacity (%)", Order = 14, GroupName = "6. Display")]
        public int ZoneOpacity { get; set; }

        [Range(0, 100)]
        [Display(Name = "Premium / discount opacity (%)", Order = 15, GroupName = "6. Display")]
        public int RangeOpacity { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 16, GroupName = "6. Display")]
        public int BoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 17, GroupName = "6. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 18, GroupName = "6. Display")]
        public int StatusTextSize { get; set; }

        [XmlIgnore]
        [Display(Name = "Session lines", Order = 1, GroupName = "7. Colours")]
        public Brush SessionColour { get; set; }

        [Browsable(false)]
        public string SessionColourText
        {
            get { return Serialize.BrushToString(SessionColour); }
            set { SessionColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Premium / 1H high", Order = 2, GroupName = "7. Colours")]
        public Brush PremiumColour { get; set; }

        [Browsable(false)]
        public string PremiumColourText
        {
            get { return Serialize.BrushToString(PremiumColour); }
            set { PremiumColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Discount / 1H low", Order = 3, GroupName = "7. Colours")]
        public Brush DiscountColour { get; set; }

        [Browsable(false)]
        public string DiscountColourText
        {
            get { return Serialize.BrushToString(DiscountColour); }
            set { DiscountColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "50% line", Order = 4, GroupName = "7. Colours")]
        public Brush EquilibriumColour { get; set; }

        [Browsable(false)]
        public string EquilibriumColourText
        {
            get { return Serialize.BrushToString(EquilibriumColour); }
            set { EquilibriumColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Opening range", Order = 5, GroupName = "7. Colours")]
        public Brush RangeColour { get; set; }

        [Browsable(false)]
        public string RangeColourText
        {
            get { return Serialize.BrushToString(RangeColour); }
            set { RangeColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "MSS", Order = 6, GroupName = "7. Colours")]
        public Brush MssColour { get; set; }

        [Browsable(false)]
        public string MssColourText
        {
            get { return Serialize.BrushToString(MssColour); }
            set { MssColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "FVG", Order = 7, GroupName = "7. Colours")]
        public Brush FvgColour { get; set; }

        [Browsable(false)]
        public string FvgColourText
        {
            get { return Serialize.BrushToString(FvgColour); }
            set { FvgColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Breaker", Order = 8, GroupName = "7. Colours")]
        public Brush BreakerColour { get; set; }

        [Browsable(false)]
        public string BreakerColourText
        {
            get { return Serialize.BrushToString(BreakerColour); }
            set { BreakerColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Unicorn", Order = 9, GroupName = "7. Colours")]
        public Brush UnicornColour { get; set; }

        [Browsable(false)]
        public string UnicornColourText
        {
            get { return Serialize.BrushToString(UnicornColour); }
            set { UnicornColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Entry", Order = 10, GroupName = "7. Colours")]
        public Brush EntryColour { get; set; }

        [Browsable(false)]
        public string EntryColourText
        {
            get { return Serialize.BrushToString(EntryColour); }
            set { EntryColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Stop", Order = 11, GroupName = "7. Colours")]
        public Brush StopColour { get; set; }

        [Browsable(false)]
        public string StopColourText
        {
            get { return Serialize.BrushToString(StopColour); }
            set { StopColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Target", Order = 12, GroupName = "7. Colours")]
        public Brush TargetColour { get; set; }

        [Browsable(false)]
        public string TargetColourText
        {
            get { return Serialize.BrushToString(TargetColour); }
            set { TargetColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Label box", Order = 13, GroupName = "7. Colours")]
        public Brush LabelBoxColour { get; set; }

        [Browsable(false)]
        public string LabelBoxColourText
        {
            get { return Serialize.BrushToString(LabelBoxColour); }
            set { LabelBoxColour = Serialize.StringToBrush(value); }
        }

        #endregion
    }
}
