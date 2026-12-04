using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Finds the Fortnite window and copies its pixels (like a screenshot tool). READ ONLY: nothing is ever sent to the game
    /// (no keys, no clicks, no window messages). Works in Windowed Fullscreen / Windowed; exclusive Fullscreen may capture
    /// black, which <see cref="GameFrame.LooksBlack"/> detects so the user can be told.
    /// </summary>
    public static class GameCapture
    {
        public const string ProcessName = "FortniteClient-Win64-Shipping";

        public sealed class GameWindow
        {
            public IntPtr Handle { get; set; }
            public int ProcessId { get; set; }
            /// <summary>Client area in physical screen pixels.</summary>
            public int Left { get; set; }
            public int Top { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            public bool IsForeground { get; set; }
            public bool IsMinimized { get; set; }
        }

        /// <summary>The visible Fortnite window, or null when the game is not running.</summary>
        public static GameWindow FindGame()
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(ProcessName); } catch { return null; }
            try
            {
                foreach (var p in processes)
                {
                    IntPtr hwnd;
                    try { hwnd = p.MainWindowHandle; } catch { continue; }
                    if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) continue;
                    if (!GetClientRect(hwnd, out var rc)) continue;
                    var origin = new POINT { X = 0, Y = 0 };
                    if (!ClientToScreen(hwnd, ref origin)) continue;
                    GetWindowThreadProcessId(GetForegroundWindow(), out var fgPid);
                    return new GameWindow
                    {
                        Handle = hwnd,
                        ProcessId = p.Id,
                        Left = origin.X,
                        Top = origin.Y,
                        Width = rc.Right - rc.Left,
                        Height = rc.Bottom - rc.Top,
                        IsForeground = fgPid == (uint)p.Id,
                        IsMinimized = IsIconic(hwnd)
                    };
                }
                return null;
            }
            finally { foreach (var p in processes) p.Dispose(); }
        }

        /// <summary>
        /// True while Windows is locked (lock screen, sign-in screen, UAC prompt): nothing can be seen or clicked then.
        /// The input desktop cannot be opened from the user's desktop, or the lock screen app is in front.
        /// </summary>
        public static bool IsScreenLocked()
        {
            var desk = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
            if (desk == IntPtr.Zero) return true;
            CloseDesktop(desk);
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out var pid);
            try { using (var p = Process.GetProcessById((int)pid)) return string.Equals(p.ProcessName, "LockApp", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        /// <summary>Copies the game's client area from the screen (BGRA, top-down). Null when it can't be copied.</summary>
        public static GameFrame Capture(GameWindow game)
        {
            if (game == null || game.Width < 320 || game.Height < 200) return null;
            IntPtr screenDc = IntPtr.Zero, memDc = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                memDc = CreateCompatibleDC(screenDc);
                bitmap = CreateCompatibleBitmap(screenDc, game.Width, game.Height);
                old = SelectObject(memDc, bitmap);
                if (!BitBlt(memDc, 0, 0, game.Width, game.Height, screenDc, game.Left, game.Top, SRCCOPY | CAPTUREBLT)) return null;
                SelectObject(memDc, old); old = IntPtr.Zero;

                var info = new BITMAPINFO { biSize = Marshal.SizeOf<BITMAPINFO>(), biWidth = game.Width, biHeight = -game.Height, biPlanes = 1, biBitCount = 32, biCompression = 0 };
                var pixels = new byte[game.Width * game.Height * 4];
                if (GetDIBits(memDc, bitmap, 0, (uint)game.Height, pixels, ref info, 0) == 0) return null;
                return new GameFrame(pixels, game.Width, game.Height, game.Left, game.Top);
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memDc, old);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        #region Win32 (read-only queries and screen copy)
        private const int SRCCOPY = 0x00CC0020;
        private const int CAPTUREBLT = 0x40000000;
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public int[] bmiColors;
        }
        private const uint DESKTOP_READOBJECTS = 0x0001;
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFO info, uint usage);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        #endregion
    }

    /// <summary>A copied frame: BGRA pixels plus where it was on screen.</summary>
    public sealed class GameFrame
    {
        public GameFrame(byte[] bgra, int width, int height, int screenLeft, int screenTop)
        {
            Bgra = bgra; Width = width; Height = height; ScreenLeft = screenLeft; ScreenTop = screenTop;
        }
        public byte[] Bgra { get; }
        public int Width { get; }
        public int Height { get; }
        public int ScreenLeft { get; }
        public int ScreenTop { get; }

        /// <summary>Almost all black: exclusive Fullscreen (or a loading screen) can't be read.</summary>
        public bool LooksBlack()
        {
            long sum = 0; int samples = 0;
            for (int i = 0; i < Bgra.Length; i += 4 * 97) { sum += Bgra[i] + Bgra[i + 1] + Bgra[i + 2]; samples++; }
            return samples == 0 || sum / (samples * 3.0) < 4;
        }

        /// <summary>A small fingerprint of the frame, to skip reading the same still menu again.</summary>
        public long Fingerprint()
        {
            unchecked
            {
                long h = 1469598103934665603;
                for (int i = 0; i < Bgra.Length; i += 4 * 1013) { h = (h ^ (Bgra[i] >> 3)) * 1099511628211; h = (h ^ (Bgra[i + 1] >> 3)) * 1099511628211; }
                return h;
            }
        }
    }
}
