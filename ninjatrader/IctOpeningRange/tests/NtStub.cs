// Stand-in for the parts of the NinjaTrader 8 API the strategy uses, with a small bar-by-bar
// order engine. Only for compiling and testing the strategy outside NinjaTrader (Mono / .NET).
// Fills follow NinjaTrader's historical rules closely enough for rule checks:
//   - orders sent at a bar's close work from the next bar
//   - market orders fill at the next bar's open
//   - limit orders fill only when price trades through the limit by a tick (IsFillLimitOnTouch = false),
//     at the limit or at a better open
//   - stop and target are placed when the entry fills; when both are hit in the same bar, the stop wins
using System;
using System.Collections.Generic;

namespace System.ComponentModel.DataAnnotations
{
    // Mono's minimal install has no DataAnnotations: just the two attributes the strategy uses
    public class RangeAttribute : Attribute
    {
        public RangeAttribute(int a, int b) { }
        public RangeAttribute(double a, double b) { }
    }
    public class DisplayAttribute : Attribute
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public int Order { get; set; }
        public string GroupName { get; set; }
    }
}

namespace System.Windows
{
    public enum TextAlignment { Left, Center, Right }
}

namespace System.Windows.Media
{
    public struct Color
    {
        public byte A;
        public static Color FromArgb(byte a) { Color c = new Color(); c.A = a; return c; }
    }

    public class Brush
    {
        public string Name;
        public Brush(string n) { Name = n; }
        public override string ToString() { return Name; }
    }

    public class SolidColorBrush : Brush
    {
        public Color Color;
        public SolidColorBrush(string n, byte alpha) : base(n) { Color = Color.FromArgb(alpha); }
    }

    public static class Brushes
    {
        private static SolidColorBrush B(string n) { return new SolidColorBrush(n, 255); }
        public static readonly SolidColorBrush Transparent = new SolidColorBrush("Transparent", 0);
        public static readonly SolidColorBrush White = B("White"), Gray = B("Gray"),
            Orange = B("Orange"), DodgerBlue = B("DodgerBlue"), Aqua = B("Aqua"), Gold = B("Gold"),
            Red = B("Red"), LimeGreen = B("LimeGreen"), Crimson = B("Crimson"), HotPink = B("HotPink"),
            DimGray = B("DimGray"), Goldenrod = B("Goldenrod"), SlateGray = B("SlateGray"),
            CornflowerBlue = B("CornflowerBlue"), Black = B("Black"), Violet = B("Violet"), Silver = B("Silver");

        public static Brush ByName(string n)
        {
            foreach (System.Reflection.FieldInfo f in typeof(Brushes).GetFields())
                if (f.Name == n) return (Brush)f.GetValue(null);
            return null;
        }
    }
}

namespace NinjaTrader.Core
{
    public class GeneralOptionsClass { public TimeZoneInfo TimeZoneInfo; }
    public static class Globals
    {
        public static GeneralOptionsClass GeneralOptions = new GeneralOptionsClass();
    }
}

namespace NinjaTrader.Gui
{
    // NinjaTrader saves Brush settings as text through these two calls
    public static class Serialize
    {
        public static string BrushToString(System.Windows.Media.Brush b) { return b == null ? "" : b.ToString(); }
        public static System.Windows.Media.Brush StringToBrush(string s) { return System.Windows.Media.Brushes.ByName(s); }
    }
}

namespace NinjaTrader.Gui.Tools
{
    public class SimpleFont
    {
        public string Family; public double Size;
        public SimpleFont(string f, double s) { Family = f; Size = s; }
    }
}

namespace NinjaTrader.NinjaScript.Indicators { public class Placeholder { } }

namespace NinjaTrader.Data
{
    public enum BarsPeriodType { Tick, Second, Minute, Day }
    public class BarsPeriod { public BarsPeriodType BarsPeriodType = BarsPeriodType.Minute; public int Value = 1; }

    public class Bars
    {
        public List<double> O = new List<double>(), H = new List<double>(), L = new List<double>(), C = new List<double>();
        public List<DateTime> T = new List<DateTime>();
        public int Count { get { return C.Count; } }
        public double GetOpen(int i) { return O[i]; }
        public double GetHigh(int i) { return H[i]; }
        public double GetLow(int i) { return L[i]; }
        public double GetClose(int i) { return C[i]; }
    }
}

