// Stand-in for the parts of MetaTrader 5 the EA uses, with a bar-by-bar fill engine.
// Prices are bid. Limits need a trade-through, a stop wins when a bar touches both stop and target.
#pragma once
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cstdarg>
#include <cmath>
#include <ctime>
#include <string>
#include <vector>
#include <map>
#include <algorithm>
#include <fstream>
#include <iostream>
#include <type_traits>
typedef unsigned long ulong; typedef unsigned int uint; typedef long datetime; typedef std::string string; typedef unsigned color;
typedef int ENUM_LINE_STYLE;
enum { PERIOD_M5 = 5, PERIOD_H1 = 60, MODE_EMA, PRICE_CLOSE };
enum { INVALID_HANDLE = -1, INIT_SUCCEEDED = 0, INIT_FAILED = 1, INIT_PARAMETERS_INCORRECT = 2 };
enum { TIME_DATE = 1, MQL_TESTER = 1, SYMBOL_ASK, SYMBOL_BID, SYMBOL_VOLUME_STEP, SYMBOL_VOLUME_MIN, SYMBOL_VOLUME_MAX, SYMBOL_TRADE_STOPS_LEVEL, ACCOUNT_BALANCE };
enum { ORDER_MAGIC = 100, ORDER_SYMBOL, ORDER_TIME_SETUP, ORDER_TYPE, ORDER_TIME_GTC, POSITION_MAGIC, POSITION_SYMBOL, POSITION_TIME, DEAL_SYMBOL, DEAL_ENTRY, DEAL_MAGIC, DEAL_POSITION_ID };
enum { ORDER_TYPE_BUY = 0, ORDER_TYPE_SELL, ORDER_TYPE_BUY_LIMIT, ORDER_TYPE_SELL_LIMIT, DEAL_ENTRY_IN = 0, DEAL_ENTRY_OUT = 1, TRADE_RETCODE_DONE = 10009, TRADE_RETCODE_PLACED = 10008 };
enum { OBJ_TREND, OBJ_TEXT, OBJ_RECTANGLE, OBJPROP_COLOR, OBJPROP_STYLE, OBJPROP_WIDTH, OBJPROP_SELECTABLE, OBJPROP_TEXT, OBJPROP_FONTSIZE, OBJPROP_ANCHOR, OBJPROP_FILL, OBJPROP_BACK, ANCHOR_LEFT, STYLE_SOLID, STYLE_DASH, STYLE_DOT };
enum { clrGold = 1, clrRed, clrLimeGreen, clrGray, clrDodgerBlue, clrAqua, clrSeaGreen, clrIndianRed, clrMediumPurple, clrDarkOrange };
struct MqlRates { datetime time; double open, high, low, close; };
struct MqlDateTime { int year, mon, day, hour, min, sec, day_of_week, day_of_year; };
template <class T> struct Arr { std::vector<T> v; T& operator[](int i) { if (i < 0 || i >= (int)v.size()) { fprintf(stderr, "array out of range %d/%zu\n", i, v.size()); abort(); } return v[i]; } };
template <class T> int ArrayResize(Arr<T>& a, int n) { a.v.resize(n); return n; }
template <class T> void ZeroMemory(T& t) { memset(&t, 0, sizeof t); }
template <class A, class B> auto MathMax(A a, B b) -> typename std::common_type<A, B>::type { return a > b ? a : b; }
template <class A, class B> auto MathMin(A a, B b) -> typename std::common_type<A, B>::type { return a < b ? a : b; }
inline double MathFloor(double x) { return floor(x); } inline double MathRound(double x) { return round(x); }
inline double NormalizeDouble(double x, int d) { double p = pow(10, d); return round(x * p) / p; }
inline void TimeToStruct(datetime t, MqlDateTime& d) { time_t x = t; tm g; gmtime_r(&x, &g); d = { g.tm_year + 1900, g.tm_mon + 1, g.tm_mday, g.tm_hour, g.tm_min, g.tm_sec, g.tm_wday, g.tm_yday }; }
inline datetime StructToTime(const MqlDateTime& d) { tm g; memset(&g, 0, sizeof g); g.tm_year = d.year - 1900; g.tm_mon = d.mon - 1; g.tm_mday = d.day; g.tm_hour = d.hour; g.tm_min = d.min; g.tm_sec = d.sec; return timegm(&g); }
inline int StringFind(const string& a, const string& b) { size_t p = a.find(b); return p == string::npos ? -1 : (int)p; }
inline string StringSubstr(const string& a, int p, int l) { return a.substr(p, l); }
inline long StringToInteger(const string& a) { return atol(a.c_str()); }
inline string IntegerToString(long x) { return std::to_string(x); }
inline string DoubleToString(double x, int d) { char b[64]; snprintf(b, 64, "%.*f", d, x); return b; }
inline string StringFormat(const char* f, ...) { char b[512]; va_list a; va_start(a, f); vsnprintf(b, 512, f, a); va_end(a); return b; }
inline int StringReplace(string& s, const string& a, const string& b) { int c = 0; for (size_t p = 0; (p = s.find(a, p)) != string::npos; p += b.size()) { s.replace(p, a.size(), b); c++; } return c; }
inline string TimeToString(datetime t, int) { char b[32]; time_t x = t; tm g; gmtime_r(&x, &g); strftime(b, 32, "%Y.%m.%d", &g); return b; }

