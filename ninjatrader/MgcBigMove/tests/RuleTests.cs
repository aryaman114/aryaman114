// Rule checks on real and made-up prices.  mono rt.exe bars.csv part(0-4)
using System; using System.Collections.Generic; using System.IO; using System.Linq; using NinjaTrader.Cbi; using NinjaTrader.NinjaScript.Strategies; using NinjaTrader.NinjaScript.DrawingTools;
static class RuleTests {
    static TimeZoneInfo Z(string s) { return TimeZoneInfo.FindSystemTimeZoneById(s); }
    static void Ok(bool c, string s) { Console.WriteLine((c ? "ok    " : "FAIL  ") + s); if (!c) Environment.ExitCode = 1; }
    static int M(DateTime t) { return (t.Hour * 60 + t.Minute + 360) % 1440; }
    static MgcBigMoveStrategy Run(List<Bar> b, string tz, Action<MgcBigMoveStrategy> f) { var s = new MgcBigMoveStrategy(); s.Run(b, Z(tz), x => { if (f != null) f((MgcBigMoveStrategy)x); }); return s; }
    static string Key(IEnumerable<Trade> t, int sign) { return string.Join(";", t.Select(x => x.Signal + x.Dir * sign + x.In.ToString("s") + x.Out.ToString("s") + x.Pts.ToString("0.0") + x.Why)); }
    static List<Bar> Random(int seed, int days, double vol) {
        var r = new Random(seed); var o = new List<Bar>(); double p = 4000; DateTime d = new DateTime(2026, 1, 4, 18, 0, 0);
        for (int k = 0; k < days; k++, d = d.AddDays(1)) { if (d.DayOfWeek == DayOfWeek.Friday || d.DayOfWeek == DayOfWeek.Saturday) continue;
            for (int i = 1; i <= 276; i++) { double a = p, h = p, l = p; for (int j = 0; j < 20; j++) { p += (r.NextDouble() + r.NextDouble() + r.NextDouble() - 1.5) * vol; h = Math.Max(h, p); l = Math.Min(l, p); } 
                p = Math.Round(p, 1); o.Add(new Bar { Ny = d.AddMinutes(5 * i), O = a, H = Math.Max(Math.Max(a, p), Math.Round(h, 1)), L = Math.Min(Math.Min(a, p), Math.Round(l, 1)), C = p }); } p = Math.Max(p, 2000); }
        return o; }
    static void Rules(MgcBigMoveStrategy s, string n) {
        bool time = true, risk = true, one = true, flat = true;
        foreach (var t in s.Trades) { int m = M(t.Sent), i = M(t.In), o = M(t.Out); bool asia = t.Signal != "New York";
            time &= asia ? m >= 160 && m <= 190 && i <= 195 : m >= 865 && m <= 880 && i <= m + 20;
            risk &= Math.Abs(t.E - t.S) <= (asia ? 17.5 : 25) + 0.051 && (t.S - t.E) * t.Dir < 0 && (t.T - t.E) * t.Dir > 0;
            flat &= t.Out.Date.AddHours(0) <= t.In.AddDays(1) && (t.Signal == "Asia bank" ? o <= 365 : t.Signal == "Asia runner" ? o <= 845 : o <= 1025); }
        one = s.Trades.GroupBy(t => t.Signal + t.Sent.AddHours(6).Date).All(g => g.Select(t => t.Sent).Distinct().Count() == 1);
        Ok(time && risk && one && flat, n + ": " + s.Trades.Count + " fills, times " + time + ", risk " + risk + ", one a session " + one + ", flat in time " + flat); }
    static void Main(string[] a) {
        string part = a[1], ny = "America/New_York"; List<Bar> all = Backtest.Load(a[0]), y26 = all.Where(b => b.Ny >= new DateTime(2025, 11, 15)).ToList();
        if (part == "0") { Draw.Record = true; Rules(Run(all, ny, x => { x.MinMovePercent = 0; x.MaxDrawdown = 0; }), "real prices, no filter"); }
        if (part == "1") { var s = Run(y26, ny, null); string k = Key(s.Trades, 1); foreach (string z in new[] { "Asia/Kolkata", "UTC", "Asia/Tokyo" }) Ok(k == Key(Run(y26, z, null).Trades, 1), "same trades on a PC set to " + z);
            var cut = Run(y26.Take(y26.Count * 2 / 3).ToList(), ny, null); DateTime end = y26[y26.Count * 2 / 3].Ny.AddDays(-2); Ok(Key(s.Trades.Where(t => t.Out < end), 1) == Key(cut.Trades.Where(t => t.Out < end), 1), "no look-ahead: cutting off the future changes nothing"); }
        if (part == "2") { // mirror: percent filters depend on price level, so they are off here
            var up = Random(5, 200, 1.6); var dn = up.Select(b => new Bar { Ny = b.Ny, O = 8000 - b.O, H = 8000 - b.L, L = 8000 - b.H, C = 8000 - b.C }).ToList();
            Action<MgcBigMoveStrategy> f = x => { x.MinMovePercent = 0; x.AsiaMinRangePercent = 0; x.NewYorkMinRangePercent = 0; x.MaxDrawdown = 0; x.MonthlyLossLimit = 0; };
            var u = Run(up, ny, f); Ok(u.Trades.Count > 50 && Key(u.Trades, 1) == Key(Run(dn, ny, f).Trades, -1), "buys and sells are mirror images (" + u.Trades.Count + " trades)"); }
        if (part == "3") { double sum = 0, sq = 0; int n = 0; for (int q = 0; q < 12; q++) { var s = Run(Random(100 + q, 300, 1.6), ny, x => { x.MinMovePercent = 0; x.AsiaMinRangePercent = 0; x.NewYorkMinRangePercent = 0; x.MaxDrawdown = 0; x.MonthlyLossLimit = 0; }); s.SlipPts = 0;
                if (q == 0) Rules(s, "random prices"); foreach (var t in s.Trades) { double r = (t.Pts + (t.Why == "Profit target" ? 0 : 0.2)) / Math.Abs(t.E - t.S); sum += r; sq += r * r; n++; } }
            double av = sum / n, se = Math.Sqrt((sq / n - av * av) / n); Ok(av < 2 * se, "random prices: " + n + " trades average " + av.ToString("0.000") + "R (+-" + se.ToString("0.000") + "), must not be a profit (a profit would mean look-ahead)"); }
        if (part == "4") {
            string file = Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "MgcBigMove_Test1.csv"); File.Delete(file);
            // partial fills: lots arrive one by one, the rest is cancelled
            var p = new MgcBigMoveStrategy(); p.PartFill = o => 1; p.Run(y26, Z(ny), x => { var q = (MgcBigMoveStrategy)x; q.AsiaBankLots = 2; q.AsiaRunnerLots = 2; q.NewYorkLots = 3; q.DailyLossLimit = q.MonthlyLossLimit = q.MaxDrawdown = 0; });
            Rules(p, "partial fills"); Ok(p.Trades.GroupBy(t => t.Signal + t.Sent).Any(g => g.Count() > 1) && p.OpenT.Count == 0, "partly filled orders are managed to the end");
            // rejected order
            var r = new MgcBigMoveStrategy { RejectNext = true }; r.Run(y26, Z(ny), null); Ok(r.Log.Any(l => l.Contains("REJECTED")) && r.Trades.Count > 20, "a rejected order does not stop later sessions");
            // live from the middle: only live trades are saved and counted, and a restart reads them back
            int from = y26.FindIndex(b => b.Ny >= new DateTime(2026, 3, 2)); Action<Strategy> acc = x => { x.Account.Name = "Test1"; };
            var l1 = new MgcBigMoveStrategy { RealtimeFrom = from }; l1.Run(y26, Z(ny), acc); string[] saved = File.ReadAllLines(file); int live = l1.Trades.Count(t => t.Sent >= y26[from].Ny);
            Ok(saved.Length == live && live > 10, "live results saved: " + saved.Length + " of " + live); Ok(l1.Alarms.Count > live, "alerts sent: " + l1.Alarms.Count);
            File.WriteAllText(file, "2026-03-02,Asia bank,-1900.00\n"); var l2 = new MgcBigMoveStrategy { RealtimeFrom = from }; l2.Run(y26, Z(ny), acc);
            Ok(l2.Trades.All(t => t.Sent < y26[from].Ny) && Draw.Fixed.Contains("STOPPED"), "after a restart the saved $1,900 loss still blocks trading (max drawdown)");
            File.WriteAllText(file, "2026-03-02,Asia bank,-900.00\n"); var l3 = new MgcBigMoveStrategy { RealtimeFrom = from }; l3.Run(y26, Z(ny), acc); var lt = l3.Trades.Where(t => t.Sent >= y26[from].Ny).ToList();
            Ok(lt.Count > 0 && lt.All(t => t.Sent >= new DateTime(2026, 3, 31, 18, 0, 0)), "after a $900 loss in March the next trade is in April"); File.Delete(file);
            // contract roll
            var c = new MgcBigMoveStrategy { RealtimeFrom = from }; c.Run(y26, Z(ny), x => { acc(x); x.Instrument.Expiry = new DateTime(2026, 6, 1); }); Ok(c.Trades.Any(t => t.Sent >= y26[from].Ny) && c.Trades.All(t => t.Sent < new DateTime(2026, 5, 28, 18, 0, 0)), "no new trades within 3 days of the delivery month"); File.Delete(file);
            var w = new MgcBigMoveStrategy(); w.Run(y26, Z(ny), x => x.BarsPeriod.Value = 15); Ok(w.Trades.Count == 0, "wrong chart: does not trade"); }
    }
}
