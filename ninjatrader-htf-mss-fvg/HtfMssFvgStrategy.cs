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
#endregion

// =====================================================================================
//  4h MSS -> discount / premium retracement -> 30 / 15 min FVG entry  (NinjaTrader 8)
//
//  BUY : a 4h swing low is swept, then a 4h candle closes above the last 4h swing high
//        (bullish MSS). The 4h leg = MSS low -> leg high. Wait for price to retrace into
//        DISCOUNT of that leg (below 50%), then buy the first bullish 30 min FVG that
//        forms after the retracement. BACKUP: if the 30 min gives no entry (none within N bars,
//        or its order expires / its swing breaks), a 15 min FVG is used instead.
//        Stop below the swing low of that timeframe. TP1 = fixed R (partial, then breakeven),
//        TP2 = the 4h leg high.
//  SELL: exact mirror (4h high swept, close below the last 4h swing low, premium, bearish FVG).
//
//  Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//           then open the NinjaScript Editor and press F5 to compile.
//  Any chart timeframe works: the 4h and the entry timeframe are loaded by the strategy.
// =====================================================================================

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum HmfSizing { RiskBased, FixedContracts }
    public enum HmfFvgEntryLevel { NearEdge, ConsequentEncroachment, FarEdge }

    public class HtfMssFvgStrategy : Strategy
    {
        #region Internal types

        private enum SetupState { WaitDiscount, WaitFvg, Armed, InTrade, Done }

        private class Swing
        {
            public int Bar;          // bar index on the HTF series
            public double Price;
            public DateTime Time;
            public bool Broken;
        }

        private class Sweep           // a 4h swing low (high) taken, waiting for the MSS close
        {
            public bool Active;
            public Swing Level;      // the swing that was swept
            public double Extreme;   // lowest low (highest high) since the sweep
            public int ExtremeBar;   // HTF bar index of the extreme
            public DateTime ExtremeTime;
            public int StartBar;
        }

        private class Fvg
        {
            public int Dir;
            public double Top, Bottom;
            public int Bar;          // middle candle (bar index on its own series)
            public DateTime Time;    // middle candle
            public DateTime FirstTime;   // first candle of the 3-candle pattern
            public bool Valid = true;
        }

        private class Setup
        {
            public int Id, Dir;
            public SetupState State;
            public double Lo, Hi;    // the 4h leg (dealing range)
            public DateTime RangeTime, MssTime;
            public int MssHtfBar;
            public double MssLevel;
            public DateTime MssLevelTime;
            public double SweepPrice;
            public DateTime SweepTime;

            public bool Touched;             // price has reached discount / premium
            public DateTime TouchStart;      // FVGs / swings after this time count (time of the bar before the touch)
            public DateTime TouchTime;
            public double TouchPrice;
            public int MainBarsSinceTouch;   // main-entry-timeframe bars without an entry since the touch
            public bool BackupActive;        // 15 min backup FVGs may be used
            public Fvg EntryFvg;
            public double Entry, Stop, Tp1, Tp2;
            public int Qty, QtyA, QtyB;
            public int ArmedBar, ArmedBip;   // bar index on the series that placed the order
            public bool ArmedBackup;
            public DateTime ArmedTime;
            public bool BeMoved, Counted, FillDrawPending;
            public double CumProfitAtEntry;
            public string SigA, SigB;
        }

        #endregion

        #region Fields

        private const int IdxHtf = 1;
        private int IdxEntry;
        private int IdxBackup = -1;           // 15 min backup entry series (-1 = off)

        private readonly List<Swing> htfHighs = new List<Swing>();
        private readonly List<Swing> htfLows = new List<Swing>();
        private readonly Sweep bullSweep = new Sweep();   // sell-side taken -> waiting for bullish MSS
        private readonly Sweep bearSweep = new Sweep();   // buy-side taken  -> waiting for bearish MSS
        private readonly List<Fvg> fvgs = new List<Fvg>();         // main entry timeframe (30 min)
        private readonly List<Fvg> fvgsBackup = new List<Fvg>();   // backup entry timeframe (15 min)

        private Setup setup;                // the active setup (latest 4h MSS)
        private int setupId;
        private int htfBias;                // +1 after a bullish 4h MSS, -1 after a bearish one
        private int tradesToday;
        private bool wonToday;
        private bool inEntryBar;            // drawing is only done while the entry series is processed
        private Order entryOrderA, entryOrderB;
        private TimeZoneInfo nyTz;
        private string lastReason = "";

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "4h market structure shift (sweep + break), retracement into discount (buy) / premium (sell) of the 4h leg, entry on a 30 / 15 min FVG. Stop below the entry-timeframe swing, TP1 partial at a fixed R, TP2 at the 4h leg high / low.";
                Name = "HtfMssFvgStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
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

                // 1. Timeframes
                HtfMinutes = 240;
                EntryMinutes = 30;
                BackupEntryMinutes = 15;
                HtfSwingStrength = 2;

                // 2. 4h MSS
                MaxBarsSweepToMss = 12;
                SetupMaxHtfBars = 30;

                // 3. Entry
                PdLevelPct = 50;
                RequireFvgInDiscount = true;
                FvgEntryLevel = HmfFvgEntryLevel.ConsequentEncroachment;
                MinFvgTicks = 2;
                EntryExpiryBars = 8;
                BackupWaitBars = 2;
                BackupAfterCancel = true;
                BackupExpiryBars = 8;

                // 4. Risk & targets
                Sizing = HmfSizing.RiskBased;
                MaxRiskDollars = 250;
                MaxContracts = 10;
                Contracts = 2;
                StopBufferTicks = 2;
                MaxStopTicks = 0;
                Tp1R = 2.0;
                Tp1Percent = 50;
                MinRR = 2.0;
                BreakevenOffsetTicks = 1;

                // 5. Time & daily limits (New York time)
                TradeStart = 700;
                TradeEnd = 1200;
                MaxTradesPerDay = 2;
                StopAfterFirstWin = true;
                CloseAtWindowEnd = false;

                // 6. Visuals
                ShowDrawings = true;
                AllowEditDrawings = true;
                ShowStatusBox = true;
                ShowPriceInLabels = true;
                ShowEntryFvgs = true;
                PrintLog = true;
                LabelFont = new SimpleFont("Arial", 11);
                DiscountBrush = Brushes.SeaGreen;
                PremiumBrush = Brushes.IndianRed;
                RangeOpacity = 10;
                MssBrush = Brushes.DarkOrange;
                BullFvgBrush = Brushes.DodgerBlue;
                BearFvgBrush = Brushes.MediumOrchid;
                FvgOpacity = 25;
                EntryBrush = Brushes.DodgerBlue;
                StopBrush = Brushes.Red;
                TargetBrush = Brushes.LimeGreen;
                LabelBrush = Brushes.Gray;
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, HtfMinutes);          // index 1 : 4h
                int next = 2;
                IdxEntry = 0;
                IdxBackup = -1;
                if (EntryMinutes > 0)
                {
                    AddDataSeries(BarsPeriodType.Minute, EntryMinutes);    // index 2 : 30 min main entry
                    IdxEntry = next++;
                }
                if (BackupEntryMinutes > 0 && BackupEntryMinutes != EntryMinutes)
                {
                    AddDataSeries(BarsPeriodType.Minute, BackupEntryMinutes);   // index 3 : 15 min backup entry
                    IdxBackup = next++;
                }
            }
            else if (State == State.DataLoaded)
            {
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch { nyTz = TimeZoneInfo.Local; }
                if (LabelFont == null) LabelFont = new SimpleFont("Arial", 11);
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress == IdxHtf) { ProcessHtf(); return; }
            if (BarsInProgress != IdxEntry && BarsInProgress != IdxBackup) return;

            inEntryBar = true;
            try { ProcessEntryBar(BarsInProgress == IdxBackup); }
            finally { inEntryBar = false; }
        }

        #region 4h: swings, sweep, MSS

        private void ProcessHtf()
        {
            int n = HtfSwingStrength;
            int cb = CurrentBars[IdxHtf];
            if (cb < 2 * n + 2) return;

            // --- confirmed swing n bars ago ---
            double ph = Highs[IdxHtf][n], pl = Lows[IdxHtf][n];
            bool isHigh = true, isLow = true;
            for (int i = 1; i <= n; i++)
            {
                if (!(ph > Highs[IdxHtf][n + i] && ph >= Highs[IdxHtf][n - i])) isHigh = false;
                if (!(pl < Lows[IdxHtf][n + i] && pl <= Lows[IdxHtf][n - i])) isLow = false;
            }
            if (isHigh) AddSwing(htfHighs, cb - n, ph, Times[IdxHtf][n]);
            if (isLow) AddSwing(htfLows, cb - n, pl, Times[IdxHtf][n]);

            double hi = Highs[IdxHtf][0], lo = Lows[IdxHtf][0], c = Closes[IdxHtf][0];
            DateTime t = Times[IdxHtf][0];

            // --- sweeps: a 4h candle trades through the last swing low / high ---
            Swing lastLow = LastUnbroken(htfLows), lastHigh = LastUnbroken(htfHighs);
            TrackSweep(bullSweep, lastLow, lo, true, cb, t);
            TrackSweep(bearSweep, lastHigh, hi, false, cb, t);

            // --- MSS: close beyond the most recent opposite swing, after a sweep ---
            Swing mssHigh = LastUnbroken(htfHighs);
            if (bullSweep.Active && mssHigh != null && c > mssHigh.Price)
            {
                mssHigh.Broken = true;
                NewSetup(1, bullSweep, mssHigh, cb, t);
                bullSweep.Active = false;
            }
            Swing mssLow = LastUnbroken(htfLows);
            if (bearSweep.Active && mssLow != null && c < mssLow.Price)
            {
                mssLow.Broken = true;
                NewSetup(-1, bearSweep, mssLow, cb, t);
                bearSweep.Active = false;
            }
            // swings closed through without a sweep are spent (no MSS from them)
            foreach (Swing s in htfHighs) if (!s.Broken && c > s.Price) s.Broken = true;
            foreach (Swing s in htfLows) if (!s.Broken && c < s.Price) s.Broken = true;

            // --- the active setup: 4h close beyond the leg extreme or too old = done ---
            if (setup != null && setup.State != SetupState.InTrade && setup.State != SetupState.Done)
            {
                if (setup.Dir > 0 ? c < setup.Lo : c > setup.Hi) EndSetup("4h closed beyond the MSS leg low / high");
                else if (cb - setup.MssHtfBar > SetupMaxHtfBars) EndSetup("setup expired (4h bars)");
            }
        }

        private static void AddSwing(List<Swing> list, int bar, double price, DateTime time)
        {
            list.Add(new Swing { Bar = bar, Price = price, Time = time });
            if (list.Count > 200) list.RemoveRange(0, 100);
        }

        private static Swing LastUnbroken(List<Swing> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
                if (!list[i].Broken) return list[i];
            return null;
        }

        // bull = sell-side sweep (low taken) before a bullish MSS; bear = buy-side sweep before a bearish MSS
        private void TrackSweep(Sweep sw, Swing level, double extremePrice, bool bull, int cb, DateTime t)
        {
            if (sw.Active)
            {
                if (bull ? extremePrice < sw.Extreme : extremePrice > sw.Extreme)
                {
                    sw.Extreme = extremePrice;
                    sw.ExtremeBar = cb;
                    sw.ExtremeTime = t;
                }
                if (cb - sw.StartBar > MaxBarsSweepToMss) sw.Active = false;
            }
            if (level != null && (bull ? extremePrice < level.Price : extremePrice > level.Price))
            {
                level.Broken = true;                       // that liquidity is taken
                if (!sw.Active)
                {
                    sw.Active = true;
                    sw.Level = level;
                    sw.StartBar = cb;
                    sw.Extreme = extremePrice;
                    sw.ExtremeBar = cb;
                    sw.ExtremeTime = t;
                }
            }
        }

        private void NewSetup(int dir, Sweep sw, Swing mssSwing, int cb, DateTime t)
        {
            htfBias = dir;
            if (setup != null && setup.State == SetupState.InTrade) return;   // manage the open trade first
            if (setup != null && setup.State != SetupState.Done) EndSetup("new 4h MSS");

            // leg = sweep extreme -> furthest price since then (on 4h)
            int ago = cb - sw.ExtremeBar;
            double far = dir > 0 ? double.MinValue : double.MaxValue;
            for (int i = 0; i <= ago && i <= cb; i++)
                far = dir > 0 ? Math.Max(far, Highs[IdxHtf][i]) : Math.Min(far, Lows[IdxHtf][i]);

            Setup s = new Setup();
            s.Id = ++setupId;
            s.Dir = dir;
            s.State = SetupState.WaitDiscount;
            s.Lo = dir > 0 ? sw.Extreme : far;
            s.Hi = dir > 0 ? far : sw.Extreme;
            s.RangeTime = sw.ExtremeTime;
            s.MssTime = t;
            s.MssHtfBar = cb;
            s.MssLevel = mssSwing.Price;
            s.MssLevelTime = mssSwing.Time;
            s.SweepPrice = sw.Extreme;
            s.SweepTime = sw.ExtremeTime;
            s.SigA = dir > 0 ? "Buy_A" : "Sell_A";
            s.SigB = dir > 0 ? "Buy_B" : "Sell_B";
            setup = s;
            Trace(string.Format("{0} 4h {1} MSS: swept {2}, closed beyond {3}; leg {4} - {5}",
                t, dir > 0 ? "BULLISH" : "BEARISH", F(sw.Level.Price), F(mssSwing.Price), F(s.Lo), F(s.Hi)));

            if (ShowDrawings)
            {
                Brush b = MssBrush;
                DrawLn("mss" + s.Id, s.MssLevelTime, s.MssLevel, t, s.MssLevel, b, DashStyleHelper.Solid, 2);
                DrawLabel("mssT" + s.Id, "4h MSS " + (dir > 0 ? "up" : "down"), s.MssLevelTime, s.MssLevel, b, dir > 0 ? 12 : -12);
                DrawLabel("swpT" + s.Id, "4h sweep", s.SweepTime, s.SweepPrice, b, dir > 0 ? -14 : 14);
            }
        }

        private void EndSetup(string reason)
        {
            if (setup == null) return;
            if (setup.State == SetupState.Armed) CancelEntryOrders();
            Trace(string.Format("{0} setup #{1} ended: {2}", Time[0], setup.Id, reason));
            lastReason = reason;
            setup.State = SetupState.Done;
        }

        #endregion

        #region Entry timeframe

        // runs on the main entry timeframe (30 min) and, if on, the backup entry timeframe (15 min)
        private void ProcessEntryBar(bool backup)
        {
            if (CurrentBar < 5) return;

            if (!backup && BarsArray[IdxEntry].IsFirstBarOfSession)
            {
                tradesToday = 0;
                wonToday = false;
            }

            UpdateFvgs(backup ? fvgsBackup : fvgs);

            Setup s = setup;
            int hhmm = NyHhmm(Time[0]);
            bool inWindow = InWindow(TradeStart, TradeEnd, hhmm);

            if (s != null)
            {
                switch (s.State)
                {
                    case SetupState.InTrade: ManageTrade(s); break;
                    case SetupState.Done: break;
                    default: ProcessSetup(s, inWindow, backup); break;
                }
            }

            if (!backup && CloseAtWindowEnd && !inWindow && Position.MarketPosition != MarketPosition.Flat && s != null)
            {
                if (Position.MarketPosition == MarketPosition.Long) { ExitLong("Window end A", s.SigA); ExitLong("Window end B", s.SigB); }
                else { ExitShort("Window end A", s.SigA); ExitShort("Window end B", s.SigB); }
            }

            if (ShowDrawings)
            {
                if (s != null && s.State != SetupState.Done) DrawRange(s);
                if (!backup) DrawStatus();
            }
        }

        private void UpdateFvgs(List<Fvg> list)
        {
            double minGap = MinFvgTicks * TickSize;
            if (Low[0] - High[2] >= minGap)
                list.Add(new Fvg { Dir = 1, Top = Low[0], Bottom = High[2], Bar = CurrentBar - 1, Time = Time[1], FirstTime = Time[2] });
            if (Low[2] - High[0] >= minGap)
                list.Add(new Fvg { Dir = -1, Top = Low[2], Bottom = High[0], Bar = CurrentBar - 1, Time = Time[1], FirstTime = Time[2] });
            foreach (Fvg f in list)
            {
                if (!f.Valid || f.Bar >= CurrentBar - 1) continue;
                if (f.Dir > 0 ? Close[0] < f.Bottom : Close[0] > f.Top) f.Valid = false;   // closed through = mitigated
            }
            if (list.Count > 400) list.RemoveRange(0, 150);
        }

        // price where discount ends (buys at / below it) or premium starts (sells at / above it)
        private double PdLimit(Setup s)
        {
            double f = PdLevelPct / 100.0;
            return s.Dir > 0 ? s.Lo + (s.Hi - s.Lo) * f : s.Hi - (s.Hi - s.Lo) * f;
        }

        private void ResetTouch(Setup s)
        {
            s.Touched = false;
            s.MainBarsSinceTouch = 0;
            s.BackupActive = false;
            s.EntryFvg = null;
        }

        private void ActivateBackup(Setup s, string why)
        {
            if (IdxBackup < 0 || s.BackupActive) return;
            s.BackupActive = true;
            Trace(string.Format("{0} {1} -> {2} backup FVGs now allowed", Time[0], why, TfName(true)));
        }

        private void ProcessSetup(Setup s, bool inWindow, bool backup)
        {
            int d = s.Dir;
            double far = d > 0 ? High[0] : Low[0];        // in the trade direction
            double near = d > 0 ? Low[0] : High[0];       // against it

            // close beyond the 4h leg low (high) on the main entry timeframe: the shift failed
            if (!backup && (d > 0 ? Close[0] < s.Lo : Close[0] > s.Hi)) { EndSetup("price closed beyond the 4h leg low / high"); return; }

            // a new leg high (low) before the entry: the range grows, wait for a new retracement
            if (d > 0 ? far > s.Hi : far < s.Lo)
            {
                if (d > 0) s.Hi = far; else s.Lo = far;
                if (s.State == SetupState.Armed) { CancelEntryOrders(); Trace(string.Format("{0} new leg extreme before the fill: order cancelled", Time[0])); }
                s.State = SetupState.WaitDiscount;
                ResetTouch(s);
                return;
            }

            double pd = PdLimit(s);

            if (s.State == SetupState.WaitDiscount)
            {
                if (d > 0 ? near <= pd : near >= pd)
                {
                    s.State = SetupState.WaitFvg;
                    s.Touched = true;
                    s.TouchStart = Time[1];
                    s.TouchTime = Time[0];
                    s.TouchPrice = near;
                    s.MainBarsSinceTouch = 0;
                    Trace(string.Format("{0} price reached {1} ({2}% of the 4h leg = {3})", Time[0], d > 0 ? "DISCOUNT" : "PREMIUM", PdLevelPct, F(pd)));
                    if (IdxBackup >= 0 && BackupWaitBars == 0) ActivateBackup(s, "backup set to start at once");
                }
                else return;
            }

            if (s.State == SetupState.Armed) { UpdateArmed(s, inWindow); return; }

            // ----- WaitFvg -----
            // the 15 min backup is used only when the 30 min FVG has not given an entry
            if (!backup)
            {
                s.MainBarsSinceTouch++;
                if (IdxBackup >= 0 && BackupWaitBars > 0 && s.MainBarsSinceTouch > BackupWaitBars)
                    ActivateBackup(s, string.Format("no {0} entry {1} bars after the retracement", TfName(false), BackupWaitBars));
            }
            else if (!s.BackupActive) return;

            if (!inWindow || !CanTakeNewTrade()) return;

            // the newest FVG in the trade direction that formed after the retracement
            List<Fvg> list = backup ? fvgsBackup : fvgs;
            Fvg pick = null;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Fvg f = list[i];
                if (f.Dir != d || !f.Valid || f.Time <= s.TouchStart) continue;
                double e = FvgLevel(f, d);
                if (RequireFvgInDiscount && (d > 0 ? e > pd : e < pd)) continue;
                if (d > 0 ? Close[0] <= e : Close[0] >= e) continue;     // price already at / through it
                pick = f;
                break;
            }
            if (pick == null) return;

            double entry = Instrument.MasterInstrument.RoundToTickSize(FvgLevel(pick, d));
            // stop beyond the swing on this timeframe: the lowest low (highest high) of the retracement,
            // from the discount / premium touch (or the FVG's first candle) up to now
            double swing = d > 0 ? double.MaxValue : double.MinValue;
            for (int ago = 0; ago <= CurrentBar; ago++)
            {
                if (!(Time[ago] > s.TouchStart || Time[ago] >= pick.FirstTime)) break;
                swing = d > 0 ? Math.Min(swing, Low[ago]) : Math.Max(swing, High[ago]);
            }
            double stop = Instrument.MasterInstrument.RoundToTickSize(swing - d * StopBufferTicks * TickSize);
            double tp2 = d > 0 ? s.Hi : s.Lo;
            double risk = d * (entry - stop);

            string why = null;
            if (risk <= TickSize) why = "invalid risk";
            else if (MaxStopTicks > 0 && risk / TickSize > MaxStopTicks) why = "stop too wide";
            else if (SizeFor(entry, stop) < 1) why = string.Format("risk {0:0} $ for 1 contract is above max {1:0} $", RiskPerContract(entry, stop), MaxRiskDollars);
            else if (d * (tp2 - entry) / risk < MinRR - 1e-9) why = "R:R to the 4h leg high / low below minimum";
            if (why != null)
            {
                Trace(string.Format("{0} {1} FVG skipped: {2}", Time[0], TfName(backup), why));
                pick.Valid = false;     // checked once; the next FVG gets its turn
                lastReason = TfName(backup) + " FVG skipped: " + why;
                if (!backup && BackupAfterCancel) ActivateBackup(s, TfName(false) + " FVG skipped");
                return;
            }

            s.EntryFvg = pick;
            s.Entry = entry;
            s.Stop = stop;
            s.Tp2 = Instrument.MasterInstrument.RoundToTickSize(tp2);
            s.Tp1 = Instrument.MasterInstrument.RoundToTickSize(entry + d * Tp1R * risk);
            if (d * (s.Tp1 - s.Tp2) >= 0) s.Tp1 = Instrument.MasterInstrument.RoundToTickSize((entry + s.Tp2) / 2.0);
            s.Qty = SizeFor(entry, stop);
            s.QtyA = SplitA(s.Qty);
            s.QtyB = s.Qty - s.QtyA;
            s.ArmedBar = CurrentBar;
            s.ArmedBip = BarsInProgress;
            s.ArmedBackup = backup;
            s.ArmedTime = Time[0];
            s.State = SetupState.Armed;
            lastReason = backup ? TfName(true) + " backup entry" : "";
            SubmitEntries(s);
            Trace(string.Format("{0} {1} limit {2} x{3} on {4} FVG{5}, SL {6}, TP1 {7}, TP2 {8}", Time[0], d > 0 ? "BUY" : "SELL", F(entry), s.Qty,
                TfName(backup), backup ? " (backup)" : "", F(stop), F(s.Tp1), F(s.Tp2)));
            if (ShowDrawings) DrawEntry(s);
        }

        private void UpdateArmed(Setup s, bool inWindow)
        {
            if (BarsInProgress != s.ArmedBip) return;     // managed on the timeframe that placed the order
            int d = s.Dir;
            bool expired = CurrentBar - s.ArmedBar > (s.ArmedBackup ? BackupExpiryBars : EntryExpiryBars);
            bool swingBroken = d > 0 ? Low[0] <= s.Stop : High[0] >= s.Stop;
            if (expired || swingBroken || !inWindow || !CanTakeNewTrade())
            {
                CancelEntryOrders();
                string why = expired ? "entry expired" : swingBroken ? "swing low / high broken before the fill" : "outside window / daily limit";
                Trace(string.Format("{0} {1} order cancelled: {2}", Time[0], TfName(s.ArmedBackup), why));
                if (ShowDrawings) DrawLabel("xT" + s.Id + "_" + s.ArmedBip + "_" + s.ArmedBar, "cancelled", Time[0], s.Entry, LabelBrush, -d * 14);
                s.State = SetupState.WaitFvg;
                if (swingBroken) s.TouchStart = Time[1];            // only FVGs after the new swing count
                if (s.EntryFvg != null) s.EntryFvg.Valid = false;   // a used FVG is not taken again
                s.EntryFvg = null;
                if (!s.ArmedBackup && BackupAfterCancel && (expired || swingBroken))
                    ActivateBackup(s, TfName(false) + " order did not fill");
                return;
            }
            if (ShowDrawings) DrawEntry(s);
        }

        private double FvgLevel(Fvg f, int d)
        {
            switch (FvgEntryLevel)
            {
                case HmfFvgEntryLevel.NearEdge: return d > 0 ? f.Top : f.Bottom;
                case HmfFvgEntryLevel.FarEdge: return d > 0 ? f.Bottom : f.Top;
                default: return (f.Top + f.Bottom) / 2.0;
            }
        }

        #endregion

        #region Orders and trade management

        private int SizeFor(double entry, double stop)
        {
            if (Sizing == HmfSizing.FixedContracts) return Contracts;
            double perContract = RiskPerContract(entry, stop);
            if (perContract <= 0) return 0;
            return Math.Min(MaxContracts, (int)Math.Floor(MaxRiskDollars / perContract + 1e-9));
        }

        private double RiskPerContract(double entry, double stop)
        {
            return Math.Abs(entry - stop) * Instrument.MasterInstrument.PointValue;
        }

        // TP1 part of a position; at least one contract always runs to TP2
        private int SplitA(int total)
        {
            if (total <= 1 || Tp1Percent <= 0) return 0;
            return Math.Min(total - 1, Math.Max(1, (int)Math.Floor(total * Tp1Percent / 100.0)));
        }

        private void SubmitEntries(Setup s)
        {
            if (s.QtyA > 0)
            {
                SetStopLoss(s.SigA, CalculationMode.Price, s.Stop, false);
                SetProfitTarget(s.SigA, CalculationMode.Price, s.Tp1);
            }
            SetStopLoss(s.SigB, CalculationMode.Price, s.Stop, false);
            SetProfitTarget(s.SigB, CalculationMode.Price, s.Tp2);
            if (s.Dir > 0)
            {
                if (s.QtyA > 0) EnterLongLimit(s.ArmedBip, true, s.QtyA, s.Entry, s.SigA);
                EnterLongLimit(s.ArmedBip, true, s.QtyB, s.Entry, s.SigB);
            }
            else
            {
                if (s.QtyA > 0) EnterShortLimit(s.ArmedBip, true, s.QtyA, s.Entry, s.SigA);
                EnterShortLimit(s.ArmedBip, true, s.QtyB, s.Entry, s.SigB);
            }
        }

        private void ManageTrade(Setup s)
        {
            int d = s.Dir;
            if (s.FillDrawPending)
            {
                s.FillDrawPending = false;
                if (ShowDrawings)
                {
                    double y = d > 0 ? Low[0] - 4 * TickSize : High[0] + 4 * TickSize;
                    DrawingTool a = d > 0
                        ? (DrawingTool)Draw.ArrowUp(this, "fill" + s.Id, false, Time[0], y, EntryBrush)
                        : (DrawingTool)Draw.ArrowDown(this, "fill" + s.Id, false, Time[0], y, EntryBrush);
                    Unlock(a);
                    DrawLabel("fillT" + s.Id, (d > 0 ? "BUY " : "SELL ") + s.Qty + " ct", Time[0], y, EntryBrush, -d * 22);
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
                    DrawLabel("res" + s.Id, (pnl >= 0 ? "+" : "") + pnl.ToString("0.00"), Time[0], d > 0 ? High[0] : Low[0], pnl >= 0 ? TargetBrush : StopBrush, d * 16);
                }
                Trace(string.Format("{0} trade closed: {1:0.00}", Time[0], pnl));
                lastReason = "trade closed";
                s.State = SetupState.Done;         // one trade per 4h MSS
                return;
            }

            // TP1 traded: runner stop to breakeven
            if (!s.BeMoved && s.QtyA > 0 && (d > 0 ? High[0] >= s.Tp1 : Low[0] <= s.Tp1))
            {
                double be = Instrument.MasterInstrument.RoundToTickSize(Position.AveragePrice + d * BreakevenOffsetTicks * TickSize);
                SetStopLoss(s.SigB, CalculationMode.Price, be, false);
                s.BeMoved = true;
                s.Stop = be;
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

        private bool CanTakeNewTrade()
        {
            if (tradesToday >= MaxTradesPerDay) return false;
            if (StopAfterFirstWin && wonToday) return false;
            return true;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (order.Name == "Buy_A" || order.Name == "Sell_A") entryOrderA = order;
            else if (order.Name == "Buy_B" || order.Name == "Sell_B") entryOrderB = order;

            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                if (order == entryOrderA && filled == 0) entryOrderA = null;
                if (order == entryOrderB && filled == 0) entryOrderB = null;
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null || setup == null) return;
            string n = execution.Order.Name;
            if (n != setup.SigA && n != setup.SigB) return;
            if (setup.State == SetupState.Armed)
            {
                setup.State = SetupState.InTrade;
                setup.FillDrawPending = true;
                if (!setup.Counted)
                {
                    setup.Counted = true;
                    tradesToday++;
                    setup.CumProfitAtEntry = SystemPerformance.AllTrades.TradesPerformance.Currency.CumProfit;
                }
            }
        }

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

        private string F(double price) { return Instrument.MasterInstrument.FormatPrice(price); }
        private string Px(double price) { return ShowPriceInLabels ? " @ " + F(price) : ""; }

        private void Trace(string msg)
        {
            if (PrintLog) Print(msg);
        }

        #endregion

        #region Drawing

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

        private void DrawLabel(string tag, string text, DateTime time, double y, Brush brush, int yPixelOffset)
        {
            Unlock(Draw.Text(this, tag, false, text, time, y, yPixelOffset, brush, LabelFont,
                System.Windows.TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0));
        }

        // the 4h leg split at the premium / discount level
        private void DrawRange(Setup s)
        {
            string id = s.Id.ToString();
            double pd = PdLimit(s);
            bool buy = s.Dir > 0;
            DrawBox("rgP" + id, s.RangeTime, s.Hi, Time[0], pd, buy ? PremiumBrush : PremiumBrush, RangeOpacity);
            DrawBox("rgD" + id, s.RangeTime, pd, Time[0], s.Lo, DiscountBrush, RangeOpacity);
            DrawLn("eq" + id, s.RangeTime, pd, Time[0], pd, LabelBrush, DashStyleHelper.Dash, 1);
            DrawLabel("eqT" + id, "4h " + PdLevelPct.ToString("0") + "% (" + (buy ? "buy below" : "sell above") + ")" + Px(pd), s.RangeTime, pd, LabelBrush, buy ? -10 : 10);
            DrawLabel("hiT" + id, buy ? "4h leg high = TP2" : "4h leg high", s.RangeTime, s.Hi, buy ? TargetBrush : LabelBrush, 12);
            DrawLabel("loT" + id, buy ? "4h leg low" : "4h leg low = TP2", s.RangeTime, s.Lo, buy ? LabelBrush : TargetBrush, -12);
            if (s.Touched && s.State != SetupState.WaitDiscount)
                DrawLabel("tch" + id + "_" + s.TouchTime.Ticks, buy ? "in discount" : "in premium", s.TouchTime, s.TouchPrice, buy ? DiscountBrush : PremiumBrush, buy ? -14 : 14);
        }

        private void DrawEntry(Setup s)
        {
            int d = s.Dir;
            string id = s.Id.ToString() + "_" + s.ArmedBip + "_" + s.ArmedBar;
            string tf = TfName(s.ArmedBackup) + (s.ArmedBackup ? " backup" : "");
            if (ShowEntryFvgs && s.EntryFvg != null)
            {
                Brush fb = d > 0 ? BullFvgBrush : BearFvgBrush;
                DrawBox("fvg" + id, s.EntryFvg.Time, s.EntryFvg.Top, Time[0], s.EntryFvg.Bottom, fb, FvgOpacity);
                DrawLabel("fvgT" + id, tf + " FVG", s.EntryFvg.Time, d > 0 ? s.EntryFvg.Top : s.EntryFvg.Bottom, fb, d > 0 ? 12 : -12);
            }
            DateTime t0 = s.ArmedTime, t1 = Time[0];
            DrawLn("en" + id, t0, s.Entry, t1, s.Entry, EntryBrush, DashStyleHelper.Solid, 2);
            DrawLn("sl" + id, t0, s.Stop, t1, s.Stop, StopBrush, DashStyleHelper.Solid, 2);
            DrawLn("tp2" + id, t0, s.Tp2, t1, s.Tp2, TargetBrush, DashStyleHelper.Solid, 2);
            string size = string.Format(" | {0} ct, risk ${1:0}", s.Qty, RiskPerContract(s.Entry, s.Stop) * s.Qty);
            DrawLabel("enT" + id, "ENTRY " + tf + " FVG" + Px(s.Entry) + (s.State == SetupState.Armed ? size : ""), t1, s.Entry, EntryBrush, 0);
            DrawLabel("slT" + id, (s.BeMoved ? "SL (BE)" : "SL swing") + Px(s.Stop), t1, s.Stop, StopBrush, 0);
            DrawLabel("tp2T" + id, "TP2 4h leg" + Px(s.Tp2), t1, s.Tp2, TargetBrush, 0);
            if (s.QtyA > 0)
            {
                DrawLn("tp1" + id, t0, s.Tp1, t1, s.Tp1, TargetBrush, DashStyleHelper.Dash, 1);
                DrawLabel("tp1T" + id, "TP1 " + Tp1R.ToString("0.#") + "R" + Px(s.Tp1), t1, s.Tp1, TargetBrush, 0);
            }
        }

        private string TfName(bool backup)
        {
            int m = backup ? BackupEntryMinutes : EntryMinutes;
            if (m <= 0) return "chart";
            return m % 60 == 0 ? (m / 60) + "h" : m + "m";
        }

        private void DrawStatus()
        {
            if (!ShowStatusBox) return;
            if (State != State.Realtime && CurrentBars[IdxEntry] < BarsArray[IdxEntry].Count - 2) return;
            string bias = htfBias > 0 ? "BULLISH (buys)" : htfBias < 0 ? "BEARISH (sells)" : "none yet";
            string st = setup == null ? "waiting for a 4h MSS" : setup.State.ToString();
            string size = Sizing == HmfSizing.RiskBased ? string.Format("max ${0:0} risk, up to {1} ct", MaxRiskDollars, MaxContracts) : Contracts + " ct (fixed)";
            string tfs = TfName(false) + (IdxBackup >= 0 ? " (backup " + TfName(true) + (setup != null && setup.BackupActive && setup.State != SetupState.Done ? " ON" : "") + ")" : "");
            string txt = string.Format("4h MSS + {0} FVG | 4h bias: {1}\nSetup: {2}{3}\nSize: {4} | trades today: {5}/{6}{7}",
                tfs, bias, st, string.IsNullOrEmpty(lastReason) ? "" : " (" + lastReason + ")",
                size, tradesToday, MaxTradesPerDay, wonToday && StopAfterFirstWin ? " (done - won)" : "");
            Draw.TextFixed(this, "hmfStatus", txt, TextPosition.TopLeft);
        }

        #endregion

        #region Properties

        // ---------- 1. Timeframes ----------
        [NinjaScriptProperty]
        [Range(1, 1440)]
        [Display(Name = "HTF minutes (MSS)", Description = "Timeframe of the market structure shift. 240 = 4h.", Order = 1, GroupName = "1. Timeframes")]
        public int HtfMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 240)]
        [Display(Name = "Entry timeframe (minutes)", Description = "Timeframe of the entry FVG and the stop swing: 30 or 15 (or any). 0 = the chart's own timeframe.", Order = 2, GroupName = "1. Timeframes")]
        public int EntryMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(0, 240)]
        [Display(Name = "Backup entry timeframe (minutes)", Description = "Used only when the main entry timeframe gives no entry (see the Backup settings in 3. Entry). 15 = 15 min. 0 = no backup.", Order = 3, GroupName = "1. Timeframes")]
        public int BackupEntryMinutes { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "HTF swing strength", Description = "4h bars on each side that confirm a swing high / low.", Order = 4, GroupName = "1. Timeframes")]
        public int HtfSwingStrength { get; set; }

        // ---------- 2. 4h MSS ----------
        [NinjaScriptProperty]
        [Range(1, 200)]
        [Display(Name = "Max 4h bars sweep -> MSS", Description = "After a 4h swing low (high) is swept, the 4h close above the last swing high (below the last swing low) must come within this many 4h bars.", Order = 1, GroupName = "2. 4h MSS")]
        public int MaxBarsSweepToMss { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Setup valid for (4h bars)", Description = "A 4h MSS without an entry expires after this many 4h bars (30 = about 5 trading days).", Order = 2, GroupName = "2. 4h MSS")]
        public int SetupMaxHtfBars { get; set; }

        // ---------- 3. Entry ----------
        [NinjaScriptProperty]
        [Range(1, 100)]
        [Display(Name = "Discount / premium level (%)", Description = "50 = equilibrium of the 4h leg. Buys wait for price at or below this level of the leg, sells at or above it. Lower = deeper retracement (e.g. 38).", Order = 1, GroupName = "3. Entry")]
        public double PdLevelPct { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry FVG must be in discount / premium", Description = "On: the limit price in the FVG must itself be in discount (buys) / premium (sells). Off: any FVG that forms after the retracement.", Order = 2, GroupName = "3. Entry")]
        public bool RequireFvgInDiscount { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "FVG entry level", Description = "NearEdge = first touch, ConsequentEncroachment = 50% of the FVG, FarEdge = deepest.", Order = 3, GroupName = "3. Entry")]
        public HmfFvgEntryLevel FvgEntryLevel { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Min FVG size (ticks)", Order = 4, GroupName = "3. Entry")]
        public int MinFvgTicks { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Entry order expiry (bars)", Description = "Entry-timeframe bars a limit order waits before it is cancelled (8 x 30 min = 4 hours). The setup then looks for the next FVG.", Order = 5, GroupName = "3. Entry")]
        public int EntryExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Range(0, 500)]
        [Display(Name = "Backup after (main bars)", Description = "If no main-timeframe (30 min) FVG has given an entry this many 30 min bars after price reached discount / premium, 15 min FVGs are also used. 0 = 15 min FVGs count at once (30 min still preferred on the same bar).", Order = 6, GroupName = "3. Entry")]
        public int BackupWaitBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Backup after a failed 30 min order", Description = "Also switch to 15 min FVGs when a 30 min entry order expires, its swing breaks before the fill, or its FVG is skipped (risk / R:R).", Order = 7, GroupName = "3. Entry")]
        public bool BackupAfterCancel { get; set; }

        [NinjaScriptProperty]
        [Range(1, 500)]
        [Display(Name = "Backup order expiry (bars)", Description = "Backup-timeframe bars a 15 min limit order waits before it is cancelled (8 x 15 min = 2 hours).", Order = 8, GroupName = "3. Entry")]
        public int BackupExpiryBars { get; set; }

        // ---------- 4. Risk & targets ----------
        [NinjaScriptProperty]
        [Display(Name = "Position sizing", Description = "RiskBased = as many contracts as fit in Max $ risk per trade (stop distance x point value), up to Max contracts; skipped if 1 contract risks more. FixedContracts = always Contracts.", Order = 1, GroupName = "4. Risk & targets")]
        public HmfSizing Sizing { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Max $ risk per trade", Description = "RiskBased sizing: the most the whole trade may lose at the stop (commission and slippage not included).", Order = 2, GroupName = "4. Risk & targets")]
        public double MaxRiskDollars { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Max contracts", Order = 3, GroupName = "4. Risk & targets")]
        public int MaxContracts { get; set; }

        [NinjaScriptProperty]
        [Range(1, 1000)]
        [Display(Name = "Contracts (fixed sizing)", Order = 4, GroupName = "4. Risk & targets")]
        public int Contracts { get; set; }

        [NinjaScriptProperty]
        [Range(0, 1000)]
        [Display(Name = "Stop buffer beyond swing (ticks)", Description = "Stop = the entry-timeframe swing low (high) of the retracement, minus (plus) this buffer.", Order = 5, GroupName = "4. Risk & targets")]
        public int StopBufferTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100000)]
        [Display(Name = "Max stop (ticks, 0 = off)", Order = 6, GroupName = "4. Risk & targets")]
        public int MaxStopTicks { get; set; }

        [NinjaScriptProperty]
        [Range(0.1, 50)]
        [Display(Name = "TP1 (R multiple)", Description = "Partial target at this many R. If it would be beyond TP2, it is set halfway to TP2.", Order = 7, GroupName = "4. Risk & targets")]
        public double Tp1R { get; set; }

        [NinjaScriptProperty]
        [Range(0, 100)]
        [Display(Name = "TP1 partial %", Description = "Share of contracts closed at TP1. With 1 contract everything runs to TP2.", Order = 8, GroupName = "4. Risk & targets")]
        public int Tp1Percent { get; set; }

        [NinjaScriptProperty]
        [Range(0, 50)]
        [Display(Name = "Min R:R to TP2 (4h leg)", Description = "The 4h leg high (buys) / low (sells) must be at least this many R from the entry.", Order = 9, GroupName = "4. Risk & targets")]
        public double MinRR { get; set; }

        [NinjaScriptProperty]
        [Range(-100, 100)]
        [Display(Name = "Breakeven offset (ticks)", Description = "After TP1, the runner's stop moves to entry + this many ticks.", Order = 10, GroupName = "4. Risk & targets")]
        public int BreakevenOffsetTicks { get; set; }

        // ---------- 5. Time & daily limits ----------
        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trade window start (NY, HHmm)", Order = 1, GroupName = "5. Time & daily limits")]
        public int TradeStart { get; set; }

        [NinjaScriptProperty]
        [Range(0, 2359)]
        [Display(Name = "Trade window end (NY, HHmm)", Description = "Entry orders are only placed / kept inside the window.", Order = 2, GroupName = "5. Time & daily limits")]
        public int TradeEnd { get; set; }

        [NinjaScriptProperty]
        [Range(1, 50)]
        [Display(Name = "Max trades per day", Order = 3, GroupName = "5. Time & daily limits")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop after first win", Order = 4, GroupName = "5. Time & daily limits")]
        public bool StopAfterFirstWin { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close open trade at window end", Order = 5, GroupName = "5. Time & daily limits")]
        public bool CloseAtWindowEnd { get; set; }

        // ---------- 6. Visuals ----------
        [Display(Name = "Show drawings", Order = 1, GroupName = "6. Visuals")]
        public bool ShowDrawings { get; set; }

        [Display(Name = "Allow editing drawings", Description = "Drawings are unlocked so you can move / resize / recolour them.", Order = 2, GroupName = "6. Visuals")]
        public bool AllowEditDrawings { get; set; }

        [Display(Name = "Show status box", Order = 3, GroupName = "6. Visuals")]
        public bool ShowStatusBox { get; set; }

        [Display(Name = "Show prices in labels", Order = 4, GroupName = "6. Visuals")]
        public bool ShowPriceInLabels { get; set; }

        [Display(Name = "Show entry FVG box", Order = 5, GroupName = "6. Visuals")]
        public bool ShowEntryFvgs { get; set; }

        [Display(Name = "Print log (Output window)", Description = "Writes each 4h MSS, retracement, order, skip reason and result to the NinjaScript Output window.", Order = 18, GroupName = "6. Visuals")]
        public bool PrintLog { get; set; }

        [Display(Name = "Label font", Order = 6, GroupName = "6. Visuals")]
        public SimpleFont LabelFont { get; set; }

        [XmlIgnore]
        [Display(Name = "Discount color", Order = 7, GroupName = "6. Visuals")]
        public Brush DiscountBrush { get; set; }
        [Browsable(false)]
        public string DiscountBrushSerializable { get { return Serialize.BrushToString(DiscountBrush); } set { DiscountBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Premium color", Order = 8, GroupName = "6. Visuals")]
        public Brush PremiumBrush { get; set; }
        [Browsable(false)]
        public string PremiumBrushSerializable { get { return Serialize.BrushToString(PremiumBrush); } set { PremiumBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Range box opacity %", Order = 9, GroupName = "6. Visuals")]
        public int RangeOpacity { get; set; }

        [XmlIgnore]
        [Display(Name = "4h MSS color", Order = 10, GroupName = "6. Visuals")]
        public Brush MssBrush { get; set; }
        [Browsable(false)]
        public string MssBrushSerializable { get { return Serialize.BrushToString(MssBrush); } set { MssBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bullish FVG color", Order = 11, GroupName = "6. Visuals")]
        public Brush BullFvgBrush { get; set; }
        [Browsable(false)]
        public string BullFvgBrushSerializable { get { return Serialize.BrushToString(BullFvgBrush); } set { BullFvgBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bearish FVG color", Order = 12, GroupName = "6. Visuals")]
        public Brush BearFvgBrush { get; set; }
        [Browsable(false)]
        public string BearFvgBrushSerializable { get { return Serialize.BrushToString(BearFvgBrush); } set { BearFvgBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "FVG box opacity %", Order = 13, GroupName = "6. Visuals")]
        public int FvgOpacity { get; set; }

        [XmlIgnore]
        [Display(Name = "Entry color", Order = 14, GroupName = "6. Visuals")]
        public Brush EntryBrush { get; set; }
        [Browsable(false)]
        public string EntryBrushSerializable { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Stop color", Order = 15, GroupName = "6. Visuals")]
        public Brush StopBrush { get; set; }
        [Browsable(false)]
        public string StopBrushSerializable { get { return Serialize.BrushToString(StopBrush); } set { StopBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Target color", Order = 16, GroupName = "6. Visuals")]
        public Brush TargetBrush { get; set; }
        [Browsable(false)]
        public string TargetBrushSerializable { get { return Serialize.BrushToString(TargetBrush); } set { TargetBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Label color", Order = 17, GroupName = "6. Visuals")]
        public Brush LabelBrush { get; set; }
        [Browsable(false)]
        public string LabelBrushSerializable { get { return Serialize.BrushToString(LabelBrush); } set { LabelBrush = Serialize.StringToBrush(value); } }

        #endregion
    }
}
