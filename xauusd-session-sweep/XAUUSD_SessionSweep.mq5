//+------------------------------------------------------------------+
//|                                       XAUUSD_SessionSweep.mq5    |
//|  Gold, 5-minute entries, buys and sells, two sessions:           |
//|    New York : 5-9am range, sweep 9-10:30, entry 10-11 (NY time)  |
//|    Asia     : the same clock times in Asia time (UTC+8)          |
//|  1H EMA 14 bias -> sweep -> 5m MSS with FVG -> limit at the      |
//|  FVG midpoint, stop behind the sweep wick, target 2R.            |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "1.00"
#property description "XAUUSD session sweep: 5-9am range, sweep, 5m MSS + FVG, 2R. New York and Asia sessions."

#include <Trade/Trade.mqh>

enum ENUM_LOT_MODE
{
   LOTS_RISK_PERCENT = 0,   // Risk % of balance
   LOTS_FIXED        = 1    // Fixed lots
};

input group "=== Sessions ==="
input bool   InpTradeNY        = true;    // Trade New York
input bool   InpTradeAsia      = true;    // Trade Asia
input int    InpAsiaUTC        = 8;       // Asia clock: 8 = China/HK/Singapore, 9 = Tokyo
input int    InpMaxTradesDay   = 1;       // Max trades a day, both sessions together (2 = one in each)

input group "=== New York times (HHMM, New York clock) ==="
input int    InpNYRangeStart   = 500;     // Range start
input int    InpNYRangeEnd     = 900;     // Range end = sweep window start
input int    InpNYSweepEnd     = 1030;    // Sweep window end
input int    InpNYEntryStart   = 1000;    // Entry window start
input int    InpNYEntryEnd     = 1100;    // Entry window end (unfilled order is deleted)
input int    InpNYFlat         = 1555;    // Close an open trade at

input group "=== Asia times (HHMM, Asia clock) ==="
input int    InpASRangeStart   = 500;     // Range start
input int    InpASRangeEnd     = 900;     // Range end = sweep window start
input int    InpASSweepEnd     = 1030;    // Sweep window end
input int    InpASEntryStart   = 1000;    // Entry window start
input int    InpASEntryEnd     = 1100;    // Entry window end (unfilled order is deleted)
input int    InpASFlat         = 1555;    // Close an open trade at

input group "=== Setup ==="
input int    InpEmaPeriod      = 14;      // 1H EMA period
input int    InpSwing          = 2;       // MSS swing: candles on each side
input double InpStrongATR      = 1.0;     // Strong candle: height at least x average candle
input double InpStrongBody     = 0.5;     // Strong candle: body at least this part of the height

input group "=== Stop and target (gold price, 10 = $10 move) ==="
input double InpStopBuffer     = 0.50;    // Stop beyond the sweep wick
input double InpMaxStop        = 15.0;    // No trade if the stop is wider than
input double InpRR             = 2.0;     // Target (x risk)
input bool   InpNeedLiquidity  = true;    // Need untouched liquidity at or beyond the target

input group "=== Size ==="
input ENUM_LOT_MODE InpLotMode = LOTS_RISK_PERCENT; // Lot size from
input double InpRiskPercent    = 0.5;     // Risk per trade (% of balance)
input double InpLots           = 0.01;    // Fixed lots
input double InpMaxSpread      = 0.80;    // No new order if the spread is above

input group "=== News ==="
input bool   InpSkipNews       = true;    // No trades on CPI, NFP and FOMC days
input string InpExtraDates     = "";      // More dates to skip (YYYY-MM-DD, comma separated)

input group "=== Broker time (New York and Asia times are worked out from it) ==="
input bool   InpAutoOffset     = true;    // Live: read the broker's UTC offset automatically
input int    InpServerUTC      = 2;       // Strategy Tester: broker UTC offset in winter
input bool   InpServerUSDST    = true;    // Broker adds 1 hour in US summer time

input group "=== General ==="
input long   InpMagic          = 20261225; // Magic number (Asia uses this + 1)
input bool   InpDraw           = true;    // Draw the setup
input bool   InpShowPanel      = true;    // Show the status text

