//+------------------------------------------------------------------+
//|                                   XAUUSD_H4Bias_M5Pullback.mq5   |
//|  Trend-pullback EA for gold:                                     |
//|    - H4 decides the bias (buy-only / sell-only / no trade)       |
//|    - M5 times the entry on a pullback into the EMA zone          |
//|    - Fixed % risk, partial at 1R, break-even, ATR trailing       |
//|    - Daily / weekly loss limits, session, spread & news filters  |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "1.00"
#property description "XAUUSD: H4 trend bias + M5 pullback entry. Works for both buys and sells."

#include <Trade/Trade.mqh>

//=== Bias (higher timeframe) ========================================
input group "=== Bias (higher timeframe) ==="
input ENUM_TIMEFRAMES InpBiasTF        = PERIOD_H4;
input int             InpBiasFastEMA   = 50;
input int             InpBiasSlowEMA   = 200;
input int             InpBiasSlopeBars = 3;     // fast EMA must rise/fall over N bars
input int             InpADXPeriod     = 14;
input double          InpMinADX        = 20.0;  // min H4 ADX (0 = off)

//=== Entry (lower timeframe) ========================================
input group "=== Entry (lower timeframe) ==="
input ENUM_TIMEFRAMES InpEntryTF       = PERIOD_M5;
input int             InpEntryFastEMA  = 21;
input int             InpEntrySlowEMA  = 50;
input int             InpRSIPeriod     = 14;
input int             InpATRPeriod     = 14;
input int             InpPullbackBars  = 8;     // pullback must touch fast EMA within N bars
input int             InpSwingBars     = 10;    // bars scanned for swing high/low (SL)
input double          InpMaxChaseATR   = 1.0;   // skip if trigger close is > X*ATR from fast EMA

//=== Risk & exits ===================================================
input group "=== Risk & exits ==="
input double InpRiskPercent    = 0.5;   // % of balance risked per trade
input double InpRewardRisk     = 2.0;   // TP = RR x SL distance
input double InpSLBufferATR    = 0.2;   // buffer beyond swing (x ATR)
input double InpMinSLATR       = 1.0;   // min SL distance (x ATR)
input double InpMaxSLATR       = 3.5;   // skip trade if SL wider than this (x ATR)
input bool   InpUsePartial     = true;
input double InpPartialAtR     = 1.0;   // at +X R: close part and move SL to break-even
input double InpPartialPercent = 50.0;  // % of volume closed at partial
input double InpBELockR        = 0.1;   // SL moved to entry +/- X R (covers costs)
input bool   InpUseTrailing    = true;
input double InpTrailATR       = 2.0;   // ATR trailing distance after break-even

//=== Account protection =============================================
input group "=== Account protection ==="
input int    InpMaxTradesPerDay    = 2;
input double InpDailyLossLimitPct  = 2.0;   // stop for the day at -X%
input double InpWeeklyLossLimitPct = 4.0;   // stop for the week at -X%
input double InpWeeklyTargetPct    = 0.0;   // stop for the week at +X% (0 = off)
input double InpMaxSpreadPrice     = 0.50;  // max spread in price units ($)

//=== Sessions =======================================================
input group "=== Sessions (UTC hours) ==="
input bool InpUseSessions     = true;
input int  InpLondonStartUTC  = 7;
input int  InpLondonEndUTC    = 11;
input int  InpNYStartUTC      = 13;
input int  InpNYEndUTC        = 17;
input bool InpAutoGMTOffset   = true;   // live: detect broker GMT offset automatically
input int  InpServerGMTOffset = 2;      // used in Strategy Tester / when auto is off

//=== News ===========================================================
input group "=== News filter (MT5 calendar, live only) ==="
input bool InpUseNewsFilter  = true;
input int  InpNewsMinsBefore = 30;
input int  InpNewsMinsAfter  = 30;

//=== Weekend ========================================================
input group "=== Weekend ==="
input bool InpCloseOnFriday      = true;
input int  InpFridayCloseHourUTC = 20;

//=== General ========================================================
input group "=== General ==="
input ulong  InpMagic    = 20261206;
input string InpComment  = "XAU_H4M5";
input int    InpSlippage = 30;          // max deviation in points
input bool   InpShowPanel = true;

