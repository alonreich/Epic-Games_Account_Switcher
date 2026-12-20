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
            _user = Path.Combine(_root, "user_" + Short());
            Globals.UserDataFolderOverride = _user;
            Globals.LogFolderOverride = Path.Combine(_root, "logs");
            Directory.CreateDirectory(_user);
            AccountService.TakeAccountsLoadProblem();
        }

        private string Eg => Path.Combine(_user, "EG");


        [TestMethod]
        public void StaleWindowListNeverOverwritesNewerAccountData()
        {
            AccountService.SaveAccounts(new List<Account>
            {
                new Account("acc1", "Main") { RememberMeData = "sign-in before the switch" },
                new Account("acc2", "Alt")
            });
            var window = AccountService.GetAccounts();

            var switcher = AccountService.GetAccounts();
            switcher[0].RememberMeData = "sign-in refreshed by the switch";
            AccountService.SaveAccounts(switcher);

            window[1].Name = "Alt renamed";
            AccountService.SaveAccounts(window.ToList());

            var final = AccountService.GetAccounts();
            Assert.AreEqual("Alt renamed", final.Single(a => a.Id == "acc2").Name, "precondition: the rename is saved");
            Assert.AreEqual("sign-in refreshed by the switch", final.Single(a => a.Id == "acc1").RememberMeData,
                "Renaming 'Alt' put back the sign-in data 'Main' had before the switch: the data the switch saved is lost.");
        }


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


        [TestMethod]
        public void StartupCleanupNeverDeletesTheOnlyCopyOfAProfile()
        {
            AccountService.SaveAccounts(new List<Account> { new Account(ProfileId, "Main") });
            var aside = Path.Combine(Eg, ProfileId + "_rollback_1a2b3c4d");
            Directory.CreateDirectory(Path.Combine(aside, "Config"));
            File.WriteAllText(Path.Combine(aside, "Config", "GameUserSettings.ini"), "[saved sign-in]");
            AgeFolder(aside, TimeSpan.FromDays(30));

            AccountService.CleanOrphanedTempFolders();

            var profileFile = Path.Combine(Eg, ProfileId, "Config", "GameUserSettings.ini");
            Assert.IsTrue(File.Exists(profileFile) || File.Exists(Path.Combine(aside, "Config", "GameUserSettings.ini")),
                "Start-up cleanup deleted EG\\" + ProfileId + "_rollback_1a2b3c4d although EG\\" + ProfileId + " is missing: the saved profile of 'Main' is gone.");
            Assert.IsTrue(File.Exists(profileFile), "The interrupted profile refresh is undone: the saved profile is back in EG\\" + ProfileId + ".");
        }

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


        [TestMethod]
        public void RestoreNeverOverwritesAnUploadedPhotoWithTheSameName()
        {
            var mine = Encoding.ASCII.GetBytes("MY OWN PHOTO");
            var theirs = Encoding.ASCII.GetBytes("PHOTO FROM THE BACKUP");
            var myPhoto = SkinLibrary.SaveCustom(mine, "Photo");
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


        [TestMethod]
        public void UpdateDownloadStopsPromptlyWhenCancelledWhileFetchingTheChecksum()
        {
            using (var server = new LoopbackHttp(path => null))
            using (var cts = new CancellationTokenSource())
            {
                var info = new UpdateInfo { Version = "99.0.0", InstallerUrl = server.Url("/installer.exe"), ChecksumUrl = server.Url("/installer.exe.sha256"), InstallerSize = 1 };
                var download = UpdateService.DownloadAndVerifyAsync(info, null, cts.Token);
                Thread.Sleep(1000);
                cts.Cancel();
                var stopped = Task.WhenAny(download, Task.Delay(10000)).GetAwaiter().GetResult() == download;
                server.Dispose();
                try { download.Wait(15000); } catch { }

                Assert.IsTrue(stopped, "The update download was still waiting for the checksum 10 seconds after Cancel.");
                Assert.IsTrue(download.IsCanceled || download.Exception?.GetBaseException() is OperationCanceledException,
                    "A cancelled download ends as cancelled, not as an error: " + download.Exception?.GetBaseException().Message);
            }
        }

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


        private static string Short() => Guid.NewGuid().ToString("N").Substring(0, 8);

        private static string MakeTree(string prefix)
        {
            var root = Path.Combine(_root, prefix + "_" + Short());
            Directory.CreateDirectory(Path.Combine(root, "Config"));
            File.WriteAllText(Path.Combine(root, "Config", "ok.ini"), "[ok]");
            File.WriteAllText(Path.Combine(root, "Config", "locked.ini"), "[must be copied]");
            return root;
        }

        private static FileStream HoldOpen(string path) => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        private static void AgeFolder(string path, TimeSpan age)
        {
            var then = DateTime.UtcNow - age;
            Directory.SetCreationTimeUtc(path, then);
            Directory.SetLastWriteTimeUtc(path, then);
        }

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
                    if (body == null) return;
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
