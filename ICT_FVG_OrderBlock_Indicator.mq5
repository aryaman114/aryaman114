//+------------------------------------------------------------------+
//|                                ICT_FVG_OrderBlock_Indicator.mq5   |
//|  Marks liquidity sweeps + MSS (chart timeframe) and fair value    |
//|  gaps + order blocks (zone timeframe), using the same definitions |
//|  as ICT_Sweep_MSS_FVG_EA:                                         |
//|   Sweep (buy) : trade below last swing low, close back above      |
//|   MSS   (buy) : close above the swing high that began the sweep   |
//|   Bullish FVG : low[candle 3] > high[candle 1]                    |
//|                 strict: candle 2 closes up, above candle 1 high   |
//|   Bearish FVG : high[candle 3] < low[candle 1]                    |
//|                 strict: candle 2 closes down, below candle 1 low  |
//|   Bullish OB  : the candle BELOW the bullish FVG (FVG candle 1)   |
//|   Bearish OB  : the candle ABOVE the bearish FVG (FVG candle 1)   |
//|   (options: swing-origin OB, or last opposite candle before FVG)  |
//|  Zones are detected on the CHART timeframe by default (5m chart = |
//|  5m zones only); optionally on a fixed zone timeframe, and        |
//|  extend right until mitigated / invalidated.                      |
//|  Dashed line inside each FVG = 50% midpoint (EA entry level).     |
//|  By default only the first 2 FVGs (+ OBs) of each swing leg show. |
//|  Extended lines at FVG / OB edges (+ OB 50%) with price tags,     |
//|  running until mitigation, end of day or end of week.             |
//+------------------------------------------------------------------+
#property copyright   "ICT Sweep-MSS-FVG"
#property version     "1.00"
#property description "Marks ICT liquidity sweeps and MSS (chart timeframe), plus fair value gaps (with 50% line) and order blocks from the chart timeframe (or a fixed timeframe)."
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

enum ENUM_OB_RULE
  {
   OB_CANDLE1 = 0,  // Candle below / above FVG
   OB_ORIGIN  = 1,  // Swing origin (ICT)
   OB_LAST    = 2   // Last opposite candle before FVG
  };

enum ENUM_LEG_MODE
  {
   LEG_FIRST_LAST = 0,  // First and last
   LEG_FIRST_N    = 1,  // First N
   LEG_ALL        = 2   // All
  };

enum ENUM_EXT_UNTIL
  {
   EXT_MITIGATION = 0,   // Mitigation (right edge)
   EXT_DAY        = 1,   // End of day
   EXT_WEEK       = 2    // End of week
  };

input group "Timeframe"
input bool            InpUseChartTF = true;      // FVG / OB from the chart timeframe only (5m chart = 5m zones)
input ENUM_TIMEFRAMES InpZoneTF  = PERIOD_M15;   // Fixed zone timeframe (when the option above is off)
input int             InpBars    = 500;          // Zone-TF candles to scan

input group "Fair value gaps"
input bool         InpShowBullF = true;               // Bullish FVG
input color        InpColBullF  = C'170,225,205';     // Bullish FVG colour
input bool         InpShowBearF = true;               // Bearish FVG
input color        InpColBearF  = C'245,190,190';     // Bearish FVG colour
input bool         InpShowMid   = true;               // Show 50% line (entry level)
input double       InpMinFvg    = 0.0;                // Min FVG size (price units)
input bool         InpFvgStrict = true;               // Strict FVG: candle 2 = displacement candle
input ENUM_FVG_MIT InpFvgMit    = FVG_FULL;           // FVG is mitigated when price...

input group "Order blocks"
input bool        InpShowBullO = true;                // Bullish OB
input color       InpColBullO  = C'180,205,250';      // Bullish OB colour
input bool        InpShowBearO = true;                // Bearish OB
input color       InpColBearO  = C'250,215,160';      // Bearish OB colour
input ENUM_OB_RULE InpObRule   = OB_CANDLE1;          // Order block rule
input int         InpObLook    = 20;                  // OB search (candles back from FVG)
input ENUM_OB_MIT InpObMit     = OB_CLOSE;            // OB is invalidated when price...

