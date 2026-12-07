using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Game_Clipping
{
    // Storage limit: when the clip folder grows past the limit, the oldest clips are deleted.
    // Never touches favourites or edited clips. Compressed share copies go first (they can be made again).
    public static class ClipStorage
    {
        public static long FolderBytes()
        {
            if (!Directory.Exists(ClipperState.ClipFolder)) return 0;
            return Directory.EnumerateFiles(ClipperState.ClipFolder, "*.mp4", SearchOption.AllDirectories)
                            .Sum(f => SafeLength(f));
        }

        // Returns how many clips were deleted
        public static Task<int> EnforceLimitAsync() => Task.Run(() =>
        {
            int limitGB = ClipperState.Settings.StorageLimitGB;
            string folder = ClipperState.ClipFolder;
            if (limitGB <= 0 || !Directory.Exists(folder)) return 0;

            long limit = limitGB * 1073741824L;
            var all = Directory.EnumerateFiles(folder, "*.mp4", SearchOption.AllDirectories)
                               .Select(f => new FileInfo(f)).ToList();
            long total = all.Sum(f => f.Length);
            if (total <= limit) return 0;

            string compressed = Sharing.ClipCompressor.OutputFolder;
            var candidates = all
                .Where(f => !ClipperState.IsFavourite(f.Name) && !IsEdited(f.Name))
                // compressed copies first, then the oldest clips
                .OrderBy(f => f.DirectoryName!.StartsWith(compressed, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f.CreationTime)
                .ToList();

            int deleted = 0;
            foreach (var f in candidates)
            {
                if (total <= limit) break;
                try
                {
                    long size = f.Length;
                    f.Delete();   // deleted for real: the Recycle Bin wouldn't free any space
                    total -= size;
                    deleted++;
                    ClipperState.ForgetClip(f.Name);
                }
                catch { /* open in a player: skip it */ }
            }
            return deleted;
        });

        // "<Game>_<yyyyMMdd>_<HHmmss>_trim.mp4" and similar = saved from the Editor
        private static bool IsEdited(string fileName) =>
            Regex.IsMatch(Path.GetFileNameWithoutExtension(fileName), @"_\d{8}_\d{6}.+$") &&
            !Regex.IsMatch(Path.GetFileNameWithoutExtension(fileName), @"_\d{8}_\d{6}_[\d.]+MB$");   // compressed copies aren't "edited"

        private static long SafeLength(string path)
        {
            try { return new FileInfo(path).Length; } catch { return 0; }
        }
    }
}
