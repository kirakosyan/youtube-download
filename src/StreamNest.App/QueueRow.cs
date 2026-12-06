using System.ComponentModel;
using System.Runtime.CompilerServices;
using StreamNest.App.Services;
using StreamNest.Core;

namespace StreamNest.App;

public sealed class QueueRow(DownloadLink link) : INotifyPropertyChanged
{
    public string Url => link.Url;
    public string Title => Media?.Title ?? link.Title;
    internal Guid? UnfinishedJob { get; set; }
    internal MediaDetails? Media { get; private set; }
    internal DateTimeOffset? InspectedAt { get; private set; }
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
        InspectedAt = DateTimeOffset.UtcNow;
        PropertyChanged?.Invoke(this, new(nameof(Title)));
    }

    internal DownloadOption? Estimate(DownloadSettings? settings)
    {
        var option = Media is null ? null : settings?.Match(Media);
        EstimatedBytes = option?.EstimateBytes(Media?.Duration);
        return option;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
}

internal sealed record BatchEstimate(int Count, int KnownSizes, long Bytes, TimeSpan? Duration)
{
    internal static BatchEstimate For(IEnumerable<QueueRow> rows)
    {
        int count = 0, known = 0;
        long bytes = 0;
        TimeSpan? duration = TimeSpan.Zero;
        foreach (var row in rows.Where(row => row.Selected))
        {
            count++;
            if (row.EstimatedBytes is long size) { known++; bytes += size; }
            duration += row.Media?.Duration;
        }
        return new(count, known, bytes, count == 0 ? null : duration);
    }
}
