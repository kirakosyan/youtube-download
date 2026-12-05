using System.Text.RegularExpressions;

namespace StreamNest.Core;

public static partial class YouTubeLink
{
    public static string GetVideoId(string link)
    {
        var input = link?.Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
            Uri.TryCreate("https://" + input, UriKind.Absolute, out uri);
        if (uri is null || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            throw new ArgumentException("Expected a public YouTube video link.", nameof(link));

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        string? id = null;
        if (uri.Host == "youtu.be" && parts.Length == 1)
            id = parts[0];
        else if (uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "music.youtube.com")
        {
            if (parts is ["shorts" or "live" or "embed", var pathId])
                id = pathId;
            else if (parts is ["watch"])
                id = System.Web.HttpUtility.ParseQueryString(uri.Query)["v"];
        }
        return id is not null && VideoIdPattern().IsMatch(id) ? id :
            throw new ArgumentException("Expected a link to an individual YouTube video.", nameof(link));
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{11}\z")]
    private static partial Regex VideoIdPattern();
}
