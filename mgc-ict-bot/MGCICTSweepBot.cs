// ════════════════════════════════════════════════════════════════════════════════
//  MGC ICT Liquidity-Sweep Bot  —  NinjaTrader 8 strategy (C# / NinjaScript)
//  Asia + New York, 1 trade per session (max 2 per day), 5-minute MGC chart.
//
//  Model (same rules for BUY and SELL):
//    1. Liquidity sweep first
//         • Sell-side (a low is taken, candle closes back above)  → only LONGS
//         • Buy-side  (a high is taken, candle closes back below) → only SHORTS
//    2. Market structure shift (MSS): a candle must CLOSE beyond the last swing high (longs)
//       or swing low (shorts) after the sweep
//    3. Once the session window is open, take the FIRST entry model that formed after the sweep:
//         • Fair Value Gap → limit order at the FVG midpoint (50%)
//         • Breaker Block  → consecutive same-colour candles (inside candles skipped),
//                            zone body-to-body, limit at its edge (fills on touch)
//    4. Stop = session low (long) / session high (short) + buffer, or 15 points,
//       whichever is closer. Target = 15 points.
//    5. One order per session. Unfilled order is cancelled at session end.
//
//  REVERSE MODE (on by default): every setup is traded the OPPOSITE way — a buy setup becomes a
//  SELL STOP at the same entry price (and vice versa); the stop and target are swapped.
//
//  All session times are New York time (converted automatically from your PC time zone).
//  Install: NinjaTrader 8 → New → NinjaScript Editor → Strategies → right-click → New Strategy,
//  name it MGCICTSweepBot, replace everything with this file, press F5 to compile.
// ════════════════════════════════════════════════════════════════════════════════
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
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

