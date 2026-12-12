using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Epic_Games_Account_Switcher_GameSync
{
    public static class GameInput
    {
        public static int StepDelayMs { get; set; } = 120;

        public static bool Focus(GameCapture.GameWindow game)
        {
            if (game == null) return false;
            if (GetForegroundWindow() == game.Handle) return true;
            if (IsIconic(game.Handle)) ShowWindow(game.Handle, SW_RESTORE);
            KeyRaw(VK_MENU, false); KeyRaw(VK_MENU, true);
            SetForegroundWindow(game.Handle);
            for (int i = 0; i < 20 && GetForegroundWindow() != game.Handle; i++) Thread.Sleep(50);
            Thread.Sleep(300);
            return GetForegroundWindow() == game.Handle;
        }

        public static void Click(int x, int y)
        {
            MoveTo(x, y);
            Thread.Sleep(60);
            Mouse(MOUSEEVENTF_LEFTDOWN, 0);
            Thread.Sleep(50);
            Mouse(MOUSEEVENTF_LEFTUP, 0);
            Thread.Sleep(StepDelayMs);
        }

        public static void MoveTo(int x, int y)
        {
            SetCursorPos(x, y);
            Mouse(MOUSEEVENTF_MOVE, 0, 1, 0);
            Mouse(MOUSEEVENTF_MOVE, 0, -1, 0);
        }

        public static void Scroll(int x, int y, int notches)
        {
            MoveTo(x, y);
            Thread.Sleep(40);
            var step = notches > 0 ? 1 : -1;
            for (int i = 0; i < Math.Abs(notches); i++) { Mouse(MOUSEEVENTF_WHEEL, step * WHEEL_DELTA); Thread.Sleep(35); }
            Thread.Sleep(StepDelayMs);
        }

        public static bool Press(string unrealKeyName)
        {
            if (!TryVirtualKey(unrealKeyName, out var vk)) return false;
            KeyRaw(vk, false);
            Thread.Sleep(50);
            KeyRaw(vk, true);
            Thread.Sleep(StepDelayMs);
            return true;
        }

        public static bool TryVirtualKey(string name, out ushort vk)
        {
            vk = 0;
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (name.Length == 1 && char.IsLetterOrDigit(name[0])) { vk = char.ToUpperInvariant(name[0]); return true; }
            if (name.StartsWith("F") && int.TryParse(name.Substring(1), out var f) && f >= 1 && f <= 24) { vk = (ushort)(0x70 + f - 1); return true; }
            if (name.StartsWith("NumPad") && int.TryParse(name.Substring(6), out var n) && n >= 0 && n <= 9) { vk = (ushort)(0x60 + n); return true; }
            var words = new Dictionary<string, string> { ["Zero"] = "0", ["One"] = "1", ["Two"] = "2", ["Three"] = "3", ["Four"] = "4", ["Five"] = "5", ["Six"] = "6", ["Seven"] = "7", ["Eight"] = "8", ["Nine"] = "9" };
            if (name.StartsWith("NumPad") && words.TryGetValue(name.Substring(6), out var pad)) { vk = (ushort)(0x60 + pad[0] - '0'); return true; }
            if (words.TryGetValue(name, out var digit)) { vk = digit[0]; return true; }
            return Named.TryGetValue(name, out vk);
        }

        private static readonly Dictionary<string, ushort> Named = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["Escape"] = 0x1B, ["Enter"] = 0x0D, ["SpaceBar"] = 0x20, ["Tab"] = 0x09, ["BackSpace"] = 0x08, ["Delete"] = 0x2E, ["Insert"] = 0x2D,
            ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["Up"] = 0x26, ["Down"] = 0x28, ["Left"] = 0x25, ["Right"] = 0x27,
            ["LeftShift"] = 0xA0, ["RightShift"] = 0xA1, ["LeftControl"] = 0xA2, ["RightControl"] = 0xA3, ["LeftAlt"] = 0xA4, ["RightAlt"] = 0xA5,
            ["CapsLock"] = 0x14, ["NumLock"] = 0x90, ["Tilde"] = 0xC0, ["Hyphen"] = 0xBD, ["Equals"] = 0xBB, ["LeftBracket"] = 0xDB, ["RightBracket"] = 0xDD,
            ["Backslash"] = 0xDC, ["Semicolon"] = 0xBA, ["Apostrophe"] = 0xDE, ["Comma"] = 0xBC, ["Period"] = 0xBE, ["Slash"] = 0xBF,
            ["Multiply"] = 0x6A, ["Add"] = 0x6B, ["Subtract"] = 0x6D, ["Decimal"] = 0x6E, ["Divide"] = 0x6F,
        };

        #region Win32
        private const int INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_WHEEL = 0x0800;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_SCANCODE = 0x0008;
        private const int WHEEL_DELTA = 120, SW_RESTORE = 9;
        private const ushort VK_MENU = 0x12;

        [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx, dy; public int mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] private struct INPUT { public int type; public InputUnion u; }

        private static void Mouse(uint flags, int data, int dx = 0, int dy = 0)
        {
            var input = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } } };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }

        private static void KeyRaw(ushort vk, bool up)
        {
            var scan = (ushort)MapVirtualKey(vk, 0);
            var flags = KEYEVENTF_SCANCODE | (up ? KEYEVENTF_KEYUP : 0);
            if (IsExtended(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
            var input = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = scan, dwFlags = flags } } };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }

        private static bool IsExtended(ushort vk) =>
            vk == 0xA3 || vk == 0xA5 || (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x6F || vk == 0x90;

        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        #endregion
    }
}
