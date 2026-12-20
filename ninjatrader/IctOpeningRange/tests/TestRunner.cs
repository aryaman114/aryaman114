// Test bench for IctOpeningRangeStrategy (runs outside NinjaTrader with Mono / .NET).
//   1. A scripted sell day with a known answer (raid, MSS, displacement FVG, fill, range-size target).
//   2. Many weeks of made-up MNQ and MGC 1-minute data for each session and setting variant,
//      with rule checks on every order, fill and exit.
// Made-up prices say nothing about whether the strategy makes money.
using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Strategies;

public static class TestRunner
{
    static int failures;

    static void Fail(string msg)
    {
        failures++;
        Console.WriteLine("  FAIL: " + msg);
    }

    static Instrument Make(string name)
    {
        Instrument i = new Instrument();
        i.MasterInstrument = new MasterInstrument();
        i.MasterInstrument.Name = name;
        i.MasterInstrument.TickSize = name == "MGC" ? 0.1 : 0.25;
        i.MasterInstrument.PointValue = name == "MGC" ? 10 : 2;
        return i;
    }

    static IctOpeningRangeStrategy NewStrategy(string sym)
    {
        NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = NyZone();
        IctOpeningRangeStrategy s = new IctOpeningRangeStrategy();
        s.Instrument = Make(sym);
        s.Defaults();
        s.Quiet = true;
        return s;
    }

    static TimeZoneInfo NyZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
        catch (Exception) { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
    }

    // ------------------------------------------------------------------ data
    class Data
    {
        public List<DateTime> T = new List<DateTime>();
        public List<double> O = new List<double>(), H = new List<double>(), L = new List<double>(), C = new List<double>();
        public void Add(DateTime close, double o, double h, double l, double c)
        {
            T.Add(close); O.Add(o); H.Add(Math.Max(h, Math.Max(o, c))); L.Add(Math.Min(l, Math.Min(o, c))); C.Add(c);
        }
    }

    static double Round(double p, double tick) { return Math.Round(p / tick) * tick; }

    /// <summary>Random 1-minute bars, Sunday 18:00 to Friday 17:00 NY, with a daily 17:00-18:00 break,
    /// time-of-day volatility and short trending bursts (so raids, MSS and FVGs happen).</summary>
    static Data Random(string sym, int weeks, int seed)
    {
        Random rnd = new Random(seed);
        double tick = sym == "MGC" ? 0.1 : 0.25;
        double px = sym == "MGC" ? 4200 : 21000;
        double baseSd = sym == "MGC" ? 0.55 : 4.0;
        Data d = new Data();
        DateTime day = new DateTime(2026, 1, 4);   // a Sunday
        double drift = 0; int driftLeft = 0;
        for (int w = 0; w < weeks; w++)
        {
            for (int dd = 0; dd < 5; dd++)
            {
                DateTime sessionStart = day.AddDays(w * 7 + dd).AddHours(18);   // 18:00 the day before
                for (int m = 0; m < 23 * 60; m++)
                {
                    DateTime start = sessionStart.AddMinutes(m);
                    int tod = start.Hour * 60 + start.Minute;
                    double vol = tod >= 570 && tod < 690 ? 2.0 : tod >= 690 && tod < 960 ? 1.3 : tod >= 420 && tod < 570 ? 1.2
                               : tod >= 120 && tod < 300 ? 1.0 : 0.5;
                    if (tod == 510 || tod == 600) vol *= 3;   // 8:30 / 10:00 data
                    if (driftLeft <= 0)
                    {
                        driftLeft = rnd.Next(5, 40);
                        drift = rnd.NextDouble() < 0.35 ? (rnd.NextDouble() - 0.5) * 2.4 * baseSd : 0;
                    }
                    driftLeft--;
                    double o = px, h = px, l = px, c = px;
                    for (int k = 0; k < 4; k++)
                    {
                        c += (drift * vol) / 4 + Gauss(rnd) * baseSd * vol / 2;
                        h = Math.Max(h, c); l = Math.Min(l, c);
                    }
                    h += Math.Abs(Gauss(rnd)) * baseSd * vol * 0.25;
                    l -= Math.Abs(Gauss(rnd)) * baseSd * vol * 0.25;
                    o = Round(o, tick); h = Round(h, tick); l = Round(l, tick); c = Round(c, tick);
                    d.Add(start.AddMinutes(1), o, h, l, c);
                    px = c;
                }
            }
        }
        return d;
    }

    static double Gauss(Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Sin(2 * Math.PI * u2);
    }