input group "Liquidity sweep + MSS (chart timeframe)"
input bool            InpShowSweep   = false;           // Mark liquidity sweeps
input bool            InpShowMss     = false;           // Mark market structure shifts (MSS)
input bool            InpShowSwings  = false;           // Mark swing highs / lows (resting liquidity)
input int             InpSwingLen    = 3;               // Swing strength (bars each side)
input bool            InpNeedReclaim = true;            // Sweep candle must close back inside the level
input int             InpMaxToMss    = 30;              // Max bars from sweep to MSS
input int             InpStructBars  = 1500;            // Chart bars to scan
input bool            InpUseBias     = false;           // Only mark in the HTF bias direction
input ENUM_TIMEFRAMES InpBiasTF      = PERIOD_H4;       // Bias timeframe
input int             InpBiasLen     = 3;               // Bias swing strength
input color           InpColSweep    = clrGoldenrod;    // Sweep colour
input color           InpColMssUp    = clrSeaGreen;     // Bullish MSS colour
input color           InpColMssDn    = clrCrimson;      // Bearish MSS colour

input group "Swing legs"
input ENUM_LEG_MODE InpLegMode = LEG_FIRST_LAST;   // FVGs + OBs shown per swing leg
input int   InpLegN    = 2;         // N (only for "First N")
input int   InpLegLen  = 3;         // Leg swing strength (zone-TF bars each side)

input group "Extended lines"
input bool            InpExtOn      = true;          // Extend lines from FVG / OB top and bottom
input ENUM_EXT_UNTIL  InpExtUntil   = EXT_MITIGATION; // Extend lines until
input bool            InpExtBoxes   = true;          // Zone boxes also stop at end of day / week
input bool            InpExtObMid   = true;          // OB 50% line (mean threshold)
input bool            InpExtKeep    = false;         // Keep lines after mitigation (grey dotted S/R levels)
input ENUM_LINE_STYLE InpExtStyle   = STYLE_SOLID;   // Line style
input int             InpExtWidth   = 1;             // Line width
input bool            InpExtPrice   = true;          // Price labels on the right
input int             InpExtKeepMax = 20;            // Max kept lines after mitigation

input group "Display & alerts"
input int   InpMaxZones  = 8;       // Max active zones per type
input bool  InpKeepOld   = false;   // Keep mitigated zones (grey)
input bool  InpShowText  = true;    // Show zone labels
input int   InpExtend    = 10;      // Extend live zones N chart bars to the right
input bool  InpAlerts    = false;   // Popup alert on new sweep / MSS / FVG / OB
input bool  InpPush      = false;   // Push notification on new sweep / MSS / FVG / OB

struct Zone
  {
   bool     bull;
   bool     ob;
   double   top;
   double   bot;
   datetime t1;      // left edge (FVG candle 1 / OB candle)
   datetime t3;      // candle that completed the pattern (zone exists after it)
   datetime tDead;   // time it was mitigated, 0 = still live
   int      rank;    // FVG number within its swing leg (1 = first), 0 = not ranked
   int      leg;     // swing-leg id (per side)
   bool     hide;    // "First and last": hidden because a newer FVG of the same leg exists
  };

Zone            Z[];
ENUM_TIMEFRAMES g_etf;
string          g_tag;
uint            g_lastRun   = 0;
datetime        g_lastBar   = 0;
datetime        g_lastAlert = 0;
bool            g_firstRun  = true;
const string    PREFIX = "ICTZONE_";

//--- sweep / MSS structure (chart timeframe)
struct SEvt
  {
   bool     bull;
   int      kind;    // 0 = sweep, 1 = MSS, 2 = swing point
   double   level;   // swept level / MSS level / swing price
   double   px;      // label price (sweep extreme)
   datetime t0;      // swing that was swept / broken
   datetime t1;      // sweep / MSS candle
  };

struct SSide
  {
   int      st;      // 0 idle, 1 swept (waiting for MSS)
   int      sweepI;
   double   mssLvl;
   int      mssLvlI;
   int      usedI;
  };

SEvt            EV[];
datetime        g_bT[];
int             g_bDir[];
int             g_bN            = 0;
datetime        g_structLast    = 0;
datetime        g_structAlerted = 0;
bool            g_structFirst   = true;
const string    SPREFIX = "ICTSTR_";

