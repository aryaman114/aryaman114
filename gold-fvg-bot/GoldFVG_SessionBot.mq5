//+------------------------------------------------------------------+
//|                                          GoldFVG_SessionBot.mq5  |
//|   Session FVG + Order Block limit-order bot for XAUUSD / MGC     |
//|   Timeframe: M5                                                  |
//+------------------------------------------------------------------+
//| Rules                                                            |
//|  - Sessions: Asia + New York (inputs are New York time).         |
//|  - After session start find the first FVG (3-candle gap) whose   |
//|    displacement candle has an order block (last opposite candle) |
//|    right before it.                                              |
//|      Bull FVG: low[1]  > high[3]  -> BUY LIMIT  at FVG midpoint  |
//|      Bear FVG: high[1] < low[3]   -> SELL LIMIT at FVG midpoint  |
//|  - SL 15 / TP 15 price points (1.0 = $1 gold move).              |
//|      XAUUSD 0.10 lot x 15 = $150, MGC 1 contract x 15 = $150     |
//|  - Trailing stop starts at +10 points profit.                    |
//|  - 1 trade per session, max 2 trades per day.                    |
//|  - Draws session boxes, FVG / OB boxes, entry / SL / TP lines.   |
//+------------------------------------------------------------------+
#property copyright "aryaman114"
#property version   "1.00"
#property description "Session FVG + Order Block bot for XAUUSD / MGC (M5)"

#include <Trade\Trade.mqh>

enum ENUM_SIZING
  {
   SIZE_RISK_MONEY = 0, // Risk money per trade
   SIZE_FIXED_LOTS = 1  // Fixed lots
  };

enum ENUM_TRADE_DIR
  {
   DIR_BOTH  = 0, // Buy and sell
   DIR_LONG  = 1, // Buy only
   DIR_SHORT = 2  // Sell only
  };

//--- Sessions
input group "=== Sessions (New York time, HH:MM) ==="
input bool   InpTradeAsia       = true;     // Trade Asia session
input string InpAsiaStart       = "20:00";  // Asia start (NY time)
input string InpAsiaEnd         = "00:00";  // Asia end (NY time)
input bool   InpTradeNY         = true;     // Trade New York session
input string InpNYStart         = "08:00";  // New York start (NY time)
input string InpNYEnd           = "12:00";  // New York end (NY time)
input int    InpServerMinusNY   = 7;        // Broker server time minus NY time (hours)

//--- Risk
input group "=== Risk / trade management (price distance: 1.0 = $1 gold move) ==="
input double InpSLDist          = 15.0;     // Stop loss distance
input double InpTPDist          = 15.0;     // Take profit distance
input bool   InpUseTrail        = true;     // Use trailing stop
input double InpTrailTrigger    = 10.0;     // Trailing starts at profit of
input double InpTrailDistance   = 5.0;      // Trailing distance behind price
input double InpTrailStep       = 0.5;      // Min SL improvement per modify
input ENUM_SIZING InpSizing     = SIZE_RISK_MONEY; // Position sizing
input double InpRiskMoney       = 150.0;    // Risk per trade (account currency)
input double InpFixedLots       = 0.10;     // Fixed lots
input int    InpMaxTradesDay    = 2;        // Max trades per day
input bool   InpCancelIfTPFirst = true;     // Cancel limit if TP level hit before fill
input bool   InpCloseAtSessEnd  = false;    // Close open trade at session end

//--- Setup
input group "=== FVG / Order block ==="
input ENUM_TIMEFRAMES InpTF     = PERIOD_M5; // Signal timeframe
input double InpMinFVG          = 0.5;      // Minimum FVG size (price)
input int    InpOBLookback      = 3;        // Order block lookback (candles)
input bool   InpRequireOB       = true;     // Require order block
input ENUM_TRADE_DIR InpDirection = DIR_BOTH; // Direction

