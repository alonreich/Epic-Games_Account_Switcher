using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Epic_Games_Account_Switcher_Globals
{
    public partial class AccountService
    {
        private const string ProfileSaveIdFileName = "save.id";

        public static SignInSecret ReadSignInSecret(string accountId)
        {
            var account = GetAccounts().FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (account == null) return null;
            var email = IdentityRules.Clean(account.Email);
            if (!EpicSignInPage.IsLoginEmail(email) && TryGetProfileFolder(account.Id, out var profile))
                email = EpicLauncherV2.ReadAuth(Path.Combine(profile, EpicLauncherV2.ProfileFolderName, "auth")).Email;
            return new SignInSecret { Email = email, Password = account.Password };
        }

        public static bool IsWaitingForSignIn(string accountId)
        {
            if (!EpicLauncherV2.IsInstalled) return false;
            var record = EpicLauncherV2.ReadSessionRecord();
            return record != null && record.AwaitingSignIn
                && string.Equals(record.AccountId, accountId, StringComparison.OrdinalIgnoreCase)
                && !EpicLauncherV2.ReadLiveAuth().HasSession;
        }

        public static async Task<Tuple<bool, string>> SaveRenewedSignInAsync(SignInAttempt attempt, Action<string> progress, CancellationToken cancellationToken)
        {
            if (attempt == null || !attempt.TryClaimCapture()) throw new OperationCanceledException();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token, cancellationToken);
            try
            {
                var saved = await CaptureCurrentAccount(null, null, null, null, null, progress, null, true, linked.Token, attempt.AccountId, () => attempt.IsCurrent);
                if (!saved.Item1) return saved;
                attempt.SavedUtc = DateTime.UtcNow;
                return VerifySavedSignIn(attempt.AccountId)
                    ? saved
                    : new Tuple<bool, string>(false, L.T("The new sign-in could not be checked after saving. Switch to this account again to renew it."));
            }
            finally
            {
                if (!Globals.IsProcessRunning("EpicGamesLauncher")) AutoLaunchEpicLauncher(false);
            }
        }

        public static bool VerifySavedSignIn(string accountId)
        {
            if (!TryGetProfileFolder(accountId, out var profile)) return false;
            var account = GetAccounts().FirstOrDefault(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (account == null || !ProfileHasV2Session(profile)) return false;
            if (!IsSavedPairConsistent(profile, account.SavedSessionId)) return false;
            return ValidateSession(profile, account.Id).IsValid && HasRequiredCredentials(profile, account.Credentials);
        }

        private static bool HasRequiredCredentials(string profileFolder, List<CredentialService.SavedCredential> credentials)
        {
            return !SavedV2TokensInCredentialManager(profileFolder)
                || (credentials != null && credentials.Any(c => c != null && !string.IsNullOrWhiteSpace(c.TargetName) && c.Blob != null && c.Blob.Length > 0));
        }

        private static string ReadProfileSaveId(string profileFolder)
        {
            try
            {
                var file = Path.Combine(profileFolder, ProfileSaveIdFileName);
                if (!File.Exists(file)) return null;
                var id = File.ReadAllText(file).Trim();
                return id.Length == 0 ? null : id;
            }
            catch { return null; }
        }

        private static bool IsSavedPairConsistent(string profileFolder, string accountSaveId)
        {
            return string.Equals(ReadProfileSaveId(profileFolder), string.IsNullOrWhiteSpace(accountSaveId) ? null : accountSaveId, StringComparison.Ordinal);
        }

        private static async Task CommitProfileAsync(string prepared, string target, List<Account> accounts, Account account, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rollback = target + "_rollback_" + GetShortId();
            var saveId = Guid.NewGuid().ToString("N");
            File.WriteAllText(Path.Combine(prepared, ProfileSaveIdFileName), saveId);
            var hadProfile = Directory.Exists(target);
            var placed = false;
            if (hadProfile) await SafeMovePathAsync(target, rollback, CancellationToken.None);
            try
            {
                await SafeMovePathAsync(prepared, target, CancellationToken.None);
                placed = true;
                account.SavedSessionId = saveId;
                SaveAccounts(accounts);
            }
            catch
            {
                try
                {
                    if (placed || (hadProfile && Directory.Exists(target))) await SafeDeleteDirectoryAsync(target, 10, CancellationToken.None);
                    if (hadProfile) await SafeMovePathAsync(rollback, target, CancellationToken.None);
                }
                catch (Exception ex) { Globals.WriteToLog("[IO] The previous profile could not be put back now; it is put back at the next start. Kept=" + rollback, ex); }
                throw;
            }
            if (hadProfile)
            {
                try { await SafeDeleteDirectoryAsync(rollback, 3, CancellationToken.None); }
                catch (Exception ex) { Globals.WriteToLog("[IO] Could not remove the replaced profile copy", ex); }
            }
        }

        private static bool UndoUnfinishedProfileSave(string profile, string rollback)
        {
            var id = Path.GetFileName(profile);
            var saved = ReadSavedAccountObjectsInOrder().FirstOrDefault(a => string.Equals(a.Key, id, StringComparison.OrdinalIgnoreCase)).Value;
            if (saved == null) return false;
            var savedId = (string)saved[nameof(Account.SavedSessionId)];
            if (IsSavedPairConsistent(profile, savedId) || !IsSavedPairConsistent(rollback, savedId)) return false;
            Directory.Move(profile, profile + "_n" + GetShortId());
            Directory.Move(rollback, profile);
            Globals.WriteToLog("[CLEANUP] A sign-in save that did not finish was undone for " + Globals.SafeLogId(id) + ".");
            return true;
        }
    }
}
