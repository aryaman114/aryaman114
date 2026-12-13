//+------------------------------------------------------------------+
//|                                          XAUUSD_SessionProp.mq5  |
//|  XAUUSD ICT 2022 entry model for prop-firm accounts.             |
//|  Trades ONLY the Asia and New York killzones:                    |
//|   1. Liquidity sweep of a session high/low or PDH/PDL            |
//|   2. Market structure shift (MSS) with displacement              |
//|   3. Limit entry in the fair value gap (FVG) of the displacement |
//|  Prop-firm guards: daily loss limit, max drawdown, profit target,|
//|  news filter, spread filter, trade caps, session flattening.     |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "2.00"
#property description "XAUUSD ICT 2022 model EA (sweep -> MSS -> FVG entry)"
#property description "built for prop-firm rules. Trades ONLY Asia and NY killzones."

#include <Trade/Trade.mqh>

//--- enums
enum ENUM_TIME_MODE
  {
   TIME_NY_CLOSE_SERVER = 0, // Server is NY-close (GMT+2/+3), fixed offset to NY
   TIME_FIXED_GMT       = 1  // Server has fixed GMT offset (EA handles US DST)
  };

enum ENUM_FVG_ENTRY
  {
   FVG_ENTRY_EDGE = 0, // FVG near edge (first touch)
   FVG_ENTRY_CE   = 1  // FVG 50% (consequent encroachment)
  };

//+------------------------------------------------------------------+
//| Inputs                                                           |
//+------------------------------------------------------------------+
input group "=== General ==="
input ulong          InpMagic            = 261213;               // Base magic (Asia = +1, NY = +2)
input ENUM_TIME_MODE InpTimeMode         = TIME_NY_CLOSE_SERVER; // How server time relates to NY time
input int            InpServerMinusNY    = 7;                    // [NY-close mode] server hours minus NY hours
input int            InpServerGMTOffset  = 0;                    // [Fixed-GMT mode] server GMT offset (hours)
input int            InpSlippagePoints   = 30;                   // Max slippage (points)
input int            InpMaxSpreadPoints  = 40;                   // Max spread to place a trade (points)
input bool           InpShowPanel        = true;                 // Show status panel on chart

input group "=== Prop-firm risk ==="
input double InpRiskPct             = 0.5;   // Risk per trade (% of balance)
input double InpCommissionPerLot    = 7.0;   // Round-turn commission per lot (account ccy)
input double InpMaxLots             = 5.0;   // Hard cap on lot size
input double InpDailyLossPct        = 3.0;   // Daily loss limit % (set BELOW the firm's limit)
input double InpDailyProfitCapPct   = 0.0;   // Stop for the day at this profit % (0 = off)
input double InpInitialBalance      = 0.0;   // Account starting balance (0 = auto-detect)
input double InpMaxDrawdownPct      = 8.0;   // Max drawdown % (set BELOW the firm's limit)
input bool   InpTrailingDrawdown    = false; // Drawdown trails equity high-water mark
input double InpProfitTargetPct     = 0.0;   // Stop trading once reached (0 = off)
input int    InpMaxTradesPerSession = 1;     // Max filled entries per session
input int    InpMaxTradesPerDay     = 2;     // Max filled entries per server day
input int    InpMaxLossesPerDay     = 2;     // Stop for the day after N losing trades (0 = off)

input group "=== News filter (live/demo only, not in tester) ==="
input bool InpUseNewsFilter   = true; // Block entries around high-impact USD news
input int  InpNewsMinsBefore  = 30;   // Minutes before news
input int  InpNewsMinsAfter   = 30;   // Minutes after news
input bool InpCloseBeforeNews = true; // Close open trades inside the news window

input group "=== ICT 2022 model ==="
input ENUM_TIMEFRAMES InpEntryTF        = PERIOD_M15;     // Entry timeframe
input int             InpSwingStrength  = 2;              // Swing point strength (bars each side)
input int             InpMaxBarsToMSS   = 6;              // Max bars from sweep to MSS (6 x M15 = 1.5 h)
input double          InpDispBodyATR    = 0.8;            // Displacement candle body >= ATR x
input double          InpMinFVGATR      = 0.1;            // Min FVG size (ATR x)
input ENUM_FVG_ENTRY  InpFVGEntry       = FVG_ENTRY_EDGE; // Limit-order price inside the FVG
input double          InpSLBufferATR    = 0.1;            // SL buffer beyond the sweep extreme (ATR x)
input double          InpMinSLATR       = 0.3;            // Min SL distance (ATR x), widened if smaller
input double          InpMaxSLATR       = 4.0;            // Skip setup if SL distance > ATR x
input double          InpRR             = 2.0;            // Reward:risk
input int             InpFVGExpiryBars  = 8;              // Cancel unfilled limit after N bars (8 x M15 = 2 h)
input bool            InpUsePDLevels    = true;           // Previous-day high/low as liquidity
input bool            InpPremiumDiscount = false;         // Sell only in premium / buy only in discount
input bool            InpUseBias        = false;          // H1 EMA bias filter
input int             InpBiasFastEMA    = 50;             // H1 bias fast EMA
input int             InpBiasSlowEMA    = 200;            // H1 bias slow EMA

input group "=== Asia killzone (New York time, HHMM) ==="
input bool InpAsiaEnabled  = true; // Enable Asia session
input int  InpAsiaStart    = 2000; // Killzone start (20:00 NY)
input int  InpAsiaEnd      = 0;    // Killzone end (00:00 NY)
input int  InpAsiaFlat     = 200;  // Close all Asia trades at (02:00 NY)
input bool InpAsiaSunday   = false;// Trade the Sunday-night (week open) session
input int  InpAsiaRefStart = 700;  // Liquidity range start: prior NY session (07:00)
input int  InpAsiaRefEnd   = 1600; // Liquidity range end (16:00)

