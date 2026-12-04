using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// Live round trips on the real game (#10): change one setting in Fortnite's menus with the add-on, check that the app
    /// reads the new value from the account's settings file and reports it as a difference, then put it back and check the
    /// whole file is as it was. Opt-in only: set EGAS_LIVE_GAME=1 (they take over the mouse and keyboard). The in-game
    /// tests need Fortnite open in the lobby or settings; the full-run test needs it closed and EGAS_LIVE_ACCOUNT=&lt;account id&gt;.
    /// </summary>
    [TestClass]
    [TestCategory("LiveGame")]
    public class GameSyncLiveTests
    {
        private const string Toggle = "bInvertedPitchForFightersMouse"; // Invert Fighter Mouse Controls: harmless
        private const string Slider = "TargetingSlow";                  // Targeting Sensitivity (shown as %)

        private static string AddOnExe()
        {
            var bin = Path.Combine(Repo.Client, "bin");
            return !Directory.Exists(bin) ? null : Directory.EnumerateFiles(bin, "Epic-Games_Account_Switcher-GameSync.exe", SearchOption.AllDirectories)
                .Where(f => f.Contains(Path.DirectorySeparatorChar + "AddOns" + Path.DirectorySeparatorChar))
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        private static bool GameRunning => Process.GetProcessesByName("FortniteClient-Win64-Shipping").Length > 0;

        private static string Need(bool gameOpen)
        {
            if (Environment.GetEnvironmentVariable("EGAS_LIVE_GAME") != "1") Assert.Inconclusive("Live game test: set EGAS_LIVE_GAME=1 to run (takes over mouse and keyboard).");
            var exe = AddOnExe();
            if (exe == null) Assert.Inconclusive("The add-on is not built.");
            if (gameOpen && !GameRunning) Assert.Inconclusive("Open Fortnite (lobby) first.");
            if (!gameOpen && GameRunning) Assert.Inconclusive("Close Fortnite first: this test starts it itself.");
            return exe;
        }

        /// <summary>The account Fortnite signed in to on its current run (from its own log).</summary>
        private static string SignedInAccount()
        {
            var id = FortniteLog.Parse(FortniteLog.ReadText()).AccountId;
            if (string.IsNullOrEmpty(id)) Assert.Inconclusive("Fortnite's log does not name the signed-in account yet.");
            return id;
        }

        private static Dictionary<string, string> Read(string id)
        {
            var r = ClientSettingsFile.ReadAccount(id, "Live");
            Assert.IsNotNull(r, "No settings file for the account.");
            return r.Settings.ToDictionary(k => k.Key, k => k.Value.Value);
        }

        private static string Value(Dictionary<string, string> s, string key) => s.TryGetValue(key, out var v) ? v : ClientSettingsFile.GameDefault;

        private static (int Code, string Log) Run(string exe, string logName, params string[] args)
        {
            var dir = Path.Combine(Path.GetTempPath(), "egas_live_" + DateTime.Now.ToString("HHmmssfff", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) };
            psi.ArgumentList.Add(args[0]);
            psi.ArgumentList.Add(dir);
            foreach (var a in args.Skip(1)) psi.ArgumentList.Add(a);
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(15 * 60 * 1000)) { p.Kill(); Assert.Fail("The add-on did not finish within 15 minutes."); }
                var log = File.Exists(Path.Combine(dir, logName)) ? File.ReadAllText(Path.Combine(dir, logName)) : "(no log)";
                Console.WriteLine(string.Join(" ", args) + " -> exit " + p.ExitCode + "\n" + log);
                return (p.ExitCode, log);
            }
        }

        /// <summary>The report sees the change: comparing the file before and after lists exactly this setting.</summary>
        private static void AssertReportShows(string key, Dictionary<string, string> before, Dictionary<string, string> after)
        {
            AccountReading Reading(string name, Dictionary<string, string> s)
            {
                var r = new AccountReading { AccountId = name, AccountName = name };
                foreach (var kv in s) r.Settings[kv.Key] = new SettingValue { Value = kv.Value };
                return r;
            }
            var readings = new List<AccountReading> { Reading("Before", before), Reading("After", after) };
            ClientSettingsFile.FillDefaults(readings);
            var diffs = SettingsCompare.Compare(readings);
            Assert.IsTrue(diffs.Any(d => d.Key == key), "The compare report does not list the changed setting " + key + ".");
        }

        /// <summary>Back to normal: every setting as before (numbers within what the screen can show).</summary>
        private static void AssertSameAsBefore(Dictionary<string, string> before, Dictionary<string, string> now, double tolerance = 0)
        {
            var changed = before.Keys.Union(now.Keys)
                .Where(k => !InGameFix.ValueMatches(Value(now, k), Value(before, k), tolerance))
                .Select(k => k + ": " + Value(before, k) + " -> " + Value(now, k)).ToList();
            Assert.AreEqual(0, changed.Count, "Settings differ from before the test:\n" + string.Join("\n", changed));
        }

        private static void RoundTripInGame(string key, Func<string, string> pickTarget, double tolerance)
        {
            var exe = Need(gameOpen: true);
            var id = SignedInAccount();
            var before = Read(id);
            var original = Value(before, key);
            var target = pickTarget(original);
            try
            {
                var change = Run(exe, "fix-here.log", "--fix-here", key, original, target);
                Assert.AreEqual(0, change.Code, "Changing " + key + " to " + target + " failed:\n" + change.Log);
                var after = Read(id);
                Assert.IsTrue(InGameFix.ValueMatches(Value(after, key), target, tolerance), "The file shows " + Value(after, key) + ", wanted " + target + ".");
                AssertReportShows(key, before, after);
            }
            finally
            {
                // Put it back only when it changed (a stopped change leaves nothing to undo).
                var now = Value(Read(id), key);
                if (!InGameFix.ValueMatches(now, original, tolerance))
                {
                    var back = Run(exe, "fix-here.log", "--fix-here", key, now, original);
                    Assert.AreEqual(0, back.Code, "Putting " + key + " back to " + original + " failed:\n" + back.Log);
                }
                AssertSameAsBefore(before, Read(id), tolerance);
            }
        }

        [TestMethod]
        [Timeout(30 * 60 * 1000)]
        public void Live_ToggleInMenu_IsDetectedThenPutBack() =>
            RoundTripInGame(Toggle, now => now == "On" ? "Off" : "On", 0);

        [TestMethod]
        [Timeout(30 * 60 * 1000)]
        public void Live_SliderInMenu_IsDetectedThenPutBack() =>
            RoundTripInGame(Slider, now =>
            {
                var v = InGameFix.TryNumber(now, out var n) ? n : 0.55;
                return (v > 0.9 ? v - 0.05 : v + 0.05).ToString("0.##", CultureInfo.InvariantCulture);
            }, 0.003); // one pixel of the bar is about 0.2%: the closest the screen can get

        [TestMethod]
        [Timeout(40 * 60 * 1000)]
        public void Live_FullRun_SwitchStartFixCloseThenPutBack()
        {
            var exe = Need(gameOpen: false);
            var id = Environment.GetEnvironmentVariable("EGAS_LIVE_ACCOUNT");
            if (string.IsNullOrWhiteSpace(id)) Assert.Inconclusive("Set EGAS_LIVE_ACCOUNT to a saved account id.");
            var before = Read(id);
            var original = Value(before, Toggle);
            var target = original == "On" ? "Off" : "On";
            try
            {
                var change = Run(exe, "fix-account.log", "--fix-account", id, Toggle, target);
                Assert.AreEqual(0, change.Code, "Full run failed:\n" + change.Log);
                Assert.IsFalse(GameRunning, "Fortnite was left running.");
                var after = Read(id);
                Assert.IsTrue(InGameFix.ValueMatches(Value(after, Toggle), target) || (target == "Off" && Value(after, Toggle) == ClientSettingsFile.GameDefault),
                    "The file shows " + Value(after, Toggle) + ", wanted " + target + ".");
                AssertReportShows(Toggle, before, after);
            }
            finally
            {
                var back = Run(exe, "fix-account.log", "--fix-account", id, Toggle, original);
                Assert.AreEqual(0, back.Code, "Putting it back failed:\n" + back.Log);
                AssertSameAsBefore(before, Read(id));
            }
        }
    }
}
