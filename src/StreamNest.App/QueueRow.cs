using System.ComponentModel;
using System.Runtime.CompilerServices;
using StreamNest.App.Services;
using StreamNest.Core;

namespace StreamNest.App;

public sealed class QueueRow(DownloadLink link) : INotifyPropertyChanged
{
    public string Url => link.Url;
    internal bool IsInstagram => Url.StartsWith("https://www.instagram.com/", StringComparison.Ordinal);
    internal bool IsRateLimited => link.IsRateLimited;
    public string Title => Media?.Title ?? link.Title;
    public string Provider => IsInstagram ? "Instagram" :
        Url.Contains("tiktok.com/", StringComparison.OrdinalIgnoreCase) ? "TikTok" : "YouTube";
    public int Number { get; internal set; }

    internal static bool TryRange(string? input, int length, out int start, out int end)
    {
        start = end = 0;
        var pair = input?.Split(['-', '–'], StringSplitOptions.TrimEntries);
        return pair?.Length == 2 && int.TryParse(pair[0], out start) && int.TryParse(pair[1], out end)
            && start >= 1 && start <= end && end <= length;
    }

    public bool PreviouslySaved { get; internal set; }

    internal void ChangeMode()
    {
        Media = null;
        InspectedAt = null;
        EstimatedBytes = null;
        failedInspections = 0;
        UnfinishedJob = null;
        PreviewText = "";
        PropertyChanged?.Invoke(this, new(nameof(Title)));
    }

    internal Guid? UnfinishedJob { get; set; }
    internal MediaDetails? Media { get; private set; }
    internal TimeSpan? Duration => Media?.Duration ?? link.Duration;
    internal DateTimeOffset? InspectedAt { get; private set; }
    private int failedInspections;
    internal bool NeedsPreview => Media is null && failedInspections < 2;
    internal long? EstimatedBytes { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool selected = true;
    public bool Selected
    {
        get => selected;
        set => Set(ref selected, value);
    }

    private string previewText = "";
    public string PreviewText
    {
        get => previewText;
        internal set => Set(ref previewText, value);
    }

    internal void SetMedia(MediaDetails? media)
    {
        Media = media;
        failedInspections = media is null ? failedInspections + 1 : 0;
        InspectedAt = DateTimeOffset.UtcNow;
        PropertyChanged?.Invoke(this, new(nameof(Title)));
    }

    internal DownloadOption? Estimate(DownloadSettings? settings, bool isBatch = false)
    {
        var option = Media is null ? null : settings?.Match(Media, isBatch);
        EstimatedBytes = option?.EstimateBytes(Duration);
        return option;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

internal sealed record BatchEstimate(int Count, int KnownSizes, long Bytes, int KnownDurations, TimeSpan Duration)
{
    // Combine inspected sources for the picker, but resolve the actual stream per row.
    internal static MediaDetails Combine(MediaDetails first, IEnumerable<QueueRow> rows)
    {
        var group = rows.Where(r => r.Selected && r.Media is { Options.Count: > 0 })
            .Select(r => r.Media!).ToList();
        if (group.Count < 2) return first;
        static List<DownloadOption> Merge(IEnumerable<DownloadOption> options) => options
            .DistinctBy(o => (o.Extension, o.Quality, o.AudioLanguageCode))
            .OrderBy(o => o.Quality.Equals(o.Extension, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(o => int.TryParse(new string(o.Quality.TakeWhile(char.IsAsciiDigit).ToArray()), out var n) ? n : 0)
            .ToList();
        return first with
        {
            Options = Merge(group.SelectMany(x => x.Options)),
            AllAudioLanguages = Merge(group.SelectMany(x => x.AllAudioLanguages)),
            Captions = group.SelectMany(x => x.Captions).DistinctBy(x => (x.Code, x.IsAutomatic)).ToList()
        };
    }

    // Apply the cap before considering cached results, so reopening the chooser cannot walk a whole playlist.
    internal static List<QueueRow> AutomaticPreview(IEnumerable<QueueRow> rows) =>
        rows.Where(row => row.Selected).Take(25).ToList();

    internal static BatchEstimate For(IEnumerable<QueueRow> rows)
    {
        int count = 0, known = 0, knownDurations = 0;
        long bytes = 0;
        var duration = TimeSpan.Zero;
        foreach (var row in rows.Where(row => row.Selected))
        {
            count++;
            if (row.EstimatedBytes is long size) { known++; bytes += size; }
            if (row.Duration is { } time) { knownDurations++; duration += time; }
        }
        return new(count, known, bytes, knownDurations, duration);
    }
}

internal static class TransferPolicy
{
    public static bool Transient(Exception error) => error is TimeoutException or OperationCanceledException or
        HttpRequestException { StatusCode: null or System.Net.HttpStatusCode.RequestTimeout or
            System.Net.HttpStatusCode.BadGateway or System.Net.HttpStatusCode.ServiceUnavailable or
            System.Net.HttpStatusCode.GatewayTimeout or System.Net.HttpStatusCode.InternalServerError } or
        System.Net.Http.HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded or HttpRequestError.ConnectionError };

    public static string ErrorKey(Exception error, string fallback) => error switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "RateLimited",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized
            or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone } => "UnavailableSource",
        _ when Transient(error) => "NetworkError",
        _ => fallback
    };

    internal static bool SavedInFormat(DownloadJob job, DownloadSettings settings) =>
        job.Completed && File.Exists(job.Path) &&
        job.Settings.Kind == settings.Kind && job.Settings.Format.Equals(settings.Format, StringComparison.OrdinalIgnoreCase);
}
