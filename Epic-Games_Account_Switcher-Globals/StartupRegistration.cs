using System;
using Microsoft.Win32;

namespace Epic_Games_Account_Switcher_Globals
{
    /// <summary>
    /// "Start with Windows": a value under the current user's Run key that starts the app hidden in the notification area
    /// (<see cref="TrayArgument"/>), so frame mode can wrap Epic Games Launcher whenever it opens. Per user, no admin.
    /// </summary>
    public static class StartupRegistration
    {
        public const string TrayArgument = "--tray";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "Epic-Games_Account_Switcher";

        /// <summary>The Run command for an executable: quoted path plus the tray argument.</summary>
        public static string BuildCommand(string exePath) => "\"" + exePath + "\" " + TrayArgument;

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                    return key?.GetValue(ValueName) is string value && !string.IsNullOrWhiteSpace(value);
            }
            catch (Exception ex) { Globals.WriteToLog("[STARTUP] Could not read the Run key", ex); return false; }
        }

        /// <summary>Adds or removes the Run value. Returns false (after logging) when Windows refused.</summary>
        public static bool Set(bool enabled, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true))
                {
                    if (key == null) return false;
                    if (enabled) key.SetValue(ValueName, BuildCommand(exePath), RegistryValueKind.String);
                    else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
                }
                return true;
            }
            catch (Exception ex) { Globals.WriteToLog("[STARTUP] Could not change the Run key", ex); return false; }
        }
    }
}
