// Prop Copy Trader for NinjaTrader 8 - icon drawn in code (no image files to install).
// A green "leader" dot fanning out to three blue "follower" dots on a dark rounded tile.

#region Using declarations
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.PropCopyTrader
{
	public static class CopyTraderIcon
	{
		private const double Canvas = 32;

		/// <summary>Vector icon on a 32 x 32 canvas. Frozen, so any UI thread can use it.</summary>
		public static DrawingImage CreateDrawing()
		{
			DrawingGroup group = new DrawingGroup();

			// tile
			group.Children.Add(new GeometryDrawing(Brush(0x1E, 0x2A, 0x38), null,
				new RectangleGeometry(new Rect(0, 0, Canvas, Canvas), 7, 7)));

			// leader -> follower connectors
			Pen line = new Pen(Brush(0x8F, 0xB8, 0xE0), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
			foreach (double y in new[] { 8.0, 16.0, 24.0 })
				group.Children.Add(new GeometryDrawing(null, line, new LineGeometry(new Point(10, 16), new Point(23, y))));

			// leader
			group.Children.Add(new GeometryDrawing(Brush(0x2E, 0xAD, 0x5B), null, new EllipseGeometry(new Point(9, 16), 5, 5)));

			// followers
			Brush follower = Brush(0x4F, 0xA3, 0xFF);
			foreach (double y in new[] { 8.0, 16.0, 24.0 })
				group.Children.Add(new GeometryDrawing(follower, null, new EllipseGeometry(new Point(24, y), 3.5, 3.5)));

			DrawingImage image = new DrawingImage(group);
			image.Freeze();
			return image;
		}

		/// <summary>Bitmap version (for Window.Icon, which needs a bitmap for the taskbar).</summary>
		public static BitmapSource CreateBitmap(int size)
		{
			DrawingImage drawing = CreateDrawing();
			DrawingVisual visual = new DrawingVisual();
			using (DrawingContext dc = visual.RenderOpen())
			{
				dc.PushTransform(new ScaleTransform(size / Canvas, size / Canvas));
				dc.DrawDrawing(drawing.Drawing);
				dc.Pop();
			}

			RenderTargetBitmap bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(visual);
			BitmapFrame frame = BitmapFrame.Create(bitmap);
			frame.Freeze();
			return frame;
		}

		/// <summary>16 x 16 image for a menu item's Icon.</summary>
		public static Image CreateMenuImage()
		{
			return new Image { Source = CreateDrawing(), Width = 16, Height = 16, Stretch = Stretch.Uniform };
		}

		private static SolidColorBrush Brush(byte r, byte g, byte b)
		{
			SolidColorBrush brush = new SolidColorBrush(Color.FromRgb(r, g, b));
			brush.Freeze();
			return brush;
		}
	}
}
