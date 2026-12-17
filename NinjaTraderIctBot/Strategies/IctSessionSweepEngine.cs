// ICT Session Sweep - setup detection engine.
//
// Plain C# with no NinjaTrader types, so the logic can be tested outside NinjaTrader.
// The IctSessionSweep strategy feeds it 5-minute and 1-hour bars (with New York times),
// and receives callbacks to draw on the chart and to place or cancel orders.
//
// Model, for a long (shorts are the mirror image):
//   1. 1H bias: bullish after a 1H candle closes above the last 1H swing high (break of structure).
//   2. Liquidity: previous day high/low, Asia / London / NY session highs and lows,
//      1H swing highs/lows, 5m swing highs/lows (equal ones are labelled EQH / EQL).
//   3. Sweep: during the Asia or NY window, a 5m candle trades below sell-side liquidity
//      and closes back above it (within ReclaimBars candles).
//   4. MSS: a 5m candle closes above the last 5m swing high that formed before the sweep low.
//   5. Entry: a limit order in the latest unfilled bullish FVG of the move up,
//      or (if none) in the bullish breaker block, the last up-close candle at that swing high.
//   6. Stop: 15 points or just beyond the session low, whichever is closer. Target: 15 points.
//   7. One trade per session (Asia, NY), maximum 2 per day.

using System;
using System.Collections.Generic;
using System.Globalization;

namespace NinjaTrader.NinjaScript.Strategies.IctSessionSweepCore
{
	public enum IctDir { None = 0, Long = 1, Short = -1 }
	public enum IctEntryModel { FvgThenBreaker, FvgOnly, BreakerOnly }
	public enum IctEntryLevel { ZoneEdge, ZoneMiddle }
	public enum IctStopMode { SmallerOfBoth, FixedPointsOnly, SessionHighLowOnly }
	public enum IctStage { WaitingMss, WaitingZone, OrderWorking, InTrade, Done }

	public static class IctLevelKind
	{
		public const int Swing5m = 0, SwingHtf = 1, Session = 2, PrevDay = 3;
	}

	public class IctBar
	{
		public int Index;
		public DateTime T;   // chart time (for drawing)
		public DateTime Et;  // bar close time in the session time zone
		public double O, H, L, C;
	}

	public class IctLevel
	{
		public int Id;
		public double Price;
		public bool IsHigh;          // true = buy-side liquidity (above highs)
		public int Kind;             // IctLevelKind
		public string Label;
		public DateTime T;           // chart time it starts at
		public int CreatedIndex;     // 5m bar index when it was added
		public int ExpireIndex = int.MaxValue;
		public DateTime ExpireEt = DateTime.MaxValue;

		public bool Taken;           // price traded through it
		public int TakenIndex;
		public bool Swept;           // traded through and closed back (liquidity grab)
		public bool Broken;          // traded through and stayed through
		public bool Expired;
		public bool UsedForSetup;
		public DateTime EndT;

		public bool Active { get { return !Swept && !Broken && !Expired; } }
	}

	public class IctZone
	{
		public string Kind;          // "FVG" or "Breaker"
		public double Top, Bottom;
		public DateTime T;
		public int Index;
	}

	public class IctSetup
	{
		public int Id;
		public IctDir Dir;
		public string Session;       // "Asia" or "NY"
		public DateTime TradingDay;
		public IctStage Stage;

		public IctLevel Level;       // the liquidity that was swept
		public int SweepIndex;
		public DateTime SweepT;
		public double Extreme;       // sweep low (long) / sweep high (short)
		public int ExtremeIndex;
		public DateTime ExtremeT;

		public double MssLevel;
		public int MssSwingIndex;
		public DateTime MssSwingT;
		public int MssIndex = -1;
		public DateTime MssT;

		public IctZone Zone;
		public double Entry, Stop, Target;
		public string StopReason;
		public int PlacedIndex = -1;
		public DateTime PlacedT;
		public bool CancelRequested;
		public string CancelReason;

		public double FillPrice;
		public DateTime FillT;
		public double ExitPrice;
		public double Pnl;
		public string Result;        // why it ended
		public DateTime EndT;

		public bool IsLong { get { return Dir == IctDir.Long; } }
	}

	public class IctConfig
	{
		public double TickSize = 0.1;
		public double PointValue = 10;          // $ per 1.0 price move per contract (MGC = 10)
		public int BarMinutes = 5;

		// Sessions, in the session time zone (New York by default)
		public TimeSpan DayStart = new TimeSpan(18, 0, 0);   // CME trading day starts 18:00 ET
		public TimeSpan AsiaStart = new TimeSpan(20, 0, 0), AsiaEnd = new TimeSpan(0, 0, 0);
		public TimeSpan LondonStart = new TimeSpan(2, 0, 0), LondonEnd = new TimeSpan(5, 0, 0);
		public TimeSpan NyStart = new TimeSpan(7, 0, 0), NyEnd = new TimeSpan(11, 0, 0);
		public bool TradeAsia = true, TradeNy = true;

