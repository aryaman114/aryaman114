// Minimal stand-ins for the NinjaTrader 8 API used by MNQICTLiquiditySweep.cs, so the
// strategy can be compiled and run outside NinjaTrader (mono, C# 5) and its trades
// compared with the Python backtester. The fill engine copies the Python fill model:
// orders work from the next bar, limit fills on touch (or the open if gapped through),
// only the stop is checked on the fill bar, stop before target, 1 tick slippage on
// stops and market exits, market exits fill at the bar close.
using System;
using System.Collections.Generic;

namespace System.Windows.Media
{
    public class Brush
    {
        public string Name; public double Opacity = 1.0; public bool IsFrozen;
        public Brush(string n) { Name = n; }
        public Brush Clone() { Brush b = new Brush(Name); b.Opacity = Opacity; return b; }
        public void Freeze() { IsFrozen = true; }
    }
    public static class Brushes
    {
        public static Brush RoyalBlue = new Brush("RoyalBlue"), MediumPurple = new Brush("MediumPurple"),
            Teal = new Brush("Teal"), Gold = new Brush("Gold"), DarkOrange = new Brush("DarkOrange"),
            Magenta = new Brush("Magenta"), DeepSkyBlue = new Brush("DeepSkyBlue"), Red = new Brush("Red"),
            LimeGreen = new Brush("LimeGreen"), Orange = new Brush("Orange"), Transparent = new Brush("Transparent"),
            SeaGreen = new Brush("SeaGreen");
    }
}

namespace System.Windows
{
    public enum TextAlignment { Left, Right, Center, Justify }
}

namespace NinjaTrader.Gui
{
    public enum DashStyleHelper { Dash, DashDot, DashDotDot, Dot, Solid }
    public static class Serialize
    {
        public static string BrushToString(System.Windows.Media.Brush b) { return b == null ? "" : b.Name; }
        public static System.Windows.Media.Brush StringToBrush(string s) { return new System.Windows.Media.Brush(s); }
    }
}

namespace NinjaTrader.Gui.Tools
{
    public class SimpleFont { public SimpleFont(string family, double size) { } }
}

namespace NinjaTrader.Core
{
    public class GeneralOptionsStub { public TimeZoneInfo TimeZoneInfo; }
    public static class Globals
    {
        public static GeneralOptionsStub GeneralOptions = new GeneralOptionsStub();
    }
}

namespace NinjaTrader.Data
{
    public enum BarsPeriodType { Tick, Second, Minute, Day }
    public class BarsPeriod { public BarsPeriodType BarsPeriodType = BarsPeriodType.Minute; public int Value = 1; }
}

namespace NinjaTrader.Cbi
{
    public enum MarketPosition { Flat, Long, Short }
    public enum OrderState { Initialized, Submitted, Accepted, Working, PartFilled, Filled, CancelPending, Cancelled, Rejected }
    public enum ErrorCode { NoError }
    public enum TimeInForce { Day, Gtc }
    public class Order
    {
        public string Name; public OrderState OrderState = OrderState.Working;
        public int Side; public double LimitPrice; public int Quantity;
    }
    public class Execution { public Order Order; }
    public class Position { public MarketPosition MarketPosition; }
    public class MasterInstrument
    {
        public double TickSize = 0.25;
        public double RoundToTickSize(double p) { return Math.Round(p / TickSize, MidpointRounding.ToEven) * TickSize; }
    }
    public class Instrument { public MasterInstrument MasterInstrument = new MasterInstrument(); }
}

namespace NinjaTrader.NinjaScript
{
    public enum State { SetDefaults, Configure, DataLoaded, Historical, Transition, Realtime, Terminated }
    public enum Calculate { OnBarClose, OnEachTick, OnPriceChange }
    public enum EntryHandling { AllEntries, UniqueEntries }
    public enum MaximumBarsLookBack { TwoHundredFiftySix, Infinite }
    public enum OrderFillResolution { Standard, High }
    public enum StartBehavior { WaitUntilFlat, ImmediatelySubmit }
    public enum RealtimeErrorHandling { StopCancelClose, IgnoreAllErrors }
    public enum StopTargetHandling { PerEntryExecution, ByStrategyPosition }
    public enum CalculationMode { Price, Ticks, Percent, Currency }

    [AttributeUsage(AttributeTargets.Property)]
    public class NinjaScriptPropertyAttribute : Attribute { }

    public class Series<T>
    {
        private readonly List<T> data; private readonly Func<int> cur;
        public Series(List<T> d, Func<int> c) { data = d; cur = c; }
        public T this[int barsAgo] { get { return data[cur() - barsAgo]; } }
    }

    public abstract class NinjaScriptBase { }
}