//+------------------------------------------------------------------+
void AddZone(bool bull, bool ob, double top, double bot, datetime t1, datetime t3, int rank = 0, int leg = 0)
  {
   int n = ArraySize(Z);
   ArrayResize(Z, n + 1);
   Z[n].bull = bull; Z[n].ob = ob; Z[n].top = top; Z[n].bot = bot;
   Z[n].t1 = t1; Z[n].t3 = t3; Z[n].tDead = 0; Z[n].rank = rank;
   Z[n].leg = leg; Z[n].hide = false;
  }

// "First and last": hide every ranked zone that is neither rank 1 nor the highest rank of its leg
void HideMiddle()
  {
   int n = ArraySize(Z);
   for(int a = 0; a < n; a++)
     {
      if(Z[a].rank < 2) continue;
      for(int b = 0; b < n; b++)
         if(Z[b].bull == Z[a].bull && Z[b].leg == Z[a].leg && Z[b].rank > Z[a].rank)
           {
            Z[a].hide = true;
            break;
           }
     }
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
   if(z.hide) return false;
   if(z.ob) return z.bull ? InpShowBullO : InpShowBearO;
   return z.bull ? InpShowBullF : InpShowBearF;
  }

//+------------------------------------------------------------------+
//| Rebuild all zones from zone-TF history                            |
//+------------------------------------------------------------------+
//+------------------------------------------------------------------+
//| FVG with candle 3 at index c (oldest-first array).               |
//| Bullish: low3 > high1; strict: candle 2 closes up, above high1.   |
//| Bearish: high3 < low1; strict: candle 2 closes down, below low1.  |
//+------------------------------------------------------------------+
bool BullFvg(const MqlRates &E[], int c)
  {
   if(c < 2) return false;
   if(!(E[c].low > E[c - 2].high && E[c].low - E[c - 2].high >= InpMinFvg)) return false;
   return !InpFvgStrict || (E[c - 1].close > E[c - 1].open && E[c - 1].close > E[c - 2].high);
  }

bool BearFvg(const MqlRates &E[], int c)
  {
   if(c < 2) return false;
   if(!(E[c].high < E[c - 2].low && E[c - 2].low - E[c].high >= InpMinFvg)) return false;
   return !InpFvgStrict || (E[c - 1].close < E[c - 1].open && E[c - 1].close < E[c - 2].low);
  }

