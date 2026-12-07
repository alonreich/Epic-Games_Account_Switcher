using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Changes the settings the user approved, in the game itself, account by account: switch, start Fortnite, open its
    /// settings, change each row and APPLY, check the result in the account's settings file, close the game, next account.
    /// A change that did not come out as wanted is put back. User decision 2026-12-04;
    /// plain fixed timings, nothing that hides that it is automation.
    /// </summary>
    public sealed class FortniteFixer
    {
        private readonly bool _devMode;
        private readonly LearnedMap _learned;
        private readonly FixSpeed _speed;
        public FortniteFixer(bool devMode, FixSpeed speed = FixSpeed.Normal) { _devMode = devMode; _speed = speed; _learned = LearnedMap.Load(); }

        public sealed class AccountWork
        {
            public Account Account { get; set; }
            /// <summary>The approved changes for this account, worked out from its settings file (called again after the game refreshed it).</summary>
            public Func<AccountReading, List<TodoItem>> Todo { get; set; }
            /// <summary>The changes as planned from the settings read before the run (shown before START FIXING).</summary>
            public List<TodoItem> Preview { get; set; } = new List<TodoItem>();
        }

        public Task<List<FixResult>> RunAsync(IReadOnlyList<AccountWork> work, Action<string> progress, CancellationToken ct) =>
            RunAsync(work, (Action<RunProgress>)(p => progress?.Invoke(p.Line)), ct);

        public async Task<List<FixResult>> RunAsync(IReadOnlyList<AccountWork> work, Action<RunProgress> report, CancellationToken ct)
        {
            var results = new List<FixResult>();
            var tracker = new ProgressTracker(work.Count, report);
            using (var signal = ExternalAutomation.TryBegin(_devMode))
            {
                if (signal == null) throw new PlainMessageException(L.T("Another settings refresh is already running."));
                if (FortniteRefresher.IsGameRunning()) throw new PlainMessageException(L.T("Fortnite is running. Close it first, then start again."));
                var original = FortniteRefresher.SafeCurrentAccountId();
                Globals.WriteToLog("[GAMESYNC] Fix in game started. Accounts=" + work.Count + ", speed " + _speed);
                try
                {
                    for (int i = 0; i < work.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var w = work[i];
                        tracker.BeginAccount(i, w.Account.Name);
                        results.AddRange(await FixAccountAsync(w, tracker, ct));
                    }
                }
                finally
                {
                    await FortniteRefresher.CloseGameAsync(null, CancellationToken.None);
                    var current = FortniteRefresher.SafeCurrentAccountId();
                    if (!string.IsNullOrWhiteSpace(original) && !string.Equals(current, original, StringComparison.OrdinalIgnoreCase)
                        && AccountService.GetAccounts().Any(a => string.Equals(a.Id, original, StringComparison.OrdinalIgnoreCase)))
                    {
                        tracker.Finishing(L.T("Switching back to the account you started with…"));
                        try { await FortniteRefresher.SwitchAsync(original, null, CancellationToken.None); }
                        catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not switch back to the starting account", ex); }
                    }
                    foreach (var g in results.GroupBy(r => r.Outcome)) Globals.WriteToLog("[GAMESYNC] Fix in game: " + g.Key + " x" + g.Count());
                    Globals.WriteToLog("[GAMESYNC] Fix in game finished.");
                }
            }
            return results;
        }

        private async Task<List<FixResult>> FixAccountAsync(AccountWork w, ProgressTracker tracker, CancellationToken ct)
        {
            var acc = w.Account;
            var results = new List<FixResult>();
            var progress = tracker.PhaseOnly;
            try
            {
                // Opening the game is about the first third of an account; changing settings most of the rest.
                var open = await FortniteRefresher.OpenGameAsync(acc, progress, ct, f => tracker.At(f * 0.35));
                var reading = SafeRead(acc);
                var todo = w.Todo(reading) ?? new List<TodoItem>();
                if (open.Outcome != RefreshOutcome.Refreshed)
                {
                    results.AddRange(todo.Select(t => Result(acc, t.Key, t.Label, FixOutcome.Failed, L.T("Fortnite did not open for this account ({0}).", open.Outcome))));
                    return results;
                }
                var skipped = new List<FixResult>();
                var steps = InGameFix.Plan(todo, reading, _learned, skipped);
                results.AddRange(skipped);
                if (steps.Count == 0) { progress(L.T("nothing to change.")); return results; }
                results.AddRange(await Task.Run(() => FixInGame(acc, steps, progress, ct, tracker), ct));
                return results;
            }
            finally
            {
                tracker.Report(L.T("closing Fortnite…"), 0.95);
                await FortniteRefresher.CloseGameAsync(progress, CancellationToken.None);
                tracker.Report(L.T("done."), 1.0);
            }
        }

        /// <summary>Developer hook (--fix-here): fixes the given items on the game that is open now, signed in to <paramref name="acc"/>.</summary>
        internal List<FixResult> FixRunningGame(Account acc, List<TodoItem> todo, Action<string> progress, CancellationToken ct)
        {
            var results = new List<FixResult>();
            var steps = InGameFix.Plan(todo, SafeRead(acc), _learned, results);
            if (steps.Count > 0) results.AddRange(FixInGame(acc, steps, progress, ct));
            return results;
        }

        private static AccountReading SafeRead(Account acc)
        {
            try { return ClientSettingsFile.ReadAccount(acc.Id, acc.Name); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the settings file of " + Globals.SafeLogId(acc.Id), ex); return null; }
        }

        private static FixResult Result(Account acc, string key, string label, FixOutcome outcome, string detail = null) =>
            new FixResult { AccountId = acc.Id, AccountName = acc.Name, Key = key, Label = label, Outcome = outcome, Detail = detail };

        /// <summary>A step done on screen and waiting for the file to confirm it.</summary>
        private sealed class Done
        {
            public FixStep Step;
            public string RowLabel;
            public string Original;     // value box text before the change (toggle / choice / number)
            public bool Changed;        // something was changed on screen (false = it already showed the target)
            public double? Scale;       // number shown = file value x scale
            public double Tolerance;    // in file units
        }

        // ---------- in the game (worker thread) ----------

        private List<FixResult> FixInGame(Account acc, List<FixStep> steps, Action<string> progress, CancellationToken ct, ProgressTracker tracker = null)
        {
            var results = new List<FixResult>();
            var pending = new HashSet<FixStep>(steps);
            using (var screen = new LiveGameScreen(ct))
            {
                var nav = new SettingsNavigator(screen, ct, s => Globals.WriteToLog("[GAMESYNC] fix: " + s)) { Speed = FixSpeeds.Factor(_speed) };
                try
                {
                    // Every change is checked in this account's file: the game must be signed in to it.
                    var inGame = FortniteLog.Parse(FortniteLog.ReadText()).AccountId;
                    if (!string.Equals(inGame, acc.Id, StringComparison.OrdinalIgnoreCase))
                        throw new UnexpectedScreenException(L.T("Fortnite is signed in to a different account."), true);
                    tracker?.At(0.37);
                    progress(L.T("waiting for the lobby… Please don't use the mouse or keyboard until this finishes."));
                    nav.WaitForLobby(TimeSpan.FromMinutes(4));
                    tracker?.At(0.42);
                    progress(L.T("opening the settings…"));
                    nav.OpenSettings();

                    // Known rows of one tab go together (one APPLY); a row found by its name for the first time goes alone,
                    // so the file shows exactly what it changed. A tab where keys are cleared goes as one batch: every clear is
                    // done before any key is set, so no key is still taken by another action when it is pressed.
                    var batches = steps.Where(s => s.Tab != InGameFix.NeverOpenTab).GroupBy(s => s.Tab)
                        .SelectMany(g => g.Any(s => s.ClearFirst) ? new[] { g.ToList() }
                            : new[] { g.Where(s => s.Confirmed).ToList() }.Concat(g.Where(s => !s.Confirmed).Select(s => new List<FixStep> { s })))
                        .Where(b => b.Count > 0).ToList();
                    var total = Math.Max(1, batches.Sum(b => b.Count));
                    var doneSteps = 0;
                    foreach (var batch in batches)
                    {
                        ct.ThrowIfCancellationRequested();
                        results.AddRange(DoBatch(acc, nav, batch, progress, ct));
                        foreach (var s in batch) pending.Remove(s);
                        doneSteps += batch.Count;
                        tracker?.At(0.45 + 0.48 * doneSteps / total);
                    }
                    nav.LeaveSettings();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    Globals.WriteToLog("[GAMESYNC] Fix in game stopped for " + Globals.SafeLogId(acc.Id), ex);
                    screen.SaveLastFrame(Path.Combine(Globals.UserDataFolder, "GameSync", "fix-stopped-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".png"));
                    // Technical details stay in the log (written above); the report shows a plain reason.
                    var why = ex is UnexpectedScreenException use && use.ForUser ? ex.Message
                        : ex is UnexpectedScreenException ? L.T("the game showed something unexpected (details in the log)")
                        : L.T("an error (details in the log)");
                    results.AddRange(pending.Select(s => Result(acc, s.Key, s.Label, FixOutcome.Failed, L.T("Stopped: {0}", why))));
                    try { nav.LeaveSettings(); } catch { }
                }
                finally { _learned.Save(); }
            }
            return results;
        }

        private List<FixResult> DoBatch(Account acc, SettingsNavigator nav, List<FixStep> batch, Action<string> progress, CancellationToken ct)
        {
            var results = new List<FixResult>();
            var tab = batch[0].Tab;
            nav.SelectTab(tab);
            var before = Flat(acc);
            var done = new List<Done>();
            var cleared = new Dictionary<FixStep, string>();
            var work = batch.ToList();
            foreach (var step in batch.Where(s => s.Kind == FixKind.Key && s.ClearFirst))
            {
                progress(L.T("clearing the keys of {0}…", step.Label));
                var row = FindStepRow(nav, step, tab, out var rowLabel);
                if (row == null)
                {
                    results.Add(Result(acc, step.Key, step.Label, FixOutcome.NotFound, L.T("Not found on the {0} tab.", tab)));
                    work.Remove(step);
                    continue;
                }
                row = nav.Focus(row, rowLabel, tab);
                nav.ClearKeys(row);
                cleared[step] = rowLabel;
            }
            foreach (var step in work)
            {
                progress(L.T("changing {0}…", step.Label));
                if (cleared.TryGetValue(step, out var clearedRow) && step.Keys.All(k => k == null))
                {
                    done.Add(new Done { Step = step, RowLabel = clearedRow, Changed = true });
                    continue;
                }
                var d = DoStep(nav, step, tab, out var problem);
                if (d != null) done.Add(d);
                else results.Add(Result(acc, step.Key, step.Label, problem == null ? FixOutcome.NotFound : FixOutcome.Failed,
                    problem ?? L.T("Not found on the {0} tab.", tab)));
            }
            if (done.Count == 0) { nav.DiscardPending(); return results; }

            var appliedUtc = DateTime.UtcNow.AddSeconds(-2);
            if (!nav.Apply())
            {
                // Changed on screen but no APPLY button: stop (leaving drops the change with DON'T SAVE).
                if (done.Any(x => x.Changed)) throw new UnexpectedScreenException("The APPLY button was not found after the change.");
                results.AddRange(done.Select(x => Result(acc, x.Step.Key, x.Step.Label, FixOutcome.AlreadyRight)));
                return results;
            }
            progress(L.T("saving (Fortnite saves about 20 seconds after APPLY)…"));
            WaitForSave(acc, appliedUtc, ct);
            var after = Flat(acc);
            if (done.Any(x => !Matches(x, Value(before, x.Step.Key), Value(after, x.Step.Key))))
            {
                // The game sometimes saves twice (once at once, once on a timer): give the second save a chance before undoing.
                if (WaitForSave(acc, DateTime.UtcNow.AddSeconds(-1), ct, 40, mustSave: false)) after = Flat(acc);
            }
            foreach (var x in done)
                Globals.WriteToLog("[GAMESYNC] fix: " + x.Step.Key + " file " + Value(before, x.Step.Key) + " -> " + Value(after, x.Step.Key) + " (wanted " + x.Step.To + ")");

            var batchKeys = new HashSet<string>(done.Select(x => x.Step.Key));
            var others = after.Keys.Union(before.Keys)
                .Where(k => !batchKeys.Contains(k) && Value(before, k) != Value(after, k)).ToList();
            if (others.Count > 0)
                Globals.WriteToLog("[GAMESYNC] fix: other values changed while saving: " + string.Join(", ", others.Take(8).Select(k => k + " " + Value(before, k) + " -> " + Value(after, k))));
            var undo = new List<Done>();
            foreach (var x in done)
            {
                var now = Value(after, x.Step.Key);
                if (Matches(x, Value(before, x.Step.Key), now))
                {
                    // Remember what it was and what it is now, so UNDO LAST FIX can put it back later.
                    var fixedResult = Result(acc, x.Step.Key, x.Step.Label, FixOutcome.Fixed);
                    fixedResult.From = Value(before, x.Step.Key);
                    fixedResult.To = now;
                    results.Add(fixedResult);
                    Learn(x, now);
                }
                else undo.Add(x);
            }
            if (undo.Count > 0) results.AddRange(Undo(acc, nav, tab, undo, before, after, others, ct));
            return results;
        }

        /// <summary>The step's row on the tab: by its known label, else (first time) by the words of its name. Null when not found.</summary>
        private ScreenRow FindStepRow(SettingsNavigator nav, FixStep step, string tab, out string foundLabel)
        {
            var rowLabel = step.RowLabel;
            foundLabel = rowLabel;
            ScreenRow row = null;
            if (rowLabel != null) row = nav.FindRow(s => InGameFix.LabelScore(s, rowLabel), 0.8, tab);
            if (row == null && !string.IsNullOrWhiteSpace(step.Hint))
            {
                // First time: look for the row whose words fit the setting's name best (rows that turned out wrong are skipped).
                _learned.Rows.TryGetValue(step.Key, out var known);
                var not = known?.NotRows ?? new List<string>();
                row = nav.FindRow(s => not.Any(n => InGameFix.LabelScore(s, n) >= 0.9) ? 0 : InGameFix.HintScore(s, step.Hint), 0.5, tab);
                if (row != null) { rowLabel = row.Label.Text; step.Confirmed = false; }
            }
            foundLabel = rowLabel;
            return row;
        }

        private Done DoStep(SettingsNavigator nav, FixStep step, string tab, out string problem)
        {
            problem = null;
            var row = FindStepRow(nav, step, tab, out var rowLabel);
            if (row == null) return null;

            row = nav.Focus(row, rowLabel, tab);
            var d = new Done { Step = step, RowLabel = rowLabel, Original = row.Value?.Text };
            bool ok;
            switch (step.Kind)
            {
                case FixKind.Toggle:
                case FixKind.Choice:
                    if (row.Value == null) { problem = L.T("This row has no value to choose."); return null; }
                    Func<string, bool> fits = s => InGameFix.SameText(s, step.TargetText) || InGameFix.Similarity(Norm(s), Norm(step.TargetText)) >= 0.8;
                    d.Changed = !fits(row.Value.Text);
                    ok = nav.SetByArrows(row, fits);
                    if (!ok) problem = L.T("The game has no option \"{0}\" here.", step.TargetText);
                    break;
                case FixKind.Number:
                    {
                        if (row.Value == null || !step.TargetNumber.HasValue) { problem = L.T("This row has no number to set."); return null; }
                        var shownText = row.Value.Text;
                        var shown = InGameFix.ShownNumber(shownText);
                        var slider = shownText.Contains("%");
                        var scale = InGameFix.ScaleFor(step.Key, _learned)
                                    ?? (step.CurrentNumber.HasValue && Math.Abs(step.CurrentNumber.Value) > 1e-9 && shown.HasValue ? shown.Value / step.CurrentNumber.Value : (slider ? 100 : 1));
                        var decimals = shownText.Contains(".") ? shownText.Split('.')[1].TakeWhile(char.IsDigit).Count() : 0;
                        var tol = 0.5 * Math.Pow(10, -decimals) + 1e-9;
                        var target = step.TargetNumber.Value * scale;
                        d.Scale = scale;
                        d.Tolerance = tol / scale;
                        d.Changed = !(shown.HasValue && Math.Abs(shown.Value - target) <= tol);
                        if (slider)
                        {
                            ok = nav.SetSlider(row, target, tol, out var reached);
                            // The bar may only get within a pixel of the target: the file is checked against what the screen reached.
                            if (ok && !double.IsNaN(reached)) d.Tolerance = (Math.Abs(reached - target) + tol) / scale;
                        }
                        else ok = nav.SetByArrows(row, s => InGameFix.ShownNumber(s) is double v && Math.Abs(v - target) <= tol,
                                                   s => InGameFix.ShownNumber(s) is double v ? Math.Sign(target - v) : 1);
                        if (!ok)
                        {
                            problem = L.T("Could not set {0} on screen.", target.ToString("0.###", CultureInfo.InvariantCulture));
                            if (slider && shown.HasValue) nav.SetSlider(row, shown.Value, tol); // put it back before anything is applied
                        }
                        break;
                    }
                case FixKind.Key:
                    ok = true;
                    d.Changed = true;
                    for (int slot = 0; slot < 2 && ok; slot++)
                        if (step.Keys[slot] != null) ok = nav.SetKey(row, slot, step.Keys[slot]);
                    if (!ok)
                    {
                        problem = L.T("The game did not take the key.");
                        nav.DiscardPending(); // drop a half-done change; the next step opens the tab again
                        nav.SelectTab(tab);
                    }
                    break;
                default:
                    problem = L.T("Not supported.");
                    return null;
            }
            return ok ? d : null;
        }

        private static string Norm(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        /// <summary>
        /// The file confirms the change. The game drops a setting from the file when it is set back to its default, so a
        /// setting that was stored and is gone after the change counts too (and teaches the default).
        /// </summary>
        private static bool Matches(Done x, string wasValue, string fileValue)
        {
            var s = x.Step;
            if (fileValue == ClientSettingsFile.GameDefault) return wasValue != ClientSettingsFile.GameDefault;
            if (s.Kind == FixKind.Key) return KeySlots.Same(fileValue, s.TargetText ?? s.To);
            if (s.To == ClientSettingsFile.GameDefault) return s.TargetText != null && InGameFix.ValueMatches(fileValue, s.TargetText);
            return s.Kind == FixKind.Number ? InGameFix.ValueMatches(fileValue, s.To, x.Tolerance) : InGameFix.ValueMatches(fileValue, s.To);
        }

        private void Learn(Done x, string fileValue)
        {
            if (!_learned.Rows.TryGetValue(x.Step.Key, out var row)) _learned.Rows[x.Step.Key] = row = new LearnedRow();
            row.Tab = x.Step.Tab;
            row.Row = x.RowLabel;
            if (x.Scale.HasValue) row.Scale = x.Scale;
            // Set to a value and the file dropped the setting: that value is the game's default (keys: not learned).
            if (fileValue == ClientSettingsFile.GameDefault && x.Step.Kind != FixKind.Key)
            {
                var def = x.Step.TargetText ?? (x.Step.To != ClientSettingsFile.GameDefault ? x.Step.To : null);
                if (def != null) _learned.Defaults[x.Step.Key] = def;
            }
        }

        /// <summary>Puts rows back to the value they had, APPLY, and reports what happened.</summary>
        private List<FixResult> Undo(Account acc, SettingsNavigator nav, string tab, List<Done> undo, Dictionary<string, string> before, Dictionary<string, string> after, List<string> others, CancellationToken ct)
        {
            var results = new List<FixResult>();
            var changedSomething = false;
            foreach (var x in undo)
            {
                if (!x.Step.Confirmed)
                {
                    if (!_learned.Rows.TryGetValue(x.Step.Key, out var row)) _learned.Rows[x.Step.Key] = row = new LearnedRow();
                    if (!row.NotRows.Contains(x.RowLabel)) row.NotRows.Add(x.RowLabel);
                    if (row.Row == x.RowLabel) row.Row = null;
                }
                var found = nav.FindRow(s => InGameFix.LabelScore(s, x.RowLabel), 0.8, tab);
                var back = false;
                if (found != null && x.Original != null && x.Step.Kind != FixKind.Key)
                {
                    found = nav.Focus(found, x.RowLabel, tab);
                    if (x.Step.Kind == FixKind.Number && found.Value != null && found.Value.Text.Contains("%") && InGameFix.ShownNumber(x.Original) is double orig)
                        back = nav.SetSlider(found, orig, 0.05);
                    else back = nav.SetByArrows(found, s => s == x.Original || InGameFix.SameText(s, x.Original));
                }
                else if (found != null && x.Step.Kind == FixKind.Key)
                {
                    // Keys: put the key that was there back in each slot we changed (when there was one); after a clear, both boxes.
                    var was = KeySlots.Parse(x.Step.From) ?? new string[2];
                    found = nav.Focus(found, x.RowLabel, tab);
                    back = KeySlots.Parse(x.Step.From) != null;
                    // A box that was empty can only be emptied again by clearing the row: then every key that was there is
                    // put back (only when all of them are keyboard keys, so nothing that can't be pressed is lost).
                    var clear = x.Step.ClearFirst || Enumerable.Range(0, 2).Any(i => x.Step.Keys[i] != null && was[i] == null);
                    if (back && clear)
                    {
                        back = was.All(k => k == null || GameKeys.IsKnown(k));
                        if (back) nav.ClearKeys(found);
                    }
                    for (int slot = 0; slot < 2 && back; slot++)
                        if (clear ? was[slot] != null : x.Step.Keys[slot] != null)
                            back &= was[slot] != null && GameKeys.IsKnown(was[slot]) && nav.SetKey(found, slot, was[slot]);
                }
                changedSomething |= back;
                var detail = !x.Step.Confirmed && others.Count > 0 && Value(after, x.Step.Key) == Value(before, x.Step.Key)
                    ? L.T("The row \"{0}\" turned out to be a different setting; it was put back.", x.RowLabel)
                    : L.T("The game saved {0} instead; it was put back.", Value(after, x.Step.Key));
                results.Add(Result(acc, x.Step.Key, x.Step.Label, back ? FixOutcome.Undone : FixOutcome.Failed,
                    back ? detail : L.T("It did not come out right and could not be put back automatically. Please check \"{0}\" on the {1} tab.", x.RowLabel, tab)));
            }
            if (changedSomething)
            {
                var appliedUtc = DateTime.UtcNow.AddSeconds(-2);
                if (nav.Apply()) WaitForSave(acc, appliedUtc, ct);
            }
            return results;
        }

        /// <summary>
        /// Waits for a save the game was asked for after <paramref name="sinceUtc"/> to finish, then for the local file to be
        /// written. Throws after <paramref name="seconds"/> when <paramref name="mustSave"/>, else returns false.
        /// </summary>
        private static bool WaitForSave(Account acc, DateTime sinceUtc, CancellationToken ct, int seconds = 90, bool mustSave = true)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                if (ct.WaitHandle.WaitOne(1000)) ct.ThrowIfCancellationRequested();
                var saved = FortniteLog.SaveFinishedAfter(FortniteLog.ReadText(), sinceUtc, out var ok);
                if (!saved.HasValue) continue;
                if (!ok) throw new UnexpectedScreenException("Fortnite could not save the settings.");
                // The file on disk is written by a background task around the same moment: wait until it is newer than the request.
                var path = ClientSettingsFile.PathFor(acc.Id);
                for (int i = 0; i < 20 && File.GetLastWriteTimeUtc(path) < sinceUtc; i++)
                    if (ct.WaitHandle.WaitOne(500)) ct.ThrowIfCancellationRequested();
                ct.WaitHandle.WaitOne(1000);
                return true;
            }
            if (mustSave) throw new UnexpectedScreenException("Fortnite did not save the settings within " + seconds + " seconds.");
            return false;
        }

        private static Dictionary<string, string> Flat(Account acc)
        {
            var r = ClientSettingsFile.ReadAccount(acc.Id, acc.Name);
            return r == null ? new Dictionary<string, string>() : r.Settings.ToDictionary(kv => kv.Key, kv => kv.Value.Value);
        }

        private static string Value(Dictionary<string, string> flat, string key) => flat.TryGetValue(key, out var v) ? v : ClientSettingsFile.GameDefault;
    }
}
