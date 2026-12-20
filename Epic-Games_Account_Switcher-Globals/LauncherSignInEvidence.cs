using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Epic_Games_Account_Switcher_Globals
{
    public sealed class LauncherSignInEvidence
    {
        public static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(1500);

        private static readonly Regex TimePattern = new Regex(@"^﻿?(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z)", RegexOptions.Compiled);
        private static readonly Regex CategoryPattern = new Regex(@"\bcategory=([A-Za-z][\w\.]*)", RegexOptions.Compiled);
        private static readonly Regex PortPattern = new Regex(@"\bcategory=Auth\.Sisu\.AwaitingCallback\b.*\bport=(\d{1,5})\b", RegexOptions.Compiled);
        private static readonly Regex AccountPattern = new Regex(@"(?:\baccount_id=|""accountId"":"")([0-9a-fA-F]{32})(?![0-9a-fA-F])", RegexOptions.Compiled);

        public DateTime? RefusedUtc { get; private set; }
        public string RefusedReason { get; private set; }
        public DateTime? SignInPageShownUtc { get; private set; }
        public DateTime? BrowserRequestedUtc { get; private set; }
        public int? CallbackPort { get; private set; }
        public string SignedInAccountId { get; private set; }
        public DateTime? SignedInUtc { get; private set; }
        public bool SignedInWithNewTokens { get; private set; }

        public bool RequiresSignIn(DateTime utcNow)
        {
            return SignedInAccountId == null
                && RefusedUtc.HasValue
                && SignInPageShownUtc.HasValue
                && SignInPageShownUtc.Value >= RefusedUtc.Value
                && utcNow - SignInPageShownUtc.Value >= SettleTime;
        }

        public void Add(string line, DateTime sinceUtc)
        {
            if (string.IsNullOrEmpty(line)) return;
            var category = CategoryPattern.Match(line);
            if (!category.Success) return;
            var stamp = TimePattern.Match(line);
            if (!stamp.Success || !DateTime.TryParse(stamp.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) return;
            if (at < sinceUtc) return;

            switch (category.Groups[1].Value)
            {
                case "Auth.Restore.NoToken":
                case "Auth.Restore.CredentialRejected":
                case "Auth.Restore.AccountRejected":
                    RefusedUtc = at;
                    RefusedReason = category.Groups[1].Value;
                    ClearSignIn();
                    break;
                case "Auth.SignedOut":
                    ClearSignIn();
                    break;
                case "Auth.SignInSurfaceShown":
                    SignInPageShownUtc = at;
                    break;
                case "Auth.BrowserSignInRequested":
                    BrowserRequestedUtc = at;
                    CallbackPort = null;
                    break;
                case "Auth.Sisu.AwaitingCallback":
                    var port = PortPattern.Match(line);
                    CallbackPort = port.Success && int.TryParse(port.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 && number <= 65535 ? number : (int?)null;
                    break;
                case "Auth.Sisu.TimedOut":
                case "Auth.Sisu.BrowserOpenFailed":
                    CallbackPort = null;
                    break;
                case "Auth.Restore.Succeeded":
                case "Auth.SignInTokensReceived":
                case "Auth.Authenticated":
                case "EosClient.AuthListener.LoggedInReceived":
                    var account = AccountPattern.Match(line);
                    if (!account.Success) break;
                    SignedInAccountId = account.Groups[1].Value.ToLowerInvariant();
                    SignedInUtc = at;
                    if (category.Groups[1].Value == "Auth.SignInTokensReceived") SignedInWithNewTokens = true;
                    CallbackPort = null;
                    break;
            }
        }

        private void ClearSignIn()
        {
            SignedInAccountId = null;
            SignedInUtc = null;
            SignedInWithNewTokens = false;
        }

        public static LauncherSignInEvidence Parse(IEnumerable<string> lines, DateTime sinceUtc)
        {
            var evidence = new LauncherSignInEvidence();
            foreach (var line in lines ?? Enumerable.Empty<string>()) evidence.Add(line, sinceUtc);
            return evidence;
        }
    }

    public interface ILauncherRun
    {
        bool IsRunning { get; }
        LauncherSignInEvidence ReadEvidence();
        bool HasFreshSession();
    }

    public sealed class LauncherRun : ILauncherRun
    {
        private readonly DateTime _sinceUtc;
        private readonly string _logsFolder;
        private string _path;
        private long _offset;
        private LauncherSignInEvidence _evidence = new LauncherSignInEvidence();

        public LauncherRun(DateTime sinceUtc, string logsFolder = null)
        {
            _sinceUtc = sinceUtc;
            _logsFolder = logsFolder;
        }

        public bool IsRunning => Globals.IsProcessRunning("EpicGamesLauncher");

        public bool HasFreshSession()
        {
            var info = EpicLauncherV2.ReadLiveAuth();
            return info.HasSession && info.LastWrittenUtc.HasValue && info.LastWrittenUtc.Value >= _sinceUtc;
        }

        public LauncherSignInEvidence ReadEvidence()
        {
            try
            {
                var newest = EpicLauncherV2.LogFilesNewestFirst(_logsFolder).FirstOrDefault(f => File.GetCreationTimeUtc(f) >= _sinceUtc);
                if (newest == null) return _evidence;
                if (!string.Equals(newest, _path, StringComparison.OrdinalIgnoreCase))
                {
                    _path = newest;
                    _offset = 0;
                    _evidence = new LauncherSignInEvidence();
                }
                using (var stream = new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length <= _offset) return _evidence;
                    stream.Seek(_offset, SeekOrigin.Begin);
                    var buffer = new byte[stream.Length - _offset];
                    var read = 0;
                    while (read < buffer.Length)
                    {
                        var n = stream.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read == 0) return _evidence;
                    var end = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
                    if (end < 0) return _evidence;
                    foreach (var line in Encoding.UTF8.GetString(buffer, 0, end + 1).Split('\n')) _evidence.Add(line.TrimEnd('\r'), _sinceUtc);
                    _offset += end + 1;
                }
            }
            catch (Exception ex) { Globals.WriteToLog("[RECOVERY] Could not read the launcher's sign-in events", ex); }
            return _evidence;
        }
    }
}