input group "=== New York killzone (New York time, HHMM) ==="
input bool InpNYEnabled    = true; // Enable NY session
input int  InpNYStart      = 700;  // Killzone start (07:00 NY)
input int  InpNYEnd        = 1100; // Killzone end (11:00 NY)
input int  InpNYFlat       = 1330; // Close all NY trades at (13:30 NY)
input int  InpNYRef1Start  = 2000; // Liquidity range 1 start: Asia (20:00)
input int  InpNYRef1End    = 0;    // Liquidity range 1 end (00:00)
input int  InpNYRef2Start  = 200;  // Liquidity range 2 start: London (02:00)
input int  InpNYRef2End    = 500;  // Liquidity range 2 end (05:00)

input group "=== Trade management ==="
input double InpBreakEvenR     = 1.0;  // Move SL to break-even at +R (0 = off)
input double InpBreakEvenLockR = 0.05; // R locked in when moving to break-even
input double InpTrailATR       = 0.0;  // ATR trailing stop after break-even (0 = off)

//+------------------------------------------------------------------+
//| Types & globals                                                  |
//+------------------------------------------------------------------+
struct LiqLevel
  {
   double            price;   // liquidity price
   datetime          from;    // level is live from this time (end of its range)
   bool              isHigh;  // buy-side (true) or sell-side (false) liquidity
   string            name;
  };

struct IctSetup
  {
   bool              valid;
   int               dir;     // +1 long, -1 short
   double            entry;
   double            sl;
   double            tp;
   datetime          fvgTime;
   string            name;
  };

CTrade   g_trade;
int      hATR = INVALID_HANDLE, hFastEMA = INVALID_HANDLE, hSlowEMA = INVALID_HANDLE;
datetime g_lastBar[2] = {0, 0};
string   g_gv     = "";   // global-variable prefix (state survives restarts)
string   g_status = "";   // last status message for the panel

#define MOD_ASIA 0
#define MOD_NY   1

ulong MagicAsia() { return InpMagic + 1; }
ulong MagicNY()   { return InpMagic + 2; }
bool  IsOurMagic(const ulong m) { return (m == MagicAsia() || m == MagicNY()); }

ulong  ModMagic(const int mod)   { return mod == MOD_ASIA ? MagicAsia() : MagicNY(); }
bool   ModEnabled(const int mod) { return mod == MOD_ASIA ? InpAsiaEnabled : InpNYEnabled; }
int    ModStart(const int mod)   { return mod == MOD_ASIA ? InpAsiaStart : InpNYStart; }
int    ModEnd(const int mod)     { return mod == MOD_ASIA ? InpAsiaEnd : InpNYEnd; }
int    ModFlat(const int mod)    { return mod == MOD_ASIA ? InpAsiaFlat : InpNYFlat; }
string ModName(const int mod)    { return mod == MOD_ASIA ? "ASIA" : "NY"; }

//+------------------------------------------------------------------+
//| Persistent state helpers (terminal global variables)             |
//+------------------------------------------------------------------+
double GVGet(const string name, const double def)
  {
   string n = g_gv + name;
   if(GlobalVariableCheck(n))
      return GlobalVariableGet(n);
   return def;
  }

void GVSet(const string name, const double v) { GlobalVariableSet(g_gv + name, v); }

//+------------------------------------------------------------------+
//| Time helpers                                                     |
//+------------------------------------------------------------------+
datetime NthSunday(const int year, const int month, const int n)
  {
   MqlDateTime t;
   ZeroMemory(t);
   t.year = year;
   t.mon  = month;
   t.day  = 1;
   datetime first = StructToTime(t);
   TimeToStruct(first, t);
   int firstSunday = 1 + (7 - t.day_of_week) % 7;
   t.day = firstSunday + 7 * (n - 1);
   return StructToTime(t);
  }

// US daylight saving: 2nd Sunday of March 02:00 local -> 1st Sunday of November 02:00 local
bool IsUSDST(const datetime utc)
  {
   MqlDateTime t;
   TimeToStruct(utc, t);
   datetime start = NthSunday(t.year, 3, 2) + 7 * 3600;  // 02:00 EST = 07:00 UTC
   datetime end   = NthSunday(t.year, 11, 1) + 6 * 3600; // 02:00 EDT = 06:00 UTC
   return (utc >= start && utc < end);
  }

int ServerMinusNY()
  {
   if(InpTimeMode == TIME_NY_CLOSE_SERVER)
      return InpServerMinusNY;
   datetime utc = (datetime)((long)TimeCurrent() - (long)InpServerGMTOffset * 3600);
   int nyGmt = IsUSDST(utc) ? -4 : -5;
   return InpServerGMTOffset - nyGmt;
  }

datetime NYTime() { return (datetime)((long)TimeCurrent() - (long)ServerMinusNY() * 3600); }

int HHMMToMin(const int hhmm) { return (hhmm / 100) * 60 + (hhmm % 100); }

int NYMinuteOfDay()
  {
   MqlDateTime t;
   TimeToStruct(NYTime(), t);
   return t.hour * 60 + t.min;
  }

// true if nowMin lies in [start, end) - handles windows that cross midnight
bool InWindow(const int nowMin, const int startHHMM, const int endHHMM)
  {
   int s = HHMMToMin(startHHMM), e = HHMMToMin(endHHMM);
   if(s == e)
      return false;
   if(s < e)
      return (nowMin >= s && nowMin < e);
   return (nowMin >= s || nowMin < e);
  }

