namespace StreamNest.App.Services;

internal static class OutputFile
{
    public static string NewPath(string directory, string title, string extension, bool withCaptions = false)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(title.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)).Trim().TrimEnd('.');
        if (name.Length > 100) name = name[..100].TrimEnd();
        if (name.Length > 0 && char.IsHighSurrogate(name[^1])) name = name[..^1];
        if (name.Length == 0) name = "StreamNest";
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "AUX" or "PRN" or "NUL" or "CONIN$" or "CONOUT$" ||
            System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(COM|LPT)[0-9¹²³]$"))
            name = "_" + name;
        var path = Path.Combine(directory, $"{name}.{extension}");
        for (int n = 2; File.Exists(path) || Directory.Exists(path) || (withCaptions &&
            (File.Exists(Path.ChangeExtension(path, ".srt")) || Directory.Exists(Path.ChangeExtension(path, ".srt")))); n++)
            path = Path.Combine(directory, $"{name} ({n}).{extension}");
        return path;
    }
}
