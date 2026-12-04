using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>Game settings compare (#10): parsing what PaddleOCR read, merging readings and comparing accounts.</summary>
    [TestClass]
    public class GameSyncTests
    {
        private static OcrBox B(string text, double x, double y, float score = 0.99f, double w = 0, double h = 28)
            => new OcrBox(text, x, y, w > 0 ? w : Math.Max(12, text.Length * 14), h, score);

        /// <summary>Real PaddleOCR (PP-OCRv5) output for a 1080p Video-tab-like screen, noise included.</summary>
        private static List<OcrBox> VideoScreen(string windowMode = "Windowed Fullscreen", string preset = "Epic") => new List<OcrBox>
        {
            B("DISPLAY", 381, 168, 0.96f),
            B("WINDOW MODE", 429, 234, 1.00f), B("<", 1014, 235, 0.97f), B("2", 1358, 235, 0.26f), B(windowMode, 1185, 235, 0.98f),
            B("RESOLUTION", 413, 294, 1.00f), B("<", 1014, 294, 0.96f), B("1920x1080 16:9", 1143, 294, 1.00f), B(">", 1270, 295, 0.51f),
            B("VSYNC", 370, 354, 1.00f), B("Off", 1064, 354, 1.00f), B("<", 1014, 355, 0.99f), B(">", 1106, 355, 0.95f),
            B("FRAME RATE LIMIT", 453, 414, 1.00f), B("<", 1013, 414, 0.80f), B("240 FPS", 1096, 414, 1.00f), B("", 1169, 415, float.NaN),
            B("RENDERING MODE", 451, 474, 0.98f), B(": DirectX 12 >", 1117, 474, 0.95f), B("<", 1014, 475, 0.99f),
            B("GRAPHICS QUALITY", 477, 578, 1.00f),
            B("QUALITY PRESETS", 451, 644, 1.00f), B("<", 1016, 644, 0.94f), B(">", 1122, 645, 0.98f), B(preset, 1071, 645, 1.00f),
        };

        [TestMethod]
        public void Parser_ReadsEveryRowWithSectionsAndDropsNoise()
        {
            var rows = VideoTabParser.Parse(VideoScreen());
            var map = rows.ToDictionary(r => r.Label, r => r);
            CollectionAssert.AreEqual(new[] { "WINDOW MODE", "RESOLUTION", "VSYNC", "FRAME RATE LIMIT", "RENDERING MODE", "QUALITY PRESETS" }, rows.Select(r => r.Label).ToArray());
            Assert.AreEqual("Windowed Fullscreen", map["WINDOW MODE"].Value, "Low-score '2' and the arrows are dropped.");
            Assert.AreEqual("1920x1080 16:9", map["RESOLUTION"].Value);
            Assert.AreEqual("DirectX 12", map["RENDERING MODE"].Value, "': DirectX 12 >' is cleaned.");
            Assert.AreEqual("DISPLAY", map["VSYNC"].Section);
            Assert.AreEqual("GRAPHICS QUALITY", map["QUALITY PRESETS"].Section);
            Assert.IsTrue(map["VSYNC"].ValueLeft > 1000 && map["VSYNC"].ValueRight > map["VSYNC"].ValueLeft, "Value position is kept for the arrow.");
        }

        [TestMethod]
        public void Parser_DropsArrowsMisreadAsLetters()
        {
            // Real PP-OCRv5 misread seen in the self-test: the ">" after the value came back as "V".
            Assert.AreEqual("1920x1080 16:9", VideoTabParser.TrimArrowLookalikes("1920x1080 16:9 V"));
            Assert.AreEqual("Epic", VideoTabParser.TrimArrowLookalikes("( Epic )"));
            Assert.AreEqual("V", VideoTabParser.TrimArrowLookalikes("V"), "A value that is only one letter stays.");
            Assert.AreEqual("DirectX 12", VideoTabParser.TrimArrowLookalikes("DirectX 12"));
            var screen = VideoScreen();
            screen.Add(B("V", 1290, 295, 0.9f));
            Assert.AreEqual("1920x1080 16:9", VideoTabParser.Parse(screen).Single(r => r.Label == "RESOLUTION").Value);
        }

        [TestMethod]
        public void Parser_IgnoresOtherScreens()
        {
            // Audio tab / lobby: no Video labels -> nothing is read.
            var audio = new List<OcrBox> { B("SOUND", 380, 170), B("MUSIC VOLUME", 430, 234), B("50", 1100, 234), B("VOICE CHAT", 420, 294), B("On", 1100, 294) };
            Assert.IsFalse(VideoTabParser.IsVideoTab(audio));
            Assert.AreEqual(0, VideoTabParser.Parse(audio).Count);
            Assert.AreEqual(0, VideoTabParser.Parse(null).Count);
            // Only two Video labels visible: not sure enough.
            Assert.IsFalse(VideoTabParser.IsVideoTab(new[] { B("VSYNC", 370, 354), B("RESOLUTION", 413, 294) }));
        }

        [TestMethod]
        public void Parser_RequiresUpperCaseLabels()
        {
            var screen = VideoScreen();
            screen.Add(B("Press Esc to close", 400, 900));
            screen.Add(B("Back", 1500, 900));
            Assert.IsFalse(VideoTabParser.Parse(screen).Any(r => r.Label.Contains("ESC")), "Hint text is not a setting.");
        }

        [TestMethod]
        public void Merge_KeepsRowsFromOtherScrollPositions()
        {
            var acc = new AccountReading { AccountId = "a" };
            var t0 = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
            acc.Merge(VideoTabParser.Parse(VideoScreen()), VideoTabParser.Menu, t0);
            acc.Merge(new[] { new SettingRow { Section = "DISPLAY", Label = "VSYNC", Value = "On" }, new SettingRow { Section = "GRAPHICS QUALITY", Label = "SHADOWS", Value = "Off" } }, VideoTabParser.Menu, t0.AddMinutes(1));
            Assert.AreEqual(7, acc.Settings.Count);
            Assert.AreEqual("On", acc.Settings[SettingKey.Of("DISPLAY", "VSYNC")].Value, "Only the latest value is kept.");
            Assert.AreEqual(t0.AddMinutes(1), acc.UpdatedUtc);
        }

        private static AccountReading Read(string id, params (string label, string value)[] rows)
        {
            var acc = new AccountReading { AccountId = id, AccountName = "Name-" + id };
            acc.Merge(rows.Select(r => new SettingRow { Section = "DISPLAY", Label = r.label, Value = r.value }), VideoTabParser.Menu, DateTime.UtcNow);
            return acc;
        }

        [TestMethod]
        public void Compare_ShowsOnlyDifferencesWithMajority()
        {
            var diffs = SettingsCompare.Compare(new[]
            {
                Read("a", ("VSYNC", "Off"), ("WINDOW MODE", "Fullscreen")),
                Read("b", ("VSYNC", "Off"), ("WINDOW MODE", "Fullscreen")),
                Read("c", ("VSYNC", "off "), ("WINDOW MODE", "Windowed")),
            });
            Assert.AreEqual(1, diffs.Count, "VSYNC differs only in case/spacing: same value.");
            var d = diffs[0];
            Assert.AreEqual("WINDOW MODE", d.Label);
            Assert.AreEqual("Fullscreen", d.Majority);
            Assert.AreEqual(2, d.MajorityCount);
            Assert.AreEqual(3, d.ReadCount);
            CollectionAssert.AreEqual(new[] { "c" }, d.Outliers.Select(o => o.AccountId).ToArray());
        }

        [TestMethod]
        public void Compare_TieHasNoMajority_TwoAccountStarterTest()
        {
            // Starter test is two accounts: any difference is a tie.
            var diffs = SettingsCompare.Compare(new[] { Read("playerA", ("WINDOW MODE", "Fullscreen")), Read("playerB", ("WINDOW MODE", "Windowed Fullscreen")) });
            Assert.AreEqual(1, diffs.Count);
            Assert.IsFalse(diffs[0].HasMajority);
            Assert.AreEqual(2, diffs[0].Outliers.Count);
            Assert.AreEqual(2, diffs[0].DistinctValues.Count);
        }

        [TestMethod]
        public void Compare_NotReadIsReported()
        {
            var diffs = SettingsCompare.Compare(new[] { Read("a", ("VSYNC", "Off"), ("SHADOWS", "Off")), Read("b", ("VSYNC", "Off")) });
            var d = diffs.Single();
            Assert.AreEqual("SHADOWS", d.Label);
            Assert.IsFalse(d.Outliers.Single().IsRead, "b has not been read for SHADOWS.");
            Assert.AreEqual("Off", d.Majority);
        }

        [TestMethod]
        public void Compare_NeedsTwoAccounts()
        {
            Assert.AreEqual(0, SettingsCompare.Compare(new[] { Read("a", ("VSYNC", "Off")) }).Count);
            Assert.AreEqual(0, SettingsCompare.Compare(null).Count);
            Assert.AreEqual(0, SettingsCompare.Compare(new[] { Read("a", ("VSYNC", "Off")), new AccountReading { AccountId = "empty" } }).Count, "An account with nothing read is not compared.");
        }

        [TestMethod]
        public void Todo_UsesMajorityOrPickedTargetAndTicksWhenReadBack()
        {
            var a = Read("a", ("VSYNC", "Off"), ("WINDOW MODE", "Fullscreen"));
            var b = Read("b", ("VSYNC", "Off"), ("WINDOW MODE", "Fullscreen"));
            var c = Read("c", ("VSYNC", "On"), ("WINDOW MODE", "Windowed"));
            var diffs = SettingsCompare.Compare(new[] { a, b, c });

            var todo = SettingsCompare.BuildTodo(diffs, null, null, c);
            Assert.AreEqual(2, todo.Count);
            var wm = todo.Single(t => t.Label == "WINDOW MODE");
            Assert.AreEqual("Windowed", wm.From);
            Assert.AreEqual("Fullscreen", wm.To);
            Assert.AreEqual(0, SettingsCompare.BuildTodo(diffs, null, null, a).Count, "a already matches.");

            var onlyVsync = SettingsCompare.BuildTodo(diffs, new HashSet<string> { SettingKey.Of("DISPLAY", "VSYNC") }, null, c);
            Assert.AreEqual("VSYNC", onlyVsync.Single().Label, "Only checked rows.");

            SettingsCompare.UpdateTodo(todo, new[] { new SettingRow { Section = "DISPLAY", Label = "WINDOW MODE", Value = "fullscreen" } });
            Assert.IsTrue(wm.Done);
            Assert.IsFalse(todo.Single(t => t.Label == "VSYNC").Done);
        }

        [TestMethod]
        public void Todo_NoMajorityNeedsAPickedTarget()
        {
            var x = Read("x", ("WINDOW MODE", "Fullscreen"));
            var y = Read("y", ("WINDOW MODE", "Windowed"));
            var diffs = SettingsCompare.Compare(new[] { x, y });
            Assert.AreEqual(0, SettingsCompare.BuildTodo(diffs, null, null, y).Count, "No target yet.");
            var picked = new Dictionary<string, string> { [SettingKey.Of("DISPLAY", "WINDOW MODE")] = "Fullscreen" };
            Assert.AreEqual("Fullscreen", SettingsCompare.BuildTodo(diffs, null, picked, y).Single().To);
            Assert.AreEqual(0, SettingsCompare.BuildTodo(diffs, null, picked, x).Count);
        }

        [TestMethod]
        public void Store_RecordsMergesAndSurvivesReload()
        {
            var dir = Path.Combine(Path.GetTempPath(), "egas_gamesync_" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new ReadingStore(dir);
                Assert.AreEqual(0, store.Load().Count);
                store.Record("A1", "player-a", VideoTabParser.Parse(VideoScreen()), DateTime.UtcNow);
                store.Record("a1", "player-a", new[] { new SettingRow { Section = "GRAPHICS QUALITY", Label = "SHADOWS", Value = "Off" } }, DateTime.UtcNow);
                store.Record("B2", "player-b", VideoTabParser.Parse(VideoScreen("Fullscreen")), DateTime.UtcNow);

                var loaded = new ReadingStore(dir).Load();
                Assert.AreEqual(2, loaded.Count, "Account ids match case-insensitively.");
                Assert.AreEqual(7, loaded.Single(a => a.AccountName == "player-a").Settings.Count);
                var diff = SettingsCompare.Compare(loaded);
                CollectionAssert.AreEquivalent(new[] { "WINDOW MODE", "SHADOWS" }, diff.Select(d => d.Label).ToArray());

                Assert.AreEqual(1, store.Forget("b2").Count);
                File.WriteAllText(store.FilePath, "{ not json");
                Assert.AreEqual(0, store.Load().Count, "A damaged file reads as empty instead of crashing.");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }
    }
}
