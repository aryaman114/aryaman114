// =====================================================================================
//  MgcIctOrbStrategy  -  NinjaTrader 8 strategy for MGC (Micro Gold), 5-minute chart
//  1-hour premium / discount bias + opening range breakout + MSS + FVG / breaker / unicorn
//
//  All times are New York time. One trade per session, so at most two a day:
//    Asia 20:00-00:00      New York 07:00-10:00
//
//    Bias     : the latest 1-hour swing high and swing low are the range, 50% is equilibrium.
//               Sells only with the entry in premium (above 50%), buys only in discount (below).
//               If price trades past the swing, the range stretches to the new high / low.
//    Breakout : the first 15 minutes of the session are the opening range. A 5-minute candle must
//               CLOSE below it for a sell, above it for a buy.
//    MSS      : a 5-minute candle CLOSES through the last swing against the current structure:
//               below a swing low for a sell, above a swing high for a buy. It must happen inside
//               the session, before or after the breakout.
//    Entry    : limit order on whichever zone of the MSS leg forms first:
//                 FVG     : midpoint of the gap
//                 Breaker : consecutive same-colour candles at the broken swing, body to body;
//                           buy at the top body, sell at the bottom body
//                 Unicorn : FVG overlapping the breaker; midpoint of the overlap
//               If more than one is ready on the same candle: unicorn, else the nearest to price.
//    Exit     : stop beyond the high / low of the MSS leg, target = R multiple, flat at session end.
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
            public int StartBar;
            public double OrHigh = double.MinValue, OrLow = double.MaxValue;
            public bool OrDone;
            public int BreakDir, BreakBar = -1;
            public bool Done;                 // trade taken (or order rejected)
            public string DoneText;
            public int SetupCount;
            public Setup Setup;               // latest MSS of this session that is still valid
            // 1-hour range as drawn: follows the live range, frozen while an order or trade is on and after it
            public bool HasRange;
            public double RangeHigh, RangeLow;
            public int RangeHighBar, RangeLowBar;
        }

        private class Trade
        {
            public int Dir, OrderBar;
            public TradeState State;
            public double Entry, Stop, Target;
            public Zone Zone;
            public Setup Setup;
            public SessionInfo Session;
            public bool CancelSent, FillPending;
            public string CancelReason;
            public int ExitKind;              // 1 target, 2 stop, 3 flat
            public double ExitPrice;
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
        // session and trade
        private SessionInfo ses;
        private Trade trade;
        private Order entryOrder;
        private int tradeCount;
        // drawing
        private Brush textBrush;
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC 5-minute: 1-hour premium / discount bias, opening range breakout, MSS, then FVG / breaker / unicorn entry. "
                            + "One trade in Asia (20:00-00:00) and one in New York (07:00-10:00).";
                Name = "MgcIctOrbStrategy";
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

                TradeAsia = true;
                AsiaStart = 2000;
                AsiaEnd = 2400;
                TradeNewYork = true;
                NewYorkStart = 700;
                NewYorkEnd = 1000;
                FlattenAtSessionEnd = true;

                HourSwingStrength = 2;
                OpeningRangeMinutes = 15;
                RequireBreakout = true;
                SwingStrength = 2;

                UseFvg = true;
                UseBreaker = true;
                UseUnicorn = true;
                MinFvgTicks = 5;
                BreakerNeedsSweep = true;
                MaxBreakerCandles = 5;

                Contracts = 1;
                RewardRisk = 2;
                StopBufferTicks = 2;
                MinStopPoints = 3;
                MaxStopPoints = 20;
                CancelIfTargetFirst = true;

                PrintEvents = true;
                ShowDrawings = true;
                BoxOpacity = 30;
                LabelTextSize = 9;
                StatusTextSize = 10;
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
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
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
                UpdateSetup(shift);
            }

            if (!inSession || lastBar)
                CloseSession();
            else if (trade != null)
                ManageOrder();
            else if (!ses.Done && ses.OrDone)
                TryEntry();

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
                ses.Name = asia ? "Asia" : "New York";
                ses.Tag = tag;
                ses.StartBar = CurrentBar;
                if (elapsed > 0)
                {
                    // data starts in the middle of the session: there is no true opening range
                    ses.Done = true;
                    ses.DoneText = "session start missing in the data";
                }
                Note(ses.Name + " session started");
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
            if (elapsed < OpeningRangeMinutes)
            {
                ses.OrHigh = Math.Max(ses.OrHigh, High[0]);
                ses.OrLow = Math.Min(ses.OrLow, Low[0]);
                ses.OrDone = elapsed + BarMin >= OpeningRangeMinutes;
                return;
            }
            // body close outside the opening range; a close out of the other side replaces it
            int dir = Close[0] > ses.OrHigh ? 1 : Close[0] < ses.OrLow ? -1 : 0;
            if (dir != 0 && dir != ses.BreakDir)
            {
                ses.BreakDir = dir;
                ses.BreakBar = CurrentBar;
                Note(ses.Name + ": opening range broken " + (dir > 0 ? "up" : "down") + ", close " + Px(Close[0]));
            }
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
                if (Position.MarketPosition == MarketPosition.Long) ExitLong(FlatSignal, LongSignal);
                else if (Position.MarketPosition == MarketPosition.Short) ExitShort(FlatSignal, ShortSignal);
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

        private void UpdateSetup(int shift)
        {
            Setup s = ses.Setup;
            if (s != null && shift == 0)
            {
                if (s.Dir < 0 ? High[0] > s.Ext : Low[0] < s.Ext)
                {
                    Note(ses.Name + ": " + SideName(s.Dir) + " setup over, price passed " + Px(s.Ext));
                    EndSetup(s);
                    return;
                }
                foreach (Zone z in s.Zones)
                    if (z.EndBar < 0 && Touches(s.Dir, CurrentBar, z.Entry))
                        z.EndBar = CurrentBar;
                AddFvg(s, CurrentBar);
            }
            if (shift == 0)
                return;

            if (s != null)
                EndSetup(s);
            ses.Setup = s = NewSetup(shift);
            Note(string.Format("{0}: MSS {1}, close {2} through {3}", ses.Name, shift > 0 ? "up" : "down", Px(Close[0]), Px(s.Level)));
            if (UseBreaker || UseUnicorn)
                AddBreaker(s);
            for (int b = Math.Max(s.ExtBar + 1, 2); b <= CurrentBar; b++)
                AddFvg(s, b);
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
            for (int b = first; b <= last; b++)
            {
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
                AddZone(s, GapZone(ZoneKind.Fvg, top, bottom, bar));
            if (UseUnicorn && s.Breaker != null)
            {
                double hi = Math.Min(top, s.Breaker.Top), lo = Math.Max(bottom, s.Breaker.Bottom);
                if (hi - lo >= TickSize - 1e-9)
                    AddZone(s, GapZone(ZoneKind.Unicorn, hi, lo, bar));
            }
        }

        private Zone GapZone(ZoneKind kind, double top, double bottom, int bar)
        {
            Zone z = new Zone();
            z.Kind = kind;
            z.Top = top;
            z.Bottom = bottom;
            z.Entry = Instrument.MasterInstrument.RoundToTickSize((top + bottom) / 2);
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

        /// <summary>This MSS is over (price passed its extreme, or the structure shifted the other way).</summary>
        private void EndSetup(Setup s)
        {
            ses.Setup = null;
            // keep it on the chart if it was traded
            if (!ses.Done)
                RemoveSetupDrawings(s);
        }

        #endregion

        #region Orders

        /// <summary>Bias, breakout and MSS agree: place the limit order on the best zone still open.</summary>
        private void TryEntry()
        {
            Setup s = ses.Setup;
            if (s == null || !HaveRange || Position.MarketPosition != MarketPosition.Flat)
                return;
            if (RequireBreakout && ses.BreakDir != s.Dir)
                return;
            Zone best = null;
            foreach (Zone z in s.Zones)
            {
                if (z.EndBar >= 0 || !RightHalf(s.Dir, z.Entry))
                    continue;
                if (s.Dir > 0 ? z.Entry >= Close[0] : z.Entry <= Close[0])
                    continue;
                bool uni = z.Kind == ZoneKind.Unicorn, bestUni = best != null && best.Kind == ZoneKind.Unicorn;
                bool nearer = best == null || (s.Dir > 0 ? z.Entry > best.Entry : z.Entry < best.Entry);
                if (best == null || (uni && !bestUni) || (uni == bestUni && nearer))
                    best = z;
            }
            if (best != null)
                PlaceOrder(s, best);
        }

        /// <summary>Sell only in premium, buy only in discount of the 1-hour range.</summary>
        private bool RightHalf(int dir, double price)
        {
            return dir > 0 ? price < Equilibrium : price > Equilibrium;
        }

        private void PlaceOrder(Setup s, Zone z)
        {
            double risk = (z.Entry - s.Ext) * s.Dir + StopBufferTicks * TickSize;
            risk = Math.Max(risk, MinStopPoints);
            if (MaxStopPoints > 0)
                risk = Math.Min(risk, MaxStopPoints);

            Trade t = new Trade();
            t.Dir = s.Dir;
            t.Setup = s;
            t.Zone = z;
            t.Session = ses;
            t.OrderBar = CurrentBar;
            t.Entry = z.Entry;
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(z.Entry - s.Dir * risk);
            t.Target = Instrument.MasterInstrument.RoundToTickSize(z.Entry + s.Dir * risk * RewardRisk);
            t.State = TradeState.Working;
            t.Tag = ses.Tag + "t" + (++tradeCount) + "_";
            trade = t;                       // set before the order goes in: order events can arrive at once
            Note(string.Format("{0}: {1} limit {2} ({3}), stop {4}, target {5}, 1H range {6}-{7}, 50% {8}", ses.Name,
                               SideName(t.Dir), Px(t.Entry), KindName(z.Kind), Px(t.Stop), Px(t.Target), Px(rangeLow), Px(rangeHigh),
                               Px(Equilibrium)));

            string signal = t.Dir > 0 ? LongSignal : ShortSignal;
            SetStopLoss(signal, CalculationMode.Price, t.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, t.Target);
            if (t.Dir > 0) EnterLongLimit(0, true, Contracts, t.Entry, signal);
            else EnterShortLimit(0, true, Contracts, t.Entry, signal);
        }

        private void ManageOrder()
        {
            if (trade.State != TradeState.Working)
                return;
            if (ses.Setup != trade.Setup)
                CancelEntry("MSS no longer valid");
            else if (RequireBreakout && ses.BreakDir != trade.Dir)
                CancelEntry("opening range broken the other way");
            else if (CancelIfTargetFirst && (trade.Dir > 0 ? High[0] >= trade.Target : Low[0] <= trade.Target))
            {
                trade.Zone.EndBar = CurrentBar;     // this zone missed its move, do not use it again
                CancelEntry("target reached before the entry");
            }
        }

        private void CancelEntry(string why)
        {
            if (entryOrder == null || Order.IsTerminalState(entryOrder.OrderState) || trade.CancelSent)
                return;
            trade.CancelSent = true;
            trade.CancelReason = why;
            CancelOrder(entryOrder);
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            if (order.Name != LongSignal && order.Name != ShortSignal)
            {
                if (trade != null && filled > 0)
                {
                    trade.ExitKind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : 3;
                    trade.ExitPrice = averageFillPrice;
                }
                return;
            }
            entryOrder = order;
            if (trade == null)
                return;
            if (filled > 0 && trade.State == TradeState.Working)
            {
                trade.State = TradeState.Open;
                trade.FillPending = true;
                trade.Session.Done = true;
                trade.Session.DoneText = "trade taken";
                Note(string.Format("{0}: {1} filled at {2}", trade.Session.Name, SideName(trade.Dir), Px(averageFillPrice)));
            }
            if (!Order.IsTerminalState(orderState))
                return;
            entryOrder = null;
            if (filled > 0 || trade.State != TradeState.Working)
                return;
            // ended without a fill
            Note(trade.Session.Name + ": order " + (orderState == OrderState.Rejected ? "REJECTED " + nativeError
                 : "cancelled (" + (trade.CancelReason ?? "not by the strategy") + ")"));
            if (orderState == OrderState.Rejected || trade.CancelReason == null)
            {
                // rejected, or cancelled by hand: do not send another one this session
                trade.Session.Done = true;
                trade.Session.DoneText = orderState == OrderState.Rejected ? "order rejected" : "order cancelled by hand";
            }
            RemoveTradeDrawings(trade);
            trade = null;
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            if (marketPosition != MarketPosition.Flat || trade == null || trade.State != TradeState.Open)
                return;
            trade.State = TradeState.Closed;        // drawn once more on the next bar, then dropped
            Note(string.Format("{0}: closed at {1} ({2})", trade.Session.Name, Px(trade.ExitPrice),
                               trade.ExitKind == 1 ? "target" : trade.ExitKind == 2 ? "stop" : "flat"));
        }

        #endregion

        #region Drawing

        private void DrawAll(bool inSession, bool lastBar)
        {
            if (inSession)
                DrawSession(lastBar);
            if (trade != null)
                DrawTrade(trade);
            if (State == State.Realtime || CurrentBar >= Bars.Count - 2)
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
            int left = Ago(ses.StartBar - 12);      // range labels sit left of the session, clear of the setup
            if (ses.HasRange)
            {
                double hi = ses.RangeHigh, lo = ses.RangeLow, eq = (hi + lo) / 2;
                Draw.Rectangle(this, k + "prem", false, a, hi, 0, eq, Brushes.Transparent, Brushes.Red, 6);
                Draw.Rectangle(this, k + "disc", false, a, eq, 0, lo, Brushes.Transparent, Brushes.LimeGreen, 6);
                Draw.Line(this, k + "rh", false, Ago(ses.RangeHighBar), hi, 0, hi, Brushes.IndianRed, DashStyleHelper.Dash, 1);
                Draw.Line(this, k + "rl", false, Ago(ses.RangeLowBar), lo, 0, lo, Brushes.SeaGreen, DashStyleHelper.Dash, 1);
                Draw.Line(this, k + "eq", false, left, eq, 0, eq, Brushes.Gray, DashStyleHelper.Dash, 1);
                DrawLabel(k + "rhT", "1H high " + Px(hi) + " (premium: sell)", left, hi, 1, Brushes.IndianRed);
                DrawLabel(k + "rlT", "1H low " + Px(lo) + " (discount: buy)", left, lo, -1, Brushes.SeaGreen);
                DrawLabel(k + "eqT", "50% " + Px(eq), left, eq, 1, Brushes.Gray);
            }

            // session start / end
            if (CurrentBar == ses.StartBar)
            {
                Draw.VerticalLine(this, k + "s", 0, Brushes.DodgerBlue, DashStyleHelper.Dash, 1);
                DrawLabel(k + "sT", ses.Name + " start", 0, High[0], 4, Brushes.DodgerBlue);
            }
            if (lastBar)
            {
                Draw.VerticalLine(this, k + "e", 0, Brushes.DodgerBlue, DashStyleHelper.Dash, 1);
                DrawLabel(k + "eT", ses.Name + " end", 0, High[0], 4, Brushes.DodgerBlue);
            }

            // the fill completes the traded zone; after it nothing new is used, so nothing new is drawn
            if (trade != null && trade.FillPending)
                DrawZones(trade.Setup);
            if (ses.Done)
                return;

            // opening range: box while it forms, its high / low carried on to the breakout
            if (ses.OrHigh > ses.OrLow)
            {
                if (CurrentBar < ses.StartBar + OpeningRangeMinutes / BarMin)
                    Draw.Rectangle(this, k + "or", false, a, ses.OrHigh, 0, ses.OrLow, Brushes.Transparent, Brushes.DodgerBlue, 25);
                if (ses.BreakBar < 0 || ses.BreakBar == CurrentBar)
                {
                    int lead = Ago(ses.StartBar - 5);
                    Draw.Line(this, k + "orh", false, lead, ses.OrHigh, 0, ses.OrHigh, Brushes.DodgerBlue, DashStyleHelper.Solid, 1);
                    Draw.Line(this, k + "orl", false, lead, ses.OrLow, 0, ses.OrLow, Brushes.DodgerBlue, DashStyleHelper.Solid, 1);
                    DrawLabel(k + "orhT", "OR high " + Px(ses.OrHigh), lead, ses.OrHigh, 1, Brushes.DodgerBlue);
                    DrawLabel(k + "orlT", "OR low " + Px(ses.OrLow), lead, ses.OrLow, -1, Brushes.DodgerBlue);
                }
                if (ses.BreakBar == CurrentBar)     // one label: a breakout the other way replaces it
                    DrawLabel(k + "br", ses.BreakDir > 0 ? "OR breakout up" : "OR breakout down", 0,
                              ses.BreakDir > 0 ? High[0] : Low[0], 2 * ses.BreakDir, Brushes.DodgerBlue);
            }

            // MSS and its entry zones
            Setup s = ses.Setup;
            if (s == null)
                return;
            if (s.MssBar == CurrentBar)
            {
                Draw.Line(this, s.Tag + "mss", false, Ago(s.SwingBar), s.Level, 0, s.Level, Brushes.Aqua, DashStyleHelper.Solid, 1);
                DrawLabel(s.Tag + "mssT", "MSS " + Px(s.Level), Ago(s.SwingBar), s.Level, s.Dir, Brushes.Aqua);
            }
            DrawZones(s);
        }

        /// <summary>A setup that ended without a trade is taken off the chart; a traded one stays.</summary>
        private void RemoveSetupDrawings(Setup s)
        {
            if (!ShowDrawings)
                return;
            RemoveDrawObject(s.Tag + "mss");
            RemoveDrawObject(s.Tag + "mssT");
            foreach (Zone z in s.Zones)
                RemoveZoneDrawing(z);
        }

        /// <summary>After the fill keep only the traded zone (for a unicorn also its FVG and breaker).</summary>
        private void KeepTradedZone(Trade t)
        {
            foreach (Zone z in t.Setup.Zones)
            {
                bool part = t.Zone.Kind == ZoneKind.Unicorn
                            && (z.Kind == ZoneKind.Breaker || (z.Kind == ZoneKind.Fvg && z.FormedBar == t.Zone.FormedBar));
                if (z != t.Zone && !part)
                    RemoveZoneDrawing(z);
            }
        }

        private void RemoveZoneDrawing(Zone z)
        {
            RemoveDrawObject(z.Tag);
            RemoveDrawObject(z.Tag + "T");
        }

        private void DrawZones(Setup s)
        {
            foreach (Zone z in s.Zones)
            {
                if (z.EndBar >= 0 && z.EndBar != CurrentBar && z.FormedBar != CurrentBar && s.MssBar != CurrentBar)
                    continue;
                int end = z.EndBar >= 0 ? z.EndBar : CurrentBar;
                Brush c = z.Kind == ZoneKind.Fvg ? Brushes.Gold : z.Kind == ZoneKind.Breaker ? Brushes.Silver : Brushes.Violet;
                Draw.Rectangle(this, z.Tag, false, Ago(z.StartBar), z.Top, Ago(end), z.Bottom, Brushes.Transparent, c, 25);
                // names in the left end of the zone; a unicorn's sits one row further out than its FVG's
                double y = s.Dir > 0 ? z.Bottom : z.Top;
                DrawLabel(z.Tag + "T", KindName(z.Kind), Ago(z.StartBar), y, z.Kind == ZoneKind.Unicorn ? -2 * s.Dir : -s.Dir, c);
            }
        }

        /// <summary>Entry, stop and target as solid 1-pixel lines from the order to now (or the exit), price on the line.</summary>
        private void DrawTrade(Trade t)
        {
            int a = Ago(t.OrderBar), mid = Ago((t.OrderBar + CurrentBar) / 2);
            string en = (t.Dir > 0 ? "Buy " : "Sell ") + Px(t.Entry) + " (" + KindName(t.Zone.Kind) + ")";
            string sl = "Stop " + Px(t.Stop), tp = "Target " + Px(t.Target);
            if (t.State == TradeState.Closed)
            {
                if (t.ExitKind == 1) tp += "  hit";
                else if (t.ExitKind == 2) sl += "  hit";
                else en += "  closed at " + Px(t.ExitPrice);
            }
            Draw.Line(this, t.Tag + "en", false, a, t.Entry, 0, t.Entry, Brushes.Gold, DashStyleHelper.Solid, 1);
            Draw.Line(this, t.Tag + "sl", false, a, t.Stop, 0, t.Stop, Brushes.Red, DashStyleHelper.Solid, 1);
            Draw.Line(this, t.Tag + "tp", false, a, t.Target, 0, t.Target, Brushes.LimeGreen, DashStyleHelper.Solid, 1);
            LineText(t.Tag + "enT", en, mid, t.Entry, Brushes.Gold);
            LineText(t.Tag + "slT", sl, mid, t.Stop, Brushes.Red);
            LineText(t.Tag + "tpT", tp, mid, t.Target, Brushes.LimeGreen);
            if (t.FillPending)
            {
                t.FillPending = false;
                KeepTradedZone(t);
                if (t.Dir > 0) Draw.ArrowUp(this, t.Tag + "fill", false, 0, Low[0] - 3 * TickSize, Brushes.LimeGreen);
                else Draw.ArrowDown(this, t.Tag + "fill", false, 0, High[0] + 3 * TickSize, Brushes.Red);
            }
        }

        private void RemoveTradeDrawings(Trade t)
        {
            if (!ShowDrawings)
                return;
            foreach (string p in new[] { "en", "sl", "tp", "enT", "slT", "tpT" })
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
                return SideName(trade.Dir) + " order working at " + Px(trade.Entry);
            if (trade != null && trade.State == TradeState.Open)
                return "in a " + SideName(trade.Dir) + " trade";
            if (ses == null)
                return "trade closed";
            if (ses.Done)
                return "done (" + ses.DoneText + ")";
            if (!ses.OrDone)
                return "building the opening range";
            string brk = ses.BreakDir == 0 ? "no breakout yet" : "breakout " + (ses.BreakDir > 0 ? "up" : "down");
            string mss = ses.Setup == null ? "no MSS yet" : "MSS " + (ses.Setup.Dir > 0 ? "up" : "down");
            return brk + ", " + mss + ", no order yet";
        }

        /// <summary>A label in a box of its own colour (no border), in a row above (+) or below (-) the price.</summary>
        private void DrawLabel(string tag, string text, int barsAgo, double y, int row, Brush colour)
        {
            int off = Math.Sign(row) * (LabelTextSize + 3 + (Math.Abs(row) - 1) * (LabelTextSize + 7));
            Draw.Text(this, tag, false, text, barsAgo, y, off, textBrush ?? Brushes.White, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, colour, BoxOpacity);
        }

        /// <summary>Text written on a line, in the line's colour, no box.</summary>
        private void LineText(string tag, string text, int barsAgo, double y, Brush colour)
        {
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
        [Display(Name = "New York start", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int NewYorkStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York end", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int NewYorkEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close the trade at session end", Description = "Off: the trade runs on to its stop or target.", Order = 7, GroupName = "1. Sessions (New York time)")]
        public bool FlattenAtSessionEnd { get; set; }

        // ---------- Setup ----------
        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "1H swing strength (candles each side)", Order = 1, GroupName = "2. Setup")]
        public int HourSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(5, 120)]
        [Display(Name = "Opening range (minutes)", Description = "In steps of 5.", Order = 2, GroupName = "2. Setup")]
        public int OpeningRangeMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Need opening range breakout", Order = 3, GroupName = "2. Setup")]
        public bool RequireBreakout { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "5-minute swing strength for the MSS", Order = 4, GroupName = "2. Setup")]
        public int SwingStrength { get; set; }

        // ---------- Entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Use FVG", Order = 1, GroupName = "3. Entry zones")]
        public bool UseFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use breaker", Order = 2, GroupName = "3. Entry zones")]
        public bool UseBreaker { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use unicorn (FVG + breaker)", Order = 3, GroupName = "3. Entry zones")]
        public bool UseUnicorn { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 4, GroupName = "3. Entry zones")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker needs a swept high / low", Description = "ICT breaker: the leg must first take the swing high (sell) / low (buy) before it.", Order = 5, GroupName = "3. Entry zones")]
        public bool BreakerNeedsSweep { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max breaker candles", Order = 6, GroupName = "3. Entry zones")]
        public int MaxBreakerCandles { get; set; }

        // ---------- Risk ----------
        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts", Order = 1, GroupName = "4. Risk")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 50)]
        [Display(Name = "Target (x risk)", Order = 2, GroupName = "4. Risk")]
        public double RewardRisk { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer (ticks)", Order = 3, GroupName = "4. Risk")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Min stop (points)", Order = 4, GroupName = "4. Risk")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Max stop (points)", Description = "The stop is never further than this from the entry. 0 = no limit.", Order = 5, GroupName = "4. Risk")]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel order if target hit before fill", Order = 6, GroupName = "4. Risk")]
        public bool CancelIfTargetFirst { get; set; }

        // ---------- Display ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "5. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings", Order = 2, GroupName = "5. Display")]
        public bool ShowDrawings { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 3, GroupName = "5. Display")]
        public int BoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 4, GroupName = "5. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 5, GroupName = "5. Display")]
        public int StatusTextSize { get; set; }

        #endregion
    }
}
