//+------------------------------------------------------------------+
//|                                          XAUUSD_SessionProp.mq5  |
//|  XAUUSD ICT 2022 entry model for prop-firm accounts.             |
//|  Trades ONLY the Asia and New York killzones:                    |
//|   1. Liquidity sweep of a session high/low or PDH/PDL            |
//|   2. Market structure shift (MSS) closing beyond the M5 EMA 14   |
//|   3. Entry when price pulls back and touches the M5 EMA 14       |
//|      Sweep, MSS, EMA, FVG and OB all use M5 candles              |
//|      (optional: FVG or order-block limit entry instead)          |
//|      NY: if price keeps moving after the MSS -> FVG entry,       |
//|      stop at the first order block high (sell) / low (buy)       |
//|      Order block = first candle of the first FVG after the sweep |
//|   4. Partial at 1R, runner to the opposite liquidity             |
//|  Bias: last closed M15 close above EMA 14 = buys, below = sells. |
//|  Risk drops after a loss.                                        |
//|  Prop-firm guards: daily loss limit, max drawdown, profit target,|
//|  news filter, spread filter, trade caps, session flattening.     |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "3.40"
#property description "XAUUSD EA: liquidity sweep -> MSS -> EMA 14 pullback entry"
#property description "built for prop-firm rules. Trades ONLY Asia and NY killzones."

#include <Trade/Trade.mqh>

//--- enums
enum ENUM_TIME_MODE
  {
   TIME_NY_CLOSE_SERVER = 0, // Server is NY-close (GMT+2/+3), fixed offset to NY
   TIME_FIXED_GMT       = 1  // Server has fixed GMT offset (EA handles US DST)
  };

enum ENUM_TARGET_MODE
  {
   TARGET_LIQUIDITY = 0, // Opposite liquidity (fallback: fixed R:R)
   TARGET_FIXED_RR  = 1  // Fixed reward:risk
  };

enum ENUM_BIAS_MODE
  {
   BIAS_DAILY   = 0, // Daily bias (previous day's candle)
   BIAS_H1_EMA  = 1, // H1 EMA fast/slow
   BIAS_OFF     = 2, // Off
   BIAS_M15_EMA = 3  // M15 EMA: close above EMA = buys only, below = sells only
  };

enum ENUM_FVG_ENTRY
  {
   FVG_ENTRY_EDGE = 0, // Near edge of the zone (first touch)
   FVG_ENTRY_CE   = 1  // 50% of the zone (CE / mean threshold)
  };

