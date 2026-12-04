using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    /// <summary>Finds the repository folders from the test's output folder.</summary>
    internal static class Repo
    {
        private static readonly Lazy<string> RootLazy = new Lazy<string>(() =>
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Epic-Games_Account_Switcher.sln"))) dir = dir.Parent;
            if (dir == null) throw new InvalidOperationException("Repository root (Epic-Games_Account_Switcher.sln) not found above " + AppContext.BaseDirectory);
            return dir.FullName;
        });

        public static string Root => RootLazy.Value;
        public static string Client => Path.Combine(Root, "Epic-Games_Account_Switcher-Client");
        public static string Globals => Path.Combine(Root, "Epic-Games_Account_Switcher-Globals");
        public static string GameSync => Path.Combine(Root, "Epic-Games_Account_Switcher-GameSync");

        /// <summary>UI projects: the app and, when present, the game settings add-on.</summary>
        public static IEnumerable<string> UiFolders => new[] { Client, GameSync }.Where(Directory.Exists);

        public static IEnumerable<string> SourceFiles(string folder, params string[] extensions) =>
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]"))
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        public static string Read(string path) => File.ReadAllText(path);
    }

    /// <summary>
    /// Fails the build when the window markup and its code drift apart (a renamed handler or command, a removed
    /// button coming back). WPF only reports these at run time, often only when the button is clicked.
    /// </summary>
    [TestClass]
    public class UiContractTests
    {
        private static string MainXaml => Repo.Read(Path.Combine(Repo.Client, "MainWindow.xaml"));

        [TestMethod]
        public void EveryXamlFile_IsWellFormed()
        {
            foreach (var file in Repo.UiFolders.SelectMany(f => Repo.SourceFiles(f, ".xaml")))
            {
                try { XDocument.Parse(Repo.Read(file)); }
                catch (Exception ex) { Assert.Fail(Path.GetFileName(file) + " is not valid XML: " + ex.Message); }
            }
        }

        [TestMethod]
        public void EveryEventHandlerInXaml_ExistsInCode()
        {
            var missing = new List<string>();
            foreach (var folder in Repo.UiFolders)
            foreach (var file in Repo.SourceFiles(folder, ".xaml"))
            {
                var csharp = string.Join("\n", Repo.SourceFiles(folder, ".cs").Select(Repo.Read));
                // Event attributes: Click="Name", Loaded="Name", PreviewKeyDown="Name", ... (values that are plain identifiers).
                foreach (Match m in Regex.Matches(Repo.Read(file), @"\s(Click|Checked|Unchecked|Loaded|Closed|Opened|Closing|SelectionChanged|TextChanged|PasswordChanged|ValueChanged|MouseDoubleClick|MouseLeftButtonDown|MouseLeftButtonUp|PreviewMouseLeftButtonDown|PreviewMouseLeftButtonUp|PreviewMouseDown|MouseDown|PreviewKeyDown|KeyDown|LostKeyboardFocus|GotKeyboardFocus|SizeChanged|ContextMenuOpening|PreviewMouseWheel|MouseWheel|MouseEnter|MouseLeave|DragOver|Drop|ScrollChanged)=""([A-Za-z_][A-Za-z0-9_]*)"""))
                {
                    var handler = m.Groups[2].Value;
                    if (!Regex.IsMatch(csharp, @"\bvoid\s+" + handler + @"\s*\(")) missing.Add(Path.GetFileName(file) + ": " + m.Groups[1].Value + "=\"" + handler + "\"");
                }
            }
            Assert.AreEqual(0, missing.Count, "Event handlers missing in code:\n" + string.Join("\n", missing));
        }

        [TestMethod]
        public void EveryCommandBoundInMainWindow_ExistsOnTheViewModel()
        {
            var vm = string.Join("\n", Directory.EnumerateFiles(Repo.Client, "MainViewModel*.cs").Select(Repo.Read));
            var missing = Regex.Matches(MainXaml, @"Command=""\{Binding\s+(?:[\w.]+\.)?(\w+Command)\b")
                .Cast<Match>().Select(m => m.Groups[1].Value).Distinct()
                .Where(c => !Regex.IsMatch(vm, @"\bICommand\s+" + c + @"\b|\b" + c + @"\s*=>|\bpublic\s+\w+\s+" + c + @"\b"))
                .ToList();
            Assert.AreEqual(0, missing.Count, "Commands bound in MainWindow.xaml but missing on MainViewModel: " + string.Join(", ", missing));
        }

        [TestMethod]
        public void SettingsGear_IsInTheTitleBar_Once()
        {
            // Agreed UI (#4): one Settings button, top right before Minimize, for both layouts.
            var xaml = MainXaml;
            Assert.AreEqual(1, Regex.Matches(xaml, @"Click=""Settings_Click""").Count, "Exactly one Settings button.");
            var gear = xaml.IndexOf("x:Name=\"SettingsButton\"", StringComparison.Ordinal);
            var minimize = xaml.IndexOf("&#xE921;", StringComparison.Ordinal);
            Assert.IsTrue(gear > 0 && minimize > gear, "The gear must come just before Minimize in the title bar.");
            Assert.IsTrue(minimize - gear < 600, "The gear must be in the same button row as Minimize.");
        }

        [TestMethod]
        public void RemovedButtons_StayRemoved()
        {
            var xaml = MainXaml;
            foreach (var gone in new[] { "EXIT FRAME MODE", "DisableLauncherFrameCommand", "SIGN IN TO ADD", "ADD SIGNED-IN ACCOUNT", "FastLoginCommand", "Or sign in to another Epic account" })
                Assert.IsFalse(xaml.Contains(gone), "MainWindow.xaml must not contain '" + gone + "' any more (one ADD ACCOUNT button, no exit-frame button).");
            Assert.IsFalse(Regex.IsMatch(Repo.Read(Path.Combine(Repo.Client, "MainViewModel.LauncherFrame.cs")), @"DisableLauncherFrameCommand"));
        }

        [TestMethod]
        public void SettingsPopup_HoldsDataAndStartup()
        {
            var popup = Regex.Match(MainXaml, @"<Popup x:Name=""SettingsPopup"".*?</Popup>", RegexOptions.Singleline).Value;
            Assert.IsFalse(string.IsNullOrEmpty(popup), "SettingsPopup not found.");
            foreach (var needed in new[] { "SettingsBackup_Click", "SettingsRestore_Click", "ShowLogs_Click", "StartWithWindowsSetting", "ExitApp_Click", "FirstSettingCheckBox" })
                StringAssert.Contains(popup, needed, "Settings must contain " + needed + ".");
            var outside = MainXaml.Replace(popup, "");
            foreach (var movedIn in new[] { "ShowLogs_Click", "RestoreCommand", "BackupCommand}" })
                Assert.IsFalse(outside.Contains(movedIn), movedIn + " belongs inside Settings only.");
        }

        [TestMethod]
        public void AddButtons_AllUseTheSingleAddFlow()
        {
            var adds = Regex.Matches(MainXaml, @"Content=""\{local:T '\+ ADD ACCOUNT'\}""[^>]*").Cast<Match>().ToList();
            Assert.IsTrue(adds.Count >= 1);
            foreach (var m in adds) StringAssert.Contains(m.Value, "AddAccountCommand");
        }

        [TestMethod]
        public void UserMessages_UseCustomMessageBox()
        {
            // Project rule: every user-facing message goes through CustomMessageBox. The only allowed system box is the crash
            // dialog in App.xaml.cs (it must work while the app is terminating).
            var offenders = Repo.SourceFiles(Repo.Client, ".cs")
                .Where(f => Regex.IsMatch(Repo.Read(f), @"\bMessageBox\.Show\("))
                .Select(Path.GetFileName)
                .Where(n => n != "App.xaml.cs")
                .ToList();
            Assert.AreEqual(0, offenders.Count, "Use CustomMessageBox instead of MessageBox.Show in: " + string.Join(", ", offenders));
        }
    }

    /// <summary>Every text the app shows must be in Strings.resx (the translation template). Mirrors developer_tools\Extract-Strings.ps1.</summary>
    [TestClass]
    public class StringCoverageTests
    {
        [TestMethod]
        public void EveryUiText_IsInStringsResx()
        {
            var resx = XDocument.Load(Path.Combine(Repo.Globals, "Strings.resx"));
            var known = new HashSet<string>(resx.Root.Elements("data").Select(d => (string)d.Attribute("name")), StringComparer.OrdinalIgnoreCase);

            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Repo.UiFolders.Append(Repo.Globals).SelectMany(f => Repo.SourceFiles(f, ".cs", ".xaml")))
            {
                var text = Repo.Read(file);
                if (file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    foreach (Match m in Regex.Matches(text, @"\bL\.T\(\s*""((?:[^""\\]|\\.)*)"""))
                        used.Add(Regex.Unescape(m.Groups[1].Value));
                else
                    foreach (Match m in Regex.Matches(text, @"\{local:T\s+'((?:[^'\\]|\\.)*)'\}"))
                        used.Add(WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1")));
            }

            var missing = used.Where(u => !known.Contains(u)).OrderBy(u => u).ToList();
            Assert.AreEqual(0, missing.Count, "Run developer_tools\\Extract-Strings.ps1. Texts missing from Strings.resx:\n" + string.Join("\n", missing.Take(30)));
        }
    }
}
