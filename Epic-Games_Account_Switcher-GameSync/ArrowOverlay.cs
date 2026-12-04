using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// A see-through, click-through window over the game that draws an arrow next to the setting to change, with
    /// "Change to: X". It never takes focus or mouse clicks, and it sends nothing to the game.
    /// </summary>
    public sealed class ArrowOverlay : Window
    {
        private readonly Canvas _canvas = new Canvas();
        private readonly Path _arrow;
        private readonly Border _label;
        private readonly TextBlock _labelText = new TextBlock { FontSize = 18, FontWeight = FontWeights.Bold };

        public ArrowOverlay()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            Content = _canvas;

            _labelText.SetResourceReference(TextBlock.ForegroundProperty, "ArrowBrush");
            _label = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 4, 10, 4), Child = _labelText };
            _label.SetResourceReference(Border.BackgroundProperty, "ArrowLabelBackground");
            // Arrow pointing left, at the value.
            _arrow = new Path { Data = Geometry.Parse("M 0,20 L 26,0 L 26,12 L 70,12 L 70,28 L 26,28 L 26,40 Z"), StrokeThickness = 2 };
            _arrow.SetResourceReference(Shape.FillProperty, "ArrowBrush");
            _arrow.Stroke = Brushes.Black;
            _canvas.Children.Add(_arrow);
            _canvas.Children.Add(_label);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        }

        /// <summary>Covers the game's area and points at the row's value (all in physical screen pixels).</summary>
        public void PointAt(GameCapture.GameWindow game, SettingRow row)
        {
            if (!IsVisible) Show();
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, game.Left, game.Top, game.Width, game.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);

            // Physical pixels -> this window's units.
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX, sy = dpi.DpiScaleY;
            var x = (row.ValueRight - game.Left) / sx + 14;
            var y = ((row.ValueTop + row.ValueBottom) / 2 - game.Top) / sy - 20;
            Canvas.SetLeft(_arrow, x);
            Canvas.SetTop(_arrow, y);
            _labelText.Text = Epic_Games_Account_Switcher_Globals.L.T("Change {0} here", row.Label);
            Canvas.SetLeft(_label, x + 80);
            Canvas.SetTop(_label, y + 4);
        }

        #region Win32 (own window only)
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        #endregion
    }
}
