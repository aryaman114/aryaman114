//+------------------------------------------------------------------+
//|                                        XAUUSD_EMA14_MSS_FVG.mq5  |
//|                                                                  |
//|  XAUUSD 5-minute strategy                                        |
//|   - Trend filter : EMA 14 on M5                                  |
//|   - Trigger      : Market Structure Shift (MSS) on M5            |
//|   - Entry        : limit order at the midpoint of the FVG that   |
//|                    formed inside the MSS leg                     |
//|   - Exit         : one M5 candle body crosses and closes through |
//|                    EMA14, then the next candle closes with its   |
//|                    whole body on the other side                  |
//|   - Stop loss    : beyond the order block (last opposite candle  |
//|                    before the displacement) plus a buffer        |
//|   - Sessions     : entries only in Asia and/or New York session  |
//|   - Buy and sell are exact mirror images of each other.          |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "1.70"
#property description "XAUUSD M5: EMA14 filter + MSS + FVG-midpoint limit entry, EMA14 body-cross exit. Asia + New York sessions."

#include <Trade/Trade.mqh>

//--- enums ----------------------------------------------------------
enum ENUM_FVG_PICK
  {
   FVG_LATEST  = 0,   // Most recent FVG in the MSS leg
   FVG_LARGEST = 1    // Largest FVG in the MSS leg
  };

enum ENUM_SL_MODE
  {
   SL_ORDER_BLOCK = 0, // Beyond the order block low / high
   SL_LEG_EXTREME = 1, // Beyond the MSS leg low / high
   SL_FVG_EDGE    = 2  // Beyond the far edge of the FVG
  };

enum ENUM_LOT_MODE
  {
   LOT_FIXED        = 0, // Fixed lots
   LOT_RISK_PERCENT = 1  // Risk % of balance
  };

//--- inputs ---------------------------------------------------------
input group "Indicator"
input int            InpEmaPeriod        = 14;      // EMA period (M5)

input group "Market structure (MSS)"
input int            InpSwingLen         = 3;       // Swing pivot strength (bars each side)
input bool           InpRequireShift     = true;    // Buy: broken high must be a lower high / Sell: broken low must be a higher low
input int            InpMaxLegBars       = 60;      // Max bars back to search the MSS leg

input group "FVG entry"
input ENUM_FVG_PICK  InpFvgPick          = FVG_LATEST;
input double         InpMinFvgPoints     = 0;       // Minimum FVG size (points, 0 = any)
input int            InpOrderExpiryBars  = 12;      // Cancel unfilled limit order after N M5 bars

input group "Risk"
input ENUM_LOT_MODE  InpLotMode          = LOT_RISK_PERCENT;
input double         InpFixedLots        = 0.01;    // Fixed lots (if Fixed lots mode)
input double         InpRiskPercent      = 1.0;     // Risk % of balance per trade
input ENUM_SL_MODE   InpSlMode           = SL_ORDER_BLOCK;
input int            InpObLookback       = 5;       // Order block: max bars to search past the leg low
input double         InpSlBufferPoints   = 50;      // Extra distance beyond SL level (points)
input int            InpMaxSpreadPoints  = 60;      // Skip new orders if spread is above this (points)

input group "Break even"
input bool           InpUseBreakEven     = true;    // Move SL to entry once in profit
input double         InpBreakEvenR       = 1.0;     // Profit needed, in R (1R = entry to original SL)
input double         InpBreakEvenOffset  = 0;       // Lock in this many points beyond entry (0 = exact entry)

input group "Trailing stop (after break even)"
input bool           InpUseTrailing      = true;    // Trail SL behind new M5 swing lows / highs
input double         InpTrailBufferPoints= 50;      // Distance beyond the swing low / high (points)

input group "Sessions (times are New York time)"
input int            InpServerToNYHours  = 7;       // Broker server time minus New York time (hours)
input bool           InpUseAsia          = true;    // Trade Asia session
input string         InpAsiaStart        = "19:00"; // Asia session start (NY time)
input string         InpAsiaEnd          = "04:00"; // Asia session end (NY time)
input bool           InpUseNewYork       = true;    // Trade New York session
input string         InpNYStart          = "08:00"; // New York session start (NY time)
input string         InpNYEnd            = "17:00"; // New York session end (NY time)
input bool           InpCloseOutsideSess = false;   // Close trades / cancel orders when outside all sessions

