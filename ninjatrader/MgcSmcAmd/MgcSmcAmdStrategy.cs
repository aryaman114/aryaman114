// =====================================================================================
//  MgcSmcAmdStrategy  -  NinjaTrader 8 strategy for MGC (Micro Gold), 5-minute chart
//
//  Set up for a $50,000 account with a $2,000 drawdown limit: 1 contract, at most $250 at risk per trade,
//  and the bot stops itself after a $1,500 drawdown or a $3,000 profit (evaluation target). Up to 3 contracts can be allowed in the settings.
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
//  3. SETUP B  Chart pattern breakout (each pattern can be switched on / off)
//       Fake-breakout filter: candle CLOSES through the line, body >= 60% of the candle, candle at
//       least as large as the average candle, and the regime agrees.
//  4. SETUP C  Displacement: one very large candle (2.5x the average, body >= 70%) in the regime direction.
//              Market entry on its close, stop at the middle of the candle.
//     SETUP D  08:30 range: breakout of the 08:30-08:45 high / low in the regime direction, same
//              fake-breakout filter as the patterns, stop at the middle of the range.
//     SETUP E  Flag and pole: a move of at least 6 average
//              candles within 12 bars, then 3-16 bars drifting back no more than half of it, then a strong
//              close out of the flag in the regime direction. Stop behind the flag.
//  5. RISK   Stop behind the sweep / pattern swing, never closer than 15% of the average daily range.
//            Size = as many contracts (up to "Max contracts") as fit inside "Max risk per trade", costs included.
//            If even 1 contract would risk more, the trade is skipped. Target 3R.
//  6. TIME   Asia entries 20:00-00:00, New York entries 08:35-10:00, nothing new after 10:00,
//            everything closed at 11:00. Max 2 trades a day (1 sweep trade per session).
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

        private static readonly string[] PatternNames = { "Double top/bottom", "Head & shoulders", "Wedge", "Flag",
            "Asc/desc triangle", "Pennant", "Rectangle", "Sym triangle" };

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
        private const int SwingK = 2, LiquidityK = 3, MssBars = 12, LimitBars = 12, PatternWindow = 48, AtrBars = 50;
        private const double StopBufferAtr = 0.1, SlopeTol = 0.25, DisplacementBody = 0.7;
        private const int Ny830 = 870, Ny845 = 885, PoleBars = 12, FlagMin = 3, FlagMax = 16;
        private const double FlagRetrace = 0.5;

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
        private readonly double[] hiI = new double[4], hiP = new double[4], loI = new double[4], loP = new double[4];
        private int nHi, nLo;
        private readonly int[] pDir = new int[8];
        private readonly double[] pStop = new double[8], pLine = new double[8];

        private Order entryOrder;
        private Plan plan;                  // working or filled entry
        private double fillPrice;
        private bool inTrade;
        private double dayPnl, livePnl, livePeak;
        private bool halted;
        private string lastEvent = "";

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
                Description = "MGC 5-minute: top-down regime, liquidity sweep + MSS, chart patterns, displacement, 08:30 range. 1 contract by default, max $250 risk.";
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
                MaxContracts = 1;
                CostReserveDollars = 10;
                TargetR = 3.0;
                MinStopAdr = 0.15;
                MaxTradesPerDay = 2;
                DailyLossLimit = 500;
                DrawdownStop = 1500;
                ProfitStop = 3000;
                ResetAccount = false;

                TradeAsia = true;
                TradeNewYork = true;
                NyEntryStart = 835;
                FlattenTime = 1100;

                UseSweep = true;
                UseDisplacement = true;
                UseNyRange = true;
                UseHeadShoulders = true;
                UseTriangle = true;
                UseRectangle = true;
                UseDouble = false;
                UseWedge = false;
                UseFlag = true;
                UsePennant = false;
                UseSymTriangle = false;
                MinBodyPercent = 60;
                MinRangeAtr = 1.0;
                DisplacementAtr = 2.5;
                FlagPoleAtr = 6.0;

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
            dayPnl = 0;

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
            if (sm > Ny830 && sm <= Ny845)
            {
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
            if (IsPivot(H, SwingK, 1)) { swH = H[H.Count - 1 - SwingK]; Push(hiI, hiP, H.Count - 1 - SwingK, swH); nHi++; }
            if (IsPivot(L, SwingK, -1)) { swL = L[L.Count - 1 - SwingK]; Push(loI, loP, L.Count - 1 - SwingK, swL); nLo++; }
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

        private static void Push(double[] ix, double[] px, int bar, double price)
        {
            for (int z = 0; z < 3; z++) { ix[z] = ix[z + 1]; px[z] = px[z + 1]; }
            ix[3] = bar; px[3] = price;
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
            int lim = ToSession(FlattenTime);
            if (isCpiDay && plan != null && plan.Session == 0) lim = Math.Min(lim, ToSession(825));   // never hold an Asia trade into CPI
            if (sm >= lim || newDay)
            {
                Log("flat at " + FlattenTime.ToString("0000"));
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

            if (UseSweep && coreTrades[ss] < 1)
                for (int d = 0; d < 2; d++)
                    if (TrySweep(sweeps[d], d == 0 ? 1 : -1, ss, bias, i)) return;
            if (bias == 0) return;
            if (TryPatterns(ss, bias, i)) return;
            if (UseFlag && TryFlag(ss, bias, i)) return;
            if (UseDisplacement && TryDisplacement(ss, bias, i)) return;
            if (UseNyRange && ss == 1 && sm > Ny845) TryNyRange(bias, i);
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

        /// <summary>True when a switched-on pattern broke on this candle, whether or not it could be traded.</summary>
        private bool TryPatterns(int ss, int bias, int i)
        {
            if (nHi < 4 || nLo < 4 || !StrongCandle(i)) return false;
            DetectPatterns(i);
            // the channel shape "Flag" is not traded here, flags have their own entry (TryFlag)
            bool[] on = { UseDouble, UseHeadShoulders, UseWedge, false, UseTriangle, UsePennant, UseRectangle, UseSymTriangle };
            for (int t = 0; t < 8; t++)
            {
                if (!on[t] || pDir[t] == 0) continue;
                if (pDir[t] == bias && Send(PatternNames[t], false, bias, ss, i, C[i], pStop[t], true)) DrawBreak(pLine[t], Math.Min(12, i));
                return true;
            }
            return false;
        }

        private bool TryDisplacement(int ss, int bias, int i)
        {
            double range = H[i] - L[i], body = bias * (C[i] - O[i]);
            if (range < DisplacementAtr * atr || body < DisplacementBody * range - 1e-9 || body <= 0) return false;
            Send("Displacement", false, bias, ss, i, C[i], (H[i] + L[i]) / 2, true);
            return true;
        }

        private void TryNyRange(int bias, int i)
        {
            if (double.IsNaN(nyH) || !StrongCandle(i)) return;
            double line = bias > 0 ? nyH : nyL, mid = (nyH + nyL) / 2;
            if (!Breaks(bias, i, line, line)) return;
            if (Send("08:30 range", false, bias, 1, i, C[i], bias > 0 ? Math.Min(mid, L[i]) : Math.Max(mid, H[i]), true)) DrawBreak(line, Math.Min(12, i));
        }

        /// <summary>Flag and pole: a strong move (pole), a small drift back (flag), then a strong close out of the flag.
        /// True when a flag broke on this candle, whether or not it could be traded.</summary>
        private bool TryFlag(int ss, int bias, int i)
        {
            if (i < 80 || bias * (C[i] - O[i]) <= 0 || !StrongCandle(i)) return false;
            for (int bars = FlagMin; bars <= FlagMax; bars++)
            {
                int tipBar = i - bars - 1, half = (tipBar + 1 + i) / 2, baseBar = tipBar;
                double tip = bias > 0 ? H[tipBar] : L[tipBar];
                if (bias * (Far(bias, tipBar - PoleBars + 1, i - 1) - tip) > 0) continue;   // the pole ends at the highest high (lowest low)
                for (int q = tipBar - PoleBars + 1; q <= tipBar; q++)
                    if (bias > 0 ? L[q] < L[baseBar] : H[q] > H[baseBar]) baseBar = q;
                double poleStart = bias > 0 ? L[baseBar] : H[baseBar], pole = bias * (tip - poleStart), back = Far(-bias, tipBar + 1, i - 1);
                if (pole < FlagPoleAtr * atr || bias * (tip - back) > FlagRetrace * pole) continue;
                double first = 0, second = 0;                                               // the flag must drift against the pole
                for (int q = tipBar + 1; q < half; q++) first += C[q] / (half - tipBar - 1);
                for (int q = half; q < i; q++) second += C[q] / (i - half);
                if (bias * (second - first) > 0) continue;
                double line = Far(bias, half, i - 1);
                if (bias * (C[i] - line) <= 0) continue;
                if (Send("Flag and pole", false, bias, ss, i, C[i], back, true))
                {
                    DrawBreak(line, i - half);
                    if (ShowDrawings) Draw.Line(this, "mgc" + CurrentBar + "pole", false, i - baseBar, poleStart, i - tipBar, tip, Brushes.DeepSkyBlue, DashStyleHelper.Solid, 2);
                }
                return true;
            }
            return false;
        }

        private void DrawBreak(double line, int barsBack)
        {
            if (ShowDrawings) Draw.Line(this, "mgc" + CurrentBar + "pat", false, barsBack, line, 0, line, Brushes.DeepSkyBlue, DashStyleHelper.Dash, 1);
        }

        private bool Send(string setup, bool core, int dr, int ss, int i, double px, double swing, bool market)
        {
            px = Instrument.MasterInstrument.RoundToTickSize(px);
            double st = dr > 0 ? Math.Min(swing - StopBufferAtr * atr, px - MinStopAdr * adr) : Math.Max(swing + StopBufferAtr * atr, px + MinStopAdr * adr);
            st = dr > 0 ? Math.Floor(st / TickSize + 1e-5) * TickSize : Math.Ceiling(st / TickSize - 1e-5) * TickSize;
            st = Instrument.MasterInstrument.RoundToTickSize(st);
            double risk = dr * (px - st), pv = Instrument.MasterInstrument.PointValue, maxRisk = (MaxRiskDollars - CostReserveDollars) / pv;
            if (risk > maxRisk + 1e-6)
            {
                Log(setup + (dr > 0 ? " buy" : " sell") + " skipped: stop " + risk.ToString("0.0") + " pts is more than " + maxRisk.ToString("0.0"));
                return false;
            }
            // as many contracts as fit inside the same dollar risk, costs of every contract included
            int qty = Math.Max(1, Math.Min(MaxContracts, (int)Math.Floor(MaxRiskDollars / (risk * pv + CostReserveDollars) + 1e-9)));
            plan = new Plan
            {
                Setup = setup, Core = core, Dir = dr, Session = ss, Bar = i, ExpireBar = i + LimitBars, Market = market, Entry = px, Stop = st, Qty = qty,
                Target = Instrument.MasterInstrument.RoundToTickSize(px + dr * TargetR * risk), Name = setup + (dr > 0 ? " Long" : " Short")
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

        private bool RiskAllows()
        {
            if (State != State.Realtime) return true;       // account guards are for live / sim trading
            if (halted) return false;
            if (DailyLossLimit > 0 && dayPnl <= -DailyLossLimit) return false;
            if (DrawdownStop > 0 && livePeak - livePnl >= DrawdownStop) { halted = true; Log("STOPPED: drawdown limit reached"); }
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
            dayPnl = livePnl = livePeak = 0;
            halted = false;
            string file = AccountFile();
            if (file == null) return;
            try
            {
                if (ResetAccount) { SaveAccount(); Log("Account result set to zero. Switch the reset setting off again."); return; }
                if (!File.Exists(file)) return;
                string[] p = File.ReadAllText(file).Trim().Split(';');      // profit; highest profit; trade date; result of that day
                livePnl = double.Parse(p[0], CultureInfo.InvariantCulture);
                livePeak = Math.Max(livePnl, double.Parse(p[1], CultureInfo.InvariantCulture));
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
                File.WriteAllText(file, string.Format(CultureInfo.InvariantCulture, "{0:0.00};{1:0.00};{2:yyyy-MM-dd};{3:0.00}", livePnl, livePeak, tradeDate, dayPnl));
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
                plan.Target = Instrument.MasterInstrument.RoundToTickSize(fillPrice + plan.Dir * TargetR * Math.Abs(fillPrice - plan.Stop));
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
                if (State == State.Realtime) { livePnl += pnl; livePeak = Math.Max(livePeak, livePnl); SaveAccount(); }
                Log(plan.Name + " closed " + price + " (" + execution.Order.Name + "), $" + pnl.ToString("0"));
            }
        }

        // ------------------------------------------------------------------ chart patterns (see the README for the definitions)

        private static void Fit(double[] ix, double[] px, int from, out double slope, out double at0)
        {
            int n = 4 - from; double mx = 0, my = 0, a = 0, b = 0;
            for (int q = from; q < 4; q++) { mx += ix[q]; my += px[q]; }
            mx /= n; my /= n;
            for (int q = from; q < 4; q++) { a += (ix[q] - mx) * (px[q] - my); b += (ix[q] - mx) * (ix[q] - mx); }
            slope = b > 0 ? a / b : 0; at0 = my - slope * mx;
        }

        /// <summary>Most extreme price from bar a to bar b: highest high for dr = +1, lowest low for dr = -1.</summary>
        private double Far(int dr, int a, int b)
        {
            double v = dr > 0 ? H[a] : L[a];
            for (int q = a; q <= b; q++) v = dr > 0 ? Math.Max(v, H[q]) : Math.Min(v, L[q]);
            return v;
        }

        private void DetectPatterns(int i)
        {
            for (int t = 0; t < 8; t++) pDir[t] = 0;
            for (int z = 0; z < 2; z++)
            {
                int dr = z == 0 ? 1 : -1;
                double[] sI = dr > 0 ? loI : hiI, sP = dr > 0 ? loP : hiP;      // swings on the stop side
                int p0 = (int)sI[1], p1 = (int)sI[2], p2 = (int)sI[3];

                // double bottom / top
                if (i - p1 <= PatternWindow && p2 - p1 >= 4)
                {
                    double neck = Far(dr, p1, p2), h = dr * (neck - (dr > 0 ? Math.Min(sP[2], sP[3]) : Math.Max(sP[2], sP[3])));
                    if (h > 1.5 * atr && Math.Abs(sP[2] - sP[3]) <= 0.2 * h && Breaks(dr, i, neck, neck))
                    {
                        double pr = neck;
                        for (int q = Math.Max(p1 - PatternWindow / 2, 0); q < p1; q++) pr = dr > 0 ? Math.Max(pr, H[q]) : Math.Min(pr, L[q]);
                        if (dr * (pr - neck) >= 0.5 * h) SetPattern(0, dr, sP[3], neck);
                    }
                }
                // head and shoulders
                if (i - p0 <= PatternWindow * 3 / 2)
                {
                    double n1 = Far(dr, p0, p1), n2 = Far(dr, p1, p2), neck = dr > 0 ? Math.Max(n1, n2) : Math.Min(n1, n2), h = dr * (neck - sP[2]);
                    if (h > 2 * atr && dr * (sP[1] - sP[2]) >= 0.2 * h && dr * (sP[3] - sP[2]) >= 0.2 * h && Math.Abs(sP[1] - sP[3]) <= 0.35 * h
                        && Math.Abs(n1 - n2) <= 0.35 * h && Breaks(dr, i, neck, neck)) SetPattern(1, dr, sP[3], neck);
                }
                // two-line patterns: three swings per side first, then two
                for (int m = 3; m >= 2; m--)
                {
                    int f = 4 - m, s0 = (int)Math.Min(hiI[f], loI[f]);
                    if (i - s0 > PatternWindow || i - s0 < 8) continue;
                    double su, cu, sl, cl;
                    Fit(hiI, hiP, f, out su, out cu); Fit(loI, loP, f, out sl, out cl);
                    double u0 = su * s0 + cu, l0 = sl * s0 + cl, h0 = u0 - l0, h1_ = su * i + cu - (sl * i + cl);
                    int len = i - s0;
                    if (h0 < 1.5 * atr || h1_ < -0.1 * h0) continue;
                    double lv = dr > 0 ? su * i + cu : sl * i + cl, lv1 = dr > 0 ? su * (i - 1) + cu : sl * (i - 1) + cl;
                    if (!Breaks(dr, i, lv, lv1)) continue;
                    double u = su * len / h0, l = sl * len / h0, poleUp = 0, poleDn = 0;
                    for (int q = Math.Max(s0 - 12, 0); q <= s0; q++) { poleUp = Math.Max(poleUp, u0 - L[q]); poleDn = Math.Max(poleDn, H[q] - l0); }
                    bool up = poleUp >= 2 * h0, dn = poleDn >= 2 * h0;
                    int t = -1;
                    if (Math.Abs(u) < SlopeTol && Math.Abs(l) < SlopeTol) t = 6;
                    else if (Math.Abs(u) < SlopeTol && l >= SlopeTol) t = dr > 0 ? 4 : -1;
                    else if (Math.Abs(l) < SlopeTol && u <= -SlopeTol) t = dr < 0 ? 4 : -1;
                    else if (u <= -SlopeTol && l >= SlopeTol)
                    {
                        if (up && !dn) t = dr > 0 ? 5 : -1;
                        else if (dn && !up) t = dr < 0 ? 5 : -1;
                        else t = 7;
                    }
                    else if (u < 0 && l < 0)
                    {
                        if (l - u > SlopeTol) t = dr > 0 ? 2 : -1;
                        else if (Math.Abs(l - u) <= SlopeTol && up && dr > 0) t = 3;
                    }
                    else if (u > 0 && l > 0)
                    {
                        if (l - u > SlopeTol) t = dr < 0 ? 2 : -1;
                        else if (Math.Abs(l - u) <= SlopeTol && dn && dr < 0) t = 3;
                    }
                    if (t >= 0 && pDir[t] == 0) { SetPattern(t, dr, Far(-dr, p2, i), lv); break; }
                }
            }
        }

        private bool Breaks(int dr, int i, double line, double linePrev) { return dr * (C[i] - line) > 0 && dr * (C[i - 1] - linePrev) <= 0; }

        private void SetPattern(int t, int dr, double stop, double line) { pDir[t] = dr; pStop[t] = stop; pLine[t] = line; }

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
            string s = "MGC SMC / AMD   " + (MaxContracts == 1 ? "1 contract" : "1 to " + MaxContracts + " contracts") + ", max $" + MaxRiskDollars + " risk\n"
                + "Daily " + Arrow(daily) + "   H4 " + Arrow(h4.State) + "   H1 " + Arrow(h1.State) + "   avg day " + (double.IsNaN(adr) ? "?" : adr.ToString("0.0")) + " pts\n"
                + "Today: " + (dayNote == "" ? "normal day" : dayNote) + "   trades " + tradesToday + "/" + MaxTradesPerDay + "\n"
                + (UseForexFactory && State == State.Realtime ? "News: " + newsState + (block > 0 ? "   NY entries after " + ((18 * 60 + block) / 60 % 24).ToString("00") + ":" + (block % 60).ToString("00") : "") + "\n" : "")
                + (State == State.Realtime ? "Result $" + livePnl.ToString("0") + "   drawdown $" + (livePeak - livePnl).ToString("0") + (DrawdownStop > 0 ? " of $" + DrawdownStop.ToString("0") : "") + "\n" : "")
                + (halted ? "STOPPED BY ACCOUNT GUARD\n" : "") + lastEvent;
            Draw.TextFixed(this, "mgc_status", s, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont, Brushes.Transparent, Brushes.Transparent, 0);
        }

        #region Settings

        [NinjaScriptProperty, Range(20.0, 1000.0)]
        [Display(Name = "Max risk per trade ($, costs included)", Order = 1, GroupName = "1. Risk")]
        public double MaxRiskDollars { get; set; }

        [NinjaScriptProperty, Range(1, 3)]
        [Display(Name = "Max contracts (only used when they fit inside the max risk)", Order = 2, GroupName = "1. Risk")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty, Range(0.0, 50.0)]
        [Display(Name = "Commission + slippage reserve per contract ($)", Order = 3, GroupName = "1. Risk")]
        public double CostReserveDollars { get; set; }

        [NinjaScriptProperty, Range(0.5, 10.0)]
        [Display(Name = "Target (R)", Order = 4, GroupName = "1. Risk")]
        public double TargetR { get; set; }

        [NinjaScriptProperty, Range(0.02, 0.5)]
        [Display(Name = "Smallest stop (part of average daily range)", Order = 5, GroupName = "1. Risk")]
        public double MinStopAdr { get; set; }

        [NinjaScriptProperty, Range(1, 2)]
        [Display(Name = "Max trades per day", Order = 6, GroupName = "1. Risk")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty, Range(0.0, 10000.0)]
        [Display(Name = "Live: daily loss limit ($, 0 = off)", Order = 7, GroupName = "1. Risk")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty, Range(0.0, 100000.0)]
        [Display(Name = "Live: stop trading after this drawdown ($, 0 = off)", Order = 8, GroupName = "1. Risk")]
        public double DrawdownStop { get; set; }

        [NinjaScriptProperty, Range(0.0, 100000.0)]
        [Display(Name = "Live: stop trading after this profit ($, 0 = off)", Order = 9, GroupName = "1. Risk")]
        public double ProfitStop { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Live: new account, forget the saved result (switch on once)", Order = 10, GroupName = "1. Risk")]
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
        [Display(Name = "Close everything at (HHmm)", Order = 4, GroupName = "2. Sessions (New York time)")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Liquidity sweep + MSS (AMD / Judas)", Order = 1, GroupName = "3. Setups")]
        public bool UseSweep { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Displacement candle", Order = 2, GroupName = "3. Setups")]
        public bool UseDisplacement { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "08:30-08:45 range breakout", Order = 3, GroupName = "3. Setups")]
        public bool UseNyRange { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Head & shoulders", Order = 4, GroupName = "3. Setups")]
        public bool UseHeadShoulders { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Ascending / descending triangle", Order = 5, GroupName = "3. Setups")]
        public bool UseTriangle { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Rectangle", Order = 6, GroupName = "3. Setups")]
        public bool UseRectangle { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Double top / bottom (failed the test)", Order = 7, GroupName = "3. Setups")]
        public bool UseDouble { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Falling / rising wedge (failed the test)", Order = 8, GroupName = "3. Setups")]
        public bool UseWedge { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flag and pole (no clear edge in the test)", Order = 9, GroupName = "3. Setups")]
        public bool UseFlag { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Pennant (too rare to test)", Order = 10, GroupName = "3. Setups")]
        public bool UsePennant { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Symmetrical triangle (failed the test)", Order = 11, GroupName = "3. Setups")]
        public bool UseSymTriangle { get; set; }

        [NinjaScriptProperty, Range(0.0, 100.0)]
        [Display(Name = "Breakout candle: min body (% of candle)", Order = 12, GroupName = "3. Setups")]
        public double MinBodyPercent { get; set; }

        [NinjaScriptProperty, Range(0.0, 5.0)]
        [Display(Name = "Breakout candle: min size (x average candle)", Order = 13, GroupName = "3. Setups")]
        public double MinRangeAtr { get; set; }

        [NinjaScriptProperty, Range(1.0, 10.0)]
        [Display(Name = "Displacement candle: min size (x average candle)", Order = 14, GroupName = "3. Setups")]
        public double DisplacementAtr { get; set; }

        [NinjaScriptProperty, Range(2.0, 20.0)]
        [Display(Name = "Flag: min pole size (x average candle)", Order = 15, GroupName = "3. Setups")]
        public double FlagPoleAtr { get; set; }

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
