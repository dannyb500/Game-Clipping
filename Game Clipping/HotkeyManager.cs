using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Game_Clipping
{
    public sealed class HotkeyManager : IDisposable
    {
        // Values from the Windows headers
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_SHIFT = 0x0004;
        const uint MOD_NOREPEAT = 0x4000;
        public const uint VK_F9 = 0x78;
        public const uint VK_F10 = 0x79;
        const uint WM_HOTKEY = 0x0312;

        // Declarations of the Windows functions we call
        delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("comctl32.dll")]
        static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, IntPtr id, IntPtr refData);
        [DllImport("comctl32.dll")]
        static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, IntPtr id);
        [DllImport("comctl32.dll")]
        static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly IntPtr hwnd;
        private readonly SubclassProc proc; // kept in a field so it isn't garbage-collected
        private readonly System.Collections.Generic.List<int> ids = new();

        // Other code subscribes to this to hear about presses
        public event Action<int>? HotkeyPressed;

        public HotkeyManager(Window window)
        {
            hwnd = WindowNative.GetWindowHandle(window); // the window's HWND
            proc = WndProc;
            SetWindowSubclass(hwnd, proc, (IntPtr)1, IntPtr.Zero);
        }

        public bool Register(int id, uint modifiers, uint key)
        {
            bool ok = RegisterHotKey(hwnd, id, modifiers | MOD_NOREPEAT, key);
            if (ok) ids.Add(id);
            return ok;
        }

        public void Unregister(int id)
        {
            UnregisterHotKey(hwnd, id);
            ids.Remove(id);
        }

        // Sees every message for the window, like your old WndProc
        private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr id, IntPtr refData)
        {
            if (msg == WM_HOTKEY)
                HotkeyPressed?.Invoke(wParam.ToInt32()); // wParam = hotkey ID

            return DefSubclassProc(hWnd, msg, wParam, lParam); // pass everything on
        }

        public void Dispose()
        {
            foreach (var hotkeyId in ids) UnregisterHotKey(hwnd, hotkeyId);
            RemoveWindowSubclass(hwnd, proc, (IntPtr)1);
        }
    }
}