//--- Drawing
input group "=== Drawing ==="
input bool   InpDrawSessions    = true;            // Draw session boxes
input bool   InpDrawFVG         = true;            // Mark FVGs
input bool   InpDrawOB          = true;            // Mark order blocks
input color  InpAsiaColor       = clrDodgerBlue;   // Asia box colour
input color  InpNYColor         = clrOrange;       // NY box colour
input color  InpBullFVGColor    = C'38,120,110';   // Bull FVG colour
input color  InpBearFVGColor    = C'150,50,50';    // Bear FVG colour
input color  InpOBColor         = clrSlateGray;    // Order block colour
input color  InpEntryColor      = clrDeepSkyBlue;  // Entry line colour
input color  InpSLColor         = clrRed;          // SL line colour
input color  InpTPColor         = clrLime;         // TP line colour
input int    InpFVGExtendBars   = 12;              // FVG box length (bars)
input bool   InpDeleteOnExit    = false;           // Delete drawings when EA removed

//--- Misc
input group "=== Misc ==="
input ulong  InpMagic           = 20261216; // Magic number
input int    InpSlippagePoints  = 30;       // Max slippage (MT5 points)

//+------------------------------------------------------------------+
CTrade   trade;
string   PFX         = "GFVG_";
datetime g_lastBar   = 0;
int      g_asiaS     = 0, g_asiaE = 0, g_nyS = 0, g_nyE = 0;
ulong    g_lineTicket = 0;     // order/position whose lines are being extended
datetime g_lineStart  = 0;
double   g_lineEntry  = 0, g_lineSL = 0, g_lineTP = 0;
bool     g_lineFilled = false;
string   g_status     = "Starting";
string   g_shownStatus = "";

//+------------------------------------------------------------------+
//| Helpers                                                          |
//+------------------------------------------------------------------+
int ParseHHMM(const string s)
  {
   string parts[];
   if(StringSplit(s, ':', parts) != 2)
      return -1;
   int h = (int)StringToInteger(parts[0]);
   int m = (int)StringToInteger(parts[1]);
   if(h < 0 || h > 24 || m < 0 || m > 59)
      return -1;
   return (h * 60 + m) % 1440;
  }

datetime ToNY(const datetime srv)     { return (datetime)((long)srv - (long)InpServerMinusNY * 3600); }
datetime ToServer(const datetime ny)  { return (datetime)((long)ny + (long)InpServerMinusNY * 3600); }
int      MinOfDay(const datetime t)   { return (int)(((long)t % 86400) / 60); }
datetime Midnight(const datetime t)   { return (datetime)((long)t - ((long)t % 86400)); }

bool InWindow(const int m, const int s, const int e)
  {
   if(s == e)
      return false;
   if(s < e)
      return (m >= s && m < e);
   return (m >= s || m < e);       // crosses midnight
  }

//--- 0 = none, 1 = Asia, 2 = New York. sessStart returned in server time.
int SessionOf(const datetime srv, datetime &sessStart)
  {
   datetime ny  = ToNY(srv);
   int      m   = MinOfDay(ny);
   datetime mid = Midnight(ny);
   sessStart = 0;
   if(InpTradeAsia && InWindow(m, g_asiaS, g_asiaE))
     {
      datetime st = (datetime)((long)mid + g_asiaS * 60);
      if(m < g_asiaS)
         st = (datetime)((long)st - 86400);
      sessStart = ToServer(st);
      return 1;
     }
   if(InpTradeNY && InWindow(m, g_nyS, g_nyE))
     {
      datetime st = (datetime)((long)mid + g_nyS * 60);
      if(m < g_nyS)
         st = (datetime)((long)st - 86400);
      sessStart = ToServer(st);
      return 2;
     }
   return 0;
  }

string SessName(const int sid) { return sid == 1 ? "ASIA" : (sid == 2 ? "NY" : "-"); }

//--- Trading day starts 18:00 New York (gold futures day)
datetime TradingDayStart(const datetime srv)
  {
   datetime ny = (datetime)((long)ToNY(srv) + 6 * 3600);
   datetime d  = (datetime)((long)Midnight(ny) - 6 * 3600);
   return ToServer(d);
  }

