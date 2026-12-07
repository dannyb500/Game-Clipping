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
                foreach (var path in Directory.GetFiles(ClipperState.ClipFolder, "*.mp4"))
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
        private string TypeTag => TypeOriginals.IsChecked == true ? "originals" : TypeEdited.IsChecked == true ? "edited" : "all";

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

            string q = ClipperState.SearchText.Trim();
            if (q.Length > 0 && !c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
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
            TypeAll.IsChecked = true; TypeOriginals.IsChecked = false; TypeEdited.IsChecked = false;
            ClipperState.SetSearch("");   // (the title bar box follows)
            ready = true;
            ApplyFilters();
        }

        // ---------- Selection + details ----------
        private void ClipGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            SetSelected(ClipGrid.SelectedItem as ClipItem);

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

        private static void SetHover(Grid card, bool on)
        {
            card.Translation = on ? new System.Numerics.Vector3(0, -3, 16) : System.Numerics.Vector3.Zero;   // z = shadow depth
            if (card.FindName("HoverOverlay") is UIElement overlay) overlay.Opacity = on ? 1 : 0;
        }

        private void Play_Click(object sender, RoutedEventArgs e)
        {
            // Opens in the default video player
            if (((Button)sender).Tag is string path && File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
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
            if (Selected == null) return;

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Delete this clip?",
                Content = $"{Selected.Title} ({Selected.Name}.mp4) will be moved to the Recycle Bin.",
                PrimaryButtonText = "Delete",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(Selected.FilePath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

            await LoadClipsAsync();
        }
    }
}
