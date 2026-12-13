#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using NinjaTrader.Gui.Tools;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>The copier window. Built in code so the add-on is plain .cs files with no XAML to import.</summary>
	public class CopyTraderWindow : NTWindow
	{
		private const int MaxLogLines = 500;

		private readonly CopierSettings					settings;
		private readonly ObservableCollection<string>	accountNames	= new ObservableCollection<string>();
		private readonly ObservableCollection<string>	logLines		= new ObservableCollection<string>();
		private readonly DispatcherTimer				refreshTimer;
		private readonly List<UIElement>				lockedWhileRunning = new List<UIElement>();

		private DataGrid				grid;
		private DataGridComboBoxColumn	accountColumn;
		private Button					startButton;
		private FollowerConfig			copiedRules;
		private TextBlock				statusText;
		private ListBox					logList;

		public CopyTraderWindow()
		{
			settings	= CopyTraderHost.Settings;
			Caption		= "Prop Copy Trader";
			Width		= 1400;
			Height		= 720;

			RefreshAccounts();
			Content = BuildLayout();

			CopyTraderHost.LogMessage += OnLog;
			refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
			refreshTimer.Tick += delegate { RefreshStats(); };
			refreshTimer.Start();

			Closed += OnClosed;
			UpdateRunningState();
		}

		#region Layout
		private UIElement BuildLayout()
		{
			Grid root = new Grid { Margin = new Thickness(8) };
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(170) });

			AddRow(root, 0, BuildLeaderBar());
			AddRow(root, 1, BuildOptionsBar());
			AddRow(root, 2, BuildTelegramBar());
			AddRow(root, 3, BuildGrid());
			AddRow(root, 4, BuildButtonBar());

			logList = new ListBox { ItemsSource = logLines, Margin = new Thickness(0, 6, 0, 0), FontFamily = new FontFamily("Consolas") };
			AddRow(root, 5, logList);
			return root;
		}

		private static void AddRow(Grid grid, int row, UIElement element)
		{
			Grid.SetRow(element, row);
			grid.Children.Add(element);
		}

		private UIElement BuildLeaderBar()
		{
			StackPanel bar = Bar();

			bar.Children.Add(Label("Leader account:"));
			ComboBox leader = new ComboBox { ItemsSource = accountNames, Width = 200, Margin = new Thickness(4, 0, 16, 0) };
			leader.SetBinding(ComboBox.SelectedItemProperty, new Binding("LeaderAccountName") { Source = settings, Mode = BindingMode.TwoWay });
			leader.DropDownOpened += delegate { RefreshAccounts(); };
			bar.Children.Add(leader);
			lockedWhileRunning.Add(leader);

			bar.Children.Add(Label("Copy mode:"));
			ComboBox mode = new ComboBox { ItemsSource = Enum.GetValues(typeof(CopyMode)), Width = 110, Margin = new Thickness(4, 0, 16, 0) };
			mode.SetBinding(ComboBox.SelectedItemProperty, new Binding("Mode") { Source = settings, Mode = BindingMode.TwoWay });
			mode.ToolTip = "Executions: followers mirror the leader's position with market orders on every leader fill (most robust).\n"
				+ "Orders: leader orders (limit, stop, brackets) are mirrored with their prices, changes and cancels.";
			bar.Children.Add(mode);
			lockedWhileRunning.Add(mode);

			startButton = new Button { Width = 120, Height = 28, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 16, 0) };
			startButton.Click += OnStartStop;
			bar.Children.Add(startButton);

			statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold };
			bar.Children.Add(statusText);
			return bar;
		}

		private UIElement BuildOptionsBar()
		{
			StackPanel bar = Bar();

			CheckBox autoSync = new CheckBox { Content = "Auto-sync positions", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
				ToolTip = "If a follower's position stays different from the leader's (scaled) position, correct it with a market order." };
			autoSync.SetBinding(CheckBox.IsCheckedProperty, new Binding("AutoSync") { Source = settings, Mode = BindingMode.TwoWay });
			bar.Children.Add(autoSync);

			bar.Children.Add(Label("after (s):"));
			bar.Children.Add(BoundTextBox("SyncGraceSeconds", 40, "Seconds a mismatch must last before auto-sync acts."));

			CheckBox syncOnStart = new CheckBox { Content = "Sync on start", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
				ToolTip = "When you press Start, immediately put followers into the leader's open positions." };
			syncOnStart.SetBinding(CheckBox.IsCheckedProperty, new Binding("SyncOnStart") { Source = settings, Mode = BindingMode.TwoWay });
			bar.Children.Add(syncOnStart);
			lockedWhileRunning.Add(syncOnStart);

			bar.Children.Add(Label("Auto-flatten at (HH:mm):"));
			bar.Children.Add(BoundTextBox("AutoFlattenTime", 60, "Local time to flatten every follower and pause until the next session. Empty = off."));

			bar.Children.Add(Label("Close followers if leader offline for (s):"));
			bar.Children.Add(BoundTextBox("LeaderDisconnectSeconds", 40,
				"If the leader account loses its connection this long, close the followers' copied positions. They stay out of those trades until the leader is flat. 0 = off."));

			bar.Children.Add(Label("New day at (HH:mm):"));
			bar.Children.Add(BoundTextBox("SessionResetTime", 60, "Local time when a new trading day starts (daily limits reset). CME: 17:00 Central."));
			return bar;
		}

		private UIElement BuildTelegramBar()
		{
			StackPanel bar = Bar();

			bar.Children.Add(BoundCheckBox("Telegram alerts", "TelegramEnabled", "Send alerts to your phone through a Telegram bot."));

			bar.Children.Add(Label("Bot token:"));
			PasswordBox token = new PasswordBox
			{
				Width			= 170,
				Margin			= new Thickness(0, 0, 12, 0),
				Password		= settings.TelegramBotToken,
				VerticalContentAlignment = VerticalAlignment.Center,
				ToolTip			= "From @BotFather, e.g. 123456789:AA... Hidden here, but saved in settings.xml in plain text."
			};
			token.PasswordChanged += delegate { settings.TelegramBotToken = token.Password; };
			bar.Children.Add(token);

			bar.Children.Add(Label("Chat ID:"));
			bar.Children.Add(BoundTextBox("TelegramChatId", 110, "Your chat ID, or a group's (starts with -). See the README for how to find it."));

			bar.Children.Add(Label("Send:"));
			bar.Children.Add(BoundCheckBox("Halts", "TelegramHalts", "Risk halts, daily stops, consistency caps, evaluation passed."));
			bar.Children.Add(BoundCheckBox("Disconnects", "TelegramDisconnects",
				"Leader or follower down for 10 s or more, reconnects, positions closed because the leader went offline, copier start/stop."));
			bar.Children.Add(BoundCheckBox("Rejected orders", "TelegramRejects", "Any order rejected on a follower account."));

			Button test = ActionButton("Send test", "Send a test message now.");
			test.Click += delegate
			{
				CopyTraderHost.Save();
				CopyTraderHost.Telegram.SendTest();
				AddLog("Sending a Telegram test message...");
			};
			bar.Children.Add(test);
			return bar;
		}

		private CheckBox BoundCheckBox(string text, string path, string tooltip)
		{
			CheckBox box = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = tooltip };
			box.SetBinding(CheckBox.IsCheckedProperty, new Binding(path) { Source = settings, Mode = BindingMode.TwoWay });
			return box;
		}

		private UIElement BuildGrid()
		{
			grid = new DataGrid
			{
				ItemsSource				= settings.Followers,
				AutoGenerateColumns		= false,
				CanUserAddRows			= false,
				CanUserDeleteRows		= false,
				SelectionMode			= DataGridSelectionMode.Extended,
				HeadersVisibility		= DataGridHeadersVisibility.Column,
				RowHeight				= 24,
				FrozenColumnCount		= 2,	// keep On + account visible while scrolling sideways
				Margin					= new Thickness(0, 6, 0, 0)
			};

			grid.Columns.Add(CheckColumn("On", "Enabled", "Copy to this account."));

			accountColumn = new DataGridComboBoxColumn
			{
				Header				= "Follower account",
				ItemsSource			= accountNames,
				SelectedItemBinding	= new Binding("AccountName") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width				= 170
			};
			grid.Columns.Add(accountColumn);

			grid.Columns.Add(TextColumn("Ratio", "Ratio", 55, false, null, "Size multiplier. 1 = same size, 0.5 = half, 10 = NQ to MNQ equivalent."));
			grid.Columns.Add(CheckColumn("Invert", "Invert", "Trade the opposite direction of the leader."));
			grid.Columns.Add(TextColumn("Max qty", "MaxContracts", 60, false, null, "Largest position allowed. 0 = no cap."));
			grid.Columns.Add(TextColumn("Symbol map", "SymbolMap", 110, false, null, "e.g. NQ=MNQ; ES=MES. Empty = same instrument."));
			grid.Columns.Add(TextColumn("Stop ticks", "StopLossTicks", 70, false, null,
				"This account's own stop, in ticks from its average entry, held at the broker. 0 = none. Executions mode."));
			grid.Columns.Add(TextColumn("Target ticks", "TakeProfitTicks", 75, false, null,
				"This account's own profit target, in ticks from its average entry. 0 = none. Executions mode."));
			grid.Columns.Add(TextColumn("Daily loss", "DailyLossLimit", 75, false, "N0", "Flatten and stop for the day at this loss. 0 = off."));
			grid.Columns.Add(TextColumn("Profit target", "DailyProfitTarget", 80, false, "N0", "Flatten and stop for the day at this profit. 0 = off."));

			grid.Columns.Add(new DataGridComboBoxColumn
			{
				Header				= "Trailing",
				ItemsSource			= Enum.GetValues(typeof(TrailingMode)),
				SelectedItemBinding	= new Binding("TrailingMode") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width				= 85
			});
			grid.Columns.Add(TextColumn("Trail DD", "TrailingDrawdown", 70, false, "N0", "Trailing drawdown amount, e.g. 2500."));
			grid.Columns.Add(TextColumn("Stop trail at", "DrawdownLockLevel", 85, false, "N0", "Floor stops trailing at this balance (e.g. start balance + 100). 0 = never."));
			grid.Columns.Add(TextColumn("Buffer", "SafetyBuffer", 55, false, "N0", "Act this many dollars before a limit is hit."));
			grid.Columns.Add(TextColumn("High water", "HighWaterMark", 85, false, "N2", "Peak balance used for the trailing drawdown. Set it to match your prop firm dashboard."));

			grid.Columns.Add(TextColumn("Start bal", "StartingBalance", 80, false, "N0",
				"Balance profit is measured from: the evaluation's start balance, or the balance after your last payout."));
			grid.Columns.Add(TextColumn("Pass target", "EvalProfitTarget", 80, false, "N0",
				"Evaluation profit target, e.g. 3000. When reached on a green day the account is locked so the profit is not given back. 0 = off."));
			grid.Columns.Add(TextColumn("Min days", "MinTradingDays", 60, false, null, "Trading days the firm requires to pass. 0 = none."));
			grid.Columns.Add(TextColumn("Days", "TradingDays", 45, false, null, "Days traded so far (counted from copied fills). Edit to match the firm."));
			grid.Columns.Add(TextColumn("Consist. %", "ConsistencyPercent", 70, false, null,
				"Largest share of profit one day may make, e.g. 30 or 50. 0 = off."));
			grid.Columns.Add(new DataGridComboBoxColumn
			{
				Header				= "Consist. of",
				ItemsSource			= Enum.GetValues(typeof(ConsistencyBasis)),
				SelectedItemBinding	= new Binding("ConsistencyBasis") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width				= 95
			});
			grid.Columns.Add(CheckColumn("Cap day", "CapDayForConsistency",
				"Flatten and stop for the day before today's profit breaks the consistency rule."));
			grid.Columns.Add(TextColumn("Best day", "BestDayPnl", 75, false, "N2", "Best closed day this period. Edit to match the firm's dashboard."));

			grid.Columns.Add(TextColumn("Equity", "DisplayEquity", 85, true, "N2", null));
			grid.Columns.Add(TextColumn("Day P&L", "DisplayDayPnl", 75, true, "N2", null));
			grid.Columns.Add(TextColumn("DD floor", "DisplayFloor", 85, true, "N2", "Liquidation floor from the trailing drawdown."));
			grid.Columns.Add(TextColumn("Pass progress", "DisplayProgress", 150, true, null, "Profit since Start bal against the pass target."));
			grid.Columns.Add(TextColumn("Consistency", "DisplayConsistency", 210, true, null, "Best day against the consistency rule."));
			grid.Columns.Add(TextColumn("Position", "DisplayPosition", 120, true, null, null));
			grid.Columns.Add(new DataGridTextColumn
			{
				Header		= "Status",
				Binding		= new Binding("DisplayStatus"),
				IsReadOnly	= true,
				Width		= new DataGridLength(1, DataGridLengthUnitType.Star),
				MinWidth	= 160
			});
			grid.ContextMenu = BuildContextMenu();
			return grid;
		}

		private UIElement BuildButtonBar()
		{
			StackPanel bar = Bar();
			bar.Margin = new Thickness(0, 6, 0, 0);

			Button addMany = ActionButton("Add accounts...", "Pick many follower accounts at once, with a name filter (e.g. PA- or 50K).");
			addMany.Click += OnAddAccounts;
			bar.Children.Add(addMany);
			lockedWhileRunning.Add(addMany);

			Button add = ActionButton("Add row", "Add one empty follower row.");
			add.Click += delegate
			{
				settings.Followers.Add(new FollowerConfig());
				grid.SelectedIndex = settings.Followers.Count - 1;
			};
			bar.Children.Add(add);
			lockedWhileRunning.Add(add);

			Button remove = ActionButton("Remove selected", "Remove the selected follower rows (Ctrl/Shift-click to select several).");
			remove.Click += OnRemoveSelected;
			bar.Children.Add(remove);
			lockedWhileRunning.Add(remove);

			Button copy = ActionButton("Copy rules", "Remember the selected row's ratio and risk rules.");
			copy.Click += OnCopyRules;
			bar.Children.Add(copy);

			Button paste = ActionButton("Paste rules", "Apply the copied rules to every selected row (Ctrl+A selects all).");
			paste.Click += OnPasteRules;
			bar.Children.Add(paste);

			Button resetHalt = ActionButton("Reset halt", "Allow copying again to the selected followers after a risk halt.");
			resetHalt.Click += OnResetHalt;
			bar.Children.Add(resetHalt);

			Button sync = ActionButton("Sync now", "Bring every follower into line with the leader's open positions now.");
			sync.Click += delegate
			{
				if (CopyTraderHost.IsRunning)
					CopyTraderHost.Engine.SyncNow();
				else
					AddLog("Start the copier first.");
			};
			bar.Children.Add(sync);

			Button flatten = ActionButton("FLATTEN FOLLOWERS", "Close every position and cancel every working order on all follower accounts.");
			flatten.Foreground = Brushes.OrangeRed;
			flatten.FontWeight = FontWeights.Bold;
			flatten.Click += OnFlattenAll;
			bar.Children.Add(flatten);

			Button save = ActionButton("Save", "Save settings now (they are also saved on Start, Stop and when the window closes).");
			save.Click += delegate
			{
				CopyTraderHost.Save();
				AddLog("Settings saved to " + SettingsStore.Folder);
			};
			bar.Children.Add(save);
			return bar;
		}

		private static StackPanel Bar()
		{
			return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
		}

		private static TextBlock Label(string text)
		{
			return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
		}

		private TextBox BoundTextBox(string path, double width, string tooltip)
		{
			TextBox box = new TextBox { Width = width, Margin = new Thickness(0, 0, 16, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = tooltip };
			box.SetBinding(TextBox.TextProperty, new Binding(path) { Source = settings, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
			return box;
		}

		private static Button ActionButton(string text, string tooltip)
		{
			return new Button { Content = text, ToolTip = tooltip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 8, 0) };
		}

		private static DataGridCheckBoxColumn CheckColumn(string header, string path, string tooltip)
		{
			DataGridCheckBoxColumn column = new DataGridCheckBoxColumn
			{
				Header	= header,
				Binding	= new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
				Width	= 50
			};
			SetHeaderTooltip(column, tooltip);
			return column;
		}

		private static DataGridTextColumn TextColumn(string header, string path, double width, bool readOnly, string format, string tooltip)
		{
			Binding binding = new Binding(path) { Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay };
			if (format != null)
				binding.StringFormat = format;
			DataGridTextColumn column = new DataGridTextColumn { Header = header, Binding = binding, IsReadOnly = readOnly, Width = width };
			SetHeaderTooltip(column, tooltip);
			return column;
		}

		private static void SetHeaderTooltip(DataGridColumn column, string tooltip)
		{
			if (string.IsNullOrEmpty(tooltip))
				return;
			Style style = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
			style.Setters.Add(new Setter(ToolTipProperty, tooltip));
			column.HeaderStyle = style;
		}
		#endregion

		#region Actions
		private void OnStartStop(object sender, RoutedEventArgs e)
		{
			grid.CommitEdit(DataGridEditingUnit.Row, true);

			if (CopyTraderHost.IsRunning)
			{
				CopyTraderHost.Stop();
			}
			else
			{
				string warning = Validate();
				if (warning != null)
				{
					AddLog(warning);
					return;
				}
				string error = CopyTraderHost.Start();
				if (error != null)
					AddLog("Could not start: " + error);
			}
			UpdateRunningState();
		}

		/// <summary>Catches settings that would make the copier trade in a way you did not intend.</summary>
		private string Validate()
		{
			foreach (FollowerConfig f in settings.Followers)
			{
				if (!f.Enabled || string.IsNullOrWhiteSpace(f.AccountName))
					continue;
				if (f.Ratio <= 0)
					return f.AccountName + ": ratio must be above 0.";
				if (f.TrailingMode != TrailingMode.None && f.TrailingDrawdown <= 0)
					return f.AccountName + ": set Trail DD, or set Trailing to None.";
				if (f.EvalProfitTarget > 0 && f.StartingBalance <= 0)
					return f.AccountName + ": set Start bal so the pass target can be measured.";
				if (f.ConsistencyPercent > 0 && f.ConsistencyBasis == ConsistencyBasis.TotalProfit && f.StartingBalance <= 0)
					return f.AccountName + ": set Start bal so the consistency rule can be measured.";
				if (f.ConsistencyPercent > 0 && f.ConsistencyBasis == ConsistencyBasis.ProfitTarget && f.EvalProfitTarget <= 0)
					return f.AccountName + ": set Pass target, or measure consistency against TotalProfit.";
			}
			return null;
		}

		private ContextMenu BuildContextMenu()
		{
			ContextMenu menu = new ContextMenu();
			menu.Items.Add(MakeMenuItem("Turn on selected", delegate { SetEnabled(true); }));
			menu.Items.Add(MakeMenuItem("Turn off selected", delegate { SetEnabled(false); }));
			menu.Items.Add(new Separator());
			menu.Items.Add(MakeMenuItem("Copy rules", OnCopyRules));
			menu.Items.Add(MakeMenuItem("Paste rules to selected", OnPasteRules));
			menu.Items.Add(new Separator());
			menu.Items.Add(MakeMenuItem("Reset halt on selected", OnResetHalt));
			menu.Items.Add(MakeMenuItem("Start new period on selected (after a payout)", OnNewPeriod));
			menu.Items.Add(MakeMenuItem("Select all", delegate { grid.SelectAll(); }));
			return menu;
		}

		private static MenuItem MakeMenuItem(string header, RoutedEventHandler click)
		{
			MenuItem item = new MenuItem { Header = header };
			item.Click += click;
			return item;
		}

		private List<FollowerConfig> SelectedFollowers()
		{
			return grid.SelectedItems.OfType<FollowerConfig>().ToList();
		}

		private void OnNewPeriod(object sender, RoutedEventArgs e)
		{
			List<FollowerConfig> targets = SelectedFollowers();
			if (targets.Count == 0)
				return;
			if (MessageBox.Show(this, "Start a new profit period on " + targets.Count + " follower(s)?\n\n"
					+ "Start bal becomes the current equity, and Best day and Days go back to 0.", "New period",
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			foreach (FollowerConfig f in targets)
			{
				f.StartNewPeriod(f.DisplayEquity);
				AddLog(f.AccountName + ": new period from " + f.StartingBalance.ToString("N2")
					+ (f.DisplayEquity > 0 ? string.Empty : " (equity not known yet, Start bal unchanged)"));
			}
			CopyTraderHost.Save();
		}

		private void OnAddAccounts(object sender, RoutedEventArgs e)
		{
			RefreshAccounts();
			HashSet<string> taken = new HashSet<string>(settings.Followers.Select(f => f.AccountName), StringComparer.OrdinalIgnoreCase);
			taken.Add(settings.LeaderAccountName);
			List<string> available = accountNames.Where(n => !taken.Contains(n)).OrderBy(n => n).ToList();
			if (available.Count == 0)
			{
				AddLog("Every connected account is already the leader or a follower.");
				return;
			}

			FollowerConfig template = grid.SelectedItem as FollowerConfig;
			string templateName = template == null ? null
				: string.IsNullOrWhiteSpace(template.AccountName) ? "the selected row" : template.AccountName;

			AddAccountsWindow dialog = new AddAccountsWindow(available, templateName) { Owner = this };
			if (dialog.ShowDialog() != true || dialog.SelectedAccounts.Count == 0)
				return;

			foreach (string name in dialog.SelectedAccounts)
			{
				FollowerConfig follower = new FollowerConfig { AccountName = name };
				if (template != null && dialog.CopyRulesFromTemplate)
					follower.CopyRulesFrom(template);
				settings.Followers.Add(follower);
			}
			CopyTraderHost.Save();
			AddLog("Added " + dialog.SelectedAccounts.Count + " follower(s)"
				+ (template != null && dialog.CopyRulesFromTemplate ? " with the rules of " + templateName : string.Empty)
				+ ". Check High water on each before starting.");
		}

		private void OnRemoveSelected(object sender, RoutedEventArgs e)
		{
			List<FollowerConfig> selected = SelectedFollowers();
			if (selected.Count == 0)
				return;
			if (selected.Count > 1 && MessageBox.Show(this, "Remove " + selected.Count + " follower rows?", "Remove followers",
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			foreach (FollowerConfig f in selected)
				settings.Followers.Remove(f);
		}

		private void OnCopyRules(object sender, RoutedEventArgs e)
		{
			FollowerConfig source = grid.SelectedItem as FollowerConfig;
			if (source == null)
			{
				AddLog("Select the row whose rules you want to copy.");
				return;
			}
			grid.CommitEdit(DataGridEditingUnit.Row, true);
			copiedRules = new FollowerConfig();
			copiedRules.CopyRulesFrom(source);
			AddLog("Rules copied from " + source.AccountName + ". Select rows (Ctrl+A for all) and press Paste rules.");
		}

		private void OnPasteRules(object sender, RoutedEventArgs e)
		{
			if (copiedRules == null)
			{
				AddLog("Press Copy rules on a row first.");
				return;
			}
			List<FollowerConfig> targets = SelectedFollowers();
			if (targets.Count == 0)
				return;
			if (MessageBox.Show(this, "Apply the copied ratio and risk rules to " + targets.Count + " follower(s)?\n\n"
					+ "Account, on/off, high water, halt state, days traded and best day are kept.", "Paste rules",
					MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
				return;
			foreach (FollowerConfig f in targets)
				f.CopyRulesFrom(copiedRules);
			CopyTraderHost.Save();
			AddLog("Rules applied to " + targets.Count + " follower(s).");
		}

		private void SetEnabled(bool enabled)
		{
			List<FollowerConfig> targets = SelectedFollowers();
			foreach (FollowerConfig f in targets)
				f.Enabled = enabled;
			AddLog((enabled ? "Turned on " : "Turned off ") + targets.Count + " follower(s).");
		}

		private void OnResetHalt(object sender, RoutedEventArgs e)
		{
			List<FollowerConfig> halted = SelectedFollowers().Where(f => f.Halted).ToList();
			if (halted.Count == 0)
			{
				AddLog("Select the halted follower rows first.");
				return;
			}
			foreach (FollowerConfig f in halted)
			{
				string reason = f.HaltReason;
				f.ClearHalt();
				AddLog(f.AccountName + ": halt cleared (" + reason + "). Copying resumes with the next leader trade.");
			}
			CopyTraderHost.Save();
		}

		private void OnFlattenAll(object sender, RoutedEventArgs e)
		{
			MessageBoxResult answer = MessageBox.Show(this,
				"Close every position and cancel every working order on all follower accounts?\n\nThe leader account is not touched.",
				"Flatten followers", MessageBoxButton.YesNo, MessageBoxImage.Warning);
			if (answer != MessageBoxResult.Yes)
				return;

			if (CopyTraderHost.IsRunning)
				CopyTraderHost.Engine.FlattenAll("Flatten button");
			else
				CopyEngine.FlattenAccounts(settings.Followers.Select(f => f.AccountName).Where(n => !string.IsNullOrWhiteSpace(n)).ToList(), AddLog);
		}

		private void UpdateRunningState()
		{
			bool running = CopyTraderHost.IsRunning;
			startButton.Content		= running ? "STOP" : "START";
			startButton.Foreground	= running ? Brushes.OrangeRed : Brushes.LimeGreen;
			statusText.Text			= (running ? "Copying from " + settings.LeaderAccountName : "Stopped") + "   |   " + FollowerSummary();
			statusText.Foreground	= running ? Brushes.LimeGreen : Brushes.Gray;
			accountColumn.IsReadOnly = running;
			foreach (UIElement element in lockedWhileRunning)
				element.IsEnabled = !running;
		}
		#endregion

		private string FollowerSummary()
		{
			int total	= settings.Followers.Count(f => !string.IsNullOrWhiteSpace(f.AccountName));
			int on		= settings.Followers.Count(f => f.Enabled && !string.IsNullOrWhiteSpace(f.AccountName));
			int halted	= settings.Followers.Count(f => f.Halted);
			return total + " followers, " + on + " on" + (halted > 0 ? ", " + halted + " halted" : string.Empty);
		}

		#region Refresh
		private void RefreshAccounts()
		{
			List<string> names = CopyEngine.AccountNames();
			foreach (string name in names)
				if (!accountNames.Contains(name))
					accountNames.Add(name);
		}

		private void RefreshStats()
		{
			if (startButton != null)
				UpdateRunningState();

			Dictionary<FollowerConfig, FollowerSnapshot> snapshots = CopyTraderHost.IsRunning
				? CopyTraderHost.Engine.GetSnapshots()
				: new Dictionary<FollowerConfig, FollowerSnapshot>();

			foreach (FollowerConfig f in settings.Followers)
			{
				FollowerSnapshot s;
				if (snapshots.TryGetValue(f, out s))
				{
					f.DisplayStatus		= s.Status;
					f.DisplayPosition	= s.Position;
					f.DisplayEquity		= s.Equity;
					f.DisplayDayPnl		= s.DayPnl;
					f.DisplayFloor		= s.Floor;
					f.DisplayProgress	= s.Progress;
					f.DisplayConsistency = s.Consistency;
				}
				else
				{
					f.DisplayStatus = f.Halted ? "HALTED: " + f.HaltReason
						: CopyTraderHost.IsRunning ? "Not copying (account not found at Start)" : "Stopped";
				}
			}
		}

		private void OnLog(string message)
		{
			Dispatcher.BeginInvoke(new Action(() => AddLog(message)));
		}

		private void AddLog(string message)
		{
			logLines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + message);
			while (logLines.Count > MaxLogLines)
				logLines.RemoveAt(0);
			logList.ScrollIntoView(logLines[logLines.Count - 1]);
		}

		private void OnClosed(object sender, EventArgs e)
		{
			refreshTimer.Stop();
			CopyTraderHost.LogMessage -= OnLog;
			grid.CommitEdit(DataGridEditingUnit.Row, true);
			CopyTraderHost.Save();
			if (CopyTraderHost.IsRunning)
				CopyTraderHost.RaiseLog("Window closed, copying continues in the background. Reopen from New > Prop Copy Trader to stop it.");
		}
		#endregion
	}
}