// CPI, NFP (Employment Situation) and FOMC decision days, New York dates.
// Schedules change: check bls.gov and federalreserve.gov, and use InpExtraDates for new dates.
const string NEWS_CPI =
   "2024-01-11,2024-02-13,2024-03-12,2024-04-10,2024-05-15,2024-06-12,2024-07-11,2024-08-14,2024-09-11,2024-10-10,2024-11-13,2024-12-11,"
   "2025-01-15,2025-02-12,2025-03-12,2025-04-10,2025-05-13,2025-06-11,2025-07-15,2025-08-12,2025-09-11,2025-10-24,2025-12-18,"
   "2026-01-13,2026-02-13,2026-03-11,2026-04-10,2026-05-12,2026-06-10,2026-07-14,2026-08-12,2026-09-11,2026-10-14,2026-11-10,2026-12-10,"
   "2027-01-13,2027-02-11,2027-03-10,2027-04-13,2027-05-12,2027-06-10,2027-07-14,2027-08-11,2027-09-14,2027-10-14,2027-11-10,2027-12-10";
const string NEWS_NFP =
   "2024-01-05,2024-02-02,2024-03-08,2024-04-05,2024-05-03,2024-06-07,2024-07-05,2024-08-02,2024-09-06,2024-10-04,2024-11-01,2024-12-06,"
   "2025-01-10,2025-02-07,2025-03-07,2025-04-04,2025-05-02,2025-06-06,2025-07-03,2025-08-01,2025-09-05,2025-11-20,2025-12-16,"
   "2026-01-09,2026-02-11,2026-03-06,2026-04-03,2026-05-08,2026-06-05,2026-07-02,2026-08-07,2026-09-04,2026-10-02,2026-11-06,2026-12-04,"
   "2027-01-08,2027-02-05,2027-03-05,2027-04-02,2027-05-07,2027-06-04,2027-07-02,2027-08-06,2027-09-03,2027-10-08,2027-11-05,2027-12-03";
const string NEWS_FOMC =
   "2024-01-31,2024-03-20,2024-05-01,2024-06-12,2024-07-31,2024-09-18,2024-11-07,2024-12-18,"
   "2025-01-29,2025-03-19,2025-05-07,2025-06-18,2025-07-30,2025-09-17,2025-10-29,2025-12-10,"
   "2026-01-28,2026-03-18,2026-04-29,2026-06-17,2026-07-29,2026-09-16,2026-10-28,2026-12-09,"
   "2027-01-27,2027-03-17,2027-04-28,2027-06-09,2027-07-28,2027-09-15,2027-11-17";
const int NEWS_LAST_YEAR = 2027;

#define DAY 86400
#define BARS 2000

struct SessionCfg
{
   string name;
   bool   on, asia;
   int    r0, r1, s1, e0, e1, flat;   // minutes after midnight, session clock
   long   magic;
};

struct Level
{
   string name;
   bool   ok, takenHi, takenLo;
   double hi, lo;
};

struct Setup
{
   bool     swept, broke, sig;
   double   ext, swing, entry, gapHi, gapLo, sweptPrice;
   int      extBar, swingBar, mssBar, gapBar, sweepBar;
   string   sweptName;
};

CTrade     trade;
SessionCfg cfg[2];
MqlRates   r[];
int        n = 0;                 // closed 5-minute bars in r[]
long       nyT[], locT[];         // the same bars in New York and session time
double     atr[];                 // average height of the 14 candles up to each bar
int        hEma = INVALID_HANDLE;
datetime   lastBar = 0;
string     note[2];

//+------------------------------------------------------------------+
int Mins(const int hhmm) { return (hhmm / 100) * 60 + hhmm % 100; }

bool ValidTimes(const SessionCfg &c)
{
   return c.r0 >= 0 && c.r0 < c.r1 && c.r1 < c.s1 && c.r1 <= c.e0 && c.e0 < c.e1 && c.s1 <= c.e1 && c.e1 < c.flat && c.flat < 1440;
}

