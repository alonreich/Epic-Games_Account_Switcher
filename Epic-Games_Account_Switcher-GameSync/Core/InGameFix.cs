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

    /// <summary>One approved change, translated into what to do on the game's settings screen.</summary>
    public sealed class FixStep
    {
        public string Key { get; set; }
        /// <summary>The report's name for the setting.</summary>
        public string Label { get; set; }
        /// <summary>Settings tab title as the game shows it ("MOUSE AND KEYBOARD").</summary>
        public string Tab { get; set; }
        /// <summary>Row label as the game shows it. Null = not known yet: find it by <see cref="Hint"/>.</summary>
        public string RowLabel { get; set; }
        /// <summary>Words to look for when the row label is not known yet (from the setting's internal name).</summary>
        public string Hint { get; set; }
        public FixKind Kind { get; set; }
        /// <summary>Toggle / Choice: the value wanted, as the report shows it ("On", "Normal Plus Plus").</summary>
        public string TargetText { get; set; }
        /// <summary>Number: the file value wanted, and the file value now (null = game default).</summary>
        public double? TargetNumber { get; set; }
        public double? CurrentNumber { get; set; }
        /// <summary>Key: the key wanted for slot 1 and 2 (null = leave that slot as it is).</summary>
        public string[] Keys { get; set; }
        /// <summary>Key: clear both boxes (the X button) before setting <see cref="Keys"/>. All clears of a tab are done before any key is set.</summary>
        public bool ClearFirst { get; set; }
        /// <summary>True when this row was seen working before (built in, or learned from an earlier fix).</summary>
        public bool Confirmed { get; set; }
        /// <summary>The value the report wants (for messages).</summary>
        public string To { get; set; }
        public string From { get; set; }
    }

    public enum FixOutcome { Fixed, AlreadyRight, Skipped, NotFound, Failed, Undone }

    public sealed class FixResult
    {
        public string AccountId { get; set; }
        public string AccountName { get; set; }
        /// <summary>Value before / wanted value (set for changes that were made, so they can be undone later).</summary>
        public string From { get; set; }
        public string To { get; set; }
        public string Key { get; set; }
        public string Label { get; set; }
        public FixOutcome Outcome { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>What was learned on earlier runs: which row a setting is, how its number shows, and game defaults.</summary>
    public sealed class LearnedRow
    {
        public string Tab { get; set; }
        public string Row { get; set; }
        /// <summary>Shown number = file value × Scale (sliders show percent).</summary>
        public double? Scale { get; set; }
        /// <summary>Rows tried for this setting that turned out to be something else.</summary>
        public List<string> NotRows { get; set; } = new List<string>();
    }

    /// <summary>&lt;user data&gt;\GameSync\ingame-map.json. Written atomically.</summary>
    public sealed class LearnedMap
    {
        public Dictionary<string, LearnedRow> Rows { get; set; } = new Dictionary<string, LearnedRow>();
        /// <summary>The value a setting has when the file does not store it (seen when setting it made the key disappear).</summary>
        public Dictionary<string, string> Defaults { get; set; } = new Dictionary<string, string>();

        public static string DefaultPath => Path.Combine(Globals.UserDataFolder, "GameSync", "ingame-map.json");

        // True when the file on disk could not be read nor copied aside: saving would destroy it (QA #3).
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

    /// <summary>
    /// Turns approved report items into steps on the game's settings screen, and matches row labels read by OCR.
    /// Pure logic (no game, no UI), unit-tested.
    /// </summary>
    public static class InGameFix
    {
        /// <summary>The game's settings tabs, left to right (2026 seasons). Fixing never opens the last one.</summary>
        public static readonly string[] Tabs =
        {
            "VIDEO", "AUDIO", "COMMUNICATION", "GAME", "GAME UI", "TOUCH AND MOTION", "MOUSE AND KEYBOARD",
            "KEYBOARD CONTROLS", "CONTROLLER", "CONTROLLER MAPPING", "ACCOUNT AND PRIVACY"
        };
        public const string NeverOpenTab = "ACCOUNT AND PRIVACY";

        /// <summary>
        /// The bindings the game's Keyboard Controls screen changes. Release-44.00 (checked live 2026-12-07): a key set there is
        /// saved under the Battle Royale bindings ("kbd|ESubGame::Athena|…"); the "all modes" list (ESubGame::Invalid) stays as it was.
        /// </summary>
        public const string KeyMode = "ESubGame::Athena";

        /// <summary>Text that is never clicked, and that stops fixing when it shows up on a settings screen.</summary>
        public static readonly Regex Denylist = new Regex(
            @"\b(PURCHASE|REFUND|RETURN|BUY|DELETE|SIGN ?OUT|LOG ?OUT|V-?BUCKS|REDEEM|GIFT|REPORT|BLOCK|UNFRIEND|CONFIRM PURCHASE)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Rows checked by hand on the live game (2026-12-04).</summary>
        private static readonly Dictionary<string, (string Tab, string Row, double? Scale)> Seeds = new Dictionary<string, (string, string, double?)>
        {
            ["bInvertedPitchForFightersMouse"] = ("MOUSE AND KEYBOARD", "Invert Fighter Mouse Controls", null),
            ["MouseSensitivityX"] = ("MOUSE AND KEYBOARD", "X-Axis Sensitivity", 400),
            ["MouseSensitivityY"] = ("MOUSE AND KEYBOARD", "Y-Axis Sensitivity", 400),
            ["TargetingSlow"] = ("MOUSE AND KEYBOARD", "Targeting Sensitivity", 100),
            ["ScopedSlow"] = ("MOUSE AND KEYBOARD", "Scope Sensitivity", 100),
        };

        /// <summary>Keyboard actions whose in-game name differs from the internal one.</summary>
        private static readonly Dictionary<string, string> ActionRows = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["MoveForward"] = "Move Forward", ["MoveForward|rev"] = "Move Backward",
            ["MoveRight"] = "Move Right", ["MoveRight|rev"] = "Move Left",
            ["AutoRun"] = "Auto Run", ["Crouch"] = "Crouch", ["Sprint"] = "Sprint", ["Jump"] = "Jump",
        };

        /// <summary>Keys the game names in the file that a keyboard press can produce.</summary>
        private static readonly Regex MouseKey = new Regex("Mouse|Wheel|Gamepad|Thumb|Touch", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>True for a mouse button, wheel, gamepad or touch key name (a key press cannot produce it).</summary>
        public static bool IsMouseKey(string key) => key != null && MouseKey.IsMatch(key);

        /// <summary>The row label and tab the game shows for a setting, when known (built in or learned). Null otherwise.</summary>
        public static (string Tab, string Row)? GameRow(string key, LearnedMap learned)
        {
            if (key != null && learned != null && learned.Rows.TryGetValue(key, out var row) && !string.IsNullOrWhiteSpace(row.Row)) return (row.Tab, row.Row);
            if (key != null && Seeds.TryGetValue(key, out var s)) return (s.Tab, s.Row);
            return null;
        }

        /// <summary>A file number as the game shows it ("0.0025" -> "1.0%") when the scale is known. Null otherwise.</summary>
        public static string ShownInGame(string key, string fileValue, LearnedMap learned)
        {
            var scale = key == null ? null : ScaleFor(key, learned);
            if (!scale.HasValue || !TryNumber(fileValue, out var v)) return null;
            return (v * scale.Value).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        }

        /// <summary>
        /// Replaces "Game default" with the default value once it has been seen (the file drops a setting at its default),
        /// so an account at the default and one that stores the same value no longer look different.
        /// </summary>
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

        /// <summary>
        /// Builds the steps for one account. Items that cannot be done by clicking (layouts, data, controller buttons,
        /// clearing keys, mouse buttons, unknown defaults) come back in <paramref name="skipped"/> with the reason.
        /// </summary>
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

        /// <summary>
        /// A key that another action of the same game mode gives up in this run is freed first: that action is cleared before
        /// any key is set (all clears of a tab come first), so pressing the key never finds it still taken. A key another
        /// action keeps is simply shared: the game's own defaults share keys between contexts (Reload and a build rotate both
        /// on R, seen 2026-12-07). Should the game ever ask a question about it, the navigator stops without answering.
        /// </summary>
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
                else if (from == "On") to = "Off"; // the game stores only changed values, so the default is the other one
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
            // kbd|<ESubGame::X>|<Action>[|rev][|n]
            var parts = key.Split('|');
            if (parts.Length < 3) return L.T("Unknown key binding.");
            if (parts[1] != KeyMode) return L.T("Only Battle Royale keys are changed automatically (they are the ones the game's Keyboard Controls screen changes).");
            if (parts.Length > 4 || (parts.Length == 4 && parts[3] != "rev")) return L.T("Extra bindings of the same action are not changed automatically yet.");
            var action = parts[2] + (parts.Length == 4 ? "|rev" : "");
            var wanted = KeySlots.Parse(to);
            if (wanted == null || to.Split(new[] { " / " }, StringSplitOptions.None).Length > 2) return L.T("Unknown key binding.");
            if (wanted.Any(w => w != null && (MouseKey.IsMatch(w) || !GameKeys.IsKnown(w)))) return L.T("Only keyboard keys are set automatically (not mouse buttons).");
            // "Game default" = the keys are not known: clear the action, then set what is wanted.
            var now = KeySlots.Parse(t.From);
            var clear = now == null
                        || Enumerable.Range(0, 2).Any(i => wanted[i] == null && now[i] != null)
                        // a key moving to the other box of the same action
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

        /// <summary>The setting's internal name as words, for matching against row labels ("bInvertedPitchForFightersMouse" -> "Inverted Pitch For Fighters Mouse").</summary>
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

        /// <summary>First number on a value box ("55.0%", "0.200 Seconds", "1,5" read as 1.5). Null when none.</summary>
        public static double? ShownNumber(string shown)
        {
            if (string.IsNullOrWhiteSpace(shown)) return null;
            var m = Regex.Match(shown.Replace(',', '.'), @"-?\d+(?:\.\d+)?");
            return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
        }

        // ---------- label matching ----------

        private static string Norm(string s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");

        /// <summary>
        /// How well a label read by OCR matches the expected row label (0..1). Long labels are cut off on screen
        /// ("Invert Fighter Mouse Contro"), so the read text is compared with the start of the label.
        /// </summary>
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

        /// <summary>Same text after OCR (case, spaces and punctuation ignored, one or two misread letters allowed).</summary>
        public static bool SameText(string read, string wanted)
        {
            var o = Norm(read);
            var w = Norm(wanted);
            if (o.Length == 0 || w.Length == 0) return false;
            if (o == w) return true;
            return w.Length >= 6 && Similarity(o, w) >= 0.85;
        }

        /// <summary>
        /// How well a row label fits a setting's internal name when the row is not known yet (0..1): shared words, so
        /// "Inverted Pitch For Fighters Mouse" fits "Invert Fighter Mouse Controls".
        /// </summary>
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

        /// <summary>True when a value from the file matches the target (numbers within what the game can show).</summary>
        public static bool ValueMatches(string fileValue, string target, double tolerance = 0)
        {
            if (SettingsCompare.Normalize(fileValue) == SettingsCompare.Normalize(target)) return true;
            return TryNumber(fileValue, out var a) && TryNumber(target, out var b) && Math.Abs(a - b) <= tolerance + 1e-9;
        }
    }

    /// <summary>Unreal key names the game writes in the file that a keyboard press can produce.</summary>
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
