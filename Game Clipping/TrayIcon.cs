using System;
using System.Runtime.InteropServices;

namespace Game_Clipping
{
    // An icon in the notification area (by the clock), using the Windows Shell API directly.
    // Left-click opens the app; right-click shows Open / Save clip / Quit.
    public sealed class TrayIcon : IDisposable
    {
        public event Action? OpenRequested;
        public event Action? SaveClipRequested;
        public event Action? QuitRequested;
        public Func<bool>? CanSaveClip;   // greys out "Save clip" when the buffer is off
        public string HotkeyText { get; set; } = "Alt+F9";

        private readonly IntPtr hwnd;
        private readonly SubclassProc proc;            // kept in a field so it isn't garbage-collected
        private readonly uint taskbarCreatedMsg;       // sent when Explorer restarts: we must re-add the icon
        private NOTIFYICONDATAW data;
        private bool added;

        private const uint CallbackMsg = 0x8000 + 1;   // WM_APP + 1: Windows sends icon clicks as this message
        private const int SubclassId = 2;              // HotkeyManager uses 1

        public TrayIcon(IntPtr windowHandle, string tooltip)
        {
            hwnd = windowHandle;
            taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

            data = new NOTIFYICONDATAW
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
                hWnd = hwnd,
                uID = 1,
                uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
                uCallbackMessage = CallbackMsg,
                hIcon = LoadAppIcon(),
                szTip = tooltip,
                szInfo = "",
                szInfoTitle = "",
            };

            proc = WndProc;
            SetWindowSubclass(hwnd, proc, (IntPtr)SubclassId, IntPtr.Zero);
            Add();
        }

        public void SetTooltip(string text)
        {
            data.szTip = text.Length > 127 ? text.Substring(0, 127) : text;
            if (added) Shell_NotifyIconW(NIM_MODIFY, ref data);
        }

        private void Add() => added = Shell_NotifyIconW(NIM_ADD, ref data);

        private IntPtr WndProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData)
        {
            if (msg == CallbackMsg)
            {
                switch ((int)lParam & 0xFFFF)
                {
                    case WM_LBUTTONUP: OpenRequested?.Invoke(); break;
                    case WM_RBUTTONUP: ShowMenu(); break;
                }
                return IntPtr.Zero;
            }
            if (msg == taskbarCreatedMsg) Add();   // Explorer restarted
            return DefSubclassProc(h, msg, wParam, lParam);
        }

        private void ShowMenu()
        {
            const uint OPEN = 1, SAVE = 2, QUIT = 3;
            IntPtr menu = CreatePopupMenu();
            AppendMenuW(menu, MF_STRING, OPEN, "Open Game Clipping");
            AppendMenuW(menu, MF_STRING | (CanSaveClip?.Invoke() == false ? MF_GRAYED : 0), SAVE, $"Save clip\t{HotkeyText}");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, QUIT, "Quit");

            GetCursorPos(out POINT pt);
            SetForegroundWindow(hwnd); // needed, or the menu won't close when you click elsewhere
            int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.X, pt.Y, 0, hwnd, IntPtr.Zero);
            DestroyMenu(menu);

            switch ((uint)cmd)
            {
                case OPEN: OpenRequested?.Invoke(); break;
                case SAVE: SaveClipRequested?.Invoke(); break;
                case QUIT: QuitRequested?.Invoke(); break;
            }
        }

        // The app's own icon if it has one, else the standard Windows app icon
        private static IntPtr LoadAppIcon()
        {
            string? exe = Environment.ProcessPath;
            if (exe != null && ExtractIconExW(exe, 0, IntPtr.Zero, out IntPtr small, 1) > 0 && small != IntPtr.Zero)
                return small;
            return LoadIconW(IntPtr.Zero, (IntPtr)32512); // IDI_APPLICATION
        }

        public void Dispose()
        {
            if (added) { Shell_NotifyIconW(NIM_DELETE, ref data); added = false; }
            RemoveWindowSubclass(hwnd, proc, (IntPtr)SubclassId);
        }

        // ---------- Windows API ----------
        private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
        private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
        private const int WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205;
        private const uint MF_STRING = 0, MF_GRAYED = 1, MF_SEPARATOR = 0x800;
        private const uint TPM_RIGHTBUTTON = 0x2, TPM_BOTTOMALIGN = 0x20, TPM_RETURNCMD = 0x100;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconExW(string file, int index, IntPtr large, out IntPtr small, uint count);
        [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr instance, IntPtr name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, uint id, string? text);
        [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, IntPtr id, IntPtr refData);
        [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, IntPtr id);
        [DllImport("comctl32.dll")] private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
