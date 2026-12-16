using System.Net;
using StreamNest.Audio;
using StreamNest.Core;
using Xunit;

namespace StreamNest.Tests;

public sealed class YouTubeManifestTests
{
    private const string VideoId = "0KNKxqulKuE";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReturnsTheFirstAccessibleAudioStreamWithFreshUrls(int refusals)
    {
        var server = new ManifestServer(refusals);
        using var transport = new HttpMessageInvoker(server);
        var delays = new List<TimeSpan>();
        var reader = new YouTubeManifestReader(transport, (duration, _) =>
        {
            delays.Add(duration);
            return Task.CompletedTask;
        });

        var manifest = await reader.ReadAsync(VideoId, default);

        var attempts = refusals + 1;
        var stream = Assert.Single(manifest.GetAudioOnlyStreams());
        Assert.Equal($"https://media.googlevideo.com/videoplayback?attempt={attempts}", stream.Url);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(1600) }.Take(refusals), delays);
        Assert.Equal((attempts, attempts, attempts), (server.Visitors, server.Players, server.Probes));
    }

    [Fact]
    public async Task PersistentRefusalStopsAfterThreeManifestsAndPreservesForbiddenStatus()
    {
        var server = new ManifestServer(int.MaxValue);
        using var transport = new HttpMessageInvoker(server);
        var reader = new YouTubeManifestReader(transport, (_, _) => Task.CompletedTask);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(VideoId, default));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal((3, 3, 3), (server.Visitors, server.Players, server.Probes));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CancellationDuringBackoffPreventsAnotherLookup(int cancelOnDelay)
    {
        var server = new ManifestServer(int.MaxValue);
        using var transport = new HttpMessageInvoker(server);
        using var cancellation = new CancellationTokenSource();
        var delays = 0;
        var reader = new YouTubeManifestReader(transport, (_, ct) =>
        {
            Assert.Equal(cancellation.Token, ct);
            if (++delays < cancelOnDelay) return Task.CompletedTask;
            var delay = Task.Delay(Timeout.Infinite, ct);
            cancellation.Cancel();
            return delay;
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAsync(VideoId, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Equal((cancelOnDelay, cancelOnDelay, cancelOnDelay), (server.Visitors, server.Players, server.Probes));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 1)]
    [InlineData(HttpStatusCode.BadGateway, 2)]
    public async Task OtherFailuresKeepTheirOriginalRetryLimits(HttpStatusCode status, int attempts)
    {
        var server = new ManifestServer(int.MaxValue, status);
        using var transport = new HttpMessageInvoker(server);
        var reader = new YouTubeManifestReader(transport, (_, _) => Task.CompletedTask);

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => reader.ReadAsync(VideoId, default));

        Assert.Equal(status, error.StatusCode);
        Assert.Equal(attempts, server.Visitors);
    }

    [Fact]
    public async Task MalformedLinkIsAnArgumentError()
    {
        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            new AudioDownloader().InspectDetailsAsync("https://www.youtube.com/watch?v=bad"));
        Assert.Equal("link", error.ParamName);
    }

    // Exercise YoutubeExplode's own retry loop with a single audio stream per player response.
    private sealed class ManifestServer(int refusals, HttpStatusCode failure = HttpStatusCode.Forbidden) : HttpMessageHandler
    {
        public int Visitors { get; private set; }
        public int Players { get; private set; }
        public int Probes { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            static Task<HttpResponseMessage> Ok(string body) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

            switch (request.RequestUri!.AbsolutePath)
            {
                case "/sw.js_data":
                    Visitors++;
                    return Ok($$"""[[0,0,[[[0,0,0,0,0,0,0,0,0,0,0,0,0,"visitor-{{Visitors}}"]]]]]""");
                case "/youtubei/v1/player":
                    Players++;
                    return Ok($$"""
                        {
                          "playabilityStatus": { "status": "OK" }, "videoDetails": {},
                          "streamingData": { "adaptiveFormats": [{
                            "itag": 140, "bitrate": 128000, "contentLength": "1000",
                            "mimeType": "audio/mp4; codecs=\"mp4a.40.2\"",
                            "url": "https://media.googlevideo.com/videoplayback?attempt={{Visitors}}"
                          }] }
                        }
                        """);
                case "/videoplayback":
                    Probes++;
                    var status = Visitors <= refusals ? failure : HttpStatusCode.OK;
                    return Task.FromResult(new HttpResponseMessage(status));
                default:
                    throw new InvalidOperationException($"Unexpected request to {request.RequestUri.AbsolutePath}");
            }
        }
    }
}
