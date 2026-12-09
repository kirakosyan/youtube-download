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
