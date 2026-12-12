using System.Runtime.InteropServices.WindowsRuntime;
using StreamNest.App.Services;
using StreamNest.Core;
using Windows.Graphics.Imaging;
using Microsoft.UI.Xaml.Media.Imaging;

namespace StreamNest.App.Services
{
    internal static class AppState
    {
        public static readonly string Directory = System.IO.Directory.CreateTempSubdirectory("streamnest-ui-").FullName;
        private static readonly Dictionary<string, string> Values = new()
        {
            ["destination"] = @"D:\Media\Downloads",
            ["ui-language"] = "en",
            ["theme"] = "light"
        };
        public static string Get(string key, string fallback) => Values.GetValueOrDefault(key, fallback);
        public static void Set(string key, string value) => Values[key] = value;
    }
}

namespace StreamNest.App
{
    // Compiled only for the opt-in, unpackaged Windows UI test. The runner uses the actual
    // MAUI visual tree, controllers and public sample links, without contacting checkout.
    public partial class MainPage
    {
        private static readonly string Output = Environment.GetEnvironmentVariable("STREAMNEST_UI_OUTPUT")
            ?? throw new InvalidOperationException("Use tests/WindowsUI/Run.ps1.");
        private static void Log(string message) => File.AppendAllText(Path.Combine(Output, "run.log"), message + Environment.NewLine);
        private static void Require(bool value, string name)
        {
            if (!value) throw new InvalidOperationException(name);
        }