		// Bias and liquidity
		public bool UseBias = true;
		public int HtfSwingStrength = 2;
		public int LtfSwingStrength = 2;
		public int LtfSwingMaxAgeBars = 48;      // 5m swing levels expire after 4 hours
		public int HtfSwingMaxAgeHours = 72;
		public bool UsePrevDayLevels = true, UseSessionLevels = true, UseHtfSwingLevels = true, UseLtfSwingLevels = true;
		public int EqualTolTicks = 5;
		public int ReclaimBars = 2;
		public bool RequireRoomToDraw = false;

		// Entry
		public bool AllowLongs = true, AllowShorts = true;
		public IctEntryModel EntryModel = IctEntryModel.FvgThenBreaker;
		public IctEntryLevel EntryLevel = IctEntryLevel.ZoneMiddle;
		public int MinFvgTicks = 3;
		public int MaxBarsSweepToMss = 12;
		public int MssMinBodyPct = 50;
		public int FvgWaitBars = 2;
		public int MaxBarsToFill = 12;
		public int MssLookbackBars = 36;

		// Risk
		public double StopPoints = 15, TargetPoints = 15;
		public IctStopMode StopMode = IctStopMode.SmallerOfBoth;
		public int StopBufferTicks = 2;
		public int MinStopTicks = 10;
		public int MaxTradesPerDay = 2;
	}

	public interface IIctSink
	{
		void DayStarted(DateTime tradingDay);
		void LevelChanged(IctLevel level);
		void SetupChanged(IctSetup setup);
		void PlaceOrder(IctSetup setup);
		void CancelOrder(IctSetup setup);
		void BiasChanged(IctDir bias, double level, DateTime fromT, DateTime toT);
		void SessionRange(string name, string key, DateTime startT, DateTime endT, double high, double low, bool finished);
		void Log(string message);
	}

	public class IctEngine
	{
		private class Swing { public int Index; public double Price; public bool IsHigh; public DateTime T; public bool Broken; }

		private class RangeTracker
		{
			public string Name; public TimeSpan Start, End;
			public bool Active; public string Key; public DateTime StartT, LastT; public double Hi, Lo;
		}

		private readonly IctConfig cfg;
		private readonly IIctSink sink;
		private readonly List<IctBar> bars = new List<IctBar>();
		private readonly List<IctBar> htf = new List<IctBar>();
		private readonly List<Swing> swings = new List<Swing>();
		private readonly List<IctLevel> levels = new List<IctLevel>();
		private readonly RangeTracker asia, london, ny;
		private Swing htfHigh, htfLow;
		private int nextId = 1;
		private bool dayInit;
		private double dayHi, dayLo;
		private IctLevel pdh, pdl;

		public IctDir Bias { get; private set; }
		public double BiasLevel { get; private set; }
		public IctSetup Active { get; private set; }
		public DateTime TradingDay { get; private set; }
		public int TradesToday { get; private set; }
		public bool AsiaTraded { get; private set; }
		public bool NyTraded { get; private set; }
		public bool Paused { get; set; }
		public string PauseReason { get; set; }
		public string CurrentSession { get; private set; }
		public DateTime LastT { get; private set; }
		public double LastClose { get; private set; }
		public string LastEvent { get; private set; }
		public IList<IctLevel> Levels { get { return levels; } }

		public IctEngine(IctConfig config, IIctSink sink)
		{
			cfg = config;
			this.sink = sink;
			asia = new RangeTracker { Name = "Asia", Start = cfg.AsiaStart, End = cfg.AsiaEnd };
			london = new RangeTracker { Name = "London", Start = cfg.LondonStart, End = cfg.LondonEnd };
			ny = new RangeTracker { Name = "NY", Start = cfg.NyStart, End = cfg.NyEnd };
		}

		#region Helpers

		public static bool InWindow(TimeSpan tod, TimeSpan start, TimeSpan end)
		{
			if (start == end) return false;
			if (start < end) return tod >= start && tod < end;
			return tod >= start || tod < end;   // window crosses midnight
		}

		public DateTime TradingDayOf(DateTime et)
		{
			return et.TimeOfDay >= cfg.DayStart ? et.Date.AddDays(1) : et.Date;
		}

		private double Round(double price)
		{
			double r = Math.Round(price / cfg.TickSize, MidpointRounding.AwayFromZero) * cfg.TickSize;
			return Math.Round(r, 8);   // remove floating point noise such as 2525.1000000000004
		}

		public string Fmt(double price)
		{
			int decimals = 0;
			while (decimals < 6 && Math.Abs(cfg.TickSize * Math.Pow(10, decimals) - Math.Round(cfg.TickSize * Math.Pow(10, decimals))) > 1e-7)
				decimals++;
			return price.ToString("F" + decimals, CultureInfo.InvariantCulture);
		}

		private void Emit(string msg)
		{
			LastEvent = msg;
			sink.Log(msg);
		}

