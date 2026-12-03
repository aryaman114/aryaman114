#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Indicators;
#endregion

// =====================================================================================
//  ICT Market Maker Buy / Sell Model (MMXM) - NinjaTrader 8 strategy
//
//  MMBM (buy model)  : HTF bullish order flow -> sell-side curve -> sell-side liquidity
//                      raid into an HTF discount array (SMR) -> bullish MSS with
//                      displacement / FVG -> entry -> target buy-side liquidity (DOL).
//  MMSM (sell model) : exact mirror.
//
//  Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//           then open the NinjaScript Editor and press F5 to compile.
//  Run it on your ENTRY timeframe chart (e.g. 5 min). The HTF is set in the inputs.
// =====================================================================================

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum MMXMBiasMode { Auto, LongOnly, ShortOnly, Both }
    public enum MMXMEntryModel { Model2022, IOFED, BreakerFVG, OTE }
    public enum MMXMFvgEntryLevel { NearEdge, ConsequentEncroachment, FarEdge }

    public class MMXMStrategy : Strategy
    {
        #region Internal types

        private enum LevelSource { HtfSwing, PrevDay, Session }
        private enum SetupState { Idle, Swept, MssConfirmed, Armed, InTrade }

        private class Level
        {
            public double Price;
            public bool IsHigh;          // true = buy-side liquidity, false = sell-side liquidity
            public LevelSource Source;
            public string Name;
            public DateTime Time;
            public bool Swept;
        }

        private class Zone              // HTF FVG or order block (PD array)
        {
            public int Dir;              // +1 bullish (discount array), -1 bearish (premium array)
            public double Top, Bottom;
            public DateTime Time;
            public int HtfBar;
            public string Kind;          // "FVG" or "OB"
            public bool Valid = true;
        }

        private class Fvg               // LTF fair value gap
        {
            public int Dir;
            public double Top, Bottom;
            public int Bar;              // middle candle bar index
            public int CreatedBar;       // bar on which the gap was confirmed
            public DateTime Time;
            public bool Valid = true;
        }

        private class Swing
        {
            public int Bar;
            public double Price;
            public DateTime Time;
        }

        private class Setup
        {
            public int Dir;              // +1 MMBM, -1 MMSM
            public int Id;
            public SetupState State = SetupState.Idle;

            public Level SweptLevel;
            public int SweepBar;
            public double Extreme;       // sweep low (MMBM) / sweep high (MMSM) = SMR extreme
            public int ExtremeBar;
            public DateTime ExtremeTime;

            public double MssLevel = double.NaN;
            public int MssSwingBar = -1;
            public DateTime MssSwingTime;
            public int MssBar = -1;

            public double LegExtreme;    // displacement high (MMBM) / low (MMSM) since the SMR
            public Zone ArrayHit;

            public double PrimRef, SmtRef, SmtExtreme;
            public bool SmtReady;

            public Fvg EntryFvg;
            public double EntryPrice, StopPrice, Tp1Price, Tp2Price;
            public string Tp2Name;
            public int ArmedBar;
            public DateTime ArmedTime;
            public bool BeMoved;
            public bool Counted;
            public double CumProfitAtEntry;

            public string SigA { get { return Dir > 0 ? "MMBM_A" : "MMSM_A"; } }
            public string SigB { get { return Dir > 0 ? "MMBM_B" : "MMSM_B"; } }
            public string Model { get { return Dir > 0 ? "MMBM" : "MMSM"; } }
        }

        private class SessionTracker
        {
            public string Name;
            public int Start, End;       // HHmm, NY time, window = (Start, End]
            public bool Active;
            public double High, Low;
            public DateTime StartTime;
        }

        #endregion

        #region Fields

        private const int IdxHtf = 1, IdxSmt = 2;
        private bool smtEnabled;

        private readonly List<Level> levels = new List<Level>();
        private readonly List<Zone> htfZones = new List<Zone>();
        private readonly List<Fvg> ltfFvgs = new List<Fvg>();
        private readonly List<Swing> ltfHighs = new List<Swing>();
        private readonly List<Swing> ltfLows = new List<Swing>();

        private Swing htfLastHigh, htfLastLow;
        private bool htfLastHighBroken, htfLastLowBroken;
        private int htfBias;             // +1 bullish, -1 bearish, 0 undefined

        private Setup longSetup, shortSetup;
        private int setupCounter;

        private Order entryOrderA, entryOrderB;

        private int tradesToday;
        private bool wonToday;

        private SessionTracker asia, london;
        private double dayHigh, dayLow;
        private bool dayStarted;
        private TimeZoneInfo nyTz;
        private ATR atr;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT Market Maker Buy/Sell Model (MMXM): HTF bias, SMR liquidity raid into an HTF PD array, MSS with displacement, then a 2022 / IOFED / Breaker+FVG / OTE entry. Partial at internal liquidity, runner to the draw on liquidity.";
                Name = "MMXMStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 2;
                EntryHandling = EntryHandling.UniqueEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 30;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.Infinite;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 0;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                TraceOrders = false;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // 1. Bias / timeframes
                BiasMode = MMXMBiasMode.Auto;
                HtfMinutes = 60;
                HtfSwingStrength = 2;
                LtfSwingStrength = 2;

                // 2. SMR liquidity
                UseHtfSwingLiquidity = true;
                UsePrevDayLiquidity = true;
                UseSessionLiquidity = true;
                AsiaStart = 2000; AsiaEnd = 0;
                LondonStart = 200; LondonEnd = 500;
                RequireHtfArray = true;
                UseHtfFvgArrays = true;
                UseHtfOrderBlocks = true;
                ArrayToleranceTicks = 4;
                HtfArrayMaxAgeBars = 120;
                RequireSmt = false;
                SmtInstrument = "ES 03-27";
                SmtInverse = false;
                SmtLookbackBars = 20;

                // 3. MSS / entry
                EntryModel = MMXMEntryModel.Model2022;
                FvgEntryLevel = MMXMFvgEntryLevel.ConsequentEncroachment;
                OteLevel = 0.705;
                MinFvgTicks = 2;
                MinDisplacementAtr = 0.0;
                MaxBarsSweepToMss = 30;
                FvgWaitBars = 4;
                EntryExpiryBars = 12;

                // 4. Risk
                Contracts = 2;
                Tp1Percent = 50;
                StopBufferTicks = 2;
                MaxStopTicks = 0;
                MinRR = 2.0;
                Tp1RMultiple = 0.0;
                Tp2FallbackR = 3.0;
                RequireDolTarget = false;
                BreakevenOffsetTicks = 1;

                // 5. Time / daily limits (New York time)
                TradeStart = 700;
                TradeEnd = 1200;
                CloseAtWindowEnd = false;
                MaxTradesPerDay = 2;
                StopAfterFirstWin = true;

                // 6. Visuals
                ShowDrawings = true;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, HtfMinutes);   // index 1 : HTF
                smtEnabled = RequireSmt && !string.IsNullOrWhiteSpace(SmtInstrument);
                if (smtEnabled)
                    AddDataSeries(SmtInstrument.Trim());           // index 2 : SMT instrument, same TF as chart
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(BarsArray[0], 14);
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch { nyTz = TimeZoneInfo.Local; }

                asia = new SessionTracker { Name = "Asia", Start = AsiaStart, End = AsiaEnd };
                london = new SessionTracker { Name = "London", Start = LondonStart, End = LondonEnd };
                longSetup = new Setup { Dir = 1 };
                shortSetup = new Setup { Dir = -1 };
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == IdxHtf) { ProcessHtf(); return; }
            if (BarsInProgress != 0) return;   // SMT series is only read, never processed

            if (CurrentBar < Math.Max(5, LtfSwingStrength * 2 + 2)) return;

            if (Bars.IsFirstBarOfSession)
            {
                tradesToday = 0;
                wonToday = false;
                // the session that just ended becomes the "previous day" liquidity
                if (dayStarted)
                {
                    levels.RemoveAll(l => l.Source == LevelSource.PrevDay);
                    AddLevel(dayHigh, true, LevelSource.PrevDay, "PDH", Time[1]);
                    AddLevel(dayLow, false, LevelSource.PrevDay, "PDL", Time[1]);
                }
                dayStarted = true;
                dayHigh = High[0];
                dayLow = Low[0];
            }
            else if (dayStarted)
            {
                dayHigh = Math.Max(dayHigh, High[0]);
                dayLow = Math.Min(dayLow, Low[0]);
            }

            int hhmm = NyHhmm(Time[0]);

            UpdateLtfSwings();
            UpdateLtfFvgs();
            UpdateSessionLevels(hhmm);

            bool htfReady = CurrentBars[IdxHtf] > HtfSwingStrength * 2 + 2;
            if (!htfReady)
            {
                MarkSweptLevels();
                return;
            }

            bool inWindow = InWindow(TradeStart, TradeEnd, hhmm);

            ProcessSetup(longSetup, inWindow);
            ProcessSetup(shortSetup, inWindow);

            if (CloseAtWindowEnd && !inWindow && Position.MarketPosition != MarketPosition.Flat)
            {
                if (Position.MarketPosition == MarketPosition.Long)
                {
                    ExitLong("Window end", longSetup.SigA);
                    ExitLong("Window end", longSetup.SigB);
                }
                else
                {
                    ExitShort("Window end", shortSetup.SigA);
                    ExitShort("Window end", shortSetup.SigB);
                }
            }

            MarkSweptLevels();
            DrawStatus();
        }

        #region HTF processing

        private void ProcessHtf()
        {
            int n = HtfSwingStrength;
            int cb = CurrentBars[IdxHtf];
            if (cb < n * 2 + 2) return;

            // --- HTF swing points (become liquidity levels) ---
            bool isHigh = true, isLow = true;
            double ph = Highs[IdxHtf][n], pl = Lows[IdxHtf][n];
            for (int i = 1; i <= n; i++)
            {
                if (!(ph > Highs[IdxHtf][n + i] && ph >= Highs[IdxHtf][n - i])) isHigh = false;
                if (!(pl < Lows[IdxHtf][n + i] && pl <= Lows[IdxHtf][n - i])) isLow = false;
            }
            if (isHigh)
            {
                htfLastHigh = new Swing { Bar = cb - n, Price = ph, Time = Times[IdxHtf][n] };
                htfLastHighBroken = false;
                AddLevel(ph, true, LevelSource.HtfSwing, "HTF BSL", Times[IdxHtf][n]);
            }
            if (isLow)
            {
                htfLastLow = new Swing { Bar = cb - n, Price = pl, Time = Times[IdxHtf][n] };
                htfLastLowBroken = false;
                AddLevel(pl, false, LevelSource.HtfSwing, "HTF SSL", Times[IdxHtf][n]);
            }

            // --- HTF order flow: break of the last swing sets the bias ---
            double c = Closes[IdxHtf][0];
            if (htfLastHigh != null && !htfLastHighBroken && c > htfLastHigh.Price) { htfBias = 1; htfLastHighBroken = true; }
            if (htfLastLow != null && !htfLastLowBroken && c < htfLastLow.Price) { htfBias = -1; htfLastLowBroken = true; }

            // --- HTF PD arrays: FVGs and order blocks ---
            double minGap = MinFvgTicks * TickSize;
            if (Lows[IdxHtf][0] - Highs[IdxHtf][2] >= minGap)
            {
                if (UseHtfFvgArrays)
                    htfZones.Add(new Zone { Dir = 1, Top = Lows[IdxHtf][0], Bottom = Highs[IdxHtf][2], Time = Times[IdxHtf][1], HtfBar = cb - 1, Kind = "FVG" });
                if (UseHtfOrderBlocks) AddHtfOrderBlock(1, cb);
            }
            if (Lows[IdxHtf][2] - Highs[IdxHtf][0] >= minGap)
            {
                if (UseHtfFvgArrays)
                    htfZones.Add(new Zone { Dir = -1, Top = Lows[IdxHtf][2], Bottom = Highs[IdxHtf][0], Time = Times[IdxHtf][1], HtfBar = cb - 1, Kind = "FVG" });
                if (UseHtfOrderBlocks) AddHtfOrderBlock(-1, cb);
            }

            // --- invalidate arrays that were closed through or are too old ---
            foreach (Zone z in htfZones)
            {
                if (!z.Valid) continue;
                if (z.Dir > 0 && c < z.Bottom) z.Valid = false;
                if (z.Dir < 0 && c > z.Top) z.Valid = false;
                if (cb - z.HtfBar > HtfArrayMaxAgeBars) z.Valid = false;
            }
            htfZones.RemoveAll(z => !z.Valid && cb - z.HtfBar > HtfArrayMaxAgeBars * 2);
        }

        // Bullish OB = last down-close candle before the displacement that created the bullish FVG (mirror for bearish).
        private void AddHtfOrderBlock(int dir, int cb)
        {
            for (int i = 2; i <= 6 && i <= cb; i++)
            {
                bool opposite = dir > 0 ? Closes[IdxHtf][i] < Opens[IdxHtf][i] : Closes[IdxHtf][i] > Opens[IdxHtf][i];
                if (!opposite) continue;
                int bar = cb - i;
                if (htfZones.Any(z => z.Kind == "OB" && z.HtfBar == bar && z.Dir == dir)) return;
                htfZones.Add(new Zone { Dir = dir, Top = Highs[IdxHtf][i], Bottom = Lows[IdxHtf][i], Time = Times[IdxHtf][i], HtfBar = bar, Kind = "OB" });
                return;
            }
        }

        #endregion

        #region LTF structure

        private void UpdateLtfSwings()
        {
            int n = LtfSwingStrength;
            bool isHigh = true, isLow = true;
            for (int i = 1; i <= n; i++)
            {
                if (!(High[n] > High[n + i] && High[n] >= High[n - i])) isHigh = false;
                if (!(Low[n] < Low[n + i] && Low[n] <= Low[n - i])) isLow = false;
            }
            if (isHigh) ltfHighs.Add(new Swing { Bar = CurrentBar - n, Price = High[n], Time = Time[n] });
            if (isLow) ltfLows.Add(new Swing { Bar = CurrentBar - n, Price = Low[n], Time = Time[n] });
            if (ltfHighs.Count > 300) ltfHighs.RemoveRange(0, 100);
            if (ltfLows.Count > 300) ltfLows.RemoveRange(0, 100);
        }

        private void UpdateLtfFvgs()
        {
            double minGap = MinFvgTicks * TickSize;
            if (Low[0] - High[2] >= minGap)
                ltfFvgs.Add(new Fvg { Dir = 1, Top = Low[0], Bottom = High[2], Bar = CurrentBar - 1, CreatedBar = CurrentBar, Time = Time[1] });
            if (Low[2] - High[0] >= minGap)
                ltfFvgs.Add(new Fvg { Dir = -1, Top = Low[2], Bottom = High[0], Bar = CurrentBar - 1, CreatedBar = CurrentBar, Time = Time[1] });

            foreach (Fvg f in ltfFvgs)
            {
                if (!f.Valid || f.CreatedBar == CurrentBar) continue;
                if (f.Dir > 0 && Close[0] < f.Bottom) f.Valid = false;
                if (f.Dir < 0 && Close[0] > f.Top) f.Valid = false;
            }
            if (ltfFvgs.Count > 400) ltfFvgs.RemoveRange(0, 150);
        }

        private void UpdateSessionLevels(int hhmm)
        {
            if (!UseSessionLiquidity) return;
            TrackSession(asia, hhmm);
            TrackSession(london, hhmm);
        }

        private void TrackSession(SessionTracker s, int hhmm)
        {
            bool inside = InWindow(s.Start, s.End, hhmm);
            if (inside)
            {
                if (!s.Active) { s.Active = true; s.High = High[0]; s.Low = Low[0]; s.StartTime = Time[0]; }
                else { s.High = Math.Max(s.High, High[0]); s.Low = Math.Min(s.Low, Low[0]); }
            }
            else if (s.Active)
            {
                s.Active = false;
                levels.RemoveAll(l => l.Source == LevelSource.Session && l.Name.StartsWith(s.Name));
                AddLevel(s.High, true, LevelSource.Session, s.Name + " H", s.StartTime);
                AddLevel(s.Low, false, LevelSource.Session, s.Name + " L", s.StartTime);
            }
        }

        private void AddLevel(double price, bool isHigh, LevelSource src, string name, DateTime time)
        {
            levels.Add(new Level { Price = price, IsHigh = isHigh, Source = src, Name = name, Time = time });
            // keep the HTF swing list bounded
            var htf = levels.Where(l => l.Source == LevelSource.HtfSwing && l.IsHigh == isHigh).ToList();
            if (htf.Count > 25) levels.Remove(htf[0]);
            if (levels.Count > 80) levels.RemoveAll(l => l.Swept && l.Source == LevelSource.HtfSwing);
        }

        private void MarkSweptLevels()
        {
            foreach (Level l in levels)
            {
                if (l.Swept || l.Time >= Time[0]) continue;
                if (l.IsHigh && High[0] > l.Price) l.Swept = true;
                if (!l.IsHigh && Low[0] < l.Price) l.Swept = true;
            }
        }

        private bool SourceEnabled(LevelSource s)
        {
            switch (s)
            {
                case LevelSource.HtfSwing: return UseHtfSwingLiquidity;
                case LevelSource.PrevDay: return UsePrevDayLiquidity;
                default: return UseSessionLiquidity;
            }
        }

        #endregion

        #region Setup state machine

        private bool DirectionAllowed(int dir)
        {
            switch (BiasMode)
            {
                case MMXMBiasMode.LongOnly: return dir > 0;
                case MMXMBiasMode.ShortOnly: return dir < 0;
                case MMXMBiasMode.Both: return true;
                default: return htfBias == dir;
            }
        }

        private bool CanTakeNewTrade()
        {
            if (tradesToday >= MaxTradesPerDay) return false;
            if (StopAfterFirstWin && wonToday) return false;
            return true;
        }

        private void ProcessSetup(Setup s, bool inWindow)
        {
            int d = s.Dir;
            Setup other = d > 0 ? shortSetup : longSetup;

            // ----- trade management -----
            if (s.State == SetupState.InTrade)
            {
                ManageTrade(s);
                return;
            }

            // a position from the other model is open: stay idle
            if (other.State == SetupState.InTrade) { if (s.State != SetupState.Idle) ResetSetup(s, "other model in trade"); return; }

            if (!DirectionAllowed(d))
            {
                if (s.State != SetupState.Idle) ResetSetup(s, "bias changed");
                return;
            }

            switch (s.State)
            {
                case SetupState.Idle:
                    TryStartSetup(s);
                    break;

                case SetupState.Swept:
                    UpdateSwept(s);
                    break;

                case SetupState.MssConfirmed:
                    UpdateLeg(s);
                    if (Beyond(d, s.Extreme, ExtremePrice(d, 0)))
                    {
                        // SMR extended after the MSS: the shift failed, wait for a new one from the new extreme
                        s.State = SetupState.Swept;
                        s.SweepBar = CurrentBar;
                        UpdateSwept(s);
                        break;
                    }
                    if (CurrentBar - s.MssBar > FvgWaitBars + 1) { ResetSetup(s, "no entry FVG"); break; }
                    if (inWindow && CanTakeNewTrade() && other.State != SetupState.Armed)
                        TryArm(s);
                    break;

                case SetupState.Armed:
                    UpdateArmed(s, inWindow);
                    break;
            }
        }

        // price a is beyond b in the direction of the SMR extreme (lower for MMBM, higher for MMSM)
        private static bool Beyond(int dir, double reference, double price)
        {
            return dir > 0 ? price < reference : price > reference;
        }

        private double ExtremePrice(int dir, int barsAgo) { return dir > 0 ? Low[barsAgo] : High[barsAgo]; }
        private double OppositePrice(int dir, int barsAgo) { return dir > 0 ? High[barsAgo] : Low[barsAgo]; }

        private void TryStartSetup(Setup s)
        {
            int d = s.Dir;
            // MMBM raids sell-side liquidity (lows), MMSM raids buy-side liquidity (highs)
            Level hit = null;
            foreach (Level l in levels)
            {
                if (l.Swept || l.IsHigh == (d > 0) || !SourceEnabled(l.Source) || l.Time >= Time[0]) continue;
                if (!Beyond(d, l.Price, ExtremePrice(d, 0))) continue;
                // prefer the most significant level: HTF > PrevDay > Session
                if (hit == null || (int)l.Source < (int)hit.Source) hit = l;
            }
            if (hit == null) return;

            s.State = SetupState.Swept;
            s.Id = ++setupCounter;
            s.SweptLevel = hit;
            s.SweepBar = CurrentBar;
            s.Extreme = ExtremePrice(d, 0);
            s.ExtremeBar = CurrentBar;
            s.ExtremeTime = Time[0];
            s.LegExtreme = OppositePrice(d, 0);
            s.ArrayHit = null;
            s.MssLevel = double.NaN;
            s.MssBar = -1;
            s.EntryFvg = null;
            s.BeMoved = false;
            s.Counted = false;

            InitSmt(s);
            FindArray(s);
            FindMssLevel(s);

            if (ShowDrawings)
            {
                Draw.Line(this, "liq" + s.Id, false, hit.Time, hit.Price, Time[0], hit.Price, Brushes.Goldenrod, DashStyleHelper.Dash, 1);
                Draw.Text(this, "liqT" + s.Id, hit.Name + " $$$", 0, hit.Price + d * 2 * TickSize, Brushes.Goldenrod);
            }
        }

        private void UpdateSwept(Setup s)
        {
            int d = s.Dir;
            if (CurrentBar - s.SweepBar > MaxBarsSweepToMss) { ResetSetup(s, "MSS timeout"); return; }

            if (Beyond(d, s.Extreme, ExtremePrice(d, 0)))
            {
                s.Extreme = ExtremePrice(d, 0);
                s.ExtremeBar = CurrentBar;
                s.ExtremeTime = Time[0];
                s.LegExtreme = OppositePrice(d, 0);
                FindArray(s);
                FindMssLevel(s);
            }
            else
                UpdateLeg(s);

            UpdateSmt(s);

            if (double.IsNaN(s.MssLevel)) return;

            bool mss = d > 0 ? Close[0] > s.MssLevel : Close[0] < s.MssLevel;
            if (!mss) return;

            // ----- validate the Smart Money Reversal -----
            if (RequireHtfArray && s.ArrayHit == null) { ResetSetup(s, "SMR not in HTF array"); return; }
            if (smtEnabled && !SmtConfirmed(s)) { ResetSetup(s, "no SMT divergence"); return; }
            if (MinDisplacementAtr > 0 && !HasDisplacement(s)) { ResetSetup(s, "no displacement"); return; }

            s.State = SetupState.MssConfirmed;
            s.MssBar = CurrentBar;

            if (ShowDrawings)
            {
                Brush b = d > 0 ? Brushes.LimeGreen : Brushes.OrangeRed;
                Draw.Line(this, "mss" + s.Id, false, s.MssSwingTime, s.MssLevel, Time[0], s.MssLevel, b, DashStyleHelper.Solid, 2);
                Draw.Text(this, "mssT" + s.Id, "MSS", 0, s.MssLevel + d * 2 * TickSize, b);
                Draw.Text(this, "smr" + s.Id, "SMR", CurrentBar - s.ExtremeBar, s.Extreme - d * 4 * TickSize, Brushes.DarkOrange);
                if (s.ArrayHit != null)
                    Draw.Rectangle(this, "arr" + s.Id, false, s.ArrayHit.Time, s.ArrayHit.Top, Time[0], s.ArrayHit.Bottom,
                        Brushes.Transparent, d > 0 ? Brushes.SteelBlue : Brushes.MediumOrchid, 20);
            }

            // the entry may already be available on the MSS bar
            if (InWindow(TradeStart, TradeEnd, NyHhmm(Time[0])) && CanTakeNewTrade())
                TryArm(s);
        }

        private void UpdateLeg(Setup s)
        {
            double opp = OppositePrice(s.Dir, 0);
            if (s.Dir > 0 ? opp > s.LegExtreme : opp < s.LegExtreme) s.LegExtreme = opp;
        }

        // SMR must trade into a still-valid HTF discount (MMBM) / premium (MMSM) array
        private void FindArray(Setup s)
        {
            double tol = ArrayToleranceTicks * TickSize;
            Zone best = null;
            foreach (Zone z in htfZones)
            {
                if (!z.Valid || z.Dir != s.Dir || z.Time >= s.ExtremeTime) continue;
                bool inside = s.Dir > 0
                    ? s.Extreme <= z.Top + tol && s.Extreme >= z.Bottom - tol
                    : s.Extreme >= z.Bottom - tol && s.Extreme <= z.Top + tol;
                if (inside && (best == null || z.HtfBar > best.HtfBar)) best = z;
            }
            s.ArrayHit = best;   // if the raid runs through the array, the array has failed
        }

        // MSS level = the short-term swing that preceded the final leg into the SMR extreme
        private void FindMssLevel(Setup s)
        {
            List<Swing> list = s.Dir > 0 ? ltfHighs : ltfLows;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Swing sw = list[i];
                if (sw.Bar >= s.ExtremeBar) continue;
                if (s.ExtremeBar - sw.Bar > MaxBarsSweepToMss * 2) break;
                s.MssLevel = sw.Price;
                s.MssSwingBar = sw.Bar;
                s.MssSwingTime = sw.Time;
                return;
            }
            s.MssLevel = double.NaN;
        }

        private bool HasDisplacement(Setup s)
        {
            double need = MinDisplacementAtr * atr[0];
            for (int ago = 0; ago <= CurrentBar - s.ExtremeBar; ago++)
            {
                double body = Close[ago] - Open[ago];
                if (s.Dir > 0 ? body >= need : -body >= need) return true;
            }
            return false;
        }

        #region SMT divergence

        private void InitSmt(Setup s)
        {
            s.SmtReady = false;
            if (!smtEnabled || CurrentBars[IdxSmt] < SmtLookbackBars + 1 || CurrentBar < SmtLookbackBars + 1) return;

            // reference extremes over the lookback, excluding the sweep bar
            double pr = s.Dir > 0 ? double.MaxValue : double.MinValue;
            for (int i = 1; i <= SmtLookbackBars; i++)
                pr = s.Dir > 0 ? Math.Min(pr, Low[i]) : Math.Max(pr, High[i]);
            s.PrimRef = pr;

            // positive correlation compares the same side; inverse (e.g. DXY) compares the opposite side
            bool smtUsesLows = (s.Dir > 0) != SmtInverse;
            double sr = smtUsesLows ? double.MaxValue : double.MinValue;
            for (int i = 1; i <= SmtLookbackBars; i++)
                sr = smtUsesLows ? Math.Min(sr, Lows[IdxSmt][i]) : Math.Max(sr, Highs[IdxSmt][i]);
            s.SmtRef = sr;
            s.SmtExtreme = smtUsesLows ? Lows[IdxSmt][0] : Highs[IdxSmt][0];
            s.SmtReady = true;
        }

        private void UpdateSmt(Setup s)
        {
            if (!smtEnabled) return;
            if (!s.SmtReady) { InitSmt(s); return; }
            bool smtUsesLows = (s.Dir > 0) != SmtInverse;
            s.SmtExtreme = smtUsesLows ? Math.Min(s.SmtExtreme, Lows[IdxSmt][0]) : Math.Max(s.SmtExtreme, Highs[IdxSmt][0]);
        }

        private bool SmtConfirmed(Setup s)
        {
            if (!s.SmtReady) return false;
            bool primaryTookIt = Beyond(s.Dir, s.PrimRef, s.Extreme);
            bool smtUsesLows = (s.Dir > 0) != SmtInverse;
            bool smtFailed = smtUsesLows ? s.SmtExtreme >= s.SmtRef : s.SmtExtreme <= s.SmtRef;
            return primaryTookIt && smtFailed;
        }

        #endregion

        #region Entry models

        private void TryArm(Setup s)
        {
            int d = s.Dir;
            List<Fvg> cands = ltfFvgs.Where(f => f.Dir == d && f.Valid && f.Bar > s.ExtremeBar
                                                 && (d > 0 ? f.Bottom > s.Extreme : f.Top < s.Extreme)).ToList();
            if (cands.Count == 0) return;   // no displacement FVG yet

            bool waitedEnough = CurrentBar - s.MssBar >= FvgWaitBars;
            Fvg fvg = null;
            double entry = double.NaN;

            switch (EntryModel)
            {
                case MMXMEntryModel.Model2022:
                {
                    // the FVG created by the displacement that broke structure
                    fvg = cands.Where(f => f.Bar >= s.MssBar - 1).OrderBy(f => f.Bar).FirstOrDefault();
                    if (fvg == null && waitedEnough) fvg = cands.OrderByDescending(f => f.Bar).First();
                    if (fvg == null) return;
                    entry = FvgLevel(fvg, d, FvgEntryLevel);
                    break;
                }
                case MMXMEntryModel.IOFED:
                {
                    // first FVG of the displacement leg, entry on first touch (near edge)
                    fvg = cands.OrderBy(f => f.Bar).First();
                    entry = FvgLevel(fvg, d, MMXMFvgEntryLevel.NearEdge);
                    break;
                }
                case MMXMEntryModel.BreakerFVG:
                {
                    double bTop, bBot;
                    if (!FindBreaker(s, out bTop, out bBot)) { ResetSetup(s, "no breaker candle"); return; }
                    foreach (Fvg f in cands.OrderByDescending(f => f.Bar))
                    {
                        double oTop = Math.Min(f.Top, bTop), oBot = Math.Max(f.Bottom, bBot);
                        if (oTop >= oBot) { fvg = f; entry = d > 0 ? oTop : oBot; break; }
                    }
                    if (fvg == null)
                    {
                        if (waitedEnough) ResetSetup(s, "breaker and FVG do not overlap");
                        return;
                    }
                    if (ShowDrawings)
                        Draw.Rectangle(this, "brk" + s.Id, false, s.MssSwingTime, bTop, Time[0], bBot, Brushes.Transparent, Brushes.Gray, 25);
                    break;
                }
                case MMXMEntryModel.OTE:
                {
                    fvg = cands.OrderBy(f => f.Bar).First();   // displacement evidence only
                    entry = OtePrice(s);
                    break;
                }
            }

            entry = Instrument.MasterInstrument.RoundToTickSize(entry);
            double stop = Instrument.MasterInstrument.RoundToTickSize(s.Extreme - d * StopBufferTicks * TickSize);
            double risk = d * (entry - stop);
            if (risk <= TickSize) { ResetSetup(s, "invalid risk"); return; }
            if (MaxStopTicks > 0 && risk / TickSize > MaxStopTicks) { ResetSetup(s, "stop too wide"); return; }

            string dolName;
            double tp2 = FindDol(s, entry, risk, out dolName);
            if (double.IsNaN(tp2)) { ResetSetup(s, "no DOL target"); return; }
            if (d * (tp2 - entry) / risk < MinRR - 1e-9) { ResetSetup(s, "R:R below minimum"); return; }

            s.EntryFvg = fvg;
            s.EntryPrice = entry;
            s.StopPrice = stop;
            s.Tp2Price = tp2;
            s.Tp2Name = dolName;
            s.Tp1Price = ComputeTp1(s);
            s.ArmedBar = CurrentBar;
            s.ArmedTime = Time[0];
            s.State = SetupState.Armed;

            SubmitEntries(s);

            if (ShowDrawings)
            {
                Draw.Rectangle(this, "fvg" + s.Id, false, fvg.Time, fvg.Top, Time[0], fvg.Bottom, Brushes.Transparent,
                    d > 0 ? Brushes.LightGreen : Brushes.LightPink, 35);
                DrawTradeLines(s);
            }
        }

        private static double FvgLevel(Fvg f, int dir, MMXMFvgEntryLevel lvl)
        {
            switch (lvl)
            {
                case MMXMFvgEntryLevel.NearEdge: return dir > 0 ? f.Top : f.Bottom;
                case MMXMFvgEntryLevel.FarEdge: return dir > 0 ? f.Bottom : f.Top;
                default: return (f.Top + f.Bottom) / 2.0;
            }
        }

        private double OtePrice(Setup s)
        {
            double range = s.LegExtreme - s.Extreme;   // positive for MMBM, negative for MMSM
            return s.LegExtreme - range * OteLevel;
        }

        // Bullish breaker = last up-close candle at the swing high that preceded the SMR low (mirror for bearish)
        private bool FindBreaker(Setup s, out double top, out double bottom)
        {
            top = bottom = 0;
            if (s.MssSwingBar < 0) return false;
            int startAgo = CurrentBar - s.MssSwingBar;
            for (int ago = startAgo; ago <= startAgo + 5 && ago <= CurrentBar; ago++)
            {
                bool match = s.Dir > 0 ? Close[ago] > Open[ago] : Close[ago] < Open[ago];
                if (!match) continue;
                top = High[ago];
                bottom = Low[ago];
                return true;
            }
            return false;
        }

        // Draw on liquidity: nearest unswept HTF swing / previous-day level beyond entry that gives at least MinRR
        private double FindDol(Setup s, double entry, double risk, out string name)
        {
            int d = s.Dir;
            name = "";
            Level best = null;
            foreach (Level l in levels)
            {
                if (l.Swept || l.IsHigh != (d > 0)) continue;
                if (l.Source == LevelSource.Session) continue;
                double reward = d * (l.Price - entry);
                if (reward < MinRR * risk) continue;
                if (best == null || d * (l.Price - best.Price) < 0) best = l;
            }
            if (best != null) { name = best.Name; return best.Price; }
            if (RequireDolTarget) return double.NaN;
            name = Tp2FallbackR.ToString("0.#") + "R";
            return Instrument.MasterInstrument.RoundToTickSize(entry + d * Tp2FallbackR * risk);
        }

        // TP1 = internal liquidity: the displacement high (MMBM) / low (MMSM), or a fixed R if set
        private double ComputeTp1(Setup s)
        {
            int d = s.Dir;
            double risk = d * (s.EntryPrice - s.StopPrice);
            double tp1 = Tp1RMultiple > 0 ? s.EntryPrice + d * Tp1RMultiple * risk : s.LegExtreme;
            if (d * (tp1 - s.EntryPrice) < risk * 0.5) tp1 = s.EntryPrice + d * risk;   // at least 1R
            if (d * (tp1 - s.Tp2Price) >= 0) tp1 = (s.EntryPrice + s.Tp2Price) / 2.0;
            return Instrument.MasterInstrument.RoundToTickSize(tp1);
        }

        // TP1 partial size; at least one contract always runs to the DOL
        private int QtyA()
        {
            if (Contracts <= 1 || Tp1Percent <= 0) return 0;
            return Math.Min(Contracts - 1, Math.Max(1, (int)Math.Floor(Contracts * Tp1Percent / 100.0)));
        }
        private int QtyB() { return Contracts - QtyA(); }

        private void SubmitEntries(Setup s)
        {
            int qa = QtyA(), qb = QtyB();
            if (qa > 0)
            {
                SetStopLoss(s.SigA, CalculationMode.Price, s.StopPrice, false);
                SetProfitTarget(s.SigA, CalculationMode.Price, s.Tp1Price);
            }
            SetStopLoss(s.SigB, CalculationMode.Price, s.StopPrice, false);
            SetProfitTarget(s.SigB, CalculationMode.Price, s.Tp2Price);

            if (s.Dir > 0)
            {
                if (qa > 0) EnterLongLimit(0, true, qa, s.EntryPrice, s.SigA);
                EnterLongLimit(0, true, qb, s.EntryPrice, s.SigB);
            }
            else
            {
                if (qa > 0) EnterShortLimit(0, true, qa, s.EntryPrice, s.SigA);
                EnterShortLimit(0, true, qb, s.EntryPrice, s.SigB);
            }
        }

        private void UpdateArmed(Setup s, bool inWindow)
        {
            int d = s.Dir;
            UpdateLeg(s);

            bool expired = CurrentBar - s.ArmedBar > EntryExpiryBars;
            bool invalid = Beyond(d, s.StopPrice, ExtremePrice(d, 0));
            bool ranAway = EntryModel != MMXMEntryModel.OTE && d * (OppositePrice(d, 0) - s.Tp2Price) >= 0;
            if (expired || invalid || ranAway || !inWindow || !CanTakeNewTrade())
            {
                ResetSetup(s, expired ? "entry expired" : invalid ? "SMR invalidated" : ranAway ? "price reached target without fill" : "outside window / daily limit");
                return;
            }

            // OTE follows the displacement leg until filled; TP1 follows the leg high/low for all models
            double newEntry = EntryModel == MMXMEntryModel.OTE ? Instrument.MasterInstrument.RoundToTickSize(OtePrice(s)) : s.EntryPrice;
            if (newEntry != s.EntryPrice)
            {
                s.EntryPrice = newEntry;
                double risk = d * (s.EntryPrice - s.StopPrice);
                string dn;
                double tp2 = FindDol(s, s.EntryPrice, risk, out dn);
                if (risk <= TickSize || double.IsNaN(tp2)) { ResetSetup(s, "invalid after OTE update"); return; }
                s.Tp2Price = tp2; s.Tp2Name = dn;
                SetProfitTarget(s.SigB, CalculationMode.Price, s.Tp2Price);
                if (entryOrderA != null && IsWorking(entryOrderA)) ChangeOrder(entryOrderA, entryOrderA.Quantity, s.EntryPrice, 0);
                if (entryOrderB != null && IsWorking(entryOrderB)) ChangeOrder(entryOrderB, entryOrderB.Quantity, s.EntryPrice, 0);
            }

            double tp1 = ComputeTp1(s);
            if (tp1 != s.Tp1Price && QtyA() > 0)
            {
                s.Tp1Price = tp1;
                SetProfitTarget(s.SigA, CalculationMode.Price, s.Tp1Price);
            }

            if (ShowDrawings) DrawTradeLines(s);
        }

        #endregion

        #region Trade management

        private void ManageTrade(Setup s)
        {
            int d = s.Dir;

            if (Position.MarketPosition == MarketPosition.Flat)
            {
                double pnl = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit - s.CumProfitAtEntry;
                if (pnl > 0) wonToday = true;
                CancelEntryOrders();
                if (ShowDrawings)
                    Draw.Text(this, "res" + s.Id, (pnl >= 0 ? "+" : "") + pnl.ToString("0.00"), 0,
                        OppositePrice(d, 0) + d * 4 * TickSize, pnl >= 0 ? Brushes.LimeGreen : Brushes.Red);
                ResetSetup(s, null);
                return;
            }

            // once TP1 (internal liquidity) trades, move the runner's stop to breakeven
            if (!s.BeMoved && d * (OppositePrice(d, 0) - s.Tp1Price) >= 0)
            {
                double be = Instrument.MasterInstrument.RoundToTickSize(Position.AveragePrice + d * BreakevenOffsetTicks * TickSize);
                SetStopLoss(s.SigB, CalculationMode.Price, be, false);
                s.BeMoved = true;
                s.StopPrice = be;
            }

            if (ShowDrawings) DrawTradeLines(s);
        }

        private void CancelEntryOrders()
        {
            if (entryOrderA != null && IsWorking(entryOrderA)) CancelOrder(entryOrderA);
            if (entryOrderB != null && IsWorking(entryOrderB)) CancelOrder(entryOrderB);
        }

        private static bool IsWorking(Order o)
        {
            return o.OrderState == OrderState.Working || o.OrderState == OrderState.Accepted
                || o.OrderState == OrderState.Submitted || o.OrderState == OrderState.ChangePending
                || o.OrderState == OrderState.ChangeSubmitted || o.OrderState == OrderState.PartFilled;
        }

        private void ResetSetup(Setup s, string reason)
        {
            if (s.State == SetupState.Armed) CancelEntryOrders();
            if (reason != null && TraceOrders) Print(string.Format("{0} {1} #{2} reset: {3}", Time[0], s.Model, s.Id, reason));
            s.State = SetupState.Idle;
            s.EntryFvg = null;
            s.ArrayHit = null;
            s.MssLevel = double.NaN;
            s.BeMoved = false;
            s.Counted = false;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (order.Name == "MMBM_A" || order.Name == "MMSM_A") entryOrderA = order;
            else if (order.Name == "MMBM_B" || order.Name == "MMSM_B") entryOrderB = order;

            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                if (order == entryOrderA && filled == 0) entryOrderA = null;
                if (order == entryOrderB && filled == 0) entryOrderB = null;
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null) return;
            string n = execution.Order.Name;
            Setup s = (n == "MMBM_A" || n == "MMBM_B") ? longSetup : (n == "MMSM_A" || n == "MMSM_B") ? shortSetup : null;
            if (s == null) return;

            if (s.State == SetupState.Armed)
            {
                s.State = SetupState.InTrade;
                if (!s.Counted)
                {
                    s.Counted = true;
                    tradesToday++;
                    s.CumProfitAtEntry = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
                }
                // the other model cannot trade while this one is open
                Setup other = s.Dir > 0 ? shortSetup : longSetup;
                if (other.State != SetupState.Idle && other.State != SetupState.InTrade) ResetSetup(other, "other model filled");
            }
        }

        #endregion

        #endregion

        #region Helpers / drawing

        private int NyHhmm(DateTime barTime)
        {
            DateTime ny = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(barTime, DateTimeKind.Unspecified),
                Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
            return ny.Hour * 100 + ny.Minute;
        }

        // window (start, end] in HHmm, supports wrapping past midnight
        private static bool InWindow(int start, int end, int hhmm)
        {
            if (start == end) return true;
            if (start < end) return hhmm > start && hhmm <= end;
            return hhmm > start || hhmm <= end;
        }

        private void DrawTradeLines(Setup s)
        {
            int ago = Math.Max(0, CurrentBar - s.ArmedBar);
            Draw.Line(this, "en" + s.Id, false, ago, s.EntryPrice, 0, s.EntryPrice, Brushes.DodgerBlue, DashStyleHelper.Solid, 2);
            Draw.Line(this, "sl" + s.Id, false, ago, s.StopPrice, 0, s.StopPrice, Brushes.Red, DashStyleHelper.Solid, 2);
            if (QtyA() > 0)
                Draw.Line(this, "tp1" + s.Id, false, ago, s.Tp1Price, 0, s.Tp1Price, Brushes.LimeGreen, DashStyleHelper.Dash, 1);
            Draw.Line(this, "tp2" + s.Id, false, ago, s.Tp2Price, 0, s.Tp2Price, Brushes.LimeGreen, DashStyleHelper.Solid, 2);
            Draw.Text(this, "tp2T" + s.Id, "DOL " + s.Tp2Name, 0, s.Tp2Price + s.Dir * 2 * TickSize, Brushes.LimeGreen);
        }

        private void DrawStatus()
        {
            if (!ShowDrawings || State != State.Realtime && CurrentBar < Count - 2) return;
            string bias = htfBias > 0 ? "BULLISH (MMBM)" : htfBias < 0 ? "BEARISH (MMSM)" : "undefined";
            string txt = string.Format("MMXM | HTF {0}m bias: {1} | mode: {2} | model: {3}\nLong: {4}  Short: {5} | trades today: {6}/{7}{8}",
                HtfMinutes, bias, BiasMode, EntryModel, longSetup.State, shortSetup.State, tradesToday, MaxTradesPerDay,
                wonToday && StopAfterFirstWin ? " (done - won)" : "");
            Draw.TextFixed(this, "mmxmStatus", txt, TextPosition.TopLeft);
        }

        #endregion

        #region Properties

        // ---------- 1. Bias / timeframes ----------
        [NinjaScriptProperty]
        [Display(Name = "Bias mode", Description = "Auto = HTF break of structure decides MMBM vs MMSM. LongOnly / ShortOnly / Both override it.", Order = 1, GroupName = "1. Bias & timeframes")]
        public MMXMBiasMode BiasMode { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1440)]
        [Display(Name = "HTF minutes", Description = "Higher timeframe for bias, swing liquidity and PD arrays (60 = 1H, 240 = 4H).", Order = 2, GroupName = "1. Bias & timeframes")]
        public int HtfMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "HTF swing strength", Description = "Bars each side to confirm an HTF swing high/low.", Order = 3, GroupName = "1. Bias & timeframes")]
        public int HtfSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "LTF swing strength", Description = "Bars each side to confirm the chart-timeframe swing used for the MSS.", Order = 4, GroupName = "1. Bias & timeframes")]
        public int LtfSwingStrength { get; set; }

        // ---------- 2. Smart Money Reversal ----------
        [NinjaScriptProperty]
        [Display(Name = "Raid: HTF swing high/low", Order = 1, GroupName = "2. Smart Money Reversal")]
        public bool UseHtfSwingLiquidity { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Raid: previous day high/low", Order = 2, GroupName = "2. Smart Money Reversal")]
        public bool UsePrevDayLiquidity { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Raid: Asia / London high/low", Order = 3, GroupName = "2. Smart Money Reversal")]
        public bool UseSessionLiquidity { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia start (HHmm NY)", Order = 4, GroupName = "2. Smart Money Reversal")]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Asia end (HHmm NY)", Order = 5, GroupName = "2. Smart Money Reversal")]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London start (HHmm NY)", Order = 6, GroupName = "2. Smart Money Reversal")]
        public int LondonStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "London end (HHmm NY)", Order = 7, GroupName = "2. Smart Money Reversal")]
        public int LondonEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require SMR inside HTF array", Description = "The raid must trade into a valid HTF FVG / order block (discount for MMBM, premium for MMSM).", Order = 8, GroupName = "2. Smart Money Reversal")]
        public bool RequireHtfArray { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "HTF arrays: FVG", Order = 9, GroupName = "2. Smart Money Reversal")]
        public bool UseHtfFvgArrays { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "HTF arrays: order blocks", Order = 10, GroupName = "2. Smart Money Reversal")]
        public bool UseHtfOrderBlocks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 200)]
        [Display(Name = "Array tolerance (ticks)", Order = 11, GroupName = "2. Smart Money Reversal")]
        public int ArrayToleranceTicks { get; set; }

        [NinjaScriptProperty]
        [Range(5, 2000)]
        [Display(Name = "HTF array max age (HTF bars)", Order = 12, GroupName = "2. Smart Money Reversal")]
        public int HtfArrayMaxAgeBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require SMT divergence", Description = "Adds a second instrument; the primary must take the extreme while it fails to.", Order = 13, GroupName = "2. Smart Money Reversal")]
        public bool RequireSmt { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "SMT instrument", Description = "Exact NinjaTrader name, e.g. 'ES 03-27' when trading NQ.", Order = 14, GroupName = "2. Smart Money Reversal")]
        public string SmtInstrument { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "SMT inverse correlation", Description = "Tick for inversely correlated pairs, e.g. DXY vs EURUSD.", Order = 15, GroupName = "2. Smart Money Reversal")]
        public bool SmtInverse { get; set; }

        [NinjaScriptProperty]
        [Range(3, 500)]
        [Display(Name = "SMT lookback (bars)", Order = 16, GroupName = "2. Smart Money Reversal")]
        public int SmtLookbackBars { get; set; }

        // ---------- 3. MSS & entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry model", Order = 1, GroupName = "3. MSS & entry")]
        public MMXMEntryModel EntryModel { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "2022 model FVG level", Description = "Where in the FVG the 2022 model enters.", Order = 2, GroupName = "3. MSS & entry")]
        public MMXMFvgEntryLevel FvgEntryLevel { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 0.95)]
        [Display(Name = "OTE level", Description = "Fib retracement of the displacement leg (0.62 - 0.79, default 0.705).", Order = 3, GroupName = "3. MSS & entry")]
        public double OteLevel { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 4, GroupName = "3. MSS & entry")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 10.0)]
        [Display(Name = "Min displacement (x ATR, 0 = off)", Description = "Require a candle body of at least this many ATR(14) in the reversal leg.", Order = 5, GroupName = "3. MSS & entry")]
        public double MinDisplacementAtr { get; set; }

        [NinjaScriptProperty]
        [Range(2, 500)]
        [Display(Name = "Max bars raid -> MSS", Order = 6, GroupName = "3. MSS & entry")]
        public int MaxBarsSweepToMss { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "FVG wait bars after MSS", Order = 7, GroupName = "3. MSS & entry")]
        public int FvgWaitBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Entry order expiry (bars)", Order = 8, GroupName = "3. MSS & entry")]
        public int EntryExpiryBars { get; set; }

        // ---------- 4. Risk ----------
        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts", Order = 1, GroupName = "4. Risk & targets")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "TP1 partial %", Description = "Share of contracts closed at TP1 (internal liquidity). With 1 contract everything runs to the DOL.", Order = 2, GroupName = "4. Risk & targets")]
        public int Tp1Percent { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer beyond SMR (ticks)", Order = 3, GroupName = "4. Risk & targets")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max stop (ticks, 0 = off)", Order = 4, GroupName = "4. Risk & targets")]
        public int MaxStopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 50.0)]
        [Display(Name = "Min R:R to DOL", Order = 5, GroupName = "4. Risk & targets")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 50.0)]
        [Display(Name = "TP1 R multiple (0 = internal liquidity)", Order = 6, GroupName = "4. Risk & targets")]
        public double Tp1RMultiple { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 50.0)]
        [Display(Name = "TP2 fallback R (no DOL found)", Order = 7, GroupName = "4. Risk & targets")]
        public double Tp2FallbackR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require liquidity DOL target", Description = "Skip the trade if no unswept HTF / previous-day level gives the minimum R:R.", Order = 8, GroupName = "4. Risk & targets")]
        public bool RequireDolTarget { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Breakeven offset (ticks)", Order = 9, GroupName = "4. Risk & targets")]
        public int BreakevenOffsetTicks { get; set; }

        // ---------- 5. Time & limits ----------
        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trade start (HHmm NY)", Order = 1, GroupName = "5. Time & daily limits")]
        public int TradeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trade end (HHmm NY)", Order = 2, GroupName = "5. Time & daily limits")]
        public int TradeEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flatten at window end", Order = 3, GroupName = "5. Time & daily limits")]
        public bool CloseAtWindowEnd { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max trades per day", Order = 4, GroupName = "5. Time & daily limits")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop after first win", Order = 5, GroupName = "5. Time & daily limits")]
        public bool StopAfterFirstWin { get; set; }

        // ---------- 6. Visuals ----------
        [Display(Name = "Show drawings", Order = 1, GroupName = "6. Visuals")]
        public bool ShowDrawings { get; set; }

        #endregion
    }
}
