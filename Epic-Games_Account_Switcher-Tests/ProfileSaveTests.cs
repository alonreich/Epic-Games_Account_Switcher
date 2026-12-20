using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    [DoNotParallelize]
    public class ProfileSaveTests
    {
        private const string IdA = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
        private string _root;
        private string Profiles => Path.Combine(Globals.UserDataFolder, "EG");
        private string Profile => Path.Combine(Profiles, IdA);
        private string AccountsFile => Path.Combine(Profiles, "accounts.json");

        [TestInitialize]
        public void Init()
        {
            _root = Path.Combine(Path.GetTempPath(), "egas_save_" + Guid.NewGuid().ToString("N"));
            Globals.UserDataFolderOverride = Path.Combine(_root, "user");
            Globals.LogFolderOverride = Path.Combine(_root, "logs");
            Directory.CreateDirectory(Profile);
            File.WriteAllText(Path.Combine(Profile, "session.txt"), "old");
            AccountService.SaveAccounts(new List<Account> { new Account(IdA, "Player-A1") { Email = "player-a1@example.com", Description = "main", Password = "invented-Pass-1" } });
        }

        [TestCleanup]
        public void Cleanup()
        {
            Globals.UserDataFolderOverride = null;
            Globals.LogFolderOverride = null;
            try { Directory.Delete(_root, true); } catch { }
        }

        private static void Commit(string prepared, string target, List<Account> accounts, CancellationToken token = default)
        {
            var method = typeof(AccountService).GetMethod("CommitProfileAsync", BindingFlags.NonPublic | BindingFlags.Static);
            ((Task)method.Invoke(null, new object[] { prepared, target, accounts, accounts[0], token })).GetAwaiter().GetResult();
        }

        private string Prepare()
        {
            var prepared = Profile + "_ntest0001";
            Directory.CreateDirectory(prepared);
            File.WriteAllText(Path.Combine(prepared, "session.txt"), "new");
            return prepared;
        }

        private string Session => File.ReadAllText(Path.Combine(Profile, "session.txt"));
        private int Leftovers => Directory.GetDirectories(Profiles).Count(d => Path.GetFileName(d).Contains("_rollback_"));

        [TestMethod]
        public void FinishedSave_ReplacesTheProfileAndKeepsTheCardsDetails()
        {
            Commit(Prepare(), Profile, AccountService.GetAccounts());
            Assert.AreEqual("new", Session);
            Assert.AreEqual(0, Leftovers);
            var saved = AccountService.GetAccounts().Single();
            Assert.AreEqual(File.ReadAllText(Path.Combine(Profile, "save.id")), saved.SavedSessionId);
            Assert.AreEqual("Player-A1", saved.Name);
            Assert.AreEqual("main", saved.Description);
            Assert.AreEqual("invented-Pass-1", saved.Password);
        }

        [TestMethod]
        public void AccountListThatCannotBeWritten_PutsThePreviousProfileBack()
        {
            var accounts = AccountService.GetAccounts();
            var before = File.ReadAllText(AccountsFile);
            using (new FileStream(AccountsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failed = false;
                try { Commit(Prepare(), Profile, accounts); } catch (Exception) { failed = true; }
                Assert.IsTrue(failed, "The save must report the failure.");
            }
            Assert.AreEqual("old", Session);
            Assert.AreEqual(0, Leftovers);
            Assert.AreEqual(before, File.ReadAllText(AccountsFile));
        }

        [TestMethod]
        public void CancelledSave_ChangesNothing()
        {
            Assert.ThrowsException<OperationCanceledException>(() => Commit(Prepare(), Profile, AccountService.GetAccounts(), new CancellationToken(true)));
            Assert.AreEqual("old", Session);
            Assert.IsNull(AccountService.GetAccounts().Single().SavedSessionId);
        }

        [TestMethod]
        public void AppStoppedBeforeTheAccountListWasWritten_IsUndoneAtTheNextStart()
        {
            Directory.Move(Profile, Profile + "_rollback_0123abcd");
            Directory.CreateDirectory(Profile);
            File.WriteAllText(Path.Combine(Profile, "session.txt"), "new");
            File.WriteAllText(Path.Combine(Profile, "save.id"), Guid.NewGuid().ToString("N"));
            AccountService.CleanOrphanedTempFolders();
            Assert.AreEqual("old", Session);
            Assert.AreEqual(0, Leftovers);
        }

        [TestMethod]
        public void AppStoppedAfterTheAccountListWasWritten_KeepsTheNewProfile()
        {
            Commit(Prepare(), Profile, AccountService.GetAccounts());
            var rollback = Profile + "_rollback_0123abcd";
            Directory.CreateDirectory(rollback);
            File.WriteAllText(Path.Combine(rollback, "session.txt"), "old");
            AccountService.CleanOrphanedTempFolders();
            Assert.AreEqual("new", Session);
        }

        [TestMethod]
        public void SavedSignIn_NeedsItsCredentialEntry()
        {
            var v2 = Path.Combine(Profile, EpicLauncherV2.ProfileFolderName);
            EpicLauncherV2.WriteProfileOwner(v2, IdA, true, DateTime.UtcNow);
            var method = typeof(AccountService).GetMethod("HasRequiredCredentials", BindingFlags.NonPublic | BindingFlags.Static);
            bool Has(params CredentialService.SavedCredential[] credentials) => (bool)method.Invoke(null, new object[] { Profile, credentials.ToList() });
            Assert.IsFalse(Has());
            Assert.IsFalse(Has(new CredentialService.SavedCredential { TargetName = "com.epicgames.invented", Blob = new byte[0] }));
            Assert.IsTrue(Has(new CredentialService.SavedCredential { TargetName = "com.epicgames.invented", Blob = new byte[] { 1 } }));
        }

        [TestMethod]
        public void SignInSecret_ComesFromTheSelectedCardOnly()
        {
            var secret = AccountService.ReadSignInSecret(IdA);
            Assert.AreEqual("player-a1@example.com", secret.Email);
            Assert.AreEqual("invented-Pass-1", secret.Password);
            Assert.IsNull(AccountService.ReadSignInSecret("ffffffffffffffffffffffffffffffff"));
        }

        [TestMethod]
        public void SignInSecret_UsesEpicsOwnEmailWhenTheCardHoldsALabel()
        {
            var accounts = AccountService.GetAccounts();
            accounts[0].Email = "my main account";
            AccountService.SaveAccounts(accounts);
            Assert.IsFalse(EpicSignInPage.IsLoginEmail(AccountService.ReadSignInSecret(IdA).Email));
            var auth = Path.Combine(Profile, EpicLauncherV2.ProfileFolderName, "auth");
            Directory.CreateDirectory(auth);
            File.WriteAllText(Path.Combine(auth, "auth.json"), "{\"prod\":{\"account_info\":{\"email\":\"player-a1@example.com\"}}}");
            Assert.AreEqual("player-a1@example.com", AccountService.ReadSignInSecret(IdA).Email);
        }
    }
}
