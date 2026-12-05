using System;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Epic_Games_Account_Switcher_Globals;
using Forms = System.Windows.Forms;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Tells the user a long run has finished or needs them (user decision 2026-12-05): a short Windows sound, a Windows
    /// notification and a flashing taskbar button (until the window is brought to the front).
    /// </summary>
    public static class DoneAlert
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }
        private const uint FLASHW_ALL = 3, FLASHW_TIMERNOFG = 12;
        [DllImport("user32.dll")] private static extern bool FlashWindowEx(ref FLASHWINFO info);

        private static Forms.NotifyIcon _icon;
        private static DispatcherTimer _hide;

        public static void Show(IntPtr window, string title, string message, bool problem)
        {
            try { (problem ? SystemSounds.Exclamation : SystemSounds.Asterisk).Play(); } catch { }
            try
            {
                var info = new FLASHWINFO { hwnd = window, dwFlags = FLASHW_ALL | FLASHW_TIMERNOFG };
                info.cbSize = (uint)Marshal.SizeOf(info);
                FlashWindowEx(ref info);
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not flash the taskbar button", ex); }
            try
            {
                if (_icon == null)
                {
                    _icon = new Forms.NotifyIcon { Text = L.T("Compare Fortnite Settings") };
                    var exe = Environment.ProcessPath;
                    _icon.Icon = exe != null ? System.Drawing.Icon.ExtractAssociatedIcon(exe) : System.Drawing.SystemIcons.Information;
                }
                _icon.Visible = true;
                _icon.ShowBalloonTip(8000, title, message, problem ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
                // The icon is only there to carry the notification: take it away again afterwards.
                _hide?.Stop();
                _hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
                _hide.Tick += (s, e) => { _hide.Stop(); if (_icon != null) _icon.Visible = false; };
                _hide.Start();
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not show the Windows notification", ex); }
        }

        public static void Dispose()
        {
            _hide?.Stop();
            if (_icon == null) return;
            _icon.Visible = false;
            _icon.Dispose();
            _icon = null;
        }
    }
}
