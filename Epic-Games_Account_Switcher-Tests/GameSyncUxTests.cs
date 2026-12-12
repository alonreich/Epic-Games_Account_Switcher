using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class GameSyncUxTests
    {
        private static string Xaml => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncWindow.xaml"));
        private static string Vm => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncViewModel.cs"));
        private static string SetsVm => Repo.Read(Path.Combine(Repo.GameSync, "GameSyncViewModel.Sets.cs"));

        [TestMethod]
        public void Row_TargetsTheValueOfASet()
        {
            var vm = Vm;
            StringAssert.Contains(vm, "public void RefreshToSet(string setName, string setValue) => Refresh(null, setName, true, setValue);");
            StringAssert.Contains(vm, "Target = !string.IsNullOrWhiteSpace(Picked) ? Picked : _useFixed ? _fixedTarget : SettingsCompare.TargetOf(Diff, null, _referenceId);");
            StringAssert.Contains(vm, "var value = set != null && !set.IsLeftAlone(row.Diff.Key) && set.Values.TryGetValue(row.Diff.Key, out var v) ? v : null;");
            StringAssert.Contains(vm, "L.T(\"{0} does not change it: pick a value\", referenceName)");
        }

        [TestMethod]
        public void Row_ChevronFollowsTheDetails()
        {
            StringAssert.Contains(Vm, "public string Chevron => IsExpanded ? \"▾\" : \"▸\";");
            StringAssert.Contains(Vm, "OnPropertyChanged(nameof(Chevron));");
            StringAssert.Contains(Xaml, "Text=\"{Binding Chevron}\"");
        }

        [TestMethod]
        public void Refresh_SkipsAccountsReadInTheLastDay()
        {
            var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
            var ticked = new List<(string Id, DateTime? UpdatedUtc)>
            {
                ("fresh", now.AddHours(-2)),
                ("old", now.AddDays(-2)),
                ("missing", null),
            };
            CollectionAssert.AreEqual(new[] { "old", "missing" }, Freshness.RefreshTargets(ticked, now));
            var allFresh = new List<(string Id, DateTime? UpdatedUtc)> { ("x", now.AddHours(-1)), ("y", now.AddHours(-23)) };
            CollectionAssert.AreEqual(new[] { "x", "y" }, Freshness.RefreshTargets(allFresh, now), "All recent: refresh them all, so a refresh can always be forced.");
            Assert.IsTrue(Freshness.IsRecent(now.AddHours(-24), now));
            Assert.IsFalse(Freshness.IsRecent(now.AddHours(-24).AddMinutes(-1), now));
            StringAssert.Contains(Vm, "Freshness.RefreshTargets(");
        }

        [TestMethod]
        public void MakeAllAccounts_ListsSetsAndFixUsesThem()
        {
            var vm = Vm;
            StringAssert.Contains(vm, "_sets.Sets.Select(s => new TargetChoiceVm { SetId = s.Id");
            StringAssert.Contains(vm, "L.T(\"like set {0}\", s.Name)");
            StringAssert.Contains(vm, "if (Target?.IsSet == true)");
            StringAssert.Contains(vm, "SetWork((id, key) => !IsExcluded(exclusions, id, key) && (only == null || only(id, key)), forced)");
            StringAssert.Contains(SetsVm, "var live = forced ?? _sets.SetFor(r.AccountId);");
            StringAssert.Contains(vm, "if (row.IsIgnored || !row.IsSelected) { set.SetLeaveAlone(key, true); continue; }");
        }

        [TestMethod]
        public void BottomBar_HasOnePrimaryFixButton()
        {
            var xaml = Xaml;
            StringAssert.Contains(xaml, "<Button DockPanel.Dock=\"Right\" Content=\"{local:T 'FIX'}\" Command=\"{Binding FixCommand}\" Style=\"{StaticResource AccentButton}\"");
            foreach (var gone in new[] { "'FIX IN GAME'", "'FIX TO MY SETTINGS'", "FixInGameCommand", "FixToSetsCommand" })
                Assert.IsFalse(xaml.Contains(gone), gone + " is replaced by the one FIX button.");
            StringAssert.Contains(Vm, "if (ShowMySettings) FixToSets();");
        }

        [TestMethod]
        public void Speed_IsChosenInThePlanNextToStart()
        {
            var xaml = Xaml;
            var plan = Regex.Match(xaml, @"<Border Style=""\{StaticResource Panel\}"" BorderBrush=""\{DynamicResource AttentionForeground\}""\s+Visibility=""\{Binding IsConfirmingFix.*?</Border>", RegexOptions.Singleline).Value;
            StringAssert.Contains(plan, "SelectedItem=\"{Binding Speed}\"");
            StringAssert.Contains(plan, "Command=\"{Binding StartFixCommand}\"");
            Assert.AreEqual(1, Regex.Matches(xaml, @"SelectedItem=""\{Binding Speed\}""").Count, "Speed appears only once, in the plan.");
        }

        [TestMethod]
        public void ListHeader_HasListTableSwitchAndSelectAllInTheList()
        {
            var xaml = Xaml;
            StringAssert.Contains(xaml, "Command=\"{Binding ShowAsListCommand}\"");
            StringAssert.Contains(xaml, "Command=\"{Binding ShowAsTableCommand}\"");
            Assert.IsFalse(xaml.Contains("IsChecked=\"{Binding ShowTable}\""), "Table is a switch, not a check box.");
            var list = xaml.Substring(xaml.IndexOf("Visibility=\"{Binding ShowListView", StringComparison.Ordinal));
            StringAssert.Contains(list.Substring(0, list.IndexOf("ItemsSource=\"{Binding Groups}\"", StringComparison.Ordinal)), "IsChecked=\"{Binding AllSelected}\"");
        }

        [TestMethod]
        public void Name_IsSyncFortniteSettingsEverywhere()
        {
            var main = Repo.Read(Path.Combine(Repo.Client, "MainWindow.xaml"));
            StringAssert.Contains(main, "{local:T 'SYNC FORTNITE SETTINGS…'}");
            StringAssert.Contains(Xaml, "Title=\"{local:T 'Sync Fortnite Settings'}\"");
            StringAssert.Contains(Xaml, "{local:T 'SYNC FORTNITE SETTINGS'}");
            var sources = string.Join("\n", Repo.UiFolders.SelectMany(f => Repo.SourceFiles(f, ".cs", ".xaml")).Select(Repo.Read));
            Assert.IsFalse(Regex.IsMatch(sources, "Compare Fortnite Settings|COMPARE FORTNITE SETTINGS", RegexOptions.IgnoreCase));
        }

        [TestMethod]
        public void Wording_IsShortAndPlain()
        {
            var xaml = Xaml;
            foreach (var now in new[] { "{local:T 'Settings that differ between your accounts.'}", "{local:T 'raw name'}", "{local:T 'Apply to'}", "{local:T 'Value'}", "{local:T 'Lock'}", "{local:T 'HIDE'}", "{local:T 'SHOW'}" })
                StringAssert.Contains(xaml, now);
            foreach (var old in new[] { "'file name'", "'Change on'", "'Use this value'", "'Never change'", "'IGNORE'", "'SHOW AGAIN'", "Lists the Fortnite settings that differ" })
                Assert.IsFalse(xaml.Contains(old), old + " is replaced.");
        }
    }
}
