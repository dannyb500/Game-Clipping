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
        public string Title { get; }     // what the Library shows as the clip's name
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

        public string DateText =>
            Created.Date == DateTime.Today ? $"Today, {Created:HH:mm}" :
            Created.Date == DateTime.Today.AddDays(-1) ? $"Yesterday, {Created:HH:mm}" :
            Created.ToString("ddd d MMM, HH:mm");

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
                Title = IsEdited ? $"{Game} (edited)" : Game;
            }
            else
            {
                Game = "Other";
                Title = Name;
            }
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