double NormPrice(const double p)
  {
   double ts = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
   if(ts <= 0)
      ts = _Point;
   return NormalizeDouble(MathRound(p / ts) * ts, _Digits);
  }

double CalcLots(const double slDist)
  {
   double lots = InpFixedLots;
   if(InpSizing == SIZE_RISK_MONEY)
     {
      double tickVal  = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_VALUE_LOSS);
      if(tickVal <= 0)
         tickVal = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_VALUE);
      double tickSize = SymbolInfoDouble(_Symbol, SYMBOL_TRADE_TICK_SIZE);
      if(tickVal > 0 && tickSize > 0 && slDist > 0)
         lots = InpRiskMoney / (slDist / tickSize * tickVal);
     }
   double step = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_STEP);
   double vmin = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MIN);
   double vmax = SymbolInfoDouble(_Symbol, SYMBOL_VOLUME_MAX);
   if(step <= 0)
      step = 0.01;
   lots = MathFloor(lots / step + 1e-9) * step;
   lots = MathMax(vmin, MathMin(vmax, lots));
   int vd = (int)MathMax(0, MathCeil(-MathLog10(step) - 1e-9));
   return NormalizeDouble(lots, vd);
  }

//--- Number of filled entries (distinct orders) by this EA since 'from'
int CountEntriesSince(const datetime from)
  {
   if(!HistorySelect(from, TimeCurrent() + 86400))
      return 0;
   long seen[];
   int  n = 0;
   int  total = HistoryDealsTotal();
   for(int i = 0; i < total; i++)
     {
      ulong d = HistoryDealGetTicket(i);
      if(d == 0)
         continue;
      if(HistoryDealGetString(d, DEAL_SYMBOL) != _Symbol)
         continue;
      if((ulong)HistoryDealGetInteger(d, DEAL_MAGIC) != InpMagic)
         continue;
      if(HistoryDealGetInteger(d, DEAL_ENTRY) != DEAL_ENTRY_IN)
         continue;
      if((datetime)HistoryDealGetInteger(d, DEAL_TIME) < from)
         continue;
      long ord = HistoryDealGetInteger(d, DEAL_ORDER);
      bool dup = false;
      for(int k = 0; k < n; k++)
         if(seen[k] == ord)
           {
            dup = true;
            break;
           }
      if(dup)
         continue;
      ArrayResize(seen, n + 1);
      seen[n] = ord;
      n++;
     }
   return n;
  }

//--- Our pending limit order (selected on return), 0 if none
ulong FindPending()
  {
   for(int i = OrdersTotal() - 1; i >= 0; i--)
     {
      ulong t = OrderGetTicket(i);
      if(t == 0)
         continue;
      if(OrderGetString(ORDER_SYMBOL) != _Symbol)
         continue;
      if((ulong)OrderGetInteger(ORDER_MAGIC) != InpMagic)
         continue;
      ENUM_ORDER_TYPE ot = (ENUM_ORDER_TYPE)OrderGetInteger(ORDER_TYPE);
      if(ot == ORDER_TYPE_BUY_LIMIT || ot == ORDER_TYPE_SELL_LIMIT)
         return t;
     }
   return 0;
  }

//--- Our open position (selected on return), 0 if none
ulong FindPosition()
  {
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong t = PositionGetTicket(i);
      if(t == 0)
         continue;
      if(PositionGetString(POSITION_SYMBOL) != _Symbol)
         continue;
      if((ulong)PositionGetInteger(POSITION_MAGIC) != InpMagic)
         continue;
      return t;
     }
   return 0;
  }

//+------------------------------------------------------------------+
//| Drawing helpers                                                  |
//+------------------------------------------------------------------+
void DrawRect(const string name, datetime t1, double p1, datetime t2, double p2,
              const color c, const bool fill, const ENUM_LINE_STYLE st)
  {
   if(ObjectFind(0, name) < 0)
      ObjectCreate(0, name, OBJ_RECTANGLE, 0, t1, p1, t2, p2);
   else
     {
      ObjectMove(0, name, 0, t1, p1);
      ObjectMove(0, name, 1, t2, p2);
     }
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_STYLE, st);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, 1);
   ObjectSetInteger(0, name, OBJPROP_FILL, fill);
   ObjectSetInteger(0, name, OBJPROP_BACK, true);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
   ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
  }

