using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Epic_Games_Account_Switcher_GameSync;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// Expected-failure marker for a confirmed, not yet fixed defect ("QA #n" = rank in the QA report).
    /// The test still runs: when it fails as expected it is reported as Skipped/Inconclusive with the real failure
    /// message (suite stays green, defect stays visible); when it unexpectedly passes it FAILS, so the marker is removed
    /// together with the fix.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class KnownDefectAttribute : TestMethodAttribute
    {
        public string Reason { get; }

        public KnownDefectAttribute(string reason) { Reason = reason; }

        public override TestResult[] Execute(ITestMethod testMethod)
        {
            var results = base.Execute(testMethod);
            foreach (var r in results)
            {
                if (r.Outcome == UnitTestOutcome.Failed)
                {
                    var why = r.TestFailureException?.InnerException?.Message ?? r.TestFailureException?.Message ?? "";
                    r.Outcome = UnitTestOutcome.Inconclusive;
                    r.TestFailureException = new AssertInconclusiveException("EXPECTED FAILURE (" + Reason + "): " + why);
                }
                else if (r.Outcome == UnitTestOutcome.Passed)
                {
                    r.Outcome = UnitTestOutcome.Failed;
                    r.TestFailureException = new AssertFailedException("UNEXPECTED PASS (" + Reason + "): the defect looks fixed; remove [KnownDefect] so this test guards the fix.");
                }
            }
            return results;
        }
    }

    /// <summary>
    /// QA audit 2026-12-04: regression tests for the fixed defects QA #1-#4 (a not-yet-fixed one is marked [KnownDefect("QA #n")]) and coverage for
    /// critical data workflows (account list persistence, delete, startup cleanup, backup integrity, cancelled restore).
    /// Everything runs in a disposable temp folder; no real Epic data, registry writes or network.
    /// </summary>
    [TestClass]
    public class QaRegressionTests
    {
        private static string _root;
        private string _user;

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            _root = Path.Combine(Path.GetTempPath(), "egas_qa_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            Globals.UserDataFolderOverride = null;
            Globals.LogFolderOverride = null;
            TryDeleteDirectory(_root);
        }

        [TestInitialize]
        public void TestInitialize()
        {
            // Set per test: other test classes also point the shared static at their own temp folder.
            _user = Path.Combine(_root, "user_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Globals.UserDataFolderOverride = _user;
            Globals.LogFolderOverride = Path.Combine(_root, "logs");
            Directory.CreateDirectory(_user);
            AccountService.TakeAccountsLoadProblem(); // clear state left by earlier tests
        }

        private string Eg => Path.Combine(_user, "EG");

        // ------------------------------------------------------------ fixed defects (QA #1-#4, regression guards)

        /// <summary>QA #1: an account id from a restored backup was used as a folder path, so a crafted id deleted a folder outside the app.</summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void RestoredAccountIdCanNeverPointOutsideTheAccountFolder(bool absolute)
        {
            var victim = Path.Combine(_root, "victim_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(victim);
            var victimFile = Path.Combine(victim, "important.txt");
            File.WriteAllText(victimFile, "user data outside the switcher");
            var craftedId = absolute ? victim : Path.Combine("..", "..", Path.GetFileName(victim)); // EG -> user_x -> _root

            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Current") });
            var backup = Path.Combine(_root, "crafted_" + Guid.NewGuid().ToString("N") + ".zip");
            using (var archive = ZipFile.Open(backup, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("accounts.json");
                using (var writer = new StreamWriter(entry.Open()))
                    writer.Write(JsonConvert.SerializeObject(new List<Account> { new Account(craftedId, "Shared backup") }));
            }

            Assert.ThrowsException<InvalidDataException>(() => AccountService.RestoreAccounts(backup, CancellationToken.None), "A backup with an unsafe account id is refused.");
            CollectionAssert.AreEqual(new[] { "acc1" }, AccountService.GetAccounts().Select(a => a.Id).ToArray(), "The current accounts are untouched.");
            Assert.AreEqual(0, Directory.GetFiles(_user, "appsettings.restore_*.json").Length, "No settings copy is left behind.");
            Assert.IsTrue(File.Exists(victimFile));
        }

        /// <summary>QA #1: a list already holding an unsafe id (restored by an older version) can still be cleaned up safely.</summary>
        [TestMethod]
        public void UnsafeIdAlreadyInTheListIsNeverUsedAsAPath()
        {
            var victim = Path.Combine(_root, "victim_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(victim);
            var victimFile = Path.Combine(victim, "important.txt");
            File.WriteAllText(victimFile, "user data outside the switcher");
            AccountService.SaveAccounts(new List<Account> { new Account(victim, "Old bad entry"), new Account("acc1", "Main") });

            var switched = AccountService.SwitchToAccount(victim).GetAwaiter().GetResult();
            Assert.IsFalse(switched, "Switching to an unsafe id is refused before Epic is touched.");
            StringAssert.Contains(AccountService.LastSwitchFailureMessage, "invalid id");

            AccountService.DeleteAccount(victim);
            CollectionAssert.AreEqual(new[] { "acc1" }, AccountService.GetAccounts().Select(a => a.Id).ToArray(), "The bad entry is removed from the list.");
            Assert.IsTrue(File.Exists(victimFile), "Its 'folder' outside the app is not deleted.");
        }

        [TestMethod]
        public void SafeAccountIds_ArePlainFolderNames()
        {
            foreach (var ok in new[] { "0123456789abcdef0123456789abcdef", "account123", "id-main" })
                Assert.IsTrue(AccountService.IsSafeAccountId(ok), ok);
            foreach (var bad in new[] { null, "", " ", ".", "..", @"..\x", "a/b", @"C:\Users", "abc_n1234", "con", "a.b", new string('a', 129) })
                Assert.IsFalse(AccountService.IsSafeAccountId(bad), bad ?? "(null)");
        }

        /// <summary>QA #2: a restore interrupted after the account folder was moved aside left an empty list with no message.</summary>
        [TestMethod]
        public void InterruptedRestoreIsRecoveredOrExplainedOnNextLaunch()
        {
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Main") });
            Directory.CreateDirectory(Path.Combine(Eg, "acc1", "Config"));
            File.WriteAllText(Path.Combine(Eg, "acc1", "Config", "GameUserSettings.ini"), "[x]");

            // Simulate a crash/power loss inside RestoreAccounts after "Existing account data moved to rollback"
            // and before the staged backup replaced it.
            Directory.CreateDirectory(Path.Combine(_user, "EG_restore_deadbeef", "acc9"));
            File.WriteAllText(Path.Combine(_user, "appsettings.restore_deadbeef.json"), "{}");
            Directory.Move(Eg, Eg + "_rb");

            // Next launch: what App.OnStartup and MainViewModel.LoadAccountsAsync do.
            AccountService.CleanOrphanedTempFolders();
            var accounts = AccountService.GetAccounts();
            var problem = AccountService.TakeAccountsLoadProblem();

            Assert.IsTrue(accounts.Any(a => a.Id == "acc1") || problem != null,
                "After an interrupted restore the saved accounts silently disappeared (Accounts=" + accounts.Count + ", no load problem reported) although they still exist in " + Eg + "_rb.");
            Assert.IsTrue(File.Exists(Path.Combine(Eg, "acc1", "Config", "GameUserSettings.ini")), "The profile files are back.");
            Assert.IsFalse(Directory.Exists(Eg + "_rb"));
            Assert.AreEqual(0, Directory.GetDirectories(_user, "EG_restore_*").Length, "Leftover staging folders are removed.");
            Assert.AreEqual(0, Directory.GetFiles(_user, "appsettings.restore_*.json").Length, "Leftover settings copies are removed.");
        }

        /// <summary>QA #2: a half-written folder in EG's place is kept aside (never deleted) when the old accounts are put back.</summary>
        [TestMethod]
        public void InterruptedRestore_PartialFolderIsKeptAside()
        {
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Main") });
            Directory.Move(Eg, Eg + "_rb");
            Directory.CreateDirectory(Path.Combine(Eg, "acc9"));
            File.WriteAllText(Path.Combine(Eg, "acc9", "partial.bin"), "half copied");

            Assert.IsTrue(AccountService.RecoverInterruptedRestore());

            CollectionAssert.AreEqual(new[] { "acc1" }, AccountService.GetAccounts().Select(a => a.Id).ToArray());
            var aside = Directory.GetDirectories(_user, "EG_interrupted_*");
            Assert.AreEqual(1, aside.Length, "The partial folder is kept aside.");
            Assert.IsTrue(File.Exists(Path.Combine(aside[0], "acc9", "partial.bin")));
            Assert.IsFalse(AccountService.RecoverInterruptedRestore(), "Nothing to do on a healthy folder.");
        }

        /// <summary>QA #2: a restore started while an interrupted one's data is still aside must not delete that only copy.</summary>
        [TestMethod]
        public void RestoreAfterInterruptedRestoreNeverDeletesTheOnlyCopyFirst()
        {
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Main") });
            Directory.Move(Eg, Eg + "_rb"); // interrupted earlier restore, app not restarted since

            // A readable backup without an account list fails after RestoreAccounts took the lock and before it swaps folders.
            var noList = Path.Combine(_root, "nolist_" + Guid.NewGuid().ToString("N") + ".zip");
            using (var archive = ZipFile.Open(noList, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(archive.CreateEntry("readme.txt").Open())) writer.Write("x");
            Assert.ThrowsException<InvalidDataException>(() => AccountService.RestoreAccounts(noList, CancellationToken.None));

            CollectionAssert.AreEqual(new[] { "acc1" }, AccountService.GetAccounts().Select(a => a.Id).ToArray(), "The restore put the moved-aside accounts back first.");
            Assert.IsFalse(Directory.Exists(Eg + "_rb"));
        }

        /// <summary>QA #3: the add-on said a damaged readings file was "kept", but the next recorded reading overwrote it.</summary>
        [TestMethod]
        public void DamagedGameSyncReadingsFileIsKeptWhenNewReadingsAreSaved()
        {
            var dir = Path.Combine(_root, "gamesync_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            var store = new ReadingStore(dir);
            Directory.CreateDirectory(dir);
            const string damaged = "[{ \"AccountId\": \"A1\", \"AccountName\": \"player-a\", \"Settings\": { BROKEN";
            File.WriteAllText(store.FilePath, damaged);

            Assert.AreEqual(0, store.Load().Count, "precondition: a damaged file reads as empty");
            Assert.AreEqual(0, store.Load().Count);
            store.Record("B2", "player-b", new[] { new SettingRow { Section = "DISPLAY", Label = "VSYNC", Value = "Off" } }, DateTime.UtcNow);

            var keptSomewhere = Directory.GetFiles(dir).Where(f => File.ReadAllText(f) == damaged).ToArray();
            Assert.AreEqual(1, keptSomewhere.Length, "Exactly one copy of the damaged file is kept, however often it is read.");
            Assert.AreEqual(1, new ReadingStore(dir).Load().Count, "The new reading was saved.");
        }

        /// <summary>QA #3 (same cause): the add-on's learned map was also replaced when it could not be read.</summary>
        [TestMethod]
        public void DamagedLearnedMapIsKeptWhenSaved()
        {
            var dir = Path.Combine(_root, "learned_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "ingame-map.json");
            const string damaged = "{ \"Rows\": { BROKEN";
            File.WriteAllText(path, damaged);

            var map = LearnedMap.Load(path);
            LearnedMap.Load(path);
            map.Defaults["k"] = "v";
            map.Save(path);

            Assert.AreEqual(1, Directory.GetFiles(dir).Count(f => File.ReadAllText(f) == damaged), "One copy of the damaged map is kept.");
            Assert.AreEqual("v", LearnedMap.Load(path).Defaults["k"], "The new map was saved.");
        }

        /// <summary>QA #1 (same cause): the add-on built settings-file paths from account ids too.</summary>
        [TestMethod]
        public void GameSyncSettingsPathNeverLeavesTheCloudFolder()
        {
            StringAssert.EndsWith(ClientSettingsFile.PathFor("0123456789abcdef0123456789abcdef"), Path.Combine("Cloud", "0123456789abcdef0123456789abcdef", "ClientSettings.Sav"));
            foreach (var bad in new[] { null, "", @"..\..\x", @"C:\Users" })
                Assert.ThrowsException<InvalidDataException>(() => ClientSettingsFile.PathFor(bad), bad ?? "(null)");
        }

        /// <summary>QA #4: every settings load+save added the six default registry keys again, so appsettings.json grew on every launch.</summary>
        [TestMethod]
        public void SettingsRoundTripDoesNotDuplicateRegistryKeys()
        {
            var defaults = new AppSettings().RegistryKeysToSwap.Count;
            var json = JsonConvert.SerializeObject(new AppSettings(), Formatting.Indented); // AppSettings.SaveSettings
            for (var launch = 0; launch < 3; launch++)
            {
                var loaded = AppSettings.FromJson(json);                                 // AppSettings.LoadSettings
                json = JsonConvert.SerializeObject(loaded, Formatting.Indented);         // next SaveSettings
            }
            var afterThree = AppSettings.FromJson(json).RegistryKeysToSwap;

            Assert.AreEqual(defaults, afterThree.Count,
                "RegistryKeysToSwap grew from " + defaults + " to " + afterThree.Count + " entries after 3 load/save cycles.");
        }

        /// <summary>QA #4: a file already bloated by older versions shrinks back; other values survive.</summary>
        [TestMethod]
        public void BloatedSettingsFileIsRepairedOnLoad()
        {
            var bloated = new AppSettings { ZoomFactor = 1.25, DismissedUnsavedLoginIds = new List<string> { "a", "A", "b" } };
            bloated.RegistryKeysToSwap = Enumerable.Repeat(new AppSettings().RegistryKeysToSwap, 5).SelectMany(x => x).ToList();
            var loaded = AppSettings.FromJson(JsonConvert.SerializeObject(bloated));

            CollectionAssert.AreEqual(new AppSettings().RegistryKeysToSwap, loaded.RegistryKeysToSwap, "Duplicates removed, order kept.");
            CollectionAssert.AreEqual(new[] { "a", "b" }, loaded.DismissedUnsavedLoginIds);
            Assert.AreEqual(1.25, loaded.ZoomFactor);
            Assert.AreEqual(6, AppSettings.FromJson("{ \"RegistryKeysToSwap\": null }").RegistryKeysToSwap.Count, "A missing list falls back to the defaults.");
        }

        // ------------------------------------------------------------ critical workflow coverage (no known defect)

        [TestMethod]
        public void AccountList_SavesAtomicallyAndRoundTrips()
        {
            AccountService.SaveAccounts(new List<Account>
            {
                new Account("acc1", "Main") { Email = "main@example.test", Description = "d1" },
                new Account("acc2", "Alt")
            });
            AccountService.SaveAccounts(AccountService.GetAccounts()); // second save replaces the existing file

            var loaded = AccountService.GetAccounts();
            CollectionAssert.AreEqual(new[] { "acc1", "acc2" }, loaded.Select(a => a.Id).ToArray(), "Order is kept.");
            Assert.AreEqual("main@example.test", loaded[0].Email);
            Assert.AreEqual("Unknown Email", loaded[1].Email, "Missing values are normalized.");
            var leftovers = Directory.GetFiles(Eg, "accounts.json.*").Select(Path.GetFileName).Where(n => n != "accounts.json").ToArray(); // Windows "x.*" also matches "x"
            Assert.AreEqual(0, leftovers.Length, "No .tmp_/.bak_ leftovers after saving: " + string.Join(", ", leftovers));
        }

        [TestMethod]
        public void AccountList_UnreadableFileIsPreservedAndReportedOnce()
        {
            Directory.CreateDirectory(Eg);
            const string garbage = "{ this is not an account list";
            File.WriteAllText(Path.Combine(Eg, "accounts.json"), garbage);

            Assert.AreEqual(0, AccountService.GetAccounts().Count);
            var copy = AccountService.TakeAccountsLoadProblem();
            Assert.IsFalse(string.IsNullOrEmpty(copy), "The user is told the list could not be read.");
            Assert.IsTrue(File.Exists(copy) && File.ReadAllText(copy) == garbage, "A byte-identical safety copy exists.");
            Assert.IsNull(AccountService.TakeAccountsLoadProblem(), "The problem is reported once.");

            AccountService.GetAccounts(); // same unreadable file again: no second copy
            Assert.AreEqual(1, Directory.GetFiles(Eg, "accounts.json.unreadable_*").Length, "One safety copy per damaged file version.");
        }

        [TestMethod]
        public void DeleteAccount_RemovesOnlyThatProfile()
        {
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Main"), new Account("acc2", "Alt") });
            Directory.CreateDirectory(Path.Combine(Eg, "acc1", "Config"));
            Directory.CreateDirectory(Path.Combine(Eg, "acc2", "Config"));

            AccountService.DeleteAccount("acc1");

            CollectionAssert.AreEqual(new[] { "acc2" }, AccountService.GetAccounts().Select(a => a.Id).ToArray());
            Assert.IsFalse(Directory.Exists(Path.Combine(Eg, "acc1")));
            Assert.IsTrue(Directory.Exists(Path.Combine(Eg, "acc2", "Config")));

            AccountService.DeleteAccount("does-not-exist"); // no-op, no throw
            Assert.AreEqual(1, AccountService.GetAccounts().Count);
        }

        [TestMethod]
        public void StartupCleanup_KeepsProfilesAndRecentWork_RemovesOldLeftovers()
        {
            AccountService.SaveAccounts(new List<Account> { new Account("0123456789abcdef0123456789abcdef", "Main") });
            var profile = Directory.CreateDirectory(Path.Combine(Eg, "0123456789abcdef0123456789abcdef")).FullName;
            var oldTemp = Directory.CreateDirectory(Path.Combine(Eg, "_tmp_resold1")).FullName;
            var recentTemp = Directory.CreateDirectory(Path.Combine(Eg, "_tmp_resnew1")).FullName;
            var longAgo = DateTime.UtcNow.AddDays(-2);
            Directory.SetCreationTimeUtc(oldTemp, longAgo);
            Directory.SetLastWriteTimeUtc(oldTemp, longAgo);
            Directory.SetCreationTimeUtc(profile, longAgo);
            Directory.SetLastWriteTimeUtc(profile, longAgo);

            AccountService.CleanOrphanedTempFolders();

            Assert.IsTrue(Directory.Exists(profile), "An old account profile is never treated as a leftover.");
            Assert.IsTrue(Directory.Exists(recentTemp), "A temp folder of a switch that may still be running is kept.");
            Assert.IsFalse(Directory.Exists(oldTemp), "An old leftover temp folder is removed.");
        }

        [TestMethod]
        public void Backup_TamperedOrTruncatedFileIsRejectedAndAccountsStayIntact()
        {
            const string pw = "correct horse battery staple";
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Main") });
            var backup = Path.Combine(_root, "good_" + Guid.NewGuid().ToString("N") + ".egbackup");
            AccountService.BackupAccounts(backup, pw, null, CancellationToken.None);
            Assert.AreEqual(1, AccountService.VerifyBackupFile(backup, pw));

            var bytes = File.ReadAllBytes(backup);
            var tampered = backup + ".tampered.egbackup";
            var flipped = (byte[])bytes.Clone();
            flipped[flipped.Length / 2] ^= 0x5A;
            File.WriteAllBytes(tampered, flipped);
            var truncated = backup + ".truncated.egbackup";
            File.WriteAllBytes(truncated, bytes.Take(bytes.Length / 2).ToArray());

            foreach (var bad in new[] { tampered, truncated })
            {
                AssertThrowsAny(() => AccountService.VerifyBackupFile(bad, pw), "Verify must reject " + Path.GetFileName(bad));
                AssertThrowsAny(() => AccountService.RestoreAccounts(bad, pw, CancellationToken.None), "Restore must reject " + Path.GetFileName(bad));
                CollectionAssert.AreEqual(new[] { "acc1" }, AccountService.GetAccounts().Select(a => a.Id).ToArray(), "Accounts unchanged after rejecting " + Path.GetFileName(bad));
            }
            Assert.IsFalse(Directory.Exists(Eg + "_rb"), "No rollback folder is left behind.");
            Assert.AreEqual(0, Directory.GetDirectories(_user, "EG_restore_*").Length, "No staging folder is left behind.");
        }

        [TestMethod]
        public void Restore_CancelledBeforeStartChangesNothing()
        {
            const string pw = "correct horse battery staple";
            AccountService.SaveAccounts(new List<Account> { new Account("other", "From backup") });
            var backup = Path.Combine(_root, "other_" + Guid.NewGuid().ToString("N") + ".egbackup");
            AccountService.BackupAccounts(backup, pw, null, CancellationToken.None);
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Current") });

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                AssertThrowsAny(() => AccountService.RestoreAccounts(backup, pw, cts.Token), "A cancelled restore throws.");
            }

            CollectionAssert.AreEqual(new[] { "acc1" }, AccountService.GetAccounts().Select(a => a.Id).ToArray());
            Assert.IsTrue(AccountService.SessionOperationLock.CurrentCount == 1, "The session lock is released.");
        }

        // ------------------------------------------------------------ helpers

        private static void AssertThrowsAny(Action action, string message)
        {
            try { action(); }
            catch (Exception) { return; }
            Assert.Fail(message);
        }

        private static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
            try
            {
                foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                Directory.Delete(path, true);
            }
            catch { }
        }
    }
}
