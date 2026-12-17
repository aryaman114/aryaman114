// ============================================================================
//  Gold Session FVG + Order Block Bot  —  NinjaTrader 8 strategy (NinjaScript)
//  Instrument: MGC (Micro Gold futures) — also works on GC / XAUUSD feeds
//  Chart: 5 Minute
// ----------------------------------------------------------------------------
//  Rules
//   • Sessions: Asia + New York (inputs are New York time, HH:mm).
//   • After a session starts, find the FIRST Fair Value Gap (3-candle gap)
//     created by a displacement candle with an Order Block (last
//     opposite-colour candle) right before it. Only this first FVG + OB is
//     marked; later FVGs in the session are ignored.
//       Bullish FVG : Low[0]  > High[2] -> BUY  LIMIT at FVG midpoint
//       Bearish FVG : High[0] < Low[2]  -> SELL LIMIT at FVG midpoint
//   • SL 15 points, TP 15 points (MGC: 1 contract x 15 x $10 = $150).
//   • Trailing stop activates at +10 points profit.
//   • Limit order cancelled if price reaches TP level before fill,
//     and at session end.
//   • 1 entry per session, max 2 trades per day (day starts 18:00 NY).
//   • Trade mode "Reverse": where the normal setup buys it SELLS and where it
//     sells it BUYS, at the same FVG midpoint (stop order: Bull FVG -> SELL
//     STOP, Bear FVG -> BUY STOP). SL/TP rules applied to the new direction.
//   • Draws session boxes, FVG box, OB box, Entry / SL / TP lines + labels
//     and an info panel. Every drawing is customisable in the settings.
//
//  Install: NinjaTrader 8 -> New -> NinjaScript Editor -> Strategies ->
//           right-click -> New Strategy (or import), paste this file as
//           GoldFVGSessionBot.cs, press F5 to compile.
// ============================================================================

