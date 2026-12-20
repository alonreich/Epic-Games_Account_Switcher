using System;
using System.Threading;
using System.Threading.Tasks;

namespace Epic_Games_Account_Switcher_Globals
{
    public enum SignInOutcome { SignedIn, StillStarting, WrongAccount, Cancelled, TimedOut, LauncherClosed }

    public enum SignInProgress
    {
        StillStarting,
        OpeningSignIn,
        PressSignInInEpic,
        WaitingForBrowser,
        FinishInBrowser,
        CompleteVerification,
        CheckPassword,
        SignedIn
    }

    public enum SignInField { Email, Password }

    public enum PageAction { Done, PageMoved, Refused }

    public sealed class SignInPageState
    {
        public string Url { get; set; }
        public bool EmailReady { get; set; }
        public bool PasswordReady { get; set; }
        public bool ContinueReady { get; set; }
    }

    public interface ISignInPageHandle
    {
        SignInPageState Read();
        PageAction Fill(SignInField field, string value, Func<string, bool> allowed);
        PageAction Continue(Func<string, bool> allowed);
    }

    public interface ISignInSurface
    {
        bool PressLauncherSignIn(Func<bool> allowed);
        ISignInPageHandle FindPage(Func<string, bool> accepted);
    }

    public sealed class SignInSecret
    {
        public string Email { get; set; }
        public string Password { get; set; }
    }

    public sealed class SignInRecovery
    {
        public static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan TotalLimit = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan ClosedLimit = TimeSpan.FromSeconds(15);
        public static readonly TimeSpan PressLimit = TimeSpan.FromSeconds(8);
        public static readonly TimeSpan ReplyLimit = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan PageLimit = TimeSpan.FromSeconds(20);
        public static readonly TimeSpan PageSettleTime = TimeSpan.FromMilliseconds(600);
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(700);
        private static readonly TimeSpan StepLimit = TimeSpan.FromSeconds(20);

        private readonly SignInAttempt _attempt;
        private readonly ILauncherRun _run;
        private readonly Func<SignInSecret> _readSecret;
        private readonly Action<SignInProgress> _report;
        private readonly Func<bool> _superseded;
        private ISignInSurface _surface;
        private volatile bool _surfaceAbandoned;
        private SignInProgress? _lastProgress;
        private DateTime? _closedSince;
        private DateTime? _requiredSince;
        private DateTime? _portSince;
        private DateTime? _submittedAt;
        private int? _port;
        private bool _pressed;
        private bool _leftToUser;
        private DateTime? _pageSeenAt;

        public SignInRecovery(SignInAttempt attempt, ILauncherRun run, ISignInSurface surface, Func<SignInSecret> readSecret, Action<SignInProgress> report = null, Func<bool> superseded = null)
        {
            _attempt = attempt ?? throw new ArgumentNullException(nameof(attempt));
            _run = run ?? throw new ArgumentNullException(nameof(run));
            _surface = surface;
            _readSecret = readSecret;
            _report = report;
            _superseded = superseded;
        }

        public bool SignInWasRequired => _requiredSince.HasValue;
        public bool HasRenewedSession { get; private set; }