// ---------------------------------------------------------------- market
string _Symbol = "XAUUSD"; int _Digits = 2; double _Point = 0.01;
std::vector<MqlRates> M5; std::vector<double> H1ema; std::vector<int> H1upto;   // completed hours before bar k
int K = 0; double Spread = 0.30, Balance = 10000;
bool Verbose = false;
struct Ord { ulong id; int type; long magic; double lots, price, sl, tp; datetime t; };
struct Pos { ulong id; int dir; long magic; double lots, price, sl, tp; datetime t; int bar; };
struct Deal { ulong id, pos; long magic; int entry; datetime t; };
struct Tr { datetime in, out; long magic; int dir; double lots, e, sl, tp, x; string why; };
std::vector<Ord> orders; std::vector<Pos> poss; std::vector<Deal> deals; std::vector<Tr> trades; ulong NextId = 1; int oSel = -1, pSel = -1; std::vector<int> hSel;
int nPlaced = 0, nDeleted = 0;
struct Mark { int kind; datetime t1, t2; double p1, p2; int col; string text; }; std::map<string, Mark> marks;

inline datetime TimeCurrent() { return M5[K].time; } inline datetime TimeTradeServer() { return TimeCurrent(); } inline datetime TimeGMT() { return TimeCurrent(); }
inline int MQLInfoInteger(int) { return 1; }
inline datetime iTime(const string&, int, int) { return M5[K].time; }
inline int iMA(const string&, int, int, int, int, int) { return 1; } inline void IndicatorRelease(int) {}
inline int iBars(const string&, int) { return H1upto[K] + 1; }
inline int CopyBuffer(int, int, int start, int cnt, Arr<double>& e) { int last = H1upto[K] - start; if (last - cnt + 1 < 0) return -1; e.v.clear(); for (int i = last - cnt + 1; i <= last; i++) e.v.push_back(H1ema[i]); return cnt; }
inline int CopyRates(const string&, int, int start, int cnt, Arr<MqlRates>& r) { int end = K - start + 1, from = std::max(0, end - cnt); r.v.assign(M5.begin() + from, M5.begin() + std::max(from, end)); return (int)r.v.size(); }
inline double SymbolInfoDouble(const string&, int p) { switch (p) { case SYMBOL_BID: return M5[K].open; case SYMBOL_ASK: return M5[K].open + Spread; case SYMBOL_VOLUME_MAX: return 100; } return 0.01; }
inline long SymbolInfoInteger(const string&, int) { return 0; } inline double AccountInfoDouble(int) { return Balance; }
inline bool OrderCalcProfit(int type, const string&, double lots, double a, double b, double& out) { out = (b - a) * (type == ORDER_TYPE_BUY ? 1 : -1) * 100 * lots; return true; }
inline int OrdersTotal() { return (int)orders.size(); } inline ulong OrderGetTicket(int i) { oSel = i; return orders[i].id; }
inline long OrderGetInteger(int p) { Ord& o = orders[oSel]; return p == ORDER_MAGIC ? o.magic : p == ORDER_TYPE ? o.type : o.t; } inline string OrderGetString(int) { return _Symbol; }
inline int PositionsTotal() { return (int)poss.size(); } inline ulong PositionGetTicket(int i) { pSel = i; return poss[i].id; }
inline long PositionGetInteger(int p) { return p == POSITION_MAGIC ? poss[pSel].magic : poss[pSel].t; } inline string PositionGetString(int) { return _Symbol; }
inline bool HistorySelect(datetime a, datetime b) { hSel.clear(); for (int i = 0; i < (int)deals.size(); i++) if (deals[i].t >= a && deals[i].t <= b) hSel.push_back(i); return true; }
inline int HistoryDealsTotal() { return (int)hSel.size(); } inline ulong HistoryDealGetTicket(int i) { return deals[hSel[i]].id; }
inline long HistoryDealGetInteger(ulong id, int p) { for (auto& d : deals) if (d.id == id) return p == DEAL_ENTRY ? d.entry : p == DEAL_MAGIC ? d.magic : (long)d.pos; return 0; }
inline string HistoryDealGetString(ulong, int) { return _Symbol; }
template <class... A> void Print(A... a) { if (Verbose) { ((std::cerr << a), ...); std::cerr << "\n"; } }
template <class... A> void Comment(A...) {}
inline bool ObjectCreate(int, const string& n, int kind, int, datetime t1, double p1, datetime t2 = 0, double p2 = 0) { marks[n] = { kind, t1, t2, p1, p2, 0, "" }; return true; }
inline bool ObjectDelete(int, const string& n) { return marks.erase(n) > 0; }
inline void ObjectSetInteger(int, const string& n, int p, long v) { if (!marks.count(n)) { fprintf(stderr, "no object %s\n", n.c_str()); abort(); } if (p == OBJPROP_COLOR) marks[n].col = (int)v; }
inline void ObjectSetString(int, const string& n, int, const string& v) { marks[n].text = v; } inline void ObjectsDeleteAll(int, const string&) {}

