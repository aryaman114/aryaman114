//+------------------------------------------------------------------+
//|                                        XAUUSD_ICT_H4Bias_M5.mq5  |
//|  ICT-style EA for gold (no moving averages):                     |
//|    H4  : bias from market structure (BOS) + premium / discount   |
//|    M15 : intraday bias from the last market structure shift (MSS)|
//|    M5  : liquidity sweep -> MSS with displacement -> FVG entry   |
//|    When: Asia kill zone and New York kill zone only (NY time)    |
//|    Risk: fixed %, partial + break-even at 1R, structure trailing |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "2.10"
#property description "XAUUSD ICT model: H4 structure bias + intraday MSS bias, M5 sweep + MSS + FVG entry, Asia & NY kill zones."

#include <Trade/Trade.mqh>

enum ENUM_RISK_MODE
{
   RISK_PERCENT     = 0,   // % of balance per trade
   RISK_FIXED_MONEY = 1    // Fixed amount (account currency) per trade
};

enum ENUM_BIAS_MODE
{
   BIAS_H4_AND_MSS = 0,   // H4 bias AND intraday MSS must agree
   BIAS_MSS_ONLY   = 1,   // Intraday MSS only
   BIAS_H4_ONLY    = 2    // H4 only
};

enum ENUM_TP_MODE
{
   TP_FIXED_RR  = 0,   // Fixed reward:risk
   TP_LIQUIDITY = 1    // Opposing liquidity (fallback to fixed RR)
};

//=== H4 bias ========================================================
input group "=== H4 bias: market structure ==="
input ENUM_TIMEFRAMES InpBiasTF             = PERIOD_H4;
input int             InpBiasBars           = 300;   // H4 bars scanned for structure
input int             InpBiasSwingStrength  = 2;     // fractal swing: bars on each side
input bool            InpUsePremiumDiscount = true;  // buy only in discount, sell only in premium

//=== M5 entry =======================================================
input group "=== Intraday bias: market structure shift (MSS) ==="
input ENUM_BIAS_MODE  InpBiasMode      = BIAS_H4_AND_MSS;
input ENUM_TIMEFRAMES InpMSSTF         = PERIOD_M15;   // timeframe that decides the intraday bias
input int             InpMSSBars       = 400;          // bars scanned for intraday structure
input int             InpMSSSwing      = 2;            // fractal swing: bars on each side
input int             InpMSSMaxAgeHrs  = 0;            // intraday bias expires N hours after its MSS (0 = never)
input bool            InpDrawMSS       = true;         // draw every intraday MSS on the chart

input group "=== M5 entry: sweep -> MSS -> FVG ==="
input ENUM_TIMEFRAMES InpEntryTF          = PERIOD_M5;
input int             InpSwingStrength    = 2;     // M5 fractal swing: bars on each side
input int             InpSetupBars        = 24;    // sweep must be within the last N bars
input int             InpLiquidityBars    = 48;    // look-back for swept swing + MSS swing
input int             InpATRPeriod        = 14;
input double          InpDisplacementATR  = 1.2;   // min body of a displacement candle (x ATR)
input double          InpMinFVGATR        = 0.15;  // min FVG size (x ATR)
input double          InpFVGEntryLevel    = 0.5;   // 0 = near edge, 0.5 = CE (50%), 1 = far edge
input int             InpOrderExpiryBars  = 12;    // cancel unfilled limit after N bars

//=== Risk & exits ===================================================
input group "=== Risk & reward ==="
input ENUM_RISK_MODE InpRiskMode        = RISK_PERCENT;
input double       InpRiskPercent       = 0.5;   // risk per trade, % of balance (RISK_PERCENT)
input double       InpRiskMoney         = 50.0;  // risk per trade, money (RISK_FIXED_MONEY)
input double       InpRewardRisk        = 1.0;   // reward : risk  (1.0 = 1:1, 2.0 = 1:2)
input ENUM_TP_MODE InpTPMode            = TP_FIXED_RR;
input double       InpMinRR             = 1.0;   // liquidity mode: min RR to use the target
input double       InpMaxRR             = 5.0;   // liquidity mode: cap
input int          InpTargetBars        = 96;    // liquidity mode: look-back for opposing liquidity
input double       InpSLBufferATR       = 0.1;   // SL beyond the sweep wick (x ATR)
input double       InpMinSLATR          = 0.5;   // min SL distance (x ATR)
input double       InpMaxSLATR          = 4.0;   // skip if SL wider (x ATR)
input bool         InpUsePartial        = false;  // off for 1:1 (TP is already at 1R)
input double       InpPartialAtR        = 1.0;   // at +X R: SL to break-even (+ partial if on); >= RR = never
input double       InpPartialPercent    = 50.0;
input double       InpBELockR           = 0.1;   // SL to entry +/- X R
input bool         InpUseStructureTrail = true;  // trail behind M5 swing lows/highs after BE

//=== Account protection =============================================
input group "=== Account protection ==="
input bool   InpOneTradePerSession  = true;
input int    InpMaxTradesPerDay     = 2;
input double InpDailyLossLimitPct   = 2.0;
input double InpWeeklyLossLimitPct  = 4.0;
input double InpWeeklyTargetPct     = 0.0;   // 0 = off
input double InpMaxSpreadPrice      = 0.50;  // max spread in price units ($)

//=== Sessions =======================================================
input group "=== Kill zones (New York time, DST automatic) ==="
input bool   InpTradeAsia          = true;
input string InpAsiaStart          = "20:00";
input string InpAsiaEnd            = "00:00";
input bool   InpTradeNY            = true;
input string InpNYStart            = "07:00";
input string InpNYEnd              = "10:00";
input bool   InpCancelAtSessionEnd = true;   // delete unfilled orders when the kill zone ends
input bool   InpAutoGMTOffset      = true;   // live: detect broker offset automatically
input int    InpServerGMTOffset    = 2;      // tester: broker GMT offset in (US) winter
input bool   InpServerFollowsUSDST = true;   // tester: broker adds +1h during US DST (GMT+2/+3)