void DrawText(const string name, datetime t, double p, const string txt, const color c,
              const ENUM_ANCHOR_POINT anchor, const int size = 8)
  {
   if(ObjectFind(0, name) < 0)
      ObjectCreate(0, name, OBJ_TEXT, 0, t, p);
   else
      ObjectMove(0, name, 0, t, p);
   ObjectSetString(0, name, OBJPROP_TEXT, txt);
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_FONTSIZE, size);
   ObjectSetInteger(0, name, OBJPROP_ANCHOR, anchor);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
   ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
  }

void DrawLevel(const string name, datetime t1, datetime t2, double p, const color c,
               const ENUM_LINE_STYLE st, const string txt)
  {
   if(ObjectFind(0, name) < 0)
      ObjectCreate(0, name, OBJ_TREND, 0, t1, p, t2, p);
   else
     {
      ObjectMove(0, name, 0, t1, p);
      ObjectMove(0, name, 1, t2, p);
     }
   ObjectSetInteger(0, name, OBJPROP_COLOR, c);
   ObjectSetInteger(0, name, OBJPROP_STYLE, st);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, st == STYLE_SOLID ? 2 : 1);
   ObjectSetInteger(0, name, OBJPROP_RAY_RIGHT, false);
   ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
   ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
   DrawText(name + "_L", t2, p, " " + txt, c, ANCHOR_LEFT, 8);
  }

void DrawTradeLines(datetime tEnd, const string entryTxt, const double sl, const bool cancelled)
  {
   if(g_lineTicket == 0)
      return;
   string b = PFX + "T" + (string)g_lineTicket;
   ENUM_LINE_STYLE es = cancelled ? STYLE_DOT : STYLE_DASH;
   DrawLevel(b + "_E",  g_lineStart, tEnd, g_lineEntry, InpEntryColor, es, entryTxt);
   DrawLevel(b + "_SL", g_lineStart, tEnd, sl, InpSLColor, STYLE_SOLID,
             (MathAbs(sl - g_lineSL) > _Point ? "TRAIL SL " : "SL ") + DoubleToString(sl, _Digits));
   DrawLevel(b + "_TP", g_lineStart, tEnd, g_lineTP, InpTPColor, STYLE_SOLID,
             "TP " + DoubleToString(g_lineTP, _Digits));
  }

//+------------------------------------------------------------------+
//| Session box (updated every tick while a session is running)      |
//+------------------------------------------------------------------+
void UpdateSessionBox()
  {
   if(!InpDrawSessions)
      return;
   datetime t0 = iTime(_Symbol, InpTF, 0);
   datetime ss;
   int sid = SessionOf(t0, ss);
   if(sid == 0)
      return;
   int shift = iBarShift(_Symbol, InpTF, ss, false);
   if(shift < 0)
      return;
   if(iTime(_Symbol, InpTF, shift) < ss && shift > 0)
      shift--;                                   // first bar inside session
   int hiIdx = iHighest(_Symbol, InpTF, MODE_HIGH, shift + 1, 0);
   int loIdx = iLowest(_Symbol, InpTF, MODE_LOW, shift + 1, 0);
   if(hiIdx < 0 || loIdx < 0)
      return;
   double hi = iHigh(_Symbol, InpTF, hiIdx);
   double lo = iLow(_Symbol, InpTF, loIdx);
   color  c  = (sid == 1) ? InpAsiaColor : InpNYColor;
   string n  = PFX + "S_" + (string)(long)ss;
   DrawRect(n, ss, hi, t0 + PeriodSeconds(InpTF), lo, c, false, STYLE_DASH);
   DrawText(n + "_L", ss, hi, SessName(sid) + " SESSION", c, ANCHOR_LEFT_LOWER, 9);
  }