public enum MgcIctStopMode   { SessionHighLow, FixedPoints, SweepExtreme, SetupZone }
public enum MgcIctTargetMode { FixedPoints, RMultiple }
public enum MgcIctPriority   { FVG, Breaker }
public enum MgcIctBigStop    { CapAtMax, SkipSetup }
public enum MgcIctSizeMode   { FixedContracts, RiskPerTrade }

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MGCICTSweepBot : Strategy
    {
        // ───────────────────────────── helper types ─────────────────────────────
        private class Liq
        {
            public string Name;
            public double Price;
            public int    SrcBar;
            public bool   IsHigh;
            public bool   Swept;
            public string Tag;
        }

        // Tracks the high/low of a session window and "locks" them when the window closes.
        private class RangeTracker
        {
            private double curH = double.NaN, curL = double.NaN;
            private int    curHB = -1, curLB = -1;
            private bool   prevIn;
            public double  H = double.NaN, L = double.NaN;
            public int     HB = -1, LB = -1;
            public DateTime LockTime = DateTime.MinValue;
            public bool    LockedNow;

            public void Update(bool inS, double high, double low, int bar, DateTime t)
            {
                LockedNow = false;
                if (inS && !prevIn)
                {
                    curH = high; curL = low; curHB = bar; curLB = bar;
                }
                else if (inS)
                {
                    if (double.IsNaN(curH) || high > curH) { curH = high; curHB = bar; }
                    if (double.IsNaN(curL) || low < curL)  { curL = low;  curLB = bar; }
                }
                if (!inS && prevIn && !double.IsNaN(curH))
                {
                    H = curH; L = curL; HB = curHB; LB = curLB;
                    LockTime = t; LockedNow = true;
                }
                prevIn = inS;
            }
        }

        // ───────────────────────────── state ─────────────────────────────
        private TimeZoneInfo nyTz;
        private RangeTracker nyRange, asiaRange, lonRange;

        // previous (CME) day high / low — the trading day starts 18:00 New York
        private DateTime lastTradingDay = DateTime.MinValue;
        private double dH = double.NaN, dL = double.NaN, pdH = double.NaN, pdL = double.NaN;
        private int    dHB = -1, dLB = -1, pdHB = -1, pdLB = -1;
        private DateTime pdLockTime = DateTime.MinValue;

        private double dayStartNet;
        private int    dayFills;

        // candle clusters for breakers
        private int    lastDir;
        private double bullTop = double.NaN, bullBot = double.NaN, bearTop = double.NaN, bearBot = double.NaN;
        private int    bullStart = -1, bearStart = -1;

        // session cycle
        private int    prevCycle;
        private bool   prevInTrade, prevTradeRaw, endDone;
        private double sessHi = double.NaN, sessLo = double.NaN;

        private int    cycState;            // 0 scanning, 1 order placed, 2 done for this session
        private int    bias;                // 1 long (sell-side swept), -1 short (buy-side swept)
        private double sweepExt = double.NaN;
        private int    sweepBar = -1;
        private string sweepName = "";
        private double candTop = double.NaN, candBot = double.NaN;
        private int    candStart = -1, candRef = -1;
        private double mssLvl = double.NaN;                 // swing that must be broken for the MSS
        private int    mssSrcBar = -1;
        private bool   mssDone;
        private double cfTop = double.NaN, cfBot = double.NaN;  // first FVG candidate after the sweep
        private int    cfLeft = -1, cfBar = -1, cbBar = -1;   // cbBar = candle that confirmed the breaker
        private double lastSH = double.NaN, lastSL = double.NaN;
        private int    lastSHBar = -1, lastSLBar = -1;
        private List<Liq> levels = new List<Liq>();
        private int    levelId;

        // live trade
        private bool   tradeLive, tradeFilled, fillEvent, flatSent;
        private int    tDir, sDir, eQty, armBar = -1, tradeId;   // tDir = actual trade, sDir = setup direction
        private double cxPx;                                     // setup target: cancel if reached before fill
        private bool   eRev;
        private double ePx, slPx, tpPx;
        private string eSetup = "", zoneTag = "", eid = "";
        private int    zoneLeft;
        private double zoneTop, zoneBot;
        private bool   zoneIsFvg;
        private Order  entryOrder;

        // drawing resources
        private Brush buyBrush, sellBrush, fvgBrush, brkBrush, asiaBg, nyBg, greyBrush;
        private SimpleFont fontSmall, fontBold;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description                  = "ICT liquidity sweep → first FVG (50%) or breaker block entry. MGC, 5-min, Asia + New York, 1 trade per session.";
                Name                         = "MGCICTSweepBot";
                Calculate                    = Calculate.OnBarClose;
                EntriesPerDirection          = 1;
                EntryHandling                = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds    = 30;
                IsFillLimitOnTouch           = true;
                MaximumBarsLookBack          = MaximumBarsLookBack.Infinite;
                OrderFillResolution          = OrderFillResolution.Standard;
                Slippage                     = 1;
                StartBehavior                = StartBehavior.WaitUntilFlat;
                TimeInForce                  = TimeInForce.Gtc;
                TraceOrders                  = false;
                RealtimeErrorHandling        = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling           = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade          = 5;
                IsInstantiatedOnEachOptimizationIteration = true;

                // sessions (New York time, HHMM; 0 = midnight)
                UseAsia = true;  AsiaStart = 2000; AsiaEnd = 0;    AsiaWatch = 1800;
                UseNY   = true;  NyStart   = 700;  NyEnd   = 1100; NyWatch   = 0;
                // liquidity
                AsiaUseNY = true; AsiaUsePD = true; NyUseAsia = true; NyUseLondon = true; NyUsePD = true;
                NyRangeStart = 700;    NyRangeEnd = 1700;
                AsiaRangeStart = 2000; AsiaRangeEnd = 0;
                LondonStart = 200;     LondonEnd = 500;
                RequireCloseBack = true;
                // entry models
                UseFVG = true; MinFvgTicks = 3; NeedDisplacement = true;
                UseBreaker = true; BreakerLookback = 30;
                EntryPriority = MgcIctPriority.FVG;
                CancelIfTpBeforeFill = true; ReArm = false;
                UseMSS = true; SwingStrength = 2;
                ReverseTrades = true;
                // risk
                StopMode = MgcIctStopMode.SessionHighLow; StopBufferTicks = 2; FixedStopPoints = 15;
                TargetMode = MgcIctTargetMode.FixedPoints; TargetPoints = 15; RMultiple = 2;
                MinStopPoints = 1; MaxStopPoints = 15; BigStop = MgcIctBigStop.CapAtMax;
                SizeMode = MgcIctSizeMode.FixedContracts; Contracts = 1; RiskPerTrade = 200; MaxContracts = 10;
                // prop guards
                CloseAtSessionEnd = true; UseDailyLoss = true; DailyLossLimit = 500;
                UseHardFlatten = true; HardFlattenTime = 1655;
                // visuals
                ShowLevels = true; ShowSessionShading = true; ShowStatus = true;
            }
            else if (State == State.Configure)
            {
                nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            }
            else if (State == State.DataLoaded)
            {
                nyRange   = new RangeTracker();
                asiaRange = new RangeTracker();
                lonRange  = new RangeTracker();

                buyBrush  = MakeBrush(0x08, 0x99, 0x81);
                sellBrush = MakeBrush(0xF2, 0x36, 0x45);
                fvgBrush  = MakeBrush(0x29, 0x62, 0xFF);
                brkBrush  = MakeBrush(0x9C, 0x27, 0xB0);
                greyBrush = MakeBrush(0x78, 0x7B, 0x86);
                asiaBg    = MakeBrush(0xFF, 0x98, 0x00, 0x18);
                nyBg      = MakeBrush(0x29, 0x62, 0xFF, 0x18);
                fontSmall = new SimpleFont("Arial", 11);
                fontBold  = new SimpleFont("Arial", 11) { Bold = true };
            }
        }

        // ───────────────────────────── helpers ─────────────────────────────
        private static Brush MakeBrush(byte r, byte g, byte b, byte a = 0xFF)
        {
            SolidColorBrush br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }

        private DateTime ToNY(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified),
                                            Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int Mins(int hhmm) { return ((hhmm / 100) * 60 + hhmm % 100) % 1440; }

        // is minute-of-day m inside [start, end) ? handles windows that cross midnight
        private static bool InWin(int startHHMM, int endHHMM, int m)
        {
            int s = Mins(startHHMM), e = Mins(endHHMM);
            if (s == e) return false;
            return s < e ? (m >= s && m < e) : (m >= s || m < e);
        }

        private double Rnd(double p) { return Instrument.MasterInstrument.RoundToTickSize(p); }
        private string Fmt(double p) { return Instrument.MasterInstrument.FormatPrice(p); }
        private int    Ago(int bar)  { return Math.Max(0, Math.Min(CurrentBar, CurrentBar - bar)); }

        private void Note(string tag, string text, double y, bool above, Brush bg, Brush fg = null)
        {
            Draw.Text(this, tag, false, text, 0, y, above ? 22 : -22, fg ?? Brushes.White, fontBold,
                      TextAlignment.Center, bg, bg, 85);
        }

        private void AddLevel(string nm, double px, int srcB, bool isH)
        {
            if (double.IsNaN(px) || srcB < 0) return;
            Liq lv = new Liq { Name = nm, Price = px, SrcBar = srcB, IsHigh = isH, Tag = "MGC_lv_" + (levelId++) };
            levels.Add(lv);
            DrawLevel(lv);
        }

        private void DrawLevel(Liq lv)
        {
            if (!ShowLevels) return;
            Brush c = lv.IsHigh ? sellBrush : buyBrush;
            Draw.Line(this, lv.Tag, false, Ago(lv.SrcBar), lv.Price, 0, lv.Price, c,
                      lv.Swept ? DashStyleHelper.Dot : DashStyleHelper.Solid, 1);
            Draw.Text(this, lv.Tag + "_t", false, lv.Swept ? lv.Name + " swept" : lv.Name, 0, lv.Price,
                      lv.IsHigh ? 10 : -10, c, fontSmall, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private bool Fresh(DateTime lockT, DateTime nowNY)
        {
            return lockT != DateTime.MinValue && (nowNY - lockT).TotalHours <= 16;
        }

        // ───────────────────────────── order events ─────────────────────────────
        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (order.Name == "Long" || order.Name == "Short")
            {
                entryOrder = order;
                if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
                    entryOrder = null;
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order != null && (execution.Order.Name == "Long" || execution.Order.Name == "Short"))
                fillEvent = true;
        }

        // ───────────────────────────── main logic ─────────────────────────────
        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || CurrentBar < 3)
                return;

            int      barMin = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute ? BarsPeriod.Value : 5;
            DateTime endNY  = ToNY(Time[0]);                 // NinjaTrader time stamps are bar CLOSE times
            DateTime startNY = endNY.AddMinutes(-barMin);
            int m    = startNY.Hour * 60 + startNY.Minute;
            int mEnd = endNY.Hour * 60 + endNY.Minute;

            // ── session ranges (liquidity)
            nyRange.Update(InWin(NyRangeStart, NyRangeEnd, m), High[0], Low[0], CurrentBar, endNY);
            asiaRange.Update(InWin(AsiaRangeStart, AsiaRangeEnd, m), High[0], Low[0], CurrentBar, endNY);
            lonRange.Update(InWin(LondonStart, LondonEnd, m), High[0], Low[0], CurrentBar, endNY);

            // ── previous day high / low (CME day starts 18:00 NY)
            DateTime tradingDay = startNY.Hour >= 18 ? startNY.Date.AddDays(1) : startNY.Date;
            bool   newDay = tradingDay != lastTradingDay;
            double dHb4   = newDay ? double.NaN : dH;
            double dLb4   = newDay ? double.NaN : dL;
            if (newDay)
            {
                if (lastTradingDay != DateTime.MinValue)
                {
                    pdH = dH; pdL = dL; pdHB = dHB; pdLB = dLB; pdLockTime = endNY;
                }
                dH = High[0]; dL = Low[0]; dHB = CurrentBar; dLB = CurrentBar;
                lastTradingDay = tradingDay;
                dayStartNet = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
                dayFills = 0;
            }
            else
            {
                if (double.IsNaN(dH) || High[0] > dH) { dH = High[0]; dHB = CurrentBar; }
                if (double.IsNaN(dL) || Low[0] < dL)  { dL = Low[0];  dLB = CurrentBar; }
            }
            double dayPnL = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit - dayStartNet
                            + Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, Close[0]);
            bool dayLocked = UseDailyLoss && dayPnL <= -DailyLossLimit;

            // ── candle clusters (consecutive same colour, inside candles skipped, body to body)
            double pBullTop = bullTop, pBullBot = bullBot, pBearTop = bearTop, pBearBot = bearBot;
            int    pBullStart = bullStart, pBearStart = bearStart;
            bool isInside = High[0] <= High[1] && Low[0] >= Low[1];
            if (!isInside)
            {
                if (Close[0] > Open[0])
                {
                    if (lastDir == 1) { bullTop = Math.Max(bullTop, Close[0]); bullBot = Math.Min(bullBot, Open[0]); }
                    else              { bullTop = Close[0]; bullBot = Open[0]; bullStart = CurrentBar; }
                    lastDir = 1;
                }
                else if (Close[0] < Open[0])
                {
                    if (lastDir == -1) { bearTop = Math.Max(bearTop, Open[0]); bearBot = Math.Min(bearBot, Close[0]); }
                    else               { bearTop = Open[0]; bearBot = Close[0]; bearStart = CurrentBar; }
                    lastDir = -1;
                }
                else
                    lastDir = 0;
            }

            // ── swing points (for MSS): a high/low with SwingStrength lower/higher candles on each side
            int sw = SwingStrength;
            if (CurrentBar >= 2 * sw)
            {
                bool isPH = true, isPL = true;
                for (int i = 0; i <= 2 * sw; i++)
                {
                    if (i == sw) continue;
                    if (High[i] >= High[sw]) isPH = false;
                    if (Low[i] <= Low[sw])   isPL = false;
                }
                if (isPH) { lastSH = High[sw]; lastSHBar = CurrentBar - sw; }
                if (isPL) { lastSL = Low[sw];  lastSLBar = CurrentBar - sw; }
            }

            // ── session state
            bool inAsiaW = UseAsia && InWin(AsiaWatch, AsiaEnd, m);
            bool inNYW   = UseNY   && InWin(NyWatch, NyEnd, m);
            bool inAsiaT = UseAsia && InWin(AsiaStart, AsiaEnd, m);
            bool inNYT   = UseNY   && InWin(NyStart, NyEnd, m);
            int  curCycle = inAsiaW ? 1 : inNYW ? 2 : 0;
            bool newCycle = curCycle != 0 && curCycle != prevCycle;
            prevCycle = curCycle;
            bool inTrade = curCycle == 1 ? inAsiaT : curCycle == 2 ? inNYT : false;

            if (inTrade && !prevInTrade) { sessHi = High[0]; sessLo = Low[0]; }
            else if (inTrade)            { sessHi = Math.Max(sessHi, High[0]); sessLo = Math.Min(sessLo, Low[0]); }
            prevInTrade = inTrade;

            bool tradeRaw = inAsiaT || inNYT;
            bool lastBarOfSess = (inAsiaT && mEnd == Mins(AsiaEnd)) || (inNYT && mEnd == Mins(NyEnd));
            if (tradeRaw && !prevTradeRaw) endDone = false;
            bool endNow = !endDone && ((tradeRaw && lastBarOfSess) || (prevTradeRaw && !tradeRaw));
            if (endNow) endDone = true;
            prevTradeRaw = tradeRaw;

            // ── 1. fill / exit tracking
            if (tradeLive && !tradeFilled && fillEvent)
            {
                tradeFilled = true;
                dayFills++;
                Note("MGC_fill_" + tradeId, "FILLED", tDir == 1 ? Low[0] : High[0], tDir != 1, tDir == 1 ? buyBrush : sellBrush);
            }
            fillEvent = false;
            if (tradeLive && tradeFilled && Position.MarketPosition == MarketPosition.Flat)
            {
                double pnl = SystemPerformance.AllTrades.Count > 0
                             ? SystemPerformance.AllTrades[SystemPerformance.AllTrades.Count - 1].ProfitCurrency : 0;
                Note("MGC_res_" + tradeId, (pnl >= 0 ? "WIN +$" : "LOSS -$") + Math.Abs(pnl).ToString("0.00"),
                      tDir == 1 ? High[0] : Low[0], tDir == 1, pnl >= 0 ? buyBrush : sellBrush);
                tradeLive = false;
                if (cycState == 1) cycState = 2;
            }
            if (Position.MarketPosition == MarketPosition.Flat)
                flatSent = false;

            // ── 2. new session cycle → reset + liquidity levels
            if (newCycle)
            {
                levels.Clear();
                bias = 0; sweepExt = double.NaN; sweepBar = -1; sweepName = "";
                candTop = double.NaN; candBot = double.NaN; candStart = -1; candRef = -1;
                mssLvl = double.NaN; mssSrcBar = -1; mssDone = false; cfBar = -1; cbBar = -1;
                cycState = 0;
                if (curCycle == 1)
                {
                    if (AsiaUseNY && Fresh(nyRange.LockTime, endNY))
                    { AddLevel("NY High", nyRange.H, nyRange.HB, true); AddLevel("NY Low", nyRange.L, nyRange.LB, false); }
                    if (AsiaUsePD && Fresh(pdLockTime, endNY))
                    { AddLevel("PDH", pdH, pdHB, true); AddLevel("PDL", pdL, pdLB, false); }
                }
                else
                {
                    if (NyUseAsia && Fresh(asiaRange.LockTime, endNY))
                    { AddLevel("Asia High", asiaRange.H, asiaRange.HB, true); AddLevel("Asia Low", asiaRange.L, asiaRange.LB, false); }
                    if (NyUseLondon && Fresh(lonRange.LockTime, endNY))
                    { AddLevel("London High", lonRange.H, lonRange.HB, true); AddLevel("London Low", lonRange.L, lonRange.LB, false); }
                    if (NyUsePD && Fresh(pdLockTime, endNY))
                    {
                        if (double.IsNaN(dHb4) || dHb4 <= pdH) AddLevel("PDH", pdH, pdHB, true);   // skip if already taken today
                        if (double.IsNaN(dLb4) || dLb4 >= pdL) AddLevel("PDL", pdL, pdLB, false);
                    }
                }
            }
            else if (curCycle == 1)
            {
                if (AsiaUseNY && nyRange.LockedNow)
                { AddLevel("NY High", nyRange.H, nyRange.HB, true); AddLevel("NY Low", nyRange.L, nyRange.LB, false); }
                if (AsiaUsePD && newDay)
                { AddLevel("PDH", pdH, pdHB, true); AddLevel("PDL", pdL, pdLB, false); }
            }
            else if (curCycle == 2)
            {
                if (NyUseAsia && asiaRange.LockedNow)
                { AddLevel("Asia High", asiaRange.H, asiaRange.HB, true); AddLevel("Asia Low", asiaRange.L, asiaRange.LB, false); }
                if (NyUseLondon && lonRange.LockedNow)
                { AddLevel("London High", lonRange.H, lonRange.HB, true); AddLevel("London Low", lonRange.L, lonRange.LB, false); }
                if (NyUsePD && newDay)
                { AddLevel("PDH", pdH, pdHB, true); AddLevel("PDL", pdL, pdLB, false); }
            }

            // ── 3. guards: cancel pending order / flatten position
            string cancelWhy = "", flatWhy = "";
            bool pending = tradeLive && !tradeFilled;
            if (pending && CancelIfTpBeforeFill && CurrentBar > armBar &&
                ((sDir == 1 && High[0] >= cxPx) || (sDir == -1 && Low[0] <= cxPx)))
                cancelWhy = "TP reached before fill";
            if (endNow)
            {
                if (pending) cancelWhy = "Session over - not filled";
                if (CloseAtSessionEnd && Position.MarketPosition != MarketPosition.Flat) flatWhy = "Session end";
            }
            if (UseHardFlatten && mEnd == Mins(HardFlattenTime))
            {
                if (pending) cancelWhy = "Hard flatten time";
                if (Position.MarketPosition != MarketPosition.Flat) flatWhy = "Hard flatten time";
            }
            if (dayLocked)
            {
                if (pending) cancelWhy = "Daily loss limit";
                if (Position.MarketPosition != MarketPosition.Flat) flatWhy = "Daily loss limit";
            }

            if (cancelWhy != "")
            {
                if (entryOrder != null) CancelOrder(entryOrder);
                Note("MGC_cx_" + tradeId, "X " + cancelWhy, tDir == 1 ? High[0] : Low[0], tDir == 1, greyBrush);
                tradeLive = false;
                cycState = (ReArm && cancelWhy == "TP reached before fill") ? 0 : 2;
            }
            if (flatWhy != "" && !flatSent)
            {
                if (Position.MarketPosition == MarketPosition.Long)  ExitLong("Flat: " + flatWhy, "Long");
                if (Position.MarketPosition == MarketPosition.Short) ExitShort("Flat: " + flatWhy, "Short");
                flatSent = true;
            }

            // ── 4. liquidity levels & sweep detection
            if (curCycle != 0)
                foreach (Liq lv in levels)
                    if (!lv.Swept) DrawLevel(lv);

            if (curCycle != 0 && cycState == 0)
            {
                foreach (Liq lv in levels)
                {
                    if (lv.Swept) continue;
                    bool tookH = lv.IsHigh  && High[0] > lv.Price && (!RequireCloseBack || Close[0] < lv.Price);
                    bool tookL = !lv.IsHigh && Low[0]  < lv.Price && (!RequireCloseBack || Close[0] > lv.Price);
                    if (!tookH && !tookL) continue;
                    lv.Swept = true;
                    DrawLevel(lv);
                    bias      = tookL ? 1 : -1;
                    sweepExt  = tookL ? Low[0] : High[0];
                    sweepBar  = CurrentBar;
                    sweepName = lv.Name;
                    candTop   = tookL ? pBullTop : pBearTop;
                    candBot   = tookL ? pBullBot : pBearBot;
                    candStart = tookL ? pBullStart : pBearStart;
                    candRef   = CurrentBar;
                    mssLvl    = tookL ? lastSH : lastSL;
                    mssSrcBar = tookL ? lastSHBar : lastSLBar;
                    mssDone   = false; cfBar = -1; cbBar = -1;
                    Note("MGC_sw_" + CurrentBar + "_" + lv.Tag, (tookL ? "SSL SWEEP\n" : "BSL SWEEP\n") + lv.Name,
                          tookL ? Low[0] : High[0], !tookL, tookL ? buyBrush : sellBrush);
                }
                // keep the sweep extreme and breaker candidate up to date until an order is placed
                if (bias != 0 && sweepBar >= 0 && CurrentBar > sweepBar)
                {
                    if (bias == 1 && Low[0] < sweepExt)
                    {
                        sweepExt = Low[0]; candTop = pBullTop; candBot = pBullBot; candStart = pBullStart; candRef = CurrentBar;
                        mssLvl = lastSH; mssSrcBar = lastSHBar; mssDone = false; cfBar = -1; cbBar = -1;
                    }
                    if (bias == -1 && High[0] > sweepExt)
                    {
                        sweepExt = High[0]; candTop = pBearTop; candBot = pBearBot; candStart = pBearStart; candRef = CurrentBar;
                        mssLvl = lastSL; mssSrcBar = lastSLBar; mssDone = false; cfBar = -1; cbBar = -1;
                    }
                }
                if (bias != 0 && (candStart < 0 || candRef - candStart > BreakerLookback))
                { candTop = double.NaN; candBot = double.NaN; candStart = -1; }

                // market structure shift: a candle closes beyond the last swing high (long) / swing low (short)
                if (bias != 0 && !mssDone && !double.IsNaN(mssLvl) && CurrentBar > sweepBar &&
                    ((bias == 1 && Close[0] > mssLvl) || (bias == -1 && Close[0] < mssLvl)))
                {
                    mssDone = true;
                    if (UseMSS)
                    {
                        Brush mc = bias == 1 ? buyBrush : sellBrush;
                        Draw.Line(this, "MGC_mss_" + CurrentBar, false, Ago(mssSrcBar >= 0 ? mssSrcBar : CurrentBar - 1), mssLvl, 0, mssLvl,
                                  mc, DashStyleHelper.Dash, 2);
                        Draw.Text(this, "MGC_msst_" + CurrentBar, false, "MSS", 0, mssLvl, bias == 1 ? 10 : -10, mc, fontBold,
                                  TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
                    }
                }
            }

            // ── 5. entry models & order placement
            double h2 = High[2], l2 = Low[2];
            double minGap = MinFvgTicks * TickSize;
            bool fvgBull = Low[0] > h2 && (Low[0] - h2) >= minGap && (!NeedDisplacement || Close[1] > Open[1]);
            bool fvgBear = High[0] < l2 && (l2 - High[0]) >= minGap && (!NeedDisplacement || Close[1] < Open[1]);
            bool brkBull = !double.IsNaN(candTop) && Close[0] > candTop && Close[1] <= candTop;
            bool brkBear = !double.IsNaN(candBot) && Close[0] < candBot && Close[1] >= candBot;

            // entry candidates: first FVG / breaker formed inside the session after the sweep
            if (curCycle != 0 && cycState == 0 && bias != 0 && sweepBar >= 0)
            {
                // a candidate is used up if price already reached its entry before the order could be placed
                if (cfBar >= 0 && CurrentBar > cfBar)
                {
                    double cfMid = (cfTop + cfBot) / 2;
                    if ((bias == 1 && Low[0] <= cfMid) || (bias == -1 && High[0] >= cfMid)) cfBar = -1;
                }
                if (cbBar >= 0 && CurrentBar > cbBar &&
                    (candStart < 0 || (bias == 1 && Low[0] <= candTop) || (bias == -1 && High[0] >= candBot)))
                    cbBar = -1;
                if (inTrade && UseFVG && cfBar < 0 && CurrentBar - 2 >= sweepBar && (bias == 1 ? fvgBull : fvgBear))
                {
                    cfTop = bias == 1 ? Low[0] : l2;
                    cfBot = bias == 1 ? h2 : High[0];
                    cfLeft = CurrentBar - 2;
                    cfBar = CurrentBar;
                }
                if (inTrade && UseBreaker && cbBar < 0 && candStart >= 0 && CurrentBar > sweepBar && (bias == 1 ? brkBull : brkBear))
                    cbBar = CurrentBar;
            }

            bool canArm = curCycle != 0 && cycState == 0 && inTrade && !endNow && bias != 0 && sweepBar >= 0
                          && !tradeLive && Position.MarketPosition == MarketPosition.Flat && !dayLocked
                          && CurrentBar >= BarsRequiredToTrade && (!UseMSS || mssDone);
            if (canArm)
            {
                bool isL    = bias == 1;
                bool haveF  = cfBar >= 0;
                bool haveB  = cbBar >= 0 && candStart >= 0;
                string pick = haveF && haveB ? (cfBar < cbBar ? "FVG" : cbBar < cfBar ? "Breaker"
                                                : (EntryPriority == MgcIctPriority.FVG ? "FVG" : "Breaker"))
                            : haveF ? "FVG" : haveB ? "Breaker" : "";
                if (pick != "")
                {
                    bool   isFvg = pick == "FVG";
                    double zTop  = isFvg ? cfTop : candTop;
                    double zBot  = isFvg ? cfBot : candBot;
                    int    zLeft = isFvg ? cfLeft : candStart;
                    double ent   = Rnd(isFvg ? (zTop + zBot) / 2 : (isL ? zTop : zBot));
                    double buf   = StopBufferTicks * TickSize;
                    double slRaw;
                    switch (StopMode)
                    {
                        case MgcIctStopMode.FixedPoints:  slRaw = isL ? ent - FixedStopPoints : ent + FixedStopPoints; break;
                        case MgcIctStopMode.SweepExtreme: slRaw = isL ? sweepExt - buf : sweepExt + buf; break;
                        case MgcIctStopMode.SetupZone:    slRaw = isL ? zBot - buf : zTop + buf; break;
                        default:                          slRaw = isL ? sessLo - buf : sessHi + buf; break;
                    }
                    double sl   = Rnd(slRaw);
                    double risk = isL ? ent - sl : sl - ent;
                    if (risk > MaxStopPoints && BigStop == MgcIctBigStop.CapAtMax)   // stop capped (default 15 pts = $150 per MGC)
                    {
                        sl   = Rnd(isL ? ent - MaxStopPoints : ent + MaxStopPoints);
                        risk = isL ? ent - sl : sl - ent;
                    }
                    double tpDist = TargetMode == MgcIctTargetMode.FixedPoints ? TargetPoints : RMultiple * risk;
                    double tp     = Rnd(isL ? ent + tpDist : ent - tpDist);
                    int q = 0;
                    if (risk > 0)
                        q = SizeMode == MgcIctSizeMode.FixedContracts ? Contracts
                            : (int)Math.Floor(RiskPerTrade / (risk * Instrument.MasterInstrument.PointValue));
                    q = Math.Min(q, MaxContracts);
                    bool ok = risk > 0 && risk >= MinStopPoints && risk <= MaxStopPoints + TickSize && q >= 1;

                    if (ok)
                    {
                        // REVERSE mode: opposite direction, stop order at the same price, stop and target swapped
                        bool   goL   = ReverseTrades ? !isL : isL;
                        double oSl   = ReverseTrades ? tp : sl;
                        double oTp   = ReverseTrades ? sl : tp;
                        double oRisk = Math.Abs(ent - oSl);
                        if (ReverseTrades && SizeMode == MgcIctSizeMode.RiskPerTrade)
                            q = Math.Min((int)Math.Floor(RiskPerTrade / (oRisk * Instrument.MasterInstrument.PointValue)), MaxContracts);
                        q = Math.Max(q, 1);

                        tradeId++;
                        eid = goL ? "Long" : "Short";
                        SetStopLoss(eid, CalculationMode.Price, oSl, false);
                        SetProfitTarget(eid, CalculationMode.Price, oTp);
                        if (ReverseTrades)
                        {
                            if (goL) EnterLongStopMarket(0, true, q, ent, eid);
                            else     EnterShortStopMarket(0, true, q, ent, eid);
                        }
                        else
                        {
                            if (goL) EnterLongLimit(0, true, q, ent, eid);
                            else     EnterShortLimit(0, true, q, ent, eid);
                        }

                        tradeLive = true; tradeFilled = false; fillEvent = false;
                        tDir = goL ? 1 : -1; sDir = bias; cxPx = tp; eRev = ReverseTrades;
                        ePx = ent; slPx = oSl; tpPx = oTp; eQty = q; eSetup = pick;
                        armBar = CurrentBar; cycState = 1; cfBar = -1; cbBar = -1;
                        zoneLeft = zLeft; zoneTop = zTop; zoneBot = zBot; zoneIsFvg = isFvg;
                        zoneTag = "MGC_t" + tradeId;

                        Note(zoneTag + "_lbl", (goL ? "BUY " : "SELL ") + (ReverseTrades ? "STOP " : "LIMIT ") + Fmt(ent)
                              + "\nSL " + Fmt(oSl) + "   TP " + Fmt(oTp)
                              + "\n" + q + " x MGC  |  " + pick + (ReverseTrades ? " REVERSED" : "") + "  |  1:" + (Math.Abs(oTp - ent) / oRisk).ToString("0.##"),
                              isL ? Math.Max(zTop, High[0]) : Math.Min(zBot, Low[0]), isL, goL ? buyBrush : sellBrush);
                        DrawTrade();
                        Print(string.Format("{0} NY  {1} {2} {3} {4}  SL {5}  TP {6}  ({7}, sweep {8})",
                              endNY, goL ? "BUY" : "SELL", ReverseTrades ? "STOP" : "LIMIT", q, Fmt(ent), Fmt(oSl), Fmt(oTp), pick, sweepName));
                    }
                    else
                    {
                        if (isFvg) cfBar = -1; else cbBar = -1;
                        Note("MGC_skip_" + CurrentBar, pick + " skipped\nstop " + risk.ToString("0.##") + " pts",
                              isL ? Low[0] : High[0], !isL, greyBrush);
                    }
                }
            }

            // ── 6. extend drawings of the live trade
            if (tradeLive && CurrentBar > armBar)
                DrawTrade();

            // ── 7. session shading & status panel
            if (ShowSessionShading)
                BackBrush = inAsiaT ? asiaBg : inNYT ? nyBg : null;

            if (ShowStatus)
            {
                string sessTxt = curCycle == 1 ? "ASIA" + (inTrade ? " (open)" : " (watching)")
                               : curCycle == 2 ? "NEW YORK" + (inTrade ? " (open)" : " (watching)") : "Off-session";
                string biasTxt = curCycle == 0 ? "-" : bias != 0
                               ? (((bias == 1) != ReverseTrades) ? "LONG" : "SHORT") + (ReverseTrades ? " (reversed)" : "")
                                 + " - " + (bias == 1 ? "SSL" : "BSL") + " swept (" + sweepName + ")"
                               : "Waiting for liquidity sweep";
                string stTxt   = tradeLive ? (tradeFilled ? "IN TRADE" : eRev ? "Stop order working (REVERSED)" : "Limit order working")
                               : cycState == 2 ? "Done for this session"
                               : (curCycle != 0 && bias != 0)
                                 ? (UseMSS && !mssDone ? "Waiting for MSS (close " + (bias == 1 ? "above " : "below ") + (double.IsNaN(mssLvl) ? "-" : Fmt(mssLvl)) + ")"
                                    : inTrade ? "Looking for first FVG / Breaker" : "Waiting for session open")
                                 : "-";
                string ordTxt  = tradeLive ? (tDir == 1 ? "BUY " : "SELL ") + eQty + " @ " + Fmt(ePx) + "  SL " + Fmt(slPx) + "  TP " + Fmt(tpPx) : "-";
                string guard   = barMin != 5 ? "Use the 5-minute chart!" : dayLocked ? "DAILY LOSS LIMIT HIT" : "OK";
                string txt = "MGC ICT Bot   " + Instrument.MasterInstrument.Name + " " + barMin + "m"
                           + "\nSession : " + sessTxt
                           + "\nBias    : " + biasTxt
                           + "\nStatus  : " + stTxt
                           + "\nOrder   : " + ordTxt
                           + "\nToday   : " + dayFills + " trade(s) | P&L $" + dayPnL.ToString("#,##0.00")
                           + "\nGuard   : " + guard;
                Draw.TextFixed(this, "MGC_status", txt, TextPosition.TopRight, Brushes.White, fontSmall,
                               Brushes.DimGray, Brushes.Black, 75);
            }
        }

        // entry line + risk (red) / reward (green) boxes + setup zone, extended to the current bar
        private void DrawTrade()
        {
            int a = Ago(armBar);
            Brush zc = zoneIsFvg ? fvgBrush : brkBrush;
            Draw.Rectangle(this, zoneTag + "_zone", false, Ago(zoneLeft), zoneTop, 0, zoneBot, zc, zc, 20);
            Draw.Text(this, zoneTag + "_zt", false, zoneIsFvg ? "FVG" : "BREAKER", Ago(zoneLeft), zoneTop, 8, zc,
                      fontBold, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            if (zoneIsFvg)
                Draw.Line(this, zoneTag + "_mid", false, Ago(zoneLeft), (zoneTop + zoneBot) / 2, 0, (zoneTop + zoneBot) / 2,
                          zc, DashStyleHelper.Dash, 1);
            Draw.Rectangle(this, zoneTag + "_risk", false, a, ePx, 0, slPx, sellBrush, sellBrush, 15);
            Draw.Rectangle(this, zoneTag + "_rew",  false, a, ePx, 0, tpPx, buyBrush,  buyBrush,  15);
            Draw.Line(this, zoneTag + "_ent", false, a, ePx, 0, ePx, Brushes.White, DashStyleHelper.Solid, 2);
        }

        #region Properties
        // 1. Sessions
        [NinjaScriptProperty]
        [Display(Name = "Trade Asia session", Order = 1, GroupName = "1. Sessions (New York time, HHMM)")]
        public bool UseAsia { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia start", Order = 2, GroupName = "1. Sessions (New York time, HHMM)")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia end (0 = midnight)", Order = 3, GroupName = "1. Sessions (New York time, HHMM)")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia: watch for sweep from", Order = 4, GroupName = "1. Sessions (New York time, HHMM)")]
        public int AsiaWatch { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York session", Order = 5, GroupName = "1. Sessions (New York time, HHMM)")]
        public bool UseNY { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York start", Order = 6, GroupName = "1. Sessions (New York time, HHMM)")]
        public int NyStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York end", Order = 7, GroupName = "1. Sessions (New York time, HHMM)")]
        public int NyEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "New York: watch for sweep from", Order = 8, GroupName = "1. Sessions (New York time, HHMM)")]
        public int NyWatch { get; set; }

        // 2. Liquidity
        [NinjaScriptProperty]
        [Display(Name = "Asia: previous NY session High/Low", Order = 1, GroupName = "2. Liquidity (must be swept first)")]
        public bool AsiaUseNY { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Asia: previous day High/Low", Order = 2, GroupName = "2. Liquidity (must be swept first)")]
        public bool AsiaUsePD { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "New York: Asia High/Low", Order = 3, GroupName = "2. Liquidity (must be swept first)")]
        public bool NyUseAsia { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "New York: London High/Low", Order = 4, GroupName = "2. Liquidity (must be swept first)")]
        public bool NyUseLondon { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "New York: previous day High/Low", Order = 5, GroupName = "2. Liquidity (must be swept first)")]
        public bool NyUsePD { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY range start (liquidity for Asia)", Order = 6, GroupName = "2. Liquidity (must be swept first)")]
        public int NyRangeStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "NY range end", Order = 7, GroupName = "2. Liquidity (must be swept first)")]
        public int NyRangeEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia range start (liquidity for NY)", Order = 8, GroupName = "2. Liquidity (must be swept first)")]
        public int AsiaRangeStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Asia range end", Order = 9, GroupName = "2. Liquidity (must be swept first)")]
        public int AsiaRangeEnd { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London range start", Order = 10, GroupName = "2. Liquidity (must be swept first)")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "London range end", Order = 11, GroupName = "2. Liquidity (must be swept first)")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Sweep = wick through AND close back inside", Order = 12, GroupName = "2. Liquidity (must be swept first)")]
        public bool RequireCloseBack { get; set; }

        // 3. Entry models
        [NinjaScriptProperty]
        [Display(Name = "Fair Value Gap (limit at 50%)", Order = 1, GroupName = "3. Entry models")]
        public bool UseFVG { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Min FVG size (ticks)", Order = 2, GroupName = "3. Entry models")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "FVG middle candle must close in trade direction", Order = 3, GroupName = "3. Entry models")]
        public bool NeedDisplacement { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker block (body-to-body, limit on touch)", Order = 4, GroupName = "3. Entry models")]
        public bool UseBreaker { get; set; }

        [NinjaScriptProperty][Range(3, int.MaxValue)]
        [Display(Name = "Breaker: max candles back from sweep", Order = 5, GroupName = "3. Entry models")]
        public int BreakerLookback { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require market structure shift (MSS)", Order = 9, GroupName = "3. Entry models")]
        public bool UseMSS { get; set; }

        [NinjaScriptProperty][Range(1, 10)]
        [Display(Name = "MSS: swing strength (candles each side)", Order = 10, GroupName = "3. Entry models")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "REVERSE trades (buy setup = SELL, sell setup = BUY)", Order = 11, GroupName = "3. Entry models")]
        public bool ReverseTrades { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "If FVG and Breaker on same candle, use", Order = 6, GroupName = "3. Entry models")]
        public MgcIctPriority EntryPriority { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel order if TP reached before fill", Order = 7, GroupName = "3. Entry models")]
        public bool CancelIfTpBeforeFill { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "After that cancel, look for next setup", Order = 8, GroupName = "3. Entry models")]
        public bool ReArm { get; set; }

        // 4. Risk & targets
        [NinjaScriptProperty]
        [Display(Name = "Stop loss placement", Order = 1, GroupName = "4. Risk & targets")]
        public MgcIctStopMode StopMode { get; set; }

        [NinjaScriptProperty][Range(0, int.MaxValue)]
        [Display(Name = "Stop buffer (ticks)", Order = 2, GroupName = "4. Risk & targets")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Fixed stop (points)", Order = 3, GroupName = "4. Risk & targets")]
        public double FixedStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Take profit", Order = 4, GroupName = "4. Risk & targets")]
        public MgcIctTargetMode TargetMode { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Fixed target (points)  [15 pts = $150/MGC]", Order = 5, GroupName = "4. Risk & targets")]
        public double TargetPoints { get; set; }

        [NinjaScriptProperty][Range(0.5, double.MaxValue)]
        [Display(Name = "Target R multiple (if R multiple)", Order = 6, GroupName = "4. Risk & targets")]
        public double RMultiple { get; set; }

        [NinjaScriptProperty][Range(0, double.MaxValue)]
        [Display(Name = "Min stop size (points)", Order = 7, GroupName = "4. Risk & targets")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty][Range(0.1, double.MaxValue)]
        [Display(Name = "Max stop size (points)  [15 pts = $150/MGC]", Order = 8, GroupName = "4. Risk & targets")]
        public double MaxStopPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "If stop is bigger than max", Order = 9, GroupName = "4. Risk & targets")]
        public MgcIctBigStop BigStop { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Position size", Order = 10, GroupName = "4. Risk & targets")]
        public MgcIctSizeMode SizeMode { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Fixed contracts", Order = 11, GroupName = "4. Risk & targets")]
        public int Contracts { get; set; }

        [NinjaScriptProperty][Range(1, double.MaxValue)]
        [Display(Name = "Risk $ per trade", Order = 12, GroupName = "4. Risk & targets")]
        public double RiskPerTrade { get; set; }

        [NinjaScriptProperty][Range(1, int.MaxValue)]
        [Display(Name = "Max contracts (prop limit)", Order = 13, GroupName = "4. Risk & targets")]
        public int MaxContracts { get; set; }

        // 5. Prop-firm guards
        [NinjaScriptProperty]
        [Display(Name = "Close open trade at session end", Order = 1, GroupName = "5. Prop-firm guards")]
        public bool CloseAtSessionEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use daily loss limit", Order = 2, GroupName = "5. Prop-firm guards")]
        public bool UseDailyLoss { get; set; }

        [NinjaScriptProperty][Range(1, double.MaxValue)]
        [Display(Name = "Daily loss limit ($)", Order = 3, GroupName = "5. Prop-firm guards")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use hard flatten time", Order = 4, GroupName = "5. Prop-firm guards")]
        public bool UseHardFlatten { get; set; }

        [NinjaScriptProperty][Range(0, 2359)]
        [Display(Name = "Hard flatten at (HHMM NY)", Order = 5, GroupName = "5. Prop-firm guards")]
        public int HardFlattenTime { get; set; }

        // 6. Visuals
        [NinjaScriptProperty]
        [Display(Name = "Draw liquidity levels", Order = 1, GroupName = "6. Visuals")]
        public bool ShowLevels { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Shade trade windows", Order = 2, GroupName = "6. Visuals")]
        public bool ShowSessionShading { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Show status panel", Order = 3, GroupName = "6. Visuals")]
        public bool ShowStatus { get; set; }
        #endregion
    }
}