//=== News ===========================================================
input group "=== News filter (MT5 calendar, live only) ==="
input bool InpUseNewsFilter  = true;
input int  InpNewsMinsBefore = 30;
input int  InpNewsMinsAfter  = 30;

//=== Weekend ========================================================
input group "=== Weekend ==="
input bool   InpCloseOnFriday   = true;
input string InpFridayCloseNY   = "15:00";   // NY time

//=== General ========================================================
input group "=== General ==="
input ulong  InpMagic       = 20261207;
input string InpComment     = "XAU_ICT";
input int    InpSlippage    = 30;
input bool   InpDrawSetups  = true;
input bool   InpShowPanel   = true;

//--- setup container
struct Setup
{
   int      dir;
   double   entry, sl, tp;
   double   fvgTop, fvgBot, mssLevel, sweepPrice;
   datetime fvgTime, mssSwingTime, mssTime, sweepTime;
};

//--- last market structure shift on a timeframe
struct MSSInfo
{
   int      dir;         // 1 = bullish MSS, -1 = bearish MSS, 0 = none
   double   level;       // swing that was broken
   datetime swingTime;   // time of that swing
   datetime time;        // candle that closed through it
};

//--- globals
CTrade   trade;
int      hATR = INVALID_HANDLE;
datetime lastBarTime = 0;
datetime newsCacheTime = 0;
datetime newsTimes[];
int      asiaS, asiaE, nyS, nyE, friM;
string   lastTradedSession = "";
string   stBias = "", stSess = "", stMsg = "";
uint     lastPanelMs = 0;
datetime lastMSSDrawn = 0;

//+------------------------------------------------------------------+
int ParseHM(const string s)
{
   string p[];
   if(StringSplit(s, ':', p) != 2) return -1;
   int h = (int)StringToInteger(p[0]), m = (int)StringToInteger(p[1]);
   if(h < 0 || h > 23 || m < 0 || m > 59) return -1;
   return h * 60 + m;
}

int OnInit()
{
   if(StringFind(_Symbol, "XAU") < 0 && StringFind(_Symbol, "GOLD") < 0)
      Print("Warning: this EA is designed for XAUUSD, running on ", _Symbol);

   asiaS = ParseHM(InpAsiaStart); asiaE = ParseHM(InpAsiaEnd);
   nyS   = ParseHM(InpNYStart);   nyE   = ParseHM(InpNYEnd);
   friM  = ParseHM(InpFridayCloseNY);
   if(asiaS < 0 || asiaE < 0 || nyS < 0 || nyE < 0 || friM < 0)
   {
      Print("Session times must be HH:MM");
      return INIT_PARAMETERS_INCORRECT;
   }
   if((InpRiskMode == RISK_PERCENT && InpRiskPercent <= 0) ||
      (InpRiskMode == RISK_FIXED_MONEY && InpRiskMoney <= 0) ||
      InpRewardRisk <= 0 || InpSwingStrength < 1 || InpBiasSwingStrength < 1 || InpMSSSwing < 1)
   {
      Print("Risk, reward:risk and swing settings must be > 0");
      return INIT_PARAMETERS_INCORRECT;
   }
   GlobalVariablesDeleteAll("ICT_RM_", TimeCurrent() - 30 * 86400);   // tidy old trade records

   hATR = iATR(_Symbol, InpEntryTF, InpATRPeriod);
   if(hATR == INVALID_HANDLE) return INIT_FAILED;

   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpSlippage);
   trade.SetTypeFillingBySymbol(_Symbol);
   return INIT_SUCCEEDED;
}

void OnDeinit(const int reason)
{
   if(hATR != INVALID_HANDLE) IndicatorRelease(hATR);
   ObjectsDeleteAll(0, "ICT_");
   Comment("");
}

