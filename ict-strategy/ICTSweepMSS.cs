// ============================================================================
//  ICT Liquidity Sweep -> MSS -> FVG or Breaker  |  MGC / GC  |  5-minute
//  NinjaTrader 8 strategy (NinjaScript, C#). Same rules as the TradingView script.
// ----------------------------------------------------------------------------
//  BUY  : sell-side liquidity (old low) is swept -> price reverses -> bullish MSS
//         (close above the last swing high) -> a bullish FVG OR a bullish breaker
//         block must be present.
//  SELL : buy-side liquidity (old high) is swept -> price reverses -> bearish MSS
//         (close below the last swing low) -> a bearish FVG OR a bearish breaker
//         block must be present.
//  BREAKER: sell = bearish candle(s), buy = bullish candle(s), picked only from
//           candles after the session start (FVGs too: all 3 candles after it).
//  CHART: every FVG and breaker block found in the session is drawn as a box that
//         ends at the session end (or when the FVG is filled / the breaker is broken).
//  ENTRY: limit order at whichever is present: the FVG midpoint (FVG inside the
//         session, near the session high / low), or the breaker body if there is
//         no FVG. Both present: FVG midpoint (option: breaker body).
//  STOP : the swing extreme of the sweep, max 15 points. TARGET: 15 points.
//  BREAKEVEN: once price moves 10 points in profit, the stop moves to entry.
//  1 contract, max 2 trades per day, max 1 order per session, max risk 150 (currency).
//  Trades only in the Asia (20:00-24:00) and New York (07:00-11:00) sessions,
//  New York time. The trading day starts at 18:00 New York (CME gold day roll).
//  FILTERS: 1-hour EMA 50 bias, MSS displacement, min reward:risk 1.5, premium /
//           discount entry, cancel if price reaches the target first (all on);
//           skip capped stops (off).
//  Panels: info (top right), results (bottom right), skipped setups per session
//  (bottom left).
//
//  INSTALL: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//  then open New > NinjaScript Editor and press F5 to compile.
//  Use a 5-minute MGC chart with the ETH (24-hour) trading hours template,
//  otherwise there are no Asia bars.
// ============================================================================
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.Core.FloatingPoint;
using NinjaTrader.NinjaScript.Indicators;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public class ICTSweepMSS : Strategy
    {
        private class LiqLevel
        {
            public double Price;
            public int    Bar;      // bar it was added on (for the age limit)
            public string Tag;      // drawing tag
        }

        // ------------------------------------------------------------ state
        private TimeZoneInfo nyTz;
        private EMA biasEma;
        private ATR atr;
        private SimpleFont smallFont;
        private SimpleFont panelFont;

        private readonly List<LiqLevel> bsl = new List<LiqLevel>();   // buy-side liquidity (old highs)
        private readonly List<LiqLevel> ssl = new List<LiqLevel>();   // sell-side liquidity (old lows)
        private int levelId;

        // sessions / trading day
        private bool     prevInAsia;
        private int      prevSess;
        private int      sessStartBar = -1;
        private double   sessHi = double.NaN, sessLo = double.NaN;
        private DateTime prevDayKey = DateTime.MinValue;
        private DayOfWeek prevDow;
        private int      tradesToday, asiaTrades, nyTrades, tradesWeek, weeksSeen = 1;
        private int      asiaOrders, nyOrders;                  // orders placed per session (filled or not)
        private string   sessBoxTag = "";
        private int      sessBoxStart = -1;

        // Asia range / previous day
        private double asiaHi = double.NaN, asiaLo = double.NaN;
        private int    asiaHiBar, asiaLoBar;
        private double dayHi = double.NaN, dayLo = double.NaN;
        private int    dayHiBar, dayLoBar;

        // internal structure
        private double lastSH = double.NaN, lastSL = double.NaN;
        private int    lastSHBar, lastSLBar;

        // sweep -> MSS state machines
        private bool   bearArmed, bullArmed;
        private double bearExt, bearMss, bullExt, bullMss;
        private int    bearExtBar, bearMssBar, bullExtBar, bullMssBar;

        // orders
        private Order  entryOrder;
        private string entrySignal = "";
        private bool   pending;
        private int    pendDir, pendBar, pendSess;
        private double pendEntry, pendSL, pendTP;
        private string pendWhy = "";
        private int    setupId;
        private bool   fillEvent;
        private double fillPrice;
        private string posSignal = "";
        private int    fillBar = -1;
        private bool   beDone;
        private int    trSess;
        private bool   trBrk;
        private int    processedTrades;

        // drawing of the current order / trade
        private bool   tLive, tFilled;
        private string tId = "";
        private int    tStart, tDir, tSLMoveBar;
        private double tEntry, tSL, tSLOld = double.NaN, tTP;
        private string tText = "", tSLText = "", tTPText = "";
        private Brush  tTextBrush = Brushes.DodgerBlue;

        // session FVG / breaker boxes (found after the session start, end at the session end)
        private class SessZone
        {
            public string Tag;
            public int    Left, Kind, Dir;     // Kind 0 = FVG, 1 = breaker; Dir 1 = bullish, -1 = bearish
            public double Top, Bot, Edge;      // Edge: FVG filled / breaker broken beyond this price
            public Brush  Fill;
        }
        private readonly List<SessZone> sessZones = new List<SessZone>();
        private int lastBrkB = -1, lastBrkU = -1;   // avoid drawing the same breaker twice

        // FVG / zone boxes while the entry is waiting
        private bool   zLive;
        private string zFvgTag = "", zZoneTag = "";
        private int    zFvgLeft, zZoneLeft;
        private double zFvgTop, zFvgBot, zZoneTop, zZoneBot;
        private Brush  zBrush = Brushes.Red;

        // results: 0 all, 1 Asia, 2 New York, 3 buys, 4 sells, 5 breaker entries, 6 FVG entries
        private readonly int[]    stN = new int[7];
        private readonly int[]    stW = new int[7];
        private readonly double[] stP = new double[7];
        private int exTP, exSL, exBE, exOther;

        // skipped setups per session: 0 = outside the sessions, 1 = Asia, 2 = New York
        private readonly int[] cSweep  = new int[3];
        private readonly int[] cMss    = new int[3];
        private readonly int[] rjPat   = new int[3];
        private readonly int[] rjBias  = new int[3];
        private readonly int[] rjDisp  = new int[3];
        private readonly int[] rjStop  = new int[3];
        private readonly int[] rjOther = new int[3];
        private readonly int[] rjPD    = new int[3];   // entry not in premium / discount
        private readonly int[] rjRR    = new int[3];   // reward : risk below the minimum
        private readonly int[] rjTgt   = new int[3];   // target already reached after the MSS
        private readonly int[] cCxTgt  = new int[3];   // orders cancelled: target hit before the fill
        private string cancelWhy = "";
        private readonly int[] rjLim   = new int[3];
        private readonly int[] cTaken  = new int[3];
        private readonly int[] cFilled = new int[3];

        // ------------------------------------------------------------ setup
        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT liquidity sweep -> MSS -> FVG or breaker, Asia and New York sessions (5-minute gold futures).";
                Name        = "ICTSweepMSS";
                Calculate   = Calculate.OnBarClose;
                EntriesPerDirection          = 1;
                EntryHandling                = EntryHandling.UniqueEntries;
                IsExitOnSessionCloseStrategy = false;
                ExitOnSessionCloseSeconds    = 30;
                IsFillLimitOnTouch           = false;
                MaximumBarsLookBack          = MaximumBarsLookBack.Infinite;
                OrderFillResolution          = OrderFillResolution.Standard;
                Slippage                     = 0;
                StartBehavior                = StartBehavior.WaitUntilFlat;
                TimeInForce                  = TimeInForce.Gtc;
                TraceOrders                  = false;
                RealtimeErrorHandling        = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling           = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade          = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // sessions (HHMM, New York time)
                UseAsia   = true;  AsiaStart = 2000; AsiaEnd = 2400;
                UseNY     = true;  NYStart   = 700;  NYEnd   = 1100;
                FlatAtEnd = false;

                // risk & trade management
                PointSize    = 1.0;
                BreakerEntry = false;
                TpPts        = 15;
                MaxSlPts     = 15;
                SlBufPts     = 0;
                Contracts    = 1;
                RiskInPoints = false;
                MaxRisk      = 150;
                MaxTrades    = 2;
                MaxPerSess   = 1;
                SessCountOrders = true;
                UseBE        = true;
                BeTrigPts    = 10;
                BeOffPts     = 0;

                // setup detection
                LiqLen     = 5;
                LiqAge     = 288;
                UseHTFLiq  = true;
                MsLen      = 1;
                MssWindow  = 24;
                MinFvgPts  = 0.5;
                FvgNearPts = 10;
                ObDepth    = 10;
                BrkDepth   = 5;
                BrkRun     = 5;
                ExpiryBars = 24;

                // filters
                UseBias     = true;
                BiasMinutes = 60;
                BiasLen     = 50;
                UseDisp     = true;
                DispMult    = 1.0;
                AsiaDispMult = 0.7;
                MinRR       = 1.5;
                UsePD       = true;
                CancelAtTgt = true;
                SkipCapped  = false;

                // visuals
                ShowSessBox = true;
                ShowLiq     = true;
                ShowLiqText = true;
                ShowDraw    = true;
                ShowSessFvg = true;
                ShowSessBrk = true;
                ShowLevels  = true;
                ShowPanels  = true;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, BiasMinutes);          // bias timeframe
            }
            else if (State == State.DataLoaded)
            {
                nyTz      = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                biasEma   = EMA(BarsArray[1], BiasLen);
                atr       = ATR(14);
                smallFont = new SimpleFont("Arial", 10);
                panelFont = new SimpleFont("Consolas", 11);
            }
            else if (State == State.Realtime)
            {
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
            }
        }

        // ------------------------------------------------------------ order events
        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (order.Name != entrySignal)
                return;
            entryOrder = order;
            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected || orderState == OrderState.Filled)
                entryOrder = null;
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null || execution.Order.Name != entrySignal)
                return;
            if (execution.Order.OrderState == OrderState.Filled)
            {
                fillEvent = true;                        // counted in OnBarUpdate (after the day reset)
                fillPrice = execution.Order.AverageFillPrice;
                posSignal = entrySignal;
            }
        }

        // ------------------------------------------------------------ helpers
        private DateTime ToNY(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified),
                NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static bool InWindow(int m, int startHHMM, int endHHMM)
        {
            int s = startHHMM / 100 * 60 + startHHMM % 100;
            int e = endHHMM / 100 * 60 + endHHMM % 100;
            if (s == e) return false;
            return s < e ? (m >= s && m < e) : (m >= s || m < e);    // window can wrap past midnight
        }

        private double Rnd(double p) { return Instrument.MasterInstrument.RoundToTickSize(p); }

        private static void Inc(int[] a, int i, bool cond) { if (cond) a[i]++; }

        private bool IsCol(int k, bool up) { return up ? Close[k] > Open[k] : Close[k] < Open[k]; }

        // Pivot at offset p with len bars on each side (left side strict, right side not higher / lower)
        private bool IsPivotHigh(int p, int len)
        {
            if (p + len > CurrentBar || p - len < 0) return false;
            double h = High[p];
            for (int j = 1; j <= len; j++)
            {
                if (High[p + j] >= h) return false;
                if (High[p - j] >  h) return false;
            }
            return true;
        }

        private bool IsPivotLow(int p, int len)
        {
            if (p + len > CurrentBar || p - len < 0) return false;
            double l = Low[p];
            for (int j = 1; j <= len; j++)
            {
                if (Low[p + j] <= l) return false;
                if (Low[p - j] <  l) return false;
            }
            return true;
        }

        // Most recent unfilled FVG in the last d bars that is near refPx
        // (session high for bearish FVGs, session low for bullish FVGs; maxDist <= 0 = no limit).
        private bool FindFvg(bool bull, int d, double minSize, double refPx, double maxDist,
            out double top, out double bot, out int kOut)
        {
            top = double.NaN; bot = double.NaN; kOut = -1;
            double runHi = double.NaN, runLo = double.NaN;
            if (d < 2) return false;
            for (int k = 0; k <= d - 2; k++)
            {
                if (k + 2 > CurrentBar) break;
                double t = double.NaN, b = double.NaN;
                if (bull && Low[k] > High[k + 2])       { t = Low[k];     b = High[k + 2]; }
                else if (!bull && High[k] < Low[k + 2]) { t = Low[k + 2]; b = High[k]; }
                if (!double.IsNaN(t) && t - b >= minSize)
                {
                    double mid       = (t + b) / 2;
                    bool   untouched = bull ? (double.IsNaN(runLo) || runLo > mid) : (double.IsNaN(runHi) || runHi < mid);
                    bool   nearOK    = maxDist <= 0 || double.IsNaN(refPx) || (bull ? b - refPx <= maxDist : refPx - t <= maxDist);
                    if (untouched && nearOK)
                    {
                        top = t; bot = b; kOut = k;
                        return true;
                    }
                }
                runHi = double.IsNaN(runHi) ? High[k] : Math.Max(runHi, High[k]);
                runLo = double.IsNaN(runLo) ? Low[k]  : Math.Min(runLo, Low[k]);
            }
            return false;
        }

        // Offset of the first up-close (wantUp) / down-close candle at or before fromOff
        private int LastCandle(int fromOff, int depth, bool wantUp)
        {
            if (fromOff < 0 || fromOff + depth > CurrentBar) return -1;
            for (int k = fromOff; k <= fromOff + depth; k++)
                if (IsCol(k, wantUp)) return k;
            return -1;
        }

        // Breaker from candles after the session start (offsets = bars ago):
        // mOff = broken swing, xOff = sweep candle, sOff = first candle of the session.
        // Same-colour neighbours are merged body to body (max maxRun candles), never outside the session.
        // Returns the offset of the newest breaker candle, or -1.
        private int PickBreaker(int mOff, int xOff, int sOff, int depth, bool up, int maxRun,
            out double top, out double bot, out int oldest)
        {
            top = double.NaN; bot = double.NaN; oldest = -1;
            int newest = -1, found = -1, newLim = -1;
            if (mOff >= 0 && xOff >= 0 && sOff >= 0 && sOff <= CurrentBar && mOff + depth <= CurrentBar)
            {
                if (mOff <= sOff)
                {
                    newLim = mOff;
                    int lim = Math.Min(mOff + depth, sOff);
                    for (int k = mOff; k <= lim; k++)
                        if (IsCol(k, up)) { found = k; break; }
                }
                else if (xOff + 1 <= sOff)
                {
                    newLim = xOff + 1;
                    for (int k = sOff; k >= newLim; k--)
                        if (IsCol(k, up)) { found = k; break; }
                }
            }
            if (found < 0) return -1;
            oldest = found; newest = found;
            top = Math.Max(Open[found], Close[found]);
            bot = Math.Min(Open[found], Close[found]);
            int n = 1;
            int j = found + 1;                                          // continuation candles before it
            while (n < maxRun && j <= sOff && j <= CurrentBar && IsCol(j, up))
            {
                top = Math.Max(top, Math.Max(Open[j], Close[j]));
                bot = Math.Min(bot, Math.Min(Open[j], Close[j]));
                oldest = j; n++; j++;
            }
            j = found - 1;                                              // continuation candles after it
            while (n < maxRun && j >= newLim && j >= 0 && IsCol(j, up))
            {
                top = Math.Max(top, Math.Max(Open[j], Close[j]));
                bot = Math.Min(bot, Math.Min(Open[j], Close[j]));
                newest = j; n++; j--;
            }
            return newest;
        }

        // Adds a liquidity level: a solid line from its origin candle extending to the right
        private void AddLevel(List<LiqLevel> list, double price, int originBar, bool isB, string txt)
        {
            var lv = new LiqLevel { Price = price, Bar = CurrentBar, Tag = "liq" + (levelId++) };
            list.Add(lv);
            if (!ShowLiq) return;
            int   ago = Math.Max(CurrentBar - originBar, 1);
            Brush c   = isB ? Brushes.Red : Brushes.LimeGreen;
            Draw.Ray(this, lv.Tag, false, ago, price, 0, price, c, DashStyleHelper.Solid, 1);
            if (ShowLiqText)
                Draw.Text(this, lv.Tag + "t", false, txt, ago, price, isB ? 8 : -8, c, smallFont,
                    TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void RemoveLevel(List<LiqLevel> list, int i)
        {
            RemoveDrawObject(list[i].Tag);
            RemoveDrawObject(list[i].Tag + "t");
            list.RemoveAt(i);
        }

        private string Px(double p) { return Instrument.MasterInstrument.FormatPrice(p); }
        private string Pt(double d) { return (Math.Abs(d) / PointSize).ToString("0.##") + " pts"; }

        // Draws the current order / trade (entry, SL, TP with prices) up to this bar
        private void DrawTrade()
        {
            if (!ShowLevels || tId == "") return;
            int s = CurrentBar - tStart;
            Draw.Line(this, tId + "e", false, s, tEntry, 0, tEntry, Brushes.DodgerBlue, DashStyleHelper.Solid, 2);
            if (!double.IsNaN(tSLOld))
            {
                int m = CurrentBar - tSLMoveBar;
                Draw.Line(this, tId + "s0", false, s, tSLOld, m, tSLOld, Brushes.Red, DashStyleHelper.Dot, 1);
                Draw.Line(this, tId + "s", false, m, tSL, 0, tSL, Brushes.Red, DashStyleHelper.Solid, 2);
            }
            else
                Draw.Line(this, tId + "s", false, s, tSL, 0, tSL, Brushes.Red, DashStyleHelper.Solid, 2);
            Draw.Line(this, tId + "t", false, s, tTP, 0, tTP, Brushes.LimeGreen, DashStyleHelper.Solid, 2);
            Draw.Text(this, tId + "le", false, tText, 0, tEntry, 0, Brushes.White, smallFont, TextAlignment.Left, Brushes.Transparent, tTextBrush, 80);
            Draw.Text(this, tId + "ls", false, tSLText, 0, tSL, 0, Brushes.White, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Red, 80);
            Draw.Text(this, tId + "lt", false, tTPText, 0, tTP, 0, Brushes.White, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.LimeGreen, 80);
        }

        private void FinishTrade(string txt, Brush c)
        {
            tText = txt; tTextBrush = c;
            DrawTrade();
            tLive = false;
        }

        private void Stat(int i, double pts)
        {
            stN[i]++;
            if (pts > 0) stW[i]++;
            stP[i] += pts;
        }

        // ------------------------------------------------------------ main
        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0) return;
            if (CurrentBar < 3) return;

            double ps = PointSize;

            // ---- sessions and trading day (New York time, bar open)
            DateTime ny = ToNY(Time[0]).AddMinutes(-BarsPeriod.Value);
            int  m           = ny.Hour * 60 + ny.Minute;
            bool inAsia      = InWindow(m, AsiaStart, AsiaEnd);
            bool inNY        = InWindow(m, NYStart, NYEnd);
            bool inTradeSess = (UseAsia && inAsia) || (UseNY && inNY);
            bool tradeWin    = inTradeSess;                       // where new orders may be placed / stay open

            DateTime shifted = ny.AddHours(6);                    // trading day starts at 18:00 New York
            DateTime dayKey  = shifted.Date;
            bool newDay  = prevDayKey != DateTime.MinValue && dayKey != prevDayKey;
            bool newWeek = newDay && shifted.DayOfWeek <= prevDow;
            prevDayKey = dayKey;
            prevDow    = shifted.DayOfWeek;

            int curSess = UseAsia && inAsia ? 1 : UseNY && inNY ? 2 : 0;
            if (curSess != 0 && curSess != prevSess)
            {
                sessStartBar = CurrentBar;
                sessHi = High[0];
                sessLo = Low[0];
            }
            else if (curSess != 0)
            {
                sessHi = Math.Max(sessHi, High[0]);
                sessLo = Math.Min(sessLo, Low[0]);
            }
            int sOff = curSess != 0 && sessStartBar >= 0 ? CurrentBar - sessStartBar : -1;

            if (newDay)
            {
                tradesToday = 0;
                asiaTrades  = 0;
                nyTrades    = 0;
                asiaOrders  = 0;
                nyOrders    = 0;
            }
            if (newWeek)
            {
                tradesWeek = 0;
                weeksSeen++;
            }

            // ---- entry filled
            bool cancelNow = false;
            bool fillNow   = false;
            if (fillEvent)
            {
                fillEvent = false;
                fillNow   = true;
                tradesToday++;
                tradesWeek++;
                if (pendSess == 1) asiaTrades++;
                else if (pendSess == 2) nyTrades++;
                Inc(cFilled, pendSess, true);
                trSess  = pendSess;
                trBrk   = pendWhy == "Breaker body";
                pending = false;
                fillBar = CurrentBar;
            }

            // ---- trades closed: results panel and drawing
            bool closeNow = false;
            while (processedTrades < SystemPerformance.AllTrades.Count)
            {
                Trade tr  = SystemPerformance.AllTrades[processedTrades++];
                bool  isL = tr.Entry.MarketPosition == MarketPosition.Long;
                double pts = (tr.Exit.Price - tr.Entry.Price) * (isL ? 1 : -1) / ps;
                Stat(0, pts);
                if (trSess == 1) Stat(1, pts);
                else if (trSess == 2) Stat(2, pts);
                Stat(isL ? 3 : 4, pts);
                Stat(trBrk ? 5 : 6, pts);
                string why = tr.Exit.Name == "Profit target" ? "TP"
                           : tr.Exit.Name == "Stop loss" ? (beDone ? "BE" : "SL")
                           : tr.Exit.Name == "BE" ? "BE"
                           : tr.Exit.Name;
                if (why == "TP") exTP++;
                else if (why == "SL") exSL++;
                else if (why == "BE") exBE++;
                else exOther++;
                closeNow = true;
                if (tLive && tFilled)
                    FinishTrade("Closed (" + why + ") @ " + Px(tr.Exit.Price) + "  " + (pts >= 0 ? "+" : "-") + Pt(pts * ps),
                        pts > 0 ? Brushes.LimeGreen : pts < 0 ? Brushes.Red : Brushes.Gray);
            }

            // ---- cancel the waiting entry
            if (pending)
            {
                bool ranAway = CancelAtTgt && (pendDir == 1 ? High[0] >= pendTP : Low[0] <= pendTP);   // target reached before the fill
                bool expired = CurrentBar - pendBar >= ExpiryBars;
                bool kill    = expired || !tradeWin || tradesToday >= MaxTrades || ranAway;
                if (kill)
                {
                    if (entryOrder != null) CancelOrder(entryOrder);
                    pending   = false;
                    cancelNow = true;
                    cancelWhy = ranAway ? "target hit first" : !tradeWin ? "session end" : expired ? "expired" : "trade limit";
                    Inc(cCxTgt, pendSess, ranAway);
                }
            }

            // ---- liquidity pools
            if (IsPivotHigh(LiqLen, LiqLen)) AddLevel(bsl, High[LiqLen], CurrentBar - LiqLen, true, "BSL");
            if (IsPivotLow(LiqLen, LiqLen))  AddLevel(ssl, Low[LiqLen],  CurrentBar - LiqLen, false, "SSL");

            // Asia range high / low (added when the Asia session ends)
            if (inAsia && !prevInAsia)
            {
                asiaHi = High[0]; asiaLo = Low[0];
                asiaHiBar = CurrentBar; asiaLoBar = CurrentBar;
            }
            else if (inAsia)
            {
                if (High[0] > asiaHi) { asiaHi = High[0]; asiaHiBar = CurrentBar; }
                if (Low[0]  < asiaLo) { asiaLo = Low[0];  asiaLoBar = CurrentBar; }
            }
            if (UseHTFLiq && !inAsia && prevInAsia && !double.IsNaN(asiaHi))
            {
                AddLevel(bsl, asiaHi, asiaHiBar, true, "BSL Asia H");
                AddLevel(ssl, asiaLo, asiaLoBar, false, "SSL Asia L");
            }

            // previous trading-day high / low (added at the day roll)
            if (newDay)
            {
                if (UseHTFLiq && !double.IsNaN(dayHi))
                {
                    AddLevel(bsl, dayHi, dayHiBar, true, "BSL PDH");
                    AddLevel(ssl, dayLo, dayLoBar, false, "SSL PDL");
                }
                dayHi = High[0]; dayLo = Low[0];
                dayHiBar = CurrentBar; dayLoBar = CurrentBar;
            }
            else
            {
                if (double.IsNaN(dayHi) || High[0] > dayHi) { dayHi = High[0]; dayHiBar = CurrentBar; }
                if (double.IsNaN(dayLo) || Low[0]  < dayLo) { dayLo = Low[0];  dayLoBar = CurrentBar; }
            }

            // drop stale levels
            while (bsl.Count > 0 && CurrentBar - bsl[0].Bar > LiqAge) RemoveLevel(bsl, 0);
            while (ssl.Count > 0 && CurrentBar - ssl[0].Bar > LiqAge) RemoveLevel(ssl, 0);

            // sweeps (wick through an untouched level)
            bool bslSwept = false, sslSwept = false;
            for (int i = bsl.Count - 1; i >= 0; i--)
                if (High[0] > bsl[i].Price) { bslSwept = true; RemoveLevel(bsl, i); }
            for (int i = ssl.Count - 1; i >= 0; i--)
                if (Low[0] < ssl[i].Price) { sslSwept = true; RemoveLevel(ssl, i); }

            // ---- internal structure
            if (IsPivotHigh(MsLen, MsLen)) { lastSH = High[MsLen]; lastSHBar = CurrentBar - MsLen; }
            if (IsPivotLow(MsLen, MsLen))  { lastSL = Low[MsLen];  lastSLBar = CurrentBar - MsLen; }

            // ---- sweep -> MSS state machines
            if (bslSwept && !bearArmed && !double.IsNaN(lastSL))
            {
                Inc(cSweep, curSess, true);
                bearArmed = true;
                bearExt = High[0]; bearExtBar = CurrentBar;
                bearMss = lastSL;  bearMssBar = lastSLBar;
            }
            else if (bearArmed && High[0] > bearExt)
            {
                bearExt = High[0]; bearExtBar = CurrentBar;
                bearMss = lastSL;  bearMssBar = lastSLBar;
            }

            if (sslSwept && !bullArmed && !double.IsNaN(lastSH))
            {
                Inc(cSweep, curSess, true);
                bullArmed = true;
                bullExt = Low[0];  bullExtBar = CurrentBar;
                bullMss = lastSH;  bullMssBar = lastSHBar;
            }
            else if (bullArmed && Low[0] < bullExt)
            {
                bullExt = Low[0];  bullExtBar = CurrentBar;
                bullMss = lastSH;  bullMssBar = lastSHBar;
            }

            if (bearArmed && CurrentBar - bearExtBar > MssWindow) bearArmed = false;
            if (bullArmed && CurrentBar - bullExtBar > MssWindow) bullArmed = false;

            bool bearMSS = bearArmed && CurrentBar > bearExtBar && Close[0] < bearMss;
            bool bullMSS = bullArmed && CurrentBar > bullExtBar && Close[0] > bullMss;

            // ---- filters
            bool   biasReady = CurrentBars[1] > BiasLen;
            double htfC      = biasReady ? Closes[1][0] : double.NaN;   // last closed bias-timeframe candle
            double htfE      = biasReady ? biasEma[0]   : double.NaN;
            bool   biasUp    = !UseBias || (biasReady && htfC > htfE);
            bool   biasDn    = !UseBias || (biasReady && htfC < htfE);
            bool   dispOK    = !UseDisp || Math.Abs(Close[0] - Open[0]) >= (curSess == 1 ? AsiaDispMult : DispMult) * atr[0];

            // ---- setup evaluation
            bool   setupOK = false;
            int    setupDir = 0;
            double sEntry = 0, sSL = 0, sTP = 0;
            string sWhy = "";
            double dFvgTop = double.NaN, dFvgBot = 0, dZoneTop = double.NaN, dZoneBot = 0, dMssLvl = 0;
            int    dFvgLeft = 0, dZoneLeft = 0, dMssLeft = 0;
            string dZoneTxt = "";
            double nbTop = double.NaN, nbBot = 0;     // breaker of this bar's MSS (session boxes)
            int    nbLeft = -1, nbDir = 0;

            int  asiaUsed   = SessCountOrders ? asiaOrders : asiaTrades;
            int  nyUsed     = SessCountOrders ? nyOrders : nyTrades;
            int  sessTrades = curSess == 1 ? asiaUsed : curSess == 2 ? nyUsed : 0;
            bool canTrade   = tradeWin && Position.MarketPosition == MarketPosition.Flat && tradesToday < MaxTrades && sessTrades < MaxPerSess;
            double minFvg   = MinFvgPts * ps;
            int    sOffB    = sOff;                  // breakers only from candles after the session start
            double risk;

            if (bearMSS)
            {
                bearArmed = false;
                Inc(cMss, curSess, true);
                int d  = CurrentBar - bearExtBar;
                int fd = Math.Min(d, sOff);                               // all 3 FVG candles after the session start
                double fTop, fBot; int fK;
                bool fvgOK = FindFvg(false, fd, minFvg, sessHi, FvgNearPts * ps, out fTop, out fBot, out fK);
                int  obOff = LastCandle(d, ObDepth, true);                // last up-close candle before the drop
                double brkTop, brkBot; int brkOld;
                int  brkOff = PickBreaker(CurrentBar - bearMssBar, d, sOffB, BrkDepth, false, BrkRun, out brkTop, out brkBot, out brkOld);
                bool brkOK  = brkOff >= 0 && brkBot > Close[0] && brkBot < bearExt;
                if (brkOK && curSess != 0) { nbTop = brkTop; nbBot = brkBot; nbLeft = CurrentBar - brkOld; nbDir = -1; }
                bool obOK   = obOff >= 0;
                Inc(rjPat, curSess, tradeWin && !(fvgOK || brkOK));
                if (fvgOK || brkOK)                                          // FVG or breaker present
                {
                    bool useBrk = brkOK && (BreakerEntry || !fvgOK);          // breaker body if no FVG
                    double e     = useBrk ? brkBot : (fTop + fBot) / 2;             // else FVG midpoint
                    double raw   = bearExt + SlBufPts * ps - e;
                    double dist  = Math.Min(raw, MaxSlPts * ps);
                    risk         = RiskInPoints ? dist / ps : dist * Instrument.MasterInstrument.PointValue * Contracts;
                    bool capOK   = !SkipCapped || raw <= MaxSlPts * ps;
                    bool rrOK    = MinRR <= 0 || (dist > 0 && TpPts * ps / dist >= MinRR);
                    double legX  = LegExtreme(-1, d);                          // lowest low since the sweep
                    bool pdOK    = !UsePD || e >= (bearExt + legX) / 2;          // sell from premium
                    bool tgtOK   = !CancelAtTgt || legX > e - TpPts * ps;       // target not reached yet
                    bool priceOK = e > Close[0] && dist > 0 && risk <= MaxRisk + 1e-9;
                    if (tradeWin)
                    {
                        Inc(rjBias, curSess, !biasDn);
                        Inc(rjDisp, curSess, !dispOK);
                        Inc(rjPD, curSess, !pdOK);
                        Inc(rjStop, curSess, !capOK);
                        Inc(rjRR, curSess, !rrOK);
                        Inc(rjTgt, curSess, !tgtOK);
                        Inc(rjOther, curSess, !priceOK);
                    }
                    if (priceOK && rrOK && pdOK && tgtOK && biasDn && dispOK && capOK)
                    {
                        setupOK  = true;
                        setupDir = -1;
                        sEntry   = Rnd(e);
                        sSL      = Rnd(e + dist);
                        sTP      = Rnd(e - TpPts * ps);
                        sWhy     = useBrk ? "Breaker body" : "FVG 50%";
                    }
                    if (fvgOK) { dFvgTop = fTop; dFvgBot = fBot; dFvgLeft = CurrentBar - fK - 2; }
                    if (brkOK) { dZoneTop = brkTop; dZoneBot = brkBot; dZoneLeft = CurrentBar - brkOld; dZoneTxt = "Bear breaker"; }
                    else if (obOK) { dZoneTop = High[obOff]; dZoneBot = Low[obOff]; dZoneLeft = CurrentBar - obOff; dZoneTxt = "Bear OB"; }
                    dMssLvl = bearMss; dMssLeft = bearMssBar;
                }
            }

            if (bullMSS && !setupOK)
            {
                bullArmed = false;
                Inc(cMss, curSess, true);
                int d  = CurrentBar - bullExtBar;
                int fd = Math.Min(d, sOff);                               // all 3 FVG candles after the session start
                double fTop, fBot; int fK;
                bool fvgOK = FindFvg(true, fd, minFvg, sessLo, FvgNearPts * ps, out fTop, out fBot, out fK);
                int  obOff = LastCandle(d, ObDepth, false);               // last down-close candle before the rally
                double brkTop, brkBot; int brkOld;
                int  brkOff = PickBreaker(CurrentBar - bullMssBar, d, sOffB, BrkDepth, true, BrkRun, out brkTop, out brkBot, out brkOld);
                bool brkOK  = brkOff >= 0 && brkTop < Close[0] && brkTop > bullExt;
                if (brkOK && curSess != 0) { nbTop = brkTop; nbBot = brkBot; nbLeft = CurrentBar - brkOld; nbDir = 1; }
                bool obOK   = obOff >= 0;
                Inc(rjPat, curSess, tradeWin && !(fvgOK || brkOK));
                if (fvgOK || brkOK)                                          // FVG or breaker present
                {
                    bool useBrk = brkOK && (BreakerEntry || !fvgOK);          // breaker body if no FVG
                    double e     = useBrk ? brkTop : (fTop + fBot) / 2;             // else FVG midpoint
                    double raw   = e - (bullExt - SlBufPts * ps);
                    double dist  = Math.Min(raw, MaxSlPts * ps);
                    risk         = RiskInPoints ? dist / ps : dist * Instrument.MasterInstrument.PointValue * Contracts;
                    bool capOK   = !SkipCapped || raw <= MaxSlPts * ps;
                    bool rrOK    = MinRR <= 0 || (dist > 0 && TpPts * ps / dist >= MinRR);
                    double legX  = LegExtreme(1, d);                          // highest high since the sweep
                    bool pdOK    = !UsePD || e <= (bullExt + legX) / 2;          // buy from discount
                    bool tgtOK   = !CancelAtTgt || legX < e + TpPts * ps;       // target not reached yet
                    bool priceOK = e < Close[0] && dist > 0 && risk <= MaxRisk + 1e-9;
                    if (tradeWin)
                    {
                        Inc(rjBias, curSess, !biasUp);
                        Inc(rjDisp, curSess, !dispOK);
                        Inc(rjPD, curSess, !pdOK);
                        Inc(rjStop, curSess, !capOK);
                        Inc(rjRR, curSess, !rrOK);
                        Inc(rjTgt, curSess, !tgtOK);
                        Inc(rjOther, curSess, !priceOK);
                    }
                    if (priceOK && rrOK && pdOK && tgtOK && biasUp && dispOK && capOK)
                    {
                        setupOK  = true;
                        setupDir = 1;
                        sEntry   = Rnd(e);
                        sSL      = Rnd(e - dist);
                        sTP      = Rnd(e + TpPts * ps);
                        sWhy     = useBrk ? "Breaker body" : "FVG 50%";
                    }
                    if (fvgOK) { dFvgTop = fTop; dFvgBot = fBot; dFvgLeft = CurrentBar - fK - 2; }
                    if (brkOK) { dZoneTop = brkTop; dZoneBot = brkBot; dZoneLeft = CurrentBar - brkOld; dZoneTxt = "Bull breaker"; }
                    else if (obOK) { dZoneTop = High[obOff]; dZoneBot = Low[obOff]; dZoneLeft = CurrentBar - obOff; dZoneTxt = "Bull OB"; }
                    dMssLvl = bullMss; dMssLeft = bullMssBar;
                }
            }

            // ---- order placement
            bool placed = false;
            Inc(rjLim, curSess, setupOK && tradeWin && !canTrade);
            if (setupOK && canTrade)
            {
                if (entryOrder != null) CancelOrder(entryOrder);           // a fresh setup replaces an older unfilled one
                setupId++;
                string sig = (setupDir == 1 ? "Long" : "Short") + setupId;
                entrySignal = sig;
                SetStopLoss(sig, CalculationMode.Price, sSL, false);
                SetProfitTarget(sig, CalculationMode.Price, sTP);
                entryOrder = setupDir == 1
                    ? EnterLongLimit(0, true, Contracts, sEntry, sig)
                    : EnterShortLimit(0, true, Contracts, sEntry, sig);
                pending   = true;
                pendDir   = setupDir;
                pendBar   = CurrentBar;
                pendSess  = curSess;
                pendEntry = sEntry;
                pendSL    = sSL;
                pendTP    = sTP;
                pendWhy   = sWhy;
                placed    = true;
                if (curSess == 1) asiaOrders++;
                else if (curSess == 2) nyOrders++;
                Inc(cTaken, curSess, true);
                if (State == State.Realtime)
                    Alert("ictSetup" + setupId, Priority.High,
                        Instrument.FullName + (setupDir == 1 ? " BUY limit " : " SELL limit ") + Px(sEntry) +
                        " | SL " + Px(sSL) + " | TP " + Px(sTP) + " | " + sWhy,
                        NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 10, Brushes.Black, Brushes.Yellow);
            }

            // ---- breakeven: once price is BeTrigPts in profit, move the stop to entry (+ offset)
            double beMoved = double.NaN;
            if (Position.MarketPosition == MarketPosition.Flat)
                beDone = false;
            else if (UseBE && !beDone && CurrentBar > fillBar)
            {
                double ep  = Position.AveragePrice;
                bool   isL = Position.MarketPosition == MarketPosition.Long;
                bool   hit = isL ? High[0] >= ep + BeTrigPts * ps : Low[0] <= ep - BeTrigPts * ps;
                if (hit)
                {
                    double beStop = Rnd(isL ? ep + BeOffPts * ps : ep - BeOffPts * ps);
                    if (isL ? Close[0] <= beStop : Close[0] >= beStop)
                    {
                        if (isL) ExitLong("BE", posSignal); else ExitShort("BE", posSignal);   // already back through entry
                    }
                    else
                        SetStopLoss(posSignal, CalculationMode.Price, beStop, false);
                    beDone  = true;
                    beMoved = beStop;
                }
            }

            if (FlatAtEnd && !inTradeSess && Position.MarketPosition != MarketPosition.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long) ExitLong("Session end", posSignal);
                else ExitShort("Session end", posSignal);
            }

            // ================================================================ visuals
            // session boxes: start to end of each session, high to low
            if (ShowSessBox)
            {
                if (curSess != 0 && curSess != prevSess)
                {
                    sessBoxTag   = "sess" + CurrentBar;
                    sessBoxStart = CurrentBar;
                    Draw.Text(this, sessBoxTag + "t", false, curSess == 1 ? "Asia" : "New York", 0, High[0], 14,
                        curSess == 1 ? Brushes.MediumPurple : Brushes.DodgerBlue, smallFont, TextAlignment.Left,
                        Brushes.Transparent, Brushes.Transparent, 0);
                }
                if (curSess != 0 && sessBoxStart >= 0)
                {
                    Brush sc = curSess == 1 ? Brushes.MediumPurple : Brushes.DodgerBlue;
                    Draw.Rectangle(this, sessBoxTag, false, CurrentBar - sessBoxStart, sessHi, 0, sessLo, sc, sc, 8);
                }
            }

            // session FVG / breaker boxes: found only after the session start, drawn only inside
            // the session; each box ends when the FVG is filled / the breaker is broken, or at the session end
            if (curSess == 0 || curSess != prevSess)
                sessZones.Clear();                                 // session ended: boxes stop at its last candle
            else
                for (int i = sessZones.Count - 1; i >= 0; i--)
                {
                    SessZone z = sessZones[i];
                    Draw.Rectangle(this, z.Tag, false, CurrentBar - z.Left, z.Top, 0, z.Bot, z.Fill, z.Fill, 15);
                    bool done = z.Kind == 0 ? (z.Dir == 1 ? Low[0] <= z.Edge : High[0] >= z.Edge)
                                            : (z.Dir == 1 ? Close[0] < z.Edge : Close[0] > z.Edge);
                    if (done) sessZones.RemoveAt(i);
                }
            if (ShowSessFvg && curSess != 0 && sessStartBar >= 0 && CurrentBar - 2 >= sessStartBar)
            {
                if (Low[0] > High[2] && Low[0] - High[2] >= minFvg)
                    AddSessZone(CurrentBar - 2, Low[0], High[2], 0, 1, High[2], "Bull FVG", Brushes.LimeGreen);
                if (High[0] < Low[2] && Low[2] - High[0] >= minFvg)
                    AddSessZone(CurrentBar - 2, Low[2], High[0], 0, -1, Low[2], "Bear FVG", Brushes.Orange);
            }
            if (ShowSessBrk && curSess != 0 && !double.IsNaN(nbTop))
            {
                if (nbDir == -1 && nbLeft != lastBrkB)
                {
                    AddSessZone(nbLeft, nbTop, nbBot, 1, -1, nbTop, "Bear breaker", Brushes.Red);
                    lastBrkB = nbLeft;
                }
                else if (nbDir == 1 && nbLeft != lastBrkU)
                {
                    AddSessZone(nbLeft, nbTop, nbBot, 1, 1, nbBot, "Bull breaker", Brushes.Teal);
                    lastBrkU = nbLeft;
                }
            }

            // FVG and breaker / OB boxes run only while the entry order is waiting
            if (zLive)
            {
                if (zFvgTag != "")  Draw.Rectangle(this, zFvgTag, false, CurrentBar - zFvgLeft, zFvgTop, 0, zFvgBot, Brushes.Orange, Brushes.Orange, 15);
                if (zZoneTag != "") Draw.Rectangle(this, zZoneTag, false, CurrentBar - zZoneLeft, zZoneTop, 0, zZoneBot, zBrush, zBrush, 15);
                if (!pending) zLive = false;
            }
            if (ShowDraw && placed)
            {
                zBrush = setupDir == 1 ? Brushes.Teal : Brushes.Red;
                string id = "set" + setupId;
                Draw.Line(this, id + "mss", false, CurrentBar - dMssLeft, dMssLvl, 0, dMssLvl, zBrush, DashStyleHelper.Dash, 1);
                Draw.Text(this, id + "msst", false, "MSS", 0, dMssLvl, 8, zBrush, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
                zFvgTag = ""; zZoneTag = "";
                if (!double.IsNaN(dFvgTop) && !ShowSessFvg)               // else drawn by the session boxes
                {
                    zFvgTag = id + "fvg"; zFvgLeft = dFvgLeft; zFvgTop = dFvgTop; zFvgBot = dFvgBot;
                    Draw.Rectangle(this, zFvgTag, false, CurrentBar - zFvgLeft, zFvgTop, 0, zFvgBot, Brushes.Orange, Brushes.Orange, 15);
                    Draw.Text(this, zFvgTag + "t", false, "FVG", CurrentBar - zFvgLeft, zFvgTop, 8, Brushes.Orange, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
                }
                if (!double.IsNaN(dZoneTop) && !(ShowSessBrk && dZoneTxt.Contains("breaker")))
                {
                    zZoneTag = id + "zone"; zZoneLeft = dZoneLeft; zZoneTop = dZoneTop; zZoneBot = dZoneBot;
                    Draw.Rectangle(this, zZoneTag, false, CurrentBar - zZoneLeft, zZoneTop, 0, zZoneBot, zBrush, zBrush, 15);
                    Draw.Text(this, zZoneTag + "t", false, dZoneTxt, CurrentBar - zZoneLeft, zZoneBot, -8, zBrush, smallFont, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
                }
                zLive = true;
            }

            // entry / SL / TP with prices
            if (tLive && !tFilled && cancelNow)
                FinishTrade((tDir == 1 ? "BUY LIMIT " : "SELL LIMIT ") + Px(tEntry) + "  cancelled (" + cancelWhy + ")", Brushes.Gray);
            if (tLive && !tFilled && fillNow)
            {
                tFilled = true;
                tText   = (tDir == 1 ? "BUY " : "SELL ") + Px(fillPrice) + "  filled";
                if (ShowLevels)
                {
                    if (tDir == 1) Draw.ArrowUp(this, tId + "fa", false, 0, Low[0] - 2 * TickSize, Brushes.DodgerBlue);
                    else           Draw.ArrowDown(this, tId + "fa", false, 0, High[0] + 2 * TickSize, Brushes.DodgerBlue);
                }
            }
            if (tLive && tFilled && !double.IsNaN(beMoved))
            {
                tSLOld     = tSL;
                tSLMoveBar = CurrentBar;
                tSL        = beMoved;
                tSLText    = "SL " + Px(beMoved) + "  (moved to BE)";
            }
            if (placed)
            {
                if (tLive)
                    FinishTrade((tDir == 1 ? "BUY LIMIT " : "SELL LIMIT ") + Px(tEntry) + "  replaced", Brushes.Gray);
                tId     = "trd" + setupId;
                tLive   = true;
                tFilled = false;
                tStart  = CurrentBar;
                tDir    = setupDir;
                tEntry  = sEntry; tSL = sSL; tTP = sTP; tSLOld = double.NaN;
                double rr = Math.Abs(sTP - sEntry) / Math.Abs(sEntry - sSL);
                tText   = (setupDir == 1 ? "BUY LIMIT " : "SELL LIMIT ") + Px(sEntry) + "  | " + sWhy + "  | RR 1:" + rr.ToString("0.##");
                tSLText = "SL " + Px(sSL) + "  (-" + Pt(sEntry - sSL) + ")";
                tTPText = "TP " + Px(sTP) + "  (+" + Pt(sTP - sEntry) + ")";
                tTextBrush = Brushes.DodgerBlue;
            }
            if (tLive) DrawTrade();

            // panels (last bars only)
            if (ShowPanels && (State == State.Realtime || CurrentBar >= Count - 2))
                DrawPanels(curSess, tradeWin);

            prevInAsia = inAsia;
            prevSess   = curSess;
        }

        private void AddSessZone(int left, double top, double bot, int kind, int dir, double edge, string txt, Brush c)
        {
            SessZone z = new SessZone { Tag = "sz" + kind + (dir == 1 ? "u" : "d") + left, Left = left, Kind = kind, Dir = dir,
                                        Top = top, Bot = bot, Edge = edge, Fill = c };
            Draw.Rectangle(this, z.Tag, false, CurrentBar - left, top, 0, bot, c, c, 15);
            Draw.Text(this, z.Tag + "t", false, txt, CurrentBar - left, top, 8, c, smallFont, TextAlignment.Left,
                Brushes.Transparent, Brushes.Transparent, 0);
            sessZones.Add(z);
        }

        private void DrawPanels(int curSess, bool tradeWin)
        {
            // info (top right)
            var sb = new StringBuilder();
            sb.AppendLine("Session          " + (curSess == 1 ? "Asia" : curSess == 2 ? "New York" : "Closed"));
            sb.AppendLine("Trades today     " + tradesToday + " / " + MaxTrades);
            sb.AppendLine((SessCountOrders ? "Asia | NY orders " : "Asia | NY trades ") +
                (SessCountOrders ? asiaOrders : asiaTrades) + " / " + MaxPerSess + "  |  " + (SessCountOrders ? nyOrders : nyTrades) + " / " + MaxPerSess);
            sb.AppendLine("Pending          " + (pending ? (pendDir == 1 ? "BUY " : "SELL ") + Px(pendEntry) : "-"));
            sb.AppendLine("SL / TP          " + (pending ? Px(pendSL) + " / " + Px(pendTP) : "-"));
            sb.AppendLine("1 point =        " + PointSize + " price");
            sb.AppendLine("Point value      " + Instrument.MasterInstrument.PointValue);
            sb.Append    ("Trades this week " + tradesWeek);
            if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 5)
                sb.Append("\nWARNING          Built for the 5-minute chart");
            Draw.TextFixed(this, "pInfo", sb.ToString(), TextPosition.TopRight, Brushes.White, panelFont, Brushes.Gray, Brushes.Black, 70);

            // results (bottom right)
            string[] names = { "All trades", "Asia", "New York", "Buys", "Sells", "Breaker entry", "FVG entry" };
            sb.Clear();
            sb.AppendLine(string.Format("{0,-15}{1,7}{2,7}{3,10}{4,9}", "Group", "Trades", "Win %", "Net pts", "Avg pts"));
            for (int i = 0; i < 7; i++)
            {
                int n = stN[i];
                sb.AppendLine(string.Format("{0,-15}{1,7}{2,7}{3,10}{4,9}", names[i], n,
                    n > 0 ? (100.0 * stW[i] / n).ToString("0.0") : "-", stP[i].ToString("0.##"),
                    n > 0 ? (stP[i] / n).ToString("0.##") : "-"));
            }
            sb.AppendLine("Exits          TP " + exTP + "  SL " + exSL + "  BE " + exBE + "  Other " + exOther);
            int w = Math.Max(weeksSeen, 1);
            sb.Append("Per week (" + weeksSeen + " wks)  " + ((double)stN[0] / w).ToString("0.0") + " trades  " + (stP[0] / w).ToString("0.##") + " pts");
            Draw.TextFixed(this, "pStats", sb.ToString(), TextPosition.BottomRight, Brushes.White, panelFont, Brushes.Gray, Brushes.Black, 70);

            // skipped setups per session (bottom left)
            sb.Clear();
            sb.AppendLine(string.Format("{0,-34}{1,6}{2,10}{3,9}", "Skipped setups", "Asia", "New York", "Outside"));
            AddSkip(sb, "Liquidity sweeps", cSweep, true);
            AddSkip(sb, "MSS confirmed", cMss, true);
            AddSkip(sb, "No session FVG and no breaker", rjPat, false);
            AddSkip(sb, "Against HTF bias", rjBias, false);
            AddSkip(sb, "MSS candle too small", rjDisp, false);
            AddSkip(sb, "Entry not in premium / discount", rjPD, false);
            AddSkip(sb, "Stop wider than " + MaxSlPts + " pts", rjStop, false);
            AddSkip(sb, "Reward : risk below " + MinRR, rjRR, false);
            AddSkip(sb, "Target already reached after MSS", rjTgt, false);
            AddSkip(sb, "Price past entry / risk", rjOther, false);
            AddSkip(sb, "Trade limit or open trade", rjLim, false);
            AddSkip(sb, "Orders placed", cTaken, false);
            AddSkip(sb, "Orders filled", cFilled, false);
            AddSkip(sb, "Cancelled: target hit first", cCxTgt, false);
            sb.Append("One setup can fail several rules. Placed but not filled = cancelled.");
            Draw.TextFixed(this, "pSkip", sb.ToString(), TextPosition.BottomLeft, Brushes.White, panelFont, Brushes.Gray, Brushes.Black, 70);
        }

        // Lowest low (dir = -1) / highest high (dir = 1) from this bar back to the sweep bar (d bars ago)
        private double LegExtreme(int dir, int d)
        {
            double x = dir == -1 ? Low[0] : High[0];
            for (int i = 1; i <= d && i <= CurrentBar; i++)
                x = dir == -1 ? Math.Min(x, Low[i]) : Math.Max(x, High[i]);
            return x;
        }

        private static void AddSkip(StringBuilder sb, string txt, int[] a, bool showOut)
        {
            sb.AppendLine(string.Format("{0,-34}{1,6}{2,10}{3,9}", txt, a[1], a[2], showOut ? a[0].ToString() : "-"));
        }

        // ------------------------------------------------------------ properties
        #region Properties
        [NinjaScriptProperty]
        [Display(Name = "Asia session", Order = 1, GroupName = "1. Sessions (New York time, HHMM)")]
        public bool UseAsia { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "Asia start", Order = 2, GroupName = "1. Sessions (New York time, HHMM)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "Asia end", Order = 3, GroupName = "1. Sessions (New York time, HHMM)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "New York session", Order = 4, GroupName = "1. Sessions (New York time, HHMM)")]
        public bool UseNY { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York start", Order = 5, GroupName = "1. Sessions (New York time, HHMM)")]
        public int NYStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2400)]
        [Display(Name = "New York end", Order = 6, GroupName = "1. Sessions (New York time, HHMM)")]
        public int NYEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close an open trade when the session ends", Order = 7, GroupName = "1. Sessions (New York time, HHMM)")]
        public bool FlatAtEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0.0000001, double.MaxValue)]
        [Display(Name = "Point size (price units)", Description = "1.0 on gold: 1 point = $1.00 of price.", Order = 1, GroupName = "2. Risk & trade management")]
        public double PointSize { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Prefer breaker body when FVG and breaker", Description = "A setup needs an FVG or a breaker; the entry uses whichever is present. On: when both are present, enter at the breaker body instead of the FVG midpoint.", Order = 2, GroupName = "2. Risk & trade management")]
        public bool BreakerEntry { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, double.MaxValue)]
        [Display(Name = "Take profit (points)", Order = 3, GroupName = "2. Risk & trade management")]
        public double TpPts { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, double.MaxValue)]
        [Display(Name = "Max stop loss (points)", Order = 4, GroupName = "2. Risk & trade management")]
        public double MaxSlPts { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Stop buffer beyond the swing (points)", Order = 5, GroupName = "2. Risk & trade management")]
        public double SlBufPts { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Contracts per trade", Order = 6, GroupName = "2. Risk & trade management")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Max risk measured in points (off = account currency)", Order = 7, GroupName = "2. Risk & trade management")]
        public bool RiskInPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Max risk per trade", Description = "Currency: stop distance x point value x contracts (MGC: 15 pts x $10 x 1 = $150).", Order = 8, GroupName = "2. Risk & trade management")]
        public double MaxRisk { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", Order = 9, GroupName = "2. Risk & trade management")]
        public int MaxTrades { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max orders per session (Asia / New York)", Order = 10, GroupName = "2. Risk & trade management")]
        public int MaxPerSess { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Session limit counts every order placed (also cancelled ones)", Order = 11, GroupName = "2. Risk & trade management")]
        public bool SessCountOrders { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move stop to breakeven", Order = 12, GroupName = "2. Risk & trade management")]
        public bool UseBE { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, double.MaxValue)]
        [Display(Name = "Breakeven after price moves (points)", Order = 13, GroupName = "2. Risk & trade management")]
        public double BeTrigPts { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Breakeven offset beyond entry (points)", Order = 14, GroupName = "2. Risk & trade management")]
        public double BeOffPts { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Liquidity swing strength (bars each side)", Order = 1, GroupName = "3. Setup detection")]
        public int LiqLen { get; set; }

        [NinjaScriptProperty]
        [Range(10, int.MaxValue)]
        [Display(Name = "Liquidity lookback (bars)", Order = 2, GroupName = "3. Setup detection")]
        public int LiqAge { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Also use Asia high/low and previous-day high/low", Order = 3, GroupName = "3. Setup detection")]
        public bool UseHTFLiq { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Structure swing strength for MSS", Order = 4, GroupName = "3. Setup detection")]
        public int MsLen { get; set; }

        [NinjaScriptProperty]
        [Range(2, int.MaxValue)]
        [Display(Name = "Max bars from sweep to MSS", Order = 5, GroupName = "3. Setup detection")]
        public int MssWindow { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Min FVG size (points)", Order = 6, GroupName = "3. Setup detection")]
        public double MinFvgPts { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "FVG max distance from session high / low (points, 0 = off)", Order = 8, GroupName = "3. Setup detection")]
        public double FvgNearPts { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Order block search depth (bars)", Order = 9, GroupName = "3. Setup detection")]
        public int ObDepth { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Breaker search depth (bars)", Order = 10, GroupName = "3. Setup detection")]
        public int BrkDepth { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max candles in breaker", Order = 11, GroupName = "3. Setup detection")]
        public int BrkRun { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Cancel unfilled entry after (bars)", Order = 13, GroupName = "3. Setup detection")]
        public int ExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Higher-timeframe bias (buy above / sell below the EMA)", Order = 1, GroupName = "4. Filters")]
        public bool UseBias { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Bias timeframe (minutes)", Order = 2, GroupName = "4. Filters")]
        public int BiasMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Bias EMA length", Order = 3, GroupName = "4. Filters")]
        public int BiasLen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require displacement on the MSS candle", Order = 4, GroupName = "4. Filters")]
        public bool UseDisp { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "MSS candle body at least ATR(14) x (New York)", Order = 5, GroupName = "4. Filters")]
        public double DispMult { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "MSS candle body at least ATR(14) x (Asia)", Order = 6, GroupName = "4. Filters")]
        public double AsiaDispMult { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Min reward : risk (0 = off)", Order = 7, GroupName = "4. Filters")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Skip setup when the swing is beyond the max stop", Order = 8, GroupName = "4. Filters")]
        public bool SkipCapped { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Premium / discount entry (sell above, buy below the 50% of the sweep-to-MSS range)", Order = 9, GroupName = "4. Filters")]
        public bool UsePD { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel the entry if price reaches the target first", Order = 10, GroupName = "4. Filters")]
        public bool CancelAtTgt { get; set; }

        [Display(Name = "Session boxes", Order = 1, GroupName = "5. Visuals")]
        public bool ShowSessBox { get; set; }

        [Display(Name = "BSL / SSL liquidity lines", Order = 2, GroupName = "5. Visuals")]
        public bool ShowLiq { get; set; }

        [Display(Name = "Label liquidity lines", Order = 3, GroupName = "5. Visuals")]
        public bool ShowLiqText { get; set; }

        [Display(Name = "MSS / FVG / OB / breaker zones of each order", Order = 4, GroupName = "5. Visuals")]
        public bool ShowDraw { get; set; }

        [Display(Name = "Every FVG found in the session", Description = "All FVGs whose 3 candles are after the session start. The box ends when the gap is filled or the session ends.", Order = 5, GroupName = "5. Visuals")]
        public bool ShowSessFvg { get; set; }

        [Display(Name = "Every breaker block found in the session", Description = "The breaker of every MSS inside the session (candles after the session start). The box ends when price closes through it or the session ends.", Order = 6, GroupName = "5. Visuals")]
        public bool ShowSessBrk { get; set; }

        [Display(Name = "Entry / SL / TP with prices", Order = 7, GroupName = "5. Visuals")]
        public bool ShowLevels { get; set; }

        [Display(Name = "Info, results and skipped-setups panels", Order = 8, GroupName = "5. Visuals")]
        public bool ShowPanels { get; set; }
        #endregion
    }
}
