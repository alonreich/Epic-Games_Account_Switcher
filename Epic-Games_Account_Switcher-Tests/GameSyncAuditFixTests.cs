using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class GameSyncAuditFixTests
    {
        private static string Vm => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncViewModel.cs"));
        private static string SetsVm => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncViewModel.Sets.cs"));
        private static string Xaml => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncWindow.xaml"));

        private static AccountReading Read(string id, params (string Key, string Value)[] values)
        {
            var r = new AccountReading { AccountId = id, AccountName = "Name-" + id, UpdatedUtc = DateTime.UtcNow };
            foreach (var (key, value) in values) r.Settings[key] = new SettingValue { Menu = "Game", Label = key, Value = value };
            return r;
        }

        [TestMethod]
        public void Sets_NumbersTypedFinerThanTheFileStillMatch()
        {
            var set = new SettingsSet { Id = "set1", Name = "Main" };
            set.Values["MouseSensitivityX"] = "0.01625";
            Assert.AreEqual(0, SetLogic.Todo(set, Read("a", ("MouseSensitivityX", "0.0163"))).Count);
            Assert.AreEqual(0, SetLogic.Todo(set, Read("a", ("MouseSensitivityX", "0.0162"))).Count);
            Assert.AreEqual(1, SetLogic.Todo(set, Read("a", ("MouseSensitivityX", "0.02"))).Count);
            Assert.IsTrue(SetLogic.SameValue("x", "On", "on"));
            Assert.IsFalse(SetLogic.SameValue("x", "0.5", "0.6"));
        }

        [TestMethod]
        public void Learned_NumbersKeepTheGamesUnitAndDecimals()
        {
            Assert.AreEqual("Seconds", InGameFix.UnitOf("0.200 Seconds"));
            Assert.AreEqual("%", InGameFix.UnitOf("55.0%"));
            Assert.AreEqual(3, InGameFix.DecimalsOf("0.200 Seconds"));
            var learned = new LearnedMap();
            learned.Rows["HoldTime"] = new LearnedRow { Tab = "GAME", Row = "Hold Time", Scale = 1, Unit = "Seconds", Decimals = 3 };
            learned.Rows["OldSlider"] = new LearnedRow { Tab = "GAME", Row = "Old Slider", Scale = 100 };
            learned.Rows["OldBox"] = new LearnedRow { Tab = "GAME", Row = "Old Box", Scale = 1 };
            Assert.AreEqual("0.200 Seconds", InGameFix.ShownInGame("HoldTime", "0.2", learned));
            Assert.AreEqual("55.0%", InGameFix.ShownInGame("OldSlider", "0.55", learned));
            Assert.AreEqual("3.0", InGameFix.ShownInGame("OldBox", "3", learned), "an old learned row with scale 1 is not a percent");
        }

        [TestMethod]
        public void Shown_SameTextInReviewAndMySettings()
        {
            var learned = new LearnedMap();
            var format = InGameFix.FormatFor("MouseSensitivityX", learned);
            Assert.AreEqual(InGameFix.ShownInGame("MouseSensitivityX", "0.003125", learned), SetLogic.ToShown("0.003125", format));
            Assert.AreEqual(format.Unit, SettingCatalog.Describe("MouseSensitivityX", null, null, "0.0025", null, learned).Format.Unit);
            Assert.IsNull(InGameFix.FormatFor("SomeUnknownNumber", learned), "unknown numbers are shown as file values");
        }

        [TestMethod]
        public void Sets_NumberOutsideTheGamesRangeIsRefused()
        {
            var percent = new ShownFormat { Scale = 100, Unit = "%", Decimals = 1 };
            Assert.IsNull(SetLogic.FromShown("900", percent, out var high));
            StringAssert.Contains(high, "100");
            Assert.IsNull(SetLogic.FromShown("-5", percent, out _));
            Assert.AreEqual("0.55", SetLogic.FromShown("55", percent, out var none));
            Assert.IsNull(none);
            Assert.IsNull(SetLogic.FromShown("fast", percent, out var notNumber));
            Assert.IsNotNull(notNumber);
            Assert.AreEqual("900", SetLogic.FromShown("900", null, out _), "file values have no known range");
        }

        [TestMethod]
        public void Compare_UntickedAccountsDoNotDecideTheTarget()
        {
            var readings = new[] { Read("a", ("Mode", "On")), Read("b", ("Mode", "Off")), Read("c", ("Mode", "Off")) };
            Assert.AreEqual("Off", SettingsCompare.Compare(readings)[0].Majority);
            var d = SettingsCompare.Compare(readings, new HashSet<string> { "a", "b" })[0];
            Assert.IsNull(d.Majority, "a tie between the ticked accounts");
            Assert.IsFalse(d.Values.Single(v => v.AccountId == "c").IsIncluded);
            Assert.IsTrue(SettingsCompare.ToChange(d, "On").All(v => v.IsIncluded));
            StringAssert.Contains(SettingsCompare.ChangeLine(d, null), "Name-c: Off (not included)");
            Assert.AreEqual("Name-b: Off → On", SettingsCompare.ChangeLine(d, "On"));
        }

        [TestMethod]
        public void Options_LearnedInTheGamesOrder()
        {
            CollectionAssert.AreEqual(new[] { "Low", "Medium", "High" }, InGameFix.MergeOptions(new List<string> { "High" }, new List<string> { "Low", "Medium", "High" }, true));
            CollectionAssert.AreEqual(new[] { "Low", "High", "Medium" }, InGameFix.MergeOptions(new List<string> { "Low", "High" }, new List<string> { "high", "Medium" }, false));
            var learned = new LearnedMap();
            learned.Rows["Quality"] = new LearnedRow { Tab = "GAME", Row = "Quality", Options = new List<string> { "Low", "Medium", "High" } };
            CollectionAssert.AreEqual(new[] { "Low", "Medium", "High" }, SettingCatalog.Describe("Quality", "Quality", null, "High", null, learned).GameOptions);
            StringAssert.Contains(Repo.Read(Path.Combine(Repo.GameSync, "FortniteFixer.cs")), "InGameFix.MergeOptions(");
            StringAssert.Contains(SetsVm, "info.GameOptions == null ? seen");
        }

        [TestMethod]
        public void Review_PerRowAccountsTableAndUnfixableRows()
        {
            var vm = Vm;
            StringAssert.Contains(vm, "!IsExcluded(exclusions, id, t.Key)");
            StringAssert.Contains(vm, "SettingsCompare.Compare(_readings, included)");
            StringAssert.Contains(vm, "CheckChanged = OnAccountCheckChanged");
            StringAssert.Contains(vm, "public List<ValueCellVm> Cells");
            StringAssert.Contains(vm, "L.T(\"Change by hand: {0}\"");
            StringAssert.Contains(vm, "L.T(\"stored data {0}\"");
            var xaml = Xaml;
            StringAssert.Contains(xaml, "ItemsSource=\"{Binding RowAccounts}\"");
            StringAssert.Contains(xaml, "ItemsSource=\"{Binding TableRows}\"");
            StringAssert.Contains(xaml, "<DataTrigger Binding=\"{Binding CanFix}\" Value=\"False\"><Setter Property=\"Visibility\" Value=\"Hidden\"/></DataTrigger>");
            Assert.AreEqual(2, xaml.Split(new[] { "{local:T 'file name'}" }, StringSplitOptions.None).Length - 1, "file-name tag in Review and My settings");
            StringAssert.Contains(SetsVm, "L.T(\"file value\")");
        }

        [TestMethod]
        public void Plan_ListsEveryChangeWithItsValues()
        {
            var vm = Vm;
            StringAssert.Contains(vm, "foreach (var t in w.Preview)");
            StringAssert.Contains(vm, "ShownValue(t.Key, t.From), ShownValue(t.Key, t.To)");
            Assert.IsFalse(vm.Contains("+{0} more"));
            StringAssert.Contains(Xaml, "<ScrollViewer MaxHeight=\"220\"");
        }
    }
}
