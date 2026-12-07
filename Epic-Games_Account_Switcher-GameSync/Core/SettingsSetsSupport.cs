using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Epic_Games_Account_Switcher_Globals;

namespace Epic_Games_Account_Switcher_GameSync
{
    /// <summary>
    /// The key a user presses in the app's key box → the name the game writes in its settings file (Unreal names), limited
    /// to keys FIX IN GAME can press (<see cref="GameKeys"/>). Takes the WPF key's name so it stays pure and unit-tested.
    /// </summary>
    public static class KeyNames
    {
        private static readonly string[] Digits = { "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine" };

        private static readonly Dictionary<string, string> Wpf = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Space"] = "SpaceBar", ["Return"] = "Enter", ["Enter"] = "Enter", ["Tab"] = "Tab", ["Back"] = "BackSpace", ["Delete"] = "Delete",
            ["Insert"] = "Insert", ["Home"] = "Home", ["End"] = "End", ["PageUp"] = "PageUp", ["Prior"] = "PageUp", ["PageDown"] = "PageDown",
            ["Next"] = "PageDown", ["Up"] = "Up", ["Down"] = "Down", ["Left"] = "Left", ["Right"] = "Right",
            ["LeftShift"] = "LeftShift", ["RightShift"] = "RightShift", ["LeftCtrl"] = "LeftControl", ["RightCtrl"] = "RightControl",
            ["LeftAlt"] = "LeftAlt", ["RightAlt"] = "RightAlt", ["CapsLock"] = "CapsLock", ["Capital"] = "CapsLock", ["NumLock"] = "NumLock",
            ["Oem3"] = "Tilde", ["OemTilde"] = "Tilde", ["OemMinus"] = "Hyphen", ["OemPlus"] = "Equals", ["Oem4"] = "LeftBracket",
            ["OemOpenBrackets"] = "LeftBracket", ["Oem6"] = "RightBracket", ["OemCloseBrackets"] = "RightBracket", ["Oem5"] = "Backslash",
            ["OemPipe"] = "Backslash", ["Oem1"] = "Semicolon", ["OemSemicolon"] = "Semicolon", ["Oem7"] = "Apostrophe", ["OemQuotes"] = "Apostrophe",
            ["OemComma"] = "Comma", ["OemPeriod"] = "Period", ["Oem2"] = "Slash", ["OemQuestion"] = "Slash",
            ["Multiply"] = "Multiply", ["Add"] = "Add", ["Subtract"] = "Subtract", ["Decimal"] = "Decimal", ["Divide"] = "Divide",
        };

        /// <summary>"A" → "A", "D5" → "Five", "NumPad2" → "NumPadTwo", "Space" → "SpaceBar". Null when the game key can't be pressed by the fixer.</summary>
        public static string FromWpf(string wpfKey)
        {
            if (string.IsNullOrWhiteSpace(wpfKey)) return null;
            string name = null;
            if (wpfKey.Length == 1 && char.IsLetter(wpfKey[0])) name = wpfKey.ToUpperInvariant();
            else if (Regex.IsMatch(wpfKey, "^D[0-9]$")) name = Digits[wpfKey[1] - '0'];
            else if (Regex.IsMatch(wpfKey, "^NumPad[0-9]$")) name = "NumPad" + Digits[wpfKey[6] - '0'];
            else if (Regex.IsMatch(wpfKey, "^F([1-9]|1[0-9]|2[0-4])$")) name = wpfKey;
            else Wpf.TryGetValue(wpfKey, out name);
            return name != null && GameKeys.IsKnown(name) ? name : null;
        }

