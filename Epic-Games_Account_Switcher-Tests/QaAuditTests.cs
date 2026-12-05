using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// QA audit 2026-12-05. Its own numbering (QA #1-#7), separate from the 2026-12-04 audit in QaRegressionTests.
    /// Each defect (all fixed) has a regression test that guards its fix. Plus coverage for workflows without tests
    /// (start-up cleanup of an intact profile, rejected update download).
    /// Everything runs in disposable temp folders with invented ids: no real Epic data, registry writes or process kills.
    /// The update tests talk only to a socket on 127.0.0.1 that the test itself opens (no external network).
    /// </summary>
    [TestClass]
    public class QaAuditTests
    {
        private const string ProfileId = "0123456789abcdef0123456789abcdef";
        private static string _root;
        private string _user;

        [ClassInitialize]
        public static void ClassInitialize(TestContext context)
        {
            _root = Path.Combine(Path.GetTempPath(), "egas_qa2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [ClassCleanup]
        public static void ClassCleanup()
        {
            Globals.UserDataFolderOverride = null;
            Globals.LogFolderOverride = null;
            TryDeleteDirectory(_root);
        }

        [TestInitialize]
        public void TestInitialize()
        {
            // Set per test: other test classes also point the shared static at their own temp folder.
            _user = Path.Combine(_root, "user_" + Short());
            Globals.UserDataFolderOverride = _user;
            Globals.LogFolderOverride = Path.Combine(_root, "logs");
            Directory.CreateDirectory(_user);
            AccountService.TakeAccountsLoadProblem(); // clear state left by earlier tests
        }

        private string Eg => Path.Combine(_user, "EG");

        // ------------------------------------------------------------ QA #1 account list overwritten with old data

        /// <summary>
        /// QA #1: the window keeps the list it loaded and saves that whole list on every edit, reorder or undo. A switch made
        /// meanwhile (by the add-on in its own process, or one that failed after refreshing the current account's saved
        /// sign-in) saved newer data for another account; the window's next save puts the old data back.
        /// </summary>
        [TestMethod]
        public void StaleWindowListNeverOverwritesNewerAccountData()
        {
            AccountService.SaveAccounts(new List<Account>
            {
                new Account("acc1", "Main") { RememberMeData = "sign-in before the switch" },
                new Account("acc2", "Alt")
            });
            var window = AccountService.GetAccounts();      // MainViewModel.LoadAccountsAsync

            var switcher = AccountService.GetAccounts();    // AccountService.SwitchToAccount (add-on process)
            switcher[0].RememberMeData = "sign-in refreshed by the switch";
            AccountService.SaveAccounts(switcher);          // RefreshSnapshotOfCurrentSavedAccount / end of the switch

            window[1].Name = "Alt renamed";                 // MainViewModel.EditAccount saves the whole in-memory list
            AccountService.SaveAccounts(window.ToList());

            var final = AccountService.GetAccounts();
            Assert.AreEqual("Alt renamed", final.Single(a => a.Id == "acc2").Name, "precondition: the rename is saved");
            Assert.AreEqual("sign-in refreshed by the switch", final.Single(a => a.Id == "acc1").RememberMeData,
                "Renaming 'Alt' put back the sign-in data 'Main' had before the switch: the data the switch saved is lost.");
        }

        // ------------------------------------------------------------ QA #2 incomplete copies reported as success

        /// <summary>QA #2: a file that cannot be read (held open by Epic, an antivirus scan, a backup tool) is skipped silently and the copy still reports success.</summary>
        [TestMethod]
        public void FolderCopyReportsFailureWhenAFileIsSkipped()
        {
            var source = MakeTree("copy_src");
            var target = Path.Combine(_root, "copy_dst_" + Short());
            bool ok;
            using (HoldOpen(Path.Combine(source, "Config", "locked.ini")))
                ok = Globals.CopyFilesRecursive(source, target, true, (Func<string, bool>)null);

            Assert.IsTrue(File.Exists(Path.Combine(target, "Config", "ok.ini")), "precondition: readable files are copied");
            var copied = File.Exists(Path.Combine(target, "Config", "locked.ini"));
            Assert.IsTrue(copied || !ok, "CopyFilesRecursive returned true (success) although Config\\locked.ini was not copied.");
        }

        /// <summary>QA #2: saving, refreshing and switching copy profile folders with CopyDirectoryStrictAsync, which only throws when the copy reports failure, so a profile is saved incomplete without an error.</summary>
        [TestMethod]
        public void StrictProfileCopyThrowsWhenAFileIsSkipped()
        {
            var source = MakeTree("strict_src");
            var target = Path.Combine(_root, "strict_dst_" + Short());
            var strictCopy = typeof(AccountService).GetMethod("CopyDirectoryStrictAsync", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(strictCopy, "AccountService.CopyDirectoryStrictAsync not found");

            Exception error = null;
            using (HoldOpen(Path.Combine(source, "Config", "locked.ini")))
            {
                try { ((Task)strictCopy.Invoke(null, new object[] { source, target, CancellationToken.None })).GetAwaiter().GetResult(); }
                catch (Exception ex) { error = ex; }
            }

            var copied = File.Exists(Path.Combine(target, "Config", "locked.ini"));
            Assert.IsTrue(copied || error is IOException,
                "CopyDirectoryStrictAsync finished without an error although Config\\locked.ini was not copied: the saved profile is incomplete and nobody is told.");
        }

        // ------------------------------------------------------------ QA #3 start-up cleanup deletes the only copy of a profile

        /// <summary>
        /// QA #3: every switch refreshes the current account's saved profile by moving EG\&lt;id&gt; to EG\&lt;id&gt;_rollback_xxxxxxxx
        /// and the new copy into its place (ReplacePathWithRollbackAsync). If the app stops between the two moves (crash,
        /// power loss, killed), the next start-up cleanup deletes the rollback folder, the only copy left. A renamed folder
        /// keeps its old creation time, so the "older than 1 hour" guard does not protect it.
        /// </summary>
        [TestMethod]
        public void StartupCleanupNeverDeletesTheOnlyCopyOfAProfile()
        {
            AccountService.SaveAccounts(new List<Account> { new Account(ProfileId, "Main") });
            var aside = Path.Combine(Eg, ProfileId + "_rollback_1a2b3c4d");
            Directory.CreateDirectory(Path.Combine(aside, "Config"));
            File.WriteAllText(Path.Combine(aside, "Config", "GameUserSettings.ini"), "[saved sign-in]");
            AgeFolder(aside, TimeSpan.FromDays(30)); // the profile was made a month ago; the rename keeps that time

            AccountService.CleanOrphanedTempFolders(); // App.OnStartup on the next launch

            var profileFile = Path.Combine(Eg, ProfileId, "Config", "GameUserSettings.ini");
            Assert.IsTrue(File.Exists(profileFile) || File.Exists(Path.Combine(aside, "Config", "GameUserSettings.ini")),
                "Start-up cleanup deleted EG\\" + ProfileId + "_rollback_1a2b3c4d although EG\\" + ProfileId + " is missing: the saved profile of 'Main' is gone.");
            Assert.IsTrue(File.Exists(profileFile), "The interrupted profile refresh is undone: the saved profile is back in EG\\" + ProfileId + ".");
        }

        /// <summary>Coverage (guards the QA #3 fix): a rollback leftover next to an intact profile is still cleaned up.</summary>
        [TestMethod]
        public void StartupCleanup_RemovesARollbackLeftoverWhenTheProfileIsIntact()
        {
            AccountService.SaveAccounts(new List<Account> { new Account(ProfileId, "Main") });
            var profile = Path.Combine(Eg, ProfileId);
            Directory.CreateDirectory(Path.Combine(profile, "Config"));
            File.WriteAllText(Path.Combine(profile, "Config", "GameUserSettings.ini"), "[current]");
            var leftover = Path.Combine(Eg, ProfileId + "_rollback_1a2b3c4d");
            Directory.CreateDirectory(leftover);
            File.WriteAllText(Path.Combine(leftover, "old.ini"), "[old]");
            AgeFolder(leftover, TimeSpan.FromDays(30));
            AgeFolder(profile, TimeSpan.FromDays(30));

            AccountService.CleanOrphanedTempFolders();

            Assert.IsFalse(Directory.Exists(leftover), "An old rollback copy next to an intact profile is removed.");
            Assert.AreEqual("[current]", File.ReadAllText(Path.Combine(profile, "Config", "GameUserSettings.ini")), "The profile itself is untouched.");
        }

        // ------------------------------------------------------------ QA #4 switcher acts while the add-on automates

        /// <summary>
        /// QA #4: while the add-on holds ExternalAutomation it switches accounts and restarts Epic in its own process, and the
        /// switcher must not start its own Epic changes (docs\GAME_SYNC_FLOW.md: "no own switches"). Only the switch button
        /// checks it; add account / sign in to another, update sign-in, delete and restore change the same Epic files and
        /// accounts.json without checking. Source check: the Client is not referenced by the test project.
        /// </summary>
        [TestMethod]
        public void EveryAccountChangingActionWaitsForTheAddOnsAutomation()
        {
            var vm = string.Join("\n", Directory.EnumerateFiles(Repo.Client, "MainViewModel*.cs").Select(Repo.Read));
            StringAssert.Contains(MethodBody(vm, "SwitchToAccountCore"), "ExternalAutomation.IsRunning", "precondition: the switch button checks it");

            var unguarded = new[] { "StartCapture", "StartFastLogin", "RecaptureAccount", "DeleteAccount", "PerformRestore" }
                .Where(name => !ChecksAutomation(vm, name))
                .ToList();
            Assert.AreEqual(0, unguarded.Count,
                "These MainViewModel actions change Epic's sign-in files or accounts.json without checking ExternalAutomation.IsRunning: " + string.Join(", ", unguarded));
        }

        // ------------------------------------------------------------ QA #5 restore overwrites uploaded photos

        /// <summary>
        /// QA #5: restoring a backup copies its avatars over the user's own uploaded photos of the same file name (uploads
        /// are named "Photo.jpg", "Photo_2.jpg", ... on every PC). It happens before the account swap, so a restore that is
        /// cancelled or fails later has already replaced the photos.
        /// </summary>
        [TestMethod]
        public void RestoreNeverOverwritesAnUploadedPhotoWithTheSameName()
        {
            var mine = Encoding.ASCII.GetBytes("MY OWN PHOTO");
            var theirs = Encoding.ASCII.GetBytes("PHOTO FROM THE BACKUP");
            var myPhoto = SkinLibrary.SaveCustom(mine, "Photo"); // Skin_Icons\Custom\Photo.jpg
            var name = Path.GetFileName(myPhoto);
            AccountService.SaveAccounts(new List<Account> { new Account("acc1", "Main") { ProfileImagePath = myPhoto } });

            var backup = Path.Combine(_root, "photos_" + Short() + ".zip");
            using (var archive = ZipFile.Open(backup, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(archive.CreateEntry("accounts.json").Open()))
                    writer.Write(JsonConvert.SerializeObject(new List<Account> { new Account("acc9", "From backup") { ProfileImagePath = @"Skin_Icons\Custom\" + name } }));
                using (var photo = archive.CreateEntry("Skin_Icons/Custom/" + name).Open())
                    photo.Write(theirs, 0, theirs.Length);
            }

            AccountService.RestoreAccounts(backup, CancellationToken.None);

            var restored = AccountService.GetAccounts().Single();
            Assert.AreEqual("acc9", restored.Id, "precondition: the backup was restored");
            CollectionAssert.AreEqual(theirs, File.ReadAllBytes(restored.ProfileImagePath), "precondition: the restored account shows the backup's photo");
            var library = Directory.GetFiles(SkinLibrary.UserFolder, "*", SearchOption.AllDirectories);
            Assert.IsTrue(library.Any(f => File.ReadAllBytes(f).SequenceEqual(mine)),
                "Restoring the backup replaced the user's own uploaded photo Skin_Icons\\Custom\\" + name + " with the backup's photo of the same name.");
        }

        // ------------------------------------------------------------ QA #6 switch closes other games' processes

        /// <summary>
        /// QA #6: closing Epic before a switch also kills every CrashReportClient.exe and UnrealCEFSubProcess.exe by name
        /// (taskkill /IM, Stop-Process -Name). Any Unreal Engine game uses these names; project_structure.txt principle 3
        /// says Epic processes are identified by install path. Source check only: running it would close real processes.
        /// </summary>
        [TestMethod]
        public void SwitchClosesOnlyEpicsOwnProcesses()
        {
            var lines = File.ReadAllLines(Path.Combine(Repo.Globals, "AccountService.Switch.cs"));
            var byName = lines.Select((text, i) => new { text, line = i + 1 })
                .Where(l => Regex.IsMatch(l.text, @"\b(CrashReportClient|UnrealCEFSubProcess)\b"))
                .Select(l => "AccountService.Switch.cs:" + l.line)
                .ToList();
            Assert.AreEqual(0, byName.Count,
                "Processes of every Unreal Engine game (CrashReportClient, UnrealCEFSubProcess) are closed by name, whatever program they belong to: " + string.Join(", ", byName));
        }

        // ------------------------------------------------------------ QA #7 update cancel ignored

        /// <summary>QA #7: Cancel during an update download is ignored while the checksum file is fetched: that request does not get the cancellation token and only gives up after the 10-minute HTTP timeout.</summary>
        [TestMethod]
        public void UpdateDownloadStopsPromptlyWhenCancelledWhileFetchingTheChecksum()
        {
            using (var server = new LoopbackHttp(path => null)) // accepts the request and never answers (stalled connection)
            using (var cts = new CancellationTokenSource())
            {
                var info = new UpdateInfo { Version = "99.0.0", InstallerUrl = server.Url("/installer.exe"), ChecksumUrl = server.Url("/installer.exe.sha256"), InstallerSize = 1 };
                var download = UpdateService.DownloadAndVerifyAsync(info, null, cts.Token);
                Thread.Sleep(1000);
                cts.Cancel(); // MainViewModel.Updates: CancelUpdateDownloadCommand
                var stopped = Task.WhenAny(download, Task.Delay(10000)).GetAwaiter().GetResult() == download;
                server.Dispose(); // ends the stalled request so nothing keeps running after the test
                try { download.Wait(15000); } catch { }

                Assert.IsTrue(stopped, "The update download was still waiting for the checksum 10 seconds after Cancel.");
                Assert.IsTrue(download.IsCanceled || download.Exception?.GetBaseException() is OperationCanceledException,
                    "A cancelled download ends as cancelled, not as an error: " + download.Exception?.GetBaseException().Message);
            }
        }

        /// <summary>Coverage: a downloaded installer that does not match the published checksum is rejected and nothing is left to install.</summary>
        [TestMethod]
        public void UpdateDownload_ChecksumMismatchIsRejectedAndNothingIsKept()
        {
            var installer = Encoding.ASCII.GetBytes("not the published installer");
            var published = Encoding.ASCII.GetBytes(new string('0', 64) + "  " + UpdateService.InstallerAssetName + "\n");
            using (var server = new LoopbackHttp(path => path.EndsWith(".sha256", StringComparison.Ordinal) ? published : installer))
            {
                var info = new UpdateInfo { Version = "99.0.1", InstallerUrl = server.Url("/installer.exe"), ChecksumUrl = server.Url("/installer.exe.sha256"), InstallerSize = installer.Length };
                Exception error = null;
                try { UpdateService.DownloadAndVerifyAsync(info, null, CancellationToken.None).Wait(30000); }
                catch (AggregateException ex) { error = ex.GetBaseException(); }

                Assert.IsInstanceOfType(error, typeof(UpdateService.UpdateProblemException), "A checksum mismatch is refused: " + error);
                StringAssert.Contains(error.Message, "checksum");
                var folder = Path.Combine(UpdateService.UpdatesFolder, info.Version);
                var left = Directory.Exists(folder) ? Directory.GetFiles(folder) : new string[0];
                Assert.AreEqual(0, left.Length, "No partial or unverified installer is left behind: " + string.Join(", ", left.Select(Path.GetFileName)));
            }
        }

        // ------------------------------------------------------------ helpers

        private static string Short() => Guid.NewGuid().ToString("N").Substring(0, 8);

        /// <summary>A small profile-like tree: Config\ok.ini and Config\locked.ini.</summary>
        private static string MakeTree(string prefix)
        {
            var root = Path.Combine(_root, prefix + "_" + Short());
            Directory.CreateDirectory(Path.Combine(root, "Config"));
            File.WriteAllText(Path.Combine(root, "Config", "ok.ini"), "[ok]");
            File.WriteAllText(Path.Combine(root, "Config", "locked.ini"), "[must be copied]");
            return root;
        }

        /// <summary>Holds a file open without sharing, like a process that has it open for writing.</summary>
        private static FileStream HoldOpen(string path) => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        private static void AgeFolder(string path, TimeSpan age)
        {
            var then = DateTime.UtcNow - age;
            Directory.SetCreationTimeUtc(path, then);
            Directory.SetLastWriteTimeUtc(path, then);
        }

        /// <summary>The source text of a method's body (from its first "{" to the matching "}"), or null.</summary>
        private static string MethodBody(string source, string method)
        {
            var m = Regex.Match(source, @"\b(private|public|internal|protected)\b[^\r\n;=]*?\b" + Regex.Escape(method) + @"\s*\(");
            if (!m.Success) return null;
            var open = source.IndexOf('{', m.Index + m.Length);
            if (open < 0) return null;
            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
            }
            return null;
        }

        /// <summary>True when the method, or a helper it calls directly, checks ExternalAutomation.IsRunning.</summary>
        private static bool ChecksAutomation(string source, string method)
        {
            var body = MethodBody(source, method);
            Assert.IsNotNull(body, "MainViewModel." + method + " not found");
            if (body.Contains("ExternalAutomation.IsRunning")) return true;
            return Regex.Matches(body, @"\b([A-Z]\w*)\s*\(").Cast<Match>()
                .Select(m => m.Groups[1].Value)
                .Where(n => n != method)
                .Distinct()
                .Select(n => MethodBody(source, n))
                .Any(b => b != null && b.Contains("ExternalAutomation.IsRunning"));
        }

        private static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
            try
            {
                foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                Directory.Delete(path, true);
            }
            catch { }
        }

        /// <summary>
        /// Minimal HTTP/1.1 responder bound to 127.0.0.1 only (no external network). respond(path) returns the body, or
        /// null to accept the request and never answer.
        /// </summary>
        private sealed class LoopbackHttp : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Func<string, byte[]> _respond;
            private readonly List<TcpClient> _clients = new List<TcpClient>();
            private int _disposed;

            public LoopbackHttp(Func<string, byte[]> respond)
            {
                _respond = respond;
                _listener.Start();
                Task.Run(AcceptLoop);
            }

            public string Url(string path) => "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port + path;

            private async Task AcceptLoop()
            {
                while (Volatile.Read(ref _disposed) == 0)
                {
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                    catch { return; }
                    lock (_clients) _clients.Add(client);
                    _ = Task.Run(() => Serve(client));
                }
            }

            private void Serve(TcpClient client)
            {
                try
                {
                    var stream = client.GetStream();
                    var request = new StringBuilder();
                    var one = new byte[1];
                    while (stream.Read(one, 0, 1) == 1)
                    {
                        request.Append((char)one[0]);
                        if (request.Length >= 4 && request.ToString(request.Length - 4, 4) == "\r\n\r\n") break;
                    }
                    var path = request.ToString().Split(' ').ElementAtOrDefault(1) ?? "/";
                    var body = _respond(path);
                    if (body == null) return; // stall: the connection stays open until Dispose
                    var head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                    stream.Write(head, 0, head.Length);
                    stream.Write(body, 0, body.Length);
                    stream.Flush();
                    client.Client.Shutdown(SocketShutdown.Send);
                }
                catch { }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
                try { _listener.Stop(); } catch { }
                lock (_clients)
                    foreach (var c in _clients) try { c.Close(); } catch { }
            }
        }
    }
}
