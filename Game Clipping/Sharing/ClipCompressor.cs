using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Game_Clipping.Sharing
{
    // Re-encodes a clip so the file comes out at (just under) a chosen size,
    // using Windows' own video encoder (hardware accelerated, nothing extra to install).
    public static class ClipCompressor
    {
        // What the compressed clip will look like
        public sealed record Plan(uint VideoKbps, uint AudioKbps, uint Width, uint Height, uint Fps)
        {
            public string Summary => $"{Height}p · {Fps} fps · {VideoKbps / 1000.0:0.#} Mbps";
        }

        // Size of the clip folder's "Compressed" subfolder copies
        public static string OutputFolder => Path.Combine(ClipperState.ClipFolder, "Compressed");

        // Pick bitrate, resolution and frame rate so `seconds` of video fits in `targetMB`
        public static Plan MakePlan(double seconds, double targetMB, uint srcWidth, uint srcHeight, uint srcFps, bool hasAudio = true)
        {
            seconds = Math.Max(1, seconds);
            // 1 MB = 8,388.608 kilobits. Aim for 93%: the encoder overshoots a little, and the MP4 itself takes some space
            double totalKbps = targetMB * 8388.608 * 0.93 / seconds;

            uint audio = !hasAudio ? 0u : totalKbps >= 1500 ? 160u : totalKbps >= 700 ? 128u : 96u;
            double video = Math.Max(250, totalKbps - audio);

            // Fewer bits per second → fewer pixels, or it turns into blocky mush
            uint height = srcHeight;
            if (video < 900) height = Math.Min(height, 480u);
            else if (video < 2200) height = Math.Min(height, 720u);
            else if (video < 5000) height = Math.Min(height, 1080u);
            else if (video < 9000) height = Math.Min(height, 1440u);
            uint width = (uint)(Math.Round(srcWidth * (double)height / srcHeight / 2) * 2);   // keep the shape, even number

            uint fps = video < 1800 && srcFps > 30 ? 30u : Math.Max(1u, srcFps);   // very small files: 30 fps looks better than a blurry 60

            return new Plan((uint)video, audio, width, height, fps);
        }

        // Encode `sourcePath` with `plan` into `destPath`. Reports progress 0-100.
        public static async Task EncodeAsync(string sourcePath, string destPath, Plan plan,
                                             IProgress<double> progress, CancellationToken cancel)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            var src = await StorageFile.GetFileFromPathAsync(sourcePath);
            var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(destPath));
            var dst = await folder.CreateFileAsync(Path.GetFileName(destPath), CreationCollisionOption.ReplaceExisting);

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);   // H.264 + AAC, then our numbers
            profile.Video.Bitrate = plan.VideoKbps * 1000;
            profile.Video.Width = plan.Width;
            profile.Video.Height = plan.Height;
            profile.Video.FrameRate.Numerator = plan.Fps;
            profile.Video.FrameRate.Denominator = 1;
            if (plan.AudioKbps > 0) profile.Audio.Bitrate = plan.AudioKbps * 1000;
            else profile.Audio = null;

            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await transcoder.PrepareFileTranscodeAsync(src, dst, profile);
            if (!prepared.CanTranscode && profile.Audio != null)
            {
                // Clip without sound: try again with video only
                profile.Audio = null;
                prepared = await transcoder.PrepareFileTranscodeAsync(src, dst, profile);
            }
            if (!prepared.CanTranscode)
            {
                await dst.DeleteAsync();
                throw new InvalidOperationException($"Windows can't compress this clip ({prepared.FailureReason}).");
            }

            try
            {
                await prepared.TranscodeAsync().AsTask(cancel, progress);
            }
            catch
            {
                try { await dst.DeleteAsync(); } catch { }   // don't leave half a file behind
                throw;
            }
        }

        // Compress to fit, checking the result and trying once more (smaller) if the encoder overshot
        public static async Task<string> CompressToSizeAsync(string sourcePath, double seconds, double targetMB,
                                                             uint srcWidth, uint srcHeight, uint srcFps,
                                                             IProgress<double> progress, CancellationToken cancel)
        {
            string name = Path.GetFileNameWithoutExtension(sourcePath);
            string dest = Path.Combine(OutputFolder, $"{name}_{targetMB:0.#}MB.mp4");
            long limit = (long)(targetMB * 1024 * 1024);

            var plan = MakePlan(seconds, targetMB, srcWidth, srcHeight, srcFps);
            await EncodeAsync(sourcePath, dest, plan, new Progress<double>(p => progress.Report(p * 0.9)), cancel);

            long size = new FileInfo(dest).Length;
            if (size > limit)
            {
                // Overshot: scale the bitrate down by how much we missed, plus a bit
                double ratio = (double)limit / size * 0.92;
                var smaller = plan with { VideoKbps = (uint)Math.Max(200, plan.VideoKbps * ratio) };
                await EncodeAsync(sourcePath, dest, smaller, new Progress<double>(p => progress.Report(90 + p * 0.1)), cancel);
            }
            progress.Report(100);
            return dest;
        }

        // Puts the file on the clipboard, so Ctrl+V in Discord / Explorer pastes the video itself
        public static async Task CopyFileToClipboardAsync(string path)
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage
            {
                RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy
            };
            package.SetStorageItems(new IStorageItem[] { file });
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();   // stays on the clipboard after the app closes
        }

        // Frame rate stored in the file (frames per 1000 seconds), e.g. 60000 → 60
        public static async Task<uint> ReadFpsAsync(string path)
        {
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(path);
                var props = await file.Properties.RetrievePropertiesAsync(new[] { "System.Video.FrameRate" });
                if (props.TryGetValue("System.Video.FrameRate", out object? v) && v is uint milli && milli > 0)
                    return (uint)Math.Round(milli / 1000.0);
            }
            catch { }
            return 60;
        }
    }
}