namespace NinjaTrader.NinjaScript.DrawingTools
{
    public static class Draw
    {
        public static int Calls;
        public static object Text(NinjaScriptBase o, string tag, bool a, string text, DateTime t, double y, int off,
            System.Windows.Media.Brush b, NinjaTrader.Gui.Tools.SimpleFont f, System.Windows.TextAlignment al,
            System.Windows.Media.Brush ob, System.Windows.Media.Brush ab, int op) { Calls++; return null; }
        public static object Line(NinjaScriptBase o, string tag, bool a, DateTime t1, double y1, DateTime t2, double y2,
            System.Windows.Media.Brush b, NinjaTrader.Gui.DashStyleHelper d, int w) { Calls++; return null; }
        public static object Rectangle(NinjaScriptBase o, string tag, bool a, DateTime t1, double y1, DateTime t2, double y2,
            System.Windows.Media.Brush b, System.Windows.Media.Brush ab, int op) { Calls++; return null; }
    }
}

namespace NinjaTrader.NinjaScript.Strategies
{
    using NinjaTrader.Cbi;
    using NinjaTrader.Data;

    public class HarnessTrade
    {
        public string Signal; public int Side; public DateTime EntryTime, ExitTime;
        public double Entry, Stop, Target, Exit; public string Reason; public int Qty;
    }

    public abstract class Strategy : NinjaScriptBase
    {
        // ---- properties the strategy sets in SetDefaults
        public string Name, Description;
        public Calculate Calculate; public int EntriesPerDirection; public EntryHandling EntryHandling;
        public bool IsExitOnSessionCloseStrategy; public int ExitOnSessionCloseSeconds; public bool IsFillLimitOnTouch;
        public MaximumBarsLookBack MaximumBarsLookBack; public OrderFillResolution OrderFillResolution; public int Slippage;
        public StartBehavior StartBehavior; public TimeInForce TimeInForce; public bool TraceOrders;
        public RealtimeErrorHandling RealtimeErrorHandling; public StopTargetHandling StopTargetHandling;
        public int BarsRequiredToTrade; public bool IsInstantiatedOnEachOptimizationIteration;

        // ---- runtime surface
        public State State { get; private set; }
        public int BarsInProgress { get { return 0; } }
        public int CurrentBar { get; private set; }
        public int Count { get { return hb.Count; } }
        public BarsPeriod BarsPeriod = new BarsPeriod();
        public Instrument Instrument = new Instrument();
        public double TickSize { get { return Instrument.MasterInstrument.TickSize; } }
        public Position Position = new Position();
        public Series<DateTime> Time; public Series<double> Open, High, Low, Close;

