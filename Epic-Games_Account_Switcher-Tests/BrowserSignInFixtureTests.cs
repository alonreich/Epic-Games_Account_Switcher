using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using Epic_Games_Account_Switcher_Client;
using Epic_Games_Account_Switcher_Globals;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    [DoNotParallelize]
    [TestCategory("Smoke"), TestCategory("OpensWindow")]
    public class BrowserSignInFixtureTests
    {
        private const string Id = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
        private const int Port = 50123;
        private const int MostFailedSignIns = 4;
        private const string Email = "player-a1@example.com";
        private const string Password = "invented-Pass-1";
        private const string Form = "<form onsubmit=\"send('submit');return false\"><input id=email type=email aria-label=Email oninput=\"send('typed')\"><input id=password type=password aria-label=Password oninput=\"send('typed')\"><button id=continue type=submit>Continue</button></form>";

        private TcpListener _listener;
        private X509Certificate2 _certificate;
        private Process _browser;
        private int _failedSignIns = -1;
        private string _profile, _chrome;
        private volatile string _next = "";
        private readonly ConcurrentQueue<string> _events = new ConcurrentQueue<string>();

        [TestInitialize]
        public void Init()
        {
            if (!Environment.UserInteractive || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || Environment.GetEnvironmentVariable("EGAS_SKIP_SMOKE") == "1")
                Assert.Inconclusive("No interactive desktop (CI or EGAS_SKIP_SMOKE=1).");
            _chrome = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
                .SelectMany(f => new[] { @"Google\Chrome\Application\chrome.exe", @"Microsoft\Edge\Application\msedge.exe" }.Select(p => Path.Combine(Environment.GetFolderPath(f), p)))
                .FirstOrDefault(File.Exists);
            if (_chrome == null) Assert.Inconclusive("Chrome or Edge is not installed.");

            var failed = FailedWindowsSignIns();
            if (failed > MostFailedSignIns) Assert.Fail("The browser was not started: Windows already counts " + failed + " failed sign-ins for this user, and more could lock the account.");
            _failedSignIns = failed;

            using (var key = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=fixture.invalid", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                _certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
            }
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _ = AcceptAsync(_listener);
            _profile = Path.Combine(Path.GetTempPath(), "egas_browser_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_profile);
            File.WriteAllText(Path.Combine(_profile, "Local State"), "{\"password_manager\":{\"os_password_blank\":false,\"os_password_last_changed\":\"" + DateTime.UtcNow.ToFileTimeUtc() / 10 + "\"}}");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowsUser
        {
            public IntPtr Name, Password;
            public int PasswordAge, Privilege;
            public IntPtr Home, Comment;
            public int Flags;
            public IntPtr Script;
            public int AuthFlags;
            public IntPtr FullName, UserComment, Parameters, Workstations;
            public int LastLogon, LastLogoff, Expires, MaxStorage, UnitsPerWeek;
            public IntPtr LogonHours;
            public int FailedSignIns;
        }

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetUserGetInfo(string server, string user, int level, out IntPtr buffer);
        [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);

        private static int FailedWindowsSignIns()
        {
            if (NetUserGetInfo(null, Environment.UserName, 3, out var buffer) != 0) return 0;
            try { return Marshal.PtrToStructure<WindowsUser>(buffer).FailedSignIns; }
            finally { NetApiBufferFree(buffer); }
        }

        [TestCleanup]
        public void Cleanup()
        {
            CloseBrowser();
            _listener?.Stop();
            _certificate?.Dispose();
            for (var i = 0; i < 20 && _profile != null && Directory.Exists(_profile); i++)
                try { Directory.Delete(_profile, true); } catch { Thread.Sleep(250); }
            if (_failedSignIns >= 0) Assert.IsTrue(FailedWindowsSignIns() <= _failedSignIns, "The browser added a failed Windows sign-in. Enough of them lock the user's account.");
        }

        private void CloseBrowser()
        {
            if (_browser == null) return;
            try { _browser.Kill(true); _browser.WaitForExit(10000); } catch (InvalidOperationException) { }
            _browser.Dispose();
            _browser = null;
        }

        private static string Url(string page, int port = Port, string host = "www.epicgames.com") =>
            "https://" + host + "/id/login?page=" + page + "&redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:" + port + "/launcher/authorized");

        private void Start(string url)
        {
            var start = new ProcessStartInfo(_chrome) { UseShellExecute = false };
            foreach (var argument in new[]
            {
                "--user-data-dir=" + _profile, "--no-first-run", "--no-default-browser-check", "--disable-sync", "--disable-background-networking",
                "--ignore-certificate-errors", "--no-proxy-server", "--disable-quic", "--window-size=600,400",
                "--enable-features=UiaProvider",
                "--host-resolver-rules=MAP * 127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port, "--new-window", url
            }) start.ArgumentList.Add(argument);
            var process = Process.Start(start);
            if (_browser == null) _browser = process; else process.Dispose();
            var page = PageOf(url);
            Wait(() => _events.Any(e => e.StartsWith("loaded|" + page + "|")), "The page '" + page + "' did not open.");
        }

        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        private static string PageOf(string url) => url != null && url.Contains("page=") ? url.Split("page=")[1].Split('&')[0] : null;

        private SignInPageState ReadPage(string page) => new BrowserSignInSurface(_browser.Id).FindPage(u => PageOf(u) == page)?.Read();

        private void Open(string url, bool expectFields = true)
        {
            var known = BrowserWindows();
            Start(url);
            IntPtr window = IntPtr.Zero;
            Wait(() => (window = BrowserWindows().Except(known).FirstOrDefault()) != IntPtr.Zero, "No browser window opened.");
            var place = known.Length;
            ShowWindow(window, 4);
            SetWindowPos(window, new IntPtr(-1), place % 2 * 620, place / 2 * 420, 600, 400, 0x10);
            Wait(() => { var state = ReadPage(PageOf(url)); return state != null && state.PasswordReady == expectFields; }, "The page '" + PageOf(url) + "' cannot be read, so the test would prove nothing.");
        }

        private IntPtr[] BrowserWindows()
        {
            if (_browser == null) return Array.Empty<IntPtr>();
            try
            {
                return AutomationElement.RootElement.FindAll(TreeScope.Children, new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty, _browser.Id), new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1")))
                    .Cast<AutomationElement>().Select(w => new IntPtr(w.Current.NativeWindowHandle)).ToArray();
            }
            catch (ElementNotAvailableException) { return Array.Empty<IntPtr>(); }
        }

        private static void Wait(Func<bool> condition, string message)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(30)) { if (condition()) return; Thread.Sleep(100); }
            Assert.Fail(message);
        }

        private async Task AcceptAsync(TcpListener listener)
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(() => Serve(client));
            }
        }

        private void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var tls = new SslStream(client.GetStream()))
                {
                    tls.AuthenticateAsServer(_certificate);
                    using var reader = new StreamReader(tls, Encoding.UTF8, false, 1024, true);
                    var path = reader.ReadLine()?.Split(' ')[1] ?? "/";
                    while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                    var body = "";
                    if (path.StartsWith("/event?")) _events.Enqueue(Uri.UnescapeDataString(path.Substring(7)));
                    else if (path == "/next") body = _next;
                    else if (path.StartsWith("/id/login?")) body = Html(PageOf(path));
                    var bytes = Encoding.UTF8.GetBytes(body);
                    tls.Write(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: " + bytes.Length + "\r\n\r\n"));
                    tls.Write(bytes);
                    tls.Flush();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is System.Security.Authentication.AuthenticationException || ex is ObjectDisposedException) { }
        }

        private static string Html(string page)
        {
            var content = page switch
            {
                "framed" => "<h1>Outer</h1><iframe width=500 height=300 src=\"" + Url("inside", Port, "frame.example.net") + "\"></iframe>",
                "faked" => "<div role=document id=RootWebArea aria-label=\"" + Url("mine") + "\">" + Form + "</div>",
                _ => Form
            };
            var follow = page == "moving" ? "setInterval(async()=>{const n=await(await fetch('/next')).text();if(n)location.href=n},150);" : "";
            return "<!doctype html><title>Fixture " + page + "</title><script>const v=i=>document.getElementById(i)?.value||'';function send(k){fetch('/event?'+encodeURIComponent([k,'" + page + "',v('email'),v('password')].join('|')))}" + follow + "addEventListener('load',()=>send('loaded'))</script>" + content;
        }

        private sealed class WaitingRun : ILauncherRun
        {
            private readonly DateTime _start;
            public WaitingRun(DateTime start) => _start = start;
            public bool IsRunning => true;
            public bool HasFreshSession() => false;
            public LauncherSignInEvidence ReadEvidence()
            {
                string Line(int second, string rest) => _start.AddSeconds(second).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'") + " INFO eglv2_lib::auth: x " + rest;
                return LauncherSignInEvidence.Parse(new[] { Line(1, "category=Auth.Restore.NoToken"), Line(2, "category=Auth.SignInSurfaceShown"), Line(3, "category=Auth.BrowserSignInRequested"), Line(4, "category=Auth.Sisu.AwaitingCallback port=" + Port) }, _start);
            }
        }

        private void RunEngine(double seconds, Func<bool> until)
        {
            var start = DateTime.UtcNow.AddSeconds(-30);
            var attempt = SignInAttempt.Begin(Id, start);
            try
            {
                var recovery = new SignInRecovery(attempt, new WaitingRun(start), new BrowserSignInSurface(_browser.Id), () => new SignInSecret { Email = Email, Password = Password });
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < seconds && !until())
                {
                    Assert.IsNull(recovery.Step(DateTime.UtcNow));
                    Thread.Sleep(300);
                }
            }
            finally { attempt.Cancel(); }
        }

        private string[] Entered(string page) => _events.Where(e => (e.StartsWith("typed|") || e.StartsWith("submit|")) && (page == null || e.Split('|')[1] == page)).ToArray();

        [TestMethod]
        public void RealBrowser_FillsOnlyThePageOfThisAttemptAndSubmitsOnce()
        {
            Open(Url("mine"));
            Open(Url("other", Port + 1));
            Open(Url("lookalike", Port, "www.epicgames.com.example.net"));
            Open(Url("faked", Port, "fake.example.net"), false);
            RunEngine(25, () => false);
            CollectionAssert.AreEqual(new[] { "submit|mine|" + Email + "|" + Password }, Entered("mine").Where(e => e.StartsWith("submit|")).ToArray(), string.Join(" ; ", _events));
            Assert.AreEqual(0, Entered(null).Count(e => e.Split('|')[1] != "mine"), "Another page received something.");
        }

        [TestMethod]
        public void RealBrowser_FormInsideAFrameGetsNothing()
        {
            Open(Url("framed"), false);
            Wait(() => _events.Any(e => e.StartsWith("loaded|inside|")), "The frame did not load.");
            RunEngine(8, () => false);
            Assert.AreEqual(0, Entered(null).Length);
        }

        [TestMethod]
        public void RealBrowser_TwoWindowsOfTheSameAttemptGetNothing()
        {
            Open(Url("mine"));
            Open(Url("twin"));
            RunEngine(8, () => false);
            Assert.AreEqual(0, Entered(null).Length);
        }

        [TestMethod]
        public void RealBrowser_PageThatMovesOrClosesAfterTheCheckGetsNothing()
        {
            bool Allowed(string url) => EpicSignInPage.AcceptsCredentials(url, Port);
            var surface = new Func<BrowserSignInSurface>(() => new BrowserSignInSurface(_browser.Id));
            ISignInPageHandle page = null;
            Open(Url("moving"));
            Wait(() => (page = surface().FindPage(Allowed))?.Read()?.PasswordReady == true, "The page was not recognised.");
            _next = Url("evil", Port, "evil.example.net");
            Wait(() => _events.Any(e => e.StartsWith("loaded|evil|")), "The page did not move.");
            Assert.AreEqual(PageAction.PageMoved, page.Fill(SignInField.Password, Password, Allowed));
            Assert.AreNotEqual(PageAction.Done, page.Continue(Allowed));
            Assert.IsNull(surface().FindPage(Allowed));

            Open(Url("closing"));
            Wait(() => (page = surface().FindPage(Allowed))?.Read()?.PasswordReady == true, "The second page was not recognised.");
            var closed = surface();
            CloseBrowser();
            Assert.AreEqual(PageAction.PageMoved, page.Fill(SignInField.Password, Password, Allowed));
            Assert.IsNull(closed.FindPage(Allowed));
            Assert.AreEqual(0, Entered(null).Length);
        }
    }
}