//--- globals
CTrade   trade;
int      hBiasFast = INVALID_HANDLE, hBiasSlow = INVALID_HANDLE, hADX = INVALID_HANDLE;
int      hFast = INVALID_HANDLE, hSlow = INVALID_HANDLE, hRSI = INVALID_HANDLE, hATR = INVALID_HANDLE;
datetime lastBarTime   = 0;
datetime newsCacheTime = 0;
datetime newsTimes[];
string   lastStatus    = "";

//+------------------------------------------------------------------+
int OnInit()
{
   if(StringFind(_Symbol, "XAU") < 0 && StringFind(_Symbol, "GOLD") < 0)
      Print("Warning: this EA is designed for XAUUSD, running on ", _Symbol);

   if(InpRewardRisk <= 0 || InpRiskPercent <= 0)
   {
      Print("RewardRisk and RiskPercent must be > 0");
      return INIT_PARAMETERS_INCORRECT;
   }

   hBiasFast = iMA(_Symbol, InpBiasTF, InpBiasFastEMA, 0, MODE_EMA, PRICE_CLOSE);
   hBiasSlow = iMA(_Symbol, InpBiasTF, InpBiasSlowEMA, 0, MODE_EMA, PRICE_CLOSE);
   hADX      = iADX(_Symbol, InpBiasTF, InpADXPeriod);
   hFast     = iMA(_Symbol, InpEntryTF, InpEntryFastEMA, 0, MODE_EMA, PRICE_CLOSE);
   hSlow     = iMA(_Symbol, InpEntryTF, InpEntrySlowEMA, 0, MODE_EMA, PRICE_CLOSE);
   hRSI      = iRSI(_Symbol, InpEntryTF, InpRSIPeriod, PRICE_CLOSE);
   hATR      = iATR(_Symbol, InpEntryTF, InpATRPeriod);

   if(hBiasFast == INVALID_HANDLE || hBiasSlow == INVALID_HANDLE || hADX == INVALID_HANDLE ||
      hFast == INVALID_HANDLE || hSlow == INVALID_HANDLE || hRSI == INVALID_HANDLE || hATR == INVALID_HANDLE)
   {
      Print("Failed to create indicator handles, error ", GetLastError());
      return INIT_FAILED;
   }

   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpSlippage);
   trade.SetTypeFillingBySymbol(_Symbol);
   return INIT_SUCCEEDED;
}

//+------------------------------------------------------------------+
void OnDeinit(const int reason)
{
   if(hBiasFast != INVALID_HANDLE) IndicatorRelease(hBiasFast);
   if(hBiasSlow != INVALID_HANDLE) IndicatorRelease(hBiasSlow);
   if(hADX      != INVALID_HANDLE) IndicatorRelease(hADX);
   if(hFast     != INVALID_HANDLE) IndicatorRelease(hFast);
   if(hSlow     != INVALID_HANDLE) IndicatorRelease(hSlow);
   if(hRSI      != INVALID_HANDLE) IndicatorRelease(hRSI);
   if(hATR      != INVALID_HANDLE) IndicatorRelease(hATR);
   Comment("");
}

//+------------------------------------------------------------------+
void OnTick()
{
   if(IsFridayClose())
   {
      CloseAll("Friday close");
      SetStatus("Weekend: flat until Monday");
      return;
   }

   ManagePositions();

   datetime bt = iTime(_Symbol, InpEntryTF, 0);
   if(bt == 0 || bt == lastBarTime) return;
   lastBarTime = bt;

   int bias = GetBias();
   string biasTxt = bias == 1 ? "BULLISH (buys only)" : bias == -1 ? "BEARISH (sells only)" : "NEUTRAL (no trades)";

   if(HasOpenPosition())               { SetStatus(biasTxt + " | managing open trade"); return; }
   if(!InSession())                    { SetStatus(biasTxt + " | outside session"); return; }
   if(SpreadPrice() > InpMaxSpreadPrice){ SetStatus(biasTxt + " | spread too wide"); return; }
   if(NewsBlocked())                   { SetStatus(biasTxt + " | high-impact USD news window"); return; }
   string why;
   if(!RiskLimitsOK(why))              { SetStatus(biasTxt + " | " + why); return; }
   if(bias == 0)                       { SetStatus(biasTxt); return; }

   double swingSL = 0, atr = 0;
   int sig = GetEntrySignal(bias, swingSL, atr);
   if(sig != 0)
      OpenTrade(sig, swingSL, atr);
   else
      SetStatus(biasTxt + " | waiting for M5 pullback + trigger");
}