    // ------------------------------------------------------------------ scripted day
    static Data Scripted()
    {
        Data d = new Data();
        DateTime start = new DateTime(2026, 3, 2, 18, 0, 0).AddDays(-1);   // Sunday 18:00 -> Monday
        double p = 21000;
        int i = 0;
        // quiet: alternating small candles around 21000, overlapping, so no gaps
        while (true)
        {
            DateTime s = start.AddMinutes(i);
            if (s.Hour == 9 && s.Minute == 30) break;
            double c = i % 2 == 0 ? p + 0.25 : p - 0.25;
            d.Add(s.AddMinutes(1), p, Math.Max(p, c) + 0.5, Math.Min(p, c) - 0.5, c);
            i++;
        }
        DateTime t930 = start.AddMinutes(i);
        double[,] k = {
            // o, h, l, c  from 9:30
            {21000,21003,20999,21002},{21002,21005,21001,21004},{21004,21007,21003,21006},{21006,21009,21005,21008},
            {21008,21011,21007,21010},{21010,21012,21008,21009},{21009,21010,21006,21007},{21007,21008,21005,21006},
            {21006,21009,21005.5,21008},{21008,21013,21007,21012},{21012,21017,21011,21016},{21016,21020,21015,21019},
            {21019,21023,21018,21022},{21022,21025,21021,21023},{21023,21024,21020,21021},
            {21021,21021.5,21004,21005},          // 9:45 displacement
            {21005,21007,21001,21002},            // 9:46 MSS, FVG 21007-21020
            {21002,21003,20999,21000},{21000,21001,20997,20998},{20998,21000,20996,20999},{20999,21000,20997,20998},
            {20998,20999,20996,20997},{20997,20998,20995,20996},{20996,20999,20995.5,20998},{20998,21000,20996,20999},
            {20999,21001,20997,21000},{21000,21001,20998,20999},{20999,21000,20997,20998},{20998,21000,20997,20999},
            {20999,21000,20997,20998},            // 9:59
            {20998,21000,20996,20999},{20999,21001,20997,21000},{21000,21002,20998,21001},   // 10:00-10:02 (blackout)
            {21001,21004,21000,21003},{21003,21006,21002,21005},{21005,21008,21004,21006},   // 10:03-10:05: fills at 21007
            {21006,21007,21001,21002},{21002,21003,20996,20997},{20997,20998,20990,20991},
        };
        int n = k.GetLength(0);
        for (int j = 0; j < n; j++)
            d.Add(t930.AddMinutes(j + 1), k[j, 0], k[j, 1], k[j, 2], k[j, 3]);
        // steady decline to 20958, then quiet to 12:30
        p = k[n - 1, 3];
        int m = n;
        while (p > 20958)
        {
            double c = p - 1.25;
            d.Add(t930.AddMinutes(++m), p, p + 0.75, c - 0.75, c);
            p = c;
        }
        while (t930.AddMinutes(m).Hour < 12 || t930.AddMinutes(m).Minute < 30)
        {
            double c = m % 2 == 0 ? p + 0.25 : p - 0.25;
            d.Add(t930.AddMinutes(++m), p, Math.Max(p, c) + 0.5, Math.Min(p, c) - 0.5, c);
        }
        return d;
    }

    static string dumpPath;

