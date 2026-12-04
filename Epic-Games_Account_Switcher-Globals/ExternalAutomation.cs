using System;
using System.Threading;

namespace Epic_Games_Account_Switcher_Globals
{
    /// <summary>
    /// Cross-process signal: another program of ours (the game settings add-on) is switching accounts and restarting the
    /// launcher on its own. While it runs, the switcher treats launcher restarts as planned, starts no switch of its own and
    /// asks nothing about new sign-ins. A named mutex: it disappears by itself if the add-on exits or crashes.
    /// </summary>
    public static class ExternalAutomation
    {
        private static string Name(bool devMode) => "Local\\EpicGamesAccountSwitcher.Automation" + (devMode ? ".DEV" : "");

        /// <summary>Takes the signal. Null when another run already holds it. Dispose to release.</summary>
        public static IDisposable TryBegin(bool devMode)
        {
            var mutex = new Mutex(true, Name(devMode), out bool createdNew);
            if (createdNew) return new Holder(mutex);
            mutex.Dispose();
            return null;
        }

        public static bool IsRunning(bool devMode)
        {
            try
            {
                if (!Mutex.TryOpenExisting(Name(devMode), out var m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }
            catch (Exception) { return false; }
        }

        private sealed class Holder : IDisposable
        {
            private Mutex _mutex;
            public Holder(Mutex mutex) { _mutex = mutex; }
            public void Dispose()
            {
                var m = Interlocked.Exchange(ref _mutex, null);
                if (m == null) return;
                try { m.ReleaseMutex(); } catch (ApplicationException) { }
                m.Dispose();
            }
        }
    }
}
