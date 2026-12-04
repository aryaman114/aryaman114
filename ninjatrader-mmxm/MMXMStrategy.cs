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
    public enum MMXMEntryModel { FVG, Model2022, IOFED, BreakerFVG, OTE, Auto }
    public enum MMXMFvgEntryLevel { NearEdge, ConsequentEncroachment, FarEdge }
    public enum MMXMMssBreak { BodyClose, WickBreak }
    public enum MMXMMssReference { NearestSwing, StrongestSwing }
    public enum MMXMDolSource { OriginalConsolidation, NearestLiquidity }
    public enum MMXMArrayDisplay { ChartTimeframe, HtfInput }
    public enum MMXMArraysPerSwing { FirstSecondAndLast, FirstAndLast, FirstOnly, LastOnly, All }
    public enum MMXMBoxExtension { UntilMitigated, FixedBars, ToCurrentBar, None }
    public enum MMXMSizing { RiskBased, FixedContracts }
    public enum MMXMPdFilter { Off, EntryLeg, HtfRange, Both }

    public class MMXMStrategy : Strategy
    {
        #region Internal types

        private enum LevelSource { HtfSwing, PrevDay, Session }
        private enum SetupState { Idle, Swept, MssConfirmed, Armed, InTrade }

        private class Level
        {
            public int Id;
            public double Price;
            public bool IsHigh;          // true = buy-side liquidity, false = sell-side liquidity
            public LevelSource Source;
            public string Name;
            public DateTime Time;
            public bool Swept;
            public DateTime SweptTime;
            public bool Labeled, Finalized;
        }

        private class Zone              // FVG or order block (PD array), on the HTF or the chart timeframe
        {
            public int Id;
            public int Dir;              // +1 bullish (discount array), -1 bearish (premium array)
            public double Top, Bottom;
            public DateTime Time, EndTime;
            public int HtfBar;           // bar index in its own series (HTF or chart)
            public int EndBar = -1;      // bar index where it was mitigated
            public string Kind;          // "FVG" or "OB"
            public bool Valid = true;
            public DateTime DrawnEnd;    // last right edge drawn (avoids redrawing static boxes)
            public string Rank;          // "1st", "2nd", "last" ... within its swing (label text)
        }

        private class Pivot             // alternating swing high / swing low
        {
            public int Bar;
            public bool IsHigh;
            public double Price;
        }

        // FVG / OB boxes of one timeframe + its swings, for the "first and last per swing" display
        private class ArraySet
        {
            public int Bip;
            public string TfName;
            public List<Zone> Zones;
            public readonly List<Pivot> Pivots = new List<Pivot>();
            public HashSet<int> Shown = new HashSet<int>();
        }

        private class Fvg               // LTF fair value gap
        {
            public int Id;
            public int Dir;
            public double Top, Bottom;
            public int Bar;              // middle candle bar index
            public int CreatedBar;       // bar on which the gap was confirmed
            public DateTime Time, EndTime;
            public bool Valid = true;
            public bool Finalized;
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
            public DateTime LegExtremeTime;
            public Zone ArrayHit;

            public double PrimRef, SmtRef, SmtExtreme;
            public bool SmtReady;

            public Fvg EntryFvg;
            public int Qty, QtyA, QtyB;  // contracts for this trade: total, TP1 part, runner
            public int PdNoteBar = -1;
            public Fvg ArmFvg;           // entry FVG when the order was placed (the "1st FVG")
            public Fvg FirstFvg;         // set once the order moved to the 2nd FVG (for drawing)
            public bool SecondFvgUsed;
            public double LegAtArm;      // leg high (MMBM) / low (MMSM) when the order was placed
            public int ExpiryFrom;       // bar the entry expiry counts from
            public DateTime SwitchTime;
            public MMXMEntryModel UsedModel;
            public Consol OrigConsol;
            public bool HasBreaker;
            public double BreakerTop, BreakerBottom;
            public DateTime BreakerTime;
            public string EntryDesc;
            public double EntryPrice, StopPrice, Tp1Price, Tp2Price;
            public string Tp2Name;
            public int ArmedBar;
            public DateTime ArmedTime;
            public bool BeMoved;
            public bool Counted;
            public bool FillDrawPending;
            public double FillPrice;
            public double CumProfitAtEntry;

            public string SigA { get { return Dir > 0 ? "MMBM_A" : "MMSM_A"; } }
            public string SigB { get { return Dir > 0 ? "MMBM_B" : "MMSM_B"; } }
            public string Model { get { return Dir > 0 ? "MMBM" : "MMSM"; } }
        }

        private class Consol            // price consolidation (range) on the chart timeframe
        {
            public int Id, StartBar, EndBar, BreakDir;   // BreakDir: +1 broke up, -1 broke down, 0 timed out
            public DateTime StartTime, EndTime;
            public double Hi, Lo;
            public string Role;
        }

        private class Curve             // the curve of the current MMXM after its MSS
        {
            public int Dir, ExtremeBar, MssBar, Count;
            public Consol Orig;
            public bool Active;
        }

        private class EntryCand         // one entry model's limit price for a setup
        {
            public MMXMEntryModel Model;
            public double Entry;
            public Fvg Fvg;
            public bool HasBreaker;
            public double BreakerTop, BreakerBottom;
            public DateTime BreakerTime;
        }

        private class SessionTracker
        {
            public string Name;
            public int Start, End;       // HHmm, NY time, window = (Start, End]
            public bool Active;
            public double High, Low;
            public DateTime StartTime;
            public int Count;
        }

        #endregion

        #region Fields

        private const int IdxHtf = 1;
        private int IdxEntry, IdxSmt;   // entry series (0 = the chart itself) and SMT series, set in State.Configure
        private bool smtEnabled;

        private readonly List<Level> levels = new List<Level>();
        private readonly List<Zone> htfZones = new List<Zone>();
        private readonly List<Fvg> ltfFvgs = new List<Fvg>();
        private readonly List<Swing> ltfHighs = new List<Swing>();
        private readonly List<Swing> ltfLows = new List<Swing>();
        private int objId;
        private bool inPrimaryBar;      // true while the entry-timeframe series is being processed (trade logic + its drawings)

        private Swing htfLastHigh, htfLastLow;
        private bool htfLastHighBroken, htfLastLowBroken;
        private int htfBias;             // +1 bullish, -1 bearish, 0 undefined

        private Setup longSetup, shortSetup;
        private int setupCounter;

        private Order entryOrderA, entryOrderB;

        private int tradesToday;
        private bool wonToday;

        private SessionTracker asia, london;
        private ArraySet chartSet, htfSet;
        private readonly List<Zone> chartZones = new List<Zone>();
        private readonly List<Consol> consols = new List<Consol>();
        private Consol activeConsol;
        private int lastConsolEnd = -1;
        private Curve curve;
        private double dayHigh, dayLow;
        private bool dayStarted;
        private TimeZoneInfo nyTz;
        private ATR atr;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "ICT Market Maker Buy/Sell Model (MMXM): HTF bias, SMR liquidity raid into an HTF PD array, MSS with displacement, then an FVG / ICT 2022 / IOFED / Breaker+FVG / OTE entry. Partial at internal liquidity, runner to the draw on liquidity.";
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
                HtfMinutes = 240;   // 4h
                EntryMinutes = 30;
                HtfSwingStrength = 2;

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

                // 3. MSS
                MssBreakType = MMXMMssBreak.BodyClose;
                MssReference = MMXMMssReference.NearestSwing;
                MssSwingStrength = 2;
                MssLookbackBars = 40;
                MssMinBreakTicks = 0;
                MaxBarsSweepToMss = 30;
                MinDisplacementAtr = 0.0;
                RequireDisplacementFvg = true;

                // 4. Entry
                EntryModel = MMXMEntryModel.Auto;
                AutoUseFvg = true;
                AutoUse2022 = true;
                AutoUseIofed = true;
                AutoUseBreaker = true;
                AutoUseOte = true;
                FvgEntryLevel = MMXMFvgEntryLevel.ConsequentEncroachment;
                OteLevel = 0.705;
                OteZoneStart = 0.62;
                OteZoneEnd = 0.79;
                MinFvgTicks = 2;
                FvgWaitBars = 4;
                EntryExpiryBars = 12;
                UseSecondFvg = true;
                PdFilter = MMXMPdFilter.EntryLeg;
                PdLevelPct = 50;

                // 5. Risk
                Sizing = MMXMSizing.RiskBased;
                MaxRiskDollars = 250;
                MaxContracts = 10;
                Contracts = 2;
                Tp1Percent = 50;
                StopBufferTicks = 2;
                MaxStopTicks = 0;
                MinRR = 2.0;
                Tp1RMultiple = 0.0;
                Tp2FallbackR = 3.0;
                RequireDolTarget = false;
                DolSource = MMXMDolSource.OriginalConsolidation;
                BreakevenOffsetTicks = 1;

                // 6. Time / daily limits (New York time)
                TradeStart = 700;
                TradeEnd = 1200;
                CloseAtWindowEnd = false;
                MaxTradesPerDay = 2;
                StopAfterFirstWin = true;

                // 7. Visuals - general
                ShowDrawings = true;
                AllowEditDrawings = true;
                ShowStatusBox = true;
                ShowPriceInLabels = true;
                LabelFont = new SimpleFont("Arial", 11);
                LabelBrush = Brushes.Gainsboro;

                // 8. Visuals - boxes
                ShowHtfArrays = true;
                ArrayDisplay = MMXMArrayDisplay.ChartTimeframe;
                ArraysPerSwing = MMXMArraysPerSwing.FirstSecondAndLast;
                ArraySwingStrength = 3;
                ArrayMaxSwings = 6;
                ShowArrayFvgs = true;
                ShowArrayObs = true;
                ArrayExtension = MMXMBoxExtension.UntilMitigated;
                ArrayExtendBars = 20;
                ObBullBrush = Brushes.Teal;
                ObBearBrush = Brushes.DarkOrange;
                HtfBullBrush = Brushes.DodgerBlue;
                HtfBearBrush = Brushes.MediumOrchid;
                HtfArrayOpacity = 15;
                ShowLtfFvgs = false;
                LtfBullFvgBrush = Brushes.LimeGreen;
                LtfBearFvgBrush = Brushes.Crimson;
                LtfFvgOpacity = 20;
                KeepMitigatedBoxes = false;
                ShowSessionBoxes = false;
                AsiaBrush = Brushes.SlateGray;
                LondonBrush = Brushes.Goldenrod;
                SessionOpacity = 8;
                EntryZoneOpacity = 35;
                OteZoneBrush = Brushes.Orange;
                BreakerBrush = Brushes.Gray;

                // 9. Visuals - MSS, liquidity & trade
                ShowMssLine = true;
                MssBullBrush = Brushes.LimeGreen;
                MssBearBrush = Brushes.OrangeRed;
                MssLineWidth = 2;
                MssDashStyle = DashStyleHelper.Solid;
                MssLabelText = "MSS";
                ShowLiquidityLines = true;
                LiquidityBrush = Brushes.Goldenrod;
                EntryBrush = Brushes.DodgerBlue;
                StopBrush = Brushes.Red;
                TargetBrush = Brushes.LimeGreen;
                TradeLineWidth = 2;
                ShowEntryArrows = true;

                // 10. MMXM phases (consolidation boxes)
                ConsolMinBars = 8;
                ConsolMaxRangeAtr = 2.0;
                ConsolMaxBars = 60;
                OrigConsolLookbackBars = 200;
                CurveMaxBars = 300;
                ShowPhaseBoxes = true;
                ShowDistributionBoxes = true;
                ShowAllConsolidations = false;
                ShowDolLine = true;
                OriginalConsolBrush = Brushes.YellowGreen;
                AccumulationBrush = Brushes.DeepSkyBlue;
                DistributionBrush = Brushes.HotPink;
                ConsolBrush = Brushes.Gray;
                PhaseBoxOpacity = 25;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, HtfMinutes);   // index 1 : HTF
                int next = 2;
                IdxEntry = 0;
                if (EntryMinutes > 0)
                {
                    AddDataSeries(BarsPeriodType.Minute, EntryMinutes);   // index 2 : entry timeframe (sweep, MSS, entry, orders)
                    IdxEntry = next++;
                }
                smtEnabled = RequireSmt && !string.IsNullOrWhiteSpace(SmtInstrument);
                IdxSmt = -1;
                if (smtEnabled)
                {
                    if (EntryMinutes > 0)
                        AddDataSeries(SmtInstrument.Trim(), BarsPeriodType.Minute, EntryMinutes);   // SMT instrument on the entry timeframe
                    else
                        AddDataSeries(SmtInstrument.Trim());                                        // SMT instrument on the chart timeframe
                    IdxSmt = next++;
                }
            }
            else if (State == State.DataLoaded)
            {
                atr = ATR(BarsArray[IdxEntry], 14);
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch { nyTz = TimeZoneInfo.Local; }

                if (LabelFont == null) LabelFont = new SimpleFont("Arial", 11);
                asia = new SessionTracker { Name = "Asia", Start = AsiaStart, End = AsiaEnd };
                london = new SessionTracker { Name = "London", Start = LondonStart, End = LondonEnd };
                longSetup = new Setup { Dir = 1 };
                shortSetup = new Setup { Dir = -1 };
                chartSet = new ArraySet { Bip = 0, Zones = chartZones, TfName = BarsPeriodName(BarsPeriod) };
                htfSet = new ArraySet { Bip = IdxHtf, Zones = htfZones, TfName = MinutesName(HtfMinutes) };
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == IdxHtf) { ProcessHtf(); return; }

            // chart series: only the chart-timeframe FVG / OB boxes
            if (BarsInProgress == 0 && ShowDrawings && ShowHtfArrays)
            {
                if (ArrayDisplay == MMXMArrayDisplay.ChartTimeframe)
                {
                    UpdateChartArrays();
                    DrawArraySet(chartSet);
                }
                else if (IdxEntry != 0) DrawArraySet(htfSet);
            }

            if (BarsInProgress != IdxEntry) return;   // SMT series is only read, never processed

            // entry timeframe series: everything that finds and manages trades
            inPrimaryBar = true;
            try { OnPrimaryBar(); }
            finally { inPrimaryBar = false; }
        }

        private void OnPrimaryBar()
        {
            if (CurrentBar < Math.Max(5, MssSwingStrength * 2 + 2)) return;

            if (BarsArray[IdxEntry].IsFirstBarOfSession)
            {
                tradesToday = 0;
                wonToday = false;
                // the session that just ended becomes the "previous day" liquidity
                if (dayStarted)
                {
                    levels.RemoveAll(l => l.Source == LevelSource.PrevDay && !l.Swept);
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
            UpdateConsolidations();

            bool htfReady = CurrentBars[IdxHtf] > HtfSwingStrength * 2 + 2;
            if (htfReady)
            {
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
            }

            MarkSweptLevels();
            UpdateCurve();

            if (ShowDrawings)
            {
                if (ShowHtfArrays && IdxEntry == 0 && ArrayDisplay == MMXMArrayDisplay.HtfInput)
                    DrawArraySet(htfSet);
                DrawLtfFvgs();
                DrawLiquidity();
                DrawStatus();
            }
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
                AddPivot(htfSet, cb - n, true, ph);
                AddLevel(ph, true, LevelSource.HtfSwing, "HTF BSL", Times[IdxHtf][n]);
            }
            if (isLow)
            {
                htfLastLow = new Swing { Bar = cb - n, Price = pl, Time = Times[IdxHtf][n] };
                htfLastLowBroken = false;
                AddPivot(htfSet, cb - n, false, pl);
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
                    htfZones.Add(new Zone { Id = ++objId, Dir = 1, Top = Lows[IdxHtf][0], Bottom = Highs[IdxHtf][2], Time = Times[IdxHtf][1], HtfBar = cb - 1, Kind = "FVG" });
                if (UseHtfOrderBlocks) AddHtfOrderBlock(1, cb);
            }
            if (Lows[IdxHtf][2] - Highs[IdxHtf][0] >= minGap)
            {
                if (UseHtfFvgArrays)
                    htfZones.Add(new Zone { Id = ++objId, Dir = -1, Top = Lows[IdxHtf][2], Bottom = Highs[IdxHtf][0], Time = Times[IdxHtf][1], HtfBar = cb - 1, Kind = "FVG" });
                if (UseHtfOrderBlocks) AddHtfOrderBlock(-1, cb);
            }

            // --- invalidate arrays that were closed through or are too old ---
            foreach (Zone z in htfZones)
            {
                if (!z.Valid) continue;
                bool mitigated = (z.Dir > 0 && c < z.Bottom) || (z.Dir < 0 && c > z.Top);
                if (mitigated || cb - z.HtfBar > HtfArrayMaxAgeBars)
                {
                    z.Valid = false;
                    z.EndTime = Times[IdxHtf][0];
                    z.EndBar = cb;
                }
            }
            foreach (Zone z in htfZones.Where(z => !z.Valid && cb - z.HtfBar > HtfArrayMaxAgeBars * 2).ToList())
            {
                if (htfSet != null) htfSet.Shown.Remove(z.Id);   // drawing stays as history
                htfZones.Remove(z);
            }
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
                htfZones.Add(new Zone { Id = ++objId, Dir = dir, Top = Highs[IdxHtf][i], Bottom = Lows[IdxHtf][i], Time = Times[IdxHtf][i], HtfBar = bar, Kind = "OB" });
                return;
            }
        }

        #endregion

        #region LTF structure

        private void UpdateLtfSwings()
        {
            int n = MssSwingStrength;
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
                ltfFvgs.Add(new Fvg { Id = ++objId, Dir = 1, Top = Low[0], Bottom = High[2], Bar = CurrentBar - 1, CreatedBar = CurrentBar, Time = Time[1] });
            if (Low[2] - High[0] >= minGap)
                ltfFvgs.Add(new Fvg { Id = ++objId, Dir = -1, Top = Low[2], Bottom = High[0], Bar = CurrentBar - 1, CreatedBar = CurrentBar, Time = Time[1] });

            foreach (Fvg f in ltfFvgs)
            {
                if (!f.Valid || f.CreatedBar == CurrentBar) continue;
                if ((f.Dir > 0 && Close[0] < f.Bottom) || (f.Dir < 0 && Close[0] > f.Top))
                {
                    f.Valid = false;
                    f.EndTime = Time[0];
                }
            }
            if (ltfFvgs.Count > 400) ltfFvgs.RemoveRange(0, 150);
        }

        private void UpdateSessionLevels(int hhmm)
        {
            if (!UseSessionLiquidity && !ShowSessionBoxes) return;
            TrackSession(asia, hhmm, AsiaBrush);
            TrackSession(london, hhmm, LondonBrush);
        }

        private void TrackSession(SessionTracker s, int hhmm, Brush brush)
        {
            bool inside = InWindow(s.Start, s.End, hhmm);
            if (inside)
            {
                if (!s.Active) { s.Active = true; s.Count++; s.High = High[0]; s.Low = Low[0]; s.StartTime = Time[0]; }
                else { s.High = Math.Max(s.High, High[0]); s.Low = Math.Min(s.Low, Low[0]); }

                if (ShowDrawings && ShowSessionBoxes)
                {
                    string tag = "ses" + s.Name + s.Count;
                    DrawBox(tag, s.StartTime, s.High, Time[0], s.Low, brush, SessionOpacity);
                    DrawLabel(tag + "T", s.Name, s.StartTime, s.High, brush, 10);
                }
            }
            else if (s.Active)
            {
                s.Active = false;
                if (UseSessionLiquidity)
                {
                    levels.RemoveAll(l => l.Source == LevelSource.Session && l.Name.StartsWith(s.Name) && !l.Swept);
                    AddLevel(s.High, true, LevelSource.Session, s.Name + " H", s.StartTime);
                    AddLevel(s.Low, false, LevelSource.Session, s.Name + " L", s.StartTime);
                }
            }
        }

        private void AddLevel(double price, bool isHigh, LevelSource src, string name, DateTime time)
        {
            levels.Add(new Level { Id = ++objId, Price = price, IsHigh = isHigh, Source = src, Name = name, Time = time });
            // keep the HTF swing list bounded
            var htf = levels.Where(l => l.Source == LevelSource.HtfSwing && l.IsHigh == isHigh).ToList();
            if (htf.Count > 25) levels.Remove(htf[0]);
            bool linesOn = ShowDrawings && ShowLiquidityLines;
            if (levels.Count > 80) levels.RemoveAll(l => l.Swept && (l.Finalized || !linesOn));
        }

        private void MarkSweptLevels()
        {
            foreach (Level l in levels)
            {
                if (l.Swept || l.Time >= Time[0]) continue;
                if ((l.IsHigh && High[0] > l.Price) || (!l.IsHigh && Low[0] < l.Price))
                {
                    l.Swept = true;
                    l.SweptTime = Time[0];
                }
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
                    if (Beyond(d, s.Extreme, ExtremePrice(d, 0)))
                    {
                        // SMR extended after the MSS: the shift failed, wait for a new one from the new extreme
                        s.State = SetupState.Swept;
                        s.SweepBar = CurrentBar;
                        UpdateSwept(s);
                        break;
                    }
                    UpdateLeg(s);
                    if (CurrentBar - s.MssBar > FvgWaitBars + 1) { ResetSetup(s, s.PdNoteBar >= s.MssBar ? "entry never came into discount / premium" : "no entry FVG"); break; }
                    if (inWindow && CanTakeNewTrade() && other.State != SetupState.Armed)
                        TryArm(s);
                    break;

                case SetupState.Armed:
                    UpdateArmed(s, inWindow);
                    break;
            }
        }

        // price is beyond reference in the direction of the SMR extreme (lower for MMBM, higher for MMSM)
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
            s.LegExtremeTime = Time[0];
            s.ArrayHit = null;
            s.MssLevel = double.NaN;
            s.MssBar = -1;
            s.EntryFvg = null;
            s.HasBreaker = false;
            s.BeMoved = false;
            s.Counted = false;
            s.FillDrawPending = false;

            InitSmt(s);
            FindArray(s);
            FindMssLevel(s);

            if (ShowDrawings)
                DrawLabel("sw" + s.Id, hit.Name + " $$$", 0, hit.Price, LiquidityBrush, -d * 14);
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
                s.LegExtremeTime = Time[0];
                FindArray(s);
                FindMssLevel(s);
            }
            else
                UpdateLeg(s);

            UpdateSmt(s);

            if (double.IsNaN(s.MssLevel)) return;

            // ----- MSS: break of the reference swing (body close or wick, plus optional extra ticks) -----
            double need = s.MssLevel + d * MssMinBreakTicks * TickSize;
            double probe = MssBreakType == MMXMMssBreak.BodyClose ? Close[0] : OppositePrice(d, 0);
            bool mss = d > 0 ? probe > need : probe < need;
            if (!mss) return;

            // ----- validate the Smart Money Reversal -----
            if (RequireHtfArray && s.ArrayHit == null) { ResetSetup(s, "SMR not in HTF array"); return; }
            if (smtEnabled && !SmtConfirmed(s)) { ResetSetup(s, "no SMT divergence"); return; }
            if (MinDisplacementAtr > 0 && !HasDisplacement(s)) { ResetSetup(s, "no displacement"); return; }

            s.State = SetupState.MssConfirmed;
            s.MssBar = CurrentBar;

            if (ShowDrawings) DrawMss(s);
            MarkCurveAtMss(s);

            // the entry may already be available on the MSS bar
            if (InWindow(TradeStart, TradeEnd, NyHhmm(Time[0])) && CanTakeNewTrade())
                TryArm(s);
        }

        private void UpdateLeg(Setup s)
        {
            double opp = OppositePrice(s.Dir, 0);
            if (s.Dir > 0 ? opp > s.LegExtreme : opp < s.LegExtreme)
            {
                s.LegExtreme = opp;
                s.LegExtremeTime = Time[0];
            }
        }

        // SMR must trade into a still-valid HTF discount (MMBM) / premium (MMSM) array
        private void FindArray(Setup s)
        {
            double tol = ArrayToleranceTicks * TickSize;
            Zone best = null;
            foreach (Zone z in htfZones)
            {
                if (!z.Valid || z.Dir != s.Dir || z.Time >= s.ExtremeTime) continue;
                bool inside = s.Extreme <= z.Top + tol && s.Extreme >= z.Bottom - tol;
                if (inside && (best == null || z.HtfBar > best.HtfBar)) best = z;
            }
            s.ArrayHit = best;   // if the raid runs through the array, the array has failed
        }

        // MSS level = a short-term swing that came before the final leg into the SMR extreme.
        //   NearestSwing   : the most recent swing before the raid (classic ICT MSS)
        //   StrongestSwing : the highest high (MMBM) / lowest low (MMSM) inside the MSS lookback
        private void FindMssLevel(Setup s)
        {
            List<Swing> list = s.Dir > 0 ? ltfHighs : ltfLows;
            Swing pick = null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Swing sw = list[i];
                if (sw.Bar >= s.ExtremeBar) continue;
                if (s.ExtremeBar - sw.Bar > MssLookbackBars) break;
                if (MssReference == MMXMMssReference.NearestSwing) { pick = sw; break; }
                if (pick == null || (s.Dir > 0 ? sw.Price > pick.Price : sw.Price < pick.Price)) pick = sw;
            }
            if (pick == null) { s.MssLevel = double.NaN; return; }
            s.MssLevel = pick.Price;
            s.MssSwingBar = pick.Bar;
            s.MssSwingTime = pick.Time;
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

        #region MMXM phases: original consolidation, accumulation, distribution

        // A consolidation = at least ConsolMinBars bars whose total range is within ConsolMaxRangeAtr x ATR(14).
        // It lasts until a candle CLOSES outside it (that close gives the break direction).
        private void UpdateConsolidations()
        {
            if (CurrentBar < Math.Max(ConsolMinBars, 14) + 1) return;

            if (activeConsol != null)
            {
                Consol c = activeConsol;
                int brk = Close[0] > c.Hi ? 1 : Close[0] < c.Lo ? -1 : 0;
                if (brk != 0 || CurrentBar - c.StartBar + 1 > ConsolMaxBars)
                {
                    c.EndBar = CurrentBar - 1;
                    c.EndTime = Time[1];
                    c.BreakDir = brk;
                    activeConsol = null;
                    lastConsolEnd = c.EndBar;
                    consols.Add(c);
                    if (consols.Count > 300) consols.RemoveRange(0, 100);
                    OnConsolidationDone(c);
                }
                else if (ShowDrawings && ShowAllConsolidations)
                    DrawBox("cs" + c.Id, c.StartTime, c.Hi, Time[0], c.Lo, ConsolBrush, PhaseBoxOpacity);
                return;
            }

            int n = ConsolMinBars;
            if (CurrentBar - n + 1 <= lastConsolEnd) return;   // no overlap with the previous range
            double hh = double.MinValue, ll = double.MaxValue;
            for (int i = 0; i < n; i++) { hh = Math.Max(hh, High[i]); ll = Math.Min(ll, Low[i]); }
            if (hh - ll <= ConsolMaxRangeAtr * atr[0])
                activeConsol = new Consol { Id = ++objId, StartBar = CurrentBar - n + 1, StartTime = Time[n - 1], Hi = hh, Lo = ll };
        }

        private void OnConsolidationDone(Consol c)
        {
            if (ShowDrawings && ShowAllConsolidations)
                DrawBox("cs" + c.Id, c.StartTime, c.Hi, c.EndTime, c.Lo, ConsolBrush, PhaseBoxOpacity);

            // after the MSS: ranges that break WITH the new curve are accumulation / re-accumulation (MMBM)
            // or distribution / re-distribution (MMSM)
            if (curve == null || !curve.Active) return;
            if (c.StartBar < curve.ExtremeBar || c.BreakDir != curve.Dir) return;
            curve.Count++;
            MarkPhase(c, PhaseName(curve.Dir, true, curve.Count));
        }

        // Called when an MSS confirms: label the curve that led INTO the SMR and start tracking the new curve.
        private void MarkCurveAtMss(Setup s)
        {
            int d = s.Dir;
            double tol = 2 * TickSize;

            // Original consolidation = the earliest range (within the lookback) that broke in the direction of
            // the curve into the raid (down for MMBM) and was never traded back above (below for MMSM) before the SMR.
            Consol orig = null;
            foreach (Consol c in consols)
            {
                if (c.EndBar >= s.ExtremeBar || s.ExtremeBar - c.StartBar > OrigConsolLookbackBars || c.BreakDir != -d) continue;
                bool untouched = d > 0 ? MaxHighBetween(c.EndBar + 1, s.ExtremeBar) <= c.Hi + tol
                                       : MinLowBetween(c.EndBar + 1, s.ExtremeBar) >= c.Lo - tol;
                if (untouched) { orig = c; break; }
            }
            s.OrigConsol = orig;
            curve = new Curve { Dir = d, ExtremeBar = s.ExtremeBar, MssBar = CurrentBar, Orig = orig, Active = true };

            if (orig != null)
            {
                MarkPhase(orig, "Original consolidation");
                int k = 0;
                foreach (Consol c in consols)
                    if (c.StartBar > orig.EndBar && c.EndBar < s.ExtremeBar && c.BreakDir == -d)
                        MarkPhase(c, PhaseName(d, false, ++k));
            }
            // ranges that already formed between the SMR and the MSS and broke with the new curve
            foreach (Consol c in consols)
                if (c.StartBar >= s.ExtremeBar && c.BreakDir == d)
                    MarkPhase(c, PhaseName(d, true, ++curve.Count));
        }

        // The curve ends when its draw on liquidity (the original consolidation's far side) is taken, or it gets too old.
        private void UpdateCurve()
        {
            if (curve == null || !curve.Active) return;
            Consol o = curve.Orig;
            bool dolHit = o != null && (curve.Dir > 0 ? High[0] >= o.Hi : Low[0] <= o.Lo);
            bool tooOld = CurrentBar - curve.MssBar > CurveMaxBars;
            if (o != null && ShowDrawings && ShowPhaseBoxes && ShowDolLine)
            {
                double y = curve.Dir > 0 ? o.Hi : o.Lo;
                Brush b = OriginalConsolBrush;
                DrawLn("dol" + o.Id, o.StartTime, y, Time[0], y, b, DashStyleHelper.Dash, 2);
                string txt = (curve.Dir > 0 ? "BSL" : "SSL") + " of original consolidation = DOL" + (dolHit ? "  (taken)" : "");
                DrawLabel("dolT" + o.Id, txt, 0, y, b, curve.Dir * 12);
            }
            if (dolHit || tooOld) curve.Active = false;
        }

        // MMBM: before the raid = distribution, after the MSS = accumulation. MMSM: the opposite.
        private static string PhaseName(int dir, bool afterMss, int count)
        {
            bool accumulation = afterMss ? dir > 0 : dir < 0;
            if (accumulation) return count <= 1 ? "Accumulation" : "Re-accumulation";
            return count <= 1 ? "Distribution" : "Re-distribution";
        }

        private void MarkPhase(Consol c, string role)
        {
            c.Role = role;
            if (!ShowDrawings || !ShowPhaseBoxes) return;
            bool isOrig = role.StartsWith("Original");
            bool isAccum = role.ToLower().Contains("accumulation");
            if (!isOrig && !isAccum && !ShowDistributionBoxes) return;
            Brush b = isOrig ? OriginalConsolBrush : isAccum ? AccumulationBrush : DistributionBrush;
            DrawBox("ph" + c.Id, c.StartTime, c.Hi, c.EndTime, c.Lo, b, PhaseBoxOpacity);
            DrawLabel("phT" + c.Id, role, c.StartTime, c.Hi, b, 12);
        }

        private double MaxHighBetween(int fromBar, int toBar)
        {
            double m = double.MinValue;
            for (int b = Math.Max(fromBar, 0); b <= toBar && b <= CurrentBar; b++) m = Math.Max(m, High[CurrentBar - b]);
            return m;
        }

        private double MinLowBetween(int fromBar, int toBar)
        {
            double m = double.MaxValue;
            for (int b = Math.Max(fromBar, 0); b <= toBar && b <= CurrentBar; b++) m = Math.Min(m, Low[CurrentBar - b]);
            return m;
        }

        #endregion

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
            EntryCand pick;
            if (EntryModel == MMXMEntryModel.Auto)
            {
                pick = BestAutoCandidate(s);
                if (pick == null) return;   // nothing has formed yet: keep waiting (FVG wait bars)
            }
            else
            {
                bool fatal;
                pick = BuildCandidate(s, EntryModel, EntryFvgCandidates(s), CurrentBar - s.MssBar >= FvgWaitBars, out fatal);
                if (pick == null)
                {
                    if (fatal) ResetSetup(s, EntryModel == MMXMEntryModel.BreakerFVG ? "no breaker / breaker and FVG do not overlap" : "entry did not form");
                    return;
                }
            }

            string pd = PdReason(s, pick.Entry);
            if (pd != null)
            {
                // wait: as the leg extends the equilibrium moves and the entry can come into discount / premium
                if (TraceOrders && s.PdNoteBar != CurrentBar) Print(string.Format("{0} {1} #{2} waiting: {3}", Time[0], s.Model, s.Id, pd));
                s.PdNoteBar = CurrentBar;
                return;
            }

            double stop, tp2;
            string dolName;
            string why = CheckEntry(s, pick.Entry, out stop, out tp2, out dolName);
            if (why != null) { ResetSetup(s, why); return; }

            ApplyCandidate(s, pick);
            s.StopPrice = stop;
            s.Qty = SizeFor(s.EntryPrice, stop);
            s.QtyA = SplitA(s.Qty);
            s.QtyB = s.Qty - s.QtyA;
            s.Tp2Price = tp2;
            s.Tp2Name = dolName;
            s.Tp1Price = ComputeTp1(s);
            s.ArmedBar = CurrentBar;
            s.ArmedTime = Time[0];
            s.ExpiryFrom = CurrentBar;
            s.ArmFvg = s.EntryFvg;
            s.FirstFvg = null;
            s.SecondFvgUsed = false;
            s.LegAtArm = s.LegExtreme;
            s.State = SetupState.Armed;

            SubmitEntries(s);

            if (ShowDrawings) DrawEntry(s);
        }

        // displacement FVGs of the reversal leg (formed after the SMR extreme, in the new direction)
        private List<Fvg> EntryFvgCandidates(Setup s)
        {
            int d = s.Dir;
            return ltfFvgs.Where(f => f.Dir == d && f.Valid && f.Bar > s.ExtremeBar
                                      && (d > 0 ? f.Bottom > s.Extreme : f.Top < s.Extreme)).ToList();
        }

        // One entry model's limit price, or null if it has not formed (yet). fatal = it can no longer form.
        private EntryCand BuildCandidate(Setup s, MMXMEntryModel m, List<Fvg> cands, bool waitedEnough, out bool fatal)
        {
            int d = s.Dir;
            fatal = false;
            EntryCand c = new EntryCand { Model = m };
            switch (m)
            {
                case MMXMEntryModel.FVG:
                    // the displacement FVG closest to price (most recent), at the chosen level
                    if (cands.Count == 0) return null;
                    c.Fvg = cands.OrderByDescending(f => f.Bar).First();
                    c.Entry = FvgLevel(c.Fvg, d, FvgEntryLevel);
                    break;

                case MMXMEntryModel.Model2022:
                    // the FVG created by the displacement that broke structure
                    if (cands.Count == 0) return null;
                    c.Fvg = cands.Where(f => f.Bar >= s.MssBar - 1).OrderBy(f => f.Bar).FirstOrDefault();
                    if (c.Fvg == null && waitedEnough) c.Fvg = cands.OrderByDescending(f => f.Bar).First();
                    if (c.Fvg == null) return null;
                    c.Entry = FvgLevel(c.Fvg, d, FvgEntryLevel);
                    break;

                case MMXMEntryModel.IOFED:
                    // first FVG of the displacement leg, entry on first touch (near edge)
                    if (cands.Count == 0) return null;
                    c.Fvg = cands.OrderBy(f => f.Bar).First();
                    c.Entry = FvgLevel(c.Fvg, d, MMXMFvgEntryLevel.NearEdge);
                    break;

                case MMXMEntryModel.BreakerFVG:
                {
                    double bTop, bBot;
                    DateTime bTime;
                    if (!FindBreaker(s, out bTop, out bBot, out bTime)) { fatal = true; return null; }
                    foreach (Fvg f in cands.OrderByDescending(f => f.Bar))
                    {
                        double oTop = Math.Min(f.Top, bTop), oBot = Math.Max(f.Bottom, bBot);
                        if (oTop >= oBot) { c.Fvg = f; c.Entry = d > 0 ? oTop : oBot; break; }
                    }
                    if (c.Fvg == null) { fatal = waitedEnough; return null; }
                    c.HasBreaker = true;
                    c.BreakerTop = bTop;
                    c.BreakerBottom = bBot;
                    c.BreakerTime = bTime;
                    break;
                }

                default:   // OTE
                    if (cands.Count == 0 && RequireDisplacementFvg) return null;
                    c.Fvg = cands.OrderBy(f => f.Bar).FirstOrDefault();   // displacement evidence only
                    c.Entry = OteFib(s, OteLevel);
                    break;
            }
            c.Entry = Instrument.MasterInstrument.RoundToTickSize(c.Entry);
            return c;
        }

        private bool AutoUses(MMXMEntryModel m)
        {
            switch (m)
            {
                case MMXMEntryModel.FVG: return AutoUseFvg;
                case MMXMEntryModel.Model2022: return AutoUse2022;
                case MMXMEntryModel.IOFED: return AutoUseIofed;
                case MMXMEntryModel.BreakerFVG: return AutoUseBreaker;
                case MMXMEntryModel.OTE: return AutoUseOte;
                default: return false;
            }
        }

        // Auto: of all enabled models that have FORMED, are not yet traded into and pass the risk checks,
        // take the one price will reach first on the retracement (the nearest to price).
        private EntryCand BestAutoCandidate(Setup s)
        {
            int d = s.Dir;
            List<Fvg> cands = EntryFvgCandidates(s);
            bool waited = CurrentBar - s.MssBar >= FvgWaitBars;
            MMXMEntryModel[] order = { MMXMEntryModel.Model2022, MMXMEntryModel.IOFED, MMXMEntryModel.FVG, MMXMEntryModel.BreakerFVG, MMXMEntryModel.OTE };
            EntryCand best = null;
            foreach (MMXMEntryModel m in order)
            {
                if (!AutoUses(m)) continue;
                bool fatal;
                EntryCand c = BuildCandidate(s, m, cands, waited, out fatal);
                if (c == null) continue;
                if (d * (Close[0] - c.Entry) <= 0) continue;   // price is already at / through it
                if (PdReason(s, c.Entry) != null) continue;   // buy only in discount / sell only in premium
                double st, tp;
                string nm;
                if (CheckEntry(s, c.Entry, out st, out tp, out nm) != null) continue;
                if (best == null || d * (c.Entry - best.Entry) > 0) best = c;   // ties keep the earlier model in 'order'
            }
            return best;
        }

        // Stop / risk / DOL checks for an entry price. Returns the reason it cannot be used, or null.
        private string CheckEntry(Setup s, double entry, out double stop, out double tp2, out string dolName)
        {
            int d = s.Dir;
            stop = Instrument.MasterInstrument.RoundToTickSize(s.Extreme - d * StopBufferTicks * TickSize);
            tp2 = double.NaN;
            dolName = "";
            double risk = d * (entry - stop);
            if (risk <= TickSize) return "invalid risk";
            if (MaxStopTicks > 0 && risk / TickSize > MaxStopTicks) return "stop too wide";
            if (SizeFor(entry, stop) < 1)
                return string.Format("risk {0:0} $ for 1 contract is above max {1:0} $", RiskPerContract(entry, stop), MaxRiskDollars);
            tp2 = FindDol(s, entry, risk, out dolName);
            if (double.IsNaN(tp2)) return "no DOL target";
            if (d * (tp2 - entry) / risk < MinRR - 1e-9) return "R:R below minimum";
            return null;
        }

        private void ApplyCandidate(Setup s, EntryCand c)
        {
            s.UsedModel = c.Model;
            s.EntryFvg = c.Fvg;
            s.HasBreaker = c.HasBreaker;
            s.BreakerTop = c.BreakerTop;
            s.BreakerBottom = c.BreakerBottom;
            s.BreakerTime = c.BreakerTime;
            s.EntryPrice = c.Entry;
            s.EntryDesc = (EntryModel == MMXMEntryModel.Auto ? "AUTO: " : "") + EntryDescription(c.Model);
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

        // price at a given retracement of the displacement leg (0 = leg high/low, 1 = SMR extreme)
        private double OteFib(Setup s, double ratio)
        {
            return s.LegExtreme - (s.LegExtreme - s.Extreme) * ratio;
        }

        // Bullish breaker = last up-close candle at the swing high that preceded the SMR low (mirror for bearish)
        private bool FindBreaker(Setup s, out double top, out double bottom, out DateTime time)
        {
            top = bottom = 0;
            time = DateTime.MinValue;
            if (s.MssSwingBar < 0) return false;
            int startAgo = CurrentBar - s.MssSwingBar;
            for (int ago = startAgo; ago <= startAgo + 5 && ago <= CurrentBar; ago++)
            {
                bool match = s.Dir > 0 ? Close[ago] > Open[ago] : Close[ago] < Open[ago];
                if (!match) continue;
                top = High[ago];
                bottom = Low[ago];
                time = Time[ago];
                return true;
            }
            return false;
        }

        private string LevelName(MMXMFvgEntryLevel lvl)
        {
            switch (lvl)
            {
                case MMXMFvgEntryLevel.NearEdge: return "edge";
                case MMXMFvgEntryLevel.FarEdge: return "far edge";
                default: return "CE 50%";
            }
        }

        private string EntryDescription(MMXMEntryModel m)
        {
            switch (m)
            {
                case MMXMEntryModel.Auto: return "AUTO (first formed / nearest)";
                case MMXMEntryModel.FVG: return "FVG " + LevelName(FvgEntryLevel);
                case MMXMEntryModel.Model2022: return "ICT 2022 FVG " + LevelName(FvgEntryLevel);
                case MMXMEntryModel.IOFED: return "IOFED 1st FVG";
                case MMXMEntryModel.BreakerFVG: return "Breaker + FVG";
                default: return "OTE " + (OteLevel * 100).ToString("0.#") + "%";
            }
        }

        // Draw on liquidity: nearest unswept HTF swing / previous-day level beyond entry that gives at least MinRR
        private double FindDol(Setup s, double entry, double risk, out string name)
        {
            int d = s.Dir;
            name = "";

            // ICT: the runner targets the liquidity resting beyond the ORIGINAL CONSOLIDATION
            if (DolSource == MMXMDolSource.OriginalConsolidation && s.OrigConsol != null)
            {
                double oc = d > 0 ? s.OrigConsol.Hi : s.OrigConsol.Lo;
                if (d * (oc - entry) >= MinRR * risk)
                {
                    name = "orig. consolidation";
                    return oc;
                }
            }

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
        // Contracts for an entry. RiskBased: as many as fit in Max $ risk (stop distance x point value per contract),
        // capped at Max contracts; 0 = even one contract risks more than the maximum. FixedContracts: Contracts.
        private int SizeFor(double entry, double stop)
        {
            if (Sizing == MMXMSizing.FixedContracts) return Contracts;
            double perContract = RiskPerContract(entry, stop);
            if (perContract <= 0) return 0;
            return Math.Min(MaxContracts, (int)Math.Floor(MaxRiskDollars / perContract + 1e-9));
        }

        private double RiskPerContract(double entry, double stop)
        {
            return Math.Abs(entry - stop) * Instrument.MasterInstrument.PointValue;
        }

        // TP1 part of a position; at least one contract always runs to the DOL
        private int SplitA(int total)
        {
            if (total <= 1 || Tp1Percent <= 0) return 0;
            return Math.Min(total - 1, Math.Max(1, (int)Math.Floor(total * Tp1Percent / 100.0)));
        }

        private void SubmitEntries(Setup s)
        {
            int qa = s.QtyA, qb = s.QtyB;
            if (qa > 0)
            {
                SetStopLoss(s.SigA, CalculationMode.Price, s.StopPrice, false);
                SetProfitTarget(s.SigA, CalculationMode.Price, s.Tp1Price);
            }
            SetStopLoss(s.SigB, CalculationMode.Price, s.StopPrice, false);
            SetProfitTarget(s.SigB, CalculationMode.Price, s.Tp2Price);

            if (s.Dir > 0)
            {
                if (qa > 0) EnterLongLimit(IdxEntry, true, qa, s.EntryPrice, s.SigA);
                EnterLongLimit(IdxEntry, true, qb, s.EntryPrice, s.SigB);
            }
            else
            {
                if (qa > 0) EnterShortLimit(IdxEntry, true, qa, s.EntryPrice, s.SigA);
                EnterShortLimit(IdxEntry, true, qb, s.EntryPrice, s.SigB);
            }
        }

        private void UpdateArmed(Setup s, bool inWindow)
        {
            int d = s.Dir;
            UpdateLeg(s);

            bool expired = CurrentBar - s.ExpiryFrom > EntryExpiryBars;
            bool invalid = Beyond(d, s.StopPrice, ExtremePrice(d, 0));
            bool ranAway = s.UsedModel != MMXMEntryModel.OTE && d * (OppositePrice(d, 0) - s.Tp2Price) >= 0;
            if (expired || invalid || ranAway || !inWindow || !CanTakeNewTrade())
            {
                ResetSetup(s, expired ? "entry expired" : invalid ? "SMR invalidated" : ranAway ? "price reached target without fill" : "outside window / daily limit");
                return;
            }

            // Auto: an entry that formed closer to price takes over the order (price will reach it first).
            // OTE follows the displacement leg until filled; TP1 follows the leg high/low for all models.
            double oldEntry = s.EntryPrice;
            TrySecondFvg(s);
            EntryCand better = EntryModel == MMXMEntryModel.Auto ? BestAutoCandidate(s) : null;
            if (better != null && d * (better.Entry - s.EntryPrice) > 0)
            {
                ApplyCandidate(s, better);
                if (TraceOrders) Print(string.Format("{0} {1} #{2} entry moved to {3} @ {4}", Time[0], s.Model, s.Id, s.EntryDesc, s.EntryPrice));
            }
            else if (s.UsedModel == MMXMEntryModel.OTE)
                s.EntryPrice = Instrument.MasterInstrument.RoundToTickSize(OteFib(s, OteLevel));

            if (s.EntryPrice != oldEntry)
            {
                double risk = d * (s.EntryPrice - s.StopPrice);
                string dn;
                double tp2 = FindDol(s, s.EntryPrice, risk, out dn);
                if (risk <= TickSize || double.IsNaN(tp2)) { ResetSetup(s, "invalid after OTE update"); return; }
                // a closer entry = bigger stop distance: size again (never more contracts than first placed)
                int q = Math.Min(s.Qty, SizeFor(s.EntryPrice, s.StopPrice));
                if (q < 1) { ResetSetup(s, "risk $ above max after entry moved"); return; }
                int qa = s.QtyA > 0 ? SplitA(q) : 0, qb = q - qa;
                s.Tp2Price = tp2; s.Tp2Name = dn;
                SetProfitTarget(s.SigB, CalculationMode.Price, s.Tp2Price);
                if (entryOrderA != null && IsWorking(entryOrderA))
                {
                    if (qa > 0) ChangeOrder(entryOrderA, qa, s.EntryPrice, 0);
                    else CancelOrder(entryOrderA);
                }
                if (entryOrderB != null && IsWorking(entryOrderB)) ChangeOrder(entryOrderB, qb, s.EntryPrice, 0);
                if (q != s.Qty && TraceOrders) Print(string.Format("{0} {1} #{2} size {3} -> {4} contracts", Time[0], s.Model, s.Id, s.Qty, q));
                s.Qty = q; s.QtyA = qa; s.QtyB = qb;
            }

            double tp1 = ComputeTp1(s);
            if (tp1 != s.Tp1Price && s.QtyA > 0)
            {
                s.Tp1Price = tp1;
                SetProfitTarget(s.SigA, CalculationMode.Price, s.Tp1Price);
            }

            if (ShowDrawings) DrawEntry(s);
        }

        // Premium / discount. MMBM buys only in DISCOUNT: entry at or below PdLevelPct of the range (50 = equilibrium).
        // MMSM sells only in PREMIUM: entry at or above it. Ranges: the reversal leg (SMR extreme to displacement
        // high / low) and / or the HTF dealing range (last HTF swing high and low, stretched to the SMR and the leg).
        private bool PdRange(Setup s, bool htf, out double lo, out double hi)
        {
            int d = s.Dir;
            double a = s.Extreme, b = s.LegExtreme;
            if (htf)
            {
                if (htfLastHigh == null || htfLastLow == null) { lo = hi = double.NaN; return false; }
                a = d > 0 ? Math.Min(htfLastLow.Price, s.Extreme) : Math.Max(htfLastHigh.Price, s.Extreme);
                b = d > 0 ? Math.Max(htfLastHigh.Price, s.LegExtreme) : Math.Min(htfLastLow.Price, s.LegExtreme);
            }
            lo = Math.Min(a, b);
            hi = Math.Max(a, b);
            return hi - lo > TickSize;
        }

        // the price an entry must be at or beyond (below for MMBM, above for MMSM)
        private double PdLimit(Setup s, double lo, double hi)
        {
            double f = PdLevelPct / 100.0;
            return s.Dir > 0 ? lo + (hi - lo) * f : hi - (hi - lo) * f;
        }

        private string PdReason(Setup s, double entry)
        {
            if (PdFilter == MMXMPdFilter.Off) return null;
            int d = s.Dir;
            string side = d > 0 ? "premium" : "discount";
            double lo, hi;
            if ((PdFilter == MMXMPdFilter.EntryLeg || PdFilter == MMXMPdFilter.Both) && PdRange(s, false, out lo, out hi)
                && d * (entry - PdLimit(s, lo, hi)) > TickSize * 0.5)
                return "entry in " + side + " of the leg (" + PdLevelPct.ToString("0") + "% = " + Instrument.MasterInstrument.FormatPrice(PdLimit(s, lo, hi)) + ")";
            if ((PdFilter == MMXMPdFilter.HtfRange || PdFilter == MMXMPdFilter.Both) && PdRange(s, true, out lo, out hi)
                && d * (entry - PdLimit(s, lo, hi)) > TickSize * 0.5)
                return "entry in " + side + " of the " + MinutesName(HtfMinutes) + " range";
            return null;
        }

        private static bool IsFvgModel(MMXMEntryModel m)
        {
            return m == MMXMEntryModel.FVG || m == MMXMEntryModel.Model2022 || m == MMXMEntryModel.IOFED;
        }

        // 1st FVG gave no entry: price kept going (new leg high for MMBM / low for MMSM) without filling the limit.
        // Move the order once, to the next FVG of the same leg (the 2nd FVG), at the same entry level.
        private void TrySecondFvg(Setup s)
        {
            if (!UseSecondFvg || s.SecondFvgUsed || s.ArmFvg == null || !IsFvgModel(s.UsedModel)) return;
            int d = s.Dir;
            if (d * (s.LegExtreme - s.LegAtArm) <= 0) return;   // price has not run on yet

            Fvg next = EntryFvgCandidates(s).Where(f => f.Bar > s.ArmFvg.Bar).OrderBy(f => f.Bar).FirstOrDefault();
            if (next == null) return;
            if (s.EntryFvg != null && s.EntryFvg.Bar >= next.Bar) { s.SecondFvgUsed = true; return; }   // Auto already moved there

            double e = Instrument.MasterInstrument.RoundToTickSize(
                FvgLevel(next, d, s.UsedModel == MMXMEntryModel.IOFED ? MMXMFvgEntryLevel.NearEdge : FvgEntryLevel));
            if (d * (Close[0] - e) <= 0) return;                 // price is already in / through it
            if (PdReason(s, e) != null) return;                  // 2nd FVG in premium (MMBM) / discount (MMSM): keep the 1st
            double st, tp;
            string nm;
            string why = CheckEntry(s, e, out st, out tp, out nm);
            if (why != null)
            {
                if (TraceOrders) Print(string.Format("{0} {1} #{2} 2nd FVG not used: {3}", Time[0], s.Model, s.Id, why));
                return;                                         // keep the order on the 1st FVG
            }

            s.FirstFvg = s.EntryFvg;
            s.EntryFvg = next;
            s.EntryPrice = e;
            s.SecondFvgUsed = true;
            s.ExpiryFrom = CurrentBar;                          // the 2nd FVG gets its own expiry
            s.SwitchTime = Time[0];
            s.EntryDesc += " (2nd FVG)";
            if (TraceOrders) Print(string.Format("{0} {1} #{2} 1st FVG gave no entry, order moved to 2nd FVG @ {3}", Time[0], s.Model, s.Id, s.EntryPrice));
        }

        #endregion

        #region Trade management

        private void ManageTrade(Setup s)
        {
            int d = s.Dir;

            if (s.FillDrawPending)
            {
                s.FillDrawPending = false;
                if (ShowDrawings && ShowEntryArrows)
                {
                    string txt = (d > 0 ? "BUY " : "SELL ") + s.EntryDesc;
                    DrawingTool a = d > 0
                        ? (DrawingTool)Draw.ArrowUp(this, "fill" + s.Id, false, Time[0], Low[0] - 4 * TickSize, EntryBrush)
                        : (DrawingTool)Draw.ArrowDown(this, "fill" + s.Id, false, Time[0], High[0] + 4 * TickSize, EntryBrush);
                    Unlock(a);
                    DrawLabel("fillT" + s.Id, txt, 0, d > 0 ? Low[0] - 4 * TickSize : High[0] + 4 * TickSize, EntryBrush, -d * 22);
                }
            }

            if (Position.MarketPosition == MarketPosition.Flat)
            {
                double pnl = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit - s.CumProfitAtEntry;
                if (pnl > 0) wonToday = true;
                CancelEntryOrders();
                if (ShowDrawings)
                {
                    DrawEntry(s);
                    DrawLabel("res" + s.Id, (pnl >= 0 ? "+" : "") + pnl.ToString("0.00"), 0, OppositePrice(d, 0),
                        pnl >= 0 ? TargetBrush : StopBrush, d * 16);
                }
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

            if (ShowDrawings) DrawEntry(s);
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
            if (s.State == SetupState.Armed)
            {
                CancelEntryOrders();
                if (ShowDrawings && inPrimaryBar) DrawLabel("ezX" + s.Id, "cancelled", 0, s.EntryPrice, LabelBrush, -s.Dir * 14);
            }
            if (reason != null && TraceOrders) Print(string.Format("{0} {1} #{2} reset: {3}", Time[0], s.Model, s.Id, reason));
            s.State = SetupState.Idle;
            s.EntryFvg = null;
            s.ArrayHit = null;
            s.MssLevel = double.NaN;
            s.BeMoved = false;
            s.Counted = false;
            s.HasBreaker = false;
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
                s.FillDrawPending = true;
                s.FillPrice = price;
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

        #region Helpers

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

        private string Px(double price)
        {
            return ShowPriceInLabels ? " @ " + Instrument.MasterInstrument.FormatPrice(price) : "";
        }

        #endregion

        #region Drawing

        // Drawings are unlocked when "Allow editing drawings" is on, so they can be moved / resized / recoloured
        // on the chart. Boxes that are still extending are redrawn each bar; finished ones keep your edits.
        private void Unlock(DrawingTool d)
        {
            if (d != null) d.IsLocked = !AllowEditDrawings;
        }

        private void DrawBox(string tag, DateTime t0, double top, DateTime t1, double bottom, Brush brush, int opacity)
        {
            Unlock(Draw.Rectangle(this, tag, false, t0, top, t1, bottom, brush, brush, opacity));
        }

        private void DrawLn(string tag, DateTime t0, double y0, DateTime t1, double y1, Brush brush, DashStyleHelper dash, int width)
        {
            Unlock(Draw.Line(this, tag, false, t0, y0, t1, y1, brush, dash, width));
        }

        // barsAgo is counted on the series being processed (the entry timeframe) and anchored by time,
        // so labels land on the right candle whatever the chart timeframe is.
        private void DrawLabel(string tag, string text, int barsAgo, double y, Brush brush, int yPixelOffset)
        {
            DrawLabel(tag, text, Time[Math.Max(0, Math.Min(barsAgo, CurrentBar))], y, brush, yPixelOffset);
        }

        private void DrawLabel(string tag, string text, DateTime time, double y, Brush brush, int yPixelOffset)
        {
            Unlock(Draw.Text(this, tag, false, text, time, y, yPixelOffset, brush, LabelFont,
                System.Windows.TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0));
        }

        // ---------- FVG / OB boxes: chart timeframe (auto) or HTF input, first + last per swing ----------

        // Chart-timeframe FVGs, order blocks and swings (only used for drawing)
        private void UpdateChartArrays()
        {
            if (CurrentBar < 6) return;   // needs a few bars for FVGs / OBs
            double minGap = MinFvgTicks * TickSize;
            if (Low[0] - High[2] >= minGap)
            {
                chartZones.Add(new Zone { Id = ++objId, Dir = 1, Top = Low[0], Bottom = High[2], Time = Time[1], HtfBar = CurrentBar - 1, Kind = "FVG" });
                AddChartOrderBlock(1);
            }
            if (Low[2] - High[0] >= minGap)
            {
                chartZones.Add(new Zone { Id = ++objId, Dir = -1, Top = Low[2], Bottom = High[0], Time = Time[1], HtfBar = CurrentBar - 1, Kind = "FVG" });
                AddChartOrderBlock(-1);
            }

            foreach (Zone z in chartZones)
            {
                if (!z.Valid || z.HtfBar >= CurrentBar - 1) continue;
                if ((z.Dir > 0 && Close[0] < z.Bottom) || (z.Dir < 0 && Close[0] > z.Top))
                {
                    z.Valid = false;
                    z.EndBar = CurrentBar;
                    z.EndTime = Time[0];
                }
            }
            if (chartZones.Count > 500)
            {
                foreach (Zone z in chartZones.Take(200)) HideZone(chartSet, z);
                chartZones.RemoveRange(0, 200);
            }

            int n = ArraySwingStrength;
            if (CurrentBar < 2 * n) return;
            bool isHigh = true, isLow = true;
            for (int i = 1; i <= n; i++)
            {
                if (!(High[n] > High[n + i] && High[n] >= High[n - i])) isHigh = false;
                if (!(Low[n] < Low[n + i] && Low[n] <= Low[n - i])) isLow = false;
            }
            if (isHigh) AddPivot(chartSet, CurrentBar - n, true, High[n]);
            if (isLow) AddPivot(chartSet, CurrentBar - n, false, Low[n]);
        }

        // Bullish OB = last down-close candle before the displacement that created the bullish FVG (mirror for bearish).
        private void AddChartOrderBlock(int dir)
        {
            for (int i = 2; i <= 6 && i <= CurrentBar; i++)
            {
                bool opposite = dir > 0 ? Close[i] < Open[i] : Close[i] > Open[i];
                if (!opposite) continue;
                int bar = CurrentBar - i;
                if (chartZones.Any(z => z.Kind == "OB" && z.HtfBar == bar && z.Dir == dir)) return;
                chartZones.Add(new Zone { Id = ++objId, Dir = dir, Top = High[i], Bottom = Low[i], Time = Time[i], HtfBar = bar, Kind = "OB" });
                return;
            }
        }

        // Swings alternate high / low; two highs in a row keep the higher one (two lows keep the lower one)
        private static void AddPivot(ArraySet set, int bar, bool isHigh, double price)
        {
            if (set == null) return;
            List<Pivot> p = set.Pivots;
            if (p.Count > 0 && p[p.Count - 1].IsHigh == isHigh)
            {
                Pivot last = p[p.Count - 1];
                if (isHigh ? price > last.Price : price < last.Price) { last.Bar = bar; last.Price = price; }
                return;
            }
            p.Add(new Pivot { Bar = bar, IsHigh = isHigh, Price = price });
            if (p.Count > 300) p.RemoveRange(0, 100);
        }

        // For each of the last ArrayMaxSwings swings: the leg away from the swing (down from a swing high,
        // up from a swing low) and its FVG / OBs in that direction. Keep the first and/or last of them.
        // For each of the last ArrayMaxSwings swings: the leg away from the swing (down from a swing high,
        // up from a swing low) and its FVGs / OBs in that direction. FVGs and OBs are ranked separately
        // (1st, 2nd, ... last) and only the ranks chosen in "FVG / OB per swing" are kept. Returns id -> rank.
        private Dictionary<int, string> SelectArrays(ArraySet set)
        {
            Dictionary<int, string> sel = new Dictionary<int, string>();
            List<Pivot> pv = set.Pivots;
            int cur = CurrentBars[set.Bip];
            for (int i = Math.Max(0, pv.Count - ArrayMaxSwings); i < pv.Count; i++)
            {
                Pivot a = pv[i];
                int from = a.Bar - 2;                                   // the OB that made the swing sits at / just before it
                int to = i + 1 < pv.Count ? pv[i + 1].Bar : cur;
                int legDir = a.IsHigh ? -1 : 1;
                foreach (string kind in new[] { "FVG", "OB" })
                {
                    if (kind == "FVG" && !ShowArrayFvgs) continue;
                    if (kind == "OB" && !ShowArrayObs) continue;
                    List<Zone> leg = set.Zones.Where(z => z.Kind == kind && z.Dir == legDir && z.HtfBar >= from && z.HtfBar <= to)
                                              .OrderBy(z => z.HtfBar).ToList();
                    int n = leg.Count;
                    for (int k = 0; k < n; k++)
                    {
                        bool first = k == 0, second = k == 1, last = k == n - 1;
                        bool keep;
                        switch (ArraysPerSwing)
                        {
                            case MMXMArraysPerSwing.FirstOnly: keep = first; break;
                            case MMXMArraysPerSwing.LastOnly: keep = last; break;
                            case MMXMArraysPerSwing.FirstAndLast: keep = first || last; break;
                            case MMXMArraysPerSwing.All: keep = true; break;
                            default: keep = first || second || last; break;
                        }
                        if (!keep) continue;
                        Zone z = leg[k];
                        if (!(z.Valid || KeepMitigatedBoxes || ArrayExtension == MMXMBoxExtension.ToCurrentBar)) continue;
                        string rank = Ordinal(k + 1);
                        if (last && n > 1 && ArraysPerSwing != MMXMArraysPerSwing.All) rank = (second ? "2nd/" : "") + "last";
                        sel[z.Id] = rank;
                    }
                }
            }
            return sel;
        }

        private static string Ordinal(int n)
        {
            if (n % 100 >= 11 && n % 100 <= 13) return n + "th";
            switch (n % 10)
            {
                case 1: return n + "st";
                case 2: return n + "nd";
                case 3: return n + "rd";
                default: return n + "th";
            }
        }

        private void DrawArraySet(ArraySet set)
        {
            if (set == null || CurrentBars[set.Bip] < 3) return;
            Dictionary<int, string> sel = SelectArrays(set);
            int cur = CurrentBars[set.Bip];

            foreach (Zone z in set.Zones)
            {
                string rank;
                if (!sel.TryGetValue(z.Id, out rank))
                {
                    if (set.Shown.Contains(z.Id)) HideZone(set, z);
                    continue;
                }

                int endBar;
                switch (ArrayExtension)
                {
                    case MMXMBoxExtension.ToCurrentBar: endBar = cur; break;
                    case MMXMBoxExtension.FixedBars: endBar = Math.Min(cur, z.HtfBar + ArrayExtendBars); break;
                    case MMXMBoxExtension.None: endBar = Math.Min(cur, z.HtfBar + (z.Kind == "FVG" ? 1 : 0)); break;
                    default: endBar = z.Valid || z.EndBar < 0 ? cur : z.EndBar; break;
                }
                DateTime endTime = Times[set.Bip][Math.Max(0, cur - endBar)];
                bool shown = set.Shown.Contains(z.Id);
                if (shown && z.DrawnEnd == endTime && z.Rank == rank) continue;   // nothing changed

                bool fvg = z.Kind == "FVG";
                Brush b = z.Dir > 0 ? (fvg ? HtfBullBrush : ObBullBrush) : (fvg ? HtfBearBrush : ObBearBrush);
                string tag = "az" + z.Id;
                DrawBox(tag, z.Time, z.Top, endTime, z.Bottom, b, HtfArrayOpacity);
                if (!shown || z.Rank != rank)
                    DrawLabel(tag + "T", set.TfName + " " + (z.Dir > 0 ? "+" : "-") + z.Kind + " " + rank,
                        z.Time, z.Dir > 0 ? z.Bottom : z.Top, b, z.Dir > 0 ? -12 : 12);
                z.DrawnEnd = endTime;
                z.Rank = rank;
                set.Shown.Add(z.Id);
            }
        }

        private void HideZone(ArraySet set, Zone z)
        {
            if (!set.Shown.Remove(z.Id)) return;
            RemoveDrawObject("az" + z.Id);
            RemoveDrawObject("az" + z.Id + "T");
        }

        private static string MinutesName(int minutes)
        {
            if (minutes >= 1440 && minutes % 1440 == 0) return (minutes / 1440) + "D";
            if (minutes >= 60 && minutes % 60 == 0) return (minutes / 60) + "h";
            return minutes + "m";
        }

        private static string BarsPeriodName(BarsPeriod bp)
        {
            switch (bp.BarsPeriodType)
            {
                case BarsPeriodType.Minute: return MinutesName(bp.Value);
                case BarsPeriodType.Day: return bp.Value + "D";
                case BarsPeriodType.Week: return bp.Value + "W";
                case BarsPeriodType.Month: return bp.Value + "M";
                default: return bp.Value + " " + bp.BarsPeriodType;
            }
        }

        // All chart-timeframe FVGs, extended right until closed through
        private void DrawLtfFvgs()
        {
            if (!ShowLtfFvgs) return;
            for (int i = ltfFvgs.Count - 1; i >= 0; i--)
            {
                Fvg f = ltfFvgs[i];
                if (CurrentBar - f.CreatedBar > 300) break;
                string tag = "lfvg" + f.Id;
                Brush b = f.Dir > 0 ? LtfBullFvgBrush : LtfBearFvgBrush;
                if (f.Valid) DrawBox(tag, f.Time, f.Top, Time[0], f.Bottom, b, LtfFvgOpacity);
                else if (!f.Finalized)
                {
                    f.Finalized = true;
                    if (KeepMitigatedBoxes) DrawBox(tag, f.Time, f.Top, f.EndTime, f.Bottom, b, LtfFvgOpacity);
                    else RemoveDrawObject(tag);
                }
            }
        }

        // Unswept liquidity extends right (dotted); once raided it stops at the raid bar (dashed)
        private void DrawLiquidity()
        {
            if (!ShowLiquidityLines) return;
            foreach (Level l in levels)
            {
                string tag = "lq" + l.Id;
                if (!l.Swept)
                {
                    DrawLn(tag, l.Time, l.Price, Time[0], l.Price, LiquidityBrush, DashStyleHelper.Dot, 1);
                    if (!l.Labeled)
                    {
                        l.Labeled = true;
                        DrawLabel(tag + "T", l.Name, l.Time, l.Price, LiquidityBrush, l.IsHigh ? 10 : -10);
                    }
                }
                else if (!l.Finalized)
                {
                    l.Finalized = true;
                    DrawLn(tag, l.Time, l.Price, l.SweptTime, l.Price, LiquidityBrush, DashStyleHelper.Dash, 1);
                }
            }
        }

        private void DrawMss(Setup s)
        {
            int d = s.Dir;
            if (ShowMssLine)
            {
                Brush b = d > 0 ? MssBullBrush : MssBearBrush;
                DrawLn("mss" + s.Id, s.MssSwingTime, s.MssLevel, Time[0], s.MssLevel, b, MssDashStyle, MssLineWidth);
                string txt = MssLabelText + (MssBreakType == MMXMMssBreak.WickBreak ? " (wick)" : "");
                DrawLabel("mssT" + s.Id, txt, s.MssSwingTime, s.MssLevel, b, d * 12);
            }
            DrawLabel("smr" + s.Id, "SMR", CurrentBar - s.ExtremeBar, s.Extreme, Brushes.DarkOrange, -d * 14);
            if (s.ArrayHit != null)
            {
                Brush ab = d > 0 ? HtfBullBrush : HtfBearBrush;
                if (!ShowHtfArrays || ArrayDisplay == MMXMArrayDisplay.ChartTimeframe)
                    DrawBox("arr" + s.Id, s.ArrayHit.Time, s.ArrayHit.Top, Time[0], s.ArrayHit.Bottom, ab, HtfArrayOpacity);
                DrawLabel("arrT" + s.Id, "SMR in " + MinutesName(HtfMinutes) + " " + s.ArrayHit.Kind, CurrentBar - s.ExtremeBar, s.Extreme, ab, -d * 28);
            }
        }

        // Entry zone (depends on the entry model) + entry / stop / TP1 / TP2 lines with labels
        private void DrawEntry(Setup s)
        {
            int d = s.Dir;
            string id = s.Id.ToString();
            Brush zb = d > 0 ? LtfBullFvgBrush : LtfBearFvgBrush;
            double labelY = s.EntryPrice;

            // clear pieces of a model the order moved away from (Auto)
            if (s.UsedModel != MMXMEntryModel.OTE) { RemoveDrawObject("fib" + id); RemoveDrawObject("fibA" + id); RemoveDrawObject("fibB" + id); }
            if (!s.HasBreaker) RemoveDrawObject("brk" + id);
            if (s.UsedModel != MMXMEntryModel.FVG && s.UsedModel != MMXMEntryModel.Model2022) RemoveDrawObject("ce" + id);

            if (PdFilter != MMXMPdFilter.Off && s.State == SetupState.Armed)
            {
                double lo, hi;
                if ((PdFilter == MMXMPdFilter.EntryLeg || PdFilter == MMXMPdFilter.Both) && PdRange(s, false, out lo, out hi))
                {
                    double eq = PdLimit(s, lo, hi);
                    DrawLn("eq" + id, s.ExtremeTime, eq, Time[0], eq, LabelBrush, DashStyleHelper.Dot, 1);
                    DrawLabel("eqT" + id, "EQ " + PdLevelPct.ToString("0") + "% leg (" + (d > 0 ? "buy below" : "sell above") + ")", s.ExtremeTime, eq, LabelBrush, -d * 10);
                }
                if ((PdFilter == MMXMPdFilter.HtfRange || PdFilter == MMXMPdFilter.Both) && PdRange(s, true, out lo, out hi))
                {
                    double eq = PdLimit(s, lo, hi);
                    DrawLn("eqH" + id, s.ExtremeTime, eq, Time[0], eq, LabelBrush, DashStyleHelper.Dash, 1);
                    DrawLabel("eqHT" + id, MinutesName(HtfMinutes) + " EQ " + PdLevelPct.ToString("0") + "%", s.ExtremeTime, eq, LabelBrush, -d * 10);
                }
            }

            if (s.FirstFvg != null)
            {
                Fvg f1 = s.FirstFvg;
                DrawBox("ez1" + id, f1.Time, f1.Top, s.SwitchTime, f1.Bottom, zb, Math.Max(5, EntryZoneOpacity / 2));
                DrawLabel("ez1T" + id, "1st FVG: no entry", f1.Time, d > 0 ? f1.Bottom : f1.Top, zb, -d * 12);
            }

            switch (s.UsedModel)
            {
                case MMXMEntryModel.OTE:
                {
                    double a = OteFib(s, OteZoneStart), b = OteFib(s, OteZoneEnd);
                    DrawBox("ez" + id, s.LegExtremeTime, a, Time[0], b, OteZoneBrush, EntryZoneOpacity);
                    DrawLn("fib" + id, s.ExtremeTime, s.Extreme, s.LegExtremeTime, s.LegExtreme, LabelBrush, DashStyleHelper.Dash, 1);
                    DrawLabel("fibA" + id, (OteZoneStart * 100).ToString("0.#") + "%", 0, a, OteZoneBrush, 0);
                    DrawLabel("fibB" + id, (OteZoneEnd * 100).ToString("0.#") + "%", 0, b, OteZoneBrush, 0);
                    labelY = d > 0 ? Math.Max(a, b) : Math.Min(a, b);
                    break;
                }
                default:
                {
                    Fvg f = s.EntryFvg;
                    if (f == null) break;
                    DrawBox("ez" + id, f.Time, f.Top, Time[0], f.Bottom, zb, EntryZoneOpacity);
                    if (s.UsedModel == MMXMEntryModel.FVG || s.UsedModel == MMXMEntryModel.Model2022)
                    {
                        double ce = (f.Top + f.Bottom) / 2.0;
                        DrawLn("ce" + id, f.Time, ce, Time[0], ce, zb, DashStyleHelper.Dash, 1);
                    }
                    if (s.HasBreaker)
                        DrawBox("brk" + id, s.BreakerTime, s.BreakerTop, Time[0], s.BreakerBottom, BreakerBrush, EntryZoneOpacity);
                    labelY = d > 0 ? Math.Max(f.Top, s.HasBreaker ? s.BreakerTop : f.Top) : Math.Min(f.Bottom, s.HasBreaker ? s.BreakerBottom : f.Bottom);
                    break;
                }
            }
            DrawLabel("ezT" + id, s.Model + " | " + s.EntryDesc, CurrentBar - s.ArmedBar, labelY, zb, d * 12);

            DateTime t0 = s.ArmedTime, t1 = Time[0];
            DrawLn("en" + id, t0, s.EntryPrice, t1, s.EntryPrice, EntryBrush, DashStyleHelper.Solid, TradeLineWidth);
            DrawLn("sl" + id, t0, s.StopPrice, t1, s.StopPrice, StopBrush, DashStyleHelper.Solid, TradeLineWidth);
            DrawLn("tp2" + id, t0, s.Tp2Price, t1, s.Tp2Price, TargetBrush, DashStyleHelper.Solid, TradeLineWidth);
            string size = string.Format(" | {0} ct, risk ${1:0}", s.Qty, RiskPerContract(s.EntryPrice, s.StopPrice) * s.Qty);
            DrawLabel("enT" + id, "ENTRY " + s.EntryDesc + Px(s.EntryPrice) + (s.State == SetupState.Armed ? size : ""), 0, s.EntryPrice, EntryBrush, 0);
            DrawLabel("slT" + id, (s.BeMoved ? "SL (BE)" : "SL") + Px(s.StopPrice), 0, s.StopPrice, StopBrush, 0);
            DrawLabel("tp2T" + id, "TP2 DOL " + s.Tp2Name + Px(s.Tp2Price), 0, s.Tp2Price, TargetBrush, 0);
            if (s.QtyA > 0)
            {
                DrawLn("tp1" + id, t0, s.Tp1Price, t1, s.Tp1Price, TargetBrush, DashStyleHelper.Dash, 1);
                DrawLabel("tp1T" + id, "TP1" + Px(s.Tp1Price), 0, s.Tp1Price, TargetBrush, 0);
            }
        }

        private void DrawStatus()
        {
            if (!ShowStatusBox) return;
            if (State != State.Realtime && CurrentBar < BarsArray[IdxEntry].Count - 2) return;
            string bias = htfBias > 0 ? "BULLISH (MMBM)" : htfBias < 0 ? "BEARISH (MMSM)" : "undefined";
            string txt = string.Format("MMXM | HTF {0} bias: {1} | mode: {2}\nEntry TF {11}: {3} | MSS: {4}, {5}\nSize: {12}\nLong: {6}  Short: {7} | trades today: {8}/{9}{10}",
                MinutesName(HtfMinutes), bias, BiasMode, EntryDescription(EntryModel), MssBreakType, MssReference,
                longSetup.State, shortSetup.State, tradesToday, MaxTradesPerDay,
                wonToday && StopAfterFirstWin ? " (done - won)" : "",
                EntryMinutes > 0 ? MinutesName(EntryMinutes) : BarsPeriodName(BarsPeriod),
                Sizing == MMXMSizing.RiskBased ? string.Format("max ${0:0} risk per trade, up to {1} contracts", MaxRiskDollars, MaxContracts) : Contracts + " contracts (fixed)");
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
        [Range(0, 1440)]
        [Display(Name = "Entry timeframe (minutes)", Description = "Timeframe for the sweep (SMR), MSS, entry FVG / OTE / breaker, consolidations and orders. 30 = 30 min, 15 = 15 min, 5 = 5 min. 0 = use the chart's own timeframe.", Order = 3, GroupName = "1. Bias & timeframes")]
        public int EntryMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "HTF swing strength", Description = "Bars each side to confirm an HTF swing high/low.", Order = 4, GroupName = "1. Bias & timeframes")]
        public int HtfSwingStrength { get; set; }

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

        // ---------- 3. MSS ----------
        [NinjaScriptProperty]
        [Display(Name = "MSS break type", Description = "BodyClose = a candle must CLOSE beyond the swing. WickBreak = any trade beyond it counts (faster, more false shifts).", Order = 1, GroupName = "3. MSS (market structure shift)")]
        public MMXMMssBreak MssBreakType { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "MSS reference swing", Description = "NearestSwing = the short-term high/low right before the raid (classic). StrongestSwing = the highest high / lowest low inside the MSS lookback (stricter).", Order = 2, GroupName = "3. MSS (market structure shift)")]
        public MMXMMssReference MssReference { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "MSS swing strength", Description = "Bars each side that confirm a chart-timeframe swing used as the MSS level (1 = very short-term, 3+ = more significant).", Order = 3, GroupName = "3. MSS (market structure shift)")]
        public int MssSwingStrength { get; set; }

        [NinjaScriptProperty]
        [Range(3, 1000)]
        [Display(Name = "MSS lookback (bars before raid)", Description = "How far back before the raid extreme to look for the MSS swing.", Order = 4, GroupName = "3. MSS (market structure shift)")]
        public int MssLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "MSS min break (ticks)", Description = "Price must go this many ticks beyond the MSS level.", Order = 5, GroupName = "3. MSS (market structure shift)")]
        public int MssMinBreakTicks { get; set; }

        [NinjaScriptProperty]
        [Range(2, 500)]
        [Display(Name = "Max bars raid -> MSS", Order = 6, GroupName = "3. MSS (market structure shift)")]
        public int MaxBarsSweepToMss { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 10.0)]
        [Display(Name = "Min displacement (x ATR, 0 = off)", Description = "Require a candle body of at least this many ATR(14) in the reversal leg.", Order = 7, GroupName = "3. MSS (market structure shift)")]
        public double MinDisplacementAtr { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require displacement FVG (OTE)", Description = "FVG, ICT 2022, IOFED and Breaker entries always need an FVG. This makes OTE need one too.", Order = 8, GroupName = "3. MSS (market structure shift)")]
        public bool RequireDisplacementFvg { get; set; }

        // ---------- 4. Entry ----------
        [NinjaScriptProperty]
        [Display(Name = "Entry model", Description = "Auto = whichever entry forms: every enabled model is checked after the MSS and the limit goes on the one price reaches first (moves to a closer one if it forms before the fill). FVG = latest displacement FVG. Model2022 = FVG of the leg that broke structure. IOFED = first FVG, first touch. BreakerFVG = breaker overlapping FVG. OTE = fib retracement.", Order = 1, GroupName = "4. Entry")]
        public MMXMEntryModel EntryModel { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Auto: use FVG", Order = 21, GroupName = "4. Entry")]
        public bool AutoUseFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Auto: use ICT 2022", Order = 22, GroupName = "4. Entry")]
        public bool AutoUse2022 { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Auto: use IOFED", Order = 23, GroupName = "4. Entry")]
        public bool AutoUseIofed { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Auto: use Breaker + FVG", Order = 24, GroupName = "4. Entry")]
        public bool AutoUseBreaker { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Auto: use OTE", Order = 25, GroupName = "4. Entry")]
        public bool AutoUseOte { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "FVG entry level (FVG / 2022)", Description = "Where in the FVG the FVG and ICT 2022 models enter.", Order = 2, GroupName = "4. Entry")]
        public MMXMFvgEntryLevel FvgEntryLevel { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 0.95)]
        [Display(Name = "OTE entry level", Description = "Fib retracement of the displacement leg used for the OTE entry (default 0.705).", Order = 3, GroupName = "4. Entry")]
        public double OteLevel { get; set; }

        [Range(0.0, 1.0)]
        [Display(Name = "OTE zone start (box)", Order = 4, GroupName = "4. Entry")]
        public double OteZoneStart { get; set; }

        [Range(0.0, 1.0)]
        [Display(Name = "OTE zone end (box)", Order = 5, GroupName = "4. Entry")]
        public double OteZoneEnd { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 6, GroupName = "4. Entry")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "FVG wait bars after MSS", Order = 7, GroupName = "4. Entry")]
        public int FvgWaitBars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Entry order expiry (bars)", Order = 8, GroupName = "4. Entry")]
        public int EntryExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use 2nd FVG if 1st gives no entry", Description = "FVG / 2022 / IOFED: if price runs on (new leg high / low) without filling the limit at the 1st FVG, move the order once to the next FVG of the leg (2nd FVG), at the same entry level, with a fresh expiry. Skipped if the 2nd FVG fails Min R:R / Max stop.", Order = 9, GroupName = "4. Entry")]
        public bool UseSecondFvg { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Premium / discount filter", Description = "MMBM buys only in DISCOUNT, MMSM sells only in PREMIUM. EntryLeg = the reversal leg (SMR extreme to displacement high / low). HtfRange = the HTF dealing range (last HTF swing high and low). Both = both must agree. Off = no filter. An entry on the wrong side is not used: the strategy waits, Auto takes a deeper entry, the 2nd FVG is skipped.", Order = 10, GroupName = "4. Entry")]
        public MMXMPdFilter PdFilter { get; set; }

        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Premium / discount level (%)", Description = "50 = equilibrium: buys must be at or below 50% of the range, sells at or above it. Lower = deeper discount / premium only (e.g. 38).", Order = 11, GroupName = "4. Entry")]
        public double PdLevelPct { get; set; }

        // ---------- 5. Risk ----------
        [NinjaScriptProperty]
        [Display(Name = "Position sizing", Description = "RiskBased = as many contracts as fit in Max $ risk per trade (stop distance x point value), up to Max contracts; the trade is skipped if 1 contract already risks more. FixedContracts = always Contracts.", Order = 1, GroupName = "5. Risk & targets")]
        public MMXMSizing Sizing { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Max $ risk per trade", Description = "RiskBased sizing: the most the whole trade may lose at the stop, in account currency (commissions and slippage not included).", Order = 2, GroupName = "5. Risk & targets")]
        public double MaxRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Description = "RiskBased sizing: upper limit on contracts, for very tight stops.", Order = 3, GroupName = "5. Risk & targets")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts (fixed sizing)", Description = "Used when Position sizing = FixedContracts.", Order = 4, GroupName = "5. Risk & targets")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "TP1 partial %", Description = "Share of contracts closed at TP1 (internal liquidity). With 1 contract everything runs to the DOL.", Order = 5, GroupName = "5. Risk & targets")]
        public int Tp1Percent { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer beyond SMR (ticks)", Order = 6, GroupName = "5. Risk & targets")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max stop (ticks, 0 = off)", Order = 7, GroupName = "5. Risk & targets")]
        public int MaxStopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 50.0)]
        [Display(Name = "Min R:R to DOL", Order = 8, GroupName = "5. Risk & targets")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(0.0, 50.0)]
        [Display(Name = "TP1 R multiple (0 = internal liquidity)", Order = 9, GroupName = "5. Risk & targets")]
        public double Tp1RMultiple { get; set; }

        [NinjaScriptProperty]
        [Range(0.5, 50.0)]
        [Display(Name = "TP2 fallback R (no DOL found)", Order = 10, GroupName = "5. Risk & targets")]
        public double Tp2FallbackR { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require liquidity DOL target", Description = "Skip the trade if no unswept HTF / previous-day level gives the minimum R:R.", Order = 11, GroupName = "5. Risk & targets")]
        public bool RequireDolTarget { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "TP2 (DOL) source", Description = "OriginalConsolidation = the far side of the original consolidation (ICT). Falls back to the nearest unswept HTF / PD level if it is missing or below the minimum R:R.", Order = 13, GroupName = "5. Risk & targets")]
        public MMXMDolSource DolSource { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Breakeven offset (ticks)", Order = 12, GroupName = "5. Risk & targets")]
        public int BreakevenOffsetTicks { get; set; }

        // ---------- 6. Time & limits ----------
        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trade start (HHmm NY)", Order = 1, GroupName = "6. Time & daily limits")]
        public int TradeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trade end (HHmm NY)", Order = 2, GroupName = "6. Time & daily limits")]
        public int TradeEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Flatten at window end", Order = 3, GroupName = "6. Time & daily limits")]
        public bool CloseAtWindowEnd { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max trades per day", Order = 4, GroupName = "6. Time & daily limits")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop after first win", Order = 5, GroupName = "6. Time & daily limits")]
        public bool StopAfterFirstWin { get; set; }

        // ---------- 7. Visuals - general ----------
        [Display(Name = "Show drawings", Description = "Master switch for everything drawn on the chart.", Order = 1, GroupName = "7. Visuals - general")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Allow editing drawings", Description = "Unlocks boxes/lines/labels so you can select, move, resize or recolour them on the chart.", Order = 2, GroupName = "7. Visuals - general")]
        public bool AllowEditDrawings { get; set; }

        [Display(Name = "Show status box", Order = 3, GroupName = "7. Visuals - general")]
        public bool ShowStatusBox { get; set; }

        [Display(Name = "Show prices in labels", Order = 4, GroupName = "7. Visuals - general")]
        public bool ShowPriceInLabels { get; set; }

        [Display(Name = "Label font", Order = 5, GroupName = "7. Visuals - general")]
        public SimpleFont LabelFont { get; set; }

        [XmlIgnore]
        [Display(Name = "Neutral label color", Order = 6, GroupName = "7. Visuals - general")]
        public Brush LabelBrush { get; set; }
        [Browsable(false)]
        public string LabelBrushSerializable { get { return Serialize.BrushToString(LabelBrush); } set { LabelBrush = Serialize.StringToBrush(value); } }

        // ---------- 8. Visuals - boxes ----------
        [Display(Name = "Show FVG / OB boxes", Order = 1, GroupName = "8. Visuals - boxes")]
        public bool ShowHtfArrays { get; set; }

        [Display(Name = "FVG / OB timeframe", Description = "ChartTimeframe = the chart you opened (1h chart -> 1h FVG/OB, 4h -> 4h, 30m -> 30m). HtfInput = the 'HTF minutes' series. Trade logic always uses 'HTF minutes'.", Order = 2, GroupName = "8. Visuals - boxes")]
        public MMXMArrayDisplay ArrayDisplay { get; set; }

        [Display(Name = "FVG / OB per swing", Description = "For each swing high / low, the FVGs (and OBs, ranked separately) of the move away from it: FirstSecondAndLast = 1st, 2nd and last. Also FirstAndLast / FirstOnly / LastOnly / All.", Order = 3, GroupName = "8. Visuals - boxes")]
        public MMXMArraysPerSwing ArraysPerSwing { get; set; }

        [Range(1, 20)]
        [Display(Name = "FVG / OB swing strength", Description = "Bars each side that confirm a swing high / low for the per-swing filter (chart timeframe).", Order = 4, GroupName = "8. Visuals - boxes")]
        public int ArraySwingStrength { get; set; }

        [Range(1, 100)]
        [Display(Name = "FVG / OB recent swings", Description = "How many of the latest swings get their FVG/OB drawn.", Order = 5, GroupName = "8. Visuals - boxes")]
        public int ArrayMaxSwings { get; set; }

        [Display(Name = "Show FVGs", Order = 6, GroupName = "8. Visuals - boxes")]
        public bool ShowArrayFvgs { get; set; }

        [Display(Name = "Show order blocks", Description = "Mark the 1st, 2nd and last order block of each swing (ranked separately from the FVGs). Off = FVGs only.", Order = 7, GroupName = "8. Visuals - boxes")]
        public bool ShowArrayObs { get; set; }

        [Display(Name = "FVG / OB extension", Description = "UntilMitigated = extend right until a candle closes through. FixedBars = fixed length. ToCurrentBar = always to the latest bar. None = only the candles that formed it.", Order = 8, GroupName = "8. Visuals - boxes")]
        public MMXMBoxExtension ArrayExtension { get; set; }

        [Range(1, 5000)]
        [Display(Name = "FVG / OB extension bars (FixedBars)", Order = 9, GroupName = "8. Visuals - boxes")]
        public int ArrayExtendBars { get; set; }

        [XmlIgnore]
        [Display(Name = "Bullish OB color", Order = 10, GroupName = "8. Visuals - boxes")]
        public Brush ObBullBrush { get; set; }
        [Browsable(false)]
        public string ObBullBrushSerializable { get { return Serialize.BrushToString(ObBullBrush); } set { ObBullBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bearish OB color", Order = 11, GroupName = "8. Visuals - boxes")]
        public Brush ObBearBrush { get; set; }
        [Browsable(false)]
        public string ObBearBrushSerializable { get { return Serialize.BrushToString(ObBearBrush); } set { ObBearBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bullish FVG color", Order = 22, GroupName = "8. Visuals - boxes")]
        public Brush HtfBullBrush { get; set; }
        [Browsable(false)]
        public string HtfBullBrushSerializable { get { return Serialize.BrushToString(HtfBullBrush); } set { HtfBullBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bearish FVG color", Order = 23, GroupName = "8. Visuals - boxes")]
        public Brush HtfBearBrush { get; set; }
        [Browsable(false)]
        public string HtfBearBrushSerializable { get { return Serialize.BrushToString(HtfBearBrush); } set { HtfBearBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "FVG / OB opacity %", Order = 24, GroupName = "8. Visuals - boxes")]
        public int HtfArrayOpacity { get; set; }

        [Display(Name = "Show chart-TF FVG boxes", Order = 25, GroupName = "8. Visuals - boxes")]
        public bool ShowLtfFvgs { get; set; }

        [XmlIgnore]
        [Display(Name = "Bullish FVG color", Description = "Also used for the MMBM entry zone.", Order = 26, GroupName = "8. Visuals - boxes")]
        public Brush LtfBullFvgBrush { get; set; }
        [Browsable(false)]
        public string LtfBullFvgBrushSerializable { get { return Serialize.BrushToString(LtfBullFvgBrush); } set { LtfBullFvgBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bearish FVG color", Description = "Also used for the MMSM entry zone.", Order = 27, GroupName = "8. Visuals - boxes")]
        public Brush LtfBearFvgBrush { get; set; }
        [Browsable(false)]
        public string LtfBearFvgBrushSerializable { get { return Serialize.BrushToString(LtfBearFvgBrush); } set { LtfBearFvgBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Chart-TF FVG opacity %", Order = 28, GroupName = "8. Visuals - boxes")]
        public int LtfFvgOpacity { get; set; }

        [Display(Name = "Keep mitigated boxes", Description = "Off = boxes disappear when price closes through them. On = they stay, ending at the mitigation bar.", Order = 29, GroupName = "8. Visuals - boxes")]
        public bool KeepMitigatedBoxes { get; set; }

        [Display(Name = "Show Asia / London boxes", Order = 30, GroupName = "8. Visuals - boxes")]
        public bool ShowSessionBoxes { get; set; }

        [XmlIgnore]
        [Display(Name = "Asia box color", Order = 31, GroupName = "8. Visuals - boxes")]
        public Brush AsiaBrush { get; set; }
        [Browsable(false)]
        public string AsiaBrushSerializable { get { return Serialize.BrushToString(AsiaBrush); } set { AsiaBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "London box color", Order = 32, GroupName = "8. Visuals - boxes")]
        public Brush LondonBrush { get; set; }
        [Browsable(false)]
        public string LondonBrushSerializable { get { return Serialize.BrushToString(LondonBrush); } set { LondonBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Session box opacity %", Order = 33, GroupName = "8. Visuals - boxes")]
        public int SessionOpacity { get; set; }

        [Range(0, 100)]
        [Display(Name = "Entry zone opacity %", Order = 34, GroupName = "8. Visuals - boxes")]
        public int EntryZoneOpacity { get; set; }

        [XmlIgnore]
        [Display(Name = "OTE zone color", Order = 35, GroupName = "8. Visuals - boxes")]
        public Brush OteZoneBrush { get; set; }
        [Browsable(false)]
        public string OteZoneBrushSerializable { get { return Serialize.BrushToString(OteZoneBrush); } set { OteZoneBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Breaker box color", Order = 36, GroupName = "8. Visuals - boxes")]
        public Brush BreakerBrush { get; set; }
        [Browsable(false)]
        public string BreakerBrushSerializable { get { return Serialize.BrushToString(BreakerBrush); } set { BreakerBrush = Serialize.StringToBrush(value); } }

        // ---------- 9. Visuals - MSS, liquidity & trade ----------
        [Display(Name = "Show MSS line", Order = 1, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public bool ShowMssLine { get; set; }

        [XmlIgnore]
        [Display(Name = "MSS bullish color", Order = 2, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public Brush MssBullBrush { get; set; }
        [Browsable(false)]
        public string MssBullBrushSerializable { get { return Serialize.BrushToString(MssBullBrush); } set { MssBullBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "MSS bearish color", Order = 3, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public Brush MssBearBrush { get; set; }
        [Browsable(false)]
        public string MssBearBrushSerializable { get { return Serialize.BrushToString(MssBearBrush); } set { MssBearBrush = Serialize.StringToBrush(value); } }

        [Range(1, 10)]
        [Display(Name = "MSS line width", Order = 4, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public int MssLineWidth { get; set; }

        [Display(Name = "MSS line style", Order = 5, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public DashStyleHelper MssDashStyle { get; set; }

        [Display(Name = "MSS label text", Order = 6, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public string MssLabelText { get; set; }

        [Display(Name = "Show liquidity lines", Description = "PDH/PDL, HTF swing and Asia/London levels: dotted while unswept, dashed once raided.", Order = 7, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public bool ShowLiquidityLines { get; set; }

        [XmlIgnore]
        [Display(Name = "Liquidity color", Order = 8, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public Brush LiquidityBrush { get; set; }
        [Browsable(false)]
        public string LiquidityBrushSerializable { get { return Serialize.BrushToString(LiquidityBrush); } set { LiquidityBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Entry line color", Order = 9, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public Brush EntryBrush { get; set; }
        [Browsable(false)]
        public string EntryBrushSerializable { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Stop line color", Order = 10, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public Brush StopBrush { get; set; }
        [Browsable(false)]
        public string StopBrushSerializable { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Target line color", Order = 11, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public Brush TargetBrush { get; set; }
        [Browsable(false)]
        public string TargetBrushSerializable { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }

        [Range(1, 10)]
        [Display(Name = "Trade line width", Order = 12, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public int TradeLineWidth { get; set; }

        [Display(Name = "Show entry arrows", Order = 13, GroupName = "9. Visuals - MSS, liquidity & trade")]
        public bool ShowEntryArrows { get; set; }

        // ---------- 10. MMXM phases ----------
        [NinjaScriptProperty]
        [Range(3, 200)]
        [Display(Name = "Consolidation min bars", Description = "A range needs at least this many bars.", Order = 1, GroupName = "10. MMXM phases (consolidation boxes)")]
        public int ConsolMinBars { get; set; }

        [NinjaScriptProperty]
        [Range(0.2, 20.0)]
        [Display(Name = "Consolidation max height (x ATR)", Description = "Total height of the range must be within this many ATR(14). Smaller = tighter ranges only.", Order = 2, GroupName = "10. MMXM phases (consolidation boxes)")]
        public double ConsolMaxRangeAtr { get; set; }

        [NinjaScriptProperty]
        [Range(5, 1000)]
        [Display(Name = "Consolidation max bars", Order = 3, GroupName = "10. MMXM phases (consolidation boxes)")]
        public int ConsolMaxBars { get; set; }

        [NinjaScriptProperty]
        [Range(10, 5000)]
        [Display(Name = "Original consolidation lookback (bars)", Description = "How far back before the SMR to look for the original consolidation.", Order = 4, GroupName = "10. MMXM phases (consolidation boxes)")]
        public int OrigConsolLookbackBars { get; set; }

        [NinjaScriptProperty]
        [Range(10, 5000)]
        [Display(Name = "Curve max bars after MSS", Description = "Stop labelling accumulation / re-accumulation after this many bars.", Order = 5, GroupName = "10. MMXM phases (consolidation boxes)")]
        public int CurveMaxBars { get; set; }

        [Display(Name = "Show phase boxes", Description = "Original consolidation, accumulation, re-accumulation (and distribution for the curve into the raid / MMSM).", Order = 6, GroupName = "10. MMXM phases (consolidation boxes)")]
        public bool ShowPhaseBoxes { get; set; }

        [Display(Name = "Show distribution / re-distribution", Order = 7, GroupName = "10. MMXM phases (consolidation boxes)")]
        public bool ShowDistributionBoxes { get; set; }

        [Display(Name = "Show DOL line (orig. consolidation)", Order = 8, GroupName = "10. MMXM phases (consolidation boxes)")]
        public bool ShowDolLine { get; set; }

        [Display(Name = "Show every consolidation (grey)", Description = "Debug view: every detected range, even if it is not part of an MMXM.", Order = 9, GroupName = "10. MMXM phases (consolidation boxes)")]
        public bool ShowAllConsolidations { get; set; }

        [XmlIgnore]
        [Display(Name = "Original consolidation color", Order = 10, GroupName = "10. MMXM phases (consolidation boxes)")]
        public Brush OriginalConsolBrush { get; set; }
        [Browsable(false)]
        public string OriginalConsolBrushSerializable { get { return Serialize.BrushToString(OriginalConsolBrush); } set { OriginalConsolBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Accumulation color", Order = 11, GroupName = "10. MMXM phases (consolidation boxes)")]
        public Brush AccumulationBrush { get; set; }
        [Browsable(false)]
        public string AccumulationBrushSerializable { get { return Serialize.BrushToString(AccumulationBrush); } set { AccumulationBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Distribution color", Order = 12, GroupName = "10. MMXM phases (consolidation boxes)")]
        public Brush DistributionBrush { get; set; }
        [Browsable(false)]
        public string DistributionBrushSerializable { get { return Serialize.BrushToString(DistributionBrush); } set { DistributionBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Plain consolidation color", Order = 13, GroupName = "10. MMXM phases (consolidation boxes)")]
        public Brush ConsolBrush { get; set; }
        [Browsable(false)]
        public string ConsolBrushSerializable { get { return Serialize.BrushToString(ConsolBrush); } set { ConsolBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Phase box opacity %", Order = 14, GroupName = "10. MMXM phases (consolidation boxes)")]
        public int PhaseBoxOpacity { get; set; }

        #endregion
    }
}