//+------------------------------------------------------------------+
//| Pending order management (each tick)                             |
//+------------------------------------------------------------------+
void ManagePending()
  {
   ulong t = FindPending();
   if(t == 0)
      return;
   ENUM_ORDER_TYPE ot = (ENUM_ORDER_TYPE)OrderGetInteger(ORDER_TYPE);
   double   tp     = OrderGetDouble(ORDER_TP);
   datetime setup  = (datetime)OrderGetInteger(ORDER_TIME_SETUP);
   datetime ssOrd, ssNow;
   SessionOf(setup, ssOrd);
   int sidNow = SessionOf(TimeCurrent(), ssNow);

   string why = "";
   if(sidNow == 0 || ssNow != ssOrd)
      why = "session end";
   else if(InpCancelIfTPFirst && tp > 0)
     {
      MqlTick tk;
      if(SymbolInfoTick(_Symbol, tk))
        {
         if(ot == ORDER_TYPE_BUY_LIMIT && tk.bid >= tp)
            why = "TP hit before fill";
         if(ot == ORDER_TYPE_SELL_LIMIT && tk.ask <= tp)
            why = "TP hit before fill";
        }
     }
   if(why == "")
      return;
   if(trade.OrderDelete(t))
     {
      PrintFormat("Pending #%I64u cancelled (%s)", t, why);
      g_status = "Order cancelled (" + why + ")";
      if(g_lineTicket == t)
        {
         DrawTradeLines(TimeCurrent(), "CANCELLED (" + why + ")", g_lineSL, true);
         g_lineTicket = 0;
        }
     }
  }

//+------------------------------------------------------------------+
//| Position management: trailing stop / session close (each tick)   |
//+------------------------------------------------------------------+
void ManagePosition()
  {
   ulong p = FindPosition();
   if(p == 0)
      return;
   ENUM_POSITION_TYPE pt = (ENUM_POSITION_TYPE)PositionGetInteger(POSITION_TYPE);
   double open = PositionGetDouble(POSITION_PRICE_OPEN);
   double sl   = PositionGetDouble(POSITION_SL);
   double tp   = PositionGetDouble(POSITION_TP);

   if(InpCloseAtSessEnd)
     {
      datetime ssPos, ssNow;
      SessionOf((datetime)PositionGetInteger(POSITION_TIME), ssPos);
      int sidNow = SessionOf(TimeCurrent(), ssNow);
      if(sidNow == 0 || ssNow != ssPos)
        {
         if(trade.PositionClose(p))
            g_status = "Position closed at session end";
         return;
        }
     }

   if(!InpUseTrail)
      return;
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return;
   double minDist = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;

   if(pt == POSITION_TYPE_BUY)
     {
      if(tk.bid - open < InpTrailTrigger)
         return;
      double ns = NormPrice(tk.bid - InpTrailDistance);
      if(ns > sl + InpTrailStep - 1e-9 && ns < tk.bid - minDist)
        {
         if(trade.PositionModify(p, ns, tp))
            g_status = "LONG – trailing SL " + DoubleToString(ns, _Digits);
        }
     }
   else
     {
      if(open - tk.ask < InpTrailTrigger)
         return;
      double ns = NormPrice(tk.ask + InpTrailDistance);
      if((sl == 0 || ns < sl - InpTrailStep + 1e-9) && ns > tk.ask + minDist)
        {
         if(trade.PositionModify(p, ns, tp))
            g_status = "SHORT – trailing SL " + DoubleToString(ns, _Digits);
        }
     }
  }

