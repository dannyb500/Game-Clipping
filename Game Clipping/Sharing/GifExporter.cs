using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace Game_Clipping.Sharing
{
    // Turns part of a clip into a looping GIF, using Windows' own video and GIF tools.
    public static class GifExporter
    {
        public const int MaxSeconds = 10;

        public static async Task<string> ExportAsync(string sourcePath, double startSec, double lengthSec, int width, int fps,
                                                     IProgress<double> progress, CancellationToken cancel)
        {
            var src = await StorageFile.GetFileFromPathAsync(sourcePath);
            var clip = await MediaClip.CreateFromFileAsync(src);
            var comp = new MediaComposition();
            comp.Clips.Add(clip);

            // Keep every requested time strictly inside the clip
            double durationSec = comp.Duration.TotalSeconds;
            double frameStep = 1.0 / fps;
            startSec = Math.Max(0, Math.Min(startSec, durationSec - frameStep * 2));
            lengthSec = Math.Min(Math.Min(lengthSec, MaxSeconds), durationSec - startSec - frameStep);
            if (lengthSec <= 0) throw new InvalidOperationException("Selected range is outside the clip.");

            var video = clip.GetVideoEncodingProperties();
            width = Math.Max(2, width & ~1);
            int height = Math.Max(2, (int)(Math.Round(width * (double)video.Height / video.Width / 2) * 2));

            Directory.CreateDirectory(ClipCompressor.OutputFolder);
            var folder = await StorageFolder.GetFolderFromPathAsync(ClipCompressor.OutputFolder);
            var dst = await folder.CreateFileAsync($"{Path.GetFileNameWithoutExtension(sourcePath)}.gif", CreationCollisionOption.ReplaceExisting);

            SoftwareBitmap pending = null;   // the frame the encoder hasn't committed yet
            try
            {
                using (var stream = await dst.OpenAsync(FileAccessMode.ReadWrite))
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.GifEncoderId, stream);

                    // Loop forever (optional, so a failure here shouldn't abort the export)
                    try
                    {
                        await encoder.BitmapContainerProperties.SetPropertiesAsync(new[]
                        {
                            new KeyValuePair<string, BitmapTypedValue>("/appext/Application",
                                new BitmapTypedValue(System.Text.Encoding.ASCII.GetBytes("NETSCAPE2.0"), PropertyType.UInt8Array)),
                            new KeyValuePair<string, BitmapTypedValue>("/appext/Data",
                                new BitmapTypedValue(new byte[] { 3, 1, 0, 0, 0 }, PropertyType.UInt8Array)),
                        });
                    }
                    catch { }

                    ushort delay = (ushort)Math.Max(2, Math.Round(100.0 / fps));   // GIF timing is in 1/100 s
                    int total = Math.Max(1, (int)(lengthSec * fps));

                    for (int i = 0; i < total; i += 20)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var times = Enumerable.Range(i, Math.Min(20, total - i))
                                              .Select(n => TimeSpan.FromSeconds(Math.Min(startSec + n / (double)fps, durationSec - frameStep)))
                                              .ToList();
                        var frames = await comp.GetThumbnailsAsync(times, width, height, VideoFramePrecision.NearestFrame);

                        foreach (var frame in frames)
                        {
                            var decoder = await BitmapDecoder.CreateAsync(frame);
                            var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                            frame.Dispose();

                            if (pending != null)
                            {
                                await encoder.GoToNextFrameAsync();   // commits the previous frame
                                pending.Dispose();                    // safe to free it now
                            }

                            encoder.SetSoftwareBitmap(bitmap);
                            await encoder.BitmapProperties.SetPropertiesAsync(new[]
                            {
                                new KeyValuePair<string, BitmapTypedValue>("/grctlext/Delay", new BitmapTypedValue(delay, PropertyType.UInt16))
                            });
                            pending = bitmap;
                        }
                        progress?.Report(Math.Min(95, (i + 20) * 95.0 / total));
                    }

                    await encoder.FlushAsync();   // commits the last frame
                    pending?.Dispose();
                    pending = null;
                }
                progress?.Report(100);
                return dst.Path;
            }
            catch
            {
                pending?.Dispose();
                try { await dst.DeleteAsync(); } catch { }
                throw;
            }
        }
    }
}