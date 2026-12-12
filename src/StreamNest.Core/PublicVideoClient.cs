using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamNest.Core;

internal sealed record MediaAsset(Uri Url, Uri Page, PublicVideoClient Client);

internal abstract partial class PublicVideoClient(HttpClient http, string[] mediaDomains)
{
    protected HttpClient Http => http;

    protected static HttpClient CreateHttpClient(string userAgent, bool useCookies)
    {
        var client = new HttpClient(new HttpClientHandler
        {
            UseCookies = useCookies, AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return client;
    }

    protected static async Task<string> ReadPageAsync(HttpContent content, CancellationToken ct)
    {
        const int MaximumPageBytes = 4 * 1024 * 1024;
        if (content.Headers.ContentLength > MaximumPageBytes) throw new IOException("Page exceeds the size limit.");
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[32768];
        int count;
        while ((count = await NetworkRead.ReadAsync(input, buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > MaximumPageBytes) throw new IOException("Page exceeds the size limit.");
            output.Write(buffer, 0, count);
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    protected async Task<IReadOnlyList<DownloadOption>> GetOptionsAsync(MediaAsset media, MediaKind kind, bool canProcess, CancellationToken ct)
    {
        if (kind == MediaKind.Video)
            return [new(kind, "mp4", "MP4", media, await ReadSizeAsync(media, ct).ConfigureAwait(false))];
        if (!canProcess) return [];
        var options = new List<DownloadOption> { new(kind, "m4a", "M4A", media, null) };
        foreach (var rate in new[] { 192, 128, 96 })
            options.Add(new(kind, "mp3", $"{rate} kb/s", media, null, rate));
        return options;
    }

    protected static string FileNameStem(string title, string fallback) =>
        TrailingHashtags().Replace(title, "").TrimEnd() is { Length: > 0 } stem ? stem : fallback;

    private async Task<long?> ReadSizeAsync(MediaAsset asset, CancellationToken ct)
    {
        // Probe the same URL that will be saved. Playback metadata can describe a different rendition.
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await OpenAssetAsync(asset, HttpMethod.Head, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode && response.Content.Headers.ContentLength is > 0
                ? response.Content.Headers.ContentLength : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        { return null; }
    }

    public async Task<HttpResponseMessage> OpenAssetAsync(MediaAsset asset, HttpMethod method, CancellationToken ct)
    {
        var uri = asset.Url;
        for (var i = 0; i <= 5 && IsAssetUri(uri); i++)
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Referrer = asset.Page;
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (Redirect(response, uri) is not { } next) return response;
            response.Dispose();
            uri = next;
        }
        throw new IOException("Unexpected media redirect.");
    }

    public async Task CopyVideoAsync(MediaAsset asset, Stream output, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await OpenAssetAsync(asset, HttpMethod.Get, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var size = response.Content.Headers.ContentLength;
        if (response.StatusCode == HttpStatusCode.PartialContent &&
            !(response.Content.Headers.ContentRange is { From: 0, Length: long total } && size == total))
            throw new IOException("Server returned only part of the video.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[81920];
        // A login or error page can also arrive with HTTP 200.
        await NetworkRead.HeaderAsync(stream, buffer.AsMemory(0, 8), ct).ConfigureAwait(false);
        if (!buffer.AsSpan(4, 4).SequenceEqual("ftyp"u8)) throw new IOException("Server did not return an MP4.");
        await output.WriteAsync(buffer.AsMemory(0, 8), ct).ConfigureAwait(false);
        long written = 8;
        int count;
        while ((count = await NetworkRead.ReadAsync(stream, buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            written += count;
            progress?.Report(size > 0 ? Math.Min(1, (double)written / size.Value) : 0);
        }
        if (size.HasValue && written != size) throw new IOException("The transfer was incomplete.");
        progress?.Report(1);
    }

    protected static Uri? Redirect(HttpResponseMessage response, Uri current) =>
        (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location
            ? new Uri(current, location) : null;

    private bool IsAssetUri(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && mediaDomains.Any(domain => uri.Host == domain || uri.Host.EndsWith("." + domain, StringComparison.Ordinal));

    protected MediaAsset? Asset(JsonElement element, string key, Uri page) =>
        Uri.TryCreate(Text(element, key), UriKind.Absolute, out var uri) && IsAssetUri(uri) ? new(uri, page, this) : null;

    protected static string? Text(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [GeneratedRegex(@"(?:(?:^|\s+)#[\p{L}\p{M}\p{N}_]+)+\z", RegexOptions.NonBacktracking)]
    private static partial Regex TrailingHashtags();
}