//+------------------------------------------------------------------+
void OnTick()
{
   if(IsFridayClose())
   {
      DeletePendings("Friday close");
      CloseAll("Friday close");
      SetStatus("Weekend: flat until next week");
      return;
   }

   ManagePositions();   // partial + break-even (every tick)
   ManagePendings();    // expiry / kill zone end / target already hit
   UpdatePanel(false);  // live risk / reward panel (max once per second)

   datetime bt = iTime(_Symbol, InpEntryTF, 0);
   if(bt == 0 || bt == lastBarTime) return;
   lastBarTime = bt;

   TrailStructure();    // once per M5 bar

   double eq = 0, eqI = 0;
   MSSInfo im;
   int h4    = GetBias(eq);
   int intra = GetStructure(InpMSSTF, InpMSSBars, InpMSSSwing, eqI, im);
   bool stale = InpMSSMaxAgeHrs > 0 && im.time > 0 &&
                TimeCurrent() - (im.time + PeriodSeconds(InpMSSTF)) > InpMSSMaxAgeHrs * 3600;
   if(stale) intra = 0;
   if(InpDrawMSS && im.dir != 0 && im.time != lastMSSDrawn) { DrawMSS(im); lastMSSDrawn = im.time; }

   int bias = InpBiasMode == BIAS_H4_ONLY  ? h4 :
              InpBiasMode == BIAS_MSS_ONLY ? intra :
              (h4 == intra ? h4 : 0);

   string tfName = StringSubstr(EnumToString(InpMSSTF), 7);
   string biasTxt = "H4       : " + (h4 == 1 ? "BULLISH" : h4 == -1 ? "BEARISH" : "no clear structure");
   if(eq > 0) biasTxt += StringFormat("  (EQ %.2f)", eq);
   biasTxt += "\nIntraday : " + (intra == 1 ? "BULLISH" : intra == -1 ? "BEARISH" : stale ? "expired" : "no MSS yet");
   if(im.dir != 0)
      biasTxt += StringFormat("  (%s MSS %s %.2f at %s)", tfName, im.dir == 1 ? "up" : "down", im.level,
                              TimeToString(im.time, TIME_DATE | TIME_MINUTES));
   string modeTxt = InpBiasMode == BIAS_H4_ONLY ? "H4 only" : InpBiasMode == BIAS_MSS_ONLY ? "MSS only" : "H4 + MSS agree";
   biasTxt += "\nTrade    : " + (bias == 1 ? "BUYS ONLY" : bias == -1 ? "SELLS ONLY" :
                                 InpBiasMode == BIAS_H4_AND_MSS && h4 != 0 && intra != 0 ? "NO TRADE (H4 and MSS disagree)" : "NO TRADE") +
              "  [" + modeTxt + "]";

   int sess = CurrentSession();
   string sessTxt = sess == 1 ? "Asia KZ" : sess == 2 ? "New York KZ" : "outside kill zones";

   if(HasOpenPosition() || HasPending()) { SetStatus(biasTxt, sessTxt, "managing order/trade"); return; }
   if(sess == 0)                          { SetStatus(biasTxt, sessTxt, "waiting for kill zone"); return; }
   if(InpOneTradePerSession && lastTradedSession == SessionKey(sess))
                                          { SetStatus(biasTxt, sessTxt, "already traded this session"); return; }
   if(SpreadPrice() > InpMaxSpreadPrice)  { SetStatus(biasTxt, sessTxt, "spread too wide"); return; }
   if(NewsBlocked())                      { SetStatus(biasTxt, sessTxt, "high-impact USD news"); return; }
   string why;
   if(!RiskLimitsOK(why))                 { SetStatus(biasTxt, sessTxt, why); return; }
   if(bias == 0)                          { SetStatus(biasTxt, sessTxt, "no trade: bias not aligned"); return; }

   Setup s;
   if(FindSetup(bias, eq, s))
   {
      double riskM = 0, rewardM = 0;
      if(PlaceOrder(s, riskM, rewardM))
      {
         lastTradedSession = SessionKey(sess);
         if(InpDrawSetups) DrawSetup(s, riskM, rewardM);
         SetStatus(biasTxt, sessTxt, "limit order placed");
      }
   }
   else
      SetStatus(biasTxt, sessTxt, "hunting: sweep -> MSS -> FVG");
}

//+------------------------------------------------------------------+
//| Time helpers: server -> UTC -> New York (US DST automatic)       |
//+------------------------------------------------------------------+
datetime NthSundayUTC(const int year, const int month, const int n, const int hourUTC)
{
   MqlDateTime d;
   ZeroMemory(d);
   d.year = year; d.mon = month; d.day = 1;
   datetime first = StructToTime(d);
   MqlDateTime fd;
   TimeToStruct(first, fd);
   int add = (7 - fd.day_of_week) % 7 + 7 * (n - 1);
   return first + add * 86400 + hourUTC * 3600;
}

bool IsUSDST(const datetime utc)
{
   MqlDateTime t;
   TimeToStruct(utc, t);
   datetime start = NthSundayUTC(t.year, 3, 2, 7);    // 2nd Sunday of March, 02:00 EST
   datetime end   = NthSundayUTC(t.year, 11, 1, 6);   // 1st Sunday of November, 02:00 EDT
   return utc >= start && utc < end;
}

int GMTOffsetHours()
{
   if(InpAutoGMTOffset && !MQLInfoInteger(MQL_TESTER))
      return (int)MathRound((double)(TimeTradeServer() - TimeGMT()) / 3600.0);
   int off = InpServerGMTOffset;
   if(InpServerFollowsUSDST && IsUSDST(TimeTradeServer() - InpServerGMTOffset * 3600)) off += 1;
   return off;
}

datetime NowUTC()            { return TimeTradeServer() - GMTOffsetHours() * 3600; }
datetime ToNY(datetime utc)  { return utc + (IsUSDST(utc) ? -4 : -5) * 3600; }

bool InWindow(const int m, const int s, const int e)
{
   if(s < e) return m >= s && m < e;
   return m >= s || m < e;          // window crosses midnight
}

int CurrentSession()   // 1 = Asia, 2 = New York, 0 = none
{
   MqlDateTime t;
   TimeToStruct(ToNY(NowUTC()), t);
   int m = t.hour * 60 + t.min;
   if(InpTradeAsia && InWindow(m, asiaS, asiaE)) return 1;
   if(InpTradeNY   && InWindow(m, nyS, nyE))     return 2;
   return 0;
}

string SessionKey(const int sess)
{
   return TimeToString(ToNY(NowUTC()), TIME_DATE) + "_" + IntegerToString(sess);
}

bool IsFridayClose()
{
   if(!InpCloseOnFriday) return false;
   MqlDateTime t;
   TimeToStruct(ToNY(NowUTC()), t);
   return t.day_of_week == 5 && t.hour * 60 + t.min >= friM;
}

//+------------------------------------------------------------------+
//| General helpers                                                  |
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

double SpreadPrice() { return SymbolInfoDouble(_Symbol, SYMBOL_ASK) - SymbolInfoDouble(_Symbol, SYMBOL_BID); }

bool IsOurPosition()
{
   return PositionGetString(POSITION_SYMBOL) == _Symbol && (ulong)PositionGetInteger(POSITION_MAGIC) == InpMagic;
}

bool IsOurOrder()
{
   return OrderGetString(ORDER_SYMBOL) == _Symbol && (ulong)OrderGetInteger(ORDER_MAGIC) == InpMagic;
}

bool HasOpenPosition()
{
   for(int i = PositionsTotal() - 1; i >= 0; i--)
      if(PositionGetTicket(i) > 0 && IsOurPosition()) return true;
   return false;
}