enum ENUM_ENTRY_ZONE
  {
   ZONE_FVG = 0, // Fair value gap (FVG)
   ZONE_OB  = 1, // Order block (OB) - deeper entry, FVG still required as confirmation
   ZONE_EMA = 2  // EMA touch: after the MSS, limit order on the EMA (no FVG needed)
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
input double InpRiskAfterLossPct    = 0.25;  // Risk after a losing trade, until a win / new balance high (0 = off)
input double InpCommissionPerLot    = 7.0;   // Round-turn commission per lot (account ccy)
input double InpMaxLots             = 5.0;   // Hard cap on lot size
input double InpDailyLossPct        = 3.0;   // Daily loss limit % (set BELOW the firm's limit)
input double InpDailyProfitCapPct   = 0.0;   // Stop for the day at this profit % (0 = off)
input double InpInitialBalance      = 0.0;   // Account starting balance (0 = auto-detect)
input double InpMaxDrawdownPct      = 8.0;   // Max drawdown % (set BELOW the firm's limit)
input bool   InpTrailingDrawdown    = false; // Drawdown trails equity high-water mark
input double InpProfitTargetPct     = 0.0;   // Stop trading once reached (0 = off)
input int    InpMaxTradesPerSession = 1;     // Max filled entries per session
input int    InpMaxTradesPerDay     = 2;     // Max filled entries per day (all sessions)
input int    InpMaxLossesPerDay     = 2;     // Stop for the day after N losing trades (0 = off)

input group "=== News filter (live/demo only, not in tester) ==="
input bool InpUseNewsFilter   = true; // Block entries around high-impact USD news
input int  InpNewsMinsBefore  = 30;   // Minutes before news
input int  InpNewsMinsAfter   = 30;   // Minutes after news
input bool InpCloseBeforeNews = true; // Close open trades inside the news window

input group "=== ICT 2022 model ==="
input ENUM_TIMEFRAMES InpEntryTF        = PERIOD_M5;      // Entry timeframe: sweep, MSS, EMA touch, FVG, OB (bias stays M15)
input int             InpSwingStrength  = 2;              // Swing point strength (bars each side)
input int             InpMaxBarsToMSS   = 18;             // Max bars from sweep to MSS (18 x M5 = 1.5 h)
input double          InpDispBodyATR    = 0.8;            // Displacement candle body >= ATR x
input double          InpMinFVGATR      = 0.1;            // Min FVG size (ATR x)
input ENUM_ENTRY_ZONE InpEntryZone      = ZONE_EMA;       // Entry: EMA touch after MSS, FVG or order block
input ENUM_FVG_ENTRY  InpFVGEntry       = FVG_ENTRY_EDGE; // Limit-order price inside the zone
input double          InpLargeFVG       = 5.0;            // Zone (FVG/OB) larger than this ($ price) -> enter at its 50% (0 = off)
input double          InpSLBufferATR    = 0.1;            // SL buffer beyond the sweep extreme (ATR x)
input double          InpMinSLATR       = 0.3;            // Min SL distance (ATR x), widened if smaller
input double          InpMaxSLATR       = 4.0;            // Skip setup if SL distance > ATR x
input ENUM_TARGET_MODE InpTargetMode    = TARGET_LIQUIDITY; // Final target (runner)
input double          InpRR             = 2.0;            // Fixed reward:risk (also the fallback)
input double          InpMinTargetRR    = 1.5;            // Liquidity target: min reward:risk to use it
input double          InpMaxTargetRR    = 5.0;            // Liquidity target: cap at this reward:risk
input double          InpTargetBufATR   = 0.05;           // Liquidity target: exit just before the level (ATR x)
input int             InpFVGExpiryBars  = 24;             // Cancel unfilled limit after N bars (24 x M5 = 2 h)
input bool            InpTrendFVG       = true;           // NY: price moves continuously after the MSS -> FVG entry, stop at the first OB
input int             InpTrendBars      = 3;              // Continuous move = N closes in a row lower (sell) / higher (buy), beyond a falling / rising EMA
input double          InpTrendOBBufATR  = 0.0;            // Trend FVG entry: stop buffer beyond the first OB high / low (ATR x)
input bool            InpUsePDLevels    = true;           // Previous-day high/low as liquidity
input bool            InpPremiumDiscount = false;         // Sell only in premium / buy only in discount
input ENUM_BIAS_MODE  InpBiasMode       = BIAS_M15_EMA;   // Bias filter
input int             InpBiasEMA        = 14;             // EMA period: M15 bias (above = buy, below = sell) and EMA-touch entry
input bool            InpShowBiasEMA    = true;           // Show the M15 bias EMA on the chart
input bool            InpTradeNeutral   = false;          // Daily bias neutral: trade both directions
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

input group "=== Chart drawings ==="
input bool  InpDraw         = true;              // Draw killzones, liquidity, sweeps, MSS, FVG, trade levels
input bool  InpDrawExtended = false;             // Extended: levels, FVGs and trade lines continue to the right
input bool  InpDrawRanges   = true;              // Draw liquidity source ranges (Asia / London / NY session)
input int   InpDrawDays     = 5;                 // Days of drawings to keep (and redraw on start)
input color InpColAsia      = C'20,35,70';       // Asia killzone box
input color InpColNY        = C'70,45,10';       // NY killzone box
input color InpColRange     = clrSlateGray;      // Liquidity source range
input color InpColBSL       = clrTomato;         // Buy-side liquidity (highs)
input color InpColSSL       = clrMediumSeaGreen; // Sell-side liquidity (lows)
input color InpColMSS       = clrGold;           // Market structure shift
input color InpColFVGBear   = C'110,30,30';      // Bearish FVG
input color InpColFVGBull   = C'20,90,45';       // Bullish FVG
input bool  InpDrawOB       = true;              // Mark the order block (OB) of each setup
input color InpColOBBear    = C'85,35,95';       // Bearish OB (first candle of the bearish FVG)
input color InpColOBBull    = C'30,70,110';      // Bullish OB (first candle of the bullish FVG)
input color InpColEntry     = clrOrange;         // Entry line
input color InpColSL        = clrRed;            // Stop-loss line
input color InpColTP        = clrLime;           // Take-profit line

input group "=== Trade management ==="
input double InpPartialR       = 1.0;  // Take partial profit at +R (0 = off); SL then moves to break-even
input double InpPartialPct     = 50.0; // Partial close size (% of position)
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
int      hATR = INVALID_HANDLE, hFastEMA = INVALID_HANDLE, hSlowEMA = INVALID_HANDLE, hBiasEMA = INVALID_HANDLE;
int      hEntryEMA = INVALID_HANDLE;
string   g_emaName = "";
datetime g_lastBar[2] = {0, 0};
string   g_gv     = "";   // global-variable prefix (state survives restarts)
string   g_status = "";   // last status message for the panel
string   g_obj    = "";   // chart-object name prefix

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
color  ModColor(const int mod)   { return mod == MOD_ASIA ? InpColAsia : InpColNY; }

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

// Length in seconds of the NY-time window [start, end) (handles midnight)
long WinSeconds(const int startHHMM, const int endHHMM)
  {
   return (long)((HHMMToMin(endHHMM) - HHMMToMin(startHHMM) + 1440) % 1440) * 60;
  }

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

// Net result of the most recent closed position of this EA (all its deals)
bool LastTradeWasLoss()
  {
   static datetime lastCalc = 0;
   static bool     lastRes  = false;
   if(TimeCurrent() - lastCalc < 10 && lastCalc > 0)
      return lastRes;
   lastCalc = TimeCurrent();
   lastRes  = false;
   if(!HistorySelect(TimeCurrent() - 90 * 86400, TimeCurrent() + 60))
      return false;
   int  n     = HistoryDealsTotal();
   long posId = -1;
   for(int i = n - 1; i >= 0 && posId < 0; i--)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0 || HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol)
         continue;
      if(!IsOurMagic((ulong)HistoryDealGetInteger(d, DEAL_MAGIC)))
         continue;
      long entry = HistoryDealGetInteger(d, DEAL_ENTRY);
      if(entry == DEAL_ENTRY_OUT || entry == DEAL_ENTRY_OUT_BY)
         posId = HistoryDealGetInteger(d, DEAL_POSITION_ID);
     }
   if(posId < 0)
      return false;
   double net = 0;
   for(int i = 0; i < n; i++)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0 || HistoryDealGetInteger(d, DEAL_POSITION_ID) != posId)
         continue;
      net += HistoryDealGetDouble(d, DEAL_PROFIT) + HistoryDealGetDouble(d, DEAL_SWAP) +
             HistoryDealGetDouble(d, DEAL_COMMISSION);
     }
   lastRes = (net < 0);
   return lastRes;
  }

// Risk % for the next trade: reduced after a loss until a win or a new balance high
double CurrentRiskPct()
  {
   if(InpRiskAfterLossPct <= 0 || !LastTradeWasLoss())
      return InpRiskPct;
   double bal = AccountInfoDouble(ACCOUNT_BALANCE);
   if(bal >= GVGet("bhwm", bal))
      return InpRiskPct;
   return MathMin(InpRiskPct, InpRiskAfterLossPct);
  }

