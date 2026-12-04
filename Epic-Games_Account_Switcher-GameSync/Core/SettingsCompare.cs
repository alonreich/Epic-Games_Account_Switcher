using System;
using System.Collections.Generic;
using System.Linq;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>The latest value seen for one setting of one account.</summary>
    public sealed class SettingValue
    {
        public string Menu { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public string Value { get; set; }
        public DateTime ReadUtc { get; set; }
    }

    /// <summary>Everything read so far for one account (only the latest value per setting is kept).</summary>
    public sealed class AccountReading
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public Dictionary<string, SettingValue> Settings { get; set; } = new Dictionary<string, SettingValue>();

        /// <summary>Adds or updates the rows that are on screen now; rows read earlier (other scroll positions) are kept.</summary>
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
        /// <summary>Null when this account's reading does not have this setting yet ("Not read").</summary>
        public string Value { get; set; }
        public bool IsRead => Value != null;
    }

    /// <summary>One setting where the accounts are not all the same.</summary>
    public sealed class SettingDiff
    {
        public string Key { get; set; }
        public string Menu { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        /// <summary>The value most accounts have. Null when there is no single most common value ("No majority").</summary>
        public string Majority { get; set; }
        public bool HasMajority => Majority != null;
        /// <summary>How many accounts have the majority value.</summary>
        public int MajorityCount { get; set; }
        /// <summary>How many accounts have this setting read.</summary>
        public int ReadCount { get; set; }
        public List<AccountValue> Values { get; set; } = new List<AccountValue>();
        /// <summary>Accounts that differ from the majority (all read accounts when there is no majority) plus accounts not read yet.</summary>
        public List<AccountValue> Outliers { get; set; } = new List<AccountValue>();
        /// <summary>All different values seen, most common first (for picking a target when there is no majority).</summary>
        public List<string> DistinctValues { get; set; } = new List<string>();
    }

    /// <summary>One thing the user should change in the game for the account signed in now.</summary>
    public sealed class TodoItem
    {
        public string Key { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        public bool Done { get; set; }
    }

    /// <summary>Compares the latest readings of several accounts. Pure logic, unit-tested.</summary>
    public static class SettingsCompare
    {
        /// <summary>Values that differ only in letter case or spacing count as the same.</summary>
        public static string Normalize(string value) => string.Join(" ", (value ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        /// <summary>Only the settings where the accounts differ (or some account has not been read). Needs readings of 2+ accounts.</summary>
        public static List<SettingDiff> Compare(IReadOnlyList<AccountReading> readings)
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
                    Value = a.Settings.TryGetValue(key, out var v) ? v.Value : null
                }).ToList();

                var read = values.Where(v => v.IsRead).ToList();
                var groups = read.GroupBy(v => Normalize(v.Value)).OrderByDescending(g => g.Count()).ToList();
                var allSame = groups.Count == 1 && read.Count == values.Count;
                if (allSame) continue;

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
                    Outliers = values.Where(v => !v.IsRead || majority == null || Normalize(v.Value) != Normalize(majority)).ToList(),
                    DistinctValues = groups.Select(g => g.First().Value).ToList()
                });
            }
            return diffs.OrderBy(d => d.Section, StringComparer.Ordinal).ThenBy(d => d.Label, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// What one account must change: for every selected setting, its value -> the target (the majority, or the value the
        /// user picked when there is no majority). Settings without a target, or already equal, are left out.
        /// </summary>
        public static List<TodoItem> BuildTodo(IEnumerable<SettingDiff> diffs, ISet<string> selectedKeys, IDictionary<string, string> pickedTargets, AccountReading account)
        {
            var todo = new List<TodoItem>();
            if (account == null) return todo;
            foreach (var d in diffs ?? Enumerable.Empty<SettingDiff>())
            {
                if (selectedKeys != null && !selectedKeys.Contains(d.Key)) continue;
                var target = pickedTargets != null && pickedTargets.TryGetValue(d.Key, out var picked) && !string.IsNullOrWhiteSpace(picked) ? picked : d.Majority;
                if (target == null) continue;
                account.Settings.TryGetValue(d.Key, out var current);
                if (current != null && Normalize(current.Value) == Normalize(target)) continue;
                todo.Add(new TodoItem { Key = d.Key, Section = d.Section, Label = d.Label, From = current?.Value, To = target });
            }
            return todo;
        }

        /// <summary>Marks to-do items done when the value just read matches the target.</summary>
        public static void UpdateTodo(IEnumerable<TodoItem> todo, IEnumerable<SettingRow> rowsOnScreen)
        {
            var byKey = (rowsOnScreen ?? Enumerable.Empty<SettingRow>()).GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
            foreach (var t in todo ?? Enumerable.Empty<TodoItem>())
                if (byKey.TryGetValue(t.Key, out var row)) t.Done = Normalize(row.Value) == Normalize(t.To);
        }
    }
}
