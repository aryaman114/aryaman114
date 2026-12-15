//+------------------------------------------------------------------+
//|                                   ICT_Sweep_MSS_XAUUSD_MGC.mq5   |
//|  ICT Liquidity Sweep -> MSS -> FVG or Breaker  (5-minute)        |
//|                                                                  |
//|  BUY : sell-side liquidity (old low) swept -> bullish MSS (close |
//|        above the last swing high) -> a bullish FVG OR a bullish  |
//|        breaker block is present.                                 |
//|  SELL: buy-side liquidity (old high) swept -> bearish MSS (close |
//|        below the last swing low) -> a bearish FVG OR a bearish   |
//|        breaker block is present.                                 |
//|  ENTRY: limit at whichever is present: FVG midpoint, or breaker  |
//|         body if no FVG. Both: FVG (InpBreakerEntry = breaker).   |
//|  STOP : sweep swing low/high, max 15 points. TARGET: 15 points.  |
//|  1 lot, max 2 trades/day (1 order per session), max risk 150,    |
//|  Asia 20:00-24:00 + New York 07:00-11:00 (New York time) only.   |
//|  FILTERS: 1H EMA 50 bias, MSS body >= 1.0 x ATR(14), min RR 1.5, |
//|  premium/discount entry, cancel if the target is hit before fill.|
//+------------------------------------------------------------------+
#property copyright   "aryaman114"
#property version     "1.00"
#property description "ICT liquidity sweep + MSS + FVG or Breaker strategy for XAUUSD and MGC (5m)."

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
input int    InpAsiaEnd        = 2400;  // Asia end (HHMM, New York; 2400 = midnight)
input bool   InpUseNY          = true;  // Trade New York session
input int    InpNYStart        = 700;   // New York start (HHMM, New York)
input int    InpNYEnd          = 1100;  // New York end (HHMM, New York)
input bool   InpFlatAtEnd      = false; // Close an open trade when the session ends

input group "Risk & trade management"
input double InpPointSize      = 1.0;   // 1 point = price units (gold: 1.00 = $1 move)
input bool   InpBreakerEntry   = false; // When FVG AND breaker: enter at breaker body (false = FVG midpoint)
input double InpTPPts          = 15;    // Take profit (points)
input double InpMaxSLPts       = 15;    // Max stop loss (points)
input double InpSLBufPts       = 0.0;   // Stop buffer beyond the swing (points)
input double InpLots           = 1.0;   // Lots / contracts per trade
input ENUM_RISK_MODE InpRiskMode = RISK_AUTO; // Max risk measured in
input double InpMaxRisk        = 150;   // Max risk per trade
input int    InpMaxTrades      = 2;     // Max trades per day
input int    InpMaxPerSession  = 1;     // Max orders per session (Asia / New York)
input bool   InpSessCountOrders = true; // Session limit counts every order placed (also cancelled ones)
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
input double InpFvgNearPts     = 10;    // FVG max distance from session high (sells) / low (buys), points (0 = off)
input int    InpObDepth        = 10;    // Order block search depth (bars)
input int    InpBrkDepth       = 5;     // Breaker search depth (bars)
input int    InpBrkRun         = 5;     // Max candles in breaker (incl. continuation candles)
input int    InpExpiryBars     = 24;    // Cancel unfilled entry after (bars)
input int    InpWarmupBars     = 1000;  // History bars replayed at start (builds liquidity map)

input group "Filters"
input bool   InpUseBias        = true;  // Higher-timeframe bias: buy only above, sell only below the EMA
input ENUM_TIMEFRAMES InpBiasTF = PERIOD_H1; // Bias timeframe
input int    InpBiasLen        = 50;    // Bias EMA length
input bool   InpUseDisp        = true;  // Require displacement on the MSS candle
input double InpDispMult       = 1.0;   // MSS candle body at least ATR(14) x (New York)
input double InpAsiaDispMult   = 0.7;   // MSS candle body at least ATR(14) x (Asia)
input double InpMinRR          = 1.5;   // Min reward : risk (0 = off; 1.5 = stop max 10 pts with a 15-pt target)
input bool   InpUsePD          = true;  // Premium / discount: sell above, buy below the 50% of the sweep-to-MSS range
input bool   InpCancelAtTgt    = true;  // Cancel the entry if price reaches the target first

