using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_GameSync
{
    public sealed class FortniteLogStatus
    {
        public DateTime? OpenedLocal { get; set; }
        public string AccountId { get; set; }
        public bool SettingsLoaded { get; set; }
        public bool SettingsFailed { get; set; }
        public bool SettingsSaving { get; set; }
    }

    public static class FortniteLog
    {
        public static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Logs", "FortniteGame.log");

        private static readonly Regex Opened = new Regex(@"^Log file open,\s*(\d{2}/\d{2}/\d{2}\s+\d{2}:\d{2}:\d{2})", RegexOptions.Multiline | RegexOptions.CultureInvariant);
        private static readonly Regex Account = new Regex(@"(?:/cloudstorage/user/|download for user=)([0-9a-f]{32})\b", RegexOptions.CultureInvariant);

        public static FortniteLogStatus Parse(string text)
        {
            var s = new FortniteLogStatus();
            if (string.IsNullOrEmpty(text)) return s;

            var m = Opened.Match(text);
            if (m.Success && DateTime.TryParseExact(Regex.Replace(m.Groups[1].Value, @"\s+", " "), "MM/dd/yy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var opened))
                s.OpenedLocal = opened;

            var a = Account.Match(text);
            if (a.Success) s.AccountId = a.Groups[1].Value;

            foreach (Match line in Regex.Matches(text, @"^.*DownloadingClientSettings.*$", RegexOptions.Multiline))
            {
                if (line.Value.Contains("step_succeeded") || line.Value.Contains("Completed node")) s.SettingsLoaded = true;
                if (line.Value.Contains("step_failed")) s.SettingsFailed = true;
            }

            var started = text.LastIndexOf("Starting compression for file 'ClientSettings.Sav'", StringComparison.Ordinal);
            var finished = Math.Max(text.LastIndexOf("Write Task Complete: ClientSettings.Sav", StringComparison.Ordinal),
                                    text.LastIndexOf("Local file cache updated", StringComparison.Ordinal));
            s.SettingsSaving = started >= 0 && started > finished;
            return s;
        }

        private static readonly Regex SaveFinished = new Regex(
            @"^\[(\d{4}\.\d{2}\.\d{2}-\d{2}\.\d{2}\.\d{2}):\d{3}\].*Client settings finished saving with result bWasSuccessful: (\d)",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        public static DateTime? LastSaveFinishedUtc(string text, out bool succeeded)
        {
            succeeded = false;
            DateTime? last = null;
            foreach (Match m in SaveFinished.Matches(text ?? ""))
                if (DateTime.TryParseExact(m.Groups[1].Value, "yyyy.MM.dd-HH.mm.ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t))
                {
                    last = t;
                    succeeded = m.Groups[2].Value == "1";
                }
            return last;
        }

        private static readonly Regex SaveEvent = new Regex(
            @"^\[(\d{4}\.\d{2}\.\d{2}-\d{2}\.\d{2}\.\d{2}:\d{3})\].*?(settings save was requested|Client settings finished saving with result bWasSuccessful: (\d))",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);

        public static DateTime? SaveFinishedAfter(string text, DateTime sinceUtc, out bool succeeded)
        {
            succeeded = false;
            var requested = false;
            foreach (Match m in SaveEvent.Matches(text ?? ""))
            {
                if (!DateTime.TryParseExact(m.Groups[1].Value, "yyyy.MM.dd-HH.mm.ss:fff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t))
                    continue;
                if (!m.Groups[3].Success) { requested |= t >= sinceUtc; continue; }
                if (requested)
                {
                    succeeded = m.Groups[3].Value == "1";
                    return t;
                }
            }
            return null;
        }

        public static bool IsFromRunStartedAfter(FortniteLogStatus s, DateTime launchedLocal)
            => s?.OpenedLocal != null && s.OpenedLocal.Value >= launchedLocal.AddSeconds(-5);

        public static string ReadText(string path = null)
        {
            path = path ?? LogPath;
            try
            {
                if (!File.Exists(path)) return "";
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs)) return sr.ReadToEnd();
            }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
    }
}