		private string TradeSessionAt(DateTime openEt)
		{
			TimeSpan tod = openEt.TimeOfDay;
			if (InWindow(tod, cfg.AsiaStart, cfg.AsiaEnd)) return "Asia";
			if (InWindow(tod, cfg.NyStart, cfg.NyEnd)) return "NY";
			return null;
		}

		private bool SessionEnabled(string s) { return s == "Asia" ? cfg.TradeAsia : s == "NY" && cfg.TradeNy; }
		private bool SessionTraded(string s) { return s == "Asia" ? AsiaTraded : NyTraded; }

		private RangeTracker TrackerFor(string session) { return session == "Asia" ? asia : ny; }

		#endregion

		#region Higher timeframe (bias)

		public void OnHtfBar(DateTime t, DateTime et, double o, double h, double l, double c)
		{
			IctBar b = new IctBar { Index = htf.Count, T = t, Et = et, O = o, H = h, L = l, C = c };
			htf.Add(b);
			int n = Math.Max(1, cfg.HtfSwingStrength);
			int k = htf.Count - 1 - n;
			if (k >= n)
			{
				if (IsPivot(htf, k, n, true))
				{
					htfHigh = new Swing { Index = k, Price = htf[k].H, IsHigh = true, T = htf[k].T };
					if (cfg.UseHtfSwingLevels)
						AddLevel(htf[k].H, true, IctLevelKind.SwingHtf, "1H high", htf[k].T, int.MaxValue, et.AddHours(cfg.HtfSwingMaxAgeHours));
				}
				if (IsPivot(htf, k, n, false))
				{
					htfLow = new Swing { Index = k, Price = htf[k].L, IsHigh = false, T = htf[k].T };
					if (cfg.UseHtfSwingLevels)
						AddLevel(htf[k].L, false, IctLevelKind.SwingHtf, "1H low", htf[k].T, int.MaxValue, et.AddHours(cfg.HtfSwingMaxAgeHours));
				}
			}

			if (htfHigh != null && !htfHigh.Broken && c > htfHigh.Price)
			{
				htfHigh.Broken = true;
				SetBias(IctDir.Long, htfHigh.Price, htfHigh.T, t);
			}
			if (htfLow != null && !htfLow.Broken && c < htfLow.Price)
			{
				htfLow.Broken = true;
				SetBias(IctDir.Short, htfLow.Price, htfLow.T, t);
			}
		}

		private void SetBias(IctDir dir, double level, DateTime fromT, DateTime toT)
		{
			bool changed = Bias != dir;
			Bias = dir;
			BiasLevel = level;
			sink.BiasChanged(dir, level, fromT, toT);
			if (changed)
				Emit(string.Format("1H bias is now {0} (close beyond 1H swing {1}).", dir == IctDir.Long ? "BULLISH" : "BEARISH", Fmt(level)));
		}

		private static bool IsPivot(List<IctBar> list, int k, int n, bool high)
		{
			for (int j = 1; j <= n; j++)
			{
				if (high)
				{
					if (!(list[k].H > list[k - j].H && list[k].H >= list[k + j].H)) return false;
				}
				else
				{
					if (!(list[k].L < list[k - j].L && list[k].L <= list[k + j].L)) return false;
				}
			}
			return true;
		}

		/// <summary>The liquidity price is expected to reach next in the bias direction.</summary>
		public IctLevel DrawOnLiquidity(IctDir dir, double fromPrice)
		{
			if (dir == IctDir.None) return null;
			bool wantHigh = dir == IctDir.Long;
			IctLevel best = null, bestMinor = null;
			foreach (IctLevel lv in levels)
			{
				if (!lv.Active || lv.IsHigh != wantHigh) continue;
				if (wantHigh ? lv.Price <= fromPrice : lv.Price >= fromPrice) continue;
				if (lv.Kind >= IctLevelKind.SwingHtf)
				{
					if (best == null || Math.Abs(lv.Price - fromPrice) < Math.Abs(best.Price - fromPrice)) best = lv;
				}
				else if (bestMinor == null || Math.Abs(lv.Price - fromPrice) < Math.Abs(bestMinor.Price - fromPrice))
					bestMinor = lv;
			}
			return best ?? bestMinor;
		}

		#endregion

		#region Levels

		private IctLevel AddLevel(double price, bool isHigh, int kind, string label, DateTime t, int expireIndex, DateTime expireEt)
		{
			IctLevel lv = new IctLevel
			{
				Id = nextId++, Price = price, IsHigh = isHigh, Kind = kind, Label = label, T = t,
				CreatedIndex = bars.Count - 1, ExpireIndex = expireIndex, ExpireEt = expireEt
			};

			// Equal highs / lows: two swing points within the tolerance.
			if (kind <= IctLevelKind.SwingHtf)
			{
				foreach (IctLevel other in levels)
				{
					if (!other.Active || other.IsHigh != isHigh || other.Kind > IctLevelKind.SwingHtf) continue;
					if (Math.Abs(other.Price - price) <= cfg.EqualTolTicks * cfg.TickSize + 1e-9)
					{
						string eq = isHigh ? "EQH" : "EQL";
						if (other.Label != eq) { other.Label = eq; sink.LevelChanged(other); }
						lv.Label = eq;
					}
				}
			}

			levels.Add(lv);
			sink.LevelChanged(lv);
			return lv;
		}