bool HasPending()
{
   for(int i = OrdersTotal() - 1; i >= 0; i--)
      if(OrderGetTicket(i) > 0 && IsOurOrder()) return true;
   return false;
}

void CloseAll(const string reason)
{
   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      ulong t = PositionGetTicket(i);
      if(t > 0 && IsOurPosition() && trade.PositionClose(t))
         PrintFormat("Closed #%I64u (%s)", t, reason);
   }
}

void DeletePendings(const string reason)
{
   for(int i = OrdersTotal() - 1; i >= 0; i--)
   {
      ulong t = OrderGetTicket(i);
      if(t > 0 && IsOurOrder() && trade.OrderDelete(t))
         PrintFormat("Deleted order #%I64u (%s)", t, reason);
   }
}

double VolumeStepDigits(const double step) { return MathMax(0, MathRound(-MathLog10(step))); }

//+------------------------------------------------------------------+
//| Fractal swings. Arrays are series (index 0 = newest).            |
//| minIdx = newest index that may be used to confirm a swing.       |
//+------------------------------------------------------------------+
bool IsSwingHigh(const MqlRates &r[], const int i, const int k, const int n, const int minIdx)
{
   if(i - k < minIdx || i + k >= n) return false;
   for(int j = 1; j <= k; j++)
      if(r[i - j].high >= r[i].high || r[i + j].high > r[i].high) return false;
   return true;
}

bool IsSwingLow(const MqlRates &r[], const int i, const int k, const int n, const int minIdx)
{
   if(i - k < minIdx || i + k >= n) return false;
   for(int j = 1; j <= k; j++)
      if(r[i - j].low <= r[i].low || r[i + j].low < r[i].low) return false;
   return true;
}

//+------------------------------------------------------------------+
//| Market structure on any timeframe.                               |
//| Walks closed candles oldest -> newest; a close above the last    |
//| swing high = bullish break, below the last swing low = bearish.  |
//| A break AGAINST the current trend is a market structure shift    |
//| (MSS); a break WITH the trend is a break of structure (BOS).     |
//| Returns the trend; m = the latest MSS; eq = 50% of the range.    |
//+------------------------------------------------------------------+
int GetStructure(const ENUM_TIMEFRAMES tf, const int bars, const int k, double &eq, MSSInfo &m)
{
   eq = 0;
   ZeroMemory(m);
   MqlRates h[];
   ArraySetAsSeries(h, true);
   int n = CopyRates(_Symbol, tf, 1, bars, h);   // closed bars only
   if(n < 4 * k + 10) return 0;

   double sh = 0, sl = 0;
   int shIdx = -1, slIdx = -1;
   bool shBroken = true, slBroken = true;
   int trend = 0;

   for(int t = n - 1; t >= 0; t--)
   {
      int c = t + k;   // candidate swing that becomes confirmed at bar t
      if(c < n)
      {
         if(IsSwingHigh(h, c, k, n, 0)) { sh = h[c].high; shIdx = c; shBroken = false; }
         if(IsSwingLow(h, c, k, n, 0))  { sl = h[c].low;  slIdx = c; slBroken = false; }
      }
      if(!shBroken && h[t].close > sh)
      {
         if(trend != 1) { m.dir = 1; m.level = sh; m.swingTime = h[shIdx].time; m.time = h[t].time; }
         trend = 1; shBroken = true;
      }
      if(!slBroken && h[t].close < sl)
      {
         if(trend != -1) { m.dir = -1; m.level = sl; m.swingTime = h[slIdx].time; m.time = h[t].time; }
         trend = -1; slBroken = true;
      }
   }

   if(trend == 1 && slIdx >= 0)
   {
      double hi = h[slIdx].high;
      for(int i = slIdx; i >= 0; i--) hi = MathMax(hi, h[i].high);
      eq = (hi + sl) / 2.0;
   }
   else if(trend == -1 && shIdx >= 0)
   {
      double lo = h[shIdx].low;
      for(int i = shIdx; i >= 0; i--) lo = MathMin(lo, h[i].low);
      eq = (sh + lo) / 2.0;
   }
   return trend;
}

// H4 bias (premium / discount from its dealing range)
int GetBias(double &eq)
{
   MSSInfo m;
   return GetStructure(InpBiasTF, InpBiasBars, InpBiasSwingStrength, eq, m);
}

