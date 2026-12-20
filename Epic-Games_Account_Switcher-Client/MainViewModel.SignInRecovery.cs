using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_Client
{
    public partial class MainViewModel
    {
        private SignInAttempt _signInAttempt;
        private bool _signInStatusShown;
        private string _signInStatusAccountId;
        private string _signInStatus;
        private bool _signInStatusWaiting;
        private bool _signInStatusNeedsPassword;

        private ICommand _cancelSignInCommand;
        public ICommand CancelSignInCommand => _cancelSignInCommand ?? (_cancelSignInCommand = new RelayCommand<Account>(CancelSignInFromCard, acc => acc != null));

        private bool IsSignInWaitingFor(Account account)
        {
            return _signInStatusShown && _signInStatusWaiting && _signInAttempt?.IsCurrent == true
                && string.Equals(_signInAttempt.AccountId, account?.Id, StringComparison.OrdinalIgnoreCase);
        }

        private SignInAttempt BeginSignInAttempt(Account account)
        {
            ClearSignInStatus();
            _signInAttempt = SignInAttempt.Begin(account.Id);
            return _signInAttempt;
        }

        private void CancelSignInRecovery()
        {
            _signInAttempt?.Cancel();
            _signInAttempt = null;
            ClearSignInStatus();
        }

        private void CancelSignInFromCard(Account account)
        {
            var waiting = IsSignInWaitingFor(account);
            CancelSignInRecovery();
            if (waiting) ShowToast(L.T("Stopped waiting. The saved sign-in of '{0}' was not changed.", account.Name));
        }

        private void SetSignInStatus(string accountId, string status, bool waiting, bool needsPassword = false)
        {
            if (_signInStatusShown && !string.Equals(_signInStatusAccountId, accountId, StringComparison.OrdinalIgnoreCase)) ClearSignInStatus();
            _signInStatusShown = true;
            _signInStatusAccountId = accountId;
            _signInStatus = status;
            _signInStatusWaiting = waiting;
            _signInStatusNeedsPassword = needsPassword;
            ApplySignInStatus();
        }

        private void ClearSignInStatus()
        {
            _signInStatusShown = false;
            foreach (var account in Accounts.Where(a => a != null && a.HasSignInStatus)) account.SetSignInStatus(null);
        }

        private void ApplySignInStatus()
        {
            if (!_signInStatusShown) return;
            Accounts.FirstOrDefault(a => string.Equals(a?.Id, _signInStatusAccountId, StringComparison.OrdinalIgnoreCase))
                ?.SetSignInStatus(_signInStatus, _signInStatusWaiting, _signInStatusNeedsPassword);
        }

        private void ShowSignInProgress(SignInAttempt attempt, SignInProgress progress)
        {
            if (!ReferenceEquals(attempt, _signInAttempt) || !attempt.IsCurrent) return;
            switch (progress)
            {
                case SignInProgress.OpeningSignIn:
                case SignInProgress.WaitingForBrowser:
                    SetSignInStatus(attempt.AccountId, L.T("Opening Epic's sign-in…"), true);
                    break;
                case SignInProgress.PressSignInInEpic:
                    SetSignInStatus(attempt.AccountId, L.T("Click Sign in in Epic Games Launcher"), true);
                    break;
                case SignInProgress.FinishInBrowser:
                    SetSignInStatus(attempt.AccountId, L.T("Finish signing in to Epic in your browser"), true);
                    break;
                case SignInProgress.CompleteVerification:
                    SetSignInStatus(attempt.AccountId, L.T("Complete verification in Epic"), true);
                    break;
                case SignInProgress.CheckPassword:
                    SetSignInStatus(attempt.AccountId, L.T("Epic still shows its sign-in form. Finish there, or check the saved password."), true, true);
                    break;
                case SignInProgress.SignedIn:
                    if (_signInStatusShown) SetSignInStatus(attempt.AccountId, L.T("Saving the new sign-in…"), true);
                    break;
            }
        }

        private async Task FollowSignInAsync(Account account, SignInAttempt attempt, SignInRecovery recovery)
        {
            try
            {
                var outcome = await recovery.RunAsync();
                if (!ReferenceEquals(attempt, _signInAttempt)) return;
                switch (outcome)
                {
                    case SignInOutcome.SignedIn:
                        if (recovery.HasRenewedSession) await SaveRenewedSignInAsync(account, attempt);
                        else { CancelSignInRecovery(); await RefreshActiveAccountAsync(); }
                        return;
                    case SignInOutcome.StillStarting:
                    case SignInOutcome.Cancelled:
                        CancelSignInRecovery();
                        return;
                    case SignInOutcome.WrongAccount:
                        EndSignInWithMessage(account, attempt, L.T("A different account was signed in. Nothing was saved for '{0}'.", account.Name));
                        return;
                    case SignInOutcome.TimedOut:
                        EndSignInWithMessage(account, attempt, L.T("Sign-in was not finished. Click the account to try again."));
                        return;
                    case SignInOutcome.LauncherClosed:
                        if (recovery.SignInWasRequired) EndSignInWithMessage(account, attempt, L.T("Epic Games Launcher was closed. Click the account to try again."));
                        else CancelSignInRecovery();
                        return;
                }
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[RECOVERY] Following the sign-in failed", ex);
                if (ReferenceEquals(attempt, _signInAttempt)) EndSignInWithMessage(account, attempt, L.T("Sign-in was not finished. Click the account to try again."));
            }
        }

        private void EndSignInWithMessage(Account account, SignInAttempt attempt, string message)
        {
            attempt.Cancel();
            _signInAttempt = null;
            SetSignInStatus(account.Id, message, false);
            SwitchCompleted?.Invoke(account, SwitchResult.Failed);
        }

        private async Task SaveRenewedSignInAsync(Account account, SignInAttempt attempt)
        {
            while (IsBusy)
            {
                await Task.Delay(250);
                if (!ReferenceEquals(attempt, _signInAttempt) || !attempt.IsCurrent) return;
            }

            var saved = false;
            string problem = null;
            var cancellationToken = BeginBusyOperation(L.T("Saving the new sign-in…"));
            try
            {
                var result = await AccountService.SaveRenewedSignInAsync(attempt, s => Application.Current.Dispatcher.Invoke(new Action(() => BusyStatus = s)), cancellationToken);
                saved = result.Item1;
                problem = result.Item2;
                if (saved)
                {
                    SetCheckingSignIn(true);
                    BusyStatus = L.T("Verifying Epic sign-in…");
                    var restarted = new LauncherRun(attempt.SavedUtc ?? DateTime.UtcNow);
                    try { await AccountService.WaitForLaunchedAccountAsync(account.Id, null, 10000, cancellationToken, () => restarted.ReadEvidence().RequiresSignIn(DateTime.UtcNow)); }
                    catch (OperationCanceledException) { }
                    if (restarted.ReadEvidence().RequiresSignIn(DateTime.UtcNow))
                    {
                        saved = false;
                        problem = L.T("Epic signed in to '{0}' but did not accept the saved copy afterwards. Switch to it again to renew it.", account.Name);
                    }
                }
                CancelSignInRecovery();
                await LoadAccountsAsync();
            }
            catch (OperationCanceledException)
            {
                CancelSignInRecovery();
                await LoadAccountsAsync();
                ShowToast(L.T("Stopped waiting. The saved sign-in of '{0}' was not changed.", account.Name));
                return;
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[RECOVERY] Saving the renewed sign-in failed", ex);
                saved = false;
            }
            finally { EndBusyOperation(); }

            if (!saved)
            {
                CancelSignInRecovery();
                SwitchCompleted?.Invoke(account, SwitchResult.Failed);
                new CustomMessageBox(L.T("Sign-In Not Saved"), problem ?? L.T("Something unexpected stopped the account from being saved. Try again. If it keeps happening, click VIEW LOGS for details."), MessageBoxVisualStyle.Error).ShowDialog();
                return;
            }
            SwitchCompleted?.Invoke(account, SwitchResult.Confirmed);
            await FinishSwitchAsync(L.T("Sign-in saved. Switched to {0}.", account.Name));
        }

        private async Task FinishSwitchAsync(string message)
        {
            ShowToast(message);
            await Task.Delay(1500);
            if (IsBusy) return;
            if (Application.Current.MainWindow is MainWindow dashboard)
                dashboard.ApplyAfterSwitch(AfterSwitchSetting);
        }
    }
}
