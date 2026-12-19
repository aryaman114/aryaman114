// =============================================================================
//  MGC SESSION BIAS STRATEGY (v2.1)  -  NinjaTrader 8 (NinjaScript)
// -----------------------------------------------------------------------------
//  Uses the four killzone sessions of a session indicator (New York time):
//    ASIA          20:00-00:00   marks the Asia high / low (the liquidity)
//    LONDON        02:00-05:00   decides the day's direction (bias)
//    NEW YORK      07:00-10:00   entry window, trade only WITH the bias
//    LONDON CLOSE  10:00-12:00   no new entries, everything closed by 12:00
//
//  BIAS (decided when London ends) = direction + confirmation score:
//    DIRECTION from London vs Asia:
//      LONG  - Judas:        London swept BELOW the Asia low, then closed back above it
//            - Continuation: London closed ABOVE the Asia high
//      SHORT - Judas:        London swept ABOVE the Asia high, then closed back below it
//            - Continuation: London closed BELOW the Asia low
//      Both sides swept, or nothing happened  ->  no trade today.
//    CONFIRMATIONS (1 point each when it agrees with the direction):
//      1. London close vs the midnight (00:00 ET) open
//      2. London close vs the day (18:00 ET Globex) open
//      3. London close vs the higher-timeframe trend EMA (EMA 200 on 5-min)
//      4. Previous day: overnight swept yesterday's low and reclaimed it (long) /
//         swept yesterday's high and rejected it (short); otherwise yesterday's
//         close in the upper half (long) / lower half (short) of its range
//    The bias is only taken if at least "Min confirmations" (default 2) agree.
//
//  ENTRY MODULES (New York window, bias direction only) - pick with "Entry mode":
//    EMA PULLBACK (default)
//      LONG : EMA 14 above EMA 50 (up-trend). A candle makes a lower low and
//             trades down to the EMA 14. Then a candle closes green (body >= 40%),
//             ABOVE the EMA 14 and ABOVE the previous candle's high, no more than
//             1 ATR above the EMA (no chasing)  ->  buy at the close.
//      SHORT: mirror image (EMA 14 below EMA 50, rally up to the EMA 14, red close
//             below the EMA 14 and below the previous candle's low).
//    LONDON MIDPOINT PULLBACK
//      LONG : price pulls back to the London midpoint or lower, then a green candle
//             (body >= 40%) closes above the previous candle's high  ->  buy.
//      SHORT: mirror image.
//    EITHER: whichever module triggers first.
//    The bias is cancelled for the day if price breaks the London low (longs)
//    or the London high (shorts) before the entry.
//
//  HIGHER-TIMEFRAME LEVELS (previous day high/low PDH/PDL, previous week PWH/PWL):
//    * Room filter: no trade if the next HTF level in the trade's direction is
//      closer than the 2R target (New York often reverses there).
//    * While New York is sweeping an HTF high (low), bias longs (shorts) wait until
//      the MSS window has passed - no buying into a possible reversal.
//    * NY reversal with MSS: New York sweeps a FRESH HTF level (not touched
//      overnight), then a 5-min MARKET STRUCTURE SHIFT confirms it: a strong
//      candle closes through the last 5-min swing low (short) / swing high (long)
//      that formed before the sweep extreme, within 12 candles of the sweep.
//      Then the London bias is cancelled, an open trade against it is closed,
//      and (optional) the reversal is traded: signal R-PDH / R-PDL / R-PWH / R-PWL.
//      Swing points: a 5-min low (high) with 2 higher lows (lower highs) each side.
//
//  LONDON RANGE DAY (no confirmed London bias): if New York's first 30 minutes
//      sweep the London high (low) - untouched since London ended - and a 5-min
//      MSS follows, trade the move back through the range: signal RNG-LH / RNG-LL.
//
//  STOP:   beyond the pullback/sweep extreme + 0.2 ATR, at least 1 ATR, max 3 ATR.
//  TARGETS (points mode, default): half off at +10 points, the rest at +15
//          points with its stop moved to breakeven after +10. Skipped when the
//          stop is too wide for the 12.5-point average target (needs 1.5:1),
//          or when the nearest PDH/PDL/PWH/PWL is closer than 10 points.
//          (1 point = $1.00 of gold price = $10 per MGC contract.)
//          R mode: one target at 2R.
//  Max 1 bias trade + 1 reversal/range trade per day (2 total).  No trades on Monday.
//  Flat at the end of London Close (12:00 ET).
//  Sizing: whole micro contracts from a fixed dollar risk per trade.
//
//  Install: copy to Documents\NinjaTrader 8\bin\Custom\Strategies\ and press F5
//  in the NinjaScript Editor (or New Strategy > paste > F5).
//  Chart:   MGC front month, 5 Minute, Trading hours = an ETH / 24-hour template.
//  Signal names show side, bias type and entry module, e.g. L-Judas-EMA,
//  S-Cont-MID, so Strategy Analyzer > Trades shows what makes or loses money.
//  Educational tool. Backtest, replay and sim-trade it before using real money.
// =============================================================================
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.SuperDom;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.Core.FloatingPoint;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

public enum MGCBiasModel
{
    JudasAndContinuation,
    JudasOnly,
    ContinuationOnly
}

public enum MGCTargetMode
{
    Points,
    RMultiple
}

