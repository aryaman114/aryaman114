//+------------------------------------------------------------------+
//|                                ICT_FVG_OrderBlock_Indicator.mq5   |
//|  Marks fair value gaps and order blocks on the chart, using the   |
//|  same definitions as ICT_Sweep_MSS_FVG_EA:                        |
//|   Bullish FVG : low[candle 3] > high[candle 1]                    |
//|   Bearish FVG : high[candle 3] < low[candle 1]                    |
//|   Bullish OB  : last DOWN-close candle at/before FVG candle 1     |
//|   Bearish OB  : last UP-close candle at/before FVG candle 1       |
//|  Zones are detected on the Zone timeframe (default M15) and       |
//|  extend right until mitigated / invalidated.                      |
//|  Dashed line inside each FVG = 50% midpoint (EA entry level).     |
//+------------------------------------------------------------------+
#property copyright   "ICT Sweep-MSS-FVG"
#property version     "1.00"
#property description "Marks ICT fair value gaps (with 50% line) and order blocks from a chosen timeframe (default M15)."
#property indicator_chart_window
#property indicator_buffers 0
#property indicator_plots   0

enum ENUM_FVG_MIT
  {
   FVG_FULL  = 0,   // Full fill
   FVG_HALF  = 1,   // Touches 50%
   FVG_TOUCH = 2    // Touches zone
  };

enum ENUM_OB_MIT
  {
   OB_CLOSE = 0,    // Close through
   OB_WICK  = 1     // Wick through
  };

input group "Timeframe"
input ENUM_TIMEFRAMES InpZoneTF  = PERIOD_M15;   // Zone timeframe (PERIOD_CURRENT = chart)
input int             InpBars    = 500;          // Zone-TF candles to scan

input group "Fair value gaps"
input bool         InpShowBullF = true;               // Bullish FVG
input color        InpColBullF  = C'170,225,205';     // Bullish FVG colour
input bool         InpShowBearF = true;               // Bearish FVG
input color        InpColBearF  = C'245,190,190';     // Bearish FVG colour
input bool         InpShowMid   = true;               // Show 50% line (entry level)
input double       InpMinFvg    = 0.0;                // Min FVG size (price units)
input ENUM_FVG_MIT InpFvgMit    = FVG_FULL;           // FVG is mitigated when price...

input group "Order blocks"
input bool        InpShowBullO = true;                // Bullish OB
input color       InpColBullO  = C'180,205,250';      // Bullish OB colour
input bool        InpShowBearO = true;                // Bearish OB
input color       InpColBearO  = C'250,215,160';      // Bearish OB colour
input int         InpObLook    = 20;                  // OB search (candles back from FVG)
input ENUM_OB_MIT InpObMit     = OB_CLOSE;            // OB is invalidated when price...

input group "Display & alerts"
input int   InpMaxZones  = 8;       // Max active zones per type
input bool  InpKeepOld   = false;   // Keep mitigated zones (grey)
input bool  InpShowText  = true;    // Show zone labels
input int   InpExtend    = 10;      // Extend live zones N chart bars to the right
input bool  InpAlerts    = false;   // Popup alert on new FVG / OB
input bool  InpPush      = false;   // Push notification on new FVG / OB

struct Zone
  {
   bool     bull;
   bool     ob;
   double   top;
   double   bot;
   datetime t1;      // left edge (FVG candle 1 / OB candle)
   datetime t3;      // candle that completed the pattern (zone exists after it)
   datetime tDead;   // time it was mitigated, 0 = still live
  };

Zone            Z[];
ENUM_TIMEFRAMES g_etf;
string          g_tag;
uint            g_lastRun   = 0;
datetime        g_lastBar   = 0;
datetime        g_lastAlert = 0;
bool            g_firstRun  = true;
const string    PREFIX = "ICTZONE_";

//+------------------------------------------------------------------+
void AddZone(bool bull, bool ob, double top, double bot, datetime t1, datetime t3)
  {
   int n = ArraySize(Z);
   ArrayResize(Z, n + 1);
   Z[n].bull = bull; Z[n].ob = ob; Z[n].top = top; Z[n].bot = bot;
   Z[n].t1 = t1; Z[n].t3 = t3; Z[n].tDead = 0;
  }

bool IsDead(const Zone &z, const MqlRates &c, bool completed)
  {
   if(z.ob)
     {
      if(InpObMit == OB_CLOSE)
        {
         if(!completed) return false;          // close-based: only completed candles
         return z.bull ? c.close < z.bot : c.close > z.top;
        }
      return z.bull ? c.low < z.bot : c.high > z.top;
     }
   double mid = (z.top + z.bot) / 2.0;
   double lvl;
   if(InpFvgMit == FVG_FULL)      lvl = z.bull ? z.bot : z.top;
   else if(InpFvgMit == FVG_HALF) lvl = mid;
   else                           lvl = z.bull ? z.top : z.bot;
   return z.bull ? c.low <= lvl : c.high >= lvl;
  }