//+------------------------------------------------------------------+
//| M5 ICT setup on the last closed candle (index 1 = MSS candle).   |
//|  1. Sweep: lowest low (buys) of the last N bars took out an      |
//|     older swing low (sell-side liquidity).                       |
//|  2. MSS: candle 1 is the FIRST close above the swing high that   |
//|     formed before the sweep.                                     |
//|  3. Displacement: a strong-bodied candle in the move up.         |
//|  4. FVG: newest bullish fair value gap inside that move.         |
//|  Entry = limit in FVG, SL beyond the sweep, TP by RR/liquidity.  |
//+------------------------------------------------------------------+
bool FindSetup(const int bias, const double eq, Setup &s)
{
   int k = InpSwingStrength;
   int n = InpSetupBars + MathMax(InpLiquidityBars, InpTargetBars) + 2 * k + 5;
   MqlRates r[];
   ArraySetAsSeries(r, true);
   if(CopyRates(_Symbol, InpEntryTF, 0, n, r) != n) return false;
   double atr = Buf(hATR, 0, 1);
   if(atr == EMPTY_VALUE || atr <= 0) return false;

   int d = bias;
   int sIdx = -1;
   double ext = d == 1 ? DBL_MAX : -DBL_MAX;

   // 1. sweep candle = extreme of the setup window (excluding the MSS candle)
   for(int i = 2; i <= InpSetupBars; i++)
   {
      if(d == 1  && r[i].low  < ext) { ext = r[i].low;  sIdx = i; }
      if(d == -1 && r[i].high > ext) { ext = r[i].high; sIdx = i; }
   }
   if(sIdx < 0) return false;

   //    ...and it must have taken an older swing (liquidity)
   bool swept = false;
   int last = MathMin(sIdx + InpLiquidityBars, n - k - 1);
   for(int j = sIdx + 1; j <= last; j++)
   {
      if(d == 1  && IsSwingLow(r, j, k, n, 1)  && r[j].low  > ext) { swept = true; break; }
      if(d == -1 && IsSwingHigh(r, j, k, n, 1) && r[j].high < ext) { swept = true; break; }
   }
   if(!swept) return false;

   // 2. MSS level = most recent opposite swing before the sweep
   int hIdx = -1;
   for(int j = sIdx + 1; j <= last; j++)
   {
      if(d == 1  && IsSwingHigh(r, j, k, n, 1)) { hIdx = j; break; }
      if(d == -1 && IsSwingLow(r, j, k, n, 1))  { hIdx = j; break; }
   }
   if(hIdx < 0) return false;
   double level = d == 1 ? r[hIdx].high : r[hIdx].low;

   if(d == 1  && r[1].close <= level) return false;
   if(d == -1 && r[1].close >= level) return false;
   for(int i = 2; i < sIdx; i++)   // candle 1 must be the first close through the level
   {
      if(d == 1  && r[i].close > level) return false;
      if(d == -1 && r[i].close < level) return false;
   }

   // 3. displacement
   double maxBody = 0;
   for(int i = 1; i < sIdx; i++)
   {
      double body = (r[i].close - r[i].open) * d;
      if(body > maxBody) maxBody = body;
   }
   if(maxBody < InpDisplacementATR * atr) return false;

   // 4. fair value gap inside the displacement leg (newest first)
   int f = -1;
   for(int i = 1; i + 2 <= sIdx; i++)
   {
      double gap = d == 1 ? r[i].low - r[i + 2].high : r[i + 2].low - r[i].high;
      if(gap >= InpMinFVGATR * atr) { f = i; break; }
   }
   if(f < 0) return false;

   double top = d == 1 ? r[f].low      : r[f + 2].low;    // edge nearest to price
   double bot = d == 1 ? r[f + 2].high : r[f].high;       // far edge
   double entry = d == 1 ? top - InpFVGEntryLevel * (top - bot)
                         : bot + InpFVGEntryLevel * (top - bot);
   double sl = d == 1 ? ext - InpSLBufferATR * atr : ext + InpSLBufferATR * atr;

   double R = (entry - sl) * d;
   if(R < InpMinSLATR * atr) { R = InpMinSLATR * atr; sl = entry - d * R; }
   if(R > InpMaxSLATR * atr)
   {
      PrintFormat("Setup skipped: SL %.2f wider than %.1f x ATR", R, InpMaxSLATR);
      return false;
   }

   // premium / discount on the H4 dealing range
   if(InpUsePremiumDiscount && eq > 0)
   {
      if(d == 1  && entry > eq) { Print("Setup skipped: buy entry is in H4 premium"); return false; }
      if(d == -1 && entry < eq) { Print("Setup skipped: sell entry is in H4 discount"); return false; }
   }

   double tp = entry + d * InpRewardRisk * R;
   if(InpTPMode == TP_LIQUIDITY)
   {
      double tgt = d == 1 ? -DBL_MAX : DBL_MAX;
      int lastT = MathMin(sIdx + InpTargetBars, n - 1);
      for(int i = sIdx + 1; i <= lastT; i++)
         tgt = d == 1 ? MathMax(tgt, r[i].high) : MathMin(tgt, r[i].low);
      tgt -= d * 0.1 * atr;   // front-run the liquidity slightly
      double rr = (tgt - entry) * d / R;
      if(rr >= InpMinRR) tp = entry + d * MathMin(rr, InpMaxRR) * R;
   }

   s.dir = d;
   s.entry = NormalizePrice(entry);
   s.sl = NormalizePrice(sl);
   s.tp = NormalizePrice(tp);
   s.fvgTop = MathMax(top, bot);
   s.fvgBot = MathMin(top, bot);
   s.fvgTime = r[f + 2].time;
   s.mssLevel = level;
   s.mssSwingTime = r[hIdx].time;
   s.mssTime = r[1].time;
   s.sweepPrice = ext;
   s.sweepTime = r[sIdx].time;
   return true;
}

//+------------------------------------------------------------------+
//| Risk & reward                                                    |
//+------------------------------------------------------------------+
double RiskMoney()
{
   if(InpRiskMode == RISK_FIXED_MONEY) return InpRiskMoney;
   return AccountInfoDouble(ACCOUNT_BALANCE) * InpRiskPercent / 100.0;
}

// money P/L of moving `lots` from price a to price b in direction dir
double MoneyMove(const int dir, const double lots, const double a, const double b)
{
   double v = 0;
   if(!OrderCalcProfit(dir == 1 ? ORDER_TYPE_BUY : ORDER_TYPE_SELL, _Symbol, lots, a, b, v)) return 0;
   return v;
}

string Money(const double v)
{
   return (v < 0 ? "-" : "+") + AccountInfoString(ACCOUNT_CURRENCY) + " " + DoubleToString(MathAbs(v), 2);
}

double CalcLots(const int dir, const double price, const double sl)
{
   double riskMoney = RiskMoney();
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
      PrintFormat("Skip: lot %.4f < min lot %.2f (balance too small for this risk %%)", lots, minV);
      return 0;
   }
   lots = MathMin(lots, maxV);

   double margin = 0;
   if(OrderCalcMargin(type, _Symbol, lots, price, margin) && margin > AccountInfoDouble(ACCOUNT_MARGIN_FREE))
   {
      Print("Skip: not enough free margin");
      return 0;
   }
   return NormalizeDouble(lots, (int)VolumeStepDigits(step));
}

