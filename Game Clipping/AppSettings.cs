using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Game_Clipping
{
    // Everything the Settings page can change. Saved as JSON in %LOCALAPPDATA%\GameClipping\settings.json
    public sealed class AppSettings
    {
        public int ClipSeconds { get; set; } = 30;
        public bool CaptureGameWindow { get; set; } = true;        // true = only the game's window, false = whole screen
        public string CaptureMonitor { get; set; } = "";            // full screen: e.g. "\\.\DISPLAY2", "" = the monitor the game is on
        public int Fps { get; set; } = 60;
        public int BitrateKbps { get; set; } = 20000;               // video quality
        public bool RecordAudio { get; set; } = true;
        public bool GameAudioOnly { get; set; } = true;             // only the game's sound (Discord, music left out)
        public bool MicEnabled { get; set; } = false;
        public string MicDeviceId { get; set; } = "";               // "" = Windows' default microphone
        public double MicVolume { get; set; } = 1.0;                // 0 – 2 (100% = 1)
        public bool ShowOverlay { get; set; } = true;               // popup over the game
        public bool ShowNotification { get; set; } = true;          // Windows notification
        public bool PlaySaveSound { get; set; } = true;             // short sound when a clip is saved
        public string SaveSoundStyle { get; set; } = "Chime";       // Chime, Pop, Shutter, Rise
        public int SaveSoundVolume { get; set; } = 70;              // 0 – 100
        public DateTime LastUpdateCheck { get; set; }               // GitHub update check, once a day
        public bool FolderPerGame { get; set; } = true;             // Clips\<Game>\... instead of all in one folder
        public int StorageLimitGB { get; set; } = 0;                // 0 = no limit; else oldest clips are deleted past this
        public List<string> FavouriteClips { get; set; } = new();   // file names (kept by the storage limit)
        public Dictionary<string, string> ClipTitles { get; set; } = new();   // file name → name you gave it
        public uint HotkeyModifiers { get; set; } = 0x0001;         // Alt (Ctrl = 2, Shift = 4, Win = 8)
        public uint HotkeyKey { get; set; } = 0x78;                 // F9
        public bool OnlyWhileGaming { get; set; } = true;           // buffer only while a game runs
        public bool CloseToTray { get; set; } = true;              // X hides to the tray instead of quitting
        public bool TrayHintShown { get; set; }                     // "still running" notice shown once
        public List<string> CustomGames { get; set; } = new() { "RobloxPlayerBeta.exe" }; // .exe names
        public string ClipFolder { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clipper");

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameClipping", "settings.json");

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.AppSettings) ?? new AppSettings();
            }
            catch { /* broken file: fall back to defaults */ }
            return new AppSettings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        }
    }

    // Generated JSON code (works with trimming in published builds, unlike plain reflection)
    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(AppSettings))]
    internal partial class SettingsJson : JsonSerializerContext { }
}
