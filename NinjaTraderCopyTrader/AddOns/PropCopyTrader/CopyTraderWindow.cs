// Prop Copy Trader for NinjaTrader 8 - window (built in code, no XAML needed).

#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using NinjaTrader.Cbi;
using NinjaTrader.Gui.Tools;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public class CopyTraderWindow : NTWindow
	{
		private const int MaxLogLines = 1000;

		private readonly CopyTraderSettings settings;
		private readonly CopyTraderEngine engine = new CopyTraderEngine();
		private readonly ObservableCollection<string> accountNames = new ObservableCollection<string>();
		private readonly ObservableCollection<string> logLines = new ObservableCollection<string>();

		private ComboBox leaderCombo;
		private Button startButton;
		private TextBlock leaderStatus;
		private DataGrid grid;
		private readonly List<UIElement> lockWhileRunning = new List<UIElement>();

		public CopyTraderWindow()
		{
			Caption = "Prop Copy Trader";
			Width = 1250;
			Height = 720;
			try
			{
				Icon = CopyTraderIcon.CreateBitmap(64);
			}
			catch (Exception)
			{
				// cosmetic only: never let the icon stop the window from opening
			}

			settings = CopyTraderSettings.Load();
			RefreshAccounts();
			Content = BuildLayout();
			DataContext = settings;

			engine.Attach(settings);
			engine.LogMessage += line => Dispatcher.InvokeAsync(() =>
			{
				logLines.Insert(0, line);
				while (logLines.Count > MaxLogLines)
					logLines.RemoveAt(logLines.Count - 1);
			});
			engine.RunningChanged += isRunning => Dispatcher.InvokeAsync(() => OnRunningChanged(isRunning));
			engine.LeaderStatusChanged += text => Dispatcher.InvokeAsync(() => leaderStatus.Text = text);

			Closing += (s, e) =>
			{
				if (engine.IsRunning && MessageBox.Show(this, "Copying is running. Stop copying and close?", "Prop Copy Trader",
					MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
				{
					e.Cancel = true;
					return;
				}
				TrySave(false);
			};
			Closed += (s, e) => engine.Dispose();
		}

		#region Layout

		private UIElement BuildLayout()
		{
			Grid root = new Grid { Margin = new Thickness(8) };
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // leader bar
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // options
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // telegram
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) }); // followers
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // buttons
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) }); // log

			// Row 0: leader + start/stop
			WrapPanel top = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
			top.Children.Add(Label("Leader (master) account:"));
			leaderCombo = new ComboBox { Width = 220, ItemsSource = accountNames, Margin = new Thickness(4, 0, 12, 0) };
			leaderCombo.SetBinding(ComboBox.SelectedItemProperty, new Binding("LeaderAccountName") { Mode = BindingMode.TwoWay });
			top.Children.Add(leaderCombo);
			lockWhileRunning.Add(leaderCombo);

			startButton = MakeButton("▶ Start copying", (s, e) => ToggleStart());
			startButton.FontWeight = FontWeights.Bold;
			startButton.MinWidth = 150;
			top.Children.Add(startButton);
			leaderStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Text = "Not running" };
			top.Children.Add(leaderStatus);
			Grid.SetRow(top, 0);
			root.Children.Add(top);

			// Row 1: global options
			WrapPanel opts = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
			opts.Children.Add(Check("Auto-sync drift", "AutoSync",
				"If a follower's position differs from leader x ratio for longer than the grace period, fix it with a market order " +
				"and cancel its leftover copied orders."));
			opts.Children.Add(Label("grace (s):"));
			opts.Children.Add(Text("SyncGraceSeconds", 40));
			opts.Children.Add(new Separator { Width = 20, Visibility = Visibility.Hidden });
			opts.Children.Add(Check("Auto-flatten at", "AutoFlattenEnabled",
				"At this PC-local time, flatten all followers and stop copying new orders until the next day " +
				"(most prop firms require you to be flat before the session close)."));
			opts.Children.Add(Text("AutoFlattenTime", 55));
			opts.Children.Add(Check("also flatten leader", "AutoFlattenLeader", null));
			Grid.SetRow(opts, 1);
			root.Children.Add(opts);

			// Row 2: Telegram alerts
			WrapPanel tg = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
			tg.Children.Add(Check("Telegram alerts", "TelegramEnabled", "Master switch for all Telegram alerts."));
			tg.Children.Add(Label("on:"));
			tg.Children.Add(Check("entries", "AlertOnEntry", "The leader opens a position: side, size, price, SL and TP levels, and how many followers match."));
			tg.Children.Add(Check("SL / TP exits", "AlertOnExit", "The leader's stop loss, take profit or other exit fills: result in points and $, and follower status."));
			tg.Children.Add(Check("halts", "AlertOnHalt", "A follower is halted by its daily loss, profit target or equity floor rule."));
			tg.Children.Add(Check("rejected orders", "AlertOnReject", "A copied order, a sync order, or a leader order is rejected."));
			tg.Children.Add(Check("drift / sync", "AlertOnDrift",
				"A follower's position stays different from leader x ratio, auto-sync or manual sync sends market orders, and when it is back in line."));
			tg.Children.Add(Check("kill switch", "AlertOnKill", "The kill switch is used, plus a follow-up ~5 s later confirming every account is flat."));
			tg.Children.Add(Check("disconnects", "AlertOnDisconnect",
				"The leader or an enabled follower is disconnected for 10+ seconds, and again when it reconnects."));
			tg.Children.Add(new Separator { Width = 12, Visibility = Visibility.Hidden });
			tg.Children.Add(Label("Bot token:"));
			PasswordBox tokenBox = new PasswordBox { Width = 230, Password = settings.TelegramBotToken, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
			tokenBox.PasswordChanged += (s, e) => settings.TelegramBotToken = tokenBox.Password;
			tg.Children.Add(tokenBox);
			tg.Children.Add(Label("Chat ID:"));
			tg.Children.Add(Text("TelegramChatId", 120));
			tg.Children.Add(MakeButton("Send test", (s, e) => SendTelegramTest()));
			Grid.SetRow(tg, 2);
			root.Children.Add(tg);

			// Row 2: follower grid
			grid = BuildGrid();
			Grid.SetRow(grid, 3);
			root.Children.Add(grid);

			// Row 3: buttons
			WrapPanel buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
			Button add = MakeButton("+ Add follower", (s, e) => settings.Followers.Add(new FollowerConfig { Enabled = true }));
			Button addAll = MakeButton("+ Add all connected accounts", (s, e) => AddAllConnected());
			Button remove = MakeButton("− Remove selected", (s, e) => RemoveSelected());
			Button refresh = MakeButton("⟳ Refresh accounts", (s, e) => RefreshAccounts());
			Button enableAll = MakeButton("Enable all", (s, e) => SetAllEnabled(true));
			Button disableAll = MakeButton("Disable all", (s, e) => SetAllEnabled(false));
			Button save = MakeButton("💾 Save", (s, e) => TrySave(true));
			Button sync = MakeButton("Sync positions now", (s, e) => Confirm("Send market orders so every enabled follower matches leader x ratio?", engine.SyncNow));
			Button flatten = MakeButton("Flatten followers", (s, e) => Confirm("Flatten all follower accounts listed here?", engine.FlattenFollowers));
			Button kill = MakeButton("⛔ KILL: stop + flatten ALL", (s, e) => Confirm("Stop copying and flatten the leader AND all followers?", engine.KillSwitch));
			kill.Background = Brushes.DarkRed;
			kill.Foreground = Brushes.White;
			foreach (Button b in new[] { add, addAll, remove, refresh, enableAll, disableAll, save, sync, flatten, kill })
				buttons.Children.Add(b);
			lockWhileRunning.Add(addAll);
			lockWhileRunning.Add(remove);
			Grid.SetRow(buttons, 4);
			root.Children.Add(buttons);

			// Row 4: log
			ListBox log = new ListBox { ItemsSource = logLines, FontFamily = new FontFamily("Consolas"), FontSize = 11 };
			Grid.SetRow(log, 5);
			root.Children.Add(log);

			return root;
		}

		private DataGrid BuildGrid()
		{
			DataGrid g = new DataGrid
			{
				AutoGenerateColumns = false,
				CanUserAddRows = false,
				CanUserDeleteRows = false,
				SelectionMode = DataGridSelectionMode.Extended,
				HeadersVisibility = DataGridHeadersVisibility.All,
				ItemsSource = settings.Followers
			};
			g.LoadingRow += (s, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();

			g.Columns.Add(new DataGridCheckBoxColumn { Header = "On", Binding = TwoWay("Enabled") });
			g.Columns.Add(new DataGridComboBoxColumn
			{
				Header = "Follower account",
				ItemsSource = accountNames,
				SelectedItemBinding = TwoWay("AccountName"),
				Width = new DataGridLength(190)
			});
			g.Columns.Add(TextColumn("Ratio ×", "Ratio", 60, false));
			g.Columns.Add(TextColumn("Max qty", "MaxQty", 60, false));
			g.Columns.Add(TextColumn("Daily loss $", "DailyLossLimit", 85, false));
			g.Columns.Add(TextColumn("Profit target $", "DailyProfitTarget", 95, false));
			g.Columns.Add(TextColumn("Equity floor $", "EquityFloor", 95, false));
			g.Columns.Add(TextColumn("Symbol map", "SymbolMap", 110, false));
			g.Columns.Add(TextColumn("Position", "PositionText", 90, true));
			g.Columns.Add(TextColumn("Day P&L", "PnlText", 75, true));
			g.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding("Status"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
			return g;
		}

		#endregion

		#region Actions

		private void ToggleStart()
		{
			if (engine.IsRunning)
			{
				engine.Stop();
				return;
			}

			grid.CommitEdit(DataGridEditingUnit.Row, true);
			string problem = Validate();
			if (problem != null)
			{
				MessageBox.Show(this, problem, "Prop Copy Trader", MessageBoxButton.OK, MessageBoxImage.Warning);
				return;
			}
			TrySave(false);
			engine.Start(settings);
		}

		private string Validate()
		{
			if (string.IsNullOrWhiteSpace(settings.LeaderAccountName))
				return "Choose a leader account.";

			List<FollowerConfig> used = settings.Followers.Where(f => !string.IsNullOrWhiteSpace(f.AccountName)).ToList();
			if (!used.Any(f => f.Enabled))
				return "Enable at least one follower account.";
			if (used.Any(f => f.AccountName == settings.LeaderAccountName))
				return "The leader account cannot also be a follower.";

			string dup = used.GroupBy(f => f.AccountName).Where(gr => gr.Count() > 1).Select(gr => gr.Key).FirstOrDefault();
			if (dup != null)
				return "Account " + dup + " is listed more than once.";

			FollowerConfig badRatio = used.FirstOrDefault(f => f.Enabled && f.Ratio <= 0);
			if (badRatio != null)
				return badRatio.AccountName + ": ratio must be greater than 0.";

			TimeSpan t;
			if (settings.AutoFlattenEnabled && !settings.TryGetAutoFlattenTime(out t))
				return "Auto-flatten time must be HH:mm, e.g. 15:55.";

			return null;
		}

		private void SendTelegramTest()
		{
			AddLog("Sending Telegram test message...");
			TelegramNotifier.Send(settings.TelegramBotToken, settings.TelegramChatId,
				"\u2705 Prop Copy Trader: test alert. Your alerts will arrive in this chat.",
				error => Dispatcher.InvokeAsync(() => AddLog(error == null ? "Telegram test sent. Check your chat." : "Telegram test FAILED: " + error)));
		}

		private void OnRunningChanged(bool isRunning)
		{
			startButton.Content = isRunning ? "■ Stop copying" : "▶ Start copying";
			startButton.Background = isRunning ? Brushes.DarkGreen : null;
			if (!isRunning)
				leaderStatus.Text = "Not running";
			foreach (UIElement el in lockWhileRunning)
				el.IsEnabled = !isRunning;
		}

		private void AddAllConnected()
		{
			RefreshAccounts();
			HashSet<string> present = new HashSet<string>(settings.Followers.Select(f => f.AccountName));
			int added = 0;
			foreach (string name in accountNames)
			{
				if (name == settings.LeaderAccountName || present.Contains(name))
					continue;
				FollowerConfig empty = settings.Followers.FirstOrDefault(f => string.IsNullOrWhiteSpace(f.AccountName));
				if (empty != null)
				{
					empty.AccountName = name;
					empty.Enabled = true;
				}
				else
					settings.Followers.Add(new FollowerConfig { AccountName = name, Enabled = true });
				added++;
			}
			engine.Attach(settings);
			AddLog("Added " + added + " account(s). Check ratios and risk limits before starting.");
		}

		private void RemoveSelected()
		{
			foreach (FollowerConfig f in grid.SelectedItems.OfType<FollowerConfig>().ToList())
				settings.Followers.Remove(f);
		}

		private void SetAllEnabled(bool value)
		{
			foreach (FollowerConfig f in settings.Followers.Where(f => !string.IsNullOrWhiteSpace(f.AccountName)))
				f.Enabled = value;
		}

		private void RefreshAccounts()
		{
			HashSet<string> names = new HashSet<string>();
			lock (Account.All)
				foreach (Account a in Account.All)
					if (a.Name != "Backtest" && a.Name != "Playback101")
						names.Add(a.Name);

			// keep saved names visible even when their connection is not up yet
			if (!string.IsNullOrWhiteSpace(settings.LeaderAccountName))
				names.Add(settings.LeaderAccountName);
			foreach (FollowerConfig f in settings.Followers)
				if (!string.IsNullOrWhiteSpace(f.AccountName))
					names.Add(f.AccountName);

			string leaderName = settings.LeaderAccountName;
			accountNames.Clear();
			foreach (string n in names.OrderBy(n => n))
				accountNames.Add(n);
			settings.LeaderAccountName = leaderName;
		}

		private void TrySave(bool announce)
		{
			try
			{
				if (grid != null)
					grid.CommitEdit(DataGridEditingUnit.Row, true);
				settings.Save();
				if (announce)
					AddLog("Settings saved to " + CopyTraderSettings.FilePath);
			}
			catch (Exception ex)
			{
				AddLog("Could not save settings: " + ex.Message);
			}
		}

		private void Confirm(string question, Action action)
		{
			if (MessageBox.Show(this, question, "Prop Copy Trader", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
				action();
		}

		private void AddLog(string message)
		{
			logLines.Insert(0, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message);
		}

		#endregion

		#region Small UI helpers

		private static Binding TwoWay(string path)
		{
			return new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
		}

		private static DataGridTextColumn TextColumn(string header, string path, double width, bool readOnly)
		{
			return new DataGridTextColumn
			{
				Header = header,
				Binding = readOnly ? new Binding(path) : new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
				IsReadOnly = readOnly,
				Width = new DataGridLength(width)
			};
		}

		private static TextBlock Label(string text)
		{
			return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
		}

		private CheckBox Check(string text, string path, string tooltip)
		{
			CheckBox cb = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), ToolTip = tooltip };
			cb.SetBinding(CheckBox.IsCheckedProperty, TwoWay(path));
			return cb;
		}

		private static TextBox Text(string path, double width)
		{
			TextBox tb = new TextBox { Width = width, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
			tb.SetBinding(TextBox.TextProperty, new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
			return tb;
		}

		private static Button MakeButton(string text, RoutedEventHandler click)
		{
			Button b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 3, 10, 3) };
			b.Click += click;
			return b;
		}

		#endregion
	}
}
