using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreamNest.Core;

internal sealed partial class TikTokClient(HttpClient http, TimeProvider? clock = null) : PublicVideoClient(http, MediaDomains)
{
    private sealed record Post(TikTokLink Link, JsonElement Data);
    private readonly RecentPostCache<Post> recentPosts = new(clock);
    private static readonly string[] MediaDomains =
        ["tiktok.com", "tiktokcdn.com", "tiktokcdn-eu.com", "tiktokcdn-us.com", "tiktokv.com", "tiktokv.us", "tiktokv.eu", "tiktokw.us"];
    public static TikTokClient Shared { get; } = new(CreateHttpClient("Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
        "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36", useCookies: true));

    internal void Invalidate(string videoId) => recentPosts.Invalidate(videoId);

    public async Task<TikTokLink> ResolveAsync(TikTokLink link, CancellationToken ct)
    {
        for (var i = 0; link.VideoId is null; i++)
        {
            if (i == 5) throw new IOException("Too many TikTok share link redirects.");
            using var response = await Http.GetAsync(link.Page, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            link = Redirect(response, link.Page) is { Scheme: "https" } target && TikTokLink.Parse(target.AbsoluteUri) is { } next
                ? next : throw new IOException("The TikTok share link did not lead to a video.");
        }
        return link;
    }

    private async Task<Post> ReadPostAsync(TikTokLink link, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var id = link.VideoId!;
        if (recentPosts.Get(id) is { } cached) return cached;

        var uri = link.Page;
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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
            var post = new Post(link, ParsePost(page, id));
            recentPosts.Store(id, post);
            return post;
        }
        throw new IOException("Too many TikTok post redirects.");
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
        var media = DownloadAllowed(post) ? Asset(video, "downloadAddr", link.Page) : null;
        IReadOnlyList<DownloadOption> options = media is null ? [] : await GetOptionsAsync(media, kind, canProcess, ct).ConfigureAwait(false);
        var captions = media is not null && kind == MediaKind.Video && canProcess ? ReadCaptions(video, link.Page).ToArray() : [];
        var title = Title(post, link);
        return new(title, Text(author, "nickname") ?? Text(author, "uniqueId") ?? "", options)
        {
            SuggestedFileNameStem = FileNameStem(title, $"TikTok {link.VideoId}"),
            Duration = duration, Cover = Asset(video, "cover", link.Page)?.Url,
            Chapters = VideoChapters.FromDescription(Text(post, "desc") ?? "", duration), Captions = captions
        };
    }

    private static bool DownloadAllowed(JsonElement post) =>
        !(post.TryGetProperty("videoControl", out var control) && control.ValueKind == JsonValueKind.Object &&
          control.TryGetProperty("allowDownload", out var allowed) && allowed.ValueKind == JsonValueKind.False);

    private IEnumerable<CaptionChoice> ReadCaptions(JsonElement video, Uri page)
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

    private static int Number(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : 0;

    private static bool Flag(JsonElement element, string key) =>
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    [GeneratedRegex("""<script\b[^>]*?\sid\s*=\s*["']__UNIVERSAL_DATA_FOR_REHYDRATION__["'][^>]*>""", RegexOptions.IgnoreCase)]
    private static partial Regex DataScript();
}
