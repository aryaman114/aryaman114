// Prop Copy Trader for NinjaTrader 8
// Settings model: one leader account, any number of follower accounts (default 10 slots).

#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Xml.Serialization;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public abstract class ObservableObject : INotifyPropertyChanged
	{
		public event PropertyChangedEventHandler PropertyChanged;

		protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
		{
			if (EqualityComparer<T>.Default.Equals(field, value))
				return false;
			field = value;
			PropertyChangedEventHandler handler = PropertyChanged;
			if (handler != null)
				handler(this, new PropertyChangedEventArgs(name));
			return true;
		}
	}

	/// <summary>One follower (copy-to) account and its risk rules.</summary>
	public class FollowerConfig : ObservableObject
	{
		private bool enabled;
		private string accountName = string.Empty;
		private double ratio = 1.0;
		private int maxQty;
		private double dailyLossLimit;
		private double dailyProfitTarget;
		private double equityFloor;
		private string symbolMap = string.Empty;
		private string status = "Idle";
		private string positionText = string.Empty;
		private string pnlText = string.Empty;
		private double dayPnl;
		private bool hasPnl;

		/// <summary>Copy to this account.</summary>
		public bool Enabled { get { return enabled; } set { Set(ref enabled, value); } }

		/// <summary>NinjaTrader account name, e.g. APEX-12345-01 or a Rithmic/Tradovate account id.</summary>
		public string AccountName { get { return accountName; } set { Set(ref accountName, value ?? string.Empty); } }

		/// <summary>Follower quantity = leader quantity x Ratio (rounded). 1 = same size, 2 = double, 10 = NQ->MNQ equivalent.</summary>
		public double Ratio { get { return ratio; } set { Set(ref ratio, value); } }

		/// <summary>Hard cap on contracts per order and on net position (0 = no cap). Match your prop firm's max contracts.</summary>
		public int MaxQty { get { return maxQty; } set { Set(ref maxQty, Math.Max(0, value)); } }

		/// <summary>Flatten and halt this follower when today's P&L (realized + unrealized) is at or below -value. 0 = off.</summary>
		public double DailyLossLimit { get { return dailyLossLimit; } set { Set(ref dailyLossLimit, Math.Abs(value)); } }

		/// <summary>Flatten and halt this follower when today's P&L reaches +value (consistency rules / lock in a pass). 0 = off.</summary>
		public double DailyProfitTarget { get { return dailyProfitTarget; } set { Set(ref dailyProfitTarget, Math.Abs(value)); } }

		/// <summary>Flatten and halt when account equity falls to or below this value (set it a buffer above your drawdown threshold). 0 = off.</summary>
		public double EquityFloor { get { return equityFloor; } set { Set(ref equityFloor, Math.Abs(value)); } }

		/// <summary>Root symbol remapping, e.g. "NQ=MNQ; ES=MES". Expiry month is kept.</summary>
		public string SymbolMap { get { return symbolMap; } set { Set(ref symbolMap, value ?? string.Empty); } }

		[XmlIgnore] public string Status { get { return status; } set { Set(ref status, value); } }
		[XmlIgnore] public string PositionText { get { return positionText; } set { Set(ref positionText, value); } }
		[XmlIgnore] public string PnlText { get { return pnlText; } set { Set(ref pnlText, value); } }
		[XmlIgnore] public double DayPnl { get { return dayPnl; } set { Set(ref dayPnl, value); } }
		[XmlIgnore] public bool HasPnl { get { return hasPnl; } set { Set(ref hasPnl, value); } }
	}

	public class CopyTraderSettings : ObservableObject
	{
		public const int DefaultFollowerSlots = 10;

		private string leaderAccountName = string.Empty;
		private bool autoSync;
		private int syncGraceSeconds = 5;
		private bool autoFlattenEnabled;
		private string autoFlattenTime = "15:55";
		private bool autoFlattenLeader;
		private bool telegramEnabled;
		private string telegramBotToken = string.Empty;
		private string telegramChatId = string.Empty;
		private bool alertOnHalt = true;
		private bool alertOnReject = true;
		private bool alertOnDisconnect = true;
		private bool alertOnEntry = true;
		private bool alertOnExit = true;
		private bool alertOnDrift = true;
		private bool alertOnKill = true;

		public string LeaderAccountName { get { return leaderAccountName; } set { Set(ref leaderAccountName, value ?? string.Empty); } }

		/// <summary>Automatically correct follower positions that drift from leader x ratio (with market orders) after SyncGraceSeconds.</summary>
		public bool AutoSync { get { return autoSync; } set { Set(ref autoSync, value); } }

		public int SyncGraceSeconds { get { return syncGraceSeconds; } set { Set(ref syncGraceSeconds, Math.Max(1, value)); } }

		/// <summary>Flatten followers (and stop copying new orders) at AutoFlattenTime, PC local time. Many prop firms require flat before the close.</summary>
		public bool AutoFlattenEnabled { get { return autoFlattenEnabled; } set { Set(ref autoFlattenEnabled, value); } }

		/// <summary>HH:mm in this PC's local time zone.</summary>
		public string AutoFlattenTime { get { return autoFlattenTime; } set { Set(ref autoFlattenTime, value ?? string.Empty); } }

		public bool AutoFlattenLeader { get { return autoFlattenLeader; } set { Set(ref autoFlattenLeader, value); } }

		/// <summary>Send a Telegram message when a follower account is halted by a risk rule.</summary>
		public bool TelegramEnabled { get { return telegramEnabled; } set { Set(ref telegramEnabled, value); } }

		/// <summary>Token from @BotFather, e.g. 123456789:AA... Stored in settings.xml in plain text.</summary>
		public string TelegramBotToken { get { return telegramBotToken; } set { Set(ref telegramBotToken, value ?? string.Empty); } }

		/// <summary>Your chat ID (a number; negative for groups).</summary>
		public string TelegramChatId { get { return telegramChatId; } set { Set(ref telegramChatId, value ?? string.Empty); } }

		/// <summary>Alert when a risk rule halts a follower.</summary>
		public bool AlertOnHalt { get { return alertOnHalt; } set { Set(ref alertOnHalt, value); } }

		/// <summary>Alert when a copied order, a sync order, or a leader order is rejected.</summary>
		public bool AlertOnReject { get { return alertOnReject; } set { Set(ref alertOnReject, value); } }

		/// <summary>Alert when the leader or a follower stays disconnected for 10+ seconds, and when it reconnects.</summary>
		public bool AlertOnDisconnect { get { return alertOnDisconnect; } set { Set(ref alertOnDisconnect, value); } }

		/// <summary>Alert when the leader enters a position, with its SL / TP levels and the followers' status.</summary>
		public bool AlertOnEntry { get { return alertOnEntry; } set { Set(ref alertOnEntry, value); } }

		/// <summary>Alert when the leader's stop loss, take profit or another exit fills.</summary>
		public bool AlertOnExit { get { return alertOnExit; } set { Set(ref alertOnExit, value); } }

		/// <summary>Alert when a follower stays out of line with leader x ratio, when sync orders are sent, and when it is resolved.</summary>
		public bool AlertOnDrift { get { return alertOnDrift; } set { Set(ref alertOnDrift, value); } }

		/// <summary>Alert when the kill switch is used, plus a follow-up check that everything is flat.</summary>
		public bool AlertOnKill { get { return alertOnKill; } set { Set(ref alertOnKill, value); } }

		public ObservableCollection<FollowerConfig> Followers { get; set; }

		public CopyTraderSettings()
		{
			Followers = new ObservableCollection<FollowerConfig>();
		}

		public bool TryGetAutoFlattenTime(out TimeSpan time)
		{
			return TimeSpan.TryParseExact((AutoFlattenTime ?? string.Empty).Trim(), new[] { @"h\:mm", @"hh\:mm" },
				CultureInfo.InvariantCulture, out time);
		}

		public static string Folder
		{
			get { return Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "PropCopyTrader"); }
		}

		public static string FilePath
		{
			get { return Path.Combine(Folder, "settings.xml"); }
		}

		public static CopyTraderSettings Load()
		{
			CopyTraderSettings settings = null;
			try
			{
				if (File.Exists(FilePath))
					using (FileStream stream = File.OpenRead(FilePath))
						settings = (CopyTraderSettings)new XmlSerializer(typeof(CopyTraderSettings)).Deserialize(stream);
			}
			catch (Exception)
			{
				settings = null; // fall back to defaults on a corrupt file
			}

			if (settings == null)
				settings = new CopyTraderSettings();

			// Always offer at least 10 follower slots.
			while (settings.Followers.Count < DefaultFollowerSlots)
				settings.Followers.Add(new FollowerConfig());

			return settings;
		}

		public void Save()
		{
			Directory.CreateDirectory(Folder);
			string tmp = FilePath + ".tmp";
			using (FileStream stream = File.Create(tmp))
				new XmlSerializer(typeof(CopyTraderSettings)).Serialize(stream, this);
			if (File.Exists(FilePath))
				File.Delete(FilePath);
			File.Move(tmp, FilePath);
		}
	}
}