input group "Visuals"
input bool   InpDraw           = true;  // Draw sweeps, MSS, FVG, OB/breaker, levels
input bool   InpDrawSessFvg    = true;  // Draw every FVG found in the session (until filled / session end)
input bool   InpDrawSessBrk    = true;  // Draw every breaker found in the session (until broken / session end)
input bool   InpShowPanel      = true;  // Show info panel (chart comment)

#define DAY_RESET_HOUR 18   // trading day starts at 18:00 New York (CME gold day roll)

//-------------------------------------------------------------------- globals
struct LiqLevel
  {
   double   price;
   datetime t;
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
int       g_emaH     = INVALID_HANDLE;
bool      g_dayHas  = false; double g_dayHi  = 0, g_dayLo  = 0;

ulong     g_pendTicket = 0;
int       g_pendDir    = 0;
datetime  g_pendBarT   = 0;
datetime  g_sessStartT  = 0;     // first candle of the current session
double    g_sessHi = 0, g_sessLo = 0;   // running high / low of the current session
double    g_pendEntry  = 0, g_pendSL = 0, g_pendTP = 0;

struct SessZone                  // FVG / breaker box found inside the current session
  {
   string   name;
   int      kind;                // 0 = FVG, 1 = breaker
   int      dir;                 // 1 = bullish, -1 = bearish
   double   edge;                // FVG: far edge (filled); breaker: close beyond it (broken)
  };
SessZone  g_zs[];
datetime  g_lastBrkB = 0, g_lastBrkU = 0;   // avoid drawing the same breaker twice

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

long DayKey(const datetime srv)
  {
   long shifted = (long)ToNY(srv) + (long)(24 - DAY_RESET_HOUR) * 3600;
   return shifted / 86400;
  }

// Start of the trading week (Sunday 18:00 New York) in server time
datetime WeekStartServer(const datetime srv)
  {
   long shift   = (long)(24 - DAY_RESET_HOUR) * 3600;
   long shifted = (long)ToNY(srv) + shift;
   long dk      = shifted / 86400;
   long wk      = dk - ((dk + 3) % 7);            // back to Monday of the shifted calendar
   return (datetime)(wk * 86400 - shift + (long)InpServerMinusNY * 3600);
  }

datetime DayStartServer(const datetime srv)
  {
   long shift   = (long)(24 - DAY_RESET_HOUR) * 3600;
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

void AddLevel(LiqLevel &a[], const double p, const datetime t)
  {
   int n = ArraySize(a);
   ArrayResize(a, n + 1);
   a[n].price = p;
   a[n].t     = t;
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

// Filters for a setup (dir 1 = buy, -1 = sell); why = reason when it fails
// Lowest low (dir = -1) / highest high (dir = 1) from bar b back to the sweep bar (d bars ago)
double LegExtreme(const int dir, const int b, const int d)
  {
   double x = (dir == -1) ? R[b].low : R[b].high;
   for(int i = 1; i <= d && b + i < g_rates; i++)
      x = (dir == -1) ? MathMin(x, R[b + i].low) : MathMax(x, R[b + i].high);
   return x;
  }

// Min reward : risk, premium / discount entry, and "target already reached after the MSS"
bool EntryRulesOK(const int dir, const double e, const double dist, const double ext, const double legX, string &why)
  {
   double tpd = InpTPPts * InpPointSize;
   if(InpMinRR > 0 && (dist <= 0 || tpd / dist < InpMinRR))
     { why = "reward : risk " + DoubleToString(dist > 0 ? tpd / dist : 0, 2) + " below " + DoubleToString(InpMinRR, 2); return false; }
   double eq = (ext + legX) / 2.0;                         // 50% of the sweep-to-MSS range
   if(InpUsePD && (dir == -1 ? e < eq : e > eq))
     { why = (dir == -1) ? "entry not in premium" : "entry not in discount"; return false; }
   if(InpCancelAtTgt && (dir == -1 ? legX <= e - tpd : legX >= e + tpd))
     { why = "price already reached the target after the MSS"; return false; }
   return true;
  }

bool FiltersOK(const int dir, const int b, string &why)
  {
   if(InpUseBias && BiasDir(R[b].time) != dir) { why = "against the " + EnumToString(InpBiasTF) + " bias"; return false; }
   double dm = SessionOf(R[b].time) == 1 ? InpAsiaDispMult : InpDispMult;   // Asia candles are smaller
   if(InpUseDisp && !DispOK(b, dm))            { why = "MSS candle without displacement"; return false; }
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

// FVG search depth: the MSS leg, cut at the session start (all 3 candles after it)
int FvgDepth(const int d)
  {
   if(g_sessStartT <= 0 || SessionOf(R[g_b].time) == 0) return -1;
   return MathMin(d, Off(g_sessStartT));
  }

// Offset of the first candle of the current session (breaker search limit)
int SessOff()
  {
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

// Entry orders placed by this EA since `from`, filled or not (sess: 0 = all, 1 = Asia, 2 = New York)
int OrdersSince(const datetime from, const int sess)
  {
   int n = 0;
   if(HistorySelect(from, TimeCurrent() + 3600))
      for(int i = HistoryOrdersTotal() - 1; i >= 0; i--)
        {
         ulong tk = HistoryOrderGetTicket(i);
         if(tk == 0) continue;
         if(HistoryOrderGetString(tk, ORDER_SYMBOL) != _Symbol) continue;
         if((ulong)HistoryOrderGetInteger(tk, ORDER_MAGIC) != InpMagic) continue;
         ulong pos = (ulong)HistoryOrderGetInteger(tk, ORDER_POSITION_ID);
         if(pos != 0 && pos != tk) continue;                 // closing order (SL / TP / close), not an entry
         datetime t = (datetime)HistoryOrderGetInteger(tk, ORDER_TIME_SETUP);
         if(t < from) continue;
         if(sess != 0 && SessionOf(t) != sess) continue;
         n++;
        }
   for(int i = OrdersTotal() - 1; i >= 0; i--)              // entry orders still waiting
     {
      ulong tk = OrderGetTicket(i);
      if(tk == 0) continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol || (ulong)OrderGetInteger(ORDER_MAGIC) != InpMagic) continue;
      if(sess != 0 && SessionOf((datetime)OrderGetInteger(ORDER_TIME_SETUP)) != sess) continue;
      n++;
     }
   return n;
  }

// Orders (or trades) used in a session today, for the per-session limit
int SessUsed(const int sess)
  {
   return InpSessCountOrders ? OrdersSince(DayStartServer(TimeCurrent()), sess) : TradesSince(DayStartServer(TimeCurrent()), sess);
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
   if(!InTradeSess(TimeCurrent()))           { Print("Setup skipped: outside the sessions"); return false; }
   if(HasPosition())                         { Print("Setup skipped: a trade is already open"); return false; }
   if(TradesToday() >= InpMaxTrades)          { Print("Setup skipped: max trades for today reached"); return false; }
   int sess = SessionOf(TimeCurrent());
   if(SessUsed(sess) >= InpMaxPerSession)    { Print("Setup skipped: ", SessName(sess), InpSessCountOrders ? " session already had its order" : " session already has its trade"); return false; }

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
   bool offSess = !InTradeSess(TimeCurrent());
   bool maxed   = TradesToday() >= InpMaxTrades;
   if(expired || offSess || maxed)
     {
      Print("Pending entry cancelled: ", expired ? "expired" : offSess ? "session ended" : "trade limit");
      DeleteOurPendings();
     }
  }

// Cancel the unfilled order if price reaches the target first (checked every tick)
void ManagePendingTick()
  {
   if(g_pendTicket == 0 || !InpCancelAtTgt) return;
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

//--- session FVG / breaker boxes: found only after the session start, drawn only inside
//    the session; each box ends when the FVG is filled / the breaker is broken, or at the session end
void AddSessZone(datetime t1, double top, datetime t2, double bot, int kind, int dir, double edge, const string txt, color c)
  {
   if(!InpDraw) return;
   string name = PFX + "sz" + IntegerToString(kind) + (dir == 1 ? "u" : "d") + IntegerToString((long)t1);
   DrawBox(name, t1, top, t2, bot, c, txt);
   int n = ArraySize(g_zs);
   ArrayResize(g_zs, n + 1);
   g_zs[n].name = name; g_zs[n].kind = kind; g_zs[n].dir = dir; g_zs[n].edge = edge;
  }

void SessZonesBar(const int b, const int cs, const int csPrev)
  {
   if(!InpDraw) return;
   datetime bt = R[b].time;
   if(cs == 0 || cs != csPrev) { ArrayResize(g_zs, 0); }    // session ended: boxes stop at its last candle
   else
      for(int i = ArraySize(g_zs) - 1; i >= 0; i--)
        {
         ObjectSetInteger(0, g_zs[i].name, OBJPROP_TIME, 1, bt);
         bool done = (g_zs[i].kind == 0)
                     ? (g_zs[i].dir == 1 ? R[b].low <= g_zs[i].edge : R[b].high >= g_zs[i].edge)
                     : (g_zs[i].dir == 1 ? R[b].close < g_zs[i].edge : R[b].close > g_zs[i].edge);
         if(done)
           {
            int last = ArraySize(g_zs) - 1;
            for(int k = i; k < last; k++) g_zs[k] = g_zs[k + 1];
            ArrayResize(g_zs, last);
           }
        }
   //--- new FVG on this bar: all 3 candles after the session start
   if(!InpDrawSessFvg || cs == 0 || g_sessStartT <= 0 || b + 2 >= g_rates || R[b + 2].time < g_sessStartT) return;
   double minFvg = InpMinFvgPts * InpPointSize;
   if(R[b].low > R[b + 2].high && R[b].low - R[b + 2].high >= minFvg)
      AddSessZone(R[b + 2].time, R[b].low, bt, R[b + 2].high, 0, 1, R[b + 2].high, "Bull FVG", clrGreen);
   if(R[b].high < R[b + 2].low && R[b + 2].low - R[b].high >= minFvg)
      AddSessZone(R[b + 2].time, R[b + 2].low, bt, R[b].high, 0, -1, R[b + 2].low, "Bear FVG", clrOrange);
  }

void AddSessBreaker(const int dir, datetime t1, double top, double bot)
  {
   if(!InpDrawSessBrk) return;
   if(dir == -1) { if(t1 == g_lastBrkB) return; g_lastBrkB = t1; AddSessZone(t1, top, R[g_b].time, bot, 1, -1, top, "Bear breaker", clrRed); }
   else          { if(t1 == g_lastBrkU) return; g_lastBrkU = t1; AddSessZone(t1, top, R[g_b].time, bot, 1, 1, bot, "Bull breaker", clrTeal); }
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
   bool isBrk = StringFind(zTxt, "breaker") >= 0;
   if(fvgT != 0 && !InpDrawSessFvg)  DrawBox(id + "fvg", fvgT, fTop, end, fBot, clrOrange, "FVG");   // else drawn by the session boxes
   if(zoneT != 0 && !(isBrk && InpDrawSessBrk)) DrawBox(id + "zone", zoneT, zTop, end, zBot, dc, zTxt);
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
   SessZonesBar(b, cs, csPrev);

   //--- liquidity pools: swing points
   int p = b + InpLiqLen;
   if(IsPivotHigh(p, InpLiqLen)) AddLevel(g_bsl, R[p].high, bt);
   if(IsPivotLow(p, InpLiqLen))  AddLevel(g_ssl, R[p].low,  bt, false);

   //--- Asia range high / low (added when Asia ends)
   bool inA     = InAsia(bt);
   bool inAprev = (b + 1 < g_rates) && InAsia(R[b + 1].time);
   if(inA && !inAprev)      { g_asiaHi = R[b].high; g_asiaLo = R[b].low; g_asiaHas = true; }
   else if(inA && g_asiaHas){ g_asiaHi = MathMax(g_asiaHi, R[b].high); g_asiaLo = MathMin(g_asiaLo, R[b].low); }
   if(InpUseHTFLiq && !inA && inAprev && g_asiaHas)
     {
      AddLevel(g_bsl, g_asiaHi, bt);
      AddLevel(g_ssl, g_asiaLo, bt);
     }

   //--- previous trading-day high / low (added at the day roll)
   long dk  = DayKey(bt);
   long dkp = (b + 1 < g_rates) ? DayKey(R[b + 1].time) : dk;
   if(dk != dkp)
     {
      if(InpUseHTFLiq && g_dayHas) { AddLevel(g_bsl, g_dayHi, bt); AddLevel(g_ssl, g_dayLo, bt); }
      g_dayHi = R[b].high; g_dayLo = R[b].low; g_dayHas = true;
     }
   else if(!g_dayHas) { g_dayHi = R[b].high; g_dayLo = R[b].low; g_dayHas = true; }
   else               { g_dayHi = MathMax(g_dayHi, R[b].high); g_dayLo = MathMin(g_dayLo, R[b].low); }

   //--- drop stale levels
   while(ArraySize(g_bsl) > 0 && Off(g_bsl[0].t) > InpLiqAge) RemoveAt(g_bsl, 0);
   while(ArraySize(g_ssl) > 0 && Off(g_ssl[0].t) > InpLiqAge) RemoveAt(g_ssl, 0);

   //--- sweeps
   bool bslSwept = false, sslSwept = false;
   for(int i = ArraySize(g_bsl) - 1; i >= 0; i--)
      if(R[b].high > g_bsl[i].price) { bslSwept = true; RemoveAt(g_bsl, i); }
   for(int j = ArraySize(g_ssl) - 1; j >= 0; j--)
      if(R[b].low < g_ssl[j].price)  { sslSwept = true; RemoveAt(g_ssl, j); }
   bool bearTrig = bslSwept;
   bool bullTrig = sslSwept;
   if(live && bslSwept) DrawSweep(true,  bt, R[b].high);
   if(live && sslSwept) DrawSweep(false, bt, R[b].low);

   //--- internal structure
   int q = b + InpMsLen;
   if(IsPivotHigh(q, InpMsLen)) { g_lastSH = R[q].high; g_lastSHT = R[q].time; }
   if(IsPivotLow(q, InpMsLen))  { g_lastSL = R[q].low;  g_lastSLT = R[q].time; }

   //--- sweep -> MSS state machines
   if(bearTrig && !g_bearArmed && g_lastSLT != 0)
     { g_bearArmed = true; g_bearExt = R[b].high; g_bearExtT = bt; g_bearMss = g_lastSL; g_bearMssT = g_lastSLT; }
   else if(g_bearArmed && R[b].high > g_bearExt)
     { g_bearExt = R[b].high; g_bearExtT = bt; g_bearMss = g_lastSL; g_bearMssT = g_lastSLT; }

   if(bullTrig && !g_bullArmed && g_lastSHT != 0)
     { g_bullArmed = true; g_bullExt = R[b].low; g_bullExtT = bt; g_bullMss = g_lastSH; g_bullMssT = g_lastSHT; }
   else if(g_bullArmed && R[b].low < g_bullExt)
     { g_bullExt = R[b].low; g_bullExtT = bt; g_bullMss = g_lastSH; g_bullMssT = g_lastSHT; }

   if(g_bearArmed && Off(g_bearExtT) > InpMssWindow) g_bearArmed = false;
   if(g_bullArmed && Off(g_bullExtT) > InpMssWindow) g_bullArmed = false;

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
      if(brkOK && cs != 0) AddSessBreaker(-1, R[b + brkOld].time, brkTop, brkBot);
      bool obOK = obOff >= 0;
      if(fvgOK || brkOK)                                                 // FVG or breaker present
        {
         bool   useBrk = brkOK && (InpBreakerEntry || !fvgOK);          // breaker body if no FVG
         double e    = useBrk ? brkBot : (fTop + fBot) / 2.0;            // else FVG midpoint
         double raw  = g_bearExt + InpSLBufPts * ps - e;
         double dist = MathMin(raw, InpMaxSLPts * ps);
         double risk = 0;
         string fWhy = "";
         bool   fOK  = FiltersOK(-1, b, fWhy);
         if(!fOK && live) Print("Sell setup skipped: ", fWhy);
         string eWhy = "";
         bool   eOK  = EntryRulesOK(-1, e, dist, g_bearExt, LegExtreme(-1, b, d), eWhy);
         if(fOK && !eOK && live) Print("Sell setup skipped: ", eWhy);
         if(fOK && eOK && e > R[b].close && dist > 0)
           {
            double sl = e + dist, tp = e - InpTPPts * ps;
            if(RiskOK(-1, e, sl, risk))
              {
               setupOK = true;
               if(live)
                 {
                  string why = useBrk ? "Breaker body" : "FVG 50%";
                  if(PlaceEntry(-1, e, sl, tp, why))
                    {
                     int zi = brkOK ? b + brkOld : (obOK ? b + obOff : -1);
                     DrawSetup(-1, g_bearMssT, g_bearMss, fvgOK ? R[b + fK + 2].time : (datetime)0, fTop, fBot,
                               zi >= 0 ? R[zi].time : (datetime)0,
                               brkOK ? brkTop : (zi >= 0 ? R[zi].high : 0.0), brkOK ? brkBot : (zi >= 0 ? R[zi].low : 0.0),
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
      if(brkOK && cs != 0) AddSessBreaker(1, R[b + brkOld].time, brkTop, brkBot);
      bool obOK = obOff >= 0;
      if(fvgOK || brkOK)                                                 // FVG or breaker present
        {
         bool   useBrk = brkOK && (InpBreakerEntry || !fvgOK);          // breaker body if no FVG
         double e    = useBrk ? brkTop : (fTop + fBot) / 2.0;            // else FVG midpoint
         double raw  = e - (g_bullExt - InpSLBufPts * ps);
         double dist = MathMin(raw, InpMaxSLPts * ps);
         double risk = 0;
         string fWhy = "";
         bool   fOK  = FiltersOK(1, b, fWhy);
         if(!fOK && live) Print("Buy setup skipped: ", fWhy);
         string eWhy = "";
         bool   eOK  = EntryRulesOK(1, e, dist, g_bullExt, LegExtreme(1, b, d), eWhy);
         if(fOK && !eOK && live) Print("Buy setup skipped: ", eWhy);
         if(fOK && eOK && e < R[b].close && dist > 0)
           {
            double sl = e - dist, tp = e + InpTPPts * ps;
            if(RiskOK(1, e, sl, risk))
              {
               setupOK = true;
               if(live)
                 {
                  string why = useBrk ? "Breaker body" : "FVG 50%";
                  if(PlaceEntry(1, e, sl, tp, why))
                    {
                     int zi = brkOK ? b + brkOld : (obOK ? b + obOff : -1);
                     DrawSetup(1, g_bullMssT, g_bullMss, fvgOK ? R[b + fK + 2].time : (datetime)0, fTop, fBot,
                               zi >= 0 ? R[zi].time : (datetime)0,
                               brkOK ? brkTop : (zi >= 0 ? R[zi].high : 0.0), brkOK ? brkBot : (zi >= 0 ? R[zi].low : 0.0),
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
   string pend = "-";
   if(g_pendTicket != 0)
      pend = (g_pendDir == 1 ? "BUY " : "SELL ") + DoubleToString(g_pendEntry, _Digits) +
             "  SL " + DoubleToString(g_pendSL, _Digits) + "  TP " + DoubleToString(g_pendTP, _Digits);
   Comment("ICT Sweep/MSS EA  (", EnumToString(InpTF), ")\n",
           "New York time: ", TimeToString(ToNY(now), TIME_DATE | TIME_MINUTES), "\n",
           "Session: ", sess, "\n",
           "Trades today: ", TradesToday(), " / ", InpMaxTrades,
           "   (", InpSessCountOrders ? "orders: " : "", "Asia ", SessUsed(1), " / ", InpMaxPerSession, ", New York ", SessUsed(2), " / ", InpMaxPerSession, ")\n",
           "Trades this week: ", TradesWeek(), "\n",
           "Pending: ", pend, "\n",
           "Liquidity levels: ", ArraySize(g_bsl), " highs, ", ArraySize(g_ssl), " lows");
  }

//================================================================ handlers
int OnInit()
  {
   if(InpPointSize <= 0 || InpLots <= 0 || InpMaxTrades < 1 || InpMaxPerSession < 1)
     { Print("Invalid inputs"); return INIT_PARAMETERS_INCORRECT; }

   g_emaH = iMA(_Symbol, InpBiasTF, InpBiasLen, 0, MODE_EMA, PRICE_CLOSE);
   if(InpUseBias && g_emaH == INVALID_HANDLE) Print("Warning: bias EMA not available, setups will be skipped");
   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpDeviation);
   trade.SetTypeFillingBySymbol(_Symbol);

   if(_Period != InpTF)
      Print("Note: the chart is ", EnumToString(_Period), " but setups are read from ", EnumToString(InpTF), ".");

   // Warn if a full-size stop would exceed the risk limit
   double px = SymbolInfoDouble(_Symbol, SYMBOL_BID), risk = 0;
   if(px > 0 && !RiskOK(-1, px, px + InpMaxSLPts * InpPointSize, risk))
      PrintFormat("Warning: a %.1f-point stop with %.2f lots risks %.2f, above the max %.2f. Setups with wider stops will be skipped.",
                  InpMaxSLPts, NormVol(InpLots), risk, InpMaxRisk);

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
