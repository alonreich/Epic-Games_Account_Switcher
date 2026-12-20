using System;
using System.IO;
using System.Reflection;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class NewLauncherTests
    {
        private const string IdA = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
        private const string IdB = "fedcba98765432100123456789abcdef";

        private static string Line(string category, string extra = "") =>
            "2026-12-09T10:00:43.779324Z  INFO eglv2_lib::auth::session_restore: src\\auth\\session_restore.rs:76: message " + extra + " category=" + category;

        private string _root;

        [TestInitialize]
        public void Init()
        {
            _root = Path.Combine(Path.GetTempPath(), "EGAS_NewLauncherTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TestCleanup]
        public void Cleanup()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [TestMethod]
        public void NewLauncherUsesItsOwnLoggingSettings()
        {
            var inherited = Environment.GetEnvironmentVariable("RUST_LOG");
            try
            {
                Environment.SetEnvironmentVariable("RUST_LOG", "warn");
                var start = EpicLauncherV2.CreateLaunchStartInfo("EpicGamesLauncher.exe");
                Assert.IsFalse(start.UseShellExecute);
                Assert.IsFalse(start.Environment.ContainsKey("RUST_LOG"));
                Assert.AreEqual("warn", Environment.GetEnvironmentVariable("RUST_LOG"));
            }
            finally { Environment.SetEnvironmentVariable("RUST_LOG", inherited); }
        }

        [TestMethod]
        public void Parse_RestoredSessionNamesTheFullId()
        {
            var state = LauncherLog.Parse(new[]
            {
                Line("App.Startup.Began"),
                Line("Auth.Restore.Started"),
                Line("Auth.Restore.Succeeded", "account_id=" + IdA.ToUpperInvariant() + " duration_ms=2"),
            });
            Assert.IsTrue(state.IsNewLauncherLog);
            Assert.AreEqual(IdA, state.AccountId);
            Assert.AreEqual("0a1...8f9", state.ShortAccountId);
            Assert.IsTrue(state.IsSignedIn);
            Assert.IsTrue(state.Names(IdA));
            Assert.IsFalse(state.Names(IdB));
        }

        [TestMethod]
        public void Parse_NoStoredSignInIsSignedOutUntilSomeoneSignsIn()
        {
            var lines = new[]
            {
                Line("App.Startup.Began"),
                Line("Auth.Restore.NoToken"),
            };
            var state = LauncherLog.Parse(lines);
            Assert.AreEqual(false, state.LoggedIn);
            Assert.IsFalse(state.HasIdentity);

            state = LauncherLog.Parse(new[]
            {
                lines[0], lines[1],
                "2026-12-09T10:01:10.000000Z  INFO eglv2_lib::commands::auth: OAuth sign-in successful account_id=" + IdB + " category=Auth.SignInTokensReceived",
            });
            Assert.IsTrue(state.IsSignedIn);
            Assert.AreEqual(IdB, state.AccountId);
        }

        [TestMethod]
        public void Parse_FrontendUnauthenticatedAndSignOutCountAsSignedOut()
        {
            var polled = "2026-12-09T10:00:44.000000Z  INFO frontend: src\\commands\\frontend_log.rs:529: [Auth.InitialStatePolled] polled initial auth state {\"hasAccount\":false} category=Auth.InitialStatePolled status=\"unauthenticated\"";
            Assert.AreEqual(false, LauncherLog.Parse(new[] { Line("App.Startup.Began"), polled }).LoggedIn);

            var state = LauncherLog.Parse(new[] { Line("Auth.Restore.Succeeded", "account_id=" + IdA), Line("Auth.SignedOut") });
            Assert.AreEqual(false, state.LoggedIn);
            Assert.IsFalse(state.IsSignedIn, "Signing out after a sign-in leaves nobody signed in.");
        }

        [TestMethod]
        public void Parse_FrontendAuthenticatedEventNamesTheAccount()
        {
            var line = "2026-12-09T10:00:44.000000Z  INFO frontend: src\\commands\\frontend_log.rs:529: [Auth.Authenticated] auth-state-changed=authenticated {\"accountId\":\"" + IdA + "\",\"hasEmail\":true} category=Auth.Authenticated phase=\"signing-in\"";
            var state = LauncherLog.Parse(new[] { Line("App.Startup.Began"), line });
            Assert.AreEqual(IdA, state.AccountId);
            Assert.IsTrue(state.IsSignedIn);
        }

        [TestMethod]
        public void Parse_ShortEosIdsInTheNewLogNeverReplaceTheFullId()
        {
            var state = LauncherLog.Parse(new[]
            {
                Line("Auth.Restore.Succeeded", "account_id=" + IdA),
                "2026-12-09T10:00:45.124442Z  INFO eos_sdk_internal: src\\eos\\logging.rs:102: [EOS SDK] ContinueLogin FEpicAccountSession EpicAccountId=fed...def category=LogEOSAuth",
            });
            Assert.AreEqual(IdA, state.AccountId);
            Assert.IsTrue(state.Names(IdA));
        }

        [TestMethod]
        public void Parse_OtherAuthEventsWithAnIdDoNotSignIn()
        {
            var state = LauncherLog.Parse(new[]
            {
                Line("Auth.Restore.NoToken"),
                Line("Auth.Token.ExchangeSucceeded", "account_id=" + IdB),
            });
            Assert.IsFalse(state.HasIdentity);
            Assert.AreEqual(false, state.LoggedIn);
        }

        [TestMethod]
        public void Parse_OldLauncherLogStillWorks()
        {
            var state = LauncherLog.Parse(new[] { "LogEOS: Login succeeded EpicAccountId=[0A1...8F9]", "LogEOSSDK: [EOS SDK: LoggedIn]" });
            Assert.IsFalse(state.IsNewLauncherLog);
            Assert.IsNull(state.AccountId);
            Assert.IsTrue(state.IsSignedIn);
            Assert.IsTrue(state.Names(IdA));
        }

        [TestMethod]
        public void ReadFile_ReadsOnlyWholeLinesAndThenWhatWasAppended()
        {
            var log = Path.Combine(_root, "EpicGamesLauncher_2026-12-09_10-00-43.log");
            File.WriteAllText(log, Line("Auth.Restore.NoToken") + "\n" + Line("Auth.Restore.Succeeded", "account_id=" + IdA));
            var first = LauncherLog.ReadFile(log);
            Assert.AreEqual(false, first.LoggedIn, "The unfinished last line is not read yet.");

            File.AppendAllText(log, "\n" + Line("App.Window.Shown") + "\n");
            var second = LauncherLog.ReadFile(log);
            Assert.IsTrue(second.IsSignedIn);
            Assert.AreEqual(IdA, second.AccountId);
        }

        private static long Ms(DateTime utc) => new DateTimeOffset(utc).ToUnixTimeMilliseconds();

        private static string AuthJson(bool withTokens, DateTime writtenUtc) =>
            "{\"prod\":{\"account_info\":{\"email\":\"user@example.com\",\"display_name\":\"Player-A1\",\"cached_at_ms\":" + Ms(writtenUtc) + "}," +
            "\"written_at_ms\":" + Ms(writtenUtc) + ",\"issued_at_ms\":" + Ms(writtenUtc.AddHours(-1)) + "," +
            "\"encrypted_tokens\":" + (withTokens ? "{\"data\":\"AQAAANCMnd8BFdERjHoAwE/Cl+s=\",\"scheme\":\"dpapi\",\"v\":1}" : "null") + "}}";

        [TestMethod]
        public void ParseAuth_ReadsIdentityAndAgeButNeverNeedsTheTokens()
        {
            var written = new DateTime(2026, 12, 9, 10, 0, 43, DateTimeKind.Utc);
            var info = EpicLauncherV2.ParseAuth(AuthJson(true, written));
            Assert.IsTrue(info.HasSession);
            Assert.AreEqual("user@example.com", info.Email);
            Assert.AreEqual("Player-A1", info.DisplayName);
            Assert.AreEqual(written, info.LastWrittenUtc);

            var signedOut = EpicLauncherV2.ParseAuth(AuthJson(false, written));
            Assert.IsFalse(signedOut.HasSession);
            Assert.IsNotNull(signedOut.Problem);

            Assert.IsFalse(EpicLauncherV2.ParseAuth("not json").HasSession);
            Assert.IsFalse(EpicLauncherV2.ParseAuth("").HasSession);
            Assert.IsFalse(EpicLauncherV2.ParseAuth("{}").HasSession);
        }

        [TestMethod]
        public void TokensInCredentialManager_CountAsASignIn()
        {
            var written = new DateTime(2026, 12, 9, 15, 26, 23, DateTimeKind.Utc);
            var info = EpicLauncherV2.ParseAuth(AuthJson(false, written));
            Assert.IsFalse(info.HasSession);
            Assert.IsTrue(info.HasAccountInfo);

            var withCredential = EpicLauncherV2.WithCredentialStore(EpicLauncherV2.ParseAuth(AuthJson(false, written)), true, written.AddMinutes(1));
            Assert.IsTrue(withCredential.HasSession);
            Assert.IsTrue(withCredential.TokensInCredentialManager);
            Assert.AreEqual(written.AddMinutes(1), withCredential.LastWrittenUtc);

            var noCredential = EpicLauncherV2.WithCredentialStore(EpicLauncherV2.ParseAuth(AuthJson(false, written)), false, null);
            Assert.IsFalse(noCredential.HasSession, "Account info alone is no sign-in.");

            var signedOut = EpicLauncherV2.WithCredentialStore(EpicLauncherV2.ParseAuth("{\"prod\":{\"account_info\":null,\"encrypted_tokens\":null}}"), true, written);
            Assert.IsFalse(signedOut.HasSession, "A credential left behind does not make a signed-out auth.json a sign-in.");

            var sealedInFile = EpicLauncherV2.WithCredentialStore(EpicLauncherV2.ParseAuth(AuthJson(true, written)), false, null);
            Assert.IsTrue(sealedInFile.HasSession);
            Assert.IsFalse(sealedInFile.TokensInCredentialManager);
        }

        [TestMethod]
        public void SavedProfile_WithTokensInCredentialManagerIsJudgedByTheOwnerFile()
        {
            var profile = Path.Combine(_root, IdB);
            var v2 = Path.Combine(profile, EpicLauncherV2.ProfileFolderName);
            Directory.CreateDirectory(Path.Combine(v2, "auth"));
            File.WriteAllText(Path.Combine(v2, "auth", "auth.json"), AuthJson(false, DateTime.UtcNow));

            EpicLauncherV2.WriteProfileOwner(v2, IdB);
            Assert.IsFalse(IsValid(Validate(profile, IdB)), "Without the Credential Manager note the copy has no tokens.");

            EpicLauncherV2.WriteProfileOwner(v2, IdB, true, DateTime.UtcNow);
            Assert.IsTrue(IsValid(Validate(profile, IdB)));
            var owner = EpicLauncherV2.ReadProfileOwnerInfo(v2);
            Assert.AreEqual(IdB, owner.AccountId);
            Assert.IsTrue(owner.TokensInCredentialManager);

            File.WriteAllText(Path.Combine(v2, EpicLauncherV2.ProfileOwnerFileName), "{\"AccountId\":\"" + IdB + "\",\"SavedUtc\":\"2026-12-09T10:00:00Z\"}");
            Assert.AreEqual(IdB, EpicLauncherV2.ReadProfileOwner(v2), "Owner files written before this change still read.");
        }

        [TestMethod]
        public void HeldCredentials_RoundTripSealedForTheUser()
        {
            var path = Path.Combine(_root, "credentials.sealed");
            var list = new System.Collections.Generic.List<CredentialService.SavedCredential>
            {
                new CredentialService.SavedCredential { TargetName = "example.com.epicgames.test", UserName = "Player-A1", Blob = new byte[] { 1, 2, 3 }, Type = 1, Persist = 2 }
            };
            CredentialService.SaveProtected(list, path);
            CollectionAssert.AreNotEqual(System.Text.Encoding.UTF8.GetBytes("example.com.epicgames.test"), File.ReadAllBytes(path));
            Assert.IsFalse(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("example.com.epicgames.test"), "The file is sealed, not plain JSON.");
            var back = CredentialService.LoadProtected(path);
            Assert.AreEqual(1, back.Count);
            Assert.AreEqual("example.com.epicgames.test", back[0].TargetName);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, back[0].Blob);
            Assert.IsNull(CredentialService.LoadProtected(Path.Combine(_root, "missing.sealed")));
        }

        [TestMethod]
        public void IsUsable_FollowsTheMaximumAge()
        {
            var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            string message;
            Assert.IsTrue(EpicLauncherV2.IsUsable(EpicLauncherV2.ParseAuth(AuthJson(true, now.AddDays(-2))), 30, now, out message), message);
            Assert.IsFalse(EpicLauncherV2.IsUsable(EpicLauncherV2.ParseAuth(AuthJson(true, now.AddDays(-31))), 30, now, out message));
            Assert.IsFalse(EpicLauncherV2.IsUsable(EpicLauncherV2.ParseAuth(AuthJson(false, now)), 30, now, out message));
            Assert.IsFalse(EpicLauncherV2.IsUsable(null, 30, now, out message));
        }

        [TestMethod]
        public void SessionOwner_NewestEvidenceWins()
        {
            var t0 = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
            var record = new EpicLauncherV2.SessionRecord { AccountId = IdA, WrittenUtc = t0 };
            var logB = LauncherLog.Parse(new[] { Line("Auth.Restore.Succeeded", "account_id=" + IdB) });

            var answer = EpicLauncherV2.ResolveSessionOwner(true, record, logB, t0.AddMinutes(5));
            Assert.IsTrue(answer.Known);
            Assert.AreEqual(IdB, answer.AccountId, "The user signed in to another account in the launcher after the switch.");

            answer = EpicLauncherV2.ResolveSessionOwner(true, record, logB, t0.AddMinutes(-5));
            Assert.AreEqual(IdA, answer.AccountId, "A log from before the switch proves nothing about the restored sign-in.");

            var signedOut = LauncherLog.Parse(new[] { Line("Auth.Restore.NoToken") });
            answer = EpicLauncherV2.ResolveSessionOwner(false, record, signedOut, t0.AddMinutes(5));
            Assert.IsTrue(answer.Known);
            Assert.IsNull(answer.AccountId);
        }

        [TestMethod]
        public void SessionOwner_WaitingForSignInAndEmptyFolder()
        {
            var t0 = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
            var waiting = new EpicLauncherV2.SessionRecord { AccountId = IdA, WrittenUtc = t0, AwaitingSignIn = true };
            Assert.AreEqual(IdA, EpicLauncherV2.ResolveSessionOwner(false, waiting, null, null).AccountId, "Switched to an account that still needs its one sign-in.");

            var restored = new EpicLauncherV2.SessionRecord { AccountId = IdA, WrittenUtc = t0 };
            var gone = EpicLauncherV2.ResolveSessionOwner(false, restored, null, null);
            Assert.IsTrue(gone.Known);
            Assert.IsNull(gone.AccountId, "A restored sign-in that is gone again names nobody.");

            var empty = EpicLauncherV2.ResolveSessionOwner(false, null, null, null);
            Assert.IsTrue(empty.Known);
            Assert.IsNull(empty.AccountId);

            Assert.IsFalse(EpicLauncherV2.ResolveSessionOwner(true, null, null, null).Known, "A sign-in nobody can name: fall back to older hints.");
        }

        [TestMethod]
        public void Executable_RecognisesTheNewLauncher()
        {
            Assert.AreEqual(@"D:\Apps\Epic Games\Launcher\EpicGamesLauncher.exe",
                EpicLauncherV2.ExtractExecutable("\"D:\\Apps\\Epic Games\\Launcher\\EpicGamesLauncher.exe\" \"%1\""));
            Assert.AreEqual(@"C:\Epic\EpicGamesLauncher.exe", EpicLauncherV2.ExtractExecutable(@"C:\Epic\EpicGamesLauncher.exe %1"));
            Assert.IsNull(EpicLauncherV2.ExtractExecutable(""));
            Assert.IsTrue(EpicLauncherV2.IsNewLauncherExecutable(@"D:\Apps\Epic Games\Launcher\EpicGamesLauncher.exe"));
            Assert.IsFalse(EpicLauncherV2.IsNewLauncherExecutable(@"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe"));
        }

        [TestMethod]
        public void CacheFilter_SkipsTheNewLaunchersBrowserCacheButKeepsSignInData()
        {
            Assert.IsTrue(CacheFilter.IsDisposable(@"C:\EG\a1\EGLv2_Data\EBWebView\Default\Cache\Cache_Data\data_1"));
            Assert.IsTrue(CacheFilter.IsDisposable(@"C:\EG\a1\EGLv2_Data\EBWebView\GPUPersistentCache"));
            Assert.IsTrue(CacheFilter.IsDisposable(@"C:\EG\a1\EGLv2_Data\EBWebView\BrowserMetrics-spare.pma"));
            Assert.IsFalse(CacheFilter.IsDisposable(@"C:\EG\a1\EGLv2_Data\EBWebView\Default\Network\Cookies"));
            Assert.IsFalse(CacheFilter.IsDisposable(@"C:\EG\a1\EGLv2_Data\EBWebView\Default\IndexedDB\https_api.epicgames.dev_0.indexeddb.leveldb\000003.log"));
            Assert.IsFalse(CacheFilter.IsDisposable(@"C:\EG\a1\EGLv2_Data\auth\auth.json"));
        }

        private object Validate(string folder, string expectedId)
        {
            var method = typeof(AccountService).GetMethod("ValidateSession", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            return method.Invoke(null, new object[] { folder, expectedId });
        }

        private static bool IsValid(object result) => (bool)result.GetType().GetProperty("IsValid").GetValue(result, null);

        [TestMethod]
        public void SavedProfile_IsJudgedByItsNewLauncherSignIn()
        {
            var profile = Path.Combine(_root, IdA);
            var v2 = Path.Combine(profile, EpicLauncherV2.ProfileFolderName);
            Directory.CreateDirectory(Path.Combine(v2, "auth"));
            File.WriteAllText(Path.Combine(v2, "auth", "auth.json"), AuthJson(true, DateTime.UtcNow));
            EpicLauncherV2.WriteProfileOwner(v2, IdA);

            Assert.IsTrue(IsValid(Validate(profile, IdA)), "Fresh copy of the account's own sign-in; the old launcher's files are not needed.");
            Assert.IsFalse(IsValid(Validate(profile, IdB)), "A copy that belongs to another account is refused.");

            File.WriteAllText(Path.Combine(v2, "auth", "auth.json"), AuthJson(true, DateTime.UtcNow.AddDays(-400)));
            File.SetLastWriteTimeUtc(Path.Combine(v2, "auth", "auth.json"), DateTime.UtcNow.AddDays(-400));
            Assert.IsFalse(IsValid(Validate(profile, IdA)), "A stale copy is refused.");
        }
    }
}
