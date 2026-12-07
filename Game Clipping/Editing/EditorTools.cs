using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Game_Clipping.Editing
{
    // Extra Editor exports, all with Windows' own media tools
    public static class EditorTools
    {
        // ---------- Vertical 9:16 (TikTok, Shorts, Reels), keeps the sound ----------
        // The clip is scaled to the video's height and slid sideways; anything outside the tall frame is cut off.
        // cropPosition: 0 = left edge, 0.5 = middle, 1 = right edge
        public static async Task SaveVerticalAsync(StorageFile src, StorageFile dst, double start, double end, double duration,
                                                   double cropPosition, IProgress<double> progress)
        {
            var clip = await MediaClip.CreateFromFileAsync(src);
            clip.TrimTimeFromStart = TimeSpan.FromSeconds(start);
            clip.TrimTimeFromEnd = TimeSpan.FromSeconds(Math.Max(0, duration - end));
            var video = clip.GetVideoEncodingProperties();

            uint outH = Math.Min(video.Height, 1920u) & ~1u;
            uint outW = (uint)(outH * 9 / 16) & ~1u;
            double scaledW = video.Width * (outH / (double)video.Height);

            var comp = new MediaComposition();
            comp.Clips.Add(MediaClip.CreateFromColor(Microsoft.UI.Colors.Black, clip.TrimmedDuration));   // the tall black frame
            var layer = new MediaOverlayLayer();
            layer.Overlays.Add(new MediaOverlay(clip,
                new Rect(-(scaledW - outW) * Math.Clamp(cropPosition, 0, 1), 0, scaledW, outH), 1.0) { AudioEnabled = true });
            comp.OverlayLayers.Add(layer);

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Video.Width = outW;
            profile.Video.Height = outH;
            profile.Video.Bitrate = 12_000_000;
            if (video.FrameRate.Numerator > 0) { profile.Video.FrameRate.Numerator = video.FrameRate.Numerator; profile.Video.FrameRate.Denominator = video.FrameRate.Denominator; }

            await comp.RenderToFileAsync(dst, MediaTrimmingPreference.Precise, profile).AsTask(progress);
        }

        // ---------- Normal speed with audio levels (and optionally vertical) ----------
        // Clips recorded with the mic on have 3 audio tracks: 0 = game + mic, 1 = game, 2 = mic.
        // gameVolume / micVolume: 1 = as recorded, 0 = muted, up to 2 = twice as loud.
        // Clips with one track: gameVolume sets the volume of everything.
        public static async Task SaveAsync(StorageFile src, StorageFile dst, double start, double end, double duration,
                                           double gameVolume, double micVolume, bool vertical, double cropPosition,
                                           IProgress<double> progress)
        {
            async Task<MediaClip> Load(int track, double volume)
            {
                var c = await MediaClip.CreateFromFileAsync(src);
                c.TrimTimeFromStart = TimeSpan.FromSeconds(start);
                c.TrimTimeFromEnd = TimeSpan.FromSeconds(Math.Max(0, duration - end));
                if (track >= 0 && c.EmbeddedAudioTracks.Count > track) c.SelectedEmbeddedAudioTrackIndex = (uint)track;
                c.Volume = volume;
                return c;
            }

            var probe = await MediaClip.CreateFromFileAsync(src);
            bool split = probe.EmbeddedAudioTracks.Count >= 3;
            var video = probe.GetVideoEncodingProperties();

            // Main picture + game sound (or everything, for single-track clips)
            var main = await Load(split ? 1 : 0, gameVolume);
            var comp = new MediaComposition();
            MediaEncodingProfile profile;

            if (vertical)
            {
                uint outH = Math.Min(video.Height, 1920u) & ~1u;
                uint outW = (uint)(outH * 9 / 16) & ~1u;
                double scaledW = video.Width * (outH / (double)video.Height);
                comp.Clips.Add(MediaClip.CreateFromColor(Microsoft.UI.Colors.Black, main.TrimmedDuration));
                var layer = new MediaOverlayLayer();
                layer.Overlays.Add(new MediaOverlay(main,
                    new Rect(-(scaledW - outW) * Math.Clamp(cropPosition, 0, 1), 0, scaledW, outH), 1.0) { AudioEnabled = true });
                comp.OverlayLayers.Add(layer);

                profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
                profile.Video.Width = outW;
                profile.Video.Height = outH;
                profile.Video.Bitrate = 12_000_000;
                if (video.FrameRate.Numerator > 0) { profile.Video.FrameRate.Numerator = video.FrameRate.Numerator; profile.Video.FrameRate.Denominator = video.FrameRate.Denominator; }
            }
            else
            {
                comp.Clips.Add(main);
                profile = await MediaEncodingProfile.CreateFromFileAsync(src);   // same size and quality as the clip
            }

            // Mic as a second, invisible layer that only adds its sound
            if (split && micVolume > 0)
            {
                var micLayer = new MediaOverlayLayer();
                micLayer.Overlays.Add(new MediaOverlay(await Load(2, micVolume), new Rect(0, 0, 2, 2), 0.0) { AudioEnabled = true });
                comp.OverlayLayers.Add(micLayer);
            }

            await comp.RenderToFileAsync(dst, MediaTrimmingPreference.Precise, profile).AsTask(progress);
        }

        // ---------- Slow motion (no sound: slowed-down audio sounds wrong) ----------
        // Every original frame is kept and shown for longer, so 60 fps at 50% plays back as smooth 30 fps.
        // vertical: also crop to 9:16 at cropPosition.
        public static async Task SaveSlowMotionAsync(StorageFile src, StorageFile dst, double start, double end,
                                                     double speed, bool vertical, double cropPosition, IProgress<double> progress)
        {
            var clip = await MediaClip.CreateFromFileAsync(src);
            var comp = new MediaComposition();
            comp.Clips.Add(clip);
            var video = clip.GetVideoEncodingProperties();

            double srcFps = video.FrameRate.Denominator > 0 && video.FrameRate.Numerator > 0
                ? video.FrameRate.Numerator / (double)video.FrameRate.Denominator : 60;
            int totalFrames = (int)((end - start) * srcFps);

            // Frames are fetched at up to 1080p; vertical cuts a 9:16 window out of them
            uint h = Math.Min(video.Height, 1080u) & ~1u;
            uint w = (uint)(video.Width * (h / (double)video.Height)) & ~1u;
            uint outW = vertical ? (uint)(h * 9 / 16) & ~1u : w, outH = h;
            var crop = new BitmapBounds { X = (uint)((w - outW) * Math.Clamp(cropPosition, 0, 1)), Y = 0, Width = outW, Height = outH };

            var input = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, outW, outH);
            input.Properties[new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6")] = outW * 4;   // MF_MT_DEFAULT_STRIDE: rows go top to bottom
            var source = new MediaStreamSource(new VideoStreamDescriptor(input))
            {
                BufferTime = TimeSpan.Zero,
                Duration = TimeSpan.FromSeconds((end - start) / speed)
            };

            double frameSeconds = 1 / srcFps / speed;   // how long each original frame is now shown
            var queue = new Queue<SoftwareBitmap>();
            int fetched = 0, sent = 0;

            source.SampleRequested += async (s, e) =>
            {
                var deferral = e.Request.GetDeferral();
                try
                {
                    if (sent >= totalFrames) { e.Request.Sample = null; return; }   // done

                    if (queue.Count == 0)
                    {
                        // Fetch the next 30 frames in one go (much faster than one by one)
                        var times = new List<TimeSpan>();
                        for (int i = fetched; i < Math.Min(totalFrames, fetched + 30); i++)
                            times.Add(TimeSpan.FromSeconds(start + i / srcFps));
                        fetched += times.Count;
                        foreach (var stream in await comp.GetThumbnailsAsync(times, (int)w, (int)h, VideoFramePrecision.NearestFrame))
                        {
                            var decoder = await BitmapDecoder.CreateAsync(stream);
                            var transform = new BitmapTransform { ScaledWidth = w, ScaledHeight = h, Bounds = crop };
                            queue.Enqueue(await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage));
                            stream.Dispose();
                        }
                    }

                    using var bitmap = queue.Dequeue();
                    var buffer = new Windows.Storage.Streams.Buffer(outW * outH * 4);
                    bitmap.CopyToBuffer(buffer);
                    buffer.Length = outW * outH * 4;

                    var sample = MediaStreamSample.CreateFromBuffer(buffer, TimeSpan.FromSeconds(sent * frameSeconds));
                    sample.Duration = TimeSpan.FromSeconds(frameSeconds);
                    e.Request.Sample = sample;
                    sent++;
                    progress.Report(sent * 100.0 / totalFrames);
                }
                catch { e.Request.Sample = null; }   // stop cleanly on any problem
                finally { deferral.Complete(); }
            };

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = null;
            profile.Video.Width = outW;
            profile.Video.Height = outH;
            profile.Video.Bitrate = 15_000_000;
            profile.Video.FrameRate.Numerator = (uint)Math.Round(srcFps * speed);
            profile.Video.FrameRate.Denominator = 1;

            using var output = await dst.OpenAsync(FileAccessMode.ReadWrite);
            var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
            var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, output, profile);
            if (!prepared.CanTranscode) throw new InvalidOperationException($"Windows can't make this ({prepared.FailureReason}).");
            await prepared.TranscodeAsync().AsTask();
        }
    }
}
