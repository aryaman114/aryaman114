// ICT Candle Range Theory (CRT) bot for COMEX Gold - MGC (micro) / GC (full size)
// NinjaTrader 8 strategy (NinjaScript / C#). Port of crt_gold_bot.pine.
//
//  Chart        : 5-MINUTE MGC or GC chart (a 15-minute series is added automatically; 1/3/15-minute charts also work)
//  Range candle : the 4H candle that opens at 2:00 AM New York time (02:00-06:00 NY)
//  Entry TF     : 15m MSS + 15m breaker / FVG
//  Entry window : CLASSIC CRT (default): C2 = 06-10 4H candle must sweep the range high/low and CLOSE back inside,
//                 then setups 10:00-13:00 in C3 (10-14), flat at 14:00. Off = old model: setups 06-10, flat at 12:00
//  Buy  model   : range LOW  swept -> entry-TF candle CLOSES above last swing high (MSS)
//                 -> limit buy at the BULLISH BREAKER (low L -> high H -> lower low -> close above H; breaker = L->H leg, body to body)
//  Sell model   : range HIGH swept -> entry-TF candle CLOSES below last swing low (MSS)
//                 -> limit sell at the BEARISH BREAKER (high H -> low L -> higher high -> close below L; breaker = H->L leg, body to body)
//  MSS filter   : a swing inside a mother candle is internal - the MSS must close beyond the mother candle's high / low
//  Breaker leg  : sell = RED candles of the H->L leg only, buy = GREEN candles of the L->H leg only (body to body)
//                 must be continuous - an opposite candle inside the leg must be completely inside the previous candle
//  Entry level  : 50% of the breaker (or FVG)
//  Zone choice  : breaker present -> breaker (15m FVG ignored) | no breaker -> 15m FVG | neither -> no trade
//  Stop loss    : 4H sweep candle (06:00-10:00 NY) LOW for buys / HIGH for sells (+ optional buffer)
//  TP1          : range midpoint (50%), stop stays at the original SL (no breakeven)
//  TP2          : opposite side of the range (50%)
//  News filter  : flat from 2 min before to 2 min after each news time you enter (on/off setting)
//  Time exit    : everything flat at 12:00 PM NY
//  Max trades   : 1 per day
//
//  Orders go straight to the account selected in NinjaTrader (Tradovate / Rithmic / prop firm). No webhook needed.
//  Stop loss and targets are real bracket orders (SetStopLoss / SetProfitTarget per entry signal).