        protected virtual void OnStateChange() { }
        protected virtual void OnBarUpdate() { }
        protected virtual void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
            double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment) { }
        protected virtual void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
            MarketPosition marketPosition, string orderId, DateTime time) { }
        protected virtual void OnPositionUpdate(Position position, double averagePrice, int quantity, MarketPosition marketPosition) { }

        // members the real NinjaTrader Strategy base class also has (name-clash check)
        public object Swing(int strength) { return null; }
        public void Log(string message, int logLevel) { }
        public object Zone, Tracker, Choice;

        public bool Quiet = true;
        public void Print(object o) { if (!Quiet) Console.WriteLine(o); }
        public void RemoveDrawObject(string tag) { }

        // ---- simulated broker
        private List<DateTime> ht = new List<DateTime>();
        private List<double> ho = new List<double>(), hh = new List<double>(), hl = new List<double>(), hc = new List<double>();
        private List<double> hb { get { return hc; } }
        private Dictionary<string, double> stops = new Dictionary<string, double>(), targets = new Dictionary<string, double>();
        private Order working;                 // entry limit order
        private Order cancelled;               // cancel requested this bar
        private string exitRequest;            // market exit requested this bar
        private int posSide; private double posEntry; private string posSignal; private HarnessTrade open;
        public List<HarnessTrade> Trades = new List<HarnessTrade>();
        private double slip;

        public void SetStopLoss(string sig, CalculationMode m, double v, bool sim) { stops[sig] = v; }
        public void SetProfitTarget(string sig, CalculationMode m, double v) { targets[sig] = v; }
        public Order EnterLongLimit(int bip, bool live, int qty, double px, string sig) { return Submit(1, qty, px, sig); }
        public Order EnterShortLimit(int bip, bool live, int qty, double px, string sig) { return Submit(-1, qty, px, sig); }
        private Order Submit(int side, int qty, double px, string sig)
        {
            if (working != null && working.Name == sig)
            {
                working.LimitPrice = px;   // NinjaTrader: same signal name again = change the order
                return working;
            }
            if (working != null) throw new Exception("two working entry orders");
            working = new Order { Name = sig, Side = side, LimitPrice = px, Quantity = qty };
            return working;
        }
        public void CancelOrder(Order o) { if (o != null && o == working) { cancelled = o; working = null; } }
        public void ExitLong(string name, string from) { if (posSide == 1) exitRequest = name; }
        public void ExitShort(string name, string from) { if (posSide == -1) exitRequest = name; }

        public void Run(List<DateTime> openTimes, List<double> o, List<double> h, List<double> l, List<double> c, TimeZoneInfo tz)
        {
            NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = tz;
            for (int k = 0; k < openTimes.Count; k++) ht.Add(openTimes[k].AddMinutes(1));   // NT stamps bars at their close
            ho = o; hh = h; hl = l; hc = c;
            Time = new Series<DateTime>(ht, () => CurrentBar); Open = new Series<double>(ho, () => CurrentBar);
            High = new Series<double>(hh, () => CurrentBar); Low = new Series<double>(hl, () => CurrentBar);
            Close = new Series<double>(hc, () => CurrentBar);
            State = State.SetDefaults; OnStateChange();
            ApplyOverrides();
            State = State.Configure; OnStateChange();
            State = State.DataLoaded; OnStateChange();
            State = State.Historical; OnStateChange();
            slip = TickSize;
            for (int k = 0; k < ht.Count; k++)
            {
                CurrentBar = k;
                ProcessFills(k);
                OnBarUpdate();
                if (exitRequest != null && posSide != 0)
                    CloseAt(posSide == 1 ? hc[k] - slip : hc[k] + slip, ht[k], exitRequest);
                exitRequest = null;
                if (cancelled != null)
                {
                    Order x = cancelled; cancelled = null; x.OrderState = OrderState.Cancelled;
                    OnOrderUpdate(x, x.LimitPrice, 0, x.Quantity, 0, 0, OrderState.Cancelled, ht[k], ErrorCode.NoError, "");
                }
            }
        }

        public Action<Strategy> Overrides;
        private void ApplyOverrides() { if (Overrides != null) Overrides(this); }

        private void ProcessFills(int k)
        {
            double op = ho[k], hi = hh[k], lo = hl[k];
            DateTime barOpen = ht[k].AddMinutes(-1);
            if (posSide != 0)
            {
                CheckExit(k, false);
                return;
            }
            Order w = working;
            if (w == null) return;
            double px = double.NaN;
            if (w.Side == -1) { if (op >= w.LimitPrice) px = op; else if (hi >= w.LimitPrice) px = w.LimitPrice; }
            else { if (op <= w.LimitPrice) px = op; else if (lo <= w.LimitPrice) px = w.LimitPrice; }
            if (double.IsNaN(px)) return;
            working = null;
            w.OrderState = OrderState.Filled;
            posSide = w.Side; posEntry = px; posSignal = w.Name;
            open = new HarnessTrade { Signal = w.Name, Side = w.Side, EntryTime = barOpen, Entry = px, Qty = w.Quantity,
                Stop = stops[w.Name], Target = targets[w.Name] };
            OnOrderUpdate(w, w.LimitPrice, 0, w.Quantity, w.Quantity, px, OrderState.Filled, ht[k], ErrorCode.NoError, "");
            OnExecutionUpdate(new Execution { Order = w }, "x", px, w.Quantity, w.Side == 1 ? MarketPosition.Long : MarketPosition.Short, "o", ht[k]);
            Position.MarketPosition = w.Side == 1 ? MarketPosition.Long : MarketPosition.Short;
            OnPositionUpdate(Position, px, w.Quantity, Position.MarketPosition);
            CheckExit(k, true);
        }

        private void CheckExit(int k, bool fillBar)
        {
            double s = stops[open.Signal], g = open.Target, op = ho[k], hi = hh[k], lo = hl[k];
            DateTime t = ht[k].AddMinutes(-1);
            if (posSide == 1)
            {
                if (!fillBar && op <= s) { CloseAt(op - slip, t, "Stop loss"); return; }
                if (!fillBar && op >= g) { CloseAt(op, t, "Profit target"); return; }
                if (lo <= s) { CloseAt(s - slip, t, "Stop loss"); return; }
                if (!fillBar && hi >= g) { CloseAt(g, t, "Profit target"); return; }
            }
            else
            {
                if (!fillBar && op >= s) { CloseAt(op + slip, t, "Stop loss"); return; }
                if (!fillBar && op <= g) { CloseAt(op, t, "Profit target"); return; }
                if (hi >= s) { CloseAt(s + slip, t, "Stop loss"); return; }
                if (!fillBar && lo <= g) { CloseAt(g, t, "Profit target"); return; }
            }
        }

        private void CloseAt(double px, DateTime t, string name)
        {
            open.Exit = px; open.ExitTime = t;
            open.Reason = name;
            Trades.Add(open);
            int side = posSide;
            posSide = 0; open = null;
            OnExecutionUpdate(new Execution { Order = new Order { Name = name } }, "x", px, 1, MarketPosition.Flat, "o", t);
            Position.MarketPosition = MarketPosition.Flat;
            OnPositionUpdate(Position, 0, 0, MarketPosition.Flat);
        }
    }
}

namespace System.ComponentModel.DataAnnotations
{
    [AttributeUsage(AttributeTargets.Property)]
    public class DisplayAttribute : Attribute
    {
        public string Name { get; set; }
        public string GroupName { get; set; }
        public string Description { get; set; }
        public int Order { get; set; }
    }
    [AttributeUsage(AttributeTargets.Property)]
    public class RangeAttribute : Attribute
    {
        public RangeAttribute(int min, int max) { }
        public RangeAttribute(double min, double max) { }
    }
}