bool PlaceOrder(const Setup &s, double &riskM, double &rewardM)
{
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double minDist = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;

   if(s.dir == 1 && s.entry >= ask - minDist)  { Print("Skip: price already inside FVG entry"); return false; }
   if(s.dir == -1 && s.entry <= bid + minDist) { Print("Skip: price already inside FVG entry"); return false; }

   double lots = CalcLots(s.dir, s.entry, s.sl);
   if(lots <= 0) return false;

   bool ok = s.dir == 1
             ? trade.BuyLimit(lots, s.entry, _Symbol, s.sl, s.tp, ORDER_TIME_GTC, 0, InpComment)
             : trade.SellLimit(lots, s.entry, _Symbol, s.sl, s.tp, ORDER_TIME_GTC, 0, InpComment);
   if(ok && (trade.ResultRetcode() == TRADE_RETCODE_DONE || trade.ResultRetcode() == TRADE_RETCODE_PLACED))
   {
      riskM   = -MoneyMove(s.dir, lots, s.entry, s.sl);
      rewardM =  MoneyMove(s.dir, lots, s.entry, s.tp);
      double rr = riskM > 0 ? rewardM / riskM : 0;
      // position id = opening order ticket: remember the planned money risk for the panel
      GlobalVariableSet("ICT_RM_" + IntegerToString((long)trade.ResultOrder()), riskM);
      PrintFormat("%s LIMIT %.2f lots @ %.2f  SL %.2f  TP %.2f | RISK %s  REWARD %s  (1:%.1f) | sweep %.2f, MSS %.2f, FVG %.2f-%.2f",
                  s.dir == 1 ? "BUY" : "SELL", lots, s.entry, s.sl, s.tp,
                  Money(-riskM), Money(rewardM), rr,
                  s.sweepPrice, s.mssLevel, s.fvgBot, s.fvgTop);
      return true;
   }
   PrintFormat("Order failed: retcode %u (%s)", trade.ResultRetcode(), trade.ResultRetcodeDescription());
   return false;
}

//+------------------------------------------------------------------+
//| Pending order housekeeping                                       |
//+------------------------------------------------------------------+
void ManagePendings()
{
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   int expirySec = InpOrderExpiryBars * PeriodSeconds(InpEntryTF);

   for(int i = OrdersTotal() - 1; i >= 0; i--)
   {
      ulong t = OrderGetTicket(i);
      if(t == 0 || !IsOurOrder()) continue;

      long     type  = OrderGetInteger(ORDER_TYPE);
      double   tp    = OrderGetDouble(ORDER_TP);
      datetime setup = (datetime)OrderGetInteger(ORDER_TIME_SETUP);

      string reason = "";
      if(TimeCurrent() - setup >= expirySec)                              reason = "expired";
      else if(InpCancelAtSessionEnd && CurrentSession() == 0)              reason = "kill zone ended";
      else if(type == ORDER_TYPE_BUY_LIMIT  && tp > 0 && bid >= tp)        reason = "target reached without fill";
      else if(type == ORDER_TYPE_SELL_LIMIT && tp > 0 && ask <= tp)        reason = "target reached without fill";

      if(reason != "" && trade.OrderDelete(t))
      {
         PrintFormat("Deleted order #%I64u (%s)", t, reason);
         lastTradedSession = "";   // unfilled: allow another setup this session
      }
   }
}

//+------------------------------------------------------------------+
//| Stage 1 (every tick): at +1R close part and move SL to BE.       |
//| Before BE the SL is untouched, so R = |open - SL|.               |
//+------------------------------------------------------------------+
bool StopAllowed(const bool isBuy, const double newSL)
{
   double lvl = MathMax((double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL),
                        (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_FREEZE_LEVEL)) * _Point;
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   return isBuy ? (bid - newSL > lvl) : (newSL - ask > lvl);
}

void ManagePositions()
{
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
      if(sl <= 0) continue;

      bool beDone = isBuy ? sl >= open : sl <= open;
      if(beDone) continue;

      double R = MathAbs(open - sl);
      double profitDist = isBuy ? bid - open : open - ask;
      if(R <= 0 || profitDist < InpPartialAtR * R) continue;

      double beSL = NormalizePrice(isBuy ? open + InpBELockR * R : open - InpBELockR * R);
      if(!StopAllowed(isBuy, beSL)) continue;
      if(!trade.PositionModify(ticket, beSL, tp)) continue;   // SL first: a failed partial never repeats

      if(InpUsePartial && InpPartialPercent > 0)
      {
         double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
         double minV = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
         double cv = NormalizeDouble(MathFloor(vol * InpPartialPercent / 100.0 / step) * step,
                                     (int)VolumeStepDigits(step));
         if(cv >= minV && vol - cv >= minV) trade.PositionClosePartial(ticket, cv);
      }
   }
}

