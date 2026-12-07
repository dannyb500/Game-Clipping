using Game_Clipping.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Game_Clipping.Pages
{
    public sealed partial class LibraryPage : Page
    {
        private readonly List<ClipItem> allClips = new();                  // everything on disk
        public ObservableCollection<ClipItem> VisibleClips { get; } = new(); // after search filter
        public ClipItem? Selected { get; private set; }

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
            OnStatusChanged();
            await LoadClipsAsync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            // Stop listening when we navigate away, or the page would never be freed
            ClipperState.ClipsChanged -= OnClipsChanged;
            ClipperState.StatusChanged -= OnStatusChanged;
        }

        // These can be raised from any thread, so hop to the UI thread first
        private void OnClipsChanged() => DispatcherQueue.TryEnqueue(async () => await LoadClipsAsync());
        private void OnStatusChanged() => DispatcherQueue.TryEnqueue(() => BufferBar.Message = ClipperState.Status);

        private async Task LoadClipsAsync()
        {
            allClips.Clear();
            if (Directory.Exists(ClipperState.ClipFolder))
            {
                foreach (var path in Directory.GetFiles(ClipperState.ClipFolder, "*.mp4")
                                              .OrderByDescending(File.GetCreationTime))
                    allClips.Add(new ClipItem(path));
            }

            FillGameFilter();
            ApplyFilter();
            if (VisibleClips.Count > 0) ClipGrid.SelectedIndex = 0;

            // Thumbnails and lengths load one by one, filling in as they arrive
            foreach (var clip in allClips)
                await clip.LoadDetailsAsync();
        }

        private bool fillingFilter;

        // "All games" plus each game that has clips, keeping the current choice if it still exists
        private void FillGameFilter()
        {
            string? current = GameFilter.SelectedItem as string;
            fillingFilter = true;
            GameFilter.Items.Clear();
            GameFilter.Items.Add("All games");
            foreach (var g in allClips.Select(c => c.Game).Distinct().OrderBy(g => g))
                GameFilter.Items.Add(g);
            GameFilter.SelectedItem = current != null && GameFilter.Items.Contains(current) ? current : "All games";
            fillingFilter = false;
        }

        private void GameFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (fillingFilter) return;
            ApplyFilter();
            if (VisibleClips.Count > 0) ClipGrid.SelectedIndex = 0;
        }

        private void ApplyFilter()
        {
            string q = Search.Text.Trim();
            string game = GameFilter.SelectedItem as string ?? "All games";
            VisibleClips.Clear();
            foreach (var c in allClips)
            {
                bool gameOk = game == "All games" || c.Game == game;
                bool textOk = q.Length == 0 || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                                            || c.Game.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (gameOk && textOk) VisibleClips.Add(c);
            }

            EmptyText.Visibility = VisibleClips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (VisibleClips.Count == 0) SetSelected(null);
        }

        private void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => ApplyFilter();

        private void ClipGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
            SetSelected(ClipGrid.SelectedItem as ClipItem);

        private void SetSelected(ClipItem? clip)
        {
            Selected = clip;
            DetailsPane.Visibility = clip == null ? Visibility.Collapsed : Visibility.Visible;
            Bindings.Update(); // refresh the {x:Bind Selected...} bindings
        }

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

        private void Share_Click(object sender, RoutedEventArgs e)
        {
            // Placeholder: for now, Share selects the file in Explorer so it can be dragged anywhere
            ShowInFolder_Click(sender, e);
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

            // Recycle Bin rather than permanent delete
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(Selected.FilePath,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);

            await LoadClipsAsync();
        }
    }
}
