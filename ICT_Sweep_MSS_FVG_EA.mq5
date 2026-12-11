//+------------------------------------------------------------------+
//|                                       ICT_Sweep_MSS_FVG_EA.mq5    |
//|  ICT intraday model:  4H bias -> LTF liquidity sweep -> MSS ->    |
//|  FVG retrace.  XAUUSD / MGC.  Buy and sell.                       |
//|                                                                   |
//|  Entry : limit order at the 15m FVG midpoint (50%)                |
//|  SL    : 15m order-block low (buy) / high (sell)                  |
//|  TP    : 1.5 R                                                    |
//|  Skip  : setups with SL distance > 13.0 price units               |
//|          (130 pips XAUUSD / 13 points MGC)                        |
//|  Limit : max 2 trades per day, entries only in Asia + New York    |
//|                                                                   |
//|  Same rules as ict_sweep_mss_fvg_strategy.pine (TradingView).     |
//|  Attach to an M5 chart (M1-M15 supported).                        |
//+------------------------------------------------------------------+
#property copyright "ICT Sweep-MSS-FVG"
#property version   "1.00"
#property description "4H bias + LTF liquidity sweep + MSS + FVG midpoint entry. SL at order block, 1.5R, max SL 13.0, 2 trades/day, Asia + NY sessions."

#include <Trade\Trade.mqh>

//--- enums
enum ENUM_SIZING
  {
   SIZE_FIXED = 0,   // Fixed lots
   SIZE_RISK  = 1    // Risk % of equity
  };

enum ENUM_TZMODE
  {
   TZ_NY_PLUS_FIXED = 0,   // Server time = New York + N hours (most brokers: 7)
   TZ_GMT_FIXED     = 1,   // Server time = GMT + N hours, no DST
   TZ_GMT_EU_DST    = 2    // Server time = GMT + N hours, + EU summer time
  };

//--- inputs
enum ENUM_OB_RULE
  {
   OB_CANDLE1 = 0,  // Candle below / above FVG
   OB_ORIGIN  = 1,  // Swing origin (ICT)
   OB_LAST    = 2   // Last opposite candle before FVG
  };

input group "1 - Higher timeframe bias"
input ENUM_TIMEFRAMES InpHTF      = PERIOD_H4;   // HTF timeframe
input int             InpHtfLen   = 3;           // HTF swing strength (bars each side)
input bool            InpUseHtf   = true;        // Trade only in the direction of HTF structure
input int             InpHtfBars  = 300;         // HTF bars used to rebuild structure

input group "2 - Lower timeframe setup"
input ENUM_TIMEFRAMES InpLTF         = PERIOD_CURRENT; // Setup timeframe (recommended M5)
input int             InpLtfLen      = 3;              // LTF swing strength (bars each side)
input bool            InpNeedReclaim = true;           // Sweep candle must close back inside the level
input int             InpMaxToMss    = 30;             // Max bars from sweep to MSS
input int             InpExpiryBars  = 24;             // Cancel unfilled limit after N bars (setup TF)

input group "3 - Entry zone (FVG + order block)"
input ENUM_TIMEFRAMES InpEntryTF     = PERIOD_M15;     // FVG + order block timeframe (PERIOD_CURRENT = setup TF)
input int             InpFvgWait     = 2;              // Entry-TF candles after MSS allowed for FVG to print
input double          InpMinFvg      = 0.0;            // Min FVG size (price units)
input bool            InpFvgStrict   = true;           // Strict FVG: candle 2 = displacement candle
input int             InpObLook      = 20;             // Order block search (entry-TF candles back from FVG)
input ENUM_OB_RULE    InpObRule      = OB_CANDLE1;     // Order block rule (SL)

input group "4 - Risk"
input double      InpRR        = 1.5;          // Risk : Reward
input double      InpMaxSL     = 13.0;         // Max SL distance (price) - 13.0 = 130 pips XAUUSD / 13 pts MGC
input double      InpSlBuffer  = 0.0;          // Extra SL buffer beyond order block (price)
input int         InpMaxTrades = 2;            // Max trades per day
input ENUM_SIZING InpSizing    = SIZE_FIXED;   // Position sizing
input double      InpLots      = 0.01;         // Fixed lots
input double      InpRiskPct   = 1.0;          // Risk % of equity per trade

input group "5 - Sessions (New York time)"
input ENUM_TZMODE InpTzMode       = TZ_NY_PLUS_FIXED; // How broker server time relates to New York
input int         InpServerOffset = 7;                // Hours (server minus NY in mode 0, server GMT offset otherwise)
input bool        InpUseAsia      = true;             // Asia session
input string      InpAsiaStart    = "20:00";          // Asia start (NY time)
input string      InpAsiaEnd      = "00:00";          // Asia end (NY time)
input bool        InpUseNY        = true;             // New York session
input string      InpNYStart      = "07:00";          // New York start (NY time)
input string      InpNYEnd        = "11:00";          // New York end (NY time)
input bool        InpMssInSession = true;             // MSS must also happen inside the session
input bool        InpUseFlat      = true;             // Force flat (close + cancel)
input string      InpFlatStart    = "16:45";          // Force flat start (NY time)
input string      InpFlatEnd      = "18:00";          // Force flat end (NY time)
input string      InpDayStart     = "17:00";          // Trading day starts at (NY time) - for daily trade count