input group "General"
input bool           InpTradeBuys        = true;
input bool           InpTradeSells       = true;
input ulong          InpMagic            = 1405;    // Magic number

input group "Daily limit"
input int            InpMaxTradesPerDay  = 2;       // Max filled trades per trading day (0 = no limit)
input string         InpDayResetNY       = "17:00"; // Trading day starts at (NY time; 17:00 = Asia + NY in one day)
input double         InpMaxDailyLossPct  = 2.0;     // Max daily loss, % of balance at day start (0 = off)
input double         InpMaxDailyLossMoney= 0;       // Max daily loss in account currency (overrides % if > 0)

//--- constants / globals --------------------------------------------
#define TF   PERIOD_M5
#define BARS 400

struct Setup
  {
   bool              valid;
   double            entry;    // FVG midpoint
   double            sl;
   double            fvgLow;
   double            fvgHigh;
   double            obPrice;  // order block low (buy) / high (sell), 0 if none found
  };

CTrade   g_trade;
int      g_ema        = INVALID_HANDLE;
datetime g_lastBar    = 0;
int      g_asiaStart, g_asiaEnd, g_nyStart, g_nyEnd;   // minutes of NY day
int      g_dayReset;                                  // minutes of NY day
datetime g_lossLockDay = 0;                          // trading day locked by the daily loss limit

//+------------------------------------------------------------------+
int ParseHHMM(const string s)
  {
   string parts[];
   if(StringSplit(s, ':', parts) != 2)
      return -1;
   int h = (int)StringToInteger(parts[0]);
   int m = (int)StringToInteger(parts[1]);
   if(h < 0 || h > 23 || m < 0 || m > 59)
      return -1;
   return h * 60 + m;
  }

//+------------------------------------------------------------------+
int OnInit()
  {
   g_asiaStart = ParseHHMM(InpAsiaStart);
   g_asiaEnd   = ParseHHMM(InpAsiaEnd);
   g_nyStart   = ParseHHMM(InpNYStart);
   g_nyEnd     = ParseHHMM(InpNYEnd);
   g_dayReset  = ParseHHMM(InpDayResetNY);
   if(g_asiaStart < 0 || g_asiaEnd < 0 || g_nyStart < 0 || g_nyEnd < 0 || g_dayReset < 0)
     {
      Print("Session times must be HH:MM");
      return INIT_PARAMETERS_INCORRECT;
     }
   if(InpSwingLen < 1 || InpMaxLegBars < 3 || InpObLookback < 0 || InpMaxLegBars + 2 * InpSwingLen + 10 > BARS)
     {
      Print("Invalid swing / leg settings");
      return INIT_PARAMETERS_INCORRECT;
     }

   g_ema = iMA(_Symbol, TF, InpEmaPeriod, 0, MODE_EMA, PRICE_CLOSE);
   if(g_ema == INVALID_HANDLE)
     {
      Print("Failed to create EMA handle");
      return INIT_FAILED;
     }

   if(StringFind(_Symbol, "XAU") < 0 && StringFind(_Symbol, "GOLD") < 0)
      Print("Warning: this EA is designed for XAUUSD, attached to ", _Symbol);

   g_trade.SetExpertMagicNumber(InpMagic);
   g_trade.SetTypeFillingBySymbol(_Symbol);
   g_trade.SetDeviationInPoints(30);
   return INIT_SUCCEEDED;
  }

//+------------------------------------------------------------------+
void OnDeinit(const int reason)
  {
   if(g_ema != INVALID_HANDLE)
      IndicatorRelease(g_ema);
  }

//+------------------------------------------------------------------+
//| Session helpers                                                  |
//+------------------------------------------------------------------+
bool InWindow(const int mins, const int start, const int end)
  {
   if(start == end)
      return false;
   if(start < end)
      return (mins >= start && mins < end);
   return (mins >= start || mins < end);           // window crosses midnight
  }

