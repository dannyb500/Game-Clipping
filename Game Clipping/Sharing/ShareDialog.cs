using Game_Clipping.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Game_Clipping.Sharing
{
    // "Share clip": pick a file size, compress to fit, then the file is copied ready to paste
    public static class ShareDialog
    {
        private static readonly (string Label, double MB)[] Sizes =
        {
            ("10 MB · Discord", 10),
            ("25 MB", 25),
            ("50 MB · Discord Nitro Basic", 50),
            ("100 MB", 100),
        };

        public static async Task ShowAsync(XamlRoot root, ClipItem clip)
        {
            // What we're starting from
            var file = await StorageFile.GetFileFromPathAsync(clip.FilePath);
            var video = await file.Properties.GetVideoPropertiesAsync();
            double seconds = video.Duration.TotalSeconds;
            uint fps = await ClipCompressor.ReadFpsAsync(clip.FilePath);
            double originalMB = clip.SizeBytes / 1048576.0;

            // ---------- Build the dialog ----------
            var options = new RadioButtons { Header = "File size" };
            options.Items.Add($"Original · {originalMB:0} MB (no compression)");
            foreach (var (label, mb) in Sizes) options.Items.Add(label);
            options.Items.Add("Custom");
            options.Items.Add($"GIF · 480 px, 15 fps, first {Math.Min(GifExporter.MaxSeconds, (int)Math.Ceiling(seconds))} s");

            var custom = new NumberBox
            {
                Header = "Size in MB",
                Minimum = 1, Maximum = 4000, Value = 20,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                Width = 160, HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Collapsed
            };
            var estimate = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
            var progress = new ProgressBar { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Title = "Share clip",
                PrimaryButtonText = "Compress and copy",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                Content = new StackPanel
                {
                    Spacing = 14, MinWidth = 380,
                    Children =
                    {
                        new TextBlock { Text = $"{clip.Title} · {video.Width}×{video.Height} · {seconds:0} s", Opacity = 0.75 },
                        options, custom, estimate, progress, status
                    }
                }
            };

            // ---------- Which size is picked ----------
            bool IsGif() => options.SelectedIndex == Sizes.Length + 2;
            double? TargetMB() => options.SelectedIndex switch
            {
                0 => null,                                                     // original
                int i when i >= 1 && i <= Sizes.Length => Sizes[i - 1].MB,
                _ => double.IsNaN(custom.Value) ? null : custom.Value
            };

            void UpdateEstimate()
            {
                custom.Visibility = options.SelectedIndex == Sizes.Length + 1 ? Visibility.Visible : Visibility.Collapsed;
                double? mb = TargetMB();
                if (IsGif())
                {
                    estimate.Text = "Loops, works anywhere images do. GIFs look worse than video and get big fast, so it's kept small.";
                    dialog.PrimaryButtonText = "Make GIF and copy";
                }
                else if (mb == null)
                {
                    estimate.Text = "Copies the clip exactly as it is.";
                    dialog.PrimaryButtonText = "Copy";
                }
                else if (mb >= originalMB)
                {
                    estimate.Text = "The clip is already smaller than this, so it will be copied as it is.";
                    dialog.PrimaryButtonText = "Copy";
                }
                else
                {
                    var plan = ClipCompressor.MakePlan(seconds, mb.Value, video.Width, video.Height, fps);
                    estimate.Text = $"Comes out at about {plan.Summary}.";
                    dialog.PrimaryButtonText = "Compress and copy";
                }
            }
            options.SelectionChanged += (s, e) => UpdateEstimate();
            custom.ValueChanged += (s, e) => UpdateEstimate();
            options.SelectedIndex = originalMB > 10 ? 1 : 0;   // Discord size by default if it needs shrinking
            UpdateEstimate();

            // ---------- Compress when the button is pressed ----------
            string? result = null;
            CancellationTokenSource? cancel = null;

            dialog.PrimaryButtonClick += async (s, args) =>
            {
                if (result != null)   // second press = "Show in folder"
                {
                    Process.Start("explorer.exe", $"/select,\"{result}\"");
                    return;
                }

                args.Cancel = true;   // keep the dialog open while we work
                var deferral = args.GetDeferral();
                double? mb = TargetMB();
                try
                {
                    if (IsGif())
                    {
                        cancel = new CancellationTokenSource();
                        options.IsEnabled = custom.IsEnabled = false;
                        dialog.IsPrimaryButtonEnabled = false;
                        progress.Visibility = Visibility.Visible;
                        status.Visibility = Visibility.Visible;
                        status.Text = "Making the GIF…";
                        result = await GifExporter.ExportAsync(clip.FilePath, 0, seconds, 480, 15,
                            new Progress<double>(p => progress.Value = p), cancel.Token);
                    }
                    else if (mb == null || mb >= originalMB)
                    {
                        result = clip.FilePath;
                    }
                    else
                    {
                        cancel = new CancellationTokenSource();
                        options.IsEnabled = custom.IsEnabled = false;
                        dialog.IsPrimaryButtonEnabled = false;
                        progress.Visibility = Visibility.Visible;
                        status.Visibility = Visibility.Visible;
                        status.Text = "Compressing…";

                        result = await ClipCompressor.CompressToSizeAsync(clip.FilePath, seconds, mb.Value,
                            video.Width, video.Height, fps,
                            new Progress<double>(p => progress.Value = p), cancel.Token);
                    }

                    await ClipCompressor.CopyFileToClipboardAsync(result);

                    long bytes = new FileInfo(result).Length;
                    status.Visibility = Visibility.Visible;
                    status.Text = $"Done: {bytes / 1048576.0:0.0} MB. It's copied, so just press Ctrl+V in Discord (or any folder) to paste it.";
                    progress.Value = 100;
                    estimate.Visibility = Visibility.Collapsed;
                    dialog.PrimaryButtonText = "Show in folder";
                    dialog.CloseButtonText = "Done";
                    dialog.IsPrimaryButtonEnabled = true;
                }
                catch (OperationCanceledException)
                {
                    status.Text = "Cancelled.";
                    ResetControls();
                }
                catch (Exception ex)
                {
                    status.Visibility = Visibility.Visible;
                    status.Text = $"Couldn't compress the clip: {ex.Message}";
                    ResetControls();
                }
                finally
                {
                    deferral.Complete();
                }

                void ResetControls()
                {
                    result = null;
                    options.IsEnabled = custom.IsEnabled = true;
                    dialog.IsPrimaryButtonEnabled = true;
                    progress.Visibility = Visibility.Collapsed;
                }
            };

            // Cancel while compressing stops the encode instead of leaving it running
            dialog.CloseButtonClick += (s, args) => cancel?.Cancel();

            await dialog.ShowAsync();
            cancel?.Cancel();
        }
    }
}
