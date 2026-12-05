using System;

namespace Epic_Games_Account_Switcher_Globals
{
    /// <summary>
    /// The single set of rules for frame mode ("wrap around Epic Games Launcher"). The windows of the switcher and the
    /// launcher show, hide and minimize together; the PROCESSES are never tied together, except that the switcher exits
    /// when the user really closed the launcher (its process ended outside a planned restart such as an account switch).
    /// Pure logic (no windows, no clock) so every rule is unit-tested; LauncherFrameController applies the decision.
    /// </summary>
    public static class LauncherFrameLifecycle
    {
        /// <summary>How long the launcher process may be gone before that counts as "closed" (Epic restarts itself after updates).</summary>
        public static readonly TimeSpan ProcessExitGrace = TimeSpan.FromSeconds(10);
        /// <summary>How long the launcher window may be hidden before the switcher hides too (ignores brief flicker).</summary>
        public static readonly TimeSpan HiddenGrace = TimeSpan.FromMilliseconds(600);
        /// <summary>How long a planned restart (switch, add account) may keep the launcher away before the frame gives up.</summary>
        public static readonly TimeSpan RestartHold = TimeSpan.FromSeconds(120);

        public enum Decision
        {
            /// <summary>Nothing to change yet (debounce, launcher still starting).</summary>
            Wait,
            /// <summary>Wrap the frame around the launcher window (show the switcher if it was hidden or minimized with it).</summary>
            Wrap,
            /// <summary>The launcher is maximized: restore it inside the frame, which then fills the screen's work area.</summary>
            FitMaximized,
            /// <summary>The launcher was minimized: minimize the switcher too.</summary>
            Minimize,
            /// <summary>The launcher window was hidden (e.g. closed to Epic's tray icon): hide the switcher too.</summary>
            Hide,
            /// <summary>A planned restart is in progress: keep the frame and wait for the launcher.</summary>
            HoldForRestart,
            /// <summary>The launcher never appeared in this session: show the normal dashboard.</summary>
            ShowNormal,
            /// <summary>The user closed the launcher: exit the switcher as well.</summary>
            ExitApp
        }

        public sealed class Inputs
        {
            public bool LauncherProcessRunning { get; set; }
            public bool LauncherWindowVisible { get; set; }
            public bool LauncherMinimized { get; set; }
            public bool LauncherMaximized { get; set; }
            /// <summary>An account switch / capture / sign-in is running or just ended: the launcher closing is expected.</summary>
            public bool RestartExpected { get; set; }
            /// <summary>The launcher window was wrapped at least once since the frame was turned on.</summary>
            public bool LauncherSeen { get; set; }
            /// <summary>How long the launcher process has been gone (zero while it runs).</summary>
            public TimeSpan ProcessGoneFor { get; set; }
            /// <summary>How long the launcher window has been missing or hidden (zero while it is shown).</summary>
            public TimeSpan WindowGoneFor { get; set; }
        }

        public static Decision Decide(Inputs i)
        {
            if (i == null) return Decision.Wait;

            if (!i.LauncherProcessRunning)
            {
                if (i.RestartExpected) return i.ProcessGoneFor < RestartHold ? Decision.HoldForRestart : Decision.ShowNormal;
                if (!i.LauncherSeen) return Decision.ShowNormal;
                return i.ProcessGoneFor >= ProcessExitGrace ? Decision.ExitApp : Decision.Wait;
            }

            if (!i.LauncherWindowVisible)
            {
                if (i.RestartExpected) return Decision.HoldForRestart;
                if (!i.LauncherSeen) return Decision.Wait; // still starting up
                return i.WindowGoneFor >= HiddenGrace ? Decision.Hide : Decision.Wait;
            }

            if (i.LauncherMinimized) return Decision.Minimize;
            if (i.LauncherMaximized) return Decision.FitMaximized;
            return Decision.Wrap;
        }

        /// <summary>
        /// Whether the frame must be moved, resized or re-stacked. Re-applying an unchanged placement (4 times a second
        /// and on every window event) made the launcher area flicker, so it is applied only when something changed.
        /// Rectangles are left, top, width, height in pixels.
        /// </summary>
        public static bool NeedsPlacement(int[] current, int[] target, bool directlyBelowLauncher)
        {
            if (!directlyBelowLauncher || current == null || target == null || current.Length != 4 || target.Length != 4) return true;
            for (int k = 0; k < 4; k++) if (current[k] != target[k]) return true;
            return false;
        }
    }
}