input group "6 - Execution & visuals"
input ulong InpMagic    = 261120;   // Magic number
input int   InpSlippage = 30;       // Max slippage (points) for closes
input bool  InpDraw     = true;     // Draw sweep / MSS / FVG / levels
input bool  InpAlerts   = true;     // Popup alert on new order
input bool  InpPush     = false;    // Push notification on new order

//--- types
struct Fvg
  {
   double            top;
   double            bot;
   datetime          t1;      // first candle of the 3-candle pattern (entry TF)
   datetime          t3;      // third candle (entry TF)
   double            ob;      // order block low (bull) / high (bear), 0 = none found
   datetime          obT;     // order block candle time
   datetime          knownT;  // setup-TF bar during which the FVG became visible
  };

struct Side
  {
   int               state;       // 0 idle, 1 swept, 2 MSS, 3 limit order working
   datetime          sweepT;
   datetime          sweepTE;     // start of the entry-TF candle containing the sweep
   double            ext;         // sweep extreme (lowest low for buys, highest high for sells)
   double            mssLvl;
   datetime          mssLvlT;
   datetime          mssT;
   datetime          usedSwingT;  // swing already used for a sweep
   datetime          orderT;
   double            tp;
   ulong             ticket;
  };

//--- globals
CTrade          trade;
ENUM_TIMEFRAMES g_tf;
ENUM_TIMEFRAMES g_etf;
int             g_ratio    = 1;
datetime        g_lastE    = 0;
MqlRates        R[];
int             g_n        = 0;
int             g_bias     = 0;
datetime        g_lastBar  = 0;
datetime        g_lastHtf  = 0;
int             g_objId    = 0;

double   swH = 0, swL = 0;
datetime swHT = 0, swLT = 0;
Fvg      bullF, bearF;
Side     bS, sS;

int asiaS, asiaE, nyS, nyE, flatS, flatE, dayS;

const string PREFIX = "ICTSMF_";

//+------------------------------------------------------------------+
//| Small helpers                                                     |
//+------------------------------------------------------------------+
int ParseHM(const string s)
  {
   string p[];
   if(StringSplit(s, ':', p) != 2)
      return -1;
   int h = (int)StringToInteger(p[0]);
   int m = (int)StringToInteger(p[1]);
   if(h < 0 || h > 23 || m < 0 || m > 59)
      return -1;
   return h * 60 + m;
  }

datetime MakeTime(int y, int mo, int d, int h)
  {
   MqlDateTime s;
   ZeroMemory(s);
   s.year = y; s.mon = mo; s.day = d; s.hour = h;
   return StructToTime(s);
  }

int DowOf(datetime t)
  {
   MqlDateTime s;
   TimeToStruct(t, s);
   return s.day_of_week;   // 0 = Sunday
  }

int YearOf(datetime t)
  {
   MqlDateTime s;
   TimeToStruct(t, s);
   return s.year;
  }

int MinuteOfDay(datetime t)
  {
   MqlDateTime s;
   TimeToStruct(t, s);
   return s.hour * 60 + s.min;
  }

datetime NthSunday(int y, int mo, int n, int h)
  {
   int dow = DowOf(MakeTime(y, mo, 1, h));
   int day = 1 + (7 - dow) % 7 + 7 * (n - 1);
   return MakeTime(y, mo, day, h);
  }

datetime LastSunday(int y, int mo, int h)
  {
   int ny = y, nm = mo + 1;
   if(nm > 12) { nm = 1; ny++; }
   datetime last = MakeTime(ny, nm, 1, h) - 86400;
   return last - DowOf(last) * 86400;
  }

// US DST: 2nd Sunday March 07:00 UTC -> 1st Sunday November 06:00 UTC
bool IsUSDST(datetime gmt)
  {
   int y = YearOf(gmt);
   return gmt >= NthSunday(y, 3, 2, 7) && gmt < NthSunday(y, 11, 1, 6);
  }

// EU DST: last Sunday March 01:00 UTC -> last Sunday October 01:00 UTC
bool IsEUDST(datetime gmt)
  {
   int y = YearOf(gmt);
   return gmt >= LastSunday(y, 3, 1) && gmt < LastSunday(y, 10, 1);
  }

datetime GmtToNY(datetime gmt)
  {
   return gmt - (IsUSDST(gmt) ? 4 : 5) * 3600;
  }

datetime ToNY(datetime srv)
  {
   if(InpTzMode == TZ_NY_PLUS_FIXED)
      return srv - InpServerOffset * 3600;
   datetime gmt = srv - InpServerOffset * 3600;
   if(InpTzMode == TZ_GMT_EU_DST && IsEUDST(gmt))
      gmt -= 3600;
   return GmtToNY(gmt);
  }

