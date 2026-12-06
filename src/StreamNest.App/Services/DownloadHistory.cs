using System.Text.Json;
using StreamNest.Core;

namespace StreamNest.App.Services;

internal sealed record DownloadSettings(MediaKind Kind, string Format, string Quality, string? AudioLanguage,
    string? CaptionCode, bool AutomaticCaption)
{
    public DownloadOption? Match(MediaDetails details)
    {
        var options = AudioLanguage is null ? details.Options :
            details.AllAudioLanguages.Where(x => x.AudioLanguageCode == AudioLanguage);
        var format = options.Where(x => x.Extension.Equals(Format, StringComparison.OrdinalIgnoreCase)).ToList();
        return format.FirstOrDefault(x => x.Quality == Quality) ??
            format.FirstOrDefault(x => QualityRank(x.Quality).CompareTo(QualityRank(Quality)) <= 0);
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
    string Folder, JobState State = JobState.Queued, string? Path = null, string? ErrorKey = null)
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
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (JsonSerializer.Deserialize<DownloadJob>(stream) is { Settings: not null } job)
                    result.Add(job);
            }
            catch (Exception ex) when (ex is JsonException or FileNotFoundException) { }
        }
        return result.OrderByDescending(x => x.Created).ToList();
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
