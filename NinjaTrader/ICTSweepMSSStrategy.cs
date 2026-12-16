// ════════════════════════════════════════════════════════════════════════════════
//  ICT Liquidity Sweep → MSS → FVG / Order Block / Breaker Block  —  XAUUSD · MGC
//  NinjaTrader 8 strategy (NinjaScript, C#)
//
//  Chart     : 5 minute
//  Sessions  : Asia + New York only (1 trade per session, max 2 trades per day)
//  FVGs      : only 2 per session — first FVG after the session LOW (buys) / HIGH (sells)
//  Breaker   : continuous same-colour candles, body to body, inside the session
//  Entry     : Limit at the breaker body if present, else midpoint of that session FVG
//  BSL / SSL : major swings only (internal swings are not drawn)
//  Stop      : Sweep swing low / high, capped at 15 points
//  Target    : 15 points  •  optional breakeven after +10 points
//
//  Install   : copy this file to  Documents\NinjaTrader 8\bin\Custom\Strategies\
//              then NinjaScript Editor → Compile (F5).
// ════════════════════════════════════════════════════════════════════════════════
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

public enum ICTProfile      { Auto, XAUUSD, MGC }
public enum ICTRiskMode     { Points, Currency }
public enum ICTBreakerMode  { ContinuousCandlesBodyToBody, ContinuousSkipInsideCandles, LastCandleOnly }
public enum ICTBreakerEntry { BodyEdge, BodyMidpoint }
public enum ICTEntryMode    { IFVGThenBreakerThenSessionFVG, BreakerThenSessionFVG, SessionFVG }
public enum ICTIfvgEntry    { Edge, Midpoint }
public enum ICTSweptLines   { StopAtSweep, KeepExtending, Delete }
public enum ICTSweepSource  { AnySwing, MajorOnly }
public enum ICTBiasRule     { LastClosedCandleVsEma, CurrentPriceVsEma }

namespace NinjaTrader.NinjaScript.Strategies
{
    public class ICTSweepMSSStrategy : Strategy
    {
        #region Internal types
        private class Liq  { public double Price; public int StartBar; public string Tag; }
        private class Piv  { public double Price; public int Bar; }
        private class Side { public int State; public double Ext; public int ExtBar; public double Mss; public int MssBar, MssPiv; }
        private class Gap  { public double Top, Bot; public int Left; public int FailBar = -1; }
        private class Zone { public double Top = double.NaN, Bot = double.NaN; public int Left; public bool Ok; public string Tag = ""; }

        private class Plan
        {
            public int    Id, Dir, Bar, Sess, FillBar;
            public double Entry, Sl, Tp, FillPrice;
            public string Src = "";
            public bool   Filled, Be, Cancelling, Done;
            public string Result = "";
            public bool   HasO;
            public double OTop, OBot;
            public int    OBar;
        }
        #endregion

        #region Fields
        private const string L_ID = "ICT Long";
        private const string S_ID = "ICT Short";

        private readonly List<Liq> bsl = new List<Liq>();
        private readonly List<Liq> ssl = new List<Liq>();
        // hidden liquidity (not drawn): any swing high / low + previous day high / low
        private readonly List<double> hBsl = new List<double>(), hSsl = new List<double>();
        private double dHi = double.NaN, dLo = double.NaN;
        private readonly List<Piv> iHi = new List<Piv>();
        private readonly List<Piv> iLo = new List<Piv>();
        private Side  bull = new Side();
        private Side  bear = new Side();
        private Plan  pend;
        private Order entryOrder;
        private int   tagSeq, alertSeq;

        private TimeZoneInfo sessTz;
        private SimpleFont   font;

        // session tracking
        private int      prevSess, sessStartBar = -1, sHiBar, sLoBar, curSess;
        private Zone     botF = new Zone(), topF = new Zone(), botB = new Zone(), topB = new Zone();
        // IFVG: an FVG that FAILED (a candle closed through it) and then an MSS formed the other way.
        //   Bull IFVG = failed bearish FVG + bullish MSS  ·  Bear IFVG = failed bullish FVG + bearish MSS
        private Zone     botI = new Zone(), topI = new Zone();
        private readonly List<Gap> bearGaps = new List<Gap>(), bullGaps = new List<Gap>();
        private double   sHi, sLo;
        private string   sBoxTag = "";
        private DateTime curDay = DateTime.MinValue;
        private int      bias;                      // 1 bullish, -1 bearish, 0 neutral / not ready
        private int      tradesToday, lossesToday;
        private bool     asiaDone, nyDone;

        // resolved instrument profile
        private bool        useM;
        private double      PT, MAXSL, TPD, BED, maxRisk, maxSLPts, tpPts, bePts, lots;
        private ICTRiskMode riskMd;
        private int         qty;

        // colours
        private readonly Brush asiaBr  = Brushes.MediumPurple;
        private readonly Brush nyBr    = Brushes.Teal;
        private readonly Brush bslBr   = Brushes.DarkOrange;
        private readonly Brush sslBr   = Brushes.DeepSkyBlue;
        private readonly Brush mssBr   = Brushes.DeepPink;
        private readonly Brush bullFvgBr = Brushes.MediumSeaGreen;
        private readonly Brush bearFvgBr = Brushes.IndianRed;
        private readonly Brush bullBBBr  = Brushes.Goldenrod;
        private readonly Brush bearBBBr  = Brushes.MediumSlateBlue;
        private readonly Brush bullIfBr  = Brushes.YellowGreen;
        private readonly Brush bearIfBr  = Brushes.HotPink;
        private readonly Brush obBr      = Brushes.DodgerBlue;
        private readonly Brush entBr   = Brushes.RoyalBlue;
        private readonly Brush tpBr    = Brushes.LimeGreen;
        private readonly Brush slBr    = Brushes.Red;
        private readonly Brush greyBr  = Brushes.Gray;
        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description                  = "ICT liquidity sweep + MSS + FVG / OB / breaker block. Asia & New York sessions. XAUUSD and MGC.";
                Name                         = "ICTSweepMSSStrategy";
                Calculate                    = Calculate.OnBarClose;
                EntriesPerDirection          = 1;
                EntryHandling                = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = false;
                IsFillLimitOnTouch           = false;
                MaximumBarsLookBack          = MaximumBarsLookBack.TwoHundredFiftySix;
                OrderFillResolution          = OrderFillResolution.Standard;
                Slippage                     = 0;
                StartBehavior                = StartBehavior.WaitUntilFlat;
                TimeInForce                  = TimeInForce.Gtc;
                TraceOrders                  = false;
                RealtimeErrorHandling        = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling           = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade          = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                // 1) Instrument
                Profile = ICTProfile.Auto;

                // 2) XAUUSD
                XauPointSize   = 1.0;
                XauMaxSL       = 15;
                XauTP          = 15;
                XauBE          = 10;
                XauRiskMode    = ICTRiskMode.Points;
                XauMaxRisk     = 150;
                XauLots        = 1;
                XauUnitsPerLot = 100;

                // 3) MGC
                MgcPointSize   = 1.0;
                MgcMaxSL       = 15;
                MgcTP          = 15;
                MgcBE          = 10;
                MgcRiskMode    = ICTRiskMode.Currency;
                MgcMaxRisk     = 150;
                MgcContracts   = 1;

                // 4) Sessions
                SessionTimeZone = "Eastern Standard Time";
                UseAsia         = true;
                AsiaStart       = 2000;
                AsiaEnd         = 0;
                UseNY           = true;
                NYStart         = 700;
                NYEnd           = 1100;
                DayResetHour    = 18;

