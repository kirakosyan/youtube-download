namespace StreamNest.App.Services;

internal sealed class DownloadRating(string directory)
{
    // CreateNew claims each milestone once, including across simultaneous app instances.
    public bool RecordSuccess(int priorFreeDownloads)
    {
        try
        {
            Directory.CreateDirectory(directory);
            if (File.Exists(Path.Combine(directory, "rating-offered"))) return false;
            if (Claim("first-download") && priorFreeDownloads == 0) return false;
            // Older installations may already have passed the second download.
            return Claim("rating-offered") && priorFreeDownloads < 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // A rating prompt must never turn a completed download into an error.
        }
    }

    private bool Claim(string name)
    {
        var path = Path.Combine(directory, name);
        try
        {
            using var marker = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            return true;
        }
        catch (IOException) when (File.Exists(path)) { return false; }
    }
}
