using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>A stop reason written for the user (localized). Any other exception is logged and shown generically.</summary>
    public sealed class PlainMessageException : InvalidOperationException
    {
        public PlainMessageException(string message) : base(message) { }
    }

    public enum RefreshOutcome { Refreshed, SwitchFailed, GameDidNotStart, WrongAccount, LoadFailed, TimedOut, NoFile }

    public sealed class RefreshResult
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public RefreshOutcome Outcome { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Fully automatic, account by account: switch the launcher to the account (the switcher's own switch code), start
    /// Fortnite through the launcher, wait until the game's log says this account's settings were loaded from Epic's cloud
    /// (which refreshes the local copy), close the game, then the next account. At the end the account that was signed in
    /// before is put back. Reading the settings happens from the files afterwards. Nothing is typed or clicked in the game.
    /// </summary>
    public sealed class FortniteRefresher
    {
        public static readonly string[] GameProcesses = { "FortniteClient-Win64-Shipping", "FortniteClient-Win64-Shipping_EAC_EOS", "FortniteClient-Win64-Shipping_EAC", "FortniteClient-Win64-Shipping_BE", "FortniteLauncher" };
        private const string GameMainProcess = "FortniteClient-Win64-Shipping";
        private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(8);

        private readonly bool _devMode;
        public FortniteRefresher(bool devMode) { _devMode = devMode; }

        public static bool IsGameRunning() => GameProcesses.Any(Globals.IsProcessRunning);

        public Task<List<RefreshResult>> RunAsync(IReadOnlyList<Account> accounts, Action<string> progress, CancellationToken ct) =>
            RunAsync(accounts, (Action<RunProgress>)(p => progress?.Invoke(p.Line)), ct);

        /// <param name="report">Plain-language status and whole-run progress for the window (any thread).</param>
        public async Task<List<RefreshResult>> RunAsync(IReadOnlyList<Account> accounts, Action<RunProgress> report, CancellationToken ct)
        {
            var results = new List<RefreshResult>();
            var tracker = new ProgressTracker(accounts.Count, report);
            using (var signal = ExternalAutomation.TryBegin(_devMode))
            {
                if (signal == null) throw new PlainMessageException(L.T("Another settings refresh is already running."));
                if (IsGameRunning()) throw new PlainMessageException(L.T("Fortnite is running. Close it first, then start again."));

                var original = SafeCurrentAccountId();
                Globals.WriteToLog("[GAMESYNC] Refresh started. Accounts=" + accounts.Count + "; Original=" + Globals.SafeLogId(original));
                try
                {
                    for (int i = 0; i < accounts.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var acc = accounts[i];
                        tracker.BeginAccount(i, acc.Name);
                        var result = await RefreshOneAsync(acc, tracker, ct);
                        Globals.WriteToLog("[GAMESYNC] Refresh " + Globals.SafeLogId(acc.Id) + ": " + result.Outcome + (string.IsNullOrEmpty(result.Detail) ? "" : " (" + result.Detail + ")"));
                        results.Add(result);
                    }
                }
                finally
                {
                    await CloseGameAsync(null, CancellationToken.None);
                    var current = SafeCurrentAccountId();
                    if (!string.IsNullOrWhiteSpace(original) && !string.Equals(current, original, StringComparison.OrdinalIgnoreCase)
                        && AccountService.GetAccounts().Any(a => string.Equals(a.Id, original, StringComparison.OrdinalIgnoreCase)))
                    {
                        tracker.Finishing(L.T("Switching back to the account you started with…"));
                        try { await SwitchAsync(original, null, CancellationToken.None); }
                        catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not switch back to the starting account", ex); }
                    }
                    Globals.WriteToLog("[GAMESYNC] Refresh finished.");
                }
            }
            return results;
        }

        private async Task<RefreshResult> RefreshOneAsync(Account acc, ProgressTracker tracker, CancellationToken ct)
        {
            try { return await OpenGameAsync(acc, tracker.PhaseOnly, ct, f => tracker.At(f * 0.85)); }
            finally
            {
                tracker.Report(L.T("closing Fortnite…"), 0.88);
                await CloseGameAsync(tracker.PhaseOnly, CancellationToken.None);
                tracker.Report(L.T("done."), 1.0);
            }
        }

        /// <summary>
        /// Switches to the account, starts Fortnite and waits until the game has loaded this account's settings (and
        /// finished any save that follows). Outcome Refreshed = the game is running, signed in to this account. The game is
        /// left running: the caller closes it (<see cref="CloseGameAsync"/>).
        /// </summary>
        /// <param name="at">Optional: how far opening is, 0..1 (switching, starting, waiting for the sign-in, loaded).</param>
        internal static async Task<RefreshResult> OpenGameAsync(Account acc, Action<string> progress, CancellationToken ct, Action<double> at = null)
        {
            var result = new RefreshResult { AccountId = acc.Id, AccountName = acc.Name };

            at?.Invoke(0.02);
            progress(L.T("switching account…"));
            if (!await SwitchAsync(acc.Id, progress, ct))
            {
                result.Outcome = RefreshOutcome.SwitchFailed;
                result.Detail = AccountService.LastSwitchFailureMessage;
                return result;
            }

            at?.Invoke(0.2);
            progress(L.T("starting Fortnite…"));
            var launchedLocal = DateTime.Now;
            if (!StartGame())
            {
                result.Outcome = RefreshOutcome.GameDidNotStart;
                return result;
            }

            var sw = Stopwatch.StartNew();
            var gameSeen = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(2000, ct);
                if (Globals.IsProcessRunning(GameMainProcess)) gameSeen = true;
                var log = FortniteLog.Parse(FortniteLog.ReadText());
                var fresh = FortniteLog.IsFromRunStartedAfter(log, launchedLocal);

                if (fresh && log.AccountId != null && !string.Equals(log.AccountId, acc.Id, StringComparison.OrdinalIgnoreCase))
                {
                    result.Outcome = RefreshOutcome.WrongAccount;
                    result.Detail = L.T("Fortnite signed in to a different account.");
                    return result;
                }
                if (fresh && log.SettingsFailed) { result.Outcome = RefreshOutcome.LoadFailed; return result; }
                if (fresh && log.SettingsLoaded && string.Equals(log.AccountId, acc.Id, StringComparison.OrdinalIgnoreCase))
                {
                    // The game often saves the settings right after loading them (upgrades): let that finish first.
                    at?.Invoke(0.9);
                    progress(L.T("settings loaded, letting Fortnite finish saving…"));
                    await Task.Delay(8000, ct);
                    var settle = Stopwatch.StartNew();
                    while (FortniteLog.Parse(FortniteLog.ReadText()).SettingsSaving && settle.Elapsed < TimeSpan.FromSeconds(45)) await Task.Delay(2000, ct);
                    result.Outcome = File.Exists(ClientSettingsFile.PathFor(acc.Id)) ? RefreshOutcome.Refreshed : RefreshOutcome.NoFile;
                    at?.Invoke(1.0);
                    return result;
                }
                if (!gameSeen && sw.Elapsed > TimeSpan.FromMinutes(3) && !IsGameRunning())
                {
                    result.Outcome = RefreshOutcome.GameDidNotStart;
                    result.Detail = L.T("Check Epic Games Launcher: Fortnite may need an update.");
                    return result;
                }
                if (sw.Elapsed > LoadTimeout) { result.Outcome = RefreshOutcome.TimedOut; return result; }
                // Starting and signing in usually takes about 1-2 minutes: move along that, never past "loaded".
                at?.Invoke(0.25 + 0.6 * Math.Min(1, sw.Elapsed.TotalSeconds / 120));
                progress(gameSeen ? L.T("waiting for Fortnite to sign in… ({0}s)", (int)sw.Elapsed.TotalSeconds) : L.T("waiting for Fortnite to start… ({0}s)", (int)sw.Elapsed.TotalSeconds));
            }
        }

        internal static async Task<bool> SwitchAsync(string accountId, Action<string> progress, CancellationToken ct)
        {
            var live = SafeCurrentAccountId();
            if (string.Equals(live, accountId, StringComparison.OrdinalIgnoreCase) && Globals.IsProcessRunning("EpicGamesLauncher")
                && await AccountService.WaitForLaunchedAccountAsync(accountId, progress, 30000, ct))
                return true;
            if (!await AccountService.SwitchToAccount(accountId, progress, ct)) return false;
            return await AccountService.WaitForLaunchedAccountAsync(accountId, progress, 60000, ct);
        }

        internal static string SafeCurrentAccountId()
        {
            try { return AccountService.GetCurrentAccountId(); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the signed-in account", ex); return null; }
        }

        /// <summary>Starts Fortnite the normal way: through Epic Games Launcher's own link (as the Play button does).</summary>
        private static bool StartGame()
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = LaunchUri(), UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not start Fortnite", ex); return false; }
        }

        /// <summary>com.epicgames.launcher://apps/&lt;namespace&gt;:&lt;item&gt;:Fortnite from the launcher's install manifest.</summary>
        public static string LaunchUri()
        {
            var id = "Fortnite";
            try
            {
                var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
                if (Directory.Exists(manifests))
                    foreach (var f in Directory.EnumerateFiles(manifests, "*.item"))
                    {
                        using (var doc = JsonDocument.Parse(File.ReadAllText(f)))
                        {
                            var root = doc.RootElement;
                            if (!root.TryGetProperty("AppName", out var app) || app.GetString() != "Fortnite") continue;
                            if (root.TryGetProperty("CatalogNamespace", out var ns) && root.TryGetProperty("CatalogItemId", out var item))
                                id = ns.GetString() + ":" + item.GetString() + ":Fortnite";
                            break;
                        }
                    }
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the Fortnite install manifest", ex); }
            return "com.epicgames.launcher://apps/" + Uri.EscapeDataString(id) + "?action=launch&silent=true";
        }

        /// <summary>Asks the game window to close (like its X button), and waits for every Fortnite process to end.</summary>
        internal static async Task CloseGameAsync(Action<string> progress, CancellationToken ct)
        {
            if (!IsGameRunning()) return;
            var sw = Stopwatch.StartNew();
            var asked = 0;
            var forced = false;
            while (IsGameRunning() && sw.Elapsed < TimeSpan.FromSeconds(120))
            {
                foreach (var p in Process.GetProcessesByName(GameMainProcess))
                {
                    try
                    {
                        // Ask once, and once more after 30 s; end it only if it still runs after a minute.
                        if (asked == 0 || (asked == 1 && sw.Elapsed > TimeSpan.FromSeconds(30))) { if (p.CloseMainWindow()) asked++; }
                        else if (!forced && sw.Elapsed > TimeSpan.FromSeconds(60)) { Globals.WriteToLog("[GAMESYNC] Fortnite did not close by itself; ending it."); p.Kill(); forced = true; }
                    }
                    catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Closing Fortnite", ex); }
                    finally { p.Dispose(); }
                }
                await Task.Delay(2000, ct);
            }
            if (IsGameRunning()) Globals.WriteToLog("[GAMESYNC] Fortnite processes still running after 2 minutes.");
        }
    }
}
