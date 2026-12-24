// Backtest on real 1-minute bars.
//   input : CSV, one bar per line, New York time, bar CLOSE stamp:  yyyy-MM-dd HH:mm:ss,open,high,low,close
//   output: a table per setting variant, by year; the trades of the default settings go to the second path
//   A third argument (0-5) runs one variant only, so they can run in parallel.
//   costs : $1.50 round-trip commission per contract, 1 tick slippage on stops and timed exits
//   build : mcs -main:Backtest -r:System.ComponentModel.DataAnnotations.dll -out:bt.exe tests/NtStub.cs tests/Backtest.cs Ict2022ModelStrategy.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NinjaTrader.NinjaScript.Strategies;

static class Backtest
{
    static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    static double Usd(Trade t)
    {
        double points = (t.X - t.E) * t.Dir - (t.Why == "Profit target" ? 0 : 0.25);
        return (points * 2 - 1.5) * t.Qty;
    }

    static void Row(string name, List<Trade> l)
    {
        double cum = 0, peak = 0, dd = 0, won = 0, lost = 0, r = 0;
        foreach (Trade t in l)
        {
            double d = Usd(t);
            cum += d; peak = Math.Max(peak, cum); dd = Math.Max(dd, peak - cum);
            if (d > 0) won += d; else lost -= d;
            r += d / (Math.Abs(t.E - t.S) * 2 * t.Qty);
        }
        int n = l.Count;
        Console.WriteLine(string.Format(Ci, "{0,-8} trades {1,4}  win {2,3:0}%  target {3,3}  stop {4,3}  timed {5,3}  net {6,8:0}  PF {7,5:0.00}  maxDD {8,6:0}  avgR {9,6:0.000}",
            name, n, n == 0 ? 0 : 100.0 * l.Count(t => Usd(t) > 0) / n, l.Count(t => t.Why == "Profit target"), l.Count(t => t.Why == "Stop loss"),
            l.Count(t => t.Why != "Profit target" && t.Why != "Stop loss"), cum, lost > 0 ? won / lost : 0, dd, n == 0 ? 0 : r / n));
    }

    static void Main(string[] a)
    {
        TimeZoneInfo ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        List<Bar> bars = File.ReadLines(a[0]).Where(x => x.Length > 10 && char.IsDigit(x[0])).Select(x => x.Split(','))
            .Select(f => new Bar { Ny = DateTime.ParseExact(f[0], "yyyy-MM-dd HH:mm:ss", Ci), O = double.Parse(f[1], Ci), H = double.Parse(f[2], Ci), L = double.Parse(f[3], Ci), C = double.Parse(f[4], Ci) }).ToList();
        for (int i = 1; i < bars.Count; i++)
            if (bars[i].Ny <= bars[i - 1].Ny) throw new Exception("bars not in time order at " + bars[i].Ny);
        List<int> am = bars.Where(b => b.Ny.Hour >= 9 && b.Ny.Hour < 12).GroupBy(b => b.Ny.Date).Select(g => g.Count()).ToList();
        Console.WriteLine("{0} bars, {1:yyyy-MM-dd} to {2:yyyy-MM-dd}, {3} AM sessions ({4} with missing bars), {5} overnight bars 18:00-09:00",
            bars.Count, bars[0].Ny, bars.Last().Ny, am.Count, am.Count(n => n < 170), bars.Count(b => b.Ny.Hour >= 18 || b.Ny.Hour < 9));

        var variants = new Dictionary<string, Action<Ict2022ModelStrategy>> {
            { "DEFAULT (HTF PDA on, flat 11:59, 2R)", x => { } },
            { "HTF PDA off", x => x.RequireHtfPda = false },
            { "flat 15:55", x => x.FlattenTime = 1555 },
            { "HTF PDA off, flat 15:55", x => { x.RequireHtfPda = false; x.FlattenTime = 1555; } },
            { "target opposing liquidity, flat 15:55", x => { x.TargetMode = Ict2022Target.OpposingLiquidity; x.FlattenTime = 1555; } },
            // picked by tests/Optimize.cs on 2021-2024 only; 2025-2026 is the unseen test
            { "GRID WINNER 2021-2024: HTF PDA off, trend 20, from 09:30, flat 15:55, 50% entry, 3R", x => { x.RequireHtfPda = false; x.TrendDays = 20; x.EntryStart = 930; x.FlattenTime = 1555; x.EntryFibPercent = 50; x.RewardRisk = 3; } },
        };
        bool first = true;
        int only = a.Length > 2 ? int.Parse(a[2]) : -1, index = 0;     // third argument: run one variant only
        foreach (var v in variants)
        {
            if (only >= 0 && index++ != only) continue;
            var s = new Ict2022ModelStrategy();
            s.Run(bars, ny, x => { var y = (Ict2022ModelStrategy)x; y.PrintEvents = false; v.Value(y); });
            Console.WriteLine("\n== " + v.Key);
            foreach (var g in s.Trades.GroupBy(t => t.In.Year)) Row(g.Key.ToString(), g.ToList());
            Row("ALL", s.Trades);
            Row("buys", s.Trades.Where(t => t.Dir > 0).ToList());
            Row("sells", s.Trades.Where(t => t.Dir < 0).ToList());
            Row("2021-24", s.Trades.Where(t => t.In.Year < 2025).ToList());
            Row("2025-26", s.Trades.Where(t => t.In.Year >= 2025).ToList());
            if (first && a.Length > 1)
                File.WriteAllLines(a[1], new[] { "entry_time,side,qty,entry,stop,target,exit,exit_time,reason,usd" }.Concat(s.Trades.Select(t =>
                    string.Format(Ci, "{0:yyyy-MM-dd HH:mm},{1},{2},{3},{4},{5},{6},{7:HH:mm},{8},{9:0.00}", t.In, t.Dir > 0 ? "BUY" : "SELL", t.Qty, t.E, t.S, t.T, t.X, t.Out, t.Why, Usd(t)))));
            first = false;
        }
    }
}
