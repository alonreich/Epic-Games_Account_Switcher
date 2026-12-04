using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Epic_Games_Account_Switcher_Globals
{
    public class AppSettings
    {
        private static AppSettings _instance;
        private static readonly object _lock = new object();
        private static readonly string SettingsPath = Path.Combine(Globals.UserDataFolder, "appsettings.json");

        public static AppSettings Instance
        {
            get
            {
                lock (_lock)
                {
                    if (_instance == null)
                    {
                        LoadSettings();
                    }
                    return _instance;
                }
            }
        }

        // Replace: Newtonsoft would otherwise ADD the saved entries to this default list, growing the file on every load/save (QA #4).
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> RegistryKeysToSwap { get; set; } = new List<string>
        {
            @"HKCU\Software\Epic Games\Unreal Engine\Identifiers:AccountId",
            @"HKCU\Software\Epic Games\Unreal Engine\Identifiers:AppId",
            @"HKCU\Software\Epic Games\Unreal Engine\Identifiers:DeviceId",
            @"HKCU\Software\Epic Games\Unreal Engine\Identifiers:EpicAccountId",
            @"HKCU\Software\Epic Games\Unreal Engine\Identifiers:MachineId",
            @"HKCU\Software\Epic Games\Unreal Engine\EOS:WorkerId"
        };

        public bool PromptOnUnsavedLogin { get; set; } = true;
        public bool CloseOnceLaunched { get; set; } = false;
        public bool OpenEpicLauncherOnStartup { get; set; } = false;
        public int ModernAuthBlobMaxAgeDays { get; set; } = 30;
        public bool MinimizeToTray { get; set; } = false;
        public bool TrayHintShown { get; set; } = false;
        public string LastBackupFolder { get; set; } = "";

        public bool AutoCheckForUpdates { get; set; } = true;
        public DateTime LastUpdateCheckUtc { get; set; } = DateTime.MinValue;
        public string SkippedUpdateVersion { get; set; } = "";
        public DateTime UpdateRemindAfterUtc { get; set; } = DateTime.MinValue;

        public bool ExperimentalLauncherFrame { get; set; } = false;

        /// <summary>
        /// On: after a switch Epic Games Launcher reopens with the window size and position it had just before the switch,
        /// for every account. Off: each account brings back its own saved launcher window size and position.
        /// </summary>
        public bool KeepLauncherWindowPlacement { get; set; } = true;

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> DismissedUnsavedLoginIds { get; set; } = new List<string>();

        public int WindowWidth { get; set; } = 1250;
        public int WindowHeight { get; set; } = 880;
        public int WindowLeft { get; set; } = -1;
        public int WindowTop { get; set; } = -1;
        public int WindowRelativeLeft { get; set; } = -1;
        public int WindowRelativeTop { get; set; } = -1;
        public string WindowMonitorDeviceName { get; set; } = "";
        public bool WindowMaximized { get; set; } = false;
        public double ZoomFactor { get; set; } = 1.0;

        public static void LoadSettings()
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(SettingsPath)) _instance = FromJson(File.ReadAllText(SettingsPath));
                }
                catch (Exception ex)
                {
                    Globals.WriteToLog("Failed to load settings", ex);
                }

                if (_instance == null) _instance = new AppSettings();
                Normalize(_instance);
            }
        }

        /// <summary>Reads settings JSON exactly as <see cref="LoadSettings"/> does (lists replaced, not appended; values cleaned).</summary>
        public static AppSettings FromJson(string json)
        {
            var settings = JsonConvert.DeserializeObject<AppSettings>(json);
            if (settings != null) Normalize(settings);
            return settings;
        }

        /// <summary>
        /// Repairs loaded values: no duplicate list entries (files written by versions with the list-growth bug shrink on the
        /// next save), the default registry keys when the list is missing, and a zoom inside the supported range.
        /// </summary>
        private static void Normalize(AppSettings s)
        {
            s.RegistryKeysToSwap = s.RegistryKeysToSwap == null
                ? new AppSettings().RegistryKeysToSwap
                : s.RegistryKeysToSwap.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            s.DismissedUnsavedLoginIds = (s.DismissedUnsavedLoginIds ?? new List<string>()).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (s.ZoomFactor < 0.35 || s.ZoomFactor > 2.50) s.ZoomFactor = 1.0;
        }

        public static void SaveSettings()
        {
            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                    if (_instance == null) _instance = new AppSettings();
                    var json = JsonConvert.SerializeObject(_instance, Formatting.Indented);
                    var tmpPath = SettingsPath + ".tmp_" + Guid.NewGuid().ToString("N");
                    File.WriteAllText(tmpPath, json);
                    if (File.Exists(SettingsPath))
                    {
                        var bakPath = SettingsPath + ".bak_" + Guid.NewGuid().ToString("N");
                        File.Replace(tmpPath, SettingsPath, bakPath, true);
                        try { if (File.Exists(bakPath)) File.Delete(bakPath); } catch { }
                    }
                    else
                    {
                        File.Move(tmpPath, SettingsPath);
                    }
                }
                catch (Exception ex)
                {
                    Globals.WriteToLog("Failed to save settings", ex);
                }
            }
        }
    }
}