bool InSession(const datetime serverTime)
  {
   datetime ny = serverTime - InpServerToNYHours * 3600;
   MqlDateTime dt;
   TimeToStruct(ny, dt);
   int mins = dt.hour * 60 + dt.min;
   if(InpUseAsia && InWindow(mins, g_asiaStart, g_asiaEnd))
      return true;
   if(InpUseNewYork && InWindow(mins, g_nyStart, g_nyEnd))
      return true;
   return false;
  }

//+------------------------------------------------------------------+
//| Daily trade limit                                                |
//| Start of the current trading day in server time (day begins at   |
//| InpDayResetNY New York time).                                    |
//+------------------------------------------------------------------+
datetime TradingDayStart(const datetime serverNow)
  {
   datetime ny = serverNow - InpServerToNYHours * 3600;
   MqlDateTime dt;
   TimeToStruct(ny, dt);
   int mins    = dt.hour * 60 + dt.min;
   int since   = (mins >= g_dayReset) ? mins - g_dayReset : mins + 1440 - g_dayReset;
   datetime nyStart = ny - since * 60 - dt.sec;
   return nyStart + InpServerToNYHours * 3600;
  }

// Number of trades (entry deals) this EA opened since the trading day started
int TradesToday()
  {
   datetime from = TradingDayStart(TimeCurrent());
   if(!HistorySelect(from, TimeCurrent() + 60))
      return 0;
   int n = 0;
   for(int i = HistoryDealsTotal() - 1; i >= 0; i--)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0) continue;
      if(HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol) continue;
      if((ulong)HistoryDealGetInteger(d, DEAL_MAGIC) != InpMagic) continue;
      if(HistoryDealGetInteger(d, DEAL_ENTRY) != DEAL_ENTRY_IN) continue;
      if((datetime)HistoryDealGetInteger(d, DEAL_TIME) < from) continue;
      n++;
     }
   return n;
  }

//+------------------------------------------------------------------+
//| Price helpers                                                    |
//+------------------------------------------------------------------+
double NormPrice(const double p)
  {
   double ts = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(ts <= 0)
      return NormalizeDouble(p, _Digits);
   return NormalizeDouble(MathRound(p / ts) * ts, _Digits);
  }

//+------------------------------------------------------------------+
//| Swing pivots (series arrays: index 1 = last closed bar)          |
//+------------------------------------------------------------------+
bool IsPivotHigh(const MqlRates &r[], const int p, const int L)
  {
   for(int j = 1; j <= L; j++)
     {
      if(r[p + j].high >= r[p].high) return false;   // older bars: strictly lower
      if(r[p - j].high >  r[p].high) return false;   // newer bars: not higher
     }
   return true;
  }

bool IsPivotLow(const MqlRates &r[], const int p, const int L)
  {
   for(int j = 1; j <= L; j++)
     {
      if(r[p + j].low <= r[p].low) return false;
      if(r[p - j].low <  r[p].low) return false;
     }
   return true;
  }

//+------------------------------------------------------------------+
//| Order block = last opposite-colour candle before the displacement|
//| candle that created the FVG.                                     |
//|  Buy : last bearish candle (close < open) at or before FVG c1    |
//|  Sell: last bullish candle (close > open) at or before FVG c1    |
//| Searches from shift 'from' (FVG candle 1) back to shift 'to'.    |
//| Returns the shift, or -1 if none found.                          |
//+------------------------------------------------------------------+
int FindOrderBlock(const MqlRates &r[], const int from, const int to, const bool bullish)
  {
   int last = MathMin(to, BARS - 1);
   for(int i = from; i <= last; i++)
     {
      if(bullish  && r[i].close < r[i].open) return i;
      if(!bullish && r[i].close > r[i].open) return i;
     }
   return -1;
  }

