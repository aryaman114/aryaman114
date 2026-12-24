// =====================================================================================
//  IctOneShotStrategy  -  NinjaTrader 8 strategy
//  ICT "One Shot One Kill" for Micro Gold (MGC), buys and sells, 5- or 15-minute chart
//
//    Bias    : the last completed day (or week) against the one before it.
//                closed above the old high, or ran the old low and closed back inside -> buy
//                closed below the old low, or ran the old high and closed back inside -> sell
//    Sweep   : after midnight New York price runs a 1D liquidity level against the bias: the
//              low (buy) / high (sell) of one of the last 20 days that has not been taken yet.
//              Option: previous day, previous week, Asia and London levels instead.
//    MSS     : a candle closes through the last swing before the sweep extreme, and the move
//              leaves a fair value gap (displacement).
//    Entry   : limit order in the OTE zone (62-79% retracement of the sweep-to-high/low leg),
//              at the FVG edge if a gap overlaps the zone, otherwise at 70.5%. Orders work only
//              inside the London and New York kill zones and never in a news blackout.
//    Exit    : stop beyond the sweep extreme; target = next untaken liquidity between Min and
//              Max reward:risk. Flat at the flatten time.
//    One shot: one trade per day (or per week). Win or lose, it is done.
//    Funded  : contracts sized from a dollar risk, daily loss limit, trailing drawdown guard.
//
//  Structure is read on the chart's own candles (5 or 15 minutes). Orders, fills and the risk
//  limits run on an added 1-minute series, so backtest fills are not guessed from 15-minute bars.
//  Bar times are converted to New York time, so your PC time zone does not matter.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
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
    public enum OsokBias
    {
        Daily,          // last completed day
        Weekly,         // last completed week (classic one shot one kill)
        DailyAndWeekly, // both must agree
        Off             // no bias filter: first valid setup, either direction
    }

    public enum OsokLiquidity
    {
        Daily1D,        // untaken highs / lows of the last 20 daily candles
        DayWeekSessions // previous day, previous week, Asia and London
    }

    public enum OsokOneShot
    {
        PerDay,
        PerWeek
    }

    public class IctOneShotStrategy : Strategy
    {
        #region Private types and fields

        private const string LongSignal  = "OSOK Long";
        private const string ShortSignal = "OSOK Short";
        private const string FlatSignal  = "OSOK flat";
        private const int SessionStartMin = 18 * 60;   // the CME trading day starts at 18:00 New York
        private const int AsiaStartMin    = 20 * 60;   // Asia range 20:00-00:00
        private const int DailyLookback  = 20;        // daily candles whose untaken highs / lows count
        private const double OteShallow = 0.62, OteDeep = 0.79;

        private enum Step { Idle, Swept, Shifted, Ready, InTrade }

        private class Level
        {
            public string Name;
            public double Price;
            public bool IsHigh;
            public bool Weekly;
            public int DayNo;              // trading day it was added on
            public int FromBar;
            public int TakenBar = -1;      // bar that traded through it
        }

        private class SwingPoint { public int Bar; public double Price; }

        private class Fvg { public int Dir, Bar; public double Top, Bottom; }   // Bar = third candle

        private class Candle
        {
            public bool Complete;          // false for the first one: the chart starts part-way through it
            public double High = double.MinValue, Low = double.MaxValue, Close;
        }

        private class Side
        {
            public int Dir;                // +1 buy, -1 sell
            public string Name;
            public Step State = Step.Idle;
            public string LevelName;
            public int SweepBar, ExtBar, MssBar, ReadyBar;
            public double Ext;             // sweep extreme
            public double Leg;             // far end of the leg after the sweep
            public int SwingBar;
            public double MssLevel;
            public bool FromFvg;
            public double Entry, Stop, Target;
            public string TargetName;
            public DateTime PricedAt;
            public bool Replace;           // the leg grew: working order must be moved
            public string Skip = "";       // why a ready setup is not being sent
            // drawing
            public int Attempt, SentBar = -1;
            public bool FillPending, ClosePending;
        }

        private TimeZoneInfo nyTz;
        private bool setupOk;
        private string setupError = "";
        private readonly List<Level> levels = new List<Level>();
        private readonly List<SwingPoint> swingHighs = new List<SwingPoint>();
        private readonly List<SwingPoint> swingLows = new List<SwingPoint>();
        private readonly List<Fvg> fvgs = new List<Fvg>();
        private readonly List<int[]> blackouts = new List<int[]>();
        private Side buy, sell;

        private DateTime tradingDay = DateTime.MinValue, tradingWeek = DateTime.MinValue;
        private Candle day, prevDay, week, prevWeek;
        private int dailyBias, weeklyBias;
        private double asiaHigh, asiaLow, londonHigh, londonLow;
        private bool asiaDone, londonDone;
        private int dayStartBar, dayCount;

        private bool shotUsed;             // the one trade of this day / week has been taken
        private Side working;              // side whose order or position is live
        private Order entryOrder;
        private bool cancelSent, exitSent, breakEvenDone;
        private double tradeRisk;          // entry to stop, in points, of the live trade

        private double dayStartProfit, dayPnl;
        private bool dayHalted, accountHalted;
        private double balance, peakBalance;
        private int lastExitKind;          // 1 target, 2 stop, 3 flattened
        private double lastExitPrice;

        private Brush textBrush;
        private SimpleFont labelFont, statusFont;
        private string lastNote = "";

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT One Shot One Kill for MGC: bias, liquidity sweep, MSS with displacement, OTE limit entry. "
                            + "One trade per day or week, with funded-account risk limits. Run on a 5- or 15-minute chart.";
                Name = "IctOneShotStrategy";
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
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                OnlyInstrument = "MGC";
                OneShot = OsokOneShot.PerDay;
                BiasMode = OsokBias.Daily;
                Liquidity = OsokLiquidity.Daily1D;

                SwingStrength = 2;
                MaxSetupBars = 24;
                RequireFvg = true;
                MinFvgTicks = 5;
                OteLevel = 0.705;
                StopBufferTicks = 10;
                MinStopPoints = 2;
                MinRewardRisk = 2;
                MaxRewardRisk = 3;
                BreakEvenAtR = 0;

                TradeLondon = true;
                LondonStart = 200;
                LondonEnd = 500;
                TradeNewYork = true;
                NewYorkStart = 700;
                NewYorkEnd = 1000;
                NewsBlackouts = "0825-0835";
                FlattenTime = 1555;

                RiskPerTrade = 200;
                MaxContracts = 5;
                DailyLossLimit = 500;
                UseDrawdownGuard = true;
                MaxDrawdown = 2000;
                DrawdownBuffer = 300;
                PeakBalance = 0;

                PrintEvents = true;
                ShowDrawings = true;
                LabelTextSize = 9;
                StatusTextSize = 10;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, 1);
            }
            else if (State == State.DataLoaded)
            {
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch (Exception) { setupError = "New York time zone not found on this PC"; }
                labelFont = new SimpleFont("Arial", LabelTextSize);
                statusFont = new SimpleFont("Arial", StatusTextSize);
                buy = new Side(); buy.Dir = 1; buy.Name = "Buy";
                sell = new Side(); sell.Dir = -1; sell.Name = "Sell";
                CheckSettings();
                setupOk = setupError == "";
                if (!setupOk)
                    Print("IctOneShotStrategy is NOT trading: " + setupError);
            }
            else if (State == State.Historical)
            {
                if (ChartControl != null)
                    textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.Realtime)
            {
                // an order still working at the end of the historical bars becomes a live order
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
            }
        }

        private void CheckSettings()
        {
            if (setupError != "")
                return;
            if (BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || (BarsPeriod.Value != 5 && BarsPeriod.Value != 15))
                setupError = "use a 5-minute or 15-minute chart";
            else if (OnlyInstrument.Trim() != "" && Instrument.MasterInstrument.Name != OnlyInstrument.Trim().ToUpperInvariant())
                setupError = "this chart is " + Instrument.MasterInstrument.Name + ", the strategy is set to " + OnlyInstrument;
            else if (MaxRewardRisk < MinRewardRisk)
                setupError = "Max reward:risk is below Min reward:risk";
            else if (Hm(LondonEnd) <= Hm(LondonStart) || Hm(NewYorkEnd) <= Hm(NewYorkStart) || Hm(NewYorkEnd) > Hm(FlattenTime)
                     || Hm(FlattenTime) >= SessionStartMin)
                setupError = "kill zones must end after they start, and before the flatten time";
            else
                foreach (string part in NewsBlackouts.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] ab = part.Split('-');
                    int a, b;
                    if (ab.Length != 2 || !int.TryParse(ab[0], out a) || !int.TryParse(ab[1], out b) || Hm(b) <= Hm(a))
                    {
                        // a mistyped blackout must not silently mean "no blackout"
                        setupError = "news blackout '" + part + "' is not HHMM-HHMM";
                        return;
                    }
                    blackouts.Add(new[] { Hm(a), Hm(b) });
                }
        }

        protected override void OnBarUpdate()
        {
            if (!setupOk)
            {
                if (BarsInProgress == 0 && ShowDrawings)
                    DrawStatus();
                return;
            }
            if (BarsInProgress == 0)
                OnChartBar();
            else if (BarsInProgress == 1 && CurrentBars[0] >= 2 * SwingStrength + 3)
                OnMinute();
        }

        #region Structure (chart candles)

        private void OnChartBar()
        {
            DateTime start = ToNy(Time[0]).AddMinutes(-BarsPeriod.Value);
            int startMin = start.Hour * 60 + start.Minute;
            RollDay(start);
            if (CurrentBar < 2 * SwingStrength + 3)
            {
                AddToCandles(startMin);
                return;
            }

            AddSessionLevels(startMin);
            foreach (Level l in levels)
                if (l.TakenBar < 0 && (l.IsHigh ? High[0] > l.Price : Low[0] < l.Price))
                    l.TakenBar = CurrentBar;
            AddToCandles(startMin);
            UpdateSwings();
            UpdateFvgs();

            StepSide(buy, startMin);
            StepSide(sell, startMin);

            if (ShowDrawings)
                DrawAll();
        }

        private void RollDay(DateTime start)
        {
            DateTime d = start.AddMinutes(24 * 60 - SessionStartMin).Date;   // 18:00 belongs to the next day
            if (d == tradingDay)
                return;
            DateTime w = d.AddDays(-(((int)d.DayOfWeek + 6) % 7));           // Monday of that week
            bool newWeek = w != tradingWeek;

            bool only1D = Liquidity == OsokLiquidity.Daily1D;
            dayCount++;
            if (only1D)
                levels.RemoveAll(l => l.TakenBar >= 0 || dayCount - l.DayNo > DailyLookback);
            else
                levels.RemoveAll(l => !l.Weekly || newWeek);
            if (day != null)
            {
                dailyBias = NextBias(dailyBias, prevDay, day);
                if (day.Complete)
                    AddLevelPair(only1D ? "1D " + tradingDay.ToString("MM-dd") : "Prev day", day.High, day.Low, false);
            }
            if (newWeek && week != null)
            {
                weeklyBias = NextBias(weeklyBias, prevWeek, week);
                if (week.Complete && !only1D)
                    AddLevelPair("Prev week", week.High, week.Low, true);
            }
            if (newWeek)
            {
                prevWeek = week;
                week = new Candle();
                week.Complete = prevWeek != null;
            }
            prevDay = day;
            day = new Candle();
            day.Complete = prevDay != null;

            if (OneShot == OsokOneShot.PerDay || newWeek)
                shotUsed = false;
            tradingDay = d;
            tradingWeek = w;
            dayStartBar = CurrentBar;
            asiaHigh = londonHigh = double.MinValue;
            asiaLow = londonLow = double.MaxValue;
            asiaDone = londonDone = false;
            dayStartProfit = ClosedProfit();
            dayPnl = 0;
            dayHalted = false;
            ResetSide(buy, "new day");
            ResetSide(sell, "new day");
            Note("---- " + d.ToString("ddd yyyy-MM-dd") + "  bias: day " + BiasText(dailyBias) + ", week " + BiasText(weeklyBias));
        }

        /// <summary>Close beyond the old high / low = continuation; a run on it that closes back inside = reversal;
        /// an inside or two-sided candle keeps the bias it had.</summary>
        private static int NextBias(int current, Candle before, Candle last)
        {
            if (before == null || !before.Complete || !last.Complete)
                return current;
            if (last.Close > before.High) return 1;
            if (last.Close < before.Low) return -1;
            bool ranHigh = last.High > before.High, ranLow = last.Low < before.Low;
            if (ranLow && !ranHigh) return 1;
            if (ranHigh && !ranLow) return -1;
            return current;
        }

        private bool BiasAllows(int dir)
        {
            switch (BiasMode)
            {
                case OsokBias.Daily: return dailyBias == dir;
                case OsokBias.Weekly: return weeklyBias == dir;
                case OsokBias.DailyAndWeekly: return dailyBias == dir && weeklyBias == dir;
                default: return true;
            }
        }

        private void AddLevelPair(string name, double high, double low, bool weekly)
        {
            foreach (bool isHigh in new[] { true, false })
            {
                Level l = new Level();
                l.Name = name + (isHigh ? " high" : " low");
                l.Price = isHigh ? high : low;
                l.IsHigh = isHigh;
                l.Weekly = weekly;
                l.FromBar = CurrentBar;
                l.DayNo = dayCount;
                levels.Add(l);
            }
        }

        private void AddSessionLevels(int startMin)
        {
            if (Liquidity == OsokLiquidity.Daily1D)
                return;
            bool evening = startMin >= SessionStartMin;
            if (!evening && !asiaDone)
            {
                asiaDone = true;
                if (asiaHigh > asiaLow)
                    AddLevelPair("Asia", asiaHigh, asiaLow, false);
            }
            if (!evening && !londonDone && startMin >= Hm(LondonEnd))
            {
                londonDone = true;
                if (londonHigh > londonLow)
                    AddLevelPair("London", londonHigh, londonLow, false);
            }
        }

        private void AddToCandles(int startMin)
        {
            foreach (Candle c in new[] { day, week })
            {
                c.High = Math.Max(c.High, High[0]);
                c.Low = Math.Min(c.Low, Low[0]);
                c.Close = Close[0];
            }
            if (startMin >= AsiaStartMin)
            {
                asiaHigh = Math.Max(asiaHigh, High[0]);
                asiaLow = Math.Min(asiaLow, Low[0]);
            }
            else if (startMin >= Hm(LondonStart) && startMin < Hm(LondonEnd))
            {
                londonHigh = Math.Max(londonHigh, High[0]);
                londonLow = Math.Min(londonLow, Low[0]);
            }
        }

        /// <summary>Swing high: higher than the N candles before (strictly) and at least as high as the N after.</summary>
        private void UpdateSwings()
        {
            int n = SwingStrength;
            bool isHigh = true, isLow = true;
            for (int q = 1; q <= n; q++)
            {
                if (High[n] <= High[n + q] || High[n] < High[n - q]) isHigh = false;
                if (Low[n] >= Low[n + q] || Low[n] > Low[n - q]) isLow = false;
            }
            if (isHigh) { SwingPoint s = new SwingPoint(); s.Bar = CurrentBar - n; s.Price = High[n]; swingHighs.Add(s); }
            if (isLow) { SwingPoint s = new SwingPoint(); s.Bar = CurrentBar - n; s.Price = Low[n]; swingLows.Add(s); }
            if (swingHighs.Count > 200) swingHighs.RemoveAt(0);
            if (swingLows.Count > 200) swingLows.RemoveAt(0);
        }

        private void UpdateFvgs()
        {
            double minGap = MinFvgTicks * TickSize - 1e-9;
            if (Low[0] - High[2] >= minGap)
            {
                Fvg f = new Fvg(); f.Dir = 1; f.Bar = CurrentBar; f.Top = Low[0]; f.Bottom = High[2]; fvgs.Add(f);
            }
            else if (Low[2] - High[0] >= minGap)
            {
                Fvg f = new Fvg(); f.Dir = -1; f.Bar = CurrentBar; f.Top = Low[2]; f.Bottom = High[0]; fvgs.Add(f);
            }
            fvgs.RemoveAll(x => CurrentBar - x.Bar > 3 * MaxSetupBars);
        }

        private void StepSide(Side s, int startMin)
        {
            if (s.State == Step.InTrade)
                return;
            if (shotUsed || !BiasAllows(s.Dir))
            {
                ResetSide(s, "not allowed");
                return;
            }
            int d = s.Dir;
            double extreme = d > 0 ? Low[0] : High[0];

            if (s.State != Step.Idle && (extreme - s.Ext) * d < 0)
            {
                // price ran further: new extreme, so a new MSS is needed
                if (s.State != Step.Swept)
                {
                    Note(s.Name + ": new extreme " + Px(extreme) + ", back to waiting for the MSS");
                    CancelEntry(s, "new extreme");
                    RemoveAttempt(s);
                }
                s.State = Step.Swept;
                s.Ext = extreme;
                s.ExtBar = CurrentBar;
            }

            // a sweep counts from midnight New York to the end of the last kill zone
            if ((s.State == Step.Idle || s.State == Step.Swept) && startMin < LastKillZoneEnd())
                foreach (Level l in levels)
                    if (l.TakenBar == CurrentBar && l.IsHigh == (d < 0))
                    {
                        if (s.State == Step.Idle)
                        {
                            s.State = Step.Swept;
                            s.Ext = extreme;
                            s.ExtBar = CurrentBar;
                            s.Attempt++;
                        }
                        s.SweepBar = CurrentBar;
                        s.LevelName = l.Name;
                        Note(s.Name + ": " + l.Name + " " + Px(l.Price) + " swept");
                    }

            if (s.State == Step.Swept)
            {
                if (CurrentBar - s.SweepBar > MaxSetupBars)
                {
                    ResetSide(s, "no MSS within " + MaxSetupBars + " candles of the sweep");
                    return;
                }
                SwingPoint sw = SwingBefore(d > 0 ? swingHighs : swingLows, s.ExtBar);
                if (sw == null || CurrentBar == s.ExtBar || (Close[0] - sw.Price) * d <= 0)
                    return;
                s.State = Step.Shifted;
                s.MssBar = CurrentBar;
                s.MssLevel = sw.Price;
                s.SwingBar = sw.Bar;
                s.Leg = d > 0 ? double.MinValue : double.MaxValue;
                for (int ago = CurrentBar - s.ExtBar - 1; ago >= 0; ago--)
                    s.Leg = d > 0 ? Math.Max(s.Leg, High[ago]) : Math.Min(s.Leg, Low[ago]);
                Note(s.Name + ": MSS, close " + Px(Close[0]) + " through " + Px(sw.Price));
            }

            bool legGrew = (d > 0 ? High[0] - s.Leg : s.Leg - Low[0]) > 0;
            if (legGrew)
                s.Leg = d > 0 ? High[0] : Low[0];

            if (s.State == Step.Shifted)
            {
                // the gap is only complete one candle after the candle that made it
                if (RequireFvg && !fvgs.Any(f => InLeg(f, s)))
                {
                    if (CurrentBar - s.MssBar >= 2)
                        ResetSide(s, "MSS without a fair value gap (no displacement)");
                    return;
                }
                s.State = Step.Ready;
                s.ReadyBar = CurrentBar;
                s.Entry = 0;
                PriceSetup(s);
                return;
            }

            // Ready: order waiting or working
            if (CurrentBar - s.MssBar > MaxSetupBars)
                ResetSide(s, "not filled within " + MaxSetupBars + " candles of the MSS");
            else if (levels.Any(l => l.TakenBar == CurrentBar && l.IsHigh == (d > 0))
                     && !levels.Any(l => l.TakenBar < 0 && l.IsHigh == (d > 0)))
                ResetSide(s, "all liquidity on the target side was taken before the entry");
            else if (legGrew)
                PriceSetup(s);
        }

        private static bool InLeg(Fvg f, Side s)
        {
            return f.Dir == s.Dir && f.Bar - 1 >= s.ExtBar;   // its middle candle is part of the leg
        }

        private static SwingPoint SwingBefore(List<SwingPoint> list, int bar)
        {
            for (int q = list.Count - 1; q >= 0; q--)
                if (list[q].Bar < bar)
                    return list[q];
            return null;
        }

        /// <summary>Entry in the OTE zone of the leg, stop beyond the sweep, target at liquidity.</summary>
        private void PriceSetup(Side s)
        {
            int d = s.Dir;
            double leg = (s.Leg - s.Ext) * d;
            double shallow = s.Leg - d * OteShallow * leg, deep = s.Leg - d * OteDeep * leg;
            double entry = s.Leg - d * OteLevel * leg;
            s.FromFvg = false;
            foreach (Fvg f in fvgs)
            {
                if (!InLeg(f, s))
                    continue;
                double near = d > 0 ? f.Top : f.Bottom, far = d > 0 ? f.Bottom : f.Top;
                if ((near - deep) * d < 0 || (shallow - far) * d < 0)
                    continue;                                       // the gap is not in the OTE zone
                double e = d > 0 ? Math.Min(near, shallow) : Math.Max(near, shallow);
                if (!s.FromFvg || (e - entry) * d > 0)
                    entry = e;                                      // the gap price reaches first
                s.FromFvg = true;
            }
            entry = Instrument.MasterInstrument.RoundToTickSize(entry);
            double stop = Instrument.MasterInstrument.RoundToTickSize(s.Ext - d * StopBufferTicks * TickSize);
            double risk = (entry - stop) * d;

            // first untaken level at least Min R away; never further than Max R; Min R if there is none
            double target = entry + d * MinRewardRisk * risk;
            s.TargetName = MinRewardRisk.ToString("0.##") + "R";
            Level pool = null;
            foreach (Level l in levels)
                if (l.TakenBar < 0 && l.IsHigh == (d > 0) && (l.Price - target) * d >= 0
                    && (pool == null || (pool.Price - l.Price) * d > 0))
                    pool = l;
            if (pool != null)
            {
                double furthest = entry + d * MaxRewardRisk * risk;
                bool capped = (pool.Price - furthest) * d > 0;
                target = capped ? furthest : pool.Price;
                s.TargetName = capped ? MaxRewardRisk.ToString("0.##") + "R" : pool.Name;
            }
            target = Instrument.MasterInstrument.RoundToTickSize(target);

            bool moved = Math.Abs(entry - s.Entry) > TickSize / 2 || Math.Abs(target - s.Target) > TickSize / 2;
            s.Entry = entry;
            s.Stop = stop;
            s.Target = target;
            if (!moved)
                return;
            s.PricedAt = Time[0];
            s.Skip = "";
            s.Replace = working == s;
            Note(string.Format("{0}: entry {1} ({2}) stop {3} target {4} ({5})", s.Name, Px(entry),
                               s.FromFvg ? "FVG in OTE" : "OTE", Px(stop), Px(target), s.TargetName));
        }

        private void ResetSide(Side s, string why)
        {
            if (s.State == Step.Idle || s.State == Step.InTrade)
                return;
            Note(s.Name + ": setup dropped (" + why + ")");
            CancelEntry(s, why);
            RemoveAttempt(s);
            s.State = Step.Idle;
        }

        #endregion

        #region Orders and risk (1-minute series)

        private void OnMinute()
        {
            DateTime ny = ToNy(Time[0]);
            int now = ny.Hour * 60 + ny.Minute;
            UpdateRisk();
            exitSent = false;       // still open a minute after a flatten: send it again

            bool flatTime = now >= Hm(FlattenTime) && now < SessionStartMin;
            bool halted = dayHalted || accountHalted;
            bool window = InKillZone(now) && !InBlackout(now) && !halted;

            if (Position.MarketPosition != MarketPosition.Flat)
            {
                if (entryOrder != null && !window)
                    CancelEntry(working, "rest of a part-filled order");
                if (working == null)
                    Flatten("late fill");
                else if (flatTime || halted)
                    Flatten(halted ? "risk limit" : "flatten time");
                else
                    MoveToBreakEven();
                return;
            }
            if (working != null)
            {
                if (!window)
                    CancelEntry(working, "outside the entry window");
                else if (working.Replace)
                    CancelEntry(working, "moving to the new OTE price");
            }

            foreach (Side s in new[] { buy, sell })
            {
                if (s.State != Step.Ready || working != null || shotUsed)
                    continue;
                if (!window)
                {
                    // price came to the entry while no order was allowed: do not chase it later
                    if (Time[0] > s.PricedAt && (s.Dir > 0 ? Low[0] <= s.Entry : High[0] >= s.Entry))
                        ResetSide(s, "entry reached outside the entry window");
                    continue;
                }
                Send(s);
            }
        }

        private void Send(Side s)
        {
            int d = s.Dir;
            if ((Close[0] - s.Stop) * d <= 0)
            {
                ResetSide(s, "price already through the stop");
                return;
            }
            double risk = (s.Entry - s.Stop) * d;
            double perContract = risk * Instrument.MasterInstrument.PointValue;
            double room = RiskRoom();
            int qty = (int)Math.Min(MaxContracts, Math.Floor(room / perContract + 1e-9));
            string skip = risk < MinStopPoints - 1e-9 ? "stop only " + risk.ToString("0.0") + " points away"
                        : qty < 1 ? string.Format("1 contract risks ${0:0}, allowed ${1:0}", perContract, Math.Max(0, room)) : "";
            if (skip != "")
            {
                if (s.Skip == "")
                    Note(s.Name + ": not sent, " + skip);
                s.Skip = skip;
                return;
            }
            s.Skip = "";
            s.Replace = false;
            string signal = d > 0 ? LongSignal : ShortSignal;
            SetStopLoss(signal, CalculationMode.Price, s.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, s.Target);
            working = s;
            cancelSent = false;
            tradeRisk = risk;
            if (s.SentBar < 0)
                s.SentBar = CurrentBars[0];
            Note(string.Format("{0}: LIMIT x{1} @ {2} stop {3} target {4}, risk ${5:0}", s.Name, qty, Px(s.Entry), Px(s.Stop),
                               Px(s.Target), qty * perContract));
            Order o = d > 0 ? EnterLongLimit(1, true, qty, s.Entry, signal) : EnterShortLimit(1, true, qty, s.Entry, signal);
            if (o == null)
            {
                Note(s.Name + ": NinjaTrader ignored the order");
                working = null;
            }
        }

        private void CancelEntry(Side s, string why)
        {
            if (s == null || working != s || entryOrder == null || cancelSent)
                return;
            cancelSent = true;
            Note(s.Name + ": order cancelled (" + why + ")");
            CancelOrder(entryOrder);
        }

        private void Flatten(string why)
        {
            if (exitSent)
                return;
            exitSent = true;
            Note("flat: " + why);
            if (Position.MarketPosition == MarketPosition.Long) ExitLong(1, Position.Quantity, FlatSignal, LongSignal);
            else ExitShort(1, Position.Quantity, FlatSignal, ShortSignal);
        }

        private void MoveToBreakEven()
        {
            if (BreakEvenAtR <= 0 || breakEvenDone || exitSent)
                return;
            int d = Position.MarketPosition == MarketPosition.Long ? 1 : -1;
            if ((Close[0] - Position.AveragePrice) * d < BreakEvenAtR * tradeRisk)
                return;
            breakEvenDone = true;
            double be = Instrument.MasterInstrument.RoundToTickSize(Position.AveragePrice);
            SetStopLoss(d > 0 ? LongSignal : ShortSignal, CalculationMode.Price, be, false);
            Note("stop moved to break-even " + Px(be));
        }

        private double ClosedProfit()
        {
            return SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
        }

        /// <summary>Daily loss limit (always) and trailing drawdown (live, sim and playback accounts, not backtests).</summary>
        private void UpdateRisk()
        {
            double open = Position.MarketPosition == MarketPosition.Flat ? 0
                        : Position.GetUnrealizedProfitLoss(PerformanceUnit.Currency, Close[0]);
            dayPnl = ClosedProfit() - dayStartProfit + open;
            if (!dayHalted && dayPnl <= -DailyLossLimit)
            {
                dayHalted = true;
                Note(string.Format("DAILY LOSS LIMIT: {0:0} today, no more trades until 18:00", dayPnl));
            }
            if (!UseDrawdownGuard || State != State.Realtime)
                return;
            double cash = Account.Get(AccountItem.CashValue, Currency.UsDollar);
            balance = cash > 0 ? cash + open : 0;      // 0 = the connection does not report it: no new trades
            if (balance <= 0)
                return;
            peakBalance = Math.Max(peakBalance, Math.Max(PeakBalance, balance));
            if (!accountHalted && balance <= FailBalance() + DrawdownBuffer)
            {
                accountHalted = true;
                Note(string.Format("DRAWDOWN GUARD: balance {0:0}, account fails at {1:0}. Trading stopped.", balance, FailBalance()));
            }
        }

        private double FailBalance() { return peakBalance - MaxDrawdown; }

        /// <summary>Dollars the next trade may lose: never more than what is left of the daily limit or the drawdown.</summary>
        private double RiskRoom()
        {
            double room = Math.Min(RiskPerTrade, DailyLossLimit + dayPnl);
            if (UseDrawdownGuard && State == State.Realtime)
                room = balance <= 0 ? 0 : Math.Min(room, balance - FailBalance() - DrawdownBuffer);
            return room;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time,
                                              ErrorCode error, string nativeError)
        {
            if (orderState == OrderState.Filled && order.Name != LongSignal && order.Name != ShortSignal)
            {
                lastExitKind = order.Name == "Profit target" ? 1 : order.Name == "Stop loss" ? 2 : 3;
                lastExitPrice = averageFillPrice;
                return;
            }
            if (order.Name != LongSignal && order.Name != ShortSignal)
                return;
            entryOrder = Order.IsTerminalState(orderState) ? null : order;
            if (working == null)
                return;
            if (filled > 0 && working.State != Step.InTrade)
            {
                // the one shot is used by the first contract filled
                shotUsed = true;
                exitSent = false;
                breakEvenDone = false;
                working.State = Step.InTrade;
                working.FillPending = true;
                Note(working.Name + ": filled at " + Px(averageFillPrice));
            }
            else if (entryOrder == null && filled == 0)
            {
                if (orderState == OrderState.Rejected)
                    Note(working.Name + ": ORDER REJECTED " + nativeError);
                working = null;
            }
        }

        protected override void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition)
        {
            if (marketPosition != MarketPosition.Flat)
            {
                // the trade is already closed, but the rest of a part-filled order filled before its cancel arrived
                if (working == null)
                    Flatten("late fill");
                return;
            }
            exitSent = false;
            if (working == null || working.State != Step.InTrade)
                return;
            CancelEntry(working, "position closed, rest of a part-filled order");
            Note(working.Name + ": closed at " + Px(lastExitPrice) + (lastExitKind == 1 ? " (target)" : lastExitKind == 2 ? " (stop)" : ""));
            working.State = Step.Idle;
            working.ClosePending = true;
            working = null;
        }

        #endregion

        #region Drawing

        private string Key(Side s) { return "osok_" + tradingDay.ToString("yyyyMMdd") + (s.Dir > 0 ? "_B" : "_S") + s.Attempt + "_"; }

        private int Ago(int bar) { return Math.Max(0, CurrentBars[0] - bar); }

        private static string Px(double p) { return p.ToString("0.0"); }

        private void Text(string tag, string text, int barsAgo, double y, int offset, Brush colour)
        {
            Draw.Text(this, tag, false, text, barsAgo, y, offset, colour, labelFont, System.Windows.TextAlignment.Center,
                      Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void HLine(string tag, int fromBar, int toBar, double y, Brush colour, DashStyleHelper dash)
        {
            Draw.Line(this, tag, false, Ago(fromBar), y, Ago(toBar), y, colour, dash, 1);
        }

        private void DrawAll()
        {
            string dayKey = "osok_" + tradingDay.ToString("yyyyMMdd") + "_";
            foreach (Level l in levels)
            {
                if (l.TakenBar >= 0 && l.TakenBar != CurrentBar)
                    continue;       // the line ends where the level was taken
                Brush c = l.IsHigh ? Brushes.IndianRed : Brushes.SteelBlue;
                int from = Math.Max(l.FromBar, dayStartBar);
                HLine(dayKey + l.Name, from, CurrentBar, l.Price, c, DashStyleHelper.Dash);
                Text(dayKey + l.Name + "T", l.Name + " " + Px(l.Price), Ago(from + 6), l.Price, l.IsHigh ? 8 : -8, c);
            }
            DrawSide(buy);
            DrawSide(sell);
            if (State == State.Realtime || CurrentBar >= Bars.Count - 2)
                DrawStatus();
        }

        private void DrawSide(Side s)
        {
            int d = s.Dir;
            string k = Key(s);
            if (s.State == Step.Idle && !s.ClosePending)
                return;
            Brush c = d > 0 ? Brushes.DodgerBlue : Brushes.Orange;
            if (d > 0) Draw.TriangleUp(this, k + "sw", false, Ago(s.ExtBar), s.Ext - 5 * TickSize, c);
            else Draw.TriangleDown(this, k + "sw", false, Ago(s.ExtBar), s.Ext + 5 * TickSize, c);
            Text(k + "swT", "Sweep " + s.LevelName + " " + Px(s.Ext), Ago(s.ExtBar), s.Ext, d > 0 ? -24 : 24, c);
            if (s.State == Step.Swept)
                return;
            HLine(k + "mss", s.SwingBar, s.MssBar, s.MssLevel, Brushes.Aqua, DashStyleHelper.Solid);
            Text(k + "mssT", "MSS " + Px(s.MssLevel), Ago(s.SwingBar), s.MssLevel, d > 0 ? 8 : -8, Brushes.Aqua);
            if (s.State == Step.Shifted)
                return;

            if (s.State == Step.Ready)
            {
                double leg = s.Leg - s.Ext;
                Draw.Rectangle(this, k + "ote", false, Ago(s.MssBar), s.Leg - OteShallow * leg, 0, s.Leg - OteDeep * leg,
                               Brushes.Transparent, Brushes.Gold, 15);
                Text(k + "oteT", "OTE", Ago(s.MssBar), s.Leg - (OteShallow + OteDeep) / 2 * leg, 0, Brushes.Gold);
            }
            int from = s.SentBar >= 0 ? s.SentBar : s.ReadyBar;
            string en = s.Name + " " + Px(s.Entry), sl = "Stop " + Px(s.Stop), tp = "Target " + Px(s.Target) + " (" + s.TargetName + ")";
            if (s.ClosePending)
            {
                if (lastExitKind == 1) tp += "  hit";
                else if (lastExitKind == 2) sl += "  hit at " + Px(lastExitPrice);
                else en += "  flat at " + Px(lastExitPrice);
            }
            int mid = Ago((from + CurrentBar) / 2);
            HLine(k + "en", from, CurrentBar, s.Entry, Brushes.Gold, DashStyleHelper.Solid);
            HLine(k + "sl", from, CurrentBar, s.Stop, Brushes.Red, DashStyleHelper.Solid);
            HLine(k + "tp", from, CurrentBar, s.Target, Brushes.LimeGreen, DashStyleHelper.Solid);
            Text(k + "enT", en, mid, s.Entry, 8, Brushes.Gold);
            Text(k + "slT", sl, mid, s.Stop, 8, Brushes.Red);
            Text(k + "tpT", tp, mid, s.Target, 8, Brushes.LimeGreen);
            if (s.FillPending)
            {
                s.FillPending = false;
                if (d > 0) Draw.ArrowUp(this, k + "fill", false, 0, Low[0] - 5 * TickSize, Brushes.LimeGreen);
                else Draw.ArrowDown(this, k + "fill", false, 0, High[0] + 5 * TickSize, Brushes.Red);
            }
            if (s.ClosePending)
            {
                s.ClosePending = false;
                s.SentBar = -1;
            }
        }

        /// <summary>Take an attempt that never became a trade off the chart.</summary>
        private void RemoveAttempt(Side s)
        {
            s.SentBar = -1;
            if (!ShowDrawings)
                return;
            foreach (string p in new[] { "sw", "swT", "mss", "mssT", "ote", "oteT", "en", "enT", "sl", "slT", "tp", "tpT" })
                RemoveDrawObject(Key(s) + p);
        }

        private string StateText(Side s)
        {
            if (s.State == Step.InTrade) return "in the trade, entry " + Px(s.Entry) + " stop " + Px(s.Stop) + " target " + Px(s.Target);
            if (shotUsed) return "done, shot used";
            if (!BiasAllows(s.Dir)) return "off (bias)";
            switch (s.State)
            {
                case Step.Idle: return "waiting for a sweep";
                case Step.Swept: return s.LevelName + " swept, waiting for the MSS";
                case Step.Shifted: return "MSS, waiting for the fair value gap";
                default:
                    return (working == s ? "order working " : s.Skip != "" ? "not sent (" + s.Skip + ") " : "ready ") + Px(s.Entry)
                           + " stop " + Px(s.Stop) + " target " + Px(s.Target);
            }
        }

        private void DrawStatus()
        {
            string text;
            if (!setupOk)
                text = "ICT One Shot: NOT TRADING - " + setupError;
            else
            {
                string guard = !UseDrawdownGuard ? "off" : State != State.Realtime ? "starts when live"
                             : balance <= 0 ? "account balance not readable, NO NEW TRADES"
                             : string.Format("balance {0:0}, peak {1:0}, fails at {2:0}{3}", balance, peakBalance, FailBalance(),
                                             accountHalted ? "  STOPPED" : "");
                text = "ICT One Shot (" + (OneShot == OsokOneShot.PerDay ? "1 trade a day" : "1 trade a week") + ")\n"
                     + "Bias: day " + BiasText(dailyBias) + ", week " + BiasText(weeklyBias) + "  (using " + BiasMode + ")\n"
                     + "Buy: " + StateText(buy) + "\n"
                     + "Sell: " + StateText(sell) + "\n"
                     + string.Format("Today: {0:0} / limit -{1:0}{2}\n", dayPnl, DailyLossLimit, dayHalted ? "  STOPPED" : "")
                     + "Drawdown guard: " + guard + "\n"
                     + "Last: " + lastNote;
            }
            Draw.TextFixed(this, "osok_status", text, TextPosition.TopLeft, textBrush ?? Brushes.White, statusFont,
                           Brushes.Transparent, Brushes.Transparent, 0);
        }

        #endregion

        #region Helpers

        private bool InKillZone(int now)
        {
            return (TradeLondon && now >= Hm(LondonStart) && now < Hm(LondonEnd))
                || (TradeNewYork && now >= Hm(NewYorkStart) && now < Hm(NewYorkEnd));
        }

        private int LastKillZoneEnd()
        {
            return TradeNewYork ? Hm(NewYorkEnd) : TradeLondon ? Hm(LondonEnd) : 0;
        }

        private bool InBlackout(int now)
        {
            foreach (int[] b in blackouts)
                if (now >= b[0] && now < b[1])
                    return true;
            return false;
        }

        private DateTime ToNy(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private static int Hm(int hhmm) { return hhmm / 100 * 60 + hhmm % 100; }

        private static string BiasText(int b) { return b > 0 ? "BUY" : b < 0 ? "SELL" : "none yet"; }

        private void Note(string text)
        {
            lastNote = text;
            if (PrintEvents)
                Print(ToNy(Time[0]).ToString("yyyy-MM-dd HH:mm") + " NY  " + text);
        }

        #endregion

        #region Properties

        [NinjaScriptProperty]
        [Display(Name = "Trade only this instrument", Description = "Empty = any. MGC keeps it off the 10x larger GC.", Order = 1, GroupName = "1. One shot one kill")]
        public string OnlyInstrument { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "One shot", Description = "One trade per day or per week.", Order = 2, GroupName = "1. One shot one kill")]
        public OsokOneShot OneShot { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Bias from", Order = 3, GroupName = "1. One shot one kill")]
        public OsokBias BiasMode { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Liquidity from", Description = "Levels for the sweep and the target. Daily1D: untaken highs / lows of the last 20 daily candles.", Order = 4, GroupName = "1. One shot one kill")]
        public OsokLiquidity Liquidity { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Swing strength (candles each side)", Order = 1, GroupName = "2. Setup")]
        public int SwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(3, 80)]
        [Display(Name = "Max candles sweep to MSS, and MSS to fill", Order = 2, GroupName = "2. Setup")]
        public int MaxSetupBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require a fair value gap", Order = 3, GroupName = "2. Setup")]
        public bool RequireFvg { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 4, GroupName = "2. Setup")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 0.9)]
        [Display(Name = "OTE level when no FVG is in the zone", Order = 5, GroupName = "2. Setup")]
        public double OteLevel { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer beyond the sweep (ticks)", Order = 6, GroupName = "2. Setup")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 1000)]
        [Display(Name = "Min stop distance (points)", Order = 7, GroupName = "2. Setup")]
        public double MinStopPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Min reward:risk", Order = 8, GroupName = "2. Setup")]
        public double MinRewardRisk { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 20)]
        [Display(Name = "Max reward:risk", Order = 9, GroupName = "2. Setup")]
        public double MaxRewardRisk { get; set; }

        [NinjaScriptProperty]
        [Range(0, 20)]
        [Display(Name = "Stop to break-even at R (0 = off)", Order = 10, GroupName = "2. Setup")]
        public double BreakEvenAtR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade London kill zone", Order = 1, GroupName = "3. Times (HHMM New York)")]
        public bool TradeLondon { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1759)]
        [Display(Name = "London start", Order = 2, GroupName = "3. Times (HHMM New York)")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1759)]
        [Display(Name = "London end", Order = 3, GroupName = "3. Times (HHMM New York)")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York kill zone", Order = 4, GroupName = "3. Times (HHMM New York)")]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1759)]
        [Display(Name = "New York start", Order = 5, GroupName = "3. Times (HHMM New York)")]
        public int NewYorkStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1759)]
        [Display(Name = "New York end", Order = 6, GroupName = "3. Times (HHMM New York)")]
        public int NewYorkEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "News blackouts", Description = "Every day, no entry orders in these times. Example: 0825-0835,0955-1005", Order = 7, GroupName = "3. Times (HHMM New York)")]
        public string NewsBlackouts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1759)]
        [Display(Name = "Flatten time", Order = 8, GroupName = "3. Times (HHMM New York)")]
        public int FlattenTime { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100000)]
        [Display(Name = "Risk per trade ($)", Description = "Contracts = risk / stop distance, rounded down. No trade if one contract is too much.", Order = 1, GroupName = "4. Funded account")]
        public double RiskPerTrade { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Order = 2, GroupName = "4. Funded account")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100000)]
        [Display(Name = "Daily loss limit ($)", Order = 3, GroupName = "4. Funded account")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trailing drawdown guard", Description = "Live, sim and playback accounts only, not backtests.", Order = 4, GroupName = "4. Funded account")]
        public bool UseDrawdownGuard { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000000)]
        [Display(Name = "Firm's max drawdown ($)", Order = 5, GroupName = "4. Funded account")]
        public double MaxDrawdown { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000000)]
        [Display(Name = "Stop this far before the drawdown ($)", Order = 6, GroupName = "4. Funded account")]
        public double DrawdownBuffer { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000000)]
        [Display(Name = "Account's highest balance so far ($)", Description = "From the firm's dashboard. 0 = the balance when the strategy is enabled.", Order = 7, GroupName = "4. Funded account")]
        public double PeakBalance { get; set; }

        [Display(Name = "Print events to Output window", Order = 1, GroupName = "5. Display")]
        public bool PrintEvents { get; set; }

        [Display(Name = "Show drawings", Order = 2, GroupName = "5. Display")]
        public bool ShowDrawings { get; set; }

        [Range(6, 30)]
        [Display(Name = "Label text size", Order = 3, GroupName = "5. Display")]
        public int LabelTextSize { get; set; }

        [Range(6, 30)]
        [Display(Name = "Status note text size", Order = 4, GroupName = "5. Display")]
        public int StatusTextSize { get; set; }

        #endregion
    }
}