int OnInit()
{
   if(StringFind(_Symbol, "XAU") < 0 && StringFind(_Symbol, "GOLD") < 0)
   {
      Print("This EA is for XAUUSD (gold) only, not ", _Symbol);
      return INIT_FAILED;
   }
   cfg[0].name = "New York"; cfg[0].on = InpTradeNY; cfg[0].asia = false; cfg[0].magic = InpMagic;
   cfg[0].r0 = Mins(InpNYRangeStart); cfg[0].r1 = Mins(InpNYRangeEnd);  cfg[0].s1   = Mins(InpNYSweepEnd);
   cfg[0].e0 = Mins(InpNYEntryStart); cfg[0].e1 = Mins(InpNYEntryEnd);  cfg[0].flat = Mins(InpNYFlat);
   cfg[1].name = "Asia"; cfg[1].on = InpTradeAsia; cfg[1].asia = true; cfg[1].magic = InpMagic + 1;
   cfg[1].r0 = Mins(InpASRangeStart); cfg[1].r1 = Mins(InpASRangeEnd);  cfg[1].s1   = Mins(InpASSweepEnd);
   cfg[1].e0 = Mins(InpASEntryStart); cfg[1].e1 = Mins(InpASEntryEnd);  cfg[1].flat = Mins(InpASFlat);
   if(!ValidTimes(cfg[0]) || !ValidTimes(cfg[1]))
   {
      Print("Check the session times: range start < range end < sweep end <= entry end < close time");
      return INIT_PARAMETERS_INCORRECT;
   }
   if(InpEmaPeriod < 1 || InpSwing < 1 || InpRR <= 0 || InpMaxStop <= 0 || InpStopBuffer < 0 || InpMaxTradesDay < 1 ||
      (InpLotMode == LOTS_RISK_PERCENT ? InpRiskPercent <= 0 : InpLots <= 0))
   {
      Print("EMA, swing, target, stop, size and max trades must be above 0");
      return INIT_PARAMETERS_INCORRECT;
   }
   hEma = iMA(_Symbol, PERIOD_H1, InpEmaPeriod, 0, MODE_EMA, PRICE_CLOSE);
   if(hEma == INVALID_HANDLE) return INIT_FAILED;
   trade.SetTypeFillingBySymbol(_Symbol);
   trade.SetDeviationInPoints(50);
   lastBar = 0;
   return INIT_SUCCEEDED;
}

void OnDeinit(const int reason)
{
   if(hEma != INVALID_HANDLE) IndicatorRelease(hEma);
   ObjectsDeleteAll(0, "SS_");
   Comment("");
}

//+------------------------------------------------------------------+
//| Time: broker -> UTC -> New York (US summer time) or Asia (fixed) |
//+------------------------------------------------------------------+
long NthSunday(const int year, const int mon, const int nth)
{
   MqlDateTime d;
   ZeroMemory(d);
   d.year = year; d.mon = mon; d.day = 1;
   datetime first = StructToTime(d);
   TimeToStruct(first, d);
   return (long)first + ((7 - d.day_of_week) % 7 + 7 * (nth - 1)) * DAY;
}

bool IsUSDST(const long utc)
{
   MqlDateTime d;
   TimeToStruct((datetime)utc, d);
   return utc >= NthSunday(d.year, 3, 2) + 7 * 3600 && utc < NthSunday(d.year, 11, 1) + 6 * 3600;
}

int WinterOffset()   // broker's UTC offset in winter, seconds
{
   if(!InpAutoOffset || MQLInfoInteger(MQL_TESTER)) return InpServerUTC * 3600;
   int off = (int)MathRound((double)((long)TimeTradeServer() - (long)TimeGMT()) / 1800.0) * 1800;
   if(InpServerUSDST && IsUSDST((long)TimeGMT())) off -= 3600;
   return off;
}

long ToUTC(const long server, const int winter)
{
   long utc = server - winter;
   if(InpServerUSDST && IsUSDST(utc - 3600)) utc -= 3600;
   return utc;
}

long ToNY(const long utc)   { return utc + (IsUSDST(utc) ? -4 : -5) * 3600; }
long ToAsia(const long utc) { return utc + InpAsiaUTC * 3600; }
long ToSession(const int s, const long utc) { return cfg[s].asia ? ToAsia(utc) : ToNY(utc); }
int  MinuteOf(const long t) { return (int)((t % DAY) / 60); }
long TradingDay(const long ny) { return (ny + 6 * 3600) / DAY; }   // 18:00 to 17:00 New York

//+------------------------------------------------------------------+
void OnTick()
{
   long nowUTC = ToUTC((long)TimeCurrent(), WinterOffset());
   for(int s = 0; s < 2; s++) CloseOnTime(s, nowUTC);

   datetime bt = iTime(_Symbol, PERIOD_M5, 0);
   if(bt == 0 || bt == lastBar) return;

   bool active = false;
   for(int s = 0; s < 2; s++)
   {
      int m = MinuteOf(ToSession(s, nowUTC));
      if(cfg[s].on && m > cfg[s].r1 && m < cfg[s].e1) active = true;
      else note[s] = HasPosition(cfg[s].magic) ? "in a trade" : cfg[s].on ? "waiting for the session" : "off";
   }
   if(active && !LoadBars()) return;      // history not ready: try again on the next tick
   lastBar = bt;
   for(int s = 0; s < 2; s++)
   {
      int m = MinuteOf(ToSession(s, nowUTC));
      if(cfg[s].on && m > cfg[s].r1 && m < cfg[s].e1) RunSession(s, nowUTC);
   }
   if(InpShowPanel) Comment("XAUUSD Session Sweep\nNew York: ", note[0], "\nAsia: ", note[1]);
}