		private void ExpireLevels(IctBar b)
		{
			for (int i = levels.Count - 1; i >= 0; i--)
			{
				IctLevel lv = levels[i];
				if (lv.Active && (b.Index >= lv.ExpireIndex || b.Et >= lv.ExpireEt))
				{
					lv.Expired = true;
					lv.EndT = b.T;
					sink.LevelChanged(lv);
				}
				if (!lv.Active)
					levels.RemoveAt(i);
			}
		}

		private int LevelRank(IctLevel lv) { return lv.Kind; }

		#endregion

		#region 5-minute bars

		public void OnBar(DateTime t, DateTime et, double o, double h, double l, double c)
		{
			IctBar b = new IctBar { Index = bars.Count, T = t, Et = et, O = o, H = h, L = l, C = c };
			bars.Add(b);
			LastT = t;
			LastClose = c;
			DateTime openEt = et.AddMinutes(-cfg.BarMinutes);

			DateTime day = TradingDayOf(openEt);
			if (!dayInit || day != TradingDay)
				NewDay(day, b);
			dayHi = Math.Max(dayHi, h);
			dayLo = Math.Min(dayLo, l);

			UpdateTracker(asia, b, openEt, day);
			UpdateTracker(london, b, openEt, day);
			UpdateTracker(ny, b, openEt, day);
			string sess = TradeSessionAt(openEt);
			CurrentSession = sess;

			ExpireLevels(b);
			ConfirmLtfSwing();

			List<IctLevel> sweptLows = new List<IctLevel>(), sweptHighs = new List<IctLevel>();
			ProcessLevels(b, sweptLows, sweptHighs);

			if (Active != null)
				ManageActive(b, openEt);

			if (sweptLows.Count > 0 || sweptHighs.Count > 0)
				TryArm(b, openEt, sess, sweptLows, sweptHighs);

			foreach (IctLevel lv in sweptLows) sink.LevelChanged(lv);
			foreach (IctLevel lv in sweptHighs) sink.LevelChanged(lv);
		}

		private void NewDay(DateTime day, IctBar b)
		{
			if (dayInit && cfg.UsePrevDayLevels)
			{
				if (pdh != null && pdh.Active) { pdh.Expired = true; pdh.EndT = b.T; sink.LevelChanged(pdh); }
				if (pdl != null && pdl.Active) { pdl.Expired = true; pdl.EndT = b.T; sink.LevelChanged(pdl); }
				pdh = AddLevel(dayHi, true, IctLevelKind.PrevDay, "PDH", b.T, int.MaxValue, b.Et.AddHours(24));
				pdl = AddLevel(dayLo, false, IctLevelKind.PrevDay, "PDL", b.T, int.MaxValue, b.Et.AddHours(24));
			}
			dayInit = true;
			TradingDay = day;
			dayHi = b.H;
			dayLo = b.L;
			TradesToday = 0;
			AsiaTraded = false;
			NyTraded = false;
			sink.DayStarted(day);
		}

		private void UpdateTracker(RangeTracker r, IctBar b, DateTime openEt, DateTime day)
		{
			bool inside = InWindow(openEt.TimeOfDay, r.Start, r.End);
			string key = r.Name + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
			if (r.Active && (!inside || key != r.Key))
			{
				r.Active = false;
				sink.SessionRange(r.Name, r.Key, r.StartT, r.LastT, r.Hi, r.Lo, true);
				if (cfg.UseSessionLevels)
				{
					AddLevel(r.Hi, true, IctLevelKind.Session, r.Name + " high", r.StartT, int.MaxValue, b.Et.AddHours(20));
					AddLevel(r.Lo, false, IctLevelKind.Session, r.Name + " low", r.StartT, int.MaxValue, b.Et.AddHours(20));
				}
			}
			if (!inside) return;
			if (!r.Active)
			{
				r.Active = true;
				r.Key = key;
				r.StartT = b.T.AddMinutes(-cfg.BarMinutes);
				r.Hi = b.H;
				r.Lo = b.L;
			}
			r.Hi = Math.Max(r.Hi, b.H);
			r.Lo = Math.Min(r.Lo, b.L);
			r.LastT = b.T;
			sink.SessionRange(r.Name, r.Key, r.StartT, r.LastT, r.Hi, r.Lo, false);
		}

