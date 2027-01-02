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

    public sealed class FortniteRefresher
    {
        public AccountPause Pause { get; init; } = new();

        internal static void CheckReady(IEnumerable<Account> accounts)
        {
            var problem = AccountPause.BlockReason(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(), accounts, AccountService.NeedsNewLauncherSignIn);
            if (problem != null) throw new PlainMessageException(problem);
        }

        public static readonly string[] GameProcesses = { "FortniteClient-Win64-Shipping", "FortniteClient-Win64-Shipping_EAC_EOS", "FortniteClient-Win64-Shipping_EAC", "FortniteClient-Win64-Shipping_BE", "FortniteLauncher" };
        private const string GameMainProcess = "FortniteClient-Win64-Shipping";
        private static readonly TimeSpan LoadTimeout = TimeSpan.FromMinutes(8);

        private readonly bool _devMode;
        public FortniteRefresher(bool devMode) { _devMode = devMode; }

        public static bool IsGameRunning() => GameProcesses.Any(Globals.IsProcessRunning);

        public Task<List<RefreshResult>> RunAsync(IReadOnlyList<Account> accounts, Action<string> progress, CancellationToken ct) =>
            RunAsync(accounts, (Action<RunProgress>)(p => progress?.Invoke(p.Line)), ct);

        public async Task<List<RefreshResult>> RunAsync(IReadOnlyList<Account> accounts, Action<RunProgress> report, CancellationToken ct)
        {
            var results = new List<RefreshResult>();
            var tracker = new ProgressTracker(accounts.Count, report);
            using (var signal = ExternalAutomation.TryBegin(_devMode))
            {
                if (signal == null) throw new PlainMessageException(L.T("Another settings refresh is already running."));
                if (IsGameRunning()) throw new PlainMessageException(L.T("Fortnite is running. Close it first, then start again."));

                CheckReady(accounts);
                var original = SafeCurrentAccountId();
                Globals.WriteToLog("[GAMESYNC] Refresh started. Accounts=" + accounts.Count + "; Original=" + Globals.SafeLogId(original));
                try
                {
                    for (int i = 0; i < accounts.Count; i++)
                    {
                        await Pause.WaitAsync(tracker.PhaseOnly, ct);
                        var acc = accounts[i];
                        tracker.BeginAccount(i, acc.Name);
                        var result = await RefreshOneAsync(acc, tracker, ct);
                        Globals.WriteToLog("[GAMESYNC] Refresh " + Globals.SafeLogId(acc.Id) + ": " + result.Outcome + (string.IsNullOrEmpty(result.Detail) ? "" : " (" + result.Detail + ")"));
                        results.Add(result);
                        if (IsGameRunning()) throw new PlainMessageException(L.T("Fortnite is still open. Close it before continuing."));
                        if (result.Outcome != RefreshOutcome.Refreshed) break;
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

        internal static async Task<RefreshResult> OpenGameAsync(Account acc, Action<string> progress, CancellationToken ct, Action<double> at = null)
        {
            CheckReady(new[] { acc });
            var result = new RefreshResult { AccountId = acc.Id, AccountName = acc.Name };

            at?.Invoke(0.02);
            progress(L.T("switching account…"));
            if (!await SwitchAsync(acc.Id, progress, ct))
            {
                result.Outcome = RefreshOutcome.SwitchFailed;
                result.Detail = AccountService.LastSwitchFailureMessage;
                return result;
            }

            ct.ThrowIfCancellationRequested();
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
                if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                    return new RefreshResult { AccountId = acc.Id, AccountName = acc.Name, Outcome = RefreshOutcome.LoadFailed, Detail = L.T("Network connection lost.") };
                if (Globals.IsProcessRunning(GameMainProcess)) gameSeen = true;
                else if (gameSeen && !IsGameRunning())
                {
                    result.Outcome = RefreshOutcome.GameDidNotStart;
                    result.Detail = L.T("Fortnite closed before loading settings.");
                    return result;
                }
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
                    at?.Invoke(0.9);
                    progress(L.T("settings loaded, letting Fortnite finish saving…"));
                    await Task.Delay(8000, ct);
                    var settle = Stopwatch.StartNew();
                    while (FortniteLog.Parse(FortniteLog.ReadText()).SettingsSaving)
                    {
                        if (settle.Elapsed >= TimeSpan.FromSeconds(45)) { result.Outcome = RefreshOutcome.TimedOut; return result; }
                        await Task.Delay(2000, ct);
                    }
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
            ct.ThrowIfCancellationRequested();
            if (!await AccountService.SwitchToAccount(accountId, progress, ct)) return false;
            return await AccountService.WaitForLaunchedAccountAsync(accountId, progress, 60000, ct);
        }

        internal static string SafeCurrentAccountId()
        {
            try { return AccountService.GetCurrentAccountId(); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the signed-in account", ex); return null; }
        }

        private static bool StartGame()
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = LaunchUri(), UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not start Fortnite", ex); return false; }
        }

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