//+------------------------------------------------------------------+
//| Stage 2 (each M5 bar): trail behind the latest M5 swing          |
//+------------------------------------------------------------------+
void TrailStructure()
{
   if(!InpUseStructureTrail) return;
   int k = InpSwingStrength, n = 60;
   MqlRates r[];
   ArraySetAsSeries(r, true);
   if(CopyRates(_Symbol, InpEntryTF, 0, n, r) != n) return;
   double atr = Buf(hATR, 0, 1);
   if(atr == EMPTY_VALUE || atr <= 0) return;

   double swLow = 0, swHigh = 0;
   for(int i = k + 1; i < n - k && (swLow == 0 || swHigh == 0); i++)
   {
      if(swLow == 0  && IsSwingLow(r, i, k, n, 1))  swLow  = r[i].low;
      if(swHigh == 0 && IsSwingHigh(r, i, k, n, 1)) swHigh = r[i].high;
   }

   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      ulong ticket = PositionGetTicket(i);
      if(ticket == 0 || !IsOurPosition()) continue;
      bool   isBuy = PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY;
      double open  = PositionGetDouble(POSITION_PRICE_OPEN);
      double sl    = PositionGetDouble(POSITION_SL);
      double tp    = PositionGetDouble(POSITION_TP);
      bool beDone = isBuy ? sl >= open : (sl > 0 && sl <= open);
      if(!beDone) continue;

      if(isBuy && swLow > 0)
      {
         double nsl = NormalizePrice(swLow - InpSLBufferATR * atr);
         if(nsl > sl + _Point && StopAllowed(true, nsl)) trade.PositionModify(ticket, nsl, tp);
      }
      if(!isBuy && swHigh > 0)
      {
         double nsl = NormalizePrice(swHigh + InpSLBufferATR * atr);
         if(nsl < sl - _Point && StopAllowed(false, nsl)) trade.PositionModify(ticket, nsl, tp);
      }
   }
}

//+------------------------------------------------------------------+
//| Account protection                                               |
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
      pnl += HistoryDealGetDouble(t, DEAL_PROFIT) + HistoryDealGetDouble(t, DEAL_SWAP) +
             HistoryDealGetDouble(t, DEAL_COMMISSION);
   }
   return pnl;
}

bool RiskLimitsOK(string &why)
{
   double bal = AccountInfoDouble(ACCOUNT_BALANCE);
   int dE = 0, wE = 0;
   double dayClosed = ClosedPnLSince(iTime(_Symbol, PERIOD_D1, 0), dE);
   double wkClosed  = ClosedPnLSince(iTime(_Symbol, PERIOD_W1, 0), wE);
   double dStart = bal - dayClosed, wStart = bal - wkClosed;
   if(dStart <= 0 || wStart <= 0) { why = "invalid balance"; return false; }
   double dPct = dayClosed / dStart * 100.0, wPct = wkClosed / wStart * 100.0;

   if(dE >= InpMaxTradesPerDay)                                   { why = "max trades for today"; return false; }
   if(InpDailyLossLimitPct  > 0 && dPct <= -InpDailyLossLimitPct)  { why = StringFormat("daily loss limit (%.2f%%)", dPct); return false; }
   if(InpWeeklyLossLimitPct > 0 && wPct <= -InpWeeklyLossLimitPct) { why = StringFormat("weekly loss limit (%.2f%%)", wPct); return false; }
   if(InpWeeklyTargetPct    > 0 && wPct >=  InpWeeklyTargetPct)    { why = StringFormat("weekly target reached (+%.2f%%)", wPct); return false; }
   return true;
}

//+------------------------------------------------------------------+
//| High-impact USD news (MT5 economic calendar; not in tester)      |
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
      if(!CalendarEventById(vals[i].event_id, ev) || ev.importance != CALENDAR_IMPORTANCE_HIGH) continue;
      int k = ArraySize(newsTimes);
      ArrayResize(newsTimes, k + 1);
      newsTimes[k] = vals[i].time;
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
//| Chart drawing & panel                                            |
//+------------------------------------------------------------------+
void DrawRect(const string name, const datetime t1, const double p1, const datetime t2, const double p2, const color c)
{
   ObjectCreate(0, name, OBJ_RECTANGLE, 0, t1, p1, t2, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_FILL, true);
   ObjectSetInteger(0, name, OBJPROP_BACK, true);
}

void DrawLabel(const string name, const datetime t, const double p, const string txt, const color c, const ENUM_ANCHOR_POINT a)
{
   ObjectCreate(0, name, OBJ_TEXT, 0, t, p);
   ObjectSetString(0, name, OBJPROP_TEXT, txt);
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_FONTSIZE, 8);
   ObjectSetInteger(0, name, OBJPROP_ANCHOR, a);
}