                // 5) Setup
                LiqLen               = 20;
                UseSessionLiquidity  = true;
                MaxLiqLines          = 4;
                SweepInSession       = true;
                SweepSource          = ICTSweepSource.AnySwing;
                UseBias              = true;
                UseDisplacement      = true;
                DispMinBodyPts       = 3.0;
                DispMinBodyPct       = 50;
                UseLossLimit         = true;
                MaxLossesPerDay      = 1;
                BiasMinutes          = 60;
                BiasEmaLength        = 14;
                BiasRule             = ICTBiasRule.LastClosedCandleVsEma;
                AddPlot(new Stroke(Brushes.Gold, 2), PlotStyle.Line, "BiasEMA");
                SwingLen             = 3;
                MssLen               = 2;
                MssWindow            = 20;
                FvgGrace             = 2;
                RequireFVG           = true;
                RequireOBorBB        = true;
                BreakerLookback      = 30;
                BuyBreakerMode       = ICTBreakerMode.ContinuousCandlesBodyToBody;
                SellBreakerMode      = ICTBreakerMode.ContinuousCandlesBodyToBody;
                BreakerEntryLevel    = ICTBreakerEntry.BodyEdge;
                EntryMode            = ICTEntryMode.IFVGThenBreakerThenSessionFVG;
                IfvgEntryLevel       = ICTIfvgEntry.Edge;
                SlBufferPts          = 0;
                PendingExpiryBars    = 24;
                CancelIfTPFirst      = true;

                // 6) Trade management
                MaxTradesPerDay   = 2;
                OnePerSession     = true;
                UseBreakeven      = true;
                CloseAtSessionEnd = false;

                // 7) Visuals
                ShowSessions   = true;
                ShowLiquidity  = true;
                ShowLiqText    = true;
                SweptLines     = ICTSweptLines.StopAtSweep;
                ShowMSS        = true;
                ShowZones      = true;
                ShowSessionFVG = true;
                ShowBreakers   = true;
                ShowIFVG       = true;
                ShowLevels     = true;
                KeepCancelled  = false;
                ShowDashboard  = true;

                // 8) Alerts
                AlertPlaced  = true;
                AlertEntry   = true;
                AlertTP      = true;
                AlertSL      = true;
                AlertBE      = true;
                AlertCancel  = false;
                AlertSound   = true;
                ShareService = "";
            }
            else if (State == State.Configure)
            {
                AddDataSeries(BarsPeriodType.Minute, BiasMinutes);     // 1h series for the EMA bias
            }
            else if (State == State.DataLoaded)
            {
                try   { sessTz = TimeZoneInfo.FindSystemTimeZoneById(SessionTimeZone); }
                catch { sessTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                font = new SimpleFont("Arial", 11);
                ResolveProfile();
            }
        }

        #region Profile & helpers
        private void ResolveProfile()
        {
            string nm  = Instrument.MasterInstrument.Name.ToUpperInvariant();
            bool isMgc = nm.Contains("MGC");
            useM = Profile == ICTProfile.MGC || (Profile == ICTProfile.Auto && isMgc);

            PT       = useM ? MgcPointSize : XauPointSize;
            maxSLPts = useM ? MgcMaxSL : XauMaxSL;
            tpPts    = useM ? MgcTP : XauTP;
            bePts    = useM ? MgcBE : XauBE;
            riskMd   = useM ? MgcRiskMode : XauRiskMode;
            maxRisk  = useM ? MgcMaxRisk : XauMaxRisk;
            lots     = useM ? MgcContracts : XauLots;
            qty      = Math.Max(1, (int)Math.Round(useM ? MgcContracts : XauLots * XauUnitsPerLot));
            MAXSL    = maxSLPts * PT;
            TPD      = tpPts * PT;
            BED      = bePts * PT;
        }

        private double R(double price) { return Instrument.MasterInstrument.RoundToTickSize(price); }
        private string F(double price) { return Instrument.MasterInstrument.FormatPrice(price); }
        private string N(double v)     { return v.ToString("0.##"); }

        private DateTime ToSessTz(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(t, Core.Globals.GeneralOptions.TimeZoneInfo, sessTz);
        }

        // NinjaTrader time stamps are bar CLOSE times → derive the bar's open time
        private DateTime BarOpen()
        {
            if (BarsPeriod.BarsPeriodType == BarsPeriodType.Minute)
                return Time[0].AddMinutes(-BarsPeriod.Value);
            return CurrentBar > 0 ? Time[1] : Time[0];
        }

        private static bool InSess(int startHHMM, int endHHMM, DateTime t)
        {
            int st = (startHHMM / 100) * 60 + startHHMM % 100;
            int en = (endHHMM / 100) * 60 + endHHMM % 100;
            int m  = t.Hour * 60 + t.Minute;
            return st < en ? (m >= st && m < en) : (m >= st || m < en);
        }

        private int SessIdAt(DateTime t)
        {
            if (UseAsia && InSess(AsiaStart, AsiaEnd, t)) return 1;
            if (UseNY && InSess(NYStart, NYEnd, t)) return 2;
            return 0;
        }

        private static string SessName(int id) { return id == 1 ? "Asia" : id == 2 ? "New York" : "Out of session"; }
        private Brush SessBrush(int id)       { return id == 1 ? asiaBr : nyBr; }

        private bool IsPivotHigh(int len)
        {
            double c = High[len];
            for (int i = 0; i < len; i++)            if (High[i] >= c) return false;
            for (int i = len + 1; i <= 2 * len; i++) if (High[i] > c)  return false;
            return true;
        }

        private bool IsPivotLow(int len)
        {
            double c = Low[len];
            for (int i = 0; i < len; i++)            if (Low[i] <= c) return false;
            for (int i = len + 1; i <= 2 * len; i++) if (Low[i] < c)  return false;
            return true;
        }
        #endregion

        #region Alerts
        private void Notify(bool enabled, string evt, Plan p, double price)
        {
            if (!enabled || p == null || State != State.Realtime) return;
            string side = p.Dir == 1 ? "BUY" : "SELL";
            string msg  = Instrument.FullName + " " + side + " — " + evt + " @ " + F(price)
                        + "  |  Entry " + F(p.Entry) + "  SL " + F(p.Sl) + "  TP " + F(p.Tp);
            string sound = AlertSound ? NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert2.wav" : "";
            Alert("ICT" + (++alertSeq), Priority.High, msg, sound, 0, Brushes.Black, Brushes.White);
            Print(Time[0] + "  " + msg);
            if (!string.IsNullOrWhiteSpace(ShareService))
                Share(ShareService, msg);
        }
        #endregion

