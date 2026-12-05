using System.Net;
using StreamNest.Core;
using Xunit;

namespace StreamNest.Tests;

public sealed class PublicVideoMetadataTests
{
    private const string VideoId = "56CAfze5K6k";

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "Embedding disabled")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "invalid JSON")]
    public async Task FallsBackWhenEmbedMetadataIsUnavailable(HttpStatusCode status, string body)
    {
        using var http = new HttpClient(new EmbedResponse(status, body));
        using var cancellation = new CancellationTokenSource();
        var expected = new PublicVideoMetadata("Video title", "Channel");
        var result = await PublicVideoMetadata.GetAsync(http, VideoId, (id, token) =>
        {
            Assert.Equal(VideoId, id);
            Assert.Equal(cancellation.Token, token);
            return Task.FromResult(expected);
        }, cancellation.Token);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task UsesAvailableEmbedMetadataWithoutASecondLookup()
    {
        using var http = new HttpClient(new EmbedResponse(HttpStatusCode.OK, """{"title":"Video title","author_name":"Channel"}"""));
        var result = await PublicVideoMetadata.GetAsync(http, VideoId,
            (_, _) => throw new InvalidOperationException("Unexpected fallback."), CancellationToken.None);
        Assert.Equal(new PublicVideoMetadata("Video title", "Channel"), result);
    }

    [Fact]
    public async Task CancellationDoesNotStartAnotherLookup()
    {
        using var http = new HttpClient(new EmbedResponse(HttpStatusCode.Unauthorized, ""));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PublicVideoMetadata.GetAsync(http, VideoId,
            (_, _) => throw new InvalidOperationException("Unexpected fallback."), cancellation.Token));
    }

    private sealed class EmbedResponse(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
}
