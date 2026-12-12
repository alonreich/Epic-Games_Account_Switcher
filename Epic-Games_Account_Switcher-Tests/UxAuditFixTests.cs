using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class UxAuditFixTests
    {
        private static string Client(string file) => Repo.Read(Path.Combine(Repo.Client, file));
        private static string GameSync(string file) => Repo.Read(Path.Combine(Repo.GameSync, file));

        private static string MethodBody(string source, string signature)
        {
            var start = source.IndexOf(signature, System.StringComparison.Ordinal);
            Assert.IsTrue(start >= 0, signature + " not found.");
            var open = source.IndexOf('{', start);
            var depth = 0;
            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) return source.Substring(open, i - open + 1);
            }
            Assert.Fail(signature + " has no end.");
            return null;
        }

        [TestMethod]
        public void AfterSwitchClose_BehavesLikeTheCloseButton()
        {
            var body = MethodBody(Client("MainWindow.xaml.cs"), "internal void ApplyAfterSwitch(");
            StringAssert.Contains(body, "AfterSwitchAction.Close) Close();");
            Assert.IsFalse(body.Contains("ExitApplication"), "After switching > Close must follow the tray setting, not force an exit.");
        }

        [TestMethod]
        public void GameSync_DeleteSetConfirmIsStyledAsDanger()
        {
            var app = GameSync("App.xaml");
            Assert.IsTrue(Regex.IsMatch(app, @"x:Key=""DangerButton""[^>]*BasedOn=""\{StaticResource FlatButton\}"""));
            StringAssert.Contains(app, "Value=\"{DynamicResource WarningForeground}\"");
            var line = GameSync("GameSyncWindow.xaml").Split('\n').Single(l => l.Contains("ConfirmDeleteSetCommand"));
            StringAssert.Contains(line, "StaticResource DangerButton");
        }

        [TestMethod]
        public void Client_HasDarkComboBoxStyles()
        {
            var app = Client("App.xaml");
            StringAssert.Contains(app, "<Style TargetType=\"ComboBox\">");
            StringAssert.Contains(app, "<Style TargetType=\"ComboBoxItem\">");
            StringAssert.Contains(app, "x:Name=\"PART_Popup\"");
            var combo = app.Substring(app.IndexOf("<Style TargetType=\"ComboBox\">", System.StringComparison.Ordinal));
            combo = combo.Substring(0, combo.IndexOf("<Style TargetType=\"ComboBoxItem\">", System.StringComparison.Ordinal));
            Assert.IsFalse(Regex.IsMatch(combo, @"#[0-9A-Fa-f]{6}"), "The drop-down must use theme tokens only, so contrast themes keep working.");
            StringAssert.Contains(combo, "FocusRingBrush");
        }

        [TestMethod]
        public void AddAccount_SignInToAnotherOpensTheLauncherWithoutASecondDialog()
        {
            var vm = Client("MainViewModel.cs");
            var capture = MethodBody(vm, "private async Task StartCapture(");
            StringAssert.Contains(capture, "CustomDialogResult.Secondary) { StartFastLogin(true); return; }");
            StringAssert.Contains(capture, "Cancel while waiting puts the current sign-in back.");
            var signIn = MethodBody(vm, "private async Task StartLauncherSignInAsync(");
            StringAssert.Contains(signIn, "if (!alreadyConfirmed)");
            StringAssert.Contains(MethodBody(vm, "private void StartFastLogin(bool alreadyConfirmed)"), "StartLauncherSignInAsync(alreadyConfirmed)");
        }

        [TestMethod]
        public void SettingsBackup_IsDisabledWhenThereIsNothingToBackUp()
        {
            var line = Client("MainWindow.xaml").Split('\n').Single(l => l.Contains("Click=\"SettingsBackup_Click\""));
            StringAssert.Contains(line, "IsEnabled=\"{Binding HasAccounts}\"");
            var vm = Client("MainViewModel.cs");
            StringAssert.Contains(vm, "OnPropertyChanged(nameof(HasAccounts));");
        }

        [TestMethod]
        public void MessageBoxes_AreNotAlwaysOnTop()
        {
            var xaml = Client("CustomMessageBox.xaml");
            var windowTag = xaml.Substring(0, xaml.IndexOf('>', xaml.IndexOf("<Window", System.StringComparison.Ordinal)));
            Assert.IsFalse(windowTag.Contains("Topmost"), "Owned message boxes must not cover other apps such as Epic Games Launcher.");
            StringAssert.Contains(Client("CustomMessageBox.xaml.cs"), "Topmost = true;");
        }

        [TestMethod]
        public void GameSync_ClearKeyButtonsAreAtLeast24Pixels()
        {
            var lines = GameSync("GameSyncWindow.xaml").Split('\n').Where(l => l.Contains("Content=\"✕\"")).ToList();
            Assert.AreEqual(2, lines.Count);
            foreach (var line in lines)
            {
                StringAssert.Contains(line, "MinWidth=\"24\"");
                StringAssert.Contains(line, "MinHeight=\"24\"");
            }
        }

        [TestMethod]
        public void AppName_IsTheSameEverywhere()
        {
            var sources = string.Join("\n", Repo.UiFolders.SelectMany(f => Repo.SourceFiles(f, ".cs", ".xaml")).Select(Repo.Read));
            foreach (var old in new[] { "\"Epic Account Switcher", "\"Open Account Switcher\"", "Epic Switcher Backup" })
                Assert.IsFalse(sources.Contains(old), old + " is still used; the app is called Epic Games Account Switcher.");
            StringAssert.Contains(Client("MainWindow.xaml.cs"), "L.T(\"Open Epic Games Account Switcher\")");
        }

        [TestMethod]
        public void Photos_AreDeletedNotRemoved()
        {
            var xaml = Client("SkinPickerWindow.xaml");
            var code = Client("SkinPickerWindow.xaml.cs");
            StringAssert.Contains(xaml, "{local:T 'DELETE PHOTO…'}");
            foreach (var old in new[] { "Remove this photo", "\"Remove Photo\"", "\"REMOVE\"", "Photo Not Removed", "could not be removed" })
                Assert.IsFalse(xaml.Contains(old) || code.Contains(old), old + " is still shown to users.");
        }

        [TestMethod]
        public void Forms_ShowShortHelperTextWithDetailsInTooltips()
        {
            var capture = Client("CaptureAccountWindow.xaml");
            StringAssert.Contains(capture, "{local:T 'Encrypted. Only this PC can read it.'}");
            var label = capture.Substring(capture.IndexOf("x:Name=\"PasswordLabel\"", System.StringComparison.Ordinal));
            label = label.Substring(0, label.IndexOf("/>", System.StringComparison.Ordinal));
            StringAssert.Contains(label, "ToolTip=\"{local:T 'Kept encrypted for your Windows account on this PC");
            var picker = Client("SkinPickerWindow.xaml");
            StringAssert.Contains(picker, "{local:T 'Double-click an avatar to use it.'}");
            Assert.IsFalse(picker.Contains("Click an avatar to select it"));
        }

        [TestMethod]
        public void UnsavedBanner_DismissButtonIsShortAndInCapitals()
        {
            var line = Client("MainWindow.xaml").Split('\n').Single(l => l.Contains("DismissUnsavedLoginCommand"));
            StringAssert.Contains(line, "Content=\"{local:T 'DON\\'T ASK AGAIN'}\"");
            StringAssert.Contains(line, "AutomationProperties.Name=\"{local:T 'Don\\'t ask again for this account'}\"");
        }

        [TestMethod]
        public void CardAvatars_AreDecodedSmall()
        {
            var source = Client("MainWindow.xaml.cs");
            var converter = MethodBody(source, "public class ProfileImageConverter");
            StringAssert.Contains(converter, "DecodePixelWidth = 256");
        }
    }
}