bool Shown(const Zone &z)
  {
   if(z.ob) return z.bull ? InpShowBullO : InpShowBearO;
   return z.bull ? InpShowBullF : InpShowBearF;
  }

//+------------------------------------------------------------------+
//| Rebuild all zones from zone-TF history                            |
//+------------------------------------------------------------------+
bool Compute(datetime &lastDone)
  {
   MqlRates E[];
   ArraySetAsSeries(E, false);                                  // oldest first, last = forming candle
   int n = CopyRates(_Symbol, g_etf, 0, InpBars, E);
   if(n < 10) return false;
   lastDone = E[n - 2].time;

   ArrayResize(Z, 0);
   datetime lastBObT = 0, lastSObT = 0;

   for(int i = 0; i < n; i++)
     {
      bool completed = (i < n - 1);

      // mitigation of existing zones by candle i
      for(int k = 0; k < ArraySize(Z); k++)
        {
         if(Z[k].tDead != 0 || Z[k].t3 >= E[i].time) continue;
         if(IsDead(Z[k], E[i], completed))
            Z[k].tDead = E[i].time;
        }

      if(!completed || i < 2) continue;

      // bullish FVG (+ OB)
      if(E[i].low > E[i - 2].high && E[i].low - E[i - 2].high >= InpMinFvg)
        {
         AddZone(true, false, E[i].low, E[i - 2].high, E[i - 2].time, E[i].time);
         for(int j = i - 2; j >= 0 && j >= i - 2 - InpObLook; j--)
            if(E[j].close < E[j].open)
              {
               if(E[j].time != lastBObT)
                 {
                  AddZone(true, true, E[j].high, E[j].low, E[j].time, E[i].time);
                  lastBObT = E[j].time;
                 }
               break;
              }
        }
      // bearish FVG (+ OB)
      if(E[i].high < E[i - 2].low && E[i - 2].low - E[i].high >= InpMinFvg)
        {
         AddZone(false, false, E[i - 2].low, E[i].high, E[i - 2].time, E[i].time);
         for(int j = i - 2; j >= 0 && j >= i - 2 - InpObLook; j--)
            if(E[j].close > E[j].open)
              {
               if(E[j].time != lastSObT)
                 {
                  AddZone(false, true, E[j].high, E[j].low, E[j].time, E[i].time);
                  lastSObT = E[j].time;
                 }
               break;
              }
        }
     }
   return true;
  }

//+------------------------------------------------------------------+
//| Drawing                                                           |
//+------------------------------------------------------------------+
string ZoneName(const Zone &z)
  {
   return PREFIX + (z.ob ? "OB" : "FVG") + (z.bull ? "B" : "S") + IntegerToString((long)z.t1);
  }

void DrawRect(const string name, datetime t1, double p1, datetime t2, double p2, color clr)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_RECTANGLE, 0, t1, p1, t2, p2);
      ObjectSetInteger(0, name, OBJPROP_FILL, true);
      ObjectSetInteger(0, name, OBJPROP_BACK, true);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
     }
   ObjectMove(0, name, 0, t1, p1);
   ObjectMove(0, name, 1, t2, p2);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
  }

void DrawLine(const string name, datetime t1, datetime t2, double p, color clr)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_TREND, 0, t1, p, t2, p);
      ObjectSetInteger(0, name, OBJPROP_STYLE, STYLE_DASH);
      ObjectSetInteger(0, name, OBJPROP_RAY_RIGHT, false);
      ObjectSetInteger(0, name, OBJPROP_BACK, true);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
     }
   ObjectMove(0, name, 0, t1, p);
   ObjectMove(0, name, 1, t2, p);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
  }

void DrawText(const string name, datetime t, double p, const string txt, color clr)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_TEXT, 0, t, p);
      ObjectSetInteger(0, name, OBJPROP_FONTSIZE, 7);
      ObjectSetInteger(0, name, OBJPROP_ANCHOR, ANCHOR_LEFT_LOWER);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
     }
   ObjectMove(0, name, 0, t, p);
   ObjectSetString(0, name, OBJPROP_TEXT, txt);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
  }

color Darker(color c)
  {
   int v = (int)c;
   int r = v & 0xFF, g = (v >> 8) & 0xFF, b = (v >> 16) & 0xFF;
   return (color)(((int)(b * 0.55) << 16) | ((int)(g * 0.55) << 8) | (int)(r * 0.55));
  }

