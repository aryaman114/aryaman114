#region Using declarations
using System;
using System.IO;
using System.Text;
using System.Xml.Serialization;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>Loads and saves settings, and writes a daily log file, under Documents\NinjaTrader 8\PropCopyTrader.</summary>
	public static class SettingsStore
	{
		private static readonly object fileLock = new object();

		public static string Folder
		{
			get
			{
				string folder = Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "PropCopyTrader");
				if (!Directory.Exists(folder))
					Directory.CreateDirectory(folder);
				return folder;
			}
		}

		private static string SettingsPath { get { return Path.Combine(Folder, "settings.xml"); } }

		public static CopierSettings Load()
		{
			lock (fileLock)
			{
				try
				{
					if (File.Exists(SettingsPath))
					{
						XmlSerializer serializer = new XmlSerializer(typeof(CopierSettings));
						using (StreamReader reader = new StreamReader(SettingsPath, Encoding.UTF8))
						{
							CopierSettings loaded = serializer.Deserialize(reader) as CopierSettings;
							if (loaded != null)
								return loaded;
						}
					}
				}
				catch (Exception ex)
				{
					WriteLog("Could not read settings, starting with defaults: " + ex.Message);
				}
				return new CopierSettings();
			}
		}

		public static void Save(CopierSettings settings)
		{
			if (settings == null)
				return;
			lock (fileLock)
			{
				// Write to a temp file first so a crash mid-write never corrupts the saved settings.
				string temp = SettingsPath + ".tmp";
				XmlSerializer serializer = new XmlSerializer(typeof(CopierSettings));
				using (StreamWriter writer = new StreamWriter(temp, false, Encoding.UTF8))
					serializer.Serialize(writer, settings);
				if (File.Exists(SettingsPath))
					File.Replace(temp, SettingsPath, null);
				else
					File.Move(temp, SettingsPath);
			}
		}

		/// <summary>Appends one line to today's log file. Never throws.</summary>
		public static void WriteLog(string line)
		{
			try
			{
				lock (fileLock)
				{
					string path = Path.Combine(Folder, "log-" + DateTime.Now.ToString("yyyyMMdd") + ".txt");
					File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + Environment.NewLine, Encoding.UTF8);
				}
			}
			catch
			{
				// Logging must never break trading.
			}
		}
	}
}