//+------------------------------------------------------------------+
//| Keep entry / SL / TP lines up to date                            |
//+------------------------------------------------------------------+
void UpdateTradeLines()
  {
   if(g_lineTicket == 0)
      return;
   datetime tEnd = iTime(_Symbol, InpTF, 0) + 5 * PeriodSeconds(InpTF);

   // still pending?
   if(OrderSelect(g_lineTicket))
     {
      DrawTradeLines(tEnd, (OrderGetInteger(ORDER_TYPE) == ORDER_TYPE_BUY_LIMIT ? "BUY LIMIT " : "SELL LIMIT ")
                     + DoubleToString(g_lineEntry, _Digits), g_lineSL, false);
      return;
     }
   // open position (position identifier = opening order ticket)
   for(int i = PositionsTotal() - 1; i >= 0; i--)
     {
      ulong pt = PositionGetTicket(i);
      if(pt == 0)
         continue;
      if((ulong)PositionGetInteger(POSITION_IDENTIFIER) != g_lineTicket)
         continue;
      if(!g_lineFilled)
        {
         g_lineFilled = true;
         g_status = (PositionGetInteger(POSITION_TYPE) == POSITION_TYPE_BUY ? "LONG" : "SHORT") + string(" open");
        }
      DrawTradeLines(tEnd, "ENTRY (filled) " + DoubleToString(PositionGetDouble(POSITION_PRICE_OPEN), _Digits),
                     PositionGetDouble(POSITION_SL), false);
      return;
     }
   // neither -> closed or cancelled
   double pnl = 0;
   int    outDeals = 0, inDeals = 0;
   double lastSL = g_lineSL;
   if(HistorySelectByPosition(g_lineTicket))
     {
      for(int i = 0; i < HistoryDealsTotal(); i++)
        {
         ulong d = HistoryDealGetTicket(i);
         if(d == 0)
            continue;
         pnl += HistoryDealGetDouble(d, DEAL_PROFIT) + HistoryDealGetDouble(d, DEAL_SWAP)
                + HistoryDealGetDouble(d, DEAL_COMMISSION);
         long e = HistoryDealGetInteger(d, DEAL_ENTRY);
         if(e == DEAL_ENTRY_OUT || e == DEAL_ENTRY_OUT_BY)
            outDeals++;
         if(e == DEAL_ENTRY_IN)
            inDeals++;
        }
     }
   if(inDeals > 0 && outDeals == 0)
      return;                       // just filled, position list not refreshed yet
   datetime now = TimeCurrent();
   if(outDeals > 0)
     {
      DrawTradeLines(now, "CLOSED  P/L " + DoubleToString(pnl, 2), lastSL, false);
      g_status = "Trade closed, P/L " + DoubleToString(pnl, 2);
     }
   else
      DrawTradeLines(now, "CANCELLED", lastSL, true);
   g_lineTicket = 0;
  }

//+------------------------------------------------------------------+
//| New bar: FVG + order block detection and order placement         |
//+------------------------------------------------------------------+
int FindOB(const int dir)
  {
   // bar 2 = displacement candle, look for last opposite candle at bar 3 and older
   for(int k = 3; k < 3 + InpOBLookback; k++)
     {
      double o = iOpen(_Symbol, InpTF, k);
      double c = iClose(_Symbol, InpTF, k);
      if(dir == 1 && c < o)
         return k;
      if(dir == -1 && c > o)
         return k;
     }
   return -1;
  }

