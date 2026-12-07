using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// Fixing in the game (#10): turning approved report items into steps, matching row labels read by OCR, and the
    /// settings navigator driven against a simulated Fortnite settings screen (lobby, menu, tabs, rows, arrows, slider,
    /// key boxes, APPLY). No game needed.
    /// </summary>
    [TestClass]
    public class GameSyncFixTests
    {
        // ---------- planning ----------

        private static AccountReading Reading(params (string Key, string Value)[] values)
        {
            var r = new AccountReading { AccountId = "a1", AccountName = "Player" };
            foreach (var v in values) r.Settings[v.Key] = new SettingValue { Value = v.Value };
            return r;
        }

        private static TodoItem Todo(string key, string from, string to, string label = null) => new TodoItem { Key = key, From = from, To = to, Label = label ?? key };

        [TestMethod]
        public void Plan_TurnsReportItemsIntoScreenSteps()
        {
            var skipped = new List<FixResult>();
            var steps = InGameFix.Plan(new[]
            {
                Todo("bInvertedPitchForFightersMouse", "Off", "On"),
                Todo("MouseSensitivityX", "0.0025", "0.0058"),
                Todo("SomeChoice", "Low", "High"),
                Todo("bShowSomething", "On", ClientSettingsFile.GameDefault),
                Todo("kbd|ESubGame::Athena|MoveForward", "W", "W / Up"),
                Todo("kbd|ESubGame::Athena|MoveForward|rev", "S", "Down"),
            }, Reading(), new LearnedMap(), skipped);

            Assert.AreEqual(0, skipped.Count, string.Join("; ", skipped.Select(s => s.Key + ": " + s.Detail)));
            var toggle = steps.Single(s => s.Key == "bInvertedPitchForFightersMouse");
            Assert.AreEqual(FixKind.Toggle, toggle.Kind);
            Assert.AreEqual("MOUSE AND KEYBOARD", toggle.Tab);
            Assert.AreEqual("Invert Fighter Mouse Controls", toggle.RowLabel);
            Assert.IsTrue(toggle.Confirmed);

            var sens = steps.Single(s => s.Key == "MouseSensitivityX");
            Assert.AreEqual(FixKind.Number, sens.Kind);
            Assert.AreEqual(0.0058, sens.TargetNumber);
            Assert.AreEqual(0.0025, sens.CurrentNumber);
            Assert.AreEqual(400, InGameFix.ScaleFor("MouseSensitivityX", new LearnedMap()));

            Assert.AreEqual(FixKind.Choice, steps.Single(s => s.Key == "SomeChoice").Kind);
            Assert.AreEqual("Off", steps.Single(s => s.Key == "bShowSomething").TargetText, "The game stores only changed values, so a stored On means the default is Off.");

            var fwd = steps.Single(s => s.Key == "kbd|ESubGame::Athena|MoveForward");
            Assert.AreEqual(FixKind.Key, fwd.Kind);
            CollectionAssert.AreEqual(new string[] { null, "Up" }, fwd.Keys, "Slot 1 already has W: only slot 2 changes.");
            Assert.AreEqual("KEYBOARD CONTROLS", fwd.Tab);
            Assert.AreEqual("Move Backward", steps.Single(s => s.Key.EndsWith("|rev")).RowLabel);
        }

        [TestMethod]
        public void Plan_SkipsWhatClickingCannotDoAndSaysWhy()
        {
            var skipped = new List<FixResult>();
            var steps = InGameFix.Plan(new[]
            {
                Todo("pad|ESubGame::Athena|Jump", "A", "B"),
                Todo("part|JamSettingsPartition.bX", "On", "Off"),
                Todo("hud|layout", "Custom (abc123)", ClientSettingsFile.GameDefault),
                Todo("SomeNumber", "0.5", ClientSettingsFile.GameDefault),
                Todo("kbd|ESubGame::Athena|Fire", "LeftMouseButton", "F"),
                Todo("kbd|ESubGame::Athena|Jump", "SpaceBar", "LeftMouseButton"),
                Todo("kbd|ESubGame::Athena|Crouch", "LeftControl / C", "LeftControl"),
                Todo("kbd|ESubGame::Invalid|Crouch", "C", "X"),
            }, Reading(), new LearnedMap(), skipped);

            Assert.AreEqual(2, steps.Count, "Fire (keyboard key F into slot 1) and Crouch (remove C: clear, then set what stays).");
            Assert.AreEqual("kbd|ESubGame::Athena|Fire", steps[0].Key);
            Assert.IsTrue(steps[1].ClearFirst, "removing a key clears the action first (2026-12-07)");
            Assert.AreEqual(6, skipped.Count);
            Assert.IsTrue(skipped.All(s => s.Outcome == FixOutcome.Skipped && !string.IsNullOrWhiteSpace(s.Detail)));
        }

        [TestMethod]
        public void Plan_UsesWhatWasLearned()
        {
            var learned = new LearnedMap();
            learned.Rows["bAutoSomething"] = new LearnedRow { Tab = "GAME", Row = "Auto Something", Scale = 50 };
            learned.Defaults["SomeNumber"] = "0.25";
            var steps = InGameFix.Plan(new[] { Todo("bAutoSomething", "Off", "On"), Todo("SomeNumber", "0.5", ClientSettingsFile.GameDefault) }, Reading(), learned, new List<FixResult>());
            Assert.AreEqual("Auto Something", steps[0].RowLabel);
            Assert.IsTrue(steps[0].Confirmed);
            Assert.AreEqual(50, InGameFix.ScaleFor("bAutoSomething", learned));
            Assert.AreEqual(0.25, steps[1].TargetNumber);
        }

        [TestMethod]
        public void Report_ShowsTheGamesOwnNamesAndValues()
        {
            var learned = new LearnedMap();
            Assert.AreEqual("Invert Fighter Mouse Controls", InGameFix.GameRow("bInvertedPitchForFightersMouse", learned)?.Row);
            Assert.AreEqual("MOUSE AND KEYBOARD", InGameFix.GameRow("MouseSensitivityX", learned)?.Tab);
            Assert.IsNull(InGameFix.GameRow("bSomethingUnknown", learned));
            Assert.AreEqual("1.0%", InGameFix.ShownInGame("MouseSensitivityX", "0.0025", learned));
            Assert.AreEqual("2.3%", InGameFix.ShownInGame("MouseSensitivityY", "0.0058", learned));
            Assert.AreEqual("55.0%", InGameFix.ShownInGame("TargetingSlow", "0.55", learned));
            Assert.IsNull(InGameFix.ShownInGame("bSomethingUnknown", "0.5", learned));
            Assert.IsNull(InGameFix.ShownInGame("MouseSensitivityX", ClientSettingsFile.GameDefault, learned));

            learned.Rows["bAutoX"] = new LearnedRow { Tab = "GAME", Row = "Auto X" };
            Assert.AreEqual("Auto X", InGameFix.GameRow("bAutoX", learned)?.Row);
        }

        [TestMethod]
        public void Report_KnownDefaultsNoLongerLookDifferent()
        {
            var learned = new LearnedMap();
            learned.Defaults["bInvertedPitchForFightersMouse"] = "Off";
            var a = Reading(("bInvertedPitchForFightersMouse", ClientSettingsFile.GameDefault));
            var b = Reading(("bInvertedPitchForFightersMouse", "Off"));
            b.AccountId = "a2"; b.AccountName = "Other";
            Assert.AreEqual(1, SettingsCompare.Compare(new[] { a, b }).Count, "Before the default is known: shown as a difference.");
            InGameFix.UseKnownDefaults(new[] { a, b }, learned);
            Assert.AreEqual(0, SettingsCompare.Compare(new[] { a, b }).Count, "Default known: same value, no difference.");
        }

        // ---------- matching what OCR reads ----------

        [TestMethod]
        public void Labels_CutOffAndMisreadLabelsStillMatch()
        {
            Assert.IsTrue(InGameFix.LabelScore("Invert Fighter Mouse Contro", "Invert Fighter Mouse Controls") >= 0.8);
            Assert.IsTrue(InGameFix.LabelScore("1vert Aircraft Mouse Control:", "Invert Aircraft Mouse Controls") >= 0.8);
            Assert.IsTrue(InGameFix.LabelScore("Invert Mouse View", "Invert Fighter Mouse Controls") < 0.8);
            Assert.IsTrue(InGameFix.LabelScore("X-Axis Sensitivity", "Y-Axis Sensitivity") < 0.97);
            Assert.IsTrue(InGameFix.LabelScore("X-Axis Sensitivity", "X-Axis Sensitivity") > InGameFix.LabelScore("X-Axis Sensitivity", "Y-Axis Sensitivity"));
        }

        [TestMethod]
        public void Labels_InternalNameFindsTheRightRowFirstTime()
        {
            var hint = ClientSettingsFile.Humanize("bInvertedPitchForFightersMouse");
            var rows = new[] { "Invert Mouse View", "Invert Aircraft Mouse Controls", "Invert Fighter Mouse Controls", "X-Axis Sensitivity" };
            Assert.AreEqual("Invert Fighter Mouse Controls", rows.OrderByDescending(r => InGameFix.HintScore(r, hint)).First());
            Assert.AreEqual(0, InGameFix.HintScore("X-Axis Sensitivity", hint));
        }

        [TestMethod]
        public void Values_NumbersOnScreenAndInTheFile()
        {
            Assert.AreEqual(55.0, InGameFix.ShownNumber("55.0%"));
            Assert.AreEqual(0.2, InGameFix.ShownNumber("0.200 Sec0nds"));
            Assert.AreEqual(1.5, InGameFix.ShownNumber("1,5"));
            Assert.IsNull(InGameFix.ShownNumber("Off"));
            Assert.IsTrue(InGameFix.ValueMatches("0.0058", "0.00575", 0.000125));
            Assert.IsFalse(InGameFix.ValueMatches("0.0058", "0.0025", 0.000125));
            Assert.IsTrue(InGameFix.ValueMatches("on", "On"));
            Assert.IsTrue(InGameFix.Denylist.IsMatch("REFUND"));
            Assert.IsTrue(InGameFix.Denylist.IsMatch("Sign Out"));
            Assert.IsFalse(InGameFix.Denylist.IsMatch("Invert Fighter Mouse Controls"));
        }

        [TestMethod]
        public void Log_TellsWhenTheGameFinishedSaving()
        {
            var text = "Log file open, 12/04/26 15:00:00\n" +
                       "[2026.12.04-13.13.54:305][ 61]LogFortSettings: Client settings finished saving with result bWasSuccessful: 1\n" +
                       "[2026.12.04-13.14.54:305][ 61]LogFortSettings: Client settings finished saving with result bWasSuccessful: 1\n";
            var t = FortniteLog.LastSaveFinishedUtc(text, out var ok);
            Assert.AreEqual(new DateTime(2026, 12, 4, 13, 14, 54, DateTimeKind.Utc), t);
            Assert.AreEqual(DateTimeKind.Utc, t.Value.Kind);
            Assert.IsTrue(ok);
            FortniteLog.LastSaveFinishedUtc(text + "[2026.12.04-13.15.54:305][ 61]LogFortSettings: Client settings finished saving with result bWasSuccessful: 0\n", out ok);
            Assert.IsFalse(ok);
            Assert.IsNull(FortniteLog.LastSaveFinishedUtc("nothing", out _));
        }

        // ---------- the navigator against a simulated game ----------

        /// <summary>
        /// A small model of Fortnite's 2026 menus: lobby, side menu, settings with tab icons, rows that scroll, a focused
        /// row with arrows / a slider / key boxes, APPLY and the unsaved-changes question. Records every click.
        /// </summary>
        private sealed class FakeGame : IGameScreen
        {
            public sealed class Row
            {
                public string Label; public string[] Options; public int Index; public Func<double, double> Slider; public double Pos; public string[] Keys = new string[2];
                public string Shown => Slider != null ? Slider(Pos).ToString("0.0", CultureInfo.InvariantCulture) + "%" : Options?[Index];
            }

            public string Screen = "lobby"; // lobby | menu | settings | question | refund
            public bool Wrap;               // options go round (the 2026 menus do)
            public bool Popup = true;
            public string[] TabOrder = InGameFix.Tabs;
            public string Tab = "VIDEO";
            public Dictionary<string, List<Row>> Rows = new Dictionary<string, List<Row>>();
            public int Offset;
            public Row Focused;
            public int PromptSlot = -1;
            public bool Pending;
            public int Applies;
            public List<string> Clicks = new List<string>();
            public int ScreenWidth;   // > 0: clicks land on whole pixels of a window this wide
            public bool SliderPlay;   // the bar has play (seen in the 2026-12-07 game): the value depends on the side the pointer came from
            public Func<string, string> Misread; // what OCR makes of a shown value (null: read right)
            private const int Visible = 8;

            private double RowY(int i) => 0.25 + 0.083 * (i - Offset);
            private List<Row> Current => Rows.TryGetValue(Tab, out var r) ? r : new List<Row>();

            public IReadOnlyList<ScreenText> Read()
            {
                var t = new List<ScreenText>();
                if (Screen == "sleep") { t.Add(new ScreenText("FORTNITE IS IN SLEEP MODE", 0.5, 0.3)); t.Add(new ScreenText("KEEP PLAYING", 0.45, 0.6)); t.Add(new ScreenText("CLOSE FORTNITE", 0.55, 0.6)); return t; }
                if (Screen == "keyquestion") { t.Add(new ScreenText("KEY ALREADY IN USE", 0.5, 0.3)); t.Add(new ScreenText("OKAY", 0.5, 0.7)); return t; }
                if (Screen == "refund") { t.Add(new ScreenText("REFUND", 0.5, 0.3)); t.Add(new ScreenText(Tab, 0.6, 0.095)); return t; }
                if (Screen == "question")
                {
                    t.Add(new ScreenText("SETTINGS CHANGED", 0.36, 0.26)); t.Add(new ScreenText("SAVE", 0.375, 0.72)); t.Add(new ScreenText("DON'T SAVE", 0.624, 0.72));
                    return t;
                }
                if (Screen == "lobby" || Screen == "menu")
                {
                    t.Add(new ScreenText("PLAY", 0.13, 0.062)); t.Add(new ScreenText("LOCKER", 0.35, 0.063));
                    if (Popup) t.Add(new ScreenText("DISMISS", 0.5, 0.85));
                    if (Screen == "menu") { t.Add(new ScreenText("Just you", 0.722, 0.233)); t.Add(new ScreenText("Not in a game yet", 0.886, 0.233)); }
                    return t;
                }
                t.Add(new ScreenText(Tab, FirstTabX(Array.IndexOf(TabOrder, Tab)), 0.095, 0.1));
                if (PromptSlot >= 0) { t.Add(new ScreenText("Press Any Key", 0.5, 0.48)); return t; }
                var rows = Current;
                for (int i = 0; i < rows.Count; i++)
                {
                    var y = RowY(i);
                    if (y < 0.2 || y > 0.92) continue;
                    var focused = Focused != null;
                    t.Add(new ScreenText(rows[i].Label, focused ? 0.17 : 0.33, y, 0.12));
                    var shown = rows[i].Shown ?? rows[i].Keys[0];
                    if (shown != null && Misread != null) shown = Misread(shown);
                    if (shown != null) t.Add(new ScreenText(shown, focused ? 0.412 : 0.515, y, 0.03));
                    // OCR reads the focused row's arrows as text too: "<" and ">" misread as "1".
                    if (rows[i] == Focused && rows[i].Options != null) { t.Add(new ScreenText("<", 0.3169, y, 0.01)); t.Add(new ScreenText("1", 0.5099, y, 0.01)); }
                }
                if (Pending) t.Add(new ScreenText("APPLY", 0.626, 0.946));
                t.Add(new ScreenText("ESC BACK", 0.914, 0.946));
                return t;
            }

            private static double FirstTabX(int i) => SettingsNavigator.FirstTabX + SettingsNavigator.TabStep * i;

            public void Click(double x, double y)
            {
                Clicks.Add(Screen + " " + x.ToString("0.###", CultureInfo.InvariantCulture) + "," + y.ToString("0.###", CultureInfo.InvariantCulture));
                if (Screen == "sleep")
                {
                    if (Math.Abs(x - 0.55) < 0.02 && Math.Abs(y - 0.6) < 0.02) Screen = "closed";
                    if (Math.Abs(x - 0.45) < 0.02 && Math.Abs(y - 0.6) < 0.02) Screen = "lobby";
                    return;
                }
                if (Screen == "lobby")
                {
                    if (Popup && Math.Abs(y - 0.85) < 0.02) { Popup = false; return; }
                    if (!Popup && !AvatarDead && Math.Abs(x - SettingsNavigator.AvatarX) < 0.01 && Math.Abs(y - SettingsNavigator.AvatarY) < 0.01) Screen = "menu";
                    return;
                }
                if (Screen == "menu") { if (Math.Abs(x - SettingsNavigator.GearX) < 0.01) { Screen = "settings"; Tab = "VIDEO"; } return; }
                if (Screen == "question") { if (x > 0.5) { Screen = "lobby"; Pending = false; Focused = null; } return; }
                if (Screen != "settings") return;
                if (Math.Abs(y - SettingsNavigator.TabY) < 0.01)
                {
                    var i = (int)Math.Round((x - SettingsNavigator.FirstTabX) / SettingsNavigator.TabStep);
                    if (i >= 0 && i < TabOrder.Length) { Tab = TabOrder[i]; Offset = 0; Focused = null; if (Tab == "ACCOUNT AND PRIVACY") Screen = "refund"; }
                    return;
                }
                if (Pending && Math.Abs(y - 0.946) < 0.01 && Math.Abs(x - 0.626) < 0.03) { Pending = false; Applies++; return; }
                var rows = Current;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (Math.Abs(y - RowY(i)) > 0.02) continue;
                    var r = rows[i];
                    if (Focused == null || x < 0.3 && r != Focused) { if (x < 0.4) Focused = r; return; }
                    if (r != Focused) { Focused = r; return; }
                    if (r.Slider != null && x > 0.412 + SettingsNavigator.BarLeft && x < 0.412 + SettingsNavigator.BarRight)
                    {
                        // A real click lands on a whole screen pixel; with play, the bar stops one pixel further when moved left.
                        var range = SettingsNavigator.BarRight - SettingsNavigator.BarLeft;
                        var px = ScreenWidth > 0 ? Math.Round(x * ScreenWidth) / ScreenWidth : x;
                        var pos = (px - (0.412 + SettingsNavigator.BarLeft)) / range;
                        if (SliderPlay && ScreenWidth > 0 && pos < r.Pos) pos += 1.0 / (range * ScreenWidth);
                        r.Pos = pos; Pending = true; return;
                    }
                    if (r.Options != null && Math.Abs(x - (0.412 + SettingsNavigator.ArrowRight)) < 0.01 && (Wrap || r.Index < r.Options.Length - 1)) { r.Index = (r.Index + 1) % r.Options.Length; Pending = true; return; }
                    if (r.Options != null && Math.Abs(x - (0.412 + SettingsNavigator.ArrowLeft)) < 0.01 && (Wrap || r.Index > 0)) { r.Index = (r.Index + r.Options.Length - 1) % r.Options.Length; Pending = true; return; }
                    if (Math.Abs(x - SettingsNavigator.KeyClearX) < 0.01 && r.Keys.Any(k => k != null)) { r.Keys = new string[2]; Pending = true; return; }
                    if (Math.Abs(x - SettingsNavigator.KeySlot1X) < 0.01) PromptSlot = 0;
                    if (Math.Abs(x - SettingsNavigator.KeySlot2X) < 0.01) PromptSlot = 1;
                    return;
                }
            }

            public bool Press(string key)
            {
                if (PromptSlot >= 0)
                {
                    // A key another action of the tab has: the game asks a question (the navigator must never get here).
                    if (key != "Escape" && Current.Any(r => r != Focused && r.Keys.Contains(key))) { PromptSlot = -1; Screen = "keyquestion"; return true; }
                    if (key != "Escape") { Focused.Keys[PromptSlot] = key; Pending = true; }
                    PromptSlot = -1;
                    return true;
                }
                if (key == "Escape" && Screen == "settings") { if (Focused != null) Focused = null; else if (Pending) Screen = "question"; else Screen = "lobby"; }
                if (key == "Escape" && Screen == "menu") Screen = "lobby";
                return true;
            }

            public void Scroll(double x, double y, int notches)
            {
                Offset = Math.Max(0, Math.Min(Math.Max(0, Current.Count - Visible), Offset - notches));
            }

            public List<int> Waits = new List<int>();
            public void Wait(int ms) => Waits.Add(ms);
            public double PixelWidth => ScreenWidth > 0 ? 1.0 / ScreenWidth : 1.0 / 2560;

            public bool AvatarDead;          // the game ignores the avatar click
            public (double X, double Y)? FindIcon(string name) => Screen == "menu" && name == "gear" ? (SettingsNavigator.GearX, SettingsNavigator.GearY) : ((double, double)?)null;
        }

        private static FakeGame Game()
        {
            var g = new FakeGame();
            var mk = new List<FakeGame.Row>
            {
                new FakeGame.Row { Label = "Invert Mouse View", Options = new[] { "Off", "On" } },
                new FakeGame.Row { Label = "Invert Aircraft Mouse Controls", Options = new[] { "Off", "On" } },
                new FakeGame.Row { Label = "Invert Fighter Mouse Controls", Options = new[] { "Off", "On" } },
                new FakeGame.Row { Label = "X-Axis Sensitivity", Slider = p => Math.Round(100 * p * p, 1) },
            };
            for (int i = 1; i <= 10; i++) mk.Add(new FakeGame.Row { Label = "Filler Setting " + (char)('A' + i), Options = new[] { "Low", "Medium", "High" } });
            mk.Add(new FakeGame.Row { Label = "Building Edit Mode", Options = new[] { "Hold", "Toggle", "Tap" } });
            g.Rows["MOUSE AND KEYBOARD"] = mk;
            g.Rows["KEYBOARD CONTROLS"] = new List<FakeGame.Row> { new FakeGame.Row { Label = "Move Forward", Keys = new[] { "W", null } } };
            return g;
        }

        private static ScreenRow FocusRow(SettingsNavigator nav, string label, string tab)
        {
            var row = nav.FindRow(s => InGameFix.LabelScore(s, label), 0.8, tab);
            Assert.IsNotNull(row, label + " not found");
            return nav.Focus(row, label, tab);
        }

        [TestMethod]
        public void Navigator_FromLobbyToAChangedAndAppliedToggle()
        {
            var g = Game();
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            Assert.IsFalse(g.Popup, "The promo pop-up is dismissed first.");
            nav.OpenSettings();
            nav.SelectTab("MOUSE AND KEYBOARD");
            Assert.AreEqual("MOUSE AND KEYBOARD", g.Tab);

            var row = FocusRow(nav, "Invert Fighter Mouse Controls", "MOUSE AND KEYBOARD");
            Assert.IsTrue(nav.SetByArrows(row, s => InGameFix.SameText(s, "On")));
            Assert.AreEqual(1, g.Rows["MOUSE AND KEYBOARD"][2].Index);
            Assert.AreEqual(0, g.Rows["MOUSE AND KEYBOARD"][0].Index, "Other rows untouched.");
            Assert.AreEqual(0, g.Rows["MOUSE AND KEYBOARD"][1].Index, "Other rows untouched.");
            Assert.IsTrue(nav.Apply());
            Assert.AreEqual(1, g.Applies);
            nav.LeaveSettings();
            Assert.AreEqual("lobby", g.Screen);
        }

        [TestMethod]
        public void Navigator_NeverClicksTheGearSpotWhenTheSideMenuIsNotOpen()
        {
            var g = Game();
            g.AvatarDead = true;
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            Assert.ThrowsException<UnexpectedScreenException>(() => nav.OpenSettings());
            Assert.IsFalse(g.Clicks.Any(c => c.EndsWith(SettingsNavigator.GearX.ToString("0.###", CultureInfo.InvariantCulture) + "," + SettingsNavigator.GearY.ToString("0.###", CultureInfo.InvariantCulture))),
                "The gear's place was clicked without the menu open: " + string.Join(" | ", g.Clicks));
            Assert.IsTrue(SettingsNavigator.IsSideMenu(new[] { new ScreenText("Just you", 0.72, 0.23), new ScreenText("Not in a game yet", 0.89, 0.23) }));
            Assert.IsFalse(SettingsNavigator.IsSideMenu(new[] { new ScreenText("PLAY", 0.13, 0.06), new ScreenText("Adventure awaits!", 0.2, 0.58) }));
        }

        [TestMethod]
        public void Navigator_FindsTabsThatMovedAndRowsFurtherDown()
        {
            var g = Game();
            // A season added a tab before Mouse and Keyboard: everything after it moved one place right.
            g.TabOrder = new[] { "VIDEO", "AUDIO", "COMMUNICATION", "GAME", "NEW THING", "GAME UI", "TOUCH AND MOTION", "MOUSE AND KEYBOARD", "KEYBOARD CONTROLS", "CONTROLLER", "ACCOUNT AND PRIVACY" };
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("MOUSE AND KEYBOARD");
            Assert.AreEqual("MOUSE AND KEYBOARD", g.Tab);

            var row = FocusRow(nav, "Building Edit Mode", "MOUSE AND KEYBOARD");
            Assert.IsTrue(g.Offset > 0, "Scrolled down to reach the last row.");
            Assert.IsTrue(nav.SetByArrows(row, s => s == "Tap"));
            Assert.AreEqual(2, g.Rows["MOUSE AND KEYBOARD"].Last().Index);
            Assert.IsTrue(nav.SeenRows["MOUSE AND KEYBOARD"].Count >= 10, "Rows seen on the way are remembered.");
        }

        [TestMethod]
        public void Navigator_PutsAChoiceBackWhenNoOptionFits()
        {
            var g = Game();
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("MOUSE AND KEYBOARD");
            g.Rows["MOUSE AND KEYBOARD"].Last().Index = 1;
            var row = FocusRow(nav, "Building Edit Mode", "MOUSE AND KEYBOARD");
            Assert.IsFalse(nav.SetByArrows(row, s => s == "Never"));
            Assert.AreEqual(1, g.Rows["MOUSE AND KEYBOARD"].Last().Index, "Back to Toggle.");
        }

        [TestMethod]
        public void Navigator_OptionsThatGoRound()
        {
            var g = Game();
            g.Wrap = true;
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("MOUSE AND KEYBOARD");
            var fighter = g.Rows["MOUSE AND KEYBOARD"][2];
            fighter.Index = 1; // On
            Assert.IsTrue(nav.SetByArrows(FocusRow(nav, "Invert Fighter Mouse Controls", "MOUSE AND KEYBOARD"), s => s == "Off"));
            Assert.AreEqual(0, fighter.Index);

            var last = g.Rows["MOUSE AND KEYBOARD"].Last();
            last.Index = 1;
            var clicks = g.Clicks.Count;
            Assert.IsFalse(nav.SetByArrows(FocusRow(nav, "Building Edit Mode", "MOUSE AND KEYBOARD"), s => s == "Never"));
            Assert.AreEqual(1, last.Index, "Back where it was after going round once.");
            Assert.IsTrue(g.Clicks.Count - clicks < 12, "Stops after one round: " + (g.Clicks.Count - clicks) + " clicks.");
        }

        [TestMethod]
        public void Navigator_SetsANonLinearSliderByReadingIt()
        {
            var g = Game();
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("MOUSE AND KEYBOARD");
            var row = FocusRow(nav, "X-Axis Sensitivity", "MOUSE AND KEYBOARD");
            Assert.IsTrue(nav.SetSlider(row, 2.3, 0.05));
            Assert.AreEqual(2.3, g.Rows["MOUSE AND KEYBOARD"][3].Slider(g.Rows["MOUSE AND KEYBOARD"][3].Pos), 0.05);
            Assert.IsTrue(nav.SetSlider(FocusRow(nav, "X-Axis Sensitivity", "MOUSE AND KEYBOARD"), 55.0, 0.05));
        }

        [TestMethod]
        public void Navigator_SliderSettlesOnTheClosestPixel()
        {
            // Like Targeting Sensitivity at 2560 wide: the bar is ~553 pixels and each pixel moves the value ~0.18%,
            // so most values with one decimal cannot be hit exactly.
            var g = Game();
            const double barPixels = (SettingsNavigator.BarRight - SettingsNavigator.BarLeft) * 2560;
            g.Rows["GAME"] = new List<FakeGame.Row> { new FakeGame.Row { Label = "Targeting Sensitivity", Slider = p => Math.Round(Math.Floor(p * barPixels) * 0.184, 1) } };
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("GAME");
            Assert.IsTrue(nav.SetSlider(FocusRow(nav, "Targeting Sensitivity", "GAME"), 60.0, 0.05, out var reached));
            Assert.AreEqual(60.0, reached, 0.2, "Within a pixel of the target.");
            Assert.AreEqual(reached, g.Rows["GAME"][0].Slider(g.Rows["GAME"][0].Pos), 1e-9, "The screen is left on the value reported.");
            Assert.IsFalse(nav.SetSlider(FocusRow(nav, "Targeting Sensitivity", "GAME"), 150.0, 0.05, out _), "Off the bar: not accepted.");
        }

        [TestMethod]
        public void Navigator_FindsApplyAsOcrReadsIt()
        {
            foreach (var read in new[] { "APPLY", "A APPLY", "IAPPLY", "[A] APPLY", "AI APPLY" })
                Assert.IsNotNull(SettingsNavigator.FindApply(new[] { new ScreenText(read, 0.624, 0.945) }), read);
            foreach (var read in new[] { "APPLY NOW TO WIN", "REAPPLY TO CREW", "APPLIED" })
                Assert.IsNull(SettingsNavigator.FindApply(new[] { new ScreenText(read, 0.624, 0.945) }), read);
            Assert.IsNull(SettingsNavigator.FindApply(new[] { new ScreenText("APPLY", 0.5, 0.5) }), "Only in the bottom bar.");
        }

        [TestMethod]
        public void Navigator_SliderMisreadIsReadAgainNeverSettledOn()
        {
            // 2026-12-07: OCR read "75.6%" as "1" once, the search went the wrong way and settled 10 points off the target.
            const int width = 1920;
            const double barPixels = (SettingsNavigator.BarRight - SettingsNavigator.BarLeft) * width;
            FakeGame Setup(Func<string, string> misread)
            {
                var g = Game();
                g.ScreenWidth = width;
                g.Rows["GAME"] = new List<FakeGame.Row> { new FakeGame.Row { Label = "Targeting Sensitivity", Pos = 0.551, Slider = p => Math.Round(Math.Floor(p * barPixels + 1e-6) * 100 / barPixels, 1) } };
                g.Misread = misread;
                return g;
            }

            // One misread: read again, then go on and reach the target.
            var once = true;
            var g1 = Setup(s =>
            {
                if (!once || !s.StartsWith("7")) return s;
                once = false;
                return "1";
            });
            var nav = new SettingsNavigator(g1);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("GAME");
            Assert.IsTrue(nav.SetSlider(FocusRow(nav, "Targeting Sensitivity", "GAME"), 60.0, 0.05, out var reached));
            Assert.AreEqual(60.0, reached, 0.5);
            Assert.IsFalse(once, "The misread was met.");

            // Always misread there: stop instead of settling somewhere else.
            var g2 = Setup(s => s.StartsWith("7") ? "1" : s);
            nav = new SettingsNavigator(g2);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("GAME");
            var row = FocusRow(nav, "Targeting Sensitivity", "GAME");
            Assert.ThrowsException<UnexpectedScreenException>(() => nav.SetSlider(row, 60.0, 0.05, out _));
        }

        [TestMethod]
        public void Navigator_SliderWithPlayAtFullHdStillSettles()
        {
            // Like Targeting Sensitivity at 1920 wide (2026-12-07): one pixel is ~0.25%, and a pixel shows a different value
            // depending on the side the pointer came from. Every value from 54 to 61 must still settle within a pixel.
            const int width = 1920;
            const double barPixels = (SettingsNavigator.BarRight - SettingsNavigator.BarLeft) * width;
            for (var target = 54.0; target <= 61.0; target += 0.5)
            {
                var g = Game();
                g.ScreenWidth = width;
                g.SliderPlay = true;
                g.Rows["GAME"] = new List<FakeGame.Row> { new FakeGame.Row { Label = "Targeting Sensitivity", Pos = 0.6, Slider = p => Math.Round(Math.Floor(p * barPixels + 1e-6) * 100 / barPixels, 1) } };
                var nav = new SettingsNavigator(g);
                nav.WaitForLobby(TimeSpan.FromSeconds(5));
                nav.OpenSettings();
                nav.SelectTab("GAME");
                Assert.IsTrue(nav.SetSlider(FocusRow(nav, "Targeting Sensitivity", "GAME"), target, 0.05, out var reached), "Target " + target);
                Assert.AreEqual(target, reached, 0.5, "Within two pixels of " + target);
                Assert.AreEqual(reached, g.Rows["GAME"][0].Slider(g.Rows["GAME"][0].Pos), 1e-9, "The screen is left on the value reported.");
            }
        }

        [TestMethod]
        public void Log_OnlyASaveAskedForAfterApplyCounts()
        {
            var since = new DateTime(2026, 12, 4, 15, 36, 10, DateTimeKind.Utc);
            const string old = "[2026.12.04-15.36.05:000][1]LogFortSettings: [2ecd] settings save was requested by context 'DefaultContext'\n";
            const string oldDone = "[2026.12.04-15.36.13:463][2]LogFortSettings: Client settings finished saving with result bWasSuccessful: 1\n";
            const string ours = "[2026.12.04-15.36.48:480][3]LogFortSettings: [2ecd] settings save was requested by context 'DefaultContext'\n";
            const string oursDone = "[2026.12.04-15.37.13:329][4]LogFortSettings: Client settings finished saving with result bWasSuccessful: 1\n";
            Assert.IsNull(FortniteLog.SaveFinishedAfter(old + oldDone, since, out _), "A save asked for before APPLY finishing after it holds the old values.");
            Assert.IsNull(FortniteLog.SaveFinishedAfter(old + oldDone + ours, since, out _), "Ours is not finished yet.");
            var t = FortniteLog.SaveFinishedAfter(old + oldDone + ours + oursDone, since, out var ok);
            Assert.AreEqual(new DateTime(2026, 12, 4, 15, 37, 13, 329, DateTimeKind.Utc), t);
            Assert.IsTrue(ok);
        }

        [TestMethod]
        public void Navigator_PutsAKeyInASlot()
        {
            var g = Game();
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("KEYBOARD CONTROLS");
            var row = FocusRow(nav, "Move Forward", "KEYBOARD CONTROLS");
            Assert.IsTrue(nav.SetKey(row, 1, "Up"));
            CollectionAssert.AreEqual(new[] { "W", "Up" }, g.Rows["KEYBOARD CONTROLS"][0].Keys);
        }

        [TestMethod]
        public void Navigator_ClearsKeysThenSetsAKeyAnotherActionGaveUp()
        {
            var g = Game();
            g.Rows["KEYBOARD CONTROLS"].Add(new FakeGame.Row { Label = "Crouch", Keys = new[] { "LeftControl", "C" } });
            g.Rows["KEYBOARD CONTROLS"].Add(new FakeGame.Row { Label = "Jump", Keys = new[] { "SpaceBar", null } });
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("KEYBOARD CONTROLS");
            // Pressing a key another action has makes the game ask a question: never answered, the navigator stops.
            Assert.ThrowsException<UnexpectedScreenException>(() => nav.SetKey(FocusRow(nav, "Jump", "KEYBOARD CONTROLS"), 1, "C"));

            g = Game();
            g.Rows["KEYBOARD CONTROLS"].Add(new FakeGame.Row { Label = "Crouch", Keys = new[] { "LeftControl", "C" } });
            g.Rows["KEYBOARD CONTROLS"].Add(new FakeGame.Row { Label = "Jump", Keys = new[] { "SpaceBar", null } });
            nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("KEYBOARD CONTROLS");
            // The fixer's order: clear the action giving the key up, put back what it keeps, then the other action takes it.
            nav.ClearKeys(FocusRow(nav, "Crouch", "KEYBOARD CONTROLS"));
            Assert.IsTrue(nav.SetKey(FocusRow(nav, "Crouch", "KEYBOARD CONTROLS"), 0, "LeftControl"));
            Assert.IsTrue(nav.SetKey(FocusRow(nav, "Jump", "KEYBOARD CONTROLS"), 1, "C"));
            CollectionAssert.AreEqual(new[] { "LeftControl", null }, g.Rows["KEYBOARD CONTROLS"][1].Keys);
            CollectionAssert.AreEqual(new[] { "SpaceBar", "C" }, g.Rows["KEYBOARD CONTROLS"][2].Keys);
            Assert.IsTrue(nav.Apply());
        }

        [TestMethod]
        public void Navigator_LeavesSleepModeWithKeepPlayingNeverClose()
        {
            var g = Game();
            g.Screen = "sleep";
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            Assert.AreEqual("settings", g.Screen, "KEEP PLAYING, then on to the settings");
            Assert.IsFalse(g.Clicks.Any(c => c.StartsWith("sleep 0.55")), "CLOSE FORTNITE is never clicked");
        }

        [TestMethod]
        public void Navigator_SpeedOnlyChangesTheWaits()
        {
            int[] Run(double speed)
            {
                var g = Game();
                var nav = new SettingsNavigator(g) { Speed = speed };
                nav.WaitForLobby(TimeSpan.FromSeconds(5));
                nav.OpenSettings();
                nav.SelectTab("MOUSE AND KEYBOARD");
                Assert.IsTrue(nav.SetByArrows(FocusRow(nav, "Invert Mouse View", "MOUSE AND KEYBOARD"), s => s == "On"));
                Assert.IsTrue(nav.Apply());
                Assert.AreEqual("On", g.Rows["MOUSE AND KEYBOARD"][0].Shown);
                return g.Waits.ToArray();
            }
            var normal = Run(1.0);
            var safer = Run(1.6);
            var faster = Run(0.6);
            Assert.AreEqual(normal.Length, faster.Length, "Faster does every step and every look Normal does.");
            Assert.AreEqual(normal.Length, safer.Length);
            Assert.IsTrue(faster.Sum() < normal.Sum() && normal.Sum() < safer.Sum());
            Assert.IsTrue(faster.All(w => w >= 100), "never a wait of nothing");
        }

        [TestMethod]
        public void Navigator_SliderSettlesAtAnyWindowWidth()
        {
            // The window size differs from PC to PC (the user's went from 2560 to 1920 wide): steps are whole pixels of this window.
            foreach (var width in new[] { 1280, 1920, 2560, 3840 })
            {
                var barPixels = (SettingsNavigator.BarRight - SettingsNavigator.BarLeft) * width;
                var g = Game();
                g.ScreenWidth = width;
                g.SliderPlay = true;
                g.Rows["GAME"] = new List<FakeGame.Row> { new FakeGame.Row { Label = "Targeting Sensitivity", Pos = 0.6, Slider = p => Math.Round(Math.Floor(p * barPixels + 1e-6) * 100 / barPixels, 1) } };
                var nav = new SettingsNavigator(g);
                nav.WaitForLobby(TimeSpan.FromSeconds(5));
                nav.OpenSettings();
                nav.SelectTab("GAME");
                Assert.IsTrue(nav.SetSlider(FocusRow(nav, "Targeting Sensitivity", "GAME"), 55.0, 0.05, out var reached), "width " + width);
                Assert.AreEqual(55.0, reached, 2 * 100 / barPixels + 0.05, "within two pixels at " + width);
            }
        }

        [TestMethod]
        public void Navigator_LeavingWithUnappliedChangesNeverSavesThem()
        {
            var g = Game();
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            nav.SelectTab("MOUSE AND KEYBOARD");
            var row = FocusRow(nav, "Invert Mouse View", "MOUSE AND KEYBOARD");
            nav.SetByArrows(row, s => s == "On");
            nav.LeaveSettings();
            Assert.AreEqual("lobby", g.Screen);
            Assert.AreEqual(0, g.Applies, "DON'T SAVE, never SAVE.");
        }

        [TestMethod]
        public void Navigator_StopsOnAStoreOrRefundScreenAndNeverOpensAccountTab()
        {
            var g = Game();
            var nav = new SettingsNavigator(g);
            nav.WaitForLobby(TimeSpan.FromSeconds(5));
            nav.OpenSettings();
            Assert.ThrowsException<UnexpectedScreenException>(() => nav.SelectTab(InGameFix.NeverOpenTab));
            nav.SelectTab("MOUSE AND KEYBOARD");
            g.Screen = "refund";
            var clicks = g.Clicks.Count;
            Assert.ThrowsException<UnexpectedScreenException>(() => nav.FindRow(s => InGameFix.LabelScore(s, "Invert Mouse View"), 0.8, "MOUSE AND KEYBOARD"));
            Assert.AreEqual(clicks, g.Clicks.Count, "Nothing is clicked on that screen.");
        }

        [TestMethod]
        public void Navigator_ReadsRowsAndTheirValues()
        {
            var texts = new[]
            {
                new ScreenText("MOUSE AND KEYBOARD", 0.549, 0.0954, 0.13),
                new ScreenText("MOUSE SENSITIVITI", 0.1849, 0.1713, 0.19),
                new ScreenText("Off", 0.4115, 0.2454, 0.025),
                new ScreenText("Invert Mouse View", 0.1667, 0.2463, 0.13),
                new ScreenText("1.0%", 0.412, 0.4991, 0.04),
                new ScreenText("X-Axis Sensitivity", 0.163, 0.5, 0.13),
                new ScreenText("Sets the sensitivity of the mouse's horizontal (x) axis. With", 0.7417, 0.2212, 0.35),
                new ScreenText("120 FPS", 0.0714, 0.9296, 0.07),
                // A focused row as OCR reads it on the live game: arrows come out as "<" and "1".
                new ScreenText("Ivert Fighter Mouse Controls", 0.2109, 0.4167, 0.2),
                new ScreenText("<", 0.3169, 0.4171, 0.01),
                new ScreenText("Off", 0.413, 0.4157, 0.025),
                new ScreenText("1", 0.5099, 0.4157, 0.01),
            };
            Assert.AreEqual("MOUSE AND KEYBOARD", SettingsNavigator.TabTitle(texts));
            var rows = SettingsNavigator.Rows(texts);
            Assert.AreEqual(3, rows.Count, string.Join(" | ", rows.Select(r => r.Label.Text)));
            Assert.AreEqual("Off", rows[0].Value.Text);
            Assert.AreEqual("Off", rows[1].Value.Text, "The arrows are not the value.");
            Assert.AreEqual("1.0%", rows[2].Value.Text);
            Assert.IsFalse(SettingsNavigator.IsLobby(texts));
        }
    }
}
