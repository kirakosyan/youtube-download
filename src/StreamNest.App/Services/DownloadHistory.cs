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
        return (choices, MatchQuality(options, kind, format, preferred, closestM4a: m4a)?.Quality ?? choices.FirstOrDefault());
    }

    private static DownloadOption? MatchQuality(IEnumerable<DownloadOption> options, MediaKind kind, string format, string quality, bool closestM4a)
    {
        var target = QualityRank(quality);
        // A format-only choice means the source version. Ranked options arrive in source-quality order.
        if (quality.Equals(format, StringComparison.OrdinalIgnoreCase)) return options.FirstOrDefault();
        if (target.Level <= 0) return options.FirstOrDefault(option => option.Quality == quality);
        var nativeAudio = kind == MediaKind.Audio && !format.Equals("mp3", StringComparison.OrdinalIgnoreCase);
        // Native streams in the same encoding tier can vary slightly in average bitrate between videos.
        var tolerance = nativeAudio ? Math.Max(2, target.Level / 20) : 0;
        return options.Select(option => (Option: option, Rank: QualityRank(option.Quality)))
            .Where(x => x.Rank.Level > 0 && (closestM4a || x.Rank.CompareTo(target) <= 0 ||
                (nativeAudio && x.Rank.Level - target.Level <= tolerance)))
            .OrderBy(x => Math.Abs(x.Rank.Level - target.Level))
            .ThenBy(x => x.Rank.Level > target.Level)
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
    public bool Completed => State == JobState.Saved || (State == JobState.Saving && File.Exists(Path));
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

    public void Clear(IEnumerable<DownloadJob> entries)
    {
        foreach (var job in entries)
        {
            try
            {
                using var lease = Lease(job.Id);
                File.Delete(Entry(job.Id));
            }
            catch (IOException) when (File.Exists(Entry(job.Id) + ".lock")) { }
        }
    }
}
