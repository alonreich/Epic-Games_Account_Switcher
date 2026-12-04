using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>What Fortnite's own log (%LOCALAPPDATA%\FortniteGame\Saved\Logs\FortniteGame.log) says about the current run.</summary>
    public sealed class FortniteLogStatus
    {
        /// <summary>Local time the game opened this log ("Log file open, 12/04/26 10:34:41"). Null when unknown.</summary>
        public DateTime? OpenedLocal { get; set; }
        /// <summary>The Epic account the game signed in with (from its cloud storage requests). Null until known.</summary>
        public string AccountId { get; set; }
        /// <summary>The game finished loading this account's settings from Epic's cloud into the local file.</summary>
        public bool SettingsLoaded { get; set; }
        /// <summary>Loading the settings failed.</summary>
        public bool SettingsFailed { get; set; }
        /// <summary>The game is saving the settings right now (started, not finished): wait before closing it.</summary>
        public bool SettingsSaving { get; set; }
    }

    /// <summary>Reads Fortnite's log. Pure logic (text in, status out), unit-tested.</summary>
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

        /// <summary>
        /// The last time (UTC, as the log's own timestamps) the game finished saving the settings to Epic's cloud and the
        /// local file, and whether that worked. The game saves about 20 seconds after APPLY. Null when it has not saved.
        /// </summary>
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

        /// <summary>
        /// The first save the game finished after it was asked to save at or after <paramref name="sinceUtc"/> (UTC, the log's
        /// own clock). A save that was asked for earlier and finished later never counts: that one holds the old values.
        /// Null while no such save has finished.
        /// </summary>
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

        /// <summary>
        /// True when the log belongs to a run that started at or after <paramref name="launchedLocal"/> (an older log from
        /// the previous run must never count). Allows a little clock slack.
        /// </summary>
        public static bool IsFromRunStartedAfter(FortniteLogStatus s, DateTime launchedLocal)
            => s?.OpenedLocal != null && s.OpenedLocal.Value >= launchedLocal.AddSeconds(-5);

        /// <summary>Reads the log even while the game has it open. Empty when it does not exist.</summary>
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