//+------------------------------------------------------------------+
//| Buy setup: FVG inside the bullish MSS leg                        |
//|  leg = lowest low between the broken swing high and the MSS bar  |
//|        up to the MSS bar (shift 1)                               |
//+------------------------------------------------------------------+
Setup BuildBuySetup(const MqlRates &r[], const int swingShift)
  {
   Setup st;
   ZeroMemory(st);
   int legEnd = MathMin(swingShift, InpMaxLegBars);

   int lowShift = 1;
   for(int i = 2; i <= legEnd; i++)
      if(r[i].low < r[lowShift].low)
         lowShift = i;

   double bestLo = 0, bestHi = 0;
   int    bestK  = 0;
   bool   found  = false;
   // bullish FVG: candle k (newest) low > candle k+2 (oldest) high, all 3 candles inside the leg
   for(int k = 1; k + 2 <= lowShift; k++)
     {
      if(r[k].low <= r[k + 2].high)
         continue;
      double gLo = r[k + 2].high, gHi = r[k].low;
      if(gHi - gLo < InpMinFvgPoints * _Point)
         continue;
      double mid = (gLo + gHi) / 2.0;
      bool untouched = true;                         // price must not have already traded to the midpoint
      for(int j = 1; j < k; j++)
         if(r[j].low <= mid) { untouched = false; break; }
      if(!untouched)
         continue;
      if(!found || (InpFvgPick == FVG_LARGEST && gHi - gLo > bestHi - bestLo))
        {
         found = true; bestLo = gLo; bestHi = gHi; bestK = k;
        }
      if(InpFvgPick == FVG_LATEST)
         break;
     }
   if(!found)
      return st;

   st.fvgLow  = bestLo;
   st.fvgHigh = bestHi;
   st.entry   = (bestLo + bestHi) / 2.0;
   int obShift = FindOrderBlock(r, bestK + 2, lowShift + InpObLookback, true);
   st.obPrice = (obShift > 0) ? r[obShift].low : 0;
   double base = r[lowShift].low;                     // leg low (also the fallback if no order block)
   if(InpSlMode == SL_ORDER_BLOCK && obShift > 0 && r[obShift].low < st.entry)
      base = r[obShift].low;
   else if(InpSlMode == SL_FVG_EDGE)
      base = bestLo;
   st.sl      = base - InpSlBufferPoints * _Point;
   st.valid   = (st.entry > st.sl);
   return st;
  }

//+------------------------------------------------------------------+
//| Sell setup: exact mirror of the buy setup                        |
//+------------------------------------------------------------------+
Setup BuildSellSetup(const MqlRates &r[], const int swingShift)
  {
   Setup st;
   ZeroMemory(st);
   int legEnd = MathMin(swingShift, InpMaxLegBars);

   int highShift = 1;
   for(int i = 2; i <= legEnd; i++)
      if(r[i].high > r[highShift].high)
         highShift = i;

   double bestLo = 0, bestHi = 0;
   int    bestK  = 0;
   bool   found  = false;
   // bearish FVG: candle k (newest) high < candle k+2 (oldest) low
   for(int k = 1; k + 2 <= highShift; k++)
     {
      if(r[k].high >= r[k + 2].low)
         continue;
      double gHi = r[k + 2].low, gLo = r[k].high;
      if(gHi - gLo < InpMinFvgPoints * _Point)
         continue;
      double mid = (gLo + gHi) / 2.0;
      bool untouched = true;
      for(int j = 1; j < k; j++)
         if(r[j].high >= mid) { untouched = false; break; }
      if(!untouched)
         continue;
      if(!found || (InpFvgPick == FVG_LARGEST && gHi - gLo > bestHi - bestLo))
        {
         found = true; bestLo = gLo; bestHi = gHi; bestK = k;
        }
      if(InpFvgPick == FVG_LATEST)
         break;
     }
   if(!found)
      return st;

   st.fvgLow  = bestLo;
   st.fvgHigh = bestHi;
   st.entry   = (bestLo + bestHi) / 2.0;
   int obShift = FindOrderBlock(r, bestK + 2, highShift + InpObLookback, false);
   st.obPrice = (obShift > 0) ? r[obShift].high : 0;
   double base = r[highShift].high;                   // leg high (also the fallback if no order block)
   if(InpSlMode == SL_ORDER_BLOCK && obShift > 0 && r[obShift].high > st.entry)
      base = r[obShift].high;
   else if(InpSlMode == SL_FVG_EDGE)
      base = bestHi;
   st.sl      = base + InpSlBufferPoints * _Point;
   st.valid   = (st.sl > st.entry);
   return st;
  }

