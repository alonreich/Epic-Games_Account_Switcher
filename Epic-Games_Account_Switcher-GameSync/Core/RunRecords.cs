using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_Globals;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_GameSync
{
    public static class JsonFile
    {
        public static string Folder => Path.Combine(Globals.UserDataFolder, "GameSync");

        public static T Load<T>(string path) where T : class
        {
            try { return File.Exists(path) ? JsonConvert.DeserializeObject<T>(File.ReadAllText(path)) : null; }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Unreadable file " + Path.GetFileName(path) + "; ignored", ex);
                UnreadableFile.Preserve(path);
                return null;
            }
        }

        public static void Save<T>(string path, T value)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(value, Formatting.Indented));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not save " + Path.GetFileName(path), ex); }
        }

        public static void Remove(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not remove " + Path.GetFileName(path), ex); }
        }
    }

    public sealed class IgnoredSettings
    {
        public List<string> Keys { get; set; } = new List<string>();

        public static string DefaultPath => Path.Combine(JsonFile.Folder, "ignored-settings.json");

        public static IgnoredSettings Load(string path = null) => JsonFile.Load<IgnoredSettings>(path ?? DefaultPath) ?? new IgnoredSettings();
        public void Save(string path = null) => JsonFile.Save(path ?? DefaultPath, this);

        public bool Contains(string key) => Keys.Any(k => string.Equals(k, key, StringComparison.Ordinal));

        public void Set(string key, bool ignored)
        {
            Keys.RemoveAll(k => string.Equals(k, key, StringComparison.Ordinal));
            if (ignored) Keys.Add(key);
        }
    }

    public sealed class RunState
    {
        public DateTime StartedUtc { get; set; }
        public string Kind { get; set; }
        public string OriginalAccountId { get; set; }
        public string OriginalAccountName { get; set; }

        public static string DefaultPath => Path.Combine(JsonFile.Folder, "run-in-progress.json");

        public static RunState Load(string path = null) => JsonFile.Load<RunState>(path ?? DefaultPath);
        public void Save(string path = null) => JsonFile.Save(path ?? DefaultPath, this);
        public static void Clear(string path = null) => JsonFile.Remove(path ?? DefaultPath);
    }

    public sealed class LastFix
    {
        public DateTime FinishedUtc { get; set; }
        public List<LastFixAccount> Accounts { get; set; } = new List<LastFixAccount>();

        public int Count => Accounts.Sum(a => a.Items.Count);

        public static string DefaultPath => Path.Combine(JsonFile.Folder, "last-fix.json");

        public static LastFix Load(string path = null) => JsonFile.Load<LastFix>(path ?? DefaultPath);
        public void Save(string path = null) => JsonFile.Save(path ?? DefaultPath, this);
        public static void Clear(string path = null) => JsonFile.Remove(path ?? DefaultPath);

        public static LastFix From(IEnumerable<FixResult> results, DateTime nowUtc)
        {
            var fix = new LastFix { FinishedUtc = nowUtc };
            foreach (var g in (results ?? Enumerable.Empty<FixResult>())
                         .Where(r => r.Outcome == FixOutcome.Fixed && r.AccountId != null && r.From != null && r.To != null)
                         .GroupBy(r => r.AccountId, StringComparer.OrdinalIgnoreCase))
                fix.Accounts.Add(new LastFixAccount
                {
                    AccountId = g.Key,
                    AccountName = g.First().AccountName,
                    Items = g.Select(r => new TodoItem { Key = r.Key, Label = r.Label, From = r.From, To = r.To }).ToList()
                });
            return fix;
        }

        public static List<TodoItem> UndoTodo(LastFixAccount account, AccountReading now)
        {
            var todo = new List<TodoItem>();
            if (account == null) return todo;
            foreach (var item in account.Items)
            {
                var current = now != null && now.Settings.TryGetValue(item.Key, out var v) ? v.Value : ClientSettingsFile.GameDefault;
                if (SettingsCompare.Normalize(current) != SettingsCompare.Normalize(item.To)) continue;
                todo.Add(new TodoItem { Key = item.Key, Section = item.Section, Label = item.Label, From = current, To = item.From });
            }
            return todo;
        }
    }

    public sealed class LastFixAccount
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public List<TodoItem> Items { get; set; } = new List<TodoItem>();
    }

    public static class SafetyTimer
    {
        public static readonly TimeSpan PerAccount = TimeSpan.FromMinutes(15);
        public static readonly TimeSpan Spare = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan PerChange = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan CleanupGrace = TimeSpan.FromMinutes(5);

        public static TimeSpan Budget(int accounts, int changes = 0) =>
            TimeSpan.FromTicks(PerAccount.Ticks * Math.Max(1, accounts) + PerChange.Ticks * Math.Max(0, changes)) + Spare;
    }

    public static class Freshness
    {
        public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(3);

        public static bool IsStale(DateTime updatedUtc, DateTime nowUtc) => nowUtc - updatedUtc > StaleAfter;

        public static readonly TimeSpan RecentFor = TimeSpan.FromHours(24);

        public static bool IsRecent(DateTime? updatedUtc, DateTime nowUtc) => updatedUtc.HasValue && nowUtc - updatedUtc.Value <= RecentFor;

        public static List<string> RefreshTargets(IEnumerable<(string Id, DateTime? UpdatedUtc)> ticked, DateTime nowUtc)
        {
            var all = ticked.ToList();
            var old = all.Where(a => !IsRecent(a.UpdatedUtc, nowUtc)).Select(a => a.Id).ToList();
            return old.Count > 0 ? old : all.Select(a => a.Id).ToList();
        }

        public static string Age(DateTime updatedUtc, DateTime nowUtc)
        {
            var local = updatedUtc.ToLocalTime().Date;
            var today = nowUtc.ToLocalTime().Date;
            var days = (int)(today - local).TotalDays;
            if (days <= 0) return L.T("today");
            if (days == 1) return L.T("yesterday");
            return L.T("{0} days ago", days);
        }
    }

    public sealed class RunProgress
    {
        public string AccountName { get; set; }
        public int Index { get; set; }
        public int Count { get; set; }
        public string Phase { get; set; }
        public double Fraction { get; set; }

        public string Line => string.IsNullOrEmpty(AccountName) || Index >= Count ? Phase : L.T("{0} ({1} of {2}):", AccountName, Index + 1, Count) + " " + Phase;
    }

    public sealed class ProgressTracker
    {
        private readonly int _count;
        private readonly Action<RunProgress> _sink;
        private int _index;
        private string _name;
        private double _accountFraction;
        private double _best;

        public ProgressTracker(int count, Action<RunProgress> sink) { _count = Math.Max(1, count); _sink = sink; }

        public void BeginAccount(int index, string name) { _index = index; _name = name; _accountFraction = 0; }

        public void At(double fraction) => _accountFraction = Math.Max(_accountFraction, Math.Min(1, Math.Max(0, fraction)));

        public void Report(string phase, double? fraction = null)
        {
            if (fraction.HasValue) At(fraction.Value);
            _best = Math.Max(_best, Math.Min(0.97, (_index + _accountFraction) / _count));
            _sink?.Invoke(new RunProgress { AccountName = _name, Index = _index, Count = _count, Phase = phase, Fraction = _best });
        }

        public void Finishing(string phase)
        {
            _index = _count;
            _accountFraction = 0;
            _best = Math.Max(_best, 0.98);
            _sink?.Invoke(new RunProgress { Index = _count, Count = _count, Phase = phase, Fraction = _best });
        }

        public Action<string> PhaseOnly => s => Report(s);
    }
}
