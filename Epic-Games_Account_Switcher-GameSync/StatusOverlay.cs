using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// A small "the add-on is working" panel at the top center of the game's screen (user decision 2026-12-05), shown
    /// during any refresh or fix: what it is doing now, a percentage and the stop key. It is click-through, never takes
    /// focus, sends nothing to the game, and is hidden from screen capture so the add-on's own screen reading (and screen
    /// recordings) never see it.
    /// </summary>
    public sealed class StatusOverlay : Window
    {
        private readonly TextBlock _title = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _percent = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(12, 0, 0, 0) };
        private readonly TextBlock _status = new TextBlock { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
        private readonly TextBlock _hint = new TextBlock { FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
        private readonly ProgressBar _bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, BorderThickness = new Thickness(0), Margin = new Thickness(0, 8, 0, 0) };

        /// <summary>False when Windows could not hide the panel from screen capture: it must then stay hidden while the add-on reads the screen.</summary>
        public bool HiddenFromCapture { get; private set; }

        public StatusOverlay(bool hideFromCapture = true)
        {
            _hideFromCapture = hideFromCapture;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            IsHitTestVisible = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            Title = L.T("Compare Fortnite Settings is working");

            var dot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Shape.FillProperty, "SuccessBackground");
            // A slow, calm pulse: noticeable without flashing.
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });

            _title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextForeground");
            _percent.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBackground");
            _status.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextForeground");
            _hint.SetResourceReference(TextBlock.ForegroundProperty, "SubTextForeground");
            _bar.SetResourceReference(Control.ForegroundProperty, "SuccessBackground");
            _bar.SetResourceReference(Control.BackgroundProperty, "BtnBackground");

            var head = new DockPanel();
            DockPanel.SetDock(_percent, Dock.Right);
            head.Children.Add(_percent);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(dot);
            left.Children.Add(_title);
            head.Children.Add(left);

            var stack = new StackPanel();
            stack.Children.Add(head);
            stack.Children.Add(_status);
            stack.Children.Add(_bar);
            stack.Children.Add(_hint);

            var panel = new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 10, 16, 10),
                BorderThickness = new Thickness(1.5),
                Width = 460,
                Child = stack
            };
            panel.SetResourceReference(Border.BackgroundProperty, "OverlayBackground");
            panel.SetResourceReference(Border.BorderBrushProperty, "SuccessBackground");
            Content = panel;
            SizeChanged += (s, e) => Place();
        }

        private readonly bool _hideFromCapture;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            HiddenFromCapture = _hideFromCapture && SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
            if (_hideFromCapture && !HiddenFromCapture)
                Globals.WriteToLog("[GAMESYNC] The status panel could not be hidden from screen capture (error " + Marshal.GetLastWin32Error() + "); it stays off while the game is read.");
        }

        public void Update(string title, string status, double percent, string hint)
        {
            _title.Text = title ?? "";
            _status.Text = status ?? "";
            var p = Math.Max(0, Math.Min(100, percent));
            _bar.Value = p;
            _percent.Text = ((int)Math.Round(p)) + "%";
            _hint.Text = hint ?? "";
            if (!IsVisible) Show();
            Place();
        }

        /// <summary>Top center of the game window when Fortnite is open, else of the main screen (physical pixels).</summary>
        public void Place()
        {
            if (!IsVisible) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int left, top, width;
            var game = GameCapture.FindGame();
            if (game != null && !game.IsMinimized && game.Width > 200) { left = game.Left; top = game.Top; width = game.Width; }
            else
            {
                var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                left = screen.Left; top = screen.Top; width = screen.Width;
            }
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
            var x = left + Math.Max(0, (width - w) / 2);
            var y = top + (int)Math.Round(14 * dpi.DpiScaleY);
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOACTIVATE | SWP_NOSIZE | SWP_SHOWWINDOW);
        }

        /// <summary>
        /// Developer check (--overlay-demo &lt;seconds&gt; [visible]): shows the panel counting up at the top center of the main
        /// screen and compares screen captures of that spot taken before and while it shows. Exit code 0 = as expected (not seen
        /// by screen capture; with "visible": seen, for screenshots of its look), 3 = not as expected.
        /// </summary>
        public static void Demo(int seconds, bool visibleToCapture, Action<int> exit)
        {
            var overlay = new StatusOverlay(!visibleToCapture);
            new WindowInteropHelper(overlay).EnsureHandle();
            var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            var dpi = VisualTreeHelper.GetDpi(overlay);
            // GameCapture.Capture needs at least 320 x 200.
            int w = Math.Max(320, (int)(470 * dpi.DpiScaleX)), h = Math.Max(200, (int)(130 * dpi.DpiScaleY));
            var spot = new GameCapture.GameWindow { Left = screen.Left + (screen.Width - w) / 2, Top = screen.Top, Width = w, Height = h };
            var before = GameCapture.Capture(spot)?.Fingerprint();
            var started = DateTime.UtcNow;
            void Draw()
            {
                var p = Math.Min(100, (DateTime.UtcNow - started).TotalSeconds * 100 / Math.Max(1, seconds));
                overlay.Update("Account Switcher · Fixing Fortnite settings", "Main (1 of 3): changing 2 settings…", p, "about 4 min left   ·   Ctrl + Alt + End stops");
            }
            Draw();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            long? during = null;
            timer.Tick += (s, e) =>
            {
                Draw();
                var elapsed = (DateTime.UtcNow - started).TotalSeconds;
                if (during == null && elapsed > 1.5) during = GameCapture.Capture(spot)?.Fingerprint();
                if (elapsed < seconds) return;
                timer.Stop();
                overlay.Close();
                if (before == null || during == null) { Globals.WriteToLog("[GAMESYNC] Overlay demo: the screen could not be captured."); exit(3); return; }
                var seen = before != during;
                Globals.WriteToLog("[GAMESYNC] Overlay demo: hidden from capture = " + overlay.HiddenFromCapture + ", capture changed while shown = " + seen);
                exit(visibleToCapture ? (seen ? 0 : 3) : (overlay.HiddenFromCapture && !seen ? 0 : 3));
            };
            timer.Start();
        }

        #region Win32 (own window only)
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040;
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
        #endregion
    }
}