//+------------------------------------------------------------------+
//| Helpers                                                          |
//+------------------------------------------------------------------+
double Buf(const int handle, const int buffer, const int shift)
{
   double v[1];
   if(CopyBuffer(handle, buffer, shift, 1, v) != 1) return EMPTY_VALUE;
   return v[0];
}

double NormalizePrice(const double p)
{
   double ts = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(ts <= 0) ts = _Point;
   return NormalizeDouble(MathRound(p / ts) * ts, _Digits);
}

double SpreadPrice()
{
   return SymbolInfoDouble(_Symbol, SYMBOL_ASK) - SymbolInfoDouble(_Symbol, SYMBOL_BID);
}

int GMTOffsetHours()
{
   if(InpAutoGMTOffset && !MQLInfoInteger(MQL_TESTER))
      return (int)MathRound((double)(TimeTradeServer() - TimeGMT()) / 3600.0);
   return InpServerGMTOffset;
}

datetime NowUTC() { return TimeTradeServer() - GMTOffsetHours() * 3600; }

bool InSession()
{
   if(!InpUseSessions) return true;
   MqlDateTime t;
   TimeToStruct(NowUTC(), t);
   int h = t.hour;
   return (h >= InpLondonStartUTC && h < InpLondonEndUTC) ||
          (h >= InpNYStartUTC     && h < InpNYEndUTC);
}

bool IsFridayClose()
{
   if(!InpCloseOnFriday) return false;
   MqlDateTime t;
   TimeToStruct(NowUTC(), t);
   return t.day_of_week == 5 && t.hour >= InpFridayCloseHourUTC;
}

bool IsOurPosition()
{
   return PositionGetString(POSITION_SYMBOL) == _Symbol &&
          (ulong)PositionGetInteger(POSITION_MAGIC) == InpMagic;
}

bool HasOpenPosition()
{
   for(int i = PositionsTotal() - 1; i >= 0; i--)
      if(PositionGetTicket(i) > 0 && IsOurPosition()) return true;
   return false;
}

void CloseAll(const string reason)
{
   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      ulong ticket = PositionGetTicket(i);
      if(ticket == 0 || !IsOurPosition()) continue;
      if(trade.PositionClose(ticket))
         PrintFormat("Closed #%I64u (%s)", ticket, reason);
   }
}

//+------------------------------------------------------------------+
//| H4 bias: 1 = bullish, -1 = bearish, 0 = no trade                 |
//+------------------------------------------------------------------+
int GetBias()
{
   double fast1  = Buf(hBiasFast, 0, 1);
   double slow1  = Buf(hBiasSlow, 0, 1);
   double fastN  = Buf(hBiasFast, 0, 1 + InpBiasSlopeBars);
   double close1 = iClose(_Symbol, InpBiasTF, 1);
   if(fast1 == EMPTY_VALUE || slow1 == EMPTY_VALUE || fastN == EMPTY_VALUE || close1 == 0) return 0;

   if(InpMinADX > 0)
   {
      double adx = Buf(hADX, 0, 1);  // buffer 0 = main ADX line
      if(adx == EMPTY_VALUE || adx < InpMinADX) return 0;
   }

   if(close1 > fast1 && fast1 > slow1 && fast1 > fastN) return  1;
   if(close1 < fast1 && fast1 < slow1 && fast1 < fastN) return -1;
   return 0;
}

