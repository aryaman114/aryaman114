// Runs XAUUSD_SessionSweep.mq5 itself (through mt5_stub.h) over 5-minute bars.
// usage: bt bars.csv trades.csv [spread]      bars.csv: unix_time_utc,open,high,low,close
// Set inputs at build time, see run.sh.
#include "mt5_stub.h"
#include "ea.h"
int main(int c, char** a)
{
   std::ifstream f(a[1]); string l;
   if (c > 3) Spread = atof(a[3]);
   Verbose = getenv("VERBOSE") != nullptr;
   while (std::getline(f, l)) {
      MqlRates b; long t; if (sscanf(l.c_str(), "%ld,%lf,%lf,%lf,%lf", &t, &b.open, &b.high, &b.low, &b.close) != 5) continue;
      b.time = t + 2 * 3600 + (IsUSDST(t) ? 3600 : 0);      // a GMT+2/+3 broker
      M5.push_back(b); }
   double e = 0; int cnt = 0; H1upto.resize(M5.size());
   for (size_t k = 0; k < M5.size(); k++) {
      if (k && M5[k].time / 3600 != M5[k - 1].time / 3600) { e = cnt ? e + (M5[k - 1].close - e) * 2 / (InpEmaPeriod + 1) : M5[k - 1].close; H1ema.push_back(e); cnt++; }
      H1upto[k] = cnt; }
   if (OnInit() != INIT_SUCCEEDED) return 1;
   for (K = 0; K < (int)M5.size(); K++) { OnTick(); Fills(); }
   std::ofstream o(a[2]);
   auto ts = [](datetime t) { char b[32]; time_t x = ToNY(ToUTC(t, 7200)); tm g; gmtime_r(&x, &g); strftime(b, 32, "%Y-%m-%d %H:%M", &g); return string(b); };
   for (Tr& t : trades) o << ts(t.in) << (t.magic == InpMagic ? ",N," : ",A,") << t.dir << StringFormat(",%.2f,%.2f,%.2f,%.2f,", t.e, t.sl, t.tp, t.x) << t.why << StringFormat(",%.2f\n", t.lots);
   printf("%zu bars, %d orders, %d deleted, %zu trades\n", M5.size(), nPlaced, nDeleted, trades.size());
}