// Lot size so that a stop-out costs the current risk % of balance (incl. commission).
// Rounds DOWN and returns 0 if even the minimum lot would exceed the risk.
double LotsForRisk(const ENUM_ORDER_TYPE type, const double entry, const double sl)
  {
   double riskMoney  = AccountInfoDouble(ACCOUNT_BALANCE) * CurrentRiskPct() / 100.0;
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

// Daily bias from the previous day's candle: +1 bullish, -1 bearish, 0 neutral
//  bullish: close above the day-before's high, or a bullish candle closing in its upper half
int DailyBias(const datetime kzStart)
  {
   int sh = iBarShift(_Symbol, PERIOD_D1, kzStart, false);
   if(sh < 0)
      return 0;
   double o  = iOpen(_Symbol, PERIOD_D1, sh + 1);
   double h  = iHigh(_Symbol, PERIOD_D1, sh + 1);
   double l  = iLow(_Symbol, PERIOD_D1, sh + 1);
   double c  = iClose(_Symbol, PERIOD_D1, sh + 1);
   double h2 = iHigh(_Symbol, PERIOD_D1, sh + 2);
   double l2 = iLow(_Symbol, PERIOD_D1, sh + 2);
   if(o <= 0 || h2 <= 0 || l2 <= 0)
      return 0;
   double mid = (h + l) / 2.0;
   if(c > h2 || (c > o && c > mid))
      return 1;
   if(c < l2 || (c < o && c < mid))
      return -1;
   return 0;
  }

// M15 EMA bias of the closed M15 bar that opens at t: +1 close above EMA, -1 below, 0 equal / no data
int EmaBiasAt(const datetime t)
  {
   int sh = iBarShift(_Symbol, PERIOD_M15, t, false);
   if(sh < 0)
      return 0;
   double c = iClose(_Symbol, PERIOD_M15, sh);
   double e = Buf(hBiasEMA, 0, sh);
   if(c == 0 || e == EMPTY_VALUE)
      return 0;
   return c > e ? 1 : (c < e ? -1 : 0);
  }

// M15 EMA bias for an entry-timeframe bar that opens at t: the last M15 candle that was CLOSED
// when that bar opened (the M15 bar before the one containing t). On an M15 entry TF: the bar itself.
int EmaBiasForEntryBar(const datetime t)
  {
   if(InpEntryTF == PERIOD_M15)
      return EmaBiasAt(t);
   int sh = iBarShift(_Symbol, PERIOD_M15, t, false);
   if(sh < 0)
      return 0;
   return EmaBiasAt(iTime(_Symbol, PERIOD_M15, sh + 1));
  }

// EMA (InpBiasEMA) on the entry timeframe, at the closed bar that opens at t
double EmaOn(const datetime t)
  {
   int sh = iBarShift(_Symbol, InpEntryTF, t, false);
   return sh < 0 ? EMPTY_VALUE : Buf(hEntryEMA, 0, sh);
  }

int CurrentBias(const datetime kzStart)
  {
   if(InpBiasMode == BIAS_M15_EMA)
      return EmaBiasAt(iTime(_Symbol, PERIOD_M15, 1)); // last closed M15 bar

   if(InpBiasMode == BIAS_DAILY)
      return DailyBias(kzStart);
   if(InpBiasMode == BIAS_H1_EMA)
     {
      int    sh = iBarShift(_Symbol, PERIOD_H1, kzStart, false) + 1;
      double f  = Buf(hFastEMA, 0, sh);
      double s  = Buf(hSlowEMA, 0, sh);
      if(f == EMPTY_VALUE || s == EMPTY_VALUE)
         return 0;
      return f > s ? 1 : (f < s ? -1 : 0);
     }
   return 0;
  }

string BiasText(const datetime kzStart)
  {
   if(InpBiasMode == BIAS_OFF)
      return "bias off";
   if(InpBiasMode == BIAS_M15_EMA)
      return StringFormat("bias M15 EMA%d", InpBiasEMA);
   int b = CurrentBias(kzStart);
   return b > 0 ? "bias BULLISH" : (b < 0 ? "bias BEARISH" : "bias NEUTRAL");
  }

// barTime = the setup's confirmation bar (later of MSS and FVG), used by the M15 EMA bias
bool BiasAllows(const int dir, const datetime kzStart, const datetime barTime)
  {
   if(InpBiasMode == BIAS_OFF)
      return true;
   if(InpBiasMode == BIAS_M15_EMA)
      return EmaBiasForEntryBar(barTime) == dir;   // above EMA -> buys only, below -> sells only
   int b = CurrentBias(kzStart);
   if(b == 0)
      return InpTradeNeutral;
   return b == dir;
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
      if(InpDraw)
         CleanupDrawings();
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
   if(bal > GVGet("bhwm", init))
      GVSet("bhwm", bal);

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
//| Chart drawing helpers                                            |
//+------------------------------------------------------------------+
bool DrawOn() { return InpDraw && (!MQLInfoInteger(MQL_TESTER) || MQLInfoInteger(MQL_VISUAL_MODE)); }

string ObjKey(const string kind, const datetime key, const string extra)
  {
   return g_obj + kind + "_" + IntegerToString((long)key) + "_" + extra;
  }

datetime FarRight(const datetime t) { return (datetime)((long)t + 86400L * 30); }

void ObjBase(const string name)
  {
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
   ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
  }

void DrawRect(const string name, const datetime t1, const double p1, const datetime t2, const double p2,
              const color clr, const bool fill)
  {
   if(ObjectFind(0, name) < 0)
     {
      if(!ObjectCreate(0, name, OBJ_RECTANGLE, 0, t1, p1, t2, p2))
         return;
      ObjBase(name);
      ObjectSetInteger(0, name, OBJPROP_BACK, true);
     }
   ObjectSetInteger(0, name, OBJPROP_TIME, 0, t1);
   ObjectSetDouble(0, name, OBJPROP_PRICE, 0, p1);
   ObjectSetInteger(0, name, OBJPROP_TIME, 1, t2);
   ObjectSetDouble(0, name, OBJPROP_PRICE, 1, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_FILL, fill);
  }

void DrawLine(const string name, const datetime t1, const datetime t2, const double price,
              const color clr, const ENUM_LINE_STYLE style, const int width, const bool ray)
  {
   if(ObjectFind(0, name) < 0)
     {
      if(!ObjectCreate(0, name, OBJ_TREND, 0, t1, price, t2, price))
         return;
      ObjBase(name);
     }
   ObjectSetInteger(0, name, OBJPROP_TIME, 0, t1);
   ObjectSetDouble(0, name, OBJPROP_PRICE, 0, price);
   ObjectSetInteger(0, name, OBJPROP_TIME, 1, t2);
   ObjectSetDouble(0, name, OBJPROP_PRICE, 1, price);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_STYLE, style);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, width);
   ObjectSetInteger(0, name, OBJPROP_RAY_RIGHT, ray);
   ObjectSetInteger(0, name, OBJPROP_RAY_LEFT, false);
  }