		private void ConfirmLtfSwing()
		{
			int n = Math.Max(1, cfg.LtfSwingStrength);
			int k = bars.Count - 1 - n;
			if (k < n) return;
			for (int side = 0; side < 2; side++)
			{
				bool high = side == 0;
				if (!IsPivot(bars, k, n, high)) continue;
				double p = high ? bars[k].H : bars[k].L;
				swings.Add(new Swing { Index = k, Price = p, IsHigh = high, T = bars[k].T });
				if (cfg.UseLtfSwingLevels)
					AddLevel(p, high, IctLevelKind.Swing5m, high ? "5m high" : "5m low", bars[k].T, k + cfg.LtfSwingMaxAgeBars, DateTime.MaxValue);
			}
			if (swings.Count > 400) swings.RemoveRange(0, swings.Count - 400);
		}

		private void ProcessLevels(IctBar b, List<IctLevel> sweptLows, List<IctLevel> sweptHighs)
		{
			foreach (IctLevel lv in levels)
			{
				if (!lv.Active || lv.CreatedIndex >= b.Index) continue;
				if (!lv.Taken)
				{
					bool taken = lv.IsHigh ? b.H > lv.Price : b.L < lv.Price;
					if (!taken) continue;
					lv.Taken = true;
					lv.TakenIndex = b.Index;
				}
				bool reclaimed = lv.IsHigh ? b.C < lv.Price : b.C > lv.Price;
				if (reclaimed)
				{
					lv.Swept = true;
					lv.EndT = b.T;
					if (lv.IsHigh) sweptHighs.Add(lv); else sweptLows.Add(lv);
				}
				else if (b.Index - lv.TakenIndex + 1 >= Math.Max(1, cfg.ReclaimBars))
				{
					lv.Broken = true;
					lv.EndT = b.T;
					sink.LevelChanged(lv);
				}
			}
		}

		#endregion

		#region Setups

		private bool DirAllowed(IctDir dir)
		{
			if (dir == IctDir.Long && !cfg.AllowLongs) return false;
			if (dir == IctDir.Short && !cfg.AllowShorts) return false;
			if (cfg.UseBias && Bias != dir) return false;
			return true;
		}

		private void TryArm(IctBar b, DateTime openEt, string sess, List<IctLevel> sweptLows, List<IctLevel> sweptHighs)
		{
			if (sess == null || !SessionEnabled(sess) || SessionTraded(sess)) return;
			if (Paused || TradesToday >= cfg.MaxTradesPerDay) return;
			if (Active != null && Active.Stage != IctStage.WaitingMss && Active.Stage != IctStage.WaitingZone) return;

			IctLevel low = Best(sweptLows), high = Best(sweptHighs);
			IctLevel pick = null;
			if (low != null && DirAllowed(IctDir.Long)) pick = low;
			if (high != null && DirAllowed(IctDir.Short) && (pick == null || Bias == IctDir.Short)) pick = high;
			if (pick == null) return;

			IctDir dir = pick.IsHigh ? IctDir.Short : IctDir.Long;

			// A deeper sweep in the same direction while waiting for the MSS: keep the setup, update it.
			if (Active != null && Active.Dir == dir && Active.Stage == IctStage.WaitingMss)
			{
				IctSetup cur = Active;
				cur.Level = pick;
				cur.SweepIndex = pick.TakenIndex;
				cur.SweepT = bars[pick.TakenIndex].T;
				pick.UsedForSetup = true;
				UpdateExtreme(cur, b);
				FindMssLevel(cur);
				Emit(string.Format("{0}: also swept {1} at {2}. MSS level now {3}.", sess, pick.Label, Fmt(pick.Price), Fmt(cur.MssLevel)));
				sink.SetupChanged(cur);
				Advance(cur, b);
				return;
			}
			if (Active != null)
				EndSetup(Active, "replaced by a newer sweep", b);

			IctSetup s = new IctSetup
			{
				Id = nextId++, Dir = dir, Session = sess, TradingDay = TradingDay, Stage = IctStage.WaitingMss,
				Level = pick, SweepIndex = pick.TakenIndex, SweepT = bars[pick.TakenIndex].T
			};
			pick.UsedForSetup = true;

			UpdateExtreme(s, b);

			if (!FindMssLevel(s))
			{
				Emit(string.Format("{0}: sweep of {1} ignored, no swing found for the market structure shift.", sess, pick.Label));
				return;
			}

			Active = s;
			Emit(string.Format("{0}: {1} sweep of {2} at {3}. Waiting for MSS: a close {4} {5}.",
				sess, dir == IctDir.Long ? "Sell-side" : "Buy-side", pick.Label, Fmt(pick.Price),
				dir == IctDir.Long ? "above" : "below", Fmt(s.MssLevel)));
			sink.SetupChanged(s);
			Advance(s, b);
		}

