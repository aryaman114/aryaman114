// ICT Candle Range Theory (CRT) bot for COMEX Gold - MGC (micro) / GC (full size)
// NinjaTrader 8 strategy (NinjaScript / C#). Port of crt_gold_bot.pine.
//
//  Chart        : 5-MINUTE MGC or GC chart (a 15-minute series is added automatically; 1/3/15-minute charts also work)
//  Range candle : the 4H candle that opens at 2:00 AM New York time (02:00-06:00 NY)
//  Entry TF     : 15m MSS + 15m breaker / FVG
//  Entry window : 06:00-10:00 NY (the next 4H candle)
//  Buy  model   : range LOW  swept -> entry-TF candle CLOSES above last swing high (MSS)
//                 -> limit buy at the BULLISH BREAKER (low L -> high H -> lower low -> close above H; breaker = L->H leg, body to body)
//  Sell model   : range HIGH swept -> entry-TF candle CLOSES below last swing low (MSS)
//                 -> limit sell at the BEARISH BREAKER (high H -> low L -> higher high -> close below L; breaker = H->L leg, body to body)
//  Zone choice  : breaker present -> breaker (15m FVG ignored) | no breaker -> 15m FVG | neither -> no trade
//  Stop loss    : 4H sweep candle (06:00-10:00 NY) LOW for buys / HIGH for sells (+ optional buffer)
//  TP1          : range midpoint (50%), stop stays at the original SL (no breakeven)
//  TP2          : opposite side of the range (50%)
//  Time exit    : everything flat at 12:00 PM NY
//  Max trades   : 1 per day. If that trade closes at a net LOSS, one 2nd trade is allowed
//                 (same rules, still inside the entry window) with a FIXED 1 lot (setting),
//                 or, with the fixed-lot option off, at 50% of the contracts (setting).
//  News rule    : no trading from 2 min BEFORE to 2 min AFTER each news time you enter (New York time):
//                 no new setups, working entry orders are cancelled and (setting) open positions are closed
//                 just before the window opens. Checked on a 1-minute series that is added automatically.
//                 News times: "08:30" = every day, "2026-12-04 08:30" = that date only (comma separated).
//
//  Orders go straight to the account selected in NinjaTrader (Tradovate / Rithmic / prop firm). No webhook needed.
//  Stop loss and targets are real bracket orders (SetStopLoss / SetProfitTarget per entry signal).