//+------------------------------------------------------------------+
//| Replays swing structure over the loaded history and reports an  |
//| MSS (with its FVG setup) that confirmed on the last closed bar.  |
//+------------------------------------------------------------------+
void ScanStructure(const MqlRates &r[], Setup &buy, Setup &sell)
  {
   ZeroMemory(buy);
   ZeroMemory(sell);
   const int L = InpSwingLen;

   double swH = 0, prevSwH = 0, swL = 0, prevSwL = 0;
   int    swHShift = -1, swLShift = -1;
   bool   swHBroken = true, swLBroken = true;

   for(int s = BARS - 1 - 2 * L; s >= 1; s--)
     {
      int p = s + L;                                   // pivot candidate confirmed when bar s closes
      if(IsPivotHigh(r, p, L))
        {
         prevSwH = swH; swH = r[p].high; swHShift = p; swHBroken = false;
        }
      if(IsPivotLow(r, p, L))
        {
         prevSwL = swL; swL = r[p].low; swLShift = p; swLBroken = false;
        }

      // Bullish MSS: candle closes above the last swing high
      if(!swHBroken && swH > 0 && r[s].close > swH)
        {
         swHBroken = true;
         bool isShift = !InpRequireShift || (prevSwH > 0 && swH < prevSwH);
         if(s == 1 && isShift)
            buy = BuildBuySetup(r, swHShift);
        }
      // Bearish MSS: candle closes below the last swing low
      if(!swLBroken && swL > 0 && r[s].close < swL)
        {
         swLBroken = true;
         bool isShift = !InpRequireShift || (prevSwL > 0 && swL > prevSwL);
         if(s == 1 && isShift)
            sell = BuildSellSetup(r, swLShift);
        }
     }
  }

//+------------------------------------------------------------------+
//| Position / order helpers (this EA's magic + symbol only)         |
//+------------------------------------------------------------------+
int CountPositions(const int type = -1)
  {
   int n = 0;
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol) continue;
      if((ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;
      if(type >= 0 && PositionGetInteger(POSITION_TYPE) != type) continue;
      n++;
     }
   return n;
  }

void ClosePositions(const int type, const string why)
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol) continue;
      if((ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;
      if(type >= 0 && PositionGetInteger(POSITION_TYPE) != type) continue;
      if(g_trade.PositionClose(t))
         PrintFormat("Closed position #%I64u: %s", t, why);
      else
         PrintFormat("Close #%I64u failed: %d", t, g_trade.ResultRetcode());
     }
  }

// type: -1 = all, otherwise ORDER_TYPE_BUY_LIMIT / ORDER_TYPE_SELL_LIMIT
void DeleteOrders(const int type, const string why)
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong t = OrderGetTicket(i);
      if(t == 0) continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol) continue;
      if((ulong)OrderGetInteger(ORDER_MAGIC) != InpMagic) continue;
      if(type >= 0 && OrderGetInteger(ORDER_TYPE) != type) continue;
      if(g_trade.OrderDelete(t))
         PrintFormat("Deleted order #%I64u: %s", t, why);
     }
  }

//+------------------------------------------------------------------+
//| Break even: once price is InpBreakEvenR x initial risk in profit,|
//| move SL to entry (+ offset). Runs on every tick.                 |
//| Initial risk = open price to current SL while SL is still on the |
//| losing side of entry, so the check needs no stored state.        |
//+------------------------------------------------------------------+
void ManageBreakEven()
  {
   if(!InpUseBreakEven)
      return;
   double stops = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;
   double bid   = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double ask   = SymbolInfoDouble(_Symbol, SYMBOL_ASK);

   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol) continue;
      if((ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;

      double open = PositionGetDouble(POSITION_PRICE_OPEN);
      double sl   = PositionGetDouble(POSITION_SL);
      double tp   = PositionGetDouble(POSITION_TP);
      if(sl <= 0)
         continue;

      if(PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY)
        {
         if(sl >= open) continue;                       // already at break even
         double risk = open - sl;
         if(bid - open < InpBreakEvenR * risk) continue;
         double newSl = NormPrice(open + InpBreakEvenOffset * _Point);
         if(newSl <= sl || newSl > bid - stops) continue;
         if(g_trade.PositionModify(t, newSl, tp))
            PrintFormat("Buy #%I64u moved to break even: SL %s", t, DoubleToString(newSl, _Digits));
        }
      else
        {
         if(sl <= open) continue;
         double risk = sl - open;
         if(open - ask < InpBreakEvenR * risk) continue;
         double newSl = NormPrice(open - InpBreakEvenOffset * _Point);
         if(newSl >= sl || newSl < ask + stops) continue;
         if(g_trade.PositionModify(t, newSl, tp))
            PrintFormat("Sell #%I64u moved to break even: SL %s", t, DoubleToString(newSl, _Digits));
        }
     }
  }