//+------------------------------------------------------------------+
//| M5 entry: pullback into EMA zone, then a momentum trigger candle |
//| Returns direction (1/-1) or 0; fills swing SL level and ATR.      |
//+------------------------------------------------------------------+
int GetEntrySignal(const int bias, double &swingSL, double &atrOut)
{
   int n = MathMax(InpPullbackBars, InpSwingBars) + 3;
   double fast[], slow[], rsi[], atr[];
   MqlRates r[];
   ArraySetAsSeries(fast, true);
   ArraySetAsSeries(slow, true);
   ArraySetAsSeries(rsi, true);
   ArraySetAsSeries(atr, true);
   ArraySetAsSeries(r, true);

   if(CopyBuffer(hFast, 0, 0, n, fast) != n) return 0;
   if(CopyBuffer(hSlow, 0, 0, n, slow) != n) return 0;
   if(CopyBuffer(hRSI, 0, 0, 3, rsi)   != 3) return 0;
   if(CopyBuffer(hATR, 0, 0, 2, atr)   != 2) return 0;
   if(CopyRates(_Symbol, InpEntryTF, 0, n, r) != n) return 0;

   double a = atr[1];
   if(a <= 0) return 0;
   atrOut = a;

   bool touched = false, broken = false;

   if(bias == 1)
   {
      // M5 trend must agree with H4
      if(fast[1] <= slow[1]) return 0;

      // pullback: price dipped to the fast EMA, but no close below the slow EMA
      for(int i = 1; i <= InpPullbackBars; i++)
      {
         if(r[i].low <= fast[i])   touched = true;
         if(r[i].close < slow[i])  broken  = true;
      }
      if(!touched || broken) return 0;

      // trigger: bullish candle closing above fast EMA and previous high, RSI turning up through 50
      bool trigger = r[1].close > r[1].open &&
                     r[1].close > fast[1] &&
                     r[1].close > r[2].high &&
                     rsi[1] > 50.0 && rsi[1] > rsi[2];
      if(!trigger) return 0;
      if(r[1].close - fast[1] > InpMaxChaseATR * a) return 0;   // do not chase

      double lo = r[1].low;
      for(int i = 1; i <= InpSwingBars; i++) lo = MathMin(lo, r[i].low);
      swingSL = lo - InpSLBufferATR * a;
      return 1;
   }

   if(bias == -1)
   {
      if(fast[1] >= slow[1]) return 0;

      for(int i = 1; i <= InpPullbackBars; i++)
      {
         if(r[i].high >= fast[i])  touched = true;
         if(r[i].close > slow[i])  broken  = true;
      }
      if(!touched || broken) return 0;

      bool trigger = r[1].close < r[1].open &&
                     r[1].close < fast[1] &&
                     r[1].close < r[2].low &&
                     rsi[1] < 50.0 && rsi[1] < rsi[2];
      if(!trigger) return 0;
      if(fast[1] - r[1].close > InpMaxChaseATR * a) return 0;

      double hi = r[1].high;
      for(int i = 1; i <= InpSwingBars; i++) hi = MathMax(hi, r[i].high);
      swingSL = hi + InpSLBufferATR * a;
      return -1;
   }
   return 0;
}

//+------------------------------------------------------------------+
//| Position sizing: risk a fixed % of balance                       |
//+------------------------------------------------------------------+
double CalcLots(const int dir, const double price, const double sl)
{
   double riskMoney = AccountInfoDouble(ACCOUNT_BALANCE) * InpRiskPercent / 100.0;
   double pnl1Lot = 0;
   ENUM_ORDER_TYPE type = dir == 1 ? ORDER_TYPE_BUY : ORDER_TYPE_SELL;
   if(!OrderCalcProfit(type, _Symbol, 1.0, price, sl, pnl1Lot)) return 0;
   double loss1Lot = MathAbs(pnl1Lot);
   if(loss1Lot <= 0) return 0;

   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double minV = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   double maxV = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   if(step <= 0) step = 0.01;

   double lots = MathFloor((riskMoney / loss1Lot) / step) * step;
   if(lots < minV)
   {
      PrintFormat("Skip: required lot %.4f < min lot %.2f (balance too small for this risk %%)", lots, minV);
      return 0;
   }
   lots = MathMin(lots, maxV);

   double margin = 0;
   if(OrderCalcMargin(type, _Symbol, lots, price, margin) &&
      margin > AccountInfoDouble(ACCOUNT_MARGIN_FREE))
   {
      Print("Skip: not enough free margin");
      return 0;
   }

   int volDigits = (int)MathMax(0, MathRound(-MathLog10(step)));
   return NormalizeDouble(lots, volDigits);
}

