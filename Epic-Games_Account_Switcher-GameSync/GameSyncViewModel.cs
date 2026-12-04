using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed partial class AccountRowVm : ObservableObject
    {
        public string AccountId { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
        public bool IsMissing { get; set; }
        public bool IsCurrent { get; set; }
        public string CheckName => L.T("Include {0}", Name);
        [ObservableProperty] private bool _isChecked = true;
    }

    public sealed class ValueLineVm
    {
        public string Text { get; set; }
        public bool IsMissing { get; set; }
    }

    /// <summary>One row of the report: one setting. Values stay hidden until (i) is pressed.</summary>
    public sealed partial class DiffRowVm : ObservableObject
    {
        public DiffRowVm(SettingDiff diff, Action changed, LearnedMap learned = null)
        {
            Diff = diff;
            _changed = changed;
            var game = InGameFix.GameRow(diff.Key, learned);
            Setting = game?.Row ?? diff.Label;
            MenuText = game != null ? Title(game.Value.Tab) : diff.Menu;
            string Shown(string v) { var g = InGameFix.ShownInGame(diff.Key, v, learned); return g == null ? v : v + " (" + L.T("{0} in game", g) + ")"; }
            Players = string.Join(", ", diff.Outliers.Select(o => o.AccountName));
            HasMissing = diff.Outliers.Any(o => !o.IsRead);
            Summary = diff.HasMajority
                ? L.T("Most have: {0} ({1} of {2})", Shown(diff.Majority), diff.MajorityCount, diff.ReadCount)
                : L.T("No majority. Pick the value to use:");
            Lines = diff.Values.Select(v => new ValueLineVm
            {
                Text = v.IsRead ? v.AccountName + ": " + Shown(v.Value) : v.AccountName + ": " + L.T("Not read"),
                IsMissing = !v.IsRead
            }).ToList();
        }

        private readonly Action _changed;
        public SettingDiff Diff { get; }
        public string Players { get; }
        /// <summary>The game's tab name when the row is known, otherwise the report's menu group.</summary>
        public string Menu => MenuText;
        public string MenuText { get; }
        public string Section => Diff.Section;
        /// <summary>The game's own row label when known (built in or learned while fixing), otherwise from the file.</summary>
        public string Setting { get; }

        private static string Title(string tab) => string.IsNullOrEmpty(tab) ? tab : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tab.ToLowerInvariant());
        public bool HasMissing { get; }
        public string Summary { get; }
        public bool NeedsPick => !Diff.HasMajority;
        public List<string> Choices => Diff.DistinctValues;
        public List<ValueLineVm> Lines { get; }
        public string InfoName => L.T("Details for {0}", Setting);
        public string SelectName => L.T("Include {0}", Setting);

        [ObservableProperty] private bool _isSelected = true;
        [ObservableProperty] private bool _isExpanded;
        [ObservableProperty] private string _picked;

        partial void OnIsSelectedChanged(bool value) => _changed?.Invoke();
        partial void OnPickedChanged(string value) => _changed?.Invoke();

        [RelayCommand] private void ToggleDetails() => IsExpanded = !IsExpanded;
    }

    public sealed class TodoRowVm
    {
        public string Text { get; set; }
        public bool Done { get; set; }
        public string Mark => Done ? "✓" : "○";
    }

    /// <summary>
    /// Reads every saved account's Fortnite settings from the game's own per-account files, compares them and lists only
    /// what differs. REFRESH FROM FORTNITE first brings those files up to date, fully automatic (switch, start the game,
    /// wait for its sign-in, close it, next account).
    /// </summary>
    public sealed partial class GameSyncViewModel : ObservableObject
    {
        private readonly FortniteRefresher _refresher;
        private readonly bool _devMode;
        private readonly DispatcherTimer _timer;
        private List<AccountReading> _readings = new List<AccountReading>();
        private LearnedMap _learned = new LearnedMap();
        private List<SettingDiff> _diffs = new List<SettingDiff>();
        private List<TodoItem> _todo = new List<TodoItem>();
        private string _currentAccountId;
        private CancellationTokenSource _cts;

        public GameSyncViewModel(bool devMode)
        {
            _refresher = new FortniteRefresher(devMode);
            _devMode = devMode;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
            _timer.Tick += async (s, e) => await TickAsync();
            StatusText = L.T("Reading the settings files…");
        }

        public ObservableCollection<AccountRowVm> Accounts { get; } = new ObservableCollection<AccountRowVm>();
        public ObservableCollection<DiffRowVm> Diffs { get; } = new ObservableCollection<DiffRowVm>();
        public ObservableCollection<TodoRowVm> Todo { get; } = new ObservableCollection<TodoRowVm>();
        public ObservableCollection<TodoRowVm> FixReport { get; } = new ObservableCollection<TodoRowVm>();

        [ObservableProperty] private string _statusText;
        [ObservableProperty] private bool _statusIsProblem;
        [ObservableProperty] private bool _isRunning;
        [ObservableProperty] private bool _isGuiding;
        [ObservableProperty] private string _guideTitle;
        [ObservableProperty] private string _guideNext;
        [ObservableProperty] private bool _isConfirmingFix;
        [ObservableProperty] private string _fixSummary;
        [ObservableProperty] private bool _showFixReport;

        public bool IsIdle => !IsRunning;
        public bool HasDiffs => Diffs.Count > 0;
        public bool CanCompare => _readings.Count >= 2;
        public bool ShowNeedTwo => !CanCompare;
        public bool ShowNoDiffs => CanCompare && Diffs.Count == 0;
        public string DiffCountText => L.T("{0} settings differ", Diffs.Count);
        public bool? AllSelected
        {
            get => Diffs.Count == 0 ? false : Diffs.All(d => d.IsSelected) ? true : Diffs.Any(d => d.IsSelected) ? (bool?)null : false;
            set { var v = value != false; foreach (var d in Diffs) d.IsSelected = v; OnPropertyChanged(); }
        }

        partial void OnIsRunningChanged(bool value) => OnPropertyChanged(nameof(IsIdle));

        public async Task StartAsync()
        {
            await ReadFilesAsync();
            Status(L.T("Showing the settings Fortnite last saved on this PC. Press REFRESH FROM FORTNITE to update every account first."), false);
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            _cts?.Cancel();
        }

        [RelayCommand]
        private async Task Refresh()
        {
            if (IsRunning) return;
            var chosen = Accounts.Where(a => a.IsChecked).Select(a => a.AccountId).ToList();
            var accounts = SafeAccounts().Where(a => chosen.Contains(a.Id)).ToList();
            if (accounts.Count == 0) { Status(L.T("Tick at least one account."), true); return; }

            IsRunning = true;
            _cts = new CancellationTokenSource();
            var dispatcher = Application.Current.Dispatcher;
            List<RefreshResult> results = null;
            try
            {
                Status(L.T("Starting…"), false);
                results = await Task.Run(() => _refresher.RunAsync(accounts, s => dispatcher.BeginInvoke(new Action(() => Status(s, false))), _cts.Token));
            }
            catch (OperationCanceledException) { Status(L.T("Stopped."), false); }
            catch (InvalidOperationException ex) { Status(ex.Message, true); }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Refresh failed", ex);
                Status(L.T("The refresh stopped because of an error. See the log for details."), true);
            }
            finally
            {
                IsRunning = false;
                _cts.Dispose();
                _cts = null;
            }

            await ReadFilesAsync();
            if (results != null)
            {
                var failed = results.Where(r => r.Outcome != RefreshOutcome.Refreshed).ToList();
                Status(failed.Count == 0
                        ? L.T("Done. {0} accounts refreshed from Fortnite.", results.Count)
                        : L.T("Done. {0} of {1} refreshed. Not refreshed: {2}", results.Count - failed.Count, results.Count, string.Join("; ", failed.Select(f => f.AccountName + " (" + Describe(f) + ")"))),
                    failed.Count > 0);
            }
        }

        /// <summary>The approved changes per account (ticked accounts that differ from the chosen values).</summary>
        private List<FortniteFixer.AccountWork> FixWork(out int changes)
        {
            var diffs = _diffs.ToList();
            var sel = Selected();
            var pick = Picks();
            var chosen = new HashSet<string>(Accounts.Where(a => a.IsChecked).Select(a => a.AccountId), StringComparer.OrdinalIgnoreCase);
            var accounts = SafeAccounts();
            var work = new List<FortniteFixer.AccountWork>();
            changes = 0;
            foreach (var r in _readings.Where(r => chosen.Contains(r.AccountId)))
            {
                var n = SettingsCompare.BuildTodo(diffs, sel, pick, r).Count;
                var acc = accounts.FirstOrDefault(a => string.Equals(a.Id, r.AccountId, StringComparison.OrdinalIgnoreCase));
                if (n == 0 || acc == null) continue;
                changes += n;
                work.Add(new FortniteFixer.AccountWork { Account = acc, Todo = fresh => SettingsCompare.BuildTodo(diffs, sel, pick, WithDefaults(fresh, diffs) ?? r) });
            }
            return work;
        }

        /// <summary>A setting missing from a file is at the game default (as in the report).</summary>
        private static AccountReading WithDefaults(AccountReading fresh, List<SettingDiff> diffs)
        {
            if (fresh == null) return null;
            foreach (var d in diffs)
                if (!fresh.Settings.ContainsKey(d.Key))
                    fresh.Settings[d.Key] = new SettingValue { Menu = d.Menu, Section = d.Section, Label = d.Label, Value = ClientSettingsFile.GameDefault, ReadUtc = fresh.UpdatedUtc };
            InGameFix.UseKnownDefaults(new[] { fresh }, LearnedMap.Load());
            return fresh;
        }

        [RelayCommand]
        private void FixInGame()
        {
            if (IsRunning) return;
            var work = FixWork(out var changes);
            if (work.Count == 0) { Status(L.T("Nothing to change on the ticked accounts."), false); return; }
            FixSummary = L.T("Fortnite will open on {0} accounts, one after the other, and change {1} settings in its menus. This takes over the mouse and keyboard for about {2} minutes: don't use the PC until it finishes (STOP ends it). Every change is checked in the account's settings file afterwards, and put back if it did not come out right.",
                work.Count, changes, Math.Max(2, work.Count * 3 + changes / 4));
            IsConfirmingFix = true;
        }

        [RelayCommand]
        private void CancelFix() => IsConfirmingFix = false;

        [RelayCommand]
        private async Task StartFix()
        {
            IsConfirmingFix = false;
            if (IsRunning) return;
            var work = FixWork(out _);
            if (work.Count == 0) return;
            IsGuiding = false;
            IsRunning = true;
            _cts = new CancellationTokenSource();
            var dispatcher = Application.Current.Dispatcher;
            List<FixResult> results = null;
            try
            {
                Status(L.T("Starting…"), false);
                var fixer = new FortniteFixer(_devMode);
                results = await Task.Run(() => fixer.RunAsync(work, s => dispatcher.BeginInvoke(new Action(() => Status(s, false))), _cts.Token));
            }
            catch (OperationCanceledException) { Status(L.T("Stopped."), false); }
            catch (InvalidOperationException ex) { Status(ex.Message, true); }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Fix in game failed", ex);
                Status(L.T("Fixing stopped because of an error. See the log for details."), true);
            }
            finally
            {
                IsRunning = false;
                _cts.Dispose();
                _cts = null;
            }

            await ReadFilesAsync();
            if (results == null) return;
            FixReport.Clear();
            foreach (var r in results.OrderBy(r => r.AccountName).ThenBy(r => r.Outcome == FixOutcome.Fixed ? 0 : 1))
                FixReport.Add(new TodoRowVm { Done = r.Outcome == FixOutcome.Fixed || r.Outcome == FixOutcome.AlreadyRight, Text = DescribeFix(r) });
            ShowFixReport = FixReport.Count > 0;
            var fixedCount = results.Count(r => r.Outcome == FixOutcome.Fixed || r.Outcome == FixOutcome.AlreadyRight);
            Status(L.T("Done. {0} of {1} changes made. The list below says what happened to each.", fixedCount, results.Count), fixedCount < results.Count);
        }

        private static string DescribeFix(FixResult r)
        {
            string what;
            switch (r.Outcome)
            {
                case FixOutcome.Fixed: what = L.T("changed"); break;
                case FixOutcome.AlreadyRight: what = L.T("was already right"); break;
                case FixOutcome.Skipped: what = L.T("not changed"); break;
                case FixOutcome.NotFound: what = L.T("not found in the game"); break;
                case FixOutcome.Undone: what = L.T("put back"); break;
                default: what = L.T("failed"); break;
            }
            return r.AccountName + " › " + r.Label + ": " + what + (string.IsNullOrWhiteSpace(r.Detail) ? "" : " (" + r.Detail + ")");
        }

        [RelayCommand]
        private void CloseFixReport()
        {
            ShowFixReport = false;
            FixReport.Clear();
        }

        [RelayCommand]
        private void StopRefresh()
        {
            _cts?.Cancel();
            Status(L.T("Stopping after the current step…"), false);
        }

        [RelayCommand]
        private async Task ReadFiles() => await ReadFilesAsync();

        [RelayCommand]
        private void ApplySelected()
        {
            IsGuiding = true;
            RebuildTodo();
        }

        [RelayCommand]
        private void StopGuide()
        {
            IsGuiding = false;
            _todo.Clear();
            Todo.Clear();
        }

        private static string Describe(RefreshResult r)
        {
            switch (r.Outcome)
            {
                case RefreshOutcome.SwitchFailed: return string.IsNullOrWhiteSpace(r.Detail) ? L.T("switch failed") : r.Detail;
                case RefreshOutcome.GameDidNotStart: return string.IsNullOrWhiteSpace(r.Detail) ? L.T("Fortnite did not start") : r.Detail;
                case RefreshOutcome.WrongAccount: return L.T("Fortnite signed in to a different account");
                case RefreshOutcome.LoadFailed: return L.T("Fortnite could not load the settings");
                case RefreshOutcome.TimedOut: return L.T("took too long");
                case RefreshOutcome.NoFile: return L.T("no settings file");
                default: return r.Outcome.ToString();
            }
        }

        private void Status(string text, bool problem) { StatusText = text; StatusIsProblem = problem; }

        private async Task TickAsync()
        {
            if (IsRunning) return;
            string live = null;
            try { live = await Task.Run(() => AccountService.GetCurrentAccountId()); } catch { }
            var changed = !string.Equals(live, _currentAccountId, StringComparison.OrdinalIgnoreCase);
            _currentAccountId = live;
            if (changed) RefreshCurrentMarks();
            if (!IsGuiding) return;

            // While guiding, the signed-in account's file shows each change as soon as Fortnite saves it.
            var current = _readings.FirstOrDefault(r => string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase));
            if (current != null)
            {
                var fresh = await Task.Run(() => SafeRead(current.AccountId, current.AccountName));
                if (fresh != null && fresh.UpdatedUtc != current.UpdatedUtc) { await ReadFilesAsync(); return; }
            }
            if (changed) RebuildTodo();
        }

        private async Task ReadFilesAsync()
        {
            var accounts = SafeAccounts();
            var readings = await Task.Run(() =>
            {
                var list = accounts.Select(a => SafeRead(a.Id, a.Name)).Where(r => r != null).ToList();
                ClientSettingsFile.FillDefaults(list);
                InGameFix.UseKnownDefaults(list, _learned = LearnedMap.Load());
                return list;
            });
            try { _currentAccountId = await Task.Run(() => AccountService.GetCurrentAccountId()); } catch { }
            _readings = readings;
            Rebuild(accounts);
            if (IsGuiding) RebuildTodo();
        }

        private static AccountReading SafeRead(string id, string name)
        {
            try { return ClientSettingsFile.ReadAccount(id, name); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the settings file of " + Globals.SafeLogId(id), ex); return null; }
        }

        private void Rebuild(List<Account> accounts)
        {
            var uncheckedIds = new HashSet<string>(Accounts.Where(a => !a.IsChecked).Select(a => a.AccountId));
            Accounts.Clear();
            foreach (var acc in accounts)
            {
                var r = _readings.FirstOrDefault(x => string.Equals(x.AccountId, acc.Id, StringComparison.OrdinalIgnoreCase));
                Accounts.Add(new AccountRowVm
                {
                    AccountId = acc.Id,
                    Name = acc.Name,
                    IsChecked = !uncheckedIds.Contains(acc.Id),
                    IsMissing = r == null,
                    Detail = r == null ? L.T("No settings yet. Refresh to load them.") : L.T("Settings from {0}", r.UpdatedUtc.ToLocalTime().ToString("g")),
                    IsCurrent = string.Equals(acc.Id, _currentAccountId, StringComparison.OrdinalIgnoreCase)
                });
            }

            var picked = Diffs.Where(d => d.Picked != null).ToDictionary(d => d.Diff.Key, d => d.Picked);
            var unselected = new HashSet<string>(Diffs.Where(d => !d.IsSelected).Select(d => d.Diff.Key));
            _diffs = SettingsCompare.Compare(_readings)
                .OrderBy(d => d.Menu, StringComparer.Ordinal).ThenBy(d => d.Section, StringComparer.Ordinal).ThenBy(d => d.Label, StringComparer.Ordinal).ToList();
            Diffs.Clear();
            foreach (var d in _diffs)
            {
                var row = new DiffRowVm(d, OnSelectionChanged, _learned) { IsSelected = !unselected.Contains(d.Key) };
                if (picked.TryGetValue(d.Key, out var p) && d.DistinctValues.Contains(p)) row.Picked = p;
                Diffs.Add(row);
            }
            OnPropertyChanged(nameof(HasDiffs));
            OnPropertyChanged(nameof(CanCompare));
            OnPropertyChanged(nameof(ShowNeedTwo));
            OnPropertyChanged(nameof(ShowNoDiffs));
            OnPropertyChanged(nameof(DiffCountText));
            OnPropertyChanged(nameof(AllSelected));
        }

        private void OnSelectionChanged()
        {
            OnPropertyChanged(nameof(AllSelected));
            if (IsGuiding) RebuildTodo();
        }

        private void RefreshCurrentMarks()
        {
            var rows = Accounts.ToList();
            Accounts.Clear();
            foreach (var r in rows) { r.IsCurrent = string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase); Accounts.Add(r); }
        }

        private Dictionary<string, string> Picks() => Diffs.Where(d => !string.IsNullOrWhiteSpace(d.Picked)).ToDictionary(d => d.Diff.Key, d => d.Picked);
        private HashSet<string> Selected() => new HashSet<string>(Diffs.Where(d => d.IsSelected).Select(d => d.Diff.Key));

        private void RebuildTodo()
        {
            var current = _readings.FirstOrDefault(r => string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase));
            _todo = SettingsCompare.BuildTodo(_diffs, Selected(), Picks(), current);
            Todo.Clear();
            var name = current?.AccountName ?? SafeAccounts().FirstOrDefault(a => a.Id == _currentAccountId)?.Name;
            if (name == null)
            {
                GuideTitle = L.T("Sign in to a saved account with the switcher to see what to change on it.");
                GuideNext = "";
                return;
            }
            foreach (var t in _todo)
                Todo.Add(new TodoRowVm { Text = L.T("{0} › {1}: {2} → {3}", t.Section, t.Label, t.From ?? L.T("not read"), t.To) });
            GuideTitle = _todo.Count == 0
                ? L.T("{0}: nothing to change.", name)
                : L.T("{0}: change these {1} settings in Fortnite. This list updates as Fortnite saves them.", name, _todo.Count);

            var sel = Selected();
            var pick = Picks();
            var others = _readings.Where(r => !string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase))
                .Where(r => SettingsCompare.BuildTodo(_diffs, sel, pick, r).Count > 0)
                .Select(r => r.AccountName).ToList();
            GuideNext = others.Count == 0 ? "" : L.T("Also needs changes: {0}", string.Join(", ", others));
        }

        private static List<Account> SafeAccounts()
        {
            try { return AccountService.GetAccounts(); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read saved accounts", ex); return new List<Account>(); }
        }
    }
}
