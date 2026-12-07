using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>
    /// End-to-end checks of the game settings add-on (#10): the real OCR on a rendered Video tab, the window starting the
    /// OCR engine, and the watch-only rule (no code that could send input to the game).
    /// The first two need the add-on built (every build of the app copies it next to the app) and are Inconclusive otherwise.
    /// </summary>
    [TestClass]
    public class GameSyncAddOnTests
    {
        private static string AddOnExe()
        {
            var bin = Path.Combine(Repo.Client, "bin");
            if (!Directory.Exists(bin)) return null;
            return Directory.EnumerateFiles(bin, "Epic-Games_Account_Switcher-GameSync.exe", SearchOption.AllDirectories)
                .Where(f => f.Contains(Path.DirectorySeparatorChar + "AddOns" + Path.DirectorySeparatorChar))
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        [TestMethod]
        public void AddOn_InputOnlyThroughGameInputAndNeverDisguised()
        {
            // Input to the game goes through GameInput.cs only (fixing approved settings, user decision 2026-12-04), and
            // never touches the game's memory or hides that it is automation (no random timings or positions).
            var inputApis = new[] { "SendInput", "keybd_event", "mouse_event", "SetCursorPos", "SetForegroundWindow", "PostMessage", "SendMessage", "SendKeys", "InputSimulator", "AttachThreadInput" };
            var never = new[] { "WriteProcessMemory", "ReadProcessMemory", "OpenProcess", "CreateRemoteThread", "VirtualAllocEx", "SetWindowsHookEx" };
            var folder = Path.Combine(Repo.Root, "Epic-Games_Account_Switcher-GameSync");
            if (!Directory.Exists(folder)) Assert.Inconclusive("Add-on folder not present.");
            var files = Repo.SourceFiles(folder, ".cs", ".xaml").ToList();
            var hits = files
                .SelectMany(f => inputApis.Where(w => Path.GetFileName(f) != "GameInput.cs" && Regex.IsMatch(Repo.Read(f), @"\b" + w + @"\b")).Select(w => Path.GetFileName(f) + ": " + w)
                    .Concat(never.Where(w => Regex.IsMatch(Repo.Read(f), @"\b" + w + @"\b")).Select(w => Path.GetFileName(f) + ": " + w)))
                .ToList();
            Assert.AreEqual(0, hits.Count, "Only GameInput.cs may send input, and nothing may touch the game's memory:\n" + string.Join("\n", hits));

            var acting = new[] { "GameInput.cs", "SettingsNavigator.cs", "LiveGameScreen.cs", "FortniteFixer.cs", "Probe.cs" };
            var random = files.Where(f => acting.Contains(Path.GetFileName(f)) && Regex.IsMatch(Repo.Read(f), @"\bRandom\b|RandomNumberGenerator|Guid\.NewGuid")).Select(Path.GetFileName).ToList();
            Assert.AreEqual(0, random.Count, "Fixing must be plain and predictable (no randomization): " + string.Join(", ", random));
            Assert.IsTrue(files.Any(f => Path.GetFileName(f) == "GameInput.cs"), "GameInput.cs is the single input gateway.");
        }

        [TestMethod]
        [TestCategory("Smoke")]
        [Timeout(120000)]
        public void SelfTest_RealOcrReadsARenderedVideoTab()
        {
            var exe = AddOnExe();
            if (exe == null) Assert.Inconclusive("The add-on is not built (building the app copies it to AddOns\\GameSync).");
            var dir = Path.Combine(Path.GetTempPath(), "egas_ocr_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var video = Path.Combine(dir, "video.png");
                RenderScreen(video, true);
                var rows = RunSelfTest(exe, video, Path.Combine(dir, "video.json"));
                Assert.IsTrue((bool)rows["IsVideoTab"]);
                var map = rows["Rows"].ToDictionary(r => (string)r["Label"], r => r);
                foreach (var (label, value, section) in Expected)
                {
                    Assert.IsTrue(map.ContainsKey(label), "Missing row " + label + ". Read: " + string.Join(", ", map.Keys));
                    Assert.AreEqual(value, (string)map[label]["Value"], "Value of " + label);
                    Assert.AreEqual(section, (string)map[label]["Section"], "Section of " + label);
                }

                var other = Path.Combine(dir, "audio.png");
                RenderScreen(other, false);
                var none = RunSelfTest(exe, other, Path.Combine(dir, "audio.json"));
                Assert.IsFalse((bool)none["IsVideoTab"]);
                Assert.AreEqual(0, none["Rows"].Count());
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [TestMethod]
        [TestCategory("Smoke")]
        [Timeout(120000)]
        public void Window_OpensAndReadsTheSettingsFiles()
        {
            if (!Environment.UserInteractive || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.Inconclusive("No interactive desktop.");
            var exe = AddOnExe();
            if (exe == null) Assert.Inconclusive("The add-on is not built.");
            if (Process.GetProcessesByName("FortniteClient-Win64-Shipping").Length > 0) Assert.Inconclusive("Fortnite is running; this test expects it closed.");
            if (Mutex.TryOpenExisting("Local\\EpicGamesAccountSwitcher.GameSync.DEV", out var m)) { m.Dispose(); Assert.Inconclusive("A dev add-on window is open."); }

            var root = Path.Combine(Path.GetTempPath(), "egas_gs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "data"));
            Process app = null;
            try
            {
                app = Process.Start(new ProcessStartInfo(exe, "--dev --user-data \"" + Path.Combine(root, "data") + "\" --log-dir \"" + Path.Combine(root, "logs") + "\"")
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
                var window = Wait(() => { app.Refresh(); if (app.HasExited) Assert.Fail("Add-on exited, code " + app.ExitCode); return app.MainWindowHandle == IntPtr.Zero ? null : AutomationElement.FromHandle(app.MainWindowHandle); }, 30, "add-on window");

                // No saved accounts in this temp data folder: the files are read (nothing found) and the hint shows.
                Assert.IsNotNull(Wait(() => Find(window, "Need the settings of at least 2 accounts", true), 15, "empty-state hint"));
                Assert.IsNotNull(Wait(() => Find(window, "Showing the settings Fortnite last saved", true), 15, "status after reading the files"));
                Assert.IsNotNull(Find(window, "Refresh from Fortnite"), "REFRESH FROM FORTNITE button");
                Assert.IsNotNull(Find(window, "Fix in game"), "FIX IN GAME button");
                Assert.IsNotNull(Find(window, "Guide me"), "GUIDE ME button");
                Assert.IsNotNull(Find(window, "Fix speed"), "speed picker");

                // My settings (2026-12-07): the step opens its own view; with no set yet it says how to make one.
                var mySettings = Find(window, "My settings");
                Assert.IsNotNull(mySettings, "MY SETTINGS step");
                ((InvokePattern)mySettings.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                Assert.IsNotNull(Wait(() => Find(window, "No settings set yet", true), 15, "no-set hint"));
                Assert.IsNotNull(Find(window, "Fix to my settings"), "FIX TO MY SETTINGS button");
                Assert.IsNotNull(Find(window, "New set"), "NEW SET button");

                ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close();
                Assert.IsTrue(app.WaitForExit(15000), "Add-on did not close.");
            }
            finally
            {
                try { if (app != null && !app.HasExited) { app.Kill(true); app.WaitForExit(5000); } } catch { }
                app?.Dispose();
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static readonly (string Label, string Value, string Section)[] Expected =
        {
            ("WINDOW MODE", "Windowed Fullscreen", "DISPLAY"),
            ("RESOLUTION", "1920x1080 16:9", "DISPLAY"),
            ("VSYNC", "Off", "DISPLAY"),
            ("FRAME RATE LIMIT", "240 FPS", "DISPLAY"),
            ("RENDERING MODE", "DirectX 12", "DISPLAY"),
            ("QUALITY PRESETS", "Epic", "GRAPHICS QUALITY"),
            ("SHADOWS", "Off", "GRAPHICS QUALITY"),
        };

        /// <summary>Draws a Fortnite-like settings screen (dark, upper-case labels, values between arrows) and saves it as PNG.</summary>
        private static void RenderScreen(string path, bool videoTab)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(18, 30, 60)), null, new Rect(0, 0, 1600, 900));
                var face = new Typeface(new FontFamily("Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                void Text(string s, double x, double y, double size, Brush b) =>
                    dc.DrawText(new FormattedText(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, b, 1.0), new Point(x, y));
                double yy = 110;
                void Heading(string s) { Text(s, 220, yy, 30, Brushes.White); yy += 62; }
                void Row(string label, string value) { Text(label, 240, yy, 22, Brushes.Gainsboro); Text("<   " + value + "   >", 860, yy, 22, Brushes.White); yy += 54; }
                if (videoTab)
                {
                    Heading("DISPLAY");
                    foreach (var e in Expected.Where(e => e.Section == "DISPLAY")) Row(e.Label, e.Value);
                    yy += 20;
                    Heading("GRAPHICS QUALITY");
                    foreach (var e in Expected.Where(e => e.Section == "GRAPHICS QUALITY")) Row(e.Label, e.Value);
                }
                else
                {
                    Heading("SOUND");
                    Row("MUSIC VOLUME", "50");
                    Row("VOICE CHAT", "On");
                    Row("SUBTITLES", "Off");
                }
            }
            var bmp = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) enc.Save(fs);
        }

        private static JObject RunSelfTest(string exe, string image, string output)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, "--selftest \"" + image + "\" \"" + output + "\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) }))
            {
                Assert.IsTrue(p.WaitForExit(90000), "Self-test timed out.");
                var json = File.Exists(output) ? File.ReadAllText(output) : "(no output)";
                Assert.AreEqual(0, p.ExitCode, "Self-test failed: " + json);
                return JObject.Parse(json);
            }
        }

        private static AutomationElement Find(AutomationElement scope, string name, bool contains = false)
        {
            if (!contains) return scope.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
            foreach (AutomationElement e in scope.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
                if ((e.Current.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return e;
            return null;
        }

        private static T Wait<T>(Func<T> probe, int seconds, string what) where T : class
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                try { var v = probe(); if (v != null) return v; } catch (ElementNotAvailableException) { }
                Thread.Sleep(250);
            }
            Assert.Fail("Timed out waiting for " + what + ".");
            return null;
        }
    }
}
