using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    public enum FixSpeed { Safer, Normal, Faster }

    public static class FixSpeeds
    {
        public static double Factor(FixSpeed speed) => speed == FixSpeed.Safer ? 1.6 : speed == FixSpeed.Faster ? 0.6 : 1.0;

        public static FixSpeed Parse(string text) => Enum.TryParse<FixSpeed>(text, true, out var s) ? s : FixSpeed.Normal;
    }

    public sealed class SettingsSet
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string CopiedFrom { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<string> LeaveAlone { get; set; } = new List<string>();

        public bool IsLeftAlone(string key) => LeaveAlone.Contains(key, StringComparer.Ordinal);

        public void SetLeaveAlone(string key, bool leave)
        {
            LeaveAlone.RemoveAll(k => string.Equals(k, key, StringComparison.Ordinal));
            if (leave) LeaveAlone.Add(key);
        }
    }

    public sealed class SettingsSetStore
    {
        public const string FileName = "settings-sets.json";

        public int Version { get; set; } = 1;
        public List<SettingsSet> Sets { get; set; } = new List<SettingsSet>();
        public Dictionary<string, string> Assignments { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Speed { get; set; } = nameof(FixSpeed.Normal);

        public static string DefaultPath => Path.Combine(JsonFile.Folder, FileName);

        public static SettingsSetStore Load(string path = null)
        {
            var store = JsonFile.Load<SettingsSetStore>(path ?? DefaultPath) ?? new SettingsSetStore();
            store.Sets = (store.Sets ?? new List<SettingsSet>()).Where(s => s != null && !string.IsNullOrWhiteSpace(s.Id)).ToList();
            foreach (var s in store.Sets)
            {
                s.Values = new Dictionary<string, string>(s.Values ?? new Dictionary<string, string>(), StringComparer.Ordinal);
                s.LeaveAlone = s.LeaveAlone ?? new List<string>();
                s.Name = string.IsNullOrWhiteSpace(s.Name) ? "Set" : s.Name;
            }
            store.Assignments = new Dictionary<string, string>(store.Assignments ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var gone in store.Assignments.Where(a => store.Find(a.Value) == null).Select(a => a.Key).ToList()) store.Assignments.Remove(gone);
            return store;
        }

        public void Save(string path = null) => JsonFile.Save(path ?? DefaultPath, this);

        [Newtonsoft.Json.JsonIgnore]
        public FixSpeed SpeedValue
        {
            get => FixSpeeds.Parse(Speed);
            set => Speed = value.ToString();
        }

        public SettingsSet Find(string id) => id == null ? null : Sets.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

        public SettingsSet SetFor(string accountId) =>
            accountId != null && Assignments.TryGetValue(accountId, out var id) ? Find(id) : null;

        public void Assign(string accountId, string setId)
        {
            if (string.IsNullOrWhiteSpace(accountId)) return;
            if (setId == null || Find(setId) == null) Assignments.Remove(accountId);
            else Assignments[accountId] = setId;
        }

        public SettingsSet Create(string name, AccountReading from, DateTime nowUtc)
        {
            var set = new SettingsSet
            {
                Id = NewId(),
                Name = UniqueName(string.IsNullOrWhiteSpace(name) ? "Main" : name.Trim()),
                CopiedFrom = from?.AccountName,
                UpdatedUtc = nowUtc
            };
            if (from != null)
                foreach (var kv in from.Settings)
                    if (kv.Value?.Value != null) set.Values[kv.Key] = kv.Value.Value;
            Sets.Add(set);
            return set;
        }

        public bool Rename(string id, string name)
        {
            var set = Find(id);
            if (set == null || string.IsNullOrWhiteSpace(name)) return false;
            var trimmed = name.Trim();
            if (Sets.Any(s => s != set && string.Equals(s.Name, trimmed, StringComparison.CurrentCultureIgnoreCase))) return false;
            set.Name = trimmed;
            return true;
        }

        public void Delete(string id)
        {
            Sets.RemoveAll(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            foreach (var a in Assignments.Where(a => a.Value == id).Select(a => a.Key).ToList()) Assignments.Remove(a);
        }

        public string UniqueName(string name)
        {
            var candidate = name;
            for (int i = 2; Sets.Any(s => string.Equals(s.Name, candidate, StringComparison.CurrentCultureIgnoreCase)); i++) candidate = name + " " + i;
            return candidate;
        }

        private string NewId()
        {
            for (int i = Sets.Count + 1; ; i++)
            {
                var id = "set" + i.ToString(CultureInfo.InvariantCulture);
                if (Find(id) == null) return id;
            }
        }
    }

    public static class KeySlots
    {
        public const string Empty = "-";

        public static string[] Parse(string value)
        {
            if (value == null || value == ClientSettingsFile.GameDefault) return null;
            if (value == "Not bound") return new string[2];
            var parts = value.Split(new[] { " / " }, StringSplitOptions.None).Select(p => p.Trim()).ToArray();
            var slots = new string[2];
            for (int i = 0; i < Math.Min(2, parts.Length); i++) slots[i] = parts[i].Length == 0 || parts[i] == Empty ? null : parts[i];
            return slots;
        }

        public static string Format(string[] slots)
        {
            var a = slots != null && slots.Length > 0 ? slots[0] : null;
            var b = slots != null && slots.Length > 1 ? slots[1] : null;
            if (a == null && b == null) return "Not bound";
            if (b == null) return a;
            return (a ?? Empty) + " / " + b;
        }

        public static bool Same(string a, string b)
        {
            var x = Parse(a);
            var y = Parse(b);
            if (x == null || y == null) return SettingsCompare.Normalize(a) == SettingsCompare.Normalize(b);
            return string.Equals(x[0], y[0], StringComparison.OrdinalIgnoreCase) && string.Equals(x[1], y[1], StringComparison.OrdinalIgnoreCase);
        }

        public static IEnumerable<string> Keys(string value) => (Parse(value) ?? new string[2]).Where(k => k != null);

        public static string ModePrefix(string key)
        {
            if (key == null || !key.StartsWith("kbd|", StringComparison.Ordinal)) return null;
            var second = key.IndexOf('|', 4);
            return second < 0 ? null : key.Substring(0, second + 1);
        }
    }

    public static class SetLogic
    {
        public static List<TodoItem> Todo(SettingsSet set, AccountReading reading, Func<string, bool> canFix = null)
        {
            var todo = new List<TodoItem>();
            if (set == null || reading == null) return todo;
            foreach (var kv in set.Values.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (set.IsLeftAlone(kv.Key) || kv.Value == null) continue;
                if (canFix != null && !canFix(kv.Key)) continue;
                reading.Settings.TryGetValue(kv.Key, out var current);
                var now = current?.Value ?? ClientSettingsFile.GameDefault;
                if (SameValue(kv.Key, now, kv.Value)) continue;
                todo.Add(new TodoItem { Key = kv.Key, Section = current?.Section, Label = current?.Label ?? ClientSettingsFile.Humanize(kv.Key.Split('|').Last()), From = now, To = kv.Value });
            }
            return todo;
        }

        public const double FileNumberTolerance = 0.00006;

        public static bool SameValue(string key, string a, string b) =>
            key != null && key.StartsWith("kbd|", StringComparison.Ordinal) ? KeySlots.Same(a, b) : InGameFix.ValueMatches(a, b, FileNumberTolerance);

        public static List<string> AssignKey(SettingsSet set, string key, int slot, string keyName)
        {
            var cleared = new List<string>();
            if (set == null || key == null || slot < 0 || slot > 1) return cleared;
            set.Values.TryGetValue(key, out var current);
            var slots = KeySlots.Parse(current) ?? new string[2];
            slots[slot] = string.IsNullOrWhiteSpace(keyName) ? null : keyName;
            if (slots[0] != null && string.Equals(slots[0], slots[1], StringComparison.OrdinalIgnoreCase)) slots[1 - slot] = null;
            set.Values[key] = KeySlots.Format(slots);
            if (keyName == null) return cleared;

            var mode = KeySlots.ModePrefix(key);
            foreach (var other in set.Values.Keys.Where(k => k != key && KeySlots.ModePrefix(k) == mode).ToList())
            {
                var o = KeySlots.Parse(set.Values[other]);
                if (o == null) continue;
                var hit = false;
                for (int i = 0; i < 2; i++)
                    if (string.Equals(o[i], keyName, StringComparison.OrdinalIgnoreCase)) { o[i] = null; hit = true; }
                if (!hit) continue;
                set.Values[other] = KeySlots.Format(o);
                cleared.Add(other);
            }
            return cleared;
        }

        public static Dictionary<string, List<string>> Clashes(SettingsSet set)
        {
            var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (set == null) return result;
            foreach (var g in set.Values.Where(kv => KeySlots.ModePrefix(kv.Key) != null)
                         .SelectMany(kv => KeySlots.Keys(kv.Value).Select(k => (Mode: KeySlots.ModePrefix(kv.Key), Key: k, Action: kv.Key)))
                         .GroupBy(x => x.Mode + x.Key, StringComparer.OrdinalIgnoreCase))
            {
                var actions = g.Select(x => x.Action).Distinct().ToList();
                if (actions.Count > 1) result[g.First().Key] = actions;
            }
            return result;
        }

        public static string FromShown(string typed, double? scale)
        {
            var n = InGameFix.ShownNumber(typed);
            if (!n.HasValue) return null;
            var v = scale.HasValue && scale.Value > 0 ? n.Value / scale.Value : n.Value;
            return v.ToString("0.######", CultureInfo.InvariantCulture);
        }

        public static string ToShown(string fileValue, double? scale)
        {
            if (!scale.HasValue || !InGameFix.TryNumber(fileValue, out var v)) return fileValue;
            return (v * scale.Value).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }

        public static string ToShown(string fileValue, ShownFormat format) => InGameFix.Shown(format, fileValue) ?? fileValue;

        public static string FromShown(string typed, ShownFormat format, out string error)
        {
            error = null;
            var n = InGameFix.ShownNumber(typed);
            if (!n.HasValue) { error = L.T("Type a number."); return null; }
            if (format != null && ((format.Min.HasValue && n.Value < format.Min.Value) || (format.Max.HasValue && n.Value > format.Max.Value)))
            {
                error = format.Max.HasValue
                    ? L.T("Use {0} to {1}.", format.Number(format.Min ?? 0), format.Number(format.Max.Value))
                    : L.T("Use {0} or more.", format.Number(format.Min ?? 0));
                return null;
            }
            return FromShown(typed, format?.Scale);
        }
    }

    public enum SettingKind { Toggle, Number, Choice, Keys, ViewOnly }

    public sealed class SettingInfo
    {
        public string Key { get; set; }
        public string Tab { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public SettingKind Kind { get; set; }
        public string ViewOnlyReason { get; set; }
        public double? Scale { get; set; }
        public ShownFormat Format { get; set; }
        public List<string> GameOptions { get; set; }
        public bool IsGameName { get; set; }
    }

    public static class SettingCatalog
    {
        public const string VideoTab = "VIDEO";
        public const string OtherModesTab = "OTHER MODES";

        public static IReadOnlyList<string> TabOrder => InGameFix.Tabs.Where(t => t != InGameFix.NeverOpenTab).Concat(new[] { OtherModesTab }).ToList();

        public static SettingInfo Describe(string key, string label, string section, string value, string sampleValue, LearnedMap learned)
        {
            key = key ?? "";
            var info = new SettingInfo { Key = key, Label = label ?? key, Section = section };
            var game = InGameFix.GameRow(key, learned);
            if (game != null) { info.Label = game.Value.Row; info.IsGameName = true; }
            info.Scale = InGameFix.ScaleFor(key, learned);
            info.Format = InGameFix.FormatFor(key, learned);
            info.GameOptions = learned != null && learned.Rows.TryGetValue(key, out var learnedRow) && learnedRow.Options != null && learnedRow.Options.Count > 0 ? learnedRow.Options.ToList() : null;
            var v = value == ClientSettingsFile.GameDefault || value == null ? sampleValue ?? value : value;

            if (key.StartsWith("video|", StringComparison.Ordinal)) return ViewOnly(info, VideoTab, L.T("Video settings are the same for every account on this PC."));
            if (key.StartsWith("pad|", StringComparison.Ordinal)) return ViewOnly(info, "CONTROLLER MAPPING", L.T("Controller buttons are not changed automatically yet."));
            if (key.StartsWith("part|", StringComparison.Ordinal)) return ViewOnly(info, OtherModesTab, L.T("Settings of other game modes are not changed automatically yet."));
            if (key == "hud|layout" || (v ?? "").StartsWith("Data (", StringComparison.Ordinal))
                return ViewOnly(info, game?.Tab ?? InGameFix.TabFor(key), L.T("This setting is stored as data, not as a value on a settings screen."));
            if (key.StartsWith("kbd|", StringComparison.Ordinal))
            {
                info.Tab = "KEYBOARD CONTROLS";
                var parts = key.Split('|');
                if (parts.Length < 3 || parts[1] != InGameFix.KeyMode)
                    return ViewOnly(info, info.Tab, L.T("Only Battle Royale keys are changed automatically (they are the ones the game's Keyboard Controls screen changes)."));
                if (parts.Length > 4 || (parts.Length == 4 && parts[3] != "rev"))
                    return ViewOnly(info, info.Tab, L.T("Extra bindings of the same action are not changed automatically yet."));
                if ((KeySlots.Parse(v) ?? Array.Empty<string>()).Any(InGameFix.IsMouseKey))
                    return ViewOnly(info, info.Tab, L.T("Only keyboard keys are set automatically (not mouse buttons)."));
                info.Kind = SettingKind.Keys;
                return info;
            }

            info.Tab = game?.Tab ?? InGameFix.TabFor(key);
            if (v == "On" || v == "Off") info.Kind = SettingKind.Toggle;
            else if (InGameFix.TryNumber(v, out _)) info.Kind = SettingKind.Number;
            else if (v == null || v == ClientSettingsFile.GameDefault) return ViewOnly(info, info.Tab, L.T("The game's default for this setting is not known yet."));
            else info.Kind = SettingKind.Choice;
            return info;
        }

        private static SettingInfo ViewOnly(SettingInfo info, string tab, string reason)
        {
            info.Tab = tab;
            info.Kind = SettingKind.ViewOnly;
            info.ViewOnlyReason = reason;
            return info;
        }

        public static bool CanFix(string key, string value, string sampleValue, LearnedMap learned) =>
            Describe(key, null, null, value, sampleValue, learned).Kind != SettingKind.ViewOnly;

        public static int TabIndex(string tab)
        {
            var order = TabOrder;
            for (int i = 0; i < order.Count; i++) if (string.Equals(order[i], tab, StringComparison.OrdinalIgnoreCase)) return i;
            return order.Count;
        }

        public static string TabTitle(string tab) =>
            string.IsNullOrEmpty(tab) ? tab
                : Regex.Replace(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tab.ToLowerInvariant()), @"\b(And|Ui)\b", m => m.Value == "And" ? "and" : "UI");

        public static bool Matches(string search, params string[] fields)
        {
            if (string.IsNullOrWhiteSpace(search)) return true;
            var hay = string.Join(" ", fields.Where(f => f != null)).ToLowerInvariant();
            return Regex.Split(search.ToLowerInvariant(), @"\s+").Where(w => w.Length > 0).All(hay.Contains);
        }
    }
}
