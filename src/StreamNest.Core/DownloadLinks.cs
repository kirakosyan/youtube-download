using System.Runtime.CompilerServices;
using System.Web;
using YoutubeExplode;
using YoutubeExplode.Playlists;

namespace StreamNest.Core;

public sealed record DownloadLink(string Url, string Title)
{
    public TimeSpan? Duration { get; init; }
    /// <summary>The provider rate-limited this batch. Defer automatic previews from this site.</summary>
    public bool IsRateLimited { get; init; }
}

public sealed class DownloadLinks
{
    private readonly YoutubeClient client = new();
    private static readonly HttpClient MetadataHttp = new();
    internal TikTokClient TikTok { get; init; } = TikTokClient.Shared;
    internal InstagramClient Instagram { get; init; } = InstagramClient.Shared;

    public static string? GetPlaylistId(string input, bool includeVideoPlaylist = false)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
            Uri.TryCreate("https://" + input, UriKind.Absolute, out uri);
        if (uri is null || uri.Scheme is not ("https" or "http") || !uri.IsDefaultPort ||
            uri.UserInfo.Length > 0 || uri.Host is not ("youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com" or "youtu.be"))
            return null;
        if (uri.AbsolutePath.TrimEnd('/') != "/playlist" || uri.Host == "youtu.be")
        {
            if (!includeVideoPlaylist) return null;
            try { YouTubeLink.GetVideoId(input); } catch (ArgumentException) { return null; }
        }
        var id = HttpUtility.ParseQueryString(uri.Query)["list"];
        return id is { Length: > 0 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') &&
            PlaylistId.TryParse(id) is not null ? id : null;
    }

    internal static (string Accepted, string[] Rejected) ValidateInput(string input, bool includeVideoPlaylists)
    {
        var accepted = new List<string>();
        var rejected = new List<string>();
        foreach (var token in input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                if (GetPlaylistId(token, includeVideoPlaylists) is null &&
                    TikTokLink.Parse(token) is null && InstagramLink.Parse(token) is null)
                    YouTubeLink.GetVideoId(token);
                accepted.Add(token);
            }
            catch (ArgumentException) { rejected.Add(token); }
        }
        return (string.Join(" ", accepted), rejected.ToArray());
    }

    public async IAsyncEnumerable<DownloadLink> ExpandAsync(string input,
        [EnumeratorCancellation] CancellationToken cancellationToken = default, bool includeVideoPlaylists = false)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var links = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var remainingInstagramPreviews = 25;
        var instagramRateLimited = false;
        var instagramInputs = new HashSet<Uri>();
        foreach (var link in links)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GetPlaylistId(link, includeVideoPlaylists) is { } playlist)
            {
                await foreach (var video in client.Playlists.GetVideosAsync(playlist, cancellationToken).ConfigureAwait(false))
                    if (seen.Add(video.Id.Value)) yield return new(video.Url, video.Title) { Duration = video.Duration };
            }
            else if (TikTokLink.Parse(link) is { } post)
            {
                try { post = await TikTok.ResolveAsync(post, cancellationToken).ConfigureAwait(false); }
                catch (Exception) when (links.Length > 1 && !cancellationToken.IsCancellationRequested)
                { /* Keep an unavailable share link selectable for a later retry. */ }
                if (!seen.Add("tiktok:" + (post.VideoId ?? post.Page.AbsoluteUri))) continue;
                var entry = new DownloadLink(post.Page.AbsoluteUri, post.Page.AbsoluteUri);
                if (links.Length > 1 && post.VideoId is not null)
                {
                    try { entry = await TikTok.ReadLinkAsync(post, cancellationToken).ConfigureAwait(false); }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* Keep the link selectable. */ }
                }
                yield return entry;
            }
            else if (InstagramLink.Parse(link) is { } reel)
            {
                if (!instagramInputs.Add(reel.Page)) continue;
                DownloadLink? entry = null;
                if (links.Length == 1 || remainingInstagramPreviews > 0 && !instagramRateLimited)
                {
                    remainingInstagramPreviews--;
                    try
                    {
                        reel = await Instagram.ResolveAsync(reel, cancellationToken).ConfigureAwait(false);
                        if (links.Length > 1 && !seen.Contains("instagram:" + reel.Page.AbsoluteUri))
                            entry = await Instagram.ReadLinkAsync(reel, cancellationToken).ConfigureAwait(false);
                    }
                    catch (HttpRequestException ex) when (links.Length > 1 && !cancellationToken.IsCancellationRequested &&
                        ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests) { instagramRateLimited = true; }
                    catch (Exception) when (links.Length > 1 && !cancellationToken.IsCancellationRequested)
                    { /* Keep the link selectable for an individual retry. */ }
                }
                if (seen.Add("instagram:" + reel.Page.AbsoluteUri))
                    yield return entry ?? new DownloadLink(reel.Page.AbsoluteUri, reel.Page.AbsoluteUri) { IsRateLimited = instagramRateLimited };
            }
            else
            {
                var id = YouTubeLink.GetVideoId(link);
                if (!seen.Add(id)) continue;
                var url = "https://www.youtube.com/watch?v=" + id;
                var title = url;
                if (links.Length > 1)
                {
                    try
                    {
                        var metadata = await PublicVideoMetadata.GetAsync(MetadataHttp, id, async (videoId, ct) =>
                        {
                            var video = await client.Videos.GetAsync(videoId, ct).ConfigureAwait(false);
                            return new(video.Title, video.Author.ChannelTitle);
                        }, cancellationToken).ConfigureAwait(false);
                        title = metadata.Title;
                    }
                    catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* Keep the link selectable. */ }
                }
                yield return new(url, title);
            }
        }
    }
}