        #region Liquidity
        private void DrawLiq(Liq q, bool isBsl)
        {
            if (!ShowLiquidity) return;
            int ago = CurrentBar - q.StartBar;
            if (ago < 1) ago = 1;
            Brush b = isBsl ? bslBr : sslBr;
            Draw.Ray(this, q.Tag, false, ago, q.Price, ago - 1, q.Price, b, DashStyleHelper.Solid, 1);
            if (ShowLiqText)
                Draw.Text(this, q.Tag + "t", false, isBsl ? "BSL" : "SSL", ago, q.Price, isBsl ? 8 : -8,
                          b, font, TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void AddLiq(List<Liq> arr, bool isBsl, double price, int startBar)
        {
            Liq q = new Liq { Price = price, StartBar = startBar, Tag = (isBsl ? "BSL" : "SSL") + (++tagSeq) };
            DrawLiq(q, isBsl);
            arr.Add(q);
            if (arr.Count > MaxLiqLines)
            {
                Liq o = arr[0];
                arr.RemoveAt(0);
                RemoveDrawObject(o.Tag);
                RemoveDrawObject(o.Tag + "t");
            }
        }

        // Displacement: strong candle in the trade direction (big body, small wicks)
        private bool DispOk(int dir)
        {
            if (!UseDisplacement) return true;
            double body = Math.Abs(Close[0] - Open[0]), rng = High[0] - Low[0];
            bool dirOk = dir == 1 ? Close[0] > Open[0] : Close[0] < Open[0];
            return dirOk && body >= DispMinBodyPts * PT && (rng <= 0 || body >= rng * DispMinBodyPct / 100.0);
        }

        private static void AddHid(List<double> arr, double price)
        {
            arr.Add(price);
            if (arr.Count > 50) arr.RemoveAt(0);
        }

        private bool CheckHidden(List<double> arr, bool isBsl)
        {
            bool hit = false;
            for (int i = arr.Count - 1; i >= 0; i--)
                if (isBsl ? High[0] > arr[i] : Low[0] < arr[i]) { hit = true; arr.RemoveAt(i); }
            return hit;
        }

        private bool CheckSweep(List<Liq> arr, bool isBsl)
        {
            bool hit = false;
            for (int i = arr.Count - 1; i >= 0; i--)
            {
                Liq q = arr[i];
                if (isBsl ? High[0] > q.Price : Low[0] < q.Price)
                {
                    hit = true;
                    if (SweptLines == ICTSweptLines.Delete)
                    {
                        RemoveDrawObject(q.Tag);
                        RemoveDrawObject(q.Tag + "t");
                    }
                    else if (SweptLines == ICTSweptLines.StopAtSweep && ShowLiquidity)
                    {
                        RemoveDrawObject(q.Tag);
                        Draw.Line(this, q.Tag, false, CurrentBar - q.StartBar, q.Price, 0, q.Price,
                                  isBsl ? bslBr : sslBr, DashStyleHelper.Solid, 1);
                    }
                    arr.RemoveAt(i);
                }
            }
            return hit;
        }

        private static Piv FindMss(List<Piv> arr, int beforeBar, double ext, bool wantHigh)
        {
            for (int i = arr.Count - 1; i >= 0; i--)
            {
                Piv p = arr[i];
                if (p.Bar < beforeBar && (wantHigh ? p.Price > ext : p.Price < ext))
                    return p;
            }
            return null;
        }
        #endregion

        #region Plan drawing
        private void DrawPlan(Plan p, bool grey)
        {
            if (!ShowLevels || p == null) return;
            string id  = "P" + p.Id;
            int    sAg = Math.Max(0, CurrentBar - p.Bar);
            string sd  = p.Dir == 1 ? "BUY" : "SELL";
            Brush  eB  = grey ? greyBr : entBr, tB = grey ? greyBr : tpBr, lB = grey ? greyBr : slBr;

            string eTxt = "   " + sd + " Entry " + F(p.Entry) + "  (" + p.Src + ")" + (p.Result.Length > 0 ? "  →  " + p.Result : "");
            string tTxt = "   TP " + F(p.Tp) + "  (" + N(tpPts) + " pts)";
            string lTxt = "   SL " + F(p.Sl) + "  (" + N(Math.Abs(p.Entry - p.Sl) / PT) + " pts)" + (p.Be ? "  → moved to BE" : "");
            if (grey) eTxt += "  · cancelled";

            Draw.Line(this, id + "E", false, sAg, p.Entry, 0, p.Entry, eB, DashStyleHelper.Solid, 2);
            Draw.Line(this, id + "T", false, sAg, p.Tp,    0, p.Tp,    tB, DashStyleHelper.Solid, 1);
            Draw.Line(this, id + "S", false, sAg, p.Sl,    0, p.Sl,    lB, DashStyleHelper.Solid, 1);
            Draw.Text(this, id + "Et", false, eTxt, 0, p.Entry, 0, eB, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            Draw.Text(this, id + "Tt", false, tTxt, 0, p.Tp,    0, tB, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            Draw.Text(this, id + "St", false, lTxt, 0, p.Sl,    0, lB, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        // Order block of the traded setup — only extended while its session is running
        private void DrawZones(Plan p)
        {
            if (!ShowZones || p == null || !p.HasO) return;
            string id = "P" + p.Id;
            Draw.Rectangle(this, id + "O", false, CurrentBar - p.OBar, p.OTop, 0, p.OBot, obBr, obBr, 12);
            Draw.Text(this, id + "Ot", false, "OB", CurrentBar - p.OBar, (p.OTop + p.OBot) / 2, 0, obBr, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        // ── Session FVGs (bottom / top) and breaker blocks ──
        private Zone NewZone(string kind) { return new Zone { Tag = kind + (++tagSeq) }; }

        private void ResetZone(Zone z)
        {
            if (!string.IsNullOrEmpty(z.Tag))
            {
                RemoveDrawObject(z.Tag);
                RemoveDrawObject(z.Tag + "t");
            }
            z.Top = double.NaN; z.Bot = double.NaN; z.Ok = false;
        }

        private void DrawSessZone(Zone z, Brush b, string txt, bool show)
        {
            if (!show || !z.Ok || string.IsNullOrEmpty(z.Tag)) return;
            Draw.Rectangle(this, z.Tag, false, CurrentBar - z.Left, z.Top, 0, z.Bot, b, b, 18);
            Draw.Text(this, z.Tag + "t", false, txt, CurrentBar - z.Left, (z.Top + z.Bot) / 2, 0, b, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void MarkIfvg(Zone z, List<Gap> gaps, int sweepBar, Brush b)
        {
            for (int i = gaps.Count - 1; i >= 0; i--)
            {
                Gap g = gaps[i];
                if (g.FailBar >= 0 && g.Left + 2 <= sweepBar && g.FailBar >= sweepBar && g.FailBar <= CurrentBar)
                {
                    ResetZone(z);
                    z.Top = g.Top; z.Bot = g.Bot; z.Left = g.Left; z.Ok = true;
                    DrawSessZone(z, b, "IFVG", ShowIFVG);
                    return;
                }
            }
        }

        // Inside candle: its whole range (high and low) sits inside the previous candle's range
        private bool IsInside(int k)            { return High[k] <= High[k + 1] && Low[k] >= Low[k + 1]; }
        private bool IsSameDir(int k, int dir)  { return dir == 1 ? Close[k] > Open[k] : Close[k] < Open[k]; }

        // Breaker candidate before the current bar (the bar that just made the session extreme).
        // Correct breaker (buy): looking back from the session low, the last BULLISH candle that
        //   • is NOT an inside candle, and
        //   • is the top of the move down into the low (its high is above every high after it).
        // Continuous same-colour candles directly before it are added body to body
        // (BUY and SELL default: the whole continuous run).
        // Sell side is the mirror (bearish candle at the bottom of the move up into the session high).
        private void SetBreaker(Zone z, int dir)
        {
            int    maxK  = Math.Min(CurrentBar - sessStartBar, Math.Min(BreakerLookback, CurrentBar - 1));
            int    first = -1;
            double runEx = dir == 1 ? High[0] : Low[0];
            for (int k = 1; k <= maxK; k++)
            {
                bool atTurn = dir == 1 ? High[k] >= runEx : Low[k] <= runEx;
                if (IsSameDir(k, dir) && !IsInside(k) && atTurn) { first = k; break; }
                runEx = dir == 1 ? Math.Max(runEx, High[k]) : Math.Min(runEx, Low[k]);
            }
            if (first < 0) return;

            double t = Math.Max(Open[first], Close[first]);
            double b = Math.Min(Open[first], Close[first]);
            int last = first;
            ICTBreakerMode mode = dir == 1 ? BuyBreakerMode : SellBreakerMode;
            if (mode != ICTBreakerMode.LastCandleOnly)
                for (int j = first + 1; j <= maxK && IsSameDir(j, dir); j++)
                    if (mode == ICTBreakerMode.ContinuousCandlesBodyToBody || !IsInside(j))
                    {
                        t = Math.Max(t, Math.Max(Open[j], Close[j]));
                        b = Math.Min(b, Math.Min(Open[j], Close[j]));
                        last = j;
                    }
            z.Top = t; z.Bot = b; z.Left = CurrentBar - last;
        }

        private void RemovePlan(Plan p)
        {
            string id = "P" + p.Id;
            foreach (string s in new[] { "E", "T", "S", "Et", "Tt", "St", "O", "Ot" })
                RemoveDrawObject(id + s);
        }
        #endregion

        #region Setup builder
        // The sweep swing must be the session bottom (buy) / top (sell); the FVG and breaker
        // used are the ones formed from that session extreme.
        private Plan CalcPlan(int dir, Side s)
        {
            int  extOff    = CurrentBar - s.ExtBar;
            Zone f         = dir == 1 ? botF : topF;
            Zone z         = dir == 1 ? botB : topB;
            Zone iz        = dir == 1 ? botI : topI;
            bool useIf     = EntryMode == ICTEntryMode.IFVGThenBreakerThenSessionFVG;
            bool atExtreme = dir == 1 ? s.Ext <= sLo : s.Ext >= sHi;
            Plan p         = new Plan { Dir = dir };

            // Order block: opposite candle closest to the sweep extreme, inside the session
            for (int k = 0; k <= extOff + 3 && k <= CurrentBar; k++)
            {
                if (CurrentBar - k < sessStartBar) break;
                bool opp = dir == 1 ? Close[k] < Open[k] : Close[k] > Open[k];
                if (opp && (!p.HasO || (dir == 1 ? Low[k] < p.OBot : High[k] > p.OTop)))
                {
                    p.HasO = true;
                    p.OTop = High[k];
                    p.OBot = Low[k];
                    p.OBar = CurrentBar - k;
                }
            }

            if (!atExtreme || (RequireFVG && !f.Ok && !(useIf && iz.Ok)) || (RequireOBorBB && !p.HasO && !z.Ok))
                return null;

            double entry;
            if (useIf && iz.Ok)
            {
                entry = IfvgEntryLevel == ICTIfvgEntry.Edge ? (dir == 1 ? iz.Top : iz.Bot) : (iz.Top + iz.Bot) / 2;
                p.Src = (dir == 1 ? "Bull IFVG" : "Bear IFVG") + (IfvgEntryLevel == ICTIfvgEntry.Edge ? " edge" : " 50%");
            }
            else if (EntryMode != ICTEntryMode.SessionFVG && z.Ok)
            {
                entry = BreakerEntryLevel == ICTBreakerEntry.BodyMidpoint ? (z.Top + z.Bot) / 2 : dir == 1 ? z.Top : z.Bot;
                p.Src = dir == 1 ? "Bull BB" : "Bear BB";
            }
            else if (f.Ok)
            {
                entry = (f.Top + f.Bot) / 2;
                p.Src = dir == 1 ? "Bottom FVG 50%" : "Top FVG 50%";
            }
            else
                return null;

            entry = R(entry);
            double swingSL = dir == 1 ? s.Ext - SlBufferPts * PT : s.Ext + SlBufferPts * PT;
            double sl      = R(dir == 1 ? Math.Max(swingSL, entry - MAXSL) : Math.Min(swingSL, entry + MAXSL));
            double tp      = R(entry + dir * TPD);
            double dist    = Math.Abs(entry - sl);
            double risk    = riskMd == ICTRiskMode.Points ? dist / PT : dist * Instrument.MasterInstrument.PointValue * qty;
            bool   sideOk  = dir == 1 ? (entry < Close[0] && sl < entry) : (entry > Close[0] && sl > entry);

            if (!sideOk || dist <= 0 || risk > maxRisk * (1 + 1e-9) + 1e-9)
                return null;

            p.Entry = entry;
            p.Sl    = sl;
            p.Tp    = tp;
            return p;
        }
        #endregion

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0) return;
            if (CurrentBar < Math.Max(BarsRequiredToTrade, 2 * Math.Max(LiqLen, Math.Max(MssLen, SwingLen)) + 2)) return;

            // ── bias: 1h EMA 14 (last completed 1h candle with OnBarClose → no repaint)
            bias = 0;
            if (CurrentBars[1] > BiasEmaLength)
            {
                double ema = EMA(BarsArray[1], BiasEmaLength)[0];
                double px  = BiasRule == ICTBiasRule.LastClosedCandleVsEma ? Closes[1][0] : Close[0];
                bias = px > ema ? 1 : px < ema ? -1 : 0;
                Values[0][0] = ema;
            }

            DateTime openT = ToSessTz(BarOpen());
            DateTime nextT = ToSessTz(Time[0]);           // next bar opens when this one closes
            int  sessId    = SessIdAt(openT);
            int  nextSess  = SessIdAt(nextT);
            bool sessStart = sessId != 0 && sessId != prevSess;
            bool sessEnd   = prevSess != 0 && sessId != prevSess;
            curSess        = sessId;

            // ── trading-day reset
            DateTime dayKey = openT.AddHours(24 - DayResetHour).Date;
            if (dayKey != curDay)
            {
                // previous trading-day high / low become (hidden) liquidity
                if (!double.IsNaN(dHi)) { AddHid(hBsl, dHi); AddHid(hSsl, dLo); }
                dHi = High[0]; dLo = Low[0];
                curDay      = dayKey;
                tradesToday = 0;
                lossesToday = 0;
                asiaDone    = false;
                nyDone      = false;
            }
            else
            {
                dHi = Math.Max(dHi, High[0]);
                dLo = Math.Min(dLo, Low[0]);
            }

            // ── session high / low become liquidity when the session ends
            if (sessEnd && UseSessionLiquidity && sHi > 0)
            {
                AddLiq(bsl, true,  sHi, sHiBar);
                AddLiq(ssl, false, sLo, sLoBar);
            }

            // ── session box
            if (sessStart)
            {
                sHi = High[0]; sLo = Low[0];
                sHiBar = sLoBar = sessStartBar = CurrentBar;
                sBoxTag = "Sess" + (++tagSeq);
                botF = NewZone("BotFVG"); topF = NewZone("TopFVG");
                botB = NewZone("BullBB"); topB = NewZone("BearBB");
                botI = NewZone("BullIFVG"); topI = NewZone("BearIFVG");
                bearGaps.Clear(); bullGaps.Clear();
            }
            else if (sessId != 0)
            {
                // a new session high / low resets the top / bottom FVG and breaker
                if (High[0] > sHi) { sHi = High[0]; sHiBar = CurrentBar; ResetZone(topF); ResetZone(topB); ResetZone(topI); SetBreaker(topB, -1); }
                if (Low[0]  < sLo) { sLo = Low[0];  sLoBar = CurrentBar; ResetZone(botF); ResetZone(botB); ResetZone(botI); SetBreaker(botB, 1); }
            }

            // ── only 2 FVGs per session + breaker blocks (inside the session only)
            if (sessId != 0)
            {
                // every FVG of the session is tracked so it can become an IFVG when it fails
                foreach (Gap g in bearGaps) if (g.FailBar < 0 && Close[0] > g.Top) g.FailBar = CurrentBar;
                foreach (Gap g in bullGaps) if (g.FailBar < 0 && Close[0] < g.Bot) g.FailBar = CurrentBar;
                if (CurrentBar - 2 >= sessStartBar && High[0] < Low[2])
                { bearGaps.Add(new Gap { Top = Low[2], Bot = High[0], Left = CurrentBar - 2 }); if (bearGaps.Count > 30) bearGaps.RemoveAt(0); }
                if (CurrentBar - 2 >= sessStartBar && Low[0] > High[2])
                { bullGaps.Add(new Gap { Top = Low[0], Bot = High[2], Left = CurrentBar - 2 }); if (bullGaps.Count > 30) bullGaps.RemoveAt(0); }

                // Bottom FVG: first bullish gap after the session low
                if (!botF.Ok && CurrentBar - 2 >= sLoBar && Low[0] > High[2])
                { botF.Top = Low[0]; botF.Bot = High[2]; botF.Left = CurrentBar - 2; botF.Ok = true; }
                // Top FVG: first bearish gap after the session high
                if (!topF.Ok && CurrentBar - 2 >= sHiBar && High[0] < Low[2])
                { topF.Top = Low[2]; topF.Bot = High[0]; topF.Left = CurrentBar - 2; topF.Ok = true; }
                // Breakers are marked once a candle closes through their body
                if (!botB.Ok && !double.IsNaN(botB.Top) && Close[0] > botB.Top) botB.Ok = true;
                if (!topB.Ok && !double.IsNaN(topB.Bot) && Close[0] < topB.Bot) topB.Ok = true;

                DrawSessZone(botF, bullFvgBr, "Bottom FVG", ShowSessionFVG);
                DrawSessZone(topF, bearFvgBr, "Top FVG",    ShowSessionFVG);
                DrawSessZone(botB, bullBBBr,  "Bull BB",    ShowBreakers);
                DrawSessZone(topB, bearBBBr,  "Bear BB",    ShowBreakers);
                DrawSessZone(botI, bullIfBr,  "IFVG",       ShowIFVG);
                DrawSessZone(topI, bearIfBr,  "IFVG",       ShowIFVG);
            }
            if (ShowSessions && sessId != 0)
            {
                Brush sb = SessBrush(sessId);
                Draw.Rectangle(this, sBoxTag, false, CurrentBar - sessStartBar, sHi, 0, sLo, sb, sb, 8);
                Draw.Text(this, sBoxTag + "t", false, SessName(sessId), CurrentBar - sessStartBar, sHi, 10,
                          sb, font, TextAlignment.Left, Brushes.Transparent, Brushes.Transparent, 0);
            }
            prevSess = sessId;

            // ── trade management
            if (pend != null && pend.Filled && !pend.Done && Position.MarketPosition != MarketPosition.Flat)
            {
                string sig = pend.Dir == 1 ? L_ID : S_ID;

                // breakeven
                if (UseBreakeven && !pend.Be && CurrentBar > pend.FillBar)
                {
                    double ep   = Position.AveragePrice;
                    bool   trig = pend.Dir == 1 ? High[0] >= ep + BED : Low[0] <= ep - BED;
                    if (trig)
                    {
                        pend.Be = true;
                        pend.Sl = ep;
                        bool stillBeyond = pend.Dir == 1 ? Close[0] > ep : Close[0] < ep;
                        if (stillBeyond)
                            SetStopLoss(sig, CalculationMode.Price, ep, false);
                        else if (pend.Dir == 1)
                            ExitLong("BE exit", L_ID);
                        else
                            ExitShort("BE exit", S_ID);
                        Notify(AlertBE, "SL MOVED TO BREAKEVEN", pend, Close[0]);
                    }
                }

                // optional close at session end
                if (CloseAtSessionEnd && (sessId != pend.Sess || nextSess != pend.Sess))
                {
                    if (pend.Dir == 1) ExitLong("Session end", L_ID);
                    else               ExitShort("Session end", S_ID);
                }
            }

            // ── unfilled entry: cancel on session end / expiry / TP reached first
            if (pend != null && !pend.Filled && !pend.Cancelling)
            {
                bool tpFirst = CancelIfTPFirst && (pend.Dir == 1 ? High[0] >= pend.Tp : Low[0] <= pend.Tp);
                bool expired = CurrentBar - pend.Bar >= PendingExpiryBars;
                bool outSess = sessId != pend.Sess || nextSess != pend.Sess;
                if (tpFirst || expired || outSess)
                {
                    string why = outSess ? "session end" : tpFirst ? "TP reached first" : "expired";
                    Notify(AlertCancel, "ORDER CANCELLED (" + why + ")", pend, Close[0]);
                    pend.Cancelling = true;
                    if (entryOrder != null)
                        CancelOrder(entryOrder);
                    else
                        ClosePlanAsCancelled();
                }
            }

            // ── sweeps
            bool allowSweep = !SweepInSession || sessId != 0;
            bool anySw      = SweepSource == ICTSweepSource.AnySwing;
            bool sslMaj     = CheckSweep(ssl, false);
            bool bslMaj     = CheckSweep(bsl, true);
            bool sslHid     = CheckHidden(hSsl, false);
            bool bslHid     = CheckHidden(hBsl, true);
            bool sslHit     = sslMaj || (anySw && sslHid);
            bool bslHit     = bslMaj || (anySw && bslHid);

            if (sslHit && allowSweep && (bull.State != 1 || Low[0] < bull.Ext))
            { bull.State = 1; bull.Ext = Low[0]; bull.ExtBar = CurrentBar; }
            else if (bull.State == 1 && Low[0] < bull.Ext)
            { bull.Ext = Low[0]; bull.ExtBar = CurrentBar; }

            if (bslHit && allowSweep && (bear.State != 1 || High[0] > bear.Ext))
            { bear.State = 1; bear.Ext = High[0]; bear.ExtBar = CurrentBar; }
            else if (bear.State == 1 && High[0] > bear.Ext)
            { bear.Ext = High[0]; bear.ExtBar = CurrentBar; }

            if (bull.State == 1 && CurrentBar - bull.ExtBar > MssWindow) bull.State = 0;
            if (bear.State == 1 && CurrentBar - bear.ExtBar > MssWindow) bear.State = 0;

            // ── new BSL / SSL swing levels
            if (IsPivotHigh(LiqLen)) AddLiq(bsl, true,  High[LiqLen], CurrentBar - LiqLen);
            if (IsPivotLow(LiqLen))  AddLiq(ssl, false, Low[LiqLen],  CurrentBar - LiqLen);
            // ── any swing high / low (hidden liquidity, not drawn)
            if (IsPivotHigh(SwingLen)) AddHid(hBsl, High[SwingLen]);
            if (IsPivotLow(SwingLen))  AddHid(hSsl, Low[SwingLen]);

            // ── internal swings for the MSS
            if (IsPivotHigh(MssLen)) { iHi.Add(new Piv { Price = High[MssLen], Bar = CurrentBar - MssLen }); if (iHi.Count > 100) iHi.RemoveAt(0); }
            if (IsPivotLow(MssLen))  { iLo.Add(new Piv { Price = Low[MssLen],  Bar = CurrentBar - MssLen }); if (iLo.Count > 100) iLo.RemoveAt(0); }

            // ── market structure shift
            if (bull.State == 1 && CurrentBar > bull.ExtBar)
            {
                Piv pv = FindMss(iHi, bull.ExtBar, bull.Ext, true);
                if (pv != null && Close[0] > pv.Price && DispOk(1))
                {
                    bull.State = 2; bull.Mss = pv.Price; bull.MssBar = CurrentBar; bull.MssPiv = pv.Bar;
                }
            }
            if (bear.State == 1 && CurrentBar > bear.ExtBar)
            {
                Piv pv = FindMss(iLo, bear.ExtBar, bear.Ext, false);
                if (pv != null && Close[0] < pv.Price && DispOk(-1))
                {
                    bear.State = 2; bear.Mss = pv.Price; bear.MssBar = CurrentBar; bear.MssPiv = pv.Bar;
                }
            }

            // ── IFVG: on the MSS bar, the latest FVG of the move into the sweep that failed after the sweep
            if (curSess != 0 && bull.State == 2 && bull.MssBar == CurrentBar) MarkIfvg(botI, bearGaps, bull.ExtBar, bullIfBr);
            if (curSess != 0 && bear.State == 2 && bear.MssBar == CurrentBar) MarkIfvg(topI, bullGaps, bear.ExtBar, bearIfBr);

            if (bull.State == 2 && (Low[0]  < bull.Ext || CurrentBar - bull.MssBar > FvgGrace)) bull.State = 0;
            if (bear.State == 2 && (High[0] > bear.Ext || CurrentBar - bear.MssBar > FvgGrace)) bear.State = 0;

            // ── arm a new trade
            bool sessFree = sessId == 1 ? !asiaDone : sessId == 2 ? !nyDone : false;
            bool canArm   = sessId != 0 && nextSess == sessId && sessStartBar >= 0
                            && Position.MarketPosition == MarketPosition.Flat && pend == null
                            && tradesToday < MaxTradesPerDay && (!OnePerSession || sessFree)
                            && (!UseLossLimit || lossesToday < MaxLossesPerDay);
            int  cdir     = bull.State == 2 && (!UseBias || bias == 1) ? 1 : bear.State == 2 && (!UseBias || bias == -1) ? -1 : 0;

            if (canArm && cdir != 0)
            {
                Plan p = CalcPlan(cdir, cdir == 1 ? bull : bear);
                if (p != null)
                {
                    p.Id   = ++tagSeq;
                    p.Bar  = CurrentBar;
                    p.Sess = sessId;
                    pend   = p;

                    string sig = cdir == 1 ? L_ID : S_ID;
                    SetStopLoss(sig, CalculationMode.Price, p.Sl, false);
                    SetProfitTarget(sig, CalculationMode.Price, p.Tp);
                    if (cdir == 1) { entryOrder = EnterLongLimit(0, true, qty, p.Entry, L_ID);  bull.State = 0; }
                    else           { entryOrder = EnterShortLimit(0, true, qty, p.Entry, S_ID); bear.State = 0; }

                    Notify(AlertPlaced, "ORDER PLACED (" + p.Src + ")", p, p.Entry);

                    // MSS line only for the traded setup (internal swings are never drawn)
                    if (ShowMSS)
                    {
                        Side sd = cdir == 1 ? bull : bear;
                        string tg = "MSS" + (++tagSeq);
                        int a = CurrentBar - sd.MssPiv, b = CurrentBar - sd.MssBar;
                        Draw.Line(this, tg, false, a, sd.Mss, b, sd.Mss, mssBr, DashStyleHelper.Solid, 1);
                        Draw.Text(this, tg + "t", false, "MSS", (a + b) / 2, sd.Mss, cdir == 1 ? 8 : -8, mssBr, font, TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
                    }
                }
            }

            // ── keep the active plan's drawings moving with price
            if (pend != null && !pend.Cancelling)
            {
                DrawPlan(pend, false);
                if (sessId == pend.Sess) DrawZones(pend);
            }

            // ── dashboard
            if (ShowDashboard)
                DrawDashboard();
        }

        private void ClosePlanAsCancelled()
        {
            if (pend == null) return;
            if (KeepCancelled) DrawPlan(pend, true);
            else               RemovePlan(pend);
            pend       = null;
            entryOrder = null;
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError)
        {
            if (order.Name != L_ID && order.Name != S_ID) return;

            entryOrder = order;
            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                entryOrder = null;
                if (pend != null && !pend.Filled)
                    ClosePlanAsCancelled();
            }
            else if (orderState == OrderState.Filled)
                entryOrder = null;
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (pend == null || execution.Order == null || execution.Order.OrderState != OrderState.Filled) return;
            Order o = execution.Order;

            // entry filled → count it against the day and the session
            if ((o.Name == L_ID || o.Name == S_ID) && !pend.Filled)
            {
                pend.Filled     = true;
                pend.Cancelling = false;
                pend.FillBar    = CurrentBar;
                pend.FillPrice  = o.AverageFillPrice;
                tradesToday++;
                if (pend.Sess == 1) asiaDone = true;
                else if (pend.Sess == 2) nyDone = true;
                Notify(AlertEntry, "ENTRY FILLED", pend, o.AverageFillPrice);
                return;
            }

            // exit filled → write the result, alert, release the plan
            if (pend.Filled && o.Name != L_ID && o.Name != S_ID)
            {
                string res = o.Name == "Profit target" ? "TP"
                           : o.Name == "Stop loss"     ? (pend.Be ? "BE" : "SL")
                           : o.Name == "BE exit"       ? "BE"
                           : o.Name;
                pend.Result = res;
                pend.Done   = true;
                // losing trade (breakeven exits do not count)
                if (res != "BE" && (o.AverageFillPrice - pend.FillPrice) * pend.Dir < 0) lossesToday++;
                DrawPlan(pend, false);
                if (curSess == pend.Sess) DrawZones(pend);

                if (res == "TP")      Notify(AlertTP, "TP HIT", pend, o.AverageFillPrice);
                else if (res == "SL") Notify(AlertSL, "SL HIT", pend, o.AverageFillPrice);
                else if (res == "BE") Notify(AlertSL, "BREAKEVEN STOP HIT", pend, o.AverageFillPrice);
                else                  Notify(AlertSL, "CLOSED (" + res + ")", pend, o.AverageFillPrice);

                pend = null;
            }
        }

        private void DrawDashboard()
        {
            string status;
            if (pend != null)
                status = pend.Filled ? "In trade " + (pend.Dir == 1 ? "BUY" : "SELL") + (pend.Be ? " (SL at BE)" : "")
                                     : "Pending " + (pend.Dir == 1 ? "BUY" : "SELL") + " @ " + F(pend.Entry);
            else if (bull.State == 1) status = "SSL swept → waiting MSS";
            else if (bear.State == 1) status = "BSL swept → waiting MSS";
            else if (bull.State == 2 || bear.State == 2) status = "MSS → building entry";
            else status = "Scanning";
            if (pend == null && UseLossLimit && lossesToday >= MaxLossesPerDay) status = "Day stopped (loss limit)";

            bool tfOk = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value == 5;
            string txt =
                  "ICT Sweep · MSS   (" + (useM ? "MGC" : "XAUUSD") + " profile)\n"
                + "Instrument : " + Instrument.FullName + "\n"
                + "Timeframe  : " + (tfOk ? "5m ✓" : BarsPeriod + "  ⚠ use 5 min") + "\n"
                + "1 point    : " + N(PT) + " price\n"
                + "Stop loss  : swing, max " + N(maxSLPts) + " pts\n"
                + "Target     : " + N(tpPts) + " pts\n"
                + "Breakeven  : " + (UseBreakeven ? "ON at +" + N(bePts) + " pts" : "OFF") + "\n"
                + "Max risk   : " + (riskMd == ICTRiskMode.Points ? N(maxRisk) + " pts" : N(maxRisk) + " " + Instrument.MasterInstrument.Currency) + "\n"
                + "Size       : " + N(lots) + (useM ? " contract" : " lot") + "  (qty " + qty + ")\n"
                + "Session    : " + SessName(curSess) + "\n"
                + "Trades     : " + tradesToday + " / " + MaxTradesPerDay + "  losses " + lossesToday + (UseLossLimit ? " / " + MaxLossesPerDay : "") + "   Asia " + (asiaDone ? "done" : "open") + " · NY " + (nyDone ? "done" : "open") + "\n"
                + "Entry      : " + (EntryMode == ICTEntryMode.SessionFVG ? "Session FVG 50%" : EntryMode == ICTEntryMode.BreakerThenSessionFVG ? "Breaker, else session FVG 50%" : "IFVG, else breaker, else FVG 50%") + "\n"
                + "Session FVG: Bottom " + (botF.Ok ? "✓" : "–") + " · Top " + (topF.Ok ? "✓" : "–")
                + "   BB: Bull " + (botB.Ok ? "✓" : "–") + " · Bear " + (topB.Ok ? "✓" : "–") + "\n"
                + "IFVG       : Bull " + (botI.Ok ? "✓" : "–") + " · Bear " + (topI.Ok ? "✓" : "–") + "\n"
                + "Bias       : " + (!UseBias ? "OFF" : (bias == 1 ? "BULLISH ▲ buys only" : bias == -1 ? "BEARISH ▼ sells only" : "neutral – no trades")) + "  (" + BiasMinutes + "m EMA " + BiasEmaLength + ")\n"
                + "Status     : " + status;

            Draw.TextFixed(this, "ictDash", txt, TextPosition.TopRight, Brushes.White, new SimpleFont("Consolas", 11),
                           Brushes.DimGray, Brushes.Black, 75);
        }

        #region Properties
        // 1) Instrument
        [NinjaScriptProperty]
        [Display(Name = "Instrument profile", Description = "Auto: MGC symbols use the MGC settings, everything else uses XAUUSD settings.", GroupName = "1) Instrument", Order = 1)]
        public ICTProfile Profile { get; set; }

        // 2) XAUUSD
        [NinjaScriptProperty, Range(0.0001, double.MaxValue)]
        [Display(Name = "Point size (price per 1 point)", Description = "1.0 → 1 point = 1.00 price move. 0.1 for pips, 0.01 for MT5 points.", GroupName = "2) XAUUSD", Order = 1)]
        public double XauPointSize { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Max stop loss (points)", GroupName = "2) XAUUSD", Order = 2)]
        public double XauMaxSL { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Take profit (points)", GroupName = "2) XAUUSD", Order = 3)]
        public double XauTP { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Breakeven trigger (points)", GroupName = "2) XAUUSD", Order = 4)]
        public double XauBE { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Risk mode", GroupName = "2) XAUUSD", Order = 5)]
        public ICTRiskMode XauRiskMode { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Max risk per trade", Description = "Points mode: SL points. Currency mode: SL × point value × qty.", GroupName = "2) XAUUSD", Order = 6)]
        public double XauMaxRisk { get; set; }

        [NinjaScriptProperty, Range(0.01, double.MaxValue)]
        [Display(Name = "Lots per trade", GroupName = "2) XAUUSD", Order = 7)]
        public double XauLots { get; set; }

        [NinjaScriptProperty, Range(1, double.MaxValue)]
        [Display(Name = "Units per lot", Description = "Order quantity for 1 lot. Gold CFD/spot: 1 lot = 100 oz. Use 1 if your connection counts lots.", GroupName = "2) XAUUSD", Order = 8)]
        public double XauUnitsPerLot { get; set; }

        // 3) MGC
        [NinjaScriptProperty, Range(0.0001, double.MaxValue)]
        [Display(Name = "Point size (price per 1 point)", Description = "MGC: 1 point = 1.00 price = 10 USD per contract.", GroupName = "3) MGC", Order = 1)]
        public double MgcPointSize { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Max stop loss (points)", GroupName = "3) MGC", Order = 2)]
        public double MgcMaxSL { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Take profit (points)", GroupName = "3) MGC", Order = 3)]
        public double MgcTP { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Breakeven trigger (points)", GroupName = "3) MGC", Order = 4)]
        public double MgcBE { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Risk mode", GroupName = "3) MGC", Order = 5)]
        public ICTRiskMode MgcRiskMode { get; set; }

        [NinjaScriptProperty, Range(0.1, double.MaxValue)]
        [Display(Name = "Max risk per trade", Description = "Default 150 USD = 15 pts × 10 USD × 1 contract.", GroupName = "3) MGC", Order = 6)]
        public double MgcMaxRisk { get; set; }

        [NinjaScriptProperty, Range(1, int.MaxValue)]
        [Display(Name = "Contracts per trade", GroupName = "3) MGC", Order = 7)]
        public int MgcContracts { get; set; }

        // 4) Sessions
        [NinjaScriptProperty]
        [Display(Name = "Session time zone (Windows id)", GroupName = "4) Sessions", Order = 1)]
        public string SessionTimeZone { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Asia session", GroupName = "4) Sessions", Order = 2)]
        public bool UseAsia { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Asia start (HHMM)", GroupName = "4) Sessions", Order = 3)]
        public int AsiaStart { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "Asia end (HHMM)", Description = "0 = midnight", GroupName = "4) Sessions", Order = 4)]
        public int AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York session", GroupName = "4) Sessions", Order = 5)]
        public bool UseNY { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "New York start (HHMM)", GroupName = "4) Sessions", Order = 6)]
        public int NYStart { get; set; }

        [NinjaScriptProperty, Range(0, 2359)]
        [Display(Name = "New York end (HHMM)", GroupName = "4) Sessions", Order = 7)]
        public int NYEnd { get; set; }

        [NinjaScriptProperty, Range(0, 23)]
        [Display(Name = "New trading day starts at (hour)", GroupName = "4) Sessions", Order = 8)]
        public int DayResetHour { get; set; }

        // 5) Setup
        [NinjaScriptProperty, Range(5, 100)]
        [Display(Name = "Major swing strength (BSL / SSL)", Description = "Only major swings are drawn: bars needed on each side. 20 on 5 min = 100 minutes.", GroupName = "5) Setup rules", Order = 1)]
        public int LiqLen { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Add session high / low as BSL / SSL", GroupName = "5) Setup rules", Order = 2)]
        public bool UseSessionLiquidity { get; set; }

        [NinjaScriptProperty, Range(1, 50)]
        [Display(Name = "Max active BSL / SSL lines per side", GroupName = "5) Setup rules", Order = 3)]
        public int MaxLiqLines { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Sweep must happen inside the session", GroupName = "5) Setup rules", Order = 4)]
        public bool SweepInSession { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Liquidity that counts as a sweep", Description = "AnySwing: a sweep of ANY swing high / low (strength below), the previous day high / low, a previous session high / low or a major BSL / SSL starts a setup. MajorOnly: only the drawn BSL / SSL lines. Only major lines are drawn.", GroupName = "5) Setup rules", Order = 19)]
        public ICTSweepSource SweepSource { get; set; }

        [NinjaScriptProperty, Range(1, 20)]
        [Display(Name = "Any-swing strength (bars each side)", Description = "Swing high / low with this many bars on each side counts as liquidity for AnySwing. Not drawn.", GroupName = "5) Setup rules", Order = 20)]
        public int SwingLen { get; set; }

        [NinjaScriptProperty, Range(1, 10)]
        [Display(Name = "MSS swing strength", GroupName = "5) Setup rules", Order = 5)]
        public int MssLen { get; set; }

        [NinjaScriptProperty, Range(3, 100)]
        [Display(Name = "Max bars from sweep to MSS", GroupName = "5) Setup rules", Order = 6)]
        public int MssWindow { get; set; }

        [NinjaScriptProperty, Range(0, 5)]
        [Display(Name = "Bars after MSS to complete FVG", GroupName = "5) Setup rules", Order = 7)]
        public int FvgGrace { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require session FVG (from session top / bottom)", GroupName = "5) Setup rules", Order = 8)]
        public bool RequireFVG { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require Order Block or Breaker", GroupName = "5) Setup rules", Order = 9)]
        public bool RequireOBorBB { get; set; }

        [NinjaScriptProperty, Range(5, 100)]
        [Display(Name = "Breaker search lookback (bars)", GroupName = "5) Setup rules", Order = 10)]
        public int BreakerLookback { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker candles — BUY (bullish)", Description = "ContinuousCandlesBodyToBody: whole run, first body to last body. ContinuousSkipInsideCandles: run without inside candles. LastCandleOnly: breaker candle only. The breaker candle itself is never an inside candle.", GroupName = "5) Setup rules", Order = 11)]
        public ICTBreakerMode BuyBreakerMode { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker candles — SELL (bearish)", Description = "Same choices as for buys, applied to the bearish breaker of sell setups.", GroupName = "5) Setup rules", Order = 17)]
        public ICTBreakerMode SellBreakerMode { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Breaker entry level (if breaker entry is used)", GroupName = "5) Setup rules", Order = 12)]
        public ICTBreakerEntry BreakerEntryLevel { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Entry", Description = "IFVGThenBreakerThenSessionFVG: IFVG of the setup if present (failed FVG + MSS), else breaker body, else session FVG midpoint. BreakerThenSessionFVG: confirmed breaker body if present, else session FVG midpoint. SessionFVG: always the midpoint of the FVG from the session bottom (buy) / top (sell).", GroupName = "5) Setup rules", Order = 16)]
        public ICTEntryMode EntryMode { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "IFVG entry level (if IFVG entry is used)", Description = "Edge: buy at the TOP edge of the bullish IFVG, sell at the BOTTOM edge of the bearish IFVG (first touch). Midpoint: 50% of the IFVG.", GroupName = "5) Setup rules", Order = 18)]
        public ICTIfvgEntry IfvgEntryLevel { get; set; }

        [NinjaScriptProperty, Range(0, double.MaxValue)]
        [Display(Name = "Extra SL buffer (points)", GroupName = "5) Setup rules", Order = 13)]
        public double SlBufferPts { get; set; }

        [NinjaScriptProperty, Range(1, 300)]
        [Display(Name = "Cancel unfilled entry after (bars)", GroupName = "5) Setup rules", Order = 14)]
        public int PendingExpiryBars { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel unfilled entry if TP reached first", GroupName = "5) Setup rules", Order = 15)]
        public bool CancelIfTPFirst { get; set; }

        // 6) Trade management
        [NinjaScriptProperty, Range(1, 10)]
        [Display(Name = "Max trades per day", GroupName = "6) Trade management", Order = 1)]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "One trade per session", GroupName = "6) Trade management", Order = 2)]
        public bool OnePerSession { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Move SL to breakeven (on / off)", GroupName = "6) Trade management", Order = 3)]
        public bool UseBreakeven { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close open trade when its session ends", GroupName = "6) Trade management", Order = 4)]
        public bool CloseAtSessionEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Stop trading for the day after a loss", Description = "After this many losing trades (SL hit, not breakeven) no new trades until the next trading day.", GroupName = "6) Trade management", Order = 5)]
        public bool UseLossLimit { get; set; }

        [NinjaScriptProperty, Range(1, 10)]
        [Display(Name = "Losing trades allowed per day", GroupName = "6) Trade management", Order = 6)]
        public int MaxLossesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Displacement filter (strong MSS candle)", Description = "The MSS candle must be strong in the trade direction: body at least the points below and at least this % of its range.", GroupName = "5) Setup rules", Order = 21)]
        public bool UseDisplacement { get; set; }

