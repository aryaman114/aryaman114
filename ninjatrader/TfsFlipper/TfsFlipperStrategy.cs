// =====================================================================================
//  TfsFlipperStrategy  -  NinjaTrader 8 strategy
//  Setup C (10:00-12:00 range reversal) + the two TFS entry models
//
//  Setup C is copied from MNQICTLiquiditySweepAryaV2 (all times New York):
//    Range   : built live from 10:00 to 12:00. The first range candle starts both sides; from
//              then on the SELL side follows every new range high and the BUY side every new
//              range low (that high / low is the sweep extreme).
//    MSS     : a 1-minute candle closes through the last swing (2 candles before and after)
//              that formed before the sweep extreme: below a swing low for a sell, above a
//              swing high for a buy. A new extreme restarts the setup from the MSS step.
//    Entry   : one of the two entry models from the TFS PDF (p.49-50) in the same direction,
//              confirmed after the sweep extreme:
//                a) Inversion + CISD : an opposite FVG is closed through (IFVG) and a CISD
//                                      prints within "Confluence window" bars of it.
//                b) CISD + Breaker   : a CISD prints, then a candle closes through the breaker
//                                      (the continuous opposite-close candles before the run).
//              Limit order at the edge of the IFVG / breaker, working only 10:10:00-11:00:00
//              (nothing fills before 10:10). If price reaches the entry before 10:10, that entry
//              is not taken late: wait for a new entry model. No entry model within 20 bars of
//              the MSS -> that side is done for the day.
//    Exit    : every trade is 2 lots with the same entry and the same stop.
//                lot 1 : target = 35 points.
//                lot 2 : target = the opposite end of the CRT range (the 10:00 range): the range
//                        low for a sell, the range high for a buy, as it stands when the order
//                        fills. It follows the live range until the fill, then stays fixed.
//              Stop = the sweep low (buy) / sweep high (sell) if it is within 100 points of the
//              entry, otherwise 100 points from the entry. When lot 1 hits its target, lot 2's
//              stop moves to its entry price. Flat at 11:59.
//    Rules   : max 2 trades a day (2 lots = one trade). After a trade closes, that side waits for a new range high /
//              low (a new sweep) before it can trade again. One direction at a time; an order is
//              cancelled if price runs 100 points from the entry before it fills, and not sent if
//              price is already through its stop.
//
//  Chart  : draws the range, each side's sweep, the MSS, the CISD and IFVG / breaker, the entry,
//           stop and both targets (solid 1-pixel lines, price written on the line, "hit" when hit),
//           the fill, the 10:10 / 11:00 / 11:59 lines and a status note with no background
//           ("Show drawings"). All lines are 1 pixel wide.
//
//  Run it on a 1-minute MNQ chart. Bar times are converted to New York time, so your PC time
//  zone does not matter.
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
    public enum TfsEntryModel
    {
        Both,           // take whichever of the two models confirms
        InversionCisd,  // IFVG + CISD only
        CisdBreaker     // CISD + breaker only
    }

    public class TfsFlipperStrategy : Strategy
    {
        #region Private types and fields

        // one entry signal per lot, so each lot has its own target: [0] = 35 points, [1] = CRT opposite end
        private static readonly string[] LongSignals  = { "TFS C Long 1", "TFS C Long 2" };
        private static readonly string[] ShortSignals = { "TFS C Short 1", "TFS C Short 2" };
        private const string FlattenName = "TFS C flatten ";

        // Setup C states (as in MNQICTLiquiditySweepAryaV2)
        private const int WS = 0;   // waiting for the range to start
        private const int WM = 1;   // sweep running, waiting for the MSS
        private const int SZ = 2;   // MSS done, waiting for an entry model
        private const int RD = 3;   // order ready / working
        private const int IT = 4;   // in the trade
        private const int DN = 5;   // done for the day
        private const int WR = 6;   // traded; waiting for a new range high / low to start again

        private class EntryFvg
        {
            public double Top, Bottom;
            public int Dir;               // +1 bullish FVG, -1 bearish FVG
            public int CreatedBar;
            public int InvertedBar = -1;  // bar that closed through it (it became an IFVG)
        }

        /// <summary>
        /// Change in State of Delivery. Bearish delivery = a run of consecutive down-close candles
        /// that makes a new low; a bullish CISD is the first close above the open of the first
        /// candle of that run. Bearish CISD is the mirror image.
        /// </summary>
        private class CisdTracker
        {
            public int Lookback;
            private bool inDown, downNewLow;
            private double downOpen;
            private int downStart;
            private bool inUp, upNewHigh;
            private double upOpen;
            private int upStart;
            public double BullLevel = double.NaN;
            public int BullRunStart;
            public double BearLevel = double.NaN;
            public int BearRunStart;
            public double FiredLevel;
            public int FiredRunStart;

            /// <returns>+1 bullish CISD on this bar, -1 bearish CISD, 0 none.</returns>
            public int Update(int bar, double o, double h, double l, double c, double prevLowest, double prevHighest)
            {
                int signal = 0;
                if (!double.IsNaN(BullLevel) && c > BullLevel)
                {
                    signal = 1; FiredLevel = BullLevel; FiredRunStart = BullRunStart; BullLevel = double.NaN;
                }
                else if (!double.IsNaN(BearLevel) && c < BearLevel)
                {
                    signal = -1; FiredLevel = BearLevel; FiredRunStart = BearRunStart; BearLevel = double.NaN;
                }
                if (c < o)
                {
                    if (!inDown) { inDown = true; downOpen = o; downStart = bar; downNewLow = false; }
                    if (l < prevLowest) downNewLow = true;
                    if (downNewLow) { BullLevel = downOpen; BullRunStart = downStart; }
                    inUp = false;
                }
                else if (c > o)
                {
                    if (!inUp) { inUp = true; upOpen = o; upStart = bar; upNewHigh = false; }
                    if (h > prevHighest) upNewHigh = true;
                    if (upNewHigh) { BearLevel = upOpen; BearRunStart = upStart; }
                    inDown = false;
                }
                return signal;
            }
        }

        /// <summary>Entry-model progress for one direction.</summary>
        private class ModelState
        {
            public int CisdBar = -1;
            public int IfvgBar = -1;
            public EntryFvg Ifvg;
            public bool HasBreaker;
            public double BreakerTop, BreakerBottom;
            public int BreakerBar = -1;
            public int BreakerFirst = -1;     // first candle of the breaker
            public int CisdRunStart = -1;     // run the latest CISD flipped (for drawing)
            public double CisdLevel;
            // the latest confirmed entry model
            public int ModelBar = -1;
            public string ModelName;
            public double ZoneTop, ZoneBottom, Edge;
            public int ZoneStart = -1, ModelCisdRun = -1, ModelCisdBar = -1;
            public double ModelCisdLevel;
        }

        /// <summary>A confirmed 1-minute swing (fractal).</summary>
        private class Swing
        {
            public int Bar;       // bar of the swing candle
            public int Conf;      // bar on which it was confirmed
            public double Price;
        }

        /// <summary>One side of Setup C (sell or buy).</summary>
        private class Side
        {
            public int Dir;                   // -1 sell, +1 buy
            public string Name;
            public int State = WS;
            public double Ext;                // sweep extreme
            public int ExtBar = -1;
            public int MssBar = -1;
            public double MssLevel;
            public double Entry, Stop;
            public double Target1;            // lot 1: fixed points
            public double Target2;            // lot 2: opposite end of the CRT range
            public double CancelAt;           // an unfilled order is cancelled if price runs this far
            public int[] ExitKind = new int[2];   // per lot: 0 open, 1 target, 2 stop, 3 flattened
            public double FlatPrice;
            public bool StopMoved;            // lot 2's stop is at its entry price (lot 1 hit its target)
            public double ZoneTop, ZoneBottom;
            public string Model;
            public double RearmLevel;         // range high / low when its last trade closed
            public ModelState M = new ModelState();
            // drawing
            public int SwingBar = -1;         // swing the MSS broke
            public int ReadyBar = -1;         // bar the entry / stop / target were worked out
            public int PricedBar = -1;        // bar the order was sent (entry / stop / target lines start here)
            public int TradeNo;               // trades taken by this side today (keeps each trade's drawings)
            public int ZoneStart = -1, CisdRun = -1, CisdBar = -1;
            public double CisdLevel;
            public bool FillPending, ClosePending;
            public string CloseKey;
        }

        private TimeZoneInfo nyTz;
        private CisdTracker cisd;
        private readonly List<EntryFvg> fvgs = new List<EntryFvg>();
        private readonly List<EntryFvg> invertedThisBar = new List<EntryFvg>();
        private readonly List<Swing> swingHighs = new List<Swing>();
        private readonly List<Swing> swingLows = new List<Swing>();
        private Side sell, buy;
        private double cHi, cLo;
        private DateTime curDate = DateTime.MinValue;
        private int tradesToday;
        private Side working;                 // side whose entry order is working
        private readonly Order[] entryOrders = new Order[2];   // working entry order of each lot
        private readonly bool[] lotFilled = new bool[2];
        private double lot2FillPrice;
        // drawing
        private string dayKey = "";
        private int rangeStartBar = -1;
        private Brush textBrush;
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";
        private int lastCloseMin;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "Setup C (10:00-12:00 range reversal: sweep, 1-minute MSS) with the two TFS entry models "
                            + "(Inversion + CISD, CISD + Breaker). 2 lots: one to 35 pts, one to the opposite end of the CRT range. "
                            + "Stop = sweep extreme max 100 pts, flat 11:59.";
                Name = "TfsFlipperStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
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
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // Setup C
                RangeStart = 1000;
                RangeEnd = 1200;
                EntryStart = 1010;
                EntryEnd = 1100;
                FlattenTime = 1159;
                Lot1TargetPoints = 35;
                MoveLot2StopToEntry = true;
                MaxStopPoints = 100;
                StopBufferTicks = 0;
                ContractsPerLot = 1;
                SwingStrength = 2;
                EntrySearchBars = 20;
                CancelIfRunsAway = true;
                RunAwayPoints = 100;
                MaxTradesPerDay = 2;

                // Entry models
                EntryModel = TfsEntryModel.Both;
                CisdLookback = 10;
                ConfluenceBars = 3;
                FvgLookbackBars = 20;
                MinFvgTicks = 2;
                BreakerContinuousCandles = true;
                MaxBreakerCandles = 10;

                PrintEvents = true;
                ShowDrawings = true;
                BoxOpacity = 30;
                LabelTextSize = 9;
                StatusTextSize = 10;
            }
            else if (State == State.Configure)
            {
                // both lots must be accepted (one entry per signal name), whatever a saved template says
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
            }
            else if (State == State.Realtime)
            {
                for (int i = 0; i < 2; i++)
                    if (entryOrders[i] != null)
                        entryOrders[i] = GetRealtimeOrder(entryOrders[i]);
            }
            else if (State == State.Historical)
            {
                // labels in the chart's own text colour (readable on dark and light charts)
                if (ChartControl != null)
                    textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.DataLoaded)
            {
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch (Exception) { nyTz = Core.Globals.GeneralOptions.TimeZoneInfo; }
                cisd = new CisdTracker();
                cisd.Lookback = CisdLookback;
                labelFont = new SimpleFont("Arial", LabelTextSize);
                statusFont = new SimpleFont("Arial", StatusTextSize);
                sell = new Side(); sell.Dir = -1; sell.Name = "C sell";
                buy = new Side(); buy.Dir = 1; buy.Name = "C buy";
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || CurrentBar < 2 * SwingStrength + 3)
                return;

            DateTime ny = ToNy(Time[0]);
            int startMin = MinuteOfDay(ny.AddMinutes(-BarMinutes()));   // bar START time (minutes after midnight)
            int closeMin = MinuteOfDay(ny);
            lastCloseMin = closeMin;
            NewDayCheck(ny.AddMinutes(-BarMinutes()).Date);

            UpdateSwings();
            UpdateFvgs();
            int signal = cisd.Update(CurrentBar, Open[0], High[0], Low[0], Close[0], LowestLow(CisdLookback), HighestHigh(CisdLookback));
            UpdateModel(-1, sell.M, signal);
            UpdateModel(1, buy.M, signal);

            // range 10:00-12:00, built live
            if (startMin >= Hm(RangeStart) && startMin < Hm(RangeEnd))
            {
                cHi = Math.Max(cHi, High[0]);
                cLo = Math.Min(cLo, Low[0]);
                StartSide(sell, High[0]);
                StartSide(buy, Low[0]);
            }

            Step(sell, startMin, closeMin);
            Step(buy, startMin, closeMin);
            ManageOrders(closeMin);

            if (closeMin >= Hm(FlattenTime) && closeMin < Hm(FlattenTime) + 60 && Position.MarketPosition != MarketPosition.Flat)
            {
                for (int i = 0; i < 2; i++)
                {
                    if (Position.MarketPosition == MarketPosition.Long) ExitLong(FlattenName + (i + 1), LongSignals[i]);
                    else if (Position.MarketPosition == MarketPosition.Short) ExitShort(FlattenName + (i + 1), ShortSignals[i]);
                }
                Note("flat at " + HhmmText(FlattenTime));
            }

            if (ShowDrawings)
                DrawAll(startMin, closeMin);
        }

        #region Setup C

        private void NewDayCheck(DateTime date)
        {
            if (date == curDate)
                return;
            curDate = date;
            dayKey = date.ToString("yyyyMMdd");
            rangeStartBar = -1;
            cHi = double.MinValue;
            cLo = double.MaxValue;
            tradesToday = 0;
            foreach (Side s in new[] { sell, buy })
            {
                s.State = WS;
                s.ExtBar = -1;
                s.MssBar = -1;
                s.TradeNo = 0;
                s.ReadyBar = -1;
                s.PricedBar = -1;
                s.FillPending = false;
                s.ClosePending = false;
                ClearModel(s.M);
            }
        }

        /// <summary>The first candle of the range starts both sides (the extreme = its high / low).</summary>
        private void StartSide(Side s, double ext)
        {
            if (s.State != WS)
                return;
            if (rangeStartBar < 0)
                rangeStartBar = CurrentBar;
            s.State = WM;
            s.Ext = ext;
            s.ExtBar = CurrentBar;
            Note(s.Name + ": range started, sweep extreme " + ext);
        }

        private void Step(Side s, int startMin, int closeMin)
        {
            if (s.State == WR)
            {
                // after a trade: start again only from a new range high (sell) / low (buy)
                if (closeMin >= Hm(EntryEnd))
                {
                    Finish(s, "entry window over");
                    return;
                }
                bool newExtreme = s.Dir < 0 ? High[0] > s.RearmLevel : Low[0] < s.RearmLevel;
                if (!newExtreme || startMin >= Hm(RangeEnd))
                    return;
                s.State = WM;
                s.Ext = s.Dir < 0 ? High[0] : Low[0];
                s.ExtBar = CurrentBar;
                s.MssBar = -1;
                Note(s.Name + ": new extreme after the trade, back to the MSS step");
            }
            // one lot filled, the other still waiting: the rest of the entry also ends at 11:00
            if (s.State == IT && working == s && closeMin >= Hm(EntryEnd))
                CancelEntries(s, "entry window over");
            if (s.State == WS || s.State == IT || s.State == DN)
                return;

            // orders work from 10:10:00 to 11:00:00: at 11:00 an unfilled order is cancelled
            if (closeMin >= Hm(EntryEnd) && s.State <= RD)
            {
                CancelSide(s, "entry window over");
                RemoveDrawings(s, false);
                Finish(s, "entry window over");
                return;
            }

            // price beyond the extreme: the sweep is still running -> back to the MSS step
            bool beyond = s.Dir < 0 ? High[0] > s.Ext : Low[0] < s.Ext;
            if (beyond && startMin < Hm(RangeEnd))
            {
                if (s.State == SZ || s.State == RD)
                {
                    CancelSide(s, "new range " + (s.Dir < 0 ? "high" : "low"));
                    Note(s.Name + ": new extreme, back to the MSS step");
                    RemoveDrawings(s, true);
                }
                s.State = WM;
                s.Ext = s.Dir < 0 ? High[0] : Low[0];
                s.ExtBar = CurrentBar;
                s.MssBar = -1;
            }

            if (s.State == WM)
            {
                Swing rf = LatestSwing(s.Dir < 0 ? swingLows : swingHighs, s.ExtBar);
                bool broke = rf != null && (s.Dir < 0 ? Close[0] < rf.Price : Close[0] > rf.Price);
                if (!broke)
                    return;
                s.MssBar = CurrentBar;
                s.MssLevel = rf.Price;
                s.SwingBar = rf.Bar;
                s.State = SZ;
                Note(s.Name + ": MSS close " + Close[0] + " through swing " + rf.Price);
            }

            if (s.State == SZ)
            {
                ModelState m = s.M;
                if (m.ModelBar >= s.ExtBar && PriceSetup(s))
                    return;
                if (CurrentBar - s.MssBar >= EntrySearchBars)
                    Finish(s, "no entry model within " + EntrySearchBars + " bars of the MSS");
                return;
            }

            if (s.State == RD)
            {
                bool ranAway = s.Dir < 0 ? Low[0] <= s.CancelAt : High[0] >= s.CancelAt;
                bool zoneBroken = s.Dir < 0 ? Close[0] > s.ZoneTop : Close[0] < s.ZoneBottom;
                if (CancelIfRunsAway && ranAway)
                {
                    string why = "price ran " + RunAwayPoints + " points before entry";
                    CancelSide(s, why);
                    RemoveDrawings(s, false);
                    Finish(s, why);
                }
                else if (zoneBroken)
                {
                    CancelSide(s, s.Model + " zone closed through");
                    Note(s.Name + ": " + s.Model + " zone closed through, waiting for a new entry model");
                    RemoveDrawings(s, false);
                    ClearModel(s.M);
                    s.State = SZ;
                }
                else if (closeMin <= Hm(EntryStart) && CurrentBar > s.ReadyBar
                         && (s.Dir < 0 ? High[0] >= s.Entry : Low[0] <= s.Entry))
                {
                    // no entry before 10:10: price came back to the entry before the orders start,
                    // so this entry is not taken late; wait for a new entry model
                    Note(s.Name + ": entry " + Px(s.Entry) + " reached before " + HhmmText(EntryStart)
                         + " - not taken, waiting for a new entry model");
                    RemoveDrawings(s, false);
                    ClearModel(s.M);
                    s.State = SZ;
                }
            }
        }

        /// <summary>Price the trade from the latest entry model: entry at the zone edge, stop and targets.</summary>
        private bool PriceSetup(Side s)
        {
            ModelState m = s.M;
            int sgn = s.Dir;
            double entry = Instrument.MasterInstrument.RoundToTickSize(m.Edge);
            double swingStop = s.Ext - sgn * StopBufferTicks * TickSize;
            double risk = (entry - swingStop) * sgn;
            if (risk <= 0)
                return false;   // no room between the zone and the extreme
            double stop = risk > MaxStopPoints ? entry - sgn * MaxStopPoints : swingStop;
            double ticks = stop / TickSize;
            stop = (sgn > 0 ? Math.Floor(ticks + 1e-9) : Math.Ceiling(ticks - 1e-9)) * TickSize;
            s.Entry = entry;
            s.Stop = Instrument.MasterInstrument.RoundToTickSize(stop);
            s.Target1 = Instrument.MasterInstrument.RoundToTickSize(entry + sgn * Lot1TargetPoints);
            s.Target2 = CrtTarget(s);
            s.CancelAt = Instrument.MasterInstrument.RoundToTickSize(entry + sgn * RunAwayPoints);
            s.ZoneTop = m.ZoneTop;
            s.ZoneBottom = m.ZoneBottom;
            s.Model = m.ModelName;
            s.ZoneStart = m.ZoneStart;
            s.CisdRun = m.ModelCisdRun;
            s.CisdBar = m.ModelCisdBar;
            s.CisdLevel = m.ModelCisdLevel;
            s.ReadyBar = CurrentBar;
            s.PricedBar = -1;
            s.State = RD;
            Note(string.Format("{0}: {1} [{2}-{3}] -> entry {4} stop {5} targets {6} / {7}", s.Name, s.Model, m.ZoneBottom, m.ZoneTop,
                               s.Entry, s.Stop, s.Target1, s.Target2));
            return true;
        }

        /// <summary>Lot 2 target: the opposite end of the CRT (10:00) range, i.e. the range low for a sell and the
        /// range high for a buy. If that end is not beyond the entry there is nothing to aim at: use lot 1's target.</summary>
        private double CrtTarget(Side s)
        {
            double end = s.Dir < 0 ? cLo : cHi;
            return (end - s.Entry) * s.Dir >= TickSize - 1e-9 ? Instrument.MasterInstrument.RoundToTickSize(end) : s.Target1;
        }

        /// <summary>Until the order fills, lot 2's target follows the live range; after the fill it stays.</summary>
        private void UpdateCrtTarget(Side s)
        {
            double t = CrtTarget(s);
            if (Math.Abs(t - s.Target2) < TickSize / 2)
                return;
            s.Target2 = t;
            if (working == s)
                SetProfitTarget(Signals(s)[1], CalculationMode.Price, t);
        }

        private static string[] Signals(Side s)
        {
            return s.Dir > 0 ? LongSignals : ShortSignals;
        }

        /// <summary>Send ready orders inside the entry window; one direction at a time. Orders go in at the close
        /// of a candle that ends at 10:10 or later (so none can fill before 10:10) and before 11:00.</summary>
        private void ManageOrders(int closeMin)
        {
            foreach (Side s in new[] { sell, buy })
                if (s.State == RD)
                    UpdateCrtTarget(s);

            bool inWindow = closeMin >= Hm(EntryStart) && closeMin < Hm(EntryEnd);
            if (!inWindow || working != null || Position.MarketPosition != MarketPosition.Flat || tradesToday >= MaxTradesPerDay)
                return;
            foreach (Side s in new[] { sell, buy })
            {
                if (s.State != RD)
                    continue;
                // not sent if price is already through the stop
                bool through = s.Dir < 0 ? Close[0] >= s.Stop : Close[0] <= s.Stop;
                if (through)
                {
                    Finish(s, "already through the stop - not sent");
                    continue;
                }
                bool marketable = s.Dir > 0 ? s.Entry >= Close[0] : s.Entry <= Close[0];
                string[] signals = Signals(s);
                double[] targets = { s.Target1, s.Target2 };
                working = s;
                s.PricedBar = CurrentBar;
                s.FlatPrice = 0;
                s.StopMoved = false;
                for (int i = 0; i < 2; i++)
                {
                    entryOrders[i] = null;
                    lotFilled[i] = false;
                    s.ExitKind[i] = 0;
                    SetStopLoss(signals[i], CalculationMode.Price, s.Stop, false);
                    SetProfitTarget(signals[i], CalculationMode.Price, targets[i]);
                }
                Note(string.Format("{0}: {1} {2} 2 lots x{3} @ {4} ({5}) stop {6} targets {7} / {8}", s.Name, s.Dir > 0 ? "BUY" : "SELL",
                                   marketable ? "market" : "limit", ContractsPerLot, s.Entry, s.Model, s.Stop, s.Target1, s.Target2));
                for (int i = 0; i < 2; i++)
                {
                    if (s.Dir > 0)
                    {
                        if (marketable) EnterLong(0, ContractsPerLot, signals[i]);
                        else EnterLongLimit(0, true, ContractsPerLot, s.Entry, signals[i]);
                    }
                    else
                    {
                        if (marketable) EnterShort(0, ContractsPerLot, signals[i]);
                        else EnterShortLimit(0, true, ContractsPerLot, s.Entry, signals[i]);
                    }
                }
                return;
            }
        }

        private void CancelSide(Side s, string why)
        {
            if (working != s)
                return;
            CancelEntries(s, why);
            if (Position.MarketPosition == MarketPosition.Flat)
                working = null;
        }

        /// <summary>Cancel the entry orders that are still working (both lots, or the one left over).</summary>
        private void CancelEntries(Side s, string why)
        {
            for (int i = 0; i < 2; i++)
            {
                Order o = entryOrders[i];
                if (o == null || Order.IsTerminalState(o.OrderState))
                    continue;
                Note(s.Name + ": lot " + (i + 1) + " order cancelled (" + why + ")");
                CancelOrder(o);
            }
        }

        private void Finish(Side s, string reason)
        {
            if (s.State != DN)
                Note(s.Name + ": done (" + reason + ")");
            s.State = DN;
        }

        #endregion

        #region Entry models

        /// <summary>Track CISD, IFVG and breaker for one direction; remember the latest confirmed model.</summary>
        private void UpdateModel(int dir, ModelState st, int signal)
        {
            if (signal == dir)
            {
                st.CisdBar = CurrentBar;
                st.CisdRunStart = cisd.FiredRunStart;
                st.CisdLevel = cisd.FiredLevel;
                st.BreakerBar = -1;
                FindBreaker(dir, cisd.FiredRunStart, st);
            }
            foreach (EntryFvg f in invertedThisBar)
                if (f.Dir == -dir && CurrentBar - f.CreatedBar <= FvgLookbackBars)
                {
                    st.IfvgBar = CurrentBar;
                    st.Ifvg = f;
                }
            if (st.CisdBar >= 0 && st.HasBreaker && st.BreakerBar < 0 && CurrentBar - st.CisdBar <= ConfluenceBars
                && (dir > 0 ? Close[0] > st.BreakerTop : Close[0] < st.BreakerBottom))
                st.BreakerBar = CurrentBar;

            bool inversionCisd = EntryModel != TfsEntryModel.CisdBreaker && st.CisdBar >= 0 && st.IfvgBar >= 0 && st.Ifvg != null
                                 && Math.Abs(st.CisdBar - st.IfvgBar) <= ConfluenceBars
                                 && (st.CisdBar == CurrentBar || st.IfvgBar == CurrentBar);
            bool cisdBreaker = EntryModel != TfsEntryModel.InversionCisd && st.BreakerBar == CurrentBar;

            if (inversionCisd || cisdBreaker)
            {
                // edge price reaches first on the retest; with both, the edge nearer to price
                double invEdge = inversionCisd ? (dir > 0 ? st.Ifvg.Top : st.Ifvg.Bottom) : double.NaN;
                double brkEdge = cisdBreaker ? (dir > 0 ? st.BreakerTop : st.BreakerBottom) : double.NaN;
                bool useBreaker = cisdBreaker && (!inversionCisd || (dir > 0 ? brkEdge > invEdge : brkEdge < invEdge));
                st.ModelBar = CurrentBar;
                st.ZoneStart = useBreaker ? st.BreakerFirst : Math.Max(0, st.Ifvg.CreatedBar - 2);
                st.ModelCisdRun = st.CisdRunStart;
                st.ModelCisdBar = st.CisdBar;
                st.ModelCisdLevel = st.CisdLevel;
                st.ModelName = useBreaker ? "CISD + Breaker" : "Inversion + CISD";
                st.Edge = useBreaker ? brkEdge : invEdge;
                st.ZoneTop = useBreaker ? st.BreakerTop : st.Ifvg.Top;
                st.ZoneBottom = useBreaker ? st.BreakerBottom : st.Ifvg.Bottom;
                st.CisdBar = -1;
                st.IfvgBar = -1;
                st.HasBreaker = false;
                st.BreakerBar = -1;
                return;
            }
            if (st.CisdBar >= 0 && CurrentBar - st.CisdBar > ConfluenceBars)
            {
                st.CisdBar = -1;
                st.HasBreaker = false;
                st.BreakerBar = -1;
            }
        }

        private static void ClearModel(ModelState st)
        {
            st.CisdBar = -1;
            st.IfvgBar = -1;
            st.Ifvg = null;
            st.HasBreaker = false;
            st.BreakerBar = -1;
            st.ModelBar = -1;
        }

        /// <summary>Breaker: the opposite-close candles right before the run the CISD flipped.</summary>
        private void FindBreaker(int dir, int runStart, ModelState st)
        {
            st.HasBreaker = false;
            int stopAt = Math.Max(0, runStart - 10);
            for (int k = runStart - 1; k >= stopAt; k--)
            {
                if (!IsOppositeCandle(k, dir))
                    continue;
                double top = Bars.GetHigh(k), bottom = Bars.GetLow(k);
                int firstBar = k;
                if (BreakerContinuousCandles)
                {
                    for (int j = k - 1; j >= 0 && k - j < MaxBreakerCandles && IsOppositeCandle(j, dir); j--)
                    {
                        top = Math.Max(top, Bars.GetHigh(j));
                        bottom = Math.Min(bottom, Bars.GetLow(j));
                        firstBar = j;
                    }
                }
                st.BreakerFirst = firstBar;
                st.HasBreaker = true;
                st.BreakerTop = top;
                st.BreakerBottom = bottom;
                return;
            }
        }

        private bool IsOppositeCandle(int index, int dir)
        {
            double o = Bars.GetOpen(index), c = Bars.GetClose(index);
            return dir > 0 ? c > o : c < o;
        }

        private void UpdateFvgs()
        {
            invertedThisBar.Clear();
            double c = Close[0];
            foreach (EntryFvg f in fvgs)
            {
                if (f.InvertedBar >= 0)
                    continue;
                if ((f.Dir < 0 && c > f.Top) || (f.Dir > 0 && c < f.Bottom))
                {
                    f.InvertedBar = CurrentBar;
                    invertedThisBar.Add(f);
                }
            }
            double minGap = MinFvgTicks * TickSize - 1e-9;
            if (Low[0] - High[2] >= minGap)
            {
                EntryFvg f = new EntryFvg();
                f.Dir = 1; f.Top = Low[0]; f.Bottom = High[2]; f.CreatedBar = CurrentBar;
                fvgs.Add(f);
            }
            else if (Low[2] - High[0] >= minGap)
            {
                EntryFvg f = new EntryFvg();
                f.Dir = -1; f.Top = Low[2]; f.Bottom = High[0]; f.CreatedBar = CurrentBar;
                fvgs.Add(f);
            }
            fvgs.RemoveAll(x => CurrentBar - x.CreatedBar > FvgLookbackBars + 50);
        }

        #endregion

        #region Drawing

        private string Key(Side s)
        {
            return "tfsC_" + dayKey + "_" + (s.Dir < 0 ? "S" : "B") + s.TradeNo + "_";
        }

        private int Ago(int bar)
        {
            return Math.Max(0, Math.Min(CurrentBar - bar, CurrentBar));
        }

        /// <summary>A label in a box of its own colour (no border, Box opacity), centred on the bar, in a row above (+1, +2..)
        /// or below (-1, -2..) y, so labels at the same price do not cover each other.</summary>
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

        private static string Px(double p)
        {
            return p.ToString("0.00");
        }

        private void DrawAll(int startMin, int closeMin)
        {
            // 10:00-12:00 range, built live
            if (rangeStartBar >= 0 && startMin < Hm(RangeEnd) && cHi > cLo)
            {
                string k = "tfsC_" + dayKey + "_range";
                int a = Ago(rangeStartBar);
                Draw.Rectangle(this, k, false, a, cHi, 0, cLo, Brushes.Transparent, Brushes.Gray, 8);
                // labels just left of the range box, clear of a sweep marker on the first candles
                DrawLabel(k + "H", "Range high " + Px(cHi), Ago(rangeStartBar - 6), cHi, 1, Brushes.Gray);
                DrawLabel(k + "L", "Range low " + Px(cLo), Ago(rangeStartBar - 6), cLo, -1, Brushes.Gray);
            }

            // order window and flatten time
            if (closeMin == Hm(EntryStart))
            {
                Draw.VerticalLine(this, "tfsC_" + dayKey + "_w0", 0, Brushes.LimeGreen, DashStyleHelper.Dash, 1);
                DrawLabel("tfsC_" + dayKey + "_w0T", "Orders from " + HhmmText(EntryStart), 0, cHi, 3, Brushes.LimeGreen);
            }
            if (closeMin == Hm(EntryEnd))
            {
                Draw.VerticalLine(this, "tfsC_" + dayKey + "_w1", 0, Brushes.LimeGreen, DashStyleHelper.Dash, 1);
                DrawLabel("tfsC_" + dayKey + "_w1T", "No new orders", 0, cHi, 3, Brushes.LimeGreen);
            }
            if (closeMin == Hm(FlattenTime))
            {
                Draw.VerticalLine(this, "tfsC_" + dayKey + "_fl", 0, Brushes.Red, DashStyleHelper.Dash, 1);
                DrawLabel("tfsC_" + dayKey + "_flT", "Flat " + HhmmText(FlattenTime), 0, cHi, 3, Brushes.Red);
            }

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

            // the trade that just closed: entry / stop / target lines end here, the line that was hit says so
            if (s.ClosePending)
            {
                s.ClosePending = false;
                if (s.FillPending)   // filled and closed on the same candle
                {
                    s.FillPending = false;
                    if (d > 0) Draw.ArrowUp(this, s.CloseKey + "fill", false, 0, Low[0] - 2 * TickSize, Brushes.LimeGreen);
                    else Draw.ArrowDown(this, s.CloseKey + "fill", false, 0, High[0] + 2 * TickSize, Brushes.Red);
                }
                DrawOrderLines(s, s.CloseKey);
                s.PricedBar = -1;
            }

            if (s.State == WS || s.State == DN || s.State == WR || s.ExtBar < 0)
                return;

            // sweep: the side's current extreme (range high for a sell, range low for a buy)
            if (s.State == WM || s.State == SZ || s.State == RD)
            {
                int a = Ago(s.ExtBar);
                if (d < 0) Draw.TriangleDown(this, k + "sw", false, a, s.Ext + 2 * TickSize, side);
                else Draw.TriangleUp(this, k + "sw", false, a, s.Ext - 2 * TickSize, side);
                DrawLabel(k + "swT", (d < 0 ? "Sell sweep " : "Buy sweep ") + Px(s.Ext), a, s.Ext, d < 0 ? 2 : -2, side);
            }

            // MSS: close through the last swing before the extreme
            if (s.MssBar >= 0 && s.SwingBar >= 0 && s.State != WM)
            {
                Draw.Line(this, k + "mss", false, Ago(s.SwingBar), s.MssLevel, Ago(s.MssBar), s.MssLevel, Brushes.Aqua,
                          DashStyleHelper.Solid, 1);
                DrawLabel(k + "mssT", "MSS " + Px(s.MssLevel), Ago(s.SwingBar), s.MssLevel, d, Brushes.Aqua);
            }

            if (s.State != RD && !(s.State == IT && s.FillPending))
            {
                if (s.State == IT)
                    DrawOrderLines(s, k);
                return;
            }

            // entry model: CISD line and the IFVG / breaker zone (up to the fill)
            if (s.CisdRun >= 0 && s.CisdBar >= 0)
            {
                Draw.Line(this, k + "cisd", false, Ago(s.CisdRun), s.CisdLevel, Ago(s.CisdBar), s.CisdLevel, Brushes.Violet,
                          DashStyleHelper.Solid, 1);
                DrawLabel(k + "cisdT", "CISD", Ago(s.CisdRun), s.CisdLevel, -d, Brushes.Violet);
            }
            if (s.ZoneStart >= 0)
            {
                bool brk = s.Model == "CISD + Breaker";
                Brush zc = brk ? Brushes.Silver : Brushes.Gold;
                Draw.Rectangle(this, k + "zone", false, Ago(s.ZoneStart), s.ZoneTop, 0, s.ZoneBottom, Brushes.Transparent, zc, 25);
                // name inside the zone, in the middle
                DrawLabel(k + "zoneT", brk ? "Breaker" : "IFVG", Ago((s.ZoneStart + CurrentBar) / 2), (s.ZoneTop + s.ZoneBottom) / 2, 0, zc);
            }

            DrawOrderLines(s, k);

            if (s.FillPending)
            {
                s.FillPending = false;
                if (d > 0) Draw.ArrowUp(this, k + "fill", false, 0, Low[0] - 2 * TickSize, Brushes.LimeGreen);
                else Draw.ArrowDown(this, k + "fill", false, 0, High[0] + 2 * TickSize, Brushes.Red);
            }
        }

        /// <summary>Entry, stop and both targets as solid 1-pixel lines from the bar they were set to now (or the exit),
        /// each with its price written on the line (no box). A line that was hit says so.</summary>
        private void DrawOrderLines(Side s, string k)
        {
            if (s.PricedBar < 0)
                return;
            int a = Ago(s.PricedBar);
            int mid = Ago((s.PricedBar + CurrentBar) / 2);
            string en = (s.Dir > 0 ? "Buy " : "Sell ") + Px(s.Entry);
            string sl = "Stop " + Px(s.Stop);
            string tp = "Target 1  " + Px(s.Target1) + (s.ExitKind[0] == 1 ? "  hit" : "");
            string t2 = "Target 2 CRT  " + Px(s.Target2) + (s.ExitKind[1] == 1 ? "  hit" : "");
            if (s.StopMoved) en += s.ExitKind[1] == 2 ? "  lot 2 stop hit" : "  lot 2 stop";
            else if (s.ExitKind[0] == 2 || s.ExitKind[1] == 2) sl += "  hit";
            if (s.ExitKind[0] == 3 || s.ExitKind[1] == 3) en += "  flat at " + Px(s.FlatPrice);
            Draw.Line(this, k + "en", false, a, s.Entry, 0, s.Entry, Brushes.Gold, DashStyleHelper.Solid, 1);
            if (!s.StopMoved)   // the first stop's line ends where lot 2's stop moved to the entry
                Draw.Line(this, k + "sl", false, a, s.Stop, 0, s.Stop, Brushes.Red, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "tp", false, a, s.Target1, 0, s.Target1, Brushes.LimeGreen, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "t2", false, a, s.Target2, 0, s.Target2, Brushes.LimeGreen, DashStyleHelper.Solid, 1);
            LineText(k + "enT", en, mid, s.Entry, Brushes.Gold);
            if (!s.StopMoved)
                LineText(k + "slT", sl, mid, s.Stop, Brushes.Red);
            LineText(k + "tpT", tp, mid, s.Target1, Brushes.LimeGreen);
            LineText(k + "t2T", t2, mid, s.Target2, Brushes.LimeGreen);
        }

        /// <summary>Remove the drawings of an attempt that did not become a trade.</summary>
        private void RemoveDrawings(Side s, bool includingMss)
        {
            if (!ShowDrawings)
                return;
            string k = Key(s);
            string[] parts = includingMss
                ? new[] { "mss", "mssT", "cisd", "cisdT", "zone", "zoneT", "en", "enT", "sl", "slT", "tp", "tpT", "t2", "t2T" }
                : new[] { "cisd", "cisdT", "zone", "zoneT", "en", "enT", "sl", "slT", "tp", "tpT", "t2", "t2T" };
            foreach (string p in parts)
                RemoveDrawObject(k + p);
            s.PricedBar = -1;
        }

        private string StateText(Side s)
        {
            switch (s.State)
            {
                case WS: return "waiting for " + HhmmText(RangeStart);
                case WM: return "sweep " + Px(s.Ext) + ", waiting for the MSS";
                case SZ: return "MSS done, waiting for an entry model";
                case RD: return (working == s ? "order working: " : s.PricedBar < 0 && lastCloseMin < Hm(EntryStart)
                                    ? "ready, order at " + HhmmText(EntryStart) + ": " : "ready: ")
                                + (s.Dir > 0 ? "buy " : "sell ") + Px(s.Entry) + "  stop " + Px(s.Stop) + "  targets " + Px(s.Target1) + " / " + Px(s.Target2);
                case IT: return "in the trade";
                case WR: return "waiting for a new range " + (s.Dir < 0 ? "high" : "low");
                default: return "done";
            }
        }

        private void DrawStatus()
        {
            string text = "TFS Setup C (" + HhmmText(RangeStart) + "-" + HhmmText(RangeEnd) + ", orders "
                        + HhmmText(EntryStart) + "-" + HhmmText(EntryEnd) + ")\n"
                        + "Sell: " + StateText(sell) + "\n"
                        + "Buy: " + StateText(buy) + "\n"
                        + "Trades today: " + tradesToday + " / " + MaxTradesPerDay + "\n"
                        + "Last: " + lastNote;
            // plain text, no background
            Draw.TextFixed(this, "tfsC_status", text, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        #endregion

        #region Swings, order events, helpers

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

        /// <summary>The newest swing that formed before the extreme bar (and is already confirmed).</summary>
        private Swing LatestSwing(List<Swing> list, int beforeBar)
        {
            for (int q = list.Count - 1; q >= 0; q--)
                if (list[q].Bar < beforeBar && list[q].Conf <= CurrentBar)
                    return list[q];
            return null;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            // exits: remember how each lot closed
            if (orderState == OrderState.Filled)
            {
                int kind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : order.Name.StartsWith(FlattenName) ? 3 : 0;
                int exitLot = LotOf(order.FromEntrySignal);
                if (kind > 0 && exitLot >= 0 && working != null)
                {
                    working.ExitKind[exitLot] = kind;
                    if (kind == 3) working.FlatPrice = averageFillPrice;
                    Note(working.Name + ": lot " + (exitLot + 1) + (kind == 1 ? " target" : kind == 2 ? " stop" : " flatten") + " at " + averageFillPrice);
                    if (exitLot == 0 && kind == 1)
                        ProtectLot2(working);
                }
            }

            int lot = LotOf(order.Name);
            if (lot < 0)
                return;
            bool terminal = Order.IsTerminalState(orderState);
            if (terminal && entryOrders[lot] != null && entryOrders[lot] != order)
                return;   // late message of an older, already replaced order
            if (!terminal && orderState != OrderState.CancelPending && orderState != OrderState.CancelSubmitted)
                entryOrders[lot] = order;
            else if (terminal)
                entryOrders[lot] = null;
            if (working == null)
                return;
            if (orderState == OrderState.Filled || filled > 0)
            {
                if (lotFilled[lot])
                    return;
                lotFilled[lot] = true;
                if (lot == 1) lot2FillPrice = averageFillPrice;
                Note(working.Name + ": lot " + (lot + 1) + " filled at " + averageFillPrice);
                if (working.State == IT)
                    return;   // second lot of the same trade
                tradesToday++;
                working.State = IT;
                working.FillPending = true;
                // last trade of the day: the other side is done
                foreach (Side s in new[] { sell, buy })
                    if (s != working && s.State <= RD && tradesToday >= MaxTradesPerDay)
                        Finish(s, "max trades for the day reached");
            }
            else if (terminal && working.State != IT && entryOrders[0] == null && entryOrders[1] == null)
                working = null;   // both lots cancelled / rejected without a fill
        }

        /// <summary>Lot 1 hit its target: move lot 2's stop to lot 2's own fill price, if lot 2 is still open.</summary>
        private void ProtectLot2(Side s)
        {
            if (!MoveLot2StopToEntry || !lotFilled[1] || s.ExitKind[1] != 0)
                return;
            s.StopMoved = true;
            double stop = Instrument.MasterInstrument.RoundToTickSize(lot2FillPrice);
            SetStopLoss(Signals(s)[1], CalculationMode.Price, stop, false);
            Note(s.Name + ": lot 2 stop moved to entry " + Px(stop));
        }

        /// <summary>0 / 1 for the entry signal of lot 1 / lot 2, -1 for any other name.</summary>
        private static int LotOf(string signal)
        {
            int lot = Array.IndexOf(LongSignals, signal);
            return lot >= 0 ? lot : Array.IndexOf(ShortSignals, signal);
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            if (marketPosition == MarketPosition.Flat && working != null && working.State == IT)
            {
                Side s = working;
                CancelEntries(s, "the other lot is closed");   // only if one lot never filled
                working = null;
                s.ClosePending = true;
                s.CloseKey = Key(s);
                s.TradeNo++;
                if (tradesToday < MaxTradesPerDay)
                {
                    // another trade is allowed today: this side needs a new sweep first
                    s.State = WR;
                    s.RearmLevel = s.Dir < 0 ? cHi : cLo;
                    s.MssBar = -1;
                    ClearModel(s.M);
                    Note(s.Name + ": trade closed, waiting for a new range " + (s.Dir < 0 ? "high" : "low") + " beyond " + s.RearmLevel);
                }
                else
                    Finish(s, "trade closed");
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

        private static string HhmmText(int hhmm)
        {
            return (hhmm / 100).ToString("00") + ":" + (hhmm % 100).ToString("00");
        }

        private double LowestLow(int n)
        {
            double v = double.MaxValue;
            for (int k = 1; k <= n && k <= CurrentBar; k++)
                v = Math.Min(v, Low[k]);
            return v;
        }

        private double HighestHigh(int n)
        {
            double v = double.MinValue;
            for (int k = 1; k <= n && k <= CurrentBar; k++)
                v = Math.Max(v, High[k]);
            return v;
        }

        private void Note(string text)
        {
            lastNote = text;
            if (PrintEvents)
                Print(Time[0].ToString("yyyy-MM-dd HH:mm") + "  " + text);
        }

        #endregion

        #region Properties

        // ---------- Setup C ----------
        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start", Description = "HHMM New York.", Order = 1, GroupName = "1. Setup C")]
        public int RangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 2, GroupName = "1. Setup C")]
        public int RangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window start", Order = 3, GroupName = "1. Setup C")]
        public int EntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window end", Order = 4, GroupName = "1. Setup C")]
        public int EntryEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 5, GroupName = "1. Setup C")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10000)]
        [Display(Name = "Lot 1 target (points)", Description = "Lot 2 targets the opposite end of the CRT (10:00) range.", Order = 6, GroupName = "1. Setup C")]
        public double Lot1TargetPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move lot 2 stop to entry after lot 1 target", Order = 15, GroupName = "1. Setup C")]
        public bool MoveLot2StopToEntry { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10000)]
        [Display(Name = "Max stop (points)", Description = "Stop = sweep extreme, but never more than this from the entry.", Order = 7, GroupName = "1. Setup C")]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer (ticks)", Order = 8, GroupName = "1. Setup C")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts per lot", Description = "Every trade is 2 lots: 1 here = 2 contracts in total.", Order = 9, GroupName = "1. Setup C")]
        public int ContractsPerLot { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 10, GroupName = "1. Setup C")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Bars to find an entry model after the MSS", Order = 11, GroupName = "1. Setup C")]
        public int EntrySearchBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel order if price runs away before fill", Order = 12, GroupName = "1. Setup C")]
        public bool CancelIfRunsAway { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10000)]
        [Display(Name = "Runs away = points from the entry", Order = 13, GroupName = "1. Setup C")]
        public double RunAwayPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per day", Description = "The 2 lots count as one trade.", Order = 14, GroupName = "1. Setup C")]
        public int MaxTradesPerDay { get; set; }

        // ---------- Entry models ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry model", Order = 1, GroupName = "2. Entry models")]
        public TfsEntryModel EntryModel { get; set; }

        [NinjaScriptProperty]
        [Range(2, 100)]
        [Display(Name = "CISD lookback (bars)", Description = "The run the CISD flips must make the lowest low / highest high of this many bars.", Order = 2, GroupName = "2. Entry models")]
        public int CisdLookback { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Confluence window (bars)", Description = "Max bars between the CISD and the IFVG / breaker close.", Order = 3, GroupName = "2. Entry models")]
        public int ConfluenceBars { get; set; }

        [NinjaScriptProperty]
        [Range(3, 200)]
        [Display(Name = "FVG lookback for IFVG (bars)", Order = 4, GroupName = "2. Entry models")]
        public int FvgLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 5, GroupName = "2. Entry models")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker = continuous candles", Order = 6, GroupName = "2. Entry models")]
        public bool BreakerContinuousCandles { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max breaker candles", Order = 7, GroupName = "2. Entry models")]
        public int MaxBreakerCandles { get; set; }

        // ---------- Display ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "3. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings", Order = 2, GroupName = "3. Display")]
        public bool ShowDrawings { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 3, GroupName = "3. Display")]
        public int BoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 4, GroupName = "3. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 5, GroupName = "3. Display")]
        public int StatusTextSize { get; set; }

        #endregion
    }
}
