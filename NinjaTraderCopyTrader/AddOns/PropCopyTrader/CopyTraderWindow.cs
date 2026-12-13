// Prop Copy Trader for NinjaTrader 8 - dashboard window (built in code, no XAML needed).
//
// Layout
//   top bar   : leader account, Start/Stop, and the always-visible actions (Sync, Flatten, KILL)
//   tiles     : copying status, leader, followers active, followers' day P&L, needs attention, safety
//   tabs      : Accounts (follower grid) | Risk & automation | Telegram alerts
//   log       : activity log with a "problems only" filter (resizable)

#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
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
		private readonly List<UIElement> lockWhileRunning = new List<UIElement>();
		private readonly DispatcherTimer summaryTimer;

		private ComboBox leaderCombo;
		private Button startButton;
		private DataGrid grid;
		private TabItem accountsTab;
		private CheckBox problemsOnly;
		private LeaderInfo lastLeader;

		private Tile copyingTile, leaderTile, followersTile, pnlTile, attentionTile, safetyTile;

		public CopyTraderWindow()
		{
			Caption = "Prop Copy Trader";
			Width = 1280;
			Height = 800;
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
			engine.LogMessage += line => Dispatcher.InvokeAsync(() => AddLogLine(line));
			engine.RunningChanged += isRunning => Dispatcher.InvokeAsync(() => OnRunningChanged(isRunning));
			engine.LeaderUpdated += info => Dispatcher.InvokeAsync(() => lastLeader = info);

			summaryTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
			summaryTimer.Tick += (s, e) => UpdateSummary();
			summaryTimer.Start();
			UpdateSummary();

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
			Closed += (s, e) =>
			{
				summaryTimer.Stop();
				engine.Dispose();
			};
		}

		#region Layout

		private UIElement BuildLayout()
		{
			Grid root = new Grid { Margin = new Thickness(10) };
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                     // top bar
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                     // tiles
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 200 }); // tabs
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                     // splitter
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(170), MinHeight = 80 });                 // log

			UIElement top = BuildTopBar();
			Grid.SetRow(top, 0);
			root.Children.Add(top);

			UIElement tiles = BuildTiles();
			Grid.SetRow(tiles, 1);
			root.Children.Add(tiles);

			TabControl tabs = new TabControl { Margin = new Thickness(0, 8, 0, 0) };
			accountsTab = new TabItem { Header = "Accounts", Content = BuildAccountsTab() };
			tabs.Items.Add(accountsTab);
			tabs.Items.Add(new TabItem { Header = "Risk & automation", Content = Scroll(BuildRiskTab()) });
			tabs.Items.Add(new TabItem { Header = "Telegram alerts", Content = Scroll(BuildTelegramTab()) });
			Grid.SetRow(tabs, 2);
			root.Children.Add(tabs);

			GridSplitter splitter = new GridSplitter
			{
				Height = 6,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				ResizeDirection = GridResizeDirection.Rows,
				Background = Brushes.Transparent,
				ToolTip = "Drag to resize the activity log"
			};
			Grid.SetRow(splitter, 3);
			root.Children.Add(splitter);

			UIElement log = BuildLog();
			Grid.SetRow(log, 4);
			root.Children.Add(log);

			return root;
		}

		private UIElement BuildTopBar()
		{
			DockPanel bar = new DockPanel { LastChildFill = false };

			StackPanel left = new StackPanel { Orientation = Orientation.Horizontal };
			left.Children.Add(Label("Leader account:"));
			leaderCombo = new ComboBox { Width = 220, ItemsSource = accountNames, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
			leaderCombo.SetBinding(ComboBox.SelectedItemProperty, new Binding("LeaderAccountName") { Mode = BindingMode.TwoWay });
			leaderCombo.ToolTip = "The account you trade. Its orders are copied to every enabled follower.";
			left.Children.Add(leaderCombo);
			lockWhileRunning.Add(leaderCombo);

			startButton = MakeButton("▶  Start copying", (s, e) => ToggleStart());
			startButton.FontWeight = FontWeights.Bold;
			startButton.MinWidth = 160;
			startButton.Padding = new Thickness(14, 5, 14, 5);
			left.Children.Add(startButton);
			DockPanel.SetDock(left, Dock.Left);
			bar.Children.Add(left);

			StackPanel right = new StackPanel { Orientation = Orientation.Horizontal };
			Button sync = MakeButton("⟲ Sync positions", (s, e) => Confirm("Send market orders so every enabled follower matches leader x ratio?", engine.SyncNow));
			sync.ToolTip = "One-off correction of every enabled follower to leader x ratio (market orders).";
			Button flatten = MakeButton("Flatten followers", (s, e) => Confirm("Flatten all follower accounts listed here?", engine.FlattenFollowers));
			flatten.ToolTip = "Close positions and cancel orders on every follower. The leader is not touched.";
			flatten.Foreground = Palette.Orange;
			Button kill = MakeButton("⛔  KILL: stop + flatten ALL", (s, e) => Confirm("Stop copying and flatten the leader AND all followers?", engine.KillSwitch));
			kill.Background = Palette.KillBackground;
			kill.Foreground = Brushes.White;
			kill.FontWeight = FontWeights.Bold;
			kill.Margin = new Thickness(6, 0, 0, 0);
			kill.ToolTip = "Emergency: stop copying, then flatten the leader and every follower.";
			right.Children.Add(sync);
			right.Children.Add(flatten);
			right.Children.Add(kill);
			DockPanel.SetDock(right, Dock.Right);
			bar.Children.Add(right);

			return bar;
		}

		private UIElement BuildTiles()
		{
			UniformGrid tiles = new UniformGrid { Columns = 6, Margin = new Thickness(-4, 10, -4, 0) };
			copyingTile = new Tile("COPYING");
			leaderTile = new Tile("LEADER");
			followersTile = new Tile("FOLLOWERS ACTIVE");
			pnlTile = new Tile("FOLLOWERS DAY P&L");
			attentionTile = new Tile("NEEDS ATTENTION");
			safetyTile = new Tile("SAFETY");
			foreach (Tile t in new[] { copyingTile, leaderTile, followersTile, pnlTile, attentionTile, safetyTile })
				tiles.Children.Add(t.Root);
			attentionTile.Root.ToolTip = "Followers that are drifting, halted, disconnected, missing, or had an order rejected. Details are in the Status column.";
			safetyTile.Root.ToolTip = "Auto-flatten time, Auto-sync and Telegram alerts. Change them in the Risk & automation and Telegram tabs.";
			return tiles;
		}

		private UIElement BuildAccountsTab()
		{
			DockPanel panel = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };

			DockPanel tools = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
			StackPanel manage = new StackPanel { Orientation = Orientation.Horizontal };
			Button add = MakeButton("+ Add follower", (s, e) => settings.Followers.Add(new FollowerConfig { Enabled = true }));
			Button addAll = MakeButton("+ Add all connected", (s, e) => AddAllConnected());
			addAll.ToolTip = "Fill empty rows with every connected account that isn't the leader or already listed.";
			Button remove = MakeButton("− Remove selected", (s, e) => RemoveSelected());
			Button refresh = MakeButton("⟳ Refresh accounts", (s, e) => RefreshAccounts());
			foreach (Button b in new[] { add, addAll, remove, refresh })
				manage.Children.Add(b);
			lockWhileRunning.Add(addAll);
			lockWhileRunning.Add(remove);
			DockPanel.SetDock(manage, Dock.Left);
			tools.Children.Add(manage);

			StackPanel bulk = new StackPanel { Orientation = Orientation.Horizontal };
			bulk.Children.Add(MakeButton("Enable all", (s, e) => SetAllEnabled(true)));
			bulk.Children.Add(MakeButton("Disable all", (s, e) => SetAllEnabled(false)));
			bulk.Children.Add(MakeButton("💾 Save", (s, e) => TrySave(true)));
			DockPanel.SetDock(bulk, Dock.Right);
			tools.Children.Add(bulk);

			DockPanel.SetDock(tools, Dock.Bottom);
			panel.Children.Add(tools);

			grid = BuildGrid();
			panel.Children.Add(grid);
			return panel;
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
				GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
				RowHeight = 26,
				FrozenColumnCount = 2,
				ItemsSource = settings.Followers
			};
			g.LoadingRow += (s, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();

			// Dim rows that are switched off, so active accounts stand out.
			Style rowStyle = new Style(typeof(DataGridRow), Application.Current != null ? Application.Current.TryFindResource(typeof(DataGridRow)) as Style : null);
			rowStyle.Setters.Add(new Setter(UIElement.OpacityProperty, new Binding("Enabled") { Converter = new EnabledOpacityConverter() }));
			g.RowStyle = rowStyle;

			g.Columns.Add(new DataGridCheckBoxColumn { Header = Header("On", "Copy to this account. Turned off automatically when a risk rule halts it."), Binding = TwoWay("Enabled") });
			g.Columns.Add(new DataGridComboBoxColumn
			{
				Header = Header("Follower account", "The prop/follower account orders are copied to."),
				ItemsSource = accountNames,
				SelectedItemBinding = TwoWay("AccountName"),
				Width = new DataGridLength(180)
			});

			// live read-outs first: what you look at while trading
			g.Columns.Add(StatusColumn());
			g.Columns.Add(ReadOnlyColumn("Position", "PositionText", 95, null, "Current net position on this account."));
			g.Columns.Add(ReadOnlyColumn("Day P&L", "PnlText", 85, new Binding("DayPnl") { Converter = new PnlBrushConverter() },
				"Today's realized + unrealized P&L, as reported by the connection."));

			// configuration
			g.Columns.Add(EditColumn("Ratio ×", "Ratio", 58, "Follower qty = leader qty x ratio. 1 = same size, 10 = 1 NQ -> 10 MNQ."));
			g.Columns.Add(EditColumn("Max qty", "MaxQty", 62, "Hard cap per order and on net position. Use your firm's max contracts. 0 = no cap."));
			g.Columns.Add(EditColumn("Daily loss $", "DailyLossLimit", 85, "Flatten + halt when today's P&L reaches -value. 0 = off."));
			g.Columns.Add(EditColumn("Profit target $", "DailyProfitTarget", 95, "Flatten + halt when today's P&L reaches +value. 0 = off."));
			g.Columns.Add(EditColumn("Equity floor $", "EquityFloor", 95, "Flatten + halt when equity falls to this value. Set a buffer above the firm's drawdown level. 0 = off."));
			g.Columns.Add(EditColumn("Symbol map", "SymbolMap", 1, "Trade a different contract on this follower, e.g. NQ=MNQ; ES=MES."));
			g.Columns[g.Columns.Count - 1].Width = new DataGridLength(1, DataGridLengthUnitType.Star);
			g.Columns[g.Columns.Count - 1].MinWidth = 100;
			return g;
		}

		private DataGridTextColumn StatusColumn()
		{
			Style style = new Style(typeof(TextBlock));
			style.Setters.Add(new Setter(TextBlock.ForegroundProperty, new Binding("Status") { Converter = new StatusBrushConverter() }));
			style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
			style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
			style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
			style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("Status")));
			return new DataGridTextColumn
			{
				Header = Header("Status", "Green = copying normally. Orange = needs a look (drift, disconnected). Red = halted or rejected. Grey = off."),
				Binding = new Binding("Status") { Converter = new StatusTextConverter() },
				IsReadOnly = true,
				Width = new DataGridLength(230),
				ElementStyle = style
			};
		}

		private UIElement BuildRiskTab()
		{
			StackPanel p = new StackPanel { Margin = new Thickness(4, 10, 4, 4), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };

			StackPanel syncRow = new StackPanel { Orientation = Orientation.Horizontal };
			syncRow.Children.Add(Check("Auto-sync drift", "AutoSync", null));
			syncRow.Children.Add(Label("after"));
			syncRow.Children.Add(Text("SyncGraceSeconds", 40));
			syncRow.Children.Add(Label("seconds"));
			p.Children.Add(Section("Auto-sync", syncRow,
				"If a follower's position stays different from leader × ratio for longer than this, its leftover copied orders are cancelled " +
				"and the position is corrected with a market order. Typical causes: a limit filled on the leader but not on the follower, a rejection, " +
				"or a disconnect. Off = drift is only flagged (orange status, Telegram alert)."));

			StackPanel flatRow = new StackPanel { Orientation = Orientation.Horizontal };
			flatRow.Children.Add(Check("Auto-flatten at", "AutoFlattenEnabled", null));
			flatRow.Children.Add(Text("AutoFlattenTime", 55));
			flatRow.Children.Add(Label("(HH:mm, this PC's clock)"));
			flatRow.Children.Add(Check("also flatten the leader", "AutoFlattenLeader", null));
			p.Children.Add(Section("End of day", flatRow,
				"At this time every follower is flattened and new leader orders are not copied until tomorrow. Use it for the \"flat before the close\" rule; " +
				"set it a few minutes before your firm's cut-off."));

			p.Children.Add(Section("Per-account limits", null,
				"Daily loss $, Profit target $, Equity floor $ and Max qty are set per account in the Accounts tab. When a limit is hit the account is " +
				"flattened, switched off and marked HALTED (red). Keep these inside your firm's own limits: the firm's numbers are the ones that count."));
			return p;
		}

		private UIElement BuildTelegramTab()
		{
			StackPanel p = new StackPanel { Margin = new Thickness(4, 10, 4, 4), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };

			Grid conn = new Grid();
			conn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			conn.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			for (int i = 0; i < 3; i++)
				conn.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			CheckBox enabled = Check("Send Telegram alerts", "TelegramEnabled", "Master switch for all Telegram alerts.");
			enabled.FontWeight = FontWeights.SemiBold;
			Place(conn, enabled, 0, 0, 2);
			Place(conn, Label("Bot token:"), 1, 0, 1);
			PasswordBox tokenBox = new PasswordBox { Width = 320, Password = settings.TelegramBotToken, Margin = new Thickness(2, 4, 4, 4), VerticalAlignment = VerticalAlignment.Center };
			tokenBox.PasswordChanged += (s, e) => settings.TelegramBotToken = tokenBox.Password;
			tokenBox.ToolTip = "From @BotFather: /mybots -> your bot -> API Token.";
			Place(conn, tokenBox, 1, 1, 1);
			Place(conn, Label("Chat ID:"), 2, 0, 1);
			StackPanel chatRow = new StackPanel { Orientation = Orientation.Horizontal };
			TextBox chat = Text("TelegramChatId", 160);
			chat.Margin = new Thickness(2, 4, 8, 4);
			chat.ToolTip = "Your chat with the bot (a number), or a group ID starting with -100.";
			chatRow.Children.Add(chat);
			chatRow.Children.Add(MakeButton("Send test", (s, e) => SendTelegramTest()));
			Place(conn, chatRow, 2, 1, 1);
			p.Children.Add(Section("Connection", conn,
				"Create a bot with @BotFather to get the token, press Start in your bot, then get your chat ID. The README has pictures of each step."));

			Grid types = new Grid();
			types.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			types.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			string[,] alerts =
			{
				{ "Entries", "AlertOnEntry", "Leader opens a position: size, price, SL/TP, followers matching." },
				{ "SL / TP exits", "AlertOnExit", "Stop loss, take profit or other exit: points, $, followers matching." },
				{ "Halts", "AlertOnHalt", "A follower hit its daily loss, profit target or equity floor." },
				{ "Rejected orders", "AlertOnReject", "A copied, sync or leader order was rejected." },
				{ "Drift / sync", "AlertOnDrift", "A follower stays out of line, sync orders are sent, drift resolved." },
				{ "Kill switch", "AlertOnKill", "Kill switch used, then a check that every account is flat." },
				{ "Disconnects", "AlertOnDisconnect", "Leader or follower down 10+ s, and when it's back." }
			};
			for (int i = 0; i < alerts.GetLength(0); i++)
			{
				if (i % 2 == 0)
					types.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				StackPanel item = new StackPanel { Margin = new Thickness(0, 4, 16, 6) };
				CheckBox cb = Check(alerts[i, 0], alerts[i, 1], null);
				cb.FontWeight = FontWeights.SemiBold;
				item.Children.Add(cb);
				item.Children.Add(new TextBlock { Text = alerts[i, 2], Opacity = 0.7, Margin = new Thickness(24, 1, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 11.5 });
				Place(types, item, i / 2, i % 2, 1);
			}
			p.Children.Add(Section("Alert types", types,
				"Entry and exit alerts follow the leader's trade (one message, not one per account). Alerts that happen together are combined into one message."));
			return p;
		}

		private UIElement BuildLog()
		{
			DockPanel panel = new DockPanel();
			DockPanel head = new DockPanel { Margin = new Thickness(0, 0, 0, 4), LastChildFill = false };
			head.Children.Add(new TextBlock { Text = "Activity", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
			StackPanel right = new StackPanel { Orientation = Orientation.Horizontal };
			problemsOnly = new CheckBox { Content = "Problems only", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
				ToolTip = "Show only rejections, halts, drift, sync orders, disconnects, kill switch and errors." };
			problemsOnly.Click += (s, e) => CollectionViewSource.GetDefaultView(logLines).Refresh();
			right.Children.Add(problemsOnly);
			right.Children.Add(MakeButton("Clear", (s, e) => logLines.Clear()));
			DockPanel.SetDock(right, Dock.Right);
			head.Children.Add(right);
			DockPanel.SetDock(head, Dock.Top);
			panel.Children.Add(head);

			ICollectionView view = CollectionViewSource.GetDefaultView(logLines);
			view.Filter = o => problemsOnly == null || problemsOnly.IsChecked != true || LogBrushConverter.Severity(o as string) > 0;

			FrameworkElementFactory text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new Binding("."));
			text.SetBinding(TextBlock.ForegroundProperty, new Binding(".") { Converter = new LogBrushConverter() });
			ListBox log = new ListBox
			{
				ItemsSource = view,
				FontFamily = new FontFamily("Consolas"),
				FontSize = 11,
				ItemTemplate = new DataTemplate { VisualTree = text }
			};
			panel.Children.Add(log);
			return panel;
		}

		#endregion

		#region Summary tiles

		private void UpdateSummary()
		{
			bool running = engine.IsRunning;
			List<FollowerConfig> listed = settings.Followers.Where(f => !string.IsNullOrWhiteSpace(f.AccountName)).ToList();
			int enabled = listed.Count(f => f.Enabled);
			int active = listed.Count(f => f.Enabled && f.Status == "Active");

			// 1. copying
			if (running)
				copyingTile.Set("RUNNING", Palette.Green, engine.RunningSince.HasValue ? "since " + engine.RunningSince.Value.ToString("HH:mm") : string.Empty);
			else
				copyingTile.Set("STOPPED", Palette.Grey, "press Start copying");

			// 2. leader
			if (running && lastLeader != null)
				leaderTile.Set(lastLeader.Position, null,
					lastLeader.Name + "  ·  " + lastLeader.DayPnlText + "  ·  " + (lastLeader.Connected ? "connected" : "DISCONNECTED"),
					lastLeader.Connected ? null : Palette.Red);
			else
				leaderTile.Set(string.IsNullOrWhiteSpace(settings.LeaderAccountName) ? "none" : settings.LeaderAccountName, null,
					string.IsNullOrWhiteSpace(settings.LeaderAccountName) ? "choose a leader account" : "not running");

			// 3. followers
			followersTile.Set(running ? active + " / " + enabled : enabled.ToString(), running && active < enabled ? Palette.Orange : null,
				running ? enabled + " enabled  ·  " + (listed.Count - enabled) + " off" : "enabled  ·  " + listed.Count + " listed");

			// 4. followers' day P&L
			List<FollowerConfig> withPnl = listed.Where(f => f.HasPnl).ToList();
			if (withPnl.Count > 0)
			{
				double total = withPnl.Sum(f => f.DayPnl);
				FollowerConfig best = withPnl.OrderByDescending(f => f.DayPnl).First();
				FollowerConfig worst = withPnl.OrderBy(f => f.DayPnl).First();
				pnlTile.Set(Money(total), total > 0 ? Palette.Green : total < 0 ? Palette.Red : null,
					"best " + Money(best.DayPnl) + "  ·  worst " + Money(worst.DayPnl));
			}
			else
				pnlTile.Set("—", null, "shown while copying");

			// 5. needs attention
			int drift = listed.Count(f => f.Status != null && f.Status.StartsWith("DRIFT"));
			int halted = listed.Count(f => f.Status != null && f.Status.StartsWith("HALTED"));
			int down = listed.Count(f => f.Status == "Disconnected" || f.Status == "Account not found");
			int rejected = listed.Count(f => f.Status != null && f.Status.IndexOf("rejected", StringComparison.OrdinalIgnoreCase) >= 0);
			int issues = drift + halted + down + rejected;
			List<string> parts = new List<string>();
			if (drift > 0) parts.Add(drift + " drift");
			if (halted > 0) parts.Add(halted + " halted");
			if (down > 0) parts.Add(down + " disconnected");
			if (rejected > 0) parts.Add(rejected + " rejected");
			if (issues == 0)
				attentionTile.Set(running ? "0  ✓" : "—", running ? Palette.Green : null, running ? "all followers OK" : "shown while copying");
			else
				attentionTile.Set(issues.ToString(), halted > 0 || rejected > 0 ? Palette.Red : Palette.Orange, string.Join("  ·  ", parts));

			// 6. safety
			TimeSpan flat;
			string flatText = "Off";
			string flatSub = "auto-flatten off";
			if (settings.AutoFlattenEnabled && settings.TryGetAutoFlattenTime(out flat))
			{
				flatText = "Flat at " + DateTime.Today.Add(flat).ToString("HH:mm");
				TimeSpan left = flat - DateTime.Now.TimeOfDay;
				flatSub = left > TimeSpan.Zero ? "in " + (left.TotalHours >= 1 ? (int)left.TotalHours + "h " : string.Empty) + left.Minutes + "m" : "done for today";
			}
			safetyTile.Set(flatText, null, flatSub + "  ·  sync " + (settings.AutoSync ? "ON" : "off") + "  ·  Telegram " + (settings.TelegramEnabled ? "ON" : "off"));

			accountsTab.Header = "Accounts (" + listed.Count + ")" + (issues > 0 ? "  ⚠ " + issues : string.Empty);
		}

		private static string Money(double d)
		{
			return (d < 0 ? "-" : d > 0 ? "+" : string.Empty) + Math.Abs(d).ToString("C0", CultureInfo.GetCultureInfo("en-US"));
		}

		/// <summary>One summary tile: caption, big value, small detail line.</summary>
		private sealed class Tile
		{
			public readonly Border Root;
			private readonly TextBlock value;
			private readonly TextBlock sub;

			public Tile(string caption)
			{
				StackPanel stack = new StackPanel();
				stack.Children.Add(new TextBlock { Text = caption, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Opacity = 0.65 });
				value = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis };
				sub = new TextBlock { FontSize = 11, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
				stack.Children.Add(value);
				stack.Children.Add(sub);
				Root = new Border
				{
					Child = stack,
					Margin = new Thickness(4, 0, 4, 0),
					Padding = new Thickness(12, 8, 12, 9),
					CornerRadius = new CornerRadius(6),
					Background = Palette.TileBackground,
					BorderBrush = Palette.TileBorder,
					BorderThickness = new Thickness(1)
				};
			}

			public void Set(string valueText, Brush valueBrush, string subText, Brush subBrush = null)
			{
				value.Text = valueText;
				if (valueBrush != null) value.Foreground = valueBrush; else value.ClearValue(TextBlock.ForegroundProperty);
				sub.Text = subText;
				if (subBrush != null) sub.Foreground = subBrush; else sub.ClearValue(TextBlock.ForegroundProperty);
				Root.BorderBrush = valueBrush != null && valueBrush != Palette.Grey ? valueBrush : Palette.TileBorder;
			}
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
				"✅ Prop Copy Trader: test alert. Your alerts will arrive in this chat.",
				error => Dispatcher.InvokeAsync(() => AddLog(error == null ? "Telegram test sent. Check your chat." : "Telegram test FAILED: " + error)));
		}

		private void OnRunningChanged(bool isRunning)
		{
			startButton.Content = isRunning ? "■  Stop copying" : "▶  Start copying";
			startButton.Background = isRunning ? Palette.RunningBackground : null;
			startButton.Foreground = isRunning ? Brushes.White : null;
			if (!isRunning)
				lastLeader = null;
			foreach (UIElement el in lockWhileRunning)
				el.IsEnabled = !isRunning;
			UpdateSummary();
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
			AddLogLine(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message);
		}

		private void AddLogLine(string line)
		{
			logLines.Insert(0, line);
			while (logLines.Count > MaxLogLines)
				logLines.RemoveAt(logLines.Count - 1);
		}

		#endregion

		#region Small UI helpers

		private static Binding TwoWay(string path)
		{
			return new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
		}

		private static TextBlock Header(string text, string tooltip)
		{
			return new TextBlock { Text = text, ToolTip = tooltip };
		}

		private static DataGridTextColumn EditColumn(string header, string path, double width, string tooltip)
		{
			return new DataGridTextColumn
			{
				Header = Header(header, tooltip),
				Binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
				Width = new DataGridLength(width)
			};
		}

		private static DataGridTextColumn ReadOnlyColumn(string header, string path, double width, Binding foreground, string tooltip)
		{
			Style style = new Style(typeof(TextBlock));
			style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
			style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
			if (foreground != null)
				style.Setters.Add(new Setter(TextBlock.ForegroundProperty, foreground));
			return new DataGridTextColumn
			{
				Header = Header(header, tooltip),
				Binding = new Binding(path),
				IsReadOnly = true,
				Width = new DataGridLength(width),
				ElementStyle = style
			};
		}

		private static UIElement Section(string title, UIElement content, string description)
		{
			StackPanel s = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
			s.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
			if (content != null)
				s.Children.Add(content);
			if (!string.IsNullOrEmpty(description))
				s.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.72, Margin = new Thickness(0, 6, 0, 0) });
			return new Border
			{
				Child = s,
				Padding = new Thickness(14, 10, 14, 0),
				Margin = new Thickness(0, 0, 0, 10),
				CornerRadius = new CornerRadius(6),
				Background = Palette.TileBackground,
				BorderBrush = Palette.TileBorder,
				BorderThickness = new Thickness(1)
			};
		}

		private static ScrollViewer Scroll(UIElement content)
		{
			return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
		}

		private static void Place(Grid g, UIElement el, int row, int col, int colSpan)
		{
			Grid.SetRow(el, row);
			Grid.SetColumn(el, col);
			Grid.SetColumnSpan(el, colSpan);
			g.Children.Add(el);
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
			Button b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
			b.Click += click;
			return b;
		}

		#endregion
	}

	#region Colors and converters

	/// <summary>Colors chosen to read on both NinjaTrader's dark and light skins.</summary>
	internal static class Palette
	{
		public static readonly Brush Green = Make(0x2E, 0xA0, 0x43);
		public static readonly Brush Orange = Make(0xD9, 0x8A, 0x00);
		public static readonly Brush Red = Make(0xDA, 0x36, 0x33);
		public static readonly Brush Grey = Make(0x8B, 0x91, 0x9A);
		public static readonly Brush KillBackground = Make(0x9E, 0x1C, 0x1C);
		public static readonly Brush RunningBackground = Make(0x1F, 0x7A, 0x3A);
		public static readonly Brush TileBackground = MakeA(0x18, 0x80, 0x80, 0x80);
		public static readonly Brush TileBorder = MakeA(0x40, 0x80, 0x80, 0x80);

		private static Brush Make(byte r, byte g, byte b) { return MakeA(0xFF, r, g, b); }

		private static Brush MakeA(byte a, byte r, byte g, byte b)
		{
			SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
			brush.Freeze();
			return brush;
		}
	}

	/// <summary>Status text -> green / orange / red / grey.</summary>
	internal sealed class StatusBrushConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			string s = value as string ?? string.Empty;
			if (s.StartsWith("HALTED") || s.IndexOf("rejected", StringComparison.OrdinalIgnoreCase) >= 0)
				return Palette.Red;
			if (s.StartsWith("DRIFT") || s == "Disconnected" || s == "Account not found")
				return Palette.Orange;
			if (s == "Active" || s == "Ready" || s == "Copying")
				return Palette.Green;
			return Palette.Grey;
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
	}

	/// <summary>Adds a dot in front of the status so the colour is visible at a glance.</summary>
	internal sealed class StatusTextConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			string s = value as string;
			return string.IsNullOrEmpty(s) ? string.Empty : "●  " + s;
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
	}

	/// <summary>P&L number -> green (profit) / red (loss) / default.</summary>
	internal sealed class PnlBrushConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			double d = value is double ? (double)value : 0;
			return d > 0 ? Palette.Green : d < 0 ? Palette.Red : DependencyProperty.UnsetValue;
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
	}

	/// <summary>Disabled follower rows are dimmed.</summary>
	internal sealed class EnabledOpacityConverter : IValueConverter
	{
		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			return value is bool && (bool)value ? 1.0 : 0.55;
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
	}

	/// <summary>Colours log lines by severity; also used by the "Problems only" filter.</summary>
	internal sealed class LogBrushConverter : IValueConverter
	{
		private static readonly string[] RedWords = { "REJECTED", "HALTED", "FAILED", "ERROR", "KILL", "still open" };
		private static readonly string[] OrangeWords = { "DRIFT", "SYNC", "disconnected", "not found", "Flatten", "not copied", "leftover" };

		/// <summary>2 = problem, 1 = warning, 0 = normal.</summary>
		public static int Severity(string line)
		{
			if (string.IsNullOrEmpty(line))
				return 0;
			foreach (string w in RedWords)
				if (line.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)
					return 2;
			foreach (string w in OrangeWords)
				if (line.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)
					return 1;
			return 0;
		}

		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			int s = Severity(value as string);
			return s == 2 ? Palette.Red : s == 1 ? Palette.Orange : DependencyProperty.UnsetValue;
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
	}

	#endregion
}