        [NinjaScriptProperty, Range(0.0, 100.0)]
        [Display(Name = "Min MSS candle body (points)", GroupName = "5) Setup rules", Order = 22)]
        public double DispMinBodyPts { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Min MSS body % of candle range", GroupName = "5) Setup rules", Order = 23)]
        public int DispMinBodyPct { get; set; }

        // 6b) Bias
        [NinjaScriptProperty]
        [Display(Name = "Use EMA bias (buy only above, sell only below)", GroupName = "6b) Bias (1h EMA)", Order = 1)]
        public bool UseBias { get; set; }

        [NinjaScriptProperty, Range(1, 1440)]
        [Display(Name = "Bias timeframe (minutes)", Description = "60 = 1 hour.", GroupName = "6b) Bias (1h EMA)", Order = 2)]
        public int BiasMinutes { get; set; }

        [NinjaScriptProperty, Range(1, 500)]
        [Display(Name = "Bias EMA length", GroupName = "6b) Bias (1h EMA)", Order = 3)]
        public int BiasEmaLength { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Bias rule", Description = "LastClosedCandleVsEma: last completed 1h candle closed above / below the 1h EMA. CurrentPriceVsEma: 5m close above / below the 1h EMA.", GroupName = "6b) Bias (1h EMA)", Order = 4)]
        public ICTBiasRule BiasRule { get; set; }