//+------------------------------------------------------------------+
void OpenTrade(const int dir, const double swingSL, const double atr)
{
   double price  = dir == 1 ? SymbolInfoDouble(_Symbol, SYMBOL_ASK) : SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double slDist = dir == 1 ? price - swingSL : swingSL - price;

   if(slDist < InpMinSLATR * atr) slDist = InpMinSLATR * atr;
   if(slDist > InpMaxSLATR * atr)
   {
      PrintFormat("Skip: SL distance %.2f > %.1f x ATR (%.2f)", slDist, InpMaxSLATR, atr);
      return;
   }

   double stopsLevel = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;
   if(slDist <= stopsLevel) slDist = stopsLevel + 10 * _Point;

   double sl = NormalizePrice(dir == 1 ? price - slDist : price + slDist);
   double tp = NormalizePrice(dir == 1 ? price + slDist * InpRewardRisk : price - slDist * InpRewardRisk);

   double lots = CalcLots(dir, price, sl);
   if(lots <= 0) return;

   bool ok = dir == 1 ? trade.Buy(lots, _Symbol, price, sl, tp, InpComment)
                      : trade.Sell(lots, _Symbol, price, sl, tp, InpComment);
   if(ok && (trade.ResultRetcode() == TRADE_RETCODE_DONE || trade.ResultRetcode() == TRADE_RETCODE_PLACED))
      PrintFormat("%s %.2f lots @ %.2f  SL %.2f  TP %.2f  (risk %.2f%%)",
                  dir == 1 ? "BUY" : "SELL", lots, price, sl, tp, InpRiskPercent);
   else
      PrintFormat("Order failed: retcode %u (%s)", trade.ResultRetcode(), trade.ResultRetcodeDescription());
}

//+------------------------------------------------------------------+
//| Is a stop level far enough from current price to be accepted?    |
//+------------------------------------------------------------------+
bool StopAllowed(const bool isBuy, const double newSL)
{
   double stopsLvl  = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL);
   double freezeLvl = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_FREEZE_LEVEL);
   double minDist   = MathMax(stopsLvl, freezeLvl) * _Point;
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   return isBuy ? (bid - newSL > minDist) : (newSL - ask > minDist);
}

//+------------------------------------------------------------------+
//| Break-even + partial at 1R, then ATR trailing                    |
//| Initial risk R is recovered from TP (TP = entry +/- RR * R).     |
//+------------------------------------------------------------------+
void ManagePositions()
{
   double atr = Buf(hATR, 0, 1);
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK);

   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      ulong ticket = PositionGetTicket(i);
      if(ticket == 0 || !IsOurPosition()) continue;

      bool   isBuy = PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY;
      double open  = PositionGetDouble(POSITION_PRICE_OPEN);
      double sl    = PositionGetDouble(POSITION_SL);
      double tp    = PositionGetDouble(POSITION_TP);
      double vol   = PositionGetDouble(POSITION_VOLUME);
      if(tp <= 0) continue;

      double R = MathAbs(tp - open) / InpRewardRisk;
      if(R <= 0) continue;

      double price      = isBuy ? bid : ask;
      double profitDist = isBuy ? price - open : open - price;
      bool   beDone     = isBuy ? (sl >= open) : (sl > 0 && sl <= open);

      // Stage 1: move to break-even (+ small lock) and bank a partial
      if(!beDone)
      {
         if(profitDist < InpPartialAtR * R) continue;

         double beSL = NormalizePrice(isBuy ? open + InpBELockR * R : open - InpBELockR * R);
         if(!StopAllowed(isBuy, beSL)) continue;
         if(!trade.PositionModify(ticket, beSL, tp)) continue;   // SL first, so a failed partial never repeats

         if(InpUsePartial && InpPartialPercent > 0)
         {
            double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
            double minV = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
            int    volDigits = (int)MathMax(0, MathRound(-MathLog10(step)));
            double closeVol  = NormalizeDouble(MathFloor(vol * InpPartialPercent / 100.0 / step) * step, volDigits);
            if(closeVol >= minV && vol - closeVol >= minV)
               trade.PositionClosePartial(ticket, closeVol);
         }
         continue;
      }

      // Stage 2: trail the runner with ATR
      if(InpUseTrailing && atr != EMPTY_VALUE && atr > 0)
      {
         double trail = NormalizePrice(isBuy ? price - InpTrailATR * atr : price + InpTrailATR * atr);
         double minStep = 0.1 * atr;  // avoid modifying on every tick
         bool better = isBuy ? (trail > sl + minStep) : (trail < sl - minStep);
         if(better && StopAllowed(isBuy, trail))
            trade.PositionModify(ticket, trail, tp);
      }
   }
}

