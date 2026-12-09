namespace StreamNest.Core;

internal sealed record InstagramLink(Uri Page, string? Shortcode)
{
    public static InstagramLink? Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        input = input.Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
            Uri.TryCreate("https://" + input, UriKind.Absolute, out uri);
        if (uri is null || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            uri.Host is not ("instagram.com" or "www.instagram.com" or "m.instagram.com")) return null;

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        var code = parts[^1];
        if (code.Length is < 1 or > 64 || !code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        if (parts is ["share", _] or ["share", "reel" or "p", _])
            return new(new Uri($"https://www.instagram.com/{string.Join('/', parts)}/"), null);
        if (parts is ["reel" or "reels" or "p", _] || parts is [var user, "reel" or "reels" or "p", _] &&
            user.Length > 0 && user.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_'))
            return new(new Uri($"https://www.instagram.com/reel/{code}/"), code);
        return null;
    }
}