// Unfilled orders are deleted at the end of the entry window, open trades closed at the close time.
void CloseOnTime(const int s, const long nowUTC)
{
   long now = ToSession(s, nowUTC);
   int  m = MinuteOf(now), win = WinterOffset();
   for(int i = OrdersTotal() - 1; i >= 0; i--)
   {
      ulong t = OrderGetTicket(i);
      if(t == 0 || OrderGetInteger(ORDER_MAGIC) != cfg[s].magic || OrderGetString(ORDER_SYMBOL) != _Symbol) continue;
      long day = ToSession(s, ToUTC((long)OrderGetInteger(ORDER_TIME_SETUP), win)) / DAY;
      if(day != now / DAY || m < cfg[s].e0 || m >= cfg[s].e1) trade.OrderDelete(t);
   }
   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      ulong t = PositionGetTicket(i);
      if(t == 0 || PositionGetInteger(POSITION_MAGIC) != cfg[s].magic || PositionGetString(POSITION_SYMBOL) != _Symbol) continue;
      long day = ToSession(s, ToUTC((long)PositionGetInteger(POSITION_TIME), win)) / DAY;
      if(day != now / DAY || m >= cfg[s].flat) trade.PositionClose(t);
   }
}

//+------------------------------------------------------------------+
bool LoadBars()
{
   n = CopyRates(_Symbol, PERIOD_M5, 1, BARS, r);      // oldest first
   if(n < 300) return false;
   ArrayResize(nyT, n); ArrayResize(locT, n); ArrayResize(atr, n);
   int win = WinterOffset();
   for(int i = 0; i < n; i++)
   {
      nyT[i] = ToNY(ToUTC((long)r[i].time, win));
      double sum = 0;
      int from = MathMax(0, i - 13);
      for(int k = from; k <= i; k++)
      {
         double hi = r[k].high, lo = r[k].low;
         if(k > 0) { hi = MathMax(hi, r[k - 1].close); lo = MathMin(lo, r[k - 1].close); }
         sum += hi - lo;
      }
      atr[i] = sum / (i - from + 1);
   }
   return true;
}

// High and low of the last time window [m0, m1) that ended before bar "start", and whether price has taken them since.
void FindLevel(Level &v, const string name, const int start, const int m0, const int m1)
{
   v.name = name; v.ok = false; v.takenHi = false; v.takenLo = false; v.hi = 0; v.lo = 0;
   int last = start - 1;
   while(last >= 0 && (MinuteOf(nyT[last]) < m0 || MinuteOf(nyT[last]) >= m1)) last--;
   if(last < 0) return;
   v.ok = true; v.hi = r[last].high; v.lo = r[last].low;
   for(int i = last; i >= 0 && TradingDay(nyT[i]) == TradingDay(nyT[last]); i--)
      if(MinuteOf(nyT[i]) >= m0 && MinuteOf(nyT[i]) < m1) { v.hi = MathMax(v.hi, r[i].high); v.lo = MathMin(v.lo, r[i].low); }
   for(int i = last + 1; i < start; i++) Take(v, r[i]);
}

void Take(Level &v, const MqlRates &b)
{
   if(b.high > v.hi) v.takenHi = true;
   if(b.low  < v.lo) v.takenLo = true;
}