// Server time of the most recent occurrence of NY clock time startHHMM
datetime WindowStartServer(const int startHHMM)
  {
   long ny         = (long)NYTime();
   long nyMidnight = ny - ny % 86400;
   long nowMin     = (ny % 86400) / 60;
   long s          = HHMMToMin(startHHMM);
   long st         = nyMidnight + s * 60;
   if(nowMin < s)
      st -= 86400;
   return (datetime)(st + (long)ServerMinusNY() * 3600);
  }

// Most recent completed NY-time window [start, end) that ended at or before `before` (server time)
bool RefWindowBefore(const int startHHMM, const int endHHMM, const datetime before,
                     datetime &fromS, datetime &toS)
  {
   int sMin = HHMMToMin(startHHMM), eMin = HHMMToMin(endHHMM);
   if(sMin == eMin)
      return false;
   long off      = (long)ServerMinusNY() * 3600;
   long nyBefore = (long)before - off;
   long nyMid    = nyBefore - nyBefore % 86400;
   long end      = nyMid + (long)eMin * 60;
   if(end > nyBefore)
      end -= 86400;
   long dur = (long)((eMin - sMin + 1440) % 1440) * 60;
   fromS = (datetime)(end - dur + off);
   toS   = (datetime)(end + off);
   return true;
  }

bool ValidHHMM(const int v) { return (v >= 0 && v <= 2359 && v % 100 < 60); }

//+------------------------------------------------------------------+
//| Market helpers                                                   |
//+------------------------------------------------------------------+
double Buf(const int handle, const int buffer, const int shift)
  {
   double v[1];
   if(CopyBuffer(handle, buffer, shift, 1, v) != 1)
      return EMPTY_VALUE;
   return v[0];
  }

bool IsNewBar(const ENUM_TIMEFRAMES tf, datetime &last)
  {
   datetime t = iTime(_Symbol, tf, 0);
   if(t == 0)
      return false;
   if(t != last)
     {
      last = t;
      return true;
     }
   return false;
  }

double NormalizePrice(const double p)
  {
   double ts = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(ts <= 0)
      ts = _Point;
   return NormalizeDouble(MathRound(p / ts) * ts, _Digits);
  }

double SpreadPoints()
  {
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return DBL_MAX;
   return (tk.ask - tk.bid) / _Point;
  }

double MinStopDistance()
  {
   long lvl = SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL);
   return (double)lvl * _Point;
  }

int VolumeDigits(double step)
  {
   int d = 0;
   while(step < 1.0 - 1e-9 && d < 8)
     {
      step *= 10.0;
      d++;
     }
   return d;
  }

// Lot size so that a stop-out costs InpRiskPct of balance (incl. commission).
// Rounds DOWN and returns 0 if even the minimum lot would exceed the risk.
double LotsForRisk(const ENUM_ORDER_TYPE type, const double entry, const double sl)
  {
   double riskMoney  = AccountInfoDouble(ACCOUNT_BALANCE) * InpRiskPct / 100.0;
   double lossPerLot = 0.0;
   if(!OrderCalcProfit(type, _Symbol, 1.0, entry, sl, lossPerLot))
      return 0.0;
   lossPerLot = MathAbs(lossPerLot) + InpCommissionPerLot;
   if(lossPerLot <= 0.0)
      return 0.0;

   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double vmin = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   double vmax = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   if(step <= 0)
      step = 0.01;

   double lots = riskMoney / lossPerLot;
   lots = MathFloor(lots / step + 1e-8) * step;
   lots = MathMin(lots, MathMin(vmax, InpMaxLots));
   if(lots < vmin)
      return 0.0;
   return NormalizeDouble(lots, VolumeDigits(step));
  }

bool BiasAllows(const int dir)
  {
   if(!InpUseBias)
      return true;
   double f = Buf(hFastEMA, 0, 1);
   double s = Buf(hSlowEMA, 0, 1);
   if(f == EMPTY_VALUE || s == EMPTY_VALUE)
      return false;
   return dir > 0 ? (f > s) : (f < s);
  }

//+------------------------------------------------------------------+
//| Position / order / history helpers                               |
//+------------------------------------------------------------------+
bool HasOpenPosition()
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk == 0)
         continue;
      if(PositionGetString(POSITION_SYMBOL) == _Symbol &&
         IsOurMagic((ulong)PositionGetInteger(POSITION_MAGIC)))
         return true;
     }
   return false;
  }

bool GetPending(const ulong magic, ulong &ticket, double &price, double &sl)
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk == 0)
         continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol)
         continue;
      if((ulong)OrderGetInteger(ORDER_MAGIC) != magic)
         continue;
      long type = OrderGetInteger(ORDER_TYPE);
      if(type != ORDER_TYPE_BUY_LIMIT && type != ORDER_TYPE_SELL_LIMIT)
         continue;
      ticket = tk;
      price  = OrderGetDouble(ORDER_PRICE_OPEN);
      sl     = OrderGetDouble(ORDER_SL);
      return true;
     }
   return false;
  }

void DeletePendings(const string why)
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk == 0)
         continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol)
         continue;
      if(!IsOurMagic((ulong)OrderGetInteger(ORDER_MAGIC)))
         continue;
      if(g_trade.OrderDelete(tk))
         PrintFormat("Deleted pending #%I64u (%s)", tk, why);
     }
  }

void CloseAll(const string why)
  {
   DeletePendings(why);
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk == 0)
         continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol)
         continue;
      if(!IsOurMagic((ulong)PositionGetInteger(POSITION_MAGIC)))
         continue;
      if(g_trade.PositionClose(tk))
         PrintFormat("Closed #%I64u (%s)", tk, why);
      else
         PrintFormat("Failed to close #%I64u (%s): %d", tk, why, g_trade.ResultRetcode());
     }
  }

