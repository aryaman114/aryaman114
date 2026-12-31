//+------------------------------------------------------------------+
//|                                                   MgcIctBias.mq5 |
//|  ICT market-structure strategy for gold, MetaTrader 5            |
//|  Port of the NinjaTrader 8 strategy MgcIctBias.cs                |
//+------------------------------------------------------------------+
//  Attach to a XAUUSD (gold) chart. The rules always use 5-minute candles, whatever period the chart shows;
//  1H and 4H candles are built from them, anchored to the 18:00 New York session open.
//
//  The trading rules, their order and their names are those of MgcIctBias.cs: 4H range, entries A to E, consolidation,
//  Monday, quiet hours, news, weekly trade. What had to change for MetaTrader and for a $50K account:
//
//  TIME       New York time comes from the clock of this PC (its UTC time, with the US summer-time rule). The Strategy
//             Tester has no PC clock: there the broker's time zone is read from gold's daily break, 17:00-18:00 New York.
//  LOT        Choose the loss per trade in $, the lot is calculated from the stop distance, spread included.
//             Or use the NinjaTrader size: 1 MGC contract = 10 ounces = 0.10 lot XAUUSD.
//  LIMITS     Maximum loss and daily loss of the account are watched on every tick, open trade included, and survive a restart.
//  SPREAD     A MetaTrader chart shows the bid. The spread is added to buy entries and to the stop and target of sells, so
//             an order triggers when the chart price reaches the level, as in NinjaTrader.
//  RESTART    Stop and target lie at the broker. After a restart the bot takes its own open trade over again.
//  NETTING    On a netting account a breaker trade (entry D, day mode) closes as a whole at TP1.
#property copyright "MgcIctBias"
#property version   "1.00"
#property description "4H range with internal liquidity, 1H FVG / BPR / breaker entries and a trend pullback entry, for gold."
#property description "Overnight mode, $50K account. Allow https://nfs.faireconomy.media under Tools > Options > Expert Advisors."

#include <Trade/Trade.mqh>

enum ENUM_LOTS
  {
   LOTS_AUTO=0,      // Automatic: lot from the loss I choose
   LOTS_NINJA=1      // Same size as NinjaTrader (whole contracts of 10 oz)
  };
enum ENUM_LOSS
  {
   LOSS_TRAILING=0,  // Trailing from the best day end (as in NinjaTrader)
   LOSS_FIXED=1      // Fixed: account size minus maximum loss
  };
enum ENUM_DAYLOSS
  {
   DAY_HIGHEST=0,    // Open trade counts, from the higher of balance and equity at day start (strictest)
   DAY_BALANCE=1,    // Open trade counts, from the balance at day start
   DAY_CLOSED=2      // Closed trades only (as in NinjaTrader)
  };
enum ENUM_CLOCK
  {
   CLOCK_PC=0,       // Clock of this PC, converted to New York
   CLOCK_BROKER=1    // Broker time zone from the two settings below
  };
enum ENUM_DST
  {
   DST_US=0,         // changes with the USA
   DST_EU=1,         // changes with Europe
   DST_NONE=2        // no summer time
  };

input group "0. Overnight (on / off)"
input bool   HoldOvernight=true;         // Hold trades overnight (off = closed every day)
input double OvernightTargetR=12.0;      // Overnight: pullback target (x risk)
input bool   FlatBeforeWeekend=false;    // Overnight: close open trade before the weekend
input bool   CloseInCpiWeek=false;       // Overnight: close open trade when a US CPI week starts
input int    DaysBeforeContract=10;      // Overnight: stop N days before the symbol expires (0 = off)

input group "1. Account and lot size"
input double AccountSize=50000;          // Account size ($)
input double MaxLoss=4000;               // Firm: maximum loss ($, 0 = off)
input ENUM_LOSS MaxLossType=LOSS_FIXED;  // Firm: how the maximum loss is measured
input double DailyLossPct=3.0;           // Firm: daily loss (% of the account size, 0 = off)
input ENUM_DAYLOSS DailyLossType=DAY_BALANCE; // Firm: how the daily loss is measured
input double SafetyMargin=100;           // Stop this many $ before a firm limit
input ENUM_LOTS LotMode=LOTS_AUTO;       // Lot size
input double RiskPerTrade=200;           // Loss per trade ($)
input double RaiseAtProfit=4000;         // Automatic lot: raise the loss after this closed profit ($, 0 = off)
input double RaisedRisk=400;             // Automatic lot: loss per trade from that profit on ($)
input double RaiseAtProfit2=8000;        // Automatic lot: second raise after this closed profit ($, 0 = off)
input double RaisedRisk2=600;            // Automatic lot: loss per trade after the second raise ($)
input double OneContractMaxRisk=900;     // NinjaTrader size: 1 contract up to this risk ($)
input double MaxLots=1.0;                // Largest lot
input int    MaxTradesPerDay=3;          // Max trades per day
input double StopAtProfit=0;             // Stop trading at total profit ($, 0 = off)
input double BreakevenAtR=1.5;           // Move stop to entry after this profit (x risk, 0 = off)
input bool   BreakevenAfterTp1=false;    // Move stop to breakeven after TP1
input bool   SpreadAdjust=true;          // Add the spread, so orders trigger at the chart price
input bool   LimitsInTester=false;       // Strategy Tester: use maximum loss and profit stop too

input group "2. Clock"
input ENUM_CLOCK ClockMode=CLOCK_PC;     // New York time comes from
input double BrokerGmt=2;                // Broker time zone in winter (hours from GMT)
input ENUM_DST BrokerDst=DST_US;         // Broker summer time

input group "3. 4H structure"
input int    SwingStrength4H=3;          // 4H swing strength (candles left and right)
input int    SwingStrength1H=3;          // 1H swing strength (candles left and right)
input bool   CleanSwings=true;           // Clean 1H swings (high, low, high, low)
input int    SideMode=2;                 // Direction: 1 = 4H trend, 2 = + outer half of the range, 3 = any

input group "4. Entries (on / off)"
input bool   TradePoi=true;              // A) Liquidity + last POI (FVG / BPR)
input bool   TradeMssFvg=false;          // B) MSS + FVG
input bool   TradeOverlap=false;         // C) Breaker + FVG overlap
input bool   TradeBreaker=true;          // D) Breaker block (day mode only)
input bool   TradePullback=true;         // E) 1H EMA pullback

input group "5. FVG / BPR / order block"
input double MinFvgAtr=0.05;             // Min FVG size (x 1H ATR)
input double EntryPct=70;                // Entry depth in FVG / BPR (%)
input bool   UseBpr=true;                // Enter from the BPR when one sits inside the FVG
input int    BprLookback=20;             // BPR look-back (1H candles)
input bool   UseImbalance=true;          // Use 1H volume imbalances as POI
input double MinImbalanceAtr=0.10;       // Min volume imbalance size (x 1H ATR)
input bool   SkipInvalidOb=true;         // Skip invalid order blocks
input bool   LastPoiOnly=true;           // Only trade the last POI of a move
input double TargetPct=50;               // Target depth in the opposite FVG / BPR (%)
input double MinRR=2;                    // Min reward : risk
input int    ZoneMaxAge=120;             // Drop a POI after N 1H candles
input double EqualTolAtr=0.20;           // Equal highs / lows: max difference (x 1H ATR)
input bool   EqualTarget=true;           // Use equal highs / lows as target
input bool   EqualGuard=true;            // Skip POI trades with untouched equal highs / lows at the stop

input group "6. Breaker"
input double BreakerTp1Fib=0.5;          // TP1 fib extension (0.5 = level -0.5)
input double BreakerTp2Fib=1.0;          // TP2 fib extension (1.0 = level -1)
input double BreakerExtFib=2.0;          // TP2 when an FVG forms in the same direction (0 = off)
input int    BreakerMaxBars=24;          // Max 1H candles from point 3 to point 4
input int    BreakerPendingBars=12;      // Cancel unfilled breaker order after N 1H candles
input bool   CancelBreakerAtTp2=true;    // Cancel limit order if TP2 is hit before the fill
input bool   BreakerMergeRun=true;       // Merge continuation candles into the breaker
input double BreakerMinBodyAtr=1.0;      // Min breaker body (x 1H ATR)
input bool   BreakerMustFail=true;       // Valid breaker only: a 1H body closed through the block
input bool   BreakerNeedFvg=true;        // Only trade a breaker that overlaps an FVG of the same move
input double BreakerStopAtr=0.5;         // Stop: room behind the breaker (x 1H ATR)

input group "7. Pullback"
input int    PullbackEma=20;             // 1H EMA length
input double PullbackStopAtr=2.5;        // Stop (x 1H ATR)
input double PullbackTargetR=3.0;        // Target in day mode (x risk)
input int    PullbackWait=4;             // Wait after a 4H break (4H candles)

input group "8. Time and market filter (New York time)"
input int    EntryStart=1800;            // Entries from (HHmm)
input int    EntryEnd=1530;              // Entries until (HHmm)
input int    PauseStart=0;               // Quiet hours 1: from (HHmm)
input int    PauseEnd=300;               // Quiet hours 1: to (same as from = off)
input int    Pause2Start=1200;           // Quiet hours 2: from (HHmm)
input int    Pause2End=1530;             // Quiet hours 2: to (same as from = off)
input bool   SkipMonday=true;            // No trades on Monday (Sunday 18:00 to Monday 17:00)
input bool   AvoidConsolidation=true;    // Avoid consolidation
input int    ChopLength=14;              // Consolidation look-back (1H candles)
input double ChopMax=55;                 // Max choppiness (lower = stricter)
input int    FlatTime=1645;              // Day mode: all trades closed by (HHmm)
input int    EarlyFlatTime=1259;         // Day mode: closed by on early-close days (0 = off)
input int    CloseMinutesBefore=2;       // Day mode: close this many minutes before
input string ExtraEarlyClose="";         // Day mode: extra early-close days, like 2027-07-02

input group "9. Weekly trade (day mode only)"
input bool   WeeklyTrade=true;           // At least one trade every week
input int    WeeklyTradeTime=1030;       // Time on the last trading day (HHmm)
input double WeeklyTradeRisk=150;        // Max risk ($)

input group "10. News (Forex Factory)"
input bool   NewsFilter=true;            // No trades around high impact USD news
input int    NewsMinutesBefore=30;       // Minutes before news
input int    NewsMinutesAfter=30;        // Minutes after news
input int    NewsCloseBefore=0;          // Close open trade before news (minutes, 0 = keep it)
input bool   SkipHolidays=true;          // No trades on US bank holidays
input bool   SkipCpiWeek=true;           // No trades in US CPI weeks
input bool   NewsNeedCalendar=true;      // No trades if the calendar cannot be loaded

input group "11. Technical"
input long   Magic=5010126;              // Number that marks the bot's own trades
input double TickSize=0.1;               // Price step of the rules (0.1 = tick of MGC)
input double ContractOz=10;              // Ounces of 1 NinjaTrader contract (MGC = 10)
input int    HistoryDays=120;            // Days of history to build the structure from
input int    MaxSlippage=30;             // Max slippage of market orders (points)

input group "12. Chart: show / hide"
input bool   ShowDrawings=true;          // Show drawings (all)
input bool   ShowPanel=true;             // Status box
input bool   ShowTrades=true;            // Trades: entry, SL and TP
input bool   ShowOrder=true;             // Waiting order
input bool   ShowRange=true;             // 4H swing high / low
input bool   ShowEqual=true;             // eQH / eQL
input bool   ShowLiquidity=true;         // Liquidity lines
input bool   ShowFvg=true;               // 1H FVG
input bool   ShowUntapped=true;          // Untapped 1H FVGs
input int    UntappedMonths=2;           // Untapped 1H FVGs: longest box (months)
input bool   HideSecondFvg=true;         // Hide the second FVG when the first is tapped
input int    TappedFvgs=1;               // Tapped 1H FVGs to keep
input bool   ShowBpr=true;               // BPR
input bool   ShowOrderBlock=false;       // Order block: first and last
input bool   ShowBreaker=true;           // Breaker block
input bool   ShowBreakerLevels=true;     // Breaker levels (entry, SL, TP lines)
input bool   FibOnlyEntry=true;          // Breaker fib levels only where the bot enters
input bool   ShowMss=true;               // MSS line
input bool   ShowConsolidation=true;     // Consolidation
input bool   ShowEma=true;               // 20 EMA line
input bool   ShowText=true;              // All names and prices
input bool   ShowPoints=true;            // Points from entry to SL and TP
input bool   ShowWeekNote=true;          // Note: no trade till Thursday

input group "13. Chart: colors and sizes"
input color  FvgColor=clrLightGreen;           // FVG box
input color  FvgLineColor=clrMediumPurple;     // FVG middle line
input color  ImbalanceColor=clrOrange;         // Volume imbalance box
input color  BprColor=clrMediumPurple;         // BPR box
input color  OrderBlockColor=clrOrange;        // Order block
input color  BreakerBuyColor=clrDeepSkyBlue;   // Breaker block: bullish (buy)
input color  BreakerSellColor=clrHotPink;      // Breaker block: bearish (sell)
input color  BreakerEntryColor=clrSeaGreen;    // Breaker entry line (0.5)
input color  BreakerLevelColor=clrOrange;      // Breaker lines 0 and 1
input color  BreakerTargetColor=clrGray;       // Breaker target lines
input color  MssColor=clrCrimson;              // MSS line
input color  ConsolidationColor=clrGray;       // Consolidation
input color  EmaColor=clrOrange;               // 20 EMA line
input color  RangeColor=clrRed;                // 4H swing high / low
input color  EqualColor=clrGoldenrod;          // eQH / eQL
input color  LiquidityColor=clrDarkCyan;       // Liquidity lines
input color  EntryColor=clrDodgerBlue;         // Trade: entry
input color  SlColor=clrCrimson;               // Trade: SL
input color  TpColor=clrSeaGreen;              // Trade: TP
input int    TextSize=8;                       // Text size
input int    LineWidth=1;                      // Line width
input int    RangeWidth=2;                     // 4H swing high / low: line width
input bool   BoxBorder=true;                   // Border around boxes
input int    FvgOpacity=30;                    // FVG box: fill strength %
input int    BprOpacity=40;                    // BPR box: fill strength %
input int    OrderBlockOpacity=25;             // Order block: fill strength %
input int    BreakerOpacity=25;                // Breaker block: fill strength %
input int    ConsolidationOpacity=8;           // Consolidation: fill strength %
input int    PanelTextSize=9;                  // Status box: text size
input int    PanelX=12;                        // Status box: distance from the left
input int    PanelY=24;                        // Status box: distance from the top

//+------------------------------------------------------------------+
//| Types                                                            |
//+------------------------------------------------------------------+
template<typename T>
class CVec                       // growing list of pointers; it does not own them
  {
public:
   T                *a[];
   int               n;
                     CVec(void) { n=0; }
   void              Add(T *x) { if(n>=ArraySize(a)) ArrayResize(a,n+n/2+16); a[n]=x; n++; }
   void              RemoveAt(const int i) { for(int k=i; k<n-1; k++) a[k]=a[k+1]; n--; }
   bool              Has(T *x) { for(int k=0; k<n; k++) if(a[k]==x) return(true); return(false); }
   void              Clear(void) { n=0; }
   void              Free(void) { for(int k=0; k<n; k++) delete a[k]; n=0; }
  };

class CCandle
  {
public:
   datetime          T;          // broker time, last 5-min bar inside (used for drawing)
   datetime          T0;         // broker time, first 5-min bar inside
   datetime          End;        // New York time this candle is due to close
   double            O,H,L,C;
   datetime          TH,TL;      // broker time of the 5-min bar that made the high / low
  };

class CSwing
  {
public:
   int               Dir;        // +1 = high, -1 = low
   double            P;
   int               Idx;        // candle index inside its timeframe
   datetime          T;
   int               Idx0;       // first index, never changes (used for the drawing tag)
   int               TakenIdx;   // candle index during which price traded through it, -1 = still resting
   bool              Minor;      // noise: a second high (low) in a row that is not higher (lower) than the one before
  };

class CTf
  {
public:
   int               Min,Strength;
   CVec<CCandle>     Cs;
   CVec<CSwing>      Sw;
   CCandle          *Cur;
   double            Atr;
                     CTf(const int m,const int s) { Min=m; Strength=s; Cur=NULL; Atr=0; }
   int               Last(void) { return(Cs.n-1); }
  };

// Breaker tracker for one direction: point 1 swing, point 2 opposite extreme, point 3 liquidity taken, point 4 = MSS
class CBrk
  {
public:
   int               Dir;
   bool              Armed;      // points 1-3 exist, waiting for point 4
   double            P1,P2,P3;
   int               I1,I2,I3;
   CBrk             *Outer;      // bigger valid pattern around this one, still waiting for its own point 4
                     CBrk(const int d) { Dir=d; Armed=false; P1=0; P2=0; P3=0; I1=0; I2=0; I3=0; Outer=NULL; }
                    ~CBrk(void) { Drop(); }
   void              Drop(void) { if(Outer!=NULL) { delete Outer; Outer=NULL; } }
  };

class CZone;

// finished breaker block; F0 / F1 = fib 0 and fib 1 (candle bodies)
class CBlock
  {
public:
   int               Id,Dir,I3,MssIdx;
   double            F0,F1,Stop;
   datetime          T;
   CZone            *Gap;        // the FVG that overlaps the block
   bool              Touched,Done,Ext,Traded,Tradable;
                     CBlock(void) { Id=0; Dir=0; I3=0; MssIdx=0; F0=0; F1=0; Stop=0; T=0; Gap=NULL; Touched=false; Done=false; Ext=false; Traded=false; Tradable=false; }
   double            Fib(const double x) { return(F0+(F1-F0)*x); }
  };

// 1H point of interest: FVG (with or without BPR) or volume imbalance
class CZone
  {
public:
   int               Id,Dir,Idx,OrgIdx,MssIdx;
   datetime          T,TBpr,TOb,TMss,TMssSwing;
   double            Top,Bot,Level,Stop,MssP,BprTop,BprBot,LegExt,ObNear,ObExt,OvTop,OvBot;
   CBlock           *OvBlk;
   string            Role;       // entry type it is marked for, empty = target only
   int               ObState;    // 1 valid, -1 invalid, 0 no order block
   bool              Vi,Bpr,Overlap,Tapped,Used,Dead,Filled;
   bool              Show,Drawn,Keep,ForBrk; // drawing: wanted now / on the chart / part of a trade / overlaps a breaker that is traded
   datetime          End;        // untapped FVG: end of its box, 0 = price has not touched it yet
   bool              Hit;        // ... ended because price touched it
   bool              Second;     // price touched a nearer FVG of the same move first: not drawn
   datetime          OvEnd;      // time of the last "breaker + fvg" drawing
   int               Plain;      // ... on the chart: 1 = still growing, 2 = finished
                     CZone(void)
     {
      Id=0; Dir=0; Idx=0; OrgIdx=0; MssIdx=-1; T=0; TBpr=0; TOb=0; TMss=0; TMssSwing=0;
      Top=0; Bot=0; Level=0; Stop=0; MssP=0; BprTop=0; BprBot=0; LegExt=0; ObNear=0; ObExt=0; OvTop=0; OvBot=0;
      OvBlk=NULL; Role=""; ObState=0; Vi=false; Bpr=false; Overlap=false; Tapped=false; Used=false; Dead=false; Filled=false;
      Show=false; Drawn=false; Keep=false; ForBrk=false; End=0; Hit=false; Second=false; OvEnd=0; Plain=0;
     }
   double            Near(void) { return(Dir>0 ? Top : Bot); }
   double            Far(void) { return(Dir>0 ? Bot : Top); }
   double            Target(const double pct)      // price inside the zone used as a target: 0 = first edge, 50 = middle, 100 = far edge
     {
      double x=Bpr ? (Dir>0 ? BprTop : BprBot) : Near();
      double y=Bpr ? (Dir>0 ? BprBot : BprTop) : Far();
      return(x+(y-x)*pct/100.0);
     }
   double            OvLevel(void) { return(Dir>0 ? OvTop : OvBot); }
  };

class CSetup
  {
public:
   int               Id;
   string            Model;      // A, B, C, D, E: entry type, W = weekly trade
   int               Dir;
   double            Entry,Stop,Tp1,Tp2;
   int               BornIdx;
   bool              Fresh;      // created on the current 5-min bar
   CZone            *Poi;
   CZone            *Goal;
   CBlock           *Blk;
                     CSetup(const int id,const string m,const int d,const int born,const double e,const double s,const double t1,const double t2)
     { Id=id; Model=m; Dir=d; BornIdx=born; Entry=e; Stop=s; Tp1=t1; Tp2=t2; Fresh=true; Poi=NULL; Goal=NULL; Blk=NULL; }
   double            Risk(void) { return(MathAbs(Entry-Stop)); }
  };

// horizontal level on the chart: grows to the right until it is closed
class CLvl
  {
public:
   string            Kind,Tag,Text;
   CSwing           *S;
   bool              Closed;
  };