namespace NinjaTrader.Cbi
{
    public enum OrderState { Submitted, Accepted, Working, Filled, PartFilled, Cancelled, Rejected }
    public enum ErrorCode { NoError }
    public enum MarketPosition { Flat, Long, Short }

    public class Order
    {
        public string Name; public OrderState OrderState; public bool IsLong; public bool IsMarket; public double LimitPrice; public int Quantity;
        public string FromEntry;
        public static bool IsTerminalState(OrderState s) { return s == OrderState.Filled || s == OrderState.Cancelled || s == OrderState.Rejected; }
    }

    public class Position
    {
        public MarketPosition MarketPosition = MarketPosition.Flat;
        public int Quantity; public double AveragePrice;
    }

    public class Trade
    {
        public double ProfitCurrency, Commission, EntryPrice, ExitPrice; public int Quantity; public bool IsLong;
        public DateTime EntryTime, ExitTime; public string ExitName;
    }

    public class MasterInstrument
    {
        public string Name; public double TickSize, PointValue;
        public double RoundToTickSize(double p) { return Math.Round(p / TickSize) * TickSize; }
    }

    public class Instrument { public MasterInstrument MasterInstrument; }
}

namespace NinjaTrader.NinjaScript
{
    public class NinjaScriptPropertyAttribute : Attribute { }
    public enum State { SetDefaults, Configure, DataLoaded, Historical, Transition, Realtime, Terminated }
    public enum Calculate { OnBarClose, OnEachTick, OnPriceChange }
    public enum EntryHandling { AllEntries, UniqueEntries }
    public enum MaximumBarsLookBack { TwoHundredFiftySix, Infinite }
    public enum OrderFillResolution { Standard, High }
    public enum StartBehavior { WaitUntilFlat, ImmediatelySubmit }
    public enum TimeInForce { Day, Gtc }
    public enum RealtimeErrorHandling { StopCancelClose, IgnoreAllErrors }
    public enum StopTargetHandling { PerEntryExecution, ByStrategyPosition }
    public enum CalculationMode { Ticks, Price, Currency, Percent }

    public class Series<T>
    {
        private readonly List<T> data; private readonly Func<int> cur;
        public Series(List<T> d, Func<int> c) { data = d; cur = c; }
        public T this[int barsAgo] { get { return data[cur() - barsAgo]; } }
    }

    public class TradeCollection
    {
        public List<NinjaTrader.Cbi.Trade> List = new List<NinjaTrader.Cbi.Trade>();
        public int Count { get { return List.Count; } }
        public NinjaTrader.Cbi.Trade this[int i] { get { return List[i]; } }
    }

    public class SystemPerformanceClass { public TradeCollection AllTrades = new TradeCollection(); }

    public class ChartControlClass { public ChartProps Properties = new ChartProps(); }
    public class ChartProps { public System.Windows.Media.Brush ChartText = System.Windows.Media.Brushes.White; }
}

namespace NinjaTrader.NinjaScript.DrawingTools
{
    using System.Windows.Media;
    public enum DashStyleHelper { Solid, Dash, Dot, DashDot }
    public enum TextPosition { TopLeft, TopRight, BottomLeft, BottomRight, Center }

    public class DrawCall
    {
        public string Kind, Tag, Text; public int Bar1, Bar2; public double Y1, Y2; public Brush Brush; public int Opacity, Width;
    }