		/// <summary>Sweep extreme = lowest low (long) / highest high (short) since the level was taken.</summary>
		private void UpdateExtreme(IctSetup s, IctBar b)
		{
			int from = Math.Min(s.SweepIndex, s.Extreme != 0 ? s.ExtremeIndex : s.SweepIndex);
			s.ExtremeIndex = from;
			for (int i = from; i <= b.Index; i++)
			{
				if (s.IsLong ? bars[i].L <= bars[s.ExtremeIndex].L : bars[i].H >= bars[s.ExtremeIndex].H)
					s.ExtremeIndex = i;
			}
			s.Extreme = s.IsLong ? bars[s.ExtremeIndex].L : bars[s.ExtremeIndex].H;
			s.ExtremeT = bars[s.ExtremeIndex].T;
		}

		private IctLevel Best(List<IctLevel> list)
		{
			IctLevel best = null;
			foreach (IctLevel lv in list)
			{
				if (best == null || LevelRank(lv) > LevelRank(best)
					|| (LevelRank(lv) == LevelRank(best) && (lv.IsHigh ? lv.Price > best.Price : lv.Price < best.Price)))
					best = lv;
			}
			return best;
		}

		/// <summary>MSS level = the most recent 5m swing that formed before the sweep extreme.</summary>
		private bool FindMssLevel(IctSetup s)
		{
			bool wantHigh = s.IsLong;
			int oldest = Math.Max(0, s.ExtremeIndex - cfg.MssLookbackBars);
			for (int i = swings.Count - 1; i >= 0; i--)
			{
				Swing sw = swings[i];
				if (sw.IsHigh != wantHigh || sw.Index >= s.ExtremeIndex) continue;
				if (sw.Index < oldest) break;
				s.MssLevel = sw.Price;
				s.MssSwingIndex = sw.Index;
				s.MssSwingT = sw.T;
				return true;
			}
			// Fallback: the extreme of the 10 candles before the sweep.
			int from = Math.Max(0, s.ExtremeIndex - 10);
			if (from >= s.ExtremeIndex) return false;
			int best = from;
			for (int i = from; i < s.ExtremeIndex; i++)
			{
				if (wantHigh ? bars[i].H >= bars[best].H : bars[i].L <= bars[best].L) best = i;
			}
			s.MssLevel = wantHigh ? bars[best].H : bars[best].L;
			s.MssSwingIndex = best;
			s.MssSwingT = bars[best].T;
			return true;
		}

		private void ManageActive(IctBar b, DateTime openEt)
		{
			IctSetup s = Active;
			bool inSession = TradeSessionAt(openEt) == s.Session && TradingDayOf(openEt) == s.TradingDay;

			if (s.Stage == IctStage.WaitingMss || s.Stage == IctStage.WaitingZone)
			{
				if (!inSession) { EndSetup(s, "session ended before entry", b); return; }
				if (s.Stage == IctStage.WaitingMss)
				{
					// The sweep can extend lower (long) / higher (short) before the shift.
					if (s.IsLong ? b.L < s.Extreme : b.H > s.Extreme)
					{
						s.Extreme = s.IsLong ? b.L : b.H;
						s.ExtremeIndex = b.Index;
						s.ExtremeT = b.T;
						if (Math.Abs(s.Level.Price - s.Extreme) > cfg.StopPoints)
						{
							EndSetup(s, "sweep ran too far (more than the stop size) beyond the level", b);
							return;
						}
						FindMssLevel(s);
						sink.SetupChanged(s);
					}
				}
				Advance(s, b);
				return;
			}

			if (s.Stage == IctStage.OrderWorking && !s.CancelRequested)
			{
				string reason = null;
				if (!inSession) reason = "session ended before fill";
				else if (s.IsLong ? b.H >= s.Target : b.L <= s.Target) reason = "price reached the target without filling the entry";
				else if (s.IsLong ? b.C < s.Stop : b.C > s.Stop) reason = "price closed beyond the stop before fill";
				else if (b.Index - s.PlacedIndex >= cfg.MaxBarsToFill) reason = string.Format("not filled within {0} candles", cfg.MaxBarsToFill);
				if (reason != null)
				{
					s.CancelRequested = true;
					s.CancelReason = reason;
					Emit(string.Format("{0}: cancelling entry order, {1}.", s.Session, reason));
					sink.CancelOrder(s);   // the strategy calls NotifyOrderGone when it is cancelled
					return;
				}
			}
		}

