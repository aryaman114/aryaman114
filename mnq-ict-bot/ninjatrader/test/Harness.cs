// Runs MNQICTLiquiditySweep over a CSV of 1-minute bars and prints its trades.
// usage: mono harness.exe bars.csv [key=value ...]
// CSV: timestamp,open,high,low,close   (timestamp = bar OPEN time, New York, ISO format)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using NinjaTrader.NinjaScript.Strategies;

public static class Harness
{
    public static int Main(string[] args)
    {
        var times = new List<DateTime>();
        var o = new List<double>(); var h = new List<double>(); var l = new List<double>(); var c = new List<double>();
        bool header = true;
        foreach (string line in File.ReadAllLines(args[0]))
        {
            if (header) { header = false; continue; }
            string[] f = line.Split(',');
            string ts = f[0];
            if (ts.Length > 19) ts = ts.Substring(0, 19);   // drop the UTC offset: times are already New York
            times.Add(DateTime.ParseExact(ts, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
            o.Add(double.Parse(f[1], CultureInfo.InvariantCulture)); h.Add(double.Parse(f[2], CultureInfo.InvariantCulture));
            l.Add(double.Parse(f[3], CultureInfo.InvariantCulture)); c.Add(double.Parse(f[4], CultureInfo.InvariantCulture));
        }
        TimeZoneInfo ny;
        try { ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
        catch (Exception) { ny = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }

        var s = new MNQICTLiquiditySweep();
        var overrides = new List<string>();
        for (int i = 1; i < args.Length; i++) overrides.Add(args[i]);
        s.Overrides = st =>
        {
            var m = (MNQICTLiquiditySweep)st;
            foreach (string kv in overrides)
            {
                string[] p = kv.Split('=');
                var prop = typeof(MNQICTLiquiditySweep).GetProperty(p[0]);
                object v;
                if (prop.PropertyType.IsEnum) v = Enum.Parse(prop.PropertyType, p[1]);
                else v = Convert.ChangeType(p[1], prop.PropertyType, CultureInfo.InvariantCulture);
                prop.SetValue(m, v, null);
            }
            if (Environment.GetEnvironmentVariable("NT_VERBOSE") == "1") m.Quiet = false;
        };
        s.Run(times, o, h, l, c, ny);
        Console.WriteLine("setup,side,entry_time,entry,stop,target,exit_time,exit,reason,qty");
        foreach (var t in s.Trades)
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0},{1},{2:yyyy-MM-dd HH:mm},{3},{4},{5},{6:yyyy-MM-dd HH:mm},{7},{8},{9}",
                t.Signal.Substring(0, 1), t.Side == 1 ? "LONG" : "SHORT", t.EntryTime, t.Entry, t.Stop, t.Target,
                t.ExitTime, t.Exit, t.Reason, t.Qty));
        }
        return 0;
    }
}
