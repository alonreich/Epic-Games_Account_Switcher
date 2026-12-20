using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    [DoNotParallelize]
    public class SignInRecoveryTests
    {
        private const string IdA = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
        private const string IdB = "fedcba98765432100123456789abcdef";
        private const int Port = 50123;
        private const string Email = "player-a1@example.com";
        private const string Password = "invented-Pass-1";
        private static readonly DateTime Start = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

        private static string LoginUrl(int port = Port, string host = "www.epicgames.com", string path = "/id/login") =>
            "https://" + host + path + "?client_id=invented&state=invented&redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:" + port + "/launcher/authorized");

        private static string Line(double second, string category, string extra = "") =>
            Start.AddSeconds(second).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'") + "  INFO eglv2_lib::auth: src\\auth.rs:1: message " + extra + " category=" + category;

        private sealed class FakeRun : ILauncherRun
        {
            public readonly List<string> Lines = new List<string>();
            public bool IsRunning { get; set; } = true;
            public bool Fresh { get; set; } = true;
            public LauncherSignInEvidence ReadEvidence() => LauncherSignInEvidence.Parse(Lines, Start);
            public bool HasFreshSession() => Fresh;
        }

        private sealed class FakePage
        {
            public string Url = LoginUrl();
            public bool EmailReady = true, PasswordReady = true, ContinueReady = true;
            public string Email, Password;
            public int Submits;
            public Action<FakePage> OnContinue;
        }

        private sealed class FakeSurface : ISignInSurface
        {
            public readonly List<FakePage> Pages = new List<FakePage>();
            public int LauncherPresses, PressAttempts;
            public bool LauncherButtonReady = true;
            public Action BeforeFill;

            public bool PressLauncherSignIn(Func<bool> allowed)
            {
                PressAttempts++;
                if (!LauncherButtonReady || !allowed()) return false;
                LauncherPresses++;
                return true;
            }

            public ISignInPageHandle FindPage(Func<string, bool> accepted)
            {
                var matches = Pages.Where(p => accepted(p.Url)).ToList();
                return matches.Count == 1 ? new Handle(this, matches[0]) : null;
            }

            private sealed class Handle : ISignInPageHandle
            {
                private readonly FakeSurface _surface;
                private readonly FakePage _page;
                public Handle(FakeSurface surface, FakePage page) { _surface = surface; _page = page; }
                public SignInPageState Read() => new SignInPageState { Url = _page.Url, EmailReady = _page.EmailReady, PasswordReady = _page.PasswordReady, ContinueReady = _page.ContinueReady };
                public PageAction Fill(SignInField field, string value, Func<string, bool> allowed)
                {
                    _surface.BeforeFill?.Invoke();
                    if (!allowed(_page.Url)) return PageAction.PageMoved;
                    if (field == SignInField.Email) _page.Email = value; else _page.Password = value;
                    return PageAction.Done;
                }
                public PageAction Continue(Func<string, bool> allowed)
                {
                    if (!allowed(_page.Url)) return PageAction.PageMoved;
                    if (!_page.ContinueReady) return PageAction.Refused;
                    _page.Submits++;
                    _page.OnContinue?.Invoke(_page);
                    return PageAction.Done;
                }
            }
        }

        private FakeRun _run;
        private FakeSurface _surface;
        private SignInAttempt _attempt;
        private List<SignInProgress> _progress;
        private int _secretReads;
        private SignInSecret _secret;

        [TestInitialize]
        public void Init()
        {
            _run = new FakeRun();
            _surface = new FakeSurface();
            _attempt = SignInAttempt.Begin(IdA, Start);
            _progress = new List<SignInProgress>();
            _secretReads = 0;
            _secret = new SignInSecret { Email = Email, Password = Password };
        }

        [TestCleanup]
        public void Cleanup() => _attempt.Cancel();

        private SignInRecovery Recovery(Func<bool> superseded = null) =>
            new SignInRecovery(_attempt, _run, _surface, () => { _secretReads++; return _secret; }, _progress.Add, superseded);

        private void NeedsSignIn(string reason = "Auth.Restore.NoToken")
        {
            _run.Lines.Add(Line(1, "Auth.Restore.Started"));
            _run.Lines.Add(Line(1.1, reason));
            _run.Lines.Add(Line(1.5, "Auth.SignInSurfaceShown"));
        }

        private void BrowserOpened(double second = 4, int port = Port)
        {
            _run.Lines.Add(Line(second, "Auth.BrowserSignInRequested"));
            _run.Lines.Add(Line(second + 0.1, "Auth.Sisu.AwaitingCallback") + " port=" + port);
        }

        private static DateTime At(double second) => Start.AddSeconds(second);

        private static SignInOutcome? Steps(SignInRecovery recovery, double from, double to)
        {
            for (var s = from; s <= to; s += 1)
            {
                var outcome = recovery.Step(At(s));
                if (outcome.HasValue) return outcome;
            }
            return null;
        }

        [TestMethod]
        public void SlowHealthyStart_NeverTouchesTheBrowserOrThePassword()
        {
            _run.Lines.Add(Line(1, "Auth.Restore.Started"));
            _run.Lines.Add(Line(2, "Auth.InitialStatePolled", "status=\"unauthenticated\""));
            _surface.Pages.Add(new FakePage());
            var recovery = Recovery();
            Assert.IsNull(Steps(recovery, 1, 60));
            _run.Lines.Add(Line(61, "Auth.Restore.Succeeded", "account_id=" + IdA));
            Assert.AreEqual(SignInOutcome.SignedIn, recovery.Step(At(62)));
            Assert.IsFalse(recovery.SignInWasRequired);
            Assert.IsFalse(recovery.HasRenewedSession, "A healthy switch must not be captured again.");
            Assert.AreEqual(0, _surface.PressAttempts);
            Assert.AreEqual(0, _secretReads);
        }

        [TestMethod]
        public void TransientSignedOutMessageThenRestore_IsHealthy()
        {
            _run.Lines.Add(Line(1, "Auth.Restore.NoToken"));
            var recovery = Recovery();
            Assert.IsNull(Steps(recovery, 2, 5));
            _run.Lines.Add(Line(5.5, "Auth.Restore.Succeeded", "account_id=" + IdA));
            Assert.AreEqual(SignInOutcome.SignedIn, recovery.Step(At(6)));
            Assert.IsFalse(recovery.HasRenewedSession);
            Assert.AreEqual(0, _surface.PressAttempts);
        }

        [TestMethod]
        public void NetworkTroubleSilenceOrTheSignInPageAlone_DoNotMeanASignInIsNeeded()
        {
            foreach (var category in new[] { "Auth.Restore.AccountTransportFailed", "Auth.Restore.KeyringLocked", "Auth.Restore.AttemptFailed", "Auth.Unauthenticated", "Auth.SignInSurfaceShown" })
                Assert.IsFalse(LauncherSignInEvidence.Parse(new[] { Line(1, category) }, Start).RequiresSignIn(At(60)), category);
            Assert.IsFalse(LauncherSignInEvidence.Parse(new string[0], Start).RequiresSignIn(At(600)));
            Assert.AreEqual(SignInOutcome.StillStarting, Steps(Recovery(), 1, 200));
            Assert.AreEqual(0, _surface.PressAttempts);
        }

        [TestMethod]
        public void MissingOrRejectedSignIn_IsRecognisedOnlyAfterItSettles()
        {
            foreach (var reason in new[] { "Auth.Restore.NoToken", "Auth.Restore.CredentialRejected", "Auth.Restore.AccountRejected" })
            {
                _run.Lines.Clear();
                NeedsSignIn(reason);
                Assert.IsFalse(_run.ReadEvidence().RequiresSignIn(At(2)), reason);
                Assert.IsTrue(_run.ReadEvidence().RequiresSignIn(At(4)), reason);
            }
        }

        [TestMethod]
        public void EvidenceFromAnEarlierRun_IsIgnored()
        {
            _run.Lines.Add(Line(-30, "Auth.SignInTokensReceived", "account_id=" + IdA));
            _run.Lines.Add(Line(-20, "Auth.Restore.NoToken"));
            _run.Lines.Add(Line(-19, "Auth.SignInSurfaceShown"));
            _run.Lines.Add("a line without a time account_id=" + IdA + " category=Auth.Authenticated");
            var evidence = _run.ReadEvidence();
            Assert.IsNull(evidence.SignedInAccountId);
            Assert.IsFalse(evidence.RequiresSignIn(At(10)));
        }

        [TestMethod]
        public void SignInWithVerification_FillsOnceAndWaitsForTheLaunchersProof()
        {
            NeedsSignIn();
            var recovery = Recovery();
            Assert.IsNull(recovery.Step(At(4)));
            Assert.AreEqual(1, _surface.LauncherPresses);
            BrowserOpened(5);
            var page = new FakePage { OnContinue = p => { p.Url = LoginUrl(path: "/id/login/mfa"); p.EmailReady = p.PasswordReady = false; } };
            _surface.Pages.Add(page);
            Assert.IsNull(Steps(recovery, 6, 200));
            Assert.AreEqual(Email, page.Email);
            Assert.AreEqual(Password, page.Password);
            Assert.AreEqual(1, page.Submits);
            Assert.AreEqual(1, _surface.LauncherPresses);
            Assert.AreEqual(SignInProgress.CompleteVerification, _progress.Last());

            _surface.Pages.Clear();
            Assert.IsNull(Steps(recovery, 201, 230), "A page that disappeared proves nothing.");
            _run.Fresh = false;
            _run.Lines.Add(Line(231, "Auth.SignInTokensReceived", "account_id=" + IdA));
            Assert.IsNull(recovery.Step(At(231.1)), "The stored session must be there too.");
            _run.Fresh = true;
            Assert.AreEqual(SignInOutcome.SignedIn, recovery.Step(At(232)));
            Assert.IsTrue(recovery.HasRenewedSession);
        }

        [TestMethod]
        public void SignInWithoutVerification_FinishesTheSameWay()
        {
            NeedsSignIn("Auth.Restore.CredentialRejected");
            BrowserOpened();
            var recovery = Recovery();
            _surface.Pages.Add(new FakePage { OnContinue = p => _run.Lines.Add(Line(8, "Auth.SignInTokensReceived", "account_id=" + IdA)) });
            Assert.AreEqual(SignInOutcome.SignedIn, Steps(recovery, 5, 12));
            Assert.IsTrue(recovery.HasRenewedSession);
        }

        [TestMethod]
        public void EmailFirstPageWithALatePasswordField_SubmitsEachStepOnce()
        {
            NeedsSignIn();
            BrowserOpened();
            var page = new FakePage { PasswordReady = false, OnContinue = p => p.EmailReady = false };
            _surface.Pages.Add(page);
            var recovery = Recovery();
            Assert.IsNull(Steps(recovery, 5, 12));
            Assert.AreEqual(1, page.Submits);
            Assert.IsNull(page.Password);
            page.PasswordReady = true;
            Assert.IsNull(Steps(recovery, 13, 40));
            Assert.AreEqual(2, page.Submits);
            Assert.AreEqual(Password, page.Password);
        }

        [TestMethod]
        public void RefusedPassword_IsNeverSentAgainAndOffersEditPassword()
        {
            NeedsSignIn();
            BrowserOpened();
            var page = new FakePage();
            _surface.Pages.Add(page);
            var recovery = Recovery();
            Assert.IsNull(Steps(recovery, 5, 60));
            Assert.AreEqual(1, page.Submits);
            Assert.AreEqual(SignInProgress.CheckPassword, _progress.Last());

            BrowserOpened(61, Port + 1);
            var second = new FakePage { Url = LoginUrl(Port + 1) };
            _surface.Pages.Add(second);
            Assert.IsNull(Steps(recovery, 62, 90));
            Assert.AreEqual(0, second.Submits, "A new page in the same attempt must not get the password again.");
            Assert.IsNull(second.Password);
            _run.Lines.Add(Line(91, "Auth.SignInTokensReceived", "account_id=" + IdA));
            Assert.AreEqual(SignInOutcome.SignedIn, recovery.Step(At(92)), "The user can still finish by hand.");
        }

        [TestMethod]
        public void MissingPasswordOrUnusableEmail_LeavesThePageToTheUser()
        {
            foreach (var secret in new[] { new SignInSecret { Email = Email, Password = "" }, new SignInSecret { Email = "Main account", Password = Password }, null })
            {
                Cleanup();
                Init();
                _secret = secret;
                NeedsSignIn();
                BrowserOpened();
                var page = new FakePage();
                _surface.Pages.Add(page);
                var recovery = Recovery();
                Assert.IsNull(Steps(recovery, 5, 40));
                Assert.AreEqual(0, page.Submits);
                Assert.IsNull(page.Password);
                Assert.AreEqual(SignInProgress.FinishInBrowser, _progress.Last());
                _run.Lines.Add(Line(41, "Auth.SignInTokensReceived", "account_id=" + IdA));
                Assert.AreEqual(SignInOutcome.SignedIn, recovery.Step(At(42)));
            }
        }

        [TestMethod]
        public void OnlyTheTabOfThisAttemptIsFilled()
        {
            NeedsSignIn();
            BrowserOpened();
            var other = new FakePage { Url = LoginUrl(Port + 7) };
            var plain = new FakePage { Url = "https://www.epicgames.com/id/login" };
            var lookalike = new FakePage { Url = LoginUrl(host: "www.epicgames.com.example.net") };
            _surface.Pages.AddRange(new[] { other, plain, lookalike });
            var recovery = Recovery();
            Assert.IsNull(Steps(recovery, 5, 40));
            Assert.AreEqual(0, _secretReads, "The saved sign-in is only read once the right page is there.");
            var mine = new FakePage();
            _surface.Pages.Add(mine);
            Assert.IsNull(Steps(recovery, 41, 45));
            Assert.AreEqual(1, mine.Submits);
            foreach (var page in new[] { other, plain, lookalike }) Assert.IsNull(page.Password ?? page.Email);
        }

        [TestMethod]
        public void TwoTabsOfTheSameAttempt_AreAmbiguousAndLeftAlone()
        {
            NeedsSignIn();
            BrowserOpened();
            _surface.Pages.AddRange(new[] { new FakePage(), new FakePage() });
            Assert.IsNull(Steps(Recovery(), 5, 40));
            Assert.IsTrue(_surface.Pages.All(p => p.Email == null && p.Password == null && p.Submits == 0));
        }

        [TestMethod]
        public void PageThatNavigatesBetweenCheckAndFill_GetsNothing()
        {
            NeedsSignIn();
            BrowserOpened();
            var page = new FakePage();
            _surface.Pages.Add(page);
            _surface.BeforeFill = () => page.Url = "https://login.example.net/id/login";
            Assert.IsNull(Steps(Recovery(), 5, 20));
            Assert.IsNull(page.Email);
            Assert.IsNull(page.Password);
            Assert.AreEqual(0, page.Submits);
        }

        [TestMethod]
        public void NewAttemptBetweenCheckAndFill_StopsTheOldOne()
        {
            NeedsSignIn();
            BrowserOpened();
            var page = new FakePage();
            _surface.Pages.Add(page);
            SignInAttempt newer = null;
            _surface.BeforeFill = () => newer = newer ?? SignInAttempt.Begin(IdB, At(6));
            Assert.AreEqual(SignInOutcome.Cancelled, Steps(Recovery(), 5, 20));
            Assert.IsNull(page.Email);
            Assert.IsNull(page.Password);
            Assert.IsTrue(newer.IsCurrent);
            newer.Cancel();
        }

        [TestMethod]
        public void LateSuccessAfterCancel_IsNotSaved()
        {
            NeedsSignIn();
            BrowserOpened();
            var recovery = Recovery();
            Assert.IsNull(recovery.Step(At(5)));
            _attempt.Cancel();
            _run.Lines.Add(Line(6, "Auth.SignInTokensReceived", "account_id=" + IdA));
            Assert.AreEqual(SignInOutcome.Cancelled, recovery.Step(At(7)));
            Assert.IsFalse(_attempt.TryClaimCapture());
            Assert.ThrowsException<OperationCanceledException>(() => AccountService.SaveRenewedSignInAsync(_attempt, null, CancellationToken.None).GetAwaiter().GetResult());
        }

        [TestMethod]
        public void EachCredentialStepAndTheSaveCanBeClaimedOnce()
        {
            Assert.IsTrue(_attempt.TryClaimEmail());
            Assert.IsFalse(_attempt.TryClaimEmail());
            Assert.IsTrue(_attempt.TryClaimPassword());
            Assert.IsFalse(_attempt.TryClaimPassword());
            Assert.IsTrue(_attempt.TryClaimCapture());
            Assert.IsFalse(_attempt.TryClaimCapture());
        }

        [TestMethod]
        public void AnotherAccountSigningIn_IsReportedAndNeverCountsAsSuccess()
        {
            NeedsSignIn();
            BrowserOpened();
            var recovery = Recovery();
            Assert.IsNull(recovery.Step(At(5)));
            _run.Lines.Add(Line(6, "Auth.SignInTokensReceived", "account_id=" + IdB));
            Assert.AreEqual(SignInOutcome.WrongAccount, recovery.Step(At(7)));
            Assert.IsFalse(recovery.HasRenewedSession);
        }

        [TestMethod]
        public void ClosedBrowserKeepsWaiting_ClosedLauncherAndTimeLimitEnd()
        {
            NeedsSignIn();
            BrowserOpened();
            var recovery = Recovery();
            Assert.IsNull(Steps(recovery, 5, 300));
            _run.Lines.Add(Line(300, "Auth.Sisu.TimedOut"));
            Assert.IsNull(recovery.Step(At(301)));
            Assert.AreEqual(SignInProgress.PressSignInInEpic, _progress.Last());
            Assert.AreEqual(0, _surface.LauncherPresses, "A page that was already opened is not opened again without the user.");
            Assert.AreEqual(SignInOutcome.TimedOut, Steps(recovery, 302, 700));

            Cleanup();
            Init();
            NeedsSignIn();
            recovery = Recovery();
            Assert.IsNull(recovery.Step(At(4)));
            _run.IsRunning = false;
            Assert.AreEqual(SignInOutcome.LauncherClosed, Steps(recovery, 5, 30));
        }

        [TestMethod]
        public void LauncherButtonThatCannotBePressed_AsksTheUserToPressIt()
        {
            NeedsSignIn();
            _surface.LauncherButtonReady = false;
            Assert.IsNull(Steps(Recovery(), 4, 20));
            Assert.AreEqual(SignInProgress.PressSignInInEpic, _progress.Last());
        }

        [TestMethod]
        public void RunOfTheSettingsAddOn_EndsTheAttempt()
        {
            NeedsSignIn();
            Assert.AreEqual(SignInOutcome.Cancelled, Recovery(() => true).Step(At(4)));
            Assert.IsFalse(_attempt.IsCurrent);
        }

        [TestMethod]
        public void PageRules_AcceptOnlyTheExactEpicOriginAndThisAttemptsCallback()
        {
            Assert.IsTrue(EpicSignInPage.AcceptsCredentials(LoginUrl(), Port));
            Assert.IsTrue(EpicSignInPage.AcceptsCredentials("https://www.epicgames.com/id/login?redirectUrl=" + Uri.EscapeDataString(LoginUrl(path: "/id/authorize")), Port));
            foreach (var bad in new[]
            {
                null, "", "about:blank", "javascript:alert(1)",
                LoginUrl().Replace("https:", "http:"),
                LoginUrl(Port + 1),
                LoginUrl(host: "www.epicgames.com.example.net"),
                LoginUrl(host: "www.epicgames.com@example.net"),
                LoginUrl(host: "user@www.epicgames.com"),
                LoginUrl(host: "www-epicgames.com"),
                LoginUrl(host: "www.epicgames.com:8443"),
                LoginUrl(host: "epicgames.com"),
                LoginUrl(path: "/id/register"),
                LoginUrl(path: "/id/loginx"),
                "https://www.epicgames.com/id/login",
                "https://www.epicgames.com/id/login?redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1.example.net:" + Port + "/launcher/authorized"),
                "https://www.epicgames.com/id/login?redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:" + Port + "/other"),
                LoginUrl() + "&redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:1/launcher/authorized"),
                "https://www.epicgames.com/id/login?redirectUrl=" + Uri.EscapeDataString(LoginUrl(host: "example.net")),
            })
                Assert.IsFalse(EpicSignInPage.AcceptsCredentials(bad, Port), bad ?? "(null)");
            Assert.IsFalse(EpicSignInPage.AcceptsCredentials(LoginUrl(), null));
        }

        [TestMethod]
        public void LauncherRun_ReadsOnlyLogsStartedByThisAttempt()
        {
            var root = Path.Combine(Path.GetTempPath(), "egas_run_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var now = DateTime.UtcNow;
                string At(int seconds, string rest) => now.AddSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'") + " INFO eglv2_lib: x " + rest;
                var old = Path.Combine(root, "EpicGamesLauncher_old.log");
                File.WriteAllText(old, At(5, "account_id=" + IdA + " category=Auth.SignInTokensReceived") + "\r\n");
                File.SetCreationTimeUtc(old, now.AddMinutes(-5));
                var run = new LauncherRun(now.AddSeconds(-1), root);
                Assert.IsNull(run.ReadEvidence().SignedInAccountId);

                var fresh = Path.Combine(root, "EpicGamesLauncher_new.log");
                File.WriteAllText(fresh, At(1, "category=Auth.Restore.NoToken") + "\r\n" + At(2, "account_id=" + IdB + " category=Auth.SignInTok"));
                Assert.IsNotNull(run.ReadEvidence().RefusedUtc);
                Assert.IsNull(run.ReadEvidence().SignedInAccountId);
                File.AppendAllText(fresh, "ensReceived\r\n");
                Assert.AreEqual(IdB, run.ReadEvidence().SignedInAccountId);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
