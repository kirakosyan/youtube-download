using YoutubeExplode.Videos.Streams;

namespace StreamNest.Core;

public enum MediaKind { Audio, Video }

public sealed class DownloadOption
{
    internal DownloadOption(MediaKind kind, string extension, string quality, IStreamInfo source,
        IStreamInfo? soundtrack = null, int? mp3Kbps = null)
    {
        Kind = kind;
        Extension = extension;
        Quality = quality;
        Source = source;
        Soundtrack = soundtrack;
        Mp3Kbps = mp3Kbps;
    }

    public MediaKind Kind { get; }
    public string Extension { get; }
    public string Quality { get; }
    public bool RequiresProcessing => Soundtrack is not null || Mp3Kbps.HasValue;
    public long? EstimatedBytes => Mp3Kbps.HasValue ? null : Source.Size.Bytes + (Soundtrack?.Size.Bytes ?? 0);
    internal IStreamInfo Source { get; }
    internal IStreamInfo? Soundtrack { get; }
    internal int? Mp3Kbps { get; }
}

public sealed record MediaDetails(string Title, string Author, IReadOnlyList<DownloadOption> Options);