// one drawing, as it should look on the chart
class CDraw
  {
public:
   string            Name,Text;
   ENUM_OBJECT       Type;
   datetime          T0,T1;
   double            P0,P1;
   int               X,Y,W,H,Width,Size;
   color             C,Back;
   ENUM_LINE_STYLE   Style;
   ENUM_ANCHOR_POINT At;
   bool              Fill;
   bool              On;         // it is on the chart
   int               Pos;        // place in the list
   CDraw            *Next;       // next one with the same key
                     CDraw(void)
     {
      Name=""; Text=""; Type=OBJ_TREND; T0=0; T1=0; P0=0; P1=0; X=0; Y=0; W=0; H=0; Width=1; Size=0; C=clrBlack; Back=clrBlack;
      Style=STYLE_SOLID; At=ANCHOR_LEFT; Fill=false; On=false; Pos=0; Next=NULL;
     }
  };

// a set of days (New York dates)
class CDays
  {
public:
   datetime          d[];
   int               n;
                     CDays(void) { n=0; }
   bool              Has(const datetime x) { for(int k=0; k<n; k++) if(d[k]==x) return(true); return(false); }
   void              Add(const datetime x) { if(Has(x)) return; ArrayResize(d,n+1,32); d[n]=x; n++; }
   void              Clear(void) { n=0; }
   void              Remove(const datetime from,const datetime to)
     {
      int m=0;
      for(int k=0; k<n; k++) if(d[k]<from || d[k]>=to) { d[m]=d[k]; m++; }
      n=m;
     }
  };

struct NewsItem
  {
   datetime          T;
   string            Title;
  };

//+------------------------------------------------------------------+
//| State                                                            |
//+------------------------------------------------------------------+
CTrade           trade;

// everything that is created lives in one of these until the bot stops
CVec<CCandle>    poolC;
CVec<CSwing>     poolS;
CVec<CZone>      poolZ;
CVec<CBlock>     poolB;
CVec<CSetup>     poolU;
CVec<CLvl>       poolL;

CTf             *h1=NULL;
CTf             *h4=NULL;
CBrk            *brkBuy=NULL;
CBrk            *brkSell=NULL;
CVec<CSetup>     pending;
CVec<CZone>      zones;
CVec<CBlock>     blocks;
CVec<CSwing>     hunts;               // liquidity left behind an invalid order block
CVec<CSwing>     equals;              // equal highs / equal lows = major liquidity
CSetup          *live=NULL;           // setup that owns the open position
CSetup          *working=NULL;        // setup with a limit order in the market
bool             beDone;
int              nextId;

// the 5-min bar that has just closed
double           bO,bH,bL,bC;
datetime         bT;                  // broker time, start of the bar
datetime         barT[];              // start of every bar seen so far
int              nBar;
datetime         lastBar,lastCur;     // last 5-min bar that was processed, bar in which that was checked

int              sessionNo;
datetime         sessionEnd;          // 17:00 New York of the current session
datetime         lastEt;              // New York time, end of the last bar
datetime         closeEt;             // day mode: when open trades of this session are closed
double           lastSessClose;       // last price of the session before
CDays            extraClose;          // early-close days from the settings

// 4H range
CSwing          *rHigh=NULL;
CSwing          *rLow=NULL;
int              trend,breakIdx;
bool             consolidating;
double           ema;
int              boxNo,boxFrom,boxTo=-1;     // consolidation box: number, first and last 1H candle

// account
bool             inTester,limitsOn,drawOn;
double           base;                // balance the limits start from
double           sessStartPnl,sessStartEq,peakEodPnl;
double           openAtEnd,closedAtEnd;
double           dayLimit,maxLimit;   // firm limits minus the safety margin
int              tradesToday;
datetime         weekDone;            // Sunday that starts the last week with a trade
bool             halted,sizeBad;
double           lastRisk;                  // loss per trade used last, to report a change
string           guardMsg="";
double           curStop;             // stop of the open trade, moved to the entry later
bool             closing;             // the bot has decided to close the open trade
int              prevPos;             // position at the end of the last bar

// open position of this bot
int              posDir;
double           posLots,posPrice,posSl,posTp;
ulong            posTicket;
datetime         posTime;
bool             foreignPos;          // a position on this symbol that is not from the bot
bool             lastFlat=true;
bool             justOpened,justClosed; // on this very tick, so after the last bar had closed: the rules for that bar must not see it

// order handling
double           workLots[2];
ulong            legTicket[2];
double           workAdj;             // spread added to this order
int              sentId;              // what the waiting order was built from
double           sentEntry,sentStop,sentTp1,sentTp2;
bool             workUsed;            // the order was filled: never enter twice on one setup
datetime         nextTry,nextClose,nextStop;
double           wantStop,wantTp2;    // stop / second target that still has to reach the broker, 0 = nothing to do
double           avgSpread;

// clock
bool             ready;
int              brokerOff;           // broker time zone in winter, seconds from GMT
ENUM_DST         brokerDst;
bool             clockBad;
int              clockDiff;
datetime         nextClock;
int              startTries;

// news calendar (all times New York)
const string     NewsUrl="https://nfs.faireconomy.media/ff_calendar_thisweek.json";
const string     NewsCache="MgcIctBias_ForexFactory.json";
const string     NewsCsv="MgcIctBias_news.csv";
NewsItem         news[];
int              nNews;
CDays            holidays;
CDays            cpiWeeks;            // Sunday that starts a week with a US CPI release
datetime         newsFrom,newsTo,fileFrom,fileTo,nextNewsLoad;
string           newsError="";
int              newsPos;

// drawing
bool             redraw;

// Everything drawn is kept in memory and the chart only gets what changed, because every call to the chart takes time.
CDraw           *draws[];             // in the order they were made
CDraw           *drawKey[1024];
int              nDraw;
bool             hold;                // the history is loading: the chart gets the result at the end
color            backColor,inkColor;  // of the chart
CVec<CLvl>       levels;
CVec<CZone>      frozen,gaps,taps;
CVec<CBlock>     marks;
CVec<CSwing>     mssSwings;
CSetup          *boxSetup=NULL;       // trade that was just filled
CSetup          *shown=NULL;          // trade whose lines are drawn
datetime         shownFrom,shownMoved;
double           fillPrice,shownEntry,shownStop;
bool             shownTwo;
int              tradeNo,mssDir,mssNo,nextLvl;
const string Pfx="MgcIct_";
const int    KeepLines=8,KeepZones=15,KeepTrades=100,KeepMss=40,KeepRanges=60,NameBars=144;
string       ZoneTags[]={"b","m","t","p","pt","v","vt","k","kt","s","st"};
string       RangeTags[]={"","h","l","ht","lt"};
double       Fibs[]={1,0.5,0,-0.5,-1,-1.5,-2,-2.5};

// status box
const color BoxBack=C'20,24,31',BoxTile=C'74,83,99',BoxText=clrWhite,BoxSmall=C'185,192,203',BoxGood=C'74,222,128',BoxBad=C'255,123,114',BoxWait=C'251,173,60',BoxTrade=C'76,155,255';
int    rowNo,rowsBefore,rowY;
double scale=1;
string panelKey="";

//+------------------------------------------------------------------+
//| Dates and time zones                                             |
//+------------------------------------------------------------------+
int      DayOf(const datetime t) { return((int)(((long)t/86400+4)%7)); }              // 0 = Sunday
datetime DateOf(const datetime t) { return((datetime)((long)t-(long)t%86400)); }
int      Hm(const datetime t) { int s=(int)((long)t%86400); return(s/3600*100+s%3600/60); }
int      HmSec(const int hhmm) { return(hhmm/100*3600+hhmm%100*60); }
datetime WeekOf(const datetime t) { return((datetime)((long)DateOf(t)-86400*DayOf(t))); }
string   Clock(const int hhmm) { return(StringFormat("%02d:%02d",hhmm/100,hhmm%100)); }
string   DayName(const datetime t)
  {
   string s[7]={"Sunday","Monday","Tuesday","Wednesday","Thursday","Friday","Saturday"};
   return(s[DayOf(t)]);
  }

datetime MkDate(const int y,const int m,const int day)
  {
   MqlDateTime x;
   x.year=y; x.mon=m; x.day=day; x.hour=0; x.min=0; x.sec=0; x.day_of_week=0; x.day_of_year=0;
   return(StructToTime(x));
  }

int YearOf(const datetime t) { MqlDateTime x; TimeToStruct(t,x); return(x.year); }

// n-th Sunday of a month, n = 0: the last one
datetime Sunday(const int y,const int m,const int n)
  {
   datetime first=MkDate(y,m,1);
   int d=(7-DayOf(first))%7;
   if(n>0) return((datetime)((long)first+86400*(d+7*(n-1))));
   datetime next=(m==12) ? MkDate(y+1,1,1) : MkDate(y,m+1,1);
   while((long)first+86400*(d+7)<(long)next) d+=7;
   return((datetime)((long)first+86400*d));
  }

// is it summer time at this moment (UTC)?
bool Summer(const ENUM_DST rule,const datetime utc)
  {
   if(rule==DST_NONE) return(false);
   static int year[2]={0,0};
   static datetime from[2],to[2];
   int r=(int)rule,y=YearOf(utc);
   if(year[r]!=y)
     {
      if(rule==DST_US) { from[r]=(datetime)((long)Sunday(y,3,2)+7*3600); to[r]=(datetime)((long)Sunday(y,11,1)+6*3600); }
      else { from[r]=(datetime)((long)Sunday(y,3,0)+3600); to[r]=(datetime)((long)Sunday(y,10,0)+3600); }
      year[r]=y;
     }
   return(utc>=from[r] && utc<to[r]);
  }

datetime UtcToNy(const datetime utc) { return((datetime)((long)utc-(Summer(DST_US,utc) ? 4 : 5)*3600)); }

datetime BrokerToNy(const datetime t,const int off,const ENUM_DST rule)
  {
   datetime utc=(datetime)((long)t-off);
   if(Summer(rule,(datetime)((long)utc-3600))) utc=(datetime)((long)utc-3600);
   return(UtcToNy(utc));
  }

datetime ToNy(const datetime t) { return(BrokerToNy(t,brokerOff,brokerDst)); }

// Gold does not trade from 17:00 to 18:00 New York. Counts the 1H candles that would lie in that hour, Monday to Thursday.
int BreakHits(MqlRates &r[],const int count,const int off,const ENUM_DST rule,int &days)
  {
   int hits=0;
   days=0;
   for(int k=0; k<count; k++)
     {
      datetime ny=BrokerToNy(r[k].time,off,rule);
      int w=DayOf(ny),h=Hm(ny)/100;
      if(w<1 || w>4) continue;
      if(h==17) hits++;
      if(h==12) days++;
     }
   return(hits);
  }

// The broker's time zone. Live: the clock of this PC gives the difference to GMT right now, the price history shows which
// summer-time rule the broker follows. Strategy Tester: both come from the price history.
bool SetupClock(void)
  {
   if(ClockMode==CLOCK_BROKER) { brokerOff=(int)MathRound(BrokerGmt*3600); brokerDst=BrokerDst; clockBad=false; return(true); }

   MqlRates r[];
   int n=CopyRates(_Symbol,PERIOD_H1,0,8000,r);
   if(!inTester)
     {
      if(TerminalInfoInteger(TERMINAL_CONNECTED)==0) { guardMsg="waiting for the connection to the broker"; return(false); }
      datetime utc=TimeGMT();
      int now=(int)MathRound((double)((long)TimeTradeServer()-(long)utc)/1800.0)*1800,best=-1;
      for(int k=0; k<3; k++)
        {
         ENUM_DST rule=(ENUM_DST)k;
         int off=now-(Summer(rule,utc) ? 3600 : 0),days=0;
         int hits=n>0 ? BreakHits(r,n,off,rule,days) : 0;
         if(best<0 || hits<best) { best=hits; brokerOff=off; brokerDst=rule; }
        }
      // if gold seems to trade during its daily break, the clock or the time zone of this PC is wrong
      MqlRates last[];
      int m=CopyRates(_Symbol,PERIOD_H1,0,240,last),days=0,bad=m>0 ? BreakHits(last,m,brokerOff,brokerDst,days) : 0;
      clockBad=days>=4 && bad>=4;
      return(true);
     }

   int best=-1,bestDays=0;
   for(int h=-6; h<=12 && n>500; h++)
      for(int k=0; k<3; k++)
        {
         int days=0,hits=BreakHits(r,n,h*3600,(ENUM_DST)k,days);
         if(best<0 || hits<best) { best=hits; bestDays=days; brokerOff=h*3600; brokerDst=(ENUM_DST)k; }
        }
   if(best<0 || best*10>bestDays)
     {
      brokerOff=(int)MathRound(BrokerGmt*3600); brokerDst=BrokerDst;
      Print("MgcIctBias: the daily break of gold was not found in the history. Broker time zone taken from the settings.");
     }
   return(true);
  }

string ClockText(void)
  {
   return(StringFormat("GMT%+.1f",brokerOff/3600.0)+(brokerDst==DST_US ? ", US summer time" : brokerDst==DST_EU ? ", EU summer time" : ", no summer time"));
  }

// once an hour: does the PC clock still agree with the time zone in use?
void CheckClock(void)
  {
   if(!ready || inTester || ClockMode!=CLOCK_PC || TimeLocal()<nextClock || TerminalInfoInteger(TERMINAL_CONNECTED)==0) return;
   nextClock=(datetime)((long)TimeLocal()+3600);
   datetime utc=TimeGMT();
   int now=(int)MathRound((double)((long)TimeTradeServer()-(long)utc)/1800.0)*1800;
   if(now==brokerOff+(Summer(brokerDst,utc) ? 3600 : 0)) { clockDiff=0; return; }
   clockDiff++;
   nextClock=(datetime)((long)TimeLocal()+60);
   if(clockDiff<3) return;
   clockDiff=0;
   Print("MgcIctBias: the broker or this PC changed its time zone, the structure is built again.");
   ready=false; startTries=0;
  }

//+------------------------------------------------------------------+
//| Start and stop                                                   |
//+------------------------------------------------------------------+
int OnInit(void)
  {
   inTester=MQLInfoInteger(MQL_TESTER)!=0;
   limitsOn=!inTester || LimitsInTester;
   drawOn=ShowDrawings && (!inTester || MQLInfoInteger(MQL_VISUAL_MODE)!=0);
   if(AccountSize<=0 || RiskPerTrade<=0 || (RaiseAtProfit>0 && (RaisedRisk<=0 || (RaiseAtProfit2>0 && RaisedRisk2<=0))) || TickSize<=0 || ContractOz<=0 || MaxLots<=0 || SwingStrength1H<1 || SwingStrength4H<1 || ChopLength<5 || HistoryDays<30)
     {
      Alert("MgcIctBias: a setting is not valid. Check account size, loss per trade, largest lot, swing strength, look-back and days of history.");
      return(INIT_PARAMETERS_INCORRECT);
     }
   base=inTester ? AccountInfoDouble(ACCOUNT_BALANCE) : AccountSize;
   dayLimit=DailyLossPct>0 ? MathMax(1.0,AccountSize*DailyLossPct/100.0-SafetyMargin) : 0;
   maxLimit=MaxLoss>0 ? MathMax(1.0,MaxLoss-SafetyMargin) : 0;

   trade.SetExpertMagicNumber((ulong)Magic);
   trade.SetDeviationInPoints((ulong)MaxSlippage);
   trade.SetTypeFillingBySymbol(_Symbol);
   trade.LogLevel(LOG_LEVEL_ERRORS);
   ReadExtraClose();
   LoadNewsFile();
   if(!inTester && UseNews()) ReadNewsCache();
   if(drawOn)
     {
      ObjectsDeleteAll(0,Pfx);
      if(ChartGetInteger(0,CHART_SHIFT)==0) ChartSetInteger(0,CHART_SHIFT,true);      // room at the right side for the names
     }
   ready=false; startTries=0; lastRisk=0; guardMsg="loading the price history";
   Start();
   EventSetTimer(1);
   return(INIT_SUCCEEDED);
  }

void OnDeinit(const int reason)
  {
   EventKillTimer();
   DeleteOrders(0,0);                  // no order may wait in the market without the bot; an open trade keeps its stop and target
   if(drawOn) { ObjectsDeleteAll(0,Pfx); ChartRedraw(); }
   FreeAll();
  }

void FreeAll(void)
  {
   if(h1!=NULL) { delete h1; h1=NULL; }
   if(h4!=NULL) { delete h4; h4=NULL; }
   if(brkBuy!=NULL) { delete brkBuy; brkBuy=NULL; }
   if(brkSell!=NULL) { delete brkSell; brkSell=NULL; }
   pending.Clear(); zones.Clear(); blocks.Clear(); hunts.Clear(); equals.Clear(); levels.Clear(); frozen.Clear(); gaps.Clear(); taps.Clear(); marks.Clear(); mssSwings.Clear();
   live=NULL; working=NULL; boxSetup=NULL; shown=NULL; rHigh=NULL; rLow=NULL;
   ClearDraws();
   poolC.Free(); poolS.Free(); poolZ.Free(); poolB.Free(); poolU.Free(); poolL.Free();
  }

// Builds the structure from the price history. Trades start with the next 5-min bar.
bool Start(void)
  {
   if(ready) return(true);
   startTries++;
   int want=(int)MathMin(HistoryDays*288,90000);
   MqlRates r[];
   int n=CopyRates(_Symbol,PERIOD_M5,1,want,r);
   // the first request only starts the download: wait until most of the history is there
   if(!inTester && startTries<60 && (n<want/2 || SeriesInfoInteger(_Symbol,PERIOD_M5,SERIES_SYNCHRONIZED)==0)) return(false);
   if(n<1) return(false);
   if(!SetupClock()) return(false);

   if(drawOn) { ObjectsDeleteAll(0,Pfx); ReadColors(); }
   FreeAll();
   openAtEnd=0; closedAtEnd=0; sessStartPnl=0; sessStartEq=0; peakEodPnl=0; tradesToday=0;
   sessionNo=0; sessionEnd=0; lastEt=0; nBar=0; nextId=0; closing=false; prevPos=0; beDone=false; boxNo=0; boxTo=-1; tradeNo=0; mssNo=0; nextLvl=0;
   wantStop=0; wantTp2=0; nextTry=0; nextClose=0; nextStop=0; sentId=0; workUsed=false; legTicket[0]=0; legTicket[1]=0; workLots[0]=0; workLots[1]=0;
   panelKey=""; rowsBefore=0; avgSpread=0; closeEt=0; lastSessClose=0; shownMoved=0;
   ResetStructure();
   posDir=0;
   hold=true;
   for(int k=0; k<n; k++) ProcessBar(r[k],false);
   hold=false;
   lastBar=r[n-1].time; lastCur=0;
   DeleteOrders(0,0);
   ReadPosition();
   lastFlat=posDir==0;
   prevPos=posDir;
   RestoreAccount();
   if(posDir!=0) RestoreTrade();
   ready=true;
   guardMsg="waiting for the next 5-minute candle";
   Print("MgcIctBias: ready. ",n," five-minute candles, broker time ",ClockText(),", New York time now ",TimeToString(ToNy(TimeCurrent())),
         ". Daily loss limit $",DoubleToString(dayLimit,0),", maximum loss limit $",DoubleToString(maxLimit,0),".");
   if(n<5000) Print("MgcIctBias: only ",n," five-minute candles of history. The 4H trend may differ until more history is loaded.");
   if(clockBad) Alert("MgcIctBias: the clock or time zone of this PC does not fit the price history. No new trades until it is right.");
   if(drawOn) { SendAll(); redraw=true; DrawAll(); DrawPanel(); ChartRedraw(); }
   return(true);
  }

void ResetStructure(void)
  {
   if(h1!=NULL) delete h1;
   if(h4!=NULL) delete h4;
   if(brkBuy!=NULL) delete brkBuy;
   if(brkSell!=NULL) delete brkSell;
   h1=new CTf(60,SwingStrength1H);
   h4=new CTf(240,SwingStrength4H);
   brkBuy=new CBrk(1);
   brkSell=new CBrk(-1);
   for(int k=gaps.n-1; k>=0; k--) if(gaps.a[k].End==0) { EndUntapped(gaps.a[k]); gaps.RemoveAt(k); }
   for(int k=0; k<zones.n; k++) EraseZone(zones.a[k]);
   pending.Clear(); zones.Clear(); blocks.Clear(); hunts.Clear(); equals.Clear();
   rHigh=NULL; rLow=NULL; trend=0; breakIdx=0; ema=0; consolidating=false; boxTo=-1; mssDir=0;
   for(int k=0; k<levels.n; k++) levels.a[k].Closed=true;
  }

//+------------------------------------------------------------------+
//| Ticks and bars                                                   |
//+------------------------------------------------------------------+
void OnTimer(void)
  {
   if(inTester) return;
   if(UseNews() && TimeGMT()>=nextNewsLoad) DownloadNews();
   CheckClock();
   if(!ready)
     {
      Start();
      if(!ready && drawOn) { DrawPanel(); return; }
     }
   if(!ready) return;
   if(drawOn) DrawPanel();
  }