bool InWindow(int m, int a, int b)
  {
   if(a == b) return false;
   if(a < b)  return m >= a && m < b;
   return m >= a || m < b;            // window crosses midnight
  }

bool IsAsia(datetime srv)  { return InpUseAsia && InWindow(MinuteOfDay(ToNY(srv)), asiaS, asiaE); }
bool IsNY(datetime srv)    { return InpUseNY && InWindow(MinuteOfDay(ToNY(srv)), nyS, nyE); }
bool EntryWindow(datetime srv) { return IsAsia(srv) || IsNY(srv); }
bool FlatWindow(datetime srv)  { return InpUseFlat && InWindow(MinuteOfDay(ToNY(srv)), flatS, flatE); }

// Server time at which the current trading day started (InpDayStart, NY time)
datetime DayStartServer(datetime srvNow)
  {
   datetime ny = ToNY(srvNow);
   MqlDateTime s;
   TimeToStruct(ny, s);
   datetime startNY = ny - (s.hour * 3600 + s.min * 60 + s.sec) + dayS * 60;
   if(ny < startNY)
      startNY -= 86400;
   return startNY + (srvNow - ny);
  }

// LTF bars since a stored bar time, measured like Pine's (bar_index - storedBar)
int BarsSince(datetime t)
  {
   int sh = iBarShift(_Symbol, g_tf, t, false);
   return sh < 0 ? 100000 : sh - 1;
  }

int ShiftOf(datetime t)
  {
   return iBarShift(_Symbol, g_tf, t, false);
  }

double RoundToTick(double p)
  {
   double tick = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(tick <= 0) tick = _Point;
   return NormalizeDouble(MathRound(p / tick) * tick, _Digits);
  }

double NormalizeLots(double lots)
  {
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double mn   = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   double mx   = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   if(step <= 0) step = 0.01;
   lots = MathFloor(lots / step + 1e-9) * step;
   lots = MathMax(mn, MathMin(mx, lots));
   int d = 0;
   double s = step;
   while(s < 1.0 - 1e-9 && d < 8) { s *= 10; d++; }
   return NormalizeDouble(lots, d);
  }

double CalcLots(double riskPrice)
  {
   if(InpSizing == SIZE_FIXED || riskPrice <= 0)
      return NormalizeLots(InpLots);
   double tickSize  = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   double tickValue = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_VALUE_LOSS);
   if(tickValue <= 0) tickValue = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_VALUE);
   if(tickSize <= 0 || tickValue <= 0)
      return NormalizeLots(InpLots);
   double moneyPerLot = riskPrice / tickSize * tickValue;
   double lots = AccountInfoDouble(ACCOUNT_EQUITY) * InpRiskPct / 100.0 / moneyPerLot;
   double mn = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   if(lots < mn)
      PrintFormat("Risk-based size %.4f is below the minimum lot %.2f - using minimum (actual risk is higher than %.2f%%)", lots, mn, InpRiskPct);
   return NormalizeLots(lots);
  }

//+------------------------------------------------------------------+
//| Account / order helpers                                           |
//+------------------------------------------------------------------+
bool HasPosition()
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk > 0 && PositionGetInteger(POSITION_MAGIC) == (long)InpMagic && PositionGetString(POSITION_SYMBOL) == _Symbol)
         return true;
     }
   return false;
  }

bool OrderAlive(ulong ticket)
  {
   return ticket > 0 && OrderSelect(ticket);
  }

void CloseAllPositions()
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk > 0 && PositionGetInteger(POSITION_MAGIC) == (long)InpMagic && PositionGetString(POSITION_SYMBOL) == _Symbol)
         if(!trade.PositionClose(tk))
            PrintFormat("Flat window: close failed, ticket %I64u, retcode %u", tk, trade.ResultRetcode());
     }
  }

void DeleteAllOrders()
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk > 0 && OrderGetInteger(ORDER_MAGIC) == (long)InpMagic && OrderGetString(ORDER_SYMBOL) == _Symbol)
         if(!trade.OrderDelete(tk))
            PrintFormat("Delete failed, ticket %I64u, retcode %u", tk, trade.ResultRetcode());
     }
  }

bool HasOrders()
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk > 0 && OrderGetInteger(ORDER_MAGIC) == (long)InpMagic && OrderGetString(ORDER_SYMBOL) == _Symbol)
         return true;
     }
   return false;
  }

// Entries filled since the start of the current trading day
int TradesToday()
  {
   datetime now  = TimeCurrent();
   datetime from = DayStartServer(now);
   if(!HistorySelect(from, now + 60))
      return 0;
   int cnt = 0;
   int total = HistoryDealsTotal();
   for(int i = 0; i < total; i++)
     {
      ulong tk = HistoryDealGetTicket(i);
      if(tk == 0) continue;
      if(HistoryDealGetInteger(tk, DEAL_MAGIC) != (long)InpMagic) continue;
      if(HistoryDealGetString(tk, DEAL_SYMBOL) != _Symbol) continue;
      if(HistoryDealGetInteger(tk, DEAL_ENTRY) == DEAL_ENTRY_IN)
         cnt++;
     }
   return cnt;
  }

