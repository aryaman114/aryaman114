// =====================================================================================
//  TfsFlipperStrategy  -  NinjaTrader 8 strategy
//
//  Built from "TFS Price Action Trading Blueprint" (The Flipper Private Lessons Blueprint).
//
//  The model, step by step (long side; the short side is the mirror image):
//    1. ORDER FLOW (bias)  - The bias is set ONLY by a CISD (Change in State of Delivery) on
//                            the order-flow timeframe: 5 minutes by default (the PDF uses 15).
//                            A bullish CISD = bullish order flow: buys only.
//    2. SETUP (SWEEP)      - Between 09:50 and 10:20 price sweeps sell-side liquidity (previous
//                            day / week / month low, Asia or London low, M15 / H1 swing low).
//                            Taps of M15 / H1 PD arrays can also arm it ("Setup trigger").
//    3. ENTRY MODEL        - On the 1-minute chart: an MSS (a close above the last 1-minute swing
//                            high before the sweep low) plus one of the entry models:
//                              a) Inversion + CISD : a bearish FVG is closed through (IFVG)
//                                                    and a bullish CISD prints close by.
//                              b) CISD + Breaker   : a bullish CISD prints and price closes
//                                                    above the breaker: the continuous
//                                                    up-close candles before the drop.
//    4. ORDER              - Limit order on the retest of the IFVG / breaker (or market),
//                            only in discount: at or below the 0.5 of the M15 dealing range.
//                            Stop below the setup low. Target = the nearest external range
//                            liquidity (ERL: old high) that pays at least 2R.
//    5. RULES              - Entries 10:00-11:30 New York only. Max 2 trades a day; stop for
//                            the day after a win. Risk 0.5% of the account per trade.
//
//  Trades MNQ (Micro E-mini Nasdaq-100): run it on a 1-minute MNQ chart. On any other
//  instrument it places no orders ("Trade only this instrument", blank = any instrument).
//  The strategy adds its own 15-minute and 60-minute series (PD arrays, dealing range) and an
//  order-flow series (5-minute by default). All times are HHMM in the time zone named by
//  "Time zone id" (default New York); bar times are converted, so your PC time zone does not matter.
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
        Both,           // take whichever of the two models confirms first
        InversionCisd,  // IFVG + CISD only
        CisdBreaker     // CISD + breaker only
    }

    public enum TfsSetupTrigger
    {
        Either,         // a tap of an IRL zone OR a liquidity sweep arms the setup
        IrlTap,         // only a tap of an M15 / H1 FVG, OB, IFVG or opening gap
        LiquiditySweep  // only a sweep of an old high / low
    }

    public enum TfsIrlTimeframe
    {
        Both,
        M15,
        H1
    }

    public enum TfsEntryMode
    {
        LimitRetest,     // limit at the near edge of the IFVG / breaker (better R, may not fill)
        MarketOnConfirm  // market order on the close of the confirming candle (always fills)
    }

    public enum TfsTargetMode
    {
        LiquidityOrFixed, // nearest old high / low that pays at least Min R:R; if none, Fixed R:R
        LiquidityOnly,    // nearest old high / low that pays at least Min R:R; if none, no trade
        FixedR            // always Fixed R:R
    }

    public enum TfsSizingMode
    {
        RiskPercent,    // contracts = (account x risk %) / (stop distance x tick value)
        FixedContracts
    }

    public enum TfsOpenFilter
    {
        DailyOpen,      // buy only below the daily open, sell only above it (OLHC / OHLC)
        HourlyOpen,     // same, against the current hour's open
        Both,
        Off
    }

    public class TfsFlipperStrategy : Strategy
    {
        #region Private types and fields

        private const string LongSignal  = "TFS Long";
        private const string ShortSignal = "TFS Short";
        private const int M15 = 1;   // BarsInProgress of the 15-minute series
        private const int H1  = 2;   // BarsInProgress of the 60-minute series
        private const int OF  = 3;   // BarsInProgress of the order-flow series (5-minute by default)

        /// <summary>A higher-timeframe PD array: FVG, order block, IFVG or opening gap.</summary>
        private class Zone
        {
            public double Top, Bottom;
            public int Dir;               // +1 support (bullish), -1 resistance (bearish), 0 both (opening gaps)
            public string Kind;
            public int Source;            // BarsInProgress it came from; -1 = opening gap
            public bool IsFvg;            // a failed FVG turns into an IFVG
            public bool Dead;
            public DateTime Created;
            public DateTime StartTime;    // left edge when drawn
            public DateTime ExpiresDate;  // last trading date it is used (opening gaps); MaxValue otherwise
        }

        /// <summary>What armed a setup: a tapped PD array or a swept liquidity level.</summary>
        private class Trigger
        {
            public string Text;
            public bool IsZone;
            public double Top, Bottom;    // a level has Top == Bottom
            public DateTime StartTime;
        }

        /// <summary>A liquidity pool: an old high (buy-side) or old low (sell-side).</summary>
        private class Pool
        {
            public double Price;
            public int Side;              // +1 buy-side (a high), -1 sell-side (a low)
            public string Name;
            public bool IsSwing;
            public bool Taken;
            public DateTime Created;
        }

        /// <summary>A fair value gap on the chart (entry) timeframe.</summary>
        private class EntryFvg
        {
            public double Top, Bottom;
            public int Dir;               // +1 bullish FVG, -1 bearish FVG
            public int CreatedBar;
            public int InvertedBar = -1;  // bar that closed through it (it became an IFVG)
        }

        /// <summary>
        /// Change in State of Delivery for one bar series.
        /// Bearish delivery = a run of consecutive down-close candles that makes a new low.
        /// A bullish CISD is the first close ABOVE the open of the first candle of that run.
        /// Bullish delivery / bearish CISD is the mirror image.
        /// </summary>
        private class CisdTracker
        {
            public int Lookback;          // the run must make the lowest low / highest high of this many bars

            private bool inDown, downNewLow;
            private double downOpen, downLow;
            private int downStart;
            private bool inUp, upNewHigh;
            private double upOpen, upHigh;
            private int upStart;

            public double BullLevel = double.NaN;  // armed bullish CISD level
            public double BullExtreme;
            public int BullRunStart, BullRunEnd;
            public double BearLevel = double.NaN;  // armed bearish CISD level
            public double BearExtreme;
            public int BearRunStart, BearRunEnd;

            // details of the CISD returned by the latest Update()
            public double FiredLevel, FiredExtreme;
            public int FiredRunStart, FiredRunEnd;

            /// <returns>+1 bullish CISD on this bar, -1 bearish CISD, 0 none.</returns>
            public int Update(int bar, double o, double h, double l, double c, double prevLowest, double prevHighest)
            {
                int signal = 0;

                if (!double.IsNaN(BullLevel) && c > BullLevel)
                {
                    signal = 1;
                    FiredLevel = BullLevel; FiredExtreme = BullExtreme;
                    FiredRunStart = BullRunStart; FiredRunEnd = BullRunEnd;
                    BullLevel = double.NaN;
                }
                else if (!double.IsNaN(BearLevel) && c < BearLevel)
                {
                    signal = -1;
                    FiredLevel = BearLevel; FiredExtreme = BearExtreme;
                    FiredRunStart = BearRunStart; FiredRunEnd = BearRunEnd;
                    BearLevel = double.NaN;
                }

                if (c < o)
                {
                    if (!inDown) { inDown = true; downOpen = o; downLow = l; downStart = bar; downNewLow = false; }
                    else downLow = Math.Min(downLow, l);
                    if (l < prevLowest) downNewLow = true;
                    if (downNewLow)
                    {
                        BullLevel = downOpen; BullExtreme = downLow;
                        BullRunStart = downStart; BullRunEnd = bar;
                    }
                    inUp = false;
                }
                else if (c > o)
                {
                    if (!inUp) { inUp = true; upOpen = o; upHigh = h; upStart = bar; upNewHigh = false; }
                    else upHigh = Math.Max(upHigh, h);
                    if (h > prevHighest) upNewHigh = true;
                    if (upNewHigh)
                    {
                        BearLevel = upOpen; BearExtreme = upHigh;
                        BearRunStart = upStart; BearRunEnd = bar;
                    }
                    inDown = false;
                }
                return signal;
            }
        }

        /// <summary>An armed setup waiting for the entry model to confirm.</summary>
        private class Setup
        {
            public int Dir;
            public int ArmBar, ExtremeBar, LastTriggerBar;
            public double Extreme;
            public string Reason;
            public Trigger First;
            public int CisdBar = -1, CisdRunStart = -1;
            public int MssBar = -1, MssSwingBar = -1;   // 1-minute market structure shift
            public double MssLevel;
            public int ModelBar = -1;                   // entry model confirmed, waiting for / with the MSS
            public bool ModelInv, ModelBrk;
            public double CisdLevel;
            public int IfvgBar = -1;
            public EntryFvg Ifvg;
            public bool HasBreaker;
            public double BreakerTop, BreakerBottom;
            public int BreakerIdx = -1;   // the breaker candle
            public int BreakerBar = -1;   // the bar that closed through it
        }

        /// <summary>The order that is working or the position that is open.</summary>
        private class TradePlan
        {
            public int Dir;
            public double Entry, Stop, Target, FillPrice, BestPrice;
            public int Qty, PlacedBar;
            public string Model, TargetName;
            public bool BeMoved;
            public string DrawTag;
            public int DrawStartBar;
        }

        private TimeZoneInfo nyTz;
        private CisdTracker biasCisd, entryCisd;
        private int bias;                       // +1 bullish order flow, -1 bearish, 0 neutral
        private DateTime biasTime;
        private int lockedBias;                 // order flow as it was at the lock time (10:10) today
        private DateTime lockedBiasTime;
        private int lastStructureBreak;         // +1 last M15 break was above a swing high, -1 below a swing low
        private double m15SwingHigh = double.NaN, m15SwingLow = double.NaN;
        private bool m15HighBroken, m15LowBroken;
        private DateTime m15SwingHighTime, m15SwingLowTime;
        private int smtBip = -1;
        private bool instrumentOk = true;

        private readonly List<Zone> zones = new List<Zone>();
        private readonly List<Pool> pools = new List<Pool>();
        private readonly List<EntryFvg> entryFvgs = new List<EntryFvg>();
        private readonly List<EntryFvg> invertedThisBar = new List<EntryFvg>();

        /// <summary>A confirmed 1-minute swing high / low (fractal), used for the MSS.</summary>
        private class Swing1
        {
            public int Bar;
            public double Price;
            public bool IsHigh;
        }
        private readonly List<Swing1> swings1 = new List<Swing1>();
        private readonly int[] lastBullObBar = new int[3];
        private readonly int[] lastBearObBar = new int[3];

        // calendar (New York time; a trading day starts at 18:00)
        private DateTime curDay = DateTime.MinValue, curWeek = DateTime.MinValue, curTradingDate;
        private int curMonth = -1;
        private bool dayFull, weekFull, monthFull;
        private double dayHigh, dayLow, weekHigh, weekLow, monthHigh, monthLow;
        private double prevBarClose = double.NaN;
        private bool inAsia, inLondon;
        private double asiaHigh, asiaLow, londonHigh, londonLow;
        private double dailyOpen = double.NaN, hourOpen = double.NaN;
        private long curHourKey = -1;

        // setup / trade state
        private Setup setup;
        private TradePlan plan;
        private Order entryOrder;
        private int tradesToday;
        private bool doneForDay;
        private string doneReason = "";
        private bool awaitingResult;
        private int tradeCountAtEntry;
        private string lastFilledOrderId = "";
        private string lastNote = "";
        private int drawId;
        private Brush statusTextBrush;
        private SimpleFont statusFont;
        private SimpleFont labelFont;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "TFS / Flipper model: M15 CISD order flow, IRL tap or liquidity sweep, "
                            + "Inversion + CISD or CISD + Breaker entry, target external range liquidity.";
                Name = "TfsFlipperStrategy";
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
                BarsRequiredToTrade = 30;
                IsInstantiatedOnEachOptimizationIteration = true;

                // 0. Instrument
                RequiredInstrument = "MNQ";

                // 1. Sessions
                TimeZoneId        = "Eastern Standard Time";
                TradeStart        = 1000;
                TradeEnd          = 1130;
                SetupStart        = 950;
                SetupEnd          = 1020;
                UseFlattenTime    = true;
                FlattenTime       = 1555;
                AsiaStart         = 2000;
                AsiaEnd           = 0;
                LondonStart       = 200;
                LondonEnd         = 500;
                DailyOpenTime     = 1800;

                // 2. Order flow
                OrderFlowMinutes      = 5;
                LockOrderFlow         = true;
                OrderFlowLockTime     = 1010;
                BiasCisdLookback      = 12;
                RequireStructureBreak = false;
                BiasMaxAgeHours       = 0;

                // 3. Setup
                SetupTrigger       = TfsSetupTrigger.LiquiditySweep;
                IrlTimeframe       = TfsIrlTimeframe.Both;
                UseOrderBlocks     = true;
                UseOpeningGaps     = true;
                SweepUseHtfSwings  = true;
                MinHtfFvgTicks     = 4;
                HtfSwingStrength   = 2;
                ZoneMaxAgeDays     = 10;
                SetupExpiryBars    = 30;
                RequireDiscount    = true;

                // 4. Entry
                EntryModel         = TfsEntryModel.Both;
                EntryCisdLookback  = 10;
                ConfluenceBars     = 3;
                FvgLookbackBars    = 20;
                MinEntryFvgTicks   = 2;
                EntryMode          = TfsEntryMode.LimitRetest;
                LimitExpiryBars    = 10;
                OpenFilter         = TfsOpenFilter.DailyOpen;
                BreakerContinuousCandles = true;
                RequireMss         = true;
                MssSwingStrength   = 2;
                MssLookbackBars    = 60;
                MssWindowBars      = 10;
                MaxBreakerCandles  = 10;

                // 5. Stop and target
                StopBufferTicks    = 4;
                MinStopTicks       = 8;
                MaxStopTicks       = 200;
                TargetMode         = TfsTargetMode.LiquidityOrFixed;
                MinRR              = 2.0;
                FixedRR            = 2.0;
                MaxRR              = 0;
                TargetOffsetTicks  = 2;
                BreakEvenAtR       = 0;

                // 6. Size
                SizingMode            = TfsSizingMode.RiskPercent;
                RiskPercent           = 0.5;
                AccountSize           = 50000;
                CompoundProfits       = false;
                UseLiveAccountBalance = false;
                FixedContracts        = 1;
                MaxContracts          = 10;

                // 7. Daily rules
                MaxTradesPerDay = 2;
                StopAfterWin    = true;

                // 8. SMT
                SmtSymbol        = "";
                SmtInverse       = false;
                SmtLookbackBars  = 30;

                // 9. Display
                ShowDrawings = true;
                ShowDealingRange = true;
                DealingRangeOpacity = 10;
                BoxOpacity = 30;
                StatusTextSize = 10;
                LabelTextSize = 9;
                LogToOutput  = false;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 15);   // BarsInProgress 1: M15 PD arrays, swings, dealing range
                AddDataSeries(BarsPeriodType.Minute, 60);   // BarsInProgress 2: H1 PD arrays
                AddDataSeries(BarsPeriodType.Minute, OrderFlowMinutes);   // BarsInProgress 3: order flow (CISD)
                smtBip = -1;
                if (!string.IsNullOrWhiteSpace(SmtSymbol))
                {
                    AddDataSeries(SmtSymbol.Trim());        // BarsInProgress 4: same bar period as the chart
                    smtBip = 4;
                }
            }
            else if (State == State.Historical)
            {
                // note and label text in the chart's own text colour (readable on dark and light charts)
                if (ChartControl != null)
                    statusTextBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.DataLoaded)
            {
                try
                {
                    nyTz = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);
                }
                catch (Exception)
                {
                    nyTz = Core.Globals.GeneralOptions.TimeZoneInfo;
                    Print("TfsFlipper: time zone '" + TimeZoneId + "' not found; using the NinjaTrader time zone.");
                }
                statusFont = new SimpleFont("Arial", StatusTextSize);
                labelFont = new SimpleFont("Arial", LabelTextSize);
                string want = RequiredInstrument == null ? "" : RequiredInstrument.Trim();
                instrumentOk = want.Length == 0
                               || string.Equals(Instrument.MasterInstrument.Name, want, StringComparison.OrdinalIgnoreCase);
                if (!instrumentOk)
                    Print("TfsFlipper: this strategy trades " + want + " only; it is on " + Instrument.MasterInstrument.Name
                          + ", so it will place no orders. Use a " + want + " chart, or clear 'Trade only this instrument'.");
                biasCisd = new CisdTracker();
                biasCisd.Lookback = BiasCisdLookback;
                entryCisd = new CisdTracker();
                entryCisd.Lookback = EntryCisdLookback;
                for (int i = 0; i < 3; i++) { lastBullObBar[i] = -1; lastBearObBar[i] = -1; }
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == M15 || BarsInProgress == H1)
            {
                OnHigherTimeframeBar(BarsInProgress);
                return;
            }
            if (BarsInProgress == OF)
            {
                OnOrderFlowBar();
                return;
            }
            if (BarsInProgress != 0)
                return;     // SMT series: read on demand

            if (CurrentBar < 3)
            {
                prevBarClose = Close[0];
                return;
            }

            OnPrimaryBar();
            prevBarClose = Close[0];
        }

        #region Chart-timeframe logic

        private void OnPrimaryBar()
        {
            DateTime ny = ToNy(Time[0]);

            UpdateCalendar(ny);
            UpdateSessions(ny);
            CheckClosedTrade();
            UpdateEntryFvgs();
            UpdateSwings1();

            int entrySignal = entryCisd.Update(CurrentBar, Open[0], High[0], Low[0], Close[0],
                                               LowestLow(0, EntryCisdLookback), HighestHigh(0, EntryCisdLookback));

            List<Trigger> bullTriggers = new List<Trigger>();
            List<Trigger> bearTriggers = new List<Trigger>();
            CollectSweeps(bullTriggers, bearTriggers);
            CollectTaps(bullTriggers, bearTriggers);
            PruneZonesAndPools();

            ManageOrderAndPosition(ny);

            bool ready = CurrentBar >= BarsRequiredToTrade && CurrentBars[M15] >= 20 && CurrentBars[H1] >= 5
                         && (smtBip < 0 || CurrentBars[smtBip] >= SmtLookbackBars);
            if (ready)
                RunSetup(ny, entrySignal, bullTriggers, bearTriggers);

            if (ShowDrawings && (State == State.Realtime || CurrentBar >= Bars.Count - 2))
            {
                DrawStatus();
                if (ShowDealingRange)
                    DrawDealingRange();
            }
        }

        /// <summary>
        /// The M15 dealing range (PDF p.11): latest M15 swing high to latest M15 swing low,
        /// EQ 0.5 in the middle, premium above it and discount below it. Redrawn each bar.
        /// </summary>
        private void DrawDealingRange()
        {
            if (double.IsNaN(m15SwingHigh) || double.IsNaN(m15SwingLow))
                return;
            double top = Math.Max(m15SwingHigh, m15SwingLow);
            double bottom = Math.Min(m15SwingHigh, m15SwingLow);
            double eq = (top + bottom) / 2.0;
            DateTime start = m15SwingHighTime < m15SwingLowTime ? m15SwingHighTime : m15SwingLowTime;
            int from = BarsAgoOf(start, 1000);

            Draw.Rectangle(this, "tfsDrPrem", false, from, top, 0, eq, Brushes.Transparent, Brushes.IndianRed, DealingRangeOpacity);
            Draw.Rectangle(this, "tfsDrDisc", false, from, eq, 0, bottom, Brushes.Transparent, Brushes.SeaGreen, DealingRangeOpacity);
            Draw.Line(this, "tfsDrHi", false, from, top, 0, top, Brushes.Silver, DashStyleHelper.Dash, 1);
            Draw.Line(this, "tfsDrEq", false, from, eq, 0, eq, Brushes.Silver, DashStyleHelper.Dot, 1);
            Draw.Line(this, "tfsDrLo", false, from, bottom, 0, bottom, Brushes.Silver, DashStyleHelper.Dash, 1);
            DrawLabel("tfsDrHiTx", "Dealing range high", from, top, 1, Brushes.Silver);
            DrawLabel("tfsDrEqTx", "EQ 0.5", from, eq, 1, Brushes.Silver);
            DrawLabel("tfsDrLoTx", "Dealing range low", from, bottom, -1, Brushes.Silver);
            DrawLabel("tfsDrPremTx", "Premium", from, (top + eq) / 2.0, 0, Brushes.IndianRed);
            DrawLabel("tfsDrDiscTx", "Discount", from, (eq + bottom) / 2.0, 0, Brushes.SeaGreen);
        }

        /// <summary>Day / week / month rollover, opening gaps, daily and hourly opens.</summary>
        private void UpdateCalendar(DateTime ny)
        {
            DateTime td = TradingDate(ny);
            DateTime wk = WeekStart(td);
            int mo = td.Year * 12 + td.Month;
            curTradingDate = td;

            if (curDay == DateTime.MinValue)
            {
                curDay = td; curWeek = wk; curMonth = mo;
                dayHigh = weekHigh = monthHigh = High[0];
                dayLow = weekLow = monthLow = Low[0];
                // the first loaded day / week / month is probably partial: do not use its range
                dayFull = MinsIntoDay(ny) <= 60;
                weekFull = false; monthFull = false;
            }
            else if (td != curDay)
            {
                bool newWeek = wk != curWeek;
                bool newMonth = mo != curMonth;

                if (dayFull) { AddPool(dayHigh, 1, "PDH", false); AddPool(dayLow, -1, "PDL", false); }
                if (newWeek)
                {
                    if (weekFull) { AddPool(weekHigh, 1, "PWH", false); AddPool(weekLow, -1, "PWL", false); }
                    weekHigh = High[0]; weekLow = Low[0]; curWeek = wk; weekFull = true;
                }
                if (newMonth)
                {
                    if (monthFull) { AddPool(monthHigh, 1, "PMH", false); AddPool(monthLow, -1, "PML", false); }
                    monthHigh = High[0]; monthLow = Low[0]; curMonth = mo; monthFull = true;
                }

                // New Day / New Week Opening Gap: previous close -> this open
                if (UseOpeningGaps && !double.IsNaN(prevBarClose))
                {
                    double top = Math.Max(prevBarClose, Open[0]);
                    double bot = Math.Min(prevBarClose, Open[0]);
                    if (top - bot >= TickSize - 1e-9)
                    {
                        Zone g = new Zone();
                        g.Top = top; g.Bottom = bot; g.Dir = 0; g.Source = -1;
                        g.Kind = newWeek ? "NWOG" : "NDOG";
                        g.Created = Time[0];
                        g.StartTime = Time[0];
                        g.ExpiresDate = newWeek ? td.AddDays(4) : td;
                        zones.Add(g);
                    }
                }

                curDay = td; dayFull = true;
                dayHigh = High[0]; dayLow = Low[0];
                dailyOpen = double.NaN;
                tradesToday = 0; doneForDay = false; doneReason = "";
                setup = null;
            }

            dayHigh = Math.Max(dayHigh, High[0]);     dayLow = Math.Min(dayLow, Low[0]);
            weekHigh = Math.Max(weekHigh, High[0]);   weekLow = Math.Min(weekLow, Low[0]);
            monthHigh = Math.Max(monthHigh, High[0]); monthLow = Math.Min(monthLow, Low[0]);

            if (double.IsNaN(dailyOpen) && MinsIntoDay(ny) > HhmmToDayMins(DailyOpenTime))
                dailyOpen = Open[0];

            long hourKey = ny.AddSeconds(-1).Ticks / TimeSpan.TicksPerHour;
            if (hourKey != curHourKey)
            {
                curHourKey = hourKey;
                hourOpen = Open[0];
            }
        }

        /// <summary>Asia and London ranges become liquidity pools when the session ends.</summary>
        private void UpdateSessions(DateTime ny)
        {
            int t = Hhmm(ny);

            bool a = InWindow(t, AsiaStart, AsiaEnd);
            if (a)
            {
                if (!inAsia) { asiaHigh = High[0]; asiaLow = Low[0]; }
                else { asiaHigh = Math.Max(asiaHigh, High[0]); asiaLow = Math.Min(asiaLow, Low[0]); }
            }
            else if (inAsia)
            {
                AddPool(asiaHigh, 1, "Asia high", false);
                AddPool(asiaLow, -1, "Asia low", false);
            }
            inAsia = a;

            bool l = InWindow(t, LondonStart, LondonEnd);
            if (l)
            {
                if (!inLondon) { londonHigh = High[0]; londonLow = Low[0]; }
                else { londonHigh = Math.Max(londonHigh, High[0]); londonLow = Math.Min(londonLow, Low[0]); }
            }
            else if (inLondon)
            {
                AddPool(londonHigh, 1, "London high", false);
                AddPool(londonLow, -1, "London low", false);
            }
            inLondon = l;
        }

        /// <summary>New chart-timeframe FVGs and the ones that were closed through on this bar.</summary>
        private void UpdateEntryFvgs()
        {
            invertedThisBar.Clear();
            double c = Close[0];
            foreach (EntryFvg f in entryFvgs)
            {
                if (f.InvertedBar >= 0)
                    continue;
                if ((f.Dir < 0 && c > f.Top) || (f.Dir > 0 && c < f.Bottom))
                {
                    f.InvertedBar = CurrentBar;
                    invertedThisBar.Add(f);
                }
            }

            double minGap = MinEntryFvgTicks * TickSize - 1e-9;
            if (Low[0] - High[2] >= minGap)
            {
                EntryFvg f = new EntryFvg();
                f.Dir = 1; f.Top = Low[0]; f.Bottom = High[2]; f.CreatedBar = CurrentBar;
                entryFvgs.Add(f);
            }
            else if (Low[2] - High[0] >= minGap)
            {
                EntryFvg f = new EntryFvg();
                f.Dir = -1; f.Top = Low[2]; f.Bottom = High[0]; f.CreatedBar = CurrentBar;
                entryFvgs.Add(f);
            }

            entryFvgs.RemoveAll(x => CurrentBar - x.CreatedBar > Math.Max(FvgLookbackBars, 5) + 50);
        }

        /// <summary>Old highs / lows taken on this bar. A swept low arms a long, a swept high a short.</summary>
        private void CollectSweeps(List<Trigger> bull, List<Trigger> bear)
        {
            bool use = SetupTrigger != TfsSetupTrigger.IrlTap;
            foreach (Pool p in pools)
            {
                if (p.Taken)
                    continue;
                if (p.Side < 0 && Low[0] < p.Price)
                {
                    p.Taken = true;
                    if (use && (SweepUseHtfSwings || !p.IsSwing))
                        bull.Add(LevelTrigger(p));
                }
                else if (p.Side > 0 && High[0] > p.Price)
                {
                    p.Taken = true;
                    if (use && (SweepUseHtfSwings || !p.IsSwing))
                        bear.Add(LevelTrigger(p));
                }
            }
        }

        /// <summary>First touch of a higher-timeframe PD array (internal range liquidity).</summary>
        private void CollectTaps(List<Trigger> bull, List<Trigger> bear)
        {
            if (SetupTrigger == TfsSetupTrigger.LiquiditySweep)
                return;
            foreach (Zone z in zones)
            {
                if (z.Dead || !ZoneSourceAllowed(z))
                    continue;
                if (z.Source == -1 && curTradingDate > z.ExpiresDate)
                    continue;
                if (z.Dir >= 0 && Low[0] <= z.Top && Low[1] > z.Top)
                    bull.Add(ZoneTrigger(z));
                if (z.Dir <= 0 && High[0] >= z.Bottom && High[1] < z.Bottom)
                    bear.Add(ZoneTrigger(z));
            }
        }

        private static Trigger LevelTrigger(Pool p)
        {
            Trigger t = new Trigger();
            t.Text = "swept " + p.Name;
            t.Top = p.Price;
            t.Bottom = p.Price;
            t.StartTime = p.Created;
            return t;
        }

        private static Trigger ZoneTrigger(Zone z)
        {
            Trigger t = new Trigger();
            t.Text = "tapped " + z.Kind;
            t.IsZone = true;
            t.Top = z.Top;
            t.Bottom = z.Bottom;
            t.StartTime = z.StartTime;
            return t;
        }

        private bool ZoneSourceAllowed(Zone z)
        {
            if (z.Source == -1) return UseOpeningGaps;
            if (z.Source == M15) return IrlTimeframe != TfsIrlTimeframe.H1;
            if (z.Source == H1) return IrlTimeframe != TfsIrlTimeframe.M15;
            return false;
        }

        private void PruneZonesAndPools()
        {
            DateTime now = Time[0];
            zones.RemoveAll(z => z.Dead
                                 || (z.Source == -1 && curTradingDate > z.ExpiresDate)
                                 || (now - z.Created).TotalDays > ZoneMaxAgeDays);
            pools.RemoveAll(p => (now - p.Created).TotalDays > 45 || (p.Taken && (now - p.Created).TotalDays > 3));
        }

        /// <summary>Cancel stale entry orders, move the stop to break-even, flatten at the flatten time.</summary>
        private void ManageOrderAndPosition(DateTime ny)
        {
            bool inTradeWindow = InWindow(Hhmm(ny), TradeStart, TradeEnd);

            if (ShowDrawings && plan != null)
                DrawPlanLines();

            if (entryOrder != null && plan != null && !Order.IsTerminalState(entryOrder.OrderState))
            {
                string why = null;
                if (CurrentBar - plan.PlacedBar >= LimitExpiryBars) why = "not filled within " + LimitExpiryBars + " bars";
                else if (plan.Dir > 0 && High[0] >= plan.Target) why = "price reached the target before the fill";
                else if (plan.Dir < 0 && Low[0] <= plan.Target) why = "price reached the target before the fill";
                else if (!inTradeWindow) why = "trading window closed";
                if (why != null)
                {
                    Note("Cancel entry: " + why);
                    CancelOrder(entryOrder);
                }
            }

            if (Position.MarketPosition == MarketPosition.Flat || plan == null)
                return;

            if (plan.Dir > 0) plan.BestPrice = Math.Max(plan.BestPrice, High[0]);
            else plan.BestPrice = Math.Min(plan.BestPrice, Low[0]);

            if (BreakEvenAtR > 0 && !plan.BeMoved && plan.FillPrice > 0)
            {
                double risk = Math.Abs(plan.FillPrice - plan.Stop);
                if (plan.Dir > 0 && plan.BestPrice >= plan.FillPrice + BreakEvenAtR * risk && Close[0] > plan.FillPrice + TickSize)
                {
                    SetStopLoss(LongSignal, CalculationMode.Price, plan.FillPrice, false);
                    plan.BeMoved = true;
                    Note("Stop moved to break-even");
                }
                else if (plan.Dir < 0 && plan.BestPrice <= plan.FillPrice - BreakEvenAtR * risk && Close[0] < plan.FillPrice - TickSize)
                {
                    SetStopLoss(ShortSignal, CalculationMode.Price, plan.FillPrice, false);
                    plan.BeMoved = true;
                    Note("Stop moved to break-even");
                }
            }

            if (UseFlattenTime && MinsIntoDay(ny) >= HhmmToDayMins(FlattenTime) && HhmmToDayMins(FlattenTime) > 0)
            {
                if (Position.MarketPosition == MarketPosition.Long) ExitLong("TFS flatten", LongSignal);
                else if (Position.MarketPosition == MarketPosition.Short) ExitShort("TFS flatten", ShortSignal);
            }
        }

        /// <summary>After a trade closes: count it and apply the daily rules.</summary>
        private void CheckClosedTrade()
        {
            if (!awaitingResult || Position.MarketPosition != MarketPosition.Flat)
                return;
            if (entryOrder != null && !Order.IsTerminalState(entryOrder.OrderState))
                return;

            double pnl = 0;
            int count = SystemPerformance.AllTrades.Count;
            for (int i = tradeCountAtEntry; i < count; i++)
                pnl += SystemPerformance.AllTrades[i].ProfitCurrency;

            awaitingResult = false;
            plan = null;
            Note(string.Format("Trade closed: {0}{1:0.00}", pnl >= 0 ? "+" : "", pnl));

            if (pnl > 0 && StopAfterWin)
            {
                doneForDay = true;
                doneReason = "won a trade";
            }
            if (tradesToday >= MaxTradesPerDay)
            {
                doneForDay = true;
                doneReason = "max " + MaxTradesPerDay + " trades";
            }
        }

        /// <summary>Arm, track and confirm a setup; place the order when an entry model confirms.</summary>
        private void RunSetup(DateTime ny, int entrySignal, List<Trigger> bullTriggers, List<Trigger> bearTriggers)
        {
            int hhmm = Hhmm(ny);
            bool armWindow = InWindow(hhmm, SetupStart, SetupEnd);      // a sweep can arm a setup (09:50-10:20)
            bool setupWindow = InWindow(hhmm, SetupStart, TradeEnd);    // an armed setup can live (until 11:30)
            bool tradeWindow = InWindow(hhmm, TradeStart, TradeEnd);
            int dir = CurrentBias();
            bool canTrade = instrumentOk && !doneForDay && tradesToday < MaxTradesPerDay && !awaitingResult
                            && Position.MarketPosition == MarketPosition.Flat
                            && (entryOrder == null || Order.IsTerminalState(entryOrder.OrderState));

            if (setup != null)
            {
                string drop = null;
                if (setup.Dir != dir) drop = "order flow changed";
                else if (!setupWindow) drop = "outside the setup window";
                else if (!canTrade) drop = "trading not allowed";
                else if (CurrentBar - Math.Max(setup.ExtremeBar, setup.LastTriggerBar) > SetupExpiryBars) drop = "expired";
                if (drop != null)
                {
                    Note("Setup dropped: " + drop);
                    setup = null;
                }
            }
            if (!canTrade || !setupWindow || dir == 0)
                return;

            // 1. arm on a liquidity sweep (or IRL tap) in the direction of the order flow, inside the arming window
            List<Trigger> triggers = !armWindow ? new List<Trigger>() : dir > 0 ? bullTriggers : bearTriggers;
            if (triggers.Count > 0)
            {
                string why = string.Join(", ", triggers.Select(t => t.Text).Distinct().ToArray());
                if (setup == null)
                {
                    setup = new Setup();
                    setup.Dir = dir;
                    setup.ArmBar = CurrentBar;
                    setup.ExtremeBar = CurrentBar;
                    setup.LastTriggerBar = CurrentBar;
                    setup.Extreme = dir > 0 ? Low[0] : High[0];
                    setup.Reason = why;
                    // draw the zone that was tapped (a liquidity sweep only if nothing was tapped)
                    setup.First = triggers.FirstOrDefault(t => t.IsZone) ?? triggers[0];
                    Note((dir > 0 ? "Long" : "Short") + " setup armed: " + why);
                    if (ShowDrawings)
                        Draw.Dot(this, "tfsArm" + (drawId++), false, 0,
                                 dir > 0 ? Low[0] - 2 * TickSize : High[0] + 2 * TickSize,
                                 dir > 0 ? Brushes.DodgerBlue : Brushes.Orange);
                }
                else
                {
                    setup.LastTriggerBar = CurrentBar;
                    if (setup.Reason.Length < 120 && !setup.Reason.Contains(why))
                        setup.Reason += "; " + why;
                }
            }
            if (setup == null)
                return;

            // 2. a new extreme cancels any confirmation that printed before it
            bool newExtreme = dir > 0 ? Low[0] < setup.Extreme : High[0] > setup.Extreme;
            if (newExtreme)
            {
                setup.Extreme = dir > 0 ? Low[0] : High[0];
                setup.ExtremeBar = CurrentBar;
                ResetConfirmation(setup);
                setup.MssBar = -1;      // the structure has to shift again from the new extreme
            }

            // 2b. 1-minute MSS: a close beyond the last 1-minute swing before the extreme
            if (setup.MssBar < 0)
            {
                int swingBar;
                double lvl = MssReferenceLevel(dir, setup.ExtremeBar, out swingBar);
                if (!double.IsNaN(lvl) && (dir > 0 ? Close[0] > lvl : Close[0] < lvl))
                {
                    setup.MssBar = CurrentBar;
                    setup.MssLevel = lvl;
                    setup.MssSwingBar = swingBar;
                    Note("1-minute MSS: close " + (dir > 0 ? "above the swing high " : "below the swing low ") + lvl);
                }
            }

            // 3. CISD on the chart timeframe that flips the run into the setup
            if (entrySignal == dir && entryCisd.FiredRunEnd >= setup.ArmBar - ConfluenceBars)
            {
                setup.CisdBar = CurrentBar;
                setup.CisdRunStart = entryCisd.FiredRunStart;
                setup.CisdLevel = entryCisd.FiredLevel;
                setup.HasBreaker = false;
                setup.BreakerIdx = -1;
                setup.BreakerBar = -1;
                // breaker: the opposite-close candles right before the run that made the extreme
                // (all of them while they are continuous, or only the last one)
                int stopAt = Math.Max(0, entryCisd.FiredRunStart - 10);
                for (int k = entryCisd.FiredRunStart - 1; k >= stopAt; k--)
                {
                    if (!IsOppositeCandle(k, dir))
                        continue;
                    double top = Bars.GetHigh(k), bottom = Bars.GetLow(k);
                    int first = k;
                    if (BreakerContinuousCandles)
                    {
                        for (int j = k - 1; j >= 0 && k - j < MaxBreakerCandles && IsOppositeCandle(j, dir); j--)
                        {
                            top = Math.Max(top, Bars.GetHigh(j));
                            bottom = Math.Min(bottom, Bars.GetLow(j));
                            first = j;
                        }
                    }
                    setup.HasBreaker = true;
                    setup.BreakerIdx = first;
                    setup.BreakerTop = top;
                    setup.BreakerBottom = bottom;
                    break;
                }
            }

            // 4. inversion of an opposite FVG (IFVG)
            EntryFvg best = null;
            foreach (EntryFvg f in invertedThisBar)
            {
                if (f.Dir != -dir || CurrentBar - f.CreatedBar > FvgLookbackBars)
                    continue;
                if (best == null || (dir > 0 ? f.Top > best.Top : f.Bottom < best.Bottom))
                    best = f;
            }
            if (best != null)
            {
                setup.IfvgBar = CurrentBar;
                setup.Ifvg = best;
            }

            // 5. breaker closed through, close to the CISD
            if (setup.CisdBar >= 0 && setup.HasBreaker && setup.BreakerBar < 0
                && CurrentBar - setup.CisdBar <= ConfluenceBars
                && (dir > 0 ? Close[0] > setup.BreakerTop : Close[0] < setup.BreakerBottom))
                setup.BreakerBar = CurrentBar;

            bool modelInversion = EntryModel != TfsEntryModel.CisdBreaker
                                  && setup.CisdBar >= 0 && setup.IfvgBar >= 0
                                  && Math.Abs(setup.CisdBar - setup.IfvgBar) <= ConfluenceBars
                                  && (setup.CisdBar == CurrentBar || setup.IfvgBar == CurrentBar);
            bool modelBreaker = EntryModel != TfsEntryModel.InversionCisd && setup.BreakerBar == CurrentBar;

            if (modelInversion || modelBreaker)
            {
                setup.ModelBar = CurrentBar;
                setup.ModelInv = modelInversion;
                setup.ModelBrk = modelBreaker;
            }

            // 6. enter when the entry model and the MSS are both there: the MSS may come first,
            //    or up to "MSS window" bars after the entry model
            bool mssDone = !RequireMss || setup.MssBar >= 0;
            bool modelLive = setup.ModelBar >= 0 && CurrentBar - setup.ModelBar <= MssWindowBars;
            bool fresh = setup.ModelBar == CurrentBar || (RequireMss && setup.MssBar == CurrentBar);
            if (modelLive && mssDone && fresh)
            {
                if (tradeWindow)
                    TryEnter(setup.ModelInv, setup.ModelBrk);
                else
                {
                    Note("Entry model" + (RequireMss ? " + MSS" : "") + " confirmed outside the trading window: skipped");
                    ResetConfirmation(setup);
                }
                return;
            }
            if (setup.ModelBar >= 0 && !modelLive)
            {
                Note("No 1-minute MSS within " + MssWindowBars + " bars of the entry model: waiting for a new one");
                ResetConfirmation(setup);
            }

            // a CISD that found no partner in time is used up (not while an entry model waits for its MSS)
            if (setup.ModelBar < 0 && setup.CisdBar >= 0 && CurrentBar - setup.CisdBar > ConfluenceBars)
                ResetConfirmation(setup);
        }

        /// <summary>Confirmed 1-minute fractal swings (MSS swing strength bars on each side).</summary>
        private void UpdateSwings1()
        {
            int S = MssSwingStrength;
            if (CurrentBar < 2 * S)
                return;
            double h = High[S], l = Low[S];
            bool isHigh = true, isLow = true;
            for (int k = 1; k <= S; k++)
            {
                if (High[S + k] >= h || High[S - k] > h) isHigh = false;
                if (Low[S + k] <= l || Low[S - k] < l) isLow = false;
            }
            if (isHigh) { Swing1 sw = new Swing1(); sw.Bar = CurrentBar - S; sw.Price = h; sw.IsHigh = true; swings1.Add(sw); }
            if (isLow) { Swing1 sw = new Swing1(); sw.Bar = CurrentBar - S; sw.Price = l; sw.IsHigh = false; swings1.Add(sw); }
            if (swings1.Count > 400)
                swings1.RemoveRange(0, swings1.Count - 400);
        }

        /// <summary>
        /// The swing the MSS must close through: the last 1-minute swing high (long) / low (short) before
        /// the setup extreme, within MSS lookback bars. Without one, the high / low of the few candles
        /// right before the extreme.
        /// </summary>
        private double MssReferenceLevel(int dir, int beforeBar, out int bar)
        {
            bar = -1;
            for (int i = swings1.Count - 1; i >= 0; i--)
            {
                Swing1 sw = swings1[i];
                if (sw.Bar >= beforeBar)
                    continue;
                if (beforeBar - sw.Bar > MssLookbackBars)
                    break;
                if (dir > 0 ? sw.IsHigh : !sw.IsHigh)
                {
                    bar = sw.Bar;
                    return sw.Price;
                }
            }
            int from = Math.Max(0, beforeBar - (2 * MssSwingStrength + 1));
            if (from >= beforeBar)
                return double.NaN;
            double best = dir > 0 ? double.MinValue : double.MaxValue;
            for (int j = from; j < beforeBar; j++)
            {
                double x = dir > 0 ? Bars.GetHigh(j) : Bars.GetLow(j);
                if (dir > 0 ? x > best : x < best)
                {
                    best = x;
                    bar = j;
                }
            }
            return best;
        }

        /// <summary>Up-close candle for a long setup's breaker, down-close for a short's.</summary>
        private bool IsOppositeCandle(int index, int dir)
        {
            double o = Bars.GetOpen(index), c = Bars.GetClose(index);
            return dir > 0 ? c > o : c < o;
        }

        private static void ResetConfirmation(Setup s)
        {
            s.ModelBar = -1;
            s.CisdBar = -1;
            s.IfvgBar = -1;
            s.Ifvg = null;
            s.HasBreaker = false;
            s.BreakerIdx = -1;
            s.BreakerBar = -1;
        }

        /// <summary>Price the trade, run the filters, size it and send the order.</summary>
        private void TryEnter(bool modelInversion, bool modelBreaker)
        {
            int d = setup.Dir;
            double tick = TickSize;

            // entry zone: IFVG and / or breaker; use the edge nearest to price
            double edge = double.NaN;
            string model = "";
            if (modelInversion && setup.Ifvg != null)
            {
                edge = d > 0 ? setup.Ifvg.Top : setup.Ifvg.Bottom;
                model = "Inversion + CISD";
            }
            if (modelBreaker)
            {
                double b = d > 0 ? setup.BreakerTop : setup.BreakerBottom;
                if (double.IsNaN(edge) || (d > 0 ? b > edge : b < edge))
                {
                    edge = b;
                    model = "CISD + Breaker";
                }
            }
            if (double.IsNaN(edge))
                return;

            bool useLimit = EntryMode == TfsEntryMode.LimitRetest;
            double entry = Close[0];
            if (useLimit)
            {
                entry = Instrument.MasterInstrument.RoundToTickSize(edge);
                if (d > 0 ? entry >= Close[0] : entry <= Close[0])
                {
                    useLimit = false;   // the zone is already at / beyond price: take it now
                    entry = Close[0];
                }
            }

            double stop = Instrument.MasterInstrument.RoundToTickSize(setup.Extreme - d * StopBufferTicks * tick);
            double risk = d * (entry - stop);
            if (risk <= 0)
            {
                Skip("stop is on the wrong side of the entry");
                return;
            }
            if (risk < MinStopTicks * tick)
            {
                stop = entry - d * MinStopTicks * tick;
                risk = MinStopTicks * tick;
            }
            double riskTicks = risk / tick;
            if (riskTicks > MaxStopTicks)
            {
                Skip(string.Format("stop {0:0} ticks is wider than {1}", riskTicks, MaxStopTicks));
                return;
            }

            string why;
            if (!OpenFilterOk(d, entry, out why)) { Skip(why); return; }
            if (!DiscountOk(d, entry, out why)) { Skip(why); return; }
            if (!SmtOk(d, out why)) { Skip(why); return; }

            double target;
            string targetName;
            if (!FindTarget(d, entry, risk, out target, out targetName))
            {
                Skip("no external liquidity at " + MinRR.ToString("0.0") + "R or more");
                return;
            }

            int qty = CalcQuantity(riskTicks);
            if (qty < 1)
            {
                Skip("risk per contract is larger than the risk budget");
                return;
            }

            string signal = d > 0 ? LongSignal : ShortSignal;
            SetStopLoss(signal, CalculationMode.Price, stop, false);
            SetProfitTarget(signal, CalculationMode.Price, target);

            plan = new TradePlan();
            plan.Dir = d; plan.Entry = entry; plan.Stop = stop; plan.Target = target;
            plan.Qty = qty; plan.PlacedBar = CurrentBar; plan.Model = model; plan.TargetName = targetName;
            plan.BestPrice = entry;

            if (d > 0)
            {
                if (useLimit) EnterLongLimit(0, true, qty, entry, signal);
                else EnterLong(0, qty, signal);
            }
            else
            {
                if (useLimit) EnterShortLimit(0, true, qty, entry, signal);
                else EnterShort(0, qty, signal);
            }

            double rr = d * (target - entry) / risk;
            Note(string.Format("{0} {1} x{2} @ {3} ({4}) stop {5} target {6} = {7} ({8:0.0}R). Setup: {9}",
                               d > 0 ? "BUY" : "SELL", useLimit ? "limit" : "market", qty, entry, model,
                               stop, target, targetName, rr, setup.Reason));

            if (ShowDrawings)
            {
                plan.DrawTag = (drawId++).ToString();
                plan.DrawStartBar = Math.Max(0, Math.Min(setup.ArmBar, CurrentBar - 1) - 2);
                // draw the zone of the entry model that set the entry price
                DrawSetup(model == "Inversion + CISD", model == "CISD + Breaker");
                DrawPlanLines();
            }

            setup = null;
        }

        /// <summary>Draw what armed the setup, the CISD, the entry zone and the signal arrow.</summary>
        private void DrawSetup(bool modelInversion, bool modelBreaker)
        {
            int d = setup.Dir;
            double tick = TickSize;
            string id = plan.DrawTag;
            Brush side = d > 0 ? Brushes.DodgerBlue : Brushes.Orange;

            Trigger t = setup.First;
            if (t != null)
            {
                int from = BarsAgoOf(t.StartTime, 240);
                if (t.IsZone)
                {
                    Draw.Rectangle(this, "tfsIrl" + id, false, from, t.Top, 0, t.Bottom, side, side, 15);
                    DrawLabel("tfsIrlTx" + id, t.Text.Replace("tapped ", ""), from, d > 0 ? t.Bottom : t.Top, -d, side);
                }
                else
                {
                    int arm = Math.Min(CurrentBar - setup.ArmBar, CurrentBar);
                    from = Math.Max(from, arm);
                    Draw.Line(this, "tfsLiq" + id, false, Math.Min(from + 30, CurrentBar), t.Top, arm, t.Top, side, DashStyleHelper.Dot, 2);
                    DrawLabel("tfsLiqTx" + id, t.Text, Math.Min(from + 15, CurrentBar), t.Top, -d, side);
                }
            }

            if (setup.CisdRunStart >= 0 && setup.CisdBar >= 0)
            {
                int a = Math.Min(CurrentBar - setup.CisdRunStart, CurrentBar);
                int b = CurrentBar - setup.CisdBar;
                Draw.Line(this, "tfsCisd" + id, false, a, setup.CisdLevel, b, setup.CisdLevel, Brushes.Violet, DashStyleHelper.Solid, 2);
                DrawLabel("tfsCisdTx" + id, "CISD", a, setup.CisdLevel, d, Brushes.Violet);
            }

            if (setup.MssBar >= 0 && setup.MssSwingBar >= 0)
            {
                int a = Math.Min(CurrentBar - setup.MssSwingBar, CurrentBar);
                int b = CurrentBar - setup.MssBar;
                Draw.Line(this, "tfsMss" + id, false, a, setup.MssLevel, b, setup.MssLevel, Brushes.Aqua, DashStyleHelper.Solid, 2);
                DrawLabel("tfsMssTx" + id, "MSS", a, setup.MssLevel, d, Brushes.Aqua);
            }

            if (modelInversion && setup.Ifvg != null)
            {
                int a = Math.Min(CurrentBar - setup.Ifvg.CreatedBar + 2, CurrentBar);
                Draw.Rectangle(this, "tfsIfvg" + id, false, a, setup.Ifvg.Top, 0, setup.Ifvg.Bottom, Brushes.Gold, Brushes.Gold, 25);
                DrawLabel("tfsIfvgTx" + id, "IFVG", a, d > 0 ? setup.Ifvg.Bottom : setup.Ifvg.Top, -d, Brushes.Gold);
            }
            if (modelBreaker && setup.BreakerIdx >= 0)
            {
                int a = Math.Min(CurrentBar - setup.BreakerIdx, CurrentBar);
                Draw.Rectangle(this, "tfsBrk" + id, false, a, setup.BreakerTop, 0, setup.BreakerBottom, Brushes.Silver, Brushes.Silver, 25);
                DrawLabel("tfsBrkTx" + id, "Breaker", a, d > 0 ? setup.BreakerBottom : setup.BreakerTop, -d, Brushes.Silver);
            }

            if (d > 0) Draw.ArrowUp(this, "tfsSig" + id, false, 0, Low[0] - 3 * tick, Brushes.LimeGreen);
            else Draw.ArrowDown(this, "tfsSig" + id, false, 0, High[0] + 3 * tick, Brushes.Red);
        }

        /// <summary>Entry / stop / target lines; redrawn every bar while the order or trade is live.</summary>
        private void DrawPlanLines()
        {
            if (plan == null || plan.DrawTag == null)
                return;
            string id = plan.DrawTag;
            int a = Math.Min(CurrentBar - plan.DrawStartBar, CurrentBar);
            double tick = TickSize;
            double risk = Math.Abs(plan.Entry - plan.Stop);
            double rr = risk > 0 ? Math.Abs(plan.Target - plan.Entry) / risk : 0;
            Draw.Line(this, "tfsEn" + id, false, a, plan.Entry, 0, plan.Entry, Brushes.Gold, DashStyleHelper.Solid, 2);
            Draw.Line(this, "tfsSl" + id, false, a, plan.Stop, 0, plan.Stop, Brushes.Red, DashStyleHelper.Dash, 2);
            Draw.Line(this, "tfsTp" + id, false, a, plan.Target, 0, plan.Target, Brushes.LimeGreen, DashStyleHelper.Dash, 2);
            DrawLabel("tfsEnTx" + id, "Entry: " + plan.Model, a, plan.Entry, plan.Dir, Brushes.Gold);
            DrawLabel("tfsSlTx" + id, "Stop", a, plan.Stop, -plan.Dir, Brushes.Red);
            DrawLabel("tfsTpTx" + id, "Target: " + plan.TargetName + " (" + rr.ToString("0.0") + "R)", a,
                      plan.Target, plan.Dir, Brushes.LimeGreen);
        }

        private int BarsAgoOf(DateTime t, int maxBack)
        {
            int idx = Bars.GetBar(t);
            int ago = CurrentBar - idx;
            if (ago < 0) ago = 0;
            return Math.Min(Math.Min(ago, maxBack), CurrentBar);
        }

        /// <summary>
        /// A chart label: box in the label's colour, no border, Box opacity; text in the chart's text colour.
        /// It is anchored on its line (y) and shifted a few pixels to one side (+1 / -1), so the line
        /// does not run through the text at any zoom.
        /// </summary>
        private void DrawLabel(string tag, string text, int barsAgo, double y, int side, Brush colour)
        {
            int offset = LabelTextSize + 3;   // about half the label's height plus a small gap
            Draw.Text(this, tag, false, text, barsAgo, y, side * offset, statusTextBrush ?? Brushes.White, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, colour, BoxOpacity);
        }

        private void Skip(string why)
        {
            Note("Entry skipped: " + why);
            if (setup != null)
                ResetConfirmation(setup);
        }

        /// <summary>OLHC / OHLC: buy in the manipulation leg below the open, sell above it.</summary>
        private bool OpenFilterOk(int d, double entry, out string why)
        {
            why = null;
            bool daily = OpenFilter == TfsOpenFilter.DailyOpen || OpenFilter == TfsOpenFilter.Both;
            bool hourly = OpenFilter == TfsOpenFilter.HourlyOpen || OpenFilter == TfsOpenFilter.Both;
            if (daily && !double.IsNaN(dailyOpen) && (d > 0 ? entry > dailyOpen : entry < dailyOpen))
            {
                why = (d > 0 ? "long above" : "short below") + " the daily open " + dailyOpen;
                return false;
            }
            if (hourly && !double.IsNaN(hourOpen) && (d > 0 ? entry > hourOpen : entry < hourOpen))
            {
                why = (d > 0 ? "long above" : "short below") + " the hourly open " + hourOpen;
                return false;
            }
            return true;
        }

        /// <summary>Optional: buy only in discount / sell only in premium of the M15 dealing range.</summary>
        private bool DiscountOk(int d, double entry, out string why)
        {
            why = null;
            if (!RequireDiscount || double.IsNaN(m15SwingHigh) || double.IsNaN(m15SwingLow))
                return true;
            double eq = (m15SwingHigh + m15SwingLow) / 2.0;
            if (d > 0 ? entry > eq : entry < eq)
            {
                why = d > 0 ? "long entry is not in discount" : "short entry is not in premium";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Optional SMT: in the leg that made the setup extreme, exactly one of the two markets
        /// took out its prior low (long) / high (short). With "SMT inverse" (e.g. DXY), the other
        /// market's opposite extreme is compared instead.
        /// </summary>
        private bool SmtOk(int d, out string why)
        {
            why = null;
            if (smtBip < 0)
                return true;

            int legAgo = CurrentBar - setup.ArmBar;
            if (legAgo + 1 + SmtLookbackBars > CurrentBar)
            {
                why = "not enough bars for SMT";
                return false;
            }
            DateTime legStart = Time[legAgo + 1];
            DateTime refStart = Time[legAgo + 1 + SmtLookbackBars];
            DateTime now = Time[0];

            bool primaryLow = d > 0;
            double pLeg = ExtremeBetween(0, legStart, now, primaryLow);
            double pRef = ExtremeBetween(0, refStart, legStart, primaryLow);
            bool smtLow = SmtInverse ? !primaryLow : primaryLow;
            double sLeg = ExtremeBetween(smtBip, legStart, now, smtLow);
            double sRef = ExtremeBetween(smtBip, refStart, legStart, smtLow);
            if (double.IsNaN(pLeg) || double.IsNaN(pRef) || double.IsNaN(sLeg) || double.IsNaN(sRef))
            {
                why = "SMT data missing";
                return false;
            }

            bool primaryBroke = primaryLow ? pLeg < pRef : pLeg > pRef;
            bool smtBroke = smtLow ? sLeg < sRef : sLeg > sRef;
            if (primaryBroke == smtBroke)
            {
                why = "no SMT divergence with " + SmtSymbol;
                return false;
            }
            return true;
        }

        /// <summary>Lowest low (or highest high) of the bars that close in (from, to].</summary>
        private double ExtremeBetween(int bip, DateTime from, DateTime to, bool wantLow)
        {
            double v = double.NaN;
            int cb = CurrentBars[bip];
            for (int k = 0; k <= cb; k++)
            {
                DateTime t = Times[bip][k];
                if (t > to) continue;
                if (t <= from) break;
                double x = wantLow ? Lows[bip][k] : Highs[bip][k];
                if (double.IsNaN(v) || (wantLow ? x < v : x > v)) v = x;
            }
            return v;
        }

        /// <summary>ERL target: the nearest untaken old high (long) / low (short) that pays at least Min R:R.</summary>
        private bool FindTarget(int d, double entry, double risk, out double target, out string name)
        {
            target = double.NaN;
            name = null;
            double offset = TargetOffsetTicks * TickSize;

            if (TargetMode != TfsTargetMode.FixedR)
            {
                double minDist = MinRR * risk;
                double maxDist = MaxRR > 0 ? MaxRR * risk : double.MaxValue;
                foreach (Pool p in pools)
                {
                    if (p.Taken || p.Side != d)
                        continue;
                    double t = p.Price - d * offset;
                    double dist = d * (t - entry);
                    if (dist < minDist || dist > maxDist)
                        continue;
                    if (double.IsNaN(target) || dist < d * (target - entry))
                    {
                        target = t;
                        name = p.Name;
                    }
                }
                if (!double.IsNaN(target))
                {
                    target = Instrument.MasterInstrument.RoundToTickSize(target);
                    return true;
                }
                if (TargetMode == TfsTargetMode.LiquidityOnly)
                    return false;
            }

            target = Instrument.MasterInstrument.RoundToTickSize(entry + d * FixedRR * risk);
            name = FixedRR.ToString("0.0") + "R fixed";
            return true;
        }

        private int CalcQuantity(double riskTicks)
        {
            if (SizingMode == TfsSizingMode.FixedContracts)
                return Math.Min(FixedContracts, MaxContracts);

            double balance = AccountSize;
            if (CompoundProfits)
                balance += SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
            if (UseLiveAccountBalance && State == State.Realtime && Account != null)
            {
                double live = Account.Get(AccountItem.CashValue, Currency.UsDollar);
                if (live > 0)
                    balance = live;
            }
            double tickValue = Instrument.MasterInstrument.PointValue * TickSize;
            double perContract = riskTicks * tickValue;
            if (perContract <= 0)
                return 0;
            int qty = (int)Math.Floor(balance * RiskPercent / 100.0 / perContract);
            return Math.Min(qty, MaxContracts);
        }

        #endregion

        #region Higher-timeframe logic

        /// <summary>Order flow: a CISD on the order-flow series (5-minute by default) sets the bias.</summary>
        private void OnOrderFlowBar()
        {
            if (CurrentBars[OF] < 5)
                return;
            int sig = biasCisd.Update(CurrentBars[OF], Opens[OF][0], Highs[OF][0], Lows[OF][0], Closes[OF][0],
                                      LowestLow(OF, BiasCisdLookback), HighestHigh(OF, BiasCisdLookback));
            bool beforeLock = !LockOrderFlow || MinsIntoDay(ToNy(Times[OF][0])) <= HhmmToDayMins(OrderFlowLockTime);
            if (sig != 0)
            {
                if (sig != bias)
                    Note("Order flow -> " + (sig > 0 ? "BULLISH" : "BEARISH") + " (" + OrderFlowMinutes + "m CISD at " + biasCisd.FiredLevel + ")"
                         + (beforeLock ? "" : "; ignored today, direction locked at " + HhmmText(OrderFlowLockTime)));
                bias = sig;
                biasTime = Times[OF][0];
            }
            // until the lock time the day's direction follows the live order flow; after it, it stays fixed
            if (beforeLock)
            {
                lockedBias = bias;
                lockedBiasTime = biasTime;
            }
        }

        /// <summary>M15 / H1: PD arrays, swing liquidity, M15 structure and dealing range.</summary>
        private void OnHigherTimeframeBar(int s)
        {
            if (CurrentBars[s] < 5)
                return;
            string label = s == M15 ? "M15" : "H1";
            double c = Closes[s][0];

            if (s == M15)
            {
                if (!double.IsNaN(m15SwingHigh) && !m15HighBroken && c > m15SwingHigh) { m15HighBroken = true; lastStructureBreak = 1; }
                if (!double.IsNaN(m15SwingLow) && !m15LowBroken && c < m15SwingLow) { m15LowBroken = true; lastStructureBreak = -1; }
            }

            // a PD array closed through on its own timeframe is dead; a dead FVG becomes an IFVG
            int n = zones.Count;
            for (int i = 0; i < n; i++)
            {
                Zone z = zones[i];
                if (z.Dead || z.Source != s)
                    continue;
                bool failed = (z.Dir > 0 && c < z.Bottom) || (z.Dir < 0 && c > z.Top);
                if (!failed)
                    continue;
                z.Dead = true;
                if (z.IsFvg)
                    AddZone(z.Top, z.Bottom, -z.Dir, label + " IFVG", s, false, z.StartTime);
            }

            // new FVG (+ the order block that launched it)
            double minGap = MinHtfFvgTicks * TickSize - 1e-9;
            if (Lows[s][0] - Highs[s][2] >= minGap)
            {
                AddZone(Lows[s][0], Highs[s][2], 1, label + " FVG", s, true, Times[s][2]);
                if (UseOrderBlocks)
                    AddOrderBlock(s, label, 1);
            }
            else if (Lows[s][2] - Highs[s][0] >= minGap)
            {
                AddZone(Lows[s][2], Highs[s][0], -1, label + " FVG", s, true, Times[s][2]);
                if (UseOrderBlocks)
                    AddOrderBlock(s, label, -1);
            }

            // swing highs / lows (fractal) = external liquidity
            int S = HtfSwingStrength;
            if (CurrentBars[s] >= 2 * S + 1)
            {
                double hS = Highs[s][S], lS = Lows[s][S];
                bool isHigh = true, isLow = true;
                for (int k = 1; k <= S; k++)
                {
                    if (Highs[s][S + k] >= hS || Highs[s][S - k] > hS) isHigh = false;
                    if (Lows[s][S + k] <= lS || Lows[s][S - k] < lS) isLow = false;
                }
                if (isHigh)
                {
                    AddPool(hS, 1, label + " swing high", true);
                    if (s == M15) { m15SwingHigh = hS; m15SwingHighTime = Times[s][S]; m15HighBroken = false; }
                }
                if (isLow)
                {
                    AddPool(lS, -1, label + " swing low", true);
                    if (s == M15) { m15SwingLow = lS; m15SwingLowTime = Times[s][S]; m15LowBroken = false; }
                }
            }
        }

        /// <summary>Bullish OB = last down-close candle before the up displacement (bearish: mirror).</summary>
        private void AddOrderBlock(int s, string label, int dir)
        {
            for (int k = 2; k <= 4 && k <= CurrentBars[s]; k++)
            {
                bool opposite = dir > 0 ? Closes[s][k] < Opens[s][k] : Closes[s][k] > Opens[s][k];
                if (!opposite)
                    continue;
                int abs = CurrentBars[s] - k;
                int[] last = dir > 0 ? lastBullObBar : lastBearObBar;
                if (last[s] == abs)
                    return;
                last[s] = abs;
                AddZone(Highs[s][k], Lows[s][k], dir, label + " OB", s, false, Times[s][k + 1]);
                return;
            }
        }

        #endregion

        #region Order events

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            if (order.Name != LongSignal && order.Name != ShortSignal)
                return;
            entryOrder = order;
            if (Order.IsTerminalState(orderState))
            {
                entryOrder = null;
                if (filled == 0 && !awaitingResult)
                    plan = null;    // cancelled / rejected without a fill
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null)
                return;
            string n = execution.Order.Name;
            if ((n != LongSignal && n != ShortSignal) || plan == null)
                return;

            if (execution.Order.OrderId != lastFilledOrderId)
            {
                lastFilledOrderId = execution.Order.OrderId;
                tradesToday++;
                awaitingResult = true;
                tradeCountAtEntry = SystemPerformance.AllTrades.Count;
                plan.BestPrice = price;
                plan.BeMoved = false;
            }
            plan.FillPrice = execution.Order.AverageFillPrice > 0 ? execution.Order.AverageFillPrice : price;
        }

        #endregion

        #region Helpers

        /// <summary>True after the order-flow lock time (10:10) until the trading day ends at 18:00.</summary>
        private bool OrderFlowLocked()
        {
            return LockOrderFlow && MinsIntoDay(ToNy(Times[0][0])) > HhmmToDayMins(OrderFlowLockTime);
        }

        private int CurrentBias()
        {
            bool locked = OrderFlowLocked();
            int b = locked ? lockedBias : bias;
            DateTime bt = locked ? lockedBiasTime : biasTime;
            if (b == 0)
                return 0;
            if (BiasMaxAgeHours > 0 && (Times[0][0] - bt).TotalHours > BiasMaxAgeHours)
                return 0;
            if (RequireStructureBreak && lastStructureBreak != b)
                return 0;
            return b;
        }

        private void AddZone(double top, double bottom, int dir, string kind, int source, bool isFvg, DateTime start)
        {
            Zone z = new Zone();
            z.Top = Math.Max(top, bottom);
            z.Bottom = Math.Min(top, bottom);
            z.Dir = dir;
            z.Kind = kind;
            z.Source = source;
            z.IsFvg = isFvg;
            z.Created = Time[0];
            z.StartTime = start;
            z.ExpiresDate = DateTime.MaxValue;
            zones.Add(z);
        }

        private void AddPool(double price, int side, string name, bool isSwing)
        {
            if (double.IsNaN(price) || price <= 0)
                return;
            Pool p = new Pool();
            p.Price = price;
            p.Side = side;
            p.Name = name;
            p.IsSwing = isSwing;
            p.Created = Time[0];
            pools.Add(p);
        }

        private double LowestLow(int bip, int n)
        {
            double v = double.MaxValue;
            int cb = CurrentBars[bip];
            for (int k = 1; k <= n && k <= cb; k++)
                v = Math.Min(v, Lows[bip][k]);
            return v;
        }

        private double HighestHigh(int bip, int n)
        {
            double v = double.MinValue;
            int cb = CurrentBars[bip];
            for (int k = 1; k <= n && k <= cb; k++)
                v = Math.Max(v, Highs[bip][k]);
            return v;
        }

        private DateTime ToNy(DateTime t)
        {
            DateTime unspecified = DateTime.SpecifyKind(t, DateTimeKind.Unspecified);
            return TimeZoneInfo.ConvertTime(unspecified, Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int Hhmm(DateTime t)
        {
            return t.Hour * 100 + t.Minute;
        }

        private static string HhmmText(int hhmm)
        {
            return (hhmm / 100).ToString("00") + ":" + (hhmm % 100).ToString("00");
        }

        /// <summary>True when a bar that CLOSES at hhmm lies in (start, end]; handles windows past midnight.</summary>
        private static bool InWindow(int hhmm, int start, int end)
        {
            if (start == end) return false;
            if (start < end) return hhmm > start && hhmm <= end;
            return hhmm > start || hhmm <= end;
        }

        /// <summary>Trading date: a bar closing after 18:00 belongs to the next day.</summary>
        private static DateTime TradingDate(DateTime ny)
        {
            return ny.AddSeconds(-1).AddHours(6).Date;
        }

        private static DateTime WeekStart(DateTime tradingDate)
        {
            int diff = ((int)tradingDate.DayOfWeek + 6) % 7;
            return tradingDate.AddDays(-diff).Date;
        }

        /// <summary>Minutes since 18:00 for a bar closing at this time (1..1440).</summary>
        private static int MinsIntoDay(DateTime ny)
        {
            int m = (ny.Hour * 60 + ny.Minute - 1080 + 1440) % 1440;
            return m == 0 ? 1440 : m;
        }

        /// <summary>Minutes since 18:00 of an HHMM clock time (0..1439).</summary>
        private static int HhmmToDayMins(int hhmm)
        {
            return ((hhmm / 100) * 60 + hhmm % 100 - 1080 + 1440) % 1440;
        }

        private void Note(string text)
        {
            lastNote = text;
            if (LogToOutput)
                Print(Time[0].ToString("yyyy-MM-dd HH:mm") + "  " + text);
        }

        private void DrawStatus()
        {
            int b = CurrentBias();
            string flow = b > 0 ? "BULLISH (buys only)" : b < 0 ? "BEARISH (sells only)" : "NEUTRAL (no trades)";
            string st;
            if (!instrumentOk) st = "NOT TRADING: use a " + RequiredInstrument.Trim() + " chart (this is " + Instrument.MasterInstrument.Name + ")";
            else if (Position.MarketPosition != MarketPosition.Flat) st = "in a trade";
            else if (entryOrder != null) st = "entry order working";
            else if (doneForDay) st = "done for the day (" + doneReason + ")";
            else if (setup != null) st = (setup.Dir > 0 ? "long" : "short") + " setup armed: " + setup.Reason
                                         + (setup.MssBar >= 0 ? "; MSS done, waiting for the entry model" : "; waiting for 1-minute MSS + entry model");
            else st = "waiting for a liquidity sweep (" + HhmmText(SetupStart) + "-" + HhmmText(SetupEnd) + ")";
            string text = "TFS Flipper\n"
                        + "Order flow (" + OrderFlowMinutes + "m CISD" + (OrderFlowLocked() ? ", locked at " + HhmmText(OrderFlowLockTime) : "") + "): " + flow + "\n"
                        + "State: " + st + "\n"
                        + "Trades today: " + tradesToday + " / " + MaxTradesPerDay + "\n"
                        + "Last: " + lastNote;
            // coloured box (order flow colour), no border, 30% opacity
            Brush box = b > 0 ? Brushes.LimeGreen : b < 0 ? Brushes.Red : Brushes.Gray;
            Brush textBrush = statusTextBrush ?? Brushes.White;
            Draw.TextFixed(this, "tfsStatus", text, TextPosition.TopLeft, textBrush, statusFont,
                           Brushes.Transparent, box, BoxOpacity);
        }

        #endregion

        #region Properties

        // ---------- 0. Instrument ----------
        [NinjaScriptProperty]
        [Display(Name = "Trade only this instrument", Description = "Master instrument name, e.g. MNQ. On any other instrument the strategy places no orders. Blank = any instrument.", Order = 1, GroupName = "0. Instrument")]
        public string RequiredInstrument { get; set; }

        // ---------- 1. Sessions ----------
        [NinjaScriptProperty]
        [Display(Name = "Time zone id", Description = "Windows time zone for all times below.", Order = 1, GroupName = "1. Sessions (HHMM)")]
        public string TimeZoneId { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trading window start", Description = "No buys or sells before this. Default 10:00 (the PDF uses 9:30).", Order = 2, GroupName = "1. Sessions (HHMM)")]
        public int TradeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trading window end", Description = "No entries after this; unfilled orders are cancelled (PDF: 11:30).", Order = 3, GroupName = "1. Sessions (HHMM)")]
        public int TradeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Sweep window start", Description = "A liquidity sweep (or tap) from this time can arm a setup. Default 09:50.", Order = 4, GroupName = "1. Sessions (HHMM)")]
        public int SetupStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Sweep window end", Description = "No new setups after this. An armed setup can still be entered until the trading window ends. Default 10:20.", Order = 5, GroupName = "1. Sessions (HHMM)")]
        public int SetupEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flatten open trades", Order = 6, GroupName = "1. Sessions (HHMM)")]
        public bool UseFlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "1. Sessions (HHMM)")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia start", Order = 8, GroupName = "1. Sessions (HHMM)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia end", Order = 9, GroupName = "1. Sessions (HHMM)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London start", Order = 10, GroupName = "1. Sessions (HHMM)")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London end", Order = 11, GroupName = "1. Sessions (HHMM)")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Daily open time", Description = "1800 = futures daily candle open, 0000 = midnight open.", Order = 12, GroupName = "1. Sessions (HHMM)")]
        public int DailyOpenTime { get; set; }

        // ---------- 2. Order flow ----------
        [NinjaScriptProperty]
        [Range(1, 240)]
        [Display(Name = "Order flow timeframe (minutes)", Description = "Candles whose CISD sets the order flow. Default 5; the PDF uses 15.", Order = 1, GroupName = "2. Order flow (bias)")]
        public int OrderFlowMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Lock order flow", Description = "Find the direction before the lock time, then keep it for the rest of the day.", Order = 3, GroupName = "2. Order flow (bias)")]
        public bool LockOrderFlow { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Order flow lock time (HHMM)", Description = "Direction as it is at this time (a CISD on the candle closing now still counts) is kept for the rest of the day.", Order = 4, GroupName = "2. Order flow (bias)")]
        public int OrderFlowLockTime { get; set; }

        [NinjaScriptProperty]
        [Range(2, 100)]
        [Display(Name = "Order flow CISD lookback (bars)", Description = "The run that is flipped must make the lowest low / highest high of this many order-flow candles (12 x 5 minutes = 1 hour).", Order = 2, GroupName = "2. Order flow (bias)")]
        public int BiasCisdLookback { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Also require M15 structure break", Description = "Bias also needs the last M15 swing break in the same direction.", Order = 5, GroupName = "2. Order flow (bias)")]
        public bool RequireStructureBreak { get; set; }

        [NinjaScriptProperty]
        [Range(0, 500)]
        [Display(Name = "Bias max age (hours, 0 = off)", Description = "Neutral (no trades) when the last order-flow CISD is older than this.", Order = 6, GroupName = "2. Order flow (bias)")]
        public int BiasMaxAgeHours { get; set; }

        // ---------- 3. Setup ----------
        [NinjaScriptProperty]
        [Display(Name = "Setup trigger", Order = 1, GroupName = "3. Setup (IRL / liquidity)")]
        public TfsSetupTrigger SetupTrigger { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "IRL timeframe", Order = 2, GroupName = "3. Setup (IRL / liquidity)")]
        public TfsIrlTimeframe IrlTimeframe { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use order blocks", Order = 3, GroupName = "3. Setup (IRL / liquidity)")]
        public bool UseOrderBlocks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use NDOG / NWOG", Order = 4, GroupName = "3. Setup (IRL / liquidity)")]
        public bool UseOpeningGaps { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Sweeps of M15 / H1 swings arm", Order = 5, GroupName = "3. Setup (IRL / liquidity)")]
        public bool SweepUseHtfSwings { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min M15 / H1 FVG (ticks)", Order = 6, GroupName = "3. Setup (IRL / liquidity)")]
        public int MinHtfFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "M15 / H1 swing strength", Order = 7, GroupName = "3. Setup (IRL / liquidity)")]
        public int HtfSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(1, 60)]
        [Display(Name = "Max age of PD arrays (days)", Order = 8, GroupName = "3. Setup (IRL / liquidity)")]
        public int ZoneMaxAgeDays { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Setup expiry (bars)", Description = "Drop the setup this many bars after its last new extreme / trigger.", Order = 9, GroupName = "3. Setup (IRL / liquidity)")]
        public int SetupExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require discount / premium", Description = "Buy only below the M15 dealing-range midpoint, sell only above it.", Order = 10, GroupName = "3. Setup (IRL / liquidity)")]
        public bool RequireDiscount { get; set; }

        // ---------- 4. Entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry model", Order = 1, GroupName = "4. Entry model")]
        public TfsEntryModel EntryModel { get; set; }

        [NinjaScriptProperty]
        [Range(2, 100)]
        [Display(Name = "Entry CISD lookback (bars)", Order = 2, GroupName = "4. Entry model")]
        public int EntryCisdLookback { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Confluence window (bars)", Description = "Max bars between the CISD and the IFVG / breaker close.", Order = 3, GroupName = "4. Entry model")]
        public int ConfluenceBars { get; set; }

        [NinjaScriptProperty]
        [Range(3, 200)]
        [Display(Name = "FVG lookback for IFVG (bars)", Order = 4, GroupName = "4. Entry model")]
        public int FvgLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min chart FVG (ticks)", Order = 5, GroupName = "4. Entry model")]
        public int MinEntryFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry order", Order = 6, GroupName = "4. Entry model")]
        public TfsEntryMode EntryMode { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Limit order expiry (bars)", Order = 7, GroupName = "4. Entry model")]
        public int LimitExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Open filter (OLHC / OHLC)", Order = 8, GroupName = "4. Entry model")]
        public TfsOpenFilter OpenFilter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker = continuous candles", Description = "On: the breaker spans every consecutive opposite-close candle before the run. Off: only the last one.", Order = 9, GroupName = "4. Entry model")]
        public bool BreakerContinuousCandles { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max breaker candles", Order = 10, GroupName = "4. Entry model")]
        public int MaxBreakerCandles { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require 1-minute MSS", Description = "After the sweep, a 1-minute candle must close beyond the last 1-minute swing before the extreme (market structure shift) as well as the entry model confirming.", Order = 11, GroupName = "4. Entry model")]
        public bool RequireMss { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "MSS swing strength (bars each side)", Order = 12, GroupName = "4. Entry model")]
        public int MssSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(5, 500)]
        [Display(Name = "MSS swing lookback (bars)", Description = "How far before the extreme to look for the swing the MSS must break.", Order = 13, GroupName = "4. Entry model")]
        public int MssLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(0, 120)]
        [Display(Name = "MSS window (bars)", Description = "If the entry model confirms first, the MSS must follow within this many bars.", Order = 14, GroupName = "4. Entry model")]
        public int MssWindowBars { get; set; }

        // ---------- 5. Stop and target ----------
        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer (ticks)", Description = "Beyond the setup extreme.", Order = 1, GroupName = "5. Stop and target")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 5000)]
        [Display(Name = "Min stop (ticks)", Order = 2, GroupName = "5. Stop and target")]
        public int MinStopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10000)]
        [Display(Name = "Max stop (ticks)", Description = "Skip setups with a wider stop.", Order = 3, GroupName = "5. Stop and target")]
        public int MaxStopTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target mode", Order = 4, GroupName = "5. Stop and target")]
        public TfsTargetMode TargetMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Min R:R", Description = "PDF: lose 1R, win 2R+.", Order = 5, GroupName = "5. Stop and target")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Fixed R:R", Order = 6, GroupName = "5. Stop and target")]
        public double FixedRR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Max R:R for liquidity target (0 = off)", Order = 7, GroupName = "5. Stop and target")]
        public double MaxRR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Target offset (ticks)", Description = "Exit this many ticks before the liquidity level.", Order = 8, GroupName = "5. Stop and target")]
        public int TargetOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Break-even at R (0 = off)", Order = 9, GroupName = "5. Stop and target")]
        public double BreakEvenAtR { get; set; }

        // ---------- 6. Size ----------
        [NinjaScriptProperty]
        [Display(Name = "Sizing", Order = 1, GroupName = "6. Position size")]
        public TfsSizingMode SizingMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.01, 10)]
        [Display(Name = "Risk per trade (%)", Description = "PDF: 0.5% to 1%.", Order = 2, GroupName = "6. Position size")]
        public double RiskPercent { get; set; }

        [NinjaScriptProperty]
        [Range(100, 100000000)]
        [Display(Name = "Account size ($)", Order = 3, GroupName = "6. Position size")]
        public double AccountSize { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Add closed P&L to account size", Order = 4, GroupName = "6. Position size")]
        public bool CompoundProfits { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use live account balance (real-time)", Order = 5, GroupName = "6. Position size")]
        public bool UseLiveAccountBalance { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Fixed contracts", Order = 6, GroupName = "6. Position size")]
        public int FixedContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Order = 7, GroupName = "6. Position size")]
        public int MaxContracts { get; set; }

        // ---------- 7. Daily rules ----------
        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per day", Description = "PDF: two trade ideas per day.", Order = 1, GroupName = "7. Daily rules")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a win", Order = 2, GroupName = "7. Daily rules")]
        public bool StopAfterWin { get; set; }

        // ---------- 8. SMT ----------
        [NinjaScriptProperty]
        [Display(Name = "SMT instrument (blank = off)", Description = "e.g. 'MES 03-27' (or 'ES 03-27'). When set, every entry needs SMT divergence.", Order = 1, GroupName = "8. SMT (optional)")]
        public string SmtSymbol { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "SMT inverse correlation", Description = "Tick for an inversely correlated market such as DXY.", Order = 2, GroupName = "8. SMT (optional)")]
        public bool SmtInverse { get; set; }

        [NinjaScriptProperty]
        [Range(5, 200)]
        [Display(Name = "SMT reference window (bars)", Order = 3, GroupName = "8. SMT (optional)")]
        public int SmtLookbackBars { get; set; }

        // ---------- 9. Display ----------
        [Display(Name = "Show drawings", Order = 1, GroupName = "9. Display")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Show dealing range", Description = "M15 dealing range: high, EQ 0.5, low, premium (red) and discount (green) shading.", Order = 6, GroupName = "9. Display")]
        public bool ShowDealingRange { get; set; }

        [Range(0, 100)]
        [Display(Name = "Dealing range shading opacity (%)", Order = 7, GroupName = "9. Display")]
        public int DealingRangeOpacity { get; set; }

        [Range(0, 100)]
        [Display(Name = "Note and label box opacity (%)", Description = "Status note box: green = bullish order flow, red = bearish, grey = neutral. Label boxes use the label's colour. No border.", Order = 2, GroupName = "9. Display")]
        public int BoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 3, GroupName = "9. Display")]
        public int StatusTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 4, GroupName = "9. Display")]
        public int LabelTextSize { get; set; }

        [Display(Name = "Log to Output window", Order = 5, GroupName = "9. Display")]
        public bool LogToOutput { get; set; }

        #endregion
    }
}