        // 7) Visuals
        [Display(Name = "Session boxes", GroupName = "7) Visuals", Order = 1)]
        public bool ShowSessions { get; set; }

        [Display(Name = "BSL / SSL lines", GroupName = "7) Visuals", Order = 2)]
        public bool ShowLiquidity { get; set; }

        [Display(Name = "BSL / SSL text", GroupName = "7) Visuals", Order = 3)]
        public bool ShowLiqText { get; set; }

        [Display(Name = "Swept BSL / SSL lines", GroupName = "7) Visuals", Order = 4)]
        public ICTSweptLines SweptLines { get; set; }

        [Display(Name = "MSS line (traded setups only)", GroupName = "7) Visuals", Order = 5)]
        public bool ShowMSS { get; set; }

        [Display(Name = "Order block of traded setup", GroupName = "7) Visuals", Order = 6)]
        public bool ShowZones { get; set; }

        [Display(Name = "Session FVGs (top & bottom)", GroupName = "7) Visuals", Order = 10)]
        public bool ShowSessionFVG { get; set; }

        [Display(Name = "Breaker blocks (in session)", GroupName = "7) Visuals", Order = 11)]
        public bool ShowBreakers { get; set; }

        [Display(Name = "IFVG (failed FVG + MSS)", Description = "An FVG that fails (a candle closes through it), followed by an MSS in the other direction, is marked as IFVG.", GroupName = "7) Visuals", Order = 12)]
        public bool ShowIFVG { get; set; }