    public static class Draw
    {
        private static void Put(NinjaTrader.NinjaScript.Strategies.Strategy o, DrawCall c) { o.Drawings[c.Tag] = c; }
        public static void Rectangle(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, int a1, double y1, int a2, double y2, Brush outline, Brush area, int opacity)
        { DrawCall c = new DrawCall(); c.Kind = "Rectangle"; c.Tag = tag; c.Bar1 = o.CurrentBar - a1; c.Bar2 = o.CurrentBar - a2; c.Y1 = y1; c.Y2 = y2; c.Brush = area; c.Opacity = opacity; Put(o, c); }
        public static void Line(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, int a1, double y1, int a2, double y2, Brush b, DashStyleHelper ds, int w)
        { DrawCall c = new DrawCall(); c.Kind = "Line" + (ds == DashStyleHelper.Solid ? "" : ":" + ds); c.Tag = tag; c.Bar1 = o.CurrentBar - a1; c.Bar2 = o.CurrentBar - a2; c.Y1 = y1; c.Y2 = y2; c.Brush = b; c.Width = w; Put(o, c); }
        public static void Text(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, string text, int a, double y, int yOff, Brush tb, NinjaTrader.Gui.Tools.SimpleFont f, System.Windows.TextAlignment al, Brush outline, Brush area, int opacity)
        { DrawCall c = new DrawCall(); c.Kind = "Text"; c.Tag = tag; c.Text = text; c.Bar1 = o.CurrentBar - a; c.Y1 = y; c.Y2 = yOff; c.Brush = area == Brushes.Transparent ? tb : area; c.Opacity = opacity; Put(o, c); }
        public static void TextFixed(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, string text, TextPosition p, Brush tb, NinjaTrader.Gui.Tools.SimpleFont f, Brush outline, Brush area, int opacity)
        { DrawCall c = new DrawCall(); c.Kind = "TextFixed"; c.Tag = tag; c.Text = text; c.Brush = tb; Put(o, c); }
        public static void VerticalLine(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, int a, Brush b, DashStyleHelper ds, int w)
        { DrawCall c = new DrawCall(); c.Kind = "VLine"; c.Tag = tag; c.Bar1 = o.CurrentBar - a; c.Brush = b; c.Width = w; Put(o, c); }
        public static void TriangleUp(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, int a, double y, Brush b)
        { DrawCall c = new DrawCall(); c.Kind = "TriUp"; c.Tag = tag; c.Bar1 = o.CurrentBar - a; c.Y1 = y; c.Brush = b; Put(o, c); }
        public static void TriangleDown(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, int a, double y, Brush b)
        { DrawCall c = new DrawCall(); c.Kind = "TriDown"; c.Tag = tag; c.Bar1 = o.CurrentBar - a; c.Y1 = y; c.Brush = b; Put(o, c); }
        public static void ArrowUp(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, int a, double y, Brush b)
        { DrawCall c = new DrawCall(); c.Kind = "ArrowUp"; c.Tag = tag; c.Bar1 = o.CurrentBar - a; c.Y1 = y; c.Brush = b; Put(o, c); }
        public static void ArrowDown(NinjaTrader.NinjaScript.Strategies.Strategy o, string tag, bool auto, int a, double y, Brush b)
        { DrawCall c = new DrawCall(); c.Kind = "ArrowDown"; c.Tag = tag; c.Bar1 = o.CurrentBar - a; c.Y1 = y; c.Brush = b; Put(o, c); }
    }
}

namespace NinjaTrader.NinjaScript.Strategies
{
    using NinjaTrader.Cbi;
    using NinjaTrader.Data;
    using NinjaTrader.NinjaScript.DrawingTools;

    /// <summary>One event the engine saw, for the rule checks.</summary>
    public class EngineEvent
    {
        public string Kind;          // submit, cancel, fill, exit, modify
        public int Bar; public DateTime Time; public bool IsLong; public double Price; public int Qty;
        public double Stop, Target; public string Name; public bool Market;
    }

    public abstract class Strategy
    {
        // ---- settings the strategy sets in SetDefaults ----
        public string Description, Name;
        public Calculate Calculate; public int EntriesPerDirection; public EntryHandling EntryHandling;
        public bool IsExitOnSessionCloseStrategy; public int ExitOnSessionCloseSeconds; public bool IsFillLimitOnTouch;
        public MaximumBarsLookBack MaximumBarsLookBack; public OrderFillResolution OrderFillResolution; public int Slippage;
        public StartBehavior StartBehavior; public TimeInForce TimeInForce; public bool TraceOrders;
        public RealtimeErrorHandling RealtimeErrorHandling; public StopTargetHandling StopTargetHandling;
        public int BarsRequiredToTrade; public bool IsInstantiatedOnEachOptimizationIteration;

        // ---- runtime ----
        public State State;
        public int CurrentBar = -1;
        public int BarsInProgress = 0;
        public Bars Bars = new Bars();
        public BarsPeriod BarsPeriod = new BarsPeriod();
        public Instrument Instrument;
        public double TickSize { get { return Instrument.MasterInstrument.TickSize; } }
        public Position Position = new Position();
        public SystemPerformanceClass SystemPerformance = new SystemPerformanceClass();
        public ChartControlClass ChartControl = null;
        public Series<double> Open, High, Low, Close;
        public Series<DateTime> Time;
        public Dictionary<string, DrawCall> Drawings = new Dictionary<string, DrawCall>();
        public List<string> Log = new List<string>();
        public List<EngineEvent> Events = new List<EngineEvent>();
        public double CommissionPerSide = 0.5;
        public bool Quiet;

