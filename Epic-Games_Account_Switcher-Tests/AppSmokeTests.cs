using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Automation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// End-to-end: starts the real app (dev mode, empty temporary data folder, nothing launched, no update check), checks
    /// the main window and Settings through UI Automation, then asks it to exit the way setup does. Catches startup
    /// crashes, broken XAML/resources and missing buttons that unit tests cannot see.
    /// Inconclusive (skipped) when no desktop is available (CI) or a dev instance is already running.
    /// </summary>
    [TestClass]
    public class AppSmokeTests
    {
        private const string DevMutex = "{A240C23D-6F45-4E92-9979-11E6CE10A22C}.DEV";
        private const string ShutdownEvent = "Local\\EpicGamesAccountSwitcher.ShutdownRequest.DEV";

        [TestMethod]
        [TestCategory("Smoke")]
        [Timeout(120000)]
        public void App_StartsShowsMainUiAndExitsCleanly()
        {
            if (!Environment.UserInteractive || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || Environment.GetEnvironmentVariable("EGAS_SKIP_SMOKE") == "1")
                Assert.Inconclusive("No interactive desktop (CI or EGAS_SKIP_SMOKE=1).");
            if (Mutex.TryOpenExisting(DevMutex, out var running)) { running.Dispose(); Assert.Inconclusive("A dev instance of the app is running. Close it to run the smoke test."); }

            var exe = FindBuiltExe();
            if (exe == null) Assert.Inconclusive("The app is not built yet (Epic-Games_Account_Switcher.exe not found under the client's bin folder).");

            var root = Path.Combine(Path.GetTempPath(), "egas_smoke_" + Guid.NewGuid().ToString("N"));
            var data = Path.Combine(root, "data");
            var logs = Path.Combine(root, "logs");
            Directory.CreateDirectory(data);
            // Nothing outside the temp folder may change: no launcher start, no update check, no frame mode, no banners.
            File.WriteAllText(Path.Combine(data, "appsettings.json"),
                "{\"AutoCheckForUpdates\":false,\"OpenEpicLauncherOnStartup\":false,\"ExperimentalLauncherFrame\":false," +
                "\"PromptOnUnsavedLogin\":false,\"MinimizeToTray\":false,\"TrayHintShown\":true,\"CloseOnceLaunched\":false}");

            Process app = null;
            try
            {
                app = Process.Start(new ProcessStartInfo(exe)
                {
                    Arguments = "--dev --user-data \"" + data + "\" --log-dir \"" + logs + "\"",
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(exe)
                });
                Assert.IsNotNull(app, "The app did not start.");

                var window = WaitFor(() =>
                {
                    app.Refresh();
                    if (app.HasExited) Assert.Fail("The app exited during startup (exit code " + app.ExitCode + "). Log:\n" + ReadLog(logs));
                    return app.MainWindowHandle == IntPtr.Zero ? null : AutomationElement.FromHandle(app.MainWindowHandle);
                }, TimeSpan.FromSeconds(45), "main window");

                // The empty state offers exactly one way to add an account.
                Assert.IsNotNull(WaitFor(() => FindByName(window, "Add account"), TimeSpan.FromSeconds(15), "ADD ACCOUNT button"));
                foreach (var gone in new[] { "Sign in to add an account", "Exit frame mode", "Add the account signed in to Epic Games Launcher" })
                    Assert.IsNull(FindByName(window, gone), "'" + gone + "' must not be shown any more.");

                // Settings opens from the title-bar gear and holds Data and Start with Windows.
                var gear = FindByName(window, "Settings");
                Assert.IsNotNull(gear, "Settings gear not found.");
                var pid = app.Id;
                // Right after a fresh build the first start is slow and a click on the gear can come before the app
                // handles input (the release run failed that way once). Click again if Settings did not open.
                AutomationElement opened = null;
                for (var attempt = 0; attempt < 3 && opened == null; attempt++)
                {
                    ((InvokePattern)gear.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    var sw = Stopwatch.StartNew();
                    while (opened == null && sw.Elapsed < TimeSpan.FromSeconds(8))
                    {
                        try { opened = FindInProcess(pid, "Start with Windows"); } catch (ElementNotAvailableException) { }
                        if (opened == null) Thread.Sleep(250);
                    }
                }
                Assert.IsNotNull(opened, "Settings did not open from the gear (3 clicks).");
                foreach (var name in new[] { "Start with Windows", "Create backup", "Restore backup", "View logs", "Exit the app" })
                    Assert.IsNotNull(WaitFor(() => FindInProcess(pid, name), TimeSpan.FromSeconds(10), "'" + name + "' in Settings"), "'" + name + "' missing from Settings.");

                // Exit the way setup does (graceful shutdown request).
                using (var ev = EventWaitHandle.OpenExisting(ShutdownEvent)) ev.Set();
                Assert.IsTrue(app.WaitForExit(30000), "The app did not exit after the shutdown request.");

                var log = ReadLog(logs);
                StringAssert.Contains(log, "APP_START");
                foreach (var bad in new[] { "[FATAL_CRASH]", "[LAUNCH_ERROR]", "XamlParseException", "Cannot find resource" })
                    Assert.IsFalse(log.Contains(bad), "The log reports '" + bad + "':\n" + log);
            }
            finally
            {
                // Only the process this test started.
                try { if (app != null && !app.HasExited) { app.Kill(true); app.WaitForExit(10000); } } catch { }
                app?.Dispose();
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static string FindBuiltExe()
        {
            var bin = Path.Combine(Repo.Client, "bin");
            if (!Directory.Exists(bin)) return null;
            // The exe built with the same configuration as these tests, else the newest one.
            var config = AppContext.BaseDirectory.IndexOf(Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0 ? "Release" : "Debug";
            var all = Directory.EnumerateFiles(bin, "Epic-Games_Account_Switcher.exe", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "publish" + Path.DirectorySeparatorChar))
                .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
            return all.FirstOrDefault(f => f.Contains(Path.DirectorySeparatorChar + config + Path.DirectorySeparatorChar)) ?? all.FirstOrDefault();
        }

        private static AutomationElement FindByName(AutomationElement scope, string name) =>
            scope.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));

        /// <summary>Searches every window of the process (the Settings popup is a separate window).</summary>
        private static AutomationElement FindInProcess(int pid, string name)
        {
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, pid));
            foreach (AutomationElement w in windows)
            {
                if (w.Current.Name == name) return w;
                var found = FindByName(w, name);
                if (found != null) return found;
            }
            return null;
        }

        private static T WaitFor<T>(Func<T> probe, TimeSpan timeout, string what) where T : class
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                T value = null;
                try { value = probe(); }
                catch (ElementNotAvailableException) { }
                if (value != null) return value;
                Thread.Sleep(250);
            }
            Assert.Fail("Timed out waiting for " + what + ".");
            return null;
        }

        private static string ReadLog(string folder)
        {
            try
            {
                return string.Join("\n", Directory.EnumerateFiles(folder, "*.log", SearchOption.AllDirectories).Select(f =>
                {
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs)) return r.ReadToEnd();
                }));
            }
            catch (Exception ex) { return "(log unreadable: " + ex.Message + ")"; }
        }
    }
}
