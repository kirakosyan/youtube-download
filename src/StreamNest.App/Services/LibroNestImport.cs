namespace StreamNest.App.Services;

internal static class LibroNestImport
{
    public static Uri? ForAudio(string path)
    {
        // LibroNest's import protocol accepts a drive-qualified local path.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || path.AsSpan(2).ContainsAny(':', '\0'))
            return null;

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".aac" or ".flac" or ".m4a" or ".m4b" or ".mp3" or ".ogg" or ".wav" =>
                new Uri("libronest://import?path=" + Uri.EscapeDataString(path)),
            _ => null
        };
    }
}
