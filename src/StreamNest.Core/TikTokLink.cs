namespace StreamNest.Core;

internal sealed record TikTokLink(Uri Page, string? VideoId)
{
    public static TikTokLink? Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        input = input.Trim();
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri))
            Uri.TryCreate("https://" + input, UriKind.Absolute, out uri);
        if (uri is null || uri.Scheme is not ("http" or "https") || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return null;

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (uri.Host is "www.tiktok.com" or "tiktok.com" or "m.tiktok.com")
        {
            // Some share links redirect to /@/video/{id} without a handle.
            if (parts is [var handle, "video", var id] && handle.StartsWith('@') &&
                Uri.UnescapeDataString(handle[1..]).All(c => char.IsLetterOrDigit(c) || c is '_' or '.') &&
                id.Length is > 0 and <= 20 && id.All(char.IsAsciiDigit))
                return new(new Uri($"https://www.tiktok.com/{handle}/video/{id}"), id);
            if (parts is ["t", var token] && IsToken(token))
                return new(new Uri($"https://www.tiktok.com/t/{token}/"), null);
        }
        if (uri.Host is "vm.tiktok.com" or "vt.tiktok.com" && parts is [var code] && IsToken(code))
            return new(new Uri($"https://{uri.Host}/{code}/"), null);
        return null;
    }

    private static bool IsToken(string token) => token.Length is > 0 and <= 64 && token.All(char.IsAsciiLetterOrDigit);
}
