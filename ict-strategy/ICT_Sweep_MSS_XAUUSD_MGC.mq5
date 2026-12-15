//+------------------------------------------------------------------+
//|                                   ICT_Sweep_MSS_XAUUSD_MGC.mq5   |
//|  ICT Liquidity Sweep -> MSS -> FVG + OB / Breaker  (5-minute)    |
//|                                                                  |
//|  BUY : sell-side liquidity (old low) swept -> bullish MSS (close |
//|        above the last swing high) -> MSS leg holds a bullish FVG |
//|        AND a bullish order block or breaker block.               |
//|  SELL: buy-side liquidity (old high) swept -> bearish MSS (close |
//|        below the last swing low) -> MSS leg holds a bearish FVG  |
//|        AND a bearish order block or breaker block.               |
//|  ENTRY: limit at the FVG midpoint (session FVG near the session  |
//|         high/low). InpBreakerEntry = true: breaker body instead. |
//|  STOP : sweep swing low/high, max 15 points. TARGET: 15 points.  |
//|  1 lot, max 2 trades/day (1 per session), max risk 150,          |
//|  Asia + New York only.                                           |
//|  A+ MODEL (on by default): NY 07:00-10:00 + Asia 20:00-24:00,    |
//|  only Asia / London / NY / previous-day high-low sweeps, 1H bias,|
//|  MSS body >= 1.0 x ATR, entry 40-79% into the sweep -> MSS move, |
//|  10 pts room, max 10-pt stop, 1 per session, 2 a day, 8 a week.  |
//+------------------------------------------------------------------+
#property copyright   "aryaman114"
#property version     "1.00"
#property description "ICT liquidity sweep + MSS + FVG/OB/Breaker strategy for XAUUSD and MGC (5m)."

#include <Trade/Trade.mqh>

enum ENUM_RISK_MODE
  {
   RISK_AUTO     = 2, // Auto: Points on XAUUSD, account currency otherwise
   RISK_CURRENCY = 0, // Account currency
   RISK_POINTS   = 1  // Points
  };

//--------------------------------------------------------------------- inputs
input group "Sessions (New York time)"
input int    InpServerMinusNY  = 7;     // Broker server time minus New York time (hours)
input bool   InpUseAsia        = true;  // Trade Asia session
input int    InpAsiaStart      = 2000;  // Asia start (HHMM, New York)
input int    InpAsiaEnd        = 2400;  // Asia end (HHMM, New York)
input bool   InpUseNY          = true;  // Trade New York session
input int    InpNYStart        = 700;   // New York start (HHMM, New York)
input int    InpNYEnd          = 1100;  // New York end (HHMM, New York)
input int    InpDayResetHour   = 18;    // New trading day starts at hour (New York)
input bool   InpFlatAtEnd      = false; // Close an open trade when the session ends

input group "Risk & trade management"
input double InpPointSize      = 1.0;   // 1 point = price units (gold: 1.00 = $1 move)
input bool   InpBreakerEntry   = false; // Entry at breaker body (false = FVG midpoint, breaker = confluence)
input double InpTPPts          = 15;    // Take profit (points)
input double InpMaxSLPts       = 15;    // Max stop loss (points)
input double InpSLBufPts       = 0.0;   // Stop buffer beyond the swing (points)
input double InpLots           = 1.0;   // Lots / contracts per trade
input ENUM_RISK_MODE InpRiskMode = RISK_AUTO; // Max risk measured in
input double InpMaxRisk        = 150;   // Max risk per trade
input int    InpMaxTrades      = 2;     // Max trades per day
input int    InpMaxPerSession  = 1;     // Max trades per session (Asia / New York)
input bool   InpUseBE          = true;  // Move stop to breakeven
input double InpBETriggerPts   = 10;    // Breakeven after price moves (points)
input double InpBEOffsetPts    = 0;     // Breakeven offset beyond entry (points, 0 = at entry)
input ulong  InpMagic          = 26051401; // Magic number
input int    InpDeviation      = 50;    // Max slippage for market fills (MT5 points)

input group "Setup detection"
input ENUM_TIMEFRAMES InpTF    = PERIOD_M5; // Setup timeframe
input int    InpLiqLen         = 5;     // Liquidity swing strength (bars each side)
input int    InpLiqAge         = 288;   // Liquidity lookback (bars)
input bool   InpUseHTFLiq      = true;  // Also use Asia H/L and previous-day H/L as liquidity
input int    InpMsLen          = 1;     // Structure swing strength for MSS
input int    InpMssWindow      = 24;    // Max bars from sweep to MSS
input double InpMinFvgPts      = 0.5;   // Min FVG size (points)
input bool   InpFvgInSession   = true;  // FVG only from candles inside the session
input double InpFvgNearPts     = 10;    // FVG max distance from session high (sells) / low (buys), points (0 = off)
input int    InpObDepth        = 10;    // Order block search depth (bars)
input int    InpBrkDepth       = 5;     // Breaker search depth (bars)
input int    InpBrkRun         = 5;     // Max candles in breaker (incl. continuation candles)
input bool   InpBrkInSession   = true;  // Breaker only from candles after the session start
input int    InpExpiryBars     = 24;    // Cancel unfilled entry after (bars)
input int    InpWarmupBars     = 1000;  // History bars replayed at start (builds liquidity map)

input group "A+ model (New York + Asia windows)"
input bool   InpAPlus          = true;  // A+ model: use the rules below
input int    InpAPStart        = 700;   // Trading window start (HHMM, New York)
input int    InpAPEnd          = 1000;  // Trading window end (HHMM, New York)
input bool   InpAPAsia         = true;  // Also trade the Asia window
input int    InpAPAsiaStart    = 2000;  // Asia window start (HHMM, New York)
input int    InpAPAsiaEnd      = 2400;  // Asia window end (HHMM, New York)
input bool   InpAPMajorLiq     = true;  // Only sweeps of Asia / London / New York / previous-day high or low
input int    InpLondonStart    = 200;   // London session start (HHMM, New York) for its high / low
input int    InpLondonEnd      = 500;   // London session end (HHMM, New York)
input ENUM_TIMEFRAMES InpBiasTF = PERIOD_H1; // Bias timeframe (buy above / sell below the EMA)
input int    InpBiasLen        = 50;    // Bias EMA length
input double InpAPDispMult     = 1.0;   // MSS candle body at least ATR(14) x
input int    InpAPMssBars      = 24;    // Max bars from sweep to MSS
input bool   InpAPZone         = true;  // Entry in premium (sells) / discount (buys) of the sweep -> MSS move
input double InpAPZoneLo       = 40;    // Zone from (% retracement)
input double InpAPZoneHi       = 79;    // Zone to (% retracement)
input bool   InpAPRoom         = true;  // Room to target: no old high / low in the way
input double InpAPRoomPts      = 10;    // Room needed (points)
input double InpAPMaxSL        = 10;    // Max stop (points): wider setups are skipped
input int    InpAPPerDay       = 2;     // Max trades per day (still max 1 per session)
input int    InpAPPerWeek      = 8;     // Max trades per week
input bool   InpAPSkipMon      = false; // Skip Monday
input bool   InpAPSkipFri      = false; // Skip Friday

