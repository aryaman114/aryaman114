// =====================================================================================
//  IctOpeningRangeStrategy  -  NinjaTrader 8 strategy (MNQ / MGC, buys and sells)
//
//  The ICT opening range model, made mechanical, for six opening ranges (New York time):
//
//      Asia          20:00-20:30   orders 20:30-22:00   flat 23:00   (the evening before)
//      Midnight      00:00-00:30   orders 03:00-05:00   flat 06:00
//      London        01:30-02:00   orders 02:00-04:00   flat 05:00
//      NY kill zone  07:00-07:30   orders 07:30-09:30   flat 10:30
//      AM session    09:30-10:00   orders 10:00-11:00   flat 12:00
//      PM session    13:30-14:00   orders 14:00-15:10   flat 15:50
//
//  Each range can be switched Auto / On / Off / Chart only, its times changed, and its direction set to
//  both, buy only or sell only. Auto turns on the AM range for MNQ / NQ and the NY kill zone
//  range for MGC / GC. Every range works on its own; risk rules and the one-position-at-a-time
//  rule are shared by all of them.
//
//    1. Range    : marks the opening price, high, low, midpoint (CE), quadrants and standard
//                  deviation projections.
//    2. Raid     : price takes liquidity first. During the range: the high / low of the hour
//                  before the range. After the range: the range high / low (false breakout).
//                  Taking a HIGH sets up a SELL, taking a LOW sets up a BUY.
//    3. MSS      : a candle closes through the last swing that formed before the raid extreme.
//    4. FVG      : a fair value gap in the trade direction, made by a displacement candle
//                  (body >= 1.5 x the average body), after the raid extreme.
//    5. Order    : limit at the FVG edge (or its midpoint), only inside that range's order
//                  window and never in the news blackout. Stop beyond the raid extreme (+ buffer).
//    6. Target   : the first standard deviation projection of the range (range low / high,
//                  then 0.5, 1, 1.5, 2, 2.5 SD) that pays at least the minimum reward : risk.
//    7. Risk     : contracts sized from the $ risk per trade, never more than the $ left before
//                  the daily loss limit; max trades a day; stop for the day after a win;
//                  flat at the range's flatten time. One position at a time.
//
//  Chart notes (emoji, each with its range's name): range high swept, range low swept, standard
//  deviation projection reached, and each trade's result (target / stop / flatten, $).
//
//  Invalidations (cancel / reset): a new extreme beyond the raid, the FVG closed through, the
//  target reached before the fill, no MSS or no displacement FVG in time, range too small or
//  too large, against the midnight open (if that filter is on), news dates.
//
//  The trading day starts at 18:00 New York (the CME open), so the daily P&L, the trade count
//  and the daily loss limit reset there, as at most prop firms.
//
//  Run it on a 1-minute chart with 24-hour (ETH) trading hours. Bar times are converted to
//  New York time, so the PC time zone does not matter.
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
    public enum IctOrSwitch
    {
        Auto,       // AM for MNQ / NQ (and other markets), NY kill zone for MGC / GC
        On,
        Off,
        ChartOnly   // drawn with its notes (sweeps, projections reached), never traded
    }

    public enum IctOrDirection
    {
        Both,
        BuyOnly,
        SellOnly
    }

    public enum IctOrNoteDisplay
    {
        AtPriceLevel,   // the note box sits on the price that was taken / reached, with a short dotted line at that level
        AtCandle        // the note box sits above the candle's high or below its low
    }

    public enum IctOrNoteStyle
    {
        Compact,    // short: emoji, range, what (no price), e.g. "AM high", "AM -1.0", "AM +415"
        Detailed,   // long: with prices, e.g. "AM high swept 21025.00", "AM sell target 20965.00 +415.00 $"
        EmojiOnly   // just the emoji, no text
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

        /// <summary>One opening range and its two sides, with today's levels.</summary>
        private class OrRange
        {
            public string Code, Name;
            public bool On;                       // traded
            public bool Tracked;                  // traded or chart only: levels, drawings and notes
            public IctOrDirection Direction;
            public int OrS, OrE, EnS, EnE, Flat;    // minutes after 18:00 (the start of the trading day)
            public double MinRange, MaxRange;
            public Side Sell, Buy;
            // today
            public double PreHi, PreLo;
            public int PreStartBar;
            public double Open, Hi, Lo;
            public int StartBar, EndBar;     // first and last candle of the range
            public bool Done, Ok;
            public double DayHi, DayLo;            // since the range started
            public Fvg FirstPfvg;
            public bool HiSwept, LoSwept;
            public int UpHits, DnHits;            // bit k: the (k + 1) x 0.5 SD projection was reached

            public void NewDay()
            {
                PreHi = double.MinValue; PreLo = double.MaxValue; PreStartBar = -1;
                Hi = double.MinValue; Lo = double.MaxValue; StartBar = -1; EndBar = -1; Open = 0;
                DayHi = double.MinValue; DayLo = double.MaxValue;
                Done = false; Ok = false;
                FirstPfvg = null;
                HiSwept = false; LoSwept = false; UpHits = 0; DnHits = 0;
            }
        }

        private class Side
        {
            public OrRange R;
            public int Dir;              // -1 sell (raids highs), +1 buy (raids lows)
            public string Name;          // "AM session sell"
            public string Signal;        // entry signal name, e.g. "ICT AM Short"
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
        private readonly List<OrRange> ranges = new List<OrRange>();
        private readonly List<Side> sides = new List<Side>();
        private readonly Dictionary<string, Side> bySignal = new Dictionary<string, Side>();
        private Side working;          // side whose entry order is working or filled
        private Order entryOrder;

        private double stopBuffer, minStop;
        private readonly HashSet<DateTime> noTradeDates = new HashSet<DateTime>();
        private readonly List<int> newsTimes = new List<int>();

        // the trading day
        private DateTime curDate = DateTime.MinValue;
        private string dayKey = "";
        private double midnightOpen;
        private int midnightBar;
        private int tradesToday;
        private double dayPnl;
        private int seenTrades;
        private bool stoppedForDay;
        private string stopReason = "";

        // drawing
        private Brush textBrush;
        private SimpleFont labelFont, statusFont, noteFont;
        private int noteBar = -1, noteUp, noteDown;   // stacks notes made on the same candle
        private readonly List<double> notePrices = new List<double>();   // note levels already used on this candle

        /// <summary>The dotted level line of a note at a price level, grown to the right as candles come.</summary>
        private class NoteLine
        {
            public string Tag;
            public double Price;
            public int Bar;
            public Brush Colour;
        }
        private readonly List<NoteLine> noteLines = new List<NoteLine>();
        private string lastNote = "";
        private int lastCloseMin;
        private int lastExitKind;      // 1 target, 2 stop, 3 flatten
        private double lastExitPrice;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT opening ranges (Asia, Midnight, London, NY kill zone, AM, PM), each on / off with its own times: "
                            + "raid of liquidity, MSS, displacement FVG entry, standard deviation targets. Buys and sells. "
                            + "Prop-firm risk rules (risk per trade, daily loss limit, stop after a win).";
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

                // the six opening ranges
                AsiaRange = IctOrSwitch.Auto; AsiaDirection = IctOrDirection.Both;
                AsiaRangeStart = 2000; AsiaRangeEnd = 2030; AsiaOrdersFrom = 2030; AsiaOrdersUntil = 2200; AsiaFlatten = 2300;
                MidnightRange = IctOrSwitch.Auto; MidnightDirection = IctOrDirection.Both;
                MidnightRangeStart = 0; MidnightRangeEnd = 30; MidnightOrdersFrom = 300; MidnightOrdersUntil = 500; MidnightFlatten = 600;
                LondonRange = IctOrSwitch.Auto; LondonDirection = IctOrDirection.Both;
                LondonRangeStart = 130; LondonRangeEnd = 200; LondonOrdersFrom = 200; LondonOrdersUntil = 400; LondonFlatten = 500;
                KillZoneRange = IctOrSwitch.Auto; KillZoneDirection = IctOrDirection.Both;
                KillZoneRangeStart = 700; KillZoneRangeEnd = 730; KillZoneOrdersFrom = 730; KillZoneOrdersUntil = 930; KillZoneFlatten = 1030;
                AmRange = IctOrSwitch.Auto; AmDirection = IctOrDirection.Both;
                AmRangeStart = 930; AmRangeEnd = 1000; AmOrdersFrom = 1000; AmOrdersUntil = 1100; AmFlatten = 1200;
                PmRange = IctOrSwitch.Auto; PmDirection = IctOrDirection.Both;
                PmRangeStart = 1330; PmRangeEnd = 1400; PmOrdersFrom = 1400; PmOrdersUntil = 1510; PmFlatten = 1550;

                // all ranges
                LiquidityLookbackMinutes = 60;
                NewsTimes = "0830,1000";
                NewsBlackoutMinutes = 2;
                NoTradeDates = "";

                // setup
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

                // exits
                StopBufferPoints = 0;
                MinStopPoints = 0;
                TargetMode = IctOrTarget.StandardDeviation;
                MinRR = 2.0;
                MaxSd = 2.5;
                FixedRR = 2.0;
                BreakevenAtR = 0;

                // risk (prop firm)
                RiskPerTrade = 200;
                FixedContracts = 1;
                MaxContracts = 10;
                DailyLossLimit = 400;
                DailyProfitTarget = 0;
                MaxTradesPerDay = 2;
                StopAfterWin = true;
                CommissionPerContract = 1.0;
                SlippageTicks = 1;

                // display and chart drawings
                PrintEvents = true;
                ShowDrawings = true;
                LineWidth = 1;
                LabelTextSize = 9;
                BoxOpacity = 30;
                LabelTextColor = Brushes.Transparent;
                ShowStatus = true;
                StatusPosition = TextPosition.TopLeft;
                StatusTextSize = 10;
                StatusTextColor = Brushes.Transparent;
                ShowRangeBox = true;
                RangeBoxColor = Brushes.Gray;
                RangeBoxOpacity = 20;
                ShowRangeVerticals = true;
                RangeVerticalColor = Brushes.Gray;
                RangeVerticalStyle = DashStyleHelper.Dash;
                ShowRangeLabels = true;
                RangeLabelColor = Brushes.Crimson;
                ShowLiquidity = true;
                LiquidityColor = Brushes.DodgerBlue;
                LiquidityStyle = DashStyleHelper.Dash;
                ShowMidnightOpen = true;
                MidnightOpenColor = Brushes.Gray;
                MidnightOpenStyle = DashStyleHelper.Dot;
                ShowRangeLevels = false;
                CeColor = Brushes.HotPink;
                QuadrantColor = Brushes.DimGray;
                OpenColor = Brushes.Goldenrod;
                ShowProjections = false;
                ProjectionColor = Brushes.SlateGray;
                ProjectionStyle = DashStyleHelper.Dot;
                ShowFirstPfvg = true;
                FirstPfvgColor = Brushes.CornflowerBlue;
                FirstPfvgOpacity = 20;
                ShowRaid = true;
                SellColor = Brushes.Orange;
                BuyColor = Brushes.DodgerBlue;
                ShowMss = true;
                MssColor = Brushes.Aqua;
                ShowFvg = true;
                FvgColor = Brushes.Gold;
                FvgOpacity = 25;
                ShowOrderLines = true;
                EntryColor = Brushes.Gold;
                StopColor = Brushes.Red;
                TargetColor = Brushes.LimeGreen;
                ShowOrderPrices = true;
                ShowWindowLines = true;
                WindowColor = Brushes.LimeGreen;
                FlattenColor = Brushes.Red;
                ShowNotes = true;
                NotesUntilEndOfDay = true;
                NoteDisplay = IctOrNoteDisplay.AtPriceLevel;
                NoteLineBars = 6;
                NoteStyle = IctOrNoteStyle.EmojiOnly;
                NoteSweeps = true;
                NoteHighColor = Brushes.Orange;
                NoteLowColor = Brushes.DodgerBlue;
                NoteSd = true;
                NoteSdColor = Brushes.Gold;
                NoteTrades = true;
                NoteWinColor = Brushes.LimeGreen;
                NoteLossColor = Brushes.Red;
                NoteBoxOpacity = 25;
                NoteTextSize = 8;
                NoteTextColor = Brushes.Transparent;
                NoteFont = "Segoe UI Emoji";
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
                noteFont = new SimpleFont(string.IsNullOrEmpty(NoteFont) ? "Segoe UI Emoji" : NoteFont, NoteTextSize);
                statusFont = new SimpleFont("Arial", StatusTextSize);
                ResolveInstrument();
                BuildRanges();
                ParseLists();
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || CurrentBar < Math.Max(2 * SwingStrength + 3, DisplacementAvgBars + 3))
                return;

            DateTime ny = ToNy(Time[0]);
            DateTime barStart = ny.AddMinutes(-BarMinutes());
            int sm = SessionMinute(barStart);     // bar start, minutes after 18:00
            int cm = sm + BarMinutes();           // bar close
            lastCloseMin = cm;
            NewDayCheck(barStart.AddHours(6).Date);

            SyncTrades();
            UpdateSwings();
            UpdateFvgs();

            if (double.IsNaN(midnightOpen) && barStart.Hour == 0)
            {
                midnightOpen = Open[0];
                midnightBar = CurrentBar;
            }

            foreach (OrRange r in ranges)
                UpdateRange(r, sm, cm);

            if (working != null && working.State == IT && Position.MarketPosition == MarketPosition.Flat)
                CloseTrade(working);

            CheckDayLimits();
            foreach (Side s in sides)
                Step(s, cm);
            ManageOrders(cm);
            Breakeven();

            if (working != null && Position.MarketPosition != MarketPosition.Flat && cm >= working.R.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long) ExitLong(FlatName, working.Signal);
                else ExitShort(FlatName, working.Signal);
                Note(working.R.Name + ": flat at " + SessText(working.R.Flat));
            }

            if (ShowDrawings)
                DrawAll(sm, cm);
        }

        #region Ranges and the day

        private void UpdateRange(OrRange r, int sm, int cm)
        {
            if (!r.Tracked)
                return;
            // liquidity before the range
            if (sm >= r.OrS - LiquidityLookbackMinutes && sm < r.OrS)
            {
                if (r.PreStartBar < 0) r.PreStartBar = CurrentBar;
                r.PreHi = Math.Max(r.PreHi, High[0]);
                r.PreLo = Math.Min(r.PreLo, Low[0]);
            }
            // the range itself
            if (sm >= r.OrS && sm < r.OrE)
            {
                if (r.StartBar < 0)
                {
                    r.StartBar = CurrentBar;
                    r.Open = Open[0];
                    if (!stoppedForDay && r.On)
                    {
                        if (r.Direction != IctOrDirection.BuyOnly) Start(r.Sell);
                        if (r.Direction != IctOrDirection.SellOnly) Start(r.Buy);
                    }
                    Note(r.Name + ": range started, open " + Px(r.Open) + (r.PreStartBar >= 0
                         ? "; liquidity above " + Px(r.PreHi) + ", below " + Px(r.PreLo) : ""));
                }
                r.Hi = Math.Max(r.Hi, High[0]);
                r.Lo = Math.Min(r.Lo, Low[0]);
            }
            if (r.StartBar >= 0 && sm >= r.OrS)
            {
                r.DayHi = Math.Max(r.DayHi, High[0]);
                r.DayLo = Math.Min(r.DayLo, Low[0]);
            }
            if (!r.Done && r.StartBar >= 0 && cm >= r.OrE)
            {
                r.Done = true;
                r.EndBar = CurrentBar;
                double size = r.Hi - r.Lo;
                r.Ok = size >= r.MinRange && size <= r.MaxRange;
                Note(string.Format("{0}: range done, high {1} low {2} size {3}{4}", r.Name, Px(r.Hi), Px(r.Lo), Px(size),
                     r.Ok ? "" : " - outside " + Px(r.MinRange) + "-" + Px(r.MaxRange) + ", no trades from this range today"));
                if (!r.Ok)
                {
                    StopSide(r.Sell, "range size");
                    StopSide(r.Buy, "range size");
                }
            }
            else if (r.Done && (NotesUntilEndOfDay || cm <= r.Flat))
                MarkLevels(r);
        }

        /// <summary>Notes when price takes the range high / low or reaches a standard deviation projection (first time each, per day).</summary>
        private void MarkLevels(OrRange r)
        {
            double size = r.Hi - r.Lo;
            if (!r.HiSwept && High[0] > r.Hi)
            {
                r.HiSwept = true;
                Note(r.Name + ": range high " + Px(r.Hi) + " swept");
                if (NoteSweeps) ChartNote(r, "hs", NoteText("\U0001F53A", r.Code + " high", r.Code + " high swept " + Px(r.Hi)), true, NoteHighColor, r.Hi);
            }
            if (!r.LoSwept && Low[0] < r.Lo)
            {
                r.LoSwept = true;
                Note(r.Name + ": range low " + Px(r.Lo) + " swept");
                if (NoteSweeps) ChartNote(r, "ls", NoteText("\U0001F53B", r.Code + " low", r.Code + " low swept " + Px(r.Lo)), false, NoteLowColor, r.Lo);
            }
            if (size <= 0)
                return;
            int n = (int)Math.Round(MaxSd * 2);
            for (int k = 0; k < n && k < 30; k++)
            {
                double sd = (k + 1) * 0.5;
                string t = sd.ToString("0.0", CultureInfo.InvariantCulture);
                double up = r.Hi + sd * size, dn = r.Lo - sd * size;
                if ((r.UpHits & (1 << k)) == 0 && High[0] >= up)
                {
                    r.UpHits |= 1 << k;
                    Note(r.Name + ": +" + t + " SD " + Px(up) + " reached");
                    if (NoteSd) ChartNote(r, "u" + t, NoteText("\U0001F3AF", r.Code + " +" + t, r.Code + " +" + t + " SD " + Px(up)), true, NoteSdColor, up);
                }
                if ((r.DnHits & (1 << k)) == 0 && Low[0] <= dn)
                {
                    r.DnHits |= 1 << k;
                    Note(r.Name + ": -" + t + " SD " + Px(dn) + " reached");
                    if (NoteSd) ChartNote(r, "d" + t, NoteText("\U0001F3AF", r.Code + " -" + t, r.Code + " -" + t + " SD " + Px(dn)), false, NoteSdColor, dn);
                }
            }
        }

        private void NewDayCheck(DateTime date)
        {
            if (date == curDate)
                return;
            curDate = date;
            dayKey = date.ToString("yyyyMMdd");
            midnightOpen = double.NaN;
            midnightBar = -1;
            tradesToday = 0;
            dayPnl = 0;
            stoppedForDay = false;
            stopReason = "";
            foreach (OrRange r in ranges)
                r.NewDay();
            foreach (Side s in sides)
            {
                if (s.State == IT)
                    continue;   // a trade still open across the day change keeps its side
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
            string how = lastExitKind == 1 ? "target" : lastExitKind == 2 ? (s.BeDone ? "breakeven stop" : "stop") : "flatten";
            lastExitKind = 0;
            Note(string.Format("{0}: trade closed at the {1} ({2}), {3}{4:0.00} $, day {5:0.00} $", s.Name, how, Px(lastExitPrice),
                               pnl >= 0 ? "+" : "", pnl, dayPnl));
            string icon = how == "target" ? "\u2705" : how == "flatten" ? "\u23F9" : pnl > 0 ? "\u2705" : "\u274C";
            if (NoteTrades)
                ChartNote(s.R, "x" + (s.Dir < 0 ? "S" : "B") + s.TradeNo,
                      NoteText(icon, s.R.Code + " " + (pnl >= 0 ? "+" : "") + pnl.ToString("0", CultureInfo.InvariantCulture),
                               s.R.Code + (s.Dir < 0 ? " sell " : " buy ") + how + " " + Px(lastExitPrice) + "  "
                               + (pnl >= 0 ? "+" : "") + pnl.ToString("0.00", CultureInfo.InvariantCulture) + " $"),
                      (how == "target") == (s.Dir > 0), pnl > 0 ? NoteWinColor : NoteLossColor, lastExitPrice);
            s.State = DN;   // the trade's drawings keep their tags (TradeNo moves on)
            s.TradeNo++;
            if (pnl > 0 && StopAfterWin)
                StopDay("a winning trade - done for the day");
            else if (tradesToday >= MaxTradesPerDay)
                StopDay("max " + MaxTradesPerDay + " trades a day");
            else if (s.R.StartBar >= 0 && lastCloseMin < s.R.EnE)
            {
                // this side needs a fresh raid beyond the range's extreme since it started
                s.State = WK;
                ResetSetup(s);
                s.RearmLevel = s.Dir < 0 ? s.R.DayHi : s.R.DayLo;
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
            foreach (Side s in sides)
                StopSide(s, why);
        }

        private void StopSide(Side s, string why)
        {
            if (s.State == IT)
                return;
            if (s.State == RD)
                CancelSide(s, why);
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

        /// <summary>The setup failed: wait for a new raid beyond the range's extreme (or the old raid extreme).</summary>
        private void Reset(Side s, string why)
        {
            RemoveDrawings(s);
            Note(s.Name + ": " + why + " - waiting for a new raid");
            double ext = s.ExtBar >= 0 ? s.Ext : (s.Dir < 0 ? s.R.DayHi : s.R.DayLo);
            s.RearmLevel = s.Dir < 0 ? Math.Max(ext, s.R.DayHi) : Math.Min(ext, s.R.DayLo);
            ResetSetup(s);
            s.State = WK;
        }

        /// <summary>The liquidity a raid must take: before the range is done, the hour before it;
        /// after, the range high / low. After a reset, also beyond the rearm level.</summary>
        private double LiquidityLevel(Side s, out string name)
        {
            OrRange r = s.R;
            double lvl;
            if (!r.Done)
            {
                lvl = s.Dir < 0 ? r.PreHi : r.PreLo;
                name = s.Dir < 0 ? "pre-range high" : "pre-range low";
                if (r.PreStartBar < 0)
                    lvl = double.NaN;
            }
            else
            {
                lvl = s.Dir < 0 ? r.Hi : r.Lo;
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

        private void Step(Side s, int cm)
        {
            OrRange r = s.R;
            if (s.State == IT || s.State == DN || r.StartBar < 0)
                return;
            int d = s.Dir;

            if (cm >= r.EnE)
            {
                if (s.State == RD)
                    CancelSide(s, "order window over");
                Finish(s, "order window over");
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
                    Reset(s, "FVG closed through");
                    return;
                }
                if (!s.Priced)
                {
                    if (!r.Done)
                        return;   // targets come from the finished range
                    string why;
                    if (!PriceSetup(s, out why))
                        Reset(s, why);
                    return;
                }
                bool targetFirst = d < 0 ? Low[0] <= s.Target : High[0] >= s.Target;
                if (targetFirst && CurrentBar > s.ReadyBar)
                {
                    CancelSide(s, "target reached before the fill");
                    Reset(s, "target reached before the fill");
                }
            }
        }

        /// <summary>Entry at the FVG, stop beyond the raid extreme, target at a standard deviation projection.</summary>
        private bool PriceSetup(Side s, out string why)
        {
            why = "";
            OrRange r = s.R;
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
                tname = FixedRR.ToString("0.#", CultureInfo.InvariantCulture) + "R";
            }
            else
            {
                double size = r.Hi - r.Lo;
                double baseLevel = d < 0 ? r.Lo : r.Hi;
                for (double k = 0; k <= MaxSd + 1e-9; k += 0.5)
                {
                    double lvl = baseLevel + d * k * size;
                    if ((lvl - entry) * d >= MinRR * risk - 1e-9)
                    {
                        target = lvl;
                        tname = k == 0 ? (d < 0 ? "range low" : "range high")
                                       : (d < 0 ? "-" : "+") + k.ToString("0.0", CultureInfo.InvariantCulture) + " SD";
                        break;
                    }
                }
                if (double.IsNaN(target))
                {
                    why = "no SD target within " + MaxSd.ToString("0.0", CultureInfo.InvariantCulture) + " SD pays "
                          + MinRR.ToString("0.0", CultureInfo.InvariantCulture) + "R";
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

        /// <summary>Send a ready order inside its range's order window (not in a news blackout); one position at a time.</summary>
        private void ManageOrders(int cm)
        {
            bool blackout = InBlackout(cm);
            if (blackout && working != null && working.State == RD)
            {
                Side w = working;
                CancelSide(w, "news blackout");
                RemoveOrderLines(w);
                w.PricedBar = -1;
            }
            if (blackout || stoppedForDay || working != null || Position.MarketPosition != MarketPosition.Flat
                || tradesToday >= MaxTradesPerDay)
                return;

            Side s = null;
            foreach (Side c in sides)
                if (c.State == RD && c.Priced && cm >= c.R.EnS && cm < c.R.EnE && (s == null || c.ReadyBar > s.ReadyBar))
                    s = c;
            if (s == null)
                return;

            if (s.Dir < 0 ? Close[0] >= s.Stop : Close[0] <= s.Stop)
            {
                Reset(s, "price already through the stop");
                return;
            }
            string why;
            int qty = SizeFor(s, out why);
            if (qty < 1)
            {
                Reset(s, why);
                return;
            }
            SetStopLoss(s.Signal, CalculationMode.Price, s.Stop, false);
            SetProfitTarget(s.Signal, CalculationMode.Price, s.Target);
            bool marketable = s.Dir > 0 ? s.Entry >= Close[0] : s.Entry <= Close[0];
            if (s.Dir > 0)
            {
                if (marketable) EnterLong(0, qty, s.Signal);
                else EnterLongLimit(0, true, qty, s.Entry, s.Signal);
            }
            else
            {
                if (marketable) EnterShort(0, qty, s.Signal);
                else EnterShortLimit(0, true, qty, s.Entry, s.Signal);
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
                SetStopLoss(s.Signal, CalculationMode.Price, s.Entry, false);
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
                // the first presented FVG of each range: a displacement FVG made inside the range
                if (nf.Displaced)
                    foreach (OrRange r in ranges)
                        if (r.Tracked && r.FirstPfvg == null && r.StartBar >= 0 && nf.CreatedBar - 2 >= r.StartBar && !r.Done)
                        {
                            r.FirstPfvg = nf;
                            Note(string.Format("{0}: 1st presented FVG ({1}) {2}-{3}", r.Name, nf.Dir > 0 ? "bullish" : "bearish",
                                               Px(nf.Bottom), Px(nf.Top)));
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
            if (!bySignal.ContainsKey(order.Name))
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

        private string RangeKey(OrRange r)
        {
            return "ictOR_" + dayKey + "_" + r.Code + "_";
        }

        private string Key(Side s)
        {
            return RangeKey(s.R) + (s.Dir < 0 ? "S" : "B") + s.TradeNo + "_";
        }

        private int Ago(int bar)
        {
            return Math.Max(0, Math.Min(CurrentBar - bar, CurrentBar));
        }

        /// <summary>A text colour setting: Transparent (or none) means the chart's own text colour.</summary>
        private Brush TextColour(Brush b)
        {
            SolidColorBrush sb = b as SolidColorBrush;
            if (b == null || (sb != null && sb.Color.A == 0))
                return textBrush ?? Brushes.White;
            return b;
        }

        private void DrawLabel(string tag, string text, int barsAgo, double y, int row, Brush colour)
        {
            int off = Math.Sign(row) * (LabelTextSize + 3 + (Math.Abs(row) - 1) * (LabelTextSize + 7));
            Draw.Text(this, tag, false, text, barsAgo, y, off, TextColour(LabelTextColor), labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, colour, BoxOpacity);
        }

        private void LineText(string tag, string text, int barsAgo, double y, Brush colour)
        {
            Draw.Text(this, tag, false, text, barsAgo, y, (int)Math.Ceiling(LabelTextSize * 0.75) + 1, colour, labelFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void HLine(string tag, int startAgo, double y, int endAgo, Brush colour, DashStyleHelper style)
        {
            Draw.Line(this, tag, false, startAgo, y, endAgo, y, colour, style, LineWidth);
        }

        /// <summary>The note's text in the chosen style: emoji only, compact (no space after the emoji, no price) or detailed.</summary>
        private string NoteText(string emoji, string compact, string detailed)
        {
            if (NoteStyle == IctOrNoteStyle.EmojiOnly)
                return emoji;
            return NoteStyle == IctOrNoteStyle.Compact ? emoji + compact : emoji + " " + detailed;
        }

        /// <summary>A note with an emoji. At the price level: the box sits on that price over this candle, with a short
        /// dotted line at the level. At the candle: above its high (up) or below its low. Several on one candle stack.</summary>
        private void ChartNote(OrRange r, string id, string text, bool up, Brush colour, double price)
        {
            if (!ShowDrawings || !ShowNotes)
                return;
            if (noteBar != CurrentBar)
            {
                noteBar = CurrentBar;
                noteUp = 0;
                noteDown = 0;
                notePrices.Clear();
            }
            string tag = RangeKey(r) + "n_" + id;
            int step = NoteTextSize + 8;
            if (NoteDisplay == IctOrNoteDisplay.AtCandle)
            {
                int row = up ? 1 + noteUp++ : -(1 + noteDown++);
                int off = Math.Sign(row) * (NoteTextSize + 4 + (Math.Abs(row) - 1) * step);
                Draw.Text(this, tag, false, text, 0, up ? High[0] : Low[0], off, TextColour(NoteTextColor), noteFont,
                          System.Windows.TextAlignment.Center, Brushes.Transparent, colour, NoteBoxOpacity);
                return;
            }
            // at the price level: a second note at (nearly) the same price on this candle goes just below the first
            double near = Math.Max(4 * TickSize, price * 0.0003);
            int same = notePrices.Count(p => Math.Abs(p - price) <= near);
            notePrices.Add(price);
            Draw.Text(this, tag, false, text, 0, price, -same * step, TextColour(NoteTextColor), noteFont,
                      System.Windows.TextAlignment.Center, Brushes.Transparent, colour, NoteBoxOpacity);
            if (NoteLineBars > 0)
            {
                NoteLine nl = new NoteLine();
                nl.Tag = tag + "_line";
                nl.Price = price;
                nl.Bar = CurrentBar;
                nl.Colour = colour;
                noteLines.Add(nl);
                DrawNoteLine(nl);
            }
        }

        private void DrawNoteLine(NoteLine nl)
        {
            Draw.Line(this, nl.Tag, false, Ago(nl.Bar - NoteLineBars), nl.Price, Ago(Math.Min(CurrentBar, nl.Bar + NoteLineBars)), nl.Price,
                      nl.Colour, DashStyleHelper.Dot, LineWidth);
        }

        /// <summary>Grow the note level lines to the right until they are "Note level line" candles long on each side.</summary>
        private void UpdateNoteLines()
        {
            for (int q = noteLines.Count - 1; q >= 0; q--)
            {
                NoteLine nl = noteLines[q];
                if (nl.Bar == CurrentBar)
                    continue;
                DrawNoteLine(nl);
                if (CurrentBar >= nl.Bar + NoteLineBars)
                    noteLines.RemoveAt(q);
            }
        }

        private void DrawAll(int sm, int cm)
        {
            int lastFlat = 0;
            foreach (OrRange r in ranges)
                if (r.Tracked) lastFlat = Math.Max(lastFlat, r.Flat);
            if (ShowMidnightOpen && !double.IsNaN(midnightOpen) && midnightBar >= 0 && sm < lastFlat)
            {
                string k = "ictOR_" + dayKey + "_";
                HLine(k + "mo", Ago(midnightBar), midnightOpen, 0, MidnightOpenColor, MidnightOpenStyle);
                LineText(k + "moT", "Midnight open " + Px(midnightOpen), Ago(midnightBar), midnightOpen, MidnightOpenColor);
            }
            foreach (OrRange r in ranges)
                if (r.Tracked)
                    DrawRange(r, sm, cm);
            foreach (Side s in sides)
                DrawSide(s);
            UpdateNoteLines();
            if (ShowStatus && (State == State.Realtime || CurrentBar >= Bars.Count - 2))
                DrawStatus();
        }

        private void DrawRange(OrRange r, int sm, int cm)
        {
            string k = RangeKey(r);
            string n = r.Code + " ";

            // liquidity before the range
            if (ShowLiquidity && r.PreStartBar >= 0 && r.StartBar >= 0 && sm < r.EnE)
            {
                HLine(k + "pH", Ago(r.PreStartBar), r.PreHi, 0, LiquidityColor, LiquidityStyle);
                HLine(k + "pL", Ago(r.PreStartBar), r.PreLo, 0, LiquidityColor, LiquidityStyle);
                LineText(k + "pHT", n + "liquidity " + Px(r.PreHi), Ago(r.PreStartBar), r.PreHi, LiquidityColor);
                LineText(k + "pLT", n + "liquidity " + Px(r.PreLo), Ago(r.PreStartBar), r.PreLo, LiquidityColor);
            }

            // the range: a box with no border from its high to its low, over the range candles only (not extended),
            // and a vertical line at the range start and at the range end
            if (r.StartBar >= 0 && r.Hi > r.Lo && sm < r.Flat)
            {
                int a = Ago(r.StartBar);
                int endBar = r.Done ? r.EndBar : CurrentBar;
                int e = Ago(endBar);
                int mid = Ago((r.StartBar + endBar) / 2);
                if (ShowRangeBox)
                    Draw.Rectangle(this, k + "box", false, a, r.Hi, e, r.Lo, Brushes.Transparent, RangeBoxColor, RangeBoxOpacity);
                if (ShowRangeLabels)
                {
                    LineText(k + "hT", n + "high " + Px(r.Hi), mid, r.Hi, RangeLabelColor);
                    LineText(k + "lT", n + "low " + Px(r.Lo), mid, r.Lo, RangeLabelColor);
                }
                if (ShowRangeVerticals)
                {
                    // NinjaTrader stamps a bar with its close time: the bar before the first range candle closes at the range start
                    Draw.VerticalLine(this, k + "vS", Ago(r.StartBar - 1), RangeVerticalColor, RangeVerticalStyle, LineWidth);
                    if (r.Done)
                        Draw.VerticalLine(this, k + "vE", e, RangeVerticalColor, RangeVerticalStyle, LineWidth);
                }

                if (r.Done && ShowRangeLevels)
                {
                    double size = r.Hi - r.Lo;
                    HLine(k + "ce", a, r.Lo + size / 2, 0, CeColor, DashStyleHelper.Dash);
                    HLine(k + "q1", a, r.Lo + size / 4, 0, QuadrantColor, DashStyleHelper.Dot);
                    HLine(k + "q3", a, r.Lo + 3 * size / 4, 0, QuadrantColor, DashStyleHelper.Dot);
                    HLine(k + "op", a, r.Open, 0, OpenColor, DashStyleHelper.Dot);
                    LineText(k + "ceT", n + "CE " + Px(r.Lo + size / 2), a, r.Lo + size / 2, CeColor);
                    LineText(k + "opT", n + "open " + Px(r.Open), a, r.Open, OpenColor);
                }
                if (r.Done && ShowProjections && cm <= r.EnE)
                {
                    double size = r.Hi - r.Lo;
                    for (double sd = 0.5; sd <= MaxSd + 1e-9; sd += 0.5)
                    {
                        string t = sd.ToString("0.0", CultureInfo.InvariantCulture);
                        double up = r.Hi + sd * size, dn = r.Lo - sd * size;
                        HLine(k + "u" + t, a, up, 0, ProjectionColor, ProjectionStyle);
                        HLine(k + "d" + t, a, dn, 0, ProjectionColor, ProjectionStyle);
                        LineText(k + "u" + t + "T", n + "+" + t + " SD " + Px(up), a, up, ProjectionColor);
                        LineText(k + "d" + t + "T", n + "-" + t + " SD " + Px(dn), a, dn, ProjectionColor);
                    }
                }
                if (ShowFirstPfvg && r.FirstPfvg != null && cm <= r.EnE)
                {
                    Draw.Rectangle(this, k + "pf", false, Ago(r.FirstPfvg.CreatedBar - 2), r.FirstPfvg.Top, 0, r.FirstPfvg.Bottom,
                                   Brushes.Transparent, FirstPfvgColor, FirstPfvgOpacity);
                    DrawLabel(k + "pfT", n + "1st P.FVG", Ago(r.FirstPfvg.CreatedBar - 2), r.FirstPfvg.Top, 1, FirstPfvgColor);
                }
            }

            if (!r.On || !ShowWindowLines)
                return;   // chart only: no order window to mark
            double top = r.Hi > double.MinValue ? r.Hi : High[0];
            if (cm == r.EnS)
                DrawLabel(k + "w0", n + "orders from " + SessText(r.EnS), 0, top, 3, WindowColor);
            if ((cm == r.EnS && r.EnS != r.OrE) || cm == r.EnE || cm == r.Flat)
                Draw.VerticalLine(this, k + "v" + cm, 0, cm == r.Flat ? FlattenColor : WindowColor, DashStyleHelper.Dash, LineWidth);
            if (cm == r.EnE)
                DrawLabel(k + "w1", n + "no new orders", 0, top, 3, WindowColor);
            if (cm == r.Flat)
                DrawLabel(k + "fl", n + "flat " + SessText(r.Flat), 0, top, 3, FlattenColor);
        }

        private void DrawSide(Side s)
        {
            string k = Key(s);
            int d = s.Dir;
            Brush side = d < 0 ? SellColor : BuyColor;
            if (s.State == DN || s.State == WK || s.ExtBar < 0)
                return;
            if (ShowRaid && s.State != IT)
            {
                int a = Ago(s.ExtBar);
                if (d < 0) Draw.TriangleDown(this, k + "sw", false, a, s.Ext + 2 * TickSize, side);
                else Draw.TriangleUp(this, k + "sw", false, a, s.Ext - 2 * TickSize, side);
                DrawLabel(k + "swT", s.R.Code + " raid " + Px(s.Ext), a, s.Ext, d < 0 ? 2 : -2, side);
            }
            if (ShowMss && s.MssBar >= 0 && s.SwingBar >= 0)
            {
                Draw.Line(this, k + "mss", false, Ago(s.SwingBar), s.MssLevel, Ago(s.MssBar), s.MssLevel, MssColor,
                          DashStyleHelper.Solid, LineWidth);
                DrawLabel(k + "mssT", "MSS " + Px(s.MssLevel), Ago(s.SwingBar), s.MssLevel, d, MssColor);
            }
            if (ShowFvg && s.F != null && (s.State == RD || s.State == IT))
            {
                Draw.Rectangle(this, k + "fvg", false, Ago(s.F.CreatedBar - 2), s.F.Top, s.State == IT ? Ago(Math.Max(s.PricedBar, s.F.CreatedBar)) : 0,
                               s.F.Bottom, Brushes.Transparent, FvgColor, FvgOpacity);
                DrawLabel(k + "fvgT", "FVG", Ago(s.F.CreatedBar - 2), (s.F.Top + s.F.Bottom) / 2, 0, FvgColor);
            }
            if (ShowOrderLines && s.PricedBar >= 0 && (s.State == RD || s.State == IT))
                DrawOrderLines(s, k);
        }

        /// <summary>Entry, stop and target lines from the bar the order went in to now.</summary>
        private void DrawOrderLines(Side s, string k)
        {
            int a = Ago(s.PricedBar);
            int mid = Ago((s.PricedBar + CurrentBar) / 2);
            HLine(k + "en", a, s.Entry, 0, EntryColor, DashStyleHelper.Solid);
            HLine(k + "sl", a, s.Stop, 0, StopColor, DashStyleHelper.Solid);
            HLine(k + "tp", a, s.Target, 0, TargetColor, DashStyleHelper.Solid);
            if (!ShowOrderPrices)
                return;
            LineText(k + "enT", s.R.Code + (s.Dir > 0 ? " buy " : " sell ") + Px(s.Entry) + " x" + s.Qty, mid, s.Entry, EntryColor);
            LineText(k + "slT", "Stop " + Px(s.Stop), mid, s.Stop, StopColor);
            LineText(k + "tpT", "Target " + Px(s.Target) + " (" + s.TargetName + ")", mid, s.Target, TargetColor);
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
                        double lvl = LiquidityLevel(s, out name);
                        return double.IsNaN(lvl) ? "waiting" : "raid beyond " + Px(lvl);
                    }
                case WM: return "raid " + Px(s.Ext) + ", waiting for the MSS";
                case WF: return "MSS, waiting for an FVG";
                case RD:
                    if (!s.Priced) return "FVG found, range not done";
                    return (working == s ? "working " : lastCloseMin < s.R.EnS ? "ready (from " + SessText(s.R.EnS) + ") " : "ready ")
                           + Px(s.Entry) + " / " + Px(s.Stop) + " / " + Px(s.Target);
                case IT: return "IN THE TRADE";
                default: return "-";
            }
        }

        private void DrawStatus()
        {
            string text = string.Format("ICT opening ranges - today: {0} / {1} trades, P&L {2:0.00} $", tradesToday, MaxTradesPerDay, dayPnl)
                        + (DailyLossLimit > 0 ? string.Format(", {0:0.00} $ left before the loss limit", DailyLossLimit + dayPnl) : "")
                        + (stoppedForDay ? "\nStopped: " + stopReason : "");
            foreach (OrRange r in ranges)
            {
                if (!r.Tracked)
                    continue;
                string head = string.Format("\n{0} ({1}-{2}, orders {3}-{4}, flat {5}): ", r.Name, SessText(r.OrS), SessText(r.OrE),
                                            SessText(r.EnS), SessText(r.EnE), SessText(r.Flat));
                if (!r.On)
                    text += head + "chart only" + (r.HiSwept ? ", high swept" : "") + (r.LoSwept ? ", low swept" : "");
                else if (r.StartBar < 0)
                    text += head + "waiting for " + SessText(r.OrS);
                else
                    text += head + (r.Direction != IctOrDirection.BuyOnly ? "sell " + StateText(r.Sell) : "")
                          + (r.Direction == IctOrDirection.Both ? "  |  " : "")
                          + (r.Direction != IctOrDirection.SellOnly ? "buy " + StateText(r.Buy) : "");
            }
            text += "\nLast: " + lastNote;
            Draw.TextFixed(this, "ictOR_status", text, StatusPosition, TextColour(StatusTextColor), statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        #endregion

        #region Ranges, instrument, helpers

        private void BuildRanges()
        {
            ranges.Clear();
            sides.Clear();
            bySignal.Clear();
            bool gold = IsGold();
            AddRange("ASIA", "Asia", AsiaRange, false, AsiaDirection,
                     AsiaRangeStart, AsiaRangeEnd, AsiaOrdersFrom, AsiaOrdersUntil, AsiaFlatten, true);
            AddRange("MOR", "Midnight", MidnightRange, false, MidnightDirection,
                     MidnightRangeStart, MidnightRangeEnd, MidnightOrdersFrom, MidnightOrdersUntil, MidnightFlatten, true);
            AddRange("LOR", "London", LondonRange, false, LondonDirection,
                     LondonRangeStart, LondonRangeEnd, LondonOrdersFrom, LondonOrdersUntil, LondonFlatten, true);
            AddRange("NYKZ", "NY kill zone", KillZoneRange, gold, KillZoneDirection,
                     KillZoneRangeStart, KillZoneRangeEnd, KillZoneOrdersFrom, KillZoneOrdersUntil, KillZoneFlatten, false);
            AddRange("AM", "AM session", AmRange, !gold, AmDirection,
                     AmRangeStart, AmRangeEnd, AmOrdersFrom, AmOrdersUntil, AmFlatten, false);
            AddRange("PM", "PM session", PmRange, false, PmDirection,
                     PmRangeStart, PmRangeEnd, PmOrdersFrom, PmOrdersUntil, PmFlatten, false);
        }

        private void AddRange(string code, string name, IctOrSwitch sw, bool autoOn, IctOrDirection dir,
                              int rs, int re, int es, int ee, int fl, bool overnight)
        {
            OrRange r = new OrRange();
            r.Code = code;
            r.Name = name;
            r.Direction = dir;
            r.On = sw == IctOrSwitch.On || (sw == IctOrSwitch.Auto && autoOn);
            r.Tracked = r.On || sw == IctOrSwitch.ChartOnly;
            r.OrS = SessionMinute(rs); r.OrE = SessionMinute(re);
            r.EnS = SessionMinute(es); r.EnE = SessionMinute(ee); r.Flat = SessionMinute(fl);
            if (r.Tracked && !(r.OrS < r.OrE && r.EnS < r.EnE && r.OrE <= r.EnE && r.EnE <= r.Flat))
            {
                Print(name + " range: times out of order (range start < range end <= orders until <= flatten, orders from < until) - switched off");
                r.On = false;
                r.Tracked = false;
            }
            bool gold = IsGold(), nq = IsNasdaq();
            // auto range size limits: overnight ranges (Asia, Midnight, London) are quieter
            double autoMin = gold ? (overnight ? 1.0 : 2.0) : nq ? (overnight ? 6 : 15) : 0;
            double autoMax = gold ? (overnight ? 30 : 40) : nq ? (overnight ? 150 : 250) : double.MaxValue;
            r.MinRange = MinRangePoints > 0 ? MinRangePoints : autoMin;
            r.MaxRange = MaxRangePoints > 0 ? MaxRangePoints : autoMax;
            r.NewDay();
            r.Sell = NewSide(r, -1);
            r.Buy = NewSide(r, 1);
            ranges.Add(r);
        }

        private Side NewSide(OrRange r, int dir)
        {
            Side s = new Side();
            s.R = r;
            s.Dir = dir;
            s.Name = r.Name + (dir < 0 ? " sell" : " buy");
            s.Signal = "ICT " + r.Code + (dir < 0 ? " Short" : " Long");
            sides.Add(s);
            bySignal[s.Signal] = s;
            return s;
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
                if (int.TryParse(part.Trim().Replace(":", ""), out hhmm) && hhmm >= 0 && hhmm < 2400 && hhmm % 100 < 60)
                    newsTimes.Add(SessionMinute(hhmm));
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

        /// <summary>Minutes after 18:00 New York (the start of the CME trading day): 18:00 = 0, 00:00 = 360, 09:30 = 930.</summary>
        private static int SessionMinute(DateTime t)
        {
            return (t.Hour * 60 + t.Minute - 1080 + 1440) % 1440;
        }

        private static int SessionMinute(int hhmm)
        {
            return ((hhmm / 100) * 60 + hhmm % 100 - 1080 + 1440) % 1440;
        }

        private static string SessText(int sessionMinute)
        {
            int m = (sessionMinute + 1080) % 1440;
            return (m / 60).ToString("00") + ":" + (m % 60).ToString("00");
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

        // ---------- 01. Asia range ----------
        [NinjaScriptProperty]
        [Display(Name = "Asia range", Description = "The evening before (the trading day starts at 18:00). Auto = off. On: traded. Off. Chart only: drawn with notes, not traded.", Order = 1, GroupName = "01. Asia range")]
        public IctOrSwitch AsiaRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 2, GroupName = "01. Asia range")]
        public IctOrDirection AsiaDirection { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", Order = 3, GroupName = "01. Asia range")]
        public int AsiaRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 4, GroupName = "01. Asia range")]
        public int AsiaRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders from", Order = 5, GroupName = "01. Asia range")]
        public int AsiaOrdersFrom { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders until", Order = 6, GroupName = "01. Asia range")]
        public int AsiaOrdersUntil { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "01. Asia range")]
        public int AsiaFlatten { get; set; }

        // ---------- 02. Midnight range ----------
        [NinjaScriptProperty]
        [Display(Name = "Midnight range", Description = "Auto = off. On: traded. Off. Chart only: drawn with notes, not traded.", Order = 1, GroupName = "02. Midnight range")]
        public IctOrSwitch MidnightRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 2, GroupName = "02. Midnight range")]
        public IctOrDirection MidnightDirection { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", Order = 3, GroupName = "02. Midnight range")]
        public int MidnightRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 4, GroupName = "02. Midnight range")]
        public int MidnightRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders from", Order = 5, GroupName = "02. Midnight range")]
        public int MidnightOrdersFrom { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders until", Order = 6, GroupName = "02. Midnight range")]
        public int MidnightOrdersUntil { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "02. Midnight range")]
        public int MidnightFlatten { get; set; }

        // ---------- 03. London range ----------
        [NinjaScriptProperty]
        [Display(Name = "London range", Description = "Auto = off. On: traded. Off. Chart only: drawn with notes, not traded.", Order = 1, GroupName = "03. London range")]
        public IctOrSwitch LondonRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 2, GroupName = "03. London range")]
        public IctOrDirection LondonDirection { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", Order = 3, GroupName = "03. London range")]
        public int LondonRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 4, GroupName = "03. London range")]
        public int LondonRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders from", Order = 5, GroupName = "03. London range")]
        public int LondonOrdersFrom { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders until", Order = 6, GroupName = "03. London range")]
        public int LondonOrdersUntil { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "03. London range")]
        public int LondonFlatten { get; set; }

        // ---------- 04. NY kill zone range ----------
        [NinjaScriptProperty]
        [Display(Name = "NY kill zone range", Description = "Auto = on for MGC / GC, off otherwise. Chart only: drawn with notes, not traded.", Order = 1, GroupName = "04. NY kill zone range")]
        public IctOrSwitch KillZoneRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 2, GroupName = "04. NY kill zone range")]
        public IctOrDirection KillZoneDirection { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", Order = 3, GroupName = "04. NY kill zone range")]
        public int KillZoneRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 4, GroupName = "04. NY kill zone range")]
        public int KillZoneRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders from", Order = 5, GroupName = "04. NY kill zone range")]
        public int KillZoneOrdersFrom { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders until", Order = 6, GroupName = "04. NY kill zone range")]
        public int KillZoneOrdersUntil { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "04. NY kill zone range")]
        public int KillZoneFlatten { get; set; }

        // ---------- 05. AM session range ----------
        [NinjaScriptProperty]
        [Display(Name = "AM session range", Description = "Auto = on for MNQ / NQ and other markets, off for MGC / GC. Chart only: drawn with notes, not traded.", Order = 1, GroupName = "05. AM session range")]
        public IctOrSwitch AmRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 2, GroupName = "05. AM session range")]
        public IctOrDirection AmDirection { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", Order = 3, GroupName = "05. AM session range")]
        public int AmRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 4, GroupName = "05. AM session range")]
        public int AmRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders from", Order = 5, GroupName = "05. AM session range")]
        public int AmOrdersFrom { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders until", Order = 6, GroupName = "05. AM session range")]
        public int AmOrdersUntil { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "05. AM session range")]
        public int AmFlatten { get; set; }

        // ---------- 06. PM session range ----------
        [NinjaScriptProperty]
        [Display(Name = "PM session range", Description = "Auto = off. On: traded. Off. Chart only: drawn with notes, not traded.", Order = 1, GroupName = "06. PM session range")]
        public IctOrSwitch PmRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 2, GroupName = "06. PM session range")]
        public IctOrDirection PmDirection { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range start (HHMM)", Order = 3, GroupName = "06. PM session range")]
        public int PmRangeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Range end", Order = 4, GroupName = "06. PM session range")]
        public int PmRangeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders from", Order = 5, GroupName = "06. PM session range")]
        public int PmOrdersFrom { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Orders until", Order = 6, GroupName = "06. PM session range")]
        public int PmOrdersUntil { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Flatten time", Order = 7, GroupName = "06. PM session range")]
        public int PmFlatten { get; set; }

        // ---------- 07. All ranges ----------
        [NinjaScriptProperty]
        [Range(5, 600)]
        [Display(Name = "Liquidity before the range (minutes)", Description = "Its high / low is the liquidity a raid during the range must take.", Order = 1, GroupName = "07. All ranges")]
        public int LiquidityLookbackMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "News times (HHMM, comma separated)", Description = "No orders working around these times.", Order = 2, GroupName = "07. All ranges")]
        public string NewsTimes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 60)]
        [Display(Name = "News blackout (minutes each side)", Order = 3, GroupName = "07. All ranges")]
        public int NewsBlackoutMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No-trade dates (yyyy-MM-dd, comma separated)", Description = "FOMC, CPI, NFP days and so on.", Order = 4, GroupName = "07. All ranges")]
        public string NoTradeDates { get; set; }

        // ---------- 08. Setup ----------
        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Min range size (points, 0 = auto)", Description = "Auto: MNQ 15 (Asia / Midnight / London 6), MGC 2 (Asia / Midnight / London 1).", Order = 1, GroupName = "08. Setup")]
        public double MinRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max range size (points, 0 = auto)", Description = "Auto: MNQ 250 (Asia / Midnight / London 150), MGC 40 (Asia / Midnight / London 30).", Order = 2, GroupName = "08. Setup")]
        public double MaxRangePoints { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 3, GroupName = "08. Setup")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(3, 300)]
        [Display(Name = "Swing for the MSS: max bars before the raid", Order = 4, GroupName = "08. Setup")]
        public int SwingLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 300)]
        [Display(Name = "Max bars from the raid to the MSS", Order = 5, GroupName = "08. Setup")]
        public int MaxBarsToMss { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 10)]
        [Display(Name = "Displacement: body x average body", Order = 6, GroupName = "08. Setup")]
        public double DisplacementFactor { get; set; }

        [NinjaScriptProperty]
        [Range(5, 200)]
        [Display(Name = "Displacement: average of bars", Order = 7, GroupName = "08. Setup")]
        public int DisplacementAvgBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 8, GroupName = "08. Setup")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Bars after the MSS to find the FVG", Order = 9, GroupName = "08. Setup")]
        public int FvgAfterMssBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry at", Order = 10, GroupName = "08. Setup")]
        public IctOrEntry EntryAt { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Bias filter", Description = "Midnight open: sell only above it (premium), buy only below it (discount).", Order = 11, GroupName = "08. Setup")]
        public IctOrBias Bias { get; set; }

        // ---------- 09. Exits ----------
        [NinjaScriptProperty]
        [Range(0, 10000)]
        [Display(Name = "Stop buffer beyond the raid (points, 0 = auto)", Description = "Auto: MNQ 1, MGC 0.3.", Order = 1, GroupName = "09. Exits")]
        public double StopBufferPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, 10000)]
        [Display(Name = "Min stop (points, 0 = auto)", Description = "Auto: MNQ 8, MGC 1.5.", Order = 2, GroupName = "09. Exits")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target", Order = 3, GroupName = "09. Exits")]
        public IctOrTarget TargetMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Min reward : risk (SD target)", Order = 4, GroupName = "09. Exits")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 10)]
        [Display(Name = "Furthest SD projection", Order = 5, GroupName = "09. Exits")]
        public double MaxSd { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Fixed reward : risk", Order = 6, GroupName = "09. Exits")]
        public double FixedRR { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Stop to breakeven at R (0 = off)", Order = 7, GroupName = "09. Exits")]
        public double BreakevenAtR { get; set; }

        // ---------- 10. Risk (prop firm) ----------
        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Risk per trade ($, 0 = fixed contracts)", Order = 1, GroupName = "10. Risk")]
        public double RiskPerTrade { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Fixed contracts", Order = 2, GroupName = "10. Risk")]
        public int FixedContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Order = 3, GroupName = "10. Risk")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Daily loss limit ($, 0 = off)", Order = 4, GroupName = "10. Risk")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Daily profit target ($, 0 = off)", Order = 5, GroupName = "10. Risk")]
        public double DailyProfitTarget { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per day (all ranges)", Order = 6, GroupName = "10. Risk")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a win", Order = 7, GroupName = "10. Risk")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Commission per contract, round trip ($)", Description = "Used for sizing only.", Order = 8, GroupName = "10. Risk")]
        public double CommissionPerContract { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Slippage allowance (ticks)", Description = "Used for sizing only.", Order = 9, GroupName = "10. Risk")]
        public int SlippageTicks { get; set; }

        // ---------- 11-14. Display and chart drawings ----------
        [Display(Name = "Print events to Output window", Order = 1, GroupName = "11. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings (all)", Description = "Off: nothing is drawn.", Order = 2, GroupName = "11. Display")]
        public bool ShowDrawings { get; set; }

        [Range(1, 10)]
        [Display(Name = "Line width (pixels)", Description = "All lines the strategy draws.", Order = 3, GroupName = "11. Display")]
        public int LineWidth { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 4, GroupName = "11. Display")]
        public int LabelTextSize { get; set; }

        [Range(0, 100)]
        [Display(Name = "Label box opacity (%)", Order = 5, GroupName = "11. Display")]
        public int BoxOpacity { get; set; }

        [XmlIgnore]
        [Display(Name = "Label text colour", Description = "Transparent = the chart's text colour.", Order = 6, GroupName = "11. Display")]
        public Brush LabelTextColor { get; set; }

        [Browsable(false)]
        public string LabelTextColorSerializable
        {
            get { return Serialize.BrushToString(LabelTextColor); }
            set { LabelTextColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show status note", Order = 7, GroupName = "11. Display")]
        public bool ShowStatus { get; set; }

        [Display(Name = "Status note position", Order = 8, GroupName = "11. Display")]
        public TextPosition StatusPosition { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 9, GroupName = "11. Display")]
        public int StatusTextSize { get; set; }

        [XmlIgnore]
        [Display(Name = "Status note text colour", Description = "Transparent = the chart's text colour.", Order = 10, GroupName = "11. Display")]
        public Brush StatusTextColor { get; set; }

        [Browsable(false)]
        public string StatusTextColorSerializable
        {
            get { return Serialize.BrushToString(StatusTextColor); }
            set { StatusTextColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show range box", Description = "High to low, over the range candles only, no border.", Order = 1, GroupName = "12. Chart: ranges")]
        public bool ShowRangeBox { get; set; }

        [XmlIgnore]
        [Display(Name = "Range box colour", Order = 2, GroupName = "12. Chart: ranges")]
        public Brush RangeBoxColor { get; set; }

        [Browsable(false)]
        public string RangeBoxColorSerializable
        {
            get { return Serialize.BrushToString(RangeBoxColor); }
            set { RangeBoxColor = Serialize.StringToBrush(value); }
        }

        [Range(0, 100)]
        [Display(Name = "Range box opacity (%)", Order = 3, GroupName = "12. Chart: ranges")]
        public int RangeBoxOpacity { get; set; }

        [Display(Name = "Show range start / end lines", Order = 4, GroupName = "12. Chart: ranges")]
        public bool ShowRangeVerticals { get; set; }

        [XmlIgnore]
        [Display(Name = "Range start / end line colour", Order = 5, GroupName = "12. Chart: ranges")]
        public Brush RangeVerticalColor { get; set; }

        [Browsable(false)]
        public string RangeVerticalColorSerializable
        {
            get { return Serialize.BrushToString(RangeVerticalColor); }
            set { RangeVerticalColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Range start / end line style", Order = 6, GroupName = "12. Chart: ranges")]
        public DashStyleHelper RangeVerticalStyle { get; set; }

        [Display(Name = "Show range high / low prices", Order = 7, GroupName = "12. Chart: ranges")]
        public bool ShowRangeLabels { get; set; }

        [XmlIgnore]
        [Display(Name = "Range high / low price colour", Order = 8, GroupName = "12. Chart: ranges")]
        public Brush RangeLabelColor { get; set; }

        [Browsable(false)]
        public string RangeLabelColorSerializable
        {
            get { return Serialize.BrushToString(RangeLabelColor); }
            set { RangeLabelColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show liquidity before the range", Description = "High / low of the hour before the range.", Order = 9, GroupName = "12. Chart: ranges")]
        public bool ShowLiquidity { get; set; }

        [XmlIgnore]
        [Display(Name = "Liquidity line colour", Order = 10, GroupName = "12. Chart: ranges")]
        public Brush LiquidityColor { get; set; }

        [Browsable(false)]
        public string LiquidityColorSerializable
        {
            get { return Serialize.BrushToString(LiquidityColor); }
            set { LiquidityColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Liquidity line style", Order = 11, GroupName = "12. Chart: ranges")]
        public DashStyleHelper LiquidityStyle { get; set; }

        [Display(Name = "Show midnight open", Order = 12, GroupName = "12. Chart: ranges")]
        public bool ShowMidnightOpen { get; set; }

        [XmlIgnore]
        [Display(Name = "Midnight open colour", Order = 13, GroupName = "12. Chart: ranges")]
        public Brush MidnightOpenColor { get; set; }

        [Browsable(false)]
        public string MidnightOpenColorSerializable
        {
            get { return Serialize.BrushToString(MidnightOpenColor); }
            set { MidnightOpenColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Midnight open line style", Order = 14, GroupName = "12. Chart: ranges")]
        public DashStyleHelper MidnightOpenStyle { get; set; }

        [Display(Name = "Show range CE / quadrants / open (extended)", Order = 15, GroupName = "12. Chart: ranges")]
        public bool ShowRangeLevels { get; set; }

        [XmlIgnore]
        [Display(Name = "CE colour", Order = 16, GroupName = "12. Chart: ranges")]
        public Brush CeColor { get; set; }

        [Browsable(false)]
        public string CeColorSerializable
        {
            get { return Serialize.BrushToString(CeColor); }
            set { CeColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Quadrant colour", Order = 17, GroupName = "12. Chart: ranges")]
        public Brush QuadrantColor { get; set; }

        [Browsable(false)]
        public string QuadrantColorSerializable
        {
            get { return Serialize.BrushToString(QuadrantColor); }
            set { QuadrantColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Range open colour", Order = 18, GroupName = "12. Chart: ranges")]
        public Brush OpenColor { get; set; }

        [Browsable(false)]
        public string OpenColorSerializable
        {
            get { return Serialize.BrushToString(OpenColor); }
            set { OpenColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show SD projections (extended)", Order = 19, GroupName = "12. Chart: ranges")]
        public bool ShowProjections { get; set; }

        [XmlIgnore]
        [Display(Name = "SD projection colour", Order = 20, GroupName = "12. Chart: ranges")]
        public Brush ProjectionColor { get; set; }

        [Browsable(false)]
        public string ProjectionColorSerializable
        {
            get { return Serialize.BrushToString(ProjectionColor); }
            set { ProjectionColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "SD projection line style", Order = 21, GroupName = "12. Chart: ranges")]
        public DashStyleHelper ProjectionStyle { get; set; }

        [Display(Name = "Show 1st presented FVG", Order = 22, GroupName = "12. Chart: ranges")]
        public bool ShowFirstPfvg { get; set; }

        [XmlIgnore]
        [Display(Name = "1st presented FVG colour", Order = 23, GroupName = "12. Chart: ranges")]
        public Brush FirstPfvgColor { get; set; }

        [Browsable(false)]
        public string FirstPfvgColorSerializable
        {
            get { return Serialize.BrushToString(FirstPfvgColor); }
            set { FirstPfvgColor = Serialize.StringToBrush(value); }
        }

        [Range(0, 100)]
        [Display(Name = "1st presented FVG opacity (%)", Order = 24, GroupName = "12. Chart: ranges")]
        public int FirstPfvgOpacity { get; set; }

        [Display(Name = "Show raid markers", Order = 1, GroupName = "13. Chart: setups and trades")]
        public bool ShowRaid { get; set; }

        [XmlIgnore]
        [Display(Name = "Sell raid colour", Order = 2, GroupName = "13. Chart: setups and trades")]
        public Brush SellColor { get; set; }

        [Browsable(false)]
        public string SellColorSerializable
        {
            get { return Serialize.BrushToString(SellColor); }
            set { SellColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Buy raid colour", Order = 3, GroupName = "13. Chart: setups and trades")]
        public Brush BuyColor { get; set; }

        [Browsable(false)]
        public string BuyColorSerializable
        {
            get { return Serialize.BrushToString(BuyColor); }
            set { BuyColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show MSS", Order = 4, GroupName = "13. Chart: setups and trades")]
        public bool ShowMss { get; set; }

        [XmlIgnore]
        [Display(Name = "MSS colour", Order = 5, GroupName = "13. Chart: setups and trades")]
        public Brush MssColor { get; set; }

        [Browsable(false)]
        public string MssColorSerializable
        {
            get { return Serialize.BrushToString(MssColor); }
            set { MssColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show entry FVG", Order = 6, GroupName = "13. Chart: setups and trades")]
        public bool ShowFvg { get; set; }

        [XmlIgnore]
        [Display(Name = "Entry FVG colour", Order = 7, GroupName = "13. Chart: setups and trades")]
        public Brush FvgColor { get; set; }

        [Browsable(false)]
        public string FvgColorSerializable
        {
            get { return Serialize.BrushToString(FvgColor); }
            set { FvgColor = Serialize.StringToBrush(value); }
        }

        [Range(0, 100)]
        [Display(Name = "Entry FVG opacity (%)", Order = 8, GroupName = "13. Chart: setups and trades")]
        public int FvgOpacity { get; set; }

        [Display(Name = "Show entry / stop / target lines", Order = 9, GroupName = "13. Chart: setups and trades")]
        public bool ShowOrderLines { get; set; }

        [XmlIgnore]
        [Display(Name = "Entry line colour", Order = 10, GroupName = "13. Chart: setups and trades")]
        public Brush EntryColor { get; set; }

        [Browsable(false)]
        public string EntryColorSerializable
        {
            get { return Serialize.BrushToString(EntryColor); }
            set { EntryColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Stop line colour", Order = 11, GroupName = "13. Chart: setups and trades")]
        public Brush StopColor { get; set; }

        [Browsable(false)]
        public string StopColorSerializable
        {
            get { return Serialize.BrushToString(StopColor); }
            set { StopColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Target line colour", Order = 12, GroupName = "13. Chart: setups and trades")]
        public Brush TargetColor { get; set; }

        [Browsable(false)]
        public string TargetColorSerializable
        {
            get { return Serialize.BrushToString(TargetColor); }
            set { TargetColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Show prices on entry / stop / target lines", Order = 13, GroupName = "13. Chart: setups and trades")]
        public bool ShowOrderPrices { get; set; }

        [Display(Name = "Show order window / flatten lines", Order = 14, GroupName = "13. Chart: setups and trades")]
        public bool ShowWindowLines { get; set; }

        [XmlIgnore]
        [Display(Name = "Order window colour", Order = 15, GroupName = "13. Chart: setups and trades")]
        public Brush WindowColor { get; set; }

        [Browsable(false)]
        public string WindowColorSerializable
        {
            get { return Serialize.BrushToString(WindowColor); }
            set { WindowColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Flatten time colour", Order = 16, GroupName = "13. Chart: setups and trades")]
        public Brush FlattenColor { get; set; }

        [Browsable(false)]
        public string FlattenColorSerializable
        {
            get { return Serialize.BrushToString(FlattenColor); }
            set { FlattenColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Notes with emoji", Description = "Off: no notes at all.", Order = 1, GroupName = "14. Chart: notes")]
        public bool ShowNotes { get; set; }

        [Display(Name = "Notes until the end of the day", Description = "Off: only until the range's flatten time.", Order = 2, GroupName = "14. Chart: notes")]
        public bool NotesUntilEndOfDay { get; set; }

        [Display(Name = "Note position", Description = "At the price level: the box sits on the price taken / reached. At the candle: above its high or below its low.", Order = 3, GroupName = "14. Chart: notes")]
        public IctOrNoteDisplay NoteDisplay { get; set; }

        [Range(0, 50)]
        [Display(Name = "Note level line (candles each side, 0 = none)", Description = "Dotted line at the note's price, in the note's colour.", Order = 4, GroupName = "14. Chart: notes")]
        public int NoteLineBars { get; set; }

        [Display(Name = "Note style", Description = "Emoji only: just the emoji. Compact: emoji + range + what (AM high, AM -1.0, AM +415). Detailed: with prices.", Order = 5, GroupName = "14. Chart: notes")]
        public IctOrNoteStyle NoteStyle { get; set; }

        [Display(Name = "Note: range high / low swept", Order = 6, GroupName = "14. Chart: notes")]
        public bool NoteSweeps { get; set; }

        [XmlIgnore]
        [Display(Name = "High swept note colour", Order = 7, GroupName = "14. Chart: notes")]
        public Brush NoteHighColor { get; set; }

        [Browsable(false)]
        public string NoteHighColorSerializable
        {
            get { return Serialize.BrushToString(NoteHighColor); }
            set { NoteHighColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Low swept note colour", Order = 8, GroupName = "14. Chart: notes")]
        public Brush NoteLowColor { get; set; }

        [Browsable(false)]
        public string NoteLowColorSerializable
        {
            get { return Serialize.BrushToString(NoteLowColor); }
            set { NoteLowColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Note: SD projection reached", Order = 9, GroupName = "14. Chart: notes")]
        public bool NoteSd { get; set; }

        [XmlIgnore]
        [Display(Name = "SD reached note colour", Order = 10, GroupName = "14. Chart: notes")]
        public Brush NoteSdColor { get; set; }

        [Browsable(false)]
        public string NoteSdColorSerializable
        {
            get { return Serialize.BrushToString(NoteSdColor); }
            set { NoteSdColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Note: trade result", Order = 11, GroupName = "14. Chart: notes")]
        public bool NoteTrades { get; set; }

        [XmlIgnore]
        [Display(Name = "Winning trade note colour", Order = 12, GroupName = "14. Chart: notes")]
        public Brush NoteWinColor { get; set; }

        [Browsable(false)]
        public string NoteWinColorSerializable
        {
            get { return Serialize.BrushToString(NoteWinColor); }
            set { NoteWinColor = Serialize.StringToBrush(value); }
        }

        [XmlIgnore]
        [Display(Name = "Losing trade note colour", Order = 13, GroupName = "14. Chart: notes")]
        public Brush NoteLossColor { get; set; }

        [Browsable(false)]
        public string NoteLossColorSerializable
        {
            get { return Serialize.BrushToString(NoteLossColor); }
            set { NoteLossColor = Serialize.StringToBrush(value); }
        }

        [Range(0, 100)]
        [Display(Name = "Note box opacity (%)", Order = 14, GroupName = "14. Chart: notes")]
        public int NoteBoxOpacity { get; set; }

        [Range(6, 30)]
        [Display(Name = "Note text size", Order = 15, GroupName = "14. Chart: notes")]
        public int NoteTextSize { get; set; }

        [XmlIgnore]
        [Display(Name = "Note text colour", Description = "Transparent = the chart's text colour.", Order = 16, GroupName = "14. Chart: notes")]
        public Brush NoteTextColor { get; set; }

        [Browsable(false)]
        public string NoteTextColorSerializable
        {
            get { return Serialize.BrushToString(NoteTextColor); }
            set { NoteTextColor = Serialize.StringToBrush(value); }
        }

        [Display(Name = "Note font", Description = "A font with emoji, e.g. Segoe UI Emoji.", Order = 17, GroupName = "14. Chart: notes")]
        public string NoteFont { get; set; }

        #endregion
    }
}