//+------------------------------------------------------------------+
void RunSession(const int s, const long nowUTC)
{
   SessionCfg c = cfg[s];
   int  win = WinterOffset();
   long now = ToSession(s, nowUTC), day = now / DAY;
   for(int i = 0; i < n; i++) locT[i] = ToSession(s, ToUTC((long)r[i].time, win));

   // today's range and the first bar after it
   int start = n, first = -1;
   while(start > 0 && locT[start - 1] / DAY == day && MinuteOf(locT[start - 1]) >= c.r1) start--;
   Level lv[4];
   lv[0].name = "Range"; lv[0].ok = false; lv[0].takenHi = false; lv[0].takenLo = false; lv[0].hi = 0; lv[0].lo = 0;
   for(int i = start - 1; i >= 0 && locT[i] / DAY == day && MinuteOf(locT[i]) >= c.r0; i--)
   {
      lv[0].hi = lv[0].ok ? MathMax(lv[0].hi, r[i].high) : r[i].high;
      lv[0].lo = lv[0].ok ? MathMin(lv[0].lo, r[i].low)  : r[i].low;
      lv[0].ok = true; first = i;
   }
   if(start >= n || !lv[0].ok || MinuteOf(locT[start]) >= c.r1 + 30) { note[s] = "no range today"; return; }
   double mid = (lv[0].hi + lv[0].lo) / 2;

   // the sessions before this one, and the previous day (target only)
   if(c.asia) { FindLevel(lv[1], "London", start, 120, 300);  FindLevel(lv[2], "New York", start, 480, 1020); }
   else       { FindLevel(lv[1], "Asia", start, 1200, 1440);  FindLevel(lv[2], "London", start, 120, 300); }
   PreviousDay(lv[3], start);

   // replay the session bar by bar, buys (0) and sells (1)
   Setup z[2];
   for(int k = 0; k < 2; k++)
   {
      z[k].swept = false; z[k].broke = false; z[k].sig = false; z[k].extBar = -1; z[k].swingBar = -1;
      z[k].ext = 0; z[k].swing = 0; z[k].entry = 0; z[k].gapHi = 0; z[k].gapLo = 0; z[k].sweptPrice = 0;
      z[k].mssBar = -1; z[k].gapBar = -1; z[k].sweepBar = -1; z[k].sweptName = "";
   }
   for(int i = start; i < n; i++)
   {
      for(int k = 0; k < 2; k++) Step(z[k], k == 0 ? 1 : -1, i, lv, MinuteOf(locT[i]) < c.s1);
      for(int j = 0; j < 4; j++) if(lv[j].ok) Take(lv[j], r[i]);
   }

   int ema = EmaDirection(), show = ema < 0 ? 1 : 0;
   if(InpDraw) DrawSession(s, lv[0], mid, first, start, z[show], show == 0 ? 1 : -1);

   // an order whose setup is gone is deleted; with an order or trade on, nothing else to do
   ulong ticket = 0;
   int pdir = Pending(c.magic, ticket);
   if(pdir != 0)
   {
      if(!z[pdir > 0 ? 0 : 1].sig) { trade.OrderDelete(ticket); note[s] = "setup gone, order deleted"; }
      else note[s] = "limit order waiting";
      return;
   }
   if(HasPosition(c.magic)) { note[s] = "in a trade"; return; }

   long tradingStart = (long)TimeCurrent() - (ToNY(nowUTC) + 6 * 3600) % DAY;
   if(Entries((datetime)r[start].time, c.magic, c.magic) > 0)                            { note[s] = "done for this session"; return; }
   if(Entries((datetime)tradingStart, InpMagic, InpMagic + 1) + OpenOrders() >= InpMaxTradesDay) { note[s] = "max trades for the day reached"; return; }
   string why;
   if(NewsDay(day, why))                { note[s] = why; return; }
   if(ema == 0)                         { note[s] = "1H EMA is flat or has too little history"; return; }

   string side = ema > 0 ? "buy" : "sell";
   Setup q = z[show];
   if(!q.swept)                         { note[s] = side + ": waiting for the sweep"; return; }
   if(!q.sig)                           { note[s] = side + ": " + (q.broke ? "MSS without a strong FVG, no trade" : "swept " + q.sweptName + ", waiting for the MSS"); return; }
   if(MinuteOf(now) < c.e0)             { note[s] = side + ": setup ready, waiting for the entry window"; return; }
   Place(s, ema, q, lv, mid, side);
}

void PreviousDay(Level &v, const int start)
{
   v.name = "Previous day"; v.ok = false; v.takenHi = false; v.takenLo = false; v.hi = 0; v.lo = 0;
   long today = TradingDay(nyT[start]);
   int last = start - 1;
   while(last >= 0 && TradingDay(nyT[last]) == today) last--;
   if(last < 0) return;
   v.ok = true; v.hi = r[last].high; v.lo = r[last].low;
   for(int i = last; i >= 0 && TradingDay(nyT[i]) == TradingDay(nyT[last]); i--) { v.hi = MathMax(v.hi, r[i].high); v.lo = MathMin(v.lo, r[i].low); }
   for(int i = last + 1; i < start; i++) Take(v, r[i]);
}

