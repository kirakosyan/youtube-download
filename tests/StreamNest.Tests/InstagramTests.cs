using System.Net;
using System.Text.Json;
using StreamNest.App.Services;
using StreamNest.Audio;
using StreamNest.Core;
using StreamNest.Video;
using Xunit;
using static StreamNest.Tests.MediaProbe;

namespace StreamNest.Tests;

public sealed class InstagramTests
{
    private const string Code = "DfF3eqGSKKc";
    private const string Page = "https://www.instagram.com/reel/" + Code + "/";
    private const string Embed = Page + "embed/";
    private const string Media = "https://scontent.cdninstagram.com/clip.mp4?x=1&y=2";
    private const string Title = "More \"power\" 🔋\n#space";

    [Theory]
    [InlineData(Page + "?igsh=tracking#watch", Page)]
    [InlineData("instagram.com/nasajohnson/reel/" + Code, Page)]
    [InlineData("https://www.instagram.com/reels/" + Code, Page)]
    [InlineData("https://www.instagram.com/share/reel/ABC123/?igsh=x", "https://www.instagram.com/share/reel/ABC123/")]
    [InlineData("https://instagram.com/share/ABC123/?igsh=x", "https://www.instagram.com/share/ABC123/")]
    [InlineData("https://instagram.com/share/p/ABC123/?igsh=x", "https://www.instagram.com/share/p/ABC123/")]
    [InlineData("https://instagram.com/reels/audio/123/", null)]
    [InlineData("https://www.instagram.com/p/" + Code, Page)]
    [InlineData("https://www.instagram.com/nasajohnson/p/" + Code, Page)]
    [InlineData("https://www.instagram.com/nasajohnson/", null)]
    [InlineData("https://instagram.com.evil.test/reel/" + Code, null)]
    [InlineData("https://user@instagram.com/reel/" + Code, null)]
    [InlineData("https://instagram.com:8443/reel/" + Code, null)]
    [InlineData("https://instagram.com/reel/ab%2Fcd/", null)]
    [InlineData("ftp://instagram.com/reel/" + Code, null)]
    public void AcceptsOnlyReelAndReelShareLinks(string link, string? expected) =>
        Assert.Equal(expected, InstagramLink.Parse(link)?.Page.AbsoluteUri);