void Notify(const string msg)
  {
   Print(msg);
   if(InpAlerts) Alert(msg);
   if(InpPush)   SendNotification(msg);
  }

//+------------------------------------------------------------------+
//| Drawing                                                           |
//+------------------------------------------------------------------+
string NewName() { g_objId++; return PREFIX + IntegerToString(g_objId); }

void DrawText(datetime t, double price, const string txt, color clr, bool below)
  {
   if(!InpDraw) return;
   string n = NewName();
   if(!ObjectCreate(0, n, OBJ_TEXT, 0, t, price)) return;
   ObjectSetString(0, n, OBJPROP_TEXT, txt);
   ObjectSetInteger(0, n, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, n, OBJPROP_FONTSIZE, 8);
   ObjectSetInteger(0, n, OBJPROP_ANCHOR, below ? ANCHOR_UPPER : ANCHOR_LOWER);
  }

void DrawLine(datetime t1, double p1, datetime t2, double p2, color clr, int width, ENUM_LINE_STYLE style)
  {
   if(!InpDraw) return;
   string n = NewName();
   if(!ObjectCreate(0, n, OBJ_TREND, 0, t1, p1, t2, p2)) return;
   ObjectSetInteger(0, n, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, n, OBJPROP_WIDTH, width);
   ObjectSetInteger(0, n, OBJPROP_STYLE, style);
   ObjectSetInteger(0, n, OBJPROP_RAY_RIGHT, false);
  }

void DrawRect(datetime t1, double p1, datetime t2, double p2, color clr)
  {
   if(!InpDraw) return;
   string n = NewName();
   if(!ObjectCreate(0, n, OBJ_RECTANGLE, 0, t1, p1, t2, p2)) return;
   ObjectSetInteger(0, n, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, n, OBJPROP_FILL, true);
   ObjectSetInteger(0, n, OBJPROP_BACK, true);
  }

//+------------------------------------------------------------------+
//| Data                                                              |
//+------------------------------------------------------------------+
bool LoadRates()
  {
   ArraySetAsSeries(R, true);
   g_n = CopyRates(_Symbol, g_tf, 0, 600, R);
   return g_n > 4 * InpLtfLen + 10;
  }

// older side strictly lower, newer side lower or equal (avoids double pivots on equal highs)
bool IsPivotHigh(int p)
  {
   int len = InpLtfLen;
   if(p - len < 1 || p + len >= g_n) return false;
   for(int k = 1; k <= len; k++)
     {
      if(R[p + k].high >= R[p].high) return false;
      if(R[p - k].high >  R[p].high) return false;
     }
   return true;
  }

bool IsPivotLow(int p)
  {
   int len = InpLtfLen;
   if(p - len < 1 || p + len >= g_n) return false;
   for(int k = 1; k <= len; k++)
     {
      if(R[p + k].low <= R[p].low) return false;
      if(R[p - k].low <  R[p].low) return false;
     }
   return true;
  }

//+------------------------------------------------------------------+
//| 4H market structure bias (completed HTF bars only)                |
//| Bullish after a close above the last HTF swing high, bearish      |
//| after a close below the last HTF swing low.                       |
//+------------------------------------------------------------------+
void UpdateBias()
  {
   datetime t = iTime(_Symbol, InpHTF, 0);
   if(t != 0 && t == g_lastHtf) return;

   MqlRates h[];
   ArraySetAsSeries(h, false);                       // oldest first
   int n = CopyRates(_Symbol, InpHTF, 1, InpHtfBars, h);
   int L = InpHtfLen;
   if(n < 2 * L + 2) return;                         // not loaded yet, retry next bar

   double hi = 0, lo = 0;
   int dir = 0;
   for(int i = 2 * L; i < n; i++)
     {
      int j = i - L;                                 // candidate pivot, confirmed at bar i
      bool isH = true, isL = true;
      for(int k = 1; k <= L; k++)
        {
         if(h[j - k].high >= h[j].high) isH = false;
         if(h[j + k].high >  h[j].high) isH = false;
         if(h[j - k].low  <= h[j].low)  isL = false;
         if(h[j + k].low  <  h[j].low)  isL = false;
        }
      if(isH) hi = h[j].high;
      if(isL) lo = h[j].low;
      if(hi > 0 && h[i].close > hi) { dir = 1;  hi = 0; }
      if(lo > 0 && h[i].close < lo) { dir = -1; lo = 0; }
     }
   g_bias  = dir;
   g_lastHtf = t;
  }