input group "Visuals"
input bool   InpDraw           = true;  // Draw sweeps, MSS, FVG, OB/breaker, levels
input bool   InpShowPanel      = true;  // Show info panel (chart comment)

//-------------------------------------------------------------------- globals
struct LiqLevel
  {
   double   price;
   datetime t;
   bool     major;    // Asia / London / New York / previous-day level
  };

CTrade    trade;
MqlRates  R[];
int       g_rates   = 0;
int       g_b       = 1;      // shift of the bar being processed (1 = last closed bar)
datetime  g_lastBar = 0;
string    PFX       = "ICTMSS_";

LiqLevel  g_bsl[];            // buy-side liquidity (old highs)
LiqLevel  g_ssl[];            // sell-side liquidity (old lows)

double    g_lastSH = 0;  datetime g_lastSHT = 0;
double    g_lastSL = 0;  datetime g_lastSLT = 0;

bool      g_bearArmed = false; double g_bearExt = 0; datetime g_bearExtT = 0; double g_bearMss = 0; datetime g_bearMssT = 0;
bool      g_bullArmed = false; double g_bullExt = 0; datetime g_bullExtT = 0; double g_bullMss = 0; datetime g_bullMssT = 0;

bool      g_asiaHas = false; double g_asiaHi = 0, g_asiaLo = 0;
bool      g_lonHas  = false; double g_lonHi  = 0, g_lonLo  = 0;
bool      g_nyHas   = false; double g_nyHi   = 0, g_nyLo   = 0;
double    g_bearLow  = 0;    // lowest low since the sweep (premium / discount)
double    g_bullHigh = 0;    // highest high since the sweep
int       g_emaH     = INVALID_HANDLE;
bool      g_dayHas  = false; double g_dayHi  = 0, g_dayLo  = 0;

ulong     g_pendTicket = 0;
int       g_pendDir    = 0;
datetime  g_pendBarT   = 0;
datetime  g_sessStartT  = 0;     // first candle of the current session
double    g_sessHi = 0, g_sessLo = 0;   // running high / low of the current session
double    g_pendEntry  = 0, g_pendSL = 0, g_pendTP = 0;

//==================================================================== helpers
datetime ToNY(const datetime srv)          { return (datetime)((long)srv - (long)InpServerMinusNY * 3600); }
int      HHMMtoMin(const int hhmm)         { return (hhmm / 100) * 60 + hhmm % 100; }

int NYMinutes(const datetime srv)
  {
   long ny = (long)ToNY(srv);
   long s  = ((ny % 86400) + 86400) % 86400;
   return (int)(s / 60);
  }

bool InWindow(const int m, const int startHHMM, const int endHHMM)
  {
   int s = HHMMtoMin(startHHMM), e = HHMMtoMin(endHHMM);
   if(s == e) return false;
   if(s < e)  return (m >= s && m < e);
   return (m >= s || m < e);                       // window wraps past midnight
  }

bool InAsia(const datetime t)      { return InWindow(NYMinutes(t), InpAsiaStart, InpAsiaEnd); }
bool InNY(const datetime t)        { return InWindow(NYMinutes(t), InpNYStart, InpNYEnd); }
bool InTradeSess(const datetime t) { return (InpUseAsia && InAsia(t)) || (InpUseNY && InNY(t)); }
// 1 = Asia, 2 = New York, 0 = outside the trading sessions
int  SessionOf(const datetime t)   { if(InpUseAsia && InAsia(t)) return 1; if(InpUseNY && InNY(t)) return 2; return 0; }
string SessName(const int s)       { return s == 1 ? "Asia" : s == 2 ? "New York" : "Closed"; }
bool InLondon(const datetime t)    { return InWindow(NYMinutes(t), InpLondonStart, InpLondonEnd); }
// Trading-day weekday (day starts at InpDayResetHour NY, so Sunday-evening Asia = Monday), 0 = Monday ... 6 = Sunday
int  NYDow(const datetime t)       { long d = ((long)ToNY(t) + (long)(24 - InpDayResetHour) * 3600) / 86400; return (int)((d + 3) % 7); }
bool DayOK(const datetime t)
  {
   int d = NYDow(t);
   return !(InpAPSkipMon && d == 0) && !(InpAPSkipFri && d == 4);
  }
// Where new orders may be placed / stay open: the session, and in the A+ model only its window
bool TradeWindow(const datetime t)
  {
   if(!InTradeSess(t)) return false;
   if(!InpAPlus) return true;
   int  m      = NYMinutes(t);
   bool nyWin  = InpUseNY && InNY(t) && InWindow(m, InpAPStart, InpAPEnd);
   bool asWin  = InpUseAsia && InpAPAsia && InAsia(t) && InWindow(m, InpAPAsiaStart, InpAPAsiaEnd);
   return (nyWin || asWin) && DayOK(t);
  }
int    MaxPerDay()  { return InpAPlus ? InpAPPerDay : InpMaxTrades; }
int    MssWin()     { return InpAPlus ? InpAPMssBars : InpMssWindow; }
double MaxSLPts()   { return InpAPlus ? InpAPMaxSL : InpMaxSLPts; }

long DayKey(const datetime srv)
  {
   long shifted = (long)ToNY(srv) + (long)(24 - InpDayResetHour) * 3600;
   return shifted / 86400;
  }

// Start of the trading week (Sunday dayReset hour, New York) in server time
datetime WeekStartServer(const datetime srv)
  {
   long shift   = (long)(24 - InpDayResetHour) * 3600;
   long shifted = (long)ToNY(srv) + shift;
   long dk      = shifted / 86400;
   long wk      = dk - ((dk + 3) % 7);            // back to Monday of the shifted calendar
   return (datetime)(wk * 86400 - shift + (long)InpServerMinusNY * 3600);
  }

datetime DayStartServer(const datetime srv)
  {
   long shift   = (long)(24 - InpDayResetHour) * 3600;
   long shifted = (long)ToNY(srv) + shift;
   long nyStart = (shifted / 86400) * 86400 - shift;
   return (datetime)(nyStart + (long)InpServerMinusNY * 3600);
  }