public enum MGCEntryMode
{
    EmaPullback,
    LondonMidPullback,
    Either
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MGCSessionBias : Strategy
    {
        private class SessionBox
        {
            public double H = double.NaN, L = double.NaN, LastClose = double.NaN;
            public int StartBar = -1;
            public bool PrevIn, JustEnded;
        }

        // A sweep of a level, waiting for a 5-min market structure shift (MSS) the other way
        private class SweepState
        {
            public bool Armed, Done;
            public double Level = double.NaN, Ext = double.NaN, Mss = double.NaN;
            public int Bar = -1, ExtBar = -1, MssBar = -1;
            public string Name = string.Empty;
            public void Reset()
            {
                Armed = Done = false;
                Level = Ext = Mss = double.NaN;
                Bar = ExtBar = MssBar = -1;
                Name = string.Empty;
            }
        }

        private TimeZoneInfo etZone;
        private readonly SessionBox asia = new SessionBox(), london = new SessionBox(), ny = new SessionBox(), lc = new SessionBox();

        // Daily bias
        private int bias;                       // +1 long, -1 short, 0 none
        private string biasType = string.Empty; // "Judas" or "Cont"
        private int biasScore, biasMaxScore;
        private string biasDetail = string.Empty;
        private double zone = double.NaN;       // London midpoint
        private bool biasDead;

        // Reference prices for the bias confirmations
        private double dayOpen = double.NaN, midOpen = double.NaN;
        private double dayH = double.NaN, dayL = double.NaN;
        private double pdH = double.NaN, pdL = double.NaN, pdC = double.NaN;
        private int prevHour = -1;

        // Higher-timeframe levels: previous week, and the overnight extremes before New York
        private DateTime curWeekStart = DateTime.MinValue;
        private double wkH = double.NaN, wkL = double.NaN, pwH = double.NaN, pwL = double.NaN;
        private double preNYHigh = double.NaN, preNYLow = double.NaN;

        // Sweep + MSS states: NY reversal at an HTF level, and London-range sweep in the first NY minutes
        private readonly SweepState htfHi = new SweepState(), htfLo = new SweepState(), rngHi = new SweepState(), rngLo = new SweepState();
        private double maxSinceLondon = double.NaN, minSinceLondon = double.NaN;
        private bool rangeDay;

        // Latest confirmed 5-min swing points
        private double swingLow = double.NaN, swingHigh = double.NaN;
        private int swingLowBar = -1, swingHighBar = -1;
        private bool mondayNoted;
        private string revHiName = string.Empty, revLoName = string.Empty;

        // One bias trade and one reversal trade per day
        private bool biasTradeDone, revTradeDone;   // revTradeDone covers reversal and range trades

        // Entry modules: pullback seen + pullback extreme
        private bool midTouched, emaTouched;
        private double midExt = double.NaN, emaExt = double.NaN;

        // Daily bookkeeping
        private double dayStartNet;
        private int dayStartWins, dayStartLosses, dayTrades;

        // Active trade
        private string runnerTag = string.Empty;
        private double tEntry, tRisk, tT1;
        private bool beDone, splitTrade;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC intraday: Asia range, London bias, New York EMA / London-midpoint pullback entry, London Close exit.";
                Name = "MGCSessionBias";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;     // two legs (target 1 / target 2) per trade
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 1;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 200;
                IsInstantiatedOnEachOptimizationIteration = true;

                AsiaStart = 2000; AsiaEnd = 0;
                LondonStart = 200; LondonEnd = 500;
                NYStart = 700; NYEnd = 1000;
                LCStart = 1000; LCEnd = 1200;

                BiasModel = MGCBiasModel.JudasAndContinuation;
                SweepMin = 0.5;
                MinConfirmations = 2;
                UseMidnightOpen = true; UseDayOpen = true; UseHtfEma = true; UsePrevDay = true;
                HtfEmaPeriod = 200;

                EntryMode = MGCEntryMode.EmaPullback;
                EmaPeriod = 14; TrendEmaPeriod = 50; UseTrendEma = true;
                EmaTouchATR = 0.1; MaxChaseATR = 1.0; MinBodyPct = 40;

                AtrPeriod = 14; StopBufferATR = 0.2; MinStopATR = 1.0; MaxStopATR = 3.0;
                RiskUSD = 200; MaxQty = 10; TargetR = 2.0;
                TargetMode = MGCTargetMode.Points; Target1Points = 10; Target2Points = 15; MinRewardRisk = 1.5;
                UseBreakeven = false; BreakevenR = 1.0;
                MaxTradesPerDay = 2; StopAfterWin = true; DailyLossR = 2.0; SkipMonday = true;
                UseRoomFilter = true; UsePrevWeekLevels = true;
                UseHtfReversal = true; TradeHtfReversal = true; SwingStrength = 2; MssMaxBars = 12;
                UseLondonRange = true; RangeSweepMinutes = 30;

                DrawBoxes = true;

                AddPlot(new Stroke(Brushes.DarkOrange, 2), PlotStyle.Hash, "LondonHigh");
                AddPlot(new Stroke(Brushes.DarkOrange, 2), PlotStyle.Hash, "LondonLow");
                AddPlot(new Stroke(Brushes.Gray, 1), PlotStyle.Hash, "LondonMid");
                AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Line, "EmaFast");
                AddPlot(new Stroke(Brushes.MediumPurple, 1), PlotStyle.Line, "EmaTrend");
                AddPlot(new Stroke(Brushes.DimGray, 2), PlotStyle.Line, "EmaHTF");
                AddPlot(new Stroke(Brushes.Firebrick, 2), PlotStyle.Hash, "PDH");
                AddPlot(new Stroke(Brushes.ForestGreen, 2), PlotStyle.Hash, "PDL");
                AddPlot(new Stroke(Brushes.DarkRed, 3), PlotStyle.Hash, "PWH");
                AddPlot(new Stroke(Brushes.DarkGreen, 3), PlotStyle.Hash, "PWL");
            }
            else if (State == State.DataLoaded)
            {
                etZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            }
        }

        private static bool InWindow(int t, int start, int end)
        {
            return start < end ? (t >= start && t < end) : (t >= start || t < end);
        }

        // Nearest higher-timeframe level beyond the entry in the trade's direction
        private double NearestHtfLevel(int dir, double entry, out string name)
        {
            double best = double.NaN;
            name = string.Empty;
            double[] lv = dir == 1 ? new[] { pdH, UsePrevWeekLevels ? pwH : double.NaN } : new[] { pdL, UsePrevWeekLevels ? pwL : double.NaN };
            string[] nm = dir == 1 ? new[] { "PDH", "PWH" } : new[] { "PDL", "PWL" };
            for (int i = 0; i < lv.Length; i++)
            {
                double v = lv[i];
                if (double.IsNaN(v) || (dir == 1 ? v <= entry : v >= entry))
                    continue;
                if (double.IsNaN(best) || Math.Abs(v - entry) < Math.Abs(best - entry))
                {
                    best = v;
                    name = nm[i];
                }
            }
            return best;
        }

        // One bar of a sweep + MSS state machine.
        // dir = -1: sweep ABOVE lvl, then MSS down (close below the swing low that led into the sweep) -> short.
        // dir = +1: sweep BELOW lvl, then MSS up (close above the swing high that led into the sweep) -> long.
        // Returns true on the MSS bar, with the stop beyond the sweep extreme.
        private bool StepSweep(SweepState st, int dir, double lvl, string name, bool canArm, bool strongBody, double atrNow, out double stopPx)
        {
            stopPx = double.NaN;
            if (st.Done)
                return false;

            if (!st.Armed)
            {
                if (!canArm || double.IsNaN(lvl) || (dir == -1 ? High[0] < lvl + SweepMin : Low[0] > lvl - SweepMin))
                    return false;
                st.Armed = true;
                st.Level = lvl;
                st.Name = name;
                st.Bar = CurrentBar;
                st.Ext = dir == -1 ? High[0] : Low[0];
                st.ExtBar = CurrentBar;
                st.Mss = dir == -1 ? swingLow : swingHigh;
                st.MssBar = dir == -1 ? swingLowBar : swingHighBar;
            }
            else if (dir == -1 ? High[0] > st.Ext : Low[0] < st.Ext)
            {
                st.Ext = dir == -1 ? High[0] : Low[0];       // new extreme: MSS level = latest swing before it
                st.ExtBar = CurrentBar;
                int sb = dir == -1 ? swingLowBar : swingHighBar;
                if (sb > st.MssBar)
                {
                    st.Mss = dir == -1 ? swingLow : swingHigh;
                    st.MssBar = sb;
                }
            }

            bool mss = !double.IsNaN(st.Mss) && strongBody
                    && (dir == -1 ? Close[0] < st.Mss && Close[0] < st.Level : Close[0] > st.Mss && Close[0] > st.Level);
            if (mss)
            {
                st.Done = true;
                stopPx = dir == -1 ? st.Ext + StopBufferATR * atrNow : st.Ext - StopBufferATR * atrNow;
                Brush br = dir == -1 ? Brushes.Firebrick : Brushes.ForestGreen;
                Draw.Line(this, "MSS" + st.Name + CurrentBar, false, CurrentBar - st.MssBar, st.Mss, 0, st.Mss, br, DashStyleHelper.Dash, 2);
                Draw.Text(this, "MSSt" + st.Name + CurrentBar, "MSS", 0, dir == -1 ? st.Mss - 6 * TickSize : st.Mss + 6 * TickSize, br);
                return true;
            }
            if (CurrentBar - st.Bar >= MssMaxBars)
                st.Done = true;                             // no MSS in time
            return false;
        }

        // A newly confirmed swing that sits before the sweep extreme becomes the MSS level
        private void OfferSwing(SweepState st, double level, int bar)
        {
            if (st.Armed && !st.Done && bar < st.ExtBar && bar > st.MssBar)
            {
                st.Mss = level;
                st.MssBar = bar;
            }
        }

        private void TrackSession(SessionBox s, bool inSess, string name, Brush brush)
        {
            if (inSess)
            {
                if (!s.PrevIn)
                {
                    s.H = High[0];
                    s.L = Low[0];
                    s.StartBar = CurrentBar;
                }
                else
                {
                    s.H = Math.Max(s.H, High[0]);
                    s.L = Math.Min(s.L, Low[0]);
                }
                s.LastClose = Close[0];
                if (DrawBoxes)
                    Draw.Rectangle(this, name + s.StartBar, false, CurrentBar - s.StartBar, s.H, 0, s.L, brush, brush, 8);
            }
            s.JustEnded = s.PrevIn && !inSess;
            s.PrevIn = inSess;
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;

            // ---- New York time of the bar OPEN (NinjaTrader stamps bars with their close time)
            DateTime barCloseEt = TimeZoneInfo.ConvertTime(Time[0], Core.Globals.GeneralOptions.TimeZoneInfo, etZone);
            DateTime barOpenEt = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? barCloseEt.AddMinutes(-BarsPeriod.Value) : barCloseEt;
            int hhmm = barOpenEt.Hour * 100 + barOpenEt.Minute;

            bool inAsia = InWindow(hhmm, AsiaStart, AsiaEnd);
            bool inLondon = InWindow(hhmm, LondonStart, LondonEnd);
            bool inNY = InWindow(hhmm, NYStart, NYEnd);
            bool inLC = InWindow(hhmm, LCStart, LCEnd);
            bool inFlat = InWindow(hhmm, LCEnd, 1700);

            bool nyStart = inNY && !ny.PrevIn;
            double dayHBefore = dayH, dayLBefore = dayL;

            // ---- Previous week high / low (the futures week starts Sunday 18:00 ET)
            DateTime tradeDate = barOpenEt.AddHours(6).Date;
            DateTime weekStart = tradeDate.AddDays(-(((int)tradeDate.DayOfWeek + 6) % 7));
            if (weekStart != curWeekStart)
            {
                if (curWeekStart != DateTime.MinValue && !double.IsNaN(wkH))
                {
                    pwH = wkH;
                    pwL = wkL;
                }
                curWeekStart = weekStart;
                wkH = High[0];
                wkL = Low[0];
            }
            else
            {
                wkH = Math.Max(wkH, High[0]);
                wkL = Math.Min(wkL, Low[0]);
            }

            double cumNet = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
            int wins = SystemPerformance.AllTrades.WinningTrades.Count;
            int losses = SystemPerformance.AllTrades.LosingTrades.Count;

            // ---- New trading day (18:00 ET on an ETH template)
            if (Bars.IsFirstBarOfSession)
            {
                if (!double.IsNaN(dayH) && CurrentBar > 0)
                {
                    pdH = dayH;
                    pdL = dayL;
                    pdC = Close[1];
                }
                dayOpen = Open[0];
                dayH = High[0];
                dayL = Low[0];
                midOpen = double.NaN;
                dayStartNet = cumNet;
                dayStartWins = wins;
                dayStartLosses = losses;
                dayTrades = 0;
                bias = 0;
                biasType = string.Empty;
                biasScore = biasMaxScore = 0;
                biasDetail = string.Empty;
                zone = double.NaN;
                biasDead = false;
                midTouched = emaTouched = false;
                biasTradeDone = revTradeDone = false;
                mondayNoted = false;
                htfHi.Reset(); htfLo.Reset(); rngHi.Reset(); rngLo.Reset();
                rangeDay = false;
                maxSinceLondon = minSinceLondon = double.NaN;
                preNYHigh = preNYLow = double.NaN;
                asia.H = asia.L = london.H = london.L = double.NaN;
            }

            else
            {
                dayH = Math.Max(dayH, High[0]);
                dayL = Math.Min(dayL, Low[0]);
            }

            // Overnight extremes frozen at the New York open (an HTF level must be untouched before NY to be "fresh")
            if (nyStart)
            {
                preNYHigh = Bars.IsFirstBarOfSession ? High[0] : dayHBefore;
                preNYLow = Bars.IsFirstBarOfSession ? Low[0] : dayLBefore;
                htfHi.Reset(); htfLo.Reset(); rngHi.Reset(); rngLo.Reset();
            }

            // Midnight (00:00 ET) open
            if (barOpenEt.Hour == 0 && prevHour != 0)
                midOpen = Open[0];
            prevHour = barOpenEt.Hour;

            // ---- Sessions
            TrackSession(asia, inAsia, "Asia", Brushes.RoyalBlue);
            TrackSession(london, inLondon, "London", Brushes.DarkOrange);
            TrackSession(ny, inNY, "NY", Brushes.SeaGreen);
            TrackSession(lc, inLC, "LC", Brushes.MediumPurple);

            // ---- Bias, decided on the first bar after London ends
            if (london.JustEnded && !double.IsNaN(asia.H) && !double.IsNaN(london.H))
            {
                bool sweptLow = london.L <= asia.L - SweepMin;
                bool sweptHigh = london.H >= asia.H + SweepMin;
                bool judasBull = sweptLow && london.LastClose > asia.L;
                bool judasBear = sweptHigh && london.LastClose < asia.H;
                bool contBull = london.LastClose > asia.H;
                bool contBear = london.LastClose < asia.L;
                bool useJudas = BiasModel != MGCBiasModel.ContinuationOnly;
                bool useCont = BiasModel != MGCBiasModel.JudasOnly;
                bool bull = (useJudas && judasBull) || (useCont && contBull);
                bool bear = (useJudas && judasBear) || (useCont && contBear);

                int dir = bull && !bear ? 1 : bear && !bull ? -1 : 0;
                string dirType = dir == 1 ? (useJudas && judasBull ? "Judas" : "Cont")
                               : dir == -1 ? (useJudas && judasBear ? "Judas" : "Cont") : string.Empty;

                // Confirmations: +1 when a reference agrees with the direction
                double lcl = london.LastClose;
                int score = 0, maxScore = 0;
                StringBuilder det = new StringBuilder();
                Func<string, int, bool> add = (name, vote) =>
                {
                    maxScore++;
                    bool agree = dir != 0 && vote == dir;
                    if (agree)
                        score++;
                    det.Append(name).Append(vote == 0 ? "0 " : agree ? "+ " : "- ");
                    return agree;
                };
                if (UseMidnightOpen)
                    add("Midnight", double.IsNaN(midOpen) ? 0 : Math.Sign(lcl - midOpen));
                if (UseDayOpen)
                    add("DayOpen", double.IsNaN(dayOpen) ? 0 : Math.Sign(lcl - dayOpen));
                if (UseHtfEma)
                    add("EMA" + HtfEmaPeriod, Math.Sign(lcl - EMA(HtfEmaPeriod)[1]));
                if (UsePrevDay)
                {
                    int vote = 0;
                    if (!double.IsNaN(pdH))
                    {
                        bool sweptPDL = dayL < pdL && lcl > pdL;
                        bool sweptPDH = dayH > pdH && lcl < pdH;
                        double pdMid = (pdH + pdL) / 2.0;
                        vote = sweptPDL && !sweptPDH ? 1 : sweptPDH && !sweptPDL ? -1 : Math.Sign(pdC - pdMid);
                    }
                    add("PrevDay", vote);
                }

                bias = dir != 0 && score >= MinConfirmations ? dir : 0;
                biasType = bias != 0 ? dirType : string.Empty;
                biasScore = score;
                biasMaxScore = maxScore;
                biasDetail = det.ToString().Trim();
                rangeDay = bias == 0;                       // no clear London direction: London acted as a range
                maxSinceLondon = double.NaN;
                minSinceLondon = double.NaN;
                zone = (london.H + london.L) / 2.0;
                biasDead = false;
                midTouched = emaTouched = false;

                string dirTxt = dir == 1 ? "LONG (" + dirType + ")" : dir == -1 ? "SHORT (" + dirType + ")" : "none";
                string txt = bias == 1 ? "BIAS LONG (" + biasType + ")" : bias == -1 ? "BIAS SHORT (" + biasType + ")"
                           : dir != 0 ? "NO BIAS: " + dirTxt + " not confirmed" : "NO BIAS";
                txt += string.Format("  {0}/{1}", score, maxScore);
                Draw.Text(this, "Bias" + CurrentBar, txt, 1, london.H + 6 * TickSize, Brushes.Gray);
                Print(barCloseEt.ToString("yyyy-MM-dd") + "  " + txt + "  [" + biasDetail + "]" + string.Format("  Asia {0}-{1}  London {2}-{3} close {4}", asia.L, asia.H, london.L, london.H, london.LastClose));
            }

            // ---- Daily rules
            double dayPnL = cumNet - dayStartNet;
            int dayWins = wins - dayStartWins;
            bool dailyLocked = dayTrades >= MaxTradesPerDay || (StopAfterWin && dayWins > 0) || dayPnL <= -DailyLossR * RiskUSD;

            // ---- Indicators
            double atrNow = ATR(AtrPeriod)[0];
            double emaFast = EMA(EmaPeriod)[0];
            double emaTrend = EMA(TrendEmaPeriod)[0];
            double range = High[0] - Low[0];
            bool bullBody = Close[0] > Open[0] && range > 0 && (Close[0] - Open[0]) >= range * MinBodyPct / 100.0;
            bool bearBody = Close[0] < Open[0] && range > 0 && (Open[0] - Close[0]) >= range * MinBodyPct / 100.0;
            bool useMid = EntryMode != MGCEntryMode.EmaPullback;
            bool useEma = EntryMode != MGCEntryMode.LondonMidPullback;

            // ---- 5-min swing points (a low with SwingStrength higher lows on each side, and vice versa)
            int k = SwingStrength;
            if (CurrentBar >= 2 * k)
            {
                bool isLow = true, isHigh = true;
                for (int j = 1; j <= k; j++)
                {
                    if (Low[k - j] <= Low[k] || Low[k + j] <= Low[k])
                        isLow = false;
                    if (High[k - j] >= High[k] || High[k + j] >= High[k])
                        isHigh = false;
                }
                if (isLow)
                {
                    swingLow = Low[k];
                    swingLowBar = CurrentBar - k;
                    OfferSwing(htfHi, swingLow, swingLowBar);
                    OfferSwing(rngHi, swingLow, swingLowBar);
                }
                if (isHigh)
                {
                    swingHigh = High[k];
                    swingHighBar = CurrentBar - k;
                    OfferSwing(htfLo, swingHigh, swingHighBar);
                    OfferSwing(rngLo, swingHigh, swingHighBar);
                }
            }

            // ---- Post-London extremes (a London level is "fresh" only if untouched between London and New York)
            if (!inLondon && !inNY && !double.IsNaN(zone) && double.IsNaN(preNYHigh))
            {
                maxSinceLondon = double.IsNaN(maxSinceLondon) ? High[0] : Math.Max(maxSinceLondon, High[0]);
                minSinceLondon = double.IsNaN(minSinceLondon) ? Low[0] : Math.Min(minSinceLondon, Low[0]);
            }

            bool revLong = false, revShort = false;
            double revStop = double.NaN, stopTmp;
            string revTag = string.Empty;

            if (inNY && !double.IsNaN(preNYHigh) && CurrentBar > 0)
            {
                // ---- A. NY reversal at a fresh higher-timeframe level (PDH/PWH above, PDL/PWL below) + 5-min MSS
                if (UseHtfReversal)
                {
                    double hl = double.NaN, ll = double.NaN;
                    string hn = string.Empty, ln = string.Empty;
                    if (!double.IsNaN(pdH) && pdH > preNYHigh && High[0] >= pdH + SweepMin) { hl = pdH; hn = "PDH"; }
                    if (UsePrevWeekLevels && !double.IsNaN(pwH) && pwH > preNYHigh && High[0] >= pwH + SweepMin && (double.IsNaN(hl) || pwH > hl)) { hl = pwH; hn = "PWH"; }
                    if (!double.IsNaN(pdL) && pdL < preNYLow && Low[0] <= pdL - SweepMin) { ll = pdL; ln = "PDL"; }
                    if (UsePrevWeekLevels && !double.IsNaN(pwL) && pwL < preNYLow && Low[0] <= pwL - SweepMin && (double.IsNaN(ll) || pwL < ll)) { ll = pwL; ln = "PWL"; }

                    if (StepSweep(htfHi, -1, hl, hn, true, bearBody, atrNow, out stopTmp))
                    {
                        revShort = true;
                        revStop = stopTmp;
                        revTag = "R-" + htfHi.Name;
                    }
                    if (StepSweep(htfLo, 1, ll, ln, true, bullBody, atrNow, out stopTmp))
                    {
                        revLong = true;
                        revStop = stopTmp;
                        revTag = "R-" + htfLo.Name;
                    }
                }

                // ---- B. London range day: NY's first minutes sweep the London high/low, then a 5-min MSS
                if (UseLondonRange && rangeDay && !revLong && !revShort)
                {
                    int nyMinutes = (barOpenEt.Hour * 60 + barOpenEt.Minute) - ((NYStart / 100) * 60 + NYStart % 100);
                    bool earlyNY = nyMinutes >= 0 && nyMinutes < RangeSweepMinutes;
                    bool hiFresh = double.IsNaN(maxSinceLondon) || maxSinceLondon <= london.H;
                    bool loFresh = double.IsNaN(minSinceLondon) || minSinceLondon >= london.L;

                    if (StepSweep(rngHi, -1, london.H, "LH", earlyNY && hiFresh, bearBody, atrNow, out stopTmp))
                    {
                        revShort = true;
                        revStop = stopTmp;
                        revTag = "RNG-LH";
                    }
                    if (StepSweep(rngLo, 1, london.L, "LL", earlyNY && loFresh, bullBody, atrNow, out stopTmp))
                    {
                        revLong = true;
                        revStop = stopTmp;
                        revTag = "RNG-LL";
                    }
                }

                if (revLong && revShort)
                    revLong = revShort = false;

                // New York reversed against the London bias at an HTF level: the bias is finished for today
                if ((revShort && bias == 1) || (revLong && bias == -1))
                {
                    biasDead = true;
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  bias cancelled: 5-min MSS after sweep of " + revTag.Substring(revTag.IndexOf('-') + 1));
                }
            }

            // ---- Entry modules (New York window, with the bias only)
            bool goLong = false, goShort = false;
            double rawStop = double.NaN;
            string module = string.Empty;

            // While New York is sweeping an HTF high (low) and the MSS window is open, don't buy (sell) into it
            bool sweepPendingUp = htfHi.Armed && !htfHi.Done;
            bool sweepPendingDown = htfLo.Armed && !htfLo.Done;

            if (inNY && bias != 0 && !biasDead && !double.IsNaN(zone) && CurrentBar > 0
                && !(bias == 1 && sweepPendingUp) && !(bias == -1 && sweepPendingDown))
            {
                if (bias == 1)
                {
                    if (Low[0] < london.L)
                        biasDead = true;                    // London low broken: idea failed
                    else
                    {
                        // Module MID: pullback to the London midpoint, then a strong green close above the previous high
                        if (useMid)
                        {
                            if (!midTouched && Low[0] <= zone)
                            {
                                midTouched = true;
                                midExt = Low[0];
                            }
                            else if (midTouched)
                                midExt = Math.Min(midExt, Low[0]);

                            if (midTouched && bullBody && Close[0] > High[1])
                            {
                                goLong = true;
                                rawStop = midExt - StopBufferATR * atrNow;
                                module = "MID";
                            }
                        }

                        // Module EMA: up-trend, pullback (lower low) to the fast EMA, then a strong green close back above it
                        if (useEma && !goLong)
                        {
                            if (!emaTouched && Low[0] < Low[1] && Low[0] <= emaFast + EmaTouchATR * atrNow)
                            {
                                emaTouched = true;
                                emaExt = Low[0];
                            }
                            else if (emaTouched)
                                emaExt = Math.Min(emaExt, Low[0]);

                            bool trendOK = !UseTrendEma || emaFast > emaTrend;
                            bool notChasing = Close[0] - emaFast <= MaxChaseATR * atrNow;
                            if (emaTouched && bullBody && Close[0] > emaFast && Close[0] > High[1] && trendOK && notChasing)
                            {
                                goLong = true;
                                rawStop = emaExt - StopBufferATR * atrNow;
                                module = "EMA";
                            }
                        }
                    }
                }
                else
                {
                    if (High[0] > london.H)
                        biasDead = true;                    // London high broken: idea failed
                    else
                    {
                        // Module MID: rally to the London midpoint, then a strong red close below the previous low
                        if (useMid)
                        {
                            if (!midTouched && High[0] >= zone)
                            {
                                midTouched = true;
                                midExt = High[0];
                            }
                            else if (midTouched)
                                midExt = Math.Max(midExt, High[0]);

                            if (midTouched && bearBody && Close[0] < Low[1])
                            {
                                goShort = true;
                                rawStop = midExt + StopBufferATR * atrNow;
                                module = "MID";
                            }
                        }

                        // Module EMA: down-trend, rally (higher high) to the fast EMA, then a strong red close back below it
                        if (useEma && !goShort)
                        {
                            if (!emaTouched && High[0] > High[1] && High[0] >= emaFast - EmaTouchATR * atrNow)
                            {
                                emaTouched = true;
                                emaExt = High[0];
                            }
                            else if (emaTouched)
                                emaExt = Math.Max(emaExt, High[0]);

                            bool trendOK = !UseTrendEma || emaFast < emaTrend;
                            bool notChasing = emaFast - Close[0] <= MaxChaseATR * atrNow;
                            if (emaTouched && bearBody && Close[0] < emaFast && Close[0] < Low[1] && trendOK && notChasing)
                            {
                                goShort = true;
                                rawStop = emaExt + StopBufferATR * atrNow;
                                module = "EMA";
                            }
                        }
                    }
                }
            }

            // ---- Orders: a reversal (MSS) signal has priority over a bias signal
            bool mondaySkip = SkipMonday && barOpenEt.DayOfWeek == DayOfWeek.Monday;
            bool ready = !dailyLocked && !mondaySkip && CurrentBar >= BarsRequiredToTrade;
            bool flat = Position.MarketPosition == MarketPosition.Flat;

            int candDir = 0;
            double candStop = double.NaN;
            string candTag = string.Empty;
            bool candRev = false;
            if ((revLong || revShort) && TradeHtfReversal && !revTradeDone && flat)
            {
                candDir = revLong ? 1 : -1;
                candStop = revStop;
                candTag = revTag;
                candRev = true;
            }
            else if ((goLong || goShort) && !biasTradeDone && flat)
            {
                candDir = goLong ? 1 : -1;
                candStop = rawStop;
                candTag = (goLong ? "L-" : "S-") + biasType + "-" + module;
            }

            bool entered = false;
            if (candDir != 0)
            {
                double entry = Close[0];
                double dist = Math.Max(Math.Abs(entry - candStop), MinStopATR * atrNow);
                int qty = Math.Min(MaxQty, (int)Math.Floor(RiskUSD / (dist * Instrument.MasterInstrument.PointValue)));
                bool pts = TargetMode == MGCTargetMode.Points;
                double t1 = pts ? Target1Points : dist * TargetR;
                double t2 = pts ? Target2Points : dist * TargetR;
                bool split = pts && qty >= 2 && Target2Points > Target1Points;
                double avgTarget = split ? (t1 + t2) / 2.0 : t1;
                bool rrOK = !pts || avgTarget >= MinRewardRisk * dist;
                string poiName;
                double poi = NearestHtfLevel(candDir, entry, out poiName);
                bool roomOK = !UseRoomFilter || double.IsNaN(poi) || Math.Abs(poi - entry) >= t1;

                if (ready && dist <= MaxStopATR * atrNow && qty >= 1 && rrOK && roomOK)
                {
                    double stop = Instrument.MasterInstrument.RoundToTickSize(candDir == 1 ? entry - dist : entry + dist);
                    double tp1 = Instrument.MasterInstrument.RoundToTickSize(candDir == 1 ? entry + t1 : entry - t1);
                    double tp2 = Instrument.MasterInstrument.RoundToTickSize(candDir == 1 ? entry + t2 : entry - t2);
                    string legs;

                    if (split)
                    {
                        int q1 = (qty + 1) / 2, q2 = qty - q1;
                        string a = candTag + "-T1", b = candTag + "-T2";
                        SetStopLoss(a, CalculationMode.Price, stop, false);
                        SetProfitTarget(a, CalculationMode.Price, tp1);
                        SetStopLoss(b, CalculationMode.Price, stop, false);
                        SetProfitTarget(b, CalculationMode.Price, tp2);
                        if (candDir == 1)
                        {
                            EnterLong(q1, a);
                            EnterLong(q2, b);
                        }
                        else
                        {
                            EnterShort(q1, a);
                            EnterShort(q2, b);
                        }
                        runnerTag = b;
                        legs = string.Format("TP1 {0} x{1}, TP2 {2} x{3}", tp1, q1, tp2, q2);
                    }
                    else
                    {
                        SetStopLoss(candTag, CalculationMode.Price, stop, false);
                        SetProfitTarget(candTag, CalculationMode.Price, tp1);
                        if (candDir == 1)
                            EnterLong(qty, candTag);
                        else
                            EnterShort(qty, candTag);
                        runnerTag = candTag;
                        legs = string.Format("TP {0} x{1}", tp1, qty);
                    }

                    entered = true;
                    splitTrade = split;
                    tEntry = entry;
                    tRisk = dist;
                    tT1 = t1;
                    beDone = false;
                    dayTrades++;
                    if (candRev)
                        revTradeDone = true;
                    else
                        biasTradeDone = true;
                    midTouched = emaTouched = false;

                    string msg = string.Format("MGC {0} | entry ~{1} | SL {2} ({3:F1} pts) | {4} | ATR {5:F2} | bias score {6}/{7}", candTag, entry, stop, dist, legs, atrNow, biasScore, biasMaxScore);
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  " + msg);
                    if (State == State.Realtime)
                        Alert("MGCBias" + CurrentBar, Priority.High, msg, NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Gold);
                }
                else if (!(mondaySkip && mondayNoted))
                {
                    if (mondaySkip)
                        mondayNoted = true;
                    string why = mondaySkip ? "Monday (no trades)" : dailyLocked ? "daily limit reached" : CurrentBar < BarsRequiredToTrade ? "not enough bars yet"
                               : dist > MaxStopATR * atrNow ? string.Format("stop {0:F2} wider than {1:F1} ATR", dist, MaxStopATR)
                               : qty < 1 ? "size rounds to 0 contracts"
                               : !rrOK ? string.Format("stop {0:F1} pts too wide for a {1:F1}-pt target (needs {2:F1}:1)", dist, avgTarget, MinRewardRisk)
                               : string.Format("{0} only {1:F1} pts away, target 1 needs {2:F1}", poiName, Math.Abs(poi - entry), t1);
                    Draw.Text(this, "Skip" + CurrentBar, "x", 0, candDir == 1 ? Low[0] - 4 * TickSize : High[0] + 4 * TickSize, Brushes.Gray);
                    Print(barCloseEt.ToString("yyyy-MM-dd HH:mm") + " ET  skipped " + candTag + ": " + why);
                }
            }

            // An HTF reversal against an open trade closes it (unless it was just reversed by a new entry)
            if (!entered && revShort && Position.MarketPosition == MarketPosition.Long)
                ExitLong("HTF reversal");
            if (!entered && revLong && Position.MarketPosition == MarketPosition.Short)
                ExitShort("HTF reversal");

            // ---- Breakeven: the target-2 runner once target 1 is reached (points mode), or the optional R-based one
            if (!beDone && runnerTag.Length > 0 && Position.MarketPosition != MarketPosition.Flat)
            {
                bool lng = Position.MarketPosition == MarketPosition.Long;
                double trigger = splitTrade ? tT1 : UseBreakeven ? tRisk * BreakevenR : double.NaN;
                if (!double.IsNaN(trigger) && (lng ? High[0] >= tEntry + trigger : Low[0] <= tEntry - trigger))
                {
                    SetStopLoss(runnerTag, CalculationMode.Price, Position.AveragePrice, false);
                    beDone = true;
                }
            }

            // ---- Time exit at the end of London Close
            if (inFlat)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                    ExitLong("LC exit");
                else if (Position.MarketPosition == MarketPosition.Short)
                    ExitShort("LC exit");
            }

            // ---- Plots
            if ((inNY || inLC) && !double.IsNaN(zone))
            {
                LondonHigh[0] = london.H;
                LondonLow[0] = london.L;
                LondonMid[0] = zone;
            }
            EmaFast[0] = emaFast;
            EmaTrend[0] = emaTrend;
            EmaHTF[0] = EMA(HtfEmaPeriod)[0];
            if (inNY || inLC)
            {
                if (!double.IsNaN(pdH)) PDH[0] = pdH;
                if (!double.IsNaN(pdL)) PDL[0] = pdL;
                if (UsePrevWeekLevels && !double.IsNaN(pwH)) PWH[0] = pwH;
                if (UsePrevWeekLevels && !double.IsNaN(pwL)) PWL[0] = pwL;
            }

            // ---- Status panel
            if (State == State.Realtime || CurrentBar >= Count - 2)
            {
                string status = Position.MarketPosition != MarketPosition.Flat ? "IN TRADE"
                              : SkipMonday && barOpenEt.DayOfWeek == DayOfWeek.Monday ? "MONDAY - NO TRADES" : dailyLocked ? "DONE FOR TODAY"
                              : biasDead ? "BIAS CANCELLED" : inNY ? "HUNTING" : "WAITING";
                string b = (bias == 1 ? "LONG (" + biasType + ")" : bias == -1 ? "SHORT (" + biasType + ")" : "none")
                         + string.Format("  score {0}/{1}  {2}", biasScore, biasMaxScore, biasDetail);
                string trend = emaFast > emaTrend ? "up" : "down";
                string panel = string.Format("MGC Session Bias: {0}\nBias {1}   Entry {2}\nAsia {3} - {4}\nLondon {5} - {6}   mid {7}\nEMA{8} {9:F1}  EMA{10} {11:F1}  trend {12}\nPDH {13}  PDL {14}  PWH {15}  PWL {16}\nToday P&L ${17:N0}   Trades {18}   ATR {19:F2}",
                    status, b, EntryMode, asia.L, asia.H, london.L, london.H, zone, EmaPeriod, emaFast, TrendEmaPeriod, emaTrend, trend, pdH, pdL, pwH, pwL, dayPnL, dayTrades, atrNow);
                Draw.TextFixed(this, "MGCBiasStatus", panel, TextPosition.TopRight);
            }
        }

        #region Plots
        [Browsable(false)]
        [XmlIgnore]
        public Series<double> LondonHigh { get { return Values[0]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> LondonLow { get { return Values[1]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> LondonMid { get { return Values[2]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> EmaFast { get { return Values[3]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> EmaTrend { get { return Values[4]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> EmaHTF { get { return Values[5]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> PDH { get { return Values[6]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> PDL { get { return Values[7]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> PWH { get { return Values[8]; } }

        [Browsable(false)]
        [XmlIgnore]
        public Series<double> PWL { get { return Values[9]; } }
        #endregion

        #region Properties
        // 1. Sessions (New York time, HHMM) - copy these from your session indicator
        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia start (HHMM ET)", Order = 1, GroupName = "1. Sessions (New York time)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia end (HHMM ET)", Order = 2, GroupName = "1. Sessions (New York time)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London start (HHMM ET)", Order = 3, GroupName = "1. Sessions (New York time)")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London end (HHMM ET)", Order = 4, GroupName = "1. Sessions (New York time)")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York start (HHMM ET)", Order = 5, GroupName = "1. Sessions (New York time)")]
        public int NYStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York end (HHMM ET)", Order = 6, GroupName = "1. Sessions (New York time)")]
        public int NYEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close start (HHMM ET)", Order = 7, GroupName = "1. Sessions (New York time)")]
        public int LCStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London Close end = flat (HHMM ET)", Order = 8, GroupName = "1. Sessions (New York time)")]
        public int LCEnd { get; set; }

        // 2. Bias
        [NinjaScriptProperty]
        [Display(Name = "Bias model", Order = 1, GroupName = "2. Bias")]
        public MGCBiasModel BiasModel { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Min sweep beyond Asia level ($)", Order = 2, GroupName = "2. Bias")]
        public double SweepMin { get; set; }

        [NinjaScriptProperty][Range(0, 4)]
        [Display(Name = "Min confirmations (0-4)", Description = "How many of the enabled confirmations must agree with the London direction.", Order = 3, GroupName = "2. Bias")]
        public int MinConfirmations { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Confirm: midnight open", Order = 4, GroupName = "2. Bias")]
        public bool UseMidnightOpen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Confirm: day (18:00) open", Order = 5, GroupName = "2. Bias")]
        public bool UseDayOpen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Confirm: higher-timeframe EMA", Order = 6, GroupName = "2. Bias")]
        public bool UseHtfEma { get; set; }

        [NinjaScriptProperty][Range(10, int.MaxValue)]
        [Display(Name = "Higher-timeframe EMA period (5-min bars)", Order = 7, GroupName = "2. Bias")]
        public int HtfEmaPeriod { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Confirm: previous day", Order = 8, GroupName = "2. Bias")]
        public bool UsePrevDay { get; set; }

        // 3. Entry
        [NinjaScriptProperty]
        [Display(Name = "Entry mode", Order = 1, GroupName = "3. Entry")]
        public MGCEntryMode EntryMode { get; set; }

        [NinjaScriptProperty][Range(2, int.MaxValue)]
        [Display(Name = "Fast EMA period", Order = 2, GroupName = "3. Entry")]
        public int EmaPeriod { get; set; }

        [NinjaScriptProperty][Range(2, int.MaxValue)]
        [Display(Name = "Trend EMA period", Order = 3, GroupName = "3. Entry")]
        public int TrendEmaPeriod { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require trend (fast EMA vs trend EMA)", Order = 4, GroupName = "3. Entry")]
        public bool UseTrendEma { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "EMA touch tolerance (ATR)", Order = 5, GroupName = "3. Entry")]
        public double EmaTouchATR { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Max entry distance from EMA (ATR)", Order = 6, GroupName = "3. Entry")]
        public double MaxChaseATR { get; set; }

        [NinjaScriptProperty][Range(0, 100)]
        [Display(Name = "Signal candle min body (% of range)", Order = 7, GroupName = "3. Entry")]
        public double MinBodyPct { get; set; }

        // 4. Higher-timeframe levels
        [NinjaScriptProperty]
        [Display(Name = "Use previous week high / low", Order = 1, GroupName = "4. Higher-timeframe levels")]
        public bool UsePrevWeekLevels { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Room filter: skip if an HTF level is closer than target 1", Order = 2, GroupName = "4. Higher-timeframe levels")]
        public bool UseRoomFilter { get; set; }


        [NinjaScriptProperty]
        [Display(Name = "NY reversal (sweep + 5-min MSS): cancel bias + close trade", Order = 4, GroupName = "4. Higher-timeframe levels")]
        public bool UseHtfReversal { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "NY reversal (sweep + 5-min MSS): trade it", Order = 5, GroupName = "4. Higher-timeframe levels")]
        public bool TradeHtfReversal { get; set; }

        [NinjaScriptProperty][Range(1, 10)]
        [Display(Name = "MSS swing strength (bars each side)", Order = 6, GroupName = "4. Higher-timeframe levels")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "MSS must happen within N bars of the sweep", Order = 7, GroupName = "4. Higher-timeframe levels")]
        public int MssMaxBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "London range day: trade NY-open sweep of London high/low + MSS", Order = 8, GroupName = "4. Higher-timeframe levels")]
        public bool UseLondonRange { get; set; }

        [NinjaScriptProperty][Range(5, 180)]
        [Display(Name = "London range: sweep must happen in the first N minutes of NY", Order = 9, GroupName = "4. Higher-timeframe levels")]
        public int RangeSweepMinutes { get; set; }

        // 5. Stops and targets
        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "ATR period", Order = 1, GroupName = "5. Stops and targets")]
        public int AtrPeriod { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Stop buffer beyond pullback (ATR)", Order = 2, GroupName = "5. Stops and targets")]
        public double StopBufferATR { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Min stop (ATR)", Order = 3, GroupName = "5. Stops and targets")]
        public double MinStopATR { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Max stop (ATR), skip if wider", Order = 4, GroupName = "5. Stops and targets")]
        public double MaxStopATR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target mode", Order = 5, GroupName = "5. Stops and targets")]
        public MGCTargetMode TargetMode { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target 1 (points) - half off", Order = 6, GroupName = "5. Stops and targets")]
        public double Target1Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target 2 (points) - runner, stop to breakeven after target 1", Order = 7, GroupName = "5. Stops and targets")]
        public double Target2Points { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Min reward:risk (average target vs stop)", Order = 8, GroupName = "5. Stops and targets")]
        public double MinRewardRisk { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target in R mode (R multiple)", Order = 9, GroupName = "5. Stops and targets")]
        public double TargetR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "R mode: move stop to breakeven", Order = 10, GroupName = "5. Stops and targets")]
        public bool UseBreakeven { get; set; }

        [NinjaScriptProperty][Range(0.25, double.MaxValue)]
        [Display(Name = "R mode: ...when price reaches (R)", Order = 11, GroupName = "5. Stops and targets")]
        public double BreakevenR { get; set; }

        // 6. Risk (prop firm)
        [NinjaScriptProperty][Range(10, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 1, GroupName = "6. Risk (prop firm)")]
        public double RiskUSD { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "6. Risk (prop firm)")]
        public int MaxQty { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", Order = 3, GroupName = "6. Risk (prop firm)")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop for the day after a winning trade", Order = 4, GroupName = "6. Risk (prop firm)")]
        public bool StopAfterWin { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Daily loss limit (R)", Order = 5, GroupName = "6. Risk (prop firm)")]
        public double DailyLossR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on Monday", Order = 6, GroupName = "6. Risk (prop firm)")]
        public bool SkipMonday { get; set; }

        // 7. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw session boxes", Order = 1, GroupName = "7. Visuals")]
        public bool DrawBoxes { get; set; }
        #endregion
    }
}
