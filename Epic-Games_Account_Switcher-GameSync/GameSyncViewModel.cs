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
        /// <summary>Read more than <see cref="Freshness.StaleAfter"/> ago: refresh before trusting the compare.</summary>
        public bool IsStale { get; set; }
        public bool IsCurrent { get; set; }
        public string CheckName => L.T("Include {0}", Name);
        [ObservableProperty] private bool _isChecked = true;
        /// <summary>Status during and after a run: Waiting / Working… / Done / Failed.</summary>
        [ObservableProperty] private string _runState;
        /// <summary>wait, work, done, fail (colour of <see cref="RunState"/>).</summary>
        [ObservableProperty] private string _runKind;
        /// <summary>The settings set this account is fixed to ("" = none).</summary>
        [ObservableProperty] private string _setId = "";
        /// <summary>"3 out of step" / "matches its set"; null without a set.</summary>
        [ObservableProperty] private string _setState;
        [ObservableProperty] private int _outOfStep;
        public bool HasSetState => SetState != null;
        public string SetPickerName => L.T("Settings set for {0}", Name);
        internal Action<AccountRowVm> SetChanged { get; set; }
        partial void OnSetIdChanged(string value) => SetChanged?.Invoke(this);
        partial void OnSetStateChanged(string value) => OnPropertyChanged(nameof(HasSetState));
    }

    public sealed class ValueLineVm
    {
        public string Text { get; set; }
        public bool IsMissing { get; set; }
    }

    /// <summary>One value in a row's "Use this value" list. Value "" = automatic (most common, or like the chosen account).</summary>
    public sealed partial class ChoiceVm : ObservableObject
    {
        public string Value { get; set; }
        /// <summary>Changes in place (the automatic entry follows "Make all accounts"), so the list keeps its selection.</summary>
        [ObservableProperty] private string _text;
        public override string ToString() => Text ?? ""; // screen readers name list items by this
    }

    /// <summary>"Make all accounts…": the most common value (default) or like one account.</summary>
    public sealed class TargetChoiceVm
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public string Text { get; set; }
        public override string ToString() => Text ?? ""; // screen readers name list items by this
    }

    /// <summary>One row of the report: one setting, with the change it needs written out on the row itself.</summary>
    public sealed partial class DiffRowVm : ObservableObject
    {
        private readonly Action _changed;
        private readonly Action<DiffRowVm> _ignoreToggled;
        private readonly LearnedMap _learned;
        private string _referenceId, _referenceName;

        public DiffRowVm(SettingDiff diff, Action changed, LearnedMap learned, bool ignored, Action<DiffRowVm> ignoreToggled)
        {
            Diff = diff;
            _changed = changed;
            _learned = learned;
            _ignoreToggled = ignoreToggled;
            IsIgnored = ignored;
            var game = InGameFix.GameRow(diff.Key, learned);
            Setting = game?.Row ?? diff.Label;
            MenuText = game != null ? Title(game.Value.Tab) : diff.Menu;
            IsGameName = game != null;
            Lines = diff.Values.Select(v => new ValueLineVm
            {
                Text = v.IsRead ? v.AccountName + ": " + Long(v.Value) : v.AccountName + ": " + L.T("Not read"),
                IsMissing = !v.IsRead
            }).ToList();
            Choices = new[] { new ChoiceVm { Value = "" } }
                .Concat(diff.DistinctValues.Select(v => new ChoiceVm { Value = v, Text = Long(v) })).ToList();
            Refresh(null, null);
        }

        public SettingDiff Diff { get; }
        /// <summary>The game's tab name when the row is known, otherwise the report's menu group.</summary>
        public string Menu => MenuText;
        public string MenuText { get; }
        public string Section => Diff.Section;
        public bool HasSection => !string.IsNullOrWhiteSpace(Diff.Section);
        /// <summary>The game's own row label when known (built in or learned while fixing), otherwise from the file.</summary>
        public string Setting { get; }
        public bool IsGameName { get; }
        public string SettingTip => IsGameName ? Diff.Label : L.T("Name from the settings file; the game may call it a little differently.");
        public bool HasMissing => Diff.Values.Any(v => !v.IsRead);
        public string MissingMark => HasMissing ? "⚠ " : "";
        public List<ValueLineVm> Lines { get; }
        public string InfoName => L.T("Details for {0}", Setting);
        public string SelectName => L.T("Include {0}", Setting);
        public string IgnoreName => IsIgnored ? L.T("Show {0} again", Setting) : L.T("Ignore {0}", Setting);
        public bool IsIgnored { get; }

        /// <summary>The value this setting should end up with; null = the user must pick one.</summary>
        public string Target { get; private set; }
        /// <summary>The change on one line, e.g. "Main, Alt: Off → On".</summary>
        public string ChangeText { get; private set; }
        /// <summary>"Use this value": the automatic entry first, then every value seen.</summary>
        public List<ChoiceVm> Choices { get; }

        [ObservableProperty] private bool _isSelected = true;
        [ObservableProperty] private bool _isExpanded;
        /// <summary>The value picked in "Use this value"; "" = automatic.</summary>
        [ObservableProperty] private string _picked = "";

        partial void OnIsSelectedChanged(bool value) => _changed?.Invoke();
        partial void OnPickedChanged(string value)
        {
            // A list that loses its selection reports null: that means automatic, like "".
            if (value == null) { Picked = ""; return; }
            Recalculate();
            _changed?.Invoke();
        }

        /// <summary>No value to aim at (no majority, or the chosen account has no value) and nothing picked: GUIDE ME and FIX IN GAME skip the row.</summary>
        public bool NeedsValue => Target == null;

        /// <summary>Called when "Make all accounts…" changes (null = most common value).</summary>
        public void Refresh(string referenceId, string referenceName)
        {
            _referenceId = referenceId;
            _referenceName = referenceName;
            var auto = SettingsCompare.TargetOf(Diff, null, referenceId);
            Choices[0].Text = auto == null
                ? (referenceId == null ? L.T("No majority: pick a value") : L.T("{0} has no value: pick one", referenceName))
                : referenceId == null ? L.T("Most common: {0}", Short(auto)) : L.T("Like {0}: {1}", referenceName, Short(auto));
            // The details open by themselves when a value is needed, so the picker is in view.
            if (auto == null && string.IsNullOrWhiteSpace(Picked)) IsExpanded = true;
            Recalculate();
        }

        private void Recalculate()
        {
            Target = SettingsCompare.TargetOf(Diff, Picked, _referenceId);
            ChangeText = SettingsCompare.ChangeLine(Diff, Target, Short) + (Target == null ? "  —  " + L.T("pick a value below") : "");
            OnPropertyChanged(nameof(Target));
            OnPropertyChanged(nameof(ChangeText));
            OnPropertyChanged(nameof(NeedsValue));
        }

        /// <summary>How the game shows a value when known (e.g. "1.0%"), else the file's value.</summary>
        private string Short(string v) => InGameFix.ShownInGame(Diff.Key, v, _learned) ?? v;
        private string Long(string v) { var g = InGameFix.ShownInGame(Diff.Key, v, _learned); return g == null ? v : v + " (" + L.T("{0} in game", g) + ")"; }

        private static string Title(string tab) => string.IsNullOrEmpty(tab) ? tab : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tab.ToLowerInvariant());

        [RelayCommand] private void ToggleDetails() => IsExpanded = !IsExpanded;
        [RelayCommand] private void ToggleIgnore() => _ignoreToggled?.Invoke(this);
    }

    /// <summary>The report rows of one game tab (or the "Ignored" group), folded open or shut.</summary>
    public sealed partial class DiffGroupVm : ObservableObject
    {
        public string Name { get; set; }
        public bool IsIgnoredGroup { get; set; }
        public ObservableCollection<DiffRowVm> Rows { get; } = new ObservableCollection<DiffRowVm>();
        [ObservableProperty] private bool _isExpanded = true;
        public string Header => (IsExpanded ? "▾  " : "▸  ") + Name + "  ·  " + Rows.Count;
        public string HeaderName => Rows.Count == 1 ? L.T("{0}, 1 setting", Name) : L.T("{0}, {1} settings", Name, Rows.Count);
        partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Header));
        [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
    }

    public sealed class TodoRowVm
    {
        public string Text { get; set; }
        public bool Done { get; set; }
        public string Mark => Done ? "✓" : "○";
    }

    /// <summary>One line of the results: an icon and colour per outcome (ok, same, back, skip, fail).</summary>
    public sealed class ResultRowVm
    {
        public string Icon { get; set; }
        public string Kind { get; set; }
        public string Text { get; set; }
    }

    /// <summary>
    /// Reads every saved account's Fortnite settings from the game's own per-account files, compares them and lists only
    /// what differs. REFRESH FROM FORTNITE first brings those files up to date, fully automatic (switch, start the game,
    /// wait for its sign-in, close it, next account). FIX IN GAME changes the approved settings in the game.
    /// </summary>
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

        // The run going on now.
        private RunKind _runKind;
        private DateTime _runStartedUtc, _safetyDeadlineUtc;
        private TimeSpan _estimate;
        private bool _stoppedByUser, _stoppedBySafety, _sleepAllowedEarly;
        private List<string> _runAccountIds = new List<string>();
        private readonly Dictionary<string, (string Text, string Kind)> _chips = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        // FIX IN GAME / UNDO waiting for START, and what RETRY FAILED rebuilds.
        private List<FortniteFixer.AccountWork> _pendingWork;
        private RunKind _pendingKind;
        private Func<Func<string, string, bool>, List<FortniteFixer.AccountWork>> _lastBuilder;
        private RunKind _lastKind;
        private List<FixResult> _lastResults = new List<FixResult>();

        public GameSyncViewModel(bool devMode)
        {
            _refresher = new FortniteRefresher(devMode);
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

        // Progress of the run going on now (window, overlay).
        [ObservableProperty] private string _runTitle;
        [ObservableProperty] private string _progressPhase;
        [ObservableProperty] private double _progressPercent;
        [ObservableProperty] private string _progressDetail;
        [ObservableProperty] private string _timeLeftText;

        public RunKind CurrentRunKind => _runKind;
        public bool IsIdle => !IsRunning;

        private IEnumerable<DiffRowVm> Visible => Diffs.Where(d => !d.IsIgnored);
        public bool HasDiffs => Visible.Any();
        public bool CanCompare => _readings.Count >= 2;
        public bool ShowNeedTwo => !CanCompare;
        public bool ShowNoDiffs => CanCompare && !HasDiffs;
        public bool HasStaleNote => !string.IsNullOrEmpty(StaleNote);
        public int IgnoredCount => Diffs.Count(d => d.IsIgnored);
        public string DiffCountText
        {
            get
            {
                var n = Visible.Count();
                var text = n == 1 ? L.T("1 setting differs") : L.T("{0} settings differ", n);
                return IgnoredCount == 0 ? text : text + " · " + L.T("{0} ignored", IgnoredCount);
            }
        }

        // 1 REFRESH → 2 MY SETTINGS → 3 REVIEW → 4 FIX: one step is "now", earlier ones are done.
        public int CurrentStep => IsRunning ? (_runKind == RunKind.Refresh ? 1 : 4) : ShowFixReport ? 4 : ShowMySettings ? 2 : HasDiffs ? 3 : 1;
        public bool IsStep1 => CurrentStep == 1;
        public bool IsStep2 => CurrentStep == 2;
        public bool IsStep3 => CurrentStep == 3;
        public bool IsStep4 => CurrentStep == 4;
        public bool Step1Done => CurrentStep > 1;
        public bool Step2Done => CurrentStep > 2;
        public bool Step3Done => CurrentStep > 3;

        public bool CanUndo => !IsRunning && _lastFix != null && _lastFix.Count > 0;
        public string UndoToolTip => _lastFix == null ? "" :
            L.T("Put back the {0} settings the fix of {1} changed. Fortnite opens on each account again, like a fix.", _lastFix.Count, _lastFix.FinishedUtc.ToLocalTime().ToString("g"));

        /// <summary>Ticked rows with nothing to aim at: GUIDE ME and FIX IN GAME skip them.</summary>
        private int UnpickedCount => Visible.Count(d => d.IsSelected && d.NeedsValue);
        private string UnpickedNote => UnpickedCount == 0 ? ""
            : UnpickedCount == 1 ? L.T("1 ticked setting has no value picked yet and is skipped. Pick its value in the list.")
            : L.T("{0} ticked settings have no value picked yet and are skipped. Pick their values in the list.", UnpickedCount);

        /// <summary>Global key that stops a refresh or a fix, also while Fortnite is in front (registered only while running).</summary>
        public static string StopKeyText => L.T("Ctrl + Alt + End");
        public string StopToolTip => L.T("Stop after the current step ({0}).", StopKeyText);

        /// <summary>Set when the window was asked to close during a run: it closes once the run has stopped safely.</summary>
        public bool CloseWhenIdle { get; private set; }
        [ObservableProperty] private bool _isConfirmingClose;
        /// <summary>Raised (on the UI thread) when the window may close now.</summary>
        public event Action CloseRequested;
        /// <summary>Raised when a run ends by itself (finished, failed or stopped by the safety timer): title, message, problem.</summary>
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
            if (_rebuilding) return;
            foreach (var d in Diffs) d.Refresh(value?.AccountId, value?.AccountName);
            OnSelectionChanged();
        }

        private void RaiseSteps()
        {
            foreach (var p in new[] { nameof(CurrentStep), nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(IsStep4), nameof(Step1Done), nameof(Step2Done), nameof(Step3Done) })
                OnPropertyChanged(p);
        }

        /// <summary>
        /// Window close during a run must never just exit: that kills the run before it closes Fortnite and switches back.
        /// True = the window may close now; otherwise the user is asked (inline) first.
        /// </summary>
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

        /// <summary>The stop key was pressed (it is registered only while a run is going on).</summary>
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
            await ReadFilesAsync();
            // With a settings set made, the add-on opens on it: set up once, then fix every profile to it.
            if (HasSets) ShowMySettings = true;
            Status(L.T("Showing the settings Fortnite last saved on this PC. Press REFRESH FROM FORTNITE to update every account first."), false);
            await CheckInterruptedRunAsync();
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            _cts?.Cancel();
        }

        // ---------- runs: keep-awake, safety timer, progress, crash record ----------

        /// <summary>
        /// Runs one refresh / fix / undo / recovery: keeps the PC awake under the safety timer, records the starting account
        /// (for recovery after a crash), reports progress, and tells the user when it ends by itself.
        /// </summary>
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

        /// <summary>Remembers the starting account until the run ends, so a cut-off run can be put right at the next start.</summary>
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

        /// <summary>Every 10 s during a run: time left, and the safety timer (stop safely, then let the PC sleep).</summary>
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
                // Never keep the PC awake indefinitely, even if stopping itself hangs.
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

        // ---------- refresh ----------

        [RelayCommand]
        private async Task Refresh()
        {
            if (IsRunning) return;
            var chosen = Accounts.Where(a => a.IsChecked).Select(a => a.AccountId).ToList();
            var accounts = SafeAccounts().Where(a => chosen.Contains(a.Id)).ToList();
            if (accounts.Count == 0) { Status(L.T("Tick at least one account."), true); return; }

            var results = await RunAsync(RunKind.Refresh, accounts.Select(a => a.Id).ToList(), TimeSpan.FromMinutes(2 * accounts.Count),
                (report, ct) => _refresher.RunAsync(accounts, report, ct));

            if (results != null)
            {
                foreach (var r in results)
                    _chips[r.AccountId] = r.Outcome == RefreshOutcome.Refreshed ? (L.T("Done"), "done") : (L.T("Not refreshed"), "fail");
                var failed = results.Where(r => r.Outcome != RefreshOutcome.Refreshed).ToList();
                Status(failed.Count == 0
                        ? (results.Count == 1 ? L.T("Done. 1 account refreshed from Fortnite.") : L.T("Done. {0} accounts refreshed from Fortnite.", results.Count))
                        : L.T("Done. {0} of {1} refreshed. Not refreshed: {2}", results.Count - failed.Count, results.Count, string.Join("; ", failed.Select(f => f.AccountName + " (" + Describe(f) + ")"))),
                    failed.Count > 0);
                RunFinished?.Invoke(L.T("Refresh finished"), StatusText, failed.Count > 0);
            }
            await ReadFilesAsync();
        }

        // ---------- fix in game, undo, retry ----------

        /// <summary>The approved changes per account (ticked accounts that differ from the chosen values), optionally only some (account id, key).</summary>
        private List<FortniteFixer.AccountWork> FixWork(Func<string, string, bool> only = null)
        {
            var diffs = _diffs.ToList();
            var sel = Selected();
            var pick = Picks();
            var chosen = new HashSet<string>(Accounts.Where(a => a.IsChecked).Select(a => a.AccountId), StringComparer.OrdinalIgnoreCase);
            var accounts = SafeAccounts();
            var work = new List<FortniteFixer.AccountWork>();
            foreach (var r in _readings.Where(r => chosen.Contains(r.AccountId)))
            {
                var id = r.AccountId;
                var preview = SettingsCompare.BuildTodo(diffs, sel, pick, r, false).Where(t => only == null || only(id, t.Key)).ToList();
                var acc = accounts.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (preview.Count == 0 || acc == null) continue;
                work.Add(new FortniteFixer.AccountWork
                {
                    Account = acc,
                    Preview = preview,
                    Todo = fresh => SettingsCompare.BuildTodo(diffs, sel, pick, WithDefaults(fresh, diffs) ?? r, false).Where(t => only == null || only(id, t.Key)).ToList()
                });
            }
            return work;
        }

        /// <summary>UNDO LAST FIX: every recorded change that still has the fixed value goes back to the value before.</summary>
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
            _lastBuilder = only => FixWork(only);
            ShowPlan(RunKind.Fix, FixWork());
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

        /// <summary>The plan, as a short list, before anything starts: per account how many changes and which.</summary>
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
                var names = w.Preview.Select(t => NameOf(t.Key, t.Label)).ToList();
                var shown = string.Join(", ", names.Take(3)) + (names.Count > 3 ? ", " + L.T("+{0} more", names.Count - 3) : "");
                FixPlanLines.Add("•  " + (w.Preview.Count == 1 ? L.T("{0}: 1 change", w.Account.Name) : L.T("{0}: {1} changes", w.Account.Name, w.Preview.Count)) + "  —  " + shown);
            }
            FixPlanNotes.Clear();
            FixPlanNotes.Add(L.T("Fortnite opens on each account in turn. The app uses the mouse and keyboard: please don't touch them."));
            FixPlanNotes.Add(L.T("Press {0} to stop at any time.", StopKeyText));
            FixPlanNotes.Add(L.T("Each change is checked in the account's settings file afterwards, and put back if it didn't come out right."));
            FixPlanNotes.Add(L.T("The PC is kept awake for up to {0} minutes; then the run stops safely.", (int)SafetyTimer.Budget(work.Count, changes).TotalMinutes));
            if (minutes > 60) FixPlanNotes.Add(L.T("This is a long run. Untick or IGNORE the settings you don't mind, or fix a few accounts at a time."));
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
                (report, ct) => new FortniteFixer(_devMode, _sets.SpeedValue).RunAsync(work, report, ct), changes: changes);

            if (results != null)
            {
                _lastKind = kind;
                _lastResults = results;
                RememberForUndo(kind, results);
                ShowResults(results);
            }
            await ReadFilesAsync();
        }

        /// <summary>A fix replaces the undo record; an undo removes what it put back.</summary>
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
            // What needs attention first: failed, put back, skipped, then what went fine.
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

        // ---------- recovery after a cut-off run ----------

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

        // ---------- report ----------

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

        /// <summary>The game's own name for a setting when known, else the name from the settings file.</summary>
        private string NameOf(string key, string label) => InGameFix.GameRow(key, _learned)?.Row ?? label;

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
            // The app's kept copy stands in when Fortnite's own file is gone (a new season empties that folder).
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
                    SetChanged = AssignSet
                });
            }
            ApplyChips();
            LoadSetsUi();
            var staleNames = Accounts.Where(a => a.IsChecked && a.IsStale).Select(a => a.Name).ToList();
            StaleNote = staleNames.Count == 0 ? null
                : L.T("{0}: read more than {1} days ago. Press REFRESH FROM FORTNITE first for an up-to-date compare.", string.Join(", ", staleNames), (int)Freshness.StaleAfter.TotalDays);
            OnPropertyChanged(nameof(HasStaleNote));

            // "Make all accounts…": most common value, or like one account (kept across rebuilds).
            var targetId = Target?.AccountId;
            // The rows below are built for the target anyway: the picker resetting while its list changes refreshes nothing.
            _rebuilding = true;
            var wanted = new[] { (Id: (string)null, Name: (string)null) }.Concat(_readings.Select(r => (Id: r.AccountId, Name: r.AccountName))).ToList();
            if (!wanted.Select(w => w.Id + "|" + w.Name).SequenceEqual(TargetChoices.Select(t => t.AccountId + "|" + t.AccountName)))
            {
                // Rebuilt only when the accounts change: clearing the list resets the picker.
                TargetChoices.Clear();
                foreach (var w in wanted)
                    TargetChoices.Add(new TargetChoiceVm { AccountId = w.Id, AccountName = w.Name, Text = w.Id == null ? L.T("the most common value") : L.T("like {0}", w.Name) });
            }
            var target = TargetChoices.FirstOrDefault(t => string.Equals(t.AccountId, targetId, StringComparison.OrdinalIgnoreCase)) ?? TargetChoices[0];
            Target = target;
            _rebuilding = false;

            var picked = Diffs.Where(d => !string.IsNullOrWhiteSpace(d.Picked)).ToDictionary(d => d.Diff.Key, d => d.Picked);
            var unselected = new HashSet<string>(Diffs.Where(d => !d.IsSelected).Select(d => d.Diff.Key));
            _diffs = SettingsCompare.Compare(_readings)
                .OrderBy(d => d.Menu, StringComparer.Ordinal).ThenBy(d => d.Section, StringComparer.Ordinal).ThenBy(d => d.Label, StringComparer.Ordinal).ToList();
            Diffs.Clear();
            foreach (var d in _diffs)
            {
                var row = new DiffRowVm(d, OnSelectionChanged, _learned, _ignored.Contains(d.Key), ToggleIgnore) { IsSelected = !unselected.Contains(d.Key) };
                if (target.AccountId != null) row.Refresh(target.AccountId, target.AccountName);
                if (picked.TryGetValue(d.Key, out var p) && d.DistinctValues.Contains(p)) row.Picked = p;
                Diffs.Add(row);
            }
            RebuildGroups();
        }

        /// <summary>Rows grouped by the game's tab (in the game's tab order), ignored rows last in their own folded group.</summary>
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
                var group = new DiffGroupVm { Name = L.T("Ignored"), IsIgnoredGroup = true, IsExpanded = open.TryGetValue(L.T("Ignored"), out var o) && o };
                foreach (var row in ignored.OrderBy(r => r.Setting, StringComparer.CurrentCulture)) group.Rows.Add(row);
                Groups.Add(group);
            }
            OnPropertyChanged(nameof(HasDiffs));
            OnPropertyChanged(nameof(ShowDiffCount));
            OnPropertyChanged(nameof(CanCompare));
            OnPropertyChanged(nameof(ShowNeedTwo));
            OnPropertyChanged(nameof(ShowNoDiffs));
            OnPropertyChanged(nameof(DiffCountText));
            OnPropertyChanged(nameof(IgnoredCount));
            OnPropertyChanged(nameof(AllSelected));
            RaiseSteps();
        }

        /// <summary>IGNORE / SHOW AGAIN on a row: remembered in ignored-settings.json.</summary>
        private void ToggleIgnore(DiffRowVm row)
        {
            _ignored.Set(row.Diff.Key, !row.IsIgnored);
            _ignored.Save();
            Rebuild(SafeAccounts());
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

        /// <summary>The value each ticked, visible row aims at (picked, like the chosen account, or most common).</summary>
        private Dictionary<string, string> Picks() => Visible.Where(d => d.Target != null).ToDictionary(d => d.Diff.Key, d => d.Target);
        private HashSet<string> Selected() => new HashSet<string>(Visible.Where(d => d.IsSelected).Select(d => d.Diff.Key));

        private void RebuildTodo()
        {
            var current = _readings.FirstOrDefault(r => string.Equals(r.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase));
            _todo = SettingsCompare.BuildTodo(_diffs, Selected(), Picks(), current, false);
            Todo.Clear();
            var name = current?.AccountName ?? SafeAccounts().FirstOrDefault(a => a.Id == _currentAccountId)?.Name;
            if (name == null)
            {
                GuideTitle = L.T("Sign in to a saved account with the switcher to see what to change on it.");
                GuideNext = "";
                return;
            }
            foreach (var t in _todo)
                Todo.Add(new TodoRowVm { Text = L.T("{0}: {1} → {2}", NameOf(t.Key, t.Label), t.From ?? L.T("not read"), t.To) });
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