bool Compute(datetime &lastDone)
  {
   MqlRates E[];
   ArraySetAsSeries(E, false);                                  // oldest first, last = forming candle
   int n = CopyRates(_Symbol, g_etf, 0, InpBars, E);
   if(n < 10) return false;
   lastDone = E[n - 2].time;

   ArrayResize(Z, 0);
   datetime lastBObT = 0, lastSObT = 0;

   // swing-leg anchors: up-leg origin = lowest low since the last confirmed swing high,
   // down-leg origin = highest high since the last confirmed swing low
   int    L = InpLegLen;
   double bAncLow  = 0, sAncHigh = 0;
   int    bAncI = -1, sAncI = -1, bCount = 0, sCount = 0;
   int    bLeg = 0, sLeg = 0;                                   // swing-leg ids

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

      //--- swing-leg anchors (completed candles only)
      int  p = i - L;
      bool pivH = false, pivL = false;
      if(p - L >= 0)
        {
         pivH = true; pivL = true;
         for(int k = 1; k <= L; k++)
           {
            if(E[p - k].high >= E[p].high) pivH = false;
            if(E[p + k].high >  E[p].high) pivH = false;
            if(E[p - k].low  <= E[p].low)  pivL = false;
            if(E[p + k].low  <  E[p].low)  pivL = false;
           }
        }
      if(pivH)
        {
         // new swing high confirmed: next up-leg starts at the lowest low after it
         int lk = i;
         for(int k = i - 1; k >= p + 1; k--)
            if(E[k].low < E[lk].low) lk = k;
         bAncLow = E[lk].low; bAncI = lk; bCount = 0; bLeg++;
         for(int c = lk + 2; c <= i - 1; c++)
            if(BullFvg(E, c)) bCount++;
        }
      else if(bAncI < 0 || E[i].low < bAncLow)
        { bAncLow = E[i].low; bAncI = i; bCount = 0; bLeg++; }

      if(pivL)
        {
         int hk = i;
         for(int k = i - 1; k >= p + 1; k--)
            if(E[k].high > E[hk].high) hk = k;
         sAncHigh = E[hk].high; sAncI = hk; sCount = 0; sLeg++;
         for(int c = hk + 2; c <= i - 1; c++)
            if(BearFvg(E, c)) sCount++;
        }
      else if(sAncI < 0 || E[i].high > sAncHigh)
        { sAncHigh = E[i].high; sAncI = i; sCount = 0; sLeg++; }

      bool bullFvg = BullFvg(E, i);
      bool bearFvg = BearFvg(E, i);
      int  bRank = 0, sRank = 0;
      if(bullFvg && bAncI >= 0 && i - 2 >= bAncI) { bCount++; bRank = bCount; }
      if(bearFvg && sAncI >= 0 && i - 2 >= sAncI) { sCount++; sRank = sCount; }
      bool bOK = InpLegMode == LEG_ALL || (bRank >= 1 && (InpLegMode == LEG_FIRST_LAST || bRank <= InpLegN));
      bool sOK = InpLegMode == LEG_ALL || (sRank >= 1 && (InpLegMode == LEG_FIRST_LAST || sRank <= InpLegN));

      // bullish FVG (+ OB)
      if(bullFvg && bOK)
        {
         AddZone(true, false, E[i].low, E[i - 2].high, E[i - 2].time, E[i].time, bRank, bLeg);
         int    ob = -1;
         double obH = 0, obL = 0;
         if(InpObRule == OB_CANDLE1)
           {
            // OB = the candle below the bullish FVG (FVG candle 1)
            ob = i - 2; obH = E[ob].high; obL = E[ob].low;
           }
         else if(InpObRule == OB_ORIGIN && bRank >= 1 && i - bAncI <= 2 + InpObLook)
           {
            // swing-origin OB: the swing-low candle if it closed down, else the down-close candle just before it,
            // stretched to the swing low so it covers the sweep wick
            int o = bAncI;
            ob = o;
            if(!(E[o].close < E[o].open))
               for(int j = o - 1; j >= 0 && j >= o - 3; j--)
                  if(E[j].close < E[j].open) { ob = j; break; }
            obH = E[ob].high; obL = MathMin(E[ob].low, E[o].low);
           }
         else
            for(int j = i - 2; j >= 0 && j >= i - 2 - InpObLook; j--)
               if(E[j].close < E[j].open) { ob = j; obH = E[j].high; obL = E[j].low; break; }
         if(ob >= 0 && E[ob].time != lastBObT)
           {
            AddZone(true, true, obH, obL, E[ob].time, E[i].time, bRank, bLeg);
            lastBObT = E[ob].time;
           }
        }
      // bearish FVG (+ OB)
      if(bearFvg && sOK)
        {
         AddZone(false, false, E[i - 2].low, E[i].high, E[i - 2].time, E[i].time, sRank, sLeg);
         int    ob = -1;
         double obH = 0, obL = 0;
         if(InpObRule == OB_CANDLE1)
           {
            // OB = the candle above the bearish FVG (FVG candle 1)
            ob = i - 2; obH = E[ob].high; obL = E[ob].low;
           }
         else if(InpObRule == OB_ORIGIN && sRank >= 1 && i - sAncI <= 2 + InpObLook)
           {
            // swing-origin OB: the swing-high candle if it closed up, else the up-close candle just before it,
            // stretched to the swing high so it covers the sweep wick
            int o = sAncI;
            ob = o;
            if(!(E[o].close > E[o].open))
               for(int j = o - 1; j >= 0 && j >= o - 3; j--)
                  if(E[j].close > E[j].open) { ob = j; break; }
            obH = MathMax(E[ob].high, E[o].high); obL = E[ob].low;
           }
         else
            for(int j = i - 2; j >= 0 && j >= i - 2 - InpObLook; j--)
               if(E[j].close > E[j].open) { ob = j; obH = E[j].high; obL = E[j].low; break; }
         if(ob >= 0 && E[ob].time != lastSObT)
           {
            AddZone(false, true, obH, obL, E[ob].time, E[i].time, sRank, sLeg);
            lastSObT = E[ob].time;
           }
        }
     }
   if(InpLegMode == LEG_FIRST_LAST) HideMiddle();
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

