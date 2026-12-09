using System.Diagnostics;
using System.Net;
using System.Text.Json;
using StreamNest.App.Services;
using StreamNest.Audio;
using StreamNest.Core;
using StreamNest.Video;
using Xunit;

namespace StreamNest.Tests;

public sealed class TikTokTests
{
    private const string Id = "7444548569534795054";
    private const string Page = "https://www.tiktok.com/@tiktok/video/" + Id;
    private const string Media = "https://video.tiktokcdn.com/download";
    private const string Caption = "https://video.tiktokcdn.com/captions";

    [Theory]
    [InlineData(Page + "?lang=en#x", Page)]
    [InlineData("https://www.tiktok.com/@/video/" + Id, "https://www.tiktok.com/@/video/" + Id)]
    [InlineData("tiktok.com/@user.1/video/" + Id + "/", "https://www.tiktok.com/@user.1/video/" + Id)]
    [InlineData("https://vm.tiktok.com/Z12345/?share=1", "https://vm.tiktok.com/Z12345/")]
    [InlineData("https://vt.tiktok.com/Z12345", "https://vt.tiktok.com/Z12345/")]
    [InlineData("www.tiktok.com/t/Z12345?lang=fr", "https://www.tiktok.com/t/Z12345/")]
    [InlineData("https://www.tiktok.com.evil.test/@user/video/123", null)]
    [InlineData("https://user@tiktok.com/@user/video/123", null)]
    [InlineData("https://www.tiktok.com:8443/@user/video/123", null)]
    [InlineData("ftp://www.tiktok.com/@user/video/123", null)]
    [InlineData("https://www.tiktok.com/@user/video/bad", null)]
    [InlineData("https://www.tiktok.com/@user/photo/123", null)]
    [InlineData("https://www.tiktok.com/@user", null)]
    public void RecognizesOnlySupportedPostAndShareLinks(string link, string? expected) =>
        Assert.Equal(expected, TikTokLink.Parse(link)?.Page.AbsoluteUri);

    [Theory]
    [InlineData("@tiktok")]
    [InlineData("@")]
    public async Task ShareLinksAndCanonicalLinksProduceOneQueueItemWithPreview(string redirectHandle)
    {
        var target = Page.Replace("@tiktok", redirectHandle);
        using var http = new HttpClient(new Handler(request => request.RequestUri!.Host == "vm.tiktok.com"
            ? Redirect(target + "?share=1") : Html()));
        var items = new List<DownloadLink>();
        await foreach (var item in new DownloadLinks { TikTok = new(http) }.ExpandAsync(
            "https://vm.tiktok.com/Z123/ " + Page + " " + Page + "?from=web", includeVideoPlaylists: true))
            items.Add(item);
        var single = Assert.Single(items);
        Assert.Equal(target, single.Url);
        Assert.Equal("Preview title", single.Title);
        Assert.Equal(TimeSpan.FromSeconds(2), single.Duration);
    }

