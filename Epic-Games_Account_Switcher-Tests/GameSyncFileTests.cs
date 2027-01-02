using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Epic_Games_Account_Switcher_GameSync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Epic_Games_Account_Switcher_Tests
{
    [TestClass]
    public class GameSyncFileTests
    {

        [TestMethod]
        public async System.Threading.Tasks.Task RunGuard_StopsOfflineOrUnsignedProfilesAndCancelsWhilePaused()
        {
            var accounts = new[] { new Epic_Games_Account_Switcher_Globals.Account("a", "Player A") };
            Assert.IsNotNull(AccountPause.BlockReason(false, accounts, _ => false));
            StringAssert.Contains(AccountPause.BlockReason(true, accounts, id => id == "a"), "Player A");
            Assert.IsNull(AccountPause.BlockReason(true, accounts, _ => false));
            var pause = new AccountPause { Requested = true };
            using var stop = new System.Threading.CancellationTokenSource();
            var waiting = pause.WaitAsync(_ => { }, stop.Token);
            Assert.IsFalse(waiting.IsCompleted);
            stop.Cancel();
            try { await waiting; Assert.Fail("Stop must interrupt pause."); }
            catch (OperationCanceledException) { }
            pause.Requested = false;
            await pause.WaitAsync(_ => Assert.Fail("Already resumed."), System.Threading.CancellationToken.None);
        }

        [TestMethod]
        public void Scope_OnlySelectedProfilesAndReadOnlyReferenceContribute()
        {
            const string key = "kbd|ESubGame::Athena|MoveForward";
            AccountReading Profile(string id, string value) => ClientSettingsFile.ToReading(id, id,
                new[] { new FlatSetting { Key = key, Label = "Move Forward", Value = value } }, DateTime.UtcNow);
            Assert.AreEqual("70%", InGameFix.ShownInGame("audio|CB_Slider_Music", "0.7", null));
            Assert.AreEqual("Move Backward", InGameFix.GameRow(key + "|rev", null)?.Row);
            Assert.AreEqual("Move Left", InGameFix.GameRow("kbd|ESubGame::Athena|MoveRight|rev", null)?.Row);
            var all = new[] { Profile("a", "W"), Profile("b", "W / -"), Profile("c", "- / W") };
            var selected = new HashSet<string> { "a", "b" };
            Assert.AreEqual(0, SettingsCompare.Compare(SettingsCompare.Scope(all, selected, null), selected).Count);
            var diff = SettingsCompare.Compare(SettingsCompare.Scope(all, selected, "c"), selected).Single();
            Assert.AreEqual("- / W", SettingsCompare.TargetOf(diff, null, "c"));
            Assert.AreEqual(2, SettingsCompare.ToChange(diff, "- / W").Count);
            Assert.IsFalse(diff.Values.Single(v => v.AccountId == "c").IsIncluded);
        }

        [TestMethod]
        public void Rank_RequiresMatchingProfileAndDistinguishesNoPlacement()
        {
            var id = new string('a', 32);
            string Entry(string owner, string mode, int played) =>
                "HabaneroProgress: {LastUpdatedTime: '2026-01-01' / GameId: 'fortnite', AccountId: '" + owner +
                "' / HabaneroType: '" + mode + "' / TrackGUID: 'demo' / Games Played '" + played + "' / Current rank: 5 }";
            var ranks = Epic_Games_Account_Switcher_Globals.FortniteRanks.RanksIn(new[] { Entry(id, "ranked-br", 3), Entry(id, "ranked-zb", -1) +
                Entry(new string('b', 32), "ranked-br", 4) }, new HashSet<string> { id });
            Assert.AreEqual(1, ranks.Count);
            StringAssert.Contains(ranks[id], "Battle Royale · Rank 5");
            StringAssert.Contains(ranks[id], "Zero Build · No placement recorded");
        }

        private sealed class T
        {
            public string Name; public T[] Inner;
            public T(string name, params T[] inner) { Name = name; Inner = inner; }
        }

        private static void Str(BinaryWriter w, string s) { var b = Encoding.ASCII.GetBytes(s + "\0"); w.Write(b.Length); w.Write(b); }
        private static void Type(BinaryWriter w, T t) { Str(w, t.Name); w.Write(t.Inner.Length); foreach (var i in t.Inner) Type(w, i); }

        private static void Prop(BinaryWriter w, string name, T type, byte[] value, byte flags = 0)
        {
            Str(w, name); Type(w, type); w.Write(value.Length); w.Write(flags); w.Write(value);
        }

        private static byte[] Bytes(Action<BinaryWriter> write) { using (var ms = new MemoryStream()) using (var w = new BinaryWriter(ms)) { write(w); w.Flush(); return ms.ToArray(); } }
        private static void End(BinaryWriter w) => Str(w, "None");

        private static readonly T Float = new T("FloatProperty");
        private static readonly T Bool = new T("BoolProperty");
        private static readonly T Name = new T("NameProperty");
        private static T Enum(string e) => new T("EnumProperty", new T(e, new T("/Script/FortniteGame")), new T("ByteProperty"));
        private static T Struct(string s) => new T("StructProperty", new T(s, new T("/Script/FortniteGame")));

        private static byte[] Binding(string action, string key1, string key2, float scale) => Bytes(w =>
        {
            Prop(w, "ActionName", Name, Bytes(v => Str(v, action)));
            Prop(w, "KeyBind1", Struct("Key"), Bytes(v => { Prop(v, "KeyName", Name, Bytes(x => Str(x, key1))); End(v); }));
            Prop(w, "KeyBind2", Struct("Key"), Bytes(v => { Prop(v, "KeyName", Name, Bytes(x => Str(x, key2))); End(v); }));
            Prop(w, "InputScale", Float, BitConverter.GetBytes(scale));
            End(w);
        });

        private static byte[] BuildFile(string pushToTalk, float music, float hud, bool autoPickup, bool withMusic = true, string pushToTalk2 = "None")
        {
            var stream = Bytes(w =>
            {
                w.Write(new byte[] { 0xE9, 0x9D, 0x18, 0xA2, 1, 2, 3, 4, 0, 0, 0, 0 });
                Prop(w, "HUDScale", Float, BitConverter.GetBytes(hud));
                Prop(w, "InitialHUDScale", Float, BitConverter.GetBytes(0.5f));
                Prop(w, "bAutoPickupWeaponsConsolePC", Bool, new byte[0], (byte)(autoPickup ? 0x10 : 0));
                Prop(w, "HitFeedbackMode", Enum("EHitFeedbackMode"), Bytes(v => Str(v, "EHitFeedbackMode::HitAndIcon")));
                if (withMusic)
                    Prop(w, "BusNameVolumesMap", new T("MapProperty", Name, Float), Bytes(v => { v.Write(0); v.Write(1); Str(v, "CB_Slider_Music"); v.Write(music); }));
                var binds = new[] { Binding("PushToTalk", pushToTalk, pushToTalk2, 1f), Binding("MoveForward", "W", "Up", 1f), Binding("MoveForward", "S", "Down", -1f) };
                var array = Bytes(v => { v.Write(binds.Length); foreach (var b in binds) v.Write(b); });
                var bindings = Bytes(v => { Prop(v, "UserActionBindings", new T("ArrayProperty", Struct("FortActionKeyMapping")), array); End(v); });
                Prop(w, "UserBindingsPerSubGame", new T("MapProperty", Enum("ESubGame"), Struct("FortUserActionBindings")),
                    Bytes(v => { v.Write(0); v.Write(1); Str(v, "ESubGame::Athena"); v.Write(bindings); }));
                End(w);
            });
            using (var ms = new MemoryStream())
            {
                ms.Write(Encoding.ASCII.GetBytes("ECFD"));
                ms.Write(BitConverter.GetBytes(0xF619u));
                ms.Write(BitConverter.GetBytes(1u));
                ms.Write(BitConverter.GetBytes((uint)stream.Length));
                using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true)) z.Write(stream);
                return ms.ToArray();
            }
        }

        private static Dictionary<string, FlatSetting> Flat(byte[] file) => ClientSettingsFile.Flatten(ClientSettingsFile.Decode(file)).ToDictionary(s => s.Key);

        [TestMethod]
        public void File_DecodesEverySettingKind()
        {
            var flat = Flat(BuildFile("T", 0.7f, 0.6f, true));
            Assert.AreEqual("0.6", flat["HUDScale"].Value);
            Assert.AreEqual("HUD scale", flat["HUDScale"].Label);
            Assert.AreEqual("HUD", flat["HUDScale"].Menu);
            Assert.AreEqual("On", flat["bAutoPickupWeaponsConsolePC"].Value, "Bool values live in the tag flags.");
            Assert.AreEqual("Auto Pickup Weapons Console PC", flat["bAutoPickupWeaponsConsolePC"].Label);
            Assert.AreEqual("Hit And Icon", flat["HitFeedbackMode"].Value);
            Assert.AreEqual("0.7", flat["audio|CB_Slider_Music"].Value);
            Assert.AreEqual("Music volume", flat["audio|CB_Slider_Music"].Label);
            Assert.AreEqual("Audio", flat["audio|CB_Slider_Music"].Menu);
        }

        [TestMethod]
        public void File_KeybindsAreKeyedByActionNotPosition()
        {
            var flat = Flat(BuildFile("LeftAlt", 0.7f, 0.6f, true));
            var ptt = flat["kbd|ESubGame::Athena|PushToTalk"];
            Assert.AreEqual("LeftAlt", ptt.Value);
            Assert.AreEqual("Keyboard Controls", ptt.Menu);
            Assert.AreEqual("Battle Royale", ptt.Section);
            Assert.AreEqual("Push To Talk", ptt.Label);
            Assert.AreEqual("W / Up", flat["kbd|ESubGame::Athena|MoveForward"].Value);
            Assert.AreEqual("S / Down", flat["kbd|ESubGame::Athena|MoveForward|rev"].Value);
            Assert.AreEqual("Move Forward (reverse)", flat["kbd|ESubGame::Athena|MoveForward|rev"].Label);
        }

        [TestMethod]
        public void File_GameBookkeepingIsNeverReported()
        {
            var flat = Flat(BuildFile("T", 0.7f, 0.6f, true));
            Assert.IsFalse(flat.Keys.Any(k => k.Contains("Initial")), "Initial* values are the game's own bookkeeping.");
        }

        [TestMethod]
        public void File_RejectsOtherFiles()
        {
            Assert.ThrowsException<InvalidDataException>(() => ClientSettingsFile.Decode(Encoding.ASCII.GetBytes("not a settings file at all")));
            Assert.ThrowsException<InvalidDataException>(() => ClientSettingsFile.Decode(null));
        }

        [TestMethod]
        public void Compare_TwoAccountsFromFiles_MissingMeansGameDefault()
        {
            var dir = Path.Combine(Path.GetTempPath(), "egas_cs_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var a = Path.Combine(dir, "a.Sav"); File.WriteAllBytes(a, BuildFile("T", 0.7f, 0.6f, true));
                var b = Path.Combine(dir, "b.Sav"); File.WriteAllBytes(b, BuildFile("LeftAlt", 0.7f, 0.6f, false, withMusic: false));
                var readings = new List<AccountReading> { ClientSettingsFile.ReadAccount("a", "Player-A", a), ClientSettingsFile.ReadAccount("b", "Player-B", b) };
                ClientSettingsFile.FillDefaults(readings);
                var diffs = SettingsCompare.Compare(readings).ToDictionary(d => d.Key);

                Assert.AreEqual(3, diffs.Count, "Only push to talk, auto pickup and music differ: " + string.Join(", ", diffs.Keys));
                CollectionAssert.AreEquivalent(new[] { "T", "LeftAlt" }, diffs["kbd|ESubGame::Athena|PushToTalk"].DistinctValues);
                Assert.IsFalse(diffs["kbd|ESubGame::Athena|PushToTalk"].HasMajority, "Two accounts, two values: the user picks.");
                Assert.AreEqual(ClientSettingsFile.GameDefault, diffs["audio|CB_Slider_Music"].Values.Single(v => v.AccountId == "b").Value);
                Assert.IsTrue(diffs.Values.All(d => d.Values.All(v => v.IsRead)), "Files are complete: nothing is 'Not read'.");

                var todo = SettingsCompare.BuildTodo(diffs.Values, null, new Dictionary<string, string> { ["kbd|ESubGame::Athena|PushToTalk"] = "T" }, readings[1]);
                Assert.AreEqual("LeftAlt", todo.Single(t => t.Key == "kbd|ESubGame::Athena|PushToTalk").From);
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [TestMethod]
        public void File_KeyOnlyInSecondBoxKeepsItsPlace()
        {
            var flat = Flat(BuildFile("None", 0.7f, 0.6f, true, pushToTalk2: "T"));
            Assert.AreEqual("- / T", flat["kbd|ESubGame::Athena|PushToTalk"].Value);
            CollectionAssert.AreEqual(new string[] { null, "T" }, KeySlots.Parse("- / T"));
            Assert.AreEqual("Not bound", Flat(BuildFile("None", 0.7f, 0.6f, true))["kbd|ESubGame::Athena|PushToTalk"].Value);
        }

        [TestMethod]
        public void Snapshots_KeepTheLastScanWhenTheGameFileIsGone()
        {
            var dir = Path.Combine(Path.GetTempPath(), "egas_snap_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var game = Path.Combine(dir, "ClientSettings.Sav");
                var copies = Path.Combine(dir, "snapshots");
                File.WriteAllBytes(game, BuildFile("T", 0.7f, 0.6f, true));
                var first = SettingsSnapshots.Read("abc123", "Player-A1", game, copies);
                Assert.IsFalse(first.IsKeptCopy);
                Assert.IsTrue(File.Exists(Path.Combine(copies, "abc123.sav")), "a copy is kept");

                File.Delete(game);
                var kept = SettingsSnapshots.Read("abc123", "Player-A1", game, copies);
                Assert.IsNotNull(kept, "the kept copy stands in");
                Assert.IsTrue(kept.IsKeptCopy);
                Assert.AreEqual("T", kept.Settings["kbd|ESubGame::Athena|PushToTalk"].Value);

                Assert.IsNull(SettingsSnapshots.Read("..\\evil", "X", game, copies), "an unsafe id is never a path");
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [TestMethod]
        public void File_MissingFileGivesNoReading()
        {
            Assert.IsNull(ClientSettingsFile.ReadAccount("x", "X", Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".Sav")));
        }

        [TestMethod]
        public void File_RealFilesOnThisPcDecode()
        {
            var cloud = ClientSettingsFile.CloudFolder;
            var files = Directory.Exists(cloud) ? Directory.GetFiles(cloud, "ClientSettings.Sav", SearchOption.AllDirectories) : new string[0];
            if (files.Length == 0) Assert.Inconclusive("No Fortnite settings files on this PC.");
            foreach (var f in files)
            {
                var root = ClientSettingsFile.Decode(File.ReadAllBytes(f));
                Assert.IsTrue(root.Count > 10, "Too few settings in " + f);
                var undecoded = root.Where(p => p.Value is Unparsed && !ClientSettingsFile.IsBookkeeping(p.Key)).Select(p => p.Key).ToList();
                Assert.AreEqual(0, undecoded.Count, "Undecoded setting in " + f + ": " + string.Join(", ", undecoded));
                var flat = ClientSettingsFile.Flatten(root);
                Assert.IsTrue(flat.Any(s => s.Menu == "Keyboard Controls" || s.Menu == "Controller"), "No controls in " + f);
                Assert.AreEqual(flat.Count, flat.Select(s => s.Key).Distinct().Count(), "Duplicate keys in " + f);
            }
        }

        private const string Log =
            "Log file open, 12/04/26 14:03:22\n" +
            "LogWindows: Enabling Tpause support\n" +
            "[2026.12.04-12.04.01:100][  1]LogOnlineCloud: Verbose: MCP: EnumerateUserFiles request complete. url=https://mcp-gc.live.fngw.ol.epicgames.com/fortnite/api/cloudstorage/user/0123456789abcdef0123456789abcdef code=200\n" +
            "[2026.12.04-12.04.01:200][  1]LogOnlineAccount: [OnlineAccount.Login.DownloadingClientSettings:index=2:uid=0][step_started]\n";

        [TestMethod]
        public void Log_ReadsOpenTimeAccountAndProgress()
        {
            var s = FortniteLog.Parse(Log);
            Assert.AreEqual(new DateTime(2026, 12, 4, 14, 3, 22), s.OpenedLocal);
            Assert.AreEqual("0123456789abcdef0123456789abcdef", s.AccountId);
            Assert.IsFalse(s.SettingsLoaded);

            var loaded = FortniteLog.Parse(Log + "[..]LogOnlineAccount: [OnlineAccount.Login.DownloadingClientSettings:index=2:uid=0][step_succeeded] StepContext=[...]\n");
            Assert.IsTrue(loaded.SettingsLoaded);
            Assert.IsFalse(loaded.SettingsFailed);

            var saving = FortniteLog.Parse(Log + "LogOnlineCloud: Verbose: MCP: [v2/main][] Starting compression for file 'ClientSettings.Sav'\n");
            Assert.IsTrue(saving.SettingsSaving);
            var saved = FortniteLog.Parse(Log + "Starting compression for file 'ClientSettings.Sav'\nWrite Task Complete: ClientSettings.Sav\n");
            Assert.IsFalse(saved.SettingsSaving);

            Assert.IsTrue(FortniteLog.Parse(Log + "[OnlineAccount.Login.DownloadingClientSettings:index=2:uid=0][step_failed]\n").SettingsFailed);
        }

        [TestMethod]
        public void Log_FromAnEarlierRunNeverCounts()
        {
            var s = FortniteLog.Parse(Log);
            Assert.IsTrue(FortniteLog.IsFromRunStartedAfter(s, new DateTime(2026, 12, 4, 14, 3, 0)));
            Assert.IsFalse(FortniteLog.IsFromRunStartedAfter(s, new DateTime(2026, 12, 4, 14, 10, 0)), "A log opened before this launch is from the previous run.");
            Assert.IsFalse(FortniteLog.IsFromRunStartedAfter(FortniteLog.Parse(""), DateTime.Now));
        }

        [TestMethod]
        public void Log_RealLogOnThisPcParses()
        {
            var text = FortniteLog.ReadText();
            if (string.IsNullOrEmpty(text)) Assert.Inconclusive("No Fortnite log on this PC.");
            var s = FortniteLog.Parse(text);
            Assert.IsNotNull(s.OpenedLocal, "First line should give the open time.");
        }
    }
}