int CountEntriesSince(const ulong magic, const datetime from)
  {
   if(!HistorySelect(from, TimeCurrent() + 60))
      return 0;
   int cnt = 0, n = HistoryDealsTotal();
   for(int i = 0; i < n; i++)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0)
         continue;
      if(HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol)
         continue;
      if((ulong)HistoryDealGetInteger(d, DEAL_MAGIC) != magic)
         continue;
      if(HistoryDealGetInteger(d, DEAL_ENTRY) == DEAL_ENTRY_IN)
         cnt++;
     }
   return cnt;
  }

void DayStats(int &entries, int &losses)
  {
   entries = 0;
   losses  = 0;
   datetime from = (datetime)(long)GVGet("day", 0);
   if(!HistorySelect(from, TimeCurrent() + 60))
      return;
   int n = HistoryDealsTotal();
   for(int i = 0; i < n; i++)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0)
         continue;
      if(HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol)
         continue;
      if(!IsOurMagic((ulong)HistoryDealGetInteger(d, DEAL_MAGIC)))
         continue;
      long entry = HistoryDealGetInteger(d, DEAL_ENTRY);
      if(entry == DEAL_ENTRY_IN)
         entries++;
      else
         if(entry == DEAL_ENTRY_OUT || entry == DEAL_ENTRY_OUT_BY)
           {
            double p = HistoryDealGetDouble(d, DEAL_PROFIT) +
                       HistoryDealGetDouble(d, DEAL_SWAP) +
                       HistoryDealGetDouble(d, DEAL_COMMISSION);
            if(p < 0)
               losses++;
           }
     }
  }

//+------------------------------------------------------------------+
//| News filter (MT5 economic calendar, server time)                 |
//+------------------------------------------------------------------+
bool NewsWindow()
  {
   if(!InpUseNewsFilter || MQLInfoInteger(MQL_TESTER))
      return false;

   static datetime lastCheck = 0;
   static bool     lastRes   = false;
   datetime now = TimeTradeServer();
   if(now - lastCheck < 60)
      return lastRes;
   lastCheck = now;
   lastRes   = false;

   MqlCalendarValue vals[];
   datetime from = now - InpNewsMinsAfter * 60;
   datetime to   = now + InpNewsMinsBefore * 60;
   CalendarValueHistory(vals, from, to, NULL, "USD");
   int n = ArraySize(vals);
   for(int i = 0; i < n; i++)
     {
      MqlCalendarEvent ev;
      if(!CalendarEventById(vals[i].event_id, ev))
         continue;
      if(ev.importance == CALENDAR_IMPORTANCE_HIGH)
        {
         lastRes = true;
         g_status = "News window: " + ev.name;
         break;
        }
     }
   return lastRes;
  }

//+------------------------------------------------------------------+
//| Prop-firm guards                                                 |
//+------------------------------------------------------------------+
void UpdateDay()
  {
   long now      = (long)TimeCurrent();
   long dayStart = now - now % 86400;
   if((long)GVGet("day", 0) != dayStart)
     {
      GVSet("day", (double)dayStart);
      // conservative: higher of balance/equity at the daily reset
      GVSet("dayEq", MathMax(AccountInfoDouble(ACCOUNT_BALANCE), AccountInfoDouble(ACCOUNT_EQUITY)));
      GVSet("dayHalt", 0);
     }
  }

double DrawdownFloor()
  {
   double init = GVGet("init", AccountInfoDouble(ACCOUNT_BALANCE));
   double base = InpTrailingDrawdown ? GVGet("hwm", init) : init;
   return base * (1.0 - InpMaxDrawdownPct / 100.0);
  }

// Returns true if new trades are allowed. Closes positions when a hard limit is hit.
bool RiskGuards()
  {
   double eq   = AccountInfoDouble(ACCOUNT_EQUITY);
   double bal  = AccountInfoDouble(ACCOUNT_BALANCE);
   double init = GVGet("init", bal);

   if(eq > GVGet("hwm", init))
      GVSet("hwm", eq);

   int halt = (int)GVGet("halt", 0);
   if(halt == 1)
     {
      g_status = "HALTED: max drawdown reached";
      return false;
     }
   if(halt == 2)
     {
      g_status = "HALTED: profit target reached";
      return false;
     }

   if(eq <= DrawdownFloor())
     {
      CloseAll("max drawdown");
      GVSet("halt", 1);
      g_status = "HALTED: max drawdown reached";
      return false;
     }

   if(InpProfitTargetPct > 0 && eq >= init * (1.0 + InpProfitTargetPct / 100.0))
     {
      CloseAll("profit target");
      GVSet("halt", 2);
      g_status = "HALTED: profit target reached";
      return false;
     }

   double dayEq = GVGet("dayEq", bal);
   if(eq <= dayEq * (1.0 - InpDailyLossPct / 100.0))
     {
      if(GVGet("dayHalt", 0) == 0)
         CloseAll("daily loss limit");
      GVSet("dayHalt", 1);
     }
   if(InpDailyProfitCapPct > 0 && eq >= dayEq * (1.0 + InpDailyProfitCapPct / 100.0))
     {
      if(GVGet("dayHalt", 0) == 0)
         CloseAll("daily profit cap");
      GVSet("dayHalt", 1);
     }
   if(GVGet("dayHalt", 0) > 0)
     {
      g_status = "Stopped for today (daily limit)";
      return false;
     }
   return true;
  }

bool CanOpenNew()
  {
   if(HasOpenPosition())
      return false;
   if(!MQLInfoInteger(MQL_TESTER) &&
      (!TerminalInfoInteger(TERMINAL_TRADE_ALLOWED) || !MQLInfoInteger(MQL_TRADE_ALLOWED)))
     {
      g_status = "Algo trading disabled";
      return false;
     }
   if(SpreadPoints() > InpMaxSpreadPoints)
     {
      g_status = StringFormat("Spread too high (%.0f pts)", SpreadPoints());
      return false;
     }
   if(NewsWindow())
      return false;
   int entries, losses;
   DayStats(entries, losses);
   if(entries >= InpMaxTradesPerDay)
     {
      g_status = "Max trades for today reached";
      return false;
     }
   if(InpMaxLossesPerDay > 0 && losses >= InpMaxLossesPerDay)
     {
      g_status = "Max losses for today reached";
      return false;
     }
   return true;
  }