    [Fact]
    public async Task BatchPreviewAndStreamCopyUseTheRequestedSignedOutReel()
    {
        var requests = new List<(string Method, string Url)>();
        byte[] bytes = [0, 0, 0, 16, .. "ftypisom"u8.ToArray(), 0, 0, 0, 0];
        using var http = new HttpClient(new Handler(r =>
        {
            requests.Add((r.Method.Method, r.RequestUri!.AbsoluteUri));
            Assert.False(r.Headers.Contains("Cookie"));
            Assert.Null(r.Headers.Authorization);
            if (r.RequestUri.AbsolutePath.StartsWith("/share/"))
                return new(HttpStatusCode.Found) { Headers = { Location = new Uri(Page + "?igsh=xyz") } };
            if (r.RequestUri.AbsoluteUri == Embed) return Html();
            Assert.Equal(Media, r.RequestUri.AbsoluteUri);
            Assert.Equal(Embed, r.Headers.Referrer?.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }));
        var provider = new InstagramClient(http);
        var queue = new List<DownloadLink>();
        var share = "https://www.instagram.com/share/reel/ABCD/";
        await foreach (var item in new DownloadLinks { Instagram = provider }.ExpandAsync(share + " " + Page)) queue.Add(item);
        var entry = Assert.Single(queue);
        Assert.Equal(Page, entry.Url);
        Assert.Equal("More \"power\" 🔋", entry.Title);
        Assert.Equal(TimeSpan.FromSeconds(2.75), entry.Duration);
        var video = new VideoDownloader { Instagram = provider };
        var details = await video.InspectDetailsAsync(entry.Url);
        Assert.Equal("NASA", details.Author);
        Assert.Equal("More \"power\" 🔋", details.SuggestedFileNameStem);
        var option = Assert.Single(details.Options);
        Assert.Equal(bytes.Length, option.EstimatedBytes);
        using var output = new MemoryStream();
        await video.CopyToAsync(option, output);
        Assert.True(output.CanWrite);
        Assert.Equal(bytes, output.ToArray());
        Assert.Equal([("GET", share), ("GET", Embed), ("HEAD", Media), ("GET", Media)], requests);
        var audio = await provider.InspectAsync(InstagramLink.Parse(Page)!, MediaKind.Audio, true, default);
        Assert.Equal(["M4A", "192 kb/s", "128 kb/s", "96 kb/s"], audio.Options.Select(x => x.Quality));
        Assert.Empty((await provider.InspectAsync(InstagramLink.Parse(Page)!, MediaKind.Audio, false, default)).Options);
        Assert.Same(option, new DownloadSettings(MediaKind.Video, "mp4", "720p", null, null, false).Match(details, true));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("private")]
    [InlineData("blocked")]
    [InlineData("other-code")]
    [InlineData("other-media")]
    [InlineData("photo")]
    public async Task RejectsUnavailableOrUnrelatedContent(string scenario)
    {
        using var http = new HttpClient(new Handler(_ => scenario switch
        {
            "login" => new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://www.instagram.com/accounts/login/") } },
            _ => Html(scenario)
        }));
        await Assert.ThrowsAsync<IOException>(() => new VideoDownloader { Instagram = new(http) }.InspectAsync("https://instagram.com/p/" + Code));
    }

    [Theory]
    [InlineData("\r\n  A short title #science #space\r\n0:00 Intro\n0:01 Demo", "A short title")]
    [InlineData("#science #space\n0:00 Intro\n0:01 Demo", "Instagram " + Code)]
    public async Task DisplayTitleIsSeparateFromChapterText(string caption, string expected)
    {
        using var http = new HttpClient(new Handler(_ => Html("no-media", caption)));
        var details = await new VideoDownloader { Instagram = new(http) }.InspectDetailsAsync(Page);
        Assert.Equal(expected, details.Title);
        Assert.Equal(expected, details.SuggestedFileNameStem);
        Assert.Equal(["Intro", "Demo"], details.Chapters.Select(c => c.Title));
    }

    [Fact]
    public async Task TitleLimitPreservesWholeCharacters()
    {
        var expected = new string('x', 99) + "👩‍🚀";
        using var http = new HttpClient(new Handler(_ => Html("no-media", expected + " more")));
        var details = await new VideoDownloader { Instagram = new(http) }.InspectDetailsAsync(Page);
        Assert.Equal(expected, details.Title);
    }

    [Theory]
    [InlineData("{\"contextJSON\":\"unterminated")]
    [InlineData("{\"contextJSON\":\"{broken\"}")]
    public async Task MalformedPlayerDataReportsAnIoError(string html)
    {
        using var http = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(html) }));
        var error = await Assert.ThrowsAsync<IOException>(() => new VideoDownloader { Instagram = new(http) }.InspectAsync(Page));
        Assert.IsAssignableFrom<JsonException>(error.InnerException);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 25)]
    [InlineData(HttpStatusCode.TooManyRequests, 1)]
    public async Task LimitedMetadataRequestsPreserveEveryBatchRow(HttpStatusCode status, int expectedRequests)
    {
        var requests = 0;
        using var http = new HttpClient(new Handler(_ => { requests++; return new(status); }));
        var urls = Enumerable.Range(0, 30).Select(i => $"https://www.instagram.com/reel/code{i}/").ToArray();
        var rows = new List<DownloadLink>();
        await foreach (var row in new DownloadLinks { Instagram = new(http) }.ExpandAsync(string.Join(' ', urls)))
            rows.Add(row);
        Assert.Equal(urls, rows.Select(row => row.Url));
        Assert.Equal(expectedRequests, requests);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("no-media")]
    [InlineData("wrong-cdn")]
    public async Task MissingDisallowedOrForeignMediaOffersNoFormat(string scenario)
    {
        using var http = new HttpClient(new Handler(r => { Assert.Equal(Embed, r.RequestUri?.AbsoluteUri); return Html(scenario); }));
        var provider = new InstagramClient(http);
        foreach (var kind in new[] { MediaKind.Audio, MediaKind.Video })
            Assert.Empty((await provider.InspectAsync(InstagramLink.Parse(Page)!, kind, true, default)).Options);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RateLimitOnShareOrEmbedStopsBothKindsOfAutomaticRequest(bool onEmbed)
    {
        var requests = new List<string>();
        var retrying = false;
        using var http = new HttpClient(new Handler(r =>
        {
            var url = r.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (url.Contains("/share/") && (retrying || onEmbed))
                return new(HttpStatusCode.Found) { Headers = { Location = new Uri(Page) } };
            return retrying ? Html("no-media") : new(HttpStatusCode.TooManyRequests);
        }));
        var shares = Enumerable.Range(0, 40).Select(i => $"https://www.instagram.com/share/reel/s{i}/").ToArray();
        var inputs = shares.Append("https://www.instagram.com/reel/other/").ToArray();
        var provider = new InstagramClient(http);
        var rows = new List<DownloadLink>();
        await foreach (var row in new DownloadLinks { Instagram = provider }.ExpandAsync(string.Join(' ', inputs)))
            rows.Add(row);
        Assert.Equal(onEmbed ? [shares[0], Embed] : new[] { shares[0] }, requests);
        Assert.Equal(inputs.Skip(1).Prepend(onEmbed ? Page : shares[0]), rows.Select(row => row.Url));
        Assert.All(rows, row => Assert.True(row.IsRateLimited));
        retrying = true;
        var post = await new VideoDownloader { Instagram = provider }.InspectDetailsAsync(rows[1].Url);
        Assert.Equal("NASA", post.Author);
        Assert.Equal(new[] { shares[1], Embed }, requests.TakeLast(2));
    }

    [InstagramLiveFact]
    public async Task PublicNasaReelDownloadsVideoAndBothAudioFormats()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            const string tikTok = "https://www.tiktok.com/@tiktok/video/7444548569534795054";
            const string youtube = "https://www.youtube.com/watch?v=56CAfze5K6k";
            var queue = new List<DownloadLink>();
            await foreach (var entry in new DownloadLinks().ExpandAsync($"{Page} {tikTok} {youtube} {Page}", ct)) queue.Add(entry);
            Assert.Equal([Page, tikTok, youtube], queue.Select(entry => entry.Url));
            var video = new VideoDownloader();
            var details = await video.InspectDetailsAsync(queue[0].Url, ct);
            Assert.Equal("nasajohnson", details.Author);
            var original = Path.Combine(dir.FullName, "reel.mp4");
            var option = Assert.Single(details.Options);
            await video.SaveWithDetailsAsync(details, option, original, cancellationToken: ct);
            Assert.Equal(["audio", "video"], await StreamTypesAsync(original, ct));
            if (option.EstimatedBytes is long bytes) Assert.Equal(bytes, new FileInfo(original).Length);
            var audio = new AudioDownloader();
            var sound = await audio.InspectAsync(Page, ct);
            foreach (var format in new[] { "m4a", "mp3" })
            {
                var track = sound.Options.First(x => x.Extension == format && (format == "m4a" || x.Quality == "128 kb/s"));
                var path = Path.Combine(dir.FullName, "reel." + format);
                await audio.SaveWithDetailsAsync(sound, track, path, cancellationToken: ct);
                Assert.Equal(["audio"], await StreamTypesAsync(path, ct));
                if (format == "m4a") Assert.Equal(await AudioHashAsync(original, ct), await AudioHashAsync(path, ct));
            }
        }
        finally { dir.Delete(true); }
    }

    private static HttpResponseMessage Html(string scenario = "", string caption = Title)
    {
        var reel = new { shortcode = scenario == "other-media" ? "wrong" : Code, product_type = "clips", is_video = scenario != "photo",
            can_download = scenario != "disabled", video_duration = 2.75, owner = new { username = "NASA", is_private = scenario == "private" },
            video_url = scenario == "wrong-cdn" ? "https://cdninstagram.com.evil.test/clip" : scenario == "no-media" ? null : Media,
            edge_media_to_caption = new { edges = new[] { new { node = new { text = caption } } } } };
        var payload = JsonSerializer.Serialize(new { context = new { shortcode = scenario == "other-code" ? "wrong" : Code,
            copyright_blocked = scenario == "blocked" }, gql_data = new { shortcode_media = reel } });
        return new(HttpStatusCode.OK) { Content = new StringContent("<script>start(" +
            JsonSerializer.Serialize(new { contextJSON = payload }) + ");</script>") };
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }

    private sealed class InstagramLiveFactAttribute : FactAttribute
    {
        public InstagramLiveFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("STREAMNEST_INSTAGRAM_LIVE_TESTS") != "1")
                Skip = "Set STREAMNEST_INSTAGRAM_LIVE_TESTS=1 to download the public NASA Johnson Reel.";
        }
    }
}