void OnTick(void)
  {
   if(!ready && !Start()) return;
   int was=posDir;
   ReadPosition();
   justOpened=was==0 && posDir!=0;
   justClosed=was!=0 && posDir==0;
   TrackFill();
   NewBars();
   if(posDir!=0) WatchPosition(); else ServeOrder();
  }

// every 5-min bar that has closed since the last tick; orders are only sent for the newest one
void NewBars(void)
  {
   datetime cur=(datetime)SeriesInfoInteger(_Symbol,PERIOD_M5,SERIES_LASTBAR_DATE);
   if(cur==0 || cur==lastCur) return;
   MqlRates r[];
   int n=CopyRates(_Symbol,PERIOD_M5,(datetime)((long)lastBar+300),(datetime)((long)cur-1),r);
   if(n<0) return;                     // not loaded yet: again on the next tick
   lastCur=cur;
   for(int k=0; k<n; k++)
     {
      if(r[k].time<=lastBar || r[k].time>=cur) continue;
      lastBar=r[k].time;
      bool newest=k==n-1 || r[k+1].time>=cur;
      ProcessBar(r[k],newest);
      if(newest) { SyncOrders(); SweepSetups(); }
     }
  }

void ProcessBar(MqlRates &r,const bool act)
  {
   if(nBar>=ArraySize(barT)) ArrayResize(barT,nBar+50000);
   barT[nBar]=r.time; nBar++;
   bT=r.time; bO=r.open; bH=r.high; bL=r.low; bC=r.close;
   avgSpread=avgSpread==0 ? r.spread*_Point : avgSpread+(r.spread*_Point-avgSpread)/24.0;

   datetime et=(datetime)((long)ToNy(r.time)+300);
   // A hole of more than 4 days means missing data: old structure is no longer trustworthy.
   if(lastEt!=0 && (long)et-(long)lastEt>4*86400) ResetStructure();
   lastEt=et;

   // ---- session roll -------------------------------------------------
   datetime sEnd=(datetime)((long)DateOf(et)+((long)et%86400>17*3600 ? 86400 : 0)+17*3600);
   if(sEnd!=sessionEnd)
     {
      sessionEnd=sEnd;
      sessionNo++;
      if(ready) RollSession();
     }

   redraw=((long)et/60)%15==0;         // open boxes and lines are extended every 15 minutes
   SetCloseTime();
   Feed(h4,et);
   WatchZones();
   Feed(h1,et);
   ManagePosition(et,act);
   ManageOrders(et,act);
   if(drawOn) DrawAll();
   prevPos=posDir;
   if(ready) { openAtEnd=OpenPnl(bC); closedAtEnd=ClosedPnl(); }
   lastSessClose=bC;
  }

// Start values of the new trading day. Overnight a trade can close inside the first bar of the session. Its profit must not
// count twice (closed now + open yesterday), so both values come from the last bar of the session before.
void RollSession(void)
  {
   double cum=HoldOvernight ? closedAtEnd : ClosedPnl();
   sessStartPnl=cum;
   sessStartEq=cum+openAtEnd;
   peakEodPnl=MathMax(peakEodPnl,HoldOvernight ? sessStartEq : cum);
   tradesToday=0;
   SaveAccount();
  }

//+------------------------------------------------------------------+
//| Candle building                                                  |
//+------------------------------------------------------------------+
CSwing *NewSwing(const int dir,const double p,const int idx,const datetime t)
  {
   CSwing *s=new CSwing;
   s.Dir=dir; s.P=p; s.Idx=idx; s.T=t; s.Idx0=idx; s.TakenIdx=-1; s.Minor=false;
   poolS.Add(s);
   return(s);
  }

void Feed(CTf *f,const datetime et)
  {
   long start=(long)sessionEnd-23*3600;
   double mins=(double)((long)et-start)/60.0;
   datetime end=(datetime)(start+(long)MathCeil(mins/f.Min)*f.Min*60);
   if(end>sessionEnd) end=sessionEnd;

   // previous candle never printed its last 5-min bar (holiday close, halt): close it now
   if(f.Cur!=NULL && f.Cur.End!=end) CloseCandle(f);

   if(f.Cur==NULL)
     {
      CCandle *c=new CCandle;
      c.T0=bT; c.T=bT; c.End=end; c.O=bO; c.H=bH; c.L=bL; c.C=bC; c.TH=bT; c.TL=bT;
      poolC.Add(c);
      f.Cur=c;
     }
   else
     {
      f.Cur.T=bT;
      if(bH>f.Cur.H) { f.Cur.H=bH; f.Cur.TH=bT; }
      if(bL<f.Cur.L) { f.Cur.L=bL; f.Cur.TL=bT; }
      f.Cur.C=bC;
     }

   int forming=f.Cs.n;
   for(int k=0; k<f.Sw.n; k++)
     {
      CSwing *s=f.Sw.a[k];
      if(s.TakenIdx<0 && (s.Dir>0 ? bH>s.P : bL<s.P)) s.TakenIdx=forming;
     }
   if(et==end) CloseCandle(f);
  }

void CloseCandle(CTf *f)
  {
   CCandle *c=f.Cur;
   f.Cur=NULL;
   double pc=f.Cs.n>0 ? f.Cs.a[f.Last()].C : c.O;
   double tr=MathMax(c.H,pc)-MathMin(c.L,pc);
   f.Atr=f.Cs.n==0 ? tr : f.Atr+(tr-f.Atr)/MathMin(14,f.Cs.n+1);
   f.Cs.Add(c);
   AddSwings(f);
   if(f==h4) { CompleteRange(); return; }

   FindEquals();
   if(drawOn && ShowMss) WatchMss();
   UpdateConsolidation();
   CheckRangeBreak();
   RunPullback();
   RunBreaker(brkBuy); RunBreaker(brkSell);
   UpdateZones();
   PlaceZoneOrders();
  }

// Fractal swings: known only after "Strength" candles have closed to the right.
void AddSwings(CTf *f)
  {
   int n=f.Strength,p=f.Last()-n;
   if(p-n<0) return;
   bool hi=true,lo=true;
   for(int k=1; k<=n; k++)
     {
      if(f.Cs.a[p-k].H>=f.Cs.a[p].H || f.Cs.a[p+k].H>f.Cs.a[p].H) hi=false;
      if(f.Cs.a[p-k].L<=f.Cs.a[p].L || f.Cs.a[p+k].L<f.Cs.a[p].L) lo=false;
     }
   // Clean structure goes high, low, high, low. A second high in a row counts only when it is higher, a second low only when
   // it is lower. The others are kept for the equal highs / equal lows, but are no structure and no liquidity.
   bool minorHi=false,minorLo=false;
   if(CleanSwings && f==h1)
     {
      CSwing *q=NULL;
      for(int k=f.Sw.n-1; k>=0 && q==NULL; k--) if(!f.Sw.a[k].Minor) q=f.Sw.a[k];
      if(q!=NULL)
        {
         if(q.Dir>0) minorHi=hi && q.P>=f.Cs.a[p].H;
         else minorLo=lo && q.P<=f.Cs.a[p].L;
        }
     }
   if(hi) { CSwing *s=NewSwing(1,f.Cs.a[p].H,p,f.Cs.a[p].TH); s.Minor=minorHi; f.Sw.Add(s); }
   if(lo) { CSwing *s=NewSwing(-1,f.Cs.a[p].L,p,f.Cs.a[p].TL); s.Minor=minorLo; f.Sw.Add(s); }
   if(f.Sw.n>300)
     {
      for(int k=100; k<f.Sw.n; k++) f.Sw.a[k-100]=f.Sw.a[k];
      f.Sw.n-=100;
     }
  }

double   Hi(CCandle *c,const int side) { return(side>0 ? c.H : c.L); }             // extreme on the given side
double   BarHi(const int side) { return(side>0 ? bH : bL); }
datetime PointTime(const int idx,const int side) { return(side>0 ? h1.Cs.a[idx].TH : h1.Cs.a[idx].TL); }
double   Tick(const double p) { return(NormalizeDouble(MathRound(p/TickSize)*TickSize,_Digits)); }

//+------------------------------------------------------------------+
//| 4H range and consolidation                                       |
//+------------------------------------------------------------------+
// A 1H body close through the 4H swing high or low breaks the range. A wick through it only moves the level.
void CheckRangeBreak(void)
  {
   CCandle *c=h1.Cs.a[h1.Last()];
   for(int side=-1; side<=1; side+=2)
     {
      CSwing *lv=rLow;
      if(side>0) lv=rHigh;
      if(lv==NULL) continue;
      if(side*(c.C-lv.P)>0)
        {
         trend=side; breakIdx=h4.Last();
         CSwing *o=LastSwingBeforeBreak(-side);
         if(side>0) { rHigh=NULL; if(o!=NULL) rLow=o; }
         else { rLow=NULL; if(o!=NULL) rHigh=o; }
        }
      else
         if(side*(Hi(c,side)-lv.P)>0) { lv.P=Hi(c,side); lv.T=side>0 ? c.TH : c.TL; }
     }
  }

// the last 4H high/low before the break: beyond the candles to its left and everything to its right
CSwing *LastSwingBeforeBreak(const int side)
  {
   double run=side>0 ? -DBL_MAX : DBL_MAX;
   if(h4.Cur!=NULL)
     {
      run=Hi(h4.Cur,side);             // the swing can also sit inside the 4H candle that is still forming
      bool own=h4.Last()>=SwingStrength4H;
      for(int j=0; j<SwingStrength4H && own; j++) if(side*(run-Hi(h4.Cs.a[h4.Last()-j],side))<=0) own=false;
      if(own) return(NewSwing(side,run,h4.Last()+1,side>0 ? h4.Cur.TH : h4.Cur.TL));
     }
   for(int k=h4.Last(); k>=MathMax(2,h4.Last()-60); k--)
     {
      double x=Hi(h4.Cs.a[k],side);
      bool ok=side*(x-run)>0;
      for(int j=1; j<=SwingStrength4H && ok; j++) if(k-j<0 || side*(x-Hi(h4.Cs.a[k-j],side))<=0) ok=false;
      if(ok) return(NewSwing(side,x,k,side>0 ? h4.Cs.a[k].TH : h4.Cs.a[k].TL));
      if(side*(x-run)>0) run=x;
     }
   return(NULL);
  }

// the open side of a new range is fixed by the first 4H swing after the break
void CompleteRange(void)
  {
   for(int side=-1; side<=1; side+=2)
     {
      if(side>0 ? rHigh!=NULL : rLow!=NULL) continue;
      CSwing *b=NULL;
      for(int k=h4.Sw.n-1; k>=0; k--)
        {
         CSwing *s=h4.Sw.a[k];
         if(s.Dir!=side || s.Idx<breakIdx) continue;
         if(b==NULL) b=s;
         else if(side*(s.P-b.P)>0) b=s;
        }
      if(b==NULL) continue;
      CSwing *x=NewSwing(side,b.P,b.Idx,b.T);
      if(side>0) rHigh=x; else rLow=x;
     }
  }

// Consolidation = Choppiness Index above ChopMax. It compares the sum of all candle ranges with the distance
// really covered: ~100 = price goes back and forth inside a box, ~0 = straight move.
void UpdateConsolidation(void)
  {
   int n=ChopLength,i=h1.Last();
   bool was=consolidating;
   consolidating=false;
   if(!AvoidConsolidation || i<n) return;
   double sum=0,hh=-DBL_MAX,ll=DBL_MAX;
   for(int k=i-n+1; k<=i; k++)
     {
      double pc=h1.Cs.a[k-1].C;
      sum+=MathMax(h1.Cs.a[k].H,pc)-MathMin(h1.Cs.a[k].L,pc);
      hh=MathMax(hh,h1.Cs.a[k].H); ll=MathMin(ll,h1.Cs.a[k].L);
     }
   if(hh<=ll) return;
   double chop=100*MathLog10(sum/(hh-ll))/MathLog10(n);
   consolidating=chop>ChopMax;
   if(consolidating && drawOn && ShowConsolidation) DrawRange(i,n,was);
  }

//+------------------------------------------------------------------+
//| Points of interest                                               |
//+------------------------------------------------------------------+
// Equal highs / equal lows: two 1H swings at (almost) the same price with nothing traded beyond them in between
void FindEquals(void)
  {
   for(int k=equals.n-1; k>=0; k--) if(h1.Last()-equals.a[k].Idx>500) equals.RemoveAt(k);
   int at=h1.Last()-SwingStrength1H;
   double tol=EqualTolAtr*h1.Atr;
   for(int k=h1.Sw.n-1; k>=0 && h1.Sw.a[k].Idx>=at; k--)
     {
      CSwing *w=h1.Sw.a[k];
      if(w.Idx!=at || w.TakenIdx>=0) continue;
      double run=w.P;                  // most extreme price between the two swings
      int j=at-1;
      for(int m=k-1; m>=0; m--)
        {
         CSwing *v=h1.Sw.a[m];
         if(at-v.Idx>120) break;
         if(v.Dir!=w.Dir) continue;
         for(; j>v.Idx; j--) run=w.Dir>0 ? MathMax(run,h1.Cs.a[j].H) : MathMin(run,h1.Cs.a[j].L);
         if(w.Dir*(run-w.P)>tol) break;               // traded clearly beyond: not equal any more
         if(at-v.Idx<3 || MathAbs(v.P-w.P)>tol) continue;
         double p=w.Dir>0 ? MathMax(run,v.P) : MathMin(run,v.P);
         CSwing *old=NULL;                            // third equal swing: same level
         for(int q=0; q<equals.n && old==NULL; q++) if(equals.a[q].Dir==w.Dir && equals.a[q].TakenIdx<0 && equals.a[q].Idx==v.Idx) old=equals.a[q];
         if(old!=NULL) { old.P=w.Dir>0 ? MathMax(old.P,p) : MathMin(old.P,p); old.Idx=at; }
         else equals.Add(NewSwing(w.Dir,p,at,v.T));
         break;
        }
     }
  }

// every 5-min bar: has price reached a zone, its entry level, its stop, or resting liquidity?
void WatchZones(void)
  {
   for(int k=0; k<hunts.n; k++) { CSwing *w=hunts.a[k]; if(w.TakenIdx<0 && (w.Dir>0 ? bH>w.P : bL<w.P)) w.TakenIdx=h1.Last(); }
   for(int k=0; k<equals.n; k++) { CSwing *w=equals.a[k]; if(w.TakenIdx<0 && w.Dir*(BarHi(w.Dir)-w.P)>0) w.TakenIdx=h1.Last(); }
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      double x=z.Dir>0 ? bL : bH;
      bool first=!z.Tapped && z.Dir*(x-z.Near())<=0;
      if(first) z.Tapped=true;
      if(z.Dir*(x-(z.Overlap && TradeOverlap ? z.OvLevel() : z.Level))<0) z.Used=true;
      if(z.Dir*(x-z.Stop)<0) z.Dead=true;
      if(z.Dir*(x-z.Far())<=0 && !z.Filled) { z.Filled=true; if(z.Drawn) DrawZone(z); }     // filled: the box is not extended any more
      else if(first && z.Drawn && z.Plain==0) DrawZone(z);                                  // its name changes from untapped to tapped
     }
   if(drawOn) WatchGaps();
  }

void UpdateZones(void)
  {
   int i=h1.Last();
   CCandle *c=h1.Cs.a[i];
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      if(z.MssIdx<0 && z.MssP>0 && z.Dir*(c.C-z.MssP)>0) { z.MssIdx=i; z.TMss=c.T; }
     }
   for(int k=zones.n-1; k>=0; k--)
      if(zones.a[k].Dir*(c.C-zones.a[k].Far())<0 || i-zones.a[k].Idx>ZoneMaxAge) { EraseZone(zones.a[k]); zones.RemoveAt(k); }
   for(int k=hunts.n-1; k>=0; k--) if(i-hunts.a[k].Idx>300) hunts.RemoveAt(k);
   if(i>30)
     {
      NewFvg(i,-1); NewFvg(i,1);
      if(UseImbalance) { NewImbalance(i,-1); NewImbalance(i,1); }
     }

   // breaker block and FVG of the same move overlap
   for(int k=blocks.n-1; k>=0; k--)
      if(blocks.a[k].Dir*(c.C-blocks.a[k].F1)<0 || i-blocks.a[k].MssIdx>ZoneMaxAge) blocks.RemoveAt(k);
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      z.LegExt=z.LegExt==0 ? Hi(c,z.Dir) : z.Dir>0 ? MathMax(z.LegExt,c.H) : MathMin(z.LegExt,c.L);
      if(z.Overlap || z.Used) continue;
      for(int j=0; j<blocks.n; j++)
        {
         CBlock *b=blocks.a[j];
         if(b.Dir!=z.Dir || z.Idx<b.I3 || z.Idx>b.MssIdx+1) continue;
         double top=MathMin(z.Top,MathMax(b.F0,b.F1)),bot=MathMax(z.Bot,MathMin(b.F0,b.F1));
         if(top-bot<2*TickSize) continue;
         z.Overlap=true; z.OvTop=top; z.OvBot=bot; z.OvBlk=b;
         break;
        }
     }
  }

CSwing *LastSwing(const int side,const int before)
  {
   for(int k=h1.Sw.n-1; k>=0; k--)
     {
      CSwing *s=h1.Sw.a[k];
      if(s.Dir==side && !s.Minor && s.Idx<before) return(s);
     }
   return(NULL);
  }

void NewFvg(const int i,const int d)
  {
   double near=Hi(h1.Cs.a[i],-d),far=Hi(h1.Cs.a[i-2],d);
   if(d*(near-far)<MathMax(MinFvgAtr*h1.Atr,2*TickSize)) return;
   CSwing *org=LastSwing(-d,i);
   if(org==NULL) return;
   CZone *z=new CZone;
   poolZ.Add(z);
   nextId++;
   z.Id=nextId; z.Dir=d; z.Idx=i; z.Top=MathMax(near,far); z.Bot=MathMin(near,far); z.T=h1.Cs.a[i-2].T;

   // start of the move that left the gap
   double ext=org.P;
   int ei=org.Idx;
   for(int k=org.Idx; k<=i; k++) if(d*(ext-Hi(h1.Cs.a[k],-d))>0) { ext=Hi(h1.Cs.a[k],-d); ei=k; }
   z.OrgIdx=ei; z.Stop=ext-d*TickSize;

   // order block = last opposite candle before the displacement candle (i - 1)
   int ob=-1;
   for(int j=i-2; j>=MathMax(0,i-5) && ob<0; j--) if(d*(h1.Cs.a[j].C-h1.Cs.a[j].O)<0) ob=j;
   if(ob>=0)
     {
      double e=Hi(h1.Cs.a[ob],-d),w=Hi(h1.Cs.a[i-1],-d);
      for(int k=ob; k<=i-2; k++) e=d>0 ? MathMin(e,h1.Cs.a[k].L) : MathMax(e,h1.Cs.a[k].H);
      z.ObState=d*(w-e)<0 ? -1 : 1;    // displacement candle traded back through the order block: invalid
      z.ObExt=e; z.ObNear=far; z.TOb=h1.Cs.a[ob].T0;
      if(z.ObState<0) hunts.Add(NewSwing(-d,w,i,PointTime(i-1,-d)));
     }
   // stop behind the order block (including the wicks up to the FVG)
   for(int j=i-1; j>=MathMax(0,ei-3); j--)
      if(d*(h1.Cs.a[j].C-h1.Cs.a[j].O)<0)
        {
         double w=Hi(h1.Cs.a[j],-d);
         for(int k=j; k<=i; k++) w=d>0 ? MathMin(w,h1.Cs.a[k].L) : MathMax(w,h1.Cs.a[k].H);
         z.Stop=w-d*TickSize;
         break;
        }

   z.Level=near+(far-near)*EntryPct/100.0;
   if(UseBpr) FindBpr(z);

   // structure level of this move: a body close through it is the MSS
   CSwing *m=LastSwing(d,ei);
   if(m!=NULL)
     {
      z.MssP=m.P; z.TMssSwing=m.T;
      for(int k=ei; k<=i; k++) if(d*(h1.Cs.a[k].C-z.MssP)>0) { z.MssIdx=k; z.TMss=h1.Cs.a[k].T; break; }
     }
   zones.Add(z);
   if(drawOn && ShowFvg) gaps.Add(z);
   // a fresh FVG in the direction of a breaker: price should run further, so its last target moves out
   for(int k=0; k<pending.n; k++) ExtendBreaker(pending.a[k],d);
   if(live!=NULL) ExtendBreaker(live,d);
  }

// Balanced price range: an earlier gap of the opposite direction overlaps this FVG
void FindBpr(CZone *z)
  {
   int d=z.Dir;
   for(int j=z.Idx-1; j>=MathMax(2,z.Idx-BprLookback); j--)
     {
      double t=d>0 ? h1.Cs.a[j-2].L : h1.Cs.a[j].L;
      double b=d>0 ? h1.Cs.a[j].H : h1.Cs.a[j-2].H;
      if(t<=b) continue;
      double ot=MathMin(z.Top,t),ob=MathMax(z.Bot,b);
      if(ot-ob<2*TickSize) continue;
      z.Bpr=true; z.BprTop=ot; z.BprBot=ob; z.TBpr=h1.Cs.a[j-2].T;
      z.Level=d>0 ? ot+(ob-ot)*EntryPct/100.0 : ob+(ot-ob)*EntryPct/100.0;
      return;
     }
  }

