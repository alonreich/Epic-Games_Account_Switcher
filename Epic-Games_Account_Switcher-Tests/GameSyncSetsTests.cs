using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// "My settings" (2026-12-07): named sets edited in the app without the game, key boxes, what each account must change,
    /// and the key-clash order of FIX IN GAME. Invented names and ids only.
    /// </summary>
    [TestClass]
    public class GameSyncSetsTests
    {
        private const string Jump = "kbd|ESubGame::Athena|Jump";
        private const string Crouch = "kbd|ESubGame::Athena|Crouch";
        private const string Build = "kbd|ESubGame::Athena|Build";

        private static AccountReading Reading(string id, params (string Key, string Value)[] values)
        {
            var r = new AccountReading { AccountId = id, AccountName = "Player-" + id };
            foreach (var (k, v) in values) r.Settings[k] = new SettingValue { Label = k.Split('|').Last(), Value = v };
            return r;
        }

        // ---------- key boxes ----------

        [TestMethod]
        public void KeySlots_ParseAndFormatBothBoxes()
        {
            CollectionAssert.AreEqual(new[] { "W", "Up" }, KeySlots.Parse("W / Up"));
            CollectionAssert.AreEqual(new[] { "W", null }, KeySlots.Parse("W"));
            CollectionAssert.AreEqual(new string[] { null, "X" }, KeySlots.Parse("- / X"));
            CollectionAssert.AreEqual(new string[2], KeySlots.Parse("Not bound"));
            Assert.IsNull(KeySlots.Parse(ClientSettingsFile.GameDefault));
            Assert.AreEqual("- / X", KeySlots.Format(new[] { null, "X" }));
            Assert.AreEqual("Not bound", KeySlots.Format(new string[2]));
            Assert.IsTrue(KeySlots.Same("w / up", "W / Up"));
            Assert.IsFalse(KeySlots.Same("Up / W", "W / Up"), "each box counts on its own");
            Assert.AreEqual("kbd|ESubGame::Athena|", KeySlots.ModePrefix(Jump));
        }

        [TestMethod]
        public void AssignKey_TakesTheKeyOffTheOtherAction()
        {
            var set = new SettingsSet { Values = { [Jump] = "SpaceBar", [Crouch] = "LeftControl / C", [Build] = "Q" } };
            var cleared = SetLogic.AssignKey(set, Jump, 1, "C");
            Assert.AreEqual("SpaceBar / C", set.Values[Jump]);
            Assert.AreEqual("LeftControl", set.Values[Crouch], "a key does one thing: it left Crouch");
            CollectionAssert.AreEqual(new[] { Crouch }, cleared);
            Assert.AreEqual(0, SetLogic.Clashes(set).Count);

            SetLogic.AssignKey(set, Jump, 0, null);
            Assert.AreEqual("- / C", set.Values[Jump], "clearing the first box keeps the second where it is");
            SetLogic.AssignKey(set, Jump, 0, "C");
            Assert.AreEqual("C", set.Values[Jump], "the same key twice on one action stays in the box just set");
        }

        [TestMethod]
        public void KeyNames_WpfKeysBecomeGameKeys()
        {
            Assert.AreEqual("A", KeyNames.FromWpf("A"));
            Assert.AreEqual("Five", KeyNames.FromWpf("D5"));
            Assert.AreEqual("NumPadTwo", KeyNames.FromWpf("NumPad2"));
            Assert.AreEqual("SpaceBar", KeyNames.FromWpf("Space"));
            Assert.AreEqual("LeftControl", KeyNames.FromWpf("LeftCtrl"));
            Assert.AreEqual("F7", KeyNames.FromWpf("F7"));
            Assert.AreEqual("Tilde", KeyNames.FromWpf("Oem3"));
            Assert.IsNull(KeyNames.FromWpf("VolumeUp"), "keys the fixer can't press are refused");
            Assert.AreEqual("5", KeyNames.Display("Five"));
            Assert.AreEqual("Num 2", KeyNames.Display("NumPadTwo"));
            Assert.IsTrue(GameKeys.IsKnown("NumPadTwo"));
        }

        // ---------- sets ----------

        [TestMethod]
        public void Store_CreatesRenamesAssignsAndSaves()
        {
            var dir = Path.Combine(Path.GetTempPath(), "egas_sets_" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(dir, SettingsSetStore.FileName);
                var store = new SettingsSetStore();
                var from = Reading("a1", ("HUDScale", "0.6"), (Jump, "SpaceBar"));
                var main = store.Create("Main", from, DateTime.UtcNow);
                var second = store.Create("Main", from, DateTime.UtcNow);
                Assert.AreEqual("Main 2", second.Name, "names stay unique");
                Assert.AreEqual("0.6", main.Values["HUDScale"]);
                Assert.AreEqual("Player-a1", main.CopiedFrom);
                Assert.IsFalse(store.Rename(second.Id, "main"), "no two sets share a name");
                Assert.IsTrue(store.Rename(second.Id, "Scrims"));
                store.Assign("a1", main.Id);
                store.Assign("a2", second.Id);
                store.SpeedValue = FixSpeed.Faster;
                store.Save(path);

                var back = SettingsSetStore.Load(path);
                Assert.AreEqual(2, back.Sets.Count);
                Assert.AreEqual("Scrims", back.SetFor("A2").Name, "account ids ignore case");
                Assert.AreEqual(FixSpeed.Faster, back.SpeedValue);

                back.Delete(second.Id);
                Assert.IsNull(back.SetFor("a2"), "an account whose set is deleted has no set");
                Assert.AreEqual(main.Id, back.SetFor("a1").Id);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [TestMethod]
        public void Todo_OnlyWhatDiffersAndIsNotLeftAlone()
        {
            var set = new SettingsSet { Values = { ["HUDScale"] = "0.6", ["bAutoPickup"] = "On", ["Music"] = "0.5", [Jump] = "SpaceBar / C" } };
            set.SetLeaveAlone("Music", true);
            var acc = Reading("a1", ("HUDScale", "0.6"), ("bAutoPickup", "Off"), ("Music", "0.9"), (Jump, "spacebar / c"));
            var todo = SetLogic.Todo(set, acc);
            Assert.AreEqual(1, todo.Count, string.Join(", ", todo.Select(t => t.Key)));
            Assert.AreEqual("bAutoPickup", todo[0].Key);
            Assert.AreEqual("Off", todo[0].From);

            var missing = SetLogic.Todo(set, Reading("a2"), k => k != Jump);
            Assert.IsTrue(missing.All(t => t.From == ClientSettingsFile.GameDefault), "missing in the file = game default");
            Assert.IsFalse(missing.Any(t => t.Key == Jump || t.Key == "Music"), "not fixable and left alone are never in the list");
        }

        [TestMethod]
        public void Numbers_TypedAsTheGameShowsThem()
        {
            Assert.AreEqual("0.551", SetLogic.FromShown("55.1%", 100));
            Assert.AreEqual("55.1%", SetLogic.ToShown("0.551", 100));
            Assert.AreEqual("3", SetLogic.FromShown("3", null));
            Assert.IsNull(SetLogic.FromShown("fast", 100));
        }

        [TestMethod]
        public void Catalog_KindsAndViewOnly()
        {
            Assert.AreEqual(SettingKind.Keys, SettingCatalog.Describe(Jump, "Jump", null, "SpaceBar", null, null).Kind);
            Assert.AreEqual("KEYBOARD CONTROLS", SettingCatalog.Describe(Jump, "Jump", null, "SpaceBar", null, null).Tab);
            Assert.AreEqual(SettingKind.ViewOnly, SettingCatalog.Describe("kbd|ESubGame::Invalid|Jump", "Jump", null, "SpaceBar", null, null).Kind, "the all-modes list is not what the screen changes");
            Assert.AreEqual(SettingKind.ViewOnly, SettingCatalog.Describe(Jump + "|2", "Jump #2", null, "SpaceBar", null, null).Kind, "extra binding");
            Assert.AreEqual(SettingKind.ViewOnly, SettingCatalog.Describe(Jump, "Jump", null, "MiddleMouseButton", null, null).Kind, "a mouse button cannot be set by a key press");
            Assert.AreEqual(SettingKind.ViewOnly, SettingCatalog.Describe(Jump, "Jump", null, "SpaceBar / ThumbMouseButton", null, null).Kind, "a mouse button in box 2");
            Assert.AreEqual(SettingKind.Keys, SettingCatalog.Describe(Jump, "Jump", null, "- / SpaceBar", null, null).Kind);
            Assert.AreEqual(SettingKind.ViewOnly, SettingCatalog.Describe("pad|x|Jump", "Jump", null, "A", null, null).Kind);
            Assert.AreEqual(SettingKind.ViewOnly, SettingCatalog.Describe("hud|layout", "Layout", null, "Data (12 bytes)", null, null).Kind);
            Assert.AreEqual(SettingCatalog.VideoTab, SettingCatalog.Describe("video|FrameRateLimit", "Frame rate", null, "144", null, null).Tab);
            Assert.AreEqual(SettingKind.Toggle, SettingCatalog.Describe("bAutoPickup", "Auto pickup", null, ClientSettingsFile.GameDefault, "On", null).Kind, "the kind comes from another account's value");
            var slider = SettingCatalog.Describe("TargetingSlow", "Targeting", null, "0.55", null, null);
            Assert.AreEqual(SettingKind.Number, slider.Kind);
            Assert.AreEqual("Targeting Sensitivity", slider.Label, "the game's own name when known");
            Assert.AreEqual(100.0, slider.Scale);
            Assert.AreEqual(SettingKind.Choice, SettingCatalog.Describe("HitFeedbackMode", "Hit feedback", null, "Hit And Icon", null, null).Kind);
            Assert.IsTrue(SettingCatalog.Matches("targ sens", "Targeting Sensitivity", "Mouse"));
            Assert.IsFalse(SettingCatalog.Matches("jump", "Targeting Sensitivity"));
        }

        [TestMethod]
        public void Speed_OnlyTheWaitsChange()
        {
            Assert.IsTrue(FixSpeeds.Factor(FixSpeed.Safer) > FixSpeeds.Factor(FixSpeed.Normal));
            Assert.IsTrue(FixSpeeds.Factor(FixSpeed.Faster) < FixSpeeds.Factor(FixSpeed.Normal));
            Assert.AreEqual(1.0, FixSpeeds.Factor(FixSpeed.Normal));
            Assert.AreEqual(FixSpeed.Normal, FixSpeeds.Parse("nonsense"));
        }

        [TestMethod]
        public void VideoSettings_ReadForInformationOnly()
        {
            var path = Path.Combine(Path.GetTempPath(), "egas_gus_" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                File.WriteAllLines(path, new[] { "[/Script/FortniteGame.FortGameUserSettings]", "ResolutionSizeX=1920", "FullscreenMode=1", "bUseVSync=False", "[ScalabilityGroups]", "sg.ShadowQuality=0" });
                var video = VideoSettings.Read(path).ToDictionary(v => v.Key);
                Assert.AreEqual("1920", video["video|ResolutionSizeX"].Value);
                Assert.AreEqual("Windowed Fullscreen", video["video|FullscreenMode"].Value);
                Assert.AreEqual("Off", video["video|bUseVSync"].Value);
                Assert.AreEqual("Low", video["video|sg.ShadowQuality"].Value);
                Assert.AreEqual(0, VideoSettings.Read(path + ".missing").Count);
            }
            finally { try { File.Delete(path); } catch { } }
        }

        // ---------- the fix plan: keys ----------

        private static TodoItem Item(string key, string from, string to) => new TodoItem { Key = key, Label = key.Split('|').Last(), From = from, To = to };

        [TestMethod]
        public void Plan_KeyTakenFromAnotherActionIsClearedThereFirst()
        {
            // The set moved C from Crouch to Jump: Crouch gives it up, so Crouch is cleared before Jump gets it.
            var acc = Reading("a1", (Jump, "SpaceBar"), (Crouch, "LeftControl / C"));
            var skipped = new List<FixResult>();
            var steps = InGameFix.Plan(new[] { Item(Jump, "SpaceBar", "SpaceBar / C"), Item(Crouch, "LeftControl / C", "LeftControl") }, acc, null, skipped);
            Assert.AreEqual(0, skipped.Count, string.Join("; ", skipped.Select(s => s.Detail)));
            var crouch = steps.Single(s => s.Key == Crouch);
            Assert.IsTrue(crouch.ClearFirst, "the action giving up the key is cleared first");
            CollectionAssert.AreEqual(new[] { "LeftControl", null }, crouch.Keys, "then its remaining key is set again");
            var jump = steps.Single(s => s.Key == Jump);
            Assert.IsFalse(jump.ClearFirst);
            CollectionAssert.AreEqual(new[] { null, "C" }, jump.Keys, "only the box that changes is pressed");
        }

        [TestMethod]
        public void Plan_AKeyAnotherActionKeepsIsShared()
        {
            // The game's own defaults share keys between contexts (Reload and a build rotate both on R).
            var acc = Reading("a1", (Jump, "SpaceBar"), (Build, "Q"));
            var skipped = new List<FixResult>();
            var steps = InGameFix.Plan(new[] { Item(Jump, "SpaceBar", "SpaceBar / Q") }, acc, null, skipped);
            Assert.AreEqual(0, skipped.Count);
            CollectionAssert.AreEqual(new[] { null, "Q" }, steps.Single().Keys);
            Assert.IsFalse(steps.Single().ClearFirst);
        }

        [TestMethod]
        public void Plan_RemovingAKeyClearsTheActionAndSetsWhatStays()
        {
            var acc = Reading("a1", (Jump, "SpaceBar / C"));
            var steps = InGameFix.Plan(new[] { Item(Jump, "SpaceBar / C", "SpaceBar") }, acc, null, new List<FixResult>());
            Assert.IsTrue(steps.Single().ClearFirst);
            CollectionAssert.AreEqual(new[] { "SpaceBar", null }, steps.Single().Keys);

            var none = InGameFix.Plan(new[] { Item(Jump, "SpaceBar / C", "Not bound") }, acc, null, new List<FixResult>()).Single();
            Assert.IsTrue(none.ClearFirst);
            Assert.IsTrue(none.Keys.All(k => k == null), "not bound: only the clear");
        }

        [TestMethod]
        public void Plan_SwappedKeysAreBothClearedFirst()
        {
            var acc = Reading("a1", (Jump, "SpaceBar"), (Crouch, "C"));
            var steps = InGameFix.Plan(new[] { Item(Jump, "SpaceBar", "C"), Item(Crouch, "C", "SpaceBar") }, acc, null, new List<FixResult>());
            Assert.AreEqual(2, steps.Count);
            Assert.IsTrue(steps.All(s => s.ClearFirst), "a swap frees both keys before either is pressed");
        }
    }
}