    /// <summary>Bars from 9:00 to 11:15 and the strategy's drawings, for tests/draw_chart.py.</summary>
    static void Dump(IctOpeningRangeStrategy s, Data d)
    {
        System.Text.StringBuilder sb = new System.Text.StringBuilder();
        System.Globalization.CultureInfo ci = System.Globalization.CultureInfo.InvariantCulture;
        sb.Append("{\"bars\":[");
        bool first = true;
        for (int i = 0; i < d.T.Count; i++)
        {
            int tod = Tod(d.T[i]) - 1;
            if (d.T[i].Day != 2 || tod < 540 || tod > 675) continue;
            sb.Append(first ? "" : ",").Append(string.Format(ci, "[{0},\"{1}\",{2},{3},{4},{5}]", i, d.T[i].ToString("HH:mm"), d.O[i], d.H[i], d.L[i], d.C[i]));
            first = false;
        }
        sb.Append("],\"draw\":[");
        first = true;
        foreach (NinjaTrader.NinjaScript.DrawingTools.DrawCall c in s.Drawings.Values)
        {
            sb.Append(first ? "" : ",").Append(string.Format(ci, "{{\"kind\":\"{0}\",\"tag\":\"{1}\",\"text\":\"{2}\",\"b1\":{3},\"b2\":{4},\"y1\":{5},\"y2\":{6},\"brush\":\"{7}\"}}",
                c.Kind, c.Tag, (c.Text ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n"), c.Bar1, c.Bar2, c.Y1, c.Y2, c.Brush));
            first = false;
        }
        sb.Append("]}");
        System.IO.File.WriteAllText(dumpPath, sb.ToString());
        Console.WriteLine("  chart data written to " + dumpPath);
    }

    static void RunScripted()
    {
        Console.WriteLine("Scripted MNQ sell day (AM range)");
        IctOpeningRangeStrategy s = NewStrategy("MNQ");
        Data d = Scripted();
        s.Run(d.T, d.O, d.H, d.L, d.C);
        if (dumpPath != null) Dump(s, d);
        foreach (string line in s.Log) Console.WriteLine("    " + line);
        List<EngineEvent> sub = s.Events.Where(e => e.Kind == "submit").ToList();
        List<EngineEvent> fills = s.Events.Where(e => e.Kind == "fill").ToList();
        List<EngineEvent> exits = s.Events.Where(e => e.Kind == "exit").ToList();
        if (sub.Count < 1) { Fail("no order"); return; }
        EngineEvent o = sub[0];
        Expect(!o.IsLong, "first order is a sell");
        Expect(Near(o.Price, 21007), "entry 21007 (FVG edge), got " + o.Price);
        Expect(Near(o.Stop, 21026), "stop 21026 (raid 21025 + 1), got " + o.Stop);
        Expect(Near(o.Target, 20977), "TP 20977 (one range size, 30 points, below the entry), got " + o.Target);
        Expect(o.Qty == 5, "5 contracts for 200 $, got " + o.Qty);
        Expect(o.Time.Hour == 10 && o.Time.Minute == 2, "order sent at 10:02 (after the 10:00 news blackout), got " + o.Time.ToString("HH:mm"));
        Expect(fills.Count >= 1 && Near(fills[0].Price, 21007), "filled at 21007");
        Expect(exits.Count >= 1 && exits[0].Name == "Profit target", "closed at the target");
        Trade t = s.SystemPerformance.AllTrades[0];
        Expect(Near(t.ProfitCurrency - t.Commission, 295), "P&L +295 $ (30 points x 5 x 2 $ - 5 $ commission), got " + (t.ProfitCurrency - t.Commission));
        Expect(sub.Count == 1, "no second trade after the win, got " + sub.Count + " orders");
        IctOpeningRangeStrategy one = NewStrategy("MNQ");
        one.TargetMode = IctOrTarget.FixedRR;
        one.FixedRR = 1.0;
        one.Run(d.T, d.O, d.H, d.L, d.C);
        Expect(Near(one.Events.First(e => e.Kind == "submit").Target, 20988)
               && Near(one.SystemPerformance.AllTrades[0].ProfitCurrency - one.SystemPerformance.AllTrades[0].Commission, 185),
               "Target = Fixed RR 1:1: TP 20988 (19 points), +185 $");
        IctOpeningRangeStrategy two = NewStrategy("MNQ");
        two.RangeTargetMultiple = 2.0;
        two.Run(d.T, d.O, d.H, d.L, d.C);
        Expect(Near(two.Events.First(e => e.Kind == "submit").Target, 20947), "Range-size target x2: TP 20947 (60 points)");
        IctOpeningRangeStrategy minrr = NewStrategy("MNQ");
        minrr.MinRrRangeTarget = 2.0;
        minrr.Run(d.T, d.O, d.H, d.L, d.C);
        Expect(!minrr.Events.Any(e => e.Kind == "submit"), "Range-size target with min 2R: 30 points < 2 x 19, no trade");
        IctOpeningRangeStrategy sd = NewStrategy("MNQ");
        sd.TargetMode = IctOrTarget.StandardDeviation;
        sd.MinRR = 2.0;
        sd.Run(d.T, d.O, d.H, d.L, d.C);
        EngineEvent osd = sd.Events.First(e => e.Kind == "submit");
        Expect(Near(osd.Target, 20965) && Near(sd.SystemPerformance.AllTrades[0].ProfitCurrency - sd.SystemPerformance.AllTrades[0].Commission, 415),
               "Target = Standard deviation, min 2R: -1 SD 20965, +415 $");
        Expect(!s.Drawings.Keys.Any(tg => tg.Contains("_n_")) && !s.Drawings.Values.Any(c => c.Text != null && (c.Text.Contains("\U0001F53B") || c.Text.Contains("\u2705"))),
               "no notes on the chart (no emoji, no note boxes, no note lines)");
                Expect(s.Drawings.ContainsKey("ictOR_20260302_AM_S0_fvg") && s.Drawings.ContainsKey("ictOR_20260302_AM_S0_mss")
               && s.Drawings.ContainsKey("ictOR_20260302_AM_S0_en"), "trade drawings kept (FVG, MSS, entry)");
    }

    /// <summary>The chart settings: each one changes only its own drawing, and drawings never change the trading.</summary>
    static void RunDrawingSettings()
    {
        Console.WriteLine();
        Console.WriteLine("Chart settings on the scripted day");
        Data d = Scripted();
        Func<Action<IctOpeningRangeStrategy>, IctOpeningRangeStrategy> run = cfg =>
        {
            IctOpeningRangeStrategy x = NewStrategy("MNQ");
            if (cfg != null) cfg(x);
            x.Run(d.T, d.O, d.H, d.L, d.C);
            return x;
        };
        Func<IctOpeningRangeStrategy, string, bool> has = (x, tagEnd) => x.Drawings.Keys.Any(t => t.EndsWith(tagEnd));
        Func<IctOpeningRangeStrategy, string, bool> text = (x, txt) => x.Drawings.Values.Any(c => c.Text != null && c.Text.Contains(txt));
        Func<IctOpeningRangeStrategy, double> pnl = x => x.SystemPerformance.AllTrades.List.Sum(t => t.ProfitCurrency - t.Commission);

        IctOpeningRangeStrategy dflt = run(null);
        Expect(has(dflt, "AM_box") && has(dflt, "AM_vS") && has(dflt, "AM_vE") && has(dflt, "AM_hT"), "defaults: range box, start / end lines, high / low prices");
        Expect(!has(dflt, "AM_ce") && !has(dflt, "AM_d1.0"), "defaults: CE / quadrants and SD projections off");
        Expect(text(dflt, "SL 21026.00   -19.00 pts   -$190.00") && text(dflt, "TP 20977.00   +30.00 pts   +$300.00   1:1.6  (range size 30.00)"),
               "SL / TP labels: price, points, $, risk : reward and the range size");
        Expect(has(dflt, "AM_S0_rz") && has(dflt, "AM_S0_tz"), "risk zone (entry to SL) and reward zone (entry to TP) drawn");
        IctOpeningRangeStrategy nz = run(x => x.ShowRiskZones = false);
        Expect(!has(nz, "AM_S0_rz") && !has(nz, "AM_S0_tz") && has(nz, "AM_S0_sl"), "zones off: SL / TP lines kept");

        IctOpeningRangeStrategy none = run(x => x.ShowDrawings = false);
        Expect(none.Drawings.Count == 0, "Show drawings off: nothing drawn (" + none.Drawings.Count + ")");
        Expect(Near(pnl(none), pnl(dflt)) && none.Events.Count == dflt.Events.Count, "drawings off: same orders and P&L");

        IctOpeningRangeStrategy cs = run(x =>
        {
            x.RangeBoxColor = System.Windows.Media.Brushes.Violet; x.RangeBoxOpacity = 55; x.LineWidth = 3;
            x.RangeVerticalColor = System.Windows.Media.Brushes.Silver; x.RangeVerticalStyle = NinjaTrader.NinjaScript.DrawingTools.DashStyleHelper.Dot;
            x.EntryColor = System.Windows.Media.Brushes.Aqua;
            x.ShowRangeLevels = true; x.CeColor = System.Windows.Media.Brushes.Silver;
        });
        NinjaTrader.NinjaScript.DrawingTools.DrawCall box = cs.Drawings.First(kv => kv.Key.EndsWith("AM_box")).Value;
        Expect(box.Brush.ToString() == "Violet" && box.Opacity == 55, "range box colour / opacity");
        NinjaTrader.NinjaScript.DrawingTools.DrawCall vs = cs.Drawings.First(kv => kv.Key.EndsWith("AM_vS")).Value;
        Expect(vs.Brush.ToString() == "Silver" && vs.Width == 3, "range start line colour / width");
        Expect(cs.Drawings.First(kv => kv.Key.EndsWith("AM_S0_en")).Value.Brush.ToString() == "Aqua", "entry line colour");
        Expect(cs.Drawings.First(kv => kv.Key.EndsWith("AM_ce")).Value.Brush.ToString() == "Silver", "CE colour (CE turned on)");
        Expect(cs.Drawings.Values.Where(v => v.Kind.StartsWith("Line") || v.Kind == "VLine").All(v => v.Width == 3), "line width on every line");

        IctOpeningRangeStrategy off = run(x =>
        {
            x.ShowRangeBox = false; x.ShowRangeVerticals = false; x.ShowLiquidity = false; x.ShowMidnightOpen = false;
            x.ShowFirstPfvg = false; x.ShowRaid = false; x.ShowMss = false; x.ShowFvg = false; x.ShowOrderPrices = false; x.ShowWindowLines = false;
            x.ShowStatus = false;
        });
        Expect(!has(off, "AM_box") && !has(off, "AM_vS") && !has(off, "AM_pH") && !has(off, "_mo") && !has(off, "AM_pf"), "range elements off");
        Expect(!has(off, "S0_mss") && !has(off, "S0_fvg") && !has(off, "S0_enT") && has(off, "S0_en") && !has(off, "AM_w0"), "setup elements off, order lines kept");
        Expect(!off.Drawings.ContainsKey("ictOR_status"), "status note off");

        IctOpeningRangeStrategy ser = NewStrategy("MNQ");
        ser.RangeBoxColorSerializable = "Violet";
        Expect(ser.RangeBoxColor.ToString() == "Violet" && ser.StopColorSerializable == "Red", "colours save and load as text");
    }

    static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-6; }

    static void Expect(bool ok, string what)
    {
        if (ok) Console.WriteLine("  ok: " + what);
        else Fail(what);
    }

    // ------------------------------------------------------------------ rule checks on random data
    class Times { public string Code; public bool On; public IctOrDirection Dir; public int OrS, OrE, EnS, EnE, Flat; }

    static int Min(int hhmm) { return (hhmm / 100) * 60 + hhmm % 100; }

    /// <summary>Each range as the strategy should see it, from its settings (minutes after midnight).</summary>
    static Dictionary<string, Times> RangesOf(IctOpeningRangeStrategy s, string sym)
    {
        bool gold = sym == "MGC";
        Dictionary<string, Times> m = new Dictionary<string, Times>();
        Action<string, IctOrSwitch, bool, IctOrDirection, int, int, int, int, int> add = (code, sw, auto, dir, a, b, c, d, e) =>
        {
            Times t = new Times();
            t.Code = code; t.On = sw == IctOrSwitch.On || (sw == IctOrSwitch.Auto && auto); t.Dir = dir;
            t.OrS = Min(a); t.OrE = Min(b); t.EnS = Min(c); t.EnE = Min(d); t.Flat = Min(e);
            m[code] = t;
        };
        add("ASIA", s.AsiaRange, false, s.AsiaDirection, s.AsiaRangeStart, s.AsiaRangeEnd, s.AsiaOrdersFrom, s.AsiaOrdersUntil, s.AsiaFlatten);
        add("MOR", s.MidnightRange, false, s.MidnightDirection, s.MidnightRangeStart, s.MidnightRangeEnd, s.MidnightOrdersFrom, s.MidnightOrdersUntil, s.MidnightFlatten);
        add("LOR", s.LondonRange, false, s.LondonDirection, s.LondonRangeStart, s.LondonRangeEnd, s.LondonOrdersFrom, s.LondonOrdersUntil, s.LondonFlatten);
        add("NYKZ", s.KillZoneRange, gold, s.KillZoneDirection, s.KillZoneRangeStart, s.KillZoneRangeEnd, s.KillZoneOrdersFrom, s.KillZoneOrdersUntil, s.KillZoneFlatten);
        add("AM", s.AmRange, !gold, s.AmDirection, s.AmRangeStart, s.AmRangeEnd, s.AmOrdersFrom, s.AmOrdersUntil, s.AmFlatten);
        add("PM", s.PmRange, false, s.PmDirection, s.PmRangeStart, s.PmRangeEnd, s.PmOrdersFrom, s.PmOrdersUntil, s.PmFlatten);
        return m;
    }

    static int Tod(DateTime t) { return t.Hour * 60 + t.Minute; }

    /// <summary>Trading day of a bar close time: the day starts at 18:00 New York.</summary>
    static DateTime TradingDay(DateTime close) { return close.AddMinutes(-1).AddHours(6).Date; }

    class Totals { public int Trades, Wins; public double Pnl; public Dictionary<string, int> ByRange = new Dictionary<string, int>(); }

    static void RunRandom(string label, string sym, int seed, int weeks, Action<IctOpeningRangeStrategy> cfg, Totals tot)
    {
        IctOpeningRangeStrategy s = NewStrategy(sym);
        if (cfg != null) cfg(s);
        Data d = Random(sym, weeks, seed);
        try { s.Run(d.T, d.O, d.H, d.L, d.C); }
        catch (Exception ex) { Fail(label + " seed " + seed + ": exception " + ex); return; }

        Dictionary<string, Times> rg = RangesOf(s, sym);
        double tick = sym == "MGC" ? 0.1 : 0.25, pv = sym == "MGC" ? 10 : 2;
        int[] news = { 510, 600 };
        int bad0 = failures;

        // fills: a range that is on, the allowed direction, inside its window, after its range, not in a news blackout
        foreach (EngineEvent f in s.Events.Where(e => e.Kind == "fill" || e.Kind == "submit"))
        {
            string[] parts = f.Name.Split(' ');
            Times t;
            if (parts.Length != 3 || !rg.TryGetValue(parts[1], out t)) { Fail(label + ": unknown signal " + f.Name); continue; }
            if (!t.On) Fail(label + ": " + f.Kind + " from a range that is off: " + f.Name + " at " + f.Time);
            if (t.Dir == IctOrDirection.BuyOnly && !f.IsLong) Fail(label + ": sell from a buy-only range at " + f.Time);
            if (t.Dir == IctOrDirection.SellOnly && f.IsLong) Fail(label + ": buy from a sell-only range at " + f.Time);
            if (f.IsLong != (parts[2] == "Long")) Fail(label + ": direction does not match the signal " + f.Name);
            // a fill happens inside the bar that starts at (close - 1); an order is sent at a close and works from that minute
            int st = f.Kind == "fill" ? Tod(f.Time) - 1 : Tod(f.Time);
            if (st < 0) st += 1440;
            if (st < t.EnS || st >= t.EnE) Fail(label + ": " + f.Kind + " outside the " + t.Code + " window at " + f.Time);
            if (st < t.OrE) Fail(label + ": " + f.Kind + " before the " + t.Code + " range ended at " + f.Time);
            foreach (int n in news)
                if (st >= n - s.NewsBlackoutMinutes && st < n + s.NewsBlackoutMinutes) Fail(label + ": " + f.Kind + " in the news blackout at " + f.Time);
        }

        // orders: geometry, reward : risk, $ risk, daily limits, stop after a win
        Dictionary<DateTime, double> dayPnl = new Dictionary<DateTime, double>();
        Dictionary<DateTime, int> dayTrades = new Dictionary<DateTime, int>();
        List<Trade> trades = s.SystemPerformance.AllTrades.List;
        foreach (EngineEvent o in s.Events.Where(e => e.Kind == "submit"))
        {
            DateTime day = TradingDay(o.Time);
            double risk = (o.Stop - o.Price) * (o.IsLong ? -1 : 1);
            double reward = (o.Target - o.Price) * (o.IsLong ? 1 : -1);
            if (risk <= 0 || reward <= 0) Fail(label + ": stop / target on the wrong side at " + o.Time);
            if (s.TargetMode == IctOrTarget.StandardDeviation && reward < s.MinRR * risk - 1e-6)
                Fail(label + ": reward " + reward + " < " + s.MinRR + " x risk " + risk + " at " + o.Time);
            if (s.TargetMode == IctOrTarget.RangeSize)
            {
                Times rt = rg[o.Name.Split(' ')[1]];
                double rhi = double.MinValue, rlo = double.MaxValue;
                for (int i = 0; i < d.T.Count; i++)
                {
                    int st0 = (Tod(d.T[i]) - 1 + 1440) % 1440;
                    if (TradingDay(d.T[i]) == day && st0 >= rt.OrS && st0 < rt.OrE) { rhi = Math.Max(rhi, d.H[i]); rlo = Math.Min(rlo, d.L[i]); }
                }
                double dist = Math.Round(s.RangeTargetMultiple * (rhi - rlo) / tick) * tick;
                if (!o.Market && Math.Abs(reward - dist) > tick + 1e-6)
                    Fail(label + ": TP " + reward + " pts is not " + s.RangeTargetMultiple + " x the range size " + (rhi - rlo) + " at " + o.Time);
                if (s.MinRrRangeTarget > 0 && !o.Market && reward < s.MinRrRangeTarget * risk - 1e-6)
                    Fail(label + ": range-size TP below the min reward : risk at " + o.Time);
            }
            if (s.TargetMode == IctOrTarget.FixedRR)
            {
                // the planned entry sits between SL and TP so that TP is FixedRR x the risk away
                double planned = (o.Target + s.FixedRR * o.Stop) / (1 + s.FixedRR);
                if (!o.Market && Math.Abs(planned - o.Price) > tick + 1e-6)
                    Fail(label + ": fixed target not " + s.FixedRR + "R at " + o.Time);
                if (o.Market && (o.IsLong ? o.Price > planned + tick : o.Price < planned - tick))
                    Fail(label + ": market order worse than the planned entry at " + o.Time);
            }
            double closed = trades.Where(t => TradingDay(t.ExitTime) == day && t.ExitTime <= o.Time).Sum(t => t.ProfitCurrency - t.Commission);
            double perC = (risk + s.SlippageTicks * tick) * pv + s.CommissionPerContract;
            double allowed = Math.Min(s.RiskPerTrade > 0 ? s.RiskPerTrade : double.MaxValue, s.DailyLossLimit > 0 ? s.DailyLossLimit + closed : double.MaxValue);
            if (o.Qty * perC > allowed + 1e-6) Fail(label + ": risk " + (o.Qty * perC) + " $ > allowed " + allowed + " $ at " + o.Time);
            if (o.Qty > s.MaxContracts || o.Qty < 1) Fail(label + ": contracts " + o.Qty);
            if (s.DailyLossLimit > 0 && closed <= -s.DailyLossLimit) Fail(label + ": order after the daily loss limit at " + o.Time);
            bool wonBefore = trades.Any(t => TradingDay(t.ExitTime) == day && t.ExitTime <= o.Time && t.ProfitCurrency - t.Commission > 0);
            if (s.StopAfterWin && wonBefore) Fail(label + ": order after a winning trade at " + o.Time);
        }
        // exits: flat by the flatten time of the range that traded
        List<EngineEvent> fills = s.Events.Where(e => e.Kind == "fill").ToList();
        List<EngineEvent> exits = s.Events.Where(e => e.Kind == "exit").ToList();
        if (fills.Count != exits.Count) Fail(label + ": " + fills.Count + " fills but " + exits.Count + " exits");
        for (int i = 0; i < Math.Min(fills.Count, exits.Count); i++)
        {
            Times t = rg[fills[i].Name.Split(' ')[1]];
            if (exits[i].Bar < fills[i].Bar) Fail(label + ": exit before fill");
            int exitStart = Tod(exits[i].Time) - 1;
            if (TradingDay(exits[i].Time) == TradingDay(fills[i].Time) && exitStart > t.Flat)
                Fail(label + ": " + t.Code + " trade still open after its flatten time, exit " + exits[i].Time);
            if (i + 1 < fills.Count && fills[i + 1].Bar < exits[i].Bar) Fail(label + ": two positions at once at " + fills[i + 1].Time);
            string code = t.Code;
            tot.ByRange[code] = (tot.ByRange.ContainsKey(code) ? tot.ByRange[code] : 0) + 1;
        }
        foreach (Trade t in trades)
        {
            DateTime day = TradingDay(t.EntryTime);
            dayTrades[day] = (dayTrades.ContainsKey(day) ? dayTrades[day] : 0) + 1;
            dayPnl[day] = (dayPnl.ContainsKey(day) ? dayPnl[day] : 0) + t.ProfitCurrency - t.Commission;
        }
        foreach (KeyValuePair<DateTime, int> kv in dayTrades)
            if (kv.Value > s.MaxTradesPerDay) Fail(label + ": " + kv.Value + " trades on " + kv.Key.ToString("yyyy-MM-dd"));
        // a stop can slip on a gap; allow a little beyond the daily limit
        foreach (KeyValuePair<DateTime, double> kv in dayPnl)
            if (s.DailyLossLimit > 0 && kv.Value < -s.DailyLossLimit * 1.15) Fail(label + ": day loss " + kv.Value + " on " + kv.Key.ToString("yyyy-MM-dd"));
        if (s.Position.MarketPosition != MarketPosition.Flat) Fail(label + ": not flat at the end");

        int wins = trades.Count(t => t.ProfitCurrency - t.Commission > 0);
        double pnl = trades.Sum(t => t.ProfitCurrency - t.Commission);
        tot.Trades += trades.Count; tot.Wins += wins; tot.Pnl += pnl;
        Console.WriteLine(string.Format("  {0,-36} seed {1,5}: {2,3} trades, {3,3} wins, {4,9:0.00} $ {5}", label, seed, trades.Count, wins, pnl,
                                        failures == bad0 ? "rules ok" : "RULE BREAKS"));
    }

    static void AllOn(IctOpeningRangeStrategy x)
    {
        x.AsiaRange = x.MidnightRange = x.LondonRange = x.KillZoneRange = x.AmRange = x.PmRange = IctOrSwitch.On;
    }

    static void AllOff(IctOpeningRangeStrategy x)
    {
        x.AsiaRange = x.MidnightRange = x.LondonRange = x.KillZoneRange = x.AmRange = x.PmRange = IctOrSwitch.Off;
    }

    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--dump") dumpPath = args[1];
        RunScripted();
        RunDrawingSettings();

        Console.WriteLine();
        Console.WriteLine("Made-up data, 8 weeks per run (P&L on random data means nothing; this checks the rules)");
        var variants = new List<KeyValuePair<string, KeyValuePair<string, Action<IctOpeningRangeStrategy>>>>();
        Action<string, string, Action<IctOpeningRangeStrategy>> add = (l, sym, a) =>
            variants.Add(new KeyValuePair<string, KeyValuePair<string, Action<IctOpeningRangeStrategy>>>(l, new KeyValuePair<string, Action<IctOpeningRangeStrategy>>(sym, a)));
        add("MNQ auto (AM)", "MNQ", null);
        add("MGC auto (NY kill zone)", "MGC", null);
        add("MNQ all 6 ranges", "MNQ", x => { AllOn(x); x.StopAfterWin = false; x.MaxTradesPerDay = 5; });
        add("MGC all 6 ranges", "MGC", x => { AllOn(x); x.StopAfterWin = false; x.MaxTradesPerDay = 5; });
        add("MNQ all 6, defaults (2 a day, stop win)", "MNQ", AllOn);
        add("MNQ Asia only", "MNQ", x => { AllOff(x); x.AsiaRange = IctOrSwitch.On; });
        add("MGC Asia only", "MGC", x => { AllOff(x); x.AsiaRange = IctOrSwitch.On; });
        add("MGC Asia sell only, changed: 19:00-19:30", "MGC", x => { AllOff(x); x.AsiaRange = IctOrSwitch.On; x.AsiaDirection = IctOrDirection.SellOnly;
            x.AsiaRangeStart = 1900; x.AsiaRangeEnd = 1930; x.AsiaOrdersFrom = 1930; x.AsiaOrdersUntil = 2130; x.AsiaFlatten = 2230; });
        add("MNQ midnight only", "MNQ", x => { AllOff(x); x.MidnightRange = IctOrSwitch.On; });
        add("MNQ London only", "MNQ", x => { AllOff(x); x.LondonRange = IctOrSwitch.On; });
        add("MNQ NY kill zone only", "MNQ", x => { AllOff(x); x.KillZoneRange = IctOrSwitch.On; });
        add("MNQ PM only", "MNQ", x => { AllOff(x); x.PmRange = IctOrSwitch.On; });
        add("MGC AM + PM", "MGC", x => { x.KillZoneRange = IctOrSwitch.Off; x.AmRange = IctOrSwitch.On; x.PmRange = IctOrSwitch.On; });
        add("MNQ all off", "MNQ", AllOff);
        add("MNQ AM on, others chart only", "MNQ", x => { x.AsiaRange = x.MidnightRange = x.LondonRange = x.KillZoneRange = x.PmRange = IctOrSwitch.ChartOnly; });
        add("MNQ AM buy only", "MNQ", x => x.AmDirection = IctOrDirection.BuyOnly);
        add("MNQ AM sell only", "MNQ", x => x.AmDirection = IctOrDirection.SellOnly);
        add("MNQ all 6, mixed directions", "MNQ", x => { AllOn(x); x.StopAfterWin = false; x.MaxTradesPerDay = 4;
            x.AsiaDirection = IctOrDirection.BuyOnly; x.MidnightDirection = IctOrDirection.SellOnly; x.LondonDirection = IctOrDirection.BuyOnly; x.PmDirection = IctOrDirection.SellOnly; });
        add("MNQ AM changed: 9:30-9:45, 9:45-10:30", "MNQ", x => { x.AmRangeEnd = 945; x.AmOrdersFrom = 945; x.AmOrdersUntil = 1030; x.AmFlatten = 1100; });
        add("MGC kill zone changed: 8:00-8:30", "MGC", x => { x.KillZoneRangeStart = 800; x.KillZoneRangeEnd = 830; x.KillZoneOrdersFrom = 830;
            x.KillZoneOrdersUntil = 1000; x.KillZoneFlatten = 1100; });
        add("MNQ London changed: orders 3:00-4:30", "MNQ", x => { AllOff(x); x.LondonRange = IctOrSwitch.On; x.LondonOrdersFrom = 300;
            x.LondonOrdersUntil = 430; x.LondonFlatten = 530; });
        add("MNQ FVG midpoint entry", "MNQ", x => x.EntryAt = IctOrEntry.FvgMidpoint);
        add("MNQ SD target (min 2R)", "MNQ", x => { x.TargetMode = IctOrTarget.StandardDeviation; x.MinRR = 2.0; });
        add("MNQ 1:1 target", "MNQ", x => { x.TargetMode = IctOrTarget.FixedRR; x.FixedRR = 1.0; });
        add("MNQ fixed 2R target", "MNQ", x => { x.TargetMode = IctOrTarget.FixedRR; x.FixedRR = 2.0; });
        add("MNQ 2 x range-size target", "MNQ", x => x.RangeTargetMultiple = 2.0);
        add("MGC range target, min 1R", "MGC", x => x.MinRrRangeTarget = 1.0);
        add("MNQ midnight-open bias", "MNQ", x => x.Bias = IctOrBias.MidnightOpen);
        add("MNQ breakeven at 1R", "MNQ", x => x.BreakevenAtR = 1);
        add("MNQ 1 fixed contract", "MNQ", x => x.RiskPerTrade = 0);
        add("MNQ keep trading after a win", "MNQ", x => x.StopAfterWin = false);
        add("MNQ SD target, min RR 1.5", "MNQ", x => { x.TargetMode = IctOrTarget.StandardDeviation; x.MinRR = 1.5; });

        foreach (var v in variants)
        {
            Totals tot = new Totals();
            for (int seed = 1; seed <= 3; seed++)
                RunRandom(v.Key, v.Value.Key, seed * 7919 + v.Key.Length, 8, v.Value.Value, tot);
            if (v.Key == "MNQ all off" && tot.Trades != 0) Fail("all ranges off but " + tot.Trades + " trades");
            if (v.Key == "MNQ AM on, others chart only")
            {
                // chart-only ranges must not change the trading: same data, AM alone
                Totals plain = new Totals();
                for (int seed = 1; seed <= 3; seed++)
                    RunRandom("  same data, AM alone", "MNQ", seed * 7919 + v.Key.Length, 8, null, plain);
                if (plain.Trades != tot.Trades || Math.Abs(plain.Pnl - tot.Pnl) > 1e-6)
                    Fail("chart-only ranges changed the trading: " + tot.Trades + " trades / " + tot.Pnl + " $ vs " + plain.Trades + " / " + plain.Pnl);
                else
                    Console.WriteLine("    ok: chart-only ranges do not change the trading (" + tot.Trades + " trades, " + tot.Pnl.ToString("0.00") + " $ both ways)");
            }
            if (tot.ByRange.Count > 1 || v.Key.Contains("all 6"))
                Console.WriteLine("    trades by range: " + string.Join(", ", tot.ByRange.Select(kv => kv.Key + " " + kv.Value).ToArray()));
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : failures + " CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }
}
