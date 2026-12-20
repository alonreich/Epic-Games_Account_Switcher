using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using D = Epic_Games_Account_Switcher_Globals.LauncherFrameLifecycle.Decision;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class LauncherLogTests
    {
        private const string FullId = "f77aaaaaaaaaaaaaaaaaaaaaaaaaaea2";

        [TestMethod]
        public void Parse_ReadsTheLatestIdentityAndStatus()
        {
            var state = LauncherLog.Parse(new[]
            {
                "[2026.12.04-10.00.00:000][  0]LogEOSSDK: [EOS SDK: NotLoggedIn]",
                "[2026.12.04-10.00.05:000][  1]LogEOS: Login succeeded EpicAccountId=[F77...EA2]",
                "[2026.12.04-10.00.06:000][  2]LogEOSSDK: [EOS SDK: LoggedIn]",
            });
            Assert.AreEqual("f77...ea2", state.ShortAccountId);
            Assert.AreEqual(true, state.LoggedIn);
            Assert.IsTrue(state.IsSignedIn);
        }

        [TestMethod]
        public void Parse_SignOutAfterSignInIsNotSignedIn()
        {
            var state = LauncherLog.Parse(new[] { "EpicAccountId=f77...ea2", "[EOS SDK: LoggedIn]", "[EOS SDK: LoggedOut]" });
            Assert.AreEqual(false, state.LoggedIn);
            Assert.IsFalse(state.IsSignedIn);
        }

        [TestMethod]
        public void Parse_EmptyOrNullLogHasNoIdentity()
        {
            Assert.IsFalse(LauncherLog.Parse(null).HasIdentity);
            Assert.IsNull(LauncherLog.Parse(new[] { "", null, "unrelated line" }).LoggedIn);
        }

        [TestMethod]
        public void Matches_ComparesFirstAndLastCharacters()
        {
            Assert.IsTrue(LauncherLog.Matches(FullId, "f77...ea2"));
            Assert.IsTrue(LauncherLog.Matches(FullId.ToUpperInvariant(), "f77...ea2"));
            Assert.IsFalse(LauncherLog.Matches(FullId, "f77...ea3"));
            Assert.IsFalse(LauncherLog.Matches(FullId, "f77ea2"));
            Assert.IsFalse(LauncherLog.Matches(null, "f77...ea2"));
            Assert.IsFalse(LauncherLog.Matches("f7ea2", "f77...ea2"));
        }

        [TestMethod]
        public void Resolve_PicksTheOnlyMatchAndRefusesAmbiguity()
        {
            var other = "0001234567890abcdef0123456789000";
            var twin = "f77bbbbbbbbbbbbbbbbbbbbbbbbbbea2";
            Assert.AreEqual(FullId, LauncherLog.ResolveAccountId("f77...ea2", new[] { other, FullId }));
            Assert.IsNull(LauncherLog.ResolveAccountId("f77...ea2", new[] { other }));
            Assert.IsNull(LauncherLog.ResolveAccountId("f77...ea2", new[] { FullId, twin }), "Two saved accounts fit: never guess.");
            Assert.AreEqual(twin, LauncherLog.ResolveAccountId("f77...ea2", new[] { FullId, twin }, twin), "The preferred id wins when it fits.");
            Assert.IsNull(LauncherLog.ResolveAccountId(null, new[] { FullId }));
        }
    }

    [TestClass]
    public class IdentityRulesTests
    {
        private static List<Account> Saved() => new List<Account>
        {
            new Account("id-main", "Main") { Email = "main@example.com" },
            new Account("id-alt", "Alt") { Email = "" },
        };

        [TestMethod]
        public void Clean_DropsPlaceholders()
        {
            Assert.IsNull(IdentityRules.Clean(null));
            Assert.IsNull(IdentityRules.Clean("  "));
            Assert.IsNull(IdentityRules.Clean("N/A"));
            Assert.IsNull(IdentityRules.Clean("unknown email"));
            Assert.AreEqual("a@b.c", IdentityRules.Clean(" a@b.c "));
        }

        [TestMethod]
        public void FilterEmail_DropsAnotherAccountsEmail()
        {
            Assert.IsNull(IdentityRules.FilterDetectedEmail("MAIN@example.com", "id-new", Saved()));
            Assert.AreEqual("main@example.com", IdentityRules.FilterDetectedEmail("main@example.com", "id-main", Saved()), "Its own email is fine.");
            Assert.AreEqual("new@example.com", IdentityRules.FilterDetectedEmail("new@example.com", "id-new", Saved()));
            Assert.AreEqual("new@example.com", IdentityRules.FilterDetectedEmail("new@example.com", "id-new", null));
        }

        [TestMethod]
        public void FilterName_DropsAnotherAccountsName()
        {
            Assert.IsNull(IdentityRules.FilterDetectedName("main", "id-new", Saved()));
            Assert.AreEqual("Fresh", IdentityRules.FilterDetectedName("Fresh", "id-new", Saved()));
        }

        [TestMethod]
        public void Apply_NewAccountGetsOnlyTrustedValues()
        {
            var acc = new Account("id-new", "");
            IdentityRules.ApplyDetectedIdentity(acc, true, null, null, "Main", "main@example.com", Saved());
            Assert.AreEqual("Epic Account", acc.Name);
            Assert.AreEqual("", acc.Email);

            acc = new Account("id-new", "");
            IdentityRules.ApplyDetectedIdentity(acc, true, null, null, "Fresh", "fresh@example.com", Saved());
            Assert.AreEqual("Fresh", acc.Name);
            Assert.AreEqual("fresh@example.com", acc.Email);
        }

        [TestMethod]
        public void Apply_SavedAccountKeepsWhatTheUserTyped()
        {
            var acc = new Account("id-main", "My Main") { Email = "typed@example.com" };
            IdentityRules.ApplyDetectedIdentity(acc, false, null, null, "EpicName", "stale@example.com", Saved());
            Assert.AreEqual("My Main", acc.Name);
            Assert.AreEqual("typed@example.com", acc.Email);

            var alt = new Account("id-alt", "Alt") { Email = "" };
            IdentityRules.ApplyDetectedIdentity(alt, false, null, null, null, "alt@example.com", Saved());
            Assert.AreEqual("alt@example.com", alt.Email, "An empty field may be filled.");
        }

        [TestMethod]
        public void Apply_OverridesAlwaysWin()
        {
            var acc = new Account("id-main", "Main") { Email = "main@example.com" };
            IdentityRules.ApplyDetectedIdentity(acc, false, "  Renamed ", "", "x", "y@z", Saved());
            Assert.AreEqual("Renamed", acc.Name);
            Assert.AreEqual("", acc.Email);
        }
    }

    [TestClass]
    public class LauncherFrameLifecycleTests
    {
        private static LauncherFrameLifecycle.Inputs Running(bool visible = true, bool min = false, bool max = false, bool seen = true, bool restart = false, double goneMs = 0)
            => new LauncherFrameLifecycle.Inputs { LauncherProcessRunning = true, LauncherWindowVisible = visible, LauncherMinimized = min, LauncherMaximized = max, LauncherSeen = seen, RestartExpected = restart, WindowGoneFor = TimeSpan.FromMilliseconds(goneMs) };

        private static LauncherFrameLifecycle.Inputs Gone(double seconds, bool seen = true, bool restart = false)
            => new LauncherFrameLifecycle.Inputs { LauncherProcessRunning = false, LauncherSeen = seen, RestartExpected = restart, ProcessGoneFor = TimeSpan.FromSeconds(seconds) };

        [TestMethod] public void Null_Waits() => Assert.AreEqual(D.Wait, LauncherFrameLifecycle.Decide(null));
        [TestMethod] public void VisibleLauncher_IsWrapped() => Assert.AreEqual(D.Wrap, LauncherFrameLifecycle.Decide(Running()));
        [TestMethod] public void MinimizedLauncher_MinimizesBoth() => Assert.AreEqual(D.Minimize, LauncherFrameLifecycle.Decide(Running(min: true)));
        [TestMethod] public void MaximizedLauncher_FitsInsideFrame() => Assert.AreEqual(D.FitMaximized, LauncherFrameLifecycle.Decide(Running(max: true)));
        [TestMethod] public void MinimizedBeatsMaximized() => Assert.AreEqual(D.Minimize, LauncherFrameLifecycle.Decide(Running(min: true, max: true)));

        [TestMethod]
        public void LauncherClosedToTray_ClosesFrameAfterGrace()
        {
            Assert.AreEqual(D.Wait, LauncherFrameLifecycle.Decide(Running(visible: false, goneMs: 100)), "Brief flicker is ignored.");
            Assert.AreEqual(D.ParkInTray, LauncherFrameLifecycle.Decide(Running(visible: false, goneMs: 700)));
            Assert.AreEqual(D.Wait, LauncherFrameLifecycle.Decide(Running(visible: false, seen: false, goneMs: 5000)), "Still starting up.");
            Assert.AreEqual(D.HoldForRestart, LauncherFrameLifecycle.Decide(Running(visible: false, restart: true, goneMs: 5000)));
        }

        [TestMethod]
        public void UserClosedLauncher_ParksSwitcherAfterGrace()
        {
            Assert.AreEqual(D.ParkInTray, LauncherFrameLifecycle.Decide(Gone(3)), "Epic may restart itself after an update.");
            Assert.AreEqual(D.ParkInTray, LauncherFrameLifecycle.Decide(Gone(10)));
            Assert.AreEqual(D.ShowNormal, LauncherFrameLifecycle.Decide(Gone(11, seen: false)));
            Assert.AreEqual(D.Wrap, LauncherFrameLifecycle.Decide(Running(seen: false)));
        }

        [TestMethod]
        public void PlannedRestart_NeverExits()
        {
            Assert.AreEqual(D.HoldForRestart, LauncherFrameLifecycle.Decide(Gone(60, restart: true)));
            Assert.AreEqual(D.ShowNormal, LauncherFrameLifecycle.Decide(Gone(121, restart: true)), "Gives up showing the dashboard, never exits.");
        }

        [TestMethod]
        public void LauncherNeverSeen_ShowsDashboard() => Assert.AreEqual(D.ShowNormal, LauncherFrameLifecycle.Decide(Gone(60, seen: false)));

        [TestMethod]
        public void PairCloseWaitsForEpicAndHonorsItsTrayBehavior()
        {
            var state = Running();
            state.CloseRequested = true;
            Assert.AreEqual(D.Wrap, LauncherFrameLifecycle.Decide(state), "Epic can ask the user first.");
            state.LauncherWindowVisible = false;
            Assert.AreEqual(D.ParkInTray, LauncherFrameLifecycle.Decide(state), "Closing to Epic's tray closes the frame.");
            state.RestartExpected = true;
            Assert.AreEqual(D.HoldForRestart, LauncherFrameLifecycle.Decide(state));
        }

        [TestMethod]
        public void AfterSwitchReadsOldPreferencesAndKeepsTheNewChoice()
        {
            Assert.AreEqual(AfterSwitchAction.Minimize, AppSettings.FromJson("{}").AfterSwitch);
            Assert.AreEqual(AfterSwitchAction.Close, AppSettings.FromJson("{'CloseOnceLaunched':true}").AfterSwitch);
            Assert.AreEqual(AfterSwitchAction.Minimize, AppSettings.FromJson("{'CloseOnceLaunched':false}").AfterSwitch);
            foreach (var action in Enum.GetValues<AfterSwitchAction>())
            {
                var saved = Newtonsoft.Json.JsonConvert.SerializeObject(new AppSettings { AfterSwitch = action });
                Assert.AreEqual(action, AppSettings.FromJson(saved).AfterSwitch);
            }
            Assert.AreEqual(AfterSwitchAction.StayOpen, AppSettings.FromJson("{'AfterSwitch':0,'CloseOnceLaunched':true}").AfterSwitch);
        }

        [TestMethod]
        public void UnchangedPlacement_IsNotReapplied()
        {
            var at = new[] { 100, 50, 1600, 900 };
            Assert.IsFalse(LauncherFrameLifecycle.NeedsPlacement(at, new[] { 100, 50, 1600, 900 }, true));
            Assert.IsTrue(LauncherFrameLifecycle.NeedsPlacement(at, new[] { 101, 50, 1600, 900 }, true), "Moved.");
            Assert.IsTrue(LauncherFrameLifecycle.NeedsPlacement(at, new[] { 100, 50, 1600, 901 }, true), "Resized.");
            Assert.IsTrue(LauncherFrameLifecycle.NeedsPlacement(at, at, false), "Another window got between the launcher and the frame.");
            Assert.IsTrue(LauncherFrameLifecycle.NeedsPlacement(null, at, true));
        }

        [STATestMethod]
        public void SelectingEitherHalfRaisesItsPeerWhileAnUnrelatedSelectionKeepsItsPlace()
        {
            using var frame = HiddenWindow("Frame");
            using var launcher = HiddenWindow("Launcher");
            using var other = HiddenWindow("Other");
            var bounds = new[] { 0, 0, 64, 64 };
            foreach (var selected in new[] { frame.Handle, launcher.Handle })
            {
                var peer = selected == frame.Handle ? launcher.Handle : frame.Handle;
                PutBehind(other.Handle, selected);
                PutBehind(peer, other.Handle);
                LauncherWindowPlacement.PlaceFrame(frame.Handle, launcher.Handle, selected, false, bounds, bounds);
                Assert.AreEqual(frame.Handle, GetWindow(launcher.Handle, 2), "The launcher must sit immediately above the frame.");
                Assert.AreEqual(other.Handle, GetWindow(frame.Handle, 2), "Both halves must come forward.");
            }

            PutBehind(launcher.Handle, other.Handle);
            PutBehind(frame.Handle, launcher.Handle);
            LauncherWindowPlacement.PlaceFrame(frame.Handle, launcher.Handle, other.Handle, false, bounds, bounds);
            Assert.AreEqual(launcher.Handle, GetWindow(other.Handle, 2), "The pair must leave an unrelated selection in front.");
        }

        [STATestMethod]
        public void ReplacementLauncherGetsThePreviousWindowSizeAndPosition()
        {
            using var original = HiddenWindow("Original");
            using var replacement = HiddenWindow("Replacement");
            Assert.IsTrue(SetWindowPos(original.Handle, IntPtr.Zero, 87, 53, 812, 541, 0x14));
            var bounds = LauncherWindowPlacement.CaptureOuterBounds(original.Handle);
            Assert.IsTrue(LauncherWindowPlacement.RestoreOuterBounds(replacement.Handle, bounds));
            var actual = LauncherWindowPlacement.CaptureOuterBounds(replacement.Handle);
            Assert.AreEqual(bounds.Left, actual.Left);
            Assert.AreEqual(bounds.Top, actual.Top);
            Assert.AreEqual(bounds.Right, actual.Right);
            Assert.AreEqual(bounds.Bottom, actual.Bottom);
        }

        private static HwndSource HiddenWindow(string name) => new HwndSource(new HwndSourceParameters(name)
        {
            WindowStyle = unchecked((int)0x80000000), Width = 64, Height = 64
        });

        private static void PutBehind(IntPtr window, IntPtr precedingWindow) =>
            Assert.IsTrue(SetWindowPos(window, precedingWindow, 0, 0, 0, 0, 0x13));

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint command);
    }

    [TestClass]
    public class AccountDisplayTests
    {
        [TestMethod]
        public void ActiveAccount_SaysSignedInNow()
        {
            var acc = new Account("id-1", "Main") { LastPlayed = DateTime.Now.AddDays(-2) };
            Assert.AreNotEqual("Signed in now", acc.LastPlayedDisplay);
            var changed = new List<string>();
            acc.PropertyChanged += (s, e) => changed.Add(e.PropertyName);
            acc.IsActive = true;
            Assert.AreEqual("Signed in now", acc.LastPlayedDisplay);
            Assert.AreEqual("Signed in now", acc.LastUsedLine);
            CollectionAssert.Contains(changed, nameof(Account.LastPlayedDisplay));
            CollectionAssert.Contains(changed, nameof(Account.LastUsedLine));
        }
    }

    [TestClass]
    public class StartupRegistrationTests
    {
        [TestMethod]
        public void Command_QuotesThePathAndStartsInTray()
        {
            Assert.AreEqual("\"C:\\Program Files\\App\\app.exe\" --tray", StartupRegistration.BuildCommand(@"C:\Program Files\App\app.exe"));
            Assert.AreEqual("--tray", StartupRegistration.TrayArgument);
        }
    }
}
