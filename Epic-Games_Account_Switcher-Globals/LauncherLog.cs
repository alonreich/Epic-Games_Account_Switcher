using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_Globals
{
    /// <summary>
    /// Who the RUNNING Epic Games Launcher says is signed in, read from its own log.
    /// The switcher writes the registry identifiers and auth files itself, so those can't prove who the launcher really
    /// signed in. The launcher's log can: it names the account it logged in ("EpicAccountId=f77...ea2", first and last
    /// three characters only) and its EOS state ("[EOS SDK: LoggedIn]" / "[EOS SDK: NotLoggedIn]").
    /// </summary>
    public static class LauncherLog
    {
        public sealed class State
        {
            /// <summary>Shortened account id as the launcher logs it, e.g. "f77...ea2". Null when none was logged yet.</summary>
            public string ShortAccountId { get; set; }
            /// <summary>True / false from the latest EOS status in the log; null when the log has none yet.</summary>
            public bool? LoggedIn { get; set; }
            public bool HasIdentity => !string.IsNullOrEmpty(ShortAccountId);
            public bool IsSignedIn => HasIdentity && LoggedIn == true;
        }

        private static readonly Regex AccountIdPattern = new Regex(@"(?:EpicAccountId|LocalUserId|FirstUserId)=\[?([0-9a-fA-F]{3}\.\.\.[0-9a-fA-F]{3})\]?", RegexOptions.Compiled);
        private static readonly Regex StatusPattern = new Regex(@"\[EOS SDK: (LoggedIn|NotLoggedIn|LoggedOut)\]", RegexOptions.Compiled);

        /// <summary>Reads the latest identity and sign-in status from launcher log lines (oldest first).</summary>
        public static State Parse(IEnumerable<string> lines)
        {
            var state = new State();
            if (lines == null) return state;
            foreach (var line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;
                var status = StatusPattern.Match(line);
                if (status.Success) state.LoggedIn = status.Groups[1].Value == "LoggedIn";
                var id = AccountIdPattern.Match(line);
                if (id.Success) state.ShortAccountId = id.Groups[1].Value.ToLowerInvariant();
            }
            return state;
        }

        /// <summary>True when the launcher's shortened id ("abc...xyz") can belong to the full account id.</summary>
        public static bool Matches(string fullAccountId, string shortAccountId)
        {
            if (string.IsNullOrWhiteSpace(fullAccountId) || string.IsNullOrWhiteSpace(shortAccountId)) return false;
            var parts = shortAccountId.Split(new[] { "..." }, StringSplitOptions.None);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0) return false;
            var id = fullAccountId.Trim();
            if (id.Length < parts[0].Length + parts[1].Length) return false;
            return id.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) && id.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The saved account the launcher's shortened id points to, preferring <paramref name="preferredId"/> when it matches.
        /// Null when no saved account matches or the match is ambiguous.
        /// </summary>
        public static string ResolveAccountId(string shortAccountId, IEnumerable<string> knownAccountIds, string preferredId = null)
        {
            if (string.IsNullOrWhiteSpace(shortAccountId)) return null;
            if (Matches(preferredId, shortAccountId)) return preferredId;
            var matches = (knownAccountIds ?? Enumerable.Empty<string>()).Where(id => Matches(id, shortAccountId)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        /// <summary>
        /// Reads the log of the launcher process that is running now. Null when the launcher isn't running or its log is
        /// older than the process (a log left over from an earlier session proves nothing).
        /// </summary>
        public static State ReadLive(string logPath, int maxBytes = 512 * 1024)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath)) return null;
                DateTime? started = null;
                foreach (var p in Process.GetProcessesByName("EpicGamesLauncher"))
                {
                    using (p)
                    {
                        try { var s = p.StartTime; if (!started.HasValue || s < started.Value) started = s; } catch { }
                    }
                }
                if (!started.HasValue) return null;
                if (File.GetLastWriteTime(logPath) < started.Value.AddSeconds(-2)) return null;
                return Parse(ReadTailLines(logPath, maxBytes));
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[LOG] Could not read the launcher log", ex);
                return null;
            }
        }

        private static IEnumerable<string> ReadTailLines(string path, int maxBytes)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var start = Math.Max(0, fs.Length - maxBytes);
                fs.Seek(start, SeekOrigin.Begin);
                using (var reader = new StreamReader(fs, Encoding.UTF8, true))
                {
                    var text = reader.ReadToEnd();
                    var lines = text.Split('\n');
                    // A tail read usually starts mid-line: drop that partial first line.
                    return start > 0 ? lines.Skip(1).ToList() : lines.ToList();
                }
            }
        }
    }
}
