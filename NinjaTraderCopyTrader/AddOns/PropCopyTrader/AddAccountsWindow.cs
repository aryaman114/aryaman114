#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NinjaTrader.Gui.Tools;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	/// <summary>One account in the Add accounts list.</summary>
	public class AccountChoice : NotifyBase
	{
		private bool isChecked;
		public string Name { get; set; }
		public bool IsChecked { get { return isChecked; } set { SetField(ref isChecked, value); } }
	}

	/// <summary>Picks many follower accounts at once, with a filter such as "PA-" or "50K".</summary>
	public class AddAccountsWindow : NTWindow
	{
		private readonly ObservableCollection<AccountChoice>	choices = new ObservableCollection<AccountChoice>();
		private readonly ICollectionView						view;
		private readonly TextBox								filterBox;
		private readonly TextBlock								countText;
		private readonly CheckBox								copyRules;

		/// <summary>Accounts the user ticked, in name order. Empty if cancelled.</summary>
		public List<string> SelectedAccounts { get; private set; }

		/// <summary>True when new rows should take the rules of the row selected in the main window.</summary>
		public bool CopyRulesFromTemplate { get { return copyRules.IsChecked == true; } }

		/// <param name="available">Accounts that are not already the leader or a follower.</param>
		/// <param name="templateName">Account name of the selected row, or null when no row is selected.</param>
		public AddAccountsWindow(IEnumerable<string> available, string templateName)
		{
			Caption				= "Add follower accounts";
			Width				= 420;
			Height				= 560;
			SelectedAccounts	= new List<string>();

			foreach (string name in available)
				choices.Add(new AccountChoice { Name = name });
			foreach (AccountChoice choice in choices)
				choice.PropertyChanged += delegate { UpdateCount(); };

			view		= CollectionViewSource.GetDefaultView(choices);
			view.Filter	= Matches;

			Grid root = new Grid { Margin = new Thickness(8) };
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			// Row 0: filter
			DockPanel filterRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
			TextBlock filterLabel = new TextBlock { Text = "Filter:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
			DockPanel.SetDock(filterLabel, Dock.Left);
			filterRow.Children.Add(filterLabel);
			filterBox = new TextBox { ToolTip = "Show only accounts whose name contains this text, e.g. PA- or 50K. Separate several with spaces." };
			filterBox.TextChanged += delegate { view.Refresh(); };
			filterRow.Children.Add(filterBox);
			Grid.SetRow(filterRow, 0);
			root.Children.Add(filterRow);

			// Row 1: select / clear
			StackPanel selectRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
			Button selectShown = SmallButton("Tick all shown");
			selectShown.Click += delegate { SetShown(true); };
			Button clearShown = SmallButton("Untick all shown");
			clearShown.Click += delegate { SetShown(false); };
			countText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
			selectRow.Children.Add(selectShown);
			selectRow.Children.Add(clearShown);
			selectRow.Children.Add(countText);
			Grid.SetRow(selectRow, 1);
			root.Children.Add(selectRow);

			// Row 2: the account list
			ListBox list = new ListBox { ItemsSource = view };
			FrameworkElementFactory box = new FrameworkElementFactory(typeof(CheckBox));
			box.SetBinding(CheckBox.IsCheckedProperty, new Binding("IsChecked") { Mode = BindingMode.TwoWay });
			box.SetBinding(ContentControl.ContentProperty, new Binding("Name"));
			list.ItemTemplate = new DataTemplate { VisualTree = box };
			Grid.SetRow(list, 2);
			root.Children.Add(list);

			// Row 3: template option
			copyRules = new CheckBox
			{
				Margin		= new Thickness(0, 6, 0, 0),
				IsEnabled	= templateName != null,
				IsChecked	= templateName != null,
				Content		= templateName != null
					? "Copy ratio and risk rules from " + templateName
					: "Select a row first to copy its rules to the new accounts"
			};
			Grid.SetRow(copyRules, 3);
			root.Children.Add(copyRules);

			// Row 4: OK / Cancel
			StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
			Button ok = SmallButton("Add");
			ok.IsDefault = true;
			ok.Click += delegate
			{
				SelectedAccounts = choices.Where(c => c.IsChecked).Select(c => c.Name).ToList();
				DialogResult = true;
			};
			Button cancel = SmallButton("Cancel");
			cancel.IsCancel = true;
			buttons.Children.Add(ok);
			buttons.Children.Add(cancel);
			Grid.SetRow(buttons, 4);
			root.Children.Add(buttons);

			Content = root;
			UpdateCount();
			Loaded += delegate { filterBox.Focus(); };
		}

		private bool Matches(object item)
		{
			AccountChoice choice = item as AccountChoice;
			if (choice == null)
				return false;
			string[] words = (filterBox == null ? string.Empty : filterBox.Text)
				.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
			return words.Length == 0 || words.Any(w => choice.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
		}

		private void SetShown(bool value)
		{
			foreach (object item in view)
				((AccountChoice)item).IsChecked = value;
		}

		private void UpdateCount()
		{
			if (countText != null)
				countText.Text = choices.Count(c => c.IsChecked) + " of " + choices.Count + " ticked";
		}

		private static Button SmallButton(string text)
		{
			return new Button { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
		}
	}
}
