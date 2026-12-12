using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class UiAuditFixTests
    {
        private static string GameSyncXaml => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncWindow.xaml"));
        private static string GameSyncVm => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncViewModel.cs"));

        [TestMethod]
        public void GameSync_FollowsTheWindowsContrastTheme()
        {
            var csproj = Repo.Read(Path.Combine(Repo.GameSync, "Epic-Games_Account_Switcher-GameSync.csproj"));
            StringAssert.Contains(csproj, @"Epic-Games_Account_Switcher-Client\ThemeManager.cs");
            StringAssert.Contains(Repo.Read(Path.Combine(Repo.GameSync, "App.xaml.cs")), "ThemeManager.Initialize(");
            var theme = Repo.Read(Path.Combine(Repo.Client, "ThemeManager.cs"));
            var keys = Regex.Matches(Repo.Read(Path.Combine(Repo.GameSync, "App.xaml")), @"<SolidColorBrush x:Key=""([^""]+)""")
                .Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.IsTrue(keys.Count > 10);
            foreach (var key in keys) StringAssert.Contains(theme, "\"" + key + "\"", key + " has no contrast theme role.");
        }

        [TestMethod]
        public void GameSync_StepBarShowsSettingsAndReviewAsAlternatives()
        {
            var xaml = GameSyncXaml;
            StringAssert.Contains(xaml, "{local:T '2  MY SETTINGS'}");
            StringAssert.Contains(xaml, "{local:T '2  REVIEW'}");
            StringAssert.Contains(xaml, "{local:T '3  FIX'}");
            StringAssert.Contains(xaml, "{local:T 'or'}");
            Assert.IsFalse(xaml.Contains("4  FIX"));
            var vm = GameSyncVm;
            StringAssert.Contains(vm, "public bool Step2Done => CurrentStep == 3 && ShowMySettings;");
            StringAssert.Contains(vm, "public bool Step3Done => CurrentStep == 3 && !ShowMySettings;");
        }

        [TestMethod]
        public void GameSync_SkipActionsNameTheirScope()
        {
            var xaml = GameSyncXaml;
            foreach (var gone in new[] { "'leave alone'", "'DISMISS'", "'Include this setting'", "Content=\"ⓘ\"" })
                Assert.IsFalse(xaml.Contains(gone), gone + " must not come back.");
            StringAssert.Contains(xaml, "{local:T 'Never change'}");
            StringAssert.Contains(xaml, "{local:T 'KEEP AS IS'}");
            StringAssert.Contains(xaml, "Content=\"{Binding DetailsButtonText}\"");
            StringAssert.Contains(GameSyncVm, "L.T(\"CHOOSE VALUE\")");
        }

        [TestMethod]
        public void GameSync_RowButtonsKeepTheFullButtonSize()
        {
            var xaml = GameSyncXaml;
            var ignore = Regex.Match(xaml, @"<Button Command=""\{Binding ToggleIgnoreCommand\}""[^>]*>").Value;
            var details = Regex.Match(xaml, @"<Button Content=""\{Binding DetailsButtonText\}""[^>]*>").Value;
            foreach (var button in new[] { ignore, details })
            {
                Assert.IsFalse(string.IsNullOrEmpty(button));
                Assert.IsFalse(button.Contains("Padding="), "Row buttons use the FlatButton padding: " + button);
                Assert.IsFalse(button.Contains("FontSize="), "Row buttons use the FlatButton font size: " + button);
            }
            var flat = Regex.Match(Repo.Read(Path.Combine(Repo.GameSync, "App.xaml")), @"<Style x:Key=""FlatButton"".*?</Style>", RegexOptions.Singleline).Value;
            StringAssert.Contains(flat, "<Setter Property=\"Padding\" Value=\"14,6\" />");
        }

        [TestMethod]
        public void AccountCard_NotesStaySmallerThanTheName()
        {
            var main = Repo.Read(Path.Combine(Repo.Client, "MainWindow.xaml"));
            var notes = Regex.Match(main, @"<TextBlock x:Name=""ProfileDesc"".*?</TextBlock>", RegexOptions.Singleline).Value;
            Assert.IsFalse(string.IsNullOrEmpty(notes));
            StringAssert.Contains(notes, "SubTextForeground");
            foreach (Match m in Regex.Matches(notes, @"Property=""FontSize"" Value=""(\d+)"""))
                Assert.IsTrue(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) <= 13, "Notes font size " + m.Groups[1].Value);
        }

        [TestMethod]
        public void ScrollThumb_HasThreeToOneContrast()
        {
            var app = Repo.Read(Path.Combine(Repo.Client, "App.xaml"));
            var thumb = Brush(app, "ScrollThumbBrush");
            foreach (var background in new[] { "MainBackground", "CardBackground", "BtnBackgroundActive" })
            {
                var ratio = Contrast(thumb, Brush(app, background));
                Assert.IsTrue(ratio >= 3.0, "Scroll thumb on " + background + ": " + ratio.ToString("0.00", CultureInfo.InvariantCulture));
            }
        }

        [TestMethod]
        public void CaptureWindow_NameLabelHasNoUnexplainedStar()
        {
            var xaml = Repo.Read(Path.Combine(Repo.Client, "CaptureAccountWindow.xaml"));
            StringAssert.Contains(xaml, "Text=\"{local:T 'Display name'}\"");
            StringAssert.Contains(xaml, "AutomationProperties.IsRequiredForForm=\"True\"");
            Assert.IsFalse(xaml.Contains("Display name *"));
        }

        private static string Brush(string xaml, string key)
        {
            var m = Regex.Match(xaml, @"<SolidColorBrush x:Key=""" + key + @""" Color=""#([0-9A-Fa-f]{6})""");
            Assert.IsTrue(m.Success, key + " not found.");
            return m.Groups[1].Value;
        }

        private static double Contrast(string a, string b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        private static double Luminance(string hex)
        {
            double Channel(int i)
            {
                var c = int.Parse(hex.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
        }
    }
}
