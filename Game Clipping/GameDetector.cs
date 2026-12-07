using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Game_Clipping
{
    // Finds a running game by looking at every process's .exe path:
    //  1. games you added yourself (by .exe name), or
    //  2. anything installed in a known game-library folder (Steam, Epic, Xbox, ...)
    // and only counts processes that have a visible window.
    public sealed class GameDetector
    {
        public sealed record Game(string Name, int ProcessId, string ExePath);

        // Folders that game launchers install games into. The folder right after the
        // marker is used as the game's name, e.g. ...\steamapps\common\Counter-Strike Global Offensive\...
        private static readonly string[] LibraryMarkers =
        {
            @"\steamapps\common\",
            @"\Epic Games\",
            @"\XboxGames\",
            @"\Riot Games\",
            @"\EA Games\",
            @"\Ubisoft Game Launcher\games\",
            @"\GOG Galaxy\Games\",
        };

        // Launchers and tools that live inside those folders but aren't games
        private static readonly string[] IgnoredFolders =
        {
            @"\Epic Games\Launcher\",
            @"\Riot Games\Riot Client\",
            @"\steamapps\common\Steamworks Shared\",
            @"\steamapps\common\Steam Controller Configs\",
        };

        private static readonly string[] IgnoredExeWords =
        {
            "crash", "launcher", "setup", "redist", "unins", "helper", "update",
            "anticheat", "beservice", "report", "install", "bootstrap",
        };

        public Game? Detect(IReadOnlyCollection<string> customExes)
        {
            Game? found = null;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (found != null || p.Id <= 4) continue;

                    string? path = GetExePath(p.Id);
                    if (path == null) continue;
                    string exe = Path.GetFileName(path);

                    string? name = null;
                    foreach (var custom in customExes)
                        if (string.Equals(custom, exe, StringComparison.OrdinalIgnoreCase))
                            name = FriendlyName(path);

                    name ??= LibraryGameName(path, exe);
                    if (name == null) continue;

                    // Must have a real window (skips background helpers and services)
                    if (p.MainWindowHandle == IntPtr.Zero) continue;

                    found = new Game(name, p.Id, path);
                }
                catch
                {
                    // Process exited or access denied: skip it
                }
                finally
                {
                    p.Dispose();
                }
            }
            return found;
        }

        // Name from the library folder, or null if this isn't in a game library
        private static string? LibraryGameName(string path, string exe)
        {
            foreach (var ignored in IgnoredFolders)
                if (path.Contains(ignored, StringComparison.OrdinalIgnoreCase)) return null;

            string lowerExe = exe.ToLowerInvariant();
            foreach (var word in IgnoredExeWords)
                if (lowerExe.Contains(word)) return null;

            foreach (var marker in LibraryMarkers)
            {
                int i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (i < 0) continue;
                string rest = path.Substring(i + marker.Length);
                int slash = rest.IndexOf('\\');
                return slash > 0 ? rest.Substring(0, slash) : null;
            }
            return null;
        }

        // Name for a game you added yourself: the product name from the .exe, else the file name
        private static string FriendlyName(string path)
        {
            if (Path.GetFileName(path).Equals("RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase)) return "Roblox";
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
            }
            catch { }
            return Path.GetFileNameWithoutExtension(path);
        }

        // ---------- The game's real window ----------
        // Games often show a splash screen or launcher window first. The biggest visible,
        // normal window of the process is almost always the actual game.
        public static IntPtr FindBestWindow(int processId)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != processId || !IsWindowVisible(hwnd)) return true;
                if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;                 // dialogs, popups
                if ((GetWindowLongW(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true; // overlays, tool windows
                if (!GetWindowRect(hwnd, out RECT r)) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (r.Right - r.Left < 200 || r.Bottom - r.Top < 150) return true;          // tiny helper windows
                if (area > bestArea) { bestArea = area; best = hwnd; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        public static long WindowArea(IntPtr hwnd) =>
            hwnd != IntPtr.Zero && IsWindow(hwnd) && GetWindowRect(hwnd, out RECT r)
                ? (long)(r.Right - r.Left) * (r.Bottom - r.Top) : 0;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        private const uint GW_OWNER = 4;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x80;

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        // ---------- Windows API: a process's .exe path (works without admin rights) ----------
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static string? GetExePath(int processId)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }
    }
}