//+------------------------------------------------------------------+
//| Entry-TF (default M15) FVG + order block, completed candles only  |
//+------------------------------------------------------------------+
void UpdateEntryZones()
  {
   MqlRates E[];
   ArraySetAsSeries(E, true);
   int n = CopyRates(_Symbol, g_etf, 1, InpObLook + 5, E);   // E[0] = last COMPLETED entry-TF candle
   if(n < 3 || E[0].time == g_lastE) return;
   g_lastE = E[0].time;

   // bullish FVG: low of candle 3 > high of candle 1; OB = last down-close candle at/before candle 1
   // strict: candle 2 (E[1]) must close up and above candle 1's high (bull) / down and below candle 1's low (bear)
   if(E[0].low > E[2].high && E[0].low - E[2].high >= InpMinFvg &&
      (!InpFvgStrict || (E[1].close > E[1].open && E[1].close > E[2].high)))
     {
      bullF.top = E[0].low;  bullF.bot = E[2].high;
      bullF.t1  = E[2].time; bullF.t3  = E[0].time;
      bullF.knownT = R[0].time;
      bullF.ob = 0; bullF.obT = 0;
      for(int i = 2; i < n && i <= 2 + InpObLook; i++)
         if(E[i].close < E[i].open) { bullF.ob = E[i].low; bullF.obT = E[i].time; break; }
     }
   // bearish FVG: high of candle 3 < low of candle 1; OB = last up-close candle at/before candle 1
   if(E[0].high < E[2].low && E[2].low - E[0].high >= InpMinFvg &&
      (!InpFvgStrict || (E[1].close < E[1].open && E[1].close < E[2].low)))
     {
      bearF.top = E[2].low;  bearF.bot = E[0].high;
      bearF.t1  = E[2].time; bearF.t3  = E[0].time;
      bearF.knownT = R[0].time;
      bearF.ob = 0; bearF.obT = 0;
      for(int i = 2; i < n && i <= 2 + InpObLook; i++)
         if(E[i].close > E[i].open) { bearF.ob = E[i].high; bearF.obT = E[i].time; break; }
     }
  }

//+------------------------------------------------------------------+
//| Swing-origin (ICT) order block between the sweep and the FVG.     |
//| Origin = extreme entry-TF candle (lowest low for buys, highest    |
//| high for sells) from the sweep candle (fromT) to the FVG's first  |
//| candle (toT). If it closed down (buy) / up (sell) it is the OB,   |
//| else the opposite candle just before it (max 3 back), stretched   |
//| to the extreme so the SL stays beyond the swept liquidity.        |
//| Returns the OB low (buy) / high (sell), 0 = not found.            |
//+------------------------------------------------------------------+
double OriginOB(int dir, datetime fromT, datetime toT, datetime &obT)
  {
   obT = 0;
   if(fromT <= 0 || toT < fromT) return 0;
   MqlRates E[];
   ArraySetAsSeries(E, false);                                   // oldest first
   int n = CopyRates(_Symbol, g_etf, fromT - 3 * PeriodSeconds(g_etf), toT, E);
   if(n <= 0) return 0;
   int ext = -1;
   for(int i = 0; i < n; i++)
     {
      if(E[i].time < fromT || E[i].time > toT) continue;
      if(ext < 0 || (dir > 0 ? E[i].low < E[ext].low : E[i].high > E[ext].high)) ext = i;
     }
   if(ext < 0) return 0;
   int ob = ext;
   bool opp = dir > 0 ? E[ext].close < E[ext].open : E[ext].close > E[ext].open;
   if(!opp)
      for(int j = ext - 1; j >= 0 && j >= ext - 3; j--)
         if(dir > 0 ? E[j].close < E[j].open : E[j].close > E[j].open) { ob = j; break; }
   obT = E[ob].time;
   return dir > 0 ? MathMin(E[ob].low, E[ext].low) : MathMax(E[ob].high, E[ext].high);
  }

datetime EntryBarStart(datetime t)
  {
   int sh = iBarShift(_Symbol, g_etf, t, false);
   datetime st = sh >= 0 ? iTime(_Symbol, g_etf, sh) : 0;
   if(st == 0 || st > t)
      st = t - (t % PeriodSeconds(g_etf));
   return st;
  }

//+------------------------------------------------------------------+
//| Working order management                                          |
//+------------------------------------------------------------------+
void ManagePending(Side &s, int dir, bool entryWin, int tradesToday)
  {
   if(s.state != 3) return;
   if(!OrderAlive(s.ticket))      // filled (or removed by broker)
     {
      s.state = 0;
      return;
     }
   if(BarsSince(s.orderT) <= 0) return;

   bool tpHit = dir > 0 ? R[1].high >= s.tp : R[1].low <= s.tp;
   string why = "";
   if(BarsSince(s.orderT) >= InpExpiryBars) why = "expired";
   else if(!entryWin)                       why = "session ended";
   else if(tradesToday >= InpMaxTrades)     why = "daily trade limit";
   else if(tpHit)                           why = "target reached before retrace";

   if(why != "")
     {
      if(trade.OrderDelete(s.ticket))
        {
         PrintFormat("%s limit #%I64u cancelled: %s", dir > 0 ? "BUY" : "SELL", s.ticket, why);
         s.state = 0;
        }
      else if(!OrderAlive(s.ticket))
         s.state = 0;
     }
  }

