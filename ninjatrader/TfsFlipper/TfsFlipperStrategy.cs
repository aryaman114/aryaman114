// =====================================================================================
//  TfsFlipperStrategy  -  NinjaTrader 8 strategy
//  Setup C (10:00-12:00 range reversal) + the two TFS entry models
//
//  Setup C is copied from MNQICTLiquiditySweepAryaV2 (all times New York):
//    Sweep   : the pre-10:00 high / low is taken from 7:00 to 10:00. The SELL side starts when
//              price trades above the pre-10:00 high, the BUY side when it trades below the
//              pre-10:00 low (any candle from 10:00; a side not swept by 11:00 is done).
//    Range   : built live from 10:00 to 12:00. After its sweep, the SELL side follows every
//              new range high and the BUY side every new range low (the sweep extreme).
//    MSS     : a 1-minute candle closes through the last swing (2 candles before and after)
//              that formed before the sweep extreme: below a swing low for a sell, above a
//              swing high for a buy. A new extreme restarts the setup from the MSS step.
//    FVG     : a third entry model, for shorts and longs ("Sell / Buy entry: FVG of the MSS move",
//              on): when no CISD model has confirmed, limit at the midpoint of the FVG the move left
//              (bearish in the drop for a sell, bullish in the rally for a buy; not closed through).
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
//    Exit    : stop = 5 points beyond the sweep low (buy) / sweep high (sell), at least 40 and at
//              most 100 points from the entry ("Stop buffer", "Min stop", "Max stop"); every
//              scenario below uses the same stop rule with its own high / low. Target = 100
//              points. Flat at 11:59.
//    Continuation ("Trade continuation", on): a 1-minute candle closes above the pre-10:00 high
//              (buy) / below the pre-10:00 low (sell) from 10:00 and the break holds (a close back
//              inside cancels it). After a pullback, the next TFS entry model in the break direction
//              gives the limit order; stop beyond the pullback low / high since the break (5 points,
//              40-100 points from the entry), target 100 points. Same window and rules as the reversal.
//    No sweep("Trade a firm MSS without a sweep", on): from 10:00 a side follows the range high
//              (sell) / low (buy) while the pre-10:00 level is not swept; a 1-minute MSS whose move
//              from that high / low leaves an FVG or closes through an opposite FVG (IFVG) is firm,
//              and the entry is taken on that zone at once (FVG midpoint / IFVG edge; if that order
//              is cancelled, the other entry models); stop beyond
//              that high / low (5 points, 40-100 points), target 100 points. Once the level is swept, the sweep
//              setup takes over and this side is done.
//    Flip    ("Flip after a reversal stop", on): when a reversal trade hits its stop (before
//              11:00), the second entry is the opposite direction: from the stop-out candle it
//              follows the low (flip buy) / high (flip sell), then needs its own 1-minute MSS and
//              entry model; stop beyond that low / high (5 points, 40-100 points), target 100. The
//              stopped side does not trade again in its own direction that day.
//    Break-even ("Break-even after", 50): once a trade is 50 points in profit, its stop moves to
//              the entry; a break-even exit is not a stop loss (no flip).
//    Report  : "Print scenario report" prints trades, win rate, points, money, profit factor and
//              drawdown per scenario and direction, and money per month, to the Output window.
//    Rules   : max 2 trades a day (all scenarios together). After a trade closes (not a
//              reversal stop), a reversal side waits for a new range high / low (a new sweep), a
//              continuation side for a close back inside and a new break, before it can trade
//              again. One direction at a time; an order is cancelled if price reaches its target
//              before it fills, and not sent if price is already through its stop.
//
//  Chart  : draws the range, the 7:00-10:00 range (light box, its high / low as solid 1-pixel lines),
//           each side's sweep or break, the MSS,
//           the CISD and IFVG / breaker, the entry,
//           stop and target (solid 1-pixel lines, price written on the line, no box, 80% opacity,
//           "hit" when hit),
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

        private const string LongSignal  = "TFS C Long";
        private const string ShortSignal = "TFS C Short";
        private const string ContLongSignal  = "TFS Cont Long";
        private const string ContShortSignal = "TFS Cont Short";
        private const string FlipLongSignal  = "TFS Flip Long";
        private const string FlipShortSignal = "TFS Flip Short";
        private const string MssLongSignal  = "TFS MSS Long";
        private const string MssShortSignal = "TFS MSS Short";

        // Setup C states (as in MNQICTLiquiditySweepAryaV2)
        private const int WS = 0;   // waiting for the range to start
        private const int WM = 1;   // sweep running, waiting for the MSS
        private const int SZ = 2;   // MSS done, waiting for an entry model
        private const int RD = 3;   // order ready / working
        private const int IT = 4;   // in the trade
        private const int DN = 5;   // done for the day
        private const int WR = 6;   // traded; waiting for a new range high / low to start again
        private const int WB = 7;   // continuation: waiting for a close beyond the pre-10:00 high / low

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

        /// <summary>One side of Setup C: a reversal (after a sweep) or a continuation (after a break that holds), sell or buy.</summary>
        private class Side
        {
            public int Dir;                   // -1 sell, +1 buy
            public string Name;
            public string Signal;             // entry signal name
            public bool IsCont;               // continuation side
            public bool IsFlip;               // flip side: opposite direction after a reversal trade's stop
            public bool IsNoSweep;            // firm MSS without a sweep of the pre-10:00 level
            public int FvgUsedThird = -1;     // sell "MSS FVG" entry: the last FVG used (by its third candle)
            public string FirmKind;           // no-sweep: "FVG" or "IFVG" made the MSS firm
            public EntryFvg FirmIfvg;         // no-sweep: the IFVG that made it firm
            public bool NsEntryPending;       // no-sweep: take the entry on that FVG / IFVG next
            public int FvgFirst = -1, FvgThird = -1;   // no-sweep: the FVG that makes the MSS firm
            public double FvgTop, FvgBottom;
            public int BreakBar = -1;         // continuation: candle that closed beyond the pre-10:00 level
            public double BreakLevel, BreakHigh, BreakLow;
            public bool NeedInside;           // continuation after a trade: a close back inside comes first
            public int State = WS;
            public double Ext;                // sweep extreme (continuation: pullback extreme since the break)
            public int ExtBar = -1;
            public int MssBar = -1;
            public double MssLevel;
            public double Entry, Stop, Target;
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
            // break-even and the scenario report
            public int FillBar = -1, BeBar = -1;
            public double FillPrice, Best, InitialStop;
            public bool BeDone;
            public string Scenario;
            public string CloseKey;
        }

        private TimeZoneInfo nyTz;
        private CisdTracker cisd;
        private readonly List<EntryFvg> fvgs = new List<EntryFvg>();
        private readonly List<EntryFvg> invertedThisBar = new List<EntryFvg>();
        private readonly List<Swing> swingHighs = new List<Swing>();
        private readonly List<Swing> swingLows = new List<Swing>();
        private Side sell, buy, contBuy, contSell, flipBuy, flipSell, nsSell, nsBuy;
        private Side flipPending;             // flip side to arm on the next bar (a reversal trade was stopped out)
        private Brush enBrush, slBrush, tpBrush;
        private class ReportTrade { public string Scenario; public string Month; public double Points; public double Money; public bool Be; }
        private readonly List<ReportTrade> report = new List<ReportTrade>();
        private bool reportPrinted;
        private Side[] sides;
        private string posSignal = "";
        private double cHi, cLo;
        private double pHi, pLo;              // pre-10:00 (7:00-10:00) high / low: the liquidity to sweep
        private int pHiBar = -1, pLoBar = -1;
        private int preStartBar = -1, preEndBar = -1;   // first / last candle of the 7:00-10:00 range
        private DateTime curDate = DateTime.MinValue;
        private int tradesToday;
        private Side working;                 // side whose entry order is working
        private Order entryOrder;
        // drawing
        private string dayKey = "";
        private int rangeStartBar = -1;
        private Brush textBrush;
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";
        private int lastCloseMin;
        private int lastExitKind;             // 1 target, 2 stop, 3 flatten
        private double lastExitPrice;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "Setup C (10:00-12:00): reversal after a sweep of the pre-10:00 high / low (1-minute MSS), continuation "
                            + "after a break that holds, a firm MSS without a sweep, and a flip after a reversal stop, with the two TFS entry models (Inversion + CISD, CISD + Breaker). "
                            + "Stop 5 pts beyond the sweep / pullback extreme, 40-100 pts from the entry, target 100 pts, flat 11:59.";
                Name = "TfsFlipperStrategy";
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
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // Setup C
                RangeStart = 1000;
                RangeEnd = 1200;
                RequirePreSweep = true;
                PreRangeStart = 700;
                PreRangeEnd = 1000;
                TradeContinuation = true;
                FlipAfterStop = true;
                TradeNoSweepMss = true;
                EntryStart = 1010;
                EntryEnd = 1100;
                FlattenTime = 1159;
                TargetPoints = 100;
                MaxStopPoints = 100;
                MinStopPoints = 40;
                BreakEvenPoints = 50;
                BreakEvenOffsetPoints = 0;
                PrintScenarioReport = true;
                StopBufferPoints = 5;
                Contracts = 1;
                SwingStrength = 2;
                EntrySearchBars = 20;
                CancelIfTargetFirst = true;
                MaxTradesPerDay = 2;

                // Entry models
                EntryModel = TfsEntryModel.Both;
                SellMssFvgEntry = true;
                BuyMssFvgEntry = true;
                CisdLookback = 10;
                ConfluenceBars = 3;
                FvgLookbackBars = 20;
                MinFvgTicks = 2;
                BreakerContinuousCandles = true;
                MaxBreakerCandles = 10;

                PrintEvents = true;
                ShowDrawings = true;
                BoxOpacity = 30;
                OrderOpacity = 80;
                LabelTextSize = 9;
                StatusTextSize = 10;
            }
            else if (State == State.Realtime)
            {
                PrintReport("historical bars");
            }
            else if (State == State.Terminated)
            {
                if (!reportPrinted && report.Count > 0)
                {
                    reportPrinted = true;
                    PrintReport("whole run");
                }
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
                sell = new Side(); sell.Dir = -1; sell.Name = "C sell"; sell.Signal = ShortSignal;
                buy = new Side(); buy.Dir = 1; buy.Name = "C buy"; buy.Signal = LongSignal;
                contBuy = new Side(); contBuy.Dir = 1; contBuy.Name = "Cont buy"; contBuy.Signal = ContLongSignal; contBuy.IsCont = true;
                contSell = new Side(); contSell.Dir = -1; contSell.Name = "Cont sell"; contSell.Signal = ContShortSignal; contSell.IsCont = true;
                flipBuy = new Side(); flipBuy.Dir = 1; flipBuy.Name = "Flip buy"; flipBuy.Signal = FlipLongSignal; flipBuy.IsFlip = true;
                flipSell = new Side(); flipSell.Dir = -1; flipSell.Name = "Flip sell"; flipSell.Signal = FlipShortSignal; flipSell.IsFlip = true;
                nsSell = new Side(); nsSell.Dir = -1; nsSell.Name = "MSS sell"; nsSell.Signal = MssShortSignal; nsSell.IsNoSweep = true;
                nsBuy = new Side(); nsBuy.Dir = 1; nsBuy.Name = "MSS buy"; nsBuy.Signal = MssLongSignal; nsBuy.IsNoSweep = true;
                sides = new[] { sell, buy, contBuy, contSell, flipBuy, flipSell, nsSell, nsBuy };
                foreach (Side sd in sides)
                    sd.Scenario = (sd.IsCont ? "Continuation" : sd.IsFlip ? "Flip" : sd.IsNoSweep ? "Firm MSS, no sweep" : "Sweep reversal")
                                  + (sd.Dir > 0 ? " buy" : " sell");
                report.Clear();
                // entry / stop / target: text and line at "Entry / stop / target opacity"
                enBrush = Fade(Brushes.Gold, OrderOpacity);
                slBrush = Fade(Brushes.Red, OrderOpacity);
                tpBrush = Fade(Brushes.LimeGreen, OrderOpacity);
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
            foreach (Side sd in sides)
                UpdateModel(sd.Dir, sd.M, signal);

            // pre-10:00 range (7:00-10:00): its high / low is the liquidity the sweep must take
            if (startMin >= Hm(PreRangeStart) && startMin < Hm(PreRangeEnd))
            {
                if (preStartBar < 0) preStartBar = CurrentBar;
                preEndBar = CurrentBar;
                if (High[0] > pHi) { pHi = High[0]; pHiBar = CurrentBar; }
                if (Low[0] < pLo) { pLo = Low[0]; pLoBar = CurrentBar; }
            }

            // range 10:00-12:00, built live
            if (startMin >= Hm(RangeStart) && startMin < Hm(RangeEnd))
            {
                if (rangeStartBar < 0)
                    rangeStartBar = CurrentBar;
                cHi = Math.Max(cHi, High[0]);
                cLo = Math.Min(cLo, Low[0]);
                if (closeMin < Hm(EntryEnd))
                {
                    StartSide(sell, High[0]);
                    StartSide(buy, Low[0]);
                    StartSide(nsSell, High[0]);
                    StartSide(nsBuy, Low[0]);
                }
            }

            // flip: a reversal trade was stopped out -> the opposite direction looks for its own MSS from here
            if (flipPending != null)
            {
                Side f = flipPending;
                flipPending = null;
                if (f.State == DN && f.TradeNo == 0 && closeMin < Hm(EntryEnd) && tradesToday < MaxTradesPerDay)
                {
                    f.State = WM;
                    f.Ext = f.Dir > 0 ? Low[0] : High[0];
                    f.ExtBar = CurrentBar;
                    f.MssBar = -1;
                    ClearModel(f.M);
                    Note(f.Name + ": " + (f.Dir > 0 ? "sell" : "buy") + " stopped out, flip armed, " + (f.Dir > 0 ? "low " : "high ") + f.Ext);
                }
            }

            Step(sell, startMin, closeMin);
            Step(buy, startMin, closeMin);
            Step(flipBuy, startMin, closeMin);
            Step(flipSell, startMin, closeMin);
            Step(nsSell, startMin, closeMin);
            Step(nsBuy, startMin, closeMin);
            if (TradeContinuation)
            {
                StepCont(contBuy, startMin, closeMin);
                StepCont(contSell, startMin, closeMin);
            }
            ManageOrders(closeMin);

            BreakEven();

            if (closeMin >= Hm(FlattenTime) && closeMin < Hm(FlattenTime) + 60 && Position.MarketPosition != MarketPosition.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long) ExitLong("TFS C flatten", posSignal);
                else ExitShort("TFS C flatten", posSignal);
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
            pHi = double.MinValue;
            pLo = double.MaxValue;
            pHiBar = -1;
            pLoBar = -1;
            preStartBar = -1;
            preEndBar = -1;
            tradesToday = 0;
            flipPending = null;
            foreach (Side s in sides)
            {
                s.State = s.IsCont ? (TradeContinuation ? WB : DN) : s.IsFlip ? DN
                        : s.IsNoSweep ? (TradeNoSweepMss && RequirePreSweep ? WS : DN) : WS;
                s.FvgFirst = -1;
                s.FvgThird = -1;
                s.FvgUsedThird = -1;
                s.BreakBar = -1;
                s.NeedInside = false;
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
        /// <summary>Start a side on its liquidity sweep: with "Require sweep" on, the first candle that trades above the
        /// pre-10:00 high (sell) / below the pre-10:00 low (buy); otherwise the first range candle.</summary>
        private void StartSide(Side s, double ext)
        {
            if (s.State != WS)
                return;
            if (s.IsNoSweep)
            {
                // no sweep needed: from the first range candle it follows the range high (sell) / low (buy)
                s.State = WM;
                s.Ext = ext;
                s.ExtBar = CurrentBar;
                Note(s.Name + ": range started, " + (s.Dir < 0 ? "high " : "low ") + ext + " (no sweep), waiting for a firm MSS");
                return;
            }
            if (RequirePreSweep)
            {
                int levelBar = s.Dir < 0 ? pHiBar : pLoBar;
                double level = s.Dir < 0 ? pHi : pLo;
                if (levelBar < 0 || (s.Dir < 0 ? !(ext > level) : !(ext < level)))
                    return;
                s.State = WM;
                s.Ext = ext;
                s.ExtBar = CurrentBar;
                Note(s.Name + ": pre-" + HhmmText(PreRangeEnd) + " " + (s.Dir < 0 ? "high " : "low ") + level
                     + " swept, sweep extreme " + ext);
                return;
            }
            s.State = WM;
            s.Ext = ext;
            s.ExtBar = CurrentBar;
            Note(s.Name + ": range started, sweep extreme " + ext);
        }

        private void Step(Side s, int startMin, int closeMin)
        {
            // no-sweep side: once price sweeps the pre-10:00 level, the sweep setup takes over
            if (s.IsNoSweep && (s.State == WM || s.State == SZ || s.State == RD || s.State == WR)
                && startMin >= Hm(RangeStart) && startMin < Hm(RangeEnd))
            {
                int lb = s.Dir < 0 ? pHiBar : pLoBar;
                double lv = s.Dir < 0 ? pHi : pLo;
                if (lb >= 0 && (s.Dir < 0 ? High[0] > lv : Low[0] < lv))
                {
                    CancelSide(s, "pre-10:00 level swept");
                    RemoveDrawings(s, true);
                    if (ShowDrawings)
                    {
                        RemoveDrawObject(Key(s) + "sw");
                        RemoveDrawObject(Key(s) + "swT");
                    }
                    Finish(s, "pre-" + HhmmText(PreRangeEnd) + (s.Dir < 0 ? " high " : " low ") + lv + " swept, the sweep setup takes over");
                    return;
                }
            }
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
            if (s.State == WS && rangeStartBar >= 0 && closeMin >= Hm(EntryEnd))
            {
                Finish(s, "no sweep of the pre-" + HhmmText(PreRangeEnd) + " " + (s.Dir < 0 ? "high" : "low") + " before " + HhmmText(EntryEnd));
                return;
            }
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
                // no sweep: the MSS must be firm: its move from the extreme leaves an FVG in its direction,
                // or closes through an opposite FVG (an IFVG)
                string firm = "";
                if (s.IsNoSweep)
                {
                    s.FirmIfvg = null;
                    if (FindLegFvg(s))
                    {
                        s.FirmKind = "FVG";
                        firm = ", firm: FVG " + s.FvgBottom + "-" + s.FvgTop + " at " + Time[CurrentBar - s.FvgThird].ToString("HH:mm");
                    }
                    else if (s.M.Ifvg != null && s.M.IfvgBar >= s.ExtBar && s.M.IfvgBar <= CurrentBar)
                    {
                        s.FirmKind = "IFVG";
                        s.FirmIfvg = s.M.Ifvg;
                        s.FvgFirst = -1;
                        firm = ", firm: IFVG " + s.FirmIfvg.Bottom + "-" + s.FirmIfvg.Top + " inverted at " + Time[CurrentBar - s.M.IfvgBar].ToString("HH:mm");
                    }
                    else
                        return;
                    s.NsEntryPending = true;
                }
                s.MssBar = CurrentBar;
                s.MssLevel = rf.Price;
                s.SwingBar = rf.Bar;
                s.State = SZ;
                Note(s.Name + ": MSS close " + Close[0] + " through swing " + rf.Price + firm);
            }

            if (s.State == SZ)
            {
                ModelState m = s.M;
                // no sweep: the entry is on the FVG / IFVG that made the MSS firm, straight away
                if (s.IsNoSweep && s.NsEntryPending)
                {
                    s.NsEntryPending = false;
                    if (SetNoSweepModel(s) && PriceSetup(s))
                        return;
                }
                if (m.ModelBar >= s.ExtBar && PriceSetup(s))
                    return;
                // the FVG the move from the high (sell) / low (buy) left behind ("MSS FVG")
                if (m.ModelBar < s.ExtBar && SetMssFvgModel(s, s.ExtBar) && PriceSetup(s))
                    return;
                if (CurrentBar - s.MssBar >= EntrySearchBars)
                    Finish(s, "no entry model within " + EntrySearchBars + " bars of the MSS");
                return;
            }

            if (s.State == RD)
                CheckReady(s, closeMin);
        }

        /// <summary>A side whose order is ready / working: target first, zone closed through, entry reached before 10:10.</summary>
        private void CheckReady(Side s, int closeMin)
        {
            {
                bool targetFirst = s.Dir < 0 ? Low[0] <= s.Target : High[0] >= s.Target;
                bool zoneBroken = s.Dir < 0 ? Close[0] > s.ZoneTop : Close[0] < s.ZoneBottom;
                if (CancelIfTargetFirst && targetFirst)
                {
                    CancelSide(s, "target reached before entry");
                    RemoveDrawings(s, false);
                    Finish(s, "target reached before entry");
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

        /// <summary>No-sweep MSS: the newest FVG in the MSS direction inside the move from the extreme candle to now
        /// (bearish for a sell: candle 1 low above candle 3 high), at least "Min FVG size" ticks.</summary>
        private bool FindLegFvg(Side s)
        {
            double min = Math.Max(MinFvgTicks, 1) * TickSize - 1e-9;
            for (int k = CurrentBar; k >= s.ExtBar + 2; k--)
            {
                int a3 = CurrentBar - k, a1 = a3 + 2;
                double gap = s.Dir < 0 ? Low[a1] - High[a3] : Low[a3] - High[a1];
                if (gap >= min)
                {
                    s.FvgFirst = k - 2;
                    s.FvgThird = k;
                    s.FvgTop = s.Dir < 0 ? Low[a1] : Low[a3];
                    s.FvgBottom = s.Dir < 0 ? High[a3] : High[a1];
                    return true;
                }
            }
            return false;
        }

        /// <summary>Break-even: once the open trade is "Break-even after" points in profit (counted from the candle after
        /// the fill candle), move its stop to the entry (+ offset) if price closed at least a tick beyond that level.</summary>
        /// <summary>Scenario report: remember each closed trade (gross points and money, before commission).</summary>
        private void RecordTrade(Side s)
        {
            double pts = (lastExitPrice - s.FillPrice) * s.Dir;
            ReportTrade r = new ReportTrade();
            r.Scenario = s.Scenario;
            r.Month = curDate.ToString("yyyy-MM");
            r.Points = pts;
            r.Money = pts * Instrument.MasterInstrument.PointValue * Contracts;
            r.Be = s.BeDone && lastExitKind == 2;
            report.Add(r);
        }

        private static string Money(double v)
        {
            return (v < 0 ? "-$" : "+$") + Math.Abs(v).ToString("#,0");
        }

        /// <summary>Print trades, win rate, points, money, profit factor and drawdown by scenario and direction, and by month.</summary>
        private void PrintReport(string title)
        {
            if (!PrintScenarioReport || report.Count == 0)
                return;
            Print("");
            Print("=== TfsFlipperStrategy scenario report (" + title + "; gross, before commission) ===");
            Print(string.Format("{0,-26} {1,6} {2,5} {3,6} {4,4} {5,6} {6,9} {7,10} {8,6} {9,10}", "Scenario", "Trades", "Wins", "Losses", "BE", "Win%", "Points", "Money", "PF", "Max DD"));
            List<string> keys = new List<string>();
            foreach (Side sd in sides)
                if (!keys.Contains(sd.Scenario))
                    keys.Add(sd.Scenario);
            keys.Add("All");
            foreach (string key in keys)
            {
                int n = 0, w = 0, l = 0, b = 0;
                double pts = 0, money = 0, gw = 0, gl = 0, eq = 0, peak = 0, dd = 0;
                foreach (ReportTrade r in report)
                {
                    if (key != "All" && r.Scenario != key)
                        continue;
                    n++;
                    if (r.Be && Math.Abs(r.Points) < 1e-9) b++;
                    else if (r.Points > 0) w++;
                    else l++;
                    pts += r.Points;
                    money += r.Money;
                    if (r.Money > 0) gw += r.Money; else gl -= r.Money;
                    eq += r.Money;
                    peak = Math.Max(peak, eq);
                    dd = Math.Max(dd, peak - eq);
                }
                if (n == 0)
                    continue;
                string pf = gl > 0 ? (gw / gl).ToString("0.00") : (gw > 0 ? "inf" : "-");
                Print(string.Format("{0,-26} {1,6} {2,5} {3,6} {4,4} {5,6} {6,9} {7,10} {8,6} {9,10}", key, n, w, l, b,
                                    (100.0 * w / n).ToString("0") + "%", pts.ToString("0.00"), Money(money), pf, "-$" + dd.ToString("#,0")));
            }
            Print("By month:");
            List<string> months = new List<string>();
            foreach (ReportTrade r in report)
                if (!months.Contains(r.Month))
                    months.Add(r.Month);
            foreach (string m in months)
            {
                int n = 0, w = 0;
                double money = 0;
                foreach (ReportTrade r in report)
                    if (r.Month == m)
                    {
                        n++;
                        if (r.Points > 0) w++;
                        money += r.Money;
                    }
                Print(string.Format("  {0}: {1} trades, {2} wins, {3}", m, n, w, Money(money)));
            }
        }

        private void BreakEven()
        {
            Side s = working;
            if (BreakEvenPoints <= 0 || s == null || s.State != IT || s.BeDone || Position.MarketPosition == MarketPosition.Flat)
                return;
            if (CurrentBar < s.FillBar + 2)
                return;
            s.Best = s.Dir > 0 ? Math.Max(s.Best, High[0]) : Math.Min(s.Best, Low[0]);
            double fav = (s.Best - s.FillPrice) * s.Dir;
            double be = Instrument.MasterInstrument.RoundToTickSize(s.FillPrice + s.Dir * BreakEvenOffsetPoints);
            if (fav < BreakEvenPoints - 1e-9 || (Close[0] - be) * s.Dir < TickSize - 1e-9)
                return;
            SetStopLoss(s.Signal, CalculationMode.Price, be, false);
            s.Stop = be;
            s.BeDone = true;
            s.BeBar = CurrentBar;
            Note(s.Name + ": +" + fav + " points, stop moved to break-even " + Px(be));
        }

        /// <summary>Entry "MSS FVG": the newest FVG of the move (sell: bearish FVG, candle 1 low above candle 3 high, in the
        /// drop; buy: bullish FVG, candle 1 high below candle 3 low, in the rally), at least "Min FVG size", from candle
        /// fromBar on, that no candle has closed through since it formed and that was not used before. The limit goes
        /// at its midpoint; the zone is the FVG.</summary>
        private bool SetMssFvgModel(Side s, int fromBar)
        {
            if (s.Dir < 0 ? !SellMssFvgEntry : !BuyMssFvgEntry)
                return false;
            double min = Math.Max(MinFvgTicks, 1) * TickSize - 1e-9;
            for (int k = CurrentBar; k >= fromBar + 2 && k > s.FvgUsedThird; k--)
            {
                int a3 = CurrentBar - k, a1 = a3 + 2;
                double top = s.Dir < 0 ? Low[a1] : Low[a3];
                double bottom = s.Dir < 0 ? High[a3] : High[a1];
                if (top - bottom < min)
                    continue;
                bool closedThrough = false;
                for (int j = a3 - 1; j >= 0 && !closedThrough; j--)
                    if (s.Dir < 0 ? Close[j] > top : Close[j] < bottom)
                        closedThrough = true;
                if (closedThrough)
                    continue;
                ModelState m = s.M;
                m.ModelBar = CurrentBar;
                m.ModelName = "MSS FVG";
                m.ZoneTop = top;
                m.ZoneBottom = bottom;
                m.Edge = Instrument.MasterInstrument.RoundToTickSize((top + bottom) / 2);
                m.ZoneStart = k - 2;
                m.ModelCisdRun = -1;
                m.ModelCisdBar = -1;
                s.FvgUsedThird = k;
                return true;
            }
            return false;
        }

        /// <summary>No-sweep entry on the zone that made the MSS firm: the FVG of the MSS move (limit at its midpoint), if no
        /// candle has closed through it since it formed, else the IFVG (limit at the edge price reaches first on the retest:
        /// its top for a buy, its bottom for a sell).</summary>
        private bool SetNoSweepModel(Side s)
        {
            ModelState m = s.M;
            int d = s.Dir;
            if (s.FirmKind == "FVG" && s.FvgThird >= 0 && s.FvgThird > s.FvgUsedThird)
            {
                bool closedThrough = false;
                for (int j = CurrentBar - s.FvgThird - 1; j >= 0 && !closedThrough; j--)
                    if (d > 0 ? Close[j] < s.FvgBottom : Close[j] > s.FvgTop)
                        closedThrough = true;
                if (!closedThrough)
                {
                    m.ModelBar = CurrentBar;
                    m.ModelName = "MSS FVG";
                    m.ZoneTop = s.FvgTop;
                    m.ZoneBottom = s.FvgBottom;
                    m.Edge = Instrument.MasterInstrument.RoundToTickSize((s.FvgTop + s.FvgBottom) / 2);
                    m.ZoneStart = s.FvgFirst;
                    m.ModelCisdRun = -1;
                    m.ModelCisdBar = -1;
                    s.FvgUsedThird = s.FvgThird;
                    return true;
                }
            }
            if (s.FirmIfvg != null)
            {
                EntryFvg f = s.FirmIfvg;
                m.ModelBar = CurrentBar;
                m.ModelName = "MSS IFVG";
                m.ZoneTop = f.Top;
                m.ZoneBottom = f.Bottom;
                m.Edge = d > 0 ? f.Top : f.Bottom;
                m.ZoneStart = Math.Max(0, f.CreatedBar - 2);
                m.ModelCisdRun = -1;
                m.ModelCisdBar = -1;
                return true;
            }
            return false;
        }

        /// <summary>Continuation: the move that broke the level starts at the last swing high (sell) / low (buy) before the break.</summary>
        private int ContLegStart(Side s)
        {
            Swing sh = LatestSwing(s.Dir < 0 ? swingHighs : swingLows, s.BreakBar);
            return sh != null ? sh.Bar : Math.Max(0, s.BreakBar - 5);
        }

        /// <summary>Price the trade from the latest entry model: entry at the zone edge, stop and target.</summary>
        private bool PriceSetup(Side s)
        {
            ModelState m = s.M;
            int sgn = s.Dir;
            double entry = Instrument.MasterInstrument.RoundToTickSize(m.Edge);
            if ((entry - s.Ext) * sgn <= 0)
                return false;   // no room between the zone and the extreme
            // stop: "Stop buffer" beyond the high (sell) / low (buy), at least "Min stop" and at most "Max stop" from the entry
            double swingStop = s.Ext - sgn * StopBufferPoints;
            double risk = (entry - swingStop) * sgn;
            double dist = Math.Min(MaxStopPoints, Math.Max(MinStopPoints, risk));
            double stop = entry - sgn * dist;
            double ticks = stop / TickSize;
            stop = (sgn > 0 ? Math.Floor(ticks + 1e-9) : Math.Ceiling(ticks - 1e-9)) * TickSize;
            s.Entry = entry;
            s.Stop = Instrument.MasterInstrument.RoundToTickSize(stop);
            s.Target = Instrument.MasterInstrument.RoundToTickSize(entry + sgn * TargetPoints);
            s.ZoneTop = m.ZoneTop;
            s.ZoneBottom = m.ZoneBottom;
            s.Model = m.ModelName;
            s.ZoneStart = m.ZoneStart;
            s.CisdRun = m.ModelCisdRun;
            s.CisdBar = m.ModelCisdBar;
            s.CisdLevel = m.ModelCisdLevel;
            s.ReadyBar = CurrentBar;
            s.PricedBar = -1;
            s.InitialStop = s.Stop;
            s.BeDone = false;
            s.BeBar = -1;
            s.State = RD;
            Note(string.Format("{0}: {1} [{2}-{3}] -> entry {4} stop {5} target {6}", s.Name, s.Model, m.ZoneBottom, m.ZoneTop,
                               s.Entry, s.Stop, s.Target));
            return true;
        }

        /// <summary>Continuation: a 1-minute candle closes beyond the pre-10:00 high (buy) / low (sell) from 10:00 and the
        /// break holds (no close back inside). After a pullback, the next TFS entry model in the break direction gives
        /// the limit order; the stop is beyond the pullback extreme (lowest low / highest high since the break), 40-100 points.</summary>
        private void StepCont(Side s, int startMin, int closeMin)
        {
            if (s.State == IT || s.State == DN)
                return;
            int d = s.Dir;
            double level = d > 0 ? pHi : pLo;
            int levelBar = d > 0 ? pHiBar : pLoBar;
            string what = "pre-" + HhmmText(PreRangeEnd) + (d > 0 ? " high " : " low ");

            // orders work from 10:10:00 to 11:00:00; no new break after 11:00
            if (closeMin >= Hm(EntryEnd) && rangeStartBar >= 0)
            {
                if (s.State == WB)
                {
                    Finish(s, s.TradeNo > 0 ? "entry window over" : "no break of the " + what.TrimEnd() + " before " + HhmmText(EntryEnd));
                    return;
                }
                CancelSide(s, "entry window over");
                RemoveDrawings(s, false);
                Finish(s, "entry window over");
                return;
            }

            if (s.State == WB)
            {
                if (levelBar < 0 || startMin < Hm(RangeStart) || startMin >= Hm(RangeEnd))
                    return;
                bool beyond = d > 0 ? Close[0] > level : Close[0] < level;
                if (s.NeedInside)
                {
                    if (!beyond)
                        s.NeedInside = false;
                    return;
                }
                if (!beyond)
                    return;
                s.State = SZ;
                s.BreakBar = CurrentBar;
                s.ExtBar = CurrentBar;
                s.BreakLevel = level;
                s.BreakHigh = High[0];
                s.BreakLow = Low[0];
                s.Ext = d > 0 ? double.MaxValue : double.MinValue;
                Note(s.Name + ": close " + Close[0] + (d > 0 ? " above the " : " below the ") + what + level + ", continuation armed");
                return;
            }

            // the break must hold: a close back inside the pre-10:00 range ends this continuation
            if (d > 0 ? !(Close[0] > s.BreakLevel) : !(Close[0] < s.BreakLevel))
            {
                CancelSide(s, "close back inside");
                Note(s.Name + ": close " + Close[0] + " back inside the " + what + s.BreakLevel + ", waiting for a new break");
                RemoveDrawings(s, true);
                ClearModel(s.M);
                s.State = WB;
                s.BreakBar = -1;
                return;
            }

            if (s.State == SZ)
            {
                // pullback extreme since the break (the candles after the break candle)
                if (CurrentBar > s.BreakBar)
                    s.Ext = d > 0 ? Math.Min(s.Ext, Low[0]) : Math.Max(s.Ext, High[0]);
                if (CurrentBar > s.BreakBar && s.M.ModelBar > s.BreakBar)
                    PriceSetup(s);
                else if (CurrentBar > s.BreakBar && SetMssFvgModel(s, ContLegStart(s)))
                {
                    // the stop goes beyond the pullback extreme, and at least beyond the FVG (top for a sell, bottom for a buy)
                    double keep = s.Ext;
                    s.Ext = d < 0 ? Math.Max(s.Ext, s.M.ZoneTop) : Math.Min(s.Ext, s.M.ZoneBottom);
                    if (!PriceSetup(s))
                        s.Ext = keep;
                }
                return;
            }

            if (s.State == RD)
                CheckReady(s, closeMin);
        }

        /// <summary>Send ready orders inside the entry window; one direction at a time. Orders go in at the close
        /// of a candle that ends at 10:10 or later (so none can fill before 10:10) and before 11:00.</summary>
        private void ManageOrders(int closeMin)
        {
            bool inWindow = closeMin >= Hm(EntryStart) && closeMin < Hm(EntryEnd);
            if (!inWindow || working != null || Position.MarketPosition != MarketPosition.Flat || tradesToday >= MaxTradesPerDay)
                return;
            foreach (Side s in sides)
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
                string signal = s.Signal;
                SetStopLoss(signal, CalculationMode.Price, s.Stop, false);
                SetProfitTarget(signal, CalculationMode.Price, s.Target);
                bool marketable = s.Dir > 0 ? s.Entry >= Close[0] : s.Entry <= Close[0];
                if (s.Dir > 0)
                {
                    if (marketable) EnterLong(0, Contracts, signal);
                    else EnterLongLimit(0, true, Contracts, s.Entry, signal);
                }
                else
                {
                    if (marketable) EnterShort(0, Contracts, signal);
                    else EnterShortLimit(0, true, Contracts, s.Entry, signal);
                }
                working = s;
                s.PricedBar = CurrentBar;
                Note(string.Format("{0}: {1} {2} x{3} @ {4} ({5}) stop {6} target {7}", s.Name, s.Dir > 0 ? "BUY" : "SELL",
                                   marketable ? "market" : "limit", Contracts, s.Entry, s.Model, s.Stop, s.Target));
                return;
            }
        }

        private void CancelSide(Side s, string why)
        {
            if (working == s && entryOrder != null && !Order.IsTerminalState(entryOrder.OrderState))
            {
                CancelOrder(entryOrder);
                Note(s.Name + ": order cancelled (" + why + ")");
            }
            if (working == s && Position.MarketPosition == MarketPosition.Flat)
                working = null;
        }

        private void Finish(Side s, string reason)
        {
            if (s.State != DN)
                Note(s.Name + ": done (" + reason + ")");
            // a no-sweep attempt that did not become a trade leaves nothing on the chart
            if (s.IsNoSweep && s.State != DN && s.State != IT && ShowDrawings)
            {
                RemoveDrawings(s, true);
                RemoveDrawObject(Key(s) + "sw");
                RemoveDrawObject(Key(s) + "swT");
            }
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
            return "tfsC_" + dayKey + "_" + (s.IsCont ? "K" : s.IsFlip ? "F" : s.IsNoSweep ? "M" : "") + (s.Dir < 0 ? "S" : "B") + s.TradeNo + "_";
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

        /// <summary>A frozen copy of a brush at the given opacity (%).</summary>
        private static Brush Fade(Brush b, int opacityPct)
        {
            Brush c = b.Clone();
            c.Opacity = Math.Max(0, Math.Min(100, opacityPct)) / 100.0;
            c.Freeze();
            return c;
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
            }

            // pre-10:00 high / low: solid 1-pixel lines from 7:00 to 10:00 (labels say "swept" once taken, until 12:00)
            if ((RequirePreSweep || TradeContinuation) && startMin >= Hm(PreRangeStart) && startMin < Hm(RangeEnd))
            {
                // the 7:00-10:00 range as a light box, its high / low lines as the edges
                if (pHiBar >= 0 && pLoBar >= 0)
                    Draw.Rectangle(this, "tfsC_" + dayKey + "_preBox", false, Ago(preStartBar), pHi, Ago(preEndBar), pLo,
                                   Brushes.Transparent, Brushes.Gray, 8);
                DrawPreLevel(-1, pHiBar, pHi);
                DrawPreLevel(1, pLoBar, pLo);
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

            foreach (Side sd in sides)
                DrawSide(sd);

            if (State == State.Realtime || CurrentBar >= Bars.Count - 2)
                DrawStatus();
        }

        private void DrawPreLevel(int dir, int bar, double level)
        {
            if (bar < 0)
                return;
            string k = "tfsC_" + dayKey + (dir < 0 ? "_preH" : "_preL");
            Brush c = dir < 0 ? Brushes.Orange : Brushes.DodgerBlue;
            bool swept = rangeStartBar >= 0 && (dir < 0 ? cHi > level : cLo < level);
            Draw.Line(this, k, false, Ago(preStartBar), level, Ago(preEndBar), level, c, DashStyleHelper.Solid, 1);
            DrawLabel(k + "T", "Pre-" + HhmmText(PreRangeEnd) + (dir < 0 ? " high " : " low ") + Px(level) + (swept ? "  swept" : ""),
                      Ago(bar), level, dir < 0 ? 1 : -1, c);
        }

        private void DrawSide(Side s)
        {
            string k = Key(s);
            int d = s.Dir;
            Brush side = d < 0 ? Brushes.Orange : Brushes.DodgerBlue;
            if (s.IsCont)
                side = d < 0 ? Brushes.OrangeRed : Brushes.DeepSkyBlue;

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
                DrawOrderLines(s, s.CloseKey, lastExitKind, lastExitPrice);
                s.PricedBar = -1;
            }

            if (s.State == WS || s.State == DN || s.State == WR || s.State == WB || s.ExtBar < 0)
                return;

            // continuation: the break candle
            if (s.IsCont && s.BreakBar >= 0 && (s.State == SZ || s.State == RD))
            {
                int a = Ago(s.BreakBar);
                if (d > 0) Draw.TriangleUp(this, k + "brk", false, a, s.BreakLow - 2 * TickSize, side);
                else Draw.TriangleDown(this, k + "brk", false, a, s.BreakHigh + 2 * TickSize, side);
                DrawLabel(k + "brkT", (d > 0 ? "Break above " : "Break below ") + Px(s.BreakLevel), a, d > 0 ? s.BreakLow : s.BreakHigh,
                          d > 0 ? -2 : 2, side);
            }

            // sweep: the side's current extreme (range high for a sell, range low for a buy)
            if (!s.IsCont && (s.State == WM || s.State == SZ || s.State == RD))
            {
                int a = Ago(s.ExtBar);
                if (d < 0) Draw.TriangleDown(this, k + "sw", false, a, s.Ext + 2 * TickSize, side);
                else Draw.TriangleUp(this, k + "sw", false, a, s.Ext - 2 * TickSize, side);
                string what = s.IsFlip ? (d < 0 ? "Flip sell, high " : "Flip buy, low ")
                            : s.IsNoSweep ? (d < 0 ? "High (no sweep) " : "Low (no sweep) ")
                            : (d < 0 ? "Sell sweep " : "Buy sweep ");
                DrawLabel(k + "swT", what + Px(s.Ext), a, s.Ext, d < 0 ? 2 : -2, side);
            }

            // MSS: close through the last swing before the extreme
            if (s.MssBar >= 0 && s.SwingBar >= 0 && s.State != WM)
            {
                Draw.Line(this, k + "mss", false, Ago(s.SwingBar), s.MssLevel, Ago(s.MssBar), s.MssLevel, Brushes.Aqua,
                          DashStyleHelper.Solid, 1);
                DrawLabel(k + "mssT", (s.IsNoSweep ? "Firm MSS " : "MSS ") + Px(s.MssLevel), Ago(s.SwingBar), s.MssLevel, d, Brushes.Aqua);
                // no sweep: the FVG that makes the MSS firm
                if (s.IsNoSweep && s.FirmKind == "FVG" && s.FvgFirst >= 0)
                    Draw.Rectangle(this, k + "fvg", false, Ago(s.FvgFirst), s.FvgTop, Ago(s.FvgThird), s.FvgBottom,
                                   Brushes.Transparent, Brushes.Aqua, 30);
            }

            if (s.State != RD && !(s.State == IT && s.FillPending))
            {
                if (s.State == IT)
                    DrawOrderLines(s, k, 0, 0);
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
                bool fvgModel = s.Model == "MSS FVG";
                Brush zc = brk ? Brushes.Silver : fvgModel ? (d < 0 ? Brushes.OrangeRed : Brushes.DeepSkyBlue) : Brushes.Gold;
                Draw.Rectangle(this, k + "zone", false, Ago(s.ZoneStart), s.ZoneTop, 0, s.ZoneBottom, Brushes.Transparent, zc, 25);
                // name inside the zone, in the middle
                DrawLabel(k + "zoneT", brk ? "Breaker" : fvgModel ? "FVG" : "IFVG", Ago((s.ZoneStart + CurrentBar) / 2), (s.ZoneTop + s.ZoneBottom) / 2, 0, zc);
            }

            DrawOrderLines(s, k, 0, 0);

            if (s.FillPending)
            {
                s.FillPending = false;
                if (d > 0) Draw.ArrowUp(this, k + "fill", false, 0, Low[0] - 2 * TickSize, Brushes.LimeGreen);
                else Draw.ArrowDown(this, k + "fill", false, 0, High[0] + 2 * TickSize, Brushes.Red);
            }
        }

        /// <summary>Entry, stop and target as solid 1-pixel lines from the bar they were set to now (or the exit),
        /// each with its price written on the line (no box). exitKind 1/2/3: the target / stop was hit, or flattened.</summary>
        private void DrawOrderLines(Side s, string k, int exitKind, double exitPrice)
        {
            if (s.PricedBar < 0)
                return;
            int a = Ago(s.PricedBar);
            int mid = Ago((s.PricedBar + CurrentBar) / 2);
            bool be = s.BeBar >= 0;
            string en = (s.Dir > 0 ? "Buy " : "Sell ") + Px(s.Entry);
            string sl = "Stop " + Px(s.InitialStop);
            string bt = "Break-even " + Px(s.Stop);
            string tp = "Target " + Px(s.Target);
            if (exitKind == 1) tp += "  hit";
            else if (exitKind == 2 && be) bt += "  hit";
            else if (exitKind == 2) sl += "  hit";
            else if (exitKind == 3) en += "  flat at " + Px(exitPrice);
            Draw.Line(this, k + "en", false, a, s.Entry, 0, s.Entry, enBrush, DashStyleHelper.Solid, 1);
            // the first stop runs until it was moved to break-even
            int slEnd = be ? Ago(s.BeBar) : 0;
            Draw.Line(this, k + "sl", false, a, s.InitialStop, slEnd, s.InitialStop, slBrush, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "tp", false, a, s.Target, 0, s.Target, tpBrush, DashStyleHelper.Solid, 1);
            LineText(k + "enT", en, mid, s.Entry, enBrush);
            LineText(k + "slT", sl, Ago((s.PricedBar + (be ? s.BeBar : CurrentBar)) / 2), s.InitialStop, slBrush);
            LineText(k + "tpT", tp, mid, s.Target, tpBrush);
            if (be)
            {
                Draw.Line(this, k + "be", false, Ago(s.BeBar), s.Stop, 0, s.Stop, slBrush, DashStyleHelper.Solid, 1);
                LineText(k + "beT", bt, Ago((s.BeBar + CurrentBar) / 2), s.Stop, slBrush);
            }
        }

        /// <summary>Remove the drawings of an attempt that did not become a trade.</summary>
        private void RemoveDrawings(Side s, bool includingMss)
        {
            if (!ShowDrawings)
                return;
            string k = Key(s);
            string[] parts = includingMss
                ? new[] { "mss", "mssT", "fvg", "brk", "brkT", "cisd", "cisdT", "zone", "zoneT", "en", "enT", "sl", "slT", "tp", "tpT", "be", "beT" }
                : new[] { "cisd", "cisdT", "zone", "zoneT", "en", "enT", "sl", "slT", "tp", "tpT", "be", "beT" };
            foreach (string p in parts)
                RemoveDrawObject(k + p);
            // a trade that just closed still needs its lines finished (they belong to the previous key)
            if (!s.ClosePending)
                s.PricedBar = -1;
        }

        private string StateText(Side s)
        {
            switch (s.State)
            {
                case WS:
                    if (!RequirePreSweep)
                        return "waiting for " + HhmmText(RangeStart);
                    if ((s.Dir < 0 ? pHiBar : pLoBar) < 0)
                        return "waiting for the pre-" + HhmmText(PreRangeEnd) + " range";
                    return "waiting for a sweep of the pre-" + HhmmText(PreRangeEnd) + " " + (s.Dir < 0 ? "high " + Px(pHi) : "low " + Px(pLo));
                case WM: return s.IsFlip ? (s.Dir > 0 ? "low " : "high ") + Px(s.Ext) + " after the stop, waiting for the MSS"
                              : s.IsNoSweep ? (s.Dir > 0 ? "low " : "high ") + Px(s.Ext) + " since " + HhmmText(RangeStart) + " (no sweep), waiting for a firm MSS"
                                         : "sweep " + Px(s.Ext) + ", waiting for the MSS";
                case SZ: return s.IsCont ? "break held, waiting for a pullback and an entry model" : "MSS done, waiting for an entry model";
                case RD: return (working == s ? "order working: " : s.PricedBar < 0 && lastCloseMin < Hm(EntryStart)
                                    ? "ready, order at " + HhmmText(EntryStart) + ": " : "ready: ")
                                + (s.Dir > 0 ? "buy " : "sell ") + Px(s.Entry) + "  stop " + Px(s.Stop) + "  target " + Px(s.Target);
                case IT: return "in the trade";
                case WR: return "waiting for a new range " + (s.Dir < 0 ? "high" : "low");
                case WB:
                    if ((s.Dir > 0 ? pHiBar : pLoBar) < 0)
                        return "waiting for the pre-" + HhmmText(PreRangeEnd) + " range";
                    if (s.NeedInside)
                        return "waiting for a close back inside, then a new break";
                    return "waiting for a close " + (s.Dir > 0 ? "above the pre-" + HhmmText(PreRangeEnd) + " high " + Px(pHi) : "below the pre-" + HhmmText(PreRangeEnd) + " low " + Px(pLo));
                default: return "done";
            }
        }

        private void DrawStatus()
        {
            string text = "TFS Setup C (" + HhmmText(RangeStart) + "-" + HhmmText(RangeEnd) + ", orders "
                        + HhmmText(EntryStart) + "-" + HhmmText(EntryEnd) + ")\n"
                        + (RequirePreSweep && pHiBar >= 0 ? "Pre-" + HhmmText(PreRangeEnd) + " high / low: " + Px(pHi) + " / " + Px(pLo) + "\n" : "")
                        + (rangeStartBar >= 0 && cHi > cLo ? "Range high / low: " + Px(cHi) + " / " + Px(cLo) + "\n" : "")
                        + "Sell (reversal): " + StateText(sell) + "\n"
                        + "Buy (reversal): " + StateText(buy) + "\n"
                        + (TradeContinuation ? "Buy (continuation): " + StateText(contBuy) + "\n"
                                             + "Sell (continuation): " + StateText(contSell) + "\n" : "")
                        + (TradeNoSweepMss && RequirePreSweep ? "Sell (firm MSS, no sweep): " + StateText(nsSell) + "\n"
                                                              + "Buy (firm MSS, no sweep): " + StateText(nsBuy) + "\n" : "")
                        + (flipBuy.State != DN || flipBuy.TradeNo > 0 ? "Buy (flip after the sell stop): " + StateText(flipBuy) + "\n" : "")
                        + (flipSell.State != DN || flipSell.TradeNo > 0 ? "Sell (flip after the buy stop): " + StateText(flipSell) + "\n" : "")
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
            if (orderState == OrderState.Filled && (order.Name == "Profit target" || order.Name == "Stop loss" || order.Name == "TFS C flatten"))
            {
                lastExitKind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : 3;
                lastExitPrice = averageFillPrice;
            }
            bool ours = false;
            foreach (Side sd in sides)
                if (order.Name == sd.Signal)
                    ours = true;
            if (!ours)
                return;
            entryOrder = order;
            if (!Order.IsTerminalState(orderState))
                return;
            entryOrder = null;
            if (working == null)
                return;
            if (orderState == OrderState.Filled || filled > 0)
            {
                tradesToday++;
                working.State = IT;
                working.FillPending = true;
                working.FillBar = CurrentBar;
                working.FillPrice = averageFillPrice;
                working.Best = averageFillPrice;
                working.BeDone = false;
                working.BeBar = -1;
                posSignal = working.Signal;
                Note(working.Name + ": filled at " + averageFillPrice);
                // a side in the same direction must not trade the same zone again: it needs a new entry model
                foreach (Side s in sides)
                    if (s != working && s.Dir == working.Dir && s.State == RD)
                    {
                        RemoveDrawings(s, false);
                        ClearModel(s.M);
                        s.State = SZ;
                        Note(s.Name + ": same zone just filled for " + working.Name + ", waiting for a new entry model");
                    }
                // max trades reached: every other side is done
                foreach (Side s in sides)
                    if (s != working && (s.State <= RD || s.State == WR || s.State == WB) && tradesToday >= MaxTradesPerDay)
                    {
                        if (s.State == SZ || s.State == RD)
                            RemoveDrawings(s, false);
                        Finish(s, "max trades for the day reached");
                    }
            }
            else
                working = null;   // cancelled / rejected without a fill
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            if (marketPosition == MarketPosition.Flat && working != null && working.State == IT)
            {
                Side s = working;
                working = null;
                RecordTrade(s);
                s.ClosePending = true;
                s.CloseKey = Key(s);
                s.TradeNo++;
                if (s.IsFlip)
                    Finish(s, "trade closed");
                else if (!s.IsCont && !s.IsNoSweep && lastExitKind == 2 && !s.BeDone && FlipAfterStop && tradesToday < MaxTradesPerDay && lastCloseMin < Hm(EntryEnd))
                {
                    // reversal trade stopped out: the second entry is the flip (opposite direction, own MSS)
                    Finish(s, "stopped out, flip to the " + (s.Dir < 0 ? "buy" : "sell") + " side");
                    flipPending = s.Dir < 0 ? flipBuy : flipSell;
                }
                else if (tradesToday < MaxTradesPerDay && s.IsCont)
                {
                    // another trade is allowed today: this continuation needs a new break first
                    s.State = WB;
                    s.NeedInside = true;
                    s.BreakBar = -1;
                    ClearModel(s.M);
                    Note(s.Name + ": trade closed, waiting for a close back inside and a new break");
                }
                else if (tradesToday < MaxTradesPerDay)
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
        [Display(Name = "Require sweep of the pre-10:00 high / low", Description = "Sell only after price trades above the pre-10:00 high, buy only after it trades below the pre-10:00 low.", Order = 3, GroupName = "1. Setup C")]
        public bool RequirePreSweep { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Pre-10:00 range start", Description = "HHMM New York. The pre-10:00 high / low is taken from this time to the pre-10:00 range end.", Order = 4, GroupName = "1. Setup C")]
        public int PreRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Pre-10:00 range end", Description = "HHMM New York.", Order = 5, GroupName = "1. Setup C")]
        public int PreRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade continuation (break and hold)", Description = "Also trade with a break: a candle closes beyond the pre-10:00 high (buy) / low (sell) and holds; entry on the next TFS entry model after a pullback, stop beyond the pullback extreme (min / max stop points).", Order = 6, GroupName = "1. Setup C")]
        public bool TradeContinuation { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flip after a reversal stop", Description = "When a reversal trade hits its stop, the second entry is the opposite direction: its own 1-minute MSS and entry model, stop beyond the low / high made after the stop-out (min / max stop points).", Order = 7, GroupName = "1. Setup C")]
        public bool FlipAfterStop { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade a firm MSS without a sweep", Description = "Also trade when the pre-10:00 level is not swept: from 10:00 follow the range high (sell) / low (buy); a 1-minute MSS whose move leaves an FVG or an IFVG, entry on that zone at once (FVG midpoint / IFVG edge); stop beyond that high / low (min / max stop points). Ends once the level is swept. Needs Require sweep on.", Order = 8, GroupName = "1. Setup C")]
        public bool TradeNoSweepMss { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window start", Order = 9, GroupName = "1. Setup C")]
        public int EntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window end", Order = 10, GroupName = "1. Setup C")]
        public int EntryEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 11, GroupName = "1. Setup C")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10000)]
        [Display(Name = "Target (points)", Order = 12, GroupName = "1. Setup C")]
        public double TargetPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10000)]
        [Display(Name = "Max stop (points)", Description = "The stop is never more than this from the entry.", Order = 13, GroupName = "1. Setup C")]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10000)]
        [Display(Name = "Min stop (points)", Description = "The stop is never closer than this to the entry: a tighter structural stop is widened to it.", Order = 14, GroupName = "1. Setup C")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer (points)", Description = "The stop sits this far beyond the sweep / pullback / flip high (sell) or low (buy).", Order = 15, GroupName = "1. Setup C")]
        public double StopBufferPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10000)]
        [Display(Name = "Break-even after (points)", Description = "When the trade is this many points in profit, its stop moves to the entry (+ offset). 0 = off.", Order = 16, GroupName = "1. Setup C")]
        public double BreakEvenPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Break-even offset (points)", Description = "The break-even stop is this many points beyond the entry, in profit (0 = exactly the entry).", Order = 17, GroupName = "1. Setup C")]
        public double BreakEvenOffsetPoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts", Order = 18, GroupName = "1. Setup C")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 19, GroupName = "1. Setup C")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Bars to find an entry model after the MSS", Order = 20, GroupName = "1. Setup C")]
        public int EntrySearchBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel order if target hit before fill", Order = 21, GroupName = "1. Setup C")]
        public bool CancelIfTargetFirst { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per day", Order = 22, GroupName = "1. Setup C")]
        public int MaxTradesPerDay { get; set; }

        // ---------- Entry models ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry model", Order = 1, GroupName = "2. Entry models")]
        public TfsEntryModel EntryModel { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Sell entry: FVG of the MSS move", Description = "Shorts only: when no CISD model has confirmed, sell limit at the midpoint of the bearish FVG the drop left behind (from the sweep / range / flip high to the MSS; for continuation, the drop that broke the 7:00-10:00 low). The FVG must not have been closed above.", Order = 2, GroupName = "2. Entry models")]
        public bool SellMssFvgEntry { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Buy entry: FVG of the MSS move", Description = "Longs: when no CISD model has confirmed, buy limit at the midpoint of the bullish FVG the rally left behind (from the sweep / range / flip low to the MSS; for continuation, the rally that broke the 7:00-10:00 high). The FVG must not have been closed below.", Order = 3, GroupName = "2. Entry models")]
        public bool BuyMssFvgEntry { get; set; }

        [NinjaScriptProperty]
        [Range(2, 100)]
        [Display(Name = "CISD lookback (bars)", Description = "The run the CISD flips must make the lowest low / highest high of this many bars.", Order = 4, GroupName = "2. Entry models")]
        public int CisdLookback { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Confluence window (bars)", Description = "Max bars between the CISD and the IFVG / breaker close.", Order = 5, GroupName = "2. Entry models")]
        public int ConfluenceBars { get; set; }

        [NinjaScriptProperty]
        [Range(3, 200)]
        [Display(Name = "FVG lookback for IFVG (bars)", Order = 6, GroupName = "2. Entry models")]
        public int FvgLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 7, GroupName = "2. Entry models")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker = continuous candles", Order = 8, GroupName = "2. Entry models")]
        public bool BreakerContinuousCandles { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max breaker candles", Order = 9, GroupName = "2. Entry models")]
        public int MaxBreakerCandles { get; set; }

        // ---------- Display ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "3. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Print scenario report", Description = "At the end of a backtest (and when the chart goes live): trades, win rate, points, money, profit factor and drawdown per scenario and direction, and money per month.", Order = 7, GroupName = "3. Display")]
        public bool PrintScenarioReport { get; set; }

        [Display(Name = "Show drawings", Order = 2, GroupName = "3. Display")]
        public bool ShowDrawings { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 3, GroupName = "3. Display")]
        public int BoxOpacity { get; set; }

        [Range(0, 100)]
        [Display(Name = "Entry / stop / target opacity (%)", Description = "Opacity of the entry, stop and target lines and their price text (no box).", Order = 4, GroupName = "3. Display")]
        public int OrderOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 5, GroupName = "3. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 6, GroupName = "3. Display")]
        public int StatusTextSize { get; set; }

        #endregion
    }
}
