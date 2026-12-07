using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Game_Clipping.Models
{
    // One saved clip on disk. Details (thumbnail, length, resolution) load in the background.
    public sealed class ClipItem : INotifyPropertyChanged
    {
        public string FilePath { get; }
        public string Name { get; }      // file name without .mp4
        public string Game { get; }      // from "<Game>_<yyyyMMdd>_<HHmmss>..." file names
        public string FileName => Path.GetFileName(FilePath);

        // What the Library shows as the clip's name: the name you gave it, else the game
        private string _title = "";
        public string Title { get => _title; private set { _title = value; OnChanged(); } }
        public bool HasCustomTitle => ClipperState.GetClipTitle(FileName) != null;
        public void Rename(string? title)
        {
            ClipperState.SetClipTitle(FileName, title);
            Title = ClipperState.GetClipTitle(FileName) ?? Game;
        }

        // Starred: shown with a star, never removed by the storage limit
        private bool _isFavourite;
        public bool IsFavourite
        {
            get => _isFavourite;
            set
            {
                if (_isFavourite == value) return;
                _isFavourite = value;
                ClipperState.SetFavourite(FileName, value);
                OnChanged(); OnChanged(nameof(FavouriteVisibility)); OnChanged(nameof(FavouriteGlyph));
            }
        }
        public Visibility FavouriteVisibility => IsFavourite ? Visibility.Visible : Visibility.Collapsed;
        public string FavouriteGlyph => IsFavourite ? "\uE735" : "\uE734";   // filled / outline star
        public bool IsEdited { get; }   // saved from the Editor ("..._trim" etc.)
        public DateTime Created { get; }
        public long SizeBytes { get; }
        public string SizeText { get; }
        public double? DurationSeconds { get; private set; }   // known once details have loaded

        private ImageSource? _thumbnail;
        public ImageSource? Thumbnail { get => _thumbnail; private set { _thumbnail = value; OnChanged(); } }

        private string _durationText = "";
        public string DurationText { get => _durationText; private set { _durationText = value; OnChanged(); } }

        private string _qualityText = "";
        public string QualityText { get => _qualityText; private set { _qualityText = value; OnChanged(); } }

        // "Just now", "12 minutes ago", "3 hours ago", "Yesterday, 22:10", "Friday", "Fri 4 Dec"
        public string DateText
        {
            get
            {
                var ago = DateTime.Now - Created;
                if (ago.TotalMinutes < 1) return "Just now";
                if (ago.TotalMinutes < 60) return $"{(int)ago.TotalMinutes} {((int)ago.TotalMinutes == 1 ? "minute" : "minutes")} ago";
                if (Created.Date == DateTime.Today) return $"{(int)ago.TotalHours} {((int)ago.TotalHours == 1 ? "hour" : "hours")} ago";
                if (Created.Date == DateTime.Today.AddDays(-1)) return $"Yesterday, {Created:HH:mm}";
                if (Created.Date > DateTime.Today.AddDays(-7)) return Created.ToString("dddd");
                return Created.Year == DateTime.Today.Year ? Created.ToString("ddd d MMM") : Created.ToString("d MMM yyyy");
            }
        }

        // The small "Edited" tag on the thumbnail
        public Visibility EditedVisibility => IsEdited ? Visibility.Visible : Visibility.Collapsed;

        public ClipItem(string path)
        {
            FilePath = path;
            Name = Path.GetFileNameWithoutExtension(path);

            // "Counter-Strike 2_20261206_212441" or "..._trim" → game + whether it was trimmed
            var m = Regex.Match(Name, @"^(.*?)_(\d{8}_\d{6})(.*)$");
            if (m.Success)
            {
                Game = m.Groups[1].Value == "clip" ? "Desktop" : m.Groups[1].Value;
                IsEdited = m.Groups[3].Value.Length > 0;
                _title = ClipperState.GetClipTitle(Path.GetFileName(path)) ?? Game;
            }
            else
            {
                Game = "Other";
                _title = ClipperState.GetClipTitle(Path.GetFileName(path)) ?? Name;
            }
            _isFavourite = ClipperState.IsFavourite(Path.GetFileName(path));
            var info = new FileInfo(path);
            Created = info.CreationTime;
            SizeBytes = info.Length;
            SizeText = $"{info.Length / 1048576.0:0} MB";
        }

        // Call from the UI thread (BitmapImage must be created there)
        public async Task LoadDetailsAsync()
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(FilePath);

                var video = await file.Properties.GetVideoPropertiesAsync();
                var d = video.Duration;
                DurationSeconds = d.TotalSeconds;
                DurationText = d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss");
                QualityText = $"{video.Width}×{video.Height}";

                using var thumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 320);
                if (thumb != null)
                {
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(thumb);
                    Thumbnail = bmp;
                }
            }
            catch
            {
                // File busy or unreadable: leave the placeholder
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