void OnNewBar()
  {
   datetime t0 = iTime(_Symbol, InpTF, 0);
   datetime ss;
   int sid = SessionOf(t0, ss);
   if(sid == 0)
     {
      if(FindPending() == 0 && FindPosition() == 0)
         g_status = "Outside session";
      return;
     }
   datetime t1 = iTime(_Symbol, InpTF, 1);
   datetime t3 = iTime(_Symbol, InpTF, 3);
   if(t3 < ss)
     {
      g_status = SessName(sid) + " session – scanning for FVG";
      return;                                     // FVG must form after session start
     }

   double h1 = iHigh(_Symbol, InpTF, 1), l1 = iLow(_Symbol, InpTF, 1);
   double h3 = iHigh(_Symbol, InpTF, 3), l3 = iLow(_Symbol, InpTF, 3);
   double o2 = iOpen(_Symbol, InpTF, 2), c2 = iClose(_Symbol, InpTF, 2);

   int    dir = 0;
   double top = 0, bot = 0;
   if(l1 > h3 && (l1 - h3) >= InpMinFVG && c2 > o2)
     {
      dir = 1;
      top = l1;
      bot = h3;
     }
   else if(h1 < l3 && (l3 - h1) >= InpMinFVG && c2 < o2)
     {
      dir = -1;
      top = l3;
      bot = h1;
     }
   if(dir == 0)
      return;

   int ob = FindOB(dir);
   if(InpRequireOB && ob < 0)
      return;

   //--- draw FVG and OB
   int ps = PeriodSeconds(InpTF);
   if(InpDrawFVG)
     {
      color  fc = dir == 1 ? InpBullFVGColor : InpBearFVGColor;
      string fn = PFX + "FVG_" + (string)(long)t1;
      DrawRect(fn, t3, top, t1 + InpFVGExtendBars * ps, bot, fc, true, STYLE_SOLID);
      DrawText(fn + "_L", t1 + InpFVGExtendBars * ps, (top + bot) / 2, dir == 1 ? "Bull FVG" : "Bear FVG", fc, ANCHOR_RIGHT, 7);
     }
   if(InpDrawOB && ob > 0)
     {
      datetime to = iTime(_Symbol, InpTF, ob);
      string   on = PFX + "OB_" + (string)(long)to;
      DrawRect(on, to, iHigh(_Symbol, InpTF, ob), t1, iLow(_Symbol, InpTF, ob), InpOBColor, false, STYLE_DOT);
      DrawText(on + "_L", to, iLow(_Symbol, InpTF, ob), "OB", InpOBColor, ANCHOR_LEFT_UPPER, 7);
     }

   //--- trade filters
   if(dir == 1 && InpDirection == DIR_SHORT)
      return;
   if(dir == -1 && InpDirection == DIR_LONG)
      return;
   if(FindPending() != 0 || FindPosition() != 0)
      return;                                     // first FVG only / one at a time
   if(CountEntriesSince(ss) > 0)
     {
      g_status = SessName(sid) + " – session trade already taken";
      return;
     }
   if(CountEntriesSince(TradingDayStart(t0)) >= InpMaxTradesDay)
     {
      g_status = "Max trades for today reached";
      return;
     }

   //--- place limit order at FVG midpoint
   double entry = NormPrice((top + bot) / 2.0);
   double sl    = NormPrice(dir == 1 ? entry - InpSLDist : entry + InpSLDist);
   double tp    = NormPrice(dir == 1 ? entry + InpTPDist : entry - InpTPDist);
   double lots  = CalcLots(InpSLDist);
   MqlTick tk;
   if(!SymbolInfoTick(_Symbol, tk))
      return;
   double minDist = (double)SymbolInfoInteger(_Symbol, SYMBOL_TRADE_STOPS_LEVEL) * _Point;
   string cmt = "GFVG " + SessName(sid);
   bool ok = false;
   if(dir == 1)
     {
      if(tk.ask - entry <= minDist)
        {
         Print("Price already at/below FVG midpoint – buy limit skipped");
         return;
        }
      ok = trade.BuyLimit(lots, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, cmt);
     }
   else
     {
      if(entry - tk.bid <= minDist)
        {
         Print("Price already at/above FVG midpoint – sell limit skipped");
         return;
        }
      ok = trade.SellLimit(lots, entry, _Symbol, sl, tp, ORDER_TIME_GTC, 0, cmt);
     }
   if(!ok || trade.ResultOrder() == 0)
     {
      PrintFormat("Order failed: %u %s", trade.ResultRetcode(), trade.ResultRetcodeDescription());
      return;
     }
   g_lineTicket = trade.ResultOrder();
   g_lineStart  = t0;
   g_lineEntry  = entry;
   g_lineSL     = sl;
   g_lineTP     = tp;
   g_lineFilled = false;
   g_status     = (dir == 1 ? "BUY" : "SELL") + string(" LIMIT pending @ ") + DoubleToString(entry, _Digits);
   PrintFormat("%s %s LIMIT %.2f lots @ %s  SL %s  TP %s", SessName(sid), dir == 1 ? "BUY" : "SELL", lots,
               DoubleToString(entry, _Digits), DoubleToString(sl, _Digits), DoubleToString(tp, _Digits));
   DrawTradeLines(t0 + 5 * ps, (dir == 1 ? "BUY LIMIT " : "SELL LIMIT ") + DoubleToString(entry, _Digits), sl, false);
  }