//+------------------------------------------------------------------+
//| ICT 2022 model: liquidity levels                                 |
//+------------------------------------------------------------------+
bool GetRange(const ENUM_TIMEFRAMES tf, const datetime from, const datetime to, double &hi, double &lo)
  {
   MqlRates r[];
   int n = CopyRates(_Symbol, tf, from, to - 1, r);
   int expected = (int)((to - from) / PeriodSeconds(tf));
   if(n <= 0 || n < (int)(expected * 0.8))
      return false; // missing data
   hi = r[0].high;
   lo = r[0].low;
   for(int i = 1; i < n; i++)
     {
      hi = MathMax(hi, r[i].high);
      lo = MathMin(lo, r[i].low);
     }
   return (hi > lo);
  }

void AddLevel(LiqLevel &lv[], const double price, const datetime from, const bool isHigh, const string name)
  {
   int n = ArraySize(lv);
   ArrayResize(lv, n + 1);
   lv[n].price  = price;
   lv[n].from   = from;
   lv[n].isHigh = isHigh;
   lv[n].name   = name;
  }

void AddRangeLevels(LiqLevel &lv[], const int startHHMM, const int endHHMM, const datetime kzStart,
                    const string nameHi, const string nameLo)
  {
   datetime f, t;
   double   hi, lo;
   if(RefWindowBefore(startHHMM, endHHMM, kzStart, f, t) && GetRange(InpEntryTF, f, t, hi, lo))
     {
      AddLevel(lv, hi, t, true, nameHi);
      AddLevel(lv, lo, t, false, nameLo);
     }
  }

int BuildLevels(const int mod, const datetime kzStart, LiqLevel &lv[])
  {
   ArrayResize(lv, 0);
   if(mod == MOD_ASIA)
      AddRangeLevels(lv, InpAsiaRefStart, InpAsiaRefEnd, kzStart, "NYH", "NYL");
   else
     {
      AddRangeLevels(lv, InpNYRef1Start, InpNYRef1End, kzStart, "AsiaH", "AsiaL");
      AddRangeLevels(lv, InpNYRef2Start, InpNYRef2End, kzStart, "LonH", "LonL");
     }
   if(InpUsePDLevels)
     {
      int sh = iBarShift(_Symbol, PERIOD_D1, kzStart, false);
      if(sh >= 0)
        {
         double   pdh      = iHigh(_Symbol, PERIOD_D1, sh + 1);
         double   pdl      = iLow(_Symbol, PERIOD_D1, sh + 1);
         datetime dayStart = iTime(_Symbol, PERIOD_D1, sh);
         if(pdh > 0 && pdl > 0 && dayStart > 0)
           {
            AddLevel(lv, pdh, dayStart, true, "PDH");
            AddLevel(lv, pdl, dayStart, false, "PDL");
           }
        }
     }
   return ArraySize(lv);
  }

//+------------------------------------------------------------------+
//| ICT 2022 model: sweep -> MSS -> FVG scan                         |
//+------------------------------------------------------------------+
bool IsPivotLow(const MqlRates &r[], const int p, const int k)
  {
   for(int i = 1; i <= k; i++)
      if(!(r[p].low < r[p - i].low && r[p].low <= r[p + i].low))
         return false;
   return true;
  }

bool IsPivotHigh(const MqlRates &r[], const int p, const int k)
  {
   for(int i = 1; i <= k; i++)
      if(!(r[p].high > r[p - i].high && r[p].high >= r[p + i].high))
         return false;
   return true;
  }

// Bearish FVG with 3rd candle at q (dir<0) or bullish (dir>0). Displacement = middle candle body.
bool FVGAt(const MqlRates &r[], const int q, const int dir, const double atr, double &top, double &bot)
  {
   int c1 = q - 2, c2 = q - 1;
   double body = MathAbs(r[c2].close - r[c2].open);
   if(body < InpDispBodyATR * atr)
      return false;
   if(dir < 0)
     {
      if(r[c2].close < r[c2].open && r[c1].low > r[q].high && r[c1].low - r[q].high >= InpMinFVGATR * atr)
        {
         top = r[c1].low;
         bot = r[q].high;
         return true;
        }
     }
   else
     {
      if(r[c2].close > r[c2].open && r[c1].high < r[q].low && r[q].low - r[c1].high >= InpMinFVGATR * atr)
        {
         top = r[q].low;
         bot = r[c1].high;
         return true;
        }
     }
   return false;
  }