void DrawText(const string name, const datetime t, const double price, const string text,
              const color clr, const ENUM_ANCHOR_POINT anchor)
  {
   if(ObjectFind(0, name) < 0)
     {
      if(!ObjectCreate(0, name, OBJ_TEXT, 0, t, price))
         return;
      ObjBase(name);
      ObjectSetString(0, name, OBJPROP_FONT, "Arial");
      ObjectSetInteger(0, name, OBJPROP_FONTSIZE, 8);
     }
   ObjectSetInteger(0, name, OBJPROP_TIME, 0, t);
   ObjectSetDouble(0, name, OBJPROP_PRICE, 0, price);
   ObjectSetString(0, name, OBJPROP_TEXT, text);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_ANCHOR, anchor);
  }

void DrawArrow(const string name, const datetime t, const double price, const int code,
               const color clr, const bool above)
  {
   if(ObjectFind(0, name) < 0)
     {
      if(!ObjectCreate(0, name, OBJ_ARROW, 0, t, price))
         return;
      ObjBase(name);
     }
   ObjectSetInteger(0, name, OBJPROP_TIME, 0, t);
   ObjectSetDouble(0, name, OBJPROP_PRICE, 0, price);
   ObjectSetInteger(0, name, OBJPROP_ARROWCODE, code);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, 2);
   ObjectSetInteger(0, name, OBJPROP_ANCHOR, above ? ANCHOR_BOTTOM : ANCHOR_TOP);
  }

void CleanupDrawings()
  {
   datetime limit = (datetime)((long)TimeCurrent() - (long)(InpDrawDays + 1) * 86400);
   for(int i = ObjectsTotal(0, -1, -1) - 1; i >= 0; i--)
     {
      string n = ObjectName(0, i, -1, -1);
      if(StringFind(n, g_obj) != 0)
         continue;
      if((datetime)ObjectGetInteger(0, n, OBJPROP_TIME, 0) < limit)
         ObjectDelete(0, n);
     }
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
                    const string nameHi, const string nameLo, const string rangeName, const bool draw)
  {
   datetime f, t;
   double   hi, lo;
   if(RefWindowBefore(startHHMM, endHHMM, kzStart, f, t) && GetRange(InpEntryTF, f, t, hi, lo))
     {
      AddLevel(lv, hi, t, true, nameHi);
      AddLevel(lv, lo, t, false, nameLo);
      if(draw && InpDrawRanges)
        {
         string n = ObjKey("RG", f, rangeName);
         DrawRect(n, f, hi, t, lo, InpColRange, false);
         DrawText(n + "_t", f, hi, rangeName, InpColRange, ANCHOR_LEFT_LOWER);
        }
     }
  }

