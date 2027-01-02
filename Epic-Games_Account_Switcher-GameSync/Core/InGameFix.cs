using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Epic_Games_Account_Switcher_Globals;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_GameSync
{
    public enum FixKind { Toggle, Choice, Number, Key }

    public sealed class FixStep
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Tab { get; set; }
        public string RowLabel { get; set; }
        public string Hint { get; set; }
        public FixKind Kind { get; set; }
        public string TargetText { get; set; }
        public double? TargetNumber { get; set; }
        public double? CurrentNumber { get; set; }
        public string[] Keys { get; set; }
        public bool ClearFirst { get; set; }
        public bool Confirmed { get; set; }
        public string To { get; set; }
        public string From { get; set; }
    }

    public enum FixOutcome { Fixed, AlreadyRight, Skipped, NotFound, Failed, Undone }

    public sealed class FixResult
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        public string From { get; set; }
        public string To { get; set; }
        public string Key { get; set; }
        public string Label { get; set; }
        public FixOutcome Outcome { get; set; }
        public string Detail { get; set; }
    }

    public sealed class LearnedRow
    {
        public string Tab { get; set; }
        public string Row { get; set; }
        public double? Scale { get; set; }
        public string Unit { get; set; }
        public int? Decimals { get; set; }
        public List<string> Options { get; set; }
        public List<string> NotRows { get; set; } = new List<string>();
    }

    public sealed class ShownFormat
    {
        public double Scale { get; set; } = 1;
        public string Unit { get; set; } = "";
        public int Decimals { get; set; } = 1;
        public double? Min => string.IsNullOrEmpty(Unit) ? (double?)null : 0;
        public double? Max => Unit == "%" ? 100 : (double?)null;
        public string Number(double shown) => shown.ToString(Decimals > 0 ? "0." + new string('0', Decimals) : "0", CultureInfo.InvariantCulture);
    }

    public sealed class LearnedMap
    {
        public Dictionary<string, LearnedRow> Rows { get; set; } = new Dictionary<string, LearnedRow>();
        public Dictionary<string, string> Defaults { get; set; } = new Dictionary<string, string>();

        public static string DefaultPath => Path.Combine(Globals.UserDataFolder, "GameSync", "ingame-map.json");

        private bool _saveBlocked;

        public static LearnedMap Load(string path = null)
        {
            path = path ?? DefaultPath;
            try { return File.Exists(path) ? JsonConvert.DeserializeObject<LearnedMap>(File.ReadAllText(path)) ?? new LearnedMap() : new LearnedMap(); }
            catch (Exception ex)
            {
                Globals.WriteToLog("[GAMESYNC] Learned settings map unreadable; starting empty", ex);
                return new LearnedMap { _saveBlocked = !UnreadableFile.Preserve(path) };
            }
        }

        public void Save(string path = null)
        {
            path = path ?? DefaultPath;
            if (_saveBlocked && File.Exists(path)) { Globals.WriteToLog("[GAMESYNC] Learned settings map not saved: the unreadable file on disk could not be kept"); return; }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not save the learned settings map", ex); }
        }
    }

    public static class InGameFix
    {
        public static readonly string[] Tabs =
        {
            "VIDEO", "AUDIO", "COMMUNICATION", "GAME", "GAME UI", "TOUCH AND MOTION", "MOUSE AND KEYBOARD",
            "KEYBOARD CONTROLS", "CONTROLLER", "CONTROLLER MAPPING", "ACCOUNT AND PRIVACY"
        };
        public const string NeverOpenTab = "ACCOUNT AND PRIVACY";

        public const string KeyMode = "ESubGame::Athena";

        public static readonly Regex Denylist = new Regex(
            @"\b(PURCHASE|REFUND|RETURN|BUY|DELETE|SIGN ?OUT|LOG ?OUT|V-?BUCKS|REDEEM|GIFT|REPORT|BLOCK|UNFRIEND|CONFIRM PURCHASE)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static readonly Regex KnownSettingNames = new Regex(
            @"^\W*TURBO\s?DELETE(\s+IN(\s+CREATIVE(\s+\w*)?)?)?\W*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsDenied(string text) => text != null && Denylist.IsMatch(text) && !KnownSettingNames.IsMatch(text);

        private static readonly Dictionary<string, (string Tab, string Row, double? Scale)> Seeds = new Dictionary<string, (string, string, double?)>
        {
            ["bInvertedPitchForFightersMouse"] = ("MOUSE AND KEYBOARD", "Invert Fighter Mouse Controls", null),
            ["MouseSensitivityX"] = ("MOUSE AND KEYBOARD", "X-Axis Sensitivity", 400),
            ["MouseSensitivityY"] = ("MOUSE AND KEYBOARD", "Y-Axis Sensitivity", 400),
            ["TargetingSlow"] = ("MOUSE AND KEYBOARD", "Targeting Sensitivity", 100),
            ["ScopedSlow"] = ("MOUSE AND KEYBOARD", "Scope Sensitivity", 100),
        };

        private static readonly Dictionary<string, string> ActionRows = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["MoveForward"] = "Move Forward", ["MoveForward|rev"] = "Move Backward",
            ["MoveRight"] = "Move Right", ["MoveRight|rev"] = "Move Left",
            ["AutoRun"] = "Auto Run", ["Crouch"] = "Crouch", ["Sprint"] = "Sprint", ["Jump"] = "Jump",
        };

        private static readonly Regex MouseKey = new Regex("Mouse|Wheel|Gamepad|Thumb|Touch", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsMouseKey(string key) => key != null && MouseKey.IsMatch(key);

        public static (string Tab, string Row)? GameRow(string key, LearnedMap learned)
        {
            if (key != null && learned != null && learned.Rows.TryGetValue(key, out var row) && !string.IsNullOrWhiteSpace(row.Row)) return (row.Tab, row.Row);
            if (key != null && Seeds.TryGetValue(key, out var s)) return (s.Tab, s.Row);
            const string prefix = "kbd|" + KeyMode + "|";
            if (key != null && key.StartsWith(prefix, StringComparison.Ordinal) && ActionRows.TryGetValue(key.Substring(prefix.Length), out var action))
                return ("KEYBOARD CONTROLS", action);
            return null;
        }

        public static string ShownInGame(string key, string fileValue, LearnedMap learned) => Shown(FormatFor(key, learned), fileValue);

        public static ShownFormat FormatFor(string key, LearnedMap learned)
        {
            if (key == null) return null;
            if (learned != null && learned.Rows.TryGetValue(key, out var row) && row.Scale.HasValue)
                return new ShownFormat
                {
                    Scale = row.Scale.Value,
                    Unit = row.Unit ?? (Math.Abs(row.Scale.Value - 1) < 1e-9 ? "" : "%"),
                    Decimals = row.Decimals ?? 1
                };
            if (key.StartsWith("audio|CB_Slider_", StringComparison.Ordinal) || key is "ChatVolume" or "MusicVolume" or "CinematicsVolume")
                return new ShownFormat { Scale = 100, Unit = "%", Decimals = 0 };
            if (Seeds.TryGetValue(key, out var s) && s.Scale.HasValue) return new ShownFormat { Scale = s.Scale.Value, Unit = "%", Decimals = 1 };
            return null;
        }

        public static string Shown(ShownFormat format, string fileValue)
        {
            if (format == null || !TryNumber(fileValue, out var v)) return null;
            return WithUnit(format.Number(v * format.Scale), format.Unit);
        }

        public static List<string> MergeOptions(List<string> known, List<string> seen, bool seenAll)
        {
            var clean = (seen ?? new List<string>()).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList();
            if (seenAll || known == null || known.Count == 0) return clean.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var merged = known.ToList();
            foreach (var o in clean)
                if (!merged.Any(m => SettingsCompare.Normalize(m) == SettingsCompare.Normalize(o))) merged.Add(o);
            return merged;
        }

        public static string WithUnit(string number, string unit) =>
            string.IsNullOrEmpty(unit) ? number : unit == "%" ? number + "%" : number + " " + unit;

        public static string UnitOf(string shownText)
        {
            if (string.IsNullOrWhiteSpace(shownText)) return "";
            var m = Regex.Match(shownText.Replace(',', '.'), @"-?\d+(?:\.\d+)?");
            return m.Success ? shownText.Substring(m.Index + m.Length).Trim() : "";
        }

        public static int DecimalsOf(string shownText)
        {
            var m = Regex.Match((shownText ?? "").Replace(',', '.'), @"-?\d+(?:\.(\d+))?");
            return m.Success ? m.Groups[1].Value.Length : 0;
        }

        public static void UseKnownDefaults(IEnumerable<AccountReading> readings, LearnedMap learned)
        {
            if (readings == null || learned == null || learned.Defaults.Count == 0) return;
            foreach (var r in readings)
                foreach (var kv in r.Settings)
                    if (kv.Value.Value == ClientSettingsFile.GameDefault && learned.Defaults.TryGetValue(kv.Key, out var def)) kv.Value.Value = def;
        }

        public static double? ScaleFor(string key, LearnedMap learned)
        {
            if (learned != null && learned.Rows.TryGetValue(key, out var row) && row.Scale.HasValue) return row.Scale;
            return Seeds.TryGetValue(key, out var s) ? s.Scale : null;
        }

        public static List<FixStep> Plan(IEnumerable<TodoItem> todo, AccountReading account, LearnedMap learned, List<FixResult> skipped)
        {
            var steps = new List<FixStep>();
            foreach (var t in todo ?? Enumerable.Empty<TodoItem>())
            {
                var reason = TryPlan(t, account, learned, out var step);
                if (step != null) steps.Add(step);
                else skipped?.Add(new FixResult { AccountName = account?.AccountName, Key = t.Key, Label = t.Label, Outcome = FixOutcome.Skipped, Detail = reason });
            }
            ResolveKeyClashes(steps, account, skipped);
            return steps;
        }

        private static void ResolveKeyClashes(List<FixStep> steps, AccountReading account, List<FixResult> skipped)
        {
            if (account == null) return;
            var byKey = steps.Where(s => s.Kind == FixKind.Key).ToDictionary(s => s.Key, StringComparer.Ordinal);
            foreach (var s in byKey.Values.ToList())
            {
                var mode = KeySlots.ModePrefix(s.Key);
                foreach (var wantedKey in s.Keys.Where(k => k != null))
                    foreach (var held in account.Settings.Where(kv => kv.Key != s.Key && KeySlots.ModePrefix(kv.Key) == mode
                                 && KeySlots.Keys(kv.Value?.Value).Contains(wantedKey, StringComparer.OrdinalIgnoreCase)))
                    {
                        if (!byKey.TryGetValue(held.Key, out var holder) || KeySlots.Keys(holder.TargetText).Contains(wantedKey, StringComparer.OrdinalIgnoreCase)) continue;
                        holder.ClearFirst = true;
                        holder.Keys = KeySlots.Parse(holder.TargetText) ?? new string[2];
                    }
            }
        }

        private static string TryPlan(TodoItem t, AccountReading account, LearnedMap learned, out FixStep step)
        {
            step = null;
            var key = t.Key ?? "";
            var from = t.From ?? "";
            var to = t.To ?? "";
            if (key.StartsWith("pad|", StringComparison.Ordinal)) return L.T("Controller buttons are not changed automatically yet.");
            if (key.StartsWith("part|", StringComparison.Ordinal)) return L.T("Settings of other game modes are not changed automatically yet.");
            if (key == "hud|layout" || to.StartsWith("Data (", StringComparison.Ordinal) || from.StartsWith("Data (", StringComparison.Ordinal))
                return L.T("This setting is stored as data, not as a value on a settings screen.");

            if (to == ClientSettingsFile.GameDefault)
            {
                if (learned != null && learned.Defaults.TryGetValue(key, out var def)) to = def;
                else if (from == "On") to = "Off";
                else if (from == "Off") to = "On";
                else return L.T("The game's default for this setting is not known yet.");
            }

            step = new FixStep { Key = key, Label = t.Label, From = t.From, To = t.To };
            LearnedRow known = null;
            learned?.Rows.TryGetValue(key, out known);
            if (known != null && !string.IsNullOrWhiteSpace(known.Row)) { step.Tab = known.Tab; step.RowLabel = known.Row; step.Confirmed = true; }
            else if (Seeds.TryGetValue(key, out var seed)) { step.Tab = seed.Tab; step.RowLabel = seed.Row; step.Confirmed = true; }

            if (key.StartsWith("kbd|", StringComparison.Ordinal)) return PlanKey(t, key, to, step, out step);

            step.Hint = Hint(key, t.Label);
            step.Tab = step.Tab ?? TabFor(key);
            if (to == "On" || to == "Off") { step.Kind = FixKind.Toggle; step.TargetText = to; return null; }
            if (TryNumber(to, out var target))
            {
                step.Kind = FixKind.Number;
                step.TargetNumber = target;
                step.CurrentNumber = TryNumber(from, out var cur) ? cur : (double?)null;
                return null;
            }
            step.Kind = FixKind.Choice;
            step.TargetText = to;
            return null;
        }

        private static string PlanKey(TodoItem t, string key, string to, FixStep planned, out FixStep step)
        {
            step = null;
            var parts = key.Split('|');
            if (parts.Length < 3) return L.T("Unknown key binding.");
            if (parts[1] != KeyMode) return L.T("Only Battle Royale keys are changed automatically (they are the ones the game's Keyboard Controls screen changes).");
            if (parts.Length > 4 || (parts.Length == 4 && parts[3] != "rev")) return L.T("Extra bindings of the same action are not changed automatically yet.");
            var action = parts[2] + (parts.Length == 4 ? "|rev" : "");
            var wanted = KeySlots.Parse(to);
            if (wanted == null || to.Split(new[] { " / " }, StringSplitOptions.None).Length > 2) return L.T("Unknown key binding.");
            if (wanted.Any(w => w != null && (MouseKey.IsMatch(w) || !GameKeys.IsKnown(w)))) return L.T("Only keyboard keys are set automatically (not mouse buttons).");
            var now = KeySlots.Parse(t.From);
            var clear = now == null
                        || Enumerable.Range(0, 2).Any(i => wanted[i] == null && now[i] != null)
                        || Enumerable.Range(0, 2).Any(i => wanted[i] != null && string.Equals(now[1 - i], wanted[i], StringComparison.OrdinalIgnoreCase)
                                                           && !string.Equals(now[i], wanted[i], StringComparison.OrdinalIgnoreCase));
            var keys = new string[2];
            for (int i = 0; i < 2; i++)
                if (wanted[i] != null && (clear || !string.Equals(now[i], wanted[i], StringComparison.OrdinalIgnoreCase))) keys[i] = wanted[i];
            if (!clear && keys.All(k => k == null)) return L.T("Already set.");

            planned.Kind = FixKind.Key;
            planned.Keys = keys;
            planned.ClearFirst = clear;
            planned.TargetText = KeySlots.Format(wanted);
            planned.Tab = planned.Tab ?? "KEYBOARD CONTROLS";
            if (planned.RowLabel == null && ActionRows.TryGetValue(action, out var row)) { planned.RowLabel = row; planned.Confirmed = false; }
            planned.Hint = Hint(parts[2], ClientSettingsFile.Humanize(parts[2]));
            step = planned;
            return null;
        }

        public static string TabFor(string key)
        {
            if (key.StartsWith("audio|", StringComparison.Ordinal)) return "AUDIO";
            if (key.StartsWith("hud|", StringComparison.Ordinal)) return "GAME UI";
            if (Regex.IsMatch(key, "Volume|Audio|VoiceChat|Subtitle|Sound", RegexOptions.IgnoreCase)) return "AUDIO";
            if (Regex.IsMatch(key, "HUD|DamageNumbers|HitFeedback|Reticle|Minimap|Quickbar", RegexOptions.IgnoreCase)) return "GAME UI";
            if (Regex.IsMatch(key, "Gyro|Motion|Touch", RegexOptions.IgnoreCase)) return "TOUCH AND MOTION";
            if (Regex.IsMatch(key, "Gamepad|Controller|DeadZone|LookStick", RegexOptions.IgnoreCase)) return "CONTROLLER";
            if (Regex.IsMatch(key, "Mouse|Sensitivity|Slow", RegexOptions.IgnoreCase)) return "MOUSE AND KEYBOARD";
            return "GAME";
        }

        private static string Hint(string key, string label)
        {
            var leaf = key.Split('|').Last();
            leaf = leaf.Split('.').Last();
            leaf = Regex.Replace(leaf, @"\[\d+\]$", "");
            var words = ClientSettingsFile.Humanize(Regex.Replace(leaf, "^CB_Slider_", ""));
            return string.IsNullOrWhiteSpace(words) ? label : words;
        }

        public static bool TryNumber(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        public static double? ShownNumber(string shown)
        {
            if (string.IsNullOrWhiteSpace(shown)) return null;
            var m = Regex.Match(shown.Replace(',', '.'), @"-?\d+(?:\.\d+)?");
            return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
        }

        private static string Norm(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");

        public static double LabelScore(string read, string label)
        {
            var o = Norm(read);
            var l = Norm(label);
            if (o.Length < 3 || l.Length == 0) return 0;
            if (o == l) return 1;
            double best = Similarity(o, l);
            if (o.Length < l.Length && o.Length >= Math.Min(12, l.Length * 0.6))
                for (var len = Math.Max(1, o.Length - 1); len <= Math.Min(l.Length, o.Length + 1); len++)
                    best = Math.Max(best, Similarity(o, l.Substring(0, len)) * 0.98);
            return best;
        }

        public static bool SameText(string read, string wanted)
        {
            var o = Norm(read);
            var w = Norm(wanted);
            if (o.Length == 0 || w.Length == 0) return false;
            if (o == w) return true;
            return w.Length >= 6 && Similarity(o, w) >= 0.85;
        }

        public static double HintScore(string rowLabel, string hint)
        {
            var a = Words(rowLabel);
            var b = Words(hint);
            if (a.Count == 0 || b.Count == 0) return 0;
            var shared = a.Count(w => b.Contains(w));
            if (shared < Math.Min(2, Math.Min(a.Count, b.Count))) return 0;
            return (double)shared / Math.Max(a.Count, b.Count);
        }

        private static readonly HashSet<string> StopWords = new HashSet<string> { "the", "for", "of", "a", "an", "to", "on", "in", "and", "use", "enabled", "enable", "is", "b" };

        private static HashSet<string> Words(string s)
        {
            var words = Regex.Split((s ?? "").ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0 && !StopWords.Contains(w)).Select(Stem);
            return new HashSet<string>(words);
        }

        private static string Stem(string w)
        {
            if (w.Length > 4 && w.EndsWith("ing")) w = w.Substring(0, w.Length - 3);
            else if (w.Length > 3 && w.EndsWith("ed")) w = w.Substring(0, w.Length - 2);
            if (w.Length > 3 && w.EndsWith("s")) w = w.Substring(0, w.Length - 1);
            return w;
        }

        public static double Similarity(string a, string b)
        {
            if (a.Length == 0 && b.Length == 0) return 1;
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return 1.0 - (double)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
        }

        public static bool ValueMatches(string fileValue, string target, double tolerance = 0)
        {
            if (SettingsCompare.Normalize(fileValue) == SettingsCompare.Normalize(target)) return true;
            return TryNumber(fileValue, out var a) && TryNumber(target, out var b) && Math.Abs(a - b) <= tolerance + 1e-9;
        }
    }

    public static class GameKeys
    {
        private static readonly HashSet<string> Named = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Escape", "Enter", "SpaceBar", "Tab", "BackSpace", "Delete", "Insert", "Home", "End", "PageUp", "PageDown", "Up", "Down", "Left", "Right",
            "LeftShift", "RightShift", "LeftControl", "RightControl", "LeftAlt", "RightAlt", "CapsLock", "NumLock", "Tilde", "Hyphen", "Equals",
            "LeftBracket", "RightBracket", "Backslash", "Semicolon", "Apostrophe", "Comma", "Period", "Slash", "Multiply", "Add", "Subtract", "Decimal", "Divide",
            "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine"
        };

        public static bool IsKnown(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (name.Length == 1 && char.IsLetterOrDigit(name[0])) return true;
            if (Regex.IsMatch(name, @"^F([1-9]|1[0-9]|2[0-4])$")) return true;
            if (Regex.IsMatch(name, @"^NumPad ?([0-9]|Zero|One|Two|Three|Four|Five|Six|Seven|Eight|Nine)$")) return true;
            return Named.Contains(name);
        }
    }
}
