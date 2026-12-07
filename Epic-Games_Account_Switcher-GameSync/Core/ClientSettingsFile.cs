using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>A struct or object read from the file: its properties in file order.</summary>
    public sealed class PropertyBag : List<KeyValuePair<string, object>>
    {
        public object Get(string name) => this.FirstOrDefault(p => p.Key == name).Value;
    }

    /// <summary>A map property: key/value pairs in file order.</summary>
    public sealed class PropertyMap : List<KeyValuePair<object, object>> { }

    /// <summary>A value this reader does not decode (kept so the rest of the file still reads).</summary>
    public sealed class Unparsed
    {
        public Unparsed(string type, byte[] bytes) { Type = type; Bytes = bytes ?? Array.Empty<byte>(); }
        public string Type { get; }
        public byte[] Bytes { get; }
    }

    /// <summary>One setting of one account, ready for the report.</summary>
    public sealed class FlatSetting
    {
        public string Key { get; set; }
        public string Menu { get; set; }
        public string Section { get; set; }
        public string Label { get; set; }
        public string Value { get; set; }
    }

    /// <summary>
    /// Reads Fortnite's per-account settings: %LOCALAPPDATA%\FortniteGame\Saved\Cloud\&lt;Epic account id&gt;\ClientSettings.Sav.
    /// Fortnite keeps this local copy in step with Epic's cloud copy when the account signs in to the game.
    /// Layout: "ECFD" + 3 x uint32 (version, flag, uncompressed size) + zlib stream. The stream is Unreal tagged properties
    /// (UE 5.4+ tags: name, type tree, size, flags, value) ending with "None". Not encrypted. Read only: never written.
    /// Pure logic (no game, no UI), unit-tested.
    /// </summary>
    public static class ClientSettingsFile
    {
        public const string GameDefault = "Game default";
        private const uint Magic = 0x44464345; // "ECFD"

        public static string CloudFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FortniteGame", "Saved", "Cloud");
        /// <summary>The account's settings file. The id must be a plain folder name (QA #1): never a path out of the Cloud folder.</summary>
        public static string PathFor(string accountId)
        {
            if (!AccountService.IsSafeAccountId(accountId)) throw new InvalidDataException("The account has an unsafe id.");
            return Path.Combine(CloudFolder, accountId, "ClientSettings.Sav");
        }

        // ---------- decode ----------

        public static PropertyBag Decode(byte[] file)
        {
            if (file == null || file.Length < 18 || BitConverter.ToUInt32(file, 0) != Magic) throw new InvalidDataException("Not a Fortnite settings file.");
            var size = BitConverter.ToUInt32(file, 12);
            if (size == 0 || size > 64 * 1024 * 1024) throw new InvalidDataException("Bad settings size.");
            var data = new byte[size];
            using (var z = new ZLibStream(new MemoryStream(file, 16, file.Length - 16), CompressionMode.Decompress))
            {
                int read = 0, n;
                while (read < data.Length && (n = z.Read(data, read, data.Length - read)) > 0) read += n;
                if (read != data.Length) throw new InvalidDataException("Settings file is cut short.");
            }
            return DecodeStream(data);
        }

        /// <summary>Decodes an uncompressed property stream (its header is skipped up to the first property tag).</summary>
        public static PropertyBag DecodeStream(byte[] data)
        {
            var start = FirstTag(data, 0);
            if (start < 0) throw new InvalidDataException("No settings found in the file.");
            var r = new Reader(data) { Pos = start };
            return ReadProps(r, data.Length);
        }

        private sealed class Reader
        {
            public Reader(byte[] d) { D = d; }
            public readonly byte[] D;
            public int Pos;
            public void Need(int n) { if (n < 0 || Pos + n > D.Length) throw new InvalidDataException("Read past the end."); }
            public int I32() { Need(4); var v = BitConverter.ToInt32(D, Pos); Pos += 4; return v; }
            public uint U32() { Need(4); var v = BitConverter.ToUInt32(D, Pos); Pos += 4; return v; }
            public long I64() { Need(8); var v = BitConverter.ToInt64(D, Pos); Pos += 8; return v; }
            public float F32() { Need(4); var v = BitConverter.ToSingle(D, Pos); Pos += 4; return v; }
            public double F64() { Need(8); var v = BitConverter.ToDouble(D, Pos); Pos += 8; return v; }
            public byte U8() { Need(1); return D[Pos++]; }
            public string Str()
            {
                var n = I32();
                if (n == 0) return "";
                if (n < 0)
                {
                    if (n < -1_000_000) throw new InvalidDataException("Bad text length.");
                    Need(-n * 2); var s = Encoding.Unicode.GetString(D, Pos, -n * 2); Pos += -n * 2; return s.TrimEnd('\0');
                }
                if (n > 1_000_000) throw new InvalidDataException("Bad text length.");
                Need(n); var a = Encoding.Latin1.GetString(D, Pos, n); Pos += n; return a.TrimEnd('\0');
            }
        }

        private sealed class TypeName
        {
            public string Name;
            public List<TypeName> Inner = new List<TypeName>();
        }

        private static TypeName ReadType(Reader r, int depth = 0)
        {
            if (depth > 16) throw new InvalidDataException("Type too deep.");
            var t = new TypeName { Name = r.Str() };
            var count = r.I32();
            if (count < 0 || count > 16) throw new InvalidDataException("Bad type.");
            for (int i = 0; i < count; i++) t.Inner.Add(ReadType(r, depth + 1));
            return t;
        }

        /// <summary>True when a property tag ("Name" + "...Property") or the "None" end marker starts at <paramref name="o"/>.</summary>
        private static bool IsTag(byte[] d, int o)
        {
            if (o < 0 || o + 8 > d.Length) return false;
            var n = BitConverter.ToInt32(d, o);
            if (n < 2 || n > 200 || o + 4 + n > d.Length || d[o + 4 + n - 1] != 0) return false;
            for (int i = 0; i < n - 1; i++) { var c = d[o + 4 + i]; if (c <= 32 || c >= 127) return false; }
            if (n == 5 && Encoding.ASCII.GetString(d, o + 4, 4) == "None") return true;
            var p = o + 4 + n;
            if (p + 4 > d.Length) return false;
            var tn = BitConverter.ToInt32(d, p);
            if (tn < 9 || tn > 64 || p + 4 + tn > d.Length || d[p + 4 + tn - 1] != 0) return false;
            return Encoding.ASCII.GetString(d, p + 4, tn - 1).EndsWith("Property", StringComparison.Ordinal);
        }

        private static int FirstTag(byte[] d, int from)
        {
            for (int o = from; o < d.Length - 8; o++) if (IsTag(d, o)) return o;
            return -1;
        }

        private static PropertyBag ReadProps(Reader r, int end)
        {
            var bag = new PropertyBag();
            while (r.Pos < end)
            {
                var name = r.Str();
                if (name == "None") return bag;
                if (name.Length == 0 || name.Length > 200) throw new InvalidDataException("Bad property name.");
                var type = ReadType(r);
                var size = r.I32();
                var flags = r.U8();
                var index = 0;
                if ((flags & 0x01) != 0) index = r.I32();
                if ((flags & 0x02) != 0) { r.Need(16); r.Pos += 16; }
                if ((flags & 0x04) != 0) { var ext = r.U8(); if ((ext & 0x02) != 0) { r.Need(2); r.Pos += 2; } }
                if (size < 0) throw new InvalidDataException("Bad property size.");
                r.Need(size);
                var valueStart = r.Pos;
                var key = index == 0 ? name : name + "[" + index + "]";
                object value;
                if (type.Name == "BoolProperty") value = (flags & 0x10) != 0;
                else
                {
                    try { value = ReadValue(r, valueStart + size, type, name); }
                    catch (Exception) { value = new Unparsed(type.Name, r.D.Skip(valueStart).Take(size).ToArray()); }
                }
                bag.Add(new KeyValuePair<string, object>(key, value));
                r.Pos = valueStart + size;
            }
            return bag;
        }

        private static object ReadValue(Reader r, int end, TypeName t, string name)
        {
            switch (t.Name)
            {
                case "IntProperty": return r.I32();
                case "UInt32Property": return (long)r.U32();
                case "Int64Property": return r.I64();
                case "FloatProperty": return (double)r.F32();
                case "DoubleProperty": return r.F64();
                case "StrProperty":
                case "NameProperty":
                case "EnumProperty": return r.Str();
                case "ByteProperty": return end - r.Pos == 1 ? (object)(int)r.U8() : r.Str();
                case "StructProperty":
                    if (IsTag(r.D, r.Pos)) return ReadProps(r, end);
                    return new Unparsed(t.Name, r.D.Skip(r.Pos).Take(end - r.Pos).ToArray());
                case "ArrayProperty":
                    {
                        var count = r.I32();
                        if (count < 0 || count > 1_000_000) throw new InvalidDataException("Bad array size.");
                        var inner = t.Inner.FirstOrDefault() ?? throw new InvalidDataException("Array without type.");
                        if (inner.Name == "ByteProperty")
                        {
                            r.Need(count);
                            var blob = r.D.Skip(r.Pos).Take(count).ToArray();
                            r.Pos += count;
                            if (name == "PartitionContents" && count > 0)
                            {
                                var at = FirstTag(blob, 0);
                                return at < 0 ? new PropertyBag() : ReadProps(new Reader(blob) { Pos = at }, blob.Length);
                            }
                            return new Unparsed("Bytes", blob);
                        }
                        var list = new List<object>(count);
                        for (int i = 0; i < count; i++) list.Add(ReadElement(r, end, inner));
                        return list;
                    }
                case "MapProperty":
                case "SetProperty":
                    {
                        var isMap = t.Name == "MapProperty";
                        if (t.Inner.Count < (isMap ? 2 : 1)) throw new InvalidDataException("Map without types.");
                        var removed = r.I32();
                        if (removed < 0 || removed > 100_000) throw new InvalidDataException("Bad map.");
                        for (int i = 0; i < removed; i++) ReadElement(r, end, t.Inner[0]);
                        var count = r.I32();
                        if (count < 0 || count > 1_000_000) throw new InvalidDataException("Bad map size.");
                        if (isMap)
                        {
                            var map = new PropertyMap();
                            for (int i = 0; i < count; i++)
                            {
                                var k = ReadElement(r, end, t.Inner[0]);
                                var v = ReadElement(r, end, t.Inner[1]);
                                map.Add(new KeyValuePair<object, object>(k, v));
                            }
                            return map;
                        }
                        var set = new List<object>(count);
                        for (int i = 0; i < count; i++) set.Add(ReadElement(r, end, t.Inner[0]));
                        return set;
                    }
                default:
                    return new Unparsed(t.Name, r.D.Skip(r.Pos).Take(end - r.Pos).ToArray());
            }
        }

        private static readonly Dictionary<string, int> FixedStructs = new Dictionary<string, int>
        {
            ["Guid"] = 16, ["Vector2D"] = 16, ["Vector"] = 24, ["IntPoint"] = 8, ["LinearColor"] = 16, ["Color"] = 4, ["DateTime"] = 8, ["Timespan"] = 8
        };

        private static object ReadElement(Reader r, int end, TypeName t)
        {
            switch (t.Name)
            {
                case "StructProperty":
                    if (IsTag(r.D, r.Pos)) return ReadProps(r, end);
                    var structName = t.Inner.FirstOrDefault()?.Name ?? "";
                    if (FixedStructs.TryGetValue(structName, out var size)) { r.Need(size); var b = r.D.Skip(r.Pos).Take(size).ToArray(); r.Pos += size; return new Unparsed(structName, b); }
                    throw new InvalidDataException("Unknown struct " + structName);
                case "StrProperty":
                case "NameProperty":
                case "EnumProperty": return r.Str();
                case "SoftObjectProperty": { var a = r.Str(); var b = r.Str(); return (a + " " + b).Trim(); }
                case "IntProperty": return r.I32();
                case "UInt32Property": return (long)r.U32();
                case "Int64Property": return r.I64();
                case "FloatProperty": return (double)r.F32();
                case "DoubleProperty": return r.F64();
                case "BoolProperty": return r.U8() != 0;
                case "ByteProperty": return (int)r.U8();
                default: throw new InvalidDataException("Unknown element " + t.Name);
            }
        }

        // ---------- flatten into report rows ----------

        /// <summary>Bookkeeping the game writes for itself (seen-flags, versions, migrations, first values): never a setting.</summary>
        private static readonly Regex Noise = new Regex(
            @"^(b?Initial|Upgraded)|LastSeen|Seen[A-Z]|SeenCount|Tutorial|FriendsRanks|SocialLeaderboard|DefaultVersion|ExperimentVersion|Migrat|LastKnownBestRegion|" +
            @"bHasAvailableAudioInputDevices|ProfileIdentifierString|LastPartyType|AboutShop|UserHUDDefaultMappings|^MouseSensitivity$|^PartitionVersion$|^ResolvingPartitionName$",
            RegexOptions.CultureInvariant);

        /// <summary>True for the game's own bookkeeping (never shown in the report).</summary>
        public static bool IsBookkeeping(string propertyName) => Noise.IsMatch(propertyName ?? "");

        private static readonly Dictionary<string, (string Menu, string Section, string Label)> Known = new Dictionary<string, (string, string, string)>
        {
            ["MouseSensitivityX"] = ("Keyboard and mouse", "Sensitivity", "X-axis sensitivity"),
            ["MouseSensitivityY"] = ("Keyboard and mouse", "Sensitivity", "Y-axis sensitivity"),
            ["TargetingSlow"] = ("Keyboard and mouse", "Sensitivity", "Targeting sensitivity"),
            ["ScopedSlow"] = ("Keyboard and mouse", "Sensitivity", "Scope sensitivity"),
            ["HUDScale"] = ("HUD", "General", "HUD scale"),
            ["DamageNumbersScale"] = ("HUD", "General", "Damage numbers scale"),
            ["FOVMinimum"] = ("Game", "Camera", "Field of view minimum"),
            ["FOVMaximum"] = ("Game", "Camera", "Field of view maximum"),
            ["SelectedSubregionId"] = ("Game", "Region", "Matchmaking region"),
            ["ControllerPlatform"] = ("Controller", "General", "Controller type"),
        };

        public static List<FlatSetting> Flatten(PropertyBag root)
        {
            var output = new List<FlatSetting>();
            if (root == null) return output;
            foreach (var p in root)
            {
                if (Noise.IsMatch(p.Key)) continue;
                switch (p.Key)
                {
                    case "UserBindingsPerSubGame":
                        if (p.Value is PropertyMap subGames)
                            foreach (var sg in subGames)
                                if (sg.Value is PropertyBag sgBag && sgBag.Get("UserActionBindings") is List<object> binds)
                                    AddBindings(output, "Keyboard Controls", SubGameName(MapKey(sg.Key)), "kbd|" + MapKey(sg.Key), binds);
                        break;
                    case "CustomGamepadActionBindings":
                        if (p.Value is List<object> pad) AddBindings(output, "Controller", "Buttons", "pad", pad);
                        break;
                    case "CustomHUDLayoutData":
                        if (p.Value is List<object> layouts && layouts.Count > 0)
                            Add(output, "hud|layout", "HUD", "Layout", "Custom HUD layout", "Custom (" + ShortHash(Describe(p.Value)) + ")");
                        break;
                    case "UserHUDVisibiltyMappings":
                        if (p.Value is PropertyMap hud)
                            foreach (var kv in hud)
                                Add(output, "hud|show|" + MapKey(kv.Key), "HUD", "Shown on screen", HudLabel(MapKey(kv.Key)), Format(kv.Value));
                        break;
                    case "UserHUDQuickbarSlotPreferredItemTypes":
                        if (p.Value is PropertyMap slots)
                            foreach (var kv in slots)
                                Add(output, "hud|slot|" + MapKey(kv.Key), "Game", "Quickbar", "Preferred item in slot " + MapKey(kv.Key), Format(kv.Value));
                        break;
                    case "BusNameVolumesMap":
                        if (p.Value is PropertyMap buses)
                            foreach (var kv in buses)
                                Add(output, "audio|" + MapKey(kv.Key), "Audio", "Volume", Humanize(Regex.Replace(MapKey(kv.Key), "^CB_Slider_", "")) + " volume", Format(kv.Value));
                        break;
                    case "SettingRecordPartitionSchemas":
                        if (p.Value is List<object> parts)
                            foreach (var part in parts.OfType<PropertyBag>())
                            {
                                var partName = (part.Get("ResolvingPartitionName") as string) ?? "";
                                if (part.Get("PartitionContents") is PropertyBag contents)
                                    Walk(output, "part|" + partName, "Other modes", Humanize(Regex.Replace(Regex.Replace(partName, "Partition$", ""), "^Fort", "")), null, contents);
                            }
                        break;
                    default:
                        if (Known.TryGetValue(p.Key, out var known)) { Add(output, p.Key, known.Menu, known.Section, known.Label, Format(p.Value)); break; }
                        Walk(output, p.Key, MenuFor(p.Key), "General", Humanize(p.Key), p.Value);
                        break;
                }
            }
            return output;
        }

        private static void Walk(List<FlatSetting> output, string key, string menu, string section, string label, object value)
        {
            switch (value)
            {
                case PropertyBag bag:
                    foreach (var p in bag)
                        if (!Noise.IsMatch(p.Key)) Walk(output, key + "." + p.Key, menu, section, Join(label, Humanize(p.Key)), p.Value);
                    break;
                case PropertyMap map:
                    foreach (var kv in map) Walk(output, key + "." + MapKey(kv.Key), menu, section, Join(label, Humanize(MapKey(kv.Key))), kv.Value);
                    break;
                case List<object> list when list.Any(x => x is PropertyBag || x is PropertyMap || x is List<object>):
                    for (int i = 0; i < list.Count; i++) Walk(output, key + "[" + i + "]", menu, section, Join(label, "#" + (i + 1)), list[i]);
                    break;
                default:
                    Add(output, key, menu, section, label, Format(value));
                    break;
            }
        }

        private static string Join(string a, string b) => string.IsNullOrEmpty(a) ? b : a + " › " + b;

        private static void AddBindings(List<FlatSetting> output, string menu, string section, string keyPrefix, List<object> bindings)
        {
            var seen = new Dictionary<string, int>();
            foreach (var b in bindings.OfType<PropertyBag>())
            {
                var action = b.Get("ActionName") as string;
                if (string.IsNullOrWhiteSpace(action)) continue;
                var reverse = b.Get("InputScale") is double s && s < 0;
                var sub = menu == "Controller" ? SubGameName(b.Get("SubGameUsedIn") as string) : section;
                var baseKey = keyPrefix + "|" + (menu == "Controller" ? (b.Get("SubGameUsedIn") as string ?? "") + "|" : "") + action + (reverse ? "|rev" : "");
                seen[baseKey] = seen.TryGetValue(baseKey, out var c) ? c + 1 : 1;
                var key = seen[baseKey] == 1 ? baseKey : baseKey + "|" + seen[baseKey];
                var label = Humanize(action) + (reverse ? " (reverse)" : "") + (seen[baseKey] == 1 ? "" : " #" + seen[baseKey]);
                var slots = new[] { KeyName(b.Get("KeyBind1")), KeyName(b.Get("KeyBind2")) };
                var keys = slots.Where(k => !string.IsNullOrEmpty(k)).ToList();
                // Keyboard: the two key boxes stay apart ("- / X" = only the second box), so either box counts.
                var value = menu == "Controller" ? (keys.Count == 0 ? "Not bound" : string.Join(" / ", keys)) : KeySlots.Format(slots);
                Add(output, key, menu, menu == "Controller" ? sub : section, label, value);
            }
        }

        private static string KeyName(object bind)
        {
            var name = (bind as PropertyBag)?.Get("KeyName") as string;
            return string.IsNullOrWhiteSpace(name) || name == "None" ? null : name.Replace("Gamepad_", "").Replace('_', ' ');
        }

        private static void Add(List<FlatSetting> output, string key, string menu, string section, string label, string value)
        {
            if (value == null) return;
            output.Add(new FlatSetting { Key = key, Menu = menu, Section = section, Label = label, Value = value });
        }

        private static string MenuFor(string name)
        {
            if (Regex.IsMatch(name, "Volume|Audio|VoiceChat|Licensed|Subtitle", RegexOptions.IgnoreCase)) return "Audio";
            if (Regex.IsMatch(name, "HUD|DamageNumbers|HitFeedback|Reticle", RegexOptions.IgnoreCase)) return "HUD";
            if (Regex.IsMatch(name, "Gamepad|Gyro|Controller|Motion|DeadZone|LookStick", RegexOptions.IgnoreCase)) return "Controller";
            if (Regex.IsMatch(name, "Mouse|Sensitivity|Slow", RegexOptions.IgnoreCase)) return "Keyboard and mouse";
            return "Game";
        }

        private static string SubGameName(string raw)
        {
            var s = StripEnum(raw ?? "");
            switch (s)
            {
                case "Athena": return "Battle Royale";
                case "Invalid": case "": return "All modes";
                case "Campaign": return "Save the World";
                default: return Humanize(s);
            }
        }

        private static string HudLabel(string tag)
        {
            var parts = (tag ?? "").Split('.').Where(x => x.Length > 0 && x != "HUD").Select(Humanize);
            return string.Join(" › ", parts);
        }

        /// <summary>Map keys are usually text; struct keys (like {TagName: HUD.Minimap}) use their single value.</summary>
        private static string MapKey(object key)
        {
            if (key is PropertyBag bag && bag.Count == 1) return Convert.ToString(bag[0].Value, CultureInfo.InvariantCulture);
            return key is PropertyBag ? Describe(key) : Convert.ToString(key, CultureInfo.InvariantCulture);
        }

        public static string Format(object value)
        {
            switch (value)
            {
                case null: return null;
                case bool b: return b ? "On" : "Off";
                case double d: return d.ToString("0.####", CultureInfo.InvariantCulture);
                case float f: return ((double)f).ToString("0.####", CultureInfo.InvariantCulture);
                case string s: return s.Contains("::") ? Humanize(StripEnum(s)) : s;
                case Unparsed u: return u.Bytes.Length == 0 ? "-" : "Data (" + ShortHash(Convert.ToBase64String(u.Bytes)) + ")";
                case List<object> list: return list.Count == 0 ? "None" : string.Join(", ", list.Select(Format));
                case PropertyBag _:
                case PropertyMap _: return "Data (" + ShortHash(Describe(value)) + ")";
                default: return Convert.ToString(value, CultureInfo.InvariantCulture);
            }
        }

        private static string StripEnum(string s) { var i = s.LastIndexOf("::", StringComparison.Ordinal); return i < 0 ? s : s.Substring(i + 2); }

        /// <summary>"bGameplayContinuousFireEnabled" -> "Gameplay Continuous Fire Enabled".</summary>
        public static string Humanize(string name)
        {
            if (string.IsNullOrEmpty(name)) return name ?? "";
            var s = Regex.IsMatch(name, "^b[A-Z]") ? name.Substring(1) : name;
            s = s.Replace('_', ' ');
            s = Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        private static string Describe(object value)
        {
            switch (value)
            {
                case PropertyBag bag: return "{" + string.Join(",", bag.Select(p => p.Key + "=" + Describe(p.Value))) + "}";
                case PropertyMap map: return "{" + string.Join(",", map.Select(p => Describe(p.Key) + ":" + Describe(p.Value))) + "}";
                case List<object> list: return "[" + string.Join(",", list.Select(Describe)) + "]";
                case Unparsed u: return Convert.ToBase64String(u.Bytes);
                default: return Format(value) ?? "";
            }
        }

        private static string ShortHash(string text)
        {
            var h = SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""));
            return Convert.ToHexString(h, 0, 3).ToLowerInvariant();
        }

        // ---------- readings ----------

        /// <summary>Reads one account's file into a reading for the report. Null when the file is missing.</summary>
        public static AccountReading ReadAccount(string accountId, string accountName, string path = null)
        {
            path = path ?? PathFor(accountId);
            if (!File.Exists(path)) return null;
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream()) { fs.CopyTo(ms); bytes = ms.ToArray(); }
            var when = File.GetLastWriteTimeUtc(path);
            return ToReading(accountId, accountName, Flatten(Decode(bytes)), when);
        }

        public static AccountReading ToReading(string accountId, string accountName, IEnumerable<FlatSetting> settings, DateTime fileUtc)
        {
            var reading = new AccountReading { AccountId = accountId, AccountName = accountName, UpdatedUtc = fileUtc };
            foreach (var s in settings ?? Enumerable.Empty<FlatSetting>())
                reading.Settings[s.Key] = new SettingValue { Menu = s.Menu, Section = s.Section, Label = s.Label, Value = s.Value, ReadUtc = fileUtc };
            return reading;
        }

        /// <summary>
        /// The game only stores settings that were changed, so a setting missing from one account's file is at its game
        /// default. Adds those as "Game default" so the report compares like with like.
        /// </summary>
        public static void FillDefaults(IList<AccountReading> readings)
        {
            if (readings == null) return;
            var all = new Dictionary<string, SettingValue>();
            foreach (var r in readings) foreach (var kv in r.Settings) if (!all.ContainsKey(kv.Key)) all[kv.Key] = kv.Value;
            foreach (var r in readings)
                foreach (var kv in all)
                    if (!r.Settings.ContainsKey(kv.Key))
                        r.Settings[kv.Key] = new SettingValue { Menu = kv.Value.Menu, Section = kv.Value.Section, Label = kv.Value.Label, Value = GameDefault, ReadUtc = r.UpdatedUtc };
        }
    }
}
