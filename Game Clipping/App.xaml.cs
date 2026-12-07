using Microsoft.UI.Xaml;
using System;
using System.Linq;
using System.Threading;

namespace Game_Clipping
{
    public partial class App : Application
    {
        private MainWindow? _window;

        // Only one copy of the app may run (two would fight over the hotkey and the capture).
        private static Mutex? _singleInstance;
        private static EventWaitHandle? _showSignal;
        private const string MutexName = "GameClipping.SingleInstance";
        private const string ShowSignalName = "GameClipping.ShowWindow";

        public App()
        {
            InitializeComponent();
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            _singleInstance = new Mutex(true, MutexName, out bool isFirst);
            if (!isFirst)
            {
                // Already running (probably in the tray): ask that copy to show itself, then quit
                try { EventWaitHandle.OpenExisting(ShowSignalName).Set(); } catch { }
                Exit();
                return;
            }

            _window = new MainWindow();

            // Listen for a second launch asking us to show the window
            _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
            var window = _window;
            new Thread(() =>
            {
                while (_showSignal.WaitOne())
                    window.DispatcherQueue.TryEnqueue(window.ShowWindow);
            }) { IsBackground = true }.Start();

            // "--tray" = started with Windows: stay hidden in the notification area
            bool startHidden = Environment.GetCommandLineArgs().Contains("--tray");
            if (!startHidden) _window.Activate();
        }
    }
}