//+------------------------------------------------------------------+
//| Setup state machine for one side (dir = +1 buy, -1 sell)          |
//+------------------------------------------------------------------+
void ProcessSide(Side &s, int dir, bool biasOK, bool entryWin, bool flatNow, int tradesToday, int otherState)
  {
   string tag = dir > 0 ? "BUY" : "SELL";

   //--- Step 1: liquidity sweep of the opposite-side swing
   double   level  = dir > 0 ? swL  : swH;
   datetime levelT = dir > 0 ? swLT : swHT;
   double   opp    = dir > 0 ? swH  : swL;
   datetime oppT   = dir > 0 ? swHT : swLT;

   if(s.state == 0 && biasOK && !flatNow && level > 0 && opp > 0 && levelT != s.usedSwingT)
     {
      bool swept     = dir > 0 ? R[1].low < level   : R[1].high > level;
      bool reclaimed = dir > 0 ? R[1].close > level : R[1].close < level;
      if(swept && (!InpNeedReclaim || reclaimed))
        {
         s.state      = 1;
         s.sweepT     = R[1].time;
         s.sweepTE    = EntryBarStart(R[1].time);
         s.ext        = dir > 0 ? R[1].low : R[1].high;
         s.mssLvl     = opp;
         s.mssLvlT    = oppT;
         s.usedSwingT = levelT;
         DrawText(R[1].time, s.ext, dir > 0 ? "SSL sweep" : "BSL sweep", dir > 0 ? clrTeal : clrMaroon, dir > 0);
        }
     }

   //--- Step 2: market structure shift (candle close beyond the swing that began the sweep leg)
   if(s.state == 1 && BarsSince(s.sweepT) > 0)
     {
      s.ext = dir > 0 ? MathMin(s.ext, R[1].low) : MathMax(s.ext, R[1].high);
      bool mss = dir > 0 ? R[1].close > s.mssLvl : R[1].close < s.mssLvl;
      if(BarsSince(s.sweepT) > InpMaxToMss)
         s.state = 0;
      else if(mss)
        {
         if(InpMssInSession && !entryWin)
            s.state = 0;
         else
           {
            s.state = 2;
            s.mssT  = R[1].time;
            DrawLine(s.mssLvlT, s.mssLvl, R[1].time, s.mssLvl, dir > 0 ? clrTeal : clrMaroon, 1, STYLE_DASH);
            DrawText(R[1].time, s.mssLvl, dir > 0 ? "MSS up" : "MSS down", dir > 0 ? clrTeal : clrMaroon, dir < 0);
           }
        }
     }

   //--- Step 3: FVG in the displacement leg -> limit at 50%, SL at order block
   if(s.state != 2) return;

   Fvg f;
   if(dir > 0) f = bullF; else f = bearF;

   if(!(f.t3 > 0 && f.t1 >= s.sweepTE))
     {
      if(BarsSince(s.mssT) >= InpFvgWait * g_ratio) s.state = 0;
      return;
     }

   double mid = (f.top + f.bot) / 2.0;

   // stale if price already traded back to the midpoint since the FVG became visible
   bool mitigated = false;
   int shK = ShiftOf(f.knownT);
   for(int i = 1; i <= shK && i < g_n; i++)
     {
      if(dir > 0 ? R[i].low <= mid : R[i].high >= mid)
        {
         mitigated = true;
         break;
        }
     }

   // entry-TF order block (else fall back to the sweep extreme)
   //  swing origin (default): last opposite candle at the sweep low / high (see OriginOB)
   //  last opposite         : nearest opposite candle before the FVG, not older than the sweep candle
   //  candle below / above FVG: the FVG's first entry-TF candle -> its low (buy) / high (sell)
   double ob = 0;
   if(InpObRule == OB_CANDLE1)
     {
      int sh = iBarShift(_Symbol, g_etf, f.t1, true);
      if(sh >= 0) ob = dir > 0 ? iLow(_Symbol, g_etf, sh) : iHigh(_Symbol, g_etf, sh);
      if(ob <= 0) ob = s.ext;
     }
   else if(InpObRule == OB_ORIGIN)
     {
      datetime oT;
      ob = OriginOB(dir, s.sweepTE, f.t1, oT);
      if(ob <= 0) ob = s.ext;
     }
   else
      ob = (f.obT > 0 && f.obT >= s.sweepTE) ? f.ob : s.ext;

   double sl   = ob - dir * InpSlBuffer;
   double risk = dir * (mid - sl);
   double tp   = mid + dir * InpRR * risk;
   bool canPlace = biasOK && entryWin && !HasPosition() && otherState != 3 && tradesToday < InpMaxTrades;

   if(mitigated)
     {
      s.state = 0;
      return;
     }
   if(risk <= 0 || risk > InpMaxSL)
     {
      DrawText(R[1].time, dir > 0 ? R[1].high : R[1].low,
               StringFormat("Skip: SL %.2f > %.2f", risk, InpMaxSL), clrGray, dir < 0);
      PrintFormat("%s setup skipped: SL distance %.2f exceeds max %.2f", tag, risk, InpMaxSL);
      s.state = 0;
      return;
     }
   if(!canPlace)
     {
      s.state = 0;
      return;
     }

   double e   = RoundToTick(mid);
   double slN = RoundToTick(sl);
   double tpN = RoundToTick(tp);
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double minDist = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;

   if((dir > 0 && e >= ask - minDist) || (dir < 0 && e <= bid + minDist))
     {
      PrintFormat("%s setup skipped: price already at/through the FVG midpoint %.2f", tag, e);
      s.state = 0;
      return;
     }

   double lots = CalcLots(risk);
   string tfs  = StringSubstr(EnumToString(g_etf), 7);
   string cmt  = (dir > 0 ? "ICT BUY " : "ICT SELL ") + tfs + " FVG50";
   bool ok = dir > 0 ? trade.BuyLimit(lots, e, _Symbol, slN, tpN, ORDER_TIME_GTC, 0, cmt)
                     : trade.SellLimit(lots, e, _Symbol, slN, tpN, ORDER_TIME_GTC, 0, cmt);

   if(ok && trade.ResultOrder() > 0)
     {
      s.state  = 3;
      s.ticket = trade.ResultOrder();
      s.orderT = R[1].time;
      s.tp     = tpN;

      datetime tEnd = R[0].time + (datetime)(InpExpiryBars * PeriodSeconds(g_tf));
      DrawRect(f.t1, f.top, tEnd, f.bot, dir > 0 ? C'200,240,200' : C'250,210,210');
      DrawLine(R[0].time, e,   tEnd, e,   clrDodgerBlue, 2, STYLE_SOLID);
      DrawLine(R[0].time, slN, tEnd, slN, clrRed,        1, STYLE_SOLID);
      DrawLine(R[0].time, tpN, tEnd, tpN, clrLimeGreen,  1, STYLE_SOLID);

      Notify(StringFormat("ICT %s LIMIT %s  entry %s  SL %s  TP %s  lots %s",
                          tag, _Symbol, DoubleToString(e, _Digits), DoubleToString(slN, _Digits),
                          DoubleToString(tpN, _Digits), DoubleToString(lots, 2)));
     }
   else
     {
      PrintFormat("%s limit order failed: retcode %u (%s)", tag, trade.ResultRetcode(), trade.ResultRetcodeDescription());
      s.state = 0;
     }
  }

