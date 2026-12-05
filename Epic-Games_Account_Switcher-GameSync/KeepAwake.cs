using System;
using System.Runtime.InteropServices;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Keeps the PC and screen awake while a run is going on (sleep or the lock screen would stop it halfway). Always
    /// paired with <see cref="SafetyTimer"/>: it is never left on after a run, and never longer than the timer allows.
    /// Call from the UI thread (the setting belongs to the calling thread).
    /// </summary>
    public static class KeepAwake
    {
        private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001, ES_DISPLAY_REQUIRED = 0x00000002;
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

        public static bool IsOn { get; private set; }

        public static void Begin()
        {
            if (IsOn) return;
            IsOn = SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) != 0;
            Globals.WriteToLog(IsOn ? "[GAMESYNC] Keeping the PC awake during the run." : "[GAMESYNC] Could not keep the PC awake.");
        }

        public static void End()
        {
            if (!IsOn) return;
            SetThreadExecutionState(ES_CONTINUOUS);
            IsOn = false;
            Globals.WriteToLog("[GAMESYNC] The PC may sleep again.");
        }
    }
}