        public async Task<SignInOutcome> RunAsync()
        {
            while (true)
            {
                var step = Task.Run(() => Step(DateTime.UtcNow));
                if (await Task.WhenAny(step, Task.Delay(StepLimit)).ConfigureAwait(false) != step)
                {
                    _surfaceAbandoned = true;
                    _surface = null;
                    Globals.WriteToLog("[RECOVERY] The browser did not answer in time; the sign-in is left to the user.");
                    _ = step.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
                }
                else
                {
                    var outcome = await step.ConfigureAwait(false);
                    if (outcome.HasValue)
                    {
                        Globals.WriteToLog("[RECOVERY] " + Globals.SafeLogId(_attempt.AccountId) + " outcome=" + outcome.Value + "; Renewed=" + HasRenewedSession);
                        return outcome.Value;
                    }
                }
                try { await Task.Delay(PollInterval, _attempt.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return SignInOutcome.Cancelled; }
            }
        }

        public SignInOutcome? Step(DateTime utcNow)
        {
            if (_superseded != null && _superseded()) _attempt.Cancel();
            if (!_attempt.IsCurrent) return SignInOutcome.Cancelled;
            var evidence = _run.ReadEvidence();

            if (evidence.SignedInAccountId != null)
            {
                if (!string.Equals(evidence.SignedInAccountId, _attempt.AccountId, StringComparison.OrdinalIgnoreCase)) return SignInOutcome.WrongAccount;
                if (!evidence.SignedInWithNewTokens || _run.HasFreshSession())
                {
                    HasRenewedSession = evidence.SignedInWithNewTokens;
                    Report(SignInProgress.SignedIn);
                    return _attempt.IsCurrent ? SignInOutcome.SignedIn : SignInOutcome.Cancelled;
                }
            }

            if (_run.IsRunning) _closedSince = null;
            else
            {
                _closedSince ??= utcNow;
                if (utcNow - _closedSince.Value > ClosedLimit) return SignInOutcome.LauncherClosed;
                return null;
            }

            if (!_requiredSince.HasValue)
            {
                if (!evidence.RequiresSignIn(utcNow))
                {
                    if (utcNow - _attempt.StartedUtc > StartLimit) return SignInOutcome.StillStarting;
                    Report(SignInProgress.StillStarting);
                    return null;
                }
                _requiredSince = utcNow;
                Globals.WriteToLog("[RECOVERY] Epic needs a fresh sign-in for " + Globals.SafeLogId(_attempt.AccountId) + ". Reason=" + evidence.RefusedReason);
            }

            if (utcNow - _requiredSince.Value > TotalLimit) return SignInOutcome.TimedOut;
            if (evidence.SignedInAccountId != null) return null;

            if (evidence.CallbackPort.HasValue && _port != evidence.CallbackPort)
            {
                _port = evidence.CallbackPort;
                _portSince = utcNow;
                _pageSeenAt = null;
            }
            if (_attempt.PasswordSubmitted) { FollowSubmittedPassword(utcNow, evidence); return null; }
            if (!evidence.CallbackPort.HasValue) { OpenBrowser(utcNow, evidence); return null; }
            if (_leftToUser || _surface == null) { Report(SignInProgress.FinishInBrowser); return null; }
            FillPage(utcNow);
            return null;
        }

        private void OpenBrowser(DateTime utcNow, LauncherSignInEvidence evidence)
        {
            if (evidence.BrowserRequestedUtc.HasValue)
            {
                Report(_port.HasValue || utcNow - evidence.BrowserRequestedUtc.Value > ReplyLimit ? SignInProgress.PressSignInInEpic : SignInProgress.OpeningSignIn);
                return;
            }
            if (!_pressed && _surface != null) _pressed = _surface.PressLauncherSignIn(() => _attempt.IsCurrent && !_surfaceAbandoned);
            Report(utcNow - _requiredSince.Value > PressLimit || _surface == null ? SignInProgress.PressSignInInEpic : SignInProgress.OpeningSignIn);
        }

        private bool Allowed(string url) => _attempt.IsCurrent && !_surfaceAbandoned && EpicSignInPage.AcceptsCredentials(url, _port);

        private void FillPage(DateTime utcNow)
        {
            var page = _surface.FindPage(Allowed);
            var state = page?.Read();
            var usable = state != null && Allowed(state.Url) && (state.PasswordReady || (state.EmailReady && !_attempt.EmailSubmitted));
            if (!usable)
            {
                _pageSeenAt = null;
                Report(utcNow - _portSince.Value > PageLimit ? SignInProgress.FinishInBrowser : SignInProgress.WaitingForBrowser);
                return;
            }
            _pageSeenAt ??= utcNow;
            if (utcNow - _pageSeenAt.Value < PageSettleTime) { Report(SignInProgress.WaitingForBrowser); return; }

            var secret = _readSecret?.Invoke();
            if (secret == null || !EpicSignInPage.IsLoginEmail(secret.Email)) { LeaveToUser("no usable email on the card"); return; }

            if (state.EmailReady && !_attempt.EmailSubmitted)
            {
                var filled = page.Fill(SignInField.Email, secret.Email.Trim(), Allowed);
                if (filled == PageAction.PageMoved) return;
                if (filled == PageAction.Refused) { LeaveToUser("the email field did not take the address"); return; }
            }

            if (!state.PasswordReady)
            {
                if (!_attempt.TryClaimEmail()) return;
                _portSince = utcNow;
                _pageSeenAt = null;
                if (page.Continue(Allowed) != PageAction.Done) LeaveToUser("the email step could not be continued");
                return;
            }

            if (string.IsNullOrEmpty(secret.Password)) { LeaveToUser("no password on the card"); return; }
            var entered = page.Fill(SignInField.Password, secret.Password, Allowed);
            if (entered == PageAction.PageMoved) return;
            if (entered == PageAction.Refused) { LeaveToUser("the password field could not be filled"); return; }
            if (!_attempt.TryClaimPassword()) return;
            _attempt.TryClaimEmail();
            if (page.Continue(Allowed) == PageAction.Done)
            {
                _submittedAt = utcNow;
                Globals.WriteToLog("[RECOVERY] Saved sign-in entered once for " + Globals.SafeLogId(_attempt.AccountId) + ".");
                Report(SignInProgress.CompleteVerification);
                return;
            }
            LeaveToUser("the password step could not be continued");
        }

        private void FollowSubmittedPassword(DateTime utcNow, LauncherSignInEvidence evidence)
        {
            if (_leftToUser || _surface == null) { Report(SignInProgress.FinishInBrowser); return; }
            if (!_submittedAt.HasValue) return;
            if (!evidence.CallbackPort.HasValue) { Report(SignInProgress.PressSignInInEpic); return; }
            if (utcNow - _submittedAt.Value < ReplyLimit) { Report(SignInProgress.CompleteVerification); return; }
            var state = _surface.FindPage(Allowed)?.Read();
            var formStillOpen = state != null && Allowed(state.Url) && state.PasswordReady && state.ContinueReady;
            Report(formStillOpen ? SignInProgress.CheckPassword : SignInProgress.CompleteVerification);
        }

        private void LeaveToUser(string reason)
        {
            _leftToUser = true;
            Globals.WriteToLog("[RECOVERY] Left to the user: " + reason + ".");
            Report(SignInProgress.FinishInBrowser);
        }

        private void Report(SignInProgress progress)
        {
            if (_lastProgress == progress || !_attempt.IsCurrent) return;
            _lastProgress = progress;
            Globals.WriteToLog("[RECOVERY] Progress=" + progress);
            _report?.Invoke(progress);
        }
    }
}
