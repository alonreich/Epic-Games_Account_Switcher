using System;

namespace Epic_Games_Account_Switcher_Globals
{
    public static class LauncherFrameLifecycle
    {
        public static readonly TimeSpan ProcessExitGrace = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan HiddenGrace = TimeSpan.FromMilliseconds(600);
        public static readonly TimeSpan RestartHold = TimeSpan.FromSeconds(120);

        public enum Decision
        {
            Wait,
            Wrap,
            FitMaximized,
            Minimize,
            Hide,
            HoldForRestart,
            ShowNormal,
            ExitApp
        }

        public sealed class Inputs
        {
            public bool LauncherProcessRunning { get; set; }
            public bool LauncherWindowVisible { get; set; }
            public bool LauncherMinimized { get; set; }
            public bool LauncherMaximized { get; set; }
            public bool RestartExpected { get; set; }
            public bool LauncherSeen { get; set; }
            public bool CloseRequested { get; set; }
            public TimeSpan ProcessGoneFor { get; set; }
            public TimeSpan WindowGoneFor { get; set; }
        }

        public static Decision Decide(Inputs i)
        {
            if (i == null) return Decision.Wait;

            if (i.CloseRequested && !i.RestartExpected && !i.LauncherWindowVisible) return Decision.ExitApp;
            if (!i.LauncherProcessRunning)
            {
                if (i.RestartExpected) return i.ProcessGoneFor < RestartHold ? Decision.HoldForRestart : Decision.ShowNormal;
                if (!i.LauncherSeen) return Decision.ShowNormal;
                if (i.ProcessGoneFor >= ProcessExitGrace) return Decision.ExitApp;
                return i.ProcessGoneFor >= HiddenGrace ? Decision.Hide : Decision.Wait;
            }

            if (!i.LauncherWindowVisible)
            {
                if (i.RestartExpected) return Decision.HoldForRestart;
                if (!i.LauncherSeen) return Decision.Wait;
                return i.WindowGoneFor >= HiddenGrace ? Decision.ExitApp : Decision.Wait;
            }

            if (i.LauncherMinimized) return Decision.Minimize;
            if (i.LauncherMaximized) return Decision.FitMaximized;
            return Decision.Wrap;
        }

        public static bool NeedsPlacement(int[] current, int[] target, bool directlyBelowLauncher)
        {
            if (!directlyBelowLauncher || current == null || target == null || current.Length != 4 || target.Length != 4) return true;
            for (int k = 0; k < 4; k++) if (current[k] != target[k]) return true;
            return false;
        }
    }
}
