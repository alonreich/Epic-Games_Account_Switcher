using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Epic_Games_Account_Switcher_Globals
{
    public static class EpicLauncherV2
    {
        public const string ProfileFolderName = "EGLv2_Data";

        public const string ProfileOwnerFileName = "owner.json";

        public static readonly string[] SessionItems = { "auth", "EBWebView" };

        private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        public static string DataRoot => Path.Combine(LocalAppData, "com.epicgames.eglv2");
        public static string AuthFolder => Path.Combine(DataRoot, "auth");
        public static string LogsFolder => Path.Combine(DataRoot, "logs");
        public static string DefaultExecutable => Path.Combine(LocalAppData, "Epic Games", "Launcher", "EpicGamesLauncher.exe");

        public static bool IsInstalled => File.Exists(DefaultExecutable) || Directory.Exists(DataRoot);

        public static bool IsNewLauncherExecutable(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return false;
            return exePath.IndexOf(@"\Portal\Binaries\", StringComparison.OrdinalIgnoreCase) < 0;
        }

        public static ProcessStartInfo CreateLaunchStartInfo(string executable)
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false };
            start.Environment.Remove("RUST_LOG");
            return start;
        }

        public static string FindExecutable()
        {
            try
            {
                if (File.Exists(DefaultExecutable)) return DefaultExecutable;
                foreach (var command in ReadProtocolCommands())
                {
                    var exe = ExtractExecutable(command);
                    if (exe != null && File.Exists(exe) && IsNewLauncherExecutable(exe)) return exe;
                }
            }
            catch (Exception ex) { Globals.WriteToLog("[LAUNCHER] Could not look up the new launcher's program", ex); }
            return null;
        }

        private static IEnumerable<string> ReadProtocolCommands()
        {
            var keys = new[]
            {
                new { Root = Registry.CurrentUser, Path = @"Software\Classes\com.epicgames.launcher\shell\open\command" },
                new { Root = Registry.ClassesRoot, Path = @"com.epicgames.launcher\shell\open\command" },
            };
            foreach (var k in keys)
            {
                string value = null;
                try { using (var key = k.Root.OpenSubKey(k.Path)) value = key?.GetValue(null) as string; } catch { }
                if (!string.IsNullOrWhiteSpace(value)) yield return value;
            }
        }

        public static string ExtractExecutable(string commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine)) return null;
            var m = Regex.Match(commandLine.Trim(), "^\"([^\"]+\\.exe)\"|^([^\"\\s]+\\.exe)", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }

        public sealed class AuthInfo
        {
            public bool HasSession { get; set; }
            public bool HasAccountInfo { get; set; }
            public bool TokensInCredentialManager { get; set; }
            public string Email { get; set; }
            public string DisplayName { get; set; }
            public DateTime? LastWrittenUtc { get; set; }
            public string Problem { get; set; }
        }

        public static AuthInfo ReadAuth(string authFolder)
        {
            if (string.IsNullOrWhiteSpace(authFolder)) return new AuthInfo { Problem = "no auth folder" };
            var file = Path.Combine(authFolder, "auth.json");
            if (!File.Exists(file)) return new AuthInfo { Problem = "auth.json is missing" };
            try { return ParseAuth(Globals.ReadAllText(file), File.GetLastWriteTimeUtc(file)); }
            catch (Exception ex) { return new AuthInfo { Problem = "auth.json is unreadable: " + ex.Message }; }
        }

        public static AuthInfo ReadLiveAuth()
        {
            var info = ReadAuth(AuthFolder);
            if (info.HasSession || !info.HasAccountInfo) return info;
            var creds = CredentialService.ListEpicCredentials();
            return WithCredentialStore(info, creds.Count > 0, creds.Count > 0 ? creds.Max(c => c.LastWrittenUtc) : (DateTime?)null);
        }

        public static AuthInfo WithCredentialStore(AuthInfo info, bool credentialPresent, DateTime? credentialWrittenUtc)
        {
            if (info == null || info.HasSession || !info.HasAccountInfo) return info;
            if (!credentialPresent) { info.Problem = "no tokens in auth.json and no Epic Games Launcher entry in Windows Credential Manager (signed out)"; return info; }
            info.HasSession = true;
            info.TokensInCredentialManager = true;
            info.Problem = null;
            if (credentialWrittenUtc.HasValue && (!info.LastWrittenUtc.HasValue || credentialWrittenUtc.Value > info.LastWrittenUtc.Value)) info.LastWrittenUtc = credentialWrittenUtc;
            return info;
        }

        public static AuthInfo ParseAuth(string json, DateTime? fileWriteUtc = null)
        {
            var info = new AuthInfo();
            if (string.IsNullOrWhiteSpace(json)) { info.Problem = "auth.json is empty"; return info; }
            JObject root;
            try { root = JsonConvert.DeserializeObject<JToken>(json) as JObject; }
            catch (Exception ex) { info.Problem = "auth.json is not valid JSON: " + ex.Message; return info; }
            if (root == null) { info.Problem = "auth.json is not an object"; return info; }

            var env = root["prod"] as JObject
                ?? root.Properties().Select(p => p.Value as JObject).FirstOrDefault(o => o != null && (o["encrypted_tokens"] != null || o["account_info"] != null));
            if (env == null) { info.Problem = "auth.json holds no sign-in"; return info; }

            var accountInfo = env["account_info"] as JObject;
            info.Email = Text(accountInfo?["email"]);
            info.DisplayName = Text(accountInfo?["display_name"]);
            info.HasAccountInfo = info.Email != null || info.DisplayName != null;

            var sealedTokens = Text((env["encrypted_tokens"] as JObject)?["data"]);
            var plainRefresh = Text(env["refresh_token"]);
            info.HasSession = !string.IsNullOrWhiteSpace(sealedTokens) || !string.IsNullOrWhiteSpace(plainRefresh);
            if (!info.HasSession) info.Problem = info.HasAccountInfo ? "auth.json holds no tokens (they may be in Windows Credential Manager)" : "auth.json holds no tokens (signed out)";

            var times = new[] { Millis(env["written_at_ms"]), Millis(env["issued_at_ms"]), Millis(accountInfo?["cached_at_ms"]), fileWriteUtc }.Where(t => t.HasValue).Select(t => t.Value).ToList();
            if (times.Count > 0) info.LastWrittenUtc = times.Max();
            return info;
        }

        private static string Text(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            var s = token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }

        private static DateTime? Millis(JToken token)
        {
            if (token == null) return null;
            long ms;
            if (token.Type == JTokenType.Integer) ms = token.Value<long>();
            else if (!long.TryParse(token.ToString(), out ms)) return null;
            if (ms < 1000000000000L) return null;
            try { return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime; } catch { return null; }
        }

        public static bool IsUsable(AuthInfo info, int maxAgeDays, DateTime utcNow, out string message)
        {
            if (info == null || !info.HasSession) { message = info?.Problem ?? "no sign-in"; return false; }
            var written = info.LastWrittenUtc ?? DateTime.MinValue;
            var freshUntil = written == DateTime.MinValue ? DateTime.MinValue : written.AddDays(Math.Max(1, maxAgeDays));
            if (freshUntil <= utcNow.AddMinutes(5))
            {
                message = "New launcher sign-in is stale. Last written " + (written == DateTime.MinValue ? "never" : written.ToString("o"));
                return false;
            }
            message = "New launcher sign-in is fresh until " + freshUntil.ToString("o");
            return true;
        }

        public sealed class ProfileOwnerInfo
        {
            public string AccountId { get; set; }
            public DateTime? SavedUtc { get; set; }
            public bool TokensInCredentialManager { get; set; }
            public DateTime? CredentialWrittenUtc { get; set; }
        }

        public static ProfileOwnerInfo ReadProfileOwnerInfo(string profileV2Folder)
        {
            try
            {
                var file = Path.Combine(profileV2Folder ?? "", ProfileOwnerFileName);
                if (!File.Exists(file)) return null;
                var o = JsonConvert.DeserializeObject<ProfileOwnerInfo>(File.ReadAllText(file));
                if (o != null && string.IsNullOrWhiteSpace(o.AccountId)) o.AccountId = null;
                return o;
            }
            catch { return null; }
        }

        public static string ReadProfileOwner(string profileV2Folder) => ReadProfileOwnerInfo(profileV2Folder)?.AccountId;

        public static void WriteProfileOwner(string profileV2Folder, string accountId, bool tokensInCredentialManager = false, DateTime? credentialWrittenUtc = null)
        {
            Directory.CreateDirectory(profileV2Folder);
            File.WriteAllText(Path.Combine(profileV2Folder, ProfileOwnerFileName), JsonConvert.SerializeObject(new ProfileOwnerInfo
            {
                AccountId = accountId,
                SavedUtc = DateTime.UtcNow,
                TokensInCredentialManager = tokensInCredentialManager,
                CredentialWrittenUtc = credentialWrittenUtc
            }));
        }

        public static List<string> LogFilesNewestFirst(string logsFolder = null)
        {
            try
            {
                var folder = logsFolder ?? LogsFolder;
                if (!Directory.Exists(folder)) return new List<string>();
                return Directory.GetFiles(folder, "EpicGamesLauncher*.log").OrderByDescending(File.GetLastWriteTimeUtc).ToList();
            }
            catch { return new List<string>(); }
        }

        public sealed class SessionRecord
        {
            public string AccountId { get; set; }
            public DateTime WrittenUtc { get; set; }
            public bool AwaitingSignIn { get; set; }
        }

        public static string SessionRecordPath => Path.Combine(Globals.UserDataFolder, "launcher-session.json");

        public static SessionRecord ReadSessionRecord()
        {
            try
            {
                if (!File.Exists(SessionRecordPath)) return null;
                return JsonConvert.DeserializeObject<SessionRecord>(File.ReadAllText(SessionRecordPath));
            }
            catch { return null; }
        }

        public static string ReadSessionRecordText()
        {
            try { return File.Exists(SessionRecordPath) ? File.ReadAllText(SessionRecordPath) : null; } catch { return null; }
        }

        public static void WriteSessionRecord(string accountId, bool awaitingSignIn)
        {
            WriteSessionRecordText(JsonConvert.SerializeObject(new SessionRecord { AccountId = accountId, WrittenUtc = DateTime.UtcNow, AwaitingSignIn = awaitingSignIn }, Formatting.Indented));
        }

        public static void WriteSessionRecordText(string text)
        {
            try
            {
                if (text == null) { if (File.Exists(SessionRecordPath)) File.Delete(SessionRecordPath); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(SessionRecordPath));
                var tmp = SessionRecordPath + ".tmp";
                File.WriteAllText(tmp, text);
                if (File.Exists(SessionRecordPath)) File.Replace(tmp, SessionRecordPath, null, true);
                else File.Move(tmp, SessionRecordPath);
            }
            catch (Exception ex) { Globals.WriteToLog("[SESSION] Could not write the launcher session record", ex); }
        }

        public sealed class OwnerAnswer
        {
            public bool Known { get; set; }
            public string AccountId { get; set; }
            public string Source { get; set; }
        }

        public static OwnerAnswer ResolveSessionOwner(bool hasSession, SessionRecord record, LauncherLog.State lastLog, DateTime? lastLogWriteUtc)
        {
            var logSpeaks = lastLog != null && lastLogWriteUtc.HasValue
                && (lastLog.AccountId != null || lastLog.LoggedIn == false)
                && (record == null || lastLogWriteUtc.Value > record.WrittenUtc);
            if (logSpeaks)
            {
                if (lastLog.LoggedIn == false || !hasSession) return new OwnerAnswer { Known = true, Source = "launcher log: signed out" };
                return new OwnerAnswer { Known = true, AccountId = lastLog.AccountId, Source = "launcher log" };
            }
            if (record != null)
            {
                if (record.AwaitingSignIn && !hasSession)
                    return new OwnerAnswer { Known = true, AccountId = record.AccountId, Source = "switcher record (waiting for sign-in)" };
                if (!hasSession) return new OwnerAnswer { Known = true, Source = "no sign-in in the auth folder" };
                return new OwnerAnswer { Known = true, AccountId = record.AccountId, Source = "switcher record" };
            }
            if (!hasSession) return new OwnerAnswer { Known = true, Source = "no sign-in in the auth folder" };
            return new OwnerAnswer { Known = false, Source = "unknown" };
        }
    }
}
