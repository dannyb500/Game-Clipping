using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Game_Clipping
{
    public sealed partial class MainWindow : Window
    {
        [DllImport("kernel32.dll")] private static extern bool AllocConsole();
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
        [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr h, out uint mode);
        [DllImport("kernel32.dll")] private static extern bool SetConsoleMode(IntPtr h, uint mode);

        private HotkeyManager hotkeys;
        private DispatcherQueueTimer timer;
        private bool gameRunning = false;

        public MainWindow()
        {
            InitializeComponent();

            AllocConsole();

            // Turn off QuickEdit, so clicking the console can't freeze the app
            IntPtr input = GetStdHandle(-10);             // STD_INPUT_HANDLE
            if (GetConsoleMode(input, out uint mode))
            {
                mode &= ~0x0040u;                         // ENABLE_QUICK_EDIT_MODE off
                mode |= 0x0080u;                          // ENABLE_EXTENDED_FLAGS
                SetConsoleMode(input, mode);
            }

            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
            Log("Console ready");

            // game detection
            timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.Tick += OnTick;
            timer.Start();

            // hotkey
            hotkeys = new HotkeyManager(this);
            bool ok = hotkeys.Register(1, HotkeyManager.MOD_ALT, HotkeyManager.VK_F9);
            Log(ok ? "Alt+F9 registered" : "FAILED to register Alt+F9");
            hotkeys.HotkeyPressed += OnHotkey;

            // engine
            Log($"Engine version: {ClipEngine.Engine_Version()}");
            ClipEngine.Engine_Start(30);

            this.Closed += (s, e) =>
            {
                ClipEngine.Engine_Stop();
                hotkeys.Dispose();
            };
        }

        private static void Log(string message)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        }

        private void OnTick(DispatcherQueueTimer sender, object args)
        {
            bool running = Process.GetProcessesByName("notepad").Length > 0;

            if (running && !gameRunning)
            {
                StatusText.Text = "Game running: Notepad";
                gameRunning = true;
                Log("Game opened");
            }
            else if (!running && gameRunning)
            {
                StatusText.Text = "No game running";
                gameRunning = false;
                Log("Game closed");
            }
        }

        private async void OnHotkey(int id)
        {
            if (id != 1) return;

            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clipper");
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, $"clip_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");

            StatusText.Text = "Saving...";
            int result = await Task.Run(() => ClipEngine.Engine_SaveClip(file));

            StatusText.Text = result == 0 ? $"Saved: {file}" : $"Save failed (code {result})";
            Log(StatusText.Text);
        }
    }
}