        protected Strategy()
        {
            Open = new Series<double>(Bars.O, () => CurrentBar);
            High = new Series<double>(Bars.H, () => CurrentBar);
            Low = new Series<double>(Bars.L, () => CurrentBar);
            Close = new Series<double>(Bars.C, () => CurrentBar);
            Time = new Series<DateTime>(Bars.T, () => CurrentBar);
        }

        protected virtual void OnStateChange() { }
        protected virtual void OnBarUpdate() { }
        protected virtual void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                             double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string nativeError) { }

        public void Print(object o) { Log.Add(o.ToString()); if (!Quiet) Console.WriteLine(o); }
        public void RemoveDrawObject(string tag) { Drawings.Remove(tag); }

        // ---- orders ----
        private Order entry;                 // working entry order
        private readonly Dictionary<string, double> stops = new Dictionary<string, double>();
        private readonly Dictionary<string, double> targets = new Dictionary<string, double>();
        private double activeStop = double.NaN, activeTarget = double.NaN;
        private string activeSignal;
        private Order pendingExit;           // market exit, fills next open
        private DateTime entryTime; private double entryPrice;

        public void SetStopLoss(string signal, CalculationMode mode, double price, bool simulated)
        {
            stops[signal] = price;
            if (Position.MarketPosition != MarketPosition.Flat && activeSignal == signal)
            {
                activeStop = price;
                Ev("modify", Position.MarketPosition == MarketPosition.Long, price, Position.Quantity, "stop");
            }
        }

        public void SetProfitTarget(string signal, CalculationMode mode, double price) { targets[signal] = price; }

        public void EnterLong(int bip, int qty, string signal) { Submit(true, true, qty, 0, signal); }
        public void EnterShort(int bip, int qty, string signal) { Submit(false, true, qty, 0, signal); }
        public void EnterLongLimit(int bip, bool live, int qty, double price, string signal) { Submit(true, false, qty, price, signal); }
        public void EnterShortLimit(int bip, bool live, int qty, double price, string signal) { Submit(false, false, qty, price, signal); }

        private void Submit(bool isLong, bool market, int qty, double price, string signal)
        {
            if (entry != null && !Order.IsTerminalState(entry.OrderState))
                throw new InvalidOperationException("second entry order while one is working");
            if (Position.MarketPosition != MarketPosition.Flat)
                throw new InvalidOperationException("entry order while in a position");
            Order o = new Order(); o.Name = signal; o.IsLong = isLong; o.IsMarket = market; o.LimitPrice = price; o.Quantity = qty;
            o.OrderState = OrderState.Working;
            entry = o;
            EngineEvent e = Ev("submit", isLong, market ? Close[0] : price, qty, signal);
            e.Market = market;
            e.Stop = stops.ContainsKey(signal) ? stops[signal] : double.NaN;
            e.Target = targets.ContainsKey(signal) ? targets[signal] : double.NaN;
            OnOrderUpdate(o, price, 0, qty, 0, 0, OrderState.Working, Time[0], ErrorCode.NoError, "");
        }

        public void CancelOrder(Order o)
        {
            if (o == null || Order.IsTerminalState(o.OrderState)) return;
            o.OrderState = OrderState.Cancelled;
            Ev("cancel", o.IsLong, o.LimitPrice, o.Quantity, o.Name);
            OnOrderUpdate(o, o.LimitPrice, 0, o.Quantity, 0, 0, OrderState.Cancelled, Time[0], ErrorCode.NoError, "");
        }

        public void ExitLong(string name, string fromEntry) { Exit(name, MarketPosition.Long); }
        public void ExitShort(string name, string fromEntry) { Exit(name, MarketPosition.Short); }

        private void Exit(string name, MarketPosition mp)
        {
            if (Position.MarketPosition != mp || pendingExit != null) return;
            Order o = new Order(); o.Name = name; o.IsMarket = true; o.OrderState = OrderState.Working; o.Quantity = Position.Quantity;
            pendingExit = o;
        }

        private EngineEvent Ev(string kind, bool isLong, double price, int qty, string name)
        {
            EngineEvent e = new EngineEvent(); e.Kind = kind; e.Bar = CurrentBar; e.Time = CurrentBar >= 0 ? Bars.T[CurrentBar] : DateTime.MinValue;
            e.IsLong = isLong; e.Price = price; e.Qty = qty; e.Name = name;
            Events.Add(e);
            return e;
        }