// horizontal level line; ray = extends to the right edge of the chart
void ExtLine(const string name, datetime t1, datetime t2, double p, color clr, ENUM_LINE_STYLE style, int width, bool ray)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_TREND, 0, t1, p, t2, p);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
      ObjectSetInteger(0, name, OBJPROP_BACK, true);
     }
   ObjectMove(0, name, 0, t1, p);
   ObjectMove(0, name, 1, t2, p);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_STYLE, style);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, width);
   ObjectSetInteger(0, name, OBJPROP_RAY_RIGHT, ray);
  }

datetime TMin(datetime a, datetime b) { return a < b ? a : b; }

// end of the broker day / week that contains t (0 = lines run until mitigation)
datetime PeriodEnd(datetime t)
  {
   if(InpExtUntil == EXT_MITIGATION) return 0;
   ENUM_TIMEFRAMES tf  = (InpExtUntil == EXT_DAY) ? PERIOD_D1 : PERIOD_W1;
   int             len = (InpExtUntil == EXT_DAY) ? 86400 : 7 * 86400;
   int      sh = iBarShift(_Symbol, tf, t, false);
   datetime st = sh >= 0 ? iTime(_Symbol, tf, sh) : 0;
   if(st == 0 || st > t)
      st = (InpExtUntil == EXT_DAY) ? t - (t % 86400) : t - ((t - 259200) % (7 * 86400));   // fallback: midnight / Sunday 00:00
   return st + len;
  }

