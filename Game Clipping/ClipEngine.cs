using System;
using System.Runtime.InteropServices;

namespace Game_Clipping
{
    internal static class ClipEngine
    {
        private const string Dll = "ClipEngine.dll";

        [DllImport(Dll)] public static extern int Engine_Version();
        [DllImport(Dll)] public static extern void Engine_Configure(int fps, int bitrateKbps, int recordAudio);
        // gameWindow: the game's window (IntPtr.Zero = no game: primary monitor). windowOnly: 1 = just that window, 0 = its monitor
        [DllImport(Dll)] public static extern void Engine_SetCaptureTarget(IntPtr gameWindow, int windowOnly);
        // Full screen: which monitor (IntPtr.Zero = the one the game is on)
        [DllImport(Dll)] public static extern void Engine_SetCaptureMonitor(IntPtr monitor);
        // gameOnly: 1 = only the game's sound (needs Windows 10 2004+), 0 = everything you hear
        [DllImport(Dll)] public static extern void Engine_ConfigureAudioSource(int gameOnly, uint gameProcessId);
        [DllImport(Dll, CharSet = CharSet.Unicode)]
        public static extern void Engine_ConfigureMic(int enabled, string deviceId, float volume); // "" = default mic
        [DllImport(Dll, CharSet = CharSet.Unicode)]
        public static extern void Engine_ShowOverlay(string title, string subtitle, int durationMs, int success);
        [DllImport(Dll)] public static extern int Engine_Start(int clipSeconds);
        [DllImport(Dll)] public static extern void Engine_Stop();
        [DllImport(Dll, CharSet = CharSet.Unicode)]
        public static extern int Engine_SaveClip(string path);
    }
}