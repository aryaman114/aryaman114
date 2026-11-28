//
// CrtDrawings - shows the drawings of CrtStrategy on any other chart of the same instrument
//
// NinjaTrader lets a strategy draw only on the chart it runs on. Run CrtStrategy on ONE chart (for example the
// 5 minute chart) and add this indicator to your other charts of the same instrument (15 minute, 4H, ...):
// they then show the same CRT range / sweep boxes, MSS lines, breaker blocks, FVGs with their 0.5 lines,
// entry / stop / target lines, "no entry" labels and the status box, and follow the strategy live.
//
// The indicator does not trade and does not calculate anything itself.
//
// Install: copy this file to  Documents\NinjaTrader 8\bin\Custom\Indicators\  (CrtStrategy.cs must be installed
//          too), then press F5 in the NinjaScript Editor.
//
#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
using NinjaTrader.NinjaScript.Strategies;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public class CrtDrawings : Indicator
	{
		private const string Prefix = "CRTV_";
		private long version = -1;
		private readonly HashSet<string> drawn = new HashSet<string>();
		private readonly Dictionary<string, Brush> brushes = new Dictionary<string, Brush>();

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = @"Shows the drawings of CrtStrategy (running on another chart of the same instrument) on this chart: 5 minute, 15 minute, 4H or any other timeframe. Does not trade.";
				Name = "CrtDrawings";
				Calculate = Calculate.OnPriceChange;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = false;
				ShowStatusBox = true;
			}
		}

		protected override void OnBarUpdate()
		{
			if (CurrentBar < 0 || Instrument == null) return;
			Refresh();
		}

		// Copies the strategy's drawings onto this chart when they changed since the last look.
		private void Refresh()
		{
			string status;
			List<CrtDrawingHub.Item> items = CrtDrawingHub.Read(Instrument.MasterInstrument.Name, ref version, out status);
			if (items == null) return;

			HashSet<string> now = new HashSet<string>();
			foreach (CrtDrawingHub.Item it in items)
			{
				string tag = Prefix + it.Tag;
				now.Add(tag);
				Brush brush = GetBrush(it.Brush);
				if (it.Kind == "R")
					Draw.Rectangle(this, tag, false, it.T1, it.Y1, it.T2, it.Y2, brush, brush, it.Opacity);
				else if (it.Kind == "L")
					Draw.Line(this, tag, false, it.T1, it.Y1, it.T2, it.Y2, brush, it.Dash, it.Width);
				else if (it.Kind == "T")
					Draw.Text(this, tag, false, it.Text, it.T1, it.Y1, it.YOffset, brush, new SimpleFont("Arial", it.FontSize),
						it.Align, Brushes.Transparent, Brushes.Transparent, 0);
			}
			foreach (string tag in drawn)
				if (!now.Contains(tag)) RemoveDrawObject(tag);
			drawn.Clear();
			drawn.UnionWith(now);

			if (ShowStatusBox && !string.IsNullOrEmpty(status))
				Draw.TextFixed(this, Prefix + "status", status, TextPosition.TopLeft);
		}

		private Brush GetBrush(string text)
		{
			Brush b;
			if (text == null) text = "";
			if (brushes.TryGetValue(text, out b)) return b;
			try { b = Serialize.StringToBrush(text); }
			catch { b = null; }
			if (b == null) b = Brushes.Gray;
			if (b.CanFreeze && !b.IsFrozen) b.Freeze();
			brushes[text] = b;
			return b;
		}

		#region Properties

		[Display(Name = "Show status box", Description = "The strategy's status text (setup, orders, last result) at the top left.", Order = 1, GroupName = "Display")]
		public bool ShowStatusBox { get; set; }

		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private CrtDrawings[] cacheCrtDrawings;
		public CrtDrawings CrtDrawings()
		{
			return CrtDrawings(Input);
		}

		public CrtDrawings CrtDrawings(ISeries<double> input)
		{
			if (cacheCrtDrawings != null)
				for (int idx = 0; idx < cacheCrtDrawings.Length; idx++)
					if (cacheCrtDrawings[idx] != null &&  cacheCrtDrawings[idx].EqualsInput(input))
						return cacheCrtDrawings[idx];
			return CacheIndicator<CrtDrawings>(new CrtDrawings(), input, ref cacheCrtDrawings);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.CrtDrawings CrtDrawings()
		{
			return indicator.CrtDrawings(Input);
		}

		public Indicators.CrtDrawings CrtDrawings(ISeries<double> input )
		{
			return indicator.CrtDrawings(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.CrtDrawings CrtDrawings()
		{
			return indicator.CrtDrawings(Input);
		}

		public Indicators.CrtDrawings CrtDrawings(ISeries<double> input )
		{
			return indicator.CrtDrawings(input);
		}
	}
}

#endregion
