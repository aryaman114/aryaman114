// Runs a grid of settings on one period and writes one CSV line per setting. Bars after "to" are never loaded.
//   mono opt.exe bars.csv 2025-01-01 shard shards out.csv      (bars format: see Backtest.cs)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NinjaTrader.NinjaScript.Strategies;

static class Optimize
{
    static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    static double Usd(Trade t)
    {
        return (((t.X - t.E) * t.Dir - (t.Why == "Profit target" ? 0 : 0.25)) * 2 - 1.5) * t.Qty;
    }

    static void Main(string[] a)
    {
        TimeZoneInfo ny = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        int shard = int.Parse(a[2]), shards = int.Parse(a[3]), k = 0;
        List<Bar> bars = File.ReadLines(a[0]).TakeWhile(x => string.CompareOrdinal(x, a[1]) < 0).Select(x => x.Split(','))
            .Select(f => new Bar { Ny = DateTime.ParseExact(f[0], "yyyy-MM-dd HH:mm:ss", Ci), O = double.Parse(f[1], Ci), H = double.Parse(f[2], Ci), L = double.Parse(f[3], Ci), C = double.Parse(f[4], Ci) }).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var w = new StreamWriter(a[4]))
            foreach (bool htf in new[] { true, false })
            foreach (string dir in new[] { "both", "buys", "trend20", "trend50" })
            foreach (int start in new[] { 900, 930 })
            foreach (int flat in new[] { 1159, 1555 })
            foreach (double fib in new[] { 50.0, 62.0, 70.5 })
            foreach (double disp in new[] { 1.0, 1.5 })
            foreach (double rr in new[] { 1.0, 1.5, 2.0, 3.0 })
            {
                if (k++ % shards != shard) continue;
                var s = new Ict2022ModelStrategy();
                s.Run(bars, ny, x =>
                {
                    var y = (Ict2022ModelStrategy)x;
                    y.PrintEvents = false; y.ShowDrawings = false;
                    y.RequireHtfPda = htf; y.TradeShorts = dir != "buys"; y.TrendDays = dir == "trend20" ? 20 : dir == "trend50" ? 50 : 0;
                    y.EntryStart = start; y.FlattenTime = flat; y.EntryFibPercent = fib; y.DisplacementAtr = disp; y.RewardRisk = rr;
                });
                List<Trade> l = s.Trades;
                double[] r = l.Select(t => Usd(t) / (Math.Abs(t.E - t.S) * 2 * t.Qty)).ToArray();
                double avg = r.Length == 0 ? 0 : r.Average(), sd = r.Length < 2 ? 0 : Math.Sqrt(r.Sum(q => (q - avg) * (q - avg)) / (r.Length - 1));
                double won = l.Where(t => Usd(t) > 0).Sum(t => Usd(t)), lost = -l.Where(t => Usd(t) <= 0).Sum(t => Usd(t));
                w.WriteLine(string.Join(",", new object[] { htf, dir, start, flat, fib, disp, rr, l.Count, won - lost, lost > 0 ? won / lost : 0, avg, sd }
                    .Concat(Enumerable.Range(2021, 6).Select(y => (object)l.Where(t => t.In.Year == y).Sum(t => Usd(t)))).Select(o => Convert.ToString(o, Ci))));
                w.Flush();
                if (k <= shards) Console.WriteLine("first run took " + clock.Elapsed.TotalSeconds.ToString("0.0", Ci) + " s");
            }
    }
}