//+------------------------------------------------------------------+
//| Swing-structure trailing stop. Active only once SL is at or      |
//| beyond entry (i.e. after break even). Buy: SL moves under the    |
//| most recent confirmed M5 swing low formed since entry. Sell:     |
//| mirror, above the most recent swing high. Never moves backwards. |
//| Runs once per new M5 bar.                                        |
//+------------------------------------------------------------------+
void ManageTrailing(const MqlRates &r[])
  {
   if(!InpUseTrailing)
      return;
   const int L      = InpSwingLen;
   double stops     = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;
   double bid       = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double ask       = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   double buffer    = InpTrailBufferPoints * _Point;
   int    barSec    = PeriodSeconds(TF);

   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol) continue;
      if((ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;

      double   open     = PositionGetDouble(POSITION_PRICE_OPEN);
      double   sl       = PositionGetDouble(POSITION_SL);
      double   tp       = PositionGetDouble(POSITION_TP);
      datetime openTime = (datetime)PositionGetInteger(POSITION_TIME);
      bool     isBuy    = (PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY);
      if(sl <= 0)
         continue;
      if(isBuy ? (sl < open) : (sl > open))
         continue;                                     // break even not reached yet

      // most recent confirmed swing formed on or after the entry candle
      double newSl = 0;
      for(int p = 1 + L; p + L < BARS; p++)
        {
         if(r[p].time + barSec <= openTime)
            break;                                     // candle closed before the trade opened
         if(isBuy && IsPivotLow(r, p, L))   { newSl = r[p].low  - buffer; break; }
         if(!isBuy && IsPivotHigh(r, p, L)) { newSl = r[p].high + buffer; break; }
        }
      if(newSl <= 0)
         continue;
      newSl = NormPrice(newSl);

      if(isBuy)
        {
         if(newSl <= sl || newSl > bid - stops) continue;
        }
      else
        {
         if(newSl >= sl || newSl < ask + stops) continue;
        }
      if(g_trade.PositionModify(t, newSl, tp))
         PrintFormat("%s #%I64u trailing SL -> %s (swing %s)", isBuy ? "Buy" : "Sell", t,
                     DoubleToString(newSl, _Digits), isBuy ? "low" : "high");
     }
  }

//+------------------------------------------------------------------+
void ExpireOrders()
  {
   int maxAge = InpOrderExpiryBars * PeriodSeconds(TF);
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong t = OrderGetTicket(i);
      if(t == 0) continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol) continue;
      if((ulong)OrderGetInteger(ORDER_MAGIC) != InpMagic) continue;
      datetime setup = (datetime)OrderGetInteger(ORDER_TIME_SETUP);
      if(TimeCurrent() - setup >= maxAge)
         if(g_trade.OrderDelete(t))
            PrintFormat("Deleted order #%I64u: expired", t);
     }
  }

//+------------------------------------------------------------------+
double CalcLots(const bool isBuy, const double entry, const double sl)
  {
   double vmin = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   double vmax = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double lots = InpFixedLots;

   if(InpLotMode == LOT_RISK_PERCENT)
     {
      double pnl = 0;
      if(!OrderCalcProfit(isBuy ? ORDER_TYPE_BUY : ORDER_TYPE_SELL, _Symbol, 1.0, entry, sl, pnl) || pnl >= 0)
         return 0;
      double riskMoney = AccountInfoDouble(ACCOUNT_BALANCE) * InpRiskPercent / 100.0;
      lots = riskMoney / (-pnl);
     }

   if(step > 0)
      lots = MathFloor(lots / step + 1e-9) * step;
   if(lots < vmin)
     {
      PrintFormat("Lot size %.4f below broker minimum %.2f - trade skipped", lots, vmin);
      return 0;
     }
   lots = MathMin(lots, vmax);
   int volDigits = (step > 0) ? (int)MathMax(0, MathCeil(-MathLog10(step) - 1e-9)) : 2;
   return NormalizeDouble(lots, volDigits);
  }

