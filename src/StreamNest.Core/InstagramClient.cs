using System.Globalization;
using System.Text;
using System.Text.Json;

namespace StreamNest.Core;

internal sealed class InstagramClient(HttpClient http) : PublicVideoClient(http, ["cdninstagram.com", "fbcdn.net"])
{
    public static InstagramClient Shared { get; } = new(CreateHttpClient("StreamNest", useCookies: false));
    private sealed record Post(string Title, string Caption, string Author, TimeSpan? Duration, MediaAsset? Video, Uri? Cover);
    private readonly RecentPostCache<Post> recentPosts = new();

    public async Task<InstagramLink> ResolveAsync(InstagramLink link, CancellationToken ct)
    {
        for (int i = 0; link.Shortcode is null; i++)
        {
            if (i == 5) throw new IOException("Too many Instagram share link redirects.");
            using var response = await Http.GetAsync(link.Page, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode >= 400) response.EnsureSuccessStatusCode();
            link = Redirect(response, link.Page) is { Scheme: "https" } target && InstagramLink.Parse(target.AbsoluteUri) is { } next
                ? next : throw new IOException("The Instagram share link did not lead to a public Reel.");
        }
        return link;
    }

    public async Task<DownloadLink> ReadLinkAsync(InstagramLink link, CancellationToken ct)
    {
        var post = await ReadPostAsync(link, ct).ConfigureAwait(false);
        return new(link.Page.AbsoluteUri, post.Title) { Duration = post.Duration };
    }

    internal void Invalidate(string shortcode) => recentPosts.Invalidate(shortcode);

    public async Task<MediaDetails> InspectAsync(InstagramLink link, MediaKind kind, bool canProcess, CancellationToken ct)
    {
        link = await ResolveAsync(link, ct).ConfigureAwait(false);
        var post = await ReadPostAsync(link, ct).ConfigureAwait(false);
        IReadOnlyList<DownloadOption> options = post.Video is null ? [] :
            await GetOptionsAsync(post.Video, kind, canProcess, ct).ConfigureAwait(false);
        return new(post.Title, post.Author, options)
        {
            Cover = post.Cover, Duration = post.Duration,
            SuggestedFileNameStem = post.Title,
            Chapters = VideoChapters.FromDescription(post.Caption, post.Duration)
        };
    }

    private async Task<Post> ReadPostAsync(InstagramLink link, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var code = link.Shortcode!;
        if (recentPosts.Get(code) is { } cached) return cached;
        var uri = new Uri(link.Page, "embed/");
        for (int i = 0; i <= 5; i++)
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (Redirect(response, uri) is { } target)
            {
                var path = target.AbsolutePath.TrimEnd('/');
                if (target.Scheme != "https" || !path.EndsWith("/embed", StringComparison.Ordinal) ||
                    InstagramLink.Parse(new UriBuilder(target) { Path = path[..^6] }.Uri.AbsoluteUri)?.Shortcode != code)
                    throw new IOException("The public Instagram player is unavailable.");
                uri = target;
                continue;
            }
            response.EnsureSuccessStatusCode();
            var page = await ReadPageAsync(response.Content, ct).ConfigureAwait(false);
            Post post;
            try { post = ParsePost(page, code, uri); }
            catch (JsonException ex) { throw new IOException("Instagram returned malformed public player data.", ex); }
            recentPosts.Store(code, post);
            return post;
        }
        throw new IOException("Too many Instagram player redirects.");
    }

    private Post ParsePost(string html, string code, Uri embed)
    {
        // The public player stores the Reel in a JSON string inside its startup script.
        // Decode that string as JSON so escaped captions and signed URLs round-trip intact.
        ReadOnlySpan<byte> data = Encoding.UTF8.GetBytes(html);
        ReadOnlySpan<byte> key = "\"contextJSON\""u8;
        int offset;
        while ((offset = data.IndexOf(key)) >= 0)
        {
            data = data[(offset + key.Length)..].TrimStart(" \t\r\n"u8);
            if (!data.StartsWith(":"u8)) continue;
            var reader = new Utf8JsonReader(data[1..]);
            if (!reader.Read() || reader.TokenType != JsonTokenType.String) continue;
            using var json = JsonDocument.Parse(reader.GetString()!);
            var context = Property(json.RootElement, "context");
            if (Text(context, "shortcode") != code) continue;
            var reel = Property(Property(json.RootElement, "gql_data"), "shortcode_media");
            var owner = Property(reel, "owner");
            if (Text(reel, "shortcode") != code || Text(reel, "product_type") != "clips" ||
                Property(reel, "is_video").ValueKind != JsonValueKind.True ||
                Property(context, "copyright_blocked").ValueKind == JsonValueKind.True ||
                Property(owner, "is_private").ValueKind == JsonValueKind.True)
                throw new IOException("Instagram did not return an available public Reel.");

            var edges = Property(Property(reel, "edge_media_to_caption"), "edges");
            var caption = edges.ValueKind == JsonValueKind.Array && edges.GetArrayLength() > 0
                ? Text(Property(edges[0], "node"), "text")?.Trim() : null;
            var duration = Property(reel, "video_duration");
            var seconds = duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out var n) ? n : 0;
            var media = Property(reel, "can_download").ValueKind == JsonValueKind.False ? null : Asset(reel, "video_url", embed);
            return new(DisplayTitle(caption, code), caption ?? "", Text(owner, "username") ?? "",
                seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds) : null,
                media, Asset(reel, "display_url", embed)?.Url);
        }
        throw new IOException("Instagram did not expose this Reel to its signed-out player.");
    }

    private static string DisplayTitle(string? caption, string code)
    {
        var firstLine = (caption ?? "").AsSpan().Trim();
        var newline = firstLine.IndexOfAny('\r', '\n');
        if (newline >= 0) firstLine = firstLine[..newline];
        var title = FileNameStem(firstLine.TrimEnd().ToString(), $"Instagram {code}");
        if (title.Length <= 100) return title;
        var characters = StringInfo.ParseCombiningCharacters(title);
        return characters.Length > 100 ? title[..characters[100]].TrimEnd() : title;
    }

    private static JsonElement Property(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
}
