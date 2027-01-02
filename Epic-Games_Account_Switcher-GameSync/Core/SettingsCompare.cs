using System;
using System.Collections.Generic;
using System.Linq;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class SettingValue
    {
        public string Menu { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public string Value { get; set; }
        public DateTime ReadUtc { get; set; }
    }

    public sealed class AccountReading
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public Dictionary<string, SettingValue> Settings { get; set; } = new Dictionary<string, SettingValue>();
        public bool IsKeptCopy { get; set; }

        public void Merge(IEnumerable<SettingRow> rows, string menu, DateTime nowUtc)
        {
            foreach (var r in rows ?? Enumerable.Empty<SettingRow>())
                Settings[r.Key] = new SettingValue { Menu = menu, Section = r.Section, Label = r.Label, Value = r.Value, ReadUtc = nowUtc };
            UpdatedUtc = nowUtc;
        }
    }

    public sealed class AccountValue
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public string Value { get; set; }
        public bool IsRead => Value != null;
        public bool IsIncluded { get; set; } = true;
    }

    public sealed class SettingDiff
    {
        public string Key { get; set; }
        public string Menu { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public string Majority { get; set; }
        public bool HasMajority => Majority != null;
        public int MajorityCount { get; set; }
        public int ReadCount { get; set; }
        public List<AccountValue> Values { get; set; } = new List<AccountValue>();
        public List<AccountValue> Outliers { get; set; } = new List<AccountValue>();
        public List<string> DistinctValues { get; set; } = new List<string>();
    }

    public sealed class TodoItem
    {
        public string Key { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        public bool Done { get; set; }
    }

    public static class SettingsCompare
    {
        public static string Normalize(string value) => string.Join(" ", (value ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        private static string Canonical(string key, string value) =>
            key.StartsWith("kbd|", StringComparison.Ordinal) && KeySlots.Parse(value) is string[] slots ? KeySlots.Format(slots) : value;

        public static List<AccountReading> Scope(IEnumerable<AccountReading> readings, ISet<string> included, string reference) =>
            readings.Where(r => included.Contains(r.AccountId) || string.Equals(r.AccountId, reference, StringComparison.OrdinalIgnoreCase)).ToList();

        public static List<SettingDiff> Compare(IReadOnlyList<AccountReading> readings, ISet<string> includedIds = null)
        {
            var accounts = (readings ?? new List<AccountReading>()).Where(r => r != null && r.Settings.Count > 0).ToList();
            var diffs = new List<SettingDiff>();
            if (accounts.Count < 2) return diffs;

            var keys = accounts.SelectMany(a => a.Settings.Keys).Distinct().ToList();
            foreach (var key in keys)
            {
                var sample = accounts.Select(a => a.Settings.TryGetValue(key, out var v) ? v : null).First(v => v != null);
                var values = accounts.Select(a => new AccountValue
                {
                    AccountId = a.AccountId,
                    AccountName = a.AccountName,
                    Value = a.Settings.TryGetValue(key, out var v) ? Canonical(key, v.Value) : null,
                    IsIncluded = includedIds == null || includedIds.Contains(a.AccountId)
                }).ToList();

                var read = values.Where(v => v.IsRead).ToList();
                var allGroups = read.GroupBy(v => Normalize(v.Value)).OrderByDescending(g => g.Count()).ToList();
                var allSame = allGroups.Count == 1 && read.Count == values.Count;
                if (allSame) continue;
                var groups = read.Where(v => v.IsIncluded).GroupBy(v => Normalize(v.Value)).OrderByDescending(g => g.Count()).ToList();

                string majority = null;
                int majorityCount = 0;
                if (groups.Count == 1 || (groups.Count > 1 && groups[0].Count() > groups[1].Count()))
                {
                    majority = groups[0].First().Value;
                    majorityCount = groups[0].Count();
                }

                diffs.Add(new SettingDiff
                {
                    Key = key,
                    Menu = sample.Menu,
                    Section = sample.Section,
                    Label = sample.Label,
                    Majority = majority,
                    MajorityCount = majorityCount,
                    ReadCount = read.Count,
                    Values = values,
                    Outliers = values.Where(v => v.IsIncluded && (!v.IsRead || majority == null || Normalize(v.Value) != Normalize(majority))).ToList(),
                    DistinctValues = groups.Concat(allGroups.Where(g => groups.All(x => x.Key != g.Key))).Select(g => g.First().Value).ToList()
                });
            }
            return diffs.OrderBy(d => d.Section, StringComparer.Ordinal).ThenBy(d => d.Label, StringComparer.Ordinal).ToList();
        }

        public static List<TodoItem> BuildTodo(IEnumerable<SettingDiff> diffs, ISet<string> selectedKeys, IDictionary<string, string> pickedTargets, AccountReading account, bool majorityFallback = true)
        {
            var todo = new List<TodoItem>();
            if (account == null) return todo;
            foreach (var d in diffs ?? Enumerable.Empty<SettingDiff>())
            {
                if (selectedKeys != null && !selectedKeys.Contains(d.Key)) continue;
                var target = pickedTargets != null && pickedTargets.TryGetValue(d.Key, out var picked) && !string.IsNullOrWhiteSpace(picked) ? picked : majorityFallback ? d.Majority : null;
                if (target == null) continue;
                account.Settings.TryGetValue(d.Key, out var current);
                if (current != null && Normalize(Canonical(d.Key, current.Value)) == Normalize(Canonical(d.Key, target))) continue;
                todo.Add(new TodoItem { Key = d.Key, Section = d.Section, Label = d.Label, From = current?.Value, To = target });
            }
            return todo;
        }

        public static string TargetOf(SettingDiff d, string picked, string referenceAccountId)
        {
            if (d == null) return null;
            if (!string.IsNullOrWhiteSpace(picked)) return picked;
            if (!string.IsNullOrWhiteSpace(referenceAccountId))
            {
                var v = d.Values.FirstOrDefault(x => string.Equals(x.AccountId, referenceAccountId, StringComparison.OrdinalIgnoreCase));
                return v != null && v.IsRead ? v.Value : null;
            }
            return d.Majority;
        }

        public static List<AccountValue> ToChange(SettingDiff d, string target)
        {
            if (d == null) return new List<AccountValue>();
            if (target == null) return d.Values.Where(v => v.IsIncluded).ToList();
            return d.Values.Where(v => v.IsIncluded && (!v.IsRead || Normalize(v.Value) != Normalize(target))).ToList();
        }

        public static string ChangeLine(SettingDiff d, string target, Func<string, string> shown = null)
        {
            if (d == null) return "";
            string Show(AccountValue v) => v.IsRead ? (shown?.Invoke(v.Value) ?? v.Value) : Epic_Games_Account_Switcher_Globals.L.T("not read");
            if (target == null) return string.Join(" · ", d.Values.Select(v => v.AccountName + ": " + Show(v) + (v.IsIncluded ? "" : " (" + Epic_Games_Account_Switcher_Globals.L.T("not included") + ")")));
            var to = shown?.Invoke(target) ?? target;
            return string.Join(" · ", ToChange(d, target)
                .GroupBy(v => v.IsRead ? Normalize(v.Value) : "\u0001")
                .Select(g => string.Join(", ", g.Select(v => v.AccountName)) + ": " + Show(g.First()) + " → " + to));
        }

        public static void UpdateTodo(IEnumerable<TodoItem> todo, IEnumerable<SettingRow> rowsOnScreen)
        {
            var byKey = (rowsOnScreen ?? Enumerable.Empty<SettingRow>()).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
            foreach (var t in todo ?? Enumerable.Empty<TodoItem>())
                if (byKey.TryGetValue(t.Key, out var row)) t.Done = Normalize(row.Value) == Normalize(t.To);
        }
    }
}
