#region Using declarations
using System;
using System.Windows;
using System.Windows.Controls;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>Owns the settings and the running engine, so copying continues when the window is closed.</summary>
	public static class CopyTraderHost
	{
		private static CopierSettings settings;
		private static CopyEngine engine;
		private static TelegramNotifier telegram;

		public static event Action<string> LogMessage;

		public static CopierSettings Settings
		{
			get
			{
				if (settings == null)
					settings = SettingsStore.Load();
				return settings;
			}
		}

		/// <summary>Telegram alerts; lives as long as NinjaTrader so alerts also work after Stop.</summary>
		public static TelegramNotifier Telegram
		{
			get
			{
				if (telegram == null)
				{
					telegram = new TelegramNotifier(Settings);
					telegram.Info += RaiseLog;
				}
				return telegram;
			}
		}

		/// <summary>Called when NinjaTrader closes or recompiles.</summary>
		public static void Shutdown()
		{
			Stop();
			if (telegram != null)
			{
				telegram.Shutdown();
				telegram.Info -= RaiseLog;
				telegram = null;
			}
		}

		public static bool IsRunning { get { return engine != null && engine.IsRunning; } }

		public static CopyEngine Engine { get { return engine; } }

		public static string Start()
		{
			if (IsRunning)
				return null;
			Save();
			CopyEngine newEngine = new CopyEngine(Settings, Telegram);
			newEngine.LogMessage += RaiseLog;
			string error = newEngine.Start();
			if (error != null)
			{
				newEngine.LogMessage -= RaiseLog;
				return error;
			}
			engine = newEngine;
			return null;
		}

		public static void Stop()
		{
			if (engine == null)
				return;
			engine.Stop();
			engine.LogMessage -= RaiseLog;
			engine = null;
			Save();
		}

		public static void Save()
		{
			try
			{
				SettingsStore.Save(Settings);
			}
			catch (Exception ex)
			{
				RaiseLog("Could not save settings: " + ex.Message);
			}
		}

		public static void RaiseLog(string message)
		{
			NinjaTrader.Code.Output.Process("[PropCopyTrader] " + message, PrintTo.OutputTab1);
			Action<string> handler = LogMessage;
			if (handler != null)
				handler(message);
		}
	}

	/// <summary>Adds "Prop Copy Trader" to the Control Center's New menu.</summary>
	public class PropCopyTraderAddOn : AddOnBase
	{
		private NTMenuItem	menuItem;
		private NTMenuItem	newMenu;
		private bool		active;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Name		= "PropCopyTrader";
				Description	= "Copies trades from a leader account to prop firm follower accounts with per-account risk rules.";
			}
			else if (State == State.Active)
			{
				active = true;
			}
			else if (State == State.Terminated)
			{
				// NinjaTrader also creates short-lived instances (for example while compiling): only the live one stops the engine.
				if (active)
					CopyTraderHost.Shutdown();
			}
		}

		protected override void OnWindowCreated(Window window)
		{
			ControlCenter controlCenter = window as ControlCenter;
			if (controlCenter == null)
				return;

			newMenu = controlCenter.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
			if (newMenu == null)
				return;

			menuItem = new NTMenuItem
			{
				Header	= "Prop Copy Trader",
				Style	= Application.Current.TryFindResource("MainMenuItem") as Style
			};
			newMenu.Items.Add(menuItem);
			menuItem.Click += OnMenuItemClick;
		}

		protected override void OnWindowDestroyed(Window window)
		{
			if (menuItem != null && window is ControlCenter)
			{
				if (newMenu != null && newMenu.Items.Contains(menuItem))
					newMenu.Items.Remove(menuItem);
				menuItem.Click -= OnMenuItemClick;
				menuItem = null;
				newMenu = null;
			}
		}

		private void OnMenuItemClick(object sender, RoutedEventArgs e)
		{
			Core.Globals.RandomDispatcher.BeginInvoke(new Action(() => new CopyTraderWindow().Show()));
		}
	}
}