        internal async void RunSmokeTests(object? sender, EventArgs args)
        {
            Loaded -= RunSmokeTests;
            try
            {
                await Task.Delay(600);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                var ct = timeout.Token;
                const string playlist = "https://www.youtube.com/playlist?list=UUJZ74cLXJDdVkAdWfSUdYTw";
                const string movie = "https://youtu.be/eQMxjDPPrdY";
                const string clip = "https://youtu.be/56CAfze5K6k";
                Log($"Window {Width} × {Height}");
                LinkInput.Text = movie + " unsupported";
                await InspectAsync();
                Require(InvalidLinks.IsVisible && selectedCount == 1 && details != null, "Invalid link isolation");
                var videoDetails = details!;
                Log(videoDetails.Title + " " + videoDetails.Captions.Count);
                var list = new List<DownloadLink>();
                await foreach (var link in links.ExpandAsync(playlist, ct)) list.Add(link);
                var books = list.Where(item => item.Duration > TimeSpan.FromMinutes(10)).ToList();
                foreach (var book in books.Take(12)) Log(book.Title);
                var bookLink = books.FirstOrDefault(item => item.Title.Contains("Time Machine")) ?? books.First();
                var bookUrl = "https://youtu.be/" + YouTubeLink.GetVideoId(bookLink.Url);
                var bookDetails = await audio.InspectDetailsAsync(bookUrl, ct);
                var bookVideo = await video.InspectDetailsAsync(bookUrl, ct);
                var clipDetails = await audio.InspectDetailsAsync(clip, ct);
                Log($"Chapters {bookDetails.Chapters.Count} · playlist {list.Count}");
                Require(list.Count > 5 && videoDetails.Captions.Count > 0, "Live sample availability");

                // Check mode changes with a noncontiguous selection and a genuine transfer.
                ResetSelection();
                rows.Add(new QueueRow(new(clip, clipDetails.Title)));
                rows.Add(new QueueRow(new(movie, videoDetails.Title)) { Selected = false });
                RefreshSelection();
                await SwitchMode(MediaKind.Audio);
                Require(selectedCount == 1 && rows[0].Selected && !rows[1].Selected && SelectedSettings?.Kind == MediaKind.Audio,
                    "Mode change altered selection");
                LinkInput.Text = clip;
                await InspectAsync();
                Formats.SelectedItem = "MP3";
                Rights.IsChecked = true;
                Require(Save.IsEnabled, "No enabled save action");
                preferredFolder = AppState.Directory;
                using var save = CancellationTokenSource.CreateLinkedTokenSource(ct);
                operation = save;
                await ProcessQueueAsync(SelectedSettings!, save);
                operation = null;
                Require(File.Exists(savedPath) && history.Read().Single().Completed && allowance.GetStatus().Remaining == 4,
                    "Save, history or allowance");
                Log("Verified MP3 download, history and allowance");
                TransferDetail.IsVisible = false;
                preferredFolder = AppState.Get("destination", "");
                history.Clear(history.Read());
                var working = Environment.CurrentDirectory;
                Environment.CurrentDirectory = AppState.Directory;
                Directory.CreateDirectory("Downloads");
                var index = 0;
                foreach (var sample in new[] { (clipDetails, clip, "mp3", "192 kb/s"), (videoDetails, movie, "mp4", "720p"),
                    (bookDetails, bookLink.Url, "m4a", "128 kb/s") })
                {
                    var (media, url, ext, quality) = sample;
                    var path = Path.Combine("Downloads", new string(media.Title.Split('|')[0].Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray()).Trim() + "." + ext);
                    File.WriteAllBytes(path, []); // Placeholder for the existence check in the history fixture.
                    history.Write(new DownloadJob(Guid.NewGuid(), DateTimeOffset.Now.AddMinutes(-20 * ++index), url,
                        media.Title, new(ext == "mp4" ? MediaKind.Video : MediaKind.Audio, ext, quality, null, null, false),
                        "Downloads", JobState.Saved, path));
                }

                async Task Capture(Page page, string name)
                {
                    await Task.Delay(325, ct);
                    var native = (Microsoft.UI.Xaml.FrameworkElement)page.Handler!.PlatformView!;
                    var bitmap = new RenderTargetBitmap();
                    var factor = 1900 / native.ActualWidth / native.XamlRoot.RasterizationScale;
                    await bitmap.RenderAsync(native, (int)(native.ActualWidth * factor), (int)(native.ActualHeight * factor));
                    Require(bitmap.PixelWidth >= 1366 && bitmap.PixelHeight >= 768, "Screen too small");
                    var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                    Require(pixels.Any(p => p != 0), "Empty visual tree");
                    using var file = File.Create(Path.Combine(Output, name + ".png"));
                    using var stream = file.AsRandomAccessStream();
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                        (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
                    await encoder.FlushAsync();
                }

                void Preview(string url, MediaDetails media, MediaKind mode, string format)
                {
                    ResetSelection();
                    LinkInput.Text = url;
                    kind = mode;
                    previewRow = new QueueRow(new(url, media.Title));
                    previewRow.SetMedia(media);
                    rows.Add(previewRow);
                    details = media;
                    RefreshSelection();
                    PopulatePreview();
                    Formats.SelectedItem = format;
                    Rights.IsChecked = true;
                    UpdateControls();
                    Require(Save.IsEnabled && Save.Width > 0 && OptionsCard.IsVisible && SelectedSettings is not null, "Preview controls");
                }

                foreach (var language in Strings.Codes)
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.CreateSpecificCulture(
                        language == "pt" ? "pt-BR" : language == "en" ? "en-US" : language);
                    AppState.Set("ui-language", language);
                    Strings.Apply(language);
                    var code = language == "en" ? "en-us" : language;
                    Log(code);
                    Preview(bookUrl, bookVideo, MediaKind.Video, "MP4");
                    await Task.Delay(500, ct);
                    await Capture(this, code + "-1");
                    Preview(movie, videoDetails, MediaKind.Video, "MP4");
                    await Task.Delay(500, ct);
                    CaptionPicker.SelectedIndex = 1 + videoDetails.Captions.ToList().FindIndex(x => x.Code == "en" && !x.IsAutomatic);
                    Require(SelectedSettings?.CaptionCode == "en", "Caption selection");
                    await Capture(this, code + "-4");

                    ResetSelection();
                    LinkInput.Text = playlist;
                    foreach (var item in books.Concat(list.Except(books)).Take(20))
                        rows.Add(new QueueRow(item) { Selected = rows.Count is 0 or 2 or 3,
                            PreviewText = "YouTube  ·  " + FormatDuration(item.Duration ?? TimeSpan.Zero) });
                    var chooser = new SelectionPage(rows, SelectionSummary, 4);
                    await Navigation.PushModalAsync(chooser, false);
                    await Capture(chooser, code + "-2");
                    await Navigation.PopModalAsync(false);
                    Preview(clip, clipDetails, MediaKind.Audio, "MP3");
                    await Task.Delay(350, ct);
                    await Capture(this, code + "-3");
                    var recent = new HistoryPage(history, files, RetryAsync);
                    await Navigation.PushModalAsync(recent, false);
                    await Capture(recent, code + "-5");
                    await Navigation.PopModalAsync(false);
                    Preview(bookUrl, bookDetails, MediaKind.Audio, "M4A");
                    previewRow!.Selected = false;
                    selectedCount = 0;
                    Rights.IsChecked = false;
                    await ShowSavedFileAsync(SavedPathForBook());
                    UpdateControls();
                    await Task.Delay(350, ct);
                    await Capture(this, code + "-6");
                    if (language is "de" or "ru" or "pl")
                    {
                        var settings = new SettingsPage(storeFeatures, subscription, files, allowance, history);
                        await Navigation.PushModalAsync(settings, false);
                        await Capture(settings, code + "-settings");
                        await Navigation.PopModalAsync(false);
                    }
                    if (Environment.GetEnvironmentVariable("STREAMNEST_UI_QUICK") == "1") break;
                }
                var window = Window!;
                window.Width = window.MinimumWidth;
                window.Height = window.MinimumHeight;
                await Task.Delay(550, ct);
                Preview(movie, videoDetails, MediaKind.Video, "MP4");
                await Task.Delay(450, ct);
                Require(Save.IsVisible && Save.IsEnabled && Save.Width >= 120 && Save.Height >= 32 && LinkInput.Width >= 80,
                    "Minimum window layout");
                Log($"Minimum content {Width} × {Height}, action {Save.Width} × {Save.Height}");
                await Capture(this, "minimum-layout");
                await ShowSavedFileAsync(SavedPathForBook());
                rows[0].Selected = false;
                selectedCount = 0;
                await SwitchMode(MediaKind.Audio);
                Require(selectedCount == 1 && details is not null && SelectedSettings?.Kind == MediaKind.Audio,
                    "Choose another mode after saving one file");

                string SavedPathForBook() => Path.Combine(AppState.Directory, history.Read().Single(j => j.Settings.Format == "m4a").Path!);
                Environment.CurrentDirectory = working;
                Log("PASS");
                Directory.Delete(AppState.Directory, true);
                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                Log(ex.ToString());
                Environment.Exit(1);
            }
        }
    }
}
