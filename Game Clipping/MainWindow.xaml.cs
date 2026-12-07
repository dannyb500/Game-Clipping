using Game_Clipping.Pages;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;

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
        private readonly GameDetector detector = new();
        private bool detecting;        // a detection pass is already running
        private bool engineRunning;
        private IntPtr capturedWindow;  // the game window the engine was given at its last start
        private readonly TrayIcon tray;
        private bool quitting;         // true when really exiting (not just hiding to the tray)

        public MainWindow()
        {
            InitializeComponent();
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 800));
            SetUpTitleBar();
            ClipperState.WindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);

            // Tray icon by the clock
            tray = new TrayIcon(ClipperState.WindowHandle, "Game Clipping");
            tray.OpenRequested += ShowWindow;
            tray.SaveClipRequested += () => OnHotkey(1);
            tray.QuitRequested += Quit;
            tray.CanSaveClip = () => engineRunning;

            // The X button hides to the tray (unless turned off in Settings, or we're quitting)
            AppWindow.Closing += (s, e) =>
            {
                if (quitting || !ClipperState.Settings.CloseToTray) return;
                e.Cancel = true;
                AppWindow.Hide();
                ShowTrayHintOnce();
            };

#if DEBUG
            AllocConsole();
            IntPtr input = GetStdHandle(-10);
            if (GetConsoleMode(input, out uint mode))
            {
                mode &= ~0x0040u;   // QuickEdit off
                mode |= 0x0080u;
                SetConsoleMode(input, mode);
            }
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
#endif
            Log("Console ready");

            // Start on the Library page
            NavigateTo("Library");

            // Windows notifications ("Clip saved" with Open / Trim buttons).
            // Subscribe BEFORE Register, as the Windows App SDK requires.
            AppNotificationManager.Default.NotificationInvoked += OnNotificationInvoked;
            AppNotificationManager.Default.Register();

            // game detection
            timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.Tick += OnTick;
            timer.Start();

            // hotkey
            hotkeys = new HotkeyManager(this);
            bool ok = hotkeys.Register(1, ClipperState.Settings.HotkeyModifiers, ClipperState.Settings.HotkeyKey);
            Log(ok ? $"{ClipperState.HotkeyText} registered" : $"FAILED to register {ClipperState.HotkeyText}");
            tray.HotkeyText = ClipperState.HotkeyText;

            // While Settings is waiting for a new shortcut, the current one must not fire
            ClipperState.HotkeyPaused = paused =>
            {
                if (paused) hotkeys.Unregister(1);
                else hotkeys.Register(1, ClipperState.Settings.HotkeyModifiers, ClipperState.Settings.HotkeyKey);
            };

            // Settings › Save clip shortcut: swap to the new key, or keep the old one if it's taken
            ClipperState.HotkeyChanger = (mods, key) =>
            {
                hotkeys.Unregister(1); // (already unregistered while picking; harmless twice)
                if (hotkeys.Register(1, mods, key))
                {
                    tray.HotkeyText = ClipperState.FormatHotkey(mods, key);
                    DispatcherQueue.TryEnqueue(UpdateStatus);
                    return true;
                }
                hotkeys.Register(1, ClipperState.Settings.HotkeyModifiers, ClipperState.Settings.HotkeyKey);
                return false;
            };
            hotkeys.HotkeyPressed += OnHotkey;

            // engine: starts now, or when a game opens (Settings › Only record while a game is running)
            Log($"Engine version: {ClipEngine.Engine_Version()}");
            _ = ClipStorage.EnforceLimitAsync();   // in case the limit was lowered last time
            _ = UpdateChecker.CheckAsync();        // newer version on GitHub? (once a day)
            ApplyEngineState();
            ClipperState.GameSettingsChanged += () => { ApplyEngineState(); OnTick(timer, null!); };

            // Library's Trim button → switch to the Editor tab
            ClipperState.OpenEditorRequested += () => NavigateTo("Editor");
            ClipperState.OpenSettingsRequested += () => NavigateTo("Settings");
            ClipperState.OpenLibraryRequested += () => NavigateTo("Library");

            // Clear filters (in the Library) empties the search box too
            ClipperState.SearchChanged += () =>
            {
                if (TitleSearch.Text != ClipperState.SearchText) TitleSearch.Text = ClipperState.SearchText;
            };

            // Settings changed the clip length → restart the engine with the new buffer size
            ClipperState.ClipLengthChanged += RestartEngine;
            ClipperState.EngineSettingsChanged += () =>
            {
                // Start or stop if needed (e.g. switched to Full screen with no game open), else restart with the new settings
                bool wasRunning = engineRunning;
                ApplyEngineState();
                if (wasRunning && engineRunning) RestartEngine();
            };

            this.Closed += (s, e) =>
            {
                timer.Stop();
                tray.Dispose();
                if (engineRunning) ClipEngine.Engine_Stop();
                hotkeys.Dispose();
                AppNotificationManager.Default.Unregister();
            };
        }

        // ---------- Window / tray ----------
        public void ShowWindow()
        {
            AppWindow.Show();
            if (AppWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Minimized)
                p.Restore();
            Activate();
        }

        private void Quit()
        {
            quitting = true;
            Close(); // runs the Closed handler: stops the engine, removes the tray icon
        }

        private void ShowTrayHintOnce()
        {
            if (ClipperState.Settings.TrayHintShown) return;
            ClipperState.Settings.TrayHintShown = true;
            ClipperState.Settings.Save();

            AppNotificationManager.Default.Show(new AppNotificationBuilder()
                .AddText("Game Clipping is still running")
                .AddText("It keeps recording in the background. Right-click the tray icon to quit.")
                .BuildNotification());
        }

        // ---------- Title bar ----------
        private void SetUpTitleBar()
        {
            ExtendsContentIntoTitleBar = true;          // our XAML draws the title bar
            SetTitleBar(AppTitleBar);                   // drag the window by it
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;   // 48 px caption buttons
            AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;

            // Window + taskbar icon: the one built into the .exe (Assets\AppIcon.ico)
            string? exe = Environment.ProcessPath;
            if (exe != null && ExtractIconExW(exe, 0, out IntPtr large, IntPtr.Zero, 1) > 0 && large != IntPtr.Zero)
                AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(large));

            // The search box sits in the title bar, so tell Windows clicks there are for it, not for dragging
            TitleSearch.SizeChanged += (s, e) => UpdateTitleBarRegions();
            AppTitleBar.SizeChanged += (s, e) => UpdateTitleBarRegions();
        }

        private void UpdateTitleBarRegions()
        {
            if (TitleSearch.XamlRoot == null) return;
            var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (TitleSearch.Visibility != Visibility.Visible)
            {
                source.ClearRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough);
                return;
            }
            double scale = TitleSearch.XamlRoot.RasterizationScale;
            var box = TitleSearch.TransformToVisual(null).TransformBounds(
                new Windows.Foundation.Rect(0, 0, TitleSearch.ActualWidth, TitleSearch.ActualHeight));
            source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, new[]
            {
                new Windows.Graphics.RectInt32((int)(box.X * scale), (int)(box.Y * scale),
                                               (int)(box.Width * scale), (int)(box.Height * scale))
            });
        }

        private void TitleSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput || sender.Text.Length == 0)
                ClipperState.SetSearch(sender.Text);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconExW(string file, int index, out IntPtr large, IntPtr small, uint count);

        // ---------- Navigation ----------
        private string currentPage = "";

        private void Nav_Click(object sender, RoutedEventArgs e) => NavigateTo((string)((Button)sender).Tag);

        private void NavigateTo(string page)
        {
            // Editor always reloads (a new clip may have been picked); other tabs only if not already there
            if (page == currentPage && page != "Editor") return;
            currentPage = page;

            // Highlight the chosen tab: soft background + accent bar
            foreach (var (button, pill, tag) in new[] { (NavLibrary, NavLibraryPill, "Library"), (NavEditor, NavEditorPill, "Editor"), (NavSettings, NavSettingsPill, "Settings") })
            {
                bool on = tag == page;
                button.Background = on
                    ? (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"]
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                pill.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }

            // The search box only makes sense on the Library
            TitleSearch.Visibility = page == "Library" ? Visibility.Visible : Visibility.Collapsed;
            UpdateTitleBarRegions();

            switch (page)
            {
                case "Library":  ContentFrame.Navigate(typeof(LibraryPage)); break;
                case "Editor":   ContentFrame.Navigate(typeof(EditorPage)); break;
                case "Settings": ContentFrame.Navigate(typeof(SettingsPage)); break;
            }
        }

        private static void Log(string message)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        }

        // ---------- Game detection ----------
        private async void OnTick(DispatcherQueueTimer sender, object args)
        {
            if (detecting) return;
            detecting = true;
            try
            {
                var custom = ClipperState.Settings.CustomGames.ToArray();
                var (game, bestWindow) = await Task.Run(() =>
                {
                    var g = detector.Detect(custom);   // off the UI thread
                    return (g, g != null ? GameDetector.FindBestWindow(g.ProcessId) : IntPtr.Zero);
                });
                string? name = game?.Name;

                if (name != ClipperState.CurrentGame)
                {
                    Log(name != null ? $"Game detected: {name} ({game!.ExePath})" : $"Game closed: {ClipperState.CurrentGame}");
                    bool wasRunning = engineRunning;
                    ClipperState.SetCurrentGame(name, game?.ProcessId);
                    ApplyEngineState();

                    // Already recording without a game (Only-while-gaming off)? Switch to the game
                    if (wasRunning && engineRunning) RestartEngine();
                }
                else if (game != null && game.ProcessId != ClipperState.CurrentGameProcessId)
                {
                    // Same game, new process (e.g. its launcher handed over to the game itself)
                    Log($"{name} restarted as a new process, following it");
                    ClipperState.SetCurrentGame(name, game.ProcessId);
                    RestartEngine();
                }
                else if (engineRunning && bestWindow != IntPtr.Zero && bestWindow != capturedWindow
                         && GameDetector.WindowArea(bestWindow) > GameDetector.WindowArea(capturedWindow))
                {
                    // A bigger window appeared (splash screen -> the real game window)
                    Log("Game window changed, switching to it");
                    RestartEngine();
                }
            }
            finally
            {
                detecting = false;
            }
        }

        // Starts or stops the replay buffer depending on the setting and whether a game is running
        private void ApplyEngineState()
        {
            // Full screen records all the time. "Only record while a game is running" is for Game window mode,
            // which has nothing to record without a game.
            var st = ClipperState.Settings;
            bool shouldRun = !st.CaptureGameWindow || !st.OnlyWhileGaming || ClipperState.CurrentGame != null;

            if (shouldRun && !engineRunning)
            {
                ConfigureEngine();
                ClipEngine.Engine_Start(ClipperState.Settings.ClipSeconds);
                engineRunning = true;
                Log("Replay buffer started");
            }
            else if (!shouldRun && engineRunning)
            {
                ClipEngine.Engine_Stop();
                engineRunning = false;
                Log("Replay buffer stopped");
            }
            UpdateStatus();
        }

        private void ConfigureEngine()
        {
            var st = ClipperState.Settings;
            ClipEngine.Engine_Configure(st.Fps, st.BitrateKbps, st.RecordAudio ? 1 : 0);
            ClipEngine.Engine_ConfigureMic(st.RecordAudio && st.MicEnabled ? 1 : 0, st.MicDeviceId, (float)st.MicVolume);

            // The game's real window: picks the monitor, and is what "Game window" mode records
            int? pid = ClipperState.CurrentGameProcessId;
            capturedWindow = pid is int p ? GameDetector.FindBestWindow(p) : IntPtr.Zero;
            ClipEngine.Engine_SetCaptureTarget(capturedWindow, st.CaptureGameWindow ? 1 : 0);
            IntPtr chosenMonitor = st.CaptureGameWindow ? IntPtr.Zero : Monitors.Find(st.CaptureMonitor);
            ClipEngine.Engine_SetCaptureMonitor(chosenMonitor);

            // Only the game's sound, or everything you hear
            ClipEngine.Engine_ConfigureAudioSource(st.GameAudioOnly && pid != null ? 1 : 0, (uint)(pid ?? 0));

            Log(chosenMonitor != IntPtr.Zero ? $"Capture: {st.CaptureMonitor}"
                : capturedWindow == IntPtr.Zero ? "Capture: main monitor (no game window)"
                : st.CaptureGameWindow ? "Capture: game window" : "Capture: the game's monitor");
            Log(st.GameAudioOnly && pid != null ? "Audio: game only" : "Audio: everything you hear");
        }

        // A setting the engine reads at start changed: restart it (this clears the buffer)
        private void RestartEngine()
        {
            if (engineRunning)
            {
                ClipEngine.Engine_Stop();
                ConfigureEngine();
                ClipEngine.Engine_Start(ClipperState.Settings.ClipSeconds);
                Log("Engine restarted with new settings");
            }
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            string? game = ClipperState.CurrentGame;
            if (!engineRunning)
            {
                ClipperState.SetStatus("Waiting for a game · the replay buffer starts by itself when one opens");
                tray.SetTooltip("Game Clipping · waiting for a game");
            }
            else
            {
                ClipperState.SetStatus($"Replay buffer is on{(game != null ? $" · {game}" : "")} · keeping the last {ClipperState.Settings.ClipSeconds} seconds · {ClipperState.HotkeyText} to save");
                tray.SetTooltip($"Game Clipping · recording{(game != null ? $" {game}" : "")}");
            }
        }

        // ---------- Saving a clip ----------
        private async void OnHotkey(int id)
        {
            if (id != 1) return;

            if (!engineRunning)
            {
                Log("Save pressed, but the replay buffer is off (no game running)");
                if (ClipperState.Settings.ShowOverlay)
                    ClipEngine.Engine_ShowOverlay("Not recording", "No game is running right now", 2500, 0);
                return;
            }

            // File name: "<Game>_<date>_<time>.mp4", so the Library can show and filter by game
            var st0 = ClipperState.Settings;
            string game = ClipperState.CurrentGame ?? "Desktop";
            game = string.Join("", game.Split(Path.GetInvalidFileNameChars())).Trim();
            // Each game in its own folder (if on)
            string folder = st0.FolderPerGame ? Path.Combine(ClipperState.ClipFolder, game) : ClipperState.ClipFolder;
            Directory.CreateDirectory(folder);
            string file = Path.Combine(folder, $"{game}_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");

            int result = await Task.Run(() => ClipEngine.Engine_SaveClip(file));
            Log(result == 0 ? $"Saved: {file}" : $"Save failed (code {result})");

            var st = ClipperState.Settings;
            if (result == 0)
            {
                if (st.PlaySaveSound) SaveSound.Play();
                ClipperState.NotifyClipsChanged(); // the Library page refreshes itself

                // Storage limit: clear out the oldest clips if the folder is now too big
                _ = ClipStorage.EnforceLimitAsync().ContinueWith(t =>
                {
                    if (t.Result > 0) { Log($"Storage limit: deleted {t.Result} old clip(s)"); ClipperState.NotifyClipsChanged(); }
                });
                if (st.ShowOverlay)
                    ClipEngine.Engine_ShowOverlay("Clip saved", $"{ClipperState.CurrentGame ?? "Desktop"} · last {st.ClipSeconds} seconds", 2500, 1);
                if (st.ShowNotification)
                    await ShowClipSavedNotification(file);
            }
            else if (st.ShowOverlay)
            {
                ClipEngine.Engine_ShowOverlay("Couldn't save clip", "The buffer may still be filling, try again", 3000, 0);
            }
        }

        // ---------- Notification (design A) ----------
        private async Task ShowClipSavedNotification(string clipPath)
        {
            var builder = new AppNotificationBuilder()
                .AddArgument("action", "open").AddArgument("path", clipPath)   // clicking the body = Open
                .AddText("Clip saved")
                .AddText($"{ClipperState.CurrentGame ?? "Desktop"} · last {ClipperState.Settings.ClipSeconds} seconds")
                .AddButton(new AppNotificationButton("Open")
                    .AddArgument("action", "open").AddArgument("path", clipPath))
                .AddButton(new AppNotificationButton("Trim")
                    .AddArgument("action", "trim").AddArgument("path", clipPath));

            // Thumbnail: save a small picture of the clip and show it in the notification
            try
            {
                string thumbDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameClipping", "thumbs");
                Directory.CreateDirectory(thumbDir);
                string thumbPath = Path.Combine(thumbDir, Path.GetFileNameWithoutExtension(clipPath) + ".jpg");

                var file = await StorageFile.GetFileFromPathAsync(clipPath);
                using (var thumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 360))
                using (var output = File.Create(thumbPath))
                {
                    await thumb.AsStreamForRead().CopyToAsync(output);
                }
                builder.SetInlineImage(new Uri(thumbPath));
            }
            catch (Exception ex)
            {
                Log($"No thumbnail for notification: {ex.Message}"); // still show it, just without the picture
            }

            AppNotificationManager.Default.Show(builder.BuildNotification());
        }

        // Runs when a notification (or one of its buttons) is clicked. Comes in on a background thread.
        private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
        {
            args.Arguments.TryGetValue("action", out string? action);
            args.Arguments.TryGetValue("path", out string? path);
            if (path == null || !File.Exists(path)) return;

            DispatcherQueue.TryEnqueue(() =>
            {
                if (action == "trim")
                {
                    ShowWindow();                     // bring the window back, even from the tray
                    ClipperState.OpenInEditor(path);  // switches to the Editor with this clip
                }
                else
                {
                    // Open in the default video player
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
            });
        }
    }
}
