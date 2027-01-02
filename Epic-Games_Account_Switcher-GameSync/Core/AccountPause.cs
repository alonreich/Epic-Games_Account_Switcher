using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class AccountPause
    {
        public volatile bool Requested;

        public async Task WaitAsync(Action<string> progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!Requested) return;
            progress(L.T("Paused between profiles. Press RESUME to continue or STOP to finish."));
            while (Requested) await Task.Delay(150, ct);
        }

        public static string BlockReason(bool online, IEnumerable<Account> accounts, Func<string, bool> needsSignIn)
        {
            if (!online) return L.T("No network connection. Reconnect and try again.");
            foreach (var account in accounts)
                if (needsSignIn(account.Id))
                    return L.T("Sign in to {0} in the launcher first, or untick this profile.", account.Name);
            return null;
        }
    }
}