void Redraw()
  {
   string keep[];
   int    nk = 0;
   datetime liveRight = TimeCurrent() + (datetime)(InpExtend * PeriodSeconds(_Period));

   // newest first, so the per-type limit keeps the most recent zones
   int cntLive[4] = {0, 0, 0, 0};
   int cntDead[4] = {0, 0, 0, 0};
   for(int k = ArraySize(Z) - 1; k >= 0; k--)
     {
      if(!Shown(Z[k])) continue;
      int type = (Z[k].ob ? 2 : 0) + (Z[k].bull ? 0 : 1);
      bool live = (Z[k].tDead == 0);
      if(live)  { if(cntLive[type] >= InpMaxZones) continue; cntLive[type]++; }
      else      { if(!InpKeepOld || cntDead[type] >= InpMaxZones) continue; cntDead[type]++; }

      color base = Z[k].ob ? (Z[k].bull ? InpColBullO : InpColBearO) : (Z[k].bull ? InpColBullF : InpColBearF);
      color clr  = live ? base : C'200,200,200';
      datetime right = live ? liveRight : Z[k].tDead;
      string nm = ZoneName(Z[k]);

      DrawRect(nm, Z[k].t1, Z[k].top, right, Z[k].bot, clr);
      ArrayResize(keep, nk + 1); keep[nk++] = nm;

      if(!Z[k].ob && InpShowMid)
        {
         DrawLine(nm + "_M", Z[k].t1, right, (Z[k].top + Z[k].bot) / 2.0, Darker(clr));
         ArrayResize(keep, nk + 1); keep[nk++] = nm + "_M";
        }
      if(InpShowText)
        {
         string txt = g_tag + (Z[k].ob ? " OB " : " FVG ") + (Z[k].bull ? "bull" : "bear");
         DrawText(nm + "_T", Z[k].t1, Z[k].top, txt, Darker(clr));
         ArrayResize(keep, nk + 1); keep[nk++] = nm + "_T";
        }
     }

   // remove objects for zones that are no longer shown
   for(int i = ObjectsTotal(0, 0, -1) - 1; i >= 0; i--)
     {
      string nm = ObjectName(0, i, 0, -1);
      if(StringFind(nm, PREFIX) != 0) continue;
      bool found = false;
      for(int j = 0; j < nk; j++)
         if(keep[j] == nm) { found = true; break; }
      if(!found) ObjectDelete(0, nm);
     }
   ChartRedraw();
  }

void AlertNew(datetime lastDone)
  {
   if(g_firstRun || lastDone == g_lastAlert)
     {
      g_lastAlert = lastDone;
      return;
     }
   g_lastAlert = lastDone;
   if(!InpAlerts && !InpPush) return;
   for(int k = 0; k < ArraySize(Z); k++)
     {
      if(Z[k].t3 != lastDone || !Shown(Z[k])) continue;
      string msg = StringFormat("%s %s: new %s %s %s  %s - %s", _Symbol, g_tag, Z[k].bull ? "bullish" : "bearish",
                                Z[k].ob ? "order block" : "FVG", Z[k].ob ? "" : StringFormat("(50%% %s)", DoubleToString((Z[k].top + Z[k].bot) / 2.0, _Digits)),
                                DoubleToString(Z[k].bot, _Digits), DoubleToString(Z[k].top, _Digits));
      if(InpAlerts) Alert(msg);
      if(InpPush)   SendNotification(msg);
     }
  }

//+------------------------------------------------------------------+
int OnInit()
  {
   g_etf = (InpZoneTF == PERIOD_CURRENT) ? (ENUM_TIMEFRAMES)_Period : InpZoneTF;
   if(PeriodSeconds(g_etf) < PeriodSeconds((ENUM_TIMEFRAMES)_Period))
      Print("Note: zone timeframe is lower than the chart timeframe; zones may look crowded.");
   g_tag = StringSubstr(EnumToString(g_etf), 7);
   IndicatorSetString(INDICATOR_SHORTNAME, "ICT FVG/OB " + g_tag);
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   ObjectsDeleteAll(0, PREFIX);
   ChartRedraw();
  }

int OnCalculate(const int rates_total, const int prev_calculated, const datetime &time[],
                const double &open[], const double &high[], const double &low[], const double &close[],
                const long &tick_volume[], const long &volume[], const int &spread[])
  {
   // run on every new chart bar, otherwise at most once per second
   datetime bar = iTime(_Symbol, _Period, 0);
   uint now = GetTickCount();
   if(bar == g_lastBar && now - g_lastRun < 1000 && prev_calculated > 0)
      return rates_total;

   datetime lastDone = 0;
   if(!Compute(lastDone))
      return prev_calculated;      // zone-TF history not ready yet, retry next tick

   g_lastBar = bar;
   g_lastRun = now;
   Redraw();
   AlertNew(lastDone);
   g_firstRun = false;
   return rates_total;
  }
//+------------------------------------------------------------------+
