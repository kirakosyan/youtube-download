using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamNest.Core;

internal sealed record TikTokAsset(Uri Url, Uri Page);

internal sealed partial class TikTokClient(HttpClient http, TimeProvider? clock = null)
{
    private const int MaximumPageBytes = 4 * 1024 * 1024;
    private const int MaximumCachedPosts = 32;
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private sealed record Post(TikTokLink Link, JsonElement Data, long FetchedAt);
    private readonly Dictionary<string, Post> recentPosts = new(StringComparer.Ordinal);
    public static TikTokClient Shared { get; } = new(CreateHttpClient());
    private static readonly string[] MediaDomains =
        ["tiktok.com", "tiktokcdn.com", "tiktokcdn-eu.com", "tiktokcdn-us.com", "tiktokv.com", "tiktokv.us", "tiktokv.eu", "tiktokw.us"];

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
            "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        return client;
    }

    public async Task<TikTokLink> ResolveAsync(TikTokLink link, CancellationToken ct)
    {
        for (var i = 0; link.VideoId is null; i++)
        {
            if (i == 5) throw new IOException("Too many TikTok share link redirects.");
            using var response = await http.GetAsync(link.Page, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            link = Redirect(response, link.Page) is { Scheme: "https" } target && TikTokLink.Parse(target.AbsoluteUri) is { } next
                ? next : throw new IOException("The TikTok share link did not lead to a video.");
        }
        return link;
    }

    private async Task<Post> ReadPostAsync(TikTokLink link, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = link.VideoId!;
        lock (recentPosts)
            if (recentPosts.TryGetValue(id, out var cached) && time.GetElapsedTime(cached.FetchedAt) < TimeSpan.FromMinutes(2))
                return cached;

        var uri = link.Page;
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (Redirect(response, uri) is { } target)
            {
                if (target.Scheme != "https" || TikTokLink.Parse(target.AbsoluteUri) is not { } next || next.VideoId != id)
                    throw new IOException("The redirect did not lead to the same TikTok post.");
                link = next;
                uri = target;
                continue;
            }
            response.EnsureSuccessStatusCode();
            var page = await ReadPageAsync(response.Content, ct).ConfigureAwait(false);
            var post = new Post(link, ParsePost(page, id), time.GetTimestamp());
            lock (recentPosts)
            {
                if (recentPosts.Count >= MaximumCachedPosts && !recentPosts.ContainsKey(id))
                    recentPosts.Remove(recentPosts.MinBy(pair => pair.Value.FetchedAt).Key);
                recentPosts[id] = post;
            }
            return post;
        }
        throw new IOException("Too many TikTok post redirects.");
    }

    private static async Task<string> ReadPageAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > MaximumPageBytes) throw new IOException("TikTok page exceeds the size limit.");
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[32768];
        int count;
        while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > MaximumPageBytes) throw new IOException("TikTok page exceeds the size limit.");
            output.Write(buffer, 0, count);
        }
        return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    private static JsonElement ParsePost(string page, string id)
    {
        var opening = DataScript().Match(page);
        var start = opening.Index + opening.Length;
        var end = opening.Success ? page.IndexOf("</script>", start, StringComparison.OrdinalIgnoreCase) : -1;
        if (end < start) throw new IOException("TikTok did not return a public video page.");
        using var document = JsonDocument.Parse(page.AsMemory(start, end - start));
        if (!document.RootElement.TryGetProperty("__DEFAULT_SCOPE__", out var scope) ||
            !scope.TryGetProperty("webapp.video-detail", out var detail) || Number(detail, "statusCode") != 0 ||
            !detail.TryGetProperty("itemInfo", out var info) || !info.TryGetProperty("itemStruct", out var post) ||
            Text(post, "id") != id || Flag(post, "privateItem") || Flag(post, "forFriend") ||
            Flag(post, "secret") || post.TryGetProperty("imagePost", out var photos) && photos.ValueKind == JsonValueKind.Object)
            throw new IOException("The link does not identify a public TikTok video.");
        return post.Clone();
    }

    public async Task<DownloadLink> ReadLinkAsync(TikTokLink link, CancellationToken ct)
    {
        var post = await ReadPostAsync(link, ct).ConfigureAwait(false);
        return new(post.Link.Page.AbsoluteUri, Title(post.Data, post.Link)) { Duration = Duration(post.Data.GetProperty("video")) };
    }

    public async Task<MediaDetails> InspectAsync(TikTokLink link, MediaKind kind, bool canProcess, CancellationToken ct)
    {
        link = await ResolveAsync(link, ct).ConfigureAwait(false);
        var resolved = await ReadPostAsync(link, ct).ConfigureAwait(false);
        link = resolved.Link;
        var post = resolved.Data;
        var video = post.GetProperty("video");
        var author = post.GetProperty("author");
        var duration = Duration(video);
        var options = new List<DownloadOption>();
        var captions = new List<CaptionChoice>();
        if (DownloadAllowed(post) && Asset(video, "downloadAddr", link.Page) is { } media)
        {
            if (kind == MediaKind.Video)
            {
                var size = await ReadSizeAsync(media, ct).ConfigureAwait(false);
                options.Add(new(kind, "mp4", "MP4", media, size));
                if (canProcess) captions.AddRange(ReadCaptions(video, link.Page));
            }
            else if (canProcess)
            {
                options.Add(new(kind, "m4a", "M4A", media, null));
                foreach (var rate in new[] { 192, 128, 96 })
                    options.Add(new(kind, "mp3", $"{rate} kb/s", media, null, rate));
            }
        }
        var title = Title(post, link);
        var stem = TrailingHashtags().Replace(title, "").TrimEnd();
        return new(title, Text(author, "nickname") ?? Text(author, "uniqueId") ?? "", options)
        {
            SuggestedFileNameStem = stem.Length > 0 ? stem : $"TikTok {link.VideoId}",
            Duration = duration, Cover = Asset(video, "cover", link.Page)?.Url,
            Chapters = VideoChapters.FromDescription(Text(post, "desc") ?? "", duration), Captions = captions
        };
    }

    private static bool DownloadAllowed(JsonElement post) =>
        !(post.TryGetProperty("videoControl", out var control) && control.ValueKind == JsonValueKind.Object &&
          control.TryGetProperty("allowDownload", out var allowed) && allowed.ValueKind == JsonValueKind.False);

    private static IEnumerable<CaptionChoice> ReadCaptions(JsonElement video, Uri page)
    {
        if (!video.TryGetProperty("subtitleInfos", out var tracks) || tracks.ValueKind != JsonValueKind.Array) yield break;
        foreach (var track in tracks.EnumerateArray())
        {
            if (Text(track, "Format") == "webvtt" && Text(track, "LanguageCodeName") is { Length: > 0 } code &&
                Asset(track, "Url", page) is { } asset)
                yield return new CaptionChoice(asset, code, Text(track, "Source") == "ASR");
        }
    }

    private static string Title(JsonElement post, TikTokLink link) =>
        Text(post, "desc")?.Trim() is { Length: > 0 } title ? title : $"TikTok {link.VideoId}";

    private static TimeSpan? Duration(JsonElement video)
    {
        var seconds = Number(video, "duration");
        return seconds > 0 ? TimeSpan.FromSeconds(seconds) : null;
    }

    private async Task<long?> ReadSizeAsync(TikTokAsset asset, CancellationToken ct)
    {
        // The page's video.size describes playback, which can differ from the downloadable MP4.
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

    public async Task<HttpResponseMessage> OpenAssetAsync(TikTokAsset asset, HttpMethod method, CancellationToken ct)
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
        throw new IOException("Unexpected TikTok media redirect.");
    }

    public async Task CopyVideoAsync(TikTokAsset asset, Stream output, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await OpenAssetAsync(asset, HttpMethod.Get, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var size = response.Content.Headers.ContentLength;
        if (response.StatusCode == HttpStatusCode.PartialContent &&
            !(response.Content.Headers.ContentRange is { From: 0, Length: long total } && size == total))
            throw new IOException("TikTok returned only part of the video.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[81920];
        // A login or error page can also arrive with HTTP 200.
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 8), ct).ConfigureAwait(false);
        if (!buffer.AsSpan(4, 4).SequenceEqual("ftyp"u8)) throw new IOException("TikTok did not return an MP4.");
        await output.WriteAsync(buffer.AsMemory(0, 8), ct).ConfigureAwait(false);
        long written = 8;
        int count;
        while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            written += count;
            if (size > 0) progress?.Report(Math.Min(1, (double)written / size.Value));
        }
        if (size.HasValue && written != size) throw new IOException("The TikTok transfer was incomplete.");
        progress?.Report(1);
    }

    private static Uri? Redirect(HttpResponseMessage response, Uri current) =>
        (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location
            ? new Uri(current, location) : null;

    private static bool IsAssetUri(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && MediaDomains.Any(domain => uri.Host == domain || uri.Host.EndsWith("." + domain, StringComparison.Ordinal));

    private static TikTokAsset? Asset(JsonElement element, string key, Uri page) =>
        Uri.TryCreate(Text(element, key), UriKind.Absolute, out var uri) && IsAssetUri(uri) ? new(uri, page) : null;

    private static string? Text(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Number(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : 0;

    private static bool Flag(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex("""<script\b[^>]*?\sid\s*=\s*["']__UNIVERSAL_DATA_FOR_REHYDRATION__["'][^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex DataScript();

    [GeneratedRegex(@"(?:(?:^|\s+)#[\p{L}\p{M}\p{N}_]+)+\z", RegexOptions.NonBacktracking)]
    private static partial Regex TrailingHashtags();
}