//+------------------------------------------------------------------+
bool PlaceLimit(const bool isBuy, const Setup &st)
  {
   double ask   = SymbolInfoDouble(_Symbol, SYMBOL_ASK);
   double bid   = SymbolInfoDouble(_Symbol, SYMBOL_BID);
   double stops = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;

   double entry = NormPrice(st.entry);
   double sl    = NormPrice(st.sl);

   if(isBuy)
     {
      if(entry >= ask - stops) { Print("Buy limit skipped: price already at/below FVG midpoint"); return false; }
      if(entry - sl <= stops)  { Print("Buy limit skipped: SL too close"); return false; }
     }
   else
     {
      if(entry <= bid + stops) { Print("Sell limit skipped: price already at/above FVG midpoint"); return false; }
      if(sl - entry <= stops)  { Print("Sell limit skipped: SL too close"); return false; }
     }

   double lots = CalcLots(isBuy, entry, sl);
   if(lots <= 0)
      return false;

   bool ok = isBuy
             ? g_trade.BuyLimit(lots, entry, _Symbol, sl, 0, ORDER_TIME_GTC, 0, "MSS-FVG buy")
             : g_trade.SellLimit(lots, entry, _Symbol, sl, 0, ORDER_TIME_GTC, 0, "MSS-FVG sell");
   if(ok)
      PrintFormat("%s limit %.2f lots @ %s  SL %s  target: EMA14 cross  (FVG %s - %s, OB %s)",
                  isBuy ? "Buy" : "Sell", lots,
                  DoubleToString(entry, _Digits), DoubleToString(sl, _Digits),
                  DoubleToString(st.fvgLow, _Digits), DoubleToString(st.fvgHigh, _Digits),
                  st.obPrice > 0 ? DoubleToString(st.obPrice, _Digits) : "none");
   else
      PrintFormat("Order failed: %d %s", g_trade.ResultRetcode(), g_trade.ResultRetcodeDescription());
   return ok;
  }

//+------------------------------------------------------------------+
//| Daily loss limit                                                 |
//| Daily P&L = closed P&L since the trading day started (profit +   |
//| swap + commission + fees) + floating P&L of open positions.      |
//| Only this EA's trades (magic number) are counted.                |
//+------------------------------------------------------------------+
double RealizedToday(const datetime from)
  {
   if(!HistorySelect(from, TimeCurrent() + 60))
      return 0;
   double pnl = 0;
   for(int i = HistoryDealsTotal() - 1; i >= 0; i--)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0) continue;
      if(HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol) continue;
      if((ulong)HistoryDealGetInteger(d, DEAL_MAGIC) != InpMagic) continue;
      if((datetime)HistoryDealGetInteger(d, DEAL_TIME) < from) continue;
      pnl += HistoryDealGetDouble(d, DEAL_PROFIT) + HistoryDealGetDouble(d, DEAL_SWAP)
             + HistoryDealGetDouble(d, DEAL_COMMISSION) + HistoryDealGetDouble(d, DEAL_FEE);
     }
   return pnl;
  }

double FloatingPnL()
  {
   double pnl = 0;
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0) continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol) continue;
      if((ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic) continue;
      pnl += PositionGetDouble(POSITION_PROFIT) + PositionGetDouble(POSITION_SWAP);
     }
   return pnl;
  }

// Returns true when trading is locked for the rest of the trading day.
// Closes open trades and cancels orders the moment the limit is reached.
bool DailyLossLocked()
  {
   if(InpMaxDailyLossPct <= 0 && InpMaxDailyLossMoney <= 0)
      return false;
   datetime dayStart = TradingDayStart(TimeCurrent());
   if(g_lossLockDay == dayStart)
      return true;

   double realized = RealizedToday(dayStart);
   double pnl      = realized + FloatingPnL();
   double limit    = (InpMaxDailyLossMoney > 0)
                     ? InpMaxDailyLossMoney
                     : (AccountInfoDouble(ACCOUNT_BALANCE) - realized) * InpMaxDailyLossPct / 100.0;
   if(limit <= 0 || pnl > -limit)
      return false;

   g_lossLockDay = dayStart;
   PrintFormat("Daily loss limit hit: P&L %.2f <= -%.2f. No new trades until the next trading day.", pnl, limit);
   ClosePositions(-1, "daily loss limit");
   DeleteOrders(-1, "daily loss limit");
   return true;
  }