#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Media;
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
    public class CRTGoldBot : Strategy
    {
        // series index: 0 = 5m (primary chart), 1 = 15m (added)
        private const int S5  = 0;
        private const int S15 = 1;

        private TimeZoneInfo nyTz;
        private bool         settingsOK = true;
        private bool         chartOK    = true;

        // ── CRT range ──
        private double   rHi = double.NaN, rLo = double.NaN;
        private DateTime rStartOpen;            // local open time of the first range bar
        private bool     sawRangeStart;
        private bool     rangeLocked;
        private const int entryTF = 15;            // MSS, breaker and FVG always on 15m
        private string   dayKey  = "";

        // ── day state ──
        private bool     tradedToday, sweptHi, sweptLo, huntNow, inWindow;
        private bool     prevInRange, prevInWindow, prevC2Win;
        private int      crtDir;                 // classic CRT: 1 = buy (C2 swept low, closed inside), -1 = sell, 0 = no setup
        private double   c4Hi = double.NaN, c4Lo = double.NaN;   // 4H sweep candle high / low so far
        private DateTime c4HiTime, c4LoTime;                       // local close time of the 5m bar that made it
        private double   c4LoBarHigh = double.NaN;                 // high of the candle that made the sweep low (label position for buys)

        // ── confirmed swings per series (price / bar index / close time) ──
        private readonly List<double>[]   phP = { new List<double>(),   new List<double>() };
        private readonly List<int>[]      phB = { new List<int>(),      new List<int>() };
        private readonly List<DateTime>[] phT = { new List<DateTime>(), new List<DateTime>() };
        private readonly List<double>[]   plP = { new List<double>(),   new List<double>() };
        private readonly List<int>[]      plB = { new List<int>(),      new List<int>() };
        private readonly List<DateTime>[] plT = { new List<DateTime>(), new List<DateTime>() };
        private DateTime usedPHTime = DateTime.MinValue, usedPLTime = DateTime.MinValue;
        private int      swHBar = -1, swLBar = -1;     // swing used by the current setup
        private DateTime swHTime, swLTime;

        // ── news windows (local chart time) ──
        private readonly List<DateTime> newsStart = new List<DateTime>();
        private readonly List<DateTime> newsEnd   = new List<DateTime>();
        private bool     newsNow, newsBlock;

        // ── filters (computed on the 5m series) ──
        private double priorOpen = double.NaN, priorClose = double.NaN, dayOpen = double.NaN;

        // ── trade state ──
        private int    tDir;                    // 1 long, -1 short, 0 none
        private bool   pending;                 // limit entry waiting for fill
        private bool   tp1Done;
        private double tEntry = double.NaN, tSL = double.NaN, tTP1 = double.NaN, tTP2 = double.NaN;
        private int    tQ1, tQ2;
        private int    placedBar = -1;
        private Order  l1Order, l2Order;

        // ── drawings ──
        private string   bbTag = "", fvTag = "";
        private DateTime bbStart, fvStart;
        private double   bbTop, bbBot, fvTop, fvBot;
        private Brush    bbBrush = Brushes.Lime;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description                  = "ICT CRT gold bot: 2 AM NY 4H range, sweep + MSS, breaker / FVG entry, TP1 mid / TP2 opposite side.";
                Name                         = "CRTGoldBot";
                Calculate                    = Calculate.OnBarClose;
                EntriesPerDirection          = 2;
                EntryHandling                = EntryHandling.UniqueEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds    = 30;
                IsFillLimitOnTouch           = false;
                MaximumBarsLookBack          = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution          = OrderFillResolution.Standard;
                Slippage                     = 1;
                StartBehavior                = StartBehavior.WaitUntilFlat;
                TimeInForce                  = TimeInForce.Gtc;
                TraceOrders                  = false;
                RealtimeErrorHandling        = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling           = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade          = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                RangeStartHour    = 2;
                WindowEndHour     = 10;
                FlatHour          = 12;
                ClassicCRT        = true;
                ClassicWindowEnd  = 13;
                ClassicFlatHour   = 14;

                EntryAtMarket     = false;
                EntryAt50         = true;
                BreakerBody       = true;
                SwingStrength     = 2;
                SwingLeft         = 2;
                NeedInside        = true;
                UseMotherCandle   = true;
                BreakerContinuous = true;
                FvgFallback       = true;

                Contracts         = 2;
                Tp1Percent        = 50;
                SlBufferTicks     = 0;
                PastMidFullToTP2  = false;
                MinRR             = 0;
                MaxSlPoints       = 0;
                BreakevenAfterTP1 = false;
                CancelAtWindowEnd = false;

                UseBias           = false;
                BiasPriceVsOpen   = false;
                UseSizeFilter     = false;
                MinRangePoints    = 3;
                MaxRangePoints    = 30;
                UseNewsTime       = true;
                NewsMinutesBefore = 2;
                NewsMinutesAfter  = 2;
                NewsTimes         = "";
                UseNewsBlock      = false;
                NewsDates         = "";
                UseDowFilter      = false;
                TradeMon = TradeTue = TradeWed = TradeThu = TradeFri = true;

                ShowMarks         = true;
                BoxOpacity        = 15;
                LabelOpacity      = 40;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 15);
            }
            else if (State == State.DataLoaded)
            {
                nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");   // handles EST/EDT

                settingsOK = ClassicCRT
                    ? RangeStartHour + 8 < ClassicWindowEnd && ClassicWindowEnd <= ClassicFlatHour
                    : RangeStartHour + 4 < WindowEndHour && WindowEndHour <= FlatHour;
                if (!settingsOK)
                    Print(ClassicCRT ? "CRTGoldBot: classic times must satisfy range start + 8 < entries-until hour <= close-all hour."
                                     : "CRTGoldBot: time settings must satisfy range start + 4 < window end <= flat hour.");

                // News times "YYYY-MM-DD HH:MM" (New York) -> local windows
                newsStart.Clear(); newsEnd.Clear();
                if (!string.IsNullOrEmpty(NewsTimes))
                {
                    foreach (string raw in NewsTimes.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        DateTime ny;
                        if (DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out ny))
                        {
                            DateTime local = TimeZoneInfo.ConvertTime(ny, nyTz, Core.Globals.GeneralOptions.TimeZoneInfo);
                            newsStart.Add(local.AddMinutes(-NewsMinutesBefore));
                            newsEnd.Add(local.AddMinutes(NewsMinutesAfter));
                        }
                        else
                            Print("CRTGoldBot: could not read news time '" + raw.Trim() + "' (use YYYY-MM-DD HH:MM)");
                    }
                }

                chartOK = BarsArray[0].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && 15 % BarsArray[0].BarsPeriod.Value == 0;
                if (!chartOK)
                    Print("CRTGoldBot: run this strategy on a 5-minute chart (1, 3 or 15 minutes also work).");
            }
        }

        // ───────────────────────────── helpers ─────────────────────────────
        private DateTime ToNy(DateTime local)
        {
            return TimeZoneInfo.ConvertTime(local, Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private string Px(double p)
        {
            return double.IsNaN(p) ? "-" : Instrument.MasterInstrument.FormatPrice(p);
        }

        private double Rt(double p)
        {
            return Instrument.MasterInstrument.RoundToTickSize(p);
        }

        private bool IsUp(int s, int ago)   { return Closes[s][ago] > Opens[s][ago]; }
        private bool IsDown(int s, int ago) { return Closes[s][ago] < Opens[s][ago]; }

        private static bool IsLive(Order o)
        {
            return o != null && (o.OrderState == OrderState.Working || o.OrderState == OrderState.Accepted
                                 || o.OrderState == OrderState.Submitted || o.OrderState == OrderState.ChangePending
                                 || o.OrderState == OrderState.PartFilled);
        }

        private void CancelEntries()
        {
            if (IsLive(l1Order)) CancelOrder(l1Order);
            if (IsLive(l2Order)) CancelOrder(l2Order);
        }

        // ───────────────────────────── main loop ─────────────────────────────
        protected override void OnBarUpdate()
        {
            if (!settingsOK || !chartOK)
                return;
            if (CurrentBars[S5] < BarsRequiredToTrade || CurrentBars[S15] < BarsRequiredToTrade)
                return;

            if (BarsInProgress == S5)
                OnFiveMinuteBar();

            UpdateSwings(BarsInProgress);

            if (BarsInProgress == S15)
                CheckMss(S15);
        }

        // Swing high / low: SwingLeft candles before it and SwingStrength candles after it (confirmed SwingStrength candles later)
        private void UpdateSwings(int s)
        {
            int L = SwingStrength, Lb = SwingLeft;
            if (CurrentBars[s] < L + Lb)
                return;

            double pH = Highs[s][L], pL = Lows[s][L];
            bool isPH = true, isPL = true;
            for (int i = 0; i <= L + Lb; i++)
            {
                if (i == L) continue;
                if (Highs[s][i] >= pH) isPH = false;
                if (Lows[s][i]  <= pL) isPL = false;
            }
            if (isPH) AddSwing(phP[s], phB[s], phT[s], pH, CurrentBars[s] - L, Times[s][L]);
            if (isPL) AddSwing(plP[s], plB[s], plT[s], pL, CurrentBars[s] - L, Times[s][L]);
        }

        private static void AddSwing(List<double> p, List<int> b, List<DateTime> t, double price, int bar, DateTime time)
        {
            p.Add(price); b.Add(bar); t.Add(time);
            if (p.Count > 100) { p.RemoveAt(0); b.RemoveAt(0); t.RemoveAt(0); }
        }

        // Mother candle: the earliest of the previous 20 candles whose high-low contains every candle from it up to kAgo.
        // Returns kAgo itself if there is none.
        private int MotherAgo(int s, int kAgo)
        {
            int best = kAgo;
            for (int mAgo = kAgo + 1; mAgo <= kAgo + 20 && mAgo <= CurrentBars[s]; mAgo++)
            {
                bool contains = true;
                for (int j = kAgo; j < mAgo; j++)
                {
                    if (Highs[s][j] > Highs[s][mAgo] || Lows[s][j] < Lows[s][mAgo]) { contains = false; break; }
                }
                if (contains) best = mAgo;
            }
            return best;
        }

        // Latest confirmed swing whose candle closed before 'before' (= before the candle holding the sweep extreme)
        private static int SwingBefore(List<DateTime> t, DateTime before)
        {
            for (int i = t.Count - 1; i >= 0; i--)
                if (t[i] < before) return i;
            return -1;
        }

        private void OnFiveMinuteBar()
        {
            DateTime closeNy = ToNy(Time[0]);
            DateTime openNy  = closeNy.AddMinutes(-BarsPeriod.Value);
            int      h       = openNy.Hour;

            bool inRange  = h >= RangeStartHour && h < RangeStartHour + 4;
            bool baseWin  = h >= RangeStartHour + 4 && h < WindowEndHour;                  // old model entry window (06-10)
            bool c2Win    = h >= RangeStartHour + 4 && h < RangeStartHour + 8;             // C2 = 4H sweep candle (06-10)
            inWindow      = ClassicCRT ? (h >= RangeStartHour + 8 && h < ClassicWindowEnd) : baseWin;   // window for new setups
            bool trackWin = ClassicCRT ? c2Win : baseWin;                                  // window where the sweep candle is tracked
            int  flatHour = ClassicCRT ? ClassicFlatHour : FlatHour;
            bool flatTime = closeNy.Hour >= flatHour && closeNy.Hour < 18;

            // ── news windows: this bar or the next bar touches a window -> no position ──
            DateTime barOpen  = Time[0].AddMinutes(-BarsPeriod.Value);
            DateTime nextEnd  = Time[0].AddMinutes(BarsPeriod.Value);
            bool     newsNext = false;
            newsNow = false;
            if (UseNewsTime)
            {
                for (int k = 0; k < newsStart.Count; k++)
                {
                    if (barOpen < newsEnd[k] && Time[0] > newsStart[k]) newsNow  = true;
                    if (Time[0] < newsEnd[k] && nextEnd > newsStart[k]) newsNext = true;
                }
            }
            newsBlock = newsNow || newsNext;
            if (ShowMarks && newsNow)
                BackBrushes[0] = new SolidColorBrush(Color.FromArgb(60, 128, 0, 128));

            // ── CRT range 2-6 AM ──
            if (inRange && !prevInRange)
            {
                rHi = High[0]; rLo = Low[0];
                rStartOpen    = Time[0].AddMinutes(-BarsPeriod.Value);
                sawRangeStart = openNy.Minute == 0;
                dayKey        = openNy.ToString("yyyyMMdd");
                rangeLocked   = false;
                tradedToday   = false;
                sweptHi = sweptLo = false;
                crtDir  = 0;
                c4Hi = c4Lo = double.NaN;
            }
            else if (inRange && !double.IsNaN(rHi))
            {
                rHi = Math.Max(rHi, High[0]);
                rLo = Math.Min(rLo, Low[0]);
            }

            // Lock range when the range candle closes
            if (!inRange && prevInRange && !double.IsNaN(rHi) && sawRangeStart)
            {
                rangeLocked = true;
            }

            double mid = (rHi + rLo) / 2;

            // ── 4H sweep candle (06:00-10:00) high / low ──
            if (trackWin && !prevInWindow)
            {
                c4Hi = High[0]; c4Lo = Low[0];
                c4HiTime = c4LoTime = Time[0];
                c4LoBarHigh = High[0];
            }
            else if (trackWin && !double.IsNaN(c4Hi))
            {
                if (High[0] > c4Hi) { c4Hi = High[0]; c4HiTime = Time[0]; }
                if (Low[0]  < c4Lo) { c4Lo = Low[0];  c4LoTime = Time[0]; c4LoBarHigh = High[0]; }
            }

            bool inPos = Position.MarketPosition != MarketPosition.Flat;

            // ── pending limit entry ──
            if (pending)
            {
                if (inPos)
                {
                    pending     = false;
                    tradedToday = true;
                }
                else
                {
                    double runLvl = tQ1 > 0 ? tTP1 : tTP2;
                    bool   ran    = tDir == 1 ? High[0] >= runLvl : Low[0] <= runLvl;
                    bool   broke  = tDir == 1 ? Low[0] <= tSL : High[0] >= tSL;
                    if (flatTime || ran || broke || newsBlock || (CancelAtWindowEnd && !inWindow))
                    {
                        CancelEntries();
                        pending = false;
                        tDir    = 0;
                        DrawZones(Time[0], true);
                    }
                    else
                        DrawZones(Time[0], false);
                }
            }
            // any half-filled entry still working at the close-all time / before news is cancelled
            if ((flatTime || newsBlock) && (IsLive(l1Order) || IsLive(l2Order)) && !pending)
                CancelEntries();

            // ── classic CRT: at the close of C2 (10:00) check sweep + close back inside the range ──
            if (ClassicCRT && prevC2Win && !c2Win && rangeLocked && !double.IsNaN(c4Hi))
            {
                bool upSw   = c4Hi > rHi;
                bool dnSw   = c4Lo < rLo;
                bool backIn = Close[1] > rLo && Close[1] < rHi;
                crtDir  = backIn && dnSw && !upSw ? 1 : backIn && upSw && !dnSw ? -1 : 0;
                sweptLo = crtDir == 1;
                sweptHi = crtDir == -1;
                if (crtDir != 0 && ShowMarks)
                {
                    if (crtDir == 1) Draw.TriangleUp(this, "crtSwL" + dayKey, false, c4LoTime, c4Lo - 4 * TickSize, Brushes.Lime);
                    else             Draw.TriangleDown(this, "crtSwH" + dayKey, false, c4HiTime, c4Hi + 4 * TickSize, Brushes.Red);
                }
                Print(string.Format("CRTGoldBot {0:yyyy-MM-dd}: C2 {1}", openNy,
                      crtDir == 1 ? "swept LOW and closed inside -> BUY setup" : crtDir == -1 ? "swept HIGH and closed inside -> SELL setup"
                      : "no valid CRT (no sweep / both sides / closed outside)"));
            }
            // ── classic CRT: C3 trading beyond C2's extreme before the entry kills the setup ──
            if (ClassicCRT && crtDir != 0 && inWindow && !tradedToday && !inPos && !pending
                && ((crtDir == 1 && Low[0] < c4Lo) || (crtDir == -1 && High[0] > c4Hi)))
            {
                crtDir = 0; sweptLo = sweptHi = false;
            }

            // ── sweeps ──
            huntNow = rangeLocked && inWindow && !tradedToday && !inPos && !pending && (!ClassicCRT || crtDir != 0);
            if (!ClassicCRT && huntNow && High[0] > rHi)
            {
                if (!sweptHi && ShowMarks)
                    Draw.TriangleDown(this, "crtSwH" + dayKey, false, Time[0], High[0] + 4 * TickSize, Brushes.Red);
                sweptHi = true;
            }
            if (!ClassicCRT && huntNow && Low[0] < rLo)
            {
                if (!sweptLo && ShowMarks)
                    Draw.TriangleUp(this, "crtSwL" + dayKey, false, Time[0], Low[0] - 4 * TickSize, Brushes.Lime);
                sweptLo = true;
            }

            // ── filter inputs ──
            priorOpen  = PriorDayOHLC().PriorOpen[0];
            priorClose = PriorDayOHLC().PriorClose[0];
            dayOpen    = CurrentDayOHL().CurrentOpen[0];

            // ── time exit 12 PM ──
            if (inPos && flatTime)
            {
                if (Position.MarketPosition == MarketPosition.Long)  ExitLong("Time exit");
                if (Position.MarketPosition == MarketPosition.Short) ExitShort("Time exit");
            }
            // ── news exit: flat before the news window ──
            else if (inPos && newsBlock)
            {
                if (Position.MarketPosition == MarketPosition.Long)  ExitLong("News exit");
                if (Position.MarketPosition == MarketPosition.Short) ExitShort("News exit");
            }

            // ── trade finished ──
            if (tDir != 0 && !inPos && !pending && CurrentBars[S5] > placedBar + 1)
                tDir = 0;

            // ── visuals ──
            bool showRange = inRange || (rangeLocked && h >= RangeStartHour && h < flatHour);
            if (ShowMarks && showRange && !double.IsNaN(rHi))
            {
                Draw.Line(this, "crtRH" + dayKey, false, rStartOpen, rHi, Time[0], rHi, Brushes.Teal, DashStyleHelper.Solid, 2);
                Draw.Line(this, "crtRL" + dayKey, false, rStartOpen, rLo, Time[0], rLo, Brushes.Teal, DashStyleHelper.Solid, 2);
                if (rangeLocked)
                    Draw.Line(this, "crtRM" + dayKey, false, rStartOpen, mid, Time[0], mid, Brushes.Gray, DashStyleHelper.Dot, 1);
            }
            DrawPanel(inRange, inPos);

            prevInRange  = inRange;
            prevInWindow = trackWin;
            prevC2Win    = c2Win;
        }

        // ───────────────────────────── MSS + entry ─────────────────────────────
        private void CheckMss(int s)
        {
            if (!huntNow || !rangeLocked)
                return;

            int      tf     = entryTF;
            DateTime openNy = ToNy(Times[s][0]).AddMinutes(-tf);
            int hs = ClassicCRT ? RangeStartHour + 8 : RangeStartHour + 4;
            int he = ClassicCRT ? ClassicWindowEnd : WindowEndHour;
            if (openNy.Hour < hs || openNy.Hour >= he)
                return;

            double c        = Closes[s][0];
            bool   insideOK = !NeedInside || (c > rLo && c < rHi);
            string tfTxt    = tf + "m";

            // The swing to break is the swing the move came FROM before it swept the range:
            //   buy : last swing high before the candle that made the sweep low
            //   sell: last swing low  before the candle that made the sweep high
            int      ih   = SwingBefore(phT[s], c4LoTime);
            int      il   = SwingBefore(plT[s], c4HiTime);
            double   swH  = ih >= 0 ? phP[s][ih] : double.NaN;
            double   swL  = il >= 0 ? plP[s][il] : double.NaN;
            DateTime swHT = ih >= 0 ? phT[s][ih] : DateTime.MinValue;
            DateTime swLT = il >= 0 ? plT[s][il] : DateTime.MinValue;
            swHBar  = ih >= 0 ? phB[s][ih] : -1;
            swLBar  = il >= 0 ? plB[s][il] : -1;
            // Inside-bar filter: a swing inside a mother candle is internal -> the level to break is the mother candle's high / low
            if (UseMotherCandle)
            {
                if (ih >= 0 && CurrentBars[s] - swHBar <= 230)
                {
                    int k = CurrentBars[s] - swHBar, m = MotherAgo(s, k);
                    if (m != k) { swH = Highs[s][m]; swHT = Times[s][m]; swHBar = CurrentBars[s] - m; }
                }
                if (il >= 0 && CurrentBars[s] - swLBar <= 230)
                {
                    int k = CurrentBars[s] - swLBar, m = MotherAgo(s, k);
                    if (m != k) { swL = Lows[s][m]; swLT = Times[s][m]; swLBar = CurrentBars[s] - m; }
                }
            }
            swHTime = swHT;
            swLTime = swLT;

            bool mssLong  = sweptLo && ih >= 0 && swHT > rStartOpen && swHT != usedPHTime && c > swH && insideOK;
            bool mssShort = sweptHi && il >= 0 && swLT > rStartOpen && swLT != usedPLTime && c < swL && insideOK;

            if (mssLong)
            {
                usedPHTime = swHT;
                if (ShowMarks)
                {
                    Draw.Line(this, "crtMssL" + dayKey + CurrentBars[s], false, swHT, swH, Times[s][0], swH,
                              Brushes.Lime, DashStyleHelper.Dash, 1);
                    DateTime midT = swHT.AddTicks((Times[s][0] - swHT).Ticks / 2);
                    Draw.Text(this, "crtMssLt" + dayKey + CurrentBars[s], false, "MSS ▲ " + tfTxt, midT, swH + 6 * TickSize, 0,
                              Brushes.Lime, new SimpleFont("Arial", 10), TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
                }
            }
            if (mssShort)
            {
                usedPLTime = swLT;
                if (ShowMarks)
                {
                    Draw.Line(this, "crtMssS" + dayKey + CurrentBars[s], false, swLT, swL, Times[s][0], swL,
                              Brushes.Red, DashStyleHelper.Dash, 1);
                    DateTime midT = swLT.AddTicks((Times[s][0] - swLT).Ticks / 2);
                    Draw.Text(this, "crtMssSt" + dayKey + CurrentBars[s], false, "MSS ▼ " + tfTxt, midT, swL - 6 * TickSize, 0,
                              Brushes.Red, new SimpleFont("Arial", 10), TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
                }
            }

            // filters
            double rangeSize   = rHi - rLo;
            bool   biasLongOK  = !UseBias || (BiasPriceVsOpen ? c > dayOpen : priorClose > priorOpen);
            bool   biasShortOK = !UseBias || (BiasPriceVsOpen ? c < dayOpen : priorClose < priorOpen);
            bool   sizeOK      = !UseSizeFilter || (rangeSize >= MinRangePoints && rangeSize <= MaxRangePoints);
            DateTime nowNy     = ToNy(Times[s][0]);
            bool   newsOK      = !UseNewsBlock || NewsDates == null || !NewsDates.Contains(nowNy.ToString("yyyy-MM-dd"));
            DayOfWeek d        = nowNy.DayOfWeek;
            bool   dowOK       = !UseDowFilter || (d == DayOfWeek.Monday && TradeMon) || (d == DayOfWeek.Tuesday && TradeTue)
                                 || (d == DayOfWeek.Wednesday && TradeWed) || (d == DayOfWeek.Thursday && TradeThu)
                                 || (d == DayOfWeek.Friday && TradeFri);
            bool   commonOK    = sizeOK && newsOK && dowOK;

            bool goLong  = mssLong && !mssShort && biasLongOK && commonOK && !newsBlock;
            bool goShort = mssShort && !mssLong && biasShortOK && commonOK && !newsBlock;

            if (goLong || goShort)
                PlaceSetup(s, goLong ? 1 : -1, tfTxt);
        }

        private void PlaceSetup(int s, int dir, string tfTxt)
        {
            bool   bull = dir == 1;
            double c    = Closes[s][0];
            double mid  = (rHi + rLo) / 2;
            double sl   = Rt(bull ? c4Lo - SlBufferTicks * TickSize : c4Hi + SlBufferTicks * TickSize);   // 4H sweep candle low / high
            double e    = double.NaN;

            bool   hasBB = false, hasFvg = false;
            double bTop = double.NaN, bBot = double.NaN, fTop = double.NaN, fBot = double.NaN;
            int    bStartAgo = -1, fAgo = -1;
            string zSrc = "breaker";

            if (!EntryAtMarket)
            {
                // Breaker structure (buy):  low L -> high H -> lower low (sweep) -> close above H (MSS)
                //   breaker = the whole L -> H leg, body to body
                // Breaker structure (sell): high H -> low L -> higher high (sweep) -> close below L (MSS)
                //   breaker = the whole H -> L leg, body to body
                int    hBar = bull ? swHBar : swLBar;                                       // swing broken by the MSS
                int    ai   = bull ? SwingBefore(plT[s], swHTime) : SwingBefore(phT[s], swLTime);   // swing before it
                int    aBar = ai >= 0 ? (bull ? plB[s][ai] : phB[s][ai]) : -1;
                double p0   = ai >= 0 ? (bull ? plP[s][ai] : phP[s][ai]) : double.NaN;
                bool   lowerLowOK = ai >= 0 && (bull ? c4Lo < p0 : c4Hi > p0);
                int    aAgo = CurrentBars[s] - aBar;
                int    hAgo = CurrentBars[s] - hBar;
                // Breaker = only the breaker-colour candles of the leg (sell: RED candles of H->L, buy: GREEN candles of L->H).
                // Opposite-colour candles at the start / end of the leg (e.g. the big rally candle that made the swing) are left out.
                bool legOK = aBar >= 0 && hBar > aBar && aAgo <= 250;
                int  i0 = aAgo, i1 = hAgo;                          // i0 = oldest, i1 = newest (bars ago)
                if (legOK)
                {
                    while (i0 >= i1 && !(bull ? IsUp(s, i0) : IsDown(s, i0))) i0--;
                    while (i1 <= i0 && !(bull ? IsUp(s, i1) : IsDown(s, i1))) i1++;
                    legOK = i0 >= i1;
                }
                // Continuous leg: an opposite-colour candle inside the leg must sit completely inside the previous candle
                bool contOK = true;
                if (BreakerContinuous && legOK)
                {
                    for (int i = i0 - 1; i >= i1; i--)          // i+1 = previous (older) candle
                    {
                        bool against = bull ? Closes[s][i] <= Opens[s][i] : Closes[s][i] >= Opens[s][i];
                        if (against && (Highs[s][i] > Highs[s][i + 1] || Lows[s][i] < Lows[s][i + 1]))
                        {
                            contOK = false;
                            Print(string.Format("CRTGoldBot {0}: breaker leg not continuous (candle {1}) - breaker ignored", Times[s][0], Times[s][i]));
                            break;
                        }
                    }
                }
                if (legOK && lowerLowOK && contOK)
                {
                    hasBB     = true;
                    bStartAgo = i0;
                    bTop      = double.MinValue;
                    bBot      = double.MaxValue;
                    for (int i = i1; i <= i0; i++)
                    {
                        if (!(bull ? IsUp(s, i) : IsDown(s, i))) continue;     // only breaker-colour candles
                        double cTop = BreakerBody ? Math.Max(Opens[s][i], Closes[s][i]) : Highs[s][i];
                        double cBot = BreakerBody ? Math.Min(Opens[s][i], Closes[s][i]) : Lows[s][i];
                        bTop = Math.Max(bTop, cTop);
                        bBot = Math.Min(bBot, cBot);
                    }
                }

                // Entry zone:
                //   breaker present -> breaker (any FVG is ignored)
                //   no breaker      -> nearest open 15m FVG from the move between the sweep and the MSS (if FvgFallback)
                double   zTop = bTop, zBot = bBot;
                DateTime extT = bull ? c4LoTime : c4HiTime;   // leg = candle of the sweep extreme -> MSS candle
                if (!hasBB && FvgFallback)
                {
                    for (int j = 0; j + 2 <= CurrentBars[s]; j++)
                    {
                        if (Times[s][j + 2] < extT) break;
                        // 3-candle FVG: j+2 (oldest), j+1, j (newest)
                        double gTop = bull ? Lows[s][j] : Lows[s][j + 2];
                        double gBot = bull ? Highs[s][j + 2] : Highs[s][j];
                        if (gTop <= gBot) continue;

                        bool stillOpen = true;
                        for (int m = j - 1; m >= 0; m--)
                        {
                            if (bull ? Lows[s][m] <= gBot : Highs[s][m] >= gTop) { stillOpen = false; break; }
                        }
                        if (!stillOpen) continue;

                        hasFvg = true; fTop = gTop; fBot = gBot; fAgo = j + 2;
                        zTop = gTop; zBot = gBot; zSrc = "FVG";
                        break;
                    }
                }

                if (hasBB || hasFvg)
                {
                    e = EntryAt50 ? (zTop + zBot) / 2 : (bull ? zTop : zBot);
                    e = Rt(bull ? Math.Min(e, c) : Math.Max(e, c));    // never a limit through the market
                }
            }
            else
                e = c;

            bool ok   = !double.IsNaN(e) && (bull ? sl < e : sl > e);
            double riskPts = double.IsNaN(e) ? 0 : Math.Abs(e - sl);
            double rr2     = riskPts > 0 ? Math.Abs((bull ? rHi : rLo) - e) / riskPts : 0;
            string skipWhy = "";
            if (ok && MaxSlPoints > 0 && riskPts > MaxSlPoints)
                skipWhy = "SL " + riskPts.ToString("0.00") + " pts > " + MaxSlPoints + " max";
            if (ok && skipWhy == "" && MinRR > 0 && rr2 < MinRR)
                skipWhy = "R:R " + rr2.ToString("0.00") + " < " + MinRR + " min";
            if (skipWhy != "")
            {
                ok = false;
                Print(string.Format("CRTGoldBot {0}: {1} setup skipped - {2}", Times[s][0], bull ? "BUY" : "SELL", skipWhy));
                if (ShowMarks)
                    Draw.Text(this, "crtSkip" + dayKey + CurrentBars[s], false, "Skipped: " + skipWhy,
                              Times[s][0], bull ? Lows[s][0] - 20 * TickSize : Highs[s][0] + 20 * TickSize, 0,
                              Brushes.White, new SimpleFont("Arial", 10), TextAlignment.Left, Brushes.Transparent, Brushes.DimGray, 60);
            }
            bool past = bull ? e >= mid : e <= mid;
            int  q1   = (int)Math.Floor(Contracts * Tp1Percent / 100.0);
            if (ok && past)
            {
                if (PastMidFullToTP2) q1 = 0;
                else                  ok = false;
            }
            if (!ok)
                return;

            tDir      = dir;
            tEntry    = e;
            tSL       = sl;
            tTP1      = Rt(mid);
            tTP2      = bull ? rHi : rLo;
            tQ1       = q1;
            tQ2       = Contracts - q1;
            tp1Done   = false;
            placedBar = CurrentBars[S5];

            // one-line setup log (NinjaScript Output window)
            Print(string.Format("CRTGoldBot SETUP {0:yyyy-MM-dd HH:mm} {1} zone={2} entry={3} SL={4} TP1={5} TP2={6} risk={7:0.00} RR2={8:0.00} range={9:0.00}",
                                ToNy(Times[s][0]), bull ? "BUY" : "SELL", zSrc, Px(tEntry), Px(tSL), Px(tTP1), Px(tTP2),
                                riskPts, rr2, rHi - rLo));

            // brackets per entry signal (must be set before the entry)
            if (tQ1 > 0)
            {
                SetStopLoss("L1", CalculationMode.Price, tSL, false);
                SetProfitTarget("L1", CalculationMode.Price, tTP1);
            }
            if (tQ2 > 0)
            {
                SetStopLoss("L2", CalculationMode.Price, tSL, false);
                SetProfitTarget("L2", CalculationMode.Price, tTP2);
            }

            string zn = zSrc;
            if (!EntryAtMarket)
            {
                if (bull)
                {
                    if (tQ1 > 0) EnterLongLimit(S5, true, tQ1, tEntry, "L1");
                    if (tQ2 > 0) EnterLongLimit(S5, true, tQ2, tEntry, "L2");
                }
                else
                {
                    if (tQ1 > 0) EnterShortLimit(S5, true, tQ1, tEntry, "L1");
                    if (tQ2 > 0) EnterShortLimit(S5, true, tQ2, tEntry, "L2");
                }
                pending = true;

                if (ShowMarks)
                {
                    bbTag = fvTag = "";
                    if (hasBB)
                    {
                        bbTag = "crtBB" + dayKey; bbStart = Times[s][bStartAgo]; bbTop = bTop; bbBot = bBot;
                        bbBrush = bull ? Brushes.Lime : Brushes.Red;
                    }
                    if (hasFvg)
                    {
                        fvTag = "crtFVG" + dayKey; fvStart = Times[s][fAgo]; fvTop = fTop; fvBot = fBot;
                    }
                    DrawZones(Times[s][0], false);
                }
            }
            else
            {
                if (bull)
                {
                    if (tQ1 > 0) EnterLong(S5, tQ1, "L1");
                    if (tQ2 > 0) EnterLong(S5, tQ2, "L2");
                }
                else
                {
                    if (tQ1 > 0) EnterShort(S5, tQ1, "L1");
                    if (tQ2 > 0) EnterShort(S5, tQ2, "L2");
                }
                tradedToday = true;
            }

            // Entry / SL / TP label
            if (ShowMarks)
            {
                string side = bull ? (EntryAtMarket ? "BUY" : "BUY LIMIT (" + zn + ")")
                                   : (EntryAtMarket ? "SELL" : "SELL LIMIT (" + zn + ")");
                string txt  = side + "  " + tfTxt
                              + "\nEntry: " + Px(tEntry)
                              + "\nSL: "    + Px(tSL)
                              + (tQ1 > 0 ? "\nTP1: " + Px(tTP1) + "  (" + tQ1 + " ct)" : "")
                              + "\nTP2: "   + Px(tTP2) + "  (" + tQ2 + " ct)"
                              + "\nRisk: "  + Px(Math.Abs(tEntry - tSL)) + " pts   R:R to TP2: " + rr2.ToString("0.00");
                // text box at the sweep candle: sell -> just ABOVE the sweep-high candle, buy -> just BELOW the sweep-low candle
                // (anchored 4 ticks beyond the wick and shifted by half the box height so it does not cover the candle)
                DateTime lblT = bull ? c4LoTime : c4HiTime;
                double   y    = bull ? c4Lo - 4 * TickSize : c4Hi + 4 * TickSize;
                Draw.Text(this, "crtSetup" + dayKey, false, txt, lblT, y, bull ? -50 : 50,
                          Brushes.White, new SimpleFont("Arial", 11), TextAlignment.Left,
                          Brushes.Transparent, bull ? Brushes.DarkGreen : Brushes.Maroon, LabelOpacity);
            }
        }

        // Brush with the box opacity (used for the outline; the fill uses areaOpacity)
        private Brush Faded(Brush b)
        {
            SolidColorBrush sb = b as SolidColorBrush;
            Brush f = sb != null ? new SolidColorBrush(sb.Color) { Opacity = BoxOpacity / 100.0 } : b;
            if (f.CanFreeze) f.Freeze();
            return f;
        }

        // Breaker / FVG boxes. Extended to the current bar while the order waits, grey when cancelled.
        private void DrawZones(DateTime right, bool cancelled)
        {
            if (!ShowMarks) return;
            Brush bbCol = cancelled ? Brushes.Gray : bbBrush;
            Brush fvCol = cancelled ? Brushes.Gray : Brushes.DodgerBlue;
            if (bbTag != "")
                Draw.Rectangle(this, bbTag, false, bbStart, bbTop, right, bbBot, Faded(bbCol), bbCol, BoxOpacity);
            if (fvTag != "")
                Draw.Rectangle(this, fvTag, false, fvStart, fvTop, right, fvBot, Faded(fvCol), fvCol, BoxOpacity);
        }

        private void DrawPanel(bool inRange, bool inPos)
        {
            string state = newsBlock && !inPos ? "News window - no trading"
                         : inPos ? (Position.MarketPosition == MarketPosition.Long ? "LONG" : "SHORT") + (tp1Done ? " (TP1 hit)" : "")
                         : pending ? "Waiting for retrace @ " + Px(tEntry)
                         : tradedToday ? "Done for today"
                         : ClassicCRT && inWindow && crtDir == 0 ? "No CRT setup today"
                         : rangeLocked && inWindow ? "Hunting" + (sweptLo ? " | low swept" : "") + (sweptHi ? " | high swept" : "")
                         : inRange ? "Building range" : "Waiting";
            bool hasT = !double.IsNaN(tSL);
            string txt = "CRT Gold"
                       + "\nRange High: " + Px(rHi)
                       + "\nRange Low:  " + Px(rLo)
                       + "\nMidpoint:   " + Px((rHi + rLo) / 2)
                       + "\nRange size: " + Px(rHi - rLo) + " pts"
                       + "\nEntry TF:   " + (rangeLocked ? entryTF + "m" : "-")
                       + "\nState:      " + state
                       + "\nEntry:      " + (hasT ? Px(tEntry) : "-")
                       + "\nStop loss:  " + (hasT ? Px(tSL) : "-")
                       + "\nTP1:        " + (hasT && tQ1 > 0 ? Px(tTP1) : "-")
                       + "\nTP2:        " + (hasT ? Px(tTP2) : "-");
            Draw.TextFixed(this, "crtPanel", txt, TextPosition.TopRight);
        }

        // ───────────────────────────── order / fill tracking ─────────────────────────────
        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            if (order.Name == "L1") l1Order = order;
            else if (order.Name == "L2") l2Order = order;

            if (orderState == OrderState.Filled || orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                if (order == l1Order && orderState != OrderState.Filled) l1Order = null;
                if (order == l2Order && orderState != OrderState.Filled) l2Order = null;
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order != null && execution.Order.Name == "Profit target" && execution.Order.FromEntrySignal == "L1")
            {
                tp1Done = true;
                // Breakeven: move the stop of the remaining TP2 contracts to the entry price
                if (BreakevenAfterTP1 && tQ2 > 0 && Position.MarketPosition != MarketPosition.Flat)
                    SetStopLoss("L2", CalculationMode.Price, Position.AveragePrice, false);
            }
        }

        #region Properties
        // 1. Session (New York time)
        [NinjaScriptProperty, Range(0, 19)]
        [Display(Name = "Range candle opens at (hour)", Order = 1, GroupName = "1. Session (New York)")]
        public int RangeStartHour { get; set; }

        [NinjaScriptProperty, Range(1, 23)]
        [Display(Name = "Entry window ends at (hour)", Order = 2, GroupName = "1. Session (New York)")]
        public int WindowEndHour { get; set; }

        [NinjaScriptProperty, Range(1, 17)]
        [Display(Name = "Close all trades at (hour) - old model", Order = 3, GroupName = "1. Session (New York)")]
        public int FlatHour { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Classic CRT: C2 must close back inside, enter in C3 (10-14)", Order = 4, GroupName = "1. Session (New York)")]
        public bool ClassicCRT { get; set; }

        [NinjaScriptProperty, Range(1, 23)]
        [Display(Name = "Classic: entries until (hour)", Order = 5, GroupName = "1. Session (New York)")]
        public int ClassicWindowEnd { get; set; }

        [NinjaScriptProperty, Range(1, 17)]
        [Display(Name = "Classic: close all trades at (hour)", Order = 6, GroupName = "1. Session (New York)")]
        public int ClassicFlatHour { get; set; }

        // 2. Entry
        [NinjaScriptProperty]
        [Display(Name = "Enter at market on MSS close (no breaker/FVG)", Order = 1, GroupName = "2. Entry")]
        public bool EntryAtMarket { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry at 50% of zone (off = proximal edge)", Order = 2, GroupName = "2. Entry")]
        public bool EntryAt50 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker = L->H leg body to body (off = wick to wick)", Order = 3, GroupName = "2. Entry")]
        public bool BreakerBody { get; set; }

        [NinjaScriptProperty, Range(1, 10)]
        [Display(Name = "Swing: candles after (right)", Order = 4, GroupName = "2. Entry")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty, Range(1, 10)]
        [Display(Name = "Swing: candles before (left, 1 = lower highs count as swings)", Order = 4, GroupName = "2. Entry")]
        public int SwingLeft { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MSS candle must close back inside the range", Order = 5, GroupName = "2. Entry")]
        public bool NeedInside { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Inside-bar filter: swing inside a mother candle -> MSS must break the mother", Order = 7, GroupName = "2. Entry")]
        public bool UseMotherCandle { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker leg must be continuous (opposite candle only if inside the previous one)", Order = 8, GroupName = "2. Entry")]
        public bool BreakerContinuous { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No breaker -> use FVG", Order = 6, GroupName = "2. Entry")]
        public bool FvgFallback { get; set; }

        // 3. Position & exits
        [NinjaScriptProperty, Range(1, int.MaxValue)]
        [Display(Name = "Contracts per trade", Order = 1, GroupName = "3. Position & exits")]
        public int Contracts { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "TP1 size (% of position)", Order = 2, GroupName = "3. Position & exits")]
        public int Tp1Percent { get; set; }

        [NinjaScriptProperty, Range(0, int.MaxValue)]
        [Display(Name = "Stop buffer beyond 4H sweep candle (ticks)", Order = 3, GroupName = "3. Position & exits")]
        public int SlBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry past midpoint -> full size to TP2 (off = skip)", Order = 4, GroupName = "3. Position & exits")]
        public bool PastMidFullToTP2 { get; set; }

        // 3b. Test switches (all off by default)
        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Min R:R to TP2 (0 = off)", Order = 10, GroupName = "3. Position & exits")]
        public double MinRR { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Max stop loss in points (0 = off)", Order = 11, GroupName = "3. Position & exits")]
        public double MaxSlPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breakeven after TP1", Order = 12, GroupName = "3. Position & exits")]
        public bool BreakevenAfterTP1 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel unfilled order at entry-window end (10 AM)", Order = 13, GroupName = "3. Position & exits")]
        public bool CancelAtWindowEnd { get; set; }

        // 4. Filters
        [NinjaScriptProperty]
        [Display(Name = "Daily bias filter", Order = 1, GroupName = "4. Filters")]
        public bool UseBias { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Bias: price vs daily open (off = previous daily candle)", Order = 2, GroupName = "4. Filters")]
        public bool BiasPriceVsOpen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Range size filter", Order = 3, GroupName = "4. Filters")]
        public bool UseSizeFilter { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Min range size (points)", Order = 4, GroupName = "4. Filters")]
        public double MinRangePoints { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Max range size (points)", Order = 5, GroupName = "4. Filters")]
        public double MaxRangePoints { get; set; }


        [NinjaScriptProperty]
        [Display(Name = "Day-of-week filter", Order = 8, GroupName = "4. Filters")]
        public bool UseDowFilter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Monday", Order = 9, GroupName = "4. Filters")]
        public bool TradeMon { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Tuesday", Order = 10, GroupName = "4. Filters")]
        public bool TradeTue { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Wednesday", Order = 11, GroupName = "4. Filters")]
        public bool TradeWed { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Thursday", Order = 12, GroupName = "4. Filters")]
        public bool TradeThu { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Friday", Order = 13, GroupName = "4. Filters")]
        public bool TradeFri { get; set; }

        // 5. News
        [NinjaScriptProperty]
        [Display(Name = "News time filter (on / off)", Order = 1, GroupName = "5. News")]
        public bool UseNewsTime { get; set; }

        [NinjaScriptProperty, Range(0, 240)]
        [Display(Name = "Flat before news (minutes)", Order = 2, GroupName = "5. News")]
        public int NewsMinutesBefore { get; set; }

        [NinjaScriptProperty, Range(0, 240)]
        [Display(Name = "No trading after news (minutes)", Order = 3, GroupName = "5. News")]
        public int NewsMinutesAfter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "News times (New York): YYYY-MM-DD HH:MM, comma separated", Order = 4, GroupName = "5. News")]
        public string NewsTimes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Block whole news days", Order = 5, GroupName = "5. News")]
        public bool UseNewsBlock { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Blocked dates (YYYY-MM-DD, comma separated)", Order = 6, GroupName = "5. News")]
        public string NewsDates { get; set; }

        // 6. Chart
        [NinjaScriptProperty]
        [Display(Name = "Show range / MSS / zones / labels / panel", Order = 1, GroupName = "6. Chart")]
        public bool ShowMarks { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Box fill + outline opacity (%)", Order = 2, GroupName = "6. Chart")]
        public int BoxOpacity { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Entry / SL / TP text box opacity (%)", Order = 3, GroupName = "6. Chart")]
        public int LabelOpacity { get; set; }
        #endregion
    }
}
