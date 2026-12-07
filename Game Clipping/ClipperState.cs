using System;

namespace Game_Clipping
{
    // Shared app state, so pages can react to things MainWindow does
    // (a clip was saved, the buffer status changed) without knowing about each other.
    public static class ClipperState
    {
        public static AppSettings Settings { get; } = AppSettings.Load();
        public static string ClipFolder => Settings.ClipFolder;

        public static string Status { get; private set; } = "Starting…";
        public static string? CurrentClip { get; private set; }   // the clip the Editor works on
        public static IntPtr WindowHandle { get; set; }           // for file/folder pickers
        public static string? CurrentGame { get; private set; }   // null when no game is running
        public static int? CurrentGameProcessId { get; private set; }

        public static event Action? StatusChanged;
        public static event Action? ClipsChanged;
        public static event Action? OpenEditorRequested;
        public static event Action? ClipLengthChanged;
        public static event Action? GameChanged;
        public static event Action? EngineSettingsChanged;   // fps, quality or audio changed
        public static Func<uint, uint, bool>? HotkeyChanger;  // set by MainWindow; registers a new hotkey
        public static Action<bool>? HotkeyPaused;              // true = stop listening (while picking a new one)

        // "Alt + F9" style text for the current shortcut
        public static string HotkeyText => FormatHotkey(Settings.HotkeyModifiers, Settings.HotkeyKey);

        public static string FormatHotkey(uint mods, uint key)
        {
            var parts = new System.Collections.Generic.List<string>();
            if ((mods & 2) != 0) parts.Add("Ctrl");
            if ((mods & 1) != 0) parts.Add("Alt");
            if ((mods & 4) != 0) parts.Add("Shift");
            if ((mods & 8) != 0) parts.Add("Win");
            string name = ((Windows.System.VirtualKey)key).ToString();
            if (name.StartsWith("Number") && name.Length == 7) name = name.Substring(6); // Number5 -> 5
            parts.Add(name);
            return string.Join(" + ", parts);
        }

        public static bool TryChangeHotkey(uint mods, uint key)
        {
            if (HotkeyChanger == null || !HotkeyChanger(mods, key)) return false;
            Settings.HotkeyModifiers = mods;
            Settings.HotkeyKey = key;
            Settings.Save();
            StatusChanged?.Invoke();
            return true;
        }

        public static void SetVideo(int fps, int bitrateKbps)
        {
            Settings.Fps = fps;
            Settings.BitrateKbps = bitrateKbps;
            Settings.Save();
            EngineSettingsChanged?.Invoke();
        }

        public static void SetCaptureMonitor(string deviceName)
        {
            Settings.CaptureMonitor = deviceName;
            Settings.Save();
            EngineSettingsChanged?.Invoke();
        }

        public static void SetCaptureGameWindow(bool gameWindowOnly)
        {
            Settings.CaptureGameWindow = gameWindowOnly;
            Settings.Save();
            EngineSettingsChanged?.Invoke();
        }

        public static void SetMic(bool enabled, string deviceId, double volume)
        {
            Settings.MicEnabled = enabled;
            Settings.MicDeviceId = deviceId;
            Settings.MicVolume = volume;
            Settings.Save();
            EngineSettingsChanged?.Invoke();
        }

        public static void SetGameAudioOnly(bool gameOnly)
        {
            Settings.GameAudioOnly = gameOnly;
            Settings.Save();
            EngineSettingsChanged?.Invoke();
        }

        public static void SetRecordAudio(bool on)
        {
            Settings.RecordAudio = on;
            Settings.Save();
            EngineSettingsChanged?.Invoke();
        }
        public static event Action? GameSettingsChanged;

        public static void SetCurrentGame(string? game, int? processId)
        {
            CurrentGame = game;
            CurrentGameProcessId = processId;
            GameChanged?.Invoke();
        }

        public static void SetOnlyWhileGaming(bool value)
        {
            Settings.OnlyWhileGaming = value;
            Settings.Save();
            GameSettingsChanged?.Invoke();
        }

        public static void AddCustomGame(string exeName)
        {
            if (Settings.CustomGames.Exists(g => g.Equals(exeName, StringComparison.OrdinalIgnoreCase))) return;
            Settings.CustomGames.Add(exeName);
            Settings.Save();
            GameSettingsChanged?.Invoke();
        }

        public static void RemoveCustomGame(string exeName)
        {
            Settings.CustomGames.RemoveAll(g => g.Equals(exeName, StringComparison.OrdinalIgnoreCase));
            Settings.Save();
            GameSettingsChanged?.Invoke();
        }

        public static void SetStatus(string status)
        {
            Status = status;
            StatusChanged?.Invoke();
        }

        public static void NotifyClipsChanged() => ClipsChanged?.Invoke();

        // ---------- Favourites and names (stored by file name) ----------
        public static bool IsFavourite(string fileName) => Settings.FavouriteClips.Contains(fileName);

        public static void SetFavourite(string fileName, bool on)
        {
            Settings.FavouriteClips.Remove(fileName);
            if (on) Settings.FavouriteClips.Add(fileName);
            Settings.Save();
        }

        public static string? GetClipTitle(string fileName) =>
            Settings.ClipTitles.TryGetValue(fileName, out var t) ? t : null;

        public static void SetClipTitle(string fileName, string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) Settings.ClipTitles.Remove(fileName);
            else Settings.ClipTitles[fileName] = title.Trim();
            Settings.Save();
        }

        // A clip was deleted: forget its favourite / name
        public static void ForgetClip(string fileName)
        {
            bool changed = Settings.FavouriteClips.Remove(fileName) | Settings.ClipTitles.Remove(fileName);
            if (changed) Settings.Save();
        }

        // The search box in the title bar (the Library filters with it)
        public static string SearchText { get; private set; } = "";
        public static event Action? SearchChanged;
        public static void SetSearch(string text)
        {
            if (text == SearchText) return;
            SearchText = text;
            SearchChanged?.Invoke();
        }

        // Library's empty screen › Change hotkey → switch to the Settings tab
        public static event Action? OpenSettingsRequested;
        public static void OpenSettings() => OpenSettingsRequested?.Invoke();

        // Editor › Back to library (goes through the main window so the side rail stays in step)
        public static event Action? OpenLibraryRequested;
        public static void OpenLibrary() => OpenLibraryRequested?.Invoke();

        public static void OpenInEditor(string path)
        {
            CurrentClip = path;
            OpenEditorRequested?.Invoke();
        }

        public static void SetClipSeconds(int seconds)
        {
            if (seconds == Settings.ClipSeconds) return;
            Settings.ClipSeconds = seconds;
            Settings.Save();
            ClipLengthChanged?.Invoke();
        }

        public static void SetClipFolder(string folder)
        {
            Settings.ClipFolder = folder;
            Settings.Save();
            ClipsChanged?.Invoke();
        }
    }
}