int BuildLevels(const int mod, const datetime kzStart, LiqLevel &lv[], const bool draw)
  {
   ArrayResize(lv, 0);
   if(mod == MOD_ASIA)
      AddRangeLevels(lv, InpAsiaRefStart, InpAsiaRefEnd, kzStart, "NY H", "NY L", "NY session", draw);
   else
     {
      AddRangeLevels(lv, InpNYRef1Start, InpNYRef1End, kzStart, "Asia H", "Asia L", "Asia range", draw);
      AddRangeLevels(lv, InpNYRef2Start, InpNYRef2End, kzStart, "London H", "London L", "London range", draw);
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

// Continuous move at closed bar i: InpTrendBars closes in a row lower (dir<0) / higher (dir>0),
// and the close is below a falling EMA (sell) / above a rising EMA (buy).
bool TrendAt(const MqlRates &r[], const int i, const int dir)
  {
   int nb = MathMax(1, InpTrendBars);
   if(i - nb < 0)
      return false;
   for(int b = 0; b < nb; b++)
      if(dir < 0 ? (r[i - b].close >= r[i - b - 1].close) : (r[i - b].close <= r[i - b - 1].close))
         return false;
   double e0 = EmaOn(r[i].time), e1 = EmaOn(r[i - 1].time);
   if(e0 == EMPTY_VALUE || e1 == EMPTY_VALUE)
      return false;
   return dir < 0 ? (r[i].close < e0 && e0 < e1) : (r[i].close > e0 && e0 > e1);
  }

// Final target: nearest untaken opposite liquidity giving at least InpMinTargetRR,
// capped at InpMaxTargetRR. Falls back to the fixed reward:risk.
double ChooseTarget(const int dir, const double entry, const double risk, const LiqLevel &lv[],
                    const int &sIdx[], const int nl, const double atr, string &tname)
  {
   double fixedTp = (dir < 0) ? entry - InpRR * risk : entry + InpRR * risk;
   tname = StringFormat("%.1fR", InpRR);
   if(InpTargetMode == TARGET_FIXED_RR)
      return fixedTp;

   double best  = 0;
   bool   found = false;
   for(int i = 0; i < nl; i++)
     {
      if(sIdx[i] >= 0)
         continue; // already taken: no liquidity left there
      if(dir < 0 && (lv[i].isHigh || lv[i].price >= entry))
         continue;
      if(dir > 0 && (!lv[i].isHigh || lv[i].price <= entry))
         continue;
      double tgt = (dir < 0) ? lv[i].price + InpTargetBufATR * atr : lv[i].price - InpTargetBufATR * atr;
      if(MathAbs(tgt - entry) / risk < InpMinTargetRR)
         continue;
      if(!found || (dir < 0 ? tgt > best : tgt < best))
        {
         best  = tgt;
         found = true;
         tname = lv[i].name;
        }
     }
   if(!found)
      return fixedTp;
   double capTp = (dir < 0) ? entry - InpMaxTargetRR * risk : entry + InpMaxTargetRR * risk;
   if(dir < 0 ? best < capTp : best > capTp)
     {
      best  = capTp;
      tname = tname + " capped";
     }
   tname = tname + StringFormat(" %.1fR", MathAbs(best - entry) / risk);
   return best;
  }

// Scans one killzone (closed bars only), draws every stage it finds, and returns the most
// recent valid, still-untouched setup.
bool FindSetup(const int mod, const datetime kzStart, IctSetup &best)
  {
   best.valid = false;
   bool     draw    = DrawOn();
   string   mn      = ModName(mod);
   datetime kzEnd   = (datetime)((long)kzStart + WinSeconds(ModStart(mod), ModEnd(mod)));
   datetime flatEnd = (datetime)((long)kzStart + WinSeconds(ModStart(mod), ModFlat(mod)));
   int      per     = PeriodSeconds(InpEntryTF);
   datetime t1      = iTime(_Symbol, InpEntryTF, 1);
   if((long)t1 > (long)kzEnd - per)
      t1 = (datetime)((long)kzEnd - per);
   if(t1 < kzStart)
      return false;

   LiqLevel lv[];
   int nl = BuildLevels(mod, kzStart, lv, draw);
   if(nl == 0)
      return false;

   int      k  = MathMax(1, InpSwingStrength);
   datetime t0 = (datetime)((long)kzStart - (long)(40 + 2 * k) * per);
   for(int i = 0; i < nl; i++)
      if(lv[i].from < t0)
         t0 = lv[i].from;

   MqlRates r[];
   int n = CopyRates(_Symbol, InpEntryTF, t0, t1, r);
   if(n < 2 * k + 5)
      return false;
   double atr = Buf(hATR, 0, iBarShift(_Symbol, InpEntryTF, t1, false));
   if(atr == EMPTY_VALUE || atr <= 0)
      return false;

   // killzone box
   if(draw)
     {
      double hi = -DBL_MAX, lo = DBL_MAX;
      for(int i = 0; i < n; i++)
         if(r[i].time >= kzStart)
           {
            hi = MathMax(hi, r[i].high);
            lo = MathMin(lo, r[i].low);
           }
      if(hi > lo)
        {
         string bn = ObjKey("KZ", kzStart, mn);
         DrawRect(bn, kzStart, hi, kzEnd, lo, ModColor(mod), true);
         DrawText(bn + "_t", kzStart, hi, mn + " KILLZONE  |  " + BiasText(kzStart), clrSilver, ANCHOR_LEFT_LOWER);
        }
     }

   // first trade through each level since it formed (-1 = still untaken)
   int sIdx[];
   ArrayResize(sIdx, nl);
   for(int L = 0; L < nl; L++)
     {
      sIdx[L] = -1;
      for(int i = 0; i < n; i++)
        {
         if(r[i].time < lv[L].from)
            continue;
         if(lv[L].isHigh ? (r[i].high > lv[L].price) : (r[i].low < lv[L].price))
           {
            sIdx[L] = i;
            break;
           }
        }
     }

   for(int L = 0; L < nl; L++)
     {
      int    dir = lv[L].isHigh ? -1 : +1; // buy-side sweep -> short, sell-side sweep -> long
      string tag = mn + "_" + lv[L].name;

      // 1) the sweep must be the level's first trade-through, inside the killzone
      int s = sIdx[L];
      bool spent = (s >= 0 && r[s].time < kzStart); // taken before the killzone
      bool swept = (s >= 0 && !spent);

      if(draw)
        {
         string          ln  = ObjKey("LV", kzStart, tag);
         color           c   = spent ? clrDimGray : (lv[L].isHigh ? InpColBSL : InpColSSL);
         datetime        a   = InpDrawExtended ? lv[L].from : kzStart;
         ENUM_LINE_STYLE sty = spent ? STYLE_DOT : (swept ? STYLE_DASH : STYLE_SOLID);
         DrawLine(ln, a, kzEnd, lv[L].price, c, sty, 1, InpDrawExtended);
         DrawText(ln + "_t", a, lv[L].price, lv[L].name + (spent ? " (taken)" : (swept ? " swept" : "")), c,
                  lv[L].isHigh ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
         if(swept)
            DrawArrow(ln + "_a", r[s].time, lv[L].isHigh ? r[s].high : r[s].low,
                      lv[L].isHigh ? 234 : 233, c, lv[L].isHigh);
        }
      if(!swept)
         continue;

      // 2) MSS reference: last swing point confirmed by the sweep bar
      double swing = 0.0;
      int    pIdx  = -1;
      for(int p = s - k; p >= k; p--)
        {
         if(dir < 0 ? IsPivotLow(r, p, k) : IsPivotHigh(r, p, k))
           {
            swing = (dir < 0) ? r[p].low : r[p].high;
            pIdx  = p;
            break;
           }
        }
      if(pIdx < 0)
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
      if(draw)
        {
         string mnm = ObjKey("MSS", kzStart, tag);
         DrawLine(mnm, r[pIdx].time, r[m].time, swing, InpColMSS, STYLE_SOLID, 2, false);
         DrawText(mnm + "_t", r[pIdx].time, swing, "MSS", InpColMSS, dir < 0 ? ANCHOR_LEFT_UPPER : ANCHOR_LEFT_LOWER);
        }

      // 3b) Order block (marker, the trend-entry stop, and the entry zone when InpEntryZone = ZONE_OB):
      //     the FIRST candle of the first displacement FVG after the sweep extreme
      //     (sell: first candle of the bearish FVG, buy: first candle of the bullish FVG).
      int xe = s;                                  // sweep extreme up to the MSS (a new extreme resets the OB)
      for(int i = s; i <= m; i++)
         if(dir < 0 ? (r[i].high > r[xe].high) : (r[i].low < r[xe].low))
            xe = i;
      int ob = -1;
      int obLast = MathMin(n - 1, m + InpFVGExpiryBars);
      for(int i = MathMax(s + 2, xe + 1); i <= obLast; i++)
        {
         double ot = 0, obt = 0;
         if(FVGAt(r, i, dir, atr, ot, obt))
           {
            ob = i - 2;                            // first candle of the FVG
            break;
           }
        }
      bool obEntry  = (InpEntryZone == ZONE_OB);
      bool emaEntry = (InpEntryZone == ZONE_EMA);
      if(obEntry && ob < 0)
         continue;
      if(draw && (InpDrawOB || obEntry))
        {
         if(ob >= 0)
           {
            string on = ObjKey("OB", kzStart, tag);
            color  oc = (dir < 0) ? InpColOBBear : InpColOBBull;
            DrawRect(on, r[ob].time, r[ob].high, InpDrawExtended ? FarRight(kzEnd) : kzEnd, r[ob].low, oc, true);
            DrawText(on + "_t", r[ob].time, dir < 0 ? r[ob].high : r[ob].low, dir < 0 ? "Bearish OB" : "Bullish OB", oc,
                     dir < 0 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
           }
        }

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
      if(j < 0 && !emaEntry)
         continue;               // FVG / OB entries need the displacement FVG
      if(draw && j >= 0)
        {
         string fn = ObjKey("FVG", kzStart, tag);
         DrawRect(fn, r[j - 2].time, top, InpDrawExtended ? FarRight(kzEnd) : kzEnd, bot,
                  dir < 0 ? InpColFVGBear : InpColFVGBull, true);
         DrawText(fn + "_t", r[j - 2].time, top, dir < 0 ? "Bearish FVG" : "Bullish FVG", clrSilver, ANCHOR_LEFT_LOWER);
        }

      // confirmation bar: the MSS candle (EMA entry) or the later of MSS and FVG
      int cb = emaEntry ? m : MathMax(m, j);
      if(obEntry && ob + 2 > cb)
         continue;               // OB entry: the OB's FVG must be complete by the confirmation bar

      // EMA entry: the MSS candle must close on the trade side of the EMA, then a limit
      // order sits on the EMA (re-priced every bar) until price pulls back and touches it.
      int    touch = -1;
      double emaPx = 0.0;
      if(emaEntry)
        {
         double em = EmaOn(r[m].time);
         if(em == EMPTY_VALUE || (dir > 0 ? r[m].close <= em : r[m].close >= em))
            continue;
         for(int i = m + 1; i < n; i++)
           {
            double e = EmaOn(r[i - 1].time);   // the limit price during bar i
            if(e != EMPTY_VALUE && (dir > 0 ? r[i].low <= e : r[i].high >= e))
              {
               touch = i;
               emaPx = e;
               break;
              }
           }
         if(touch < 0)
            emaPx = EmaOn(r[n - 1].time);      // live: limit for the bar now forming
         if(emaPx == EMPTY_VALUE)
            continue;
        }

      // 4b) NY trend mode: if price keeps moving after the MSS (no pullback to the EMA), the
      //     entry switches to the latest displacement FVG and the stop goes to the high (sell) /
      //     low (buy) of the FIRST order block: the first candle of the first FVG after the sweep.
      bool   trend = false;
      int    tj = -1;
      double tTop = 0, tBot = 0;
      if(emaEntry && InpTrendFVG && mod == MOD_NY)
        {
         int    lastQ = -1;
         double qt = 0, qb = 0;
         int    last = (touch >= 0) ? touch - 1 : n - 1;   // must switch before the EMA order fills
         for(int i = s + 2; i <= last; i++)
           {
            double ft = 0, fb = 0;
            if(FVGAt(r, i, dir, atr, ft, fb))
              {
               lastQ = i;
               qt    = ft;
               qb    = fb;
              }
            if(i >= m && i - m <= InpFVGExpiryBars && lastQ >= 0 && TrendAt(r, i, dir))
              {
               trend = true;
               cb    = i;              // switch bar
               tj    = lastQ;
               tTop  = qt;
               tBot  = qb;
               break;
              }
           }
         if(trend)
           {
            if(draw)
              {
               string tfn = ObjKey("TF", kzStart, tag);
               DrawRect(tfn, r[tj - 2].time, tTop, InpDrawExtended ? FarRight(kzEnd) : kzEnd, tBot,
                        dir < 0 ? InpColFVGBear : InpColFVGBull, true);
               DrawText(tfn + "_t", r[tj - 2].time, tTop, "FVG (trend entry)", clrSilver, ANCHOR_LEFT_LOWER);
               if(!InpDrawOB && ob >= 0)   // the first OB is already drawn when OB marking is on
                 {
                  string ton = ObjKey("TO", kzStart, tag);
                  color  oc  = (dir < 0) ? InpColOBBear : InpColOBBull;
                  DrawRect(ton, r[ob].time, r[ob].high, InpDrawExtended ? FarRight(kzEnd) : kzEnd, r[ob].low, oc, true);
                  DrawText(ton + "_t", r[ob].time, dir < 0 ? r[ob].high : r[ob].low, "OB (stop)", oc,
                           dir < 0 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
                 }
              }
           }
        }
      bool useEma = emaEntry && !trend;

      // sweep extreme and opposite end of the leg (sweep -> confirmation)
      double ext = (dir < 0) ? r[s].high : r[s].low;
      double opp = (dir < 0) ? r[s].low : r[s].high;
      for(int i = s; i <= cb; i++)
        {
         ext = (dir < 0) ? MathMax(ext, r[i].high) : MathMin(ext, r[i].low);
         opp = (dir < 0) ? MathMin(opp, r[i].low) : MathMax(opp, r[i].high);
        }

      // 5) orders
      // entry zone: the FVG, or the order block (deeper, better price, fewer fills)
      double zTop  = trend ? tTop : (obEntry ? r[ob].high : top);   // (unused with the EMA entry)
      double zBot  = trend ? tBot : (obEntry ? r[ob].low : bot);
      // large zone (> InpLargeFVG in price, e.g. $5) -> 50% (CE / mean threshold), else the chosen mode
      bool   useCE = !useEma && ((InpFVGEntry == FVG_ENTRY_CE) || (InpLargeFVG > 0 && zTop - zBot > InpLargeFVG));
      double entry = useEma ? emaPx : (useCE ? (zTop + zBot) / 2.0 : (dir < 0 ? zBot : zTop));
      double buf   = InpSLBufferATR * atr;
      double sl    = (dir < 0) ? ext + buf : ext - buf;
      if(trend && ob >= 0)                          // trend FVG entry: stop at the FIRST OB high / low
         sl = (dir < 0) ? r[ob].high + InpTrendOBBufATR * atr : r[ob].low - InpTrendOBBufATR * atr;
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
      string tname = "";
      double tp    = ChooseTarget(dir, entry, risk, lv, sIdx, nl, atr, tname);

      if(InpPremiumDiscount)
        {
         double eqm = (ext + opp) / 2.0;
         if(dir < 0 ? (entry < eqm) : (entry > eqm))
            continue;
        }
      if(!BiasAllows(dir, kzStart, r[cb].time))
         continue;

      if(draw)
        {
         datetime a  = r[cb].time;
         string   en = ObjKey("EN", kzStart, tag);
         string   sn = ObjKey("SL", kzStart, tag);
         string   tn = ObjKey("TP", kzStart, tag);
         DrawLine(en, a, flatEnd, entry, InpColEntry, STYLE_SOLID, 1, InpDrawExtended);
         DrawLine(sn, a, flatEnd, sl, InpColSL, STYLE_SOLID, 1, InpDrawExtended);
         DrawLine(tn, a, flatEnd, tp, InpColTP, STYLE_SOLID, 1, InpDrawExtended);
         DrawText(en + "_t", a, entry, (dir > 0 ? "BUY limit " : "SELL limit ") + (useEma ? StringFormat("EMA%d touch ", InpBiasEMA) : (trend ? "FVG trend " : (obEntry ? "OB " : "FVG ")) + (useCE ? "50% " : "edge ")) + DoubleToString(entry, _Digits),
                  InpColEntry, dir > 0 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
         DrawText(sn + "_t", a, sl, "SL " + (trend && ob >= 0 ? (dir < 0 ? "OB high " : "OB low ") : "") + DoubleToString(sl, _Digits), InpColSL,
                  dir > 0 ? ANCHOR_LEFT_UPPER : ANCHOR_LEFT_LOWER);
         DrawText(tn + "_t", a, tp, "TP " + tname + " " + DoubleToString(tp, _Digits), InpColTP,
                  dir > 0 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
         if(InpPartialR > 0)
           {
            double pp = (dir < 0) ? entry - InpPartialR * risk : entry + InpPartialR * risk;
            string pn = ObjKey("PT", kzStart, tag);
            DrawLine(pn, a, flatEnd, pp, InpColTP, STYLE_DOT, 1, InpDrawExtended);
            DrawText(pn + "_t", a, pp, StringFormat("Partial %.0f%% at %.1fR, SL to BE", InpPartialPct, InpPartialR),
                     InpColTP, dir > 0 ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER);
           }
        }

      // 6) still valid: not expired, entry not yet touched, target not already hit
      bool ok = (n - 1 - cb) <= InpFVGExpiryBars && (!useEma || touch < 0);
      for(int i = (trend ? tj : cb) + 1; i < n && ok; i++)
        {
         if(dir < 0 && ((!useEma && r[i].high >= entry) || r[i].low <= tp))
            ok = false;
         if(dir > 0 && ((!useEma && r[i].low <= entry) || r[i].high >= tp))
            ok = false;
        }
      if(!ok)
         continue;

      if(!best.valid || r[cb].time > best.fvgTime)
        {
         best.valid   = true;
         best.dir     = dir;
         best.entry   = entry;
         best.sl      = sl;
         best.tp      = tp;
         best.fvgTime = r[cb].time;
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
void RunModule(const int mod, const bool allowed)
  {
   if(!ModEnabled(mod))
      return;
   ulong  magic   = ModMagic(mod);
   ulong  pTicket = 0;
   double pPrice  = 0, pSL = 0;
   bool   hasPending = GetPending(magic, pTicket, pPrice, pSL);
   int    nowMin  = NYMinuteOfDay();
   bool   inKZ    = InWindow(nowMin, ModStart(mod), ModEnd(mod));
   bool   inHold  = InWindow(nowMin, ModStart(mod), ModFlat(mod));

   if(!inKZ && hasPending)
     {
      if(g_trade.OrderDelete(pTicket))
         Print(ModName(mod), ": pending deleted, killzone ended");
      hasPending = false;
     }
   if(!inHold)
      return;

   datetime lastBar = g_lastBar[mod];
   bool     newBar  = IsNewBar(InpEntryTF, lastBar);
   g_lastBar[mod]   = lastBar;
   if(!newBar)
      return;

   datetime kzStart = WindowStartServer(ModStart(mod));
   IctSetup st;
   bool found = FindSetup(mod, kzStart, st); // also updates the chart drawings
   if(DrawOn())
      ChartRedraw();
   if(!inKZ || !allowed)
      return;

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

// Draw the last InpDrawDays sessions when the EA starts (live charts only)
void DrawHistory()
  {
   if(!DrawOn() || MQLInfoInteger(MQL_TESTER))
      return;
   for(int mod = 0; mod < 2; mod++)
     {
      if(!ModEnabled(mod))
         continue;
      datetime cur = WindowStartServer(ModStart(mod));
      for(int d = 0; d <= InpDrawDays; d++)
        {
         IctSetup st;
         FindSetup(mod, (datetime)((long)cur - (long)d * 86400), st);
        }
     }
   ChartRedraw();
  }

//+------------------------------------------------------------------+
//| Partial take-profit (once per position, remembered across restarts)|
//+------------------------------------------------------------------+
void TakePartial(const ulong ticket)
  {
   string key = "pc_" + IntegerToString((long)ticket);
   if(GVGet(key, 0) > 0)
      return;
   GVSet(key, 1); // mark first: never partial twice, even if the stop move fails
   if(!PositionSelectByTicket(ticket))
      return;
   double vol  = PositionGetDouble(POSITION_VOLUME);
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double vmin = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   if(step <= 0)
      step = 0.01;
   double pv = MathFloor(vol * InpPartialPct / 100.0 / step + 1e-8) * step;
   if(pv < vmin || vol - pv < vmin - 1e-9)
     {
      PrintFormat("#%I64u: volume too small for a partial, stop moved to break-even only", ticket);
      return;
     }
   pv = NormalizeDouble(pv, VolumeDigits(step));
   if(g_trade.PositionClosePartial(ticket, pv))
      PrintFormat("#%I64u: partial %.2f lots closed at +%.1fR", ticket, pv, InpPartialR);
   else
      PrintFormat("#%I64u: partial close failed: %u", ticket, g_trade.ResultRetcode());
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
            double risk       = open - sl;
            bool   hitPartial = (InpPartialR > 0 && px - open >= InpPartialR * risk);
            bool   hitBE      = (InpBreakEvenR > 0 && px - open >= InpBreakEvenR * risk);
            if(hitPartial)
               TakePartial(ticket);
            if(hitPartial || hitBE)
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
            double risk       = sl - open;
            bool   hitPartial = (InpPartialR > 0 && open - px >= InpPartialR * risk);
            bool   hitBE      = (InpBreakEvenR > 0 && open - px >= InpBreakEvenR * risk);
            if(hitPartial)
               TakePartial(ticket);
            if(hitPartial || hitBE)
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
   string bt = BiasText(TimeCurrent());
   if(InpBiasMode == BIAS_M15_EMA)
     {
      int cb = CurrentBias(TimeCurrent());
      bt += cb > 0 ? ": price above -> BUY only" : (cb < 0 ? ": price below -> SELL only" : ": on the EMA -> no trade");
     }
   else
      bt += " (today)";
   s += StringFormat("Risk next trade %.2f%% | %s\n", CurrentRiskPct(), bt);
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

   if(InpRiskPct <= 0 || InpRiskPct > 5 || InpDailyLossPct <= 0 || InpMaxDrawdownPct <= 0 || InpRR <= 0 ||
      InpPartialPct <= 0 || InpPartialPct >= 100 || InpMinTargetRR <= 0 || InpMaxTargetRR < InpMinTargetRR)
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

   g_gv  = "XSP_" + (string)InpMagic + "_" + _Symbol + "_";
   g_obj = "XSPD_" + (string)InpMagic + "_";
   if(MQLInfoInteger(MQL_TESTER))
      GlobalVariablesDeleteAll(g_gv);

   g_trade.SetDeviationInPoints(InpSlippagePoints);
   g_trade.SetTypeFillingBySymbol(_Symbol);

   hATR     = iATR(_Symbol, InpEntryTF, 14);
   hFastEMA = iMA(_Symbol, PERIOD_H1, InpBiasFastEMA, 0, MODE_EMA, PRICE_CLOSE);
   hSlowEMA = iMA(_Symbol, PERIOD_H1, InpBiasSlowEMA, 0, MODE_EMA, PRICE_CLOSE);
   hBiasEMA = iMA(_Symbol, PERIOD_M15, InpBiasEMA, 0, MODE_EMA, PRICE_CLOSE);
   hEntryEMA = iMA(_Symbol, InpEntryTF, InpBiasEMA, 0, MODE_EMA, PRICE_CLOSE);
   if(hATR == INVALID_HANDLE || hFastEMA == INVALID_HANDLE || hSlowEMA == INVALID_HANDLE || hBiasEMA == INVALID_HANDLE ||
      hEntryEMA == INVALID_HANDLE)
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
   if(!GlobalVariableCheck(g_gv + "bhwm"))
      GVSet("bhwm", MathMax(GVGet("init", 0), AccountInfoDouble(ACCOUNT_BALANCE)));

   // show the bias EMA on the chart (live only; the tester shows the EA's indicators by itself)
   // (an M5 chart shows the M5 entry EMA; an M15 chart shows the M15 bias EMA)
   if((InpBiasMode == BIAS_M15_EMA || InpEntryZone == ZONE_EMA) && InpShowBiasEMA && !MQLInfoInteger(MQL_TESTER) &&
      (_Period == InpEntryTF || _Period == PERIOD_M15))
     {
      if(ChartIndicatorAdd(0, 0, _Period == InpEntryTF ? hEntryEMA : hBiasEMA))
         g_emaName = ChartIndicatorName(0, 0, ChartIndicatorsTotal(0, 0) - 1);
     }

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
   if(g_emaName != "")
      ChartIndicatorDelete(0, 0, g_emaName);
   g_emaName = "";
   IndicatorRelease(hBiasEMA);
   IndicatorRelease(hEntryEMA);
   if(!MQLInfoInteger(MQL_TESTER))
      ObjectsDeleteAll(0, g_obj);
   Comment("");
  }

void OnTick()
  {
   static bool historyDrawn = false;
   UpdateDay();
   if(!historyDrawn)
     {
      DrawHistory();
      historyDrawn = true;
     }
   bool allowed = RiskGuards();

   ManagePositions();
   if(NewsWindow())
     {
      DeletePendings("high-impact news");
      if(InpCloseBeforeNews && HasOpenPosition())
         CloseAll("high-impact news");
     }

   RunModule(MOD_ASIA, allowed);
   RunModule(MOD_NY, allowed);
   if(!allowed)
      DeletePendings("trading blocked");

   if(InpShowPanel)
      DrawPanel(allowed);
  }
//+------------------------------------------------------------------+
