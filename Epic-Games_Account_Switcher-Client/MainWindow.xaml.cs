using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Epic_Games_Account_Switcher_Globals;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Epic_Games_Account_Switcher_Client
{
    public partial class MainWindow : Window
    {
        public MainViewModel ViewModel { get; set; }
        private Task<Dictionary<string, string>> _rankLookup;
        private DateTime _rankLookupUtc;

        private async void RankTip_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBlock { DataContext: Account account } tip || string.IsNullOrWhiteSpace(account.Id)) return;
            tip.Text = L.T("Checking local rank records…");
            if (_rankLookup == null || DateTime.UtcNow - _rankLookupUtc > TimeSpan.FromSeconds(30))
            {
                var ids = ViewModel.Accounts.Select(a => a.Id).ToList();
                _rankLookupUtc = DateTime.UtcNow;
                _rankLookup = Task.Run(() => FortniteRanks.RecentRanks(ids));
            }
            var ranks = await _rankLookup;
            if (ReferenceEquals(account, tip.DataContext))
                tip.Text = ranks.TryGetValue(account.Id, out var rank) ? rank : L.T("Rank unavailable in recent game logs.");
        }

        private Point _dragStartPoint;
        private DateTime _mouseDownTimestamp;
        private Account _draggedAccount;
        private ListBoxItem _draggedContainer;
        private List<Account> _orderBeforeDrag = new List<Account>();
        private bool _didPreviewReorder;
        private bool _isDragInProgress;
        private DateTime _lastPreviewMoveAt = DateTime.MinValue;
        private int _lastPreviewIndex = -1;
        private ListBoxItem _dropPreviewContainer;
        private DispatcherTimer _unsavedLoginTimer;
        private DispatcherTimer _clockTimer;
        private bool _isUnsavedLoginScanRunning;
        private Forms.NotifyIcon _notifyIcon;
        private bool _isExplicitExit;
        private bool _isForcedExit;
        private bool _exitWhenIdle;
        private DateTime _settingsClosedAt = DateTime.MinValue;
        private Button _settingsOpenedFrom;
        private IInputElement _focusBeforeBusy;
        private LauncherFrameController _launcherFrame;
        private DateTime _busyEndedAt = DateTime.MinValue;

        internal bool IsLauncherRestartExpected(bool userRequestedClose) => (ViewModel != null && ViewModel.IsBusy)
            || AccountService.SessionOperationLock.CurrentCount == 0
            || EmbeddedLoginWindow.IsAnyOpen
            || ExternalAutomation.IsRunning(App.IsDevMode)
            || (!userRequestedClose && (DateTime.UtcNow < _launcherStartExpectedUntil
                || DateTime.UtcNow - _busyEndedAt < TimeSpan.FromSeconds(12)));

        private DateTime _launcherStartExpectedUntil = DateTime.MinValue;
        private DispatcherTimer _activeAccountTimer;
        private bool _initialized;

        public MainWindow()
        {
            InitializeComponent();
            ViewModel = new MainViewModel();
            DataContext = ViewModel;
            ViewModel.RequestCapture += ViewModel_RequestCapture;
            ViewModel.OnAccountsChanged += UpdateTrayContextMenu;
            ViewModel.OnAccountsChanged += () => ViewModel.RefreshFrameAccounts();
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            ViewModel.SwitchCompleted += ViewModel_SwitchCompleted;
            ViewModel.ActiveAccountChanged += () => { UpdateTrayToolTip(); UpdateTrayContextMenu(); };
            ThemeManager.ThemeApplied += OnThemeApplied;
            SettingsPopup.CustomPopupPlacementCallback = (popupSize, targetSize, offset) =>
                new[] { new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, targetSize.Height), PopupPrimaryAxis.Horizontal) };
            Activated += (s, e) => _launcherFrame?.OnActivated();
            Loaded += MainWindow_Loaded;
            if (AppSettings.Instance.ExperimentalLauncherFrame && !App.StartedFromWindowsStartup) Opacity = 0;
            SizeChanged += (s, e) => UpdateZoomFitLimit();
            if (!ApplySavedWindowPlacement(AppSettings.Instance)) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        #region Window chrome: maximize inside the work area, zoom that always fits

        private const int WM_GETMINMAXINFO = 0x0024;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const double MinDashboardWidth = 700;
        private const double MinDashboardHeight = 460;
        private const double TitleBarHeight = 40;

        [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(ChromeWndProc);
            if (AppSettings.Instance.WindowMaximized) WindowState = WindowState.Maximized;
            UpdateMaximizeButton();
        }

        private IntPtr ChromeWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_GETMINMAXINFO) ConstrainMaximizedBounds(hwnd, lParam);
            return IntPtr.Zero;
        }

        private static void ConstrainMaximizedBounds(IntPtr hwnd, IntPtr lParam)
        {
            try
            {
                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return;
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                if (!GetMonitorInfo(monitor, ref info)) return;
                var mmi = (MinMaxInfo)Marshal.PtrToStructure(lParam, typeof(MinMaxInfo));
                mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
                mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
                mmi.MaxSize.X = info.Work.Right - info.Work.Left;
                mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top;
                Marshal.StructureToPtr(mmi, lParam, true);
            }
            catch { }
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void UpdateMaximizeButton()
        {
            var maximized = WindowState == WindowState.Maximized;
            MaximizeButton.Content = maximized ? "" : "";
            MaximizeButton.ToolTip = maximized ? L.T("Restore down") : L.T("Maximize");
            AutomationProperties.SetName(MaximizeButton, maximized ? L.T("Restore window") : L.T("Maximize window"));
            WindowResizeGrip.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateZoomFitLimit()
        {
            if (ViewModel == null || ActualWidth <= 0 || ActualHeight <= TitleBarHeight) return;
            var fit = Math.Min(ActualWidth / MinDashboardWidth, (ActualHeight - TitleBarHeight) / MinDashboardHeight);
            ViewModel.ZoomFitLimit = Math.Floor(fit * 100) / 100;
        }

        private static void ApplyMenuZoom(ContextMenu menu)
        {
            if (menu == null) return;
            var zoom = DialogWindowHelper.PopupZoom;
            menu.LayoutTransform = zoom > 1.01 ? new ScaleTransform(zoom, zoom) : Transform.Identity;
        }

        private void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            ApplyMenuZoom((sender as FrameworkElement)?.ContextMenu);
        }

        #endregion

        #region Keyboard: arrow keys move from card to card

        private void AccountsList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key != Key.Left && e.Key != Key.Right && e.Key != Key.Up && e.Key != Key.Down && e.Key != Key.Home && e.Key != Key.End) return;
            var item = FindAncestor<ListBoxItem>(Keyboard.FocusedElement as DependencyObject);
            if (item == null || !ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), AccountsList)) return;

            var index = AccountsList.ItemContainerGenerator.IndexFromContainer(item);
            var count = AccountsList.Items.Count;
            if (index < 0 || count == 0) return;
            int target;
            switch (e.Key)
            {
                case Key.Left: target = index - 1; break;
                case Key.Right: target = index + 1; break;
                case Key.Home: target = 0; break;
                case Key.End: target = count - 1; break;
                default: target = FindCardInNextRow(index, e.Key == Key.Up ? -1 : 1); break;
            }
            e.Handled = true;
            if (target < 0 || target >= count || target == index) return;
            FocusCard(target);
        }

        private bool FocusCard(int index)
        {
            var container = AccountsList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
            var card = container?.Template?.FindName("CardButton", container) as Button;
            if (card == null) return false;
            container.BringIntoView();
            return card.Focus();
        }

        private int FindCardInNextRow(int index, int direction)
        {
            var current = AccountsList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
            if (current == null) return -1;
            var origin = current.TranslatePoint(new Point(0, 0), AccountsList);
            var best = -1;
            var bestRowDistance = double.MaxValue;
            var bestColumnDistance = double.MaxValue;
            for (var i = 0; i < AccountsList.Items.Count; i++)
            {
                var other = AccountsList.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
                if (other == null) continue;
                var position = other.TranslatePoint(new Point(0, 0), AccountsList);
                var rowOffset = (position.Y - origin.Y) * direction;
                if (rowOffset < 1) continue;
                var columnOffset = Math.Abs(position.X - origin.X);
                if (rowOffset < bestRowDistance - 1 || (Math.Abs(rowOffset - bestRowDistance) <= 1 && columnOffset < bestColumnDistance))
                {
                    best = i;
                    bestRowDistance = rowOffset;
                    bestColumnDistance = columnOffset;
                }
            }
            return best;
        }

        #endregion

        private void Notify(string title, string text, Forms.ToolTipIcon icon)
        {
            if (!IsVisible && _notifyIcon != null) ShowTrayNotice(title, text, icon);
            else ViewModel.ShowToast(text);
        }

        private void ViewModel_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.IsBusy):
                    OnBusyChanged(ViewModel.IsBusy);
                    break;
                case nameof(MainViewModel.ToastMessage):
                case nameof(MainViewModel.IsToastVisible):
                    if (ViewModel.IsToastVisible) AnnounceLiveRegion(ToastText);
                    break;
                case nameof(MainViewModel.BusyStatus):
                    if (ViewModel.IsBusy) AnnounceLiveRegion(BusyStatusText);
                    break;
                case nameof(MainViewModel.ShowUnsavedLoginBanner):
                    if (ViewModel.ShowUnsavedLoginBanner) AnnounceLiveRegion(UnsavedBanner);
                    break;
                case nameof(MainViewModel.IsUpdateBannerVisible):
                    if (ViewModel.IsUpdateBannerVisible) AnnounceLiveRegion(UpdateBanner);
                    break;
                case nameof(MainViewModel.Accounts):
                    UpdateTrayToolTip();
                    break;
            }
        }

        private void AnnounceLiveRegion(UIElement element)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var peer = UIElementAutomationPeer.FromElement(element) ?? UIElementAutomationPeer.CreatePeerForElement(element);
                    peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                }
                catch { }
            }), DispatcherPriority.Background);
        }

        private void OnBusyChanged(bool busy)
        {
            if (!busy) _busyEndedAt = DateTime.UtcNow;
            if (busy)
            {
                _launcherFrame?.RememberLauncherBounds();
                _focusBeforeBusy = Keyboard.FocusedElement;
                Dispatcher.BeginInvoke(new Action(() => { if (ViewModel.IsBusy) BusyCancelButton.Focus(); }), DispatcherPriority.Input);
                return;
            }

            if (_exitWhenIdle)
            {
                _exitWhenIdle = false;
                Dispatcher.BeginInvoke(new Action(() => { _isExplicitExit = true; Close(); }), DispatcherPriority.Background);
                return;
            }

            var previous = _focusBeforeBusy as UIElement;
            _focusBeforeBusy = null;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (previous != null && previous.IsVisible && previous.IsEnabled && previous.Focusable) previous.Focus();
            }), DispatcherPriority.Input);
        }

        private void ViewModel_SwitchCompleted(Account account, MainViewModel.SwitchResult result)
        {
            UpdateTrayToolTip();
            if (IsVisible || _notifyIcon == null || account == null) return;
            if (result == MainViewModel.SwitchResult.Unconfirmed)
                ShowTrayNotice(L.T("Sign-in unconfirmed"), L.T("Check which account Epic Games Launcher shows."), Forms.ToolTipIcon.Warning);
            else if (result == MainViewModel.SwitchResult.SignInNeeded)
                ShowTrayNotice(L.T("Epic needs a sign-in"), L.T("Finish signing in to '{0}' in your browser. The app saves it for next time.", account.Name), Forms.ToolTipIcon.Info);
            else if (result == MainViewModel.SwitchResult.Confirmed) ShowTrayNotice(L.T("Switched account"), L.T("Epic Games Launcher is now signed in as {0}.", account.Name), Forms.ToolTipIcon.Info);
            else ShowTrayNotice(L.T("Switch failed"), L.T("Could not switch to {0}. Open the app for details.", account.Name), Forms.ToolTipIcon.Warning);
        }

        private void ShowTrayNotice(string title, string text, Forms.ToolTipIcon icon)
        {
            try { _notifyIcon?.ShowBalloonTip(5000, title, text, icon); } catch { }
        }

        private void UpdateTrayToolTip()
        {
            if (_notifyIcon == null || ViewModel?.Accounts == null) return;
            var active = ViewModel.Accounts.FirstOrDefault(a => a != null && a.IsActive);
            var text = active == null ? "Epic Games Account Switcher" : L.T("Epic Games Account Switcher - {0}", active.Name);
            if (text.Length > 63) text = text.Substring(0, 60) + "...";
            try { _notifyIcon.Text = text; } catch { }
        }

        private void CardMenu_Click(object sender, RoutedEventArgs e)
        {
            var item = FindAncestor<ListBoxItem>(sender as DependencyObject);
            var card = item?.Template?.FindName("CardButton", item) as Button;
            if (card == null && (sender as FrameworkElement)?.Parent is Panel panel)
                card = panel.Children.OfType<Button>().FirstOrDefault(b => b.ContextMenu != null);
            if (card?.ContextMenu == null) return;
            ApplyMenuZoom(card.ContextMenu);
            card.ContextMenu.PlacementTarget = card;
            card.ContextMenu.Placement = PlacementMode.Bottom;
            card.ContextMenu.IsOpen = true;
        }

        private void OnThemeApplied()
        {
            ProfileImageConverter.ResetDefaultAvatar();
            if (ViewModel?.Accounts == null) return;
            foreach (var account in ViewModel.Accounts) account?.RefreshProfileImage();
        }

        private void FrameUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || button.ContextMenu == null) return;
            ApplyMenuZoom(button.ContextMenu);
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            if (DateTime.UtcNow - _settingsClosedAt < TimeSpan.FromMilliseconds(250)) return;
            _settingsOpenedFrom = SettingsButton;
            SettingsPopup.PlacementTarget = SettingsButton;
            SettingsPopup.Placement = PlacementMode.Custom;
            SettingsPopup.IsOpen = true;
        }

        private void SettingsBackup_Click(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            if (ViewModel.BackupCommand.CanExecute(null)) ViewModel.BackupCommand.Execute(null);
        }

        private void SettingsRestore_Click(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            if (ViewModel.RestoreCommand.CanExecute(null)) ViewModel.RestoreCommand.Execute(null);
        }

        private void OpenGameSync_Click(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            try
            {
                var args = "--user-data \"" + Globals.UserDataFolder.TrimEnd('\\') + "\" --log-dir \"" + Globals.GetLogDirectory().TrimEnd('\\') + "\"" + (App.IsDevMode ? " --dev" : "");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(MainViewModel.GameSyncExePath, args) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(MainViewModel.GameSyncExePath) })?.Dispose();
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Could not start the add-on", ex);
                new CustomMessageBox(L.T("Can't Open Game Settings"), L.T("The game settings add-on could not start.\n\nClick VIEW LOGS for details."), MessageBoxVisualStyle.Error).ShowDialog();
            }
        }

        private void SettingsPopup_Opened(object sender, EventArgs e)
        {
            var zoom = Math.Max(1.0, DialogWindowHelper.PopupZoom);
            var available = SystemParameters.WorkArea.Height - 60;
            try
            {
                var target = SettingsPopup.PlacementTarget as FrameworkElement ?? SettingsButton;
                var bottomPx = target.PointToScreen(new Point(0, target.ActualHeight)).Y;
                var screen = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
                available = (screen.WorkingArea.Bottom - bottomPx) / VisualTreeHelper.GetDpi(this).DpiScaleY;
            }
            catch (Exception ex) { Globals.WriteToLog("[UI] Could not measure the room for Settings", ex); }
            SettingsScroll.MaxHeight = Math.Max(200, (available - 26) / zoom - 38);
            Dispatcher.BeginInvoke(new Action(() => AfterSwitchPicker.Focus()), DispatcherPriority.Input);
        }

        private void SettingsPopup_Closed(object sender, EventArgs e)
        {
            _settingsClosedAt = DateTime.UtcNow;
        }

        private void SettingsPopup_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            SettingsPopup.IsOpen = false;
            (_settingsOpenedFrom ?? SettingsButton).Focus();
            e.Handled = true;
        }

        private void AddPhoto_Click(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            var saved = ImageCropWindow.PickCropAndSave(this);
            if (saved != null && DataContext is MainViewModel vm)
                vm.ShowToast(L.T("Photo added. Pick it as any account's avatar."));
        }

        private void ExitApp_Click(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            _isExplicitExit = true;
            Close();
        }

        private void Toast_HoldChanged(object sender, MouseEventArgs e)
        {
            ViewModel.IsToastHeld = ToastBorder.IsMouseOver || ToastBorder.IsKeyboardFocusWithin;
        }

        private void Toast_IsKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            ViewModel.IsToastHeld = ToastBorder.IsMouseOver || ToastBorder.IsKeyboardFocusWithin;
        }
        private async void MainWindow_Loaded(object sender, RoutedEventArgs e) => await InitializeAsync();

        private async Task InitializeAsync()
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                await ViewModel.LoadAccountsAsync();
                UpdateTrayIconVisibility();
                var frame = AppSettings.Instance.ExperimentalLauncherFrame;
                ApplyLauncherFrameSetting(frame);
                var openLauncher = !App.StartedFromWindowsStartup && (AppSettings.Instance.OpenEpicLauncherOnStartup || frame);
                if (frame && !App.StartedFromWindowsStartup) _launcherFrame.BeginStartupGate();
                if (openLauncher) _ = StartLauncherAndDetectAsync();
                await ViewModel.PromptForUnsavedLoginIfNeeded();
                StartUnsavedLoginMonitor();
                _ = ViewModel.CheckForUpdatesOnStartupAsync();
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("Main window startup load failed", ex);
                Opacity = 1;
            }
        }

        private async Task StartLauncherAndDetectAsync()
        {
            _launcherStartExpectedUntil = DateTime.UtcNow.AddSeconds(45);
            try
            {
                await Task.Run(() => AccountService.PrepareLauncherForInitialSync());
                await ViewModel.RefreshActiveAccountAsync();
                await ViewModel.PromptForUnsavedLoginIfNeeded();
            }
            catch (Exception ex) { Globals.WriteToLog("Opening Epic Games Launcher at startup failed", ex); }
            finally { _launcherStartExpectedUntil = DateTime.MinValue; }
        }

        public void StartHiddenInTray()
        {
            if (!AppSettings.Instance.MinimizeToTray)
            {
                WindowState = WindowState.Minimized;
                Show();
                return;
            }
            new WindowInteropHelper(this).EnsureHandle();
            _ = InitializeAsync();
        }

        public void ShowWithLauncher()
        {
            var activated = ShowActivated;
            ShowActivated = false;
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            ShowActivated = activated;
        }

        public void MinimizeWithLauncher()
        {
            if (WindowState != WindowState.Minimized) WindowState = WindowState.Minimized;
        }

        public void OnLauncherDidNotOpen()
        {
            Opacity = 1;
            if (IsVisible) ViewModel?.ShowToast(L.T("Epic Games Launcher didn't open yet. It will be wrapped as soon as it does."));
        }

        private void StartUnsavedLoginMonitor()
        {
            if (_unsavedLoginTimer != null) return;
            _unsavedLoginTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _unsavedLoginTimer.Tick += async (s, args) =>
            {
                if (_isDragInProgress || _isUnsavedLoginScanRunning || ViewModel == null || ViewModel.IsBusy || AccountService.SessionOperationLock.CurrentCount == 0 || ExternalAutomation.IsRunning(App.IsDevMode)) return;
                _isUnsavedLoginScanRunning = true;
                try { await ViewModel.PromptForUnsavedLoginIfNeeded(); }
                catch (Exception ex) { Globals.WriteToLog("Unsaved login monitor scan failed", ex); }
                finally { _isUnsavedLoginScanRunning = false; }
            };
            _unsavedLoginTimer.Start();

            _activeAccountTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _activeAccountTimer.Tick += async (s, args) =>
            {
                if (_isDragInProgress || ViewModel == null || ViewModel.IsBusy || AccountService.SessionOperationLock.CurrentCount == 0) return;
                await ViewModel.RefreshActiveAccountAsync();
            };
            _activeAccountTimer.Start();

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _clockTimer.Tick += (s, args) => { if (IsVisible && !_isDragInProgress) ViewModel?.RefreshRelativeTimes(); };
            _clockTimer.Start();
        }
        private enum CaptureOutcome { Saved, Cancelled, Failed }

        private async Task<bool> ViewModel_RequestCapture(MainViewModel.AccountMetadata metadata)
        {
            string name = metadata.Name, description = "", email = metadata.Email, image = metadata.ImagePath, password = "";
            while (true)
            {
                var captureWin = new CaptureAccountWindow(name, description, email, image, password, metadata.Id, true, false) { Owner = this };
                if (captureWin.ShowDialog() != true) return false;
                var outcome = await ExecuteCapture(captureWin);
                if (outcome != CaptureOutcome.Failed) return outcome == CaptureOutcome.Saved;
                name = captureWin.AccountName;
                description = captureWin.AccountDescription;
                email = captureWin.AccountEmail;
                image = captureWin.ProfileImagePath;
                password = captureWin.AccountPassword;
            }
        }
        internal void ApplyAfterSwitch(AfterSwitchAction action)
        {
            if (ViewModel.IsFrameActive) return;
            if (action == AfterSwitchAction.Minimize && IsVisible) WindowState = WindowState.Minimized;
            else if (action == AfterSwitchAction.Close) Close();
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            UpdateMaximizeButton();
            if (WindowState == WindowState.Minimized) _launcherFrame?.OnSwitcherMinimized();
            else _launcherFrame?.OnSwitcherRestored();
            if (WindowState == WindowState.Minimized && AppSettings.Instance.MinimizeToTray)
            {
                HideToTray();
            }
        }

        internal void ParkInTray()
        {
            UpdateTrayIconVisibility();
            HideToTray();
        }

        private void HideToTray()
        {
            Hide();
            var settings = AppSettings.Instance;
            if (settings.TrayHintShown || _notifyIcon == null) return;
            ShowTrayNotice(L.T("Still running"), L.T("Epic Games Account Switcher keeps running here. Click the icon to open it, or right-click and choose Exit to quit."), Forms.ToolTipIcon.Info);
            settings.TrayHintShown = true;
            AppSettings.SaveSettings();
        }
        public void ApplyLauncherFrameSetting(bool enabled)
        {
            if (_launcherFrame == null) _launcherFrame = new LauncherFrameController(this);
            _launcherFrame.SetEnabled(enabled);
        }

        public void SetFrameLayout(bool frame)
        {
            ViewModel?.RefreshFrameAccounts();
            if (ViewModel != null) ViewModel.IsFrameActive = frame;
            FrameContent.Visibility = frame ? Visibility.Visible : Visibility.Collapsed;
            NormalContent.Visibility = frame ? Visibility.Collapsed : Visibility.Visible;
            MaximizeButton.Visibility = frame ? Visibility.Collapsed : Visibility.Visible;
        }

        public static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;
        public static readonly TimeSpan FadeInDuration = TimeSpan.FromMilliseconds(220);

        public void FadeWindow(double to, TimeSpan duration, Action completed)
        {
            var animation = new DoubleAnimation(to, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            animation.Completed += (s, e) =>
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = to;
                completed?.Invoke();
            };
            BeginAnimation(OpacityProperty, animation);
        }

        public void PlayFrameEnter()
        {
            if (!AnimationsEnabled) { Opacity = 1; return; }
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            FadeWindow(1, FadeInDuration, null);
            SlideIn(FrameLeftPanel, -40, TimeSpan.Zero, easing);
            SlideIn(FrameRightPanel, 40, TimeSpan.FromMilliseconds(60), easing);
            FrameGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.55, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = easing });
        }

        private static void SlideIn(FrameworkElement panel, double fromX, TimeSpan delay, IEasingFunction easing)
        {
            var transform = panel.RenderTransform as TranslateTransform;
            if (transform == null) { transform = new TranslateTransform(); panel.RenderTransform = transform; }
            var duration = TimeSpan.FromMilliseconds(260);
            transform.X = fromX;
            panel.Opacity = 0;
            var slide = new DoubleAnimation(0, duration) { BeginTime = delay, EasingFunction = easing };
            slide.Completed += (s, e) => { transform.BeginAnimation(TranslateTransform.XProperty, null); transform.X = 0; };
            var fade = new DoubleAnimation(1, duration) { BeginTime = delay, EasingFunction = easing };
            fade.Completed += (s, e) => { panel.BeginAnimation(OpacityProperty, null); panel.Opacity = 1; };
            transform.BeginAnimation(TranslateTransform.XProperty, slide);
            panel.BeginAnimation(OpacityProperty, fade);
        }

        public void ExitApplication()
        {
            _isExplicitExit = true;
            _isForcedExit = true;
            Close();
            try { Application.Current.Shutdown(); } catch { }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            bool attached = _launcherFrame?.IsActive == true;
            if (!attached && AppSettings.Instance.MinimizeToTray && !_isExplicitExit)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (!_isForcedExit && ViewModel != null && ViewModel.IsBusy)
            {
                e.Cancel = true;
                _isExplicitExit = false;
                if (_exitWhenIdle) return;
                if (!IsVisible) RestoreFromTray();
                var choice = new CustomMessageBox(L.T("Operation In Progress"),
                    L.T("\"{0}\" is still running.\n\nClosing now could leave Epic Games Launcher half-switched. Wait for it to finish, or cancel it and close once it has stopped safely.", string.IsNullOrWhiteSpace(ViewModel.BusyStatus) ? L.T("An operation") : ViewModel.BusyStatus),
                    L.T("Cancel It and Close"), L.T("Keep Waiting"), null, MessageBoxVisualStyle.Danger);
                choice.ShowDialog();
                if (choice.Result == CustomDialogResult.Primary && ViewModel.IsBusy)
                {
                    _exitWhenIdle = true;
                    if (ViewModel.CancelBusyCommand.CanExecute(null)) ViewModel.CancelBusyCommand.Execute(null);
                }
                return;
            }
            if (!_isForcedExit && attached && _launcherFrame.RequestPairClose())
            {
                e.Cancel = true;
                _isExplicitExit = false;
                return;
            }
            if (_notifyIcon != null) { _notifyIcon.Visible = false; _notifyIcon.Dispose(); _notifyIcon = null; }
            try { _launcherFrame?.Dispose(); _launcherFrame = null; } catch { }
            try { ViewModel.Shutdown(); } catch { }
            try { if (_unsavedLoginTimer != null) _unsavedLoginTimer.Stop(); } catch { }
            try { if (_clockTimer != null) _clockTimer.Stop(); } catch { }
            try { if (_activeAccountTimer != null) _activeAccountTimer.Stop(); } catch { }
            SaveWindowPlacement();
            AppSettings.SaveSettings();
            base.OnClosing(e);
        }
        public void UpdateTrayIconVisibility()
        {
            if (ViewModel == null) return;
            var enableTray = AppSettings.Instance.MinimizeToTray || AppSettings.Instance.ExperimentalLauncherFrame;
            if (enableTray)
            {
                if (_notifyIcon == null)
                {
                    _notifyIcon = new Forms.NotifyIcon
                    {
                        Text = "Epic Games Account Switcher",
                        Visible = true
                    };
                    try
                    {
                        Drawing.Icon appIcon = null;
                        try
                        {
                            var uri = new Uri("pack://application:,,,/Application_Icons/Epic-Games_Account_Switcher.ico", UriKind.RelativeOrAbsolute);
                            var resInfo = Application.GetResourceStream(uri);
                            if (resInfo != null && resInfo.Stream != null) appIcon = new Drawing.Icon(resInfo.Stream);
                        }
                        catch { }

                        if (appIcon == null)
                        {
                            var iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Application_Icons", "Epic-Games_Account_Switcher.ico");
                            if (File.Exists(iconPath)) appIcon = new Drawing.Icon(iconPath);
                        }

                        if (appIcon == null)
                        {
                            var exePath = Process.GetCurrentProcess().MainModule?.FileName ?? System.Reflection.Assembly.GetExecutingAssembly().Location;
                            if (File.Exists(exePath)) appIcon = Drawing.Icon.ExtractAssociatedIcon(exePath);
                        }

                        _notifyIcon.Icon = appIcon ?? Drawing.SystemIcons.Application;
                    }
                    catch { _notifyIcon.Icon = Drawing.SystemIcons.Application; }

                    _notifyIcon.DoubleClick += (s, e) => RestoreFromTray();
                    _notifyIcon.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) RestoreFromTray(); };
                }
                _notifyIcon.Visible = true;
                UpdateTrayContextMenu();
                UpdateTrayToolTip();
            }
            else
            {
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Dispose();
                    _notifyIcon = null;
                }
            }
        }
        public void UpdateTrayContextMenu()
        {
            if (_notifyIcon == null || ViewModel == null) return;
            var menu = new Forms.ContextMenuStrip();
            var header = new Forms.ToolStripMenuItem(L.T("Switch account")) { Enabled = false };
            menu.Items.Add(header);
            menu.Items.Add(new Forms.ToolStripSeparator());

            foreach (var acc in ViewModel.Accounts)
            {
                var itemText = acc.Name;
                if (acc.IsActive) itemText = L.T("{0} (signed in)", acc.Name);
                var item = new Forms.ToolStripMenuItem(itemText);
                item.Click += (s, e) =>
                {
                    if (ViewModel.IsBusy)
                    {
                        Notify(L.T("Please wait"), L.T("Another operation is still running. Try again when it has finished."), Forms.ToolTipIcon.Warning);
                        return;
                    }
                    if (ViewModel.SwitchCommand.CanExecute(acc))
                    {
                        if (!IsVisible)
                        {
                            if (acc.IsActive) ShowTrayNotice(L.T("Already signed in"), L.T("'{0}' is already signed in to Epic Games Launcher.", acc.Name), Forms.ToolTipIcon.Info);
                            else ShowTrayNotice(L.T("Switching account"), L.T("Switching Epic Games Launcher to {0}…", acc.Name), Forms.ToolTipIcon.Info);
                        }
                        ViewModel.SwitchCommand.Execute(acc);
                    }
                    UpdateTrayContextMenu();
                };
                menu.Items.Add(item);
            }

            if (ViewModel.Accounts.Count == 0)
            {
                menu.Items.Add(new Forms.ToolStripMenuItem(L.T("No accounts saved yet")) { Enabled = false });
            }

            menu.Items.Add(new Forms.ToolStripSeparator());
            var dashboardItem = new Forms.ToolStripMenuItem(L.T("Open Epic Games Account Switcher"));
            dashboardItem.Click += (s, e) => RestoreFromTray();
            menu.Items.Add(dashboardItem);

            var exitItem = new Forms.ToolStripMenuItem(L.T("Exit"));
            exitItem.Click += (s, e) =>
            {
                _isExplicitExit = true;
                Close();
            };
            menu.Items.Add(exitItem);

            var oldMenu = _notifyIcon.ContextMenuStrip;
            _notifyIcon.ContextMenuStrip = menu;
            if (oldMenu != null) oldMenu.Dispose();
        }
        public void ShowFromOtherInstance()
        {
            RestoreFromTray();
            if (_launcherFrame?.IsActive == true) _launcherFrame.OnActivated();
            else { Topmost = true; Topmost = false; }
        }

        private void RestoreFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            else _launcherFrame?.OnSwitcherRestored();
            Activate();
            Focus();
        }

        private bool ApplySavedWindowPlacement(AppSettings settings)
        {
            if (settings == null || settings.WindowWidth <= 0 || settings.WindowHeight <= 0) return false;
            try
            {
                var width = Math.Max(settings.WindowWidth, 700);
                var height = Math.Max(settings.WindowHeight, 450);
                var left = settings.WindowLeft;
                var top = settings.WindowTop;
                if (left == -1 || top == -1) return false;

                var testRect = new Drawing.Rectangle((int)left, (int)top, 100, 100);
                var targetScreen = Forms.Screen.AllScreens.FirstOrDefault(s => s.WorkingArea.IntersectsWith(testRect));
                if (targetScreen == null)
                {
                    settings.WindowLeft = -1;
                    settings.WindowTop = -1;
                    AppSettings.SaveSettings();
                    return false;
                }

                var work = targetScreen.WorkingArea;
                if (work.Width > 0) width = Math.Min(width, work.Width);
                if (work.Height > 0) height = Math.Min(height, work.Height);

                Width = width;
                Height = height;
                Left = Clamp(left, work.Left, Math.Max(work.Left, work.Right - (int)width));
                Top = Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - (int)height));
                WindowStartupLocation = WindowStartupLocation.Manual;
                return true;
            }
            catch { return false; }
        }

        private void SaveWindowPlacement()
        {
            var settings = AppSettings.Instance;
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (bounds.Width <= 0 || bounds.Height <= 0 || double.IsNaN(bounds.Left) || double.IsNaN(bounds.Top)) return;

            var rect = new Drawing.Rectangle((int)Math.Round(bounds.Left), (int)Math.Round(bounds.Top), Math.Max(1, (int)Math.Round(bounds.Width)), Math.Max(1, (int)Math.Round(bounds.Height)));
            var screen = Forms.Screen.FromRectangle(rect);
            settings.WindowWidth = rect.Width;
            settings.WindowHeight = rect.Height;
            settings.WindowLeft = rect.Left;
            settings.WindowTop = rect.Top;
            settings.WindowMonitorDeviceName = screen == null ? "" : screen.DeviceName;
            settings.WindowRelativeLeft = screen == null ? -1 : rect.Left - screen.WorkingArea.Left;
            settings.WindowRelativeTop = screen == null ? -1 : rect.Top - screen.WorkingArea.Top;
            settings.WindowMaximized = WindowState == WindowState.Maximized;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (max < min) return min;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void ShowLogs_Click(object sender, RoutedEventArgs e)
        {
            SettingsPopup.IsOpen = false;
            if (Globals.ShowLogFileInExplorer()) return;
            string logPath = null;
            try { logPath = Globals.GetLogPath(); } catch { }
            new CustomMessageBox(L.T("Log File Unavailable"), string.IsNullOrWhiteSpace(logPath)
                ? L.T("The log folder could not be opened.")
                : L.T("The log folder could not be opened. The log file is here:\n{0}", logPath)).ShowDialog();
        }
        private void AccountsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isDragInProgress) return;
            _dragStartPoint = e.GetPosition(AccountsList);
            _mouseDownTimestamp = DateTime.UtcNow;
            _draggedContainer = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            _draggedAccount = _draggedContainer == null ? null : _draggedContainer.DataContext as Account;
        }
        private void AccountsList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_isDragInProgress || e.LeftButton != MouseButtonState.Pressed || _draggedAccount == null || _draggedContainer == null) return;
            var current = e.GetPosition(AccountsList);
            var delta = current - _dragStartPoint;
            if (DateTime.UtcNow - _mouseDownTimestamp < TimeSpan.FromMilliseconds(180)) return;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            StartAccountDrag();
        }
        private void StartAccountDrag()
        {
            if (_isDragInProgress || _draggedAccount == null || _draggedContainer == null || AccountsList == null) return;
            var dragSourceContainer = _draggedContainer;
            var draggedAccount = _draggedAccount;
            _orderBeforeDrag = ViewModel.Accounts.ToList();
            _didPreviewReorder = false;
            _lastPreviewIndex = ViewModel.Accounts.IndexOf(draggedAccount);
            _lastPreviewMoveAt = DateTime.MinValue;
            _isDragInProgress = true;
            try
            {
                dragSourceContainer.Opacity = 0.45;
                var data = new DataObject(typeof(Account), draggedAccount);
                var effect = DragDrop.DoDragDrop(dragSourceContainer, data, DragDropEffects.Move);
                if (effect != DragDropEffects.Move && _didPreviewReorder) RestoreOrderBeforeDrag();
            }
            finally
            {
                if (dragSourceContainer != null) dragSourceContainer.Opacity = 1.0;
                ClearDropPreview();
                _draggedAccount = null;
                _draggedContainer = null;
                _lastPreviewIndex = -1;
                _isDragInProgress = false;
            }
        }
        private void AccountsList_DragOver(object sender, DragEventArgs e)
        {
            if (!_isDragInProgress || !e.Data.GetDataPresent(typeof(Account))) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            var dragged = e.Data.GetData(typeof(Account)) as Account;
            if (dragged == null) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
            var now = DateTime.UtcNow;
            if (now - _lastPreviewMoveAt < TimeSpan.FromMilliseconds(55)) { e.Effects = DragDropEffects.Move; e.Handled = true; return; }
            var pointer = e.GetPosition(AccountsList);
            var targetIndex = GetClosestAccountIndex(pointer);
            MoveAccountPreview(dragged, targetIndex);
            SetDropPreview(targetIndex);
            _lastPreviewMoveAt = now;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
        private void AccountsList_DragLeave(object sender, DragEventArgs e)
        {
            ClearDropPreview();
        }
        private void AccountsList_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(Account))) { e.Handled = true; return; }
            if (_didPreviewReorder)
            {
                ViewModel.CommitAccountOrderChange(_orderBeforeDrag);
            }
            ClearDropPreview();
            e.Handled = true;
        }
        private void MoveAccountPreview(Account dragged, int toIndex)
        {
            var fromIndex = ViewModel.Accounts.IndexOf(dragged);
            if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex || toIndex == _lastPreviewIndex) return;
            ViewModel.Accounts.Move(fromIndex, toIndex);
            _didPreviewReorder = true;
            _lastPreviewIndex = toIndex;
        }
        private void RestoreOrderBeforeDrag()
        {
            ViewModel.Accounts.Clear();
            foreach (var acc in _orderBeforeDrag) ViewModel.Accounts.Add(acc);
        }
        private void SetDropPreview(int targetIndex)
        {
            if (targetIndex < 0 || ViewModel == null || ViewModel.Accounts == null || targetIndex >= ViewModel.Accounts.Count)
            {
                ClearDropPreview();
                return;
            }

            var account = ViewModel.Accounts[targetIndex];
            var container = AccountsList.ItemContainerGenerator.ContainerFromItem(account) as ListBoxItem;
            if (container == null || ReferenceEquals(container, _dropPreviewContainer)) return;

            ClearDropPreview();
            container.Tag = "DropTarget";
            _dropPreviewContainer = container;
        }
        private void ClearDropPreview()
        {
            if (_dropPreviewContainer != null && string.Equals(_dropPreviewContainer.Tag as string, "DropTarget", StringComparison.Ordinal))
            {
                _dropPreviewContainer.ClearValue(FrameworkElement.TagProperty);
            }
            _dropPreviewContainer = null;
        }
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (ViewModel == null) return;
            if (Keyboard.Modifiers == ModifierKeys.None && (e.Key == Key.F2 || e.Key == Key.Delete)
                && Keyboard.FocusedElement is FrameworkElement focused && !(focused is TextBoxBase)
                && focused.DataContext is Account focusedAccount)
            {
                var command = e.Key == Key.F2 ? ViewModel.EditCommand : ViewModel.DeleteCommand;
                if (command.CanExecute(focusedAccount)) command.Execute(focusedAccount);
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key == Key.Z && ViewModel.UndoToastCommand.CanExecute(null))
            {
                ViewModel.UndoToastCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (NormalContent.Visibility != Visibility.Visible) return;
            ICommand zoom = null;
            if (e.Key == Key.OemPlus || e.Key == Key.Add) zoom = ViewModel.ZoomInCommand;
            else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) zoom = ViewModel.ZoomOutCommand;
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) zoom = ViewModel.ZoomResetCommand;
            if (zoom == null) return;
            zoom.Execute(null);
            e.Handled = true;
        }
        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && NormalContent.Visibility == Visibility.Visible)
            {
                if (e.Delta > 0)
                {
                    ViewModel?.ZoomInCommand?.Execute(null);
                }
                else if (e.Delta < 0)
                {
                    ViewModel?.ZoomOutCommand?.Execute(null);
                }
                e.Handled = true;
            }
        }
        private int GetClosestAccountIndex(Point position)
        {
            if (ViewModel == null || ViewModel.Accounts == null || ViewModel.Accounts.Count == 0) return -1;
            var closestIndex = -1;
            var closestDistance = double.MaxValue;
            for (var i = 0; i < ViewModel.Accounts.Count; i++)
            {
                var account = ViewModel.Accounts[i];
                var container = AccountsList.ItemContainerGenerator.ContainerFromItem(account) as ListBoxItem;
                if (container == null) continue;
                var topLeft = container.TranslatePoint(new Point(0, 0), AccountsList);
                var center = new Point(topLeft.X + container.ActualWidth / 2, topLeft.Y + container.ActualHeight / 2);
                var dx = center.X - position.X;
                var dy = center.Y - position.Y;
                var distance = dx * dx + dy * dy;
                if (distance < closestDistance) { closestDistance = distance; closestIndex = i; }
            }
            return closestIndex;
        }
        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null) { if (current is T typed) return typed; current = VisualTreeHelper.GetParent(current); }
            return null;
        }
        private async Task<CaptureOutcome> ExecuteCapture(CaptureAccountWindow captureWin)
        {
            var cancellationToken = ViewModel.BeginExternalBusyOperation(L.T("Saving the signed-in account…"));
            try
            {
                var result = await AccountService.CaptureCurrentAccount(
                    captureWin.AccountName,
                    captureWin.AccountEmail,
                    captureWin.ProfileImagePath,
                    captureWin.AccountDescription,
                    captureWin.AccountPassword,
                    new Action<string>((status) => { Dispatcher.Invoke(new Action(() => ViewModel.BusyStatus = status)); }),
                    new Func<string, Task<bool>>((existingName) =>
                    {
                        return Task.FromResult((bool)Dispatcher.Invoke(new Func<bool>(() =>
                        {
                            var r = new CustomMessageBox(L.T("Replace Saved Account?"), L.T("'{0}' is already saved for this Epic account.\n\nReplace its saved sign-in and details with the current login? The old saved sign-in can't be brought back.", existingName), L.T("Replace"), L.T("Cancel"), null, MessageBoxVisualStyle.Danger).ShowDialog();
                            return r == true;
                        })));
                    }),
                    false,
                    cancellationToken);
                if (result.Item1) { await ViewModel.LoadAccountsAsync(); ViewModel.ShowToast(L.T("Account '{0}' saved.", captureWin.AccountName)); return CaptureOutcome.Saved; }
                if (result.Item2 == null) return CaptureOutcome.Cancelled;
                ViewModel.EndExternalBusyOperation();
                var retry = new CustomMessageBox(L.T("Account Not Saved"), result.Item2 + "\n\n" + L.T("Your details are kept, so you can try again."), L.T("Try Again"), L.T("Close"), null, MessageBoxVisualStyle.Error);
                retry.ShowDialog();
                return retry.Result == CustomDialogResult.Primary ? CaptureOutcome.Failed : CaptureOutcome.Cancelled;
            }
            catch (OperationCanceledException)
            {
                ViewModel.ShowToast(L.T("Cancelled. The account was not saved."));
                return CaptureOutcome.Cancelled;
            }
            finally { if (ViewModel.IsBusy) ViewModel.EndExternalBusyOperation(); }
        }
    }
    public class AnimatedWrapPanel : WrapPanel
    {
        private readonly Dictionary<UIElement, Rect> _lastLayoutSlots = new Dictionary<UIElement, Rect>();
        protected override Size ArrangeOverride(Size finalSize)
        {
            var arrangedSize = base.ArrangeOverride(finalSize);
            var animate = SystemParameters.ClientAreaAnimation;
            var currentSlots = new Dictionary<UIElement, Rect>();
            foreach (UIElement child in InternalChildren)
            {
                var frameworkChild = child as FrameworkElement;
                if (frameworkChild == null) continue;
                var currentSlot = LayoutInformation.GetLayoutSlot(frameworkChild);
                currentSlots[child] = currentSlot;
                Rect previousSlot;
                if (animate && _lastLayoutSlots.TryGetValue(child, out previousSlot))
                {
                    var offsetX = previousSlot.Left - currentSlot.Left;
                    var offsetY = previousSlot.Top - currentSlot.Top;
                    if (Math.Abs(offsetX) > 0.1 || Math.Abs(offsetY) > 0.1)
                    {
                        if (frameworkChild.Opacity < 0.99) continue;
                        var transform = child.RenderTransform as TranslateTransform;
                        if (transform == null) { transform = new TranslateTransform(); child.RenderTransform = transform; }
                        transform.BeginAnimation(TranslateTransform.XProperty, null);
                        transform.BeginAnimation(TranslateTransform.YProperty, null);
                        transform.X = offsetX;
                        transform.Y = offsetY;
                        var duration = TimeSpan.FromMilliseconds(220);
                        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
                        transform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, duration) { EasingFunction = easing });
                        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, duration) { EasingFunction = easing });
                    }
                }
            }
            _lastLayoutSlots.Clear();
            foreach (var pair in currentSlots) _lastLayoutSlots[pair.Key] = pair.Value;
            return arrangedSize;
        }
    }
    public class BooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => (value is bool && (bool)value) ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotImplementedException();
    }
    public class InverseBooleanToEnabledConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => (value is bool) ? !(bool)value : true;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotImplementedException();
    }

    public class ProfileImageConverter : IValueConverter
    {
        private static BitmapSource _defaultAvatar;
        public static void ResetDefaultAvatar() => _defaultAvatar = null;
        private static BitmapSource GetDefaultAvatar()
        {
            if (_defaultAvatar != null) return _defaultAvatar;
            try
            {
                int size = 128;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var background = ThemeBrush("CardBackground", "#292E42");
                    var outline = ThemeBrush("IconFill", "#7AA2F7");
                    var iconBrush = ThemeBrush("SubTextForeground", "#A9B1D6");
                    dc.DrawRoundedRectangle(background, new Pen(outline, 2), new Rect(0, 0, size, size), 64, 64);

                    dc.DrawEllipse(iconBrush, null, new Point(64, 46), 20, 20);

                    var geom = new StreamGeometry();
                    using (var ctx = geom.Open())
                    {
                        ctx.BeginFigure(new Point(24, 104), true, true);
                        ctx.ArcTo(new Point(104, 104), new Size(40, 45), 0, false, SweepDirection.Clockwise, true, false);
                    }
                    dc.DrawGeometry(iconBrush, null, geom);
                }
                var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(dv);
                bmp.Freeze();
                _defaultAvatar = bmp;
                return _defaultAvatar;
            }
            catch { return null; }
        }

        private static Brush ThemeBrush(string key, string fallback)
        {
            return (Application.Current?.TryFindResource(key) as Brush) ?? (Brush)new BrushConverter().ConvertFromString(fallback);
        }

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            var path = value as string;
            if (string.IsNullOrWhiteSpace(path)) return GetDefaultAvatar();

            try
            {
                var fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath)) return GetDefaultAvatar();

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.None;
                bitmap.DecodePixelWidth = 256;
                bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return GetDefaultAvatar();
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotImplementedException();
    }
}