// Bars between the processed bar and time t (like Pine: bar_index - barOf(t))
int Off(const datetime t) { return iBarShift(_Symbol, InpTF, t, false) - g_b; }

double NormPrice(const double p)
  {
   double tick = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(tick <= 0) tick = _Point;
   return NormalizeDouble(MathRound(p / tick) * tick, _Digits);
  }

double NormVol(const double v)
  {
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double vmin = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   double vmax = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   double x = (step > 0) ? MathFloor(v / step + 1e-9) * step : v;
   x = MathMax(vmin, MathMin(vmax, x));
   return NormalizeDouble(x, 8);
  }

void AddLevel(LiqLevel &a[], const double p, const datetime t, const bool major = false)
  {
   int n = ArraySize(a);
   ArrayResize(a, n + 1);
   a[n].price = p;
   a[n].t     = t;
   a[n].major = major;
  }

// Room to target: false if an untouched level sits between the entry and `room` beyond it
bool RoomOK(const LiqLevel &a[], const double e, const bool up, const double room)
  {
   for(int i = 0; i < ArraySize(a); i++)
     {
      double p = a[i].price;
      if(up ? (p > e && p - e < room) : (p < e && e - p < room)) return false;
     }
   return true;
  }

// Higher-timeframe bias from the last closed bias-timeframe candle: 1 = up, -1 = down, 0 = unknown
int BiasDir(const datetime t)
  {
   if(g_emaH == INVALID_HANDLE) return 0;
   int sh = iBarShift(_Symbol, InpBiasTF, t, false);
   if(sh < 0) return 0;
   double c = iClose(_Symbol, InpBiasTF, sh + 1);
   double buf[];
   if(c <= 0 || CopyBuffer(g_emaH, 0, sh + 1, 1, buf) != 1) return 0;
   return c > buf[0] ? 1 : c < buf[0] ? -1 : 0;
  }

// Displacement: body of bar i at least mult x ATR(14)
bool DispOK(const int i, const double mult)
  {
   if(i + 15 >= g_rates) return false;
   double sum = 0;
   for(int k = i; k < i + 14; k++)
      sum += MathMax(R[k].high - R[k].low, MathMax(MathAbs(R[k].high - R[k + 1].close), MathAbs(R[k].low - R[k + 1].close)));
   return MathAbs(R[i].close - R[i].open) >= mult * sum / 14.0;
  }

// A+ model filters for a setup (dir 1 = buy, -1 = sell); why = reason when it fails
bool APlusOK(const int dir, const int b, const double e, const double rawDist, string &why)
  {
   if(!InpAPlus) return true;
   const double ps = InpPointSize;
   if(BiasDir(R[b].time) != dir)            { why = "against the " + EnumToString(InpBiasTF) + " bias"; return false; }
   if(!DispOK(b, InpAPDispMult))            { why = "MSS candle without displacement"; return false; }
   if(rawDist > InpAPMaxSL * ps)            { why = "stop wider than " + DoubleToString(InpAPMaxSL, 1) + " points"; return false; }
   if(InpAPZone)
     {
      double hi = dir == -1 ? g_bearExt : g_bullHigh, lo = dir == -1 ? g_bearLow : g_bullExt;
      double rng = hi - lo;
      double retr = rng > 0 ? (dir == -1 ? (e - lo) : (hi - e)) / rng * 100.0 : -1;
      if(retr < InpAPZoneLo || retr > InpAPZoneHi) { why = "entry outside the premium / discount zone"; return false; }
     }
   if(InpAPRoom && !(dir == -1 ? RoomOK(g_ssl, e, false, InpAPRoomPts * ps) : RoomOK(g_bsl, e, true, InpAPRoomPts * ps)))
     { why = "old high / low in the way of the target"; return false; }
   return true;
  }

void RemoveAt(LiqLevel &a[], const int i)
  {
   int n = ArraySize(a);
   for(int j = i; j < n - 1; j++) a[j] = a[j + 1];
   ArrayResize(a, n - 1);
  }

bool IsPivotHigh(const int p, const int len)
  {
   if(p + len >= g_rates || p - len < g_b) return false;
   double h = R[p].high;
   for(int j = 1; j <= len; j++)
     {
      if(R[p + j].high >= h) return false;   // left side
      if(R[p - j].high >  h) return false;   // right side
     }
   return true;
  }

bool IsPivotLow(const int p, const int len)
  {
   if(p + len >= g_rates || p - len < g_b) return false;
   double l = R[p].low;
   for(int j = 1; j <= len; j++)
     {
      if(R[p + j].low <= l) return false;
      if(R[p - j].low <  l) return false;
     }
   return true;
  }

// Most recent untouched FVG within the last d bars (MSS leg). k = offset of 3rd candle.
// Most recent unfilled FVG in the last d bars that is near ref (session high for bearish,
// session low for bullish FVGs; maxDist <= 0 = no limit)
bool FindFVG(const bool bull, const int d, const double minSize, const double ref, const double maxDist,
             double &top, double &bot, int &kOut)
  {
   top = 0; bot = 0; kOut = -1;
   if(d < 2) return false;
   double runHi = -DBL_MAX, runLo = DBL_MAX;
   for(int k = 0; k <= d - 2; k++)
     {
      int i = g_b + k;
      if(i + 2 >= g_rates) break;
      double t = 0, b = 0;
      bool   f = false;
      if(bull && R[i].low > R[i + 2].high)        { t = R[i].low;      b = R[i + 2].high; f = true; }
      else if(!bull && R[i].high < R[i + 2].low)  { t = R[i + 2].low;  b = R[i].high;     f = true; }
      if(f && t - b >= minSize)
        {
         double mid = (t + b) / 2.0;
         bool untouched = bull ? (runLo > mid) : (runHi < mid);
         bool nearOK    = maxDist <= 0 || (bull ? b - ref <= maxDist : ref - t <= maxDist);
         if(untouched && nearOK) { top = t; bot = b; kOut = k; return true; }
        }
      runHi = MathMax(runHi, R[i].high);
      runLo = MathMin(runLo, R[i].low);
     }
   return false;
  }

// Offset of the first up-close (wantUp) / down-close candle at or before fromOff
int LastCandle(const int fromOff, const int depth, const bool wantUp)
  {
   if(fromOff < 0) return -1;
   for(int k = fromOff; k <= fromOff + depth; k++)
     {
      int i = g_b + k;
      if(i >= g_rates) break;
      bool ok = wantUp ? (R[i].close > R[i].open) : (R[i].close < R[i].open);
      if(ok) return k;
     }
   return -1;
  }