#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public enum GfvgTextPos { TopLeft, TopCenter, TopRight, MiddleLeft, MiddleCenter, MiddleRight, BottomLeft, BottomCenter, BottomRight }
    public enum GfvgDirection { Both, LongOnly, ShortOnly }
    public enum GfvgSizing { RiskMoney, FixedQuantity }
    public enum GfvgSlMode { CloserOfSessionHighLowAndFixed, FixedPointsOnly }
    public enum GfvgTradeMode { Normal, Reverse }

    public class GoldFVGSessionBot : Strategy
    {
        private const string LongName  = "FVG Long";
        private const string ShortName = "FVG Short";

        private TimeZoneInfo nyTz;
        private int asiaS, asiaE, nyS, nyE;

        // session state
        private string prevSess = "";
        private string sessName = "";
        private int    sessStartBar = -1;
        private double sessHi, sessLo;
        private bool   sessTraded, setupDone;

        // trade state
        private Order  entryOrder;
        private int    pendDir, posDir;          // 1 long, -1 short, 0 none
        private int    pFvgDir;                  // direction of the FVG behind the pending order
        private int    placeBar = -1, tradeStartBar = -1;
        private double pEntry, pSL, pTP, curSL, bestPx;
        private bool   justFilled;
        private int    tradesToday;
        private DateTime lastTd = DateTime.MinValue;
        private string status = "Waiting for session";
        private string entryLbl = "";
        private string slTag = "";

        // deferred drawing end (from OnMarketData / OnOrderUpdate)
        private bool   endPending, endCancelled;
        private string endText = "";

        // FVG of the current trade
        private int    fvgId = -1, fvgStartBar, fvgDir;
        private double fvgTop, fvgBot;
        private bool   fvgOfTrade;

        // prepared brushes / fonts
        private Brush asiaBorderBr, nyBorderBr, asiaTxtBr, nyTxtBr;
        private Brush bullFvgBorderBr, bearFvgBorderBr, bullFvgTxtBr, bearFvgTxtBr;
        private Brush bullObBorderBr, bearObBorderBr, bullObTxtBr, bearObTxtBr;
        private Brush entryLineBr, slLineBr, tpLineBr, lblTxtBr, infoTxtBr;
        private SimpleFont sessFont, fvgFont, obFont, lblFont, infoFont;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Name        = "GoldFVGSessionBot";
                Description = "Session FVG + Order Block limit-order bot for MGC / gold (5 min).";
                Calculate   = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling       = EntryHandling.AllEntries;
                IsExitOnSessionCloseStrategy = false;
                BarsRequiredToTrade = 10;
                IsInstantiatedOnEachOptimizationIteration = true;

                // sessions
                AsiaOn = true;  AsiaStart = "20:00"; AsiaEnd = "00:00";
                NyOn   = true;  NyStart   = "08:00"; NyEnd   = "12:00";

                // risk
                SlMode = GfvgSlMode.CloserOfSessionHighLowAndFixed; SlPoints = 15; SlBuffer = 0; TpPoints = 15;
                UseTrail = true; TrailTrigger = 10; TrailDistance = 5;
                Sizing = GfvgSizing.RiskMoney; RiskMoney = 150; FixedQty = 1;
                MaxTradesPerDay = 2; CancelIfTpFirst = true; CloseAtSessionEnd = false;

                // setup
                MinFvg = 0.5; ObLookback = 3; RequireOb = true; TradeDirection = GfvgDirection.Both; TradeMode = GfvgTradeMode.Normal;

                // session boxes
                ShowSess = true; AsiaBrush = Brushes.DodgerBlue; NyBrush = Brushes.Orange;
                SessFillOp = 7; SessBorderOp = 100; SessBorderStyle = DashStyleHelper.Dash; SessBorderWidth = 1;
                SessTextOn = true; AsiaText = "ASIA SESSION"; NyText = "NY SESSION";
                SessTextSize = 11; SessTextOp = 100; SessTextPos = GfvgTextPos.TopLeft;

                // FVG box
                ShowFvg = true; BullFvgBrush = Brushes.MediumSeaGreen; BearFvgBrush = Brushes.IndianRed;
                FvgFillOp = 20; FvgBorderOp = 100; FvgBorderStyle = DashStyleHelper.Solid; FvgBorderWidth = 1;
                FvgTextOn = true; BullFvgText = "Bull FVG"; BearFvgText = "Bear FVG";
                FvgTextSize = 9; FvgTextOp = 100; FvgTextPos = GfvgTextPos.MiddleRight;
                FvgLength = 12; FvgStretch = false;

                // OB box
                ShowOb = true; BullObBrush = Brushes.SlateGray; BearObBrush = Brushes.SlateGray;
                ObFillOp = 15; ObBorderOp = 100; ObBorderStyle = DashStyleHelper.Dot; ObBorderWidth = 1;
                ObTextOn = true; BullObText = "Bull OB"; BearObText = "Bear OB";
                ObTextSize = 9; ObTextOp = 100; ObTextPos = GfvgTextPos.BottomLeft; ObLength = 0;

                // lines
                ShowLines = true;
                EntryBrush = Brushes.DodgerBlue; EntryStyle = DashStyleHelper.Dash;  EntryWidth = 2;
                SlBrush    = Brushes.Red;        SlStyle    = DashStyleHelper.Solid; SlWidth    = 2;
                TpBrush    = Brushes.LimeGreen;  TpStyle    = DashStyleHelper.Solid; TpWidth    = 2;
                LineOp = 100; LineExtend = 5; KeepCancelled = true;

                // labels
                ShowLabels = true; ShowPrice = true; LabelTextSize = 10; LabelBgOp = 100;
                LabelTextBrush = Brushes.White; LabelTextOp = 100;
                BuyText = "BUY LIMIT"; SellText = "SELL LIMIT"; BuyStopText = "BUY STOP"; SellStopText = "SELL STOP"; FilledText = "ENTRY (filled)";
                SlText = "SL"; TrailText = "TRAIL SL"; TpText = "TP"; ClosedText = "CLOSED  P/L";

                // info panel
                ShowInfo = true; InfoPosition = TextPosition.TopRight; InfoTextSize = 11;
                InfoBgBrush = Brushes.Black; InfoBgOp = 80; InfoTextBrush = Brushes.White;
            }
            else if (State == State.DataLoaded)
            {
                try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
                catch { nyTz = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }

                asiaS = Mins(AsiaStart); asiaE = Mins(AsiaEnd);
                nyS   = Mins(NyStart);   nyE   = Mins(NyEnd);

                asiaBorderBr = Op(AsiaBrush, SessBorderOp);   nyBorderBr = Op(NyBrush, SessBorderOp);
                asiaTxtBr    = Op(AsiaBrush, SessTextOp);     nyTxtBr    = Op(NyBrush, SessTextOp);
                bullFvgBorderBr = Op(BullFvgBrush, FvgBorderOp); bearFvgBorderBr = Op(BearFvgBrush, FvgBorderOp);
                bullFvgTxtBr    = Op(BullFvgBrush, FvgTextOp);   bearFvgTxtBr    = Op(BearFvgBrush, FvgTextOp);
                bullObBorderBr  = Op(BullObBrush, ObBorderOp);   bearObBorderBr  = Op(BearObBrush, ObBorderOp);
                bullObTxtBr     = Op(BullObBrush, ObTextOp);     bearObTxtBr     = Op(BearObBrush, ObTextOp);
                entryLineBr = Op(EntryBrush, LineOp); slLineBr = Op(SlBrush, LineOp); tpLineBr = Op(TpBrush, LineOp);
                lblTxtBr  = Op(LabelTextBrush, LabelTextOp);
                infoTxtBr = Op(InfoTextBrush, 100);

                sessFont = new SimpleFont("Arial", SessTextSize);
                fvgFont  = new SimpleFont("Arial", FvgTextSize);
                obFont   = new SimpleFont("Arial", ObTextSize);
                lblFont  = new SimpleFont("Arial", LabelTextSize);
                infoFont = new SimpleFont("Arial", InfoTextSize);
            }
            else if (State == State.Realtime)
            {
                if (entryOrder != null)
                    entryOrder = GetRealtimeOrder(entryOrder);
            }
        }

        // ───────────────────────────── helpers ─────────────────────────────
        private static int Mins(string s)
        {
            string[] p = (s ?? "0:0").Split(':');
            int h = p.Length > 0 ? int.Parse(p[0].Trim()) : 0;
            int m = p.Length > 1 ? int.Parse(p[1].Trim()) : 0;
            return (h * 60 + m) % 1440;
        }

        private static bool InWin(int m, int s, int e)
        {
            if (s == e) return false;
            return s < e ? (m >= s && m < e) : (m >= s || m < e);
        }

        private DateTime ToNY(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified),
                                            NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        private string SessionOf(DateTime ny)
        {
            int m = ny.Hour * 60 + ny.Minute;
            if (AsiaOn && InWin(m, asiaS, asiaE)) return "ASIA";
            if (NyOn && InWin(m, nyS, nyE)) return "NY";
            return "";
        }

        private static Brush Op(Brush b, int op)
        {
            if (b == null) return Brushes.Transparent;
            Brush c = b.Clone();
            c.Opacity = Math.Max(0, Math.Min(100, op)) / 100.0;
            c.Freeze();
            return c;
        }

        private double Rt(double p) { return Instrument.MasterInstrument.RoundToTickSize(p); }

        private string Lbl(string t, double px)
        {
            return ShowPrice ? t + " " + Instrument.MasterInstrument.FormatPrice(px) : t;
        }

        private int CalcQty()
        {
            if (Sizing == GfvgSizing.FixedQuantity) return Math.Max(1, FixedQty);
            double pv = Instrument.MasterInstrument.PointValue;
            if (pv <= 0 || SlPoints <= 0) return Math.Max(1, FixedQty);
            int q = (int)Math.Floor(RiskMoney / (SlPoints * pv) + 1e-9);
            return Math.Max(1, q);
        }

        // Last opposite-colour candle before the displacement candle. Bar offset (>= 2) or -1.
        private int FindOb(bool bull)
        {
            for (int k = 2; k <= 1 + ObLookback && k <= CurrentBar; k++)
            {
                if (bull && Close[k] < Open[k]) return k;
                if (!bull && Close[k] > Open[k]) return k;
            }
            return -1;
        }

        // ───────────────────────────── drawing ─────────────────────────────
        private void BoxText(string tag, string txt, int leftAgo, int rightAgo, double top, double bot,
                             GfvgTextPos pos, Brush br, SimpleFont font)
        {
            int col = (int)pos % 3, row = (int)pos / 3;
            int x = col == 0 ? leftAgo : col == 1 ? (leftAgo + rightAgo) / 2 : rightAgo;
            TextAlignment al = col == 0 ? TextAlignment.Left : col == 1 ? TextAlignment.Center : TextAlignment.Right;
            double y = row == 0 ? top : row == 1 ? (top + bot) / 2.0 : bot;
            int off = row == 0 ? -(int)font.Size : row == 2 ? (int)font.Size : 0;
            Draw.Text(this, tag, false, txt, x, y, off, br, font, al, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void DrawSessionBox()
        {
            if (!ShowSess || sessStartBar < 0) return;
            bool asia = sessName == "ASIA";
            string tag = "GFVG_S_" + sessStartBar;
            int left = CurrentBar - sessStartBar;
            Brush border = asia ? asiaBorderBr : nyBorderBr;
            NinjaTrader.NinjaScript.DrawingTools.Rectangle r =
                Draw.Rectangle(this, tag, false, left, sessHi, 0, sessLo, border, asia ? AsiaBrush : NyBrush, SessFillOp);
            r.OutlineStroke = new Stroke(border, SessBorderStyle, SessBorderWidth);
            if (SessTextOn)
                BoxText(tag + "_T", asia ? AsiaText : NyText, left, 0, sessHi, sessLo, SessTextPos,
                        asia ? asiaTxtBr : nyTxtBr, sessFont);
        }

        private void DrawFvgBox(int endAgo)
        {
            if (!ShowFvg || fvgId < 0) return;
            bool bull = fvgDir == 1;
            string tag = "GFVG_F_" + fvgId;
            int left = CurrentBar - fvgStartBar;
            Brush border = bull ? bullFvgBorderBr : bearFvgBorderBr;
            NinjaTrader.NinjaScript.DrawingTools.Rectangle r =
                Draw.Rectangle(this, tag, false, left, fvgTop, endAgo, fvgBot, border, bull ? BullFvgBrush : BearFvgBrush, FvgFillOp);
            r.OutlineStroke = new Stroke(border, FvgBorderStyle, FvgBorderWidth);
            if (FvgTextOn)
                BoxText(tag + "_T", bull ? BullFvgText : BearFvgText, left, endAgo, fvgTop, fvgBot, FvgTextPos,
                        bull ? bullFvgTxtBr : bearFvgTxtBr, fvgFont);
        }

        private void DrawObBox(int ob, bool bull)
        {
            string tag = "GFVG_O_" + CurrentBar;
            double top = High[ob], bot = Low[ob];
            Brush border = bull ? bullObBorderBr : bearObBorderBr;
            NinjaTrader.NinjaScript.DrawingTools.Rectangle r =
                Draw.Rectangle(this, tag, false, ob, top, -ObLength, bot, border, bull ? BullObBrush : BearObBrush, ObFillOp);
            r.OutlineStroke = new Stroke(border, ObBorderStyle, ObBorderWidth);
            if (ObTextOn)
                BoxText(tag + "_T", bull ? BullObText : BearObText, ob, -ObLength, top, bot, ObTextPos,
                        bull ? bullObTxtBr : bearObTxtBr, obFont);
        }

        private void DrawLabel(string tag, string txt, int ago, double y, Brush bg)
        {
            Draw.Text(this, tag, false, txt, ago, y, 0, lblTxtBr, lblFont, TextAlignment.Left,
                      Brushes.Transparent, bg, LabelBgOp);
        }

        private void DrawTradeLines(int endAgo, bool cancelled)
        {
            if (tradeStartBar < 0) return;
            string id = tradeStartBar.ToString();
            int startAgo = CurrentBar - tradeStartBar;
            if (ShowLines)
            {
                Draw.Line(this, "GFVG_E_" + id, false, startAgo, pEntry, endAgo, pEntry, entryLineBr,
                          cancelled ? DashStyleHelper.Dot : EntryStyle, EntryWidth);
                Draw.Line(this, "GFVG_SL_" + id, false, startAgo, curSL, endAgo, curSL, slLineBr, SlStyle, SlWidth);
                Draw.Line(this, "GFVG_TP_" + id, false, startAgo, pTP, endAgo, pTP, tpLineBr, TpStyle, TpWidth);
            }
            if (ShowLabels)
            {
                DrawLabel("GFVG_EL_" + id, entryLbl, endAgo, pEntry, EntryBrush);
                DrawLabel("GFVG_SLL_" + id, Lbl(Math.Abs(curSL - pSL) > TickSize / 2 ? TrailText : SlText + slTag, curSL), endAgo, curSL, SlBrush);
                DrawLabel("GFVG_TPL_" + id, Lbl(TpText, pTP), endAgo, pTP, TpBrush);
            }
            if (FvgStretch && fvgOfTrade)
                DrawFvgBox(endAgo);
        }

        private void EndTrade(string txt, bool cancelled)
        {
            if (tradeStartBar < 0) return;
            string id = tradeStartBar.ToString();
            if (cancelled && !KeepCancelled)
            {
                foreach (string t in new[] { "GFVG_E_", "GFVG_SL_", "GFVG_TP_", "GFVG_EL_", "GFVG_SLL_", "GFVG_TPL_" })
                    RemoveDrawObject(t + id);
                if (FvgStretch && fvgOfTrade) DrawFvgBox(0);
            }
            else
            {
                entryLbl = txt;
                DrawTradeLines(0, cancelled);
            }
            fvgOfTrade = false;
        }

        private void DrawInfo()
        {
            if (!ShowInfo) return;
            bool tfOk = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute && BarsPeriod.Value == 5;
            string txt = (TradeMode == GfvgTradeMode.Reverse ? "Gold FVG Bot (REVERSE)  " : "Gold FVG Bot  ") + Instrument.FullName
                       + "\nSession: " + (sessName == "" ? "-" : sessName)
                       + "\nTrades today: " + tradesToday + " / " + MaxTradesPerDay
                       + "\nQty / trade: " + CalcQty()
                       + "\nStatus: " + status
                       + (tfOk ? "" : "\n!! Use a 5 Minute chart !!");
            Draw.TextFixed(this, "GFVG_INFO", txt, InfoPosition, infoTxtBr, infoFont, Brushes.Gray, InfoBgBrush, InfoBgOp);
        }

        // ───────────────────────────── orders ─────────────────────────────
        private void CancelPending()
        {
            if (entryOrder != null)
                CancelOrder(entryOrder);
            pendDir = 0;
        }

        private void UpdateTrail(double px)
        {
            if (!UseTrail || posDir == 0 || Position.MarketPosition == MarketPosition.Flat) return;
            double ep = Position.AveragePrice;
            if (posDir == 1)
            {
                bestPx = Math.Max(bestPx, px);
                if (bestPx - ep >= TrailTrigger)
                {
                    double ns = Rt(bestPx - TrailDistance);
                    if (ns > curSL + TickSize / 2)
                    {
                        curSL = ns;
                        SetStopLoss(LongName, CalculationMode.Price, curSL, false);
                        status = "LONG open - trailing";
                    }
                }
            }
            else
            {
                bestPx = Math.Min(bestPx, px);
                if (ep - bestPx >= TrailTrigger)
                {
                    double ns = Rt(bestPx + TrailDistance);
                    if (ns < curSL - TickSize / 2)
                    {
                        curSL = ns;
                        SetStopLoss(ShortName, CalculationMode.Price, curSL, false);
                        status = "SHORT open - trailing";
                    }
                }
            }
        }

        // ───────────────────────────── main logic ─────────────────────────────
        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0 || CurrentBar < ObLookback + 3)
                return;

            // NinjaTrader time stamps a bar at its CLOSE
            DateTime closeNY = ToNY(Time[0]);
            DateTime openNY  = BarsPeriod.BarsPeriodType == BarsPeriodType.Minute
                             ? closeNY.AddMinutes(-BarsPeriod.Value) : closeNY;
            string cur  = SessionOf(openNY);
            string next = SessionOf(closeNY);                  // session of the next bar
            bool sessStarted   = cur != "" && cur != prevSess;
            bool lastBarOfSess = cur != "" && next != cur;

            // new trading day (starts 18:00 New York)
            DateTime tradingDay = openNY.AddHours(6).Date;
            if (tradingDay != lastTd) { tradesToday = 0; lastTd = tradingDay; }

            if (endPending)
            {
                endPending = false;
                EndTrade(endText, endCancelled);
            }

            // 1. trade finished?
            if (posDir != 0 && Position.MarketPosition == MarketPosition.Flat)
            {
                double pnl = SystemPerformance.AllTrades.Count > 0
                           ? SystemPerformance.AllTrades[SystemPerformance.AllTrades.Count - 1].ProfitCurrency : 0;
                EndTrade(ClosedText + " " + pnl.ToString("0.00") + " $", false);
                status = "Trade closed (" + pnl.ToString("0.00") + " $)";
                posDir = 0;
            }
            // 2. trailing stop at bar close (realtime also trails every tick in OnMarketData)
            else if (posDir != 0)
            {
                if (justFilled) justFilled = false;
                else UpdateTrail(posDir == 1 ? High[0] : Low[0]);
            }

            // 3. pending order: TP level reached before fill
            if (pendDir != 0 && CancelIfTpFirst && CurrentBar > placeBar &&
                ((pFvgDir == 1 && High[0] >= pEntry + TpPoints) || (pFvgDir == -1 && Low[0] <= pEntry - TpPoints)))
            {
                CancelPending();
                EndTrade(TradeMode == GfvgTradeMode.Reverse ? "CANCELLED (ran away before fill)" : "CANCELLED (TP hit before fill)", true);
                status = "Order cancelled - no more entries this session";
            }

            // 4. session start / session box
            if (sessStarted)
            {
                sessName = cur;
                sessStartBar = CurrentBar;
                sessHi = High[0];
                sessLo = Low[0];
                sessTraded = false;
                setupDone = false;
                if (pendDir == 0 && posDir == 0)
                    status = cur + " session - scanning for FVG";
            }
            if (cur != "")
            {
                sessHi = Math.Max(sessHi, High[0]);
                sessLo = Math.Min(sessLo, Low[0]);
                DrawSessionBox();
            }
            else
                sessName = "";

            // 5. first FVG + OB of the session
            if (cur != "" && !lastBarOfSess && !setupDone && CurrentBar - 2 >= sessStartBar)
            {
                bool bullGap = Low[0] > High[2] && Low[0] - High[2] >= MinFvg && Close[1] > Open[1];
                bool bearGap = High[0] < Low[2] && Low[2] - High[0] >= MinFvg && Close[1] < Open[1];
                int obB = FindOb(true), obS = FindOb(false);
                bool rev = TradeMode == GfvgTradeMode.Reverse;
                // bull FVG trades long in Normal mode, short in Reverse mode (and vice versa)
                bool bullOk = rev ? TradeDirection != GfvgDirection.LongOnly  : TradeDirection != GfvgDirection.ShortOnly;
                bool bearOk = rev ? TradeDirection != GfvgDirection.ShortOnly : TradeDirection != GfvgDirection.LongOnly;
                bool bullSetup = bullGap && bullOk && (!RequireOb || obB > 0);
                bool bearSetup = bearGap && bearOk && (!RequireOb || obS > 0);

                if (bullSetup || bearSetup)
                {
                    setupDone = true;
                    int d = bullSetup ? 1 : -1;
                    int ob = d == 1 ? obB : obS;
                    fvgId = CurrentBar;
                    fvgStartBar = CurrentBar - 2;
                    fvgDir = d;
                    fvgTop = d == 1 ? Low[0] : Low[2];
                    fvgBot = d == 1 ? High[2] : High[0];
                    DrawFvgBox(-FvgLength);
                    if (ShowOb && ob > 0)
                        DrawObBox(ob, d == 1);

                    bool canTrade = pendDir == 0 && posDir == 0 && Position.MarketPosition == MarketPosition.Flat
                                    && !sessTraded && tradesToday < MaxTradesPerDay;
                    if (!canTrade)
                        status = "First FVG marked - no entry (trade open or daily limit)";
                    else
                    {
                        int td = rev ? -d : d;           // trade direction
                        pEntry = Rt((fvgTop + fvgBot) / 2.0);
                        // SL = session low (buy) / session high (sell) or fixed points, whichever is closer to entry
                        double fixSL  = Rt(td == 1 ? pEntry - SlPoints : pEntry + SlPoints);
                        double sessSL = Rt(td == 1 ? sessLo - SlBuffer : sessHi + SlBuffer);
                        bool useSess  = SlMode == GfvgSlMode.CloserOfSessionHighLowAndFixed &&
                                        (td == 1 ? (sessSL > fixSL && sessSL < pEntry) : (sessSL < fixSL && sessSL > pEntry));
                        pSL    = useSess ? sessSL : fixSL;
                        slTag  = useSess ? (td == 1 ? " (sess low)" : " (sess high)") : "";
                        pTP    = Rt(td == 1 ? pEntry + TpPoints : pEntry - TpPoints);
                        curSL  = pSL;
                        int qty = CalcQty();
                        pendDir = td;
                        pFvgDir = d;
                        placeBar = CurrentBar;
                        tradeStartBar = CurrentBar;
                        fvgOfTrade = true;
                        entryLbl = Lbl(td == 1 ? (rev ? BuyStopText : BuyText) : (rev ? SellStopText : SellText), pEntry);
                        status = (td == 1 ? "BUY" : "SELL") + (rev ? " STOP" : " LIMIT") + " pending @ " + Instrument.MasterInstrument.FormatPrice(pEntry);
                        if (td == 1)
                        {
                            SetStopLoss(LongName, CalculationMode.Price, pSL, false);
                            SetProfitTarget(LongName, CalculationMode.Price, pTP);
                            entryOrder = rev ? EnterLongStopMarket(0, true, qty, pEntry, LongName)
                                             : EnterLongLimit(0, true, qty, pEntry, LongName);
                        }
                        else
                        {
                            SetStopLoss(ShortName, CalculationMode.Price, pSL, false);
                            SetProfitTarget(ShortName, CalculationMode.Price, pTP);
                            entryOrder = rev ? EnterShortStopMarket(0, true, qty, pEntry, ShortName)
                                             : EnterShortLimit(0, true, qty, pEntry, ShortName);
                        }
                    }
                }
            }

            // 6. session ends at the close of this bar
            if (lastBarOfSess)
            {
                if (pendDir != 0)
                {
                    CancelPending();
                    EndTrade("CANCELLED (session end)", true);
                    status = "Order cancelled - session ended";
                }
                if (CloseAtSessionEnd && posDir != 0)
                {
                    if (posDir == 1) ExitLong("Session end", LongName);
                    else ExitShort("Session end", ShortName);
                }
            }

            // 7. keep active drawings extended (SL line follows the trailing stop)
            if (pendDir != 0 || posDir != 0)
                DrawTradeLines(-LineExtend, false);

            prevSess = cur;
            DrawInfo();
        }

        // Realtime: trailing stop and TP-before-fill check on every trade tick
        protected override void OnMarketData(MarketDataEventArgs e)
        {
            if (State != State.Realtime || e.MarketDataType != MarketDataType.Last)
                return;
            double px = e.Price;
            if (posDir != 0)
                UpdateTrail(px);
            if (pendDir != 0 && CancelIfTpFirst &&
                ((pFvgDir == 1 && px >= pEntry + TpPoints) || (pFvgDir == -1 && px <= pEntry - TpPoints)))
            {
                CancelPending();
                endPending = true; endCancelled = true; endText = TradeMode == GfvgTradeMode.Reverse ? "CANCELLED (ran away before fill)" : "CANCELLED (TP hit before fill)";
                status = "Order cancelled - no more entries this session";
            }
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity,
            int filled, double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            if (order.Name != LongName && order.Name != ShortName)
                return;
            entryOrder = order;
            if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                if (pendDir != 0 && filled == 0)      // cancelled outside the strategy or rejected
                {
                    pendDir = 0;
                    endPending = true; endCancelled = true;
                    endText = orderState == OrderState.Rejected ? "REJECTED" : "CANCELLED";
                    status = "Order " + endText.ToLower();
                }
                entryOrder = null;
            }
            else if (orderState == OrderState.Filled)
                entryOrder = null;
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null) return;
            string n = execution.Order.Name;
            if ((n == LongName || n == ShortName) && posDir == 0)
            {
                posDir = n == LongName ? 1 : -1;
                pendDir = 0;
                sessTraded = true;
                tradesToday++;
                justFilled = true;
                curSL = pSL;
                bestPx = price;
                entryLbl = Lbl(FilledText, pEntry);
                status = posDir == 1 ? "LONG open" : "SHORT open";
            }
        }

        #region Properties
        // ───── 1. Sessions
        [NinjaScriptProperty]
        [Display(Name = "Trade Asia session", Order = 1, GroupName = "1. Sessions (New York time)")]
        public bool AsiaOn { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Asia start (HH:mm)", Order = 2, GroupName = "1. Sessions (New York time)")]
        public string AsiaStart { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Asia end (HH:mm)", Order = 3, GroupName = "1. Sessions (New York time)")]
        public string AsiaEnd { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York session", Order = 4, GroupName = "1. Sessions (New York time)")]
        public bool NyOn { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "New York start (HH:mm)", Order = 5, GroupName = "1. Sessions (New York time)")]
        public string NyStart { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "New York end (HH:mm)", Order = 6, GroupName = "1. Sessions (New York time)")]
        public string NyEnd { get; set; }

        // ───── 2. Risk
        [NinjaScriptProperty]
        [Display(Name = "Stop loss mode", Description = "Buy: SL = session low or entry - fixed points, whichever is closer. Sell: session high or entry + fixed points, whichever is closer.", Order = 0, GroupName = "2. Risk & trade management")]
        public GfvgSlMode SlMode { get; set; }

        [NinjaScriptProperty]
        [Range(0.01, double.MaxValue)]
        [Display(Name = "Stop loss fixed / maximum (points)", Order = 1, GroupName = "2. Risk & trade management")]
        public double SlPoints { get; set; }

        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Buffer beyond session high/low (points)", Order = 1, GroupName = "2. Risk & trade management")]
        public double SlBuffer { get; set; }

        [NinjaScriptProperty]
        [Range(0.01, double.MaxValue)]
        [Display(Name = "Take profit (points)", Order = 2, GroupName = "2. Risk & trade management")]
        public double TpPoints { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Use trailing stop", Order = 3, GroupName = "2. Risk & trade management")]
        public bool UseTrail { get; set; }

        [NinjaScriptProperty]
        [Range(0.01, double.MaxValue)]
        [Display(Name = "Trailing activates at profit (points)", Order = 4, GroupName = "2. Risk & trade management")]
        public double TrailTrigger { get; set; }

        [NinjaScriptProperty]
        [Range(0.01, double.MaxValue)]
        [Display(Name = "Trailing distance (points)", Description = "Set equal to the activation value for a pure break-even move.", Order = 5, GroupName = "2. Risk & trade management")]
        public double TrailDistance { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Position sizing", Order = 6, GroupName = "2. Risk & trade management")]
        public GfvgSizing Sizing { get; set; }

        [NinjaScriptProperty]
        [Range(1, double.MaxValue)]
        [Display(Name = "Risk per trade ($)", Order = 7, GroupName = "2. Risk & trade management")]
        public double RiskMoney { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Fixed quantity (contracts)", Order = 8, GroupName = "2. Risk & trade management")]
        public int FixedQty { get; set; }

        [NinjaScriptProperty]
        [Range(1, int.MaxValue)]
        [Display(Name = "Max trades per day", Order = 9, GroupName = "2. Risk & trade management")]
        public int MaxTradesPerDay { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Cancel pending order if price runs TP distance away before fill", Order = 10, GroupName = "2. Risk & trade management")]
        public bool CancelIfTpFirst { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Close open trade at session end", Order = 11, GroupName = "2. Risk & trade management")]
        public bool CloseAtSessionEnd { get; set; }

        // ───── 3. Setup
        [NinjaScriptProperty]
        [Range(0, double.MaxValue)]
        [Display(Name = "Minimum FVG size (points)", Order = 1, GroupName = "3. FVG / Order block")]
        public double MinFvg { get; set; }

        [NinjaScriptProperty]
        [Range(1, 10)]
        [Display(Name = "Order block lookback (candles)", Order = 2, GroupName = "3. FVG / Order block")]
        public int ObLookback { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Require order block", Order = 3, GroupName = "3. FVG / Order block")]
        public bool RequireOb { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Direction", Order = 4, GroupName = "3. FVG / Order block")]
        public GfvgDirection TradeDirection { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade mode", Description = "Normal: Bull FVG -> BUY LIMIT, Bear FVG -> SELL LIMIT at the FVG midpoint. Reverse: Bull FVG -> SELL STOP, Bear FVG -> BUY STOP at the same price.", Order = 5, GroupName = "3. FVG / Order block")]
        public GfvgTradeMode TradeMode { get; set; }

        // ───── 4. Session boxes
        [Display(Name = "Show session boxes", Order = 1, GroupName = "4. Drawing - Session boxes")]
        public bool ShowSess { get; set; }

        [XmlIgnore]
        [Display(Name = "Asia colour", Order = 2, GroupName = "4. Drawing - Session boxes")]
        public Brush AsiaBrush { get; set; }
        [Browsable(false)]
        public string AsiaBrushSerializable { get { return Serialize.BrushToString(AsiaBrush); } set { AsiaBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "NY colour", Order = 3, GroupName = "4. Drawing - Session boxes")]
        public Brush NyBrush { get; set; }
        [Browsable(false)]
        public string NyBrushSerializable { get { return Serialize.BrushToString(NyBrush); } set { NyBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Fill opacity (0-100)", Order = 4, GroupName = "4. Drawing - Session boxes")]
        public int SessFillOp { get; set; }

        [Range(0, 100)]
        [Display(Name = "Border opacity (0-100)", Order = 5, GroupName = "4. Drawing - Session boxes")]
        public int SessBorderOp { get; set; }

        [Display(Name = "Border style", Order = 6, GroupName = "4. Drawing - Session boxes")]
        public DashStyleHelper SessBorderStyle { get; set; }

        [Range(1, 10)]
        [Display(Name = "Border width", Order = 7, GroupName = "4. Drawing - Session boxes")]
        public int SessBorderWidth { get; set; }

        [Display(Name = "Show text", Order = 8, GroupName = "4. Drawing - Session boxes")]
        public bool SessTextOn { get; set; }

        [Display(Name = "Asia text", Order = 9, GroupName = "4. Drawing - Session boxes")]
        public string AsiaText { get; set; }

        [Display(Name = "NY text", Order = 10, GroupName = "4. Drawing - Session boxes")]
        public string NyText { get; set; }

        [Range(6, 40)]
        [Display(Name = "Text size", Order = 11, GroupName = "4. Drawing - Session boxes")]
        public int SessTextSize { get; set; }

        [Range(0, 100)]
        [Display(Name = "Text opacity (0-100)", Order = 12, GroupName = "4. Drawing - Session boxes")]
        public int SessTextOp { get; set; }

        [Display(Name = "Text position", Order = 13, GroupName = "4. Drawing - Session boxes")]
        public GfvgTextPos SessTextPos { get; set; }

        // ───── 5. FVG box
        [Display(Name = "Show FVG box", Order = 1, GroupName = "5. Drawing - FVG box")]
        public bool ShowFvg { get; set; }

        [XmlIgnore]
        [Display(Name = "Bull FVG colour", Order = 2, GroupName = "5. Drawing - FVG box")]
        public Brush BullFvgBrush { get; set; }
        [Browsable(false)]
        public string BullFvgBrushSerializable { get { return Serialize.BrushToString(BullFvgBrush); } set { BullFvgBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bear FVG colour", Order = 3, GroupName = "5. Drawing - FVG box")]
        public Brush BearFvgBrush { get; set; }
        [Browsable(false)]
        public string BearFvgBrushSerializable { get { return Serialize.BrushToString(BearFvgBrush); } set { BearFvgBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Fill opacity (0-100)", Order = 4, GroupName = "5. Drawing - FVG box")]
        public int FvgFillOp { get; set; }

        [Range(0, 100)]
        [Display(Name = "Border opacity (0-100)", Order = 5, GroupName = "5. Drawing - FVG box")]
        public int FvgBorderOp { get; set; }

        [Display(Name = "Border style", Order = 6, GroupName = "5. Drawing - FVG box")]
        public DashStyleHelper FvgBorderStyle { get; set; }

        [Range(1, 10)]
        [Display(Name = "Border width", Order = 7, GroupName = "5. Drawing - FVG box")]
        public int FvgBorderWidth { get; set; }

        [Display(Name = "Show text", Order = 8, GroupName = "5. Drawing - FVG box")]
        public bool FvgTextOn { get; set; }

        [Display(Name = "Bull FVG text", Order = 9, GroupName = "5. Drawing - FVG box")]
        public string BullFvgText { get; set; }

        [Display(Name = "Bear FVG text", Order = 10, GroupName = "5. Drawing - FVG box")]
        public string BearFvgText { get; set; }

        [Range(6, 40)]
        [Display(Name = "Text size", Order = 11, GroupName = "5. Drawing - FVG box")]
        public int FvgTextSize { get; set; }

        [Range(0, 100)]
        [Display(Name = "Text opacity (0-100)", Order = 12, GroupName = "5. Drawing - FVG box")]
        public int FvgTextOp { get; set; }

        [Display(Name = "Text position", Order = 13, GroupName = "5. Drawing - FVG box")]
        public GfvgTextPos FvgTextPos { get; set; }

        [Range(0, 400)]
        [Display(Name = "Box length (bars after FVG)", Order = 14, GroupName = "5. Drawing - FVG box")]
        public int FvgLength { get; set; }

        [Display(Name = "Stretch FVG box until the trade ends", Order = 15, GroupName = "5. Drawing - FVG box")]
        public bool FvgStretch { get; set; }

        // ───── 6. OB box
        [Display(Name = "Show OB box", Order = 1, GroupName = "6. Drawing - Order block box")]
        public bool ShowOb { get; set; }

        [XmlIgnore]
        [Display(Name = "Bullish OB colour", Order = 2, GroupName = "6. Drawing - Order block box")]
        public Brush BullObBrush { get; set; }
        [Browsable(false)]
        public string BullObBrushSerializable { get { return Serialize.BrushToString(BullObBrush); } set { BullObBrush = Serialize.StringToBrush(value); } }

        [XmlIgnore]
        [Display(Name = "Bearish OB colour", Order = 3, GroupName = "6. Drawing - Order block box")]
        public Brush BearObBrush { get; set; }
        [Browsable(false)]
        public string BearObBrushSerializable { get { return Serialize.BrushToString(BearObBrush); } set { BearObBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Fill opacity (0-100)", Order = 4, GroupName = "6. Drawing - Order block box")]
        public int ObFillOp { get; set; }

        [Range(0, 100)]
        [Display(Name = "Border opacity (0-100)", Order = 5, GroupName = "6. Drawing - Order block box")]
        public int ObBorderOp { get; set; }

        [Display(Name = "Border style", Order = 6, GroupName = "6. Drawing - Order block box")]
        public DashStyleHelper ObBorderStyle { get; set; }

        [Range(1, 10)]
        [Display(Name = "Border width", Order = 7, GroupName = "6. Drawing - Order block box")]
        public int ObBorderWidth { get; set; }

        [Display(Name = "Show text", Order = 8, GroupName = "6. Drawing - Order block box")]
        public bool ObTextOn { get; set; }

        [Display(Name = "Bull OB text", Order = 9, GroupName = "6. Drawing - Order block box")]
        public string BullObText { get; set; }

        [Display(Name = "Bear OB text", Order = 10, GroupName = "6. Drawing - Order block box")]
        public string BearObText { get; set; }

        [Range(6, 40)]
        [Display(Name = "Text size", Order = 11, GroupName = "6. Drawing - Order block box")]
        public int ObTextSize { get; set; }

        [Range(0, 100)]
        [Display(Name = "Text opacity (0-100)", Order = 12, GroupName = "6. Drawing - Order block box")]
        public int ObTextOp { get; set; }

        [Display(Name = "Text position", Order = 13, GroupName = "6. Drawing - Order block box")]
        public GfvgTextPos ObTextPos { get; set; }

        [Range(0, 400)]
        [Display(Name = "Box length (bars after FVG)", Order = 14, GroupName = "6. Drawing - Order block box")]
        public int ObLength { get; set; }

        // ───── 7. Lines
        [Display(Name = "Show lines", Order = 1, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public bool ShowLines { get; set; }

        [XmlIgnore]
        [Display(Name = "Entry colour", Order = 2, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public Brush EntryBrush { get; set; }
        [Browsable(false)]
        public string EntryBrushSerializable { get { return Serialize.BrushToString(EntryBrush); } set { EntryBrush = Serialize.StringToBrush(value); } }

        [Display(Name = "Entry style", Order = 3, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public DashStyleHelper EntryStyle { get; set; }

        [Range(1, 10)]
        [Display(Name = "Entry width", Order = 4, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public int EntryWidth { get; set; }

        [XmlIgnore]
        [Display(Name = "SL colour", Order = 5, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public Brush SlBrush { get; set; }
        [Browsable(false)]
        public string SlBrushSerializable { get { return Serialize.BrushToString(SlBrush); } set { SlBrush = Serialize.StringToBrush(value); } }

        [Display(Name = "SL style", Order = 6, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public DashStyleHelper SlStyle { get; set; }

        [Range(1, 10)]
        [Display(Name = "SL width", Order = 7, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public int SlWidth { get; set; }

        [XmlIgnore]
        [Display(Name = "TP colour", Order = 8, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public Brush TpBrush { get; set; }
        [Browsable(false)]
        public string TpBrushSerializable { get { return Serialize.BrushToString(TpBrush); } set { TpBrush = Serialize.StringToBrush(value); } }

        [Display(Name = "TP style", Order = 9, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public DashStyleHelper TpStyle { get; set; }

        [Range(1, 10)]
        [Display(Name = "TP width", Order = 10, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public int TpWidth { get; set; }

        [Range(0, 100)]
        [Display(Name = "Line opacity (0-100)", Order = 11, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public int LineOp { get; set; }

        [Range(0, 400)]
        [Display(Name = "Extend lines right (bars)", Order = 12, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public int LineExtend { get; set; }

        [Display(Name = "Keep lines of cancelled orders (dotted)", Order = 13, GroupName = "7. Drawing - Entry / SL / TP lines")]
        public bool KeepCancelled { get; set; }

        // ───── 8. Labels
        [Display(Name = "Show labels", Order = 1, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public bool ShowLabels { get; set; }

        [Display(Name = "Show price in labels", Order = 2, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public bool ShowPrice { get; set; }

        [Range(6, 40)]
        [Display(Name = "Label text size", Order = 3, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public int LabelTextSize { get; set; }

        [Range(0, 100)]
        [Display(Name = "Background opacity (0-100)", Order = 4, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public int LabelBgOp { get; set; }

        [XmlIgnore]
        [Display(Name = "Text colour", Order = 5, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public Brush LabelTextBrush { get; set; }
        [Browsable(false)]
        public string LabelTextBrushSerializable { get { return Serialize.BrushToString(LabelTextBrush); } set { LabelTextBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Text opacity (0-100)", Order = 6, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public int LabelTextOp { get; set; }

        [Display(Name = "Buy entry text", Order = 7, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string BuyText { get; set; }

        [Display(Name = "Sell entry text", Order = 8, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string SellText { get; set; }

        [Display(Name = "Buy entry text (reverse)", Order = 8, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string BuyStopText { get; set; }

        [Display(Name = "Sell entry text (reverse)", Order = 8, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string SellStopText { get; set; }

        [Display(Name = "Filled text", Order = 9, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string FilledText { get; set; }

        [Display(Name = "SL text", Order = 10, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string SlText { get; set; }

        [Display(Name = "Trailing SL text", Order = 11, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string TrailText { get; set; }

        [Display(Name = "TP text", Order = 12, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string TpText { get; set; }

        [Display(Name = "Closed text", Order = 13, GroupName = "8. Drawing - Entry / SL / TP labels")]
        public string ClosedText { get; set; }

        // ───── 9. Info panel
        [Display(Name = "Show info panel", Order = 1, GroupName = "9. Info panel")]
        public bool ShowInfo { get; set; }

        [Display(Name = "Position", Order = 2, GroupName = "9. Info panel")]
        public TextPosition InfoPosition { get; set; }

        [Range(6, 40)]
        [Display(Name = "Text size", Order = 3, GroupName = "9. Info panel")]
        public int InfoTextSize { get; set; }

        [XmlIgnore]
        [Display(Name = "Background colour", Order = 4, GroupName = "9. Info panel")]
        public Brush InfoBgBrush { get; set; }
        [Browsable(false)]
        public string InfoBgBrushSerializable { get { return Serialize.BrushToString(InfoBgBrush); } set { InfoBgBrush = Serialize.StringToBrush(value); } }

        [Range(0, 100)]
        [Display(Name = "Background opacity (0-100)", Order = 5, GroupName = "9. Info panel")]
        public int InfoBgOp { get; set; }

        [XmlIgnore]
        [Display(Name = "Text colour", Order = 6, GroupName = "9. Info panel")]
        public Brush InfoTextBrush { get; set; }
        [Browsable(false)]
        public string InfoTextBrushSerializable { get { return Serialize.BrushToString(InfoTextBrush); } set { InfoTextBrush = Serialize.StringToBrush(value); } }
        #endregion
    }
}
