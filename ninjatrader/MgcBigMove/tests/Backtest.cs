// Runs the strategy file on 5-minute bars.  CSV: yyyy-MM-dd HH:mm (bar CLOSE, New York),open,high,low,close
//   mcs -langversion:5 -main:Backtest -out:bt.exe NtStub.cs Backtest.cs ../MgcBigMoveStrategy.cs
//   mono bt.exe bars.csv trades.csv [Setting=value ...]
using System; using System.Collections.Generic; using System.Globalization; using System.IO; using System.Linq; using NinjaTrader.NinjaScript.Strategies;
static class Backtest {
    static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    public static List<Bar> Load(string f) {
        return File.ReadLines(f).Select(x => x.Split(',')).Select(a => new Bar { Ny = DateTime.ParseExact(a[0], "yyyy-MM-dd HH:mm", Ci), O = double.Parse(a[1], Ci), H = double.Parse(a[2], Ci), L = double.Parse(a[3], Ci), C = double.Parse(a[4], Ci) }).ToList();
    }
    public static void Set(object s, string kv) {
        string[] p = kv.Split('='); var q = s.GetType().GetProperty(p[0]); if (q == null) throw new Exception("no setting " + p[0]);
        q.SetValue(s, Convert.ChangeType(p[1], q.PropertyType, Ci), null);
    }
    static void Main(string[] a) {
        var s = new MgcBigMoveStrategy();
        s.Run(Load(a[0]), TimeZoneInfo.FindSystemTimeZoneById("America/New_York"), x => { foreach (string kv in a.Skip(2)) Set(x, kv); });
        File.WriteAllLines(a[1], new[] { "sent,in,out,signal,dir,lots,entry,stop,target,exit,points,why" }.Concat(s.Trades.Select(t => string.Format(Ci, "{0:yyyy-MM-dd HH:mm},{1:yyyy-MM-dd HH:mm},{2:yyyy-MM-dd HH:mm},{3},{4},{5},{6},{7},{8},{9:0.00},{10:0.00},{11}", t.Sent, t.In, t.Out, t.Signal, t.Dir, t.Qty, t.E, t.S, t.T, t.X, t.Pts * t.Qty, t.Why))));
        double cum = 0, peak = 0, dd = 0; foreach (var t in s.Trades.OrderBy(t => t.Out)) { cum += t.Pts * t.Qty * 10 - 2.5 * t.Qty; peak = Math.Max(peak, cum); dd = Math.Max(dd, peak - cum); }
        Console.WriteLine(string.Format(Ci, "{0,-46} net ${1,6:0}  DD ${2,5:0}  | {3}", string.Join(" ", a.Skip(2).DefaultIfEmpty("DEFAULT")), cum, dd, string.Join("  ", s.Trades.GroupBy(t => t.Out.Year).Select(g => g.Key + ": " + (g.Sum(t => t.Pts * t.Qty * 10 - 2.5 * t.Qty)).ToString("0", Ci) + " (" + g.Count() + ")"))));
    }
}