bool IsColour(const int k, const bool up)
  {
   int i = g_b + k;
   if(k < 0 || i >= g_rates) return false;
   return up ? (R[i].close > R[i].open) : (R[i].close < R[i].open);
  }

// Picks the breaker block from candles AFTER THE SESSION START (offsets = bars ago):
//   mOff = broken swing, xOff = sweep candle, sOff = first candle of the session.
// Swing inside the session: first wanted-colour candle at or before the swing (InpBrkDepth back,
// never before the session start). Swing before the session start: first wanted-colour candle
// after the session start, before the sweep. Same-colour neighbours are merged body to body
// (max InpBrkRun candles), never outside the session.
// Returns the offset of the newest candle (-1 = none); oldest gets the oldest candle's offset.
int PickBreaker(const int mOff, const int xOff, const int sOff, const bool up, double &top, double &bot, int &oldest)
  {
   top = 0; bot = 0; oldest = -1;
   if(mOff < 0 || xOff < 0 || sOff < 0) return -1;
   int found = -1, newLim = -1;
   if(mOff <= sOff)
     {
      newLim = mOff;
      int lim = MathMin(mOff + InpBrkDepth, sOff);
      for(int k = mOff; k <= lim; k++) if(IsColour(k, up)) { found = k; break; }
     }
   else if(xOff + 1 <= sOff)
     {
      newLim = xOff + 1;
      for(int k = sOff; k >= newLim; k--) if(IsColour(k, up)) { found = k; break; }
     }
   if(found < 0) return -1;
   int i = g_b + found;
   top = MathMax(R[i].open, R[i].close); bot = MathMin(R[i].open, R[i].close);
   oldest = found;
   int newest = found, n = 1;
   for(int j = found + 1; n < InpBrkRun && j <= sOff && IsColour(j, up); j++, n++)
     {
      i = g_b + j; top = MathMax(top, MathMax(R[i].open, R[i].close)); bot = MathMin(bot, MathMin(R[i].open, R[i].close)); oldest = j;
     }
   for(int j = found - 1; n < InpBrkRun && j >= newLim && IsColour(j, up); j--, n++)
     {
      i = g_b + j; top = MathMax(top, MathMax(R[i].open, R[i].close)); bot = MathMin(bot, MathMin(R[i].open, R[i].close)); newest = j;
     }
   return newest;
  }

// FVG search depth: the MSS leg, cut at the session start when InpFvgInSession is on
int FvgDepth(const int d)
  {
   if(!InpFvgInSession) return d;
   if(g_sessStartT <= 0 || SessionOf(R[g_b].time) == 0) return -1;
   return MathMin(d, Off(g_sessStartT));
  }

// Offset of the first candle of the current session (breaker search limit)
int SessOff()
  {
   if(!InpBrkInSession) return 100000;
   if(g_sessStartT <= 0) return -1;
   return Off(g_sessStartT);
  }

//============================================================ trading helpers
bool HasPosition()
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) == _Symbol && (ulong)PositionGetInteger(POSITION_MAGIC) == InpMagic)
         return true;
     }
   return false;
  }

void CloseOurPositions(const string why)
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) == _Symbol && (ulong)PositionGetInteger(POSITION_MAGIC) == InpMagic)
        {
         if(trade.PositionClose(tk)) Print("Closed position ", tk, ": ", why);
        }
     }
  }

// Trades opened since `from`. sess = 0: all; 1 / 2: only those placed in Asia / New York.
int TradesSince(const datetime from, const int sess)
  {
   datetime now  = TimeCurrent();
   if(!HistorySelect(from, now + 3600)) return 0;
   int n = 0;
   for(int i = HistoryDealsTotal() - 1; i >= 0; i--)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0) continue;
      if(HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol) continue;
      if((ulong)HistoryDealGetInteger(d, DEAL_MAGIC) != InpMagic) continue;
      if(HistoryDealGetInteger(d, DEAL_ENTRY) != DEAL_ENTRY_IN) continue;
      if(sess != 0)
        {
         datetime t   = (datetime)HistoryDealGetInteger(d, DEAL_TIME);
         ulong    ord = (ulong)HistoryDealGetInteger(d, DEAL_ORDER);
         if(ord != 0)
           {
            datetime setup = (datetime)HistoryOrderGetInteger(ord, ORDER_TIME_SETUP);
            if(setup > 0) t = setup;
           }
         if(SessionOf(t) != sess) continue;
        }
      n++;
     }
   return n;
  }

// Trades opened today (sess as above) and this trading week
int TradesToday(const int sess = 0) { return TradesSince(DayStartServer(TimeCurrent()), sess); }
int TradesWeek()                    { return TradesSince(WeekStartServer(TimeCurrent()), 0); }

void DeleteOurPendings()
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk == 0) continue;
      if(OrderGetString(ORDER_SYMBOL) == _Symbol && (ulong)OrderGetInteger(ORDER_MAGIC) == InpMagic)
         trade.OrderDelete(tk);
     }
   g_pendTicket = 0;
   g_pendDir    = 0;
  }

// Pick up a pending order left by a previous run of this EA
void RecoverPending()
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong tk = OrderGetTicket(i);
      if(tk == 0) continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol || (ulong)OrderGetInteger(ORDER_MAGIC) != InpMagic) continue;
      ENUM_ORDER_TYPE ty = (ENUM_ORDER_TYPE)OrderGetInteger(ORDER_TYPE);
      g_pendTicket = tk;
      g_pendDir    = (ty == ORDER_TYPE_BUY_LIMIT) ? 1 : -1;
      g_pendBarT   = (datetime)OrderGetInteger(ORDER_TIME_SETUP);
      g_pendEntry  = OrderGetDouble(ORDER_PRICE_OPEN);
      g_pendSL     = OrderGetDouble(ORDER_SL);
      g_pendTP     = OrderGetDouble(ORDER_TP);
      return;
     }
  }

bool IsXAU()
  {
   string sym = _Symbol;
   StringToUpper(sym);
   return StringFind(sym, "XAU") >= 0;
  }

// Points mode when chosen, or in Auto mode on XAUUSD; account currency otherwise (e.g. MGC)
bool UsePointsRisk() { return InpRiskMode == RISK_POINTS || (InpRiskMode == RISK_AUTO && IsXAU()); }

bool RiskOK(const int dir, const double entry, const double sl, double &risk)
  {
   double dist = MathAbs(entry - sl);
   if(UsePointsRisk())
     {
      risk = dist / InpPointSize;
      return risk <= InpMaxRisk + 1e-9;
     }
   double vol = NormVol(InpLots), profit = 0;
   ENUM_ORDER_TYPE t = (dir == 1) ? ORDER_TYPE_BUY : ORDER_TYPE_SELL;
   if(OrderCalcProfit(t, _Symbol, vol, entry, sl, profit))
      risk = MathAbs(profit);
   else
     {
      double tv = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_VALUE);
      double ts = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
      risk = (ts > 0) ? dist / ts * tv * vol : 0;
     }
   return risk <= InpMaxRisk + 1e-6;
  }