// intraday market structure shift: line from the broken swing to the candle that closed through it
void DrawMSS(const MSSInfo &m)
{
   string id = "ICT_MSS_" + IntegerToString((long)m.time);
   datetime t2 = m.time + PeriodSeconds(InpMSSTF);
   color c = m.dir == 1 ? clrMediumSeaGreen : clrTomato;
   ObjectCreate(0, id, OBJ_TREND, 0, m.swingTime, m.level, t2, m.level);
   ObjectSetInteger(0, id, OBJPROP_COLOR, c);
   ObjectSetInteger(0, id, OBJPROP_WIDTH, 2);
   ObjectSetInteger(0, id, OBJPROP_RAY_RIGHT, false);
   string tfName = StringSubstr(EnumToString(InpMSSTF), 7);
   DrawLabel(id + "_t", t2, m.level, StringFormat(" %s MSS %s: intraday %s", tfName, m.dir == 1 ? "up" : "down",
             m.dir == 1 ? "BULLISH (buys)" : "BEARISH (sells)"), c, m.dir == 1 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
   ChartRedraw();
}

void DrawSetup(const Setup &s, const double riskM, const double rewardM)
{
   string id = "ICT_" + IntegerToString((long)s.mssTime);
   int    ps = PeriodSeconds(InpEntryTF);
   datetime tEnd  = s.mssTime + InpOrderExpiryBars * ps;
   datetime tZone = s.mssTime + 48 * ps;                    // risk / reward boxes: 4 hours wide

   // ICT markings
   DrawRect(id + "_fvg", s.fvgTime, s.fvgTop, tEnd, s.fvgBot, clrSteelBlue);

   ObjectCreate(0, id + "_mss", OBJ_TREND, 0, s.mssSwingTime, s.mssLevel, s.mssTime, s.mssLevel);
   ObjectSetInteger(0, id + "_mss", OBJPROP_COLOR, clrGold);
   ObjectSetInteger(0, id + "_mss", OBJPROP_STYLE, STYLE_DASH);
   DrawLabel(id + "_msst", s.mssSwingTime, s.mssLevel, "MSS", clrGold, s.dir == 1 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
   DrawLabel(id + "_sw", s.sweepTime, s.sweepPrice, s.dir == 1 ? "SSL swept" : "BSL swept", clrOrange,
             s.dir == 1 ? ANCHOR_UPPER : ANCHOR_LOWER);

   // risk (red) and reward (green) zones, like a position tool
   DrawRect(id + "_risk",   s.mssTime, s.entry, tZone, s.sl, C'90,30,35');
   DrawRect(id + "_reward", s.mssTime, s.entry, tZone, s.tp, C'20,80,60');
   double rr = riskM > 0 ? rewardM / riskM : 0;
   DrawLabel(id + "_rt", tZone, s.sl, StringFormat(" RISK %s  (SL %.2f)", Money(-riskM), s.sl), clrTomato, ANCHOR_LEFT);
   DrawLabel(id + "_wt", tZone, s.tp, StringFormat(" REWARD %s  (TP %.2f)  1:%.1f", Money(rewardM), s.tp, rr),
             clrMediumSeaGreen, ANCHOR_LEFT);
   DrawLabel(id + "_et", tZone, s.entry, StringFormat(" ENTRY %.2f", s.entry), clrWhite, ANCHOR_LEFT);
   ChartRedraw();
}

void SetStatus(const string a, const string b = "", const string c = "")
{
   stBias = a; stSess = b; stMsg = c;
   UpdatePanel(true);
}

// live panel: strategy status + risk / reward of the current order or trade + this week's result
void UpdatePanel(const bool force)
{
   if(!InpShowPanel) return;
   uint now = GetTickCount();
   if(!force && now - lastPanelMs < 1000) return;
   lastPanelMs = now;

   string riskTxt = InpRiskMode == RISK_PERCENT
                    ? StringFormat("%.2f%% of balance = %s", InpRiskPercent, Money(-RiskMoney()))
                    : StringFormat("fixed %s", Money(-RiskMoney()));
   string txt = "XAUUSD ICT EA  (H4 structure + intraday MSS / M5 sweep-MSS-FVG)\n" +
                stBias + "\n" +
                "Session  : " + stSess + "\n" +
                "Status   : " + stMsg + "\n" +
                "------------- RISK & REWARD -------------\n" +
                "Risk per trade : " + riskTxt + "\n" +
                StringFormat("Reward : Risk   : %.1f : 1  (target %s)\n", InpRewardRisk, Money(RiskMoney() * InpRewardRisk));

   // pending order
   for(int i = OrdersTotal() - 1; i >= 0; i--)
   {
      if(OrderGetTicket(i) == 0 || !IsOurOrder()) continue;
      int    d   = OrderGetInteger(ORDER_TYPE) == ORDER_TYPE_BUY_LIMIT ? 1 : -1;
      double v   = OrderGetDouble(ORDER_VOLUME_CURRENT);
      double op  = OrderGetDouble(ORDER_PRICE_OPEN);
      double rk  = -MoneyMove(d, v, op, OrderGetDouble(ORDER_SL));
      double rw  =  MoneyMove(d, v, op, OrderGetDouble(ORDER_TP));
      txt += StringFormat("Pending  : %s LIMIT %.2f @ %.2f | risk %s | reward %s | 1:%.1f\n",
                          d == 1 ? "BUY" : "SELL", v, op, Money(-rk), Money(rw), rk > 0 ? rw / rk : 0);
   }

   // open position
   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      if(PositionGetTicket(i) == 0 || !IsOurPosition()) continue;
      int    d    = PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY ? 1 : -1;
      double v    = PositionGetDouble(POSITION_VOLUME);
      double op   = PositionGetDouble(POSITION_PRICE_OPEN);
      double sl   = PositionGetDouble(POSITION_SL);
      double tp   = PositionGetDouble(POSITION_TP);
      double pnl  = PositionGetDouble(POSITION_PROFIT) + PositionGetDouble(POSITION_SWAP);
      string gv   = "ICT_RM_" + IntegerToString(PositionGetInteger(POSITION_IDENTIFIER));
      double rk   = GlobalVariableCheck(gv) ? GlobalVariableGet(gv) : -MoneyMove(d, v, op, sl);
      double rw   = tp > 0 ? MoneyMove(d, v, op, tp) : 0;
      double lock = sl > 0 ? MoneyMove(d, v, op, sl) : 0;    // > 0 once SL is in profit
      txt += StringFormat("Open     : %s %.2f @ %.2f | P/L %s = %+.2fR\n", d == 1 ? "BUY" : "SELL", v, op, Money(pnl),
                          rk > 0 ? pnl / rk : 0);
      txt += StringFormat("           planned risk %s | reward left %s | SL now %s %s\n", Money(-rk), Money(rw),
                          lock >= 0 ? "locks" : "risks", Money(lock));
   }

   int dE = 0, wE = 0;
   double day = ClosedPnLSince(iTime(_Symbol, PERIOD_D1, 0), dE);
   double wk  = ClosedPnLSince(iTime(_Symbol, PERIOD_W1, 0), wE);
   double bal = AccountInfoDouble(ACCOUNT_BALANCE);
   double one = RiskMoney();
   txt += StringFormat("Today    : %s (%+.2f%%, %+.1fR)  trades %d\n", Money(day), bal - day > 0 ? day / (bal - day) * 100 : 0,
                       one > 0 ? day / one : 0, dE);
   txt += StringFormat("This week: %s (%+.2f%%, %+.1fR)  trades %d", Money(wk), bal - wk > 0 ? wk / (bal - wk) * 100 : 0,
                       one > 0 ? wk / one : 0, wE);
   Comment(txt);
}
//+------------------------------------------------------------------+
