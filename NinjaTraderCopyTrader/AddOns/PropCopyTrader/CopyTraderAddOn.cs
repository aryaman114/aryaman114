// Prop Copy Trader for NinjaTrader 8 - adds "Prop Copy Trader" to Control Center > New.

#region Using declarations
using System;
using System.Windows;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public class PropCopyTraderAddOn : AddOnBase
	{
		private NTMenuItem newMenu;
		private NTMenuItem menuItem;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Name = "Prop Copy Trader";
				Description = "Copies orders from one leader account to any number of follower (prop firm) accounts.";
			}
		}

		protected override void OnWindowCreated(Window window)
		{
			ControlCenter cc = window as ControlCenter;
			if (cc == null)
				return;

			newMenu = cc.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
			if (newMenu == null)
				return;

			menuItem = new NTMenuItem
			{
				Header = "Prop Copy Trader",
				Icon = CopyTraderIcon.CreateMenuImage(),
				Style = Application.Current.TryFindResource("MainMenuItem") as Style
			};
			menuItem.Click += OnMenuItemClick;
			newMenu.Items.Add(menuItem);
		}

		protected override void OnWindowDestroyed(Window window)
		{
			if (menuItem != null && window is ControlCenter)
			{
				if (newMenu != null && newMenu.Items.Contains(menuItem))
					newMenu.Items.Remove(menuItem);
				menuItem.Click -= OnMenuItemClick;
				menuItem = null;
			}
		}

		private void OnMenuItemClick(object sender, RoutedEventArgs e)
		{
			// Each NinjaTrader window gets its own UI thread.
			NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() => new CopyTraderWindow().Show()));
		}
	}
}
