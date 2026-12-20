using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_Globals
{
    public static class LauncherLog
    {
        public sealed class State
        {
            public string AccountId { get; set; }
            public string ShortAccountId { get; set; }
            public bool? LoggedIn { get; set; }
            public bool IsNewLauncherLog { get; set; }
            public bool HasIdentity => !string.IsNullOrEmpty(AccountId) || !string.IsNullOrEmpty(ShortAccountId);
            public bool IsSignedIn => HasIdentity && LoggedIn == true;

            public bool Names(string fullAccountId)
            {
                if (string.IsNullOrWhiteSpace(fullAccountId)) return false;
                if (!string.IsNullOrEmpty(AccountId)) return string.Equals(AccountId, fullAccountId.Trim(), StringComparison.OrdinalIgnoreCase);
                return Matches(fullAccountId, ShortAccountId);
            }

            internal State Clone() => (State)MemberwiseClone();
        }

        private static readonly Regex AccountIdPattern = new Regex(@"(?:EpicAccountId|LocalUserId|FirstUserId)=\[?([0-9a-fA-F]{3}\.\.\.[0-9a-fA-F]{3})\]?", RegexOptions.Compiled);
        private static readonly Regex StatusPattern = new Regex(@"\[EOS SDK: (LoggedIn|NotLoggedIn|LoggedOut)\]", RegexOptions.Compiled);

        private static readonly Regex CategoryPattern = new Regex(@"\bcategory=([A-Za-z][\w\.]*)", RegexOptions.Compiled);
        private static readonly Regex FullIdPattern = new Regex(@"(?:\baccount_id=|""accountId"":"")([0-9a-fA-F]{32})(?![0-9a-fA-F])", RegexOptions.Compiled);

        private static readonly HashSet<string> SignedInCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "Auth.Restore.Succeeded", "Auth.SignInTokensReceived", "Auth.Authenticated", "EosClient.AuthListener.LoggedInReceived"
        };

        private static readonly HashSet<string> SignedOutCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "Auth.Restore.NoToken", "Auth.Restore.CredentialRejected", "Auth.Restore.AccountRejected", "Auth.SignedOut",
            "Auth.Unauthenticated", "Auth.SignOut.StageStarted"
        };

        public static State Parse(IEnumerable<string> lines)
        {
            var state = new State();
            ParseInto(state, lines);
            return state;
        }

        private static void ParseInto(State state, IEnumerable<string> lines)
        {
            if (lines == null) return;
            foreach (var line in lines)
            {
                if (string.IsNullOrEmpty(line)) continue;

                var category = CategoryPattern.Match(line);
                if (category.Success)
                {
                    if (line.IndexOf("eglv2", StringComparison.Ordinal) >= 0) state.IsNewLauncherLog = true;
                    var name = category.Groups[1].Value;
                    if (SignedInCategories.Contains(name))
                    {
                        var full = FullIdPattern.Match(line);
                        if (full.Success)
                        {
                            state.AccountId = full.Groups[1].Value.ToLowerInvariant();
                            state.ShortAccountId = Shorten(state.AccountId);
                            state.LoggedIn = true;
                        }
                        continue;
                    }
                    if (SignedOutCategories.Contains(name)
                        || (name == "Auth.InitialStatePolled" && line.IndexOf("status=\"unauthenticated\"", StringComparison.Ordinal) >= 0))
                    {
                        state.LoggedIn = false;
                        continue;
                    }
                    if (state.IsNewLauncherLog) continue;
                }

                var status = StatusPattern.Match(line);
                if (status.Success) state.LoggedIn = status.Groups[1].Value == "LoggedIn";
                var id = AccountIdPattern.Match(line);
                if (id.Success)
                {
                    var shortId = id.Groups[1].Value.ToLowerInvariant();
                    if (!string.Equals(shortId, state.ShortAccountId, StringComparison.Ordinal)) state.AccountId = null;
                    state.ShortAccountId = shortId;
                }
            }
        }

        private static string Shorten(string fullId) => fullId.Length < 6 ? fullId : fullId.Substring(0, 3) + "..." + fullId.Substring(fullId.Length - 3);

        public static bool Matches(string fullAccountId, string shortAccountId)
        {
            if (string.IsNullOrWhiteSpace(fullAccountId) || string.IsNullOrWhiteSpace(shortAccountId)) return false;
            var parts = shortAccountId.Split(new[] { "..." }, StringSplitOptions.None);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0) return false;
            var id = fullAccountId.Trim();
            if (id.Length < parts[0].Length + parts[1].Length) return false;
            return id.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase) && id.EndsWith(parts[1], StringComparison.OrdinalIgnoreCase);
        }

        public static string ResolveAccountId(string shortAccountId, IEnumerable<string> knownAccountIds, string preferredId = null)
        {
            if (string.IsNullOrWhiteSpace(shortAccountId)) return null;
            if (Matches(preferredId, shortAccountId)) return preferredId;
            var matches = (knownAccountIds ?? Enumerable.Empty<string>()).Where(id => Matches(id, shortAccountId)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        public static string OldLauncherLogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EpicGamesLauncher", "Saved", "Logs", "EpicGamesLauncher.log");

        public static State ReadLive()
        {
            try
            {
                DateTime? started = null;
                foreach (var p in Process.GetProcessesByName("EpicGamesLauncher"))
                {
                    using (p)
                    {
                        try { var s = p.StartTime; if (!started.HasValue || s < started.Value) started = s; } catch { }
                    }
                }
                if (!started.HasValue) return null;

                var candidates = EpicLauncherV2.LogFilesNewestFirst().Take(1).ToList();
                if (File.Exists(OldLauncherLogPath)) candidates.Add(OldLauncherLogPath);
                var live = candidates
                    .Select(path => new { path, written = SafeLastWrite(path) })
                    .Where(c => c.written >= started.Value.AddSeconds(-2))
                    .OrderByDescending(c => c.written)
                    .FirstOrDefault();
                return live == null ? null : ReadFile(live.path);
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[LOG] Could not read the launcher log", ex);
                return null;
            }
        }

        public static State ReadNewestNewLauncherLog(out DateTime? writtenUtc)
        {
            writtenUtc = null;
            try
            {
                var newest = EpicLauncherV2.LogFilesNewestFirst().FirstOrDefault();
                if (newest == null) return null;
                writtenUtc = File.GetLastWriteTimeUtc(newest);
                return ReadFile(newest);
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[LOG] Could not read the newest launcher log", ex);
                return null;
            }
        }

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
                return ReadFile(logPath);
            }
            catch (Exception ex)
            {
                Globals.WriteToLog("[LOG] Could not read the launcher log", ex);
                return null;
            }
        }

        private static DateTime SafeLastWrite(string path)
        {
            try { return File.GetLastWriteTime(path); } catch { return DateTime.MinValue; }
        }

        private sealed class Cursor
        {
            public long Offset;
            public DateTime CreatedUtc;
            public State State = new State();
        }

        private static readonly object CursorLock = new object();
        private static readonly Dictionary<string, Cursor> Cursors = new Dictionary<string, Cursor>(StringComparer.OrdinalIgnoreCase);

        public static State ReadFile(string path)
        {
            lock (CursorLock)
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                Cursor cursor;
                if (!Cursors.TryGetValue(path, out cursor) || info.Length < cursor.Offset || info.CreationTimeUtc != cursor.CreatedUtc)
                {
                    cursor = new Cursor { CreatedUtc = info.CreationTimeUtc };
                    Cursors[path] = cursor;
                    if (Cursors.Count > 16) foreach (var stale in Cursors.Keys.Where(k => !string.Equals(k, path, StringComparison.OrdinalIgnoreCase)).ToList()) Cursors.Remove(stale);
                }

                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > cursor.Offset)
                    {
                        fs.Seek(cursor.Offset, SeekOrigin.Begin);
                        var buffer = new byte[fs.Length - cursor.Offset];
                        var read = 0;
                        while (read < buffer.Length)
                        {
                            var n = fs.Read(buffer, read, buffer.Length - read);
                            if (n <= 0) break;
                            read += n;
                        }
                        var end = Array.LastIndexOf(buffer, (byte)'\n', Math.Max(0, read - 1));
                        if (read > 0 && end >= 0)
                        {
                            var text = Encoding.UTF8.GetString(buffer, 0, end + 1);
                            ParseInto(cursor.State, text.Split('\n').Select(l => l.TrimEnd('\r')));
                            cursor.Offset += end + 1;
                        }
                    }
                }
                return cursor.State.Clone();
            }
        }
    }
}
