using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class AccountRowVm
    {
        public string AccountId { get; set; }
        public string Name { get; set; }
        public string Detail { get; set; }
        public bool IsMissing { get; set; }
        public bool IsCurrent { get; set; }
    }

    public sealed class ValueLineVm
    {
        public string Text { get; set; }
        public bool IsMissing { get; set; }
    }

    /// <summary>One row of the report: one setting. Values stay hidden until (i) is pressed.</summary>
    public sealed partial class DiffRowVm : ObservableObject
    {
        public DiffRowVm(SettingDiff diff, Action changed)
        {
            Diff = diff;
            _changed = changed;
            Players = string.Join(", ", diff.Outliers.Select(o => o.AccountName));
            HasMissing = diff.Outliers.Any(o => !o.IsRead);
            Summary = diff.HasMajority
                ? L.T("Most have: {0} ({1} of {2})", diff.Majority, diff.MajorityCount, diff.ReadCount)
                : L.T("No majority. Pick the value to use:");
            Lines = diff.Values.Select(v => new ValueLineVm
            {
                Text = v.IsRead ? v.AccountName + ": " + v.Value : v.AccountName + ": " + L.T("Not read"),
                IsMissing = !v.IsRead
            }).ToList();
        }

        private readonly Action _changed;
        public SettingDiff Diff { get; }
        public string Players { get; }
        public string Menu => Diff.Menu;
        public string Section => Diff.Section;
        public string Setting => Diff.Label;
        public bool HasMissing { get; }
        public string Summary { get; }
        public bool NeedsPick => !Diff.HasMajority;
        public List<string> Choices => Diff.DistinctValues;
        public List<ValueLineVm> Lines { get; }
        public string InfoName => L.T("Details for {0}", Diff.Label);
        public string SelectName => L.T("Include {0}", Diff.Label);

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

    public sealed partial class GameSyncViewModel : ObservableObject
    {
        private readonly ReadingStore _store;
        private readonly WatchService _watch;
        private List<AccountReading> _readings = new List<AccountReading>();
        private List<SettingDiff> _diffs = new List<SettingDiff>();
        private List<TodoItem> _todo = new List<TodoItem>();
        private string _currentAccountId;

        public GameSyncViewModel(ReadingStore store, WatchService watch)
        {
            _store = store;
            _watch = watch;
            _readings = store.Load();
            Rebuild();
            StatusText = L.T("Paused. Press WATCH to start.");
        }

        public ObservableCollection<AccountRowVm> Accounts { get; } = new ObservableCollection<AccountRowVm>();
        public ObservableCollection<DiffRowVm> Diffs { get; } = new ObservableCollection<DiffRowVm>();
        public ObservableCollection<TodoRowVm> Todo { get; } = new ObservableCollection<TodoRowVm>();

        [ObservableProperty] private string _statusText;
        [ObservableProperty] private bool _statusIsProblem;
        [ObservableProperty] private bool _isWatching;
        [ObservableProperty] private bool _isGuiding;
        [ObservableProperty] private string _guideTitle;
        [ObservableProperty] private string _guideNext;
        [ObservableProperty] private bool _showArrow = true;

        public string WatchButtonText => IsWatching ? L.T("PAUSE") : L.T("WATCH");
        public bool HasDiffs => Diffs.Count > 0;
        public bool CanCompare => _readings.Count(r => r.Settings.Count > 0) >= 2;
        public bool ShowNeedTwo => !CanCompare;
        public bool ShowNoDiffs => CanCompare && Diffs.Count == 0;
        public string DiffCountText => L.T("{0} settings differ", Diffs.Count);
        public bool? AllSelected
        {
            get => Diffs.Count == 0 ? false : Diffs.All(d => d.IsSelected) ? true : Diffs.Any(d => d.IsSelected) ? (bool?)null : false;
            set { var v = value != false; foreach (var d in Diffs) d.IsSelected = v; OnPropertyChanged(); }
        }

        /// <summary>The first unfinished to-do row that is on screen now: where the in-game arrow points.</summary>
        public SettingRow ArrowTarget { get; private set; }
        public GameCapture.GameWindow Game { get; private set; }
        public event Action ArrowChanged;

        partial void OnIsWatchingChanged(bool value) => OnPropertyChanged(nameof(WatchButtonText));
        partial void OnShowArrowChanged(bool value) => ArrowChanged?.Invoke();

        [RelayCommand]
        private void ToggleWatch()
        {
            if (_watch.IsWatching) _watch.Pause(); else { _watch.Start(); IsWatching = true; StatusText = L.T("Starting…"); StatusIsProblem = false; }
        }

        [RelayCommand]
        private void ReadAgain(string accountId)
        {
            _readings = _store.Forget(accountId);
            Rebuild();
        }

        [RelayCommand]
        private void ApplySelected()
        {
            IsGuiding = true;
            RebuildTodo(null);
        }

        [RelayCommand]
        private void StopGuide()
        {
            IsGuiding = false;
            _todo.Clear();
            Todo.Clear();
            ArrowTarget = null;
            ArrowChanged?.Invoke();
        }

        /// <summary>Called on the UI thread for every watch step.</summary>
        public void OnUpdate(WatchUpdate u)
        {
            IsWatching = _watch.IsWatching;
            Game = u.Game;
            if (u.AccountId != null && u.AccountId != _currentAccountId) { _currentAccountId = u.AccountId; RefreshCurrentMarks(); if (IsGuiding) RebuildTodo(null); }

            switch (u.State)
            {
                case WatchState.Paused: Status(L.T("Paused. Press WATCH to start."), false); IsWatching = false; break;
                case WatchState.StartingOcr: Status(L.T("Starting the text reader…"), false); break;
                case WatchState.OcrFailed: Status(L.T("The text reader could not start. See the log for details."), true); IsWatching = false; break;
                case WatchState.NoGame: Status(L.T("Waiting for Fortnite…"), false); break;
                case WatchState.GameNotInFront: Status(L.T("Bring Fortnite to the front, then open Settings > Video."), false); break;
                case WatchState.CantSee: Status(L.T("Can't see the game. In Fortnite set Window Mode to Windowed Fullscreen."), true); break;
                case WatchState.NotVideoTab: Status(L.T("Open Settings > Video in Fortnite."), false); break;
                case WatchState.UnknownAccount: Status(L.T("Signed in to an account that isn't saved in the switcher. Save it there first."), true); break;
                case WatchState.Reading: Status(L.T("Reading {0}… hold still.", u.AccountName), false); break;
                case WatchState.Read:
                    Status(L.T("Read {0} settings for {1}. Scroll down to read the rest.", u.Rows.Count, u.AccountName), false);
                    if (u.Readings != null) { _readings = u.Readings.ToList(); Rebuild(); }
                    break;
            }

            if (IsGuiding) UpdateGuide(u);
        }

        private void Status(string text, bool problem) { StatusText = text; StatusIsProblem = problem; }

        private void Rebuild()
        {
            var accounts = SafeAccounts();
            Accounts.Clear();
            foreach (var acc in accounts)
            {
                var r = _readings.FirstOrDefault(x => string.Equals(x.AccountId, acc.Id, StringComparison.OrdinalIgnoreCase));
                if (r == null || r.Settings.Count == 0)
                {
                    Accounts.Add(new AccountRowVm { AccountId = acc.Id, Name = acc.Name, Detail = L.T("Not read yet"), IsMissing = true, IsCurrent = acc.Id == _currentAccountId });
                    continue;
                }
                Accounts.Add(new AccountRowVm
                {
                    AccountId = acc.Id,
                    Name = acc.Name,
                    Detail = L.T("{0} settings · read {1}", r.Settings.Count, r.UpdatedUtc.ToLocalTime().ToString("g")),
                    IsCurrent = acc.Id == _currentAccountId
                });
            }

            var picked = Diffs.Where(d => d.Picked != null).ToDictionary(d => d.Diff.Key, d => d.Picked);
            var unselected = new HashSet<string>(Diffs.Where(d => !d.IsSelected).Select(d => d.Diff.Key));
            _diffs = SettingsCompare.Compare(_readings);
            Diffs.Clear();
            foreach (var d in _diffs)
            {
                var row = new DiffRowVm(d, OnSelectionChanged) { IsSelected = !unselected.Contains(d.Key) };
                if (picked.TryGetValue(d.Key, out var p) && d.DistinctValues.Contains(p)) row.Picked = p;
                Diffs.Add(row);
            }
            OnPropertyChanged(nameof(HasDiffs));
            OnPropertyChanged(nameof(CanCompare));
            OnPropertyChanged(nameof(ShowNeedTwo));
            OnPropertyChanged(nameof(ShowNoDiffs));
            OnPropertyChanged(nameof(DiffCountText));
            OnPropertyChanged(nameof(AllSelected));
            // The to-do list is NOT rebuilt here: while guiding it stays put so finished items tick instead of vanishing.
        }

        private void OnSelectionChanged()
        {
            OnPropertyChanged(nameof(AllSelected));
            if (IsGuiding) RebuildTodo(null);
        }

        private void RefreshCurrentMarks()
        {
            var rows = Accounts.ToList();
            Accounts.Clear();
            foreach (var r in rows) { r.IsCurrent = r.AccountId == _currentAccountId; Accounts.Add(r); }
        }

        private void RebuildTodo(IReadOnlyList<SettingRow> onScreen)
        {
            var selected = new HashSet<string>(Diffs.Where(d => d.IsSelected).Select(d => d.Diff.Key));
            var picked = Diffs.Where(d => !string.IsNullOrWhiteSpace(d.Picked)).ToDictionary(d => d.Diff.Key, d => d.Picked);
            var current = _readings.FirstOrDefault(r => string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase));
            _todo = SettingsCompare.BuildTodo(_diffs, selected, picked, current);
            if (onScreen != null) SettingsCompare.UpdateTodo(_todo, onScreen);
            ShowTodo(current, picked, selected);
        }

        private void UpdateGuide(WatchUpdate u)
        {
            if (u.Rows.Count > 0) SettingsCompare.UpdateTodo(_todo, u.Rows);
            var current = _readings.FirstOrDefault(r => string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase));
            ShowTodo(current, null, null);

            // Arrow: first unfinished item visible on screen now, only while the game is in front.
            var next = _todo.FirstOrDefault(t => !t.Done);
            ArrowTarget = next == null || u.State != WatchState.Read && u.State != WatchState.Reading ? null : u.Rows.FirstOrDefault(r => r.Key == next.Key);
            ArrowChanged?.Invoke();
        }

        private void ShowTodo(AccountReading current, IDictionary<string, string> picked, ISet<string> selected)
        {
            Todo.Clear();
            var name = current?.AccountName ?? SafeAccounts().FirstOrDefault(a => a.Id == _currentAccountId)?.Name;
            if (name == null)
            {
                GuideTitle = L.T("Sign in to an account in the switcher, then open Settings > Video in Fortnite.");
                GuideNext = "";
                return;
            }
            foreach (var t in _todo)
                Todo.Add(new TodoRowVm { Done = t.Done, Text = L.T("{0}: {1} → {2}", t.Label, t.From ?? L.T("not read"), t.To) });
            GuideTitle = _todo.Count == 0
                ? L.T("{0}: nothing to change.", name)
                : L.T("{0}: change these in Fortnite > Settings > Video ({1} of {2} done).", name, _todo.Count(t => t.Done), _todo.Count);

            // Which other accounts still need changes.
            var sel = selected ?? new HashSet<string>(Diffs.Where(d => d.IsSelected).Select(d => d.Diff.Key));
            var pick = picked ?? Diffs.Where(d => !string.IsNullOrWhiteSpace(d.Picked)).ToDictionary(d => d.Diff.Key, d => d.Picked);
            var others = _readings.Where(r => !string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase))
                .Where(r => SettingsCompare.BuildTodo(_diffs, sel, pick, r).Count > 0)
                .Select(r => r.AccountName).ToList();
            GuideNext = others.Count == 0 ? "" : L.T("Then switch to {0} in the switcher and do the same.", string.Join(", ", others));
        }

        private static List<Account> SafeAccounts()
        {
            try { return AccountService.GetAccounts(); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read saved accounts", ex); return new List<Account>(); }
        }
    }
}