// price tag at the right of a level
void PriceTag(const string name, datetime t, double p, color clr)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_ARROW_RIGHT_PRICE, 0, t, p);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
     }
   ObjectMove(0, name, 0, t, p);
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
   int keptLines  = 0;
   for(int k = ArraySize(Z) - 1; k >= 0; k--)
     {
      if(!Shown(Z[k])) continue;
      int  type = (Z[k].ob ? 2 : 0) + (Z[k].bull ? 0 : 1);
      bool live = (Z[k].tDead == 0);
      bool drawBox, drawExt;
      if(live)
        {
         if(cntLive[type] >= InpMaxZones) continue;
         cntLive[type]++;
         drawBox = true;
         drawExt = InpExtOn;
        }
      else
        {
         drawBox = InpKeepOld && cntDead[type] < InpMaxZones;
         if(drawBox) cntDead[type]++;
         int nLines = (Z[k].ob && InpExtObMid) ? 3 : 2;
         bool keepLines = InpExtOn && InpExtKeep && keptLines + nLines <= InpExtKeepMax;
         if(keepLines) keptLines += nLines;
         drawExt = InpExtOn && (keepLines || drawBox);
         if(!drawBox && !drawExt) continue;
        }

      color base = Z[k].ob ? (Z[k].bull ? InpColBullO : InpColBearO) : (Z[k].bull ? InpColBullF : InpColBearF);
      color clr  = live ? base : C'200,200,200';
      datetime endT   = PeriodEnd(Z[k].t3);              // end of day / week (0 = until mitigation)
      bool     fixed  = endT > 0;
      bool     boxFix = fixed && InpExtBoxes;
      datetime right  = live ? (boxFix ? endT : liveRight) : (boxFix ? TMin(Z[k].tDead, endT) : Z[k].tDead);
      string nm = ZoneName(Z[k]);
      double mid = (Z[k].top + Z[k].bot) / 2.0;

      if(drawBox)
        {
         DrawRect(nm, Z[k].t1, Z[k].top, right, Z[k].bot, clr);
         ArrayResize(keep, nk + 1); keep[nk++] = nm;

         if(!Z[k].ob && InpShowMid)
           {
            DrawLine(nm + "_M", Z[k].t1, right, mid, Darker(clr));
            ArrayResize(keep, nk + 1); keep[nk++] = nm + "_M";
           }
         if(InpShowText)
           {
            string txt = g_tag + (Z[k].ob ? " OB " : " FVG ") + (Z[k].bull ? "bull" : "bear") +
                         (InpLegMode == LEG_ALL || Z[k].rank <= 0 ? "" :
                          InpLegMode == LEG_FIRST_LAST ? (Z[k].rank == 1 ? " first" : " last") :
                          " #" + IntegerToString(Z[k].rank));
            DrawText(nm + "_T", Z[k].t1, Z[k].top, txt, Darker(clr));
            ArrayResize(keep, nk + 1); keep[nk++] = nm + "_T";
           }
        }

      //--- extended edge lines (top, bottom, OB 50%) + price tags
      if(drawExt)
        {
         double lv[3];
         int    nl = 0;
         lv[nl++] = Z[k].top;
         lv[nl++] = Z[k].bot;
         if(Z[k].ob && InpExtObMid) lv[nl++] = mid;

         bool  kept   = !live && InpExtKeep;                 // kept after mitigation: grey dotted ray
         color lclr   = live ? Darker(base) : C'160,160,160';
         ENUM_LINE_STYLE st = kept ? STYLE_DOT : (live ? InpExtStyle : STYLE_SOLID);
         bool  ray    = !fixed && (live || kept);
         datetime t2;
         if(fixed) t2 = (live || kept) ? endT : TMin(Z[k].tDead, endT);
         else      t2 = live ? liveRight : (kept ? Z[k].tDead + PeriodSeconds(_Period) : Z[k].tDead);

         for(int q = 0; q < nl; q++)
           {
            string ln = nm + "_X" + IntegerToString(q);
            ExtLine(ln, Z[k].t1, t2, lv[q], lclr, st, InpExtWidth, ray);
            ArrayResize(keep, nk + 1); keep[nk++] = ln;
           }
         if(live && InpExtPrice)
           {
            if(!Z[k].ob && InpShowMid) lv[nl++] = mid;
            for(int q = 0; q < nl; q++)
              {
               string pn = nm + "_P" + IntegerToString(q);
               PriceTag(pn, fixed ? endT : liveRight, lv[q], lclr);
               ArrayResize(keep, nk + 1); keep[nk++] = pn;
              }
           }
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
//| HTF bias history: g_bDir[i] = bias after HTF bar i closed          |
//+------------------------------------------------------------------+
bool BuildBias()
  {
   MqlRates h[];
   ArraySetAsSeries(h, false);
   int n = CopyRates(_Symbol, InpBiasTF, 0, 2000, h);
   int L = InpBiasLen;
   if(n < 2 * L + 2) return false;
   ArrayResize(g_bT, n);
   ArrayResize(g_bDir, n);
   double hi = 0, lo = 0;
   int dir = 0;
   for(int i = 0; i < n; i++)
     {
      g_bT[i] = h[i].time;
      if(i >= 2 * L)
        {
         int j = i - L;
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
        }
      if(hi > 0 && h[i].close > hi) { dir = 1;  hi = 0; }
      if(lo > 0 && h[i].close < lo) { dir = -1; lo = 0; }
      g_bDir[i] = dir;
     }
   g_bN = n;
   return true;
  }

// bias in force during chart bar t = bias after the last COMPLETED HTF bar (no lookahead)
int BiasAt(datetime t, int &ptr)
  {
   while(ptr + 1 < g_bN && g_bT[ptr + 1] <= t) ptr++;
   if(g_bN == 0 || g_bT[ptr] > t || ptr == 0) return 0;
   return g_bDir[ptr - 1];
  }

void AddEvt(bool bull, int kind, double level, double px, datetime t0, datetime t1)
  {
   int n = ArraySize(EV);
   ArrayResize(EV, n + 1);
   EV[n].bull = bull; EV[n].kind = kind; EV[n].level = level;
   EV[n].px = px; EV[n].t0 = t0; EV[n].t1 = t1;
  }

// one side of the sweep -> MSS state machine (dir = +1 buy, -1 sell) on completed bar i
void StepSide(SSide &st, int dir, const MqlRates &C[], int i, double level, int levelI, double opp, int oppI, int bias)
  {
   bool ok = !InpUseBias || bias == dir;
   if(st.st == 0 && ok && levelI >= 0 && oppI >= 0 && levelI != st.usedI)
     {
      bool swept     = dir > 0 ? C[i].low < level   : C[i].high > level;
      bool reclaimed = dir > 0 ? C[i].close > level : C[i].close < level;
      if(swept && (!InpNeedReclaim || reclaimed))
        {
         st.st      = 1;
         st.sweepI  = i;
         st.mssLvl  = opp;
         st.mssLvlI = oppI;
         st.usedI   = levelI;
         AddEvt(dir > 0, 0, level, dir > 0 ? C[i].low : C[i].high, C[levelI].time, C[i].time);
        }
     }
   if(st.st == 1 && i > st.sweepI)
     {
      if(i - st.sweepI > InpMaxToMss)
         st.st = 0;
      else if(dir > 0 ? C[i].close > st.mssLvl : C[i].close < st.mssLvl)
        {
         AddEvt(dir > 0, 1, st.mssLvl, st.mssLvl, C[st.mssLvlI].time, C[i].time);
         st.st = 0;
        }
     }
  }

// Rebuild sweeps / MSS from chart history (completed bars only)
bool BuildStructure()
  {
   MqlRates C[];
   ArraySetAsSeries(C, false);
   int n = CopyRates(_Symbol, _Period, 0, InpStructBars, C);
   int L = InpSwingLen;
   if(n < 4 * L + 10) return false;
   if(InpUseBias && !BuildBias()) return false;

   ArrayResize(EV, 0);
   double swH = 0, swL = 0;
   int    swHI = -1, swLI = -1;
   SSide  b, s;
   ZeroMemory(b); ZeroMemory(s);
   b.usedI = -1; s.usedI = -1;
   int ptr = 0;

   for(int i = 0; i < n - 1; i++)
     {
      int bias = InpUseBias ? BiasAt(C[i].time, ptr) : 0;
      int p = i - L;                                   // pivot candidate confirmed on bar i
      if(p - L >= 0)
        {
         bool isH = true, isL = true;
         for(int k = 1; k <= L; k++)
           {
            if(C[p - k].high >= C[p].high) isH = false;
            if(C[p + k].high >  C[p].high) isH = false;
            if(C[p - k].low  <= C[p].low)  isL = false;
            if(C[p + k].low  <  C[p].low)  isL = false;
           }
         if(isH)
           {
            swH = C[p].high; swHI = p;
            AddEvt(false, 2, swH, swH, C[p].time, C[p].time);
            if(b.st == 1 && p < b.sweepI && p > b.mssLvlI) { b.mssLvl = swH; b.mssLvlI = p; }
           }
         if(isL)
           {
            swL = C[p].low; swLI = p;
            AddEvt(true, 2, swL, swL, C[p].time, C[p].time);
            if(s.st == 1 && p < s.sweepI && p > s.mssLvlI) { s.mssLvl = swL; s.mssLvlI = p; }
           }
        }
      StepSide(b,  1, C, i, swL, swLI, swH, swHI, bias);
      StepSide(s, -1, C, i, swH, swHI, swL, swLI, bias);
     }
   g_structLast = C[n - 2].time;
   return true;
  }

void SLine(const string name, datetime t0, datetime t1, double p, color clr, ENUM_LINE_STYLE style, int width)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_TREND, 0, t0, p, t1, p);
      ObjectSetInteger(0, name, OBJPROP_RAY_RIGHT, false);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
     }
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_STYLE, style);
   ObjectSetInteger(0, name, OBJPROP_WIDTH, width);
  }

