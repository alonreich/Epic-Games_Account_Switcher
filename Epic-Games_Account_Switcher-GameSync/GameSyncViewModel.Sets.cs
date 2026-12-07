using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>An entry of a set picker. Id "" = no set.</summary>
    public sealed class SetChoiceVm
    {
        public string Id { get; set; }
        public string Text { get; set; }
        public override string ToString() => Text ?? ""; // screen readers name list items by this
    }

    /// <summary>FIX IN GAME speed: Safer / Normal / Faster.</summary>
    public sealed class SpeedChoiceVm
    {
        public FixSpeed Speed { get; set; }
        public string Text { get; set; }
        public override string ToString() => Text ?? "";
    }

    /// <summary>One of the two key boxes of a keyboard action in a set.</summary>
    public sealed partial class KeySlotVm : ObservableObject
    {
        private readonly SetRowVm _row;
        public KeySlotVm(SetRowVm row, int slot) { _row = row; Slot = slot; }
        public int Slot { get; }
        [ObservableProperty] private string _text;
        public bool HasKey => !string.IsNullOrEmpty(Text);
        partial void OnTextChanged(string value) => OnPropertyChanged(nameof(HasKey));
        public string BoxName => Slot == 0 ? L.T("{0}, first key", _row.Label) : L.T("{0}, second key", _row.Label);
        public string ClearName => Slot == 0 ? L.T("Clear the first key of {0}", _row.Label) : L.T("Clear the second key of {0}", _row.Label);

        /// <summary>A key pressed in the box (Unreal name), or null when the key can't be set automatically.</summary>
        public void Pressed(string unrealName) => _row.KeyPressed(Slot, unrealName);

        [RelayCommand] private void Clear() => _row.KeyPressed(Slot, "");
    }

    /// <summary>One setting of the set being edited.</summary>
    public sealed partial class SetRowVm : ObservableObject
    {
        private readonly GameSyncViewModel _owner;
        private bool _loading;

        internal SetRowVm(GameSyncViewModel owner, SettingInfo info, string value, bool leaveAlone, IEnumerable<string> options)
        {
            _owner = owner;
            Info = info;
            Slot1 = new KeySlotVm(this, 0);
            Slot2 = new KeySlotVm(this, 1);
            ChoiceOptions = (options ?? Enumerable.Empty<string>()).Concat(new[] { value }).Where(o => !string.IsNullOrWhiteSpace(o) && o != ClientSettingsFile.GameDefault).Distinct().OrderBy(o => o).ToList();
            _loading = true;
            LeaveAlone = leaveAlone;
            Load(value);
            _loading = false;
        }

        public SettingInfo Info { get; }
        public string Key => Info.Key;
        public string Label => Info.Label;
        public string Section => Info.Section;
        public bool HasSection => !string.IsNullOrWhiteSpace(Info.Section);
        public string Kind => Info.Kind.ToString();
        public bool IsViewOnly => Info.Kind == SettingKind.ViewOnly;
        public bool CanEdit => !IsViewOnly;
        public string ViewOnlyReason => Info.ViewOnlyReason;
        public string LabelTip => Info.IsGameName ? Info.Key : L.T("Name from the settings file; the game may call it a little differently.");
        public string NumberSuffix => Info.Scale.HasValue ? "%" : "";
        public List<string> ChoiceOptions { get; }
        public KeySlotVm Slot1 { get; }
        public KeySlotVm Slot2 { get; }
        public string LeaveAloneName => L.T("Leave {0} alone", Label);
        public string EditName => L.T("Value of {0}", Label);

        /// <summary>The value in the set (file form).</summary>
        public string Value { get; private set; }
        /// <summary>Shown for view-only rows.</summary>
        public string ValueText { get; private set; }

        [ObservableProperty] private bool _leaveAlone;
        [ObservableProperty] private bool _isOn;
        [ObservableProperty] private string _numberText;
        [ObservableProperty] private string _choiceText;
        [ObservableProperty] private string _numberError;
        /// <summary>Accounts using this set whose value differs ("out of step").</summary>
        [ObservableProperty] private string _differsText;
        public bool HasDiffers => !string.IsNullOrEmpty(DiffersText);
        partial void OnDiffersTextChanged(string value) => OnPropertyChanged(nameof(HasDiffers));
        public bool HasNumberError => !string.IsNullOrEmpty(NumberError);
        partial void OnNumberErrorChanged(string value) => OnPropertyChanged(nameof(HasNumberError));

        internal void Load(string value)
        {
            var was = _loading;
            _loading = true;
            Value = value;
            ValueText = Info.Kind == SettingKind.Keys ? KeyText(value) : SetLogic.ToShown(value, Info.Scale) ?? value;
            IsOn = value == "On";
            NumberText = Info.Kind == SettingKind.Number ? Shown(value) : null;
            ChoiceText = value;
            var slots = KeySlots.Parse(value) ?? new string[2];
            Slot1.Text = KeyNames.Display(slots[0]);
            Slot2.Text = KeyNames.Display(slots[1]);
            NumberError = null;
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(ValueText));
            _loading = was;
        }

        private string Shown(string value) =>
            Info.Scale.HasValue && InGameFix.TryNumber(value, out var v) ? (v * Info.Scale.Value).ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture) : value;

        private static string KeyText(string value)
        {
            var slots = KeySlots.Parse(value);
            if (slots == null) return value;
            if (slots.All(s => s == null)) return L.T("Not bound");
            return string.Join(" / ", slots.Select(s => s == null ? "–" : KeyNames.Display(s)));
        }

        partial void OnLeaveAloneChanged(bool value) { if (!_loading) _owner.SetLeaveAlone(this, value); }
        partial void OnIsOnChanged(bool value) { if (!_loading && Info.Kind == SettingKind.Toggle) _owner.SetValue(this, value ? "On" : "Off"); }

        /// <summary>Number box left (or Enter pressed): store what was typed when it is a number.</summary>
        public void CommitNumber()
        {
            if (_loading || Info.Kind != SettingKind.Number) return;
            var v = SetLogic.FromShown(NumberText, Info.Scale);
            if (v == null) { NumberError = L.T("Type a number."); return; }
            NumberError = null;
            if (!InGameFix.ValueMatches(v, Value, 1e-9)) _owner.SetValue(this, v);
            else NumberText = Shown(Value);
        }

        partial void OnChoiceTextChanged(string value)
        {
            if (_loading || Info.Kind != SettingKind.Choice || string.IsNullOrWhiteSpace(value)) return;
            var v = value.Trim();
            if (v != Value) _owner.SetValue(this, v);
        }

        internal void KeyPressed(int slot, string unrealName) => _owner.SetKey(this, slot, unrealName);
    }

    /// <summary>The set's rows of one game tab, folded open or shut.</summary>
    public sealed partial class SetGroupVm : ObservableObject
    {
        public string Name { get; set; }
        public List<SetRowVm> All { get; } = new List<SetRowVm>();
        public ObservableCollection<SetRowVm> Rows { get; } = new ObservableCollection<SetRowVm>();
        [ObservableProperty] private bool _isExpanded;
        public string Header => (IsExpanded ? "▾  " : "▸  ") + Name + "  ·  " + Rows.Count;
        public string HeaderName => Rows.Count == 1 ? L.T("{0}, 1 setting", Name) : L.T("{0}, {1} settings", Name, Rows.Count);
        partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(Header));
        public void Changed() { OnPropertyChanged(nameof(Header)); OnPropertyChanged(nameof(HeaderName)); }
        [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
    }

    /// <summary>
    /// "My settings": named sets of wanted settings, edited here without the game (from the last scanned copy), each account
    /// using one set, and FIX TO MY SETTINGS fixing every ticked account to its set. User decisions 2026-12-07.
    /// </summary>
    public sealed partial class GameSyncViewModel
    {
        private SettingsSetStore _sets = SettingsSetStore.Load();
        private bool _loadingSets;
        private readonly Dictionary<string, SetRowVm> _setRows = new Dictionary<string, SetRowVm>(StringComparer.Ordinal);

        /// <summary>For the accounts' "Set" pickers: no set, then every set.</summary>
        public ObservableCollection<SetChoiceVm> AccountSetChoices { get; } = new ObservableCollection<SetChoiceVm>();
        /// <summary>For the settings screen's set picker.</summary>
        public ObservableCollection<SetChoiceVm> SetChoices { get; } = new ObservableCollection<SetChoiceVm>();
        public ObservableCollection<SetGroupVm> SetGroups { get; } = new ObservableCollection<SetGroupVm>();
        public ObservableCollection<TargetChoiceVm> CopyFromChoices { get; } = new ObservableCollection<TargetChoiceVm>();
        public List<SpeedChoiceVm> SpeedChoices { get; } = new List<SpeedChoiceVm>
        {
            new SpeedChoiceVm { Speed = FixSpeed.Safer, Text = L.T("Safer (slower)") },
            new SpeedChoiceVm { Speed = FixSpeed.Normal, Text = L.T("Normal") },
            new SpeedChoiceVm { Speed = FixSpeed.Faster, Text = L.T("Faster") },
        };

        [ObservableProperty] private bool _showMySettings;
        [ObservableProperty] private SetChoiceVm _editedSet;
        [ObservableProperty] private string _setSearch;
        [ObservableProperty] private bool _isCreatingSet;
        [ObservableProperty] private string _newSetName;
        [ObservableProperty] private TargetChoiceVm _newSetFrom;
        [ObservableProperty] private bool _isRenamingSet;
        [ObservableProperty] private string _renameText;
        [ObservableProperty] private bool _isConfirmingDelete;
        [ObservableProperty] private SpeedChoiceVm _speed;
        [ObservableProperty] private string _setNote;

        public bool HasSets => _sets.Sets.Count > 0;
        public bool HasNoSets => !HasSets;
        public bool HasEditedSet => CurrentSet != null;
        public bool HasSetNote => !string.IsNullOrEmpty(SetNote);
        public string KeepBothTip => L.T("Give the key back to the other actions too. The game itself uses one key for actions of different moments (for example Reload and a build rotate).");
        public bool ShowReview => !ShowMySettings;
        public bool ShowReviewIdle => ShowReview && IsIdle;
        public bool ShowSettingsIdle => ShowMySettings && IsIdle;
        public bool ShowDiffCount => ShowReview && HasDiffs;
        public bool CanFixToSets => HasSets && _sets.Assignments.Count > 0;
        public string EditedSetInfo
        {
            get
            {
                var s = CurrentSet;
                if (s == null) return "";
                var users = Accounts.Where(a => a.SetId == s.Id).Select(a => a.Name).ToList();
                var from = string.IsNullOrEmpty(s.CopiedFrom) ? "" : L.T("Copied from {0}.", s.CopiedFrom) + " ";
                return from + (users.Count == 0 ? L.T("No account uses this set yet: pick it in an account's Set list.") : L.T("Used by: {0}", string.Join(", ", users)));
            }
        }

        private SettingsSet CurrentSet => _sets.Find(EditedSet?.Id);

        partial void OnShowMySettingsChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowReview));
            RaiseViews();
            RaiseSteps();
            if (value && SetGroups.Count == 0) BuildSetRows();
        }


        partial void OnEditedSetChanged(SetChoiceVm value)
        {
            if (_loadingSets) return;
            IsRenamingSet = false;
            IsConfirmingDelete = false;
            SetNote = null;
            BuildSetRows();
        }

        partial void OnSetSearchChanged(string value) => FilterSetRows();

        partial void OnSpeedChanged(SpeedChoiceVm value)
        {
            if (_loadingSets || value == null) return;
            _sets.SpeedValue = value.Speed;
            _sets.Save();
        }

        private void RaiseViews()
        {
            OnPropertyChanged(nameof(ShowReviewIdle));
            OnPropertyChanged(nameof(ShowSettingsIdle));
            OnPropertyChanged(nameof(ShowDiffCount));
        }

        [RelayCommand] private void ShowSettingsView() => ShowMySettings = true;
        [RelayCommand] private void ShowReviewView() => ShowMySettings = false;

        /// <summary>Called once at start and after every read: set lists, account pickers, rows.</summary>
        private void LoadSetsUi()
        {
            _loadingSets = true;
            try
            {
                var wantedChoices = new[] { new SetChoiceVm { Id = "", Text = L.T("No set") } }
                    .Concat(_sets.Sets.Select(s => new SetChoiceVm { Id = s.Id, Text = s.Name })).ToList();
                if (!wantedChoices.Select(c => c.Id + "|" + c.Text).SequenceEqual(AccountSetChoices.Select(c => c.Id + "|" + c.Text)))
                {
                    AccountSetChoices.Clear();
                    foreach (var c in wantedChoices) AccountSetChoices.Add(c);
                    SetChoices.Clear();
                    foreach (var c in wantedChoices.Skip(1)) SetChoices.Add(c);
                }
                var keep = EditedSet?.Id;
                EditedSet = SetChoices.FirstOrDefault(c => c.Id == keep) ?? SetChoices.FirstOrDefault();
                Speed = SpeedChoices.First(s => s.Speed == _sets.SpeedValue);

                CopyFromChoices.Clear();
                foreach (var r in _readings) CopyFromChoices.Add(new TargetChoiceVm { AccountId = r.AccountId, AccountName = r.AccountName, Text = r.AccountName });
                foreach (var a in Accounts) a.SetId = _sets.SetFor(a.AccountId)?.Id ?? "";
            }
            finally { _loadingSets = false; }
            UpdateOutOfStep();
            OnPropertyChanged(nameof(HasSets));
            OnPropertyChanged(nameof(HasNoSets));
            OnPropertyChanged(nameof(HasEditedSet));
            OnPropertyChanged(nameof(CanFixToSets));
            OnPropertyChanged(nameof(EditedSetInfo));
            if (ShowMySettings) BuildSetRows();
            else SetGroups.Clear();
        }

        /// <summary>An account's "Set" picker changed.</summary>
        internal void AssignSet(AccountRowVm row)
        {
            if (_loadingSets || row == null) return;
            _sets.Assign(row.AccountId, string.IsNullOrEmpty(row.SetId) ? null : row.SetId);
            _sets.Save();
            UpdateOutOfStep();
            OnPropertyChanged(nameof(CanFixToSets));
            OnPropertyChanged(nameof(EditedSetInfo));
            RefreshDiffersTexts();
        }

        // ---------- new / rename / delete ----------

        [RelayCommand]
        private void NewSet()
        {
            if (IsRunning) return;
            if (_readings.Count == 0) { Status(L.T("No account has settings yet. Press REFRESH FROM FORTNITE first."), true); return; }
            NewSetName = _sets.UniqueName(HasSets ? L.T("Set") : "Main");
            NewSetFrom = CopyFromChoices.FirstOrDefault(c => string.Equals(c.AccountId, _currentAccountId, StringComparison.OrdinalIgnoreCase)) ?? CopyFromChoices.FirstOrDefault();
            IsRenamingSet = false;
            IsConfirmingDelete = false;
            IsCreatingSet = true;
        }

        [RelayCommand] private void CancelNewSet() => IsCreatingSet = false;

        [RelayCommand]
        private void CreateSet()
        {
            if (IsRunning) return;
            var from = _readings.FirstOrDefault(r => string.Equals(r.AccountId, NewSetFrom?.AccountId, StringComparison.OrdinalIgnoreCase));
            if (from == null) { Status(L.T("Pick the account to copy the settings from."), true); return; }
            var set = _sets.Create(NewSetName, from, DateTime.UtcNow);
            // The first set is used by every account that has none yet: set up once, fix every profile.
            if (_sets.Sets.Count == 1) foreach (var a in Accounts) if (!_sets.Assignments.ContainsKey(a.AccountId)) _sets.Assign(a.AccountId, set.Id);
            _sets.Save();
            IsCreatingSet = false;
            EditedSet = null;
            LoadSetsUi();
            EditedSet = SetChoices.FirstOrDefault(c => c.Id == set.Id);
            Status(L.T("Set \"{0}\" made from the settings of {1}. Change what you want; it is saved as you go.", set.Name, from.AccountName), false);
        }

        [RelayCommand]
        private void RenameSet()
        {
            if (CurrentSet == null) return;
            RenameText = CurrentSet.Name;
            IsCreatingSet = false;
            IsConfirmingDelete = false;
            IsRenamingSet = true;
        }

        [RelayCommand]
        private void SaveRename()
        {
            var set = CurrentSet;
            if (set == null) return;
            if (!_sets.Rename(set.Id, RenameText)) { Status(L.T("Type a name no other set has."), true); return; }
            _sets.Save();
            IsRenamingSet = false;
            LoadSetsUi();
        }

        [RelayCommand] private void CancelRename() => IsRenamingSet = false;

        [RelayCommand]
        private void DeleteSet()
        {
            if (CurrentSet == null || IsRunning) return;
            IsCreatingSet = false;
            IsRenamingSet = false;
            IsConfirmingDelete = true;
        }

        [RelayCommand]
        private void ConfirmDeleteSet()
        {
            var set = CurrentSet;
            IsConfirmingDelete = false;
            if (set == null || IsRunning) return;
            _sets.Delete(set.Id);
            _sets.Save();
            EditedSet = null;
            LoadSetsUi();
            Status(L.T("Set \"{0}\" deleted. Accounts that used it have no set now.", set.Name), false);
        }

        [RelayCommand] private void CancelDeleteSet() => IsConfirmingDelete = false;

        // ---------- the rows ----------

        /// <summary>A value any account has for the setting (tells the kind of a setting the set has at "Game default").</summary>
        private string SampleValue(string key)
        {
            foreach (var r in _readings)
                if (r.Settings.TryGetValue(key, out var v) && v.Value != null && v.Value != ClientSettingsFile.GameDefault) return v.Value;
            return null;
        }

        private bool CanFixKey(SettingsSet set, string key) =>
            set.Values.TryGetValue(key, out var v) && SettingCatalog.CanFix(key, v, SampleValue(key), _learned);

        private void BuildSetRows()
        {
            _setRows.Clear();
            var set = CurrentSet;
            var open = SetGroups.ToDictionary(g => g.Name, g => g.IsExpanded);
            SetGroups.Clear();
            OnPropertyChanged(nameof(HasEditedSet));
            OnPropertyChanged(nameof(EditedSetInfo));
            if (set == null) return;

            // Settings seen on an account but not in the set yet (a new season adds some): added as "leave alone", so a
            // new scan never changes what the set fixes (user decision 2026-12-07).
            var added = 0;
            foreach (var key in _readings.SelectMany(r => r.Settings.Keys).Distinct().ToList())
            {
                if (set.Values.ContainsKey(key)) continue;
                var common = _readings.Select(r => r.Settings.TryGetValue(key, out var v) ? v.Value : null).Where(v => v != null)
                    .GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
                if (common == null) continue;
                set.Values[key] = common;
                set.SetLeaveAlone(key, true);
                added++;
            }
            if (added > 0) { _sets.Save(); SetNote = L.T("{0} settings were new since this set was made. They were added as \"leave alone\".", added); }

            var meta = new Dictionary<string, SettingValue>(StringComparer.Ordinal);
            foreach (var r in _readings) foreach (var kv in r.Settings) if (!meta.ContainsKey(kv.Key)) meta[kv.Key] = kv.Value;
            var options = _readings.SelectMany(r => r.Settings).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.Select(kv => kv.Value.Value).ToList());

            var rows = new List<SetRowVm>();
            foreach (var kv in set.Values)
            {
                meta.TryGetValue(kv.Key, out var m);
                var info = SettingCatalog.Describe(kv.Key, m?.Label ?? ClientSettingsFile.Humanize(kv.Key.Split('|').Last()), m?.Section, kv.Value, SampleValue(kv.Key), _learned);
                options.TryGetValue(kv.Key, out var opts);
                var row = new SetRowVm(this, info, kv.Value, set.IsLeftAlone(kv.Key), opts);
                rows.Add(row);
                _setRows[kv.Key] = row;
            }
            foreach (var (key, label, value) in VideoSettings.Read())
                rows.Add(new SetRowVm(this, SettingCatalog.Describe(key, label, L.T("This PC"), value, null, _learned), value, false, null));

            foreach (var g in rows.GroupBy(r => r.Info.Tab ?? "").OrderBy(g => SettingCatalog.TabIndex(g.Key)).ThenBy(g => g.Key, StringComparer.CurrentCulture))
            {
                var name = string.IsNullOrEmpty(g.Key) ? L.T("Other") : SettingCatalog.TabTitle(g.Key);
                var group = new SetGroupVm { Name = name, IsExpanded = open.TryGetValue(name, out var o) && o };
                group.All.AddRange(g.OrderBy(r => r.IsViewOnly).ThenBy(r => r.Section, StringComparer.CurrentCulture).ThenBy(r => r.Label, StringComparer.CurrentCulture));
                SetGroups.Add(group);
            }
            RefreshDiffersTexts();
            FilterSetRows();
        }

        private void FilterSetRows()
        {
            var search = SetSearch;
            foreach (var g in SetGroups)
            {
                g.Rows.Clear();
                foreach (var r in g.All.Where(r => SettingCatalog.Matches(search, r.Label, r.Section, g.Name, r.ValueText, r.Info.Key))) g.Rows.Add(r);
                if (!string.IsNullOrWhiteSpace(search)) g.IsExpanded = g.Rows.Count > 0;
                g.Changed();
            }
        }

        /// <summary>Per row: the accounts using the set that differ from it.</summary>
        private void RefreshDiffersTexts()
        {
            var set = CurrentSet;
            if (set == null) return;
            var users = _readings.Where(r => _sets.SetFor(r.AccountId)?.Id == set.Id).ToList();
            foreach (var row in _setRows.Values)
            {
                if (row.IsViewOnly || row.LeaveAlone) { row.DiffersText = null; continue; }
                var differ = users.Where(r =>
                {
                    var now = r.Settings.TryGetValue(row.Key, out var v) ? v.Value : ClientSettingsFile.GameDefault;
                    return !SetLogic.SameValue(row.Key, now, row.Value);
                }).Select(r => r.AccountName).ToList();
                row.DiffersText = differ.Count == 0 ? null : L.T("Out of step: {0}", string.Join(", ", differ));
            }
        }

        /// <summary>Each account row: how many settings differ from its set.</summary>
        private void UpdateOutOfStep()
        {
            foreach (var a in Accounts)
            {
                var set = _sets.SetFor(a.AccountId);
                var reading = _readings.FirstOrDefault(r => string.Equals(r.AccountId, a.AccountId, StringComparison.OrdinalIgnoreCase));
                if (set == null || reading == null) { a.SetState = null; a.OutOfStep = 0; continue; }
                var n = SetLogic.Todo(set, reading, k => CanFixKey(set, k)).Count;
                a.OutOfStep = n;
                a.SetState = n == 0 ? L.T("matches its set") : n == 1 ? L.T("1 out of step") : L.T("{0} out of step", n);
            }
            OnPropertyChanged(nameof(OutOfStepTotal));
        }

        public int OutOfStepTotal => Accounts.Where(a => a.IsChecked).Sum(a => a.OutOfStep);

        // ---------- editing (the set is saved after every change) ----------

        private void Saved(SetRowVm row)
        {
            var set = CurrentSet;
            if (set == null) return;
            set.UpdatedUtc = DateTime.UtcNow;
            _sets.Save();
            UpdateOutOfStep();
            RefreshDiffersTexts();
        }

        internal void SetValue(SetRowVm row, string value)
        {
            var set = CurrentSet;
            if (set == null || row.IsViewOnly || IsRunning) { row.Load(row.Value); return; }
            set.Values[row.Key] = value;
            row.Load(value);
            Saved(row);
        }

        internal void SetLeaveAlone(SetRowVm row, bool leave)
        {
            var set = CurrentSet;
            if (set == null || IsRunning) return;
            set.SetLeaveAlone(row.Key, leave);
            Saved(row);
        }

        /// <summary>A key box got a key (Unreal name; "" = cleared; null = a key the fixer can't press).</summary>
        internal void SetKey(SetRowVm row, int slot, string unrealName)
        {
            var set = CurrentSet;
            if (set == null || row.Info.Kind != SettingKind.Keys || IsRunning) return;
            if (unrealName == null) { SetNote = L.T("That key can't be set automatically. Use a keyboard key (letters, numbers, F-keys, arrows, Space, Shift, Ctrl, Alt…)."); return; }
            var before = new Dictionary<string, string>(set.Values, StringComparer.Ordinal);
            var cleared = SetLogic.AssignKey(set, row.Key, slot, unrealName.Length == 0 ? null : unrealName);
            _lastCleared = cleared.Select(k => (k, before[k])).ToList();
            OnPropertyChanged(nameof(HasKeepBoth));
            row.Load(set.Values[row.Key]);
            foreach (var other in cleared) if (_setRows.TryGetValue(other, out var o)) o.Load(set.Values[other]);
            SetNote = cleared.Count == 0 ? null
                : L.T("{0} was taken off {1}: a key does one thing.", KeyNames.Display(unrealName), string.Join(", ", cleared.Select(k => _setRows.TryGetValue(k, out var o) ? o.Label : k)));
            Saved(row);
        }

        private List<(string Key, string Value)> _lastCleared = new List<(string, string)>();
        /// <summary>A key was just taken off other actions: KEEP BOTH gives it back to them (the game itself shares keys between contexts).</summary>
        public bool HasKeepBoth => _lastCleared.Count > 0 && HasSetNote;

        partial void OnSetNoteChanged(string value)
        {
            if (string.IsNullOrEmpty(value)) _lastCleared.Clear();
            OnPropertyChanged(nameof(HasSetNote));
            OnPropertyChanged(nameof(HasKeepBoth));
        }

        [RelayCommand]
        private void KeepBothKeys()
        {
            var set = CurrentSet;
            if (set == null || IsRunning || _lastCleared.Count == 0) return;
            foreach (var (key, value) in _lastCleared)
            {
                set.Values[key] = value;
                if (_setRows.TryGetValue(key, out var r)) r.Load(value);
            }
            _lastCleared = new List<(string, string)>();
            SetNote = null;
            Saved(null);
        }

        // ---------- fix to the sets ----------

        /// <summary>Per ticked account with a set: what differs from its set (a copy of the set is taken now, so editing later changes nothing in this run).</summary>
        private List<FortniteFixer.AccountWork> SetWork(Func<string, string, bool> only = null)
        {
            var chosen = new HashSet<string>(Accounts.Where(a => a.IsChecked).Select(a => a.AccountId), StringComparer.OrdinalIgnoreCase);
            var accounts = SafeAccounts();
            var work = new List<FortniteFixer.AccountWork>();
            var learned = _learned;
            foreach (var r in _readings.Where(r => chosen.Contains(r.AccountId)))
            {
                var live = _sets.SetFor(r.AccountId);
                var acc = accounts.FirstOrDefault(a => string.Equals(a.Id, r.AccountId, StringComparison.OrdinalIgnoreCase));
                if (live == null || acc == null) continue;
                var set = new SettingsSet { Id = live.Id, Name = live.Name, Values = new Dictionary<string, string>(live.Values, StringComparer.Ordinal), LeaveAlone = live.LeaveAlone.ToList() };
                var fixable = new HashSet<string>(set.Values.Keys.Where(k => CanFixKey(set, k)), StringComparer.Ordinal);
                var id = r.AccountId;
                var preview = SetLogic.Todo(set, r, fixable.Contains).Where(t => only == null || only(id, t.Key)).ToList();
                if (preview.Count == 0) continue;
                work.Add(new FortniteFixer.AccountWork
                {
                    Account = acc,
                    Preview = preview,
                    Todo = fresh =>
                    {
                        if (fresh == null) return new List<TodoItem>();
                        InGameFix.UseKnownDefaults(new[] { fresh }, learned);
                        return SetLogic.Todo(set, fresh, fixable.Contains).Where(t => only == null || only(id, t.Key)).ToList();
                    }
                });
            }
            return work;
        }

        [RelayCommand]
        private void FixToSets()
        {
            if (IsRunning) return;
            if (!CanFixToSets) { Status(L.T("Pick a set for the accounts first (the Set list on each account)."), true); return; }
            _lastBuilder = only => SetWork(only);
            var work = SetWork();
            if (work.Count == 0) { Status(L.T("Every ticked account already matches its set."), false); return; }
            ShowPlan(RunKind.Fix, work);
        }
    }
}
