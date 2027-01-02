// =====================================================================================
//  MgcSmcAmdStrategy  -  NinjaTrader 8 strategy for MGC (Micro Gold), 5-minute chart
//
//  Set up for a $50,000 account with a $2,000 drawdown limit. Long mode (default): 1 to 3 contracts, at most $250 at risk.
//  With long mode off, steady mode is used: up to 2 contracts, at most $160 at risk per trade in total.
//  The bot stops itself after a $1,500 drawdown or a $3,000 profit (evaluation target).
//  Top-down first, then confirmation, then entry. All times New York.
//
//  1. REGIME (top-down)   Daily : direction of the last 5 daily closes
//                         H4/H1 : market structure. A close through the last swing = BOS; the swing
//                                 that made the break is the protected swing. A close through the
//                                 protected swing cancels the direction.
//       Asia trades need the Daily direction. New York trades need Daily + H4 + H1 all agreeing.
//  2. SETUP A  Sweep + MSS (AMD / Judas swing)
//       Price takes liquidity against the regime, then a 5-minute candle closes back through the last
//       swing (MSS) and leaves an FVG.
//         Asia liquidity     : 18:00-20:00 range, previous 13:00-17:00 range, previous day high / low
//         New York liquidity : last M15 swing and last 5-minute swing, swept AFTER the 08:30 news
//       Entry: Asia = limit at the FVG edge, New York = market on the MSS close.
//  3. SETUP B  Displacement: one very large candle (2.5x the average, body >= 70%) in the regime direction.
//              Market entry on its close, stop at the middle of the candle.
//  4. SETUP C  08:30 range: breakout of the 08:30-08:45 high / low in the regime direction.
//              Fake-breakout filter: the candle CLOSES through the line, body >= 60% of the candle, candle
//              at least as large as the average candle. Stop at the middle of the range.
//     SETUP D  Previous day: a strong candle closes through yesterday's high / low in the regime direction. Stop behind the candle.
//     SETUP E  News reversal: the 08:30 news pushes price against the regime, then a candle closes back through the 08:30 price.
//              New York only, and only on news days. Stop at the middle of the news move.
//     WHEN     Every setup can be set to Always, News days only, Quiet days only or Off. News day = the 08:30 candle is at least
//              2x the average candle, so the bot sees it on the chart and the backtest works like live trading.
//     FAKE-TRADE FILTER for all setups: estimated delta of the day (buying minus selling since 18:00, in % of the volume).
//              A buy is skipped when it is above +12.5%, a sell when it is below -12.5%: the move is then often finished.
//  5. RISK   Stop as described for each setup, never closer than 15% of the average daily range.
//            Size = as many contracts (up to the limit of the mode) as fit inside the max risk of the mode, costs included.
//            If even 1 contract would risk more, the trade is skipped.
//            Flexible size: 2 or more contracts may risk 1/12 of the room that is left before the account's drawdown limit.
//            Target: long mode (default) = 6R with at most $250 at risk, winners may run until 16:00.
//            Long mode off, steady mode on = at least 12 points and at least 1.5 x the risk, with at most $160 at risk.
//            Both off = 5R with at most $250 at risk.
//  6. TIME   Asia entries 20:00-00:00, New York entries 08:35-10:00, nothing new after 10:00,
//            everything closed at 16:00 (long mode off: 11:00). Max 2 trades a day (1 sweep trade per session).
//            No Monday, no holidays. CPI week: only the first Asia session, then nothing until Friday
//            New York.
//            Live: Forex Factory weekly calendar (red USD news, CPI, bank holidays).
//
//  The trading day is the futures day: it starts at 18:00 the evening before. "Tuesday" therefore
//  starts Monday 18:00, and "no Monday" means no Sunday-night Asia and no Monday New York session.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace MgcSmcAmd
{
    /// <summary>When an entry module may trade. News and quiet days count for New York only: Asia trades before the news.</summary>
    public enum ModuleWhen { Always, NewsDaysOnly, QuietDaysOnly, Off }
}

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MgcSmcAmdStrategy : Strategy
    {
        #region Helper types

        /// <summary>Higher-timeframe bars built from the 5-minute chart, with protected-swing structure.</summary>
        private class Structure
        {
            private readonly int minutes, k;
            private readonly List<double> h = new List<double>(), l = new List<double>(), c = new List<double>();
            private bool open;
            private DateTime end;
            private double bh, bl, bc;
            private int shBar = -1, slBar = -1;
            private bool shUsed = true, slUsed = true;
            public int State;                                   // +1 bullish, -1 bearish, 0 none
            public double Protected = double.NaN, SwingHigh = double.NaN, SwingLow = double.NaN;

            public Structure(int minutes, int k) { this.minutes = minutes; this.k = k; }

            public void Add(DateTime dayStart, DateTime t, int sm, double hi, double lo, double cl)
            {
                DateTime binEnd = dayStart.AddMinutes((sm + minutes - 1) / minutes * minutes);
                if (open && binEnd != end) Close();
                if (!open) { open = true; end = binEnd; bh = hi; bl = lo; }
                bh = Math.Max(bh, hi); bl = Math.Min(bl, lo); bc = cl;
                if (t >= end) Close();
            }

            private void Close()
            {
                open = false;
                h.Add(bh); l.Add(bl); c.Add(bc);
                int i = c.Count - 1, j = i - k;
                if (j >= k)
                {
                    bool a = true, b = true;
                    for (int q = j - k; q <= j + k; q++)
                    {
                        if (q == j) continue;
                        if (h[q] > h[j] || (h[q] == h[j] && q < j)) a = false;
                        if (l[q] < l[j] || (l[q] == l[j] && q < j)) b = false;
                    }
                    if (a) { SwingHigh = h[j]; shBar = j; shUsed = false; }
                    if (b) { SwingLow = l[j]; slBar = j; slUsed = false; }
                }
                if (!shUsed && c[i] > SwingHigh)
                {
                    double m = l[i];
                    for (int q = shBar; q <= i; q++) m = Math.Min(m, l[q]);
                    State = 1; Protected = m; shUsed = true;
                }
                else if (!slUsed && c[i] < SwingLow)
                {
                    double m = h[i];
                    for (int q = slBar; q <= i; q++) m = Math.Max(m, h[q]);
                    State = -1; Protected = m; slUsed = true;
                }
                if (State == 1 && c[i] < Protected) State = 0;
                if (State == -1 && c[i] > Protected) State = 0;
            }
        }

        private class DayBar { public double H = double.MinValue, L = double.MaxValue, C; public double PmH = double.NaN, PmL = double.NaN; public int Bars; }

        /// <summary>Sweep progress for one direction.</summary>
        private class Sweep { public int Stage; public double Ext, Ref = double.NaN; public int ExtBar; }

        private class NewsItem { public DateTime Ny; public string Title; public bool High, Holiday; }

        private class Plan
        {
            public string Name, Setup; public int Dir, Session, Bar, ExpireBar; public bool Market, Core;
            public double Entry, Stop, Target, Pnl;
            public int Qty, Filled, Open;
        }

        // US CPI release days (08:30 New York). Add new years in the "Extra CPI dates" setting.
        private const string CpiDates =
            "2022-01-12 2022-02-10 2022-03-10 2022-04-12 2022-05-11 2022-06-10 2022-07-13 2022-08-10 2022-09-13 2022-10-13 2022-11-10 2022-12-13 " +
            "2023-01-12 2023-02-14 2023-03-14 2023-04-12 2023-05-10 2023-06-13 2023-07-12 2023-08-10 2023-09-13 2023-10-12 2023-11-14 2023-12-12 " +
            "2024-01-11 2024-02-13 2024-03-12 2024-04-10 2024-05-15 2024-06-12 2024-07-11 2024-08-14 2024-09-11 2024-10-10 2024-11-13 2024-12-11 " +
            "2025-01-15 2025-02-12 2025-03-12 2025-04-10 2025-05-13 2025-06-11 2025-07-15 2025-08-12 2025-09-11 2025-10-24 2025-12-18 " +
            "2026-01-13 2026-02-13 2026-03-11 2026-04-10 2026-05-12 2026-06-10 2026-07-14 2026-08-12 2026-09-11 2026-10-14 2026-11-10 2026-12-10 " +
            "2027-01-13 2027-02-11 2027-03-10 2027-04-13 2027-05-12 2027-06-10 2027-07-14 2027-08-11 2027-09-14 2027-10-14 2027-11-10 2027-12-10";

        #endregion

        #region Fields

        // minutes since 18:00 New York
        private const int Asia0 = 120, Asia1 = 360, NyOpen = 780, Ny1 = 960;
        private const int SwingK = 2, LiquidityK = 3, MssBars = 12, LimitBars = 12, AtrBars = 50;
        private const double StopBufferAtr = 0.1, DisplacementBody = 0.7, NewsReversalAtr = 1.0;
        private const int Ny830 = 870, Ny845 = 885;

        private TimeZoneInfo nyTz;
        private bool usable;
        private readonly List<double> O = new List<double>(), H = new List<double>(), L = new List<double>(), C = new List<double>(), TR = new List<double>();
        private readonly List<DayBar> days = new List<DayBar>();
        private DayBar today;
        private DateTime tradeDate = DateTime.MinValue;
        private Structure m15, h1, h4;
        private double atr, adr, preH, preL, nyH, nyL, swH, swL, liqH, liqL, liqHPrev, liqLPrev;
        private int daily, nyStart;
        private bool okAsia, okNy, isCpiDay;
        private string dayNote = "";
        private readonly Sweep[] sweeps = { new Sweep(), new Sweep() };
        private int curSession;
        private int tradesToday;
        private readonly int[] coreTrades = new int[2];

        private Order entryOrder;
        private Plan plan;                  // working or filled entry
        private double fillPrice;
        private bool inTrade;
        private double dayPnl, livePnl, livePeak;
        private double sizePnl, sizePeak;                    // result and highest result (open profit included) for the flexible size
        private double newsSize, newsAtr, newsOpen, newsHigh, newsLow;   // the 08:30 candle and the 08:30-08:45 high / low
        private bool halted;
        private string lastEvent = "";
        private double dayDelta, dayVolume;                 // estimated buying minus selling, and total volume, since 18:00

        private HashSet<DateTime> cpi;
        private volatile List<NewsItem> news;
        private DateTime lastFetch = DateTime.MinValue;
        private volatile bool fetching;
        private volatile string newsState = "not loaded";
        private SimpleFont labelFont, statusFont;
        private Brush textBrush;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC 5-minute: top-down regime, five entry modules with news-day switches. Long mode: 1 to 3 contracts, max $250 risk, winners run until 16:00. Steady mode: up to 2 contracts, max $160 risk, closed at 11:00.";
                Name = "MgcSmcAmdStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.Infinite;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 2;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                MaxRiskDollars = 250;
                MaxContracts = 3;
                FlexibleSize = true;
                AccountLimit = 2000;
                RoomDivider = 12;
                CostReserveDollars = 10;
                TargetR = 5.0;
                LongMode = true;
                LongTargetR = 6.0;
                LongCloseTime = 1600;
                SteadyMode = true;
                SteadyTarget = 12;
                SteadyMaxRisk = 160;
                SteadyMaxContracts = 2;
                SteadyMinReward = 1.5;
                MinStopAdr = 0.15;
                MaxTradesPerDay = 2;
                DailyLossLimit = 500;
                DrawdownStopPercent = 75;
                ProfitStop = 3000;
                ResetAccount = false;

                TradeAsia = true;
                TradeNewYork = true;
                NyEntryStart = 835;
                FlattenTime = 1100;

                SweepWhen = MgcSmcAmd.ModuleWhen.Always;
                DisplacementWhen = MgcSmcAmd.ModuleWhen.Always;
                NyRangeWhen = MgcSmcAmd.ModuleWhen.Always;
                PreviousDayWhen = MgcSmcAmd.ModuleWhen.Always;
                NewsReversalWhen = MgcSmcAmd.ModuleWhen.NewsDaysOnly;
                NewsDaySize = 2.0;
                MinBodyPercent = 60;
                MinRangeAtr = 1.0;
                DisplacementAtr = 2.5;
                UseDeltaFilter = true;
                MaxDeltaPercent = 12.5;

                SkipMonday = true;
                SkipHolidays = true;
                CpiWeekRule = true;
                ExtraCpiDates = "";
                UseForexFactory = true;
                NewsDelayMinutes = 5;

                ShowDrawings = true;
                PrintEvents = true;
            }
            else if (State == State.Historical)
            {
                if (ChartControl != null) textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.DataLoaded)
            {
                nyTz = null;
                foreach (string id in new[] { "Eastern Standard Time", "America/New_York" })
                    if (nyTz == null) try { nyTz = TimeZoneInfo.FindSystemTimeZoneById(id); } catch (Exception) { }
                m15 = new Structure(15, 2); h1 = new Structure(60, 2); h4 = new Structure(240, 1);
                adr = atr = preH = preL = nyH = nyL = swH = swL = liqH = liqL = liqHPrev = liqLPrev = double.NaN;
                curSession = -1;
                nyStart = ToSession(NyEntryStart);
                cpi = new HashSet<DateTime>();
                foreach (string s in (CpiDates + " " + (ExtraCpiDates ?? "")).Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    DateTime d;
                    if (DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) cpi.Add(d);
                }
                labelFont = new SimpleFont("Arial", 10);
                statusFont = new SimpleFont("Arial", 11);
                usable = Instrument.MasterInstrument.Name == "MGC" && BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value == 5;
                if (nyTz == null) { usable = false; Print("MgcSmcAmd: New York time zone not found on this PC. No orders will be placed."); }
                else if (!usable) Print("MgcSmcAmd: use a 5-minute MGC chart. No orders will be placed on " + Instrument.FullName + ".");
            }
            else if (State == State.Realtime)
            {
                if (entryOrder != null) entryOrder = GetRealtimeOrder(entryOrder);
                LoadAccount();
                FetchNews();
            }
        }

        // ------------------------------------------------------------------ main loop

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || !usable) return;

            DateTime ny = ToNy(Time[0]);
            int sm = (ny.Hour * 60 + ny.Minute - 1080 + 1440) % 1440;
            DateTime date = ny.AddMinutes(-1).AddHours(6).Date;
            bool newDay = date != tradeDate;
            if (newDay) StartDay(date);
            AddBar(sm, ny);
            int i = C.Count - 1;

            if (State == State.Realtime && UseForexFactory && !fetching && DateTime.UtcNow - lastFetch > TimeSpan.FromHours(4)) FetchNews();

            ManagePosition(sm, newDay, i);
            if (i >= 60) LookForTrade(sm, i);
            if (ShowDrawings) DrawTrade();
            if (ShowDrawings && (State == State.Realtime || CurrentBar >= Bars.Count - 3)) DrawStatus(sm);
        }

        private void StartDay(DateTime date)
        {
            if (today != null) days.Add(today);
            today = new DayBar();
            tradeDate = date;
            tradesToday = 0; coreTrades[0] = coreTrades[1] = 0;
            curSession = -1; sweeps[0].Stage = sweeps[1].Stage = 0;
            preH = preL = nyH = nyL = double.NaN;
            dayPnl = 0; dayDelta = dayVolume = 0;
            newsSize = newsOpen = 0; newsHigh = double.MinValue; newsLow = double.MaxValue;

            int n = days.Count;
            daily = n >= 6 ? Math.Sign(days[n - 1].C - days[n - 6].C) : 0;
            double sum = 0; int cnt = 0;
            for (int q = Math.Max(0, n - 10); q < n; q++)
                if (days[q].Bars > 200) { sum += days[q].H - days[q].L; cnt++; }
            adr = cnt >= 5 ? sum / cnt : double.NaN;
            SetDayRules();
        }

        private void AddBar(int sm, DateTime ny)
        {
            double o = Open[0], h = High[0], l = Low[0], c = Close[0];
            double pc = C.Count > 0 ? C[C.Count - 1] : c;
            O.Add(o); H.Add(h); L.Add(l); C.Add(c);
            TR.Add(Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc))));
            int n = TR.Count, m = Math.Min(AtrBars, n);
            double s = 0;
            for (int q = n - m; q < n; q++) s += TR[q];
            atr = m >= 10 ? s / m : double.NaN;
            AddDelta(Volume[0]);

            today.H = Math.Max(today.H, h); today.L = Math.Min(today.L, l); today.C = c; today.Bars++;
            if (sm > 1140 && sm <= 1380)
            {
                today.PmH = double.IsNaN(today.PmH) ? h : Math.Max(today.PmH, h);
                today.PmL = double.IsNaN(today.PmL) ? l : Math.Min(today.PmL, l);
            }
            if (sm > 0 && sm <= Asia0)
            {
                preH = double.IsNaN(preH) ? h : Math.Max(preH, h);
                preL = double.IsNaN(preL) ? l : Math.Min(preL, l);
            }
            if (sm > Ny830 && sm <= Ny830 + 5) { newsOpen = o; newsAtr = atr; }
            if (sm > Ny830 && sm < Ny830 + 10) newsSize = Math.Max(newsSize, (h - l) / newsAtr);
            if (sm > Ny830 && sm <= Ny845)
            {
                newsHigh = Math.Max(newsHigh, h); newsLow = Math.Min(newsLow, l);
                nyH = double.IsNaN(nyH) ? h : Math.Max(nyH, h);
                nyL = double.IsNaN(nyL) ? l : Math.Min(nyL, l);
            }
            DateTime dayStart = tradeDate.AddHours(-6);
            m15.Add(dayStart, ny, sm, h, l, c);
            h1.Add(dayStart, ny, sm, h, l, c);
            h4.Add(dayStart, ny, sm, h, l, c);

            // liquidity swings are used one bar late, so a bar cannot sweep a swing it just confirmed
            liqHPrev = liqH; liqLPrev = liqL;
            if (IsPivot(H, LiquidityK, 1)) liqH = H[H.Count - 1 - LiquidityK];
            if (IsPivot(L, LiquidityK, -1)) liqL = L[L.Count - 1 - LiquidityK];
            if (IsPivot(H, SwingK, 1)) swH = H[H.Count - 1 - SwingK];
            if (IsPivot(L, SwingK, -1)) swL = L[L.Count - 1 - SwingK];
        }

        // Estimated delta: a candle that closes far above the last close (compared with the usual change of the last 300 candles)
        // counts mostly as buying, far below mostly as selling. It needs only normal volume, so the backtest and live trading use
        // exactly the same value. It is not the real order-flow delta from bid and ask trades.
        private void AddDelta(double volume)
        {
            int n = C.Count, m = Math.Min(300, n - 1);
            if (m < 20) return;
            double sum = 0, sq = 0;
            for (int q = n - m; q < n; q++) { double d = C[q] - C[q - 1]; sum += d; sq += d * d; }
            double usual = Math.Max(0.05, Math.Sqrt(Math.Max(0, (sq - sum * sum / m) / (m - 1))));
            dayDelta += volume * (2 * NormalCdf((C[n - 1] - C[n - 2]) / usual) - 1);
            dayVolume += volume;
        }

        /// <summary>Delta of the trading day so far, in percent of its volume: above 0 = more buying, below 0 = more selling.</summary>
        private double DeltaPercent() { return dayVolume > 0 ? 100 * dayDelta / dayVolume : 0; }

        private static double NormalCdf(double x)
        {
            double a = Math.Abs(x), t = 1 / (1 + 0.2316419 * a);
            double p = Math.Exp(-a * a / 2) * 0.3989422804014327 * t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
            return x > 0 ? 1 - p : p;
        }

        private static bool IsPivot(List<double> v, int k, int sign)
        {
            int i = v.Count - 1, j = i - k;
            if (j < k) return false;
            for (int q = j - k; q <= i; q++)
            {
                if (q == j) continue;
                if (sign * (v[q] - v[j]) > 0 || (v[q] == v[j] && q < j)) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ orders in the market

        private void ManagePosition(int sm, bool newDay, int i)
        {
            // a rejected or cancelled order must never block the next setup
            if (entryOrder != null && (entryOrder.OrderState == OrderState.Rejected || entryOrder.OrderState == OrderState.Cancelled
                || entryOrder.OrderState == OrderState.Filled)) entryOrder = null;
            // also cancels the rest of an entry that was only partly filled
            if (entryOrder != null && plan != null)
            {
                bool targetFirst = plan.Dir > 0 ? H[i] >= plan.Target : L[i] <= plan.Target;
                string why = newDay ? "new day" : sm >= (plan.Session == 0 ? Asia1 : Ny1) ? "session over"
                           : plan.Market ? null : i >= plan.ExpireBar ? "not filled in time" : targetFirst ? "target reached before fill" : null;
                if (why != null) { Log(plan.Setup + ": order cancelled, " + why); CancelOrder(entryOrder); }
            }
            if (Position.MarketPosition == MarketPosition.Flat) return;
            if (plan != null && plan.Open > 0)
                sizePeak = Math.Max(sizePeak, sizePnl + plan.Pnl + plan.Dir * ((plan.Dir > 0 ? H[i] : L[i]) - fillPrice) * Instrument.MasterInstrument.PointValue * plan.Open);
            int lim = ToSession(CloseTime());
            if (ClosesEarly(tradeDate)) lim = Math.Min(lim, ToSession(1230));                         // the market shuts about 13:45 on these days
            if (isCpiDay && plan != null && plan.Session == 0) lim = Math.Min(lim, ToSession(825));   // never hold an Asia trade into CPI
            if (sm >= lim || newDay)
            {
                Log("closing time: position closed");
                if (Position.MarketPosition == MarketPosition.Long) ExitLong("Time exit", plan == null ? "" : plan.Name);
                else ExitShort("Time exit", plan == null ? "" : plan.Name);
            }
        }

        // ------------------------------------------------------------------ setups

        private void LookForTrade(int sm, int i)
        {
            int ss = -1;
            if (sm > Asia0 && sm <= Asia1 && okAsia && TradeAsia) ss = 0;
            else if (sm > Math.Max(nyStart, NewsBlockUntil()) && sm <= Ny1 && okNy && TradeNewYork) ss = 1;
            if (ss != curSession) { sweeps[0].Stage = sweeps[1].Stage = 0; curSession = ss; }
            if (ss < 0) return;

            for (int d = 0; d < 2; d++) UpdateSweep(sweeps[d], d == 0 ? 1 : -1, ss, i);

            if (sm >= (ss == 0 ? Asia1 : Ny1)) return;
            if (Position.MarketPosition != MarketPosition.Flat || entryOrder != null || tradesToday >= MaxTradesPerDay || !RiskAllows()) return;
            if (double.IsNaN(adr) || double.IsNaN(atr)) return;
            int bias = ss == 0 ? daily : (daily != 0 && daily == h4.State && daily == h1.State ? daily : 0);

            if (Active(SweepWhen, ss) && coreTrades[ss] < 1)
                for (int d = 0; d < 2; d++)
                    if (TrySweep(sweeps[d], d == 0 ? 1 : -1, ss, bias, i)) return;
            if (bias == 0) return;
            if (Active(DisplacementWhen, ss) && TryDisplacement(ss, bias, i)) return;
            if (Active(NyRangeWhen, ss) && ss == 1 && sm > Ny845 && TryNyRange(bias, i)) return;
            if (Active(PreviousDayWhen, ss) && TryPreviousDay(ss, bias, i)) return;
            if (Active(NewsReversalWhen, ss) && ss == 1) TryNewsReversal(bias, i);
        }

        /// <summary>Was the 08:30 candle large enough to call this a news day? The bot sees it on the chart, so it works the same in a backtest.</summary>
        private bool NewsDay() { return newsSize >= NewsDaySize; }

        private bool Active(MgcSmcAmd.ModuleWhen when, int ss)
        {
            if (when == MgcSmcAmd.ModuleWhen.Off) return false;
            return ss == 0 || when == MgcSmcAmd.ModuleWhen.Always || (when == MgcSmcAmd.ModuleWhen.NewsDaysOnly) == NewsDay();
        }

        private void UpdateSweep(Sweep s, int dr, int ss, int i)
        {
            bool hit = false;
            double x = dr > 0 ? L[i] : H[i];
            if (ss == 0)
            {
                DayBar p = days.Count > 0 ? days[days.Count - 1] : null;
                hit = Beyond(dr, x, dr > 0 ? preL : preH);
                if (p != null) hit |= Beyond(dr, x, dr > 0 ? p.PmL : p.PmH) | Beyond(dr, x, dr > 0 ? p.L : p.H);
            }
            else hit = Beyond(dr, x, dr > 0 ? m15.SwingLow : m15.SwingHigh) | Beyond(dr, x, dr > 0 ? liqLPrev : liqHPrev);

            if (s.Stage == 0 ? hit : dr * (s.Ext - x) > 0 && (s.Stage == 1 || hit))
            {
                s.Stage = 1; s.Ext = x; s.ExtBar = i; s.Ref = dr > 0 ? swH : swL;
            }
            else if (s.Stage == 2 && dr * (s.Ext - x) > 0) s.Stage = 0;
        }

        private static bool Beyond(int dr, double x, double level) { return !double.IsNaN(level) && dr * (level - x) > 0; }

        private bool TrySweep(Sweep s, int dr, int ss, int bias, int i)
        {
            if (s.Stage != 1 || bias * dr <= 0 || double.IsNaN(s.Ref)) return false;
            if (i - s.ExtBar > MssBars) { s.Stage = 0; return false; }
            if (i == s.ExtBar || dr * (C[i] - s.Ref) <= 0) return false;
            double fvg = double.NaN;
            for (int q = i; q > Math.Max(s.ExtBar, 1); q--)
            {
                if (dr > 0 && L[q] > H[q - 2]) { fvg = L[q]; break; }
                if (dr < 0 && H[q] < L[q - 2]) { fvg = H[q]; break; }
            }
            if (double.IsNaN(fvg)) return false;
            s.Stage = 2;
            bool market = ss == 1;
            double px = market ? C[i] : dr > 0 ? Math.Min(fvg, C[i]) : Math.Max(fvg, C[i]);
            bool sent = Send("Sweep+MSS", true, dr, ss, i, px, s.Ext, market);
            if (sent && ShowDrawings)
            {
                string k = "mgc" + CurrentBar;
                Draw.Line(this, k + "mss", false, i - s.ExtBar, s.Ref, 0, s.Ref, Brushes.DeepSkyBlue, DashStyleHelper.Dash, 1);
                if (dr > 0) Draw.TriangleUp(this, k + "sw", false, i - s.ExtBar, s.Ext - 2 * TickSize, Brushes.LimeGreen);
                else Draw.TriangleDown(this, k + "sw", false, i - s.ExtBar, s.Ext + 2 * TickSize, Brushes.Red);
            }
            return sent;
        }

        /// <summary>Fake-breakout filter: a strong candle that is at least as large as the average candle.</summary>
        private bool StrongCandle(int i)
        {
            double range = H[i] - L[i];
            return Math.Abs(C[i] - O[i]) >= MinBodyPercent / 100.0 * Math.Max(range, TickSize) && range >= MinRangeAtr * atr;
        }

        private bool TryDisplacement(int ss, int bias, int i)
        {
            double range = H[i] - L[i], body = bias * (C[i] - O[i]);
            if (range < DisplacementAtr * atr || body < DisplacementBody * range - 1e-9 || body <= 0) return false;
            Send("Displacement", false, bias, ss, i, C[i], (H[i] + L[i]) / 2, true);
            return true;
        }

        private bool TryNyRange(int bias, int i)
        {
            if (double.IsNaN(nyH) || !StrongCandle(i)) return false;
            double line = bias > 0 ? nyH : nyL, mid = (nyH + nyL) / 2;
            if (!Breaks(bias, i, line, line)) return false;
            if (!Send("08:30 range", false, bias, 1, i, C[i], bias > 0 ? Math.Min(mid, L[i]) : Math.Max(mid, H[i]), true)) return false;
            DrawBreak(line, Math.Min(12, i));
            return true;
        }

        private bool TryPreviousDay(int ss, int bias, int i)
        {
            if (days.Count == 0 || bias * (C[i] - O[i]) <= 0 || !StrongCandle(i)) return false;
            DayBar p = days[days.Count - 1];
            double line = bias > 0 ? p.H : p.L;
            if (!Breaks(bias, i, line, line)) return false;
            if (!Send("Previous day", false, bias, ss, i, C[i], bias > 0 ? L[i] : H[i], true)) return false;
            DrawBreak(line, Math.Min(12, i));
            return true;
        }

        private bool TryNewsReversal(int bias, int i)
        {
            if (newsOpen <= 0) return false;
            double ext = bias > 0 ? newsLow : newsHigh;
            if (bias * (newsOpen - ext) < NewsReversalAtr * atr || !Breaks(bias, i, newsOpen, newsOpen)) return false;
            if (!Send("News reversal", false, bias, 1, i, C[i], (ext + newsOpen) / 2, true)) return false;
            DrawBreak(newsOpen, Math.Min(12, i));
            return true;
        }

        private void DrawBreak(double line, int barsBack)
        {
            if (ShowDrawings) Draw.Line(this, "mgc" + CurrentBar + "brk", false, barsBack, line, 0, line, Brushes.DeepSkyBlue, DashStyleHelper.Dash, 1);
        }

        private bool Send(string setup, bool core, int dr, int ss, int i, double px, double swing, bool market)
        {
            // fake-trade filter: when most of the day's volume already went this way, the move is often finished
            if (UseDeltaFilter && dr * DeltaPercent() > MaxDeltaPercent)
            {
                Log(setup + (dr > 0 ? " buy" : " sell") + " skipped: delta today is already " + DeltaPercent().ToString("+0.0;-0.0") + "%");
                return false;
            }
            px = Instrument.MasterInstrument.RoundToTickSize(px);
            double st = dr > 0 ? Math.Min(swing - StopBufferAtr * atr, px - MinStopAdr * adr) : Math.Max(swing + StopBufferAtr * atr, px + MinStopAdr * adr);
            st = dr > 0 ? Math.Floor(st / TickSize + 1e-5) * TickSize : Math.Ceiling(st / TickSize - 1e-5) * TickSize;
            st = Instrument.MasterInstrument.RoundToTickSize(st);
            double risk = dr * (px - st), pv = Instrument.MasterInstrument.PointValue, maxRisk = (RiskLimit() - CostReserveDollars) / pv;
            if (risk > maxRisk + 1e-6)
            {
                Log(setup + (dr > 0 ? " buy" : " sell") + " skipped: stop " + risk.ToString("0.0") + " pts is more than " + maxRisk.ToString("0.0"));
                return false;
            }
            // one contract is always allowed; more only when all of them fit inside the size limit, costs included
            int qty = Math.Max(1, Math.Min(ContractLimit(), (int)Math.Floor(SizeLimit() / (risk * pv + CostReserveDollars) + 1e-9)));
            plan = new Plan
            {
                Setup = setup, Core = core, Dir = dr, Session = ss, Bar = i, ExpireBar = i + LimitBars, Market = market, Entry = px, Stop = st, Qty = qty,
                Target = Instrument.MasterInstrument.RoundToTickSize(px + dr * TargetDistance(risk)), Name = setup + (dr > 0 ? " Long" : " Short")
            };
            inTrade = false;
            SetStopLoss(plan.Name, CalculationMode.Price, plan.Stop, false);
            SetProfitTarget(plan.Name, CalculationMode.Price, plan.Target);
            Log(setup + (dr > 0 ? " BUY " : " SELL ") + qty + (market ? " at market" : " at limit " + px) + ", stop " + st + ", target " + plan.Target
                + ", risk $" + (qty * (risk * pv + CostReserveDollars)).ToString("0") + " with costs");
            if (dr > 0) entryOrder = market ? EnterLong(0, qty, plan.Name) : EnterLongLimit(0, true, qty, px, plan.Name);
            else entryOrder = market ? EnterShort(0, qty, plan.Name) : EnterShortLimit(0, true, qty, px, plan.Name);
            return true;
        }

        // Steady mode aims for a fixed number of points with a smaller risk limit, and moves the target further out when the stop
        // is wide, so the reward is always larger than the risk. Otherwise the target is a multiple of the risk.
        // Long mode goes before steady mode: a large target, and winners may run until the long-mode closing time.
        private bool Steady() { return SteadyMode && !LongMode; }
        private double TargetDistance(double risk) { return LongMode ? LongTargetR * risk : SteadyMode ? Math.Max(SteadyTarget, SteadyMinReward * risk) : TargetR * risk; }
        private double RiskLimit() { return Steady() ? Math.Min(MaxRiskDollars, SteadyMaxRisk) : MaxRiskDollars; }
        // Flexible size: the closer the account is to its drawdown limit, the less may be at risk with more than 1 contract.
        // The drawdown is measured from the highest result with open profit, because many firms do the same.
        private double SizeLimit() { return FlexibleSize ? Math.Min(RiskLimit(), Math.Max(0, AccountLimit - (sizePeak - sizePnl)) / RoomDivider) : RiskLimit(); }
        private double DrawdownStop() { return AccountLimit * DrawdownStopPercent / 100; }
        private int ContractLimit() { return Steady() ? SteadyMaxContracts : MaxContracts; }
        private int CloseTime() { return LongMode ? LongCloseTime : FlattenTime; }

        private bool RiskAllows()
        {
            if (State != State.Realtime) return true;       // account guards are for live / sim trading
            if (halted) return false;
            if (DailyLossLimit > 0 && dayPnl <= -DailyLossLimit) return false;
            if (DrawdownStopPercent > 0 && livePeak - livePnl >= DrawdownStop()) { halted = true; Log("STOPPED: drawdown limit reached"); }
            if (ProfitStop > 0 && livePnl >= ProfitStop) { halted = true; Log("STOPPED: profit target reached"); }
            return !halted;
        }

        // The live result is kept in a small file per account, so a restart of NinjaTrader cannot reset the drawdown stop.
        private string AccountFile()
        {
            if (Account == null || Account.Name.StartsWith("Playback", StringComparison.OrdinalIgnoreCase)) return null;
            return Path.Combine(Core.Globals.UserDataDir, "MgcSmcAmd_account_" + Regex.Replace(Account.Name, "[^A-Za-z0-9_-]", "_") + ".txt");
        }

        private void LoadAccount()
        {
            dayPnl = livePnl = livePeak = sizePnl = sizePeak = 0;
            halted = false;
            string file = AccountFile();
            if (file == null) return;
            try
            {
                if (ResetAccount) { SaveAccount(); Log("Account result set to zero. Switch the reset setting off again."); return; }
                if (!File.Exists(file)) return;
                string[] p = File.ReadAllText(file).Trim().Split(';');      // profit; highest profit; trade date; result of that day; highest with open profit
                livePnl = double.Parse(p[0], CultureInfo.InvariantCulture);
                livePeak = Math.Max(livePnl, double.Parse(p[1], CultureInfo.InvariantCulture));
                sizePnl = livePnl;
                sizePeak = p.Length > 4 ? Math.Max(livePeak, double.Parse(p[4], CultureInfo.InvariantCulture)) : livePeak;
                if (p[2] == tradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) dayPnl = double.Parse(p[3], CultureInfo.InvariantCulture);
                Log("Account result loaded: $" + livePnl.ToString("0") + ", drawdown $" + (livePeak - livePnl).ToString("0"));
            }
            catch (Exception ex)
            {
                halted = true;      // without the saved result the drawdown is unknown, so do not trade
                Log("STOPPED: cannot read " + file + " (" + ex.Message + "). Switch the reset setting on once to start again from zero.");
            }
        }

        private void SaveAccount()
        {
            string file = AccountFile();
            if (file == null) return;
            try
            {
                File.WriteAllText(file, string.Format(CultureInfo.InvariantCulture, "{0:0.00};{1:0.00};{2:yyyy-MM-dd};{3:0.00};{4:0.00}", livePnl, livePeak, tradeDate, dayPnl, sizePeak));
            }
            catch (Exception ex) { Log("WARNING: account result not saved (" + ex.Message + ")"); }
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (plan == null || order.Name != plan.Name) return;
            if (orderState == OrderState.Filled || orderState == OrderState.Cancelled || orderState == OrderState.Rejected) entryOrder = null;
            else entryOrder = order;
            if (orderState == OrderState.Rejected) Log("entry rejected: " + nativeError);
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null || plan == null) return;
            double pv = Instrument.MasterInstrument.PointValue;
            if (execution.Order.Name == plan.Name)
            {
                // an order can fill in parts: count the trade once and use the average price
                if (plan.Filled == 0)
                {
                    tradesToday++;
                    if (plan.Core) coreTrades[plan.Session]++;
                    fillPrice = 0;
                }
                fillPrice = (fillPrice * plan.Filled + price * quantity) / (plan.Filled + quantity);
                plan.Filled += quantity; plan.Open += quantity; plan.Pnl -= execution.Commission;
                inTrade = true;
                if (execution.Order.OrderState == OrderState.Filled) entryOrder = null;
                plan.Entry = fillPrice;
                plan.Target = Instrument.MasterInstrument.RoundToTickSize(fillPrice + plan.Dir * TargetDistance(Math.Abs(fillPrice - plan.Stop)));
                SetProfitTarget(plan.Name, CalculationMode.Price, plan.Target);
                Log(plan.Name + " filled " + plan.Filled + "/" + plan.Qty + " at " + price + ", target " + plan.Target);
            }
            else if (plan.Open > 0)
            {
                plan.Pnl += plan.Dir * (price - fillPrice) * pv * quantity - execution.Commission;
                plan.Open -= quantity;
                if (plan.Open > 0) return;
                inTrade = false;
                // closed while part of the entry was still waiting: that part must not fill any more
                if (entryOrder != null) CancelOrder(entryOrder);
                double pnl = plan.Pnl;
                plan.Pnl = 0;
                dayPnl += pnl;
                sizePnl += pnl; sizePeak = Math.Max(sizePeak, sizePnl);
                if (State == State.Realtime) { livePnl += pnl; livePeak = Math.Max(livePeak, livePnl); SaveAccount(); }
                Log(plan.Name + " closed " + price + " (" + execution.Order.Name + "), $" + pnl.ToString("0"));
            }
        }

        private bool Breaks(int dr, int i, double line, double linePrev) { return dr * (C[i] - line) > 0 && dr * (C[i - 1] - linePrev) <= 0; }

        // ------------------------------------------------------------------ calendar

        private void SetDayRules()
        {
            DayOfWeek w = tradeDate.DayOfWeek;
            List<NewsItem> list = news;
            bool holiday = IsHoliday(tradeDate), eveOfHoliday = IsHoliday(tradeDate.AddDays(-1)), cpiWeek = false;
            DateTime monday = tradeDate.AddDays(-(((int)w + 6) % 7));
            for (int q = 0; q < 5; q++) cpiWeek |= cpi.Contains(monday.AddDays(q));
            isCpiDay = cpi.Contains(tradeDate);
            if (list != null && UseForexFactory && State == State.Realtime)
                foreach (NewsItem e in list)
                {
                    DateTime d = e.Ny.Date;
                    if (e.Holiday) { holiday |= d == tradeDate; eveOfHoliday |= d == tradeDate.AddDays(-1); }
                    if (e.High && e.Title.IndexOf("CPI", StringComparison.OrdinalIgnoreCase) >= 0 && d >= monday && d <= monday.AddDays(4))
                    { cpiWeek = true; isCpiDay |= d == tradeDate; }
                }
            okAsia = okNy = true; dayNote = "";
            if (SkipMonday && w == DayOfWeek.Monday) { okAsia = okNy = false; dayNote = "Monday: no trade"; }
            else if (CpiWeekRule && cpiWeek && w != DayOfWeek.Monday)
            {
                okAsia = w == DayOfWeek.Tuesday; okNy = w == DayOfWeek.Friday;
                dayNote = w == DayOfWeek.Tuesday ? "CPI week: Asia only" : w == DayOfWeek.Friday ? "CPI week: New York only" : "CPI week: no trade until Friday";
            }
            if (SkipHolidays && eveOfHoliday) { okAsia = false; if (dayNote == "") dayNote = "Holiday evening: no Asia"; }
            if (SkipHolidays && holiday) { okAsia = okNy = false; dayNote = "Holiday: no trade"; }
        }

        /// <summary>US bank holidays (Saturday holidays are observed on Friday, Sunday ones on Monday).</summary>
        private static bool IsHoliday(DateTime d)
        {
            if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) return false;
            foreach (int y in new[] { d.Year, d.Year + 1 })
                foreach (DateTime f in new[] { new DateTime(y, 1, 1), new DateTime(y, 6, 19), new DateTime(y, 7, 4), new DateTime(y, 11, 11), new DateTime(y, 12, 25) })
                    if (d == (f.DayOfWeek == DayOfWeek.Saturday ? f.AddDays(-1) : f.DayOfWeek == DayOfWeek.Sunday ? f.AddDays(1) : f)) return true;
            int nth = (d.Day - 1) / 7 + 1;
            if (d.DayOfWeek == DayOfWeek.Monday && ((d.Month == 1 && nth == 3) || (d.Month == 2 && nth == 3) || (d.Month == 5 && d.Day >= 25)
                || (d.Month == 9 && nth == 1) || (d.Month == 10 && nth == 2))) return true;
            if (d.DayOfWeek == DayOfWeek.Thursday && d.Month == 11 && nth == 4) return true;
            return d.DayOfWeek == DayOfWeek.Friday && d == Easter(d.Year).AddDays(-2);
        }

        /// <summary>Trading days on which the market closes early: the Friday after Thanksgiving, 24 December and 3 July.</summary>
        private static bool ClosesEarly(DateTime d)
        {
            return (d.Month == 11 && d.DayOfWeek == DayOfWeek.Friday && d.Day >= 23 && d.Day <= 29) || (d.Month == 12 && d.Day == 24) || (d.Month == 7 && d.Day == 3);
        }

        private static DateTime Easter(int y)
        {
            int a = y % 19, b = y / 100, c = y % 100, d = b / 4, e = b % 4, f = (b + 8) / 25, g = (b - f + 1) / 3, h = (19 * a + b - d - g + 15) % 30;
            int i = c / 4, k = c % 4, l = (32 + 2 * e + 2 * i - h - k) % 7, m = (a + 11 * h + 22 * l) / 451, n = h + l - 7 * m + 114;
            return new DateTime(y, n / 31, n % 31 + 1);
        }

        /// <summary>New York entries wait until the last red USD event between 07:00 and 10:00 is out (live only).
        /// A 10:00 event therefore blocks the whole New York entry window.</summary>
        private int NewsBlockUntil()
        {
            List<NewsItem> list = news;
            if (list == null || !UseForexFactory || State != State.Realtime) return 0;
            int until = 0;
            foreach (NewsItem e in list)
            {
                if (!e.High || e.Ny.Date != tradeDate) continue;
                int sm = (e.Ny.Hour * 60 + e.Ny.Minute - 1080 + 1440) % 1440;
                if (sm >= NyOpen && sm <= Ny1) until = Math.Max(until, sm + NewsDelayMinutes);
            }
            return until;
        }

        private void FetchNews()
        {
            if (!UseForexFactory || fetching) return;
            fetching = true; lastFetch = DateTime.UtcNow;
            string cache = Path.Combine(Core.Globals.UserDataDir, "MgcSmcAmd_ff_calendar.json");
            Task.Run(() =>
            {
                try
                {
                    string json;
                    try
                    {
                        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                        using (WebClient wc = new WebClient())
                        {
                            wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0";
                            json = wc.DownloadString("https://nfs.faireconomy.media/ff_calendar_thisweek.json");
                        }
                        if (ParseNews(json).Count == 0) throw new Exception("empty calendar");
                        File.WriteAllText(cache, json);
                        newsState = "OK";
                    }
                    catch (Exception ex)
                    {
                        json = File.Exists(cache) && DateTime.Now - File.GetLastWriteTime(cache) < TimeSpan.FromDays(5) ? File.ReadAllText(cache) : "";
                        newsState = (json == "" ? "FAILED" : "using saved copy") + " (" + ex.Message + ")";
                    }
                    news = ParseNews(json);
                    TriggerCustomEvent(o => { SetDayRules(); Log("Forex Factory calendar: " + newsState + ", " + news.Count(e => e.High) + " red USD events this week"); }, null);
                }
                catch (Exception ex) { newsState = "FAILED (" + ex.Message + ")"; }
                finally { fetching = false; }
            });
        }

        /// <summary>Reads USD events from the weekly Forex Factory file. Each event is a flat JSON object:
        /// {"title":"CPI m/m","country":"USD","date":"2026-01-13T08:30:00-05:00","impact":"High",...}</summary>
        private List<NewsItem> ParseNews(string json)
        {
            List<NewsItem> res = new List<NewsItem>();
            foreach (Match m in Regex.Matches(json ?? "", "\\{[^{}]*\\}"))
            {
                if (Field(m.Value, "country") != "USD") continue;
                string impact = Field(m.Value, "impact");
                DateTimeOffset t;
                if (!DateTimeOffset.TryParse(Field(m.Value, "date"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out t)) continue;
                bool high = impact.Equals("High", StringComparison.OrdinalIgnoreCase), hol = impact.Equals("Holiday", StringComparison.OrdinalIgnoreCase);
                if (high || hol) res.Add(new NewsItem { Ny = TimeZoneInfo.ConvertTime(t, nyTz).DateTime, Title = Field(m.Value, "title"), High = high, Holiday = hol });
            }
            return res;
        }

        private static string Field(string obj, string name)
        {
            Match m = Regex.Match(obj, "\"" + name + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? m.Groups[1].Value.Replace("\\/", "/").Replace("\\\"", "\"") : "";
        }

        // ------------------------------------------------------------------ small helpers and display

        private DateTime ToNy(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int ToSession(int hhmm) { return (hhmm / 100 * 60 + hhmm % 100 - 1080 + 1440) % 1440; }

        private void Log(string s)
        {
            lastEvent = s;
            if (PrintEvents) Print((CurrentBar >= 0 ? ToNy(Time[0]).ToString("yyyy-MM-dd HH:mm") : "") + " NY  " + s);
        }

        private void DrawTrade()
        {
            if (plan == null || (entryOrder == null && !inTrade)) return;
            string k = "mgc" + plan.Bar;
            int ago = C.Count - 1 - plan.Bar;
            Draw.Line(this, k + "en", false, ago, plan.Entry, 0, plan.Entry, Brushes.Gold, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "sl", false, ago, plan.Stop, 0, plan.Stop, Brushes.Red, DashStyleHelper.Solid, 1);
            Draw.Line(this, k + "tp", false, ago, plan.Target, 0, plan.Target, Brushes.LimeGreen, DashStyleHelper.Solid, 1);
            Draw.Text(this, k + "tx", false, plan.Name + " x" + plan.Qty, ago, plan.Stop, plan.Dir > 0 ? -12 : 12, textBrush ?? Brushes.White, labelFont,
                System.Windows.TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private static string Arrow(int d) { return d > 0 ? "UP" : d < 0 ? "DOWN" : "-"; }

        private void DrawStatus(int sm)
        {
            int block = NewsBlockUntil();
            string s = "MGC SMC / AMD   " + (ContractLimit() == 1 ? "1 contract" : "1 to " + ContractLimit() + " contracts") + ", max $" + RiskLimit() + " risk" + (FlexibleSize && ContractLimit() > 1 ? " ($" + SizeLimit().ToString("0") + " now for 2 or more)" : "") + ", " + (LongMode ? "LONG MODE, target " + LongTargetR + "R, closed at " + LongCloseTime : SteadyMode ? "target " + SteadyTarget + "+ points" : "target " + TargetR + "R") + "\n"
                + "Daily " + Arrow(daily) + "   H4 " + Arrow(h4.State) + "   H1 " + Arrow(h1.State) + "   avg day " + (double.IsNaN(adr) ? "?" : adr.ToString("0.0")) + " pts   delta " + DeltaPercent().ToString("+0.0;-0.0;0") + "%\n"
                + "Today: " + (dayNote == "" ? "normal day" : dayNote) + (newsSize > 0 ? NewsDay() ? ", 08:30 NEWS" : ", quiet 08:30" : "") + "   trades " + tradesToday + "/" + MaxTradesPerDay + "\n"
                + (UseForexFactory && State == State.Realtime ? "News: " + newsState + (block > 0 ? "   NY entries after " + ((18 * 60 + block) / 60 % 24).ToString("00") + ":" + (block % 60).ToString("00") : "") + "\n" : "")
                + (State == State.Realtime ? "Result $" + livePnl.ToString("0") + "   drawdown $" + (livePeak - livePnl).ToString("0") + (DrawdownStopPercent > 0 ? " of $" + DrawdownStop().ToString("0") : "") + "\n" : "")
                + (halted ? "STOPPED BY ACCOUNT GUARD\n" : "") + lastEvent;
            Draw.TextFixed(this, "mgc_status", s, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont, Brushes.Transparent, Brushes.Transparent, 0);
        }

        #region Settings

        [NinjaScriptProperty]
        [Display(Name = "Long mode (large target, holds winners past 11:00; replaces steady mode)", Order = 1, GroupName = "0. Long mode")]
        public bool LongMode { get; set; }

        [NinjaScriptProperty, Range(2.0, 20.0)]
        [Display(Name = "Long mode: target (R)", Order = 2, GroupName = "0. Long mode")]
        public double LongTargetR { get; set; }

        [NinjaScriptProperty, Range(1100, 1630)]
        [Display(Name = "Long mode: close everything at (HHmm)", Order = 3, GroupName = "0. Long mode")]
        public int LongCloseTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Steady mode (fixed target in points, smaller risk; used only when long mode is off)", Order = 1, GroupName = "1. Risk")]
        public bool SteadyMode { get; set; }

        [NinjaScriptProperty, Range(5.0, 100.0)]
        [Display(Name = "Steady mode: target (points)", Order = 2, GroupName = "1. Risk")]
        public double SteadyTarget { get; set; }

        [NinjaScriptProperty, Range(20.0, 1000.0)]
        [Display(Name = "Steady mode: max risk per trade ($, costs included)", Order = 3, GroupName = "1. Risk")]
        public double SteadyMaxRisk { get; set; }

        [NinjaScriptProperty, Range(1, 3)]
        [Display(Name = "Steady mode: max contracts (only used when they fit inside its max risk)", Order = 4, GroupName = "1. Risk")]
        public int SteadyMaxContracts { get; set; }

        [NinjaScriptProperty, Range(1.1, 5.0)]
        [Display(Name = "Steady mode: target at least this many times the risk", Order = 5, GroupName = "1. Risk")]
        public double SteadyMinReward { get; set; }

        [NinjaScriptProperty, Range(20.0, 1000.0)]
        [Display(Name = "Max risk per trade ($, costs included)", Order = 6, GroupName = "1. Risk")]
        public double MaxRiskDollars { get; set; }

        [NinjaScriptProperty, Range(1, 5)]
        [Display(Name = "Max contracts (not for steady mode)", Order = 7, GroupName = "1. Risk")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flexible size (fewer contracts when the account is in drawdown)", Order = 1, GroupName = "1a. Account and flexible size")]
        public bool FlexibleSize { get; set; }

        [NinjaScriptProperty, Range(500.0, 100000.0)]
        [Display(Name = "Drawdown limit of your account ($)", Order = 2, GroupName = "1a. Account and flexible size")]
        public double AccountLimit { get; set; }

        [NinjaScriptProperty, Range(4.0, 50.0)]
        [Display(Name = "Flexible size: risk = remaining drawdown room divided by (8 = more, 16 = less)", Order = 3, GroupName = "1a. Account and flexible size")]
        public double RoomDivider { get; set; }

        [NinjaScriptProperty, Range(0.0, 50.0)]
        [Display(Name = "Commission + slippage reserve per contract ($)", Order = 8, GroupName = "1. Risk")]
        public double CostReserveDollars { get; set; }

        [NinjaScriptProperty, Range(0.5, 10.0)]
        [Display(Name = "Target (R), used when steady mode and long mode are off", Order = 9, GroupName = "1. Risk")]
        public double TargetR { get; set; }

        [NinjaScriptProperty, Range(0.02, 0.5)]
        [Display(Name = "Smallest stop (part of average daily range)", Order = 10, GroupName = "1. Risk")]
        public double MinStopAdr { get; set; }

        [NinjaScriptProperty, Range(1, 2)]
        [Display(Name = "Max trades per day", Order = 11, GroupName = "1. Risk")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty, Range(0.0, 10000.0)]
        [Display(Name = "Live: daily loss limit ($, 0 = off)", Order = 12, GroupName = "1. Risk")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty, Range(0.0, 95.0)]
        [Display(Name = "Live: stop trading when this part of the drawdown limit is used (%, 0 = off)", Order = 4, GroupName = "1a. Account and flexible size")]
        public double DrawdownStopPercent { get; set; }

        [NinjaScriptProperty, Range(0.0, 100000.0)]
        [Display(Name = "Live: stop trading after this profit ($, 0 = off)", Order = 14, GroupName = "1. Risk")]
        public double ProfitStop { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Live: new account, forget the saved result (switch on once)", Order = 15, GroupName = "1. Risk")]
        public bool ResetAccount { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Asia (20:00-00:00)", Order = 1, GroupName = "2. Sessions (New York time)")]
        public bool TradeAsia { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York (until 10:00)", Order = 2, GroupName = "2. Sessions (New York time)")]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty, Range(700, 955)]
        [Display(Name = "New York entries start (HHmm)", Order = 3, GroupName = "2. Sessions (New York time)")]
        public int NyEntryStart { get; set; }

        [NinjaScriptProperty, Range(0, 1100)]
        [Display(Name = "Close everything at (HHmm), used only when long mode is off", Order = 4, GroupName = "2. Sessions (New York time)")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Liquidity sweep + MSS (AMD / Judas)", Order = 1, GroupName = "3. Entry modules")]
        public MgcSmcAmd.ModuleWhen SweepWhen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Displacement candle", Order = 2, GroupName = "3. Entry modules")]
        public MgcSmcAmd.ModuleWhen DisplacementWhen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "08:30-08:45 range breakout", Order = 3, GroupName = "3. Entry modules")]
        public MgcSmcAmd.ModuleWhen NyRangeWhen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Previous day high / low breakout", Order = 4, GroupName = "3. Entry modules")]
        public MgcSmcAmd.ModuleWhen PreviousDayWhen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "News reversal (New York)", Order = 5, GroupName = "3. Entry modules")]
        public MgcSmcAmd.ModuleWhen NewsReversalWhen { get; set; }

        [NinjaScriptProperty, Range(0.5, 10.0)]
        [Display(Name = "News day = 08:30 candle at least this many average candles", Order = 6, GroupName = "3. Entry modules")]
        public double NewsDaySize { get; set; }

        [NinjaScriptProperty, Range(0.0, 100.0)]
        [Display(Name = "Breakout candle: min body (% of candle)", Order = 7, GroupName = "3. Entry modules")]
        public double MinBodyPercent { get; set; }

        [NinjaScriptProperty, Range(0.0, 5.0)]
        [Display(Name = "Breakout candle: min size (x average candle)", Order = 8, GroupName = "3. Entry modules")]
        public double MinRangeAtr { get; set; }

        [NinjaScriptProperty, Range(1.0, 10.0)]
        [Display(Name = "Displacement candle: min size (x average candle)", Order = 9, GroupName = "3. Entry modules")]
        public double DisplacementAtr { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Fake-trade filter: skip when the day's delta is too one-sided", Order = 10, GroupName = "3. Entry modules")]
        public bool UseDeltaFilter { get; set; }

        [NinjaScriptProperty, Range(0.0, 100.0)]
        [Display(Name = "Fake-trade filter: max delta in the trade direction (% of the day's volume)", Order = 11, GroupName = "3. Entry modules")]
        public double MaxDeltaPercent { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on Monday", Order = 1, GroupName = "4. Calendar and news")]
        public bool SkipMonday { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on US holidays", Order = 2, GroupName = "4. Calendar and news")]
        public bool SkipHolidays { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "CPI week: first Asia only, then wait for Friday", Order = 3, GroupName = "4. Calendar and news")]
        public bool CpiWeekRule { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Extra CPI dates (yyyy-MM-dd, space separated)", Order = 4, GroupName = "4. Calendar and news")]
        public string ExtraCpiDates { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Live: use the Forex Factory calendar", Order = 5, GroupName = "4. Calendar and news")]
        public bool UseForexFactory { get; set; }

        [NinjaScriptProperty, Range(0, 60)]
        [Display(Name = "Minutes to wait after red news", Order = 6, GroupName = "4. Calendar and news")]
        public int NewsDelayMinutes { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
        public bool ShowDrawings { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Print events to the Output window", Order = 2, GroupName = "5. Display")]
        public bool PrintEvents { get; set; }

        #endregion
    }
}
