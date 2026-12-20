using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_Client
{
    internal sealed class LauncherFrameController : IDisposable
    {
        public const double SideBand = 210;
        public const double TopBand = 74;
        public const double BottomBand = 62;
        private const double MinLauncherWidth = 400;
        private const double MinLauncherHeight = 300;
        private static readonly TimeSpan EnterDelay = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan FadeOutDuration = TimeSpan.FromMilliseconds(160);
        private static readonly TimeSpan StartupGate = TimeSpan.FromSeconds(25);

        private readonly MainWindow _window;
        private readonly Func<Process[]> _launcherProcesses;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _deadline;
        private readonly WinEventProc _winEventProc;
        private IntPtr _showHook;
        private IntPtr _foregroundHook;
        private uint _attachedPid;
        private IntPtr _closeRequestedFor;
        private DateTime _closeRequestedUntil;
        private IntPtr _launcherHook;
        private uint _launcherHookPid;
        private HwndSource _source;
        private bool _tickQueued;
        private bool _userMoving;
        private bool _transitioning;
        private bool _active;
        private bool _enabled;
        private bool _launcherSeen;
        private RECT _savedPixelBounds;
        private WindowState _savedState;
        private double _savedMinWidth, _savedMinHeight;
        private IntPtr _launcherHwnd;
        private IntPtr _lastLauncherHwnd;
        private DateTime _seenSince = DateTime.MinValue;
        private DateTime _windowGoneSince = DateTime.MinValue;
        private DateTime _processGoneSince = DateTime.MinValue;
        private DateTime _gateUntil = DateTime.MinValue;
        private LauncherWindowPlacement.Snapshot _restartBounds;
        private IntPtr _restartWindow;

        public void RememberLauncherBounds()
        {
            _restartBounds = _active && AppSettings.Instance.KeepLauncherWindowPlacement
                ? LauncherWindowPlacement.CaptureOuterBounds(_launcherHwnd) : null;
            _restartWindow = _launcherHwnd;
        }

        public bool IsActive => _active;
        public bool IsEnabled => _enabled;

        public LauncherFrameController(MainWindow window, Func<Process[]> launcherProcesses = null)
        {
            _window = window;
            _launcherProcesses = launcherProcesses ?? (() => Process.GetProcessesByName("EpicGamesLauncher"));
            _winEventProc = OnWinEvent;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += (s, e) => Tick();
            _deadline = new DispatcherTimer(DispatcherPriority.Normal);
            _deadline.Tick += (s, e) => { _deadline.Stop(); Tick(); };
        }

        private void CheckAgainIn(TimeSpan delay)
        {
            _deadline.Stop();
            _deadline.Interval = delay < TimeSpan.FromMilliseconds(15) ? TimeSpan.FromMilliseconds(15) : delay;
            _deadline.Start();
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            if (enabled)
            {
                AttachWindowHook();
                if (_showHook == IntPtr.Zero)
                    _showHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
                if (_foregroundHook == IntPtr.Zero)
                    _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
                if (!_timer.IsEnabled) _timer.Start();
                QueueTick();
            }
            else
            {
                _timer.Stop();
                _deadline.Stop();
                RemoveHooks();
                _launcherSeen = false;
                _lastLauncherHwnd = _closeRequestedFor = IntPtr.Zero;
                EndStartupGate();
                Exit(true);
            }
        }

        public void BeginStartupGate()
        {
            _gateUntil = DateTime.UtcNow + StartupGate;
            _window.Opacity = 0;
            CheckAgainIn(StartupGate);
        }

        private void EndStartupGate(bool launcherMissing = false)
        {
            if (_gateUntil == DateTime.MinValue) return;
            _gateUntil = DateTime.MinValue;
            if (!_active) _window.Opacity = 1;
            if (launcherMissing) _window.OnLauncherDidNotOpen();
        }

        public void OnActivated()
        {
            if (_active) QueueTick();
        }

        public void OnSwitcherRestored()
        {
            if (!_enabled || !_launcherSeen) return;
            try
            {
                var hwnd = _lastLauncherHwnd;
                if (hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd))
                {
                    if (IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_RESTORE);
                }
                else if (Globals.IsProcessRunning("EpicGamesLauncher"))
                {
                    AccountService.BringLauncherToFront();
                }
            }
            catch (Exception ex) { Globals.WriteToLog("[FRAME] Could not restore the launcher with the switcher", ex); }
            QueueTick();
        }

        public void OnSwitcherMinimized()
        {
            if (!_active) return;
            var hwnd = _launcherHwnd;
            if (hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd) && !IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_MINIMIZE);
        }

        public bool RequestPairClose()
        {
            if (!_active) return false;
            var hwnd = _launcherHwnd;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid != _attachedPid || !IsWindowVisible(hwnd)) return false;
            if (PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
            {
                _closeRequestedFor = hwnd;
                _closeRequestedUntil = DateTime.UtcNow.AddSeconds(2);
            }
            else
                _window.ViewModel.ShowToast(L.T("Epic Games Launcher could not be closed. Try closing its window."));
            return true;
        }

        public void Dispose()
        {
            _enabled = false;
            _timer.Stop();
            _deadline.Stop();
            RemoveHooks();
            Exit(false);
            if (_source != null) { _source.RemoveHook(WndProc); _source = null; }
        }

        private void RemoveHooks()
        {
            if (_showHook != IntPtr.Zero) { UnhookWinEvent(_showHook); _showHook = IntPtr.Zero; }
            if (_foregroundHook != IntPtr.Zero) { UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }
            RemoveLauncherHook();
        }

        private void RemoveLauncherHook()
        {
            if (_launcherHook != IntPtr.Zero) { UnhookWinEvent(_launcherHook); _launcherHook = IntPtr.Zero; }
            _launcherHookPid = 0;
        }

        private void EnsureLauncherHook(IntPtr launcher)
        {
            GetWindowThreadProcessId(launcher, out uint pid);
            if (pid == 0 || (pid == _launcherHookPid && _launcherHook != IntPtr.Zero)) return;
            RemoveLauncherHook();
            _launcherHook = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _winEventProc, pid, 0, WINEVENT_OUTOFCONTEXT);
            if (_launcherHook != IntPtr.Zero) _launcherHookPid = pid;
        }

        private void AttachWindowHook()
        {
            if (_source != null) return;
            var handle = new WindowInteropHelper(_window).Handle;
            if (handle == IntPtr.Zero) return;
            _source = HwndSource.FromHwnd(handle);
            _source?.AddHook(WndProc);
        }

        private void QueueTick()
        {
            if (_tickQueued) return;
            _tickQueued = true;
            _window.Dispatcher.BeginInvoke(new Action(() => { _tickQueued = false; Tick(); }), DispatcherPriority.Normal);
        }

        private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (hook == _foregroundHook)
                {
                    if (hwnd == _launcherHwnd || hwnd == _source?.Handle) OnActivated();
                    return;
                }
                if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
                if (hook == _launcherHook)
                {
                    if (hwnd != _launcherHwnd) { if (eventType == EVENT_OBJECT_SHOW) QueueTick(); return; }
                    if (eventType == EVENT_OBJECT_LOCATIONCHANGE && _active && !_userMoving && !_transitioning && !IsIconic(hwnd))
                    {
                        FollowLauncher();
                        return;
                    }
                    if (eventType == EVENT_OBJECT_LOCATIONCHANGE || eventType == EVENT_OBJECT_SHOW || eventType == EVENT_OBJECT_HIDE ||
                        eventType == EVENT_OBJECT_DESTROY || eventType == EVENT_SYSTEM_MINIMIZESTART || eventType == EVENT_SYSTEM_MINIMIZEEND)
                        QueueTick();
                    return;
                }
                if (GetAncestor(hwnd, GA_ROOT) == hwnd) QueueTick();
            }
            catch (Exception ex) { Globals.WriteToLog("[FRAME] Window event handling failed", ex); }
        }

        private void FollowLauncher()
        {
            if (!IsWindow(_launcherHwnd) || IsZoomed(_launcherHwnd)) { QueueTick(); return; }
            if (!GetVisibleBounds(_launcherHwnd, out RECT rect)) { QueueTick(); return; }
            if (!Frame(_launcherHwnd, rect)) QueueTick();
        }

        private void Tick()
        {
            if (!_enabled) return;
            try
            {
                if (_transitioning || _userMoving) return;
                var now = DateTime.UtcNow;
                if (_gateUntil != DateTime.MinValue && now >= _gateUntil) EndStartupGate(true);

                var hwnd = FindLauncherWindow(out RECT rect, out bool processRunning);
                if (processRunning) _processGoneSince = DateTime.MinValue;
                else if (_processGoneSince == DateTime.MinValue) _processGoneSince = now;
                if (hwnd != IntPtr.Zero) { _windowGoneSince = DateTime.MinValue; _lastLauncherHwnd = hwnd; }
                else
                {
                    if (_windowGoneSince == DateTime.MinValue) _windowGoneSince = now;
                    _seenSince = DateTime.MinValue;
                }

                var closeRequested = _closeRequestedFor != IntPtr.Zero && _closeRequestedFor == _lastLauncherHwnd && now <= _closeRequestedUntil;
                var restartExpected = _window.IsLauncherRestartExpected(closeRequested);
                var decision = LauncherFrameLifecycle.Decide(new LauncherFrameLifecycle.Inputs
                {
                    LauncherProcessRunning = processRunning,
                    LauncherWindowVisible = hwnd != IntPtr.Zero,
                    LauncherMinimized = hwnd != IntPtr.Zero && IsIconic(hwnd),
                    LauncherMaximized = hwnd != IntPtr.Zero && IsZoomed(hwnd),
                    RestartExpected = restartExpected,
                    LauncherSeen = _launcherSeen,
                    CloseRequested = closeRequested,
                    ProcessGoneFor = _processGoneSince == DateTime.MinValue ? TimeSpan.Zero : now - _processGoneSince,
                    WindowGoneFor = _windowGoneSince == DateTime.MinValue ? TimeSpan.Zero : now - _windowGoneSince
                });

                if (!restartExpected) _restartBounds = null;
                if (_restartBounds != null && hwnd != _restartWindow &&
                    (decision == LauncherFrameLifecycle.Decision.Wrap || decision == LauncherFrameLifecycle.Decision.FitMaximized))
                {
                    if (IsZoomed(hwnd)) { ShowWindowAsync(hwnd, SW_RESTORE); return; }
                    if (LauncherWindowPlacement.RestoreOuterBounds(hwnd, _restartBounds))
                    {
                        _restartBounds = null;
                        QueueTick();
                        return;
                    }
                }
                switch (decision)
                {
                    case LauncherFrameLifecycle.Decision.Wrap:
                        if (_seenSince == DateTime.MinValue) _seenSince = now;
                        EnsureLauncherHook(hwnd);
                        if (!_active && now - _seenSince < EnterDelay) { CheckAgainIn(EnterDelay - (now - _seenSince)); return; }
                        if (!_window.IsVisible || _window.WindowState == WindowState.Minimized) _window.ShowWithLauncher();
                        if (Frame(hwnd, rect)) { _launcherSeen = true; EndStartupGate(); }
                        else if (_active) Exit(true);
                        break;
                    case LauncherFrameLifecycle.Decision.FitMaximized:
                        FitMaximizedLauncher(hwnd);
                        break;
                    case LauncherFrameLifecycle.Decision.Minimize:
                        EnsureLauncherHook(hwnd);
                        if (_window.IsVisible && _window.WindowState != WindowState.Minimized) _window.MinimizeWithLauncher();
                        break;
                    case LauncherFrameLifecycle.Decision.HoldForRestart:
                        break;
                    case LauncherFrameLifecycle.Decision.ShowNormal:
                        if (_active) Exit(true);
                        if (_gateUntil != DateTime.MinValue && !processRunning) EndStartupGate(true);
                        break;
                    case LauncherFrameLifecycle.Decision.ParkInTray:
                        Exit(false);
                        _window.ParkInTray();
                        break;
                }
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[FRAME] Tick failed; disabling frame for this session", ex);
                _timer.Stop();
                _deadline.Stop();
                RemoveHooks();
                EndStartupGate();
                Exit(false);
            }
        }

        private bool TryGetScale(out double scaleX, out double scaleY)
        {
            scaleX = scaleY = 1.0;
            var source = PresentationSource.FromVisual(_window);
            if (source?.CompositionTarget == null) return false;
            scaleX = source.CompositionTarget.TransformToDevice.M11;
            scaleY = source.CompositionTarget.TransformToDevice.M22;
            return true;
        }

        private void FitMaximizedLauncher(IntPtr launcher)
        {
            var monitor = MonitorFromWindow(launcher, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) { ShowWindowAsync(launcher, SW_RESTORE); return; }
            ShowWindowAsync(launcher, SW_RESTORE);
            _launcherHwnd = launcher;
            MoveLauncherInto(info.rcWork, false);
            QueueTick();
        }

        private bool Frame(IntPtr launcher, RECT r)
        {
            if (!TryGetScale(out double sx, out double sy)) return false;
            var launcherWidth = r.Right - r.Left;
            var launcherHeight = r.Bottom - r.Top;
            if (launcherWidth / sx < MinLauncherWidth || launcherHeight / sy < MinLauncherHeight) return false;
            if (launcherWidth / sx + 2 * SideBand > SystemParameters.VirtualScreenWidth) return false;

            int side = (int)Math.Round(SideBand * sx), top = (int)Math.Round(TopBand * sy), bottom = (int)Math.Round(BottomBand * sy);
            var me = new WindowInteropHelper(_window).Handle;
            if (me == IntPtr.Zero) return false;

            bool entering = !_active;
            if (entering)
            {
                _savedState = _window.WindowState;
                if (_window.WindowState != WindowState.Normal) _window.WindowState = WindowState.Normal;
                GetWindowRect(me, out _savedPixelBounds);
                _savedMinWidth = _window.MinWidth;
                _savedMinHeight = _window.MinHeight;
                _window.MinWidth = MinLauncherWidth + 2 * SideBand;
                _window.MinHeight = MinLauncherHeight + TopBand + BottomBand;
                _active = true;
                if (MainWindow.AnimationsEnabled) _window.Opacity = 0;
                _window.SetFrameLayout(true);
                Globals.WriteToLog("[FRAME] Wrapping around the Epic Games Launcher window.");
            }

            if (_launcherHwnd != launcher) _closeRequestedFor = IntPtr.Zero;
            _launcherHwnd = launcher;
            GetWindowThreadProcessId(launcher, out _attachedPid);
            EnsureLauncherHook(launcher);
            var target = new[] { r.Left - side, r.Top - top, launcherWidth + 2 * side, launcherHeight + top + bottom };
            int[] current = null;
            if (!entering && GetWindowRect(me, out RECT now)) current = new[] { now.Left, now.Top, now.Right - now.Left, now.Bottom - now.Top };
            LauncherWindowPlacement.PlaceFrame(me, launcher, GetForegroundWindow(), entering, current, target);
            if (entering) _window.PlayFrameEnter();
            return true;
        }

        private void Exit(bool animate)
        {
            if (!_active || _transitioning) return;
            _launcherHwnd = _lastLauncherHwnd = _closeRequestedFor = IntPtr.Zero;
            _launcherSeen = false;
            RemoveLauncherHook();
            _userMoving = false;

            if (animate && MainWindow.AnimationsEnabled && _window.IsVisible)
            {
                _transitioning = true;
                _window.FadeWindow(0, FadeOutDuration, () =>
                {
                    RestoreNormalLayout();
                    _transitioning = false;
                    _window.FadeWindow(1, MainWindow.FadeInDuration, null);
                });
                return;
            }
            RestoreNormalLayout();
            _window.Opacity = 1;
        }

        private void RestoreNormalLayout()
        {
            _active = false;
            try
            {
                _window.SetFrameLayout(false);
                _window.MinWidth = _savedMinWidth;
                _window.MinHeight = _savedMinHeight;
                var me = new WindowInteropHelper(_window).Handle;
                var b = _savedPixelBounds;
                if (me != IntPtr.Zero && b.Right > b.Left && b.Bottom > b.Top)
                    SetWindowPos(me, IntPtr.Zero, b.Left, b.Top, b.Right - b.Left, b.Bottom - b.Top, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                if (_savedState == WindowState.Maximized) _window.WindowState = WindowState.Maximized;
            }
            catch (Exception ex) { Globals.WriteToLog("[FRAME] Could not restore the normal layout", ex); }
            Globals.WriteToLog("[FRAME] Restored the normal layout.");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (!_active || _transitioning) return IntPtr.Zero;
            try
            {
                switch (msg)
                {
                    case WM_ENTERSIZEMOVE:
                        _userMoving = true;
                        break;
                    case WM_EXITSIZEMOVE:
                        _userMoving = false;
                        QueueTick();
                        break;
                    case WM_MOVING:
                    case WM_SIZING:
                        if (_launcherHwnd != IntPtr.Zero && IsWindow(_launcherHwnd))
                            MoveLauncherInto((RECT)Marshal.PtrToStructure(lParam, typeof(RECT)), msg == WM_MOVING);
                        break;
                }
            }
            catch (Exception ex) { Globals.WriteToLog("[FRAME] Could not move the launcher with the frame", ex); }
            return IntPtr.Zero;
        }

        private void MoveLauncherInto(RECT frame, bool moveOnly)
        {
            if (!TryGetScale(out double sx, out double sy)) return;
            int side = (int)Math.Round(SideBand * sx), top = (int)Math.Round(TopBand * sy), bottom = (int)Math.Round(BottomBand * sy);
            if (!GetWindowRect(_launcherHwnd, out RECT outer) || !GetVisibleBounds(_launcherHwnd, out RECT visible)) return;
            int left = frame.Left + side - (visible.Left - outer.Left);
            int topPx = frame.Top + top - (visible.Top - outer.Top);
            int width = (frame.Right - frame.Left - 2 * side) + (visible.Left - outer.Left) + (outer.Right - visible.Right);
            int height = (frame.Bottom - frame.Top - top - bottom) + (visible.Top - outer.Top) + (outer.Bottom - visible.Bottom);
            var flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_ASYNCWINDOWPOS;
            if (moveOnly) flags |= SWP_NOSIZE;
            SetWindowPos(_launcherHwnd, IntPtr.Zero, left, topPx, width, height, flags);
        }

        private static bool GetVisibleBounds(IntPtr hwnd, out RECT r)
        {
            if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) == 0) return true;
            return GetWindowRect(hwnd, out r);
        }

        private IntPtr FindLauncherWindow(out RECT best, out bool processRunning)
        {
            best = default(RECT);
            var pids = new HashSet<uint>();
            foreach (var p in _launcherProcesses())
            {
                using (p) { try { pids.Add((uint)p.Id); } catch { } }
            }
            processRunning = pids.Count > 0;
            if (pids.Count == 0) return IntPtr.Zero;

            IntPtr found = IntPtr.Zero;
            long bestArea = 0;
            RECT bestRect = default(RECT);
            EnumWindows((hwnd, l) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!pids.Contains(pid)) return true;
                if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;
                var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
                RECT r;
                if (!GetVisibleBounds(hwnd, out r)) return true;
                bool minimized = IsIconic(hwnd);
                if (!minimized && (r.Right - r.Left < MinLauncherWidth || r.Bottom - r.Top < MinLauncherHeight)) return true;
                long area = minimized ? long.MaxValue / 2 : (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea) { bestArea = area; found = hwnd; bestRect = r; }
                return true;
            }, IntPtr.Zero);
            best = bestRect;
            return found;
        }

        #region Win32

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        private delegate void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200, SWP_ASYNCWINDOWPOS = 0x4000;
        private const int SW_MINIMIZE = 6, SW_RESTORE = 9;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const uint GW_OWNER = 4;
        private const uint GA_ROOT = 2;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int OBJID_WINDOW = 0;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000, WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const int WM_CLOSE = 0x0010;
        private const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
        private const uint EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const int WM_SIZING = 0x0214, WM_MOVING = 0x0216, WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventProc lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        #endregion
    }
}
