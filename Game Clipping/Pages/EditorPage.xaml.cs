using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.IO;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Game_Clipping.Pages
{
    // Design A's trim editor: player, draggable start/end handles, save the trimmed part as a new clip
    public sealed partial class EditorPage : Page
    {
        private string? clipPath;
        private double duration;          // seconds
        private uint videoW, videoH;      // clip size, for the crop preview
        private bool splitAudio;          // clip has separate game and mic tracks
        private MediaPlayer? micPlayer;   // plays the mic track alongside the preview
        private double start, end;        // trim range, seconds
        private bool updating;            // stops the NumberBoxes and handles from fighting each other
        private DispatcherQueueTimer? playheadTimer;

        private const double MinLength = 0.5; // shortest clip allowed, seconds

        public EditorPage()
        {
            InitializeComponent();
            KeyDown += Editor_KeyDown;
        }

        // ---------- Quick keys ----------
        private void Editor_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (clipPath == null || e.OriginalSource is TextBox || e.OriginalSource is NumberBox) return;   // typing a name
            var session = Player.MediaPlayer?.PlaybackSession;
            if (session == null) return;
            bool shift = IsDown(Windows.System.VirtualKey.Shift), ctrl = IsDown(Windows.System.VirtualKey.Control);
            double pos = session.Position.TotalSeconds, frame = 1.0 / 60;

            switch (e.Key)
            {
                case Windows.System.VirtualKey.Space: PlayPause_Click(this, new RoutedEventArgs()); break;
                case Windows.System.VirtualKey.I: StartHere_Click(this, new RoutedEventArgs()); break;
                case Windows.System.VirtualKey.O: EndHere_Click(this, new RoutedEventArgs()); break;
                case Windows.System.VirtualKey.Left: Seek(Math.Max(0, pos - (shift ? 5 : 1))); break;
                case Windows.System.VirtualKey.Right: Seek(Math.Min(duration, pos + (shift ? 5 : 1))); break;
                case (Windows.System.VirtualKey)188: Player.MediaPlayer!.Pause(); Seek(Math.Max(0, pos - frame)); break;          // ,
                case (Windows.System.VirtualKey)190: Player.MediaPlayer!.Pause(); Seek(Math.Min(duration, pos + frame)); break;   // .
                case Windows.System.VirtualKey.S when ctrl: Save_Click(this, new RoutedEventArgs()); break;
                default: return;
            }
            e.Handled = true;
        }

        private static bool IsDown(Windows.System.VirtualKey key) =>
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        private double PlayheadSeconds => Player.MediaPlayer?.PlaybackSession.Position.TotalSeconds ?? 0;

        private void StartHere_Click(object sender, RoutedEventArgs e)
        {
            start = Math.Clamp(PlayheadSeconds, 0, end - MinLength);
            Refresh();
        }

        private void EndHere_Click(object sender, RoutedEventArgs e)
        {
            end = Math.Clamp(PlayheadSeconds, start + MinLength, duration);
            Refresh();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            clipPath = ClipperState.CurrentClip;
            bool hasClip = clipPath != null && File.Exists(clipPath);
            EmptyPanel.Visibility = hasClip ? Visibility.Collapsed : Visibility.Visible;
            HeaderPanel.Visibility = EditorPanel.Visibility = hasClip ? Visibility.Visible : Visibility.Collapsed;
            if (!hasClip) return;

            var file = await StorageFile.GetFileFromPathAsync(clipPath);
            var props = await file.Properties.GetVideoPropertiesAsync();
            videoW = props.Width; videoH = props.Height;

            // Separate game / mic tracks? (recorded with the mic on)
            var probe = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            splitAudio = probe.EmbeddedAudioTracks.Count >= 3;
            GameVolumeSlider.Value = MicVolumeSlider.Value = 100;
            GameLabel.Text = splitAudio ? "Game" : "Sound";
            MicRow.Visibility = splitAudio ? Visibility.Visible : Visibility.Collapsed;
            gameMuted = micMuted = false;
            UpdateMuteIcons();
            UpdateAudioNote();
            duration = props.Duration.TotalSeconds;
            start = 0;
            end = duration;

            string name = Path.GetFileNameWithoutExtension(clipPath);
            TitleText.Text = name;
            FileText.Text = clipPath;
            NameBox.Text = name + "_trim";
            StartBox.Minimum = 0; StartBox.Maximum = duration;
            EndBox.Minimum = 0;   EndBox.Maximum = duration;

            // Preview: main player plays the game track; a hidden second player plays the mic track,
            // kept in step with it, so the sliders can be heard straight away
            var item = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
            if (splitAudio) item.AudioTracksChanged += (s, a) => { if (s.AudioTracks.Count >= 3) s.AudioTracks.SelectedIndex = 1; };
            Player.Source = item;
            micPlayer?.Dispose();
            micPlayer = null;
            if (splitAudio)
            {
                var micItem = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
                micItem.AudioTracksChanged += (s, a) => { if (s.AudioTracks.Count >= 3) s.AudioTracks.SelectedIndex = 2; };
                micPlayer = new MediaPlayer { Source = micItem, IsVideoFrameServerEnabled = false };
            }
            ApplyPreviewVolume();

            // Move the playhead and loop playback inside the trim range
            playheadTimer = DispatcherQueue.CreateTimer();
            playheadTimer.Interval = TimeSpan.FromMilliseconds(40);
            playheadTimer.Tick += (s, a) => OnPlayheadTick();
            playheadTimer.Start();

            Refresh();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            playheadTimer?.Stop();
            Player.MediaPlayer?.Pause();
            Player.Source = null; // release the file so it can be deleted/renamed
            micPlayer?.Dispose();
            micPlayer = null;
        }

        // ---------- Player controls ----------
        // Hide buttons a clip editor doesn't need by finding them inside the player's controls.
        // The controls often build their buttons after Loaded, so keep checking on each layout
        // pass until the Cast button exists, then stop.
        private static readonly string[] HiddenButtons = { "CastButton", "ZoomButton", "CompactOverlayButton" };

        private void Controls_Loaded(object sender, RoutedEventArgs e)
        {
            if (!HideButtons()) PlayerControls.LayoutUpdated += PlayerControls_LayoutUpdated;
        }

        private int hideAttempts;

        private void PlayerControls_LayoutUpdated(object? sender, object e)
        {
            // Give up after a while, in case this Windows version names the button differently
            if (HideButtons() || ++hideAttempts > 100)
                PlayerControls.LayoutUpdated -= PlayerControls_LayoutUpdated;
        }

        // Returns true once the Cast button has been found and hidden
        private bool HideButtons()
        {
            bool foundCast = false;
            foreach (var name in HiddenButtons)
            {
                if (FindByName(PlayerControls, name) is UIElement button)
                {
                    button.Visibility = Visibility.Collapsed;
                    if (name == "CastButton") foundCast = true;
                }
            }
            return foundCast;
        }

        private static DependencyObject? FindByName(DependencyObject parent, string name)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is FrameworkElement fe && fe.Name == name) return child;
                var found = FindByName(child, name);
                if (found != null) return found;
            }
            return null;
        }

        // ---------- Timeline ----------
        private void OnPlayheadTick()
        {
            var session = Player.MediaPlayer?.PlaybackSession;
            if (session == null || duration <= 0) return;

            double pos = session.Position.TotalSeconds;
            if (session.PlaybackState == MediaPlaybackState.Playing && pos >= end)
            {
                if (LoopToggle.IsChecked == true)
                {
                    session.Position = TimeSpan.FromSeconds(start); // loop the selection
                    pos = start;
                }
                else
                {
                    Player.MediaPlayer!.Pause();                    // loop off: stop at the end of the trim
                    session.Position = TimeSpan.FromSeconds(end);
                    pos = end;
                }
            }
            Playhead.Margin = new Thickness(pos / duration * TrimTrack.ActualWidth, 0, 0, 0);
            SyncMicPlayer(session);
            PlayIcon.Glyph = session.PlaybackState == MediaPlaybackState.Playing ? "\uE769" : "\uE768";   // pause / play
            TimeText.Text = $"{TimeSpan.FromSeconds(pos):mm\\:ss\\.ff} / {TimeSpan.FromSeconds(duration):mm\\:ss\\.ff}";
        }

        private void Refresh()
        {
            double w = TrimTrack.ActualWidth;
            if (duration > 0 && w > 0)
            {
                double x1 = start / duration * w, x2 = end / duration * w;
                LeftShade.Width = x1;
                RightShade.Width = Math.Max(0, w - x2);
                SelBox.Margin = new Thickness(x1, 0, 0, 0);
                SelBox.Width = Math.Max(0, x2 - x1);
                StartThumb.Margin = new Thickness(x1, 0, 0, 0);
                EndThumb.Margin = new Thickness(Math.Max(0, x2 - EndThumb.Width), 0, 0, 0);
            }

            updating = true;
            StartBox.Value = Math.Round(start, 2);
            EndBox.Value = Math.Round(end, 2);
            updating = false;

            double speed = Speed;
            LengthText.Text = speed < 1
                ? $"New length: {(end - start) / speed:0.0} seconds (slowed from {end - start:0.0})"
                : $"New length: {end - start:0.0} seconds";
        }

        private void TrimTrack_SizeChanged(object sender, SizeChangedEventArgs e) => Refresh();

        private double SecondsPerPixel => TrimTrack.ActualWidth > 0 ? duration / TrimTrack.ActualWidth : 0;

        private void StartThumb_DragDelta(object sender, DragDeltaEventArgs e)
        {
            start = Math.Clamp(start + e.HorizontalChange * SecondsPerPixel, 0, end - MinLength);
            Seek(start);
            Refresh();
        }

        private void EndThumb_DragDelta(object sender, DragDeltaEventArgs e)
        {
            end = Math.Clamp(end + e.HorizontalChange * SecondsPerPixel, start + MinLength, duration);
            Seek(Math.Max(start, end - 1)); // preview the last second before the end
            Refresh();
        }

        // Click anywhere on the track to jump there
        private void TrimTrack_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            double x = e.GetCurrentPoint(TrimTrack).Position.X;
            Seek(x * SecondsPerPixel);
        }

        private void StartBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (updating || double.IsNaN(args.NewValue)) return;
            start = Math.Clamp(args.NewValue, 0, end - MinLength);
            Seek(start);
            Refresh();
        }

        private void EndBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (updating || double.IsNaN(args.NewValue)) return;
            end = Math.Clamp(args.NewValue, start + MinLength, duration);
            Refresh();
        }

        private void Seek(double seconds)
        {
            var session = Player.MediaPlayer?.PlaybackSession;
            if (session != null) session.Position = TimeSpan.FromSeconds(seconds);
        }

        private static string Format(double s) => TimeSpan.FromSeconds(s).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss");

        // ---------- Shape, speed, GIF ----------
        private bool Vertical => ShapeBox.SelectedIndex == 1;
        private double Speed => SpeedSlider == null ? 1 : SpeedSlider.Value / 100;

        private void Speed_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (SpeedText == null) return;
            SpeedText.Text = Speed >= 1 ? "100% (normal)" : $"{SpeedSlider.Value:0}% (slow motion)";
            if (Player?.MediaPlayer != null) Player.MediaPlayer.PlaybackSession.PlaybackRate = Speed;   // preview at that speed
            Options_Changed(sender, null!);
        }

        // ---------- Timeline buttons ----------
        private void PlayPause_Click(object sender, RoutedEventArgs e)
        {
            var mp = Player.MediaPlayer;
            if (mp == null) return;
            if (mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) mp.Pause();
            else
            {
                // Outside the trimmed part? start from its beginning
                double pos = mp.PlaybackSession.Position.TotalSeconds;
                if (pos < start || pos >= end - 0.05) Seek(start);
                mp.Play();
            }
        }

        private void Back5_Click(object sender, RoutedEventArgs e) => Seek(Math.Max(0, PlayheadSeconds - 5));
        private void Forward5_Click(object sender, RoutedEventArgs e) => Seek(Math.Min(duration, PlayheadSeconds + 5));

        private void ResetTrim_Click(object sender, RoutedEventArgs e)
        {
            start = 0;
            end = duration;
            Refresh();
        }

        private string? lastSaved;
        private void ShowSaved_Click(object sender, RoutedEventArgs e)
        {
            if (lastSaved != null) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{lastSaved}\"");
        }
        private double CropPosition => CropSlider.Value / 100;

        private void Options_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (CropPanel == null || OptionsNote == null) return;   // still building the page
            CropPanel.Visibility = Vertical ? Visibility.Visible : Visibility.Collapsed;
            OptionsNote.Visibility = Speed < 1 ? Visibility.Visible : Visibility.Collapsed;
            OptionsNote.Text = "Slow motion has no sound. Works best on 60 fps clips.";
            if (LengthText != null && duration > 0) Refresh();
            UpdateCropOverlay();
        }

        private bool gameMuted, micMuted;
        private double GameVolume => gameMuted ? 0 : GameVolumeSlider.Value / 100;
        private double MicVolume => micMuted ? 0 : MicVolumeSlider.Value / 100;
        private bool AudioChanged => GameVolume != 1 || (splitAudio && MicVolume != 1);

        private void GameMute_Click(object sender, RoutedEventArgs e) { gameMuted = !gameMuted; UpdateMuteIcons(); }
        private void MicMute_Click(object sender, RoutedEventArgs e) { micMuted = !micMuted; UpdateMuteIcons(); }

        private void UpdateMuteIcons()
        {
            GameMuteIcon.Glyph = gameMuted ? "\uE74F" : "\uE767";   // muted speaker / speaker
            MicMuteIcon.Glyph = micMuted ? "\uE74F" : "\uE767";
            GameRow.Opacity = gameMuted ? 0.5 : 1;
            MicRow.Opacity = micMuted ? 0.5 : 1;
            UpdateAudioNote();
            ApplyPreviewVolume();
        }

        private void Volume_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            UpdateAudioNote();
            ApplyPreviewVolume();
        }

        // Preview can't go above 100% (the saved clip can)
        private void ApplyPreviewVolume()
        {
            if (Player?.MediaPlayer != null) Player.MediaPlayer.Volume = Math.Min(1, GameVolume);
            if (micPlayer != null) micPlayer.Volume = Math.Min(1, MicVolume);
        }

        // Keep the mic player playing/paused and at the same spot as the main one
        private void SyncMicPlayer(MediaPlaybackSession main)
        {
            if (micPlayer == null) return;
            var mic = micPlayer.PlaybackSession;
            if (mic.PlaybackRate != main.PlaybackRate) mic.PlaybackRate = main.PlaybackRate;
            bool playing = main.PlaybackState == MediaPlaybackState.Playing;
            if (playing && mic.PlaybackState != MediaPlaybackState.Playing) micPlayer.Play();
            if (!playing && mic.PlaybackState == MediaPlaybackState.Playing) micPlayer.Pause();
            if (Math.Abs((mic.Position - main.Position).TotalSeconds) > 0.08) mic.Position = main.Position;
        }

        private void UpdateAudioNote()
        {
            if (AudioNote == null || MicVolumeSlider == null) return;
            string Level(double v) => v == 0 ? "muted" : $"{v * 100:0}%";
            AudioNote.Text = splitAudio
                ? $"Game {Level(GameVolume)}, mic {Level(MicVolume)}"
                : "Turn the mic on in Settings to get separate game and mic tracks on new clips";
        }

        private void CropSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => UpdateCropOverlay();
        private void Player_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCropOverlay();

        // Where the video sits inside the player (it's letterboxed), then shade outside the 9:16 window
        private void UpdateCropOverlay()
        {
            if (CropOverlay == null) return;
            bool show = Vertical && videoW > 0 && videoH > 0 && Player.ActualWidth > 0;
            CropOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;

            double scale = Math.Min(Player.ActualWidth / videoW, Player.ActualHeight / videoH);
            double vw = videoW * scale, vh = videoH * scale;
            double vx = (Player.ActualWidth - vw) / 2, vy = (Player.ActualHeight - vh) / 2;
            double cw = vh * 9 / 16;
            double cx = vx + (vw - cw) * CropPosition;

            void Place(Microsoft.UI.Xaml.Shapes.Rectangle r, double x, double w) { Canvas.SetLeft(r, x); Canvas.SetTop(r, vy); r.Width = Math.Max(0, w); r.Height = vh; }
            Place(CropLeft, vx, cx - vx);
            Place(CropRight, cx + cw, vx + vw - (cx + cw));
            Place(CropFrame, cx, cw);
        }

        private async void Gif_Click(object sender, RoutedEventArgs e)
        {
            if (clipPath == null) return;
            if (end - start > Sharing.GifExporter.MaxSeconds)
            {
                SaveStatus.Text = $"GIFs are limited to {Sharing.GifExporter.MaxSeconds} seconds. Trim to that or less first.";
                return;
            }
            GifButton.IsEnabled = SaveButton.IsEnabled = false;
            SaveProgress.Value = 0;
            SaveProgress.Visibility = Visibility.Visible;
            SaveStatus.Text = "Making the GIF…";
            try
            {
                string gif = await Sharing.GifExporter.ExportAsync(clipPath, start, end - start, 480, 15,
                    new Progress<double>(p => SaveProgress.Value = p), System.Threading.CancellationToken.None);
                await Sharing.ClipCompressor.CopyFileToClipboardAsync(gif);
                SaveStatus.Text = $"GIF ready ({new FileInfo(gif).Length / 1048576.0:0.0} MB) and copied: press Ctrl+V to paste it";
            }
            catch (Exception ex) { SaveStatus.Text = $"GIF failed: {ex.Message}"; }
            finally
            {
                GifButton.IsEnabled = SaveButton.IsEnabled = true;
                SaveProgress.Visibility = Visibility.Collapsed;
            }
        }

        // ---------- Buttons ----------
        private void Back_Click(object sender, RoutedEventArgs e) => ClipperState.OpenLibrary();

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (clipPath == null) return;

            string name = string.Join("_", NameBox.Text.Trim().Split(Path.GetInvalidFileNameChars()));
            if (name.Length == 0) name = Path.GetFileNameWithoutExtension(clipPath) + "_trim";

            SaveButton.IsEnabled = false;
            SaveProgress.Value = 0;
            SaveProgress.Visibility = Visibility.Visible;
            SaveStatus.Text = "Saving…";

            try
            {
                var src = await StorageFile.GetFileFromPathAsync(clipPath);
                var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(clipPath)!);
                var dst = await folder.CreateFileAsync(name + ".mp4", CreationCollisionOption.GenerateUniqueName);
                var progressReport = new Progress<double>(p => SaveProgress.Value = p);

                // Slow motion and/or vertical use their own exporters
                if (Speed < 1)
                {
                    await Editing.EditorTools.SaveSlowMotionAsync(src, dst, start, end, Speed, Vertical, CropPosition, progressReport);
                    SaveStatus.Text = $"Saved as {dst.Name}"; lastSaved = dst.Path; ShowSavedButton.Visibility = Visibility.Visible;
                    ClipperState.NotifyClipsChanged();
                    return;
                }
                if (Vertical || AudioChanged)
                {
                    await Editing.EditorTools.SaveAsync(src, dst, start, end, duration, GameVolume, MicVolume, Vertical, CropPosition, progressReport);
                    SaveStatus.Text = $"Saved as {dst.Name}"; lastSaved = dst.Path; ShowSavedButton.Visibility = Visibility.Visible;
                    ClipperState.NotifyClipsChanged();
                    return;
                }

                // Windows' built-in transcoder: same format as the original, with the ends cut off.
                // It re-encodes (on the GPU), so cuts are frame-accurate.
                var profile = await MediaEncodingProfile.CreateFromFileAsync(src);
                var transcoder = new MediaTranscoder
                {
                    HardwareAccelerationEnabled = true,
                    TrimStartTime = TimeSpan.FromSeconds(start),
                    TrimStopTime = TimeSpan.FromSeconds(Math.Max(0, duration - end)) // amount cut from the end
                };

                var prepared = await transcoder.PrepareFileTranscodeAsync(src, dst, profile);
                if (!prepared.CanTranscode)
                {
                    await dst.DeleteAsync();
                    SaveStatus.Text = $"Can't save: {prepared.FailureReason}";
                    return;
                }

                var progress = new Progress<double>(p => SaveProgress.Value = p);
                await prepared.TranscodeAsync().AsTask(progress);

                SaveStatus.Text = $"Saved as {dst.Name}"; lastSaved = dst.Path; ShowSavedButton.Visibility = Visibility.Visible;
                ClipperState.NotifyClipsChanged();
            }
            catch (Exception ex)
            {
                SaveStatus.Text = $"Save failed: {ex.Message}";
            }
            finally
            {
                SaveButton.IsEnabled = true;
                SaveProgress.Visibility = Visibility.Collapsed;
            }
        }
    }
}