    [Fact]
    public async Task ShareRedirectsStayOnTikTok()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal("vm.tiktok.com", request.RequestUri!.Host);
            return Redirect("https://example.org/");
        }));
        var downloader = new VideoDownloader { TikTok = new(http) };
        await Assert.ThrowsAsync<IOException>(() => downloader.InspectAsync("https://vm.tiktok.com/Z123/"));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("https://video.tiktokcdn.com.example.org/clip.mp4", true)]
    [InlineData(Media, false)]
    public async Task UnavailableDownloadsOfferNoVideoOrAudio(string url, bool allow)
    {
        using var http = new HttpClient(new Handler(_ => Html(url, allow)));
        var provider = new TikTokClient(http);
        foreach (var kind in new[] { MediaKind.Video, MediaKind.Audio })
            Assert.Empty((await provider.InspectAsync(TikTokLink.Parse(Page)!, kind, true, default)).Options);
        Assert.Empty((await provider.InspectAsync(TikTokLink.Parse(Page)!, MediaKind.Audio, false, default)).Options);
    }

    [Fact]
    public async Task RejectedTransferLeavesNoFile()
    {
        using var http = new HttpClient(new Handler(request => request.RequestUri!.AbsoluteUri == Page
            ? Html() : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Unavailable</html>") }));
        var video = new VideoDownloader { TikTok = new(http) };
        var option = Assert.Single((await video.InspectAsync(Page)).Options);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var output = Path.Combine(dir.FullName, "post.mp4");
            await Assert.ThrowsAsync<IOException>(() => video.SaveAsync(option, output));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => video.SaveAsync(option, output, cancellationToken: cts.Token));
            Assert.Empty(dir.EnumerateFiles());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task PostExportsOriginalVideoSubtitlesAndAudioFromTheVideo()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(dir.FullName, "source.mp4");
            await MediaProcessor.ExecuteAsync(MediaProcessor.Locate(null)!, ["-f", "lavfi", "-i", "color=s=64x96:d=2",
                "-f", "lavfi", "-i", "sine=duration=2", "-c:v", "mpeg4", "-c:a", "aac", source], default);
            var bytes = await File.ReadAllBytesAsync(source);
            using var http = new HttpClient(new Handler(request =>
            {
                if (request.RequestUri!.AbsoluteUri == Page) return Html();
                Assert.Equal(Page, request.Headers.Referrer?.AbsoluteUri);
                return new(HttpStatusCode.OK) { Content = request.RequestUri.AbsoluteUri == Caption
                    ? new StringContent("WEBVTT\n\n00:00:00.000 --> 00:00:01.000\nHello!\n") : new ByteArrayContent(bytes) };
            }));
            var provider = new TikTokClient(http);
            var video = new VideoDownloader { TikTok = provider };
            var details = await video.InspectDetailsAsync(Page);
            var option = Assert.Single(details.Options);
            Assert.Equal(bytes.Length, option.EstimatedBytes);
            Assert.Equal("64p", option.Quality);
            using var output = new MemoryStream();
            await video.CopyToAsync(option, output);
            Assert.True(output.CanWrite);
            Assert.Equal(bytes, output.ToArray());
            var dest = Path.Combine(dir.FullName, "post.mp4");
            await video.SaveWithDetailsAsync(details, option, dest, Assert.Single(details.Captions));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(dest));
            Assert.Contains("00:00:00,000 --> 00:00:01,000", await File.ReadAllTextAsync(Path.ChangeExtension(dest, ".srt")));
            await Assert.ThrowsAsync<IOException>(() => video.SaveAsync(option, dest));
            await CheckAudioAsync(new AudioDownloader { TikTok = provider }, Page, dir.FullName, default);
        }
        finally { dir.Delete(true); }
    }

    [TikTokLiveFact]
    public async Task PublicTikTokPostDownloadsThroughTheMixedQueue()
    {
        const string youtube = "https://www.youtube.com/watch?v=56CAfze5K6k";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        var queue = new List<DownloadLink>();
        await foreach (var link in new DownloadLinks().ExpandAsync(Page + " " + youtube + " " + Page, ct)) queue.Add(link);
        Assert.Equal([Page, youtube], queue.Select(entry => entry.Url));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var video = new VideoDownloader();
            var details = await video.InspectDetailsAsync(queue[0].Url, ct);
            Assert.False(string.IsNullOrWhiteSpace(details.Author));
            var option = Assert.Single(details.Options);
            var dest = Path.Combine(dir.FullName, "post.mp4");
            await video.SaveWithDetailsAsync(details, option, dest, details.Captions.First(), cancellationToken: ct);
            Assert.Contains(" --> ", await File.ReadAllTextAsync(Path.ChangeExtension(dest, ".srt"), ct));
            Assert.Equal(["audio", "video"], await StreamTypesAsync(dest, ct));
            if (option.EstimatedBytes is long size) Assert.Equal(size, new FileInfo(dest).Length);
            await CheckAudioAsync(new AudioDownloader(), queue[0].Url, dir.FullName, ct);
        }
        finally { dir.Delete(true); }
    }

    private static async Task CheckAudioAsync(AudioDownloader audio, string page, string directory, CancellationToken ct)
    {
        var details = await audio.InspectAsync(page, ct);
        foreach (var format in new[] { "m4a", "mp3" })
        {
            var settings = new DownloadSettings(MediaKind.Audio, format, "128 kb/s", null, null, false);
            var choice = Assert.IsType<DownloadOption>(settings.Match(details, isBatch: true));
            Assert.True(choice.RequiresProcessing);
            Assert.Equal("128 kb/s", choice.Quality);
            Assert.True(choice.EstimateBytes(details.Duration) > 0);
            var path = Path.Combine(directory, "post." + format);
            await audio.SaveWithDetailsAsync(details, choice, path, cancellationToken: ct);
            Assert.Equal(["audio"], await StreamTypesAsync(path, ct));
        }
    }

    private static async Task<string[]> StreamTypesAsync(string path, CancellationToken ct)
    {
        var ffprobe = Path.Combine(Path.GetDirectoryName(MediaProcessor.Locate(null))!, "ffprobe.exe");
        var start = new ProcessStartInfo(ffprobe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=codec_type:stream_disposition=attached_pic", "-of", "json", path })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var result = await JsonDocument.ParseAsync(process.StandardOutput.BaseStream, cancellationToken: ct);
        await process.WaitForExitAsync(ct);
        Assert.Equal(0, process.ExitCode);
        return result.RootElement.GetProperty("streams").EnumerateArray()
            .Where(s => s.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 0)
            .Select(s => s.GetProperty("codec_type").GetString()!).Order().ToArray();
    }

    private static HttpResponseMessage Html(string url = Media, bool allow = true)
    {
        var post = new { id = Id, desc = "Preview title", author = new { nickname = "Author" },
            videoControl = new { allowDownload = allow }, video = new { width = 64, height = 96, duration = 2,
                downloadAddr = url, playAddr = Media, subtitleInfos = new[] { new { Format = "webvtt", Source = "ASR",
                    LanguageCodeName = "en-US", Url = Caption } } } };
        var data = JsonSerializer.Serialize(new { __DEFAULT_SCOPE__ = new Dictionary<string, object> {
            ["webapp.video-detail"] = new { statusCode = 0, itemInfo = new { itemStruct = post } } } });
        return new(HttpStatusCode.OK) { Content = new StringContent(
            $"<script type='application/json' id='__UNIVERSAL_DATA_FOR_REHYDRATION__'>{data}</script>") };
    }

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(location) } };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private sealed class TikTokLiveFactAttribute : FactAttribute
    {
        public TikTokLiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("STREAMNEST_TIKTOK_LIVE_TESTS") != "1")
                Skip = "Set STREAMNEST_TIKTOK_LIVE_TESTS=1 to test the public @tiktok post.";
        }
    }
}