// Place the entry. Returns true if an order (limit or market) was sent.
bool PlaceEntry(const int dir, double entry, double sl, double tp, const string why)
  {
   if(!TradeWindow(TimeCurrent()))           { Print("Setup skipped: outside the trading window"); return false; }
   if(HasPosition())                         { Print("Setup skipped: a trade is already open"); return false; }
   if(TradesToday() >= MaxPerDay())          { Print("Setup skipped: max trades for today reached"); return false; }
   if(InpAPlus && TradesWeek() >= InpAPPerWeek) { Print("Setup skipped: max trades for this week reached"); return false; }
   int sess = SessionOf(TimeCurrent());
   if(TradesToday(sess) >= InpMaxPerSession) { Print("Setup skipped: ", SessName(sess), " session already has its trade"); return false; }

   DeleteOurPendings();                       // a fresh setup replaces an older unfilled one

   entry = NormPrice(entry); sl = NormPrice(sl); tp = NormPrice(tp);
   double vol     = NormVol(InpLots);
   double ask     = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   double bid     = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double minDist = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;
   string cmt     = (dir == 1 ? "ICT Buy @ " : "ICT Sell @ ") + why;
   bool   ok      = false;

   if(MathAbs(entry - sl) < minDist || MathAbs(tp - entry) < minDist)
     { Print("Setup skipped: SL/TP closer than broker stops level"); return false; }

   if(dir == 1)
     {
      if(entry < ask - minDist)
         ok = trade.BuyLimit(vol, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, cmt);
      else if(ask <= entry && ask - sl >= minDist && tp - ask >= minDist)
         ok = trade.Buy(vol, _Symbol, ask, sl, tp, cmt + " (mkt)");   // price already at/through entry
      else
        { Print("Setup skipped: entry too close to current price"); return false; }
     }
   else
     {
      if(entry > bid + minDist)
         ok = trade.SellLimit(vol, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, cmt);
      else if(bid >= entry && sl - bid >= minDist && bid - tp >= minDist)
         ok = trade.Sell(vol, _Symbol, bid, sl, tp, cmt + " (mkt)");
      else
        { Print("Setup skipped: entry too close to current price"); return false; }
     }

   uint rc = trade.ResultRetcode();
   if(!ok || (rc != TRADE_RETCODE_DONE && rc != TRADE_RETCODE_PLACED && rc != TRADE_RETCODE_DONE_PARTIAL))
     {
      Print("Order failed: ", rc, " ", trade.ResultRetcodeDescription());
      return false;
     }

   if(trade.RequestType() == ORDER_TYPE_BUY_LIMIT || trade.RequestType() == ORDER_TYPE_SELL_LIMIT)
     {
      g_pendTicket = trade.ResultOrder();
      g_pendDir    = dir;
      g_pendBarT   = R[g_b].time;
      g_pendEntry  = entry; g_pendSL = sl; g_pendTP = tp;
     }
   string msg = _Symbol + (dir == 1 ? " BUY " : " SELL ") + DoubleToString(entry, _Digits) +
                " | SL " + DoubleToString(sl, _Digits) + " | TP " + DoubleToString(tp, _Digits) + " | " + why;
   Print(msg);
   if(!MQLInfoInteger(MQL_TESTER)) Alert(msg);
   return true;
  }

// Housekeeping for the unfilled order, run on every new bar
void ManagePendingBar()
  {
   if(g_pendTicket == 0) return;
   if(!OrderSelect(g_pendTicket)) { g_pendTicket = 0; g_pendDir = 0; return; }   // filled or removed
   bool expired = Off(g_pendBarT) >= InpExpiryBars;
   bool offSess = !TradeWindow(TimeCurrent());
   bool maxed   = TradesToday() >= MaxPerDay() || (InpAPlus && TradesWeek() >= InpAPPerWeek);
   if(expired || offSess || maxed)
     {
      Print("Pending entry cancelled: ", expired ? "expired" : offSess ? "trading window ended" : "trade limit");
      DeleteOurPendings();
     }
  }

// Cancel the unfilled order if price reaches the target first (checked every tick)
void ManagePendingTick()
  {
   if(g_pendTicket == 0) return;
   if(!OrderSelect(g_pendTicket)) { g_pendTicket = 0; g_pendDir = 0; return; }
   double bid = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   bool ranAway = (g_pendDir == 1) ? (bid >= g_pendTP) : (bid <= g_pendTP);
   if(ranAway)
     {
      Print("Pending entry cancelled: price reached the target before filling");
      DeleteOurPendings();
     }
  }

// Breakeven: once price is InpBETriggerPts in profit, move the stop to entry (+ offset)
void ManageBreakeven()
  {
   if(!InpUseBE) return;
   double trig    = InpBETriggerPts * InpPointSize;
   double off     = InpBEOffsetPts * InpPointSize;
   double tick    = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(tick <= 0) tick = _Point;
   double minDist = (double)MathMax(SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL),
                                    SymbolInfoInteger(_Symbol, SYMBOL_TRADE_FREEZE_LEVEL)) * _Point;
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong tk = PositionGetTicket(i);
      if(tk == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol || (ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;
      double open = PositionGetDouble(POSITION_PRICE_OPEN);
      double sl   = PositionGetDouble(POSITION_SL);
      double tp   = PositionGetDouble(POSITION_TP);
      if(PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY)
        {
         double bid   = SymbolInfoDouble(_Symbol, SYMBOL_BID);
         double newSL = NormPrice(open + off);
         if(bid - open >= trig && (sl == 0 || sl < newSL - tick / 2) && bid - newSL >= minDist)
            if(trade.PositionModify(tk, newSL, tp)) Print("Stop moved to breakeven ", DoubleToString(newSL, _Digits));
        }
      else
        {
         double ask   = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
         double newSL = NormPrice(open - off);
         if(open - ask >= trig && (sl == 0 || sl > newSL + tick / 2) && newSL - ask >= minDist)
            if(trade.PositionModify(tk, newSL, tp)) Print("Stop moved to breakeven ", DoubleToString(newSL, _Digits));
        }
     }
  }

