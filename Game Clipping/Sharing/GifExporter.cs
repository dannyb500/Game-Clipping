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
            lengthSec = Math.Min(lengthSec, MaxSeconds);
            var src = await StorageFile.GetFileFromPathAsync(sourcePath);
            var clip = await MediaClip.CreateFromFileAsync(src);
            var comp = new MediaComposition();
            comp.Clips.Add(clip);

            var video = clip.GetVideoEncodingProperties();
            int height = (int)(Math.Round(width * (double)video.Height / video.Width / 2) * 2);

            Directory.CreateDirectory(ClipCompressor.OutputFolder);
            var folder = await StorageFolder.GetFolderFromPathAsync(ClipCompressor.OutputFolder);
            var dst = await folder.CreateFileAsync($"{Path.GetFileNameWithoutExtension(sourcePath)}.gif", CreationCollisionOption.ReplaceExisting);

            try
            {
                using (var stream = await dst.OpenAsync(FileAccessMode.ReadWrite))
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.GifEncoderId, stream);

                    // Loop forever (the "NETSCAPE2.0" block every GIF player understands)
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
                    catch
                    {
                        // If setting animation properties fails, continue without looping metadata
                        // Some systems may not support these properties
                    }

                    ushort delay = (ushort)Math.Round(100.0 / fps);   // GIF timing is in 1/100 s
                    int total = (int)(lengthSec * fps);
                    bool first = true;

                    // Ask for frames 20 at a time
                    for (int i = 0; i < total; i += 20)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var times = Enumerable.Range(i, Math.Min(20, total - i))
                                              .Select(n => TimeSpan.FromSeconds(startSec + n / (double)fps)).ToList();
                        var frames = await comp.GetThumbnailsAsync(times, width, height, VideoFramePrecision.NearestFrame);

                        foreach (var frame in frames)
                        {
                            var decoder = await BitmapDecoder.CreateAsync(frame);
                            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                            if (!first) await encoder.GoToNextFrameAsync();
                            first = false;
                            encoder.SetSoftwareBitmap(bitmap);
                            await encoder.BitmapProperties.SetPropertiesAsync(new[]
                            {
                                new KeyValuePair<string, BitmapTypedValue>("/grctlext/Delay", new BitmapTypedValue(delay, PropertyType.UInt16))
                            });
                            frame.Dispose();
                        }
                        progress.Report(Math.Min(95, (i + 20) * 95.0 / total));
                    }
                    await encoder.FlushAsync();
                }
                progress.Report(100);
                return dst.Path;
            }
            catch
            {
                try { await dst.DeleteAsync(); } catch { }
                throw;
            }
        }
    }
}