void SText(const string name, datetime t, double p, const string txt, color clr, ENUM_ANCHOR_POINT anchor, int size)
  {
   if(ObjectFind(0, name) < 0)
     {
      ObjectCreate(0, name, OBJ_TEXT, 0, t, p);
      ObjectSetInteger(0, name, OBJPROP_SELECTABLE, false);
      ObjectSetInteger(0, name, OBJPROP_HIDDEN, true);
     }
   ObjectSetString(0, name, OBJPROP_TEXT, txt);
   ObjectSetInteger(0, name, OBJPROP_COLOR, clr);
   ObjectSetInteger(0, name, OBJPROP_ANCHOR, anchor);
   ObjectSetInteger(0, name, OBJPROP_FONTSIZE, size);
  }

void DrawStructure()
  {
   string keep[];
   int    nk = 0;
   for(int k = 0; k < ArraySize(EV); k++)
     {
      string nm = SPREFIX + IntegerToString(EV[k].kind) + (EV[k].bull ? "B" : "S") + "_" +
                  IntegerToString((long)EV[k].t0) + "_" + IntegerToString((long)EV[k].t1);
      if(EV[k].kind == 0 && InpShowSweep)
        {
         SLine(nm + "_L", EV[k].t0, EV[k].t1, EV[k].level, InpColSweep, STYLE_DASH, 1);
         SText(nm + "_T", EV[k].t1, EV[k].px, EV[k].bull ? "SSL sweep" : "BSL sweep", InpColSweep,
               EV[k].bull ? ANCHOR_UPPER : ANCHOR_LOWER, 7);
        }
      else if(EV[k].kind == 1 && InpShowMss)
        {
         color c = EV[k].bull ? InpColMssUp : InpColMssDn;
         SLine(nm + "_L", EV[k].t0, EV[k].t1, EV[k].level, c, STYLE_SOLID, 2);
         SText(nm + "_T", EV[k].t1, EV[k].level, EV[k].bull ? "MSS " + ShortToString(0x25B2) : "MSS " + ShortToString(0x25BC), c,
               EV[k].bull ? ANCHOR_LEFT_LOWER : ANCHOR_LEFT_UPPER, 8);
        }
      else if(EV[k].kind == 2 && InpShowSwings)
        {
         SText(nm + "_T", EV[k].t0, EV[k].level, EV[k].bull ? ShortToString(0x25B2) : ShortToString(0x25BC), clrGray,
               EV[k].bull ? ANCHOR_UPPER : ANCHOR_LOWER, 7);
        }
      else
         continue;
      ArrayResize(keep, nk + 2);
      keep[nk++] = nm + "_L";
      keep[nk++] = nm + "_T";
     }

   for(int i = ObjectsTotal(0, 0, -1) - 1; i >= 0; i--)
     {
      string nm = ObjectName(0, i, 0, -1);
      if(StringFind(nm, SPREFIX) != 0) continue;
      bool found = false;
      for(int j = 0; j < nk; j++)
         if(keep[j] == nm) { found = true; break; }
      if(!found) ObjectDelete(0, nm);
     }
  }

