using Microsoft.UI.Xaml;
using System;   // lets you "await" Windows APIs (pickers, files)
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.IO;
using Microsoft.UI.Input;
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
            SelectByTag(CaptureBox, ClipperState.Settings.CaptureGameWindow ? "window" : "screen");
            SelectByTag(QualityBox, ClipperState.Settings.BitrateKbps.ToString());
            SelectByTag(FpsBox, ClipperState.Settings.Fps.ToString());
            HotkeyText.Text = ClipperState.HotkeyText;
            TraySwitch.IsOn = ClipperState.Settings.CloseToTray;
            loading = false;
            RefreshGames();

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
        }

        private void AudioSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (!loading) ClipperState.SetRecordAudio(AudioSwitch.IsOn);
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
