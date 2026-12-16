using System.Net;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace StreamNest.Core;

internal sealed class YouTubeManifestReader(HttpMessageInvoker transport, Func<TimeSpan, CancellationToken, Task> delay)
{
    // Share connections. Each YoutubeClient manages its own cookies and cached visitor data.
    public static YouTubeManifestReader Shared { get; } = new(
        new HttpMessageInvoker(new HttpClientHandler { UseCookies = false }), Task.Delay);

    public async Task<StreamManifest> ReadAsync(string id, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await ReadOnceAsync(id, ct).ConfigureAwait(false); }
            catch (HttpRequestException ex) when (!ct.IsCancellationRequested && RetryDelay(ex.StatusCode, attempt) is { } wait)
            {
                await delay(wait, ct).ConfigureAwait(false);
            }
        }
    }

    private static TimeSpan? RetryDelay(HttpStatusCode? status, int attempt) => (attempt, status) switch
    {
        (1, null or HttpStatusCode.Forbidden or >= HttpStatusCode.InternalServerError) => TimeSpan.FromMilliseconds(400),
        (2, HttpStatusCode.Forbidden) => TimeSpan.FromMilliseconds(1600),
        _ => null
    };

    private async Task<StreamManifest> ReadOnceAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var http = new HttpClient(new AttemptHandler(transport));
        using var client = new YoutubeClient(http);
        return await client.Videos.Streams.GetManifestAsync(id, ct).ConfigureAwait(false);
    }

    private sealed class AttemptHandler(HttpMessageInvoker transport) : HttpMessageHandler
    {
        // YoutubeExplode 6.6.4 retries a failed manifest five times with the same visitor data.
        // Let it handle the original response, but stop further requests on a refused attempt.
        private volatile bool forbidden;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (forbidden)
                throw new HttpRequestException("YouTube refused access to the stream manifest (HTTP 403).", null, HttpStatusCode.Forbidden);

            var response = await transport.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden) forbidden = true;
            return response;
        }
    }
}