// One closed bar of the setup: sweep -> MSS (first close beyond the last swing) -> FVG of a strong candle in that move.
void Step(Setup &z, const int dir, const int i, const Level &lv[], const bool sweepTime)
{
   double ext = dir > 0 ? r[i].low : r[i].high;
   if(!z.swept)
   {
      if(!sweepTime) return;
      for(int j = 0; j < 3; j++)
      {
         if(!lv[j].ok || (dir > 0 ? lv[j].takenLo : lv[j].takenHi)) continue;
         double p = dir > 0 ? lv[j].lo : lv[j].hi;
         if((ext - p) * dir < 0) { z.swept = true; z.sweepBar = i; z.sweptName = lv[j].name; z.sweptPrice = p; break; }
      }
      if(!z.swept) return;
      NewExtreme(z, dir, i);
   }
   else if((ext - z.ext) * dir < 0) NewExtreme(z, dir, i);

   if(z.broke || z.swingBar < 0 || i - 1 < z.extBar || (r[i - 1].close - z.swing) * dir <= 0) return;
   z.broke = true; z.mssBar = i - 1;
   for(int j = i - 1; j >= MathMax(z.extBar, 2); j--)            // j = middle candle of the gap, newest first
   {
      double a = dir > 0 ? r[j - 1].high : r[j - 1].low, b = dir > 0 ? r[j + 1].low : r[j + 1].high;
      double size = r[j].high - r[j].low;
      if((b - a) * dir > 0 && size >= InpStrongATR * atr[j - 1] && (r[j].close - r[j].open) * dir >= InpStrongBody * size)
      {
         z.sig = true; z.gapBar = j; z.gapHi = MathMax(a, b); z.gapLo = MathMin(a, b);
         z.entry = NormalizeDouble((a + b) / 2, _Digits);
         return;
      }
   }
}

void NewExtreme(Setup &z, const int dir, const int i)
{
   z.ext = dir > 0 ? r[i].low : r[i].high;
   z.extBar = i; z.broke = false; z.sig = false; z.swingBar = -1;
   for(int j = i - InpSwing; j > MathMax(InpSwing, i - 100); j--)
   {
      double p = dir > 0 ? r[j].high : r[j].low;
      bool ok = true;
      for(int k = 1; k <= InpSwing && ok; k++)
      {
         double left = dir > 0 ? r[j - k].high : r[j - k].low, right = dir > 0 ? r[j + k].high : r[j + k].low;
         ok = (p - left) * dir > 0 && (p - right) * dir >= 0;
      }
      if(ok) { z.swing = p; z.swingBar = j; return; }
   }
}

// 1 = rising, -1 = falling: last completed hour against the hour before.
int EmaDirection()
{
   double e[];
   if(CopyBuffer(hEma, 0, 1, 2, e) != 2 || iBars(_Symbol, PERIOD_H1) < InpEmaPeriod * 4) return 0;
   return e[1] > e[0] ? 1 : e[1] < e[0] ? -1 : 0;
}