//=================================================================== drawing
void DrawLine(const string name, datetime t1, double p1, datetime t2, double p2, color c, int width, ENUM_LINE_STYLE st)
  {
   if(ObjectFind(0, name) >= 0) ObjectDelete(0, name);
   ObjectCreate(0, name, OBJ_TREND, 0, t1, p1, t2, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, width);
   ObjectSetInteger(0, name, OBJPROP_STYLE, st);
   ObjectSetInteger(0, name, OBJPROP_RAY_RIGHT, false);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
  }

void DrawBox(const string name, datetime t1, double p1, datetime t2, double p2, color c, const string txt)
  {
   if(ObjectFind(0, name) >= 0) ObjectDelete(0, name);
   ObjectCreate(0, name, OBJ_RECTANGLE, 0, t1, p1, t2, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_FILL, true);
   ObjectSetInteger(0, name, OBJPROP_BACK, true);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
   ObjectSetString(0, name, OBJPROP_TOOLTIP, txt);
   string lbl = name + "_t";
   if(ObjectFind(0, lbl) >= 0) ObjectDelete(0, lbl);
   ObjectCreate(0, lbl, OBJ_TEXT, 0, t1, MathMax(p1, p2));
   ObjectSetString(0, lbl, OBJPROP_TEXT, txt);
   ObjectSetInteger(0, lbl, OBJPROP_COLOR, c);
   ObjectSetInteger(0, lbl, OBJPROP_FONTSIZE, 7);
   ObjectSetInteger(0, lbl, OBJPROP_ANCHOR, ANCHOR_LEFT_LOWER);
  }

void DrawSweep(const bool high, datetime t, double price)
  {
   if(!InpDraw) return;
   string name = PFX + (high ? "bsl_" : "ssl_") + IntegerToString((long)t);
   if(ObjectFind(0, name) >= 0) return;
   ObjectCreate(0, name, OBJ_ARROW, 0, t, price);
   ObjectSetInteger(0, name, OBJPROP_ARROWCODE, 251);
   ObjectSetInteger(0, name, OBJPROP_COLOR, high ? clrRed : clrLime);
   ObjectSetInteger(0, name, OBJPROP_ANCHOR, high ? ANCHOR_BOTTOM : ANCHOR_TOP);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
  }

void DrawSetup(const int dir, datetime mssT, double mssLvl, datetime fvgT, double fTop, double fBot,
               datetime zoneT, double zTop, double zBot, const string zTxt, double e, double sl, double tp)
  {
   if(!InpDraw) return;
   datetime now = R[g_b].time;
   datetime end = now;                                // boxes stop at the session end
   for(int j = 1; j <= InpExpiryBars; j++)
     {
      datetime t = (datetime)((long)now + (long)j * PeriodSeconds(InpTF));
      if(!InTradeSess(t)) break;
      end = t;
     }
   string   id  = PFX + IntegerToString((long)now) + "_";
   color    dc  = (dir == 1) ? clrTeal : clrCrimson;
   DrawLine(id + "mss", mssT, mssLvl, now, mssLvl, dc, 1, STYLE_DASH);
   DrawBox(id + "fvg", fvgT, fTop, end, fBot, clrOrange, "FVG");
   DrawBox(id + "zone", zoneT, zTop, end, zBot, dc, zTxt);
   DrawLine(id + "entry", now, e, end, e, clrSilver, 2, STYLE_SOLID);
   DrawLine(id + "sl", now, sl, end, sl, clrRed, 1, STYLE_SOLID);
   DrawLine(id + "tp", now, tp, end, tp, clrLime, 1, STYLE_SOLID);
  }