// Scans the current killzone (closed bars only) and returns the most recent valid,
// still-untouched setup.
bool FindSetup(const int mod, IctSetup &best)
  {
   best.valid = false;
   datetime kzStart = WindowStartServer(ModStart(mod));
   datetime t1      = iTime(_Symbol, InpEntryTF, 1);
   if(t1 < kzStart)
      return false;

   LiqLevel lv[];
   int nl = BuildLevels(mod, kzStart, lv);
   if(nl == 0)
     {
      g_status = ModName(mod) + ": no liquidity levels (missing data?)";
      return false;
     }

   int      k  = MathMax(1, InpSwingStrength);
   datetime t0 = (datetime)((long)kzStart - (long)(40 + 2 * k) * PeriodSeconds(InpEntryTF));
   for(int i = 0; i < nl; i++)
      if(lv[i].from < t0)
         t0 = lv[i].from;

   MqlRates r[];
   int n = CopyRates(_Symbol, InpEntryTF, t0, t1, r);
   if(n < 2 * k + 5)
      return false;
   double atr = Buf(hATR, 0, 1);
   if(atr == EMPTY_VALUE || atr <= 0)
      return false;

   for(int L = 0; L < nl; L++)
     {
      int dir = lv[L].isHigh ? -1 : +1; // buy-side sweep -> short, sell-side sweep -> long

      // 1) first trade through the level since it formed; must be inside the killzone
      int s = -1;
      for(int i = 0; i < n; i++)
        {
         if(r[i].time < lv[L].from)
            continue;
         bool breach = lv[L].isHigh ? (r[i].high > lv[L].price) : (r[i].low < lv[L].price);
         if(breach)
           {
            s = i;
            break;
           }
        }
      if(s < 0 || r[s].time < kzStart)
         continue; // not swept yet, or already taken before the killzone (spent)

      // 2) MSS reference: last swing point confirmed by the sweep bar
      double swing = 0.0;
      bool   found = false;
      for(int p = s - k; p >= k; p--)
        {
         if(dir < 0 ? IsPivotLow(r, p, k) : IsPivotHigh(r, p, k))
           {
            swing = (dir < 0) ? r[p].low : r[p].high;
            found = true;
            break;
           }
        }
      if(!found)
         continue;

      // 3) MSS: close through the swing within InpMaxBarsToMSS bars of the sweep
      int m = -1;
      for(int i = s + 1; i < n && i <= s + InpMaxBarsToMSS; i++)
        {
         if(dir < 0 ? (r[i].close < swing) : (r[i].close > swing))
           {
            m = i;
            break;
           }
        }
      if(m < 0)
         continue;

      // 4) FVG in the displacement leg (most recent one up to the MSS bar, else the bar after)
      int    j   = -1;
      double top = 0, bot = 0;
      for(int q = m; q >= s + 2; q--)
         if(FVGAt(r, q, dir, atr, top, bot))
           {
            j = q;
            break;
           }
      if(j < 0 && m + 1 < n && FVGAt(r, m + 1, dir, atr, top, bot))
         j = m + 1;
      if(j < 0)
         continue;

      // sweep extreme and opposite end of the leg (sweep -> FVG)
      double ext = (dir < 0) ? r[s].high : r[s].low;
      double opp = (dir < 0) ? r[s].low : r[s].high;
      for(int i = s; i <= MathMax(m, j); i++)
        {
         ext = (dir < 0) ? MathMax(ext, r[i].high) : MathMin(ext, r[i].low);
         opp = (dir < 0) ? MathMin(opp, r[i].low) : MathMax(opp, r[i].high);
        }

      // 5) orders
      double entry = (InpFVGEntry == FVG_ENTRY_CE) ? (top + bot) / 2.0 : (dir < 0 ? bot : top);
      double buf   = InpSLBufferATR * atr;
      double sl    = (dir < 0) ? ext + buf : ext - buf;
      double risk  = (dir < 0) ? sl - entry : entry - sl;
      if(risk <= 0)
         continue;
      if(risk < InpMinSLATR * atr)
        {
         risk = InpMinSLATR * atr;
         sl   = (dir < 0) ? entry + risk : entry - risk;
        }
      if(risk > InpMaxSLATR * atr)
         continue;
      double tp = (dir < 0) ? entry - InpRR * risk : entry + InpRR * risk;

      if(InpPremiumDiscount)
        {
         double eqm = (ext + opp) / 2.0;
         if(dir < 0 ? (entry < eqm) : (entry > eqm))
            continue;
        }
      if(!BiasAllows(dir))
         continue;

      // 6) still valid: not expired, FVG not yet retraced into, target not already hit
      bool ok = (n - 1 - j) <= InpFVGExpiryBars;
      for(int i = j + 1; i < n && ok; i++)
        {
         if(dir < 0 && (r[i].high >= entry || r[i].low <= tp))
            ok = false;
         if(dir > 0 && (r[i].low <= entry || r[i].high >= tp))
            ok = false;
        }
      if(!ok)
         continue;

      if(!best.valid || r[j].time > best.fvgTime)
        {
         best.valid   = true;
         best.dir     = dir;
         best.entry   = entry;
         best.sl      = sl;
         best.tp      = tp;
         best.fvgTime = r[j].time;
         best.name    = lv[L].name;
        }
     }
   return best.valid;
  }

