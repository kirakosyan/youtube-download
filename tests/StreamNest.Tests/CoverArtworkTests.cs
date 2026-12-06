using System.Net;
using StreamNest.Core;
using Xunit;

namespace StreamNest.Tests;

public class CoverArtworkTests
{
    private static readonly Uri MaxRes = new("https://i.ytimg.com/maxresdefault.jpg");
    private static readonly Uri Standard = new("https://i.ytimg.com/hqdefault.jpg");
    private static readonly MediaDetails Details = new("Title", "Channel", []) { Cover = MaxRes, AlternateCovers = [Standard] };

    [Theory]
    [InlineData("404")]
    [InlineData("network")]
    [InlineData("timeout")]
    public async Task UsesNextThumbnailWhenFirstOneFails(string failure)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var requested = new List<Uri?>();
            using var http = new HttpClient(new Handler(request =>
            {
                requested.Add(request.RequestUri);
                if (request.RequestUri == Standard)
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
                return failure switch
                {
                    "network" => throw new HttpRequestException("Disconnected"),
                    "timeout" => throw new TaskCanceledException("Timeout"),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound)
                };
            }));
            var result = await MediaDownloader.FetchArtworkAsync(http, Details, dir.FullName, default);
            Assert.Equal([MaxRes, Standard], requested);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(result!));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task UnavailableArtworkIsOptionalAndCallerCancellationPropagates()
    {
        using var http = new HttpClient(new Handler(_ => throw new HttpRequestException("Offline")));
        Assert.Null(await MediaDownloader.FetchArtworkAsync(http, Details, Path.GetTempPath(), default));
        using var cts = new CancellationTokenSource();
        using var cancelled = new HttpClient(new Handler(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MediaDownloader.FetchArtworkAsync(cancelled, Details, Path.GetTempPath(), cts.Token));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