//============================================================== bar engine
// Processes bar R[g_b] exactly like one Pine bar. live=false during warm-up (no trading).
void ProcessBar(const bool live)
  {
   const int b       = g_b;
   const datetime bt = R[b].time;
   const double ps   = InpPointSize;

   if(live) ManagePendingBar();

   //--- session start (breakers are picked only from candles after it)
   int cs = SessionOf(bt), csPrev = (b + 1 < g_rates) ? SessionOf(R[b + 1].time) : 0;
   if(cs != 0 && cs != csPrev) { g_sessStartT = bt; g_sessHi = R[b].high; g_sessLo = R[b].low; }
   else if(cs != 0)            { g_sessHi = MathMax(g_sessHi, R[b].high); g_sessLo = MathMin(g_sessLo, R[b].low); }

   //--- liquidity pools: swing points
   int p = b + InpLiqLen;
   if(IsPivotHigh(p, InpLiqLen)) AddLevel(g_bsl, R[p].high, bt, false);
   if(IsPivotLow(p, InpLiqLen))  AddLevel(g_ssl, R[p].low,  bt, false);

   //--- Asia range high / low (added when Asia ends)
   bool inA     = InAsia(bt);
   bool inAprev = (b + 1 < g_rates) && InAsia(R[b + 1].time);
   if(inA && !inAprev)      { g_asiaHi = R[b].high; g_asiaLo = R[b].low; g_asiaHas = true; }
   else if(inA && g_asiaHas){ g_asiaHi = MathMax(g_asiaHi, R[b].high); g_asiaLo = MathMin(g_asiaLo, R[b].low); }
   if((InpUseHTFLiq || InpAPlus) && !inA && inAprev && g_asiaHas)
     {
      AddLevel(g_bsl, g_asiaHi, bt, true);
      AddLevel(g_ssl, g_asiaLo, bt, true);
     }

   //--- London range high / low (added when London ends)
   bool inL     = InLondon(bt);
   bool inLprev = (b + 1 < g_rates) && InLondon(R[b + 1].time);
   if(inL && !inLprev)      { g_lonHi = R[b].high; g_lonLo = R[b].low; g_lonHas = true; }
   else if(inL && g_lonHas) { g_lonHi = MathMax(g_lonHi, R[b].high); g_lonLo = MathMin(g_lonLo, R[b].low); }
   if((InpUseHTFLiq || InpAPlus) && !inL && inLprev && g_lonHas)
     {
      AddLevel(g_bsl, g_lonHi, bt, true);
      AddLevel(g_ssl, g_lonLo, bt, true);
     }

   //--- New York range high / low (added when New York ends: liquidity for Asia)
   bool inN     = InNY(bt);
   bool inNprev = (b + 1 < g_rates) && InNY(R[b + 1].time);
   if(inN && !inNprev)      { g_nyHi = R[b].high; g_nyLo = R[b].low; g_nyHas = true; }
   else if(inN && g_nyHas)  { g_nyHi = MathMax(g_nyHi, R[b].high); g_nyLo = MathMin(g_nyLo, R[b].low); }
   if((InpUseHTFLiq || InpAPlus) && !inN && inNprev && g_nyHas)
     {
      AddLevel(g_bsl, g_nyHi, bt, true);
      AddLevel(g_ssl, g_nyLo, bt, true);
     }

   //--- previous trading-day high / low (added at the day roll)
   long dk  = DayKey(bt);
   long dkp = (b + 1 < g_rates) ? DayKey(R[b + 1].time) : dk;
   if(dk != dkp)
     {
      if((InpUseHTFLiq || InpAPlus) && g_dayHas) { AddLevel(g_bsl, g_dayHi, bt, true); AddLevel(g_ssl, g_dayLo, bt, true); }
      g_dayHi = R[b].high; g_dayLo = R[b].low; g_dayHas = true;
     }
   else if(!g_dayHas) { g_dayHi = R[b].high; g_dayLo = R[b].low; g_dayHas = true; }
   else               { g_dayHi = MathMax(g_dayHi, R[b].high); g_dayLo = MathMin(g_dayLo, R[b].low); }

   //--- drop stale levels
   while(ArraySize(g_bsl) > 0 && Off(g_bsl[0].t) > InpLiqAge) RemoveAt(g_bsl, 0);
   while(ArraySize(g_ssl) > 0 && Off(g_ssl[0].t) > InpLiqAge) RemoveAt(g_ssl, 0);

   //--- sweeps
   bool bslSwept = false, sslSwept = false, bslMaj = false, sslMaj = false;
   for(int i = ArraySize(g_bsl) - 1; i >= 0; i--)
      if(R[b].high > g_bsl[i].price) { bslSwept = true; if(g_bsl[i].major) bslMaj = true; RemoveAt(g_bsl, i); }
   for(int j = ArraySize(g_ssl) - 1; j >= 0; j--)
      if(R[b].low < g_ssl[j].price)  { sslSwept = true; if(g_ssl[j].major) sslMaj = true; RemoveAt(g_ssl, j); }
   bool bearTrig = (InpAPlus && InpAPMajorLiq) ? bslMaj : bslSwept;
   bool bullTrig = (InpAPlus && InpAPMajorLiq) ? sslMaj : sslSwept;
   if(live && bslSwept) DrawSweep(true,  bt, R[b].high);
   if(live && sslSwept) DrawSweep(false, bt, R[b].low);

   //--- internal structure
   int q = b + InpMsLen;
   if(IsPivotHigh(q, InpMsLen)) { g_lastSH = R[q].high; g_lastSHT = R[q].time; }
   if(IsPivotLow(q, InpMsLen))  { g_lastSL = R[q].low;  g_lastSLT = R[q].time; }

   //--- sweep -> MSS state machines
   if(bearTrig && !g_bearArmed && g_lastSLT != 0)
     { g_bearArmed = true; g_bearExt = R[b].high; g_bearExtT = bt; g_bearMss = g_lastSL; g_bearMssT = g_lastSLT; g_bearLow = R[b].low; }
   else if(g_bearArmed && R[b].high > g_bearExt)
     { g_bearExt = R[b].high; g_bearExtT = bt; g_bearMss = g_lastSL; g_bearMssT = g_lastSLT; g_bearLow = R[b].low; }
   else if(g_bearArmed)
      g_bearLow = MathMin(g_bearLow, R[b].low);

   if(bullTrig && !g_bullArmed && g_lastSHT != 0)
     { g_bullArmed = true; g_bullExt = R[b].low; g_bullExtT = bt; g_bullMss = g_lastSH; g_bullMssT = g_lastSHT; g_bullHigh = R[b].high; }
   else if(g_bullArmed && R[b].low < g_bullExt)
     { g_bullExt = R[b].low; g_bullExtT = bt; g_bullMss = g_lastSH; g_bullMssT = g_lastSHT; g_bullHigh = R[b].high; }
   else if(g_bullArmed)
      g_bullHigh = MathMax(g_bullHigh, R[b].high);

   if(g_bearArmed && Off(g_bearExtT) > MssWin()) g_bearArmed = false;
   if(g_bullArmed && Off(g_bullExtT) > MssWin()) g_bullArmed = false;

   bool bearMSS = g_bearArmed && Off(g_bearExtT) > 0 && R[b].close < g_bearMss;
   bool bullMSS = g_bullArmed && Off(g_bullExtT) > 0 && R[b].close > g_bullMss;

   bool setupOK = false;
   double minFvg = InpMinFvgPts * ps;

   //--- SELL setup
   if(bearMSS)
     {
      g_bearArmed = false;
      int d = Off(g_bearExtT);
      double fTop = 0, fBot = 0; int fK = -1;
      bool fvgOK  = FindFVG(false, FvgDepth(d), minFvg, g_sessHi, InpFvgNearPts * ps, fTop, fBot, fK);   // in session, near the session high
      int  obOff  = LastCandle(d, InpObDepth, true);                     // last up-close candle before the drop
      bool brkOK  = false; double brkTop = 0, brkBot = 0; int brkOld = -1;
      int  brkOff = PickBreaker(Off(g_bearMssT), d, SessOff(), false, brkTop, brkBot, brkOld);   // SELL: bearish candles after the session start
      if(brkOff >= 0)
         brkOK = brkBot > R[b].close && brkBot < g_bearExt;
      bool obOK = obOff >= 0;
      if(fvgOK && (obOK || brkOK))
        {
         double e    = (brkOK && InpBreakerEntry) ? brkBot : (fTop + fBot) / 2.0;   // entry: FVG midpoint
         double raw  = g_bearExt + InpSLBufPts * ps - e;
         double dist = MathMin(raw, MaxSLPts() * ps);
         double risk = 0;
         string apWhy = "";
         bool   apOK  = APlusOK(-1, b, e, raw, apWhy);
         if(!apOK && live) Print("Sell setup skipped (A+): ", apWhy);
         if(apOK && e > R[b].close && dist > 0)
           {
            double sl = e + dist, tp = e - InpTPPts * ps;
            if(RiskOK(-1, e, sl, risk))
              {
               setupOK = true;
               if(live)
                 {
                  string why = (brkOK && InpBreakerEntry) ? "Breaker body" : "FVG 50%";
                  if(PlaceEntry(-1, e, sl, tp, why))
                    {
                     int zi = b + (brkOK ? brkOld : obOff);
                     DrawSetup(-1, g_bearMssT, g_bearMss, R[b + fK + 2].time, fTop, fBot, R[zi].time,
                               brkOK ? brkTop : R[zi].high, brkOK ? brkBot : R[zi].low,
                               brkOK ? "Bear breaker" : "Bear OB", e, sl, tp);
                    }
                 }
              }
            else if(live) Print("Sell setup skipped: risk ", DoubleToString(risk, 2), " > max ", DoubleToString(InpMaxRisk, 2));
           }
        }
     }

   //--- BUY setup
   if(bullMSS && !setupOK)
     {
      g_bullArmed = false;
      int d = Off(g_bullExtT);
      double fTop = 0, fBot = 0; int fK = -1;
      bool fvgOK  = FindFVG(true, FvgDepth(d), minFvg, g_sessLo, InpFvgNearPts * ps, fTop, fBot, fK);    // in session, near the session low
      int  obOff  = LastCandle(d, InpObDepth, false);                    // last down-close candle before the rally
      bool brkOK  = false; double brkTop = 0, brkBot = 0; int brkOld = -1;
      int  brkOff = PickBreaker(Off(g_bullMssT), d, SessOff(), true, brkTop, brkBot, brkOld);    // BUY: bullish candles after the session start
      if(brkOff >= 0)
         brkOK = brkTop < R[b].close && brkTop > g_bullExt;
      bool obOK = obOff >= 0;
      if(fvgOK && (obOK || brkOK))
        {
         double e    = (brkOK && InpBreakerEntry) ? brkTop : (fTop + fBot) / 2.0;   // entry: FVG midpoint
         double raw  = e - (g_bullExt - InpSLBufPts * ps);
         double dist = MathMin(raw, MaxSLPts() * ps);
         double risk = 0;
         string apWhy = "";
         bool   apOK  = APlusOK(1, b, e, raw, apWhy);
         if(!apOK && live) Print("Buy setup skipped (A+): ", apWhy);
         if(apOK && e < R[b].close && dist > 0)
           {
            double sl = e - dist, tp = e + InpTPPts * ps;
            if(RiskOK(1, e, sl, risk))
              {
               setupOK = true;
               if(live)
                 {
                  string why = (brkOK && InpBreakerEntry) ? "Breaker body" : "FVG 50%";
                  if(PlaceEntry(1, e, sl, tp, why))
                    {
                     int zi = b + (brkOK ? brkOld : obOff);
                     DrawSetup(1, g_bullMssT, g_bullMss, R[b + fK + 2].time, fTop, fBot, R[zi].time,
                               brkOK ? brkTop : R[zi].high, brkOK ? brkBot : R[zi].low,
                               brkOK ? "Bull breaker" : "Bull OB", e, sl, tp);
                    }
                 }
              }
            else if(live) Print("Buy setup skipped: risk ", DoubleToString(risk, 2), " > max ", DoubleToString(InpMaxRisk, 2));
           }
        }
     }
  }