// Volume imbalance: gap between the bodies of two neighbouring candles
void NewImbalance(const int i,const int d)
  {
   CCandle *p=h1.Cs.a[i-1];
   CCandle *c=h1.Cs.a[i];
   double far=d>0 ? MathMax(p.O,p.C) : MathMin(p.O,p.C),near=d>0 ? MathMin(c.O,c.C) : MathMax(c.O,c.C);
   if(d*(near-far)<MathMax(MinImbalanceAtr*h1.Atr,2*TickSize)) return;
   CSwing *org=LastSwing(-d,i);
   double ext=d>0 ? MathMin(p.L,c.L) : MathMax(p.H,c.H);
   int ei=i-1,k0=i-1;
   if(org!=NULL) k0=MathMax(org.Idx,i-12);
   for(int k=k0; k<=i; k++) if(d*(ext-Hi(h1.Cs.a[k],-d))>0) { ext=Hi(h1.Cs.a[k],-d); ei=k; }
   CZone *z=new CZone;
   poolZ.Add(z);
   nextId++;
   z.Id=nextId; z.Dir=d; z.Idx=i; z.Top=MathMax(near,far); z.Bot=MathMin(near,far); z.T=p.T; z.OrgIdx=ei; z.Vi=true; z.ObState=1;
   z.Stop=ext-d*TickSize; z.Level=near+(far-near)*EntryPct/100.0;
   zones.Add(z);
  }

//+------------------------------------------------------------------+
//| Entries                                                          |
//+------------------------------------------------------------------+
CSetup *NewSetup(const string model,const int id,const int dir,const double e,const double s,const double t1,const double t2)
  {
   CSetup *u=new CSetup(id,model,dir,h1.Last(),e,s,t1,t2);
   poolU.Add(u);
   return(u);
  }

// setups nobody refers to any more
void SweepSetups(void)
  {
   int m=0;
   for(int k=0; k<poolU.n; k++)
     {
      CSetup *u=poolU.a[k];
      if(u==live || u==working || u==boxSetup || u==shown || pending.Has(u)) { poolU.a[m]=u; m++; }
      else delete u;
     }
   poolU.n=m;
  }

// with the 4H trend anywhere; against it only from the outer half of the 4H range
bool SideOk(const int d,const double entry)
  {
   if(SideMode==3) return(true);
   if(trend==0) return(false);
   if(d==trend) return(true);
   if(SideMode!=2 || (rHigh==NULL && rLow==NULL)) return(false);
   double hi=0,lo=0;
   if(rHigh!=NULL) hi=rHigh.P; else hi=SinceBreak(1);
   if(rLow!=NULL) lo=rLow.P; else lo=SinceBreak(-1);
   return(d*(entry-0.5*(hi+lo))<=0);
  }

// the open side of a range that is not finished yet: most extreme price since the break
double SinceBreak(const int side)
  {
   double x=0;
   if(h4.Cur!=NULL) x=Hi(h4.Cur,side); else x=Hi(h1.Cs.a[h1.Last()],side);
   for(int k=MathMax(0,breakIdx+1); k<=h4.Last(); k++) x=side>0 ? MathMax(x,h4.Cs.a[k].H) : MathMin(x,h4.Cs.a[k].L);
   return(x);
  }

// last POI = no other unused zone of the same direction between this one and the start of the move
bool IsLastPoi(CZone *z)
  {
   double org=z.Dir>0 ? DBL_MAX : -DBL_MAX;
   for(int k=MathMax(0,MathMin(z.OrgIdx,h1.Last())); k<=z.Idx && k<h1.Cs.n; k++) org=z.Dir>0 ? MathMin(org,h1.Cs.a[k].L) : MathMax(org,h1.Cs.a[k].H);
   for(int k=0; k<zones.n; k++)
     {
      CZone *y=zones.a[k];
      if(y!=z && y.Dir==z.Dir && !y.Used && z.Dir*(z.Level-y.Level)>0 && z.Dir*(y.Level-org)>0) return(false);
     }
   return(true);
  }

// internal liquidity (a 1H swing) that is taken on the way into the zone
bool HasLiquidity(CZone *z)
  {
   for(int k=0; k<h1.Sw.n; k++)
     {
      CSwing *w=h1.Sw.a[k];
      if(!w.Minor && w.Dir==-z.Dir && w.Idx>z.Idx && z.Dir*(w.P-z.Stop)>0 && (w.TakenIdx<0 || w.TakenIdx>=h1.Last()-2)) return(true);
     }
   return(false);
  }

// nearest opposite untapped POI that pays at least MinRR, else the nearest resting 1H swing.
// Returns the target price, 0 = none; goal = index of the zone it belongs to, -1 = no zone
double FindTarget(const int d,const double entry,const double risk,int &goal)
  {
   double tp=0;
   goal=-1;
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      if(z.Dir==d || z.Tapped) continue;
      double p=z.Target(TargetPct);
      if(d*(p-entry)<MinRR*risk) continue;
      if(goal<0 || d*(tp-p)>0) { tp=p; goal=k; }
     }
   if(EqualTarget)
      for(int k=0; k<equals.n; k++)
        {
         CSwing *w=equals.a[k];
         if(w.Dir==d && w.TakenIdx<0 && d*(w.P-entry)>=MinRR*risk && (tp==0 || d*(tp-w.P)>0)) { tp=w.P; goal=-1; }
        }
   if(tp!=0) return(tp);
   for(int k=0; k<h1.Sw.n; k++)
     {
      CSwing *w=h1.Sw.a[k];
      if(!w.Minor && w.Dir==d && w.TakenIdx<0 && h1.Last()-w.Idx<200 && d*(w.P-entry)>=MinRR*risk && (tp==0 || d*(tp-w.P)>0)) tp=w.P;
     }
   return(tp);
  }

// untouched equal lows (highs) right at the stop: price is likely to fetch them first
bool EqualAtStop(const int d,const double entry,const double stop)
  {
   for(int k=0; k<equals.n; k++)
     {
      CSwing *e=equals.a[k];
      if(e.Dir==-d && e.TakenIdx<0 && d*(entry-e.P)>0 && d*(e.P-stop)>-0.5*h1.Atr) return(true);
     }
   return(false);
  }

// once per 1H candle: which zones are tradable now, and where are entry, stop and target?
void PlaceZoneOrders(void)
  {
   for(int k=pending.n-1; k>=0; k--) if(pending.a[k].Poi!=NULL) pending.RemoveAt(k);
   for(int k=0; k<zones.n; k++) { zones.a[k].Show=false; zones.a[k].Role=""; }
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      if(z.Used || z.Dead || !SideOk(z.Dir,z.Level) || (LastPoiOnly && !IsLastPoi(z)) || (SkipInvalidOb && z.ObState<0)) continue;
      bool mss=z.MssIdx>=0 && z.Idx-z.MssIdx<=1,liq=HasLiquidity(z);      // only gaps formed up to the MSS count
      string entryType=z.Overlap && TradeOverlap ? "C" : mss && TradeMssFvg ? "B" : liq && TradePoi ? "A" : "";
      string mark=entryType!="" ? entryType : z.Overlap ? "C" : liq ? "A" : mss ? "B" : "";
      if(mark=="") continue;

      int d=z.Dir,goal=-1;
      double entry=Tick(mark=="C" ? z.OvLevel() : z.Level),stop=Tick(z.Stop),risk=d*(entry-stop),tp=z.LegExt;
      if(risk<5*TickSize) continue;
      if(EqualGuard && EqualAtStop(d,entry,stop)) continue;
      if(mark=="C") { if(d*(tp-entry)<MinRR*risk) continue; }
      else { tp=FindTarget(d,entry,risk,goal); if(tp==0) continue; }
      z.Show=true; z.Role=mark;
      if(goal>=0) zones.a[goal].Show=true;
      if(entryType=="") continue;
      tp=Tick(tp);
      CSetup *u=NewSetup(entryType,z.Id,d,entry,stop,tp,tp);
      u.Poi=z;
      if(goal>=0) u.Goal=zones.a[goal];
      pending.Add(u);
     }
  }

bool FreshBreak(void) { return(h4.Last()-breakIdx<PullbackWait); }

// Pullback in the 4H trend: the previous 1H candle closed on the trend side of the EMA, this one dipped to the EMA
// and closed back on the trend side in trend colour. Entry at the next open, stop 2 x ATR (or behind the candle), target 3R / 12R.
void RunPullback(void)
  {
   int i=h1.Last(),d=trend;
   CCandle *c=h1.Cs.a[i];
   double prev=ema;
   ema=ema==0 ? c.C : ema+(c.C-ema)*2.0/(PullbackEma+1);
   if(drawOn && ShowEma && TradePullback && prev>0 && i>0)      // the names are re-used, so only the last 120 pieces of the line stay on the chart
      DrawLine("ema"+IntegerToString(i%120),h1.Cs.a[i-1].T,prev,c.T,ema,EmaColor,STYLE_SOLID,0);
   for(int k=pending.n-1; k>=0; k--) if(pending.a[k].Model=="E") pending.RemoveAt(k);
   if(!TradePullback || d==0 || i<30) return;

   if(FreshBreak()) return;                                     // right after a 4H break many pullbacks fail: let the new direction prove itself first
   if(d*(h1.Cs.a[i-1].C-prev)<=0) return;                       // was not on the trend side before
   if(d*(Hi(c,-d)-ema)>0) return;                               // did not reach the EMA
   if(d*(c.C-ema)<=0 || d*(c.C-c.O)<=0) return;                 // no rejection candle

   double risk=MathMax(PullbackStopAtr*h1.Atr,d*(c.C-Hi(c,-d))+TickSize);
   double entry=c.C+d*3*TickSize;                               // limit 3 ticks through the market: fills at once, but never far away
   double tp=Tick(c.C+d*(HoldOvernight ? OvernightTargetR : PullbackTargetR)*risk);
   nextId++;
   pending.Add(NewSetup("E",nextId,d,Tick(entry),Tick(entry-d*risk),tp,tp));
  }

// Breaker structure, four points in strict order:
//   sell:  High -> Low  -> Higher High -> Lower Low      buy:  Low -> High -> Lower Low -> Higher High
// Point 1 = a swing, point 2 = the extreme between 1 and 3, point 3 trades beyond point 1, point 4 trades beyond point 2.
void RunBreaker(CBrk *s)
  {
   int i=h1.Last(),d=s.Dir;
   CCandle *c=h1.Cs.a[i];
   if(s.Armed && d*(s.P3-Hi(c,-d))>0) { s.P3=Hi(c,-d); s.I3=i; }
   if(s.Outer!=NULL) { if(d*(s.Outer.P3-Hi(c,-d))>0) { s.Outer.P3=Hi(c,-d); s.Outer.I3=i; } }

   // point 3: this candle took out a resting swing. Use the most recent one; an older one never replaces a newer pattern.
   CSwing *p1=NULL;
   for(int k=h1.Sw.n-1; k>=0 && p1==NULL; k--)
      if(h1.Sw.a[k].Dir==-d && !h1.Sw.a[k].Minor && h1.Sw.a[k].TakenIdx==i) p1=h1.Sw.a[k];
   if(p1!=NULL)
     {
      if(!(s.Armed && p1.Idx<s.I1))
        {
         int p2=-1;
         double x=0;
         for(int k=p1.Idx+1; k<i; k++) if(p2<0 || d*(Hi(h1.Cs.a[k],d)-x)>0) { p2=k; x=Hi(h1.Cs.a[k],d); }
         if(p2>=0)
           {
            // a small swing inside the move must not erase a bigger pattern that already has a valid block
            if(s.Armed && p1.Idx!=s.I1 && HasBlock(s))
              {
               CBrk *o=new CBrk(d);
               o.Armed=true; o.P1=s.P1; o.P2=s.P2; o.P3=s.P3; o.I1=s.I1; o.I2=s.I2; o.I3=s.I3;
               s.Drop();
               s.Outer=o;
              }
            s.Armed=true;
            s.P1=p1.P; s.I1=p1.Idx;
            s.P2=x; s.I2=p2;
            s.P3=Hi(c,-d); s.I3=i;
           }
        }
     }
   bool made=false;
   if(s.Armed) made=Point4(s,c,i);
   if(made) s.Drop();
   else
      if(s.Outer!=NULL) { Point4(s.Outer,c,i); if(!s.Outer.Armed) s.Drop(); }
  }

// point 4: price trades beyond point 2. Returns true when this made a valid breaker.
bool Point4(CBrk *s,CCandle *c,const int i)
  {
   int d=s.Dir;
   // points 3 and 4 inside one candle: only valid if point 3 printed first
   bool order=i>s.I3 || PointTime(i,-d)<PointTime(i,d);
   if(order && d*(Hi(c,d)-s.P2)>0) { s.Armed=false; return(NewBreaker(s)); }
   if(i-s.I3>BreakerMaxBars) s.Armed=false;
   return(false);
  }

// Breaker block = last candle(s) that built point 2, measured body to body (down candles for a sell, up candles for a buy).
// It is always older than the MSS, so it is marked as soon as point 3 exists. The caller owns the result.
CBlock *FindBlock(CBrk *s)
  {
   int d=s.Dir,e=-1;
   for(int k=s.I2; k>=MathMax(s.I1,s.I2-5) && e<0; k--) if(d*(h1.Cs.a[k].C-h1.Cs.a[k].O)>0) e=k;
   if(e<0) return(NULL);
   int b=e;
   if(BreakerMergeRun) while(b>s.I1 && e-b<5 && d*(h1.Cs.a[b-1].C-h1.Cs.a[b-1].O)>0) b--;
   double f0=h1.Cs.a[e].C,f1=h1.Cs.a[b].O;
   if(d*(f0-f1)<BreakerMinBodyAtr*h1.Atr) return(NULL);         // too small: noise
   bool failed=!BreakerMustFail;
   for(int k=e+1; k<=h1.Last() && !failed; k++) if(d*(h1.Cs.a[k].C-f1)<0) failed=true;
   if(!failed) return(NULL);                                    // the order block never failed, so it is no breaker
   CBlock *q=new CBlock;
   q.Dir=d; q.I3=s.I3; q.MssIdx=h1.Last(); q.F0=f0; q.F1=f1; q.T=h1.Cs.a[b].T0;
   return(q);
  }

bool HasBlock(CBrk *s)
  {
   CBlock *b=FindBlock(s);
   if(b==NULL) return(false);
   delete b;
   return(true);
  }

bool NewBreaker(CBrk *s)
  {
   CBlock *b=FindBlock(s);
   if(b==NULL) return(false);
   poolB.Add(b);
   blocks.Add(b);
   int d=b.Dir;
   double entry=Tick(b.Fib(0.5)),stop=Tick(b.F1-d*(TickSize+BreakerStopAtr*h1.Atr));
   if(d*(entry-stop)<5*TickSize || d*(bC-entry)<=0) return(true);
   nextId++;
   b.Id=nextId; b.Stop=stop;
   b.Gap=OverlapGap(b);
   b.Tradable=!HoldOvernight && SideOk(d,entry) && (!BreakerNeedFvg || b.Gap!=NULL);     // overnight a breaker trade would block bigger ones
   CSetup *u=NewSetup("D",b.Id,d,entry,stop,Tick(b.Fib(-BreakerTp1Fib)),Tick(b.Fib(-BreakerTp2Fib)));
   u.Blk=b;
   for(int k=0; k<zones.n; k++) if(zones.a[k].Dir==d && zones.a[k].Idx>=s.I3) { ExtendBreaker(u,d); break; }
   if(drawOn) MarkBreaker(b);
   if(TradeBreaker && b.Tradable) pending.Add(u);
   return(true);
  }

// an FVG left by the move from point 3 to point 4 lies (partly) inside the breaker block
CZone *OverlapGap(CBlock *b)
  {
   double top=MathMax(b.F0,b.F1),bot=MathMin(b.F0,b.F1);
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      if(z.Dir==b.Dir && z.Idx>=b.I3 && MathMin(z.Top,top)>MathMax(z.Bot,bot)) return(z);
     }
   return(NULL);
  }

void ExtendBreaker(CSetup *u,const int d)
  {
   if(BreakerExtFib<=BreakerTp2Fib || u.Model!="D" || u.Dir!=d || u.Blk==NULL) return;
   if(u.Blk.Ext) return;
   u.Blk.Ext=true;
   u.Tp2=Tick(u.Blk.Fib(-BreakerExtFib));
   if(u==live && posDir!=0 && workLots[1]>0) wantTp2=u.Tp2;
  }

//+------------------------------------------------------------------+
//| Account, position and limits                                     |
//+------------------------------------------------------------------+
double ClosedPnl(void) { return(AccountInfoDouble(ACCOUNT_BALANCE)-base); }

// $ that one lot makes when the price moves by 1.0
double PointValue(void)
  {
   double v=0;
   if(OrderCalcProfit(ORDER_TYPE_BUY,_Symbol,1.0,bC,bC+1.0,v) && v>0) return(v);
   double size=SymbolInfoDouble(_Symbol,SYMBOL_TRADE_TICK_SIZE);
   return(size>0 ? SymbolInfoDouble(_Symbol,SYMBOL_TRADE_TICK_VALUE)/size : 0);
  }

double OpenPnl(const double price) { return(posDir==0 ? 0.0 : posDir*(price-posPrice)*posLots*PointValue()); }

double Price(const double p)
  {
   double step=SymbolInfoDouble(_Symbol,SYMBOL_TRADE_TICK_SIZE);
   return(step>0 ? NormalizeDouble(MathRound(p/step)*step,_Digits) : NormalizeDouble(p,_Digits));
  }

void ReadPosition(void)
  {
   double v=0,w=0;
   posDir=0; posLots=0; posPrice=0; posSl=0; posTp=0; posTicket=0; posTime=0; foreignPos=false;
   for(int k=PositionsTotal()-1; k>=0; k--)
     {
      ulong t=PositionGetTicket(k);
      if(t==0 || PositionGetString(POSITION_SYMBOL)!=_Symbol) continue;
      if(PositionGetInteger(POSITION_MAGIC)!=Magic) { foreignPos=true; continue; }
      double lots=PositionGetDouble(POSITION_VOLUME);
      v+=lots; w+=lots*PositionGetDouble(POSITION_PRICE_OPEN);
      posDir=PositionGetInteger(POSITION_TYPE)==POSITION_TYPE_BUY ? 1 : -1;
      posSl=PositionGetDouble(POSITION_SL); posTp=PositionGetDouble(POSITION_TP); posTicket=t;
      posTime=(datetime)PositionGetInteger(POSITION_TIME);
     }
   if(v>0) { posLots=v; posPrice=w/v; }
  }

void CountTrade(void)
  {
   if(workUsed) return;
   workUsed=true;                      // never enter twice on one order
   tradesToday++;
   SaveWeek();
  }

// has the position just been opened or closed?
void TrackFill(void)
  {
   bool flat=posDir==0;
   if(flat) { closing=false; wantStop=0; wantTp2=0; }
   if(!flat && lastFlat)
     {
      CountTrade();
      boxSetup=live; fillPrice=posPrice;
      SaveTrade();
     }
   if(flat && lastFlat && !workUsed)   // filled and already stopped out between two ticks
      for(int leg=0; leg<2; leg++)
        {
         ulong t=legTicket[leg];
         if(t==0 || OrderSelect(t)) continue;
         if(HistoryOrderSelect(t) && HistoryOrderGetInteger(t,ORDER_STATE)==ORDER_STATE_FILLED) { CountTrade(); justClosed=true; }
        }
   lastFlat=flat;
  }

// where the day started: the closed profit, or closed plus open profit when that was higher
double DayStart(void) { return(DailyLossType==DAY_HIGHEST ? MathMax(sessStartPnl,sessStartEq) : sessStartPnl); }
// 3% "from the balance" gets smaller when the balance at the start of the day is below the account size
double DayLimit(void)
  {
   if(dayLimit<=0 || DailyLossType!=DAY_BALANCE) return(dayLimit);
   return(MathMax(1.0,dayLimit+MathMin(0.0,sessStartPnl)*DailyLossPct/100.0));
  }
double LossFloor(void) { return(MaxLossType==LOSS_FIXED ? -maxLimit : MathMax(peakEodPnl,0.0)-maxLimit); }

// on every tick while a trade is open
void WatchPosition(void)
  {
   datetime ny=ToNy(TimeCurrent());
   if(!closing)
     {
      if(!HoldOvernight && ny>=closeEt && (long)ny-(long)lastEt<=3600) closing=true;
      double eq=AccountInfoDouble(ACCOUNT_EQUITY)-base;
      if(DailyLossType!=DAY_CLOSED && dayLimit>0 && eq-DayStart()<=-DayLimit()) { closing=true; Print("MgcIctBias: daily loss limit reached, the trade is closed."); }
      if(limitsOn && !sizeBad)
        {
         if(maxLimit>0 && eq<=LossFloor()) { closing=true; halted=true; guardMsg="maximum loss limit reached"; Print("MgcIctBias: maximum loss limit reached, the trade is closed and the bot stops."); }
         if(StopAtProfit>0 && eq>=StopAtProfit) closing=true;       // the bot stops for good only once the closed profit is there
        }
     }
   if(closing) ClosePosition(); else MoveStops();
  }