void AlertStructure()
  {
   if(g_structFirst || g_structLast == g_structAlerted)
     {
      g_structAlerted = g_structLast;
      g_structFirst   = false;
      return;
     }
   g_structAlerted = g_structLast;
   if(!InpAlerts && !InpPush) return;
   for(int k = 0; k < ArraySize(EV); k++)
     {
      if(EV[k].t1 != g_structLast || EV[k].kind == 2) continue;
      if(EV[k].kind == 0 && !InpShowSweep) continue;
      if(EV[k].kind == 1 && !InpShowMss) continue;
      string msg = EV[k].kind == 0
                   ? StringFormat("%s: %s liquidity swept at %s", _Symbol, EV[k].bull ? "sell-side" : "buy-side", DoubleToString(EV[k].level, _Digits))
                   : StringFormat("%s: %s MSS, close beyond %s", _Symbol, EV[k].bull ? "bullish" : "bearish", DoubleToString(EV[k].level, _Digits));
      if(InpAlerts) Alert(msg);
      if(InpPush)   SendNotification(msg);
     }
  }

//+------------------------------------------------------------------+
int OnInit()
  {
   g_etf = (InpUseChartTF || InpZoneTF == PERIOD_CURRENT) ? (ENUM_TIMEFRAMES)_Period : InpZoneTF;
   if(PeriodSeconds(g_etf) < PeriodSeconds((ENUM_TIMEFRAMES)_Period))
      Print("Note: zone timeframe is lower than the chart timeframe; zones may look crowded.");
   g_tag = StringSubstr(EnumToString(g_etf), 7);
   IndicatorSetString(INDICATOR_SHORTNAME, "ICT FVG/OB " + g_tag);
   return INIT_SUCCEEDED;
  }

void OnDeinit(const int reason)
  {
   ObjectsDeleteAll(0, PREFIX);
   ObjectsDeleteAll(0, SPREFIX);
   ChartRedraw();
  }

int OnCalculate(const int rates_total, const int prev_calculated, const datetime &time[],
                const double &open[], const double &high[], const double &low[], const double &close[],
                const long &tick_volume[], const long &volume[], const int &spread[])
  {
   // run on every new chart bar, otherwise at most once per second
   datetime bar = iTime(_Symbol, _Period, 0);
   uint now = GetTickCount();

   // sweeps / MSS only change when a chart bar completes
   if(bar != g_lastBar || prev_calculated == 0)
      if(BuildStructure())
        {
         DrawStructure();
         AlertStructure();
        }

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