void UpdatePanel()
  {
   if(!InpShowPanel) return;
   datetime now = TimeCurrent();
   string sess = (InpUseAsia && InAsia(now)) ? "Asia" : (InpUseNY && InNY(now)) ? "New York" : "Closed";
   if(InpAPlus) sess += TradeWindow(now) ? "  (A+ window open)" : "  (A+ window closed)";
   string pend = "-";
   if(g_pendTicket != 0)
      pend = (g_pendDir == 1 ? "BUY " : "SELL ") + DoubleToString(g_pendEntry, _Digits) +
             "  SL " + DoubleToString(g_pendSL, _Digits) + "  TP " + DoubleToString(g_pendTP, _Digits);
   Comment("ICT Sweep/MSS EA  (", EnumToString(InpTF), ")\n",
           "New York time: ", TimeToString(ToNY(now), TIME_DATE | TIME_MINUTES), "\n",
           "Session: ", sess, "\n",
           "Trades today: ", TradesToday(), " / ", MaxPerDay(),
           "   (Asia ", TradesToday(1), " / ", InpMaxPerSession, ", New York ", TradesToday(2), " / ", InpMaxPerSession, ")\n",
           "Trades this week: ", TradesWeek(), InpAPlus ? " / " + IntegerToString(InpAPPerWeek) : "", "\n",
           "Pending: ", pend, "\n",
           "Liquidity levels: ", ArraySize(g_bsl), " highs, ", ArraySize(g_ssl), " lows");
  }

//================================================================ handlers
int OnInit()
  {
   if(InpPointSize <= 0 || InpLots <= 0 || InpMaxTrades < 1 || InpMaxPerSession < 1)
     { Print("Invalid inputs"); return INIT_PARAMETERS_INCORRECT; }

   g_emaH = iMA(_Symbol, InpBiasTF, InpBiasLen, 0, MODE_EMA, PRICE_CLOSE);
   if(InpAPlus && g_emaH == INVALID_HANDLE) Print("Warning: bias EMA not available, A+ setups will be skipped");
   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpDeviation);
   trade.SetTypeFillingBySymbol(_Symbol);

   if(_Period != InpTF)
      Print("Note: the chart is ", EnumToString(_Period), " but setups are read from ", EnumToString(InpTF), ".");

   // Warn if a full-size stop would exceed the risk limit
   double px = SymbolInfoDouble(_Symbol, SYMBOL_BID), risk = 0;
   if(px > 0 && !RiskOK(-1, px, px + MaxSLPts() * InpPointSize, risk))
      PrintFormat("Warning: a %.1f-point stop with %.2f lots risks %.2f, above the max %.2f. Setups with wider stops will be skipped.",
                  MaxSLPts(), NormVol(InpLots), risk, InpMaxRisk);

   Print("Max risk check: ", DoubleToString(InpMaxRisk, 2), UsePointsRisk() ? " points" : " account currency", " on ", _Symbol);
   RecoverPending();
   g_lastBar = 0;
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   ObjectsDeleteAll(0, PFX);
   Comment("");
   if(g_emaH != INVALID_HANDLE) IndicatorRelease(g_emaH);
  }

void OnTick()
  {
   ManagePendingTick();
   ManageBreakeven();
   if(InpFlatAtEnd && !InTradeSess(TimeCurrent()) && HasPosition())
      CloseOurPositions("session ended");

   datetime bt = iTime(_Symbol, InpTF, 0);
   if(bt == 0 || bt == g_lastBar) return;

   ArraySetAsSeries(R, true);
   int need = InpWarmupBars + InpLiqAge + 100;
   g_rates  = CopyRates(_Symbol, InpTF, 0, need, R);
   if(g_rates < 100) return;                         // history not ready yet, retry next tick

   bool first = (g_lastBar == 0);
   g_lastBar  = bt;

   if(first)
     {
      // replay history to build the liquidity map and structure (no trading)
      int start = MathMin(InpWarmupBars, g_rates - InpLiqLen - InpMsLen - 5);
      for(g_b = start; g_b >= 2; g_b--) ProcessBar(false);
     }
   g_b = 1;
   ProcessBar(true);
   UpdatePanel();
  }
//+------------------------------------------------------------------+
