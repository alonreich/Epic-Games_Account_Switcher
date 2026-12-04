using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_Globals;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// Saved readings: &lt;user data&gt;\GameSync\fortnite-video.json. Only the latest value per setting and account is kept.
    /// Written atomically (temp file + replace) so a crash never leaves half a file.
    /// </summary>
    public sealed class ReadingStore
    {
        private readonly string _path;
        private readonly object _gate = new object();

        public ReadingStore(string folder = null)
        {
            _path = Path.Combine(folder ?? Path.Combine(Globals.UserDataFolder, "GameSync"), "fortnite-video.json");
        }

        public string FilePath => _path;

        public List<AccountReading> Load()
        {
            lock (_gate)
            {
                try
                {
                    if (!File.Exists(_path)) return new List<AccountReading>();
                    return JsonConvert.DeserializeObject<List<AccountReading>>(File.ReadAllText(_path)) ?? new List<AccountReading>();
                }
                catch (Exception ex)
                {
                    Globals.WriteToLog("[GAMESYNC] Saved readings unreadable; starting empty (file kept)", ex);
                    return new List<AccountReading>();
                }
            }
        }

        public void Save(IEnumerable<AccountReading> readings)
        {
            lock (_gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(readings.ToList(), Formatting.Indented));
                if (File.Exists(_path)) File.Replace(tmp, _path, null);
                else File.Move(tmp, _path);
            }
        }

        /// <summary>Merges rows read on screen into an account's saved reading and saves. Returns the updated list.</summary>
        public List<AccountReading> Record(string accountId, string accountName, IEnumerable<SettingRow> rows, DateTime nowUtc)
        {
            lock (_gate)
            {
                var all = Load();
                var acc = all.FirstOrDefault(a => string.Equals(a.AccountId, accountId, StringComparison.OrdinalIgnoreCase));
                if (acc == null) { acc = new AccountReading { AccountId = accountId }; all.Add(acc); }
                acc.AccountName = accountName;
                acc.Merge(rows, VideoTabParser.Menu, nowUtc);
                Save(all);
                return all;
            }
        }

        /// <summary>Forgets one account's reading (e.g. to read it again from scratch).</summary>
        public List<AccountReading> Forget(string accountId)
        {
            lock (_gate)
            {
                var all = Load();
                all.RemoveAll(a => string.Equals(a.AccountId, accountId, StringComparison.OrdinalIgnoreCase));
                Save(all);
                return all;
            }
        }
    }
}