inline void Close(int i, double px, const string& why) { Pos p = poss[i]; trades.push_back({ p.t, M5[K].time, p.magic, p.dir, p.lots, p.price, p.sl, p.tp, px, why }); deals.push_back({ NextId++, p.id, p.magic, DEAL_ENTRY_OUT, M5[K].time }); poss.erase(poss.begin() + i); }
struct CTrade {
  long magic = 0;
  void SetTypeFillingBySymbol(const string&) {} void SetDeviationInPoints(int) {} void SetExpertMagicNumber(ulong m) { magic = (long)m; }
  int ResultRetcode() { return TRADE_RETCODE_DONE; } string ResultRetcodeDescription() { return "done"; }
  bool Add(int type, double lots, double px, double sl, double tp) { orders.push_back({ NextId++, type, magic, lots, px, sl, tp, TimeCurrent() }); nPlaced++; return true; }
  bool BuyLimit(double l, double p, const string&, double sl, double tp, int, int, const string&) { if (p >= M5[K].open + Spread || sl >= p || tp <= p) { fprintf(stderr, "invalid buy limit\n"); abort(); } return Add(ORDER_TYPE_BUY_LIMIT, l, p, sl, tp); }
  bool SellLimit(double l, double p, const string&, double sl, double tp, int, int, const string&) { if (p <= M5[K].open || sl <= p || tp >= p) { fprintf(stderr, "invalid sell limit\n"); abort(); } return Add(ORDER_TYPE_SELL_LIMIT, l, p, sl, tp); }
  bool OrderDelete(ulong t) { for (size_t i = 0; i < orders.size(); i++) if (orders[i].id == t) { orders.erase(orders.begin() + i); nDeleted++; return true; } return false; }
  bool PositionClose(ulong t) { for (int i = 0; i < (int)poss.size(); i++) if (poss[i].id == t) { Close(i, poss[i].dir > 0 ? M5[K].open : M5[K].open + Spread, "flat"); return true; } return false; }
};
inline void Fills() {   // bar K trades after the EA has seen its open
  const MqlRates& b = M5[K];
  for (int i = (int)orders.size() - 1; i >= 0; i--) {
    Ord o = orders[i]; int d = o.type == ORDER_TYPE_BUY_LIMIT ? 1 : -1;
    if (d > 0 ? b.low + Spread < o.price : b.high > o.price) {
      double px = d > 0 ? std::min(o.price, b.open + Spread) : std::max(o.price, b.open);
      poss.push_back({ o.id, d, o.magic, o.lots, px, o.sl, o.tp, b.time, K }); deals.push_back({ NextId++, o.id, o.magic, DEAL_ENTRY_IN, b.time }); orders.erase(orders.begin() + i); } }
  for (int i = (int)poss.size() - 1; i >= 0; i--) {
    Pos p = poss[i]; bool first = p.bar == K;
    if (p.dir > 0) { if (b.low <= p.sl) Close(i, first ? p.sl : std::min(p.sl, b.open), "SL"); else if (!first && b.high >= p.tp) Close(i, p.tp, "TP"); }
    else { if (b.high + Spread >= p.sl) Close(i, first ? p.sl : std::max(p.sl, b.open + Spread), "SL"); else if (!first && b.low + Spread <= p.tp) Close(i, p.tp, "TP"); } }
}
