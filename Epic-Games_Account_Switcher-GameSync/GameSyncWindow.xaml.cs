using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    public partial class GameSyncWindow : Window
    {
        private readonly GameSyncViewModel _vm;
        private bool _closeApproved;

        private const int StopHotkeyId = 0x4553;
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_NOREPEAT = 0x4000, VK_END = 0x23;
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        private HwndSource _source;
        private bool _hotkeyRegistered;

        private StatusOverlay _overlay;
        private readonly DispatcherTimer _overlayPlacer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        public GameSyncWindow()
        {
            InitializeComponent();
            _vm = new GameSyncViewModel(App.IsDevMode);
            DataContext = _vm;
            _vm.CloseRequested += () => { _closeApproved = true; Close(); };
            _vm.RunFinished += (title, message, problem) => DoneAlert.Show(new WindowInteropHelper(this).Handle, title, message, problem);
            _vm.PropertyChanged += OnViewModelChanged;
            _overlayPlacer.Tick += (s, e) => _overlay?.Place();
            Loaded += async (s, e) => await _vm.StartAsync();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(GameSyncViewModel.IsRunning):
                    UpdateStopHotkey();
                    UpdateOverlay();
                    break;
                case nameof(GameSyncViewModel.ProgressPhase):
                case nameof(GameSyncViewModel.ProgressPercent):
                case nameof(GameSyncViewModel.TimeLeftText):
                case nameof(GameSyncViewModel.StatusText):
                    if (_vm.IsRunning) UpdateOverlay();
                    break;
            }
        }

        private void UpdateOverlay()
        {
            if (!_vm.IsRunning)
            {
                _overlayPlacer.Stop();
                _overlay?.Hide();
                return;
            }
            try
            {
                if (_overlay == null)
                {
                    _overlay = new StatusOverlay();
                    new WindowInteropHelper(_overlay).EnsureHandle();
                }
                var readsScreen = _vm.CurrentRunKind == GameSyncViewModel.RunKind.Fix || _vm.CurrentRunKind == GameSyncViewModel.RunKind.Undo;
                if (readsScreen && !_overlay.HiddenFromCapture) { _overlay.Hide(); return; }
                var hint = string.IsNullOrEmpty(_vm.TimeLeftText) ? "" : _vm.TimeLeftText + "   ·   ";
                hint += L.T("{0} stops", GameSyncViewModel.StopKeyText);
                if (readsScreen) hint += "   ·   " + L.T("hands off the mouse and keyboard");
                var status = _vm.ProgressPhase;
                if (_vm.StatusIsProblem || string.IsNullOrEmpty(status)) status = _vm.StatusText;
                _overlay.Update(L.T("Account Switcher · {0}", _vm.RunTitle), status, _vm.ProgressPercent, hint);
                if (!_overlayPlacer.IsEnabled) _overlayPlacer.Start();
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] The status panel could not be shown", ex);
                _overlayPlacer.Stop();
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _source?.AddHook(WndProc);
        }

        private void UpdateStopHotkey()
        {
            if (_source == null) return;
            if (_vm.IsRunning && !_hotkeyRegistered)
            {
                _hotkeyRegistered = RegisterHotKey(_source.Handle, StopHotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_END);
                if (!_hotkeyRegistered) Globals.WriteToLog("[GAMESYNC] The stop key could not be registered (another program uses it). Error " + Marshal.GetLastWin32Error());
            }
            else if (!_vm.IsRunning && _hotkeyRegistered)
            {
                UnregisterHotKey(_source.Handle, StopHotkeyId);
                _hotkeyRegistered = false;
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == StopHotkeyId)
            {
                Globals.WriteToLog("[GAMESYNC] Stop key pressed.");
                _vm.StopFromHotkey();
                handled = true;
            }
            return IntPtr.Zero;
        }

        public void ShowFromOtherInstance()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Show();
            Activate();
            Topmost = true;
            Topmost = false;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            if (!_closeApproved && !_vm.CanCloseNow())
            {
                e.Cancel = true;
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                return;
            }
            _vm.Stop();
            if (_hotkeyRegistered && _source != null) { UnregisterHotKey(_source.Handle, StopHotkeyId); _hotkeyRegistered = false; }
        }


        private void KeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!(sender is FrameworkElement box) || !(box.DataContext is KeySlotVm slot)) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.ImeProcessed || key == Key.DeadCharProcessed || key == Key.None) return;
            e.Handled = true;
            if (key == Key.Escape) { box.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)); return; }
            slot.Pressed(KeyNames.FromWpf(key.ToString()));
        }

        private void NumberBox_LostFocus(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.DataContext as SetRowVm)?.CommitNumber();

        private void NumberBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) ((sender as FrameworkElement)?.DataContext as SetRowVm)?.CommitNumber();
        }

        protected override void OnClosed(EventArgs e)
        {
            _overlayPlacer.Stop();
            _overlay?.Close();
            _overlay = null;
            DoneAlert.Dispose();
            KeepAwake.End();
            base.OnClosed(e);
        }
    }
}