void ClosePosition(void)
  {
   if(TimeCurrent()<nextClose) return;
   nextClose=(datetime)((long)TimeCurrent()+2);
   for(int k=PositionsTotal()-1; k>=0; k--)
     {
      ulong t=PositionGetTicket(k);
      if(t==0 || PositionGetString(POSITION_SYMBOL)!=_Symbol || PositionGetInteger(POSITION_MAGIC)!=Magic) continue;
      if(!trade.PositionClose(t,(ulong)MaxSlippage)) Print("MgcIctBias: the trade could not be closed yet: ",trade.ResultRetcodeDescription());
     }
  }

// brings a new stop or second target to the broker, again and again until it is accepted
void MoveStops(void)
  {
   if((wantStop==0 && wantTp2==0) || TimeCurrent()<nextStop) return;
   bool done=true;
   double half=SymbolInfoDouble(_Symbol,SYMBOL_TRADE_TICK_SIZE)/2;
   for(int k=PositionsTotal()-1; k>=0; k--)
     {
      ulong t=PositionGetTicket(k);
      if(t==0 || PositionGetString(POSITION_SYMBOL)!=_Symbol || PositionGetInteger(POSITION_MAGIC)!=Magic) continue;
      double sl=PositionGetDouble(POSITION_SL),tp=PositionGetDouble(POSITION_TP),newSl=sl,newTp=tp;
      if(wantStop>0 && (sl==0 || posDir*(wantStop-sl)>half)) newSl=Price(wantStop);
      if(wantTp2>0 && t==legTicket[1] && MathAbs(wantTp2-tp)>half) newTp=Price(wantTp2+(posDir>0 ? 0 : workAdj));
      if(MathAbs(newSl-sl)<half && MathAbs(newTp-tp)<half) continue;
      double now=posDir>0 ? SymbolInfoDouble(_Symbol,SYMBOL_BID) : SymbolInfoDouble(_Symbol,SYMBOL_ASK);
      if(newSl!=sl && posDir*(now-newSl)<=0) { closing=true; return; }         // price is already through the new stop
      if(!trade.PositionModify(t,newSl,newTp)) done=false;
     }
   if(done) { wantStop=0; wantTp2=0; }
   else nextStop=(datetime)((long)TimeCurrent()+2);
  }

//+------------------------------------------------------------------+
//| Time rules                                                       |
//+------------------------------------------------------------------+
bool InPause(const datetime et,const int from,const int to)
  {
   int t=Hm(et);
   return(from!=to && (from<to ? t>=from && t<to : t>=from || t<to));
  }

bool InWindow(const datetime et)
  {
   int t=Hm(et);
   if(!HoldOvernight && (long)et+300>(long)closeEt) return(false);     // an order placed now stays in the market for one 5-min bar
   return(EntryStart<=EntryEnd ? (t>=EntryStart && t<EntryEnd) : (t>=EntryStart || t<EntryEnd));
  }

// ---- closing time: the firm's limit minus a few minutes, earlier on days with a short session ----
bool EarlyClose(const datetime day)
  {
   if(extraClose.Has(day)) return(true);
   MqlDateTime x;
   TimeToStruct(day,x);
   int w=DayOf(day);
   // Columbus Day and Veterans Day are bank holidays on which futures trade as usual
   if(holidays.Has(day) && x.mon!=10 && !(x.mon==11 && x.day<20)) return(true);
   if(x.mon==11 && w==5 && x.day>=23 && x.day<=29) return(true);       // day after Thanksgiving
   if(x.mon==12 && x.day==24) return(true);
   return(x.mon==7 && x.day==3 && w!=5);                               // a Friday 3 July is the holiday itself
  }

void SetCloseTime(void)
  {
   datetime day=DateOf(sessionEnd);
   int t=EarlyFlatTime>0 && EarlyClose(day) ? MathMin(FlatTime,EarlyFlatTime) : FlatTime;
   closeEt=(datetime)((long)day+HmSec(t)-CloseMinutesBefore*60);
  }

// "2027-07-02" -> date, 0 = not a date
datetime ReadDate(const string s)
  {
   if(StringLen(s)<10) return(0);
   int y=(int)StringToInteger(StringSubstr(s,0,4)),m=(int)StringToInteger(StringSubstr(s,5,2)),day=(int)StringToInteger(StringSubstr(s,8,2));
   if(y<2000 || y>2100 || m<1 || m>12 || day<1 || day>31) return(0);
   return(MkDate(y,m,day));
  }

void ReadExtraClose(void)
  {
   extraClose.Clear();
   string s=ExtraEarlyClose,part[];
   StringReplace(s,","," ");
   StringReplace(s,";"," ");
   int n=StringSplit(s,' ',part);
   for(int k=0; k<n; k++)
     {
      if(part[k]=="") continue;
      datetime day=ReadDate(part[k]);
      if(day>0) extraClose.Add(day);
      else Print("MgcIctBias: early-close day \"",part[k],"\" is not a date like 2027-07-02 and is ignored.");
     }
  }

// symbols with an end date (futures): stop some days before
bool ContractEnds(const datetime et)
  {
   long x=SymbolInfoInteger(_Symbol,SYMBOL_EXPIRATION_TIME);
   if(DaysBeforeContract<=0 || x<=0) return(false);
   return((long)et>=(long)ToNy((datetime)x)-DaysBeforeContract*86400);
  }

// reasons to close a trade that would otherwise stay open overnight
bool MustClose(const datetime et)
  {
   if(!HoldOvernight) return(false);
   int t=Hm(et);
   if(FlatBeforeWeekend && DayOf(sessionEnd)==5 && t>=1645 && t<1800) return(true);
   if(CloseInCpiWeek && cpiWeeks.Has(WeekOf(sessionEnd))) return(true);
   return(!inTester && ContractEnds(et));
  }

void ManagePosition(const datetime et,const bool act)
  {
   if(!act || justOpened) return;
   if(posDir==0)
     {
      if(prevPos!=0) live=NULL;
      return;
     }
   if(closing || (!HoldOvernight && et>=closeEt) || MustClose(et)) { closing=true; return; }
   if(NewsFilter && NewsCloseBefore>0 && NewsNear(et,NewsCloseBefore,0)>=0) { closing=true; return; }
   if(live==NULL) return;
   // far enough in profit -> stop just past the entry, so a winner cannot turn into a full loss
   if(BreakevenAtR>0 && !beDone && live.Dir*(bC-posPrice)>=BreakevenAtR*live.Risk())
     {
      wantStop=Tick(posPrice+live.Dir*5*TickSize);
      beDone=true;
      curStop=wantStop;
     }
   // leg 1 closed at TP1 -> protect leg 2
   if(BreakevenAfterTp1 && !beDone && workLots[1]>0 && posLots<=workLots[1]+0.000001 && live.Dir*(bC-posPrice)>0)
     {
      wantStop=Tick(posPrice);
      beDone=true;
      curStop=wantStop;
     }
  }

//+------------------------------------------------------------------+
//| Weekly trade                                                     |
//+------------------------------------------------------------------+
// Some prop firms close an account that has no trade in a calendar week. Last weekday of this week on which gold trades
// normally. Forex Factory does not list Good Friday as a US bank holiday.
datetime LastTradeDay(void)
  {
   datetime d=(datetime)((long)WeekOf(sessionEnd)+5*86400);
   while(DayOf(d)>1 && (holidays.Has(d) || d==GoodFriday(YearOf(d)))) d=(datetime)((long)d-86400);
   return(d);
  }

datetime GoodFriday(const int y)
  {
   int a=y%19,b=y/100,c=y%100,h=(19*a+b-b/4-(b-(b+8)/25+1)/3+15)%30;
   int l=(32+2*(b%4)+2*(c/4)-h-c%4)%7,n=h+l-7*((a+11*h+22*l)/451)+114;
   return((datetime)((long)MkDate(y,n/31,n%31+1)-2*86400));
  }

bool TradedThisWeek(void) { return(weekDone==WeekOf(sessionEnd)); }

// No trade yet on the last trading day of the week: from now on one trade is needed
bool WeekTradeDue(const datetime et)
  {
   return(WeeklyTrade && !HoldOvernight && !TradedThisWeek() && (long)et>=(long)LastTradeDay()+HmSec(WeeklyTradeTime));
  }

// A real trade, not a quick in and out: 4H direction, stop and target like the pullback entry, small risk
CSetup *WeekSetup(void)
  {
   int d=trend!=0 ? trend : bC>ema ? 1 : bC<ema ? -1 : 0;
   if(d==0 || h1.Atr<=0) return(NULL);
   double entry=Tick(bC+d*3*TickSize);
   double risk=MathMin(PullbackStopAtr*h1.Atr,WeeklyTradeRisk/ContractOz),tp=Tick(entry+d*PullbackTargetR*risk);
   nextId++;
   return(NewSetup("W",nextId,d,entry,Tick(entry-d*risk),tp,tp));
  }

//+------------------------------------------------------------------+
//| Orders                                                           |
//+------------------------------------------------------------------+
double LotStep(void) { double s=SymbolInfoDouble(_Symbol,SYMBOL_VOLUME_STEP); return(s>0 ? s : 0.01); }
double LotMin(void) { double s=SymbolInfoDouble(_Symbol,SYMBOL_VOLUME_MIN); return(s>0 ? s : 0.01); }
double LotDown(const double x) { double s=LotStep(); return(NormalizeDouble(MathFloor(x/s+0.0000001)*s,8)); }
double ContractLots(void) { double s=SymbolInfoDouble(_Symbol,SYMBOL_TRADE_CONTRACT_SIZE); return(ContractOz/(s>0 ? s : 100.0)); }

bool Hedging(void) { return(AccountInfoInteger(ACCOUNT_MARGIN_MODE)==ACCOUNT_MARGIN_MODE_RETAIL_HEDGING); }

// Loss per trade at a closed profit: more once enough profit is closed, less again when the profit falls below that.
// The second raise counts only while the first one is switched on.
double RiskAt(const double pnl)
  {
   double r=RiskPerTrade;
   if(LotMode!=LOTS_AUTO || RaiseAtProfit<=0) return(r);
   if(pnl>=RaiseAtProfit) r=MathMax(r,RaisedRisk);
   if(RaiseAtProfit2>0 && pnl>=RaiseAtProfit2) r=MathMax(r,RaisedRisk2);
   return(r);
  }
double RiskNow(void) { return(RiskAt(ClosedPnl())); }

// Status box: the next raise, or the step back when there is no higher one. "" = the loss per trade never changes
string RiskStep(void)
  {
   double p=ClosedPnl(),now=RiskAt(p),up=0,down=0;
   double at[2]; at[0]=RaiseAtProfit; at[1]=RaiseAtProfit2;
   for(int k=0; k<2; k++)
     {
      if(at[k]<=0) continue;
      if(at[k]>p && RiskAt(at[k])>now && (up==0 || at[k]<up)) up=at[k];
      if(at[k]<=p && RiskAt(at[k]-0.01)<now && at[k]>down) down=at[k];
     }
   if(up>0) return(Money(RiskAt(up))+" from "+Plus(up));
   if(down>0) return(Money(RiskAt(down-0.01))+" below "+Plus(down));
   return("");
  }

// Lots for this setup: q1 closes at the first target, q2 at the second. Returns a reason when there is no trade, "" = fine
string Size(CSetup *u,const double room,const bool weekly,const double adj,double &q1,double &q2)
  {
   bool split=u.Tp2!=u.Tp1 && Hedging();
   q1=0; q2=0;
   if(LotMode==LOTS_NINJA)
     {
      double unit=ContractLots(),per=u.Risk()*ContractOz;                      // as in NinjaTrader: whole contracts, $ per ounce
      int qty=(int)MathMin(MathFloor(MaxLots/unit+0.0000001),MathFloor(MathMin(RiskPerTrade,room)/per));
      // wide stops (gold in 2026): one contract is still allowed up to its own limit
      if(qty<1 && per<=MathMin(OneContractMaxRisk,room)) qty=1;
      if(weekly) qty=(int)MathMin(qty,1);
      if(qty<1) return(room<MathMin(per,OneContractMaxRisk) ? "too little left under the daily or maximum loss limit" : "stop too wide for risk budget");
      int two=split ? qty/2 : 0;
      q1=LotDown((qty-two)*unit); q2=LotDown(two*unit);
      if(q1<LotMin()) return("the smallest lot of this symbol is too large");
      return("");
     }
   double value=PointValue();
   if(value<=0) return("no price data for the lot calculation");
   double risk=RiskNow(),lots=MathMin(MaxLots,MathMin(weekly ? MathMin(WeeklyTradeRisk,risk) : risk,room)/((u.Risk()+adj)*value));
   lots=LotDown(MathMin(lots,SymbolInfoDouble(_Symbol,SYMBOL_VOLUME_MAX)));
   if(lots<LotMin()) return(room<risk ? "too little left under the daily or maximum loss limit" : "stop too wide: raise the loss per trade");
   if(split) { q2=LotDown(lots/2); if(q2<LotMin()) q2=0; }
   q1=NormalizeDouble(lots-q2,8);
   return("");
  }

void ManageOrders(const datetime et,const bool act)
  {
   for(int k=pending.n-1; k>=0; k--)
     {
      CSetup *u=pending.a[k];
      bool fresh=u.Fresh,brk=u.Model=="D";
      u.Fresh=false;
      int age=h1.Last()-u.BornIdx;
      bool stopHit=!fresh && u.Dir*(BarHi(-u.Dir)-u.Stop)<=0;
      // Target reached before the limit order was filled: the move happened without us, cancel the order.
      // Breaker: TP2 counts, from the moment the order exists (or if price already closed beyond it).
      bool tpHit=!brk ? u.Dir*(BarHi(u.Dir)-u.Tp1)>=0 : CancelBreakerAtTp2 && u.Dir*((fresh ? bC : BarHi(u.Dir))-u.Tp2)>=0;
      bool filled=act && u==live && posDir!=0;
      bool usedUp=!fresh && u.Dir*(BarHi(-u.Dir)-u.Entry)<0;           // price already traded through the level
      bool old=brk ? age>BreakerPendingBars : u.Model=="E" && (age>0 || trend!=u.Dir);
      if(old || stopHit || tpHit || filled || usedUp) pending.RemoveAt(k);
     }
   if(!act) return;

   working=NULL;
   if(!halted) guardMsg="";
   if(posDir!=0 || justClosed || halted) return;
   if(clockBad) { guardMsg="THE CLOCK OF THIS PC DOES NOT FIT THE PRICE HISTORY. Check time and time zone: no trades"; return; }
   if(sizeBad) { guardMsg="THE ACCOUNT SIZE SETTING ("+Money(AccountSize)+") DOES NOT FIT THE BALANCE. Correct it: no trades"; return; }
   if(HoldOvernight && foreignPos) { guardMsg="THE ACCOUNT HAS AN OPEN TRADE THE BOT DOES NOT MANAGE. No new trades until it is closed"; return; }
   if(!InWindow(et)) return;
   if(HoldOvernight && !inTester && ContractEnds(et)) { guardMsg="this symbol expires soon: put the bot on the next contract"; return; }
   if(!inTester && (TerminalInfoInteger(TERMINAL_TRADE_ALLOWED)==0 || MQLInfoInteger(MQL_TRADE_ALLOWED)==0)) { guardMsg="ALGO TRADING IS OFF. Switch it on in the toolbar and in the settings of the bot"; return; }
   bool weekly=WeekTradeDue(et);       // quiet hours, CPI week and consolidation do not stop the weekly trade; news and holidays do
   if(!weekly && (InPause(et,PauseStart,PauseEnd) || InPause(et,Pause2Start,Pause2End))) { guardMsg="quiet hours: no trades"; return; }
   if(!weekly && SkipMonday && DayOf(sessionEnd)==1) { guardMsg="Monday: no trades"; return; }
   string nb=NewsBlock(et,weekly);
   if(nb!="") { guardMsg=nb; return; }
   if(consolidating && !weekly) { guardMsg="consolidation: no trades"; return; }

   // --- prop-firm guard: never submit an order whose full stop would break a limit
   double pnl=ClosedPnl(),risk=RiskNow();
   if(risk!=lastRisk)
     {
      if(lastRisk>0) Print("MgcIctBias: closed profit ",Plus(pnl),", loss per trade is now ",Money(risk),".");
      lastRisk=risk;
     }
   if(limitsOn && StopAtProfit>0 && pnl>=StopAtProfit) { halted=true; guardMsg="profit target reached"; return; }
   if(limitsOn && maxLimit>0 && pnl<=LossFloor()) { halted=true; guardMsg="maximum loss limit reached"; return; }
   if(tradesToday>=MaxTradesPerDay) { guardMsg="max trades today"; return; }

   CSetup *pick=NULL;
   for(int k=0; k<pending.n; k++)
     {
      if(pick==NULL) pick=pending.a[k];
      else if(MathAbs(bC-pending.a[k].Entry)<MathAbs(bC-pick.Entry)) pick=pending.a[k];
     }
   if(weekly) pick=WeekSetup();
   if(pick==NULL) return;

   double room=DBL_MAX;                // what may still be lost today / in total
   if(dayLimit>0) room=MathMin(room,DayLimit()+pnl-DayStart());
   if(limitsOn && maxLimit>0) room=MathMin(room,pnl-LossFloor());

   // the same order is still waiting: leave it alone
   bool same=!workUsed && sentId==pick.Id && sentEntry==pick.Entry && sentStop==pick.Stop && sentTp1==pick.Tp1 && sentTp2==pick.Tp2 && (legTicket[0]!=0 || legTicket[1]!=0);
   double adj=same ? workAdj : SpreadNow(),q1=0,q2=0;
   string why=Size(pick,room,weekly,adj,q1,q2);
   if(why!="") { guardMsg=why; return; }

   working=pick; live=pick; curStop=pick.Stop; beDone=false; wantStop=0; wantTp2=0; workUsed=false; nextTry=0;
   if(same && q1==workLots[0] && q2==workLots[1]) return;
   workLots[0]=q1; workLots[1]=q2; workAdj=adj; legTicket[0]=0; legTicket[1]=0;
   sentId=pick.Id; sentEntry=pick.Entry; sentStop=pick.Stop; sentTp1=pick.Tp1; sentTp2=pick.Tp2;
  }

// Spread to add to an order: the usual one, but never more than the spread right now
double SpreadNow(void)
  {
   if(!SpreadAdjust) return(0);
   double s=SymbolInfoDouble(_Symbol,SYMBOL_ASK)-SymbolInfoDouble(_Symbol,SYMBOL_BID);
   return(MathMax(0.0,avgSpread>0 ? MathMin(s,avgSpread) : s));
  }

void DeleteOrders(const ulong keep1,const ulong keep2)
  {
   for(int k=OrdersTotal()-1; k>=0; k--)
     {
      ulong t=OrderGetTicket(k);
      if(t==0 || t==keep1 || t==keep2 || OrderGetString(ORDER_SYMBOL)!=_Symbol || OrderGetInteger(ORDER_MAGIC)!=Magic) continue;
      trade.OrderDelete(t);
     }
  }

// Once per 5-min bar: an order lives as long as its setup. It also expires by itself 15 minutes after the bot was last
// alive, so nothing is filled while the PC is off.
void SyncOrders(void)
  {
   if(working==NULL || posDir!=0) { DeleteOrders(0,0); legTicket[0]=posDir!=0 ? legTicket[0] : 0; legTicket[1]=posDir!=0 ? legTicket[1] : 0; return; }
   DeleteOrders(legTicket[0],legTicket[1]);
   for(int leg=0; leg<2; leg++)
     {
      if(legTicket[leg]==0) continue;
      if(!OrderSelect(legTicket[leg])) { legTicket[leg]=0; continue; }          // expired or deleted by hand: place it again
      if(!inTester && ExpiryAllowed()) trade.OrderModify(legTicket[leg],OrderGetDouble(ORDER_PRICE_OPEN),OrderGetDouble(ORDER_SL),OrderGetDouble(ORDER_TP),ORDER_TIME_SPECIFIED,Expiry());
     }
  }

bool     ExpiryAllowed(void) { return((SymbolInfoInteger(_Symbol,SYMBOL_EXPIRATION_MODE)&SYMBOL_EXPIRATION_SPECIFIED)!=0); }
datetime Expiry(void) { return((datetime)((long)TimeCurrent()+900)); }