//+------------------------------------------------------------------+
void Place(const int s, const int dir, const Setup &q, const Level &lv[], const double mid, const string side)
{
   double ask = SymbolInfoDouble(_Symbol, SYMBOL_ASK), bid = SymbolInfoDouble(_Symbol, SYMBOL_BID), spread = ask - bid;
   double entry = q.entry;
   if((entry - mid) * dir > 0)
   { note[s] = side + ": entry is in the wrong half of the range"; return; }
   // a sell is closed at the ask, so its stop gets the spread on top
   double sl = NormalizeDouble(q.ext - dir * InpStopBuffer + (dir < 0 ? spread : 0), _Digits);
   double risk = (entry - sl) * dir;
   if(risk > InpMaxStop + 1e-9)
   { note[s] = side + StringFormat(": stop needs %.2f, more than %.2f", risk, InpMaxStop); return; }
   double tp = NormalizeDouble(entry + dir * InpRR * risk, _Digits);
   string liq = "";
   for(int j = 0; j < 4 && liq == ""; j++)
      if(lv[j].ok && !(dir > 0 ? lv[j].takenHi : lv[j].takenLo) && ((dir > 0 ? lv[j].hi : lv[j].lo) - tp) * dir >= 0) liq = lv[j].name;
   if(InpNeedLiquidity && liq == "")    { note[s] = side + ": no untouched liquidity beyond the target"; return; }
   if(spread > InpMaxSpread)            { note[s] = side + ": spread too wide"; return; }
   if((r[n - 1].close - entry) * dir <= 0 || ((dir > 0 ? ask : bid) - entry) * dir <= SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point)
   { note[s] = side + ": price is already through or too close to the entry"; return; }

   double lots = Lots(dir, entry, sl);
   if(lots <= 0) { note[s] = side + ": the smallest lot risks more than the setting allows"; return; }
   trade.SetExpertMagicNumber((ulong)cfg[s].magic);
   string text = cfg[s].asia ? "Sweep Asia" : "Sweep NY";
   bool ok = dir > 0 ? trade.BuyLimit(lots, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, text)
                     : trade.SellLimit(lots, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, text);
   if(!ok || (trade.ResultRetcode() != TRADE_RETCODE_DONE && trade.ResultRetcode() != TRADE_RETCODE_PLACED))
   { note[s] = side + ": order refused, " + trade.ResultRetcodeDescription(); Print(cfg[s].name, " ", note[s]); return; }
   note[s] = side + StringFormat(" limit %.2f, stop %.2f, target %.2f, %.2f lots", entry, sl, tp, lots);
   Print(cfg[s].name, " ", note[s], ", swept ", q.sweptName, liq == "" ? "" : ", liquidity: " + liq);
   if(InpDraw)
   {
      DrawTrade(s, "Entry", entry, clrGold);
      DrawTrade(s, "SL", sl, clrRed);
      DrawTrade(s, "TP", tp, clrLimeGreen);
   }
}

double Lots(const int dir, const double entry, const double sl)
{
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP), lo = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN), hi = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   double lots = InpLots;
   if(step <= 0) return 0;
   if(InpLotMode == LOTS_RISK_PERCENT)
   {
      double loss = 0;
      if(!OrderCalcProfit(dir > 0 ? ORDER_TYPE_BUY : ORDER_TYPE_SELL, _Symbol, 1.0, entry, sl, loss) || loss >= 0) return 0;
      lots = AccountInfoDouble(ACCOUNT_BALANCE) * InpRiskPercent / 100.0 / -loss;
   }
   lots = MathFloor(lots / step + 1e-6) * step;
   if(lots < lo - 1e-9) return 0;
   return NormalizeDouble(MathMin(lots, hi), 2);
}

//+------------------------------------------------------------------+
int Pending(const long magic, ulong &ticket)
{
   for(int i = OrdersTotal() - 1; i >= 0; i--)
   {
      ulong t = OrderGetTicket(i);
      if(t == 0 || OrderGetInteger(ORDER_MAGIC) != magic || OrderGetString(ORDER_SYMBOL) != _Symbol) continue;
      ticket = t;
      return OrderGetInteger(ORDER_TYPE) == ORDER_TYPE_BUY_LIMIT ? 1 : -1;
   }
   return 0;
}

int OpenOrders()
{
   ulong t = 0;
   return (Pending(InpMagic, t) != 0 ? 1 : 0) + (Pending(InpMagic + 1, t) != 0 ? 1 : 0);
}

bool HasPosition(const long magic)
{
   for(int i = PositionsTotal() - 1; i >= 0; i--)
   {
      ulong t = PositionGetTicket(i);
      if(t != 0 && PositionGetInteger(POSITION_MAGIC) == magic && PositionGetString(POSITION_SYMBOL) == _Symbol) return true;
   }
   return false;
}

// Different positions opened since "from" (a part-filled order counts once).
int Entries(const datetime from, const long m1, const long m2)
{
   if(!HistorySelect(from, TimeCurrent() + DAY)) return 1000;      // history unreadable: do not risk an extra trade
   int cnt = 0;
   long last = -1;
   for(int i = 0; i < HistoryDealsTotal(); i++)
   {
      ulong t = HistoryDealGetTicket(i);
      if(t == 0 || HistoryDealGetString(t, DEAL_SYMBOL) != _Symbol || HistoryDealGetInteger(t, DEAL_ENTRY) != DEAL_ENTRY_IN) continue;
      long m = HistoryDealGetInteger(t, DEAL_MAGIC), id = HistoryDealGetInteger(t, DEAL_POSITION_ID);
      if((m != m1 && m != m2) || id == last) continue;
      last = id; cnt++;
   }
   return cnt;
}