		private void Advance(IctSetup s, IctBar b)
		{
			if (s.Stage == IctStage.WaitingMss)
			{
				bool closedBeyond = s.IsLong ? b.C > s.MssLevel : b.C < s.MssLevel;
				if (closedBeyond)
				{
					double range = b.H - b.L;
					double body = Math.Abs(b.C - b.O);
					bool rightColor = s.IsLong ? b.C > b.O : b.C < b.O;
					if (rightColor && (cfg.MssMinBodyPct <= 0 || (range > 0 && body / range * 100.0 >= cfg.MssMinBodyPct)))
					{
						s.MssIndex = b.Index;
						s.MssT = b.T;
						s.Stage = IctStage.WaitingZone;
						Emit(string.Format("{0}: market structure shift {1} at {2}. Looking for {3}.", s.Session,
							s.IsLong ? "up" : "down", Fmt(s.MssLevel),
							cfg.EntryModel == IctEntryModel.BreakerOnly ? "a breaker block" : "a fair value gap"));
						sink.SetupChanged(s);
					}
				}
				else if (b.Index - s.SweepIndex >= cfg.MaxBarsSweepToMss)
				{
					EndSetup(s, string.Format("no MSS within {0} candles of the sweep", cfg.MaxBarsSweepToMss), b);
					return;
				}
			}

			if (s.Stage != IctStage.WaitingZone) return;

			if (s.IsLong ? b.C < s.Extreme : b.C > s.Extreme)
			{
				EndSetup(s, "price closed back beyond the sweep extreme", b);
				return;
			}

			IctZone zone = null;
			if (cfg.EntryModel != IctEntryModel.BreakerOnly)
				zone = FindFvg(s, b);
			bool waitedEnough = b.Index - s.MssIndex >= cfg.FvgWaitBars;
			if (zone == null && cfg.EntryModel != IctEntryModel.FvgOnly && (waitedEnough || cfg.EntryModel == IctEntryModel.BreakerOnly))
				zone = FindBreaker(s, b);
			if (zone == null)
			{
				if (waitedEnough)
					EndSetup(s, cfg.EntryModel == IctEntryModel.FvgOnly ? "no fair value gap after the MSS" : "no fair value gap or breaker block after the MSS", b);
				return;
			}
			PlanOrder(s, zone, b);
		}

		private double EntryPrice(IctSetup s, IctZone z)
		{
			if (cfg.EntryLevel == IctEntryLevel.ZoneMiddle) return Round((z.Top + z.Bottom) / 2.0);
			return Round(s.IsLong ? z.Top : z.Bottom);
		}

		private bool Mitigated(IctSetup s, int fromIndex, double entry, IctBar b)
		{
			for (int j = fromIndex; j <= b.Index; j++)
			{
				if (s.IsLong ? bars[j].L <= entry : bars[j].H >= entry) return true;
			}
			return false;
		}

		private IctZone FindFvg(IctSetup s, IctBar b)
		{
			double minGap = cfg.MinFvgTicks * cfg.TickSize - 1e-9;
			for (int i = b.Index; i >= s.ExtremeIndex + 2; i--)
			{
				IctBar a = bars[i - 2], c = bars[i];
				double top, bottom;
				if (s.IsLong) { bottom = a.H; top = c.L; }
				else { top = a.L; bottom = c.H; }
				if (top - bottom < minGap) continue;
				IctZone z = new IctZone { Kind = "FVG", Top = top, Bottom = bottom, T = bars[i - 1].T, Index = i - 1 };
				double entry = EntryPrice(s, z);
				if (i + 1 <= b.Index && Mitigated(s, i + 1, entry, b)) continue;
				return z;
			}
			return null;
		}

		private IctZone FindBreaker(IctSetup s, IctBar b)
		{
			int last = s.MssSwingIndex, first = Math.Max(0, s.MssSwingIndex - 4);
			for (int j = last; j >= first; j--)
			{
				IctBar k = bars[j];
				bool candidate = s.IsLong ? k.C > k.O : k.C < k.O;   // last up-close (long) / down-close (short) candle
				if (!candidate) continue;
				IctZone z = new IctZone { Kind = "Breaker", Top = k.H, Bottom = k.L, T = k.T, Index = j };
				if (s.IsLong ? z.Bottom <= s.Extreme : z.Top >= s.Extreme) return null;
				double entry = EntryPrice(s, z);
				if (s.IsLong ? entry >= b.C : entry <= b.C) return null;
				if (Mitigated(s, s.MssIndex + 1, entry, b)) return null;
				return z;
			}
			return null;
		}

