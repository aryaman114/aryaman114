// =====================================================================================
//  IctAsiaSweepMss  -  NinjaTrader 8 strategy (NinjaScript / C#)
//
//  ICT entry model:
//    1. Mark sessions (New York time):  Asia 20:00-00:00, London 02:00-05:00,
//       New York 07:00-10:00, London Close 10:00-12:00 (i.e. through 11:59).
//    2. Mark liquidity:
//         ERL  (external range liquidity) = session highs / lows (rays until swept)
//         IRL  (internal range liquidity) = unfilled fair value gaps + Asia equilibrium
//         STL  (short-term liquidity)     = short-term swing highs / lows (fractals)
//    3. After Asia closes, use the Asia high/low as the range.
//    4. Wait for ONE side of the Asia range to be swept (buy-side or sell-side).
//    5. Wait for a market structure shift (MSS) confirmed by a candle BODY CLOSE
//       through the last short-term swing that formed before the sweep extreme.
//    6. Find the fast FVG (displacement gap) of that move plus its order block.
//    7. Enter with a limit order on the retracement into the FVG / OB, or at the
//       OTE (optimal trade entry, 62-79% retracement of the MSS leg).
//    8. Stop beyond the sweep extreme, target = next external liquidity / opposite
//       Asia side / fixed R multiple.
//
//  Every chart object (sessions, ERL, IRL, STL, sweep, MSS, FVG, OB, OTE, entry, SL,
//  TP) can be shown/hidden and restyled from the strategy properties, and can be
//  unlocked so you can move / edit / delete it by hand on the chart.
//
//  Install: copy this file into  Documents\NinjaTrader 8\bin\Custom\Strategies\
//  then open the NinjaScript Editor and press F5 to compile.
//
//  This is an educational tool, not financial advice. Test it in Playback / Sim and
//  the Strategy Analyzer before using real money.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    /// <summary>Where the limit entry order is placed after the MSS.</summary>
    public enum IctEntryMode
    {
        Auto,                       // DEFAULT: take whichever setup has formed (FVG + OB, else OTE) - nearest level first
        FvgProximal,                // first edge of the FVG that price touches on the retracement
        FvgConsequentEncroachment,  // 50% of the FVG
        OrderBlockOpen,             // open of the order block candle
        Ote,                        // OTE level (default 70.5%) of the MSS leg
        FirstTouchFvgOrOte          // whichever of FVG proximal / OTE is reached first
    }

    /// <summary>How the profit target is chosen.</summary>
    public enum IctTargetMode
    {
        RiskReward,             // fixed R multiple
        OppositeAsiaSide,       // the other side of the active sweep range (Asia, or the post-London range)
        NextExternalLiquidity   // nearest unswept session high/low in the trade direction
    }

    /// <summary>Bars used for sessions, liquidity, sweep, MSS, FVG/OB/OTE and order handling.</summary>
    public enum IctEntryTimeframe
    {
        ChartTimeframe,   // whatever the chart is
        FiveMinute,       // 5-minute bars (chart can be 1-min, 3-min, ...)
        FifteenMinute     // 15-minute bars
    }

    /// <summary>Which FVGs are drawn on the chart (the setup logic always uses every FVG).</summary>
    public enum IctFvgDisplay
    {
        SwingZones,  // DEFAULT: latest swing high + swing low, each with ONE FVG and ONE OB (+ the setup FVG/OB)
        SetupOnly,   // only the FVG (+ OB) that a trade setup is built on
        Major,       // setup FVGs + large displacement FVGs
        None         // no FVG boxes
    }

    /// <summary>What to do when London closes inside the Asia range.</summary>
    public enum IctLondonRule
    {
        Off,                    // plain model: trade the first Asia sweep in any enabled killzone
        LondonRangeInsideAsia,  // London high/low stayed inside Asia -> wait for a sweep AFTER London ends
        LondonCloseInsideAsia   // London's last close is back inside Asia -> wait for a sweep AFTER London ends
    }

    /// <summary>Which range must be swept after London when the London rule triggers.</summary>
    public enum IctSweepRange
    {
        OvernightRange,  // high/low from Asia open to London end (Asia + London combined)
        AsiaRange,       // Asia high/low
        LondonRange      // London high/low
    }

    public class IctAsiaSweepMss : Strategy
    {
        #region Internal types

        private enum SetupState
        {
            WaitingForAsia,   // Asia session not finished yet
            WaitingForSweep,  // Asia range known, waiting for one side to be taken
            IrlArmed,         // Asia IRL model: waiting for London to tap Asia's last FVG
            Swept,            // one side swept, waiting for MSS
            WaitingForFvg,    // MSS printed, waiting for the displacement FVG
            PendingEntry,     // limit order working
            InTrade,          // position open
            Done              // nothing more today
        }

        private class SessionTracker
        {
            public string Name;
            public int StartMin;
            public int EndMin;
            public Brush Brush;
            public bool Active;
            public double High;
            public double Low;
            public int HighBar;
            public int LowBar;
            public int StartBar;
            public string Key;
        }

        private class LiquidityLevel
        {
            public double Price;
            public bool IsHigh;
            public bool IsExternal;   // true = ERL (session high/low), false = STL (swing)
            public int StartBar;
            public bool Swept;
            public string Tag;
            public string Label;
        }

        // swing zones: one FVG + one OB for the latest swing high and the latest swing low
        private int zoneHighSwingBar = -1, zoneLowSwingBar = -1;
        private int zoneHighOb = -1, zoneLowOb = -1;
        private Fvg zoneHighFvg, zoneLowFvg;

        private class SwingPoint
        {
            public int Bar;
            public double Price;
            public bool IsHigh;
        }

        private class Fvg
        {
            public int FirstBar;   // candle 1 of the 3-candle pattern
            public int Bar;        // candle 3 (the bar the gap is confirmed on)
            public double Top;
            public double Bottom;
            public bool IsBull;
            public bool Mitigated;
            public bool Touched;     // price has traded back into the gap at least once
            public bool Extending;   // box is still being extended to the right
            public bool IsMajor;     // displacement FVG (or a setup FVG): the only ones drawn
            public bool IsSetup;     // FVG a trade setup was built on (never removed)
            public int ObBar = -1;   // order block that launched the displacement
            public DateTime EndSess; // session-time at which the zone stops extending (end of day)
            public string Tag;
        }

        #endregion

        #region Private fields

        private const string LongSignal  = "ICT Long";
        private const string ShortSignal = "ICT Short";
        private const string PartialSuffix = " Partial";   // partial-profit leg, e.g. "ICT Long Partial"

        private TimeZoneInfo platformZone;
        private TimeZoneInfo sessionZone;

        private List<SessionTracker> sessions;
        private SessionTracker asia, london, newYork, londonClose;

        private readonly List<LiquidityLevel> levels = new List<LiquidityLevel>();
        private readonly List<SwingPoint> swings     = new List<SwingPoint>();
        private readonly List<Fvg> fvgs              = new List<Fvg>();

        private SetupState state = SetupState.WaitingForAsia;
        private bool   asiaReady;
        private double asiaHigh, asiaLow;
        private int    asiaEndBar;
        private int    asiaStartBar;
        private double rangeHigh, rangeLow;   // the range whose sweep starts a setup
        private bool   postLondonArmed;       // London closed inside Asia -> waiting for a post-London sweep
        private bool   irlSetup;              // current setup comes from the Asia IRL model
        private Fvg    irlFirstFvg;           // first FVG printed in Asia (left untapped)
        private Fvg    irlFvg;                // Asia's last internal range liquidity (entry FVG)
        private int    tradesToday;

        private int    dir;               // -1 = short setup (buy-side swept), +1 = long setup (sell-side swept)
        private double extreme;           // sweep extreme (highest high / lowest low since the sweep)
        private int    extremeBar;
        private int    lastUsedMssSwingBar = -1;

        private int    mssBar;
        private double mssLevel;
        private int    mssSwingBar;
        private Fvg    setupFvg;
        private int    obBar = -1;

        private double entryPrice, stopPrice, targetPrice;
        private int    pendingBar;

        private int    objectId;          // unique id for drawing tags
        private int    setupId;
        private DateTime curSessTime;     // session-time of the bar being processed
        private string stopSource = "";
        private string entryKind  = "";   // which setup the order was placed on: FVG, OB, OTE, Asia IRL
        private double riskPts;            // initial risk (entry -> stop) in points
        private double partialPrice;       // TP1 price of the partial leg
        private int    partialQty;         // contracts on the partial leg (0 = no partial)
        private int    runnerQty;          // contracts on the runner leg
        private bool   beDone;             // stop already moved to breakeven   // shown on the SL label: OB low/high, session low/high ...

        // All strategy logic runs on series L: 0 = chart bars, 1 = added 5/15-minute series.
        private int L;
        private int CB                   { get { return CurrentBars[L]; } }
        private ISeries<double> Hs       { get { return Highs[L]; } }
        private ISeries<double> Ls       { get { return Lows[L]; } }
        private ISeries<double> Os       { get { return Opens[L]; } }
        private ISeries<double> Cs       { get { return Closes[L]; } }
        private TimeSeries Ts            { get { return Times[L]; } }

        /// <summary>Time of a logic-series bar, so drawings land correctly on any chart timeframe.</summary>
        private DateTime Tm(int barsAgo)
        {
            return Ts[Math.Max(0, Math.Min(barsAgo, CB))];
        }

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT Asia-range sweep -> MSS (body close) -> FVG/OB or OTE retracement entry, with full session/liquidity chart markup.";
                Name        = "IctAsiaSweepMss";

                Calculate                       = Calculate.OnBarClose;
                EntriesPerDirection             = 1;
                EntryHandling                   = EntryHandling.UniqueEntries;   // runner + partial leg
                IsExitOnSessionCloseStrategy    = true;
                ExitOnSessionCloseSeconds       = 30;
                IsFillLimitOnTouch              = false;
                MaximumBarsLookBack             = MaximumBarsLookBack.Infinite;
                OrderFillResolution             = OrderFillResolution.Standard;
                Slippage                        = 0;
                StartBehavior                   = StartBehavior.WaitUntilFlat;
                TimeInForce                     = TimeInForce.Gtc;
                TraceOrders                     = false;
                RealtimeErrorHandling           = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling              = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade             = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // 0. Timeframe
                EntryTimeframe    = IctEntryTimeframe.FiveMinute;

                // 1. Sessions (HHmm, session time zone, end time exclusive)
                SessionTimeZoneId = "Eastern Standard Time";
                AsiaStart         = 2000;
                AsiaEnd           = 0;
                LondonStart       = 200;
                LondonEnd         = 500;
                NewYorkStart      = 700;
                NewYorkEnd        = 1000;
                LondonCloseStart  = 1000;
                LondonCloseEnd    = 1200;

                // 2. Trade windows
                TradeLondon       = true;
                TradeNewYork      = true;
                TradeLondonClose  = false;
                UseTimeExit       = true;
                TimeExit          = 1200;
                MaxTradesPerDay   = 2;

                // 3. Setup
                SwingStrength       = 2;
                SweepMinTicks       = 1;
                AllowDirectionFlip  = true;
                MssLookbackBars     = 40;
                RequireOrderBlock   = true;
                ObLookbackBars      = 10;
                RequireFvg          = true;
                MinFvgTicks         = 2;
                FvgWaitBars         = 3;
                MinAsiaRangeTicks   = 0;
                MaxAsiaRangeTicks   = 0;

                // 3b. London inside Asia rule
                LondonRule                = IctLondonRule.LondonRangeInsideAsia;
                SweepRangeAfterLondon     = IctSweepRange.OvernightRange;
                SkipDayIfLondonNotInside  = false;

                // 3c. Asia IRL model
                EnableAsiaIrlModel                 = true;
                AsiaIrlEntryAtCE                   = false;
                AsiaIrlStopBeyondFirstFvg          = false;
                AsiaIrlCancelIfTappedBeforeLondon  = true;

                // 4. Entry
                EntryMode             = IctEntryMode.Auto;
                OteLevel              = 0.705;
                MaxBarsPending        = 20;
                CancelOutsideKillzone = true;

                // 5. Risk / targets
                OrderQuantity     = 2;
                StopBufferTicks   = 0;
                MaxRiskPoints     = 15;
                TargetMode        = IctTargetMode.NextExternalLiquidity;
                RewardRisk        = 2.0;
                MinRewardRisk     = 1.5;
                FallbackToRR      = true;

                // 5b. Trade management
                UseBreakeven          = true;
                BreakevenAtR          = 1.0;
                BreakevenOffsetTicks  = 0;
                UsePartialProfit      = true;
                PartialPercent        = 50;
                PartialAtR            = 1.0;

                // 6. Display - toggles
                ShowDrawings      = true;
                AllowManualEdit   = true;
                ShowLabels        = true;
                ShowSessions      = true;
                ShowErl           = true;
                ShowIrlFvgs       = true;
                FvgDisplay        = IctFvgDisplay.SwingZones;
                ZoneSearchBars    = 10;
                ShowMajorOb       = true;
                MajorBodyAtr      = 2.0;
                MajorGapAtr       = 0.3;
                ExtendZonesUntil  = 1700;
                StopZoneWhenFilled = false;
                ShowAsiaEq        = true;
                ShowStl           = true;
                ShowSetup         = true;
                ShowOte           = true;
                ShowLondonRule    = true;
                MaxActiveErl      = 8;
                MaxActiveStl      = 1;
                MaxActiveFvgs     = 10;
                LabelFontSize     = 10;
                PrintLog          = true;

                // 7. Display - styles
                AsiaBrush         = Brushes.MediumPurple;
                LondonBrush       = Brushes.DodgerBlue;
                NewYorkBrush      = Brushes.Orange;
                LondonCloseBrush  = Brushes.Gray;
                SessionOpacity    = 8;
                ErlHighBrush      = Brushes.Red;
                ErlLowBrush       = Brushes.LimeGreen;
                ErlWidth          = 2;
                ErlDash           = DashStyleHelper.Solid;
                StlBrush          = Brushes.Goldenrod;
                StlWidth          = 1;
                StlDash           = DashStyleHelper.Dot;
                SweptDash         = DashStyleHelper.Dash;
                EqBrush           = Brushes.MediumPurple;
                BullFvgBrush      = Brushes.SeaGreen;
                BearFvgBrush      = Brushes.IndianRed;
                FvgOpacity        = 20;
                ObBrush           = Brushes.SteelBlue;
                ObOpacity         = 25;
                OteBrush          = Brushes.Gold;
                OteOpacity        = 15;
                MssBrush          = Brushes.White;
                SweepBrush        = Brushes.Magenta;
                EntryBrush        = Brushes.DeepSkyBlue;
                StopBrush         = Brushes.Red;
                TargetBrush       = Brushes.LimeGreen;
                TextBrush         = Brushes.Silver;
                LondonRuleBrush   = Brushes.Cyan;
                AsiaIrlBrush      = Brushes.HotPink;
            }
            else if (State == State.Configure)
            {
                if (EntryTimeframe != IctEntryTimeframe.ChartTimeframe)
                    AddDataSeries(BarsPeriodType.Minute, EntryMinutes());
            }
            else if (State == State.DataLoaded)
            {
                L = 0;
                if (EntryTimeframe != IctEntryTimeframe.ChartTimeframe)
                {
                    bool chartIsSame = BarsPeriods[0].BarsPeriodType == BarsPeriodType.Minute
                                    && BarsPeriods[0].Value == EntryMinutes();
                    L = chartIsSame ? 0 : 1;
                }

                asia        = MakeSession("Asia",         AsiaStart,        AsiaEnd,        AsiaBrush);
                london      = MakeSession("London",       LondonStart,      LondonEnd,      LondonBrush);
                newYork     = MakeSession("New York",     NewYorkStart,     NewYorkEnd,     NewYorkBrush);
                londonClose = MakeSession("London Close", LondonCloseStart, LondonCloseEnd, LondonCloseBrush);
                sessions    = new List<SessionTracker> { asia, london, newYork, londonClose };

                try   { platformZone = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo; }
                catch { platformZone = TimeZoneInfo.Local; }
                if (platformZone == null)
                    platformZone = TimeZoneInfo.Local;
                try
                {
                    sessionZone = TimeZoneInfo.FindSystemTimeZoneById(SessionTimeZoneId);
                }
                catch (Exception)
                {
                    sessionZone = null;
                    Print(Name + ": time zone '" + SessionTimeZoneId + "' not found - using platform time instead.");
                }
            }
        }

        #region Main loop

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != L || CurrentBars[0] < 0)
                return;
            if (CB < Math.Max(BarsRequiredToTrade, SwingStrength * 2 + 3))
                return;

            // Bar time stamps are the bar CLOSE time; step back 1 second so a bar that
            // closes at exactly 00:00 belongs to the session that ended at 00:00.
            DateTime sessTime = ToSessionTime(Ts[0].AddSeconds(-1));
            curSessTime = sessTime;
            int nowMin = sessTime.Hour * 60 + sessTime.Minute;

            UpdateSessions(sessTime, nowMin);
            DetectSwing();
            DetectFvg();
            UpdateLiquidity();
            UpdateFvgs();
            RunSetup(nowMin);
            ManageTrade();
            UpdateTradeLines();
            HandleTimeExit(nowMin);
        }

        #endregion

        #region Sessions

        private SessionTracker MakeSession(string name, int startHHmm, int endHHmm, Brush brush)
        {
            return new SessionTracker
            {
                Name     = name,
                StartMin = ToMinutes(startHHmm),
                EndMin   = ToMinutes(endHHmm),
                Brush    = brush
            };
        }

        private void UpdateSessions(DateTime sessTime, int nowMin)
        {
            foreach (SessionTracker s in sessions)
            {
                bool inside = InWindow(nowMin, s.StartMin, s.EndMin);

                if (inside && !s.Active)
                {
                    s.Active   = true;
                    s.High     = Hs[0];
                    s.Low      = Ls[0];
                    s.HighBar  = CB;
                    s.LowBar   = CB;
                    s.StartBar = CB;
                    s.Key      = s.Name.Replace(" ", "") + "_" + sessTime.ToString("yyyyMMddHHmm");
                    if (s == asia)
                        OnAsiaStart();
                }
                else if (inside)
                {
                    if (Hs[0] > s.High) { s.High = Hs[0]; s.HighBar = CB; }
                    if (Ls[0]  < s.Low)  { s.Low  = Ls[0];  s.LowBar  = CB; }
                }
                else if (s.Active)
                {
                    s.Active = false;
                    OnSessionEnd(s);
                }

                if (s.Active && ShowDrawings && ShowSessions)
                {
                    int startAgo = CB - s.StartBar;
                    Unlock(Draw.Rectangle(this, "SESS_" + s.Key, false, Tm(startAgo), s.High, Tm(0), s.Low,
                        s.Brush, s.Brush, SessionOpacity));
                    if (ShowLabels)
                        DrawLabel("SESSL_" + s.Key, s.Name, startAgo, s.High, LabelFontSize + 4, s.Brush);
                }
            }
        }

        private void OnAsiaStart()
        {
            tradesToday         = 0;
            asiaReady           = false;
            asiaStartBar        = CB;
            postLondonArmed     = false;
            irlSetup            = false;
            lastUsedMssSwingBar = -1;
            if (state != SetupState.InTrade)
                state = SetupState.WaitingForAsia;
        }

        private void OnSessionEnd(SessionTracker s)
        {
            // Session high and low become external range liquidity (ERL).
            AddLevel(s.High, true,  true, s.HighBar, s.Name + " H");
            AddLevel(s.Low,  false, true, s.LowBar,  s.Name + " L");

            if (s == london)
                ApplyLondonRule(s);
            if (s != asia)
                return;

            asiaHigh   = s.High;
            asiaLow    = s.Low;
            rangeHigh  = s.High;
            rangeLow   = s.Low;
            asiaReady  = true;
            asiaEndBar = CB - 1;

            double rangeTicks = (asiaHigh - asiaLow) / TickSize;
            bool rangeOk = (MinAsiaRangeTicks <= 0 || rangeTicks >= MinAsiaRangeTicks)
                        && (MaxAsiaRangeTicks <= 0 || rangeTicks <= MaxAsiaRangeTicks);

            if (state == SetupState.WaitingForAsia)
                state = rangeOk ? SetupState.WaitingForSweep : SetupState.Done;

            if (!rangeOk)
                Note("Asia range " + rangeTicks.ToString("0") + " ticks outside filter - no trade today.");
            else if (EnableAsiaIrlModel && state == SetupState.WaitingForSweep)
                ArmAsiaIrl(s);

            // Asia equilibrium (50%) = internal range liquidity reference.
            if (ShowDrawings && ShowAsiaEq)
            {
                double eq = (asiaHigh + asiaLow) / 2.0;
                Unlock(Draw.Line(this, "ASIAEQ_" + s.Key, false, Tm(CB - s.StartBar), eq, Tm(0), eq,
                    EqBrush, DashStyleHelper.DashDot, 1));
                if (ShowLabels)
                    DrawLabel("ASIAEQL_" + s.Key, "Asia EQ (IRL)", CB - s.StartBar, eq, LabelFontSize, EqBrush);
            }
        }

        /// <summary>
        /// London closed inside the Asia range: no valid London setup, so re-arm and wait for a
        /// fresh liquidity sweep after London ends, then MSS -> FVG/OB/OTE entry as usual.
        /// </summary>
        private void ApplyLondonRule(SessionTracker s)
        {
            if (LondonRule == IctLondonRule.Off || !asiaReady)
                return;

            double londonLastClose = Cs[1];   // current bar is the first bar after London
            bool rangeInside = s.High <= asiaHigh && s.Low >= asiaLow;
            bool closeInside = londonLastClose <= asiaHigh && londonLastClose >= asiaLow;
            bool met = LondonRule == IctLondonRule.LondonRangeInsideAsia ? rangeInside : closeInside;

            if (!met)
            {
                Note("London did not close inside Asia (" + LondonRule + ").");
                if (SkipDayIfLondonNotInside && state != SetupState.InTrade)
                {
                    if (state == SetupState.PendingEntry || state == SetupState.WaitingForFvg)
                        AbandonSetup("London not inside Asia - day skipped");
                    state = SetupState.Done;
                }
                return;
            }

            if (state == SetupState.InTrade || state == SetupState.Done)
                return;   // keep a running London trade, respect the daily limit / Asia filter

            switch (SweepRangeAfterLondon)
            {
                case IctSweepRange.AsiaRange:
                    rangeHigh = asiaHigh;
                    rangeLow  = asiaLow;
                    break;
                case IctSweepRange.LondonRange:
                    rangeHigh = s.High;
                    rangeLow  = s.Low;
                    break;
                default:
                    rangeHigh = double.MinValue;
                    rangeLow  = double.MaxValue;
                    for (int i = asiaStartBar; i < CB; i++)
                    {
                        rangeHigh = Math.Max(rangeHigh, Hs.GetValueAt(i));
                        rangeLow  = Math.Min(rangeLow,  Ls.GetValueAt(i));
                    }
                    break;
            }

            if (state == SetupState.PendingEntry || state == SetupState.WaitingForFvg)
                AbandonSetup("London closed inside Asia - re-arming");
            state           = SetupState.WaitingForSweep;
            postLondonArmed = true;

            Note(string.Format("London closed inside Asia - waiting for a sweep of {0} after London: H {1}  L {2}",
                SweepRangeAfterLondon, Fmt(rangeHigh), Fmt(rangeLow)));

            if (ShowDrawings && ShowLondonRule)
            {
                int startBar = SweepRangeAfterLondon == IctSweepRange.LondonRange ? s.StartBar : asiaStartBar;
                string tag = "LRULE_" + s.Key;
                Unlock(Draw.Rectangle(this, tag, false, Tm(CB - startBar), rangeHigh, Tm(1), rangeLow,
                    LondonRuleBrush, LondonRuleBrush, 5));
                DrawRay(tag + "_H",  Tm(1), Tm(0), rangeHigh, LondonRuleBrush, DashStyleHelper.Dash, 2);
                DrawRay(tag + "_Lo", Tm(1), Tm(0), rangeLow,  LondonRuleBrush, DashStyleHelper.Dash, 2);
                if (ShowLabels)
                {
                    DrawLabel(tag + "_T", "London inside Asia -> wait for sweep", 1, rangeHigh, LabelFontSize, LondonRuleBrush, true, 22);
                    DrawLabel(tag + "_TH", "Post-London sweep H", 0, rangeHigh, LabelFontSize - 1, LondonRuleBrush);
                    DrawLabel(tag + "_TL", "Post-London sweep L", 0, rangeLow, LabelFontSize - 1, LondonRuleBrush, false);
                }
            }
        }

        /// <summary>
        /// Asia IRL model: Asia displaced away from its FIRST FVG without ever tapping it.
        /// Then wait for London to retrace into Asia's LAST internal range liquidity (the most
        /// recent untapped FVG of that move) and enter there, targeting external liquidity.
        /// </summary>
        private void ArmAsiaIrl(SessionTracker s)
        {
            Fvg first = null, last = null;
            foreach (Fvg f in fvgs)
            {
                if (f.FirstBar < s.StartBar || f.Bar >= CB)
                    continue;   // only FVGs printed inside this Asia session
                if (first == null)
                    first = f;
                else if (f.IsBull == first.IsBull && !f.Touched)
                    last = f;
            }

            if (first == null)
            {
                Note("Asia IRL model: no FVG in Asia.");
                return;
            }
            if (first.Touched)
            {
                Note("Asia IRL model: first Asia FVG was tapped during Asia - model off today.");
                return;
            }

            irlFirstFvg = first;
            irlFvg      = last ?? first;
            dir         = first.IsBull ? 1 : -1;
            irlSetup    = true;
            state       = SetupState.IrlArmed;
            setupId++;

            Note(string.Format("Asia IRL model armed ({0}): first Asia FVG untapped, waiting for London to tap {1} - {2}",
                dir > 0 ? "long" : "short", Fmt(irlFvg.Bottom), Fmt(irlFvg.Top)));

            if (ShowDrawings && ShowSetup)
            {
                string p = "SETUP_" + setupId + "_";
                Unlock(Draw.Rectangle(this, p + "FIRSTFVG", false, Tm(CB - first.FirstBar), first.Top, Tm(0), first.Bottom,
                    AsiaIrlBrush, Brushes.Transparent, 0));
                Unlock(Draw.Rectangle(this, p + "IRLFVG", false, Tm(CB - irlFvg.FirstBar), irlFvg.Top, Tm(0), irlFvg.Bottom,
                    AsiaIrlBrush, AsiaIrlBrush, Math.Min(100, FvgOpacity + 20)));
                if (ShowLabels)
                {
                    DrawLabel(p + "FIRSTFVGL", "1st Asia FVG (untapped)", CB - first.FirstBar,
                        dir > 0 ? first.Bottom : first.Top, LabelFontSize - 1, AsiaIrlBrush, dir < 0);
                    DrawLabel(p + "IRLFVGL", "Asia last IRL -> London entry", 0,
                        dir > 0 ? irlFvg.Bottom : irlFvg.Top, LabelFontSize, AsiaIrlBrush, dir < 0);
                }
            }
        }

        private double IrlEntryLevel()
        {
            if (AsiaIrlEntryAtCE)
                return (irlFvg.Top + irlFvg.Bottom) / 2.0;
            return dir > 0 ? irlFvg.Top : irlFvg.Bottom;   // proximal edge
        }

        private void BuildIrlOrder()
        {
            if (tradesToday >= MaxTradesPerDay) { AbandonSetup("trade limit reached"); return; }

            // stop at the order block of the entry FVG (or of the first Asia FVG):
            // longs -> OB low, shorts -> OB high
            Fvg stopFvg = AsiaIrlStopBeyondFirstFvg ? irlFirstFvg : irlFvg;
            int irlObBar = FindOrderBlockBefore(stopFvg.FirstBar);
            double patternExtreme;
            if (irlObBar >= 0)
            {
                patternExtreme = dir > 0 ? Ls.GetValueAt(irlObBar) : Hs.GetValueAt(irlObBar);
                stopSource     = dir > 0 ? "OB low" : "OB high";
            }
            else
            {
                // no opposite candle found: use the FVG's 3-candle extreme
                patternExtreme = dir > 0 ? double.MaxValue : double.MinValue;
                for (int i = stopFvg.FirstBar; i <= stopFvg.Bar; i++)
                    patternExtreme = dir > 0 ? Math.Min(patternExtreme, Ls.GetValueAt(i))
                                             : Math.Max(patternExtreme, Hs.GetValueAt(i));
                stopSource = dir > 0 ? "FVG low" : "FVG high";
            }

            double entry = Instrument.MasterInstrument.RoundToTickSize(IrlEntryLevel());
            double stop  = Instrument.MasterInstrument.RoundToTickSize(
                dir > 0 ? patternExtreme - StopBufferTicks * TickSize : patternExtreme + StopBufferTicks * TickSize);
            double risk  = dir > 0 ? entry - stop : stop - entry;

            bool entryAwayFromPrice = dir > 0 ? entry < Cs[0] : entry > Cs[0];
            if (!entryAwayFromPrice) { AbandonSetup("price already inside Asia IRL at London open"); return; }
            if (!RiskAllowed(risk)) return;

            if (irlObBar >= 0 && ShowDrawings && ShowSetup)
            {
                string p = "SETUP_" + setupId + "_";
                Unlock(Draw.Rectangle(this, p + "IRLOB", false, Tm(CB - irlObBar), Hs.GetValueAt(irlObBar), Tm(0),
                    Ls.GetValueAt(irlObBar), ObBrush, ObBrush, ObOpacity));
                if (ShowLabels)
                    DrawLabel(p + "IRLOBL", dir > 0 ? "Bullish OB" : "Bearish OB", CB - irlObBar,
                        dir > 0 ? Ls.GetValueAt(irlObBar) : Hs.GetValueAt(irlObBar), LabelFontSize, ObBrush, dir < 0);
            }

            double target = ChooseTarget(entry, risk);
            if (double.IsNaN(target)) { AbandonSetup("no target meeting minimum R"); return; }

            entryKind   = "Asia IRL";
            extreme     = patternExtreme;     // a break of this before the fill invalidates the idea
            extremeBar  = stopFvg.FirstBar;
            mssBar      = irlFvg.FirstBar;    // trade lines start at the IRL FVG
            entryPrice  = entry;
            stopPrice   = stop;
            targetPrice = Instrument.MasterInstrument.RoundToTickSize(target);
            pendingBar  = CB;
            state       = SetupState.PendingEntry;

            Note(string.Format("Asia IRL {0} limit {1}  SL {2} ({5}, {6:0.##} pts)  TP {3}  ({4:0.0}R) - live during London",
                dir < 0 ? "SELL" : "BUY", Fmt(entryPrice), Fmt(stopPrice), Fmt(targetPrice),
                Math.Abs(targetPrice - entryPrice) / risk, stopSource, risk));
            SubmitEntry();
        }

        private int SessionMinuteOfBarClose()
        {
            DateTime t = ToSessionTime(Ts[0]);
            return t.Hour * 60 + t.Minute;
        }

        #endregion

        #region Liquidity (ERL / STL)

        private void AddLevel(double price, bool isHigh, bool isExternal, int startBar, string label)
        {
            var lvl = new LiquidityLevel
            {
                Price      = price,
                IsHigh     = isHigh,
                IsExternal = isExternal,
                StartBar   = startBar,
                Tag        = (isExternal ? "ERL_" : "STL_") + (++objectId),
                Label      = label
            };
            levels.Add(lvl);

            if (ShowDrawings && (isExternal ? ShowErl : ShowStl))
            {
                int startAgo = Math.Max(1, CB - startBar);
                DrawRay(lvl.Tag, Tm(startAgo), Tm(0), price, LevelBrush(lvl),
                    isExternal ? ErlDash : StlDash, isExternal ? ErlWidth : StlWidth);
                if (ShowLabels)
                    DrawLabel(lvl.Tag + "_L", isExternal ? label + " - ERL" : label, startAgo, price,
                        isExternal ? LabelFontSize : LabelFontSize - 2, LevelBrush(lvl), isHigh);
            }

            // keep the chart readable
            if (isExternal)
            {
                List<LiquidityLevel> active = levels.Where(l => l.IsExternal && !l.Swept).ToList();
                for (int i = 0; i < active.Count - MaxActiveErl; i++)
                    RetireLevel(active[i], false);      // stop extending the oldest ERL
            }
            else
            {
                // swing highs/lows: only the latest N per side stay on the chart
                List<LiquidityLevel> side = levels.Where(l => !l.IsExternal && l.IsHigh == isHigh && l.Tag != null).ToList();
                for (int i = 0; i < side.Count - MaxActiveStl; i++)
                    RemoveLevelDrawing(side[i]);
            }

            if (levels.Count > 300)
                levels.RemoveAll(l => l.Swept);
        }

        private void UpdateLiquidity()
        {
            foreach (LiquidityLevel lvl in levels)
            {
                if (lvl.Swept || lvl.StartBar >= CB)
                    continue;
                bool taken = lvl.IsHigh ? Hs[0] > lvl.Price : Ls[0] < lvl.Price;
                if (taken)
                    RetireLevel(lvl, true);
            }
        }

        private void RemoveLevelDrawing(LiquidityLevel lvl)
        {
            lvl.Swept = true;
            RemoveDrawObject(lvl.Tag);
            RemoveDrawObject(lvl.Tag + "_L");
            RemoveDrawObject(lvl.Tag + "_X");
            RemoveDrawObject(lvl.Tag + "_S");
            lvl.Tag = null;   // no longer on the chart
        }

        /// <summary>Converts the ray into a finite line ending on this bar.</summary>
        private void RetireLevel(LiquidityLevel lvl, bool swept)
        {
            lvl.Swept = true;   // no longer active either way
            if (!ShowDrawings || !(lvl.IsExternal ? ShowErl : ShowStl))
                return;

            RemoveDrawObject(lvl.Tag);
            int startAgo = Math.Max(1, CB - lvl.StartBar);
            Unlock(Draw.Line(this, lvl.Tag + "_X", false, Tm(startAgo), lvl.Price, Tm(0), lvl.Price, LevelBrush(lvl),
                swept ? SweptDash : (lvl.IsExternal ? ErlDash : StlDash), lvl.IsExternal ? ErlWidth : StlWidth));
            if (swept && ShowLabels)
                DrawLabel(lvl.Tag + "_S", lvl.IsExternal ? "$ " + lvl.Label + " swept" : "x",
                    0, lvl.Price, LabelFontSize - 1, LevelBrush(lvl), lvl.IsHigh);
        }

        private Brush LevelBrush(LiquidityLevel lvl)
        {
            if (!lvl.IsExternal)
                return StlBrush;
            return lvl.IsHigh ? ErlHighBrush : ErlLowBrush;
        }

        private void DetectSwing()
        {
            int n = SwingStrength;
            double h = Hs[n], l = Ls[n];
            bool isHigh = true, isLow = true;

            for (int i = 1; i <= n; i++)
            {
                if (!(h > Hs[n + i]) || !(h >= Hs[n - i])) isHigh = false;
                if (!(l < Ls[n + i])  || !(l <= Ls[n - i]))  isLow  = false;
            }

            int bar = CB - n;
            if (isHigh)
            {
                swings.Add(new SwingPoint { Bar = bar, Price = h, IsHigh = true });
                AddLevel(h, true, false, bar, "STH");
                StartSwingZone(true, bar);
            }
            if (isLow)
            {
                swings.Add(new SwingPoint { Bar = bar, Price = l, IsHigh = false });
                AddLevel(l, false, false, bar, "STL");
                StartSwingZone(false, bar);
            }
            if (swings.Count > 500)
                swings.RemoveRange(0, 100);
        }

        #endregion

        #region Fair value gaps (IRL)

        private void DetectFvg()
        {
            double minGap = MinFvgTicks * TickSize;

            if (Ls[0] - Hs[2] >= minGap && Ls[0] > Hs[2])
                AddFvg(true, Ls[0], Hs[2]);
            else if (Ls[2] - Hs[0] >= minGap && Ls[2] > Hs[0])
                AddFvg(false, Ls[2], Hs[0]);

            if (fvgs.Count > 400)
                fvgs.RemoveRange(0, 100);
        }

        private void AddFvg(bool isBull, double top, double bottom)
        {
            var f = new Fvg
            {
                FirstBar  = CB - 2,
                Bar       = CB,
                Top       = top,
                Bottom    = bottom,
                IsBull    = isBull,
                Tag       = "FVG_" + (++objectId)
            };
            fvgs.Add(f);

            // Major FVG = created by a displacement candle: big body and a meaningful gap vs ATR(14)
            double atr  = AverageTrueRange(CB - 2, 14);
            double body = Math.Abs(Cs[1] - Os[1]);
            if (FvgDisplay == IctFvgDisplay.Major && atr > 0
                && body >= MajorBodyAtr * atr && (top - bottom) >= MajorGapAtr * atr)
                MakeMajor(f, FindOrderBlockFor(f));

            if (FvgDisplay == IctFvgDisplay.SwingZones)
            {
                TryAttachSwingZone(true);
                TryAttachSwingZone(false);
            }
        }

        /// <summary>A new swing high/low: its zone = the swing's order block + the first FVG of the move away.</summary>
        private void StartSwingZone(bool isHigh, int swingBar)
        {
            if (FvgDisplay != IctFvgDisplay.SwingZones)
                return;

            // OB at the swing: last up-close candle at/before a swing high, last down-close candle at/before a swing low
            int ob = -1;
            for (int i = swingBar; i >= Math.Max(0, swingBar - ObLookbackBars); i--)
            {
                double o = Os.GetValueAt(i), c = Cs.GetValueAt(i);
                if (isHigh ? c > o : c < o) { ob = i; break; }
            }

            if (isHigh) { zoneHighSwingBar = swingBar; zoneHighOb = ob; }
            else        { zoneLowSwingBar  = swingBar; zoneLowOb  = ob; }
            TryAttachSwingZone(isHigh);   // the FVG may already have formed while the swing was being confirmed
        }

        /// <summary>Attach the first FVG after the swing; it replaces the previous zone on that side.</summary>
        private void TryAttachSwingZone(bool isHigh)
        {
            int swingBar = isHigh ? zoneHighSwingBar : zoneLowSwingBar;
            if (swingBar < 0)
                return;

            Fvg found = null;
            foreach (Fvg f in fvgs)
            {
                if (f.FirstBar < swingBar || f.FirstBar > swingBar + ZoneSearchBars)
                    continue;
                if (f.IsBull == isHigh)
                    continue;   // swing high -> bearish FVG, swing low -> bullish FVG
                found = f;      // fvgs are in time order: first match = first FVG of the move
                break;
            }

            if (found == null)
            {
                if (CB - swingBar > ZoneSearchBars + SwingStrength)
                {
                    // no displacement from this swing: keep the previous zone
                    if (isHigh) zoneHighSwingBar = -1; else zoneLowSwingBar = -1;
                }
                return;
            }

            Fvg old = isHigh ? zoneHighFvg : zoneLowFvg;
            if (old != null && old != found && !old.IsSetup)
                RemoveZone(old);

            int ob = isHigh ? zoneHighOb : zoneLowOb;
            if (isHigh) { zoneHighFvg = found; zoneHighSwingBar = -1; }
            else        { zoneLowFvg  = found; zoneLowSwingBar  = -1; }
            MakeMajor(found, ob >= 0 ? ob : FindOrderBlockFor(found));
        }

        private void RemoveZone(Fvg f)
        {
            f.IsMajor   = false;
            f.Extending = false;
            RemoveDrawObject(f.Tag);
            RemoveDrawObject(f.Tag + "_OB");
            RemoveDrawObject(f.Tag + "_OBL");
        }

        /// <summary>Flag an FVG (and its order block) as a major zone that extends to the end of the day.</summary>
        private void MakeMajor(Fvg f, int ob)
        {
            if (!f.IsMajor)
            {
                f.IsMajor = true;
                f.EndSess = NextSessionTime(curSessTime, ExtendZonesUntil);
            }
            if (ob >= 0)
                f.ObBar = ob;
            if (curSessTime >= f.EndSess)
                return;
            f.Extending = true;
            DrawFvg(f);

            List<Fvg> extending = fvgs.Where(x => x.Extending).ToList();
            for (int i = 0; i < extending.Count - MaxActiveFvgs; i++)
                extending[i].Extending = false;   // keep the chart readable
        }

        /// <summary>Last opposite-coloured candle at/before the first candle of the FVG.</summary>
        private int FindOrderBlockFor(Fvg f)
        {
            int stop = Math.Max(0, f.FirstBar - ObLookbackBars);
            for (int i = f.FirstBar; i >= stop; i--)
            {
                double o = Os.GetValueAt(i), c = Cs.GetValueAt(i);
                if (f.IsBull && c < o)  return i;
                if (!f.IsBull && c > o) return i;
            }
            return -1;
        }

        private double AverageTrueRange(int endBar, int period)
        {
            if (endBar < period + 1)
                return 0;
            double sum = 0;
            for (int i = endBar - period + 1; i <= endBar; i++)
            {
                double h = Hs.GetValueAt(i), l = Ls.GetValueAt(i), pc = Cs.GetValueAt(i - 1);
                sum += Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
            }
            return sum / period;
        }

        /// <summary>Next occurrence of HHmm (session time zone) after t.</summary>
        private static DateTime NextSessionTime(DateTime t, int hhmm)
        {
            DateTime end = t.Date.AddMinutes(ToMinutes(hhmm));
            if (end <= t)
                end = end.AddDays(1);
            return end;
        }

        private void UpdateFvgs()
        {
            foreach (Fvg f in fvgs)
            {
                if (f.Bar >= CB)
                    continue;

                if (!f.Mitigated)
                {
                    if (!f.Touched && (f.IsBull ? Ls[0] <= f.Top : Hs[0] >= f.Bottom))
                        f.Touched = true;

                    bool filled = f.IsBull ? Ls[0] <= f.Bottom : Hs[0] >= f.Top;
                    if (filled)
                    {
                        f.Mitigated = true;
                        if (f.Extending && StopZoneWhenFilled)
                        {
                            DrawFvg(f);            // final width
                            f.Extending = false;
                        }
                    }
                }

                if (!f.Extending)
                    continue;
                if (curSessTime >= f.EndSess)
                    f.Extending = false;           // end of day: leave the zone where it is
                else
                    DrawFvg(f);
            }
        }

        /// <summary>Major FVG box and its order block, from where they formed to the current bar.</summary>
        private void DrawFvg(Fvg f)
        {
            if (!ShowDrawings || !f.IsMajor || FvgDisplay == IctFvgDisplay.None)
                return;
            if (ShowIrlFvgs)
            {
                Brush b = f.IsBull ? BullFvgBrush : BearFvgBrush;
                Unlock(Draw.Rectangle(this, f.Tag, false, Tm(CB - f.FirstBar), f.Top, Tm(0), f.Bottom, b, b, FvgOpacity));
            }
            if (ShowMajorOb && f.ObBar >= 0)
            {
                double obHigh = Hs.GetValueAt(f.ObBar), obLow = Ls.GetValueAt(f.ObBar);
                Unlock(Draw.Rectangle(this, f.Tag + "_OB", false, Tm(CB - f.ObBar), obHigh, Tm(0), obLow,
                    ObBrush, ObBrush, ObOpacity));
                if (ShowLabels)
                    DrawLabel(f.Tag + "_OBL", "OB", CB - f.ObBar, f.IsBull ? obLow : obHigh,
                        LabelFontSize - 2, ObBrush, !f.IsBull, 8);
            }
        }

        #endregion

        #region Setup state machine

        private void RunSetup(int nowMin)
        {
            if (!asiaReady || state == SetupState.WaitingForAsia || state == SetupState.Done || state == SetupState.InTrade)
                return;

            int dayEndMin = UseTimeExit ? ToMinutes(TimeExit) : asia.StartMin;
            if (!InWindow(nowMin, asia.EndMin, dayEndMin))
            {
                if (state == SetupState.PendingEntry || state == SetupState.WaitingForFvg)
                    AbandonSetup("trading day over");
                state = SetupState.Done;
                return;
            }

            // ---- 0. Asia IRL model: wait for London to tap Asia's last FVG ----------------
            if (state == SetupState.IrlArmed)
            {
                bool thisBarPreLondon = InWindow(nowMin, asia.EndMin, london.StartMin);
                bool nextBarInLondon  = InWindow(SessionMinuteOfBarClose(), london.StartMin, london.EndMin);
                double lvl  = IrlEntryLevel();
                bool tapped = dir > 0 ? Ls[0] <= lvl : Hs[0] >= lvl;

                if (thisBarPreLondon && tapped && AsiaIrlCancelIfTappedBeforeLondon)
                    AbandonSetup("Asia IRL tapped before London");
                else if (nextBarInLondon)
                    BuildIrlOrder();      // order is live from the first London bar
                else if (!thisBarPreLondon)
                    AbandonSetup("London over - Asia IRL not reached");
                return;
            }

            bool inKillzone = InEnabledKillzone(nowMin);
            double tick     = TickSize;
            bool takeHigh   = Hs[0] >= rangeHigh + SweepMinTicks * tick;
            bool takeLow    = Ls[0]  <= rangeLow  - SweepMinTicks * tick;

            // ---- 1. one-sided sweep of the Asia range -------------------------------------
            if (state == SetupState.WaitingForSweep)
            {
                if (takeHigh && takeLow)
                {
                    Note("Both sides of Asia taken on one bar - skipping the day.");
                    state = SetupState.Done;
                    return;
                }
                if (takeHigh)      BeginSweep(-1);
                else if (takeLow)  BeginSweep(+1);
                else               return;
            }
            else if (AllowDirectionFlip && ((dir < 0 && takeLow) || (dir > 0 && takeHigh)))
            {
                if (state == SetupState.PendingEntry || state == SetupState.WaitingForFvg)
                    AbandonSetup("opposite side of Asia swept");
                BeginSweep(-dir);
            }

            // ---- 2. track the sweep extreme ----------------------------------------------
            bool newExtreme = dir < 0 ? Hs[0] > extreme : Ls[0] < extreme;
            if (newExtreme)
            {
                extreme    = dir < 0 ? Hs[0] : Ls[0];
                extremeBar = CB;
                if (state == SetupState.PendingEntry || state == SetupState.WaitingForFvg)
                    AbandonSetup("new sweep extreme - setup invalid");
            }

            // ---- 3. MSS with body close --------------------------------------------------
            if (state == SetupState.Swept)
            {
                SwingPoint refSwing = FindMssReference();
                if (refSwing != null && refSwing.Bar != lastUsedMssSwingBar)
                {
                    bool bodyClose = dir < 0 ? Cs[0] < refSwing.Price : Cs[0] > refSwing.Price;
                    if (bodyClose)
                    {
                        lastUsedMssSwingBar = refSwing.Bar;
                        if (inKillzone && tradesToday < MaxTradesPerDay)
                            OnMss(refSwing);
                        else
                            Note("MSS outside an enabled killzone (or trade limit reached) - ignored.");
                    }
                }
                return;
            }

            // ---- 4. waiting for the displacement FVG -------------------------------------
            if (state == SetupState.WaitingForFvg)
            {
                if (CancelOutsideKillzone && !inKillzone) { AbandonSetup("left killzone"); return; }
                setupFvg = FindSetupFvg();
                if (setupFvg != null)
                    BuildOrder();
                else if (CB - mssBar >= FvgWaitBars)
                    AbandonSetup("no FVG after MSS");
                return;
            }

            // ---- 5. limit order working --------------------------------------------------
            if (state == SetupState.PendingEntry)
            {
                bool targetFirst = dir < 0 ? Ls[0] <= targetPrice : Hs[0] >= targetPrice;
                if (targetFirst)                                   { AbandonSetup("target reached before fill"); return; }
                if (irlSetup)
                {
                    // Asia IRL entry is only valid while London is open
                    if (!InWindow(SessionMinuteOfBarClose(), london.StartMin, london.EndMin))
                    { AbandonSetup("London ended - Asia IRL not tapped"); return; }
                }
                else
                {
                    if (CB - pendingBar >= MaxBarsPending) { AbandonSetup("entry expired"); return; }
                    if (CancelOutsideKillzone && !inKillzone)      { AbandonSetup("left killzone"); return; }
                    if (EntryMode == IctEntryMode.Auto)
                        ReviewAutoEntry();
                }

                SubmitEntry();  // managed limit orders must be re-submitted every bar to stay alive
            }
        }

        private void BeginSweep(int direction)
        {
            dir        = direction;
            extreme    = dir < 0 ? Hs[0] : Ls[0];
            extremeBar = CB;
            state      = SetupState.Swept;
            setupFvg   = null;
            obBar      = -1;

            string rangeName = postLondonArmed ? "Post-London range" : "Asia";
            string what = rangeName + (dir < 0 ? " high swept (BSL)" : " low swept (SSL)");
            Note(what);

            if (ShowDrawings && ShowSetup)
            {
                string tag = "SWEEP_" + (++objectId);
                if (dir < 0)
                    Unlock(Draw.ArrowDown(this, tag, false, Tm(0), Hs[0] + 2 * TickSize, SweepBrush));
                else
                    Unlock(Draw.ArrowUp(this, tag, false, Tm(0), Ls[0] - 2 * TickSize, SweepBrush));
                if (ShowLabels)
                    DrawLabel(tag + "_L", dir < 0 ? "BSL sweep" : "SSL sweep", 0,
                        dir < 0 ? Hs[0] : Ls[0], LabelFontSize, SweepBrush, dir < 0, 25);
            }
        }

        /// <summary>Last short-term swing (opposite side) that formed before the sweep extreme.</summary>
        private SwingPoint FindMssReference()
        {
            bool wantHigh = dir > 0;
            for (int i = swings.Count - 1; i >= 0; i--)
            {
                SwingPoint s = swings[i];
                if (s.IsHigh != wantHigh || s.Bar >= extremeBar)
                    continue;
                if (extremeBar - s.Bar > MssLookbackBars)
                    return null;
                bool validSide = dir < 0 ? s.Price < extreme : s.Price > extreme;
                return validSide ? s : null;
            }
            return null;
        }

        private void OnMss(SwingPoint refSwing)
        {
            setupId++;
            mssBar      = CB;
            mssLevel    = refSwing.Price;
            mssSwingBar = refSwing.Bar;
            setupFvg    = null;

            Note("MSS " + (dir < 0 ? "bearish" : "bullish") + " body close through " + Fmt(mssLevel));

            if (ShowDrawings && ShowSetup)
            {
                string tag = "MSS_" + setupId;
                Unlock(Draw.Line(this, tag, false, Tm(CB - mssSwingBar), mssLevel, Tm(0), mssLevel,
                    MssBrush, DashStyleHelper.Solid, 2));
                if (ShowLabels)
                    DrawLabel(tag + "_L", "MSS", (CB - mssSwingBar) / 2, mssLevel, LabelFontSize, MssBrush, dir > 0);
            }

            bool oteAllowed = EntryMode == IctEntryMode.Auto || EntryMode == IctEntryMode.Ote
                           || EntryMode == IctEntryMode.FirstTouchFvgOrOte;

            obBar = FindOrderBlock();
            if (obBar < 0 && RequireOrderBlock && !oteAllowed)
            {
                AbandonSetup("no order block found");
                return;
            }

            setupFvg = FindSetupFvg();
            if (setupFvg != null || !RequireFvg || oteAllowed)
                BuildOrder();     // Auto: OTE now; switches to FVG if one forms and is reached first
            else
                state = SetupState.WaitingForFvg;
        }

        /// <summary>Last opposite-coloured candle at/before the sweep extreme.</summary>
        private int FindOrderBlock()
        {
            int stop = Math.Max(0, extremeBar - ObLookbackBars);
            for (int i = extremeBar; i >= stop; i--)
            {
                double o = Os.GetValueAt(i), c = Cs.GetValueAt(i);
                if (dir < 0 && c > o) return i;   // last up-close candle before the drop
                if (dir > 0 && c < o) return i;   // last down-close candle before the rally
            }
            return -1;
        }

        /// <summary>Most recent unfilled FVG in the displacement leg (from the extreme onward).</summary>
        private Fvg FindSetupFvg()
        {
            for (int i = fvgs.Count - 1; i >= 0; i--)
            {
                Fvg f = fvgs[i];
                if (f.Bar < extremeBar)
                    break;
                if (f.FirstBar < extremeBar - 1 || f.Mitigated)
                    continue;
                if (f.IsBull == (dir > 0))
                    return f;
            }
            return null;
        }

        private class EntryPlan
        {
            public string Kind;        // FVG, FVG 50%, OB, OTE
            public double Entry, Stop, Target, Risk;
            public string StopSource;
        }

        /// <summary>OTE level and zone of the MSS leg (sweep extreme -> furthest point of the displacement).</summary>
        private void OteLevels(out double ote, out double ote62, out double ote79)
        {
            double legEnd = extreme;
            for (int i = extremeBar; i <= CB; i++)
                legEnd = dir < 0 ? Math.Min(legEnd, Ls.GetValueAt(i)) : Math.Max(legEnd, Hs.GetValueAt(i));
            double r = Math.Abs(extreme - legEnd);
            ote   = dir < 0 ? legEnd + r * OteLevel : legEnd - r * OteLevel;
            ote62 = dir < 0 ? legEnd + r * 0.62     : legEnd - r * 0.62;
            ote79 = dir < 0 ? legEnd + r * 0.79     : legEnd - r * 0.79;
        }

        private EntryPlan MakePlan(string kind, double entry, double stopBase, string stopSource)
        {
            var p = new EntryPlan { Kind = kind, StopSource = stopSource };
            p.Entry  = Instrument.MasterInstrument.RoundToTickSize(entry);
            p.Stop   = Instrument.MasterInstrument.RoundToTickSize(
                dir < 0 ? stopBase + StopBufferTicks * TickSize : stopBase - StopBufferTicks * TickSize);
            p.Risk   = dir < 0 ? p.Stop - p.Entry : p.Entry - p.Stop;
            p.Target = p.Risk > 0 ? ChooseTarget(p.Entry, p.Risk) : double.NaN;
            return p;
        }

        /// <summary>The setups that have actually formed, in the order the entry mode prefers them.</summary>
        private List<EntryPlan> FormedPlans(double ote)
        {
            bool   hasOb  = obBar >= 0;
            double obStop = hasOb ? (dir < 0 ? Hs.GetValueAt(obBar) : Ls.GetValueAt(obBar)) : extreme;
            string obSrc  = hasOb ? (dir < 0 ? "OB high" : "OB low") : "sweep extreme";
            bool fvgFormed = setupFvg != null && (hasOb || !RequireOrderBlock);   // "FVG with OB"

            EntryPlan fvg = fvgFormed ? MakePlan("FVG", dir < 0 ? setupFvg.Bottom : setupFvg.Top, obStop, obSrc) : null;
            EntryPlan ce  = fvgFormed ? MakePlan("FVG 50%", (setupFvg.Top + setupFvg.Bottom) / 2.0, obStop, obSrc) : null;
            EntryPlan ob  = hasOb ? MakePlan("OB", Os.GetValueAt(obBar), obStop, obSrc) : null;
            EntryPlan ot  = MakePlan("OTE", ote, CurrentSessionExtreme(), dir < 0 ? "session high" : "session low");

            var plans = new List<EntryPlan>();
            switch (EntryMode)
            {
                case IctEntryMode.FvgProximal:               plans.Add(fvg); plans.Add(ot); break;
                case IctEntryMode.FvgConsequentEncroachment: plans.Add(ce);  plans.Add(ot); break;
                case IctEntryMode.OrderBlockOpen:            plans.Add(ob);  plans.Add(fvg); plans.Add(ot); break;
                case IctEntryMode.Ote:                       plans.Add(ot); break;
                default:                                     plans.Add(fvg); plans.Add(ot); break;   // Auto / FirstTouch
            }
            plans.RemoveAll(x => x == null);
            return plans;
        }

        /// <summary>Why a plan cannot be traded, or null when it is valid.</summary>
        private string PlanProblem(EntryPlan p)
        {
            bool away = dir < 0 ? p.Entry > Cs[0] : p.Entry < Cs[0];
            if (!away)          return "price already through entry";
            if (p.Risk <= 0)    return "stop not beyond entry (" + p.StopSource + ")";
            if (MaxRiskPoints > 0 && p.Risk > MaxRiskPoints + 1e-9)
                return string.Format("stop {0:0.##} pts > {1:0.##} max", p.Risk, MaxRiskPoints);
            if (double.IsNaN(p.Target)) return "no target meeting minimum R";
            return null;
        }

        /// <summary>
        /// Auto / FirstTouch: the valid setup whose level price reaches first (nearest to price).
        /// Fixed modes: the first valid setup in preference order (falls back to the next one).
        /// </summary>
        private EntryPlan SelectPlan(List<EntryPlan> plans, out string reason)
        {
            bool nearest = EntryMode == IctEntryMode.Auto || EntryMode == IctEntryMode.FirstTouchFvgOrOte;
            EntryPlan best = null;
            reason = null;
            foreach (EntryPlan p in plans)
            {
                string why = PlanProblem(p);
                if (why != null)
                {
                    if (reason == null) reason = p.Kind + ": " + why;
                    continue;
                }
                if (!nearest)
                    return p;
                if (best == null || (dir < 0 ? p.Entry < best.Entry : p.Entry > best.Entry))
                    best = p;
            }
            if (best == null && reason == null)
                reason = "no setup formed";
            return best;
        }

        private void ApplyPlan(EntryPlan p)
        {
            entryPrice  = p.Entry;
            stopPrice   = p.Stop;
            targetPrice = Instrument.MasterInstrument.RoundToTickSize(p.Target);
            stopSource  = p.StopSource;
            entryKind   = p.Kind;
        }

        private void BuildOrder()
        {
            double ote, ote62, ote79;
            OteLevels(out ote, out ote62, out ote79);

            string why;
            EntryPlan plan = SelectPlan(FormedPlans(ote), out why);
            if (plan == null) { AbandonSetup(why); return; }

            ApplyPlan(plan);
            pendingBar = CB;
            state      = SetupState.PendingEntry;

            Note(string.Format("{0} limit {1} on {5}  SL {2} ({6}, {7:0.##} pts)  TP {3}  ({4:0.0}R)",
                dir < 0 ? "SELL" : "BUY", Fmt(entryPrice), Fmt(stopPrice), Fmt(targetPrice),
                Math.Abs(targetPrice - entryPrice) / plan.Risk, entryKind, stopSource, plan.Risk));

            DrawSetupZones(ote62, ote79);
            SubmitEntry();
        }

        /// <summary>Auto mode, order working on the OTE: if an FVG (with OB) forms and is reached first, move the order there.</summary>
        private void ReviewAutoEntry()
        {
            Fvg f = FindSetupFvg();
            if (f == null || f == setupFvg)
                return;
            setupFvg = f;

            double ote, ote62, ote79;
            OteLevels(out ote, out ote62, out ote79);
            string why;
            EntryPlan plan = SelectPlan(FormedPlans(ote), out why);
            if (plan == null || plan.Kind == entryKind)
                return;

            ApplyPlan(plan);
            Note(string.Format("New {0} setup formed - order moved to {1}  SL {2} ({3})  TP {4}",
                entryKind, Fmt(entryPrice), Fmt(stopPrice), stopSource, Fmt(targetPrice)));
            DrawSetupZones(ote62, ote79);
        }

        /// <summary>Stop distance must be positive and no more than the max (15 points by default).</summary>
        private bool RiskAllowed(double risk)
        {
            if (risk <= 0)
            {
                AbandonSetup("stop is not beyond entry (" + stopSource + ")");
                return false;
            }
            if (MaxRiskPoints > 0 && risk > MaxRiskPoints + 1e-9)
            {
                AbandonSetup(string.Format("stop {0:0.##} pts > {1:0.##} max - trade skipped", risk, MaxRiskPoints));
                return false;
            }
            return true;
        }

        /// <summary>High (shorts) / low (longs) of the session in progress, or since Asia close if between sessions.</summary>
        private double CurrentSessionExtreme()
        {
            foreach (SessionTracker s in sessions)
                if (s.Active && s != asia)
                    return dir < 0 ? s.High : s.Low;

            double v = dir < 0 ? double.MinValue : double.MaxValue;
            for (int i = Math.Max(0, asiaEndBar + 1); i <= CB; i++)
                v = dir < 0 ? Math.Max(v, Hs.GetValueAt(i)) : Math.Min(v, Ls.GetValueAt(i));
            return v;
        }

        /// <summary>Last opposite-coloured candle at/before a bar (the order block of an FVG).</summary>
        private int FindOrderBlockBefore(int fromBar)
        {
            int stop = Math.Max(0, fromBar - ObLookbackBars);
            for (int i = fromBar; i >= stop; i--)
            {
                double o = Os.GetValueAt(i), c = Cs.GetValueAt(i);
                if (dir > 0 && c < o) return i;   // last down-close candle before the rally
                if (dir < 0 && c > o) return i;   // last up-close candle before the drop
            }
            return -1;
        }

        private double ChooseTarget(double entry, double risk)
        {
            double rrTarget = dir < 0 ? entry - risk * RewardRisk : entry + risk * RewardRisk;
            double minDist  = risk * MinRewardRisk;
            double target   = double.NaN;

            if (TargetMode == IctTargetMode.RiskReward)
                return rrTarget;

            if (TargetMode == IctTargetMode.OppositeAsiaSide)
            {
                double t = dir < 0 ? rangeLow : rangeHigh;
                if ((dir < 0 ? entry - t : t - entry) >= minDist)
                    target = t;
            }
            else // NextExternalLiquidity
            {
                foreach (LiquidityLevel l in levels)
                {
                    if (!l.IsExternal || l.Swept || l.IsHigh != (dir > 0))
                        continue;
                    double dist = dir < 0 ? entry - l.Price : l.Price - entry;
                    if (dist < minDist)
                        continue;
                    if (double.IsNaN(target) || (dir < 0 ? l.Price > target : l.Price < target))
                        target = l.Price;   // nearest qualifying pool
                }
            }

            if (double.IsNaN(target) && FallbackToRR)
                target = rrTarget;
            return target;
        }

        private void SubmitEntry()
        {
            string signal  = dir < 0 ? ShortSignal : LongSignal;
            string partial = signal + PartialSuffix;

            // initial risk and the partial-profit leg (TP1)
            riskPts      = Math.Abs(entryPrice - stopPrice);
            beDone       = false;
            partialPrice = Instrument.MasterInstrument.RoundToTickSize(
                dir > 0 ? entryPrice + PartialAtR * riskPts : entryPrice - PartialAtR * riskPts);
            partialQty   = 0;
            bool tp1BeforeTarget = dir > 0 ? partialPrice < targetPrice : partialPrice > targetPrice;
            if (UsePartialProfit && OrderQuantity >= 2 && tp1BeforeTarget)
                partialQty = Math.Max(1, Math.Min(OrderQuantity - 1,
                    (int)Math.Round(OrderQuantity * PartialPercent / 100.0)));
            runnerQty = OrderQuantity - partialQty;

            SetStopLoss(signal, CalculationMode.Price, stopPrice, false);
            SetProfitTarget(signal, CalculationMode.Price, targetPrice);
            if (dir < 0) EnterShortLimit(L, false, runnerQty, entryPrice, signal);
            else         EnterLongLimit(L, false, runnerQty, entryPrice, signal);

            if (partialQty > 0)
            {
                SetStopLoss(partial, CalculationMode.Price, stopPrice, false);
                SetProfitTarget(partial, CalculationMode.Price, partialPrice);
                if (dir < 0) EnterShortLimit(L, false, partialQty, entryPrice, partial);
                else         EnterLongLimit(L, false, partialQty, entryPrice, partial);
            }
        }

        /// <summary>Move the stop of every open leg to breakeven once price has run BreakevenAtR x risk.</summary>
        private void ManageTrade()
        {
            if (!UseBreakeven || beDone || state != SetupState.InTrade || Position.MarketPosition == MarketPosition.Flat)
                return;

            double trigger = dir > 0 ? entryPrice + BreakevenAtR * riskPts : entryPrice - BreakevenAtR * riskPts;
            bool reached   = dir > 0 ? Hs[0] >= trigger : Ls[0] <= trigger;
            if (!reached)
                return;

            double be = Instrument.MasterInstrument.RoundToTickSize(
                dir > 0 ? entryPrice + BreakevenOffsetTicks * TickSize : entryPrice - BreakevenOffsetTicks * TickSize);
            bool validSide = dir > 0 ? be < Cs[0] : be > Cs[0];
            if (!validSide)
                return;   // bar closed back through entry: keep the original stop, try again next bar

            string signal = dir < 0 ? ShortSignal : LongSignal;
            SetStopLoss(signal, CalculationMode.Price, be, false);
            SetStopLoss(signal + PartialSuffix, CalculationMode.Price, be, false);

            stopPrice  = be;
            stopSource = "breakeven";
            beDone     = true;
            Note("Stop moved to breakeven " + Fmt(be) + " (" + BreakevenAtR.ToString("0.##") + "R reached)");

            if (ShowDrawings && ShowSetup && ShowLabels)
                DrawLabel("SETUP_" + setupId + "_BE", "BE @ " + BreakevenAtR.ToString("0.##") + "R", 0,
                    dir > 0 ? Hs[0] : Ls[0], LabelFontSize, EntryBrush, dir > 0, 14);
        }

        private static bool IsEntrySignal(string n)
        {
            return n == LongSignal || n == ShortSignal
                || n == LongSignal + PartialSuffix || n == ShortSignal + PartialSuffix;
        }

        /// <summary>Abandon the current setup; the un-resubmitted limit order cancels itself.</summary>
        private void AbandonSetup(string reason)
        {
            Note("Setup cancelled: " + reason);
            if (ShowDrawings && ShowSetup && ShowLabels)
                DrawLabel("CXL_" + (++objectId), "x " + reason, 0, dir < 0 ? Hs[0] : Ls[0],
                    LabelFontSize - 2, TextBrush, dir < 0, 15);
            // an abandoned Asia IRL idea hands the day over to the sweep model
            state    = irlSetup ? SetupState.WaitingForSweep : SetupState.Swept;
            irlSetup = false;
        }

        #endregion

        #region Orders / positions

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price,
            int quantity, MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null)
                return;
            string n = execution.Order.Name;
            if (IsEntrySignal(n) && state == SetupState.PendingEntry
                && (execution.Order.OrderState == OrderState.Filled || execution.Order.OrderState == OrderState.PartFilled))
            {
                state = SetupState.InTrade;
                Note("Filled " + n + " @ " + Fmt(price));
            }
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity,
            MarketPosition marketPosition)
        {
            if (marketPosition != MarketPosition.Flat || state != SetupState.InTrade)
                return;

            tradesToday++;
            if (asia.Active)
                state = SetupState.WaitingForAsia;
            else if (tradesToday >= MaxTradesPerDay)
                state = SetupState.Done;
            else
                state = irlSetup ? SetupState.WaitingForSweep : SetupState.Swept;
            irlSetup = false;
        }

        private void HandleTimeExit(int nowMin)
        {
            if (!UseTimeExit || Position.MarketPosition == MarketPosition.Flat)
                return;
            if (InWindow(nowMin, asia.EndMin, ToMinutes(TimeExit)))
                return;

            // exit every leg on the logic series (multi-series strategies need the BarsInProgress overload)
            if (Position.MarketPosition == MarketPosition.Long)
            {
                ExitLong(L, runnerQty, "Time exit", LongSignal);
                if (partialQty > 0)
                    ExitLong(L, partialQty, "Time exit", LongSignal + PartialSuffix);
            }
            else
            {
                ExitShort(L, runnerQty, "Time exit", ShortSignal);
                if (partialQty > 0)
                    ExitShort(L, partialQty, "Time exit", ShortSignal + PartialSuffix);
            }
        }

        #endregion

        #region Drawing helpers

        private void DrawSetupZones(double ote62, double ote79)
        {
            if (!ShowDrawings || !ShowSetup)
                return;
            string p = "SETUP_" + setupId + "_";

            if (setupFvg != null)
            {
                // the setup FVG and its OB are always major zones (extend to the end of the day)
                setupFvg.IsSetup = true;
                MakeMajor(setupFvg, obBar >= 0 ? obBar : setupFvg.ObBar);
                Brush b = setupFvg.IsBull ? BullFvgBrush : BearFvgBrush;
                if (ShowLabels)
                    DrawLabel(p + "FVGL", "Entry FVG", CB - setupFvg.FirstBar, setupFvg.Top, LabelFontSize, b);
                if (ShowLabels && obBar >= 0)
                    DrawLabel(p + "OBL", dir < 0 ? "Bearish OB" : "Bullish OB", CB - obBar,
                        dir < 0 ? Hs.GetValueAt(obBar) : Ls.GetValueAt(obBar), LabelFontSize, ObBrush, dir < 0);
            }
            else if (obBar >= 0)
            {
                Unlock(Draw.Rectangle(this, p + "OB", false, Tm(CB - obBar), Hs.GetValueAt(obBar), Tm(0),
                    Ls.GetValueAt(obBar), ObBrush, ObBrush, ObOpacity));
                if (ShowLabels)
                    DrawLabel(p + "OBL", dir < 0 ? "Bearish OB" : "Bullish OB", CB - obBar,
                        dir < 0 ? Hs.GetValueAt(obBar) : Ls.GetValueAt(obBar), LabelFontSize, ObBrush, dir < 0);
            }

            if (ShowOte)
            {
                Unlock(Draw.Rectangle(this, p + "OTE", false, Tm(CB - extremeBar), ote62, Tm(0), ote79,
                    OteBrush, OteBrush, OteOpacity));
                if (ShowLabels)
                    DrawLabel(p + "OTEL", "OTE 62-79%", CB - extremeBar, ote79, LabelFontSize - 1, OteBrush, dir < 0);
            }
        }

        /// <summary>Entry / SL / TP lines, extended every bar while the setup is live.</summary>
        private void UpdateTradeLines()
        {
            if (!ShowDrawings || !ShowSetup)
                return;
            if (state != SetupState.PendingEntry && state != SetupState.InTrade)
                return;

            string p = "SETUP_" + setupId + "_";
            int ago = Math.Max(1, CB - mssBar);
            Unlock(Draw.Line(this, p + "ENTRY", false, Tm(ago), entryPrice, Tm(0), entryPrice, EntryBrush, DashStyleHelper.Solid, 2));
            Unlock(Draw.Line(this, p + "SL", false, Tm(ago), stopPrice, Tm(0), stopPrice, StopBrush, DashStyleHelper.Dash, 2));
            Unlock(Draw.Line(this, p + "TP", false, Tm(ago), targetPrice, Tm(0), targetPrice, TargetBrush, DashStyleHelper.Dash, 2));
            if (partialQty > 0)
                Unlock(Draw.Line(this, p + "TP1", false, Tm(ago), partialPrice, Tm(0), partialPrice, TargetBrush, DashStyleHelper.Dot, 1));
            if (ShowLabels)
            {
                if (partialQty > 0)
                    DrawLabel(p + "TP1L", string.Format("TP1 {0} ({1} ct @ {2:0.##}R)", Fmt(partialPrice), partialQty, PartialAtR),
                        0, partialPrice, LabelFontSize - 1, TargetBrush);
                DrawLabel(p + "ENTRYL", "Entry " + Fmt(entryPrice) + " (" + entryKind + ")", 0, entryPrice, LabelFontSize, EntryBrush);
                DrawLabel(p + "SLL", "SL " + Fmt(stopPrice) + " (" + stopSource + ")", 0, stopPrice, LabelFontSize, StopBrush);
                DrawLabel(p + "TPL", "TP " + Fmt(targetPrice), 0, targetPrice, LabelFontSize, TargetBrush);
            }
        }

        /// <summary>Text label placed above (or below) a price.</summary>
        private void DrawLabel(string tag, string text, int barsAgo, double y, int fontSize, Brush brush,
            bool above = true, int pixelOffset = 10)
        {
            if (!ShowDrawings || !ShowLabels)
                return;
            barsAgo = Math.Max(0, Math.Min(barsAgo, CB));
            Unlock(Draw.Text(this, tag, false, text, Tm(barsAgo), y, above ? pixelOffset : -pixelOffset, brush,
                new SimpleFont("Arial", Math.Max(6, fontSize)), TextAlignment.Center,
                Brushes.Transparent, Brushes.Transparent, 0));
        }

        /// <summary>Horizontal ray (extends right until removed), styled after creation.</summary>
        private void DrawRay(string tag, DateTime startTime, DateTime endTime, double y, Brush brush,
            DashStyleHelper dash, int width)
        {
            NinjaTrader.NinjaScript.DrawingTools.Ray ray = Draw.Ray(this, tag, startTime, y, endTime, y, brush);
            if (ray == null)
                return;
            ray.Stroke = new Stroke(brush, dash, width);
            Unlock(ray);
        }

        /// <summary>Strategy drawings are locked by default - unlock so they can be edited by hand.</summary>
        private void Unlock(DrawingTool tool)
        {
            if (tool != null && AllowManualEdit)
                tool.IsLocked = false;
        }

        #endregion

        #region Utilities

        private DateTime ToSessionTime(DateTime platformTime)
        {
            if (sessionZone == null || platformZone == null || sessionZone.Id == platformZone.Id)
                return platformTime;
            try
            {
                return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(platformTime, DateTimeKind.Unspecified),
                    platformZone, sessionZone);
            }
            catch (Exception)
            {
                return platformTime;   // invalid local time around a DST switch
            }
        }

        private bool InEnabledKillzone(int nowMin)
        {
            return (TradeLondon      && InWindow(nowMin, london.StartMin,      london.EndMin))
                || (TradeNewYork     && InWindow(nowMin, newYork.StartMin,     newYork.EndMin))
                || (TradeLondonClose && InWindow(nowMin, londonClose.StartMin, londonClose.EndMin));
        }

        /// <summary>[start, end) in minutes of day, wrapping past midnight when end &lt;= start.</summary>
        private static bool InWindow(int m, int start, int end)
        {
            if (start == end)
                return false;
            return start < end ? (m >= start && m < end) : (m >= start || m < end);
        }

        private static int ToMinutes(int hhmm)
        {
            return (hhmm / 100) * 60 + (hhmm % 100);
        }

        private string Fmt(double price)
        {
            return Instrument.MasterInstrument.FormatPrice(price);
        }

        private int EntryMinutes()
        {
            return EntryTimeframe == IctEntryTimeframe.FifteenMinute ? 15 : 5;
        }

        private void Note(string msg)
        {
            if (CurrentBars == null || CurrentBars.Length <= L || CB < 0)
                return;
            if (PrintLog)
                Print(Ts[0].ToString("yyyy-MM-dd HH:mm") + "  " + Name + "  " + msg);
        }

        #endregion

        #region Properties

        // ---------- 0. Timeframe ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry timeframe", Order = 1, GroupName = "0. Timeframe",
            Description = "Bars used for sweep, MSS, FVG, OB, OTE and orders. 5 or 15 minute work on any chart (e.g. a 1-minute chart).")]
        public IctEntryTimeframe EntryTimeframe { get; set; }

        // ---------- 1. Sessions ----------
        [NinjaScriptProperty]
        [Display(Name = "Session time zone (Windows id)", Order = 0, GroupName = "1. Sessions",
            Description = "Session times below are in this zone. 'Eastern Standard Time' = New York time incl. DST.")]
        public string SessionTimeZoneId { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia start (HHmm)", Order = 1, GroupName = "1. Sessions")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia end (HHmm)", Order = 2, GroupName = "1. Sessions")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London start (HHmm)", Order = 3, GroupName = "1. Sessions")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London end (HHmm)", Order = 4, GroupName = "1. Sessions")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York start (HHmm)", Order = 5, GroupName = "1. Sessions")]
        public int NewYorkStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York end (HHmm)", Order = 6, GroupName = "1. Sessions")]
        public int NewYorkEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close start (HHmm)", Order = 7, GroupName = "1. Sessions")]
        public int LondonCloseStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close end (HHmm, exclusive)", Order = 8, GroupName = "1. Sessions",
            Description = "End times are exclusive: 1200 means the session runs through 11:59.")]
        public int LondonCloseEnd { get; set; }

        // ---------- 2. Trade windows ----------
        [NinjaScriptProperty]
        [Display(Name = "Trade London killzone", Order = 1, GroupName = "2. Trade windows")]
        public bool TradeLondon { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York killzone", Order = 2, GroupName = "2. Trade windows")]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade London Close killzone", Order = 3, GroupName = "2. Trade windows")]
        public bool TradeLondonClose { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flatten at time exit", Order = 4, GroupName = "2. Trade windows")]
        public bool UseTimeExit { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Time exit (HHmm)", Order = 5, GroupName = "2. Trade windows",
            Description = "Open positions are closed and no new setups are taken after this time.")]
        public int TimeExit { get; set; }

        [NinjaScriptProperty][Range(1, 10)]
        [Display(Name = "Max trades per day", Order = 6, GroupName = "2. Trade windows")]
        public int MaxTradesPerDay { get; set; }

        // ---------- 3. Setup ----------
        [NinjaScriptProperty][Range(1, 10)]
        [Display(Name = "Short-term swing strength", Order = 1, GroupName = "3. Setup",
            Description = "Bars on each side that define a short-term swing high/low (STH/STL).")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty][Range(1, 100)]
        [Display(Name = "Sweep min ticks beyond Asia", Order = 2, GroupName = "3. Setup")]
        public int SweepMinTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Allow direction flip", Order = 3, GroupName = "3. Setup",
            Description = "If the other side of Asia is swept before entry, switch to that side.")]
        public bool AllowDirectionFlip { get; set; }

        [NinjaScriptProperty][Range(3, 500)]
        [Display(Name = "MSS swing lookback (bars)", Order = 4, GroupName = "3. Setup")]
        public int MssLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require order block", Order = 5, GroupName = "3. Setup")]
        public bool RequireOrderBlock { get; set; }

        [NinjaScriptProperty][Range(1, 100)]
        [Display(Name = "Order block lookback (bars)", Order = 6, GroupName = "3. Setup")]
        public int ObLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require FVG", Order = 7, GroupName = "3. Setup",
            Description = "Turn off to allow pure OTE entries without a displacement FVG.")]
        public bool RequireFvg { get; set; }

        [NinjaScriptProperty][Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 8, GroupName = "3. Setup")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty][Range(0, 50)]
        [Display(Name = "Bars to wait for FVG after MSS", Order = 9, GroupName = "3. Setup")]
        public int FvgWaitBars { get; set; }

        [NinjaScriptProperty][Range(0, int.MaxValue)]
        [Display(Name = "Min Asia range (ticks, 0 = off)", Order = 10, GroupName = "3. Setup")]
        public int MinAsiaRangeTicks { get; set; }

        [NinjaScriptProperty][Range(0, int.MaxValue)]
        [Display(Name = "Max Asia range (ticks, 0 = off)", Order = 11, GroupName = "3. Setup")]
        public int MaxAsiaRangeTicks { get; set; }

        // ---------- 3b. London inside Asia rule ----------
        [NinjaScriptProperty]
        [Display(Name = "London inside Asia rule", Order = 1, GroupName = "3b. London inside Asia",
            Description = "When London closes inside the Asia range, ignore London and wait for a liquidity sweep after London ends, then MSS -> entry.")]
        public IctLondonRule LondonRule { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Range to sweep after London", Order = 2, GroupName = "3b. London inside Asia")]
        public IctSweepRange SweepRangeAfterLondon { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Skip day if London NOT inside Asia", Order = 3, GroupName = "3b. London inside Asia",
            Description = "True = only trade days where London closed inside Asia.")]
        public bool SkipDayIfLondonNotInside { get; set; }

        // ---------- 3c. Asia IRL model ----------
        [NinjaScriptProperty]
        [Display(Name = "Enable Asia IRL model", Order = 1, GroupName = "3c. Asia IRL model",
            Description = "If Asia moves away without tapping its first FVG, wait for London to tap Asia's last FVG (internal range liquidity) and enter there.")]
        public bool EnableAsiaIrlModel { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry at FVG 50% (CE)", Order = 2, GroupName = "3c. Asia IRL model",
            Description = "False = enter at the first edge of the FVG that London touches.")]
        public bool AsiaIrlEntryAtCE { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop at first Asia FVG's order block", Order = 3, GroupName = "3c. Asia IRL model",
            Description = "False = stop at the order block of the entry FVG (tighter).")]
        public bool AsiaIrlStopBeyondFirstFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel if tapped before London", Order = 4, GroupName = "3c. Asia IRL model",
            Description = "If price reaches the Asia IRL between Asia close and London open, drop the idea.")]
        public bool AsiaIrlCancelIfTappedBeforeLondon { get; set; }

        // ---------- 4. Entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry mode", Order = 1, GroupName = "4. Entry",
            Description = "Auto (default) = take whichever setup forms: FVG + OB if it forms, otherwise OTE; the level price reaches first is used. Other values force one entry type.")]
        public IctEntryMode EntryMode { get; set; }

        [NinjaScriptProperty][Range(0.5, 0.9)]
        [Display(Name = "OTE level", Order = 2, GroupName = "4. Entry")]
        public double OteLevel { get; set; }

        [NinjaScriptProperty][Range(1, 500)]
        [Display(Name = "Max bars to wait for fill", Order = 3, GroupName = "4. Entry")]
        public int MaxBarsPending { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel order outside killzone", Order = 4, GroupName = "4. Entry")]
        public bool CancelOutsideKillzone { get; set; }

        // ---------- 5. Risk / targets ----------
        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Quantity (contracts)", Order = 1, GroupName = "5. Risk")]
        public int OrderQuantity { get; set; }

        [NinjaScriptProperty][Range(0, 1000)]
        [Display(Name = "Stop buffer beyond OB / session (ticks)", Order = 2, GroupName = "5. Risk",
            Description = "Extra ticks beyond the order block low/high or session low/high. 0 = exactly at the level.")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Max stop (points, 0 = off)", Order = 3, GroupName = "5. Risk",
            Description = "Setups whose stop is wider than this many points (price units) are skipped.")]
        public double MaxRiskPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target mode", Order = 4, GroupName = "5. Risk")]
        public IctTargetMode TargetMode { get; set; }

        [NinjaScriptProperty][Range(0.5, 20)]
        [Display(Name = "Reward:risk (RR mode / fallback)", Order = 5, GroupName = "5. Risk")]
        public double RewardRisk { get; set; }

        [NinjaScriptProperty][Range(0, 20)]
        [Display(Name = "Min reward:risk for liquidity targets", Order = 6, GroupName = "5. Risk")]
        public double MinRewardRisk { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Fall back to RR target", Order = 7, GroupName = "5. Risk")]
        public bool FallbackToRR { get; set; }

        // ---------- 5b. Trade management ----------
        [NinjaScriptProperty]
        [Display(Name = "Move stop to breakeven", Order = 1, GroupName = "5b. Trade management")]
        public bool UseBreakeven { get; set; }

        [NinjaScriptProperty][Range(0.1, 20)]
        [Display(Name = "Breakeven at (R)", Order = 2, GroupName = "5b. Trade management",
            Description = "When price has moved this many R in favour, the stop of all open contracts moves to entry.")]
        public double BreakevenAtR { get; set; }

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "Breakeven offset (ticks)", Order = 3, GroupName = "5b. Trade management",
            Description = "Ticks beyond entry for the breakeven stop (e.g. 1-2 to cover commission). 0 = exactly at entry.")]
        public int BreakevenOffsetTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Take partial profit", Order = 4, GroupName = "5b. Trade management",
            Description = "Needs Quantity of 2 or more contracts.")]
        public bool UsePartialProfit { get; set; }

        [NinjaScriptProperty][Range(1, 99)]
        [Display(Name = "Partial size (% of contracts)", Order = 5, GroupName = "5b. Trade management")]
        public int PartialPercent { get; set; }

        [NinjaScriptProperty][Range(0.1, 20)]
        [Display(Name = "Partial target (R)", Order = 6, GroupName = "5b. Trade management")]
        public double PartialAtR { get; set; }

        // ---------- 6. Display: what to draw ----------
        [Display(Name = "Draw on chart", Order = 1, GroupName = "6. Display")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Allow manual edit of drawings", Order = 2, GroupName = "6. Display",
            Description = "Unlocks every drawing so you can select, move, restyle or delete it on the chart.")]
        public bool AllowManualEdit { get; set; }

        [Display(Name = "Show labels", Order = 3, GroupName = "6. Display")]
        public bool ShowLabels { get; set; }

        [Display(Name = "Show session boxes", Order = 4, GroupName = "6. Display")]
        public bool ShowSessions { get; set; }

        [Display(Name = "Show ERL (session highs/lows)", Order = 5, GroupName = "6. Display")]
        public bool ShowErl { get; set; }

        [Display(Name = "Show major FVGs (IRL)", Order = 6, GroupName = "6. Display",
            Description = "Only displacement FVGs and setup FVGs are drawn; they extend to the end of the day.")]
        public bool ShowIrlFvgs { get; set; }

        [Display(Name = "FVGs to draw", Order = 19, GroupName = "6. Display",
            Description = "SwingZones (default) = latest swing high and swing low, each with one FVG and one OB, plus the trade setup's FVG/OB. SetupOnly = only the trade setup. Major = big displacement FVGs. None = no FVG boxes.")]
        public IctFvgDisplay FvgDisplay { get; set; }

        [Range(1, 50)]
        [Display(Name = "Swing zone: bars to find the FVG", Order = 25, GroupName = "6. Display",
            Description = "The FVG must start within this many bars after the swing high/low.")]
        public int ZoneSearchBars { get; set; }

        [Display(Name = "Show major order blocks", Order = 20, GroupName = "6. Display")]
        public bool ShowMajorOb { get; set; }

        [Range(0.1, 10)]
        [Display(Name = "Major FVG: displacement body (x ATR)", Order = 21, GroupName = "6. Display",
            Description = "The middle candle's body must be at least this many ATR(14) for the FVG to count as major.")]
        public double MajorBodyAtr { get; set; }

        [Range(0, 10)]
        [Display(Name = "Major FVG: min gap (x ATR)", Order = 22, GroupName = "6. Display")]
        public double MajorGapAtr { get; set; }

        [Range(0, 2359)]
        [Display(Name = "Extend zones until (HHmm)", Order = 23, GroupName = "6. Display",
            Description = "Major FVG / OB boxes extend right until this time of the trading day (session time zone).")]
        public int ExtendZonesUntil { get; set; }

        [Display(Name = "Stop zone when filled", Order = 24, GroupName = "6. Display",
            Description = "False = keep extending to the end of the day even after price fills the FVG.")]
        public bool StopZoneWhenFilled { get; set; }

        [Display(Name = "Show Asia equilibrium", Order = 7, GroupName = "6. Display")]
        public bool ShowAsiaEq { get; set; }

        [Display(Name = "Show short-term liquidity", Order = 8, GroupName = "6. Display")]
        public bool ShowStl { get; set; }

        [Display(Name = "Show setup (sweep, MSS, FVG, OB, entry/SL/TP)", Order = 9, GroupName = "6. Display")]
        public bool ShowSetup { get; set; }

        [Display(Name = "Show OTE zone", Order = 10, GroupName = "6. Display")]
        public bool ShowOte { get; set; }

        [Display(Name = "Show London-inside-Asia range", Order = 11, GroupName = "6. Display")]
        public bool ShowLondonRule { get; set; }

        [Range(1, 100)]
        [Display(Name = "Max active ERL levels", Order = 12, GroupName = "6. Display")]
        public int MaxActiveErl { get; set; }

        [Range(1, 100)]
        [Display(Name = "Swing highs/lows to show (per side)", Order = 13, GroupName = "6. Display")]
        public int MaxActiveStl { get; set; }

        [Range(1, 100)]
        [Display(Name = "Max major zones on chart", Order = 14, GroupName = "6. Display")]
        public int MaxActiveFvgs { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label font size", Order = 15, GroupName = "6. Display")]
        public int LabelFontSize { get; set; }

        [Display(Name = "Print log to Output window", Order = 16, GroupName = "6. Display")]
        public bool PrintLog { get; set; }

        // ---------- 7. Display: colours & styles ----------
        [XmlIgnore][Display(Name = "Asia colour", Order = 1, GroupName = "7. Colours & styles")]
        public Brush AsiaBrush { get; set; }
        [Browsable(false)] public string AsiaBrushSerialize { get { return Serialize.BrushToString(AsiaBrush); } set { AsiaBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "London colour", Order = 2, GroupName = "7. Colours & styles")]
        public Brush LondonBrush { get; set; }
        [Browsable(false)] public string LondonBrushSerialize { get { return Serialize.BrushToString(LondonBrush); } set { LondonBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "New York colour", Order = 3, GroupName = "7. Colours & styles")]
        public Brush NewYorkBrush { get; set; }
        [Browsable(false)] public string NewYorkBrushSerialize { get { return Serialize.BrushToString(NewYorkBrush); } set { NewYorkBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "London Close colour", Order = 4, GroupName = "7. Colours & styles")]
        public Brush LondonCloseBrush { get; set; }
        [Browsable(false)] public string LondonCloseBrushSerialize { get { return Serialize.BrushToString(LondonCloseBrush); } set { LondonCloseBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)][Display(Name = "Session box opacity %", Order = 5, GroupName = "7. Colours & styles")]
        public int SessionOpacity { get; set; }

        [XmlIgnore][Display(Name = "ERL high colour (buy-side)", Order = 6, GroupName = "7. Colours & styles")]
        public Brush ErlHighBrush { get; set; }
        [Browsable(false)] public string ErlHighBrushSerialize { get { return Serialize.BrushToString(ErlHighBrush); } set { ErlHighBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "ERL low colour (sell-side)", Order = 7, GroupName = "7. Colours & styles")]
        public Brush ErlLowBrush { get; set; }
        [Browsable(false)] public string ErlLowBrushSerialize { get { return Serialize.BrushToString(ErlLowBrush); } set { ErlLowBrush = Serialize.StringToBrush(value); } }

        [Range(1, 10)][Display(Name = "ERL line width", Order = 8, GroupName = "7. Colours & styles")]
        public int ErlWidth { get; set; }

        [Display(Name = "ERL line style", Order = 9, GroupName = "7. Colours & styles")]
        public DashStyleHelper ErlDash { get; set; }

        [XmlIgnore][Display(Name = "STL colour", Order = 10, GroupName = "7. Colours & styles")]
        public Brush StlBrush { get; set; }
        [Browsable(false)] public string StlBrushSerialize { get { return Serialize.BrushToString(StlBrush); } set { StlBrush = Serialize.StringToBrush(value); } }

        [Range(1, 10)][Display(Name = "STL line width", Order = 11, GroupName = "7. Colours & styles")]
        public int StlWidth { get; set; }

        [Display(Name = "STL line style", Order = 12, GroupName = "7. Colours & styles")]
        public DashStyleHelper StlDash { get; set; }

        [Display(Name = "Swept level line style", Order = 13, GroupName = "7. Colours & styles")]
        public DashStyleHelper SweptDash { get; set; }

        [XmlIgnore][Display(Name = "Asia EQ colour", Order = 14, GroupName = "7. Colours & styles")]
        public Brush EqBrush { get; set; }
        [Browsable(false)] public string EqBrushSerialize { get { return Serialize.BrushToString(EqBrush); } set { EqBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Bullish FVG colour", Order = 15, GroupName = "7. Colours & styles")]
        public Brush BullFvgBrush { get; set; }
        [Browsable(false)] public string BullFvgBrushSerialize { get { return Serialize.BrushToString(BullFvgBrush); } set { BullFvgBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Bearish FVG colour", Order = 16, GroupName = "7. Colours & styles")]
        public Brush BearFvgBrush { get; set; }
        [Browsable(false)] public string BearFvgBrushSerialize { get { return Serialize.BrushToString(BearFvgBrush); } set { BearFvgBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)][Display(Name = "FVG opacity %", Order = 17, GroupName = "7. Colours & styles")]
        public int FvgOpacity { get; set; }

        [XmlIgnore][Display(Name = "Order block colour", Order = 18, GroupName = "7. Colours & styles")]
        public Brush ObBrush { get; set; }
        [Browsable(false)] public string ObBrushSerialize { get { return Serialize.BrushToString(ObBrush); } set { ObBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)][Display(Name = "Order block opacity %", Order = 19, GroupName = "7. Colours & styles")]
        public int ObOpacity { get; set; }

        [XmlIgnore][Display(Name = "OTE colour", Order = 20, GroupName = "7. Colours & styles")]
        public Brush OteBrush { get; set; }
        [Browsable(false)] public string OteBrushSerialize { get { return Serialize.BrushToString(OteBrush); } set { OteBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)][Display(Name = "OTE opacity %", Order = 21, GroupName = "7. Colours & styles")]
        public int OteOpacity { get; set; }

        [XmlIgnore][Display(Name = "MSS colour", Order = 22, GroupName = "7. Colours & styles")]
        public Brush MssBrush { get; set; }
        [Browsable(false)] public string MssBrushSerialize { get { return Serialize.BrushToString(MssBrush); } set { MssBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Sweep marker colour", Order = 23, GroupName = "7. Colours & styles")]
        public Brush SweepBrush { get; set; }
        [Browsable(false)] public string SweepBrushSerialize { get { return Serialize.BrushToString(SweepBrush); } set { SweepBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Entry line colour", Order = 24, GroupName = "7. Colours & styles")]
        public Brush EntryBrush { get; set; }
        [Browsable(false)] public string EntryBrushSerialize { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Stop line colour", Order = 25, GroupName = "7. Colours & styles")]
        public Brush StopBrush { get; set; }
        [Browsable(false)] public string StopBrushSerialize { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Target line colour", Order = 26, GroupName = "7. Colours & styles")]
        public Brush TargetBrush { get; set; }
        [Browsable(false)] public string TargetBrushSerialize { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "London-inside-Asia range colour", Order = 28, GroupName = "7. Colours & styles")]
        public Brush LondonRuleBrush { get; set; }
        [Browsable(false)] public string LondonRuleBrushSerialize { get { return Serialize.BrushToString(LondonRuleBrush); } set { LondonRuleBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Asia IRL model colour", Order = 29, GroupName = "7. Colours & styles")]
        public Brush AsiaIrlBrush { get; set; }
        [Browsable(false)] public string AsiaIrlBrushSerialize { get { return Serialize.BrushToString(AsiaIrlBrush); } set { AsiaIrlBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore][Display(Name = "Note text colour", Order = 27, GroupName = "7. Colours & styles")]
        public Brush TextBrush { get; set; }
        [Browsable(false)] public string TextBrushSerialize { get { return Serialize.BrushToString(TextBrush); } set { TextBrush = Serialize.StringToBrush(value); } }

        #endregion
    }
}
