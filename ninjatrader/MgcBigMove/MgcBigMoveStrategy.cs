// =====================================================================================
//  MgcBigMoveStrategy  -  NinjaTrader 8, Micro Gold (MGC), 5-minute chart, buys and sells
//
//  Few trades, and only when gold is moving. All times are New York time.
//
//  Filter : trade only if the average daily range of the last 20 sessions is at least 2% of price.
//  Asia   : opening range 20:00-20:30, at least 0.40% of price. First 5-minute close outside it
//           (not on the very first candle) -> limit order back at the broken edge until 21:15.
//           Stop = other side of the range, at most 17.5 points.
//           "Bank" lot : target 1 x range, closed at 00:00.
//           "Runner"   : target 3 x range, closed at 08:00.
//  New York: opening range 08:00-08:20, at least 0.20% of price. First close outside it up to 08:40,
//           only in the direction gold moved from 06:00 to 08:00 -> limit order at the edge for
//           20 minutes. Stop = other side, at most 25 points. Target 1 x range, closed at 11:00.
//  Limits : one Asia and one New York trade a day; daily, monthly and drawdown loss limits; no new
//           trades close to the contract's delivery month.
//
//  Bar times are converted to New York time, so the PC's time zone does not matter.
// =====================================================================================

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
    public class MgcBigMoveStrategy : Strategy
    {
        #region Types and fields

        private const int BarMin = 5;
        private const string Bank = "Asia bank", Runner = "Asia runner", NewYork = "New York";

        /// <summary>One entry order with its own stop, target and closing time.</summary>
        private class Leg
        {
            public string Signal;
            public int Dir, Lots, CancelAt, FlatAt;     // minutes since 18:00
            public double Entry, Stop, Target;
            public Order Order;
            public bool CancelSent, Working;
            public int Open, Entered, SentBar;
            public DateTime Day;
            public bool Replayed;                       // filled on the chart's history, not on the account
            public double AvgPrice, Net;
        }

        /// <summary>The opening range and state of one session on one trading day.</summary>
        private class Setup
        {
            public bool Asia, Done;
            public int From, To, LastSignal, Dir, FirstBar = -1, Bars;
            public double High = double.MinValue, Low = double.MaxValue, LastClose;
            public string Text = "waiting for the range";
        }

        private class Result { public DateTime Day; public double Net; }

        private readonly List<Leg> legs = new List<Leg>();
        private readonly List<double> ranges = new List<double>();      // true range of each finished session
        private readonly List<Result> results = new List<Result>();     // closed legs, for the loss limits
        private Setup asia, york;
        private DateTime day = DateTime.MinValue;
        private bool firstDay = true, live;
        private double dayHigh, dayLow, lastClose, previousClose, movePercent;
        private double trendOpen, trendClose;
        private bool halted;
        private string lastEvent = "";
        private TimeZoneInfo nyTz;
        private SimpleFont font, small;
        private Brush textBrush = Brushes.Gray;

        #endregion

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults)
            {
                Description = "MGC 5-minute: Asia and New York opening range pullback, only when gold is moving. Buys and sells.";
                Name = "MgcBigMoveStrategy";
                Calculate = Calculate.OnBarClose;
                EntriesPerDirection = 1;
                EntryHandling = EntryHandling.UniqueEntries;
                IsExitOnSessionCloseStrategy = true;
                ExitOnSessionCloseSeconds = 60;
                IsFillLimitOnTouch = false;
                MaximumBarsLookBack = MaximumBarsLookBack.Infinite;
                OrderFillResolution = OrderFillResolution.Standard;
                Slippage = 2;
                StartBehavior = StartBehavior.WaitUntilFlat;
                TimeInForce = TimeInForce.Gtc;
                RealtimeErrorHandling = RealtimeErrorHandling.StopCancelClose;
                StopTargetHandling = StopTargetHandling.PerEntryExecution;
                BarsRequiredToTrade = 20;
                IsInstantiatedOnEachOptimizationIteration = true;

                MinMovePercent = 2.0;
                SkipMonday = true;

                TradeAsia = true;
                AsiaBankLots = 1;
                AsiaRunnerLots = 1;
                AsiaMinRangePercent = 0.40;
                AsiaMaxStop = 17.5;
                BankTarget = 1;
                RunnerTarget = 3;

                TradeNewYork = true;
                NewYorkLots = 1;
                NewYorkMinRangePercent = 0.20;
                NewYorkMaxStop = 25;
                NewYorkTarget = 1;

                DailyLossLimit = 650;
                MonthlyLossLimit = 1000;
                MaxDrawdown = 2000;
                MonthlyProfitStop = 0;
                CommissionPerLot = 2.5;
                RollDays = 3;

                ShowDrawings = true;
                UseAlerts = true;
            }
            else if (State == State.DataLoaded)
            {
                nyTz = FindNewYork();
                font = new SimpleFont("Arial", 10);
                small = new SimpleFont("Arial", 9);
            }
            else if (State == State.Historical)
            {
                if (ChartControl != null)
                    textBrush = ChartControl.Properties.ChartText;
            }
            else if (State == State.Realtime)
            {
                // From here on the loss limits count this account's real trades only, not the ones
                // replayed on the chart's history.
                live = true;
                results.Clear();
                halted = false;
                LoadResults();
                foreach (Leg leg in legs)
                {
                    leg.Replayed = leg.Entered > 0;
                    if (leg.Order != null)
                        leg.Order = GetRealtimeOrder(leg.Order);
                }
            }
        }

        protected override void OnBarUpdate()
        {
            if (BarsInProgress != 0)
                return;
            string problem = BarsPeriod.BarsPeriodType != BarsPeriodType.Minute || BarsPeriod.Value != BarMin ? "it needs a 5-minute chart"
                           : Instrument.MasterInstrument.Name != "MGC" ? "it needs an MGC chart"
                           : nyTz == null ? "the New York time zone was not found on this PC" : null;
            if (problem != null)
            {
                if (CurrentBar == 0)
                    Print("MgcBigMoveStrategy will not trade: " + problem);
                ShowText("MgcBigMove will not trade: " + problem);
                return;
            }

            DateTime start = ToNy(Time[0]).AddMinutes(-BarMin);                 // start of this bar
            int minute = (start.Hour * 60 + start.Minute + 360) % 1440;         // minutes since 18:00
            DateTime tradingDay = start.AddHours(6).Date;                       // the day starts at 18:00
            if (tradingDay != day)
                NewDay(tradingDay);

            dayHigh = Math.Max(dayHigh, High[0]);
            dayLow = Math.Min(dayLow, Low[0]);
            lastClose = Close[0];
            if (minute >= 720 && minute < 840)                                  // 06:00-08:00
            {
                if (double.IsNaN(trendOpen))
                    trendOpen = Open[0];
                trendClose = Close[0];
            }

            int close = minute + BarMin;
            ManageLegs(close);
            if (CurrentBar >= BarsRequiredToTrade)
            {
                UpdateSetup(asia, minute, close);
                UpdateSetup(york, minute, close);
            }
            DrawTrades();
            ShowStatus();
        }

        #region Day and filter

        private void NewDay(DateTime tradingDay)
        {
            if (day != DateTime.MinValue)
            {
                // the first session on the chart is usually cut off, so it does not count
                if (!firstDay)
                {
                    ranges.Add(Math.Max(dayHigh, previousClose) - Math.Min(dayLow, previousClose));
                    if (ranges.Count > 20)
                        ranges.RemoveAt(0);
                }
                firstDay = false;
                previousClose = lastClose;
            }
            day = tradingDay;
            dayHigh = double.MinValue;
            dayLow = double.MaxValue;
            trendOpen = double.NaN;
            trendClose = double.NaN;

            double sum = 0;
            foreach (double r in ranges)
                sum += r;
            movePercent = ranges.Count == 20 && previousClose > 0 ? sum / 20 / previousClose * 100 : 0;

            asia = new Setup { Asia = true, From = 120, To = 150, LastSignal = 190 };
            york = new Setup { Asia = false, From = 840, To = 860, LastSignal = 880 };
        }

        /// <summary>Why this session may not trade today, or null.</summary>
        private string DayProblem(Setup s)
        {
            if (s.Asia ? !TradeAsia || AsiaBankLots + AsiaRunnerLots == 0 : !TradeNewYork || NewYorkLots == 0)
                return "switched off";
            // Monday evening belongs to Tuesday's trading day; Sunday evening to Monday's
            if (SkipMonday && day.DayOfWeek == (s.Asia ? DayOfWeek.Tuesday : DayOfWeek.Monday))
                return "no trade on Monday";
            if (ranges.Count < 20)
                return "needs 21 full days of data on the chart";
            if (movePercent < MinMovePercent)
                return "gold is too quiet";
            if (live && RollDays > 0 && Instrument.Expiry.Year > 2000 && Instrument.Expiry.Year < 2090)
            {
                DateTime first = new DateTime(Instrument.Expiry.Year, Instrument.Expiry.Month, 1);
                if (day >= first.AddDays(-RollDays))
                    return "contract is near delivery: change the chart to the next contract";
            }
            return null;
        }

        #endregion

        #region Setup and orders

        private void UpdateSetup(Setup s, int minute, int close)
        {
            if (s.Done || minute < s.From)
                return;
            if (minute < s.To)
            {
                if (s.FirstBar < 0)
                    s.FirstBar = CurrentBar;
                s.Bars++;
                s.High = Math.Max(s.High, High[0]);
                s.Low = Math.Min(s.Low, Low[0]);
                s.LastClose = Close[0];
                s.Text = "building the range";
                if (close < s.To)
                    return;
            }
            if (s.Bars < (s.To - s.From) / BarMin)
            {
                Finish(s, "range has missing bars");
                return;
            }
            double range = s.High - s.Low;
            if (close == s.To)
            {
                DrawRange(s);
                double min = s.Asia ? AsiaMinRangePercent : NewYorkMinRangePercent;
                string why = DayProblem(s);
                if (why == null && range < min / 100 * s.LastClose)
                    why = "range too small (" + Points(range) + ")";
                if (why != null)
                    Finish(s, why);
                else
                    s.Text = "range " + Points(range) + ", waiting for a breakout";
                return;
            }
            if (minute >= s.LastSignal)
            {
                Finish(s, "no breakout in time");
                return;
            }

            s.Dir = Close[0] > s.High ? 1 : Close[0] < s.Low ? -1 : 0;
            if (s.Dir == 0)
                return;
            if (s.Asia && minute == s.To)
            {
                Finish(s, "breakout on the first candle");
                return;
            }
            if (!s.Asia && (double.IsNaN(trendOpen) || Math.Sign(trendClose - trendOpen) != s.Dir))
            {
                Finish(s, "breakout against the 06:00-08:00 move");
                return;
            }
            PlaceOrders(s, range, close);
        }

        private void PlaceOrders(Setup s, double range, int close)
        {
            double entry = Instrument.MasterInstrument.RoundToTickSize(s.Dir > 0 ? s.High : s.Low);
            double risk = Math.Min(range, s.Asia ? AsiaMaxStop : NewYorkMaxStop);
            int lots = s.Asia ? AsiaBankLots + AsiaRunnerLots : NewYorkLots;
            string why = LimitProblem(lots * (risk * Instrument.MasterInstrument.PointValue + CommissionPerLot));
            if (why == null && (legs.Count > 0 || Position.MarketPosition != MarketPosition.Flat))
                why = "another trade is still open";
            if (why != null)
            {
                Finish(s, why);
                return;
            }
            s.Done = true;
            s.Text = (s.Dir > 0 ? "buy" : "sell") + " limit " + Price(entry);
            if (s.Asia)
            {
                AddLeg(Bank, s.Dir, AsiaBankLots, entry, risk, range * BankTarget, 195, 360);
                AddLeg(Runner, s.Dir, AsiaRunnerLots, entry, risk, range * RunnerTarget, 195, 840);
            }
            else
                AddLeg(NewYork, s.Dir, NewYorkLots, entry, risk, range * NewYorkTarget, close + 20, 1020);
            Note((s.Asia ? "Asia: " : "New York: ") + s.Text + ", stop " + Points(risk) + " away", false);
        }

        private void AddLeg(string signal, int dir, int lots, double entry, double risk, double reward, int cancelAt, int flatAt)
        {
            if (lots <= 0 || cancelAt <= 0)
                return;
            MasterInstrument m = Instrument.MasterInstrument;
            Leg leg = new Leg
            {
                Signal = signal, Dir = dir, Lots = lots, Entry = entry, CancelAt = cancelAt, FlatAt = flatAt, SentBar = CurrentBar, Day = day,
                Stop = m.RoundToTickSize(entry - dir * risk), Target = m.RoundToTickSize(entry + dir * reward), Working = true
            };
            legs.Add(leg);
            SetStopLoss(signal, CalculationMode.Price, leg.Stop, false);
            SetProfitTarget(signal, CalculationMode.Price, leg.Target);
            if (dir > 0)
                EnterLongLimit(0, true, lots, entry, signal);
            else
                EnterShortLimit(0, true, lots, entry, signal);
        }

        /// <summary>Cancel unfilled orders in time and close open lots at their closing time.</summary>
        private void ManageLegs(int close)
        {
            foreach (Leg leg in legs.ToArray())
            {
                bool newDay = leg.Day != day;
                if (leg.Working && !leg.CancelSent && leg.Order != null && (close >= leg.CancelAt || newDay))
                {
                    leg.CancelSent = true;
                    CancelOrder(leg.Order);
                }
                if (leg.Open > 0 && (close >= leg.FlatAt || newDay))
                {
                    if (leg.Dir > 0)
                        ExitLong("Time exit", leg.Signal);
                    else
                        ExitShort("Time exit", leg.Signal);
                }
            }
        }

        protected override void OnOrderUpdate(Order order, double limitPrice, double stopPrice, int quantity, int filled,
                                              double averageFillPrice, OrderState orderState, DateTime time, ErrorCode error, string comment)
        {
            Leg leg = FindLeg(order.Name);
            if (leg == null)
                return;
            leg.Order = order;
            if (orderState == OrderState.Filled)
                leg.Working = false;
            else if (orderState == OrderState.Cancelled || orderState == OrderState.Rejected)
            {
                leg.Working = false;
                if (orderState == OrderState.Rejected)
                    Note(leg.Signal + ": order REJECTED " + comment, true);
                if (filled > 0)
                {
                    if (leg.Open == 0 && leg.Entered == filled)                 // the filled part is already closed
                        CloseLeg(leg, "closed", leg.Entry);
                }
                else
                {
                    legs.Remove(leg);
                    RemoveDrawings(leg);
                    if (orderState == OrderState.Cancelled)
                        Note(leg.Signal + ": not filled, order cancelled", false);
                }
            }
        }

        protected override void OnExecutionUpdate(Execution execution, string executionId, double price, int quantity,
                                                  MarketPosition marketPosition, string orderId, DateTime time)
        {
            if (execution.Order == null)
                return;
            Leg leg = FindLeg(execution.Order.Name);
            if (leg != null)                                                    // entry
            {
                leg.AvgPrice = (leg.AvgPrice * leg.Open + price * quantity) / (leg.Open + quantity);
                leg.Open += quantity;
                leg.Entered += quantity;
                Note(leg.Signal + ": " + (leg.Dir > 0 ? "BOUGHT " : "SOLD ") + quantity + " at " + Price(price)
                     + ", SL " + Price(leg.Stop) + ", TP " + Price(leg.Target), true);
                return;
            }
            string from = execution.Order.FromEntrySignal;
            foreach (Leg open in legs.ToArray())                                // exit
            {
                // an exit without an entry signal (session close, close button) belongs to all open lots
                if (open.Open == 0 || (!string.IsNullOrEmpty(from) && open.Signal != from) || quantity <= 0)
                    continue;
                int q = Math.Min(quantity, open.Open);
                quantity -= q;
                open.Open -= q;
                open.Net += ((price - open.AvgPrice) * open.Dir * Instrument.MasterInstrument.PointValue - CommissionPerLot) * q;
                if (open.Open == 0 && !open.Working)
                    CloseLeg(open, execution.Order.Name, price);
            }
        }

        private void CloseLeg(Leg leg, string how, double price)
        {
            legs.Remove(leg);
            DrawLeg(leg, how);
            if (!live || !leg.Replayed)
            {
                Result r = new Result { Day = leg.Day, Net = leg.Net };
                results.Add(r);
                SaveResult(r, leg.Signal);
            }
            Note(leg.Signal + ": closed at " + Price(price) + " (" + how + "), " + Dollars(leg.Net), true);
        }

        private Leg FindLeg(string signal)
        {
            foreach (Leg leg in legs)
                if (leg.Signal == signal)
                    return leg;
            return null;
        }

        private void Finish(Setup s, string why)
        {
            s.Done = true;
            s.Text = "no trade: " + why;
            Note((s.Asia ? "Asia " : "New York ") + s.Text, why.StartsWith("contract"));
        }

        #endregion

        #region Loss limits

        private double NetSince(DateTime from)
        {
            double net = 0;
            foreach (Result r in results)
                if (r.Day >= from)
                    net += r.Net;
            return net;
        }

        private double Drawdown()
        {
            double total = 0, peak = 0;
            foreach (Result r in results)
            {
                total += r.Net;
                peak = Math.Max(peak, total);
            }
            return peak - total;
        }

        /// <summary>A trade is only taken if its full stop still fits inside every limit.</summary>
        private string LimitProblem(double worst)
        {
            double month = NetSince(new DateTime(day.Year, day.Month, 1));
            if (DailyLossLimit > 0 && worst - NetSince(day) > DailyLossLimit + 0.01)
                return "daily loss limit";
            if (MonthlyLossLimit > 0 && worst - month > MonthlyLossLimit + 0.01)
                return "monthly loss limit, next trade next month";
            if (MonthlyProfitStop > 0 && month >= MonthlyProfitStop)
                return "monthly profit reached";
            if (MaxDrawdown > 0 && (halted || Drawdown() + worst > MaxDrawdown + 0.01))
            {
                halted = true;
                return "max drawdown reached, the bot has stopped";
            }
            return null;
        }

        private string ResultsFile()
        {
            string account = Account == null ? "none" : Account.Name;
            foreach (char c in Path.GetInvalidFileNameChars())
                account = account.Replace(c, '_');
            return Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "MgcBigMove_" + account + ".csv");
        }

        /// <summary>Real trades are kept in a file, so the limits still hold after a restart.</summary>
        private void SaveResult(Result r, string signal)
        {
            if (!live)
                return;
            try
            {
                File.AppendAllText(ResultsFile(), string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd},{1},{2:0.00}{3}",
                                   r.Day, signal, r.Net, Environment.NewLine));
            }
            catch (Exception e)
            {
                Note("could not save the result: " + e.Message, true);
            }
        }

        private void LoadResults()
        {
            try
            {
                if (!File.Exists(ResultsFile()))
                    return;
                foreach (string line in File.ReadAllLines(ResultsFile()))
                {
                    string[] f = line.Split(',');
                    DateTime d;
                    double net;
                    if (f.Length == 3 && DateTime.TryParseExact(f[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
                        && double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out net))
                        results.Add(new Result { Day = d, Net = net });
                }
            }
            catch (Exception e)
            {
                halted = MaxDrawdown > 0;       // without the history the limits cannot be checked
                Note("could not read the saved results, no trades: " + e.Message, true);
            }
        }

        #endregion

        #region Chart, status and alerts

        private void DrawRange(Setup s)
        {
            if (!ShowDrawings)
                return;
            Brush colour = s.Asia ? Brushes.MediumPurple : Brushes.DodgerBlue;
            string tag = (s.Asia ? "asia" : "ny") + day.ToString("yyMMdd");
            Draw.Rectangle(this, tag + "box", false, CurrentBar - s.FirstBar, s.High, 0, s.Low, colour, colour, 20);
            Draw.Text(this, tag + "txt", false, (s.Asia ? "Asia range " : "New York range ") + Points(s.High - s.Low), 0, s.High, 12,
                      colour, small, System.Windows.TextAlignment.Right, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void DrawTrades()
        {
            if (ShowDrawings)
                foreach (Leg leg in legs)
                    DrawLeg(leg, null);
        }

        private string LegTag(Leg leg)
        {
            return leg.Signal + leg.SentBar;
        }

        private void DrawLeg(Leg leg, string how)
        {
            if (!ShowDrawings)
                return;
            int ago = CurrentBar - leg.SentBar;
            string t = LegTag(leg);
            if (leg.Signal != Runner || AsiaBankLots == 0)
            {
                Level(t + "e", ago, leg.Entry, Brushes.Gold, (leg.Dir > 0 ? "Buy " : "Sell ") + Price(leg.Entry));
                Level(t + "s", ago, leg.Stop, Brushes.Red, "SL " + Price(leg.Stop));
            }
            Level(t + "t", ago, leg.Target, Brushes.LimeGreen, (leg.Signal == Runner ? "Runner TP " : "TP ") + Price(leg.Target)
                  + (how == "Profit target" ? "  hit" : ""));
        }

        private void Level(string tag, int ago, double price, Brush colour, string text)
        {
            Draw.Line(this, tag, false, ago, price, 0, price, colour, DashStyleHelper.Solid, 1);
            Draw.Text(this, tag + "x", false, text, ago, price, 7, colour, small, System.Windows.TextAlignment.Left,
                      Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void RemoveDrawings(Leg leg)
        {
            foreach (string part in new[] { "e", "s", "t" })
            {
                RemoveDrawObject(LegTag(leg) + part);
                RemoveDrawObject(LegTag(leg) + part + "x");
            }
        }

        private void ShowStatus()
        {
            string filter = ranges.Count < 20 ? "collecting days (" + ranges.Count + " of 20)"
                          : movePercent.ToString("0.00", CultureInfo.InvariantCulture) + "% a day, "
                            + (movePercent >= MinMovePercent ? "trading" : "too quiet, no trades") + " (min "
                            + MinMovePercent.ToString("0.0#", CultureInfo.InvariantCulture) + "%)";
            ShowText("MGC Big Move" + (halted ? "  -  STOPPED: max drawdown" : "")
                 + "\nGold moves: " + filter
                 + "\nAsia: " + asia.Text
                 + "\nNew York: " + york.Text
                 + "\nToday " + Dollars(NetSince(day)) + "   Month " + Dollars(NetSince(new DateTime(day.Year, day.Month, 1)))
                 + (live ? "" : "   (history)")
                 + (lastEvent == "" ? "" : "\n" + lastEvent));
        }

        private void ShowText(string text)
        {
            Draw.TextFixed(this, "bigmove_status", text, TextPosition.TopLeft, textBrush, font, Brushes.Transparent, Brushes.Transparent, 0);
        }

        private void Note(string text, bool important)
        {
            lastEvent = text;
            Print((CurrentBar >= 0 ? ToNy(Time[0]).ToString("yyyy-MM-dd HH:mm") + " NY  " : "") + text);
            if (UseAlerts && important && live && State == State.Realtime)
                Alert("bigmove" + CurrentBar + text.GetHashCode(), Priority.High, "MGC Big Move: " + text,
                      NinjaTrader.Core.Globals.InstallDir + @"\sounds\Alert1.wav", 0, Brushes.Black, Brushes.Gold);
        }

        private string Price(double p)
        {
            return Instrument.MasterInstrument.FormatPrice(p);
        }

        private static string Points(double p)
        {
            return p.ToString("0.0", CultureInfo.InvariantCulture) + " points";
        }

        private static string Dollars(double d)
        {
            return (d < 0 ? "-$" : "+$") + Math.Abs(d).ToString("0", CultureInfo.InvariantCulture);
        }

        private static TimeZoneInfo FindNewYork()
        {
            foreach (string id in new[] { "Eastern Standard Time", "America/New_York" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (Exception) { }
            }
            return null;
        }

        private DateTime ToNy(DateTime t)
        {
            return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified),
                                            NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo, nyTz);
        }

        #endregion

        #region Settings

        [NinjaScriptProperty, Range(0, 20)]
        [Display(Name = "Gold must move (% of price a day)", Description = "Average daily range of the last 20 sessions. 0 = always trade", Order = 1, GroupName = "1. When to trade")]
        public double MinMovePercent { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "No trades on Monday", Order = 2, GroupName = "1. When to trade")]
        public bool SkipMonday { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade Asia", Order = 1, GroupName = "2. Asia")]
        public bool TradeAsia { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Bank lots", Order = 2, GroupName = "2. Asia")]
        public int AsiaBankLots { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Runner lots", Order = 3, GroupName = "2. Asia")]
        public int AsiaRunnerLots { get; set; }

        [NinjaScriptProperty, Range(0, 10)]
        [Display(Name = "Min range (% of price)", Order = 4, GroupName = "2. Asia")]
        public double AsiaMinRangePercent { get; set; }

        [NinjaScriptProperty, Range(1, 500)]
        [Display(Name = "Max stop (points)", Order = 5, GroupName = "2. Asia")]
        public double AsiaMaxStop { get; set; }

        [NinjaScriptProperty, Range(0.1, 50)]
        [Display(Name = "Bank target (x range)", Order = 6, GroupName = "2. Asia")]
        public double BankTarget { get; set; }

        [NinjaScriptProperty, Range(0.1, 50)]
        [Display(Name = "Runner target (x range)", Order = 7, GroupName = "2. Asia")]
        public double RunnerTarget { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Trade New York", Order = 1, GroupName = "3. New York")]
        public bool TradeNewYork { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Lots", Order = 2, GroupName = "3. New York")]
        public int NewYorkLots { get; set; }

        [NinjaScriptProperty, Range(0, 10)]
        [Display(Name = "Min range (% of price)", Order = 3, GroupName = "3. New York")]
        public double NewYorkMinRangePercent { get; set; }

        [NinjaScriptProperty, Range(1, 500)]
        [Display(Name = "Max stop (points)", Order = 4, GroupName = "3. New York")]
        public double NewYorkMaxStop { get; set; }

        [NinjaScriptProperty, Range(0.1, 50)]
        [Display(Name = "Target (x range)", Order = 5, GroupName = "3. New York")]
        public double NewYorkTarget { get; set; }

        [NinjaScriptProperty, Range(0, 1000000)]
        [Display(Name = "Daily loss limit ($, 0 = off)", Order = 1, GroupName = "4. Safety")]
        public double DailyLossLimit { get; set; }

        [NinjaScriptProperty, Range(0, 1000000)]
        [Display(Name = "Monthly loss limit ($, 0 = off)", Order = 2, GroupName = "4. Safety")]
        public double MonthlyLossLimit { get; set; }

        [NinjaScriptProperty, Range(0, 1000000)]
        [Display(Name = "Max drawdown, then stop ($, 0 = off)", Order = 3, GroupName = "4. Safety")]
        public double MaxDrawdown { get; set; }

        [NinjaScriptProperty, Range(0, 1000000)]
        [Display(Name = "Stop for the month after profit of ($, 0 = off)", Order = 4, GroupName = "4. Safety")]
        public double MonthlyProfitStop { get; set; }

        [NinjaScriptProperty, Range(0, 100)]
        [Display(Name = "Commission per lot, buy and sell ($)", Order = 5, GroupName = "4. Safety")]
        public double CommissionPerLot { get; set; }

        [NinjaScriptProperty, Range(0, 30)]
        [Display(Name = "No new trades (days before the delivery month)", Order = 6, GroupName = "4. Safety")]
        public int RollDays { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Show drawings", Order = 1, GroupName = "5. Display")]
        public bool ShowDrawings { get; set; }

        [NinjaScriptProperty]
        [Display(Name = "Alerts", Order = 2, GroupName = "5. Display")]
        public bool UseAlerts { get; set; }

        #endregion
    }
}