//+------------------------------------------------------------------+
//| Order placement                                                  |
//+------------------------------------------------------------------+
bool PlaceLimit(const ulong magic, const IctSetup &st, const string modName)
  {
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return false;
   string tag = StringFormat("ICT %s %s %s", modName, st.dir > 0 ? "BUY" : "SELL", st.name);

   double entry   = NormalizePrice(st.entry);
   double sl      = NormalizePrice(st.sl);
   double tp      = NormalizePrice(st.tp);
   double minDist = MinStopDistance();

   // a limit must sit on the far side of the market
   if(st.dir > 0 && entry > tk.ask - minDist)
      return false;
   if(st.dir < 0 && entry < tk.bid + minDist)
      return false;
   if(MathAbs(entry - sl) < minDist || MathAbs(tp - entry) < minDist)
     {
      g_status = tag + ": stop too close (broker stops level)";
      return false;
     }

   ENUM_ORDER_TYPE calcType = (st.dir > 0) ? ORDER_TYPE_BUY : ORDER_TYPE_SELL;
   double lots = LotsForRisk(calcType, entry, sl);
   if(lots <= 0)
     {
      g_status = tag + ": lot size below minimum for this risk";
      return false;
     }

   // full risk of this trade must fit inside the daily-loss and drawdown buffers
   double lossAtSL = 0.0;
   if(!OrderCalcProfit(calcType, _Symbol, lots, entry, sl, lossAtSL))
      return false;
   double riskMoney = MathAbs(lossAtSL) + InpCommissionPerLot * lots;
   double eq        = AccountInfoDouble(ACCOUNT_EQUITY);
   double dayEq     = GVGet("dayEq", eq);
   double dayRoom   = dayEq * InpDailyLossPct / 100.0 - (dayEq - eq);
   double ddRoom    = eq - DrawdownFloor();
   if(riskMoney > dayRoom || riskMoney > ddRoom)
     {
      g_status = tag + ": skipped, not enough daily/max loss room";
      return false;
     }

   g_trade.SetExpertMagicNumber(magic);
   bool ok = (st.dir > 0) ?
             g_trade.BuyLimit(lots, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, tag) :
             g_trade.SellLimit(lots, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, tag);
   uint rc = g_trade.ResultRetcode();
   if(!ok || (rc != TRADE_RETCODE_DONE && rc != TRADE_RETCODE_PLACED))
     {
      PrintFormat("%s order failed: retcode %u (%s)", tag, rc, g_trade.ResultRetcodeDescription());
      return false;
     }
   PrintFormat("%s limit placed: %.2f lots @ %.2f SL %.2f TP %.2f risk %.2f", tag, lots, entry, sl, tp, riskMoney);
   g_status = tag + " limit placed";
   return true;
  }

//+------------------------------------------------------------------+
//| Session module: runs the ICT model inside one killzone           |
//+------------------------------------------------------------------+
void RunModule(const int mod)
  {
   if(!ModEnabled(mod))
      return;
   ulong  magic = ModMagic(mod);
   ulong  pTicket = 0;
   double pPrice = 0, pSL = 0;
   bool   hasPending = GetPending(magic, pTicket, pPrice, pSL);

   if(!InWindow(NYMinuteOfDay(), ModStart(mod), ModEnd(mod)))
     {
      if(hasPending && g_trade.OrderDelete(pTicket))
         Print(ModName(mod), ": pending deleted, killzone ended");
      return;
     }
   datetime lastBar = g_lastBar[mod];
   bool     newBar  = IsNewBar(InpEntryTF, lastBar);
   g_lastBar[mod]   = lastBar;
   if(!newBar)
      return;

   datetime kzStart = WindowStartServer(ModStart(mod));
   bool skip = false;
   if(mod == MOD_ASIA && !InpAsiaSunday)
     {
      MqlDateTime t;
      TimeToStruct((datetime)((long)kzStart - (long)ServerMinusNY() * 3600), t);
      skip = (t.day_of_week == 0); // Sunday-evening week open
     }
   if(!skip && CountEntriesSince(magic, kzStart) >= InpMaxTradesPerSession)
      skip = true;
   if(skip)
     {
      if(hasPending)
         g_trade.OrderDelete(pTicket);
      return;
     }

   IctSetup st;
   bool found = FindSetup(mod, st);

   if(hasPending)
     {
      if(found && MathAbs(NormalizePrice(st.entry) - pPrice) < _Point &&
         MathAbs(NormalizePrice(st.sl) - pSL) < _Point)
         return; // same setup, keep the order
      if(g_trade.OrderDelete(pTicket))
         Print(ModName(mod), found ? ": pending replaced by newer setup" : ": pending cancelled (expired/invalid)");
     }
   if(!found)
      return;
   if(!CanOpenNew())
      return;
   PlaceLimit(magic, st, ModName(mod));
  }

//+------------------------------------------------------------------+
//| Open-position management: session flatten, break-even, trailing  |
//+------------------------------------------------------------------+
void ManagePositions()
  {
   int nowMin = NYMinuteOfDay();
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return;
   double minDist = MinStopDistance();

   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong ticket = PositionGetTicket(i);
      if(ticket == 0)
         continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol)
         continue;
      ulong mg = (ulong)PositionGetInteger(POSITION_MAGIC);
      if(!IsOurMagic(mg))
         continue;
      int mod = (mg == MagicAsia()) ? MOD_ASIA : MOD_NY;

      // 1) never hold outside the module's session
      if(!InWindow(nowMin, ModStart(mod), ModFlat(mod)))
        {
         if(g_trade.PositionClose(ticket))
            PrintFormat("Closed #%I64u at session end", ticket);
         continue;
        }

      long   type = PositionGetInteger(POSITION_TYPE);
      double open = PositionGetDouble(POSITION_PRICE_OPEN);
      double sl   = PositionGetDouble(POSITION_SL);
      double tp   = PositionGetDouble(POSITION_TP);
      if(sl <= 0)
         continue;
      double newSL = sl;

      if(type == POSITION_TYPE_BUY)
        {
         double px = tk.bid;
         if(sl < open)                       // still carrying the initial risk
           {
            double risk = open - sl;
            if(InpBreakEvenR > 0 && px - open >= InpBreakEvenR * risk)
               newSL = open + InpBreakEvenLockR * risk;
           }
         else
            if(InpTrailATR > 0)
              {
               double atr = Buf(hATR, 0, 1);
               if(atr != EMPTY_VALUE)
                  newSL = MathMax(sl, px - InpTrailATR * atr);
              }
         newSL = NormalizePrice(newSL);
         if(newSL > sl + _Point && px - newSL >= minDist)
            g_trade.PositionModify(ticket, newSL, tp);
        }
      else
        {
         double px = tk.ask;
         if(sl > open)
           {
            double risk = sl - open;
            if(InpBreakEvenR > 0 && open - px >= InpBreakEvenR * risk)
               newSL = open - InpBreakEvenLockR * risk;
           }
         else
            if(InpTrailATR > 0)
              {
               double atr = Buf(hATR, 0, 1);
               if(atr != EMPTY_VALUE)
                  newSL = MathMin(sl, px + InpTrailATR * atr);
              }
         newSL = NormalizePrice(newSL);
         if(newSL < sl - _Point && newSL - px >= minDist)
            g_trade.PositionModify(ticket, newSL, tp);
        }
     }
  }