        [Display(Name = "Entry / TP / SL price text", GroupName = "7) Visuals", Order = 7)]
        public bool ShowLevels { get; set; }

        [Display(Name = "Keep drawings of cancelled setups", GroupName = "7) Visuals", Order = 8)]
        public bool KeepCancelled { get; set; }

        [Display(Name = "Settings dashboard", GroupName = "7) Visuals", Order = 9)]
        public bool ShowDashboard { get; set; }

        // 8) Alerts
        [Display(Name = "Alert: entry order placed", GroupName = "8) Alerts", Order = 1)]
        public bool AlertPlaced { get; set; }

        [Display(Name = "Alert: entry filled", GroupName = "8) Alerts", Order = 2)]
        public bool AlertEntry { get; set; }

        [Display(Name = "Alert: TP hit", GroupName = "8) Alerts", Order = 3)]
        public bool AlertTP { get; set; }

        [Display(Name = "Alert: SL hit (also BE stop / session-end close)", GroupName = "8) Alerts", Order = 4)]
        public bool AlertSL { get; set; }

        [Display(Name = "Alert: SL moved to breakeven", GroupName = "8) Alerts", Order = 5)]
        public bool AlertBE { get; set; }

        [Display(Name = "Alert: unfilled entry cancelled", GroupName = "8) Alerts", Order = 6)]
        public bool AlertCancel { get; set; }

        [Display(Name = "Play alert sound", GroupName = "8) Alerts", Order = 7)]
        public bool AlertSound { get; set; }

        [Display(Name = "Share service (e-mail / SMS) name", Description = "Name of a share service from Tools → Options → Share Services. Empty = off.", GroupName = "8) Alerts", Order = 8)]
        public string ShareService { get; set; }
        #endregion
    }
}