bool NewsDay(const long day, string &why)
{
   string d = TimeToString((datetime)(day * DAY), TIME_DATE);     // yyyy.mm.dd
   StringReplace(d, ".", "-");
   if(StringFind(InpExtraDates, d) >= 0)              { why = "skipped: date in your list"; return true; }
   if(!InpSkipNews) return false;
   if(StringFind(NEWS_CPI, d) >= 0)                   { why = "no trade: CPI day";  return true; }
   if(StringFind(NEWS_NFP, d) >= 0)                   { why = "no trade: NFP day";  return true; }
   if(StringFind(NEWS_FOMC, d) >= 0)                  { why = "no trade: FOMC day"; return true; }
   if((int)StringToInteger(StringSubstr(d, 0, 4)) > NEWS_LAST_YEAR) { why = "no trade: the news dates end in 2027, update the EA"; return true; }
   return false;
}

//+------------------------------------------------------------------+
//| Drawing: 1-pixel lines, replaced every session                   |
//+------------------------------------------------------------------+
void Line(const string id, const datetime t1, const double p1, const datetime t2, const double p2, const color col, const ENUM_LINE_STYLE style, const string text)
{
   string name = "SS_" + id;
   ObjectDelete(0, name);
   ObjectCreate(0, name, OBJ_TREND, 0, t1, p1, t2, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, col);
   ObjectSetInteger(0, name, OBJPROP_STYLE, style);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, 1);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
   ObjectDelete(0, name + "_t");
   if(text == "") return;
   ObjectCreate(0, name + "_t", OBJ_TEXT, 0, t2, p2);
   ObjectSetString(0, name + "_t", OBJPROP_TEXT, " " + text);
   ObjectSetInteger(0, name + "_t", OBJPROP_COLOR, col);
   ObjectSetInteger(0, name + "_t", OBJPROP_FONTSIZE, 8);
   ObjectSetInteger(0, name + "_t", OBJPROP_ANCHOR, ANCHOR_LEFT);
}

void Box(const string id, const datetime t1, const double p1, const datetime t2, const double p2, const color col, const bool fill)
{
   string name = "SS_" + id;
   ObjectDelete(0, name);
   ObjectCreate(0, name, OBJ_RECTANGLE, 0, t1, p1, t2, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, col);
   ObjectSetInteger(0, name, OBJPROP_FILL, fill);
   ObjectSetInteger(0, name, OBJPROP_BACK, true);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
}

string DrawId(const int s, const string what)   // one set of drawings per session and day
{
   return (cfg[s].asia ? "AS_" : "NY_") + IntegerToString(locT[n - 1] / DAY) + "_" + what;
}

void DrawSession(const int s, const Level &range, const double mid, const int first, const int start, const Setup &z, const int dir)
{
   datetime end = r[n - 1].time;
   Box(DrawId(s, "range"), r[first].time, range.hi, r[start].time, range.lo, cfg[s].asia ? clrMediumPurple : clrDarkOrange, false);
   Line(DrawId(s, "mid"), r[first].time, mid, end, mid, clrGray, STYLE_DOT, "50%");
   // clear old marks first: a new low or high restarts the setup
   string marks[3] = {"sweep", "mss", "fvg"};
   for(int i = 0; i < 3; i++) { ObjectDelete(0, "SS_" + DrawId(s, marks[i])); ObjectDelete(0, "SS_" + DrawId(s, marks[i]) + "_t"); }
   if(!z.swept) return;
   Line(DrawId(s, "sweep"), r[start].time, z.sweptPrice, r[z.extBar].time, z.sweptPrice, clrDodgerBlue, STYLE_DASH,
        z.sweptName + (dir > 0 ? " low swept" : " high swept"));
   if(z.broke) Line(DrawId(s, "mss"), r[z.swingBar].time, z.swing, r[z.mssBar].time, z.swing, clrAqua, STYLE_SOLID, "MSS");
   if(z.sig) Box(DrawId(s, "fvg"), r[z.gapBar - 1].time, z.gapHi, end, z.gapLo, dir > 0 ? clrSeaGreen : clrIndianRed, true);
}

void DrawTrade(const int s, const string what, const double price, const color col)
{
   datetime t = r[n - 1].time;
   Line(DrawId(s, what), t, price, t + 3600, price, col, STYLE_SOLID, what + " " + DoubleToString(price, 2));
}
//+------------------------------------------------------------------+