// Brings the waiting setup into the market: at once when the price is there, otherwise as a limit order. Tried again on
// later ticks when the broker refuses it, for example because the price is too close for a limit order.
void ServeOrder(void)
  {
   if(working==NULL || workUsed || TimeCurrent()<nextTry) return;
   if((legTicket[0]!=0 || workLots[0]<=0) && (legTicket[1]!=0 || workLots[1]<=0)) return;
   double ask=SymbolInfoDouble(_Symbol,SYMBOL_ASK),bid=SymbolInfoDouble(_Symbol,SYMBOL_BID);
   if(ask<=0 || bid<=0) return;
   int d=working.Dir;
   double px=Price(working.Entry+(d>0 ? workAdj : 0)),sl=Price(working.Stop+(d>0 ? 0 : workAdj));
   double gap=(double)SymbolInfoInteger(_Symbol,SYMBOL_TRADE_STOPS_LEVEL)*_Point;
   bool hit=d>0 ? ask<=px : bid>=px;
   if(hit && (d>0 ? bid-sl<=gap : sl-ask<=gap)) { workUsed=true; return; }     // price has already run to the stop: this order is over
   if(!hit && d*((d>0 ? ask : bid)-px)<gap) return;                            // too close for a limit order: wait for the price
   bool timed=!inTester && ExpiryAllowed();
   for(int leg=0; leg<2; leg++)
     {
      if(workLots[leg]<=0 || legTicket[leg]!=0) continue;
      double tp=Price((leg==0 ? working.Tp1 : working.Tp2)+(d>0 ? 0 : workAdj));
      string note="MgcIct "+working.Model+IntegerToString(leg+1);
      bool ok=false;
      if(hit) ok=d>0 ? trade.Buy(workLots[leg],_Symbol,0,sl,tp,note) : trade.Sell(workLots[leg],_Symbol,0,sl,tp,note);
      else
        {
         ENUM_ORDER_TYPE_TIME life=timed ? ORDER_TIME_SPECIFIED : ORDER_TIME_GTC;
         datetime till=timed ? Expiry() : 0;
         ok=d>0 ? trade.BuyLimit(workLots[leg],px,_Symbol,sl,tp,life,till,note) : trade.SellLimit(workLots[leg],px,_Symbol,sl,tp,life,till,note);
        }
      uint rc=trade.ResultRetcode();
      if(ok && (rc==TRADE_RETCODE_DONE || rc==TRADE_RETCODE_PLACED || rc==TRADE_RETCODE_DONE_PARTIAL)) legTicket[leg]=trade.ResultOrder();
      else
        {
         nextTry=(datetime)((long)TimeCurrent()+10);
         Print("MgcIctBias: order not accepted: ",trade.ResultRetcodeDescription());
         return;
        }
     }
  }

//+------------------------------------------------------------------+
//| Values that must survive a restart (terminal global variables)   |
//+------------------------------------------------------------------+
string Key(const string name) { return("MgcIct_"+IntegerToString(AccountInfoInteger(ACCOUNT_LOGIN))+"_"+IntegerToString(Magic)+"_"+name); }
double Load(const string name,const double none) { return(!inTester && GlobalVariableCheck(Key(name)) ? GlobalVariableGet(Key(name)) : none); }
void   Save(const string name,const double v) { if(!inTester) GlobalVariableSet(Key(name),v); }

void SaveAccount(void)
  {
   Save("day",(double)(long)sessionEnd); Save("closed",sessStartPnl); Save("equity",sessStartEq); Save("peak",peakEodPnl);
   if(!inTester) GlobalVariablesFlush();
  }

// Limits count from the account size, so they are right after a restart too
void RestoreAccount(void)
  {
   halted=false;
   double balance=AccountInfoDouble(ACCOUNT_BALANCE);
   sizeBad=!inTester && (balance<0.8*AccountSize || balance>1.8*AccountSize);
   weekDone=(datetime)(long)Load("week",0);
   if((long)Load("day",0)==(long)sessionEnd) { sessStartPnl=Load("closed",0); sessStartEq=Load("equity",0); }
   else
     {
      datetime from=(datetime)((long)TimeCurrent()-((long)ToNy(TimeCurrent())-((long)sessionEnd-24*3600)));      // broker time of the last 17:00 New York
      sessStartPnl=ClosedPnl()-DealsSince(from);
      sessStartEq=sessStartPnl+(posDir!=0 && posTime<from ? OpenPnl(lastSessClose) : 0);
     }
   // the first start: the best day end is not known, the account size or today's start counts
   peakEodPnl=MathMax(Load("peak",MathMax(0.0,sessStartPnl)),HoldOvernight ? sessStartEq : sessStartPnl);
   closedAtEnd=ClosedPnl(); openAtEnd=OpenPnl(bC);
   tradesToday=TradesSince((datetime)((long)TimeCurrent()-((long)ToNy(TimeCurrent())-((long)sessionEnd-24*3600))));
   SaveAccount();
  }

// closed profit of the whole account since a moment, costs included, without deposits
double DealsSince(const datetime from)
  {
   double sum=0;
   if(inTester || !HistorySelect(from,(datetime)((long)TimeCurrent()+86400))) return(0);
   for(int k=HistoryDealsTotal()-1; k>=0; k--)
     {
      ulong t=HistoryDealGetTicket(k);
      long type=HistoryDealGetInteger(t,DEAL_TYPE);
      if(t==0 || (type!=DEAL_TYPE_BUY && type!=DEAL_TYPE_SELL)) continue;
      sum+=HistoryDealGetDouble(t,DEAL_PROFIT)+HistoryDealGetDouble(t,DEAL_SWAP)+HistoryDealGetDouble(t,DEAL_COMMISSION);
     }
   return(sum);
  }

// trades of this bot since a moment; two parts of one breaker trade count once
int TradesSince(const datetime from)
  {
   int n=0;
   double open=0;
   if(inTester || !HistorySelect(from,(datetime)((long)TimeCurrent()+86400))) return(0);
   for(int k=0; k<HistoryDealsTotal(); k++)
     {
      ulong t=HistoryDealGetTicket(k);
      if(t==0 || HistoryDealGetString(t,DEAL_SYMBOL)!=_Symbol) continue;
      double v=HistoryDealGetDouble(t,DEAL_VOLUME);
      if(HistoryDealGetInteger(t,DEAL_ENTRY)==DEAL_ENTRY_IN)
        {
         if(HistoryDealGetInteger(t,DEAL_MAGIC)!=Magic) continue;
         if(open<=0.000001) n++;
         open+=v;
        }
      else open=MathMax(0.0,open-v);
     }
   return(n);
  }

void SaveTrade(void)
  {
   if(live==NULL) return;
   Save("ticket",(double)posTicket); Save("risk",live.Risk()); Save("model",(double)StringGetCharacter(live.Model,0));
  }

void SaveWeek(void)
  {
   weekDone=WeekOf(sessionEnd);
   if(!HoldOvernight) Save("week",(double)(long)weekDone);
  }

// after a restart: the open trade of the bot goes on, its stop and target are at the broker
void RestoreTrade(void)
  {
   bool known=(ulong)Load("ticket",0)==posTicket;
   beDone=posSl>0 && posDir*(posSl-posPrice)>=0;                                // the stop was already moved to the entry
   double risk=known ? Load("risk",0) : beDone || posSl<=0 ? 0 : MathAbs(posPrice-posSl);
   if(risk<=0) beDone=true;
   string model=known ? ShortToString((ushort)Load("model",'E')) : "E";
   nextId++;
   live=NewSetup(model,nextId,posDir,posPrice,posPrice-posDir*risk,posTp,posTp);
   curStop=posSl; workLots[0]=posLots; workLots[1]=0; workUsed=true;
   shown=live; tradeNo++; shownEntry=posPrice; shownFrom=posTime; shownMoved=0; shownStop=curStop; shownTwo=false;
   Print("MgcIctBias: open trade taken over: ",posDir>0 ? "BUY " : "SELL ",DoubleToString(posLots,2)," at ",DoubleToString(posPrice,_Digits),", stop ",DoubleToString(posSl,_Digits),", target ",DoubleToString(posTp,_Digits),".");
   if(posSl<=0) Alert("MgcIctBias: the open trade has NO STOP at the broker. Set one by hand.");
  }

//+------------------------------------------------------------------+
//| News calendar (Forex Factory)                                    |
//+------------------------------------------------------------------+
bool UseNews(void) { return(NewsFilter || SkipHolidays || SkipCpiWeek); }
bool IsCpi(const string title) { return(StringFind(title,"CPI ")==0 || StringFind(title,"Core CPI ")==0); }

// Next high impact event that starts within 'before' minutes or started less than 'after' minutes ago, -1 = none.
// 5 minutes are added in front because an order placed now stays in the market until the next 5-min bar closes.
int NewsNear(const datetime et,const int before,const int after)
  {
   while(newsPos<nNews && (long)news[newsPos].T<=(long)et-MathMax(NewsMinutesAfter,60)*60) newsPos++;
   for(int k=newsPos; k<nNews && (long)news[k].T<(long)et+(before+5)*60; k++)
      if((long)news[k].T>(long)et-after*60) return(k);
   return(-1);
  }

bool NewsReady(const datetime et) { return((et>=newsFrom && et<newsTo) || (et>=fileFrom && et<fileTo)); }

string NewsBlock(const datetime et,const bool weekly)
  {
   if(!UseNews()) return("");
   if(NewsNeedCalendar && !inTester && !NewsReady(et)) return("no news calendar for this week: no trades"+(newsError=="" ? "" : " ("+newsError+")"));
   if(SkipHolidays && holidays.Has(DateOf(sessionEnd))) return("US bank holiday: no trades");
   if(SkipCpiWeek && !weekly && cpiWeeks.Has(WeekOf(sessionEnd))) return("US CPI week: no trades");
   if(!NewsFilter) return("");
   int n=NewsNear(et,NewsMinutesBefore,NewsMinutesAfter);
   if(n<0) return("");
   return("news "+Clock(Hm(news[n].T))+" "+news[n].Title+": no trades");
  }

void ClearNews(const datetime from,const datetime to)
  {
   int m=0;
   for(int k=0; k<nNews; k++) if(news[k].T<from || news[k].T>=to) { news[m]=news[k]; m++; }
   nNews=m;
   holidays.Remove(from,to);
   cpiWeeks.Remove(from,to);
   newsPos=0;
  }

// one line of the calendar; the events stay sorted by time
void AddNews(const datetime t,const string impact,const string title)
  {
   if(IsCpi(title)) cpiWeeks.Add(WeekOf(t));
   if(impact=="Holiday") holidays.Add(DateOf(t));
   if(impact!="High") return;
   ArrayResize(news,nNews+1,256);
   int k=nNews;
   for(; k>0 && news[k-1].T>t; k--) news[k]=news[k-1];
   news[k].T=t; news[k].Title=title;
   nNews++;
  }

// Optional history for the Strategy Tester, in the common files folder of MetaTrader: "2026-12-30 14:00,High,FOMC Meeting Minutes".
// The same file as in NinjaTrader; the script MgcIctBias_ExportNews writes it from the MetaTrader calendar.
void LoadNewsFile(void)
  {
   nNews=0; newsPos=0; newsFrom=0; newsTo=0; fileFrom=0; fileTo=0; nextNewsLoad=0; newsError="";
   holidays.Clear(); cpiWeeks.Clear();
   if(!UseNews() || !FileIsExist(NewsCsv,FILE_COMMON)) return;
   int f=FileOpen(NewsCsv,FILE_READ|FILE_TXT|FILE_ANSI|FILE_COMMON|FILE_SHARE_READ);
   if(f==INVALID_HANDLE) { Print("MgcIctBias: could not read ",NewsCsv,", error ",GetLastError()); return; }
   while(!FileIsEnding(f))
     {
      string part[];
      string line=FileReadString(f);
      if(StringSplit(line,',',part)<3) continue;
      StringTrimLeft(part[0]); StringTrimRight(part[0]); StringTrimLeft(part[1]); StringTrimRight(part[1]); StringTrimLeft(part[2]); StringTrimRight(part[2]);
      datetime t=ReadDate(part[0]);
      if(t==0 || StringLen(part[0])<16 || (part[1]!="High" && part[1]!="Holiday")) continue;
      t=(datetime)((long)t+StringToInteger(StringSubstr(part[0],11,2))*3600+StringToInteger(StringSubstr(part[0],14,2))*60);
      AddNews(t,part[1],part[2]);
      if(fileFrom==0 || t<fileFrom) fileFrom=DateOf(t);
      if(t>=fileTo) fileTo=(datetime)((long)DateOf(t)+86400);
     }
   FileClose(f);
   if(fileTo>0) Print("MgcIctBias: news file read, ",nNews," high impact events and ",holidays.n," holidays from ",TimeToString(fileFrom,TIME_DATE)," to ",TimeToString(fileTo,TIME_DATE),".");
  }

string Field(const string obj,const string name)
  {
   int p=StringFind(obj,"\""+name+"\"");
   if(p<0) return("");
   p=StringFind(obj,"\"",StringFind(obj,":",p+StringLen(name)+2));
   if(p<0) return("");
   string s="";
   for(int k=p+1; k<StringLen(obj); k++)
     {
      ushort c=StringGetCharacter(obj,k);
      if(c=='"') break;
      if(c=='\\') { k++; c=StringGetCharacter(obj,k); }
      s+=ShortToString(c);
     }
   return(s);
  }

// reads the Forex Factory export; false if the text is not a calendar
bool ParseNews(const string json)
  {
   datetime time[],first=0;
   string impact[],title[];
   int n=0,p=StringFind(json,"{");
   while(p>=0)
     {
      int e=StringFind(json,"}",p);
      if(e<0) break;
      string o=StringSubstr(json,p,e-p+1),d=Field(o,"date");             // 2026-12-30T14:00:00-05:00
      p=StringFind(json,"{",e);
      datetime t=ReadDate(d);
      if(t==0 || StringLen(d)<19) continue;
      t=(datetime)((long)t+StringToInteger(StringSubstr(d,11,2))*3600+StringToInteger(StringSubstr(d,14,2))*60);
      if(StringLen(d)>=25) t=(datetime)((long)t-(StringSubstr(d,19,1)=="-" ? -1 : 1)*(StringToInteger(StringSubstr(d,20,2))*3600+StringToInteger(StringSubstr(d,23,2))*60));
      t=UtcToNy(t);
      if(first==0 || t<first) first=t;
      if(Field(o,"country")!="USD") continue;
      ArrayResize(time,n+1,64); ArrayResize(impact,n+1,64); ArrayResize(title,n+1,64);
      time[n]=t; impact[n]=Field(o,"impact"); title[n]=Field(o,"title"); n++;
     }
   if(first==0) return(false);
   datetime from=WeekOf(first);        // the export runs from Sunday to Saturday
   if(from<newsFrom) return(true);
   newsFrom=from; newsTo=(datetime)((long)from+7*86400);
   ClearNews(newsFrom,newsTo);         // a newer calendar replaces the older one
   for(int k=0; k<n; k++) AddNews(time[k],impact[k],title[k]);
   return(true);
  }

void ReadNewsCache(void)
  {
   if(!FileIsExist(NewsCache,FILE_COMMON)) return;
   int f=FileOpen(NewsCache,FILE_READ|FILE_BIN|FILE_COMMON|FILE_SHARE_READ);
   if(f==INVALID_HANDLE) return;       // no usable cache: the download fills it again
   uchar data[];
   FileReadArray(f,data);
   FileClose(f);
   ParseNews(CharArrayToString(data,0,WHOLE_ARRAY,CP_UTF8));
  }

void DownloadNews(void)
  {
   nextNewsLoad=(datetime)((long)TimeGMT()+600);
   char send[],data[];
   string headers="";
   ResetLastError();
   int code=WebRequest("GET",NewsUrl,"User-Agent: MgcIctBias\r\n",5000,send,data,headers);
   if(code==-1)
     {
      int e=GetLastError();
      newsError=e==4014 ? "allow https://nfs.faireconomy.media under Tools, Options, Expert Advisors" : "download error "+IntegerToString(e);
      return;
     }
   if(code!=200) { newsError="Forex Factory answered "+IntegerToString(code); return; }
   if(!ParseNews(CharArrayToString(data,0,WHOLE_ARRAY,CP_UTF8))) { newsError="Forex Factory sent no calendar"; return; }
   newsError="";
   datetime ny=UtcToNy(TimeGMT());
   if(ny>=newsFrom && ny<newsTo) nextNewsLoad=(datetime)((long)TimeGMT()+4*3600);
   int f=FileOpen(NewsCache,FILE_WRITE|FILE_BIN|FILE_COMMON);
   if(f!=INVALID_HANDLE) { FileWriteArray(f,data); FileClose(f); }
  }

//+------------------------------------------------------------------+
//| Drawing. Nothing below has any influence on the trades.          |
//+------------------------------------------------------------------+
// how many bars ago a bar started, and the start of the bar k bars ago
int BarsAgo(const datetime t)
  {
   int lo=0,hi=nBar-1;
   while(lo<hi) { int m=(lo+hi)/2; if(barT[nBar-1-m]<=t) hi=m; else lo=m+1; }
   return(lo);
  }
datetime TimeAgo(const int k) { return(barT[MathMax(0,nBar-1-k)]); }
datetime Middle(const datetime from,const datetime to) { return(TimeAgo((BarsAgo(from)+BarsAgo(to))/2)); }

string F(const double p) { return(DoubleToString(p,1)); }
string Money(const double v) { string s=DoubleToString(MathAbs(v),0); if(StringLen(s)>3) s=StringSubstr(s,0,StringLen(s)-3)+","+StringSubstr(s,StringLen(s)-3); return((v<=-0.5 ? "-$" : "$")+s); }
string Plus(const double v) { return((v>=0.5 ? "+" : "")+Money(v)); }
string Side(const int dir) { return(dir>0 ? "bullish " : "bearish "); }
string Pts(const int dir,const double entry,const double p) { return(ShowPoints ? StringFormat("  (%+.1f)",dir*(p-entry)) : ""); }
color  SideColor(CBlock *b) { return(b.Dir>0 ? BreakerBuyColor : BreakerSellColor); }

// MetaTrader boxes are solid, so a weak fill is mixed from the box color and the chart background
color Mix(const color c,const int strength)
  {
   color g=backColor;
   int s=MathMax(0,MathMin(100,strength)),v=0;
   for(int k=0; k<24; k+=8)
     {
      int x=(int)(((uint)c>>k)&255),y=(int)(((uint)g>>k)&255);
      v|=((x*s+y*(100-s))/100)<<k;
     }
   return((color)v);
  }

void ReadColors(void)
  {
   backColor=(color)ChartGetInteger(0,CHART_COLOR_BACKGROUND);
   inkColor=(color)ChartGetInteger(0,CHART_COLOR_FOREGROUND);
  }

int Slot(const string name)
  {
   uint h=5381;
   for(int k=0; k<StringLen(name); k++) h=h*33+StringGetCharacter(name,k);
   return((int)(h%1024));
  }

CDraw *FindDraw(const string name)
  {
   CDraw *o=drawKey[Slot(name)];
   while(o!=NULL) { if(o.Name==name) return(o); o=o.Next; }
   return(NULL);
  }

// the drawing with this name; a new one goes to the end of the list, on top of the others
CDraw *OpenDraw(const string tag,const ENUM_OBJECT type)
  {
   CDraw *o=FindDraw(Pfx+tag);
   if(o!=NULL) return(o);
   if(nDraw>=ArraySize(draws))
     {
      int m=0;
      for(int k=0; k<nDraw; k++) if(draws[k]!=NULL) { draws[m]=draws[k]; draws[m].Pos=m; m++; }
      nDraw=m;
      if(nDraw*2>=ArraySize(draws)) ArrayResize(draws,nDraw*2+1024);
     }
   o=new CDraw;
   o.Name=Pfx+tag; o.Type=type; o.Pos=nDraw;
   int s=Slot(o.Name);
   o.Next=drawKey[s]; drawKey[s]=o;
   draws[nDraw]=o; nDraw++;
   return(o);
  }

void Drop(const string tag)
  {
   CDraw *o=FindDraw(Pfx+tag);
   if(o==NULL) return;
   int s=Slot(o.Name);
   if(drawKey[s]==o) drawKey[s]=o.Next;
   else
     {
      CDraw *b=drawKey[s];
      while(b.Next!=o) b=b.Next;
      b.Next=o.Next;
     }
   draws[o.Pos]=NULL;
   if(o.On) ObjectDelete(0,o.Name);
   delete o;
  }

void ClearDraws(void)
  {
   for(int k=0; k<nDraw; k++) if(draws[k]!=NULL) delete draws[k];
   for(int k=0; k<1024; k++) drawKey[k]=NULL;
   nDraw=0;
  }

void SendAll(void) { for(int k=0; k<nDraw; k++) if(draws[k]!=NULL) { if(!draws[k].On) Send(draws[k]); } }

