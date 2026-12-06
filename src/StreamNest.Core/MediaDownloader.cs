using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace StreamNest.Core;

public abstract partial class MediaDownloader
{
    private static readonly HttpClient MetadataHttp = new();
    private readonly YoutubeClient client;
    private readonly string? processor;
    private readonly MediaKind kind;

    protected MediaDownloader(MediaKind kind, string? ffmpegPath)
    {
        this.kind = kind;
        client = new YoutubeClient();
        processor = MediaProcessor.Locate(ffmpegPath);
    }

    protected bool CanProcess => processor is not null;
    protected abstract IEnumerable<DownloadOption> GetOptions(StreamManifest manifest);

    protected DownloadOption Option(string extension, string quality, IStreamInfo source,
        IStreamInfo? soundtrack = null, int? mp3Kbps = null)
        => new(kind, extension, quality, source, soundtrack, mp3Kbps);

    protected static IEnumerable<AudioOnlyStreamInfo> AudioStreams(StreamManifest manifest)
    {
        var tracks = manifest.GetAudioOnlyStreams().ToList();
        var defaults = tracks.Where(s => s.IsAudioLanguageDefault == true).ToList();
        return (defaults.Count > 0 ? defaults : tracks).OrderByDescending(s => s.Bitrate.BitsPerSecond);
    }

    public async Task<MediaDetails> InspectAsync(string link, CancellationToken cancellationToken = default)
    {
        var id = YouTubeLink.GetVideoId(link);
        var metadata = PublicVideoMetadata.GetAsync(MetadataHttp, id, GetWatchMetadataAsync, cancellationToken);
        var streams = client.Videos.Streams.GetManifestAsync(id, cancellationToken).AsTask();
        await Task.WhenAll(metadata, streams).ConfigureAwait(false);
        var video = await metadata.ConfigureAwait(false);
        var manifest = await streams.ConfigureAwait(false);
        return new(video.Title, video.Author, GetOptions(manifest).ToArray());
    }

    private async Task<PublicVideoMetadata> GetWatchMetadataAsync(string id, CancellationToken cancellationToken)
    {
        var video = await client.Videos.GetAsync(id, cancellationToken).ConfigureAwait(false);
        return new(video.Title, video.Author.ChannelTitle);
    }

    public async Task SaveAsync(DownloadOption option, string destination, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(option);
        var path = Path.GetFullPath(destination);
        if (File.Exists(path)) throw new IOException("The destination already exists.");
        var staging = Path.Combine(Path.GetDirectoryName(path)!, $".streamnest-{Guid.NewGuid():N}.{option.Extension}");
        try
        {
            await WriteFileAsync(option, staging, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }

    public async Task CopyToAsync(DownloadOption option, Stream destination, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Validate(option);
        if (!destination.CanWrite) throw new ArgumentException("A writable stream is required.", nameof(destination));
        if (!option.RequiresProcessing)
        {
            await client.Videos.Streams.CopyToAsync(option.Source, destination, progress, cancellationToken).ConfigureAwait(false);
            return;
        }
        var path = Path.Combine(Path.GetTempPath(), $"streamnest-{Guid.NewGuid():N}.{option.Extension}");
        try
        {
            await WriteFileAsync(option, path, progress, cancellationToken).ConfigureAwait(false);
            await using var file = File.OpenRead(path);
            await file.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
        }
        finally { File.Delete(path); }
    }

    private void Validate(DownloadOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        if (option.Kind != kind) throw new ArgumentException("Use a matching downloader.", nameof(option));
        if (option.RequiresProcessing && processor is null) throw new InvalidOperationException("FFmpeg is required.");
    }

    private async Task WriteFileAsync(DownloadOption option, string path, IProgress<double>? progress, CancellationToken ct)
    {
        if (!option.RequiresProcessing)
        {
            await client.Videos.Streams.DownloadAsync(option.Source, path, progress, ct).ConfigureAwait(false);
            return;
        }

        var dir = Directory.CreateTempSubdirectory("streamnest-");
        try
        {
            var first = Path.Combine(dir.FullName, "source." + option.Source.Container.Name);
            var second = option.Soundtrack is null ? null : Path.Combine(dir.FullName, "sound." + option.Soundtrack.Container.Name);
            var total = (double)option.Source.Size.Bytes + (option.Soundtrack?.Size.Bytes ?? 0);
            var share = total > 0 ? 0.9 * option.Source.Size.Bytes / total : 0.45;
            await client.Videos.Streams.DownloadAsync(option.Source, first, new ScaledProgress(progress, 0, share), ct).ConfigureAwait(false);
            if (second is not null)
                await client.Videos.Streams.DownloadAsync(option.Soundtrack!, second, new ScaledProgress(progress, share, 0.9 - share), ct).ConfigureAwait(false);
            await MediaProcessor.RunAsync(processor!, first, second, path, option.Mp3Kbps, ct).ConfigureAwait(false);
            progress?.Report(1);
        }
        finally { dir.Delete(true); }
    }

    private sealed class ScaledProgress(IProgress<double>? target, double start, double span) : IProgress<double>
    {
        public void Report(double value) => target?.Report(start + span * Math.Clamp(value, 0, 1));
    }
}
