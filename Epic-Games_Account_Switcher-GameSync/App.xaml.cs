using System;
using System.IO;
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

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            var userData = Arg(e.Args, "--user-data");
            var logDir = Arg(e.Args, "--log-dir");
            if (!string.IsNullOrWhiteSpace(userData)) Globals.UserDataFolderOverride = userData;
            if (!string.IsNullOrWhiteSpace(logDir)) Globals.LogFolderOverride = logDir;
            var dev = Array.Exists(e.Args, a => string.Equals(a, "--dev", StringComparison.OrdinalIgnoreCase));

            // Test hook: --selftest <image.png> <rows.json> reads a picture with the real OCR + parser and exits (no window).
            var selfTest = Array.FindIndex(e.Args, a => string.Equals(a, "--selftest", StringComparison.OrdinalIgnoreCase));
            if (selfTest >= 0 && e.Args.Length > selfTest + 2) { Shutdown(SelfTest.Run(e.Args[selfTest + 1], e.Args[selfTest + 2])); return; }

            _mutex = new Mutex(true, "Local\\EpicGamesAccountSwitcher.GameSync" + (dev ? ".DEV" : ""), out var createdNew);
            if (!createdNew) { Shutdown(0); return; }

            Globals.WriteToLog("[GAMESYNC] Started (watch mode only; never sends input to the game).");
            DispatcherUnhandledException += (s, ev) => { Globals.WriteToLog("[GAMESYNC] Unhandled UI error", ev.Exception); ev.Handled = true; };
            var window = new GameSyncWindow();
            MainWindow = window;
            window.Show();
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