//+------------------------------------------------------------------+
//| Main: everything runs once per new M5 bar on closed-bar data     |
//+------------------------------------------------------------------+
void OnTick()
  {
   if(CountPositions() > 0)
      DailyLossLocked();                            // every tick while a trade is open
   ManageBreakEven();                               // every tick

   datetime t0 = iTime(_Symbol, TF, 0);
   if(t0 == 0 || t0 == g_lastBar)
      return;

   MqlRates r[];
   double   e[];
   ArraySetAsSeries(r, true);
   ArraySetAsSeries(e, true);
   if(CopyRates(_Symbol, TF, 0, BARS, r) < BARS)
      return;                                       // retry on next tick
   if(CopyBuffer(g_ema, 0, 0, BARS, e) < BARS)
      return;
   g_lastBar = t0;

   //--- 1. outside all sessions -> optionally flatten
   if(InpCloseOutsideSess && !InSession(r[0].time))
     {
      ClosePositions(-1, "outside session");
      DeleteOrders(-1, "outside session");
     }

   //--- 2. EMA14 exit rule (bar 2 = cross candle, bar 1 = confirmation candle)
   // Buy exit : bar 2 body crosses and closes below EMA, bar 1 closes with its whole body below EMA
   bool longExit  = r[2].close < e[2] && (r[2].open >= e[2] || r[3].close >= e[3])
                    && MathMax(r[1].open, r[1].close) < e[1];
   // Sell exit: mirror image
   bool shortExit = r[2].close > e[2] && (r[2].open <= e[2] || r[3].close <= e[3])
                    && MathMin(r[1].open, r[1].close) > e[1];

   if(longExit)
     {
      ClosePositions(POSITION_TYPE_BUY, "EMA14 body cross + confirmation close");
      DeleteOrders(ORDER_TYPE_BUY_LIMIT, "trend invalidated (EMA14 cross)");
     }
   if(shortExit)
     {
      ClosePositions(POSITION_TYPE_SELL, "EMA14 body cross + confirmation close");
      DeleteOrders(ORDER_TYPE_SELL_LIMIT, "trend invalidated (EMA14 cross)");
     }

   //--- 3. trail stop behind new swing lows / highs (after break even)
   ManageTrailing(r);

   //--- 3b. cancel stale limit orders
   ExpireOrders();

   //--- 4. look for a fresh MSS on the bar that just closed
   Setup buy, sell;
   ScanStructure(r, buy, sell);
   if(!buy.valid && !sell.valid)
      return;
   if(!InSession(r[1].time))
      return;
   if(CountPositions() > 0)
      return;                                       // one trade at a time
   if(DailyLossLocked())
     {
      Print("Setup skipped: daily loss limit reached");
      return;
     }
   if(InpMaxTradesPerDay > 0)
     {
      int today = TradesToday();
      if(today >= InpMaxTradesPerDay)
        {
         PrintFormat("Setup skipped: daily limit reached (%d/%d trades)", today, InpMaxTradesPerDay);
         return;
        }
     }
   if(SymbolInfoInteger(_Symbol, SYMBOL_SPREAD) > InpMaxSpreadPoints)
     {
      Print("Setup skipped: spread too wide");
      return;
     }

   if(buy.valid && InpTradeBuys && r[1].close > e[1])          // price above EMA14
     {
      DeleteOrders(-1, "replaced by new setup");
      PlaceLimit(true, buy);
     }
   else if(sell.valid && InpTradeSells && r[1].close < e[1])   // price below EMA14
     {
      DeleteOrders(-1, "replaced by new setup");
      PlaceLimit(false, sell);
     }
  }
//+------------------------------------------------------------------+
