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
        [ObservableProperty] private string _rank = L.T("Checking local rank records…");
        public string Detail { get; set; }
        public bool IsMissing { get; set; }
        public bool IsStale { get; set; }
        public bool IsCurrent { get; set; }
        public string CheckName => L.T("Include {0}", Name);
        [ObservableProperty] private bool _isChecked = true;
        [ObservableProperty] private string _runState;
        [ObservableProperty] private string _runKind;
        [ObservableProperty] private string _setId = "";
        [ObservableProperty] private string _setState;
        [ObservableProperty] private int _outOfStep;
        public bool HasSetState => SetState != null;
        public string SetPickerName => L.T("Settings set for {0}", Name);
        internal Action<AccountRowVm> SetChanged { get; set; }
        internal Action CheckChanged { get; set; }
        partial void OnSetIdChanged(string value) => SetChanged?.Invoke(this);
        partial void OnIsCheckedChanged(bool value) => CheckChanged?.Invoke();
        partial void OnSetStateChanged(string value) => OnPropertyChanged(nameof(HasSetState));
    }

    public sealed class ValueLineVm
    {
        public string Text { get; set; }
        public bool IsMissing { get; set; }
    }

    public sealed partial class ChoiceVm : ObservableObject
    {
        public string Value { get; set; }
        [ObservableProperty] private string _text;
        public override string ToString() => Text ?? "";
    }

    public sealed class TargetChoiceVm
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public string SetId { get; set; }
        public string Text { get; set; }
        public bool IsSet => !string.IsNullOrEmpty(SetId);
        public override string ToString() => Text ?? "";
    }

    public sealed partial class RowAccountVm : ObservableObject
    {
        private readonly Action _changed;
        public RowAccountVm(string accountId, string name, bool enabled, bool isOn, Action changed)
        {
            AccountId = accountId;
            Name = name;
            IsEnabled = enabled;
            _isOn = isOn;
            _changed = changed;
        }
        public string AccountId { get; }
        public string Name { get; }
        public bool IsEnabled { get; }
        public string ToggleName => L.T("Change {0} on this setting", Name);
        [ObservableProperty] private bool _isOn;
        partial void OnIsOnChanged(bool value) => _changed?.Invoke();
    }

    public sealed class ValueCellVm
    {
        public string Text { get; set; }
        public string Kind { get; set; }
        public string Tip { get; set; }
    }

    public sealed partial class DiffRowVm : ObservableObject
    {
        private readonly Action _changed;
        private readonly Action<DiffRowVm> _ignoreToggled;
        private readonly ShownFormat _format;
        private readonly SettingInfo _info;
        private string _referenceId, _referenceName, _fixedTarget;
        private bool _useFixed;

        public DiffRowVm(SettingDiff diff, Action changed, LearnedMap learned, bool ignored, Action<DiffRowVm> ignoreToggled, ISet<string> excludedIds = null)
        {
            Diff = diff;
            _changed = changed;
            _ignoreToggled = ignoreToggled;
            _format = InGameFix.FormatFor(diff.Key, learned);
            var sample = diff.Values.FirstOrDefault(v => v.IsRead)?.Value;
            _info = SettingCatalog.Describe(diff.Key, diff.Label, diff.Section, sample, sample, learned);
            IsIgnored = ignored;
            var game = InGameFix.GameRow(diff.Key, learned);
            Setting = game?.Row ?? diff.Label;
            MenuText = game != null ? Title(game.Value.Tab) : diff.Menu;
            IsGameName = game != null;
            Lines = diff.Values.Select(v => new ValueLineVm
            {
                Text = (v.IsRead ? v.AccountName + ": " + Long(v.Value) : v.AccountName + ": " + L.T("Not read")) + (v.IsIncluded ? "" : " (" + L.T("not included") + ")"),
                IsMissing = !v.IsRead
            }).ToList();
            Choices = new[] { new ChoiceVm { Value = "" } }
                .Concat(diff.DistinctValues.Select(v => new ChoiceVm { Value = v, Text = Long(v) })).ToList();
            RowAccounts = diff.Values.Select(v => new RowAccountVm(v.AccountId, v.AccountName, v.IsIncluded,
                v.IsIncluded && (excludedIds == null || !excludedIds.Contains(v.AccountId)), OnRowAccountChanged)).ToList();
            Refresh(null, null);
        }

        public SettingDiff Diff { get; }
        public string Menu => MenuText;
        public string MenuText { get; }
        public string Section => Diff.Section;
        public bool HasSection => !string.IsNullOrWhiteSpace(Diff.Section);
        public string Setting { get; }
        public bool IsGameName { get; }
        public bool IsFileName => !IsGameName;
        public string SettingTip => IsGameName ? Diff.Label : L.T("Name from the settings file; the game may call it a little differently.");
        public bool HasMissing => Diff.Values.Any(v => !v.IsRead);
        public string MissingMark => HasMissing ? "⚠ " : "";
        public List<ValueLineVm> Lines { get; }
        public List<RowAccountVm> RowAccounts { get; }
        public List<ValueCellVm> Cells { get; private set; } = new List<ValueCellVm>();
        public bool CanFix => _info.Kind != SettingKind.ViewOnly;
        public bool CannotFix => !CanFix;
        public string FixReason => CanFix ? "" : L.T("Change by hand: {0}", _info.ViewOnlyReason);
        public string InfoName => IsExpanded ? L.T("Hide the values of {0}", Setting) : L.T("Choose the value of {0}", Setting);
        public string DetailsButtonText => IsExpanded ? L.T("HIDE VALUES") : L.T("CHOOSE VALUE");
        public string SelectName => L.T("Include {0}", Setting);
        public string IgnoreName => IsIgnored ? L.T("Show {0}", Setting) : L.T("Hide {0}", Setting);
        public bool IsIgnored { get; }

        public HashSet<string> ExcludedIds => new HashSet<string>(RowAccounts.Where(a => a.IsEnabled && !a.IsOn).Select(a => a.AccountId), StringComparer.OrdinalIgnoreCase);

        public string Target { get; private set; }
        public string ChangeText { get; private set; }
        public List<ChoiceVm> Choices { get; }

        [ObservableProperty] private bool _isSelected = true;
        [ObservableProperty] private bool _isExpanded;
        [ObservableProperty] private string _picked = "";

        partial void OnIsSelectedChanged(bool value) => _changed?.Invoke();
        public string Chevron => IsExpanded ? "▾" : "▸";
        partial void OnIsExpandedChanged(bool value) { OnPropertyChanged(nameof(DetailsButtonText)); OnPropertyChanged(nameof(InfoName)); OnPropertyChanged(nameof(Chevron)); }
        partial void OnPickedChanged(string value)
        {
            if (value == null) { Picked = ""; return; }
            Recalculate();
            _changed?.Invoke();
        }

        private void OnRowAccountChanged()
        {
            Recalculate();
            _changed?.Invoke();
        }

        public bool NeedsValue => Target == null;

        public void Refresh(string referenceId, string referenceName) => Refresh(referenceId, referenceName, false, null);

        public void RefreshToSet(string setName, string setValue) => Refresh(null, setName, true, setValue);

        private void Refresh(string referenceId, string referenceName, bool useFixed, string fixedTarget)
        {
            _referenceId = referenceId;
            _referenceName = referenceName;
            _useFixed = useFixed;
            _fixedTarget = fixedTarget;
            var auto = useFixed ? fixedTarget : SettingsCompare.TargetOf(Diff, null, referenceId);
            Choices[0].Text = auto == null
                ? (useFixed ? L.T("{0} does not change it: pick a value", referenceName) : referenceId == null ? L.T("No majority: pick a value") : L.T("{0} has no value: pick one", referenceName))
                : useFixed ? L.T("Set {0}: {1}", referenceName, Short(auto))
                : referenceId == null ? L.T("Most common: {0}", Short(auto)) : L.T("Like {0}: {1}", referenceName, Short(auto));

            Recalculate();
        }

        private void Recalculate()
        {
            Target = !string.IsNullOrWhiteSpace(Picked) ? Picked : _useFixed ? _fixedTarget : SettingsCompare.TargetOf(Diff, null, _referenceId);
            var excluded = ExcludedIds;
            var view = new SettingDiff
            {
                Key = Diff.Key, Menu = Diff.Menu, Section = Diff.Section, Label = Diff.Label, Majority = Diff.Majority,
                Values = Diff.Values.Select(v => new AccountValue { AccountId = v.AccountId, AccountName = v.AccountName, Value = v.Value, IsIncluded = v.IsIncluded && !excluded.Contains(v.AccountId) }).ToList()
            };
            if (!CanFix) ChangeText = SettingsCompare.ChangeLine(view, null, Short) + "  —  " + FixReason;
            else if (Target != null && SettingsCompare.ToChange(view, Target).Count == 0) ChangeText = L.T("Nothing to change on the included accounts.");
            else ChangeText = SettingsCompare.ChangeLine(view, Target, Short) + (Target == null ? "  —  " + L.T("pick a value below") : "");
            Cells = view.Values.Select(v => Cell(v)).ToList();
            OnPropertyChanged(nameof(Target));
            OnPropertyChanged(nameof(ChangeText));
            OnPropertyChanged(nameof(NeedsValue));
            OnPropertyChanged(nameof(Cells));
        }

        private ValueCellVm Cell(AccountValue v)
        {
            var now = v.IsRead ? Short(v.Value) : L.T("not read");
            if (!v.IsIncluded) return new ValueCellVm { Text = now, Kind = "off", Tip = L.T("{0} is not included", v.AccountName) };
            if (Target == null || !CanFix) return new ValueCellVm { Text = now, Kind = v.IsRead ? "none" : "missing", Tip = v.AccountName };
            if (v.IsRead && SettingsCompare.Normalize(v.Value) == SettingsCompare.Normalize(Target))
                return new ValueCellVm { Text = "✓ " + now, Kind = "same", Tip = L.T("{0} already has this value", v.AccountName) };
            return new ValueCellVm { Text = now + " → " + Short(Target), Kind = "change", Tip = L.T("{0} changes to {1}", v.AccountName, Short(Target)) };
        }

        public string Short(string v)
        {
            if (v == null) return null;
            if (v.StartsWith("Data (", StringComparison.Ordinal))
            {
                var i = Diff.DistinctValues.FindIndex(x => x == v);
                return L.T("stored data {0}", i < 0 ? "?" : ((char)('A' + Math.Min(i, 25))).ToString());
            }
            if (Diff.Key.StartsWith("kbd|", StringComparison.Ordinal)) return SetRowVm.KeyText(v);
            return InGameFix.Shown(_format, v) ?? v;
        }

        private string Long(string v)
        {
            var g = InGameFix.Shown(_format, v);
            if (g != null) return g;
            if (_info.Kind == SettingKind.Number && InGameFix.TryNumber(v, out _)) return v + " (" + L.T("file value") + ")";
            return Short(v);
        }

        private static string Title(string tab) => string.IsNullOrEmpty(tab) ? tab : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tab.ToLowerInvariant());

        [RelayCommand] private void ToggleDetails() => IsExpanded = !IsExpanded;
        [RelayCommand] private void ToggleIgnore() => _ignoreToggled?.Invoke(this);
    }

    public sealed partial class DiffGroupVm : ObservableObject
    {
        public string Name { get; set; }
        public bool IsIgnoredGroup { get; set; }
        public ObservableCollection<DiffRowVm> Rows { get; } = new ObservableCollection<DiffRowVm>();
        [ObservableProperty] private bool _isExpanded;
        public string Header => (IsExpanded ? "▾  " : "▸  ") + Name + "  ·  " + Rows.Count;
        public string HeaderName => Rows.Count == 1 ? L.T("{0}, 1 setting", Name) : L.T("{0}, {1} settings", Name, Rows.Count);
        public IEnumerable<DiffRowVm> ExpandedRows => IsExpanded ? Rows : null;
        partial void OnIsExpandedChanged(bool value) { OnPropertyChanged(nameof(Header)); OnPropertyChanged(nameof(ExpandedRows)); }
        [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
    }

    public sealed class TodoRowVm
    {
        public string Text { get; set; }
        public bool Done { get; set; }
        public string Mark => Done ? "✓" : "○";
    }

    public sealed class ResultRowVm
    {
        public string Icon { get; set; }
        public string Kind { get; set; }
        public string Text { get; set; }
    }

    public sealed partial class GameSyncViewModel : ObservableObject
    {
        public enum RunKind { None, Refresh, Fix, Undo, Recover }

        private readonly FortniteRefresher _refresher;
        private readonly bool _devMode;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _runTimer;
        private List<AccountReading> _readings = new List<AccountReading>();
        private LearnedMap _learned = new LearnedMap();
        private List<SettingDiff> _diffs = new List<SettingDiff>();
        private List<TodoItem> _todo = new List<TodoItem>();
        private readonly IgnoredSettings _ignored = IgnoredSettings.Load();
        private LastFix _lastFix = LastFix.Load();
        private RunState _recovery;
        private string _currentAccountId;
        private CancellationTokenSource _cts;
        private readonly AccountPause _pause = new();
        [ObservableProperty] private bool _pauseRequested;
        public string PauseLabel => PauseRequested ? L.T("RESUME") : L.T("PAUSE");

        [RelayCommand]
        private void TogglePause()
        {
            if (!IsRunning || _cts.IsCancellationRequested) return;
            PauseRequested = !PauseRequested;
            _pause.Requested = PauseRequested;
            OnPropertyChanged(nameof(PauseLabel));
        }

        private RunKind _runKind;
        private DateTime _runStartedUtc, _safetyDeadlineUtc;
        private TimeSpan _estimate;
        private bool _stoppedByUser, _stoppedBySafety, _sleepAllowedEarly;
        private List<string> _runAccountIds = new List<string>();
        private readonly Dictionary<string, (string Text, string Kind)> _chips = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        private List<FortniteFixer.AccountWork> _pendingWork;
        private RunKind _pendingKind;
        private Func<Func<string, string, bool>, List<FortniteFixer.AccountWork>> _lastBuilder;
        private RunKind _lastKind;
        private List<FixResult> _lastResults = new List<FixResult>();

        public GameSyncViewModel(bool devMode)
        {
            _refresher = new FortniteRefresher(devMode) { Pause = _pause };
            _devMode = devMode;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
            _timer.Tick += async (s, e) => await TickAsync();
            _runTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _runTimer.Tick += (s, e) => RunTick();
            StatusText = L.T("Reading the settings files…");
        }

        public ObservableCollection<AccountRowVm> Accounts { get; } = new ObservableCollection<AccountRowVm>();
        public ObservableCollection<DiffRowVm> Diffs { get; } = new ObservableCollection<DiffRowVm>();
        public ObservableCollection<DiffGroupVm> Groups { get; } = new ObservableCollection<DiffGroupVm>();
        public ObservableCollection<TodoRowVm> Todo { get; } = new ObservableCollection<TodoRowVm>();
        public ObservableCollection<ResultRowVm> FixReport { get; } = new ObservableCollection<ResultRowVm>();
        public ObservableCollection<string> FixPlanLines { get; } = new ObservableCollection<string>();
        public ObservableCollection<string> FixPlanNotes { get; } = new ObservableCollection<string>();
        public ObservableCollection<TargetChoiceVm> TargetChoices { get; } = new ObservableCollection<TargetChoiceVm>();

        [ObservableProperty] private string _statusText;
        [ObservableProperty] private bool _statusIsProblem;
        [ObservableProperty] private bool _isRunning;
        [ObservableProperty] private bool _isGuiding;
        [ObservableProperty] private string _guideTitle;
        [ObservableProperty] private string _guideNext;
        [ObservableProperty] private bool _isConfirmingFix;
        [ObservableProperty] private string _fixPlanTitle;
        [ObservableProperty] private bool _showFixReport;
        [ObservableProperty] private string _fixCountsText;
        [ObservableProperty] private bool _hasRetry;
        [ObservableProperty] private TargetChoiceVm _target;
        [ObservableProperty] private bool _showRecovery;
        [ObservableProperty] private string _recoveryText;
        [ObservableProperty] private string _recoveryButton;
        [ObservableProperty] private string _staleNote;

        [ObservableProperty] private string _runTitle;
        [ObservableProperty] private string _progressPhase;
        [ObservableProperty] private double _progressPercent;
        [ObservableProperty] private string _progressDetail;
        [ObservableProperty] private string _timeLeftText;

        public RunKind CurrentRunKind => _runKind;
        public bool IsIdle => !IsRunning;

        private IEnumerable<DiffRowVm> Visible => Diffs.Where(d => !d.IsIgnored);
        public bool HasDiffs => Visible.Any();
        private List<AccountReading> _compared = new();
        public bool CanCompare => _compared.Count >= 2;
        public bool ShowNeedTwo => !CanCompare;
        public bool ShowNoDiffs => CanCompare && !HasDiffs;
        public string NoDifferencesText => IgnoredCount switch
        {
            0 => L.T("All compared settings match."),
            1 => L.T("1 difference hidden."),
            _ => L.T("{0} differences hidden.", IgnoredCount)
        };
        public bool HasStaleNote => !string.IsNullOrEmpty(StaleNote);
        public int IgnoredCount => Diffs.Count(d => d.IsIgnored);
        public string DiffCountText
        {
            get
            {
                var n = Visible.Count();
                var text = n == 1 ? L.T("1 setting differs") : L.T("{0} settings differ", n);
                return IgnoredCount == 0 ? text : text + " · " + L.T("{0} hidden", IgnoredCount);
            }
        }

        [ObservableProperty] private bool _showTable = true;
        public bool ShowTableView => CanCompare && ShowTable;
        public bool ShowListView => CanCompare && !ShowTable;
        public List<string> TableHeaders => _compared.Select(r => r.AccountId == Target?.AccountId ? L.T("{0} · Reference", r.AccountName) : r.AccountName).ToList();
        public List<DiffRowVm> TableRows => Visible.OrderBy(r => r.Menu, StringComparer.CurrentCulture).ThenBy(r => r.Setting, StringComparer.CurrentCulture).ToList();
        partial void OnShowTableChanged(bool value) { OnPropertyChanged(nameof(ShowTableView)); OnPropertyChanged(nameof(ShowListView)); }
        [RelayCommand] private void ShowAsList() => ShowTable = false;
        [RelayCommand] private void ShowAsTable() => ShowTable = true;

        public int CurrentStep => IsRunning ? (_runKind == RunKind.Refresh ? 1 : 3) : ShowFixReport ? 3 : ShowMySettings || HasDiffs ? 2 : 1;
        public bool IsStep1 => CurrentStep == 1;
        public bool IsStep2 => CurrentStep == 2 && ShowMySettings;
        public bool IsStep3 => CurrentStep == 2 && !ShowMySettings;
        public bool IsStep4 => CurrentStep == 3;
        public bool Step1Done => CurrentStep > 1;
        public bool Step2Done => CurrentStep == 3 && ShowMySettings;
        public bool Step3Done => CurrentStep == 3 && !ShowMySettings;

        public bool CanUndo => !IsRunning && _lastFix != null && _lastFix.Count > 0;
        public string UndoToolTip => _lastFix == null ? "" :
            L.T("Put back the {0} settings the fix of {1} changed. Fortnite opens on each account again, like a fix.", _lastFix.Count, _lastFix.FinishedUtc.ToLocalTime().ToString("g"));

        private int UnpickedCount => Visible.Count(d => d.IsSelected && d.NeedsValue);
        private string UnpickedNote => UnpickedCount == 0 ? ""
            : UnpickedCount == 1 ? L.T("1 ticked setting has no value picked yet and is skipped. Pick its value in the list.")
            : L.T("{0} ticked settings have no value picked yet and are skipped. Pick their values in the list.", UnpickedCount);

        public static string StopKeyText => L.T("Ctrl + Alt + End");
        public string StopToolTip => L.T("Stop after the current step ({0}).", StopKeyText);

        public bool CloseWhenIdle { get; private set; }
        [ObservableProperty] private bool _isConfirmingClose;
        public event Action CloseRequested;
        public event Action<string, string, bool> RunFinished;

        public bool? AllSelected
        {
            get => !HasDiffs ? false : Visible.All(d => d.IsSelected) ? true : Visible.Any(d => d.IsSelected) ? (bool?)null : false;
            set { var v = value != false; foreach (var d in Visible) d.IsSelected = v; OnPropertyChanged(); }
        }

        partial void OnIsRunningChanged(bool value)
        {
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(CanUndo));
            RaiseViews();
            RaiseSteps();
            if (value || !CloseWhenIdle) return;
            IsConfirmingClose = false;
            Application.Current?.Dispatcher?.BeginInvoke(new Action(() => CloseRequested?.Invoke()));
        }

        partial void OnShowFixReportChanged(bool value) => RaiseSteps();

        private bool _rebuilding;

        partial void OnTargetChanged(TargetChoiceVm value)
        {
            OnPropertyChanged(nameof(CanFixNow)); OnPropertyChanged(nameof(FixToolTip));
            if (_rebuilding) return;
            RebuildDiffs();
            OnSelectionChanged();
        }

        private void ApplyTarget(DiffRowVm row, TargetChoiceVm target)
        {
            if (target?.IsSet != true) { row.Refresh(target?.AccountId, target?.AccountName); return; }
            var set = _sets.Find(target.SetId);
            var value = set != null && !set.IsLeftAlone(row.Diff.Key) && set.Values.TryGetValue(row.Diff.Key, out var v) ? v : null;
            row.RefreshToSet(set?.Name ?? target.AccountName, value);
        }

        private void RefreshTargetChoices()
        {
            var targetKey = Target == null ? null : Target.AccountId + "|" + Target.SetId;
            var wanted = new[] { new TargetChoiceVm { Text = L.T("the most common value") } }
                .Concat(_readings.Select(r => new TargetChoiceVm { AccountId = r.AccountId, AccountName = r.AccountName, Text = L.T("like {0}", r.AccountName) }))
                .Concat(_sets.Sets.Select(s => new TargetChoiceVm { SetId = s.Id, AccountName = s.Name, Text = L.T("like set {0}", s.Name) }))
                .ToList();
            if (!wanted.Select(w => w.AccountId + "|" + w.SetId + "|" + w.Text).SequenceEqual(TargetChoices.Select(t => t.AccountId + "|" + t.SetId + "|" + t.Text)))
            {
                TargetChoices.Clear();
                foreach (var w in wanted) TargetChoices.Add(w);
            }
            Target = TargetChoices.FirstOrDefault(t => (t.AccountId + "|" + t.SetId) == targetKey) ?? TargetChoices[0];
        }

        private void RaiseSteps()
        {
            foreach (var p in new[] { nameof(CurrentStep), nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsStep4), nameof(Step1Done), nameof(Step2Done), nameof(Step3Done) })
                OnPropertyChanged(p);
        }

        public bool CanCloseNow()
        {
            if (!IsRunning) return true;
            if (!CloseWhenIdle) IsConfirmingClose = true;
            return false;
        }

        [RelayCommand]
        private void StopAndClose()
        {
            IsConfirmingClose = false;
            CloseWhenIdle = true;
            _stoppedByUser = true;
            _cts?.Cancel();
            Status(L.T("Stopping safely. This window closes once Fortnite is closed and your account is switched back."), false);
        }

        [RelayCommand]
        private void KeepRunning() => IsConfirmingClose = false;

        public void StopFromHotkey()
        {
            if (!IsRunning || _cts == null || _cts.IsCancellationRequested) return;
            StopRefresh();
        }

        [RelayCommand]
        private void ViewLogs()
        {
            if (!Globals.ShowLogFileInExplorer()) Status(L.T("The log folder could not be opened."), true);
        }

        public async Task StartAsync()
        {
            Status(L.T("Showing the settings Fortnite last saved on this PC. Select profiles to compare. Refresh opens Fortnite."), false);
            await ReadFilesAsync();
            await CheckInterruptedRunAsync();
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            _cts?.Cancel();
        }

        private async Task<T> RunAsync<T>(RunKind kind, IReadOnlyList<string> accountIds, TimeSpan estimate, Func<Action<RunProgress>, CancellationToken, Task<T>> body, bool recordRun = true, int changes = 0) where T : class
        {
            IsGuiding = false;
            ShowFixReport = false;
            _runKind = kind;
            _runAccountIds = accountIds.ToList();
            _chips.Clear();
            foreach (var id in _runAccountIds) _chips[id] = (L.T("Waiting"), "wait");
            ApplyChips();
            _stoppedByUser = _stoppedBySafety = _sleepAllowedEarly = false;
            _runStartedUtc = DateTime.UtcNow;
            _estimate = estimate;
            _safetyDeadlineUtc = _runStartedUtc + SafetyTimer.Budget(accountIds.Count, changes);
            RunTitle = TitleOf(kind);
            ProgressPhase = L.T("Starting…");
            ProgressPercent = 0;
            UpdateProgressDetail();
            _cts = new CancellationTokenSource();
            IsRunning = true;
            KeepAwake.Begin();
            _runTimer.Start();
            var dispatcher = Application.Current.Dispatcher;
            T result = null;
            Exception failure = null;
            try
            {
                Status(L.T("Starting…"), false);
                if (recordRun) await RecordRunAsync(kind);
                result = await Task.Run(() => body(p => dispatcher.BeginInvoke(new Action(() => OnProgress(p))), _cts.Token));
            }
            catch (OperationCanceledException)
            {
                Status(_stoppedBySafety
                    ? L.T("Stopped by the safety timer after {0} minutes. Fortnite was closed and your account switched back; the PC may sleep again.", (int)(DateTime.UtcNow - _runStartedUtc).TotalMinutes)
                    : L.T("Stopped."), _stoppedBySafety);
            }
            catch (PlainMessageException ex) { failure = ex; Status(ex.Message, true); }
            catch (Exception ex)
            {
                failure = ex;
                Globals.WriteToLog("[GAMESYNC] " + kind + " failed", ex);
                Status(kind == RunKind.Refresh ? L.T("The refresh stopped because of an error. Click VIEW LOGS for details.")
                    : L.T("Fixing stopped because of an error. Click VIEW LOGS for details."), true);
            }
            finally
            {
                _pause.Requested = PauseRequested = false;
                OnPropertyChanged(nameof(PauseLabel));
                _runTimer.Stop();
                KeepAwake.End();
                RunState.Clear();
                ProgressPercent = 100;
                IsRunning = false;
                _cts.Dispose();
                _cts = null;
            }
            if (result == null)
            {
                foreach (var id in _runAccountIds.Where(id => _chips.TryGetValue(id, out var c) && c.Kind != "done").ToList())
                    _chips[id] = _stoppedByUser || _stoppedBySafety ? (L.T("Stopped"), "wait") : (L.T("Failed"), "fail");
                ApplyChips();
                if (!_stoppedByUser) RunFinished?.Invoke(RunTitle, StatusText, true);
            }
            _runKind = RunKind.None;
            return result;
        }

        private static string TitleOf(RunKind kind)
        {
            switch (kind)
            {
                case RunKind.Refresh: return L.T("Refreshing Fortnite settings");
                case RunKind.Fix: return L.T("Fixing Fortnite settings");
                case RunKind.Undo: return L.T("Undoing the last fix");
                default: return L.T("Switching back");
            }
        }

        private async Task RecordRunAsync(RunKind kind)
        {
            var original = await Task.Run(() => FortniteRefresher.SafeCurrentAccountId());
            new RunState
            {
                StartedUtc = DateTime.UtcNow,
                Kind = kind.ToString(),
                OriginalAccountId = original,
                OriginalAccountName = SafeAccounts().FirstOrDefault(a => string.Equals(a.Id, original, StringComparison.OrdinalIgnoreCase))?.Name
            }.Save();
        }

        private void OnProgress(RunProgress p)
        {
            if (!IsRunning) return;
            ProgressPhase = p.Line;
            if (_cts != null && !_cts.IsCancellationRequested) Status(p.Line, false);
            ProgressPercent = Math.Round(p.Fraction * 100);
            for (int i = 0; i < _runAccountIds.Count; i++)
            {
                var id = _runAccountIds[i];
                if (i < p.Index) { if (_chips[id].Kind == "work" || _chips[id].Kind == "wait") _chips[id] = (L.T("Done"), "done"); }
                else if (i == p.Index) _chips[id] = (L.T("Working…"), "work");
            }
            ApplyChips();
            UpdateProgressDetail();
        }

        private void UpdateProgressDetail()
        {
            var elapsed = DateTime.UtcNow - _runStartedUtc;
            var p = ProgressPercent / 100.0;
            var left = p >= 0.08 ? TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - p) / p) : _estimate - elapsed;
            TimeLeftText = left.TotalSeconds < 60 ? L.T("less than a minute left") : L.T("about {0} min left", (int)Math.Ceiling(left.TotalMinutes));
            ProgressDetail = (int)ProgressPercent + "% · " + TimeLeftText;
        }

        private void RunTick()
        {
            if (!IsRunning) return;
            UpdateProgressDetail();
            var now = DateTime.UtcNow;
            if (now > _safetyDeadlineUtc && !_stoppedBySafety)
            {
                _stoppedBySafety = true;
                Globals.WriteToLog("[GAMESYNC] Safety timer reached after " + (int)(now - _runStartedUtc).TotalMinutes + " min; stopping the run safely.");
                _cts?.Cancel();
                Status(L.T("The safety timer ran out. Stopping safely: closing Fortnite and switching back…"), true);
            }
            if (now > _safetyDeadlineUtc + SafetyTimer.CleanupGrace && !_sleepAllowedEarly)
            {
                _sleepAllowedEarly = true;
                KeepAwake.End();
            }
        }

        private void ApplyChips()
        {
            foreach (var a in Accounts)
            {
                if (_chips.TryGetValue(a.AccountId, out var c)) { a.RunState = c.Text; a.RunKind = c.Kind; }
                else { a.RunState = null; a.RunKind = null; }
            }
        }

        [RelayCommand]
        private async Task Refresh()
        {
            if (IsRunning) return;
            var now = DateTime.UtcNow;
            var ticked = Accounts.Where(a => a.IsChecked).Select(a => a.AccountId).ToList();
            if (ticked.Count == 0) { Status(L.T("Tick at least one account."), true); return; }
            var chosen = Freshness.RefreshTargets(ticked.Select(id => (id, _readings.FirstOrDefault(r => string.Equals(r.AccountId, id, StringComparison.OrdinalIgnoreCase))?.UpdatedUtc)), now);
            var skipped = Accounts.Where(a => a.IsChecked && !chosen.Contains(a.AccountId)).Select(a => a.Name).ToList();
            var accounts = SafeAccounts().Where(a => chosen.Contains(a.Id)).ToList();
            if (accounts.Count == 0) { Status(L.T("Tick at least one account."), true); return; }

            var results = await RunAsync(RunKind.Refresh, accounts.Select(a => a.Id).ToList(), TimeSpan.FromMinutes(2 * accounts.Count),
                (report, ct) => _refresher.RunAsync(accounts, report, ct));

            if (results != null)
            {
                foreach (var r in results)
                    _chips[r.AccountId] = r.Outcome == RefreshOutcome.Refreshed ? (L.T("Done"), "done") : (L.T("Not refreshed"), "fail");
                foreach (var pending in accounts.Skip(results.Count)) _chips[pending.Id] = (L.T("Not started"), "wait");
                var failed = results.Where(r => r.Outcome != RefreshOutcome.Refreshed).ToList();
                Status(failed.Count == 0
                        ? (results.Count == 1 ? L.T("Done. 1 account refreshed from Fortnite.") : L.T("Done. {0} accounts refreshed from Fortnite.", results.Count))
                        : L.T("Stopped. {0} of {1} refreshed. Not refreshed: {2}", results.Count - failed.Count, accounts.Count, string.Join("; ", failed.Select(f => f.AccountName + " (" + Describe(f) + ")"))),
                    failed.Count > 0);
                if (skipped.Count > 0) Status(StatusText + " " + L.T("Skipped, read in the last day: {0}.", string.Join(", ", skipped)), failed.Count > 0);
                RunFinished?.Invoke(L.T("Refresh finished"), StatusText, failed.Count > 0);
            }
            await ReadFilesAsync();
        }

        private List<FortniteFixer.AccountWork> FixWork(Func<string, string, bool> only = null)
        {
            var diffs = _diffs.ToList();
            var sel = Selected();
            var pick = Picks();
            var exclusions = RowExclusions();
            var chosen = new HashSet<string>(Accounts.Where(a => a.IsChecked).Select(a => a.AccountId), StringComparer.OrdinalIgnoreCase);
            if (Target?.AccountId != null) chosen.Remove(Target.AccountId);
            var accounts = SafeAccounts();
            var work = new List<FortniteFixer.AccountWork>();
            foreach (var r in _readings.Where(r => chosen.Contains(r.AccountId)))
            {
                var id = r.AccountId;
                var preview = SettingsCompare.BuildTodo(diffs, sel, pick, r, false).Where(t => !IsExcluded(exclusions, id, t.Key) && (only == null || only(id, t.Key))).ToList();
                var acc = accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (preview.Count == 0 || acc == null) continue;
                work.Add(new FortniteFixer.AccountWork
                {
                    Account = acc,
                    Preview = preview,
                    Todo = fresh => SettingsCompare.BuildTodo(diffs, sel, pick, WithDefaults(fresh, diffs) ?? r, false).Where(t => !IsExcluded(exclusions, id, t.Key) && (only == null || only(id, t.Key))).ToList()
                });
            }
            return work;
        }

        private List<FortniteFixer.AccountWork> UndoWork(Func<string, string, bool> only = null)
        {
            var work = new List<FortniteFixer.AccountWork>();
            if (_lastFix == null) return work;
            var accounts = SafeAccounts();
            foreach (var rec in _lastFix.Accounts)
            {
                var acc = accounts.FirstOrDefault(a => string.Equals(a.Id, rec.AccountId, StringComparison.OrdinalIgnoreCase));
                if (acc == null) continue;
                var reading = _readings.FirstOrDefault(r => string.Equals(r.AccountId, rec.AccountId, StringComparison.OrdinalIgnoreCase));
                var preview = LastFix.UndoTodo(rec, reading).Where(t => only == null || only(rec.AccountId, t.Key)).ToList();
                if (preview.Count == 0) continue;
                var record = rec;
                work.Add(new FortniteFixer.AccountWork
                {
                    Account = acc,
                    Preview = preview,
                    Todo = fresh => LastFix.UndoTodo(record, fresh).Where(t => only == null || only(record.AccountId, t.Key)).ToList()
                });
            }
            return work;
        }

        private static AccountReading WithDefaults(AccountReading fresh, List<SettingDiff> diffs)
        {
            if (fresh == null) return null;
            foreach (var d in diffs)
                if (!fresh.Settings.ContainsKey(d.Key))
                    fresh.Settings[d.Key] = new SettingValue { Menu = d.Menu, Section = d.Section, Label = d.Label, Value = ClientSettingsFile.GameDefault, ReadUtc = fresh.UpdatedUtc };
            InGameFix.UseKnownDefaults(new[] { fresh }, LearnedMap.Load());
            return fresh;
        }

        public bool CanFixNow => ShowMySettings ? CanFixToSets : HasDiffs || Target?.IsSet == true;

        public string FixToolTip => ShowMySettings
            ? L.T("For each ticked account with a set: opens Fortnite and changes what differs from its set. Shows the list first; START begins.")
            : Target?.IsSet == true
                ? L.T("For each ticked account: opens Fortnite and changes what differs from set {0}. Shows the list first; START begins.", Target.AccountName)
                : L.T("For each ticked account: opens Fortnite and changes the ticked settings in its menus. Takes over the mouse and keyboard while it runs. Shows the list first; START begins.");

        [RelayCommand]
        private void Fix()
        {
            if (ShowMySettings) FixToSets();
            else FixInGame();
        }

        [RelayCommand]
        private void FixInGame()
        {
            if (IsRunning) return;
            if (Target?.IsSet == true)
            {
                var forced = ForcedSet(Target.SetId);
                if (forced == null) return;
                var exclusions = RowExclusions();
                _lastBuilder = only => SetWork((id, key) => !IsExcluded(exclusions, id, key) && (only == null || only(id, key)), forced);
                ShowPlan(RunKind.Fix, _lastBuilder(null));
                return;
            }
            _lastBuilder = only => FixWork(only);
            ShowPlan(RunKind.Fix, FixWork());
        }

        private SettingsSet ForcedSet(string setId)
        {
            var live = _sets.Find(setId);
            if (live == null) return null;
            var set = new SettingsSet { Id = live.Id, Name = live.Name, Values = new Dictionary<string, string>(live.Values, StringComparer.Ordinal), LeaveAlone = live.LeaveAlone.ToList() };
            foreach (var row in Diffs)
            {
                var key = row.Diff.Key;
                if (row.IsIgnored || !row.IsSelected) { set.SetLeaveAlone(key, true); continue; }
                if (string.IsNullOrWhiteSpace(row.Picked)) continue;
                set.Values[key] = row.Picked;
                set.SetLeaveAlone(key, false);
            }
            return set;
        }

        [RelayCommand]
        private void UndoLastFix()
        {
            if (IsRunning || _lastFix == null) return;
            _lastBuilder = only => UndoWork(only);
            var work = UndoWork();
            if (work.Count == 0)
            {
                Status(L.T("Nothing to undo: the settings the last fix changed have been changed again since. Refresh first if you changed them in the game."), false);
                return;
            }
            ShowPlan(RunKind.Undo, work);
        }

        [RelayCommand]
        private void RetryFailed()
        {
            if (IsRunning || _lastBuilder == null) return;
            var failed = new HashSet<string>(_lastResults.Where(IsRetryable).Select(r => r.AccountId + "|" + r.Key), StringComparer.OrdinalIgnoreCase);
            var work = _lastBuilder((id, key) => failed.Contains(id + "|" + key));
            if (work.Count == 0) { Status(L.T("Nothing left to retry: those settings are right now, or no longer selected."), false); return; }
            ShowPlan(_lastKind, work);
        }

        private static bool IsRetryable(FixResult r) => r.Outcome == FixOutcome.Failed || r.Outcome == FixOutcome.NotFound || r.Outcome == FixOutcome.Undone;

        private void ShowPlan(RunKind kind, List<FortniteFixer.AccountWork> work)
        {
            if (work.Count == 0) { Status((L.T("Nothing to change on the ticked accounts.") + " " + UnpickedNote).Trim(), UnpickedCount > 0); return; }
            var changes = work.Sum(w => w.Preview.Count);
            var minutes = Math.Max(2, work.Count * 3 + changes / 4);
            FixPlanTitle = kind == RunKind.Undo
                ? (changes == 1 ? L.T("Put back 1 setting, about {0} minutes:", minutes) : L.T("Put back {0} settings on {1} accounts, about {2} minutes:", changes, work.Count, minutes))
                : (changes == 1 ? L.T("Change 1 setting, about {0} minutes:", minutes) : L.T("Change {0} settings on {1} accounts, about {2} minutes:", changes, work.Count, minutes));
            FixPlanLines.Clear();
            foreach (var w in work)
            {
                FixPlanLines.Add(w.Preview.Count == 1 ? L.T("{0}: 1 change", w.Account.Name) : L.T("{0}: {1} changes", w.Account.Name, w.Preview.Count));
                foreach (var t in w.Preview)
                    FixPlanLines.Add("      •  " + L.T("{0}: {1} → {2}", NameOf(t.Key, t.Label), t.From == null ? L.T("not read") : ShownValue(t.Key, t.From), ShownValue(t.Key, t.To)));
            }
            FixPlanNotes.Clear();
            FixPlanNotes.Add(L.T("Fortnite opens on each account in turn. The app uses the mouse and keyboard: please don't touch them."));
            FixPlanNotes.Add(L.T("Press {0} to stop at any time.", StopKeyText));
            FixPlanNotes.Add(L.T("Each change is checked in the account's settings file afterwards, and put back if it didn't come out right."));
            FixPlanNotes.Add(L.T("The PC is kept awake for up to {0} minutes; then the run stops safely.", (int)SafetyTimer.Budget(work.Count, changes).TotalMinutes));
            if (minutes > 60) FixPlanNotes.Add(L.T("This is a long run. Untick or HIDE the settings you don't mind, or fix a few accounts at a time."));
            if (kind == RunKind.Fix && UnpickedCount > 0) FixPlanNotes.Add(UnpickedNote);
            _pendingWork = work;
            _pendingKind = kind;
            IsConfirmingFix = true;
        }

        [RelayCommand]
        private void CancelFix()
        {
            IsConfirmingFix = false;
            _pendingWork = null;
        }

        [RelayCommand]
        private async Task StartFix()
        {
            IsConfirmingFix = false;
            var work = _pendingWork;
            var kind = _pendingKind;
            _pendingWork = null;
            if (IsRunning || work == null || work.Count == 0) return;
            var changes = work.Sum(w => w.Preview.Count);
            var results = await RunAsync(kind, work.Select(w => w.Account.Id).ToList(), TimeSpan.FromMinutes(Math.Max(2, work.Count * 3 + changes / 4)),
                (report, ct) => new FortniteFixer(_devMode, _sets.SpeedValue) { Pause = _pause }.RunAsync(work, report, ct), changes: changes);

            if (results != null)
            {
                _lastKind = kind;
                _lastResults = results;
                RememberForUndo(kind, results);
                ShowResults(results);
            }
            await ReadFilesAsync();
        }

        private void RememberForUndo(RunKind kind, List<FixResult> results)
        {
            if (kind == RunKind.Fix)
            {
                var record = LastFix.From(results, DateTime.UtcNow);
                if (record.Count > 0) { record.Save(); _lastFix = record; }
            }
            else if (kind == RunKind.Undo && _lastFix != null)
            {
                foreach (var r in results.Where(r => r.Outcome == FixOutcome.Fixed || r.Outcome == FixOutcome.AlreadyRight))
                    foreach (var a in _lastFix.Accounts.Where(a => string.Equals(a.AccountId, r.AccountId, StringComparison.OrdinalIgnoreCase)))
                        a.Items.RemoveAll(i => i.Key == r.Key);
                _lastFix.Accounts.RemoveAll(a => a.Items.Count == 0);
                if (_lastFix.Count == 0) { LastFix.Clear(); _lastFix = null; } else _lastFix.Save();
            }
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(UndoToolTip));
        }

        private void ShowResults(List<FixResult> results)
        {
            FixReport.Clear();
            int Rank(FixResult r) => r.Outcome == FixOutcome.Failed || r.Outcome == FixOutcome.NotFound ? 0 : r.Outcome == FixOutcome.Undone ? 1 : r.Outcome == FixOutcome.Skipped ? 2 : 3;
            foreach (var r in results.OrderBy(Rank).ThenBy(r => r.AccountName).ThenBy(r => r.Label))
            {
                var (icon, kind, what) = Outcome(r.Outcome);
                FixReport.Add(new ResultRowVm
                {
                    Icon = icon,
                    Kind = kind,
                    Text = r.AccountName + " › " + NameOf(r.Key, r.Label) + ": " + what + (string.IsNullOrWhiteSpace(r.Detail) ? "" : " (" + r.Detail + ")")
                });
            }
            int Count(params FixOutcome[] o) => results.Count(r => o.Contains(r.Outcome));
            var parts = new List<string>();
            void Part(int n, string text) { if (n > 0) parts.Add(text); }
            Part(Count(FixOutcome.Fixed), "✓ " + L.T("{0} changed", Count(FixOutcome.Fixed)));
            Part(Count(FixOutcome.AlreadyRight), "= " + L.T("{0} already right", Count(FixOutcome.AlreadyRight)));
            Part(Count(FixOutcome.Undone), "↺ " + L.T("{0} put back", Count(FixOutcome.Undone)));
            Part(Count(FixOutcome.Failed, FixOutcome.NotFound), "✗ " + L.T("{0} failed", Count(FixOutcome.Failed, FixOutcome.NotFound)));
            Part(Count(FixOutcome.Skipped), "– " + L.T("{0} skipped", Count(FixOutcome.Skipped)));
            FixCountsText = string.Join("   ", parts);
            HasRetry = results.Any(IsRetryable);
            ShowFixReport = FixReport.Count > 0;

            foreach (var g in results.GroupBy(r => r.AccountId ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var problems = g.Count(r => IsRetryable(r));
                if (g.Key.Length > 0) _chips[g.Key] = problems == 0 ? (L.T("Done"), "done") : (problems == 1 ? L.T("1 problem") : L.T("{0} problems", problems), "fail");
            }
            ApplyChips();

            var good = Count(FixOutcome.Fixed, FixOutcome.AlreadyRight);
            var problem = good < results.Count;
            Status(L.T("Done. {0} of {1} changes made. The list below says what happened to each.", good, results.Count), problem);
            RunFinished?.Invoke(_lastKind == RunKind.Undo ? L.T("Undo finished") : L.T("Fix finished"), FixCountsText, problem);
        }

        private static (string Icon, string Kind, string What) Outcome(FixOutcome o)
        {
            switch (o)
            {
                case FixOutcome.Fixed: return ("✓", "ok", L.T("changed"));
                case FixOutcome.AlreadyRight: return ("=", "same", L.T("was already right"));
                case FixOutcome.Undone: return ("↺", "back", L.T("put back"));
                case FixOutcome.Skipped: return ("–", "skip", L.T("skipped"));
                case FixOutcome.NotFound: return ("✗", "fail", L.T("not found in the game"));
                default: return ("✗", "fail", L.T("failed"));
            }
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
            _stoppedByUser = true;
            _cts?.Cancel();
            Status(L.T("Stopping after the current step…"), false);
        }

        private async Task CheckInterruptedRunAsync()
        {
            var state = RunState.Load();
            if (state == null) return;
            var gameRunning = FortniteRefresher.IsGameRunning();
            var current = await Task.Run(() => FortniteRefresher.SafeCurrentAccountId());
            var original = state.OriginalAccountId;
            var known = original != null && SafeAccounts().Any(a => string.Equals(a.Id, original, StringComparison.OrdinalIgnoreCase));
            var wrongAccount = known && !string.Equals(current, original, StringComparison.OrdinalIgnoreCase);
            if (!gameRunning && !wrongAccount) { RunState.Clear(); return; }

            _recovery = state;
            var name = state.OriginalAccountName ?? L.T("your starting account");
            RecoveryText = L.T("The last run did not finish (the app or the PC may have closed during it).")
                           + (gameRunning ? " " + L.T("Fortnite is still open.") : "")
                           + (wrongAccount ? " " + L.T("{0} was signed in before it.", name) : "");
            RecoveryButton = wrongAccount ? (gameRunning ? L.T("CLOSE FORTNITE AND SWITCH BACK TO {0}", name.ToUpperInvariant()) : L.T("SWITCH BACK TO {0}", name.ToUpperInvariant())) : L.T("CLOSE FORTNITE");
            ShowRecovery = true;
            RunFinished?.Invoke(L.T("The last run did not finish"), RecoveryText, true);
        }

        [RelayCommand]
        private async Task Recover()
        {
            var state = _recovery;
            if (IsRunning || state == null) return;
            ShowRecovery = false;
            var result = await RunAsync(RunKind.Recover, new List<string>(), TimeSpan.FromMinutes(2), async (report, ct) =>
            {
                using (var signal = ExternalAutomation.TryBegin(_devMode))
                {
                    if (signal == null) throw new PlainMessageException(L.T("Another settings refresh is already running."));
                    report(new RunProgress { Phase = L.T("closing Fortnite…"), Fraction = 0.2 });
                    await FortniteRefresher.CloseGameAsync(null, CancellationToken.None);
                    var original = state.OriginalAccountId;
                    if (original != null && SafeAccounts().Any(a => string.Equals(a.Id, original, StringComparison.OrdinalIgnoreCase))
                        && !string.Equals(FortniteRefresher.SafeCurrentAccountId(), original, StringComparison.OrdinalIgnoreCase))
                    {
                        report(new RunProgress { Phase = L.T("Switching back to the account you started with…"), Fraction = 0.5 });
                        if (!await FortniteRefresher.SwitchAsync(original, null, ct)) throw new PlainMessageException(L.T("Could not switch back. Use the switcher to sign in to {0}.", state.OriginalAccountName ?? ""));
                    }
                    return "ok";
                }
            }, recordRun: false);
            if (result != null)
            {
                _recovery = null;
                Status(L.T("All put right: Fortnite is closed and your starting account is signed in again."), false);
            }
            await ReadFilesAsync();
        }

        [RelayCommand]
        private void DismissRecovery()
        {
            ShowRecovery = false;
            _recovery = null;
            RunState.Clear();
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
                case RefreshOutcome.LoadFailed: return r.Detail ?? L.T("Fortnite could not load the settings");
                case RefreshOutcome.TimedOut: return L.T("took too long");
                case RefreshOutcome.NoFile: return L.T("no settings file");
                default: return r.Outcome.ToString();
            }
        }

        private void Status(string text, bool problem) { StatusText = text; StatusIsProblem = problem; }

        private string NameOf(string key, string label) => InGameFix.GameRow(key, _learned)?.Row ?? label;

        private string ShownValue(string key, string fileValue)
        {
            var row = Diffs.FirstOrDefault(d => d.Diff.Key == key);
            if (row != null) return row.Short(fileValue);
            if (fileValue == ClientSettingsFile.GameDefault) return L.T("game default");
            if (key != null && key.StartsWith("kbd|", StringComparison.Ordinal)) return KeySlots.Parse(fileValue) is string[] slots ? string.Join(" / ", slots.Select(k => k == null ? "–" : KeyNames.Display(k))) : fileValue;
            return InGameFix.ShownInGame(key, fileValue, _learned) ?? fileValue;
        }

        private async Task TickAsync()
        {
            if (IsRunning) return;
            string live = null;
            try { live = await Task.Run(() => AccountService.GetCurrentAccountId()); } catch { }
            var changed = !string.Equals(live, _currentAccountId, StringComparison.OrdinalIgnoreCase);
            _currentAccountId = live;
            if (changed) RefreshCurrentMarks();
            if (!IsGuiding) return;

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
            var accounts = await Task.Run(SafeAccounts);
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
            var ids = accounts.Select(a => a.Id).ToList();
            var ranks = await Task.Run(() => FortniteRanks.RecentRanks(ids));
            if (!ReferenceEquals(readings, _readings)) return;
            foreach (var row in Accounts)
                row.Rank = ranks.TryGetValue(row.AccountId, out var rank) ? rank : L.T("Rank unavailable in recent game logs.");
        }

        private static AccountReading SafeRead(string id, string name)
        {
            try { return SettingsSnapshots.Read(id, name); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the settings file of " + Globals.SafeLogId(id), ex); return null; }
        }

        private void Rebuild(List<Account> accounts)
        {
            var now = DateTime.UtcNow;
            var uncheckedIds = new HashSet<string>(Accounts.Where(a => !a.IsChecked).Select(a => a.AccountId));
            Accounts.Clear();
            foreach (var acc in accounts)
            {
                var r = _readings.FirstOrDefault(x => string.Equals(x.AccountId, acc.Id, StringComparison.OrdinalIgnoreCase));
                var stale = r != null && Freshness.IsStale(r.UpdatedUtc, now);
                Accounts.Add(new AccountRowVm
                {
                    AccountId = acc.Id,
                    Name = acc.Name,
                    IsChecked = !uncheckedIds.Contains(acc.Id),
                    IsMissing = r == null,
                    IsStale = stale,
                    Detail = r == null ? L.T("No settings yet. Refresh to load them.")
                        : L.T("Settings from {0} ({1})", r.UpdatedUtc.ToLocalTime().ToString("g"), Freshness.Age(r.UpdatedUtc, now))
                          + (r.IsKeptCopy ? " · " + L.T("the app's copy") : ""),
                    IsCurrent = string.Equals(acc.Id, _currentAccountId, StringComparison.OrdinalIgnoreCase),
                    SetId = _sets.SetFor(acc.Id)?.Id ?? "",
                    SetChanged = AssignSet,
                    CheckChanged = OnAccountCheckChanged
                });
            }
            ApplyChips();
            _rebuilding = true;
            LoadSetsUi();
            RefreshTargetChoices();
            _rebuilding = false;
            RebuildDiffs();
        }

        [RelayCommand]
        private void SelectProfiles(string mode)
        {
            if (IsRunning) return;
            _rebuilding = true;
            try
            {
                foreach (var row in Accounts) row.IsChecked = mode == "all";
            }
            finally { _rebuilding = false; }
            OnAccountCheckChanged();
        }

        private void OnAccountCheckChanged()
        {
            if (_rebuilding) return;
            RebuildDiffs();
            OnPropertyChanged(nameof(OutOfStepTotal));
            if (IsGuiding) RebuildTodo();
        }

        private readonly HashSet<string> _unselected = new();
        private readonly Dictionary<string, HashSet<string>> _excluded = new();

        private void RebuildDiffs()
        {
            var staleNames = Accounts.Where(a => a.IsChecked && a.IsStale).Select(a => a.Name).ToList();
            StaleNote = staleNames.Count == 0 ? null
                : L.T("{0}: read more than {1} days ago. Local comparison uses these older saves.", string.Join(", ", staleNames), (int)Freshness.StaleAfter.TotalDays);
            OnPropertyChanged(nameof(HasStaleNote));

            var target = Target ?? TargetChoices.FirstOrDefault();
            foreach (var row in Diffs)
            {
                var key = row.Diff.Key;
                if (row.IsSelected) _unselected.Remove(key);
                else _unselected.Add(key);
                if (!_excluded.TryGetValue(key, out var ids)) _excluded[key] = ids = new(StringComparer.OrdinalIgnoreCase);
                foreach (var profile in row.RowAccounts.Where(a => a.IsEnabled))
                    if (profile.IsOn) ids.Remove(profile.AccountId);
                    else ids.Add(profile.AccountId);
            }
            var picked = Diffs.Where(d => !string.IsNullOrWhiteSpace(d.Picked)).ToDictionary(d => d.Diff.Key, d => d.Picked);
            var included = new HashSet<string>(Accounts.Where(a => a.IsChecked).Select(a => a.AccountId), StringComparer.OrdinalIgnoreCase);
            if (target?.AccountId != null) included.Remove(target.AccountId);
            _compared = SettingsCompare.Scope(_readings, included, target?.AccountId);
            BuildComparison(_compared, included, target, picked);
        }

        private void BuildComparison(List<AccountReading> _readings, HashSet<string> included, TargetChoiceVm target,
            Dictionary<string, string> picked)
        {
            _diffs = SettingsCompare.Compare(_readings, included)
                .OrderBy(d => d.Menu, StringComparer.Ordinal).ThenBy(d => d.Section, StringComparer.Ordinal).ThenBy(d => d.Label, StringComparer.Ordinal).ToList();
            Diffs.Clear();
            foreach (var d in _diffs)
            {
                _excluded.TryGetValue(d.Key, out var ex);
                var row = new DiffRowVm(d, OnSelectionChanged, _learned, _ignored.Contains(d.Key), ToggleIgnore, ex) { IsSelected = !_unselected.Contains(d.Key) };
                if (target?.AccountId != null || target?.IsSet == true) ApplyTarget(row, target);
                if (picked.TryGetValue(d.Key, out var p) && d.DistinctValues.Contains(p)) row.Picked = p;
                Diffs.Add(row);
            }
            RebuildGroups();
        }

        private Dictionary<string, HashSet<string>> RowExclusions() => Visible.ToDictionary(d => d.Diff.Key, d => d.ExcludedIds);

        private static bool IsExcluded(Dictionary<string, HashSet<string>> exclusions, string accountId, string key) =>
            exclusions.TryGetValue(key, out var ex) && ex.Contains(accountId);

        private void RebuildGroups()
        {
            var open = Groups.ToDictionary(g => g.Name, g => g.IsExpanded);
            Groups.Clear();
            int Order(string tab)
            {
                var i = Array.FindIndex(InGameFix.Tabs, t => string.Equals(t, tab, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? 100 : i;
            }
            foreach (var g in Visible.GroupBy(d => d.Menu ?? "").OrderBy(g => Order(g.Key)).ThenBy(g => g.Key, StringComparer.CurrentCulture))
            {
                var group = new DiffGroupVm { Name = string.IsNullOrEmpty(g.Key) ? L.T("Other") : g.Key };
                foreach (var row in g.OrderBy(r => r.Section, StringComparer.CurrentCulture).ThenBy(r => r.Setting, StringComparer.CurrentCulture)) group.Rows.Add(row);
                if (open.TryGetValue(group.Name, out var o)) group.IsExpanded = o;
                Groups.Add(group);
            }
            var ignored = Diffs.Where(d => d.IsIgnored).ToList();
            if (ignored.Count > 0)
            {
                var group = new DiffGroupVm { Name = L.T("Hidden"), IsIgnoredGroup = true, IsExpanded = open.TryGetValue(L.T("Hidden"), out var o) && o };
                foreach (var row in ignored.OrderBy(r => r.Setting, StringComparer.CurrentCulture)) group.Rows.Add(row);
                Groups.Add(group);
            }
            OnPropertyChanged(nameof(HasDiffs));
            OnPropertyChanged(nameof(ShowDiffCount));
            OnPropertyChanged(nameof(CanCompare));
            OnPropertyChanged(nameof(ShowTableView));
            OnPropertyChanged(nameof(ShowListView));
            OnPropertyChanged(nameof(TableHeaders));
            OnPropertyChanged(nameof(TableRows));
            OnPropertyChanged(nameof(ShowNeedTwo));
            OnPropertyChanged(nameof(ShowNoDiffs));
            OnPropertyChanged(nameof(NoDifferencesText));
            OnPropertyChanged(nameof(DiffCountText));
            OnPropertyChanged(nameof(IgnoredCount));
            OnPropertyChanged(nameof(AllSelected));
            OnPropertyChanged(nameof(CanFixNow)); OnPropertyChanged(nameof(FixToolTip));
            RaiseSteps();
        }

        private void ToggleIgnore(DiffRowVm row)
        {
            _ignored.Set(row.Diff.Key, !row.IsIgnored);
            _ignored.Save();
            RebuildDiffs();
            if (IsGuiding) RebuildTodo();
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
            _loadingSets = true;
            try { foreach (var r in rows) { r.IsCurrent = string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase); Accounts.Add(r); } }
            finally { _loadingSets = false; }
        }

        private Dictionary<string, string> Picks() => Visible.Where(d => d.Target != null).ToDictionary(d => d.Diff.Key, d => d.Target);
        private HashSet<string> Selected() => new HashSet<string>(Visible.Where(d => d.IsSelected).Select(d => d.Diff.Key));

        private void RebuildTodo()
        {
            var current = _readings.FirstOrDefault(r => string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase));
            var exclusions = RowExclusions();
            _todo = SettingsCompare.BuildTodo(_diffs, Selected(), Picks(), current, false).Where(t => current == null || !IsExcluded(exclusions, current.AccountId, t.Key)).ToList();
            Todo.Clear();
            var name = current?.AccountName ?? SafeAccounts().FirstOrDefault(a => a.Id == _currentAccountId)?.Name;
            if (name == null)
            {
                GuideTitle = L.T("Sign in to a saved account with the switcher to see what to change on it.");
                GuideNext = "";
                return;
            }
            foreach (var t in _todo)
                Todo.Add(new TodoRowVm { Text = L.T("{0}: {1} → {2}", NameOf(t.Key, t.Label), t.From == null ? L.T("not read") : ShownValue(t.Key, t.From), ShownValue(t.Key, t.To)) });
            GuideTitle = _todo.Count == 0
                ? L.T("{0}: nothing to change.", name)
                : L.T("{0}: change these {1} settings in Fortnite. This list updates as Fortnite saves them.", name, _todo.Count);

            var sel = Selected();
            var pick = Picks();
            var others = _readings.Where(r => !string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase))
                .Where(r => SettingsCompare.BuildTodo(_diffs, sel, pick, r, false).Count > 0)
                .Select(r => r.AccountName).ToList();
            GuideNext = ((others.Count == 0 ? "" : L.T("Also needs changes: {0}", string.Join(", ", others))) + " " + UnpickedNote).Trim();
        }

        private static List<Account> SafeAccounts()
        {
            try { return AccountService.GetAccounts(); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read saved accounts", ex); return new List<Account>(); }
        }
    }
}
