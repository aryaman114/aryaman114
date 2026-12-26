// =====================================================================================
//  MgcIctOrbStrategy  -  NinjaTrader 8 strategy for MGC (Micro Gold), 5-minute chart
//  All times are New York time. One trade per session, so at most two a day.
//
//  ASIA 20:00-00:00: opening range 20:00-20:30. After the first 5-minute close outside it, a limit
//    order at the range high (buy) / low (sell) waits for the pullback. Not filled by 21:30 -> cancelled.
//    No trade that evening if the first candle, 20:30-20:35, already closes outside ("Skip breakouts on the first candle").
//  NEW YORK BREAKOUT 08:00-11:00 ("Trade New York breakout"), on mornings without an 8:20 order:
//    opening range 08:00-08:20. After the first 5-minute close outside it (the last one that counts closes at
//    08:40), a limit order at the range high (buy) / low (sell) waits for the pullback. Not filled in 20 minutes
//    -> cancelled. Everything closed at 11:00. A range under 0.20% of the price -> no trade.
//    Only with the direction from 06:00 to 08:00: gold rose -> only buys, gold fell -> only sells.
//  NEW YORK 8:20 ENTRY ("Trade New York 8:20 entry"): at 08:00, if price has moved at least
//    3 average candles since 18:00 and the last hour went the same way, that is the side. At 08:20 a limit order at the price of that
//    moment, but only if price is further that way than at 08:00. Not filled in 20 minutes -> cancelled, no New
//    York trade that day. Stop 6 average candles away, target 1.25 x that, closed at 11:00.
//    Average candle: the 5-minute bars 07:00-11:00 of the last 10 mornings.
//    With it on, the New York breakout only trades on mornings without an 8:20 order.
//  Both breakouts: stop at the other side of the range, target the same distance as the range.
//    Asia: a range under 0.40% of the price -> no trade.
//  Lots: 2 in Asia, 1 in New York.
//  Volume is not used. Optional: "Min volume (x average)" in 2. Asia, for example 1.2.
//  Asia maximum range: more than 4 x its average of the last 20 evenings -> no trade.
//  Daily loss limit $350, all lots together: the stop is moved closer if it risks more than is left of it,
//    and once it is used up there is no new trade until 18:00. An Asia trade never risks more than $350, a New York
//    trade never more than $250, all its lots together.
//
//  Optional, off by default
//    - fixed stops and two targets in points instead of the size of the range ("Size stop and target
//      to the range" off)
//    - Asia MSS entry: if the breakout gave no trade, a limit order on the first FVG or breaker of the
//      first MSS after 20:00 (the direction may change once)
//    - range limits in points, and no New York trade after a big Asia session
//
//  Common
//    Day      : 18:00 to 17:00, so the evening's Asia session and the New York session after it are one day.
//               Optional: no second trade if the first trade of the day made money.
//    MSS      : a 5-minute candle CLOSES through the last swing against the current structure.
//    Entry    : FVG: midpoint. Breaker (consecutive same-colour candles, body to body): buy at the
//               top body, sell at the bottom body. Unicorn (FVG over breaker): midpoint of the overlap.
//    End      : open trades are closed at the end of the session.
//
//  Only finished candles are used.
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

        private const int MaxTrendGap = 30;      // minutes a price for the direction may be old
        private const string LongSignal  = "MGC Long";
        private const string ShortSignal = "MGC Short";
        private const string MomentumLong  = "MGC AM Long";       // own names: the target can be off for these
        private const string MomentumShort = "MGC AM Short";
        private const string FlatSignal  = "MGC Flat";
        private const int BarMin = 5;

        private enum ZoneKind { Fvg, Breaker, Unicorn }
        private enum TradeState { Working, Open, Closed }

        private class SwingPoint
        {
            public int Bar;
            public double Price;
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
            public bool Asia, Momentum;
            public int MomentumDir;           // side found at the momentum time, 0 = not yet
            public double MomentumPrice;      // price then
            public bool Passed;               // momentum: no trade this morning, the breakout may be traded instead
            public SessionInfo Before;        // breakout: the momentum session that passed, or null
            public DateTime StartTime;        // New York time
            public bool OrbWatch;             // the range is fine: waiting for a close outside it
            public string Problem;            // why the range rules the breakout out, or null
            public bool OrbOver;              // the breakout order was sent or skipped
            // breakout rules of this session
            public int RangeMinutes, OrderEnd;            // minutes from the session start
            public int OrderMinutes;                      // the order is cancelled this long after it was sent, 0 = at OrderEnd
            public int OrderMinute;                       // when it was sent
            public bool Market;                           // enter at the close outside the range, not on the pullback
            public double MaxRange, Target1, Target2;
            public double StopPoints;                     // 0 = the middle of the opening range
            public int Lots;                              // per target
            public bool BreakEven;                        // after target 1
            public int TrendMinutes;                      // only trade the way price went this long before the start, 0 = off
            public double TrendFrom, TrendTo;             // price then and at the start
            public int StartBar;
            public double OrHigh = double.MinValue, OrLow = double.MaxValue;
            public double High = double.MinValue, Low = double.MaxValue;      // whole session so far
            public bool OrDone;
            public bool Done;                 // trade taken, or an order was rejected
            public string DoneText;
            public string NoEntry;            // why there is no trade this session, or null
            public bool NoEntryDrawn;
            public int SetupCount;
            public Setup Setup;               // Asia: the current MSS
        }

        /// <summary>What one exit order (target, stop or flat) closed so far.</summary>
        private class ExitFill
        {
            public Order Order;
            public int Quantity;
            public double Price;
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
            public int FilledQuantity;
            public readonly List<ExitFill> Exits = new List<ExitFill>();     // one per exit order, also partly filled ones
            public int ExitBar = -1;
        }

        private class Result
        {
            public DateTime Day;              // trading day, 18:00 to 17:00
            public double Gross, Net;         // dollars before and after commission
        }

        private class Trade
        {
            public int Dir, OrderBar;
            public bool Orb;                  // breakout trade (no zone)
            public bool Momentum;             // 8am trade (no zone)
            public TradeState State;
            public double Entry, Stop;
            public bool BreakEven;            // the stop has been moved to the entry
            public int BreakEvenBar = -1;
            public readonly List<Leg> Legs = new List<Leg>();
            public Zone Zone;
            public Setup Setup;
            public SessionInfo Session;
            public bool FillPending, Rejected;
            public bool Capped;               // stop moved closer by a loss limit
            public string CapName;            // which one, for the label
            public string CancelReason;
            public string Tag;
        }

        private TimeZoneInfo nyTz;
        // 5-minute structure
        private readonly List<SwingPoint> highs = new List<SwingPoint>();
        private readonly List<SwingPoint> lows = new List<SwingPoint>();
        private int structure;                // +1 last break was up, -1 down, 0 unknown
        // high and low of the latest Asia session (also when Asia is not traded)
        private DateTime asiaStart = DateTime.MinValue;
        private double asiaHigh, asiaLow;
        // volume of the Asia opening range: this evening and the evenings before (also when Asia is not traded)
        private const int MinVolumeDays = 10;
        private const double MinLossLeft = 0.1;          // less than this part of the daily loss limit left: no new trade
        private DateTime volumeStart = DateTime.MinValue;
        private double rangeVolume;
        private bool rangeVolumeWhole;
        private readonly List<double> pastVolumes = new List<double>();
        private DateTime boxStart;                        // New York box on the chart
        private int boxBar;
        private double boxHigh, boxLow;
        private DateTime nyRangeStart;                    // New York opening range on the chart
        private int nyRangeBar;
        private double nyRangeHigh, nyRangeLow;
        private double rangeTop, rangeBottom;             // the same for the height of the range
        private readonly List<double> pastRanges = new List<double>();
        // 8am momentum: price at 18:00, and the average 5-minute candle of each of the last mornings
        private DateTime nightDay = DateTime.MinValue, morningDay = DateTime.MinValue;
        private double nightOpen, candleSum;
        private int nightBars, candleCount;
        private bool nightWhole;
        private readonly List<double> pastCandles = new List<double>();
        // session and trade
        private SessionInfo ses;
        private Trade trade;
        private int tradeCount;
        private DateTime wonDay = DateTime.MinValue;     // trading day that already has a winning trade
        private readonly List<Result> results = new List<Result>();     // closed trades
        private int alertCount;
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
                            + "New York (08:00-11:00): 8:20 entry, otherwise opening range breakout. One trade per session.";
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
                NewYorkStart = 800;
                NewYorkEnd = 1100;
                FlattenAtSessionEnd = true;
                TradeSunday = true;
                TradeMonday = false;
                StopAfterWin = false;
                DailyLossLimit = 350;
                AsiaMaxTradeLoss = 350;
                MaxTradeLoss = 250;

                OrbSizeToRange = true;
                OrbTargetRanges = 1;
                AsiaLots = 2;
                OrbLots = 1;
                OrbMinRangePercent = 0.4;

                AsiaRangeMinutes = 30;
                AsiaOrderMinutes = 60;
                AsiaMaxRangePoints = 0;
                AsiaMinVolume = 0;
                AsiaVolumeDays = 20;
                AsiaMaxRangeTimes = 4;
                AsiaSkipFirstCandle = true;
                AsiaLotsPerTarget = 1;
                AsiaOrbStopPoints = 12;
                AsiaOrbTarget1 = 12;
                AsiaOrbTarget2 = 17;
                AsiaBreakEven = true;
                AsiaMss = false;
                AsiaMssContracts = 1;
                AsiaMssMaxStop = 20;
                AsiaMssTarget = 15;
                AsiaSkipNearSwing = false;

                SwingStrength = 2;

                UseFvg = true;
                UseBreaker = true;
                UseUnicorn = true;
                MinFvgTicks = 5;
                BreakerNeedsSweep = true;
                MaxBreakerCandles = 5;

                NewYorkMomentum = true;
                MomentumTime = 800;
                MomentumEnd = 1100;
                MomentumMinMove = 3;
                MomentumConfirmMinutes = 60;
                MomentumWaitMinutes = 20;
                MomentumOrderMinutes = 20;
                MomentumStop = 6;
                MomentumTarget = 1.25;
                MomentumDays = 10;
                MomentumLots = 1;

                NewYorkRangeMinutes = 20;
                NewYorkMinRangePercent = 0.2;
                NewYorkOrderEnd = 845;
                NewYorkOrderMinutes = 20;
                NewYorkTrendMinutes = 120;
                NewYorkMarketEntry = false;
                NewYorkMaxRangePoints = 0;
                NewYorkMaxAsiaRange = 0;
                NewYorkLotsPerTarget = 1;
                NewYorkTarget1 = 12;
                NewYorkTarget2 = 20;
                NewYorkBreakEven = true;

                StopBufferTicks = 2;
                MinStopPoints = 3;

                PrintEvents = true;
                ShowDrawings = true;
                ShowSessions = true;
                ShowAsiaBox = true;
                ShowNewYorkBox = true;
                ShowNewYorkRange = true;
                NewYorkMarkMinutes = 20;
                NewYorkBoxStart = 700;
                NewYorkBoxEnd = 1000;
                ShowBoxOutline = false;
                SessionBoxOpacity = 12;
                ShowOpeningRange = true;
                ShowMss = true;
                ShowZones = true;
                ShowTrades = true;
                ShowLabels = true;
                ShowPrices = true;
                ShowNoEntry = true;
                ShowStatus = true;
                ShowResults = true;
                CommissionPerLot = 2.5;
                SoundAlerts = true;
                LineWidth = 1;
                LineOpacity = 60;
                ZoneOpacity = 12;
                BoxOpacity = 50;
                SessionColour = Brushes.Orange;
                AsiaColour = Brushes.MediumPurple;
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
            UpdateAsiaRange(start);
            UpdateAsiaVolume(start);
            UpdateMorning(start);
            if (CurrentBar < 2 * SwingStrength + 3)
                return;
            UpdateSwings();

            int elapsed, length;
            bool inSession = UpdateSession(start, out elapsed, out length);
            int shift = UpdateStructure();
            bool lastBar = inSession && elapsed + BarMin >= length;

            if (inSession && StopAfterWin && !ses.Done && trade == null && TradingDay(ses.StartTime) == wonDay)
            {
                ses.Done = true;
                ses.DoneText = "done for the day, the first trade won";
                ses.NoEntry = "the first trade of the day won";
                Note(ses.Name + ": " + ses.DoneText);
            }
            // nearly used up counts as used up: the few dollars left would only allow a stop inside the noise
            if (inSession && DailyLossLimit > 0 && !ses.Done && trade == null && LossLeft(TradingDay(ses.StartTime)) < MinLossLeft * DailyLossLimit)
            {
                ses.Done = true;
                ses.DoneText = "done for the day, loss limit reached";
                ses.NoEntry = "daily loss limit reached";
                Note(ses.Name + ": " + ses.DoneText);
            }
            if (inSession)
            {
                UpdateOpeningRange(elapsed);
                if (ses.Asia && AsiaMss)
                    UpdateSetup(shift);
            }

            if (!inSession || lastBar)
                CloseSession();
            else if (trade != null)
                ManageOrder(elapsed + BarMin);
            else if (!ses.Done && ses.Momentum)
            {
                TryMomentum(elapsed);
                // no momentum trade: the breakout takes over on this bar, or when its own session starts
                if (ses.Passed && UpdateSession(start, out elapsed, out length) && ses.Before != null)
                {
                    UpdateOpeningRange(elapsed);
                    if (!ses.Done && ses.OrDone)
                        TryEntry(elapsed + BarMin);
                }
            }
            else if (!ses.Done && ses.OrDone)
                TryEntry(elapsed + BarMin);

            if (ShowDrawings)
                DrawAll(start, inSession, lastBar);

            if (!inSession)
                ses = null;
            if (trade != null && trade.State == TradeState.Closed)
            {
                if (PointsWon(trade) > 1e-9)
                    wonDay = TradingDay(trade.Session.StartTime);
                DateTime day = TradingDay(trade.Session.StartTime);
                double gross = PointsWon(trade) * Instrument.MasterInstrument.PointValue;
                results.Add(new Result { Day = day, Gross = gross, Net = gross - CommissionPerLot * trade.Legs.Sum(x => x.FilledQuantity) });
                trade = null;
                if (DailyLossLimit > 0 && LossLeft(day) < MinLossLeft * DailyLossLimit)
                    Alarm("daily loss limit reached, no new trade until 18:00 New York time", "Alert4.wav");
            }
            if (ShowDrawings && ShowResults && NearLastBar())
                DrawResults(TradingDay(start));
        }

        /// <summary>The futures day starts at 18:00 New York time: Asia in the evening, New York the next morning.</summary>
        private static DateTime TradingDay(DateTime ny)
        {
            return ny.AddHours(6).Date;
        }

        /// <summary>Dollars of the closed trades since this trading day, after commission.</summary>
        private double NetSince(DateTime day)
        {
            return results.Where(x => x.Day >= day).Sum(x => x.Net);
        }

        /// <summary>Dollars the latest trading day can still lose: the limit plus the day's result so far, before commission.</summary>
        private double LossLeft(DateTime day)
        {
            return DailyLossLimit + results.Where(x => x.Day >= day).Sum(x => x.Gross);
        }

        /// <summary>Moves the stop closer if a stop-out would lose more than one trade may lose, or than the day can still lose. Call it before the orders go in.</summary>
        private void CapStop(Trade t)
        {
            double left = DailyLossLimit > 0 ? LossLeft(TradingDay(t.Session.StartTime)) : double.MaxValue;
            double most = t.Session.Asia ? AsiaMaxTradeLoss : MaxTradeLoss;
            bool perTrade = most > 0 && most <= left;
            if (perTrade)
                left = most;
            if (left == double.MaxValue)
                return;
            double points = left / (t.Legs.Sum(x => x.Quantity) * Instrument.MasterInstrument.PointValue);
            points = Math.Max(1, Math.Floor(points / TickSize + 1e-6)) * TickSize;
            if ((t.Entry - t.Stop) * t.Dir <= points + 1e-9)
                return;
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(t.Entry - t.Dir * points);
            t.Capped = true;
            t.CapName = perTrade ? "max loss" : "daily limit";
            Note(t.Session.Name + ": stop moved closer to " + Px(t.Stop) + (perTrade ? ", max loss per trade" : ", daily loss limit"));
        }

        /// <summary>Result of a closed trade, all lots together, before costs.</summary>
        private static double PointsWon(Trade t)
        {
            // the lots of one trade can leave at different prices: one at the target, the other at the stop
            return t.Legs.Where(x => x.Filled && x.ExitKind != 0).Sum(x => t.Dir *
                   (x.Exits.Sum(e => e.Quantity) == x.FilledQuantity ? x.Exits.Sum(e => (e.Price - x.FillPrice) * e.Quantity)
                                                                     : (x.ExitPrice - x.FillPrice) * x.FilledQuantity));
        }

        #region Session, opening range

        /// <summary>Find the session this bar belongs to; start a new one on its first bar.</summary>
        private bool UpdateSession(DateTime start, out int elapsed, out int length)
        {
            bool asia = InWindow(start, AsiaStart, AsiaEnd, out elapsed, out length) && TradeAsia;
            // the breakout gets the mornings the momentum trade passed on, and every morning if that is switched off
            bool passed = ses != null && ses.StartTime.Date == start.Date && (ses.Passed || ses.Before != null);
            bool breakout = !asia && TradeNewYork && (passed || !NewYorkMomentum)
                            && InWindow(start, NewYorkStart, NewYorkEnd, out elapsed, out length);
            // the momentum order goes in at the close of the bar before its time, so its session starts with that bar
            bool momentum = !asia && !breakout && NewYorkMomentum && !(passed && ses.Before != null)
                            && InWindow(start, Hhmm(Hm(MomentumTime) - BarMin), MomentumEnd, out elapsed, out length);
            if (!asia && !momentum && !breakout)
                return false;

            string tag = "mgc_" + start.AddMinutes(-elapsed).ToString("yyyyMMdd") + (asia ? "A_" : momentum ? "M_" : "N_");
            if (ses == null || ses.Tag != tag)
            {
                SessionInfo before = breakout && passed ? ses : null;
                ses = new SessionInfo();
                ses.Before = before;
                ses.Asia = asia;
                ses.StartTime = start.AddMinutes(-elapsed);
                ses.Momentum = momentum;
                ses.Name = asia ? "Asia" : momentum ? "NY momentum" : "New York";
                ses.Tag = tag;
                ses.StartBar = CurrentBar;
                ses.RangeMinutes = asia ? AsiaRangeMinutes : momentum ? 0 : NewYorkRangeMinutes;
                ses.OrderEnd = asia ? AsiaRangeMinutes + AsiaOrderMinutes : (Hm(NewYorkOrderEnd) - Hm(NewYorkStart) + 1440) % 1440;
                ses.OrderMinutes = asia ? 0 : momentum ? MomentumOrderMinutes : NewYorkOrderMinutes;
                ses.MaxRange = asia ? AsiaMaxRangePoints : NewYorkMaxRangePoints;
                ses.Market = !asia && NewYorkMarketEntry;
                ses.StopPoints = asia && !OrbSizeToRange ? AsiaOrbStopPoints : 0;
                ses.Target1 = asia ? AsiaOrbTarget1 : NewYorkTarget1;
                ses.Target2 = asia ? AsiaOrbTarget2 : NewYorkTarget2;
                ses.Lots = asia ? AsiaLotsPerTarget : NewYorkLotsPerTarget;
                ses.BreakEven = asia ? AsiaBreakEven : NewYorkBreakEven;
                ses.TrendMinutes = asia || momentum ? 0 : NewYorkTrendMinutes / BarMin * BarMin;
                // after the momentum trade passed, the opening range may already be on the chart
                int first = 0;
                if (before != null && elapsed > 0)
                {
                    first = BarsSince(ses.StartTime);
                    if (first > 0)
                        ReadRange(first);
                }
                bool missing = elapsed > 0 && first <= 0;
                bool noTrend = ses.TrendMinutes > 0 && !missing && !FindTrend(ses, first);
                if (noTrend)
                {
                    ses.Done = true;
                    ses.DoneText = ses.NoEntry = "no price from " + TrendTime(ses) + " in the data";
                }
                if (missing)
                {
                    // data starts in the middle of the session: there is no true opening range
                    ses.Done = true;
                    ses.Passed = momentum;
                    ses.DoneText = ses.NoEntry = "session start missing in the data";
                }
                // by the New York day the session starts on: Sunday 20:00, Monday 08:30 and Monday 20:00
                DayOfWeek day = ses.StartTime.DayOfWeek;
                bool dayOff = (!TradeSunday && day == DayOfWeek.Sunday) || (!TradeMonday && day == DayOfWeek.Monday);
                if (dayOff)
                {
                    ses.Done = true;
                    ses.Passed = false;
                    ses.DoneText = ses.NoEntry = "no trades on " + day;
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

        /// <summary>How many bars ago the bar that starts at this New York time was, -1 if it is missing.</summary>
        private int BarsSince(DateTime nyTime)
        {
            for (int i = 0; i <= CurrentBar; i++)
            {
                DateTime start = ToNy(Time[i]).AddMinutes(-BarMin);
                if (start <= nyTime)
                    return start == nyTime ? i : -1;
            }
            return -1;
        }

        /// <summary>The opening range from the session's first bar to the bar before this one, which is added as usual.</summary>
        private void ReadRange(int first)
        {
            ses.StartBar = CurrentBar - first;
            for (int i = first; i > 0; i--)
            {
                int elapsed = (int)(ToNy(Time[i]).AddMinutes(-BarMin) - ses.StartTime).TotalMinutes;
                if (elapsed < ses.RangeMinutes)
                {
                    ses.OrHigh = Math.Max(ses.OrHigh, High[i]);
                    ses.OrLow = Math.Min(ses.OrLow, Low[i]);
                    ses.OrDone = elapsed + BarMin >= ses.RangeMinutes;
                }
                else if (ses.OrDone && (Close[i] > ses.OrHigh || Close[i] < ses.OrLow))
                {
                    // only with other settings: the first breakout is over, a later one is not traded
                    ses.OrbOver = true;
                    ses.Problem = ses.NoEntry = "the breakout came before the momentum trade was decided";
                    return;
                }
            }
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

        private void UpdateAsiaVolume(DateTime start)
        {
            int elapsed, length;
            if (!InWindow(start, AsiaStart, AsiaEnd, out elapsed, out length) || elapsed >= AsiaRangeMinutes)
                return;
            DateTime first = start.AddMinutes(-elapsed);
            if (first != volumeStart)
            {
                // a new evening: the one before joins the average
                if (rangeVolumeWhole)
                {
                    pastVolumes.Add(rangeVolume);
                    pastRanges.Add(rangeTop - rangeBottom);
                }
                if (pastVolumes.Count > AsiaVolumeDays)
                {
                    pastVolumes.RemoveAt(0);
                    pastRanges.RemoveAt(0);
                }
                volumeStart = first;
                rangeVolume = 0;
                rangeTop = High[0];
                rangeBottom = Low[0];
                rangeVolumeWhole = elapsed == 0;
            }
            rangeVolume += Volume[0];
            rangeTop = Math.Max(rangeTop, High[0]);
            rangeBottom = Math.Min(rangeBottom, Low[0]);
        }

        /// <summary>The price at the start of the session, whose first bar was so many bars ago, and TrendMinutes before it.
        /// False if one is missing.</summary>
        private bool FindTrend(SessionInfo x, int first)
        {
            DateTime begin = Time[first].AddMinutes(-BarMin), back = begin.AddMinutes(-x.TrendMinutes);
            int i = first + 1;
            if (i > CurrentBar || Time[i] < begin.AddMinutes(-MaxTrendGap))
                return false;
            x.TrendTo = Close[i];
            while (i < CurrentBar && Time[i] > back)
                i++;
            x.TrendFrom = Close[i];
            return Time[i] <= back && Time[i] >= back.AddMinutes(-MaxTrendGap);
        }

        /// <summary>The only side allowed by the direction before the start: 1 buy, -1 sell, 0 neither.</summary>
        private static int TrendSide(SessionInfo x)
        {
            return Math.Sign(Math.Round(x.TrendTo - x.TrendFrom, 6));
        }

        private static string TrendTime(SessionInfo x)
        {
            return x.StartTime.AddMinutes(-x.TrendMinutes).ToString("HH:mm");
        }

        /// <summary>For example "gold fell since 06:00".</summary>
        private static string TrendText(SessionInfo x)
        {
            int side = TrendSide(x);
            return "gold " + (side > 0 ? "rose" : side < 0 ? "fell" : "did not move") + " since " + TrendTime(x);
        }

        private void UpdateMorning(DateTime start)
        {
            DateTime day = TradingDay(start);
            if (day != nightDay)
            {
                nightDay = day;
                nightOpen = Open[0];
                nightBars = 0;
                nightWhole = start.Hour == 18;
            }
            nightBars++;

            int elapsed, length;
            if (!InWindow(start, 700, 1100, out elapsed, out length))
                return;
            if (day != morningDay)
            {
                // a new morning: the one before joins the average, unless bars were missing
                if (candleCount >= length / BarMin - 2)
                    pastCandles.Add(candleSum / candleCount);
                if (pastCandles.Count > MomentumDays)
                    pastCandles.RemoveAt(0);
                morningDay = day;
                candleSum = 0;
                candleCount = 0;
            }
            candleSum += High[0] - Low[0];
            candleCount++;
        }

        /// <summary>Why this session takes no breakout trade because of its range or volume, or null. Asked when the opening range is complete.</summary>
        private string RangeProblem(SessionInfo x)
        {
            if (x.MaxRange > 0 && x.OrHigh - x.OrLow > x.MaxRange + 1e-9)
                return "range " + Px(x.OrHigh - x.OrLow) + " points is over " + Px(x.MaxRange);
            double percent = x.Asia ? OrbMinRangePercent : NewYorkMinRangePercent;
            if (x.OrHigh - x.OrLow < Close[0] * percent / 100 - 1e-9)
                return "range " + Px(x.OrHigh - x.OrLow) + " points is too small, needs " + Px(Close[0] * percent / 100);
            // too few evenings on the chart: no average to compare with
            if (x.Asia && AsiaMaxRangeTimes > 0 && pastRanges.Count > 0 && pastRanges.Count >= Math.Min(MinVolumeDays, AsiaVolumeDays))
            {
                double times = (x.OrHigh - x.OrLow) / Math.Max(TickSize, pastRanges.Average());
                if (times > AsiaMaxRangeTimes)
                    return "range is " + times.ToString("0.0") + "x average, maximum " + AsiaMaxRangeTimes + "x";
            }
            if (x.Asia && AsiaMinVolume > 0)
            {
                if (pastVolumes.Count < Math.Min(MinVolumeDays, AsiaVolumeDays))
                    return "only " + pastVolumes.Count + " days of volume, load more days on the chart";
                double times = rangeVolume / Math.Max(1, pastVolumes.Average());
                if (times < AsiaMinVolume)
                    return "volume is only " + times.ToString("0.00") + "x average, needs " + AsiaMinVolume + "x";
            }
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
            else if (trade.State == TradeState.Open && (FlattenAtSessionEnd || trade.Momentum))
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
                if (!ses.OrbWatch)
                    StartBreakout();
                if (!ses.OrbOver && minute >= ses.OrderEnd)
                {
                    ses.OrbOver = true;
                    ses.NoEntry = "no candle closed outside the range by " + OrderEndTime();
                    Note(ses.Name + ": no close outside the range in time, no breakout trade");
                }
                if (!ses.OrbOver)
                {
                    // the first close outside the range sets the side
                    int dir = Close[0] > ses.OrHigh ? 1 : Close[0] < ses.OrLow ? -1 : 0;
                    if (dir != 0)
                    {
                        ses.OrbOver = true;         // one order a session
                        if (ses.Asia && AsiaSkipFirstCandle && minute == ses.RangeMinutes + BarMin)
                        {
                            ses.Problem = ses.NoEntry = "the first candle after the range already broke out";
                            Note(ses.Name + ": " + ses.Problem + ", no trade");
                        }
                        else if (ses.TrendMinutes > 0 && dir != TrendSide(ses))
                        {
                            ses.Problem = ses.NoEntry = SideName(dir) + " breakout, but " + TrendText(ses);
                            Note(ses.Name + ": " + ses.Problem + ", no trade");
                        }
                        else
                        {
                            ses.OrderMinute = minute;
                            PlaceBreakout(dir);
                        }
                    }
                    return;
                }
            }
            if (ses.Asia && AsiaMss)
                TryMssEntry();
        }

        /// <summary>The opening range is complete: wait for a close outside it, unless a range limit rules the breakout out.</summary>
        private void StartBreakout()
        {
            string problem = ses.Problem = ses.NoEntry = RangeProblem(ses);
            if (problem != null)
            {
                ses.OrbOver = true;
                Note(ses.Name + ": " + problem + ", no breakout trade");
                return;
            }
            ses.OrbWatch = true;
            Note(string.Format("{0}: range {1}-{2}, waiting for a close above to buy or below to sell", ses.Name, Px(ses.OrLow), Px(ses.OrHigh)));
        }

        private void TryMssEntry()
        {
            Setup s = ses.Setup;
            Zone z = s != null && s.Zones.Count > 0 ? s.Zones[0] : null;
            if (z == null || z.EndBar >= 0 || (s.Dir > 0 ? z.Entry >= Close[0] : z.Entry <= Close[0]))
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

        /// <summary>A candle closed outside the range: limit order at the range high (buy) / low (sell) for the pullback, or a market order.</summary>
        private void PlaceBreakout(int dir)
        {
            Trade t = NewTrade(dir);
            t.Orb = true;
            double size = ses.OrHigh - ses.OrLow;
            t.Entry = Instrument.MasterInstrument.RoundToTickSize(ses.Market ? Close[0] : dir > 0 ? ses.OrHigh : ses.OrLow);
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(OrbSizeToRange ? (dir > 0 ? ses.OrLow : ses.OrHigh)
                   : ses.StopPoints > 0 ? t.Entry - dir * ses.StopPoints : (ses.OrHigh + ses.OrLow) / 2);
            if (OrbSizeToRange)
                AddLeg(t, ses.Asia ? AsiaLots : OrbLots, t.Entry + dir * size * OrbTargetRanges);
            else
            {
                AddLeg(t, ses.Lots, t.Entry + dir * ses.Target1);
                AddLeg(t, ses.Lots, t.Entry + dir * ses.Target2);
            }
            CapStop(t);
            Note(string.Format("{0}: breakout {1} {2} {3} x{4}, stop {5}, target {6}", ses.Name, SideName(dir), ses.Market ? "market" : "limit",
                               Px(t.Entry), t.Legs.Sum(x => x.Quantity), Px(t.Stop), string.Join(" / ", t.Legs.Select(x => Px(x.Target)))));
            foreach (Leg leg in t.Legs)
            {
                if (t.Rejected)
                {
                    // the first lot was refused: do not send the second
                    leg.Ended = true;
                    DropIfUnfilled(t);
                    continue;
                }
                // distances from the real fill price; a stop at the range is a fixed price
                if (ses.StopPoints > 0 && !t.Capped) SetStopLoss(leg.Signal, CalculationMode.Ticks, Ticks(ses.StopPoints), false);
                else SetStopLoss(leg.Signal, CalculationMode.Price, t.Stop, false);
                SetProfitTarget(leg.Signal, CalculationMode.Ticks, Ticks((leg.Target - t.Entry) * dir));
                if (ses.Market && dir > 0) EnterLong(leg.Quantity, leg.Signal);
                else if (ses.Market) EnterShort(leg.Quantity, leg.Signal);
                else if (dir > 0) EnterLongLimit(0, true, leg.Quantity, t.Entry, leg.Signal);
                else EnterShortLimit(0, true, leg.Quantity, t.Entry, leg.Signal);
            }
        }

        /// <summary>At the momentum time: is there a side? After the wait: enter if price went further that way. One try a morning.</summary>
        private void TryMomentum(int sinceSignal)
        {
            int wait = MomentumWaitMinutes / BarMin * BarMin;
            string problem = null;
            if (ses.MomentumDir == 0)
            {
                problem = MomentumProblem();
                if (problem == null)
                {
                    ses.MomentumDir = Math.Sign(Close[0] - nightOpen);
                    ses.MomentumPrice = Close[0];
                    if (wait > 0)
                    {
                        Note(string.Format("{0}: {1} signal at {2}, waiting {3} minutes", ses.Name, SideName(ses.MomentumDir),
                                           Px(Close[0]), wait));
                        return;
                    }
                }
            }
            else if (sinceSignal < wait)
                return;
            else if (sinceSignal > wait)
                problem = "entry candle missing in the data";
            else if ((Close[0] - ses.MomentumPrice) * ses.MomentumDir <= 0)
                problem = "price did not go further " + (ses.MomentumDir > 0 ? "up" : "down") + " in " + wait + " minutes";
            if (problem == null && Position.MarketPosition != MarketPosition.Flat)
                problem = "a position is still open";
            if (problem != null)
            {
                ses.Done = true;
                ses.Passed = true;
                ses.DoneText = "no trade, " + problem;
                ses.NoEntry = problem;
                Note(ses.Name + ": " + ses.DoneText);
                return;
            }

            int dir = ses.MomentumDir;
            bool limit = ses.OrderMinutes > 0;
            ses.OrderMinute = sinceSignal + BarMin;
            Trade t = NewTrade(dir);
            t.Momentum = true;
            t.Entry = Close[0];
            double stop = MomentumStop * pastCandles.Average();
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(Close[0] - dir * stop);
            // from the normal stop, also if the daily loss limit moves the stop closer
            AddLeg(t, MomentumLots, MomentumTarget > 0 ? Close[0] + dir * stop * MomentumTarget : double.NaN);
            CapStop(t);
            Leg leg = t.Legs[0];
            Note(string.Format("{0}: {1} {8} {2} x{3}, stop {4}, {5}out at {6:00}:{7:00}", ses.Name, SideName(dir), Px(t.Entry),
                               leg.Quantity, Px(t.Stop), MomentumTarget > 0 ? "target " + Px(leg.Target) + ", " : "",
                               MomentumEnd / 100, MomentumEnd % 100, limit ? "limit" : "market"));
            SetStopLoss(leg.Signal, CalculationMode.Price, t.Stop, false);
            if (MomentumTarget > 0)
                SetProfitTarget(leg.Signal, CalculationMode.Ticks, Ticks((leg.Target - t.Entry) * dir));     // from the real fill
            if (limit && dir > 0) EnterLongLimit(0, true, leg.Quantity, t.Entry, leg.Signal);
            else if (limit) EnterShortLimit(0, true, leg.Quantity, t.Entry, leg.Signal);
            else if (dir > 0) EnterLong(leg.Quantity, leg.Signal);
            else EnterShort(leg.Quantity, leg.Signal);
        }

        /// <summary>Why there is no momentum signal on this bar, or null.</summary>
        private string MomentumProblem()
        {
            int back = MomentumConfirmMinutes / BarMin;
            int expected = ((Hm(MomentumTime) - 18 * 60 + 24 * 60) % (24 * 60)) / BarMin;
            double move = Close[0] - nightOpen;
            int dir = Math.Sign(move);
            if (pastCandles.Count < MomentumDays)
                return "only " + pastCandles.Count + " mornings of data, load more days on the chart";
            if (!nightWhole || nightBars < expected * 9 / 10 || CurrentBar < back
                || Time[0] - Time[back] != TimeSpan.FromMinutes(back * BarMin))
                return "overnight data missing";
            if (dir == 0 || Math.Abs(move) < MomentumMinMove * pastCandles.Average())
                return "gold moved only " + (Math.Abs(move) / pastCandles.Average()).ToString("0.0") + " average candles since 18:00, needs " + MomentumMinMove;
            if (back > 0 && (Close[0] - Close[back]) * dir <= 0)
                return "the last " + MomentumConfirmMinutes + " minutes went the other way";
            return null;
        }

        private double Ticks(double points)
        {
            return Math.Round(points / TickSize);
        }

        private void PlaceLimit(Setup s, Zone z, double risk, double reward, int quantity)
        {
            Trade t = NewTrade(s.Dir);
            t.Setup = s;
            t.Zone = z;
            t.Entry = z.Entry;
            t.Stop = Instrument.MasterInstrument.RoundToTickSize(z.Entry - s.Dir * risk);
            AddLeg(t, quantity, z.Entry + s.Dir * reward);
            CapStop(t);
            Leg leg = t.Legs[0];
            Note(string.Format("{0}: {1} limit {2} x{3} ({4}), stop {5}, target {6}", ses.Name, SideName(t.Dir), Px(t.Entry),
                               quantity, KindName(z.Kind), Px(t.Stop), Px(leg.Target)));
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
            leg.Signal = (t.Momentum ? (t.Dir > 0 ? MomentumLong : MomentumShort) : t.Dir > 0 ? LongSignal : ShortSignal)
                         + " " + (t.Legs.Count + 1);
            leg.Quantity = quantity;
            leg.Target = double.IsNaN(target) ? target : Instrument.MasterInstrument.RoundToTickSize(target);
            t.Legs.Add(leg);
        }

        private void ManageOrder(int minute)
        {
            // also when only some of the lots are filled: the rest is not filled later
            if (trade.Orb && minute >= (ses.OrderMinutes > 0 ? ses.OrderMinute + ses.OrderMinutes : ses.OrderEnd))
            {
                if (trade.State == TradeState.Working)
                    ses.NoEntry = SideName(trade.Dir) + " order" + At(trade.Entry) + " was not filled "
                                + (ses.OrderMinutes > 0 ? "in " + ses.OrderMinutes + " minutes" : "by " + OrderEndTime());
                CancelEntry("breakout not filled in time");
            }
            else if (trade.Momentum)
            {
                if (ses.OrderMinutes == 0 || minute < ses.OrderMinute + ses.OrderMinutes)
                    return;
                if (trade.State == TradeState.Working && !ses.Done)
                {
                    // one try a morning: the breakout does not take over after an order that was not filled
                    ses.Done = true;
                    ses.NoEntry = SideName(trade.Dir) + " order" + At(trade.Entry) + " was not filled in " + ses.OrderMinutes + " minutes";
                    ses.DoneText = "no trade, " + ses.NoEntry;
                    Note(ses.Name + ": " + ses.DoneText);
                }
                CancelEntry("not filled in time");
            }
            else if (!trade.Orb && trade.State == TradeState.Working && ses.Setup != trade.Setup)
                CancelEntry("MSS changed direction");
        }

        private string OrderEndTime()
        {
            return ses.StartTime.AddMinutes(ses.OrderEnd).ToString("H:mm");
        }

        private void CancelEntry(string why)
        {
            Trade t = trade;
            if (t.State == TradeState.Working && t.Session.NoEntry == null)
                t.Session.NoEntry = why;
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
                            ExitFill e = x.Exits.FirstOrDefault(y => y.Order == order);
                            if (e == null)
                                x.Exits.Add(e = new ExitFill { Order = order });
                            e.Quantity = Math.Min(filled, x.FilledQuantity);
                            e.Price = averageFillPrice;
                        }
                // an exit counts once it is completely filled: one lot of two at the target leaves the other open
                if (orderState == OrderState.Filled)
                    foreach (Leg x in t.Legs)
                        if (x.ExitKind == 0 && (x.Signal == order.FromEntrySignal || string.IsNullOrEmpty(order.FromEntrySignal)))
                        {
                            x.ExitKind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : 3;
                            x.ExitPrice = averageFillPrice;
                            Note(string.Format("{0}: {1} x{2} out at {3} ({4})", t.Session.Name, SideName(t.Dir), Math.Min(filled, x.FilledQuantity), Px(averageFillPrice),
                                               x.ExitKind == 1 ? "target" : x.ExitKind == 2 ? "stop" : "flat"));
                            Alarm(t.Session.Name + " " + SideName(t.Dir) + (x.ExitKind == 1 ? ": TP hit at " : x.ExitKind == 2 ? ": SL hit at " : ": trade closed at ")
                                  + Px(averageFillPrice), x.ExitKind == 1 ? "Alert2.wav" : x.ExitKind == 2 ? "Alert3.wav" : "Alert4.wav");
                        }
                // the rest of a partly filled entry, after the exit is noted: if it fills all the same, the trade is open again
                if (filled > 0 && trade == t)
                    CancelEntry("trade already closing");
                return;
            }
            leg.Order = order;
            if (filled > 0)
            {
                leg.Filled = true;
                if (filled > leg.FilledQuantity)
                    leg.ExitKind = 0;            // more lots filled just as the first ones went out: open again
                leg.FilledQuantity = filled;
                if (averageFillPrice > 0)
                    leg.FillPrice = averageFillPrice;     // a cancelled rest may come without a price
            }
            if (filled > 0 && t.State == TradeState.Working)
            {
                t.State = TradeState.Open;
                t.FillPending = true;
                t.Session.Done = true;
                t.Session.DoneText = "trade taken";
                t.Session.NoEntry = null;
                if (t.Momentum)
                {
                    foreach (Leg x in t.Legs)
                        x.Target += averageFillPrice - t.Entry;      // stays "no number" without a target
                    t.Entry = averageFillPrice;
                }
                if (t.Orb)
                {
                    // the breakout's targets, and a stop in points, are measured from the real fill
                    double slip = averageFillPrice - t.Entry;
                    t.Entry += slip;
                    if (t.Session.StopPoints > 0 && !t.Capped)
                        t.Stop += slip;
                    foreach (Leg x in t.Legs)
                        x.Target += slip;
                }
                Note(string.Format("{0}: {1} filled at {2}", t.Session.Name, SideName(t.Dir), Px(averageFillPrice)));
                Alarm(t.Session.Name + ": " + SideName(t.Dir) + " opened at " + Px(averageFillPrice) + ", SL " + Px(t.Stop)
                      + string.Concat(t.Legs.Where(x => !double.IsNaN(x.Target)).Select(x => ", TP " + Px(x.Target))), "Alert1.wav");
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
            if (t == null || !t.Orb || t.Legs.Count < 2 || t.BreakEven || !t.Session.BreakEven || t.Legs[0].ExitKind != 1)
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

        private void DrawAll(DateTime start, bool inSession, bool lastBar)
        {
            if (ShowNewYorkBox)
                DrawNewYorkBox(start);
            if (ShowNewYorkRange)
                DrawNewYorkRange(start);
            if (inSession)
                DrawSession(lastBar);
            if (trade != null && ShowTrades)
                DrawTrade(trade);
            else if (trade != null && trade.FillPending)
                trade.FillPending = false;
            if (ShowStatus && NearLastBar())
                DrawStatus(inSession);
        }

        /// <summary>The New York box has its own times and changes no trade.</summary>
        private void DrawNewYorkBox(DateTime start)
        {
            int elapsed, length;
            if (!InWindow(start, NewYorkBoxStart, NewYorkBoxEnd, out elapsed, out length))
                return;
            DateTime first = start.AddMinutes(-elapsed);
            if (first != boxStart)
            {
                boxStart = first;
                boxBar = CurrentBar;
                boxHigh = High[0];
                boxLow = Low[0];
            }
            boxHigh = Math.Max(boxHigh, High[0]);
            boxLow = Math.Min(boxLow, Low[0]);
            SessionBox("mgc_" + first.ToString("yyyyMMdd") + "_nybox", boxBar, boxHigh, boxLow, SessionColour);
        }

        /// <summary>New York opening range, 08:00-08:20. The breakout trades it, for the 8am trade it is only a mark.</summary>
        private void DrawNewYorkRange(DateTime start)
        {
            int elapsed, length;
            if (!InWindow(start, NewYorkStart, NewYorkBoxEnd, out elapsed, out length))
                return;
            int minutes = TradeNewYork ? NewYorkRangeMinutes : NewYorkMarkMinutes;
            DateTime first = start.AddMinutes(-elapsed);
            if (first != nyRangeStart)
            {
                if (elapsed > 0)
                    return;         // the first candle is missing: no range that day
                nyRangeStart = first;
                nyRangeBar = CurrentBar;
                nyRangeHigh = High[0];
                nyRangeLow = Low[0];
            }
            string k = "mgc_" + first.ToString("yyyyMMdd") + "_nyor";
            if (elapsed < minutes)
            {
                nyRangeHigh = Math.Max(nyRangeHigh, High[0]);
                nyRangeLow = Math.Min(nyRangeLow, Low[0]);
                Draw.Rectangle(this, k, false, Ago(nyRangeBar), nyRangeHigh, 0, nyRangeLow, Brushes.Transparent, RangeColour, ZoneOpacity);
            }
            int lead = Ago(nyRangeBar - 5);
            Segment(k + "h", lead, nyRangeHigh, 0, nyRangeHigh, RangeColour, DashStyleHelper.Solid);
            Segment(k + "l", lead, nyRangeLow, 0, nyRangeLow, RangeColour, DashStyleHelper.Solid);
            DrawLabel(k + "hT", "NY OR high" + At(nyRangeHigh), lead, nyRangeHigh, 1);
            DrawLabel(k + "rT", "NY OR " + first.ToString("H:mm") + "-" + first.AddMinutes(minutes).ToString("H:mm")
                      + (ShowPrices ? ", " + Px(nyRangeHigh - nyRangeLow) + " points" : ""), lead, nyRangeHigh, 2);
            DrawLabel(k + "lT", "NY OR low" + At(nyRangeLow), lead, nyRangeLow, -1);
        }

        private void SessionBox(string tag, int startBar, double high, double low, Brush colour)
        {
            Draw.Rectangle(this, tag, false, Ago(startBar), high, 0, low,
                           ShowBoxOutline ? Faded(colour) : Brushes.Transparent, colour, SessionBoxOpacity);
        }

        private void DrawSession(bool lastBar)
        {
            string k = ses.Tag;
            int a = Ago(ses.StartBar);
            Brush colour = ses.Asia ? AsiaColour : SessionColour;

            // session start / end
            if (ShowSessions && CurrentBar == ses.StartBar && ses.Before == null)
            {
                Draw.VerticalLine(this, k + "s", 0, Faded(colour), DashStyleHelper.Dash, LineWidth);
                DrawLabel(k + "sT", ses.Name + " start", 0, High[0], 4);
            }
            if (ShowSessions && lastBar)
            {
                Draw.VerticalLine(this, k + "e", 0, Faded(colour), DashStyleHelper.Dash, LineWidth);
                DrawLabel(k + "eT", ses.Name + " end", 0, High[0], 4);
            }

            // a box from the start to the end of the session, as high and low as its candles
            ses.High = Math.Max(ses.High, High[0]);
            ses.Low = Math.Min(ses.Low, Low[0]);
            if (ses.Before != null)
                ses.High = Math.Max(ses.High, ses.Before.High);
            if (ses.Asia && ShowAsiaBox)
                SessionBox(k + "box", ses.StartBar, ses.High, ses.Low, colour);

            // no trade: the reason above the middle of the session. With the MSS entry only at the end, it can still trade until then
            if (ShowNoEntry && ses.NoEntry != null && (!ses.Asia || !AsiaMss || ses.Done || lastBar))
            {
                string what = ses.Asia ? "Asia" : ses.Before != null ? "breakout" : ses.Passed && TradeNewYork ? MomentumClock() : "New York";
                DrawLabel(k + "no", "No " + what + " entry: " + ses.NoEntry, a / 2, ses.High, 2);
                ses.NoEntryDrawn = true;
            }
            else if (ses.NoEntryDrawn)
            {
                RemoveDrawObject(k + "no");         // the order filled after all
                ses.NoEntryDrawn = false;
            }
            // New York breakout: above it why there was no momentum trade, until the breakout fills
            if (ses.Before != null && ses.Before.NoEntryDrawn)
            {
                if (ses.Done && ses.NoEntry == null)
                {
                    RemoveDrawObject(ses.Before.Tag + "no");
                    ses.Before.NoEntryDrawn = false;
                }
                else
                    DrawLabel(ses.Before.Tag + "no", "No " + MomentumClock() + " entry: " + ses.Before.NoEntry, a / 2, ses.High, 3);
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
            if (ShowOpeningRange && ses.Asia && ses.OrHigh > ses.OrLow)
            {
                if (CurrentBar < ses.StartBar + ses.RangeMinutes / BarMin)
                    Draw.Rectangle(this, k + "or", false, a, ses.OrHigh, 0, ses.OrLow, Brushes.Transparent, RangeColour, ZoneOpacity);
                if (CurrentBar < ses.StartBar + ses.OrderEnd / BarMin)
                {
                    int lead = Ago(ses.StartBar - 5);
                    Segment(k + "orh", lead, ses.OrHigh, 0, ses.OrHigh, RangeColour, DashStyleHelper.Solid);
                    Segment(k + "orl", lead, ses.OrLow, 0, ses.OrLow, RangeColour, DashStyleHelper.Solid);
                    DrawLabel(k + "orhT", "OR high" + At(ses.OrHigh), lead, ses.OrHigh, 1);
                    // the distance from the high to the low, above the "OR high" label
                    if (ShowPrices)
                        DrawLabel(k + "orrT", "OR range " + Px(ses.OrHigh - ses.OrLow) + " points", lead, ses.OrHigh, 2);
                    string problem = ShowNoEntry ? null : ses.Problem;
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
            string where = t.Session.Asia ? "Asia " : "New York ";
            string en = where + (t.Dir > 0 ? "Buy" : "Sell") + At(t.Entry) + " (" + (t.Orb ? "OR breakout" : t.Momentum ? "momentum" : KindName(t.Zone.Kind)) + ")";
            string sl = where + "SL" + At(t.Stop) + (t.Capped ? " (" + t.CapName + ")" : "");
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
                if (double.IsNaN(leg.Target))
                    continue;                   // momentum with its target switched off
                int end = leg.ExitBar < 0 ? CurrentBar : leg.ExitBar;       // a target's line stops where that lot got out
                string tp = where + "TP" + (t.Legs.Count > 1 ? " " + (i + 1) : "") + At(leg.Target) + (leg.ExitKind == 1 ? "  hit" : "");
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
            string text = "MGC ICT opening range\n"
                        + (inSession ? ses.Name + ": " + StepText() : "Outside the sessions"
                           + (trade != null ? ", " + StepText() : "")) + "\nLast: " + lastNote;
            Draw.TextFixed(this, "mgc_status", text, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        private bool NearLastBar()
        {
            return State == State.Realtime || CurrentBar >= Bars.Count - 2;
        }

        /// <summary>The closed trades on this chart, also the ones replayed on its history, as plain text in the top right corner.</summary>
        private void DrawResults(DateTime day)
        {
            int wins = results.Count(x => x.Net > 0.01);
            string text = "Closed trades on this chart\n(profit after commission)"
                        + "\nToday: " + Dollars(NetSince(day))
                        + "\nThis week: " + Dollars(NetSince(day.AddDays(-(int)day.DayOfWeek)))
                        + "\nThis month: " + Dollars(NetSince(day.AddDays(1 - day.Day)))
                        + "\nWin rate: " + (results.Count == 0 ? "no trades yet" : (100.0 * wins / results.Count).ToString("0") + "% (" + wins + " of " + results.Count + ")");
            if (DailyLossLimit > 0)
                text += "\nCan still lose today: " + (LossLeft(day) < MinLossLeft * DailyLossLimit ? "nothing, done for the day" : "$" + LossLeft(day).ToString("0"));
            Draw.TextFixed(this, "mgc_results", text, TextPosition.TopRight, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        /// <summary>The time of the momentum order, for example "8:20".</summary>
        private string MomentumClock()
        {
            int t = Hhmm(Hm(MomentumTime) + MomentumWaitMinutes / BarMin * BarMin);
            return t / 100 + ":" + (t % 100).ToString("00");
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
            if (ses.Momentum)
                return SideName(ses.MomentumDir) + " signal at " + Px(ses.MomentumPrice) + ", waiting to enter";
            if (!ses.OrDone)
                return "building the opening range";
            if (!ses.OrbOver)
                return "waiting for a close outside the range"
                     + (ses.TrendMinutes == 0 ? "" : TrendSide(ses) == 0 ? ", no trade: " + TrendText(ses)
                        : ", only a " + SideName(TrendSide(ses)) + ": " + TrendText(ses));
            if (!ses.Asia || !AsiaMss)
                return "no breakout trade this session";
            if (ses.Setup == null)
                return "breakout over, waiting for the MSS";
            string mss = "MSS " + (ses.Setup.Dir > 0 ? "up" : "down") + (ses.SetupCount == 2 ? " (changed)" : "");
            if (ses.Setup.Zones.Count == 0)
                return mss + ", waiting for the first FVG";
            Zone first = ses.Setup.Zones[0];
            return mss + ", first zone " + (first.EndBar >= 0 ? "already used" : "at " + Px(first.Entry));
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

        private static int Hhmm(int minutes)
        {
            minutes = (minutes + 24 * 60) % (24 * 60);
            return minutes / 60 * 100 + minutes % 60;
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

        private static string Dollars(double d)
        {
            return (d < -0.5 ? "-$" : d > 0.5 ? "+$" : "$") + Math.Abs(d).ToString("0");
        }

        /// <summary>Sound and a line in the Alerts Log. Real time only: never for trades replayed on the chart's history.</summary>
        private void Alarm(string text, string sound)
        {
            if (SoundAlerts && State == State.Realtime)
                Alert("mgc_" + (++alertCount), Priority.High, "MGC bot: " + text, Core.Globals.InstallDir + @"\sounds\" + sound, 0,
                      Brushes.DimGray, Brushes.White);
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
        [Display(Name = "Trade New York breakout", Description = "The breakout of 3. New York, every morning. With the 8:20 entry on: only on mornings without an 8:20 order.", Order = 4, GroupName = "1. Sessions (New York time)")]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York 8:20 entry", Description = "On: one order at 08:20 in the direction of the night, settings in 3a. The New York breakout then only trades on mornings without it.", Order = 5, GroupName = "1. Sessions (New York time)")]
        public bool NewYorkMomentum { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York start", Description = "HHMM New York. The opening range starts here.", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int NewYorkStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York end", Description = "Open trades are closed here.", Order = 7, GroupName = "1. Sessions (New York time)")]
        public int NewYorkEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close the trade at session end", Description = "Off: the trade runs on to its stop or target.", Order = 8, GroupName = "1. Sessions (New York time)")]
        public bool FlattenAtSessionEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade on Sunday evening", Description = "Off: no trade in the Asia session that starts on Sunday, New York time.", Order = 9, GroupName = "1. Sessions (New York time)")]
        public bool TradeSunday { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade on Monday", Description = "Off: no trade in a session that starts on a Monday, New York time.", Order = 10, GroupName = "1. Sessions (New York time)")]
        public bool TradeMonday { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a winning trade", Description = "On: if the Asia trade made money, no trade in the New York session after it.", Order = 11, GroupName = "1. Sessions (New York time)")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Daily loss limit ($)", Description = "All lots together, 18:00 to 17:00, before commission. The stop is moved closer if it risks more than is left, and once it is used up there is no new trade that day. 0 = off.", Order = 12, GroupName = "1. Sessions (New York time)")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Max loss per Asia trade ($)", Description = "All lots together, before commission. The stop is moved closer if it risks more. 350 with 2 lots = 17.5 points. 0 = off.", Order = 13, GroupName = "1. Sessions (New York time)")]
        public double AsiaMaxTradeLoss { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Max loss per New York trade ($)", Description = "All lots together, before commission. The stop is moved closer if it risks more, also when an earlier trade that day made money. 250 with 1 lot = 25 points. 0 = off.", Order = 14, GroupName = "1. Sessions (New York time)")]
        public double MaxTradeLoss { get; set; }

        // ---------- Breakout, both sessions ----------
        [NinjaScriptProperty]
        [Display(Name = "Size stop and target to the range", Description = "On: stop at the other side of the opening range, one target, no breakeven. Off: the stops and two targets in groups 2 and 3.", Order = 1, GroupName = "1b. Breakout, both sessions")]
        public bool OrbSizeToRange { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 20)]
        [Display(Name = "Target (x range size)", Description = "1 = the target is as far from the entry as the range is high.", Order = 2, GroupName = "1b. Breakout, both sessions")]
        public double OrbTargetRanges { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Asia: lots", Description = "Used when the stop and target are sized to the range. More lots need a higher Max loss per Asia trade, or the stop gets tighter.", Order = 3, GroupName = "1b. Breakout, both sessions")]
        public int AsiaLots { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "New York breakout: lots", Description = "Used when the stop and target are sized to the range. The 8:20 trade has its own in 3a.", Order = 4, GroupName = "1b. Breakout, both sessions")]
        public int OrbLots { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10)]
        [Display(Name = "Asia: min opening range (% of price)", Description = "Smaller range: no breakout trade. 0.4 = 16 points at 4000. 0 = off. New York has its own in 3. New York.", Order = 5, GroupName = "1b. Breakout, both sessions")]
        public double OrbMinRangePercent { get; set; }

        // ---------- Asia ----------
        [NinjaScriptProperty]
        [Range(5, 180)]
        [Display(Name = "Opening range (minutes)", Description = "In steps of 5. 30 = 20:00-20:30.", Order = 1, GroupName = "2. Asia")]
        public int AsiaRangeMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(5, 180)]
        [Display(Name = "Breakout order works for (minutes)", Description = "After the opening range. 60 = 20:30-21:30, 45 = 20:30-21:15.", Order = 2, GroupName = "2. Asia")]
        public int AsiaOrderMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Max opening range (points)", Description = "Bigger range: no breakout trade. 0 = no limit.", Order = 3, GroupName = "2. Asia")]
        public double AsiaMaxRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Max opening range (x average)", Description = "Against the average range of the evenings before, so it grows and shrinks with the market. Bigger: no breakout trade. 0 = no limit.", Order = 3, GroupName = "2. Asia")]
        public double AsiaMaxRangeTimes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Min volume (x average)", Description = "Volume of the opening range against its average on the evenings before. Less: no breakout trade. 0 = off (volume is not used).", Order = 3, GroupName = "2. Asia")]
        public double AsiaMinVolume { get; set; }

        [NinjaScriptProperty]
        [Range(1, 250)]
        [Display(Name = "Average over (evenings)", Description = "For the maximum range, and for the volume check if it is on. Load at least 1.5 times as many days on the chart.", Order = 3, GroupName = "2. Asia")]
        public int AsiaVolumeDays { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Skip breakouts on the first candle", Description = "On: no breakout trade that evening if the first 5-minute candle after the range already closes outside it.", Order = 3, GroupName = "2. Asia")]
        public bool AsiaSkipFirstCandle { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Breakout: lots per target", Description = "Fixed stops only. Two targets, so 1 means 2 lots.", Order = 4, GroupName = "2. Asia")]
        public int AsiaLotsPerTarget { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Breakout: stop (points)", Description = "Fixed stops only.", Order = 5, GroupName = "2. Asia")]
        public double AsiaOrbStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Breakout: target 1 (points)", Description = "Fixed stops only.", Order = 6, GroupName = "2. Asia")]
        public double AsiaOrbTarget1 { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Breakout: target 2 (points)", Description = "Fixed stops only.", Order = 7, GroupName = "2. Asia")]
        public double AsiaOrbTarget2 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breakout: stop to breakeven after target 1", Description = "Fixed stops only.", Order = 8, GroupName = "2. Asia")]
        public bool AsiaBreakEven { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use the MSS entry", Description = "If the breakout gave no trade: limit order on the first FVG / breaker of the MSS.", Order = 8, GroupName = "2. Asia")]
        public bool AsiaMss { get; set; }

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

        // ---------- New York 8:20 entry ----------
        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Signal time", Description = "HHMM New York. The side is decided here; the order follows after the wait.", Order = 2, GroupName = "3a. New York 8:20 entry")]
        public int MomentumTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Close the trade at", Description = "HHMM New York.", Order = 3, GroupName = "3a. New York 8:20 entry")]
        public int MomentumEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Min move since 18:00 (average candles)", Description = "Average candle: the 5-minute bars 07:00-11:00 of the last mornings.", Order = 4, GroupName = "3a. New York 8:20 entry")]
        public double MomentumMinMove { get; set; }

        [NinjaScriptProperty]
        [Range(0, 600)]
        [Display(Name = "Last minutes must agree", Description = "Price has to move the same way over these last minutes. In steps of 5. 0 = off.", Order = 5, GroupName = "3a. New York 8:20 entry")]
        public int MomentumConfirmMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 120)]
        [Display(Name = "Wait before entry (minutes)", Description = "Enter this long after the signal, and only if price went further that way. In steps of 5. 0 = enter at the signal.", Order = 6, GroupName = "3a. New York 8:20 entry")]
        public int MomentumWaitMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 120)]
        [Display(Name = "Cancel the limit order after (minutes)", Description = "The limit order is placed at the price of the entry time. Not filled within this time: cancelled, no New York trade that day. 0 = market order instead.", Order = 6, GroupName = "3a. New York 8:20 entry")]
        public int MomentumOrderMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 100)]
        [Display(Name = "Stop (average candles)", Order = 7, GroupName = "3a. New York 8:20 entry")]
        public double MomentumStop { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Target (x stop)", Description = "Times the normal stop distance, also when the daily loss limit moves the stop closer. 0 = no target, the trade runs to the closing time.", Order = 8, GroupName = "3a. New York 8:20 entry")]
        public double MomentumTarget { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Average candle (mornings)", Order = 9, GroupName = "3a. New York 8:20 entry")]
        public int MomentumDays { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Lots", Order = 10, GroupName = "3a. New York 8:20 entry")]
        public int MomentumLots { get; set; }

        // ---------- New York ----------
        [NinjaScriptProperty]
        [Range(5, 180)]
        [Display(Name = "Opening range (minutes)", Description = "From the New York start, in steps of 5. 20 = 08:00-08:20.", Order = 1, GroupName = "3. New York")]
        public int NewYorkRangeMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "No entry after", Description = "HHMM New York. A close outside the range has to come before this: 845 = the candle closing at 08:40 is the last one.", Order = 2, GroupName = "3. New York")]
        public int NewYorkOrderEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 180)]
        [Display(Name = "Cancel the limit order after (minutes)", Description = "From the time the order was sent, in steps of 5. 0 = at \"No entry after\".", Order = 2, GroupName = "3. New York")]
        public int NewYorkOrderMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 480)]
        [Display(Name = "Only with the direction of the last (minutes)", Description = "120 = from 06:00 to 08:00: if gold rose only a buy breakout is traded, if it fell only a sell. In steps of 5. 0 = off, both sides.", Order = 2, GroupName = "3. New York")]
        public int NewYorkTrendMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10)]
        [Display(Name = "Min opening range (% of price)", Description = "Smaller range: no trade. 0.2 = 8 points at 4000. 0 = off.", Order = 2, GroupName = "3. New York")]
        public double NewYorkMinRangePercent { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Enter at the close (market order)", Description = "On: market order after the 5-minute close outside the range. Off: limit order at the range edge, on the pullback.", Order = 2, GroupName = "3. New York")]
        public bool NewYorkMarketEntry { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Max opening range (points)", Description = "Bigger range: no New York trade. 0 = no limit.", Order = 3, GroupName = "3. New York")]
        public double NewYorkMaxRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Lots per target", Description = "Fixed stops only. Two targets, so 1 means 2 lots.", Order = 4, GroupName = "3. New York")]
        public int NewYorkLotsPerTarget { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Target 1 (points)", Description = "Fixed stops only.", Order = 5, GroupName = "3. New York")]
        public double NewYorkTarget1 { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Target 2 (points)", Description = "Fixed stops only.", Order = 6, GroupName = "3. New York")]
        public double NewYorkTarget2 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop to breakeven after target 1", Description = "Fixed stops only.", Order = 7, GroupName = "3. New York")]
        public bool NewYorkBreakEven { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "No trade if the Asia range is over (points)", Description = "High to low of the whole Asia session before it. 0 = off.", Order = 8, GroupName = "3. New York")]
        public double NewYorkMaxAsiaRange { get; set; }

        // ---------- Setup ----------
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

        [Display(Name = "Show Asia session box", Description = "Box around the whole Asia session, from its high to its low. Colour: Asia session.", Order = 4, GroupName = "6. Display")]
        public bool ShowAsiaBox { get; set; }

        [Display(Name = "Show New York session box", Description = "From the high to the low between the two times below. Colour: New York session.", Order = 4, GroupName = "6. Display")]
        public bool ShowNewYorkBox { get; set; }

        [Range(0, 2400)]
        [Display(Name = "New York box: start (hhmm, New York time)", Description = "Drawing only. The trade has its own times in 3a.", Order = 4, GroupName = "6. Display")]
        public int NewYorkBoxStart { get; set; }

        [Range(0, 2400)]
        [Display(Name = "New York box: end (hhmm, New York time)", Description = "Drawing only. The trade has its own times in 3a.", Order = 4, GroupName = "6. Display")]
        public int NewYorkBoxEnd { get; set; }

        [Display(Name = "Show New York opening range", Description = "The range of the New York breakout. For the 8:20 entry it is only a mark.", Order = 5, GroupName = "6. Display")]
        public bool ShowNewYorkRange { get; set; }

        [Range(5, 120)]
        [Display(Name = "New York opening range mark (minutes)", Description = "Only if the breakout is off. The breakout uses its own opening range from 3. New York.", Order = 5, GroupName = "6. Display")]
        public int NewYorkMarkMinutes { get; set; }

        [Display(Name = "Outline around the session boxes", Order = 4, GroupName = "6. Display")]
        public bool ShowBoxOutline { get; set; }

        [Display(Name = "Show Asia opening range", Order = 5, GroupName = "6. Display")]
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

        [Display(Name = "Show why there is no entry", Description = "A label above the session with the reason when the bot takes no trade.", Order = 10, GroupName = "6. Display")]
        public bool ShowNoEntry { get; set; }

        [Display(Name = "Show status note", Order = 11, GroupName = "6. Display")]
        public bool ShowStatus { get; set; }

        [Display(Name = "Show results box", Description = "Top right: closed trades on this chart, also the ones replayed on its history. Not your account.", Order = 19, GroupName = "6. Display")]
        public bool ShowResults { get; set; }

        [Range(0, 1000)]
        [Display(Name = "Commission per lot, buy and sell ($)", Description = "All fees of one lot, in and out together. Only for the results box: it does not change a trade.", Order = 20, GroupName = "6. Display")]
        public double CommissionPerLot { get; set; }

        [Display(Name = "Sound alerts", Description = "Trade opened, TP or SL hit, closed by time, daily loss limit reached. Real time only, also written to the Alerts Log.", Order = 21, GroupName = "6. Display")]
        public bool SoundAlerts { get; set; }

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
        [Display(Name = "Session box opacity (%)", Order = 15, GroupName = "6. Display")]
        public int SessionBoxOpacity { get; set; }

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
        [Display(Name = "Asia session", Description = "Box and start / end lines.", Order = 1, GroupName = "7. Colours")]
        public Brush AsiaColour { get; set; }

        [Browsable(false)]
        public string AsiaColourText
        {
            get { return Serialize.BrushToString(AsiaColour); }
            set { AsiaColour = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "New York session", Description = "Box and start / end lines.", Order = 2, GroupName = "7. Colours")]
        public Brush SessionColour { get; set; }

        [Browsable(false)]
        public string SessionColourText
        {
            get { return Serialize.BrushToString(SessionColour); }
            set { SessionColour = Serialize.StringToBrush(value); }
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