//+------------------------------------------------------------------+
//| Account protection: trades/day, daily & weekly limits            |
//+------------------------------------------------------------------+
double ClosedPnLSince(const datetime from, int &entries)
{
   entries = 0;
   double pnl = 0;
   if(!HistorySelect(from, TimeCurrent() + 60)) return 0;
   int total = HistoryDealsTotal();
   for(int i = 0; i < total; i++)
   {
      ulong t = HistoryDealGetTicket(i);
      if(t == 0) continue;
      if(HistoryDealGetString(t, DEAL_SYMBOL) != _Symbol) continue;
      if((ulong)HistoryDealGetInteger(t, DEAL_MAGIC) != InpMagic) continue;
      if(HistoryDealGetInteger(t, DEAL_ENTRY) == DEAL_ENTRY_IN) entries++;
      pnl += HistoryDealGetDouble(t, DEAL_PROFIT) +
             HistoryDealGetDouble(t, DEAL_SWAP) +
             HistoryDealGetDouble(t, DEAL_COMMISSION);
   }
   return pnl;
}

double FloatingPnL()
{
   double f = 0;
   for(int i = PositionsTotal() - 1; i >= 0; i--)
      if(PositionGetTicket(i) > 0 && IsOurPosition())
         f += PositionGetDouble(POSITION_PROFIT) + PositionGetDouble(POSITION_SWAP);
   return f;
}

bool RiskLimitsOK(string &why)
{
   double bal = AccountInfoDouble(ACCOUNT_BALANCE);
   double flo = FloatingPnL();

   int dayEntries = 0, wkEntries = 0;
   double dayClosed = ClosedPnLSince(iTime(_Symbol, PERIOD_D1, 0), dayEntries);
   double wkClosed  = ClosedPnLSince(iTime(_Symbol, PERIOD_W1, 0), wkEntries);

   double dayStartBal = bal - dayClosed;
   double wkStartBal  = bal - wkClosed;
   if(dayStartBal <= 0 || wkStartBal <= 0) { why = "invalid balance"; return false; }

   double dayPct = (dayClosed + flo) / dayStartBal * 100.0;
   double wkPct  = (wkClosed  + flo) / wkStartBal  * 100.0;

   if(dayEntries >= InpMaxTradesPerDay)                       { why = "max trades for today reached"; return false; }
   if(InpDailyLossLimitPct  > 0 && dayPct <= -InpDailyLossLimitPct)  { why = StringFormat("daily loss limit hit (%.2f%%)", dayPct); return false; }
   if(InpWeeklyLossLimitPct > 0 && wkPct  <= -InpWeeklyLossLimitPct) { why = StringFormat("weekly loss limit hit (%.2f%%)", wkPct); return false; }
   if(InpWeeklyTargetPct    > 0 && wkPct  >=  InpWeeklyTargetPct)    { why = StringFormat("weekly target reached (+%.2f%%)", wkPct); return false; }
   return true;
}

//+------------------------------------------------------------------+
//| High-impact USD news filter (MT5 economic calendar).             |
//| The calendar is not available in the Strategy Tester.            |
//+------------------------------------------------------------------+
void RefreshNews(const datetime now)
{
   newsCacheTime = now;
   ArrayResize(newsTimes, 0);
   MqlCalendarValue vals[];
   if(!CalendarValueHistory(vals, now - 86400, now + 86400, NULL, "USD")) return;
   for(int i = 0; i < ArraySize(vals); i++)
   {
      MqlCalendarEvent ev;
      if(!CalendarEventById(vals[i].event_id, ev)) continue;
      if(ev.importance != CALENDAR_IMPORTANCE_HIGH) continue;
      int k = ArraySize(newsTimes);
      ArrayResize(newsTimes, k + 1);
      newsTimes[k] = vals[i].time;   // trade-server time
   }
}

bool NewsBlocked()
{
   if(!InpUseNewsFilter || MQLInfoInteger(MQL_TESTER)) return false;
   datetime now = TimeTradeServer();
   if(now - newsCacheTime > 900) RefreshNews(now);
   for(int i = 0; i < ArraySize(newsTimes); i++)
      if(now >= newsTimes[i] - InpNewsMinsBefore * 60 && now <= newsTimes[i] + InpNewsMinsAfter * 60)
         return true;
   return false;
}

//+------------------------------------------------------------------+
void SetStatus(const string s)
{
   if(!InpShowPanel || s == lastStatus) return;
   lastStatus = s;
   Comment("XAUUSD H4-bias / M5-pullback EA\n",
           "Status: ", s, "\n",
           "Risk/trade: ", DoubleToString(InpRiskPercent, 2), "%   RR: 1:", DoubleToString(InpRewardRisk, 1));
}
//+------------------------------------------------------------------+
