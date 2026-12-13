//+------------------------------------------------------------------+
//|                                          XAUUSD_SessionProp.mq5  |
//|  XAUUSD session strategy for prop-firm accounts.                 |
//|   - Asia session : Bollinger/RSI mean reversion (ranging market) |
//|   - NY session   : pre-open range breakout with H1 trend filter  |
//|  Prop-firm guards: daily loss limit, max drawdown, profit target,|
//|  news filter, spread filter, trade caps, session flattening.     |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "1.00"
#property description "XAUUSD Asia mean-reversion + New York range-breakout EA"
#property description "built for prop-firm rules. Trades ONLY Asia and NY sessions."

#include <Trade/Trade.mqh>

//--- enums
enum ENUM_TIME_MODE
  {
   TIME_NY_CLOSE_SERVER = 0, // Server is NY-close (GMT+2/+3), fixed offset to NY
   TIME_FIXED_GMT       = 1  // Server has fixed GMT offset (EA handles US DST)
  };

enum ENUM_NY_SL_MODE
  {
   NY_SL_RANGE_MID      = 0, // Range midpoint
   NY_SL_RANGE_OPPOSITE = 1  // Opposite side of range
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
input int            InpMaxSpreadPoints  = 40;                   // Max spread to open a trade (points)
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
input int    InpMaxTradesPerSession = 1;     // Max entries per session
input int    InpMaxTradesPerDay     = 2;     // Max entries per server day
input int    InpMaxLossesPerDay     = 2;     // Stop for the day after N losing trades (0 = off)

input group "=== News filter (live/demo only, not in tester) ==="
input bool InpUseNewsFilter   = true; // Block entries around high-impact USD news
input int  InpNewsMinsBefore  = 30;   // Minutes before news
input int  InpNewsMinsAfter   = 30;   // Minutes after news
input bool InpCloseBeforeNews = true; // Close open trades inside the news window

input group "=== Asia session: mean reversion (times in New York, HHMM) ==="
input bool            InpAsiaEnabled     = true;       // Enable Asia module
input ENUM_TIMEFRAMES InpAsiaTF          = PERIOD_M15; // Signal timeframe
input int             InpAsiaStart       = 2000;       // Entry window start (20:00 NY)
input int             InpAsiaEnd         = 130;        // Entry window end (01:30 NY)
input int             InpAsiaFlat        = 230;        // Close all Asia trades at (02:30 NY)
input bool            InpAsiaSunday      = false;      // Trade the Sunday-night (week open) session
input int             InpAsiaBBPeriod    = 20;         // Bollinger period
input double          InpAsiaBBDev       = 2.0;        // Bollinger deviation
input int             InpAsiaRSIPeriod   = 14;         // RSI period
input double          InpAsiaRSILow      = 30.0;       // RSI oversold
input double          InpAsiaRSIHigh     = 70.0;       // RSI overbought
input int             InpAsiaADXPeriod   = 14;         // ADX period
input double          InpAsiaMaxADX      = 25.0;       // Only trade when ADX below (ranging)
input int             InpAsiaATRPeriod   = 14;         // ATR period
input double          InpAsiaSLBufferATR = 0.3;        // SL buffer beyond signal wick (ATR)
input double          InpAsiaMaxSLATR    = 2.0;        // Skip if SL distance > this (ATR)
input double          InpAsiaMinRR       = 1.0;        // Min reward:risk to the middle band

input group "=== New York session: range breakout (times in New York, HHMM) ==="
input bool            InpNYEnabled        = true;            // Enable NY module
input ENUM_TIMEFRAMES InpNYTF             = PERIOD_M5;       // Signal timeframe
input int             InpNYRangeStart     = 800;             // Range start (08:00 NY)
input int             InpNYRangeEnd       = 930;             // Range end = entry start (09:30 NY)
input int             InpNYEnd            = 1130;            // Entry window end (11:30 NY)
input int             InpNYFlat           = 1330;            // Close all NY trades at (13:30 NY)
input double          InpNYMinRangeATR    = 0.5;             // Min range size (H1 ATR multiples)
input double          InpNYMaxRangeATR    = 2.5;             // Max range size (H1 ATR multiples)
input double          InpNYBreakBufferATR = 0.1;             // Breakout buffer (signal-TF ATR)
input double          InpNYMaxChaseATR    = 0.5;             // Skip if close is this far past range (H1 ATR)
input ENUM_NY_SL_MODE InpNYSLMode         = NY_SL_RANGE_MID; // Stop-loss placement
input double          InpNYRR             = 2.0;             // Reward:risk
input bool            InpNYTrendFilter    = true;            // Require H1 EMA trend alignment
input int             InpNYFastEMA        = 50;              // H1 fast EMA
input int             InpNYSlowEMA        = 200;             // H1 slow EMA

input group "=== Trade management ==="
input double InpBreakEvenR     = 1.0;  // Move SL to break-even at +R (0 = off)
input double InpBreakEvenLockR = 0.05; // R locked in when moving to break-even
input double InpTrailATR       = 0.0;  // ATR trailing stop after break-even (0 = off)

//+------------------------------------------------------------------+
//| Globals                                                          |
//+------------------------------------------------------------------+
CTrade   g_trade;
int      hBands = INVALID_HANDLE, hRSI = INVALID_HANDLE, hADX = INVALID_HANDLE;
int      hAsiaATR = INVALID_HANDLE, hNYATR = INVALID_HANDLE, hH1ATR = INVALID_HANDLE;
int      hFastEMA = INVALID_HANDLE, hSlowEMA = INVALID_HANDLE;
datetime g_lastAsiaBar = 0, g_lastNYBar = 0;
string   g_gv     = "";   // global-variable prefix (state survives restarts)
string   g_status = "";   // last status message for the panel

ulong MagicAsia() { return InpMagic + 1; }
ulong MagicNY()   { return InpMagic + 2; }
bool  IsOurMagic(const ulong m) { return (m == MagicAsia() || m == MagicNY()); }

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

//+------------------------------------------------------------------+
//| Position / history helpers                                       |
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

void CloseAll(const string why)
  {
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
//| Order placement                                                  |
//+------------------------------------------------------------------+
bool OpenTrade(const ulong magic, const ENUM_ORDER_TYPE type, double sl, double tp, const string tag)
  {
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return false;
   double price = (type == ORDER_TYPE_BUY) ? tk.ask : tk.bid;
   sl = NormalizePrice(sl);
   tp = NormalizePrice(tp);

   if(type == ORDER_TYPE_BUY && !(sl < price && tp > price))
      return false;
   if(type == ORDER_TYPE_SELL && !(sl > price && tp < price))
      return false;

   double minDist = MinStopDistance();
   if(MathAbs(price - sl) < minDist || MathAbs(tp - price) < minDist)
     {
      g_status = tag + ": stop too close (broker stops level)";
      return false;
     }

   double lots = LotsForRisk(type, price, sl);
   if(lots <= 0)
     {
      g_status = tag + ": lot size below minimum for this risk";
      return false;
     }

   // Make sure this trade's full risk still fits inside the daily-loss and drawdown buffers
   double lossAtSL = 0.0;
   if(!OrderCalcProfit(type, _Symbol, lots, price, sl, lossAtSL))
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
   bool ok = (type == ORDER_TYPE_BUY) ?
             g_trade.Buy(lots, _Symbol, price, sl, tp, tag) :
             g_trade.Sell(lots, _Symbol, price, sl, tp, tag);
   uint rc = g_trade.ResultRetcode();
   if(!ok || (rc != TRADE_RETCODE_DONE && rc != TRADE_RETCODE_PLACED))
     {
      PrintFormat("%s order failed: retcode %u (%s)", tag, rc, g_trade.ResultRetcodeDescription());
      return false;
     }
   PrintFormat("%s opened: %.2f lots @ %.2f SL %.2f TP %.2f risk %.2f", tag, lots, price, sl, tp, riskMoney);
   g_status = tag + " opened";
   return true;
  }

//+------------------------------------------------------------------+
//| Asia module: mean reversion inside the Asian range               |
//+------------------------------------------------------------------+
void CheckAsia()
  {
   if(!InpAsiaEnabled)
      return;
   if(!IsNewBar(InpAsiaTF, g_lastAsiaBar))
      return;
   if(!InWindow(NYMinuteOfDay(), InpAsiaStart, InpAsiaEnd))
      return;

   datetime sessStart = WindowStartServer(InpAsiaStart);
   if(!InpAsiaSunday)
     {
      MqlDateTime t;
      TimeToStruct((datetime)((long)sessStart - (long)ServerMinusNY() * 3600), t);
      if(t.day_of_week == 0)
         return; // Sunday-evening week open: gaps and thin liquidity
     }
   if(CountEntriesSince(MagicAsia(), sessStart) >= InpMaxTradesPerSession)
      return;
   if(!CanOpenNew())
      return;

   double mid   = Buf(hBands, 0, 1);
   double upper = Buf(hBands, 1, 1);
   double lower = Buf(hBands, 2, 1);
   double rsi1  = Buf(hRSI, 0, 1);
   double rsi2  = Buf(hRSI, 0, 2);
   double adx   = Buf(hADX, 0, 1);
   double atr   = Buf(hAsiaATR, 0, 1);
   if(mid == EMPTY_VALUE || upper == EMPTY_VALUE || lower == EMPTY_VALUE || rsi1 == EMPTY_VALUE ||
      rsi2 == EMPTY_VALUE || adx == EMPTY_VALUE || atr == EMPTY_VALUE || atr <= 0)
      return;

   if(adx >= InpAsiaMaxADX)
     {
      g_status = StringFormat("Asia: trending (ADX %.1f), no fade", adx);
      return;
     }

   double o1 = iOpen(_Symbol, InpAsiaTF, 1);
   double h1 = iHigh(_Symbol, InpAsiaTF, 1);
   double l1 = iLow(_Symbol, InpAsiaTF, 1);
   double c1 = iClose(_Symbol, InpAsiaTF, 1);
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return;

   // LONG: wick pierced the lower band, candle closed back inside & bullish, RSI oversold
   if(l1 < lower && c1 > lower && c1 > o1 && MathMin(rsi1, rsi2) <= InpAsiaRSILow)
     {
      double entry = tk.ask;
      double sl    = l1 - InpAsiaSLBufferATR * atr;
      double risk  = entry - sl;
      double tp    = mid;
      if(risk > 0 && risk <= InpAsiaMaxSLATR * atr && (tp - entry) >= InpAsiaMinRR * risk)
         OpenTrade(MagicAsia(), ORDER_TYPE_BUY, sl, tp, "ASIA MR BUY");
      return;
     }

   // SHORT: wick pierced the upper band, candle closed back inside & bearish, RSI overbought
   if(h1 > upper && c1 < upper && c1 < o1 && MathMax(rsi1, rsi2) >= InpAsiaRSIHigh)
     {
      double entry = tk.bid;
      double sl    = h1 + InpAsiaSLBufferATR * atr;
      double risk  = sl - entry;
      double tp    = mid;
      if(risk > 0 && risk <= InpAsiaMaxSLATR * atr && (entry - tp) >= InpAsiaMinRR * risk)
         OpenTrade(MagicAsia(), ORDER_TYPE_SELL, sl, tp, "ASIA MR SELL");
     }
  }

//+------------------------------------------------------------------+
//| NY module: pre-open range breakout with H1 trend filter          |
//+------------------------------------------------------------------+
bool GetRange(const datetime from, const datetime to, double &hi, double &lo)
  {
   MqlRates r[];
   int n = CopyRates(_Symbol, InpNYTF, from, to - 1, r);
   int expected = (int)((to - from) / PeriodSeconds(InpNYTF));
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

void CheckNY()
  {
   if(!InpNYEnabled)
      return;
   if(!IsNewBar(InpNYTF, g_lastNYBar))
      return;
   if(!InWindow(NYMinuteOfDay(), InpNYRangeEnd, InpNYEnd))
      return;

   datetime rangeStart = WindowStartServer(InpNYRangeStart);
   datetime rangeEnd   = WindowStartServer(InpNYRangeEnd);
   if(rangeEnd <= rangeStart)
      return;
   if(CountEntriesSince(MagicNY(), rangeStart) >= InpMaxTradesPerSession)
      return;

   double hi, lo;
   if(!GetRange(rangeStart, rangeEnd, hi, lo))
      return;

   double h1atr = Buf(hH1ATR, 0, 1);
   double atr   = Buf(hNYATR, 0, 1);
   if(h1atr == EMPTY_VALUE || atr == EMPTY_VALUE || h1atr <= 0 || atr <= 0)
      return;

   double size = hi - lo;
   if(size < InpNYMinRangeATR * h1atr || size > InpNYMaxRangeATR * h1atr)
     {
      g_status = StringFormat("NY: range %.2f outside allowed size", size);
      return;
     }
   if(!CanOpenNew())
      return;

   bool trendUp = true, trendDn = true;
   if(InpNYTrendFilter)
     {
      double f  = Buf(hFastEMA, 0, 1);
      double s  = Buf(hSlowEMA, 0, 1);
      double hc = iClose(_Symbol, PERIOD_H1, 1);
      if(f == EMPTY_VALUE || s == EMPTY_VALUE)
         return;
      trendUp = (f > s && hc > s);
      trendDn = (f < s && hc < s);
     }

   double c1  = iClose(_Symbol, InpNYTF, 1);
   double c2  = iClose(_Symbol, InpNYTF, 2);
   double buf = InpNYBreakBufferATR * atr;
   double mid = (hi + lo) / 2.0;
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return;

   // LONG: first close above range high (+buffer), not over-extended, trend up
   if(trendUp && c1 > hi + buf && c2 <= hi + buf && (c1 - hi) <= InpNYMaxChaseATR * h1atr)
     {
      double entry = tk.ask;
      double sl    = (InpNYSLMode == NY_SL_RANGE_MID) ? mid : lo;
      double risk  = entry - sl;
      if(risk > 0)
         OpenTrade(MagicNY(), ORDER_TYPE_BUY, sl, entry + InpNYRR * risk, "NY BO BUY");
      return;
     }

   // SHORT: first close below range low (-buffer), not over-extended, trend down
   if(trendDn && c1 < lo - buf && c2 >= lo - buf && (lo - c1) <= InpNYMaxChaseATR * h1atr)
     {
      double entry = tk.bid;
      double sl    = (InpNYSLMode == NY_SL_RANGE_MID) ? mid : hi;
      double risk  = sl - entry;
      if(risk > 0)
         OpenTrade(MagicNY(), ORDER_TYPE_SELL, sl, entry - InpNYRR * risk, "NY BO SELL");
     }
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
      bool isAsia = (mg == MagicAsia());

      // 1) never hold outside the module's session
      bool hold = isAsia ? InWindow(nowMin, InpAsiaStart, InpAsiaFlat)
                         : InWindow(nowMin, InpNYRangeStart, InpNYFlat);
      if(!hold)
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
               double atr = Buf(isAsia ? hAsiaATR : hNYATR, 0, 1);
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
               double atr = Buf(isAsia ? hAsiaATR : hNYATR, 0, 1);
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
      return "ASIA (entries open)";
   if(InWindow(m, InpAsiaStart, InpAsiaFlat))
      return "ASIA (manage only)";
   if(InWindow(m, InpNYRangeStart, InpNYRangeEnd))
      return "NY (building range)";
   if(InWindow(m, InpNYRangeEnd, InpNYEnd))
      return "NY (entries open)";
   if(InWindow(m, InpNYRangeStart, InpNYFlat))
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
   string s = "XAUUSD Session Prop EA\n";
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

   if(InpRiskPct <= 0 || InpRiskPct > 5 || InpDailyLossPct <= 0 || InpMaxDrawdownPct <= 0)
     {
      Print("Invalid risk inputs");
      return INIT_PARAMETERS_INCORRECT;
     }
   if(!ValidHHMM(InpAsiaStart) || !ValidHHMM(InpAsiaEnd) || !ValidHHMM(InpAsiaFlat) ||
      !ValidHHMM(InpNYRangeStart) || !ValidHHMM(InpNYRangeEnd) || !ValidHHMM(InpNYEnd) ||
      !ValidHHMM(InpNYFlat))
     {
      Print("Invalid session time input (use HHMM, e.g. 930 for 09:30)");
      return INIT_PARAMETERS_INCORRECT;
     }

   g_gv = "XSP_" + (string)InpMagic + "_" + _Symbol + "_";
   if(MQLInfoInteger(MQL_TESTER))
      GlobalVariablesDeleteAll(g_gv);

   g_trade.SetDeviationInPoints(InpSlippagePoints);
   g_trade.SetTypeFillingBySymbol(_Symbol);

   hBands   = iBands(_Symbol, InpAsiaTF, InpAsiaBBPeriod, 0, InpAsiaBBDev, PRICE_CLOSE);
   hRSI     = iRSI(_Symbol, InpAsiaTF, InpAsiaRSIPeriod, PRICE_CLOSE);
   hADX     = iADX(_Symbol, InpAsiaTF, InpAsiaADXPeriod);
   hAsiaATR = iATR(_Symbol, InpAsiaTF, InpAsiaATRPeriod);
   hNYATR   = iATR(_Symbol, InpNYTF, 14);
   hH1ATR   = iATR(_Symbol, PERIOD_H1, 14);
   hFastEMA = iMA(_Symbol, PERIOD_H1, InpNYFastEMA, 0, MODE_EMA, PRICE_CLOSE);
   hSlowEMA = iMA(_Symbol, PERIOD_H1, InpNYSlowEMA, 0, MODE_EMA, PRICE_CLOSE);
   if(hBands == INVALID_HANDLE || hRSI == INVALID_HANDLE || hADX == INVALID_HANDLE ||
      hAsiaATR == INVALID_HANDLE || hNYATR == INVALID_HANDLE || hH1ATR == INVALID_HANDLE ||
      hFastEMA == INVALID_HANDLE || hSlowEMA == INVALID_HANDLE)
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
   PrintFormat("XAUUSD Session Prop EA ready. Server-NY offset now %d h, start balance %.2f",
               ServerMinusNY(), GVGet("init", 0));
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   IndicatorRelease(hBands);
   IndicatorRelease(hRSI);
   IndicatorRelease(hADX);
   IndicatorRelease(hAsiaATR);
   IndicatorRelease(hNYATR);
   IndicatorRelease(hH1ATR);
   IndicatorRelease(hFastEMA);
   IndicatorRelease(hSlowEMA);
   Comment("");
  }

void OnTick()
  {
   UpdateDay();
   bool allowed = RiskGuards();

   ManagePositions();
   if(InpCloseBeforeNews && HasOpenPosition() && NewsWindow())
      CloseAll("high-impact news");

   if(allowed)
     {
      CheckAsia();
      CheckNY();
     }
   if(InpShowPanel)
      DrawPanel(allowed);
  }
//+------------------------------------------------------------------+