		private void PlanOrder(IctSetup s, IctZone z, IctBar b)
		{
			int d = s.IsLong ? 1 : -1;
			double entry = EntryPrice(s, z);
			double tick = cfg.TickSize;

			double fixedStop = Round(entry - d * cfg.StopPoints);
			RangeTracker r = TrackerFor(s.Session);
			double sessExtreme = s.IsLong ? Math.Min(r.Lo, s.Extreme) : Math.Max(r.Hi, s.Extreme);
			double sessStop = Round(sessExtreme - d * cfg.StopBufferTicks * tick);
			bool sessValid = s.IsLong ? sessStop < entry : sessStop > entry;

			double stop; string why;
			if (cfg.StopMode == IctStopMode.FixedPointsOnly || !sessValid)
			{ stop = fixedStop; why = cfg.StopPoints + " points"; }
			else if (cfg.StopMode == IctStopMode.SessionHighLowOnly)
			{ stop = sessStop; why = "session " + (s.IsLong ? "low" : "high"); }
			else
			{
				bool sessCloser = Math.Abs(entry - sessStop) < Math.Abs(entry - fixedStop);
				stop = sessCloser ? sessStop : fixedStop;
				why = sessCloser ? "session " + (s.IsLong ? "low" : "high") + " (smaller loss)" : cfg.StopPoints + " points (smaller loss)";
			}
			if (Math.Abs(entry - stop) < cfg.MinStopTicks * tick - 1e-9)
			{
				stop = Round(entry - d * cfg.MinStopTicks * tick);
				why = "minimum stop " + cfg.MinStopTicks + " ticks";
			}
			double target = Round(entry + d * cfg.TargetPoints);

			// Already ran to the target since the MSS: the move is gone.
			for (int j = s.MssIndex; j <= b.Index; j++)
			{
				if (s.IsLong ? bars[j].H >= target : bars[j].L <= target)
				{
					EndSetup(s, "price already reached the target level", b);
					return;
				}
			}

			if (cfg.RequireRoomToDraw)
			{
				IctLevel draw = DrawOnLiquidity(s.Dir, entry);
				if (draw != null && Math.Abs(draw.Price - entry) < cfg.TargetPoints)
				{
					EndSetup(s, string.Format("liquidity target {0} ({1}) is closer than the profit target", Fmt(draw.Price), draw.Label), b);
					return;
				}
			}

			s.Zone = z;
			s.Entry = entry;
			s.Stop = stop;
			s.Target = target;
			s.StopReason = why;
			s.Stage = IctStage.OrderWorking;
			s.PlacedIndex = b.Index;
			s.PlacedT = b.T;
			Emit(string.Format("{0}: {1} limit at {2} in {3} {4}-{5}. Stop {6} ({7}), target {8}.", s.Session,
				s.IsLong ? "BUY" : "SELL", Fmt(entry), z.Kind, Fmt(z.Bottom), Fmt(z.Top), Fmt(stop), why, Fmt(target)));
			sink.SetupChanged(s);
			sink.PlaceOrder(s);   // must be the last call: the strategy may report back synchronously
		}

		private void EndSetup(IctSetup s, string reason, IctBar b)
		{
			s.Stage = IctStage.Done;
			s.Result = reason;
			s.EndT = b != null ? b.T : LastT;
			if (Active == s) Active = null;
			Emit(string.Format("{0}: setup ended, {1}.", s.Session, reason));
			sink.SetupChanged(s);
		}

		#endregion

		#region Order feedback from the strategy

		public void NotifyFilled(double price, DateTime t)
		{
			IctSetup s = Active;
			if (s == null || s.Stage == IctStage.InTrade || s.Stage == IctStage.Done) return;
			s.Stage = IctStage.InTrade;
			s.FillPrice = price;
			s.FillT = t;
			TradesToday++;
			if (s.Session == "Asia") AsiaTraded = true; else NyTraded = true;
			Emit(string.Format("{0}: {1} filled at {2}. Trade {3} of {4} today.", s.Session, s.IsLong ? "LONG" : "SHORT",
				Fmt(price), TradesToday, cfg.MaxTradesPerDay));
			sink.SetupChanged(s);
		}

		public void NotifyOrderGone(string reason)
		{
			IctSetup s = Active;
			if (s == null || s.Stage != IctStage.OrderWorking) return;
			s.Stage = IctStage.Done;
			s.Result = s.CancelRequested ? "cancelled: " + s.CancelReason : reason;
			s.EndT = LastT;
			Active = null;
			sink.SetupChanged(s);
		}

		public void NotifyFlat(double pnl, double exitPrice, DateTime t)
		{
			IctSetup s = Active;
			if (s == null || s.Stage != IctStage.InTrade) return;
			s.Stage = IctStage.Done;
			s.Pnl = pnl;
			s.ExitPrice = exitPrice;
			s.EndT = t;
			string how = s.IsLong
				? (exitPrice >= s.Target - cfg.TickSize / 2 ? "target" : exitPrice <= s.Stop + cfg.TickSize / 2 ? "stop" : "exit")
				: (exitPrice <= s.Target + cfg.TickSize / 2 ? "target" : exitPrice >= s.Stop - cfg.TickSize / 2 ? "stop" : "exit");
			s.Result = string.Format("{0} {1}", how.ToUpperInvariant(), Money(pnl));
			Active = null;
			Emit(string.Format("{0}: trade closed at {1} ({2}).", s.Session, Fmt(exitPrice), s.Result));
			sink.SetupChanged(s);
		}

		/// <summary>The user dragged a line on the chart: keep the setup in step with the live orders.</summary>
		public void UpdatePrices(double entry, double stop, double target)
		{
			if (Active == null) return;
			Active.Entry = entry;
			Active.Stop = stop;
			Active.Target = target;
			sink.SetupChanged(Active);
		}

		public static string Money(double v)
		{
			string s = Math.Abs(v).ToString("#,0", CultureInfo.InvariantCulture);
			return (v < 0 ? "-$" : "+$") + s;
		}

		#endregion
	}
}