        /// <summary>How a key is shown in the key box ("SpaceBar" → "Space Bar", "Five" → "5").</summary>
        public static string Display(string unrealName)
        {
            if (string.IsNullOrEmpty(unrealName)) return "";
            var i = Array.IndexOf(Digits, unrealName);
            if (i >= 0) return i.ToString(CultureInfo.InvariantCulture);
            if (unrealName.StartsWith("NumPad", StringComparison.Ordinal))
            {
                var j = Array.IndexOf(Digits, unrealName.Substring(6));
                if (j >= 0) return "Num " + j.ToString(CultureInfo.InvariantCulture);
            }
            return ClientSettingsFile.Humanize(unrealName);
        }
    }

    /// <summary>
    /// The app keeps its own copy of each account's settings file (&lt;user data&gt;\GameSync\snapshots), so the last scanned
    /// settings stay in the app even when Fortnite empties its folder (a new season does). Only the report and the settings
    /// screen read the copy; FIX IN GAME always checks the game's own file.
    /// </summary>
    public static class SettingsSnapshots
    {
        public static string Folder => Path.Combine(JsonFile.Folder, "snapshots");

        private static string CopyPath(string accountId, string folder) =>
            AccountService.IsSafeAccountId(accountId) ? Path.Combine(folder ?? Folder, accountId + ".sav") : null;

        /// <summary>Reads the game's file (keeping a copy when it is newer than the copy), or the kept copy when the game's file is gone.</summary>
        public static AccountReading Read(string accountId, string accountName, string gameFile = null, string folder = null)
        {
            var copy = CopyPath(accountId, folder);
            if (copy == null) return null;
            gameFile = gameFile ?? ClientSettingsFile.PathFor(accountId);
            if (File.Exists(gameFile))
            {
                var reading = ClientSettingsFile.ReadAccount(accountId, accountName, gameFile);
                Keep(gameFile, copy);
                return reading;
            }
            if (!File.Exists(copy)) return null;
            var kept = ClientSettingsFile.ReadAccount(accountId, accountName, copy);
            if (kept != null) kept.IsKeptCopy = true;
            return kept;
        }

        private static void Keep(string gameFile, string copy)
        {
            try
            {
                var when = File.GetLastWriteTimeUtc(gameFile);
                if (File.Exists(copy) && File.GetLastWriteTimeUtc(copy) >= when) return;
                Directory.CreateDirectory(Path.GetDirectoryName(copy));
                var tmp = copy + ".tmp";
                using (var src = new FileStream(gameFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) src.CopyTo(dst);
                File.SetLastWriteTimeUtc(tmp, when);
                if (File.Exists(copy)) File.Replace(tmp, copy, null); else File.Move(tmp, copy);
                File.SetLastWriteTimeUtc(copy, when);
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not keep a copy of a settings file", ex); }
        }
    }

    /// <summary>
    /// The Video tab's main values from the game's GameUserSettings.ini. They are the same for every account on this PC, so
    /// the settings screen shows them for information only (never part of a set, never fixed).
    /// </summary>
    public static class VideoSettings
    {
        public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini");

        private static readonly (string Name, string Label)[] Shown =
        {
            ("ResolutionSizeX", "Resolution width"), ("ResolutionSizeY", "Resolution height"), ("FullscreenMode", "Window mode"),
            ("FrameRateLimit", "Frame rate limit"), ("bUseVSync", "Vsync"), ("DisplayGamma", "Brightness"),
            ("sg.ResolutionQuality", "3D resolution"), ("sg.ViewDistanceQuality", "View distance"), ("sg.ShadowQuality", "Shadows"),
            ("sg.GlobalIlluminationQuality", "Global illumination"), ("sg.ReflectionQuality", "Reflections"), ("sg.AntiAliasingQuality", "Anti-aliasing"),
            ("sg.TextureQuality", "Textures"), ("sg.EffectsQuality", "Effects"), ("sg.PostProcessQuality", "Post processing"),
            ("sg.FoliageQuality", "Foliage"), ("sg.ShadingQuality", "Shading"),
        };

        /// <summary>Key "video|name" → (label, value). Empty when the file is missing or unreadable.</summary>
        public static List<(string Key, string Label, string Value)> Read(string path = null)
        {
            var result = new List<(string, string, string)>();
            try
            {
                path = path ?? DefaultPath;
                if (!File.Exists(path)) return result;
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(path))
                {
                    var eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith("[", StringComparison.Ordinal) || line.StartsWith(";", StringComparison.Ordinal)) continue;
                    var name = line.Substring(0, eq).Trim();
                    if (!values.ContainsKey(name)) values[name] = line.Substring(eq + 1).Trim();
                }
                foreach (var (name, label) in Shown)
                    if (values.TryGetValue(name, out var v)) result.Add(("video|" + name, label, Pretty(name, v)));
            }
            catch (Exception ex) { Globals.WriteToLog("[GAMESYNC] Could not read the video settings", ex); }
            return result;
        }

        private static string Pretty(string name, string v)
        {
            if (v == "True") return "On";
            if (v == "False") return "Off";
            if (name == "FullscreenMode") return v == "0" ? "Fullscreen" : v == "1" ? "Windowed Fullscreen" : v == "2" ? "Windowed" : v;
            if (name.StartsWith("sg.", StringComparison.Ordinal) && name != "sg.ResolutionQuality")
                return v == "0" ? "Low" : v == "1" ? "Medium" : v == "2" ? "High" : v == "3" ? "Epic" : v == "4" ? "Cinematic" : v;
            return v;
        }
    }
}
