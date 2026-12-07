using Game_Clipping.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Game_Clipping.Pages
{
    public sealed partial class LibraryPage : Page
    {
        private readonly List<ClipItem> allClips = new();   // everything on disk
        public ClipItem? Selected { get; private set; }

        private string selectedGame = AllGames;              // the chosen chip
        private const string AllGames = "All games";
        private bool ready;                                  // ignore filter events while the page builds itself
        private static readonly HashSet<string> collapsed = new();   // folded game sections (kept while the app runs)

        private CollectionViewSource Groups => (CollectionViewSource)Resources["GroupedClips"];

        public LibraryPage()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            ClipperState.ClipsChanged += OnClipsChanged;
            ClipperState.StatusChanged += OnStatusChanged;
            ClipperState.SearchChanged += OnSearchChanged;
            OnStatusChanged();
            ready = true;
            await LoadClipsAsync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ClipperState.ClipsChanged -= OnClipsChanged;
            ClipperState.StatusChanged -= OnStatusChanged;
            ClipperState.SearchChanged -= OnSearchChanged;
        }

        private void OnClipsChanged() => DispatcherQueue.TryEnqueue(async () => await LoadClipsAsync());
        private void OnStatusChanged() => DispatcherQueue.TryEnqueue(() =>
        {
            BufferText.Text = ClipperState.Status;
            RecDot.Opacity = ClipperState.Status.StartsWith("Replay buffer is on") ? 1 : 0.3;   // dim when not recording
        });

        private void OnSearchChanged() => DispatcherQueue.TryEnqueue(() => { if (ready) ApplyFilters(); });

        // ---------- Loading ----------
        private async Task LoadClipsAsync()
        {
            allClips.Clear();
            if (Directory.Exists(ClipperState.ClipFolder))
                // The clip folder and its game folders (not the Compressed share copies)
                foreach (var path in Directory.EnumerateFiles(ClipperState.ClipFolder, "*.mp4", SearchOption.AllDirectories)
                                              .Where(p => !p.StartsWith(Sharing.ClipCompressor.OutputFolder, StringComparison.OrdinalIgnoreCase)))
                    allClips.Add(new ClipItem(path));

            BuildChips();
            ApplyFilters();

            // Thumbnails and lengths fill in one by one
            foreach (var clip in allClips.OrderByDescending(c => c.Created).ToList())
                await clip.LoadDetailsAsync();

            // Length filter / "longest first" need the lengths, which are known now
            if (LengthTag != "any" || SortTag == "longest") ApplyFilters();
        }

        // ---------- Game chips ----------
        private void BuildChips()
        {
            ChipPanel.Children.Clear();
            var games = allClips.GroupBy(c => c.Game)
                                .OrderByDescending(g => g.Max(c => c.Created))   // most recently played first
                                .Select(g => (g.Key, g.Count()))
                                .ToList();

            if (selectedGame != AllGames && !games.Any(g => g.Key == selectedGame)) selectedGame = AllGames;

            ChipPanel.Children.Add(MakeChip(AllGames, allClips.Count));
            foreach (var (game, count) in games)
                ChipPanel.Children.Add(MakeChip(game, count));
        }

        private ToggleButton MakeChip(string game, int count)
        {
            bool on = game == selectedGame;
            var chip = new ToggleButton
            {
                IsChecked = on,
                Tag = game,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(12, 5, 12, 6),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = game },
                        new TextBlock { Text = count.ToString(), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center }
                    }
                }
            };
            chip.Click += Chip_Click;
            return chip;
        }

        private void Chip_Click(object sender, RoutedEventArgs e)
        {
            selectedGame = (string)((ToggleButton)sender).Tag;
            foreach (var child in ChipPanel.Children.OfType<ToggleButton>())
                child.IsChecked = (string)child.Tag == selectedGame;   // only one chip on at a time
            ApplyFilters();
        }

        // ---------- Filters ----------
        private string DateTag => (DateBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "any";
        private string LengthTag => (LengthBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "any";
        private string SortTag => (SortBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "newest";
        private string TypeTag => TypeOriginals.IsChecked == true ? "originals" : TypeEdited.IsChecked == true ? "edited"
                                : TypeFavourites.IsChecked == true ? "favourites" : "all";

        private void Filter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (ready) ApplyFilters();
        }

        private void Type_Click(object sender, RoutedEventArgs e)
        {
            // Behaves like one control with three options
            TypeAll.IsChecked = sender == TypeAll;
            TypeOriginals.IsChecked = sender == TypeOriginals;
            TypeEdited.IsChecked = sender == TypeEdited;
            TypeFavourites.IsChecked = sender == TypeFavourites;
            ApplyFilters();
        }

        private bool Matches(ClipItem c)
        {
            if (selectedGame != AllGames && c.Game != selectedGame) return false;

            var today = DateTime.Today;
            switch (DateTag)
            {
                case "today": if (c.Created < today) return false; break;
                case "week":  if (c.Created < today.AddDays(-6)) return false; break;
                case "month": if (c.Created < today.AddDays(-29)) return false; break;
            }

            if (LengthTag != "any")
            {
                if (c.DurationSeconds is not double d) return false;   // not loaded yet
                if (LengthTag == "short" && d >= 30) return false;
                if (LengthTag == "medium" && (d < 30 || d > 60)) return false;
                if (LengthTag == "long" && d <= 60) return false;
            }

            if (TypeTag == "originals" && c.IsEdited) return false;
            if (TypeTag == "edited" && !c.IsEdited) return false;
            if (TypeTag == "favourites" && !c.IsFavourite) return false;

            string q = ClipperState.SearchText.Trim();
            if (q.Length > 0 && !c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                             && !c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                             && !c.Game.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }

        private IEnumerable<ClipItem> Sorted(IEnumerable<ClipItem> clips) => SortTag switch
        {
            "oldest"  => clips.OrderBy(c => c.Created),
            "longest" => clips.OrderByDescending(c => c.DurationSeconds ?? 0),
            "largest" => clips.OrderByDescending(c => c.SizeBytes),
            _         => clips.OrderByDescending(c => c.Created),
        };

        private void ApplyFilters()
        {
            var previous = Selected;
            var shown = allClips.Where(Matches).ToList();

            // One section per game, the most recently played game first
            var groups = shown.GroupBy(c => c.Game)
                              .OrderByDescending(g => g.Max(c => c.Created))
                              .Select(g => new ClipGroup(g.Key, Sorted(g), collapsed.Contains(g.Key)))
                              .ToList();
            Groups.Source = groups;
            ClipGrid.ItemsSource = Groups.View;

            // Summary + Clear filters
            bool filtered = selectedGame != AllGames || DateTag != "any" || LengthTag != "any"
                            || TypeTag != "all" || ClipperState.SearchText.Trim().Length > 0;
            SummaryText.Text = filtered
                ? $"Showing {shown.Count} of {allClips.Count} clips"
                : $"{allClips.Count} {(allClips.Count == 1 ? "clip" : "clips")}";
            ClearFilters.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;

            // No clips at all: a welcome screen instead of empty filters
            bool none = allClips.Count == 0;
            var rows = none ? Visibility.Collapsed : Visibility.Visible;
            ChipScroll.Visibility = FilterRow.Visibility = SummaryRow.Visibility = ContentRow.Visibility = rows;
            EmptyLibrary.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            if (none) FillEmptyScreen();

            EmptyText.Text = "No clips match these filters.";
            EmptyText.Visibility = !none && shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // Keep the same clip selected if it's still shown, else the first one in an open section
            var keep = previous != null && groups.Any(g => g.Contains(previous)) ? previous
                     : groups.SelectMany(g => g).FirstOrDefault();
            ClipGrid.SelectedItem = keep;
            SetSelected(keep);
        }

        private void ClearFilters_Click(object sender, RoutedEventArgs e)
        {
            ready = false;
            selectedGame = AllGames;
            foreach (var child in ChipPanel.Children.OfType<ToggleButton>())
                child.IsChecked = (string)child.Tag == AllGames;
            DateBox.SelectedIndex = 0;
            LengthBox.SelectedIndex = 0;
            TypeAll.IsChecked = true; TypeOriginals.IsChecked = false; TypeEdited.IsChecked = false; TypeFavourites.IsChecked = false;
            ClipperState.SetSearch("");   // (the title bar box follows)
            ready = true;
            ApplyFilters();
        }

        // ---------- Selection + details ----------
        private void ClipGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var picked = SelectedClips();
            SetSelected(picked.Count == 1 ? picked[0] : null);

            // Two or more: show totals and "Delete selected" where the details were
            bool multi = picked.Count > 1;
            MultiPane.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
            if (multi)
            {
                long bytes = picked.Sum(c => c.SizeBytes);
                MultiCount.Text = $"{picked.Count} clips selected";
                MultiSize.Text = bytes >= 1L << 30 ? $"{bytes / 1073741824.0:0.0} GB in total" : $"{bytes / 1048576.0:0} MB in total";
            }
        }

        private List<ClipItem> SelectedClips() => ClipGrid.SelectedItems.OfType<ClipItem>().ToList();

        // ---------- Selecting several ----------
        private void SelectToggle_Click(object sender, RoutedEventArgs e)
        {
            // On: a tick box on every clip, clicks add to the selection. Off: back to normal (Ctrl+click still works)
            var keep = SelectedClips().FirstOrDefault();
            ClipGrid.SelectionMode = SelectToggle.IsChecked == true ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Extended;
            if (SelectToggle.IsChecked != true && keep != null) ClipGrid.SelectedItem = keep;
        }

        private void SelectAll_Click(object sender, RoutedEventArgs e) => ClipGrid.SelectAll();

        private void ClearSelection_Click(object sender, RoutedEventArgs e)
        {
            var first = SelectedClips().FirstOrDefault();
            ClipGrid.SelectedItems.Clear();
            if (first != null) ClipGrid.SelectedItem = first;   // keep one so the details pane comes back
        }

        private async void ClipGrid_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Delete)
            {
                e.Handled = true;
                await DeleteClipsAsync(SelectedClips());
            }
            else if (e.Key == Windows.System.VirtualKey.A && Microsoft.UI.Input.InputKeyboardSource
                     .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                e.Handled = true;
                ClipGrid.SelectAll();   // Ctrl+A
            }
        }

        // ---------- Montage: join the selected clips, oldest first ----------
        private async void Montage_Click(object sender, RoutedEventArgs e)
        {
            var clips = SelectedClips().OrderBy(c => c.Created).ToList();
            if (clips.Count < 2) return;
            MontageButton.IsEnabled = false;
            MontageProgress.Value = 0;
            MontageProgress.Visibility = Visibility.Visible;
            MontageStatus.Text = $"Joining {clips.Count} clips…";
            try
            {
                var comp = new Windows.Media.Editing.MediaComposition();
                foreach (var c in clips)
                    comp.Clips.Add(await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(c.FilePath)));

                // Named like a clip so the Library shows it under "Montage"
                var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(ClipperState.ClipFolder);
                var dst = await folder.CreateFileAsync($"Montage_{DateTime.Now:yyyyMMdd_HHmmss}_montage.mp4", Windows.Storage.CreationCollisionOption.GenerateUniqueName);
                var profile = await Windows.Media.MediaProperties.MediaEncodingProfile.CreateFromFileAsync(
                    await Windows.Storage.StorageFile.GetFileFromPathAsync(clips[0].FilePath));   // same size and quality as the clips

                await comp.RenderToFileAsync(dst, Windows.Media.Editing.MediaTrimmingPreference.Precise, profile)
                          .AsTask(new Progress<double>(p => MontageProgress.Value = p));
                MontageStatus.Text = $"Saved as {dst.Name}";
                await LoadClipsAsync();
            }
            catch (Exception ex) { MontageStatus.Text = $"Couldn't join them: {ex.Message}"; }
            finally
            {
                MontageButton.IsEnabled = true;
                MontageProgress.Visibility = Visibility.Collapsed;
            }
        }

        private async void DeleteSelected_Click(object sender, RoutedEventArgs e) => await DeleteClipsAsync(SelectedClips());

        private void SetSelected(ClipItem? clip)
        {
            Selected = clip;
            DetailsPane.Visibility = clip == null ? Visibility.Collapsed : Visibility.Visible;
            Bindings.Update(); // refresh the {x:Bind Selected...} bindings
        }

        // ---------- Folding a game's section ----------
        private void GroupHeader_Click(object sender, RoutedEventArgs e)
        {
            string game = (string)((Button)sender).Tag;
            if (!collapsed.Remove(game)) collapsed.Add(game);
            ApplyFilters();
        }

        // ---------- Card hover: lift + show Play / Trim ----------
        private void Card_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => SetHover((Grid)sender, true);
        private void Card_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => SetHover((Grid)sender, false);

        // ---------- Hover preview: move across a thumbnail to scrub through the clip ----------
        private static readonly Dictionary<string, Windows.Media.Editing.MediaComposition> previewCache = new();
        private DateTime lastPreview;
        private bool previewBusy;
        private static bool hovering;

        private async void Card_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            var card = (Grid)sender;
            if (card.DataContext is not ClipItem clip || clip.DurationSeconds is not double length) return;
            if (card.FindName("PreviewImage") is not Image preview) return;
            var thumb = (FrameworkElement)preview.Parent;

            double x = e.GetCurrentPoint(thumb).Position.X;
            double fraction = Math.Clamp(x / Math.Max(1, thumb.ActualWidth), 0, 1);
            hovering = true;

            if (previewBusy || DateTime.Now - lastPreview < TimeSpan.FromMilliseconds(120)) return;   // don't flood the decoder
            previewBusy = true;
            lastPreview = DateTime.Now;
            try
            {
                if (!previewCache.TryGetValue(clip.FilePath, out var comp))
                {
                    var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(clip.FilePath);
                    comp = new Windows.Media.Editing.MediaComposition();
                    comp.Clips.Add(await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file));
                    previewCache[clip.FilePath] = comp;
                }
                using var frame = await comp.GetThumbnailAsync(TimeSpan.FromSeconds(fraction * length * 0.98), 320, 180,
                                                               Windows.Media.Editing.VideoFramePrecision.NearestKeyFrame);
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                await bmp.SetSourceAsync(frame);
                if (hovering)   // still over the card
                {
                    preview.Source = bmp;
                    preview.Visibility = Visibility.Visible;
                }
            }
            catch { }
            finally { previewBusy = false; }
        }

        private static void SetHover(Grid card, bool on)
        {
            if (!on)
            {
                if (card.FindName("PreviewImage") is Image p) p.Visibility = Visibility.Collapsed;
                hovering = false;
            }
            card.Translation = on ? new System.Numerics.Vector3(0, -3, 16) : System.Numerics.Vector3.Zero;   // z = shadow depth
            if (card.FindName("HoverOverlay") is UIElement overlay) overlay.Opacity = on ? 1 : 0;
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            // Opens in the default video player
            if (((Button)sender).Tag is string path && File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }

        private ClipItem? ClipFromButton(object sender) =>
            ((Button)sender).Tag is string path ? allClips.FirstOrDefault(c => c.FilePath == path) : null;

        private async void ShareClip_Click(object sender, RoutedEventArgs e)
        {
            if (ClipFromButton(sender) is ClipItem clip) await Sharing.ShareDialog.ShowAsync(XamlRoot, clip);
        }

        private void StarClip_Click(object sender, RoutedEventArgs e)
        {
            if (ClipFromButton(sender) is ClipItem clip) clip.IsFavourite = !clip.IsFavourite;
        }

        private void Favourite_Click(object sender, RoutedEventArgs e)
        {
            if (Selected != null) Selected.IsFavourite = !Selected.IsFavourite;
        }

        private async void Rename_Click(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            var clip = Selected;
            var box = new TextBox
            {
                Text = clip.HasCustomTitle ? clip.Title : "",
                PlaceholderText = clip.Game,
                MaxLength = 80
            };
            box.Loaded += (s, a) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Rename clip",
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        box,
                        new TextBlock { Text = "Leave empty to go back to the game's name.", FontSize = 12, Opacity = 0.7 }
                    }
                },
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            clip.Rename(box.Text);
            Bindings.Update();
        }

        private void TrimClip_Click(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).Tag is string path) ClipperState.OpenInEditor(path);
        }

        // ---------- "No clips yet" screen ----------
        private void FillEmptyScreen()
        {
            EmptyHint.Text = $"Start a game and press the hotkey to save the last {ClipperState.Settings.ClipSeconds} seconds. Your clips will show up here.";
            EmptyKeys.Children.Clear();
            foreach (var key in ClipperState.HotkeyText.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                EmptyKeys.Children.Add(new Border
                {
                    Padding = new Thickness(10, 3, 10, 4),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1, 1, 1, 3),   // thicker bottom: looks like a key
                    Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                    BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                    Child = new TextBlock { Text = key, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }
                });
            }
        }

        private void ChangeHotkey_Click(object sender, RoutedEventArgs e) => ClipperState.OpenSettings();

        // ---------- Buttons ----------
        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            Directory.CreateDirectory(ClipperState.ClipFolder);
            Process.Start("explorer.exe", $"\"{ClipperState.ClipFolder}\"");
        }

        private void ShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (Selected != null) Process.Start("explorer.exe", $"/select,\"{Selected.FilePath}\"");
        }

        private void Trim_Click(object sender, RoutedEventArgs e)
        {
            if (Selected != null) ClipperState.OpenInEditor(Selected.FilePath);
        }

        private async void Share_Click(object sender, RoutedEventArgs e)
        {
            // Pick a file size, compress to fit, and copy it ready to paste into Discord
            if (Selected != null) await Sharing.ShareDialog.ShowAsync(XamlRoot, Selected);
        }

        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (Selected != null) await DeleteClipsAsync(new List<ClipItem> { Selected });
        }

        // Asks once, then moves every clip to the Recycle Bin
        private async Task DeleteClipsAsync(List<ClipItem> clips)
        {
            if (clips.Count == 0) return;

            long bytes = clips.Sum(c => c.SizeBytes);
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = clips.Count == 1 ? "Delete this clip?" : $"Delete {clips.Count} clips?",
                Content = clips.Count == 1
                    ? $"{clips[0].Title} ({clips[0].Name}.mp4) will be moved to the Recycle Bin."
                    : $"{clips.Count} clips ({bytes / 1048576.0:0} MB) will be moved to the Recycle Bin.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            int failed = 0;
            foreach (var clip in clips)
            {
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(clip.FilePath,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    ClipperState.ForgetClip(clip.FileName);
                }
                catch { failed++; }   // open in a player, already gone, ...
            }

            await LoadClipsAsync();

            if (failed > 0)
            {
                await new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "Some clips weren't deleted",
                    Content = $"{failed} {(failed == 1 ? "clip is" : "clips are")} probably open in another app. Close it and try again.",
                    CloseButtonText = "OK"
                }.ShowAsync();
            }
        }
    }
}