#region Using declarations
using System;
using System.Collections.Generic;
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
        // series index: 0 = 5m (primary chart), 1 = 15m (added), 2 = 1m (added, news timing)
        private const int S5  = 0;
        private const int S15 = 1;
        private const int S1  = 2;

        // ── news rule ──
        private readonly List<TimeSpan> newsDaily = new List<TimeSpan>();   // "HH:mm"            -> every day (NY)
        private readonly List<DateTime> newsDated = new List<DateTime>();   // "yyyy-MM-dd HH:mm" -> that date (NY)
        private bool     newsBlackout;                                       // inside (or 1 min before) a news window
        private DateTime newsEventNy;                                        // news time of the current window (NY)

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
        private bool     prevInRange, prevInWindow;
        private double   c4Hi = double.NaN, c4Lo = double.NaN;   // 4H sweep candle high / low so far
        private DateTime c4HiTime, c4LoTime;                       // local close time of the 5m bar that made it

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

        // ── trades per day / 2nd trade after a loss ──
        private int    tradesToday;             // finished trades today (entries that actually filled)
        private bool   setupActive;             // a setup was placed and its result is not known yet
        private int    tradeCountAtPlace;       // SystemPerformance.AllTrades.Count when the setup was placed
        private bool   lastTradeLost;

        // ── drawings ──
        private string   bbTag = "", fvTag = "";
        private DateTime bbStart, fvStart;
        private double   bbTop, bbBot, fvTop, fvBot;
        private Brush    bbBrush = Brushes.Lime;
        private const int ZoneOpacity = 15;     // breaker / FVG box fill + outline opacity (%)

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

                EntryAtMarket     = false;
                EntryAt50         = true;
                BreakerBody       = true;
                SwingStrength     = 2;
                NeedInside        = true;
                FvgFallback       = true;

                Contracts         = 2;
                Tp1Percent        = 50;
                SlBufferTicks     = 0;
                PastMidFullToTP2  = false;
                SecondTradeAfterLoss = true;
                SecondTradePercent   = 50;
                SecondTradeFixedLots = true;
                SecondTradeLots      = 1;

                UseNewsTimes      = true;
                NewsTimes         = "";
                NewsMinutesBefore = 2;
                NewsMinutesAfter  = 2;
                NewsFlatten       = true;

                UseBias           = false;
                BiasPriceVsOpen   = false;
                UseSizeFilter     = false;
                MinRangePoints    = 3;
                MaxRangePoints    = 30;
                UseNewsBlock      = false;
                NewsDates         = "";
                UseDowFilter      = false;
                TradeMon = TradeTue = TradeWed = TradeThu = TradeFri = true;

                ShowMarks         = true;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 15);
                AddDataSeries(BarsPeriodType.Minute, 1);    // news window timing
            }
            else if (State == State.DataLoaded)
            {
                nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");   // handles EST/EDT

                settingsOK = RangeStartHour + 4 < WindowEndHour && WindowEndHour <= FlatHour;
                if (!settingsOK)
                    Print("CRTGoldBot: time settings must satisfy range start + 4 < window end <= flat hour.");

                chartOK = BarsArray[0].BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && 15 % BarsArray[0].BarsPeriod.Value == 0;
                if (!chartOK)
                    Print("CRTGoldBot: run this strategy on a 5-minute chart (1, 3 or 15 minutes also work).");

                ParseNewsTimes();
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

        // ───────────────────────────── news rule ─────────────────────────────
        // "08:30, 10:00, 2026-12-04 08:30" -> two daily times + one dated time (New York time)
        private void ParseNewsTimes()
        {
            newsDaily.Clear();
            newsDated.Clear();
            if (string.IsNullOrWhiteSpace(NewsTimes))
                return;

            string[] parts = NewsTimes.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string raw in parts)
            {
                string   p = raw.Trim();
                DateTime dt;
                if (DateTime.TryParseExact(p, new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm" },
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
                    newsDated.Add(dt);
                else if (DateTime.TryParseExact(p, new[] { "HH:mm", "H:mm" },
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
                    newsDaily.Add(dt.TimeOfDay);
                else if (p.Length > 0)
                    Print("CRTGoldBot: news time '" + p + "' not understood (use HH:mm or yyyy-MM-dd HH:mm).");
            }
            Print("CRTGoldBot: news rule loaded " + newsDaily.Count + " daily and " + newsDated.Count + " dated news time(s).");
        }

        // Is 'ny' inside [news - before - lead, news + after) for any news time? lead = minutes early (to act before the window)
        private bool InNewsWindow(DateTime ny, int leadMinutes, out DateTime eventNy)
        {
            eventNy = DateTime.MinValue;
            if (!UseNewsTimes)
                return false;

            foreach (TimeSpan ts in newsDaily)
                for (int dd = -1; dd <= 1; dd++)                 // windows that cross midnight
                    if (Hit(ny, ny.Date.AddDays(dd) + ts, leadMinutes)) { eventNy = ny.Date.AddDays(dd) + ts; return true; }

            foreach (DateTime ev in newsDated)
                if (Hit(ny, ev, leadMinutes)) { eventNy = ev; return true; }

            return false;
        }

        private bool Hit(DateTime ny, DateTime ev, int leadMinutes)
        {
            return ny >= ev.AddMinutes(-NewsMinutesBefore - leadMinutes) && ny < ev.AddMinutes(NewsMinutesAfter);
        }

        // Runs on every 1-minute bar close. Acts one minute early so orders are done before the window opens.
        private void CheckNews()
        {
            DateTime ny = ToNy(Times[S1][0]);
            DateTime ev;
            bool     was = newsBlackout;
            newsBlackout = InNewsWindow(ny, 1, out ev);
            if (!newsBlackout)
                return;

            newsEventNy = ev;
            if (!was)
                Print("CRTGoldBot: news blackout for " + ev.ToString("yyyy-MM-dd HH:mm") + " NY (" + NewsMinutesBefore
                      + " min before to " + NewsMinutesAfter + " min after).");

            if (ShowMarks && !was)
            {
                Draw.VerticalLine(this, "crtNews" + ev.ToString("yyyyMMddHHmm"), Times[S1][0], Brushes.Orange, DashStyleHelper.Dash, 1);
                Draw.Text(this, "crtNewsT" + ev.ToString("yyyyMMddHHmm"), false, "NEWS " + ev.ToString("HH:mm") + " - no trading", Times[S1][0],
                          Highs[S1][0] + 30 * TickSize, 0, Brushes.Orange, new SimpleFont("Arial", 10), TextAlignment.Center,
                          Brushes.Transparent, Brushes.Transparent, 0);
            }

            // working entry orders -> cancel (the setup is dropped, the bot keeps hunting after the window)
            if (pending || IsLive(l1Order) || IsLive(l2Order))
            {
                CancelEntries();
                if (pending)
                {
                    pending = false;
                    tDir    = 0;
                    DrawZones(Times[S1][0], true);
                }
            }

            // open position -> close before the news (once, at the start of the window)
            if (NewsFlatten && !was)
            {
                if (Position.MarketPosition == MarketPosition.Long)  ExitLong("News exit");
                if (Position.MarketPosition == MarketPosition.Short) ExitShort("News exit");
            }
        }

        // ───────────────────────────── main loop ─────────────────────────────
        protected override void OnBarUpdate()
        {
            if (!settingsOK || !chartOK)
                return;
            if (CurrentBars[S5] < BarsRequiredToTrade || CurrentBars[S15] < BarsRequiredToTrade || CurrentBars[S1] < 1)
                return;

            if (BarsInProgress == S1)
            {
                CheckNews();
                return;
            }

            if (BarsInProgress == S5)
                OnFiveMinuteBar();

            UpdateSwings(BarsInProgress);

            if (BarsInProgress == S15)
                CheckMss(S15);
        }

        // Swing high / low confirmed SwingStrength candles after it formed (same as Pine)
        private void UpdateSwings(int s)
        {
            int L = SwingStrength;
            if (CurrentBars[s] < 2 * L)
                return;

            double pH = Highs[s][L], pL = Lows[s][L];
            bool isPH = true, isPL = true;
            for (int i = 0; i <= 2 * L; i++)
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
            inWindow      = h >= RangeStartHour + 4 && h < WindowEndHour;
            bool flatTime = closeNy.Hour >= FlatHour && closeNy.Hour < 18;

            // ── CRT range 2-6 AM ──
            if (inRange && !prevInRange)
            {
                rHi = High[0]; rLo = Low[0];
                rStartOpen    = Time[0].AddMinutes(-BarsPeriod.Value);
                sawRangeStart = openNy.Minute == 0;
                dayKey        = openNy.ToString("yyyyMMdd");
                rangeLocked   = false;
                tradedToday   = false;
                tradesToday   = 0;
                setupActive   = false;
                lastTradeLost = false;
                sweptHi = sweptLo = false;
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
            if (inWindow && !prevInWindow)
            {
                c4Hi = High[0]; c4Lo = Low[0];
                c4HiTime = c4LoTime = Time[0];
            }
            else if (inWindow && !double.IsNaN(c4Hi))
            {
                if (High[0] > c4Hi) { c4Hi = High[0]; c4HiTime = Time[0]; }
                if (Low[0]  < c4Lo) { c4Lo = Low[0];  c4LoTime = Time[0]; }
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
                    if (flatTime || ran || broke)      // no cancel at the end of the entry window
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
            // any half-filled entry still working at the close-all time is cancelled
            if (flatTime && (IsLive(l1Order) || IsLive(l2Order)) && !pending)
                CancelEntries();

            // ── sweeps ──
            huntNow = rangeLocked && inWindow && !tradedToday && !inPos && !pending;
            if (huntNow && High[0] > rHi)
            {
                if (!sweptHi && ShowMarks)
                    Draw.TriangleDown(this, "crtSwH" + dayKey, false, Time[0], High[0] + 4 * TickSize, Brushes.Red);
                sweptHi = true;
            }
            if (huntNow && Low[0] < rLo)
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

            // ── trade finished ──
            if (tDir != 0 && !inPos && !pending && CurrentBars[S5] > placedBar + 1)
                tDir = 0;

            // ── result of the setup -> allow a 2nd trade only after a losing 1st trade ──
            if (setupActive && !inPos && !pending && !IsLive(l1Order) && !IsLive(l2Order) && CurrentBars[S5] > placedBar + 1)
            {
                setupActive = false;
                int n = SystemPerformance.AllTrades.Count;
                if (n > tradeCountAtPlace)          // something actually filled (also catches fill + exit inside one bar)
                {
                    double pnl = 0;
                    for (int i = tradeCountAtPlace; i < n; i++)
                        pnl += SystemPerformance.AllTrades[i].ProfitCurrency;

                    tradesToday++;
                    lastTradeLost = pnl < 0;
                    tradedToday   = !(SecondTradeAfterLoss && lastTradeLost && tradesToday == 1);
                }
                // nothing filled (limit cancelled) -> no trade taken, keep hunting as before
            }

            // ── visuals ──
            bool showRange = inRange || (rangeLocked && h >= RangeStartHour && h < FlatHour);
            if (ShowMarks && showRange && !double.IsNaN(rHi))
            {
                Draw.Line(this, "crtRH" + dayKey, false, rStartOpen, rHi, Time[0], rHi, Brushes.Teal, DashStyleHelper.Solid, 2);
                Draw.Line(this, "crtRL" + dayKey, false, rStartOpen, rLo, Time[0], rLo, Brushes.Teal, DashStyleHelper.Solid, 2);
                if (rangeLocked)
                    Draw.Line(this, "crtRM" + dayKey, false, rStartOpen, mid, Time[0], mid, Brushes.Gray, DashStyleHelper.Dot, 1);
            }
            DrawPanel(inRange, inPos);

            prevInRange  = inRange;
            prevInWindow = inWindow;
        }

        // ───────────────────────────── MSS + entry ─────────────────────────────
        private void CheckMss(int s)
        {
            if (!huntNow || !rangeLocked)
                return;

            int      tf     = entryTF;
            DateTime openNy = ToNy(Times[s][0]).AddMinutes(-tf);
            if (openNy.Hour < RangeStartHour + 4 || openNy.Hour >= WindowEndHour)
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
            DateTime evNy;
            bool   newsTimeOK  = !newsBlackout && !InNewsWindow(nowNy, 1, out evNy);    // 2 min before / after news
            bool   commonOK    = sizeOK && newsOK && dowOK && newsTimeOK;

            bool goLong  = mssLong && !mssShort && biasLongOK && commonOK;
            bool goShort = mssShort && !mssLong && biasShortOK && commonOK;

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
                if (aBar >= 0 && hBar > aBar && lowerLowOK && aAgo <= 250)
                {
                    hasBB     = true;
                    bStartAgo = aAgo;
                    bTop      = double.MinValue;
                    bBot      = double.MaxValue;
                    for (int i = hAgo; i <= aAgo; i++)
                    {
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
            bool past = bull ? e >= mid : e <= mid;
            // 2nd trade of the day (only reachable after a losing 1st trade) -> reduced size
            int  size = tradesToday < 1 ? Contracts
                      : SecondTradeFixedLots ? SecondTradeLots                                          // fixed lots (default 1)
                      : Math.Max(1, (int)Math.Floor(Contracts * SecondTradePercent / 100.0));          // % of contracts
            int  q1   = (int)Math.Floor(size * Tp1Percent / 100.0);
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
            tQ2       = size - q1;
            tp1Done   = false;
            placedBar = CurrentBars[S5];
            setupActive       = true;
            tradeCountAtPlace = SystemPerformance.AllTrades.Count;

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
                string txt  = side + "  " + tfTxt + (tradesToday >= 1 ? "  [2nd trade, " + size + " ct]" : "")
                              + "\nEntry: " + Px(tEntry)
                              + "\nSL: "    + Px(tSL)
                              + (tQ1 > 0 ? "\nTP1: " + Px(tTP1) + "  (" + tQ1 + " ct)" : "")
                              + "\nTP2: "   + Px(tTP2) + "  (" + tQ2 + " ct)"
                              + "\nRisk: "  + Px(Math.Abs(tEntry - tSL)) + " pts";
                // NinjaTrader centres the text box on its anchor, so shift it by half its height (+ a gap):
                // buy -> box sits fully BELOW the sweep low, sell -> box sits fully ABOVE the sweep high
                int    lines = txt.Split('\n').Length;
                int    shift = lines * 9 + 15;                          // ~half the box height (Arial 11) + gap, in pixels
                double y     = bull ? c4Lo - 4 * TickSize : c4Hi + 4 * TickSize;
                Draw.Text(this, "crtSetup" + dayKey + tradesToday, false, txt, Times[s][0], y, bull ? -shift : shift,
                          Brushes.White, new SimpleFont("Arial", 11), TextAlignment.Left,
                          Brushes.Transparent, bull ? Brushes.DarkGreen : Brushes.Maroon, 25);
            }
        }

        // Breaker / FVG boxes. Extended to the current bar while the order waits, grey when cancelled.
        private void DrawZones(DateTime right, bool cancelled)
        {
            if (!ShowMarks) return;
            if (bbTag != "")
            {
                Brush b = cancelled ? Brushes.Gray : bbBrush;
                Draw.Rectangle(this, bbTag, false, bbStart, bbTop, right, bbBot, Faded(b, ZoneOpacity), b, ZoneOpacity);
            }
            if (fvTag != "")
            {
                Brush b = cancelled ? Brushes.Gray : Brushes.DodgerBlue;
                Draw.Rectangle(this, fvTag, false, fvStart, fvTop, right, fvBot, Faded(b, ZoneOpacity), b, ZoneOpacity);
            }
        }

        // Copy of a brush at the given opacity (0-100 %), used for the zone outlines
        private static Brush Faded(Brush b, int pct)
        {
            Brush c = b.Clone();
            c.Opacity = pct / 100.0;
            c.Freeze();
            return c;
        }

        private void DrawPanel(bool inRange, bool inPos)
        {
            string state = newsBlackout && !inPos ? "News blackout (" + newsEventNy.ToString("HH:mm") + ")"
                         : inPos ? (Position.MarketPosition == MarketPosition.Long ? "LONG" : "SHORT") + (tp1Done ? " (TP1 hit)" : "")
                         : pending ? "Waiting for retrace @ " + Px(tEntry)
                         : tradedToday ? "Done for today"
                         : rangeLocked && inWindow ? "Hunting" + (tradesToday >= 1 ? " 2nd trade (" + (SecondTradeFixedLots ? SecondTradeLots + " lot" : SecondTradePercent + "%") + ")" : "")
                                                     + (sweptLo ? " | low swept" : "") + (sweptHi ? " | high swept" : "")
                         : inRange ? "Building range" : "Waiting";
            bool hasT = !double.IsNaN(tSL);
            string txt = "CRT Gold"
                       + "\nRange High: " + Px(rHi)
                       + "\nRange Low:  " + Px(rLo)
                       + "\nMidpoint:   " + Px((rHi + rLo) / 2)
                       + "\nRange size: " + Px(rHi - rLo) + " pts"
                       + "\nEntry TF:   " + (rangeLocked ? entryTF + "m" : "-")
                       + "\nState:      " + state
                       + "\nTrades:     " + tradesToday + (lastTradeLost ? " (last = loss)" : "")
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
                tp1Done = true;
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
        [Display(Name = "Close all trades at (hour)", Order = 3, GroupName = "1. Session (New York)")]
        public int FlatHour { get; set; }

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
        [Display(Name = "Swing strength (bars each side)", Order = 4, GroupName = "2. Entry")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MSS candle must close back inside the range", Order = 5, GroupName = "2. Entry")]
        public bool NeedInside { get; set; }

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

        [NinjaScriptProperty]
        [Display(Name = "1st trade loses -> allow a 2nd trade", Order = 5, GroupName = "3. Position & exits")]
        public bool SecondTradeAfterLoss { get; set; }

        [NinjaScriptProperty, Range(1, 100)]
        [Display(Name = "2nd trade size (% of contracts)", Order = 6, GroupName = "3. Position & exits")]
        public int SecondTradePercent { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "2nd trade = fixed lots (off = % of contracts)", Order = 7, GroupName = "3. Position & exits")]
        public bool SecondTradeFixedLots { get; set; }

        [NinjaScriptProperty, Range(1, int.MaxValue)]
        [Display(Name = "2nd trade lots", Order = 8, GroupName = "3. Position & exits")]
        public int SecondTradeLots { get; set; }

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
        [Display(Name = "Block news days", Order = 6, GroupName = "4. Filters")]
        public bool UseNewsBlock { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Blocked dates (YYYY-MM-DD, comma separated)", Order = 7, GroupName = "4. Filters")]
        public string NewsDates { get; set; }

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

        // 5. Chart
        [NinjaScriptProperty]
        [Display(Name = "Show range / MSS / zones / labels / panel", Order = 1, GroupName = "5. Chart")]
        public bool ShowMarks { get; set; }

        // 6. News rule
        [NinjaScriptProperty]
        [Display(Name = "No trading around news times", Order = 1, GroupName = "6. News rule (New York)")]
        public bool UseNewsTimes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "News times (HH:mm = every day, yyyy-MM-dd HH:mm = that date; comma separated)", Order = 2, GroupName = "6. News rule (New York)")]
        public string NewsTimes { get; set; }

        [NinjaScriptProperty, Range(0, 120)]
        [Display(Name = "Minutes before news", Order = 3, GroupName = "6. News rule (New York)")]
        public int NewsMinutesBefore { get; set; }

        [NinjaScriptProperty, Range(0, 120)]
        [Display(Name = "Minutes after news", Order = 4, GroupName = "6. News rule (New York)")]
        public int NewsMinutesAfter { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close open position before news (off = keep it with SL / TP)", Order = 5, GroupName = "6. News rule (New York)")]
        public bool NewsFlatten { get; set; }
        #endregion
    }
}
