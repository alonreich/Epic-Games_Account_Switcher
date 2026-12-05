using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// Game settings compare (#10), the run helpers of the add-on window: "make all like", ignored settings, the record of
    /// a cut-off run, undo of the last fix, the safety timer, stale readings and progress.
    /// </summary>
    [TestClass]
    public class GameSyncRunTests
    {
        private string _root;

        [TestInitialize]
        public void Setup()
        {
            _root = Path.Combine(Path.GetTempPath(), "egas_gsrun_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private static AccountReading Read(string id, params (string label, string value)[] rows)
        {
            var acc = new AccountReading { AccountId = id, AccountName = "Name-" + id };
            acc.Merge(rows.Select(r => new SettingRow { Section = "DISPLAY", Label = r.label, Value = r.value }), VideoTabParser.Menu, DateTime.UtcNow);
            return acc;
        }

        private static readonly string WindowMode = SettingKey.Of("DISPLAY", "WINDOW MODE");

        [TestMethod]
        public void Target_PickedBeatsLikeAccountBeatsMostCommon()
        {
            var diffs = SettingsCompare.Compare(new[] { Read("a", ("WINDOW MODE", "Fullscreen")), Read("b", ("WINDOW MODE", "Fullscreen")), Read("c", ("WINDOW MODE", "Windowed")) });
            var d = diffs.Single();
            Assert.AreEqual("Fullscreen", SettingsCompare.TargetOf(d, null, null), "Most common value by default.");
            Assert.AreEqual("Fullscreen", SettingsCompare.TargetOf(d, "", null), "An empty pick means automatic.");
            Assert.AreEqual("Windowed", SettingsCompare.TargetOf(d, null, "c"), "Make all like c.");
            Assert.AreEqual("Windowed", SettingsCompare.TargetOf(d, null, "C"), "Account ids match in any case.");
            Assert.AreEqual("Borderless", SettingsCompare.TargetOf(d, "Borderless", "c"), "A value picked on the row always wins.");
        }

        [TestMethod]
        public void Target_LikeAnAccountThatHasNoValueNeedsAPick()
        {
            var diffs = SettingsCompare.Compare(new[] { Read("a", ("VSYNC", "Off"), ("SHADOWS", "Off")), Read("b", ("VSYNC", "Off")), Read("c", ("VSYNC", "Off"), ("SHADOWS", "Off")) });
            var shadows = diffs.Single();
            Assert.IsNull(SettingsCompare.TargetOf(shadows, null, "b"), "b has not been read for SHADOWS: nothing to aim at.");
            Assert.AreEqual("Off", SettingsCompare.TargetOf(shadows, null, "a"));
            Assert.IsNull(SettingsCompare.TargetOf(null, null, null));
        }

        [TestMethod]
        public void ToChange_ListsAccountsThatDifferAndAccountsNotRead()
        {
            var diffs = SettingsCompare.Compare(new[] { Read("a", ("VSYNC", "Off"), ("SHADOWS", "Off")), Read("b", ("VSYNC", "Off")), Read("c", ("VSYNC", "Off"), ("SHADOWS", "on ")) });
            var d = diffs.Single();
            CollectionAssert.AreEquivalent(new[] { "b", "c" }, SettingsCompare.ToChange(d, "Off").Select(v => v.AccountId).ToArray());
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, SettingsCompare.ToChange(d, "ON").Select(v => v.AccountId).ToArray(), "Case and spacing do not count.");
            Assert.AreEqual(3, SettingsCompare.ToChange(d, null).Count, "No target: every account is listed.");
        }

        [TestMethod]
        public void Todo_WithoutMajorityFallbackUsesOnlyTheGivenTargets()
        {
            var a = Read("a", ("WINDOW MODE", "Fullscreen"));
            var b = Read("b", ("WINDOW MODE", "Fullscreen"));
            var c = Read("c", ("WINDOW MODE", "Windowed"));
            var diffs = SettingsCompare.Compare(new[] { a, b, c });
            Assert.AreEqual(1, SettingsCompare.BuildTodo(diffs, null, null, c).Count, "Old behaviour: the majority is the target.");
            Assert.AreEqual(0, SettingsCompare.BuildTodo(diffs, null, null, c, false).Count, "No target given: nothing to do.");
            var like = new Dictionary<string, string> { [WindowMode] = "Windowed" };
            Assert.AreEqual("Windowed", SettingsCompare.BuildTodo(diffs, null, like, a, false).Single().To, "Make all like c.");
            Assert.AreEqual(0, SettingsCompare.BuildTodo(diffs, null, like, c, false).Count, "c already has it.");
        }

        [TestMethod]
        public void ChangeLine_WritesTheChangeOutPerGroupOfAccounts()
        {
            var diffs = SettingsCompare.Compare(new[] { Read("a", ("WINDOW MODE", "Fullscreen")), Read("b", ("WINDOW MODE", "Fullscreen")), Read("c", ("WINDOW MODE", "Windowed")) });
            var d = diffs.Single();
            Assert.AreEqual("Name-c: Windowed → Fullscreen", SettingsCompare.ChangeLine(d, "Fullscreen"), "Accounts already right are not listed.");
            Assert.AreEqual("Name-a, Name-b: Fullscreen → Windowed", SettingsCompare.ChangeLine(d, SettingsCompare.TargetOf(d, null, "c")), "Make all like c.");
            Assert.AreEqual("Name-c: WINDOWED → FULLSCREEN", SettingsCompare.ChangeLine(d, "Fullscreen", v => v.ToUpperInvariant()), "Values as the game shows them.");
        }

        [TestMethod]
        public void ChangeLine_WithoutATargetShowsEachAccountsValue()
        {
            var diffs = SettingsCompare.Compare(new[] { Read("x", ("VSYNC", "On"), ("WINDOW MODE", "Fullscreen")), Read("y", ("VSYNC", "On")) });
            var d = diffs.Single();
            Assert.AreEqual("Name-x: Fullscreen · Name-y: not read", SettingsCompare.ChangeLine(d, null));
            Assert.AreEqual("Name-y: not read → Fullscreen", SettingsCompare.ChangeLine(d, "Fullscreen"), "An account not read is changed too.");
            Assert.AreEqual("", SettingsCompare.ChangeLine(null, "x"));
        }

        [TestMethod]
        public void IgnoredSettings_SurviveReload()
        {
            var path = Path.Combine(_root, "ignored.json");
            var ignored = IgnoredSettings.Load(path);
            Assert.AreEqual(0, ignored.Keys.Count, "No file yet: nothing ignored.");
            ignored.Set(WindowMode, true);
            ignored.Set(WindowMode, true);
            ignored.Set("other", true);
            ignored.Save(path);
            var again = IgnoredSettings.Load(path);
            Assert.IsTrue(again.Contains(WindowMode));
            Assert.AreEqual(2, again.Keys.Count, "Ignoring twice keeps one entry.");
            again.Set(WindowMode, false);
            Assert.IsFalse(again.Contains(WindowMode), "SHOW AGAIN removes it.");
        }

        [TestMethod]
        public void RunState_IsWrittenDuringARunAndRemovedAfter()
        {
            var path = Path.Combine(_root, "run.json");
            Assert.IsNull(RunState.Load(path));
            new RunState { StartedUtc = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), Kind = "Fix", OriginalAccountId = "acc-1", OriginalAccountName = "Main" }.Save(path);
            var state = RunState.Load(path);
            Assert.AreEqual("acc-1", state.OriginalAccountId);
            Assert.AreEqual("Main", state.OriginalAccountName);
            Assert.AreEqual("Fix", state.Kind);
            RunState.Clear(path);
            Assert.IsFalse(File.Exists(path));
            Assert.IsNull(RunState.Load(path));
        }

        [TestMethod]
        public void RecordFiles_UnreadableFileIsTreatedAsEmpty()
        {
            var path = Path.Combine(_root, "run.json");
            File.WriteAllText(path, "{ not json");
            Assert.IsNull(RunState.Load(path), "A broken record never stops the window from opening.");
            Assert.IsTrue(Directory.GetFiles(_root, "run.json.unreadable_*").Length == 1, "The broken file is kept aside.");
        }

        private static FixResult Result(string account, string key, FixOutcome outcome, string from, string to)
            => new FixResult { AccountId = account, AccountName = "Name-" + account, Key = key, Label = key, Outcome = outcome, From = from, To = to };

        [TestMethod]
        public void LastFix_KeepsOnlyChangesThatWereMadeAndChecked()
        {
            var fix = LastFix.From(new[]
            {
                Result("a", WindowMode, FixOutcome.Fixed, "Windowed", "Fullscreen"),
                Result("a", "k2", FixOutcome.AlreadyRight, "On", "On"),
                Result("b", WindowMode, FixOutcome.Undone, "Windowed", "Fullscreen"),
                Result("b", "k3", FixOutcome.Fixed, null, "Off"),
                Result("c", "k4", FixOutcome.Fixed, "Low", "High"),
            }, new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc));
            Assert.AreEqual(2, fix.Count);
            CollectionAssert.AreEquivalent(new[] { "a", "c" }, fix.Accounts.Select(x => x.AccountId).ToArray());
            var item = fix.Accounts.Single(x => x.AccountId == "a").Items.Single();
            Assert.AreEqual("Windowed", item.From);
            Assert.AreEqual("Fullscreen", item.To);

            var path = Path.Combine(_root, "last.json");
            fix.Save(path);
            Assert.AreEqual(2, LastFix.Load(path).Count, "Survives a restart.");
            LastFix.Clear(path);
            Assert.IsNull(LastFix.Load(path));
        }

        [TestMethod]
        public void Undo_PutsBackOnlySettingsNotChangedSince()
        {
            var record = new LastFixAccount
            {
                AccountId = "a",
                Items = new List<TodoItem>
                {
                    new TodoItem { Key = SettingKey.Of("DISPLAY", "WINDOW MODE"), Label = "WINDOW MODE", From = "Windowed", To = "Fullscreen" },
                    new TodoItem { Key = SettingKey.Of("DISPLAY", "VSYNC"), Label = "VSYNC", From = "On", To = "Off" },
                    new TodoItem { Key = SettingKey.Of("DISPLAY", "SHADOWS"), Label = "SHADOWS", From = "Off", To = ClientSettingsFile.GameDefault },
                }
            };
            var now = Read("a", ("WINDOW MODE", "fullscreen"), ("VSYNC", "On"));
            var todo = LastFix.UndoTodo(record, now);
            Assert.AreEqual(2, todo.Count, "VSYNC was changed again since the fix: left alone.");
            var wm = todo.Single(t => t.Label == "WINDOW MODE");
            Assert.AreEqual("fullscreen", wm.From);
            Assert.AreEqual("Windowed", wm.To);
            Assert.AreEqual("Off", todo.Single(t => t.Label == "SHADOWS").To, "A setting missing from the file is at the game default.");
            Assert.AreEqual(0, LastFix.UndoTodo(null, now).Count);
        }

        [TestMethod]
        public void SafetyTimer_IsFifteenMinutesPerAccountPlusFiveAndGrowsWithChanges()
        {
            Assert.AreEqual(TimeSpan.FromMinutes(20), SafetyTimer.Budget(1));
            Assert.AreEqual(TimeSpan.FromMinutes(50), SafetyTimer.Budget(3));
            Assert.AreEqual(TimeSpan.FromMinutes(20), SafetyTimer.Budget(0), "Never less than one account.");
            Assert.AreEqual(TimeSpan.FromMinutes(25), SafetyTimer.Budget(1, 10), "A big fix gets 30 seconds per change on top.");
            Assert.AreEqual(SafetyTimer.Budget(2), SafetyTimer.Budget(2, -3), "Never less than the base.");
        }

        [TestMethod]
        public void Freshness_SaysHowOldAReadingIs()
        {
            var now = DateTime.UtcNow;
            Assert.IsFalse(Freshness.IsStale(now.AddDays(-2), now));
            Assert.IsTrue(Freshness.IsStale(now.AddDays(-3).AddMinutes(-1), now));
            Assert.AreEqual("today", Freshness.Age(now, now));
            Assert.AreEqual("yesterday", Freshness.Age(now.AddDays(-1), now));
            Assert.AreEqual("5 days ago", Freshness.Age(now.AddDays(-5), now));
        }

        [TestMethod]
        public void Progress_NeverGoesBackAndReaches100OnlyAtTheEnd()
        {
            var seen = new List<RunProgress>();
            var t = new ProgressTracker(2, seen.Add);
            t.BeginAccount(0, "Main");
            t.Report("starting", 0.5);
            Assert.AreEqual(0.25, seen.Last().Fraction, 1e-9);
            Assert.AreEqual("Main (1 of 2): starting", seen.Last().Line);
            t.Report("still starting", 0.1);
            Assert.AreEqual(0.25, seen.Last().Fraction, 1e-9, "A lower step inside the account never lowers the bar.");
            t.BeginAccount(1, "Alt");
            t.Report("done", 1.0);
            Assert.AreEqual(0.97, seen.Last().Fraction, 1e-9, "100% waits for switching back.");
            t.Finishing("Switching back…");
            Assert.IsTrue(seen.Last().Fraction >= 0.98);
            Assert.AreEqual("Switching back…", seen.Last().Line, "No account name while finishing.");
            for (int i = 1; i < seen.Count; i++) Assert.IsTrue(seen[i].Fraction >= seen[i - 1].Fraction, "Monotonic.");
        }
    }
}