//+------------------------------------------------------------------+
//| Per-bar logic (evaluates the bar that just closed = R[1])          |
//+------------------------------------------------------------------+
void OnNewBar()
  {
   datetime t1       = R[1].time;
   bool     entryWin = EntryWindow(t1);
   bool     flatNow  = FlatWindow(t1);
   int      today    = TradesToday();
   bool     longOK   = !InpUseHtf || g_bias == 1;
   bool     shortOK  = !InpUseHtf || g_bias == -1;

   //--- FVG + order block on the entry timeframe (default M15)
   UpdateEntryZones();

   if(flatNow)
     {
      bS.state = 0;
      sS.state = 0;
     }

   //--- working orders
   ManagePending(bS,  1, entryWin, today);
   ManagePending(sS, -1, entryWin, today);

   //--- swing updates (+ refine the MSS level with a swing that formed before the sweep but confirmed after)
   int p = 1 + InpLtfLen;
   if(IsPivotHigh(p))
     {
      swH  = R[p].high;
      swHT = R[p].time;
      if(bS.state == 1 && swHT < bS.sweepT && swHT > bS.mssLvlT)
        {
         bS.mssLvl  = swH;
         bS.mssLvlT = swHT;
        }
     }
   if(IsPivotLow(p))
     {
      swL  = R[p].low;
      swLT = R[p].time;
      if(sS.state == 1 && swLT < sS.sweepT && swLT > sS.mssLvlT)
        {
         sS.mssLvl  = swL;
         sS.mssLvlT = swLT;
        }
     }

   //--- setups
   ProcessSide(bS,  1, longOK,  entryWin, flatNow, today, sS.state);
   ProcessSide(sS, -1, shortOK, entryWin, flatNow, today, bS.state);
  }