void Send(CDraw *o)
  {
   string name=o.Name;
   bool line=o.Type==OBJ_TREND || o.Type==OBJ_RECTANGLE,text=o.Type==OBJ_TEXT;
   if(!o.On)
     {
      if(line) ObjectCreate(0,name,o.Type,0,o.T0,o.P0,o.T1,o.P1);
      else if(text) ObjectCreate(0,name,o.Type,0,o.T0,o.P0);
      else ObjectCreate(0,name,o.Type,0,0,0);
      ObjectSetInteger(0,name,OBJPROP_SELECTABLE,false);
      ObjectSetInteger(0,name,OBJPROP_HIDDEN,true);
      if(line) ObjectSetInteger(0,name,OBJPROP_BACK,true);
      if(o.Type==OBJ_TREND) ObjectSetInteger(0,name,OBJPROP_RAY_RIGHT,false);
      if(o.Type==OBJ_RECTANGLE) ObjectSetInteger(0,name,OBJPROP_FILL,o.Fill);
      if(text || o.Type==OBJ_LABEL) ObjectSetString(0,name,OBJPROP_FONT,text ? "Arial" : "Segoe UI");
      if(o.Type==OBJ_LABEL || o.Type==OBJ_RECTANGLE_LABEL) ObjectSetInteger(0,name,OBJPROP_CORNER,CORNER_LEFT_UPPER);
      if(o.Type==OBJ_RECTANGLE_LABEL) ObjectSetInteger(0,name,OBJPROP_BORDER_TYPE,BORDER_FLAT);
      o.On=true;
     }
   else if(line || text)
     {
      ObjectSetInteger(0,name,OBJPROP_TIME,0,o.T0); ObjectSetDouble(0,name,OBJPROP_PRICE,0,o.P0);
      if(line) { ObjectSetInteger(0,name,OBJPROP_TIME,1,o.T1); ObjectSetDouble(0,name,OBJPROP_PRICE,1,o.P1); }
     }
   ObjectSetInteger(0,name,OBJPROP_COLOR,o.C);
   if(line) { ObjectSetInteger(0,name,OBJPROP_STYLE,o.Style); ObjectSetInteger(0,name,OBJPROP_WIDTH,o.Width); return; }
   if(!text) { ObjectSetInteger(0,name,OBJPROP_XDISTANCE,o.X); ObjectSetInteger(0,name,OBJPROP_YDISTANCE,o.Y); }
   if(o.Type==OBJ_RECTANGLE_LABEL)
     {
      ObjectSetInteger(0,name,OBJPROP_XSIZE,o.W); ObjectSetInteger(0,name,OBJPROP_YSIZE,o.H);
      ObjectSetInteger(0,name,OBJPROP_BGCOLOR,o.Back);
      return;
     }
   ObjectSetInteger(0,name,OBJPROP_ANCHOR,o.At);
   ObjectSetInteger(0,name,OBJPROP_FONTSIZE,o.Size);
   ObjectSetString(0,name,OBJPROP_TEXT,o.Text);
  }

void Put(const string tag,const ENUM_OBJECT type,const datetime t0,const double p0,const datetime t1,const double p1,const color c,const ENUM_LINE_STYLE style,const int width,const bool fill)
  {
   CDraw *o=OpenDraw(tag,type);
   if(o.On && o.T0==t0 && o.P0==p0 && o.T1==t1 && o.P1==p1 && o.C==c && o.Style==style && o.Width==width) return;
   o.T0=t0; o.P0=p0; o.T1=t1; o.P1=p1; o.C=c; o.Style=style; o.Width=width; o.Fill=fill;
   if(!hold) Send(o);
  }

void DrawLine(const string tag,const datetime t0,const double p0,const datetime t1,const double p1,const color c,const ENUM_LINE_STYLE style,const int width)
  {
   Put(tag,OBJ_TREND,t0,p0,t1,p1,c,style,style!=STYLE_SOLID ? 1 : width>0 ? width : LineWidth,false);
  }

void DrawBox(const string tag,const datetime t0,const double p0,const datetime t1,const double p1,const color c,const int strength)
  {
   if(strength>0) Put(tag,OBJ_RECTANGLE,t0,p0,t1,p1,Mix(c,strength),STYLE_SOLID,1,true);
   if(BoxBorder) Put(tag+"~",OBJ_RECTANGLE,t0,p0,t1,p1,c,STYLE_SOLID,1,false);
  }
void DropBoxObj(const string tag) { Drop(tag); Drop(tag+"~"); }

// off: 0 = on the price, above 0 = above it, below 0 = under it
void Label(const string tag,const string text,const datetime t,const double p,const int off,const color c,const bool center)
  {
   if(!ShowText) return;
   ENUM_ANCHOR_POINT at=ANCHOR_LEFT;
   if(center) at=off>0 ? ANCHOR_LOWER : off<0 ? ANCHOR_UPPER : ANCHOR_CENTER;
   else at=off>0 ? ANCHOR_LEFT_LOWER : off<0 ? ANCHOR_LEFT_UPPER : ANCHOR_LEFT;
   CDraw *o=OpenDraw(tag,OBJ_TEXT);
   if(o.On && o.T0==t && o.P0==p && o.C==c && o.At==at && o.Text==text) return;
   o.T0=t; o.P0=p; o.C=c; o.At=at; o.Text=text; o.Size=TextSize;
   if(!hold) Send(o);
  }

// name in the middle of a box: the bar halfway between its left and right side, so weekends do not shift it
void MidLabel(const string tag,const string text,const datetime from,const datetime to,const double p,const int off) { Label(tag,text,Middle(from,to),p,off,inkColor,true); }

void DrawAll(void)
  {
   DrawTrade();
   WatchBreakers();
   bool old=!ready && !redraw;         // while the history is loading, things that are redrawn all the time can wait
   if(!redraw) { if(ready) DrawGaps(); return; }
   if(old) return;
   if(ready) ReadColors();

   if(ShowRange) { TrackLevel("rh",rHigh,"4h swing high",RangeColor,RangeWidth); TrackLevel("rl",rLow,"4h swing low",RangeColor,RangeWidth); }
   for(int k=0; k<hunts.n; k++)
     {
      CSwing *w=hunts.a[k];
      bool inside=true;
      if(w.TakenIdx<0 && rHigh!=NULL && rLow!=NULL) inside=w.P<=rHigh.P && w.P>=rLow.P;
      if(ShowLiquidity && inside) TrackLevel("hunt"+IntegerToString(w.Idx)+"_"+IntegerToString(w.Dir),w,"liquidity",LiquidityColor,0);
     }
   if(ShowEqual) for(int k=0; k<equals.n; k++) TrackLevel("eq"+IntegerToString(equals.a[k].Idx0)+"_"+IntegerToString(equals.a[k].Dir),equals.a[k],equals.a[k].Dir>0 ? "eQH" : "eQL",EqualColor,0);
   if(ShowLiquidity) DrawInternalLiquidity();

   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      if(z.Filled) { if(z.Drawn && !Stays(z)) RemoveZone(z); }
      else if(Wanted(z)) DrawZone(z);
      else if(z.Drawn) RemoveZone(z);
     }
   for(int k=frozen.n-1; k>=0; k--)
     {
      if(Stays(frozen.a[k])) continue;
      if(frozen.a[k].Drawn) RemoveZone(frozen.a[k]);
      frozen.RemoveAt(k);
     }
   if(ready) DrawGaps();
   if(ShowOrderBlock) DrawOrderBlocks();
   if(ShowBreaker) { PreviewBreaker(brkBuy,"pvL"); PreviewBreaker(brkSell,"pvS"); }
   for(int k=0; k<marks.n; k++) DrawBreaker(marks.a[k]);
   if(ShowOrder) DrawOrder();
   if(ready) ChartRedraw();
  }

// Marks the whole range: from its first candle to the last one, from the highest high to the lowest low.
void DrawRange(const int i,const int n,const bool was)
  {
   int from=i-n+1;
   // a short break does not end a range: when half of the candles belong to the last box, that box goes on
   if(!was && (boxTo<0 || boxTo-from+1<n/2))
     {
      boxFrom=MathMax(from,boxTo+1);
      if(boxNo+1>KeepRanges)
        {
         for(int k=0; k<ArraySize(RangeTags); k++) Drop("chop"+IntegerToString(boxNo+1-KeepRanges)+RangeTags[k]);
         Drop("chop"+IntegerToString(boxNo+1-KeepRanges)+"~");
        }
      boxNo++;
     }
   boxTo=i;
   double top=-DBL_MAX,bot=DBL_MAX;
   for(int k=boxFrom; k<=i; k++) { top=MathMax(top,h1.Cs.a[k].H); bot=MathMin(bot,h1.Cs.a[k].L); }
   string g="chop"+IntegerToString(boxNo);
   datetime t0=h1.Cs.a[boxFrom].T0,mid=TimeAgo(BarsAgo(t0)/2);
   DrawBox(g,t0,top,bT,bot,ConsolidationColor,ConsolidationOpacity);
   Label(g+"ht","consolidation high",mid,top,1,ConsolidationColor,true);
   Label(g+"lt","consolidation low",mid,bot,-1,ConsolidationColor,true);
  }

// 4H swings and liquidity: the line grows until the level is taken or replaced, then it stays as it is
void TrackLevel(const string kind,CSwing *s,const string text,const color c,const int width)
  {
   CLvl *cur=NULL;
   for(int k=0; k<levels.n; k++)
     {
      CLvl *l=levels.a[k];
      if(l.Closed || l.Kind!=kind) continue;
      if(l.S==s && s!=NULL) cur=l; else l.Closed=true;
     }
   if(s==NULL) return;
   if(cur==NULL)
     {
      for(int k=0; k<levels.n; k++) if(levels.a[k].S==s) return;       // already finished
      if(s.TakenIdx>=0) return;
      nextLvl++;
      cur=new CLvl;
      cur.Kind=kind; cur.Tag=kind+"#"+IntegerToString(nextLvl); cur.Text=text; cur.S=s; cur.Closed=false;
      poolL.Add(cur); levels.Add(cur);
      int count=0,oldest=-1;
      for(int k=0; k<levels.n; k++) if(levels.a[k].Text==text) { count++; if(oldest<0) oldest=k; }
      if(count>KeepLines) { Drop(levels.a[oldest].Tag); Drop(levels.a[oldest].Tag+"t"); levels.RemoveAt(oldest); }
     }
   DrawLine(cur.Tag,s.T,s.P,bT,s.P,c,STYLE_SOLID,width);
   Label(cur.Tag+"t",text,bT,s.P,0,c,false);
   if(s.TakenIdx>=0) cur.Closed=true;
  }

// the two nearest resting 1H swings on each side, right of the 4H swing and inside the 4H range
void DrawInternalLiquidity(void)
  {
   for(int side=-1; side<=1; side+=2)
     {
      CSwing *maj=rLow;
      if(side>0) maj=rHigh;
      CSwing *near1=NULL;
      CSwing *near2=NULL;
      if(maj!=NULL)
         for(int k=0; k<h1.Sw.n; k++)
           {
            CSwing *w=h1.Sw.a[k];
            if(w.Minor || w.Dir!=side || w.TakenIdx>=0 || w.T<=maj.T || side*(maj.P-w.P)<=0) continue;
            bool nearest=near1==NULL,second=near2==NULL;
            if(!nearest) nearest=side*(near1.P-w.P)>0;
            if(!second) second=side*(near2.P-w.P)>0;
            if(nearest) { near2=near1; near1=w; }
            else if(second) near2=w;
           }
      DrawInternal("il"+IntegerToString(side)+"a",near1); DrawInternal("il"+IntegerToString(side)+"b",near2);
     }
  }

void DrawInternal(const string tag,CSwing *w)
  {
   if(w==NULL) { Drop(tag); Drop(tag+"t"); return; }
   DrawLine(tag,w.T,w.P,bT,w.P,LiquidityColor,STYLE_SOLID,0);
   Label(tag+"t","Int. lqdt",bT,w.P,0,LiquidityColor,false);
  }

void DrawZone(CZone *z)
  {
   if(!drawOn) return;
   string g="z"+IntegerToString(z.Id),side=Side(z.Dir),state=z.Tapped ? " tapped" : " untapped";
   bool target=z.Role=="" && !z.Keep && !z.ForBrk,named=false;
   datetime end=target && z.End!=0 ? z.End : bT;             // an FVG the bot can enter from grows until it is filled
   z.Drawn=true; z.Plain=0;
   if(ShowFvg)
     {
      double mid=0.5*(z.Top+z.Bot),top=z.Top,bot=z.Bot;
      DrawBox(g+"b",z.T,z.Top,end,z.Bot,z.Vi ? ImbalanceColor : FvgColor,FvgOpacity);
      DrawLine(g+"m",z.T,mid,end,mid,FvgLineColor,STYLE_DOT,1);
      // the name stands in the middle of the box; with a BPR or breaker inside, in the middle of the part that is left
      if(z.Bpr && ShowBpr) FreePart(z.BprTop,z.BprBot,top,bot);
      if(z.Role=="C" && ShowBreaker) FreePart(z.OvTop,z.OvBot,top,bot);
      named=top-bot>=0.35*(z.Top-z.Bot);
      if(named) MidLabel(g+"t",side+(z.Vi ? "1h volume imbalance" : "1h fvg"+state+(target ? " (target)" : "")),z.T,end,0.5*(top+bot),top==z.Top && bot==z.Bot ? 1 : 0);
      else Drop(g+"t");
     }
   if(z.Bpr && ShowBpr)
     {
      DrawBox(g+"p",z.TBpr,z.BprTop,end,z.BprBot,BprColor,BprOpacity);
      MidLabel(g+"pt","bpr inside "+side+"1h fvg"+(named ? "" : state),z.TBpr,end,0.5*(z.BprTop+z.BprBot),0);
     }
   // the breaker does not use this FVG any more: tapped / untapped is written on the FVG itself
   if(z.Role!="C" && z.OvEnd!=0) { MidLabel(g+"vt",Side(z.OvBlk.Dir)+"breaker + fvg",z.T,z.OvEnd,0.5*(z.OvTop+z.OvBot),0); z.OvEnd=0; }
   if(z.Role=="C" && ShowBreaker)
     {
      CBlock *b=z.OvBlk;
      datetime ke=(datetime)((long)z.T+8*3600);
      if(ke>end) ke=end;
      DrawBox(g+"k",b.T,MathMax(b.F0,b.F1),ke,MathMin(b.F0,b.F1),SideColor(b),BreakerOpacity);
      MidLabel(g+"kt",Side(b.Dir)+"breaker block",b.T,ke,0.5*(b.F0+b.F1),0);
      DrawBox(g+"v",z.T,z.OvTop,end,z.OvBot,SideColor(b),MathMin(100,BreakerOpacity+10));
      MidLabel(g+"vt",Side(b.Dir)+"breaker + fvg"+(named || (z.Bpr && ShowBpr) ? "" : state),z.T,end,0.5*(z.OvTop+z.OvBot),0);
      z.OvEnd=end;
     }
   if(z.MssIdx>=0 && (z.Role=="B" || z.Role=="C") && ShowMss)
     {
      for(int k=0; k<mssSwings.n; k++)
         if(mssSwings.a[k].T==z.TMssSwing && mssSwings.a[k].P==z.MssP) { Drop(g+"s"); Drop(g+"st"); return; }     // already drawn by WatchMss
      DrawLine(g+"s",z.TMssSwing,z.MssP,z.TMss,z.MssP,MssColor,STYLE_SOLID,0);
      Label(g+"st","mss",Middle(z.TMssSwing,z.TMss),z.MssP,z.Dir,MssColor,true);
     }
  }

// takes the area p-q out of bot-top and keeps the bigger part
void FreePart(const double p,const double q,double &top,double &bot)
  {
   double hi=MathMax(p,q),lo=MathMin(p,q);
   if(hi<=bot || lo>=top) return;
   if(top-hi>=lo-bot) bot=MathMin(top,hi); else top=MathMax(bot,lo);
  }

// Market structure shift, only drawn, no trading rule uses it: a 1H body closes through the last 1H swing against the
// current 1H direction. A close through a swing in the same direction is a normal continuation and is not marked.
void WatchMss(void)
  {
   for(int d=-1; d<=1; d+=2)
     {
      if(mssDir==d) continue;
      CSwing *w=NULL;
      for(int k=h1.Sw.n-1; k>=0 && w==NULL; k--) if(h1.Sw.a[k].Dir==d && !h1.Sw.a[k].Minor) w=h1.Sw.a[k];
      if(w==NULL) continue;
      if(d*(h1.Cs.a[h1.Last()].C-w.P)<=0) continue;
      int first=h1.Last();                                  // the swing is confirmed some candles later, so look back for the real break
      for(int k=h1.Last()-1; k>w.Idx; k--) if(d*(h1.Cs.a[k].C-w.P)>0) first=k;
      bool shift=mssDir!=0;
      mssDir=d;
      if(!shift) return;
      mssSwings.Add(w); mssNo++;
      if(mssSwings.n>KeepMss) { mssSwings.RemoveAt(0); Drop("ms"+IntegerToString(mssNo-KeepMss)); Drop("ms"+IntegerToString(mssNo-KeepMss)+"t"); }
      string g="ms"+IntegerToString(mssNo);
      DrawLine(g,w.T,w.P,h1.Cs.a[first].T,w.P,MssColor,STYLE_SOLID,0);
      Label(g+"t","mss",Middle(w.T,h1.Cs.a[first].T),w.P,d,MssColor,true);
      return;
     }
  }

void RemoveZone(CZone *z)
  {
   for(int k=0; k<ArraySize(ZoneTags); k++) DropBoxObj("z"+IntegerToString(z.Id)+ZoneTags[k]);
   z.Drawn=false; z.Plain=0;
  }

// zone leaves the watch list: it stays on the chart only if the bot still needs it or it is one of the last tapped ones
void EraseZone(CZone *z)
  {
   if(!z.Drawn) return;
   if(!Stays(z)) { RemoveZone(z); return; }
   frozen.Add(z);
   if(frozen.n>KeepZones) { RemoveZone(frozen.a[0]); frozen.RemoveAt(0); }
  }

// Of all valid order blocks in the 4H trend direction only two are drawn: the first one price comes back to, and the last
// one, at the start of the move. An order block price has traded through is gone.
void DrawOrderBlocks(void)
  {
   int first=-1,last=-1;
   for(int k=0; k<zones.n; k++)
     {
      CZone *z=zones.a[k];
      if(z.ObState!=1 || z.Vi || z.Dead || z.Dir!=trend) continue;
      if(first<0) first=k; else if(trend*(z.ObNear-zones.a[first].ObNear)>0) first=k;
      if(last<0) last=k; else if(trend*(z.ObNear-zones.a[last].ObNear)<0) last=k;
     }
   DrawOrderBlock("ob1",first,first==last ? "order block" : "order block (first)");
   DrawOrderBlock("ob2",first==last ? -1 : last,"order block (last)");
  }

void DrawOrderBlock(const string g,const int k,const string name)
  {
   if(k<0) { DropBoxObj(g+"b"); Drop(g+"m"); Drop(g+"t"); return; }
   CZone *z=zones.a[k];
   double mid=0.5*(z.ObNear+z.ObExt);
   DrawBox(g+"b",z.TOb,MathMax(z.ObNear,z.ObExt),bT,MathMin(z.ObNear,z.ObExt),OrderBlockColor,OrderBlockOpacity);
   DrawLine(g+"m",z.TOb,mid,bT,mid,OrderBlockColor,STYLE_DOT,1);
   MidLabel(g+"t",Side(z.Dir)+name,BarsAgo(z.TOb)<NameBars ? z.TOb : TimeAgo(NameBars),bT,mid,1);
  }

// ---- 1H FVGs on the chart: only drawn, no trading rule uses these lists ----
// An untapped FVG grows until price touches it, but not longer than UntappedMonths. Of the tapped ones only the last few stay
// (TappedFvgs), plus those where the bot has an order or a trade.
bool Uses(CSetup *u,CZone *z)
  {
   if(u.Poi==z || u.Goal==z) return(true);
   if(u.Blk==NULL) return(false);
   return(u.Blk.Gap==z);
  }

bool Needed(CZone *z)
  {
   if(live!=NULL && posDir!=0) { if(Uses(live,z)) return(true); }
   for(int k=0; k<pending.n; k++) if(Uses(pending.a[k],z)) return(true);
   return(false);
  }

bool Touched(CZone *z) { return(z.Tapped || z.Filled || z.Hit); }
bool Stays(CZone *z) { return(Needed(z) || (Touched(z) ? taps.Has(z) : z.ForBrk)); }                                        // a box that is already on the chart
bool Wanted(CZone *z) { return(Needed(z) || ((z.ForBrk || (z.Show && !z.Second)) && (!Touched(z) || taps.Has(z)))); }       // a zone the bot works with, drawn with its BPR

// two FVGs of the same move: once price touched the first one, the second one is only drawn if the bot has an order or a trade there
void HideSecond(CZone *first)
  {
   for(int k=0; k<gaps.n; k++)
     {
      CZone *z=gaps.a[k];
      if(z==first || z.Second || z.Dir!=first.Dir || z.OrgIdx!=first.OrgIdx || z.Dir*(first.Near()-z.Near())<=0) continue;
      if(z.End!=0 && !(z.Hit && z.End==bT)) continue;       // finished earlier
      z.Second=true;
      if(z.Drawn ? !Wanted(z) : z.Plain!=0) RemoveZone(z);
     }
  }

// too old, or data is missing: the box goes, unless the bot has an order or a trade there
void EndUntapped(CZone *z)
  {
   z.ForBrk=false;
   DropGap(z);
  }

// the box leaves the list of FVGs: it goes now, or as soon as the order or the trade there has ended (see DrawAll)
void DropGap(CZone *z)
  {
   if(!z.Drawn && z.Plain==0) return;
   if(!Needed(z)) { RemoveZone(z); return; }
   z.Drawn=true; z.Plain=0;
   if(!zones.Has(z) && !frozen.Has(z)) frozen.Add(z);
  }

