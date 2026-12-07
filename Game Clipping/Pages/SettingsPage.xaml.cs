using Microsoft.UI.Xaml;
using System;   // lets you "await" Windows APIs (pickers, files)
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.IO;
using Microsoft.UI.Input;
using Windows.Devices.Enumeration;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace Game_Clipping.Pages
{
    // Design A's settings. Only settings that really work are shown;
    // quality, audio and game options get added when the engine supports changing them.
    public sealed partial class SettingsPage : Page
    {
        private bool loading;

        public SettingsPage()
        {
            InitializeComponent();

            loading = true;
            foreach (ComboBoxItem item in LengthBox.Items)
                if ((string)item.Tag == ClipperState.Settings.ClipSeconds.ToString())
                    LengthBox.SelectedItem = item;
            loading = false;

            FolderText.Text = ClipperState.ClipFolder;

            loading = true;
            OnlyGamingSwitch.IsOn = ClipperState.Settings.OnlyWhileGaming;
            StartupSwitch.IsOn = StartupHelper.IsEnabled;
            AudioSwitch.IsOn = ClipperState.Settings.RecordAudio;
            SelectByTag(AudioSourceBox, ClipperState.Settings.GameAudioOnly ? "game" : "all");
            MicSwitch.IsOn = ClipperState.Settings.MicEnabled;
            MicVolumeSlider.Value = ClipperState.Settings.MicVolume * 100;
            MicVolumeText.Text = $"{MicVolumeSlider.Value:0}%";
            OverlaySwitch.IsOn = ClipperState.Settings.ShowOverlay;
            NotificationSwitch.IsOn = ClipperState.Settings.ShowNotification;
            SoundSwitch.IsOn = ClipperState.Settings.PlaySaveSound;
            FolderPerGameSwitch.IsOn = ClipperState.Settings.FolderPerGame;
            foreach (var style in SaveSound.Styles) SoundStyleBox.Items.Add(style);
            SoundStyleBox.SelectedItem = ClipperState.Settings.SaveSoundStyle;
            if (SoundStyleBox.SelectedIndex < 0) SoundStyleBox.SelectedIndex = 0;
            SoundVolumeSlider.Value = ClipperState.Settings.SaveSoundVolume;
            SoundVolumeText.Text = $"{ClipperState.Settings.SaveSoundVolume}%";
            SelectByTag(StorageBox, ClipperState.Settings.StorageLimitGB.ToString());
            if (StorageBox.SelectedIndex < 0) StorageBox.SelectedIndex = 0;
            _ = UpdateStorageTextAsync();
            UpdateMicRows();
            SelectByTag(CaptureBox, ClipperState.Settings.CaptureGameWindow ? "window" : "screen");
            LoadMonitors();
            SelectByTag(QualityBox, ClipperState.Settings.BitrateKbps.ToString());
            SelectByTag(FpsBox, ClipperState.Settings.Fps.ToString());
            HotkeyText.Text = ClipperState.HotkeyText;
            TraySwitch.IsOn = ClipperState.Settings.CloseToTray;
            loading = false;
            RefreshGames();
            _ = LoadMicDevicesAsync();

            // Keep "Detected right now" live while this page is open
            ClipperState.GameChanged += OnGameChanged;
            Unloaded += (s, e) => ClipperState.GameChanged -= OnGameChanged;
        }

        private void OnGameChanged() => DispatcherQueue.TryEnqueue(RefreshGames);

        private void RefreshGames()
        {
            DetectedText.Text = ClipperState.CurrentGame ?? "No game";
            CustomGamesList.ItemsSource = null;
            CustomGamesList.ItemsSource = ClipperState.Settings.CustomGames.ToArray();
        }

        private static void SelectByTag(ComboBox box, string tag)
        {
            foreach (ComboBoxItem item in box.Items)
                if ((string)item.Tag == tag) box.SelectedItem = item;
        }

        // ---------- Video and audio (restart the replay buffer) ----------
        private void Video_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading || QualityBox.SelectedItem is not ComboBoxItem q || FpsBox.SelectedItem is not ComboBoxItem f) return;
            ClipperState.SetVideo(int.Parse((string)f.Tag), int.Parse((string)q.Tag));
        }

        private void CaptureBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading || CaptureBox.SelectedItem is not ComboBoxItem item) return;
            ClipperState.SetCaptureGameWindow((string)item.Tag == "window");
            UpdateMonitorRow();
        }

        // ---------- Which monitor (full screen only) ----------
        private void LoadMonitors()
        {
            MonitorBox.Items.Clear();
            MonitorBox.Items.Add(new ComboBoxItem { Content = "Follow the game", Tag = "" });
            foreach (var m in Monitors.List())
                MonitorBox.Items.Add(new ComboBoxItem { Content = m.Label, Tag = m.DeviceName });

            string saved = ClipperState.Settings.CaptureMonitor;
            if (saved != "" && Monitors.Find(saved) == IntPtr.Zero)   // saved monitor is unplugged
                MonitorBox.Items.Add(new ComboBoxItem { Content = "Unplugged monitor (follows the game)", Tag = saved });
            SelectByTag(MonitorBox, saved);
            UpdateMonitorRow();
        }

        private void UpdateMonitorRow()
        {
            bool window = ClipperState.Settings.CaptureGameWindow;
            MonitorRow.Visibility = window ? Visibility.Collapsed : Visibility.Visible;

            // Full screen always records, game or not; the switch only matters for Game window
            OnlyGamingSwitch.IsEnabled = window;
            OnlyGamingHint.Text = window
                ? "Saves memory and GPU time when you're not playing"
                : "Full screen records all the time, even with no game open. This only applies to Game window";
        }

        private void MonitorBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading || MonitorBox.SelectedItem is not ComboBoxItem item) return;
            ClipperState.SetCaptureMonitor((string)item.Tag);
        }

        private void AudioSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            UpdateMicRows();
            if (!loading) ClipperState.SetRecordAudio(AudioSwitch.IsOn);
        }

        private void AudioSource_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (loading || AudioSourceBox.SelectedItem is not ComboBoxItem item) return;
            ClipperState.SetGameAudioOnly((string)item.Tag == "game");
        }

        // ---------- Microphone ----------
        private sealed record MicChoice(string Name, string Id) { public override string ToString() => Name; }

        private async System.Threading.Tasks.Task LoadMicDevicesAsync()
        {
            var choices = new System.Collections.Generic.List<MicChoice> { new("Windows default microphone", "") };
            try
            {
                foreach (var d in await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture))
                {
                    // WinRT IDs look like \\?\SWD#MMDEVAPI#{0.0.1.00000000}.{guid}#{...};
                    // the engine needs the part between "MMDEVAPI#" and the next "#"
                    int i = d.Id.IndexOf("MMDEVAPI#", StringComparison.OrdinalIgnoreCase);
                    if (i < 0) continue;
                    string rest = d.Id.Substring(i + 9);
                    int end = rest.IndexOf('#');
                    choices.Add(new(d.Name, end > 0 ? rest.Substring(0, end) : rest));
                }
            }
            catch { /* no access to the device list: default only */ }

            loading = true;
            MicDeviceBox.ItemsSource = choices;
            MicDeviceBox.SelectedItem = choices.Find(c => c.Id == ClipperState.Settings.MicDeviceId) ?? choices[0];
            loading = false;
        }

        private void UpdateMicRows()
        {
            // The mic is mixed into the game audio, so it needs audio recording on
            MicSwitch.IsEnabled = AudioSwitch.IsOn;
            AudioSourceRow.Visibility = AudioSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
            bool on = AudioSwitch.IsOn && MicSwitch.IsOn;
            MicDeviceRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            MicVolumeRow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            MicExpander.IsEnabled = AudioSwitch.IsOn;
            if (!loading) MicExpander.IsExpanded = on;   // opens when the mic is turned on
        }

        private void Mic_Changed(object sender, RoutedEventArgs e)
        {
            UpdateMicRows();
            SaveMic();
        }

        private void MicDevice_Changed(object sender, SelectionChangedEventArgs e) => SaveMic();

        // Dragging the slider fires many changes; save once it has stopped for a moment
        // (saving restarts the replay buffer, so don't do it on every step)
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? volumeTimer;

        private void MicVolume_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (MicVolumeText != null) MicVolumeText.Text = $"{e.NewValue:0}%";
            if (loading) return;
            if (volumeTimer == null)
            {
                volumeTimer = DispatcherQueue.CreateTimer();
                volumeTimer.Interval = TimeSpan.FromMilliseconds(600);
                volumeTimer.IsRepeating = false;
                volumeTimer.Tick += (t, a) => SaveMic();
            }
            volumeTimer.Stop();
            volumeTimer.Start();
        }

        private void SaveMic()
        {
            if (loading) return;
            string id = (MicDeviceBox.SelectedItem as MicChoice)?.Id ?? "";
            ClipperState.SetMic(MicSwitch.IsOn, id, MicVolumeSlider.Value / 100.0); // restarts the buffer
        }

        // ---------- When a clip is saved ----------
        private void Notify_Toggled(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            ClipperState.Settings.ShowOverlay = OverlaySwitch.IsOn;
            ClipperState.Settings.ShowNotification = NotificationSwitch.IsOn;
            ClipperState.Settings.PlaySaveSound = SoundSwitch.IsOn;
            ClipperState.Settings.Save();
        }

        private void FolderPerGame_Toggled(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            ClipperState.Settings.FolderPerGame = FolderPerGameSwitch.IsOn;
            ClipperState.Settings.Save();
        }

        private void TestSound_Click(object sender, RoutedEventArgs e) => SaveSound.Play();

        private void SoundStyle_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (loading || SoundStyleBox.SelectedItem is not string style) return;
            ClipperState.Settings.SaveSoundStyle = style;
            ClipperState.Settings.Save();
            SaveSound.Play();   // hear it straight away
        }

        private void SoundVolume_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (SoundVolumeText == null) return;   // (fires once while the page is still building)
            SoundVolumeText.Text = $"{SoundVolumeSlider.Value:0}%";
            if (loading) return;
            ClipperState.Settings.SaveSoundVolume = (int)SoundVolumeSlider.Value;
            ClipperState.Settings.Save();
        }

        // ---------- Storage limit ----------
        private async void StorageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading || StorageBox.SelectedItem is not ComboBoxItem item) return;
            ClipperState.Settings.StorageLimitGB = int.Parse((string)item.Tag);
            ClipperState.Settings.Save();

            int deleted = await ClipStorage.EnforceLimitAsync();   // apply straight away
            if (deleted > 0) ClipperState.NotifyClipsChanged();
            await UpdateStorageTextAsync();
        }

        private async System.Threading.Tasks.Task UpdateStorageTextAsync()
        {
            long bytes = await System.Threading.Tasks.Task.Run(ClipStorage.FolderBytes);
            string used = bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1048576.0:0} MB";
            StorageText.Text = ClipperState.Settings.StorageLimitGB > 0
                ? $"Using {used}. The oldest clips are deleted past the limit (favourites and edited clips are kept)"
                : $"Using {used}. Pick a limit to delete the oldest clips automatically (favourites and edited clips are kept)";
        }

        // ---------- Save clip shortcut ----------
        private async void ChangeHotkey_Click(object sender, RoutedEventArgs e)
        {
            uint newMods = 0, newKey = 0;
            var prompt = new TextBlock
            {
                Text = "Press the keys you want to use, e.g. Alt + F9.\nEsc cancels.",
                TextWrapping = TextWrapping.Wrap
            };
            var keysText = new TextBlock { Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], Margin = new Thickness(0, 12, 0, 0) };
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "New save clip shortcut",
                Content = new StackPanel { Children = { prompt, keysText } },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                IsPrimaryButtonEnabled = false,
                DefaultButton = ContentDialogButton.Close
            };

            dialog.PreviewKeyDown += (s, args) =>
            {
                var key = args.Key;
                if (key == VirtualKey.Escape) return; // let the dialog cancel
                args.Handled = true;

                // Ignore the modifier keys on their own; wait for the real key
                if (key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
                        or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
                        or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
                        or VirtualKey.LeftWindows or VirtualKey.RightWindows)
                    return;

                uint mods = 0;
                if (IsDown(VirtualKey.Menu)) mods |= 1;
                if (IsDown(VirtualKey.Control)) mods |= 2;
                if (IsDown(VirtualKey.Shift)) mods |= 4;

                // A plain letter or number on its own would fire while typing in game chat
                bool isFunctionKey = key >= VirtualKey.F1 && key <= VirtualKey.F24;
                if (mods == 0 && !isFunctionKey)
                {
                    keysText.Text = "Add Ctrl, Alt or Shift, or use an F key";
                    dialog.IsPrimaryButtonEnabled = false;
                    return;
                }

                newMods = mods;
                newKey = (uint)key;
                keysText.Text = ClipperState.FormatHotkey(newMods, newKey);
                dialog.IsPrimaryButtonEnabled = true;
            };

            ClipperState.HotkeyPaused?.Invoke(true);   // so pressing the current shortcut doesn't save a clip
            var result = await dialog.ShowAsync();
            ClipperState.HotkeyPaused?.Invoke(false);  // listen again (old shortcut) before any change
            if (result != ContentDialogResult.Primary) return;

            if (ClipperState.TryChangeHotkey(newMods, newKey))
                HotkeyText.Text = ClipperState.HotkeyText;
            else
                HotkeyText.Text = $"{ClipperState.FormatHotkey(newMods, newKey)} is used by another app · kept {ClipperState.HotkeyText}";
        }

        private static bool IsDown(VirtualKey key) =>
            InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

        private void StartupSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (!loading) StartupHelper.SetEnabled(StartupSwitch.IsOn);
        }

        private void TraySwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            ClipperState.Settings.CloseToTray = TraySwitch.IsOn;
            ClipperState.Settings.Save();
        }

        private void OnlyGamingSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (!loading) ClipperState.SetOnlyWhileGaming(OnlyGamingSwitch.IsOn);
        }

        private async void AddGame_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".exe");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, ClipperState.WindowHandle);

            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            ClipperState.AddCustomGame(file.Name); // matched by .exe name, wherever it's installed
            RefreshGames();
        }

        private void RemoveGame_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is string exe)
            {
                ClipperState.RemoveCustomGame(exe);
                RefreshGames();
            }
        }

        private void LengthBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (loading || LengthBox.SelectedItem is not ComboBoxItem item) return;
            ClipperState.SetClipSeconds(int.Parse((string)item.Tag)); // restarts the buffer
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(ClipperState.ClipFolder);
            Process.Start("explorer.exe", $"\"{ClipperState.ClipFolder}\"");
        }

        private async void Browse_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            // Desktop apps must tell the picker which window owns it
            WinRT.Interop.InitializeWithWindow.Initialize(picker, ClipperState.WindowHandle);

            var folder = await picker.PickSingleFolderAsync();
            if (folder == null) return;

            ClipperState.SetClipFolder(folder.Path);
            FolderText.Text = folder.Path;
        }
    }
}
