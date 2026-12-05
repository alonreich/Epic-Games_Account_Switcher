using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Add-on entry point. The switcher starts it with its own --user-data / --log-dir (and --dev), so both read the same
    /// saved accounts. One instance per mode.
    /// </summary>
    public partial class App : Application
    {
        private static Mutex _mutex;
        public static bool IsDevMode { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var userData = Arg(e.Args, "--user-data");
            var logDir = Arg(e.Args, "--log-dir");
            if (!string.IsNullOrWhiteSpace(userData)) Globals.UserDataFolderOverride = userData;
            if (!string.IsNullOrWhiteSpace(logDir)) Globals.LogFolderOverride = logDir;
            var dev = Array.Exists(e.Args, a => string.Equals(a, "--dev", StringComparison.OrdinalIgnoreCase));
            IsDevMode = dev;

            // Test hook: --selftest <image.png> <rows.json> reads a picture with the real OCR + parser and exits (no window).
            var selfTest = Array.FindIndex(e.Args, a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase));
            if (selfTest >= 0 && e.Args.Length > selfTest + 2) { Shutdown(SelfTest.Run(e.Args[selfTest + 1], e.Args[selfTest + 2])); return; }

            // Developer tool: --probe <out folder> <steps...> (see Probe).
            var probe = Array.FindIndex(e.Args, a => string.Equals(a, "--probe", StringComparison.OrdinalIgnoreCase));
            if (probe >= 0 && e.Args.Length > probe + 1) { Shutdown(Probe.Run(e.Args[probe + 1], e.Args.Skip(probe + 2).ToArray())); return; }

            var fixAccount = Array.FindIndex(e.Args, a => string.Equals(a, "--fix-account", StringComparison.OrdinalIgnoreCase));
            if (fixAccount >= 0 && e.Args.Length > fixAccount + 4) { Shutdown(Probe.FixAccount(e.Args[fixAccount + 1], e.Args[fixAccount + 2], e.Args[fixAccount + 3], e.Args[fixAccount + 4])); return; }

            var fixHere = Array.FindIndex(e.Args, a => string.Equals(a, "--fix-here", StringComparison.OrdinalIgnoreCase));
            if (fixHere >= 0 && e.Args.Length > fixHere + 4) { Shutdown(Probe.FixHere(e.Args[fixHere + 1], e.Args[fixHere + 2], e.Args[fixHere + 3], e.Args[fixHere + 4])); return; }

            // Developer check: --overlay-demo <seconds> [visible] shows the status panel and tests that screen capture skips it.
            var overlayDemo = Array.FindIndex(e.Args, a => string.Equals(a, "--overlay-demo", StringComparison.OrdinalIgnoreCase));
            if (overlayDemo >= 0 && e.Args.Length > overlayDemo + 1 && int.TryParse(e.Args[overlayDemo + 1], out var demoSeconds))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var visible = e.Args.Length > overlayDemo + 2 && string.Equals(e.Args[overlayDemo + 2], "visible", StringComparison.OrdinalIgnoreCase);
                StatusOverlay.Demo(Math.Max(2, demoSeconds), visible, Shutdown);
                return;
            }

            _mutex = new Mutex(true, "Local\\EpicGamesAccountSwitcher.GameSync" + (dev ? ".DEV" : ""), out var createdNew);
            var showEventName = ShowEventName + (dev ? ".DEV" : "");
            if (!createdNew)
            {
                // Already open (maybe behind other windows): bring that window to the front instead of doing nothing.
                try { if (EventWaitHandle.TryOpenExisting(showEventName, out var ev)) using (ev) ev.Set(); }
                catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not signal the open window", ex); }
                Shutdown(0);
                return;
            }

            Globals.WriteToLog("[GAMESYNC] Started (reads the game's settings files; sends input to the game only for FIX IN GAME).");
            DispatcherUnhandledException += (s, ev) => { Globals.WriteToLog("[GAMESYNC] Unhandled UI error", ev.Exception); ev.Handled = true; };
            var window = new GameSyncWindow();
            MainWindow = window;
            window.Show();
            StartShowRequestListener(showEventName);
        }

        private const string ShowEventName = "Local\\EpicGamesAccountSwitcher.GameSync.ShowRequest";
        private static EventWaitHandle _showEvent;

        /// <summary>Same pattern as the switcher's ShowRequest: a second start sets the event, this instance shows its window.</summary>
        private void StartShowRequestListener(string name)
        {
            try { _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Show listener unavailable", ex); return; }
            var handle = _showEvent;
            new Thread(() =>
            {
                while (true)
                {
                    try { handle.WaitOne(); } catch { return; }
                    try { Dispatcher.BeginInvoke(new Action(() => (MainWindow as GameSyncWindow)?.ShowFromOtherInstance())); }
                    catch { return; }
                }
            }) { IsBackground = true, Name = "GameSyncShowRequestListener" }.Start();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _mutex?.ReleaseMutex(); _mutex?.Dispose(); } catch { }
            base.OnExit(e);
        }

        private static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }

    /// <summary>{local:T 'English text'}: localized XAML text (same as the switcher's TExtension).</summary>
    public class TExtension : MarkupExtension
    {
        public TExtension() { }
        public TExtension(string text) { Text = text; }
        [ConstructorArgument("text")] public string Text { get; set; }
        public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text ?? ""); // extractor: passthrough
    }
}
