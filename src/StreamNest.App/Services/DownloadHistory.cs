using System.Text.Json;
using StreamNest.Core;

namespace StreamNest.App.Services;

internal sealed record DownloadSettings(MediaKind Kind, string Format, string Quality, string? AudioLanguage,
    string? CaptionCode, bool AutomaticCaption)
{
    public DownloadOption? Match(MediaDetails details, bool isBatch = false)
    {
        var options = AudioLanguage is null ? details.Options :
            details.AllAudioLanguages.Where(x => x.AudioLanguageCode == AudioLanguage);
        var format = options.Where(x => x.Extension.Equals(Format, StringComparison.OrdinalIgnoreCase));
        return MatchQuality(format, Kind, Format, Quality, closestM4a: isBatch && IsM4a(Kind, Format));
    }

    internal static bool IsM4a(MediaKind kind, string? format) =>
        kind == MediaKind.Audio && string.Equals(format, "m4a", StringComparison.OrdinalIgnoreCase);

    // The picker shows a target for an M4A batch, even when its first file lacks that exact bitrate.
    internal static (List<string> Choices, string? Selected) QualityChoices(
        IReadOnlyList<DownloadOption> options, MediaKind kind, string format, string preferred, bool isBatch)
    {
        var choices = options.Select(option => option.Quality).Distinct().ToList();
        var m4a = IsM4a(kind, format);
        var preferredRate = QualityRank(preferred).Level;
        if (m4a && isBatch && choices.Any(choice => QualityRank(choice).Level > 0) && !choices.Contains(preferred) &&
            preferredRate > 0 && preferred == $"{preferredRate} kb/s")
        {
            choices.Add(preferred);
            choices = choices.OrderByDescending(choice => QualityRank(choice).Level).ToList();
            return (choices, preferred);
        }
        var selected = MatchQuality(options, kind, format, preferred, closestM4a: m4a)?.Quality;
        // When everything is above the target, step up as little as possible. The source version is the last
        // resort: a TikTok row adds it to a mixed batch, where it means the largest file for a YouTube row.
        if (preferredRate > 0 && (selected is null || QualityRank(selected).Level == 0))
            selected = choices.Where(choice => QualityRank(choice).Level > preferredRate).MinBy(choice => QualityRank(choice).Level) ?? selected;
        return (choices, selected ?? choices.FirstOrDefault());
    }

    private static DownloadOption? MatchQuality(IEnumerable<DownloadOption> options, MediaKind kind, string format, string quality, bool closestM4a)
    {
        var target = QualityRank(quality).Level;
        // A format-only choice means the source version. Ranked options arrive in source-quality order.
        if (quality.Equals(format, StringComparison.OrdinalIgnoreCase)) return options.FirstOrDefault();
        if (target <= 0) return options.FirstOrDefault(option => option.Quality == quality);
        var nativeAudio = kind == MediaKind.Audio && !format.Equals("mp3", StringComparison.OrdinalIgnoreCase);
        // Native streams in the same encoding tier can vary slightly in average bitrate between videos.
        var tolerance = nativeAudio ? Math.Max(2, target / 20) : 0;
        // Frame rate never rules out a resolution: a 60 fps video can offer 1080p60 without a plain 1080p.
        return options.Select(option => (Option: option, Rank: QualityRank(option.Quality)))
            .Where(x => x.Rank.Level > 0 && (closestM4a || x.Rank.Level - target <= tolerance))
            .OrderBy(x => Math.Abs(x.Rank.Level - target))
            .ThenBy(x => x.Rank.Level > target)
            .ThenByDescending(x => x.Option.Quality == quality)
            .ThenByDescending(x => x.Rank.FrameRate)
            .Select(x => x.Option).FirstOrDefault()
            ?? options.FirstOrDefault(option => option.Quality.Equals(format, StringComparison.OrdinalIgnoreCase));
    }

    public (DownloadOption Option, CaptionChoice? Caption, bool CaptionsMissing)? SelectOptions(MediaDetails details, bool isBatch)
    {
        var option = Match(details, isBatch);
        var caption = CaptionCode is null ? null :
            details.Captions.FirstOrDefault(x => x.Code == CaptionCode && x.IsAutomatic == AutomaticCaption);
        var missing = CaptionCode is not null && caption is null;
        return option is null || (missing && !isBatch) ? null : (option, caption, missing);
    }

    private static (int Level, int FrameRate) QualityRank(string label)
    {
        var digits = new string(label.TakeWhile(char.IsAsciiDigit).ToArray());
        int.TryParse(digits, out int level);
        // YouTube labels high-frame-rate alternatives as, for example, 1080p60.
        var suffix = label.AsSpan(digits.Length);
        int fps = suffix.StartsWith("p") && int.TryParse(suffix[1..], out var rate) ? rate : 30;
        return (level, fps);
    }
}