//+------------------------------------------------------------------+
//| Chart panel                                                      |
//+------------------------------------------------------------------+
string SessionName()
  {
   int m = NYMinuteOfDay();
   if(InWindow(m, InpAsiaStart, InpAsiaEnd))
      return "ASIA killzone";
   if(InWindow(m, InpAsiaStart, InpAsiaFlat))
      return "ASIA (manage only)";
   if(InWindow(m, InpNYStart, InpNYEnd))
      return "NY killzone";
   if(InWindow(m, InpNYStart, InpNYFlat))
      return "NY (manage only)";
   return "OUT OF SESSION";
  }

void DrawPanel(const bool allowed)
  {
   static datetime last = 0;
   if(TimeCurrent() == last)
      return;
   last = TimeCurrent();

   double eq    = AccountInfoDouble(ACCOUNT_EQUITY);
   double dayEq = GVGet("dayEq", eq);
   double dayPL = (dayEq > 0) ? (eq - dayEq) / dayEq * 100.0 : 0.0;
   string s = "XAUUSD ICT 2022 Prop EA\n";
   s += StringFormat("NY time %s | %s\n", TimeToString(NYTime(), TIME_MINUTES), SessionName());
   s += StringFormat("Day start %.2f | Day P/L %.2f%% (limit -%.2f%%)\n", dayEq, dayPL, InpDailyLossPct);
   s += StringFormat("Equity %.2f | DD floor %.2f\n", eq, DrawdownFloor());
   s += StringFormat("Spread %.0f pts | Trading %s\n", SpreadPoints(), allowed ? "ENABLED" : "BLOCKED");
   s += "Status: " + g_status;
   Comment(s);
  }

//+------------------------------------------------------------------+
//| Expert lifecycle                                                 |
//+------------------------------------------------------------------+
int OnInit()
  {
   if(StringFind(_Symbol, "XAU") < 0 && StringFind(_Symbol, "GOLD") < 0)
      Print("Warning: this EA is designed for XAUUSD, current symbol is ", _Symbol);

   if(InpRiskPct <= 0 || InpRiskPct > 5 || InpDailyLossPct <= 0 || InpMaxDrawdownPct <= 0 || InpRR <= 0)
     {
      Print("Invalid risk inputs");
      return INIT_PARAMETERS_INCORRECT;
     }
   if(!ValidHHMM(InpAsiaStart) || !ValidHHMM(InpAsiaEnd) || !ValidHHMM(InpAsiaFlat) ||
      !ValidHHMM(InpAsiaRefStart) || !ValidHHMM(InpAsiaRefEnd) ||
      !ValidHHMM(InpNYStart) || !ValidHHMM(InpNYEnd) || !ValidHHMM(InpNYFlat) ||
      !ValidHHMM(InpNYRef1Start) || !ValidHHMM(InpNYRef1End) ||
      !ValidHHMM(InpNYRef2Start) || !ValidHHMM(InpNYRef2End))
     {
      Print("Invalid session time input (use HHMM, e.g. 930 for 09:30, 0 for 00:00)");
      return INIT_PARAMETERS_INCORRECT;
     }

   g_gv = "XSP_" + (string)InpMagic + "_" + _Symbol + "_";
   if(MQLInfoInteger(MQL_TESTER))
      GlobalVariablesDeleteAll(g_gv);

   g_trade.SetDeviationInPoints(InpSlippagePoints);
   g_trade.SetTypeFillingBySymbol(_Symbol);

   hATR     = iATR(_Symbol, InpEntryTF, 14);
   hFastEMA = iMA(_Symbol, PERIOD_H1, InpBiasFastEMA, 0, MODE_EMA, PRICE_CLOSE);
   hSlowEMA = iMA(_Symbol, PERIOD_H1, InpBiasSlowEMA, 0, MODE_EMA, PRICE_CLOSE);
   if(hATR == INVALID_HANDLE || hFastEMA == INVALID_HANDLE || hSlowEMA == INVALID_HANDLE)
     {
      Print("Failed to create indicator handles");
      return INIT_FAILED;
     }

   // starting balance for the max-drawdown / profit-target rules
   if(InpInitialBalance > 0)
      GVSet("init", InpInitialBalance);
   else
      if(!GlobalVariableCheck(g_gv + "init"))
         GVSet("init", AccountInfoDouble(ACCOUNT_BALANCE));
   if(!GlobalVariableCheck(g_gv + "hwm"))
      GVSet("hwm", GVGet("init", AccountInfoDouble(ACCOUNT_BALANCE)));

   UpdateDay();
   PrintFormat("XAUUSD ICT 2022 Prop EA ready. Server-NY offset now %d h, start balance %.2f",
               ServerMinusNY(), GVGet("init", 0));
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   IndicatorRelease(hATR);
   IndicatorRelease(hFastEMA);
   IndicatorRelease(hSlowEMA);
   Comment("");
  }

void OnTick()
  {
   UpdateDay();
   bool allowed = RiskGuards();

   ManagePositions();
   if(NewsWindow())
     {
      DeletePendings("high-impact news");
      if(InpCloseBeforeNews && HasOpenPosition())
         CloseAll("high-impact news");
     }

   if(allowed)
     {
      RunModule(MOD_ASIA);
      RunModule(MOD_NY);
     }
   else
      DeletePendings("trading blocked");

   if(InpShowPanel)
      DrawPanel(allowed);
  }
//+------------------------------------------------------------------+
