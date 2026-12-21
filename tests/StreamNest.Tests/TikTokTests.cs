using System.Net;
using System.Text.Json;
using StreamNest.App.Services;
using StreamNest.Audio;
using StreamNest.Core;
using StreamNest.Video;
using Xunit;
using static StreamNest.Tests.MediaProbe;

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
        var requests = new List<Uri>();
        using var http = new HttpClient(new Handler(request =>
        {
            requests.Add(request.RequestUri!);
            return request.RequestUri!.Host == "vm.tiktok.com" ? Redirect(target + "?share=1") : Html();
        }));
        var provider = new TikTokClient(http);
        var items = new List<DownloadLink>();
        await foreach (var item in new DownloadLinks { TikTok = provider }.ExpandAsync(
            "https://vm.tiktok.com/Z123/ " + Page + " " + Page + "?from=web", includeVideoPlaylists: true))
            items.Add(item);
        var single = Assert.Single(items);
        Assert.Equal(target, single.Url);
        Assert.Equal("Preview title", single.Title);
        Assert.Equal(TimeSpan.FromSeconds(2), single.Duration);
        await new AudioDownloader { TikTok = provider }.InspectDetailsAsync(single.Url);
        Assert.Equal([new Uri("https://vm.tiktok.com/Z123/"), new Uri(target)], requests);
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

    [Fact]
    public async Task PostRedirectKeepsRoutingQueryAndRefreshesExpiredData()
    {
        var clock = new TestClock();
        var requests = new List<string>();
        var handleless = Page.Replace("@tiktok", "@");
        using var http = new HttpClient(new Handler(request =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri);
            return request.RequestUri.AbsoluteUri == handleless ? Redirect(Page + "?lang=en") : Html();
        }));
        var provider = new TikTokClient(http, clock);
        var entry = await provider.ReadLinkAsync(TikTokLink.Parse(handleless)!, default);
        Assert.Equal(Page, entry.Url);
        await provider.InspectAsync(TikTokLink.Parse(Page)!, MediaKind.Audio, true, default);
        clock.Timestamp += 121 * clock.TimestampFrequency;
        await provider.InspectAsync(TikTokLink.Parse(Page)!, MediaKind.Audio, true, default);
        Assert.Equal([handleless, Page + "?lang=en", Page], requests);
    }

    [Theory]
    [InlineData("https://example.org/@tiktok/video/" + Id, 1)]
    [InlineData("http://www.tiktok.com/@tiktok/video/" + Id, 1)]
    [InlineData("https://www.tiktok.com/@tiktok/video/123", 1)]
    [InlineData(Page, 6)]
    public async Task PostRedirectRejectsUnexpectedDestinationsAndLoops(string location, int expectedRequests)
    {
        int requests = 0;
        using var http = new HttpClient(new Handler(_ => { requests++; return Redirect(location); }));
        await Assert.ThrowsAsync<IOException>(() => new AudioDownloader { TikTok = new(http) }.InspectAsync(Page));
        Assert.Equal(expectedRequests, requests);
    }

    [Fact]
    public async Task ChunkedPageIsSizeLimited()
    {
        using var http = new HttpClient(new Handler(_ =>
        {
            var content = new ByteArrayContent(new byte[4 * 1024 * 1024 + 1]);
            content.Headers.ContentLength = null;
            return new(HttpStatusCode.OK) { Content = content };
        }));
        var error = await Assert.ThrowsAsync<IOException>(() => new AudioDownloader { TikTok = new(http) }.InspectAsync(Page));
        Assert.Contains("size limit", error.Message);
    }

    [Theory]
    [InlineData("City #walk at night #Oslo #夜景", "City #walk at night")]
    [InlineData("#Oslo #夜景", "TikTok " + Id)]
    [InlineData("Learning C#", "Learning C#")]
    public async Task SuggestedFilenameOmitsOnlyTrailingHashtags(string caption, string expected)
    {
        using var http = new HttpClient(new Handler(_ => Html(title: caption)));
        var details = await new AudioDownloader { TikTok = new(http) }.InspectDetailsAsync(Page);
        Assert.Equal(caption, details.Title);
        Assert.Equal(expected, details.SuggestedFileNameStem);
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
            Assert.Equal("MP4", option.Quality);
            Assert.Same(option, new DownloadSettings(MediaKind.Video, "mp4", "720p", null, null, false).Match(details, true));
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

    [Fact]
    public async Task AFailedPlaylistIsReportedWithoutLosingTheOtherLinks()
    {
        const string playlist = "https://www.youtube.com/playlist?list=UUJZ74cLXJDdVkAdWfSUdYTw";
        const string other = "https://www.tiktok.com/t/Z12345/";
        using var refused = new HttpClient(new Handler(_ => new(HttpStatusCode.NotFound)));
        using var http = new HttpClient(new Handler(request => request.RequestUri!.AbsolutePath.StartsWith("/t/", StringComparison.Ordinal)
            ? new(HttpStatusCode.NotFound) : Html()));
        var links = new DownloadLinks { TikTok = new(http), YouTube = new(refused) };
        var input = $"{Page} {playlist} {other}";

        var failures = new List<PlaylistFailure>();
        var items = new List<string>();
        await foreach (var item in links.ExpandAsync(input, false, failures.Add, default))
            items.Add(item.Url);
        Assert.Equal([Page, other], items);
        var failure = Assert.Single(failures);
        Assert.Equal((playlist, 0), (failure.Link, failure.Added));
        Assert.IsType<HttpRequestException>(failure.Error);

        // Library callers have no report to read, and a lone playlist has nothing left to continue with.
        await Assert.ThrowsAsync<HttpRequestException>(() => Drain(links.ExpandAsync(input)));
        await Assert.ThrowsAsync<HttpRequestException>(() => Drain(links.ExpandAsync(playlist, false, _ => Assert.Fail(), default)));
        using var cancelled = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in links.ExpandAsync(input, false, _ => Assert.Fail(), cancelled.Token)) cancelled.Cancel();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APlaylistThatFailsPartwayKeepsItsFirstPage(bool mixed)
    {
        const string playlist = "https://www.youtube.com/playlist?list=UUJZ74cLXJDdVkAdWfSUdYTw";
        const string video = "dQw4w9WgXcQ";
        var pages = 0;
        using var youTube = new HttpClient(new Handler(_ => ++pages > 1 ? new(HttpStatusCode.ServiceUnavailable) : FirstPage()));
        using var http = new HttpClient(new Handler(_ => Html()));
        var links = new DownloadLinks { TikTok = new(http), YouTube = new(youTube) };
        var input = mixed ? $"{playlist} {Page}" : playlist;

        var failures = new List<PlaylistFailure>();
        var items = new List<DownloadLink>();
        await foreach (var item in links.ExpandAsync(input, false, failures.Add, default)) items.Add(item);
        Assert.Equal(mixed ? 2 : 1, items.Count);
        Assert.Contains(video, items[0].Url);
        Assert.Equal("First video", items[0].Title);
        if (mixed) Assert.Equal(Page, items[1].Url);
        var failure = Assert.Single(failures);
        Assert.Equal((playlist, 1), (failure.Link, failure.Added));
        Assert.IsType<HttpRequestException>(failure.Error);

        // Library callers still see the failure, and a cancelled inspection reports nothing.
        pages = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => Drain(links.ExpandAsync(input)));
        pages = 0;
        using var cancelled = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in links.ExpandAsync(input, false, _ => Assert.Fail(), cancelled.Token)) cancelled.Cancel();
        });

        static HttpResponseMessage FirstPage() => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { contents = new { twoColumnWatchNextResults = new { playlist = new { playlist = new {
                title = "Playlist", contents = new[] { new { playlistPanelVideoRenderer = new {
                    videoId = video, title = new { simpleText = "First video" }, lengthText = new { simpleText = "1:00" },
                    longBylineText = new { runs = new[] { new { text = "Author", navigationEndpoint = new { browseEndpoint = new {
                        browseId = "UCJZ74cLXJDdVkAdWfSUdYTw" } } } } },
                    navigationEndpoint = new { watchEndpoint = new { videoId = video, index = 0 } },
                    thumbnail = new { thumbnails = Array.Empty<object>() } } } } } } } } }))
        };
    }

    private static async Task Drain(IAsyncEnumerable<DownloadLink> entries) { await foreach (var _ in entries) { } }

    [TikTokLiveFact]
    public async Task PublicVmShareLinkResolvesToItsPost()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string share = "https://vm.tiktok.com/ZNRx2SoTa/";
        var entries = new List<DownloadLink>();
        await foreach (var link in new DownloadLinks().ExpandAsync(share, timeout.Token)) entries.Add(link);
        var entry = Assert.Single(entries);
        Assert.Equal("7619093420929207574", TikTokLink.Parse(entry.Url)?.VideoId);
        var post = await new AudioDownloader().InspectDetailsAsync(entry.Url, timeout.Token);
        Assert.False(string.IsNullOrWhiteSpace(post.Author));
        Assert.True(post.Duration > TimeSpan.Zero);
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
            if (format == "m4a")
            {
                Assert.Equal("M4A", Assert.Single(details.Options, o => o.Extension == format).Quality);
                Assert.Null(choice.EstimateBytes(details.Duration));
                var (choices, selected) = DownloadSettings.QualityChoices([choice], MediaKind.Audio, format, "128 kb/s", true);
                Assert.Equal(["M4A"], choices);
                Assert.Equal("M4A", selected);
            }
            else
            {
                Assert.Equal("128 kb/s", choice.Quality);
                Assert.True(choice.EstimateBytes(details.Duration) > 0);
            }
            var path = Path.Combine(directory, "post." + format);
            await audio.SaveWithDetailsAsync(details, choice, path, cancellationToken: ct);
            Assert.Equal(["audio"], await StreamTypesAsync(path, ct));
            if (format == "m4a")
                Assert.Equal(await AudioHashAsync(Path.Combine(directory, "post.mp4"), ct), await AudioHashAsync(path, ct));
        }
    }

    private sealed class TestClock : TimeProvider
    {
        public long Timestamp { get; set; }
        public override long GetTimestamp() => Timestamp;
    }

    private static HttpResponseMessage Html(string url = Media, bool allow = true, string title = "Preview title")
    {
        var post = new { id = Id, desc = title, author = new { nickname = "Author" },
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