void ShowStatus()
  {
   datetime now = TimeCurrent();
   string bias = g_bias == 1 ? "BULLISH" : g_bias == -1 ? "BEARISH" : "NONE";
   string ses  = IsAsia(now) ? "ASIA" : IsNY(now) ? "NEW YORK" : "closed";
   Comment(StringFormat("ICT Sweep-MSS-FVG\n4H bias: %s\nSession: %s  (NY time %s)\nFVG / OB timeframe: %s\nTrades today: %d / %d\nMax SL: %.1f   RR: %.1f\nBuy state: %d   Sell state: %d",
                        bias, ses, TimeToString(ToNY(now), TIME_MINUTES), StringSubstr(EnumToString(g_etf), 7), TradesToday(), InpMaxTrades,
                        InpMaxSL, InpRR, bS.state, sS.state));
  }

//+------------------------------------------------------------------+
//| Expert events                                                     |
//+------------------------------------------------------------------+
int OnInit()
  {
   g_tf = (InpLTF == PERIOD_CURRENT) ? (ENUM_TIMEFRAMES)_Period : InpLTF;
   if(PeriodSeconds(InpHTF) <= PeriodSeconds(g_tf))
     {
      Print("HTF timeframe must be higher than the setup timeframe. Use M1-M15 with an H4 bias.");
      return INIT_PARAMETERS_INCORRECT;
     }

   g_etf = (InpEntryTF == PERIOD_CURRENT) ? g_tf : InpEntryTF;
   if(PeriodSeconds(g_etf) < PeriodSeconds(g_tf) || PeriodSeconds(g_etf) >= PeriodSeconds(InpHTF))
     {
      Print("FVG + order block timeframe must be >= setup timeframe and < HTF (e.g. M5 chart, M15 entry, H4 bias).");
      return INIT_PARAMETERS_INCORRECT;
     }
   g_ratio = (int)MathMax(1, PeriodSeconds(g_etf) / PeriodSeconds(g_tf));

   asiaS = ParseHM(InpAsiaStart); asiaE = ParseHM(InpAsiaEnd);
   nyS   = ParseHM(InpNYStart);   nyE   = ParseHM(InpNYEnd);
   flatS = ParseHM(InpFlatStart); flatE = ParseHM(InpFlatEnd);
   dayS  = ParseHM(InpDayStart);
   if(asiaS < 0 || asiaE < 0 || nyS < 0 || nyE < 0 || flatS < 0 || flatE < 0 || dayS < 0)
     {
      Print("Session times must be in HH:MM format.");
      return INIT_PARAMETERS_INCORRECT;
     }

   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpSlippage);
   trade.SetTypeFillingBySymbol(_Symbol);

   ZeroMemory(bS);    ZeroMemory(sS);
   ZeroMemory(bullF); ZeroMemory(bearF);

   //--- warm-up: most recent confirmed LTF swings
   if(LoadRates())
     {
      for(int p = 1 + InpLtfLen; p < g_n - InpLtfLen && (swHT == 0 || swLT == 0); p++)
        {
         if(swHT == 0 && IsPivotHigh(p)) { swH = R[p].high; swHT = R[p].time; }
         if(swLT == 0 && IsPivotLow(p))  { swL = R[p].low;  swLT = R[p].time; }
        }
     }

   //--- adopt pending orders left from a previous run
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk == 0 || OrderGetInteger(ORDER_MAGIC) != (long)InpMagic || OrderGetString(ORDER_SYMBOL) != _Symbol)
         continue;
      ENUM_ORDER_TYPE ot = (ENUM_ORDER_TYPE)OrderGetInteger(ORDER_TYPE);
      datetime tNow = iTime(_Symbol, g_tf, 1);
      if(ot == ORDER_TYPE_BUY_LIMIT)
        { bS.state = 3; bS.ticket = tk; bS.orderT = tNow; bS.tp = OrderGetDouble(ORDER_TP); }
      if(ot == ORDER_TYPE_SELL_LIMIT)
        { sS.state = 3; sS.ticket = tk; sS.orderT = tNow; sS.tp = OrderGetDouble(ORDER_TP); }
     }

   UpdateBias();
   PrintFormat("ICT Sweep-MSS-FVG started on %s %s. Server time %s = NY time %s. Check that the NY time is correct.",
               _Symbol, EnumToString(g_tf), TimeToString(TimeCurrent(), TIME_DATE | TIME_MINUTES),
               TimeToString(ToNY(TimeCurrent()), TIME_DATE | TIME_MINUTES));
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   Comment("");
   if(!MQLInfoInteger(MQL_TESTER))
      ObjectsDeleteAll(0, PREFIX);
  }

void OnTick()
  {
   datetime now = TimeCurrent();

   //--- force-flat window (checked on every tick)
   if(FlatWindow(now))
     {
      if(HasPosition()) CloseAllPositions();
      if(HasOrders())   DeleteAllOrders();
      bS.state = 0;
      sS.state = 0;
     }

   //--- once per new bar of the setup timeframe
   datetime bt = iTime(_Symbol, g_tf, 0);
   if(bt == 0 || bt == g_lastBar) return;
   if(!LoadRates()) return;
   g_lastBar = bt;

   UpdateBias();
   OnNewBar();
   ShowStatus();
  }
//+------------------------------------------------------------------+