void WatchGaps(void)
  {
   bool ended=false;
   for(int k=0; k<gaps.n; k++)
     {
      CZone *z=gaps.a[k];
      if(z.End!=0) continue;
      z.Hit=z.Dir*((z.Dir>0 ? bL : bH)-z.Near())<=0;
      if(!z.Hit && (long)bT<(long)z.T+UntappedMonths*30*86400) continue;
      z.End=bT; ended=true;
      if(!z.Hit) EndUntapped(z); else if(HideSecondFvg) HideSecond(z);
     }
   if(!ended) return;
   for(int k=0; k<gaps.n; k++)
     {
      CZone *z=gaps.a[k];
      if(!z.Hit || z.End!=bT) continue;
      if(z.Drawn && z.Plain==1) DrawGap(z);                 // its name changes to tapped
      if(!z.Second) taps.Add(z);
     }
   while(taps.n>TappedFvgs)
     {
      CZone *o=taps.a[0];
      taps.RemoveAt(0);
      DropGap(o);
     }
   for(int k=gaps.n-1; k>=0; k--)
     {
      CZone *z=gaps.a[k];
      if(z.End==0 ? z.Second && !z.Drawn : !taps.Has(z)) gaps.RemoveAt(k);
     }
  }

void DrawGaps(void)
  {
   for(int k=0; k<gaps.n; k++)
     {
      CZone *z=gaps.a[k];
      if(!z.Drawn && (z.Second || !ShowUntapped)) continue;
      // an FVG the bot works with is drawn by DrawZone, with its BPR
      if(z.Plain!=2 && !(z.Drawn && (zones.Has(z) || (z.End!=0 && z.Plain==0)))) DrawGap(z);
     }
  }

void DrawGap(CZone *z)
  {
   bool done=z.End!=0;
   string g="z"+IntegerToString(z.Id);
   double mid=0.5*(z.Top+z.Bot);
   datetime end=done ? z.End : bT;
   DrawBox(g+"b",z.T,z.Top,end,z.Bot,FvgColor,FvgOpacity);
   DrawLine(g+"m",z.T,mid,end,mid,FvgLineColor,STYLE_DOT,1);
   // the box can be weeks long: while it grows, its name stands in the last 12 hours, so you can see it
   MidLabel(g+"t",Side(z.Dir)+(z.Hit ? "1h fvg tapped" : "1h fvg untapped"),done || BarsAgo(z.T)<NameBars ? z.T : TimeAgo(NameBars),end,mid,1);
   z.Plain=done ? 2 : 1;
  }

void MarkBreaker(CBlock *b)
  {
   for(int k=marks.n-1; k>=0; k--)          // only the newest breaker of each side is shown, plus the traded ones
      if(marks.a[k].Dir==b.Dir && !marks.a[k].Traded) { EraseBreaker(marks.a[k]); marks.RemoveAt(k); }
   marks.Add(b);
   if(TradeBreaker && b.Tradable && b.Gap!=NULL) b.Gap.ForBrk=true;       // show the FVG that makes this breaker valid
   if(marks.n>12) { EraseBreaker(marks.a[0]); marks.RemoveAt(0); }
  }

void WatchBreakers(void)
  {
   for(int k=marks.n-1; k>=0; k--)
     {
      CBlock *b=marks.a[k];
      if(b.Done) continue;
      if(b.Dir*(BarHi(-b.Dir)-b.Fib(0.5))<0) b.Touched=true;
      double behind=TradeBreaker && b.Tradable ? b.Stop+b.Dir*0.0000001 : b.F1;
      bool stop=b.Dir*(BarHi(-b.Dir)-behind)<0,end=b.Dir*(BarHi(b.Dir)-b.Fib(-(b.Ext ? BreakerExtFib : BreakerTp2Fib)))>=0;
      bool old=!b.Touched && h1.Last()-b.MssIdx>BreakerPendingBars;
      if(!stop && !end && !old) continue;
      if(b.Traded) { DrawBreaker(b); b.Done=true; }
      else { EraseBreaker(b); marks.RemoveAt(k); }
     }
  }

// the bot has entered at this breaker, or its limit order can still be filled
bool GivesEntry(CBlock *b)
  {
   if(b.Traded) return(true);
   if(!TradeBreaker || !b.Tradable) return(false);
   for(int k=0; k<pending.n; k++) if(pending.a[k].Blk==b) return(true);
   return(false);
  }

string FibName(const double x) { return(DoubleToString(x,1)); }

void DrawBreaker(CBlock *b)
  {
   if(b.Done) return;
   bool entry=GivesEntry(b),fibs=ShowBreakerLevels && (entry || !FibOnlyEntry);
   string g="bk"+IntegerToString(b.Id)+"_";
   if(ShowBreaker)
     {
      DrawBox(g+"b",b.T,MathMax(b.F0,b.F1),bT,MathMin(b.F0,b.F1),SideColor(b),BreakerOpacity);
      MidLabel(g+"t",Side(b.Dir)+"breaker block"+(TradeBreaker && !entry ? " (no trade)" : ""),b.T,bT,b.Fib(0.5),fibs ? 1 : 0);
     }
   if(!fibs) { EraseFibs(g); return; }
   bool own=entry && !b.Traded,plain=TradeBreaker && !own;  // waiting for the entry: with its own SL line. No trade, or the trade has its own lines: numbers only
   if(own)
     {
      DrawLine(g+"fS",b.T,b.Stop,bT,b.Stop,SlColor,STYLE_SOLID,0);
      Label(g+"lS","SL "+F(b.Stop),bT,b.Stop,0,SlColor,false);
     }
   else { Drop(g+"fS"); Drop(g+"lS"); }
   for(int k=0; k<ArraySize(Fibs); k++)
     {
      double x=Fibs[k];
      string what="";
      if(!plain)
        {
         if(x==0.5) what=" entry";
         else if(x==1) what=own ? "" : " SL";
         else if(x==-BreakerTp1Fib) what=" TP1";
         else if(x==-(b.Ext ? BreakerExtFib : BreakerTp2Fib)) what=b.Ext ? " TP2, fvg in same direction" : " TP2";
        }
      DrawLine(g+"f"+FibName(x),b.T,b.Fib(x),bT,b.Fib(x),x==0.5 ? BreakerEntryColor : x>-0.1 ? BreakerLevelColor : BreakerTargetColor,STYLE_SOLID,0);
      Label(g+"l"+FibName(x),FibName(x)+" ("+F(b.Fib(x))+")"+what,bT,b.Fib(x),0,BreakerTargetColor,false);
     }
  }

void EraseBreaker(CBlock *b)
  {
   string g="bk"+IntegerToString(b.Id)+"_";
   if(b.Gap!=NULL) b.Gap.ForBrk=false;
   DropBoxObj(g+"b"); Drop(g+"t");
   EraseFibs(g);
  }

void EraseFibs(const string g)
  {
   Drop(g+"fS"); Drop(g+"lS");
   for(int k=0; k<ArraySize(Fibs); k++) { Drop(g+"f"+FibName(Fibs[k])); Drop(g+"l"+FibName(Fibs[k])); }
  }

// Points 1-3 exist, point 4 is missing: mark the waiting breaker
void PreviewBreaker(CBrk *s,const string g)
  {
   CBlock *b=NULL;
   if(s.Armed && h1.Last()>=0) b=FindBlock(s);
   if(b==NULL) { DropBoxObj(g+"b"); Drop(g+"t"); return; }
   DrawBox(g+"b",b.T,MathMax(b.F0,b.F1),bT,MathMin(b.F0,b.F1),SideColor(b),BreakerOpacity/2);
   MidLabel(g+"t",Side(b.Dir)+"breaker forming",b.T,bT,b.Fib(0.5),0);
   delete b;
  }

// waiting limit order: entry, SL and target
void DrawOrder(void)
  {
   if(working==NULL)
     {
      Drop("ordE"); Drop("ordEt"); Drop("ordS"); Drop("ordSt"); Drop("ordT"); Drop("ordTt");
      return;
     }
   datetime to=(datetime)((long)bT+4*3600);
   DrawLine("ordE",bT,working.Entry,to,working.Entry,EntryColor,STYLE_DASH,1);
   Label("ordEt",(working.Dir>0 ? "buy limit " : "sell limit ")+F(working.Entry),to,working.Entry,0,EntryColor,false);
   DrawLine("ordS",bT,working.Stop,to,working.Stop,SlColor,STYLE_DASH,1);
   Label("ordSt","SL "+F(working.Stop)+Pts(working.Dir,working.Entry,working.Stop),to,working.Stop,0,SlColor,false);
   DrawLine("ordT",bT,working.Tp1,to,working.Tp1,TpColor,STYLE_DASH,1);
   Label("ordTt","TP "+F(working.Tp1)+Pts(working.Dir,working.Entry,working.Tp1),to,working.Tp1,0,TpColor,false);
  }

// open or just closed trade: entry, SL and TP as thin lines
void DrawTrade(void)
  {
   if(shown!=NULL && prevPos!=0) TradeLines();              // open, or closed during this bar
   if(boxSetup==NULL) return;
   shown=boxSetup; boxSetup=NULL;
   shownFrom=bT; shownMoved=0; shownEntry=fillPrice; shownStop=shown.Stop; shownTwo=workLots[1]>0;
   tradeNo++;
   if(tradeNo>KeepTrades)
     {
      string g="tr"+IntegerToString(tradeNo-KeepTrades);
      Drop(g+"e"); Drop(g+"et"); Drop(g+"s"); Drop(g+"st"); Drop(g+"m"); Drop(g+"mt"); Drop(g+"t"); Drop(g+"tt"); Drop(g+"u"); Drop(g+"ut");
     }
   if(shown.Poi!=NULL) shown.Poi.Keep=true;                 // no longer called a target
   if(shown.Goal!=NULL) shown.Goal.Keep=true;
   if(shown.Blk!=NULL) shown.Blk.Traded=true;
   TradeLines();
  }

void TradeLines(void)
  {
   if(!ShowTrades) return;
   string g="tr"+IntegerToString(tradeNo);
   if(posDir!=0 && boxSetup==NULL && curStop!=shownStop) { shownStop=curStop; shownMoved=bT; }
   bool moved=shownMoved!=0;
   datetime to=moved ? shownMoved : bT;
   DrawLine(g+"e",shownFrom,shownEntry,bT,shownEntry,EntryColor,STYLE_SOLID,0);
   Label(g+"et",(shown.Model=="W" ? "weekly " : "")+(shown.Dir>0 ? "BUY " : "SELL ")+F(shownEntry),shownFrom,shownEntry,1,EntryColor,false);
   DrawLine(g+"s",shownFrom,shown.Stop,to,shown.Stop,SlColor,STYLE_SOLID,0);
   Label(g+"st","SL "+F(shown.Stop)+Pts(shown.Dir,shownEntry,shown.Stop),to,shown.Stop,0,SlColor,false);
   if(moved)
     {
      DrawLine(g+"m",shownMoved,shownStop,bT,shownStop,SlColor,STYLE_SOLID,0);
      Label(g+"mt","SL moved to "+F(shownStop)+Pts(shown.Dir,shownEntry,shownStop),bT,shownStop,0,SlColor,false);
     }
   DrawLine(g+"t",shownFrom,shown.Tp1,bT,shown.Tp1,TpColor,STYLE_SOLID,0);
   Label(g+"tt","TP "+F(shown.Tp1)+Pts(shown.Dir,shownEntry,shown.Tp1),bT,shown.Tp1,0,TpColor,false);
   if(shownTwo && shown.Tp2!=shown.Tp1)
     {
      DrawLine(g+"u",shownFrom,shown.Tp2,bT,shown.Tp2,TpColor,STYLE_SOLID,0);
      Label(g+"ut","TP2 "+F(shown.Tp2)+Pts(shown.Dir,shownEntry,shown.Tp2),bT,shown.Tp2,0,TpColor,false);
     }
  }

//+------------------------------------------------------------------+
//| Status box                                                       |
//+------------------------------------------------------------------+
color PnlColor(const double v) { return(v>=0.5 ? BoxGood : v<=-0.5 ? BoxBad : BoxText); }

void PanelRect(const string tag,const int x,const int y,const int w,const int h,const color c)
  {
   CDraw *o=OpenDraw(tag,OBJ_RECTANGLE_LABEL);
   if(o.On && o.X==x && o.Y==y && o.W==w && o.H==h && o.Back==c) return;
   o.X=x; o.Y=y; o.W=w; o.H=h; o.Back=c; o.C=tag=="panel" ? BoxTile : c;
   Send(o);
  }

void PanelText(const string tag,const string text,const int x,const int y,const color c,const int size,const bool right)
  {
   CDraw *o=OpenDraw(tag,OBJ_LABEL);
   string show=text=="" ? " " : text;               // MetaTrader writes "Label" for an empty text
   ENUM_ANCHOR_POINT at=right ? ANCHOR_RIGHT_UPPER : ANCHOR_LEFT_UPPER;
   if(o.On && o.X==x && o.Y==y && o.C==c && o.Size==size && o.At==at && o.Text==show) return;
   o.X=x; o.Y=y; o.C=c; o.Size=size; o.At=at; o.Text=show;
   Send(o);
  }

int Px(const double v) { return((int)MathRound(v*scale*PanelTextSize/9.0)); }

// one row: name on the left, value on the right
void Row(const string left,const color cl,const string right,const color cr,const int size)
  {
   string n=IntegerToString(rowNo);
   PanelText("pl"+n,left,PanelX+Px(10),rowY,cl,size,false);
   PanelText("pr"+n,right,PanelX+Px(270),rowY,cr,size,true);
   rowY+=Px(6)+(int)MathRound(size*1.45*scale);
   rowNo++;
  }

// text that may need several rows
void Wrapped(const string text,const color c,const int size,const int width)
  {
   string rest=text;
   while(StringLen(rest)>width)
     {
      int cut=width;
      while(cut>width/2 && StringGetCharacter(rest,cut)!=' ') cut--;
      if(cut<=width/2) cut=width;
      Row(StringSubstr(rest,0,cut),c,"",c,size);
      rowY-=Px(4);
      rest=StringSubstr(rest,cut);
      StringTrimLeft(rest);
     }
   Row(rest,c,"",c,size);
  }

void DrawPanel(void)
  {
   if(!ShowPanel) return;
   int small=MathMax(6,PanelTextSize-1),big=PanelTextSize+2;
   double bid=SymbolInfoDouble(_Symbol,SYMBOL_BID),openPnl=AccountInfoDouble(ACCOUNT_EQUITY)-AccountInfoDouble(ACCOUNT_BALANCE);
   bool open=posDir!=0 && live!=NULL,alarm=halted || clockBad || sizeBad || StringFind(guardMsg,"THE ")==0 || StringFind(guardMsg,"ALGO")==0 || StringFind(guardMsg,"no news calendar")==0;
   datetime ny=ready ? (inTester ? ToNy(TimeCurrent()) : UtcToNy(TimeGMT())) : 0;

   string state="";
   color dot=BoxGood;
   if(alarm) { state=(halted ? "STOPPED: " : "")+guardMsg; dot=BoxBad; }
   else if(open) { state="In a trade"; dot=BoxTrade; }
   else if(guardMsg!="") { state=guardMsg; dot=BoxWait; }
   else if(trend==0) { state="Waiting for the first 4H break"; dot=BoxWait; }
   else if(!InWindow(lastEt)) { state="No new trades until "+Clock(EntryStart)+" NY"; dot=BoxWait; }
   else if(working!=NULL) state="Order waiting: "+(working.Dir>0 ? "BUY " : "SELL ")+DoubleToString(workLots[0]+workLots[1],2)+" at "+F(working.Entry);
   else state="Ready, looking for a setup";
   string note="";
   if(!alarm && !open && guardMsg=="" && ready && trend!=0 && TradePullback && FreshBreak()) note="Pullback entry waits: fresh 4H break";
   if(note=="" && ready && !HoldOvernight && lastEt<closeEt && EarlyClose(DateOf(sessionEnd))) note="Early close today: trades are closed at "+Clock(Hm(closeEt))+" NY";

   // Today = the trading day from 18:00 to 17:00 New York: closed trades plus what the open trade made since it began.
   double closed=ClosedPnl()-sessStartPnl,day=ClosedPnl()+openPnl-sessStartEq;
   double leftDay=dayLimit>0 ? DayLimit()+ClosedPnl()+openPnl-DayStart() : 0,leftAll=maxLimit>0 ? ClosedPnl()+openPnl-LossFloor() : 0;

   string key=state+note+TimeToString(ny)+DoubleToString(day,0)+DoubleToString(openPnl,0)+DoubleToString(closed,0)+DoubleToString(curStop,1)+IntegerToString(tradesToday)+IntegerToString(trend)+DoubleToString(leftAll,0)+(ready ? F(ema) : "");
   if(key==panelKey) return;
   panelKey=key;

   scale=(double)TerminalInfoInteger(TERMINAL_SCREEN_DPI)/96.0;
   if(scale<=0) scale=1;
   if(FindDraw(Pfx+"panel")==NULL) PanelRect("panel",PanelX,PanelY,Px(280),Px(100),BoxBack);       // first, so it lies behind the text
   rowNo=0; rowY=PanelY+Px(8);
   Row("GOLD ICT BOT",BoxSmall,HoldOvernight ? "OVERNIGHT MODE" : "DAY MODE",BoxSmall,small);
   Wrapped(state=="" ? "Starting" : state,dot,PanelTextSize,40);
   if(note!="") Wrapped(note,BoxSmall,small,46);
   if(ready)
     {
      datetime last=LastTradeDay();
      if(ShowWeekNote && WeeklyTrade && !HoldOvernight && !TradedThisWeek() && DateOf(sessionEnd)>=last)
         Wrapped("No trade till "+DayName((datetime)((long)last-86400))+". "+(halted ? "Place one trade yourself to keep the account active" : "Weekly trade comes "+DayName(last)+" "+Clock(WeeklyTradeTime)+" NY"),halted ? BoxBad : BoxWait,small,46);
      Row("New York time",BoxSmall,StringSubstr(DayName(ny),0,3)+" "+Clock(Hm(ny)),BoxText,PanelTextSize);
      Row("Today",BoxSmall,Plus(day),PnlColor(day),big);
      Row("closed "+Plus(closed),BoxSmall,"open "+Plus(day-closed),BoxSmall,small);
      if(dayLimit>0) Row("Daily loss left",BoxSmall,Money(MathMax(0.0,leftDay)),leftDay<RiskNow() ? BoxWait : BoxText,PanelTextSize);
      if(maxLimit>0) Row("Maximum loss left",BoxSmall,Money(MathMax(0.0,leftAll)),leftAll<RiskNow() ? BoxWait : BoxText,PanelTextSize);
      Row("Loss per trade",BoxSmall,Money(RiskNow())+(LotMode==LOTS_AUTO ? ", auto lot" : ", NinjaTrader size"),BoxText,PanelTextSize);
      string step=RiskStep();
      if(step!="") Row(step,BoxSmall,"profit now "+Plus(ClosedPnl()),BoxSmall,small);
      Row("4H trend",BoxSmall,trend>0 ? "UP" : trend<0 ? "DOWN" : "none yet",trend>0 ? BoxGood : trend<0 ? BoxBad : BoxText,PanelTextSize);
      string range="none yet";
      if(rHigh!=NULL && rLow!=NULL) range=F(rLow.P)+" - "+F(rHigh.P);
      Row("4H range",BoxSmall,range,BoxText,PanelTextSize);
      Row("Trades today",BoxSmall,IntegerToString(tradesToday)+" of "+IntegerToString(MaxTradesPerDay),BoxText,PanelTextSize);
     }
   if(open)
     {
      double span=live.Tp2-curStop,way=span==0 ? 0 : MathMax(0.01,MathMin(0.99,(bid-curStop)/span));
      Row((posDir>0 ? "BUY " : "SELL ")+DoubleToString(posLots,2)+" at "+F(posPrice),BoxText,Plus(openPnl),PnlColor(openPnl),big);
      PanelRect("bar1",PanelX+Px(10),rowY,Px(260),Px(4),BoxTile);                                  // from the stop (left) to the target (right)
      PanelRect("bar2",PanelX+Px(10),rowY,(int)MathMax(1,MathRound(Px(260)*way)),Px(4),PnlColor(openPnl));
      rowY+=Px(8);
      Row("Stop "+F(curStop)+Pts(posDir,posPrice,curStop),BoxSmall,"Target "+F(live.Tp2)+Pts(posDir,posPrice,live.Tp2),BoxSmall,small);
     }
   else { Drop("bar1"); Drop("bar2"); }
   for(int k=rowNo; k<rowsBefore; k++) { Drop("pl"+IntegerToString(k)); Drop("pr"+IntegerToString(k)); }
   rowsBefore=rowNo;
   PanelRect("panel",PanelX,PanelY,Px(280),rowY-PanelY+Px(6),BoxBack);
   ChartRedraw();
  }
//+------------------------------------------------------------------+