        /// <summary>Fills on bar i (orders placed at the close of bar i-1).</summary>
        private void ProcessFills(int i)
        {
            double o = Bars.O[i], h = Bars.H[i], l = Bars.L[i], tick = TickSize;
            CurrentBar = i;

            if (pendingExit != null && Position.MarketPosition != MarketPosition.Flat)
            {
                ClosePosition(o, pendingExit.Name, i);
                pendingExit = null;
            }
            pendingExit = null;

            if (entry != null && entry.OrderState == OrderState.Working)
            {
                double fill = double.NaN;
                if (entry.IsMarket) fill = o;
                else if (entry.IsLong && l <= entry.LimitPrice - tick + 1e-9) fill = Math.Min(entry.LimitPrice, o);
                else if (!entry.IsLong && h >= entry.LimitPrice + tick - 1e-9) fill = Math.Max(entry.LimitPrice, o);
                if (!double.IsNaN(fill))
                {
                    entry.OrderState = OrderState.Filled;
                    Position.MarketPosition = entry.IsLong ? MarketPosition.Long : MarketPosition.Short;
                    Position.Quantity = entry.Quantity;
                    Position.AveragePrice = fill;
                    activeSignal = entry.Name;
                    activeStop = stops[entry.Name];
                    activeTarget = targets[entry.Name];
                    entryTime = Bars.T[i]; entryPrice = fill;
                    EngineEvent e = Ev("fill", entry.IsLong, fill, entry.Quantity, entry.Name);
                    e.Stop = activeStop; e.Target = activeTarget;
                    OnOrderUpdate(entry, entry.LimitPrice, 0, entry.Quantity, entry.Quantity, fill, OrderState.Filled, Bars.T[i], ErrorCode.NoError, "");
                }
            }

            if (Position.MarketPosition != MarketPosition.Flat)
            {
                bool lng = Position.MarketPosition == MarketPosition.Long;
                // on the fill bar the stop is checked on the whole bar (the safe side)
                bool stopHit = lng ? l <= activeStop : h >= activeStop;
                bool tgtHit = lng ? h >= activeTarget + tick - 1e-9 : l <= activeTarget - tick + 1e-9;
                if (stopHit)
                    ClosePosition(lng ? Math.Min(activeStop, o) : Math.Max(activeStop, o), "Stop loss", i);
                else if (tgtHit)
                    ClosePosition(lng ? Math.Max(activeTarget, o) : Math.Min(activeTarget, o), "Profit target", i);
            }
        }

        private void ClosePosition(double price, string name, int i)
        {
            bool lng = Position.MarketPosition == MarketPosition.Long;
            int q = Position.Quantity;
            Trade t = new Trade();
            t.IsLong = lng; t.Quantity = q; t.EntryPrice = entryPrice; t.ExitPrice = price; t.EntryTime = entryTime; t.ExitTime = Bars.T[i];
            t.ProfitCurrency = (price - entryPrice) * (lng ? 1 : -1) * q * Instrument.MasterInstrument.PointValue;
            t.Commission = 2 * CommissionPerSide * q;
            t.ExitName = name;
            SystemPerformance.AllTrades.List.Add(t);
            Position.MarketPosition = MarketPosition.Flat;
            Position.Quantity = 0;
            Order ex = new Order(); ex.Name = name; ex.OrderState = OrderState.Filled; ex.IsLong = !lng; ex.Quantity = q;
            EngineEvent e = Ev("exit", lng, price, q, name);
            OnOrderUpdate(ex, 0, 0, q, q, price, OrderState.Filled, Bars.T[i], ErrorCode.NoError, "");
        }

        // ---- running ----
        public void Defaults() { State = State.SetDefaults; OnStateChange(); }

        public void Run(List<DateTime> t, List<double> o, List<double> h, List<double> l, List<double> c)
        {
            Bars.T.AddRange(t); Bars.O.AddRange(o); Bars.H.AddRange(h); Bars.L.AddRange(l); Bars.C.AddRange(c);
            State = State.Configure; OnStateChange();
            State = State.DataLoaded; OnStateChange();
            State = State.Historical; OnStateChange();
            for (int i = 0; i < Bars.Count; i++)
            {
                ProcessFills(i);
                CurrentBar = i;
                OnBarUpdate();
            }
        }
    }
}
