// =====================================================================================
//  Ict2022ModelStrategy  -  NinjaTrader 8 strategy
//  ICT 2022 Mentorship Model, buys and sells, 1-minute entries, New York AM session.
//
//  SELL (a buy is the exact mirror image). All times New York:
//    1. Sweep   : price trades above buyside liquidity (previous day, Asian or London high)
//                 inside a bearish 60-minute FVG (HTF PDA).
//    2. MSS     : a 1-minute candle closes below a swing low...
//    3. FVG     : ...with displacement that leaves a bearish FVG, and the swing low is level
//                 with one of the three FVG candles.
//    4. 50% fib : from the sweep high to the low of the move. The FVG must reach the 50% line
//                 or better.
//    5. Entry   : sell limit inside the FVG, at the 62% (OTE) level or the nearest FVG edge.
//                 Orders work only from 09:00 to 11:59.
//    6. Exit    : stop above the sweep high, target 2R by default, flat at 11:59.
//
//  Chart: every step is drawn with 1-pixel lines at 50% opacity (both are settings).
//
//  Run it on a 1-minute chart with ETH trading hours: Asian, London and previous-day levels
//  need the overnight bars. Bar times are converted to New York time, so your PC time zone
//  does not matter.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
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
    public enum Ict2022Target
    {
        RiskMultiple,       // reward / risk x risk
        OpposingLiquidity,  // nearest untouched opposite level at least reward / risk away, else RiskMultiple
        StdDevProjection    // sweep-to-MSS-swing range projected beyond the swing (-2, -2.5 ...)
    }

    public class Ict2022ModelStrategy : Strategy
    {
        #region Private types and fields

        private const string LongSignal  = "ICT22 Long";
        private const string ShortSignal = "ICT22 Short";

        /// <summary>A resting-liquidity level (real price). It is removed once price trades through it.</summary>
        private class Level
        {
            public string Name;
            public double Price;
            public bool IsHigh;
            public DateTime Since;          // chart time the level was published (for drawing)
            public string Tag;
        }

        /// <summary>High and low of a time window, published as two levels when the window ends.</summary>
        private class SessionRange
        {
            public string Name;
            public int Start, End;          // HHmm
            public double High, Low;
            public bool HasData, Published;
            public void Reset() { HasData = false; Published = false; High = double.MinValue; Low = double.MaxValue; }
            public void Add(double h, double l) { HasData = true; High = Math.Max(High, h); Low = Math.Min(Low, l); }
        }

        /// <summary>A higher-timeframe fair value gap (real prices).</summary>
        private class HtfGap
        {
            public int Dir;                 // -1 bearish, +1 bullish
            public double Top, Bottom;
            public DateTime Since;          // chart time (for drawing)
        }

        private class Swing
        {
            public int Bar;
            public double Price;            // mirrored price, see Side
        }

        /// <summary>
        /// One direction. The rules are written once, as a SELL. For a buy, every price is negated and
        /// highs / lows swap (H, L, O, C below), so both sides always follow identical rules.
        /// Real(side, p) turns a mirrored price back into a real one.
        /// </summary>
        private class Side
        {
            public int Dir;                 // -1 sell, +1 buy
            public bool Swept;
            public string SweptName;
            public int SweptBar;
            public double Ext;              // extreme since the sweep (sell: highest high)
            public int ExtBar;
            public List<Swing> Swings = new List<Swing>();
        }

        /// <summary>A sweep + MSS + FVG. Prices are mirrored.</summary>
        private class Setup
        {
            public Side Side;
            public int Id, Bar;
            public string SweptName;
            public double Ext, Mss, RangeLow, FvgTop, FvgBottom;
            public int ExtBar, MssBar;
            public bool Priced;
            public double Entry, Stop, Target;
            public int Qty;
            public int OrderBar = -1;       // bar the order was first sent
            public HtfGap Htf;              // higher-timeframe FVG the sweep ran into (null = none)
        }

        private TimeZoneInfo nyTz;
        private ATR atr;
        private bool wrongChart;
        private Side sell, buy;
        private readonly List<Level> levels = new List<Level>();
        private SessionRange asia, london, day;
        private DateTime tradingDay = DateTime.MinValue;
        private int daysSeen;
        private readonly List<double> dayCloses = new List<double>();   // for the trend filter
        private int tradesToday;

        private Setup active;               // setup waiting for its fill
        private Setup trade;                // setup that was filled
        private int setupCount;
        private int lastOrderBar = -1, lastOrderDir;

        // higher-timeframe candles, built from the 1-minute bars
        private readonly List<HtfGap> htfGaps = new List<HtfGap>();
        private readonly List<double> htfHighs = new List<double>();
        private readonly List<double> htfLows = new List<double>();
        private DateTime htfBucket = DateTime.MinValue;
        private double htfHigh, htfLow, htfClose;
        private DateTime htfSince;

        private string lastEvent = "";
        private Brush gold, red, green, aqua, orange, blue, gray, violet;   // drawing colours with the opacity setting
        private SimpleFont labelFont;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT 2022 Mentorship Model: liquidity sweep, displacement + MSS, FVG at 50% or better, "
                            + "limit entry at OTE. 1-minute chart, entries 09:00-11:59 New York, intraday only.";
                Name = "Ict2022ModelStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 1;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Day;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                EntryStart = 900;
                EntryEnd = 1159;
                FlattenTime = 1159;

                UsePreviousDay = true;
                UseAsia = true;
                UseLondon = true;
                AsiaStart = 2000;
                AsiaEnd = 0;
                LondonStart = 200;
                LondonEnd = 500;
                SweepExpiryBars = 60;

                SwingStrength = 2;
                SwingLookbackBars = 60;
                DisplacementAtr = 1.0;
                DisplacementBodyPercent = 50;
                MinFvgTicks = 4;
                RequireHtfPda = true;
                HtfMinutes = 60;

                EntryFibPercent = 62;
                SetupExpiryBars = 30;

                TradeLongs = true;
                TradeShorts = true;
                TrendDays = 0;
                Contracts = 1;
                MaxRiskPerTrade = 200;
                MaxTradesPerDay = 2;
                StopBufferTicks = 4;
                TargetMode = Ict2022Target.RiskMultiple;
                RewardRisk = 2.0;
                StdDevMultiple = 2.5;

                PrintEvents = true;
                ShowDrawings = true;
                DrawingOpacity = 50;
                LineWidth = 1;
            }
            else if (State == State.DataLoaded)
            {
                nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                atr = ATR(14);
                wrongChart = BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != 1;
                sell = new Side { Dir = -1 };
                buy = new Side { Dir = 1 };
                asia = new SessionRange { Name = "Asian", Start = AsiaStart, End = AsiaEnd };
                london = new SessionRange { Name = "London", Start = LondonStart, End = LondonEnd };
                day = new SessionRange { Name = "Previous day" };
                asia.Reset(); london.Reset(); day.Reset();

                gold = Faded(Brushes.Gold); red = Faded(Brushes.Red); green = Faded(Brushes.LimeGreen);
                aqua = Faded(Brushes.Aqua); orange = Faded(Brushes.Orange); blue = Faded(Brushes.DodgerBlue);
                gray = Faded(Brushes.Gray); violet = Faded(Brushes.Violet);
                labelFont = new SimpleFont("Arial", 10);
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;
            if (wrongChart)
            {
                if (CurrentBar == 0)
                {
                    Print("Ict2022ModelStrategy: needs a 1-minute chart. Not trading.");
                    Draw.TextFixed(this, "ict22_status", "ICT 2022: needs a 1-minute chart. Not trading.", TextPosition.TopLeft);
                }
                return;
            }

            // NinjaTrader stamps a bar with its CLOSE time
            DateTime nyClose = TimeZoneInfo.ConvertTime(Time[0], Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
            DateTime nyOpen = nyClose.AddMinutes(-1);

            UpdateLevels(nyOpen);
            UpdateHtf(nyOpen);
            if (CurrentBar < Math.Max(BarsRequiredToTrade, 2 * SwingStrength + 3))
                return;

            if (Drawing)
                DrawLevelsAndTimes(nyClose);
            UpdateSwings(sell);
            UpdateSwings(buy);
            UpdateSweeps(sell);
            UpdateSweeps(buy);

            int now = Minutes(nyClose);
            bool canEnter = now >= Hm(EntryStart) && now < Hm(EntryEnd) && now < Hm(FlattenTime);

            if (Position.MarketPosition != MarketPosition.Flat)
            {
                if (now >= Hm(FlattenTime) && now < 18 * 60)
                {
                    if (Position.MarketPosition == MarketPosition.Long) ExitLong("ICT22 flat", LongSignal);
                    else ExitShort("ICT22 flat", ShortSignal);
                    Note("flat at the end of the day");
                }
                if (trade != null)
                    DrawTrade(trade);
            }
            else
            {
                if (trade != null)
                {
                    DrawTrade(trade);
                    trade = null;
                }
                if (active != null)
                    CheckActive(now);
                if (TradeShorts) FindSetup(sell);
                if (TradeLongs) FindSetup(buy);
                if (active != null)
                    Work(canEnter);
            }

            if (Drawing)
                DrawStatus(canEnter);
        }

        #region Liquidity levels and higher timeframe

        private void UpdateLevels(DateTime nyOpen)
        {
            // the futures trading day starts at 18:00 New York
            DateTime d = nyOpen.AddHours(6).Date;
            if (d != tradingDay)
            {
                levels.Clear();
                daysSeen++;
                // the first day on the chart can be incomplete, so its high / low is not used
                if (UsePreviousDay && day.HasData && daysSeen > 2)
                    Publish(day);
                if (day.HasData)
                {
                    dayCloses.Add(Close[1]);
                    if (dayCloses.Count > 250)
                        dayCloses.RemoveAt(0);
                }
                day.Reset(); asia.Reset(); london.Reset();
                sell.Swept = false; buy.Swept = false;
                active = null;
                tradesToday = 0;
                tradingDay = d;
            }

            int t = Minutes(nyOpen);
            if (UseAsia) UpdateSession(asia, t);
            if (UseLondon) UpdateSession(london, t);
            day.Add(High[0], Low[0]);
        }

        private void UpdateSession(SessionRange r, int t)
        {
            int s = Hm(r.Start), e = Hm(r.End);
            bool inside = s < e ? t >= s && t < e : t >= s || t < e;
            if (inside && !r.Published)
                r.Add(High[0], Low[0]);
            else if (!inside && r.HasData && !r.Published)
                Publish(r);
        }

        private void Publish(SessionRange r)
        {
            string tag = "ict22_lv_" + CurrentBar + "_" + r.Name;
            levels.Add(new Level { Name = r.Name + " high", Price = r.High, IsHigh = true, Since = Time[0], Tag = tag + "H" });
            levels.Add(new Level { Name = r.Name + " low", Price = r.Low, IsHigh = false, Since = Time[0], Tag = tag + "L" });
            r.Published = true;
        }

        /// <summary>Builds higher-timeframe candles (from 18:00) and keeps their open FVGs.</summary>
        private void UpdateHtf(DateTime nyOpen)
        {
            DateTime dayStart = tradingDay.AddHours(-6);
            int n = (int)((nyOpen - dayStart).TotalMinutes / HtfMinutes);
            DateTime bucket = dayStart.AddMinutes(n * HtfMinutes);
            if (bucket == htfBucket)
            {
                htfHigh = Math.Max(htfHigh, High[0]);
                htfLow = Math.Min(htfLow, Low[0]);
                htfClose = Close[0];
                return;
            }

            if (htfBucket != DateTime.MinValue)
            {
                // the previous higher-timeframe candle is complete
                htfGaps.RemoveAll(g => g.Dir < 0 ? htfClose > g.Top : htfClose < g.Bottom);
                htfHighs.Add(htfHigh);
                htfLows.Add(htfLow);
                int k = htfHighs.Count - 1;
                if (k >= 2)
                {
                    if (htfLows[k - 2] > htfHighs[k])
                        htfGaps.Add(new HtfGap { Dir = -1, Top = htfLows[k - 2], Bottom = htfHighs[k], Since = htfSince });
                    else if (htfHighs[k - 2] < htfLows[k])
                        htfGaps.Add(new HtfGap { Dir = 1, Top = htfLows[k], Bottom = htfHighs[k - 2], Since = htfSince });
                    htfHighs.RemoveAt(0);
                    htfLows.RemoveAt(0);
                }
            }
            htfBucket = bucket;
            htfSince = Time[0];
            htfHigh = High[0]; htfLow = Low[0]; htfClose = Close[0];
        }

        #endregion

        #region Setup detection (written as a sell, mirrored for a buy)

        private double H(Side s, int i) { return s.Dir < 0 ? High[i] : -Low[i]; }
        private double L(Side s, int i) { return s.Dir < 0 ? Low[i] : -High[i]; }
        private double O(Side s, int i) { return s.Dir < 0 ? Open[i] : -Open[i]; }
        private double C(Side s, int i) { return s.Dir < 0 ? Close[i] : -Close[i]; }
        private double Real(Side s, double p) { return s.Dir < 0 ? p : -p; }

        /// <summary>Swing low: lower than the candles before it, not higher than the candles after it.</summary>
        private void UpdateSwings(Side s)
        {
            int n = SwingStrength;
            double p = L(s, n);
            for (int i = 1; i <= n; i++)
                if (L(s, n + i) <= p || L(s, n - i) < p)
                    return;
            s.Swings.Add(new Swing { Bar = CurrentBar - n, Price = p });
            s.Swings.RemoveAll(w => CurrentBar - w.Bar > SwingLookbackBars);
        }

        private void UpdateSweeps(Side s)
        {
            if (s.Swept && CurrentBar - s.SweptBar > SweepExpiryBars)
                s.Swept = false;
            if (s.Swept && H(s, 0) > s.Ext)
            {
                s.Ext = H(s, 0);
                s.ExtBar = CurrentBar;
            }

            for (int i = levels.Count - 1; i >= 0; i--)
            {
                Level v = levels[i];
                if (v.IsHigh != (s.Dir < 0) || H(s, 0) <= Real(s, v.Price))
                    continue;
                if (!s.Swept)
                {
                    s.Ext = H(s, 0);
                    s.ExtBar = CurrentBar;
                }
                s.Swept = true;
                s.SweptBar = CurrentBar;
                s.SweptName = v.Name;
                levels.RemoveAt(i);
                Note(v.Name + " swept at " + Txt(v.Price));
                if (Drawing)
                    Label(v.Tag + "t", v.Name + " swept", 1, v.Price, s.Dir < 0 ? -10 : 10, s.Dir < 0 ? orange : blue, TextAlignment.Right);
            }
        }

        /// <summary>Trend filter: yesterday's close above (buy) or below (sell) the average of the last TrendDays closes.</summary>
        private bool WithTrend(Side s)
        {
            if (TrendDays <= 0)
                return true;
            if (dayCloses.Count < TrendDays)
                return false;
            double average = dayCloses.Skip(dayCloses.Count - TrendDays).Average();
            return s.Dir * (dayCloses[dayCloses.Count - 1] - average) > 0;
        }

        /// <summary>Steps 2 and 3: displacement candle, FVG and market structure shift on the last three candles.</summary>
        private void FindSetup(Side s)
        {
            if (!s.Swept || s.ExtBar > CurrentBar - 1 || tradesToday >= MaxTradesPerDay)
                return;

            // bearish FVG: low of candle 1 above the high of candle 3
            double top = L(s, 2), bottom = H(s, 0);
            if (top - bottom < (MinFvgTicks - 0.5) * TickSize)
                return;

            // displacement: middle candle with a large body, compared with the ATR before it
            double body = O(s, 1) - C(s, 1);
            double range = High[1] - Low[1];
            if (body < DisplacementAtr * atr[2] || body < range * DisplacementBodyPercent / 100.0)
                return;

            Swing w = FindBrokenSwing(s);
            if (w == null || !WithTrend(s))
                return;

            double ext = Real(s, s.Ext);
            HtfGap htf = htfGaps.LastOrDefault(g => g.Dir == s.Dir && ext >= g.Bottom && ext <= g.Top);
            if (RequireHtfPda && htf == null)
            {
                Note(SideName(s) + " MSS skipped: sweep was not inside a higher-timeframe FVG");
                s.Swept = false;
                return;
            }

            double low = double.MaxValue;
            for (int i = 0; i <= CurrentBar - s.ExtBar; i++)
                low = Math.Min(low, L(s, i));

            if (active != null)
                Drop("replaced by a newer setup");
            active = new Setup
            {
                Side = s, Id = ++setupCount, Bar = CurrentBar, SweptName = s.SweptName,
                Ext = s.Ext, ExtBar = s.ExtBar, Mss = w.Price, MssBar = w.Bar,
                RangeLow = low, FvgTop = top, FvgBottom = bottom, Htf = htf
            };
            s.Swept = false;    // one setup per sweep
            Note(SideName(s) + " MSS through " + Txt(Real(s, w.Price)) + " with FVG "
                 + Txt(Real(s, bottom)) + " - " + Txt(Real(s, top)));
            DrawSetup(active);
        }

        /// <summary>
        /// The most recent swing low that the FVG candles closed below. It must be level with one of
        /// the three candles, and no earlier candle may have closed below it.
        /// </summary>
        private Swing FindBrokenSwing(Side s)
        {
            double hi = Math.Max(H(s, 2), Math.Max(H(s, 1), H(s, 0)));
            double close = Math.Min(C(s, 1), C(s, 0));
            for (int k = s.Swings.Count - 1; k >= 0; k--)
            {
                Swing w = s.Swings[k];
                if (w.Bar >= CurrentBar - 2 || w.Price > hi || close >= w.Price)
                    continue;
                bool brokenBefore = false;
                for (int i = 3; i < CurrentBar - w.Bar && !brokenBefore; i++)
                    brokenBefore = C(s, i) < w.Price;
                if (!brokenBefore)
                    return w;
            }
            return null;
        }

        #endregion

        #region Entry

        /// <summary>Drops a setup that is no longer valid.</summary>
        private void CheckActive(int now)
        {
            Setup a = active;
            Side s = a.Side;
            bool orderWasWorking = lastOrderBar == CurrentBar - 1 && lastOrderDir == s.Dir;

            if (now >= Hm(EntryEnd) && now < 18 * 60)
                Drop("entry window closed");
            else if (H(s, 0) > a.Ext)
                Drop("price took out the sweep extreme");
            else if (CurrentBar - a.Bar > SetupExpiryBars)
                Drop("not filled within " + SetupExpiryBars + " bars");
            // a 2R target is only a distance, and the leg often covers it before the retrace into the FVG;
            // a liquidity or projection target is a real level, so once it is reached the move is done
            else if (TargetMode != Ict2022Target.RiskMultiple && a.Priced && L(s, 0) <= a.Target)
                Drop("target reached before entry");
            else if (a.Priced && !orderWasWorking && H(s, 0) >= a.Entry)
                Drop("price was back at the entry before an order could work");
            else
                a.RangeLow = Math.Min(a.RangeLow, L(s, 0));
        }

        /// <summary>
        /// Steps 4-6: prices the setup from the current fib and sends the limit order. NinjaTrader cancels
        /// an entry order that is not sent again on the next bar, so a dropped setup cancels itself.
        /// </summary>
        private void Work(bool canEnter)
        {
            Setup a = active;
            Side s = a.Side;

            double leg = a.Ext - a.RangeLow;
            if (a.FvgTop < a.RangeLow + 0.5 * leg)
                return;     // FVG is on the wrong side of 50%; the leg can still extend

            double fib = Instrument.MasterInstrument.RoundToTickSize(a.RangeLow + leg * EntryFibPercent / 100.0);
            double entry = Math.Max(a.FvgBottom, Math.Min(a.FvgTop, fib));
            // the fib moves with the leg; never move the entry to a price the market is already past
            if (!a.Priced || C(s, 0) < entry)
            {
                a.Entry = entry;
                a.Stop = a.Ext + StopBufferTicks * TickSize;
                double risk = a.Stop - a.Entry;
                a.Target = GetTarget(a, risk);
                a.Priced = true;

                if (a.Entry - a.Target < RewardRisk * risk - 0.6 * TickSize)     // allow only tick rounding
                {
                    Drop("reward / risk below " + RewardRisk.ToString("0.0#"));
                    return;
                }
                a.Qty = Contracts;
                if (MaxRiskPerTrade > 0)
                    a.Qty = (int)Math.Min(Contracts, Math.Floor(MaxRiskPerTrade / (risk * Instrument.MasterInstrument.PointValue)));
                if (a.Qty < 1)
                {
                    Drop("risk of 1 contract is " + (risk * Instrument.MasterInstrument.PointValue).ToString("0")
                         + ", above the maximum of " + MaxRiskPerTrade.ToString("0"));
                    return;
                }
            }

            if (!canEnter || tradesToday >= MaxTradesPerDay)
                return;
            // an order in the other direction is still being cancelled; send this one on the next bar
            if (lastOrderBar == CurrentBar - 1 && lastOrderDir != s.Dir)
                return;

            if (a.OrderBar < 0)
            {
                a.OrderBar = CurrentBar;
                Note(SideName(s) + " limit " + a.Qty + " @ " + Txt(Real(s, a.Entry)) + ", stop " + Txt(Real(s, a.Stop))
                     + ", target " + Txt(Real(s, a.Target)));
            }
            string signal = s.Dir < 0 ? ShortSignal : LongSignal;
            SetStopLoss(signal, CalculationMode.Price, Real(s, a.Stop), false);
            SetProfitTarget(signal, CalculationMode.Price, Real(s, a.Target));
            lastOrderBar = CurrentBar;
            lastOrderDir = s.Dir;
            if (s.Dir < 0) EnterShortLimit(a.Qty, Real(s, a.Entry), signal);
            else EnterLongLimit(a.Qty, Real(s, a.Entry), signal);
            DrawTrade(a);
        }

        private double GetTarget(Setup a, double risk)
        {
            Side s = a.Side;
            double target = a.Entry - RewardRisk * risk;
            if (TargetMode == Ict2022Target.StdDevProjection)
                target = a.Mss - StdDevMultiple * (a.Ext - a.Mss);
            else if (TargetMode == Ict2022Target.OpposingLiquidity)
            {
                double best = double.MinValue;
                foreach (Level v in levels)
                    if (v.IsHigh == (s.Dir > 0) && Real(s, v.Price) <= target)
                        best = Math.Max(best, Real(s, v.Price));
                if (best > double.MinValue)
                    target = best;
            }
            return Instrument.MasterInstrument.RoundToTickSize(target);
        }

        private void Drop(string reason)
        {
            Note(SideName(active.Side) + " setup dropped: " + reason);
            string k = Tag(active);
            foreach (string t in new[] { "en", "sl", "tp", "ent", "slt", "tpt", "f0", "f50", "fe", "f100", "f0t", "f50t", "fet", "f100t" })
                RemoveDrawObject(k + t);
            active = null;
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null)
                return;
            string name = execution.Order.Name;
            if (name == LongSignal || name == ShortSignal)
            {
                // clearing the setup on the first fill also cancels the rest of a partly filled order
                if (active != null)
                {
                    tradesToday++;
                    trade = active;
                    active = null;
                }
                Note((name == LongSignal ? "BUY" : "SELL") + " filled " + quantity + " @ " + Txt(price));
            }
            else
                Note(name + " " + quantity + " @ " + Txt(price));
        }

        #endregion

        #region Helpers and drawing

        private static int Hm(int hhmm) { return hhmm / 100 * 60 + hhmm % 100; }
        private static int Minutes(DateTime t) { return t.Hour * 60 + t.Minute; }
        private static string SideName(Side s) { return s.Dir < 0 ? "SELL" : "BUY"; }
        private static string Tag(Setup a) { return "ict22_" + a.Id + "_"; }
        private string Txt(double price) { return Instrument.MasterInstrument.FormatPrice(price); }
        private int Ago(int bar) { return Math.Max(0, Math.Min(CurrentBar - bar, 250)); }

        private void Note(string text)
        {
            lastEvent = text;
            if (PrintEvents)
                Print(TimeZoneInfo.ConvertTime(Time[0], Core.Globals.GeneralOptions.TimeZoneInfo, nyTz).ToString("yyyy-MM-dd HH:mm")
                      + " NY  " + text);
        }

        /// <summary>Drawings are skipped where there is no chart, such as the Strategy Analyzer's optimizer.</summary>
        private bool Drawing { get { return ShowDrawings && ChartControl != null; } }

        private Brush Faded(Brush b)
        {
            Brush c = b.Clone();
            c.Opacity = DrawingOpacity / 100.0;
            c.Freeze();
            return c;
        }

        /// <summary>Plain text beside a bar: Left starts at the bar, Right ends at it. The offset is in pixels, up is positive.</summary>
        private void Label(string tag, string text, int barsAgo, double price, int offset, Brush c, TextAlignment align)
        {
            Draw.Text(this, tag, false, text, barsAgo, price, offset, c, labelFont, align, Brushes.Transparent, Brushes.Transparent, 0);
        }

        /// <summary>Untouched liquidity levels up to the current bar, and the session times.</summary>
        private void DrawLevelsAndTimes(DateTime nyClose)
        {
            foreach (Level v in levels)
            {
                Brush c = v.IsHigh ? orange : blue;
                Draw.Line(this, v.Tag, false, v.Since, v.Price, Time[0], v.Price, c, DashStyleHelper.Dash, LineWidth);
                Label(v.Tag + "t", v.Name, 0, v.Price, 0, c, TextAlignment.Left);
            }
            int now = Minutes(nyClose);
            if (now == Hm(EntryStart)) TimeLine(nyClose, "start", "Entries open", green);
            if (now == Hm(EntryEnd)) TimeLine(nyClose, "end", EntryEnd == FlattenTime ? "Entries closed, flat" : "Entries closed", red);
            if (now == Hm(FlattenTime) && FlattenTime != EntryEnd) TimeLine(nyClose, "flat", "Flat", red);
        }

        private void TimeLine(DateTime nyClose, string key, string label, Brush c)
        {
            string k = "ict22_" + nyClose.ToString("yyyyMMdd") + key;
            Draw.VerticalLine(this, k, 0, c, DashStyleHelper.Dash, LineWidth);
            Label(k + "t", " " + label + " " + nyClose.ToString("HH:mm"), 0, High[0], 40, c, TextAlignment.Left);
        }

        private void DrawSetup(Setup a)
        {
            if (!Drawing)
                return;
            string k = Tag(a);
            double mss = Real(a.Side, a.Mss);
            Draw.Line(this, k + "mss", false, Ago(a.MssBar), mss, 0, mss, aqua, DashStyleHelper.Solid, LineWidth);
            Label(k + "msst", "MSS " + Txt(mss) + " ", Ago(Math.Min(a.MssBar, a.ExtBar)), mss, a.Side.Dir < 0 ? -12 : 12, aqua, TextAlignment.Right);
            DrawZones(a);
        }

        /// <summary>The 1-minute FVG, the higher-timeframe FVG and the fib lines, extended bar by bar.</summary>
        private void DrawZones(Setup a)
        {
            if (!Drawing)
                return;
            Side s = a.Side;
            string k = Tag(a);
            Brush solid = s.Dir < 0 ? Brushes.IndianRed : Brushes.SeaGreen;
            Outline(Draw.Rectangle(this, k + "fvg", false, Ago(a.Bar - 2), Real(s, a.FvgTop), 0, Real(s, a.FvgBottom),
                                   gray, solid, DrawingOpacity));
            Label(k + "fvgt", " FVG", Ago(a.Bar - 2), Real(s, (a.FvgTop + a.FvgBottom) / 2), 0, gold, TextAlignment.Left);
            if (a.Htf != null)
            {
                Outline(Draw.Rectangle(this, k + "htf", false, a.Htf.Since, a.Htf.Top, Time[0], a.Htf.Bottom,
                                       gray, Brushes.SlateGray, DrawingOpacity));
                Label(k + "htft", HtfMinutes + "m FVG (HTF PDA) ", Ago(a.ExtBar), s.Dir < 0 ? a.Htf.Top : a.Htf.Bottom,
                      s.Dir < 0 ? 12 : -12, gray, TextAlignment.Right);
            }
            FibLine(a, "f100", 100);
            FibLine(a, "fe", EntryFibPercent);
            if (EntryFibPercent > 50) FibLine(a, "f50", 50);
            FibLine(a, "f0", 0);
        }

        private void Outline(Rectangle r)
        {
            if (r != null)
                r.OutlineStroke = new Stroke(gray, DashStyleHelper.Solid, LineWidth);
        }

        private void FibLine(Setup a, string key, double percent)
        {
            double p = Real(a.Side, a.RangeLow + (a.Ext - a.RangeLow) * percent / 100.0);
            Draw.Line(this, Tag(a) + key, false, Ago(a.ExtBar), p, 0, p, violet, DashStyleHelper.Dot, LineWidth);
            Label(Tag(a) + key + "t", percent.ToString("0.#") + "% ", Ago(a.ExtBar), p, 0, violet, TextAlignment.Right);
        }

        /// <summary>Entry, stop and target lines with their prices, extended bar by bar.</summary>
        private void DrawTrade(Setup a)
        {
            if (!Drawing)
                return;
            DrawZones(a);
            PriceLine(a, "en", SideName(a.Side), a.Entry, gold);
            PriceLine(a, "sl", "Stop", a.Stop, red);
            PriceLine(a, "tp", "Target", a.Target, green);
        }

        private void PriceLine(Setup a, string key, string label, double mirrored, Brush colour)
        {
            double p = Real(a.Side, mirrored);
            string k = Tag(a) + key;
            Draw.Line(this, k, false, Ago(a.OrderBar), p, 0, p, colour, DashStyleHelper.Solid, LineWidth);
            Label(k + "t", " " + label + " " + Txt(p), 0, p, 0, colour, TextAlignment.Left);
        }

        private void DrawStatus(bool canEnter)
        {
            string text = "ICT 2022 model   " + (canEnter ? "entries open" : "entries closed")
                        + "   trades " + tradesToday + " / " + MaxTradesPerDay
                        + "\nSell: " + SideStatus(sell) + "\nBuy: " + SideStatus(buy) + "\n" + lastEvent;
            Draw.TextFixed(this, "ict22_status", text, TextPosition.TopLeft);
        }

        private string SideStatus(Side s)
        {
            if (trade != null && trade.Side == s) return "in trade";
            if (active != null && active.Side == s) return lastOrderBar == CurrentBar ? "order working" : "setup found, no order yet";
            if (s.Swept) return s.SweptName + " swept, waiting for MSS + FVG";
            return "waiting for a sweep";
        }

        #endregion

        #region Settings

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window start (HHmm, NY)", Order = 1, GroupName = "1. Time")]
        public int EntryStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Entry window end (HHmm, NY)", Order = 2, GroupName = "1. Time")]
        public int EntryEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1759)]
        [Display(Name = "Flatten time (HHmm, NY)", Order = 3, GroupName = "1. Time")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Previous day high / low", Order = 1, GroupName = "2. Liquidity")]
        public bool UsePreviousDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Asian high / low", Order = 2, GroupName = "2. Liquidity")]
        public bool UseAsia { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "London high / low", Order = 3, GroupName = "2. Liquidity")]
        public bool UseLondon { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asian start (HHmm, NY)", Order = 4, GroupName = "2. Liquidity")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asian end (HHmm, NY)", Order = 5, GroupName = "2. Liquidity")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London start (HHmm, NY)", Order = 6, GroupName = "2. Liquidity")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London end (HHmm, NY)", Order = 7, GroupName = "2. Liquidity")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty]
        [Range(3, 200)]
        [Display(Name = "Bars from sweep to MSS (max)", Order = 8, GroupName = "2. Liquidity")]
        public int SweepExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 1, GroupName = "3. MSS and FVG")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(5, 200)]
        [Display(Name = "Swing lookback (bars)", Order = 2, GroupName = "3. MSS and FVG")]
        public int SwingLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 10.0)]
        [Display(Name = "Displacement body (x ATR 14)", Order = 3, GroupName = "3. MSS and FVG")]
        public double DisplacementAtr { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "Displacement body (% of candle)", Order = 4, GroupName = "3. MSS and FVG")]
        public int DisplacementBodyPercent { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 5, GroupName = "3. MSS and FVG")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Sweep must be inside an HTF FVG", Order = 6, GroupName = "3. MSS and FVG")]
        public bool RequireHtfPda { get; set; }

        [NinjaScriptProperty]
        [Range(5, 1440)]
        [Display(Name = "HTF candle (minutes)", Order = 7, GroupName = "3. MSS and FVG")]
        public int HtfMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(50.0, 90.0)]
        [Display(Name = "Entry fib level (%)", Order = 1, GroupName = "4. Entry")]
        public double EntryFibPercent { get; set; }

        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "Cancel if not filled within (bars)", Order = 2, GroupName = "4. Entry")]
        public int SetupExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Take buys", Order = 3, GroupName = "4. Entry")]
        public bool TradeLongs { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Take sells", Order = 4, GroupName = "4. Entry")]
        public bool TradeShorts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 200)]
        [Display(Name = "Trend filter (days, 0 = off)", Order = 5, GroupName = "4. Entry")]
        public int TrendDays { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts (max)", Order = 1, GroupName = "5. Risk")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, double.MaxValue)]
        [Display(Name = "Max risk per trade ($, 0 = off)", Order = 2, GroupName = "5. Risk")]
        public double MaxRiskPerTrade { get; set; }

        [NinjaScriptProperty]
        [Range(1, 20)]
        [Display(Name = "Max trades per day", Order = 3, GroupName = "5. Risk")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer beyond the sweep (ticks)", Order = 4, GroupName = "5. Risk")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Target", Order = 5, GroupName = "5. Risk")]
        public Ict2022Target TargetMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 50.0)]
        [Display(Name = "Reward / risk (minimum for the other targets)", Order = 6, GroupName = "5. Risk")]
        public double RewardRisk { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 10.0)]
        [Display(Name = "Std dev projection multiple", Order = 7, GroupName = "5. Risk")]
        public double StdDevMultiple { get; set; }

        [Display(Name = "Print events to Output window", Order = 1, GroupName = "6. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings", Order = 2, GroupName = "6. Display")]
        public bool ShowDrawings { get; set; }

        [Range(5, 100)]
        [Display(Name = "Drawing opacity (%)", Order = 3, GroupName = "6. Display")]
        public int DrawingOpacity { get; set; }

        [Range(1, 10)]
        [Display(Name = "Line width", Order = 4, GroupName = "6. Display")]
        public int LineWidth { get; set; }

        #endregion
    }
}
