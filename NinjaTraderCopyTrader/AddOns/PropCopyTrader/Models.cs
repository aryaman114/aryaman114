#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Xml.Serialization;
#endregion

// Prop Copy Trader - settings and data models.
// Written in C# 5 syntax on purpose so it compiles with every NinjaTrader 8 release.
namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>How trades are copied from the leader account.</summary>
	public enum CopyMode
	{
		/// <summary>Followers mirror the leader's net position with market orders whenever the leader gets a fill.</summary>
		Executions,
		/// <summary>Leader orders (market, limit, stop, OCO brackets) are mirrored, including price changes and cancels.</summary>
		Orders
	}

	/// <summary>How a prop-firm trailing drawdown is tracked for a follower account.</summary>
	public enum TrailingMode
	{
		None,
		/// <summary>High-water mark follows equity in real time (includes open profit).</summary>
		Intraday,
		/// <summary>High-water mark only moves up with the equity seen at the end of each trading day.</summary>
		EndOfDay
	}

	public abstract class NotifyBase : INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler PropertyChanged;

		protected bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
		{
			if (EqualityComparer<T>.Default.Equals(field, value))
				return false;
			field = value;
			OnPropertyChanged(propertyName);
			return true;
		}

		protected void OnPropertyChanged(string propertyName)
		{
			PropertyChangedEventHandler handler = PropertyChanged;
			if (handler != null)
				handler(this, new PropertyChangedEventArgs(propertyName));
		}
	}

	/// <summary>One follower account and its prop-firm risk rules.</summary>
	public class FollowerConfig : NotifyBase
	{
		private bool			enabled				= true;
		private string			accountName			= string.Empty;
		private double			ratio				= 1.0;
		private bool			invert;
		private int				maxContracts;
		private string			symbolMap			= string.Empty;
		private double			dailyLossLimit;
		private double			dailyProfitTarget;
		private TrailingMode	trailingMode		= TrailingMode.None;
		private double			trailingDrawdown;
		private double			drawdownLockLevel;
		private double			safetyBuffer;
		private int				stopLossTicks;
		private int				takeProfitTicks;
		private double			highWaterMark;
		private double			lastEquity;
		private string			lastEquityDay		= string.Empty;
		private bool			halted;
		private bool			haltIsDaily;
		private string			haltReason			= string.Empty;
		private string			haltDay				= string.Empty;

		// Display-only values, refreshed by the window from the engine.
		private string			displayStatus		= "Stopped";
		private string			displayPosition		= string.Empty;
		private double			displayEquity;
		private double			displayDayPnl;
		private double			displayFloor;

		#region Settings
		/// <summary>Copy to this account at all.</summary>
		public bool Enabled { get { return enabled; } set { SetField(ref enabled, value); } }

		/// <summary>NinjaTrader account name, e.g. "APEX-12345-01" or "Sim101".</summary>
		public string AccountName { get { return accountName; } set { SetField(ref accountName, value ?? string.Empty); } }

		/// <summary>Quantity multiplier. 1 = same size, 0.5 = half, 10 = ten times (e.g. NQ to MNQ).</summary>
		public double Ratio { get { return ratio; } set { SetField(ref ratio, value < 0 ? 0 : value); } }

		/// <summary>Take the opposite side of the leader (always copied by position).</summary>
		public bool Invert { get { return invert; } set { SetField(ref invert, value); } }

		/// <summary>Largest position (contracts) allowed on this account. 0 = no cap.</summary>
		public int MaxContracts { get { return maxContracts; } set { SetField(ref maxContracts, value < 0 ? 0 : value); } }

		/// <summary>Symbol substitutions, e.g. "NQ=MNQ; ES=MES". Empty = trade the leader's instrument.</summary>
		public string SymbolMap { get { return symbolMap; } set { SetField(ref symbolMap, value ?? string.Empty); } }

		/// <summary>Flatten and stop for the day once the day's P&amp;L reaches -limit. 0 = off.</summary>
		public double DailyLossLimit { get { return dailyLossLimit; } set { SetField(ref dailyLossLimit, Math.Abs(value)); } }

		/// <summary>Flatten and stop for the day once the day's P&amp;L reaches +target. 0 = off.</summary>
		public double DailyProfitTarget { get { return dailyProfitTarget; } set { SetField(ref dailyProfitTarget, Math.Abs(value)); } }

		public TrailingMode TrailingMode { get { return trailingMode; } set { SetField(ref trailingMode, value); } }

		/// <summary>Trailing drawdown amount in account currency, e.g. 2500.</summary>
		public double TrailingDrawdown { get { return trailingDrawdown; } set { SetField(ref trailingDrawdown, Math.Abs(value)); } }

		/// <summary>Liquidation floor never trails above this balance (e.g. start balance + 100). 0 = keeps trailing.</summary>
		public double DrawdownLockLevel { get { return drawdownLockLevel; } set { SetField(ref drawdownLockLevel, Math.Abs(value)); } }

		/// <summary>Act this many dollars before a limit is actually hit.</summary>
		public double SafetyBuffer { get { return safetyBuffer; } set { SetField(ref safetyBuffer, Math.Abs(value)); } }

		/// <summary>Protective stop this many ticks from the follower's average entry price. 0 = none. Executions mode only.</summary>
		public int StopLossTicks { get { return stopLossTicks; } set { SetField(ref stopLossTicks, Math.Max(0, value)); } }

		/// <summary>Profit target this many ticks from the follower's average entry price. 0 = none. Executions mode only.</summary>
		public int TakeProfitTicks { get { return takeProfitTicks; } set { SetField(ref takeProfitTicks, Math.Max(0, value)); } }
		#endregion

		#region Persisted risk state
		/// <summary>Highest equity seen (drives the trailing drawdown). Editable so it can match the prop firm dashboard.</summary>
		public double HighWaterMark { get { return highWaterMark; } set { SetField(ref highWaterMark, value); } }

		public double LastEquity { get { return lastEquity; } set { SetField(ref lastEquity, value); } }

		public string LastEquityDay { get { return lastEquityDay; } set { SetField(ref lastEquityDay, value ?? string.Empty); } }

		public bool Halted { get { return halted; } set { SetField(ref halted, value); } }

		/// <summary>True when the halt clears by itself on the next trading day (daily loss, profit target, flatten time).</summary>
		public bool HaltIsDaily { get { return haltIsDaily; } set { SetField(ref haltIsDaily, value); } }

		public string HaltReason { get { return haltReason; } set { SetField(ref haltReason, value ?? string.Empty); } }

		public string HaltDay { get { return haltDay; } set { SetField(ref haltDay, value ?? string.Empty); } }
		#endregion

		#region Display only
		[XmlIgnore] public string DisplayStatus { get { return displayStatus; } set { SetField(ref displayStatus, value); } }
		[XmlIgnore] public string DisplayPosition { get { return displayPosition; } set { SetField(ref displayPosition, value); } }
		[XmlIgnore] public double DisplayEquity { get { return displayEquity; } set { SetField(ref displayEquity, value); } }
		[XmlIgnore] public double DisplayDayPnl { get { return displayDayPnl; } set { SetField(ref displayDayPnl, value); } }
		[XmlIgnore] public double DisplayFloor { get { return displayFloor; } set { SetField(ref displayFloor, value); } }
		#endregion

		/// <summary>
		/// Copies sizing and risk rules from another follower. Account name, enabled state, high-water
		/// mark and halt state belong to each account and are not copied.
		/// </summary>
		public void CopyRulesFrom(FollowerConfig source)
		{
			if (source == null || ReferenceEquals(source, this))
				return;
			Ratio				= source.Ratio;
			Invert				= source.Invert;
			MaxContracts		= source.MaxContracts;
			SymbolMap			= source.SymbolMap;
			DailyLossLimit		= source.DailyLossLimit;
			DailyProfitTarget	= source.DailyProfitTarget;
			TrailingMode		= source.TrailingMode;
			TrailingDrawdown	= source.TrailingDrawdown;
			DrawdownLockLevel	= source.DrawdownLockLevel;
			SafetyBuffer		= source.SafetyBuffer;
			StopLossTicks		= source.StopLossTicks;
			TakeProfitTicks		= source.TakeProfitTicks;
		}

		public void ClearHalt()
		{
			Halted		= false;
			HaltIsDaily	= false;
			HaltReason	= string.Empty;
			HaltDay		= string.Empty;
		}

		/// <summary>Parses SymbolMap ("NQ=MNQ; ES=MES") into master-name pairs.</summary>
		public Dictionary<string, string> ParseSymbolMap()
		{
			Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (string.IsNullOrWhiteSpace(symbolMap))
				return map;

			foreach (string pair in symbolMap.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string[] parts = pair.Split(new[] { '=', '>' }, StringSplitOptions.RemoveEmptyEntries);
				if (parts.Length != 2)
					continue;
				string from	= parts[0].Trim();
				string to	= parts[1].Trim();
				if (from.Length > 0 && to.Length > 0)
					map[from] = to;
			}
			return map;
		}
	}

	/// <summary>All copier settings. Saved as XML in Documents\NinjaTrader 8\PropCopyTrader\settings.xml.</summary>
	public class CopierSettings : NotifyBase
	{
		private string	leaderAccountName	= string.Empty;
		private CopyMode mode				= CopyMode.Executions;
		private bool	autoSync			= true;
		private int		syncGraceSeconds	= 5;
		private bool	syncOnStart;
		private string	autoFlattenTime		= string.Empty;
		private string	sessionResetTime	= "17:00";
		private int		leaderDisconnectSeconds = 10;
		private ObservableCollection<FollowerConfig> followers = new ObservableCollection<FollowerConfig>();

		public string LeaderAccountName { get { return leaderAccountName; } set { SetField(ref leaderAccountName, value ?? string.Empty); } }

		public CopyMode Mode { get { return mode; } set { SetField(ref mode, value); } }

		/// <summary>Fix follower positions automatically when they stay out of line with the leader.</summary>
		public bool AutoSync { get { return autoSync; } set { SetField(ref autoSync, value); } }

		/// <summary>How long a mismatch must last before AutoSync acts.</summary>
		public int SyncGraceSeconds { get { return syncGraceSeconds; } set { SetField(ref syncGraceSeconds, Math.Max(1, value)); } }

		/// <summary>On Start, bring followers straight into line with the leader's open positions.</summary>
		public bool SyncOnStart { get { return syncOnStart; } set { SetField(ref syncOnStart, value); } }

		/// <summary>Local time "HH:mm" at which all followers are flattened and paused until the next session. Empty = off.</summary>
		public string AutoFlattenTime { get { return autoFlattenTime; } set { SetField(ref autoFlattenTime, (value ?? string.Empty).Trim()); } }

		/// <summary>Local time "HH:mm" at which a new trading day starts (CME futures: 17:00 Central).</summary>
		public string SessionResetTime { get { return sessionResetTime; } set { SetField(ref sessionResetTime, (value ?? string.Empty).Trim()); } }

		/// <summary>
		/// If the leader account stays disconnected this long, followers' copied positions are closed and
		/// they sit out until the leader is flat again. 0 = off.
		/// </summary>
		public int LeaderDisconnectSeconds { get { return leaderDisconnectSeconds; } set { SetField(ref leaderDisconnectSeconds, Math.Max(0, value)); } }

		public ObservableCollection<FollowerConfig> Followers
		{
			get { return followers; }
			set { SetField(ref followers, value ?? new ObservableCollection<FollowerConfig>()); }
		}

		/// <summary>Parses "HH:mm"; returns null when empty or invalid.</summary>
		public static TimeSpan? ParseTime(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
				return null;
			TimeSpan ts;
			if (TimeSpan.TryParse(text.Trim(), out ts) && ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1))
				return ts;
			return null;
		}

		/// <summary>The trading day a moment belongs to: after the session reset it is already the next day.</summary>
		public string GetTradingDay(DateTime localNow)
		{
			TimeSpan? reset = ParseTime(sessionResetTime);
			DateTime day = localNow.Date;
			if (reset.HasValue && reset.Value > TimeSpan.Zero && localNow.TimeOfDay >= reset.Value)
				day = day.AddDays(1);
			return day.ToString("yyyy-MM-dd");
		}
	}
}