//+------------------------------------------------------------------+
void ShowPanel()
  {
   datetime ss;
   int sid = SessionOf(TimeCurrent(), ss);
   int today = CountEntriesSince(TradingDayStart(TimeCurrent()));
   Comment("Gold FVG Session Bot  [", _Symbol, "  ", EnumToString(InpTF), "]\n",
           "Session: ", SessName(sid), "\n",
           "Trades today: ", today, " / ", InpMaxTradesDay, "\n",
           "Lots/trade: ", DoubleToString(CalcLots(InpSLDist), 2), "\n",
           "Status: ", g_status);
  }

//+------------------------------------------------------------------+
//| Expert events                                                    |
//+------------------------------------------------------------------+
int OnInit()
  {
   g_asiaS = ParseHHMM(InpAsiaStart);
   g_asiaE = ParseHHMM(InpAsiaEnd);
   g_nyS   = ParseHHMM(InpNYStart);
   g_nyE   = ParseHHMM(InpNYEnd);
   if(g_asiaS < 0 || g_asiaE < 0 || g_nyS < 0 || g_nyE < 0)
     {
      Print("Invalid session time format, use HH:MM");
      return INIT_PARAMETERS_INCORRECT;
     }
   if(InpSLDist <= 0 || InpTPDist <= 0 || InpTrailDistance <= 0)
      return INIT_PARAMETERS_INCORRECT;

   trade.SetExpertMagicNumber(InpMagic);
   trade.SetDeviationInPoints(InpSlippagePoints);
   trade.SetTypeFillingBySymbol(_Symbol);

   if(_Period != InpTF)
      PrintFormat("Note: chart is %s, signals use %s. Attach to a %s chart to see the drawings aligned.",
                  EnumToString((ENUM_TIMEFRAMES)_Period), EnumToString(InpTF), EnumToString(InpTF));

   // recover after restart: adopt existing pending order / position
   ulong t = FindPending();
   if(t != 0)
     {
      g_lineTicket = t;
      g_lineStart  = (datetime)OrderGetInteger(ORDER_TIME_SETUP);
      g_lineEntry  = OrderGetDouble(ORDER_PRICE_OPEN);
      g_lineSL     = OrderGetDouble(ORDER_SL);
      g_lineTP     = OrderGetDouble(ORDER_TP);
     }
   else
     {
      t = FindPosition();
      if(t != 0)
        {
         g_lineTicket = (ulong)PositionGetInteger(POSITION_IDENTIFIER);
         g_lineStart  = (datetime)PositionGetInteger(POSITION_TIME);
         g_lineEntry  = PositionGetDouble(POSITION_PRICE_OPEN);
         g_lineSL     = PositionGetDouble(POSITION_SL);
         g_lineTP     = PositionGetDouble(POSITION_TP);
         g_lineFilled = true;
        }
     }
   g_status = "Running";
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   Comment("");
   if(InpDeleteOnExit && reason == REASON_REMOVE)
      ObjectsDeleteAll(0, PFX);
  }

void OnTick()
  {
   ManagePending();
   ManagePosition();
   UpdateSessionBox();
   UpdateTradeLines();

   datetime bt = iTime(_Symbol, InpTF, 0);
   if(bt != 0 && bt != g_lastBar)
     {
      g_lastBar = bt;
      OnNewBar();
      ShowPanel();
      g_shownStatus = g_status;
     }
   else if(g_status != g_shownStatus)
     {
      ShowPanel();
      g_shownStatus = g_status;
     }
  }
//+------------------------------------------------------------------+
