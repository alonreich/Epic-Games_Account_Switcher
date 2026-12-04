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
        // Set while the file can't be read and no safety copy of it could be made: saving would destroy it.
        private bool _unreadableAndUnsaved;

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
                    var list = JsonConvert.DeserializeObject<List<AccountReading>>(File.ReadAllText(_path)) ?? new List<AccountReading>();
                    _unreadableAndUnsaved = false;
                    return list;
                }
                catch (Exception ex)
                {
                    Globals.WriteToLog("[GAMESYNC] Saved readings unreadable; starting empty", ex);
                    PreserveUnreadableFile();
                    return new List<AccountReading>();
                }
            }
        }

        /// <summary>Copies an unreadable readings file aside before the next save; without a copy, saving is blocked.</summary>
        private void PreserveUnreadableFile() => _unreadableAndUnsaved = !UnreadableFile.Preserve(_path);

        public void Save(IEnumerable<AccountReading> readings)
        {
            lock (_gate)
            {
                if (_unreadableAndUnsaved && File.Exists(_path))
                    throw new IOException("The saved readings could not be read or copied, so they were not overwritten.");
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

    /// <summary>
    /// Keeps an unreadable data file before it is replaced: copies it to &lt;file&gt;.unreadable_&lt;time&gt;, once per content.
    /// Returns true when such a copy exists (made now or earlier); false means the file must not be overwritten.
    /// </summary>
    public static class UnreadableFile
    {
        public static bool Preserve(string path)
        {
            try
            {
                if (!File.Exists(path)) return true;
                var bytes = File.ReadAllBytes(path);
                foreach (var existing in Directory.GetFiles(Path.GetDirectoryName(path), Path.GetFileName(path) + ".unreadable_*"))
                    if (new FileInfo(existing).Length == bytes.Length && File.ReadAllBytes(existing).AsSpan().SequenceEqual(bytes)) return true;
                var copy = path + ".unreadable_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
                File.WriteAllBytes(copy, bytes);
                Globals.WriteToLog("[GAMESYNC] Unreadable file kept as " + copy);
                return true;
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Could not keep the unreadable file " + Path.GetFileName(path) + "; it will not be overwritten", ex);
                return false;
            }
        }
    }
}