internal enum JobState { Queued, Saving, Saved, Failed, Cancelled }

internal sealed record DownloadJob(Guid Id, DateTimeOffset Created, string Url, string Title, DownloadSettings Settings,
    string Folder, JobState State = JobState.Queued, string? Path = null, string? ErrorKey = null, bool CaptionsMissing = false)
{
    public FileReceipt? Receipt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Completed => State == JobState.Saved || (State == JobState.Saving && Receipt?.Matches(Path) == true);
}

// The staged file and its same-volume rename share the same bytes and last write time.
// Older interrupted jobs have no proof. Leave them retryable rather than billing by filename.
internal sealed record FileReceipt(long Length, DateTime WrittenUtc, string Sha256)
{
    public static async Task<FileReceipt> CaptureAsync(string path, CancellationToken token = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var digest = await System.Security.Cryptography.SHA256.HashDataAsync(file, token).ConfigureAwait(false);
        return new(file.Length, File.GetLastWriteTimeUtc(file.SafeFileHandle), Convert.ToHexString(digest));
    }

    // Reading the contents takes about a second per gigabyte. Skip it only for a file that has already matched.
    public bool Matches(string? path, bool verifyContents = true)
    {
        if (path is null || Length <= 0 || !File.Exists(path)) return false;
        try
        {
            using var file = File.OpenRead(path);
            return file.Length == Length && File.GetLastWriteTimeUtc(file.SafeFileHandle) == WrittenUtc &&
                (!verifyContents || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)) == Sha256);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal sealed class DownloadHistory(string appData)
{
    private readonly string directory = Path.Combine(appData, "downloads");
    private string Entry(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");

    public IReadOnlyList<DownloadJob> Read()
    {
        if (!Directory.Exists(directory)) return [];
        var result = new List<DownloadJob>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                result.Add(ReadEntry(path));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        }
        return result.OrderByDescending(x => x.Created).ToList();
    }

    private static DownloadJob ReadEntry(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<DownloadJob>(stream) is
            { Settings: { Format.Length: > 0, Quality.Length: > 0 }, Url.Length: > 0, Folder.Length: > 0, Title: not null } job
            && Enum.IsDefined(job.State) && Enum.IsDefined(job.Settings.Kind) && job.Id != Guid.Empty &&
              Path.GetFileNameWithoutExtension(path).Equals(job.Id.ToString("N"), StringComparison.OrdinalIgnoreCase)
            ? job : throw new JsonException("Invalid download history entry.");
    }

    public bool AlreadyCompleted(Guid id)
    {
        // A retry must verify its own entry, even when other entries cannot be read.
        try { return ReadEntry(Entry(id)).Completed; }
        catch (FileNotFoundException) { return false; }
    }

    public void CancelUnstarted(IEnumerable<DownloadJob> jobs)
    {
        foreach (var job in jobs)
            Write(job with { State = JobState.Cancelled, Path = null });
    }

    public IDisposable Lease(Guid id)
    {
        Directory.CreateDirectory(directory);
        return new FileStream(Entry(id) + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose);
    }

    public void Write(DownloadJob job)
    {
        Directory.CreateDirectory(directory);
        var path = Entry(job.Id);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(job));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public bool HasEntries => Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.json").Any();

    public void Clear(IEnumerable<DownloadJob> entries)
    {
        if (!Directory.Exists(directory)) return;
        var snapshot = entries.ToDictionary(job => job.Id);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
                try
                {
                    var current = ReadEntry(path);
                    if (!snapshot.TryGetValue(current.Id, out var old) || old != current) continue;
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException) { /* Includes damaged entries. */ }
                File.Delete(path);
            }
            catch (IOException) when (File.Exists(path + ".lock") || !File.Exists(path)) { }
        }
    }
}
