using System;
using System.Runtime.InteropServices;

namespace Game_Clipping
{
    internal static class ClipEngine
    {
        private const string Dll = "ClipEngine.dll";

        [DllImport(Dll)] public static extern int Engine_Version();
        [DllImport(Dll)] public static extern void Engine_Configure(int fps, int bitrateKbps, int recordAudio);
        [DllImport(Dll)] public static extern void Engine_SetCaptureWindow(IntPtr hwnd); // IntPtr.Zero = whole monitor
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